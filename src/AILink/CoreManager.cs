using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace AILink
{
    /// <summary>Manages the bundled mihomo (Clash Meta) core and its REST API.</summary>
    public class CoreManager
    {
        public static CoreManager Instance { get; } = new CoreManager();

        private Process _proc;
        private string _apiSecret = "";
        private readonly Dictionary<string, int> _nodePorts = new Dictionary<string, int>();
        private readonly object _gate = new object();
        private static readonly object _logGate = new object();
        public const int BaseNodePort = 18100;
        public bool Running { get { try { return _proc != null && !_proc.HasExited; } catch { return false; } } }
        public string LastError { get; private set; } = "";

        public int PortForNode(string nodeId)
        {
            lock (_gate) { int p; return _nodePorts.TryGetValue(nodeId ?? "", out p) ? p : 0; }
        }

        public string MihomoPath()
        {
            var exe = AppPaths.MihomoExe;
            if (File.Exists(exe)) return exe;
            var alt = Path.Combine(AppPaths.CoreDir, "mihomo-windows-amd64-compatible.exe");
            if (File.Exists(alt)) return alt;
            return exe;
        }

        public List<Dictionary<string, object>> BuildProxies(out List<string> nodeIds)
        {
            var proxies = new List<Dictionary<string, object>>();
            nodeIds = new List<string>();
            var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ss", "ssr", "vmess", "vless", "trojan", "snell", "http", "socks5",
                "hysteria", "hysteria2", "tuic", "wireguard", "ssh", "anytls"
            };
            foreach (var n in ConfigStore.Config.Nodes)
            {
                if (string.IsNullOrEmpty(n.RawJson)) continue;
                Dictionary<string, object> d;
                try { d = YamlLite.Normalize(Json.Dict(n.RawJson)) as Dictionary<string, object>; } catch { continue; }
                if (d == null) continue;
                var nodeType = Json.Str(d, "type", "").ToLowerInvariant();
                if (!supported.Contains(nodeType))
                {
                    ConfigStore.Log("core", "跳过不支持的节点类型: " + nodeType + " (" + n.Name + ")", "warn");
                    continue;
                }
                // AnyTLS / 部分 TLS 系协议的服务端会校验 ClientHello 指纹，缺少指纹时常见表现为 TLS 握手超时。
                if (nodeType == "anytls" && !d.ContainsKey("client-fingerprint")) d["client-fingerprint"] = "chrome";
                d["name"] = "n_" + n.Id;
                proxies.Add(d);
                nodeIds.Add(n.Id);
            }
            foreach (var v in ConfigStore.Config.VpnProfiles)
            {
                if (v.Kind != "wireguard") continue;
                Dictionary<string, object> d;
                try { d = YamlLite.Normalize(SubscriptionParser.ParseWireGuard(Secret.Unprotect(v.ConfigEnc), v.Name)) as Dictionary<string, object>; } catch { d = null; }
                if (d == null) continue;
                d["name"] = "n_" + v.Id;
                proxies.Add(d);
                nodeIds.Add(v.Id);
            }
            return proxies;
        }

        public string BuildConfigYaml(out Dictionary<string, int> ports)
        {
            ports = new Dictionary<string, int>();
            var nodeIds = new List<string>();
            var proxies = BuildProxies(out nodeIds);
            var cfg = ConfigStore.Config;
            var sb = new StringBuilder();
            sb.AppendLine("mixed-port: 0");
            sb.AppendLine("allow-lan: false");
            sb.AppendLine("bind-address: 127.0.0.1");
            sb.AppendLine("mode: rule");
            sb.AppendLine("log-level: info");
            sb.AppendLine("unified-delay: true");
            sb.AppendLine("ipv6: true");
            sb.AppendLine("find-process-mode: off");
            sb.AppendLine("geo-auto-update: false");
            sb.AppendLine("external-controller: 127.0.0.1:" + cfg.Settings.CoreApiPort);
            sb.AppendLine("secret: \"" + _apiSecret + "\"");
            sb.AppendLine("dns:");
            sb.AppendLine("  enable: true");
            sb.AppendLine("  listen: 127.0.0.1:0");
            sb.AppendLine("  ipv6: false");
            sb.AppendLine("  enhanced-mode: redir-host");
            sb.AppendLine("  default-nameserver:");
            sb.AppendLine("    - 223.5.5.5");
            sb.AppendLine("    - 119.29.29.29");
            sb.AppendLine("  nameserver:");
            sb.AppendLine("    - 223.5.5.5");
            sb.AppendLine("    - 119.29.29.29");
            sb.AppendLine("  proxy-server-nameserver:");
            var subProxyDns = SubscriptionProxyServerDns();
            if (subProxyDns.Count > 0)
            {
                // V12: 机场订阅常带自定义 DoH 解析节点域名；公共 DNS 可能给出失效 IP，导致 AnyTLS 会话超时。
                foreach (var u in subProxyDns) sb.AppendLine("    - " + YamlQuote(u));
            }
            else
            {
                sb.AppendLine("    - 223.5.5.5");
                sb.AppendLine("    - 119.29.29.29");
                sb.AppendLine("    - https://dns.alidns.com/dns-query");
                sb.AppendLine("    - https://doh.pub/dns-query");
            }
            sb.AppendLine("proxies:");
            if (proxies.Count == 0) sb.AppendLine("  []");
            else
            {
                foreach (var p in proxies)
                {
                    sb.Append("  " + YamlLite.EmitListItem(p).Replace("\r\n", "\n").Replace("\n", "\r\n  ").TrimEnd() + "\r\n");
                }
            }
            sb.AppendLine("rules:");
            sb.AppendLine("  - MATCH,REJECT");
            sb.AppendLine("listeners:");
            if (nodeIds.Count == 0) sb.AppendLine("  []");
            else
            {
                for (int i = 0; i < nodeIds.Count; i++)
                {
                    int port = BaseNodePort + i;
                    ports[nodeIds[i]] = port;
                    sb.AppendLine("  - name: in_" + i);
                    sb.AppendLine("    type: mixed");
                    sb.AppendLine("    port: " + port);
                    sb.AppendLine("    listen: 127.0.0.1");
                    sb.AppendLine("    proxy: n_" + nodeIds[i]);
                }
            }
            return sb.ToString();
        }

        private static string YamlQuote(string v)
        {
            return "'" + (v ?? "").Replace("'", "''") + "'";
        }

        /// <summary>V12: 汇总订阅 dns.proxy-server-nameserver（去重，保持顺序）。</summary>
        private static List<string> SubscriptionProxyServerDns()
        {
            var result = new List<string>();
            try
            {
                foreach (var s in ConfigStore.Config.Subscriptions)
                {
                    if (string.IsNullOrEmpty(s.DnsJson)) continue;
                    Dictionary<string, object> dict;
                    try { dict = YamlLite.Normalize(Json.Dict(s.DnsJson)) as Dictionary<string, object>; }
                    catch { continue; }
                    if (dict == null) continue;
                    object v;
                    if (!dict.TryGetValue("proxy-server-nameserver", out v)) continue;
                    var list = v as List<object>;
                    if (list == null) continue;
                    foreach (var it in list)
                    {
                        var u = it as string;
                        if (!string.IsNullOrEmpty(u) && !result.Contains(u)) result.Add(u);
                    }
                }
            }
            catch { }
            return result;
        }

        public void Sync()
        {
            lock (_gate)
            {
                try
                {
                    var cfg = ConfigStore.Config;
                    if (!cfg.Settings.AutoStartCore)
                    {
                        StopLocked();
                        LastError = "";
                        return;
                    }
                    if (_apiSecret.Length == 0) _apiSecret = Json.RandomHex(16);
                    var exe = MihomoPath();
                    if (!File.Exists(exe)) { LastError = "未找到 mihomo 内核: " + exe; ConfigStore.Log("core", LastError, "error"); return; }
                    var ports = new Dictionary<string, int>();
                    var yaml = BuildConfigYaml(out ports);
                    Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.CoreConfigFile));
                    File.WriteAllText(AppPaths.CoreConfigFile, yaml, new UTF8Encoding(false));
                    _nodePorts.Clear();
                    foreach (var kv in ports) _nodePorts[kv.Key] = kv.Value;
                    if (Running)
                    {
                        try
                        {
                            // hot reload via API
                            var body = "{\"path\":" + Json.To(AppPaths.CoreConfigFile) + "}";
                            ApiRaw("PUT", "/configs?force=true", body);
                            LastError = "";
                            ConfigStore.Log("core", "内核配置已热重载（" + ports.Count + " 条线路）", "info");
                            return;
                        }
                        catch { StopLocked(); }
                    }
                    LastError = "";
                    try
                    {
                        var logDir = Path.Combine(AppPaths.DataDir, "logs");
                        Directory.CreateDirectory(logDir);
                        var logFile = Path.Combine(logDir, "mihomo.log");
                        if (File.Exists(logFile) && new FileInfo(logFile).Length > 2 * 1024 * 1024) File.WriteAllText(logFile, "");
                    }
                    catch { }
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = "-d \"" + Path.GetDirectoryName(AppPaths.CoreConfigFile) + "\" -f \"" + AppPaths.CoreConfigFile + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                        WorkingDirectory = Path.GetDirectoryName(AppPaths.CoreConfigFile)
                    };
                    _proc = Process.Start(psi);
                    _proc.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) { LastError = e.Data; AppendCoreLog(e.Data); } };
                    _proc.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendCoreLog(e.Data); };
                    _proc.BeginErrorReadLine();
                    _proc.BeginOutputReadLine();
                    // wait for API
                    bool ready = false;
                    for (int i = 0; i < 50; i++)
                    {
                        System.Threading.Thread.Sleep(150);
                        try { var v = ApiRaw("GET", "/version", null); if (!string.IsNullOrEmpty(v)) { ready = true; break; } } catch { }
                        try { if (_proc != null && _proc.HasExited) break; } catch { }
                    }
                    if (ready)
                    {
                        LastError = "";
                        ConfigStore.Log("core", "内核已启动（" + ports.Count + " 条线路）", "info");
                        ConfigStore.Save();
                    }
                    else
                    {
                        var err = string.IsNullOrEmpty(LastError) ? "内核启动超时或异常退出" : LastError;
                        LastError = err;
                        ConfigStore.Log("core", "内核启动失败: " + err, "error");
                        try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
                        _proc = null;
                        ConfigStore.Save();
                    }
                }
                catch (Exception ex) { LastError = ex.Message; try { ConfigStore.Log("core", "内核同步异常: " + ex.Message, "error"); } catch { } }
            }
        }

        public void Stop()
        {
            lock (_gate) { StopLocked(); }
        }

        private void StopLocked()
        {
            try { if (_proc != null && !_proc.HasExited) { _proc.Kill(); _proc.WaitForExit(3000); } } catch { }
            _proc = null;
        }

        private static void AppendCoreLog(string line)
        {
            try
            {
                var logDir = Path.Combine(AppPaths.DataDir, "logs");
                lock (_logGate)
                {
                    Directory.CreateDirectory(logDir);
                    File.AppendAllText(Path.Combine(logDir, "mihomo.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public static long CoreLogLength()
        {
            try
            {
                var f = Path.Combine(AppPaths.DataDir, "logs", "mihomo.log");
                return File.Exists(f) ? new FileInfo(f).Length : 0;
            }
            catch { return 0; }
        }

        public static string ReadCoreLogSince(long offset)
        {
            try
            {
                var f = Path.Combine(AppPaths.DataDir, "logs", "mihomo.log");
                if (!File.Exists(f)) return "";
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (offset > fs.Length) offset = 0;
                    fs.Seek(offset, SeekOrigin.Begin);
                    using (var sr = new StreamReader(fs, Encoding.UTF8)) return sr.ReadToEnd();
                }
            }
            catch { return ""; }
        }

        public string ApiRaw(string method, string path, string body)
        {
            var url = "http://127.0.0.1:" + ConfigStore.Config.Settings.CoreApiPort + path;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 15000;
            req.Proxy = null;
            req.Headers["Authorization"] = "Bearer " + _apiSecret;
            if (body != null)
            {
                req.ContentType = "application/json";
                var b = Encoding.UTF8.GetBytes(body);
                req.ContentLength = b.Length;
                using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                string msg = we.Message;
                try
                {
                    if (we.Response != null)
                        using (var sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8)) msg = sr.ReadToEnd();
                }
                catch { }
                throw new Exception(msg);
            }
        }

        /// <summary>Measure delay of a node via mihomo API. Returns ms or -1 on failure.</summary>
        public int TestDelay(string nodeId, string testUrl, int timeoutMs)
        {
            string error;
            return TestDelay(nodeId, testUrl, timeoutMs, out error);
        }

        public int TestDelay(string nodeId, string testUrl, int timeoutMs, out string error)
        {
            error = "";
            try
            {
                var name = Uri.EscapeDataString("n_" + nodeId);
                var u = Uri.EscapeDataString(testUrl);
                var raw = ApiRaw("GET", "/proxies/" + name + "/delay?timeout=" + timeoutMs + "&url=" + u, null);
                var d = Json.Dict(raw);
                int delay = Json.Int(d, "delay", -1);
                if (delay < 0) error = Json.Str(d, "message", raw);
                return delay;
            }
            catch (Exception ex)
            {
                var msg = ex.Message;
                try
                {
                    var d = Json.Dict(msg);
                    if (d != null && d.ContainsKey("message")) msg = Json.Str(d, "message", msg);
                }
                catch { }
                error = msg;
                return -1;
            }
        }
    }
}
