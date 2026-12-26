using SkiaSharp;

internal static class SamplePicture
{
    // A synthetic landscape with smooth shading, fine detail and high-contrast edges.
    internal static SKBitmap Landscape()
    {
        var image = new SKBitmap(480, 320);
        using var canvas = new SKCanvas(image);
        using var gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(120, 320),
            [new SKColor(41, 95, 169), new SKColor(245, 199, 142)], SKShaderTileMode.Clamp);
        using var sky = new SKPaint { Shader = gradient };
        canvas.DrawPaint(sky);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(251, 223, 149) };
        canvas.DrawCircle(342, 89, 38, paint);
        for (int layer = 0; layer < 3; layer++)
        {
            using var path = new SKPath();
            path.MoveTo(0, 320);
            for (int x = 0; x <= 480; x++)
            {
                double y = 145 + 54 * layer + 29 * Math.Sin(x * 0.017 + layer * 2) + 11 * Math.Cos(x * 0.043 + layer);
                path.LineTo(x, (float)y);
            }
            path.LineTo(480, 320);
            path.Close();
            paint.Color = layer switch
            {
                0 => new SKColor(116, 132, 158),
                1 => new SKColor(76, 116, 122),
                _ => new SKColor(37, 74, 77)
            };
            canvas.DrawPath(path, paint);
        }
        var random = new Random(435);
        for (int i = 0; i < 145; i++)
        {
            int x = random.Next(480), y = random.Next(264, 320);
            paint.Color = new SKColor(175, 196, 123, (byte)random.Next(50, 180));
            paint.StrokeWidth = 1.5f;
            canvas.DrawLine(x, y, x + 3, y - random.Next(4, 15), paint);
        }
        return image;
    }
}
