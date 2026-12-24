using System;
using System.IO;
using System.Linq;

namespace QuickBackup.Services;

/// <summary>
/// Inter-process locks backed by files held open exclusively. The operating system releases a lock when its
/// process ends, so a crash never leaves one behind. The files are never deleted: removing a lock file would
/// let two processes lock two different files with the same name.
/// </summary>
public sealed class ProfileLocks
{
    private const string ServiceLockName = "daemon";

    private readonly string _directory;

    /// <param name="directory">
    /// Folder for the lock files; it must be on a local disk. Defaults to the user's local data folder.
    /// </param>
    public ProfileLocks(string? directory = null)
    {
        _directory = directory ?? Path.Combine(AppPaths.LocalData, "locks");
    }

    /// <summary>Returns null when another holder has the profile.</summary>
    public IDisposable? TryAcquireProfile(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        string name = new string(profileId.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        return TryAcquire("profile-" + name);
    }

    /// <summary>Held by the daemon for as long as it runs.</summary>
    public IDisposable? TryAcquireService() => TryAcquire(ServiceLockName);

    public bool IsServiceRunning()
    {
        using var probe = TryAcquireService();
        return probe == null;
    }

    // A stop request for the daemon, for where it cannot be signalled (Windows)
    private string StopRequestPath => Path.Combine(_directory, ServiceLockName + ".stop");

    public void RequestServiceStop()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(StopRequestPath, "");
    }

    public bool IsServiceStopRequested() => File.Exists(StopRequestPath);

    public void ClearServiceStopRequest()
    {
        if (File.Exists(StopRequestPath))
        {
            File.Delete(StopRequestPath);
        }
    }

    private IDisposable? TryAcquire(string name)
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, name + ".lock");

        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(path))
        {
            return null;
        }
    }
}
