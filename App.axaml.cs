using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using QuickBackup.Controllers;
using QuickBackup.Services;

namespace QuickBackup;

public partial class App : Application
{
    private IProfileStorageService? _storageService;
    private IProfileController? _profileController;
    private IDiffEngine? _diffEngine;
    private IArchiveEngine? _archiveEngine;
    private ISchedulerService? _schedulerService;
    private IBackupController? _backupController;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _storageService = new ProfileStorageService();
            _profileController = new ProfileController(_storageService);
            _diffEngine = new DiffEngine();
            _archiveEngine = new ArchiveEngine();
            _schedulerService = new SchedulerService(TimeSpan.FromSeconds(15));
            _backupController = new BackupController(_profileController, _diffEngine, _archiveEngine, _schedulerService, new ProfileLocks(), new BackupLog());

            desktop.MainWindow = new MainWindow(
                _profileController,
                _backupController,
                CreateServiceManager());
            desktop.Exit += OnExit;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static IServiceManager? CreateServiceManager()
    {
        if (OperatingSystem.IsLinux())
        {
            return new SystemdServiceManager();
        }

        return OperatingSystem.IsWindows() ? new WindowsTaskServiceManager() : null;
    }

    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        _backupController?.Dispose();
    }
}