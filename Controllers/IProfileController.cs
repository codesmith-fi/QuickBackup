using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Controllers;

public sealed class ProfileValidationResult
{
    public bool IsValid => Errors.Count == 0;
    public IReadOnlyList<string> Errors { get; }

    public ProfileValidationResult(IEnumerable<string> errors)
    {
        Errors = new List<string>(errors);
    }

    public static ProfileValidationResult Success() => new(Array.Empty<string>());
    public static ProfileValidationResult Failure(params string[] errors) => new(errors);
}

/// <summary>
/// Controller contract for profile CRUD operations, validation, and JSON persistence.
/// </summary>
public interface IProfileController
{
    IReadOnlyList<BackupProfile> Profiles { get; }

    event EventHandler<BackupProfile>? ProfileAdded;
    event EventHandler<BackupProfile>? ProfileUpdated;
    event EventHandler<string>? ProfileDeleted;
    event EventHandler? ConfigurationChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);
    ProfileValidationResult ValidateProfile(BackupProfile profile);

    Task<BackupProfile> CreateProfileAsync(
        string name,
        string destinationPath,
        int intervalMinutes,
        IEnumerable<string> sourcePaths,
        bool isEnabled = true,
        int maxSnapshots = BackupProfile.DefaultSnapshotLimit,
        CancellationToken cancellationToken = default);

    Task UpdateProfileAsync(BackupProfile profile, CancellationToken cancellationToken = default);
    /// <summary>Persists the outcome of a backup run without rewriting profile settings.</summary>
    /// <summary>Re-reads the profile's run state, which another process may have written.</summary>
    void RefreshRunState(BackupProfile profile);

    Task UpdateRunStateAsync(BackupProfile profile, CancellationToken cancellationToken = default);
    Task<bool> DeleteProfileAsync(string profileId, CancellationToken cancellationToken = default);

    BackupProfile? GetProfileById(string profileId);
    BackupProfile? GetProfileByName(string name);
}
