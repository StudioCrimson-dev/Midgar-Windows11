using System.IO.Compression;
using Midgar.Core;
using Xunit;

namespace Midgar.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "midgar-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

public class StoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Store _s;
    public StoreTests() => _s = new Store(_dir.File("data/library.db"));
    public void Dispose() { _s.Dispose(); _dir.Dispose(); }

    [Fact]
    public void BooksChaptersAndCounts()
    {
        var b = _s.CreateBook("  Dune ", "Sand");
        _s.CreateChapter(b.Id, "One", "text");
        _s.CreateChapter(b.Id, "Glossary", "words", isInfo: true);
        var got = _s.GetBook(b.Id)!;
        Assert.Equal(("Dune", 2, 1, 1), (got.Title, got.ChapterCount, got.InfoCount, got.RegularCount));
        _s.DeleteBook(b.Id);
        Assert.Empty(_s.ListBooks());
        Assert.Equal(0, _s.Stats().Chapters);   // cascade
    }

    [Fact]
    public void Reorder()
    {
        var a = _s.CreateBook("a"); var b = _s.CreateBook("b"); var c = _s.CreateBook("c");
        _s.ReorderBooks([c.Id, a.Id, b.Id]);
        Assert.Equal(["c", "a", "b"], _s.ListBooks().Select(x => x.Title));
        var ch = new[] { "x", "y", "z" }.Select(t => _s.CreateChapter(a.Id, t)).ToList();
        _s.ReorderChapters(a.Id, [ch[2].Id, ch[0].Id, ch[1].Id]);
        Assert.Equal(["z", "x", "y"], _s.ListChapters(a.Id).Select(x => x.Title));
    }

    [Fact]
    public void ImageGcRespectsPendingAndRefs()
    {
        var b = _s.CreateBook("B");
        var used = _s.AddImage("image/png", [1]);
        var orphan = _s.AddImage("image/png", [2]);
        _s.GcImages();
        Assert.NotNull(_s.GetImage(orphan));
        _s.CreateChapter(b.Id, "c", $"![x](img:{used})");
        _s.DiscardPending([orphan]);
        Assert.Null(_s.GetImage(orphan));
        Assert.NotNull(_s.GetImage(used));
    }

    [Fact]
    public void Search()
    {
        var b = _s.CreateBook("Atlas", "maps of the world");
        _s.CreateChapter(b.Id, "North", "The **glacier** was 100% blue");
        var hits = _s.Search("glacier");
        Assert.Equal("chapter", hits[0].Kind);
        Assert.Contains("glacier", hits[0].Snippet);
        Assert.NotNull(_s.Search("100%")[0].ChapterId);
        Assert.Empty(_s.Search("_"));
        Assert.Equal("book", _s.Search("maps")[0].Kind);
    }

    [Fact]
    public void BackupRestoreRoundtrip()
    {
        var b = _s.CreateBook("Keep me");
        _s.CreateChapter(b.Id, "c", "hello");
        var backup = _dir.File("b.midgar");
        _s.BackupTo(backup);
        _s.DeleteBook(b.Id);
        _s.CreateBook("Temp");
        var safety = _s.RestoreFrom(backup, _dir.File("safety"));
        Assert.Equal(["Keep me"], _s.ListBooks().Select(x => x.Title));
        Assert.True(File.Exists(safety));
        _s.CreateBook("after restore still writable");
        Assert.Equal(2, _s.ListBooks().Count);
    }

    [Fact]
    public void ValidateRejectsJunk()
    {
        var p = _dir.File("junk");
        File.WriteAllBytes(p, Enumerable.Repeat((byte)'x', 3000).ToArray());
        Assert.Throws<LibraryException>(() => Store.ValidateBackup(p));
    }

    [Fact]
    public void SnapshotRotation()
    {
        var d = _dir.File("snaps");
        Directory.CreateDirectory(d);
        for (var day = 1; day < 10; day++) File.WriteAllBytes(System.IO.Path.Combine(d, $"library-2020-01-0{day}.db"), []);
        _s.Snapshot(d, keep: 3);
        Assert.Equal(3, Directory.GetFiles(d, "library-*.db").Length);
    }
}

public class MarkdownTests
{
    [Fact]
    public void EscapesAndBlocksRemote()
    {
        var html = Markdown.Render("<script>alert(1)</script>\n\n![x](https://evil.example/p.png)\n\n[l](javascript:alert(1))");
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("evil.example", html);
        Assert.Contains("Remote image not loaded", html);
        Assert.DoesNotContain("href=\"javascript", html);
    }

    [Fact]
    public void Features()
    {
        var md = "# T\n\n- a\n  - b\n\n1. x\n2. y\n\n| a | b |\n|---|:-:|\n| 1 | 2 |\n\n```py\n<x>\n```\n\n> q\n\n**b** *i* ~~s~~ `c`";
        var html = Markdown.Render(md, _ => null);
        foreach (var frag in new[] { "<h1>T</h1>", "<ul><li>a\n<ul><li>b</li></ul></li></ul>", "<ol><li>x</li><li>y</li></ol>",
                                     "style=\"text-align:center\"", "<code class=\"lang-py\">&lt;x&gt;</code>", "<blockquote>",
                                     "<strong>b</strong>", "<em>i</em>", "<del>s</del>", "<code>c</code>" })
            Assert.Contains(frag, html);
        Assert.Contains("1999. It", Markdown.Render("back in\n1999. It was"));
    }

    [Fact]
    public void LocalImages()
    {
        var html = Markdown.Render("![cat](img:abc123)", _ => "data:image/png;base64,AAAA");
        Assert.Contains("<img src=\"data:image/png;base64,AAAA\" alt=\"cat\">", html);
    }

    /// <summary>The renderer must produce byte-identical HTML to the Arch (Python) app.</summary>
    [Fact]
    public void MatchesArchRenderer()
    {
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var md = File.ReadAllText(System.IO.Path.Combine(dir, "sample.md"));
        var expected = File.ReadAllText(System.IO.Path.Combine(dir, "sample.arch.html"));
        Assert.Equal(expected, Markdown.Render(md, id => id == "abc" ? "data:image/png;base64,QUJD" : null));
    }
}

public class TransferTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Store _s;
    public TransferTests() => _s = new Store(_dir.File("library.db"));
    public void Dispose() { _s.Dispose(); _dir.Dispose(); }

    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0];

    [Fact]
    public void SplitDoc()
    {
        Assert.Equal(("A: B", "body", true), Transfer.SplitMarkdownDoc("---\ntitle: \"A: B\"\ninfo: true\n---\n# A: B\nbody", "f.md"));
        var (t, b, _) = Transfer.SplitMarkdownDoc("# Head\ntext", "x.md");
        Assert.Equal(("Head", "text"), (t, b));
        Assert.Equal("my file name", Transfer.SplitMarkdownDoc("text", "my-file_name.md").Title);
    }

    [Fact]
    public void ImportExportRoundtrip()
    {
        var b = _s.CreateBook("Book/One", "desc");
        var files = new (string, byte[])[]
        {
            ("02-two.md", "# Two\n![p](pics/Cat.PNG)"u8.ToArray()), ("10-ten.md", "ten"u8.ToArray()),
            ("01-one.md", "one"u8.ToArray()), ("cat.png", Png), ("unused.png", Png),
        };
        var res = Transfer.ImportMarkdown(_s, b.Id, files, Images.PassThrough);
        Assert.Equal(["01 one", "Two", "10 ten"], res.Chapters.Select(c => c.Title));
        Assert.Equal(0, res.UnmatchedImages);
        Assert.Equal(1, _s.Stats().Images);
        var zip = _dir.File("export.zip");
        Assert.Equal(1, Transfer.ExportZip(_s, zip));
        using (var z = ZipFile.OpenRead(zip))
            Assert.Contains(z.Entries, e => e.FullName.StartsWith("Book One/images/", StringComparison.Ordinal));
        var (books, r2) = Transfer.ImportZip(_s, zip, Images.PassThrough);
        Assert.Equal(("Book/One", "desc"), (books[0].Title, books[0].Description));
        Assert.Equal(["01 one", "Two", "10 ten"], _s.ListChapters(books[0].Id).Select(c => c.Title));
        Assert.Contains("img:", _s.ListChapters(books[0].Id)[1].Content);
        Assert.Equal(0, r2.UnmatchedImages);
    }
}

/// <summary>Files produced by the Arch Linux app must open here unchanged.</summary>
public class ArchInteropTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static string Fixture(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void RestoresArchBackup()
    {
        using var s = new Store(_dir.File("library.db"));
        s.RestoreFrom(Fixture("from-arch.midgar"));
        var book = Assert.Single(s.ListBooks());
        Assert.Equal("Arch Book: «Ünïcode»", book.Title);
        Assert.Equal((1, 1), (book.RegularCount, book.InfoCount));
        Assert.NotNull(s.GetImage(book.CoverId!));
        var first = s.ListChapters(book.Id)[0];
        var id = Store.ImageRefs(first.Content).Single();
        Assert.Equal("image/png", s.GetImage(id)!.Value.Mime);
        Assert.Equal("1.2", s.GetSetting("reader.zoom"));
    }

    [Fact]
    public void ImportsArchExport()
    {
        using var s = new Store(_dir.File("library.db"));
        var (books, res) = Transfer.ImportZip(s, Fixture("from-arch.zip"), Images.PassThrough);
        Assert.Empty(res.Errors);
        Assert.Equal("Made on Linux", books[0].Description);
        Assert.NotNull(books[0].CoverId);
        var chapters = s.ListChapters(books[0].Id);
        Assert.Equal(["First", "Glossary"], chapters.Select(c => c.Title));
        Assert.True(chapters[1].IsInfo);
        Assert.Single(Store.ImageRefs(chapters[0].Content));
    }

    [Fact]
    public void BackupIsReadableByArch()
    {
        // Writes a backup for scripts/check_arch_interop.py to verify with the Python app.
        using var s = new Store(_dir.File("library.db"));
        var b = s.CreateBook("Made on Windows", "", s.AddImage("image/png", [0x89, (byte)'P', (byte)'N', (byte)'G']));
        s.CreateChapter(b.Id, "Hi", "Hello", isInfo: true);
        var outPath = Environment.GetEnvironmentVariable("MIDGAR_INTEROP_OUT");
        s.BackupTo(outPath ?? _dir.File("x.midgar"));
        Store.ValidateBackup(outPath ?? _dir.File("x.midgar"));
    }
}
