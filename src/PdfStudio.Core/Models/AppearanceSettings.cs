namespace PdfStudio.Core.Models;

public enum PaperTintMode
{
    Original = 0,
    Sepia = 1,
    Night = 2
}

public enum PageLayoutMode
{
    SinglePage = 0,
    TwoPage = 1,
    BookView = 2
}

public sealed class AppearanceSettings
{
    public bool IsDarkMode { get; set; }
    public PaperTintMode PaperTintMode { get; set; } = PaperTintMode.Original;
    public PageLayoutMode PageLayoutMode { get; set; } = PageLayoutMode.SinglePage;
}