using System;
using System.Collections.Generic;

namespace AILink
{
    public class AppConfig
    {
        public int Version { get; set; } = 2;
        public Settings Settings { get; set; } = new Settings();
        public List<Subscription> Subscriptions { get; set; } = new List<Subscription>();
        public List<Node> Nodes { get; set; } = new List<Node>();
        public List<ProxyProfile> Proxies { get; set; } = new List<ProxyProfile>();
        public List<VpnProfile> VpnProfiles { get; set; } = new List<VpnProfile>();
        public List<ClientProfile> Clients { get; set; } = new List<ClientProfile>();
        public List<RouteRule> Rules { get; set; } = new List<RouteRule>();
        public List<SiteRule> Sites { get; set; } = new List<SiteRule>();
        public List<ProjectInfo> Projects { get; set; } = new List<ProjectInfo>();
        public SafeConfig Safe { get; set; } = new SafeConfig();
        public List<Scheme> Schemes { get; set; } = new List<Scheme>();
        public List<TaskRecord> Tasks { get; set; } = new List<TaskRecord>();
        public List<LogEntry> Logs { get; set; } = new List<LogEntry>();
        public Dictionary<string, FunctionSetting> Functions { get; set; } = new Dictionary<string, FunctionSetting>();
        public string DefaultRouteMode { get; set; } = "ai-auto";
        public string DefaultRouteNodeId { get; set; } = "";
        public string DefaultRouteMemory { get; set; } = "task";
        public string ActiveScheme { get; set; } = "";
    }

    public class Settings
    {
        public int HttpPort { get; set; } = 17900;
        public int SocksPort { get; set; } = 17901;
        public int ControlPort { get; set; } = 17902;
        public int CoreApiPort { get; set; } = 17903;
        public string EgressCheckUrl { get; set; } = "https://api.ipify.org?format=json";
        public string LatencyTestUrl { get; set; } = "http://cp.cloudflare.com/generate_204";
        public int LatencyTimeoutMs { get; set; } = 10000;
        public string DownloadDir { get; set; } = "";
        public bool StartMinimized { get; set; } = false;
        public bool ExternalVpnMode { get; set; } = false;
        public string GitPath { get; set; } = "";
        public string BrowserPath { get; set; } = "";
        public string ProtectedBrowserPath { get; set; } = "";
        public int BrowserDebugPort { get; set; } = 9222;
        public string AdminTokenEnc { get; set; } = "";
        public bool ConfirmBeforeDisableSafe { get; set; } = true;
        public bool PauseBackgroundWhileLocked { get; set; } = true;
        public bool CloseToTray { get; set; } = true;
        public bool AutoStartCore { get; set; } = true;
    }

    public class Subscription
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string UrlEnc { get; set; } = "";
        public string Format { get; set; } = "";
        public long UpdatedAt { get; set; }
        public string LastError { get; set; } = "";
        public int NodeCount { get; set; }
        public int AutoUpdateMinutes { get; set; } = 0;
        // V12: 订阅 YAML 的 dns 段（含机场自定义 proxy-server-nameserver DoH），用于内核解析节点域名
        public string DnsJson { get; set; } = "";
    }

    public class Node
    {
        public string Id { get; set; } = "";
        public string SubscriptionId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Alias { get; set; } = "";
        public string Type { get; set; } = "";
        public string Server { get; set; } = "";
        public int Port { get; set; }
        public string Region { get; set; } = "";
        public string Group { get; set; } = "";
        public bool Exposed { get; set; } = true;
        public int LatencyMs { get; set; } = -1;
        public bool Available { get; set; } = true;
        public string LastError { get; set; } = "";
        public string Fingerprint { get; set; } = "";
        public string Status { get; set; } = "ok";
        public string RawJson { get; set; } = "";
        public string PendingRawJson { get; set; } = "";
        public string PendingFingerprint { get; set; } = "";
        public long AddedAt { get; set; }
        public long LastCheckedAt { get; set; }
        public string Source { get; set; } = "subscription";
        public string DisplayName { get { return string.IsNullOrEmpty(Alias) ? Name : Alias; } }
    }

    public class ProxyProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "http";
        public string Host { get; set; } = "";
        public int Port { get; set; }
        public string Username { get; set; } = "";
        public string PasswordEnc { get; set; } = "";
        public bool Exposed { get; set; } = true;
        public string Region { get; set; } = "";
        public string Group { get; set; } = "";
    }

    public class VpnProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "wireguard";
        public string ConfigEnc { get; set; } = "";
        public bool Exposed { get; set; } = true;
        public string Region { get; set; } = "";
        public string Group { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public class ClientProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string TokenEnc { get; set; } = "";
        public bool AllowSelect { get; set; } = true;
        public bool AllowLatencyRefresh { get; set; } = true;
        public bool SeeAllNodes { get; set; } = true;
        public List<string> VisibleNodeIds { get; set; } = new List<string>();
        public bool AllowFetch { get; set; } = true;
        public bool AllowDownload { get; set; } = true;
        public bool AllowGit { get; set; } = true;
        public bool AllowBrowser { get; set; } = true;
        public bool AllowChangeDefault { get; set; } = false;
        public long CreatedAt { get; set; }
    }

    public class RouteRule
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string MatchFunction { get; set; } = "";
        public string MatchSite { get; set; } = "";
        public string MatchClient { get; set; } = "";
        public string MatchProject { get; set; } = "";
        public string Mode { get; set; } = "inherit";
        public string TargetId { get; set; } = "";
        public List<string> FallbackIds { get; set; } = new List<string>();
        public string Region { get; set; } = "";
        public string Group { get; set; } = "";
        public string MemoryScope { get; set; } = "inherit";
        public int MemoryMinutes { get; set; } = 0;
        public long CreatedAt { get; set; }
    }

    public class SiteRule
    {
        public string Id { get; set; } = "";
        public string Domain { get; set; } = "";
        public bool MatchSubdomains { get; set; } = true;
        public bool Enabled { get; set; } = true;
        public string LockedNodeId { get; set; } = "";
        public bool RequireFixedEgress { get; set; } = false;
        public string Note { get; set; } = "";
    }

    public class ProjectInfo
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public string LockedNodeId { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public class SafeConfig
    {
        public bool GlobalEnabled { get; set; } = true;
        public Dictionary<string, string> FunctionOverride { get; set; } = new Dictionary<string, string>();
        public string BlockScope { get; set; } = "line";
        public bool Locked { get; set; } = false;
        public bool BlockAll { get; set; } = false;
        public List<string> BlockedNodes { get; set; } = new List<string>();
        public List<string> BlockedTasks { get; set; } = new List<string>();
        public string LockReason { get; set; } = "";
        public long LockedAt { get; set; }
        public bool EmergencyBlocked { get; set; } = false;
        public Dictionary<string, string> ExpectedExitIpByNode { get; set; } = new Dictionary<string, string>();
        public bool GuardEnabled { get; set; } = false;
        public bool GuardApplied { get; set; } = false;
        public string GuardMessage { get; set; } = "";
        public bool AllowDirectWhenSafeOff { get; set; } = true;
        public bool RememberSwitch { get; set; } = true;
        public bool FixedEgressRequired { get; set; } = false;
    }

    public class FunctionSetting
    {
        public string SafeMode { get; set; } = "inherit";
        public string MemoryScope { get; set; } = "task";
        public int MemoryMinutes { get; set; } = 0;
        public string LastNodeId { get; set; } = "";
        public long LastUpdatedAt { get; set; }
    }

    public class TaskRecord
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Function { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string ProjectId { get; set; } = "";
        public string Url { get; set; } = "";
        public string TargetHost { get; set; } = "";
        public string NodeId { get; set; } = "";
        public string RouteMode { get; set; } = "";
        public string State { get; set; } = "pending";
        public string Error { get; set; } = "";
        public long Bytes { get; set; }
        public long TotalBytes { get; set; }
        public string FilePath { get; set; } = "";
        public long CreatedAt { get; set; }
        public long StartedAt { get; set; }
        public long FinishedAt { get; set; }
        public bool Protected { get; set; }
        public bool FixedEgress { get; set; }
        public string ExpectedIp { get; set; } = "";
        public string ActualIp { get; set; } = "";
        public string Meta { get; set; } = "";
    }

    public class LogEntry
    {
        public long Time { get; set; }
        public string Level { get; set; } = "info";
        public string Category { get; set; } = "";
        public string Message { get; set; } = "";
    }

    public class Scheme
    {
        public string Name { get; set; } = "";
        public long CreatedAt { get; set; }
        public string DataJson { get; set; } = "";
    }

    public class SchemeData
    {
        public List<ClientProfile> Clients { get; set; }
        public List<RouteRule> Rules { get; set; }
        public List<SiteRule> Sites { get; set; }
        public SafeConfig Safe { get; set; }
        public Dictionary<string, FunctionSetting> Functions { get; set; }
        public string DefaultRouteMode { get; set; }
        public string DefaultRouteNodeId { get; set; }
        public string DefaultRouteMemory { get; set; }
        public List<ProjectInfo> Projects { get; set; }
    }
}
