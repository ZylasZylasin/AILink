using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AILink
{
    /// <summary>Local loopback gateway: HTTP proxy + SOCKS5, per-task credentials, strict no-fallback routing.</summary>
    public class LocalGateway
    {
        public static LocalGateway Instance { get; } = new LocalGateway();
        private TcpListener _http, _socks;
        private readonly Dictionary<int, string> _ephemeral = new Dictionary<int, string>();
        private readonly Dictionary<int, TcpListener> _ephemeralListeners = new Dictionary<int, TcpListener>();
        private readonly object _gate = new object();
        public int HttpPort { get; private set; }
        public int SocksPort { get; private set; }
        public bool Running { get; private set; }

        public void Start()
        {
            Stop();
            var cfg = ConfigStore.Config.Settings;
            HttpPort = cfg.HttpPort; SocksPort = cfg.SocksPort;
            try
            {
                _http = new TcpListener(IPAddress.Loopback, HttpPort);
                _http.Start();
                Task.Run(() => AcceptLoop(_http, true, null));
            }
            catch (Exception ex) { ConfigStore.Log("gateway", "HTTP 代理端口 " + HttpPort + " 启动失败: " + ex.Message, "error"); }
            try
            {
                _socks = new TcpListener(IPAddress.Loopback, SocksPort);
                _socks.Start();
                Task.Run(() => AcceptLoop(_socks, false, null));
            }
            catch (Exception ex) { ConfigStore.Log("gateway", "SOCKS5 端口 " + SocksPort + " 启动失败: " + ex.Message, "error"); }
            Running = true;
        }

        public void Stop()
        {
            try { if (_http != null) _http.Stop(); } catch { }
            try { if (_socks != null) _socks.Stop(); } catch { }
            _http = null; _socks = null; Running = false;
        }

        public int OpenEphemeral(string taskId)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            lock (_gate) { _ephemeral[port] = taskId; _ephemeralListeners[port] = l; }
            Task.Run(() => AcceptLoop(l, true, taskId));
            return port;
        }

        public void CloseEphemeral(int port)
        {
            lock (_gate)
            {
                TcpListener l;
                if (_ephemeralListeners.TryGetValue(port, out l)) { try { l.Stop(); } catch { } _ephemeralListeners.Remove(port); }
                _ephemeral.Remove(port);
            }
        }

        private async Task AcceptLoop(TcpListener listener, bool isHttp, string fixedTaskId)
        {
            while (true)
            {
                TcpClient cli;
                try { cli = await listener.AcceptTcpClientAsync(); }
                catch { break; }
                var t = Task.Run(() => HandleClient(cli, isHttp, fixedTaskId));
            }
        }

        private async Task HandleClient(TcpClient cli, bool isHttp, string fixedTaskId)
        {
            try
            {
                cli.NoDelay = true;
                if (isHttp) await HandleHttp(cli, fixedTaskId);
                else await HandleSocks(cli);
            }
            catch { }
            finally { try { cli.Close(); } catch { } }
        }

        // ---------------- HTTP proxy ----------------

        private async Task HandleHttp(TcpClient cli, string fixedTaskId)
        {
            var cs = cli.GetStream();
            var head = await ReadHttpHead(cs, 20000);
            if (head == null) return;
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return;
            var first = lines[0].Split(' ');
            if (first.Length < 3) return;
            string method = first[0], target = first[1];

            string user = null, pass = null;
            for (int i = 1; i < lines.Length; i++)
            {
                var ln = lines[i];
                int c = ln.IndexOf(':');
                if (c < 0) continue;
                var k = ln.Substring(0, c).Trim().ToLowerInvariant();
                var v = ln.Substring(c + 1).Trim();
                if (k == "proxy-authorization" && v.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var raw = Encoding.UTF8.GetString(Convert.FromBase64String(v.Substring(6).Trim()));
                        int cc = raw.IndexOf(':');
                        if (cc > 0) { user = raw.Substring(0, cc); pass = raw.Substring(cc + 1); }
                    }
                    catch { }
                }
            }

            TaskRuntime rt = null;
            if (!string.IsNullOrEmpty(fixedTaskId)) rt = TaskManager.Instance.Find(fixedTaskId);
            else if (user != null) rt = TaskManager.Instance.FindByCreds(user, pass);

            if (rt == null)
            {
                await WriteAscii(cs, "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"AILink\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                return;
            }
            if (SafeMode.IsBlocked(rt.Record.Id, rt.Record.NodeId) || SafeMode.IsBlocked(null, rt.Target.Kind == "node" ? rt.Target.NodeId : null))
            {
                await WriteAscii(cs, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                return;
            }

            string host; int port;
            if (method == "CONNECT")
            {
                if (!SplitHostPort(target, out host, out port)) { await WriteAscii(cs, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"); return; }
                TcpClient up = null;
                try { up = await Upstream.ConnectAsync(host, port, rt.Target); }
                catch (Exception ex)
                {
                    TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                    await WriteAscii(cs, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    return;
                }
                await WriteAscii(cs, "HTTP/1.1 200 Connection Established\r\n\r\n");
                await Relay(cli, up, cs);
            }
            else
            {
                // absolute URI form: GET http://host/path HTTP/1.1
                Uri u;
                if (!Uri.TryCreate(target, UriKind.Absolute, out u)) { await WriteAscii(cs, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"); return; }
                host = u.Host; port = u.Port;
                var sb = new StringBuilder();
                sb.Append(method).Append(' ').Append(u.PathAndQuery).Append(" HTTP/1.1\r\n");
                for (int i = 1; i < lines.Length; i++)
                {
                    var ln = lines[i];
                    if (ln.Length == 0) continue;
                    var low = ln.ToLowerInvariant();
                    if (low.StartsWith("proxy-authorization:") || low.StartsWith("proxy-connection:")) continue;
                    sb.Append(ln).Append("\r\n");
                }
                sb.Append("Connection: close\r\n\r\n");
                TcpClient up = null;
                try { up = await Upstream.ConnectAsync(host, port, rt.Target); }
                catch (Exception ex)
                {
                    TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                    await WriteAscii(cs, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    return;
                }
                var us = up.GetStream();
                var b = Encoding.UTF8.GetBytes(sb.ToString());
                await us.WriteAsync(b, 0, b.Length);
                await Relay(cli, up, cs);
            }
        }

        private static bool SplitHostPort(string s, out string host, out int port)
        {
            host = ""; port = 0;
            if (string.IsNullOrEmpty(s)) return false;
            if (s.StartsWith("["))
            {
                int e = s.IndexOf(']'); if (e < 0) return false;
                host = s.Substring(1, e - 1);
                return int.TryParse(s.Substring(e + 1).TrimStart(':'), out port) && port > 0;
            }
            int c = s.LastIndexOf(':');
            if (c <= 0) return false;
            host = s.Substring(0, c);
            return int.TryParse(s.Substring(c + 1), out port) && port > 0;
        }

        private static async Task<string> ReadHttpHead(NetworkStream s, int max)
        {
            var sb = new StringBuilder();
            var b = new byte[1];
            while (sb.Length < max)
            {
                int n;
                try { n = await s.ReadAsync(b, 0, 1); } catch { return null; }
                if (n <= 0) return sb.Length > 0 ? sb.ToString() : null;
                sb.Append((char)b[0]);
                if (sb.Length >= 4 && sb[sb.Length - 4] == '\r' && sb[sb.Length - 3] == '\n' && sb[sb.Length - 2] == '\r' && sb[sb.Length - 1] == '\n') break;
            }
            return sb.ToString();
        }

        private static async Task WriteAscii(NetworkStream s, string text)
        {
            var b = Encoding.ASCII.GetBytes(text);
            await s.WriteAsync(b, 0, b.Length);
        }

        private async Task Relay(TcpClient cli, TcpClient up, NetworkStream cs)
        {
            var us = up.GetStream();
            var t1 = Pump(cs, us);
            var t2 = Pump(us, cs);
            await Task.WhenAny(t1, t2);
            try { cli.Close(); } catch { }
            try { up.Close(); } catch { }
        }

        private static async Task Pump(NetworkStream a, NetworkStream b)
        {
            var buf = new byte[16384];
            try
            {
                while (true)
                {
                    int n = await a.ReadAsync(buf, 0, buf.Length);
                    if (n <= 0) break;
                    await b.WriteAsync(buf, 0, n);
                }
            }
            catch { }
        }

        // ---------------- SOCKS5 server ----------------

        private async Task HandleSocks(TcpClient cli)
        {
            var s = cli.GetStream();
            var hdr = new byte[2];
            if (!await ReadExact(s, hdr, 2)) return;
            if (hdr[0] != 5) return;
            int nm = hdr[1];
            var methods = new byte[nm];
            if (!await ReadExact(s, methods, nm)) return;
            bool hasUserPass = false;
            foreach (var m in methods) if (m == 2) hasUserPass = true;
            if (!hasUserPass) { await s.WriteAsync(new byte[] { 5, 0xff }, 0, 2); return; }
            await s.WriteAsync(new byte[] { 5, 2 }, 0, 2);
            // RFC1929
            var ver = new byte[2];
            if (!await ReadExact(s, ver, 2)) return;
            var ub = new byte[ver[1]]; if (!await ReadExact(s, ub, ub.Length)) return;
            var pl = new byte[1]; if (!await ReadExact(s, pl, 1)) return;
            var pb = new byte[pl[0]]; if (!await ReadExact(s, pb, pb.Length)) return;
            string user = Encoding.UTF8.GetString(ub), pass = Encoding.UTF8.GetString(pb);
            var rt = TaskManager.Instance.FindByCreds(user, pass);
            if (rt == null) { await s.WriteAsync(new byte[] { 1, 1 }, 0, 2); return; }
            await s.WriteAsync(new byte[] { 1, 0 }, 0, 2);

            var req = new byte[4];
            if (!await ReadExact(s, req, 4)) return;
            if (req[0] != 5 || req[1] != 1) { await s.WriteAsync(new byte[] { 5, 7, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10); return; }
            string host = "";
            if (req[3] == 1) { var a = new byte[4]; if (!await ReadExact(s, a, 4)) return; host = new IPAddress(a).ToString(); }
            else if (req[3] == 3) { var l = new byte[1]; if (!await ReadExact(s, l, 1)) return; var h = new byte[l[0]]; if (!await ReadExact(s, h, h.Length)) return; host = Encoding.ASCII.GetString(h); }
            else if (req[3] == 4) { var a = new byte[16]; if (!await ReadExact(s, a, 16)) return; host = new IPAddress(a).ToString(); }
            else return;
            var p = new byte[2]; if (!await ReadExact(s, p, 2)) return;
            int port = (p[0] << 8) | p[1];

            if (SafeMode.IsBlocked(rt.Record.Id, rt.Record.NodeId) || SafeMode.IsBlocked(null, rt.Target.Kind == "node" ? rt.Target.NodeId : null))
            {
                await s.WriteAsync(new byte[] { 5, 2, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10); return;
            }
            TcpClient up;
            try { up = await Upstream.ConnectAsync(host, port, rt.Target); }
            catch (Exception ex)
            {
                TaskManager.Instance.OnUpstreamFailure(rt, ex.Message);
                await s.WriteAsync(new byte[] { 5, 1, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10); return;
            }
            await s.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10);
            await Relay(cli, up, s);
        }

        private static async Task<bool> ReadExact(NetworkStream s, byte[] buf, int len)
        {
            int off = 0;
            try
            {
                while (off < len)
                {
                    int n = await s.ReadAsync(buf, off, len - off);
                    if (n <= 0) return false;
                    off += n;
                }
                return true;
            }
            catch { return false; }
        }
    }
}
