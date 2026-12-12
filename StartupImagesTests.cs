using System;
using System.IO;

internal static class StartupImagesTests {
    internal static void Run(string root) {
        string dir = Directory.CreateDirectory(Path.Combine(root, "res", "startup")).FullName;
        string csv = Path.Combine(dir, "images.csv");
        Action refresh = () => StartupImages.Refresh(root, message => {});
        File.WriteAllText(csv, "manual");
        refresh();
        if (File.ReadAllText(csv) != "manual") throw new Exception("opt-in required");
        File.WriteAllText(Path.Combine(dir, "auto-images.txt"), "");
        File.WriteAllText(Path.Combine(dir, "skip,me.png"), "");
        Directory.CreateDirectory(Path.Combine(dir, "folder.png"));
        refresh();
        if (File.ReadAllText(csv) != "") throw new Exception("empty startup folder");
        File.Delete(csv);
        string picture = Path.Combine(dir, "茶会 1.PNG");
        File.WriteAllText(picture, "");
        File.WriteAllText(Path.Combine(dir, "a.webp"), "");
        refresh();
        if (File.ReadAllText(csv) != "startup_picture_1,a.webp\nstartup_picture_2,茶会 1.PNG\n")
            throw new Exception("startup image discovery");
        File.Delete(picture);
        refresh();
        if (File.ReadAllText(csv) != "startup_picture_1,a.webp\n") throw new Exception("startup removal");
    }
}
