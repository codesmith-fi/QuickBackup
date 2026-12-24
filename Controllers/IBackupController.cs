using System;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;
using QuickBackup.Services;

namespace QuickBackup.Controllers;

public sealed class BackupResult
{
    public bool Success { get; init; }
    public bool HasChanges { get; init; }
    public bool IsCancelled { get; init; }
    public string? ArchivePath { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>Nothing ran because the profile is locked by another operation.</summary>
    public bool IsBusy { get; init; }

    /// <summary>A scheduled run found that the profile no longer needs one.</summary>
    public bool IsNotDue { get; init; }

    public static BackupResult SucceededWithArchive(string archivePath) =>
        new() { Success = true, HasChanges = true, ArchivePath = archivePath };

    public static BackupResult SkippedNoChanges() =>
        new() { Success = true, HasChanges = false };

    public static BackupResult Cancelled() =>
        new() { Success = false, IsCancelled = true, ErrorMessage = "Backup cancelled by user." };

    public static BackupResult Busy(string error) =>
        new() { Success = false, IsBusy = true, ErrorMessage = error };

    public static BackupResult NotDue() =>
        new() { Success = true, IsNotDue = true };

    public static BackupResult Failed(string error) =>
        new() { Success = false, ErrorMessage = error };
}

public sealed class BackupProgressEventArgs : EventArgs
{
    public string ProfileId { get; }
    public BackupProgressInfo Progress { get; }

    public BackupProgressEventArgs(string profileId, BackupProgressInfo progress)
    {
        ProfileId = profileId;
        Progress = progress;
    }
}

public sealed class BackupCompletedEventArgs : EventArgs
{
    public string ProfileId { get; }
    public string ProfileName { get; }
    public BackupResult Result { get; }

    public BackupCompletedEventArgs(string profileId, string profileName, BackupResult result)
    {
        ProfileId = profileId;
        ProfileName = profileName;
        Result = result;
    }
}

/// <summary>
/// Controller contract orchestrating DiffEngine, ArchiveEngine, and SchedulerService.
/// </summary>
public interface IBackupController : IDisposable
{
    bool IsSchedulerRunning { get; }

    event EventHandler<BackupProgressEventArgs>? ProgressChanged;
    event EventHandler<BackupCompletedEventArgs>? BackupCompleted;

    Task<BackupResult> TriggerBackupAsync(string profileId, CancellationToken cancellationToken = default);
    Task<BackupResult> TriggerBackupAsync(string profileId, string? customLabel, CancellationToken cancellationToken = default);
    Task<BackupResult> TriggerBackupAsync(BackupProfile profile, CancellationToken cancellationToken = default);
    Task<BackupResult> TriggerBackupAsync(BackupProfile profile, string? customLabel, CancellationToken cancellationToken = default);

    /// <summary>A scheduled run: does nothing unless the profile is still due once it has been locked.</summary>
    Task<BackupResult> RunIfDueAsync(BackupProfile profile, CancellationToken cancellationToken = default);

    bool CancelBackup(string profileId);
    void CancelAllBackups();
    bool IsBackupRunning(string profileId);
    BackupProgressInfo? GetActiveProgress(string profileId);

    void StartScheduler();
    void StopScheduler();

    Task<System.Collections.Generic.IReadOnlyList<SnapshotItem>> GetSnapshotsAsync(string profileId, CancellationToken cancellationToken = default);
    void OpenDestinationFolder(string profileId);
    bool DeleteSnapshot(string profileId, string snapshotFullPath);
    string? RenameSnapshot(string profileId, string snapshotFullPath, string? newLabel);
    Task<RestoreResult> RestoreSnapshotAsync(
        string profileId,
        string snapshotFullPath,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default);
}
