using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Midgar.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Midgar;

/// <summary>Picture decoding, downscaling and thumbnails via the Windows imaging codecs.</summary>
internal static class ImageService
{
    private static async Task<InMemoryRandomAccessStream> ToStreamAsync(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(data);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        return stream;
    }

    private static async Task<byte[]> ToBytesAsync(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>
    /// Validate a picture and shrink large photos (longest side ≤ <paramref name="maxDim"/>).
    /// GIF and SVG are kept as-is. Whichever is smaller — original or re-encoded — is kept.
    /// Throws <see cref="InvalidDataException"/> for anything that isn't a decodable picture.
    /// </summary>
    public static async Task<(byte[] Data, string Mime)> PrepareAsync(byte[] data, string name, uint maxDim = 1600)
    {
        var mime = Images.Sniff(data);
        if (mime is "image/gif" or "image/svg+xml") return (data, mime);

        BitmapDecoder decoder;
        using var input = await ToStreamAsync(data);
        try
        {
            decoder = await BitmapDecoder.CreateAsync(input);
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            throw new InvalidDataException("not a supported picture", err);
        }

        var scale = Math.Min(1.0, (double)maxDim / Math.Max(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight));
        var reencode = mime is null or "image/bmp";   // clipboard bitmaps / BMP are always converted
        if (!reencode && scale >= 1.0 && data.Length < 800 * 1024) return (data, mime!);

        // Scaling is specified on the stored (un-rotated) frame; the output follows EXIF orientation.
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var rotated = decoder.OrientedPixelWidth != decoder.PixelWidth;
        var (outW, outH) = rotated ? (transform.ScaledHeight, transform.ScaledWidth) : (transform.ScaledWidth, transform.ScaledHeight);
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                                                     ExifOrientationMode.RespectExifOrientation,
                                                     ColorManagementMode.ColorManageToSRgb);
        var hasAlpha = mime is null or "image/png" or "image/webp" or "image/bmp";

        using var output = new InMemoryRandomAccessStream();
        var encoder = hasAlpha
            ? await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output)
            : await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, new BitmapPropertySet
            {
                { "ImageQuality", new BitmapTypedValue(0.86f, Windows.Foundation.PropertyType.Single) },
            });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, outW, outH, 96, 96,
                             pixels.DetachPixelData());
        await encoder.FlushAsync();
        var encoded = await ToBytesAsync(output);
        var outMime = hasAlpha ? "image/png" : "image/jpeg";
        if (reencode || encoded.Length < data.Length) return (encoded, outMime);
        return (data, mime!);
    }

    /// <summary>
    /// Prepare every picture among <paramref name="files"/> up front (asynchronously), returning a
    /// synchronous <see cref="PrepareImage"/> for <see cref="Transfer"/> that serves the results.
    /// </summary>
    public static async Task<PrepareImage> PrepareAllAsync(IEnumerable<(string Name, byte[] Data)> files)
    {
        var done = new Dictionary<string, (byte[], string)>(StringComparer.OrdinalIgnoreCase);
        var failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, data) in files.Where(f => Images.MimeFromName(f.Name) != null))
        {
            try { done[name] = await PrepareAsync(data, name); }
            catch (InvalidDataException err) { failed[name] = err.Message; }
        }
        return (data, name) => done.TryGetValue(name, out var r) ? r
            : throw new InvalidDataException(failed.GetValueOrDefault(name, "not a supported picture"));
    }

    /// <summary>A solid-colour PNG (used to seed the CI smoke test).</summary>
    public static async Task<byte[]> SolidPngAsync(int w, int h, byte r, byte g, byte b)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, px);
        await encoder.FlushAsync();
        return await ToBytesAsync(output);
    }

    private static readonly Dictionary<string, ImageSource> ThumbCache = [];

    /// <summary>A decoded, cached picture sized for on-screen covers.</summary>
    public static async Task<ImageSource?> ThumbnailAsync(Store store, string? imageId, int decodeWidth = 360)
    {
        if (imageId == null) return null;
        var key = $"{imageId}@{decodeWidth}";
        if (ThumbCache.TryGetValue(key, out var cached)) return cached;
        var img = store.GetImage(imageId);
        if (img == null) return null;
        using var stream = await ToStreamAsync(img.Value.Data);
        ImageSource source;
        try
        {
            if (img.Value.Mime == "image/svg+xml")
            {
                var svg = new SvgImageSource { RasterizePixelWidth = decodeWidth };
                await svg.SetSourceAsync(stream);
                source = svg;
            }
            else
            {
                var bmp = new BitmapImage { DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };
                await bmp.SetSourceAsync(stream);
                source = bmp;
            }
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            return null;
        }
        if (ThumbCache.Count > 200) ThumbCache.Clear();
        ThumbCache[key] = source;
        return source;
    }
}
