using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfStudio.App.Services;

namespace PdfStudio.App.Views;

public partial class SignatureDialog : Window
{
    private readonly ObservableCollection<SavedSignatureItem> _savedItems = [];
    private string? _uploadedImagePath;
    private byte[]? _processedUploadPng;

    public byte[]? SelectedSignaturePng { get; private set; }

    public SignatureDialog()
    {
        InitializeComponent();
        SavedListBox.ItemsSource = _savedItems;
        Loaded += (_, _) => ReloadSavedSignatures();
    }

    private void ReloadSavedSignatures()
    {
        _savedItems.Clear();
        foreach (var item in SignatureService.LoadSavedSignatures())
            _savedItems.Add(item);

        SavedTabLabel.Text = $"Đã lưu ({_savedItems.Count})";
        SavedEmptyText.Visibility = _savedItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_savedItems.Count > 0 && SavedListBox.SelectedItem is null)
            SavedListBox.SelectedIndex = 0;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void ModeTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        DrawPanel.Visibility = DrawTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UploadPanel.Visibility = UploadTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SavedPanel.Visibility = SavedTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InkColor_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton { Tag: string hex })
        {
            InkPad.DefaultDrawingAttributes.Color = (Color)ColorConverter.ConvertFromString(hex);
        }
    }

    private void ThicknessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        InkPad.DefaultDrawingAttributes.Width = e.NewValue;
        InkPad.DefaultDrawingAttributes.Height = e.NewValue;
    }

    private void ClearInkButton_Click(object sender, RoutedEventArgs e)
    {
        InkPad.Strokes.Clear();
    }

    private void PickImageButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh chữ ký",
            Filter = "Tệp ảnh (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
        };

        if (dialog.ShowDialog(this) != true) return;

        _uploadedImagePath = dialog.FileName;
        RefreshUploadPreview();
    }

    private void UploadOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || string.IsNullOrEmpty(_uploadedImagePath)) return;
        RefreshUploadPreview();
    }

    private void ThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || string.IsNullOrEmpty(_uploadedImagePath)) return;
        RefreshUploadPreview();
    }

    private void RefreshUploadPreview()
    {
        if (string.IsNullOrEmpty(_uploadedImagePath)) return;

        try
        {
            bool removeBg = RemoveWhiteBgCheckBox.IsChecked == true;
            int threshold = (int)Math.Round(ThresholdSlider.Value);
            _processedUploadPng = SignatureService.ProcessImageToPng(_uploadedImagePath, removeBg, threshold);

            UploadPreviewImage.Source = SignatureService.CreateBitmapFromBytes(_processedUploadPng);
            UploadPlaceholderText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            _processedUploadPng = null;
            UploadPreviewImage.Source = null;
            UploadPlaceholderText.Visibility = Visibility.Visible;
            AppDialog.Error($"Không thể xử lý ảnh đã chọn.\nChi tiết: {ex.Message}", "Lỗi ảnh chữ ký");
        }
    }

    private void DeleteSavedSignature_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: SavedSignatureItem item })
        {
            SignatureService.DeleteSignature(item.FilePath);
            ReloadSavedSignatures();
        }
    }

    private void SavedListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SavedListBox.SelectedItem is SavedSignatureItem item)
        {
            SelectedSignaturePng = item.PngBytes;
            DialogResult = true;
            Close();
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (DrawTabRadio.IsChecked == true)
        {
            byte[]? png = SignatureService.RenderInkToPng(InkPad.Strokes);
            if (png is null)
            {
                AppDialog.Warning("Vui lòng ký tên vào khung trước khi tiếp tục.", "Chưa có chữ ký");
                return;
            }

            if (SaveDrawCheckBox.IsChecked == true)
                SignatureService.SaveSignature(png);

            SelectedSignaturePng = png;
        }
        else if (UploadTabRadio.IsChecked == true)
        {
            if (_processedUploadPng is null)
            {
                AppDialog.Warning("Vui lòng chọn một tệp ảnh chữ ký trước.", "Chưa chọn ảnh");
                return;
            }

            if (SaveUploadCheckBox.IsChecked == true)
                SignatureService.SaveSignature(_processedUploadPng);

            SelectedSignaturePng = _processedUploadPng;
        }
        else
        {
            if (SavedListBox.SelectedItem is not SavedSignatureItem selected)
            {
                AppDialog.Warning("Vui lòng chọn một chữ ký trong danh sách đã lưu.", "Chưa chọn chữ ký");
                return;
            }

            SelectedSignaturePng = selected.PngBytes;
        }

        DialogResult = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}