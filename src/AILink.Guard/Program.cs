using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AILink.Guard
{
    /// <summary>
    /// AILink.Guard: applies/removes program-scoped outbound block rules in Windows Firewall.
    /// Must be run elevated (UAC). Rules persist across AILink main process exit / crash / reboot
    /// until explicitly removed. Loopback (127.0.0.1) is not filtered by Windows Firewall, so
    /// protected programs can only reach the local AILink gateway.
    /// </summary>
    public static class Program
    {
        private static string StateFile
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("AILINK_GUARD_STATE");
                if (!string.IsNullOrEmpty(env)) return env;
                var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                return Path.Combine(pd, "AILink", "guard-state.json");
            }
        }

        public static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0) { Console.WriteLine("AILink.Guard apply --paths \"a;b\" [--dry-run] | remove [--dry-run] | status"); return 2; }
                string cmd = args[0].ToLowerInvariant();
                bool dry = Array.IndexOf(args, "--dry-run") >= 0;
                string paths = "";
                for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--paths") paths = args[i + 1];

                switch (cmd)
                {
                    case "apply": return Apply(paths, dry);
                    case "remove": return Remove(dry);
                    case "status": return Status();
                    case "--version": Console.WriteLine("AILink.Guard 1.0.0"); return 0;
                    default: Console.WriteLine("未知命令: " + cmd); return 2;
                }
            }
            catch (Exception ex) { Console.WriteLine("{\"ok\":false,\"error\":" + Quote(ex.Message) + "}"); return 1; }
        }

        private static string Quote(string s) { return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

        private static string RuleName(string path)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                var sb = new StringBuilder();
                for (int i = 0; i < 6; i++) sb.Append(h[i].ToString("x2"));
                return "AILink-Guard-" + sb;
            }
        }

        private static int Apply(string paths, bool dry)
        {
            if (string.IsNullOrEmpty(paths)) { Console.WriteLine("{\"ok\":false,\"error\":\"missing --paths\"}"); return 2; }
            var list = paths.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var rules = new List<string>();
            var cmds = new List<string>();
            foreach (var raw in list)
            {
                var p = raw.Trim().Trim('"');
                if (p.Length == 0) continue;
                if (!File.Exists(p)) { Console.WriteLine("{\"ok\":false,\"error\":\"程序路径不存在: " + p.Replace("\\", "\\\\") + "\"}"); return 1; }
                var name = RuleName(p);
                var del = "advfirewall firewall delete rule name=\"" + name + "\"";
                var add = "advfirewall firewall add rule name=\"" + name + "\" dir=out action=block program=\"" + p + "\" enable=yes profile=any";
                cmds.Add(del); cmds.Add(add);
                rules.Add(name + "|" + p);
            }
            if (rules.Count == 0) { Console.WriteLine("{\"ok\":false,\"error\":\"没有可用的程序路径\"}"); return 1; }
            if (dry)
            {
                var sb = new StringBuilder();
                sb.Append("{\"ok\":true,\"dryRun\":true,\"rules\":[");
                for (int i = 0; i < rules.Count; i++) { if (i > 0) sb.Append(","); sb.Append(Quote(rules[i])); }
                sb.Append("],\"commands\":[");
                for (int i = 0; i < cmds.Count; i++) { if (i > 0) sb.Append(","); sb.Append(Quote("netsh " + cmds[i])); }
                sb.Append("]}");
                Console.WriteLine(sb.ToString());
                return 0;
            }
            foreach (var c in cmds)
            {
                var (code, output) = RunNetsh(c);
                if (c.Contains(" add ") && code != 0) { Console.WriteLine("{\"ok\":false,\"error\":" + Quote("netsh 失败: " + output) + "}"); return 1; }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile));
            var state = new StringBuilder();
            state.Append("{\"appliedAt\":").Append(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Append(",\"rules\":[");
            for (int i = 0; i < rules.Count; i++)
            {
                if (i > 0) state.Append(",");
                var parts = rules[i].Split('|');
                state.Append("{\"name\":").Append(Quote(parts[0])).Append(",\"path\":").Append(Quote(parts[1])).Append("}");
            }
            state.Append("]}");
            File.WriteAllText(StateFile, state.ToString(), new UTF8Encoding(false));
            Console.WriteLine("{\"ok\":true,\"applied\":" + rules.Count + "}");
            return 0;
        }

        private static int Remove(bool dry)
        {
            if (!File.Exists(StateFile)) { Console.WriteLine("{\"ok\":true,\"removed\":0}"); return 0; }
            var text = File.ReadAllText(StateFile);
            var names = new List<string>();
            int idx = 0;
            while (true)
            {
                int a = text.IndexOf("\"name\":\"", idx, StringComparison.Ordinal);
                if (a < 0) break;
                a += 8;
                int b = text.IndexOf('"', a);
                if (b < 0) break;
                names.Add(text.Substring(a, b - a));
                idx = b;
            }
            foreach (var n in names)
            {
                var c = "advfirewall firewall delete rule name=\"" + n + "\"";
                if (dry) Console.WriteLine("netsh " + c);
                else RunNetsh(c);
            }
            if (!dry) File.Delete(StateFile);
            Console.WriteLine("{\"ok\":true,\"removed\":" + names.Count + "}");
            return 0;
        }

        private static int Status()
        {
            if (!File.Exists(StateFile)) { Console.WriteLine("{\"ok\":true,\"applied\":false}"); return 0; }
            Console.WriteLine("{\"ok\":true,\"applied\":true,\"state\":" + File.ReadAllText(StateFile) + "}");
            return 0;
        }

        private static Tuple<int, string> RunNetsh(string args)
        {
            var psi = new ProcessStartInfo { FileName = "netsh", Arguments = args, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                var so = p.StandardOutput.ReadToEnd();
                var se = p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                return Tuple.Create(p.ExitCode, (so + se).Trim());
            }
        }
    }
}
