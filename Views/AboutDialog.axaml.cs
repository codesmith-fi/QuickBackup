using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using QuickBackup.Models;

namespace QuickBackup.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        AppNameTextBlock.Text = $"QuickBackup {AppInfo.Version}";

        OkButton.Click += OnOkClicked;
    }

    private void OnOkClicked(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    public static async Task ShowAsync(Window owner, string? appName = null)
    {
        var dialog = new AboutDialog();
        if (appName != null)
        {
            dialog.AppNameTextBlock.Text = appName;
        }
        await dialog.ShowDialog(owner);
    }
}
