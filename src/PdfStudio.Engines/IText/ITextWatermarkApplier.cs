using System.Globalization;
using System.Text;
using System.Text.Json;
using iText.IO.Font;
using iText.IO.Font.Constants;
using iText.IO.Image;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using iText.Kernel.Pdf.Extgstate;
using PdfStudio.Core.Models;

namespace PdfStudio.Engines.IText;

internal static class ITextWatermarkApplier
{
    internal static readonly PdfName WatermarkStreamKey = new("PdfStudioWatermark");
    internal static readonly PdfName WatermarkMetaKey = new("PdfStudioWatermarkMeta");
    internal static readonly PdfName WatermarkImageKey = new("PdfStudioWatermarkImage");

    public static void Apply(string inputPath, string outputPath, WatermarkOptions options, string? password = null)
    {
        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(outputPath, CreateWriterProperties(password));
        using var pdfDoc = new PdfDocument(reader, writer);

        // Xóa dấu PdfStudio cũ trước khi vẽ dấu mới để không bao giờ bị chồng lớp
        StripWatermarks(pdfDoc);

        int totalPages = pdfDoc.GetNumberOfPages();
        HashSet<int>? targetPages = options.OneBasedPageNumbers is { Count: > 0 }
            ? [.. options.OneBasedPageNumbers]
            : null;

        PdfFont? font = options.Type == WatermarkType.Text
            ? LoadVietnameseBoldFont(options.FontName)
            : null;

        ImageData? imageData = options.Type == WatermarkType.Image && options.ImageBytes is { Length: > 0 }
            ? ImageDataFactory.Create(options.ImageBytes)
            : null;

        float opacity = (float)Math.Clamp(options.Opacity, 0.05, 1.0);
        double radians = options.RotationDegrees * Math.PI / 180.0;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);
        var (r, g, b) = ParseHexColor(options.ColorHex);
        var rgbColor = new DeviceRgb(r, g, b);

        string[] textLines = options.Type == WatermarkType.Text
            ? (options.Text ?? string.Empty)
                .Replace("\r\n", "\n")
                .Split('\n')
                .Select(l => l.Normalize(NormalizationForm.FormC))
                .ToArray()
            : [];

        for (int p = 1; p <= totalPages; p++)
        {
            if (targetPages is not null && !targetPages.Contains(p))
                continue;

            PdfPage page = pdfDoc.GetPage(p);
            Rectangle crop = page.GetCropBox();
            int rot = ((page.GetRotation() % 360) + 360) % 360;
            bool swapped = rot == 90 || rot == 270;
            float vw = swapped ? crop.GetHeight() : crop.GetWidth();
            float vh = swapped ? crop.GetWidth() : crop.GetHeight();

            var (nx, ny) = GetNormalizedAnchor(options.Position);
            double ax = vw * nx;
            double ay = vh * ny;

            PdfStream stream = options.PlaceBehindContent
                ? page.NewContentStreamBefore()
                : page.NewContentStreamAfter();

            // Đánh dấu riêng stream này thuộc về Watermark của PdfStudio
            stream.Put(WatermarkStreamKey, PdfBoolean.TRUE);

            var canvas = new PdfCanvas(stream, page.GetResources(), pdfDoc);
            canvas.SaveState();

            var gState = new PdfExtGState()
                .SetFillOpacity(opacity)
                .SetStrokeOpacity(opacity);
            canvas.SetExtGState(gState);

            ApplyVisualPageTransform(canvas, crop, rot);
            canvas.ConcatMatrix(cos, sin, -sin, cos, ax, ay);

            if (options.Type == WatermarkType.Text && font is not null && textLines.Length > 0)
            {
                float fontSize = (float)Math.Clamp(options.FontSize, 10, 200);
                float lineHeight = fontSize * 1.22f;
                float totalHeight = textLines.Length * lineHeight;
                float startY = (totalHeight / 2f) - (fontSize * 0.82f);

                canvas.BeginText();
                canvas.SetFontAndSize(font, fontSize);
                canvas.SetFillColor(rgbColor);

                for (int i = 0; i < textLines.Length; i++)
                {
                    string line = textLines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    float textWidth = font.GetWidth(line, fontSize);
                    canvas.SetTextMatrix(-textWidth / 2f, startY - i * lineHeight);
                    canvas.ShowText(line);
                }

                canvas.EndText();
            }
            else if (options.Type == WatermarkType.Image && imageData is not null)
            {
                float natW = imageData.GetWidth();
                float natH = imageData.GetHeight();
                float targetW = (float)(vw * Math.Clamp(options.ImageScalePercent, 10, 95) / 100.0);
                float targetH = natW > 0 ? targetW * (natH / natW) : targetW;

                if (targetH > vh * 0.9f && targetH > 0)
                {
                    float shrink = (vh * 0.9f) / targetH;
                    targetH *= shrink;
                    targetW *= shrink;
                }

                canvas.AddImageFittedIntoRectangle(
                    imageData,
                    new Rectangle(-targetW / 2f, -targetH / 2f, targetW, targetH),
                    false);
            }

            canvas.RestoreState();
        }

        SaveMetadata(pdfDoc, options);
    }

    public static void Remove(string inputPath, string outputPath, string? password = null)
    {
        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(outputPath, CreateWriterProperties(password));
        using var pdfDoc = new PdfDocument(reader, writer);

        StripWatermarks(pdfDoc);
    }

    internal static WatermarkOptions? TryReadMetadata(PdfDocument pdfDoc)
    {
        PdfDictionary catalog = pdfDoc.GetCatalog().GetPdfObject();
        PdfString? metaStr = catalog.GetAsString(WatermarkMetaKey);
        if (metaStr is null) return null;

        try
        {
            var payload = JsonSerializer.Deserialize<WatermarkMetaPayload>(metaStr.ToUnicodeString());
            if (payload is null) return null;

            byte[]? imageBytes = null;
            if (payload.Type == WatermarkType.Image)
                imageBytes = catalog.GetAsStream(WatermarkImageKey)?.GetBytes(true);

            return new WatermarkOptions
            {
                Type = payload.Type,
                Text = payload.Text ?? "NỘI BỘ",
                FontName = payload.FontName ?? "Arial",
                FontSize = payload.FontSize,
                ColorHex = payload.ColorHex ?? "#B91C1C",
                ImageBytes = imageBytes,
                ImageScalePercent = payload.ImageScalePercent,
                Opacity = payload.Opacity,
                RotationDegrees = payload.RotationDegrees,
                Position = payload.Position,
                PlaceBehindContent = payload.PlaceBehindContent,
                OneBasedPageNumbers = payload.OneBasedPageNumbers
            };
        }
        catch
        {
            return null;
        }
    }

    private static void StripWatermarks(PdfDocument pdfDoc)
    {
        int totalPages = pdfDoc.GetNumberOfPages();
        for (int p = 1; p <= totalPages; p++)
        {
            PdfDictionary pageDict = pdfDoc.GetPage(p).GetPdfObject();
            PdfArray? contentsArr = pageDict.GetAsArray(PdfName.Contents);

            if (contentsArr is not null)
            {
                for (int i = contentsArr.Size() - 1; i >= 0; i--)
                {
                    PdfStream? stream = contentsArr.GetAsStream(i);
                    if (stream is not null && stream.ContainsKey(WatermarkStreamKey))
                        contentsArr.Remove(i);
                }

                if (contentsArr.Size() == 0)
                    pageDict.Remove(PdfName.Contents);
            }
            else
            {
                PdfStream? singleStream = pageDict.GetAsStream(PdfName.Contents);
                if (singleStream is not null && singleStream.ContainsKey(WatermarkStreamKey))
                    pageDict.Remove(PdfName.Contents);
            }
        }

        PdfDictionary catalog = pdfDoc.GetCatalog().GetPdfObject();
        catalog.Remove(WatermarkMetaKey);
        catalog.Remove(WatermarkImageKey);
    }

    private static void SaveMetadata(PdfDocument pdfDoc, WatermarkOptions options)
    {
        PdfDictionary catalog = pdfDoc.GetCatalog().GetPdfObject();

        var payload = new WatermarkMetaPayload(
            options.Type,
            options.Text,
            options.FontName,
            options.FontSize,
            options.ColorHex,
            options.ImageScalePercent,
            options.Opacity,
            options.RotationDegrees,
            options.Position,
            options.PlaceBehindContent,
            options.OneBasedPageNumbers?.ToList());

        string json = JsonSerializer.Serialize(payload);
        catalog.Put(WatermarkMetaKey, new PdfString(json, PdfEncodings.UNICODE_BIG));

        if (options.Type == WatermarkType.Image && options.ImageBytes is { Length: > 0 })
        {
            var imgStream = new PdfStream(options.ImageBytes);
            imgStream.SetCompressionLevel(CompressionConstants.DEFAULT_COMPRESSION);
            imgStream.MakeIndirect(pdfDoc);
            catalog.Put(WatermarkImageKey, imgStream);
        }
        else
        {
            catalog.Remove(WatermarkImageKey);
        }
    }

    private static PdfReader CreateReader(string inputPath, string? password)
    {
        var readerProps = new ReaderProperties();
        if (!string.IsNullOrEmpty(password))
            readerProps.SetPassword(Encoding.UTF8.GetBytes(password));

        var reader = new PdfReader(inputPath, readerProps);
        reader.SetUnethicalReading(true);
        return reader;
    }

    private static WriterProperties CreateWriterProperties(string? password)
    {
        var writerProps = new WriterProperties();
        if (!string.IsNullOrEmpty(password))
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(password);
            writerProps.SetStandardEncryption(
                passBytes,
                passBytes,
                EncryptionConstants.ALLOW_PRINTING | EncryptionConstants.ALLOW_COPY,
                EncryptionConstants.ENCRYPTION_AES_256);
        }
        return writerProps;
    }

    private static (double Nx, double Ny) GetNormalizedAnchor(WatermarkPosition pos) => pos switch
    {
        WatermarkPosition.TopLeft => (0.22, 0.86),
        WatermarkPosition.TopRight => (0.78, 0.86),
        WatermarkPosition.BottomLeft => (0.22, 0.14),
        WatermarkPosition.BottomRight => (0.78, 0.14),
        _ => (0.50, 0.50)
    };

    private static void ApplyVisualPageTransform(PdfCanvas canvas, Rectangle crop, int rot)
    {
        double cx = crop.GetLeft();
        double cy = crop.GetBottom();
        double cw = crop.GetWidth();
        double ch = crop.GetHeight();

        switch (rot)
        {
            case 90:
                canvas.ConcatMatrix(0, 1, -1, 0, cx + cw, cy);
                break;
            case 180:
                canvas.ConcatMatrix(-1, 0, 0, -1, cx + cw, cy + ch);
                break;
            case 270:
                canvas.ConcatMatrix(0, -1, 1, 0, cx, cy + ch);
                break;
            default:
                if (Math.Abs(cx) > 0.01 || Math.Abs(cy) > 0.01)
                    canvas.ConcatMatrix(1, 0, 0, 1, cx, cy);
                break;
        }
    }

    private static (float R, float G, float B) ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return (0.72f, 0.11f, 0.11f);
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length != 6) return (0.72f, 0.11f, 0.11f);

        if (byte.TryParse(clean[0..2], NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, null, out byte b))
        {
            return (r / 255f, g / 255f, b / 255f);
        }

        return (0.72f, 0.11f, 0.11f);
    }

    private static PdfFont LoadVietnameseBoldFont(string? fontName)
    {
        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] candidates = fontName?.ToLowerInvariant() switch
        {
            "times new roman" => ["timesbd.ttf", "times.ttf", "arialbd.ttf"],
            "calibri" => ["calibrib.ttf", "calibri.ttf", "arialbd.ttf"],
            "tahoma" => ["tahomabd.ttf", "tahoma.ttf", "arialbd.ttf"],
            "segoe ui" => ["segoeuib.ttf", "segoeui.ttf", "arialbd.ttf"],
            _ => ["arialbd.ttf", "segoeuib.ttf", "arial.ttf"]
        };

        foreach (string file in candidates)
        {
            string fullPath = System.IO.Path.Combine(fontsDir, file);
            if (File.Exists(fullPath))
                return PdfFontFactory.CreateFont(fullPath, PdfEncodings.IDENTITY_H, PdfFontFactory.EmbeddingStrategy.PREFER_EMBEDDED);
        }

        return PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
    }

    private sealed record WatermarkMetaPayload(
        WatermarkType Type,
        string Text,
        string FontName,
        double FontSize,
        string ColorHex,
        double ImageScalePercent,
        double Opacity,
        double RotationDegrees,
        WatermarkPosition Position,
        bool PlaceBehindContent,
        List<int>? OneBasedPageNumbers);
}