namespace PdfStudio.Core.Models;

public enum WatermarkType
{
    Text,
    Image
}

public enum WatermarkPosition
{
    Center,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public sealed class WatermarkOptions
{
    public WatermarkType Type { get; init; } = WatermarkType.Text;
    public string Text { get; init; } = "NỘI BỘ";
    public string FontName { get; init; } = "Arial";
    public double FontSize { get; init; } = 54.0;
    public string ColorHex { get; init; } = "#B91C1C";
    public byte[]? ImageBytes { get; init; }
    public double ImageScalePercent { get; init; } = 35.0;
    public double Opacity { get; init; } = 0.25;
    public double RotationDegrees { get; init; } = 45.0;
    public WatermarkPosition Position { get; init; } = WatermarkPosition.Center;
    public bool PlaceBehindContent { get; init; }
    public IReadOnlyList<int>? OneBasedPageNumbers { get; init; }
}