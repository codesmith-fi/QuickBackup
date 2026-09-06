namespace QuickBackup.Models;

/// <summary>
/// Data model carrying progress percentage, current file name, and cancellation state.
/// </summary>
public sealed class BackupProgressInfo
{
    public double Percentage { get; set; }
    public string CurrentFileName { get; set; } = string.Empty;
    public string CurrentOperation { get; set; } = string.Empty;
    public int ProcessedFiles { get; set; }
    public int TotalFiles { get; set; }
    public long ProcessedBytes { get; set; }
    public long TotalBytes { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsCompleted { get; set; }
    public string? ErrorMessage { get; set; }
}
