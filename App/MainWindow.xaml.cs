using System.Windows.Threading;
using Forms=System.Windows.Forms;
namespace Recorder;
public partial class MainWindow:Window
{
    Settings config=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(200)};
    readonly EventWaitHandle show=new(false,EventResetMode.AutoReset,@"Local\VatagaRecorder.Show");
    readonly Forms.NotifyIcon tray=new();
    readonly List<Task> jobs=[];
    readonly bool testMode;
    Keys? keys;
    RecordingRun? run;
    Target? Target=>WindowsList.SelectedItem as Target;
    bool busy,quitting,modal,testing,ready,reminded,pictureAlert;
    int tick,previewLoading;
    string? lastWarning;
    bool nvenc;
    public MainWindow(bool selfTest){
        testMode=selfTest;
        InitializeComponent();
        if(selfTest){ShowActivated=false;ShowInTaskbar=false;}
        Loaded+=Initialize;
        Closing+=(_,e)=>{
            if(testMode||quitting)return;
            e.Cancel=true;StopPreview();Hide();
            Balloon("Приложение в трее","Для полного выхода нажмите правой кнопкой на значок и выберите «Выход».");
        };
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized&&!testMode){StopPreview();Hide();}};
    }
    async void Initialize(object sender,RoutedEventArgs args){
        if(testMode){await SelfTest();return;}
        try{
            try{config=Settings.Load() with {Automatic=false};}catch(Exception e){Warn("Настройки не прочитаны. "+e.Message);}
            ConfigureTray();
            var hwnd=new WindowInteropHelper(this).Handle;
            keys=new(hwnd,Hotkey);
            HwndSource.FromHwnd(hwnd).AddHook(keys.Hook);
            Apply();
            RefreshFiles();
            nvenc=await Capture.CanEncode();
            if(!nvenc&&!config.Video.Software)Warn("NVENC недоступен. Выберите программный кодировщик в настройках видео.");
            ready=true;
            Scan();
            timer.Tick+=Tick;
            timer.Start();
            Refresh();
        }catch(Exception e){Warn(e.Message);}
    }
    void ConfigureTray(){
        tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application;
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть",null,(_,_)=>Reveal());
        menu.Items.Add("Ручная запись • старт / стоп",null,(_,_)=>Hotkey(1));
        menu.Items.Add("Сохранить и приостановить",null,async(_,_)=>await Pause());
        menu.Items.Add("Открыть папку",null,(_,_)=>OpenFolder(this,new()));
        menu.Items.Add("Выход",null,async(_,_)=>await Quit());
        tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(_,_)=>Reveal();
        tray.BalloonTipClicked+=(_,_)=>{Reveal();if(queue.Count>0)Resolve(this,new());};
        tray.Text="Vataga Recorder";tray.Visible=true;
    }
    void Reveal(){Show();WindowState=WindowState.Normal;Activate();}
    void Balloon(string title,string body){if(tray.Visible)tray.ShowBalloonTip(4500,title,body,Forms.ToolTipIcon.Info);}
    void Warn(string message){
        if(string.IsNullOrWhiteSpace(message))return;
        NoticeText.Text=message;Notice.ToolTip=message;Notice.Visibility=Visibility.Visible;
        if(!IsVisible)Balloon("Vataga Recorder",message[..Math.Min(message.Length,190)]);
    }
    void Dismiss(object sender,RoutedEventArgs e)=>Notice.Visibility=Visibility.Collapsed;
    void Apply(){
        Auto.IsChecked=config.Automatic;
        Pre.Text=config.Before.ToString();Post.Text=config.After.ToString();
        FolderLabel.Text=config.Folder;
        if(keys!=null)Warn(keys.Register(config));
    }
    void Persist(){try{config.Save();}catch(Exception ex){Warn(ex.Message);}}
    async Task Quit(){
        if(quitting||busy||testing||modal){Reveal();return;}
        quitting=true;timer.Stop();StopPreview();
        await End();
        await Task.WhenAll(jobs.ToArray());
        keys?.Dispose();tray.Visible=false;tray.Dispose();show.Dispose();
        Application.Current.Shutdown();
    }
    void Scan(){
        if(run!=null||busy||testing)return;
        var old=Target;
        var list=Target.Find();
        if(old==null&&list.Count==0&&WindowsList.Items.Count==0)return;
        WindowsList.ItemsSource=list;
        WindowsList.SelectedItem=list.FirstOrDefault(x=>x.Handle==old?.Handle && x.Pid==old.Pid)??(list.Count==1?list[0]:null);
    }
    void Rescan(object sender,RoutedEventArgs e){Scan();Refresh();}
    void SourceChanged(object sender,SelectionChangedEventArgs e){
        StopPreview();
        if(ready&&config.Automatic&&run==null&&!busy&&!testing){
            config=config with{Automatic=false};
            Warn("Проверьте выбранное окно и включите автозапись.");
        }
        Refresh();
    }
    void CheckFolder(string folder){
        if(!Path.IsPathFullyQualified(folder))throw new IOException("Выберите полную папку сохранения.");
        Directory.CreateDirectory(folder);
        using var probe=new FileStream(Path.Combine(folder,$".vataga-{Guid.NewGuid():N}"),FileMode.CreateNew,
            FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
    }
    void Start(bool manual){
        if(run!=null||busy||testing||quitting||!ready)return;
        if(Target is not {} target){Warn("Сначала выберите окно Vataga.terminal.");return;}
        try{
            if(!config.Video.Software&&!nvenc)throw new IOException("В настройках выберите программный кодировщик.");
            StopPreview();CheckFolder(config.Folder);
            lastWarning=null;reminded=false;pictureAlert=false;
            run=new RecordingRun(target,config,SaveJob,ShowFrame);
            run.Poll();
            if(manual)run.Manual(true);
        }catch(Exception e){Warn(e.Message);_=Pause();}
    }
    volatile bool previewWanted;
    void ShowFrame(byte[] pixels,int w,int h){
        if(!previewWanted||Interlocked.Exchange(ref previewLoading,1)!=0)return;
        var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4);
        image.Freeze();
        Dispatcher.InvokeAsync(()=>{
            if(run!=null||testing||livePreview!=null){Preview.Source=image;Empty.Visibility=Visibility.Collapsed;}
            Interlocked.Exchange(ref previewLoading,0);
        },DispatcherPriority.Background);
    }
    async Task End(){
        if(run==null||busy)return;
        busy=true;
        var current=run;
        try{await current.Shutdown();}catch(Exception ex){Warn(ex.Message);}
        finally{
            run=null;busy=false;Preview.Source=null;Refresh();
        }
    }
    async Task Pause(){
        if(busy||testing)return;
        config=config with{Automatic=false};Auto.IsChecked=false;Persist();
        await End();
        Refresh();
    }
    async void ToggleAuto(object sender,RoutedEventArgs e){
        if(Auto.IsChecked!=true){await Pause();return;}
        if(run!=null){Auto.IsChecked=false;Warn("Сначала завершите ручную запись.");return;}
        if(Target==null){Auto.IsChecked=false;Warn("Сначала выберите рабочее окно Vataga.");return;}
        config=config with{Automatic=true};Persist();
        if(Target!=null)Start(false);
        Refresh();
    }
    async void ActionClicked(object sender,RoutedEventArgs e){
        if(run?.State is {Recording:true,Manual:false})await Pause();else Hotkey(1);
    }
    async void Hotkey(int cmd){
        if(busy||quitting||testing||!ready)return;
        try{
            bool old=run?.State.Manual==true;
            bool next=cmd==1?!old:cmd==2;
            if(old==next)return;
            if(run==null)Start(true);
            else if(!next&&!run.Options.Automatic)await End();
            else run.Manual(next);
            Refresh();
        }catch(Exception e){Warn(e.Message);await Pause();}
    }
    async void Tick(object? sender,EventArgs args){
        if(busy||quitting)return;
        try{
            if(show.WaitOne(0))Reveal();
            if(++tick%10==0 && run==null&&!testing&&!WindowsList.IsDropDownOpen&&!modal){
                if(Target is not {} choice || !Target.Find().Any(x=>x.Handle==choice.Handle&&x.Pid==choice.Pid))Scan();
            }
            if(run!=null){
                if(run.Pump.IsCompleted){
                    Warn("Захват прерван. Проверьте окно терминала.");
                    await Pause();return;
                }
                run.Poll();
                bool stale=run.Video.StaticPicture||run.Video.Minimized;
                if(stale&&!pictureAlert)Warn("Картинка не меняется. Проверьте, что окно Vataga видно и график обновляется.");
                pictureAlert=stale;
                if(run.Warning!=null&&lastWarning!=run.Warning){lastWarning=run.Warning;Warn(lastWarning);}
                if(run.Since is {} since){
                    if(!reminded && (run.Now-since).TotalMinutes>=30){reminded=true;Balloon("Запись длится более 30 минут","Проверьте открытые позиции.");}
                }else reminded=false;
                if(!run.State.Recording&&run.RequiresRestart(config)){
                    await End();if(config.Automatic)Start(false);
                }
            }
            Refresh();
        }catch(Exception e){Warn(e.Message);await Pause();}
    }
    void SaveTimes(object sender,KeyboardFocusChangedEventArgs e)=>SetIntervals(0,0);
    void ChangeTime(object sender,RoutedEventArgs e){
        var tag=(string)((Button)sender).Tag;
        int n=tag[1]=='+'?1:-1;
        SetIntervals(tag[0]=='b'?n:0,tag[0]=='a'?n:0);
    }
    void SetIntervals(int b,int a){
        if(!ready||busy)return;
        int Read(TextBox t,int last,int delta)=>Math.Clamp((int.TryParse(t.Text,out var n)?Math.Clamp(n,0,120):last)+delta,0,120);
        var cfg=config with{Before=Read(Pre,config.Before,b),After=Read(Post,config.After,a)};
        Pre.Text=cfg.Before.ToString();Post.Text=cfg.After.ToString();
        if(config!=cfg){config=cfg;Persist();}
    }
    void Configure(object sender,RoutedEventArgs e){
        if(modal||busy||testing)return;
        modal=true;
        keys?.Dispose();
        try{
            Preferences? dialog=null;
            dialog=new Preferences(config,Preview.Source,async (p,f)=>{
                var path=await TestCapture(p,f,false);
                dialog!.TestInfo=testInfo;
                return path;
            }){Owner=this};
            if(dialog.ShowDialog()==true){
                CheckFolder(dialog.Result.Folder);
                config=dialog.Result with{Automatic=config.Automatic};Persist();
                if(run?.State.Recording==true)Warn("Новые параметры записи применятся после текущего ролика.");
            }
        }catch(Exception ex){Warn(ex.Message);}
        finally{modal=false;Apply();RefreshFiles();Refresh();}
    }
    string testInfo="";
    CancellationTokenSource? livePreview;
    void HidePreview(object sender,RoutedEventArgs args)=>StopPreview();
    void StopPreview(){
        livePreview?.Cancel();livePreview=null;
        if(run==null)Preview.Source=null;
        EndPreview.Visibility=Visibility.Collapsed;
    }
    async void PreviewOnce(object sender,RoutedEventArgs args){
        if(Target is not {} t||livePreview!=null||run!=null)return;
        using var cts=new CancellationTokenSource();
        livePreview=cts;
        var cap=new Capture(t.Handle,t.Pid,config.Video,new Film(0)){Preview=ShowFrame};
        EndPreview.Visibility=Visibility.Visible;
        try{await cap.Run(cts.Token,true);}catch(Exception e){if(!cts.IsCancellationRequested)Warn(e.Message);}
        finally{if(livePreview==cts)StopPreview();}
    }
    async Task<string> TestCapture(Profile profile,string folder,bool preview){
        if(Target is not {} t)throw new IOException("Откройте и выберите окно Vataga.");
        if(busy||testing||run!=null)throw new IOException("Для теста сначала выключите автозапись и завершите ручную запись.");
        if(!profile.Software&&!nvenc)throw new IOException("Выберите программный кодировщик.");
        if(!preview)CheckFolder(folder);
        StopPreview();testing=true;previewWanted=true;Refresh();
        try{
            var film=new Film(0);
            var cap=new Capture(t.Handle,t.Pid,profile,film){Preview=ShowFrame};
            using var cancel=new CancellationTokenSource();
            var task=cap.Run(cancel.Token);
            try{
                if(!preview)film.Begin(folder,DateTimeOffset.UtcNow);
                for(int i=0;i<100&&cap.Epoch==default&&!task.IsCompleted;i++)await Task.Delay(100);
                await Task.WhenAny(task,Task.Delay(preview?550:10000));
            }finally{cancel.Cancel();await task;}
            testInfo=$"Задержек кадров: {cap.Missed} · "+(cap.AudioActive?"Звук Vataga":"Без звука")+
                (!cap.PictureChanged?" · Кадр не менялся, проверьте окно":"");
            return preview?"":await film.Finish(cap.Epoch,DateTimeOffset.UtcNow,"Тест_"+DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        }finally{testing=false;Refresh();}
    }
}
