using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Atomic persistence of profile settings (profiles.json) and per-profile run state (state/&lt;id&gt;.json)
/// in the user's configuration folder. Settings and run state are kept apart so that recording a
/// backup run never rewrites the user's settings.
/// </summary>
public sealed class ProfileStorageService : IProfileStorageService
{
    private const string SettingsFileName = "profiles.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    // Same as JsonOptions, but leaves run state out when writing. Reading still accepts it,
    // which is what lets the old combined file be migrated.
    private static readonly JsonSerializerOptions SettingsWriteOptions = new(JsonOptions)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitRunState } }
    };

    private sealed class RunState
    {
        public DateTime? LastRunUtc { get; set; }
        public Dictionary<string, FileMetadata>? LastSnapshot { get; set; }
        public int FailureCount { get; set; }
        public DateTime? LastFailureUtc { get; set; }
        public string? FailedSettings { get; set; }
        public string? BackupDestination { get; set; }
    }

    private readonly SemaphoreSlim _fileLock = new(1, 1);
    private readonly string? _legacyFilePath;

    public string StorageFilePath { get; }

    /// <param name="storageFilePath">Settings file; defaults to the user's configuration folder.</param>
    /// <param name="legacyFilePath">
    /// Old combined file to migrate from. Defaults to profiles.json next to the executable
    /// when the default location is used, and to none otherwise.
    /// </param>
    public ProfileStorageService(string? storageFilePath = null, string? legacyFilePath = null)
    {
        bool useDefaultLocation = string.IsNullOrWhiteSpace(storageFilePath);

        StorageFilePath = useDefaultLocation
            ? Path.Combine(GetDefaultDirectory(), SettingsFileName)
            : Path.GetFullPath(storageFilePath!);

        if (!string.IsNullOrWhiteSpace(legacyFilePath))
        {
            _legacyFilePath = Path.GetFullPath(legacyFilePath);
        }
        else if (useDefaultLocation)
        {
            _legacyFilePath = Path.Combine(AppContext.BaseDirectory, SettingsFileName);
        }
    }

    /// <summary>
    /// %APPDATA%\QuickBackup on Windows, $XDG_CONFIG_HOME/QuickBackup (~/.config) on Linux.
    /// </summary>
    public static string GetDefaultDirectory()
    {
        string root = Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        if (string.IsNullOrEmpty(root))
        {
            throw new InvalidOperationException("The user's configuration folder could not be determined.");
        }

        return Path.Combine(root, "QuickBackup");
    }

    public Task<AppConfiguration> LoadAsync(string? path = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Load(path), cancellationToken);

    public Task SaveAsync(AppConfiguration config, string? path = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Save(config, path), cancellationToken);

    public Task SaveRunStateAsync(BackupProfile profile, CancellationToken cancellationToken = default)
        => Task.Run(() => SaveRunState(profile), cancellationToken);

    public AppConfiguration Load(string? path = null)
    {
        string targetPath = ResolvePath(path);

        _fileLock.Wait();
        try
        {
            if (PathsEqual(targetPath, StorageFilePath))
            {
                MigrateLegacyFile();
            }

            var config = ReadJson<AppConfiguration>(targetPath) ?? new AppConfiguration();

            foreach (var profile in config.Profiles)
            {
                ApplyRunState(targetPath, profile);
            }

            return config;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    /// <summary>
    /// Writes profile settings only. Run state is written by <see cref="SaveRunStateAsync"/>.
    /// </summary>
    public void Save(AppConfiguration config, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        string targetPath = ResolvePath(path);

        _fileLock.Wait();
        try
        {
            WriteJson(targetPath, config, SettingsWriteOptions);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    /// <summary>Replaces the profile's run state with what is on disk, which another process may have written.</summary>
    public void LoadRunState(BackupProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        _fileLock.Wait();
        try
        {
            ApplyRunState(StorageFilePath, profile);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public void DeleteRunState(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        _fileLock.Wait();
        try
        {
            SafeDeleteFile(GetRunStatePath(StorageFilePath, profileId));
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private void SaveRunState(BackupProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        _fileLock.Wait();
        try
        {
            WriteRunState(StorageFilePath, profile);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private void MigrateLegacyFile()
    {
        if (_legacyFilePath == null ||
            PathsEqual(_legacyFilePath, StorageFilePath) ||
            File.Exists(StorageFilePath) ||
            !File.Exists(_legacyFilePath))
        {
            return;
        }

        var legacy = ReadJson<AppConfiguration>(_legacyFilePath);
        if (legacy == null)
        {
            return;
        }

        // The settings file is written last: its existence marks the migration as done.
        foreach (var profile in legacy.Profiles)
        {
            WriteRunState(StorageFilePath, profile);
        }

        WriteJson(StorageFilePath, legacy, SettingsWriteOptions);

        try
        {
            File.Move(_legacyFilePath, _legacyFilePath + ".migrated", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The program folder may be read-only. The old file is then left as it is.
        }
    }

    private static void ApplyRunState(string settingsPath, BackupProfile profile)
    {
        string statePath = GetRunStatePath(settingsPath, profile.Id);

        if (!File.Exists(statePath))
        {
            // Run state found inside the settings file would be dropped by the next save.
            if (profile.LastRunUtc.HasValue || profile.LastSnapshot.Count > 0)
            {
                WriteRunState(settingsPath, profile);
            }

            return;
        }

        RunState? state;
        try
        {
            state = ReadJson<RunState>(statePath);
        }
        catch (JsonException)
        {
            // A damaged state file only costs one extra full backup.
            state = null;
        }

        profile.LastRunUtc = state?.LastRunUtc;
        profile.LastSnapshot = state?.LastSnapshot ?? new Dictionary<string, FileMetadata>();
        profile.FailureCount = state?.FailureCount ?? 0;
        profile.LastFailureUtc = state?.LastFailureUtc;
        profile.FailedSettings = state?.FailedSettings;
        profile.BackupDestination = state?.BackupDestination;
    }

    private static void WriteRunState(string settingsPath, BackupProfile profile)
    {
        var state = new RunState
        {
            LastRunUtc = profile.LastRunUtc,
            LastSnapshot = profile.LastSnapshot,
            FailureCount = profile.FailureCount,
            LastFailureUtc = profile.LastFailureUtc,
            FailedSettings = profile.FailedSettings,
            BackupDestination = profile.BackupDestination
        };
        WriteJson(GetRunStatePath(settingsPath, profile.Id), state, JsonOptions);
    }

    private static string GetRunStatePath(string settingsPath, string profileId)
    {
        // Ids are GUIDs, but the settings file can be edited by hand.
        string fileName = new string(profileId.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        return Path.Combine(Path.GetDirectoryName(settingsPath) ?? string.Empty, "state", fileName + ".json");
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return stream.Length == 0 ? null : JsonSerializer.Deserialize<T>(stream, JsonOptions);
    }

    private static void WriteJson<T>(string path, T value, JsonSerializerOptions options)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, options);
                stream.Flush(flushToDisk: true);
            }

            // Atomic replace on both Windows and Linux
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            SafeDeleteFile(tempPath);
            throw;
        }
    }

    private static void OmitRunState(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Type != typeof(BackupProfile))
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (property.Name is nameof(BackupProfile.LastRunUtc) or nameof(BackupProfile.LastSnapshot)
                or nameof(BackupProfile.FailureCount) or nameof(BackupProfile.LastFailureUtc)
                or nameof(BackupProfile.FailedSettings) or nameof(BackupProfile.BackupDestination))
            {
                property.ShouldSerialize = static (_, _) => false;
            }
        }
    }

    private static bool PathsEqual(string left, string right) => string.Equals(
        left,
        right,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private string ResolvePath(string? path)
    {
        return !string.IsNullOrWhiteSpace(path)
            ? Path.GetFullPath(path)
            : StorageFilePath;
    }

    private static void SafeDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore failure during cleanup
        }
    }
}
