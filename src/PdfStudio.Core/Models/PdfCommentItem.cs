namespace PdfStudio.Core.Models;

public sealed record PdfExternalComment(
    int PageIndex,
    string Subtype,
    string Author,
    string Content,
    string ColorHex);