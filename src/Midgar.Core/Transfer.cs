using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Midgar.Core;

/// <summary>(data, file name) → (prepared data, mime). Throws for anything that isn't a picture.</summary>
public delegate (byte[] Data, string Mime) PrepareImage(byte[] data, string fileName);

public sealed class ImportResult
{
    public List<Chapter> Chapters { get; } = [];
    public int UnmatchedImages { get; set; }
    public List<string> Errors { get; } = [];
}

/// <summary>
/// Moving writing in and out of the library as plain Markdown. The zip layout is identical to the
/// Arch version: one folder per book with numbered chapter <c>.md</c> files (front matter
/// <c>title:</c> / <c>info: true</c>), an <c>images/</c> folder, the cover and a <c>book.json</c>.
/// </summary>
public static partial class Transfer
{
    public static readonly string[] MarkdownExtensions = [".md", ".markdown", ".mdown", ".txt"];

    public static bool IsMarkdown(string name) =>
        MarkdownExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Natural ("human") sort comparer: 2 before 10.</summary>
    public static int NaturalCompare(string a, string b)
    {
        var pa = Regex.Split(a, @"(\d+)");
        var pb = Regex.Split(b, @"(\d+)");
        for (var i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            int c;
            if (i % 2 == 1 && long.TryParse(pa[i], out var na) && long.TryParse(pb[i], out var nb))
                c = na.CompareTo(nb);
            else
                c = string.Compare(pa[i].ToLowerInvariant(), pb[i].ToLowerInvariant(), StringComparison.Ordinal);
            if (c != 0) return c;
        }
        return pa.Length.CompareTo(pb.Length);
    }

    private static readonly Comparer<string> Natural = Comparer<string>.Create(NaturalCompare);

    /// <summary>Split a Markdown file into (title, body, isInfo).</summary>
    public static (string Title, string Body, bool IsInfo) SplitMarkdownDoc(string text, string fileName)
    {
        var body = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        var title = "";
        var isInfo = false;
        var fm = Regex.Match(body, @"^---\n([\s\S]*?)\n---[ \t]*(?:\n|$)");
        if (fm.Success)
        {
            var t = Regex.Match(fm.Groups[1].Value, @"^title:[ \t]*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (t.Success)
            {
                var raw = t.Groups[1].Value.Trim();
                title = Regex.Replace(raw, @"^(['""])(.*)\1$", "$2");
                if (raw.StartsWith('"'))
                    try { title = JsonSerializer.Deserialize<string>(raw) ?? title; } catch (JsonException) { }
            }
            var info = Regex.Match(fm.Groups[1].Value, @"^info:[ \t]*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            isInfo = info.Success && info.Groups[1].Value.ToLowerInvariant() is "true" or "yes" or "1";
            body = body[(fm.Index + fm.Length)..];
        }
        var h1 = Regex.Match(body, @"^\s*#[ \t]+(.+?)(?:[ \t]+#+)?[ \t]*(?:\n|$)");
        if (h1.Success)
        {
            var heading = Regex.Replace(h1.Groups[1].Value.Trim(), "[*`]", "");
            if (title.Length == 0 || string.Equals(heading, title, StringComparison.OrdinalIgnoreCase))
            {
                if (title.Length == 0) title = heading;
                body = body[(h1.Index + h1.Length)..];   // shown separately — drop the duplicate heading
            }
        }
        if (title.Length == 0)
        {
            var dot = fileName.LastIndexOf('.');
            var stem = dot > 0 ? fileName[..dot] : fileName;
            title = Regex.Replace(stem, "[-_]+", " ").Trim();
            if (title.Length == 0) title = "Untitled Chapter";
        }
        return (title, body.TrimStart('\n'), isInfo);
    }

    /// <summary>Point <c>![](dir/pic.png)</c> at the imported image of the same name.</summary>
    public static (string Text, int Missing) RewriteImageRefs(string text, IReadOnlyDictionary<string, string> imageMap)
    {
        var missing = 0;
        var output = Regex.Replace(text, @"(!\[[^\]]*\]\(\s*)((?:[^()\s]|\([^()\s]*\))+)", m =>
        {
            var url = m.Groups[2].Value;
            if (Regex.IsMatch(url, "^(https?:|data:|img:)", RegexOptions.IgnoreCase)) return m.Value;
            var name = Regex.Split(url, "[?#]")[0];
            name = name[(name.LastIndexOf('/') + 1)..];
            try { name = Uri.UnescapeDataString(name); } catch (UriFormatException) { }
            if (imageMap.TryGetValue(name.ToLowerInvariant(), out var id)) return m.Groups[1].Value + "img:" + id;
            missing++;
            return m.Value;
        });
        return (output, missing);
    }

    public static ImportResult ImportMarkdown(Store store, string bookId, IEnumerable<(string Name, byte[] Data)> files,
                                              PrepareImage prepare)
    {
        var all = files.ToList();
        var md = all.Where(f => IsMarkdown(f.Name)).OrderBy(f => f.Name, Natural).ToList();
        var imgs = all.Where(f => Images.MimeFromName(f.Name) != null).ToList();
        // PDFs are recognised by content, so files other apps exported as "<id>.bin" still match.
        var pdfs = all.Where(f => !IsMarkdown(f.Name) && Images.MimeFromName(f.Name) == null && Attachments.IsPdf(f.Data)).ToList();
        var result = new ImportResult();
        if (md.Count == 0)
        {
            result.Errors.Add("Pick at least one Markdown file.");
            return result;
        }

        var map = new Dictionary<string, string>();
        var session = new HashSet<string>();
        foreach (var (name, data) in imgs)
        {
            try
            {
                var (blob, mime) = prepare(data, name);
                var id = store.AddImage(mime, blob);
                session.Add(id);
                map[System.IO.Path.GetFileName(name).ToLowerInvariant()] = id;
            }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                result.Errors.Add($"{System.IO.Path.GetFileName(name)}: {err.Message}");
            }
        }

        foreach (var (name, data) in pdfs)          // stored untouched — never re-encoded
        {
            var id = store.AddImage(Attachments.PdfMime, data);
            session.Add(id);
            map[System.IO.Path.GetFileName(name).ToLowerInvariant()] = id;
        }

        foreach (var (name, data) in md)
        {
            try
            {
                var text = new UTF8Encoding(false, false).GetString(data);
                var (title, body, isInfo) = SplitMarkdownDoc(text, System.IO.Path.GetFileName(name));
                var (rewritten, missing) = RewriteImageRefs(body, map);
                result.UnmatchedImages += missing;
                result.Chapters.Add(store.CreateChapter(bookId, title, rewritten, isInfo));
            }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                result.Errors.Add($"{System.IO.Path.GetFileName(name)}: {err.Message}");
            }
        }
        store.DiscardPending(session);   // anything not referenced by an imported chapter goes
        return result;
    }

    /// <summary>Add each PDF as its own chapter, keeping the file byte-for-byte. <paramref name="titleOf"/>
    /// may supply a title (e.g. from the PDF's metadata); otherwise the file name is used.</summary>
    public static ImportResult ImportPdfs(Store store, string bookId, IEnumerable<(string Name, byte[] Data)> files,
                                          Func<byte[], string, string?>? titleOf = null)
    {
        var result = new ImportResult();
        foreach (var (name, data) in files.OrderBy(f => f.Name, Natural))
        {
            var baseName = System.IO.Path.GetFileName(name);
            if (!Attachments.IsPdf(data))
            {
                result.Errors.Add($"{baseName}: not a PDF");
                continue;
            }
            var title = titleOf?.Invoke(data, baseName) ?? Attachments.TitleFromFileName(baseName);
            var id = store.AddImage(Attachments.PdfMime, data);
            result.Chapters.Add(store.CreateChapter(bookId, title, Attachments.Embed(title, id)));
        }
        return result;
    }

    // ── export ─────────────────────────────────────────────────
    public static string SafeName(string name, string fallback)
    {
        var cleaned = Regex.Replace(name, @"[\x00-\x1f<>:""/\\|?*]+", " ").Trim().Trim('.');
        cleaned = Regex.Replace(cleaned, @"\s+", " ");
        if (cleaned.Length > 80) cleaned = cleaned[..80];
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static string FrontMatter(Chapter ch)
    {
        var sb = new StringBuilder("---\n");
        sb.Append("title: ").Append(JsonSerializer.Serialize(ch.Title, JsonOpts)).Append('\n');
        if (ch.IsInfo) sb.Append("info: true\n");
        return sb.Append("---\n\n").ToString();
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private static void WriteEntry(ZipArchive zip, string path, byte[] data)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var s = entry.Open();
        s.Write(data);
    }

    private static void WriteBook(ZipArchive zip, Store store, Book book, string root)
    {
        var written = new Dictionary<string, string>();
        string? AddImage(string id)
        {
            if (written.TryGetValue(id, out var rel)) return rel;
            var img = store.GetImage(id);
            if (img == null) return null;
            rel = $"images/{id}{Images.ExtensionFor(img.Value.Mime)}";
            WriteEntry(zip, $"{root}/{rel}", img.Value.Data);
            written[id] = rel;
            return rel;
        }

        var meta = new JsonObject
        {
            ["title"] = book.Title,
            ["description"] = book.Description,
            ["cover"] = null,
        };
        if (book.CoverId != null && store.GetImage(book.CoverId) is { } cover)
        {
            var name = "cover" + Images.ExtensionFor(cover.Mime);
            meta["cover"] = name;
            WriteEntry(zip, $"{root}/{name}", cover.Data);
        }

        var chapters = store.ListChapters(book.Id);
        var width = Math.Max(2, chapters.Count.ToString(CultureInfo.InvariantCulture).Length);
        var list = new JsonArray();
        for (var n = 0; n < chapters.Count; n++)
        {
            var ch = chapters[n];
            var body = Store.ImgRef().Replace(ch.Content, m => AddImage(m.Groups[1].Value) ?? m.Value);
            var fname = $"{(n + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')} - {SafeName(ch.Title, "Chapter")}.md";
            WriteEntry(zip, $"{root}/{fname}", Encoding.UTF8.GetBytes(FrontMatter(ch) + body.TrimEnd('\n') + "\n"));
            list.Add(new JsonObject { ["file"] = fname, ["title"] = ch.Title, ["info"] = ch.IsInfo });
        }
        meta["chapters"] = list;
        WriteEntry(zip, $"{root}/book.json", Encoding.UTF8.GetBytes(meta.ToJsonString(JsonOpts) + "\n"));
    }

    /// <summary>Export the given books (default: all) to a zip at <paramref name="dest"/>. Returns the book count.</summary>
    public static int ExportZip(Store store, string dest, IReadOnlyCollection<string>? bookIds = null)
    {
        var books = store.ListBooks();
        if (bookIds != null) books = books.Where(b => bookIds.Contains(b.Id)).ToList();
        var tmp = dest + ".part";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var width = Math.Max(2, books.Count.ToString(CultureInfo.InvariantCulture).Length);
                for (var n = 0; n < books.Count; n++)
                {
                    var baseName = SafeName(books[n].Title, "Book");
                    var folder = books.Count == 1 ? baseName
                        : $"{(n + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')} - {baseName}";
                    while (!used.Add(folder)) folder += " (2)";
                    WriteBook(zip, store, books[n], folder);
                }
            }
            File.Move(tmp, dest, overwrite: true);
        }
        catch
        {
            File.Delete(tmp);
            throw;
        }
        return books.Count;
    }

    /// <summary>Re-create books from a zip made by <see cref="ExportZip"/> (always as new books).</summary>
    public static (List<Book> Books, ImportResult Result) ImportZip(Store store, string src, PrepareImage prepare)
    {
        var books = new List<Book>();
        var total = new ImportResult();
        using var zip = ZipFile.OpenRead(src);
        var names = zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => e.FullName.Replace('\\', '/')).ToList();
        byte[] Read(string name)
        {
            using var s = zip.GetEntry(name)!.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        var roots = names.Where(n => n.Split('/')[^1] == "book.json")
                         .Select(n => n.Contains('/') ? n[..n.LastIndexOf('/')] : "")
                         .Distinct().OrderBy(r => r, Natural).ToList();
        if (roots.Count == 0)
        {
            total.Errors.Add("That zip doesn't contain a Midgar export (no book.json found).");
            return (books, total);
        }

        foreach (var root in roots)
        {
            var prefix = root.Length > 0 ? root + "/" : "";
            JsonNode? meta;
            try { meta = JsonNode.Parse(Encoding.UTF8.GetString(Read(prefix + "book.json"))); }
            catch (JsonException err)
            {
                total.Errors.Add($"{(root.Length > 0 ? root : "book")}: unreadable book.json ({err.Message})");
                continue;
            }
            string? coverId = null;
            if (meta?["cover"]?.GetValue<string>() is { Length: > 0 } coverName && names.Contains(prefix + coverName))
            {
                try
                {
                    var (blob, mime) = prepare(Read(prefix + coverName), coverName);
                    coverId = store.AddImage(mime, blob);
                }
                catch (Exception err) when (err is not OutOfMemoryException) { }
            }
            var title = meta?["title"]?.GetValue<string>();
            var book = store.CreateBook(string.IsNullOrWhiteSpace(title) ? (root.Length > 0 ? root : "Imported Book") : title,
                                        meta?["description"]?.GetValue<string>() ?? "", coverId);

            var order = (meta?["chapters"] as JsonArray ?? [])
                .Select(c => c?["file"]?.GetValue<string>()).Where(f => f != null).Select(f => f!).ToList();
            var rank = order.Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i);
            var members = names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n != prefix + "book.json")
                               .Where(n => !RemoveImagesPrefix(n[prefix.Length..]).Contains('/')).ToList();
            var md = members.Where(IsMarkdown)
                            .OrderBy(n => rank.GetValueOrDefault(n[prefix.Length..], rank.Count))
                            .ThenBy(n => n, Natural).ToList();
            var imgs = members.Where(n => n[prefix.Length..].StartsWith("images/", StringComparison.Ordinal)).ToList();
            var payload = md.Select((n, i) => ($"{i:D6}-{System.IO.Path.GetFileName(n)}", Read(n)))
                            .Concat(imgs.Select(n => (System.IO.Path.GetFileName(n), Read(n)))).ToList();
            if (md.Count > 0)
            {
                var res = ImportMarkdown(store, book.Id, payload, prepare);
                total.Chapters.AddRange(res.Chapters);
                total.UnmatchedImages += res.UnmatchedImages;
                total.Errors.AddRange(res.Errors.Where(e => !e.StartsWith("Pick at least", StringComparison.Ordinal)));
            }
            books.Add(store.GetBook(book.Id)!);
        }
        return (books, total);
    }

    private static string RemoveImagesPrefix(string rel) =>
        rel.StartsWith("images/", StringComparison.Ordinal) ? rel["images/".Length..] : rel;
}
