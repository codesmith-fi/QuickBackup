using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace QuickBackup.Views;

public partial class BackupNameDialog : Window
{
    public BackupNameDialog()
    {
        InitializeComponent();

        StartBackupButton.Click += OnStartBackupClicked;
        CancelButton.Click += OnCancelClicked;

        Opened += (s, e) =>
        {
            LabelTextBox.Focus();
        };
    }

    private void OnStartBackupClicked(object? sender, RoutedEventArgs e)
    {
        string text = LabelTextBox.Text?.Trim() ?? string.Empty;
        Close(text);
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }

    public static async Task<string?> ShowAsync(Window owner)
    {
        var dialog = new BackupNameDialog();
        return await dialog.ShowDialog<string?>(owner);
    }
}
