namespace Recorder;

public partial class NameDialog : Window
{
    readonly string root;
    string folder;
    string[] folders = [];
    public string FilePath { get; private set; }
    public bool Prompt => Ask.IsChecked == true;

    public NameDialog(string source, string root, bool prompt)
    {
        FilePath = source;
        this.root = root;
        folder = Path.GetRelativePath(root,Path.GetDirectoryName(source)!);
        if (folder == ".") folder = "";
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Ask.IsChecked = prompt;
        Original.Text = source;
        if (File.Exists(source))
            try { Original.Text += $"   ·   {new FileInfo(source).Length / 1048576d:N1} МБ"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Stem.Text = Path.GetFileNameWithoutExtension(source);
        RefreshFolders(this,new RoutedEventArgs());
        Loaded += (_,_) => { Stem.Focus(); Stem.SelectAll(); };
    }

    void RefreshFolders(object sender, RoutedEventArgs e)
    {
        try {
            folders = Library.Folders(root);
            More.Visibility = folders.Length > 3 || folders.Any(f=>f.Length>10)
                ? Visibility.Visible : Visibility.Collapsed;
            Extra.Visibility = Visibility.Collapsed;
            Choose(folder);
        } catch (Exception ex) { Error(ex); }
    }

    void Choose(string selected)
    {
        folder = selected;
        Choices.Children.Clear();
        var quick = folders.Skip(3).Contains(folder) ? folders.Take(2).Append(folder) : folders;
        foreach (var f in quick.Take(3).Prepend("")) {
            var label = f == "" ? "Основная" : f;
            var button = new Button {
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = f == "" ? root : Path.Combine(root,f), Margin = new Thickness(0,0,4,0)
            };
            if (f == selected) button.SetResourceReference(StyleProperty,"Primary");
            button.Click += (_,_) => Choose(f);
            Choices.Children.Add(button);
        }
        Extra.Visibility = Visibility.Collapsed;
        UpdatePath(this,new RoutedEventArgs());
    }

    void Expand(object sender, RoutedEventArgs e)
    {
        Extra.Visibility = Visibility.Visible;
        Search.Clear();
        Filter(sender,e);
        Search.Focus();
    }

    void Filter(object sender, RoutedEventArgs e) =>
        Matches.ItemsSource = folders.Where(f=>f.Contains(Search.Text,StringComparison.CurrentCultureIgnoreCase)).ToArray();

    void Pick(object sender, SelectionChangedEventArgs e)
    {
        if (Matches.SelectedItem is string name) Choose(name);
    }

    void Error(Exception ex)
    {
        Destination.Foreground = Brushes.LightCoral;
        Destination.Text = ex.Message + " Проверьте имя и обновите список папок.";
        ApplyButton.IsEnabled = false;
    }

    void UpdatePath(object sender, RoutedEventArgs e)
    {
        try {
            Destination.Text = Library.Preview(FilePath,root,folder,Stem.Text);
            Destination.Foreground = Brushes.LightGray;
            ApplyButton.IsEnabled = true;
        } catch (Exception ex) { Error(ex); }
    }

    void Apply(object sender, RoutedEventArgs e)
    {
        try {
            var previous = Destination.Text;
            UpdatePath(sender,e);
            if (!ApplyButton.IsEnabled || Destination.Text != previous) return;
            FilePath = Library.Move(FilePath,root,folder,Stem.Text);
            DialogResult = true;
        } catch (Exception ex) { Error(ex); }
    }

    void Recycle(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show(this,$"Переместить видео «{Path.GetFileName(FilePath)}» в корзину?",
            "Удаление записи",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try {
            if(!File.Exists(FilePath)) throw new IOException("Файл уже перемещён.");
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(FilePath,
                Microsoft.VisualBasic.FileIO.UIOption.AllDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
            DialogResult=true;
        } catch(OperationCanceledException){} catch(Exception ex){Error(ex);}
    }
}
