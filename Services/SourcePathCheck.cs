using System.Collections.Generic;
using System.IO;

namespace QuickBackup.Services;

/// <summary>
/// A configured source that is missing (for example on a drive that is not mounted) must stop the run.
/// Treating it as empty would record its files as deleted and produce an incomplete snapshot.
/// </summary>
internal static class SourcePathCheck
{
    public static void EnsureAllExist(IEnumerable<string> sourcePaths)
    {
        foreach (var path in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                throw new FileNotFoundException($"Source not found: {fullPath}", fullPath);
            }
        }
    }
}
