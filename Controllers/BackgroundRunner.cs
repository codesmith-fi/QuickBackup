using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;
using QuickBackup.Services;

namespace QuickBackup.Controllers;

/// <summary>
/// Runs scheduled backups without the user interface (--run-due and --daemon).
/// Profiles are re-read before every pass, and only run state is ever written.
/// </summary>
public sealed class BackgroundRunner
{
    private readonly IProfileController _profiles;
    private readonly IBackupController _backups;
    private readonly ISchedulerService _scheduler;
    private readonly ProfileLocks _locks;
    private readonly BackupLog _log;
    private readonly ConcurrentDictionary<string, Task<BackupResult>> _running = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastLoadError;

    public BackgroundRunner(
        IProfileController profiles,
        IBackupController backups,
        ISchedulerService scheduler,
        ProfileLocks locks,
        BackupLog log)
    {
        _profiles = profiles;
        _backups = backups;
        _scheduler = scheduler;
        _locks = locks;
        _log = log;
    }

    /// <summary>Entry point for the command line modes. Returns the process exit code.</summary>
    public static async Task<int> RunAsync(bool daemon)
    {
        var log = new BackupLog(echo: true);
        try
        {
            var locks = new ProfileLocks();
            var profiles = new ProfileController(new ProfileStorageService());
            var scheduler = new SchedulerService();
            using var backups = new BackupController(profiles, new DiffEngine(), new ArchiveEngine(), scheduler, locks, log);
            var runner = new BackgroundRunner(profiles, backups, scheduler, locks, log);

            using var stop = new CancellationTokenSource();
            void Stop(PosixSignalContext context)
            {
                context.Cancel = true;
                stop.Cancel();
            }

            using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
            using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

            return daemon
                ? await runner.RunDaemonAsync(TimeSpan.FromSeconds(15), stop.Token).ConfigureAwait(false)
                : await runner.RunDueAsync(stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Error($"Stopped: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Runs every due profile once. Returns 1 if a backup or reading the profiles failed.</summary>
    public async Task<int> RunDueAsync(CancellationToken cancellationToken = default)
    {
        var started = await StartDueAsync(cancellationToken).ConfigureAwait(false);
        if (started == null)
        {
            return 1;
        }

        var results = await Task.WhenAll(started).ConfigureAwait(false);
        return results.Any(r => !r.Success && !r.IsBusy && !r.IsCancelled) ? 1 : 0;
    }

    /// <summary>Runs due profiles until cancelled or asked to stop. Only one daemon can run at a time.</summary>
    public async Task<int> RunDaemonAsync(TimeSpan tick, CancellationToken cancellationToken)
    {
        IDisposable? serviceLock = null;

        // The user interface holds the lock for an instant when it checks for a daemon, so try a few times
        for (int attempt = 0; attempt < 5 && serviceLock == null; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }

            serviceLock = _locks.TryAcquireService();
        }

        if (serviceLock == null)
        {
            _log.Error("The daemon is already running.");
            return 1;
        }

        using (serviceLock)
        {
            // A request left over from an earlier daemon is not meant for this one
            _locks.ClearServiceStopRequest();
            _log.Info("Daemon started.");

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watcher = WatchForStopRequestAsync(stop);

            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await StartDueAsync(stop.Token).ConfigureAwait(false);
                    await Task.Delay(tick, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Asked to stop
            }

            // Cancelled backups remove their partial archives before the process ends
            await Task.WhenAll(_running.Values).ConfigureAwait(false);
            stop.Cancel();
            await watcher.ConfigureAwait(false);
            _log.Info("Daemon stopped.");
        }

        return 0;
    }

    private async Task WatchForStopRequestAsync(CancellationTokenSource stop)
    {
        try
        {
            while (!_locks.IsServiceStopRequested())
            {
                await Task.Delay(500, stop.Token).ConfigureAwait(false);
            }

            stop.Cancel();
        }
        catch (OperationCanceledException)
        {
            // Stopped some other way
        }
    }

    /// <summary>Starts a backup for each due profile. Returns null if the profiles could not be read.</summary>
    private async Task<List<Task<BackupResult>>?> StartDueAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _profiles.InitializeAsync(cancellationToken).ConfigureAwait(false);
            _lastLoadError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Logged once, not on every tick
            if (_lastLoadError != ex.Message)
            {
                _lastLoadError = ex.Message;
                _log.Error($"Could not read profiles: {ex.Message}");
            }

            return null;
        }

        var started = new List<Task<BackupResult>>();
        DateTime now = DateTime.UtcNow;

        foreach (var profile in _profiles.Profiles)
        {
            if (_running.ContainsKey(profile.Id) || !_scheduler.IsProfileDue(profile, now))
            {
                continue;
            }

            var task = Task.Run(() => _backups.RunIfDueAsync(profile, cancellationToken), CancellationToken.None);
            _running[profile.Id] = task;
            _ = task.ContinueWith(_ => _running.TryRemove(profile.Id, out var _), TaskScheduler.Default);
            started.Add(task);
        }

        return started;
    }
}
