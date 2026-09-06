using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

public sealed class RestoreService : IRestoreService
{
    public Task<RestoreResult> RestoreSnapshotAsync(
        string zipPath,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        string defaultDir = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(zipPath)) ?? string.Empty,
            Path.GetFileNameWithoutExtension(zipPath) + "_Restored");

        return RestoreSnapshotAsync(zipPath, defaultDir, promptOverwriteCallback, cancellationToken);
    }

    public Task<RestoreResult> RestoreSnapshotAsync(
        string zipPath,
        string targetDirectory,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentNullException.ThrowIfNull(promptOverwriteCallback);

        string targetDir = Path.GetFullPath(targetDirectory);

        return ExecuteRestoreAsync(
            zipPath,
            entry => ResolvePathUnderDirectory(targetDir, entry.FullName),
            promptOverwriteCallback,
            cancellationToken);
    }

    public Task<RestoreResult> RestoreSnapshotAsync(
        string zipPath,
        BackupProfile profile,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(promptOverwriteCallback);

        return ExecuteRestoreAsync(
            zipPath,
            entry => ResolveProfileDestinationPath(profile, entry.FullName, zipPath),
            promptOverwriteCallback,
            cancellationToken);
    }

    private static async Task<RestoreResult> ExecuteRestoreAsync(
        string zipPath,
        Func<ZipArchiveEntry, string> pathResolver,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(zipPath))
        {
            return new RestoreResult
            {
                ErrorMessage = $"Snapshot archive file not found: '{zipPath}'"
            };
        }

        int restoredCount = 0;
        int skippedCount = 0;
        bool overwriteAll = false;

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Skip directory entries
                if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    continue;
                }

                string destPath = pathResolver(entry);
                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                if (File.Exists(destPath))
                {
                    if (!overwriteAll)
                    {
                        var decision = await promptOverwriteCallback(entry.FullName).ConfigureAwait(false);

                        switch (decision)
                        {
                            case OverwriteDecision.Cancel:
                                return new RestoreResult
                                {
                                    RestoredCount = restoredCount,
                                    SkippedCount = skippedCount,
                                    IsCancelled = true
                                };
                            case OverwriteDecision.No:
                                skippedCount++;
                                continue;
                            case OverwriteDecision.YesToAll:
                                overwriteAll = true;
                                break;
                            case OverwriteDecision.Yes:
                                break;
                        }
                    }
                }

                // Atomic write to temporary file then replace target file
                string tempPath = destPath + ".tmp_" + Guid.NewGuid().ToString("N");
                try
                {
                    entry.ExtractToFile(tempPath, overwrite: true);
                    File.Move(tempPath, destPath, overwrite: true);
                    restoredCount++;
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { }
                    }
                }
            }

            return new RestoreResult
            {
                RestoredCount = restoredCount,
                SkippedCount = skippedCount
            };
        }
        catch (OperationCanceledException)
        {
            return new RestoreResult
            {
                RestoredCount = restoredCount,
                SkippedCount = skippedCount,
                IsCancelled = true
            };
        }
        catch (Exception ex)
        {
            return new RestoreResult
            {
                RestoredCount = restoredCount,
                SkippedCount = skippedCount,
                ErrorMessage = ex.Message
            };
        }
    }

    private static string ResolvePathUnderDirectory(string targetDirectory, string entryFullName)
    {
        string normalized = entryFullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(targetDirectory, normalized);
    }

    private static string ResolveProfileDestinationPath(BackupProfile profile, string entryFullName, string zipPath)
    {
        var sources = profile.SourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .ToList();

        if (sources.Count == 0)
        {
            string fallbackDir = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(zipPath)) ?? string.Empty,
                profile.Name + "_Restored");
            return ResolvePathUnderDirectory(fallbackDir, entryFullName);
        }

        if (sources.Count == 1)
        {
            string singleSource = sources[0];
            if (File.Exists(singleSource))
            {
                return singleSource;
            }

            return ResolvePathUnderDirectory(singleSource, entryFullName);
        }

        // Multiple sources: ArchiveEngine prefixes with directory name
        char[] separators = { '/', '\\' };
        string[] parts = entryFullName.Split(separators, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length > 0)
        {
            string firstPart = parts[0];

            foreach (var src in sources)
            {
                string srcName = Path.GetFileName(src);
                if (string.Equals(srcName, firstPart, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(src))
                    {
                        return src;
                    }

                    if (parts.Length > 1)
                    {
                        string remaining = string.Join(Path.DirectorySeparatorChar, parts.Skip(1));
                        return Path.Combine(src, remaining);
                    }

                    return src;
                }
            }
        }

        // Fallback to first source directory
        return ResolvePathUnderDirectory(sources[0], entryFullName);
    }
}
