using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PdfStudio.App.Services;
using PdfStudio.App.ViewModels;
using PdfStudio.App.Views;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Controls;

public partial class PdfViewportControl : UserControl
{
    private AnnotationItemViewModel? _resizingAnnotation;
    private Canvas? _resizeCanvas;
    private Point _resizeStartPoint;
    private double _resizeStartW;
    private double _resizeStartH;

    // Trạng thái Vẽ tự do (Ink)
    private bool _isDrawingInk;
    private int _inkPageIndex = -1;
    private Polyline? _activeInkPolyline;
    private readonly List<PdfPoint> _activeInkPoints = [];

    // Trạng thái khoanh vùng Che phủ (Redaction)
    private bool _isDrawingRedaction;
    private int _redactionPageIndex = -1;
    private Point _redactionStartPoint;
    private Rectangle? _activeRedactionRect;

    // Trạng thái kéo & co giãn khung Sửa văn bản gốc
    private bool _isDraggingTextEdit;
    private TextEditItemViewModel? _draggingTextEdit;
    private Canvas? _draggingTextEditCanvas;
    private Point _dragTextEditStartMouse;
    private double _dragTextEditOrigX;
    private double _dragTextEditOrigY;

    private TextEditItemViewModel? _resizingTextEdit;
    private Canvas? _resizeTextEditCanvas;
    private Point _resizeTextEditStartPoint;
    private double _resizeTextEditStartW;
    private double _resizeTextEditStartH;

    // Trạng thái Kéo di chuyển ghi chú
    private bool _isDraggingAnnotation;
    private AnnotationItemViewModel? _draggingAnnotation;
    private Canvas? _draggingPageCanvas;
    private Point _dragStartMouse;
    private double _dragOrigX;
    private double _dragOrigY;
    private const double PageSpacing = 18.0;
    private const double TopPadding = 20.0;
    private const double ColumnSpacing = 16.0;

    private DocumentTabViewModel? _currentTab;

    // Trạng thái Bàn tay (Panning)
    private bool _isPanning;
    private Point _panStartPoint;
    private double _panStartHOffset;
    private double _panStartVOffset;

    // Trạng thái Bôi đen văn bản
    private bool _isSelectingText;
    private int _selectingPageIndex = -1;
    private int _selectionAnchorCharIndex = -1;
    private IReadOnlyList<PageCharInfo>? _activePageChars;
    // Trạng thái thanh công cụ nổi khi bôi đen chữ
    private Canvas? _miniToolbarPageCanvas;
    private int _miniToolbarPageIndex = -1;
    private PdfRect _miniToolbarSelectionBounds = new(0, 0, 0, 0);
    private List<PdfRect> _miniToolbarSelectionQuads = [];

    public PdfViewportControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => TriggerVisibleRender();
        PreviewKeyDown += OnViewportPreviewKeyDown;
    }
    private void OnViewportPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SelectionMiniToolbar.Visibility == Visibility.Visible)
        {
            _currentTab?.ClearSelection();
            HideSelectionMiniToolbar();
            e.Handled = true;
        }
    }

    public void FocusSearchInput()
    {
        Dispatcher.InvokeAsync(() =>
        {
            SearchInputBox.Focus();
            SearchInputBox.SelectAll();
        });
    }

    private MainViewModel? GetMainVm() => Window.GetWindow(this)?.DataContext as MainViewModel;

    private bool IsHandModeActive()
    {
        var mainVm = GetMainVm();
        return mainVm?.ActiveTool == ViewerToolMode.Hand || Keyboard.IsKeyDown(Key.Space);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        HideSelectionMiniToolbar();
        if (_currentTab is not null)
        {
            _currentTab.ScrollToPageRequested -= OnScrollToPageRequested;
            _currentTab.FitModeRequested -= OnFitModeRequested;
        }

        _currentTab = e.NewValue as DocumentTabViewModel;

        if (_currentTab is not null)
        {
            _currentTab.UpdateDpiScale(VisualTreeHelper.GetDpi(this).DpiScaleX);
            _currentTab.ScrollToPageRequested += OnScrollToPageRequested;
            _currentTab.FitModeRequested += OnFitModeRequested;
            MainScrollViewer.ScrollToVerticalOffset(0);
            Dispatcher.InvokeAsync(TriggerVisibleRender);
        }
    }

    private void OnScrollToPageRequested(int pageIndex)
    {
        if (_currentTab is null || pageIndex < 0 || pageIndex >= _currentTab.Pages.Count)
            return;

        double targetTop = pageIndex == 0 ? 0 : Math.Max(0, GetPageTopOffset(pageIndex) - 12.0);
        MainScrollViewer.ScrollToVerticalOffset(targetTop);
    }

    private void OnFitModeRequested(ZoomFitMode mode)
    {
        if (_currentTab is null || _currentTab.Pages.Count == 0) return;

        int pageIndex = Math.Clamp(_currentTab.CurrentPage - 1, 0, _currentTab.Pages.Count - 1);
        var page = _currentTab.Pages[pageIndex];
        if (page.WidthPoints <= 0 || page.HeightPoints <= 0) return;

        double viewportW = MainScrollViewer.ViewportWidth > 0 ? MainScrollViewer.ViewportWidth : MainScrollViewer.ActualWidth;
        double viewportH = MainScrollViewer.ViewportHeight > 0 ? MainScrollViewer.ViewportHeight : MainScrollViewer.ActualHeight;

        double availWidth = Math.Max(200, viewportW - 64);
        double availHeight = Math.Max(200, viewportH - 52);

        var layoutMode = GetCurrentLayoutMode();
        double refWidthPoints = page.WidthPoints;
        double refHeightPoints = page.HeightPoints;
        double extraGapDip = 0;

        if (layoutMode != PageLayoutMode.SinglePage)
        {
            var row = PdfPageSpreadPanel.BuildRows(_currentTab.Pages.Count, layoutMode)
                .FirstOrDefault(r => r.First == pageIndex || r.Second == pageIndex);

            if (row.Second >= 0)
            {
                var p1 = _currentTab.Pages[row.First];
                var p2 = _currentTab.Pages[row.Second];
                refWidthPoints = p1.WidthPoints + p2.WidthPoints;
                refHeightPoints = Math.Max(p1.HeightPoints, p2.HeightPoints);
                extraGapDip = ColumnSpacing;
            }
            else if (layoutMode == PageLayoutMode.BookView && _currentTab.Pages.Count >= 3)
            {
                // Khi đứng ở trang bìa 1 của Dạng sách, vẫn lấy bề rộng cặp trang 2-3 để lật tiếp không bị tràn ngang
                refWidthPoints = _currentTab.Pages[1].WidthPoints + _currentTab.Pages[2].WidthPoints;
                extraGapDip = ColumnSpacing;
            }
        }

        double usableWidth = Math.Max(200, availWidth - extraGapDip);
        double zoomW = (usableWidth / (refWidthPoints * PdfPageViewModel.DipPerPoint)) * 100.0;
        double zoomH = (availHeight / (refHeightPoints * PdfPageViewModel.DipPerPoint)) * 100.0;

        double targetZoom = mode == ZoomFitMode.FitWidth ? zoomW : Math.Min(zoomW, zoomH);
        _currentTab.ZoomPercent = Math.Clamp(Math.Round(targetZoom), 25, 400);

        if (mode == ZoomFitMode.FitPage)
            Dispatcher.InvokeAsync(() => OnScrollToPageRequested(pageIndex));
    }

    private void MainScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        TriggerVisibleRender();
        UpdateSelectionMiniToolbarPosition();
    }

    private void MainScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_currentTab is null) return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            double step = e.Delta > 0 ? 15 : -15;
            _currentTab.ZoomPercent = Math.Clamp(_currentTab.ZoomPercent + step, 25, 400);
        }
    }

    // =========================================================
    // CÔNG CỤ BÀN TAY (HAND TOOL / GIỮ SPACE KÉO TRANG)
    // =========================================================
    private void MainScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsHandModeActive()) return;

        _isPanning = true;
        _panStartPoint = e.GetPosition(MainScrollViewer);
        _panStartHOffset = MainScrollViewer.HorizontalOffset;
        _panStartVOffset = MainScrollViewer.VerticalOffset;
        MainScrollViewer.Cursor = Cursors.Hand;
        MainScrollViewer.CaptureMouse();
        e.Handled = true;
    }

    private void MainScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;

        Point current = e.GetPosition(MainScrollViewer);
        MainScrollViewer.ScrollToHorizontalOffset(_panStartHOffset - (current.X - _panStartPoint.X));
        MainScrollViewer.ScrollToVerticalOffset(_panStartVOffset - (current.Y - _panStartPoint.Y));
    }

    private void MainScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;

        _isPanning = false;
        MainScrollViewer.ReleaseMouseCapture();
        MainScrollViewer.Cursor = Cursors.Arrow;
    }

    // =========================================================
    // CHỌN CHỮ, GHI CHÚ, CHE PHỦ & SỬA VĂN BẢN TRÊN TRANG PDF
    // =========================================================
    private async void PageOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var mainVm = GetMainVm();
        if (_currentTab is null || mainVm is null || IsHandModeActive()) return;
        if (sender is not Canvas canvas || canvas.Tag is not int pageIndex) return;

        Point pt = e.GetPosition(canvas);
        if (_currentTab.CommitActiveFreeTextEdit())
            return;
        if (_currentTab.CommitActiveTextEdit())
            return;

        _currentTab.SelectTextEdit(null);
        _currentTab.ClearSelection();
        HideSelectionMiniToolbar();
        _currentTab.SelectAnnotation(null);

        switch (mainVm.ActiveTool)
        {
            case ViewerToolMode.SelectText:
            case ViewerToolMode.Highlight:
            case ViewerToolMode.Underline:
            {
                var rawChars = await _currentTab.GetPageCharsAsync(pageIndex);
                var chars = FilterVisibleChars(rawChars, _currentTab.Pages[pageIndex]);
                if (chars.Count == 0) return;

                int hitIndex = FindClosestCharIndex(chars, pt);
                if (hitIndex < 0) return;

                if (mainVm.ActiveTool == ViewerToolMode.SelectText && e.ClickCount == 2)
                {
                    if (SelectWordAroundIndex(pageIndex, chars, hitIndex))
                        ShowSelectionMiniToolbar(canvas, pageIndex);
                    return;
                }

                _isSelectingText = true;
                _selectingPageIndex = pageIndex;
                _selectionAnchorCharIndex = hitIndex;
                _activePageChars = chars;
                canvas.CaptureMouse();
                break;
            }
            case ViewerToolMode.StickyNote:
            {
                string? note = AppDialog.Prompt(
                    "Thêm Sticky Note",
                    "Nhập nội dung ghi chú (Enter để xuống dòng, Ctrl+Enter để lưu):",
                    isMultiline: true);
                if (!string.IsNullOrWhiteSpace(note))
                {
                    _currentTab.AddAnnotation(new PdfAnnotationModel
                    {
                        PageIndex = pageIndex,
                        Type = AnnotationType.StickyNote,
                        Bounds = new PdfRect(pt.X - 11, pt.Y - 11, 22, 22),
                        TextContent = note,
                        ColorHex = _currentTab.SelectedColorHex
                    });
                }
                break;
            }
            case ViewerToolMode.FreeText:
            {
                _currentTab.BeginNewFreeText(pageIndex, pt.X, pt.Y);
                break;
            }
            case ViewerToolMode.Ink:
            {
                _isDrawingInk = true;
                _inkPageIndex = pageIndex;
                _activeInkPoints.Clear();
                _activeInkPoints.Add(new PdfPoint(pt.X, pt.Y));

                _activeInkPolyline = canvas.Children.OfType<Polyline>().LastOrDefault();
                if (_activeInkPolyline is not null)
                {
                    try
                    {
                        _activeInkPolyline.Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_currentTab.SelectedColorHex));
                    }
                    catch { _activeInkPolyline.Stroke = Brushes.Crimson; }

                    _activeInkPolyline.StrokeThickness = _currentTab.SelectedStrokeThickness;
                    _activeInkPolyline.Points = [pt];
                }
                canvas.CaptureMouse();
                break;
            }
            case ViewerToolMode.Redaction:
            {
                _isDrawingRedaction = true;
                _redactionPageIndex = pageIndex;
                _redactionStartPoint = pt;

                _activeRedactionRect = canvas.Children.OfType<Rectangle>().LastOrDefault();
                if (_activeRedactionRect is not null)
                {
                    Canvas.SetLeft(_activeRedactionRect, pt.X);
                    Canvas.SetTop(_activeRedactionRect, pt.Y);
                    _activeRedactionRect.Width = 0;
                    _activeRedactionRect.Height = 0;
                    _activeRedactionRect.Visibility = Visibility.Visible;
                }
                canvas.CaptureMouse();
                break;
            }
            // >>> [BƯỚC 4] Truyền pageVm vào FindEditableTextSegment để lọc bỏ chữ bị phủ trắng
            case ViewerToolMode.EditText:
            {
                var chars = await _currentTab.GetPageCharsAsync(pageIndex);
                if (chars.Count == 0) return;

                var pageVm = _currentTab.Pages[pageIndex];
                var segment = FindEditableTextSegment(chars, pt, pageVm);
                if (segment is null) return;

                string bgHex = SampleBackgroundHex(pageVm, segment.Value.Bounds);

                _currentTab.TryStartEditTextSegment(
                    pageIndex,
                    segment.Value.Bounds,
                    segment.Value.Text,
                    segment.Value.FontName,
                    segment.Value.FontSize,
                    segment.Value.IsBold,
                    segment.Value.IsItalic,
                    bgHex);
                break;
            }
        }
    }

    private void PageOverlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Canvas canvas) return;
        var mainVm = GetMainVm();

        if (_isDrawingRedaction && _activeRedactionRect is not null)
        {
            Point pt = e.GetPosition(canvas);
            double clampedX = Math.Clamp(pt.X, 0, canvas.Width);
            double clampedY = Math.Clamp(pt.Y, 0, canvas.Height);

            double x = Math.Min(_redactionStartPoint.X, clampedX);
            double y = Math.Min(_redactionStartPoint.Y, clampedY);
            double w = Math.Abs(clampedX - _redactionStartPoint.X);
            double h = Math.Abs(clampedY - _redactionStartPoint.Y);

            Canvas.SetLeft(_activeRedactionRect, x);
            Canvas.SetTop(_activeRedactionRect, y);
            _activeRedactionRect.Width = w;
            _activeRedactionRect.Height = h;
            return;
        }

        if (_isDrawingInk && _activeInkPolyline is not null)
        {
            Point pt = e.GetPosition(canvas);
            var last = _activeInkPoints[^1];
            if ((pt.X - last.X) * (pt.X - last.X) + (pt.Y - last.Y) * (pt.Y - last.Y) >= 2.25)
            {
                _activeInkPoints.Add(new PdfPoint(pt.X, pt.Y));
                _activeInkPolyline.Points.Add(pt);
            }
            return;
        }

        if (!_isSelectingText)
        {
            canvas.Cursor = IsHandModeActive() ? Cursors.Hand
                : mainVm?.ActiveTool is ViewerToolMode.SelectText or ViewerToolMode.Highlight or ViewerToolMode.Underline or ViewerToolMode.EditText ? Cursors.IBeam
                : mainVm?.ActiveTool is ViewerToolMode.Ink or ViewerToolMode.StickyNote or ViewerToolMode.FreeText or ViewerToolMode.Redaction ? Cursors.Cross
                : Cursors.Arrow;
            return;
        }

        if (_currentTab is null || _activePageChars is null || _activePageChars.Count == 0) return;

        Point currentPt = e.GetPosition(canvas);
        int currentIndex = FindClosestCharIndex(_activePageChars, currentPt);
        if (currentIndex < 0) return;

        int from = Math.Min(_selectionAnchorCharIndex, currentIndex);
        int to = Math.Max(_selectionAnchorCharIndex, currentIndex);

        var rects = DocumentTabViewModel.MergeCharRectsByLine(_activePageChars, from, to);
        var sb = new StringBuilder(to - from + 1);
        for (int i = from; i <= to; i++)
            sb.Append(_activePageChars[i].Character);

        _currentTab.ApplySelection(_selectingPageIndex, rects, sb.ToString());
    }

    private void PageOverlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var mainVm = GetMainVm();

        if (_isDrawingRedaction)
        {
            _isDrawingRedaction = false;
            if (sender is Canvas redactCanvas) redactCanvas.ReleaseMouseCapture();

            if (_activeRedactionRect is not null)
            {
                double x = Canvas.GetLeft(_activeRedactionRect);
                double y = Canvas.GetTop(_activeRedactionRect);
                double w = _activeRedactionRect.Width;
                double h = _activeRedactionRect.Height;

                _activeRedactionRect.Visibility = Visibility.Collapsed;
                _activeRedactionRect.Width = 0;
                _activeRedactionRect.Height = 0;
                _activeRedactionRect = null;

                if (_currentTab is not null && w >= 6 && h >= 6)
                {
                    _currentTab.AddAnnotation(new PdfAnnotationModel
                    {
                        PageIndex = _redactionPageIndex,
                        Type = AnnotationType.Redaction,
                        Bounds = new PdfRect(x, y, w, h),
                        ColorHex = "#DC2626"
                    });
                }
            }
            return;
        }

        if (_isDrawingInk)
        {
            _isDrawingInk = false;
            if (sender is Canvas inkCanvas) inkCanvas.ReleaseMouseCapture();
            _activeInkPolyline?.Points.Clear();

            if (_currentTab is not null && _activeInkPoints.Count >= 2)
            {
                double pad = Math.Max(4, _currentTab.SelectedStrokeThickness);
                double minX = _activeInkPoints.Min(p => p.X) - pad;
                double minY = _activeInkPoints.Min(p => p.Y) - pad;
                double maxX = _activeInkPoints.Max(p => p.X) + pad;
                double maxY = _activeInkPoints.Max(p => p.Y) + pad;

                _currentTab.AddAnnotation(new PdfAnnotationModel
                {
                    PageIndex = _inkPageIndex,
                    Type = AnnotationType.Ink,
                    Bounds = new PdfRect(minX, minY, maxX - minX, maxY - minY),
                    InkPoints = [.. _activeInkPoints],
                    ColorHex = _currentTab.SelectedColorHex,
                    StrokeThickness = _currentTab.SelectedStrokeThickness
                });
            }
            _activeInkPoints.Clear();
            return;
        }

        if (!_isSelectingText) return;
        _isSelectingText = false;
        Canvas? canvas = sender as Canvas;
        canvas?.ReleaseMouseCapture();

        if (_currentTab is null || _selectingPageIndex < 0 || _selectingPageIndex >= _currentTab.Pages.Count)
            return;

        var pageVm = _currentTab.Pages[_selectingPageIndex];
        if (pageVm.SelectionRects.Count == 0)
            return;

        // Nếu đang bật công cụ Highlight hoặc Gạch dưới -> tạo ngay ghi chú
        if (mainVm?.ActiveTool is ViewerToolMode.Highlight or ViewerToolMode.Underline)
        {
            var quads = pageVm.SelectionRects
                .Select(r => new PdfRect(r.X, r.Y, r.Width, r.Height))
                .ToList();

            double minX = quads.Min(r => r.X);
            double minY = quads.Min(r => r.Y);
            double maxX = quads.Max(r => r.X + r.Width);
            double maxY = quads.Max(r => r.Y + r.Height);

            _currentTab.AddAnnotation(new PdfAnnotationModel
            {
                PageIndex = _selectingPageIndex,
                Type = mainVm.ActiveTool == ViewerToolMode.Underline ? AnnotationType.Underline : AnnotationType.Highlight,
                Bounds = new PdfRect(minX, minY, maxX - minX, maxY - minY),
                QuadRects = quads,
                ColorHex = _currentTab.SelectedColorHex,
                StrokeThickness = _currentTab.SelectedStrokeThickness
            });
            _currentTab.ClearSelection();
            return;
        }

        // Ở chế độ Chọn chữ (SelectText) -> hiện Floating Mini Toolbar ngay trên vùng chọn
        if (mainVm?.ActiveTool == ViewerToolMode.SelectText && canvas is not null)
        {
            ShowSelectionMiniToolbar(canvas, _selectingPageIndex);
        }
    }

    // =========================================================
    // CHỌN, KÉO DI CHUYỂN VÀ NHÁY ĐÚP SỬA GHI CHÚ
    // =========================================================
    private void Annotation_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_currentTab is null || IsHandModeActive()) return;
        if (sender is not FrameworkElement el || el.DataContext is not AnnotationItemViewModel annot) return;
        if (annot.IsEditing) return;

        _currentTab.SelectAnnotation(annot);
        e.Handled = true;

        if (e.ClickCount == 2)
        {
            if (annot.IsFreeText)
            {
                _currentTab.BeginEditFreeText(annot);
                return;
            }

            if (annot.IsStickyNote)
            {
                string? updated = AppDialog.Prompt(
                    "Sửa nội dung Sticky Note",
                    "Cập nhật nội dung (Enter để xuống dòng, Ctrl+Enter để lưu):",
                    annot.TextContent,
                    isMultiline: true);
                if (!string.IsNullOrWhiteSpace(updated))
                    _currentTab.UpdateAnnotationText(annot, updated);
                return;
            }
        }

        _draggingPageCanvas = FindAncestorPageCanvas(el);
        if (_draggingPageCanvas is null) return;

        _isDraggingAnnotation = true;
        _draggingAnnotation = annot;
        _dragStartMouse = e.GetPosition(_draggingPageCanvas);
        _dragOrigX = annot.X;
        _dragOrigY = annot.Y;
        el.CaptureMouse();
    }

    private void Annotation_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingAnnotation || _draggingAnnotation is null || _draggingPageCanvas is null) return;

        Point current = e.GetPosition(_draggingPageCanvas);
        double newX = Math.Max(0, _dragOrigX + (current.X - _dragStartMouse.X));
        double newY = Math.Max(0, _dragOrigY + (current.Y - _dragStartMouse.Y));
        _draggingAnnotation.MoveTo(newX, newY);
    }

    private void Annotation_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingAnnotation || _draggingAnnotation is null) return;

        _isDraggingAnnotation = false;
        if (sender is FrameworkElement el) el.ReleaseMouseCapture();

        _currentTab?.RecordAnnotationMove(_draggingAnnotation, _dragOrigX, _dragOrigY, _draggingAnnotation.X, _draggingAnnotation.Y);
        _draggingAnnotation = null;
        _draggingPageCanvas = null;
    }

    private void InlineFreeTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.InvokeAsync(() =>
            {
                tb.Focus();
                Keyboard.Focus(tb);
                tb.CaretIndex = tb.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void InlineFreeTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is AnnotationItemViewModel annot)
            _currentTab?.CommitFreeTextEdit(annot, cancel: false);
    }

    private void InlineFreeTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.DataContext is not AnnotationItemViewModel annot) return;

        if (e.Key == Key.Escape)
        {
            _currentTab?.CommitFreeTextEdit(annot, cancel: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _currentTab?.CommitFreeTextEdit(annot, cancel: false);
            e.Handled = true;
        }
    }

    private static Canvas? FindAncestorPageCanvas(DependencyObject child)
    {
        DependencyObject? current = VisualTreeHelper.GetParent(child);
        while (current is not null)
        {
            if (current is Canvas canvas && canvas.Tag is int)
                return canvas;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void ContextCopy_Click(object sender, RoutedEventArgs e) =>
        _currentTab?.CopySelectedText();

    private static int FindClosestCharIndex(IReadOnlyList<PageCharInfo> chars, Point pt)
    {
        int bestIndex = -1;
        double bestDistSq = double.MaxValue;

        for (int i = 0; i < chars.Count; i++)
        {
            var b = chars[i].Bounds;
            if (b.Width <= 0 || chars[i].Character == '\n') continue;

            if (pt.X >= b.X && pt.X <= b.X + b.Width && pt.Y >= b.Y && pt.Y <= b.Y + b.Height)
                return i;

            double cx = b.X + b.Width / 2.0;
            double cy = b.Y + b.Height / 2.0;
            double dx = pt.X - cx;
            double dy = (pt.Y - cy) * 2.5;
            double distSq = dx * dx + dy * dy;

            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestIndex = i;
            }
        }

        return bestDistSq <= 45 * 45 ? bestIndex : -1;
    }
    private static IReadOnlyList<PageCharInfo> FilterVisibleChars(
        IReadOnlyList<PageCharInfo> chars,
        PdfPageViewModel pageVm)
    {
        if (chars.Count == 0
            || pageVm.PageImage is not BitmapSource bmp
            || pageVm.WidthPoints <= 0
            || pageVm.HeightPoints <= 0
            || bmp.Format.BitsPerPixel != 32)
        {
            return chars;
        }

        try
        {
            int bw = bmp.PixelWidth;
            int bh = bmp.PixelHeight;
            int stride = bw * 4;
            byte[] pixels = new byte[stride * bh];
            bmp.CopyPixels(pixels, stride, 0);

            double sx = bw / pageVm.WidthPoints;
            double sy = bh / pageVm.HeightPoints;

            bool HasInk(PdfRect b)
            {
                int x0 = Math.Clamp((int)Math.Floor(b.X * sx) - 1, 0, bw - 1);
                int x1 = Math.Clamp((int)Math.Ceiling((b.X + b.Width) * sx) + 1, 0, bw - 1);
                int y0 = Math.Clamp((int)Math.Floor(b.Y * sy) - 1, 0, bh - 1);
                int y1 = Math.Clamp((int)Math.Ceiling((b.Y + b.Height) * sy) + 1, 0, bh - 1);

                int minLum = 255;
                int maxLum = 0;

                for (int py = y0; py <= y1; py++)
                {
                    int rowOffset = py * stride;
                    for (int px = x0; px <= x1; px++)
                    {
                        int idx = rowOffset + px * 4;
                        byte a = pixels[idx + 3];
                        int r = a < 180 ? 255 : pixels[idx + 2];
                        int g = a < 180 ? 255 : pixels[idx + 1];
                        int bl = a < 180 ? 255 : pixels[idx];
                        int lum = (r * 299 + g * 587 + bl * 114) / 1000;

                        if (lum < minLum) minLum = lum;
                        if (lum > maxLum) maxLum = lum;
                        if (maxLum - minLum >= 22)
                            return true;
                    }
                }

                return false;
            }

            var filtered = new List<PageCharInfo>(chars.Count);
            bool lineHasVisible = false;

            for (int i = 0; i < chars.Count; i++)
            {
                var c = chars[i];
                if (c.Character == '\n')
                {
                    if (lineHasVisible)
                    {
                        filtered.Add(c);
                        lineHasVisible = false;
                    }
                    continue;
                }

                if (char.IsWhiteSpace(c.Character))
                {
                    if (lineHasVisible && filtered.Count > 0 && filtered[^1].Character != ' ')
                        filtered.Add(c);
                    continue;
                }

                if (HasInk(c.Bounds))
                {
                    filtered.Add(c);
                    lineHasVisible = true;
                }
            }

            return filtered;
        }
        catch
        {
            return chars;
        }
    }

    // =========================================================
    // PHÍM TẮT THANH TÌM KIẾM
    // =========================================================
    private async void SearchInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        var mainVm = GetMainVm();
        if (mainVm is null) return;

        if (e.Key == Key.Escape)
        {
            mainVm.CloseSearchBarCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (string.IsNullOrEmpty(_currentTab?.SearchStatusText))
                await mainVm.ExecuteSearchCommand.ExecuteAsync(null);
            else if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                mainVm.FindPreviousCommand.Execute(null);
            else
                mainVm.FindNextCommand.Execute(null);

            e.Handled = true;
        }
    }

   private void TriggerVisibleRender()
    {
        if (_currentTab is null || _currentTab.Pages.Count == 0) return;

        double viewTop = MainScrollViewer.VerticalOffset;
        double viewBottom = viewTop + Math.Max(MainScrollViewer.ViewportHeight, 700);
        double viewCenter = (viewTop + viewBottom) / 2.0;

        var bounds = BuildPageVerticalBounds();
        if (bounds.Count == 0) return;

        int firstVisible = int.MaxValue;
        int lastVisible = -1;
        int centerPage = 0;
        double bestCenterDist = double.MaxValue;

        foreach (var b in bounds)
        {
            if (b.Bottom >= viewTop && b.Top <= viewBottom)
            {
                if (b.PageIndex < firstVisible) firstVisible = b.PageIndex;
                if (b.PageIndex > lastVisible) lastVisible = b.PageIndex;
            }

            double rowMid = (b.Top + b.Bottom) / 2.0;
            double dist = Math.Abs(rowMid - viewCenter);
            // Dùng dấu < (không dùng <=) để khi 2 trang cùng 1 hàng có khoảng cách bằng nhau thì ưu tiên trang bên trái
            if (dist < bestCenterDist)
            {
                bestCenterDist = dist;
                centerPage = b.PageIndex;
            }
        }

        if (firstVisible == int.MaxValue || lastVisible < 0)
        {
            firstVisible = 0;
            lastVisible = 0;
        }

        if (_currentTab.CurrentPage != centerPage + 1)
            _currentTab.CurrentPage = centerPage + 1;

        _ = _currentTab.RequestVisiblePagesAsync(firstVisible, lastVisible);
    }

    private void ResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement handle || handle.DataContext is not AnnotationItemViewModel annot)
            return;

        Canvas? pageCanvas = FindPageOverlayCanvas(handle);
        if (pageCanvas is null) return;

        _resizingAnnotation = annot;
        _resizeCanvas = pageCanvas;
        _resizeStartPoint = e.GetPosition(pageCanvas);
        _resizeStartW = annot.Width;
        _resizeStartH = annot.Height;

        handle.CaptureMouse();
        e.Handled = true;
    }

    private void ResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizingAnnotation is null || _resizeCanvas is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point pos = e.GetPosition(_resizeCanvas);
        double dx = pos.X - _resizeStartPoint.X;
        double dy = pos.Y - _resizeStartPoint.Y;

        bool lockAspect = _resizingAnnotation.IsImage
                       && (Keyboard.Modifiers & ModifierKeys.Shift) == 0
                       && _resizeStartW > 0
                       && _resizeStartH > 0;

        double newW = Math.Max(24, _resizeStartW + dx);
        double newH = lockAspect
            ? Math.Max(16, newW / (_resizeStartW / _resizeStartH))
            : Math.Max(18, _resizeStartH + dy);

        double maxW = Math.Max(24, _resizeCanvas.Width - _resizingAnnotation.X);
        double maxH = Math.Max(16, _resizeCanvas.Height - _resizingAnnotation.Y);

        if (lockAspect)
        {
            double aspect = _resizeStartW / _resizeStartH;
            if (newW > maxW) { newW = maxW; newH = newW / aspect; }
            if (newH > maxH) { newH = maxH; newW = newH * aspect; }
        }
        else
        {
            newW = Math.Min(newW, maxW);
            newH = Math.Min(newH, maxH);
        }

        _resizingAnnotation.ResizeTo(newW, newH);
        e.Handled = true;
    }

    private void ResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizingAnnotation is null) return;

        if (sender is FrameworkElement handle)
            handle.ReleaseMouseCapture();

        if (DataContext is DocumentTabViewModel tab)
        {
            tab.RecordAnnotationResize(
                _resizingAnnotation,
                _resizeStartW,
                _resizeStartH,
                _resizingAnnotation.Width,
                _resizingAnnotation.Height);
        }

        _resizingAnnotation = null;
        _resizeCanvas = null;
        e.Handled = true;
    }

    private static Canvas? FindPageOverlayCanvas(DependencyObject start)
    {
        DependencyObject? current = start;
        while (current is not null)
        {
            if (current is Canvas canvas && canvas.Tag is int)
                return canvas;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    // =========================================================
    // SỬA VĂN BẢN GỐC (TÁCH DÒNG, LẤY MẪU MÀU NỀN & SMART SNAP)
    // =========================================================
    private readonly record struct DetectedTextSegment(
        PdfRect Bounds,
        string Text,
        string FontName,
        double FontSize,
        bool IsBold,
        bool IsItalic);

    // >>> [BƯỚC 4] Duyệt ngược từ lớp mới nhất + kiểm tra có nét mực thật tại điểm bấm
    private static DetectedTextSegment? FindEditableTextSegment(
        IReadOnlyList<PageCharInfo> chars,
        Point clickPt,
        PdfPageViewModel pageVm)
    {
        // 1. Tách các dòng / cột độc lập
        var rawSegments = new List<List<PageCharInfo>>();
        var current = new List<PageCharInfo>();

        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c.Character == '\n')
            {
                if (current.Count > 0)
                {
                    rawSegments.Add(current);
                    current = [];
                }
                continue;
            }

            if (current.Count > 0)
            {
                var prev = current[^1];
                double gap = c.Bounds.X - (prev.Bounds.X + prev.Bounds.Width);
                double colBreak = Math.Max(22.0, Math.Max(c.FontSize, prev.FontSize) * 2.6);
                if (gap > colBreak || gap < -Math.Max(12.0, prev.FontSize * 1.5))
                {
                    rawSegments.Add(current);
                    current = [];
                }
            }

            current.Add(c);
        }

        if (current.Count > 0)
            rawSegments.Add(current);

        // Tính khung bao & thông số cơ bản cho từng dòng
        var lineInfos = new List<(List<PageCharInfo> Chars, PdfRect Bounds, double FontSize, string FontName)>();
        foreach (var seg in rawSegments)
        {
            var visible = seg.Where(c => c.Bounds.Width > 0 && c.Bounds.Height > 0).ToList();
            if (visible.Count == 0) continue;

            double minX = visible.Min(c => c.Bounds.X);
            double minY = visible.Min(c => c.Bounds.Y);
            double maxX = visible.Max(c => c.Bounds.X + c.Bounds.Width);
            double maxY = visible.Max(c => c.Bounds.Y + c.Bounds.Height);

            var nonSpace = visible.Where(c => !char.IsWhiteSpace(c.Character)).ToList();
            var sampleSet = nonSpace.Count > 0 ? nonSpace : visible;

            double metaSize = sampleSet.Select(c => c.FontSize).OrderBy(sz => sz).ElementAt(sampleSet.Count / 2);
            double visualHeight = sampleSet.Select(c => c.Bounds.Height).OrderBy(h => h).ElementAt(sampleSet.Count / 2);
            // Nếu metadata FontSize nhỏ bất thường so với chiều cao thực tế trên trang -> dùng chiều cao thực tế
            double effectiveSize = (metaSize < visualHeight * 0.82) ? visualHeight * 0.96 : metaSize;

            string dominantFont = sampleSet
                .GroupBy(c => c.FontName ?? string.Empty)
                .OrderByDescending(g => g.Count())
                .First().Key;

            lineInfos.Add((seg, new PdfRect(minX, minY, Math.Max(10, maxX - minX), Math.Max(10, maxY - minY)), effectiveSize, dominantFont));
        }

        // 2. Tìm dòng bị bấm (duyệt ngược ưu tiên lớp mới nhất)
        int hitIdx = -1;
        for (int i = lineInfos.Count - 1; i >= 0; i--)
        {
            var b = lineInfos[i].Bounds;
            if (clickPt.X >= b.X - 4 && clickPt.X <= b.X + b.Width + 4
                && clickPt.Y >= b.Y - 2 && clickPt.Y <= b.Y + b.Height + 2)
            {
                if (HasVisibleInkAroundClick(pageVm, b, clickPt))
                {
                    hitIdx = i;
                    break;
                }
            }
        }

        if (hitIdx < 0) return null;

        // 3. Gom các dòng liền kề trên & dưới thuộc cùng đoạn văn
        var anchor = lineInfos[hitIdx];
        int startIdx = hitIdx;
        int endIdx = hitIdx;

        bool IsSameParagraph(
            (List<PageCharInfo> Chars, PdfRect Bounds, double FontSize, string FontName) upper,
            (List<PageCharInfo> Chars, PdfRect Bounds, double FontSize, string FontName) lower)
        {
            // Khác cỡ chữ quá 15% (ví dụ tiêu đề vs nội dung) -> tách đoạn
            if (Math.Abs(upper.FontSize - lower.FontSize) > Math.Max(1.5, upper.FontSize * 0.15))
                return false;

            // Khoảng cách dọc giữa 2 dòng quá lớn (có dòng trống) -> tách đoạn
            double vGap = lower.Bounds.Y - (upper.Bounds.Y + upper.Bounds.Height);
            if (vGap < -upper.FontSize * 0.4 || vGap > upper.FontSize * 1.15)
                return false;

            // Phải có phần giao nhau theo chiều ngang (tránh gom nhầm 2 cột)
            double overlapX = Math.Min(upper.Bounds.X + upper.Bounds.Width, lower.Bounds.X + lower.Bounds.Width)
                            - Math.Max(upper.Bounds.X, lower.Bounds.X);
            if (overlapX <= 0)
                return false;

            // Dòng dưới thụt đầu dòng rõ rệt so với dòng trên -> bắt đầu đoạn mới
            if (lower.Bounds.X - upper.Bounds.X > upper.FontSize * 1.2)
                return false;

            return true;
        }

        while (startIdx > 0 && IsSameParagraph(lineInfos[startIdx - 1], lineInfos[startIdx]))
            startIdx--;

        while (endIdx + 1 < lineInfos.Count && IsSameParagraph(lineInfos[endIdx], lineInfos[endIdx + 1]))
            endIdx++;

        // 4. Gộp tọa độ và nội dung cả đoạn văn
        var mergedLines = lineInfos.GetRange(startIdx, endIdx - startIdx + 1);
        double paraMinX = mergedLines.Min(l => l.Bounds.X);
        double paraMinY = mergedLines.Min(l => l.Bounds.Y);
        double paraMaxX = mergedLines.Max(l => l.Bounds.X + l.Bounds.Width);
        double paraMaxY = mergedLines.Max(l => l.Bounds.Y + l.Bounds.Height);

        string mergedText = string.Join(
            Environment.NewLine,
            mergedLines.Select(l => string.Concat(l.Chars.Select(c => c.Character)).Trim()));

        if (string.IsNullOrEmpty(mergedText)) return null;

        var (mappedFont, isBold, isItalic) = MapPdfFontInfo(anchor.FontName);
        return new DetectedTextSegment(
            new PdfRect(paraMinX, paraMinY, Math.Max(10, paraMaxX - paraMinX), Math.Max(10, paraMaxY - paraMinY)),
            mergedText,
            mappedFont,
            Math.Clamp(anchor.FontSize, 7, 72),
            isBold,
            isItalic);
    }

    // >>> [BƯỚC 4] Kiểm tra xem tại vị trí bấm có nét chữ hiển thị thực tế hay đã bị phủ trắng
    private static bool HasVisibleInkAroundClick(PdfPageViewModel pageVm, PdfRect segBounds, Point clickPt)
    {
        try
        {
            if (pageVm.PageImage is not BitmapSource bmp
                || pageVm.WidthPoints <= 0
                || pageVm.HeightPoints <= 0
                || bmp.Format.BitsPerPixel != 32)
            {
                return true;
            }

            double sx = bmp.PixelWidth / pageVm.WidthPoints;
            double sy = bmp.PixelHeight / pageVm.HeightPoints;

            double bandLeft = Math.Max(segBounds.X, clickPt.X - 22);
            double bandRight = Math.Min(segBounds.X + segBounds.Width, clickPt.X + 22);
            double bandTop = Math.Max(segBounds.Y, clickPt.Y - 5);
            double bandBottom = Math.Min(segBounds.Y + segBounds.Height, clickPt.Y + 5);

            int x0 = Math.Clamp((int)Math.Floor(bandLeft * sx), 0, bmp.PixelWidth - 1);
            int x1 = Math.Clamp((int)Math.Ceiling(bandRight * sx), 0, bmp.PixelWidth - 1);
            int y0 = Math.Clamp((int)Math.Floor(bandTop * sy), 0, bmp.PixelHeight - 1);
            int y1 = Math.Clamp((int)Math.Ceiling(bandBottom * sy), 0, bmp.PixelHeight - 1);

            int w = x1 - x0 + 1;
            int h = y1 - y0 + 1;
            if (w <= 0 || h <= 0) return false;

            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bmp.CopyPixels(new Int32Rect(x0, y0, w, h), pixels, stride, 0);

            int minLum = 255;
            int maxLum = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte a = pixels[i + 3];
                int r = a < 180 ? 255 : pixels[i + 2];
                int g = a < 180 ? 255 : pixels[i + 1];
                int b = a < 180 ? 255 : pixels[i];
                int lum = (r * 299 + g * 587 + b * 114) / 1000;

                if (lum < minLum) minLum = lum;
                if (lum > maxLum) maxLum = lum;

                if (maxLum - minLum >= 36)
                    return true;
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    private static (string Family, bool IsBold, bool IsItalic) MapPdfFontInfo(string pdfFontName)
    {
        string raw = (pdfFontName ?? string.Empty).Trim();
        int plusIdx = raw.IndexOf('+');
        if (plusIdx >= 0 && plusIdx + 1 < raw.Length)
            raw = raw[(plusIdx + 1)..];

        string lower = raw.ToLowerInvariant();
        bool isBold = lower.Contains("bold") || lower.Contains("-bd") || lower.EndsWith("bd") || lower.Contains("semibold") || lower.Contains("black");
        bool isItalic = lower.Contains("italic") || lower.Contains("oblique") || lower.EndsWith("bi") || lower.EndsWith("it");

        bool isSerif = lower.Contains("serif")
            || lower.Contains("times")
            || lower.Contains("cambria")
            || lower.Contains("georgia")
            || lower.Contains("garamond")
            || lower.Contains("palatino")
            || lower.Contains("minion")
            || lower.Contains("tinos")
            || lower.Contains("lora")
            || lower.Contains("merriweather")
            || lower.Contains("book")
            || lower.Contains("century")
            || lower.Contains("cmu")
            || lower.Contains("nimbusrom");

        string family = isSerif ? "Times New Roman"
            : lower.Contains("calibri") ? "Calibri"
            : lower.Contains("tahoma") ? "Tahoma"
            : lower.Contains("segoe") ? "Segoe UI"
            : "Arial";

        return (family, isBold, isItalic);
    }

    private static string SampleBackgroundHex(PdfPageViewModel pageVm, PdfRect bounds)
    {
        try
        {
            if (pageVm.PageImage is not BitmapSource bmp
                || pageVm.WidthPoints <= 0
                || pageVm.HeightPoints <= 0
                || bmp.Format.BitsPerPixel != 32)
            {
                return "#FFFFFF";
            }

            double sx = bmp.PixelWidth / pageVm.WidthPoints;
            double sy = bmp.PixelHeight / pageVm.HeightPoints;

            int x0 = Math.Clamp((int)Math.Round((bounds.X - 2) * sx), 0, bmp.PixelWidth - 1);
            int x1 = Math.Clamp((int)Math.Round((bounds.X + bounds.Width + 2) * sx), 0, bmp.PixelWidth - 1);
            int xm = (x0 + x1) / 2;
            int y0 = Math.Clamp((int)Math.Round((bounds.Y - 2) * sy), 0, bmp.PixelHeight - 1);
            int y1 = Math.Clamp((int)Math.Round((bounds.Y + bounds.Height + 2) * sy), 0, bmp.PixelHeight - 1);
            int ym = (y0 + y1) / 2;

            (int X, int Y)[] probes = [(x0, y0), (xm, y0), (x1, y0), (x0, y1), (xm, y1), (x1, y1), (x0, ym), (x1, ym)];
            var rList = new List<byte>(8);
            var gList = new List<byte>(8);
            var bList = new List<byte>(8);
            byte[] pixel = new byte[4];

            foreach (var (px, py) in probes)
            {
                bmp.CopyPixels(new Int32Rect(px, py, 1, 1), pixel, 4, 0);
                byte a = pixel[3];
                if (a < 180)
                {
                    rList.Add(255); gList.Add(255); bList.Add(255);
                }
                else
                {
                    rList.Add(pixel[2]); gList.Add(pixel[1]); bList.Add(pixel[0]);
                }
            }

            rList.Sort(); gList.Sort(); bList.Sort();
            byte r = rList[rList.Count / 2];
            byte g = gList[gList.Count / 2];
            byte b = bList[bList.Count / 2];

            if (r >= 246 && g >= 246 && b >= 246)
                return "#FFFFFF";

            return $"#{r:X2}{g:X2}{b:X2}";
        }
        catch
        {
            return "#FFFFFF";
        }
    }

    // >>> [BƯỚC 4] Đặt e.Handled = true trước để click không bị xuyên xuống nền trang
    private void TextEdit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_currentTab is null || IsHandModeActive()) return;
        if (sender is not FrameworkElement el || el.DataContext is not TextEditItemViewModel item) return;

        e.Handled = true;
        if (item.IsEditing) return;

        _currentTab.SelectTextEdit(item);

        if (e.ClickCount == 2)
        {
            _currentTab.BeginEditTextEdit(item);
            return;
        }

        _draggingTextEditCanvas = FindAncestorPageCanvas(el);
        if (_draggingTextEditCanvas is null) return;

        _isDraggingTextEdit = true;
        _draggingTextEdit = item;
        _dragTextEditStartMouse = e.GetPosition(_draggingTextEditCanvas);
        _dragTextEditOrigX = item.X;
        _dragTextEditOrigY = item.Y;
        el.CaptureMouse();
    }

    private void TextEdit_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingTextEdit || _draggingTextEdit is null || _draggingTextEditCanvas is null) return;

        Point current = e.GetPosition(_draggingTextEditCanvas);
        double pageW = _draggingTextEditCanvas.Width;
        double pageH = _draggingTextEditCanvas.Height;
        double itemW = _draggingTextEdit.Width;
        double itemH = _draggingTextEdit.Height;

        double newX = Math.Clamp(_dragTextEditOrigX + (current.X - _dragTextEditStartMouse.X), 0, Math.Max(0, pageW - itemW));
        double newY = Math.Clamp(_dragTextEditOrigY + (current.Y - _dragTextEditStartMouse.Y), 0, Math.Max(0, pageH - itemH));

        const double snapThreshold = 5.0;
        double? snapVGuideX = null;
        double? snapHGuideY = null;

        // Giữ phím Alt nếu muốn kéo tự do không hút lề
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            double pageCenterX = pageW / 2.0;
            double itemCenterX = newX + itemW / 2.0;
            if (Math.Abs(itemCenterX - pageCenterX) <= snapThreshold)
            {
                newX = Math.Max(0, pageCenterX - itemW / 2.0);
                snapVGuideX = pageCenterX;
            }
            else if (_currentTab is not null && _draggingTextEdit.PageIndex >= 0 && _draggingTextEdit.PageIndex < _currentTab.Pages.Count)
            {
                var peers = _currentTab.Pages[_draggingTextEdit.PageIndex].TextEdits
                    .Where(t => !ReferenceEquals(t, _draggingTextEdit));

                foreach (var peer in peers)
                {
                    if (Math.Abs(newX - peer.X) <= snapThreshold)
                    {
                        newX = peer.X;
                        snapVGuideX = peer.X;
                        break;
                    }
                    double peerCenter = peer.X + peer.Width / 2.0;
                    if (Math.Abs((newX + itemW / 2.0) - peerCenter) <= snapThreshold)
                    {
                        newX = Math.Max(0, peerCenter - itemW / 2.0);
                        snapVGuideX = peerCenter;
                        break;
                    }
                }
            }

            double pageCenterY = pageH / 2.0;
            double itemCenterY = newY + itemH / 2.0;
            if (Math.Abs(itemCenterY - pageCenterY) <= snapThreshold)
            {
                newY = Math.Max(0, pageCenterY - itemH / 2.0);
                snapHGuideY = pageCenterY;
            }
        }

        UpdateSnapGuideLines(_draggingTextEditCanvas, snapVGuideX, snapHGuideY);
        _draggingTextEdit.MoveTo(newX, newY);
    }

    private void TextEdit_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingTextEdit || _draggingTextEdit is null) return;

        if (_draggingTextEditCanvas is not null)
            UpdateSnapGuideLines(_draggingTextEditCanvas, null, null);

        _isDraggingTextEdit = false;
        if (sender is FrameworkElement el) el.ReleaseMouseCapture();

        _currentTab?.RecordTextEditMove(
            _draggingTextEdit,
            _dragTextEditOrigX,
            _dragTextEditOrigY,
            _draggingTextEdit.X,
            _draggingTextEdit.Y);

        _draggingTextEdit = null;
        _draggingTextEditCanvas = null;
    }

    private static void UpdateSnapGuideLines(Canvas pageCanvas, double? verticalX, double? horizontalY)
    {
        foreach (var line in pageCanvas.Children.OfType<Line>())
        {
            if (line.Name == "SnapVerticalLine")
            {
                if (verticalX.HasValue)
                {
                    line.X1 = verticalX.Value;
                    line.X2 = verticalX.Value;
                    line.Y1 = 0;
                    line.Y2 = pageCanvas.Height;
                    line.Visibility = Visibility.Visible;
                }
                else
                {
                    line.Visibility = Visibility.Collapsed;
                }
            }
            else if (line.Name == "SnapHorizontalLine")
            {
                if (horizontalY.HasValue)
                {
                    line.X1 = 0;
                    line.X2 = pageCanvas.Width;
                    line.Y1 = horizontalY.Value;
                    line.Y2 = horizontalY.Value;
                    line.Visibility = Visibility.Visible;
                }
                else
                {
                    line.Visibility = Visibility.Collapsed;
                }
            }
        }
    }

    private void InlineTextEditBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.InvokeAsync(() =>
            {
                tb.Focus();
                Keyboard.Focus(tb);
                tb.CaretIndex = tb.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void InlineTextEditBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        _currentTab?.CommitActiveTextEdit();

    private void InlineTextEditBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _currentTab?.CommitActiveTextEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _currentTab?.CommitActiveTextEdit();
            e.Handled = true;
        }
    }

    private void TextEditResize_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement handle || handle.DataContext is not TextEditItemViewModel item)
            return;

        Canvas? pageCanvas = FindPageOverlayCanvas(handle);
        if (pageCanvas is null) return;

        _resizingTextEdit = item;
        _resizeTextEditCanvas = pageCanvas;
        _resizeTextEditStartPoint = e.GetPosition(pageCanvas);
        _resizeTextEditStartW = item.Width;
        _resizeTextEditStartH = item.Height;

        handle.CaptureMouse();
        e.Handled = true;
    }

    private void TextEditResize_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizingTextEdit is null || _resizeTextEditCanvas is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point pos = e.GetPosition(_resizeTextEditCanvas);
        double newW = Math.Clamp(_resizeTextEditStartW + (pos.X - _resizeTextEditStartPoint.X), 28, Math.Max(28, _resizeTextEditCanvas.Width - _resizingTextEdit.X));
        double newH = Math.Clamp(_resizeTextEditStartH + (pos.Y - _resizeTextEditStartPoint.Y), 14, Math.Max(14, _resizeTextEditCanvas.Height - _resizingTextEdit.Y));
        _resizingTextEdit.ResizeTo(newW, newH);
        e.Handled = true;
    }

    private void TextEditResize_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizingTextEdit is null) return;

        if (sender is FrameworkElement handle)
            handle.ReleaseMouseCapture();

        _currentTab?.RecordTextEditResize(
            _resizingTextEdit,
            _resizeTextEditStartW,
            _resizeTextEditStartH,
            _resizingTextEdit.Width,
            _resizingTextEdit.Height);

        _resizingTextEdit = null;
        _resizeTextEditCanvas = null;
        e.Handled = true;
    }
    // =========================================================
    // FLOATING MINI TOOLBAR KHI BÔI ĐEN VĂN BẢN
    // =========================================================
    private bool SelectWordAroundIndex(int pageIndex, IReadOnlyList<PageCharInfo> chars, int index)
    {
        if (_currentTab is null || index < 0 || index >= chars.Count) return false;
        if (char.IsWhiteSpace(chars[index].Character)) return false;

        static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-';

        int from = index;
        int to = index;

        if (IsWordChar(chars[index].Character))
        {
            while (from > 0 && IsWordChar(chars[from - 1].Character)) from--;
            while (to + 1 < chars.Count && IsWordChar(chars[to + 1].Character)) to++;
        }

        var rects = DocumentTabViewModel.MergeCharRectsByLine(chars, from, to);
        if (rects.Count == 0) return false;

        var sb = new StringBuilder(to - from + 1);
        for (int i = from; i <= to; i++)
            sb.Append(chars[i].Character);

        _currentTab.ApplySelection(pageIndex, rects, sb.ToString());
        return true;
    }

    private void ShowSelectionMiniToolbar(Canvas pageCanvas, int pageIndex)
    {
        if (_currentTab is null || pageIndex < 0 || pageIndex >= _currentTab.Pages.Count)
        {
            HideSelectionMiniToolbar();
            return;
        }

        var quads = _currentTab.Pages[pageIndex].SelectionRects
            .Select(r => new PdfRect(r.X, r.Y, r.Width, r.Height))
            .Where(r => r.Width > 0 && r.Height > 0)
            .ToList();

        if (quads.Count == 0)
        {
            HideSelectionMiniToolbar();
            return;
        }

        double minX = quads.Min(r => r.X);
        double minY = quads.Min(r => r.Y);
        double maxX = quads.Max(r => r.X + r.Width);
        double maxY = quads.Max(r => r.Y + r.Height);

        _miniToolbarPageCanvas = pageCanvas;
        _miniToolbarPageIndex = pageIndex;
        _miniToolbarSelectionQuads = quads;
        _miniToolbarSelectionBounds = new PdfRect(minX, minY, maxX - minX, maxY - minY);

        SelectionMiniToolbar.Visibility = Visibility.Visible;
        SelectionMiniToolbar.Opacity = 1;
        SelectionMiniToolbar.IsHitTestVisible = true;
        UpdateSelectionMiniToolbarPosition();
    }

    private void HideSelectionMiniToolbar()
    {
        SelectionMiniToolbar.Visibility = Visibility.Collapsed;
        _miniToolbarPageCanvas = null;
        _miniToolbarPageIndex = -1;
        _miniToolbarSelectionQuads.Clear();
    }

    private void UpdateSelectionMiniToolbarPosition()
    {
        if (SelectionMiniToolbar.Visibility != Visibility.Visible
            || _miniToolbarPageCanvas is null
            || !_miniToolbarPageCanvas.IsLoaded
            || PresentationSource.FromVisual(_miniToolbarPageCanvas) is null
            || PresentationSource.FromVisual(SelectionToolbarLayer) is null)
        {
            return;
        }

        double centerX = _miniToolbarSelectionBounds.X + _miniToolbarSelectionBounds.Width / 2.0;
        Point topPt = _miniToolbarPageCanvas.TranslatePoint(new Point(centerX, _miniToolbarSelectionBounds.Y), SelectionToolbarLayer);
        Point bottomPt = _miniToolbarPageCanvas.TranslatePoint(new Point(centerX, _miniToolbarSelectionBounds.Y + _miniToolbarSelectionBounds.Height), SelectionToolbarLayer);

        double layerW = SelectionToolbarLayer.ActualWidth;
        double layerH = SelectionToolbarLayer.ActualHeight;
        if (layerW <= 0 || layerH <= 0) return;

        // Ẩn tạm khi vùng chọn cuộn khuất khỏi khung nhìn, hiện lại ngay khi cuộn trở về
        if (bottomPt.Y < 8 || topPt.Y > layerH - 8 || topPt.X < -40 || topPt.X > layerW + 40)
        {
            SelectionMiniToolbar.Opacity = 0;
            SelectionMiniToolbar.IsHitTestVisible = false;
            return;
        }

        SelectionMiniToolbar.Opacity = 1;
        SelectionMiniToolbar.IsHitTestVisible = true;

        SelectionMiniToolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double barW = SelectionMiniToolbar.ActualWidth > 0 ? SelectionMiniToolbar.ActualWidth : SelectionMiniToolbar.DesiredSize.Width;
        double barH = SelectionMiniToolbar.ActualHeight > 0 ? SelectionMiniToolbar.ActualHeight : SelectionMiniToolbar.DesiredSize.Height;

        const double gap = 10.0;
        const double edgePad = 12.0;

        double left = Math.Clamp(topPt.X - barW / 2.0, edgePad, Math.Max(edgePad, layerW - barW - edgePad));

        double top = topPt.Y - barH - gap;
        if (top < edgePad)
            top = bottomPt.Y + gap;
        top = Math.Clamp(top, edgePad, Math.Max(edgePad, layerH - barH - edgePad));

        Canvas.SetLeft(SelectionMiniToolbar, Math.Round(left));
        Canvas.SetTop(SelectionMiniToolbar, Math.Round(top));
    }

    private void MiniToolbarCopy_Click(object sender, RoutedEventArgs e)
    {
        _currentTab?.CopySelectedText();
        HideSelectionMiniToolbar();
    }

    private void MiniToolbarHighlight_Click(object sender, RoutedEventArgs e) =>
        ApplySelectionMarkupFromMiniToolbar(AnnotationType.Highlight, "#FACC15");

    private void MiniToolbarUnderline_Click(object sender, RoutedEventArgs e) =>
        ApplySelectionMarkupFromMiniToolbar(AnnotationType.Underline, "#16A34A");

    private void ApplySelectionMarkupFromMiniToolbar(AnnotationType type, string colorHex)
    {
        if (_currentTab is null || _miniToolbarPageIndex < 0 || _miniToolbarSelectionQuads.Count == 0)
            return;

        var quads = _miniToolbarSelectionQuads.ToList();
        double minX = quads.Min(r => r.X);
        double minY = quads.Min(r => r.Y);
        double maxX = quads.Max(r => r.X + r.Width);
        double maxY = quads.Max(r => r.Y + r.Height);

        _currentTab.AddAnnotation(new PdfAnnotationModel
        {
            PageIndex = _miniToolbarPageIndex,
            Type = type,
            Bounds = new PdfRect(minX, minY, maxX - minX, maxY - minY),
            QuadRects = quads,
            ColorHex = colorHex,
            StrokeThickness = _currentTab.SelectedStrokeThickness
        });

        _currentTab.ClearSelection();
        HideSelectionMiniToolbar();
    }

    private void MiniToolbarNote_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTab is null || _miniToolbarPageIndex < 0 || _miniToolbarSelectionQuads.Count == 0)
            return;

        int pageIndex = _miniToolbarPageIndex;
        var bounds = _miniToolbarSelectionBounds;
        var pageVm = _currentTab.Pages[pageIndex];

        HideSelectionMiniToolbar();

        string? note = AppDialog.Prompt(
            "Thêm ghi chú",
            "Nhập nội dung ghi chú cho đoạn văn bản đã chọn (Ctrl+Enter để lưu):",
            isMultiline: true);
        if (string.IsNullOrWhiteSpace(note))
            return;

        double noteX = Math.Clamp(bounds.X + bounds.Width + 4, 4, Math.Max(4, pageVm.WidthPoints - 26));
        double noteY = Math.Clamp(bounds.Y - 2, 4, Math.Max(4, pageVm.HeightPoints - 26));

        _currentTab.AddAnnotation(new PdfAnnotationModel
        {
            PageIndex = pageIndex,
            Type = AnnotationType.StickyNote,
            Bounds = new PdfRect(noteX, noteY, 22, 22),
            TextContent = note.Trim(),
            ColorHex = "#F59E0B"
        });

        _currentTab.ClearSelection();
    }

    private void MiniToolbarRedact_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTab is null || _miniToolbarPageIndex < 0 || _miniToolbarSelectionQuads.Count == 0)
            return;

        var pageVm = _currentTab.Pages[_miniToolbarPageIndex];
        foreach (var q in _miniToolbarSelectionQuads)
        {
            double x = Math.Max(0, q.X - 1);
            double y = Math.Max(0, q.Y - 1);
            double w = Math.Min(pageVm.WidthPoints - x, q.Width + 2);
            double h = Math.Min(pageVm.HeightPoints - y, q.Height + 2);

            _currentTab.AddAnnotation(new PdfAnnotationModel
            {
                PageIndex = _miniToolbarPageIndex,
                Type = AnnotationType.Redaction,
                Bounds = new PdfRect(x, y, w, h),
                ColorHex = "#DC2626"
            });
        }

        _currentTab.ClearSelection();
        HideSelectionMiniToolbar();
    }
    private PageLayoutMode GetCurrentLayoutMode()
        => GetMainVm()?.PageLayoutMode ?? PageLayoutMode.SinglePage;

    private List<(int PageIndex, double Top, double Bottom)> BuildPageVerticalBounds()
    {
        var bounds = new List<(int PageIndex, double Top, double Bottom)>();
        if (_currentTab is null || _currentTab.Pages.Count == 0)
            return bounds;

        double y = TopPadding;

        foreach (var (first, second) in PdfPageSpreadPanel.BuildRows(_currentTab.Pages.Count, GetCurrentLayoutMode()))
        {
            double h1 = _currentTab.Pages[first].DisplayHeight;
            if (second >= 0)
            {
                double h2 = _currentTab.Pages[second].DisplayHeight;
                double rowContentH = Math.Max(h1, h2);
                bounds.Add((first, y, y + rowContentH));
                bounds.Add((second, y, y + rowContentH));
                y += rowContentH + PageSpacing;
            }
            else
            {
                bounds.Add((first, y, y + h1));
                y += h1 + PageSpacing;
            }
        }

        return bounds;
    }

    public double GetPageTopOffset(int pageIndex)
    {
        var bounds = BuildPageVerticalBounds();
        foreach (var b in bounds)
        {
            if (b.PageIndex == pageIndex)
                return b.Top;
        }
        return TopPadding;
    }

    public void RefreshAfterLayoutChange()
    {
        HideSelectionMiniToolbar();
        int anchorPageIndex = _currentTab is not null
            ? Math.Clamp(_currentTab.CurrentPage - 1, 0, Math.Max(0, _currentTab.Pages.Count - 1))
            : 0;

        Dispatcher.BeginInvoke(() =>
        {
            MainScrollViewer.UpdateLayout();
            OnScrollToPageRequested(anchorPageIndex);
            TriggerVisibleRender();
            UpdateSelectionMiniToolbarPosition();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
}