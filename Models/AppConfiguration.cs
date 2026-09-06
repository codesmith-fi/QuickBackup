using System.Collections.Generic;

namespace QuickBackup.Models;

/// <summary>
/// Root configuration container serializable to/from profiles.json.
/// </summary>
public sealed class AppConfiguration
{
    public int Version { get; set; } = 1;
    public List<BackupProfile> Profiles { get; set; } = new();
}
