namespace Recorder;
public partial class MainWindow
{
    static Visibility ShowIf(bool value)=>value?Visibility.Visible:Visibility.Collapsed;
    static Brush ColorOf(string value)=>(Brush)new BrushConverter().ConvertFromString(value)!;
    static readonly Brush grey=ColorOf("#A1A5B6"), red=ColorOf("#FF717A"), green=ColorOf("#5BDBAF"), amber=ColorOf("#FCC67E");
    string summary="";
    void Refresh(){
        var s=run?.State;
        bool active=s?.Recording==true;
        bool selected=Target!=null;
        var cfg=run?.Options??config;
        var p=cfg.Video;
        previewWanted=IsVisible&&WindowState!=WindowState.Minimized;
        var buffered=run?.Film.Buffered??0;
        var countdown=s?.Deadline is {} end?Math.Max(0,(int)Math.Ceiling((end-run!.Now).TotalSeconds)):-1;
        string status=busy?"Завершение…":testing?"Проверка окна":run?.Video.Minimized==true?"Окно свёрнуто":
            active?(s!.Manual?"Ручная запись":countdown>=0?"Дозапись":"Идёт запись"):
            !selected?(WindowsList.Items.Count==0?"Ожидание Vataga":"Выберите окно"):
            run==null?"Автозапись выключена":buffered<cfg.Before?"Заполнение буфера":run.Confirmed?"События поступают":"Ожидание новых событий";
        if(active && !s!.Manual && countdown==0)status="Сохранение";
        Status.Text=status;
        Light.Fill=active?red:run==null?grey:run.Confirmed&&buffered>=cfg.Before?green:amber;
        Elapsed.Text=run?.Since is {} since?(run.Now-since).ToString(@"hh\:mm\:ss"):"";
        tray.Text=$"Vataga Recorder • {status} {Elapsed.Text}".Trim();
        Auto.IsChecked=config.Automatic;
        Auto.IsEnabled=ready&&selected&&!testing&&!busy&&!(run!=null&&!cfg.Automatic);
        WindowsList.IsEnabled=run==null&&!busy&&!testing;
        Gear.IsEnabled=!testing&&ready&&!busy;
        MainAction.IsEnabled=ready&&!testing&&!busy&&(selected||run!=null);
        MainAction.Content=active?s!.Manual?"■   Завершить вручную":"Ⅱ   Сохранить и приостановить":
            "●   Начать вручную"+(config.Hotkey.Length>0?"    "+config.Hotkey:"");
        MainAction.Style=(Style)FindResource(active?typeof(Button):"Primary");
        MainAction.ToolTip=active&&!s!.Manual?"Сохраняет ролик и отключает автозапись. Сделки не затрагиваются.":"Ручная запись";
        Empty.Visibility=ShowIf(Preview.Source==null);
        Probe.Visibility=ShowIf(selected&&run==null&&!testing&&livePreview==null);
        Intro.Text=testing||run!=null?"Подключение к окну…":selected?"Окно выбрано":WindowsList.Items.Count>0?"Выберите окно":"Откройте Vataga.terminal";
        Tip.Text=selected?"Для предзаписи включите автоматический режим":"Окна терминала появятся в списке справа";
        SourceTag.Visibility=ShowIf(Preview.Source!=null);
        TagText.Text=run==null?livePreview!=null?"Прямой эфир · без записи":"Проверочный кадр":run.Video.Minimized||run.Video.StaticPicture?"Нет обновлений • проверьте Vataga":$"{run.Video.Width} × {run.Video.Height}   •   {p.Fps} кадр/с";
        Audio.Text=!p.Sound?"Без звука":run==null?"Только Vataga":run.Video.AudioActive?"Только Vataga":run.Video.SoundError!=null?"Без звука • недоступен":"Проверка…";
        Audio.ToolTip=run?.Video.SoundError;
        Timing.Visibility=ShowIf(!active);
        Active.Visibility=ShowIf(active);
        var text=active?string.Join("\n",s!.Positions.Select(x=>x.Symbol+"   "+(x.Quantity>0?"Лонг ↗":"Шорт ↘"))):"";
        if(active&&text=="")text=s!.Manual?"Запись удерживается вручную":"Все позиции закрыты";
        if(summary!=text){
            summary=text;Positions.Children.Clear();
            if(s?.Positions.Count>0)Positions.Children.Add(new TextBlock{Text="Открытые позиции   "+s.Positions.Count,FontWeight=FontWeights.SemiBold});
            foreach(var line in text.Split('\n'))Positions.Children.Add(new TextBlock{Text=line,Margin=new Thickness(0,6,0,0),Foreground=line.EndsWith("↗")?green:line.EndsWith("↘")?red:grey});
        }
        Bar.Maximum=Math.Max(1,cfg.Before);
        Bar.Value=buffered;
        Seconds.Text=run==null?"":$"{Math.Min(buffered,cfg.Before)} / {cfg.Before} с";
        Buffer.Text=run==null?"Буфер выключен":cfg.Before==0?"Без предзаписи":buffered>=cfg.Before?"Буфер заполнен":"Заполнение буфера";
        if(countdown>=0&&s?.Manual!=true){
            Buffer.Text=countdown==0?"Проверка журнала":"До сохранения";Seconds.Text=countdown+" с";Bar.Maximum=Math.Max(1,cfg.After);Bar.Value=countdown;
        }
        if(active&&s!.Manual&&s.Positions.Count>0){Buffer.Text="Запись также удерживает сделка";Seconds.Text="";}
        Quality.Text=$"{(p.Limit?"До 1080p":"Размер окна")}   ·   {p.Fps} кадр/с   ·   H.264 {(p.Software?"CPU":"NVENC")}   ·   {(p.Software?"CRF":"QP")} {p.Qp}";
        if(tick%20==0)try{
            var d=new DriveInfo(Path.GetPathRoot(cfg.Folder)!);
            Free.Text=$"Свободно {d.AvailableFreeSpace/1073741824d:N1} ГБ";
            Free.Foreground=d.AvailableFreeSpace<2147483648?amber:grey;
        }catch{Free.Text="Проверьте папку";}
    }
    readonly List<(string path,string root)> queue=[];
    readonly HashSet<string> repairing=[];
    string[] damaged=[];
    int generation;
    void SaveJob(Task<string> file,string root){
        var job=Done(file,root);
        jobs.Add(job);jobs.RemoveAll(t=>t.IsCompleted);
    }
    async Task Done(Task<string> file,string root){
        try{
            var path=await file;
            if(quitting)return;
            if(config.Prompt){
                queue.Add((path,root));
                Balloon("Запись сохранена","Нажмите, чтобы выбрать имя и папку.");
                if(IsVisible&&IsActive&&!modal&&!testing&&!busy&&run?.State.Recording!=true)
                    _=Dispatcher.InvokeAsync(()=>{if(IsActive&&queue.Count>0&&!modal&&!quitting)Resolve(this,new());});
            }
        }catch(Exception e){Warn("Не удалось завершить ролик. "+e.Message);}
        finally{if(!quitting)RefreshFiles();}
    }
    void Resolve(object sender,RoutedEventArgs e){
        if(queue.Count>0)Rename(queue[0].path,queue[0].root);
    }
    void Rename(string path,string root){
        if(modal||quitting)return;
        if(!File.Exists(path)){queue.RemoveAll(q=>q.path==path);Warn("Файл перемещён или удалён.");RefreshFiles();return;}
        modal=true;
        try{
            var dialog=new NameDialog(path,root,config.Prompt){Owner=this};
            dialog.ShowDialog();
            config=config with{Prompt=dialog.Prompt};Persist();
            queue.RemoveAll(q=>q.path==path);
        }catch(Exception ex){Warn(ex.Message);}
        finally{modal=false;RefreshFiles();}
    }
    void OpenFolder(object sender,RoutedEventArgs e){
        try{Directory.CreateDirectory(config.Folder);Open(config.Folder);}catch(Exception ex){Warn(ex.Message);}
    }
    void Open(string path){
        try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();}catch(Exception e){Warn(e.Message);}
    }
    async void Repair(object sender,RoutedEventArgs e){
        foreach(var path in damaged){
            if(!repairing.Add(path))continue;
            try{await Done(VideoTools.Recover(path),Path.GetDirectoryName(path)!);}
            finally{repairing.Remove(path);}
        }
    }
    void RefreshFiles(){
        int version=++generation;
        var root=config.Folder;
        FolderLabel.Text=root;
        Pending.Visibility=ShowIf(queue.Count>0);
        Pending.Content="Имя и папка  ·  "+queue.Count;
        Clips.Children.Clear();
        damaged=[];
        NoClips.Visibility=Visibility.Visible;
        Recover.Visibility=Visibility.Collapsed;
        if(!Directory.Exists(root))return;
        try{
            damaged=Directory.GetFiles(root,"Vataga-*.partial").Where(p=>
                System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p),@"\AVataga-[0-9a-fA-F]{32}\.partial\z")
                && !repairing.Contains(p)&&CanRead(p)).ToArray();
            Recover.Visibility=ShowIf(damaged.Length>0);
            var options=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden};
            var recent=Library.Folders(root).Select(f=>Path.Combine(root,f)).Prepend(root)
                .SelectMany(d=>new DirectoryInfo(d).EnumerateFiles("*.mp4",options))
                .Where(f=>!f.Name.EndsWith(".working.mp4",StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(20).ToArray();
            NoClips.Visibility=ShowIf(recent.Length==0);
            List<(string,Image,TextBlock)> details=[];
            foreach(var file in recent){
                var path=file.FullName;
                var row=new DockPanel{Margin=new Thickness(0,6,0,6)};
                var edit=new Button{Content="•••",ToolTip="Изменить имя и папку",Style=(Style)FindResource("Flat")};
                edit.Click+=(_,_)=>Rename(path,root);
                DockPanel.SetDock(edit,Dock.Right);row.Children.Add(edit);
                TextBlock Column(string value,int width){
                    var block=new TextBlock{Text=value,Width=width,VerticalAlignment=VerticalAlignment.Center,Foreground=grey,FontSize=14};
                    DockPanel.SetDock(block,Dock.Right);row.Children.Add(block);return block;
                }
                Column($"{file.Length/1048576d:N1} МБ",99);
                var time=Column("—",85);
                Column(file.LastWriteTime.ToString("dd.MM.yyyy   HH:mm"),165);
                var play=new Button{Style=(Style)FindResource("Flat"),HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(0),ToolTip=path};
                var b=new DockPanel();
                var thumb=new Image{Stretch=Stretch.UniformToFill,Opacity=.68};
                var box=new Grid{Width=81,Height=46,ClipToBounds=true,Background=ColorOf("#262731")};
                box.Children.Add(thumb);
                box.Children.Add(new TextBlock{Text="▶",Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center});
                b.Children.Add(box);
                b.Children.Add(new TextBlock{Text=Path.GetFileNameWithoutExtension(path),FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(15,0,9,0),VerticalAlignment=VerticalAlignment.Center});
                play.Content=b;play.Click+=(_,_)=>Open(path);row.Children.Add(play);
                Clips.Children.Add(new Border{BorderBrush=(Brush)FindResource("Rule"),BorderThickness=new Thickness(0,1,0,0),Child=row});
                details.Add((path,thumb,time));
            }
            _=LoadDetails(details,version);
        }catch(Exception ex){Warn(ex.Message);}
    }
    static bool CanRead(string path){
        try{using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);return f.Length>0;}catch{return false;}
    }
    async Task LoadDetails(List<(string path,Image image,TextBlock duration)> rows,int version){
        foreach(var (path,image,duration) in rows){
            if(version!=generation||quitting)return;
            try{
                double seconds=await VideoTools.Duration(path);
                duration.Text=TimeSpan.FromSeconds(seconds).ToString(seconds>=3600?@"hh\:mm\:ss":@"mm\:ss");
                using var proc=Process.Start(VideoTools.Info("ffmpeg","-ss","0","-i",path,"-vf","scale=180:-2","-frames:v","1","-c:v","mjpeg","-f","image2pipe","pipe:1"))!;
                using var ms=new MemoryStream();
                try{await Task.WhenAll(proc.StandardError.ReadToEndAsync(),proc.StandardOutput.BaseStream.CopyToAsync(ms),proc.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(10));}
                finally{if(!proc.HasExited)proc.Kill();}
                if(ms.Length==0)continue;
                ms.Position=0;image.Source=BitmapFrame.Create(ms,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            }catch{duration.Text="—";}
        }
    }
}
