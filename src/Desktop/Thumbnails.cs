using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DupDetector.Core;
using SkiaSharp;

namespace DupDetector;

internal sealed partial class MainWindow
{
    private readonly SemaphoreSlim previewSlots = new(2);
    private readonly Dictionary<string, Task<Bitmap?>> previews = [];
    private CancellationTokenSource previewSession = new();
    private readonly List<Task> runningPreviews = [];

    private Control Thumbnail(Photo photo, int width, int height)
    {
        var frame = new Border { Width = width, Height = height, CornerRadius = new(5),
            ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        var placeholder = Label(Path.GetExtension(photo.Path).TrimStart('.').ToUpperInvariant(), 12, true, "secondary");
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        frame.Child = placeholder;
        if (!previews.TryGetValue(photo.Digest, out var task))
        {
            task = LoadThumbnail(root, photo, previewSession.Token);
            previews.Add(photo.Digest, task);
            runningPreviews.RemoveAll(t => t.IsCompleted);
            runningPreviews.Add(task);
        }
        AssignThumbnail(frame, task, previewSession.Token);
        return frame;
    }

    private static async void AssignThumbnail(Border frame, Task<Bitmap?> task, CancellationToken token)
    {
        var thumbnail = await task;
        if (token.IsCancellationRequested) return;
        if (thumbnail == null) ToolTip.SetTip(frame, "Preview unavailable. The files were compared byte for byte.");
        else frame.Child = new Image { Source = thumbnail, Stretch = Stretch.UniformToFill };
    }

    private async Task<Bitmap?> LoadThumbnail(string folder, Photo photo, CancellationToken token)
    {
        try
        {
            await previewSlots.WaitAsync(token);
            try
            {
                var image = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (photo.Bytes > 64 * 1024 * 1024) return null;
                    using var stream = Engine.OpenPreview(folder, photo);
                    using var codec = SKCodec.Create(stream);
                    if (codec == null || (long)codec.Info.Width * codec.Info.Height > 64_000_000) return null;
                    var dims = codec.GetScaledDimensions(Math.Min(1f, 240f / Math.Max(codec.Info.Width, codec.Info.Height)));
                    using var pixels = SKBitmap.Decode(codec, new SKImageInfo(dims.Width, dims.Height));
                    if (pixels == null) return null;
                    token.ThrowIfCancellationRequested();
                    double ratio = Math.Min(1d, 240d / Math.Max(pixels.Width, pixels.Height));
                    using var small = pixels.Resize(new SKImageInfo(Math.Max(1, (int)(pixels.Width * ratio)),
                        Math.Max(1, (int)(pixels.Height * ratio))), new SKSamplingOptions(SKFilterMode.Linear));
                    using var png = small?.Encode(SKEncodedImageFormat.Png, 95);
                    if (png == null) return null;
                    using var data = png.AsStream();
                    return new Bitmap(data);
                }, token);
                if (!token.IsCancellationRequested) return image;
                image?.Dispose();
            }
            finally { previewSlots.Release(); }
        }
        catch (Exception) { /* Unavailable or unsupported codecs still allow exact file comparison. */ }
        return null;
    }

    private void ClearThumbnails()
    {
        previewSession.Cancel();
        previewSession.Dispose();
        previewSession = new();
        foreach (var task in previews.Values)
            if (task.IsCompletedSuccessfully) task.Result?.Dispose();
        previews.Clear();
    }

    private Task StopPreviews()
    {
        ClearThumbnails();
        return Task.WhenAll(runningPreviews);
    }
}
