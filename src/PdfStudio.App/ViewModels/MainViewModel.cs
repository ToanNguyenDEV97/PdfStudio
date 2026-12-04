using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PdfStudio.App.Services;
using PdfStudio.Core.Interfaces;
using PdfStudio.Core.Models;
using PdfStudio.Engines.IText;
using PdfStudio.Core;
using PdfStudio.App.Views;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Diagnostics;

namespace PdfStudio.App.ViewModels;
public enum LeftPaneTab
{
    Thumbnails,
    Bookmarks,
    Comments,
    Attachments
}

public partial class MainViewModel : ObservableObject
{
    private readonly IPdfWriterEngine _writerEngine = new ITextWriterEngine();
    private CancellationTokenSource? _searchDebounceCts;

    public ObservableCollection<DocumentTabViewModel> Tabs { get; } = [];
    public ObservableCollection<RecentFileItem> RecentFiles { get; } = [];
    public bool HasRecentFiles => RecentFiles.Count > 0;

    public MainViewModel()
    {
        RecentFiles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRecentFiles));
        foreach (var item in RecentFilesService.Load())
            RecentFiles.Add(item);

        var savedAppearance = ThemeService.LoadSettings();
        _isDarkMode = savedAppearance.IsDarkMode;
        _paperTintMode = savedAppearance.PaperTintMode;
        _pageLayoutMode = savedAppearance.PageLayoutMode;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(HasActiveTab))]
    private DocumentTabViewModel? _activeTab;

    [ObservableProperty] private bool _isLeftPaneVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThumbnailsTabActive))]
    [NotifyPropertyChangedFor(nameof(IsBookmarksTabActive))]
    [NotifyPropertyChangedFor(nameof(IsCommentsTabActive))]
    [NotifyPropertyChangedFor(nameof(IsAttachmentsTabActive))]
    private LeftPaneTab _activeLeftPaneTab = LeftPaneTab.Thumbnails;

    public bool IsThumbnailsTabActive => ActiveLeftPaneTab == LeftPaneTab.Thumbnails;
    public bool IsBookmarksTabActive => ActiveLeftPaneTab == LeftPaneTab.Bookmarks;
    public bool IsCommentsTabActive => ActiveLeftPaneTab == LeftPaneTab.Comments;
    public bool IsAttachmentsTabActive => ActiveLeftPaneTab == LeftPaneTab.Attachments;
    [ObservableProperty] private bool _isRightPaneVisible = true;
    [ObservableProperty] private bool _isSearchBarVisible;
    [ObservableProperty] private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHandTool))]
    [NotifyPropertyChangedFor(nameof(IsSelectTextTool))]
    [NotifyPropertyChangedFor(nameof(IsSelectObjectTool))]
    [NotifyPropertyChangedFor(nameof(IsEditTextMode))]
    [NotifyPropertyChangedFor(nameof(IsHighlightTool))]
    [NotifyPropertyChangedFor(nameof(IsUnderlineTool))]
    [NotifyPropertyChangedFor(nameof(IsStickyNoteTool))]
    [NotifyPropertyChangedFor(nameof(IsFreeTextTool))]
    [NotifyPropertyChangedFor(nameof(IsInkTool))]
    [NotifyPropertyChangedFor(nameof(IsRedactionTool))]
    private ViewerToolMode _activeTool = ViewerToolMode.SelectText;

    [ObservableProperty]
    private bool _isBusy;
    [ObservableProperty]
    private bool _isModalOverlayVisible;

    private bool? ShowDimmedDialog(Window dialog)
    {
        dialog.Owner = Application.Current.MainWindow;
        dialog.SourceInitialized += (_, _) => ThemeService.ApplyWindowDarkChrome(dialog, IsDarkMode);
        IsModalOverlayVisible = true;
        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            IsModalOverlayVisible = false;
        }
    }

    [ObservableProperty]
    private string _busyMessage = "Đang xử lý...";

    private async Task<bool> RunBusyAsync(string message, Func<Task> work)
    {
        if (IsBusy) return false;

        BusyMessage = message;
        IsBusy = true;
        try
        {
            await work();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }
    [ObservableProperty]
    private bool _isDarkMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaperOriginal))]
    [NotifyPropertyChangedFor(nameof(IsPaperSepia))]
    [NotifyPropertyChangedFor(nameof(IsPaperNight))]
    [NotifyPropertyChangedFor(nameof(PaperSurfaceHex))]
    private PaperTintMode _paperTintMode = PaperTintMode.Original;

    public bool IsPaperOriginal => PaperTintMode == PaperTintMode.Original;
    public bool IsPaperSepia => PaperTintMode == PaperTintMode.Sepia;
    public bool IsPaperNight => PaperTintMode == PaperTintMode.Night;

    public string PaperSurfaceHex => PaperTintMode switch
    {
        PaperTintMode.Sepia => "#F6ECD2",
        PaperTintMode.Night => "#1E222B",
        _ => "#FFFFFF"
    };

    partial void OnIsDarkModeChanged(bool value)
    {
        ThemeService.ApplyTheme(value);
        SaveAppearanceSettings();
    }

    partial void OnPaperTintModeChanged(PaperTintMode value) => SaveAppearanceSettings();

    private void SaveAppearanceSettings() =>
        ThemeService.SaveSettings(new AppearanceSettings
        {
            IsDarkMode = IsDarkMode,
            PaperTintMode = PaperTintMode,
            PageLayoutMode = PageLayoutMode
        });

    [RelayCommand]
    private void ToggleDarkMode() => IsDarkMode = !IsDarkMode;

    [RelayCommand]
    private void SetPaperTint(string? modeName)
    {
        if (Enum.TryParse<PaperTintMode>(modeName, out var mode))
            PaperTintMode = mode;
    }

    private bool _wasLeftPaneVisibleBeforePresentation;
    private bool _wasRightPaneVisibleBeforePresentation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSinglePageLayout))]
    [NotifyPropertyChangedFor(nameof(IsTwoPageLayout))]
    [NotifyPropertyChangedFor(nameof(IsBookViewLayout))]
    private PageLayoutMode _pageLayoutMode = PageLayoutMode.SinglePage;

    public bool IsSinglePageLayout => PageLayoutMode == PageLayoutMode.SinglePage;
    public bool IsTwoPageLayout => PageLayoutMode == PageLayoutMode.TwoPage;
    public bool IsBookViewLayout => PageLayoutMode == PageLayoutMode.BookView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChromeVisible))]
    private bool _isPresentationMode;

    public bool IsChromeVisible => !IsPresentationMode;

    partial void OnPageLayoutModeChanged(PageLayoutMode value) => SaveAppearanceSettings();

    partial void OnIsPresentationModeChanged(bool value)
    {
        if (value)
        {
            _wasLeftPaneVisibleBeforePresentation = IsLeftPaneVisible;
            _wasRightPaneVisibleBeforePresentation = IsRightPaneVisible;
            IsLeftPaneVisible = false;
            IsRightPaneVisible = false;
        }
        else
        {
            IsLeftPaneVisible = _wasLeftPaneVisibleBeforePresentation;
            IsRightPaneVisible = _wasRightPaneVisibleBeforePresentation;
        }
    }

    [RelayCommand]
    private void SetPageLayout(string? modeName)
    {
        if (Enum.TryParse<PageLayoutMode>(modeName, out var mode))
            PageLayoutMode = mode;
    }

    [RelayCommand]
    private void CyclePageLayout()
    {
        PageLayoutMode = PageLayoutMode switch
        {
            PageLayoutMode.SinglePage => PageLayoutMode.TwoPage,
            PageLayoutMode.TwoPage => PageLayoutMode.BookView,
            _ => PageLayoutMode.SinglePage
        };
    }

    [RelayCommand]
    private void TogglePresentationMode() => IsPresentationMode = !IsPresentationMode;

    [RelayCommand]
    private void ExitPresentationMode()
    {
        if (IsPresentationMode)
            IsPresentationMode = false;
    }

    public bool IsHandTool => ActiveTool == ViewerToolMode.Hand;
    public bool IsSelectTextTool => ActiveTool == ViewerToolMode.SelectText;
    public bool IsSelectObjectTool => ActiveTool == ViewerToolMode.SelectObject;
    public bool IsHighlightTool => ActiveTool == ViewerToolMode.Highlight;
    public bool IsUnderlineTool => ActiveTool == ViewerToolMode.Underline;
    public bool IsStickyNoteTool => ActiveTool == ViewerToolMode.StickyNote;
    public bool IsFreeTextTool => ActiveTool == ViewerToolMode.FreeText;
    public bool IsInkTool => ActiveTool == ViewerToolMode.Ink;
    public bool IsRedactionTool => ActiveTool == ViewerToolMode.Redaction;

    public bool IsEditTextMode
    {
        get => ActiveTool == ViewerToolMode.EditText;
        set => ActiveTool = value ? ViewerToolMode.EditText : ViewerToolMode.SelectText;
    }

    public string[] AvailableFonts { get; } = ["Arial", "Times New Roman", "Calibri", "Tahoma", "Segoe UI"];
    public string[] AvailableFontSizes { get; } = ["10 pt", "11 pt", "12 pt", "14 pt", "16 pt", "18 pt", "24 pt"];

    public bool HasActiveTab => ActiveTab is not null;

    public string WindowTitle => ActiveTab is null
        ? "PdfStudio (Nội bộ)"
        : $"PdfStudio (Nội bộ) - {ActiveTab.FileName}";

    partial void OnActiveTabChanging(DocumentTabViewModel? oldValue, DocumentTabViewModel? newValue) =>
        oldValue?.CommitActiveFreeTextEdit();

    partial void OnSearchQueryChanged(string value)
    {
        if (!IsSearchBarVisible || ActiveTab is null) return;

        _searchDebounceCts?.Cancel();
        _searchDebounceCts = new CancellationTokenSource();
        var token = _searchDebounceCts.Token;

        _ = DebounceSearchAsync(token);
    }

    private async Task DebounceSearchAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token);
            if (!token.IsCancellationRequested && ActiveTab is not null)
                await ActiveTab.SearchAsync(SearchQuery);
        }
        catch (OperationCanceledException) { }
    }

    // =========================================================
    // 1. QUẢN LÝ TỆP & TAB (MỞ, LƯU, ĐÓNG CÓ CẢNH BÁO)
    // =========================================================
    [RelayCommand]
    private void OpenFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Mở tài liệu PDF",
            Filter = "PDF Files (*.pdf)|*.pdf|All Files (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog() == true)
        {
            foreach (var path in dialog.FileNames)
                OpenDocumentFromPath(path);
        }
    }
    public void OpenDocumentFromPath(string filePath)
    {
        if (!File.Exists(filePath))
        {
            var stale = RecentFiles.FirstOrDefault(r =>
                string.Equals(r.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (stale is not null)
            {
                RecentFiles.Remove(stale);
                RecentFilesService.Save(RecentFiles);
                AppDialog.Warning(
                    $"Tệp \"{stale.FileName}\" không còn tồn tại hoặc đã bị di chuyển.\nĐã tự động xóa khỏi danh sách gần đây.",
                    "Không tìm thấy tệp");
            }
            return;
        }

        var existing = Tabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            ActiveTab = existing;
            RecordRecentFile(filePath);
            return;
        }

        string fileName = Path.GetFileName(filePath);
        string? password = null;

        while (true)
        {
            try
            {
                var newTab = new DocumentTabViewModel(filePath, password);
                Tabs.Add(newTab);
                ActiveTab = newTab;
                RecordRecentFile(filePath);
                return;
            }
            catch (PdfPasswordRequiredException ex)
            {
                string promptMsg = ex.IsIncorrectPassword
                    ? $"Mật khẩu không đúng.\nVui lòng nhập lại mật khẩu cho tệp \"{fileName}\":"
                    : $"Tệp \"{fileName}\" được bảo vệ bằng mật khẩu.\nNhập mật khẩu để mở tài liệu:";

                password = AppDialog.Prompt("Yêu cầu mật khẩu PDF", promptMsg, isPassword: true);
                if (password is null)
                    return;
            }
            catch (Exception ex)
            {
                AppDialog.Error(
                    $"Không thể mở tệp \"{fileName}\".\nChi tiết: {ex.Message}",
                    "Lỗi mở tệp PDF");
                return;
            }
        }
    }
    private void RecordRecentFile(string filePath)
    {
        string fullPath = Path.GetFullPath(filePath);
        var existing = RecentFiles.FirstOrDefault(r =>
            string.Equals(r.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
            RecentFiles.Remove(existing);

        RecentFiles.Insert(0, new RecentFileItem
        {
            FilePath = fullPath,
            FileName = Path.GetFileName(fullPath),
            DirectoryPath = Path.GetDirectoryName(fullPath) ?? string.Empty,
            LastOpenedUtc = DateTime.UtcNow
        });

        while (RecentFiles.Count > RecentFilesService.MaxItems)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);

        RecentFilesService.Save(RecentFiles);
    }

    [RelayCommand]
    private void OpenRecentFile(RecentFileItem? item)
    {
        if (item is not null)
            OpenDocumentFromPath(item.FilePath);
    }

    [RelayCommand]
    private void RemoveRecentFile(RecentFileItem? item)
    {
        if (item is null) return;
        RecentFiles.Remove(item);
        RecentFilesService.Save(RecentFiles);
    }

    [RelayCommand]
    private void ClearRecentFiles()
    {
        if (RecentFiles.Count == 0) return;
        RecentFiles.Clear();
        RecentFilesService.Save(RecentFiles);
    }

    [RelayCommand]
    private async Task SaveDocumentAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        tab.CommitActiveFreeTextEdit();
        tab.CommitActiveTextEdit();

        if (tab.HasPendingTextEdits)
        {
            await ApplyTextEditsAsync();
            return;
        }

        if (!tab.IsDirty)
        {
            AppDialog.Info("Không có ghi chú hay thay đổi mới cần lưu.", "Lưu tài liệu");
            return;
        }

        try
        {
            await RunBusyAsync("Đang lưu tài liệu PDF...", () =>
                tab.SavePendingAnnotationsAsync(_writerEngine));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể lưu ghi chú vào tệp PDF.\nChi tiết: {ex.Message}", "Lỗi lưu tệp");
        }
    }

    [RelayCommand]
    private async Task SaveCopyAsync()
    {
        if (ActiveTab is null || string.IsNullOrEmpty(ActiveTab.FilePath) || IsBusy) return;
        var tab = ActiveTab;
        tab.CommitActiveFreeTextEdit();

        var dialog = new SaveFileDialog
        {
            Title = "Lưu thành bản sao",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(tab.FileName)}_copy.pdf"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            string sourcePath = tab.FilePath;
            string? currentPassword = tab.Password;
            bool isDirty = tab.IsDirty;
            var pending = tab.GetPendingAnnotations();

            bool completed = await RunBusyAsync("Đang xuất bản sao PDF...", () =>
                Task.Run(() =>
                {
                    if (isDirty)
                        _writerEngine.SaveAnnotations(sourcePath, dialog.FileName, pending, currentPassword);
                    else
                        File.Copy(sourcePath, dialog.FileName, overwrite: true);
                }));

            if (completed)
                AppDialog.Success("Đã lưu bản sao thành công.", "Lưu bản sao");
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Lỗi lưu tệp: {ex.Message}", "Lỗi lưu tệp");
        }
    }

    [RelayCommand]
    private async Task CloseTabAsync(DocumentTabViewModel? tab)
    {
        if (tab is null) return;
        if (!await EnsureTabSavedIfDirtyAsync(tab, "đóng tab này"))
            return;

        await Task.Yield();

        int index = Tabs.IndexOf(tab);
        if (index < 0) return;

        Tabs.Remove(tab);
        tab.Dispose();

        if (ActiveTab == tab)
        {
            ActiveTab = Tabs.Count > 0
                ? Tabs[Math.Clamp(index - 1, 0, Tabs.Count - 1)]
                : null;
        }
    }

    public bool HasAnyDirtyTab()
    {
        foreach (var tab in Tabs)
        {
            tab.CommitActiveFreeTextEdit();
            tab.CommitActiveTextEdit();
        }
        return Tabs.Any(t => t.IsDirty || t.HasPendingTextEdits);
    }

    public async Task<bool> ConfirmSaveAllDirtyTabsAsync()
    {
        foreach (var tab in Tabs.ToList())
        {
            if (!await EnsureTabSavedIfDirtyAsync(tab, "thoát ứng dụng"))
                return false;
        }
        return true;
    }

    private async Task<bool> EnsureTabSavedIfDirtyAsync(DocumentTabViewModel tab, string actionDescription)
    {
        tab.CommitActiveFreeTextEdit();
        tab.CommitActiveTextEdit();

        if (!tab.IsDirty && !tab.HasPendingTextEdits)
            return true;

        var choice = AppDialog.ConfirmSave(tab.FileName, actionDescription);
        if (choice == MessageBoxResult.Cancel)
            return false;

        if (choice == MessageBoxResult.Yes)
        {
            try
            {
                if (tab.HasPendingTextEdits)
                {
                    await ApplyTextEditsAsync();
                    return !tab.HasPendingTextEdits && !tab.IsDirty;
                }

                await RunBusyAsync($"Đang lưu \"{tab.FileName}\"...", () =>
                    tab.SavePendingAnnotationsAsync(_writerEngine));
            }
            catch (Exception ex)
            {
                AppDialog.Error($"Không thể lưu \"{tab.FileName}\".\nChi tiết: {ex.Message}", "Lỗi lưu tệp");
                return false;
            }
        }

        return true;
    }

    public void DisposeAllTabs()
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();

        foreach (var tab in Tabs)
            tab.Dispose();
        Tabs.Clear();
    }

    // =========================================================
    // 2. ĐIỀU HƯỚNG, ZOOM, TÌM KIẾM & IN ẤN
    // =========================================================
    [RelayCommand] private void ToggleLeftPane() => IsLeftPaneVisible = !IsLeftPaneVisible;
    [RelayCommand] private void ToggleRightPane() => IsRightPaneVisible = !IsRightPaneVisible;
    [RelayCommand] private void CopySelection() => ActiveTab?.CopySelectedText();
    [RelayCommand]
    private async Task PrintDocumentAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        tab.CommitActiveFreeTextEdit();
        tab.CommitActiveTextEdit();

        var dialog = new PrintOptionsDialog(tab);
        if (ShowDimmedDialog(dialog) != true || dialog.ResultOptions is null)
            return;

        var options = dialog.ResultOptions;

        try
        {
            BusyMessage = $"Đang gửi tài liệu \"{tab.FileName}\" tới máy in...";
            IsBusy = true;

            await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);

            PdfPrintService.Print(tab, options);
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể in tài liệu.\nChi tiết: {ex.Message}", "Lỗi in ấn");
        }
        finally
        {
            IsBusy = false;
        }
    }
    private int GetPageStepDelta(int direction)
    {
        if (ActiveTab is null || PageLayoutMode == PageLayoutMode.SinglePage)
            return direction;

        int current = ActiveTab.CurrentPage;
        if (PageLayoutMode == PageLayoutMode.BookView)
        {
            if (direction > 0 && current == 1) return 1;
            if (direction < 0 && current == 2) return -1;
        }

        return direction * 2;
    }
    [RelayCommand]
    private void PreviousPage()
    {
        if (ActiveTab is null || ActiveTab.CurrentPage <= 1) return;
        int target = Math.Max(1, ActiveTab.CurrentPage + GetPageStepDelta(-1));
        ActiveTab.NavigateToPage(target - 1);
    }
    [RelayCommand]
    private void NextPage()
    {
        if (ActiveTab is null || ActiveTab.CurrentPage >= ActiveTab.TotalPages) return;
        int target = Math.Min(ActiveTab.TotalPages, ActiveTab.CurrentPage + GetPageStepDelta(+1));
        ActiveTab.NavigateToPage(target - 1);
    }
    [RelayCommand] private void FitWidth() => ActiveTab?.RequestFitWidth();
    [RelayCommand] private void FitPage() => ActiveTab?.RequestFitPage();
    [RelayCommand] private void ResetZoom() => ActiveTab?.ResetZoom();

    [RelayCommand]
    private void ZoomIn()
    {
        if (ActiveTab is not null)
            ActiveTab.ZoomPercent = Math.Min(400, ActiveTab.ZoomPercent + 15);
    }

    [RelayCommand]
    private void ZoomOut()
    {
        if (ActiveTab is not null)
            ActiveTab.ZoomPercent = Math.Max(25, ActiveTab.ZoomPercent - 15);
    }

    [RelayCommand]
    private void SelectPage(PdfPageViewModel? page)
    {
        if (ActiveTab is not null && page is not null)
            ActiveTab.NavigateToPage(page.PageIndex);
    }

    [RelayCommand]
    private void OpenSearchBar()
    {
        if (ActiveTab is null) return;
        IsSearchBarVisible = true;
    }

    [RelayCommand]
    private void CloseSearchBar()
    {
        _searchDebounceCts?.Cancel();
        IsSearchBarVisible = false;
        SearchQuery = string.Empty;
        ActiveTab?.ClearSearchHighlights();
    }

    [RelayCommand]
    private async Task ExecuteSearchAsync()
    {
        if (ActiveTab is null) return;
        _searchDebounceCts?.Cancel();
        await ActiveTab.SearchAsync(SearchQuery);
    }

    [RelayCommand] private void FindNext() => ActiveTab?.NextSearchMatch();
    [RelayCommand] private void FindPrevious() => ActiveTab?.PreviousSearchMatch();
    private void ToggleLeftPaneTab(LeftPaneTab targetTab)
    {
        if (IsLeftPaneVisible && ActiveLeftPaneTab == targetTab)
        {
            IsLeftPaneVisible = false;
            return;
        }

        IsLeftPaneVisible = true;
        ActiveLeftPaneTab = targetTab;
    }

    [RelayCommand] private void ShowThumbnailsPane() => ToggleLeftPaneTab(LeftPaneTab.Thumbnails);
    [RelayCommand] private void ShowBookmarksPane() => ToggleLeftPaneTab(LeftPaneTab.Bookmarks);
    [RelayCommand] private void ShowAttachmentsPane() => ToggleLeftPaneTab(LeftPaneTab.Attachments);
    [RelayCommand] private void ShowCommentsPane() => ToggleLeftPaneTab(LeftPaneTab.Comments);

    [RelayCommand]
    private void NavigateToComment(CommentItemViewModel? item)
    {
        if (ActiveTab is null || item is null) return;

        ActiveTab.NavigateToPage(item.PageIndex);
        if (item.SourceAnnotation is not null)
            ActiveTab.SelectAnnotation(item.SourceAnnotation);
    }

    [RelayCommand]
    private void EditComment(CommentItemViewModel? item)
    {
        if (ActiveTab is null || item?.SourceAnnotation is null) return;

        var target = item.SourceAnnotation;
        ActiveTab.NavigateToPage(item.PageIndex);
        ActiveTab.SelectAnnotation(target);

        if (target.IsStickyNote)
        {
            string? updated = AppDialog.Prompt(
                "Sửa nội dung ghi chú",
                $"Nhập nội dung ghi chú cho Trang {item.PageNumber} (Ctrl+Enter để lưu):",
                target.TextContent,
                isMultiline: true);

            if (updated is not null)
                ActiveTab.UpdateAnnotationText(target, updated.Trim());
        }
        else if (target.IsFreeText)
        {
            ActiveTab.BeginEditFreeText(target);
        }
    }

    [RelayCommand]
    private void DeleteComment(CommentItemViewModel? item)
    {
        if (ActiveTab is null || item?.SourceAnnotation is null) return;

        ActiveTab.CommitActiveFreeTextEdit();
        ActiveTab.SelectAnnotation(item.SourceAnnotation);
        ActiveTab.DeleteSelectedAnnotation();
    }

    [RelayCommand]
    private void NavigateToBookmark(PdfBookmarkItem? item)
    {
        if (ActiveTab is not null && item is not null && item.PageIndex >= 0)
            ActiveTab.NavigateToPage(item.PageIndex);
    }

    // =========================================================
    // 3. CÔNG CỤ GHI CHÚ, THUỘC TÍNH & UNDO / REDO
    // =========================================================
    [RelayCommand] private void SetHandTool() => ActiveTool = ViewerToolMode.Hand;
    [RelayCommand] private void SetSelectTextTool() => ActiveTool = ViewerToolMode.SelectText;
    [RelayCommand] private void SetSelectObjectTool() => ActiveTool = ViewerToolMode.SelectObject;

    [RelayCommand]
    private void SetHighlightTool()
    {
        ActiveTool = ViewerToolMode.Highlight;
        if (ActiveTab is not null) ActiveTab.SelectedColorHex = "#FACC15";
    }

    [RelayCommand]
    private void SetUnderlineTool()
    {
        ActiveTool = ViewerToolMode.Underline;
        if (ActiveTab is not null) ActiveTab.SelectedColorHex = "#16A34A";
    }

    [RelayCommand]
    private void SetStickyNoteTool()
    {
        ActiveTool = ViewerToolMode.StickyNote;
        if (ActiveTab is not null) ActiveTab.SelectedColorHex = "#F59E0B";
    }

    [RelayCommand]
    private void SetFreeTextTool()
    {
        ActiveTool = ViewerToolMode.FreeText;
        if (ActiveTab is not null) ActiveTab.SelectedColorHex = "#111827";
    }

    [RelayCommand]
    private void SetInkTool()
    {
        ActiveTool = ViewerToolMode.Ink;
        if (ActiveTab is not null) ActiveTab.SelectedColorHex = "#B91C1C";
    }
    [RelayCommand]
    private void SetRedactionTool()
    {
        ActiveTool = ViewerToolMode.Redaction;
        if (ActiveTab is not null) ActiveTab.SelectedColorHex = "#DC2626";
    }

    [RelayCommand]
    private void SelectColor(string? hex)
    {
        if (ActiveTab is null || string.IsNullOrWhiteSpace(hex)) return;
        ActiveTab.SelectedColorHex = hex;
        if (ActiveTab.SelectedAnnotation is not null || ActiveTab.SelectedTextEdit is not null)
            ActiveTab.ApplyPropertiesToSelectedAnnotation();
    }

    [RelayCommand] private void ApplyPropertiesToSelection() => ActiveTab?.ApplyPropertiesToSelectedAnnotation();
    [RelayCommand] private void ToggleBold() => ActiveTab?.ToggleTextFormat(bold: true);
    [RelayCommand] private void ToggleItalic() => ActiveTab?.ToggleTextFormat(italic: true);
    [RelayCommand] private void ToggleUnderline() => ActiveTab?.ToggleTextFormat(underline: true);
    [RelayCommand] private void ToggleStrikethrough() => ActiveTab?.ToggleTextFormat(strikethrough: true);
    [RelayCommand]
    private async Task UndoAsync()
    {
        if (ActiveTab is not null)
            await ActiveTab.UndoAsync();
    }

    [RelayCommand]
    private async Task RedoAsync()
    {
        if (ActiveTab is not null)
            await ActiveTab.RedoAsync();
    }
    [RelayCommand]
    private void DeleteSelectedAnnotation()
    {
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
            return;

        ActiveTab?.DeleteSelectedAnnotation();
    }

    // =========================================================
    // 4. TỔ CHỨC TRANG & BẢO MẬT (ITEXT / QPDF)
    // =========================================================
    [RelayCommand]
    private async Task MergeFilesAsync()
    {
        if (IsBusy) return;

        var openDialog = new OpenFileDialog
        {
            Title = "Chọn các tệp PDF muốn gộp (giữ Ctrl để chọn nhiều file)",
            Filter = "PDF Files (*.pdf)|*.pdf",
            Multiselect = true
        };

        if (openDialog.ShowDialog() != true) return;
        if (openDialog.FileNames.Length < 2)
        {
            AppDialog.Warning("Vui lòng chọn ít nhất 2 tệp PDF để gộp.", "Gộp PDF");
            return;
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp PDF sau khi gộp",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = "Tai_lieu_da_gop.pdf"
        };

        if (saveDialog.ShowDialog() != true) return;

        try
        {
            string[] inputFiles = openDialog.FileNames;
            string outputPath = saveDialog.FileName;

            bool completed = await RunBusyAsync($"Đang gộp {inputFiles.Length} tệp PDF...", () =>
                Task.Run(() => _writerEngine.MergeFiles(inputFiles, outputPath)));

            if (completed)
                OpenDocumentFromPath(outputPath);
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể gộp tệp PDF.\nChi tiết: {ex.Message}", "Lỗi gộp PDF");
        }
    }

    [RelayCommand]
    private async Task SplitPagesAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;

        string? rangeInput = AppDialog.Prompt(
            "Tách trang PDF",
            $"Nhập các trang muốn tách (Tổng: {tab.TotalPages} trang).\nVí dụ: 1-3, 5, 8",
            $"{tab.CurrentPage}");

        if (string.IsNullOrWhiteSpace(rangeInput)) return;

        var pages = ParsePageRanges(rangeInput, tab.TotalPages);
        if (pages.Count == 0)
        {
            AppDialog.Warning("Định dạng dải trang không hợp lệ.", "Tách trang");
            return;
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp PDF đã tách",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(tab.FileName)}_tach.pdf"
        };

        if (saveDialog.ShowDialog() != true) return;

        try
        {
            string sourcePath = tab.FilePath;
            string outputPath = saveDialog.FileName;
            string? currentPassword = tab.Password;

            bool completed = await RunBusyAsync("Đang tách trang PDF...", () =>
                Task.Run(() => _writerEngine.ExtractPages(sourcePath, outputPath, pages, currentPassword)));

            if (completed)
                OpenDocumentFromPath(outputPath);
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể tách trang.\nChi tiết: {ex.Message}", "Lỗi tách trang");
        }
    }

    [RelayCommand]
    private async Task RotateCurrentPageAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        if (!await EnsureTabSavedIfDirtyAsync(tab, "xoay trang")) return;

        int pageNum = tab.CurrentPage;
        string? currentPassword = tab.Password;
        try
        {
            await RunBusyAsync($"Đang xoay trang {pageNum}...", () =>
                tab.ApplyInPlaceEditAsync(
                    (src, dst) => _writerEngine.RotatePage(src, dst, pageNum, 90, currentPassword),
                    pageToFocusAfterReload: pageNum));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể xoay trang {pageNum}.\nChi tiết: {ex.Message}", "Lỗi xoay trang");
        }
    }

    [RelayCommand]
    private async Task DeleteCurrentPageAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        if (tab.TotalPages <= 1)
        {
            AppDialog.Warning("Không thể xóa trang cuối cùng của tài liệu.", "Xóa trang");
            return;
        }

        if (!await EnsureTabSavedIfDirtyAsync(tab, "xóa trang")) return;

        int pageNum = tab.CurrentPage;
        if (!AppDialog.Confirm(
            $"Bạn có chắc chắn muốn xóa vĩnh viễn Trang {pageNum} khỏi tệp \"{tab.FileName}\" không?",
            "Xác nhận xóa trang",
            confirmText: "Xóa trang",
            cancelText: "Hủy"))
            return;

        string? currentPassword = tab.Password;
        try
        {
            await RunBusyAsync($"Đang xóa trang {pageNum}...", () =>
                tab.ApplyInPlaceEditAsync(
                    (src, dst) => _writerEngine.DeletePage(src, dst, pageNum, currentPassword),
                    pageToFocusAfterReload: Math.Max(1, pageNum - 1)));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể xóa trang {pageNum}.\nChi tiết: {ex.Message}", "Lỗi xóa trang");
        }
    }

    [RelayCommand]
    private async Task CompressCurrentFileAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp PDF sau khi nén",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(tab.FileName)}_nen.pdf"
        };

        if (saveDialog.ShowDialog() != true) return;

        try
        {
            string sourcePath = tab.FilePath;
            string outputPath = saveDialog.FileName;
            string? currentPassword = tab.Password;
            long beforeBytes = new FileInfo(sourcePath).Length;

            bool completed = await RunBusyAsync("Đang nén dung lượng PDF...", () =>
                Task.Run(() => _writerEngine.CompressFile(sourcePath, outputPath, currentPassword)));

            if (!completed) return;

            long afterBytes = new FileInfo(outputPath).Length;
            double savedPercent = beforeBytes > 0 ? (1.0 - (double)afterBytes / beforeBytes) * 100.0 : 0;

            AppDialog.Success(
                $"Đã nén xong!\nDung lượng cũ: {beforeBytes / 1024.0:N0} KB\nDung lượng mới: {afterBytes / 1024.0:N0} KB (giảm {savedPercent:0.#}%).",
                "Nén dung lượng PDF");

            OpenDocumentFromPath(outputPath);
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Lỗi khi nén tệp.\nChi tiết: {ex.Message}", "Lỗi nén PDF");
        }
    }

    [RelayCommand]
    private async Task ProtectWithPasswordAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;

        string? password = AppDialog.Prompt(
            "Đặt mật khẩu bảo vệ PDF (AES-256)",
            "Nhập mật khẩu yêu cầu khi mở tệp PDF mới:",
            isPassword: true);

        if (string.IsNullOrEmpty(password)) return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp PDF đã mã hóa",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(tab.FileName)}_baomat.pdf"
        };

        if (saveDialog.ShowDialog() != true) return;

        try
        {
            string sourcePath = tab.FilePath;
            string outputPath = saveDialog.FileName;
            string? currentPassword = tab.Password;

            bool completed = await RunBusyAsync("Đang mã hóa PDF (AES-256)...", () =>
                Task.Run(() => _writerEngine.ProtectWithPassword(sourcePath, outputPath, password, password, currentPassword: currentPassword)));

            if (completed)
                AppDialog.Success("Đã tạo tệp PDF bảo vệ bằng mật khẩu AES-256 thành công.", "Bảo mật PDF");
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể mã hóa tệp.\nChi tiết: {ex.Message}", "Lỗi bảo mật");
        }
    }
    [RelayCommand]
    private void ClearRedactionMarks()
    {
        ActiveTab?.ClearAllRedactionMarks();
        if (ActiveTool == ViewerToolMode.Redaction)
            ActiveTool = ViewerToolMode.SelectText;
    }
    [RelayCommand]
    private void ClearTextEdits()
    {
        ActiveTab?.CommitActiveTextEdit();
        ActiveTab?.ClearAllTextEdits();
    }
    [RelayCommand]
    private void AlignTextEdit(string? mode)
    {
        if (ActiveTab is null || string.IsNullOrWhiteSpace(mode)) return;
        ActiveTab.CommitActiveTextEdit();
        ActiveTab.AlignSelectedTextEdit(mode);
    }

    [RelayCommand]
    private async Task ApplyTextEditsAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        tab.CommitActiveFreeTextEdit();
        tab.CommitActiveTextEdit();

        var edits = tab.GetPendingTextEdits();
        if (edits.Count == 0)
        {
            IsEditTextMode = true;
            AppDialog.Info(
                "Chưa có đoạn văn bản gốc nào được chỉnh sửa.\nHãy bấm trực tiếp lên dòng chữ cần sửa trên trang PDF.",
                "Sửa văn bản gốc");
            return;
        }

        var otherAnnots = tab.GetPendingNonRedactionAnnotations();
        int stayPage = tab.CurrentPage;
        string? currentPassword = tab.Password;

        try
        {
            await RunBusyAsync($"Đang lưu {edits.Count} đoạn văn bản đã sửa vào PDF...", () =>
                tab.ApplyInPlaceEditAsync(
                    (src, dst) =>
                    {
                        if (otherAnnots.Count == 0)
                        {
                            _writerEngine.ApplyTextEdits(src, dst, edits, currentPassword);
                            return;
                        }

                        string midTemp = Path.Combine(Path.GetTempPath(), $"pdfstudio_textedit_{Guid.NewGuid():N}.pdf");
                        try
                        {
                            _writerEngine.SaveAnnotations(src, midTemp, otherAnnots, currentPassword);
                            _writerEngine.ApplyTextEdits(midTemp, dst, edits, currentPassword);
                        }
                        finally
                        {
                            if (File.Exists(midTemp))
                                try { File.Delete(midTemp); } catch { }
                        }
                    },
                    pageToFocusAfterReload: stayPage));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể lưu thay đổi văn bản gốc.\nChi tiết: {ex.Message}", "Lỗi sửa văn bản");
        }
    }

    [RelayCommand]
    private async Task ApplyRedactionsAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        tab.CommitActiveFreeTextEdit();

        var areas = tab.GetPendingRedactionAreas();
        if (areas.Count == 0)
        {
            ActiveTool = ViewerToolMode.Redaction;
            AppDialog.Info(
                "Chưa có vùng đánh dấu che phủ nào.\nCông cụ \"Che phủ\" đã được bật — hãy kéo chuột khoanh trực tiếp các vùng cần che rồi nhấn \"Áp dụng che vĩnh viễn\".",
                "Che vĩnh viễn (Redaction)");
            return;
        }

        var pageNumbers = areas.Select(a => a.PageIndex + 1).Distinct().OrderBy(p => p).ToList();
        var dialog = new RedactionDialog(areas.Count, pageNumbers)
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() != true)
            return;

        var options = new RedactionOptions
        {
            Areas = areas,
            FillColorHex = dialog.SelectedFillColorHex,
            RenderDpi = 250
        };

        var nonRedactionAnnots = tab.GetPendingNonRedactionAnnotations();
        bool needSyncOtherAnnots = tab.IsDirty && nonRedactionAnnots.Count > 0;
        string? currentPassword = tab.Password;

        if (dialog.SaveAsCopy)
        {
            var saveDialog = new SaveFileDialog
            {
                Title = "Lưu tệp PDF đã che vĩnh viễn",
                Filter = "PDF Files (*.pdf)|*.pdf",
                FileName = $"{Path.GetFileNameWithoutExtension(tab.FileName)}_da_che.pdf"
            };

            if (saveDialog.ShowDialog() != true) return;

            string sourcePath = tab.FilePath;
            string outputPath = saveDialog.FileName;

            try
            {
                bool completed = await RunBusyAsync($"Đang che vĩnh viễn {areas.Count} vùng trên {pageNumbers.Count} trang...", () =>
                    Task.Run(() =>
                    {
                        if (!needSyncOtherAnnots)
                        {
                            _writerEngine.ApplyRedactions(sourcePath, outputPath, options, currentPassword);
                            return;
                        }

                        string midTemp = Path.Combine(Path.GetTempPath(), $"pdfstudio_redact_{Guid.NewGuid():N}.pdf");
                        try
                        {
                            _writerEngine.SaveAnnotations(sourcePath, midTemp, nonRedactionAnnots, currentPassword);
                            _writerEngine.ApplyRedactions(midTemp, outputPath, options, currentPassword);
                        }
                        finally
                        {
                            if (File.Exists(midTemp))
                                try { File.Delete(midTemp); } catch { }
                        }
                    }));

                if (completed)
                {
                    AppDialog.Success(
                        $"Đã che vĩnh viễn {areas.Count} vùng nhạy cảm và lưu bản sao thành công.",
                        "Che vĩnh viễn");
                    OpenDocumentFromPath(outputPath);
                }
            }
            catch (Exception ex)
            {
                AppDialog.Error($"Không thể che vĩnh viễn tệp PDF.\nChi tiết: {ex.Message}", "Lỗi che vĩnh viễn");
            }
        }
        else
        {
            int stayPage = tab.CurrentPage;
            try
            {
                await RunBusyAsync($"Đang che vĩnh viễn {areas.Count} vùng trên {pageNumbers.Count} trang...", () =>
                    tab.ApplyInPlaceEditAsync(
                        (src, dst) =>
                        {
                            if (!needSyncOtherAnnots)
                            {
                                _writerEngine.ApplyRedactions(src, dst, options, currentPassword);
                                return;
                            }

                            string midTemp = Path.Combine(Path.GetTempPath(), $"pdfstudio_redact_{Guid.NewGuid():N}.pdf");
                            try
                            {
                                _writerEngine.SaveAnnotations(src, midTemp, nonRedactionAnnots, currentPassword);
                                _writerEngine.ApplyRedactions(midTemp, dst, options, currentPassword);
                            }
                            finally
                            {
                                if (File.Exists(midTemp))
                                    try { File.Delete(midTemp); } catch { }
                            }
                        },
                        pageToFocusAfterReload: stayPage));

                AppDialog.Success($"Đã che vĩnh viễn {areas.Count} vùng nhạy cảm trên tệp hiện tại.", "Che vĩnh viễn");
            }
            catch (Exception ex)
            {
                AppDialog.Error($"Không thể che vĩnh viễn tệp PDF.\nChi tiết: {ex.Message}", "Lỗi che vĩnh viễn");
            }
        }
    }
    [RelayCommand]
    private async Task AddWatermarkAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        if (!await EnsureTabSavedIfDirtyAsync(tab, "đóng dấu tài liệu")) return;

        WatermarkOptions? existing = tab.CurrentWatermark;
        var dialog = new WatermarkDialog(tab.TotalPages, tab.CurrentPage, existing)
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() != true)
            return;

        int stayPage = tab.CurrentPage;
        string? currentPassword = tab.Password;

        try
        {
            if (dialog.RemoveRequested)
            {
                await RunBusyAsync("Đang xóa đóng dấu tài liệu...", () =>
                    tab.ApplyInPlaceEditAsync(
                        (src, dst) => _writerEngine.RemoveWatermark(src, dst, currentPassword),
                        pageToFocusAfterReload: stayPage));
                return;
            }

            if (dialog.ResultOptions is null) return;
            var options = dialog.ResultOptions;
            string busyMsg = existing is not null
                ? "Đang cập nhật đóng dấu tài liệu..."
                : "Đang đóng dấu tài liệu PDF...";

            await RunBusyAsync(busyMsg, () =>
                tab.ApplyInPlaceEditAsync(
                    (src, dst) => _writerEngine.AddWatermark(src, dst, options, currentPassword),
                    pageToFocusAfterReload: stayPage));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể xử lý đóng dấu tệp PDF.\nChi tiết: {ex.Message}", "Lỗi đóng dấu");
        }
    }
    [RelayCommand]
    private async Task SignDocumentDigitallyAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        if (!await EnsureTabSavedIfDirtyAsync(tab, "ký số tài liệu")) return;

        var dialog = new DigitalSignatureDialog(_writerEngine, tab.TotalPages, tab.CurrentPage)
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.ResultOptions is null)
            return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp PDF đã ký số",
            Filter = "PDF Files (*.pdf)|*.pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(tab.FileName)}_daky.pdf"
        };

        if (saveDialog.ShowDialog() != true) return;

        var options = dialog.ResultOptions;
        string sourcePath = tab.FilePath;
        string outputPath = saveDialog.FileName;
        string? currentPassword = tab.Password;

        try
        {
            bool completed = await RunBusyAsync("Đang ký số tài liệu PDF (SHA-256)...", () =>
                Task.Run(() => _writerEngine.SignDocument(sourcePath, outputPath, options, currentPassword)));

            if (completed)
            {
                AppDialog.Success(
                    "Đã ký số tài liệu PDF thành công.\nBạn có thể kiểm tra thông tin chữ ký trong Adobe Acrobat hoặc Foxit Reader.",
                    "Ký số PDF");
                OpenDocumentFromPath(outputPath);
            }
        }
        catch (Exception ex)
        {
            AppDialog.Error(
                $"Không thể ký số tệp PDF.\nVui lòng kiểm tra lại mật khẩu chứng thư số (.pfx) hoặc kết nối USB Token.\n\nChi tiết: {ex.Message}",
                "Lỗi ký số");
        }
    }

    private static List<int> ParsePageRanges(string input, int maxPage)
    {
        var result = new List<int>();
        foreach (string rawPart in input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawPart.Contains('-'))
            {
                string[] bounds = rawPart.Split('-', StringSplitOptions.TrimEntries);
                if (bounds.Length == 2
                    && int.TryParse(bounds[0], out int start)
                    && int.TryParse(bounds[1], out int end))
                {
                    int from = Math.Clamp(Math.Min(start, end), 1, maxPage);
                    int to = Math.Clamp(Math.Max(start, end), 1, maxPage);
                    for (int p = from; p <= to; p++) result.Add(p);
                }
            }
            else if (int.TryParse(rawPart, out int single) && single >= 1 && single <= maxPage)
            {
                result.Add(single);
            }
        }
        return result;
    }
    [RelayCommand]
    private void InsertImage()
    {
        if (ActiveTab is null || ActiveTab.Pages.Count == 0) return;

        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh để chèn lên trang PDF",
            Filter = "Tệp ảnh (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            byte[] pngBytes = SignatureService.ProcessImageToPng(
                dialog.FileName,
                removeWhiteBackground: false,
                maxPixelEdge: 1600);

            InsertImageBytesToCurrentPage(pngBytes, defaultWidthPoints: 180);
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể chèn ảnh đã chọn.\nChi tiết: {ex.Message}", "Lỗi chèn ảnh");
        }
    }

    [RelayCommand]
    private void InsertSignature()
    {
        if (ActiveTab is null || ActiveTab.Pages.Count == 0) return;

        var dialog = new SignatureDialog
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.SelectedSignaturePng is not { Length: > 0 } pngBytes)
            return;

        InsertImageBytesToCurrentPage(pngBytes, defaultWidthPoints: 150);
    }

    private void InsertImageBytesToCurrentPage(byte[] pngBytes, double defaultWidthPoints)
    {
        if (ActiveTab is null || ActiveTab.Pages.Count == 0) return;

        var bmp = SignatureService.CreateBitmapFromBytes(pngBytes);
        int pageIndex = Math.Clamp(ActiveTab.CurrentPage - 1, 0, ActiveTab.Pages.Count - 1);
        var page = ActiveTab.Pages[pageIndex];

        double aspect = bmp.PixelHeight > 0 ? (double)bmp.PixelWidth / bmp.PixelHeight : 2.5;
        double w = Math.Min(defaultWidthPoints, page.WidthPoints * 0.6);
        double h = w / aspect;

        if (h > page.HeightPoints * 0.5)
        {
            h = page.HeightPoints * 0.5;
            w = h * aspect;
        }

        double x = Math.Max(12, (page.WidthPoints - w) / 2.0);
        double y = Math.Max(12, (page.HeightPoints - h) / 2.0);

        var model = new PdfAnnotationModel
        {
            PageIndex = pageIndex,
            Type = AnnotationType.Image,
            Bounds = new PdfRect(x, y, w, h),
            ImageBytes = pngBytes
        };

        ActiveTab.AddAnnotation(model);
    }
    [RelayCommand]
    private async Task AddAttachmentAsync()
    {
        if (ActiveTab is null || IsBusy) return;
        var tab = ActiveTab;
        if (!await EnsureTabSavedIfDirtyAsync(tab, "đính kèm tệp")) return;

        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp muốn đính kèm vào PDF",
            Filter = "Tất cả tệp (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true) return;

        string attachPath = dialog.FileName;
        int stayPage = tab.CurrentPage;
        string? currentPassword = tab.Password;

        try
        {
            await RunBusyAsync($"Đang đính kèm \"{Path.GetFileName(attachPath)}\"...", () =>
                tab.ApplyInPlaceEditAsync(
                    (src, dst) => _writerEngine.AddAttachment(src, dst, attachPath, null, currentPassword),
                    pageToFocusAfterReload: stayPage));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể đính kèm tệp.\nChi tiết: {ex.Message}", "Lỗi tệp đính kèm");
        }
    }

    [RelayCommand]
    private async Task OpenAttachmentAsync(PdfAttachmentItem? item)
    {
        if (ActiveTab is null || item is null || IsBusy) return;
        var tab = ActiveTab;

        try
        {
            byte[]? bytes = null;
            bool completed = await RunBusyAsync($"Đang trích xuất \"{item.FileName}\"...", async () =>
            {
                bytes = await tab.ReadAttachmentBytesAsync(item.KeyName);
            });

            if (!completed) return;
            if (bytes is null)
            {
                AppDialog.Warning("Không thể đọc nội dung tệp đính kèm này.", "Tệp đính kèm");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "PdfStudio_Attachments", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);

            string safeName = string.Concat(item.FileName.Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "attachment.bin";
            string tempFile = Path.Combine(tempDir, safeName);

            await File.WriteAllBytesAsync(tempFile, bytes);

            Process.Start(new ProcessStartInfo(tempFile) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể mở tệp \"{item.FileName}\".\nChi tiết: {ex.Message}", "Lỗi mở tệp đính kèm");
        }
    }

    [RelayCommand]
    private async Task SaveAttachmentAsync(PdfAttachmentItem? item)
    {
        if (ActiveTab is null || item is null || IsBusy) return;
        var tab = ActiveTab;

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp đính kèm",
            FileName = item.FileName,
            Filter = "Tất cả tệp (*.*)|*.*"
        };

        if (saveDialog.ShowDialog() != true) return;

        try
        {
            byte[]? bytes = null;
            bool completed = await RunBusyAsync($"Đang trích xuất \"{item.FileName}\"...", async () =>
            {
                bytes = await tab.ReadAttachmentBytesAsync(item.KeyName);
                if (bytes is not null)
                    await File.WriteAllBytesAsync(saveDialog.FileName, bytes);
            });

            if (!completed) return;
            if (bytes is null)
                AppDialog.Warning("Không thể đọc nội dung tệp đính kèm này.", "Tệp đính kèm");
            else
                AppDialog.Success($"Đã lưu tệp \"{item.FileName}\" thành công.", "Lưu tệp đính kèm");
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể lưu tệp đính kèm.\nChi tiết: {ex.Message}", "Lỗi lưu tệp");
        }
    }

    [RelayCommand]
    private async Task RemoveAttachmentAsync(PdfAttachmentItem? item)
    {
        if (ActiveTab is null || item is null || IsBusy) return;
        var tab = ActiveTab;

        if (!AppDialog.Confirm(
            $"Bạn có chắc chắn muốn xóa tệp đính kèm \"{item.FileName}\" khỏi tài liệu PDF này không?",
            "Xóa tệp đính kèm",
            confirmText: "Xóa tệp",
            cancelText: "Hủy"))
            return;

        if (!await EnsureTabSavedIfDirtyAsync(tab, "xóa tệp đính kèm")) return;

        int stayPage = tab.CurrentPage;
        string? currentPassword = tab.Password;

        try
        {
            await RunBusyAsync($"Đang xóa \"{item.FileName}\"...", () =>
                tab.ApplyInPlaceEditAsync(
                    (src, dst) => _writerEngine.RemoveAttachment(src, dst, item.KeyName, currentPassword),
                    pageToFocusAfterReload: stayPage));
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể xóa tệp đính kèm.\nChi tiết: {ex.Message}", "Lỗi xóa tệp đính kèm");
        }
    }
}