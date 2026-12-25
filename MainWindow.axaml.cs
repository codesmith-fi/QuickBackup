using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QuickBackup.Controllers;
using QuickBackup.Models;
using QuickBackup.Services;
using QuickBackup.Views;

namespace QuickBackup;

public partial class MainWindow : Window
{
    private readonly IProfileController _profileController;
    private readonly IBackupController _backupController;

    private BackupProfile? _selectedProfile;
    private bool _isCreatingNewProfile;
    private string? _activeRunningProfileId;
    private bool _isRestoring;
    private readonly DispatcherTimer _runInfoTimer;
    private readonly IServiceManager? _serviceManager;
    private readonly ProfileLocks _locks = new();
    private bool _serviceActionRunning;

    public MainWindow()
        : this(CreateDefaultControllers())
    {
    }

    private static (IProfileController, IBackupController) CreateDefaultControllers()
    {
        var storage = new ProfileStorageService();
        var profileCtrl = new ProfileController(storage);
        var diffEngine = new DiffEngine();
        var archiveEngine = new ArchiveEngine();
        var scheduler = new SchedulerService(TimeSpan.FromSeconds(15));
        var backupCtrl = new BackupController(profileCtrl, diffEngine, archiveEngine, scheduler, new ProfileLocks(), new BackupLog());
        return (profileCtrl, backupCtrl);
    }

    private MainWindow((IProfileController ProfileCtrl, IBackupController BackupCtrl) controllers)
        : this(controllers.ProfileCtrl, controllers.BackupCtrl)
    {
    }

    /// <param name="serviceManager">Null hides the background service controls.</param>
    public MainWindow(IProfileController profileController, IBackupController backupController, IServiceManager? serviceManager = null)
    {
        InitializeComponent();
        Title = $"QuickBackup {AppInfo.Version} by Erno Pakarinen";

        _profileController = profileController ?? throw new ArgumentNullException(nameof(profileController));
        _backupController = backupController ?? throw new ArgumentNullException(nameof(backupController));

        // Picks up runs made by the daemon or --run-due
        _runInfoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _runInfoTimer.Tick += OnRunInfoTimerTick;
        _runInfoTimer.Start();

        _serviceManager = serviceManager;
        ServicePanel.IsVisible = _serviceManager != null;
        InstallServiceButton.Click += async (_, _) => await RunServiceActionAsync("Installing", "installed", m => m.InstallAsync());
        StartServiceButton.Click += async (_, _) => await RunServiceActionAsync("Starting", "started", m => m.StartAsync());
        StopServiceButton.Click += async (_, _) => await RunServiceActionAsync("Stopping", "stopped", m => m.StopAsync());
        UninstallServiceButton.Click += async (_, _) => await RunServiceActionAsync("Uninstalling", "uninstalled", m => m.UninstallAsync());

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;

        // Wire menu events
        ExitMenuItem.Click += OnExitMenuItemClicked;
        AboutMenuItem.Click += OnAboutMenuItemClicked;

        // Wire button events
        AddProfileButton.Click += OnAddProfileClicked;
        DeleteProfileButton.Click += OnDeleteProfileClicked;
        SaveProfileButton.Click += OnSaveProfileClicked;
        BackupNowButton.Click += OnBackupNowClicked;
        CancelBackupButton.Click += OnCancelBackupClicked;
        BrowseDestinationButton.Click += OnBrowseDestinationClicked;
        AddSourceFolderButton.Click += OnAddSourceFolderClicked;
        AddSourceFileButton.Click += OnAddSourceFileClicked;
        RemoveSourceButton.Click += OnRemoveSourceClicked;
        RefreshSnapshotsButton.Click += OnRefreshSnapshotsClicked;
        OpenFolderButton.Click += OnOpenFolderClicked;
        ProfileTabControl.SelectionChanged += OnTabControlSelectionChanged;

        ProfilesListBox.SelectionChanged += OnProfilesSelectionChanged;

        // Wire controller events
        _backupController.ProgressChanged += OnBackupProgressChanged;
        _backupController.BackupCompleted += OnBackupCompleted;
        _profileController.ConfigurationChanged += OnConfigurationChanged;
    }

    private async void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        _ = RefreshServiceStatusAsync();

        try
        {
            await _profileController.InitializeAsync();
            _backupController.StartScheduler();

            RefreshProfilesList();

            if (_profileController.Profiles.Count > 0)
            {
                ProfilesListBox.SelectedIndex = 0;
            }
            else
            {
                ShowEmptyState();
            }
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Startup error: {ex.Message}";
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _runInfoTimer.Stop();
        _backupController.StopScheduler();
    }

    private async Task RunServiceActionAsync(string doing, string done, Func<IServiceManager, Task> action)
    {
        if (_serviceManager == null || _serviceActionRunning)
            return;

        _serviceActionRunning = true;
        SetServiceButtonsEnabled(false);
        StatusLabel.Text = $"{doing} the background service...";

        try
        {
            // Off the UI thread: stopping can take a while when a backup is running
            await Task.Run(() => action(_serviceManager));
            StatusLabel.Text = $"Background service {done}.";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"{doing} the background service failed: {ex.Message}";
        }
        finally
        {
            _serviceActionRunning = false;
            SetServiceButtonsEnabled(true);
            await RefreshServiceStatusAsync();
        }
    }

    private void SetServiceButtonsEnabled(bool enabled)
    {
        InstallServiceButton.IsEnabled = enabled;
        StartServiceButton.IsEnabled = enabled;
        StopServiceButton.IsEnabled = enabled;
        UninstallServiceButton.IsEnabled = enabled;
    }

    private async Task RefreshServiceStatusAsync()
    {
        if (_serviceManager == null || _serviceActionRunning)
            return;

        ServiceStatus status;
        bool daemonRunning;
        try
        {
            status = await Task.Run(() => _serviceManager.GetStatusAsync());
            daemonRunning = _locks.IsServiceRunning();
        }
        catch (Exception ex)
        {
            status = new ServiceStatus(ServiceState.Unavailable, ex.Message);
            daemonRunning = false;
        }

        string text = status.State switch
        {
            ServiceState.NotInstalled => "Background service: Not installed. Scheduled backups run only while this window is open.",
            ServiceState.Running => "Background service: Running. It runs the scheduled backups, also when this window is closed.",
            ServiceState.Stopped => "Background service: Stopped",
            ServiceState.Failed => $"Background service: Failed ({status.Detail}). See: journalctl --user -u quickbackup",
            _ => $"Background service: Unavailable. {status.Detail}"
        };

        // A daemon started by hand also takes over the schedule
        if (status.State != ServiceState.Running && daemonRunning)
        {
            text += " Another QuickBackup daemon is running the schedule.";
        }

        ServiceStatusTextBlock.Text = text;

        bool installed = status.State is ServiceState.Running or ServiceState.Stopped or ServiceState.Failed;
        InstallServiceButton.IsVisible = status.State == ServiceState.NotInstalled;
        StartServiceButton.IsVisible = status.State is ServiceState.Stopped or ServiceState.Failed;
        // A failed service may be waiting to restart, which Stop ends
        StopServiceButton.IsVisible = status.State is ServiceState.Running or ServiceState.Failed;
        UninstallServiceButton.IsVisible = installed;
    }

    private void OnRunInfoTimerTick(object? sender, EventArgs e)
    {
        _ = RefreshServiceStatusAsync();

        if (_selectedProfile == null || _isCreatingNewProfile || _backupController.IsBackupRunning(_selectedProfile.Id))
            return;

        try
        {
            _profileController.RefreshRunState(_selectedProfile);
            ShowRunInfo(_selectedProfile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again on the next tick
        }
    }

    private void OnExitMenuItemClicked(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnAboutMenuItemClicked(object? sender, RoutedEventArgs e)
    {
        await AboutDialog.ShowAsync(this);
    }

    private void RefreshProfilesList()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var currentSelectedId = _selectedProfile?.Id;
            ProfilesListBox.ItemsSource = null;
            ProfilesListBox.ItemsSource = _profileController.Profiles.ToList();

            if (currentSelectedId != null)
            {
                var match = _profileController.Profiles.FirstOrDefault(p => p.Id == currentSelectedId);
                if (match != null)
                {
                    ProfilesListBox.SelectedItem = match;
                    return;
                }
            }

            if (_profileController.Profiles.Count > 0 && ProfilesListBox.SelectedItem == null)
            {
                ProfilesListBox.SelectedIndex = 0;
            }
            else if (_profileController.Profiles.Count == 0)
            {
                ShowEmptyState();
            }
        });
    }

    private void OnProfilesSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ProfilesListBox.SelectedItem is BackupProfile profile)
        {
            _isCreatingNewProfile = false;
            _selectedProfile = profile;
            PopulateEditor(profile);
        }
        else if (!_isCreatingNewProfile)
        {
            _selectedProfile = null;
            ShowEmptyState();
        }
    }

    private void PopulateEditor(BackupProfile profile)
    {
        ProfileTabControl.IsVisible = true;
        EmptyStateTextBlock.IsVisible = false;

        ProfileNameTextBox.Text = profile.Name;
        ProfileEnabledSwitch.IsChecked = profile.IsEnabled;
        IntervalNumericUpDown.Value = profile.IntervalMinutes;
        MaxSnapshotsNumericUpDown.Value = profile.MaxSnapshots;
        DestinationPathTextBox.Text = profile.DestinationPath;

        SourcePathsListBox.ItemsSource = null;
        SourcePathsListBox.ItemsSource = profile.SourcePaths.ToList();

        ShowRunInfo(profile);

        if (ProfileTabControl.SelectedIndex == 1)
        {
            _ = LoadSnapshotsForSelectedProfileAsync();
        }
    }

    private void ShowRunInfo(BackupProfile profile)
    {
        LastRunTextBlock.Text = profile.LastRunUtc.HasValue
            ? profile.LastRunUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "Never";

        SnapshotCountTextBlock.Text = $"{profile.LastSnapshot?.Count ?? 0} items";
    }

    private void ShowEmptyState()
    {
        ProfileTabControl.IsVisible = false;
        EmptyStateTextBlock.IsVisible = true;
    }

    private void OnTabControlSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ProfileTabControl.SelectedIndex == 1)
        {
            _ = LoadSnapshotsForSelectedProfileAsync();
        }
    }

    private void OnRefreshSnapshotsClicked(object? sender, RoutedEventArgs e)
    {
        _ = LoadSnapshotsForSelectedProfileAsync();
    }

    private void OnOpenFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedProfile != null && !string.IsNullOrWhiteSpace(_selectedProfile.DestinationPath))
        {
            _backupController.OpenDestinationFolder(_selectedProfile.Id);
        }
        else
        {
            StatusLabel.Text = "Destination directory is not set.";
        }
    }

    private async Task LoadSnapshotsForSelectedProfileAsync()
    {
        if (_selectedProfile == null || string.IsNullOrWhiteSpace(_selectedProfile.DestinationPath))
        {
            Dispatcher.UIThread.Post(() =>
            {
                SnapshotsSummaryLabel.Text = "Destination directory is not configured.";
                SnapshotsListBox.ItemsSource = null;
                EmptySnapshotsTextBlock.IsVisible = true;
            });
            return;
        }

        string profileId = _selectedProfile.Id;
        var snapshots = await _backupController.GetSnapshotsAsync(profileId).ConfigureAwait(false);

        Dispatcher.UIThread.Post(() =>
        {
            if (_selectedProfile?.Id != profileId)
                return;

            SnapshotsListBox.ItemsSource = snapshots;

            if (snapshots.Count == 0)
            {
                EmptySnapshotsTextBlock.IsVisible = true;
                SnapshotsSummaryLabel.Text = "0 snapshots found";
            }
            else
            {
                EmptySnapshotsTextBlock.IsVisible = false;
                long totalBytes = snapshots.Sum(s => s.FileSizeBytes);
                string totalFormatted = SnapshotItem.FormatSize(totalBytes);
                SnapshotsSummaryLabel.Text = $"{snapshots.Count} Snapshot{(snapshots.Count == 1 ? "" : "s")} ({totalFormatted} total)";
            }
        });
    }

    private async void OnRestoreSnapshotItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is SnapshotItem snapshot)
        {
            if (_selectedProfile == null)
                return;

            if (_isRestoring || !string.IsNullOrEmpty(_activeRunningProfileId))
            {
                StatusLabel.Text = "An operation is already in progress.";
                return;
            }

            bool confirm = await ConfirmDialog.ShowAsync(
                this,
                "Restore Snapshot",
                $"Are you sure you want to restore snapshot '{snapshot.FileName}'?\n\nExisting files in the destination will be checked for conflicts.",
                "Restore",
                "Cancel");

            if (!confirm)
                return;

            string profileId = _selectedProfile.Id;
            string snapshotPath = snapshot.FullPath;
            _isRestoring = true;
            BackupProgressBar.IsIndeterminate = true;
            StatusLabel.Text = $"Restoring snapshot '{snapshot.FileName}'...";

            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await _backupController.RestoreSnapshotAsync(
                        profileId,
                        snapshotPath,
                        (entryName) =>
                        {
                            if (Dispatcher.UIThread.CheckAccess())
                            {
                                return OverwritePromptDialog.ShowAsync(this, entryName);
                            }

                            return Dispatcher.UIThread.InvokeAsync(() => OverwritePromptDialog.ShowAsync(this, entryName));
                        });

                    Dispatcher.UIThread.Post(() =>
                    {
                        _isRestoring = false;
                        BackupProgressBar.IsIndeterminate = false;

                        if (result.IsCancelled)
                        {
                            StatusLabel.Text = $"Snapshot restore cancelled. Restored: {result.RestoredCount}, Skipped: {result.SkippedCount}.";
                            BackupProgressBar.Value = 0;
                        }
                        else if (!result.Success)
                        {
                            StatusLabel.Text = $"Snapshot restore failed: {result.ErrorMessage}";
                            BackupProgressBar.Value = 0;
                        }
                        else
                        {
                            StatusLabel.Text = $"Snapshot restored successfully! Restored: {result.RestoredCount} file(s), Skipped: {result.SkippedCount}.";
                            BackupProgressBar.Value = 100;
                        }
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        _isRestoring = false;
                        BackupProgressBar.IsIndeterminate = false;
                        StatusLabel.Text = $"Snapshot restore error: {ex.Message}";
                        BackupProgressBar.Value = 0;
                    });
                }
            });
        }
    }

    private async void OnRenameSnapshotItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is SnapshotItem snapshot)
        {
            if (_selectedProfile == null)
                return;

            string? newLabel = await TextInputDialog.ShowAsync(
                this,
                "Rename Snapshot",
                "Snapshot Label (Optional):",
                snapshot.Label,
                "Save",
                "Cancel");

            if (newLabel == null)
            {
                // Cancelled by user
                return;
            }

            try
            {
                string? newPath = _backupController.RenameSnapshot(_selectedProfile.Id, snapshot.FullPath, newLabel);
                if (newPath != null)
                {
                    StatusLabel.Text = $"Renamed snapshot to: {Path.GetFileName(newPath)}";
                }
                else
                {
                    StatusLabel.Text = $"Failed to rename snapshot '{snapshot.FileName}'.";
                }

                await LoadSnapshotsForSelectedProfileAsync();
            }
            catch (Exception ex)
            {
                StatusLabel.Text = $"Failed to rename snapshot: {ex.Message}";
            }
        }
    }

    private async void OnDeleteSnapshotItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is SnapshotItem snapshot)
        {
            if (_selectedProfile == null)
                return;

            bool confirm = await ConfirmDialog.ShowAsync(
                this,
                "Delete Snapshot",
                $"Are you sure you want to delete this backup snapshot?\n\nFile: {snapshot.FileName}\n\nThis action cannot be undone.",
                "Delete",
                "Cancel");

            if (confirm)
            {
                try
                {
                    bool deleted = _backupController.DeleteSnapshot(_selectedProfile.Id, snapshot.FullPath);
                    if (deleted)
                    {
                        StatusLabel.Text = $"Deleted snapshot: {snapshot.FileName}";
                    }
                    else
                    {
                        StatusLabel.Text = $"Snapshot file was not found: {snapshot.FileName}";
                    }
                    await LoadSnapshotsForSelectedProfileAsync();
                }
                catch (Exception ex)
                {
                    StatusLabel.Text = $"Failed to delete snapshot: {ex.Message}";
                }
            }
        }
    }

    private void OnAddProfileClicked(object? sender, RoutedEventArgs e)
    {
        _isCreatingNewProfile = true;
        ProfilesListBox.SelectedItem = null;

        var tempProfile = new BackupProfile
        {
            Name = $"Profile {_profileController.Profiles.Count + 1}",
            IntervalMinutes = 15,
            IsEnabled = true,
            SourcePaths = new List<string>()
        };

        _selectedProfile = tempProfile;
        PopulateEditor(tempProfile);
        ProfileNameTextBox.Focus();
        StatusLabel.Text = "Creating new profile. Configure details and click 'Save Profile'.";
    }

    private async void OnSaveProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedProfile == null)
            return;

        string name = ProfileNameTextBox.Text?.Trim() ?? string.Empty;
        bool isEnabled = ProfileEnabledSwitch.IsChecked ?? true;
        int interval = (int)(IntervalNumericUpDown.Value ?? 15);
        int maxSnapshots = (int)(MaxSnapshotsNumericUpDown.Value ?? _selectedProfile.MaxSnapshots);
        string destination = DestinationPathTextBox.Text?.Trim() ?? string.Empty;
        var sources = (SourcePathsListBox.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();

        _selectedProfile.Name = name;
        _selectedProfile.IsEnabled = isEnabled;
        _selectedProfile.IntervalMinutes = interval;
        _selectedProfile.MaxSnapshots = maxSnapshots;
        _selectedProfile.DestinationPath = destination;
        _selectedProfile.SourcePaths = sources;

        var validation = _profileController.ValidateProfile(_selectedProfile);
        if (!validation.IsValid)
        {
            StatusLabel.Text = $"Validation Error: {string.Join("; ", validation.Errors)}";
            return;
        }

        try
        {
            if (_isCreatingNewProfile)
            {
                var created = await _profileController.CreateProfileAsync(name, destination, interval, sources, isEnabled, maxSnapshots);
                _isCreatingNewProfile = false;
                _selectedProfile = created;
                StatusLabel.Text = $"Profile '{name}' created and saved successfully.";
            }
            else
            {
                await _profileController.UpdateProfileAsync(_selectedProfile);
                StatusLabel.Text = $"Profile '{name}' updated successfully.";
            }

            RefreshProfilesList();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Failed to save profile: {ex.Message}";
        }
    }

    private async void OnDeleteProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedProfile == null || _isCreatingNewProfile)
            return;

        bool confirm = await ConfirmDialog.ShowAsync(
            this,
            "Delete Profile",
            $"Are you sure you want to delete profile '{_selectedProfile.Name}'?\nThis cannot be undone.",
            "Delete",
            "Cancel");

        if (confirm)
        {
            try
            {
                string id = _selectedProfile.Id;
                await _profileController.DeleteProfileAsync(id);
                _selectedProfile = null;
                StatusLabel.Text = "Profile deleted.";
                RefreshProfilesList();
            }
            catch (Exception ex)
            {
                StatusLabel.Text = $"Failed to delete profile: {ex.Message}";
            }
        }
    }

    private async void OnBrowseDestinationClicked(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Destination Directory for Backup Archives",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            DestinationPathTextBox.Text = folders[0].Path.LocalPath;
        }
    }

    private async void OnAddSourceFolderClicked(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Source Folder to Back Up",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            AddSourcePath(folders[0].Path.LocalPath);
        }
    }

    private async void OnAddSourceFileClicked(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Source File to Back Up",
            AllowMultiple = true
        });

        foreach (var file in files)
        {
            AddSourcePath(file.Path.LocalPath);
        }
    }

    private void AddSourcePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var current = (SourcePathsListBox.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
        if (!current.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            current.Add(path);
            SourcePathsListBox.ItemsSource = null;
            SourcePathsListBox.ItemsSource = current;
        }
    }

    private void OnRemoveSourceClicked(object? sender, RoutedEventArgs e)
    {
        if (SourcePathsListBox.SelectedItem is string selectedPath)
        {
            var current = (SourcePathsListBox.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
            current.Remove(selectedPath);
            SourcePathsListBox.ItemsSource = null;
            SourcePathsListBox.ItemsSource = current;
        }
    }

    private async void OnBackupNowClicked(object? sender, RoutedEventArgs e)
    {
        if (_isRestoring)
        {
            StatusLabel.Text = "Cannot trigger backup while a restore is in progress.";
            return;
        }

        if (_selectedProfile == null || _isCreatingNewProfile)
        {
            StatusLabel.Text = "Please save the profile before running a backup.";
            return;
        }

        if (!_selectedProfile.IsValid)
        {
            StatusLabel.Text = "Cannot trigger backup: Profile configuration is incomplete.";
            return;
        }

        string? label = await BackupNameDialog.ShowAsync(this);
        if (label == null)
        {
            // User cancelled the prompt dialog
            return;
        }

        string profileId = _selectedProfile.Id;
        _activeRunningProfileId = profileId;
        CancelBackupButton.IsVisible = true;
        StatusLabel.Text = $"Starting manual backup for '{_selectedProfile.Name}'...";
        BackupProgressBar.Value = 0;

        _ = Task.Run(async () =>
        {
            try
            {
                await _backupController.TriggerBackupAsync(profileId, label);
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    StatusLabel.Text = $"Backup error: {ex.Message}";
                    CancelBackupButton.IsVisible = false;
                });
            }
        });
    }

    private async void OnCancelBackupClicked(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_activeRunningProfileId))
            return;

        bool confirm = await ConfirmDialog.ShowAsync(
            this,
            "Cancel Backup",
            "Are you sure you want to cancel the current backup process?\nPartial files will be discarded.",
            "Yes, Cancel",
            "No, Continue");

        if (confirm)
        {
            _backupController.CancelBackup(_activeRunningProfileId);
            StatusLabel.Text = "Cancellation requested...";
        }
    }

    private void OnBackupProgressChanged(object? sender, BackupProgressEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _activeRunningProfileId = e.ProfileId;
            BackupProgressBar.Value = e.Progress.Percentage;
            StatusLabel.Text = string.IsNullOrEmpty(e.Progress.CurrentOperation)
                ? "Processing..."
                : e.Progress.CurrentOperation;

            CancelBackupButton.IsVisible = !e.Progress.IsCompleted && !e.Progress.IsCancelled;
        });
    }

    private void OnBackupCompleted(object? sender, BackupCompletedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _activeRunningProfileId = null;
            CancelBackupButton.IsVisible = false;

            if (e.Result.IsCancelled)
            {
                StatusLabel.Text = $"Backup for '{e.ProfileName}' was cancelled.";
                BackupProgressBar.Value = 0;
            }
            else if (!e.Result.Success)
            {
                StatusLabel.Text = $"Backup failed for '{e.ProfileName}': {e.Result.ErrorMessage}";
                BackupProgressBar.Value = 0;
            }
            else if (!e.Result.HasChanges)
            {
                StatusLabel.Text = $"Profile '{e.ProfileName}': Zero changes detected. Backup skipped.";
                BackupProgressBar.Value = 100;
            }
            else
            {
                string fileName = Path.GetFileName(e.Result.ArchivePath ?? "archive.zip");
                StatusLabel.Text = $"Backup completed for '{e.ProfileName}': {fileName}";
                BackupProgressBar.Value = 100;
            }

            // Refresh run info only: repopulating the whole editor would discard unsaved edits
            if (_selectedProfile != null && _selectedProfile.Id == e.ProfileId)
            {
                var refreshed = _profileController.GetProfileById(e.ProfileId);
                if (refreshed != null)
                {
                    ShowRunInfo(refreshed);
                }
                _ = LoadSnapshotsForSelectedProfileAsync();
            }
        });
    }

    private void OnConfigurationChanged(object? sender, EventArgs e)
    {
        RefreshProfilesList();
    }
}
