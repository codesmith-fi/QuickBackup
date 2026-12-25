# QuickBackup

[![Build & Release](https://github.com/codesmith-fi/QuickBackup/actions/workflows/release.yml/badge.svg)](https://github.com/codesmith-fi/QuickBackup/actions/workflows/release.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat&logo=dotnet)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia-12.1.2-8B5CF6?style=flat&logo=avalonia)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078D4?style=flat)](#)
[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE.md)

**QuickBackup** is a lightweight, high-performance, cross-platform backup utility built with **C# / .NET 10** and **Avalonia UI**. It empowers users to define custom, independent backup profiles that periodically inspect configured directories and files, automatically generating self-contained, timestamped `.zip` archives whenever modifications are detected.

---

## Architecture Diagram

```mermaid
classDiagram
    direction LR

    class Views {
        MainWindow
        ConfirmDialog
    }

    class Controllers {
        ProfileController
        BackupController
    }

    class Services {
        SchedulerService
        DiffEngine
        ArchiveEngine
        ProfileStorageService
    }

    class Models {
        BackupProfile
        FileMetadata
        BackupProgressInfo
        SnapshotItem
        AppConfiguration
    }

    Views --> Controllers : User actions & Events
    Controllers --> Services : Coordinates & Schedules
    Controllers --> Models : State & Validation
    Services --> Models : Data structures & Snapshots
    Services ..> Storage : profiles.json & .zip archives
```

> [!TIP]
> For an in-depth visual diagram and dependency breakdown, see [`docs/ARCHITECTURE_OVERVIEW.md`](docs/ARCHITECTURE_OVERVIEW.md) and the vector PDF at [`docs/QuickBackup_Architecture.pdf`](docs/QuickBackup_Architecture.pdf).

---

## Key Features

* **Multi-Profile Management:**
  * Configure multiple independent backup profiles (e.g., "Game Saves", "Work Documents", "Project Code").
  * Each profile defines its own destination directory, check interval (minutes), and arbitrary list of source directories (recursively traversed) or individual files.
  * Each profile keeps at most a set number of snapshots (2–20, default 2). After a new backup the oldest ones beyond the limit are deleted, including labelled ones. Only archives whose manifest names that profile are deleted.
  * Individual profile toggle: enable or disable automated background checks per profile.

* **Zero-Write Idle Diff Engine:**
  * Avoids unnecessary disk writes, storage bloat, and SSD wear.
  * A configured source that is missing (for example an unmounted drive) fails the run instead of being treated as deleted.
  * So does a source folder that had files at the last backup and has none now, since an unmounted drive can leave an empty folder behind. If you emptied it on purpose, remove it from the profile.
  * Recursively compares source files against the profile's last recorded snapshot using file existence, file size (`FileInfo.Length`), and UTC modification timestamps (`FileInfo.LastWriteTimeUtc`).
  * If no files have been added, modified, or deleted, **no backup archive is created and zero disk space is consumed**.

* **Standalone Timestamped Compressed Archives:**
  * When changes exist, creates a complete, standalone `.zip` archive: `<ProfileName>_YYYY-MM-DD_HH-mm-ss.zip` (e.g., `GameSaves_2026-09-06_03-15-00.zip`).
  * Preserves internal relative directory structures inside the archive using normalized `/` paths.
  * Cross-platform filename sanitization ensures filenames are safe across Windows, Linux, and macOS.

* **Atomic File Staging & Safe Cleanup:**
  * **Zero partial corruption:** Archives and configuration files are written to temporary `.tmp` files first and atomically renamed via `File.Move(..., overwrite: true)`.
  * If a backup operation is cancelled or interrupted, incomplete `.tmp` files are immediately deleted from disk.

* **Snapshot Viewer:**
  * Seamless dual-tab UI layout (**Configuration** and **Snapshots**).
  * Automatically scans destination directories for existing archives matching the profile's naming convention.
  * Displays archive count, total disk usage, formatted file sizes (KB/MB/GB), and timestamps sorted newest-to-oldest.
  * Integrated **"Open in File Manager"** button that reveals the folder in the native OS file explorer (`xdg-open` on Linux, `explorer.exe` on Windows, `open` on macOS).

* **Background Service:**
  * Scheduled backups can run from login without the window, installed from the application without administrator rights on Linux and Windows. See [Background Service](#background-service).

* **Headless & CLI Friendly:**
  * Profile settings (`profiles.json`) and per-profile run state (`state/<profile id>.json`) persist as human-readable JSON in the user's configuration folder, allowing manual editing without the GUI: `~/.config/QuickBackup` on Linux, `%APPDATA%\QuickBackup` on Windows.
  * A `profiles.json` found next to the executable (used by v1.2.0 and earlier) is migrated on first start and kept as `profiles.json.migrated`.
  * Built-in verification test suite runnable directly from the CLI via `dotnet run -- --run-tests`.

---

## Architectural Separation (MVC)

QuickBackup strictly adheres to the **Model-View-Controller (MVC)** architectural pattern:

### 1. Models (`/Models`)
* [`BackupProfile`](Models/BackupProfile.cs): Represents profile configuration (`Name`, `DestinationPath`, `IntervalMinutes`, `IsEnabled`, `SourcePaths`, `LastRunUtc`, `LastSnapshot`).
* [`FileMetadata`](Models/FileMetadata.cs): Lightweight record holding file path, size, and UTC timestamp with cross-platform path equality.
* [`SnapshotItem`](Models/SnapshotItem.cs): Represents an existing backup `.zip` on disk with human-readable size formatting.
* [`BackupProgressInfo`](Models/BackupProgressInfo.cs): Carries live percentage, current file name, and cancellation state.
* [`AppConfiguration`](Models/AppConfiguration.cs): Root serializable container for `profiles.json`.

### 2. Services & Engines (`/Services`)
* [`ProfileStorageService`](Services/ProfileStorageService.cs): Thread-safe, atomic read/write service for `profiles.json` and the run state files using `System.Text.Json`.
* [`DiffEngine`](Services/DiffEngine.cs): Recursive tree scanner and snapshot comparator detecting additions, modifications, and removals.
* [`ArchiveEngine`](Services/ArchiveEngine.cs): Streaming `.zip` compressor with buffered I/O, `IProgress<BackupProgressInfo>` reporting, cancellation cleanup, and snapshot discovery.
* [`SchedulerService`](Services/SchedulerService.cs): Non-blocking periodic timer (`System.Threading.PeriodicTimer`) checking interval expiration and dispatching `ProfileDue` events asynchronously.

### 3. Controllers (`/Controllers`)
* [`ProfileController`](Controllers/ProfileController.cs): Handles profile CRUD operations, validation rules, and configuration persistence.
* [`BackupController`](Controllers/BackupController.cs): Coordinates the execution pipeline between `SchedulerService`, `DiffEngine`, and `ArchiveEngine`. Enforces Zero-Write Idle, manages per-profile cancellation tokens (`CancellationTokenSource`), and dispatches progress updates.

### 4. Views (`/Views` & Root)
* [`MainWindow.axaml`](MainWindow.axaml): Modern Avalonia multi-pane window with profile sidebar, dual-tab editor/snapshots view, and live activity progress bar.
* [`ConfirmDialog.axaml`](Views/ConfirmDialog.axaml): Reusable modal dialog for cancellation confirmation and profile deletion confirmation.
* [`App.axaml.cs`](App.axaml.cs): Application entry point and composition root wiring services and controllers. All cross-thread UI updates use `Dispatcher.UIThread.Post`.

---

## Project Structure

```
QuickBackup/
├── Controllers/
│   ├── BackupController.cs          # Pipeline orchestrator & cancellation manager
│   ├── IBackupController.cs         # Backup controller interface & result contracts
│   ├── ProfileController.cs         # Profile CRUD and input validation
│   └── IProfileController.cs        # Profile controller interface
├── Models/
│   ├── AppConfiguration.cs          # Root configuration container (profiles.json)
│   ├── AppInfo.cs                   # Version number given to the build
│   ├── BackupProfile.cs             # Profile entity & snapshot map
│   ├── BackupProgressInfo.cs        # Live progress reporting data model
│   ├── FileMetadata.cs              # File diff tracking record
│   └── SnapshotItem.cs              # Backup archive metadata & size formatting
├── Services/
│   ├── ArchiveEngine.cs             # Zip compressor & snapshot scanner
│   ├── IArchiveEngine.cs            # Archive engine interface
│   ├── DiffEngine.cs                # Filesystem scanner & snapshot comparator
│   ├── IDiffEngine.cs               # Diff engine interface & DiffResult
│   ├── EngineTestRunner.cs          # Built-in verification test suite
│   ├── ProfileStorageService.cs     # Atomic JSON configuration persistence
│   ├── IProfileStorageService.cs    # Storage service interface
│   ├── SchedulerService.cs          # PeriodicTimer background scheduler
│   └── ISchedulerService.cs         # Scheduler service interface
├── Views/
│   ├── ConfirmDialog.axaml          # Modal confirmation dialog
│   └── ConfirmDialog.axaml.cs       # ConfirmDialog code-behind
├── docs/
│   ├── ARCHITECTURE_OVERVIEW.md     # Detailed architecture documentation
│   ├── QuickBackup_Architecture.pdf # Vector architecture diagram (PDF)
│   ├── QuickBackup_Architecture.png # High-res architecture diagram (PNG)
│   ├── QuickBackup_Architecture.svg # Scalable architecture diagram (SVG)
│   └── architecture_diagram.dot     # Graphviz source definition
├── App.axaml                        # Application definition & Fluent theme
├── App.axaml.cs                     # Composition root & DI lifecycle
├── MainWindow.axaml                 # Main multi-pane UI layout
├── MainWindow.axaml.cs              # Main window code-behind & event wiring
├── Program.cs                       # Application entry point & test hook
├── QuickBackup.csproj               # .NET 10 project configuration
├── Directory.Build.targets          # Sandbox & build telemetry overrides
└── README.md                        # Project documentation
```

---

## Getting Started

### Prerequisites
* [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or newer installed on your machine.

### Building the Project
Clone the repository and build using the .NET CLI:
```bash
dotnet build
```

### Running the Application
Launch the graphical user interface:
```bash
dotnet run
```

### Missing Destination
A destination folder that has received backups is not created again if it disappears or turns up empty, so an unmounted drive does not redirect backups to the system disk. If you removed it on purpose, create the folder and put any file in it.

### Background Modes
Scheduled backups can run without the user interface:

```bash
dotnet run -- --run-due   # back up the profiles that are due, then exit
dotnet run -- --daemon    # keep running them until stopped (Ctrl+C or SIGTERM)
```

* Profiles are re-read before every run, so changes made in the user interface need no restart.
* While a daemon runs, the user interface leaves the schedule to it. Manual backups still work.
* A lock per profile keeps a backup and a restore of the same profile from running at once, also across processes.
* After a failed run the next tries come 1, 2, 4, 8, 16 and 32 minutes later, then hourly. Editing the profile or running it manually tries at once.
* Lock files and the log (`logs/quickbackup.log`) are in `%LOCALAPPDATA%\QuickBackup` on Windows and `~/.local/share/QuickBackup` on Linux.

### Background Service
The background service runs your scheduled backups without the window: it starts when you log in and keeps going after you close QuickBackup. It is installed for your user only, so no administrator rights or `sudo` are needed. On Linux it is a `systemd --user` service, on Windows a Task Scheduler task.

#### Install
1. Put the `QuickBackup` executable (`QuickBackup.exe` on Windows) in the folder where it will stay, for example `~/Tools` or `%LOCALAPPDATA%\Programs\QuickBackup`. The service runs the program it was installed from.
2. Start QuickBackup and create your backup profiles.
3. Press **Install Background Service** at the bottom of the window. The service is started right away.
4. The status next to the button should say **Running**. You can now close the window.

#### Control
The bottom of the window shows the state of the service and the actions that fit it:

| Action | Effect |
| --- | --- |
| **Start** | Starts a stopped or failed service. |
| **Stop** | Stops it until you press Start or log in again. A running backup is cancelled. |
| **Uninstall** | Stops the service and removes it. Profiles and backups are kept. |

Profiles you add or change are picked up by the running service without a restart. While it is not running, scheduled backups run only while the window is open.

#### Update or move the program
* **Update:** press **Stop**, close the window, replace the executable, start QuickBackup again and press **Start**. Windows does not let a running program be replaced.
* **Move:** press **Uninstall**, move the executable, start it from the new place and press **Install Background Service**.

#### Linux details
* The unit is `~/.config/systemd/user/quickbackup.service`.
* See what it has done with `journalctl --user -u quickbackup`, or check it with `systemctl --user status quickbackup`.
* User services stop when you log out. To keep backups running then, enable lingering with `loginctl enable-linger`.

#### Windows details
* The task is named `QuickBackup (<user name>)` and is visible in Task Scheduler.
* It runs only while you are logged on.

#### When something goes wrong
The log is `%LOCALAPPDATA%\QuickBackup\logs\quickbackup.log` on Windows and `~/.local/share/QuickBackup/logs/quickbackup.log` on Linux. If the status says **Failed** or **Unavailable**, the text after it tells why.

### Running the Automated Test Suite
Execute the embedded verification test suite covering models, atomic storage, diff engine, archive engine, controllers, schedulers, and snapshot inspectors:
```bash
dotnet run -- --run-tests
```

### Publishing Single-File Self-Contained Executables
You can use the provided `Makefile` to quickly build and package binaries into `./dist/`:

```bash
make linux VERSION=1.30        # dist/QuickBackup-linux-x64-1.30.tar.gz
make win VERSION=1.30          # dist/QuickBackup-win-x64-1.30.zip
make package-all VERSION=1.30  # Cleans and builds both distribution packages
make test         # Runs the verification test suite
make clean        # Cleans dist/, bin/, and obj/ directories
```

Each package contains the executable and this README. The unpacked binaries are left in `dist/linux/` and `dist/windows/`. Packaging needs `make`, `tar` and `zip`.

#### Version number
`VERSION` is shown in the window title (`QuickBackup 1.30 by Erno Pakarinen`), in **Help → About** and in the package file names. Without it the version is `0.0.0-dev`. It must start with a number, such as `1.30`, `1.30.1` or `1.30-beta`.

Pushing a tag such as `v1.30` to GitHub builds both packages with version `1.30` and attaches them to a GitHub release.

Or using `dotnet publish` directly:

**Linux (x64):**
```bash
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:Version=1.30
```

**Windows (x64):**
```bash
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:Version=1.30
```

---

## License

This project is licensed under the MIT License - see the LICENSE file for details.
