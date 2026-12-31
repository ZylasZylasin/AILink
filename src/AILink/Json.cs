using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AILink
{
    public static class Json
    {
        private static JavaScriptSerializer New()
        {
            var s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            s.RecursionLimit = 200;
            return s;
        }

        public static string To(object o) { return New().Serialize(o); }
        public static T From<T>(string s) { return New().Deserialize<T>(s); }
        public static Dictionary<string, object> Dict(string s) { return New().Deserialize<Dictionary<string, object>>(s); }
        public static object Obj(string s) { return New().DeserializeObject(s); }

        public static long NowMs() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }
        public static string NowIso() { return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); }
        public static string Sha1(string s)
        {
            using (var sha = SHA1.Create())
            {
                var b = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                var sb = new StringBuilder();
                foreach (var x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }
        public static string RandomHex(int bytes)
        {
            var b = new byte[bytes];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            var sb = new StringBuilder();
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
        public static string Str(Dictionary<string, object> d, string key, string def = "")
        {
            if (d == null) return def;
            object v;
            if (d.TryGetValue(key, out v) && v != null) return v.ToString();
            return def;
        }
        public static int Int(Dictionary<string, object> d, string key, int def = 0)
        {
            if (d == null) return def;
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                int i;
                if (int.TryParse(v.ToString(), out i)) return i;
                try { return Convert.ToInt32(v); } catch { }
            }
            return def;
        }
        public static bool Bool(Dictionary<string, object> d, string key, bool def = false)
        {
            if (d == null) return def;
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                if (v is bool) return (bool)v;
                var s = v.ToString().ToLowerInvariant();
                return s == "true" || s == "1" || s == "yes";
            }
            return def;
        }
    }

    public static class Secret
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AILink.v1");

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            if (plain.StartsWith("enc:")) return plain;
            var b = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
            return "enc:" + Convert.ToBase64String(b);
        }

        public static string Unprotect(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (!s.StartsWith("enc:")) return s;
            try
            {
                var b = ProtectedData.Unprotect(Convert.FromBase64String(s.Substring(4)), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(b);
            }
            catch { return ""; }
        }

        public static string Mask(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length <= 4) return "****";
            return s.Substring(0, 2) + "****" + s.Substring(s.Length - 2);
        }
    }
}
