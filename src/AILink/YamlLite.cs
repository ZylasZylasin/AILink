using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AILink
{
    /// <summary>Minimal YAML subset parser/emitter for Clash/Mihomo proxy mappings.</summary>
    public static class YamlLite
    {
        private class Line { public int Indent; public string Text; }

        private static string StripComment(string s)
        {
            bool inS = false, inD = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'' && !inD) inS = !inS;
                else if (c == '"' && !inS && (i == 0 || s[i - 1] != '\\')) inD = !inD;
                else if (c == '#' && !inS && !inD && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t')) return s.Substring(0, i);
            }
            return s;
        }

        public static object Parse(string text)
        {
            var lines = new List<Line>();
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var s = StripComment(raw);
                if (s.Trim().Length == 0) continue;
                var t = s.Trim();
                if (t == "---" || t == "...") continue;
                int ind = 0; while (ind < s.Length && s[ind] == ' ') ind++;
                lines.Add(new Line { Indent = ind, Text = s.Substring(ind).TrimEnd() });
            }
            if (lines.Count == 0) return new Dictionary<string, object>();
            int idx = 0;
            return ParseBlock(lines, ref idx, lines[0].Indent);
        }

        private static object ParseBlock(List<Line> lines, ref int idx, int indent)
        {
            if (idx >= lines.Count) return new Dictionary<string, object>();
            var t = lines[idx].Text;
            if (t == "-" || t.StartsWith("- ")) return ParseList(lines, ref idx, indent);
            return ParseMap(lines, ref idx, indent);
        }

        private static List<object> ParseList(List<Line> lines, ref int idx, int indent)
        {
            var list = new List<object>();
            while (idx < lines.Count)
            {
                var ln = lines[idx];
                if (ln.Indent != indent) break;
                if (!(ln.Text == "-" || ln.Text.StartsWith("- "))) break;
                string rest = ln.Text.Length > 1 ? ln.Text.Substring(1).TrimStart() : "";
                int restStart = ln.Text.Length - rest.Length;
                int itemIndent = indent + restStart;
                idx++;
                if (rest.Length == 0)
                {
                    if (idx < lines.Count && lines[idx].Indent > indent) list.Add(ParseBlock(lines, ref idx, lines[idx].Indent));
                    else list.Add(null);
                    continue;
                }
                int colon = FindColon(rest);
                if (colon > 0 && !(rest.StartsWith("{") || rest.StartsWith("[")))
                {
                    var map = new Dictionary<string, object>();
                    string key = Unquote(rest.Substring(0, colon).Trim());
                    string val = rest.Substring(colon + 1).Trim();
                    if (val.Length == 0)
                    {
                        if (idx < lines.Count && lines[idx].Indent > indent) map[key] = ParseBlock(lines, ref idx, lines[idx].Indent);
                        else map[key] = "";
                    }
                    else map[key] = ParseScalar(val);
                    var more = ParseMap(lines, ref idx, itemIndent);
                    foreach (var kv in more) if (!map.ContainsKey(kv.Key)) map[kv.Key] = kv.Value;
                    list.Add(map);
                }
                else
                {
                    list.Add(ParseScalar(rest));
                }
            }
            return list;
        }

        private static Dictionary<string, object> ParseMap(List<Line> lines, ref int idx, int indent)
        {
            var map = new Dictionary<string, object>();
            while (idx < lines.Count)
            {
                var ln = lines[idx];
                if (ln.Indent < indent) break;
                if (ln.Indent > indent) { idx++; continue; }
                if (ln.Text == "-" || ln.Text.StartsWith("- ")) break;
                int colon = FindColon(ln.Text);
                if (colon < 0) { idx++; continue; }
                string key = Unquote(ln.Text.Substring(0, colon).Trim());
                string val = ln.Text.Substring(colon + 1).Trim();
                idx++;
                if (val.Length == 0)
                {
                    if (idx < lines.Count && lines[idx].Indent > indent) map[key] = ParseBlock(lines, ref idx, lines[idx].Indent);
                    else map[key] = "";
                }
                else if (val == "|" || val == ">" || val == "|-" || val == ">-")
                {
                    var sb = new StringBuilder();
                    while (idx < lines.Count && lines[idx].Indent > indent) { sb.AppendLine(lines[idx].Text); idx++; }
                    map[key] = sb.ToString().TrimEnd();
                }
                else map[key] = ParseScalar(val);
            }
            return map;
        }

        private static int FindColon(string s)
        {
            bool inS = false, inD = false;
            int depth = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'' && !inD) inS = !inS;
                else if (c == '"' && !inS && (i == 0 || s[i - 1] != '\\')) inD = !inD;
                else if (!inS && !inD)
                {
                    if (c == '{' || c == '[') depth++;
                    else if (c == '}' || c == ']') depth--;
                    else if (c == ':' && depth == 0 && (i + 1 == s.Length || s[i + 1] == ' ' || s[i + 1] == '\t')) return i;
                }
            }
            return -1;
        }

        private static object ParseScalar(string v)
        {
            v = v.Trim();
            if (v.Length == 0) return "";
            if (v[0] == '{' && v[v.Length - 1] == '}') return ParseFlowMap(v.Substring(1, v.Length - 2));
            if (v[0] == '[' && v[v.Length - 1] == ']') return ParseFlowList(v.Substring(1, v.Length - 2));
            if ((v[0] == '"' && v[v.Length - 1] == '"') || (v[0] == '\'' && v[v.Length - 1] == '\'')) return Unquote(v);
            var low = v.ToLowerInvariant();
            if (low == "true") return true;
            if (low == "false") return false;
            if (low == "null" || v == "~") return null;
            long l; if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
            return v;
        }

        private static List<string> SplitFlow(string s)
        {
            var parts = new List<string>();
            int depth = 0; bool inS = false, inD = false; int start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'' && !inD) inS = !inS;
                else if (c == '"' && !inS && (i == 0 || s[i - 1] != '\\')) inD = !inD;
                else if (!inS && !inD)
                {
                    if (c == '{' || c == '[') depth++;
                    else if (c == '}' || c == ']') depth--;
                    else if (c == ',' && depth == 0) { parts.Add(s.Substring(start, i - start)); start = i + 1; }
                }
            }
            parts.Add(s.Substring(start));
            return parts;
        }

        private static Dictionary<string, object> ParseFlowMap(string inner)
        {
            var map = new Dictionary<string, object>();
            foreach (var p in SplitFlow(inner))
            {
                var t = p.Trim(); if (t.Length == 0) continue;
                int c = FindColon(t);
                if (c < 0) continue;
                map[Unquote(t.Substring(0, c).Trim())] = ParseScalar(t.Substring(c + 1).Trim());
            }
            return map;
        }

        private static List<object> ParseFlowList(string inner)
        {
            var list = new List<object>();
            foreach (var p in SplitFlow(inner))
            {
                var t = p.Trim(); if (t.Length == 0) continue;
                list.Add(ParseScalar(t));
            }
            return list;
        }

        private static string Unquote(string s)
        {
            s = s.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                var sb = new StringBuilder();
                for (int i = 1; i < s.Length - 1; i++)
                {
                    if (s[i] == '\\' && i + 1 < s.Length - 1)
                    {
                        char n = s[++i];
                        switch (n) { case 'n': sb.Append('\n'); break; case 't': sb.Append('\t'); break; case 'r': sb.Append('\r'); break; default: sb.Append(n); break; }
                    }
                    else sb.Append(s[i]);
                }
                return sb.ToString();
            }
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'') return s.Substring(1, s.Length - 2).Replace("''", "'");
            return s;
        }

        public static string Emit(object o)
        {
            var sb = new StringBuilder();
            EmitValue(sb, o, 0, false);
            return sb.ToString();
        }

        /// <summary>
        /// Normalize values coming from JavaScriptSerializer (object[] arrays, IDictionary)
        /// into Dictionary&lt;string, object&gt; and List&lt;object&gt; so the YAML emitter can serialize nested structures.
        /// </summary>
        public static object Normalize(object o)
        {
            if (o == null) return null;
            if (o is string || o.GetType().IsPrimitive || o is decimal || o is DateTime) return o;
            var dict = o as System.Collections.IDictionary;
            if (dict != null)
            {
                var nd = new Dictionary<string, object>();
                foreach (System.Collections.DictionaryEntry kv in dict) nd[Convert.ToString(kv.Key)] = Normalize(kv.Value);
                return nd;
            }
            var en = o as System.Collections.IEnumerable;
            if (en != null)
            {
                var list = new List<object>();
                foreach (var x in en) list.Add(Normalize(x));
                return list;
            }
            return o;
        }

        /// <summary>Emit a mapping as a YAML sequence item ("- key: value" then indented keys).</summary>
        public static string EmitListItem(Dictionary<string, object> d)
        {
            d = Normalize(d) as Dictionary<string, object>;
            var sb = new StringBuilder();
            bool first = true;
            foreach (var kv in d)
            {
                sb.Append(first ? "- " : "  ").Append(QuoteKey(kv.Key)).Append(':');
                var val = kv.Value;
                if (val is Dictionary<string, object> || (val is List<object> && ((List<object>)val).Count > 0))
                {
                    sb.AppendLine();
                    EmitValue(sb, val, 4, false);
                }
                else
                {
                    sb.Append(' ').AppendLine(ScalarText(val));
                }
                first = false;
            }
            return sb.ToString();
        }

        private static void EmitValue(StringBuilder sb, object v, int indent, bool inline)
        {
            var pad = new string(' ', indent);
            if (v is Dictionary<string, object>)
            {
                var d = (Dictionary<string, object>)v;
                if (d.Count == 0) { sb.AppendLine(inline ? " {}" : pad + "{}"); return; }
                if (inline) sb.AppendLine();
                foreach (var kv in d)
                {
                    sb.Append(pad).Append(QuoteKey(kv.Key)).Append(':');
                    var val = kv.Value;
                    if (val is Dictionary<string, object> || (val is List<object> && ((List<object>)val).Count > 0))
                    {
                        sb.AppendLine();
                        EmitValue(sb, val, indent + 2, false);
                    }
                    else
                    {
                        sb.Append(' ').AppendLine(ScalarText(val));
                    }
                }
                return;
            }
            if (v is List<object>)
            {
                var l = (List<object>)v;
                if (l.Count == 0) { sb.AppendLine(inline ? " []" : pad + "[]"); return; }
                if (inline) sb.AppendLine();
                foreach (var item in l)
                {
                    if (item is Dictionary<string, object> || item is List<object>)
                    {
                        sb.Append(pad).AppendLine("-");
                        EmitValue(sb, item, indent + 2, false);
                    }
                    else
                    {
                        sb.Append(pad).Append("- ").AppendLine(ScalarText(item));
                    }
                }
                return;
            }
            sb.AppendLine(inline ? " " + ScalarText(v) : pad + ScalarText(v));
        }

        private static string QuoteKey(string k)
        {
            if (k.Length == 0) return "\"\"";
            foreach (char c in k) if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) return Quote(k);
            return k;
        }

        private static string Quote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "").Replace("\t", "\\t") + "\"";
        }

        private static string ScalarText(object v)
        {
            if (v == null) return "null";
            if (v is bool) return ((bool)v) ? "true" : "false";
            if (v is long || v is int) return Convert.ToString(v, CultureInfo.InvariantCulture);
            var s = v.ToString();
            if (s.Length == 0) return "\"\"";
            bool needQuote = s.Trim() != s || s.Contains(": ") || s.Contains(" #") || s.StartsWith("#") || s.StartsWith("-") || s.StartsWith("{") || s.StartsWith("[") || s.StartsWith("&") || s.StartsWith("*") || s.StartsWith("!") || s.StartsWith("|") || s.StartsWith(">") || s.StartsWith("@") || s.StartsWith("`") || s.StartsWith("\"") || s.StartsWith("'") || s.Contains("\n");
            var low = s.ToLowerInvariant();
            if (low == "true" || low == "false" || low == "null" || low == "yes" || low == "no" || low == "on" || low == "off") needQuote = true;
            long n; if (long.TryParse(s, out n)) needQuote = true;
            return needQuote ? Quote(s) : s;
        }
    }
}
