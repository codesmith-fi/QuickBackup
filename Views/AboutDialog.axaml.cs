using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace QuickBackup.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();

        OkButton.Click += OnOkClicked;
    }

    private void OnOkClicked(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    public static async Task ShowAsync(Window owner, string appName = "QuickBackup")
    {
        var dialog = new AboutDialog();
        dialog.AppNameTextBlock.Text = appName;
        await dialog.ShowDialog(owner);
    }
}
