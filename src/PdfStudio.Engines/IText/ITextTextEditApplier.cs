using System.Globalization;
using System.Text;
using System.Text.Json;
using iText.IO.Font;
using iText.IO.Font.Constants;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using PdfStudio.Core.Models;
using ITextRect = iText.Kernel.Geom.Rectangle;

namespace PdfStudio.Engines.IText;

internal sealed record PdfTextMaskEntry(double X, double Y, double W, double H, int CutIndex, int Rotation);

internal static class ITextTextEditApplier
{
    internal static readonly PdfName TextMasksKey = new("PdfStudioTextMasks");

    internal static List<PdfTextMaskEntry> ReadPageMasks(PdfPage page)
    {
        try
        {
            string? json = page.GetPdfObject().GetAsString(TextMasksKey)?.ToUnicodeString();
            if (string.IsNullOrWhiteSpace(json)) return [];
            return JsonSerializer.Deserialize<List<PdfTextMaskEntry>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static void Apply(
        string inputPath,
        string outputPath,
        IReadOnlyList<TextEditPatch> edits,
        string? password = null)
    {
        if (edits.Count == 0)
        {
            File.Copy(inputPath, outputPath, overwrite: true);
            return;
        }

        // >>> Đếm số ký tự gốc hiện có trên các trang sắp sửa trước khi ghi đè
        var editedPageIndices = edits.Select(e => e.PageIndex).Distinct().ToList();
        var letterCounts = GetPageLetterCounts(inputPath, password, editedPageIndices);

        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(outputPath, CreateWriterProperties(password));
        using var pdfDoc = new PdfDocument(reader, writer);

        int totalPages = pdfDoc.GetNumberOfPages();
        var fontCache = new Dictionary<string, PdfFont>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in edits.GroupBy(e => e.PageIndex))
        {
            int pageIndex = group.Key;
            if (pageIndex < 0 || pageIndex >= totalPages)
                continue;

            PdfPage page = pdfDoc.GetPage(pageIndex + 1);
            ITextRect crop = page.GetCropBox();
            int rot = ((page.GetRotation() % 360) + 360) % 360;
            bool swapped = rot == 90 || rot == 270;
            double visualH = swapped ? crop.GetWidth() : crop.GetHeight();

            // >>> [VỊ TRÍ 1] Lấy danh sách vùng che cũ của trang trước khi vẽ
            var existingMasks = ReadPageMasks(page);
            int cutIndex = letterCounts.TryGetValue(pageIndex, out int cnt) ? cnt : 0;

            var pdfCanvas = new PdfCanvas(page, wrapOldContent: true);
            pdfCanvas.SaveState();
            ApplyVisualRotationTransform(pdfCanvas, crop, rot);

            foreach (var edit in group)
            {
                // 1. Phủ kín hoàn toàn vùng chữ gốc (bù thêm lề cho dấu tiếng Việt & chữ in đậm)
                var (bgR, bgG, bgB) = ParseHexColor(edit.BackgroundColorHex, fallback: (255, 255, 255));
                float origLeft = (float)(edit.OriginalBounds.X - 4.0);
                float origBottom = (float)(visualH - (edit.OriginalBounds.Y + edit.OriginalBounds.Height) - 4.0);
                float origW = (float)(edit.OriginalBounds.Width + 14.0);
                float origH = (float)(edit.OriginalBounds.Height + 7.0);

                pdfCanvas.SetFillColor(new DeviceRgb(bgR, bgG, bgB));
                pdfCanvas.Rectangle(origLeft, origBottom, origW, origH);
                pdfCanvas.Fill();

                // >>> [VỊ TRÍ 2] Lưu vùng vừa che vào existingMasks để ẩn chữ cũ ở lần sửa sau
                if (cutIndex > 0)
                {
                    existingMasks.Add(new PdfTextMaskEntry(
                        edit.OriginalBounds.X - 4.0,
                        edit.OriginalBounds.Y - 3.0,
                        edit.OriginalBounds.Width + 14.0,
                        edit.OriginalBounds.Height + 7.0,
                        cutIndex,
                        rot));
                }

                if (string.IsNullOrEmpty(edit.NewText))
                    continue;

                // 2. Vẽ từng dòng theo đúng baseline chuẩn của font để không bị nhảy/dịch vị trí
                var (fgR, fgG, fgB) = ParseHexColor(edit.ColorHex, fallback: (17, 24, 39));
                PdfFont font = ResolveFont(fontCache, edit.FontName, edit.IsBold, edit.IsItalic);
                float fontSize = (float)Math.Clamp(edit.FontSize, 6, 144);

                float typoAscender = font.GetFontProgram().GetFontMetrics().GetTypoAscender();
                float ascenderRatio = typoAscender > 0 ? Math.Clamp(typoAscender / 1000f, 0.72f, 0.96f) : 0.86f;
                double firstBaselineVisualY = edit.NewBounds.Y + fontSize * ascenderRatio;
                double lineStep = fontSize * 1.18;

                string[] lines = edit.NewText.Replace("\r\n", "\n").Split('\n');
                var textColor = new DeviceRgb(fgR, fgG, fgB);

                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.Length == 0) continue;

                    float lineWidth = font.GetWidth(line, fontSize);
                    double lineVisualX = edit.HorizontalAlignment switch
                    {
                        TextHorizontalAlignment.Center => edit.NewBounds.X + Math.Max(0, (edit.NewBounds.Width - lineWidth) / 2.0),
                        TextHorizontalAlignment.Right => edit.NewBounds.X + Math.Max(0, edit.NewBounds.Width - lineWidth),
                        _ => edit.NewBounds.X
                    };

                    double lineBaselineVisualY = firstBaselineVisualY + i * lineStep;
                    float pdfBaselineY = (float)(visualH - lineBaselineVisualY);
                    float pdfX = (float)lineVisualX;

                    pdfCanvas.BeginText();
                    pdfCanvas.SetFontAndSize(font, fontSize);
                    pdfCanvas.SetFillColor(textColor);
                    pdfCanvas.SetTextMatrix(pdfX, pdfBaselineY);
                    pdfCanvas.ShowText(line);
                    pdfCanvas.EndText();

                    if (edit.IsUnderline || edit.IsStrikethrough)
                    {
                        pdfCanvas.SetStrokeColor(textColor);
                        pdfCanvas.SetLineWidth(Math.Max(0.6f, fontSize * 0.055f));

                        if (edit.IsUnderline)
                        {
                            float uy = pdfBaselineY - fontSize * 0.14f;
                            pdfCanvas.MoveTo(pdfX, uy);
                            pdfCanvas.LineTo(pdfX + lineWidth, uy);
                            pdfCanvas.Stroke();
                        }

                        if (edit.IsStrikethrough)
                        {
                            float sy = pdfBaselineY + fontSize * 0.28f;
                            pdfCanvas.MoveTo(pdfX, sy);
                            pdfCanvas.LineTo(pdfX + lineWidth, sy);
                            pdfCanvas.Stroke();
                        }
                    }
                }
            }

            pdfCanvas.RestoreState();

            // >>> [VỊ TRÍ 3] Ghi danh sách vùng che vào metadata của trang PDF
            if (existingMasks.Count > 0)
                page.GetPdfObject().Put(TextMasksKey, new PdfString(JsonSerializer.Serialize(existingMasks)));
        }
    }

    private static Dictionary<int, int> GetPageLetterCounts(string inputPath, string? password, IEnumerable<int> pageIndices)
    {
        var counts = new Dictionary<int, int>();
        try
        {
            byte[]? decrypted = null;
            if (!string.IsNullOrEmpty(password))
            {
                using var ms = new MemoryStream();
                using (var r = CreateReader(inputPath, password))
                using (var w = new PdfWriter(ms))
                {
                    w.SetCloseStream(false);
                    using var d = new PdfDocument(r, w);
                }
                decrypted = ms.ToArray();
            }

            using var pigDoc = decrypted is not null
                ? UglyToad.PdfPig.PdfDocument.Open(decrypted)
                : UglyToad.PdfPig.PdfDocument.Open(inputPath);

            foreach (int pageIndex in pageIndices)
            {
                if (pageIndex >= 0 && pageIndex < pigDoc.NumberOfPages)
                    counts[pageIndex] = pigDoc.GetPage(pageIndex + 1).Letters.Count;
            }
        }
        catch { }

        return counts;
    }

    private static void ApplyVisualRotationTransform(PdfCanvas canvas, ITextRect crop, int rot)
    {
        switch (rot)
        {
            case 90:
                canvas.ConcatMatrix(0, 1, -1, 0, crop.GetRight(), crop.GetBottom());
                break;
            case 180:
                canvas.ConcatMatrix(-1, 0, 0, -1, crop.GetRight(), crop.GetTop());
                break;
            case 270:
                canvas.ConcatMatrix(0, -1, 1, 0, crop.GetLeft(), crop.GetTop());
                break;
            default:
                canvas.ConcatMatrix(1, 0, 0, 1, crop.GetLeft(), crop.GetBottom());
                break;
        }
    }

    private static PdfFont ResolveFont(Dictionary<string, PdfFont> cache, string family, bool bold, bool italic)
    {
        string key = $"{family}|{bold}|{italic}";
        if (cache.TryGetValue(key, out var cached))
            return cached;

        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] candidates = GetFontFileCandidates(family, bold, italic);

        PdfFont? loaded = null;
        foreach (string fileName in candidates)
        {
            string fullPath = Path.Combine(fontsDir, fileName);
            if (!File.Exists(fullPath)) continue;

            try
            {
                loaded = PdfFontFactory.CreateFont(
                    fullPath,
                    PdfEncodings.IDENTITY_H,
                    PdfFontFactory.EmbeddingStrategy.PREFER_EMBEDDED);
                break;
            }
            catch { }
        }

        loaded ??= PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
        cache[key] = loaded;
        return loaded;
    }

    private static string[] GetFontFileCandidates(string family, bool bold, bool italic)
    {
        string norm = (family ?? string.Empty).Trim().ToLowerInvariant();

        if (norm.Contains("times"))
        {
            return (bold, italic) switch
            {
                (true, true) => ["timesbi.ttf", "timesbd.ttf", "times.ttf", "arialbi.ttf", "arial.ttf"],
                (true, false) => ["timesbd.ttf", "times.ttf", "arialbd.ttf", "arial.ttf"],
                (false, true) => ["timesi.ttf", "times.ttf", "ariali.ttf", "arial.ttf"],
                _ => ["times.ttf", "arial.ttf"]
            };
        }

        if (norm.Contains("calibri"))
        {
            return (bold, italic) switch
            {
                (true, true) => ["calibriz.ttf", "calibrib.ttf", "calibri.ttf", "arialbi.ttf", "arial.ttf"],
                (true, false) => ["calibrib.ttf", "calibri.ttf", "arialbd.ttf", "arial.ttf"],
                (false, true) => ["calibrii.ttf", "calibri.ttf", "ariali.ttf", "arial.ttf"],
                _ => ["calibri.ttf", "arial.ttf"]
            };
        }

        if (norm.Contains("tahoma"))
        {
            return (bold, italic) switch
            {
                (true, _) => ["tahomabd.ttf", "tahoma.ttf", "arialbd.ttf", "arial.ttf"],
                _ => ["tahoma.ttf", "arial.ttf"]
            };
        }

        if (norm.Contains("segoe"))
        {
            return (bold, italic) switch
            {
                (true, true) => ["segoeuiz.ttf", "segoeuib.ttf", "segoeui.ttf", "arialbi.ttf", "arial.ttf"],
                (true, false) => ["segoeuib.ttf", "segoeui.ttf", "arialbd.ttf", "arial.ttf"],
                (false, true) => ["segoeuii.ttf", "segoeui.ttf", "ariali.ttf", "arial.ttf"],
                _ => ["segoeui.ttf", "arial.ttf"]
            };
        }

        return (bold, italic) switch
        {
            (true, true) => ["arialbi.ttf", "arialbd.ttf", "arial.ttf"],
            (true, false) => ["arialbd.ttf", "arial.ttf"],
            (false, true) => ["ariali.ttf", "arial.ttf"],
            _ => ["arial.ttf", "segoeui.ttf"]
        };
    }

    private static (byte R, byte G, byte B) ParseHexColor(string? hex, (byte R, byte G, byte B) fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length != 6) return fallback;

        if (byte.TryParse(clean[0..2], NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, null, out byte b))
        {
            return (r, g, b);
        }

        return fallback;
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
}