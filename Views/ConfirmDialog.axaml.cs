using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace QuickBackup.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();

        ConfirmButton.Click += OnConfirmClicked;
        CancelButton.Click += OnCancelClicked;
    }

    private void OnConfirmClicked(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    public static async Task<bool> ShowAsync(
        Window owner,
        string title,
        string message,
        string confirmText = "Yes",
        string cancelText = "No")
    {
        var dialog = new ConfirmDialog
        {
            Title = title
        };

        dialog.TitleTextBlock.Text = title;
        dialog.MessageTextBlock.Text = message;
        dialog.ConfirmButton.Content = confirmText;
        dialog.CancelButton.Content = cancelText;

        return await dialog.ShowDialog<bool>(owner);
    }
}
