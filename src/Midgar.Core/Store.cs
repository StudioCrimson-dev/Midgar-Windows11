using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Midgar.Core;

/// <summary>A user-presentable storage error.</summary>
public sealed class LibraryException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record Book(string Id, string Title, string Description, string? CoverId, int Position,
                          double UpdatedAt, int ChapterCount = 0, int InfoCount = 0)
{
    public int RegularCount => ChapterCount - InfoCount;
}

public sealed record Chapter(string Id, string BookId, string Title, string Content, bool IsInfo,
                             int Position, double UpdatedAt);

public sealed record SearchHit(string Kind, string BookId, string BookTitle, string? ChapterId,
                               string Title, string Snippet);

public sealed record LibraryStats(int Books, int Chapters, int Images, long Bytes);

/// <summary>
/// SQLite-backed storage. The schema is identical to the Arch Linux (GTK) version of Midgar,
/// so a library file, a backup, or a Markdown export moves freely between the two apps.
///
/// Every change runs in a transaction on a WAL database with synchronous=FULL, so a crash or
/// power loss can never leave a half-written chapter behind.
/// Chapter text refers to pictures as <c>![alt](img:&lt;id&gt;)</c>; bytes live in <c>images</c>.
/// </summary>
public sealed partial class Store : IDisposable
{
    public const string AppMarker = "midgar";
    public const int SchemaVersion = 1;

    [GeneratedRegex(@"img:([A-Za-z0-9]+)")]
    public static partial Regex ImgRef();

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS meta (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS images (
            id         TEXT PRIMARY KEY,
            mime       TEXT NOT NULL,
            data       BLOB NOT NULL,
            created_at REAL NOT NULL
        );
        CREATE TABLE IF NOT EXISTS books (
            id          TEXT PRIMARY KEY,
            title       TEXT NOT NULL,
            description TEXT NOT NULL DEFAULT '',
            cover_id    TEXT,
            position    INTEGER NOT NULL,
            created_at  REAL NOT NULL,
            updated_at  REAL NOT NULL
        );
        CREATE TABLE IF NOT EXISTS chapters (
            id         TEXT PRIMARY KEY,
            book_id    TEXT NOT NULL REFERENCES books(id) ON DELETE CASCADE,
            title      TEXT NOT NULL,
            content    TEXT NOT NULL DEFAULT '',
            is_info    INTEGER NOT NULL DEFAULT 0,
            position   INTEGER NOT NULL,
            created_at REAL NOT NULL,
            updated_at REAL NOT NULL
        );
        CREATE INDEX IF NOT EXISTS chapters_by_book ON chapters(book_id, position);
        """;

    private SqliteConnection _conn;

    public string Path { get; }

    /// <summary>Images added during an open editor/dialog session not yet referenced by saved text.
    /// Garbage collection never deletes these.</summary>
    public HashSet<string> Pending { get; } = [];

    public Store(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            _conn = Open(Path, readOnly: false);
            Exec("PRAGMA journal_mode = WAL");
            Exec("PRAGMA synchronous = FULL");
            Migrate();
        }
        catch (SqliteException err)
        {
            throw new LibraryException($"Could not open the library at {Path}: {err.Message}", err);
        }
    }

    // ── plumbing ───────────────────────────────────────────────
    private static SqliteConnection Open(string path, bool readOnly)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            ForeignKeys = true,
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        return conn;
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    public static HashSet<string> ImageRefs(string? text) =>
        ImgRef().Matches(text ?? "").Select(m => m.Groups[1].Value).ToHashSet();

    private static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    private SqliteCommand Cmd(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private void Exec(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        return cmd.ExecuteScalar();
    }

    private void InTransaction(Action body)
    {
        using var tx = _conn.BeginTransaction(deferred: false);   // BEGIN IMMEDIATE
        body();
        tx.Commit();
    }

    private void Migrate()
    {
        Exec(Schema);
        InTransaction(() =>
        {
            var ver = Scalar("SELECT value FROM meta WHERE key='schema_version'") as string;
            if (ver != null && int.Parse(ver, CultureInfo.InvariantCulture) > SchemaVersion)
                throw new LibraryException("This library was created by a newer version of Midgar.");
            Exec("INSERT OR REPLACE INTO meta VALUES ('app', $v)", ("$v", AppMarker));
            Exec("INSERT OR REPLACE INTO meta VALUES ('schema_version', $v)",
                 ("$v", SchemaVersion.ToString(CultureInfo.InvariantCulture)));
        });
    }

    public void Dispose()
    {
        try { Exec("PRAGMA optimize"); } catch (SqliteException) { }
        _conn.Dispose();
    }

    // ── settings ───────────────────────────────────────────────
    public string? GetSetting(string key, string? fallback = null) =>
        Scalar("SELECT value FROM meta WHERE key=$k", ("$k", "pref." + key)) as string ?? fallback;

    public void SetSetting(string key, string value) =>
        InTransaction(() => Exec("INSERT OR REPLACE INTO meta VALUES ($k, $v)", ("$k", "pref." + key), ("$v", value)));

    // ── books ──────────────────────────────────────────────────
    private const string BookSelect = """
        SELECT b.id, b.title, b.description, b.cover_id, b.position, b.updated_at,
               (SELECT COUNT(*) FROM chapters c WHERE c.book_id = b.id) AS chapter_count,
               (SELECT COUNT(*) FROM chapters c WHERE c.book_id = b.id AND c.is_info) AS info_count
        FROM books b
        """;

    private static Book ReadBook(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
        r.GetInt32(4), r.GetDouble(5), r.GetInt32(6), r.GetInt32(7));

    public List<Book> ListBooks()
    {
        using var cmd = Cmd(BookSelect + " ORDER BY b.position, b.created_at");
        using var r = cmd.ExecuteReader();
        var list = new List<Book>();
        while (r.Read()) list.Add(ReadBook(r));
        return list;
    }

    public Book? GetBook(string id)
    {
        using var cmd = Cmd(BookSelect + " WHERE b.id = $id", ("$id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadBook(r) : null;
    }

    public Book CreateBook(string title, string description = "", string? coverId = null)
    {
        var id = NewId();
        var now = Now();
        InTransaction(() =>
        {
            var pos = Convert.ToInt64(Scalar("SELECT COALESCE(MAX(position), -1) + 1 FROM books"));
            Exec("INSERT INTO books VALUES ($id,$t,$d,$c,$p,$n,$n)", ("$id", id), ("$t", CleanTitle(title, "Untitled Book")),
                 ("$d", description.Trim()), ("$c", coverId), ("$p", pos), ("$n", now));
        });
        if (coverId != null) Pending.Remove(coverId);
        return GetBook(id)!;
    }

    public void UpdateBook(string id, string title, string description, string? coverId)
    {
        InTransaction(() => Exec("UPDATE books SET title=$t, description=$d, cover_id=$c, updated_at=$n WHERE id=$id",
            ("$t", CleanTitle(title, "Untitled Book")), ("$d", description.Trim()), ("$c", coverId),
            ("$n", Now()), ("$id", id)));
        if (coverId != null) Pending.Remove(coverId);
        GcImages();
    }

    public void DeleteBook(string id)
    {
        InTransaction(() => Exec("DELETE FROM books WHERE id=$id", ("$id", id)));
        GcImages();
    }

    public void ReorderBooks(IEnumerable<string> orderedIds)
    {
        var ids = orderedIds.ToList();
        InTransaction(() =>
        {
            for (var i = 0; i < ids.Count; i++)
                Exec("UPDATE books SET position=$p WHERE id=$id", ("$p", i), ("$id", ids[i]));
        });
    }

    private static string CleanTitle(string title, string fallback)
    {
        var t = title.Trim();
        return t.Length == 0 ? fallback : t;
    }

    // ── chapters ───────────────────────────────────────────────
    private const string ChapterSelect =
        "SELECT id, book_id, title, content, is_info, position, updated_at FROM chapters";

    private static Chapter ReadChapter(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4) != 0,
        r.GetInt32(5), r.GetDouble(6));

    public List<Chapter> ListChapters(string bookId)
    {
        using var cmd = Cmd(ChapterSelect + " WHERE book_id=$b ORDER BY position, created_at", ("$b", bookId));
        using var r = cmd.ExecuteReader();
        var list = new List<Chapter>();
        while (r.Read()) list.Add(ReadChapter(r));
        return list;
    }

    public Chapter? GetChapter(string id)
    {
        using var cmd = Cmd(ChapterSelect + " WHERE id=$id", ("$id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadChapter(r) : null;
    }

    public Chapter CreateChapter(string bookId, string title, string content = "", bool isInfo = false)
    {
        var id = NewId();
        var now = Now();
        InTransaction(() =>
        {
            var pos = Convert.ToInt64(Scalar("SELECT COALESCE(MAX(position), -1) + 1 FROM chapters WHERE book_id=$b",
                                             ("$b", bookId)));
            Exec("INSERT INTO chapters VALUES ($id,$b,$t,$c,$i,$p,$n,$n)", ("$id", id), ("$b", bookId),
                 ("$t", CleanTitle(title, "Untitled Chapter")), ("$c", content), ("$i", isInfo ? 1 : 0),
                 ("$p", pos), ("$n", now));
            Exec("UPDATE books SET updated_at=$n WHERE id=$b", ("$n", now), ("$b", bookId));
        });
        Pending.ExceptWith(ImageRefs(content));
        return GetChapter(id)!;
    }

    public void UpdateChapter(string id, string title, string content, bool isInfo)
    {
        var now = Now();
        InTransaction(() =>
        {
            Exec("UPDATE chapters SET title=$t, content=$c, is_info=$i, updated_at=$n WHERE id=$id",
                 ("$t", CleanTitle(title, "Untitled Chapter")), ("$c", content), ("$i", isInfo ? 1 : 0),
                 ("$n", now), ("$id", id));
            Exec("UPDATE books SET updated_at=$n WHERE id=(SELECT book_id FROM chapters WHERE id=$id)",
                 ("$n", now), ("$id", id));
        });
        Pending.ExceptWith(ImageRefs(content));
        GcImages();
    }

    public void DeleteChapter(string id)
    {
        InTransaction(() => Exec("DELETE FROM chapters WHERE id=$id", ("$id", id)));
        GcImages();
    }

    public void ReorderChapters(string bookId, IEnumerable<string> orderedIds)
    {
        var ids = orderedIds.ToList();
        InTransaction(() =>
        {
            for (var i = 0; i < ids.Count; i++)
                Exec("UPDATE chapters SET position=$p WHERE id=$id AND book_id=$b",
                     ("$p", i), ("$id", ids[i]), ("$b", bookId));
        });
    }

    // ── images ─────────────────────────────────────────────────
    public string AddImage(string mime, byte[] data)
    {
        var id = NewId();
        InTransaction(() => Exec("INSERT INTO images VALUES ($id,$m,$d,$n)",
                                 ("$id", id), ("$m", mime), ("$d", data), ("$n", Now())));
        Pending.Add(id);
        return id;
    }

    public (string Mime, byte[] Data)? GetImage(string id)
    {
        using var cmd = Cmd("SELECT mime, data FROM images WHERE id=$id", ("$id", id));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetString(0), (byte[])r.GetValue(1));
    }

    /// <summary>(mime, size in bytes) without loading the data — cheap enough for list rows.</summary>
    public (string Mime, long Size)? ImageInfo(string id)
    {
        using var cmd = Cmd("SELECT mime, length(data) FROM images WHERE id=$id", ("$id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetInt64(1)) : null;
    }

    /// <summary>Forget uploads from a finished/cancelled session and delete them if unused.</summary>
    public void DiscardPending(IEnumerable<string> ids)
    {
        Pending.ExceptWith(ids);
        GcImages();
    }

    /// <summary>Delete images no saved chapter or cover refers to. Returns the number removed.</summary>
    public int GcImages()
    {
        var keep = new HashSet<string>(Pending);
        using (var cmd = Cmd("SELECT content FROM chapters"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) keep.UnionWith(ImageRefs(r.GetString(0)));
        using (var cmd = Cmd("SELECT cover_id FROM books WHERE cover_id IS NOT NULL"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) keep.Add(r.GetString(0));
        var doomed = new List<string>();
        using (var cmd = Cmd("SELECT id FROM images"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                if (!keep.Contains(r.GetString(0))) doomed.Add(r.GetString(0));
        if (doomed.Count > 0)
            InTransaction(() => { foreach (var id in doomed) Exec("DELETE FROM images WHERE id=$id", ("$id", id)); });
        return doomed.Count;
    }

    // ── search ─────────────────────────────────────────────────
    private static string LikePattern(string q) =>
        "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    internal static string Plain(string md)
    {
        var s = Regex.Replace(md, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"(?m)^\s*(?:[-*+]|\d+[.)])\s+", "");
        s = Regex.Replace(s, @"(?m)^\s*\|?[\s:|-]*-{3,}[\s:|-]*$", "");
        s = Regex.Replace(s, @"[`*_~#>|]+", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    internal static string Snippet(string text, string query, int width = 120)
    {
        var plain = Plain(text);
        var idx = plain.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return plain.Length > width ? plain[..width] + "…" : plain;
        var start = Math.Max(0, idx - width / 3);
        var end = Math.Min(plain.Length, start + width);
        return (start > 0 ? "…" : "") + plain[start..end] + (end < plain.Length ? "…" : "");
    }

    public List<SearchHit> Search(string query, int limit = 100)
    {
        var q = query.Trim();
        var hits = new List<SearchHit>();
        if (q.Length == 0) return hits;
        var pat = LikePattern(q);
        using (var cmd = Cmd("SELECT id, title, description FROM books " +
                             "WHERE title LIKE $p ESCAPE '\\' OR description LIKE $p ESCAPE '\\' " +
                             "ORDER BY position LIMIT $l", ("$p", pat), ("$l", limit)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var desc = r.GetString(2);
                hits.Add(new SearchHit("book", r.GetString(0), r.GetString(1), null, r.GetString(1),
                                       desc.Length > 0 ? Snippet(desc, q) : ""));
            }
        using (var cmd = Cmd("SELECT c.id, c.title, c.content, b.id, b.title FROM chapters c " +
                             "JOIN books b ON b.id = c.book_id " +
                             "WHERE c.title LIKE $p ESCAPE '\\' OR c.content LIKE $p ESCAPE '\\' " +
                             "ORDER BY b.position, c.position LIMIT $l", ("$p", pat), ("$l", limit)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                hits.Add(new SearchHit("chapter", r.GetString(3), r.GetString(4), r.GetString(0),
                                       r.GetString(1), Snippet(r.GetString(2), q)));
        return hits;
    }

    // ── backup / restore ───────────────────────────────────────
    /// <summary>Write a consistent, self-contained copy of the library to <paramref name="dest"/>.</summary>
    public void BackupTo(string dest)
    {
        var tmp = dest + ".part";
        File.Delete(tmp);
        try
        {
            using (var outConn = Open(tmp, readOnly: false))
            {
                _conn.BackupDatabase(outConn);
                using var cmd = outConn.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode = DELETE";
                cmd.ExecuteNonQuery();
            }
            File.Move(tmp, dest, overwrite: true);
        }
        catch
        {
            File.Delete(tmp);
            throw;
        }
    }

    /// <summary>Throws <see cref="LibraryException"/> unless <paramref name="path"/> is an intact Midgar library.</summary>
    public static void ValidateBackup(string path)
    {
        if (!File.Exists(path)) throw new LibraryException("That file could not be opened.");
        SqliteConnection conn;
        try { conn = Open(path, readOnly: true); }
        catch (SqliteException err) { throw new LibraryException("That file could not be opened.", err); }
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key='app'";
            if (cmd.ExecuteScalar() as string != AppMarker)
                throw new LibraryException("That file is not a Midgar library backup.");
            cmd.CommandText = "SELECT value FROM meta WHERE key='schema_version'";
            if (cmd.ExecuteScalar() is not string ver || int.Parse(ver, CultureInfo.InvariantCulture) > SchemaVersion)
                throw new LibraryException("That backup was made by a newer version of Midgar.");
            cmd.CommandText = "PRAGMA integrity_check";
            if (cmd.ExecuteScalar() as string != "ok")
                throw new LibraryException("That backup is damaged and cannot be restored.");
        }
        catch (SqliteException err)
        {
            throw new LibraryException("That file is not a Midgar library backup.", err);
        }
        finally
        {
            conn.Dispose();
        }
    }

    /// <summary>Replace the whole library with the backup at <paramref name="src"/>. The current library is
    /// first saved to <paramref name="safetyDir"/> (if given); returns that safety copy's path.</summary>
    public string? RestoreFrom(string src, string? safetyDir = null)
    {
        ValidateBackup(src);
        string? safety = null;
        if (safetyDir != null)
        {
            Directory.CreateDirectory(safetyDir);
            safety = System.IO.Path.Combine(safetyDir, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            BackupTo(safety);
        }
        using (var source = Open(src, readOnly: true))
            source.BackupDatabase(_conn);       // atomic page-level copy into the live database
        Pending.Clear();
        Exec("PRAGMA journal_mode = WAL");
        Exec("PRAGMA foreign_keys = ON");
        Migrate();
        return safety;
    }

    /// <summary>Keep one automatic snapshot per day, pruning to the newest <paramref name="keep"/>.</summary>
    public string? Snapshot(string directory, int keep = 7)
    {
        Directory.CreateDirectory(directory);
        var today = System.IO.Path.Combine(directory,
            $"library-{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.db");
        string? made = null;
        if (!File.Exists(today))
        {
            BackupTo(today);
            made = today;
        }
        var snaps = Directory.GetFiles(directory, "library-????-??-??.db").Order(StringComparer.Ordinal).ToList();
        foreach (var old in snaps.Take(Math.Max(0, snaps.Count - keep)))
            try { File.Delete(old); } catch (IOException) { }
        return made;
    }

    public LibraryStats Stats() => new(
        Convert.ToInt32(Scalar("SELECT COUNT(*) FROM books")),
        Convert.ToInt32(Scalar("SELECT COUNT(*) FROM chapters")),
        Convert.ToInt32(Scalar("SELECT COUNT(*) FROM images")),
        File.Exists(Path) ? new FileInfo(Path).Length : 0);
}
