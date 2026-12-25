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
    private readonly ProfileLocks _locks;
    private readonly BackupLog? _log;
    private readonly HashSet<string> _busyLogged = new(StringComparer.OrdinalIgnoreCase);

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
        ProfileLocks locks,
        BackupLog? log = null,
        IRestoreService? restoreService = null)
    {
        _profileController = profileController ?? throw new ArgumentNullException(nameof(profileController));
        _diffEngine = diffEngine ?? throw new ArgumentNullException(nameof(diffEngine));
        _archiveEngine = archiveEngine ?? throw new ArgumentNullException(nameof(archiveEngine));
        _schedulerService = schedulerService ?? throw new ArgumentNullException(nameof(schedulerService));
        _restoreService = restoreService ?? new RestoreService();
        _locks = locks ?? throw new ArgumentNullException(nameof(locks));
        _log = log;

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

    public Task<BackupResult> TriggerBackupAsync(BackupProfile profile, string? customLabel, CancellationToken cancellationToken = default)
    {
        return RunBackupAsync(profile, customLabel, scheduled: false, cancellationToken);
    }

    public Task<BackupResult> RunIfDueAsync(BackupProfile profile, CancellationToken cancellationToken = default)
    {
        return RunBackupAsync(profile, null, scheduled: true, cancellationToken);
    }

    private async Task<BackupResult> RunBackupAsync(BackupProfile profile, string? customLabel, bool scheduled, CancellationToken cancellationToken)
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
                return BackupResult.Busy($"A backup operation is already running for profile '{profile.Name}'.");
            }

            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCts[profile.Id] = linkedCts;
        }

        IDisposable? profileLock = null;
        try
        {
            profileLock = _locks.TryAcquireProfile(profile.Id);
            if (profileLock == null)
            {
                var busy = BackupResult.Busy($"Profile '{profile.Name}' is in use by another QuickBackup process.");
                if (!scheduled)
                {
                    BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, busy));
                }

                LogBusy(profile, busy.ErrorMessage!);
                return busy;
            }

            lock (_syncLock)
            {
                _busyLogged.Remove(profile.Id);
            }

            // Another process may have run this profile since it was loaded
            _profileController.RefreshRunState(profile);
            if (scheduled && !_schedulerService.IsProfileDue(profile, DateTime.UtcNow))
            {
                return BackupResult.NotDue();
            }

            ReportProgress(profile.Id, new BackupProgressInfo
            {
                Percentage = 0,
                CurrentOperation = "Checking for file changes...",
                CurrentFileName = string.Empty
            });
            _log?.Info($"[{profile.Name}] {(scheduled ? "Scheduled" : "Manual")} backup started.");

            linkedCts.Token.ThrowIfCancellationRequested();

            DestinationCheck.EnsureAvailable(profile);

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
                ClearFailures(profile);
                await _profileController.UpdateRunStateAsync(profile, linkedCts.Token).ConfigureAwait(false);
                _log?.Info($"[{profile.Name}] No changes, nothing to back up.");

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
            DestinationCheck.Mark(profile.DestinationPath);
            profile.BackupDestination = profile.DestinationPath;
            profile.LastSnapshot = currentSnapshot;
            profile.LastRunUtc = DateTime.UtcNow;
            ClearFailures(profile);
            await _profileController.UpdateRunStateAsync(profile, linkedCts.Token).ConfigureAwait(false);
            _log?.Info($"[{profile.Name}] Backup written: {archivePath}");
            PruneOldSnapshots(profile, archivePath);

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
            _log?.Info($"[{profile.Name}] Backup cancelled.");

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
            await RecordFailureAsync(profile, ex.Message, holdsLock: profileLock != null).ConfigureAwait(false);

            var errorResult = BackupResult.Failed(ex.Message);
            BackupCompleted?.Invoke(this, new BackupCompletedEventArgs(profile.Id, profile.Name, errorResult));
            return errorResult;
        }
        finally
        {
            profileLock?.Dispose();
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

    // Runs under the profile lock, so a restore cannot lose its archive. A failure here does not fail the backup.
    private void PruneOldSnapshots(BackupProfile profile, string newArchivePath)
    {
        var pruned = _archiveEngine.PruneSnapshots(profile, newArchivePath);

        foreach (var path in pruned.Deleted)
            _log?.Info($"[{profile.Name}] Old backup deleted (keeping {profile.MaxSnapshots}): {path}");

        foreach (var error in pruned.Errors)
            _log?.Error($"[{profile.Name}] {error}");
    }

    private static void ClearFailures(BackupProfile profile)
    {
        profile.FailureCount = 0;
        profile.LastFailureUtc = null;
        profile.FailedSettings = null;
    }

    private async Task RecordFailureAsync(BackupProfile profile, string error, bool holdsLock)
    {
        // Without the lock the run state is not ours to write
        if (!holdsLock)
        {
            _log?.Error($"[{profile.Name}] Backup failed: {error}");
            return;
        }

        profile.FailureCount++;
        profile.LastFailureUtc = DateTime.UtcNow;
        profile.FailedSettings = profile.SettingsFingerprint();
        var delay = SchedulerService.RetryDelay(profile.FailureCount);
        _log?.Error($"[{profile.Name}] Backup failed ({profile.FailureCount} in a row): {error} Next scheduled try in {delay.TotalMinutes:0} min.");

        try
        {
            await _profileController.UpdateRunStateAsync(profile).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Error($"[{profile.Name}] Could not save run state: {ex.Message}");
        }
    }

    // A long restore would otherwise add a line on every scheduler tick
    private void LogBusy(BackupProfile profile, string message)
    {
        lock (_syncLock)
        {
            if (!_busyLogged.Add(profile.Id))
                return;
        }

        _log?.Info($"[{profile.Name}] Skipped: {message}");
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

        using var profileLock = _locks.TryAcquireProfile(profile.Id);
        if (profileLock == null)
        {
            return new RestoreResult
            {
                ErrorMessage = $"Profile '{profile.Name}' is being backed up or restored. Try again when it has finished."
            };
        }

        _log?.Info($"[{profile.Name}] Restore started: {snapshotFullPath}");
        var result = await _restoreService.RestoreSnapshotAsync(snapshotFullPath, profile, promptOverwriteCallback, cancellationToken).ConfigureAwait(false);

        string counts = $"restored {result.RestoredCount}, skipped {result.SkippedCount}";
        if (result.IsCancelled)
            _log?.Info($"[{profile.Name}] Restore cancelled, {counts}.");
        else if (result.Success)
            _log?.Info($"[{profile.Name}] Restore finished, {counts}.");
        else
            _log?.Error($"[{profile.Name}] Restore failed, {counts}: {result.ErrorMessage}");

        return result;
    }

    private async void OnSchedulerProfileDue(object? sender, ProfileDueEventArgs e)
    {
        try
        {
            // The daemon takes care of the schedule while it runs
            if (!IsBackupRunning(e.Profile.Id) && !_locks.IsServiceRunning())
            {
                await RunIfDueAsync(e.Profile).ConfigureAwait(false);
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
