namespace Recorder;

// All trading state transitions are serialized on the UI dispatcher.
// Capture, media parsing and file finalization run off the dispatcher.
public sealed class RecordingRun
{
    readonly CancellationTokenSource stop=new();
    readonly Tailer? logs;
    readonly Action<Task<string>,string> save;
    readonly HashSet<string> symbols=[];
    bool first=true, schemaSeen;
    readonly DateTimeOffset origin=DateTimeOffset.UtcNow;
    TimeSpan offset;
    readonly Stopwatch clock=Stopwatch.StartNew();
    public DateTimeOffset Now=>origin+clock.Elapsed;
    public DateTimeOffset? Since {get;private set;}
    public Settings Options {get;}
    public Film Film {get;}
    public Capture Video {get;}
    public Session State {get;}
    public Task Pump {get;}
    public string? Warning {get;private set;}
    public bool Confirmed=>logs is {Available:true,Uncertain:false} && schemaSeen && !State.Uncertain;
    public Target Target {get;}
    public bool RequiresRestart(Settings other)=>Options.Video!=other.Video||Options.Before!=other.Before||
        Options.After!=other.After||Options.Folder!=other.Folder||Options.Automatic!=other.Automatic;
    public RecordingRun(Target target,Settings cfg,Action<Task<string>,string> completed,Action<byte[],int,int> preview,string? testDirectory=null){
        Target=target;
        Options=cfg;
        save=completed;
        int before=cfg.Automatic?cfg.Before:0;
        State=new(before,cfg.After);
        Film=new(before);
        Video=new(target.Handle,target.Pid,cfg.Video,Film){Preview=preview};
        if(cfg.Automatic)logs=new(target.Pid,target.Start,testDirectory);
        State.Started+=requested=>{
            Since=Now;
            if(cfg.Automatic&&Film.Buffered<before)Warning="Начало записано с неполным буфером.";
            Film.Begin(cfg.Folder,requested);
        };
        State.Stopped+=(start,end)=>{
            string label=symbols.FirstOrDefault()??"вручную";
            if(symbols.Count>1)label+="_ещё-"+(symbols.Count-1);
            string stem=$"{Since?.LocalDateTime:yyyy-MM-dd_HH-mm-ss}_{label}";
            Since=null;symbols.Clear();
            save(Film.Finish(start,end,stem),cfg.Folder);
        };
        Pump=Video.Run(stop.Token);
    }
    public void Poll(){
        var now=Now;
        if(Math.Abs((DateTimeOffset.UtcNow+offset-now).TotalSeconds)>2){
            offset=now-DateTimeOffset.UtcNow;
            Warning="Системное время изменилось. Проверьте начало и конец записи.";
        }
        if(logs!=null){
            var batch=logs.Poll();
            if(batch.Count!=0)schemaSeen=true;
            if(first){
                State.Restore(batch,now);
                if(State.Recording)Warning="Позиция была открыта ранее. Запись начата с доступного кадра.";
                first=false;
            }else foreach(var trade in batch){
                var mapped=trade with {Time=trade.Time+offset};
                if((now-mapped.Time).TotalSeconds>5)Warning="Журнал запаздывает. Начало ролика может быть неполным.";
                State.Update(mapped);
                if(State.Recording && trade.Quantity!=0)symbols.Add(trade.Symbol);
            }
            foreach(var pos in State.Positions)symbols.Add(pos.Symbol);
            if(logs.Uncertain||State.Uncertain)Warning="Состояние позиций не подтверждено. Проверьте завершение записи.";
            if(!logs.Available)Warning="Журнал Vataga пока недоступен. Ручная запись работает.";
        }
        State.Tick(now);
    }
    public void Manual(bool on)=>State.SetManual(on,Now);
    public async Task Shutdown(){
        var end=Now;
        stop.Cancel();
        try{await Pump;}
        finally{
            logs?.Dispose();stop.Dispose();Film.Complete();
            State.Stop(end);
        }
    }
}
