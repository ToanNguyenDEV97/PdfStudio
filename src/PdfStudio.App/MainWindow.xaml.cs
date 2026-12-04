using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using PdfStudio.App.Services;
using PdfStudio.App.ViewModels;

namespace PdfStudio.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _isForceClosing;

    // Lưu trạng thái cửa sổ trước khi vào chế độ Trình chiếu (F11)
    private WindowState _savedWindowState = WindowState.Normal;
    private WindowStyle _savedWindowStyle = WindowStyle.SingleBorderWindow;
    private ResizeMode _savedResizeMode = ResizeMode.CanResize;
    private WindowChrome? _savedWindowChrome;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        SourceInitialized += (_, _) => ThemeService.ApplyWindowDarkChrome(this, _viewModel.IsDarkMode);
        PreviewKeyDown += MainWindow_PreviewKeyDown;

        _viewModel.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsSearchBarVisible) && _viewModel.IsSearchBarVisible)
            {
                ViewportControl.FocusSearchInput();
            }
            else if (e.PropertyName == nameof(MainViewModel.PageLayoutMode))
            {
                ViewportControl.RefreshAfterLayoutChange();
            }
            else if (e.PropertyName == nameof(MainViewModel.IsPresentationMode))
            {
                ApplyPresentationWindowState(_viewModel.IsPresentationMode);
            }
            else if (e.PropertyName == nameof(MainViewModel.ActiveTab)
                || (e.PropertyName == nameof(MainViewModel.IsThumbnailsTabActive) && _viewModel.IsThumbnailsTabActive)
                || (e.PropertyName == nameof(MainViewModel.IsLeftPaneVisible) && _viewModel.IsLeftPaneVisible && _viewModel.IsThumbnailsTabActive))
            {
                await Dispatcher.InvokeAsync(ThumbnailSidebar.RequestVisibleThumbnails, DispatcherPriority.Loaded);
            }
        };
    }

    private void ApplyPresentationWindowState(bool enter)
    {
        if (enter)
        {
            _savedWindowState = WindowState;
            _savedWindowStyle = WindowStyle;
            _savedResizeMode = ResizeMode;
            _savedWindowChrome = WindowChrome.GetWindowChrome(this);

            WindowChrome.SetWindowChrome(this, null);
            RootBorder.BorderThickness = new Thickness(0);
            RootBorder.Padding = new Thickness(0);

            // Chuyển qua Normal trước khi Maximize với WindowStyle.None để phủ kín cả thanh Taskbar
            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;

            if (_viewModel.HasActiveTab)
            {
                Dispatcher.BeginInvoke(
                    () => _viewModel.FitPageCommand.Execute(null),
                    DispatcherPriority.Loaded);
            }
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = _savedWindowStyle;
            ResizeMode = _savedResizeMode;
            WindowChrome.SetWindowChrome(this, _savedWindowChrome);
            RootBorder.BorderThickness = new Thickness(1);
            WindowState = _savedWindowState;
            UpdateWindowChromeVisuals();
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.IsPresentationMode)
            return;

        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsSearchBarVisible)
                _viewModel.CloseSearchBarCommand.Execute(null);
            else
                _viewModel.ExitPresentationModeCommand.Execute(null);

            e.Handled = true;
            return;
        }

        // Bỏ qua phím lật trang nếu đang gõ trong ô tìm kiếm hoặc hộp thoại nhập chữ
        if (Keyboard.FocusedElement is TextBoxBase)
            return;

        if (e.Key is Key.Right or Key.PageDown or Key.Space)
        {
            _viewModel.NextPageCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.PageUp)
        {
            _viewModel.PreviousPageCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        foreach (var file in files)
        {
            if (string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase))
                _viewModel.OpenDocumentFromPath(file);
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (_viewModel.IsPresentationMode)
            return;

        UpdateWindowChromeVisuals();
    }

    private void UpdateWindowChromeVisuals()
    {
        bool isMax = WindowState == WindowState.Maximized;
        RootBorder.Padding = isMax ? new Thickness(7) : new Thickness(0);
        MaximizeIcon.Data = Geometry.Parse(isMax
            ? "M 0 2 L 8 2 L 8 10 L 0 10 Z M 2 2 L 2 0 L 10 0 L 10 8 L 8 8"
            : "M 0 0 L 10 0 L 10 10 L 0 10 Z");
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isForceClosing && _viewModel.HasAnyDirtyTab())
        {
            e.Cancel = true;
            _ = HandleClosingWithDirtyTabsAsync();
            return;
        }

        base.OnClosing(e);
    }

    private async Task HandleClosingWithDirtyTabsAsync()
    {
        if (await _viewModel.ConfirmSaveAllDirtyTabsAsync())
        {
            _isForceClosing = true;
            await Dispatcher.InvokeAsync(Close, DispatcherPriority.Normal);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.DisposeAllTabs();
        base.OnClosed(e);
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e) => Close();

    private void PageJumpTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb)
            tb.SelectAll();
    }

    private void PageJumpTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb) return;

        if (e.Key == Key.Enter)
        {
            if (_viewModel.ActiveTab is not null && int.TryParse(tb.Text.Trim(), out int targetPage))
            {
                int clamped = Math.Clamp(targetPage, 1, Math.Max(1, _viewModel.ActiveTab.TotalPages));
                _viewModel.ActiveTab.NavigateToPage(clamped - 1);
            }

            BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void PageJumpTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb)
            BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
    }
}