using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace QuickBackup.Services;

/// <summary>
/// The background service as a Task Scheduler task of the current user, started at that user's logon and
/// controlled with schtasks.exe. Only exit codes of schtasks are read, because its output is localized;
/// whether the daemon runs is told by the lock it holds.
/// </summary>
public sealed class WindowsTaskServiceManager : IServiceManager
{
    private static readonly XNamespace Task_ = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<CommandResult>> _schtasks;
    private readonly ProfileLocks _locks;
    private readonly string _userId;
    private readonly TimeSpan _startTimeout;
    private readonly TimeSpan _stopTimeout;

    public string TaskName { get; }

    /// <param name="schtasks">Runs schtasks.exe with the given arguments.</param>
    /// <param name="userId">SID or DOMAIN\name of the user the task belongs to. Defaults to the current user.</param>
    public WindowsTaskServiceManager(
        Func<IReadOnlyList<string>, CancellationToken, Task<CommandResult>>? schtasks = null,
        ProfileLocks? locks = null,
        string? userId = null,
        TimeSpan? startTimeout = null,
        TimeSpan? stopTimeout = null)
    {
        _schtasks = schtasks ?? RunSchtasksAsync;
        _locks = locks ?? new ProfileLocks();
        _userId = userId ?? CurrentUserId();
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(30);
        _stopTimeout = stopTimeout ?? TimeSpan.FromSeconds(90);
        // The root folder of Task Scheduler is shared by all users of the machine
        TaskName = $"QuickBackup ({Environment.UserName})";
    }

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await IsInstalledAsync(cancellationToken).ConfigureAwait(false))
            {
                return new ServiceStatus(ServiceState.NotInstalled);
            }

            return new ServiceStatus(_locks.IsServiceRunning() ? ServiceState.Running : ServiceState.Stopped);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new ServiceStatus(ServiceState.Unavailable, ex.Message);
        }
    }

    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        // A daemon from an earlier installation would keep running the old program
        if (await IsInstalledAsync(cancellationToken).ConfigureAwait(false))
        {
            await StopAsync(cancellationToken).ConfigureAwait(false);
        }

        string path = Path.Combine(Path.GetTempPath(), $"quickbackup-task-{Guid.NewGuid():N}.xml");
        try
        {
            // schtasks reads UTF-16
            using (var writer = new StreamWriter(path, false, Encoding.Unicode))
            {
                BuildTask(ServiceCommand.Daemon(), _userId).Save(writer);
            }

            await RunAsync(cancellationToken, "/Create", "/TN", TaskName, "/XML", path, "/F").ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }

        await StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UninstallAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsInstalledAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await StopAsync(cancellationToken).ConfigureAwait(false);
        await RunAsync(cancellationToken, "/Delete", "/TN", TaskName, "/F").ConfigureAwait(false);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(cancellationToken, "/Run", "/TN", TaskName).ConfigureAwait(false);

        // /Run only queues the task, so wait until the daemon is really there
        if (!await WaitForDaemonAsync(running: true, _startTimeout, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The task was started, but the daemon did not come up. See the QuickBackup log.");
        }
    }

    /// <summary>
    /// Asks the daemon to stop, so that it can cancel its backups cleanly. Task Scheduler can only kill it,
    /// which is done when it does not answer.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (!_locks.IsServiceRunning())
        {
            return;
        }

        _locks.RequestServiceStop();
        try
        {
            if (await WaitForDaemonAsync(running: false, _stopTimeout, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await RunAsync(cancellationToken, "/End", "/TN", TaskName).ConfigureAwait(false);
            if (!await WaitForDaemonAsync(running: false, TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The daemon did not stop. It may have been started outside Task Scheduler.");
            }
        }
        finally
        {
            _locks.ClearServiceStopRequest();
        }
    }

    /// <summary>The task definition for a daemon started with the given program and arguments.</summary>
    public static XDocument BuildTask(IReadOnlyList<string> command, string userId)
    {
        static XElement E(string name, params object[] content) => new(Task_ + name, content);

        // Paths cannot contain quotes on Windows, so plain quoting is enough
        string arguments = string.Join(' ', command.Skip(1).Select(a => a.StartsWith('-') ? a : $"\"{a}\""));

        return new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            E("Task",
                new XAttribute("version", "1.2"),
                E("RegistrationInfo",
                    E("Description", "QuickBackup scheduled backups. Uninstall the task from the application.")),
                E("Triggers",
                    E("LogonTrigger", E("Enabled", "true"), E("UserId", userId))),
                E("Principals",
                    E("Principal",
                        new XAttribute("id", "Author"),
                        E("UserId", userId),
                        E("LogonType", "InteractiveToken"),
                        E("RunLevel", "LeastPrivilege"))),
                // The defaults would not start the task on
                // battery power, and would stop it after three days.
                E("Settings",
                    E("MultipleInstancesPolicy", "IgnoreNew"),
                    E("DisallowStartIfOnBatteries", "false"),
                    E("StopIfGoingOnBatteries", "false"),
                    E("AllowHardTerminate", "true"),
                    E("StartWhenAvailable", "true"),
                    E("AllowStartOnDemand", "true"),
                    E("Enabled", "true"),
                    E("ExecutionTimeLimit", "PT0S"),
                    E("RestartOnFailure", E("Interval", "PT1M"), E("Count", "3"))),
                E("Actions",
                    new XAttribute("Context", "Author"),
                    E("Exec",
                        E("Command", command[0]),
                        E("Arguments", arguments),
                        E("WorkingDirectory", Path.GetDirectoryName(command[0]) ?? "")))));
    }

    private async Task<bool> IsInstalledAsync(CancellationToken cancellationToken)
    {
        var result = await _schtasks(new[] { "/Query", "/TN", TaskName }, cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0;
    }

    private async Task<bool> WaitForDaemonAsync(bool running, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        while (_locks.IsServiceRunning() != running)
        {
            if (elapsed.Elapsed > timeout)
            {
                return false;
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private async Task RunAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        var result = await _schtasks(arguments, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string error = result.Error.Trim();
            throw new InvalidOperationException(error.Length > 0 ? error : $"schtasks {arguments[0]} failed ({result.ExitCode}).");
        }
    }

    private static string CurrentUserId()
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User != null)
            {
                return identity.User.Value;
            }
        }

        return $"{Environment.UserDomainName}\\{Environment.UserName}";
    }

    private static async Task<CommandResult> RunSchtasksAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // The status is polled, and a console window must not flash each time
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("schtasks could not be started.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return new CommandResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill();
                throw new InvalidOperationException("schtasks did not answer.");
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Task Scheduler is not available: {ex.Message}");
        }
    }
}
