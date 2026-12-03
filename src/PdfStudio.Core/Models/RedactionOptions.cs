namespace PdfStudio.Core.Models;

public sealed record RedactionArea(int PageIndex, PdfRect Bounds);

public sealed class RedactionOptions
{
    public IReadOnlyList<RedactionArea> Areas { get; init; } = [];
    public string FillColorHex { get; init; } = "#000000";
    public int RenderDpi { get; init; } = 250;
}