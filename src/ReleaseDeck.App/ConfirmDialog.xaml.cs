using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ReleaseDeck.App;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public static bool Show(
        Window owner,
        string title,
        string message,
        string confirmText,
        IReadOnlyList<string>? lines = null,
        bool danger = false,
        string? cancelText = "取消",
        double width = 640)
    {
        if (UiAutomation.Enabled)
            return true;
        var dialog = new ConfirmDialog
        {
            Owner = owner,
            Title = title,
            Width = width,
        };
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = confirmText;
        if (danger)
        {
            dialog.ConfirmButton.Style = (Style)dialog.FindResource("BtnDanger");
        }
        if (cancelText is null)
        {
            dialog.CancelButton.Visibility = Visibility.Collapsed;
            dialog.ConfirmButton.IsDefault = true;
        }
        else
        {
            dialog.CancelButton.Content = cancelText;
        }
        if (lines is { Count: > 0 })
        {
            dialog.DetailsScroller.Visibility = Visibility.Visible;
            foreach (var line in lines)
                dialog.DetailsPanel.Children.Add(new TextBlock
                {
                    Text = line,
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCD, 0xD9)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6),
                    LineHeight = 19,
                });
        }
        return dialog.ShowDialog() == true;
    }

    public static void Alert(Window owner, string title, string message, IReadOnlyList<string>? lines = null)
    {
        Show(owner, title, message, "知道了", lines, danger: false, cancelText: null);
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void HeaderDrag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
