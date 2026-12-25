using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Compresses source files recursively into a standalone, timestamped .zip archive
/// with cancellation support, atomic file generation, and granular progress reporting.
/// </summary>
public sealed class ArchiveEngine : IArchiveEngine
{
    private const int BufferSize = 81920; // 80 KB buffer

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true
    };

    public Task<string> CreateBackupAsync(
        BackupProfile profile,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return CreateBackupAsync(profile, null, progress, cancellationToken);
    }

    public Task<string> CreateBackupAsync(
        BackupProfile profile,
        string? customLabel,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return CreateArchiveAsync(
            profile.DestinationPath,
            profile.Name,
            profile.SourcePaths,
            customLabel,
            progress,
            cancellationToken,
            profile.Id);
    }

    public Task<string> CreateArchiveAsync(
        string destinationDirectory,
        string profileName,
        IEnumerable<string> sourcePaths,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return CreateArchiveAsync(destinationDirectory, profileName, sourcePaths, null, progress, cancellationToken, null);
    }

    public Task<string> CreateArchiveAsync(
        string destinationDirectory,
        string profileName,
        IEnumerable<string> sourcePaths,
        string? customLabel,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return CreateArchiveAsync(destinationDirectory, profileName, sourcePaths, customLabel, progress, cancellationToken, null);
    }

    public async Task<string> CreateArchiveAsync(
        string destinationDirectory,
        string profileName,
        IEnumerable<string> sourcePaths,
        string? customLabel,
        IProgress<BackupProgressInfo>? progress,
        CancellationToken cancellationToken,
        string? profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentNullException.ThrowIfNull(sourcePaths);

        string targetDir = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(targetDir);

        string sanitizedProfileName = SanitizeFileName(profileName);
        string sanitizedLabel = SanitizeLabelInternal(customLabel);
        string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");

        string zipFileName = string.IsNullOrEmpty(sanitizedLabel)
            ? $"{sanitizedProfileName}_{timestamp}.zip"
            : $"{sanitizedProfileName}_{sanitizedLabel}_{timestamp}.zip";

        string finalZipPath = GetUniqueFilePath(targetDir, zipFileName);
        string tempZipPath = finalZipPath + ".tmp";

        var sources = sourcePaths.ToList();
        SourcePathCheck.EnsureAllExist(sources);

        // Collect files to archive and map to relative archive paths
        var (filesToArchive, mappings) = ResolveFilesToArchive(sources);

        long totalBytes = 0;
        foreach (var item in filesToArchive)
        {
            try
            {
                var fi = new FileInfo(item.FullPath);
                if (fi.Exists)
                {
                    totalBytes += fi.Length;
                }
            }
            catch
            {
                // Inaccessible file size
            }
        }

        int totalFiles = filesToArchive.Count;
        int processedFiles = 0;
        long processedBytes = 0;

        progress?.Report(new BackupProgressInfo
        {
            Percentage = 0,
            CurrentFileName = string.Empty,
            CurrentOperation = "Initializing backup archive...",
            ProcessedFiles = 0,
            TotalFiles = totalFiles,
            ProcessedBytes = 0,
            TotalBytes = totalBytes
        });

        // Ensure stale temp file from aborted previous run is removed
        SafeDeleteFile(tempZipPath);

        try
        {
            await using (var fileStream = new FileStream(
                tempZipPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: BufferSize,
                useAsync: true))
            {
                using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false))
                {
                    var addedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ".manifest.json"
                    };

                    foreach (var (fullPath, entryPath) in filesToArchive)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        string normalizedEntryPath = entryPath.Replace('\\', '/');
                        if (addedEntries.Contains(normalizedEntryPath))
                        {
                            // Avoid duplicate entry collision
                            normalizedEntryPath = DisambiguateEntry(normalizedEntryPath, addedEntries);
                        }
                        addedEntries.Add(normalizedEntryPath);

                        var fileInfo = new FileInfo(fullPath);
                        if (!fileInfo.Exists)
                        {
                            processedFiles++;
                            continue;
                        }

                        var entry = archive.CreateEntry(normalizedEntryPath, CompressionLevel.Optimal);
                        entry.LastWriteTime = fileInfo.LastWriteTimeUtc;

                        await using (var entryStream = entry.Open())
                        await using (var sourceStream = new FileStream(
                            fullPath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite,
                            bufferSize: BufferSize,
                            useAsync: true))
                        {
                            byte[] buffer = new byte[BufferSize];
                            int bytesRead;

                            while ((bytesRead = await sourceStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                await entryStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                                processedBytes += bytesRead;

                                double currentPercent = totalBytes > 0
                                    ? Math.Min(100.0, (processedBytes / (double)totalBytes) * 100.0)
                                    : (totalFiles > 0 ? (processedFiles / (double)totalFiles) * 100.0 : 0.0);

                                progress?.Report(new BackupProgressInfo
                                {
                                    Percentage = currentPercent,
                                    CurrentFileName = fileInfo.Name,
                                    CurrentOperation = $"Compressing: {fileInfo.Name} ({currentPercent:F0}%)",
                                    ProcessedFiles = processedFiles,
                                    TotalFiles = totalFiles,
                                    ProcessedBytes = processedBytes,
                                    TotalBytes = totalBytes
                                });
                            }
                        }

                        processedFiles++;
                        double fileCompletedPercent = totalBytes > 0
                            ? Math.Min(100.0, (processedBytes / (double)totalBytes) * 100.0)
                            : (totalFiles > 0 ? (processedFiles / (double)totalFiles) * 100.0 : 100.0);

                        progress?.Report(new BackupProgressInfo
                        {
                            Percentage = fileCompletedPercent,
                            CurrentFileName = fileInfo.Name,
                            CurrentOperation = $"Compressing: {fileInfo.Name} ({fileCompletedPercent:F0}%)",
                            ProcessedFiles = processedFiles,
                            TotalFiles = totalFiles,
                            ProcessedBytes = processedBytes,
                            TotalBytes = totalBytes
                        });
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    var manifest = new SnapshotManifest
                    {
                        Version = 1,
                        ProfileId = profileId ?? string.Empty,
                        ProfileName = profileName,
                        CreatedAtUtc = DateTime.UtcNow,
                        Sources = mappings
                    };

                    var manifestEntry = archive.CreateEntry(".manifest.json", CompressionLevel.Optimal);
                    await using (var manifestStream = manifestEntry.Open())
                    {
                        await JsonSerializer.SerializeAsync(
                            manifestStream,
                            manifest,
                            ManifestJsonOptions,
                            cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            // A source that vanished during compression would leave the snapshot incomplete
            SourcePathCheck.EnsureAllExist(sources);

            // Move completed temp archive to final destination
            File.Move(tempZipPath, finalZipPath, overwrite: true);

            progress?.Report(new BackupProgressInfo
            {
                Percentage = 100.0,
                CurrentFileName = string.Empty,
                CurrentOperation = "Backup completed successfully.",
                ProcessedFiles = totalFiles,
                TotalFiles = totalFiles,
                ProcessedBytes = totalBytes,
                TotalBytes = totalBytes,
                IsCompleted = true
            });

            return finalZipPath;
        }
        catch (OperationCanceledException)
        {
            SafeDeleteFile(tempZipPath);
            progress?.Report(new BackupProgressInfo
            {
                Percentage = totalBytes > 0 ? Math.Min(100.0, (processedBytes / (double)totalBytes) * 100.0) : 0,
                CurrentFileName = string.Empty,
                CurrentOperation = "Backup was cancelled.",
                ProcessedFiles = processedFiles,
                TotalFiles = totalFiles,
                ProcessedBytes = processedBytes,
                TotalBytes = totalBytes,
                IsCancelled = true
            });
            throw;
        }
        catch (Exception ex)
        {
            SafeDeleteFile(tempZipPath);
            progress?.Report(new BackupProgressInfo
            {
                Percentage = totalBytes > 0 ? Math.Min(100.0, (processedBytes / (double)totalBytes) * 100.0) : 0,
                CurrentFileName = string.Empty,
                CurrentOperation = $"Backup aborted: {ex.Message}",
                ProcessedFiles = processedFiles,
                TotalFiles = totalFiles,
                ProcessedBytes = processedBytes,
                TotalBytes = totalBytes,
                ErrorMessage = ex.Message
            });
            throw;
        }
    }

    private static (List<(string FullPath, string EntryPath)> Files, List<SourceRootMapping> Mappings) ResolveFilesToArchive(IEnumerable<string> sourcePaths)
    {
        var files = new List<(string FullPath, string EntryPath)>();
        var mappings = new List<SourceRootMapping>();
        var sourceList = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();

        for (int i = 0; i < sourceList.Count; i++)
        {
            string root = sourceList[i];
            string key = $"src_{i}";
            bool isDir = Directory.Exists(root);
            bool isFile = File.Exists(root);

            string displayName = Path.GetFileName(root);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = Path.GetPathRoot(root)?.Trim(':', '\\', '/') ?? string.Empty;
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = $"source_{i}";
                }
            }

            mappings.Add(new SourceRootMapping
            {
                Key = key,
                OriginalPath = root,
                DisplayName = displayName,
                IsDirectory = isDir || !isFile
            });

            if (isFile)
            {
                string entryName = $"{key}/{Path.GetFileName(root)}";
                files.Add((root, entryName));
            }
            else if (isDir)
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };

                foreach (var file in Directory.EnumerateFiles(root, "*", options))
                {
                    string relativePath = Path.GetRelativePath(root, file);
                    string entryPath = $"{key}/{relativePath.Replace('\\', '/')}";
                    files.Add((file, entryPath));
                }
            }
        }

        return (files, mappings);
    }

    private static readonly HashSet<char> CrossPlatformInvalidFileNameChars = new(
        Path.GetInvalidFileNameChars()
            .Concat(new[] { '\"', '<', '>', '|', ':', '*', '?', '\\', '/' }));

    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Backup";

        var sb = new StringBuilder(name.Length);

        foreach (char c in name)
        {
            sb.Append(CrossPlatformInvalidFileNameChars.Contains(c) || char.IsControl(c) ? '_' : c);
        }

        string sanitized = sb.ToString().Trim();
        return string.IsNullOrEmpty(sanitized) ? "Backup" : sanitized;
    }

    private static string GetUniqueFilePath(string directory, string preferredFileName)
    {
        string candidate = Path.Combine(directory, preferredFileName);
        if (!File.Exists(candidate))
            return candidate;

        string baseName = Path.GetFileNameWithoutExtension(preferredFileName);
        string extension = Path.GetExtension(preferredFileName);
        int counter = 1;

        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{baseName}_{counter}{extension}");
            counter++;
        }

        return candidate;
    }

    private static string DisambiguateEntry(string entry, HashSet<string> existing)
    {
        string dir = Path.GetDirectoryName(entry) ?? string.Empty;
        string nameWithoutExt = Path.GetFileNameWithoutExtension(entry);
        string ext = Path.GetExtension(entry);

        int counter = 1;
        while (true)
        {
            string candidateName = $"{nameWithoutExt}_{counter}{ext}";
            string candidate = string.IsNullOrEmpty(dir)
                ? candidateName
                : $"{dir}/{candidateName}";

            if (!existing.Contains(candidate))
            {
                return candidate;
            }
            counter++;
        }
    }

    private static void SafeDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore error during cleanup
        }
    }

    public string SanitizeLabel(string? label) => SanitizeLabelInternal(label);

    public static string SanitizeLabelInternal(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return string.Empty;

        var sb = new StringBuilder(label.Length);

        foreach (char c in label)
        {
            if (char.IsWhiteSpace(c))
            {
                sb.Append('_');
            }
            else if (CrossPlatformInvalidFileNameChars.Contains(c) || char.IsControl(c))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }

        return Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
    }

    public IReadOnlyList<SnapshotItem> GetSnapshots(string destinationDirectory, string profileName)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory) || !Directory.Exists(destinationDirectory))
        {
            return Array.Empty<SnapshotItem>();
        }

        string sanitizedName = SanitizeFileName(profileName);
        string escapedName = Regex.Escape(sanitizedName);
        var regex = new Regex($"^{escapedName}(?:_(?<label>.+?))?_(?<timestamp>\\d{{4}}-\\d{{2}}-\\d{{2}}_\\d{{2}}-\\d{{2}}-\\d{{2}})(?:_\\d+)?\\.zip$", RegexOptions.IgnoreCase);

        var results = new List<SnapshotItem>();
        var dirInfo = new DirectoryInfo(destinationDirectory);

        try
        {
            foreach (var fi in dirInfo.EnumerateFiles("*.zip"))
            {
                var match = regex.Match(fi.Name);
                if (match.Success)
                {
                    string timestampStr = match.Groups["timestamp"].Value;
                    DateTime timestampUtc;
                    if (DateTime.TryParseExact(timestampStr, "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var localDt))
                    {
                        timestampUtc = localDt.ToUniversalTime();
                    }
                    else
                    {
                        timestampUtc = fi.LastWriteTimeUtc;
                    }

                    string? label = match.Groups["label"].Success && !string.IsNullOrWhiteSpace(match.Groups["label"].Value)
                        ? match.Groups["label"].Value
                        : null;

                    results.Add(new SnapshotItem
                    {
                        FileName = fi.Name,
                        FullPath = fi.FullName,
                        TimestampUtc = timestampUtc,
                        FileSizeBytes = fi.Length,
                        Label = label
                    });
                }
            }
        }
        catch
        {
            // Ignore access errors on destination directory enumeration
        }

        return results.OrderByDescending(s => s.TimestampUtc).ToList();
    }

    public Task<IReadOnlyList<SnapshotItem>> GetSnapshotsAsync(
        string destinationDirectory,
        string profileName,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return GetSnapshots(destinationDirectory, profileName);
        }, cancellationToken);
    }

    public PruneResult PruneSnapshots(BackupProfile profile, string newArchivePath)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(newArchivePath);

        var deleted = new List<string>();
        var errors = new List<string>();
        string newPath = Path.GetFullPath(newArchivePath);

        // Without the new archive or an id there is nothing safe to compare against
        if (string.IsNullOrWhiteSpace(profile.Id) || !File.Exists(newPath))
            return new PruneResult(deleted, errors);

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var older = new List<(string Path, DateTime CreatedAtUtc)>();

        foreach (var snapshot in GetSnapshots(profile.DestinationPath, profile.Name))
        {
            if (string.Equals(snapshot.FullPath, newPath, comparison))
                continue;

            // The file name alone is not proof: "Work_Old_<time>.zip" may belong to a profile named "Work_Old"
            var manifest = TryReadManifest(snapshot.FullPath);
            if (manifest != null && string.Equals(manifest.ProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
                older.Add((snapshot.FullPath, manifest.CreatedAtUtc));
        }

        foreach (var (path, _) in older.OrderByDescending(s => s.CreatedAtUtc).Skip(profile.MaxSnapshots - 1))
        {
            try
            {
                if (DeleteSnapshot(path))
                    deleted.Add(path);
            }
            catch (InvalidOperationException ex)
            {
                errors.Add(ex.Message);
            }
        }

        return new PruneResult(deleted, errors);
    }

    private static SnapshotManifest? TryReadManifest(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.GetEntry(".manifest.json");
            if (entry == null)
                return null;

            using var stream = entry.Open();
            return JsonSerializer.Deserialize<SnapshotManifest>(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // An archive that cannot be read is left alone
            return null;
        }
    }

    public void OpenFolderInExplorer(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{folderPath}\"",
                    UseShellExecute = true
                });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", $"\"{folderPath}\"");
            }
            else // Linux / Unix
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "xdg-open",
                    Arguments = $"\"{folderPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
        }
        catch
        {
            // Ignore errors opening external explorer
        }
    }

    public bool DeleteSnapshot(string snapshotFullPath)
    {
        if (string.IsNullOrWhiteSpace(snapshotFullPath))
            return false;

        string normalizedPath = Path.GetFullPath(snapshotFullPath);

        if (!normalizedPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!File.Exists(normalizedPath))
            return false;

        try
        {
            File.Delete(normalizedPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Could not delete snapshot file '{Path.GetFileName(normalizedPath)}': {ex.Message}", ex);
        }
    }

    public string? RenameSnapshot(string snapshotFullPath, string profileName, string? newLabel)
    {
        if (string.IsNullOrWhiteSpace(snapshotFullPath) || string.IsNullOrWhiteSpace(profileName))
            return null;

        string normalizedPath = Path.GetFullPath(snapshotFullPath);

        if (!normalizedPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!File.Exists(normalizedPath))
            return null;

        string directory = Path.GetDirectoryName(normalizedPath) ?? string.Empty;
        string currentFileName = Path.GetFileName(normalizedPath);

        string sanitizedProfileName = SanitizeFileName(profileName);
        string escapedName = Regex.Escape(sanitizedProfileName);
        var regex = new Regex($"^{escapedName}(?:_(?<label>.+?))?_(?<timestamp>\\d{{4}}-\\d{{2}}-\\d{{2}}_\\d{{2}}-\\d{{2}}-\\d{{2}})(?:_\\d+)?\\.zip$", RegexOptions.IgnoreCase);

        var match = regex.Match(currentFileName);
        if (!match.Success)
            return null;

        string timestamp = match.Groups["timestamp"].Value;
        string sanitizedLabel = SanitizeLabelInternal(newLabel);

        string targetFileName = string.IsNullOrEmpty(sanitizedLabel)
            ? $"{sanitizedProfileName}_{timestamp}.zip"
            : $"{sanitizedProfileName}_{sanitizedLabel}_{timestamp}.zip";

        if (string.Equals(currentFileName, targetFileName, StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath;
        }

        string targetFullPath = GetUniqueFilePath(directory, targetFileName);

        try
        {
            File.Move(normalizedPath, targetFullPath);
            return targetFullPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Could not rename snapshot file '{currentFileName}': {ex.Message}", ex);
        }
    }
}
