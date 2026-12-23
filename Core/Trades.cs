using System.Text.Json;
using System.Text;

namespace Recorder;

public sealed record Trade(DateTimeOffset Time, int ProcessId, string Connection, string Exchange,
    string Symbol, string Id, decimal Quantity, bool Closed)
{
    internal const string Marker = "Position changed.";

    public static Trade? Parse(string line)
    {
        if (!line.Contains(Marker, StringComparison.Ordinal)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line.TrimStart('\uFEFF'));
            var root = doc.RootElement;
            string Text(string name) => root.GetProperty(name).GetString() is { } value &&
                !string.IsNullOrWhiteSpace(value) ? value : throw new FormatException();
            if (Text("@mt").Split(['\r','\n'], 2)[0] != Marker) return null;
            var stamp = Text("@t");
            if (!stamp.EndsWith('Z') && !stamp.AsSpan(10).ContainsAny('+','-')) return null;
            return new(root.GetProperty("@t").GetDateTimeOffset(), root.GetProperty("ProcessId").GetInt32(),
                Text("ConnectionID"), Text("ExchangeType"), Text("SymbolTitle"), Text("PositionID"),
                root.GetProperty("PositionQuantity").GetDecimal(), root.GetProperty("IsClosed").GetBoolean());
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException
            or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }
}

// Single-threaded. Poll before ticking so an entry stamped exactly at the deadline wins.
public sealed class Session(int before = 10, int after = 10)
{
    readonly Dictionary<(string,string,string),Trade> open = [];
    readonly Dictionary<(string,string,string),Trade> latest = [];
    DateTimeOffset? start;
    DateTimeOffset? lastClose;
    public bool Manual { get; private set; }
    public bool Recording => start.HasValue;
    public bool Uncertain { get; private set; }
    public DateTimeOffset? Deadline { get; private set; }
    public IReadOnlyCollection<Trade> Positions => open.Values;
    public event Action<DateTimeOffset>? Started;
    public event Action<DateTimeOffset,DateTimeOffset>? Stopped;

    public void Restore(IEnumerable<Trade> history, DateTimeOffset now)
    {
        bool changed = false;
        foreach (var t in history.OrderBy(t => t.Time)) changed |= Apply(t);
        if (!changed) return;
        if (open.Count != 0)
        {
            Deadline = null;
            Begin(now, now);
        }
        else if (Recording && lastClose is {} close) Deadline = close.AddSeconds(after);
        else if (!Recording) lastClose = null;
    }

    bool Apply(Trade t)
    {
        var key = (t.Connection,t.Exchange,t.Symbol);
        if (latest.TryGetValue(key,out var last) && (last == t || last.Time > t.Time)) return false;
        open.TryGetValue(key,out var active);
        if (t.Quantity == 0)
        {
            if (!t.Closed || active != null && active.Id != t.Id)
            {
                Uncertain = true;
                return false;
            }
            latest[key] = t;
            if (!open.Remove(key)) return false;
            // Different accounts may report exits out of order, even during the grace period.
            if (lastClose == null || t.Time > lastClose) lastClose = t.Time;
            return true;
        }
        if (t.Closed || active != null && active.Id != t.Id) Uncertain = true;
        latest[key] = open[key] = t;
        return true;
    }

    public void Update(Trade t)
    {
        if (!Apply(t)) return;
        if (Deadline is {} end && t.Time > end) Expire(end);
        if (open.Count == 0) Deadline = lastClose?.AddSeconds(after);
        else
        {
            Deadline = null;
            var desired = t.Time.AddSeconds(-before);
            Begin(desired,desired);
        }
    }

    void Begin(DateTimeOffset desired, DateTimeOffset buffer)
    {
        bool first = !Recording;
        if (first || desired < start) start = desired;
        if (first) Started?.Invoke(buffer);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Deadline is {} end && now >= end.AddSeconds(2)) Expire(end);
    }

    void Expire(DateTimeOffset end)
    {
        Deadline = null;
        if (!Manual) Finish(end);
    }

    public void SetManual(bool enabled, DateTimeOffset now)
    {
        if (Manual == enabled) return;
        if (Deadline is {} end && now > end) Expire(end);
        Manual = enabled;
        if (enabled) Begin(now,now.AddSeconds(-before));
        else if (open.Count == 0 && Deadline == null) Finish(now);
    }

    void Finish(DateTimeOffset end)
    {
        lastClose = null;
        if (start is not {} from) return;
        start = null;
        Stopped?.Invoke(from,end < from ? from : end);
    }

    public void Stop(DateTimeOffset now)
    {
        Manual = Uncertain = false;
        Deadline = null;
        open.Clear();
        latest.Clear();
        Finish(now);
    }
}

public sealed class Tailer(int processId, DateTimeOffset processStart, string? directory = null,
    DateTimeOffset? started = null) : IDisposable
{
    readonly DateTimeOffset boundary = started ?? DateTimeOffset.UtcNow;

    // Even a newly accessible log or a line completed later can contain startup history.
    public List<Trade> PollLive(Session session, DateTimeOffset now)
    {
        var batch = Poll();
        int history = 0;
        while (history < batch.Count && batch[history].Time < boundary) history++;
        if (history > 0)
        {
            session.Restore(batch.Take(history), now);
            batch.RemoveRange(0, history);
        }
        return batch;
    }
    readonly string root = directory ?? Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData),"Vataga","Vataga.terminal","Logs");
    readonly Dictionary<string,Cursor> files = [];
    readonly HashSet<Trade> seen = [];
    readonly byte[] chunk = new byte[65536];
    public bool Available { get; private set; }
    public bool Uncertain { get; private set; }

    sealed class Cursor
    {
        public long Offset;
        public long Identity;
        public MemoryStream Partial = new();
        public byte[] Boundary = [];

        // A log can be truncated and regrow past Offset between two polls.
        public bool Matches(FileStream stream)
        {
            if (Boundary.Length == 0) return true;
            Span<byte> sample = stackalloc byte[Boundary.Length];
            stream.Position = Offset - sample.Length;
            stream.ReadExactly(sample);
            return sample.SequenceEqual(Boundary);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FileInfoWin
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        out FileInfoWin info);

    public List<Trade> Poll()
    {
        List<Trade> batch = [];
        Available = false;
        try
        {
            string first = $"log-{processStart.LocalDateTime:yyyyMMdd}.clef";
            var paths = Directory.GetFiles(root,"log-????????.clef")
                .Where(p => string.CompareOrdinal(Path.GetFileName(p),first) >= 0).Order().ToArray();
            if (files.Keys.Except(paths).Any()) Uncertain = true;
            foreach (var path in paths)
            {
                if (!files.TryGetValue(path,out var cursor)) files[path] = cursor = new();
                try
                {
                    Read(path,cursor,batch);
                    if (path == paths[^1]) Available = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Retry this cursor next poll without blocking newer daily files.
                    Uncertain = true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Uncertain = true;
        }
        return batch.OrderBy(t=>t.Time).ToList();
    }

    void Read(string path, Cursor cursor, List<Trade> batch)
    {
        using var stream = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long limit = stream.Length;
        if (!GetFileInformationByHandle(stream.SafeFileHandle,out var info)) throw new IOException();
        long identity = ((long)info.IndexHigh << 32) | info.IndexLow;
        if (cursor.Offset > limit || cursor.Offset != 0 && cursor.Identity != identity ||
            !cursor.Matches(stream))
        {
            Uncertain = true;
            cursor.Partial.SetLength(0);
            cursor.Boundary = [];
            cursor.Offset = 0;
        }
        cursor.Identity = identity;
        stream.Position = cursor.Offset;
        while (cursor.Offset < limit)
        {
            int n = stream.Read(chunk,0,(int)Math.Min(chunk.Length,limit-cursor.Offset));
            if (n == 0) throw new EndOfStreamException();
            for (int i=0; i<n;)
            {
                int newline = Array.IndexOf(chunk,(byte)'\n',i,n-i);
                int length = (newline<0 ? n : newline)-i;
                cursor.Partial.Write(chunk,i,length);
                if (newline<0) break;
                var bytes = cursor.Partial.GetBuffer().AsSpan(0,(int)cursor.Partial.Length);
                if (bytes.IndexOf("Position changed."u8) >= 0)
                {
                    var t = Trade.Parse(Encoding.UTF8.GetString(bytes));
                    if (t == null) Uncertain = true;
                    else if (t.ProcessId == processId && t.Time >= processStart && seen.Add(t)) batch.Add(t);
                }
                cursor.Partial.SetLength(0);
                i = newline+1;
            }
            cursor.Boundary = chunk.AsSpan(Math.Max(0,n-512),Math.Min(n,512)).ToArray();
            cursor.Offset += n;
        }
    }

    public void Dispose()
    {
        foreach (var file in files.Values) file.Partial.Dispose();
        files.Clear();
        seen.Clear();
    }
}
