using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using MahApps.Metro.IconPacks;
using PdfStudio.App.ViewModels;
using PdfStudio.Core.Models;
using System.Windows.Media.Imaging;

namespace PdfStudio.App.Services;

public sealed record PrinterDeviceInfo(
    string Name,
    bool IsDefault,
    bool SupportsDuplex,
    string StatusText);

public static class PdfPrintService
{
    public static IReadOnlyList<PrinterDeviceInfo> GetInstalledPrinters()
    {
        var result = new List<PrinterDeviceInfo>();
        string? defaultName = null;

        try
        {
            using var defaultQueue = LocalPrintServer.GetDefaultPrintQueue();
            defaultName = defaultQueue?.FullName;
        }
        catch { }

        try
        {
            using var server = new LocalPrintServer();
            var queues = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]);

            foreach (PrintQueue queue in queues)
            {
                using (queue)
                {
                    bool supportsDuplex = false;
                    try
                    {
                        var caps = queue.GetPrintCapabilities();
                        supportsDuplex = caps.DuplexingCapability is not null
                            && (caps.DuplexingCapability.Contains(Duplexing.TwoSidedLongEdge)
                                || caps.DuplexingCapability.Contains(Duplexing.TwoSidedShortEdge));
                    }
                    catch { }

                    bool isDefault = string.Equals(queue.FullName, defaultName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(queue.Name, defaultName, StringComparison.OrdinalIgnoreCase);

                    string status = queue.IsOffline ? "Đang ngoại tuyến (Offline)"
                        : queue.IsPaused ? "Đang tạm dừng"
                        : supportsDuplex ? "Sẵn sàng • Hỗ trợ in 2 mặt"
                        : "Sẵn sàng • In 1 mặt";

                    result.Add(new PrinterDeviceInfo(queue.FullName, isDefault, supportsDuplex, status));
                }
            }
        }
        catch { }

        return result
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static void Print(DocumentTabViewModel tab, PrintJobOptions options)
    {
        var targetPages = options.ResolveTargetPageIndices(tab.TotalPages, tab.CurrentPage, out string? error);
        if (error is not null || targetPages.Count == 0)
            throw new InvalidOperationException(error ?? "Không có trang nào để in.");

        using var server = new LocalPrintServer();
        using var queue = ResolvePrintQueue(server, options.PrinterName);

        PrintTicket ticket = BuildValidatedPrintTicket(queue, options);
        Size paperSize = ResolvePaperSizeDip(queue, ticket, options);
        Rect printableRect = ResolvePrintableRect(queue, ticket, paperSize);

        var paginator = new PdfDocumentPaginator(
            tab,
            targetPages,
            options,
            paperSize,
            printableRect);

        var wpfPrintDialog = new PrintDialog
        {
            PrintQueue = queue,
            PrintTicket = ticket
        };

        wpfPrintDialog.PrintDocument(paginator, $"PdfStudio - {tab.FileName}");
    }

    public static FrameworkElement BuildPreviewElement(
        DocumentTabViewModel tab,
        int pageIndex,
        PrintJobOptions options)
    {
        Size paperSize = GetNominalPaperSizeDip(options.PaperSize, options.Orientation, tab.Pages[pageIndex]);
        double margin = 20.0;
        var printableRect = new Rect(
            margin,
            margin,
            Math.Max(60, paperSize.Width - margin * 2),
            Math.Max(60, paperSize.Height - margin * 2));

        return BuildComposedPageVisual(tab, pageIndex, options, paperSize, printableRect, renderDpi: 200.0);
    }

    private static PrintQueue ResolvePrintQueue(LocalPrintServer server, string printerName)
    {
        if (!string.IsNullOrWhiteSpace(printerName))
        {
            var queues = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]);
            foreach (var q in queues)
            {
                if (string.Equals(q.FullName, printerName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(q.Name, printerName, StringComparison.OrdinalIgnoreCase))
                {
                    return q;
                }
                q.Dispose();
            }
        }

        return LocalPrintServer.GetDefaultPrintQueue()
            ?? throw new InvalidOperationException("Không tìm thấy máy in nào được cài đặt trên Windows.");
    }

    private static PrintTicket BuildValidatedPrintTicket(PrintQueue queue, PrintJobOptions options)
    {
        PrintTicket baseTicket = queue.UserPrintTicket?.Clone()
            ?? queue.DefaultPrintTicket?.Clone()
            ?? new PrintTicket();

        var delta = new PrintTicket
        {
            CopyCount = Math.Clamp(options.Copies, 1, 999),
            Duplexing = options.DuplexMode switch
            {
                PrintDuplexMode.TwoSidedLongEdge => Duplexing.TwoSidedLongEdge,
                PrintDuplexMode.TwoSidedShortEdge => Duplexing.TwoSidedShortEdge,
                _ => Duplexing.OneSided
            }
        };

        if (options.PaperSize != PrintPaperSize.PrinterDefault)
        {
            delta.PageMediaSize = options.PaperSize switch
            {
                PrintPaperSize.A4 => new PageMediaSize(PageMediaSizeName.ISOA4),
                PrintPaperSize.A3 => new PageMediaSize(PageMediaSizeName.ISOA3),
                PrintPaperSize.A5 => new PageMediaSize(PageMediaSizeName.ISOA5),
                PrintPaperSize.Letter => new PageMediaSize(PageMediaSizeName.NorthAmericaLetter),
                PrintPaperSize.Legal => new PageMediaSize(PageMediaSizeName.NorthAmericaLegal),
                _ => null
            };
        }

        delta.PageOrientation = options.Orientation switch
        {
            PrintOrientationMode.Portrait => PageOrientation.Portrait,
            PrintOrientationMode.Landscape => PageOrientation.Landscape,
            _ => PageOrientation.Portrait
        };

        try
        {
            var validation = queue.MergeAndValidatePrintTicket(baseTicket, delta);
            return validation.ValidatedPrintTicket ?? baseTicket;
        }
        catch
        {
            return baseTicket;
        }
    }

    private static Size ResolvePaperSizeDip(PrintQueue queue, PrintTicket ticket, PrintJobOptions options)
    {
        double w = ticket.PageMediaSize?.Width ?? 0;
        double h = ticket.PageMediaSize?.Height ?? 0;

        if (w <= 0 || h <= 0)
        {
            try
            {
                var caps = queue.GetPrintCapabilities(ticket);
                w = caps.OrientedPageMediaWidth ?? 0;
                h = caps.OrientedPageMediaHeight ?? 0;
            }
            catch { }
        }

        if (w <= 0 || h <= 0)
            return GetNominalPaperSizeDip(options.PaperSize, options.Orientation, pageForAuto: null);

        bool wantLandscape = ticket.PageOrientation is PageOrientation.Landscape or PageOrientation.ReverseLandscape;
        if (wantLandscape && w < h) (w, h) = (h, w);
        else if (!wantLandscape && w > h) (w, h) = (h, w);

        return new Size(w, h);
    }

    private static Rect ResolvePrintableRect(PrintQueue queue, PrintTicket ticket, Size paperSize)
    {
        try
        {
            var caps = queue.GetPrintCapabilities(ticket);
            if (caps.PageImageableArea is { ExtentWidth: > 40, ExtentHeight: > 40 } area)
            {
                double x = Math.Clamp(area.OriginWidth, 0, paperSize.Width - 40);
                double y = Math.Clamp(area.OriginHeight, 0, paperSize.Height - 40);
                double w = Math.Min(area.ExtentWidth, paperSize.Width - x);
                double h = Math.Min(area.ExtentHeight, paperSize.Height - y);
                return new Rect(x, y, w, h);
            }
        }
        catch { }

        const double safeMargin = 18.0;
        return new Rect(
            safeMargin,
            safeMargin,
            Math.Max(40, paperSize.Width - safeMargin * 2),
            Math.Max(40, paperSize.Height - safeMargin * 2));
    }

    private static Size GetNominalPaperSizeDip(PrintPaperSize paperSize, PrintOrientationMode orientation, PdfPageViewModel? pageForAuto)
    {
        // Kích thước chuẩn tính theo DIP (1 inch = 96 DIP)
        (double w, double h) = paperSize switch
        {
            PrintPaperSize.A3 => (11.69 * 96.0, 16.54 * 96.0),
            PrintPaperSize.A5 => (5.83 * 96.0, 8.27 * 96.0),
            PrintPaperSize.Letter => (8.50 * 96.0, 11.00 * 96.0),
            PrintPaperSize.Legal => (8.50 * 96.0, 14.00 * 96.0),
            _ => (8.27 * 96.0, 11.69 * 96.0) // A4 mặc định
        };

        bool isLandscape = orientation == PrintOrientationMode.Landscape
            || (orientation == PrintOrientationMode.Auto && pageForAuto is not null && pageForAuto.WidthPoints > pageForAuto.HeightPoints);

        return isLandscape ? new Size(h, w) : new Size(w, h);
    }

    private static FrameworkElement BuildComposedPageVisual(
        DocumentTabViewModel tab,
        int pageIndex,
        PrintJobOptions options,
        Size paperSize,
        Rect printableRect,
        double renderDpi)
    {
        var pageVm = tab.Pages[pageIndex];
        double pageW = Math.Max(1, pageVm.WidthPoints);
        double pageH = Math.Max(1, pageVm.HeightPoints);

        // 1. Tạo mặt trang gốc ở hệ tọa độ 72 DPI (khớp tuyệt đối với PdfViewportControl)
        var pageCanvas = new Canvas
        {
            Width = pageW,
            Height = pageH,
            Background = Brushes.White,
            ClipToBounds = true
        };

        // Lớp 1: Ảnh trang PDF từ MuPDF (đã gồm nội dung gốc, Watermark, Chữ ký số, Che vĩnh viễn)
        var renderedBmp = tab.RenderPageForPrint(pageIndex, renderDpi);
        if (renderedBmp is not null)
        {
            var baseImage = new Image
            {
                Source = renderedBmp,
                Width = pageW,
                Height = pageH,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(baseImage, BitmapScalingMode.HighQuality);
            pageCanvas.Children.Add(baseImage);
        }

        // Lớp 2 & 3: Ghi chú (Highlight, Underline, StickyNote, FreeText, Ink, Chữ ký tay/Ảnh) & Văn bản gốc đang sửa
        if (options.IncludeAnnotationsAndEdits)
        {
            foreach (var annot in pageVm.Annotations)
            {
                // Không in các khung nháp đỏ "CHE PHỦ" chưa áp dụng che vĩnh viễn
                if (annot.IsRedaction)
                    continue;

                UIElement? annotVisual = CreateAnnotationVisual(annot);
                if (annotVisual is null) continue;

                Canvas.SetLeft(annotVisual, annot.X);
                Canvas.SetTop(annotVisual, annot.Y);
                pageCanvas.Children.Add(annotVisual);
            }

            foreach (var edit in pageVm.TextEdits)
            {
                UIElement editVisual = CreateTextEditVisual(edit);
                Canvas.SetLeft(editVisual, edit.X);
                Canvas.SetTop(editVisual, edit.Y);
                pageCanvas.Children.Add(editVisual);
            }
        }

        // 2. Xoay tự động trang ngang/dọc cho khớp chiều giấy in khi bật Auto
        bool paperIsPortrait = printableRect.Height >= printableRect.Width;
        bool pageIsLandscape = pageW > pageH;
        bool autoRotate = options.Orientation == PrintOrientationMode.Auto && (paperIsPortrait == pageIsLandscape);

        FrameworkElement orientedContent = pageCanvas;
        if (autoRotate)
        {
            pageCanvas.LayoutTransform = new RotateTransform(90);
        }

        // 3. Đặt vào vùng in theo chế độ tỷ lệ (Vừa trang / Kích thước thực 100%)
        var printableContainer = new Grid
        {
            Width = printableRect.Width,
            Height = printableRect.Height,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(printableRect.X, printableRect.Y, 0, 0)
        };

        if (options.ScaleMode == PrintScaleMode.FitToPage)
        {
            printableContainer.Children.Add(new Viewbox
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = orientedContent
            });
        }
        else
        {
            // Kích thước thực 100%: 1 point PDF = 96 / 72 DIP
            double dipPerPt = 96.0 / 72.0;
            var actualViewbox = new Viewbox
            {
                Stretch = Stretch.Fill,
                Width = (autoRotate ? pageH : pageW) * dipPerPt,
                Height = (autoRotate ? pageW : pageH) * dipPerPt,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = orientedContent
            };
            printableContainer.Children.Add(actualViewbox);
        }

        var rootSheet = new Grid
        {
            Width = paperSize.Width,
            Height = paperSize.Height,
            Background = Brushes.White,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(rootSheet, BitmapScalingMode.HighQuality);
        rootSheet.Children.Add(printableContainer);

        return rootSheet;
    }

    private static UIElement? CreateAnnotationVisual(AnnotationItemViewModel annot)
    {
        if (annot.IsHighlight)
        {
            var host = new Canvas { Width = annot.Width, Height = annot.Height };
            foreach (var q in annot.LocalQuadRects)
            {
                var rect = new Border
                {
                    Width = q.Width,
                    Height = q.Height,
                    Background = annot.HighlightFillBrush,
                    CornerRadius = new CornerRadius(1)
                };
                Canvas.SetLeft(rect, q.X);
                Canvas.SetTop(rect, q.Y);
                host.Children.Add(rect);
            }
            return host;
        }

        if (annot.IsUnderline)
        {
            var host = new Canvas { Width = annot.Width, Height = annot.Height };
            foreach (var q in annot.LocalQuadRects)
            {
                var line = new Border
                {
                    Width = q.Width,
                    Height = q.Height,
                    BorderBrush = annot.AccentBrush,
                    BorderThickness = new Thickness(0, 0, 0, 1.6),
                    Background = Brushes.Transparent
                };
                Canvas.SetLeft(line, q.X);
                Canvas.SetTop(line, q.Y);
                host.Children.Add(line);
            }
            return host;
        }

        if (annot.IsStickyNote)
        {
            return new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(5),
                Background = annot.AccentBrush,
                Child = new PackIconMaterial
                {
                    Kind = PackIconMaterialKind.CommentText,
                    Width = 13,
                    Height = 13,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        if (annot.IsFreeText)
        {
            return new TextBlock
            {
                Width = annot.Width,
                Height = annot.Height,
                Text = annot.TextContent,
                FontFamily = new FontFamily(string.IsNullOrWhiteSpace(annot.FontName) ? "Arial" : annot.FontName),
                FontSize = annot.FontSize,
                FontWeight = annot.FreeTextFontWeight,
                FontStyle = annot.FreeTextFontStyle,
                TextDecorations = annot.FreeTextDecorations,
                Foreground = annot.AccentBrush,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(2)
            };
        }

        if (annot.IsInk && annot.LocalInkPoints is { Count: >= 2 })
        {
            return new Polyline
            {
                Points = new PointCollection(annot.LocalInkPoints),
                Stroke = annot.AccentBrush,
                StrokeThickness = annot.StrokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
        }

        if (annot.IsImage && annot.ImageSource is not null)
        {
            var img = new Image
            {
                Source = annot.ImageSource,
                Width = annot.Width,
                Height = annot.Height,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        return null;
    }

    private static UIElement CreateTextEditVisual(TextEditItemViewModel edit)
    {
        Brush cleanBg = NormalizeNearWhiteBrush(edit.BackgroundBrush);

        var canvas = new Canvas
        {
            Width = edit.Width,
            Height = edit.Height
        };

        var cover = new Border
        {
            Width = edit.CoverWidth,
            Height = edit.CoverHeight,
            Background = cleanBg
        };
        Canvas.SetLeft(cover, edit.CoverOffsetX);
        Canvas.SetTop(cover, edit.CoverOffsetY);
        canvas.Children.Add(cover);

        var textHost = new Grid
        {
            Width = edit.Width,
            Height = edit.Height,
            Background = cleanBg
        };

        textHost.Children.Add(new TextBlock
        {
            Text = edit.TextContent,
            FontFamily = new FontFamily(string.IsNullOrWhiteSpace(edit.FontName) ? "Arial" : edit.FontName),
            FontSize = edit.FontSize,
            LineHeight = edit.LineHeightPx,
            TextAlignment = edit.WpfTextAlignment,
            FontWeight = edit.TextFontWeight,
            FontStyle = edit.TextFontStyle,
            TextDecorations = edit.TextDecorations,
            Foreground = edit.TextBrush,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0),
            Margin = new Thickness(0)
        });

        canvas.Children.Add(textHost);
        return canvas;
    }

    private static Brush NormalizeNearWhiteBrush(Brush brush)
    {
        if (brush is SolidColorBrush scb)
        {
            Color c = scb.Color;
            int maxC = Math.Max(c.R, Math.Max(c.G, c.B));
            int minC = Math.Min(c.R, Math.Min(c.G, c.B));
            if (minC >= 228 && (maxC - minC) <= 14)
                return Brushes.White;
        }
        return brush;
    }
    private static FrameworkElement FlattenVisualToOpaqueSheet(
        FrameworkElement visual,
        Size pageSize,
        double targetDpi)
    {
        visual.Measure(pageSize);
        visual.Arrange(new Rect(new Point(0, 0), pageSize));
        visual.UpdateLayout();

        double dpi = Math.Clamp(targetDpi, 150.0, 300.0);
        double maxDip = Math.Max(pageSize.Width, pageSize.Height);
        if (maxDip > 0 && (maxDip * dpi / 96.0) > 3200.0)
            dpi = Math.Clamp(3200.0 * 96.0 / maxDip, 96.0, dpi);

        int pixelW = Math.Max(1, (int)Math.Round(pageSize.Width * dpi / 96.0));
        int pixelH = Math.Max(1, (int)Math.Round(pageSize.Height * dpi / 96.0));

        var rtb = new RenderTargetBitmap(pixelW, pixelH, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(visual);

        int stride = pixelW * 4;
        byte[] pixels = new byte[stride * pixelH];
        rtb.CopyPixels(pixels, stride, 0);

        // Chuyển sang Bgr32 (không có kênh alpha) để driver in không cắt mảnh quanh vùng chữ sửa
        var opaqueBitmap = BitmapSource.Create(
            pixelW,
            pixelH,
            dpi,
            dpi,
            PixelFormats.Bgr32,
            null,
            pixels,
            stride);
        opaqueBitmap.Freeze();

        var flatImage = new Image
        {
            Source = opaqueBitmap,
            Width = pageSize.Width,
            Height = pageSize.Height,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true
        };
        RenderOptions.SetBitmapScalingMode(flatImage, BitmapScalingMode.HighQuality);

        flatImage.Measure(pageSize);
        flatImage.Arrange(new Rect(new Point(0, 0), pageSize));
        flatImage.UpdateLayout();

        return flatImage;
    }

    private sealed class PdfDocumentPaginator : DocumentPaginator
    {
        private readonly DocumentTabViewModel _tab;
        private readonly IReadOnlyList<int> _targetPageIndices;
        private readonly PrintJobOptions _options;
        private readonly Rect _printableRect;
        private Size _pageSize;

        public PdfDocumentPaginator(
            DocumentTabViewModel tab,
            IReadOnlyList<int> targetPageIndices,
            PrintJobOptions options,
            Size pageSize,
            Rect printableRect)
        {
            _tab = tab;
            _targetPageIndices = targetPageIndices;
            _options = options;
            _pageSize = pageSize;
            _printableRect = printableRect;
        }

        public override bool IsPageCountValid => true;
        public override int PageCount => _targetPageIndices.Count;
        public override IDocumentPaginatorSource? Source => null;

        public override Size PageSize
        {
            get => _pageSize;
            set => _pageSize = value;
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            int pdfPageIndex = _targetPageIndices[pageNumber];
            FrameworkElement visual = BuildComposedPageVisual(
                _tab,
                pdfPageIndex,
                _options,
                _pageSize,
                _printableRect,
                _options.RenderDpi);

            FrameworkElement flatSheet = FlattenVisualToOpaqueSheet(visual, _pageSize, _options.RenderDpi);
            return new DocumentPage(flatSheet, _pageSize, _printableRect, new Rect(_pageSize));
        }
    }
}