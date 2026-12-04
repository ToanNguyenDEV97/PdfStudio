using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfStudio.App.Services;
using PdfStudio.App.Views;
using PdfStudio.Core;
using PdfStudio.Core.Interfaces;
using PdfStudio.Core.Models;
using PdfStudio.Engines.MuPdf;

namespace PdfStudio.App.ViewModels;

public enum ZoomFitMode
{
    FitWidth,
    FitPage
}

public partial class DocumentTabViewModel : ObservableObject, IDisposable
{
    private const int MaxCachedPages = 12;
    private const int MaxFileUndoSnapshots = 8;

    private IPdfReaderEngine _readerEngine;
    private readonly LinkedList<int> _lruOrder = new();
    private readonly HashSet<int> _lruSet = [];
    private readonly HashSet<int> _renderingPages = [];
    private readonly HashSet<int> _renderingThumbnails = [];
    private readonly ConcurrentDictionary<int, IReadOnlyList<PageCharInfo>> _pageCharsCache = new();
    private readonly List<SearchMatchItem> _searchMatches = [];

    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _zoomDebounceCts;
    private CancellationTokenSource? _searchCts;
    private int _lastFirstVisible;
    private int _lastLastVisible;
    private double _currentDpiScale = 1.0;
    private int _activeSearchMatchIndex = -1;
    private bool _disposed;

    // Lưu lịch sử nội dung chữ trước khi sửa (để Undo từng lần gõ)
    private TextEditItemViewModel? _editingTextEditItem;
    private string? _textEditContentBeforeEdit;

    // Lưu bản sao PDF tạm trước mỗi lần "Lưu vào PDF" (để Ctrl+Z khôi phục được cả sau khi lưu)
    private readonly string _snapshotFolder = Path.Combine(
        Path.GetTempPath(),
        "PdfStudio",
        "Undo",
        Guid.NewGuid().ToString("N"));
    private readonly Stack<string> _fileUndoStack = new();
    private readonly Stack<string> _fileRedoStack = new();

    public event Action<int>? ScrollToPageRequested;
    public event Action<ZoomFitMode>? FitModeRequested;

    public UndoRedoManager UndoManager { get; } = new();
    public string? Password { get; }
    public WatermarkOptions? CurrentWatermark => _disposed ? null : _readerEngine.GetWatermarkOptions();
    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];
    public ObservableCollection<PdfBookmarkItem> Bookmarks { get; } = [];
    public bool HasBookmarks => Bookmarks.Count > 0;
    public ObservableCollection<PdfAttachmentItem> Attachments { get; } = [];
    public bool HasAttachments => Attachments.Count > 0;
    private readonly List<PdfExternalComment> _externalComments = [];

    public ObservableCollection<CommentItemViewModel> FilteredComments { get; } = [];
    public string[] CommentFilterOptions { get; } = ["Tất cả", "Ghi chú", "Thêm chữ", "Đánh dấu", "Che phủ", "Vẽ tay & Ảnh"];

    [ObservableProperty] private string _commentSearchQuery = string.Empty;
    [ObservableProperty] private string _selectedCommentFilter = "Tất cả";
    [ObservableProperty] private int _totalCommentsCount;

    public bool HasFilteredComments => FilteredComments.Count > 0;
    public int PendingRedactionCount => Pages.Sum(p => p.Annotations.Count(a => a.IsRedaction));
    public bool HasPendingRedactions => PendingRedactionCount > 0;
    public string PendingRedactionBannerText => $"Đã đánh dấu {PendingRedactionCount} vùng che phủ (chưa áp dụng)";
    [ObservableProperty] private TextEditItemViewModel? _selectedTextEdit;

    public int PendingTextEditCount => Pages.Sum(p => p.TextEdits.Count);
    public bool HasPendingTextEdits => PendingTextEditCount > 0;
    public string PendingTextEditBannerText => $"Đang sửa {PendingTextEditCount} đoạn văn bản gốc (chưa lưu vào PDF)";

    private void NotifyTextEditStateChanged()
    {
        OnPropertyChanged(nameof(PendingTextEditCount));
        OnPropertyChanged(nameof(HasPendingTextEdits));
        OnPropertyChanged(nameof(PendingTextEditBannerText));
    }

    partial void OnCommentSearchQueryChanged(string value) => RefreshComments();
    partial void OnSelectedCommentFilterChanged(string value) => RefreshComments();

    [ObservableProperty] private string _fileName;
    [ObservableProperty] private string _filePath;
    [ObservableProperty] private int _currentPage = 1;
    [ObservableProperty] private int _totalPages;
    [ObservableProperty] private double _zoomPercent = 100;
    [ObservableProperty] private string _viewModeText = "1 trang / Liên tục";
    [ObservableProperty] private bool _isDirty;

    // Trạng thái Chọn chữ & Tìm kiếm
    [ObservableProperty] private string _selectedText = string.Empty;
    [ObservableProperty] private string _searchStatusText = string.Empty;

    // Thuộc tính Ghi chú & Định dạng chữ
    [ObservableProperty] private AnnotationItemViewModel? _selectedAnnotation;
    [ObservableProperty] private string _selectedColorHex = "#FACC15";
    [ObservableProperty] private double _selectedStrokeThickness = 2.0;
    [ObservableProperty] private string _selectedFont = "Arial";
    [ObservableProperty] private string _selectedFontSize = "12 pt";
    [ObservableProperty] private double _lineSpacing = 1.15;
    [ObservableProperty] private bool _isBoldSelected;
    [ObservableProperty] private bool _isItalicSelected;
    [ObservableProperty] private bool _isUnderlineSelected;
    [ObservableProperty] private bool _isStrikethroughSelected;

    public string TabDisplayName => IsDirty ? $"{FileName} *" : FileName;
    public bool CanUndo => UndoManager.CanUndo || _fileUndoStack.Count > 0;
    public bool CanRedo => UndoManager.CanRedo || _fileRedoStack.Count > 0;

    public DocumentTabViewModel(string filePath, string? password = null)
    {
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        Password = password;

        if (Application.Current?.MainWindow is { } mainWindow)
        {
            double dpi = VisualTreeHelper.GetDpi(mainWindow).DpiScaleX;
            if (dpi > 0.5) _currentDpiScale = dpi;
        }

        _readerEngine = new MuPdfReaderEngine(filePath, password);
        TotalPages = _readerEngine.PageCount;

        foreach (var meta in _readerEngine.GetAllPageMetadata())
            Pages.Add(new PdfPageViewModel(meta, ZoomPercent));

        LoadEditableAnnotations();

        if (Pages.Count > 0)
            Pages[0].IsSelected = true;

        UndoManager.StateChanged += () =>
        {
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            IsDirty = UndoManager.CanUndo;
            RefreshComments();
            NotifyTextEditStateChanged();
        };

        _ = LoadAttachmentsAsync();
        RefreshComments();
        _ = LoadExternalCommentsAsync();
        _ = LoadBookmarksAsync();
    }

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(TabDisplayName));

    partial void OnCurrentPageChanged(int value)
    {
        for (int i = 0; i < Pages.Count; i++)
            Pages[i].IsSelected = (i + 1) == value;
    }

    partial void OnZoomPercentChanged(double value)
    {
        foreach (var page in Pages)
            page.UpdateDisplaySize(value);

        _zoomDebounceCts?.Cancel();
        _zoomDebounceCts = new CancellationTokenSource();
        var token = _zoomDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(140, token);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed)
                        _ = RequestVisiblePagesAsync(_lastFirstVisible, _lastLastVisible, forceRerender: true);
                });
            }
            catch (TaskCanceledException) { }
        }, token);
    }

    public void UpdateDpiScale(double dpiScale)
    {
        if (dpiScale <= 0.5 || Math.Abs(_currentDpiScale - dpiScale) < 0.01)
            return;

        _currentDpiScale = dpiScale;
        if (!_disposed && Pages.Count > 0)
            _ = RequestVisiblePagesAsync(_lastFirstVisible, _lastLastVisible, forceRerender: true);
    }

    public void NavigateToPage(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count) return;
        CurrentPage = pageIndex + 1;
        ScrollToPageRequested?.Invoke(pageIndex);
    }

    public async Task LoadBookmarksAsync()
    {
        if (_disposed) return;

        IReadOnlyList<PdfBookmarkItem> items;
        try
        {
            items = await Task.Run(() => _disposed ? [] : _readerEngine.GetBookmarks());
        }
        catch
        {
            items = [];
        }

        if (_disposed) return;

        Bookmarks.Clear();
        foreach (var item in items)
            Bookmarks.Add(item);

        OnPropertyChanged(nameof(HasBookmarks));
    }

    public async Task LoadAttachmentsAsync()
    {
        if (_disposed) return;

        IReadOnlyList<PdfAttachmentItem> items;
        try
        {
            items = await Task.Run(() => _disposed ? [] : _readerEngine.GetAttachments());
        }
        catch
        {
            items = [];
        }

        if (_disposed) return;

        Attachments.Clear();
        foreach (var item in items)
            Attachments.Add(item);

        OnPropertyChanged(nameof(HasAttachments));
    }

    public Task<byte[]?> ReadAttachmentBytesAsync(string keyName) =>
        Task.Run(() => _disposed ? null : _readerEngine.GetAttachmentBytes(keyName));

    public async Task LoadExternalCommentsAsync()
    {
        if (_disposed) return;

        IReadOnlyList<PdfExternalComment> items;
        try
        {
            items = await Task.Run(() => _disposed ? [] : _readerEngine.GetExternalComments());
        }
        catch
        {
            items = [];
        }

        if (_disposed) return;

        _externalComments.Clear();
        _externalComments.AddRange(items);
        RefreshComments();
    }

    public void RefreshComments()
    {
        if (_disposed) return;

        var combined = new List<CommentItemViewModel>();
        foreach (var page in Pages)
        {
            foreach (var annot in page.Annotations)
            {
                if (!annot.IsNewDraft)
                    combined.Add(new CommentItemViewModel(annot));
            }
        }

        foreach (var ext in _externalComments)
            combined.Add(new CommentItemViewModel(ext));

        TotalCommentsCount = combined.Count;

        string query = (CommentSearchQuery ?? string.Empty).Trim();
        string filter = SelectedCommentFilter ?? "Tất cả";

        FilteredComments.Clear();
        foreach (var item in combined.OrderBy(c => c.PageIndex))
        {
            if (filter != "Tất cả" && !string.Equals(item.FilterGroup, filter, StringComparison.Ordinal))
                continue;

            if (!string.IsNullOrEmpty(query)
                && !item.SearchableText.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            FilteredComments.Add(item);
        }

        OnPropertyChanged(nameof(HasFilteredComments));
        OnPropertyChanged(nameof(PendingRedactionCount));
        OnPropertyChanged(nameof(HasPendingRedactions));
        OnPropertyChanged(nameof(PendingRedactionBannerText));
    }

    public void GoToPreviousPage()
    {
        if (CurrentPage > 1)
            NavigateToPage(CurrentPage - 2);
    }

    public void GoToNextPage()
    {
        if (CurrentPage < Pages.Count)
            NavigateToPage(CurrentPage);
    }

    public void RequestFitWidth() => FitModeRequested?.Invoke(ZoomFitMode.FitWidth);

    public void RequestFitPage() => FitModeRequested?.Invoke(ZoomFitMode.FitPage);

    public void ResetZoom() => ZoomPercent = 100;

    // =========================================================
    // 1. RENDER ẢO HÓA + LRU CACHE
    // =========================================================
    public async Task RequestVisiblePagesAsync(int firstVisible, int lastVisible, bool forceRerender = false)
    {
        if (_disposed || Pages.Count == 0) return;

        firstVisible = Math.Clamp(firstVisible, 0, Pages.Count - 1);
        lastVisible = Math.Clamp(lastVisible, firstVisible, Pages.Count - 1);

        _lastFirstVisible = firstVisible;
        _lastLastVisible = lastVisible;

        int start = Math.Max(0, firstVisible - 1);
        int end = Math.Min(Pages.Count - 1, lastVisible + 1);

        _renderCts?.Cancel();
        _renderCts = new CancellationTokenSource();
        var token = _renderCts.Token;

        double dpiScale = _currentDpiScale;
        double targetScale = PdfPageViewModel.DipPerPoint * (ZoomPercent / 100.0) * dpiScale;

        for (int i = start; i <= end; i++)
        {
            if (token.IsCancellationRequested || _disposed) return;

            var pageVm = Pages[i];
            TouchLru(i);

            bool needsRender = forceRerender
                || pageVm.PageImage is null
                || Math.Abs(pageVm.RenderedScale - targetScale) > 0.01;

            if (!needsRender || !_renderingPages.Add(i))
                continue;

            int pageIndex = i;
            try
            {
                var bitmap = await Task.Run(() =>
                {
                    if (token.IsCancellationRequested || _disposed) return null;
                    RenderedPageResult raw = _readerEngine.RenderPage(pageIndex, targetScale);
                    return CreateFrozenBitmap(raw, dpiScale);
                }, token);

                if (bitmap is not null && !token.IsCancellationRequested && !_disposed)
                {
                    pageVm.PageImage = bitmap;
                    pageVm.RenderedScale = targetScale;
                    EvictOverflowPages(start, end);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            finally { _renderingPages.Remove(pageIndex); }
        }
    }

    public async Task RequestVisibleThumbnailsAsync(int firstIndex, int lastIndex)
    {
        if (_disposed || Pages.Count == 0) return;

        int start = Math.Clamp(firstIndex, 0, Pages.Count - 1);
        int end = Math.Clamp(lastIndex, start, Pages.Count - 1);

        for (int i = start; i <= end; i++)
        {
            if (_disposed) return;

            var pageVm = Pages[i];
            if (pageVm.ThumbnailImage is not null || !_renderingThumbnails.Add(i))
                continue;

            int pageIndex = i;
            try
            {
                var thumb = await Task.Run(() =>
                {
                    if (_disposed) return null;
                    RenderedPageResult raw = _readerEngine.RenderThumbnail(pageIndex, 130);
                    return CreateFrozenBitmap(raw);
                });

                if (thumb is not null && !_disposed)
                    pageVm.ThumbnailImage = thumb;
            }
            catch (ObjectDisposedException) { return; }
            finally { _renderingThumbnails.Remove(pageIndex); }
        }
    }

    private void TouchLru(int pageIndex)
    {
        if (_lruSet.Contains(pageIndex)) _lruOrder.Remove(pageIndex);
        else _lruSet.Add(pageIndex);
        _lruOrder.AddFirst(pageIndex);
    }

    private void EvictOverflowPages(int keepStart, int keepEnd)
    {
        while (_lruOrder.Count > MaxCachedPages)
        {
            int oldest = _lruOrder.Last!.Value;
            if (oldest >= keepStart && oldest <= keepEnd) break;

            _lruOrder.RemoveLast();
            _lruSet.Remove(oldest);
            Pages[oldest].PageImage = null;
            Pages[oldest].RenderedScale = 0;
        }
    }

    private static BitmapSource CreateFrozenBitmap(RenderedPageResult raw, double dpiScale = 1.0)
    {
        double dpi = 96.0 * Math.Max(1.0, dpiScale);
        var bmp = BitmapSource.Create(
            raw.Width, raw.Height, dpi, dpi,
            PixelFormats.Bgra32, null, raw.BgraPixels, raw.Stride);
        bmp.Freeze();
        return bmp;
    }

    // =========================================================
    // 2. CHỌN CHỮ & COPY (CTRL+C)
    // =========================================================
    public Task<IReadOnlyList<PageCharInfo>> GetPageCharsAsync(int pageIndex)
    {
        if (_disposed || pageIndex < 0 || pageIndex >= Pages.Count)
            return Task.FromResult<IReadOnlyList<PageCharInfo>>([]);

        if (_pageCharsCache.TryGetValue(pageIndex, out var cached))
            return Task.FromResult(cached);

        return Task.Run(() =>
        {
            if (_disposed) return (IReadOnlyList<PageCharInfo>)[];
            var chars = _readerEngine.GetPageChars(pageIndex);
            _pageCharsCache[pageIndex] = chars;
            return chars;
        });
    }

    public void ClearSelection()
    {
        SelectedText = string.Empty;
        foreach (var page in Pages)
        {
            if (page.SelectionRects.Count > 0)
                page.SelectionRects.Clear();
        }
    }

    public void ApplySelection(int pageIndex, IReadOnlyList<PdfRect> rects, string text)
    {
        ClearSelection();
        if (pageIndex < 0 || pageIndex >= Pages.Count || rects.Count == 0) return;

        SelectedText = text;
        var pageVm = Pages[pageIndex];
        foreach (var r in rects)
            pageVm.SelectionRects.Add(new HighlightBoxItem(r.X, r.Y, r.Width, r.Height));
    }

    public void CopySelectedText()
    {
        if (!string.IsNullOrEmpty(SelectedText))
            Clipboard.SetText(SelectedText);
    }

    public static List<PdfRect> MergeCharRectsByLine(IReadOnlyList<PageCharInfo> chars, int startIdx, int endIdx)
    {
        var merged = new List<PdfRect>();
        int from = Math.Max(0, Math.Min(startIdx, endIdx));
        int to = Math.Min(chars.Count - 1, Math.Max(startIdx, endIdx));

        double? curX = null, curY = null, curRight = null, curBottom = null, curBaseline = null;

        for (int i = from; i <= to; i++)
        {
            var ch = chars[i];
            if (ch.Character == '\n' || ch.Bounds.Width <= 0)
            {
                FlushCurrent();
                continue;
            }

            bool sameLine = curBaseline.HasValue
                && Math.Abs(ch.OriginY - curBaseline.Value) <= Math.Max(3.5, ch.FontSize * 0.35)
                && ch.Bounds.X >= curRight!.Value - ch.FontSize
                && ch.Bounds.X <= curRight.Value + ch.FontSize * 2.5;

            if (!sameLine)
            {
                FlushCurrent();
                curX = ch.Bounds.X;
                curY = ch.Bounds.Y;
                curRight = ch.Bounds.X + ch.Bounds.Width;
                curBottom = ch.Bounds.Y + ch.Bounds.Height;
                curBaseline = ch.OriginY;
            }
            else
            {
                curX = Math.Min(curX!.Value, ch.Bounds.X);
                curY = Math.Min(curY!.Value, ch.Bounds.Y);
                curRight = Math.Max(curRight!.Value, ch.Bounds.X + ch.Bounds.Width);
                curBottom = Math.Max(curBottom!.Value, ch.Bounds.Y + ch.Bounds.Height);
            }
        }

        FlushCurrent();
        return merged;

        void FlushCurrent()
        {
            if (curX.HasValue)
            {
                merged.Add(new PdfRect(curX.Value, curY!.Value, curRight!.Value - curX.Value, curBottom!.Value - curY.Value));
                curX = curY = curRight = curBottom = curBaseline = null;
            }
        }
    }

    // =========================================================
    // 3. TÌM KIẾM TOÀN TÀI LIỆU (CTRL+F)
    // =========================================================
    public async Task SearchAsync(string query)
    {
        _searchCts?.Cancel();
        ClearSearchHighlights();

        if (_disposed || string.IsNullOrWhiteSpace(query))
        {
            SearchStatusText = string.Empty;
            return;
        }

        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;
        string trimmed = query.Trim();

        SearchStatusText = "Đang tìm...";

        var found = await Task.Run(() =>
        {
            var list = new List<SearchMatchItem>();
            for (int p = 0; p < Pages.Count; p++)
            {
                if (token.IsCancellationRequested || _disposed) return list;

                var chars = _pageCharsCache.GetOrAdd(p, idx => _readerEngine.GetPageChars(idx));
                if (chars.Count == 0) continue;

                var sb = new StringBuilder(chars.Count);
                for (int i = 0; i < chars.Count; i++)
                    sb.Append(chars[i].Character == '\n' ? ' ' : chars[i].Character);

                string pageText = sb.ToString();
                int pos = 0;
                while ((pos = pageText.IndexOf(trimmed, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    var rects = MergeCharRectsByLine(chars, pos, pos + trimmed.Length - 1);
                    if (rects.Count > 0)
                        list.Add(new SearchMatchItem(p, pos, trimmed.Length, rects));
                    pos += trimmed.Length;
                }
            }
            return list;
        }, token);

        if (token.IsCancellationRequested || _disposed) return;

        _searchMatches.AddRange(found);
        if (_searchMatches.Count == 0)
        {
            SearchStatusText = "0 / 0";
            return;
        }

        _activeSearchMatchIndex = 0;
        RefreshSearchHighlightsAndScroll();
    }

    public void NextSearchMatch()
    {
        if (_searchMatches.Count == 0) return;
        _activeSearchMatchIndex = (_activeSearchMatchIndex + 1) % _searchMatches.Count;
        RefreshSearchHighlightsAndScroll();
    }

    public void PreviousSearchMatch()
    {
        if (_searchMatches.Count == 0) return;
        _activeSearchMatchIndex = (_activeSearchMatchIndex - 1 + _searchMatches.Count) % _searchMatches.Count;
        RefreshSearchHighlightsAndScroll();
    }

    public void ClearSearchHighlights()
    {
        _searchMatches.Clear();
        _activeSearchMatchIndex = -1;
        SearchStatusText = string.Empty;

        foreach (var page in Pages)
        {
            if (page.SearchRects.Count > 0)
                page.SearchRects.Clear();
        }
    }

    private void RefreshSearchHighlightsAndScroll()
    {
        foreach (var page in Pages)
        {
            if (page.SearchRects.Count > 0)
                page.SearchRects.Clear();
        }

        for (int i = 0; i < _searchMatches.Count; i++)
        {
            var match = _searchMatches[i];
            bool isActive = i == _activeSearchMatchIndex;
            var pageVm = Pages[match.PageIndex];
            foreach (var r in match.HighlightRects)
                pageVm.SearchRects.Add(new HighlightBoxItem(r.X, r.Y, r.Width, r.Height, isActive));
        }

        SearchStatusText = $"{_activeSearchMatchIndex + 1} / {_searchMatches.Count}";
        NavigateToPage(_searchMatches[_activeSearchMatchIndex].PageIndex);
    }

    // =========================================================
    // 4. IN ẤN, LƯU AN TOÀN & UNDO XUYÊN LƯU FILE
    // =========================================================
    public void PrintDocument()
    {
        if (_disposed || Pages.Count == 0) return;

        var dialog = new PrintPreviewDialog(_readerEngine, FileName, CurrentPage)
        {
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.ShowDialog();
    }

    public async Task ApplyInPlaceEditAsync(Action<string, string> editAction, int? pageToFocusAfterReload = null)
    {
        if (_disposed || string.IsNullOrEmpty(FilePath)) return;

        PushFileUndoSnapshot();

        int targetPage = pageToFocusAfterReload ?? CurrentPage;
        string directory = Path.GetDirectoryName(FilePath) ?? Path.GetTempPath();
        string tempFile = Path.Combine(directory, $".{Path.GetFileNameWithoutExtension(FilePath)}_{Guid.NewGuid():N}.tmp");

        _renderCts?.Cancel();
        _zoomDebounceCts?.Cancel();
        _searchCts?.Cancel();
        _renderingPages.Clear();
        _renderingThumbnails.Clear();
        _lruOrder.Clear();
        _lruSet.Clear();
        _pageCharsCache.Clear();
        ClearSearchHighlights();
        ClearSelection();
        SelectAnnotation(null);
        _editingTextEditItem = null;
        _textEditContentBeforeEdit = null;

        _readerEngine.Dispose();

        try
        {
            await Task.Run(() =>
            {
                editAction(FilePath, tempFile);
                File.Move(tempFile, FilePath, overwrite: true);
            });
        }
        finally
        {
            if (File.Exists(tempFile))
                try { File.Delete(tempFile); } catch { }

            var (newEngine, pageMetas) = await Task.Run(() =>
            {
                var engine = new MuPdfReaderEngine(FilePath, Password);
                var metas = engine.GetAllPageMetadata();
                return (engine, metas);
            });

            if (_disposed)
            {
                newEngine.Dispose();
            }
            else
            {
                _readerEngine = newEngine;
                TotalPages = _readerEngine.PageCount;

                Pages.Clear();
                foreach (var meta in pageMetas)
                    Pages.Add(new PdfPageViewModel(meta, ZoomPercent));

                LoadEditableAnnotations();

                UndoManager.Clear();
                IsDirty = false;

                SelectedTextEdit = null;
                NotifyTextEditStateChanged();

                int clampedPage = Math.Clamp(targetPage, 1, Math.Max(1, Pages.Count));
                CurrentPage = clampedPage;
                if (Pages.Count > 0)
                {
                    Pages[clampedPage - 1].IsSelected = true;
                    ScrollToPageRequested?.Invoke(clampedPage - 1);
                    _ = RequestVisiblePagesAsync(clampedPage - 1, clampedPage - 1, forceRerender: true);
                    _ = RequestVisibleThumbnailsAsync(Math.Max(0, clampedPage - 3), Math.Min(Pages.Count - 1, clampedPage + 3));
                    _ = LoadBookmarksAsync();
                    _ = LoadAttachmentsAsync();
                    RefreshComments();
                    _ = LoadExternalCommentsAsync();
                }

                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
            }
        }
    }

    private void PushFileUndoSnapshot()
    {
        try
        {
            if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath)) return;
            Directory.CreateDirectory(_snapshotFolder);

            string snapPath = Path.Combine(_snapshotFolder, $"snap_{DateTime.UtcNow.Ticks}_{Guid.NewGuid():N}.pdf");
            File.Copy(FilePath, snapPath, overwrite: true);
            _fileUndoStack.Push(snapPath);

            ClearSnapshotStack(_fileRedoStack);

            if (_fileUndoStack.Count > MaxFileUndoSnapshots)
            {
                var kept = _fileUndoStack.Take(MaxFileUndoSnapshots).Reverse().ToList();
                var dropped = _fileUndoStack.Skip(MaxFileUndoSnapshots).ToList();
                _fileUndoStack.Clear();
                foreach (var p in kept) _fileUndoStack.Push(p);
                foreach (var p in dropped) TryDeleteFile(p);
            }

            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }
        catch { }
    }

    public async Task UndoAsync()
    {
        CommitActiveFreeTextEdit();
        CommitActiveTextEdit();

        if (UndoManager.CanUndo)
        {
            UndoManager.Undo();
            return;
        }

        if (_fileUndoStack.Count == 0) return;

        string prevSnapshot = _fileUndoStack.Pop();
        await RestoreSnapshotAsync(prevSnapshot, pushCurrentTo: _fileRedoStack);
    }

    public async Task RedoAsync()
    {
        CommitActiveFreeTextEdit();
        CommitActiveTextEdit();

        if (UndoManager.CanRedo)
        {
            UndoManager.Redo();
            return;
        }

        if (_fileRedoStack.Count == 0) return;

        string nextSnapshot = _fileRedoStack.Pop();
        await RestoreSnapshotAsync(nextSnapshot, pushCurrentTo: _fileUndoStack);
    }

    private async Task RestoreSnapshotAsync(string snapshotPath, Stack<string> pushCurrentTo)
    {
        if (_disposed || !File.Exists(snapshotPath) || string.IsNullOrEmpty(FilePath))
            return;

        int stayPage = CurrentPage;
        Directory.CreateDirectory(_snapshotFolder);
        string currentBackup = Path.Combine(_snapshotFolder, $"snap_{DateTime.UtcNow.Ticks}_{Guid.NewGuid():N}.pdf");

        _renderCts?.Cancel();
        _zoomDebounceCts?.Cancel();
        _searchCts?.Cancel();
        _renderingPages.Clear();
        _renderingThumbnails.Clear();
        _lruOrder.Clear();
        _lruSet.Clear();
        _pageCharsCache.Clear();
        ClearSearchHighlights();
        ClearSelection();
        SelectAnnotation(null);
        SelectedTextEdit = null;
        _editingTextEditItem = null;
        _textEditContentBeforeEdit = null;

        _readerEngine.Dispose();

        try
        {
            await Task.Run(() =>
            {
                if (File.Exists(FilePath))
                    File.Copy(FilePath, currentBackup, overwrite: true);

                File.Copy(snapshotPath, FilePath, overwrite: true);
            });

            if (File.Exists(currentBackup))
                pushCurrentTo.Push(currentBackup);

            TryDeleteFile(snapshotPath);
        }
        finally
        {
            var (newEngine, pageMetas) = await Task.Run(() =>
            {
                var engine = new MuPdfReaderEngine(FilePath, Password);
                var metas = engine.GetAllPageMetadata();
                return (engine, metas);
            });

            if (_disposed)
            {
                newEngine.Dispose();
            }
            else
            {
                _readerEngine = newEngine;
                TotalPages = _readerEngine.PageCount;

                Pages.Clear();
                foreach (var meta in pageMetas)
                    Pages.Add(new PdfPageViewModel(meta, ZoomPercent));

                LoadEditableAnnotations();
                UndoManager.Clear();
                IsDirty = false;
                NotifyTextEditStateChanged();

                int clampedPage = Math.Clamp(stayPage, 1, Math.Max(1, Pages.Count));
                CurrentPage = clampedPage;
                if (Pages.Count > 0)
                {
                    Pages[clampedPage - 1].IsSelected = true;
                    ScrollToPageRequested?.Invoke(clampedPage - 1);
                    _ = RequestVisiblePagesAsync(clampedPage - 1, clampedPage - 1, forceRerender: true);
                    _ = RequestVisibleThumbnailsAsync(Math.Max(0, clampedPage - 3), Math.Min(Pages.Count - 1, clampedPage + 3));
                    _ = LoadBookmarksAsync();
                    _ = LoadAttachmentsAsync();
                    RefreshComments();
                    _ = LoadExternalCommentsAsync();
                }

                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
            }
        }
    }

    private static void ClearSnapshotStack(Stack<string> stack)
    {
        while (stack.Count > 0)
            TryDeleteFile(stack.Pop());
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // =========================================================
    // 5. BỘ GHI CHÚ (ANNOTATION) & UNDO / REDO
    // =========================================================
    public IReadOnlyList<PdfAnnotationModel> GetPendingAnnotations() =>
        Pages.SelectMany(p => p.Annotations).Select(a => a.Model).ToList();

    public List<RedactionArea> GetPendingRedactionAreas() =>
        Pages.SelectMany(p => p.Annotations)
            .Where(a => a.IsRedaction && !a.IsNewDraft)
            .Select(a => new RedactionArea(a.PageIndex, a.Model.Bounds))
            .ToList();

    public List<PdfAnnotationModel> GetPendingNonRedactionAnnotations() =>
        Pages.SelectMany(p => p.Annotations)
            .Where(a => !a.IsRedaction && !a.IsNewDraft)
            .Select(a => a.Model)
            .ToList();

    private void NotifyRedactionStateChanged()
    {
        OnPropertyChanged(nameof(PendingRedactionCount));
        OnPropertyChanged(nameof(HasPendingRedactions));
        OnPropertyChanged(nameof(PendingRedactionBannerText));
    }

    public void ClearAllRedactionMarks()
    {
        var targets = Pages
            .SelectMany(p => p.Annotations.Where(a => a.IsRedaction).Select(a => (Page: p, Item: a)))
            .ToList();

        if (targets.Count == 0)
        {
            NotifyRedactionStateChanged();
            return;
        }

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                foreach (var (page, item) in targets)
                {
                    if (SelectedAnnotation == item) SelectAnnotation(null);
                    page.Annotations.Remove(item);
                }
                NotifyRedactionStateChanged();
            },
            undo: () =>
            {
                foreach (var (page, item) in targets)
                {
                    if (!page.Annotations.Contains(item))
                        page.Annotations.Add(item);
                }
                NotifyRedactionStateChanged();
            }));
    }

    public void SelectAnnotation(AnnotationItemViewModel? item)
    {
        if (item is not null)
            SelectTextEdit(null);

        if (SelectedAnnotation is not null)
            SelectedAnnotation.IsSelected = false;

        SelectedAnnotation = item;

        if (item is not null)
        {
            item.IsSelected = true;
            SelectedColorHex = item.ColorHex;
            SelectedStrokeThickness = item.StrokeThickness;
            if (item.IsFreeText)
            {
                SelectedFont = item.FontName;
                SelectedFontSize = $"{item.FontSize:0} pt";
                IsBoldSelected = item.IsTextBold;
                IsItalicSelected = item.IsTextItalic;
                IsUnderlineSelected = item.IsTextUnderline;
                IsStrikethroughSelected = item.IsTextStrikethrough;
            }
        }

        foreach (var c in FilteredComments)
            c.IsSelected = item is not null && ReferenceEquals(c.SourceAnnotation, item);
    }

    public void AddAnnotation(PdfAnnotationModel model)
    {
        if (_disposed || model.PageIndex < 0 || model.PageIndex >= Pages.Count) return;

        var vm = new AnnotationItemViewModel(model);
        var page = Pages[model.PageIndex];

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                page.Annotations.Add(vm);
                SelectAnnotation(vm);
            },
            undo: () =>
            {
                page.Annotations.Remove(vm);
                if (SelectedAnnotation == vm) SelectAnnotation(null);
            }));
    }

    public AnnotationItemViewModel? BeginNewFreeText(int pageIndex, double x, double y)
    {
        if (_disposed || pageIndex < 0 || pageIndex >= Pages.Count) return null;

        double fontSize = ParseFontSize(SelectedFontSize, 13);
        var model = new PdfAnnotationModel
        {
            PageIndex = pageIndex,
            Type = AnnotationType.FreeText,
            Bounds = new PdfRect(x, Math.Max(0, y - fontSize * 0.6), 140, fontSize * 1.8 + 10),
            TextContent = string.Empty,
            ColorHex = SelectedColorHex,
            FontName = SelectedFont,
            FontSize = fontSize,
            IsBold = IsBoldSelected,
            IsItalic = IsItalicSelected,
            IsTextUnderline = IsUnderlineSelected,
            IsStrikethrough = IsStrikethroughSelected
        };

        var vm = new AnnotationItemViewModel(model)
        {
            IsNewDraft = true,
            IsEditing = true
        };

        Pages[pageIndex].Annotations.Add(vm);
        SelectAnnotation(vm);
        return vm;
    }

    public void BeginEditFreeText(AnnotationItemViewModel item)
    {
        if (!item.IsFreeText || item.IsEditing) return;

        item.OriginalTextBeforeEdit = item.TextContent;
        item.IsNewDraft = false;
        item.IsEditing = true;
        SelectAnnotation(item);
    }

    public bool CommitActiveFreeTextEdit(bool cancel = false)
    {
        var editing = Pages.SelectMany(p => p.Annotations).FirstOrDefault(a => a.IsEditing);
        if (editing is null) return false;

        CommitFreeTextEdit(editing, cancel);
        return true;
    }

    public void CommitFreeTextEdit(AnnotationItemViewModel item, bool cancel = false)
    {
        if (!item.IsEditing) return;

        item.IsEditing = false;
        var page = Pages[item.PageIndex];
        string finalText = item.TextContent.TrimEnd();

        if (item.IsNewDraft)
        {
            page.Annotations.Remove(item);
            if (SelectedAnnotation == item) SelectAnnotation(null);

            if (!cancel && !string.IsNullOrWhiteSpace(finalText))
            {
                item.IsNewDraft = false;
                item.TextContent = finalText;

                UndoManager.Execute(new DelegateUndoAction(
                    execute: () =>
                    {
                        page.Annotations.Add(item);
                        SelectAnnotation(item);
                    },
                    undo: () =>
                    {
                        page.Annotations.Remove(item);
                        if (SelectedAnnotation == item) SelectAnnotation(null);
                    }));
            }
            return;
        }

        if (cancel)
        {
            item.TextContent = item.OriginalTextBeforeEdit;
            return;
        }

        if (string.IsNullOrWhiteSpace(finalText))
        {
            item.TextContent = item.OriginalTextBeforeEdit;
            SelectAnnotation(item);
            DeleteSelectedAnnotation();
            return;
        }

        string oldText = item.OriginalTextBeforeEdit;
        if (oldText != finalText)
        {
            UndoManager.Execute(new DelegateUndoAction(
                execute: () => item.TextContent = finalText,
                undo: () => item.TextContent = oldText));
        }
    }

    public void DeleteSelectedAnnotation()
    {
        if (SelectedAnnotation is null && SelectedTextEdit is not null)
        {
            DeleteTextEdit(SelectedTextEdit);
            return;
        }
        if (SelectedAnnotation is null || SelectedAnnotation.IsEditing) return;

        var target = SelectedAnnotation;
        var page = Pages[target.PageIndex];
        int index = page.Annotations.IndexOf(target);
        if (index < 0) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                page.Annotations.Remove(target);
                if (SelectedAnnotation == target) SelectAnnotation(null);
            },
            undo: () =>
            {
                page.Annotations.Insert(Math.Clamp(index, 0, page.Annotations.Count), target);
                SelectAnnotation(target);
            }));
    }

    public void RecordAnnotationMove(AnnotationItemViewModel item, double oldX, double oldY, double newX, double newY)
    {
        if (Math.Abs(oldX - newX) < 0.5 && Math.Abs(oldY - newY) < 0.5) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () => item.MoveTo(newX, newY),
            undo: () => item.MoveTo(oldX, oldY)));
    }

    private void LoadEditableAnnotations()
    {
        foreach (var model in _readerEngine.GetEditableAnnotations())
        {
            if (model.PageIndex >= 0 && model.PageIndex < Pages.Count)
                Pages[model.PageIndex].Annotations.Add(new AnnotationItemViewModel(model));
        }
    }

    public void RecordAnnotationResize(AnnotationItemViewModel item, double oldW, double oldH, double newW, double newH)
    {
        if (Math.Abs(oldW - newW) < 0.5 && Math.Abs(oldH - newH) < 0.5) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () => item.ResizeTo(newW, newH),
            undo: () => item.ResizeTo(oldW, oldH)));
    }

    public void UpdateAnnotationText(AnnotationItemViewModel item, string newText)
    {
        string oldText = item.TextContent;
        if (oldText == newText) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () => item.TextContent = newText,
            undo: () => item.TextContent = oldText));
    }

    public void ToggleTextFormat(bool bold = false, bool italic = false, bool underline = false, bool strikethrough = false)
    {
        if (SelectedAnnotation is null && SelectedTextEdit is not null)
        {
            var target = SelectedTextEdit;
            bool oldB = target.IsBold, oldI = target.IsItalic, oldU = target.IsUnderline, oldS = target.IsStrikethrough;
            bool newB = bold ? !oldB : oldB;
            bool newI = italic ? !oldI : oldI;
            bool newU = underline ? !oldU : oldU;
            bool newS = strikethrough ? !oldS : oldS;

            UndoManager.Execute(new DelegateUndoAction(
                execute: () =>
                {
                    target.IsBold = newB;
                    target.IsItalic = newI;
                    target.IsUnderline = newU;
                    target.IsStrikethrough = newS;
                    SyncFormatFlagsFromTextEdit(target);
                },
                undo: () =>
                {
                    target.IsBold = oldB;
                    target.IsItalic = oldI;
                    target.IsUnderline = oldU;
                    target.IsStrikethrough = oldS;
                    SyncFormatFlagsFromTextEdit(target);
                }));
            return;
        }

        if (bold) IsBoldSelected = !IsBoldSelected;
        if (italic) IsItalicSelected = !IsItalicSelected;
        if (underline) IsUnderlineSelected = !IsUnderlineSelected;
        if (strikethrough) IsStrikethroughSelected = !IsStrikethroughSelected;

        if (SelectedAnnotation is { IsFreeText: true })
            ApplyPropertiesToSelectedAnnotation();
    }

    public void ApplyPropertiesToSelectedAnnotation()
    {
        if (SelectedAnnotation is null && SelectedTextEdit is not null)
        {
            ApplyPropertiesToSelectedTextEdit();
            return;
        }
        if (SelectedAnnotation is null) return;
        var target = SelectedAnnotation;

        string oldColor = target.ColorHex;
        double oldStroke = target.StrokeThickness;
        string oldFont = target.FontName;
        double oldSize = target.FontSize;
        bool oldBold = target.IsTextBold;
        bool oldItalic = target.IsTextItalic;
        bool oldUnderline = target.IsTextUnderline;
        bool oldStrike = target.IsTextStrikethrough;

        string newColor = SelectedColorHex;
        double newStroke = Math.Clamp(SelectedStrokeThickness, 0.75, 14);
        string newFont = SelectedFont;
        double newSize = ParseFontSize(SelectedFontSize, oldSize);
        bool newBold = IsBoldSelected;
        bool newItalic = IsItalicSelected;
        bool newUnderline = IsUnderlineSelected;
        bool newStrike = IsStrikethroughSelected;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                target.ColorHex = newColor;
                target.StrokeThickness = newStroke;
                target.FontName = newFont;
                target.FontSize = newSize;
                target.IsTextBold = newBold;
                target.IsTextItalic = newItalic;
                target.IsTextUnderline = newUnderline;
                target.IsTextStrikethrough = newStrike;
            },
            undo: () =>
            {
                target.ColorHex = oldColor;
                target.StrokeThickness = oldStroke;
                target.FontName = oldFont;
                target.FontSize = oldSize;
                target.IsTextBold = oldBold;
                target.IsTextItalic = oldItalic;
                target.IsTextUnderline = oldUnderline;
                target.IsTextStrikethrough = oldStrike;
            }));
    }

    public async Task SavePendingAnnotationsAsync(IPdfWriterEngine writerEngine)
    {
        CommitActiveFreeTextEdit();
        var pending = GetPendingAnnotations();
        if (!IsDirty) return;

        int stayPage = CurrentPage;
        await ApplyInPlaceEditAsync(
            (src, dst) => writerEngine.SaveAnnotations(src, dst, pending, Password),
            pageToFocusAfterReload: stayPage);
    }

    public static double ParseFontSize(string sizeLabel, double fallback = 13.0)
    {
        string digits = sizeLabel.Replace("pt", "", StringComparison.OrdinalIgnoreCase).Trim();
        return double.TryParse(digits, out double val) ? val : fallback;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _zoomDebounceCts?.Cancel();
        _zoomDebounceCts?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();

        _pageCharsCache.Clear();
        foreach (var page in Pages)
        {
            page.PageImage = null;
            page.ThumbnailImage = null;
        }

        Pages.Clear();
        _readerEngine.Dispose();

        ClearSnapshotStack(_fileUndoStack);
        ClearSnapshotStack(_fileRedoStack);
        try { if (Directory.Exists(_snapshotFolder)) Directory.Delete(_snapshotFolder, true); } catch { }
    }

    private sealed class DelegateUndoAction(Action execute, Action undo) : IUndoableAction
    {
        public void Execute() => execute();
        public void Undo() => undo();
    }

    public void SelectTextEdit(TextEditItemViewModel? item)
    {
        if (!ReferenceEquals(SelectedTextEdit, item))
            CommitActiveTextEdit();

        if (item is not null)
            SelectAnnotation(null);

        if (SelectedTextEdit is not null && !ReferenceEquals(SelectedTextEdit, item))
        {
            SelectedTextEdit.IsSelected = false;
            SelectedTextEdit.IsEditing = false;
        }

        SelectedTextEdit = item;
        if (item is not null)
        {
            item.IsSelected = true;
            SelectedFont = item.FontName;
            SelectedFontSize = $"{Math.Round(item.FontSize)} pt";
            SelectedColorHex = item.ColorHex;
            SyncFormatFlagsFromTextEdit(item);
        }
    }

    private void SyncFormatFlagsFromTextEdit(TextEditItemViewModel item)
    {
        IsBoldSelected = item.IsBold;
        IsItalicSelected = item.IsItalic;
        IsUnderlineSelected = item.IsUnderline;
        IsStrikethroughSelected = item.IsStrikethrough;
    }

    private void ApplyPropertiesToSelectedTextEdit()
    {
        if (SelectedTextEdit is null) return;
        var target = SelectedTextEdit;

        string newFont = string.IsNullOrWhiteSpace(SelectedFont) ? target.FontName : SelectedFont;
        double newSize = ParseFontSizePoints(SelectedFontSize, target.FontSize);
        string newColor = string.IsNullOrWhiteSpace(SelectedColorHex) ? target.ColorHex : SelectedColorHex;

        string oldFont = target.FontName;
        double oldSize = target.FontSize;
        string oldColor = target.ColorHex;

        if (oldFont == newFont && Math.Abs(oldSize - newSize) < 0.05 && oldColor == newColor)
            return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                target.FontName = newFont;
                target.FontSize = newSize;
                target.ColorHex = newColor;
            },
            undo: () =>
            {
                target.FontName = oldFont;
                target.FontSize = oldSize;
                target.ColorHex = oldColor;
            }));
    }

    private static double ParseFontSizePoints(string? sizeLabel, double fallback)
    {
        if (string.IsNullOrWhiteSpace(sizeLabel)) return fallback;
        string digits = sizeLabel.Replace("pt", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return double.TryParse(digits, out double parsed) ? Math.Clamp(parsed, 6, 144) : fallback;
    }

    public bool CommitActiveTextEdit()
    {
        var item = _editingTextEditItem ?? SelectedTextEdit;
        if (item is null || !item.IsEditing)
            return false;

        item.IsEditing = false;

        string oldText = _textEditContentBeforeEdit ?? item.TextContent;
        string newText = item.TextContent;
        _editingTextEditItem = null;
        _textEditContentBeforeEdit = null;

        if (!string.Equals(oldText, newText, StringComparison.Ordinal))
        {
            UndoManager.Execute(new DelegateUndoAction(
                execute: () => item.TextContent = newText,
                undo: () => item.TextContent = oldText));
        }

        return true;
    }

    public void BeginEditTextEdit(TextEditItemViewModel item)
    {
        if (!ReferenceEquals(_editingTextEditItem, item))
            CommitActiveTextEdit();

        SelectTextEdit(item);
        _editingTextEditItem = item;
        _textEditContentBeforeEdit = item.TextContent;
        item.IsEditing = true;
    }

    public TextEditItemViewModel? TryStartEditTextSegment(
        int pageIndex,
        PdfRect originalBounds,
        string originalText,
        string detectedFontName,
        double detectedFontSize,
        bool detectedBold,
        bool detectedItalic,
        string backgroundHex)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count) return null;
        var page = Pages[pageIndex];

        // Kiểm tra giao nhau (overlap) để không bao giờ tạo 2 khung đè lên cùng một vùng chữ
        var existing = page.TextEdits.FirstOrDefault(t =>
            RectsOverlap(t.OriginalBounds, originalBounds)
            || RectsOverlap(new PdfRect(t.X, t.Y, t.Width, t.Height), originalBounds));
        if (existing is not null)
        {
            BeginEditTextEdit(existing);
            return existing;
        }

        var item = new TextEditItemViewModel(
            pageIndex,
            originalBounds,
            originalText,
            detectedFontName,
            detectedFontSize,
            detectedBold,
            detectedItalic,
            colorHex: "#111827",
            backgroundColorHex: backgroundHex);

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                if (!page.TextEdits.Contains(item))
                    page.TextEdits.Add(item);
                BeginEditTextEdit(item);
                NotifyTextEditStateChanged();
            },
            undo: () =>
            {
                if (ReferenceEquals(_editingTextEditItem, item))
                {
                    _editingTextEditItem = null;
                    _textEditContentBeforeEdit = null;
                }
                if (SelectedTextEdit == item) SelectTextEdit(null);
                page.TextEdits.Remove(item);
                NotifyTextEditStateChanged();
            }));

        return item;
    }

    private static bool RectsOverlap(PdfRect a, PdfRect b) =>
        a.X < b.X + b.Width
        && a.X + a.Width > b.X
        && a.Y < b.Y + b.Height
        && a.Y + a.Height > b.Y;

    public void RecordTextEditMove(TextEditItemViewModel item, double oldX, double oldY, double newX, double newY)
    {
        if (Math.Abs(oldX - newX) < 0.5 && Math.Abs(oldY - newY) < 0.5) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () => item.MoveTo(newX, newY),
            undo: () => item.MoveTo(oldX, oldY)));
    }

    public void RecordTextEditResize(TextEditItemViewModel item, double oldW, double oldH, double newW, double newH)
    {
        if (Math.Abs(oldW - newW) < 0.5 && Math.Abs(oldH - newH) < 0.5) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () => item.ResizeTo(newW, newH),
            undo: () => item.ResizeTo(oldW, oldH)));
    }

    public void AlignSelectedTextEdit(string mode)
    {
        if (SelectedTextEdit is null) return;
        var target = SelectedTextEdit;
        if (target.PageIndex < 0 || target.PageIndex >= Pages.Count) return;

        var page = Pages[target.PageIndex];
        double oldX = target.X;
        double oldY = target.Y;
        double oldW = target.Width;
        var oldAlign = target.Alignment;

        double newX = oldX;
        double newY = oldY;
        double newW = oldW;
        var newAlign = oldAlign;

        switch (mode)
        {
            case "PageCenterH":
                newX = Math.Max(0, (page.WidthPoints - oldW) / 2.0);
                newAlign = TextHorizontalAlignment.Center;
                break;

            case "PageCenterV":
                newY = Math.Max(0, (page.HeightPoints - target.Height) / 2.0);
                break;

            case "Left":
                newX = Math.Min(48.0, Math.Max(0, page.WidthPoints * 0.08));
                newAlign = TextHorizontalAlignment.Left;
                break;

            case "Right":
                double rightMargin = Math.Min(48.0, page.WidthPoints * 0.08);
                newX = Math.Max(0, page.WidthPoints - rightMargin - oldW);
                newAlign = TextHorizontalAlignment.Right;
                break;
        }

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                target.MoveTo(newX, newY);
                target.ResizeTo(newW, target.Height, lockManualWidth: false);
                target.Alignment = newAlign;
            },
            undo: () =>
            {
                target.MoveTo(oldX, oldY);
                target.ResizeTo(oldW, target.Height, lockManualWidth: false);
                target.Alignment = oldAlign;
            }));
    }

    public void DeleteTextEdit(TextEditItemViewModel item)
    {
        if (item.PageIndex < 0 || item.PageIndex >= Pages.Count) return;
        var page = Pages[item.PageIndex];
        if (!page.TextEdits.Contains(item)) return;

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                if (SelectedTextEdit == item) SelectTextEdit(null);
                page.TextEdits.Remove(item);
                NotifyTextEditStateChanged();
            },
            undo: () =>
            {
                if (!page.TextEdits.Contains(item))
                    page.TextEdits.Add(item);
                SelectTextEdit(item);
                NotifyTextEditStateChanged();
            }));
    }

    public void ClearAllTextEdits()
    {
        var targets = Pages
            .SelectMany(p => p.TextEdits.Select(t => (Page: p, Item: t)))
            .ToList();

        if (targets.Count == 0)
        {
            NotifyTextEditStateChanged();
            return;
        }

        UndoManager.Execute(new DelegateUndoAction(
            execute: () =>
            {
                foreach (var (page, item) in targets)
                {
                    if (SelectedTextEdit == item) SelectTextEdit(null);
                    page.TextEdits.Remove(item);
                }
                NotifyTextEditStateChanged();
            },
            undo: () =>
            {
                foreach (var (page, item) in targets)
                {
                    if (!page.TextEdits.Contains(item))
                        page.TextEdits.Add(item);
                }
                NotifyTextEditStateChanged();
            }));
    }

    public List<TextEditPatch> GetPendingTextEdits() =>
        Pages.SelectMany(p => p.TextEdits)
            .Select(t => t.ToPatch())
            .ToList();

    public BitmapSource? RenderPageForPrint(int pageIndex, double dpi = 240.0)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count)
            return null;

        var page = Pages[pageIndex];
        double scale = dpi / 72.0;

        double maxPts = Math.Max(page.WidthPoints, page.HeightPoints);
        if (maxPts * scale > 3400.0 && maxPts > 0)
            scale = Math.Clamp(3400.0 / maxPts, 1.0, 6.0);

        var rendered = _readerEngine.RenderPage(pageIndex, scale);

        var bmp = BitmapSource.Create(
            rendered.Width,
            rendered.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            rendered.BgraPixels,
            rendered.Stride);

        bmp.Freeze();
        return bmp;
    }
}