namespace Midgar.Core;

/// <summary>Platform-independent picture helpers (format sniffing, extensions, data URIs).
/// Decoding and downscaling happen in the app, which uses the Windows imaging APIs.</summary>
public static class Images
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".bmp"];

    public static string? MimeFromName(string name) => System.IO.Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".bmp" => "image/bmp",
        _ => null,
    };

    /// <summary>Identify a picture from its first bytes; null if it isn't one we support.</summary>
    public static string? Sniff(ReadOnlySpan<byte> d)
    {
        if (d.Length >= 8 && d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G') return "image/png";
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d.Length >= 6 && d[0] == (byte)'G' && d[1] == (byte)'I' && d[2] == (byte)'F' && d[3] == (byte)'8') return "image/gif";
        if (d.Length >= 12 && d[0] == (byte)'R' && d[1] == (byte)'I' && d[2] == (byte)'F' && d[3] == (byte)'F' &&
            d[8] == (byte)'W' && d[9] == (byte)'E' && d[10] == (byte)'B' && d[11] == (byte)'P') return "image/webp";
        if (d.Length >= 2 && d[0] == (byte)'B' && d[1] == (byte)'M') return "image/bmp";
        var head = System.Text.Encoding.UTF8.GetString(d[..Math.Min(d.Length, 512)]).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
            (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
            return "image/svg+xml";
        return null;
    }

    public static string ExtensionFor(string mime) => mime switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        "image/svg+xml" => ".svg",
        "image/bmp" => ".bmp",
        Attachments.PdfMime => ".pdf",
        _ => ".bin",
    };

    public static string DataUri(string mime, byte[] data) => $"data:{mime};base64,{Convert.ToBase64String(data)}";

    /// <summary>Validation-only preparation (no resizing): accepts any sniffable picture as-is.</summary>
    public static (byte[] Data, string Mime) PassThrough(byte[] data, string name) =>
        (data, Sniff(data) ?? throw new InvalidDataException("not a supported picture"));
}
