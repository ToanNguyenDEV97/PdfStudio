using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Converters;

public sealed class PaperTintImageConverter : IMultiValueConverter
{
    private sealed class CachedTintBitmaps
    {
        public BitmapSource? Sepia;
        public BitmapSource? Night;
    }

    private static readonly ConditionalWeakTable<BitmapSource, CachedTintBitmaps> Cache = new();

    private static readonly byte[] SepiaR = new byte[256];
    private static readonly byte[] SepiaG = new byte[256];
    private static readonly byte[] SepiaB = new byte[256];

    private static readonly byte[] NightR = new byte[256];
    private static readonly byte[] NightG = new byte[256];
    private static readonly byte[] NightB = new byte[256];

    static PaperTintImageConverter()
    {
        // Vàng dịu (Sepia): giấy kem #F6ECD2, mực nâu đậm #2B2118
        // Ban đêm (Night): giấy xám tối #1E222B, chữ trắng dịu #E2E8F0
        for (int i = 0; i < 256; i++)
        {
            SepiaR[i] = (byte)(43 + (i * (246 - 43)) / 255);
            SepiaG[i] = (byte)(33 + (i * (236 - 33)) / 255);
            SepiaB[i] = (byte)(24 + (i * (210 - 24)) / 255);

            NightR[i] = (byte)(226 - (i * (226 - 30)) / 255);
            NightG[i] = (byte)(232 - (i * (232 - 34)) / 255);
            NightB[i] = (byte)(240 - (i * (240 - 43)) / 255);
        }
    }

    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not BitmapSource source)
            return null;

        var mode = values[1] is PaperTintMode m ? m : PaperTintMode.Original;
        if (mode == PaperTintMode.Original)
            return source;

        var entry = Cache.GetOrCreateValue(source);
        if (mode == PaperTintMode.Sepia)
            return entry.Sepia ??= ApplyLut(source, SepiaR, SepiaG, SepiaB);

        return entry.Night ??= ApplyLut(source, NightR, NightG, NightB);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static BitmapSource ApplyLut(BitmapSource source, byte[] rLut, byte[] gLut, byte[] bLut)
    {
        BitmapSource normalized = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int width = normalized.PixelWidth;
        int height = normalized.PixelHeight;
        int stride = width * 4;
        byte[] buffer = new byte[stride * height];

        normalized.CopyPixels(buffer, stride, 0);

        // Thứ tự byte của Bgra32: [0]=B, [1]=G, [2]=R, [3]=A
        for (int i = 0; i < buffer.Length; i += 4)
        {
            buffer[i] = bLut[buffer[i]];
            buffer[i + 1] = gLut[buffer[i + 1]];
            buffer[i + 2] = rLut[buffer[i + 2]];
        }

        var tinted = BitmapSource.Create(
            width,
            height,
            normalized.DpiX > 0 ? normalized.DpiX : 96,
            normalized.DpiY > 0 ? normalized.DpiY : 96,
            PixelFormats.Bgra32,
            null,
            buffer,
            stride);

        tinted.Freeze();
        return tinted;
    }
}