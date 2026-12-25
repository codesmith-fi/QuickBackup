using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;
using QuickBackup.Services;

namespace QuickBackup.Controllers;

/// <summary>
/// Orchestrates profile CRUD operations, input validation, and persistence via IProfileStorageService.
/// </summary>
public sealed class ProfileController : IProfileController
{
    private readonly IProfileStorageService _storageService;
    private readonly object _syncLock = new();
    private AppConfiguration _config = new();

    public IReadOnlyList<BackupProfile> Profiles
    {
        get
        {
            lock (_syncLock)
            {
                return _config.Profiles.ToList();
            }
        }
    }

    public event EventHandler<BackupProfile>? ProfileAdded;
    public event EventHandler<BackupProfile>? ProfileUpdated;
    public event EventHandler<string>? ProfileDeleted;
    public event EventHandler? ConfigurationChanged;

    public ProfileController(IProfileStorageService storageService)
    {
        _storageService = storageService ?? throw new ArgumentNullException(nameof(storageService));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var loaded = await _storageService.LoadAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        lock (_syncLock)
        {
            _config = loaded;
        }

        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    public ProfileValidationResult ValidateProfile(BackupProfile profile)
    {
        var errors = new List<string>();

        if (profile == null)
        {
            return ProfileValidationResult.Failure("Profile cannot be null.");
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            errors.Add("Profile name cannot be empty.");
        }
        else
        {
            lock (_syncLock)
            {
                bool nameExists = _config.Profiles.Any(p =>
                    !string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.Name.Trim(), profile.Name.Trim(), StringComparison.OrdinalIgnoreCase));

                if (nameExists)
                {
                    errors.Add($"A profile named '{profile.Name}' already exists.");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(profile.DestinationPath))
        {
            errors.Add("Destination path cannot be empty.");
        }
        else
        {
            char[] invalidPathChars = Path.GetInvalidPathChars();
            if (profile.DestinationPath.IndexOfAny(invalidPathChars) >= 0)
            {
                errors.Add("Destination path contains invalid characters.");
            }
        }

        if (profile.IntervalMinutes < 1)
        {
            errors.Add("Backup interval must be at least 1 minute.");
        }

        if (profile.SourcePaths == null || profile.SourcePaths.Count == 0)
        {
            errors.Add("At least one source item (file or directory) must be configured.");
        }
        else
        {
            char[] invalidPathChars = Path.GetInvalidPathChars();
            for (int i = 0; i < profile.SourcePaths.Count; i++)
            {
                string source = profile.SourcePaths[i];
                if (string.IsNullOrWhiteSpace(source))
                {
                    errors.Add($"Source item #{i + 1} path cannot be empty.");
                }
                else if (source.IndexOfAny(invalidPathChars) >= 0)
                {
                    errors.Add($"Source item #{i + 1} contains invalid path characters.");
                }
            }
        }

        return new ProfileValidationResult(errors);
    }

    public async Task<BackupProfile> CreateProfileAsync(
        string name,
        string destinationPath,
        int intervalMinutes,
        IEnumerable<string> sourcePaths,
        bool isEnabled = true,
        int maxSnapshots = BackupProfile.DefaultSnapshotLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);

        var profile = new BackupProfile
        {
            Name = name?.Trim() ?? string.Empty,
            DestinationPath = destinationPath?.Trim() ?? string.Empty,
            IntervalMinutes = intervalMinutes,
            SourcePaths = sourcePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList(),
            IsEnabled = isEnabled,
            MaxSnapshots = maxSnapshots
        };

        var validation = ValidateProfile(profile);
        if (!validation.IsValid)
        {
            throw new ArgumentException($"Invalid profile configuration: {string.Join("; ", validation.Errors)}");
        }

        AppConfiguration configToSave;
        lock (_syncLock)
        {
            _config.Profiles.Add(profile);
            configToSave = _config;
        }

        await _storageService.SaveAsync(configToSave, cancellationToken: cancellationToken).ConfigureAwait(false);

        ProfileAdded?.Invoke(this, profile);
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);

        return profile;
    }

    public async Task UpdateProfileAsync(BackupProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var validation = ValidateProfile(profile);
        if (!validation.IsValid)
        {
            throw new ArgumentException($"Invalid profile configuration: {string.Join("; ", validation.Errors)}");
        }

        AppConfiguration configToSave;
        lock (_syncLock)
        {
            int index = _config.Profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                throw new KeyNotFoundException($"Profile with ID '{profile.Id}' was not found.");
            }

            _config.Profiles[index] = profile;
            configToSave = _config;
        }

        await _storageService.SaveAsync(configToSave, cancellationToken: cancellationToken).ConfigureAwait(false);

        ProfileUpdated?.Invoke(this, profile);
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshRunState(BackupProfile profile) => _storageService.LoadRunState(profile);

    public async Task UpdateRunStateAsync(BackupProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        BackupProfile? current = GetProfileById(profile.Id);
        if (current == null)
        {
            // Deleted while the backup was running
            return;
        }

        current.LastRunUtc = profile.LastRunUtc;
        current.LastSnapshot = profile.LastSnapshot;
        current.FailureCount = profile.FailureCount;
        current.LastFailureUtc = profile.LastFailureUtc;
        current.FailedSettings = profile.FailedSettings;
        current.BackupDestination = profile.BackupDestination;

        await _storageService.SaveRunStateAsync(current, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return false;
        }

        AppConfiguration configToSave;
        bool removed = false;

        lock (_syncLock)
        {
            int index = _config.Profiles.FindIndex(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                _config.Profiles.RemoveAt(index);
                removed = true;
            }
            configToSave = _config;
        }

        if (removed)
        {
            await _storageService.SaveAsync(configToSave, cancellationToken: cancellationToken).ConfigureAwait(false);
            _storageService.DeleteRunState(profileId);

            ProfileDeleted?.Invoke(this, profileId);
            ConfigurationChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public BackupProfile? GetProfileById(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return null;

        lock (_syncLock)
        {
            return _config.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public BackupProfile? GetProfileByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        lock (_syncLock)
        {
            return _config.Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }
}
