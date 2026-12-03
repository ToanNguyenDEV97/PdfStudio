using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfStudio.App.Services;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Views;

public partial class WatermarkDialog : Window
{
    private const double PreviewWidth = 195.0;
    private const double PreviewHeight = 276.0;
    private const double A4WidthPoints = 595.0;

    private readonly int _totalPages;
    private string _selectedColorHex = "#B91C1C";
    private string? _selectedImagePath;
    private byte[]? _processedImagePng;

    public WatermarkOptions? ResultOptions { get; private set; }
    public bool RemoveRequested { get; private set; }

    public WatermarkDialog(int totalPages, int currentPage, WatermarkOptions? existingOptions = null)
    {
        InitializeComponent();
        _totalPages = Math.Max(1, totalPages);
        AllPagesRadio.Content = $"Tất cả ({_totalPages} trang)";
        PageRangeTextBox.Text = $"1-{_totalPages}";
        PageCountHintText.Text = $"Tài liệu hiện có {_totalPages} trang (đang xem trang {currentPage})";

        if (existingOptions is not null)
            ApplyExistingOptions(existingOptions);

        Loaded += (_, _) =>
        {
            SyncModePanels();
            PageRangeTextBox.IsEnabled = CustomPagesRadio.IsChecked == true;
            UpdatePreview();
        };
    }

    private void SyncModePanels()
    {
        bool isText = TextModeRadio.IsChecked == true;
        TextOptionsPanel.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
        ImageOptionsPanel.Visibility = isText ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyExistingOptions(WatermarkOptions existing)
    {
        RemoveWatermarkButton.Visibility = Visibility.Visible;
        ConfirmButton.Content = "Cập nhật đóng dấu";

        if (existing.Type == WatermarkType.Image && existing.ImageBytes is { Length: > 0 })
        {
            ImageModeRadio.IsChecked = true;
            _processedImagePng = existing.ImageBytes;
            PreviewImageControl.Source = SignatureService.CreateBitmapFromBytes(existing.ImageBytes);
            SelectedImageNameText.Text = "Đang dùng ảnh đóng dấu hiện tại (có thể chọn ảnh khác)";
            ImageScaleSlider.Value = Math.Clamp(existing.ImageScalePercent, ImageScaleSlider.Minimum, ImageScaleSlider.Maximum);
        }
        else
        {
            TextModeRadio.IsChecked = true;
            WatermarkTextBox.Text = existing.Text;
            FontSizeSlider.Value = Math.Clamp(existing.FontSize, FontSizeSlider.Minimum, FontSizeSlider.Maximum);

            foreach (ComboBoxItem item in FontComboBox.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Content?.ToString(), existing.FontName, StringComparison.OrdinalIgnoreCase))
                {
                    FontComboBox.SelectedItem = item;
                    break;
                }
            }

            _selectedColorHex = existing.ColorHex;
            foreach (RadioButton rb in ColorSwatchesPanel.Children.OfType<RadioButton>())
            {
                if (string.Equals(rb.Tag?.ToString(), existing.ColorHex, StringComparison.OrdinalIgnoreCase))
                {
                    rb.IsChecked = true;
                    break;
                }
            }
        }

        OpacitySlider.Value = Math.Clamp(Math.Round(existing.Opacity * 100.0), OpacitySlider.Minimum, OpacitySlider.Maximum);
        RotationSlider.Value = Math.Clamp(existing.RotationDegrees, RotationSlider.Minimum, RotationSlider.Maximum);
        BehindContentCheckBox.IsChecked = existing.PlaceBehindContent;

        string posTag = existing.Position.ToString();
        foreach (ComboBoxItem item in PositionComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), posTag, StringComparison.OrdinalIgnoreCase))
            {
                PositionComboBox.SelectedItem = item;
                break;
            }
        }

        if (existing.OneBasedPageNumbers is { Count: > 0 } pages)
        {
            CustomPagesRadio.IsChecked = true;
            PageRangeTextBox.Text = FormatPageRanges(pages);
        }
        else
        {
            AllPagesRadio.IsChecked = true;
        }
    }

    private void RemoveWatermarkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppDialog.Confirm(
            "Bạn có chắc chắn muốn xóa đóng dấu hiện tại khỏi tài liệu này không?",
            "Xóa đóng dấu",
            confirmText: "Xóa đóng dấu",
            cancelText: "Hủy"))
            return;

        RemoveRequested = true;
        DialogResult = true;
        Close();
    }

    private static string FormatPageRanges(IReadOnlyList<int> pages)
    {
        var sorted = pages.Distinct().OrderBy(p => p).ToList();
        if (sorted.Count == 0) return string.Empty;

        var parts = new List<string>();
        int start = sorted[0];
        int prev = sorted[0];

        for (int i = 1; i < sorted.Count; i++)
        {
            if (sorted[i] == prev + 1)
            {
                prev = sorted[i];
            }
            else
            {
                parts.Add(start == prev ? $"{start}" : $"{start}-{prev}");
                start = prev = sorted[i];
            }
        }

        parts.Add(start == prev ? $"{start}" : $"{start}-{prev}");
        return string.Join(", ", parts);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncModePanels();
        UpdatePreview();
    }

    private void PresetText_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string text })
            WatermarkTextBox.Text = text;
    }

    private void PresetAngle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && double.TryParse(raw, out double angle))
            RotationSlider.Value = angle;
    }

    private void ColorSwatch_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string hex })
        {
            _selectedColorHex = hex;
            if (IsLoaded) UpdatePreview();
        }
    }

    private void PageScope_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        PageRangeTextBox.IsEnabled = CustomPagesRadio.IsChecked == true;
    }

    private void PickImageButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh logo đóng dấu",
            Filter = "Tệp ảnh (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
        };

        if (dialog.ShowDialog(this) != true) return;

        _selectedImagePath = dialog.FileName;
        SelectedImageNameText.Text = Path.GetFileName(_selectedImagePath);
        ReloadProcessedImage();
    }

    private void RemoveWhiteBg_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || string.IsNullOrEmpty(_selectedImagePath)) return;
        ReloadProcessedImage();
    }

    private void ReloadProcessedImage()
    {
        if (string.IsNullOrEmpty(_selectedImagePath)) return;

        try
        {
            bool removeBg = RemoveWhiteBgCheckBox.IsChecked == true;
            _processedImagePng = SignatureService.ProcessImageToPng(_selectedImagePath, removeBg, whiteThreshold: 225, maxPixelEdge: 1400);
            PreviewImageControl.Source = SignatureService.CreateBitmapFromBytes(_processedImagePng);
            UpdatePreview();
        }
        catch (Exception ex)
        {
            _processedImagePng = null;
            PreviewImageControl.Source = null;
            AppDialog.Error($"Không thể đọc ảnh đã chọn.\nChi tiết: {ex.Message}", "Lỗi ảnh đóng dấu");
        }
    }

    private void AnyOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        bool isText = TextModeRadio.IsChecked == true;
        double fontSize = Math.Round(FontSizeSlider.Value);
        double imageScale = Math.Round(ImageScaleSlider.Value);
        double opacityPercent = Math.Round(OpacitySlider.Value);
        double rotation = Math.Round(RotationSlider.Value);

        FontSizeLabel.Text = $"{fontSize:0} pt";
        ImageScaleLabel.Text = $"{imageScale:0}%";
        OpacityLabel.Text = $"{opacityPercent:0}%";
        RotationLabel.Text = $"{rotation:0}°";

        PreviewStampHost.Opacity = opacityPercent / 100.0;
        PreviewRotateTransform.Angle = -rotation;

        WatermarkPosition pos = GetSelectedPosition();
        var (nx, ny) = pos switch
        {
            WatermarkPosition.TopLeft => (0.22, 0.86),
            WatermarkPosition.TopRight => (0.78, 0.86),
            WatermarkPosition.BottomLeft => (0.22, 0.14),
            WatermarkPosition.BottomRight => (0.78, 0.14),
            _ => (0.50, 0.50)
        };

        PreviewTranslateTransform.X = (nx - 0.5) * PreviewWidth;
        PreviewTranslateTransform.Y = (0.5 - ny) * PreviewHeight;

        PreviewTextBlock.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
        PreviewImageControl.Visibility = isText ? Visibility.Collapsed : Visibility.Visible;

        if (isText)
        {
            string fontName = (FontComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Arial";
            PreviewTextBlock.Text = string.IsNullOrWhiteSpace(WatermarkTextBox.Text) ? " " : WatermarkTextBox.Text;
            PreviewTextBlock.FontFamily = new FontFamily(fontName);
            PreviewTextBlock.FontSize = Math.Max(6, fontSize * (PreviewWidth / A4WidthPoints));
            PreviewTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_selectedColorHex));
        }
        else
        {
            PreviewImageControl.Width = PreviewWidth * (imageScale / 100.0);
        }
    }

    private WatermarkPosition GetSelectedPosition()
    {
        string? tag = (PositionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return Enum.TryParse<WatermarkPosition>(tag, out var pos) ? pos : WatermarkPosition.Center;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        bool isText = TextModeRadio.IsChecked == true;
        if (isText && string.IsNullOrWhiteSpace(WatermarkTextBox.Text))
        {
            AppDialog.Warning("Vui lòng nhập nội dung chữ cần đóng dấu.", "Đóng dấu tài liệu");
            return;
        }

        if (!isText && _processedImagePng is not { Length: > 0 })
        {
            AppDialog.Warning("Vui lòng chọn một tệp ảnh logo trước khi áp dụng.", "Đóng dấu tài liệu");
            return;
        }

        List<int>? targetPages = null;
        if (CustomPagesRadio.IsChecked == true)
        {
            targetPages = ParsePageRanges(PageRangeTextBox.Text, _totalPages);
            if (targetPages.Count == 0)
            {
                AppDialog.Warning($"Dải trang không hợp lệ. Vui lòng nhập số từ 1 đến {_totalPages} (ví dụ: 1-3, 5).", "Phạm vi trang");
                return;
            }
        }

        string fontName = (FontComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Arial";

        ResultOptions = new WatermarkOptions
        {
            Type = isText ? WatermarkType.Text : WatermarkType.Image,
            Text = WatermarkTextBox.Text.Trim(),
            FontName = fontName,
            FontSize = Math.Round(FontSizeSlider.Value),
            ColorHex = _selectedColorHex,
            ImageBytes = isText ? null : _processedImagePng,
            ImageScalePercent = Math.Round(ImageScaleSlider.Value),
            Opacity = Math.Round(OpacitySlider.Value) / 100.0,
            RotationDegrees = Math.Round(RotationSlider.Value),
            Position = GetSelectedPosition(),
            PlaceBehindContent = BehindContentCheckBox.IsChecked == true,
            OneBasedPageNumbers = targetPages
        };

        DialogResult = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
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
}