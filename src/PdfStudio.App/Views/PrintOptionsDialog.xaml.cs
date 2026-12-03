using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PdfStudio.App.Services;
using PdfStudio.App.ViewModels;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Views;

public partial class PrintOptionsDialog : Window
{
    private readonly DocumentTabViewModel _tab;
    private List<int> _resolvedPages = [];
    private int _previewCursor;
    private bool _isInitializing = true;

    public PrintJobOptions? ResultOptions { get; private set; }

    public PrintOptionsDialog(DocumentTabViewModel tab)
    {
        InitializeComponent();
        _tab = tab;

        DialogHeaderText.Text = $"In tài liệu — {tab.FileName}";
        CurrentPageRadio.Content = $"Chỉ trang hiện tại (Trang {tab.CurrentPage})";
        CustomRangeTextBox.Text = $"1-{tab.TotalPages}";

        Loaded += (_, _) =>
        {
            LoadPrinters();
            _isInitializing = false;
            RefreshPreviewAndSummary();
        };
    }

    private void LoadPrinters()
    {
        var printers = PdfPrintService.GetInstalledPrinters();
        PrinterComboBox.ItemsSource = printers;

        if (printers.Count > 0)
        {
            PrinterComboBox.SelectedIndex = 0;
            UpdatePrinterStatusUi(printers[0]);
        }
        else
        {
            PrinterStatusText.Text = "Không tìm thấy máy in nào trên hệ thống.";
            PrintButton.IsEnabled = false;
        }
    }

    private void UpdatePrinterStatusUi(PrinterDeviceInfo info)
    {
        PrinterStatusText.Text = info.StatusText;
        UpdateDuplexWarning(info);
    }

    private void UpdateDuplexWarning(PrinterDeviceInfo? info)
    {
        if (DuplexWarningText is null) return;
        var duplex = ParseSelectedEnum(DuplexComboBox, PrintDuplexMode.OneSided);
        bool showWarn = info is not null && !info.SupportsDuplex && duplex != PrintDuplexMode.OneSided;
        DuplexWarningText.Visibility = showWarn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void PrinterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (PrinterComboBox.SelectedItem is PrinterDeviceInfo info)
            UpdatePrinterStatusUi(info);
        RefreshPreviewAndSummary();
    }

    private void CustomRangeTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing)
            CustomRangeRadio.IsChecked = true;
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateDuplexWarning(PrinterComboBox.SelectedItem as PrinterDeviceInfo);
        RefreshPreviewAndSummary();
    }

    private void PrevPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_previewCursor <= 0) return;
        _previewCursor--;
        RenderCurrentPreviewPage();
    }

    private void NextPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_previewCursor + 1 >= _resolvedPages.Count) return;
        _previewCursor++;
        RenderCurrentPreviewPage();
    }

    private PrintJobOptions BuildCurrentOptions()
    {
        int copies = int.TryParse(CopiesTextBox.Text.Trim(), out int c) ? Math.Clamp(c, 1, 999) : 1;
        string printerName = (PrinterComboBox.SelectedItem as PrinterDeviceInfo)?.Name ?? string.Empty;

        PrintRangeMode rangeMode = CurrentPageRadio.IsChecked == true ? PrintRangeMode.CurrentPage
            : CustomRangeRadio.IsChecked == true ? PrintRangeMode.CustomRange
            : PrintRangeMode.All;

        return new PrintJobOptions
        {
            PrinterName = printerName,
            Copies = copies,
            RangeMode = rangeMode,
            CustomRangeText = CustomRangeTextBox.Text.Trim(),
            PageSubset = ParseSelectedEnum(SubsetComboBox, PrintPageSubset.AllPages),
            PaperSize = ParseSelectedEnum(PaperSizeComboBox, PrintPaperSize.A4),
            DuplexMode = ParseSelectedEnum(DuplexComboBox, PrintDuplexMode.OneSided),
            Orientation = ParseSelectedEnum(OrientationComboBox, PrintOrientationMode.Auto),
            ScaleMode = ParseSelectedEnum(ScaleModeComboBox, PrintScaleMode.FitToPage),
            IncludeAnnotationsAndEdits = IncludeAnnotationsCheckBox.IsChecked == true,
            RenderDpi = 240.0
        };
    }

    private void RefreshPreviewAndSummary()
    {
        var options = BuildCurrentOptions();
        _resolvedPages = options.ResolveTargetPageIndices(_tab.TotalPages, _tab.CurrentPage, out string? error);

        if (error is not null || _resolvedPages.Count == 0)
        {
            PreviewPaperBorder.Visibility = Visibility.Collapsed;
            PreviewErrorText.Text = error ?? "Không có trang hợp lệ.";
            PreviewErrorText.Visibility = Visibility.Visible;
            PreviewPageInfoText.Text = "0 / 0";
            PrevPreviewButton.IsEnabled = false;
            NextPreviewButton.IsEnabled = false;
            PrintSummaryText.Text = error ?? "Chưa có trang hợp lệ để in";
            PrintButton.IsEnabled = false;
            return;
        }

        PreviewPaperBorder.Visibility = Visibility.Visible;
        PreviewErrorText.Visibility = Visibility.Collapsed;
        _previewCursor = Math.Clamp(_previewCursor, 0, _resolvedPages.Count - 1);

        int totalSheets = options.DuplexMode == PrintDuplexMode.OneSided
            ? _resolvedPages.Count
            : (_resolvedPages.Count + 1) / 2;

        string duplexLabel = options.DuplexMode == PrintDuplexMode.OneSided ? "1 mặt" : "2 mặt";
        string paperLabel = options.PaperSize == PrintPaperSize.PrinterDefault ? "Mặc định" : options.PaperSize.ToString();

        PrintSummaryText.Text = $"In {_resolvedPages.Count} trang ({totalSheets} tờ × {options.Copies} bản) • {paperLabel} • {duplexLabel}";
        PrintButton.IsEnabled = PrinterComboBox.SelectedItem is PrinterDeviceInfo;

        RenderCurrentPreviewPage(options);
    }

    private void RenderCurrentPreviewPage(PrintJobOptions? options = null)
    {
        if (_resolvedPages.Count == 0) return;

        options ??= BuildCurrentOptions();
        int pdfPageIndex = _resolvedPages[_previewCursor];

        try
        {
            PreviewHost.Content = PdfPrintService.BuildPreviewElement(_tab, pdfPageIndex, options);
        }
        catch
        {
            PreviewHost.Content = null;
        }

        PreviewPageInfoText.Text = $"Trang {pdfPageIndex + 1}  ({_previewCursor + 1}/{_resolvedPages.Count})";
        PrevPreviewButton.IsEnabled = _previewCursor > 0;
        NextPreviewButton.IsEnabled = _previewCursor + 1 < _resolvedPages.Count;
    }

    private static TEnum ParseSelectedEnum<TEnum>(ComboBox combo, TEnum fallback) where TEnum : struct, Enum
    {
        string? tag = (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return Enum.TryParse<TEnum>(tag, out var parsed) ? parsed : fallback;
    }

    private void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(CopiesTextBox.Text.Trim(), out int copies) || copies < 1 || copies > 999)
        {
            AppDialog.Warning("Số bản in phải nằm trong khoảng từ 1 đến 999.", "In tài liệu");
            return;
        }

        var options = BuildCurrentOptions();
        var pages = options.ResolveTargetPageIndices(_tab.TotalPages, _tab.CurrentPage, out string? error);
        if (error is not null || pages.Count == 0)
        {
            AppDialog.Warning(error ?? "Không có trang hợp lệ để in.", "In tài liệu");
            return;
        }

        ResultOptions = options;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}