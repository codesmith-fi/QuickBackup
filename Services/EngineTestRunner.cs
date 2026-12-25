using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using QuickBackup.Controllers;
using QuickBackup.Models;

namespace QuickBackup.Services;

/// <summary>
/// Comprehensive verification test suite for QuickBackup Phase 1 & 2 engine, controllers, and models.
/// Executable directly without external test framework dependencies.
/// </summary>
public static class EngineTestRunner
{
    public static async Task<int> RunAllTestsAsync()
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("Running QuickBackup Verification Test Suite (Phases 1 & 2)");
        Console.WriteLine("==================================================");

        int passed = 0;
        int failed = 0;

        async Task RunTest(string testName, Func<Task> testFunc)
        {
            Console.Write($"[TEST] {testName} ... ");
            try
            {
                await testFunc();
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("PASSED");
                Console.ResetColor();
                passed++;
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"FAILED: {ex.Message}");
                Console.ResetColor();
                Console.WriteLine(ex.ToString());
                failed++;
            }
        }

        await RunTest("FileMetadata Equality and Serialization", TestFileMetadata);
        await RunTest("AppConfiguration and BackupProfile JSON Serialization", TestConfigurationSerialization);
        await RunTest("ProfileStorageService Atomic Save and Load", TestProfileStorageService);
        await RunTest("Settings and Run State Are Stored Separately", TestSettingsAndRunStateSeparation);
        await RunTest("Legacy profiles.json Migration", TestLegacyMigration);
        await RunTest("Missing Source Stops the Backup", TestMissingSourceStopsBackup);
        await RunTest("Emptied Source Folder Stops the Backup", TestEmptiedSourceStopsBackup);
        await RunTest("DiffEngine Snapshot Scanning and Change Detection", TestDiffEngine);
        await RunTest("ArchiveEngine Zip Creation and Structure Preservation", TestArchiveEngineCreation);
        await RunTest("ArchiveEngine Multiple Sources and Sanitization", TestArchiveEngineMultipleSourcesAndSanitization);
        await RunTest("ArchiveEngine Cancellation and Cleanup", TestArchiveEngineCancellation);
        await RunTest("ProfileController CRUD and Validation", TestProfileControllerCrudAndValidation);
        await RunTest("SchedulerService Periodic Trigger and Lifecycle", TestSchedulerServiceLifecycle);
        await RunTest("BackupController Orchestration, Zero-Write Idle, and Cancellation", TestBackupControllerOrchestration);
        await RunTest("Snapshot Inspection and Size Formatting", TestSnapshotInspectionAndFormatting);
        await RunTest("Snapshot Deletion Safety and Orchestration", TestSnapshotDeletion);
        await RunTest("Custom Snapshot Labels and Discovery", TestCustomSnapshotLabels);
        await RunTest("Snapshot Renaming and Label Updates", TestSnapshotRenaming);
        await RunTest("Snapshot Restore Service and Conflict Handling", TestSnapshotRestoreService);
        await RunTest("Snapshot Manifest and Multi-Root Restore", TestSnapshotManifestAndMultiRootRestore);

        await RunTest("Snapshot Limit Setting Is Clamped and Saved", TestSnapshotLimitSetting);
        await RunTest("Snapshot Limit Deletes Only the Profile's Oldest Archives", TestSnapshotPruning);
        await RunTest("Missing Destination Stops the Backup", TestMissingDestinationStopsBackup);
        await RunTest("Profile Lock Blocks Backup and Restore", TestProfileLock);
        await RunTest("Retry Delay Grows After Failures", TestRetryBackoff);
        await RunTest("Background Runner Picks Up Profile Changes and Logs", TestBackgroundRunner);
        await RunTest("Systemd Service Install, Status and Uninstall", TestSystemdServiceManager);
        await RunTest("Windows Task Install, Status and Uninstall", TestWindowsTaskServiceManager);

        Console.WriteLine("==================================================");
        Console.WriteLine($"Results: {passed} passed, {failed} failed.");
        Console.WriteLine("==================================================");

        return failed > 0 ? 1 : 0;
    }

    private static Task TestFileMetadata()
    {
        var meta1 = new FileMetadata("/path/to/file.txt", 1024, new DateTime(2026, 9, 6, 3, 0, 0, DateTimeKind.Utc));
        var meta2 = new FileMetadata("/path/to/file.txt", 1024, new DateTime(2026, 9, 6, 3, 0, 0, DateTimeKind.Utc));
        var meta3 = new FileMetadata("/path/to/file.txt", 2048, new DateTime(2026, 9, 6, 3, 0, 0, DateTimeKind.Utc));

        Assert(meta1.Equals(meta2), "meta1 should equal meta2");
        Assert(!meta1.Equals(meta3), "meta1 should not equal meta3 due to size difference");
        Assert(meta1.GetHashCode() == meta2.GetHashCode(), "Hash codes should match for equal instances");

        string json = JsonSerializer.Serialize(meta1);
        var deserialized = JsonSerializer.Deserialize<FileMetadata>(json);
        Assert(deserialized != null, "Deserialized metadata should not be null");
        Assert(meta1.Equals(deserialized), "Deserialized should equal original");

        return Task.CompletedTask;
    }

    private static Task TestConfigurationSerialization()
    {
        var config = new AppConfiguration();
        var profile = new BackupProfile
        {
            Name = "Game Saves",
            DestinationPath = "/backups/games",
            IntervalMinutes = 30,
            IsEnabled = true,
            SourcePaths = new List<string> { "/games/save1", "/games/save2" },
            LastRunUtc = DateTime.UtcNow
        };
        profile.LastSnapshot["/games/save1/slot1.sav"] = new FileMetadata("/games/save1/slot1.sav", 4096, DateTime.UtcNow);
        config.Profiles.Add(profile);

        var options = new JsonSerializerOptions { WriteIndented = true };
        string json = JsonSerializer.Serialize(config, options);

        Assert(json.Contains("Game Saves"), "Serialized JSON should contain profile name");
        Assert(json.Contains("/backups/games"), "Serialized JSON should contain destination path");

        var deserialized = JsonSerializer.Deserialize<AppConfiguration>(json, options);
        Assert(deserialized != null, "Deserialized config should not be null");
        Assert(deserialized.Profiles.Count == 1, "Should deserialize 1 profile");
        Assert(deserialized.Profiles[0].Name == "Game Saves", "Profile name should match");
        Assert(deserialized.Profiles[0].SourcePaths.Count == 2, "Source paths count should match");
        Assert(deserialized.Profiles[0].LastSnapshot.ContainsKey("/games/save1/slot1.sav"), "Snapshot key should be preserved");

        return Task.CompletedTask;
    }

    private static async Task TestProfileStorageService()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string storageFile = Path.Combine(tempDir, "profiles.json");
            var service = new ProfileStorageService(storageFile);

            // 1. Initial load from non-existent file returns default empty config
            var initialConfig = await service.LoadAsync();
            Assert(initialConfig != null, "Initial config must not be null");
            Assert(initialConfig.Profiles.Count == 0, "Initial config should have 0 profiles");

            // 2. Save a configuration atomically
            var configToSave = new AppConfiguration();
            configToSave.Profiles.Add(new BackupProfile
            {
                Name = "Work Docs",
                DestinationPath = Path.Combine(tempDir, "dest"),
                IntervalMinutes = 60,
                SourcePaths = new List<string> { Path.Combine(tempDir, "docs") }
            });

            await service.SaveAsync(configToSave);

            Assert(File.Exists(storageFile), "Saved storage file must exist on disk");

            // Verify no leftover .tmp files
            var tmpFiles = Directory.GetFiles(tempDir, "*.tmp");
            Assert(tmpFiles.Length == 0, "There should be no leftover .tmp files after atomic save");

            // 3. Load saved configuration
            var loadedConfig = await service.LoadAsync();
            Assert(loadedConfig.Profiles.Count == 1, "Loaded config should have 1 profile");
            Assert(loadedConfig.Profiles[0].Name == "Work Docs", "Profile name should match saved value");

            // 4. Test synchronous Load & Save methods
            configToSave.Profiles[0].Name = "Work Docs Updated";
            service.Save(configToSave);
            var reloadedSync = service.Load();
            Assert(reloadedSync.Profiles[0].Name == "Work Docs Updated", "Synchronous reload should reflect update");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestSettingsAndRunStateSeparation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_state_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string storageFile = Path.Combine(tempDir, "profiles.json");
            var controller = new ProfileController(new ProfileStorageService(storageFile));
            await controller.InitializeAsync();
            var profile = await controller.CreateProfileAsync("Split", tempDir, 15, new[] { tempDir });
            string settingsBefore = await File.ReadAllTextAsync(storageFile);

            // A second instance stands in for another process editing settings meanwhile
            var other = new ProfileController(new ProfileStorageService(storageFile));
            await other.InitializeAsync();
            var edited = other.GetProfileById(profile.Id)!;
            edited.IntervalMinutes = 99;
            await other.UpdateProfileAsync(edited);
            string settingsEdited = await File.ReadAllTextAsync(storageFile);

            profile.LastRunUtc = DateTime.UtcNow;
            profile.LastSnapshot = new Dictionary<string, FileMetadata> { ["/a"] = new FileMetadata("/a", 1, DateTime.UtcNow) };
            await controller.UpdateRunStateAsync(profile);

            Assert(await File.ReadAllTextAsync(storageFile) == settingsEdited, "Recording a run must not rewrite settings");
            Assert(!settingsBefore.Contains("LastSnapshot") && !settingsBefore.Contains("LastRunUtc"), "Settings must not hold run state");

            string stateFile = Path.Combine(tempDir, "state", profile.Id + ".json");
            var reloaded = (await new ProfileStorageService(storageFile).LoadAsync()).Profiles[0];
            Assert(reloaded.IntervalMinutes == 99, "The other instance's edit must survive");
            Assert(reloaded.LastRunUtc.HasValue && reloaded.LastSnapshot.ContainsKey("/a"), "Run state should be reloaded");

            await File.WriteAllTextAsync(stateFile, "{ damaged");
            var damaged = (await new ProfileStorageService(storageFile).LoadAsync()).Profiles[0];
            Assert(damaged.LastSnapshot.Count == 0, "A damaged state file should be treated as no state");

            await controller.DeleteProfileAsync(profile.Id);
            Assert(!File.Exists(stateFile), "Deleting a profile should delete its state");

            await controller.UpdateRunStateAsync(profile);
            Assert(!File.Exists(stateFile), "A run finishing after deletion must not recreate state");
            Assert(controller.Profiles.Count == 0, "A run finishing after deletion must not restore the profile");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestLegacyMigration()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_migrate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string legacyFile = Path.Combine(tempDir, "app", "profiles.json");
            string storageFile = Path.Combine(tempDir, "config", "profiles.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyFile)!);

            var old = new AppConfiguration();
            old.Profiles.Add(new BackupProfile
            {
                Name = "Old",
                DestinationPath = tempDir,
                SourcePaths = new List<string> { tempDir },
                LastRunUtc = DateTime.UtcNow,
                LastSnapshot = new Dictionary<string, FileMetadata> { ["/a"] = new FileMetadata("/a", 1, DateTime.UtcNow) }
            });
            await File.WriteAllTextAsync(legacyFile, JsonSerializer.Serialize(old));

            var migrated = await new ProfileStorageService(storageFile, legacyFile).LoadAsync();
            Assert(migrated.Profiles.Count == 1 && migrated.Profiles[0].Name == "Old", "Profile should be migrated");
            Assert(migrated.Profiles[0].LastSnapshot.ContainsKey("/a"), "Run state should be migrated");
            Assert(!File.Exists(legacyFile) && File.Exists(legacyFile + ".migrated"), "Old file should be kept as a renamed copy");
            Assert(!(await File.ReadAllTextAsync(storageFile)).Contains("LastSnapshot"), "New settings must not hold run state");

            // An old file reappearing must not override the new settings
            old.Profiles[0].Name = "Stale";
            await File.WriteAllTextAsync(legacyFile, JsonSerializer.Serialize(old));
            var again = await new ProfileStorageService(storageFile, legacyFile).LoadAsync();
            Assert(again.Profiles[0].Name == "Old", "Existing settings must win over an old file");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestMissingSourceStopsBackup()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_missing_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        string extraDir = Path.Combine(baseDir, "drive");
        string dstDir = Path.Combine(baseDir, "destination");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(extraDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), "a");
            await File.WriteAllTextAsync(Path.Combine(extraDir, "b.txt"), "b");

            var controller = new ProfileController(new ProfileStorageService(Path.Combine(baseDir, "profiles.json")));
            await controller.InitializeAsync();
            var profile = await controller.CreateProfileAsync("Missing", dstDir, 15, new[] { srcDir, extraDir });

            using var backup = new BackupController(controller, new DiffEngine(), new ArchiveEngine(), new SchedulerService(TimeSpan.FromSeconds(60)), TestLocks());
            Assert((await backup.TriggerBackupAsync(profile.Id)).Success, "Initial backup should succeed");
            DateTime? lastRun = profile.LastRunUtc;

            Directory.Delete(extraDir, recursive: true);
            var result = await backup.TriggerBackupAsync(profile.Id);

            Assert(!result.Success && result.ErrorMessage!.Contains(extraDir), "Missing source should fail the run and name the path");
            Assert(Directory.GetFiles(dstDir, "*.zip*").Length == 1, "No new archive or temp file should be written");
            Assert(profile.LastSnapshot.Count == 2 && profile.LastRunUtc == lastRun, "Run state must be unchanged");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestEmptiedSourceStopsBackup()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_emptied_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        // Shares a name prefix with the other source, so its files must not count for it
        string mountDir = Path.Combine(baseDir, "sourceMount");
        string dstDir = Path.Combine(baseDir, "destination");
        Directory.CreateDirectory(Path.Combine(mountDir, "sub"));
        Directory.CreateDirectory(srcDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), "a");
            string mountedFile = Path.Combine(mountDir, "sub", "b.txt");
            await File.WriteAllTextAsync(mountedFile, "b");

            var controller = new ProfileController(new ProfileStorageService(Path.Combine(baseDir, "profiles.json")));
            await controller.InitializeAsync();
            var profile = await controller.CreateProfileAsync("Emptied", dstDir, 15, new[] { mountDir + Path.DirectorySeparatorChar, srcDir });

            using var backup = new BackupController(controller, new DiffEngine(), new ArchiveEngine(), new SchedulerService(TimeSpan.FromSeconds(60)), TestLocks());
            Assert((await backup.TriggerBackupAsync(profile.Id)).Success, "Initial backup should succeed");

            // What an unmounted drive leaves behind: the folder, with nothing in it
            Directory.Delete(Path.Combine(mountDir, "sub"), recursive: true);
            var result = await backup.TriggerBackupAsync(profile.Id);

            Assert(!result.Success && result.ErrorMessage!.Contains(mountDir), "Emptied source should fail the run and name the folder");
            Assert(Directory.GetFiles(dstDir, "*.zip*").Length == 1, "No new archive should be written");
            Assert(profile.LastSnapshot.Count == 2, "Run state must be unchanged");

            await File.WriteAllTextAsync(Path.Combine(mountDir, "c.txt"), "c");
            Assert((await backup.TriggerBackupAsync(profile.Id)).HasChanges, "Backup should resume once the folder has files");

            // Removing the folder from the profile is the way to accept an intentional emptying
            File.Delete(Path.Combine(mountDir, "c.txt"));
            profile.SourcePaths = new List<string> { srcDir };
            await controller.UpdateProfileAsync(profile);
            var removed = await backup.TriggerBackupAsync(profile.Id);
            Assert(removed.Success && removed.HasChanges, "Backup should run after the source is removed");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestDiffEngine()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_diff_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string subDir = Path.Combine(tempDir, "subfolder");
            Directory.CreateDirectory(subDir);

            string file1 = Path.Combine(tempDir, "file1.txt");
            string file2 = Path.Combine(subDir, "file2.txt");

            await File.WriteAllTextAsync(file1, "Hello World 1");
            await File.WriteAllTextAsync(file2, "Hello World 2");

            var engine = new DiffEngine();

            // 1. Initial scan
            var snapshot1 = await engine.ScanSourcesAsync(new[] { tempDir });
            Assert(snapshot1.Count == 2, $"Expected 2 files in initial scan, got {snapshot1.Count}");

            var diff1 = engine.ComputeDiff(null, snapshot1);
            Assert(diff1.HasChanges, "Initial scan should detect changes (all added)");
            Assert(diff1.AddedFiles.Count == 2, "Expected 2 added files in initial diff");

            // 2. Scan again without changes
            var snapshot2 = engine.ScanSources(new[] { tempDir });
            var diff2 = engine.ComputeDiff(snapshot1, snapshot2);
            Assert(!diff2.HasChanges, "Diff without modifications should report NO changes");
            Assert(diff2.UnchangedFiles.Count == 2, "Expected 2 unchanged files");
            Assert(!engine.HasChanges(snapshot1, snapshot2), "HasChanges helper should return false");

            // 3. Modify an existing file
            await Task.Delay(50); // Ensure timestamp advances
            await File.WriteAllTextAsync(file1, "Modified content with longer text!");
            File.SetLastWriteTimeUtc(file1, DateTime.UtcNow);

            var snapshot3 = engine.ScanSources(new[] { tempDir });
            var diff3 = engine.ComputeDiff(snapshot1, snapshot3);
            Assert(diff3.HasChanges, "Modified file should trigger changes");
            Assert(diff3.ModifiedFiles.Count == 1, "Expected 1 modified file");
            Assert(diff3.UnchangedFiles.Count == 1, "Expected 1 unchanged file");

            // 4. Add a new file
            string file3 = Path.Combine(tempDir, "file3.txt");
            await File.WriteAllTextAsync(file3, "New file 3");

            var snapshot4 = engine.ScanSources(new[] { tempDir });
            var diff4 = engine.ComputeDiff(snapshot3, snapshot4);
            Assert(diff4.HasChanges, "Adding a file should trigger changes");
            Assert(diff4.AddedFiles.Count == 1, "Expected 1 added file");

            // 5. Remove a file
            File.Delete(file3);
            var snapshot5 = engine.ScanSources(new[] { tempDir });
            var diff5 = engine.ComputeDiff(snapshot4, snapshot5);
            Assert(diff5.HasChanges, "Deleting a file should trigger changes");
            Assert(diff5.RemovedFiles.Count == 1, "Expected 1 removed file");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestArchiveEngineCreation()
    {
        string sourceDir = Path.Combine(Path.GetTempPath(), "qb_test_archive_src_" + Guid.NewGuid().ToString("N"));
        string destDir = Path.Combine(Path.GetTempPath(), "qb_test_archive_dst_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(destDir);

        try
        {
            string subDir = Path.Combine(sourceDir, "sub");
            Directory.CreateDirectory(subDir);

            string file1 = Path.Combine(sourceDir, "root.txt");
            string file2 = Path.Combine(subDir, "nested.dat");

            await File.WriteAllTextAsync(file1, "Root file content");
            await File.WriteAllBytesAsync(file2, new byte[1024 * 50]); // 50 KB

            var progressReports = new List<BackupProgressInfo>();
            var progress = new Progress<BackupProgressInfo>(p => progressReports.Add(p));

            var engine = new ArchiveEngine();
            string zipPath = await engine.CreateArchiveAsync(
                destDir,
                "TestProfile",
                new[] { sourceDir },
                progress);

            Assert(File.Exists(zipPath), "Generated zip archive must exist");

            // Verify file name format: <ProfileName>_YYYY-MM-DD_HH-mm-ss.zip
            string zipName = Path.GetFileName(zipPath);
            Assert(Regex.IsMatch(zipName, @"^TestProfile_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}\.zip$"),
                $"Zip file name '{zipName}' does not match expected format '<ProfileName>_YYYY-MM-DD_HH-mm-ss.zip'");

            // Inspect zip archive entries and relative paths
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                Assert(archive.Entries.Count == 3, $"Expected 3 zip entries (including manifest), got {archive.Entries.Count}");

                var entryNames = archive.Entries.Select(e => e.FullName).ToList();
                Assert(entryNames.Contains(".manifest.json"), "Archive should contain '.manifest.json'");
                Assert(entryNames.Contains("src_0/root.txt"), "Archive should contain 'src_0/root.txt'");
                Assert(entryNames.Contains("src_0/sub/nested.dat"), "Archive should contain 'src_0/sub/nested.dat' with forward slash");

                // Verify entry content
                var rootEntry = archive.GetEntry("src_0/root.txt")!;
                using var reader = new StreamReader(rootEntry.Open());
                string rootContent = await reader.ReadToEndAsync();
                Assert(rootContent == "Root file content", "Extracted content must match original");
            }

            // Verify no leftover .tmp files
            var tmpFiles = Directory.GetFiles(destDir, "*.tmp");
            Assert(tmpFiles.Length == 0, "No .tmp files should be left in destination");
        }
        finally
        {
            SafeDeleteDirectory(sourceDir);
            SafeDeleteDirectory(destDir);
        }
    }

    private static async Task TestArchiveEngineMultipleSourcesAndSanitization()
    {
        string rootDir = Path.Combine(Path.GetTempPath(), "qb_test_multi_" + Guid.NewGuid().ToString("N"));
        string destDir = Path.Combine(Path.GetTempPath(), "qb_test_multi_dst_" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(rootDir);
        Directory.CreateDirectory(destDir);

        try
        {
            string dirA = Path.Combine(rootDir, "DirA");
            string dirB = Path.Combine(rootDir, "DirB");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);

            string fileA = Path.Combine(dirA, "fileA.txt");
            string fileB = Path.Combine(dirB, "fileB.txt");
            string standaloneFile = Path.Combine(rootDir, "standalone.txt");

            await File.WriteAllTextAsync(fileA, "Content A");
            await File.WriteAllTextAsync(fileB, "Content B");
            await File.WriteAllTextAsync(standaloneFile, "Standalone Content");

            var engine = new ArchiveEngine();
            string rawProfileName = "My:Special/Profile*Name?";
            string zipPath = await engine.CreateArchiveAsync(
                destDir,
                rawProfileName,
                new[] { dirA, dirB, standaloneFile });

            Assert(File.Exists(zipPath), "Archive with sanitized filename must exist");

            string zipName = Path.GetFileName(zipPath);
            Assert(!zipName.Contains(':') && !zipName.Contains('/') && !zipName.Contains('*') && !zipName.Contains('?'),
                "Zip filename should not contain invalid characters");
            Assert(zipName.EndsWith(".zip"), "Zip filename must end with .zip");

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                Assert(archive.Entries.Count == 4, $"Expected 4 entries in multi-source archive (including manifest), got {archive.Entries.Count}");

                var entryNames = archive.Entries.Select(e => e.FullName).ToList();
                Assert(entryNames.Contains(".manifest.json"), "Should contain '.manifest.json'");
                Assert(entryNames.Contains("src_0/fileA.txt"), "Should contain 'src_0/fileA.txt'");
                Assert(entryNames.Contains("src_1/fileB.txt"), "Should contain 'src_1/fileB.txt'");
                Assert(entryNames.Contains("src_2/standalone.txt"), "Should contain 'src_2/standalone.txt'");

                var standaloneEntry = archive.GetEntry("src_2/standalone.txt")!;
                using var reader = new StreamReader(standaloneEntry.Open());
                string text = await reader.ReadToEndAsync();
                Assert(text == "Standalone Content", "Standalone file content must match");
            }
        }
        finally
        {
            SafeDeleteDirectory(rootDir);
            SafeDeleteDirectory(destDir);
        }
    }

    private static async Task TestArchiveEngineCancellation()
    {
        string sourceDir = Path.Combine(Path.GetTempPath(), "qb_test_cancel_src_" + Guid.NewGuid().ToString("N"));
        string destDir = Path.Combine(Path.GetTempPath(), "qb_test_cancel_dst_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(destDir);

        try
        {
            // Create a reasonably large file so compression takes multiple buffers
            string bigFile = Path.Combine(sourceDir, "large.bin");
            byte[] data = new byte[1024 * 1024 * 10]; // 10 MB
            new Random(42).NextBytes(data);
            await File.WriteAllBytesAsync(bigFile, data);

            using var cts = new CancellationTokenSource();
            var engine = new ArchiveEngine();

            var progress = new Progress<BackupProgressInfo>(p =>
            {
                if (p.Percentage > 0)
                {
                    try
                    {
                        cts.Cancel(); // Cancel mid-flight
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            });

            bool threwCanceled = false;
            try
            {
                await engine.CreateArchiveAsync(
                    destDir,
                    "CancelProfile",
                    new[] { sourceDir },
                    progress,
                    cts.Token);
            }
            catch (OperationCanceledException)
            {
                threwCanceled = true;
            }

            Assert(threwCanceled, "ArchiveEngine should throw OperationCanceledException when cancelled");

            // Verify destination directory has NO files (temp file cleaned up, no final zip created)
            var remainingFiles = Directory.GetFiles(destDir);
            Assert(remainingFiles.Length == 0,
                $"Expected destination directory to be clean after cancellation, but found {remainingFiles.Length} files: {string.Join(", ", remainingFiles)}");
        }
        finally
        {
            SafeDeleteDirectory(sourceDir);
            SafeDeleteDirectory(destDir);
        }
    }

    private static async Task TestProfileControllerCrudAndValidation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_profile_ctrl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string storageFile = Path.Combine(tempDir, "profiles.json");
            var storage = new ProfileStorageService(storageFile);
            var controller = new ProfileController(storage);
            await controller.InitializeAsync();

            // 1. Test validation failures
            var emptyNameResult = controller.ValidateProfile(new BackupProfile { Name = "", DestinationPath = tempDir, SourcePaths = new List<string> { tempDir } });
            Assert(!emptyNameResult.IsValid, "Empty name should be invalid");

            var badIntervalResult = controller.ValidateProfile(new BackupProfile { Name = "Valid", DestinationPath = tempDir, IntervalMinutes = 0, SourcePaths = new List<string> { tempDir } });
            Assert(!badIntervalResult.IsValid, "Interval < 1 should be invalid");

            var noSourcesResult = controller.ValidateProfile(new BackupProfile { Name = "Valid", DestinationPath = tempDir, IntervalMinutes = 5, SourcePaths = new List<string>() });
            Assert(!noSourcesResult.IsValid, "Empty source paths should be invalid");

            // 2. Create valid profile
            bool addedEventFired = false;
            controller.ProfileAdded += (s, p) => addedEventFired = true;

            var created = await controller.CreateProfileAsync("Docs Backup", tempDir, 15, new[] { tempDir });
            Assert(created != null, "Created profile should not be null");
            Assert(addedEventFired, "ProfileAdded event should fire");
            Assert(controller.Profiles.Count == 1, "Profiles count should be 1");

            // 3. Test duplicate name validation
            var duplicateResult = controller.ValidateProfile(new BackupProfile { Name = "Docs Backup", DestinationPath = tempDir, SourcePaths = new List<string> { tempDir } });
            Assert(!duplicateResult.IsValid, "Duplicate name should be invalid");

            // 4. Test GetProfileById & GetProfileByName
            var foundById = controller.GetProfileById(created.Id);
            Assert(foundById != null && foundById.Name == "Docs Backup", "GetProfileById should find profile");
            var foundByName = controller.GetProfileByName("docs backup"); // case-insensitive check
            Assert(foundByName != null && foundByName.Id == created.Id, "GetProfileByName should find profile");

            // 5. Update profile
            bool updatedEventFired = false;
            controller.ProfileUpdated += (s, p) => updatedEventFired = true;

            created.IntervalMinutes = 30;
            await controller.UpdateProfileAsync(created);
            Assert(updatedEventFired, "ProfileUpdated event should fire");

            // Reload via fresh controller to verify persistence
            var controller2 = new ProfileController(storage);
            await controller2.InitializeAsync();
            var reloaded = controller2.GetProfileById(created.Id);
            Assert(reloaded != null && reloaded.IntervalMinutes == 30, "Persistence should retain updated interval");

            // 6. Delete profile
            bool deletedEventFired = false;
            controller2.ProfileDeleted += (s, id) => deletedEventFired = true;

            bool deleted = await controller2.DeleteProfileAsync(created.Id);
            Assert(deleted, "DeleteProfileAsync should return true");
            Assert(deletedEventFired, "ProfileDeleted event should fire");
            Assert(controller2.Profiles.Count == 0, "Profiles count should be 0 after delete");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestSchedulerServiceLifecycle()
    {
        var scheduler = new SchedulerService(TimeSpan.FromMilliseconds(20));

        var dueProfile = new BackupProfile
        {
            Name = "DueProfile",
            DestinationPath = "/tmp/dst",
            IntervalMinutes = 1,
            IsEnabled = true,
            LastRunUtc = null, // Never run => due immediately
            SourcePaths = new List<string> { "/tmp/src" }
        };

        var disabledProfile = new BackupProfile
        {
            Name = "DisabledProfile",
            DestinationPath = "/tmp/dst",
            IntervalMinutes = 1,
            IsEnabled = false, // Disabled => should never be due
            LastRunUtc = null,
            SourcePaths = new List<string> { "/tmp/src" }
        };

        var notDueProfile = new BackupProfile
        {
            Name = "NotDueProfile",
            DestinationPath = "/tmp/dst",
            IntervalMinutes = 60,
            IsEnabled = true,
            LastRunUtc = DateTime.UtcNow, // Just ran => not due
            SourcePaths = new List<string> { "/tmp/src" }
        };

        // Test helper directly
        Assert(scheduler.IsProfileDue(dueProfile, DateTime.UtcNow), "dueProfile should be due");
        Assert(!scheduler.IsProfileDue(disabledProfile, DateTime.UtcNow), "disabledProfile should NOT be due");
        Assert(!scheduler.IsProfileDue(notDueProfile, DateTime.UtcNow), "notDueProfile should NOT be due");

        // Test periodic timer dispatching
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        scheduler.ProfileDue += (s, e) =>
        {
            if (e.Profile.Name == "DueProfile")
            {
                tcs.TrySetResult(e.Profile.Name);
            }
            else if (e.Profile.Name == "DisabledProfile")
            {
                tcs.TrySetException(new InvalidOperationException("Disabled profile should not trigger!"));
            }
        };

        var profiles = new List<BackupProfile> { dueProfile, disabledProfile, notDueProfile };
        scheduler.Start(profiles);
        Assert(scheduler.IsRunning, "Scheduler should be running");

        var triggeredName = await Task.WhenAny(tcs.Task, Task.Delay(2000));
        Assert(triggeredName == tcs.Task, "Scheduler should have triggered due profile within timeout");
        Assert(await tcs.Task == "DueProfile", "Triggered profile should be DueProfile");

        scheduler.Stop();
        Assert(!scheduler.IsRunning, "Scheduler should be stopped");
    }

    private static async Task TestBackupControllerOrchestration()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_backup_ctrl_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        string dstDir = Path.Combine(baseDir, "destination");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        try
        {
            string testFile = Path.Combine(srcDir, "doc.txt");
            await File.WriteAllTextAsync(testFile, "Initial content");

            string storageFile = Path.Combine(baseDir, "profiles.json");
            var storage = new ProfileStorageService(storageFile);
            var profileCtrl = new ProfileController(storage);
            await profileCtrl.InitializeAsync();

            var profile = await profileCtrl.CreateProfileAsync("MyBackup", dstDir, 15, new[] { srcDir });

            var diffEngine = new DiffEngine();
            var archiveEngine = new ArchiveEngine();
            var scheduler = new SchedulerService(TimeSpan.FromSeconds(60));

            using var backupCtrl = new BackupController(profileCtrl, diffEngine, archiveEngine, scheduler, TestLocks());

            // Step 1: Initial backup -> changes exist -> archive created
            var progressEvents = new List<BackupProgressInfo>();
            BackupCompletedEventArgs? completedArgs = null;

            backupCtrl.ProgressChanged += (s, e) => progressEvents.Add(e.Progress);
            backupCtrl.BackupCompleted += (s, e) => completedArgs = e;

            var result1 = await backupCtrl.TriggerBackupAsync(profile.Id);
            Assert(result1.Success, "Initial backup should succeed");
            Assert(result1.HasChanges, "Initial backup should have changes");
            Assert(File.Exists(result1.ArchivePath), "Archive file should exist on disk");
            Assert(completedArgs != null && completedArgs.Result.Success, "BackupCompleted event should fire");
            Assert(progressEvents.Count > 0, "Progress events should be recorded");

            var archives1 = Directory.GetFiles(dstDir, "*.zip");
            Assert(archives1.Length == 1, $"Expected 1 archive file, found {archives1.Length}");

            // Step 2: Second backup with no changes -> Zero-Write Idle!
            progressEvents.Clear();
            completedArgs = null;

            var result2 = await backupCtrl.TriggerBackupAsync(profile.Id);
            Assert(result2.Success, "Zero-write backup should succeed");
            Assert(!result2.HasChanges, "Zero-write backup should report NO changes");
            Assert(result2.ArchivePath == null, "No archive path when zero-write skipped");

            var archives2 = Directory.GetFiles(dstDir, "*.zip");
            Assert(archives2.Length == 1, "Zero-write idle must NOT create new archive files!");

            // Step 3: Modify file -> changes exist -> second archive created
            await Task.Delay(50);
            await File.WriteAllTextAsync(testFile, "Modified content with more bytes!");
            File.SetLastWriteTimeUtc(testFile, DateTime.UtcNow);

            var result3 = await backupCtrl.TriggerBackupAsync(profile.Id);
            Assert(result3.Success, "Backup after modification should succeed");
            Assert(result3.HasChanges, "Backup after modification should detect changes");
            Assert(File.Exists(result3.ArchivePath), "Second archive file should exist");

            var archives3 = Directory.GetFiles(dstDir, "*.zip");
            Assert(archives3.Length == 2, "Expected 2 archives after modification");

            // Step 4: Cancellation test
            string largeFile = Path.Combine(srcDir, "large.dat");
            byte[] bigData = new byte[1024 * 1024 * 15]; // 15 MB
            new Random(42).NextBytes(bigData);
            await File.WriteAllBytesAsync(largeFile, bigData);

            // Hook cancellation into progress
            void CancelOnProgress(object? s, BackupProgressEventArgs e)
            {
                if (e.Progress.Percentage > 0)
                {
                    backupCtrl.CancelBackup(profile.Id);
                }
            }

            backupCtrl.ProgressChanged += CancelOnProgress;
            var cancelResult = await backupCtrl.TriggerBackupAsync(profile.Id);
            backupCtrl.ProgressChanged -= CancelOnProgress;

            Assert(cancelResult.IsCancelled, "Cancelled backup should report IsCancelled = true");

            // Ensure no leftover .tmp files
            var tmpFiles = Directory.GetFiles(dstDir, "*.tmp");
            Assert(tmpFiles.Length == 0, "No .tmp files should remain after cancellation");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestSnapshotInspectionAndFormatting()
    {
        // 1. Test size formatting
        Assert(SnapshotItem.FormatSize(0) == "0 B", "FormatSize 0 should be 0 B");
        Assert(SnapshotItem.FormatSize(512) == "512 B", "FormatSize 512 should be 512 B");
        Assert(SnapshotItem.FormatSize(1024) == "1 KB", "FormatSize 1024 should be 1 KB");
        Assert(SnapshotItem.FormatSize(1024 * 1024 * 5) == "5 MB", "FormatSize 5MB should be 5 MB");

        // 2. Test GetSnapshots directory inspection and sorting
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_snapshots_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string snap1 = Path.Combine(tempDir, "GameSaves_2026-09-06_01-00-00.zip");
            string snap2 = Path.Combine(tempDir, "GameSaves_2026-09-06_02-30-00.zip");
            string otherSnap = Path.Combine(tempDir, "OtherGame_2026-09-06_03-00-00.zip");
            string badName = Path.Combine(tempDir, "GameSaves_invalid.zip");
            string txtFile = Path.Combine(tempDir, "notes.txt");

            await File.WriteAllBytesAsync(snap1, new byte[2048]);
            await File.WriteAllBytesAsync(snap2, new byte[4096]);
            await File.WriteAllBytesAsync(otherSnap, new byte[1024]);
            await File.WriteAllTextAsync(badName, "invalid");
            await File.WriteAllTextAsync(txtFile, "text");

            var engine = new ArchiveEngine();
            var snapshots = engine.GetSnapshots(tempDir, "GameSaves");

            Assert(snapshots.Count == 2, $"Expected 2 matching snapshots, found {snapshots.Count}");
            Assert(snapshots[0].FileName == "GameSaves_2026-09-06_02-30-00.zip", "Newest snapshot should be first");
            Assert(snapshots[0].FileSizeBytes == 4096, "File size should match");
            Assert(snapshots[0].FormattedSize == "4 KB", "Formatted size should be 4 KB");
            Assert(snapshots[1].FileName == "GameSaves_2026-09-06_01-00-00.zip", "Older snapshot should be second");

            // Test non-existent destination returns empty list
            var empty = engine.GetSnapshots(Path.Combine(tempDir, "non_existent"), "GameSaves");
            Assert(empty.Count == 0, "Non-existent destination should return 0 snapshots");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestSnapshotDeletion()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_snapshot_del_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string storageFile = Path.Combine(tempDir, "profiles.json");
            var profileStorage = new ProfileStorageService(storageFile);
            var profileController = new ProfileController(profileStorage);
            await profileController.InitializeAsync();

            string destDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(destDir);

            var profile = await profileController.CreateProfileAsync("DelTestProfile", destDir, 10, new[] { tempDir });
            var archiveEngine = new ArchiveEngine();
            using var scheduler = new SchedulerService(TimeSpan.FromSeconds(60));
            using var backupController = new BackupController(profileController, new DiffEngine(), archiveEngine, scheduler, TestLocks());

            string snap1 = Path.Combine(destDir, "DelTestProfile_2026-09-06_01-00-00.zip");
            string snap2 = Path.Combine(destDir, "DelTestProfile_2026-09-06_02-00-00.zip");
            string nonZip = Path.Combine(destDir, "DelTestProfile_readme.txt");

            await File.WriteAllBytesAsync(snap1, new byte[1024]);
            await File.WriteAllBytesAsync(snap2, new byte[2048]);
            await File.WriteAllTextAsync(nonZip, "important file do not delete");

            // 1. Safety test: non-zip file deletion returns false and file is preserved
            bool nonZipDeleted = archiveEngine.DeleteSnapshot(nonZip);
            Assert(!nonZipDeleted, "DeleteSnapshot should return false for non-zip files");
            Assert(File.Exists(nonZip), "Non-zip file should not be deleted");

            // 2. Safety test: non-existent file returns false
            bool missingDeleted = archiveEngine.DeleteSnapshot(Path.Combine(destDir, "DelTestProfile_2026-09-06_99-99-99.zip"));
            Assert(!missingDeleted, "DeleteSnapshot should return false for non-existent files");

            // 3. Safety test: null/empty/whitespace returns false
            Assert(!archiveEngine.DeleteSnapshot(""), "DeleteSnapshot should return false for empty path");
            Assert(!archiveEngine.DeleteSnapshot("   "), "DeleteSnapshot should return false for whitespace path");

            // 4. ArchiveEngine direct deletion
            bool snap1Deleted = archiveEngine.DeleteSnapshot(snap1);
            Assert(snap1Deleted, "DeleteSnapshot should return true for existing zip file");
            Assert(!File.Exists(snap1), "Deleted snapshot file should no longer exist on disk");

            // Deleting already deleted file should return false
            bool snap1ReDeleted = archiveEngine.DeleteSnapshot(snap1);
            Assert(!snap1ReDeleted, "DeleteSnapshot should return false when file is already deleted");

            // 5. BackupController orchestration deletion
            // Invalid profile returns false
            bool invalidProfileResult = backupController.DeleteSnapshot("invalid-id", snap2);
            Assert(!invalidProfileResult, "BackupController.DeleteSnapshot should return false for invalid profile ID");
            Assert(File.Exists(snap2), "Snapshot should not be deleted if profile ID was invalid");

            // Valid profile deletion
            bool validProfileResult = backupController.DeleteSnapshot(profile.Id, snap2);
            Assert(validProfileResult, "BackupController.DeleteSnapshot should return true for valid profile and snapshot");
            Assert(!File.Exists(snap2), "Snapshot file should be deleted via BackupController");

            // Check snapshots list is now empty
            var remainingSnapshots = await backupController.GetSnapshotsAsync(profile.Id);
            Assert(remainingSnapshots.Count == 0, "All snapshots should be removed");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestCustomSnapshotLabels()
    {
        var engine = new ArchiveEngine();

        // 1. Test SanitizeLabel
        Assert(engine.SanitizeLabel(null) == "", "SanitizeLabel(null) should be empty");
        Assert(engine.SanitizeLabel("") == "", "SanitizeLabel('') should be empty");
        Assert(engine.SanitizeLabel("   ") == "", "SanitizeLabel('   ') should be empty");
        Assert(engine.SanitizeLabel("Before Boss Fight") == "Before_Boss_Fight", "SanitizeLabel should replace spaces with underscores");
        Assert(engine.SanitizeLabel("  Clean / State * ") == "Clean_State", "SanitizeLabel should remove illegal characters");
        Assert(engine.SanitizeLabel("____Test___Label____") == "Test_Label", "SanitizeLabel should collapse and trim underscores");

        // 2. Test CreateArchiveAsync with and without label
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_labels_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(tempDir, "sources");
        string dstDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcDir, "data.txt"), "game data 123");

            // Create archive with label
            string labelledZip = await engine.CreateArchiveAsync(dstDir, "MyRPG", new[] { srcDir }, "Before Boss");
            Assert(File.Exists(labelledZip), "Labelled zip file should exist");
            string labelledName = Path.GetFileName(labelledZip);
            Assert(Regex.IsMatch(labelledName, @"^MyRPG_Before_Boss_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}\.zip$"),
                $"Labelled zip name mismatch: {labelledName}");

            // Small delay to ensure distinct timestamp if necessary
            await Task.Delay(1100);

            // Create archive without label
            string standardZip = await engine.CreateArchiveAsync(dstDir, "MyRPG", new[] { srcDir }, "");
            Assert(File.Exists(standardZip), "Standard zip file should exist");
            string standardName = Path.GetFileName(standardZip);
            Assert(Regex.IsMatch(standardName, @"^MyRPG_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}\.zip$"),
                $"Standard zip name mismatch: {standardName}");

            // 3. Test GetSnapshots discovery and label extraction
            var snapshots = engine.GetSnapshots(dstDir, "MyRPG");
            Assert(snapshots.Count == 2, $"Expected 2 snapshots, got {snapshots.Count}");

            var labelledSnapshot = snapshots.FirstOrDefault(s => s.FileName == labelledName);
            Assert(labelledSnapshot != null, "Labelled snapshot should be in results");
            Assert(labelledSnapshot.Label == "Before_Boss", $"Expected label 'Before_Boss', got '{labelledSnapshot.Label}'");
            Assert(labelledSnapshot.HasLabel, "HasLabel should be true for labelled snapshot");

            var standardSnapshot = snapshots.FirstOrDefault(s => s.FileName == standardName);
            Assert(standardSnapshot != null, "Standard snapshot should be in results");
            Assert(standardSnapshot.Label == null, $"Expected null label, got '{standardSnapshot.Label}'");
            Assert(!standardSnapshot.HasLabel, "HasLabel should be false for standard snapshot");

            // 4. Test BackupController integration with custom label
            string storageFile = Path.Combine(tempDir, "profiles.json");
            var profileStorage = new ProfileStorageService(storageFile);
            var profileCtrl = new ProfileController(profileStorage);
            await profileCtrl.InitializeAsync();

            var profile = await profileCtrl.CreateProfileAsync("ControllerRPG", dstDir, 10, new[] { srcDir });
            using var scheduler = new SchedulerService(TimeSpan.FromSeconds(60));
            using var backupCtrl = new BackupController(profileCtrl, new DiffEngine(), engine, scheduler, TestLocks());

            var backupResult = await backupCtrl.TriggerBackupAsync(profile.Id, "Boss Fight");
            Assert(backupResult.Success, "Backup with label should succeed");
            Assert(backupResult.ArchivePath != null, "Archive path should not be null");
            string ctrlArchiveName = Path.GetFileName(backupResult.ArchivePath);
            Assert(Regex.IsMatch(ctrlArchiveName, @"^ControllerRPG_Boss_Fight_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}\.zip$"),
                $"Controller archive name mismatch: {ctrlArchiveName}");

            var ctrlSnapshots = await backupCtrl.GetSnapshotsAsync(profile.Id);
            Assert(ctrlSnapshots.Count == 1, "Controller should find 1 snapshot");
            Assert(ctrlSnapshots[0].Label == "Boss_Fight", $"Controller snapshot label mismatch: {ctrlSnapshots[0].Label}");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestSnapshotRenaming()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_rename_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(tempDir, "sources");
        string dstDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcDir, "save.dat"), "12345");

            string storageFile = Path.Combine(tempDir, "profiles.json");
            var profileStorage = new ProfileStorageService(storageFile);
            var profileCtrl = new ProfileController(profileStorage);
            await profileCtrl.InitializeAsync();

            var profile = await profileCtrl.CreateProfileAsync("RenameProfile", dstDir, 10, new[] { srcDir });
            var engine = new ArchiveEngine();
            using var scheduler = new SchedulerService(TimeSpan.FromSeconds(60));
            using var backupCtrl = new BackupController(profileCtrl, new DiffEngine(), engine, scheduler, TestLocks());

            // Create initial unlabelled archive
            string initialZip = await engine.CreateArchiveAsync(dstDir, "RenameProfile", new[] { srcDir }, "");
            Assert(File.Exists(initialZip), "Initial zip should exist");
            string initialName = Path.GetFileName(initialZip);

            // Extract the timestamp to assert it is preserved
            var matchInitial = Regex.Match(initialName, @"^RenameProfile_(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})\.zip$");
            Assert(matchInitial.Success, "Initial zip should match unlabelled pattern");
            string originalTimestamp = matchInitial.Groups[1].Value;

            // 1. Rename unlabelled -> labelled: "Before Boss"
            string? renamed1 = engine.RenameSnapshot(initialZip, "RenameProfile", "Before Boss");
            Assert(renamed1 != null, "RenameSnapshot should return new path");
            Assert(File.Exists(renamed1), "Renamed file should exist on disk");
            Assert(!File.Exists(initialZip), "Old file should not exist on disk");
            string name1 = Path.GetFileName(renamed1);
            Assert(name1 == $"RenameProfile_Before_Boss_{originalTimestamp}.zip",
                $"Expected 'RenameProfile_Before_Boss_{originalTimestamp}.zip', got '{name1}'");

            // 2. Rename labelled -> different label: "Clean State"
            string? renamed2 = engine.RenameSnapshot(renamed1, "RenameProfile", "Clean State");
            Assert(renamed2 != null, "RenameSnapshot should return new path");
            Assert(File.Exists(renamed2), "Second renamed file should exist");
            Assert(!File.Exists(renamed1), "Previous file should not exist");
            string name2 = Path.GetFileName(renamed2);
            Assert(name2 == $"RenameProfile_Clean_State_{originalTimestamp}.zip",
                $"Expected 'RenameProfile_Clean_State_{originalTimestamp}.zip', got '{name2}'");

            // 3. Rename labelled -> clear label: ""
            string? renamed3 = engine.RenameSnapshot(renamed2, "RenameProfile", "");
            Assert(renamed3 != null, "Clearing label should succeed");
            Assert(File.Exists(renamed3), "Unlabelled file should exist");
            Assert(!File.Exists(renamed2), "Labelled file should no longer exist");
            string name3 = Path.GetFileName(renamed3);
            Assert(name3 == $"RenameProfile_{originalTimestamp}.zip",
                $"Expected 'RenameProfile_{originalTimestamp}.zip', got '{name3}'");

            // 4. Renaming to identical target returns same path without error
            string? samePath = engine.RenameSnapshot(renamed3, "RenameProfile", "");
            Assert(samePath == renamed3, "Renaming with identical name should return current path");

            // 5. Rename via BackupController
            string? ctrlRenamed = backupCtrl.RenameSnapshot(profile.Id, renamed3, "Final Boss");
            Assert(ctrlRenamed != null, "BackupController.RenameSnapshot should succeed");
            Assert(File.Exists(ctrlRenamed), "Controller renamed file should exist");

            var snapshots = await backupCtrl.GetSnapshotsAsync(profile.Id);
            Assert(snapshots.Count == 1, "Should have 1 snapshot");
            Assert(snapshots[0].Label == "Final_Boss", $"Expected label 'Final_Boss', got '{snapshots[0].Label}'");
            Assert(snapshots[0].HasLabel, "HasLabel should be true");

            // 6. Safety checks:
            // Non-existent file
            Assert(engine.RenameSnapshot(Path.Combine(dstDir, "missing.zip"), "RenameProfile", "Test") == null,
                "Non-existent file should return null");
            // Non-zip file
            string txtFile = Path.Combine(dstDir, "test.txt");
            await File.WriteAllTextAsync(txtFile, "hello");
            Assert(engine.RenameSnapshot(txtFile, "RenameProfile", "Test") == null,
                "Non-zip file should return null");
            // Profile mismatch
            Assert(engine.RenameSnapshot(ctrlRenamed, "WrongProfile", "Test") == null,
                "Profile name mismatch should return null");
            // Invalid profileId in controller
            Assert(backupCtrl.RenameSnapshot("invalid-id", ctrlRenamed, "Test") == null,
                "Invalid profile ID in controller should return null");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestSnapshotRestoreService()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_restore_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(tempDir, "sources");
        string dstDir = Path.Combine(tempDir, "backups");
        string restoreTargetDir = Path.Combine(tempDir, "restored");

        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);
        Directory.CreateDirectory(restoreTargetDir);

        try
        {
            // Prepare source files
            string subDir = Path.Combine(srcDir, "sub");
            Directory.CreateDirectory(subDir);
            await File.WriteAllTextAsync(Path.Combine(srcDir, "file1.txt"), "original file 1 content");
            await File.WriteAllTextAsync(Path.Combine(subDir, "file2.txt"), "original file 2 content");

            var archiveEngine = new ArchiveEngine();
            string zipPath = await archiveEngine.CreateArchiveAsync(dstDir, "TestRestore", new[] { srcDir }, "v1");
            Assert(File.Exists(zipPath), "Backup archive must exist");

            var restoreService = new RestoreService();

            // 1. Restore to empty directory - clean restore
            var cleanResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                _ => Task.FromResult(OverwriteDecision.Cancel));

            Assert(cleanResult.Success, "Clean restore should succeed");
            Assert(cleanResult.RestoredCount == 2, $"Expected 2 restored files, got {cleanResult.RestoredCount}");
            Assert(cleanResult.SkippedCount == 0, "No files should be skipped in empty directory");
            Assert(File.ReadAllText(Path.Combine(restoreTargetDir, "file1.txt")) == "original file 1 content", "file1.txt content mismatch");
            Assert(File.ReadAllText(Path.Combine(restoreTargetDir, "sub", "file2.txt")) == "original file 2 content", "file2.txt content mismatch");

            // 2. Overwrite decision: No (Skip)
            await File.WriteAllTextAsync(Path.Combine(restoreTargetDir, "file1.txt"), "modified conflict content");
            var skipResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                file => Task.FromResult(file.Contains("file1.txt") ? OverwriteDecision.No : OverwriteDecision.Yes));

            Assert(skipResult.Success, "Restore with skip should succeed");
            Assert(skipResult.SkippedCount == 1, $"Expected 1 skipped file, got {skipResult.SkippedCount}");
            Assert(File.ReadAllText(Path.Combine(restoreTargetDir, "file1.txt")) == "modified conflict content", "file1.txt should have been preserved (skipped)");

            // 3. Overwrite decision: Yes
            var overwriteResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                file => Task.FromResult(OverwriteDecision.Yes));

            Assert(overwriteResult.Success, "Restore with Yes should succeed");
            Assert(overwriteResult.RestoredCount == 2, $"Expected 2 restored files, got {overwriteResult.RestoredCount}");
            Assert(File.ReadAllText(Path.Combine(restoreTargetDir, "file1.txt")) == "original file 1 content", "file1.txt should be overwritten with archive content");

            // 4. Overwrite decision: YesToAll
            await File.WriteAllTextAsync(Path.Combine(restoreTargetDir, "file1.txt"), "conflict 1");
            await File.WriteAllTextAsync(Path.Combine(restoreTargetDir, "sub", "file2.txt"), "conflict 2");
            int promptCount = 0;
            var yesToAllResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                _ =>
                {
                    promptCount++;
                    return Task.FromResult(OverwriteDecision.YesToAll);
                });

            Assert(yesToAllResult.Success, "Restore with YesToAll should succeed");
            Assert(promptCount == 1, $"Prompt should only be asked once for YesToAll, got {promptCount}");
            Assert(File.ReadAllText(Path.Combine(restoreTargetDir, "file1.txt")) == "original file 1 content", "file1 should be overwritten");
            Assert(File.ReadAllText(Path.Combine(restoreTargetDir, "sub", "file2.txt")) == "original file 2 content", "file2 should be overwritten");

            // 5. Overwrite decision: Cancel
            var cancelResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                _ => Task.FromResult(OverwriteDecision.Cancel));

            Assert(cancelResult.IsCancelled, "Decision Cancel should mark IsCancelled");
            Assert(!cancelResult.Success, "Cancelled restore is not Success");

            // 6. CancellationToken cancellation
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var tokenCancelResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                _ => Task.FromResult(OverwriteDecision.Yes),
                cts.Token);

            Assert(tokenCancelResult.IsCancelled, "Operation with cancelled token should return IsCancelled = true");

            // 7. Controller integration test with profile
            string storageFile = Path.Combine(tempDir, "profiles.json");
            var profileStorage = new ProfileStorageService(storageFile);
            var profileCtrl = new ProfileController(profileStorage);
            await profileCtrl.InitializeAsync();

            var profile = await profileCtrl.CreateProfileAsync("RestoreTestProfile", dstDir, 10, new[] { srcDir });
            using var scheduler = new SchedulerService(TimeSpan.FromSeconds(60));
            using var backupCtrl = new BackupController(profileCtrl, new DiffEngine(), archiveEngine, scheduler, TestLocks(), restoreService: restoreService);

            // Trigger a backup via controller
            var backupRes = await backupCtrl.TriggerBackupAsync(profile.Id, "ControllerSnap");
            Assert(backupRes.Success && backupRes.ArchivePath != null, "Backup should succeed");

            // Simulate file modification in the source directory
            await File.WriteAllTextAsync(Path.Combine(srcDir, "file1.txt"), "corrupted/changed state");
            Assert(File.ReadAllText(Path.Combine(srcDir, "file1.txt")) == "corrupted/changed state", "File should be modified");

            // Restore via BackupController
            var ctrlRestoreRes = await backupCtrl.RestoreSnapshotAsync(
                profile.Id,
                backupRes.ArchivePath,
                _ => Task.FromResult(OverwriteDecision.Yes));

            Assert(ctrlRestoreRes.Success, "Controller restore should succeed");
            Assert(File.ReadAllText(Path.Combine(srcDir, "file1.txt")) == "original file 1 content", "Source file should be restored to original state");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static async Task TestSnapshotManifestAndMultiRootRestore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "qb_test_manifest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Setup two directories with identical folder names ("data") on different parent paths
            string dirA = Path.Combine(tempDir, "dirA", "data");
            string dirB = Path.Combine(tempDir, "dirB", "data");
            string dstDir = Path.Combine(tempDir, "dst");
            string restoreTargetDir = Path.Combine(tempDir, "custom_restore");

            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            Directory.CreateDirectory(dstDir);
            Directory.CreateDirectory(restoreTargetDir);

            string fileA1 = Path.Combine(dirA, "file1.txt");
            string fileAShared = Path.Combine(dirA, "shared.txt");
            string fileB2 = Path.Combine(dirB, "file2.txt");
            string fileBShared = Path.Combine(dirB, "shared.txt");

            await File.WriteAllTextAsync(fileA1, "Dir A File 1 Content");
            await File.WriteAllTextAsync(fileAShared, "Dir A Shared Content");
            await File.WriteAllTextAsync(fileB2, "Dir B File 2 Content");
            await File.WriteAllTextAsync(fileBShared, "Dir B Shared Content (Different)");

            // 2. Create archive with multiple identical folder roots
            var archiveEngine = new ArchiveEngine();
            string zipPath = await archiveEngine.CreateArchiveAsync(
                dstDir,
                "MultiRootManifestProfile",
                new[] { dirA, dirB },
                "snap1",
                progress: null,
                cancellationToken: default,
                profileId: "profile-123");

            Assert(File.Exists(zipPath), "Archive file must be created");

            // 3. Inspect zip and verify .manifest.json exists and is valid
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var manifestEntry = zip.GetEntry(".manifest.json");
                Assert(manifestEntry != null, ".manifest.json must be present in archive root");

                using var stream = manifestEntry.Open();
                var manifest = await JsonSerializer.DeserializeAsync<SnapshotManifest>(stream);
                Assert(manifest != null, "Manifest must deserialize successfully");
                Assert(manifest.Version == 1, "Manifest version should be 1");
                Assert(manifest.ProfileId == "profile-123", "Manifest profileId must match");
                Assert(manifest.ProfileName == "MultiRootManifestProfile", "Manifest profileName must match");
                Assert(manifest.Sources.Count == 2, $"Manifest should have 2 sources, got {manifest.Sources.Count}");

                Assert(manifest.Sources[0].Key == "src_0", "Source 0 key should be src_0");
                Assert(manifest.Sources[0].DisplayName == "data", "Source 0 displayName should be data");
                Assert(manifest.Sources[0].OriginalPath == Path.GetFullPath(dirA), "Source 0 path mismatch");

                Assert(manifest.Sources[1].Key == "src_1", "Source 1 key should be src_1");
                Assert(manifest.Sources[1].DisplayName == "data", "Source 1 displayName should be data");
                Assert(manifest.Sources[1].OriginalPath == Path.GetFullPath(dirB), "Source 1 path mismatch");

                // Verify internal entry paths
                var entryNames = zip.Entries.Select(e => e.FullName).ToList();
                Assert(entryNames.Contains("src_0/file1.txt"), "Should contain 'src_0/file1.txt'");
                Assert(entryNames.Contains("src_0/shared.txt"), "Should contain 'src_0/shared.txt'");
                Assert(entryNames.Contains("src_1/file2.txt"), "Should contain 'src_1/file2.txt'");
                Assert(entryNames.Contains("src_1/shared.txt"), "Should contain 'src_1/shared.txt'");
            }

            // 4. Test Profile-based Restore: Disambiguation without collisions
            var restoreService = new RestoreService();
            var profile = new BackupProfile
            {
                Id = "profile-123",
                Name = "MultiRootManifestProfile",
                DestinationPath = dstDir,
                SourcePaths = new List<string> { dirA, dirB }
            };

            // Corrupt or delete original files
            File.Delete(fileA1);
            await File.WriteAllTextAsync(fileAShared, "Corrupted A");
            File.Delete(fileB2);
            await File.WriteAllTextAsync(fileBShared, "Corrupted B");

            var restoreResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                profile,
                _ => Task.FromResult(OverwriteDecision.Yes));

            Assert(restoreResult.Success, "Restore to profile should succeed");
            Assert(restoreResult.RestoredCount == 4, $"Expected 4 restored files, got {restoreResult.RestoredCount}");

            // Verify both directories were restored to their exact original contents
            Assert(File.ReadAllText(fileA1) == "Dir A File 1 Content", "fileA1 must match original content");
            Assert(File.ReadAllText(fileAShared) == "Dir A Shared Content", "fileAShared must not be overwritten by dirB");
            Assert(File.ReadAllText(fileB2) == "Dir B File 2 Content", "fileB2 must match original content");
            Assert(File.ReadAllText(fileBShared) == "Dir B Shared Content (Different)", "fileBShared must not be overwritten by dirA");

            // Ensure .manifest.json was NOT extracted to disk as a restored file
            Assert(!File.Exists(Path.Combine(dirA, ".manifest.json")), ".manifest.json must not be extracted to dirA");
            Assert(!File.Exists(Path.Combine(dirB, ".manifest.json")), ".manifest.json must not be extracted to dirB");

            // 5. Test Custom Directory Restore: Disambiguated friendly folder names
            var customRestoreResult = await restoreService.RestoreSnapshotAsync(
                zipPath,
                restoreTargetDir,
                _ => Task.FromResult(OverwriteDecision.Yes));

            Assert(customRestoreResult.Success, "Restore to custom directory should succeed");
            Assert(customRestoreResult.RestoredCount == 4, $"Expected 4 files restored to custom directory, got {customRestoreResult.RestoredCount}");

            // Both sources have DisplayName "data", so they should be disambiguated as "data (src_0)" and "data (src_1)"
            string customA_Shared = Path.Combine(restoreTargetDir, "data (src_0)", "shared.txt");
            string customB_Shared = Path.Combine(restoreTargetDir, "data (src_1)", "shared.txt");
            Assert(File.Exists(customA_Shared), $"Disambiguated folder data (src_0) must exist at {customA_Shared}");
            Assert(File.Exists(customB_Shared), $"Disambiguated folder data (src_1) must exist at {customB_Shared}");
            Assert(File.ReadAllText(customA_Shared) == "Dir A Shared Content", "Disambiguated custom A content mismatch");
            Assert(File.ReadAllText(customB_Shared) == "Dir B Shared Content (Different)", "Disambiguated custom B content mismatch");
            Assert(!File.Exists(Path.Combine(restoreTargetDir, ".manifest.json")), ".manifest.json must not be in custom target directory");

            // 6. Test Backward Compatibility: Legacy archive without .manifest.json
            string legacyZipPath = Path.Combine(dstDir, "legacy_archive.zip");
            using (var zipStream = new FileStream(legacyZipPath, FileMode.Create))
            using (var legacyZip = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                var entryA = legacyZip.CreateEntry("dirA/legacyA.txt");
                using (var sw = new StreamWriter(entryA.Open()))
                {
                    await sw.WriteAsync("Legacy Content A");
                }

                var entryB = legacyZip.CreateEntry("dirB/legacyB.txt");
                using (var sw = new StreamWriter(entryB.Open()))
                {
                    await sw.WriteAsync("Legacy Content B");
                }
            }

            string legacyTargetDir = Path.Combine(tempDir, "legacy_restored");
            Directory.CreateDirectory(legacyTargetDir);

            var legacyRestoreResult = await restoreService.RestoreSnapshotAsync(
                legacyZipPath,
                legacyTargetDir,
                _ => Task.FromResult(OverwriteDecision.Yes));

            Assert(legacyRestoreResult.Success, "Legacy restore should succeed");
            Assert(legacyRestoreResult.RestoredCount == 2, $"Expected 2 legacy restored files, got {legacyRestoreResult.RestoredCount}");
            Assert(File.ReadAllText(Path.Combine(legacyTargetDir, "dirA", "legacyA.txt")) == "Legacy Content A", "Legacy A content mismatch");
            Assert(File.ReadAllText(Path.Combine(legacyTargetDir, "dirB", "legacyB.txt")) == "Legacy Content B", "Legacy B content mismatch");
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static ProfileLocks TestLocks() =>
        new(Path.Combine(Path.GetTempPath(), "qb_test_locks"));

    private static async Task TestMissingDestinationStopsBackup()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_destination_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        string dstDir = Path.Combine(baseDir, "drive", "backups");
        Directory.CreateDirectory(srcDir);

        try
        {
            string file = Path.Combine(srcDir, "doc.txt");
            await File.WriteAllTextAsync(file, "content");
            var profiles = new ProfileController(new ProfileStorageService(Path.Combine(baseDir, "profiles.json")));
            await profiles.InitializeAsync();
            var profile = await profiles.CreateProfileAsync("Drive", dstDir, 15, new[] { srcDir });
            using var backup = new BackupController(profiles, new DiffEngine(), new ArchiveEngine(), new SchedulerService(), TestLocks());

            var first = await backup.TriggerBackupAsync(profile.Id);
            Assert(first.Success, "A new destination must be created");

            Directory.Delete(dstDir, recursive: true);
            await File.WriteAllTextAsync(file, "changed content, longer");
            var missing = await backup.TriggerBackupAsync(profile.Id);
            Assert(!missing.Success && !Directory.Exists(dstDir), "A missing destination must not be recreated");

            Directory.CreateDirectory(dstDir);
            Assert(!(await backup.TriggerBackupAsync(profile.Id)).Success, "An empty mount folder must stop the run");
            Assert(Directory.GetFiles(dstDir).Length == 0, "Nothing may be written to an empty mount folder");

            await File.WriteAllTextAsync(Path.Combine(dstDir, "other.txt"), "x");
            var again = await backup.TriggerBackupAsync(profile.Id);
            Assert(again.Success && again.HasChanges, "Backup must resume when the destination has content");

            foreach (var zip in Directory.GetFiles(dstDir, "*.zip"))
                File.Delete(zip);
            File.Delete(Path.Combine(dstDir, "other.txt"));
            Assert((await backup.TriggerBackupAsync(profile.Id)).Success, "Deleting all snapshots must not block the profile");

            profile.DestinationPath = Path.Combine(baseDir, "new-destination");
            await File.WriteAllTextAsync(file, "changed once more, even longer than before");
            Assert((await backup.TriggerBackupAsync(profile.Id)).Success, "A changed destination must be created");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestSnapshotLimitSetting()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_limit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDir);

        try
        {
            Assert(new BackupProfile().MaxSnapshots == 2, "The default must be 2");
            Assert(new BackupProfile { MaxSnapshots = 0 }.MaxSnapshots == 2, "The minimum must be 2");
            Assert(new BackupProfile { MaxSnapshots = 99 }.MaxSnapshots == 20, "The maximum must be 20");

            string settings = Path.Combine(baseDir, "profiles.json");
            var profiles = new ProfileController(new ProfileStorageService(settings));
            await profiles.InitializeAsync();
            var profile = await profiles.CreateProfileAsync("Limit", baseDir, 15, new[] { baseDir }, maxSnapshots: 7);

            var reloaded = new ProfileController(new ProfileStorageService(settings));
            await reloaded.InitializeAsync();
            Assert(reloaded.GetProfileById(profile.Id)!.MaxSnapshots == 7, "The limit must be saved");

            await File.WriteAllTextAsync(settings, "{\"Profiles\":[{\"Id\":\"old\",\"Name\":\"Old\"}]}");
            await reloaded.InitializeAsync();
            Assert(reloaded.GetProfileById("old")!.MaxSnapshots == 2, "Older settings files get the default");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestSnapshotPruning()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_prune_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        string dstDir = Path.Combine(baseDir, "destination");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        try
        {
            string file = Path.Combine(srcDir, "doc.txt");
            await File.WriteAllTextAsync(file, "1");
            var profiles = new ProfileController(new ProfileStorageService(Path.Combine(baseDir, "profiles.json")));
            await profiles.InitializeAsync();
            var profile = await profiles.CreateProfileAsync("Work", dstDir, 15, new[] { srcDir }, maxSnapshots: 3);
            var engine = new ArchiveEngine();
            using var backup = new BackupController(profiles, new DiffEngine(), engine, new SchedulerService(), TestLocks());

            // Others in the same folder, all with names that match this profile's pattern
            string neighbour = await engine.CreateArchiveAsync(dstDir, "Work", new[] { srcDir }, "Old", null, default, "other-id");
            string noId = await engine.CreateArchiveAsync(dstDir, "Work", new[] { srcDir });
            string noManifest = Path.Combine(dstDir, "Work_2020-01-01_00-00-00.zip");
            using (var zip = ZipFile.Open(noManifest, ZipArchiveMode.Create))
                zip.CreateEntry("file.txt");
            string notZip = Path.Combine(dstDir, "Work_2020-01-02_00-00-00.zip");
            await File.WriteAllTextAsync(notZip, "not a zip");
            var others = new[] { neighbour, noId, noManifest, notZip };

            var own = new List<string>();
            async Task BackUp(string? label = null)
            {
                await File.AppendAllTextAsync(file, "more");
                var result = await backup.TriggerBackupAsync(profile.Id, label);
                Assert(result.Success && result.HasChanges, "Backup should succeed");
                own.Add(result.ArchivePath!);
            }

            await BackUp("Keepsake");
            await BackUp();
            await BackUp();
            Assert(own.All(File.Exists), "Nothing is deleted up to the limit");

            await BackUp();
            Assert(!File.Exists(own[0]) && own.Skip(1).All(File.Exists), "Only the oldest goes, labelled or not");

            profile.MaxSnapshots = 2;
            await BackUp();
            Assert(own.Take(3).All(p => !File.Exists(p)) && own.Skip(3).All(File.Exists), "A lowered limit removes several");
            Assert(others.All(File.Exists), "Archives that are not this profile's own must stay");

            var idle = await backup.TriggerBackupAsync(profile.Id);
            Assert(!idle.HasChanges && own.Skip(3).All(File.Exists), "A run without changes deletes nothing");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestProfileLock()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_lock_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        string dstDir = Path.Combine(baseDir, "destination");
        Directory.CreateDirectory(srcDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcDir, "doc.txt"), "content");
            var profiles = new ProfileController(new ProfileStorageService(Path.Combine(baseDir, "profiles.json")));
            await profiles.InitializeAsync();
            var profile = await profiles.CreateProfileAsync("Locked", dstDir, 15, new[] { srcDir });

            var locks = new ProfileLocks(Path.Combine(baseDir, "locks"));
            using var backup = new BackupController(profiles, new DiffEngine(), new ArchiveEngine(), new SchedulerService(), locks);

            using (var held = locks.TryAcquireProfile(profile.Id))
            {
                Assert(held != null, "A free lock must be acquired");
                Assert(locks.TryAcquireProfile(profile.Id) == null, "A held lock must not be acquired twice");

                var busy = await backup.TriggerBackupAsync(profile.Id);
                Assert(busy.IsBusy && !Directory.Exists(dstDir), "A locked profile must not be backed up");
                Assert(profile.FailureCount == 0, "A busy profile is not a failure");

                var restore = await backup.RestoreSnapshotAsync(profile.Id, Path.Combine(dstDir, "x.zip"), _ => Task.FromResult(OverwriteDecision.Cancel));
                Assert(restore.ErrorMessage?.Contains("being backed up or restored") == true, "A locked profile must not be restored");
            }

            Assert((await backup.TriggerBackupAsync(profile.Id)).Success, "Backup must run after the lock is released");
            Assert(!locks.IsServiceRunning(), "No daemon holds the service lock");
            using (locks.TryAcquireService())
            {
                Assert(locks.IsServiceRunning(), "A held service lock means a daemon is running");
            }
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestRetryBackoff()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_backoff_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        Directory.CreateDirectory(baseDir);

        try
        {
            string storageFile = Path.Combine(baseDir, "profiles.json");
            var profiles = new ProfileController(new ProfileStorageService(storageFile));
            await profiles.InitializeAsync();
            var profile = await profiles.CreateProfileAsync("Failing", Path.Combine(baseDir, "destination"), 1, new[] { srcDir });

            var scheduler = new SchedulerService();
            using var backup = new BackupController(profiles, new DiffEngine(), new ArchiveEngine(), scheduler, TestLocks());

            Assert(!(await backup.RunIfDueAsync(profile)).Success, "A missing source must fail");
            Assert((await backup.RunIfDueAsync(profile)).IsNotDue, "A failed profile must wait before the next try");

            DateTime failedAt = profile.LastFailureUtc!.Value;
            Assert(!scheduler.IsProfileDue(profile, failedAt.AddSeconds(59)), "First retry waits a minute");
            Assert(scheduler.IsProfileDue(profile, failedAt.AddMinutes(1)), "First retry comes after a minute");
            profile.FailureCount = 3;
            Assert(!scheduler.IsProfileDue(profile, failedAt.AddMinutes(3)), "Third retry waits four minutes");
            Assert(SchedulerService.RetryDelay(1000) == TimeSpan.FromHours(1), "Delay is capped at an hour");

            var reloaded = new ProfileStorageService(storageFile).Load().Profiles.Single();
            Assert(reloaded.FailureCount == 1, "Failures must be kept in run state across processes");
            Assert(!File.ReadAllText(storageFile).Contains("FailureCount"), "Failures must not be written to settings");

            profile.DestinationPath = Path.Combine(baseDir, "other");
            Assert(scheduler.IsProfileDue(profile, failedAt), "An edited profile is tried at once");

            Directory.CreateDirectory(srcDir);
            await File.WriteAllTextAsync(Path.Combine(srcDir, "doc.txt"), "content");
            Assert((await backup.TriggerBackupAsync(profile.Id)).Success, "A manual run ignores the delay");
            Assert(profile.FailureCount == 0, "Success resets the delay");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestBackgroundRunner()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "qb_test_runner_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "source");
        string dstDir = Path.Combine(baseDir, "destination");
        Directory.CreateDirectory(srcDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(srcDir, "doc.txt"), "content");
            string storageFile = Path.Combine(baseDir, "profiles.json");
            var locks = new ProfileLocks(Path.Combine(baseDir, "locks"));
            var log = new BackupLog(Path.Combine(baseDir, "test.log"));
            var profiles = new ProfileController(new ProfileStorageService(storageFile));
            var scheduler = new SchedulerService();
            using var backup = new BackupController(profiles, new DiffEngine(), new ArchiveEngine(), scheduler, locks, log);
            var runner = new BackgroundRunner(profiles, backup, scheduler, locks, log);

            Assert(await runner.RunDueAsync() == 0, "No profiles is not an error");

            // Added by "the user interface", which has its own copy of the settings
            var editor = new ProfileController(new ProfileStorageService(storageFile));
            await editor.InitializeAsync();
            await editor.CreateProfileAsync("Added", dstDir, 15, new[] { srcDir });
            string settings = await File.ReadAllTextAsync(storageFile);

            Assert(await runner.RunDueAsync() == 0, "The due run should succeed");
            Assert(Directory.GetFiles(dstDir, "*.zip").Length == 1, "A profile added later must be backed up");
            Assert(await File.ReadAllTextAsync(storageFile) == settings, "The runner must not write settings");
            Assert(File.ReadAllText(log.FilePath).Contains("[Added] Backup written:"), "The run must be logged");

            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            Assert(await runner.RunDaemonAsync(TimeSpan.FromMilliseconds(50), stop.Token) == 0, "The daemon should stop cleanly");
            Assert(!locks.IsServiceRunning(), "A stopped daemon releases its lock");

            // A stop request ends the daemon too; one left over from before does not
            locks.RequestServiceStop();
            var daemon = runner.RunDaemonAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None);
            await Task.Delay(800);
            Assert(!daemon.IsCompleted, "A stale stop request is ignored");
            locks.RequestServiceStop();
            Assert(await daemon.WaitAsync(TimeSpan.FromSeconds(5)) == 0, "A stop request should end the daemon");
        }
        finally
        {
            SafeDeleteDirectory(baseDir);
        }
    }

    private static async Task TestSystemdServiceManager()
    {
        string unitDir = Path.Combine(Path.GetTempPath(), "qb_test_systemd_" + Guid.NewGuid().ToString("N"));
        string unitPath = Path.Combine(unitDir, SystemdServiceManager.UnitName);

        try
        {
            // Stands in for systemctl, so the test never touches the real user session
            var calls = new List<string>();
            var reply = new CommandResult(0, "", "");
            var manager = new SystemdServiceManager(
                (arguments, _) =>
                {
                    calls.Add(string.Join(' ', arguments));
                    return Task.FromResult(reply);
                },
                unitDir);

            Assert((await manager.GetStatusAsync()).State == ServiceState.NotInstalled, "No unit file means not installed");

            await manager.InstallAsync();
            Assert(File.ReadAllText(unitPath).Contains("\"--daemon\""), "The service must run the daemon");
            Assert(calls.SequenceEqual(new[] { "daemon-reload", "enable quickbackup.service", "restart quickbackup.service" }), "Install must enable and start");

            reply = new CommandResult(0, "ActiveState=active\nSubState=running\nResult=success\n", "");
            Assert((await manager.GetStatusAsync()).State == ServiceState.Running, "Active means running");
            reply = new CommandResult(0, "ActiveState=inactive\nSubState=dead\nResult=success\n", "");
            Assert((await manager.GetStatusAsync()).State == ServiceState.Stopped, "Inactive means stopped");
            reply = new CommandResult(0, "ActiveState=activating\nSubState=auto-restart\nResult=exit-code\n", "");
            Assert((await manager.GetStatusAsync()).State == ServiceState.Failed, "A restart loop is a failure");

            reply = new CommandResult(1, "", "Failed to connect to bus");
            Assert((await manager.GetStatusAsync()).State == ServiceState.Unavailable, "No bus means unavailable");
            bool failed = false;
            try { await manager.StartAsync(); }
            catch (InvalidOperationException ex) { failed = ex.Message.Contains("bus"); }
            Assert(failed, "A failed command must be reported");

            reply = new CommandResult(0, "", "");
            calls.Clear();
            await manager.UninstallAsync();
            Assert(!File.Exists(unitPath), "Uninstall must remove the unit file");
            Assert(calls[0] == "disable --now quickbackup.service", "Uninstall must stop and disable first");

            string unit = SystemdServiceManager.BuildUnit(
                new[] { "/opt/My Apps/100% $HOME/\"q\"", "--daemon" },
                new Dictionary<string, string> { ["XDG_DATA_HOME"] = "/data dir" });
            Assert(unit.Contains("ExecStart=:\"/opt/My Apps/100%% $HOME/\\\"q\\\"\" \"--daemon\"\n"), "Paths must be escaped");
            Assert(unit.Contains("Environment=\"XDG_DATA_HOME=/data dir\"\n"), "Data folders must be passed on");
        }
        finally
        {
            SafeDeleteDirectory(unitDir);
        }
    }

    private static async Task TestWindowsTaskServiceManager()
    {
        string lockDir = Path.Combine(Path.GetTempPath(), "qb_test_schtasks_" + Guid.NewGuid().ToString("N"));

        try
        {
            // Stands in for schtasks, so the test never touches the real Task Scheduler.
            // "daemon" is the lock the started task would hold.
            var locks = new ProfileLocks(lockDir);
            var calls = new List<string>();
            bool installed = false;
            bool obeysStopRequest = true;
            IDisposable? daemon = null;
            var manager = new WindowsTaskServiceManager(
                (arguments, unused) =>
                {
                    calls.Add(arguments[0]);
                    int exitCode = 0;
                    switch (arguments[0])
                    {
                        case "/Query":
                            exitCode = installed ? 0 : 1;
                            break;
                        case "/Create":
                            Assert(File.ReadAllText(arguments[4]).Contains("--daemon"), "The task must run the daemon");
                            installed = true;
                            break;
                        case "/Run":
                            daemon ??= locks.TryAcquireService();
                            if (obeysStopRequest)
                            {
                                _ = Task.Run(async () =>
                                {
                                    while (!locks.IsServiceStopRequested()) await Task.Delay(20);
                                    daemon?.Dispose();
                                    daemon = null;
                                });
                            }
                            break;
                        case "/End":
                            daemon?.Dispose();
                            daemon = null;
                            break;
                        case "/Delete":
                            installed = false;
                            break;
                    }

                    return Task.FromResult(new CommandResult(exitCode, "", ""));
                },
                locks,
                "S-1-5-21-1",
                startTimeout: TimeSpan.FromSeconds(5),
                stopTimeout: TimeSpan.FromSeconds(2));

            Assert((await manager.GetStatusAsync()).State == ServiceState.NotInstalled, "A failed query means not installed");

            await manager.InstallAsync();
            Assert((await manager.GetStatusAsync()).State == ServiceState.Running, "A held daemon lock means running");

            calls.Clear();
            await manager.StopAsync();
            Assert((await manager.GetStatusAsync()).State == ServiceState.Stopped, "A free daemon lock means stopped");
            Assert(!calls.Contains("/End") && !locks.IsServiceStopRequested(), "An answering daemon is not killed");

            obeysStopRequest = false;
            await manager.StartAsync();
            calls.Clear();
            await manager.UninstallAsync();
            Assert(calls.Contains("/End"), "A daemon that does not answer is killed");
            Assert(calls[^1] == "/Delete" && !installed, "Uninstall must remove the task");

            var task = WindowsTaskServiceManager.BuildTask(new[] { @"C:\Tools & Apps\QuickBackup.exe", "--daemon" }, "S-1-5-21-1");
            var ns = task.Root!.Name.Namespace;
            Assert(task.Descendants(ns + "LogonTrigger").Single().Element(ns + "UserId")!.Value == "S-1-5-21-1", "The logon trigger is for the user only");
            Assert(task.Descendants(ns + "RunLevel").Single().Value == "LeastPrivilege", "No elevation");
            Assert(task.Descendants(ns + "ExecutionTimeLimit").Single().Value == "PT0S", "No time limit");
            Assert(task.Descendants(ns + "Arguments").Single().Value == "--daemon", "Arguments of the daemon");
        }
        finally
        {
            SafeDeleteDirectory(lockDir);
        }
    }

    private static void Assert([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Assertion failed: {message}");
        }
    }

    private static void SafeDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup failure
        }
    }
}
