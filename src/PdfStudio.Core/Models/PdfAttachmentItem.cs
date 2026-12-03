namespace PdfStudio.Core.Models;

public sealed record PdfAttachmentItem(
    string KeyName,
    string FileName,
    string Description,
    long SizeBytes)
{
    public string SizeDisplay => SizeBytes switch
    {
        < 1024 => $"{SizeBytes} B",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:0.#} KB",
        _ => $"{SizeBytes / (1024.0 * 1024.0):0.##} MB"
    };

    public string TooltipText => string.IsNullOrWhiteSpace(Description)
        ? $"{FileName} ({SizeDisplay})"
        : $"{FileName} ({SizeDisplay})\n{Description}";
}