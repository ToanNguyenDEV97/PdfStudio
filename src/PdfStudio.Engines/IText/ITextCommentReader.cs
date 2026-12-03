using iText.Kernel.Pdf;
using PdfStudio.Core.Models;

namespace PdfStudio.Engines.IText;

internal static class ITextCommentReader
{
    private static readonly PdfName AuthorKey = new("T");

    private static readonly HashSet<string> IgnoredSubtypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Link", "Widget", "Popup", "PrinterMark", "TrapNet", "Watermark", "Screen", "Movie", "Sound"
    };

    public static List<PdfExternalComment> ReadExternalComments(string filePath, byte[]? decryptedBytes = null)
    {
        var result = new List<PdfExternalComment>();
        try
        {
            using Stream? memStream = decryptedBytes is not null
                ? new MemoryStream(decryptedBytes, writable: false)
                : null;
            using var reader = memStream is not null
                ? new PdfReader(memStream)
                : new PdfReader(filePath);
            reader.SetUnethicalReading(true);

            using var doc = new PdfDocument(reader);
            int totalPages = doc.GetNumberOfPages();

            for (int p = 1; p <= totalPages; p++)
            {
                PdfPage page = doc.GetPage(p);
                foreach (var annot in page.GetAnnotations())
                {
                    PdfDictionary dict = annot.GetPdfObject();
                    if (dict.ContainsKey(ITextAnnotationSaver.StudioMetaKey))
                        continue;

                    string subtype = dict.GetAsName(PdfName.Subtype)?.GetValue() ?? string.Empty;
                    if (string.IsNullOrEmpty(subtype) || IgnoredSubtypes.Contains(subtype))
                        continue;

                    string content = dict.GetAsString(PdfName.Contents)?.ToUnicodeString()?.Trim() ?? string.Empty;
                    string author = dict.GetAsString(AuthorKey)?.ToUnicodeString()?.Trim() ?? string.Empty;
                    string colorHex = ReadColorHex(dict.GetAsArray(PdfName.C), subtype);

                    result.Add(new PdfExternalComment(p - 1, subtype, author, content, colorHex));
                }
            }
        }
        catch
        {
            return [];
        }

        return result;
    }
    internal static List<PdfExternalComment> ReadExternalComments(PdfDocument doc)
    {
        var result = new List<PdfExternalComment>();
        int totalPages = doc.GetNumberOfPages();

        for (int p = 1; p <= totalPages; p++)
        {
            PdfPage page = doc.GetPage(p);
            foreach (var annot in page.GetAnnotations())
            {
                PdfDictionary dict = annot.GetPdfObject();
                if (dict.ContainsKey(ITextAnnotationSaver.StudioMetaKey))
                    continue;

                string subtype = dict.GetAsName(PdfName.Subtype)?.GetValue() ?? string.Empty;
                if (string.IsNullOrEmpty(subtype) || IgnoredSubtypes.Contains(subtype))
                    continue;

                string content = dict.GetAsString(PdfName.Contents)?.ToUnicodeString()?.Trim() ?? string.Empty;
                string author = dict.GetAsString(AuthorKey)?.ToUnicodeString()?.Trim() ?? string.Empty;
                string colorHex = ReadColorHex(dict.GetAsArray(PdfName.C), subtype);

                result.Add(new PdfExternalComment(p - 1, subtype, author, content, colorHex));
            }
        }

        return result;
    }

    private static string ReadColorHex(PdfArray? colorArray, string subtype)
    {
        if (colorArray is not null && colorArray.Size() >= 3)
        {
            float r = colorArray.GetAsNumber(0)?.FloatValue() ?? 0f;
            float g = colorArray.GetAsNumber(1)?.FloatValue() ?? 0f;
            float b = colorArray.GetAsNumber(2)?.FloatValue() ?? 0f;

            byte rb = (byte)Math.Clamp(Math.Round(r * 255f), 0, 255);
            byte gb = (byte)Math.Clamp(Math.Round(g * 255f), 0, 255);
            byte bb = (byte)Math.Clamp(Math.Round(b * 255f), 0, 255);
            return $"#{rb:X2}{gb:X2}{bb:X2}";
        }

        return subtype switch
        {
            "Highlight" => "#FACC15",
            "Underline" => "#16A34A",
            "Text" => "#F59E0B",
            "Ink" => "#B91C1C",
            _ => "#64748B"
        };
    }
}