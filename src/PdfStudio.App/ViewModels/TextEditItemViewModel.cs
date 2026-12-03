using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfStudio.Core.Models;

namespace PdfStudio.App.ViewModels;

public partial class TextEditItemViewModel : ObservableObject
{
    private bool _hasManualWidth;

    public int PageIndex { get; }
    public PdfRect OriginalBounds { get; }
    public string OriginalText { get; }
    public string BackgroundColorHex { get; }
    public Brush BackgroundBrush { get; }

    [ObservableProperty] private string _textContent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverOffsetX))]
    private double _x;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverOffsetY))]
    private double _y;

    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;

    [ObservableProperty] private string _fontName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineHeightPx))]
    private double _fontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextBrush))]
    private string _colorHex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WpfTextAlignment))]
    private TextHorizontalAlignment _alignment = TextHorizontalAlignment.Left;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextFontWeight))]
    private bool _isBold;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextFontStyle))]
    private bool _isItalic;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextDecorations))]
    private bool _isUnderline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextDecorations))]
    private bool _isStrikethrough;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResizeHandle))]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisplayMode))]
    [NotifyPropertyChangedFor(nameof(IsEditMode))]
    [NotifyPropertyChangedFor(nameof(ShowResizeHandle))]
    private bool _isEditing;

    public double CoverOffsetX => OriginalBounds.X - X - 4.0;
    public double CoverOffsetY => OriginalBounds.Y - Y - 3.0;
    public double CoverWidth => OriginalBounds.Width + 14.0;
    public double CoverHeight => OriginalBounds.Height + 7.0;

    public double LineHeightPx => Math.Max(8, Math.Round(FontSize * 1.18, 2));
    public bool IsDisplayMode => !IsEditing;
    public bool IsEditMode => IsEditing;
    public bool ShowResizeHandle => IsSelected;

    public TextAlignment WpfTextAlignment => Alignment switch
    {
        TextHorizontalAlignment.Center => TextAlignment.Center,
        TextHorizontalAlignment.Right => TextAlignment.Right,
        _ => TextAlignment.Left
    };

    public FontWeight TextFontWeight => IsBold ? FontWeights.Bold : FontWeights.Normal;
    public FontStyle TextFontStyle => IsItalic ? FontStyles.Italic : FontStyles.Normal;

    public TextDecorationCollection? TextDecorations
    {
        get
        {
            if (!IsUnderline && !IsStrikethrough) return null;
            var col = new TextDecorationCollection();
            if (IsUnderline) col.Add(System.Windows.TextDecorations.Underline);
            if (IsStrikethrough) col.Add(System.Windows.TextDecorations.Strikethrough);
            return col;
        }
    }

    public Brush TextBrush => CreateFrozenBrush(ColorHex, Color.FromRgb(17, 24, 39));

    public TextEditItemViewModel(
        int pageIndex,
        PdfRect originalBounds,
        string originalText,
        string fontName,
        double fontSize,
        bool isBold,
        bool isItalic,
        string colorHex = "#111827",
        string backgroundColorHex = "#FFFFFF")
    {
        PageIndex = pageIndex;
        OriginalBounds = originalBounds;
        OriginalText = originalText;
        BackgroundColorHex = backgroundColorHex;
        BackgroundBrush = CreateFrozenBrush(backgroundColorHex, Colors.White);

        _textContent = originalText;
        _x = originalBounds.X;
        _y = originalBounds.Y;
        _width = Math.Max(originalBounds.Width + 10, 42);
        _height = Math.Max(originalBounds.Height + 4, fontSize * 1.35);
        _fontName = fontName;
        _fontSize = Math.Clamp(Math.Round(fontSize, 1), 6, 144);
        _isBold = isBold;
        _isItalic = isItalic;
        _colorHex = colorHex;
    }

    partial void OnTextContentChanged(string value)
    {
        if (_hasManualWidth || string.IsNullOrEmpty(value) || value.Contains('\n'))
            return;

        double estimatedWidth = value.Length * (FontSize * 0.56) + 20;
        if (estimatedWidth > Width)
            Width = Math.Min(estimatedWidth, 540);
    }

    public void MoveTo(double newX, double newY)
    {
        X = newX;
        Y = newY;
    }

    public void ResizeTo(double newW, double newH, bool lockManualWidth = true)
    {
        if (lockManualWidth)
            _hasManualWidth = true;
        Width = Math.Max(28, newW);
        Height = Math.Max(14, newH);
    }

    public TextEditPatch ToPatch() => new()
    {
        PageIndex = PageIndex,
        OriginalBounds = OriginalBounds,
        NewBounds = new PdfRect(X, Y, Width, Height),
        OriginalText = OriginalText,
        NewText = TextContent ?? string.Empty,
        FontName = FontName,
        FontSize = FontSize,
        ColorHex = ColorHex,
        BackgroundColorHex = BackgroundColorHex,
        HorizontalAlignment = Alignment,
        IsBold = IsBold,
        IsItalic = IsItalic,
        IsUnderline = IsUnderline,
        IsStrikethrough = IsStrikethrough
    };

    private static Brush CreateFrozenBrush(string? hex, Color fallback)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(hex) ? "#FFFFFF" : hex);
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        catch
        {
            var b = new SolidColorBrush(fallback);
            b.Freeze();
            return b;
        }
    }
}