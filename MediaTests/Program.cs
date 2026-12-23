using Recorder;
using System.Diagnostics;
var root = Path.GetFullPath(".tools/тест видео "+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var t = DateTimeOffset.UtcNow;
VideoTools.DirectoryPath = Path.GetFullPath(".tools/ffmpeg-7.1-essentials_build/bin");
var source = Path.Combine(root,"synthetic.mp4");
await VideoTools.Run("ffmpeg", "-f","lavfi","-i","testsrc2=s=320x240:r=30:d=12","-f","lavfi","-i","sine=duration=12",
    "-c:v","libx264","-g","30","-keyint_min","30","-sc_threshold","0","-bf","0","-c:a","aac","-movflags","frag_keyframe+empty_moov+default_base_moof",source);
var fragments = new List<byte[]>();
byte[] header = [];
using(var input=File.OpenRead(source))
    await Mp4.Read(input,h=>header=h,part=>fragments.Add(part));
if(header.Length<64 || fragments.Count!=12) throw new Exception($"fragments {fragments.Count}");
var ring = new Film(2);
ring.Header=header;
for(int i=0;i<7;i++) ring.Push(t.AddSeconds(i),fragments[i]);
ring.Begin(root,t.AddSeconds(4));
for(int i=7;i<11;i++) ring.Push(t.AddSeconds(i),fragments[i]);
var result=await ring.Finish(t.AddSeconds(4.4),t.AddSeconds(9.7),"Тест");
var d=await VideoTools.Duration(result);
Console.WriteLine($"Buffered 4..10 duration {d:F3}");
if(Math.Abs(d-6)>.15)throw new Exception("cut");
ring.Begin(root,t.AddSeconds(10));
var closing=ring.Finish(t.AddSeconds(10),t.AddSeconds(11.25),"Хвост");
ring.Push(t.AddSeconds(11),fragments[11]);
if(Math.Abs(await VideoTools.Duration(await closing)-2)>.15)throw new Exception("lost ending");
var partial=Path.Combine(root,"broken.partial");
using(var s=File.Create(partial)){s.Write(header);s.Write(fragments[0]);s.Write(fragments[1].AsSpan(0,200));}
var recovered=await VideoTools.Recover(partial);
if(Math.Abs(await VideoTools.Duration(recovered)-1)>.15)throw new Exception("repair");
Console.WriteLine("Media tests passed");
