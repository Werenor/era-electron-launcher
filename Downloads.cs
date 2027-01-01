using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class DownloadAsset {
    internal string Name, Url, Tag;
    internal bool Direct { get { Uri uri; return Uri.TryCreate(Url,UriKind.Absolute,out uri) && uri.Scheme=="https" && uri.AbsolutePath.EndsWith(".zip",StringComparison.OrdinalIgnoreCase); } }
    public override string ToString() {return Tag+" · "+Name+(Direct?"（直接下载）":"（浏览器下载）");}
}
internal sealed class LauncherRelease { internal bool FromPage; internal string Tag, Url, Notes, PackageName, PackageUrl, ChecksumUrl; }
internal static class Downloads {
    internal const string EngineApi="https://gitgud.io/api/v4/projects/29406/releases?per_page=50";
    internal const string UpdateApi="https://api.github.com/repos/Werenor/era-electron-launcher/releases/latest";
    internal static void ConfigureTls() {
        // Zero is SystemDefault on runtimes that support OS negotiation.
        try {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)0;
        } catch (NotSupportedException) {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        }
    }
    static HttpClient Client() {
        Downloads.ConfigureTls();
        var client=new HttpClient {Timeout=TimeSpan.FromSeconds(30)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EreDeck/0.8.4");return client;
    }
    static Dictionary<string,object> Dict(object value) {return (Dictionary<string,object>)value;}
    static string Str(Dictionary<string,object> d,string key) {return d.ContainsKey(key)?Convert.ToString(d[key]):"";}
    internal static List<DownloadAsset> ParseEngines(string json) {
        var result=new List<DownloadAsset>();
        foreach(var item in (object[])new JavaScriptSerializer().DeserializeObject(json)) {
            var release=Dict(item); if(!release.ContainsKey("assets"))continue;
            var assets=Dict(release["assets"]); if(!assets.ContainsKey("links"))continue;
            foreach(var entry in (object[])assets["links"]) {
                var link=Dict(entry);string url=Str(link,"direct_asset_url");if(String.IsNullOrEmpty(url))url=Str(link,"url");
                Uri uri;if(!Uri.TryCreate(url,UriKind.Absolute,out uri)||uri.Scheme!="https")continue;
                result.Add(new DownloadAsset {Tag=Str(release,"tag_name"),Name=Str(link,"name"),Url=url});
            }
        }
        return result;
    }
    internal static async Task<List<DownloadAsset>> Engines() {using(var client=Client()) using(var response=await client.GetAsync(EngineApi)) { NetworkDiagnostics.CheckStatus(response); return ParseEngines(await response.Content.ReadAsStringAsync()); }}
    const string Releases = "https://github.com/Werenor/era-electron-launcher/releases/";
    internal static LauncherRelease FromLatestRedirect(Uri location) {
        string prefix = Releases + "tag/";
        if (location == null || !location.IsAbsoluteUri || !location.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal))
            throw new IOException("无法确认启动器正式发布地址。");
        string tag = location.AbsoluteUri.Substring(prefix.Length);
        Version version;
        if (!tag.StartsWith("v", StringComparison.Ordinal) || !Version.TryParse(tag.Substring(1), out version)
            || version.Build < 0 || version.Revision >= 0 || tag != "v" + version)
            throw new IOException("无法识别正式发布版本号。");
        string name = "EreDeck-" + tag + "-win-x64.zip";
        string download = Releases + "download/" + tag + "/";
        return new LauncherRelease { FromPage=true, Tag=tag, Url=location.AbsoluteUri, PackageName=name,
            Notes="GitHub API 暂时受限，已通过正式发布页确认版本。", PackageUrl=download + name,
            ChecksumUrl=download + "SHA256SUMS.txt" };
    }
    static async Task<LauncherRelease> LatestFromPage() {
        using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false }) { Timeout=TimeSpan.FromSeconds(30) })
        using (var response = await client.GetAsync(Releases + "latest", HttpCompletionOption.ResponseHeadersRead)) {
            if (response.StatusCode != HttpStatusCode.Found && response.StatusCode != HttpStatusCode.MovedPermanently)
                throw new IOException("无法从 GitHub 发布页检查更新。");
            return FromLatestRedirect(response.Headers.Location);
        }
    }
    internal static async Task<LauncherRelease> LauncherLatest() {
        using(var client=Client())
        using(var response=await client.GetAsync(UpdateApi)) {
            if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                return await LatestFromPage();
            NetworkDiagnostics.CheckStatus(response);
            var data=Dict(new JavaScriptSerializer().DeserializeObject(await response.Content.ReadAsStringAsync()));
            string url=Str(data,"html_url");
            if(!url.StartsWith("https://github.com/Werenor/era-electron-launcher/releases/",StringComparison.Ordinal))throw new IOException("更新地址不属于启动器项目。");
            string notes=Str(data,"body"); if(notes.Length>1800)notes=notes.Substring(0,1800)+"…";
            string tag=Str(data,"tag_name");
            var release = new LauncherRelease {Tag=tag, Url=url, Notes=notes};
            string prefix = "https://github.com/Werenor/era-electron-launcher/releases/download/"
                + Uri.EscapeDataString(tag) + "/";
            object assets;
            if (data.TryGetValue("assets", out assets) && assets is object[]) {
                foreach (var item in (object[])assets) {
                    var asset = Dict(item);
                    string name = Str(asset,"name"), link = Str(asset,"browser_download_url");
                    if (link != prefix + name) continue;
                    if (name == "SHA256SUMS.txt") release.ChecksumUrl = link;
                    if (name == "Era-Electron-Launcher-" + tag + "-win-x64.zip"
                        || name == "EreDeck-" + tag + "-win-x64.zip") {
                        release.PackageName = name;
                        release.PackageUrl = link;
                    }
                }
            }
            return release;
        }
    }
    internal static async Task DownloadLauncherFile(string url, string path, long limit) {
        using (var client = Client())
        using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead)) {
            NetworkDiagnostics.CheckStatus(response);
            long? length = response.Content.Headers.ContentLength;
            if (length > limit) throw new IOException("更新附件超过大小限制。");
            using (var input = await response.Content.ReadAsStreamAsync())
            using (var output = new FileStream(path, FileMode.CreateNew)) {
                var buffer = new byte[32768];
                using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(2))) {
                    long total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token)) > 0) {
                        total += read;
                        if (total > limit) throw new IOException("更新附件超过大小限制。");
                        await output.WriteAsync(buffer, 0, read, timeout.Token);
                    }
                    if (length.HasValue && total != length.Value) throw new IOException("更新附件下载不完整。");
                }
            }
        }
    }

    internal static async Task<string> DownloadAndInstall(DownloadAsset asset,string parent,Action<string> progress) {
        if(!asset.Direct)throw new IOException("此资源需要浏览器下载。");
        string cache=Path.Combine(LauncherPaths.UserRoot,"downloads");Directory.CreateDirectory(cache);
        string file=Path.Combine(cache,Guid.NewGuid().ToString("N")+".zip.part");
        try {
            using(var client=Client()) {
                client.Timeout=TimeSpan.FromMinutes(30);
                using(var response=await client.GetAsync(asset.Url,HttpCompletionOption.ResponseHeadersRead)) {
                    NetworkDiagnostics.CheckStatus(response); long total=response.Content.Headers.ContentLength??0,received=0;
                    if(total>2L*1024*1024*1024)throw new IOException("下载包超过 2GB 上限。");
                    using(var input=await response.Content.ReadAsStreamAsync()) using(var output=File.Create(file)) {
                        byte[] buffer=new byte[131072];int n;long last=0;
                        while((n=await input.ReadAsync(buffer,0,buffer.Length))>0) {
                            received+=n;if(received>2L*1024*1024*1024)throw new IOException("下载包超过 2GB 上限。");
                            await output.WriteAsync(buffer,0,n);
                            if(received-last>=1024*1024) {progress("下载引擎："+(received/1024/1024)+" MB"+(total>0?" / "+(total/1024/1024)+" MB":""));last=received;}
                        }
                        if(total>0 && received!=total)throw new IOException("下载文件不完整。");
                    }
                }
            }
            progress("正在解压和验证引擎…");return await Task.Run(()=>InstallZip(file,parent));
        } finally {if(File.Exists(file))File.Delete(file);}
    }
    internal static string InstallZip(string file,string parent) {
        parent=Path.GetFullPath(parent);Directory.CreateDirectory(parent);
        string stage=Path.Combine(parent,".ere-install-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
        try {
            using(var zip=ZipFile.OpenRead(file)) {
                if(zip.Entries.Count>20000)throw new IOException("ZIP 文件条目过多。");long size=0;
                foreach(var entry in zip.Entries) {
                    size+=entry.Length;if(size>4L*1024*1024*1024)throw new IOException("解压内容超过 4GB 上限。");
                    string path=SafeEntry(stage,entry.FullName);
                    if(((entry.ExternalAttributes>>16)&0xF000)==0xA000)throw new IOException("不支持 ZIP 符号链接。");
                    if(entry.FullName.EndsWith("/")||entry.FullName.EndsWith("\\")) {Directory.CreateDirectory(path);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var input=entry.Open()) using(var output=new FileStream(path,FileMode.CreateNew))input.CopyTo(output);
                }
            }
            string root=FindEngine(stage,0);if(root==null)throw new IOException("ZIP 中未找到 Windows Era-Electron 引擎。");
            var install=new EngineInstall {Directory=root};EngineCatalog.Inspect(install);
            string version=new string(install.Version.Select(c=>Char.IsLetterOrDigit(c)||c=='.'||c=='-'?c:'_').ToArray());
            string destination=Path.Combine(parent,"ERE_"+version+"_"+Guid.NewGuid().ToString("N").Substring(0,8));
            Directory.Move(root,destination);return destination;
        } finally {if(Directory.Exists(stage))Directory.Delete(stage,true);}
    }
    internal static string SafeEntry(string root,string name) {
        if(String.IsNullOrEmpty(name)||name.Contains(":"))throw new IOException("ZIP 路径无效。");
        string path=Path.GetFullPath(Path.Combine(root,name.Replace('/',Path.DirectorySeparatorChar)));
        if(!path.StartsWith(Path.GetFullPath(root).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("ZIP 路径越界。");
        return path;
    }
    static string FindEngine(string root,int depth) {
        if(File.Exists(Path.Combine(root,"resources","app.asar"))||File.Exists(Path.Combine(root,"resources","app","package.json"))) {
            try {EngineCatalog.Executable(root);return root;}catch(IOException){}
        }
        if(depth>=5)return null;
        foreach(string directory in Directory.GetDirectories(root)) {string found=FindEngine(directory,depth+1);if(found!=null)return found;}
        return null;
    }
}
internal sealed class ReleaseDialog : Form {
    readonly ListBox assets=new ListBox {Dock=DockStyle.Fill};
    readonly Label hint=new Label {Dock=DockStyle.Top,Height=48,Text="正在读取官方发布列表…"};
    internal DownloadAsset Selected {get{return assets.SelectedItem as DownloadAsset;}}
    internal ReleaseDialog() {
        Text="下载 Era-Electron 引擎";Width=720;Height=420;StartPosition=FormStartPosition.CenterParent;
        var ok=new Button {Text="下载所选版本",Dock=DockStyle.Bottom,Height=40,Enabled=false};
        ok.Click+=(s,e)=>{if(Selected!=null){DialogResult=DialogResult.OK;Close();}};
        Controls.Add(assets);Controls.Add(hint);Controls.Add(ok);
        Shown+=async(s,e)=>{try {
            var list=await Downloads.Engines();if(IsDisposed)return;
            foreach(var item in list)assets.Items.Add(item);
            if(list.Count>0){assets.SelectedIndex=0;ok.Enabled=true;hint.Text="请选择版本和下载资源；网盘链接会打开浏览器。";}
            else hint.Text="官方暂未提供可用下载链接，可通过官方发布页下载。";
        }catch(Exception error){if(!IsDisposed)hint.Text="获取发布列表失败："+NetworkDiagnostics.Explain(error);}};
    }
}
