using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Tianji.Core.Sniff;
using System.IO.Compression;
using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Combat;

Environment.SetEnvironmentVariable("TIANJI_NATIVE_RULES","managed");
var catalog=CombatCatalog.Load(args[0]);
var errors=new Dictionary<string,int>();
int files=0,frames=0,rounds=0,duplicates=0,failures=0,started=0,watcherChecks=0;
using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
bool engineOnly=args.Contains("--engine-only");
var feed=typeof(BattleWatcher).GetMethod("FeedLocalReplay",BindingFlags.NonPublic|BindingFlags.Instance)!;
var sample=Directory.EnumerateFiles(args[1],"*.jsonl",SearchOption.AllDirectories)
    .Where(p=>new FileInfo(p).Length<2_000_000).Take(60)
    .Concat(Directory.EnumerateFiles(args[1],"*.jsonl.gz",SearchOption.AllDirectories).Take(40));
foreach(string file in args.Contains("--quick")?sample.Take(3):sample)
{
    files++;
    var replay=new BattleReplay{Catalog=catalog};
    using var watcher=engineOnly?null:new BattleWatcher();
    watcher?.AttachCatalog(catalog);
    try
    {
        using var source=File.OpenRead(file);
        using Stream stream=file.EndsWith(".gz")?new GZipStream(source,CompressionMode.Decompress):source;
        using var reader=new StreamReader(stream);
        while(reader.ReadLine() is string line)
        {
            using var doc=JsonDocument.Parse(line);
            var root=doc.RootElement;
            if(!root.TryGetProperty("cmd",out var c)||!root.TryGetProperty("hex",out var h)||
               h.ValueKind!=JsonValueKind.String)continue;
            uint cmd;
            if(c.ValueKind==JsonValueKind.Number)cmd=c.GetUInt32();
            else if(!uint.TryParse(c.GetString()?.Replace("0x",""),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out cmd))continue;
            if(!BattleReplay.IsBattleFrame(cmd))continue;
            bool sent=root.TryGetProperty("dir",out var d)&&d.GetString()=="s";
            byte[] bytes=Convert.FromHexString(h.GetString()!);
            if(bytes.Length>=20 && bytes[0]==0x95 && bytes[1]==0x27)
            {
                var read=Adf.SplitFrames(bytes);
                if(read.Count!=1)throw new InvalidDataException();
                bytes=read[0].Body;
            }
            replay.Feed(cmd,bytes,sent);
            if(!sent && watcher is not null) feed.Invoke(watcher,[cmd,bytes,CancellationToken.None]);
            frames++;
            if(!sent && cmd==0xB0001 && replay.InBattle)started++;
            if(!sent && cmd==0xB0004)
            {
                var state=replay.Model.State;
                var row=JsonSerializer.Serialize(new {state.Round,state.Finished,state.MyActiveIndex,state.RivalActiveIndex,
                    Pets=state.MySpirits.Concat(state.RivalSpirits).Select(p=>new {
                        p.Index,p.Id,p.Hp,p.MaxHp,p.Shield,p.Stages,Pp=Enumerable.Range(0,4).Select(p.KnownPpAt).ToArray()})});
                digest.AppendData(Encoding.UTF8.GetBytes(row+"\n"));
                if(watcher is not null) {
                    var observed=watcher.Snapshot?.State ?? throw new InvalidOperationException("watcher snapshot missing");
                    if(observed.Round!=state.Round ||
                       !observed.MySpirits.Concat(observed.RivalSpirits).Select(p=>(p.Index,p.Hp,p.MaxHp,p.Shield))
                       .SequenceEqual(state.MySpirits.Concat(state.RivalSpirits).Select(p=>(p.Index,p.Hp,p.MaxHp,p.Shield))))
                        throw new InvalidOperationException("watcher settlement differs");
                    long version=watcher.SnapshotVersion;
                    string beforeDuplicate=StateRow(watcher.Snapshot!.State);
                    feed.Invoke(watcher,[cmd,bytes,CancellationToken.None]);
                    // Original watcher publishes terminal server-close notifications after leaving battle.
                    // A view version may change; HP/PP/stages/shield and round must not settle again.
                    if(beforeDuplicate!=StateRow(watcher.Snapshot!.State) ||
                       watcher.InBattle && version!=watcher.SnapshotVersion)
                        throw new InvalidOperationException("watcher duplicate settlement");
                    watcherChecks++;
                }
                long before=replay.SnapshotVersion;
                replay.Feed(cmd,bytes,false);
                if(before!=replay.SnapshotVersion)throw new InvalidOperationException("duplicate settlement");
                duplicates++;
                rounds++;
            }
        }
    }
    catch(Exception e){
        failures++;
        string key=e.GetType().Name+" at "+(new System.Diagnostics.StackTrace(e).GetFrame(0)?.GetMethod()?.Name??"unknown");
        if(e is InvalidOperationException)key+=": "+e.Message;
        errors[key]=errors.GetValueOrDefault(key)+1;
    }
}
Console.WriteLine($"files={files} starts={started} frames={frames} settlementChecks={rounds} duplicateChecks={duplicates} failures={failures}");
Console.WriteLine($"watcherChecks={watcherChecks} stateDigest={Convert.ToHexString(digest.GetHashAndReset())}");
foreach(var e in errors)Console.WriteLine(e.Key+"="+e.Value);
return failures==0 && started>0 && rounds>0?0:1;

static string StateRow(BattleState state) => JsonSerializer.Serialize(new {
    state.Round,state.Finished,state.MyActiveIndex,state.RivalActiveIndex,
    Pets=state.MySpirits.Concat(state.RivalSpirits).Select(p=>new {
        p.Index,p.Id,p.Hp,p.MaxHp,p.Shield,p.Stages,Pp=Enumerable.Range(0,4).Select(p.KnownPpAt).ToArray()})});