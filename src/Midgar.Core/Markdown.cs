using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Midgar.Core;

/// <summary>
/// A small, dependency-free Markdown → HTML renderer, identical in behaviour to the Arch version.
///
/// Safety model:
///  * all text is HTML-escaped — raw HTML in a chapter is shown, never rendered;
///  * link URLs are limited to http(s)/mailto/tel;
///  * images may only come from the local library (<c>img:&lt;id&gt;</c>) or inline <c>data:image/…</c>
///    URIs. Remote http(s) images are never loaded, so reading can't cause a network request.
/// </summary>
public static class Markdown
{
    /// <summary>Image id → URL for <c>&lt;img src&gt;</c> (or null when missing).</summary>
    public delegate string? ImageResolver(string imageId);

    /// <summary>A non-picture attachment (a PDF) rendered as a card that opens it.</summary>
    public sealed record EmbedCard(string? PreviewSrc, string Href, string Caption);

    /// <summary>Image id → a card if the attachment isn't a picture (e.g. a PDF), else null.</summary>
    public delegate EmbedCard? EmbedResolver(string imageId);

    private static readonly Regex Fence = new(@"^\s{0,3}(`{3,}|~{3,})([^`]*)$");
    private static readonly Regex Heading = new(@"^\s{0,3}(#{1,6})[ \t]+(.*?)(?:[ \t]+#+)?[ \t]*$");
    private static readonly Regex Hr = new(@"^\s{0,3}([-*_])(?:[ \t]*\1){2,}[ \t]*$");
    private static readonly Regex Quote = new(@"^\s{0,3}>");
    private static readonly Regex Item = new(@"^(\s*)([-*+]|\d{1,9}[.)])[ \t]+(.*)$");

    public static string Esc(string s) => s
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&#39;");

    public static string Render(string? md, ImageResolver? resolver = null, EmbedResolver? embeds = null)
    {
        var text = (md ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "");
        var lines = text.Split('\n')
            .Select(l => Regex.Replace(l, @"^\t+", m => new string(' ', 4 * m.Value.Length)))
            .ToList();
        return new Renderer(resolver, embeds).Blocks(lines);
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    // Regex.Match on these patterns must be anchored at the start, like Python's re.match.
    private static Match M(Regex re, string s)
    {
        var m = re.Match(s);
        return m.Success && m.Index == 0 ? m : Match.Empty;
    }

    private sealed class Renderer(ImageResolver? resolver, EmbedResolver? embeds)
    {
        private static bool IsBlockStart(string line, bool inParagraph)
        {
            if (M(Fence, line).Success || M(Heading, line).Success || M(Hr, line).Success || M(Quote, line).Success)
                return true;
            var m = M(Item, line);
            if (!m.Success) return false;
            var marker = m.Groups[2].Value;
            // Inside a paragraph only "1." may start a numbered list ("…back in\n1999. It was…" stays prose).
            return !inParagraph || !char.IsDigit(marker[0]) || int.Parse(marker[..^1], CultureInfo.InvariantCulture) == 1;
        }

        private static List<string> SplitRow(string line)
        {
            var s = line.Trim();
            if (s.StartsWith('|')) s = s[1..];
            if (s.EndsWith('|') && !s.EndsWith("\\|")) s = s[..^1];
            return s.Replace("\\|", "\u0001").Split('|').Select(c => c.Replace('\u0001', '|').Trim()).ToList();
        }

        public string Blocks(List<string> lines)
        {
            var output = new List<string>();
            int i = 0, n = lines.Count;
            while (i < n)
            {
                var line = lines[i];
                if (line.Trim().Length == 0) { i++; continue; }

                var m = M(Fence, line);
                if (m.Success)
                {
                    var ch = m.Groups[1].Value[0] == '`' ? "`" : "~";
                    var closer = new Regex(@"^\s{0,3}" + Regex.Escape(ch) + "{" + m.Groups[1].Value.Length + @",}\s*$");
                    var words = m.Groups[2].Value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var lang = Regex.Replace(words.Length > 0 ? words[0] : "", @"[^\w+-]", "");
                    var buf = new List<string>();
                    i++;
                    while (i < n && !M(closer, lines[i]).Success) buf.Add(lines[i++]);
                    i++;
                    var cls = lang.Length > 0 ? $" class=\"lang-{lang}\"" : "";
                    output.Add($"<pre><code{cls}>{Esc(string.Join("\n", buf))}</code></pre>");
                    continue;
                }

                m = M(Heading, line);
                if (m.Success)
                {
                    var lvl = m.Groups[1].Value.Length;
                    output.Add($"<h{lvl}>{Inline(m.Groups[2].Value)}</h{lvl}>");
                    i++;
                    continue;
                }

                if (M(Hr, line).Success) { output.Add("<hr>"); i++; continue; }

                if (M(Quote, line).Success)
                {
                    var buf = new List<string>();
                    while (i < n && M(Quote, lines[i]).Success)
                        buf.Add(Regex.Replace(lines[i++], @"^\s{0,3}>[ \t]?", ""));
                    output.Add($"<blockquote>{Blocks(buf)}</blockquote>");
                    continue;
                }

                if (line.Contains('|') && i + 1 < n && lines[i + 1].Contains('|') && lines[i + 1].Contains('-'))
                {
                    var head = SplitRow(line);
                    var sep = SplitRow(lines[i + 1]);
                    if (head.Count == sep.Count && sep.All(c => Regex.IsMatch(c, @"^:?-+:?$")))
                    {
                        var aligns = sep.Select(c =>
                            c.StartsWith(':') && c.EndsWith(':') ? "center" :
                            c.EndsWith(':') ? "right" :
                            c.StartsWith(':') ? "left" : "").ToList();
                        string Cell(string tag, string txt, string a) =>
                            $"<{tag}{(a.Length > 0 ? $" style=\"text-align:{a}\"" : "")}>{Inline(txt)}</{tag}>";
                        var rows = new List<List<string>>();
                        i += 2;
                        while (i < n && lines[i].Trim().Length > 0 && lines[i].Contains('|')) rows.Add(SplitRow(lines[i++]));
                        var thead = string.Concat(head.Select((c, k) => Cell("th", c, aligns[k])));
                        var tbody = string.Concat(rows.Select(r => "<tr>" + string.Concat(
                            Enumerable.Range(0, head.Count).Select(k => Cell("td", k < r.Count ? r[k] : "", aligns[k]))) + "</tr>"));
                        output.Add($"<div class=\"table-wrap\"><table><thead><tr>{thead}</tr></thead>" +
                                   $"<tbody>{tbody}</tbody></table></div>");
                        continue;
                    }
                }

                m = M(Item, line);
                if (m.Success)
                {
                    var baseIndent = m.Groups[1].Value.Length;
                    var ordered = char.IsDigit(m.Groups[2].Value[0]);
                    var start = ordered ? int.Parse(m.Groups[2].Value[..^1], CultureInfo.InvariantCulture) : 1;
                    bool SameList(Match lm) => lm.Success && lm.Groups[1].Value.Length == baseIndent &&
                                               char.IsDigit(lm.Groups[2].Value[0]) == ordered;
                    var items = new List<List<string>>();
                    var cur = new List<string>();
                    while (i < n)
                    {
                        var l = lines[i];
                        var lm = M(Item, l);
                        if (SameList(lm) && !M(Hr, l).Success)
                        {
                            cur = [lm.Groups[3].Value];
                            items.Add(cur);
                            i++;
                            continue;
                        }
                        if (l.Trim().Length == 0)
                        {
                            var j = i;
                            while (j < n && lines[j].Trim().Length == 0) j++;
                            if (j < n && (Indent(lines[j]) > baseIndent || SameList(M(Item, lines[j]))))
                            {
                                for (var k = i; k < j; k++) cur.Add("");
                                i = j;
                                continue;
                            }
                            break;
                        }
                        if (Indent(l) > baseIndent)
                        {
                            cur.Add(l[Math.Min(Indent(l), baseIndent + 2)..]);
                            i++;
                            continue;
                        }
                        if (!IsBlockStart(l, true)) { cur.Add(l.Trim()); i++; continue; }   // lazy continuation
                        break;
                    }
                    var tag = ordered ? "ol" : "ul";
                    var startAttr = ordered && start != 1 ? $" start=\"{start}\"" : "";
                    var firstP = new Regex(@"^<p>([\s\S]*?)</p>");
                    var lis = string.Concat(items.Select(it => "<li>" + firstP.Replace(Blocks(it), "$1", 1) + "</li>"));
                    output.Add($"<{tag}{startAttr}>{lis}</{tag}>");
                    continue;
                }

                var para = new List<string> { line.Trim() };
                i++;
                while (i < n && lines[i].Trim().Length > 0 && !IsBlockStart(lines[i], true)) para.Add(lines[i++].Trim());
                output.Add($"<p>{Inline(string.Join("\n", para))}</p>");
            }
            return string.Join("\n", output);
        }

        private string Inline(string raw)
        {
            var stash = new List<string>();
            string Hold(string html)
            {
                stash.Add(html);
                return $"\0{stash.Count - 1}\0";
            }

            var s = Regex.Replace(raw, @"(`+)([\s\S]*?[^`])\1(?!`)", m => Hold($"<code>{Esc(m.Groups[2].Value.Trim())}</code>"));
            s = Regex.Replace(s, @"\\([\\`*_{}\[\]()#+\-.!~|>])", m => Hold(Esc(m.Groups[1].Value)));
            s = FormatInline(Esc(s), Hold);
            var marker = new Regex(@"\0(\d+)\0");
            for (var guard = 0; guard < 10 && marker.IsMatch(s); guard++)
                s = marker.Replace(s, m => stash[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)]);
            return s.Replace("\n", "<br>\n");
        }

        private const string UrlRe = @"((?:[^()\s]|\([^()\s]*\))+)";
        private const string TitleRe = @"(?:\s+&quot;[\s\S]*?&quot;)?";

        private string FormatInline(string s, Func<string, string> hold)
        {
            s = Regex.Replace(s, @"!\[([^\]]*)\]\(\s*" + UrlRe + TitleRe + @"\s*\)",
                              m => hold(ImageHtml(m.Groups[1].Value, m.Groups[2].Value)));
            s = Regex.Replace(s, @"\[((?:[^\[\]]|\[[^\[\]]*\])+)\]\(\s*" + UrlRe + TitleRe + @"\s*\)",
                              m => hold(LinkHtml(FormatInline(m.Groups[1].Value, hold), m.Groups[2].Value)));
            s = Regex.Replace(s, @"&lt;((?:https?://|mailto:)\S*?)&gt;", m => hold(LinkHtml(m.Groups[1].Value, m.Groups[1].Value)));
            s = Regex.Replace(s, @"\*\*\*(?=\S)([\s\S]*?\S)\*\*\*", "<strong><em>$1</em></strong>");
            s = Regex.Replace(s, @"\*\*(?=\S)([\s\S]*?\S)\*\*", "<strong>$1</strong>");
            s = Regex.Replace(s, @"\*(?=\S)([\s\S]*?\S)\*", "<em>$1</em>");
            s = Regex.Replace(s, @"(^|[^\w])__(?=\S)([\s\S]*?\S)__(?!\w)", "$1<strong>$2</strong>");
            s = Regex.Replace(s, @"(^|[^\w])_(?=\S)([\s\S]*?\S)_(?!\w)", "$1<em>$2</em>");
            s = Regex.Replace(s, @"~~(?=\S)([\s\S]*?\S)~~", "<del>$1</del>");
            return s;
        }

        private static string? SafeUrl(string url, string kind)
        {
            if (url.Contains('\0')) return null;
            var clean = Regex.Replace(url, @"[\x00-\x20\x7f]", "");
            var m = Regex.Match(clean, @"^([a-z][a-z0-9+.\-]*):", RegexOptions.IgnoreCase);
            if (!m.Success) return kind == "link" ? url : null;
            var scheme = m.Groups[1].Value.ToLowerInvariant();
            if (kind == "link") return scheme is "http" or "https" or "mailto" or "tel" ? url : null;
            if (scheme == "img") return Regex.IsMatch(clean, @"^img:[a-z0-9]+$", RegexOptions.IgnoreCase) ? clean : null;
            if (scheme == "data")
                return Regex.IsMatch(clean, @"^data:image/(png|jpe?g|gif|webp);base64,[a-z0-9+/=]+$", RegexOptions.IgnoreCase)
                    ? clean : null;
            if (scheme is "http" or "https") return "remote";
            return null;
        }

        private string ImageHtml(string alt, string url)
        {
            var u = SafeUrl(url, "image");
            if (u == null) return alt;
            if (u == "remote")
                return "<span class=\"img-note\" title=\"Remote images are never loaded\">Remote image not loaded" +
                       (alt.Length > 0 ? ": " + alt : "") + "</span>";
            var stored = Regex.Match(u, @"^img:([a-z0-9]+)$", RegexOptions.IgnoreCase);
            if (stored.Success)
            {
                if (embeds?.Invoke(stored.Groups[1].Value) is { } card)   // a PDF: preview card that opens the viewer
                    return $"<a class=\"embed\" href=\"{Esc(card.Href)}\" title=\"Open\">" +
                           (card.PreviewSrc != null ? $"<img src=\"{card.PreviewSrc}\" alt=\"{alt}\">" : "") +
                           $"<span class=\"embed-caption\">{Esc(card.Caption)}</span></a>";
                var src = resolver?.Invoke(stored.Groups[1].Value);
                if (string.IsNullOrEmpty(src))
                    return "<span class=\"img-note\">Missing image" + (alt.Length > 0 ? ": " + alt : "") + "</span>";
                u = src;
            }
            return $"<img src=\"{u}\" alt=\"{alt}\">";
        }

        private static string LinkHtml(string labelHtml, string url)
        {
            var u = SafeUrl(url, "link");
            return u == null ? labelHtml : $"<a href=\"{u}\" title=\"{u}\">{labelHtml}</a>";
        }
    }
}
