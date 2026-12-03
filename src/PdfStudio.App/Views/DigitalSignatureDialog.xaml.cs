using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PdfStudio.App.Services;
using PdfStudio.Core.Interfaces;
using PdfStudio.Core.Models;

namespace PdfStudio.App.Views;

public partial class DigitalSignatureDialog : Window
{
    private readonly IPdfWriterEngine _writerEngine;
    private readonly int _totalPages;
    private byte[]? _signatureImagePng;

    public DigitalSignatureOptions? ResultOptions { get; private set; }

    public DigitalSignatureDialog(IPdfWriterEngine writerEngine, int totalPages, int currentPage)
    {
        InitializeComponent();
        _writerEngine = writerEngine;
        _totalPages = Math.Max(1, totalPages);

        PageInputLabel.Text = $"Trang ký (1–{_totalPages})";
        PageNumberTextBox.Text = Math.Clamp(currentPage, 1, _totalPages).ToString();

        Loaded += (_, _) => LoadWindowsStoreCertificates();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void SourceMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        bool isPfx = PfxModeRadio.IsChecked == true;
        PfxSourcePanel.Visibility = isPfx ? Visibility.Visible : Visibility.Collapsed;
        StoreSourcePanel.Visibility = isPfx ? Visibility.Collapsed : Visibility.Visible;
    }

    private void VisibleSig_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        AppearanceOptionsPanel.IsEnabled = VisibleSigCheckBox.IsChecked == true;
        AppearanceOptionsPanel.Opacity = VisibleSigCheckBox.IsChecked == true ? 1.0 : 0.45;
    }

    private void BrowsePfxButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp chứng thư số",
            Filter = "Chứng thư số (*.pfx;*.p12)|*.pfx;*.p12|Tất cả tệp (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            PfxPathTextBox.Text = dialog.FileName;
    }

    private void CreateTestPfxButton_Click(object sender, RoutedEventArgs e)
    {
        string? signerName = AppDialog.Prompt(
            "Tạo chứng thư thử nghiệm (.pfx)",
            "Nhập họ tên hoặc tên đơn vị hiển thị trên chữ ký số:",
            Environment.UserName);

        if (string.IsNullOrWhiteSpace(signerName)) return;

        string? pin = AppDialog.Prompt(
            "Đặt mật khẩu bảo vệ tệp .pfx",
            "Nhập mật khẩu cho tệp chứng thư thử nghiệm:",
            isPassword: true);

        if (string.IsNullOrEmpty(pin)) return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp chứng thư thử nghiệm (.pfx)",
            Filter = "Tệp chứng thư số (*.pfx)|*.pfx",
            FileName = "ChungThu_ThuNghiem.pfx"
        };

        if (saveDialog.ShowDialog(this) != true) return;

        try
        {
            _writerEngine.CreateTestPfxCertificate(saveDialog.FileName, signerName.Trim(), pin);
            PfxPathTextBox.Text = saveDialog.FileName;
            PfxPasswordBox.Password = pin;
            AppDialog.Success(
                "Đã tạo xong tệp chứng thư thử nghiệm (.pfx) và điền sẵn vào khung ký số.",
                "Tạo chứng thư thành công");
        }
        catch (Exception ex)
        {
            AppDialog.Error($"Không thể tạo tệp chứng thư thử nghiệm.\nChi tiết: {ex.Message}", "Lỗi tạo chứng thư");
        }
    }

    private void RefreshStoreButton_Click(object sender, RoutedEventArgs e) => LoadWindowsStoreCertificates();

    private void LoadWindowsStoreCertificates()
    {
        var certs = _writerEngine.GetInstalledCertificates();
        StoreCertComboBox.ItemsSource = certs;

        if (certs.Count > 0)
        {
            StoreCertComboBox.SelectedIndex = 0;
            StoreCertDetailText.Text = certs[0].DetailText;
        }
        else
        {
            StoreCertDetailText.Text = "Không tìm thấy chứng thư số còn hạn có khóa riêng trong Windows Store (CurrentUser\\My).";
        }
    }

    private void StoreCertComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StoreCertComboBox.SelectedItem is InstalledCertificateInfo info)
            StoreCertDetailText.Text = info.DetailText;
    }

    private void PickSignatureImageButton_Click(object sender, RoutedEventArgs e)
    {
        var sigDialog = new SignatureDialog { Owner = this };
        if (sigDialog.ShowDialog() != true || sigDialog.SelectedSignaturePng is not { Length: > 0 } pngBytes)
            return;

        _signatureImagePng = pngBytes;
        SigImageStatusText.Text = "Đã đính kèm ảnh chữ ký tay vào khung ký số";
        ClearSigImageButton.Visibility = Visibility.Visible;
    }

    private void ClearSigImageButton_Click(object sender, RoutedEventArgs e)
    {
        _signatureImagePng = null;
        SigImageStatusText.Text = "Không kèm ảnh (chỉ hiện khung thông tin ký số)";
        ClearSigImageButton.Visibility = Visibility.Collapsed;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        bool isPfx = PfxModeRadio.IsChecked == true;
        string? thumbprint = null;

        if (isPfx)
        {
            if (string.IsNullOrWhiteSpace(PfxPathTextBox.Text) || !File.Exists(PfxPathTextBox.Text))
            {
                AppDialog.Warning("Vui lòng chọn tệp chứng thư số (.pfx / .p12) hoặc tạo chứng thư thử nghiệm.", "Ký số PDF");
                return;
            }
        }
        else
        {
            if (StoreCertComboBox.SelectedItem is not InstalledCertificateInfo selectedCert)
            {
                AppDialog.Warning("Không có chứng thư số hợp lệ nào được chọn trong Windows Certificate Store.", "Ký số PDF");
                return;
            }
            thumbprint = selectedCert.Thumbprint;
        }

        int pageNum = 1;
        if (VisibleSigCheckBox.IsChecked == true)
        {
            if (!int.TryParse(PageNumberTextBox.Text.Trim(), out pageNum) || pageNum < 1 || pageNum > _totalPages)
            {
                AppDialog.Warning($"Số trang phải nằm trong khoảng từ 1 đến {_totalPages}.", "Ký số PDF");
                return;
            }
        }

        string? posTag = (PositionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        SignaturePosition position = Enum.TryParse<SignaturePosition>(posTag, out var parsed)
            ? parsed
            : SignaturePosition.BottomRight;

        ResultOptions = new DigitalSignatureOptions
        {
            SourceType = isPfx ? CertificateSourceType.PfxFile : CertificateSourceType.WindowsStore,
            PfxFilePath = isPfx ? PfxPathTextBox.Text.Trim() : null,
            PfxPassword = isPfx ? PfxPasswordBox.Password : null,
            StoreThumbprint = thumbprint,
            Reason = ReasonTextBox.Text.Trim(),
            Location = LocationTextBox.Text.Trim(),
            VisibleSignature = VisibleSigCheckBox.IsChecked == true,
            OneBasedPageNumber = pageNum,
            Position = position,
            SignatureImageBytes = _signatureImagePng
        };

        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}