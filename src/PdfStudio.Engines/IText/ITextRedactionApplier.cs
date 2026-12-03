using System.Globalization;
using System.Text;
using iText.IO.Image;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using MuPDFCore;
using PdfStudio.Core.Models;
using ITextRect = iText.Kernel.Geom.Rectangle;
using MuRect = MuPDFCore.Rectangle;

namespace PdfStudio.Engines.IText;

internal static class ITextRedactionApplier
{
    private const float MaxRasterEdgePx = 3600f;

    public static void Apply(string inputPath, string outputPath, RedactionOptions options, string? password = null)
    {
        var areasByPage = options.Areas
            .Where(a => a.Bounds.Width > 0.5 && a.Bounds.Height > 0.5)
            .GroupBy(a => a.PageIndex)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Bounds).ToList());

        if (areasByPage.Count == 0)
        {
            File.Copy(inputPath, outputPath, overwrite: true);
            return;
        }

        var (fillR, fillG, fillB) = ParseHexColor(options.FillColorHex);
        float targetDpi = Math.Clamp(options.RenderDpi, 150, 300);

        // Tạo bản sạch trong RAM (giải mã nếu có mật khẩu và gỡ các khung đánh dấu Che phủ cũ nếu từng lưu)
        byte[] cleanPdfBytes = PrepareCleanBytesForRender(inputPath, password);

        using var muContext = new MuPDFContext();
        using var muDoc = new MuPDFDocument(muContext, cleanPdfBytes, InputFileTypes.PDF);

        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(outputPath, CreateWriterProperties(password));
        using var pdfDoc = new PdfDocument(reader, writer);

        int totalPages = pdfDoc.GetNumberOfPages();

        // Gỡ toàn bộ khung đánh dấu Redaction chưa áp dụng trên mọi trang (nếu từng nhấn Ctrl+S trước đó)
        StripDraftRedactionAnnotations(pdfDoc);

        foreach (var (pageIndex, rects) in areasByPage)
        {
            if (pageIndex < 0 || pageIndex >= totalPages || pageIndex >= muDoc.Pages.Count)
                continue;

            MuRect muBounds = muDoc.Pages[pageIndex].Bounds;
            if (muBounds.Width <= 0 || muBounds.Height <= 0)
                continue;

            float zoom = targetDpi / 72f;
            float maxDim = Math.Max(muBounds.Width, muBounds.Height);
            if (maxDim * zoom > MaxRasterEdgePx)
                zoom = Math.Max(1.5f, MaxRasterEdgePx / maxDim);

            RoundedRectangle rounded = muBounds.Round(zoom);
            byte[] bgra = muDoc.Render(pageIndex, muBounds, zoom, PixelFormats.BGRA, true);

            int width = Math.Max(1, rounded.Width);
            int stride = width * 4;
            int height = Math.Max(1, Math.Min(rounded.Height, bgra.Length / stride));

            byte[] rgb = new byte[width * height * 3];
            for (int y = 0; y < height; y++)
            {
                int srcRow = y * stride;
                int dstRow = y * width * 3;
                for (int x = 0; x < width; x++)
                {
                    int s = srcRow + x * 4;
                    int d = dstRow + x * 3;
                    byte a = bgra[s + 3];

                    if (a == 255)
                    {
                        rgb[d] = bgra[s + 2];     // R
                        rgb[d + 1] = bgra[s + 1]; // G
                        rgb[d + 2] = bgra[s];     // B
                    }
                    else if (a == 0)
                    {
                        rgb[d] = 255;
                        rgb[d + 1] = 255;
                        rgb[d + 2] = 255;
                    }
                    else
                    {
                        int invA = 255 - a;
                        rgb[d] = (byte)Math.Min(255, bgra[s + 2] + invA);
                        rgb[d + 1] = (byte)Math.Min(255, bgra[s + 1] + invA);
                        rgb[d + 2] = (byte)Math.Min(255, bgra[s] + invA);
                    }
                }
            }

            // Đốt cứng màu che trực tiếp lên từng pixel nằm trong vùng khoanh
            double scaleX = width / (double)muBounds.Width;
            double scaleY = height / (double)muBounds.Height;

            foreach (var rect in rects)
            {
                int x0 = Math.Clamp((int)Math.Floor(rect.X * scaleX), 0, width);
                int y0 = Math.Clamp((int)Math.Floor(rect.Y * scaleY), 0, height);
                int x1 = Math.Clamp((int)Math.Ceiling((rect.X + rect.Width) * scaleX), 0, width);
                int y1 = Math.Clamp((int)Math.Ceiling((rect.Y + rect.Height) * scaleY), 0, height);

                for (int y = y0; y < y1; y++)
                {
                    int rowOffset = y * width * 3;
                    for (int x = x0; x < x1; x++)
                    {
                        int d = rowOffset + x * 3;
                        rgb[d] = fillR;
                        rgb[d + 1] = fillG;
                        rgb[d + 2] = fillB;
                    }
                }
            }

            // Thay thế sạch luồng nội dung, tài nguyên và annotation của đúng trang bị che (giữ nguyên trang khác và Bookmark)
            PdfPage page = pdfDoc.GetPage(pageIndex + 1);
            foreach (var annot in page.GetAnnotations().ToList())
                page.RemoveAnnotation(annot);

            PdfDictionary pageDict = page.GetPdfObject();
            pageDict.Remove(PdfName.Contents);
            pageDict.Remove(PdfName.Resources);
            pageDict.Remove(PdfName.Annots);
            pageDict.Remove(PdfName.StructParents);
            pageDict.Remove(PdfName.Rotate);
            pageDict.Remove(PdfName.TrimBox);
            pageDict.Remove(PdfName.BleedBox);
            pageDict.Remove(PdfName.ArtBox);

            var newBox = new ITextRect(0, 0, muBounds.Width, muBounds.Height);
            page.SetMediaBox(newBox);
            page.SetCropBox(newBox);

            var freshResources = new PdfResources(new PdfDictionary());
            pageDict.Put(PdfName.Resources, freshResources.GetPdfObject());

            var newContentStream = new PdfStream();
            newContentStream.MakeIndirect(pdfDoc);
            pageDict.Put(PdfName.Contents, newContentStream);

            ImageData imgData = ImageDataFactory.Create(width, height, 3, 8, rgb, null!);
            var canvas = new PdfCanvas(newContentStream, freshResources, pdfDoc);
            canvas.AddImageFittedIntoRectangle(imgData, newBox, false);
        }
    }

    private static byte[] PrepareCleanBytesForRender(string inputPath, string? password)
    {
        using var ms = new MemoryStream();
        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(ms);
        writer.SetCloseStream(false);
        using var doc = new PdfDocument(reader, writer);

        StripDraftRedactionAnnotations(doc);
        doc.Close();
        return ms.ToArray();
    }

    private static void StripDraftRedactionAnnotations(PdfDocument pdfDoc)
    {
        for (int p = 1; p <= pdfDoc.GetNumberOfPages(); p++)
        {
            PdfPage page = pdfDoc.GetPage(p);
            var existing = page.GetAnnotations().ToList();
            foreach (var annot in existing)
            {
                var model = ITextAnnotationSaver.TryReadMetadata(annot.GetPdfObject(), p - 1);
                if (model is { Type: AnnotationType.Redaction })
                    page.RemoveAnnotation(annot);
            }
        }
    }

    private static PdfReader CreateReader(string inputPath, string? password)
    {
        var props = new ReaderProperties();
        if (!string.IsNullOrEmpty(password))
            props.SetPassword(Encoding.UTF8.GetBytes(password));

        var reader = new PdfReader(inputPath, props);
        reader.SetUnethicalReading(true);
        return reader;
    }

    private static WriterProperties CreateWriterProperties(string? password)
    {
        var props = new WriterProperties();
        if (!string.IsNullOrEmpty(password))
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(password);
            props.SetStandardEncryption(
                passBytes,
                passBytes,
                EncryptionConstants.ALLOW_PRINTING | EncryptionConstants.ALLOW_COPY,
                EncryptionConstants.ENCRYPTION_AES_256);
        }
        return props;
    }

    private static (byte R, byte G, byte B) ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return (0, 0, 0);
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length != 6) return (0, 0, 0);

        if (byte.TryParse(clean[0..2], NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, null, out byte b))
        {
            return (r, g, b);
        }

        return (0, 0, 0);
    }
}