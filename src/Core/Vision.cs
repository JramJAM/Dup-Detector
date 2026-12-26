using System.Buffers.Binary;
using SkiaSharp;

namespace DupDetector.Core;

internal enum VisualVerdict { Different, Review, Strong }

internal sealed record Fingerprint(PictureInfo Info, byte[] Cells)
{
    internal int Red { get; } = Mean(Cells, 0);
    internal int Green { get; } = Mean(Cells, 1);
    internal int Blue { get; } = Mean(Cells, 2);
    internal int Alpha { get; } = Mean(Cells, 3);
    internal double Aspect => (double)Info.Width / Info.Height;

    private static int Mean(byte[] cells, int channel)
    {
        int sum = 0;
        for (int i = channel; i < cells.Length; i += 4) sum += cells[i];
        return (sum + 32) / 64;
    }
}

public static partial class Engine
{
    public static byte[] PreviewPng(Stream stream, CancellationToken token, int maxEdge = 256)
    {
        if (maxEdge is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        using var image = Vision.Decode(stream, token, out _, out _, preview: true);
        double scale = Math.Min(1, (double)maxEdge / Math.Max(image.Width, image.Height));
        using var thumbnail = image.Resize(new SKSizeI(Math.Max(1, (int)Math.Round(image.Width * scale)),
            Math.Max(1, (int)Math.Round(image.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear))
            ?? throw new InvalidDataException("Could not create a preview.");
        token.ThrowIfCancellationRequested();
        using var data = thumbnail.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("Could not encode a preview.");
        return data.ToArray();
    }
}

internal static class Vision
{
    // Decode from private memory. In particular, never hand the caller's pinned file
    // stream to a native codec which could close it or call back during cancellation.
    internal static SKBitmap Decode(Stream stream, CancellationToken token, out string format,
        out bool lossless, bool preview = false)
    {
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        var length = stream.Length;
        if (length is < 12 or > 96 * 1024 * 1024) throw new InvalidDataException("Image size outside visual limits.");
        using var data = SKData.Create((int)length);
        var buffer = data.Span;
        while (!buffer.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(buffer.Length, 128 * 1024);
            stream.ReadExactly(buffer[..count]);
            buffer = buffer[count..];
        }
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Unsupported or damaged picture.");
        format = codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => "JPEG",
            SKEncodedImageFormat.Png => "PNG",
            SKEncodedImageFormat.Webp => "WEBP",
            SKEncodedImageFormat.Bmp => "BMP",
            SKEncodedImageFormat.Gif => "GIF",
            _ when preview => "PREVIEW",
            _ => throw new InvalidDataException("Unsupported visual format.")
        };
        int w = codec.Info.Width, h = codec.Info.Height;
        if (w is <= 0 or > 32768 || h is <= 0 or > 32768 || (long)w * h > 40_000_000)
            throw new InvalidDataException("Picture dimensions outside visual limits.");
        lossless = format is "PNG" or "BMP" or "GIF";
        var origin = codec.EncodedOrigin;
        if (format is "PNG" or "WEBP")
            lossless = CheckChunks(data.AsSpan(), format == "PNG", preview, ref origin, token);
        // MPF can carry additional photos or an HDR gain map. A motion photo
        // may have an entire movie appended after the JPEG end marker.
        if (!preview && format == "JPEG" &&
            (!data.AsSpan().EndsWith<byte>([0xff, 0xd9]) || data.AsSpan().IndexOf("MPF\0"u8) >= 0))
            throw new InvalidDataException("Incomplete or multi-image JPEG. Use exact matching.");
        if (!preview && codec.FrameCount > 1) throw new InvalidDataException("Animated pictures need exact matching.");
        using var color = SKColorSpace.CreateSrgb();
        var bitmap = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul, color);
        try
        {
            token.ThrowIfCancellationRequested();
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("Incomplete or damaged picture.");
            token.ThrowIfCancellationRequested();
            if (origin == SKEncodedOrigin.TopLeft) return bitmap;
            var result = Orient(bitmap, origin);
            bitmap.Dispose();
            return result;
        }
        catch { bitmap.Dispose(); throw; }
    }

    // Some backends decode APNG as an ordinary still PNG. Check the container
    // itself, and identify WebP's actual compression even in extended files.
    private static bool CheckChunks(ReadOnlySpan<byte> bytes, bool png, bool preview,
        ref SKEncodedOrigin origin, CancellationToken token)
    {
        bool lossless = png;
        bytes = bytes[(png ? 8 : 12)..];
        while (bytes.Length >= 8)
        {
            token.ThrowIfCancellationRequested();
            var name = png ? bytes[4..8] : bytes[..4];
            var size = png ? BinaryPrimitives.ReadUInt32BigEndian(bytes) :
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
            if (!preview && (name.SequenceEqual("acTL"u8) || name.SequenceEqual("ANIM"u8) || name.SequenceEqual("ANMF"u8)))
                throw new InvalidDataException("Animated pictures need exact matching.");
            long total = (long)size + (png ? 12 : 8 + (size & 1));
            if (total > bytes.Length) throw new InvalidDataException("Truncated picture.");
            if (name.SequenceEqual("eXIf"u8) || name.SequenceEqual("EXIF"u8))
                origin = ReadOrientation(bytes.Slice(8, (int)size), origin);
            if (!png && name.SequenceEqual("VP8L"u8)) lossless = true;
            if (png && name.SequenceEqual("IEND"u8)) return true;
            bytes = bytes[(int)total..];
        }
        if (png || !bytes.IsEmpty) throw new InvalidDataException("Incomplete picture.");
        return lossless;
    }

    // Not every backend reads PNG or WebP EXIF. Orientation is a single
    // SHORT stored directly in the first TIFF directory. Ignore thumbnails.
    private static SKEncodedOrigin ReadOrientation(ReadOnlySpan<byte> bytes, SKEncodedOrigin fallback)
    {
        if (bytes.StartsWith("Exif\0\0"u8)) bytes = bytes[6..];
        bool little = bytes.StartsWith("II*\0"u8);
        if (bytes.Length < 8 || (!little && !bytes.StartsWith("MM\0*"u8))) return fallback;
        ushort Short(ReadOnlySpan<byte> p) => little ? BinaryPrimitives.ReadUInt16LittleEndian(p)
            : BinaryPrimitives.ReadUInt16BigEndian(p);
        uint Long(ReadOnlySpan<byte> p) => little ? BinaryPrimitives.ReadUInt32LittleEndian(p)
            : BinaryPrimitives.ReadUInt32BigEndian(p);
        uint offset = Long(bytes[4..]);
        if (offset > bytes.Length - 2) return fallback;
        bytes = bytes[(int)offset..];
        int entries = Short(bytes);
        bytes = bytes[2..];
        for (int i = 0; i < entries && bytes.Length >= 12; i++, bytes = bytes[12..])
        {
            if (Short(bytes) != 0x112) continue;
            int orientation = Short(bytes[8..]);
            if (Short(bytes[2..]) != 3 || Long(bytes[4..]) != 1 || orientation is < 1 or > 8)
                throw new InvalidDataException("Invalid image orientation.");
            return (SKEncodedOrigin)orientation;
        }
        return fallback;
    }

    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        int w = source.Width, h = source.Height;
        bool swap = (int)origin >= 5;
        SKMatrix matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => throw new InvalidDataException("Unknown image orientation.")
        };
        var output = new SKBitmap(swap ? h : w, swap ? w : h, source.ColorType, source.AlphaType);
        try
        {
            using var canvas = new SKCanvas(output);
            canvas.Clear();
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(source, 0, 0);
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static int Luma(ReadOnlySpan<byte> pixels, int i) =>
        (77 * pixels[i] + 150 * pixels[i + 1] + 29 * pixels[i + 2] + 128) >> 8;

    // The grid is only a search index. Keep no decoded full images between calls.
    internal static Fingerprint Read(Stream stream, CancellationToken token)
    {
        using var image = Decode(stream, token, out var format, out var lossless);
        int w = image.Width, h = image.Height, stride = image.RowBytes;
        var pixels = image.GetPixelSpan();
        var sums = new long[256];
        var counts = new int[64];
        long detail = 0;
        for (int y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            int row = y * 8 / h * 8;
            for (int x = 0, i = y * stride; x < w; x++, i += 4)
            {
                int cell = row + x * 8 / w;
                counts[cell]++;
                for (int c = 0; c < 4; c++) sums[4 * cell + c] += pixels[i + c];
                // Absolute Laplacian responds to sharp transitions in every direction.
                if (x > 0 && x + 1 < w && y > 0 && y + 1 < h)
                    detail += Math.Abs(4 * Luma(pixels, i) - Luma(pixels, i - 4) - Luma(pixels, i + 4)
                        - Luma(pixels, i - stride) - Luma(pixels, i + stride));
            }
        }
        var cells = new byte[256];
        for (int i = 0; i < cells.Length; i++)
        {
            int n = counts[i / 4];
            if (n > 0) cells[i] = (byte)((sums[i] + n / 2) / n);
        }
        int? quality = null;
        if (format == "JPEG")
        {
            stream.Position = 0;
            quality = Quality.JpegEstimate(stream);
        }
        return new(new(format, w, h, quality, lossless, Math.Min(1, detail / (24.0 * w * h))), cells);
    }

    internal static bool Candidate(Fingerprint a, Fingerprint b)
    {
        if (Math.Max(a.Aspect, b.Aspect) > 1.02 * Math.Min(a.Aspect, b.Aspect) ||
            Math.Abs(a.Red - b.Red) > 10 || Math.Abs(a.Green - b.Green) > 10 ||
            Math.Abs(a.Blue - b.Blue) > 10 || Math.Abs(a.Alpha - b.Alpha) > 10) return false;
        int sum = 0;
        for (int i = 0; i < a.Cells.Length; i++)
        {
            int d = a.Cells[i] - b.Cells[i];
            sum += d * d;
        }
        return sum <= 256 * 9 * 9;
    }

    internal static VisualVerdict Compare(Stream a, Stream b, CancellationToken token)
    {
        using var first = Decode(a, token, out _, out var losslessA);
        using var second = Decode(b, token, out _, out var losslessB);
        double ratio = (double)first.Width * second.Height / ((double)second.Width * first.Height);
        ratio = Math.Max(ratio, 1 / ratio);
        if (ratio > 1.02) return VisualVerdict.Different;
        int w = Math.Min(first.Width, second.Width), h = Math.Min(first.Height, second.Height);
        double scale = Math.Max((double)Math.Max(first.Width, second.Width) / w,
            (double)Math.Max(first.Height, second.Height) / h);
        bool cautious = w < 96 || h < 96 || ratio > 1.005 || scale > 4;
        using var left = Reduce(first, w, h, token);
        using var right = Reduce(second, w, h, token);
        return ComparePixels(left ?? first, right ?? second, cautious, scale == 1 && losslessA && losslessB, token);
    }

    // Integrate every source pixel over the smaller image's pixel footprints.
    // Point sampling can miss a thin line or an entire row when reducing a photo.
    private static SKBitmap? Reduce(SKBitmap image, int w, int h, CancellationToken token)
    {
        int width = image.Width, height = image.Height;
        if (width == w && height == h) return null;
        var output = new SKBitmap(w, h, image.ColorType, image.AlphaType);
        try
        {
            var src = image.GetPixelSpan();
            var dst = output.GetPixelSpan();
            int sourceStride = image.RowBytes, destinationStride = output.RowBytes;
            long area = (long)width * height;
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                int top = y * height, bottom = top + height;
                for (int x = 0; x < w; x++)
                {
                    int left = x * width, right = left + width;
                    long r = area / 2, g = r, b = r, a = r;
                    for (int sy = top / h; sy * h < bottom; sy++)
                    {
                        long dy = Math.Min(bottom, (sy + 1) * h) - Math.Max(top, sy * h);
                        for (int sx = left / w; sx * w < right; sx++)
                        {
                            long weight = dy * (Math.Min(right, (sx + 1) * w) - Math.Max(left, sx * w));
                            int i = sy * sourceStride + 4 * sx;
                            r += src[i] * weight;
                            g += src[i + 1] * weight;
                            b += src[i + 2] * weight;
                            a += src[i + 3] * weight;
                        }
                    }
                    int j = y * destinationStride + 4 * x;
                    dst[j] = (byte)(r / area);
                    dst[j + 1] = (byte)(g / area);
                    dst[j + 2] = (byte)(b / area);
                    dst[j + 3] = (byte)(a / area);
                }
            }
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    // Require both global agreement and local agreement. Signed tile errors
    // distinguish a changed patch from ringing on opposite sides of an edge.
    private static VisualVerdict ComparePixels(SKBitmap first, SKBitmap second, bool cautious,
        bool expectIdentical, CancellationToken token)
    {
        int w = first.Width, h = first.Height, stride = first.RowBytes;
        var a = first.GetPixelSpan();
        var b = second.GetPixelSpan();
        long colorError = 0, lightError = 0, sum = 0, squared = 0, gradient = 0;
        int maxLight = 0, maxAlpha = 0, maxColor = 0;
        double tileLight = 0, tileColor = 0;
        // Accumulate one strip at a time. A faint tint or watermark extending
        // across multiple tiles can survive the single-tile compression limits.
        var patches = new (int R, int G, int B, int L)[(w + 15) / 16];
        for (int row = 0; row < h; row += 4)
        {
            token.ThrowIfCancellationRequested();
            if (row % 16 == 0) Array.Clear(patches);
            int bottom = Math.Min(h, row + 4);
            for (int col = 0; col < w; col += 4)
            {
                int right = Math.Min(w, col + 4);
                int red = 0, green = 0, blue = 0, light = 0;
                for (int y = row; y < bottom; y++)
                for (int x = col, i = y * stride + 4 * col; x < right; x++, i += 4)
                {
                    int dr = a[i] - b[i], dg = a[i + 1] - b[i + 1], db = a[i + 2] - b[i + 2];
                    int la = Luma(a, i), lb = Luma(b, i), dl = la - lb;
                    red += dr;
                    green += dg;
                    blue += db;
                    light += dl;
                    colorError += dr * dr + dg * dg + db * db;
                    lightError += dl * dl;
                    maxLight = Math.Max(maxLight, Math.Abs(dl));
                    maxColor = Math.Max(maxColor, Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db))));
                    maxAlpha = Math.Max(maxAlpha, Math.Abs(a[i + 3] - b[i + 3]));
                    if (a[i + 3] != 255 || b[i + 3] != 255) cautious = true;
                    int mean = (la + lb) / 2;
                    sum += mean;
                    squared += mean * mean;
                    if (x > 0) gradient += Math.Abs(la + lb - Luma(a, i - 4) - Luma(b, i - 4));
                    if (y > 0) gradient += Math.Abs(la + lb - Luma(a, i - stride) - Luma(b, i - stride));
                }
                double count = (right - col) * (bottom - row);
                tileLight = Math.Max(tileLight, Math.Abs(light) / count);
                tileColor = Math.Max(tileColor, Math.Max(Math.Abs(red), Math.Max(Math.Abs(green), Math.Abs(blue))) / count);
                if (tileLight > 32 || tileColor > 60 || maxAlpha > 64 || maxLight > 120)
                    return VisualVerdict.Different;
                ref var patch = ref patches[col / 16];
                patch.R += red;
                patch.G += green;
                patch.B += blue;
                patch.L += light;
                if ((bottom % 16 == 0 || bottom == h) && (right % 16 == 0 || right == w))
                {
                    int area = (right - col / 16 * 16) * (bottom - row / 16 * 16);
                    if (Math.Abs(patch.L) > 3 * area || Math.Abs(patch.R) > 8 * area ||
                        Math.Abs(patch.G) > 8 * area || Math.Abs(patch.B) > 8 * area)
                        cautious = true;
                }
            }
        }
        double n = w * h;
        double rms = Math.Sqrt(colorError / (3 * n)), lum = Math.Sqrt(lightError / n);
        double deviation = Math.Sqrt(Math.Max(0, squared / n - Math.Pow(sum / n, 2)));
        if (rms > 14 || lum > 11 || lum > deviation * .4 + 2) return VisualVerdict.Different;
        if (cautious || maxAlpha > 0 || (expectIdentical && colorError != 0) ||
            deviation < 12 || gradient / (4 * n) < .8 || rms > 6 || lum > 4 || lum > deviation * .15 ||
            maxLight > 47 || maxColor > 84 || tileLight > 9 || tileColor > 24)
            return VisualVerdict.Review;
        return VisualVerdict.Strong;
    }
}
