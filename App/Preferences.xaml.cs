namespace Recorder;

public partial class Preferences : Window
{
    readonly Func<Profile,string,Task<string>> test;
    static readonly Profile[] presets = [new(30,24,true), new(30,21), new(60,12)];
    string? clip;
    public Settings Result { get; private set; }
    public string TestInfo { get; set; } = "";

    public Preferences(Settings initial, ImageSource? preview, Func<Profile,string,Task<string>> test)
    {
        this.test = test;
        Result = initial;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        SetQuality(initial.Video);
        Encoder.SelectedIndex = initial.Video.Software ? 1 : 0;
        Pointer.IsChecked = initial.Video.Cursor;
        FullColor.IsChecked=initial.Video.FullColor;
        Sound.IsChecked = initial.Video.Sound;
        Folder.Text = initial.Folder;
        Ask.IsChecked = initial.Prompt;
        SwitchKey.Text = initial.Hotkey;
        StartKey.Text = initial.StartKey;
        StopKey.Text = initial.StopKey;
        Loaded += (_,_) => { ShowFrame(preview,"Источник"); Highlight(this,new RoutedEventArgs()); };
        DpiChanged += (_,_) => ScaleFrame();
        Closing += (_,e) => { if (!IsEnabled) e.Cancel = true; };
    }

    void ScaleFrame()
    {
        if (Still.Source is not BitmapSource frame) return;
        var dpi = VisualTreeHelper.GetDpi(Still);
        Still.Width = frame.PixelWidth / dpi.DpiScaleX;
        Still.Height = frame.PixelHeight / dpi.DpiScaleY;
    }

    void ShowFrame(ImageSource? image,string caption)
    {
        Still.Source = image;
        Empty.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
        ScaleFrame();
        Details.Text = image is BitmapSource b ? $"{caption}   ·   {b.PixelWidth} × {b.PixelHeight}" : "";
    }

    void SetQuality(Profile profile)
    {
        Frames.SelectedIndex = profile.Fps == 60 ? 1 : 0;
        Resolution.SelectedIndex = profile.Limit ? 1 : 0;
        Quality.Text = profile.Qp.ToString();
    }

    void Preset(object sender,RoutedEventArgs e) =>
        SetQuality(presets[Profiles.Children.IndexOf((Button)sender)]);

    void Highlight(object sender,RoutedEventArgs e)
    {
        QualityLabel.Text = Encoder.SelectedIndex == 1 ? "Качество (CRF)" : "Качество (QP)";
        int.TryParse(Quality.Text,out int value);
        var selected = new Profile(Frames.SelectedIndex == 1 ? 60 : 30,value,Resolution.SelectedIndex == 1);
        Custom.Visibility = presets.Contains(selected)?Visibility.Collapsed:Visibility.Visible;
        for (int i=0; i<presets.Length; i++) {
            var button = (Button)Profiles.Children[i];
            if (selected == presets[i]) button.SetResourceReference(StyleProperty,"Primary");
            else button.ClearValue(StyleProperty);
        }
    }

    void Step(int amount) => Quality.Text = int.TryParse(Quality.Text,out int value)
        ? Math.Clamp(Math.Clamp(value,0,51)+amount,0,51).ToString() : "21";
    void Decrease(object sender,RoutedEventArgs e) => Step(-1);
    void Increase(object sender,RoutedEventArgs e) => Step(1);

    Profile ReadProfile()
    {
        if (!int.TryParse(Quality.Text,out int qp) || qp is <0 or >51)
            throw new ArgumentException("Введите целое число от 0 до 51 в поле качества видео.");
        return new Profile(Frames.SelectedIndex == 1 ? 60 : 30,qp,Resolution.SelectedIndex == 1,
            Encoder.SelectedIndex == 1,Sound.IsChecked == true,Pointer.IsChecked == true,FullColor.IsChecked==true);
    }

    static async Task<BitmapSource> ExtractFrame(string path)
    {
        var info = VideoTools.Info("ffmpeg","-ss","2","-i",path,"-frames:v","1","-f","image2pipe","-vcodec","png","pipe:1");
        using var process = Process.Start(info)!;
        using var bytes = new MemoryStream();
        try {
            await Task.WhenAll(process.StandardError.ReadToEndAsync(),
                process.StandardOutput.BaseStream.CopyToAsync(bytes),process.WaitForExitAsync())
                .WaitAsync(TimeSpan.FromSeconds(20));
            if (process.ExitCode != 0 || bytes.Length == 0) throw new IOException();
            bytes.Position = 0;
            return BitmapFrame.Create(bytes,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        } finally { if (!process.HasExited) process.Kill(); }
    }

    async void Record(object sender,RoutedEventArgs e)
    {
        try {
            var video = ReadProfile();
            IsEnabled = false;
            Play.IsEnabled = false;
            clip = null;
            TestInfo = "";
            ShowFrame(null,"");
            Status.Text = "Идёт тестовая запись…";
            clip = await test(video,Folder.Text);
            Play.IsEnabled = true;
            var size = new FileInfo(clip).Length / 1048576d;
            ShowFrame(await ExtractFrame(clip),"Тест");
            Details.Text += $"   ·   {size:N1} МБ   {TestInfo}";
            Status.Text = "Тест сохранён. Проверьте читаемость цифр и плавность движения.";
        } catch (Exception ex) {
            Status.Text = clip == null ? "Тест не выполнен. " + ex.Message :
                "Тест сохранён. Не удалось показать кадр, откройте ролик.";
        } finally { IsEnabled = true; }
    }

    void OpenClip(object sender,RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(clip!) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { Status.Text = "Не удалось открыть ролик. Проверьте проигрыватель MP4."; }
    }

    void Browse(object sender,RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Folder.Text };
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    void Assign(object sender,KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Escape or Key.Tab || key == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt) return;
        e.Handled = true;
        var field = (TextBox)sender;
        if (key is Key.Delete or Key.Back && Keyboard.Modifiers == ModifierKeys.None) field.Clear();
        else if (Keys.Describe(key,Keyboard.Modifiers) is { Length: >0 } value) field.Text = value;
    }

    void Save(object sender,RoutedEventArgs e)
    {
        try {
            string[] keys = [SwitchKey.Text, StartKey.Text, StopKey.Text];
            if (keys.Where(k=>k.Length>0).GroupBy(k=>k).Any(group=>group.Count()>1))
                throw new ArgumentException("Назначьте разные сочетания клавиш.");
            Result = Result with {
                Video = ReadProfile(), Folder = Folder.Text, Prompt = Ask.IsChecked == true,
                Hotkey = keys[0], StartKey = keys[1], StopKey = keys[2]
            };
            DialogResult = true;
        } catch (ArgumentException ex) { Status.Text = ex.Message; }
    }
}
