using Recorder;
using System.Runtime.CompilerServices;

try
{
    Run(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Tests failed: {error.GetType().Name} at {error.StackTrace}");
    return 1;
}

static void Run(string[] args)
{
    static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? label = null)
    {
        if (!ok) throw new Exception(label);
    }
    var epoch = DateTimeOffset.UtcNow.AddMinutes(-1);
    DateTimeOffset At(double s) => epoch.AddSeconds(s);
    Trade T(double s, decimal q, string account="a", string id="1") =>
        new(At(s), 42, account, "market", "XYZ", id, q, q==0);

    var session = new Session();
    List<DateTimeOffset> starts = [];
    List<(DateTimeOffset,DateTimeOffset)> clips = [];
    session.Started += starts.Add;
    session.Stopped += (start,end) => clips.Add((start,end));
    session.Restore([T(-3,1), T(-1,0)],At(0));
    Check(starts.Count==0);
    session.Update(T(0,1));
    session.Update(T(1,-2));
    session.Update(T(2,2,"b"));
    Check(session.Positions.Count==2);
    session.Update(T(3,1,id:"2"));
    session.Update(T(4,0));
    session.Update(T(5,0,"b"));
    Check(session.Positions.Single().Id=="2" && session.Uncertain);
    session.Update(T(6,0,id:"2"));
    session.Update(T(7,0,id:"2"));
    Check(session.Deadline==At(16));
    session.Tick(At(17));
    session.Update(T(16,3));
    session.Update(T(20,0));
    session.Update(T(30.001,1));
    Check(starts.Count==2 && clips.Single()==(At(-10),At(30)));
    session.Stop(At(31));
    session.SetManual(true,At(32));
    session.Update(T(34,1));
    session.SetManual(false,At(35));
    Check(session.Recording && !session.Manual);
    session.Update(T(36,0));
    session.Tick(At(48));
    Check(clips.Last()==(At(24),At(46)));
    session.SetManual(true,At(50));
    session.SetManual(false,At(51));
    Check(clips.Last()==(At(50),At(51)));
    session.Restore([T(52,1)],At(54));
    Check(session.Recording && starts.Last()==At(54));
    session.Stop(At(55));
    foreach (var t in new[]{T(0,1),T(4,2,"b"),T(7,0),T(7,1,"b"),T(12,0,"b"),T(18,1,"c"),T(30,0,"c")})
        session.Update(t);
    session.Tick(At(42));
    Check(clips.Last()==(At(-10),At(40)));
    var immediate = new Session(0,0);
    immediate.Stopped += (start,end) => clips.Add((start,end));
    immediate.Update(T(0,1));
    immediate.Update(T(.1,0));
    immediate.Tick(At(2.1));
    Check(clips.Last()==(At(0),At(.1)));
    immediate.SetManual(true,At(3));
    immediate.Update(T(4,1));
    immediate.Update(T(5,0));
    immediate.Tick(At(7));
    Check(immediate.Recording && immediate.Deadline==null);
    immediate.SetManual(false,At(8));
    Check(clips.Last()==(At(3),At(8)));

    var delayed = new Session();
    delayed.Stopped += (start,end) => clips.Add((start,end));
    foreach (var t in new[]{T(0,1),T(1,1,"b"),T(20,0),T(15,0,"b")}) delayed.Update(t);
    Check(delayed.Deadline==At(30));
    delayed.Update(T(8,1,"c"));
    delayed.Update(T(12,0,"c"));
    Check(delayed.Deadline==At(30));
    delayed.Restore([T(28,1,"d")],At(29));
    delayed.Tick(At(32));
    Check(delayed.Recording && delayed.Deadline==null);
    delayed.Update(T(35,0,"d"));
    delayed.Tick(At(47));
    Check(clips.Last()==(At(-10),At(45)));
    delayed.Stop(At(48));
    delayed.Restore([T(0,1),T(1,1,"b"),T(20,0)],At(21));
    delayed.Update(T(15,0,"b"));
    Check(delayed.Deadline==At(30));

    var dir = Directory.CreateTempSubdirectory();
    try
    {
        var root = dir.FullName;
        var file = Path.Combine(root,$"log-{DateTime.Now:yyyyMMdd}.clef");
        string Line(int pid,int s) => $$"""
            {"@mt":"Position changed.\n...","@t":"{{At(s):O}}","ProcessId":{{pid}},"ConnectionID":"a","ExchangeType":"market","PositionID":"1","SymbolTitle":"XYZ","PositionQuantity":1.25,"IsClosed":false}
            """;
        File.WriteAllText(file,Line(42,-3)+"\n"+Line(99,1)+"\n"+Line(42,1));
        using var reader = new Tailer(42,epoch,root);
        Check(reader.Poll().Count==0);
        File.AppendAllText(file,"\r\n");
        Check(reader.Poll().Single()==T(1,1.25m) && reader.Available);
        Check(reader.Poll().Count==0);
        File.Move(file,file+".old");
        File.WriteAllText(file,Line(42,1)+"\nPosition changed.\n"+Line(42,2)+"\n");
        Check(reader.Poll().Single()==T(2,1.25m) && reader.Uncertain);
        File.WriteAllText(file,Line(42,3)+"\n");
        Check(reader.Poll().Single()==T(3,1.25m));
        File.WriteAllText(file,Line(42,4)+"\n");
        Check(reader.Poll().Single()==T(4,1.25m));
        var tomorrow = Path.Combine(root,$"log-{DateTime.Now.AddDays(1):yyyyMMdd}.clef");
        File.AppendAllText(file,Line(42,5)+"\n");
        File.WriteAllText(tomorrow,Line(42,6)+"\n");
        Check(reader.Poll().SequenceEqual(new[]{T(5,1.25m),T(6,1.25m)}));
        using var locked = new Tailer(42,epoch,root);
        using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            Check(locked.Poll().SequenceEqual(new[]{T(6,1.25m)}));
            Check(locked.Available && locked.Uncertain);
        }
        Check(locked.Poll().SequenceEqual(new[]{T(4,1.25m),T(5,1.25m)}));
        string Exit(int s) => Line(42,s).Replace("1.25,","0,").Replace("false","true");
        File.WriteAllText(file,Line(42,1)+"\n"+Exit(2)+"\n");
        File.WriteAllText(tomorrow,"");
        using var late = new Tailer(42,epoch,root,At(10));
        var restored = new Session();
        List<DateTimeOffset> begins = [];
        restored.Started += begins.Add;
        using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            Check(late.PollLive(restored,At(11)).Count==0);
        Check(late.PollLive(restored,At(12)).Count==0 && begins.Count==0);
        File.WriteAllText(tomorrow,Line(42,3)+"\n");
        Check(late.PollLive(restored,At(13)).Count==0 && begins.Single()==At(13));
        Check(restored.Positions.Single()==T(3,1.25m));

        File.WriteAllText(tomorrow,Line(42,10)+"\n"+Exit(11)+"\n");
        File.WriteAllText(file,Line(42,4)+"\n");
        foreach (bool delay in new[]{false,true})
        {
            using var fresh = new Tailer(42,epoch,root,At(10));
            var live = new Session();
            begins.Clear();
            live.Started += begins.Add;
            using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                if(delay)
                    using(File.Open(tomorrow,FileMode.Open,FileAccess.Read,FileShare.None))
                        Check(fresh.PollLive(live,At(10)).Count==0);
                foreach(var trade in fresh.PollLive(live,At(12))) live.Update(trade);
            }
            Check(begins.Single()==At(0) && live.Deadline==At(21));
            Check(fresh.PollLive(live,At(13)).Count==0 && live.Positions.Count==0);
            live.Tick(At(23));
            Check(!live.Recording);
        }
        var src = Path.Combine(root,"src.mp4");
        File.WriteAllText(src,"original");
        var sub = Directory.CreateDirectory(Path.Combine(root,"Памп")).FullName;
        Check(Library.Folders(root).Single()=="Памп");
        foreach(var (folder,name) in new[]{("..","test"),("","../test"),("","NUL"),("","."),("","x:"),("missing","x"),("",".mp4")})
        {
            try { Library.Move(src,root,folder,name); }
            catch (Exception e) when (e is ArgumentException or IOException) {}
            Check(File.Exists(src));
        }
        File.WriteAllText(Path.Combine(sub,"test.mp4"),"old");
        var target = Library.Preview(src,root,"Памп","test.mp4");
        Check(target==Path.Combine(sub,"test (2).mp4"));
        Check(Library.Move(src,root,"Памп","test")==target && File.ReadAllText(target)=="original");
        Check(File.ReadAllText(Path.Combine(sub,"test.mp4"))=="old");
    }
    finally { dir.Delete(true); }
    Console.WriteLine("Synthetic tests passed");
    if (args.Contains("--replay"))
    {
        var logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Vataga","Vataga.terminal","Logs");
        int lines=0, parsed=0, recordings=0;
        Dictionary<int,Session> sessions = [];
        foreach(var f in Directory.GetFiles(logs,"log-*.clef").Order().TakeLast(12))
        {
            using var r = new StreamReader(File.Open(f,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
            while(r.ReadLine() is {} line)
            {
                if(!line.Contains("Position changed.")) continue;
                lines++;
                if(Trade.Parse(line) is not {} trade) continue;
                parsed++;
                if(!sessions.TryGetValue(trade.ProcessId,out var s))
                {
                    sessions.Add(trade.ProcessId,s=new Session());
                    s.Started += _=>recordings++;
                }
                s.Update(trade);
            }
        }
        Console.WriteLine($"Parsed {parsed}/{lines}, starts {recordings}");
        Check(parsed==lines && parsed>0);
    }
}
