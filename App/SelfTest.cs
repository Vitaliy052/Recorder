using System.Text.Json;
namespace Recorder;
public partial class MainWindow
{
    // Explicit integration check. Use only this synthetic window and private, generated logs.
    async Task SelfTest(){
        var output=Path.Combine(AppContext.BaseDirectory,"self-test.log");
        string dir=Path.Combine(AppContext.BaseDirectory,"check-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(dir);
            void Log(string text)=>File.AppendAllText(output,text+Environment.NewLine);
            File.WriteAllText(output,"");
            config=new Settings{Folder=dir,Automatic=true,Before=1,After=1,Video=new Profile(30,18,false,false)};
            Apply();RefreshFiles();Refresh();
            void Shot(FrameworkElement el,string name){
                el.UpdateLayout();
                var bmp=new RenderTargetBitmap((int)el.ActualWidth,(int)el.ActualHeight,96,96,PixelFormats.Pbgra32);
                bmp.Render(el);
                using var f=File.Create(Path.Combine(AppContext.BaseDirectory,name+".png"));
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));encoder.Save(f);
            }
            Shot(this,"idle");
            var prefs=new Preferences(config,null,(_,_)=>throw new InvalidOperationException()){ShowActivated=false};
            prefs.Show();Shot(prefs,"prefs");prefs.Close();
            var pid=Environment.ProcessId;
            var target=new Target(new WindowInteropHelper(this).Handle,pid,Process.GetCurrentProcess().StartTime,"Проверка");
            int command=0;
            using var k=new Keys(target.Handle,id=>command=id);
            Log("RegisterHotKey: "+k.Register(config));
            bool handled=false;
            k.Hook(target.Handle,0x312,1,0,ref handled);
            if(!handled||command!=1)throw new Exception("Hotkey routing failed");
            k.Dispose();
            Log("Register after edit: "+k.Register(config));
            string file=Path.Combine(dir,$"log-{DateTime.Now:yyyyMMdd}.clef");
            File.WriteAllText(file,"");
            void Trade(string symbol,int quantity){
                var row=new Dictionary<string,object>{
                    ["@t"]=DateTime.UtcNow,["@mt"]="Position changed.",["ProcessId"]=pid,
                    ["ConnectionID"]="demo",["ExchangeType"]="demo",["SymbolTitle"]=symbol,
                    ["PositionID"]=symbol,["PositionQuantity"]=quantity,["IsClosed"]=quantity==0};
                File.AppendAllText(file,JsonSerializer.Serialize(row)+"\n");
            }
            List<Task<string>> results=[];
            WindowsList.Items.Add(target);WindowsList.SelectedIndex=0;
            run=new RecordingRun(target,config,(task,_)=>results.Add(task),(_,_,_)=>{},dir);
            if(run.RequiresRestart(config with{Hotkey="Ctrl+F3",Prompt=false})||
               !run.RequiresRestart(config with{Before=4}))throw new Exception("Unexpected buffer restart");
            for(int i=0;i<95;i++){
                if(run.Pump.IsCompleted){await run.Pump;throw new Exception("Stream ended early");}
                if(i==23)Trade("BTCUSDT",1);
                if(i==28)Trade("ETHUSDT",-2);
                if(i==34)Trade("BTCUSDT",0);
                if(i==38)Trade("ETHUSDT",0);
                if(i==43)Trade("BTCUSDT",2);
                if(i==50)Trade("BTCUSDT",0);
                run.Poll();Refresh();
                if(i==30)Shot(this,"active");
                await Task.Delay(100);
            }
            await run.Shutdown();
            var clip=await results.Single();
            double d=await VideoTools.Duration(clip);
            Log($"Merged video {d:F3} seconds, delayed {run.Video.Missed}");
            if(d<4.2||d>7.5)throw new IOException("Unexpected video duration");
            run=null;
            Directory.CreateDirectory(Path.Combine(dir,"Пробой"));
            var dialog=new NameDialog(clip,dir,true){ShowActivated=false};
            dialog.Show();Shot(dialog,"rename");dialog.Close();
            var moved=Library.Move(clip,dir,"Пробой","BTC — Пробой уровня");
            if(!File.Exists(moved))throw new IOException("Move failed");
            Log("PASS");
            Application.Current.Shutdown();
        }catch(Exception e){
            File.AppendAllText(output,e.ToString());Application.Current.Shutdown(1);
        }
    }
}
