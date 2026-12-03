using System.IO.Compression;
using System.Security.Cryptography;
using Midgar.Core;
using Xunit;

namespace Midgar.Core.Tests;

public class PdfTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Store _s;
    private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.pdf"));

    public PdfTests() => _s = new Store(_dir.File("library.db"));
    public void Dispose() { _s.Dispose(); _dir.Dispose(); }

    private static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    [Fact]
    public void DetectionAndEmbed()
    {
        Assert.True(Attachments.IsPdf(Pdf));
        Assert.False(Attachments.IsPdf("\x89PNG...."u8));
        Assert.Equal("abc123", Attachments.PdfChapterId("  ![Atlas](img:abc123)\n"));
        Assert.Null(Attachments.PdfChapterId("Intro\n\n![Atlas](img:abc123)"));
        Assert.Equal("![A (draft) map](img:x1)", Attachments.Embed("A [draft]\nmap", "x1"));
        Assert.Equal("field notes 2024", Attachments.TitleFromFileName("field_notes-2024.pdf"));
    }

    [Fact]
    public void ImportPdfsKeepsBytesAndMakesChapters()
    {
        var b = _s.CreateBook("B");
        var res = Transfer.ImportPdfs(_s, b.Id, [("b.pdf", Pdf), ("a-atlas.pdf", Pdf), ("note.txt", "hi"u8.ToArray())],
                                      (data, name) => name == "b.pdf" ? "From metadata" : null);
        Assert.Equal(["a atlas", "From metadata"], res.Chapters.Select(c => c.Title));
        Assert.Single(res.Errors);
        var id = Attachments.PdfChapterId(res.Chapters[0].Content)!;
        var img = _s.GetImage(id)!.Value;
        Assert.Equal(Attachments.PdfMime, img.Mime);
        Assert.Equal(Hash(Pdf), Hash(img.Data));                     // byte-for-byte
        Assert.Equal((Attachments.PdfMime, (long)Pdf.Length), _s.ImageInfo(id));
        _s.GcImages();
        Assert.NotNull(_s.GetImage(id));
    }

    [Fact]
    public void PdfSurvivesExportAndImport()
    {
        var b = _s.CreateBook("Atlas");
        Transfer.ImportPdfs(_s, b.Id, [("atlas.pdf", Pdf)]);
        var zip = _dir.File("export.zip");
        Transfer.ExportZip(_s, zip);
        using (var z = ZipFile.OpenRead(zip))
        {
            var entry = Assert.Single(z.Entries, e => e.FullName.EndsWith(".pdf", StringComparison.Ordinal));
            using var ms = new MemoryStream();
            entry.Open().CopyTo(ms);
            Assert.Equal(Hash(Pdf), Hash(ms.ToArray()));
        }
        var (books, res) = Transfer.ImportZip(_s, zip, Images.PassThrough);
        var id = Attachments.PdfChapterId(_s.ListChapters(books[0].Id)[0].Content)!;
        Assert.Equal(Hash(Pdf), Hash(_s.GetImage(id)!.Value.Data));
        Assert.Equal(0, res.UnmatchedImages);
    }

    [Fact]
    public void PdfNamedBinIsMatchedByContent()
    {
        var b = _s.CreateBook("B");
        var res = Transfer.ImportMarkdown(_s, b.Id, [("01.md", "# Notes\n![Atlas](images/abc.bin)"u8.ToArray()), ("abc.bin", Pdf)],
                                          Images.PassThrough);
        Assert.Equal(0, res.UnmatchedImages);
        var id = Store.ImageRefs(res.Chapters[0].Content).Single();
        Assert.Equal(Attachments.PdfMime, _s.GetImage(id)!.Value.Mime);
    }

    [Fact]
    public void EmbedRendersAsCard()
    {
        var html = Markdown.Render("Text\n\n![Atlas](img:abc)", _ => "x",
                                   id => id == "abc" ? new Markdown.EmbedCard("https://p/1", "midgar-pdf:abc", "Atlas — open") : null);
        Assert.Contains("<a class=\"embed\" href=\"midgar-pdf:abc\" title=\"Open\"><img src=\"https://p/1\" alt=\"Atlas\">" +
                        "<span class=\"embed-caption\">Atlas — open</span></a>", html);
    }
}
