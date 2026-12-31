using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AILink
{
    public class FetchResult { public TaskRecord Task; public string Body = ""; public int Status; public string ContentType = ""; public string HeadersJson = ""; public string Error = ""; public bool Ok { get { return string.IsNullOrEmpty(Error); } } }
    public class DownloadResult { public TaskRecord Task; public string Error = ""; public bool Ok { get { return string.IsNullOrEmpty(Error); } } }
    public class GitResult { public TaskRecord Task; public int ExitCode; public string StdOut = ""; public string StdErr = ""; public string Error = ""; public bool Ok { get { return string.IsNullOrEmpty(Error); } } }
    public class BrowserResult { public TaskRecord Task; public int DebugPort; public string ProfileDir = ""; public string Error = ""; public bool Ok { get { return string.IsNullOrEmpty(Error); } } }

    public static class TaskRunner
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Process> _browserProcs = new System.Collections.Concurrent.ConcurrentDictionary<string, Process>();

        public static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return ""; }
        }

        private static TaskRuntime Begin(string kind, string function, string clientId, string projectId, string url, out RouteDecision d, out string error)
        {
            error = "";
            string host = HostOf(url);
            d = PolicyEngine.Evaluate(function, host, clientId, projectId);
            if (!d.Ok) { error = d.Error; return null; }
            if (d.NeedsConfirm) { error = "NEEDS_CONFIRM: 该功能策略为每次询问，请在主窗口确认后再执行"; return null; }
            if (d.Protected && d.NodeId == "direct") { error = "SAFE_MODE_NO_DIRECT: 安全模式下禁止直连"; return null; }
            if (SafeMode.IsBlocked(null, d.NodeId)) { error = "SAFE_BLOCKED: 线路处于安全封锁状态，需在主窗口人工解锁"; return null; }
            var target = PolicyEngine.TargetFor(d.NodeId);
            if (target == null) { error = "NO_ROUTE: 无法解析线路 " + d.NodeId; return null; }
            var rec = new TaskRecord
            {
                Kind = kind, Function = function, ClientId = clientId ?? "", ProjectId = projectId ?? "",
                Url = url ?? "", TargetHost = host, RouteMode = d.Mode,
                Protected = d.Protected, FixedEgress = d.FixedEgress, ExpectedIp = d.ExpectedIp,
                Meta = d.RuleName
            };
            return TaskManager.Instance.Create(rec, target);
        }

        public static string CheckExitIp(RouteTarget target)
        {
            var url = ConfigStore.Config.Settings.EgressCheckUrl;
            var r = HttpGet(target, url, 15000, 65536);
            if (!string.IsNullOrEmpty(r.Error)) return "";
            var m = Regex.Match(r.Body ?? "", @"\b(\d{1,3}(?:\.\d{1,3}){3})\b");
            return m.Success ? m.Groups[1].Value : "";
        }

        // ---------------- raw HTTP over route ----------------

        public class HttpResp { public int Status; public Dictionary<string, string> Headers = new Dictionary<string, string>(); public List<string> SetCookies = new List<string>(); public string Body = ""; public string Error = ""; }

        public static HttpResp HttpGet(RouteTarget target, string url, int timeoutMs, int maxBytes)
        {
            try { return HttpRequestAsync(target, "GET", url, timeoutMs, maxBytes, null, null, CancellationToken.None, null, null).GetAwaiter().GetResult(); }
            catch (Exception ex) { return new HttpResp { Error = ex.Message }; }
        }

        private static Task<HttpResp> HttpGetAsync(RouteTarget target, string url, int timeoutMs, int maxBytes, string savePath, Action<long, long> progress, CancellationToken ct)
        {
            return HttpRequestAsync(target, "GET", url, timeoutMs, maxBytes, savePath, progress, ct, null, null);
        }

        private static async Task<HttpResp> HttpRequestAsync(RouteTarget target, string method, string url, int timeoutMs, int maxBytes, string savePath, Action<long, long> progress, CancellationToken ct, byte[] body, Dictionary<string, string> headers)
        {
            var resp = new HttpResp();
            method = string.IsNullOrEmpty(method) ? "GET" : method.ToUpperInvariant();
            var uri = new Uri(url);
            int port = uri.Port;
            TcpClient cli = await Upstream.ConnectAsync(uri.Host, port, target, timeoutMs);
            Stream s = cli.GetStream();
            if (uri.Scheme == "https")
            {
                var ssl = new SslStream(s, false);
                // .NET Framework 4.8 的 SslStream 无参重载默认只到 TLS 1.0，现代站点握手会报「调用 SSPI 失败」；显式启用 TLS 1.2/1.3。
                await ssl.AuthenticateAsClientAsync(uri.Host, null, SslProtocols.Tls12 | (SslProtocols)12288, false);
                s = ssl;
            }
            var rd = new StreamReaderEx(s);
            string path = uri.PathAndQuery;
            var hs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            hs["User-Agent"] = "AILink/1.0"; hs["Accept"] = "*/*"; hs["Accept-Encoding"] = "identity"; hs["Connection"] = "close";
            if (headers != null) foreach (var kv in headers) { if (string.IsNullOrEmpty(kv.Key)) continue; hs[kv.Key.Trim()] = kv.Value ?? ""; }
            if (body != null && body.Length > 0) hs["Content-Length"] = body.Length.ToString();
            else if (method == "POST" || method == "PUT" || method == "PATCH") hs["Content-Length"] = "0";
            hs.Remove("Host");

            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(uri.Host).Append("\r\n");
            foreach (var kv in hs) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            sb.Append("\r\n");
            var b = Encoding.UTF8.GetBytes(sb.ToString());
            await s.WriteAsync(b, 0, b.Length);
            if (body != null && body.Length > 0) await s.WriteAsync(body, 0, body.Length);
            await s.FlushAsync();

            string statusLine = await rd.ReadLineAsync(timeoutMs);
            if (statusLine == null) throw new Exception("上游无响应");
            var parts = statusLine.Split(' ');
            if (parts.Length < 2) throw new Exception("响应格式错误: " + statusLine);
            resp.Status = int.Parse(parts[1]);
            while (true)
            {
                var line = await rd.ReadLineAsync(timeoutMs);
                if (line == null || line.Length == 0) break;
                int c = line.IndexOf(':');
                if (c > 0)
                {
                    var k = line.Substring(0, c).Trim().ToLowerInvariant();
                    var v = line.Substring(c + 1).Trim();
                    if (k == "set-cookie") resp.SetCookies.Add(v);
                    else resp.Headers[k] = v;
                }
            }

            bool noBody = method == "HEAD" || resp.Status == 204 || resp.Status == 304;
            bool chunked = resp.Headers.ContainsKey("transfer-encoding") && resp.Headers["transfer-encoding"].ToLowerInvariant().Contains("chunked");
            long contentLen = -1;
            if (resp.Headers.ContainsKey("content-length")) long.TryParse(resp.Headers["content-length"], out contentLen);

            FileStream fs = null;
            if (!string.IsNullOrEmpty(savePath))
            {
                fs = new FileStream(savePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            }
            var ms = fs == null ? new MemoryStream() : null;
            long total = 0;
            var buf = new byte[32768];

            if (!noBody && chunked)
            {
                while (true)
                {
                    var sizeLine = await rd.ReadLineAsync(timeoutMs);
                    if (sizeLine == null) break;
                    sizeLine = sizeLine.Trim();
                    int semi = sizeLine.IndexOf(';'); if (semi > 0) sizeLine = sizeLine.Substring(0, semi);
                    int size; if (!int.TryParse(sizeLine, System.Globalization.NumberStyles.HexNumber, null, out size)) break;
                    if (size == 0) break;
                    int remain = size;
                    while (remain > 0)
                    {
                        int n = await rd.ReadAsync(buf, 0, Math.Min(buf.Length, remain), timeoutMs);
                        if (n <= 0) break;
                        if (fs != null) await fs.WriteAsync(buf, 0, n); else if (ms.Length < maxBytes) ms.Write(buf, 0, n);
                        total += n; remain -= n;
                        if (progress != null) progress(total, -1);
                        if (ct.IsCancellationRequested) throw new OperationCanceledException();
                    }
                    await rd.ReadLineAsync(timeoutMs);
                }
            }
            else if (!noBody)
            {
                while (true)
                {
                    if (contentLen >= 0 && total >= contentLen) break;
                    int want = buf.Length;
                    if (contentLen >= 0) want = (int)Math.Min(want, contentLen - total);
                    int n = await rd.ReadAsync(buf, 0, want, timeoutMs);
                    if (n <= 0) break;
                    if (fs != null) await fs.WriteAsync(buf, 0, n); else if (ms.Length < maxBytes) ms.Write(buf, 0, n);
                    total += n;
                    if (progress != null) progress(total, contentLen);
                    if (ct.IsCancellationRequested) throw new OperationCanceledException();
                }
            }
            if (fs != null) { await fs.FlushAsync(); fs.Close(); }
            else resp.Body = Encoding.UTF8.GetString(ms.ToArray());
            try { cli.Close(); } catch { }
            return resp;
        }

        // ---------------- fetch ----------------

        public static FetchResult Fetch(string clientId, string function, string projectId, string url, int maxBytes)
        {
            var res = new FetchResult();
            RouteDecision d; string err;
            var rt = Begin("fetch", function ?? "fetch", clientId, projectId, url, out d, out err);
            if (rt == null) { res.Error = err; return res; }
            res.Task = rt.Record;
            rt.Record.State = "running"; rt.Record.StartedAt = Json.NowMs();
            try
            {
                if (d.FixedEgress)
                {
                    if (string.IsNullOrEmpty(d.ExpectedIp)) { res.Error = "FIXED_EGRESS_UNCONFIGURED: 未配置该节点的预期出口 IP"; }
                    else
                    {
                        var ip = CheckExitIp(rt.Target);
                        rt.Record.ActualIp = ip;
                        if (ip != d.ExpectedIp) res.Error = "EGRESS_MISMATCH: 实际出口 " + (ip.Length == 0 ? "未知" : ip) + " 与预期 " + d.ExpectedIp + " 不符";
                    }
                    if (res.Error.Length > 0) { TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                }
                var hr = HttpGetAsync(rt.Target, url, 30000, maxBytes, null, null, rt.Cts.Token).GetAwaiter().GetResult();
                res.Status = hr.Status; res.Body = hr.Body ?? ""; res.ContentType = hr.Headers.ContainsKey("content-type") ? hr.Headers["content-type"] : "";
                rt.Record.Bytes = res.Body.Length;
                if (hr.Status >= 400) res.Error = "HTTP " + hr.Status;
                TaskManager.Instance.Finish(rt, res.Error.Length == 0 ? "done" : "failed", res.Error);
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                TaskManager.Instance.Finish(rt, "failed", ex.Message);
                return res;
            }
        }

        // ---------------- generic HTTP (cli http / upload) ----------------

        public static FetchResult HttpCall(string clientId, string function, string projectId, string url, string method, string[] headerLines, string bodyText, string dataFile, string cookieJar, int maxBytes, int timeoutMs)
        {
            var res = new FetchResult();
            RouteDecision d; string err;
            var rt = Begin("http", string.IsNullOrEmpty(function) ? "fetch" : function, clientId, projectId, url, out d, out err);
            if (rt == null) { res.Error = err; return res; }
            res.Task = rt.Record;
            rt.Record.State = "running"; rt.Record.StartedAt = Json.NowMs();
            try
            {
                if (d.FixedEgress)
                {
                    if (string.IsNullOrEmpty(d.ExpectedIp)) res.Error = "FIXED_EGRESS_UNCONFIGURED: 未配置该节点的预期出口 IP";
                    else
                    {
                        var ip = CheckExitIp(rt.Target);
                        rt.Record.ActualIp = ip;
                        if (ip != d.ExpectedIp) res.Error = "EGRESS_MISMATCH: 实际出口 " + (ip.Length == 0 ? "未知" : ip) + " 与预期 " + d.ExpectedIp + " 不符";
                    }
                    if (res.Error.Length > 0) { TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                }
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (headerLines != null)
                {
                    foreach (var hl in headerLines)
                    {
                        if (string.IsNullOrEmpty(hl)) continue;
                        int c = hl.IndexOf(':');
                        if (c > 0) headers[hl.Substring(0, c).Trim()] = hl.Substring(c + 1).Trim();
                    }
                }
                if (!string.IsNullOrEmpty(cookieJar))
                {
                    var ck = CookieJar.HeaderFor(cookieJar, HostOf(url));
                    if (ck.Length > 0)
                    {
                        string cur;
                        if (headers.TryGetValue("Cookie", out cur) && cur.Length > 0) headers["Cookie"] = cur + "; " + ck;
                        else headers["Cookie"] = ck;
                    }
                }
                byte[] body = null;
                if (!string.IsNullOrEmpty(dataFile))
                {
                    if (!File.Exists(dataFile)) { res.Error = "找不到上传文件: " + dataFile; TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                    body = File.ReadAllBytes(dataFile);
                    if (string.IsNullOrEmpty(method)) method = "PUT";
                }
                else if (!string.IsNullOrEmpty(bodyText)) body = Encoding.UTF8.GetBytes(bodyText);

                var hr = HttpRequestAsync(rt.Target, string.IsNullOrEmpty(method) ? "GET" : method, url, timeoutMs > 0 ? timeoutMs : 30000, maxBytes > 0 ? maxBytes : 200000, null, null, rt.Cts.Token, body, headers).GetAwaiter().GetResult();
                res.Status = hr.Status;
                res.Body = hr.Body ?? "";
                res.ContentType = hr.Headers.ContainsKey("content-type") ? hr.Headers["content-type"] : "";
                res.HeadersJson = Json.To(hr.Headers);
                if (!string.IsNullOrEmpty(cookieJar)) CookieJar.Absorb(cookieJar, HostOf(url), hr.SetCookies);
                rt.Record.Bytes = (body != null ? body.Length : 0) + res.Body.Length;
                TaskManager.Instance.Finish(rt, "done", "");
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                TaskManager.Instance.Finish(rt, "failed", ex.Message);
                return res;
            }
        }

        // ---------------- download ----------------

        public static DownloadResult Download(string clientId, string function, string projectId, string url, string destPath, bool resume, int connections = 1)
        {
            var res = new DownloadResult();
            RouteDecision d; string err;
            var rt = Begin("download", function ?? "download", clientId, projectId, url, out d, out err);
            if (rt == null) { res.Error = err; return res; }
            res.Task = rt.Record;
            rt.Record.State = "running"; rt.Record.StartedAt = Json.NowMs();
            try
            {
                if (string.IsNullOrEmpty(destPath))
                {
                    var fn = Path.GetFileName(new Uri(url).AbsolutePath);
                    if (string.IsNullOrEmpty(fn)) fn = "download.bin";
                    destPath = Path.Combine(string.IsNullOrEmpty(ConfigStore.Config.Settings.DownloadDir) ? AppPaths.DownloadDir : ConfigStore.Config.Settings.DownloadDir, fn);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destPath)));
                rt.Record.FilePath = destPath;
                if (d.FixedEgress)
                {
                    if (string.IsNullOrEmpty(d.ExpectedIp)) res.Error = "FIXED_EGRESS_UNCONFIGURED: 未配置该节点的预期出口 IP";
                    else
                    {
                        var ip = CheckExitIp(rt.Target);
                        rt.Record.ActualIp = ip;
                        if (ip != d.ExpectedIp) res.Error = "EGRESS_MISMATCH: 实际出口 " + (ip.Length == 0 ? "未知" : ip) + " 与预期 " + d.ExpectedIp + " 不符";
                    }
                    if (res.Error.Length > 0) { TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                }
                if (connections < 1) connections = 1;
                if (connections > 8) connections = 8;
                var part = destPath + ".part";

                long total = -1; bool rangeOk = false;
                try
                {
                    var head = HttpRequestAsync(rt.Target, "HEAD", url, 30000, 0, null, null, rt.Cts.Token, null, null).GetAwaiter().GetResult();
                    string cl, ar;
                    if (head.Headers.TryGetValue("content-length", out cl)) long.TryParse(cl, out total);
                    if (head.Headers.TryGetValue("accept-ranges", out ar) && ar != null && ar.ToLowerInvariant().Contains("bytes")) rangeOk = true;
                }
                catch { }

                if (total > 0 && rangeOk && (connections > 1 || resume))
                {
                    var names = new List<string>(); var expects = new List<long>();
                    long chunk = (total + connections - 1) / connections;
                    var tasks = new List<Task<HttpResp>>();
                    try
                    {
                        for (int i = 0; i < connections; i++)
                        {
                            long start = i * chunk; if (start >= total) break;
                            long end = Math.Min(total - 1, start + chunk - 1);
                            string cf = destPath + ".part" + i;
                            names.Add(cf); expects.Add(end - start + 1);
                            if (resume && File.Exists(cf) && new FileInfo(cf).Length == (end - start + 1)) continue;
                            if (File.Exists(cf)) File.Delete(cf);
                            var hs = new Dictionary<string, string> { { "Range", "bytes=" + start + "-" + end } };
                            tasks.Add(HttpRequestAsync(rt.Target, "GET", url, 600000, int.MaxValue, cf, null, rt.Cts.Token, null, hs));
                        }
                        while (tasks.Count > 0)
                        {
                            var r = tasks[0].GetAwaiter().GetResult(); tasks.RemoveAt(0);
                            if (r.Status != 206 && r.Status != 200) throw new Exception("分片下载 HTTP " + r.Status);
                        }
                        long sum = 0;
                        for (int i = 0; i < names.Count; i++)
                        {
                            if (!File.Exists(names[i])) throw new Exception("分片文件缺失: " + names[i]);
                            long len = new FileInfo(names[i]).Length;
                            if (len != expects[i]) throw new Exception("分片长度不符: 期望 " + expects[i] + " 实际 " + len);
                            sum += len;
                        }
                        using (var fo = new FileStream(part, FileMode.Create, FileAccess.Write))
                        {
                            foreach (var cf in names)
                            {
                                using (var fi = new FileStream(cf, FileMode.Open, FileAccess.Read))
                                {
                                    var buf = new byte[65536]; int n;
                                    while ((n = fi.Read(buf, 0, buf.Length)) > 0) fo.Write(buf, 0, n);
                                }
                            }
                        }
                        foreach (var cf in names) { try { File.Delete(cf); } catch { } }
                        if (File.Exists(destPath)) File.Delete(destPath);
                        File.Move(part, destPath);
                        rt.Record.TotalBytes = total; rt.Record.Bytes = sum;
                        rt.Record.Meta = "parts=" + connections + " range=true size=" + total;
                        TaskManager.Instance.Finish(rt, "done", "");
                        return res;
                    }
                    catch
                    {
                        foreach (var cf in names) { try { if (File.Exists(cf)) File.Delete(cf); } catch { } }
                        if (File.Exists(part)) { try { File.Delete(part); } catch { } }
                    }
                }
                // single-stream fallback
                var hr = HttpGetAsync(rt.Target, url, 60000, int.MaxValue, part, (cur, tot) => { rt.Record.Bytes = cur; rt.Record.TotalBytes = tot; }, rt.Cts.Token).GetAwaiter().GetResult();
                if (hr.Status >= 400) { res.Error = "HTTP " + hr.Status; TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(part, destPath);
                res.Task.Bytes = new FileInfo(destPath).Length;
                TaskManager.Instance.Finish(rt, "done", "");
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                TaskManager.Instance.Finish(rt, "failed", ex.Message);
                return res;
            }
        }

        // ---------------- git ----------------

        public static string ResolveGit()
        {
            var cfg = ConfigStore.Config.Settings;
            if (!string.IsNullOrEmpty(cfg.GitPath) && File.Exists(cfg.GitPath)) return cfg.GitPath;
            if (File.Exists(AppPaths.GitExe)) return AppPaths.GitExe;
            return "git";
        }

        public static GitResult Git(string clientId, string projectId, string[] args, string cwd, string urlForPolicy)
        {
            var res = new GitResult();
            string host = "github.com";
            if (!string.IsNullOrEmpty(urlForPolicy)) host = HostOf(urlForPolicy);
            RouteDecision d; string err;
            var rt = Begin("git", "git", clientId, projectId, "https://" + host + "/", out d, out err);
            if (rt == null) { res.Error = err; return res; }
            res.Task = rt.Record;
            rt.Record.State = "running"; rt.Record.StartedAt = Json.NowMs();
            try
            {
                int proxyPort = LocalGateway.Instance.HttpPort;
                if (proxyPort <= 0) { res.Error = "本地网关未启动"; TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                var proxyUrl = "http://" + rt.Record.Id + ":" + rt.Pass + "@127.0.0.1:" + proxyPort;
                var psi = new ProcessStartInfo
                {
                    FileName = ResolveGit(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = string.IsNullOrEmpty(cwd) ? Environment.CurrentDirectory : cwd
                };
                var quoted = new List<string>();
                foreach (var a in args ?? new string[0]) quoted.Add(QuoteArg(a));
                psi.Arguments = string.Join(" ", quoted.ToArray());
                psi.EnvironmentVariables["HTTP_PROXY"] = proxyUrl;
                psi.EnvironmentVariables["HTTPS_PROXY"] = proxyUrl;
                psi.EnvironmentVariables["ALL_PROXY"] = proxyUrl;
                psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
                using (var p = Process.Start(psi))
                {
                    var so = p.StandardOutput.ReadToEndAsync();
                    var se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(600000)) { try { p.Kill(); } catch { } res.Error = "git 超时"; }
                    res.StdOut = so.GetAwaiter().GetResult();
                    res.StdErr = se.GetAwaiter().GetResult();
                    res.ExitCode = p.ExitCode;
                }
                if (res.Error.Length == 0 && res.ExitCode != 0) res.Error = "git 退出码 " + res.ExitCode + ": " + Trim(res.StdErr, 400);
                TaskManager.Instance.Finish(rt, res.Error.Length == 0 ? "done" : "failed", res.Error);
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                TaskManager.Instance.Finish(rt, "failed", ex.Message);
                return res;
            }
        }

        private static string QuoteArg(string a)
        {
            if (a == null) return "\"\"";
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            return "\"" + a.Replace("\"", "\\\"") + "\"";
        }

        private static string Trim(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }

        // ---------------- browser ----------------

        public static string DefaultBrowser()
        {
            var cfg = ConfigStore.Config.Settings;
            if (!string.IsNullOrEmpty(cfg.BrowserPath) && File.Exists(cfg.BrowserPath)) return cfg.BrowserPath;
            var edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
            if (File.Exists(edge)) return edge;
            var edge2 = @"C:\Program Files\Microsoft\Edge\Application\msedge.exe";
            if (File.Exists(edge2)) return edge2;
            var chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            if (File.Exists(chrome)) return chrome;
            return "";
        }

        public static bool CloseBrowser(string taskId)
        {
            Process p;
            if (!string.IsNullOrEmpty(taskId) && _browserProcs.TryRemove(taskId, out p))
            {
                try { if (!p.HasExited) p.Kill(); return true; } catch { }
            }
            return false;
        }

        private static int PickFreePort(int start)
        {
            if (start <= 0) start = 9222;
            for (int p = start; p < start + 60; p++)
            {
                try { var l = new TcpListener(IPAddress.Loopback, p); l.Start(); l.Stop(); return p; }
                catch { }
            }
            return start;
        }

        public static BrowserResult Browser(string clientId, string projectId, string url, string profileName = null, bool headless = false, string userDataDir = null)
        {
            var res = new BrowserResult();
            RouteDecision d; string err;
            var rt = Begin("browser", "browser", clientId, projectId, url, out d, out err);
            if (rt == null) { res.Error = err; return res; }
            res.Task = rt.Record;
            rt.Record.State = "running"; rt.Record.StartedAt = Json.NowMs();
            try
            {
                string exe;
                string bundledChrome = Path.Combine(AppPaths.ExeDir, "browser", "chrome-win64", "chrome.exe");
                if (d.Protected)
                {
                    exe = ConfigStore.Config.Settings.ProtectedBrowserPath;
                    if ((string.IsNullOrEmpty(exe) || !File.Exists(exe)) && File.Exists(bundledChrome)) exe = bundledChrome;
                    if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                    {
                        res.Error = "BROWSER_NOT_ISOLATABLE: 安全模式下浏览器需使用独立程序路径（设置 → 受保护浏览器路径），当前已拒绝启动";
                        TaskManager.Instance.Finish(rt, "failed", res.Error);
                        return res;
                    }
                }
                else
                {
                    exe = DefaultBrowser();
                    if ((string.IsNullOrEmpty(exe) || !File.Exists(exe)) && File.Exists(bundledChrome)) exe = bundledChrome;
                }
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) { res.Error = "未找到浏览器可执行文件"; TaskManager.Instance.Finish(rt, "failed", res.Error); return res; }
                int port = LocalGateway.Instance.OpenEphemeral(rt.Record.Id);
                rt.EphemeralPort = port;
                int debugPort = PickFreePort(ConfigStore.Config.Settings.BrowserDebugPort);
                res.DebugPort = debugPort;
                string pn; string profile;
                if (!string.IsNullOrEmpty(userDataDir))
                {
                    profile = Path.GetFullPath(userDataDir.Trim());
                    pn = Path.GetFileName(profile.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(pn)) pn = "custom";
                    try { Directory.CreateDirectory(profile); } catch { }
                }
                else
                {
                    pn = string.IsNullOrEmpty(profileName) ? rt.Record.Id : "p_" + Regex.Replace(profileName, "[^A-Za-z0-9_.-]", "_");
                    profile = Path.Combine(AppPaths.BrowserDir, pn);
                }
                res.ProfileDir = profile;
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--user-data-dir=\"" + profile + "\" --proxy-server=\"http://127.0.0.1:" + port + "\" --remote-debugging-port=" + debugPort + (headless ? " --headless=new --disable-gpu" : "") + " --no-first-run --no-default-browser-check " + (string.IsNullOrEmpty(url) ? "" : "\"" + url + "\""),
                    UseShellExecute = false
                };
                var p = Process.Start(psi);
                rt.Record.Meta = "debug=" + debugPort + " proxy=127.0.0.1:" + port + " profile=" + pn + " headless=" + (headless ? "1" : "0");
                // V13: 浏览器任务保持活动直到浏览器进程退出；Finish 会关闭该任务专属的临时代理端口。
                // 之前在这里立刻 Finish，导致浏览器一启动代理端口就被关闭，页面全部连接失败。
                if (p != null)
                {
                    _browserProcs[rt.Record.Id] = p;
                    try
                    {
                        p.EnableRaisingEvents = true;
                        if (p.HasExited) TaskManager.Instance.Finish(rt, "done", "");
                        else p.Exited += (s, e) => { try { Process _pp; _browserProcs.TryRemove(rt.Record.Id, out _pp); } catch { } try { TaskManager.Instance.Finish(rt, "done", ""); } catch { } };
                    }
                    catch { }
                }
                res.Task = rt.Record;
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                TaskManager.Instance.Finish(rt, "failed", ex.Message);
                return res;
            }
        }

        // ---------------- latency ----------------

        public static Dictionary<string, int> TestLatency(List<string> nodeIds, Action<int, int> progress = null)
        {
            var result = new Dictionary<string, int>();
            if (SafeMode.IsGloballyBlocked) return result;
            var cfg = ConfigStore.Config.Settings;
            var ids = (nodeIds ?? new List<string>()).Where(id => ConfigStore.FindNode(id) != null).Distinct().ToList();
            var outcomes = new System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<int, string>>();
            int done = 0;
            long logStart = CoreManager.CoreLogLength();
            Parallel.ForEach(ids, new ParallelOptions { MaxDegreeOfParallelism = 12 }, id =>
            {
                string err;
                int ms = CoreManager.Instance.TestDelay(id, cfg.LatencyTestUrl, cfg.LatencyTimeoutMs, out err);
                outcomes[id] = Tuple.Create(ms, err ?? "");
                int d = System.Threading.Interlocked.Increment(ref done);
                if (progress != null) { try { progress(d, ids.Count); } catch { } }
            });
            string logTail = CoreManager.ReadCoreLogSince(logStart);
            int failed = 0;
            string firstError = "";
            foreach (var id in ids)
            {
                var n = ConfigStore.FindNode(id);
                if (n == null) continue;
                Tuple<int, string> o;
                if (!outcomes.TryGetValue(id, out o)) continue;
                int ms = o.Item1;
                n.LatencyMs = ms;
                n.LastCheckedAt = Json.NowMs();
                n.Available = ms >= 0;
                n.LastError = ms >= 0 ? "" : o.Item2;
                if (ms < 0)
                {
                    var detail = ExtractLogDetail(logTail, id);
                    if (!string.IsNullOrEmpty(detail)) n.LastError = n.LastError + " | " + detail;
                }
                if (ms < 0) { failed++; if (firstError.Length == 0) firstError = n.DisplayName + ": " + n.LastError; }
                result[id] = ms;
            }
            ConfigStore.Log("latency", "测速完成：共 " + ids.Count + " 个，成功 " + (ids.Count - failed) + "，失败 " + failed + (failed > 0 ? "（示例 " + firstError + "）" : ""), failed > 0 ? "warn" : "info");
            ConfigStore.Save();
            return result;
        }

        private static string ExtractLogDetail(string logTail, string nodeId)
        {
            if (string.IsNullOrEmpty(logTail)) return "";
            var key = "n_" + nodeId;
            string best = "";
            foreach (var raw in logTail.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.IndexOf(key, StringComparison.Ordinal) < 0) continue;
                bool interesting = line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("dial", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!interesting) continue;
                int m = line.IndexOf("msg=\"", StringComparison.Ordinal);
                if (m >= 0)
                {
                    var s = line.Substring(m + 5);
                    int e = s.LastIndexOf('"');
                    if (e > 0) s = s.Substring(0, e);
                    best = s;
                }
                else best = line;
                if (best.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 || best.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 || best.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0) break;
            }
            if (best.Length > 160) best = best.Substring(0, 160) + "...";
            return best;
        }
    }

    /// <summary>Buffered stream reader used by the raw HTTP client.</summary>
    public class StreamReaderEx
    {
        private readonly Stream _s;
        private readonly byte[] _buf = new byte[8192];
        private int _pos, _len;

        public StreamReaderEx(Stream s) { _s = s; }

        private async Task<bool> Fill(int timeoutMs)
        {
            _pos = 0;
            var t = _s.ReadAsync(_buf, 0, _buf.Length);
            if (await Task.WhenAny(t, Task.Delay(timeoutMs)) != t) throw new TimeoutException("读取超时");
            _len = await t;
            return _len > 0;
        }

        public async Task<int> ReadByte(int timeoutMs)
        {
            if (_pos >= _len) { if (!await Fill(timeoutMs)) return -1; }
            return _buf[_pos++];
        }

        public async Task<string> ReadLineAsync(int timeoutMs)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = await ReadByte(timeoutMs);
                if (b < 0) return sb.Length > 0 ? sb.ToString() : null;
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
                if (sb.Length > 65536) break;
            }
            return sb.ToString();
        }

        public async Task<int> ReadAsync(byte[] dst, int off, int count, int timeoutMs)
        {
            if (_pos >= _len) { if (!await Fill(timeoutMs)) return 0; }
            int n = Math.Min(count, _len - _pos);
            Buffer.BlockCopy(_buf, _pos, dst, off, n);
            _pos += n;
            return n;
        }
    }
}
