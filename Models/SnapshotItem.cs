using System;

namespace QuickBackup.Models;

/// <summary>
/// Represents an existing timestamped backup archive file stored on disk.
/// </summary>
public sealed class SnapshotItem
{
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public DateTime TimestampUtc { get; init; }
    public long FileSizeBytes { get; init; }
    public string? Label { get; init; }

    public bool HasLabel => !string.IsNullOrWhiteSpace(Label);
    public string FormattedSize => FormatSize(FileSizeBytes);
    public string FormattedTimestamp => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";

        string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
        int counter = 0;
        decimal number = bytes;

        while (Math.Round(number / 1024m) >= 1 && counter < suffixes.Length - 1)
        {
            number /= 1024m;
            counter++;
        }

        return counter == 0
            ? $"{bytes} B"
            : $"{number:0.#} {suffixes[counter]}";
    }
}
