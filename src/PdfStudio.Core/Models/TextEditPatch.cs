namespace PdfStudio.Core.Models;

public enum TextHorizontalAlignment
{
    Left,
    Center,
    Right
}

public sealed class TextEditPatch
{
    public int PageIndex { get; init; }
    public required PdfRect OriginalBounds { get; init; }
    public required PdfRect NewBounds { get; init; }
    public string OriginalText { get; init; } = string.Empty;
    public string NewText { get; init; } = string.Empty;

    public string FontName { get; init; } = "Arial";
    public double FontSize { get; init; } = 12;
    public string ColorHex { get; init; } = "#111827";
    public string BackgroundColorHex { get; init; } = "#FFFFFF";
    public TextHorizontalAlignment HorizontalAlignment { get; init; } = TextHorizontalAlignment.Left;

    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public bool IsUnderline { get; init; }
    public bool IsStrikethrough { get; init; }
}