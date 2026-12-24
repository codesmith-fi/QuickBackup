using System;
using System.IO;
using System.Linq;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// A destination that has been used before must still be there. Creating it again while its drive is not
/// mounted would write the backups to the system disk. A destination not used before is created freely.
/// </summary>
internal static class DestinationCheck
{
    private const string MarkerFileName = ".quickbackup-destination";

    public static void EnsureAvailable(BackupProfile profile)
    {
        // Run state from older versions does not say where the backups went, so only require the folder then
        bool known = profile.BackupDestination == profile.DestinationPath;
        bool used = known || (profile.BackupDestination == null && profile.LastSnapshot.Count > 0);
        if (!used)
            return;

        string path = Path.GetFullPath(profile.DestinationPath);

        // An unmounted drive can also leave its empty mount folder behind
        if (!Directory.Exists(path) || (known && !Directory.EnumerateFileSystemEntries(path).Any()))
        {
            throw new IOException(
                $"Destination folder is missing or empty: {path}. " +
                "Check that its drive is mounted. If you removed the backups on purpose, create the folder and put any file in it.");
        }
    }

    /// <summary>Keeps a used destination from looking empty after its snapshots are deleted.</summary>
    public static void Mark(string destinationPath)
    {
        try
        {
            string marker = Path.Combine(destinationPath, MarkerFileName);
            if (!File.Exists(marker))
            {
                File.WriteAllText(marker, "QuickBackup writes backups to this folder.\n");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The backup itself succeeded
        }
    }
}
