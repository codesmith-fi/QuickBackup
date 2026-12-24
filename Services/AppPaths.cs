using System;
using System.IO;

namespace QuickBackup.Services;

internal static class AppPaths
{
    /// <summary>
    /// %LOCALAPPDATA%\QuickBackup on Windows, $XDG_DATA_HOME/QuickBackup (~/.local/share) on Linux.
    /// Holds what belongs to this machine only: lock files and the log.
    /// </summary>
    public static string LocalData
    {
        get
        {
            string root = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);

            if (string.IsNullOrEmpty(root))
            {
                throw new InvalidOperationException("The user's local data folder could not be determined.");
            }

            return Path.Combine(root, "QuickBackup");
        }
    }
}
