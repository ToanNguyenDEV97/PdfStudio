using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PdfStudio.App.Services;

public sealed class SavedSignatureItem
{
    public string FilePath { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public byte[] PngBytes { get; init; } = [];
    public BitmapSource PreviewImage { get; init; } = null!;
}

public static class SignatureService
{
    private static readonly string StoreDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PdfStudio",
        "signatures");

    public static List<SavedSignatureItem> LoadSavedSignatures()
    {
        var result = new List<SavedSignatureItem>();
        try
        {
            if (!Directory.Exists(StoreDirectory)) return result;

            var files = Directory.GetFiles(StoreDirectory, "*.png")
                .OrderByDescending(File.GetLastWriteTimeUtc);

            foreach (string file in files)
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(file);
                    BitmapSource preview = CreateBitmapFromBytes(bytes);
                    result.Add(new SavedSignatureItem
                    {
                        FilePath = file,
                        DisplayName = Path.GetFileNameWithoutExtension(file),
                        PngBytes = bytes,
                        PreviewImage = preview
                    });
                }
                catch
                {
                    // Bỏ qua file ảnh lỗi
                }
            }
        }
        catch
        {
            // Bỏ qua lỗi đọc thư mục
        }

        return result;
    }

    public static string? SaveSignature(byte[] pngBytes)
    {
        try
        {
            Directory.CreateDirectory(StoreDirectory);
            string fileName = $"sig_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            string path = Path.Combine(StoreDirectory, fileName);
            File.WriteAllBytes(path, pngBytes);
            return path;
        }
        catch
        {
            return null;
        }
    }

    public static void DeleteSignature(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch
        {
            // Bỏ qua nếu không xóa được
        }
    }

    public static BitmapSource CreateBitmapFromBytes(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = ms;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// Xuất các nét vẽ trên InkCanvas sang PNG trong suốt độ nét cao (mặc định 288 DPI) và tự cắt sát viền.
    /// </summary>
    public static byte[]? RenderInkToPng(StrokeCollection strokes, double scale = 3.0)
    {
        if (strokes.Count == 0) return null;

        Rect bounds = strokes.GetBounds();
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return null;

        const double pad = 8.0;
        double width = bounds.Width + pad * 2;
        double height = bounds.Height + pad * 2;
        double dpi = 96.0 * scale;

        int pixelW = Math.Max(1, (int)Math.Ceiling(width * scale));
        int pixelH = Math.Max(1, (int)Math.Ceiling(height * scale));

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-bounds.Left + pad, -bounds.Top + pad));
            strokes.Draw(dc);
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(pixelW, pixelH, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        return EncodeToPng(rtb);
    }

    /// <summary>
    /// Đọc ảnh chữ ký/hình ảnh, thu gọn kích thước nếu quá lớn, và tùy chọn tách nền trắng thành trong suốt.
    /// </summary>
    public static byte[] ProcessImageToPng(string imagePath, bool removeWhiteBackground, int whiteThreshold = 215, int maxPixelEdge = 1200)
    {
        byte[] rawBytes = File.ReadAllBytes(imagePath);
        BitmapSource source = CreateBitmapFromBytes(rawBytes);

        int maxDim = Math.Max(source.PixelWidth, source.PixelHeight);
        if (maxDim > maxPixelEdge)
        {
            double ratio = (double)maxPixelEdge / maxDim;
            var scaled = new TransformedBitmap(source, new ScaleTransform(ratio, ratio));
            scaled.Freeze();
            source = scaled;
        }

        if (!removeWhiteBackground)
            return EncodeToPng(source);

        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth;
        int h = bgra.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);

        int softRange = 35;
        int softStart = Math.Max(0, whiteThreshold - softRange);
        int minX = w, minY = h, maxX = -1, maxY = -1;

        for (int y = 0; y < h; y++)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < w; x++)
            {
                int idx = rowOffset + x * 4;
                byte b = pixels[idx];
                byte g = pixels[idx + 1];
                byte r = pixels[idx + 2];
                byte a = pixels[idx + 3];

                if (a == 0) continue;

                double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                if (lum >= whiteThreshold)
                {
                    pixels[idx + 3] = 0;
                }
                else if (lum > softStart)
                {
                    double factor = (whiteThreshold - lum) / softRange;
                    pixels[idx + 3] = (byte)Math.Clamp(a * factor, 0, 255);
                }

                if (pixels[idx + 3] > 20)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        BitmapSource processed = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);

        if (maxX >= minX && maxY >= minY)
        {
            const int pad = 6;
            int cx = Math.Max(0, minX - pad);
            int cy = Math.Max(0, minY - pad);
            int cw = Math.Min(w - cx, (maxX - minX + 1) + pad * 2);
            int ch = Math.Min(h - cy, (maxY - minY + 1) + pad * 2);
            processed = new CroppedBitmap(processed, new Int32Rect(cx, cy, cw, ch));
        }

        return EncodeToPng(processed);
    }

    private static byte[] EncodeToPng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}