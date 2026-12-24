using System;
using System.IO;
using System.Text;
using System.Threading;

namespace QuickBackup.Services;

/// <summary>
/// Plain text log shared by the user interface and the background modes. Writing never throws:
/// a full disk or a locked file must not stop a backup.
/// </summary>
public sealed class BackupLog
{
    private const long MaxBytes = 1024 * 1024;

    private readonly object _syncLock = new();
    private readonly bool _echo;

    public string FilePath { get; }

    /// <param name="filePath">Defaults to logs/quickbackup.log in the user's local data folder.</param>
    /// <param name="echo">Also write each line to standard error, which systemd stores in the journal.</param>
    public BackupLog(string? filePath = null, bool echo = false)
    {
        FilePath = filePath ?? Path.Combine(AppPaths.LocalData, "logs", "quickbackup.log");
        _echo = echo;
    }

    public void Info(string message) => Write("INFO ", message);

    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message.ReplaceLineEndings(" ")}";

        lock (_syncLock)
        {
            try
            {
                if (_echo)
                {
                    Console.Error.WriteLine(line);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);

                // Another process may be writing or rotating; wait for it briefly
                using var gate = OpenGate();

                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes)
                {
                    File.Move(FilePath, FilePath + ".1", overwrite: true);
                }

                using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write(Encoding.UTF8.GetBytes(line + Environment.NewLine));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The line is lost
            }
        }
    }

    private FileStream OpenGate()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(10);
            }
        }
    }
}
