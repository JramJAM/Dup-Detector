using DupDetector.Core;
using SkiaSharp;

using var scene = SamplePicture.Landscape();
var png = Encode(scene, SKEncodedImageFormat.Png);
var jpeg = Encode(scene, SKEncodedImageFormat.Jpeg, 95);
var webp = Encode(scene, SKEncodedImageFormat.Webp, 85);
var scratch = Directory.CreateTempSubdirectory("jam-visual-");
var root = "";
var failures = 0;
try
{
    Run("exact scan stays byte-only and visual scan includes exact pairs", () =>
    {
        Write("one.png", png);
        Write("two.png", png);
        Write("different.jpg", jpeg);
        var exact = Engine.Scan(root, true, null, default);
        Check(exact.Groups.Single().Files.Count == 2 && !exact.Groups.Single().Visual, "exact default");
        Check(Group(3).Files.All(f => f.Info != null), "decoded metadata");
    });

    Run("JPEG, PNG and WebP with format preferences", () =>
    {
        var original = Write("original.png", png);
        var compressed = Write("copy.jpeg", jpeg);
        var web = Write("web.webp", webp);
        var group = Group(3);
        Check(group.Keeper(KeepRule.BestQuality).Path == original, "lossless preferred at equal resolution");
        Check(group.Keeper(KeepRule.BestQuality, "TIFF").Path == original, "missing format falls back");
        foreach (var alias in new[] { "JPG", "jpeg", ".jpg" })
            Check(group.Keeper(KeepRule.BestQuality, alias).Path == compressed, "JPEG alias " + alias);
        Check(group.Keeper(KeepRule.BestQuality, "webp").Path == web, "WebP preference");
        Check(group.Files.Single(p => p.Path == web).Info is { Format: "WEBP", Width: 480, Height: 320 },
            "WebP details");
        Check(group.Files.Single(p => p.Path == original).Info is { Format: "PNG", Lossless: true },
            "lossless PNG");
        Check(!string.IsNullOrWhiteSpace(group.Explain(KeepRule.BestQuality, "JPEG")), "selection explanation");
    });

    Run("JPEG quality beats larger metadata and misleading extension", () =>
    {
        var lower = Segment(Encode(scene, SKEncodedImageFormat.Jpeg, 45), 0xfe, new byte[48000]);
        Check(lower.Length > jpeg.Length, "fixture must reverse size ranking");
        var strong = Write("high.jpg", jpeg);
        var weak = Write("padded.png", lower);
        var group = Group();
        var keeper = group.Keeper(KeepRule.BestQuality);
        var other = group.Files.Single(f => f.Path == weak);
        Check(keeper.Path == strong && other.Info?.Format == "JPEG", "actual format and quality");
        Check(keeper.Info?.JpegQuality > other.Info?.JpegQuality, "JPEG quantization ranking");
        Check(group.WorstExtra(keeper).Path == weak, "weakest copy");
        Check(group.Keeper(KeepRule.BestQuality, "WEBP").Path == strong, "absent WebP falls back to quality");
    });

    Run("filtered resize prefers full resolution", () =>
    {
        using var half = scene.Resize(new SKImageInfo(240, 160), new SKSamplingOptions(SKFilterMode.Linear));
        var original = Write("full.png", png);
        Write("half.png", Encode(half, SKEncodedImageFormat.Png));
        Check(Group().Keeper(KeepRule.BestQuality).Path == original, "larger source");
    });

    Run("resized and recompressed illustration with sharp edges", () =>
    {
        using var art = scene.Copy();
        using (var canvas = new SKCanvas(art))
        using (var paint = new SKPaint { Color = new SKColor(238, 52, 29) })
        {
            canvas.DrawRect(208, 44, 89, 88, paint);
            paint.Color = SKColors.White;
            for (int x = 213; x < 294; x += 13) canvas.DrawRect(x, 51, 3, 72, paint);
        }
        using var smaller = art.Resize(new SKImageInfo(312, 208), new SKSamplingOptions(SKFilterMode.Linear));
        var original = Write("large.png", Encode(art, SKEncodedImageFormat.Png));
        Write("compressed.jpg", Encode(smaller, SKEncodedImageFormat.Jpeg, 55));
        var group = Group();
        Check(group.Keeper(KeepRule.BestQuality).Path == original, "prefer higher resolution");
    });

    Run("nontransitive lookalikes cannot form an automatic chain", () =>
    {
        for (int i = 0; i < 3; i++)
        {
            using var tint = scene.Copy();
            using (var canvas = new SKCanvas(tint))
            using (var paint = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(i * 16)) })
                canvas.DrawPaint(paint);
            Write($"version-{i}.png", Encode(tint, SKEncodedImageFormat.Png));
        }
        var groups = Scan().Groups;
        Check(groups.Count == 1 && groups[0].Files.Count == 2 && groups[0].ReviewOnly,
            "pairwise confirmation must prevent a three-way chain");
    });

    Run("ambiguous mixed compression and deterministic tie handling", () =>
    {
        var high = Write("preferred.jpg", jpeg);
        var low = Write("worse.jpeg", Encode(scene, SKEncodedImageFormat.Jpeg, 45));
        Write("other.webp", webp);
        var group = Group(3);
        Check(group.Keeper(KeepRule.BestQuality).Path != low, "mixed formats preserve JPEG quality order");
        Check(group.QualityUncertain(null, false), "uncertain cross-codec ranking");
        Check(group.Keeper(KeepRule.BestQuality, "JPEG").Path == high &&
            !group.QualityUncertain("JPEG", false), "format-specific quality order");
        Write("also.jpg", jpeg);
        Check(Group(4).Keeper(KeepRule.BestQuality, "JPEG").Path.EndsWith("also.jpg"), "stable tie");
    });

    Run("animated pictures are eligible only for exact matching", () =>
    {
        // Two single-pixel frames using opposite entries in the same color table.
        byte[] gif = Convert.FromHexString("47494638396101000100800000000000FFFFFF" +
            "21F904000A0000002C0000000001000100000202440100" +
            "21F904000A0000002C00000000010001000002024C01003B");
        Write("animation.gif", gif);
        Write("copy.gif", gif);
        Write("still.gif", [..gif.AsSpan(0, 42), 0x3b]);
        var found = Scan();
        Check(found.Groups is [{ Visual: false, Files.Count: 2 }] && found.Issues.Count > 0, "animation protected");
    });

    Run("visual stale keeper, even with the same timestamp and size", () =>
    {
        var original = Write("original.jpg", Segment(jpeg, 0xfe, [1, 2, 3]));
        var extra = Write("extra.png", png);
        var group = Group();
        var kept = group.Keeper(KeepRule.BestQuality, "JPEG");
        var plan = group.CreatePlan(kept, [group.WorstExtra(kept)], automatic: true);
        File.WriteAllBytes(original, Segment(jpeg, 0xfe, [9, 8, 7]));
        File.SetLastWriteTimeUtc(original, kept.ModifiedUtc);
        Check(Engine.DeletePermanently(root, [plan], null, default).Count == 0 && File.Exists(extra),
            "changed keeper must stop removal");
    });

    Run("EXIF rotation matches displayed orientation", () =>
    {
        using var rotated = new SKBitmap(scene.Height, scene.Width);
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Translate(0, scene.Width);
            canvas.RotateDegrees(-90);
            canvas.DrawBitmap(scene, 0, 0);
        }
        // Little-endian TIFF IFD with a single Orientation tag, value 6 (90 degrees clockwise).
        var exif = Convert.FromHexString("45786966000049492A0008000000010012010300010000000600000000000000");
        Write("upright.png", png);
        Write("portrait.jpg", Segment(Encode(rotated, SKEncodedImageFormat.Jpeg, 95), 0xe1, exif));
        Check(Group().Files.All(f => f.Info is { Width: 480, Height: 320 }), "oriented dimensions");
    });

    Run("localized edit and unrelated content are separate", () =>
    {
        Write("base.png", png);
        using var changed = scene.Copy();
        using (var canvas = new SKCanvas(changed))
        using (var paint = new SKPaint { Color = SKColors.Black })
            canvas.DrawRect(92, 57, 12, 12, paint);
        Write("marked.png", Encode(changed, SKEncodedImageFormat.Png));
        using var unrelated = new SKBitmap(480, 320);
        using (var canvas = new SKCanvas(unrelated))
        using (var paint = new SKPaint { Color = SKColors.Navy })
        {
            canvas.Clear(SKColors.Orange);
            for (int i = 0; i < 480; i += 50) canvas.DrawRect(i, 0, 25, 320, paint);
        }
        Write("stripes.jpg", Encode(unrelated, SKEncodedImageFormat.Jpeg, 90));
        var result = Scan();
        Check(result.ImageCount == 3 && result.Groups.Count == 0, "edited or unrelated image grouped");
    });

    Run("transparency changes cannot be silently flattened", () =>
    {
        Write("opaque.png", png);
        using var alpha = scene.Copy();
        using (var canvas = new SKCanvas(alpha))
        using (var paint = new SKPaint { BlendMode = SKBlendMode.Clear })
            canvas.DrawCircle(95, 105, 48, paint);
        Write("transparent.png", Encode(alpha, SKEncodedImageFormat.Png));
        Check(Scan().Groups.Count == 0, "missing alpha region");
    });

    Run("small images require manual review before recovery and restore", () =>
    {
        using var small = scene.Resize(new SKImageInfo(80, 60), new SKSamplingOptions(SKFilterMode.Linear));
        var bytes = Encode(small, SKEncodedImageFormat.Jpeg, 85);
        var path = Write("small.jpg", bytes);
        Write("small.png", Encode(small, SKEncodedImageFormat.Png));
        var group = Group();
        Check(group.ReviewOnly, "uncertain match needs review");
        var keeper = group.Keeper(KeepRule.BestQuality);
        var target = group.Files.Single(p => p.Path == path);
        bool rejected = false;
        try { group.CreatePlan(keeper, [target], automatic: true); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "automatic plan refused");
        var manual = group.CreatePlan(keeper, [target]);
        var moved = Engine.Move(root, [manual], null, default);
        Check(moved.Count == 1 && moved.Bytes == bytes.Length && !File.Exists(path), "manual move");
        var saved = Engine.ListRecovery(root, default).Items;
        Check(Engine.Restore(root, saved, null, default).Count == 1 && File.ReadAllBytes(path).SequenceEqual(bytes),
            "lossless recovery");
    });

    Run("strong visual match authorizes automatic permanent deletion", () =>
    {
        var kept = Write("original.png", png);
        var target = Write("copy.jpg", jpeg);
        var group = Group();
        Check(!group.ReviewOnly, "strong visual match");
        var plan = group.CreatePlan(group.Keeper(KeepRule.BestQuality),
            [group.Files.Single(f => f.Path == target)], automatic: true);
        var stopped = Engine.DeletePermanently(root, [plan], null, new CancellationToken(true));
        Check(stopped.Cancelled && stopped.Count == 0 && File.Exists(target), "pre-cancelled");
        var result = Engine.DeletePermanently(root, [plan], null, default);
        Check(result.Count == 1 && result.Bytes == jpeg.Length && !File.Exists(target), "permanent action");
        Check(File.ReadAllBytes(kept).SequenceEqual(png) && Engine.ListRecovery(root, default).Items.Count == 0,
            "keeper intact and no recovery");
    });

    Run("cancel scan, automatically recover and manually delete a different encoding", () =>
    {
        var original = Write("original.png", png);
        var copy = Write("copy.jpg", jpeg);
        using var stop = new CancellationTokenSource();
        try
        {
            var cancelled = Engine.Scan(root, true, _ => stop.Cancel(), stop.Token, visual: true);
            Check(cancelled.Groups.Count == 0, "cancelled scan produced actions");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        var group = Group();
        var keeper = group.Keeper(KeepRule.BestQuality);
        var plan = group.CreatePlan(keeper, [group.WorstExtra(keeper)], automatic: true);
        Check(Engine.Move(root, [plan], null, default).Count == 1 && !File.Exists(copy), "automatic recovery move");
        var saved = Engine.ListRecovery(root, default).Items;
        Check(Engine.Restore(root, saved, null, default).Count == 1, "restore before manual choice");
        var fresh = Group();
        var selected = fresh.Keeper(KeepRule.BestQuality, "JPEG");
        var manual = fresh.CreatePlan(selected, [fresh.WorstExtra(selected)]);
        var result = Engine.DeletePermanently(root, [manual], null, default);
        Check(result.Count == 1 && !File.Exists(original) && File.ReadAllBytes(copy).SequenceEqual(jpeg),
            "manual format choice respected");
    });

    Run("forged visual plans and stale bytes cannot authorize removal", () =>
    {
        var original = Write("original.png", png);
        var copy = Write("copy.jpg", Segment(jpeg, 0xfe, [1, 2, 3]));
        var group = Group();
        var keeper = group.Keeper(KeepRule.BestQuality);
        var target = group.Files.Single(p => p.Path == copy);
        var valid = group.CreatePlan(keeper, [target]);
        var forged = new Plan(keeper, [target]);
        var modified = valid with { Targets = [target with { }] };
        foreach (var plan in new[] { forged, modified })
        {
            var result = Engine.DeletePermanently(root, [plan], null, default);
            Check(result.Count == 0 && result.Issues.Count > 0 && File.Exists(copy), "invalid authorization");
        }
        // The decoded pixels, length and mtime are unchanged. Only the comment differs.
        var altered = Segment(jpeg, 0xfe, [1, 2, 4]);
        File.WriteAllBytes(copy, altered);
        File.SetLastWriteTimeUtc(copy, target.ModifiedUtc);
        Check(Engine.Move(root, [valid], null, default).Count == 0, "stale move");
        Check(Engine.DeletePermanently(root, [valid], null, default).Count == 0, "stale delete");
        Check(File.ReadAllBytes(copy).SequenceEqual(altered) && File.ReadAllBytes(original).SequenceEqual(png),
            "both originals remain");
    });
}
finally { scratch.Delete(true); }
return failures == 0 ? 0 : 1;

void Run(string label, Action test)
{
    root = scratch.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
    try { test(); Console.WriteLine($"PASS {label}"); }
    catch (Exception e)
    {
        failures++;
        var reason = e is TestFailure ? e.Message : e.GetType().Name;
        Console.Error.WriteLine($"FAIL {label} ({reason})");
    }
}

string Write(string name, byte[] data)
{
    string path = Path.Combine(root, name);
    File.WriteAllBytes(path, data);
    return path;
}

ScanResult Scan() => Engine.Scan(root, true, null, default, visual: true);

MatchGroup Group(int count = 2)
{
    var result = Scan();
    Check(result.Groups.Count == 1, $"expected one group, saw {result.Groups.Count} with {result.Issues.Count} issues");
    var group = result.Groups.Single();
    Check(group.Visual && group.Files.Count == count, $"expected {count} visual matches, saw {group.Files.Count}");
    return group;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new TestFailure(message);
}

static byte[] Encode(SKBitmap image, SKEncodedImageFormat format, int quality = 100)
{
    using var data = image.Encode(format, quality);
    return data.ToArray();
}

// Insert a valid metadata segment after SOI, without changing the encoded image.
static byte[] Segment(byte[] image, byte marker, byte[] payload)
{
    int size = checked((ushort)(payload.Length + 2));
    return [0xff, 0xd8, 0xff, marker, (byte)(size >> 8), (byte)size, .. payload, .. image.AsSpan(2)];
}

sealed class TestFailure(string message) : Exception(message);
