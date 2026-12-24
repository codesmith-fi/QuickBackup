using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;
using QuickBackup.Services;

namespace QuickBackup.Controllers;

/// <summary>
/// Orchestrates background backup execution between SchedulerService, DiffEngine, and ArchiveEngine,
/// coordinating manual triggers, thread-safe progress updates, and responsive cancellation.
/// </summary>
public sealed class BackupController : IBackupController
{
    private readonly IProfileController _profileController;
    private readonly IDiffEngine _diffEngine;
    private readonly IArchiveEngine _archiveEngine;
    private readonly ISchedulerService _schedulerService;
    private readonly IRestoreService _restoreService;

    private readonly object _syncLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _activeCts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BackupProgressInfo> _activeProgress = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public bool IsSchedulerRunning => _schedulerService.IsRunning;

    public event EventHandler<BackupProgressEventArgs>? ProgressChanged;
    public event EventHandler<BackupCompletedEventArgs>? BackupCompleted;

    public BackupController(
        IProfileController profileController,
        IDiffEngine diffEngine,
        IArchiveEngine archiveEngine,
        ISchedulerService schedulerService,
        IRestoreService? restoreService = null)
    {
        _profileController = profileController ?? throw new ArgumentNullException(nameof(profileController));
        _diffEngine = diffEngine ?? throw new ArgumentNullException(nameof(diffEngine));
        _archiveEngine = archiveEngine ?? throw new ArgumentNullException(nameof(archiveEngine));
        _schedulerService = schedulerService ?? throw new ArgumentNullException(nameof(schedulerService));
        _restoreService = restoreService ?? new RestoreService();

        _schedulerService.ProfileDue += OnSchedulerProfileDue;
    }

    public void StartScheduler()
    {
        _schedulerService.Start(() => _profileController.Profiles);
    }

    public void StopScheduler()
    {
        _schedulerService.Stop();
    }

    public Task<BackupResult> TriggerBackupAsync(string profileId, CancellationToken cancellationToken = default)
    {
        return TriggerBackupAsync(profileId, null, cancellationToken);
    }

    public Task<BackupResult> TriggerBackupAsync(string profileId, string? customLabel, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        var profile = _profileController.GetProfileById(profileId);
        if (profile == null)
        {
            return Task.FromResult(BackupResult.Failed($"Profile with ID '{profileId}' not found."));
        }

        return TriggerBackupAsync(profile, customLabel, cancellationToken);
    }

    public Task<BackupResult> TriggerBackupAsync(BackupProfile profile, CancellationToken cancellationToken = default)
    {
        return TriggerBackupAsync(profile, null, cancellationToken);
    }

    public async Task<BackupResult> TriggerBackupAsync(BackupProfile profile, string? customLabel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (!profile.IsValid)
        {
            var result = BackupResult.Failed($"Profile '{profile.Name}' configuration is invalid.");
            BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, result));
            return result;
        }

        CancellationTokenSource linkedCts;
        lock (_syncLock)
        {
            if (_activeCts.ContainsKey(profile.Id))
            {
                var busyResult = BackupResult.Failed($"A backup operation is already running for profile '{profile.Name}'.");
                return busyResult;
            }

            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCts[profile.Id] = linkedCts;
        }

        var initialProgress = new BackupProgressInfo
        {
            Percentage = 0,
            CurrentOperation = "Checking for file changes...",
            CurrentFileName = string.Empty
        };
        ReportProgress(profile.Id, initialProgress);

        try
        {
            linkedCts.Token.ThrowIfCancellationRequested();

            // 1. Scan current source state
            var currentSnapshot = await _diffEngine.ScanSourcesAsync(profile.SourcePaths, linkedCts.Token).ConfigureAwait(false);

            linkedCts.Token.ThrowIfCancellationRequested();
            SourcePathCheck.EnsureNoneEmptied(profile.SourcePaths, profile.LastSnapshot, currentSnapshot);

            // 2. Compute diff against last snapshot
            var diff = _diffEngine.ComputeDiff(profile.LastSnapshot, currentSnapshot);

            // 3. Zero-Write Idle Check
            if (!diff.HasChanges)
            {
                profile.LastRunUtc = DateTime.UtcNow;
                await _profileController.UpdateRunStateAsync(profile, linkedCts.Token).ConfigureAwait(false);

                var idleProgress = new BackupProgressInfo
                {
                    Percentage = 100.0,
                    CurrentOperation = "Idle: No changes detected. Backup skipped.",
                    IsCompleted = true
                };
                ReportProgress(profile.Id, idleProgress);

                var idleResult = BackupResult.SkippedNoChanges();
                BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, idleResult));
                return idleResult;
            }

            // 4. Changes detected - create compressed standalone archive
            var progressRelay = new Progress<BackupProgressInfo>(p => ReportProgress(profile.Id, p));

            string archivePath = await _archiveEngine.CreateArchiveAsync(
                profile.DestinationPath,
                profile.Name,
                profile.SourcePaths,
                customLabel,
                progressRelay,
                linkedCts.Token,
                profile.Id).ConfigureAwait(false);

            // 5. Update profile snapshot and last run timestamp
            profile.LastSnapshot = currentSnapshot;
            profile.LastRunUtc = DateTime.UtcNow;
            await _profileController.UpdateRunStateAsync(profile, linkedCts.Token).ConfigureAwait(false);

            var completedResult = BackupResult.SucceededWithArchive(archivePath);
            BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, completedResult));
            return completedResult;
        }
        catch (OperationCanceledException)
        {
            var cancelProgress = new BackupProgressInfo
            {
                IsCancelled = true,
                CurrentOperation = "Backup was cancelled."
            };
            ReportProgress(profile.Id, cancelProgress);

            var cancelResult = BackupResult.Cancelled();
            BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, cancelResult));
            return cancelResult;
        }
        catch (Exception ex)
        {
            var errorProgress = new BackupProgressInfo
            {
                ErrorMessage = ex.Message,
                CurrentOperation = $"Backup failed: {ex.Message}"
            };
            ReportProgress(profile.Id, errorProgress);

            var errorResult = BackupResult.Failed(ex.Message);
            BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, errorResult));
            return errorResult;
        }
        finally
        {
            lock (_syncLock)
            {
                if (_activeCts.Remove(profile.Id, out var cts))
                {
                    cts.Dispose();
                }
                _activeProgress.Remove(profile.Id);
            }
        }
    }

    public bool CancelBackup(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return false;

        CancellationTokenSource? cts;
        lock (_syncLock)
        {
            _activeCts.TryGetValue(profileId, out cts);
        }

        if (cts != null && !cts.IsCancellationRequested)
        {
            try
            {
                cts.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        return false;
    }

    public void CancelAllBackups()
    {
        List<CancellationTokenSource> tokensToCancel;
        lock (_syncLock)
        {
            tokensToCancel = new List<CancellationTokenSource>(_activeCts.Values);
        }

        foreach (var cts in tokensToCancel)
        {
            try
            {
                if (!cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
                // Already disposed
            }
        }
    }

    public bool IsBackupRunning(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return false;

        lock (_syncLock)
        {
            return _activeCts.ContainsKey(profileId);
        }
    }

    public BackupProgressInfo? GetActiveProgress(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return null;

        lock (_syncLock)
        {
            return _activeProgress.TryGetValue(profileId, out var info) ? info : null;
        }
    }

    private void ReportProgress(string profileId, BackupProgressInfo progress)
    {
        lock (_syncLock)
        {
            _activeProgress[profileId] = progress;
        }

        try
        {
            ProgressChanged?.Invoke(this, new BackupProgressEventArgs(profileId, progress));
        }
        catch
        {
            // Do not allow subscriber exceptions to interrupt the backup loop
        }
    }

    public Task<IReadOnlyList<SnapshotItem>> GetSnapshotsAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        var profile = _profileController.GetProfileById(profileId);
        if (profile == null || string.IsNullOrWhiteSpace(profile.DestinationPath))
        {
            return Task.FromResult<IReadOnlyList<SnapshotItem>>(Array.Empty<SnapshotItem>());
        }

        return _archiveEngine.GetSnapshotsAsync(profile.DestinationPath, profile.Name, cancellationToken);
    }

    public void OpenDestinationFolder(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return;

        var profile = _profileController.GetProfileById(profileId);
        if (profile != null && !string.IsNullOrWhiteSpace(profile.DestinationPath))
        {
            _archiveEngine.OpenFolderInExplorer(profile.DestinationPath);
        }
    }

    public bool DeleteSnapshot(string profileId, string snapshotFullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotFullPath);

        var profile = _profileController.GetProfileById(profileId);
        if (profile == null)
        {
            return false;
        }

        return _archiveEngine.DeleteSnapshot(snapshotFullPath);
    }

    public string? RenameSnapshot(string profileId, string snapshotFullPath, string? newLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotFullPath);

        var profile = _profileController.GetProfileById(profileId);
        if (profile == null)
        {
            return null;
        }

        return _archiveEngine.RenameSnapshot(snapshotFullPath, profile.Name, newLabel);
    }

    public async Task<RestoreResult> RestoreSnapshotAsync(
        string profileId,
        string snapshotFullPath,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotFullPath);
        ArgumentNullException.ThrowIfNull(promptOverwriteCallback);

        var profile = _profileController.GetProfileById(profileId);
        if (profile == null)
        {
            return new RestoreResult
            {
                ErrorMessage = $"Profile with ID '{profileId}' not found."
            };
        }

        return await _restoreService.RestoreSnapshotAsync(snapshotFullPath, profile, promptOverwriteCallback, cancellationToken).ConfigureAwait(false);
    }

    private async void OnSchedulerProfileDue(object? sender, ProfileDueEventArgs e)
    {
        try
        {
            if (!IsBackupRunning(e.Profile.Id))
            {
                await TriggerBackupAsync(e.Profile).ConfigureAwait(false);
            }
        }
        catch
        {
            // Background dispatch error safety
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _schedulerService.ProfileDue -= OnSchedulerProfileDue;
            CancelAllBackups();
            _schedulerService.Dispose();
            _disposed = true;
        }
    }
}
