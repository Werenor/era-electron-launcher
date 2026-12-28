using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal sealed class RunResult {
    internal bool Started, Stopped, CleanupComplete;
    internal int ExitCode;
    internal string Error, LogFile;
}
internal sealed class GameSession {
    internal event Action<string> Message;
    internal event Action<string> State;
    internal event Action<RunResult> Finished;
    volatile bool stop;
    StreamWriter writer;
    void Log(string value) {
        string line = DateTime.Now.ToString("HH:mm:ss") + "  " + value;
        if (writer != null) { writer.WriteLine(line); writer.Flush(); }
        if (Message != null) Message(line);
    }
    void Status(string text) { Log(text); if (State != null) State(text); }
    internal void Stop() { stop = true; }
    void CheckStop() { if (stop) throw new OperationCanceledException(); }

    internal void Start(GameProfile profile, EngineInstall install) {
        new Thread(() => Run(profile.Copy(), install)) { IsBackground = false, Name = "game-session" }.Start();
    }
    internal static void ValidateEngine(EngineInstall install) {
        EngineCatalog.Inspect(install);
    }
    internal static string GameMutexName(string directory) {
        using (var sha = SHA256.Create()) return "Local\\PortArcade.Game." + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(directory).TrimEnd('\\').ToLowerInvariant()))).Replace("-", "");
    }
    internal static void PrepareGame(string game, string runtime, string preferences, Action<string> log, GameProfile profile) {
        GamePlugins.Apply(game, runtime, log, profile);
        StartupImages.Refresh(game, log);
        EngineAdapter.PreparePreferences(preferences, game);
    }
    void Run(GameProfile profile, EngineInstall install) {
        var result = new RunResult { ExitCode = -1, CleanupComplete = true };
        string session = null; FileStream sessionLock = null; Mutex gameLock = null; bool acquired = false;
        Process process = null;
        try {
            string logs = Path.Combine(LauncherPaths.UserRoot, "logs"); Directory.CreateDirectory(logs);
            result.LogFile = Path.Combine(logs, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + profile.Id + ".log");
            writer = new StreamWriter(result.LogFile, true, new UTF8Encoding(false));
            string gameDirectory = LauncherPaths.Resolve(profile.Directory);
            if (!LauncherStore.IsGame(gameDirectory)) throw new IOException("游戏目录无效：" + gameDirectory);
            gameLock = new Mutex(false, GameMutexName(gameDirectory));
            try { acquired = gameLock.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("这个游戏目录已有运行中的实例。请先关闭它，避免同时写入同一份存档。");
            Status("正在校验引擎与启动组件…");
            ValidateEngine(install); CheckStop();
            SessionTools.CleanupStale();
            session = Path.Combine(LauncherPaths.Sessions, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(session);
            File.WriteAllText(Path.Combine(session, ".owner"), "PortArcade-keystate-session-v1");
            sessionLock = File.Open(Path.Combine(session, ".session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            string runtime = Path.Combine(session, "engine");
            string source = LauncherPaths.Resolve(install.Directory);
            Status("正在准备独立引擎副本…");
            CopyTree(source, runtime); CheckStop();

            string profileDirectory = Path.Combine(LauncherPaths.UserRoot,"instances",profile.Id,"profile");
            PrepareGame(gameDirectory, runtime, profileDirectory, Log, profile);
            string working = Path.Combine(session,"work"); Directory.CreateDirectory(working);
            var start = new ProcessStartInfo(EngineCatalog.Executable(runtime)) { WorkingDirectory=working, UseShellExecute=false,
                Arguments="--user-data-dir=\"" + profileDirectory + "\"" };
            start.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");

            Log("游戏：" + gameDirectory); Log("引擎：" + install.Name); Log("临时会话：" + session);
            process = Process.Start(start); result.Started = true; Status("运行中 · " + profile.Name);
            bool seenWindow = false; DateTime missingSince = DateTime.MaxValue, stoppingSince = DateTime.MaxValue;
            while (!process.WaitForExit(250)) {
                bool visible = SessionTools.RuntimeWindowVisible(session);
                if (visible) { seenWindow = true; missingSince = DateTime.MaxValue; }
                else if (seenWindow) { if (missingSince == DateTime.MaxValue) missingSince = DateTime.UtcNow; if ((DateTime.UtcNow - missingSince).TotalSeconds >= 3) { SessionTools.KillOwnedProcesses(session); break; } }
                if (stop) {
                    if (stoppingSince == DateTime.MaxValue) { stoppingSince = DateTime.UtcNow; Status("正在停止游戏…"); SessionTools.CloseOwnedWindows(session); }
                    if ((DateTime.UtcNow - stoppingSince).TotalSeconds >= 5) { SessionTools.KillOwnedProcesses(session); break; }
                }
            }
            if (process.HasExited) result.ExitCode = process.ExitCode;
            result.Stopped = stop;
        } catch (OperationCanceledException) { result.Stopped = true; Log("启动已取消。"); }
        catch (Exception e) { result.Error = e.Message; Log("错误：" + e); }
        finally {
            Status("正在清理临时会话…");
            if (session != null) {
                SessionTools.KillOwnedProcesses(session);
                string engineLog = Path.Combine(LauncherPaths.UserRoot, "instances", profile.Id, "profile", "logs", "main.log");
                try { if (File.Exists(engineLog)) File.Copy(engineLog, result.LogFile + ".engine.log", true); } catch (IOException) { }
                if (sessionLock != null) sessionLock.Dispose();
                for (int i = 0; i < 20 && Directory.Exists(session); i++) { if (SessionTools.Cleanup(session)) break; Thread.Sleep(250); }
                result.CleanupComplete = !Directory.Exists(session);
                Log(result.CleanupComplete ? "临时会话已清理。" : "文件仍被占用，保留到下次启动清理：" + session);
            }
            if (process != null) process.Dispose();
            if (acquired) gameLock.ReleaseMutex(); if (gameLock != null) gameLock.Dispose();
            Log("游戏会话结束，退出码：" + result.ExitCode);
            if (writer != null) writer.Dispose(); writer = null;
            if (Finished != null) Finished(result);
        }
    }
    void CopyTree(string source, string target) {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new IOException("不支持链接形式的引擎目录：" + source);
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source)) {
            CheckStop(); if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("引擎包含链接文件。");
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), false);
        }
        foreach (string dir in Directory.GetDirectories(source)) CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
