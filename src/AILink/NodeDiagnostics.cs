using System;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;

namespace AILink
{
    /// <summary>Read-only diagnostic for one node: system DNS, TCP reachability and TLS handshake variants.</summary>
    public static class NodeDiagnostics
    {
        private static string TryTls(string ip, int port, string sni, SslProtocols proto, int timeoutMs)
        {
            try
            {
                using (var tcp = new TcpClient())
                {
                    var t = tcp.ConnectAsync(ip, port);
                    if (!t.Wait(4000) || !tcp.Connected) return "连接超时";
                    using (var ssl = new SslStream(tcp.GetStream(), false))
                    {
                        var ar = ssl.BeginAuthenticateAsClient(sni, null, proto, false, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return "超时";
                        try { ssl.EndAuthenticateAsClient(ar); } catch (Exception ex) { return "失败: " + ex.Message + (ex.InnerException != null ? " (" + ex.InnerException.Message + ")" : ""); }
                        return "成功，协议=" + ssl.SslProtocol;
                    }
                }
            }
            catch (Exception ex) { return "异常: " + ex.Message; }
        }

        public static string Run(Node n)
        {
            var sb = new StringBuilder();
            sb.AppendLine("节点: " + n.DisplayName);
            sb.AppendLine("类型: " + n.Type + "   服务器: " + n.Server + ":" + n.Port);
            string sni = n.Server;
            try
            {
                if (!string.IsNullOrEmpty(n.RawJson))
                {
                    var d = Json.Dict(n.RawJson);
                    var s = Json.Str(d, "sni");
                    if (s.Length == 0) s = Json.Str(d, "servername");
                    if (s.Length > 0) sni = s;
                }
            }
            catch { }
            sb.AppendLine("SNI: " + sni);
            sb.AppendLine();

            // 脱敏字段清单：便于对照 Clash Verge 实际加载的节点参数（密码/密钥等敏感值不显示）
            try
            {
                if (!string.IsNullOrEmpty(n.RawJson))
                {
                    var rd = Json.Dict(n.RawJson);
                    if (rd != null)
                    {
                        sb.AppendLine("--- 节点字段（脱敏）---");
                        foreach (var kv in rd.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                        {
                            string k = kv.Key;
                            string v;
                            var val = kv.Value;
                            if (val == null) v = "";
                            else if (val is string) v = (string)val;
                            else if (val is System.Collections.IEnumerable)
                            {
                                var parts = new System.Collections.Generic.List<string>();
                                foreach (var item in (System.Collections.IEnumerable)val) if (item != null) parts.Add(item.ToString());
                                v = "[" + string.Join(",", parts.ToArray()) + "]";
                            }
                            else v = val.ToString();
                            var kl = k.ToLowerInvariant();
                            if (kl.Contains("pass") || kl.Contains("secret") || kl.Contains("key") || kl.Contains("uuid") || kl.Contains("token")) v = "***";
                            if (v.Length > 120) v = v.Substring(0, 120) + "...";
                            sb.AppendLine("  " + k + " = " + v);
                        }
                        sb.AppendLine();
                    }
                }
            }
            catch { }

            IPAddress[] addrs = null;
            IPAddress parsed;
            if (IPAddress.TryParse(n.Server, out parsed))
            {
                addrs = new[] { parsed };
                sb.AppendLine("DNS: 服务器是 IP，无需解析");
            }
            else
            {
                try
                {
                    addrs = Dns.GetHostAddresses(n.Server);
                    sb.AppendLine("系统 DNS: " + string.Join(", ", addrs.Select(a => a.ToString()).ToArray()));
                }
                catch (Exception ex)
                {
                    sb.AppendLine("系统 DNS 解析失败: " + ex.Message);
                    sb.AppendLine();
                    sb.AppendLine("结论: 无法解析节点域名，内核无法连接节点服务器。");
                    return sb.ToString();
                }
            }
            if (addrs == null || addrs.Length == 0)
            {
                sb.AppendLine("结论: DNS 没有返回地址。");
                return sb.ToString();
            }
            addrs = addrs.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();

            string connectedIp = null;
            var tcpErrors = new StringBuilder();
            foreach (var a in addrs)
            {
                try
                {
                    using (var tcp = new TcpClient())
                    {
                        var ar = tcp.BeginConnect(a, n.Port, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(4000) && tcp.Connected)
                        {
                            tcp.EndConnect(ar);
                            connectedIp = a.ToString();
                            break;
                        }
                        try { tcp.Close(); } catch { }
                        tcpErrors.AppendLine("  " + a + ":" + n.Port + " 连接超时");
                    }
                }
                catch (Exception ex)
                {
                    tcpErrors.AppendLine("  " + a + ":" + n.Port + " " + ex.Message);
                }
            }
            if (connectedIp == null)
            {
                sb.AppendLine("TCP 连接: 失败");
                sb.Append(tcpErrors.ToString());
                sb.AppendLine();
                sb.AppendLine("结论: 到节点服务器的 TCP 连接不通（可能节点服务器离线/被封、本机网络或防火墙限制该程序出站）。");
                return sb.ToString();
            }
            sb.AppendLine("TCP 连接: 成功 (" + connectedIp + ":" + n.Port + ")");

            var r1 = TryTls(connectedIp, n.Port, sni, SslProtocols.Tls12 | (SslProtocols)12288, 8000);
            sb.AppendLine("TLS 握手(TLS1.2/1.3): " + r1);
            var r2 = r1.StartsWith("成功") ? r1 : TryTls(connectedIp, n.Port, sni, (SslProtocols)12288, 6000);
            if (!r1.StartsWith("成功")) sb.AppendLine("TLS 握手(仅TLS1.3): " + r2);
            var r3 = (r1.StartsWith("成功") || r2.StartsWith("成功")) ? r2 : TryTls(connectedIp, n.Port, sni, SslProtocols.Tls12, 6000);
            if (!r1.StartsWith("成功") && !r2.StartsWith("成功")) sb.AppendLine("TLS 握手(仅TLS1.2): " + r3);

            bool tlsOk = r1.StartsWith("成功") || r2.StartsWith("成功") || r3.StartsWith("成功");
            sb.AppendLine();
            if (tlsOk)
            {
                sb.AppendLine("结论: 节点服务器 DNS/TCP/TLS 均可达。若内核测速仍失败，问题更可能在代理协议认证、密码、指纹要求或测试 URL；请查看 mihomo 日志。");
            }
            else
            {
                sb.AppendLine("结论: TCP 已通但 TLS 握手未成功 —— 常见原因：① 服务端只接受特定 uTLS 指纹的客户端（Clash Verge/mihomo 已自动尝试 chrome 指纹）；② 该节点已失效、被限速或临时故障；③ 本机网络/防火墙干扰 TLS。");
                sb.AppendLine("建议: 1) 在 Clash Verge 里测同节点能否用；2) 用 V14 重新「全部测速」并查看 mihomo 日志里的具体报错；3) 换一个节点或网络再试。");
            }
            sb.AppendLine();
            sb.AppendLine("说明: 本诊断只检查 DNS/TCP/TLS 连通性，不代表代理协议认证一定成功。");
            return sb.ToString();
        }
    }
}
