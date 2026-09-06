using System;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

public enum OverwriteDecision
{
    Yes,
    YesToAll,
    No,
    Cancel
}

public sealed class RestoreResult
{
    public int RestoredCount { get; init; }
    public int SkippedCount { get; init; }
    public bool IsCancelled { get; init; }
    public string? ErrorMessage { get; init; }
    public bool Success => !IsCancelled && string.IsNullOrEmpty(ErrorMessage);
}

public interface IRestoreService
{
    Task<RestoreResult> RestoreSnapshotAsync(
        string zipPath,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default);

    Task<RestoreResult> RestoreSnapshotAsync(
        string zipPath,
        string targetDirectory,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default);

    Task<RestoreResult> RestoreSnapshotAsync(
        string zipPath,
        BackupProfile profile,
        Func<string, Task<OverwriteDecision>> promptOverwriteCallback,
        CancellationToken cancellationToken = default);
}
