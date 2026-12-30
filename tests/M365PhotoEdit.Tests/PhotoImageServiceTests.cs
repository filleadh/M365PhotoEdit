using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using M365PhotoEdit.App.Services;

namespace M365PhotoEdit.Tests;

public sealed class PhotoImageServiceTests
{
    [Theory]
    [InlineData(1200, 800, 1, 0, .5, 0, 0, 800)]
    [InlineData(1200, 800, 1, 1, .5, 400, 0, 800)]
    [InlineData(800, 1200, 2, .5, 1, 200, 800, 400)]
    public void CropRespectsPositionAndZoom(int width, int height, double zoom, double horizontal,
        double vertical, int x, int y, int side)
    {
        Assert.Equal(new Int32Rect(x, y, side, side),
            PhotoImageService.GetCropBounds(width, height, zoom, horizontal, vertical));
    }

    [Theory]
    [InlineData(double.NaN, .5)]
    [InlineData(0, .5)]
    [InlineData(5, .5)]
    [InlineData(1, -1)]
    [InlineData(1, double.PositiveInfinity)]
    public void InvalidCropIsRejected(double zoom, double horizontal) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PhotoImageService.GetCropBounds(1200, 800, zoom, horizontal, .5));

    [Fact]
    public void PreparedPhotoIsSquareJpegWithCorrectCropAndWhiteTransparency() => RunSta(() =>
    {
        int width = 400, height = 200;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            if (x < 200) { pixels[index + 2] = 255; pixels[index + 3] = 255; }
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        byte[] left = PhotoImageService.PrepareJpeg(source, horizontal: 0);
        byte[] right = PhotoImageService.PrepareJpeg(source, horizontal: 1);
        Assert.InRange(left.Length, 4, 4 * 1024 * 1024);
        Assert.Equal(0xff, left[0]);
        Assert.Equal(0xd8, left[1]);
        var decoded = PhotoImageService.Decode(left);
        Assert.Equal(648, decoded.PixelWidth);
        Assert.Equal(648, decoded.PixelHeight);
        var red = Sample(decoded);
        Assert.True(red[2] > 240 && red[1] < 10 && red[0] < 10);
        var white = Sample(PhotoImageService.Decode(right));
        Assert.All(white, channel => Assert.True(channel > 240));
    });

    [Fact]
    public void RotateChangesDimensionsAndInvalidImageIsRejected() => RunSta(() =>
    {
        var source = BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgra32, null, new byte[40 * 20 * 4], 40 * 4);
        var rotated = PhotoImageService.Rotate(source);
        Assert.Equal(20, rotated.PixelWidth);
        Assert.Equal(40, rotated.PixelHeight);
        Assert.ThrowsAny<Exception>(() => PhotoImageService.Decode([0, 1, 2]));
    });

    private static byte[] Sample(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        byte[] pixel = new byte[3];
        converted.CopyPixels(new Int32Rect(324, 324, 1, 1), pixel, 3, 0);
        return pixel;
    }

    internal static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
