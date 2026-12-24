using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Background timer service using System.Threading.PeriodicTimer to inspect active profiles
/// against their configured IntervalMinutes and dispatch backup events.
/// </summary>
public sealed class SchedulerService : ISchedulerService
{
    private readonly object _syncLock = new();
    private CancellationTokenSource? _cts;
    private Task? _timerTask;
    private Func<IEnumerable<BackupProfile>>? _profileProvider;
    private List<BackupProfile> _fallbackProfiles = new();
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public TimeSpan TickInterval { get; set; }

    public event EventHandler<ProfileDueEventArgs>? ProfileDue;

    public SchedulerService(TimeSpan? tickInterval = null)
    {
        TickInterval = tickInterval ?? TimeSpan.FromSeconds(10);
    }

    public void Start(Func<IEnumerable<BackupProfile>> profileProvider, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileProvider);

        lock (_syncLock)
        {
            ThrowIfDisposed();
            if (IsRunning)
            {
                return;
            }

            _profileProvider = profileProvider;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            IsRunning = true;
            _timerTask = Task.Run(() => ExecuteTimerLoopAsync(_cts.Token), _cts.Token);
        }
    }

    public void Start(IEnumerable<BackupProfile> profiles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        lock (_syncLock)
        {
            _fallbackProfiles = profiles.ToList();
            Start(() => _fallbackProfiles, cancellationToken);
        }
    }

    public void UpdateProfiles(IEnumerable<BackupProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        lock (_syncLock)
        {
            _fallbackProfiles = profiles.ToList();
        }
    }

    public void Stop()
    {
        CancellationTokenSource? ctsToCancel;
        Task? taskToWait;

        lock (_syncLock)
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            ctsToCancel = _cts;
            taskToWait = _timerTask;
            _cts = null;
            _timerTask = null;
        }

        if (ctsToCancel != null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed
            }

            try
            {
                if (taskToWait != null && !taskToWait.IsCompleted && Task.CurrentId != taskToWait.Id)
                {
                    taskToWait.Wait(TimeSpan.FromSeconds(3));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or AggregateException or TimeoutException)
            {
                // Normal shutdown
            }
            finally
            {
                ctsToCancel.Dispose();
            }
        }
    }

    public bool IsProfileDue(BackupProfile profile, DateTime nowUtc)
    {
        if (profile == null || !profile.IsEnabled || profile.IntervalMinutes <= 0 || !profile.IsValid)
        {
            return false;
        }

        // After a failure the retry delay decides, unless the user has since changed the profile
        if (profile.FailureCount > 0 && profile.LastFailureUtc.HasValue)
        {
            return profile.FailedSettings != profile.SettingsFingerprint() ||
                nowUtc - profile.LastFailureUtc.Value >= RetryDelay(profile.FailureCount);
        }

        if (!profile.LastRunUtc.HasValue)
        {
            return true;
        }

        return (nowUtc - profile.LastRunUtc.Value).TotalMinutes >= profile.IntervalMinutes;
    }

    /// <summary>1, 2, 4, 8, 16 and 32 minutes after consecutive failures, then every hour.</summary>
    public static TimeSpan RetryDelay(int failureCount) =>
        TimeSpan.FromMinutes(failureCount > 6 ? 60 : 1 << Math.Max(failureCount - 1, 0));

    private async Task ExecuteTimerLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TickInterval);

        try
        {
            while (!cancellationToken.IsCancellationRequested && await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                IEnumerable<BackupProfile>? currentProfiles;
                lock (_syncLock)
                {
                    currentProfiles = _profileProvider?.Invoke()?.ToList();
                }

                if (currentProfiles == null)
                    continue;

                DateTime now = DateTime.UtcNow;
                foreach (var profile in currentProfiles)
                {
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    if (IsProfileDue(profile, now))
                    {
                        var args = new ProfileDueEventArgs(profile);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                ProfileDue?.Invoke(this, args);
                            }
                            catch
                            {
                                // Handler errors should not terminate the scheduler loop
                            }
                        });
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean cancellation
        }
        finally
        {
            lock (_syncLock)
            {
                IsRunning = false;
            }
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Stop();
            _disposed = true;
        }
    }
}
