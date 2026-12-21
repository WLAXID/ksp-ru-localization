// RuLocRuntime — on-the-fly translator for KSP mods whose text is hard-coded.
// Replaces English strings with Russian ones at render time (IMGUI, TextMeshPro, UI.Text).
// Does not modify mod files. Dictionary: PluginData/ru-runtime.txt in this mod's folder (GameData/WLAXID_RuLocalization)
// (lines "english<TAB>russian", escapes \t \n \\). To disable, delete this DLL.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;

[assembly: AssemblyTitle("RuLocRuntime")]
[assembly: AssemblyVersion("1.1.8.0")]

namespace RuLocRuntime
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class RuLocAddon : MonoBehaviour
    {
        private float nextFlush;
        private float nextSweep;
        private float nextReload;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            try
            {
                Translator.Init();
                if (Translator.Enabled) Patcher.Apply();
                Sweeper.Init();
            }
            catch (Exception e)
            {
                Debug.LogError("[RuLoc] startup error: " + e);
            }
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            // обход надписей идёт порциями (не дольше ~1 мс за кадр), новый обход — не чаще раза в 3 с
            if (Sweeper.Busy) Sweeper.Step();
            else if (now >= nextSweep)
            {
                nextSweep = now + 3f;
                Sweeper.Run();
            }
            if (now >= nextReload)
            {
                nextReload = now + 5f;
                Translator.CheckReload();
            }
            if (now < nextFlush) return;
            nextFlush = now + 30f;
            Translator.Flush();
        }

        private void OnApplicationQuit()
        {
            Translator.Flush();
        }
    }

    public static class Translator
    {
        public static bool Enabled;
        private static readonly Dictionary<string, string> exact = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> templates = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> misses = new HashSet<string>(StringComparer.Ordinal);
        private static bool missesDirty;
        private static string dir;
        private static long hits;
        private static long lastReportedHits;
        private const int CacheLimit = 40000;
        private const int MissLimit = 20000;
        private const int MaxLen = 8000;
        private const int MaxMissLen = 600;
        private static DateTime dictTime;

        // Entries with "{*}": "Test Flight reliability for {*}" — the middle is translated separately.
        private struct WildEntry
        {
            public string Pre, Suf, RuPre, RuSuf;
        }
        private static readonly List<WildEntry> wild = new List<WildEntry>();

        // Complex entries: several "{*}", or "{*}" together with numbers "{0}" —
        // "Impact {*} at a speed of at least {0} m/s". Matched with a regular expression.
        private struct PatEntry
        {
            public Regex Rx;
            public string Pre, Ru;
        }
        private static readonly List<PatEntry> pats = new List<PatEntry>();

        private static bool TryAddPattern(string en, string ru)
        {
            var rx = new StringBuilder("^");
            string pre = null;
            int i = 0, lit = 0, holes = 0;
            while (i < en.Length)
            {
                bool star = string.CompareOrdinal(en, i, "{*}", 0, 3) == 0;
                bool num = !star && en[i] == '{' && i + 2 < en.Length && en[i + 1] >= '0' && en[i + 1] <= '9';
                if (!star && !num) { i++; continue; }
                int end = star ? i + 3 : en.IndexOf('}', i) + 1;
                if (end <= 0) return false;
                string piece = en.Substring(lit, i - lit);
                if (pre == null) pre = piece;
                rx.Append(Regex.Escape(piece));
                rx.Append(star ? "(.+?)" : "([-+]?[0-9]+(?:[.,][0-9]+)*)");
                holes++;
                i = end; lit = end;
            }
            if (holes < 2) return false;
            rx.Append(Regex.Escape(en.Substring(lit))).Append('$');
            PatEntry e;
            try { e.Rx = new Regex(rx.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline); }
            catch (Exception) { return false; }
            e.Pre = pre ?? "";
            e.Ru = ru;
            pats.Add(e);
            return true;
        }

        // Puts the captured pieces into the Russian entry in order: the k-th slot gets the k-th piece.
        private static string FillPattern(string ru, Match m, int depth)
        {
            var sb = new StringBuilder(ru.Length + 32);
            int i = 0, k = 1;
            while (i < ru.Length)
            {
                bool star = string.CompareOrdinal(ru, i, "{*}", 0, 3) == 0;
                bool num = !star && ru[i] == '{' && i + 2 < ru.Length && ru[i + 1] >= '0' && ru[i + 1] <= '9';
                if (!star && !num) { sb.Append(ru[i]); i++; continue; }
                int end = star ? i + 3 : ru.IndexOf('}', i) + 1;
                if (end <= 0) { sb.Append(ru, i, ru.Length - i); break; }
                string part = k < m.Groups.Count ? m.Groups[k].Value : "";
                k++;
                if (star)
                {
                    string c = part.Trim();
                    if (c.Length > 1 && HasLatin(c))
                    {
                        string t = Core(c, depth + 1);
                        if (t != null) part = part.Replace(c, t);
                        else NoteMiss(c);
                    }
                }
                sb.Append(part);
                i = end;
            }
            return sb.ToString();
        }

        // PluginData next to the Plugins folder this DLL was loaded from, whatever the mod folder is called
        private static string ModDir()
        {
            string loc = null;
            try { loc = typeof(RuLocAddon).Assembly.Location; } catch (Exception) { }
            if (!string.IsNullOrEmpty(loc))
            {
                string plugins = Path.GetDirectoryName(loc);
                string root = plugins != null ? Path.GetDirectoryName(plugins) : null;
                if (root != null) return Path.Combine(root, "PluginData");
            }
            return Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "GameData"), Path.Combine("WLAXID_RuLocalization", "PluginData"));
        }

        public static void Init()
        {
            dir = ModDir();
            string path = Path.Combine(dir, "ru-runtime.txt");
            if (!File.Exists(path))
            {
                Debug.Log("[RuLoc] dictionary not found: " + path);
                return;
            }
            exact.Clear();
            templates.Clear();
            wild.Clear();
            pats.Clear();
            cache.Clear();
            dictTime = File.GetLastWriteTimeUtc(path);
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == ';') continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string en = Unescape(line.Substring(0, tab)).Trim();
                string ru = Unescape(line.Substring(tab + 1)).Trim();
                if (en.Length == 0 || ru.Length == 0 || en == ru) continue;
                int star = en.IndexOf("{*}", StringComparison.Ordinal);
                if (star >= 0)
                {
                    int ruStar = ru.IndexOf("{*}", StringComparison.Ordinal);
                    if (ruStar < 0 || en.Length < 6) continue;
                    if (TryAddPattern(en, ru)) continue;
                    WildEntry w;
                    w.Pre = en.Substring(0, star);
                    w.Suf = en.Substring(star + 3);
                    w.RuPre = ru.Substring(0, ruStar);
                    w.RuSuf = ru.Substring(ruStar + 3);
                    wild.Add(w);
                    continue;
                }
                exact[en] = ru;
                if (en.IndexOf('{') >= 0)
                {
                    string key = PlaceholdersToMarks(en);
                    if (key != null) templates[key] = ru;
                }
                if (en[en.Length - 1] == ':' && ru[ru.Length - 1] == ':')
                {
                    string head = en.Substring(0, en.Length - 1).TrimEnd();
                    if (head.Length > 0 && !exact.ContainsKey(head))
                        exact[head] = ru.Substring(0, ru.Length - 1).TrimEnd();
                }
            }
            wild.Sort(delegate(WildEntry a, WildEntry b)
            {
                return (b.Pre.Length + b.Suf.Length).CompareTo(a.Pre.Length + a.Suf.Length);
            });
            Enabled = exact.Count > 0;
            Debug.Log("[RuLoc] dictionary: entries " + exact.Count + ", templates " + templates.Count +
                      ", composite " + wild.Count + ", complex " + pats.Count);
        }

        // The dictionary can be updated while the game runs: the file is reread when it changes.
        public static void CheckReload()
        {
            if (dir == null) return;
            try
            {
                string path = Path.Combine(dir, "ru-runtime.txt");
                if (!File.Exists(path)) return;
                if (File.GetLastWriteTimeUtc(path) == dictTime) return;
                Init();
                Debug.Log("[RuLoc] dictionary reloaded");
            }
            catch (Exception e)
            {
                Debug.Log("[RuLoc] failed to reload dictionary: " + e.Message);
            }
        }

        public static void Flush()
        {
            try
            {
                if (hits != lastReportedHits)
                {
                    Debug.Log("[RuLoc] replacements since start: " + hits + ", untranslated strings seen: " + misses.Count);
                    lastReportedHits = hits;
                }
                if (!missesDirty || dir == null) return;
                missesDirty = false;
                var list = new List<string>(misses);
                list.Sort(StringComparer.Ordinal);
                var sb = new StringBuilder();
                foreach (string m in list) sb.Append(Escape(m)).Append('\n');
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "untranslated.txt"), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Debug.Log("[RuLoc] failed to write the untranslated list: " + e.Message);
            }
        }

        // Main entry point: return the translation or the original string (the same reference).
        public static string Tr(string s)
        {
            if (s == null) return s;
            int n = s.Length;
            if (n < 2 || n > MaxLen) return s;
            if (!HasLatin(s)) return s;
            if (Patcher.InLcControls > 0 && Patcher.IsLcName(s)) return s;
            string r;
            if (cache.TryGetValue(s, out r)) return r;
            try
            {
                r = Compute(s);
            }
            catch (Exception)
            {
                r = s;
            }
            if (cache.Count >= CacheLimit) cache.Clear();
            cache[s] = r;
            if (!ReferenceEquals(r, s)) hits++;
            return r;
        }

        private static string Compute(string s)
        {
            int a = 0, b = s.Length;
            while (a < b && char.IsWhiteSpace(s[a])) a++;
            while (b > a && char.IsWhiteSpace(s[b - 1])) b--;
            if (b - a < 2) return s;
            string core = (a == 0 && b == s.Length) ? s : s.Substring(a, b - a);
            string t = Core(core, 0);
            if (t == null)
            {
                bool composite = core.IndexOf('\n') >= 0 || (core.IndexOf('<') >= 0 && core.IndexOf('>') > 0);
                if (composite) t = Pieces(core);       // pieces record their own misses
                else NoteMiss(core);
                if (t == null) return s;
            }
            if (a == 0 && b == s.Length) return t;
            return s.Substring(0, a) + t + s.Substring(b);
        }

        private static string Core(string core, int depth)
        {
            string r;
            if (exact.TryGetValue(core, out r)) return r;

            // trailing colon added by the UI: "Reach an altitude of at least 140 km:" (contract objectives)
            if (depth < 3 && core.Length > 3 && core[core.Length - 1] == ':')
            {
                string body = core.Substring(0, core.Length - 1).TrimEnd();
                if (body.Length > 1 && HasLatin(body))
                {
                    string bodyRu = Core(body, depth + 1);
                    if (bodyRu != null) return bodyRu + ":";
                }
            }

            // list item: "* Text", "- Text" (mod changelogs)
            if (depth < 3 && core.Length > 4 && (core[0] == '*' || core[0] == '-' || core[0] == '\u2022') && core[1] == ' ')
            {
                string rest = core.Substring(2).TrimStart();
                if (rest.Length > 2 && HasLatin(rest))
                {
                    string restRu = Core(rest, depth + 1);
                    if (restRu == null) return null;
                    return core.Substring(0, core.Length - rest.Length) + restRu;
                }
            }

            // <b>Text</b>, <color=#fff>Text</color>
            if (depth < 3 && core.Length > 6 && core[0] == '<' && core[core.Length - 1] == '>')
            {
                int open = core.IndexOf('>');
                int close = core.LastIndexOf('<');
                if (open > 0 && close > open + 1 && core[close + 1] == '/')
                {
                    string inner = core.Substring(open + 1, close - open - 1);
                    if (inner.IndexOf('<') < 0)
                    {
                        string ti = Core(inner.Trim(), depth + 1);
                        if (ti != null) return core.Substring(0, open + 1) + ti + core.Substring(close);
                    }
                }
            }

            // "Label: value"
            int colon = core.IndexOf(':');
            if (colon > 0 && colon < 64)
            {
                string head = core.Substring(0, colon).TrimEnd();
                string headRu;
                if (head.Length > 1 && exact.TryGetValue(head, out headRu))
                {
                    string tail = core.Substring(colon + 1);
                    string tailCore = tail.Trim();
                    if (tailCore.Length > 1 && depth < 3 && HasLatin(tailCore))
                    {
                        string tailRu = Core(tailCore, depth + 1);
                        if (tailRu != null) tail = tail.Replace(tailCore, tailRu);
                        else NoteMiss(tailCore);
                    }
                    return headRu + ":" + tail;
                }
                // the label is already Russian (translated by the game itself) and the value is English: "Причина: Below ignition speed"
                if (head.Length > 1 && depth < 3 && !HasLatin(head))
                {
                    string tail = core.Substring(colon + 1);
                    string tailCore = tail.Trim();
                    if (tailCore.Length > 2 && HasLatin(tailCore))
                    {
                        string tailRu = Core(tailCore, depth + 1);
                        if (tailRu != null) return core.Substring(0, colon + 1) + tail.Replace(tailCore, tailRu);
                    }
                }
            }

            // template with numbers: "Stage 2 of 5" via the entry "Stage {0} of {1}"
            if (templates.Count > 0 && HasDigit(core))
            {
                var nums = new List<string>(4);
                string key = NumbersToMarks(core, nums);
                string tpl;
                if (key != null && templates.TryGetValue(key, out tpl)) return FillTemplate(tpl, nums);
                // the config scanner folds "1-01" into two numbers without the dash — try that too
                if (core.IndexOf('-') > 0)
                {
                    nums.Clear();
                    key = NumbersToMarks(core, nums, true);
                    if (key != null && templates.TryGetValue(key, out tpl)) return FillTemplate(tpl, nums);
                }
            }

            // composite entry: "Test Flight reliability for {*}"
            if (depth < 3 && wild.Count > 0)
            {
                for (int i = 0; i < wild.Count; i++)
                {
                    WildEntry w = wild[i];
                    if (core.Length <= w.Pre.Length + w.Suf.Length) continue;
                    if (w.Pre.Length > 0 && !core.StartsWith(w.Pre, StringComparison.Ordinal)) continue;
                    if (w.Suf.Length > 0 && !core.EndsWith(w.Suf, StringComparison.Ordinal)) continue;
                    string mid = core.Substring(w.Pre.Length, core.Length - w.Pre.Length - w.Suf.Length);
                    string midCore = mid.Trim();
                    if (midCore.Length > 1 && HasLatin(midCore))
                    {
                        string midRu = Core(midCore, depth + 1);
                        if (midRu != null) mid = mid.Replace(midCore, midRu);
                        else NoteMiss(midCore);
                    }
                    return w.RuPre + mid + w.RuSuf;
                }
            }

            // complex entry: several slots
            if (depth < 3 && pats.Count > 0)
            {
                for (int i = 0; i < pats.Count; i++)
                {
                    PatEntry e = pats[i];
                    if (e.Pre.Length > 0 && !core.StartsWith(e.Pre, StringComparison.Ordinal)) continue;
                    Match m = e.Rx.Match(core);
                    if (m.Success) return FillPattern(e.Ru, m, depth);
                }
            }
            return null;
        }

        // A multi-line string or one with markup tags: translate piece by piece.
        private static string Pieces(string core)
        {
            if (core.IndexOf('\n') >= 0)
            {
                string[] lines = core.Split('\n');
                bool any = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string tl = Segment(lines[i]);
                    if (tl != null) { lines[i] = tl; any = true; }
                }
                return any ? string.Join("\n", lines) : null;
            }
            return Tags(core);
        }

        // One piece with surrounding whitespace; null — no translation (the miss is recorded).
        private static string Segment(string seg)
        {
            int a = 0, b = seg.Length;
            while (a < b && char.IsWhiteSpace(seg[a])) a++;
            while (b > a && char.IsWhiteSpace(seg[b - 1])) b--;
            if (b - a < 2) return null;
            string c = (a == 0 && b == seg.Length) ? seg : seg.Substring(a, b - a);
            if (!HasLatin(c)) return null;
            string t = Core(c, 1);
            if (t == null)
            {
                if (c.IndexOf('<') >= 0 && c.IndexOf('>') > 0) t = Tags(c);
                else NoteMiss(c);
            }
            if (t == null) return null;
            return seg.Substring(0, a) + t + seg.Substring(b);
        }

        // "<size=14><color=#fff>Text</color></size>More text": tags stay, the text between them is translated.
        private static string Tags(string core)
        {
            var sb = new StringBuilder(core.Length + 16);
            bool any = false;
            int i = 0, n = core.Length;
            while (i < n)
            {
                if (core[i] == '<')
                {
                    int j = core.IndexOf('>', i);
                    if (j < 0) { sb.Append(core, i, n - i); break; }
                    sb.Append(core, i, j - i + 1);
                    i = j + 1;
                    continue;
                }
                int k = core.IndexOf('<', i);
                if (k < 0) k = n;
                string run = core.Substring(i, k - i);
                int a = 0, b = run.Length;
                while (a < b && char.IsWhiteSpace(run[a])) a++;
                while (b > a && char.IsWhiteSpace(run[b - 1])) b--;
                string t = null;
                if (b - a >= 2)
                {
                    string c = run.Substring(a, b - a);
                    if (HasLatin(c))
                    {
                        t = Core(c, 1);
                        if (t == null) NoteMiss(c);
                    }
                }
                if (t != null) { sb.Append(run, 0, a).Append(t).Append(run, b, run.Length - b); any = true; }
                else sb.Append(run);
                i = k;
            }
            return any ? sb.ToString() : null;
        }

        private static void NoteMiss(string core)
        {
            if (misses.Count >= MissLimit) return;
            if (core.Length > 4 && (core[0] == '*' || core[0] == '-' || core[0] == '\u2022') && core[1] == ' ')
                core = core.Substring(2).TrimStart();          // list item — stored in the dictionary without the marker
            if (core.Length < 3 || core.Length > MaxMissLen) return;
            // the loading screen shows file paths and patch progress — that is not UI
            if (HighLogic.LoadedScene == GameScenes.LOADING || HighLogic.LoadedScene == GameScenes.LOADINGBUFFER) return;
            if (core.IndexOf('/') >= 0 && core.IndexOf(' ') < 0) return;
            int run = 0, best = 0;
            for (int i = 0; i < core.Length; i++)
            {
                char c = core[i];
                if (c >= 0x0400 && c <= 0x04FF) return;      // already contains Cyrillic
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) { run++; if (run > best) best = run; }
                else run = 0;
            }
            if (best < 3) return;
            // a localization key without translation (#autoLOC_123456, #LOC_Mod_Name) is recorded as is — it can be looked up by number
            bool rawKey = core[0] == '#' && core.IndexOf(' ') < 0;
            // a window template the game hasn't replaced with its own translation yet — not a miss
            if (rawKey)
            {
                try { if (KSP.Localization.Localizer.Tags.ContainsKey(core)) return; }
                catch (Exception) { return; }
            }
            string key = (!rawKey && HasDigit(core)) ? (NumbersToMarks(core, null) ?? core) : core;
            if (misses.Add(key)) missesDirty = true;
        }

        private static bool HasLatin(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) return true;
            }
            return false;
        }

        private static bool HasDigit(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= '0' && s[i] <= '9') return true;
            return false;
        }

        // "Stage 2 of 5.5" -> "Stage {#} of {#}", the numbers go to nums
        private static string NumbersToMarks(string s, List<string> nums)
        {
            return NumbersToMarks(s, nums, false);
        }

        private static string NumbersToMarks(string s, List<string> nums, bool signAfterDigit)
        {
            var sb = new StringBuilder(s.Length + 8);
            int i = 0, found = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (c >= '0' && c <= '9')
                {
                    int j = i;
                    while (j < s.Length)
                    {
                        char d = s[j];
                        if (d >= '0' && d <= '9') { j++; continue; }
                        if ((d == '.' || d == ',') && j + 1 < s.Length && s[j + 1] >= '0' && s[j + 1] <= '9') { j += 2; continue; }
                        break;
                    }
                    int start = i;
                    if (start > 0 && (s[start - 1] == '-' || s[start - 1] == '+') &&
                        (start < 2 || !(signAfterDigit ? char.IsLetter(s[start - 2]) : char.IsLetterOrDigit(s[start - 2]))))
                    {
                        start--;
                        sb.Length = sb.Length - 1;
                    }
                    if (nums != null) nums.Add(s.Substring(start, j - start));
                    sb.Append("{#}");
                    found++;
                    i = j;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }
            return found > 0 ? sb.ToString() : null;
        }

        // «Stage {0} of {1:F1}» -> «Stage {#} of {#}»
        private static string PlaceholdersToMarks(string s)
        {
            var sb = new StringBuilder(s.Length);
            int i = 0, found = 0;
            while (i < s.Length)
            {
                if (s[i] == '{' && i + 1 < s.Length && s[i + 1] >= '0' && s[i + 1] <= '9')
                {
                    int j = s.IndexOf('}', i);
                    if (j < 0) return null;
                    sb.Append("{#}");
                    found++;
                    i = j + 1;
                }
                else
                {
                    sb.Append(s[i]);
                    i++;
                }
            }
            return found > 0 ? sb.ToString() : null;
        }

        private static string FillTemplate(string tpl, List<string> nums)
        {
            var sb = new StringBuilder(tpl.Length + 16);
            int i = 0, k = 0;
            while (i < tpl.Length)
            {
                if (tpl[i] == '{' && i + 1 < tpl.Length && tpl[i + 1] >= '0' && tpl[i + 1] <= '9')
                {
                    int j = tpl.IndexOf('}', i);
                    if (j < 0) { sb.Append(tpl, i, tpl.Length - i); break; }
                    sb.Append(k < nums.Count ? nums[k] : "");
                    k++;
                    i = j + 1;
                }
                else
                {
                    sb.Append(tpl[i]);
                    i++;
                }
            }
            return sb.ToString();
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    sb.Append(n == 'n' ? '\n' : n == 't' ? '\t' : n);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static string Escape(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
        }

        // Label arrays (Toolbar, SelectionGrid): the translation is cached per array instance.
        private sealed class ArrayHolder
        {
            public string[] Source;
            public string[] Result;
        }

        private static readonly ConditionalWeakTable<string[], ArrayHolder> arrays =
            new ConditionalWeakTable<string[], ArrayHolder>();

        public static string[] TrArray(string[] src)
        {
            if (src == null || src.Length == 0) return src;
            ArrayHolder h;
            if (arrays.TryGetValue(src, out h) && h.Source.Length == src.Length)
            {
                bool same = true;
                for (int i = 0; i < src.Length; i++)
                    if (!ReferenceEquals(h.Source[i], src[i])) { same = false; break; }
                if (same) return h.Result;
                arrays.Remove(src);
            }
            var snapshot = (string[])src.Clone();
            string[] result = null;
            for (int i = 0; i < src.Length; i++)
            {
                string t = Tr(src[i]);
                if (!ReferenceEquals(t, src[i]))
                {
                    if (result == null) result = (string[])src.Clone();
                    result[i] = t;
                }
            }
            h = new ArrayHolder();
            h.Source = snapshot;
            h.Result = result ?? src;
            try { arrays.Add(src, h); } catch (ArgumentException) { }
            return h.Result;
        }
    }

    // Every few seconds scans the labels on screen: text baked into window templates
    // does not pass through the patched methods and would otherwise stay English.
    public static class Sweeper
    {
        private static Type tmpType, uiType, tmpInput, uiInput;
        private static PropertyInfo tmpText, uiText;
        private static bool ready, broken;
        private static readonly Dictionary<int, string> seen = new Dictionary<int, string>();

        public static void Init()
        {
            const BindingFlags inst = BindingFlags.Public | BindingFlags.Instance;
            tmpType = AccessTools.TypeByName("TMPro.TMP_Text");
            uiType = AccessTools.TypeByName("UnityEngine.UI.Text");
            tmpInput = AccessTools.TypeByName("TMPro.TMP_InputField");
            uiInput = AccessTools.TypeByName("UnityEngine.UI.InputField");
            if (tmpType != null) tmpText = tmpType.GetProperty("text", inst | BindingFlags.DeclaredOnly);
            if (uiType != null) uiText = uiType.GetProperty("text", inst | BindingFlags.DeclaredOnly);
            ready = true;
        }

        // Раньше весь обход шёл в одном кадре: в полёте, где цифры телеметрии меняются постоянно,
        // это давало рывок в десятки миллисекунд каждые 3 секунды. Теперь объекты собираются один раз,
        // а проверяются порциями по времени.
        private static readonly List<Component> queue = new List<Component>(4096);
        private static int qi;
        private static readonly System.Diagnostics.Stopwatch budget = new System.Diagnostics.Stopwatch();
        private const double BudgetMs = 1.0;
        public static bool Busy { get { return qi < queue.Count; } }

        public static void Run()
        {
            if (!ready || broken || !Translator.Enabled) return;
            if (HighLogic.LoadedScene == GameScenes.LOADING || HighLogic.LoadedScene == GameScenes.LOADINGBUFFER) return;
            try
            {
                if (seen.Count > 30000) seen.Clear();
                queue.Clear(); qi = 0;
                Collect(tmpType, tmpText);
                Collect(uiType, uiText);
                Step();
            }
            catch (Exception e)
            {
                broken = true; queue.Clear(); qi = 0;
                Debug.Log("[RuLoc] label scan disabled until restart: " + e.Message);
            }
        }

        private static void Collect(Type type, PropertyInfo prop)
        {
            if (type == null || prop == null) return;
            UnityEngine.Object[] all = UnityEngine.Object.FindObjectsOfType(type);
            for (int i = 0; i < all.Length; i++) { var c = all[i] as Component; if (c != null) queue.Add(c); }
        }

        public static void Step()
        {
            if (broken) { queue.Clear(); qi = 0; return; }
            budget.Reset(); budget.Start();
            try
            {
                while (qi < queue.Count)
                {
                    var c = queue[qi++];
                    if (c == null) continue;   // уничтожен, пока ждал очереди
                    bool isTmp = tmpType != null && tmpType.IsInstanceOfType(c);
                    One(c, isTmp ? tmpText : uiText, isTmp);
                    if ((qi & 15) == 0 && budget.Elapsed.TotalMilliseconds > BudgetMs) break;
                }
                if (qi >= queue.Count) { queue.Clear(); qi = 0; }
            }
            catch (Exception e)
            {
                broken = true; queue.Clear(); qi = 0;
                Debug.Log("[RuLoc] label scan disabled until restart: " + e.Message);
            }
        }

        private static void One(Component c, PropertyInfo prop, bool isTmp)
        {
            if (prop == null) return;
            string s = prop.GetValue(c, null) as string;
            if (string.IsNullOrEmpty(s)) return;
            int id = c.GetInstanceID();
            string last;
            if (seen.TryGetValue(id, out last) && ReferenceEquals(last, s)) return;
            seen[id] = s;
            string r = Translator.Tr(s);
            if (ReferenceEquals(r, s))
            {
                if (isTmp) Fit(c, s);
                return;
            }
            // leave what the player types alone
            if (tmpInput != null && c.GetComponentInParent(tmpInput) != null) return;
            if (uiInput != null && c.GetComponentInParent(uiInput) != null) return;
            prop.SetValue(c, r, null);
            seen[id] = prop.GetValue(c, null) as string;
            if (isTmp) Fit(c, seen[id]);
        }

        // Russian is longer than English: a label sized for "Add" or "SoundingPayload" clips
        // ("ОБАВИ") or wraps out of its row. If Russian text in a TextMeshPro label does not fit
        // its rectangle, let TMP shrink the font, down to 60 % of the original size.
        private static PropertyInfo pAuto, pSize, pMin, pMax, pWrap, pPrefW, pPrefH;
        private static bool fitBroken;

        private static void Fit(Component c, string s)
        {
            if (fitBroken || string.IsNullOrEmpty(s) || !HasCyrillic(s)) return;
            try
            {
                if (pAuto == null)
                {
                    const BindingFlags inst = BindingFlags.Public | BindingFlags.Instance;
                    pAuto = tmpType.GetProperty("enableAutoSizing", inst);
                    pSize = tmpType.GetProperty("fontSize", inst);
                    pMin = tmpType.GetProperty("fontSizeMin", inst);
                    pMax = tmpType.GetProperty("fontSizeMax", inst);
                    pWrap = tmpType.GetProperty("enableWordWrapping", inst);
                    pPrefW = tmpType.GetProperty("preferredWidth", inst);
                    pPrefH = tmpType.GetProperty("preferredHeight", inst);
                    if (pAuto == null || pSize == null || pMin == null || pMax == null || pWrap == null || pPrefW == null || pPrefH == null)
                    { fitBroken = true; Debug.Log("[RuLoc] label fitting unavailable: TMP properties not found"); return; }
                }
                if ((bool)pAuto.GetValue(c, null)) return;
                if (tmpInput != null && c.GetComponentInParent(tmpInput) != null) return;
                var rt = c.transform as RectTransform;
                if (rt == null) return;
                Rect rect = rt.rect;
                if (rect.width < 4f || rect.height < 4f) return;
                bool wrap = (bool)pWrap.GetValue(c, null);
                bool over = wrap ? (float)pPrefH.GetValue(c, null) > rect.height + 1f
                                 : (float)pPrefW.GetValue(c, null) > rect.width + 1f;
                if (!over) return;
                float size = (float)pSize.GetValue(c, null);
                if (size <= 0f) return;
                pMax.SetValue(c, size, null);
                pMin.SetValue(c, size * 0.6f, null);
                pAuto.SetValue(c, true, null);
            }
            catch (Exception e)
            {
                fitBroken = true;
                Debug.Log("[RuLoc] label fitting disabled: " + e.Message);
            }
        }

        private static bool HasCyrillic(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= '\u0400' && s[i] <= '\u04FF') return true;
            return false;
        }
    }

    public static class Patcher
    {
        public static void S0(ref string __0) { __0 = Translator.Tr(__0); }
        public static void S1(ref string __1) { __1 = Translator.Tr(__1); }
        public static void S2(ref string __2) { __2 = Translator.Tr(__2); }
        public static void S3(ref string __3) { __3 = Translator.Tr(__3); }
        public static void S4(ref string __4) { __4 = Translator.Tr(__4); }
        public static void A0(ref string[] __0) { __0 = Translator.TrArray(__0); }
        public static void A1(ref string[] __1) { __1 = Translator.TrArray(__1); }
        public static void A2(ref string[] __2) { __2 = Translator.TrArray(__2); }
        public static void A3(ref string[] __3) { __3 = Translator.TrArray(__3); }

        private static readonly string[] GuiNames =
        {
            "Label", "Box", "Button", "RepeatButton", "Toggle", "Window", "ModalWindow", "Toolbar", "SelectionGrid"
        };

        private static int patched, failed;

        public static void Apply()
        {
            var harmony = new Harmony("ru.sborka.rulocruntime");
            const BindingFlags pub = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (Type t in new[] { typeof(GUILayout), typeof(GUI) })
                foreach (MethodInfo m in t.GetMethods(pub))
                    if (Array.IndexOf(GuiNames, m.Name) >= 0) PatchStrings(harmony, m);

            foreach (ConstructorInfo c in typeof(GUIContent).GetConstructors())
                PatchStrings(harmony, c);
            // RP-1 and others build `new GUIContent()` and assign text/tooltip afterwards
            foreach (string prop in new[] { "text", "tooltip" })
            {
                MethodInfo setter = AccessTools.PropertySetter(typeof(GUIContent), prop);
                if (setter != null) PatchStrings(harmony, setter);
            }

            Type tmp = AccessTools.TypeByName("TMPro.TMP_Text");
            if (tmp != null)
            {
                MethodInfo setter = AccessTools.PropertySetter(tmp, "text");
                if (setter != null) PatchStrings(harmony, setter);
                foreach (MethodInfo m in tmp.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (m.Name == "SetText" && !m.IsGenericMethod) PatchFirstString(harmony, m);
            }
            Type uiText = AccessTools.TypeByName("UnityEngine.UI.Text");
            if (uiText != null)
            {
                MethodInfo setter = AccessTools.PropertySetter(uiText, "text");
                if (setter != null) PatchStrings(harmony, setter);
            }
            PatchRealFuelsSearch(harmony);
            PatchLcNames(harmony);
            Debug.Log("[RuLoc] patched methods: " + patched + ", failed: " + failed +
                      (tmp == null ? ", TMP_Text not found" : "") + (uiText == null ? ", UI.Text not found" : ""));
        }

        // Launch complex names are the player's own ("Light", "Heavy"): while RP-1 draws the LC switchers,
        // labels that are an LC name ("Light", "<<Light", "Light>>", "Light (17-23t)") stay as they are.
        public static int InLcControls;
        private static readonly HashSet<string> lcNames = new HashSet<string>(StringComparer.Ordinal);
        private static PropertyInfo scmInstance;
        private static FieldInfo scmActiveSC, scLaunchComplexes, lcName;

        private static void PatchLcNames(Harmony harmony)
        {
            Type gui = AccessTools.TypeByName("RP0.KCT_GUI");
            Type scm = AccessTools.TypeByName("RP0.SpaceCenterManagement");
            Type sc = AccessTools.TypeByName("RP0.LCSpaceCenter");
            Type lc = AccessTools.TypeByName("RP0.LaunchComplex");
            if (gui == null || scm == null || sc == null || lc == null) return;
            scmInstance = AccessTools.Property(scm, "Instance");
            scmActiveSC = AccessTools.Field(scm, "ActiveSC");
            scLaunchComplexes = AccessTools.Field(sc, "LaunchComplexes");
            lcName = AccessTools.Field(lc, "Name");
            if (scmInstance == null || scmActiveSC == null || scLaunchComplexes == null || lcName == null) return;
            const BindingFlags ps = BindingFlags.Public | BindingFlags.Static;
            var enter = new HarmonyMethod(typeof(Patcher).GetMethod("LcEnter", ps));
            var exit = new HarmonyMethod(typeof(Patcher).GetMethod("LcExit", ps));
            foreach (string name in new[] { "RenderEngineersSection", "RenderEditorLaunchComplexControls" })
            {
                try
                {
                    MethodInfo m = AccessTools.Method(gui, name);
                    if (m == null) continue;
                    harmony.Patch(m, enter, null, null, exit);
                    patched++;
                }
                catch (Exception e)
                {
                    failed++;
                    Debug.Log("[RuLoc] failed to patch KCT_GUI." + name + ": " + e.Message);
                }
            }
        }

        public static void LcEnter()
        {
            InLcControls++;
            try
            {
                lcNames.Clear();
                object inst = scmInstance.GetValue(null, null);
                object activeSC = inst != null ? scmActiveSC.GetValue(inst) : null;
                var list = activeSC != null ? scLaunchComplexes.GetValue(activeSC) as System.Collections.IEnumerable : null;
                if (list == null) return;
                foreach (object o in list)
                {
                    string n = o != null ? lcName.GetValue(o) as string : null;
                    if (!string.IsNullOrEmpty(n)) lcNames.Add(n.Trim());
                }
            }
            catch (Exception) { }
        }

        public static void LcExit() { if (InLcControls > 0) InLcControls--; }

        public static bool IsLcName(string s)
        {
            if (lcNames.Count == 0) return false;
            string t = s.Trim();
            if (t.StartsWith("<<", StringComparison.Ordinal)) t = t.Substring(2).TrimStart();
            if (t.EndsWith(">>", StringComparison.Ordinal)) t = t.Substring(0, t.Length - 2).TrimEnd();
            foreach (string n in lcNames)
                if (t == n || (t.StartsWith(n + " (", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal))) return true;
            return false;
        }

        // Real Fuels tank window filters resources by the internal name only (t.name.Contains(q)),
        // so a Russian query found nothing. The filter lambda also gets to match the translated name.
        private static FieldInfo rfQuery;
        private static MemberInfo rfName, rfMax, rfCanHave;

        private static void PatchRealFuelsSearch(Harmony harmony)
        {
            Type win = AccessTools.TypeByName("RealFuels.Tanks.RealFuelsWindow");
            if (win == null) return;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (Type nt in win.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            {
                FieldInfo q = nt.GetField("q", all);
                if (q == null || q.FieldType != typeof(string)) continue;
                foreach (MethodInfo m in nt.GetMethods(all))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    if (!m.Name.StartsWith("<DrawAvailableList>", StringComparison.Ordinal) || m.ReturnType != typeof(bool) || ps.Length != 1) continue;
                    Type tank = ps[0].ParameterType;
                    rfName = Member(tank, "name");
                    rfMax = Member(tank, "maxAmount");
                    rfCanHave = Member(tank, "canHave");
                    if (rfName == null || rfMax == null || rfCanHave == null) return;
                    rfQuery = q;
                    try
                    {
                        harmony.Patch(m, null, new HarmonyMethod(typeof(Patcher).GetMethod("RfSearch", BindingFlags.Public | BindingFlags.Static)));
                        patched++;
                    }
                    catch (Exception e)
                    {
                        failed++;
                        Debug.Log("[RuLoc] failed to patch Real Fuels search: " + e.Message);
                    }
                    return;
                }
            }
        }

        private static MemberInfo Member(Type t, string name)
        {
            return (MemberInfo)AccessTools.Field(t, name) ?? AccessTools.Property(t, name);
        }

        private static object Get(MemberInfo m, object o)
        {
            FieldInfo f = m as FieldInfo;
            return f != null ? f.GetValue(o) : ((PropertyInfo)m).GetValue(o, null);
        }

        private static string Norm(string s) { return s.ToLowerInvariant().Replace('ё', 'е'); }

        public static void RfSearch(object __instance, object __0, ref bool __result)
        {
            if (__result || __0 == null) return;
            try
            {
                string q = rfQuery.GetValue(__instance) as string;
                if (string.IsNullOrEmpty(q)) return;
                if (Convert.ToDouble(Get(rfMax, __0)) > 0d || !(bool)Get(rfCanHave, __0)) return;
                string name = Get(rfName, __0) as string;
                if (string.IsNullOrEmpty(name)) return;
                string ru = Translator.Tr(name);
                if (ru == null || ReferenceEquals(ru, name)) return;
                __result = Norm(ru).Contains(Norm(q));
            }
            catch (Exception) { }
        }

        private static void PatchFirstString(Harmony harmony, MethodBase m)
        {
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length > 0 && ps[0].ParameterType == typeof(string)) PatchParam(harmony, m, "S0");
        }

        private static void PatchStrings(Harmony harmony, MethodBase m)
        {
            ParameterInfo[] ps = m.GetParameters();
            for (int i = 0; i < ps.Length; i++)
            {
                if (ps[i].ParameterType == typeof(string)) PatchParam(harmony, m, "S" + i);
                else if (ps[i].ParameterType == typeof(string[])) PatchParam(harmony, m, "A" + i);
            }
        }

        private static void PatchParam(Harmony harmony, MethodBase m, string prefixName)
        {
            MethodInfo prefix = typeof(Patcher).GetMethod(prefixName, BindingFlags.Public | BindingFlags.Static);
            if (prefix == null) return;
            try
            {
                harmony.Patch(m, new HarmonyMethod(prefix));
                patched++;
            }
            catch (Exception e)
            {
                failed++;
                Debug.Log("[RuLoc] failed to patch " + m.DeclaringType.Name + "." + m.Name + ": " + e.Message);
            }
        }
    }
}
