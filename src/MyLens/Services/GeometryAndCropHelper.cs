using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLens.Models;

namespace MyLens.Services;

public enum PanelDockSide
{
    Left,
    Right
}

public static class GeometryAndCropHelper
{
    public const int MaxLensEdgePx = 1600;
    public const int DefaultLensJpegQuality = 85;

    public static Int32Rect DipRectToPhysicalCrop(
        Rect dipSelection,
        double monitorDipWidth,
        double monitorDipHeight,
        int pixelWidth,
        int pixelHeight)
    {
        if (monitorDipWidth <= 0 || monitorDipHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
            return new Int32Rect(0, 0, Math.Max(1, pixelWidth), Math.Max(1, pixelHeight));

        double scaleX = pixelWidth / monitorDipWidth;
        double scaleY = pixelHeight / monitorDipHeight;

        int x = Math.Clamp((int)Math.Round(dipSelection.X * scaleX), 0, Math.Max(0, pixelWidth - 1));
        int y = Math.Clamp((int)Math.Round(dipSelection.Y * scaleY), 0, Math.Max(0, pixelHeight - 1));
        int right = Math.Clamp((int)Math.Round((dipSelection.X + dipSelection.Width) * scaleX), x + 1, pixelWidth);
        int bottom = Math.Clamp((int)Math.Round((dipSelection.Y + dipSelection.Height) * scaleY), y + 1, pixelHeight);

        return new Int32Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }

    public static (int TargetWidth, int TargetHeight) ComputeDownscaledDimensions(
        int width,
        int height,
        int maxEdge = MaxLensEdgePx)
    {
        if (width <= 0 || height <= 0) return (1, 1);
        int longest = Math.Max(width, height);
        if (longest <= maxEdge) return (width, height);

        double ratio = (double)maxEdge / longest;
        int scaledW = Math.Max(1, (int)Math.Round(width * ratio));
        int scaledH = Math.Max(1, (int)Math.Round(height * ratio));
        return (scaledW, scaledH);
    }

    /// <summary>
    /// Extracts raw pixels from a frozen lossless BitmapSource inside physicalCropRect and encodes
    /// to JPEG (~85 quality) on the calling background thread, downscaling crops above 1600 px.
    /// </summary>
    public static EncodedCropResult CropDownscaleAndEncodeJpeg(
        BitmapSource frozenSource,
        Int32Rect physicalCropRect,
        int maxEdge = MaxLensEdgePx,
        int jpegQuality = DefaultLensJpegQuality)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var cropped = new CroppedBitmap(frozenSource, physicalCropRect);
        int origW = cropped.PixelWidth;
        int origH = cropped.PixelHeight;

        var (targetW, targetH) = ComputeDownscaledDimensions(origW, origH, maxEdge);
        BitmapSource toEncode = cropped;

        if (targetW != origW || targetH != origH)
        {
            double sx = (double)targetW / origW;
            double sy = (double)targetH / origH;
            var transformed = new TransformedBitmap(cropped, new ScaleTransform(sx, sy));
            transformed.Freeze();
            toEncode = transformed;
        }

        var encoder = new JpegBitmapEncoder
        {
            QualityLevel = Math.Clamp(jpegQuality, 1, 100)
        };
        encoder.Frames.Add(BitmapFrame.Create(toEncode));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        sw.Stop();

        return new EncodedCropResult(
            ms.ToArray(),
            "image/jpeg",
            "snip.jpg",
            toEncode.PixelWidth,
            toEncode.PixelHeight,
            origW,
            origH,
            sw.Elapsed.TotalMilliseconds);
    }

    public static Rect ComputeFreeformBoundingBox(IReadOnlyList<Point> points, double maxDipW, double maxDipH)
    {
        if (points.Count == 0) return Rect.Empty;

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;

        foreach (var p in points)
        {
            double cx = Math.Clamp(p.X, 0, maxDipW);
            double cy = Math.Clamp(p.Y, 0, maxDipH);
            if (cx < minX) minX = cx;
            if (cy < minY) minY = cy;
            if (cx > maxX) maxX = cx;
            if (cy > maxY) maxY = cy;
        }

        return new Rect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
    }

    public static PanelDockSide ChoosePanelDockSide(Rect selectionDip, double monitorDipWidth)
    {
        double selectionCenterX = selectionDip.X + (selectionDip.Width / 2.0);
        return selectionCenterX > (monitorDipWidth / 2.0)
            ? PanelDockSide.Left
            : PanelDockSide.Right;
    }

    public static bool IsSafeExternalUrl(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        return parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps;
    }
}
