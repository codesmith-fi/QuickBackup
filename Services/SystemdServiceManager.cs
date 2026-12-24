using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QuickBackup.Services;

public sealed record CommandResult(int ExitCode, string Output, string Error);

/// <summary>The background service as a systemd user unit, controlled with systemctl --user.</summary>
public sealed class SystemdServiceManager : IServiceManager
{
    public const string UnitName = "quickbackup.service";

    // The service gets the user manager's environment, not ours. These decide where the daemon finds
    // the profiles and locks, and the .NET runtime, so they must match what the user interface uses.
    private static readonly string[] PassedVariables = { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "DOTNET_ROOT" };

    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<CommandResult>> _systemctl;
    private readonly string? _unitDirectory;

    /// <param name="systemctl">Runs systemctl --user with the given arguments.</param>
    /// <param name="unitDirectory">Defaults to the folder the user manager reads units from.</param>
    public SystemdServiceManager(
        Func<IReadOnlyList<string>, CancellationToken, Task<CommandResult>>? systemctl = null,
        string? unitDirectory = null)
    {
        _systemctl = systemctl ?? RunSystemctlAsync;
        _unitDirectory = unitDirectory;
    }

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            string path = await GetUnitPathAsync(cancellationToken).ConfigureAwait(false);
            if (!File.Exists(path))
            {
                return new ServiceStatus(ServiceState.NotInstalled);
            }

            string output = await RunAsync(cancellationToken, "show", UnitName, "--property=ActiveState,SubState,Result").ConfigureAwait(false);
            var values = ParseProperties(output);
            values.TryGetValue("ActiveState", out var active);
            values.TryGetValue("SubState", out var sub);
            values.TryGetValue("Result", out var result);

            return active switch
            {
                // Between restarts after a crash or a failed start
                "activating" when sub == "auto-restart" => new ServiceStatus(ServiceState.Failed, result),
                "active" or "activating" or "reloading" or "deactivating" => new ServiceStatus(ServiceState.Running),
                "failed" => new ServiceStatus(ServiceState.Failed, result),
                _ => new ServiceStatus(ServiceState.Stopped)
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new ServiceStatus(ServiceState.Unavailable, ex.Message);
        }
    }

    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        string path = await GetUnitPathAsync(cancellationToken).ConfigureAwait(false);
        var environment = PassedVariables
            .Select(name => (name, value: Environment.GetEnvironmentVariable(name)))
            .Where(v => !string.IsNullOrEmpty(v.value))
            .ToDictionary(v => v.name, v => v.value!);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, BuildUnit(CurrentCommand(), environment), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);

        await RunAsync(cancellationToken, "daemon-reload").ConfigureAwait(false);
        await RunAsync(cancellationToken, "enable", UnitName).ConfigureAwait(false);
        // restart, not start, so that reinstalling over a running service takes the new unit into use
        await RunAsync(cancellationToken, "restart", UnitName).ConfigureAwait(false);
    }

    public async Task UninstallAsync(CancellationToken cancellationToken = default)
    {
        string path = await GetUnitPathAsync(cancellationToken).ConfigureAwait(false);
        if (!File.Exists(path))
        {
            return;
        }

        await RunAsync(cancellationToken, "disable", "--now", UnitName).ConfigureAwait(false);
        File.Delete(path);
        await RunAsync(cancellationToken, "daemon-reload").ConfigureAwait(false);

        // Forgets an earlier failure; fails harmlessly when there is nothing to forget
        await _systemctl(new[] { "reset-failed", UnitName }, cancellationToken).ConfigureAwait(false);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(cancellationToken, "start", UnitName).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(cancellationToken, "stop", UnitName).ConfigureAwait(false);
    }

    /// <summary>The unit file for a daemon started with the given program and arguments.</summary>
    public static string BuildUnit(IReadOnlyList<string> command, IReadOnlyDictionary<string, string> environment)
    {
        var unit = new StringBuilder()
            .Append("# Written by QuickBackup. Uninstall the service from the application.\n")
            .Append("[Unit]\nDescription=QuickBackup scheduled backups\n\n")
            .Append("[Service]\nType=exec\n");

        foreach (var (name, value) in environment)
        {
            unit.Append("Environment=").Append(Quote($"{name}={value}")).Append('\n');
        }

        // The ':' stops systemd from expanding $ in the paths
        unit.Append("ExecStart=:").Append(string.Join(' ', command.Select(Quote))).Append('\n')
            .Append("Restart=on-failure\nRestartSec=60\n\n")
            .Append("[Install]\nWantedBy=default.target\n");

        return unit.ToString();
    }

    private static string Quote(string value)
    {
        if (value.Any(char.IsControl))
        {
            throw new InvalidOperationException("A path with control characters cannot be used in a service.");
        }

        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%") + "\"";
    }

    private static string[] CurrentCommand()
    {
        string program = Environment.ProcessPath
            ?? throw new InvalidOperationException("The location of the QuickBackup program could not be determined.");

        // Started as "dotnet QuickBackup.dll": the service needs the library too
        if (Path.GetFileNameWithoutExtension(program) == "dotnet")
        {
            string library = Path.Combine(AppContext.BaseDirectory, Assembly.GetExecutingAssembly().GetName().Name + ".dll");
            return new[] { program, library, "--daemon" };
        }

        return new[] { program, "--daemon" };
    }

    private async Task<string> GetUnitPathAsync(CancellationToken cancellationToken)
    {
        string? directory = _unitDirectory;
        if (directory == null)
        {
            // Ask the manager: our own XDG_CONFIG_HOME may differ from the one it reads units from
            var environment = ParseProperties(await RunAsync(cancellationToken, "show-environment").ConfigureAwait(false));
            string config = environment.TryGetValue("XDG_CONFIG_HOME", out var value) && value.Length > 0
                ? value
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            directory = Path.Combine(config, "systemd", "user");
        }

        return Path.Combine(directory, UnitName);
    }

    private static Dictionary<string, string> ParseProperties(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1].Trim());

    private async Task<string> RunAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        var result = await _systemctl(arguments, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string error = result.Error.Trim();
            throw new InvalidOperationException(error.Length > 0 ? error : $"systemctl {arguments[0]} failed ({result.ExitCode}).");
        }

        return result.Output;
    }

    private static async Task<CommandResult> RunSystemctlAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("systemctl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("--user");
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("systemctl could not be started.");

            // Stopping waits for the daemon to cancel its backups, which systemd allows 90 seconds
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));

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
                throw new InvalidOperationException("systemctl did not answer.");
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"systemd is not available: {ex.Message}");
        }
    }
}
