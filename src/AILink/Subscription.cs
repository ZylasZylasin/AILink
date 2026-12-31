using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AILink
{
    public class SubParseResult
    {
        public string Format = "";
        public List<Node> Nodes = new List<Node>();
        public string Error = "";
        public string DnsJson = "";
        public bool Ok { get { return string.IsNullOrEmpty(Error); } }
    }

    public static class SubscriptionParser
    {
        public static string FetchUrl(string url, int timeoutMs = 25000)
        {
            // TLS 1.2 显式启用：.NET Framework 在部分系统上默认协议不含 1.2，会产生「未能创建 SSL/TLS 安全通道」。
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            }
            catch { }
            var errors = new List<string>();
            // 依次尝试：系统默认代理 → 直连 → 已配置的 HTTP 代理 → Clash Verge 本机端口 7897（如正在监听）。
            var attempts = new List<KeyValuePair<string, IWebProxy>>();
            attempts.Add(new KeyValuePair<string, IWebProxy>("系统代理/默认", WebRequest.DefaultWebProxy));
            attempts.Add(new KeyValuePair<string, IWebProxy>("直连", null));
            foreach (var p in ConfigStore.Config.Proxies)
            {
                if (!string.Equals(p.Kind, "http", StringComparison.OrdinalIgnoreCase) && !string.Equals(p.Kind, "https", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(p.Host) || p.Port <= 0) continue;
                var wp = new WebProxy(p.Host, p.Port);
                if (!string.IsNullOrEmpty(p.Username)) wp.Credentials = new NetworkCredential(p.Username, Secret.Unprotect(p.PasswordEnc));
                attempts.Add(new KeyValuePair<string, IWebProxy>("已配置代理 " + p.Name, wp));
            }
            bool has7897 = false;
            foreach (var a in attempts) { try { var wp = a.Value as WebProxy; if (wp != null && wp.Address != null && wp.Address.Host == "127.0.0.1" && wp.Address.Port == 7897) has7897 = true; } catch { } }
            if (!has7897 && TcpPortOpen("127.0.0.1", 7897)) attempts.Add(new KeyValuePair<string, IWebProxy>("Clash 本机代理 127.0.0.1:7897", new WebProxy("http://127.0.0.1:7897")));

            foreach (var attempt in attempts)
            {
                try
                {
                    return FetchOnce(url, timeoutMs, attempt.Value);
                }
                catch (Exception ex)
                {
                    errors.Add(attempt.Key + ": " + RootMessage(ex));
                }
            }
            throw new Exception("订阅获取失败（已尝试 " + attempts.Count + " 种方式）: " + string.Join(" | ", errors.ToArray()));
        }

        private static string RootMessage(Exception ex)
        {
            var msg = ex.Message;
            var inner = ex.InnerException;
            while (inner != null) { if (!string.IsNullOrEmpty(inner.Message) && !msg.Contains(inner.Message)) msg += " → " + inner.Message; inner = inner.InnerException; }
            return msg;
        }

        private static bool TcpPortOpen(string host, int port)
        {
            try
            {
                using (var c = new System.Net.Sockets.TcpClient())
                {
                    var ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(250)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        private static string FetchOnce(string url, int timeoutMs, IWebProxy proxy)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "clash-verge/v2.0.0";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.Proxy = proxy;
            req.KeepAlive = false;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                string detail = we.Message;
                if (we.Response != null)
                {
                    try
                    {
                        using (var resp = (HttpWebResponse)we.Response) detail += " (HTTP " + (int)resp.StatusCode + ")";
                    }
                    catch { }
                }
                if (we.InnerException != null && !string.IsNullOrEmpty(we.InnerException.Message)) detail += " → " + we.InnerException.Message;
                throw new Exception(detail);
            }
        }

        public static SubParseResult Parse(string text)
        {
            var res = new SubParseResult();
            if (string.IsNullOrWhiteSpace(text)) { res.Error = "内容为空"; return res; }
            var trimmed = text.Trim();
            if (trimmed.Contains("proxies:") && (trimmed.Contains("\n") || trimmed.StartsWith("proxies:")))
            {
                res.Format = "clash";
                ParseClash(trimmed, res);
                return res;
            }
            if (trimmed.Contains("://"))
            {
                res.Format = "links";
                ParseLinks(trimmed, res);
                return res;
            }
            // maybe base64
            var decoded = TryBase64(trimmed);
            if (decoded != null && decoded.Contains("://"))
            {
                res.Format = "base64";
                ParseLinks(decoded, res);
                return res;
            }
            res.Error = "无法识别的订阅格式（不是 Clash YAML，也不是节点链接列表）";
            return res;
        }

        private static void ParseClash(string text, SubParseResult res)
        {
            try
            {
                var root = YamlLite.Parse(text) as Dictionary<string, object>;
                if (root == null) { res.Error = "YAML 根节点不是映射"; return; }
                object dnsObj;
                if (root.TryGetValue("dns", out dnsObj))
                {
                    var dnsDict = dnsObj as Dictionary<string, object>;
                    if (dnsDict != null) { try { res.DnsJson = Json.To(dnsDict); } catch { res.DnsJson = ""; } }
                }
                object proxiesObj;
                if (!root.TryGetValue("proxies", out proxiesObj)) { res.Error = "未找到 proxies 列表"; return; }
                var list = proxiesObj as List<object>;
                if (list == null) { res.Error = "proxies 不是列表"; return; }
                foreach (var item in list)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    var n = NodeFromDict(d, "subscription");
                    if (n != null) res.Nodes.Add(n);
                }
                if (res.Nodes.Count == 0) res.Error = "proxies 中没有可用节点";
            }
            catch (Exception ex) { res.Error = "Clash YAML 解析失败: " + ex.Message; }
        }

        private static void ParseLinks(string text, SubParseResult res)
        {
            foreach (var raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (!line.Contains("://")) continue;
                var d = ParseShareLink(line);
                if (d == null) continue;
                var n = NodeFromDict(d, "link");
                if (n != null) res.Nodes.Add(n);
            }
            if (res.Nodes.Count == 0) res.Error = "没有可解析的节点链接";
        }

        public static Node NodeFromDict(Dictionary<string, object> d, string source)
        {
            string name = Json.Str(d, "name", "");
            string type = Json.Str(d, "type", "");
            string server = Json.Str(d, "server", "");
            int port = Json.Int(d, "port", 0);
            if (name.Length == 0 || type.Length == 0 || server.Length == 0 || port <= 0) return null;
            return new Node
            {
                Id = "n_" + Json.RandomHex(5),
                Name = name,
                Type = type,
                Server = server,
                Port = port,
                RawJson = Json.To(d),
                Fingerprint = Fingerprint(d),
                Region = InferRegion(name),
                Source = source,
                AddedAt = Json.NowMs(),
                Available = true,
                Exposed = true,
                Status = "ok"
            };
        }

        public static string Fingerprint(Dictionary<string, object> d)
        {
            return Json.Sha1(Canonical(d));
        }

        private static string Canonical(object o)
        {
            if (o is Dictionary<string, object>)
            {
                var d = (Dictionary<string, object>)o;
                var sb = new StringBuilder("{");
                foreach (var k in d.Keys.OrderBy(x => x, StringComparer.Ordinal))
                    sb.Append(k).Append('=').Append(Canonical(d[k])).Append(';');
                return sb.Append('}').ToString();
            }
            if (o is List<object>)
            {
                var sb = new StringBuilder("[");
                foreach (var x in (List<object>)o) sb.Append(Canonical(x)).Append(',');
                return sb.Append(']').ToString();
            }
            return o == null ? "null" : o.ToString();
        }

        public static string TryBase64(string s)
        {
            try
            {
                var t = s.Replace("\r", "").Replace("\n", "").Replace(" ", "").Replace('-', '+').Replace('_', '/');
                switch (t.Length % 4) { case 2: t += "=="; break; case 3: t += "="; break; }
                var b = Convert.FromBase64String(t);
                return Encoding.UTF8.GetString(b);
            }
            catch { return null; }
        }

        public static string InferRegion(string name)
        {
            var s = (name ?? "").ToLowerInvariant();
            if (Regex.IsMatch(s, "香港|\\bhk\\b|hong ?kong|🇭🇰")) return "香港";
            if (Regex.IsMatch(s, "台湾|台灣|\\btw\\b|taiwan|🇹🇼")) return "台湾";
            if (Regex.IsMatch(s, "日本|\\bjp\\b|japan|tokyo|东京|東京|大阪|🇯🇵")) return "日本";
            if (Regex.IsMatch(s, "新加坡|狮城|\\bsg\\b|singapore|🇸🇬")) return "新加坡";
            if (Regex.IsMatch(s, "美国|美國|\\bus\\b|united ?states|los ?angeles|san ?jose|seattle|new ?york|洛杉矶|圣何塞|西雅图|纽约|🇺🇸")) return "美国";
            if (Regex.IsMatch(s, "韩国|韓國|\\bkr\\b|korea|首尔|🇰🇷")) return "韩国";
            if (Regex.IsMatch(s, "英国|英國|\\buk\\b|\\bgb\\b|london|伦敦|🇬🇧")) return "英国";
            if (Regex.IsMatch(s, "德国|德國|\\bde\\b|germany|法兰克福|🇩🇪")) return "德国";
            if (Regex.IsMatch(s, "法国|法國|\\bfr\\b|france|巴黎|🇫🇷")) return "法国";
            if (Regex.IsMatch(s, "荷兰|荷蘭|\\bnl\\b|netherlands|🇳🇱")) return "荷兰";
            if (Regex.IsMatch(s, "俄罗斯|俄羅斯|\\bru\\b|russia|🇷🇺")) return "俄罗斯";
            if (Regex.IsMatch(s, "加拿大|\\bca\\b|canada|🇨🇦")) return "加拿大";
            if (Regex.IsMatch(s, "澳大利亚|澳洲|\\bau\\b|australia|🇦🇺")) return "澳大利亚";
            if (Regex.IsMatch(s, "印度|\\bin\\b|india|🇮🇳")) return "印度";
            if (Regex.IsMatch(s, "土耳其|\\btr\\b|turkey|🇹🇷")) return "土耳其";
            if (Regex.IsMatch(s, "阿根廷|\\bar\\b|argentina|🇦🇷")) return "阿根廷";
            return "其他";
        }

        // ---------------- share links ----------------

        public static Dictionary<string, object> ParseShareLink(string link)
        {
            try
            {
                int idx = link.IndexOf("://", StringComparison.Ordinal);
                if (idx < 0) return null;
                string scheme = link.Substring(0, idx).ToLowerInvariant();
                string rest = link.Substring(idx + 3);
                string name = "";
                int hash = rest.IndexOf('#');
                if (hash >= 0)
                {
                    name = Uri.UnescapeDataString(rest.Substring(hash + 1));
                    rest = rest.Substring(0, hash);
                }
                switch (scheme)
                {
                    case "ss": return ParseSs(rest, name);
                    case "vmess": return ParseVmess(rest, name);
                    case "vless": return ParseVless(rest, name);
                    case "trojan": return ParseTrojan(rest, name);
                    case "hysteria2":
                    case "hy2": return ParseHysteria2(rest, name);
                    case "tuic": return ParseTuic(rest, name);
                    case "anytls": return ParseAnytls(rest, name);
                    default: return null;
                }
            }
            catch { return null; }
        }

        private static void SplitHostPort(string hostport, out string host, out int port)
        {
            host = hostport; port = 0;
            if (hostport.StartsWith("["))
            {
                int e = hostport.IndexOf(']');
                host = hostport.Substring(1, e - 1);
                var after = hostport.Substring(e + 1).TrimStart(':');
                int.TryParse(after, out port);
            }
            else
            {
                int c = hostport.LastIndexOf(':');
                if (c > 0) { host = hostport.Substring(0, c); int.TryParse(hostport.Substring(c + 1), out port); }
            }
        }

        private static Dictionary<string, string> ParseQuery(string q)
        {
            var d = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(q)) return d;
            foreach (var kv in q.Split('&'))
            {
                if (kv.Length == 0) continue;
                int e = kv.IndexOf('=');
                if (e < 0) d[Uri.UnescapeDataString(kv)] = "";
                else d[Uri.UnescapeDataString(kv.Substring(0, e))] = Uri.UnescapeDataString(kv.Substring(e + 1));
            }
            return d;
        }

        private static string Q(Dictionary<string, string> q, string k, string def = "")
        {
            string v; return q.TryGetValue(k, out v) ? v : def;
        }

        private static Dictionary<string, object> ParseSs(string rest, string name)
        {
            string query = "";
            int qm = rest.IndexOf('?');
            if (qm >= 0) { query = rest.Substring(qm + 1); rest = rest.Substring(0, qm); }
            int slash = rest.IndexOf('/');
            if (slash >= 0) rest = rest.Substring(0, slash);
            string method = "", password = "", host = ""; int port = 0;
            int at = rest.LastIndexOf('@');
            if (at >= 0)
            {
                var userinfo = rest.Substring(0, at);
                SplitHostPort(rest.Substring(at + 1), out host, out port);
                var dec = TryBase64(userinfo);
                if (dec != null && dec.Contains(":")) { var p = dec.Split(new[] { ':' }, 2); method = p[0]; password = p[1]; }
                else { int c = userinfo.IndexOf(':'); if (c > 0) { method = userinfo.Substring(0, c); password = Uri.UnescapeDataString(userinfo.Substring(c + 1)); } }
            }
            else
            {
                var dec = TryBase64(rest);
                if (dec == null) return null;
                int a = dec.LastIndexOf('@');
                if (a < 0) return null;
                var cred = dec.Substring(0, a); var hp = dec.Substring(a + 1);
                int c = cred.IndexOf(':'); if (c < 0) return null;
                method = cred.Substring(0, c); password = cred.Substring(c + 1);
                SplitHostPort(hp, out host, out port);
            }
            if (method.Length == 0 || host.Length == 0 || port <= 0) return null;
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? host + ":" + port : name },
                { "type", "ss" }, { "server", host }, { "port", (long)port },
                { "cipher", method }, { "password", password }, { "udp", true }
            };
            var q = ParseQuery(query);
            var plugin = Q(q, "plugin");
            if (plugin.Length > 0)
            {
                var parts = plugin.Split(';');
                d["plugin"] = parts[0];
                if (parts[0] == "obfs-local" || parts[0] == "simple-obfs")
                {
                    var opts = new Dictionary<string, object>();
                    foreach (var p in parts.Skip(1)) { int e = p.IndexOf('='); if (e > 0) opts[p.Substring(0, e)] = p.Substring(e + 1); }
                    var po = new Dictionary<string, object>();
                    if (opts.ContainsKey("obfs")) po["mode"] = opts["obfs"];
                    if (opts.ContainsKey("obfs-host")) po["host"] = opts["obfs-host"];
                    d["plugin-opts"] = po;
                }
            }
            return d;
        }

        private static Dictionary<string, object> ParseVmess(string rest, string name)
        {
            var dec = TryBase64(rest);
            if (dec == null) return null;
            var j = Json.Dict(dec);
            if (j == null) return null;
            string add = Json.Str(j, "add"), uuid = Json.Str(j, "id");
            int port = Json.Int(j, "port");
            if (add.Length == 0 || uuid.Length == 0 || port <= 0) return null;
            string ps = name.Length > 0 ? name : Json.Str(j, "ps", add);
            var d = new Dictionary<string, object>
            {
                { "name", ps }, { "type", "vmess" }, { "server", add }, { "port", (long)port },
                { "uuid", uuid }, { "alterId", (long)Json.Int(j, "aid") }, { "cipher", Json.Str(j, "scy", "auto") }, { "udp", true }
            };
            string tls = Json.Str(j, "tls");
            if (tls == "tls" || tls == "true") d["tls"] = true;
            string sni = Json.Str(j, "sni"); if (sni.Length > 0) d["servername"] = sni;
            string net = Json.Str(j, "net", "tcp");
            string path = Json.Str(j, "path"); string host = Json.Str(j, "host");
            if (net == "ws") { d["network"] = "ws"; var wo = new Dictionary<string, object>(); wo["path"] = path.Length > 0 ? path : "/"; if (host.Length > 0) { var h = new Dictionary<string, object>(); h["Host"] = host; wo["headers"] = h; } d["ws-opts"] = wo; }
            else if (net == "grpc") { d["network"] = "grpc"; var go = new Dictionary<string, object>(); go["grpc-service-name"] = path; d["grpc-opts"] = go; }
            else if (net == "h2") { d["network"] = "h2"; var ho = new Dictionary<string, object>(); ho["path"] = path.Length > 0 ? path : "/"; if (host.Length > 0) { var h = new Dictionary<string, object>(); h["Host"] = host; ho["host"] = new List<object> { host }; } d["h2-opts"] = ho; }
            else if (net == "tcp") { if (Json.Str(j, "type") == "http") { d["network"] = "http"; var h = new Dictionary<string, object>(); h["path"] = new List<object> { path.Length > 0 ? path : "/" }; d["http-opts"] = h; } }
            string fp = Json.Str(j, "fp"); if (fp.Length > 0) d["client-fingerprint"] = fp;
            return d;
        }

        private static Dictionary<string, object> ParseVless(string rest, string name)
        {
            string query = "";
            int qm = rest.IndexOf('?');
            if (qm >= 0) { query = rest.Substring(qm + 1); rest = rest.Substring(0, qm); }
            int at = rest.LastIndexOf('@');
            if (at < 0) return null;
            string uuid = Uri.UnescapeDataString(rest.Substring(0, at));
            string host; int port; SplitHostPort(rest.Substring(at + 1), out host, out port);
            if (host.Length == 0 || port <= 0) return null;
            var q = ParseQuery(query);
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? host + ":" + port : name }, { "type", "vless" },
                { "server", host }, { "port", (long)port }, { "uuid", uuid }, { "udp", true }
            };
            string security = Q(q, "security", "none");
            if (security == "tls" || security == "reality") d["tls"] = true;
            string sni = Q(q, "sni"); if (sni.Length > 0) d["servername"] = sni;
            string flow = Q(q, "flow"); if (flow.Length > 0) d["flow"] = flow;
            string fp = Q(q, "fp"); if (fp.Length > 0) d["client-fingerprint"] = fp;
            if (security == "reality")
            {
                var ro = new Dictionary<string, object>();
                ro["public-key"] = Q(q, "pbk"); ro["short-id"] = Q(q, "sid");
                d["reality-opts"] = ro;
            }
            string net = Q(q, "type", "tcp");
            if (net == "ws") { d["network"] = "ws"; var wo = new Dictionary<string, object>(); wo["path"] = Q(q, "path", "/"); var h = Q(q, "host"); if (h.Length > 0) { var hh = new Dictionary<string, object>(); hh["Host"] = h; wo["headers"] = hh; } d["ws-opts"] = wo; }
            else if (net == "grpc") { d["network"] = "grpc"; var go = new Dictionary<string, object>(); go["grpc-service-name"] = Q(q, "serviceName", Q(q, "path", "")); d["grpc-opts"] = go; }
            else if (net == "http" || net == "h2") { d["network"] = "h2"; var ho = new Dictionary<string, object>(); ho["path"] = Q(q, "path", "/"); d["h2-opts"] = ho; }
            return d;
        }

        private static Dictionary<string, object> ParseTrojan(string rest, string name)
        {
            string query = "";
            int qm = rest.IndexOf('?');
            if (qm >= 0) { query = rest.Substring(qm + 1); rest = rest.Substring(0, qm); }
            int at = rest.LastIndexOf('@');
            if (at < 0) return null;
            string password = Uri.UnescapeDataString(rest.Substring(0, at));
            string host; int port; SplitHostPort(rest.Substring(at + 1), out host, out port);
            if (host.Length == 0 || port <= 0) return null;
            var q = ParseQuery(query);
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? host + ":" + port : name }, { "type", "trojan" },
                { "server", host }, { "port", (long)port }, { "password", password }, { "udp", true }
            };
            string sni = Q(q, "sni"); if (sni.Length > 0) d["sni"] = sni;
            if (Q(q, "allowInsecure") == "1" || Q(q, "insecure") == "1") d["skip-cert-verify"] = true;
            string net = Q(q, "type", "tcp");
            if (net == "ws") { d["network"] = "ws"; var wo = new Dictionary<string, object>(); wo["path"] = Q(q, "path", "/"); var h = Q(q, "host"); if (h.Length > 0) { var hh = new Dictionary<string, object>(); hh["Host"] = h; wo["headers"] = hh; } d["ws-opts"] = wo; }
            else if (net == "grpc") { d["network"] = "grpc"; var go = new Dictionary<string, object>(); go["grpc-service-name"] = Q(q, "serviceName", ""); d["grpc-opts"] = go; }
            return d;
        }

        private static Dictionary<string, object> ParseAnytls(string rest, string name)
        {
            string query = "";
            int qm = rest.IndexOf('?');
            if (qm >= 0) { query = rest.Substring(qm + 1); rest = rest.Substring(0, qm); }
            int at = rest.LastIndexOf('@');
            if (at < 0) return null;
            string auth = Uri.UnescapeDataString(rest.Substring(0, at));
            string password = auth;
            int colon = auth.IndexOf(':');
            if (colon >= 0) password = auth.Substring(colon + 1);
            string host; int port; SplitHostPort(rest.Substring(at + 1), out host, out port);
            if (host.Length == 0 || port <= 0) return null;
            var q = ParseQuery(query);
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? host + ":" + port : name }, { "type", "anytls" },
                { "server", host }, { "port", (long)port }, { "password", password }, { "udp", true }
            };
            string sni = Q(q, "sni"); if (sni.Length > 0) d["sni"] = sni;
            string alpn = Q(q, "alpn");
            if (alpn.Length > 0)
            {
                var parts = new List<object>();
                foreach (var x in alpn.Split(',')) { var t = x.Trim(); if (t.Length > 0) parts.Add(t); }
                if (parts.Count > 0) d["alpn"] = parts;
            }
            string cf = Q(q, "client-fingerprint"); if (cf.Length == 0) cf = Q(q, "fp");
            if (cf.Length > 0) d["client-fingerprint"] = cf;
            string scv = Q(q, "skip-cert-verify"); if (scv.Length == 0) scv = Q(q, "insecure");
            if (scv == "1" || scv.ToLowerInvariant() == "true") d["skip-cert-verify"] = true;
            foreach (var k in new[] { "idle-session-check-interval", "idle-session-timeout", "min-idle-session" })
            {
                int iv; if (int.TryParse(Q(q, k), out iv)) d[k] = (long)iv;
            }
            return d;
        }

        private static Dictionary<string, object> ParseHysteria2(string rest, string name)
        {
            string query = "";
            int qm = rest.IndexOf('?');
            if (qm >= 0) { query = rest.Substring(qm + 1); rest = rest.Substring(0, qm); }
            int at = rest.LastIndexOf('@');
            if (at < 0) return null;
            string auth = Uri.UnescapeDataString(rest.Substring(0, at));
            string host; int port; SplitHostPort(rest.Substring(at + 1), out host, out port);
            if (host.Length == 0 || port <= 0) return null;
            var q = ParseQuery(query);
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? host + ":" + port : name }, { "type", "hysteria2" },
                { "server", host }, { "port", (long)port }, { "password", auth }
            };
            string sni = Q(q, "sni"); if (sni.Length > 0) d["sni"] = sni;
            if (Q(q, "insecure") == "1" || Q(q, "allowInsecure") == "1") d["skip-cert-verify"] = true;
            string obfs = Q(q, "obfs"); if (obfs.Length > 0 && obfs != "none") { d["obfs"] = obfs; var op = Q(q, "obfs-password"); if (op.Length > 0) d["obfs-password"] = op; }
            return d;
        }

        private static Dictionary<string, object> ParseTuic(string rest, string name)
        {
            string query = "";
            int qm = rest.IndexOf('?');
            if (qm >= 0) { query = rest.Substring(qm + 1); rest = rest.Substring(0, qm); }
            int at = rest.LastIndexOf('@');
            if (at < 0) return null;
            var userinfo = rest.Substring(0, at);
            int c = userinfo.IndexOf(':');
            if (c < 0) return null;
            string uuid = userinfo.Substring(0, c), password = Uri.UnescapeDataString(userinfo.Substring(c + 1));
            string host; int port; SplitHostPort(rest.Substring(at + 1), out host, out port);
            if (host.Length == 0 || port <= 0) return null;
            var q = ParseQuery(query);
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? host + ":" + port : name }, { "type", "tuic" },
                { "server", host }, { "port", (long)port }, { "uuid", uuid }, { "password", password }
            };
            string sni = Q(q, "sni"); if (sni.Length > 0) d["sni"] = sni;
            if (Q(q, "allow_insecure") == "1" || Q(q, "insecure") == "1") d["skip-cert-verify"] = true;
            string cc = Q(q, "congestion_control"); if (cc.Length > 0) d["congestion-controller"] = cc;
            string alpn = Q(q, "alpn"); if (alpn.Length > 0) d["alpn"] = alpn.Split(',').Select(x => (object)x).ToList();
            return d;
        }

        // ---------------- WireGuard conf ----------------

        public static Dictionary<string, object> ParseWireGuard(string conf, string name)
        {
            if (string.IsNullOrWhiteSpace(conf)) return null;
            string section = "";
            var iface = new Dictionary<string, string>();
            var peer = new Dictionary<string, string>();
            foreach (var raw in conf.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("[")) { section = line.ToLowerInvariant(); continue; }
                int e = line.IndexOf('=');
                if (e < 0) continue;
                string k = line.Substring(0, e).Trim().ToLowerInvariant();
                string v = line.Substring(e + 1).Trim();
                if (section == "[interface]") iface[k] = v;
                else if (section == "[peer]") peer[k] = v;
            }
            string priv = "", addr = "", pub = "", endpoint = "";
            iface.TryGetValue("privatekey", out priv);
            iface.TryGetValue("address", out addr);
            peer.TryGetValue("publickey", out pub);
            peer.TryGetValue("endpoint", out endpoint);
            if (priv.Length == 0 || pub.Length == 0 || endpoint.Length == 0) return null;
            string host; int port; SplitHostPort(endpoint, out host, out port);
            if (host.Length == 0 || port <= 0) return null;
            var d = new Dictionary<string, object>
            {
                { "name", string.IsNullOrEmpty(name) ? "WG " + host : name }, { "type", "wireguard" },
                { "server", host }, { "port", (long)port }, { "private-key", priv }, { "public-key", pub }, { "udp", true }
            };
            var ips = addr.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => x.Contains("/") ? x.Substring(0, x.IndexOf('/')) : x).ToList();
            if (ips.Count > 0) d["ip"] = ips[0];
            if (ips.Count > 1) d["ipv6"] = ips[1];
            string psk; if (peer.TryGetValue("presharedkey", out psk) && psk.Length > 0) d["pre-shared-key"] = psk;
            string mtu; if (iface.TryGetValue("mtu", out mtu)) { long m; if (long.TryParse(mtu, out m)) d["mtu"] = m; }
            string dns; if (iface.TryGetValue("dns", out dns)) d["dns"] = dns.Split(',').Select(x => (object)x.Trim()).ToList();
            d["remote-dns-resolve"] = true;
            return d;
        }
    }
}
