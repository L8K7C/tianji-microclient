using System.Reflection;
using Tianji.Core;
using Tianji.UI;

internal static class Checks
{
    static readonly Assembly Client = typeof(GameForm).Assembly;
    static int passed;
    static Type Type(string name) => Client.GetType(name,true)!;
    static object New(string name) => Activator.CreateInstance(Type(name),true)!;
    static object? Call(object instance,string method,params object?[] values)
    {
        try { return instance.GetType().GetMethod(method,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(instance,values); }
        catch(TargetInvocationException e) { throw e.InnerException??e; }
    }
    static void Check(bool ok,string message) { if(!ok)throw new InvalidOperationException(message);passed++; }
    static object? Static(string type,string method,params object?[] values) =>
        Type(type).GetMethod(method,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,values);
    static byte[] Target(uint id) {var b=new List<byte>{8};do{byte v=(byte)(id&127);id>>=7;b.Add((byte)(v|(id>0?128:0)));}while(id>0);return b.ToArray();}
    [STAThread]
    static int Main()
    {
        try {
            Environment.SetEnvironmentVariable("TIANJI_NATIVE_RULES","managed");
            ApplicationConfiguration.Initialize();
            passed += MembershipChecks.Run(Client);
            var migrated = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(
                """{"MorphStrictMode":true,"UseMitm":true,"UseLocalProxy":true,"OfflineMode":true,"ResPrefetch":true,"ExtremeSmooth":true,"TheaterMode":2,"futureSetting":17,"useMITM":true}""")!;
            Check(!migrated.ExtremeSmooth && migrated.TheaterMode == 0, "obsolete scene patches must stay off");
            var saved = System.Text.Json.JsonSerializer.SerializeToElement(migrated);
            Check(saved.GetProperty("futureSetting").GetInt32() == 17 && !saved.TryGetProperty("useMITM", out _), "unrelated settings lost");
            foreach (var key in new[]{"MorphStrictMode","UseMitm","UseLocalProxy","OfflineMode","ResPrefetch"})
                Check(!saved.TryGetProperty(key, out _), "retired setting persisted " + key);
            foreach (var name in new[]{"MitmProxy","LocalCacheProxy","MorphProxyHost","HostsPatch","MorphInjector","CombatCountdownPatch","TheaterCache"})
                Check(Client.GetType("Tianji.Core.Net." + name) == null, "resource implementation remains " + name);
            var net = typeof(Tianji.Core.Net.MorphRuleSet);
            Check(net.GetMethod("TryRewrite") == null && typeof(Tianji.Core.Net.CacheInjector).GetMethod("Commit") == null,
                "resource write path remains");
            var localRules = new Tianji.Core.Net.MorphRuleSet(Path.Combine(AppContext.BaseDirectory,"review-rules.json"));
            localRules.ReplaceAll([new(){ Name="测试", Match="/sample.png", Mode="block" }]);
            Check(localRules.Save() && Tianji.Core.Net.MorphRuleSet.Load(localRules.Path).Rules.Single().Name=="测试", "local rule round trip");
            using(var editor=(Form)New("Tianji.UI.MorphRulesDialog")) {
                Preview(editor);
                Check(!editor.Controls.Cast<Control>().Any(c=>c.Text.Contains("严格模式") || c.Text.Contains("保存并应用")), "resource execution control remains");
            }
            var program=Type("Tianji.Program");
            var config=program.GetProperty("Config",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
            program.GetProperty("Api",BindingFlags.NonPublic|BindingFlags.Static)!.SetValue(null,Activator.CreateInstance(Type("Tianji.Core.RocoApi"),[config]));
            var cache=New("Tianji.Core.Server.QueryAssistantCollector");
            Check(Call(cache,"LocalRank",12001u,12002u,Environment.TickCount64)==null,"unknown rank must stay null");
            var request=Adf.Create(0xB0631,12001,71,Target(12002));
            byte[] body=[0x0a,2,8,0,0x10,0,0x18,12,0x28,0,0x30,0]; // synthetic success, rank 12
            Call(cache,"ObserveSent",request);
            Check((uint)Call(cache,"ObserveReceived",Adf.Create(0xB0631,12001,72,body))! ==0,"unmatched serial");
            Check(Call(cache,"LocalRank",12001u,12002u,Environment.TickCount64)==null,"unmatched reply cached");
            Check((uint)Call(cache,"ObserveReceived",Adf.Create(0xB0631,12003,71,body))! ==0,"wrong account");
            Check((uint)Call(cache,"ObserveReceived",Adf.Create(0xB0631,12001,71,body))! ==0,"opponent rank accepted");
            Check(Call(cache,"LocalRank",12001u,12002u,Environment.TickCount64)==null,"opponent rank retained");
            Call(cache,"ObserveSent",Adf.Create(0xB0631,12001,72,Target(12001)));
            Check((uint)Call(cache,"ObserveReceived",Adf.Create(0xB0631,12001,72,body))! ==12001,"own reply ignored");
            var rank=Call(cache,"LocalRank",12001u,12001u,Environment.TickCount64);
            Check(rank is not null && (int)rank.GetType().GetProperty("RankLevel")!.GetValue(rank)! ==12,"own rank missing");
            foreach (string retired in new[]{"Combat.RemodelWire","Combat.RankDisplayCache","Combat.SeasonBoardHistory","Sniff.AdfSniffer","Replay.ReplayDeliveryQueue","Replay.InGameReplay"})
                Check(Client.GetType("Tianji.Core."+retired)==null, retired+" still present");
            Check(!Client.GetReferencedAssemblies().Any(x=>x.Name is "SharpPcap" or "PacketDotNet"), "capture dependency");
            Check(typeof(GameForm).GetMethod("PlayReplayInGameAsync",BindingFlags.Instance|BindingFlags.NonPublic)==null,"Flash playback route");
            Call(cache,"ClearBattle");Call(cache,"TrySend");Call(cache,"SetSharing",new object?[]{null});
            Check(Call(cache,"RoomToken",12001u)==null,"credential capture must stay removed");
            Call(cache,"ResetConnection");
            Check(Call(cache,"LocalRank",12001u,12001u,Environment.TickCount64)==null,"cross-connection clearing");
            Static("Tianji.Core.Server.TianjiPresence","Start");
            Static("Tianji.Core.Server.TianjiPresence","BeatNow");
            Static("Tianji.Core.Server.TianjiPresence","Stop");
            Check(!(bool)Type("Tianji.Core.Server.TianjiPresence").GetProperty("Running")!.GetValue(null)!,"remote presence remains off");
            var notes=(Task<string>)Static("Tianji.Core.Server.TianjiNotesClient","LoadAsync",null,"stable",CancellationToken.None)!;
            Check(notes.GetAwaiter().GetResult().Length>0,"notes returned null task");
            Check(!(bool)Static("Tianji.Core.Server.SharedBlacklist","Contains",12002u)!,"removed remote blacklist");
            using(var launcher=(Form)New("Tianji.UI.LauncherForm")) {
                launcher.GetType().GetProperty("DebugState",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(launcher,"community");
                Preview(launcher);
                Check(launcher.Controls.Count>0,"original launcher");
                var channel = launcher.Controls.OfType<Label>().Single(c=>c.AccessibleName=="官网");
                Check( channel.Width > 0 && channel.Right <= launcher.ClientSize.Width, "official channel layout");
                Check(typeof(Tianji.Core.Behavior.FlashLoginRoute).GetProperties(BindingFlags.Public|BindingFlags.Static)
                    .Single().Name=="Official" && Tianji.Core.Behavior.FlashLoginRoute.Official.Channel=="2","single official route");
            }
            using(var game=new GameForm(new LoginTicket("0","0","","","",""),true)) {
                game.PrepareSnapshot();Preview(game);
                foreach(int tab in Enumerable.Range(0,9)){Call(game,"SwitchTab",tab);Application.DoEvents();passed++;}
                // Two fictional teams, one pet each. Exercise the local report without login or game assets.
                {
                    string sample = Path.Combine(AppContext.BaseDirectory, "synthetic-report.jsonl");
                    var start = new byte[292];
                    start[6] = 17;
                    start[7] = 1;
                    for (int side = 0; side < 2; side++)
                    {
                        int offset = 8 + side * 62;
                        start[offset] = start[offset + 7] = start[offset + 9] = 1;
                        start[offset + 4] = start[offset + 13] = (byte)(side + 1);
                        start[offset + 14] = start[offset + 17] = start[offset + 19] = 100;
                        start[offset + 23] = start[offset + 25] = 1;
                        start[offset + 26] = start[offset + 27] = 5;
                    }
                    var end = new byte[63];
                    end[3] = end[5] = end[6] = 1;
                    end[4] = 3;
                    File.WriteAllLines(sample, new[] {
                        System.Text.Json.JsonSerializer.Serialize(new { cmd="B0001", hex=Convert.ToHexString(start) }),
                        System.Text.Json.JsonSerializer.Serialize(new { cmd="B0004", hex=Convert.ToHexString(end) })
                    });
                    var playback = (Task)Call(game,"PlayLocalReportAsync",sample,false)!;
                    var timeout = Environment.TickCount64 + 5000;
                    while (!playback.IsCompleted && Environment.TickCount64 < timeout) Application.DoEvents();
                    Check(playback.IsCompletedSuccessfully, "offline playback did not finish");
                    var report = typeof(GameForm).GetField("_replayReport", BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game) as Form;
                    Check(report is { IsDisposed:false }, "offline report not opened");
                    report!.Close();
                }
                var generation=typeof(GameForm).GetField("_loginAttemptGeneration",BindingFlags.NonPublic|BindingFlags.Instance)!;
                int before=(int)generation.GetValue(game)!;Call(game,"InvalidateLoginAttempt");
                Check((int)generation.GetValue(game)! ==before+1,"stale work invalidation");
                Call(game,"ResetWindowRenewalState");
                string marker="community-regression-local-trace";
                typeof(GameForm).GetMethod("Trace",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[marker]);
                var writer=typeof(GameForm).GetField("TraceWriter",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
                Check((bool)Call(writer,"Flush",TimeSpan.FromSeconds(2))!,"local trace flush");
                string dir=(string)typeof(AppConfig).GetProperty("OwnDir")!.GetValue(null)!;
                Check(File.ReadAllText(Path.Combine(dir,"diagnostics","tianji_ui_trace.log")).Contains(marker),"local trace not written");
            }
            // Calls that actually require removed private services must still fail explicitly.
            try { Static("Tianji.Core.Server.TianjiQueryClient","FreshAsync",Array.Empty<uint>(),CancellationToken.None);throw new Exception("private operation succeeded"); }
            catch(TargetInvocationException e) when(e.InnerException is NotSupportedException){passed++;}
            Console.WriteLine($"communityChecks={passed} failures=0");
            return 0;
        } catch(Exception e) {
            Console.WriteLine($"community regression failed: {e.GetType().Name}: {e.Message}");
            return 1;
        }
    }
    static void Preview(Form window)
    {
        window.ShowInTaskbar=false;window.StartPosition=FormStartPosition.Manual;
        window.Location=new(-16000,-16000);window.Opacity=0;
        window.Show();Application.DoEvents();window.Hide();
    }
}
