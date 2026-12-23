namespace Recorder;
public partial class App : Application
{
    Mutex? singleton;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(!e.Args.Contains("--self-test")){
            singleton=new Mutex(true,@"Local\VatagaRecorder.Desktop",out bool owner);
            if(!owner){EventWaitHandle.TryOpenExisting(@"Local\VatagaRecorder.Show",out var signal);signal?.Set();Shutdown();return;}
        }
        try{
            var window=new MainWindow(e.Args.Contains("--self-test"));
            MainWindow=window;
            window.Show();
        }catch(Exception ex){
            if(e.Args.Contains("--self-test"))File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"self-test.log"),ex.ToString());
            else MessageBox.Show(ex.Message,"Vataga Recorder");
            Shutdown(1);
        }
    }
}
