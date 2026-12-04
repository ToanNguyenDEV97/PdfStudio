using System.Windows;
using System.Windows.Controls;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Controls;

public sealed class PdfPageSpreadPanel : Panel
{
    public static readonly DependencyProperty LayoutModeProperty =
        DependencyProperty.Register(
            nameof(LayoutMode),
            typeof(PageLayoutMode),
            typeof(PdfPageSpreadPanel),
            new FrameworkPropertyMetadata(
                PageLayoutMode.SinglePage,
                FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty ColumnSpacingProperty =
        DependencyProperty.Register(
            nameof(ColumnSpacing),
            typeof(double),
            typeof(PdfPageSpreadPanel),
            new FrameworkPropertyMetadata(
                16.0,
                FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public PageLayoutMode LayoutMode
    {
        get => (PageLayoutMode)GetValue(LayoutModeProperty);
        set => SetValue(LayoutModeProperty, value);
    }

    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    private readonly List<Rect> _pageRects = [];

    /// <summary>
    /// Trả về khung tọa độ thực tế (Top, Height) của từng trang sau khi xếp bố cục 1 hoặc 2 trang.
    /// </summary>
    public IReadOnlyList<Rect> PageRects => _pageRects;

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0)
            return new Size(0, 0);

        Size childConstraint = new(double.PositiveInfinity, double.PositiveInfinity);
        for (int i = 0; i < count; i++)
            InternalChildren[i].Measure(childConstraint);

        double maxWidth = 0;
        double totalHeight = 0;
        double spacing = ColumnSpacing;

        foreach (var (first, second) in BuildRows(count, LayoutMode))
        {
            Size s1 = InternalChildren[first].DesiredSize;
            if (second >= 0)
            {
                Size s2 = InternalChildren[second].DesiredSize;
                double rowW = s1.Width + spacing + s2.Width;
                double rowH = Math.Max(s1.Height, s2.Height);
                maxWidth = Math.Max(maxWidth, rowW);
                totalHeight += rowH;
            }
            else
            {
                maxWidth = Math.Max(maxWidth, s1.Width);
                totalHeight += s1.Height;
            }
        }

        return new Size(maxWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _pageRects.Clear();
        int count = InternalChildren.Count;
        if (count == 0)
            return finalSize;

        for (int i = 0; i < count; i++)
            _pageRects.Add(Rect.Empty);

        double y = 0;
        double spacing = ColumnSpacing;

        foreach (var (first, second) in BuildRows(count, LayoutMode))
        {
            UIElement c1 = InternalChildren[first];
            Size s1 = c1.DesiredSize;

            if (second >= 0)
            {
                UIElement c2 = InternalChildren[second];
                Size s2 = c2.DesiredSize;

                double rowW = s1.Width + spacing + s2.Width;
                double rowH = Math.Max(s1.Height, s2.Height);
                double startX = Math.Max(0, (finalSize.Width - rowW) / 2.0);

                var r1 = new Rect(startX, y + (rowH - s1.Height) / 2.0, s1.Width, s1.Height);
                var r2 = new Rect(startX + s1.Width + spacing, y + (rowH - s2.Height) / 2.0, s2.Width, s2.Height);

                c1.Arrange(r1);
                c2.Arrange(r2);

                _pageRects[first] = r1;
                _pageRects[second] = r2;
                y += rowH;
            }
            else
            {
                double startX = Math.Max(0, (finalSize.Width - s1.Width) / 2.0);
                var r1 = new Rect(startX, y, s1.Width, s1.Height);

                c1.Arrange(r1);
                _pageRects[first] = r1;
                y += s1.Height;
            }
        }

        return new Size(Math.Max(finalSize.Width, DesiredSize.Width), y);
    }

    public static IEnumerable<(int First, int Second)> BuildRows(int pageCount, PageLayoutMode mode)
    {
        if (pageCount <= 0)
            yield break;

        if (mode == PageLayoutMode.SinglePage)
        {
            for (int i = 0; i < pageCount; i++)
                yield return (i, -1);
            yield break;
        }

        int start = 0;
        if (mode == PageLayoutMode.BookView)
        {
            yield return (0, -1);
            start = 1;
        }

        for (int i = start; i < pageCount; i += 2)
        {
            int second = (i + 1 < pageCount) ? i + 1 : -1;
            yield return (i, second);
        }
    }
}