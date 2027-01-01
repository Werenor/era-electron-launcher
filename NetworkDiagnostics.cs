using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

internal static class NetworkDiagnostics {
    internal static string HttpError(int status, string remaining, bool retry) {
        if (status == 429 || (status == 403 && (remaining == "0" || retry)))
            return "接口请求受限（HTTP " + status + "），请稍后重试。";
        if (status == 403) return "访问被拒绝（HTTP 403），请检查仓库权限。";
        if (status == 407) return "代理需要身份验证（HTTP 407）。";
        return null;
    }

    internal static void CheckStatus(HttpResponseMessage response) {
        System.Collections.Generic.IEnumerable<string> values;
        string remaining = response.Headers.TryGetValues("X-RateLimit-Remaining", out values)
            ? String.Join("", values) : null;
        string error = HttpError((int)response.StatusCode, remaining, response.Headers.Contains("Retry-After"));
        if (error != null) throw new NetworkStatusException(error);
        if (!response.IsSuccessStatusCode) throw new NetworkStatusException("服务器返回 HTTP " + (int)response.StatusCode + "。");
    }

    internal static string Explain(Exception error, bool report = false) {
        for (Exception e = error; e != null; e = e.InnerException) {
            var web = e as WebException;
            if (web != null) {
                var response = web.Response as HttpWebResponse;
                if (response != null) {
                    int code = (int)response.StatusCode;
                    return HttpError(code, response.Headers["X-RateLimit-Remaining"], response.Headers["Retry-After"] != null)
                        ?? "服务器返回 HTTP " + code + "。";
                }
                switch (web.Status) {
                    case WebExceptionStatus.TrustFailure: return "证书验证失败，请检查系统时间、受信任证书和代理。";
                    case WebExceptionStatus.SecureChannelFailure: return "TLS 握手失败，请检查系统是否支持 TLS 1.3 及代理兼容性。";
                    case WebExceptionStatus.NameResolutionFailure:
                    case WebExceptionStatus.ProxyNameResolutionFailure: return "域名解析失败，请检查 DNS 和系统代理。";
                    case WebExceptionStatus.ConnectFailure: return "无法连接服务器，请检查网络和系统代理。";
                    case WebExceptionStatus.Timeout: return "连接超时，请检查网络和系统代理后重试。";
                }
            }
            if (e is TimeoutException || e is TaskCanceledException)
                return "请求超时，请检查网络和系统代理后重试。";
        }
        if (report && !(error is NetworkStatusException))
            return "检查失败（" + error.GetType().Name + "），请在对应页面查看详情。";
        return error.Message;
    }

    internal sealed class NetworkStatusException : IOException {
        internal NetworkStatusException(string text) : base(text) {}
    }

    static string Route(string url) {
        try {
            var proxy = WebRequest.DefaultWebProxy;
            return proxy == null || proxy.IsBypassed(new Uri(url)) ? "直连" : "使用系统代理";
        } catch { return "无法读取代理设置"; }
    }

    static async Task<string> Probe(string name, Func<Task<string>> check) {
        try { return name + "  " + await check(); }
        catch (Exception e) { return name + "  " + Explain(e, true); }
    }

    internal static async Task<string> Run(string directory) {
        Downloads.ConfigureTls();
        string policy = (int)ServicePointManager.SecurityProtocol == 0 ? "系统默认协商" : "兼容模式 TLS 1.2";
        var engines = Probe("GitGud", async () => {
            var list = await Downloads.Engines();
            return "HTTPS 连接成功，可用引擎 " + list.Count + " 项";
        });
        var launcher = Probe("GitHub", async () => {
            var release = await Downloads.LauncherLatest();
            return "HTTPS 连接成功，启动器 " + release.Tag +
                (release.FromPage ? "（API 拒绝访问或限流，已改用发布页）" : "（更新接口）");
        });
        var game = Probe("游戏更新", async () => {
            if (directory == null) return "跳过，未选择游戏";
            if (GameUpdates.Read(directory) == null) return "跳过，未声明更新仓库";
            var result = await GameUpdates.Check(directory);
            return result.Comparison == 0 ? "当前版本与发布分支一致" :
                result.Comparison > 0 ? "有可用更新" :
                result.Comparison < 0 ? "本地版本较新" : "已连接，版本无法比较";
        });
        return String.Join(Environment.NewLine, new[] {
            "EreDeck " + typeof(NetworkDiagnostics).Assembly.GetName().Version.ToString(3) + "  |  TLS 策略  " + policy,
            "GitGud  " + Route(Downloads.EngineApi) + "    GitHub API  " + Route(Downloads.UpdateApi),
            await engines, await launcher, await game });
    }
}
