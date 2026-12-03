using System.Text.RegularExpressions;

namespace Midgar.Core;

/// <summary>
/// Non-picture attachments (currently PDFs), handled exactly like the Arch and macOS apps.
///
/// PDFs are stored byte-for-byte in the library's <c>images</c> table and referenced from chapter text
/// like pictures — <c>![Title](img:&lt;id&gt;)</c> — so the library format is unchanged. A chapter whose
/// whole text is one PDF embed is a <em>PDF chapter</em> and opens in the PDF viewer; an embed inside
/// ordinary text shows as a preview card in the reader.
/// </summary>
public static partial class Attachments
{
    public const string PdfMime = "application/pdf";

    [GeneratedRegex(@"^\s*!\[[^\]\n]*\]\(img:([A-Za-z0-9]+)\)\s*$")]
    private static partial Regex EmbedRe();

    /// <summary>True if the data looks like a PDF (the header may follow a little junk, as readers allow).</summary>
    public static bool IsPdf(ReadOnlySpan<byte> data)
    {
        var head = data[..Math.Min(data.Length, 1024)];
        return head.IndexOf("%PDF-"u8) >= 0;
    }

    /// <summary>If the chapter text is exactly one embed, the attachment id (the caller checks it's a PDF).</summary>
    public static string? PdfChapterId(string? content)
    {
        var m = EmbedRe().Match(content ?? "");
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string Embed(string title, string attachmentId)
    {
        var safe = title.Replace('[', '(').Replace(']', ')').Replace('\n', ' ').Trim();
        return $"![{safe}](img:{attachmentId})";
    }

    public static string TitleFromFileName(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var t = Regex.Replace(stem, "[-_]+", " ").Trim();
        return t.Length == 0 ? "Untitled PDF" : t;
    }
}
