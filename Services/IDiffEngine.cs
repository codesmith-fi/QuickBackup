using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Result of comparing a current scan snapshot against a previous snapshot.
/// </summary>
public sealed class DiffResult
{
    public IReadOnlyList<string> AddedFiles { get; init; } = [];
    public IReadOnlyList<string> ModifiedFiles { get; init; } = [];
    public IReadOnlyList<string> RemovedFiles { get; init; } = [];
    public IReadOnlyList<string> UnchangedFiles { get; init; } = [];

    public bool HasChanges => AddedFiles.Count > 0 || ModifiedFiles.Count > 0 || RemovedFiles.Count > 0;
}

/// <summary>
/// Service contract for scanning source items and detecting file diffs.
/// </summary>
public interface IDiffEngine
{
    Dictionary<string, FileMetadata> ScanSources(IEnumerable<string> sourcePaths);
    Task<Dictionary<string, FileMetadata>> ScanSourcesAsync(IEnumerable<string> sourcePaths, CancellationToken cancellationToken = default);

    DiffResult ComputeDiff(IReadOnlyDictionary<string, FileMetadata>? previousSnapshot, IReadOnlyDictionary<string, FileMetadata> currentSnapshot);
    bool HasChanges(IReadOnlyDictionary<string, FileMetadata>? previousSnapshot, IReadOnlyDictionary<string, FileMetadata> currentSnapshot);
}
