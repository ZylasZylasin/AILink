using System;
using System.Collections.Generic;
using System.Linq;

namespace AILink
{
    public class ResourceInfo
    {
        public string Id = "";
        public string Name = "";
        public string Region = "";
        public string Group = "";
        public string Kind = ""; // node | proxy | vpn
        public bool Exposed;
        public bool Available = true;
    }

    public class RouteDecision
    {
        public string RuleId = "";
        public string RuleName = "全局默认";
        public string Source = "global"; // rule | site | global
        public string Mode = "ai-auto";
        public string NodeId = "";
        public List<string> Candidates = new List<string>();
        public bool Protected;
        public string MemoryScope = "task";
        public int MemoryMinutes;
        public bool FixedEgress;
        public string ExpectedIp = "";
        public bool NeedsConfirm;
        public string Error = "";
        public bool Ok { get { return string.IsNullOrEmpty(Error); } }
        public bool Locked { get { return Mode == "lock" || Protected; } }
    }

    public static class PolicyEngine
    {
        private static readonly Dictionary<string, string> SessionMemory = new Dictionary<string, string>();
        private static readonly object Gate = new object();

        public static List<ResourceInfo> AllResources()
        {
            var list = new List<ResourceInfo>();
            foreach (var n in ConfigStore.Config.Nodes)
                list.Add(new ResourceInfo { Id = n.Id, Name = n.DisplayName, Region = n.Region, Group = n.Group, Kind = "node", Exposed = n.Exposed, Available = n.Available && n.Status != "removed" });
            foreach (var p in ConfigStore.Config.Proxies)
                list.Add(new ResourceInfo { Id = p.Id, Name = p.Name, Region = p.Region, Group = p.Group, Kind = "proxy", Exposed = p.Exposed, Available = true });
            foreach (var v in ConfigStore.Config.VpnProfiles)
                list.Add(new ResourceInfo { Id = v.Id, Name = v.Name, Region = v.Region, Group = v.Group, Kind = "vpn", Exposed = v.Exposed, Available = v.Kind == "wireguard" });
            return list;
        }

        public static ResourceInfo FindResource(string id)
        {
            return AllResources().FirstOrDefault(r => r.Id == id);
        }

        public static bool ClientCanSee(ClientProfile c, ResourceInfo r)
        {
            if (!r.Exposed) return false;
            if (c == null) return true;
            if (c.SeeAllNodes) return true;
            return c.VisibleNodeIds != null && c.VisibleNodeIds.Contains(r.Id);
        }

        public static RouteTarget TargetFor(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (id == "direct") return new RouteTarget { Kind = "direct", Label = "直连" };
            var n = ConfigStore.FindNode(id);
            if (n != null) return new RouteTarget { Kind = "node", NodeId = id, Label = n.DisplayName };
            var p = ConfigStore.FindProxy(id);
            if (p != null) return new RouteTarget { Kind = "proxy", ProxyId = id, Label = p.Name };
            var v = ConfigStore.FindVpn(id);
            if (v != null) return new RouteTarget { Kind = "node", NodeId = id, Label = v.Name };
            return null;
        }

        public static bool DomainMatch(string host, string domain, bool subdomains)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(domain)) return false;
            host = host.ToLowerInvariant().TrimEnd('.'); domain = domain.ToLowerInvariant().Trim();
            if (host == domain) return true;
            if (subdomains) return host.EndsWith("." + domain);
            return false;
        }

        public static RouteDecision Evaluate(string function, string host, string clientId, string projectId, string preferredNodeId = null)
        {
            var cfg = ConfigStore.Config;
            var client = ConfigStore.FindClient(clientId);
            var all = AllResources();
            var visible = all.Where(r => ClientCanSee(client, r)).ToList();

            var d = new RouteDecision();
            d.Protected = SafeMode.IsProtected(function);
            var fs = cfg.Functions.ContainsKey(function ?? "") ? cfg.Functions[function ?? ""] : new FunctionSetting();
            d.MemoryScope = fs.MemoryScope ?? "task";
            d.MemoryMinutes = fs.MemoryMinutes;

            // 1) sensitive site lock / fixed egress
            SiteRule site = null;
            if (!string.IsNullOrEmpty(host))
            {
                site = cfg.Sites.FirstOrDefault(s => s.Enabled && DomainMatch(host, s.Domain, s.MatchSubdomains));
            }
            if (site != null)
            {
                if (site.RequireFixedEgress) d.FixedEgress = true;
                if (cfg.Safe.FixedEgressRequired) d.FixedEgress = true;
                if (!string.IsNullOrEmpty(site.LockedNodeId))
                {
                    d.Source = "site";
                    d.RuleName = "敏感网站锁定: " + site.Domain;
                    d.Mode = "lock";
                    d.NodeId = site.LockedNodeId;
                    d.Candidates = new List<string> { site.LockedNodeId };
                    d.Protected = true;
                    FinishDecision(d, visible, function, null, preferredNodeId);
                    return d;
                }
            }
            if (cfg.Safe.FixedEgressRequired) d.FixedEgress = true;

            // 2) rules: most specific match first, then higher priority, then older
            RouteRule matched = null;
            var rules = cfg.Rules.Where(r => r.Enabled).ToList();
            var ordered = rules
                .Select(r => new { r, spec = (string.IsNullOrEmpty(r.MatchFunction) ? 0 : 1) + (string.IsNullOrEmpty(r.MatchSite) ? 0 : 1) + (string.IsNullOrEmpty(r.MatchClient) ? 0 : 1) + (string.IsNullOrEmpty(r.MatchProject) ? 0 : 1) })
                .Where(x => MatchRule(x.r, function, host, clientId, projectId))
                .OrderByDescending(x => x.spec).ThenByDescending(x => x.r.Priority).ThenBy(x => x.r.CreatedAt)
                .Select(x => x.r).ToList();
            foreach (var r in ordered)
            {
                if (r.Mode == "inherit") continue;
                matched = r;
                break;
            }

            if (matched != null)
            {
                d.RuleId = matched.Id;
                d.RuleName = matched.Name;
                d.Source = "rule";
                d.Mode = matched.Mode;
                d.NodeId = matched.TargetId ?? "";
                if (!string.IsNullOrEmpty(matched.MemoryScope) && matched.MemoryScope != "inherit") d.MemoryScope = matched.MemoryScope;
                if (matched.MemoryMinutes > 0) d.MemoryMinutes = matched.MemoryMinutes;
            }
            else
            {
                d.Mode = cfg.DefaultRouteMode;
                d.NodeId = cfg.DefaultRouteNodeId ?? "";
                if (string.IsNullOrEmpty(d.MemoryScope) || d.MemoryScope == "inherit") d.MemoryScope = cfg.DefaultRouteMemory;
            }

            FinishDecision(d, visible, function, matched, preferredNodeId);
            return d;
        }

        private static bool MatchRule(RouteRule r, string function, string host, string clientId, string projectId)
        {
            if (!string.IsNullOrEmpty(r.MatchFunction) && r.MatchFunction != function) return false;
            if (!string.IsNullOrEmpty(r.MatchSite) && !DomainMatch(host, r.MatchSite, true)) return false;
            if (!string.IsNullOrEmpty(r.MatchClient) && r.MatchClient != clientId) return false;
            if (!string.IsNullOrEmpty(r.MatchProject) && r.MatchProject != projectId) return false;
            return true;
        }

        private static string ReadMemory(string function, string scope)
        {
            if (scope == "permanent" || scope == "timed")
            {
                var fs = ConfigStore.Config.Functions.ContainsKey(function ?? "") ? ConfigStore.Config.Functions[function ?? ""] : null;
                if (fs == null || string.IsNullOrEmpty(fs.LastNodeId)) return "";
                if (scope == "timed" && fs.MemoryMinutes > 0 && Json.NowMs() > fs.LastUpdatedAt + (long)fs.MemoryMinutes * 60000) return "";
                return fs.LastNodeId;
            }
            if (scope == "session" || scope == "run")
            {
                lock (Gate) { string v; return SessionMemory.TryGetValue(function ?? "", out v) ? v : ""; }
            }
            return "";
        }

        private static void FinishDecision(RouteDecision d, List<ResourceInfo> visible, string function, RouteRule rule = null, string preferredNodeId = null)
        {
            var cfg = ConfigStore.Config;
            var candidates = visible.Where(r => r.Available).ToList();
            if (rule != null)
            {
                if (d.Mode == "region" || !string.IsNullOrEmpty(rule.Region) && d.Mode == "region")
                    candidates = candidates.Where(r => string.Equals(r.Region, rule.Region, StringComparison.OrdinalIgnoreCase)).ToList();
                if (d.Mode == "group")
                    candidates = candidates.Where(r => string.Equals(r.Group, rule.Group, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            d.Candidates = candidates.Select(r => r.Id).ToList();

            // fixed egress expected IP
            if (d.FixedEgress && !string.IsNullOrEmpty(d.NodeId))
            {
                string ip; if (cfg.Safe.ExpectedExitIpByNode.TryGetValue(d.NodeId, out ip)) d.ExpectedIp = ip;
            }

            switch (d.Mode)
            {
                case "lock":
                    if (string.IsNullOrEmpty(d.NodeId)) { d.Error = "锁定规则未指定节点"; return; }
                    var res = visible.FirstOrDefault(r => r.Id == d.NodeId) ?? FindResource(d.NodeId);
                    if (res == null) { d.Error = "锁定的节点不存在"; return; }
                    if (!res.Available) { d.Error = "NODE_UNAVAILABLE: 锁定的节点当前不可用，安全策略禁止自动切换"; return; }
                    d.Candidates = new List<string> { d.NodeId };
                    return;
                case "failover":
                    var chain = new List<string>();
                    if (!string.IsNullOrEmpty(d.NodeId)) chain.Add(d.NodeId);
                    if (rule != null && rule.FallbackIds != null) chain.AddRange(rule.FallbackIds);
                    chain = chain.Where(id => candidates.Any(c => c.Id == id)).Distinct().ToList();
                    if (chain.Count == 0) { d.Error = "故障转移链没有可用节点"; return; }
                    d.NodeId = chain[0];
                    d.Candidates = chain;
                    if (d.Protected) { d.Error = "SAFE_MODE_NO_FAILOVER: 安全模式禁止故障转移，请关闭安全模式或改用固定节点"; return; }
                    return;
                case "ask":
                    d.NeedsConfirm = true;
                    break;
            }

            // preferred (task-level) then memory
            string pick = !string.IsNullOrEmpty(preferredNodeId) && d.Candidates.Contains(preferredNodeId) ? preferredNodeId : null;
            if (pick == null) { var m = ReadMemory(function, d.MemoryScope); if (!string.IsNullOrEmpty(m) && d.Candidates.Contains(m)) pick = m; }
            if (pick == null && !string.IsNullOrEmpty(d.NodeId) && d.Candidates.Contains(d.NodeId)) pick = d.NodeId;

            if (d.Mode == "auto-latency")
            {
                var best = candidates.Where(c => d.Candidates.Contains(c.Id)).OrderBy(c => { var n = ConfigStore.FindNode(c.Id); return n != null && n.LatencyMs >= 0 ? n.LatencyMs : int.MaxValue; }).FirstOrDefault();
                if (best != null) pick = best.Id;
            }
            if (pick == null && candidates.Count > 0) pick = candidates[0].Id;
            d.NodeId = pick ?? "";

            if (d.Mode == "pin" && !string.IsNullOrEmpty(rule != null ? rule.TargetId : null) && d.NodeId != rule.TargetId)
            {
                // target unavailable: normal mode may fall back within allowed nodes
                ConfigStore.Log("policy", "默认指定节点不可用，已按授权范围改选: " + rule.TargetId, "warn");
            }
            if (string.IsNullOrEmpty(d.NodeId)) d.Error = "NO_AVAILABLE_ROUTE: 没有可用线路（或 AI 未被授权查看任何节点）";
        }

        public static void RecordChoice(string function, string nodeId, string scope)
        {
            if (string.IsNullOrEmpty(function)) return;
            lock (Gate) { SessionMemory[function] = nodeId; }
            var cfg = ConfigStore.Config;
            if (!cfg.Functions.ContainsKey(function)) cfg.Functions[function] = new FunctionSetting();
            if (scope == "permanent" || scope == "timed")
            {
                cfg.Functions[function].LastNodeId = nodeId;
                cfg.Functions[function].LastUpdatedAt = Json.NowMs();
                ConfigStore.Save();
            }
        }

        public static void ClearMemory(string function)
        {
            lock (Gate) { SessionMemory.Remove(function ?? ""); }
            if (ConfigStore.Config.Functions.ContainsKey(function ?? ""))
            {
                ConfigStore.Config.Functions[function].LastNodeId = "";
                ConfigStore.Config.Functions[function].LastUpdatedAt = 0;
                ConfigStore.Save();
            }
        }
    }
}
