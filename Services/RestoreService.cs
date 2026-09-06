using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

public sealed class RestoreService : IRestoreService
{
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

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
            profile: null,
            targetDirectory: targetDir,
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
            profile: profile,
            targetDirectory: null,
            promptOverwriteCallback,
            cancellationToken);
    }

    private static async Task<RestoreResult> ExecuteRestoreAsync(
        string zipPath,
        BackupProfile? profile,
        string? targetDirectory,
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

            // Check for manifest (.manifest.json)
            SnapshotManifest? manifest = null;
            var manifestEntry = archive.GetEntry(".manifest.json");
            if (manifestEntry != null)
            {
                try
                {
                    await using var manifestStream = manifestEntry.Open();
                    manifest = await JsonSerializer.DeserializeAsync<SnapshotManifest>(
                        manifestStream,
                        ManifestJsonOptions,
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    manifest = null;
                }
            }

            // Build friendly folder name mappings for custom directory restore if manifest exists
            Dictionary<string, string>? friendlyFolderNames = null;
            if (manifest != null && targetDirectory != null && manifest.Sources.Count > 1)
            {
                friendlyFolderNames = BuildFriendlyFolderNames(manifest.Sources);
            }

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Skip internal manifest entry and directory entries
                if (string.Equals(entry.FullName, ".manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Name, ".manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(entry.Name) ||
                    entry.FullName.EndsWith('/') ||
                    entry.FullName.EndsWith('\\'))
                {
                    continue;
                }

                string destPath;
                if (manifest != null && manifest.Sources.Count > 0)
                {
                    destPath = ResolveManifestDestinationPath(entry, manifest, profile, targetDirectory, friendlyFolderNames, zipPath);
                }
                else
                {
                    // Fall back to legacy path resolution
                    destPath = targetDirectory != null
                        ? ResolvePathUnderDirectory(targetDirectory, entry.FullName)
                        : ResolveProfileDestinationPath(profile!, entry.FullName, zipPath);
                }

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

    private static string ResolveManifestDestinationPath(
        ZipArchiveEntry entry,
        SnapshotManifest manifest,
        BackupProfile? profile,
        string? targetDirectory,
        Dictionary<string, string>? friendlyFolderNames,
        string zipPath)
    {
        string entryFullName = entry.FullName.Replace('\\', '/');
        int slashIdx = entryFullName.IndexOf('/');
        string key = slashIdx > 0 ? entryFullName.Substring(0, slashIdx) : string.Empty;
        string relativePath = slashIdx > 0 ? entryFullName.Substring(slashIdx + 1) : entryFullName;

        var mapping = manifest.Sources.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

        if (mapping == null)
        {
            // Unmapped entry, fallback to legacy
            return targetDirectory != null
                ? ResolvePathUnderDirectory(targetDirectory, entry.FullName)
                : (profile != null
                    ? ResolveProfileDestinationPath(profile, entry.FullName, zipPath)
                    : ResolvePathUnderDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath)) ?? ".", entry.FullName));
        }

        string normalizedRelative = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

        // Case 1: Custom target directory
        if (targetDirectory != null)
        {
            if (manifest.Sources.Count > 1)
            {
                string folderName = friendlyFolderNames != null && friendlyFolderNames.TryGetValue(mapping.Key, out var friendly)
                    ? friendly
                    : (string.IsNullOrWhiteSpace(mapping.DisplayName) ? mapping.Key : mapping.DisplayName);

                if (!mapping.IsDirectory)
                {
                    return Path.Combine(targetDirectory, folderName);
                }

                return Path.Combine(targetDirectory, folderName, normalizedRelative);
            }
            else
            {
                // Single source: extract relative files directly under targetDirectory
                return Path.Combine(targetDirectory, normalizedRelative);
            }
        }

        // Case 2: Profile restore
        string matchedRoot = ResolveProfileSourceRoot(profile, mapping, key, zipPath);

        if (!mapping.IsDirectory)
        {
            if (File.Exists(matchedRoot) || !Directory.Exists(matchedRoot))
            {
                return matchedRoot;
            }
        }

        return Path.Combine(matchedRoot, normalizedRelative);
    }

    private static string ResolveProfileSourceRoot(
        BackupProfile? profile,
        SourceRootMapping mapping,
        string key,
        string zipPath)
    {
        if (profile == null)
        {
            if (IsValidRootedPathForCurrentOs(mapping.OriginalPath))
            {
                return mapping.OriginalPath;
            }

            string fallbackDir = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(zipPath)) ?? string.Empty,
                "Restored");
            return Path.Combine(fallbackDir, mapping.DisplayName);
        }

        var profileSources = profile.SourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .ToList();

        // 1. Exact match with profile source path
        var exactMatch = profileSources.FirstOrDefault(p =>
            string.Equals(p, mapping.OriginalPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (exactMatch != null)
        {
            return exactMatch;
        }

        // 2. Match by key index if key is "src_i" and within bounds
        if (key.StartsWith("src_", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(key.AsSpan(4), out int srcIndex) &&
            srcIndex >= 0 && srcIndex < profileSources.Count)
        {
            string candidate = profileSources[srcIndex];
            string candidateName = Path.GetFileName(candidate);
            if (string.Equals(candidateName, mapping.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                profileSources.Count == 1)
            {
                return candidate;
            }
        }

        // 3. Match by DisplayName in profile sources if exactly one source matches
        var nameMatches = profileSources
            .Where(p => string.Equals(Path.GetFileName(p), mapping.DisplayName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (nameMatches.Count == 1)
        {
            return nameMatches[0];
        }

        // 4. Fallback to index if in bounds
        if (key.StartsWith("src_", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(key.AsSpan(4), out int fallbackIndex) &&
            fallbackIndex >= 0 && fallbackIndex < profileSources.Count)
        {
            return profileSources[fallbackIndex];
        }

        // 5. If mapping.OriginalPath is a valid rooted path on the current OS
        if (IsValidRootedPathForCurrentOs(mapping.OriginalPath))
        {
            return mapping.OriginalPath;
        }

        // 6. First profile source
        if (profileSources.Count > 0)
        {
            return profileSources[0];
        }

        // 7. Last resort fallback
        string profileFallbackDir = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(zipPath)) ?? string.Empty,
            profile.Name + "_Restored");
        return Path.Combine(profileFallbackDir, mapping.DisplayName);
    }

    private static bool IsValidRootedPathForCurrentOs(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return Path.IsPathRooted(path);
            }
            else
            {
                return path.StartsWith('/') && !path.Contains(':');
            }
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, string> BuildFriendlyFolderNames(List<SourceRootMapping> sources)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var counts = sources
            .GroupBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            string name = string.IsNullOrWhiteSpace(src.DisplayName) ? src.Key : src.DisplayName;

            if (counts.TryGetValue(name, out int count) && count > 1)
            {
                result[src.Key] = $"{name} ({src.Key})";
            }
            else
            {
                result[src.Key] = name;
            }
        }

        return result;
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
