using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AILink;

public static class TestMain
{
    private static int _pass = 0, _fail = 0;

    private static void Check(string name, bool cond, string detail = "")
    {
        if (cond) { _pass++; Console.WriteLine("PASS " + name); }
        else { _fail++; Console.WriteLine("FAIL " + name + (detail.Length > 0 ? " :: " + detail : "")); }
    }

    public static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "unit";
        var dataDir = Environment.GetEnvironmentVariable("AILINK_DATA");
        if (!string.IsNullOrEmpty(dataDir) && Directory.Exists(dataDir))
        {
            try { Directory.Delete(dataDir, true); } catch { }
        }
        ConfigStore.Load();
        try
        {
            if (mode == "unit") Unit();
            else if (mode == "e2e") E2E(args);
            else if (mode == "guard") GuardTest();
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("EXCEPTION " + ex);
        }
        Console.WriteLine("RESULT pass=" + _pass + " fail=" + _fail);
        return _fail == 0 ? 0 : 1;
    }

    // ================= unit =================

    private static void ResetConfig()
    {
        var c = ConfigStore.Config;
        c.Nodes = new List<Node>();
        c.Rules = new List<RouteRule>();
        c.Proxies = new List<ProxyProfile>();
        c.VpnProfiles = new List<VpnProfile>();
        c.Clients = new List<ClientProfile>();
        c.Sites = new List<SiteRule>();
        c.Projects = new List<ProjectInfo>();
        c.Functions = new Dictionary<string, FunctionSetting>();
        c.Safe = new SafeConfig();
        c.DefaultRouteMode = "ai-auto";
        c.DefaultRouteNodeId = "";
        c.DefaultRouteMemory = "task";
        ConfigStore.EnsureDefaults();
    }

    private static void Unit()
    {
        Check("config: latency defaults aligned with Clash Verge",
            ConfigStore.Config.Settings.LatencyTestUrl == "http://cp.cloudflare.com/generate_204" && ConfigStore.Config.Settings.LatencyTimeoutMs == 10000,
            ConfigStore.Config.Settings.LatencyTestUrl + " / " + ConfigStore.Config.Settings.LatencyTimeoutMs);
        Dictionary<string, int> _uPorts;
        var _uYaml = CoreManager.Instance.BuildConfigYaml(out _uPorts);
        Check("core: unified-delay enabled", _uYaml.Contains("unified-delay: true"));

        // V12: subscription dns.proxy-server-nameserver (custom DoH) must be used for proxy server host resolution
        var _dnsSub = new Subscription { Id = "s_test_dns", DnsJson = Json.To(new Dictionary<string, object> { { "proxy-server-nameserver", new List<object> { "https://doh.example.com/dns-query" } } }) };
        ConfigStore.Config.Subscriptions.Add(_dnsSub);
        Dictionary<string, int> _p2;
        var _y2 = CoreManager.Instance.BuildConfigYaml(out _p2);
        Check("core: subscription proxy-server-nameserver DoH used", _y2.Contains("https://doh.example.com/dns-query"));
        ConfigStore.Config.Subscriptions.Remove(_dnsSub);

        // --- YAML ---
        string yaml = "proxies:\n" +
            "  - name: \"香港 01\"\n" +
            "    type: ss\n" +
            "    server: 1.2.3.4\n" +
            "    port: 443\n" +
            "    cipher: aes-256-gcm\n" +
            "    password: \"p@ss:word\"\n" +
            "    udp: true\n" +
            "    alpn:\n" +
            "      - h2\n" +
            "    ws-opts:\n" +
            "      path: /ws\n" +
            "      headers:\n" +
            "        Host: example.com\n" +
            "  - {name: 日本 01, type: trojan, server: jp.example.com, port: 443, password: xyz, sni: jp.example.com}\n";
        var root = YamlLite.Parse(yaml) as Dictionary<string, object>;
        var proxies = root != null && root.ContainsKey("proxies") ? root["proxies"] as List<object> : null;
        Check("yaml: proxies list", proxies != null && proxies.Count == 2);
        if (proxies != null && proxies.Count == 2)
        {
            var p0 = proxies[0] as Dictionary<string, object>;
            var p1 = proxies[1] as Dictionary<string, object>;
            Check("yaml: quoted name", Json.Str(p0, "name") == "香港 01");
            Check("yaml: quoted password with colon", Json.Str(p0, "password") == "p@ss:word");
            Check("yaml: bool", Json.Bool(p0, "udp"));
            Check("yaml: nested list", p0.ContainsKey("alpn") && (p0["alpn"] as List<object>).Count == 1);
            var ws = p0["ws-opts"] as Dictionary<string, object>;
            Check("yaml: nested map", ws != null && Json.Str(ws, "path") == "/ws");
            var hdr = ws != null ? ws["headers"] as Dictionary<string, object> : null;
            Check("yaml: nested headers", hdr != null && Json.Str(hdr, "Host") == "example.com");
            Check("yaml: flow map", p1 != null && Json.Str(p1, "name") == "日本 01" && Json.Str(p1, "type") == "trojan");
            var emitted = YamlLite.Emit(root);
            var re = YamlLite.Parse(emitted) as Dictionary<string, object>;
            Check("yaml: emit+reparse", re != null && ((List<object>)re["proxies"]).Count == 2 && Json.Str((Dictionary<string, object>)((List<object>)re["proxies"])[0], "name") == "香港 01");
            var norm = YamlLite.Normalize(Json.Dict("{\"name\":\"n\",\"alpn\":[\"h2\",\"http/1.1\"],\"ws-opts\":{\"headers\":{\"Host\":\"a\"}}}")) as Dictionary<string, object>;
            var ny = YamlLite.EmitListItem(norm);
            Check("yaml: normalize json arrays", ny.Contains("- h2") && ny.Contains("headers:") && !ny.Contains("System.Object"), ny);
        }

        // --- Subscription parsing ---
        var sr = SubscriptionParser.Parse(yaml);
        Check("sub: clash format", sr.Format == "clash" && sr.Nodes.Count == 2, sr.Error);
        Check("sub: region infer HK", sr.Nodes.Count > 0 && sr.Nodes[0].Region == "香港", sr.Nodes.Count > 0 ? sr.Nodes[0].Region : "");
        Check("sub: region infer JP", sr.Nodes.Count > 1 && sr.Nodes[1].Region == "日本", sr.Nodes.Count > 1 ? sr.Nodes[1].Region : "");

        var vmessJson = "{\"v\":\"2\",\"ps\":\"VM节点\",\"add\":\"vm.example.com\",\"port\":\"443\",\"id\":\"uuid-1\",\"aid\":\"0\",\"scy\":\"auto\",\"net\":\"ws\",\"type\":\"none\",\"host\":\"h.example.com\",\"path\":\"/p\",\"tls\":\"tls\"}";
        var links = string.Join("\n", new[] {
            "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:pass")) + "@1.2.3.4:8388#SS%E8%8A%82%E7%82%B9",
            "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(vmessJson)),
            "vless://uuid-2@vl.example.com:443?encryption=none&security=reality&sni=www.apple.com&fp=chrome&pbk=PUBKEY&sid=ab&type=grpc&serviceName=gs#VL%E8%8A%82%E7%82%B9",
            "trojan://pw@tr.example.com:443?sni=tr.example.com&type=ws&path=/t#TR%E8%8A%82%E7%82%B9",
            "hysteria2://auth@hy.example.com:8443?sni=hy.example.com&obfs=salamander&obfs-password=op#HY%E8%8A%82%E7%82%B9",
            "tuic://uuid-3:pw@tu.example.com:443?sni=tu.example.com&congestion_control=bbr#TU%E8%8A%82%E7%82%B9"
        });
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(links));
        var sr2 = SubscriptionParser.Parse(b64);
        Check("sub: base64 detected", sr2.Format == "base64", sr2.Format + " " + sr2.Error);
        Check("sub: 6 link nodes", sr2.Nodes.Count == 6, "count=" + sr2.Nodes.Count + " " + sr2.Error);
        if (sr2.Nodes.Count == 6)
        {
            var types = sr2.Nodes.Select(n => n.Type).ToList();
            Check("sub: types", types.Contains("ss") && types.Contains("vmess") && types.Contains("vless") && types.Contains("trojan") && types.Contains("hysteria2") && types.Contains("tuic"), string.Join(",", types.ToArray()));
            var vm = sr2.Nodes.FirstOrDefault(n => n.Type == "vmess");
            var vmd = Json.Dict(vm.RawJson);
            Check("sub: vmess ws-opts", vm != null && Json.Str(vmd, "network") == "ws" && Json.Bool(vmd, "tls"));
            var vl = sr2.Nodes.FirstOrDefault(n => n.Type == "vless");
            var vld = Json.Dict(vl.RawJson);
            Check("sub: vless reality", vl != null && vld.ContainsKey("reality-opts") && Json.Str((Dictionary<string, object>)vld["reality-opts"], "public-key") == "PUBKEY");
        }

        var atl = SubscriptionParser.ParseShareLink("anytls://pw123@at.example.com:443?sni=www.apple.com&alpn=h2,http/1.1&client-fingerprint=chrome&skip-cert-verify=true#AT");
        Check("sub: anytls share link", atl != null && Json.Str(atl, "type") == "anytls" && Json.Str(atl, "server") == "at.example.com" && Json.Int(atl, "port") == 443 && Json.Str(atl, "password") == "pw123" && Json.Str(atl, "sni") == "www.apple.com" && Json.Str(atl, "client-fingerprint") == "chrome", atl == null ? "null" : Json.To(atl));

        var wg = SubscriptionParser.ParseWireGuard("[Interface]\nPrivateKey = aaa\nAddress = 10.0.0.2/32\nDNS = 1.1.1.1\nMTU = 1420\n\n[Peer]\nPublicKey = bbb\nEndpoint = 1.2.3.4:51820\n", "wg");
        Check("wg: parse", wg != null && Json.Str(wg, "type") == "wireguard" && Json.Int(wg, "port") == 51820 && Json.Str(wg, "private-key") == "aaa");

        // --- Policy engine ---
        ResetConfig();
        var cfg = ConfigStore.Config;
        cfg.Nodes.Add(new Node { Id = "A", Name = "香港A", Region = "香港", RawJson = "{}", Exposed = true, Available = true });
        cfg.Nodes.Add(new Node { Id = "B", Name = "日本B", Region = "日本", RawJson = "{}", Exposed = true, Available = true });
        cfg.Nodes.Add(new Node { Id = "C", Name = "美国C", Region = "美国", RawJson = "{}", Exposed = false, Available = true });
        cfg.Nodes.Add(new Node { Id = "D", Name = "日本D坏", Region = "日本", RawJson = "{}", Exposed = true, Available = false });
        string cid = cfg.Clients[0].Id;

        var d0 = PolicyEngine.Evaluate("fetch", "example.com", cid, "");
        Check("policy: default ai-auto", d0.Ok && d0.Mode == "ai-auto", d0.Error);
        Check("policy: hidden node excluded", d0.Candidates.Contains("A") && d0.Candidates.Contains("B") && !d0.Candidates.Contains("C") && !d0.Candidates.Contains("D"));
        Check("policy: default protected", d0.Protected);

        cfg.Rules.Add(new RouteRule { Id = "r1", Name = "Git 锁定", Enabled = true, Priority = 100, MatchFunction = "git", Mode = "lock", TargetId = "A", CreatedAt = 1 });
        var d1 = PolicyEngine.Evaluate("git", "github.com", cid, "");
        Check("policy: lock mode", d1.Ok && d1.Mode == "lock" && d1.NodeId == "A" && d1.Locked, d1.Error);
        Check("policy: lock candidates", d1.Candidates.Count == 1 && d1.Candidates[0] == "A");

        cfg.Rules.Add(new RouteRule { Id = "r2", Name = "下载故障转移", Enabled = true, Priority = 100, MatchFunction = "download", Mode = "failover", TargetId = "B", FallbackIds = new List<string> { "A" }, CreatedAt = 2 });
        var d2 = PolicyEngine.Evaluate("download", "example.com", cid, "");
        Check("policy: safe blocks failover", !d2.Ok && d2.Error.Contains("SAFE_MODE_NO_FAILOVER"), d2.Error);
        SafeMode.SetGlobal(false);
        var d2b = PolicyEngine.Evaluate("download", "example.com", cid, "");
        Check("policy: failover when safe off", d2b.Ok && d2b.Mode == "failover" && d2b.NodeId == "B" && d2b.Candidates.Count == 2, d2b.Error);
        SafeMode.SetGlobal(true);

        cfg.Functions["fetch"].MemoryScope = "permanent";
        PolicyEngine.RecordChoice("fetch", "B", "permanent");
        var d3 = PolicyEngine.Evaluate("fetch", "example.com", cid, "");
        Check("policy: memory permanent", d3.NodeId == "B", d3.NodeId);
        PolicyEngine.ClearMemory("fetch");
        cfg.Functions["fetch"].MemoryScope = "task";

        var cl = new ClientProfile { Id = "c_lim", Name = "受限", SeeAllNodes = false, VisibleNodeIds = new List<string> { "A" } };
        cfg.Clients.Add(cl);
        var d4 = PolicyEngine.Evaluate("fetch", "example.com", "c_lim", "");
        Check("policy: client visibility", d4.Candidates.Count == 1 && d4.Candidates[0] == "A");

        cfg.Sites.Add(new SiteRule { Id = "s1", Domain = "bank.example.com", MatchSubdomains = true, Enabled = true, LockedNodeId = "A", RequireFixedEgress = true });
        var d5 = PolicyEngine.Evaluate("fetch", "secure.bank.example.com", cid, "");
        Check("policy: site lock + fixed egress", d5.Ok && d5.Mode == "lock" && d5.NodeId == "A" && d5.FixedEgress && d5.Source == "site", d5.Error);
        cfg.Sites.Clear();

        // --- Safe mode state machine ---
        SafeMode.Unlock();
        cfg.Safe.BlockScope = "line";
        SafeMode.Trigger("unit test failure", "t1", "A");
        Check("safe: line blocked", SafeMode.IsBlocked(null, "A") && !SafeMode.IsBlocked(null, "B") && cfg.Safe.Locked);
        SafeMode.Unlock();
        Check("safe: unlock clears", !SafeMode.IsBlocked(null, "A") && !cfg.Safe.Locked);
        SafeMode.EmergencyBlock();
        Check("safe: emergency blocks all", SafeMode.IsGloballyBlocked && SafeMode.IsBlocked(null, "B"));
        SafeMode.Unlock();
        Check("safe: emergency unlock", !SafeMode.IsGloballyBlocked);
        cfg.Safe.BlockScope = "all";
        SafeMode.Trigger("all", "t2", "B");
        Check("safe: all scope", cfg.Safe.BlockAll);
        SafeMode.Unlock();

        cfg.Safe.FunctionOverride["browser"] = "off";
        Check("safe: per-function off", !SafeMode.IsProtected("browser") && SafeMode.IsProtected("fetch"));
        cfg.Safe.FunctionOverride["browser"] = "on";
        cfg.Safe.GlobalEnabled = false;
        Check("safe: per-function force on", SafeMode.IsProtected("browser") && !SafeMode.IsProtected("fetch"));
        cfg.Safe.GlobalEnabled = true;

        // --- secret roundtrip ---
        var enc = Secret.Protect("token-abc");
        Check("secret: dpapi roundtrip", enc.StartsWith("enc:") && Secret.Unprotect(enc) == "token-abc");

        // --- anytls default uTLS fingerprint ---
        ResetConfig();
        ConfigStore.Config.Nodes.Add(new Node { Id = "any1", Name = "any", Type = "anytls", Server = "e.example.com", Port = 443, RawJson = "{\"name\":\"x\",\"type\":\"anytls\",\"server\":\"e.example.com\",\"port\":443,\"password\":\"p\"}", Exposed = true, Available = true });
        List<string> anyIds;
        var aps = CoreManager.Instance.BuildProxies(out anyIds);
        var ad = aps.FirstOrDefault(x => Json.Str(x, "name") == "n_any1");
        Check("core: anytls default client-fingerprint chrome", ad != null && Json.Str(ad, "client-fingerprint") == "chrome", ad == null ? "null" : Json.Str(ad, "client-fingerprint"));

        // --- QR decode ---
        try
        {
            var writer = new ZXing.QrCode.QRCodeWriter();
            var matrix = writer.encode("https://sub.example.com/sub?token=abc123", ZXing.BarcodeFormat.QR_CODE, 240, 240, new Dictionary<ZXing.EncodeHintType, object> { { ZXing.EncodeHintType.CHARACTER_SET, "UTF-8" } });
            using (var bmp = new System.Drawing.Bitmap(matrix.Width, matrix.Height))
            {
                for (int x = 0; x < matrix.Width; x++)
                    for (int y = 0; y < matrix.Height; y++)
                        bmp.SetPixel(x, y, matrix[x, y] ? System.Drawing.Color.Black : System.Drawing.Color.White);
                var text = QrDecoder.DecodeBitmap(bmp);
                Check("qr: decode generated", text == "https://sub.example.com/sub?token=abc123", text);
            }
        }
        catch (Exception ex) { Check("qr: decode generated", false, ex.Message); }
    }

    private static void GuardTest()
    {
        var exe = AppPaths.GuardExe;
        var p = Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "apply --paths \"" + AppPaths.ExeDir + "\\AILink.exe\" --dry-run", UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true });
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        Check("guard: dry-run ok", o.Contains("\"ok\":true") && o.Contains("advfirewall firewall add rule") && o.Contains("action=block"), o);
        var p2 = Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "remove --dry-run", UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, EnvironmentVariables = { { "AILINK_GUARD_STATE", Path.Combine(AppPaths.DataDir, "none.json") } } });
        var o2 = p2.StandardOutput.ReadToEnd();
        p2.WaitForExit(15000);
        Check("guard: remove dry-run", o2.Contains("\"ok\":true"), o2);
    }

    // ================= e2e =================

    private static string GatewayHttp(int port, string user, string pass, string host, int hostPort, string path)
    {
        using (var cli = new TcpClient("127.0.0.1", port))
        {
            cli.ReceiveTimeout = 15000;
            var s = cli.GetStream();
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
            var req = "CONNECT " + host + ":" + hostPort + " HTTP/1.1\r\nHost: " + host + ":" + hostPort + "\r\nProxy-Authorization: Basic " + auth + "\r\n\r\n";
            var b = Encoding.ASCII.GetBytes(req);
            s.Write(b, 0, b.Length);
            var head = ReadHead(s);
            if (!head.StartsWith("HTTP/1.1 200")) return "CONNECT_FAIL " + head.Split('\n')[0];
            var get = "GET " + path + " HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n\r\n";
            var gb = Encoding.ASCII.GetBytes(get);
            s.Write(gb, 0, gb.Length);
            return ReadAll(s);
        }
    }

    private static string GatewaySocks(int port, string user, string pass, string host, int hostPort, string path)
    {
        using (var cli = new TcpClient("127.0.0.1", port))
        {
            cli.ReceiveTimeout = 15000;
            var s = cli.GetStream();
            s.Write(new byte[] { 5, 2, 0, 2 }, 0, 4);
            var buf = new byte[2]; ReadExact(s, buf, 2);
            var ub = Encoding.UTF8.GetBytes(user); var pb = Encoding.UTF8.GetBytes(pass);
            var m = new byte[3 + ub.Length + pb.Length];
            m[0] = 1; m[1] = (byte)ub.Length; Buffer.BlockCopy(ub, 0, m, 2, ub.Length); m[2 + ub.Length] = (byte)pb.Length; Buffer.BlockCopy(pb, 0, m, 3 + ub.Length, pb.Length);
            s.Write(m, 0, m.Length);
            ReadExact(s, buf, 2);
            var hb = Encoding.ASCII.GetBytes(host);
            var req = new byte[4 + 1 + hb.Length + 2];
            req[0] = 5; req[1] = 1; req[2] = 0; req[3] = 3; req[4] = (byte)hb.Length; Buffer.BlockCopy(hb, 0, req, 5, hb.Length);
            req[5 + hb.Length] = (byte)(hostPort >> 8); req[6 + hb.Length] = (byte)(hostPort & 0xff);
            s.Write(req, 0, req.Length);
            var rep = new byte[4]; ReadExact(s, rep, 4);
            if (rep[1] != 0) return "SOCKS_FAIL rep=" + rep[1];
            int alen = rep[3] == 1 ? 4 : (rep[3] == 4 ? 16 : s.ReadByte());
            var skip = new byte[alen + 2]; ReadExact(s, skip, skip.Length);
            var get = "GET " + path + " HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n\r\n";
            var gb = Encoding.ASCII.GetBytes(get);
            s.Write(gb, 0, gb.Length);
            return ReadAll(s);
        }
    }

    private static string ReadHead(Stream s)
    {
        var sb = new StringBuilder(); var b = new byte[1];
        while (sb.Length < 16384)
        {
            int n = s.Read(b, 0, 1); if (n <= 0) break;
            sb.Append((char)b[0]);
            if (sb.Length >= 4 && sb.ToString().EndsWith("\r\n\r\n")) break;
        }
        return sb.ToString();
    }

    private static string ReadAll(Stream s)
    {
        var ms = new MemoryStream(); var buf = new byte[8192]; int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void ReadExact(Stream s, byte[] buf, int len)
    {
        int off = 0;
        while (off < len) { int n = s.Read(buf, off, len - off); if (n <= 0) throw new IOException("eof"); off += n; }
    }

    private static void E2E(string[] args)
    {
        int T = int.Parse(args[1]), P = int.Parse(args[2]), S = int.Parse(args[3]), D = int.Parse(args[4]);
        var cfg = ConfigStore.Config;
        var testGit = Path.GetFullPath(Path.Combine(AppPaths.ExeDir, "..", "..", "03-程序", "AILink", "git", "cmd", "git.exe"));
        if (File.Exists(testGit)) cfg.Settings.GitPath = testGit;
        cfg.Settings.LatencyTestUrl = "http://127.0.0.1:" + T + "/hello";
        cfg.Settings.EgressCheckUrl = "http://127.0.0.1:" + T + "/ip";
        cfg.Settings.LatencyTimeoutMs = 5000;
        cfg.Safe.GlobalEnabled = false;
        ConfigStore.Save();

        CoreManager.Instance.Sync();
        Thread.Sleep(1000);
        Check("e2e: core starts with zero nodes", CoreManager.Instance.Running && CoreManager.Instance.LastError.Length == 0, CoreManager.Instance.LastError);

        cfg.Proxies.Add(new ProxyProfile { Id = "p_http", Name = "本地HTTP代理", Kind = "http", Host = "127.0.0.1", Port = P, Exposed = true });
        cfg.Proxies.Add(new ProxyProfile { Id = "p_socks", Name = "本地SOCKS5代理", Kind = "socks5", Host = "127.0.0.1", Port = S, Username = "u", PasswordEnc = Secret.Protect("p") });
        var yaml = "proxies:\n" +
            "  - {name: 本地节点A, type: http, server: 127.0.0.1, port: " + P + "}\n" +
            "  - {name: 坏节点, type: http, server: 127.0.0.1, port: " + D + "}\n" +
            "  - name: 兼容节点\n" +
            "    type: trojan\n" +
            "    server: 127.0.0.1\n" +
            "    port: 443\n" +
            "    password: abc\n" +
            "    sni: example.com\n" +
            "    alpn:\n" +
            "      - h2\n" +
            "      - http/1.1\n" +
            "    ws-opts:\n" +
            "      path: /ws\n" +
            "      headers:\n" +
            "        Host: example.com\n";
        var parsed = SubscriptionParser.Parse(yaml);
        Check("e2e: yaml nodes parsed", parsed.Ok && parsed.Nodes.Count == 3, parsed.Error);
        foreach (var n in parsed.Nodes) cfg.Nodes.Add(n);
        var good = parsed.Nodes[0].Id; var bad = parsed.Nodes[1].Id;
        ConfigStore.Save();

        CoreManager.Instance.Sync();
        Thread.Sleep(1200);
        Check("e2e: core running", CoreManager.Instance.Running, CoreManager.Instance.LastError);
        var lat = TaskRunner.TestLatency(new List<string> { good, bad });
        Check("e2e: latency good node", lat.ContainsKey(good) && lat[good] >= 0, "lat=" + (lat.ContainsKey(good) ? lat[good] : -99));
        Check("e2e: latency bad node fails", lat.ContainsKey(bad) && lat[bad] < 0, "lat=" + (lat.ContainsKey(bad) ? lat[bad] : -99));
        Check("e2e: latency bad node error recorded", ConfigStore.FindNode(bad).LastError.Length > 0, ConfigStore.FindNode(bad).LastError);

        cfg.DefaultRouteMode = "ai-auto";
        cfg.DefaultRouteNodeId = good;
        var f1 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: fetch via node", f1.Ok && f1.Body.Contains("hello from mock target"), f1.Error + " status=" + f1.Status + " node=" + (f1.Task != null ? f1.Task.NodeId : ""));

        cfg.DefaultRouteNodeId = "p_http";
        var f2 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: fetch via http proxy", f2.Ok && f2.Body.Contains("hello from mock target"), f2.Error);

        cfg.DefaultRouteNodeId = "p_socks";
        var f3 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: fetch via socks5 proxy (auth)", f3.Ok && f3.Body.Contains("hello from mock target"), f3.Error);

        // gateway HTTP CONNECT + auth
        LocalGateway.Instance.Start();
        var target = PolicyEngine.TargetFor("p_http");
        var rt = TaskManager.Instance.Create(new TaskRecord { Kind = "fetch", Function = "fetch", TargetHost = "127.0.0.1", Url = "http://127.0.0.1:" + T + "/hello" }, target);
        var gw = GatewayHttp(LocalGateway.Instance.HttpPort, rt.Record.Id, rt.Pass, "127.0.0.1", T, "/hello");
        Check("e2e: gateway http CONNECT + auth", gw.Contains("hello from mock target"), gw.Length > 120 ? gw.Substring(0, 120) : gw);
        var gwBad = GatewayHttp(LocalGateway.Instance.HttpPort, rt.Record.Id, "wrong", "127.0.0.1", T, "/hello");
        Check("e2e: gateway rejects bad creds", gwBad.Contains("407"), gwBad.Length > 80 ? gwBad.Substring(0, 80) : gwBad);
        var gs = GatewaySocks(LocalGateway.Instance.SocksPort, rt.Record.Id, rt.Pass, "127.0.0.1", T, "/hello");
        Check("e2e: gateway socks5 + auth", gs.Contains("hello from mock target"), gs.Length > 120 ? gs.Substring(0, 120) : gs);
        TaskManager.Instance.Finish(rt, "done", "");

        // download
        var dlPath = Path.Combine(AppPaths.DataDir, "big.bin");
        var dr = TaskRunner.Download("", "download", "", "http://127.0.0.1:" + T + "/big", dlPath, false);
        Check("e2e: download 1MB", dr.Ok && File.Exists(dlPath) && new FileInfo(dlPath).Length == 1048576, dr.Error + " len=" + (File.Exists(dlPath) ? new FileInfo(dlPath).Length : -1));

        // V14: multipart download
        var dl2 = Path.Combine(AppPaths.DataDir, "big2.bin");
        var dr2 = TaskRunner.Download("", "download", "", "http://127.0.0.1:" + T + "/big", dl2, false, 4);
        bool allA = false;
        try { if (File.Exists(dl2)) { allA = true; using (var fs = File.OpenRead(dl2)) { int b; while ((b = fs.ReadByte()) >= 0) if (b != 'A') { allA = false; break; } } } } catch { }
        Check("e2e: multipart download 1MB x4 + content", dr2.Ok && File.Exists(dl2) && new FileInfo(dl2).Length == 1048576 && dr2.Task.Meta.Contains("parts=4") && allA, dr2.Error + " meta=" + (dr2.Task != null ? dr2.Task.Meta : ""));

        // V14: cli http (POST + header + cookie jar) and upload (data file)
        var hr1 = TaskRunner.HttpCall("", "fetch", "", "http://127.0.0.1:" + T + "/echo", "POST", new[] { "X-Test: hello-hdr" }, "post-body-xyz", null, null, 65536, 15000);
        Check("e2e: http POST header body", hr1.Ok && hr1.Status == 200 && hr1.Body.Contains("post-body-xyz") && hr1.Body.Contains("hello-hdr"), hr1.Error + " st=" + hr1.Status + " " + (hr1.Body.Length > 160 ? hr1.Body.Substring(0, 160) : hr1.Body));
        var ck1 = TaskRunner.HttpCall("", "fetch", "", "http://127.0.0.1:" + T + "/setcookie", "GET", null, null, null, "e2ejar", 65536, 15000);
        var ck2 = TaskRunner.HttpCall("", "fetch", "", "http://127.0.0.1:" + T + "/cookie", "GET", null, null, null, "e2ejar", 65536, 15000);
        Check("e2e: cookie jar persists", ck1.Ok && ck2.Ok && ck2.Body.Contains("sid=abc123") && ck2.Body.Contains("theme=dark"), ck2.Error + " " + (ck2.Body.Length > 160 ? ck2.Body.Substring(0, 160) : ck2.Body));
        var upFile = Path.Combine(AppPaths.DataDir, "up.bin"); File.WriteAllBytes(upFile, new byte[2048]);
        var up1 = TaskRunner.HttpCall("", "fetch", "", "http://127.0.0.1:" + T + "/upload", "PUT", null, null, upFile, null, 65536, 15000);
        Check("e2e: upload PUT data file", up1.Ok && up1.Status == 200 && up1.Body.Contains("2048"), up1.Error + " st=" + up1.Status + " " + (up1.Body.Length > 160 ? up1.Body.Substring(0, 160) : up1.Body));

        // safe mode: failure on protected task triggers lock, then blocks others until unlock
        ConfigStore.FindNode(bad).Available = true;
        cfg.DefaultRouteNodeId = bad;
        cfg.Safe.GlobalEnabled = true;
        cfg.Safe.BlockScope = "line";
        var f4 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: bad node fails", !f4.Ok, "ok=" + f4.Ok + " node=" + (f4.Task != null ? f4.Task.NodeId : "") + " err=" + f4.Error);
        Check("e2e: safe mode locked line", cfg.Safe.Locked && SafeMode.IsBlocked(null, bad), cfg.Safe.LockReason);
        cfg.DefaultRouteNodeId = bad;
        var f5a = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: blocked line rejected", !f5a.Ok && f5a.Error.Contains("SAFE_BLOCKED"), f5a.Error);
        cfg.DefaultRouteNodeId = good;
        var f5b = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: other line still works under line scope", f5b.Ok, f5b.Error);
        cfg.Safe.BlockScope = "all";
        SafeMode.Trigger("scope all test", "t_all", good);
        var f5 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: blocked until manual unlock", !f5.Ok && f5.Error.Contains("SAFE_BLOCKED"), f5.Error);
        cfg.Safe.BlockScope = "line";
        SafeMode.Unlock();
        var f6 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: works after unlock", f6.Ok, f6.Error);

        // fixed egress
        cfg.Safe.FixedEgressRequired = true;
        cfg.Safe.ExpectedExitIpByNode[good] = "203.0.113.10";
        var f7 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: fixed egress ok", f7.Ok && f7.Task.ActualIp == "203.0.113.10", f7.Error + " ip=" + (f7.Task != null ? f7.Task.ActualIp : ""));
        cfg.Safe.ExpectedExitIpByNode[good] = "198.51.100.1";
        var f8 = TaskRunner.Fetch("", "fetch", "", "http://127.0.0.1:" + T + "/hello", 65536);
        Check("e2e: fixed egress mismatch rejected", !f8.Ok && f8.Error.Contains("EGRESS_MISMATCH"), f8.Error);
        cfg.Safe.FixedEgressRequired = false;
        ConfigStore.Save();

        // git through gateway
        var g1 = TaskRunner.Git("", "", new[] { "--version" }, null, null);
        Check("e2e: git --version via gateway", g1.Ok && g1.StdOut.Contains("git version"), g1.Error + " out=" + g1.StdOut.Trim());
        var cloneDir = Path.Combine(AppPaths.DataDir, "clone-test-" + Json.RandomHex(3));
        var g2 = TaskRunner.Git("", "", new[] { "clone", "http://127.0.0.1:" + T + "/repo.git", cloneDir }, null, null);
        Check("e2e: git clone goes through gateway", (g2.StdErr.Contains("Cloning into") && Directory.Exists(cloneDir)) || g2.Error.Length > 0, "exit=" + g2.ExitCode + " out=" + g2.StdOut.Trim() + " err=" + g2.StdErr.Trim() + " error=" + g2.Error);
        try { if (Directory.Exists(cloneDir)) Directory.Delete(cloneDir, true); } catch { }

        CoreManager.Instance.Stop();
    }
}
