using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Necropolis;

/// <summary>
/// Simplified Chinese display text for the Necropolis mod (server and LECE client).
/// The English line is the key; a translation may use "{0}" / "{1?}" placeholders. Lookup order:
/// exact line, case-folded line, "{N}" patterns (their values are translated too), then the parts of a joined
/// line. A line with no translation is returned unchanged. The tables are embedded into the assembly that
/// calls <see cref="Set"/>: nothing is read from disk or from another mod at runtime.
/// </summary>
public static class NecropolisText
{
    static readonly object Gate = new();
    static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    public const string English = "en";
    public const string Chinese = "zh-CN";

    static string _code = English;
    static bool _imguiIds;
    static string _chars = "";
    static Action<string>? _log;
    public static string Code { get { lock (Gate) return _code; } }
    public static bool On => Code == Chinese;
    /// <summary>Every non-ASCII character the active translation table uses (glyph warm-up on the client).</summary>
    public static string Chars { get { lock (Gate) return _chars; } }
    public static Action<string>? Log
    {
        get { lock (Gate) return _log; }
        set { lock (Gate) _log = value; }
    }

    sealed record Pat(Regex Re, string To, string Chunk, int Fixed, int MaxArg);
    static Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    static Dictionary<string, string> _folded = new(StringComparer.Ordinal);   // lower-cased keys: "Cap"-ed and UPPER-cased lines
    static List<Pat> _pats = [];
    static readonly Dictionary<string, string> _memo = new(StringComparer.Ordinal);
    static readonly HashSet<string> _missed = new(StringComparer.Ordinal);

    public static string Normalize(string? code) => code is "zh-CN" or "zh" or "zh_cn" or "zh_CN" ? Chinese : English;

    /// <summary>
    /// Select the translation table. <paramref name="imguiIds"/> keeps the ImGui <c>##id</c> suffix
    /// on client labels and is off for server-authored strings, where <c>##</c> is ordinary text.
    /// </summary>
    public static void Set(string? code, bool imguiIds = false)
    {
        Action<string>? log;
        string? message = null;
        lock (Gate)
        {
            code = Normalize(code);
            if (code == _code && imguiIds == _imguiIds) return;
            _code = code;
            _imguiIds = imguiIds;
            _memo.Clear(); _missed.Clear();
            _exact = new(StringComparer.Ordinal); _folded = new(StringComparer.Ordinal); _pats = []; _chars = "";
            if (code == English)
            {
                message = "language en";
            }
            else
            {
                int lines = Load("necropolis.zh-CN.tsv", out string? missing);
                message = missing ?? $"language {code}: {lines} lines, {_pats.Count} patterns, {_chars.Length} glyphs";
            }
            log = _log;
        }
        // The log sink belongs to the host mod context: never call it while Gate is held.
        if (message is not null) log?.Invoke(message);
    }

    static int Load(string file, out string? missing)
    {
        missing = null;
        var asm = typeof(NecropolisText).Assembly;
        using var s = asm.GetManifestResourceStream(file);
        if (s is null) { missing = $"language file {file} missing"; return 0; }
        using var r = new StreamReader(s, Encoding.UTF8);
        var chars = new HashSet<char>(_chars);
        int n = 0;
        for (string? l = r.ReadLine(); l is not null; l = r.ReadLine())
        {
            if (l.Length == 0 || l[0] == '#') continue;
            int tab = l.IndexOf('\t');
            if (tab <= 0) continue;   // comment lines have no tab
            string en = l[..tab].Replace("\\n", "\n"), to = l[(tab + 1)..].Replace("\\n", "\n");
            if (to.Length == 0) continue;
            n++;
            foreach (char c in to) if (c > 0x7F) chars.Add(c);
            if (Regex.IsMatch(en, @"\{\d+\??\}"))
            {
                var parts = Regex.Split(en, @"(\{\d+\??\})");   // "{1?}" = optional part that may be empty
                var re = new StringBuilder("^");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string chunk = "";
                int fixedLen = 0;
                int maxArg = 0;
                foreach (var p in parts)
                {
                    var ph = Regex.Match(p, @"^\{(?<index>\d+)(?<optional>\?)?\}$");
                    if (ph.Success)
                    {
                        string index = ph.Groups["index"].Value;
                        if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out int idx))
                            continue;
                        maxArg = Math.Max(maxArg, idx);
                        if (seen.Add(index))
                            re.Append("(?<a").Append(index).Append('>')
                              .Append(ph.Groups["optional"].Success ? ".*?)" : ".+?)");
                        else
                            // A placeholder may be repeated in the source line. Back-reference the
                            // first capture instead of declaring the same named group twice.
                            re.Append(@"\k<a").Append(index).Append('>');
                    }
                    else { re.Append(Regex.Escape(p)); fixedLen += p.Length; if (p.Trim().Length > chunk.Length) chunk = p.Trim(); }
                }
                re.Append('$');
                if (chunk.Length == 0) continue;   // a bare "{0}" would match anything
                _pats.Add(new Pat(
                    new Regex(re.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout),
                    to, chunk, fixedLen, maxArg));
                continue;
            }
            if (!_exact.ContainsKey(en)) _exact[en] = to;
            _folded.TryAdd(en.ToLowerInvariant(), to);
        }
        // More fixed text first: "Monsters deal {0}% increased damage" before "{0}% increased damage".
        _pats.Sort((a, b) => b.Fixed.CompareTo(a.Fixed));
        _chars = new string([.. chars]);
        return n;
    }

    public static string T(string? s)
    {
        string result;
        Action<string>? log;
        string? message = null;
        lock (Gate)
        {
            log = _log;
            result = Translate(s, ref log, ref message);
        }
        if (log is not null && message is not null) log(message);
        return result;
    }

    static string Translate(string? s, ref Action<string>? log, ref string? message)
    {
        if (s is null) return "";
        if (_code == English || s.Length == 0) return s;
        if (_memo.TryGetValue(s, out var hit)) return hit;
        if (_memo.Count > 40000) _memo.Clear();
        string res;
        int id = _imguiIds ? s.IndexOf("##", StringComparison.Ordinal) : -1;   // ImGui ids stay as they are
        if (id >= 0) res = (id > 0 ? Translate(s[..id], ref log, ref message) : "") + s[id..];
        else
        {
            res = Line(s, 0) ?? s;
            if (NeedsWords(res) && _missed.Count < 2000 && _missed.Add(s))
            {
                log = _log;
                message = $"lang miss{(ReferenceEquals(res, s) ? "" : " (part)")}: {s.Replace("\n", "\\n")}";
            }
        }
        _memo[s] = res;
        return res;
    }

    // English text left in a line (3+ Latin letters in a row) = not translated.
    static bool NeedsWords(string s)
    {
        int run = 0, roman = 0;
        foreach (char c in s)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') { run++; if (c is not ('I' or 'V' or 'X')) roman++; }
            else { if (run >= 3 && roman > 0) return true; run = roman = 0; }
        }
        return run >= 3 && roman > 0;
    }

    static string? Line(string s, int depth)
    {
        if (depth > 4) return null;
        int a = 0, b = s.Length;
        while (a < b && char.IsWhiteSpace(s[a])) a++;
        while (b > a && char.IsWhiteSpace(s[b - 1])) b--;
        if (a == b) return null;
        if (a > 0 || b < s.Length) return Core(s[a..b], depth) is { } t ? s[..a] + t + s[b..] : null;
        return Core(s, depth);
    }

    static string? Core(string s, int depth)
    {
        if (_exact.TryGetValue(s, out var t)) return t;
        bool capped = char.IsUpper(s[0]);
        if (_folded.TryGetValue(s.ToLowerInvariant(), out t))
            return capped && t.Length > 0 && char.IsLower(t[0]) ? Cap(t) : t;
        foreach (var p in _pats)
        {
            if (s.IndexOf(p.Chunk, StringComparison.OrdinalIgnoreCase) < 0) continue;
            Match m;
            try { m = p.Re.Match(s); }
            catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            // A value never spans a line break or a "label: value" join: that match is the wrong pattern.
            bool joined = false;
            for (int i = 0; i <= p.MaxArg && !joined; i++) { var g = m.Groups["a" + i]; joined = g.Success && (g.Value.Contains(": ") || g.Value.Contains('\n')); }
            if (joined) continue;
            var args = new object[p.MaxArg + 1];
            for (int i = 0; i <= p.MaxArg; i++)
            {
                var g = m.Groups["a" + i];
                args[i] = g.Success ? Arg(g.Value, depth) : "";
            }
            string r;
            try { r = string.Format(CultureInfo.InvariantCulture, p.To, args); } catch (FormatException) { continue; }
            return capped && r.Length > 0 && char.IsLower(r[0]) ? Cap(r) : r;
        }
        // A joined line: translate its parts.
        foreach (var sep in Seps)
        {
            if (s.IndexOf(sep, StringComparison.Ordinal) < 0) continue;
            var parts = s.Split(sep);
            bool any = false;
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length > 0 && Line(parts[i], depth + 1) is { } pt) { parts[i] = pt; any = true; }
            if (any) return string.Join(On ? CjkSep(sep) : sep, parts);
        }
        return null;
    }

    static readonly string[] Seps = ["\n", "  ·  ", " · ", " | ", "; ", ". ", ", ", ": ", " - ", " (", ")"];
    static string CjkSep(string sep) => sep switch { ", " => "，", "; " => "；", ": " => "：", ". " => "。", " (" => "（", ")" => "）", _ => sep };

    static string Arg(string v, int depth)
    {
        if (v.Length == 0 || !v.Any(char.IsLetter)) return v;
        return Line(v, depth + 1) ?? v;
    }

    public static string Cap(string t) => t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;
}
