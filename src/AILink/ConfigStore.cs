using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AILink
{
    public static class Functions
    {
        public static readonly string[] All = new string[] { "fetch", "download", "git", "browser", "api" };
        public static string Label(string f)
        {
            switch (f)
            {
                case "fetch": return "网页抓取";
                case "download": return "文件下载";
                case "git": return "Git 操作";
                case "browser": return "浏览器操作";
                case "api": return "API 请求";
                default: return f;
            }
        }
    }

    public class ConfigStore
    {
        private static readonly object Gate = new object();
        public static AppConfig Config { get; private set; }
        public static event Action Changed;
        public static bool Loaded { get; private set; }

        public static void Load()
        {
            lock (Gate)
            {
                AppPaths.EnsureDataDir();
                bool existed = File.Exists(AppPaths.ConfigFile);
                if (existed)
                {
                    try
                    {
                        var text = File.ReadAllText(AppPaths.ConfigFile, Encoding.UTF8);
                        Config = Json.From<AppConfig>(text) ?? new AppConfig();
                    }
                    catch
                    {
                        var bak = AppPaths.ConfigFile + ".corrupt." + Json.NowMs();
                        try { File.Copy(AppPaths.ConfigFile, bak, true); } catch { }
                        Config = new AppConfig();
                    }
                }
                else Config = new AppConfig();
                EnsureDefaults();
                bool migrated = MigrateSettings();
                Loaded = true;
                if (!existed || migrated)
                {
                    try { File.WriteAllText(AppPaths.ConfigFile, Json.To(Config), new UTF8Encoding(false)); } catch { }
                }
            }
        }

        /// <summary>V8: align latency test defaults with Clash Verge (cp.cloudflare.com + 10s), migrating old defaults only.</summary>
        private static bool MigrateSettings()
        {
            if (Config.Version >= 2) return false;
            if (Config.Settings.LatencyTestUrl == "https://www.gstatic.com/generate_204")
            {
                Config.Settings.LatencyTestUrl = "http://cp.cloudflare.com/generate_204";
            }
            if (Config.Settings.LatencyTimeoutMs == 5000)
            {
                Config.Settings.LatencyTimeoutMs = 10000;
            }
            Config.Version = 2;
            return true;
        }

        public static void EnsureDefaults()
        {
            if (Config.Settings == null) Config.Settings = new Settings();
            if (Config.Safe == null) Config.Safe = new SafeConfig();
            if (Config.Clients == null) Config.Clients = new List<ClientProfile>();
            if (Config.Nodes == null) Config.Nodes = new List<Node>();
            if (Config.Rules == null) Config.Rules = new List<RouteRule>();
            if (Config.Sites == null) Config.Sites = new List<SiteRule>();
            if (Config.Projects == null) Config.Projects = new List<ProjectInfo>();
            if (Config.Functions == null) Config.Functions = new Dictionary<string, FunctionSetting>();
            if (Config.Tasks == null) Config.Tasks = new List<TaskRecord>();
            if (Config.Logs == null) Config.Logs = new List<LogEntry>();
            if (Config.Schemes == null) Config.Schemes = new List<Scheme>();
            if (Config.Subscriptions == null) Config.Subscriptions = new List<Subscription>();
            if (Config.Proxies == null) Config.Proxies = new List<ProxyProfile>();
            if (Config.VpnProfiles == null) Config.VpnProfiles = new List<VpnProfile>();
            if (Config.Safe.FunctionOverride == null) Config.Safe.FunctionOverride = new Dictionary<string, string>();
            if (Config.Safe.BlockedNodes == null) Config.Safe.BlockedNodes = new List<string>();
            if (Config.Safe.BlockedTasks == null) Config.Safe.BlockedTasks = new List<string>();
            if (Config.Safe.ExpectedExitIpByNode == null) Config.Safe.ExpectedExitIpByNode = new Dictionary<string, string>();
            foreach (var f in Functions.All) if (!Config.Functions.ContainsKey(f)) Config.Functions[f] = new FunctionSetting();
            if (string.IsNullOrEmpty(Config.Settings.AdminTokenEnc))
                Config.Settings.AdminTokenEnc = Secret.Protect(Json.RandomHex(24));
            if (Config.Clients.Count == 0)
            {
                Config.Clients.Add(new ClientProfile
                {
                    Id = "c_" + Json.RandomHex(4),
                    Name = "默认 AI 客户端",
                    TokenEnc = Secret.Protect(Json.RandomHex(24)),
                    CreatedAt = Json.NowMs()
                });
            }
        }

        public static string AdminToken { get { return Secret.Unprotect(Config.Settings.AdminTokenEnc); } }

        public static void Save()
        {
            lock (Gate)
            {
                AppPaths.EnsureDataDir();
                var tmp = AppPaths.ConfigFile + ".tmp";
                File.WriteAllText(tmp, Json.To(Config), new UTF8Encoding(false));
                if (File.Exists(AppPaths.ConfigFile)) File.Copy(AppPaths.ConfigFile, AppPaths.ConfigFile + ".bak", true);
                File.Copy(tmp, AppPaths.ConfigFile, true);
                File.Delete(tmp);
            }
            var h = Changed; if (h != null) h();
        }

        public static void Log(string category, string message, string level = "info")
        {
            try
            {
                Config.Logs.Add(new LogEntry { Time = Json.NowMs(), Level = level, Category = category, Message = message });
                if (Config.Logs.Count > 800) Config.Logs.RemoveRange(0, Config.Logs.Count - 800);
            }
            catch { }
        }

        public static Node FindNode(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return Config.Nodes.FirstOrDefault(n => n.Id == id);
        }

        public static ProxyProfile FindProxy(string id) { return Config.Proxies.FirstOrDefault(p => p.Id == id); }
        public static VpnProfile FindVpn(string id) { return Config.VpnProfiles.FirstOrDefault(p => p.Id == id); }
        public static ClientProfile FindClient(string id) { return Config.Clients.FirstOrDefault(c => c.Id == id); }

        public static ClientProfile FindClientByToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            foreach (var c in Config.Clients)
            {
                if (Secret.Unprotect(c.TokenEnc) == token) return c;
            }
            return null;
        }

        // ---- schemes ----
        public static SchemeData Snapshot()
        {
            return new SchemeData
            {
                Clients = Config.Clients,
                Rules = Config.Rules,
                Sites = Config.Sites,
                Safe = Config.Safe,
                Functions = Config.Functions,
                DefaultRouteMode = Config.DefaultRouteMode,
                DefaultRouteNodeId = Config.DefaultRouteNodeId,
                DefaultRouteMemory = Config.DefaultRouteMemory,
                Projects = Config.Projects
            };
        }

        public static void SaveScheme(string name)
        {
            var data = Snapshot();
            var json = Json.To(data);
            var existing = Config.Schemes.FirstOrDefault(s => s.Name == name);
            if (existing == null) Config.Schemes.Add(new Scheme { Name = name, CreatedAt = Json.NowMs(), DataJson = json });
            else { existing.DataJson = json; existing.CreatedAt = Json.NowMs(); }
            Config.ActiveScheme = name;
            Save();
        }

        public static bool ApplyScheme(string name)
        {
            var s = Config.Schemes.FirstOrDefault(x => x.Name == name);
            if (s == null) return false;
            SchemeData d;
            try { d = Json.From<SchemeData>(s.DataJson); } catch { return false; }
            if (d == null) return false;
            if (d.Clients != null) Config.Clients = d.Clients;
            if (d.Rules != null) Config.Rules = d.Rules;
            if (d.Sites != null) Config.Sites = d.Sites;
            if (d.Safe != null) Config.Safe = d.Safe;
            if (d.Functions != null) Config.Functions = d.Functions;
            if (d.Projects != null) Config.Projects = d.Projects;
            Config.DefaultRouteMode = d.DefaultRouteMode ?? Config.DefaultRouteMode;
            Config.DefaultRouteNodeId = d.DefaultRouteNodeId ?? "";
            Config.DefaultRouteMemory = d.DefaultRouteMemory ?? "task";
            Config.ActiveScheme = name;
            EnsureDefaults();
            Save();
            return true;
        }
    }
}
