using System.Reflection;

namespace QuickBackup.Models;

public static class AppInfo
{
    /// <summary>The version given to the build, as typed ("1.30" stays "1.30").</summary>
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
}
