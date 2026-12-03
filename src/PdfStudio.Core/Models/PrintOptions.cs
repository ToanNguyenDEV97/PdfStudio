namespace PdfStudio.Core.Models;

public enum PrintRangeMode
{
    All,
    CurrentPage,
    CustomRange
}

public enum PrintPageSubset
{
    AllPages,
    OddPagesOnly,
    EvenPagesOnly
}

public enum PrintPaperSize
{
    PrinterDefault,
    A4,
    A3,
    A5,
    Letter,
    Legal
}

public enum PrintDuplexMode
{
    OneSided,
    TwoSidedLongEdge,
    TwoSidedShortEdge
}

public enum PrintOrientationMode
{
    Auto,
    Portrait,
    Landscape
}

public enum PrintScaleMode
{
    FitToPage,
    ActualSize
}

public sealed class PrintJobOptions
{
    public string PrinterName { get; init; } = string.Empty;
    public int Copies { get; init; } = 1;
    public PrintRangeMode RangeMode { get; init; } = PrintRangeMode.All;
    public string CustomRangeText { get; init; } = string.Empty;
    public PrintPageSubset PageSubset { get; init; } = PrintPageSubset.AllPages;
    public PrintPaperSize PaperSize { get; init; } = PrintPaperSize.A4;
    public PrintDuplexMode DuplexMode { get; init; } = PrintDuplexMode.OneSided;
    public PrintOrientationMode Orientation { get; init; } = PrintOrientationMode.Auto;
    public PrintScaleMode ScaleMode { get; init; } = PrintScaleMode.FitToPage;
    public bool IncludeAnnotationsAndEdits { get; init; } = true;
    public double RenderDpi { get; init; } = 240.0;

    public List<int> ResolveTargetPageIndices(int totalPages, int currentOneBasedPage, out string? errorMessage)
    {
        errorMessage = null;
        if (totalPages <= 0)
        {
            errorMessage = "Tài liệu không có trang nào để in.";
            return [];
        }

        List<int> baseIndices;

        switch (RangeMode)
        {
            case PrintRangeMode.CurrentPage:
                baseIndices = [Math.Clamp(currentOneBasedPage, 1, totalPages) - 1];
                break;

            case PrintRangeMode.CustomRange:
                baseIndices = ParseCustomPageRange(CustomRangeText, totalPages, out errorMessage);
                if (errorMessage is not null)
                    return [];
                break;

            default:
                baseIndices = Enumerable.Range(0, totalPages).ToList();
                break;
        }

        var filtered = PageSubset switch
        {
            PrintPageSubset.OddPagesOnly => baseIndices.Where(i => ((i + 1) % 2) == 1).ToList(),
            PrintPageSubset.EvenPagesOnly => baseIndices.Where(i => ((i + 1) % 2) == 0).ToList(),
            _ => baseIndices
        };

        if (filtered.Count == 0)
        {
            errorMessage = PageSubset switch
            {
                PrintPageSubset.OddPagesOnly => "Không có trang lẻ nào trong phạm vi đã chọn.",
                PrintPageSubset.EvenPagesOnly => "Không có trang chẵn nào trong phạm vi đã chọn.",
                _ => "Không có trang hợp lệ nào để in."
            };
        }

        return filtered;
    }

    private static List<int> ParseCustomPageRange(string? input, int maxPage, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            errorMessage = "Vui lòng nhập dải trang cần in (ví dụ: 1-3, 5, 8).";
            return [];
        }

        var result = new List<int>();
        var seen = new HashSet<int>();
        string[] parts = input.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (string part in parts)
        {
            if (part.Contains('-'))
            {
                string[] bounds = part.Split('-', StringSplitOptions.TrimEntries);
                if (bounds.Length != 2
                    || !int.TryParse(bounds[0], out int start)
                    || !int.TryParse(bounds[1], out int end))
                {
                    errorMessage = $"Đoạn \"{part}\" không hợp lệ. Hãy nhập theo dạng 1-3, 5, 8.";
                    return [];
                }

                if (start < 1 || end < 1 || start > maxPage || end > maxPage)
                {
                    errorMessage = $"Số trang trong \"{part}\" vượt quá giới hạn (1–{maxPage}).";
                    return [];
                }

                int step = start <= end ? 1 : -1;
                for (int p = start; step > 0 ? p <= end : p >= end; p += step)
                {
                    int idx = p - 1;
                    if (seen.Add(idx))
                        result.Add(idx);
                }
            }
            else if (int.TryParse(part, out int single))
            {
                if (single < 1 || single > maxPage)
                {
                    errorMessage = $"Trang {single} vượt quá giới hạn (1–{maxPage}).";
                    return [];
                }

                int idx = single - 1;
                if (seen.Add(idx))
                    result.Add(idx);
            }
            else
            {
                errorMessage = $"Đoạn \"{part}\" không hợp lệ. Chỉ nhập số, dấu phẩy và dấu gạch ngang.";
                return [];
            }
        }

        if (result.Count == 0)
            errorMessage = "Không có trang hợp lệ nào được chọn.";

        return result;
    }
}