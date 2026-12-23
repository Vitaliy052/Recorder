using System.Text;
namespace Recorder;
public sealed record Target(nint Handle,int Pid,DateTimeOffset Start,string Title)
{
    public override string ToString()=>Title;
    delegate bool Callback(nint hwnd,nint arg);
    [DllImport("user32.dll")]static extern bool EnumWindows(Callback callback,nint arg);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]static extern int GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(nint hwnd,StringBuilder sb,int size);
    public static List<Target> Find(){
        List<Target> list=[];
        foreach(var p in Process.GetProcessesByName("Vataga.terminal")){
            using(p)try{
                var id=p.Id;var start=p.StartTime;
                EnumWindows((h,_)=>{
                    GetWindowThreadProcessId(h,out int pid);
                    if(pid==id && IsWindowVisible(h)){
                        var sb=new StringBuilder(512);
                        if(GetWindowText(h,sb,512)>0)list.Add(new(h,id,start,sb.ToString()));
                    }
                    return true;
                },0);
            }catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}
        }
        return list;
    }
}

public sealed class Keys(nint window,Action<int> command):IDisposable
{
    [DllImport("user32.dll")]static extern bool RegisterHotKey(nint hwnd,int id,uint mods,uint key);
    [DllImport("user32.dll")]static extern bool UnregisterHotKey(nint hwnd,int id);
    public static string Describe(Key key, ModifierKeys mods){
        if(key is Key.None or Key.System or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin || mods.HasFlag(ModifierKeys.Windows) ||
            mods==0 && !(key>=Key.F1&&key<=Key.F24))return "";
        return ((mods&ModifierKeys.Control)!=0?"Ctrl+":"")+((mods&ModifierKeys.Shift)!=0?"Shift+":"")+
            ((mods&ModifierKeys.Alt)!=0?"Alt+":"")+key;
    }
    public string Register(Settings s){
        Dispose();
        var conflicts=new List<string>();
        int id=0;
        foreach(var text in new[]{s.Hotkey,s.StartKey,s.StopKey}){
            id++;
            if(text.Length==0)continue;
            var parts=text.Split('+');
            uint mods=0x4000u|(parts.Contains("Ctrl")?2u:0)|(parts.Contains("Alt")?1u:0)|(parts.Contains("Shift")?4u:0);
            if(!Enum.TryParse<Key>(parts.Last(),out var key)||Describe(key,(ModifierKeys)(mods&7))!=text ||
                !RegisterHotKey(window,id,mods,(uint)KeyInterop.VirtualKeyFromKey(key)))conflicts.Add(text);
        }
        return conflicts.Count==0?"":"Не удалось назначить "+string.Join(", ",conflicts);
    }
    public nint Hook(nint h,int msg,nint wp,nint lp,ref bool handled){
        if(msg==0x312){handled=true;command((int)wp);}
        return 0;
    }
    public void Dispose(){for(int i=1;i<=3;i++)UnregisterHotKey(window,i);}
}
