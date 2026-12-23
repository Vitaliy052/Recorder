using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Recorder;

public static class Mp4
{
    // One closed GOP per moof, with the corresponding mdat immediately following it.
    public static async Task Read(Stream input, Action<byte[]> init, Action<byte[]> push)
    {
        byte[] head = new byte[8];
        using var buffer = new MemoryStream();
        bool ready=false, pending=false;
        while (await input.ReadAtLeastAsync(head,8,false)==8)
        {
            int length=BinaryPrimitives.ReadInt32BigEndian(head);
            if(length<8 || length>128*1024*1024) throw new InvalidDataException("Некорректный блок MP4");
            var type=Encoding.ASCII.GetString(head,4,4);
            if(type=="mfra") break;
            if(type=="moof"){
                if(!ready || pending) throw new InvalidDataException("Неверная последовательность MP4");
                pending=true;
            }
            buffer.Write(head);
            int offset=(int)buffer.Position;
            buffer.SetLength(offset+length-8);
            if(await input.ReadAtLeastAsync(buffer.GetBuffer().AsMemory(offset,length-8),length-8,false)!=length-8)break;
            buffer.Position=buffer.Length;
            if(type=="moov"){init(buffer.ToArray()); ready=true;buffer.SetLength(0);}
            if(type=="mdat" && pending){push(buffer.ToArray());pending=false;buffer.SetLength(0);}
        }
    }
}

public static class VideoTools
{
    public static string DirectoryPath=AppContext.BaseDirectory;
    public static ProcessStartInfo Info(string name,params string[] args){
        var info=new ProcessStartInfo(Path.Combine(DirectoryPath,name+".exe")){
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true
        };
        foreach(string arg in new[]{"-hide_banner","-loglevel","error"}.Concat(args))info.ArgumentList.Add(arg);
        return info;
    }
    public static async Task<string> Run(string name,params string[] args){
        using var p=Process.Start(Info(name,args))!;
        var err=p.StandardError.ReadToEndAsync();
        var output=p.StandardOutput.ReadToEndAsync();
        try {await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(8));}
        catch{if(!p.HasExited)p.Kill();throw;}
        if(p.ExitCode!=0) throw new IOException((await err).Trim() is {Length:>0} e ? e : "Ошибка "+name);
        return (await output).Trim();
    }
    public static async Task<double> Duration(string path) => double.Parse(await Run("ffprobe","-show_entries","format=duration","-of","csv=p=0",path),CultureInfo.InvariantCulture);
    public static async Task<string> Recover(string path){
        string tmp=path+".repair-"+Guid.NewGuid().ToString("N");
        int count=0;
        using(var src=File.OpenRead(path))
        using(var dst=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))
            await Mp4.Read(src,h=>dst.Write(h),b=>{dst.Write(b);count++;});
        if(count==0){File.Delete(tmp);throw new IOException("Нет целых фрагментов для восстановления");}
        var final=await Remux(tmp,"Восстановлено_"+DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"),0,count);
        File.Delete(path);
        return final;
    }
    public static async Task<string> Remux(string path,string name,int skip,int count){
        var dir=Path.GetDirectoryName(path)!;
        string temp=path+".working.mp4";
        var args=new List<string>{"-nostdin","-n","-i",path};
        if(skip>0)args.AddRange(["-ss",skip.ToString()]);
        args.AddRange(["-t",count.ToString(),"-map","0:v:0","-map","0:a?","-c","copy","-avoid_negative_ts","make_zero","-movflags","+faststart",temp]);
        try{
            await Run("ffmpeg",args.ToArray());
            double duration=await Duration(temp);
            if(!double.IsFinite(duration)||duration<=0 || duration<count-1.1)throw new IOException("Неполная длительность MP4");
            foreach(double pos in new[]{0,Math.Max(0,duration-.35)})
                await Run("ffmpeg","-xerror","-ss",pos.ToString("F3",CultureInfo.InvariantCulture),"-i",temp,"-map","0:v:0","-frames:v","1","-f","null","-");
            foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');
            string output=Path.Combine(dir,name+".mp4");
            for(int i=2;File.Exists(output);i++)output=Path.Combine(dir,$"{name} ({i}).mp4");
            File.Move(temp,output);
            File.Delete(path);
            return output;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

// One writer. Finalization runs on a detached file while new frames keep arriving.
public sealed class Film(int before)
{
    readonly Queue<(DateTimeOffset time,byte[] bytes)> ring=new();
    readonly object gate=new();
    long total;
    FileStream? file;
    int count;
    DateTimeOffset first;
    public byte[] Header {get;set;}=[];
    public int Buffered {get{lock(gate)return ring.Count;}}
    public DateTimeOffset Through {get;private set;}
    public void Begin(string root,DateTimeOffset start){
        lock(gate){
            if(file!=null)throw new InvalidOperationException("Запись уже идёт");
            Directory.CreateDirectory(root);
            file=new FileStream(Path.Combine(root,"Vataga-"+Guid.NewGuid().ToString("N")+".partial"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            count=0;
            foreach(var part in ring)if(part.time.AddSeconds(1)>start.AddSeconds(-before))Write(part.time,part.bytes);
        }
    }
    public void Push(DateTimeOffset time,byte[] data){
        lock(gate){
            ring.Enqueue((time,data));total+=data.Length;
            while(ring.Count>before+6 || total>512L*1024*1024)total-=ring.Dequeue().bytes.Length;
            Through=time.AddSeconds(1);
            if(file!=null)Write(time,data);
        }
    }
    void Write(DateTimeOffset time,byte[] data){
        if(count==0){file!.Write(Header);first=time;}
        if(count%5==0 && new DriveInfo(Path.GetPathRoot(file!.Name)!).AvailableFreeSpace<128L*1024*1024)
            throw new IOException("На диске осталось менее 128 МБ");
        file!.Write(data);file.Flush();count++;
    }
    public Task<string> Finish(DateTimeOffset start,DateTimeOffset end,string name){
        lock(gate){
            var current=file ?? throw new InvalidOperationException("Нет записи");
            file=null;current.Dispose();
            if(count==0){File.Delete(current.Name);throw new IOException("Не получено ни одного кадра");}
            int skip=Math.Clamp((int)Math.Floor((start-first).TotalSeconds),0,count-1);
            int length=Math.Clamp((int)Math.Ceiling((end-first).TotalSeconds)-skip,1,count-skip);
            return Task.Run(()=>VideoTools.Remux(current.Name,name,skip,length));
        }
    }
}
