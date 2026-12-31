using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace AILink
{
    public static class ControlClient
    {
        public static Dictionary<string, object> Post(string path, Dictionary<string, object> body, string token)
        {
            var port = ConfigStore.Config.Settings.ControlPort;
            var url = "http://127.0.0.1:" + port + path;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.Proxy = null;
            req.Timeout = 900000;
            req.ReadWriteTimeout = 900000;
            req.ContentType = "application/json";
            req.Headers["X-AILink-Token"] = token ?? "";
            var b = Encoding.UTF8.GetBytes(Json.To(body ?? new Dictionary<string, object>()));
            req.ContentLength = b.Length;
            using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                var txt = sr.ReadToEnd();
                return Json.Dict(txt);
            }
        }

        public static bool Ping()
        {
            try
            {
                var r = Post("/api/ping", new Dictionary<string, object>(), "");
                return r != null && Json.Bool(r, "ok");
            }
            catch { return false; }
        }

        public static bool EnsureRunning(out string error)
        {
            error = "";
            if (Ping()) return true;
            try
            {
                var exe = Process.GetCurrentProcess().MainModule.FileName;
                var psi = new ProcessStartInfo { FileName = exe, Arguments = "--minimized", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                Process.Start(psi);
            }
            catch (Exception ex) { error = "无法启动主程序: " + ex.Message; return false; }
            for (int i = 0; i < 60; i++)
            {
                Thread.Sleep(250);
                if (Ping()) return true;
            }
            error = "主程序未在 15 秒内就绪";
            return false;
        }
    }

    public static class Cli
    {
        public static string TokenFromEnv()
        {
            var t = Environment.GetEnvironmentVariable("AILINK_TOKEN");
            if (!string.IsNullOrEmpty(t)) return t;
            var c = Environment.GetEnvironmentVariable("AILINK_CLIENT");
            if (!string.IsNullOrEmpty(c))
            {
                foreach (var cp in ConfigStore.Config.Clients)
                    if (cp.Id == c || string.Equals(cp.Name, c, StringComparison.OrdinalIgnoreCase)) return Secret.Unprotect(cp.TokenEnc);
            }
            if (ConfigStore.Config.Clients.Count > 0) return Secret.Unprotect(ConfigStore.Config.Clients[0].TokenEnc);
            return ConfigStore.AdminToken;
        }

        public static int Run(string[] args)
        {
            try
            {
                ConfigStore.Load();
                string token = null;
                var pos = new List<string>();
                var opts = new Dictionary<string, string>();
                var headerArgs = new List<string>();
                for (int i = 0; i < args.Length; i++)
                {
                    var a = args[i];
                    if (a == "--token" && i + 1 < args.Length) { token = args[++i]; continue; }
                    if (a == "--client" && i + 1 < args.Length) { Environment.SetEnvironmentVariable("AILINK_CLIENT", args[++i]); continue; }
                    if (a == "--header" && i + 1 < args.Length) { headerArgs.Add(args[++i]); continue; }
                    if (a.StartsWith("--"))
                    {
                        var k = a.Substring(2);
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) opts[k] = args[++i];
                        else opts[k] = "1";
                        continue;
                    }
                    pos.Add(a);
                }
                if (token == null) token = TokenFromEnv();
                if (pos.Count == 0) { Console.WriteLine("用法: AILink.exe cli <status|nodes|latency|select|fetch|http|upload|download|git|browser|browser-close|gateway-lease|gateway-release|tasks|cancel|logs|route-info> ..."); return 2; }
                string cmd = pos[0];

                string err;
                if (!ControlClient.EnsureRunning(out err)) { Console.WriteLine(Json.To(new Dictionary<string, object> { { "ok", false }, { "code", "NOT_RUNNING" }, { "message", err } })); return 1; }

                var body = new Dictionary<string, object>();
                string path;
                switch (cmd)
                {
                    case "status": path = "/api/status"; break;
                    case "nodes": path = "/api/nodes/list"; break;
                    case "latency":
                        path = "/api/nodes/latency";
                        if (pos.Count > 1) { var ids = pos.GetRange(1, pos.Count - 1).ToArray(); body["nodeIds"] = ids; }
                        break;
                    case "select":
                        if (pos.Count < 3) { Console.WriteLine("用法: cli select <function> <nodeId>"); return 2; }
                        path = "/api/route/select"; body["function"] = pos[1]; body["nodeId"] = pos[2]; break;
                    case "fetch":
                        if (pos.Count < 2) { Console.WriteLine("用法: cli fetch <url> [--max-bytes N] [--project id] [--function fetch]"); return 2; }
                        path = "/api/task/fetch"; body["url"] = pos[1];
                        if (opts.ContainsKey("max-bytes")) { int mb; if (int.TryParse(opts["max-bytes"], out mb)) body["maxBytes"] = mb; }
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        if (opts.ContainsKey("function")) body["function"] = opts["function"];
                        break;
                    case "http":
                        if (pos.Count < 2) { Console.WriteLine("用法: cli http <url> [--method GET|POST|PUT|DELETE|HEAD] [--header \"K: V\"]... [--data text] [--data-file path] [--cookie-jar name] [--max-bytes N] [--timeout-ms N] [--function fetch] [--project id]"); return 2; }
                        path = "/api/task/http"; body["url"] = pos[1];
                        body["method"] = opts.ContainsKey("method") ? opts["method"] : "GET";
                        if (headerArgs.Count > 0) body["headers"] = headerArgs.ToArray();
                        if (opts.ContainsKey("data")) body["data"] = opts["data"];
                        if (opts.ContainsKey("data-file")) body["dataFile"] = Path.GetFullPath(opts["data-file"]);
                        if (opts.ContainsKey("cookie-jar")) body["cookieJar"] = opts["cookie-jar"];
                        if (opts.ContainsKey("max-bytes")) { int mb; if (int.TryParse(opts["max-bytes"], out mb)) body["maxBytes"] = mb; }
                        if (opts.ContainsKey("timeout-ms")) { int tm; if (int.TryParse(opts["timeout-ms"], out tm)) body["timeoutMs"] = tm; }
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        if (opts.ContainsKey("function")) body["function"] = opts["function"];
                        break;
                    case "upload":
                        if (pos.Count < 3) { Console.WriteLine("用法: cli upload <localFile> <url> [--method PUT|POST] [--header \"K: V\"]... [--cookie-jar name] [--function fetch]"); return 2; }
                        path = "/api/task/http"; body["url"] = pos[2];
                        body["method"] = opts.ContainsKey("method") ? opts["method"] : "PUT";
                        body["dataFile"] = Path.GetFullPath(pos[1]);
                        if (headerArgs.Count > 0) body["headers"] = headerArgs.ToArray();
                        if (opts.ContainsKey("cookie-jar")) body["cookieJar"] = opts["cookie-jar"];
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        if (opts.ContainsKey("function")) body["function"] = opts["function"];
                        break;
                    case "download":
                        if (pos.Count < 2) { Console.WriteLine("用法: cli download <url> [--dest path] [--connections N] [--resume] [--project id]"); return 2; }
                        path = "/api/task/download"; body["url"] = pos[1];
                        if (opts.ContainsKey("dest")) body["dest"] = opts["dest"];
                        if (opts.ContainsKey("connections")) { int cn; if (int.TryParse(opts["connections"], out cn)) body["connections"] = cn; }
                        if (opts.ContainsKey("resume")) body["resume"] = 1;
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        break;
                    case "git":
                        {
                            var gargs = new List<string>();
                            bool sep = false;
                            foreach (var a in args)
                            {
                                if (a == "--") { sep = true; continue; }
                                if (sep) gargs.Add(a);
                            }
                            path = "/api/task/git"; body["args"] = gargs.ToArray();
                            if (opts.ContainsKey("cwd")) body["cwd"] = opts["cwd"];
                            if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                            if (opts.ContainsKey("url")) body["url"] = opts["url"];
                            break;
                        }
                    case "browser":
                        if (pos.Count < 2) { Console.WriteLine("用法: cli browser <url> [--headless|--headed] [--profile name | --user-data-dir path] [--project id]"); return 2; }
                        path = "/api/task/browser"; body["url"] = pos[1];
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        if (opts.ContainsKey("profile")) body["profile"] = opts["profile"];
                        if (opts.ContainsKey("user-data-dir")) body["userDataDir"] = Path.GetFullPath(opts["user-data-dir"]);
                        if (opts.ContainsKey("headless")) body["headless"] = true;
                        if (opts.ContainsKey("headed")) body["headless"] = false;
                        break;
                    case "browser-close":
                        if (pos.Count < 2) { Console.WriteLine("用法: cli browser-close <taskId>"); return 2; }
                        path = "/api/task/browser/close"; body["taskId"] = pos[1];
                        break;
                    case "gateway-lease":
                        path = "/api/gateway/lease";
                        if (opts.ContainsKey("minutes")) { int mn; if (int.TryParse(opts["minutes"], out mn)) body["minutes"] = mn; }
                        if (opts.ContainsKey("node")) body["nodeId"] = opts["node"];
                        if (opts.ContainsKey("function")) body["function"] = opts["function"];
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        break;
                    case "gateway-release":
                        if (pos.Count < 2) { Console.WriteLine("用法: cli gateway-release <leaseId>"); return 2; }
                        path = "/api/gateway/release"; body["leaseId"] = pos[1];
                        break;
                    case "tasks": path = "/api/task/list"; if (opts.ContainsKey("limit")) { int l; if (int.TryParse(opts["limit"], out l)) body["limit"] = l; } break;
                    case "cancel": if (pos.Count < 2) { Console.WriteLine("用法: cli cancel <taskId>"); return 2; } path = "/api/task/cancel"; body["id"] = pos[1]; break;
                    case "logs": path = "/api/logs"; if (opts.ContainsKey("limit")) { int l; if (int.TryParse(opts["limit"], out l)) body["limit"] = l; } break;
                    case "route-info":
                        path = "/api/route/info"; body["function"] = opts.ContainsKey("function") ? opts["function"] : "fetch";
                        if (opts.ContainsKey("host")) body["host"] = opts["host"];
                        if (opts.ContainsKey("project")) body["projectId"] = opts["project"];
                        break;
                    default: Console.WriteLine("未知命令: " + cmd); return 2;
                }
                var resp = ControlClient.Post(path, body, token);
                Console.WriteLine(Json.To(resp));
                return Json.Bool(resp, "ok") ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine(Json.To(new Dictionary<string, object> { { "ok", false }, { "code", "CLI_ERROR" }, { "message", ex.Message } }));
                return 1;
            }
        }
    }
}
