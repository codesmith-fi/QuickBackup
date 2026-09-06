using System.Threading.Tasks;
using Avalonia.Controls;
using QuickBackup.Services;

namespace QuickBackup.Views;

public partial class OverwritePromptDialog : Window
{
    private OverwriteDecision _decision = OverwriteDecision.Cancel;

    public OverwritePromptDialog()
    {
        InitializeComponent();

        YesButton.Click += (_, _) => CloseWithDecision(OverwriteDecision.Yes);
        YesToAllButton.Click += (_, _) => CloseWithDecision(OverwriteDecision.YesToAll);
        NoButton.Click += (_, _) => CloseWithDecision(OverwriteDecision.No);
        CancelButton.Click += (_, _) => CloseWithDecision(OverwriteDecision.Cancel);
    }

    public OverwritePromptDialog(string filePath) : this()
    {
        FilePathTextBlock.Text = filePath;
        ToolTip.SetTip(FilePathTextBlock, filePath);
    }

    private void CloseWithDecision(OverwriteDecision decision)
    {
        _decision = decision;
        Close(decision);
    }

    public static async Task<OverwriteDecision> ShowAsync(Window owner, string filePath)
    {
        var dialog = new OverwritePromptDialog(filePath);
        await dialog.ShowDialog(owner);
        return dialog._decision;
    }
}
