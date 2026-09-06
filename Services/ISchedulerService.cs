using System;
using System.Collections.Generic;
using System.Threading;
using QuickBackup.Models;

namespace QuickBackup.Services;

public sealed class ProfileDueEventArgs : EventArgs
{
    public BackupProfile Profile { get; }

    public ProfileDueEventArgs(BackupProfile profile)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
    }
}

/// <summary>
/// Service contract for periodic scheduling and interval dispatching for backup profiles.
/// </summary>
public interface ISchedulerService : IDisposable
{
    bool IsRunning { get; }
    TimeSpan TickInterval { get; set; }

    event EventHandler<ProfileDueEventArgs>? ProfileDue;

    void Start(Func<IEnumerable<BackupProfile>> profileProvider, CancellationToken cancellationToken = default);
    void Start(IEnumerable<BackupProfile> profiles, CancellationToken cancellationToken = default);
    void Stop();
    void UpdateProfiles(IEnumerable<BackupProfile> profiles);
    bool IsProfileDue(BackupProfile profile, DateTime nowUtc);
}
