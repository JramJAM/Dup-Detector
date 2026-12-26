using System.Buffers.Binary;

namespace DupDetector.Core;

public sealed record PictureInfo(string Format, int Width, int Height, int? JpegQuality, bool Lossless, double Detail)
{
    public long Pixels => (long)Width * Height;
    public string Kind => Format == "WEBP" ? "WebP" : Format;
    public string Encoding => Lossless ? "lossless encoding" :
        JpegQuality is int q ? $"JPEG quality ≈ {q}/100" : "compression quality unknown";
    public string Description => $"{Kind}   ·   {Width:N0} × {Height:N0}   ·   {Encoding}";
}

internal static class Quality
{
    // Standard luminance quantization table, in JPEG transmission (zigzag) order.
    // Compare its scaled variants to the actual quantizers, independent of EXIF,
    // compression ratio, chroma subsampling and the amount of metadata.
    private static ReadOnlySpan<byte> Standard =>
    [
        16,11,12,14,12,10,16,14,13,14,18,17,16,19,24,40,
        26,24,22,22,24,49,35,37,29,40,58,51,61,60,57,51,
        56,55,64,72,92,78,64,68,87,69,55,56,80,109,81,87,
        95,98,103,104,103,62,77,113,121,112,100,120,92,101,103,99
    ];

    internal static int? JpegEstimate(Stream stream)
    {
        if (!stream.CanSeek) return null;
        long position = stream.Position;
        try
        {
            stream.Position = 0;
            if (stream.ReadByte() != 255 || stream.ReadByte() != 216) return null;
            Span<byte> length = stackalloc byte[2];
            Span<byte> table = stackalloc byte[64];
            for (int i = 0; i < 2048 && stream.Position < 16 * 1024 * 1024; i++)
            {
                if (stream.ReadByte() != 255) return null;
                int marker = stream.ReadByte();
                for (int pad = 0; marker == 255 && pad < 128; pad++) marker = stream.ReadByte();
                if (marker is -1 or 0 or 255 or 0xda or 0xd9) return null;
                if (marker is 1 or >= 0xd0 and <= 0xd7) continue;
                stream.ReadExactly(length);
                int size = BinaryPrimitives.ReadUInt16BigEndian(length) - 2;
                long end = stream.Position + size;
                if (size < 0 || end > stream.Length) return null;
                if (marker == 0xdb)
                {
                    while (stream.Position < end)
                    {
                        int info = stream.ReadByte();
                        int bytes = (info >> 4) == 0 ? 64 : 128;
                        if (info < 0 || info > 0x13 || stream.Position + bytes > end) return null;
                        if (info != 0) { stream.Position += bytes; continue; }
                        stream.ReadExactly(table);
                        return EstimateTable(table);
                    }
                }
                stream.Position = end;
            }
            return null;
        }
        catch (EndOfStreamException) { return null; }
        finally { stream.Position = position; }
    }

    private static int? EstimateTable(ReadOnlySpan<byte> table)
    {
        if (table.Contains((byte)0)) return null;
        long error = long.MaxValue;
        int estimate = 0;
        for (int q = 1; q <= 100; q++)
        {
            int scale = q < 50 ? 5000 / q : 200 - 2 * q;
            long distance = 0;
            for (int i = 0; i < table.Length; i++)
            {
                int expected = Math.Clamp((Standard[i] * scale + 50) / 100, 1, 255);
                int delta = table[i] - expected;
                distance += delta * delta;
            }
            if (distance < error) { error = distance; estimate = q; }
        }
        // Nonstandard quantizers do not necessarily map to this scale.
        double mean = 0;
        foreach (byte entry in table) mean += entry / 64d;
        return Math.Sqrt(error / 64d) <= Math.Max(0.75, mean * .15) ? estimate : null;
    }

    internal static string? Format(string? value) => value?.Trim().TrimStart('.').ToUpperInvariant() switch
    {
        null or "" or "ANY" or "ANY FORMAT" => null,
        "JPG" or "JFIF" or "JPE" => "JPEG",
        var other => other
    };
}

public partial record MatchGroup
{
    private Photo[] Eligible(string? preferred)
    {
        string? format = Quality.Format(preferred);
        if (format != null)
        {
            var matching = Files.Where(p => p.Info?.Format == format).ToArray();
            if (matching.Length > 0) return matching;
        }
        return Files.ToArray();
    }

    // Rank by detail within each resolution/encoding tier. JPEGs with known
    // quantizers take their slots in quality order, even in mixed-format groups.
    // This keeps a noisy low-quality JPEG from outranking a high-quality one.
    private static IEnumerable<Photo> Ranked(IEnumerable<Photo> versions)
    {
        foreach (var tier in versions.GroupBy(p => (Pixels: p.Info?.Pixels ?? 0, Lossless: p.Info?.Lossless == true))
                     .OrderByDescending(g => g.Key.Pixels).ThenByDescending(g => g.Key.Lossless))
        {
            var order = tier.OrderByDescending(p => p.Info?.Detail ?? 0)
                .ThenBy(p => p.Path, StringComparer.Ordinal).ToArray();
            var jpeg = new Queue<Photo>(order.Where(p => p.Info?.JpegQuality != null)
                .OrderByDescending(p => p.Info!.JpegQuality));
            foreach (var p in order) yield return p.Info?.JpegQuality != null ? jpeg.Dequeue() : p;
        }
    }

    public Photo Keeper(KeepRule rule, string? preferredFormat = null)
    {
        var pool = Eligible(preferredFormat);
        if (rule == KeepRule.BestQuality) return Ranked(pool).First();
        return (rule switch
        {
            KeepRule.Oldest => pool.OrderBy(p => p.ModifiedUtc),
            KeepRule.Newest => pool.OrderByDescending(p => p.ModifiedUtc),
            KeepRule.ShortestPath => pool.OrderBy(p => p.Path.Length),
            _ => throw new ArgumentOutOfRangeException(nameof(rule))
        }).ThenBy(p => p.Path, StringComparer.Ordinal).First();
    }

    public Photo WorstExtra(Photo keeper) => Ranked(Files).Last(p => p != keeper);

    public string Explain(KeepRule rule, string? preferredFormat = null)
    {
        var kept = Keeper(rule, preferredFormat);
        var pool = Eligible(preferredFormat);
        var preferred = Quality.Format(preferredFormat);
        string prefix = "";
        if (preferred != null)
        {
            if (kept.Info?.Format != preferred) prefix = $"{preferred} unavailable. ";
            else if (pool.Length < Files.Count)
            {
                if (rule == KeepRule.BestQuality && Keeper(rule) != kept)
                    prefix = $"{kept.Info.Kind} preference overrides estimated quality. ";
                else prefix = $"Preferred {kept.Info.Kind}. ";
                if (pool.Length == 1) return prefix.TrimEnd();
            }
        }
        string reason = rule switch
        {
            KeepRule.Oldest => "Oldest modification date.",
            KeepRule.Newest => "Newest modification date.",
            KeepRule.ShortestPath => "Shortest file path.",
            _ => QualityReason(kept, pool)
        };
        return prefix + reason;
    }

    private static string QualityReason(Photo kept, Photo[] pool)
    {
        if (pool.All(p => p.Digest == kept.Digest)) return "Identical contents. First path breaks the tie.";
        var tier = pool.Where(p => p.Info?.Pixels == kept.Info?.Pixels).ToArray();
        if (tier.Length == 1) return "Most pixels in the quality estimate.";
        if (kept.Info?.Lossless == true && tier.Any(p => p.Info?.Lossless == false))
            return "Lossless encoding at the highest resolution.";
        if (kept.Info?.JpegQuality != null && tier.Any(p => p.Info?.JpegQuality < kept.Info.JpegQuality))
            return $"Best JPEG at this size (≈ {kept.Info!.JpegQuality}/100).";
        if (tier.Any(p => p.Info?.Detail != kept.Info?.Detail)) return "More measured detail at the same resolution.";
        return "Quality estimates tie. First path wins.";
    }

    // A tiny sharpness difference can be noise. Never resolve an uncertain
    // automatic quality choice using the file size or a filename.
    public bool QualityUncertain(string? preferredFormat, bool worstOnly)
    {
        if (!Visual) return false;
        static bool Close(Photo a, Photo b)
        {
            if (a.Digest == b.Digest) return false;
            if (a.Info is not { } x || b.Info is not { } y) return true;
            if (x.Pixels != y.Pixels || x.Lossless != y.Lossless) return false;
            if (x.JpegQuality is int xq && y.JpegQuality is int yq && xq != yq) return false;
            if (!x.Lossless && x.Format != y.Format) return true;
            return Math.Abs(x.Detail - y.Detail) < .03;
        }
        var pool = Ranked(Eligible(preferredFormat)).ToArray();
        if (pool.Skip(1).Any(p => Close(pool[0], p))) return true;
        if (!worstOnly) return false;
        var extras = Ranked(Files).Where(p => p != pool[0]).Reverse().ToArray();
        return extras.Skip(1).Any(p => Close(extras[0], p));
    }
}
