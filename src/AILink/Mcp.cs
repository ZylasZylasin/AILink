using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AILink
{
    /// <summary>MCP stdio server (JSON-RPC 2.0, newline-delimited).</summary>
    public static class Mcp
    {
        private static string _token;

        public static int Run()
        {
            try
            {
                ConfigStore.Load();
                _token = Cli.TokenFromEnv();
                string err;
                if (!ControlClient.EnsureRunning(out err))
                {
                    WriteRaw(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 0 }, { "error", new Dictionary<string, object> { { "code", -32000 }, { "message", err } } } });
                    return 1;
                }
                var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
                var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                stdout.AutoFlush = true;
                string line;
                while ((line = stdin.ReadLine()) != null)
                {
                    if (line.Trim().Length == 0) continue;
                    Dictionary<string, object> msg;
                    try { msg = Json.Dict(line); } catch { continue; }
                    var resp = Handle(msg);
                    if (resp != null) stdout.WriteLine(Json.To(resp));
                }
                return 0;
            }
            catch (Exception ex)
            {
                try { WriteRaw(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 0 }, { "error", new Dictionary<string, object> { { "code", -32603 }, { "message", ex.Message } } } }); } catch { }
                return 1;
            }
        }

        private static void WriteRaw(object o)
        {
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            stdout.AutoFlush = true;
            stdout.WriteLine(Json.To(o));
        }

        private static Dictionary<string, object> Handle(Dictionary<string, object> msg)
        {
            string method = Json.Str(msg, "method", "");
            object idObj;
            bool hasId = msg.TryGetValue("id", out idObj);
            Dictionary<string, object> resp = new Dictionary<string, object> { { "jsonrpc", "2.0" } };
            if (hasId) resp["id"] = idObj;

            try
            {
                switch (method)
                {
                    case "initialize":
                        resp["result"] = new Dictionary<string, object> {
                            { "protocolVersion", "2024-11-05" },
                            { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object>() } } },
                            { "serverInfo", new Dictionary<string, object> { { "name", "AILink" }, { "version", "1.0.0" } } }
                        };
                        return resp;
                    case "notifications/initialized":
                        return null;
                    case "ping":
                        resp["result"] = new Dictionary<string, object>();
                        return resp;
                    case "tools/list":
                        resp["result"] = new Dictionary<string, object> { { "tools", Tools() } };
                        return resp;
                    case "tools/call":
                        {
                            var p = msg.ContainsKey("params") ? msg["params"] as Dictionary<string, object> : null;
                            string name = p != null ? Json.Str(p, "name", "") : "";
                            var args = p != null && p.ContainsKey("arguments") ? p["arguments"] as Dictionary<string, object> : null;
                            if (args == null) args = new Dictionary<string, object>();
                            var result = CallTool(name, args);
                            bool isError = result.ContainsKey("ok") && !Json.Bool(result, "ok");
                            resp["result"] = new Dictionary<string, object> {
                                { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", Json.To(result) } } } },
                                { "isError", isError } };
                            return resp;
                        }
                    default:
                        resp["error"] = new Dictionary<string, object> { { "code", -32601 }, { "message", "Method not found: " + method } };
                        return resp;
                }
            }
            catch (Exception ex)
            {
                resp["error"] = new Dictionary<string, object> { { "code", -32603 }, { "message", ex.Message } };
                return resp;
            }
        }

        private static List<object> Tools()
        {
            var list = new List<object>();
            list.Add(Tool("ailink_status", "查看 AILink 专线状态（安全模式、内核、端口、活动任务）。", new Dictionary<string, object>()));
            list.Add(Tool("ailink_list_nodes", "列出你被授权可见的线路（节点/代理），包含延迟和可用状态。", new Dictionary<string, object>()));
            list.Add(Tool("ailink_refresh_latency", "刷新节点延迟（需要授权；安全封锁期间不可用）。", new Dictionary<string, object> {
                { "nodeIds", Prop("array", "可选，要测速的节点 id 列表；省略则测全部可见节点", "string") } }));
            list.Add(Tool("ailink_select_route", "在授权范围内为某个功能选择线路（受安全模式与锁定规则约束）。", new Dictionary<string, object> {
                { "function", Prop("string", "功能：fetch/download/git/browser/api", "string") },
                { "nodeId", Prop("string", "目标线路 id", "string") } }, new[] { "function", "nodeId" }));
            list.Add(Tool("ailink_route_info", "查看某功能/站点当前生效的线路策略与可用候选。", new Dictionary<string, object> {
                { "function", Prop("string", "功能", "string") },
                { "host", Prop("string", "可选，目标主机名", "string") },
                { "projectId", Prop("string", "可选，项目 id", "string") } }));
            list.Add(Tool("ailink_fetch_url", "通过专线读取网址内容（HTTP GET），返回状态码、类型与正文。", new Dictionary<string, object> {
                { "url", Prop("string", "完整网址", "string") },
                { "function", Prop("string", "可选，功能类型，默认 fetch", "string") },
                { "projectId", Prop("string", "可选，项目 id", "string") },
                { "maxBytes", Prop("integer", "可选，正文最大字节数", "integer") } }, new[] { "url" }));
            list.Add(Tool("ailink_download_file", "通过专线下载文件到本机。", new Dictionary<string, object> {
                { "url", Prop("string", "完整网址", "string") },
                { "dest", Prop("string", "可选，保存路径", "string") },
                { "projectId", Prop("string", "可选，项目 id", "string") } }, new[] { "url" }));
            list.Add(Tool("ailink_git", "通过专线执行 git 命令（克隆/拉取/推送等）。", new Dictionary<string, object> {
                { "args", Prop("array", "git 参数列表，如 [\"clone\",\"https://...\"]", "string") },
                { "cwd", Prop("string", "可选，工作目录", "string") },
                { "projectId", Prop("string", "可选，项目 id", "string") },
                { "url", Prop("string", "可选，用于策略匹配的仓库地址", "string") } }, new[] { "args" }));
            list.Add(Tool("ailink_browser_open", "启动走专线的独立浏览器会话并打开网址。", new Dictionary<string, object> {
                { "url", Prop("string", "要打开的网址", "string") },
                { "projectId", Prop("string", "可选，项目 id", "string") } }, new[] { "url" }));
            list.Add(Tool("ailink_task_list", "列出最近任务。", new Dictionary<string, object> {
                { "limit", Prop("integer", "可选，返回条数", "integer") } }));
            list.Add(Tool("ailink_task_cancel", "取消一个正在运行的任务。", new Dictionary<string, object> {
                { "id", Prop("string", "任务 id", "string") } }, new[] { "id" }));
            return list;
        }

        private static Dictionary<string, object> Prop(string type, string desc, string itemType = null)
        {
            var d = new Dictionary<string, object> { { "type", type }, { "description", desc } };
            if (type == "array" && itemType != null) d["items"] = new Dictionary<string, object> { { "type", itemType } };
            return d;
        }

        private static Dictionary<string, object> Tool(string name, string desc, Dictionary<string, object> props, string[] required = null)
        {
            var schema = new Dictionary<string, object> { { "type", "object" }, { "properties", props } };
            if (required != null) schema["required"] = required;
            return new Dictionary<string, object> { { "name", name }, { "description", desc }, { "inputSchema", schema } };
        }

        private static Dictionary<string, object> CallTool(string name, Dictionary<string, object> args)
        {
            switch (name)
            {
                case "ailink_status": return ControlClient.Post("/api/status", new Dictionary<string, object>(), _token);
                case "ailink_list_nodes": return ControlClient.Post("/api/nodes/list", new Dictionary<string, object>(), _token);
                case "ailink_refresh_latency": return ControlClient.Post("/api/nodes/latency", args, _token);
                case "ailink_select_route": return ControlClient.Post("/api/route/select", args, _token);
                case "ailink_route_info": return ControlClient.Post("/api/route/info", args, _token);
                case "ailink_fetch_url": return ControlClient.Post("/api/task/fetch", args, _token);
                case "ailink_download_file": return ControlClient.Post("/api/task/download", args, _token);
                case "ailink_git": return ControlClient.Post("/api/task/git", args, _token);
                case "ailink_browser_open": return ControlClient.Post("/api/task/browser", args, _token);
                case "ailink_task_list": return ControlClient.Post("/api/task/list", args, _token);
                case "ailink_task_cancel": return ControlClient.Post("/api/task/cancel", args, _token);
                default: return new Dictionary<string, object> { { "ok", false }, { "code", "UNKNOWN_TOOL" }, { "message", "未知工具: " + name } };
            }
        }
    }
}
