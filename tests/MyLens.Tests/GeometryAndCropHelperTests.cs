using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Services;

namespace MyLens.Tests;

public class GeometryAndCropHelperTests
{
    [Fact]
    public void DipRectToPhysicalCrop_Scales150PercentAndClamps()
    {
        // 1920x1080 physical monitor at 150% DPI = 1280x720 DIP
        var rect = GeometryAndCropHelper.DipRectToPhysicalCrop(
            new Rect(100, 50, 200, 100),
            monitorDipWidth: 1280,
            monitorDipHeight: 720,
            pixelWidth: 1920,
            pixelHeight: 1080);

        Assert.Equal(new Int32Rect(150, 75, 300, 150), rect);
    }

    [Fact]
    public void ComputeDownscaledDimensions_PreservesSmallAndScalesOver1600()
    {
        Assert.Equal((800, 600), GeometryAndCropHelper.ComputeDownscaledDimensions(800, 600));
        Assert.Equal((1600, 800), GeometryAndCropHelper.ComputeDownscaledDimensions(3200, 1600));
        Assert.Equal((900, 1600), GeometryAndCropHelper.ComputeDownscaledDimensions(1800, 3200));
    }

    [Fact]
    public async Task CropDownscaleAndEncodeJpeg_RunsOnBackgroundThreadAndDownscalesOver1600()
    {
        int w = 2400;
        int h = 1200;
        byte[] pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 40;
            pixels[i + 1] = 120;
            pixels[i + 2] = 220;
            pixels[i + 3] = 255;
        }

        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        source.Freeze();

        var result = await Task.Run(() =>
            GeometryAndCropHelper.CropDownscaleAndEncodeJpeg(source, new Int32Rect(0, 0, 2400, 1200)));

        Assert.Equal(2400, result.OriginalWidth);
        Assert.Equal(1200, result.OriginalHeight);
        Assert.Equal(1600, result.EncodedWidth);
        Assert.Equal(800, result.EncodedHeight);
        Assert.Equal("image/jpeg", result.ContentType);
        Assert.Equal("snip.jpg", result.FileName);
        Assert.True(result.ImageBytes.Length > 4);
        // JPEG SOI signature: FF D8
        Assert.Equal(0xFF, result.ImageBytes[0]);
        Assert.Equal(0xD8, result.ImageBytes[1]);
    }

    [Fact]
    public void ComputeFreeformBoundingBox_ClampsAndPadsTightBounds()
    {
        var points = new[]
        {
            new Point(120, 80),
            new Point(240, 150),
            new Point(160, 210),
            new Point(-10, 100)
        };

        Rect box = GeometryAndCropHelper.ComputeFreeformBoundingBox(points, 800, 600);
        Assert.Equal(0, box.X);
        Assert.True(box.Width >= 240);
        Assert.True(box.Y <= 80);
        Assert.True(box.Bottom >= 210);
    }

    [Theory]
    [InlineData(100, 200, 1920, PanelDockSide.Right)]
    [InlineData(1200, 300, 1920, PanelDockSide.Left)]
    public void ChoosePanelDockSide_PicksOppositeSideOfSelection(double x, double width, double monWidth, PanelDockSide expected)
    {
        var side = GeometryAndCropHelper.ChoosePanelDockSide(new Rect(x, 100, width, 200), monWidth);
        Assert.Equal(expected, side);
    }

    [Theory]
    [InlineData("https://www.google.com/search?q=test", true)]
    [InlineData("http://example.com", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("", false)]
    public void IsSafeExternalUrl_AllowsOnlyHttpAndHttps(string url, bool expected)
    {
        Assert.Equal(expected, GeometryAndCropHelper.IsSafeExternalUrl(url));
    }
}
