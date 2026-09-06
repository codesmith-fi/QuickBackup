using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Provides thread-safe, atomic read and write operations for profiles.json using System.Text.Json.
/// </summary>
public sealed class ProfileStorageService : IProfileStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _fileLock = new(1, 1);
    public string StorageFilePath { get; }

    public ProfileStorageService(string? storageFilePath = null)
    {
        StorageFilePath = !string.IsNullOrWhiteSpace(storageFilePath)
            ? Path.GetFullPath(storageFilePath)
            : Path.Combine(AppContext.BaseDirectory, "profiles.json");
    }

    public async Task<AppConfiguration> LoadAsync(string? path = null, CancellationToken cancellationToken = default)
    {
        string targetPath = ResolvePath(path);

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(targetPath))
            {
                return new AppConfiguration();
            }

            await using var stream = new FileStream(
                targetPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);

            if (stream.Length == 0)
            {
                return new AppConfiguration();
            }

            var config = await JsonSerializer.DeserializeAsync<AppConfiguration>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            return config ?? new AppConfiguration();
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task SaveAsync(AppConfiguration config, string? path = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        string targetPath = ResolvePath(path);
        string directory = Path.GetDirectoryName(targetPath) ?? string.Empty;

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, config, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            // Atomic replace on both Windows and Linux
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            SafeDeleteFile(tempPath);
            throw;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public AppConfiguration Load(string? path = null)
    {
        string targetPath = ResolvePath(path);

        _fileLock.Wait();
        try
        {
            if (!File.Exists(targetPath))
            {
                return new AppConfiguration();
            }

            using var stream = new FileStream(
                targetPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            if (stream.Length == 0)
            {
                return new AppConfiguration();
            }

            var config = JsonSerializer.Deserialize<AppConfiguration>(stream, JsonOptions);
            return config ?? new AppConfiguration();
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public void Save(AppConfiguration config, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        string targetPath = ResolvePath(path);
        string directory = Path.GetDirectoryName(targetPath) ?? string.Empty;

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        _fileLock.Wait();
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                JsonSerializer.Serialize(stream, config, JsonOptions);
                stream.Flush();
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            SafeDeleteFile(tempPath);
            throw;
        }
        finally
        {
            _fileLock.Release();
        }
    }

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
