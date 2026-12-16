using System.Windows;
using System.Windows.Media.Imaging;

namespace MyLens.Services;

public static class ClipboardService
{
    public static bool TryCopyCroppedImage(BitmapSource frozenSource, Int32Rect physicalCrop)
    {
        try
        {
            var cropped = new CroppedBitmap(frozenSource, physicalCrop);
            cropped.Freeze();
            Clipboard.SetImage(cropped);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Clipboard copy failed", ex);
            return false;
        }
    }
}
