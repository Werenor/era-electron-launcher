using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
internal static class LauncherTests {
    static void Verify(bool value, string text) { if (!value) throw new Exception(text); }
    internal static void FakeArchive(string file, string version) {
        byte[] package = Encoding.UTF8.GetBytes("{\"version\":\"" + version + "\"}");
        byte[] json = Encoding.UTF8.GetBytes(LauncherStore.Json.Serialize(new { files = new Dictionary<string, object> { { "package.json", new { size = package.Length, offset = "0" } } } }));
        int payload = 4 + json.Length, padded = (payload + 3) & ~3;
        using (var w = new BinaryWriter(File.Create(file))) { w.Write(4); w.Write(4 + padded); w.Write(padded); w.Write(json.Length); w.Write(json); w.Write(new byte[padded - payload]); w.Write(package); }
    }
    internal static int Run(string report) {
        string originalRoot = LauncherPaths.UserRoot, originalHome = LauncherPaths.Home;
        string test = Path.Combine(Path.GetTempPath(), "ere-launcher-test-" + Guid.NewGuid().ToString("N"));
        try {
            Downloads.ConfigureTls();
            var protocols = System.Net.ServicePointManager.SecurityProtocol;
            Verify((int)protocols == 0 || protocols == System.Net.SecurityProtocolType.Tls12, "Unexpected TLS protocols");
            Verify(NetworkDiagnostics.HttpError(403, "0", false).Contains("受限"), "quota");
            Verify(NetworkDiagnostics.HttpError(403, null, false).Contains("权限"), "permissions");
            Verify(NetworkDiagnostics.HttpError(429, null, false).Contains("受限"), "rate limit");
            Verify(NetworkDiagnostics.Explain(new Exception("outer", new System.Net.WebException("inner",
                System.Net.WebExceptionStatus.SecureChannelFailure))).Contains("TLS"), "handshake");
            Verify(NetworkDiagnostics.Explain(new TimeoutException()).Contains("超时"), "timeout");
            Verify(!NetworkDiagnostics.Explain(new IOException("private-path"), true).Contains("private-path"), "private diagnostics");
            Directory.CreateDirectory(test); LauncherPaths.UserRoot = Path.Combine(test, "user"); LauncherPaths.Home = test;
            Directory.CreateDirectory(Path.Combine(test,"game","ere")); File.WriteAllText(Path.Combine(test,"game","ere","main.js"), "module.exports=async()=>{};");
            var config = LauncherStore.Load(); Verify(config.Profiles.Count == 0 && config.Engines.Count == 0, "clean public first run");
            string engineDir = Path.Combine(test,"engine"); Directory.CreateDirectory(Path.Combine(engineDir,"resources")); File.WriteAllBytes(Path.Combine(engineDir,"era-electron.exe"),new byte[0]); FakeArchive(Path.Combine(engineDir,"resources","app.asar"),"88.3.7");
            var engine = new EngineInstall { Id="test", Name="Other version", Directory=engineDir }; EngineCatalog.Inspect(engine); Verify(engine.Version=="88.3.7","unrestricted engine detection");
            GameSession.ValidateEngine(engine); config.Engines.Add(engine);
            config.Profiles.Add(new GameProfile { Id=Guid.NewGuid().ToString("N"), Name="测试游戏", Directory="game", EngineId=engine.Id }); config.SelectedId=config.Profiles[0].Id;
            LauncherStore.Validate(config.Profiles[0],config); LauncherStore.Save(config);
            var legacy = LauncherStore.Json.Deserialize<GameProfile>("{\"Name\":\"legacy\",\"Directory\":\"game\",\"CustomWindow\":true,\"Width\":10,\"FontSize\":99}");
            LauncherStore.Validate(legacy,config);
            Verify(!LauncherStore.Json.Serialize(legacy).Contains("CustomWindow"),"ignore obsolete window overrides");
            var roundtrip = LauncherStore.Load(); Verify(roundtrip.Profiles[0].Name=="测试游戏", "profile round trip");
            var copy=roundtrip.Profiles[0].Copy(); copy.Name="copy"; Verify(roundtrip.Profiles[0].Name=="测试游戏","copy isolation");
            copy.Name=""; bool rejected=false; try { LauncherStore.Validate(copy,roundtrip); } catch(InvalidDataException) { rejected=true; } Verify(rejected,"reject empty name");
            config.Profiles.Add(new GameProfile { Id=Guid.NewGuid().ToString("N"), Name="另一个游戏", Directory="game", EngineId=engine.Id });
            using(var form=new LauncherForm(config)) {
                Verify(form.Controls.Find("networkCheck",true).Length == 1, "network check button");
                var name=(TextBox)typeof(LauncherForm).GetField("name",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
                name.Text="自动保存测试"; var wait=System.Diagnostics.Stopwatch.StartNew();
                while(wait.ElapsedMilliseconds<700) { Application.DoEvents(); Thread.Sleep(10); }
                Verify(LauncherStore.Load().Profiles[0].Name=="自动保存测试","settings auto-save without a button");
                name.Text="快速切换前的编辑";
                var list=(ListBox)typeof(LauncherForm).GetField("profiles",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
                list.SelectedIndex=1;
                Verify(((GameProfile)list.Items[0]).Name=="快速切换前的编辑" && ((GameProfile)list.Items[1]).Name=="另一个游戏","fast selection preserves both profiles");
            }
            var offers=Downloads.ParseEngines("[{\"tag_name\":\"5.1.0\",\"assets\":{\"links\":[{\"name\":\"ZIP\",\"url\":\"https://example.org/engine.zip\"},{\"name\":\"Cloud\",\"url\":\"https://mega.nz/folder/example\"},{\"name\":\"bad\",\"url\":\"file:///C:/test.zip\"}]}}]");
            Verify(offers.Count==2 && offers[0].Direct && !offers[1].Direct,"direct and browser downloads");
            string zip=Path.Combine(test,"engine.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(engineDir,zip);
            string installed=Downloads.InstallZip(zip,Path.Combine(test,"installed"));
            Verify(File.Exists(Path.Combine(installed,"resources","app.asar")),"ZIP installation and engine detection");
            bool traversal=false; try {Downloads.SafeEntry(test,"../outside.exe");} catch(IOException){traversal=true;} Verify(traversal,"ZIP traversal rejected");
            string hostile=Path.Combine(test,"hostile.zip");
            using(var archive=System.IO.Compression.ZipFile.Open(hostile,System.IO.Compression.ZipArchiveMode.Create)) {archive.CreateEntry("../escaped.txt");}
            traversal=false;try {Downloads.InstallZip(hostile,Path.Combine(test,"rejected"));}catch(IOException){traversal=true;}
            Verify(traversal && Directory.GetDirectories(Path.Combine(test,"rejected")).Length==0,"bad ZIP staging cleanup");
            string output=Path.Combine(test,"repacked.asar");
            using(var archive=new EngineArchive(Path.Combine(engineDir,"resources","app.asar"))) archive.Write(output,new Dictionary<string,byte[]> { {"extra.txt",Encoding.UTF8.GetBytes("roundtrip")} });
            using(var archive=new EngineArchive(output)) Verify(Encoding.UTF8.GetString(archive.FileBytes("extra.txt"))=="roundtrip","ASAR writer integrity");
            string profile=Path.Combine(test,"profile");
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile,"config.json"),"{\"last\":\"old\",\"other\":true}");
            string archivePath=Path.Combine(engineDir,"resources","app.asar");
            string before=SessionTools.Sha(archivePath);
            GameSession.PrepareGame(Path.Combine(test,"game"),engineDir,profile,delegate {},config.Profiles[0]);
            Verify(SessionTools.Sha(archivePath)==before,"standard launch keeps ASAR intact");
            var prefs=LauncherStore.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(profile,"config.json"))); Verify((bool)prefs["other"] && Convert.ToString(prefs["last"])==Path.Combine(test,"game"),"generic engine game routing");
            LauncherStore.Remove(roundtrip,roundtrip.Profiles[0].Id); Verify(Directory.Exists(Path.Combine(test,"game")) && roundtrip.Profiles.Count==0,"removal preserves game files");
            Verify(GameSession.GameMutexName(test)==GameSession.GameMutexName(test.ToUpperInvariant()),"same game lock normalization");
            SessionTools.CleanupStale(); string session=Path.Combine(LauncherPaths.Sessions,Guid.NewGuid().ToString("N")); Directory.CreateDirectory(session); File.WriteAllText(Path.Combine(session,".owner"),"PortArcade-keystate-session-v1");
            using(File.Open(Path.Combine(session,".session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) Verify(!SessionTools.Cleanup(session),"retain active session");
            string busy=Path.Combine(session,"busy.exe"); File.WriteAllText(busy,"test");
            using(File.Open(busy,FileMode.Open,FileAccess.Read,FileShare.None)) Verify(!SessionTools.Cleanup(session) && SessionTools.Owned(session),"locked payload retains ownership for next cleanup");
            Verify(SessionTools.Cleanup(session),"remove finished session");
            var cleanupConfig=new LauncherConfig();
            var absent=new EngineInstall {Id="missing-test",Name="missing",Directory=Path.Combine(test,"absent")};
            cleanupConfig.Engines.Add(engine);cleanupConfig.Engines.Add(absent);
            cleanupConfig.Profiles.Add(new GameProfile {Id="cleanup-game",Name="kept",Directory=Path.Combine(test,"game"),EngineId=absent.Id,ModeId="keystate"});
            Verify(EngineManagement.Missing(absent) && !EngineManagement.Missing(engine),"only missing directories selected");
            EngineManagement.Remove(cleanupConfig,new[]{absent});
            Verify(cleanupConfig.Engines.Count==1 && cleanupConfig.Profiles[0].EngineId==null && cleanupConfig.Profiles[0].ModeId=="keystate" && Directory.Exists(engineDir),"remove preserves game, mode and engine files");
            cleanupConfig.Profiles[0].Directory=engineDir;
            bool guarded=false;try {EngineManagement.ValidateDelete(cleanupConfig,engine);}catch(IOException){guarded=true;}Verify(guarded,"protect overlapping game directories");
            StartupImagesTests.Run(Path.Combine(test, "startup-images"));
            ManifestFormatTests.Run(Path.Combine(test,"manifest-format")); GameUpdateTests.Run(Path.Combine(test,"game-updates")); LauncherUpdaterTests.Run(Path.Combine(test,"self-update")); LauncherPluginUiTests.Run(Path.Combine(test,"plugin-ui")); GamePluginTests.Run(Path.Combine(test,"plugin-cases")); LauncherPathTests.Run(Path.Combine(test,"path-cases"));
            File.WriteAllText(report,"PASS startup image discovery and opt-in; update package validation, replacement and rollback; schema v1 validation and legacy manifest/cache compatibility; clean first run; unrestricted engine registration; standard launch; config persistence; auto-save; ASAR read/write; game routing; profile copy; non-destructive removal; session ownership; legacy window overrides ignored; standard ASAR unchanged; download metadata; ZIP installation and traversal rejection; absolute paths across launcher updates; legacy path migration; unique fingerprint recovery; ambiguous and unknown engines require selection; in-place engine updates; actionable missing-directory errors; offline About with full embedded license and notices; missing engine cleanup; removal preserves game and mode; overlapping directory protection; game versions and recent-first ordering; per-game plugin choices; input selector removed; plugin-tab checks\n");
            return 0;
        } catch(Exception e) { File.WriteAllText(report,e.ToString()); return 1; }
        finally {
            LauncherPaths.UserRoot=originalRoot; LauncherPaths.Home=originalHome;
            if(Directory.Exists(test) && Path.GetDirectoryName(test).TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\') && Path.GetFileName(test).StartsWith("ere-launcher-test-")) Directory.Delete(test,true);
        }
    }
}
