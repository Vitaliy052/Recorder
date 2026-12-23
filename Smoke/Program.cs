using Recorder;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;

static class Program{
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint hwnd,out int pid);
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
 [STAThread] static int Main(string[] args){
    try{
        if(args.Contains("check-live")){
            var handle=nint.Parse(args[1]);
            GetWindowThreadProcessId(handle,out int id);
            if(System.Diagnostics.Process.GetProcessById(id).ProcessName!="Vataga.terminal")return 2;
            VideoTools.DirectoryPath=Path.GetFullPath(".tools/ffmpeg-7.1-essentials_build/bin");
            var recording=new Film(45);
            var live=new Capture(handle,id,new Profile(30,10,false,false,true,false,true),recording);
            int seen=0,changed=0;
            byte[]? last=null;
            live.Preview=(b,w,h)=>{
              if(last!=null&&!b.AsSpan().SequenceEqual(last))changed++;
              last??=new byte[b.Length]; b.CopyTo(last,0);seen++;
            };
            using var timeout=new CancellationTokenSource(32500);
            var pump=live.Run(timeout.Token);
            for(int i=0;i<10;i++){
                Thread.Sleep(3000);
                Console.WriteLine($"{live.Width}x{live.Height} previews={seen}, changed={changed}, fresh={live.Fresh}, missed={live.Missed}, frozen={live.StaticPicture}");
            }
            pump.GetAwaiter().GetResult();
            var info=VideoTools.Info("ffmpeg","-i","pipe:0","-an","-vf","fps=2,scale=360:-2","-f","framemd5","pipe:1");
            info.RedirectStandardInput=true;
            using var decoder=System.Diagnostics.Process.Start(info)!;
            var stdout=decoder.StandardOutput.ReadToEndAsync();
            var stderr=decoder.StandardError.ReadToEndAsync();
            recording.CopyBuffer(decoder.StandardInput.BaseStream).GetAwaiter().GetResult();
            decoder.StandardInput.Close();
            decoder.WaitForExit();
            var hashes=stdout.Result.Split('\n').Where(s=>s.StartsWith("0,")).Select(s=>s.Split(',').Last()).ToArray();
            Console.WriteLine($"Decoded samples {hashes.Length}, unique {hashes.Distinct().Count()}, last 10s unique {hashes.TakeLast(20).Distinct().Count()}, audio {live.AudioActive}");
            return changed>10 && hashes.Length>=50 && hashes.TakeLast(20).Distinct().Count()>5 ?0:1;
        }
        RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
        var app=new Application();
        var label=new TextBlock{Foreground=Brushes.White,FontSize=22,Margin=new Thickness(25),Text="Тест захвата окна"};
        var win=new Window{Title="Проверка Vataga Recorder",Width=500,Height=220,Content=label,ShowActivated=false,
            Background=Brushes.MidnightBlue,ShowInTaskbar=false,Left=20,Top=30};
        if(args.Contains("large")){win.Width=1920;win.Height=1080;win.WindowStyle=WindowStyle.None;win.Left=-1630;win.Top=-990;}
        int code=1;
        win.Loaded+=async(_,_)=>{
          try{
            if(args.Contains("behind"))SetWindowPos(new WindowInteropHelper(win).Handle,1,0,0,0,0,19);
            var film=new Film(2);
            var folder=Path.GetFullPath(".tools/capture-test");
            VideoTools.DirectoryPath=Path.GetFullPath(".tools/ffmpeg-7.1-essentials_build/bin");
            var cap=new Capture(new WindowInteropHelper(win).Handle,Environment.ProcessId,
                new Profile(args.Contains("30")?30:60,18,false,args.Contains("cpu"),args.Contains("audio")),film);
            using var cancel=new CancellationTokenSource(10000);
            film.Begin(folder,DateTimeOffset.UtcNow);
            int previews=0;
            cap.Preview=(b,w,h)=>{if(b.Any(x=>x!=0))previews++;};
            var task=cap.Run(cancel.Token);
            for(int i=0;i<60&&!task.IsCompleted;i++){label.Text="Тест захвата окна   •   "+i;await Task.Delay(100);}
            cancel.Cancel();await task;
            Console.WriteLine(string.Join(" ",cap.Stages));
            Console.WriteLine($"Grab {cap.GrabMs} Pipe {cap.PipeMs} Calls {cap.Calls} fresh {cap.Fresh} time {(DateTimeOffset.UtcNow-cap.Epoch).TotalSeconds:F2}");
            Console.WriteLine($"sound={cap.AudioActive}, err={cap.SoundError}, blocks {film.Buffered}, frames {previews}, missed {cap.Missed}");
            var result=await film.Finish(cap.Epoch,DateTimeOffset.UtcNow,"Захват");
            double duration=await VideoTools.Duration(result);
            Console.WriteLine($"Video {cap.Width}x{cap.Height}, {duration:F2} s");
            if(previews>=5 && duration>3)code=0;
          }catch(Exception e){Console.Error.WriteLine(e);}
          finally{app.Shutdown(code);}
        };
        return app.Run(win);
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}
 }
}
