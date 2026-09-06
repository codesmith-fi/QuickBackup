using System;
using System.Collections.Generic;

namespace QuickBackup.Models;

/// <summary>
/// Root manifest embedded inside snapshot archives (.manifest.json) mapping internal storage keys to original source roots.
/// </summary>
public sealed class SnapshotManifest
{
    public int Version { get; set; } = 1;
    public string ProfileId { get; set; } = string.Empty;
    public string ProfileName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<SourceRootMapping> Sources { get; set; } = new();
}

/// <summary>
/// Maps an internal archive root key (e.g. "src_0") to its original filesystem source path.
/// </summary>
public sealed class SourceRootMapping
{
    public string Key { get; set; } = string.Empty;
    public string OriginalPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsDirectory { get; set; } = true;
}
