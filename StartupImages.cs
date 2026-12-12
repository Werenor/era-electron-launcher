using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

internal static class StartupImages {
    static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        ".png", ".jpg", ".jpeg", ".gif", ".webp"
    };

    internal static void Refresh(string game, Action<string> log) {
        string res = Path.Combine(game, "res");
        string folder = Path.Combine(res, "startup");
        if (!File.Exists(Path.Combine(folder, "auto-images.txt"))) return;
        string csv = Path.Combine(folder, "images.csv");
        foreach (string path in new[] { res, folder, csv }) {
            if ((Directory.Exists(path) || File.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("启动图目录或注册表不能是链接：" + path);
        }

        var files = Directory.GetFiles(folder);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        var rows = new StringBuilder();
        int count = 0;
        foreach (string file in files) {
            if (!Extensions.Contains(Path.GetExtension(file))) continue;
            string name = Path.GetFileName(file);
            if (name.IndexOfAny(new[] { ',', ';', '\t' }) >= 0 || name.Trim() != name ||
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) {
                log("跳过启动图：" + name);
                continue;
            }
            rows.Append("startup_picture_").Append(++count).Append(',').Append(name).Append('\n');
        }
        log("启动图数量：" + count);
        string text = rows.ToString();
        if (File.Exists(csv) && File.ReadAllText(csv).Replace("\r\n", "\n") == text) return;
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(csv)) File.Replace(temp, csv, null);
            else File.Move(temp, csv);
        } finally { File.Delete(temp); }
    }
}
