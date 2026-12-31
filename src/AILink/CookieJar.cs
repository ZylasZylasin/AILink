using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AILink
{
    public class CookieItem
    {
        public string Domain { get; set; } = "";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
    }

    /// <summary>V14: simple persistent cookie jar for cli http / upload (per named jar, stored under data\cookies).</summary>
    public static class CookieJar
    {
        public static string Dir { get { try { return Path.Combine(AppPaths.DataDir, "cookies"); } catch { return ""; } } }

        private static string PathFor(string name)
        {
            var safe = Regex.Replace(name ?? "default", "[^A-Za-z0-9_.-]", "_");
            if (safe.Length == 0) safe = "default";
            return Path.Combine(Dir, safe + ".json");
        }

        private static List<CookieItem> LoadRaw(string name)
        {
            try
            {
                var p = PathFor(name);
                if (File.Exists(p)) { var l = Json.From<List<CookieItem>>(File.ReadAllText(p, Encoding.UTF8)); if (l != null) return l; }
            }
            catch { }
            return new List<CookieItem>();
        }

        private static void SaveRaw(string name, List<CookieItem> list)
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllText(PathFor(name), Json.To(list), new UTF8Encoding(false)); } catch { }
        }

        private static bool DomainMatch(string host, string domain)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(domain)) return false;
            host = host.ToLowerInvariant().TrimEnd('.');
            var d = domain.ToLowerInvariant().Trim().TrimStart('.');
            if (d.Length == 0) return false;
            return host == d || host.EndsWith("." + d);
        }

        public static string HeaderFor(string name, string host)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var list = LoadRaw(name);
            var parts = new List<string>();
            foreach (var c in list) if (DomainMatch(host, c.Domain)) parts.Add(c.Name + "=" + c.Value);
            return string.Join("; ", parts.ToArray());
        }

        public static void Absorb(string name, string host, List<string> setCookies)
        {
            if (string.IsNullOrEmpty(name) || setCookies == null || setCookies.Count == 0) return;
            var list = LoadRaw(name);
            foreach (var sc in setCookies)
            {
                if (string.IsNullOrEmpty(sc)) continue;
                var parts = sc.Split(';');
                var nv = parts[0].Trim();
                int eq = nv.IndexOf('=');
                if (eq <= 0) continue;
                var cn = nv.Substring(0, eq).Trim();
                var cv = nv.Substring(eq + 1).Trim();
                var dom = host ?? "";
                for (int i = 1; i < parts.Length; i++)
                {
                    var p = parts[i].Trim();
                    if (p.StartsWith("domain=", StringComparison.OrdinalIgnoreCase))
                    {
                        var dd = p.Substring(7).Trim().TrimStart('.');
                        if (dd.Length > 0) dom = "." + dd;
                    }
                }
                var found = list.FirstOrDefault(x => x.Name == cn && string.Equals(x.Domain, dom, StringComparison.OrdinalIgnoreCase));
                if (found != null) found.Value = cv;
                else list.Add(new CookieItem { Domain = dom, Name = cn, Value = cv });
            }
            SaveRaw(name, list);
        }
    }
}
