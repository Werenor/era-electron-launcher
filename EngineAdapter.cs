using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal static class EngineAdapter {
    internal static string ReplaceOnce(string text, string old, string replacement) {
        int index = text.IndexOf(old, StringComparison.Ordinal);
        if (index < 0 || text.IndexOf(old, index + old.Length, StringComparison.Ordinal) >= 0) throw new InvalidDataException("引擎启动通道与适配器不匹配。");
        return text.Substring(0, index) + replacement + text.Substring(index + old.Length);
    }
    internal static void PreparePreferences(string profileDirectory, string gameDirectory) {
        Directory.CreateDirectory(profileDirectory); string file = Path.Combine(profileDirectory, "config.json");
        var data = File.Exists(file) ? LauncherStore.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) : new Dictionary<string, object>();
        data["last"] = gameDirectory;
        File.WriteAllText(file, LauncherStore.Json.Serialize(data), new UTF8Encoding(false));
    }
}
