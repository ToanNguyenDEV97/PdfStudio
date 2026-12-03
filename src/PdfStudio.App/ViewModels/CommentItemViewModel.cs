using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfStudio.Core.Models;

namespace PdfStudio.App.ViewModels;

public partial class CommentItemViewModel : ObservableObject
{
    public int PageIndex { get; }
    public int PageNumber => PageIndex + 1;
    public string PageBadge => $"Trang {PageNumber}";
    public string TypeLabel { get; }
    public string FilterGroup { get; }
    public string AuthorLabel { get; }
    public string PreviewText { get; }
    public string SearchableText { get; }
    public Brush AccentBrush { get; }
    public AnnotationItemViewModel? SourceAnnotation { get; }

    public bool IsEditable => SourceAnnotation is not null;
    public bool CanEditText => SourceAnnotation is { IsStickyNote: true } or { IsFreeText: true };

    [ObservableProperty] private bool _isSelected;

    public CommentItemViewModel(AnnotationItemViewModel source)
    {
        SourceAnnotation = source;
        PageIndex = source.PageIndex;
        IsSelected = source.IsSelected;
        AuthorLabel = "PdfStudio";
        AccentBrush = CreateBrush(source.ColorHex);

        (TypeLabel, FilterGroup, string emptyHint) = source.Model.Type switch
        {
            AnnotationType.StickyNote => ("Ghi chú", "Ghi chú", "(Ghi chú trống)"),
            AnnotationType.FreeText => ("Thêm chữ", "Thêm chữ", "(Chưa nhập chữ)"),
            AnnotationType.Highlight => ("Highlight", "Đánh dấu", "(Đánh dấu nổi bật văn bản)"),
            AnnotationType.Underline => ("Gạch dưới", "Đánh dấu", "(Đánh dấu gạch dưới văn bản)"),
            AnnotationType.Ink => ("Vẽ tay", "Vẽ tay & Ảnh", "(Nét vẽ tự do)"),
            AnnotationType.Image => ("Ảnh / Chữ ký", "Vẽ tay & Ảnh", "(Hình ảnh hoặc chữ ký)"),
            AnnotationType.Redaction => ("Che phủ", "Che phủ", "(Vùng đánh dấu chờ che vĩnh viễn)"),
            _ => ("Ghi chú", "Ghi chú", "(Ghi chú)")
        };

        string content = (source.TextContent ?? string.Empty).Trim();
        PreviewText = string.IsNullOrEmpty(content) ? emptyHint : content;
        SearchableText = $"{TypeLabel} {AuthorLabel} {PreviewText} trang {PageNumber}";
    }

    public CommentItemViewModel(PdfExternalComment external)
    {
        SourceAnnotation = null;
        PageIndex = external.PageIndex;
        AuthorLabel = string.IsNullOrWhiteSpace(external.Author) ? "Ghi chú sẵn trong PDF" : external.Author;
        AccentBrush = CreateBrush(external.ColorHex);

        (TypeLabel, FilterGroup, string emptyHint) = external.Subtype switch
        {
            "Text" => ("Ghi chú", "Ghi chú", "(Ghi chú đính kèm)"),
            "FreeText" => ("Văn bản", "Thêm chữ", "(Khung chữ)"),
            "Highlight" => ("Highlight", "Đánh dấu", "(Đánh dấu nổi bật)"),
            "Underline" => ("Gạch dưới", "Đánh dấu", "(Gạch dưới)"),
            "StrikeOut" => ("Gạch ngang", "Đánh dấu", "(Gạch ngang)"),
            "Squiggly" => ("Gạch sóng", "Đánh dấu", "(Gạch sóng)"),
            "Ink" => ("Vẽ tay", "Vẽ tay & Ảnh", "(Nét vẽ tay)"),
            "Stamp" => ("Con dấu", "Vẽ tay & Ảnh", "(Con dấu / Ảnh)"),
            _ => (external.Subtype, "Ghi chú", "(Ghi chú PDF)")
        };

        string content = (external.Content ?? string.Empty).Trim();
        PreviewText = string.IsNullOrEmpty(content) ? emptyHint : content;
        SearchableText = $"{TypeLabel} {AuthorLabel} {PreviewText} trang {PageNumber}";
    }

    private static Brush CreateBrush(string? hex)
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(hex) ? "#64748B" : hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
        catch
        {
            var fallback = new SolidColorBrush(Color.FromRgb(100, 116, 139));
            fallback.Freeze();
            return fallback;
        }
    }
}