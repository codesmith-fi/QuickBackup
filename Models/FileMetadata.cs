using System;
using System.IO;

namespace QuickBackup.Models;

/// <summary>
/// Lightweight record holding file path, size, and LastWriteTimeUtc for diff detection.
/// </summary>
public sealed class FileMetadata : IEquatable<FileMetadata>
{
    public string FilePath { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public DateTime LastWriteTimeUtc { get; set; }

    public FileMetadata()
    {
    }

    public FileMetadata(string filePath, long fileSize, DateTime lastWriteTimeUtc)
    {
        FilePath = filePath;
        FileSize = fileSize;
        LastWriteTimeUtc = lastWriteTimeUtc;
    }

    public static FileMetadata FromFileInfo(FileInfo fileInfo)
    {
        ArgumentNullException.ThrowIfNull(fileInfo);
        return new FileMetadata(fileInfo.FullName, fileInfo.Length, fileInfo.LastWriteTimeUtc);
    }

    public static FileMetadata FromPath(string fullPath)
    {
        return FromFileInfo(new FileInfo(fullPath));
    }

    public bool Equals(FileMetadata? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        bool pathEqual = OperatingSystem.IsWindows()
            ? string.Equals(FilePath, other.FilePath, StringComparison.OrdinalIgnoreCase)
            : string.Equals(FilePath, other.FilePath, StringComparison.Ordinal);

        return pathEqual
            && FileSize == other.FileSize
            && Math.Abs((LastWriteTimeUtc - other.LastWriteTimeUtc).TotalMilliseconds) < 10.0;
    }

    public override bool Equals(object? obj) => Equals(obj as FileMetadata);

    public override int GetHashCode()
    {
        var pathHash = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase.GetHashCode(FilePath)
            : StringComparer.Ordinal.GetHashCode(FilePath);

        return HashCode.Combine(pathHash, FileSize);
    }
}
