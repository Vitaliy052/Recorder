using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Recorder;

public sealed record Profile(int Fps=30,int Qp=21,bool Limit=false,bool Software=false,bool Sound=false,bool Cursor=true);

public sealed class Capture(nint hwnd,int pid,Profile profile,Film film)
{
    const string Native="VatagaNative.dll";
    [DllImport(Native)] static extern int OpenVideo(nint hwnd,int pid,int cursor,int limit,out nint video,out int width,out int height);
    [DllImport(Native)] static extern unsafe int ReadVideo(nint video,byte* target);
    [DllImport(Native)] static extern void CloseVideo(nint video);
    [DllImport(Native)] static extern void Stats(nint video,[Out] long[] target);
    public long[] Stages=new long[9];
    [DllImport(Native)] static extern int OpenAudio(int pid,out nint audio);
    [DllImport(Native)] static extern unsafe int ReadAudio(nint audio,byte* target,int capacity);
    [DllImport(Native)] static extern void CloseAudio(nint audio);
    [DllImport("combase.dll")] static extern int RoInitialize(int type);
    [DllImport("combase.dll")] static extern void RoUninitialize();
    public Action<byte[],int,int>? Preview;
    public volatile bool AudioActive, Minimized;
    public volatile bool StaticPicture;
    public bool PictureChanged { get; private set; }
    public int Width,Height, Missed;
    public long GrabMs, PipeMs, Calls, Fresh;
    public DateTimeOffset Epoch {get;private set;}
    public string? SoundError;
    public static async Task<bool> CanEncode(){
        try{
            await VideoTools.Run("ffmpeg","-f","lavfi","-i","testsrc2=s=320x240:r=30","-frames:v","5","-c:v","h264_nvenc","-qp","18","-f","null","-");
            return true;
        }catch{return false;}
    }
    Process StartEncoder(string video,string? audio){
        var info=VideoTools.Info("ffmpeg","-nostdin","-probesize","32","-analyzeduration","0","-f","rawvideo","-pix_fmt","bgra",
            "-video_size",$"{Width}x{Height}","-framerate",profile.Fps.ToString(),"-i",video);
        void Add(params string[] args){foreach(var a in args)info.ArgumentList.Add(a);}
        if(audio!=null)Add("-thread_queue_size","128","-probesize","32","-analyzeduration","0","-f","s16le","-ar","48000","-ac","2","-i",audio);
        Add("-map","0:v:0");
        if(audio!=null)Add("-map","1:a:0","-c:a","aac","-b:a","192k");
        if(profile.Software)Add("-c:v","libx264","-preset","veryfast","-tune","zerolatency","-crf",profile.Qp.ToString(),"-pix_fmt","yuv420p","-sc_threshold","0");
        else Add("-c:v","h264_nvenc","-preset","p4","-tune","ll","-rc","constqp","-qp",profile.Qp.ToString(),"-profile:v","high","-forced-idr","1");
        Add("-bf","0","-g",profile.Fps.ToString(),"-force_key_frames","expr:gte(t,n_forced*1)",
            "-movflags","+frag_keyframe+empty_moov+default_base_moof","-flush_packets","1","-f","mp4","pipe:1");
        return Process.Start(info) ?? throw new IOException("FFmpeg не запущен");
    }

    // One PCM frame per channel per clock tick. Supply silence when the process has no active streams.
    unsafe void AudioLoop(nint source,NamedPipeServerStream pipe,Stopwatch clock,CancellationToken token){
        int init=RoInitialize(1);
        try{
            byte[] data=new byte[192000];
            long sent=0;
            while(!token.IsCancellationRequested){
                int n=0;
                if(AudioActive){
                    fixed(byte* ptr=data)n=ReadAudio(source,ptr,data.Length);
                    if(n<0){SoundError=$"Сбой звука 0x{n:X8}";AudioActive=false;n=0;}
                }
                int due=(int)Math.Min(data.Length,Math.Max(0,(long)(clock.Elapsed.TotalSeconds*48000)*4-sent));
                if(due>n+19200){Array.Clear(data,n,due-n);n=due;}
                if(n>0){pipe.Write(data,0,n);sent+=n;}
                Thread.Sleep(10);
            }
        }catch(Exception e){AudioActive=false;SoundError=e.Message;}
        finally{pipe.Dispose();if(init>=0)RoUninitialize();}
    }
    public Task Run(CancellationToken token)=>Task.Factory.StartNew(()=>Pump(token),CancellationToken.None,
        TaskCreationOptions.LongRunning,TaskScheduler.Default);

    void Pump(CancellationToken token){
        nint video=0,audio=0;
        int init=RoInitialize(1);
        try{
            Marshal.ThrowExceptionForHR(init);
            if(hwnd==0||pid<=0)throw new IOException("Выберите окно Vataga");
            Marshal.ThrowExceptionForHR(OpenVideo(hwnd,pid,profile.Cursor?1:0,profile.Limit?1:0,out video,out Width,out Height));
            byte[] frame=new byte[checked(Width*Height*4)];
            unsafe int Grab(byte[] output){
                fixed(byte* ptr=output){
                    var n=ReadVideo(video,ptr);
                    if(n<0)throw new IOException($"Потеря окна Vataga (0x{n:X8})");
                    Minimized=n==2;
                    return n;
                }
            }
            var warm=Stopwatch.StartNew();
            while(Grab(frame)!=1){
                if(token.IsCancellationRequested)return;
                if(warm.Elapsed.TotalSeconds>5)throw new IOException("Нет кадров. Разверните окно Vataga.");
                Thread.Sleep(15);
            }
            if(profile.Sound){
                int hr=OpenAudio(pid,out audio);
                AudioActive=hr>=0&&audio!=0;
                if(!AudioActive)SoundError=$"Звук недоступен • 0x{hr:X8}";
            }
            string pipeName="Vataga-"+Guid.NewGuid().ToString("N");
            using var pipe=AudioActive?new NamedPipeServerStream(pipeName,PipeDirection.Out,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,65536,65536):null;
            using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
            using var input=new NamedPipeServerStream(pipeName+"-v",PipeDirection.Out,1,PipeTransmissionMode.Byte,
                PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous,0,Math.Min(frame.Length*2,16777216));
            using var encoder=StartEncoder(@"\\.\pipe\"+pipeName+"-v",pipe==null?null:@"\\.\pipe\"+pipeName);
            var err=encoder.StandardError.ReadToEndAsync();
            using var watchdog=token.Register(()=>{_=KillAfter(encoder);});
            int index=0;
            Epoch=DateTimeOffset.UtcNow;
            var clock=Stopwatch.StartNew();
            var reader=Mp4.Read(encoder.StandardOutput.BaseStream,h=>film.Header=h,part=>film.Push(Epoch.AddSeconds(index++),part));
            _=reader.ContinueWith(_=>{
                try{if(!encoder.HasExited)encoder.Kill();}catch(InvalidOperationException){}
            },CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
            var sound=pipe==null?Task.CompletedTask:Task.Run(async ()=>{
                try{await pipe.WaitForConnectionAsync(cts.Token);AudioLoop(audio,pipe,clock,cts.Token);}
                catch(OperationCanceledException){}
            });
            // Read back GPU frames independently of FFmpeg's input buffering. The writer
            // owns its current buffer until the complete frame has crossed the pipe.
            byte[]? next=null;
            object gate=new();
            Queue<byte[]> free=new([new byte[frame.Length],new byte[frame.Length]]);
            var producer=Task.Factory.StartNew(()=>{
                int hr=RoInitialize(1);
                try{
                    while(!cts.IsCancellationRequested){
                        byte[] work;
                        lock(gate)work=free.Dequeue();
                        var mark=clock.ElapsedMilliseconds;
                        int result=Grab(work);
                        GrabMs+=clock.ElapsedMilliseconds-mark;
                        Calls++;
                        lock(gate){
                            if(result==1){
                                Fresh++;
                                if(next!=null)free.Enqueue(next);
                                next=work;
                            }else free.Enqueue(work);
                        }
                        Thread.Sleep(result==1?Math.Max(1,650/profile.Fps):2);
                    }
                }finally{if(hr>=0)RoUninitialize();}
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            try{
                input.WaitForConnectionAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
                long rendered=0,lastPreview=-1,changed=0;
                uint? lastSample=null;
                while(!token.IsCancellationRequested){
                    if(reader.IsCompleted){reader.GetAwaiter().GetResult();throw new IOException("Поток остановлен");}
                    var target=(long)(clock.Elapsed.TotalSeconds*profile.Fps);
                    if(rendered>target){Thread.Sleep(1);continue;}
                    if(target-rendered>profile.Fps*3)throw new IOException("Кодировщик отстаёт. Уменьшите частоту кадров.");
                    if(producer.IsCompleted)producer.GetAwaiter().GetResult();
                    lock(gate){
                        if(next!=null){free.Enqueue(frame);frame=next;next=null;}
                        else if(target>rendered+2)Missed++;
                    }
                    if(lastPreview<0||clock.ElapsedMilliseconds-lastPreview>250){
                        // Sample the frame even with the UI in the tray. A static desktop
                        // compositor may supply frames while the selected window stops drawing.
                        uint sample=0;
                        for(int i=0;i<frame.Length-4;i+=188)
                            sample=unchecked(sample*31+BitConverter.ToUInt32(frame,i));
                        if(lastSample!=sample){
                            if(lastSample!=null)PictureChanged=true;
                            lastSample=sample;changed=clock.ElapsedMilliseconds;
                        }
                        StaticPicture=clock.ElapsedMilliseconds-changed>=10000;
                        Preview?.Invoke(frame,Width,Height);lastPreview=clock.ElapsedMilliseconds;
                    }
                    var mark=clock.ElapsedMilliseconds;
                    input.Write(frame);rendered++;
                    PipeMs+=clock.ElapsedMilliseconds-mark;
                }
            }catch(IOException)when(token.IsCancellationRequested){}
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            finally{
                cts.Cancel();
                try{input.Close();}catch(IOException){}
                if(!encoder.WaitForExit(5000))encoder.Kill();
                sound.GetAwaiter().GetResult();
                producer.GetAwaiter().GetResult();
                reader.GetAwaiter().GetResult();
                var error=err.GetAwaiter().GetResult().Trim();
                if(encoder.ExitCode!=0&&error.Length!=0)throw new IOException(error[..Math.Min(error.Length,550)]);
            }
        }finally{
            film.Complete();
            if(audio!=0)CloseAudio(audio);
            if(video!=0){Stats(video,Stages);CloseVideo(video);}
            if(init>=0)RoUninitialize();
        }
    }
    static async Task KillAfter(Process p){
        await Task.Delay(7500);
        try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}
    }
}
