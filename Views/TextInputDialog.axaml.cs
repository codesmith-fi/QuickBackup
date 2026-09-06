using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace QuickBackup.Views;

public partial class TextInputDialog : Window
{
    public TextInputDialog()
    {
        InitializeComponent();

        ConfirmButton.Click += OnConfirmClicked;
        CancelButton.Click += OnCancelClicked;

        Opened += (s, e) =>
        {
            InputTextBox.Focus();
            InputTextBox.SelectAll();
        };
    }

    private void OnConfirmClicked(object? sender, RoutedEventArgs e)
    {
        string text = InputTextBox.Text?.Trim() ?? string.Empty;
        Close(text);
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }

    public static async Task<string?> ShowAsync(
        Window owner,
        string title,
        string subtitle,
        string? initialText = null,
        string confirmText = "Save",
        string cancelText = "Cancel")
    {
        var dialog = new TextInputDialog
        {
            Title = title
        };

        dialog.TitleTextBlock.Text = title;
        dialog.SubtitleTextBlock.Text = subtitle;
        dialog.InputTextBox.Text = initialText ?? string.Empty;
        dialog.ConfirmButton.Content = confirmText;
        dialog.CancelButton.Content = cancelText;

        return await dialog.ShowDialog<string?>(owner);
    }
}
