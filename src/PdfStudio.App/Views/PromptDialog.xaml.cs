using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PdfStudio.App.Views;

public partial class PromptDialog : Window
{
    private readonly bool _isPassword;
    private readonly bool _isMultiline;

    public string InputValue { get; private set; } = string.Empty;

    public PromptDialog(
        string title,
        string message,
        string defaultValue = "",
        bool isPassword = false,
        bool isMultiline = false)
    {
        InitializeComponent();

        _isPassword = isPassword;
        _isMultiline = isMultiline && !isPassword;

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;

        if (_isPassword)
        {
            InputTextBox.Visibility = Visibility.Collapsed;
            InputPasswordBox.Visibility = Visibility.Visible;
            InputPasswordBox.Password = defaultValue ?? string.Empty;
            OkButton.IsDefault = true;
        }
        else
        {
            InputTextBox.Visibility = Visibility.Visible;
            InputPasswordBox.Visibility = Visibility.Collapsed;
            InputTextBox.Text = defaultValue ?? string.Empty;

            if (_isMultiline)
            {
                Width = 500;
                SizeToContent = SizeToContent.Height;

                InputTextBox.AcceptsReturn = true;
                InputTextBox.TextWrapping = TextWrapping.Wrap;
                InputTextBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                InputTextBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                InputTextBox.VerticalContentAlignment = VerticalAlignment.Top;
                InputTextBox.Height = 140;
                InputTextBox.Padding = new Thickness(10, 8, 10, 8);

                // Tắt IsDefault để phím Enter tạo dòng mới thay vì đóng hộp thoại
                OkButton.IsDefault = false;
                MultilineHintText.Visibility = Visibility.Visible;
            }
            else
            {
                OkButton.IsDefault = true;
            }
        }

        Loaded += PromptDialog_Loaded;
    }

    private void PromptDialog_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isPassword)
        {
            InputPasswordBox.Focus();
            InputPasswordBox.SelectAll();
            return;
        }

        InputTextBox.Focus();
        if (_isMultiline)
            InputTextBox.CaretIndex = InputTextBox.Text.Length;
        else
            InputTextBox.SelectAll();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isMultiline
            && e.Key == Key.Enter
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            ConfirmAndClose();
            e.Handled = true;
        }
    }

    private void InputPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ConfirmAndClose();
            e.Handled = true;
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e) => ConfirmAndClose();

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ConfirmAndClose()
    {
        InputValue = _isPassword ? InputPasswordBox.Password : InputTextBox.Text;
        DialogResult = true;
        Close();
    }
}