using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DupDetector.Core;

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
        if (thumbnail == null) ToolTip.SetTip(frame, "Preview unavailable. Check the original before cleanup.");
        else frame.Child = new Image { Source = thumbnail, Stretch = Stretch.Uniform };
    }

    private async Task<Bitmap?> LoadThumbnail(string folder, Photo photo, CancellationToken token, int maxEdge = 256)
    {
        try
        {
            await previewSlots.WaitAsync(token);
            try
            {
                var image = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = Engine.OpenPreview(folder, photo);
                    using var data = new MemoryStream(Engine.PreviewPng(stream, token, maxEdge));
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

    private async void CompareVersions(Choice choice)
    {
        var others = choice.Group.Files.Where(f => f != choice.Keeper).ToArray();
        int index = 0;
        var dialog = new Window
        {
            Title = "Compare versions", Icon = Icon, Width = 1020, Height = 640,
            MinWidth = 680, MinHeight = 400, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, Foreground = Foreground
        };
        var left = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var right = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        using var lifetime = new CancellationTokenSource();
        var images = new Dictionary<ContentControl, Bitmap>();
        int generation = 0;
        async Task Show(ContentControl panel, Photo photo, int ticket)
        {
            panel.Content = Label("Loading picture…");
            if (images.Remove(panel, out var old)) old.Dispose();
            var bitmap = await LoadThumbnail(root, photo, lifetime.Token, 1600);
            if (lifetime.IsCancellationRequested || (panel == right && generation != ticket))
            {
                bitmap?.Dispose();
                return;
            }
            if (bitmap != null) images[panel] = bitmap;
            Control picture = bitmap == null ? Label("Preview unavailable. Check the original file.") :
                new Image { Source = bitmap, Stretch = Stretch.Uniform };
            panel.Content = Rows("Auto,Auto,*,Auto", Label(panel == left ? "Keeping" : $"Version {index + 1} of {others.Length}", 17, true),
                Label(Relative(photo.Path)), picture, Label($"{photo.Info?.Description}   ·   {Size(photo.Bytes)}"));
        }
        var prev = new Button { Content = "Previous" };
        var next = new Button { Content = "Next" };
        prev.Click += (_, _) => ShowOther(index - 1);
        next.Click += (_, _) => ShowOther(index + 1);
        void ShowOther(int target)
        {
            if (target < 0 || target >= others.Length) return;
            index = target;
            prev.IsEnabled = index > 0;
            next.IsEnabled = index < others.Length - 1;
            runningPreviews.RemoveAll(t => t.IsCompleted);
            runningPreviews.Add(Show(right, others[index], ++generation));
        }
        var close = Btn("Close", () => dialog.Close(false));
        close.IsCancel = true;
        var body = Rows("*,Auto", Cols("*,*", Card(left), Card(right)),
            Cols("Auto,Auto,*,Auto,Auto", prev, next, new Border(), Btn("Keep right version", () => dialog.Close(true), true), close));
        body.Margin = new Thickness(18);
        dialog.Content = body;
        runningPreviews.Add(Show(left, choice.Keeper, 0));
        ShowOther(0);
        bool useRight = await dialog.ShowDialog<bool>(this);
        lifetime.Cancel();
        foreach (var image in images.Values) image.Dispose();
        if (useRight) { choice.Protect(others[index]); Draw(); }
    }
}
