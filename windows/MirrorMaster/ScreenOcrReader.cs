using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace Smz.MirrorMaster;

internal sealed class ScreenOcrReader
{
    private readonly OcrEngine _engine;

    internal ScreenOcrReader()
    {
        _engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"))
            ?? OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException(
                "Windows OCR is unavailable. Install an OCR language pack in Windows Settings.");
    }

    internal async Task<string> ReadAsync(Rectangle screenRegion)
    {
        if (screenRegion.Width is < 120 or > 2400 || screenRegion.Height is < 10 or > 120)
            throw new ArgumentOutOfRangeException(nameof(screenRegion),
                "Select only the SMZDATA row (120–2400 pixels wide and 10–120 pixels high).");

        using var captured = new Bitmap(screenRegion.Width, screenRegion.Height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(captured))
            graphics.CopyFromScreen(screenRegion.Location, Point.Empty, screenRegion.Size, CopyPixelOperation.SourceCopy);

        // Upscaling helps OCR on the small, fixed-width status row rendered by the game UI.
        int width = checked(screenRegion.Width * 2);
        int height = checked(screenRegion.Height * 2);
        using var enlarged = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(enlarged))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(captured, new Rectangle(0, 0, width, height));
        }

        byte[] pixels = CopyPixels(enlarged);
        using SoftwareBitmap softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(pixels),
            BitmapPixelFormat.Bgra8,
            width,
            height,
            BitmapAlphaMode.Ignore);

        var result = await _engine.RecognizeAsync(softwareBitmap);
        return string.Join("\n", result.Lines.Select(line => line.Text));
    }

    private static byte[] CopyPixels(Bitmap bitmap)
    {
        var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = checked(bitmap.Width * 4);
            byte[] bytes = new byte[checked(rowBytes * bitmap.Height)];
            for (int y = 0; y < bitmap.Height; y++)
            {
                IntPtr row = data.Stride >= 0
                    ? IntPtr.Add(data.Scan0, y * data.Stride)
                    : IntPtr.Add(data.Scan0, (bitmap.Height - 1 - y) * -data.Stride);
                Marshal.Copy(row, bytes, y * rowBytes, rowBytes);
            }
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
