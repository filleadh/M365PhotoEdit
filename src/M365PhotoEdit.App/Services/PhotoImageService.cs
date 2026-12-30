using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace M365PhotoEdit.App.Services;

public static class PhotoImageService
{
    public const int OutputSize = 648;

    public static BitmapSource LoadFile(string path)
    {
        if (new FileInfo(path).Length > 30 * 1024 * 1024)
            throw new InvalidDataException("Source images must be 30 MB or smaller.");
        return Decode(File.ReadAllBytes(path));
    }

    public static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var source = decoder.Frames[0];
        if ((long)source.PixelWidth * source.PixelHeight > 40_000_000)
            throw new InvalidDataException("Source images must contain at most 40 million pixels.");
        source.Freeze();
        return source;
    }

    public static BitmapSource Rotate(BitmapSource source)
    {
        var rotated = new TransformedBitmap(source, new RotateTransform(90));
        rotated.Freeze();
        return rotated;
    }

    public static Int32Rect GetCropBounds(int width, int height, double zoom, double horizontal, double vertical)
    {
        if (width <= 0 || height <= 0 || !double.IsFinite(zoom) || zoom < 1 || zoom > 4 ||
            !double.IsFinite(horizontal) || horizontal < 0 || horizontal > 1 ||
            !double.IsFinite(vertical) || vertical < 0 || vertical > 1)
            throw new ArgumentOutOfRangeException(nameof(zoom), "Crop values are outside the supported range.");
        int side = Math.Max(1, (int)(Math.Min(width, height) / zoom));
        return new Int32Rect((int)Math.Round((width - side) * horizontal),
            (int)Math.Round((height - side) * vertical), side, side);
    }

    public static byte[] PrepareJpeg(BitmapSource source, double zoom = 1, double horizontal = .5, double vertical = .5)
    {
        var cropped = new CroppedBitmap(source,
            GetCropBounds(source.PixelWidth, source.PixelHeight, zoom, horizontal, vertical));
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, OutputSize, OutputSize));
            drawing.DrawImage(cropped, new Rect(0, 0, OutputSize, OutputSize));
        }
        var rendered = new RenderTargetBitmap(OutputSize, OutputSize, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        byte[] jpeg = stream.ToArray();
        if (jpeg.Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Prepared JPEG exceeds Microsoft Graph's 4 MB limit.");
        return jpeg;
    }
}
