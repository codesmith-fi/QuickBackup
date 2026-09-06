using System;
using System.Collections.Generic;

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

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Name) &&
        !string.IsNullOrWhiteSpace(DestinationPath) &&
        SourcePaths.Count > 0;
}
