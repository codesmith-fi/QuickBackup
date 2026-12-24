using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Service contract for atomic persistence of application profiles and configuration.
/// </summary>
public interface IProfileStorageService
{
    string StorageFilePath { get; }

    Task<AppConfiguration> LoadAsync(string? path = null, CancellationToken cancellationToken = default);
    Task SaveAsync(AppConfiguration config, string? path = null, CancellationToken cancellationToken = default);

    AppConfiguration Load(string? path = null);
    void Save(AppConfiguration config, string? path = null);

    Task SaveRunStateAsync(BackupProfile profile, CancellationToken cancellationToken = default);
    void LoadRunState(BackupProfile profile);
    void DeleteRunState(string profileId);
}
