using System.Threading;
using System.Threading.Tasks;

namespace QuickBackup.Services;

public enum ServiceState
{
    NotInstalled,
    Stopped,
    Running,
    Failed,
    /// <summary>The service manager itself cannot be reached.</summary>
    Unavailable
}

public sealed record ServiceStatus(ServiceState State, string? Detail = null);

/// <summary>
/// Installs and controls the background service (--daemon) for the current user, without administrator
/// rights. The actions throw InvalidOperationException, IOException or UnauthorizedAccessException on failure.
/// </summary>
public interface IServiceManager
{
    Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Installs the service, starts it and makes it start at every login.</summary>
    Task InstallAsync(CancellationToken cancellationToken = default);

    Task UninstallAsync(CancellationToken cancellationToken = default);

    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops the service until it is started again or the user next logs in.</summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}
