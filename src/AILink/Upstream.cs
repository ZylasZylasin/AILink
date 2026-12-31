using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace AILink
{
    public class RouteTarget
    {
        public string Kind { get; set; } = "direct"; // node | proxy | direct
        public string NodeId { get; set; } = "";
        public string ProxyId { get; set; } = "";
        public string Label { get; set; } = "";
    }

    public static class Upstream
    {
        public static async Task<TcpClient> ConnectAsync(string host, int port, RouteTarget target, int timeoutMs = 12000)
        {
            if (target == null) throw new Exception("未解析到线路");
            switch (target.Kind)
            {
                case "node":
                    return await ConnectViaMihomoListener(host, port, target.NodeId, timeoutMs);
                case "proxy":
                    return await ConnectViaProxy(host, port, target.ProxyId, timeoutMs);
                case "direct":
                    return await ConnectDirect(host, port, timeoutMs);
                default:
                    throw new Exception("未知线路类型: " + target.Kind);
            }
        }

        private static async Task<TcpClient> ConnectDirect(string host, int port, int timeoutMs)
        {
            var cli = new TcpClient();
            var t = cli.ConnectAsync(host, port);
            var done = await Task.WhenAny(t, Task.Delay(timeoutMs));
            if (done != t) { cli.Close(); throw new TimeoutException("直连超时: " + host + ":" + port); }
            await t;
            cli.NoDelay = true;
            return cli;
        }

        private static async Task<TcpClient> ConnectViaMihomoListener(string host, int port, string nodeId, int timeoutMs)
        {
            int lport = CoreManager.Instance.PortForNode(nodeId);
            if (lport <= 0) throw new Exception("节点未就绪或内核未运行: " + nodeId);
            var cli = await ConnectDirect("127.0.0.1", lport, timeoutMs);
            try
            {
                var s = cli.GetStream();
                var req = "CONNECT " + host + ":" + port + " HTTP/1.1\r\nHost: " + host + ":" + port + "\r\nProxy-Connection: keep-alive\r\n\r\n";
                var b = Encoding.ASCII.GetBytes(req);
                await s.WriteAsync(b, 0, b.Length);
                var head = await ReadHeadersAsync(s, timeoutMs);
                if (!head.StartsWith("HTTP/1.1 200") && !head.StartsWith("HTTP/1.0 200"))
                    throw new Exception("节点转发失败: " + FirstLine(head));
                return cli;
            }
            catch { cli.Close(); throw; }
        }

        private static async Task<TcpClient> ConnectViaProxy(string host, int port, string proxyId, int timeoutMs)
        {
            var p = ConfigStore.FindProxy(proxyId);
            if (p == null) throw new Exception("代理配置不存在: " + proxyId);
            if (string.IsNullOrEmpty(p.Host) || p.Port <= 0) throw new Exception("代理地址无效");
            var cli = await ConnectDirect(p.Host, p.Port, timeoutMs);
            try
            {
                if (p.Kind == "socks5") await Socks5Handshake(cli.GetStream(), host, port, p.Username, Secret.Unprotect(p.PasswordEnc), timeoutMs);
                else await HttpConnectHandshake(cli.GetStream(), host, port, p.Username, Secret.Unprotect(p.PasswordEnc), timeoutMs);
                return cli;
            }
            catch { cli.Close(); throw; }
        }

        private static async Task HttpConnectHandshake(Stream s, string host, int port, string user, string pass, int timeoutMs)
        {
            var sb = new StringBuilder();
            sb.Append("CONNECT ").Append(host).Append(':').Append(port).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(host).Append(':').Append(port).Append("\r\n");
            if (!string.IsNullOrEmpty(user))
            {
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
                sb.Append("Proxy-Authorization: Basic ").Append(b64).Append("\r\n");
            }
            sb.Append("Proxy-Connection: keep-alive\r\n\r\n");
            var b = Encoding.ASCII.GetBytes(sb.ToString());
            await s.WriteAsync(b, 0, b.Length);
            var head = await ReadHeadersAsync(s, timeoutMs);
            if (!head.StartsWith("HTTP/1.1 200") && !head.StartsWith("HTTP/1.0 200"))
                throw new Exception("代理握手失败: " + FirstLine(head));
        }

        private static async Task Socks5Handshake(Stream s, string host, int port, string user, string pass, int timeoutMs)
        {
            bool auth = !string.IsNullOrEmpty(user);
            byte[] greet = auth ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 };
            await s.WriteAsync(greet, 0, greet.Length);
            var buf = new byte[2];
            await ReadExactAsync(s, buf, 2, timeoutMs);
            if (buf[0] != 5) throw new Exception("SOCKS5 协议错误");
            if (buf[1] == 2)
            {
                if (!auth) throw new Exception("SOCKS5 需要认证但未配置账号");
                var ub = Encoding.UTF8.GetBytes(user); var pb = Encoding.UTF8.GetBytes(pass);
                var msg = new byte[3 + ub.Length + pb.Length];
                msg[0] = 1; msg[1] = (byte)ub.Length; Buffer.BlockCopy(ub, 0, msg, 2, ub.Length);
                msg[2 + ub.Length] = (byte)pb.Length; Buffer.BlockCopy(pb, 0, msg, 3 + ub.Length, pb.Length);
                await s.WriteAsync(msg, 0, msg.Length);
                await ReadExactAsync(s, buf, 2, timeoutMs);
                if (buf[1] != 0) throw new Exception("SOCKS5 认证失败");
            }
            else if (buf[1] != 0) throw new Exception("SOCKS5 不支持认证方式");
            var hb = Encoding.ASCII.GetBytes(host);
            var req = new byte[4 + 1 + hb.Length + 2];
            req[0] = 5; req[1] = 1; req[2] = 0; req[3] = 3; req[4] = (byte)hb.Length;
            Buffer.BlockCopy(hb, 0, req, 5, hb.Length);
            req[5 + hb.Length] = (byte)(port >> 8); req[6 + hb.Length] = (byte)(port & 0xff);
            await s.WriteAsync(req, 0, req.Length);
            var rep = new byte[4];
            await ReadExactAsync(s, rep, 4, timeoutMs);
            if (rep[0] != 5 || rep[1] != 0) throw new Exception("SOCKS5 连接失败: " + rep[1]);
            int addrLen;
            if (rep[3] == 1) addrLen = 4; else if (rep[3] == 4) addrLen = 16; else { var lb = new byte[1]; await ReadExactAsync(s, lb, 1, timeoutMs); addrLen = lb[0]; }
            var skip = new byte[addrLen + 2];
            await ReadExactAsync(s, skip, skip.Length, timeoutMs);
        }

        private static async Task ReadExactAsync(Stream s, byte[] buf, int len, int timeoutMs)
        {
            int off = 0;
            while (off < len)
            {
                var t = s.ReadAsync(buf, off, len - off);
                if (await Task.WhenAny(t, Task.Delay(timeoutMs)) != t) throw new TimeoutException("读取超时");
                int n = await t;
                if (n <= 0) throw new IOException("连接已关闭");
                off += n;
            }
        }

        private static async Task<string> ReadHeadersAsync(Stream s, int timeoutMs)
        {
            var sb = new StringBuilder();
            var buf = new byte[1];
            while (sb.Length < 16384)
            {
                var t = s.ReadAsync(buf, 0, 1);
                if (await Task.WhenAny(t, Task.Delay(timeoutMs)) != t) throw new TimeoutException("读取响应头超时");
                int n = await t;
                if (n <= 0) throw new IOException("连接已关闭");
                sb.Append((char)buf[0]);
                if (sb.Length >= 4 && sb[sb.Length - 4] == '\r' && sb[sb.Length - 3] == '\n' && sb[sb.Length - 2] == '\r' && sb[sb.Length - 1] == '\n') break;
            }
            return sb.ToString();
        }

        private static string FirstLine(string s)
        {
            int i = s.IndexOf('\r'); return i > 0 ? s.Substring(0, i) : s;
        }
    }
}
