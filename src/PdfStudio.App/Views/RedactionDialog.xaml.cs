using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PdfStudio.App.Views;

public partial class RedactionDialog : Window
{
    public string SelectedFillColorHex { get; private set; } = "#000000";
    public bool SaveAsCopy => SaveCopyRadio.IsChecked == true;

    public RedactionDialog(int areaCount, IReadOnlyList<int> oneBasedPageNumbers)
    {
        InitializeComponent();

        string pageList = oneBasedPageNumbers.Count <= 6
            ? string.Join(", ", oneBasedPageNumbers)
            : $"{string.Join(", ", oneBasedPageNumbers.Take(5))}... ({oneBasedPageNumbers.Count} trang)";

        SummaryText.Text = $"Sẵn sàng che vĩnh viễn {areaCount} vùng trên trang: {pageList}.";
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void ColorOption_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string hex })
            SelectedFillColorHex = hex;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}