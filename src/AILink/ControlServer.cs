using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AILink
{
    /// <summary>Loopback control API (plain HTTP over TCP) used by the CLI and MCP front-ends.</summary>
    public class ControlServer
    {
        public static ControlServer Instance { get; } = new ControlServer();
        private TcpListener _listener;
        private volatile bool _running;
        public int Port { get; private set; }

        public void Start()
        {
            Stop();
            Port = ConfigStore.Config.Settings.ControlPort;
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                _running = true;
                Task.Run(() => Loop());
                ConfigStore.Log("control", "控制 API 已启动 127.0.0.1:" + Port, "info");
            }
            catch (Exception ex) { ConfigStore.Log("control", "控制 API 启动失败: " + ex.Message, "error"); }
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
        }

        private async Task Loop()
        {
            while (_running)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch { break; }
                var _ = Task.Run(() => Handle(c));
            }
        }

        private async Task Handle(TcpClient cli)
        {
            try
            {
                cli.NoDelay = true;
                var s = cli.GetStream();
                var head = await ReadHead(s);
                if (head == null) return;
                var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                var first = lines[0].Split(' ');
                if (first.Length < 2) return;
                string method = first[0], path = first[1];
                int qm = path.IndexOf('?'); if (qm >= 0) path = path.Substring(0, qm);
                var headers = new Dictionary<string, string>();
                for (int i = 1; i < lines.Length; i++)
                {
                    int c = lines[i].IndexOf(':');
                    if (c > 0) headers[lines[i].Substring(0, c).Trim().ToLowerInvariant()] = lines[i].Substring(c + 1).Trim();
                }
                int len = 0;
                if (headers.ContainsKey("content-length")) int.TryParse(headers["content-length"], out len);
                var body = new byte[len];
                int off = 0;
                while (off < len)
                {
                    int n = await s.ReadAsync(body, off, len - off);
                    if (n <= 0) break;
                    off += n;
                }
                string token = headers.ContainsKey("x-ailink-token") ? headers["x-ailink-token"] : "";
                if (token.Length == 0 && headers.ContainsKey("authorization") && headers["authorization"].ToLowerInvariant().StartsWith("bearer "))
                    token = headers["authorization"].Substring(7).Trim();

                Dictionary<string, object> req = null;
                if (len > 0)
                {
                    try { req = Json.Dict(Encoding.UTF8.GetString(body, 0, off)); } catch { }
                }
                if (req == null) req = new Dictionary<string, object>();

                var resp = Dispatch(path, req, token);
                var json = Json.To(resp);
                var bytes = Encoding.UTF8.GetBytes(json);
                var hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n";
                var hb = Encoding.ASCII.GetBytes(hdr);
                await s.WriteAsync(hb, 0, hb.Length);
                await s.WriteAsync(bytes, 0, bytes.Length);
                await s.FlushAsync();
            }
            catch { }
            finally { try { cli.Close(); } catch { } }
        }

        private static async Task<string> ReadHead(NetworkStream s)
        {
            var sb = new StringBuilder();
            var b = new byte[1];
            while (sb.Length < 65536)
            {
                int n;
                try { n = await s.ReadAsync(b, 0, 1); } catch { return null; }
                if (n <= 0) return sb.Length > 0 ? sb.ToString() : null;
                sb.Append((char)b[0]);
                if (sb.Length >= 4 && sb[sb.Length - 4] == '\r' && sb[sb.Length - 3] == '\n' && sb[sb.Length - 2] == '\r' && sb[sb.Length - 1] == '\n') break;
            }
            return sb.ToString();
        }

        private static Dictionary<string, object> Err(string code, string msg)
        {
            return new Dictionary<string, object> { { "ok", false }, { "code", code }, { "message", msg } };
        }

        private static Dictionary<string, object> Ok()
        {
            return new Dictionary<string, object> { { "ok", true } };
        }

        private static string S(Dictionary<string, object> d, string k) { return Json.Str(d, k, ""); }

        private Dictionary<string, object> Dispatch(string path, Dictionary<string, object> req, string token)
        {
            var cfg = ConfigStore.Config;
            if (path == "/api/ping") return new Dictionary<string, object> { { "ok", true }, { "app", "AILink" }, { "version", "1.0" } };
            ClientProfile client = null;
            bool admin = false;
            if (token.Length > 0 && token == ConfigStore.AdminToken) admin = true;
            else client = ConfigStore.FindClientByToken(token);
            if (!admin && client == null) return Err("UNAUTHORIZED", "缺少或无效的 AI 客户端令牌（请求头 X-AILink-Token）");
            string clientId = admin ? "" : client.Id;

            try
            {
                switch (path)
                {
                    case "/api/ping":
                        return new Dictionary<string, object> { { "ok", true }, { "app", "AILink" }, { "version", "V14" } };
                    case "/api/status":
                        {
                            var r = Ok();
                            var s = cfg.Safe;
                            r["safe"] = new Dictionary<string, object> {
                                { "globalEnabled", s.GlobalEnabled }, { "locked", s.Locked }, { "blockAll", s.BlockAll },
                                { "emergencyBlocked", s.EmergencyBlocked }, { "blockScope", s.BlockScope }, { "reason", s.LockReason }, { "summary", SafeMode.Summary() } };
                            r["coreRunning"] = CoreManager.Instance.Running;
                            r["coreError"] = CoreManager.Instance.LastError;
                            r["httpPort"] = LocalGateway.Instance.HttpPort;
                            r["socksPort"] = LocalGateway.Instance.SocksPort;
                            r["activeTasks"] = TaskManager.Instance.Active().Count;
                            r["nodeCount"] = cfg.Nodes.Count;
                            return r;
                        }
                    case "/api/nodes/list":
                        {
                            var list = new List<object>();
                            foreach (var res in PolicyEngine.AllResources())
                            {
                                if (!PolicyEngine.ClientCanSee(client, res)) continue;
                                var n = ConfigStore.FindNode(res.Id);
                                list.Add(new Dictionary<string, object> {
                                    { "id", res.Id }, { "name", res.Name }, { "kind", res.Kind }, { "type", n != null ? n.Type : res.Kind },
                                    { "region", res.Region }, { "group", res.Group }, { "latencyMs", n != null ? n.LatencyMs : -1 },
                                    { "available", res.Available } });
                            }
                            var r = Ok();
                            r["nodes"] = list;
                            r["allowSelect"] = admin || (client != null && client.AllowSelect);
                            r["allowLatencyRefresh"] = admin || (client != null && client.AllowLatencyRefresh);
                            return r;
                        }
                    case "/api/nodes/latency":
                        {
                            if (!admin && !client.AllowLatencyRefresh) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权刷新延迟");
                            if (SafeMode.IsGloballyBlocked) return Err("SAFE_BLOCKED", "安全封锁期间暂停节点测速");
                            var ids = new List<string>();
                            object arr;
                            if (req.TryGetValue("nodeIds", out arr) && arr is object[])
                                foreach (var x in (object[])arr) ids.Add(Convert.ToString(x));
                            if (ids.Count == 0) ids = PolicyEngine.AllResources().Where(x => PolicyEngine.ClientCanSee(client, x) && x.Kind == "node").Select(x => x.Id).ToList();
                            foreach (var id in ids)
                            {
                                var res = PolicyEngine.FindResource(id);
                                if (res == null || !PolicyEngine.ClientCanSee(client, res)) return Err("NODE_NOT_ALLOWED", "节点不可见: " + id);
                            }
                            var results = TaskRunner.TestLatency(ids);
                            var r = Ok();
                            var rd = new Dictionary<string, object>();
                            foreach (var kv in results) rd[kv.Key] = kv.Value;
                            r["results"] = rd;
                            return r;
                        }
                    case "/api/route/select":
                        {
                            if (!admin && !client.AllowSelect) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权选择线路");
                            string function = S(req, "function"); if (function.Length == 0) function = "fetch";
                            string nodeId = S(req, "nodeId");
                            var d = PolicyEngine.Evaluate(function, "", clientId, "", null);
                            if (d.Locked) return Err("ROUTE_LOCKED", "该功能线路已锁定（安全模式或用户锁定），AI 无权更换");
                            if (!d.Candidates.Contains(nodeId)) return Err("NODE_NOT_ALLOWED", "节点不在该功能允许范围内: " + nodeId);
                            PolicyEngine.RecordChoice(function, nodeId, d.MemoryScope);
                            var r = Ok(); r["function"] = function; r["nodeId"] = nodeId; r["memoryScope"] = d.MemoryScope;
                            return r;
                        }
                    case "/api/task/fetch":
                        {
                            if (!admin && !client.AllowFetch) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权网页抓取");
                            var fr = TaskRunner.Fetch(clientId, S(req, "function").Length > 0 ? S(req, "function") : "fetch", S(req, "projectId"), S(req, "url"), Json.Int(req, "maxBytes", 200000));
                            if (!fr.Ok) { var e = Err(fr.Error.StartsWith("SAFE") ? "SAFE_BLOCKED" : "TASK_FAILED", fr.Error); if (fr.Task != null) e["task"] = fr.Task; return e; }
                            var r = Ok();
                            r["status"] = fr.Status; r["contentType"] = fr.ContentType; r["body"] = fr.Body; r["task"] = fr.Task;
                            return r;
                        }
                    case "/api/task/download":
                        {
                            if (!admin && !client.AllowDownload) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权文件下载");
                            var dr = TaskRunner.Download(clientId, S(req, "function").Length > 0 ? S(req, "function") : "download", S(req, "projectId"), S(req, "url"), S(req, "dest"), Json.Int(req, "resume", 0) != 0, Json.Int(req, "connections", 1));
                            if (!dr.Ok) { var e = Err(dr.Error.StartsWith("SAFE") ? "SAFE_BLOCKED" : "TASK_FAILED", dr.Error); if (dr.Task != null) e["task"] = dr.Task; return e; }
                            var r = Ok(); r["task"] = dr.Task; r["path"] = dr.Task.FilePath; r["bytes"] = dr.Task.Bytes;
                            return r;
                        }
                    case "/api/task/http":
                        {
                            if (!admin && !client.AllowFetch) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权 HTTP 请求");
                            var hs = new List<string>(); object harr;
                            if (req.TryGetValue("headers", out harr) && harr is object[])
                                foreach (var x in (object[])harr) hs.Add(Convert.ToString(x));
                            var fr = TaskRunner.HttpCall(clientId, S(req, "function").Length > 0 ? S(req, "function") : "fetch", S(req, "projectId"), S(req, "url"), S(req, "method"), hs.ToArray(), S(req, "data"), S(req, "dataFile"), S(req, "cookieJar"), Json.Int(req, "maxBytes", 200000), Json.Int(req, "timeoutMs", 30000));
                            if (!fr.Ok) { var e = Err(fr.Error.StartsWith("SAFE") ? "SAFE_BLOCKED" : "TASK_FAILED", fr.Error); if (fr.Task != null) e["task"] = fr.Task; return e; }
                            var r = Ok();
                            r["status"] = fr.Status; r["contentType"] = fr.ContentType; r["headers"] = fr.HeadersJson; r["body"] = fr.Body; r["task"] = fr.Task;
                            return r;
                        }
                    case "/api/task/git":
                        {
                            if (!admin && !client.AllowGit) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权 Git 操作");
                            var args = new List<string>();
                            object arr;
                            if (req.TryGetValue("args", out arr) && arr is object[])
                                foreach (var x in (object[])arr) args.Add(Convert.ToString(x));
                            if (args.Count == 0) return Err("BAD_REQUEST", "缺少 args");
                            var gr = TaskRunner.Git(clientId, S(req, "projectId"), args.ToArray(), S(req, "cwd"), S(req, "url"));
                            if (!gr.Ok) { var e = Err(gr.Error.StartsWith("SAFE") ? "SAFE_BLOCKED" : "TASK_FAILED", gr.Error); if (gr.Task != null) e["task"] = gr.Task; e["exitCode"] = gr.ExitCode; e["stderr"] = gr.StdErr; return e; }
                            var r = Ok(); r["task"] = gr.Task; r["exitCode"] = gr.ExitCode; r["stdout"] = gr.StdOut; r["stderr"] = gr.StdErr;
                            return r;
                        }
                    case "/api/task/browser":
                        {
                            if (!admin && !client.AllowBrowser) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权浏览器操作");
                            var br = TaskRunner.Browser(clientId, S(req, "projectId"), S(req, "url"), S(req, "profile"), Json.Bool(req, "headless", false), S(req, "userDataDir"));
                            if (!br.Ok) { var e = Err(br.Error.StartsWith("SAFE") ? "SAFE_BLOCKED" : "TASK_FAILED", br.Error); if (br.Task != null) e["task"] = br.Task; return e; }
                            var r = Ok(); r["task"] = br.Task; r["debugPort"] = br.DebugPort; r["profileDir"] = br.ProfileDir;
                            return r;
                        }
                    case "/api/task/browser/close":
                        {
                            string id = S(req, "taskId"); if (id.Length == 0) id = S(req, "id");
                            bool closed = TaskRunner.CloseBrowser(id);
                            var r = Ok(); r["taskId"] = id; r["closed"] = closed; return r;
                        }
                    case "/api/gateway/lease":
                        {
                            string function = S(req, "function"); if (function.Length == 0) function = "fetch";
                            int minutes = Json.Int(req, "minutes", 30); if (minutes < 1) minutes = 1; if (minutes > 180) minutes = 180;
                            if (!admin)
                            {
                                bool ok = function == "download" ? client.AllowDownload : function == "git" ? client.AllowGit : function == "browser" ? client.AllowBrowser : client.AllowFetch;
                                if (!ok) return Err("PERMISSION_DENIED", "该 AI 客户端未被授权该功能");
                            }
                            string preferred = S(req, "nodeId");
                            var d = PolicyEngine.Evaluate(function, "", clientId, S(req, "projectId"), preferred.Length > 0 ? preferred : null);
                            if (!d.Ok) return Err("ROUTE_FAILED", d.Error);
                            if (d.NeedsConfirm) return Err("NEEDS_CONFIRM", "该功能策略为每次询问，请在主窗口确认后再执行");
                            if (d.Protected && d.NodeId == "direct") return Err("SAFE_MODE_NO_DIRECT", "安全模式下禁止直连");
                            if (SafeMode.IsBlocked(null, d.NodeId)) return Err("SAFE_BLOCKED", "线路处于安全封锁状态，需在主窗口人工解锁");
                            var target = PolicyEngine.TargetFor(d.NodeId);
                            if (target == null) return Err("NO_ROUTE", "无法解析线路 " + d.NodeId);
                            var rec = new TaskRecord
                            {
                                Kind = "gateway", Function = function, ClientId = clientId, ProjectId = S(req, "projectId"),
                                Url = "gateway-lease", TargetHost = "", RouteMode = d.Mode,
                                Protected = false, FixedEgress = d.FixedEgress, ExpectedIp = d.ExpectedIp, Meta = d.RuleName
                            };
                            var rt = TaskManager.Instance.Create(rec, target);
                            rt.Record.State = "running"; rt.Record.StartedAt = Json.NowMs();
                            rt.ExpiresAt = Json.NowMs() + (long)minutes * 60000L;
                            int eph = LocalGateway.Instance.OpenEphemeral(rt.Record.Id);
                            rt.EphemeralPort = eph;
                            var r = Ok();
                            r["leaseId"] = rt.Record.Id;
                            r["httpProxy"] = "http://" + rt.Record.Id + ":" + rt.Pass + "@127.0.0.1:" + LocalGateway.Instance.HttpPort;
                            r["socks5Proxy"] = "socks5h://" + rt.Record.Id + ":" + rt.Pass + "@127.0.0.1:" + LocalGateway.Instance.SocksPort;
                            r["loopbackHttpProxy"] = "http://127.0.0.1:" + eph;
                            r["nodeId"] = rt.Record.NodeId; r["function"] = function; r["expiresAt"] = rt.ExpiresAt; r["minutes"] = minutes;
                            var _lease = rt; int _mins = minutes;
                            Task.Run(async () => { try { await Task.Delay(_mins * 60000 + 500); var cur = TaskManager.Instance.Find(_lease.Record.Id); if (cur != null) TaskManager.Instance.Finish(cur, "done", "lease expired"); } catch { } });
                            return r;
                        }
                    case "/api/gateway/release":
                        {
                            string id = S(req, "leaseId"); if (id.Length == 0) id = S(req, "id");
                            var rt = TaskManager.Instance.Find(id);
                            if (rt == null || rt.Record == null || rt.Record.Kind != "gateway") return Err("NOT_FOUND", "租约不存在或已过期");
                            TaskManager.Instance.Finish(rt, "done", "released");
                            var r = Ok(); r["leaseId"] = id; return r;
                        }
                    case "/api/task/list":
                        {
                            var list = cfg.Tasks.AsEnumerable().Reverse().Take(Json.Int(req, "limit", 50)).ToList();
                            var r = Ok(); r["tasks"] = list; return r;
                        }
                    case "/api/task/cancel":
                        {
                            string id = S(req, "id");
                            var rt = TaskManager.Instance.Find(id);
                            if (rt == null) return Err("NOT_FOUND", "任务不存在或已结束");
                            TaskManager.Instance.Cancel(id);
                            var r = Ok(); r["id"] = id; return r;
                        }
                    case "/api/logs":
                        {
                            var list = cfg.Logs.AsEnumerable().Reverse().Take(Json.Int(req, "limit", 100)).ToList();
                            var r = Ok(); r["logs"] = list; return r;
                        }
                    case "/api/route/info":
                        {
                            string function = S(req, "function"); if (function.Length == 0) function = "fetch";
                            var d = PolicyEngine.Evaluate(function, S(req, "host"), clientId, S(req, "projectId"), null);
                            var r = Ok();
                            r["mode"] = d.Mode; r["nodeId"] = d.NodeId; r["locked"] = d.Locked; r["protected"] = d.Protected;
                            r["rule"] = d.RuleName; r["candidates"] = d.Candidates; r["memoryScope"] = d.MemoryScope;
                            r["fixedEgress"] = d.FixedEgress; r["error"] = d.Error;
                            return r;
                        }
                    default:
                        return Err("NOT_FOUND", "未知接口: " + path);
                }
            }
            catch (Exception ex)
            {
                ConfigStore.Log("control", "接口异常 " + path + ": " + ex.Message, "error");
                return Err("INTERNAL_ERROR", ex.Message);
            }
        }
    }
}
