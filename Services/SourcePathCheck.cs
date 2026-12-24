using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// A configured source that is missing (for example on a drive that is not mounted) must stop the run.
/// Treating it as empty would record its files as deleted and produce an incomplete snapshot.
/// </summary>
internal static class SourcePathCheck
{
    public static void EnsureAllExist(IEnumerable<string> sourcePaths)
    {
        foreach (var path in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                throw new FileNotFoundException($"Source not found: {fullPath}", fullPath);
            }
        }
    }

    /// <summary>
    /// An unmounted drive can leave its empty mount folder behind. A source folder that had files at the
    /// last backup and has none now is therefore treated as unavailable. A folder emptied on purpose looks
    /// the same, so it also stops the run until it has a file again or is removed from the profile.
    /// </summary>
    public static void EnsureNoneEmptied(
        IEnumerable<string> sourcePaths,
        IReadOnlyDictionary<string, FileMetadata> previousSnapshot,
        IReadOnlyDictionary<string, FileMetadata> currentSnapshot)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var path in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                continue;

            string fullPath = Path.GetFullPath(path);
            string prefix = Path.EndsInDirectorySeparator(fullPath) ? fullPath : fullPath + Path.DirectorySeparatorChar;

            bool HasFiles(IReadOnlyDictionary<string, FileMetadata> snapshot) =>
                snapshot.Keys.Any(file => file.StartsWith(prefix, comparison));

            if (HasFiles(previousSnapshot) && !HasFiles(currentSnapshot))
            {
                throw new IOException(
                    $"Source folder is empty but had files at the last backup: {fullPath}. " +
                    "Check that its drive is mounted. If you emptied it on purpose, remove it from the profile.");
            }
        }
    }
}
