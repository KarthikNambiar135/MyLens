using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyLens.Services;

public static class ColorPickerHelper
{
    public const int PatchSize = 11;
    public const int HalfPatch = 5;

    public static BitmapSource SamplePixelAndPatch(
        BitmapSource frozenSource,
        int physicalX,
        int physicalY,
        out byte r,
        out byte g,
        out byte b)
    {
        int srcW = frozenSource.PixelWidth;
        int srcH = frozenSource.PixelHeight;
        int cx = Math.Clamp(physicalX, 0, Math.Max(0, srcW - 1));
        int cy = Math.Clamp(physicalY, 0, Math.Max(0, srcH - 1));

        byte[] patch = new byte[PatchSize * PatchSize * 4];
        // Pre-fill dark background for out-of-bounds screen edges
        for (int i = 0; i < patch.Length; i += 4)
        {
            patch[i] = 28;
            patch[i + 1] = 25;
            patch[i + 2] = 24;
            patch[i + 3] = 255;
        }

        int readLeft = Math.Max(0, cx - HalfPatch);
        int readTop = Math.Max(0, cy - HalfPatch);
        int readRight = Math.Min(srcW, cx + HalfPatch + 1);
        int readBottom = Math.Min(srcH, cy + HalfPatch + 1);
        int readW = readRight - readLeft;
        int readH = readBottom - readTop;

        if (readW > 0 && readH > 0)
        {
            int srcStride = readW * 4;
            byte[] buf = new byte[srcStride * readH];
            var crop = new Int32Rect(readLeft, readTop, readW, readH);
            BitmapSource bgraSource = frozenSource.Format == PixelFormats.Bgra32
                ? frozenSource
                : new FormatConvertedBitmap(frozenSource, PixelFormats.Bgra32, null, 0);
            bgraSource.CopyPixels(crop, buf, srcStride, 0);

            for (int row = 0; row < readH; row++)
            {
                int dstY = (readTop + row) - (cy - HalfPatch);
                for (int col = 0; col < readW; col++)
                {
                    int dstX = (readLeft + col) - (cx - HalfPatch);
                    int sIdx = row * srcStride + col * 4;
                    int dIdx = (dstY * PatchSize + dstX) * 4;
                    patch[dIdx] = buf[sIdx];
                    patch[dIdx + 1] = buf[sIdx + 1];
                    patch[dIdx + 2] = buf[sIdx + 2];
                    patch[dIdx + 3] = 255;
                }
            }
        }

        int centerIdx = (HalfPatch * PatchSize + HalfPatch) * 4;
        b = patch[centerIdx];
        g = patch[centerIdx + 1];
        r = patch[centerIdx + 2];

        var bmp = BitmapSource.Create(
            PatchSize,
            PatchSize,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            patch,
            PatchSize * 4);
        bmp.Freeze();
        return bmp;
    }

    public static string FormatHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
    public static string FormatRgb(byte r, byte g, byte b) => $"rgb({r}, {g}, {b})";
}
