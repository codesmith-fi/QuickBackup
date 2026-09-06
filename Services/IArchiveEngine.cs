using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Service contract for creating standalone compressed zip archives with progress and cancellation.
/// </summary>
public interface IArchiveEngine
{
    Task<string> CreateArchiveAsync(
        string destinationDirectory,
        string profileName,
        IEnumerable<string> sourcePaths,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    Task<string> CreateArchiveAsync(
        string destinationDirectory,
        string profileName,
        IEnumerable<string> sourcePaths,
        string? customLabel,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    Task<string> CreateArchiveAsync(
        string destinationDirectory,
        string profileName,
        IEnumerable<string> sourcePaths,
        string? customLabel,
        IProgress<BackupProgressInfo>? progress,
        CancellationToken cancellationToken,
        string? profileId);

    Task<string> CreateBackupAsync(
        BackupProfile profile,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    Task<string> CreateBackupAsync(
        BackupProfile profile,
        string? customLabel,
        IProgress<BackupProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    string SanitizeLabel(string? label);

    IReadOnlyList<SnapshotItem> GetSnapshots(string destinationDirectory, string profileName);
    Task<IReadOnlyList<SnapshotItem>> GetSnapshotsAsync(string destinationDirectory, string profileName, CancellationToken cancellationToken = default);
    void OpenFolderInExplorer(string folderPath);
    bool DeleteSnapshot(string snapshotFullPath);
    string? RenameSnapshot(string snapshotFullPath, string profileName, string? newLabel);
}
