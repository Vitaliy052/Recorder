using System.Text.Json;

namespace Recorder;
public sealed record Settings
{
    public int Version {get;init;}=1;
    public string Folder {get;init;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"Vataga Recorder");
    public int Before {get;init;}=10;
    public int After {get;init;}=10;
    public bool Prompt {get;init;}=true;
    public string Hotkey {get;init;}="Ctrl+Alt+R";
    public string StartKey {get;init;}="";
    public string StopKey {get;init;}="";
    public Profile Video {get;init;}=new(30,18,Sound:true);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Automatic {get;init;}
    static string FileName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VatagaRecorder","settings.json");
    public static Settings Load(){
        if(!File.Exists(FileName))return new();
        var c=JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName))??throw new InvalidDataException();
        if(c.Version!=1 || !Path.IsPathFullyQualified(c.Folder) || c.Before is <0 or >120 ||c.After is <0 or >120 ||
           c.Video is not {Fps:30 or 60,Qp:>= 0 and <=51} || c.Hotkey==null || c.StartKey==null || c.StopKey==null)
            throw new InvalidDataException("Проверьте настройки");
        return c;
    }
    public void Save(){
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName+".tmp",JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));
        File.Move(FileName+".tmp",FileName,true);
    }
}
