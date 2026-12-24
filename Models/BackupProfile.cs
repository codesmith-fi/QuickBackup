using System;
using System.Collections.Generic;
using System.Linq;

namespace QuickBackup.Models;

/// <summary>
/// Stores user backup profile configuration, intervals, source paths, and state snapshot.
/// </summary>
public sealed class BackupProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public int IntervalMinutes { get; set; } = 15;
    public bool IsEnabled { get; set; } = true;
    public List<string> SourcePaths { get; set; } = new();
    public DateTime? LastRunUtc { get; set; }
    public Dictionary<string, FileMetadata> LastSnapshot { get; set; } = new();

    // Run state like the two above: failures since the last successful run
    public int FailureCount { get; set; }
    public DateTime? LastFailureUtc { get; set; }
    public string? FailedSettings { get; set; }
    /// <summary>The destination of the last archive written.</summary>
    public string? BackupDestination { get; set; }

    /// <summary>Changes when the user edits what a backup reads or writes.</summary>
    public string SettingsFingerprint() =>
        string.Join("\n", SourcePaths.Prepend(DestinationPath).Prepend(Name));

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Name) &&
        !string.IsNullOrWhiteSpace(DestinationPath) &&
        SourcePaths.Count > 0;
}
