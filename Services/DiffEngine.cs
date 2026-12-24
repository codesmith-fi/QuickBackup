using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Recursively scans source directories and individual files, computing snapshots and diffs.
/// </summary>
public sealed class DiffEngine : IDiffEngine
{
    private static readonly EnumerationOptions SafeRecurseOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public Dictionary<string, FileMetadata> ScanSources(IEnumerable<string> sourcePaths)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        var sources = new List<string>(sourcePaths);
        SourcePathCheck.EnsureAllExist(sources);
        var snapshot = new Dictionary<string, FileMetadata>(PathComparer);

        foreach (var rawPath in sources)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            string fullPath = Path.GetFullPath(rawPath);

            if (File.Exists(fullPath))
            {
                try
                {
                    var fi = new FileInfo(fullPath);
                    snapshot[fi.FullName] = FileMetadata.FromFileInfo(fi);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable files
                }
            }
            else if (Directory.Exists(fullPath))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(fullPath, "*", SafeRecurseOptions))
                    {
                        try
                        {
                            var fi = new FileInfo(file);
                            snapshot[fi.FullName] = FileMetadata.FromFileInfo(fi);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // Skip unreadable files
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable directory
                }
            }
        }

        return snapshot;
    }

    public Task<Dictionary<string, FileMetadata>> ScanSourcesAsync(
        IEnumerable<string> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ScanSources(sourcePaths);
        }, cancellationToken);
    }

    public DiffResult ComputeDiff(
        IReadOnlyDictionary<string, FileMetadata>? previousSnapshot,
        IReadOnlyDictionary<string, FileMetadata> currentSnapshot)
    {
        ArgumentNullException.ThrowIfNull(currentSnapshot);

        var added = new List<string>();
        var modified = new List<string>();
        var removed = new List<string>();
        var unchanged = new List<string>();

        if (previousSnapshot == null || previousSnapshot.Count == 0)
        {
            added.AddRange(currentSnapshot.Keys);
            return new DiffResult
            {
                AddedFiles = added,
                ModifiedFiles = modified,
                RemovedFiles = removed,
                UnchangedFiles = unchanged
            };
        }

        // Check for added, modified, unchanged in current
        foreach (var (currentPath, currentMeta) in currentSnapshot)
        {
            if (!previousSnapshot.TryGetValue(currentPath, out var previousMeta))
            {
                added.Add(currentPath);
            }
            else if (IsModified(previousMeta, currentMeta))
            {
                modified.Add(currentPath);
            }
            else
            {
                unchanged.Add(currentPath);
            }
        }

        // Check for removed from previous
        foreach (var previousPath in previousSnapshot.Keys)
        {
            if (!currentSnapshot.ContainsKey(previousPath))
            {
                removed.Add(previousPath);
            }
        }

        return new DiffResult
        {
            AddedFiles = added,
            ModifiedFiles = modified,
            RemovedFiles = removed,
            UnchangedFiles = unchanged
        };
    }

    public bool HasChanges(
        IReadOnlyDictionary<string, FileMetadata>? previousSnapshot,
        IReadOnlyDictionary<string, FileMetadata> currentSnapshot)
    {
        ArgumentNullException.ThrowIfNull(currentSnapshot);

        if (previousSnapshot == null || previousSnapshot.Count == 0)
        {
            return currentSnapshot.Count > 0;
        }

        if (previousSnapshot.Count != currentSnapshot.Count)
        {
            return true;
        }

        foreach (var (currentPath, currentMeta) in currentSnapshot)
        {
            if (!previousSnapshot.TryGetValue(currentPath, out var previousMeta) ||
                IsModified(previousMeta, currentMeta))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsModified(FileMetadata previous, FileMetadata current)
    {
        if (previous.FileSize != current.FileSize)
            return true;

        // Compare last write times with a 10-millisecond threshold to ignore filesystem rounding differences
        return Math.Abs((current.LastWriteTimeUtc - previous.LastWriteTimeUtc).TotalMilliseconds) >= 10.0;
    }
}
