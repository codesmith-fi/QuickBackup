# QuickBackup System Architecture & Component Dependency Guide

This document provides a comprehensive structural and behavioral breakdown of the **QuickBackup** application, showing all major players (classes, interfaces, models, controllers, and services) and their interdependencies according to the Model-View-Controller (MVC) pattern.

---

## 1. High-Resolution Architecture Diagram

![QuickBackup Architecture Diagram](/home/erno/.gemini/antigravity/brain/9a9db8a1-e5a3-43c0-b860-531bbe0ff8c9/QuickBackup_Architecture.png)

> [!TIP]
> **Vector PDF Available:** A publication-quality vector PDF version is available at:  
> [`docs/QuickBackup_Architecture.pdf`](file:///home/erno/Projects/code/QuickBackup/docs/QuickBackup_Architecture.pdf)

---

## 2. Interactive Mermaid Architecture Diagram

```mermaid
flowchart TB
    subgraph UI["Views & Presentation Layer (Avalonia UI)"]
        App["App (Composition Root)"]
        MainWindow["MainWindow\n- Left Sidebar (Profiles)\n- Tab 1: Config Editor\n- Tab 2: Snapshot Viewer\n- Bottom: Progress Bar"]
        ConfirmDialog["ConfirmDialog (Modal)"]
    end

    subgraph Controllers["Controllers Layer (Application Orchestration)"]
        IProfileCtrl["«interface»\nIProfileController"]
        ProfileCtrl["ProfileController"]
        IBackupCtrl["«interface»\nIBackupController"]
        BackupCtrl["BackupController"]
    end

    subgraph Services["Core Services & Engines (I/O, Diff, Compression, Timer)"]
        IStorage["«interface»\nIProfileStorageService"]
        Storage["ProfileStorageService"]
        IDiff["«interface»\nIDiffEngine"]
        Diff["DiffEngine"]
        IArchive["«interface»\nIArchiveEngine"]
        Archive["ArchiveEngine"]
        IScheduler["«interface»\nISchedulerService"]
        Scheduler["SchedulerService"]
    end

    subgraph Models["Data Models Layer"]
        AppConfig["AppConfiguration"]
        Profile["BackupProfile"]
        FileMeta["FileMetadata"]
        SnapItem["SnapshotItem"]
        ProgInfo["BackupProgressInfo"]
        DiffRes["DiffResult"]
    end

    %% Composition
    App -->|"creates & wires"| MainWindow
    App -.->|"instantiates"| ProfileCtrl
    App -.->|"instantiates"| BackupCtrl

    %% Views to Controllers
    MainWindow -->|"binds & invokes"| IProfileCtrl
    MainWindow -->|"triggers & cancels"| IBackupCtrl
    MainWindow -.->|"shows"| ConfirmDialog

    %% Controller Implementations
    ProfileCtrl -.->|implements| IProfileCtrl
    BackupCtrl -.->|implements| IBackupCtrl

    %% Service Implementations
    Storage -.->|implements| IStorage
    Diff -.->|implements| IDiff
    Archive -.->|implements| IArchive
    Scheduler -.->|implements| IScheduler

    %% Controller Dependencies
    ProfileCtrl -->|"saves/loads"| IStorage
    BackupCtrl -->|"updates"| IProfileCtrl
    BackupCtrl -->|"scans & diffs"| IDiff
    BackupCtrl -->|"creates zip & snapshots"| IArchive
    BackupCtrl -->|"monitors timer"| IScheduler

    %% Events Flow
    Scheduler -.->|"event ProfileDue"| BackupCtrl
    BackupCtrl -.->|"events: ProgressChanged, BackupCompleted"| MainWindow
    ProfileCtrl -.->|"events: ConfigurationChanged, ProfileAdded/Updated/Deleted"| MainWindow

    %% Data Model Relations
    Storage --> AppConfig
    AppConfig --> Profile
    Profile --> FileMeta
    Diff --> FileMeta
    Diff --> DiffRes
    Archive --> SnapItem
    Archive --> ProgInfo
    BackupCtrl --> ProgInfo
```

---

## 3. Detailed Component Breakdown

### 3.1. Views & UI Layer (`/Views` & Root)

| Component | Type | Responsibility | Key Dependencies |
| :--- | :--- | :--- | :--- |
| [`App`](file:///home/erno/Projects/code/QuickBackup/App.axaml.cs) | `Application` | **Composition Root**: Instantiates services, controllers, and wires dependencies into `MainWindow`. Handles graceful shutdown on `desktop.Exit`. | `ProfileStorageService`, `ProfileController`, `DiffEngine`, `ArchiveEngine`, `SchedulerService`, `BackupController`, `MainWindow` |
| [`MainWindow`](file:///home/erno/Projects/code/QuickBackup/MainWindow.axaml.cs) | `Window` | **Primary User Interface**: Multi-pane desktop layout with sidebar profile list, dual-tab editor (Configuration & Snapshots), and bottom activity bar. Dispatches events to Avalonia's `Dispatcher.UIThread`. | `IProfileController`, `IBackupController`, `ConfirmDialog`, `StorageProvider` |
| [`ConfirmDialog`](file:///home/erno/Projects/code/QuickBackup/Views/ConfirmDialog.axaml.cs) | `Window` | **Modal Dialog**: Modal confirmation for destructive operations (cancelling an in-progress backup or deleting a profile). | Parent `Window` |

---

### 3.2. Controllers Layer (`/Controllers`)

| Component | Type | Responsibility | Key Dependencies |
| :--- | :--- | :--- | :--- |
| [`IProfileController`](file:///home/erno/Projects/code/QuickBackup/Controllers/IProfileController.cs) | `interface` | Contract for profile CRUD operations, input validation, and change notifications. | `BackupProfile`, `ProfileValidationResult` |
| [`ProfileController`](file:///home/erno/Projects/code/QuickBackup/Controllers/ProfileController.cs) | `class` | Enforces profile rules (uniqueness, valid directory paths, intervals $\ge 1$), updates thread-safe state, and saves via storage service. | `IProfileStorageService`, `AppConfiguration`, `BackupProfile` |
| [`IBackupController`](file:///home/erno/Projects/code/QuickBackup/Controllers/IBackupController.cs) | `interface` | Contract for backup orchestration, cancellation management, snapshot listing, and scheduler lifecycle. | `BackupResult`, `BackupProgressEventArgs`, `BackupCompletedEventArgs`, `SnapshotItem` |
| [`BackupController`](file:///home/erno/Projects/code/QuickBackup/Controllers/BackupController.cs) | `class` | **Core Orchestrator**: Coordinates manual and scheduled backups. Performs **Zero-Write Idle** diff checks, drives archive creation, manages linked cancellation tokens per active profile, and forwards thread-safe progress. | `IProfileController`, `IDiffEngine`, `IArchiveEngine`, `ISchedulerService` |

---

### 3.3. Core Services & Engines Layer (`/Services`)

| Component | Type | Responsibility | Key Dependencies |
| :--- | :--- | :--- | :--- |
| [`IProfileStorageService`](file:///home/erno/Projects/code/QuickBackup/Services/IProfileStorageService.cs) | `interface` | Contract for atomic configuration storage. | `AppConfiguration` |
| [`ProfileStorageService`](file:///home/erno/Projects/code/QuickBackup/Services/ProfileStorageService.cs) | `class` | Reads and writes `profiles.json` atomically using temporary `.tmp` file staging and atomic `File.Move(overwrite: true)`. Thread-safe via `SemaphoreSlim`. | `System.Text.Json`, `AppConfiguration` |
| [`IDiffEngine`](file:///home/erno/Projects/code/QuickBackup/Services/IDiffEngine.cs) | `interface` | Contract for recursive filesystem scanning and snapshot comparison. | `FileMetadata`, `DiffResult` |
| [`DiffEngine`](file:///home/erno/Projects/code/QuickBackup/Services/DiffEngine.cs) | `class` | Traverses directories and files safely (ignoring symlinks/reparse points), builds metadata dictionaries, and determines file modifications by size and UTC timestamp. | `FileMetadata`, `DiffResult` |
| [`IArchiveEngine`](file:///home/erno/Projects/code/QuickBackup/Services/IArchiveEngine.cs) | `interface` | Contract for compression, snapshot discovery, and external file explorer launching. | `BackupProfile`, `BackupProgressInfo`, `SnapshotItem` |
| [`ArchiveEngine`](file:///home/erno/Projects/code/QuickBackup/Services/ArchiveEngine.cs) | `class` | Compresses full snapshots into `<ProfileName>_YYYY-MM-DD_HH-mm-ss.zip` preserving relative `/` paths. Cleans up `.tmp` archives if aborted. Scans destination for snapshots. Launches `xdg-open` / `explorer.exe` / `open`. | `System.IO.Compression`, `BackupProgressInfo`, `SnapshotItem` |
| [`ISchedulerService`](file:///home/erno/Projects/code/QuickBackup/Services/ISchedulerService.cs) | `interface` | Contract for non-blocking periodic background timers. | `BackupProfile`, `ProfileDueEventArgs` |
| [`SchedulerService`](file:///home/erno/Projects/code/QuickBackup/Services/SchedulerService.cs) | `class` | Uses `System.Threading.PeriodicTimer` to periodically inspect profile intervals against `LastRunUtc`. Dispatches `ProfileDue` asynchronously on thread-pool tasks to avoid blocking the timer. | `BackupProfile`, `PeriodicTimer` |

---

### 3.4. Data Models Layer (`/Models`)

| Model | Kind | Properties & Purpose |
| :--- | :--- | :--- |
| [`BackupProfile`](file:///home/erno/Projects/code/QuickBackup/Models/BackupProfile.cs) | `class` | Profile configuration entity: `Id` (Guid), `Name`, `DestinationPath`, `IntervalMinutes`, `IsEnabled`, `SourcePaths`, `LastRunUtc`, `LastSnapshot`. |
| [`FileMetadata`](file:///home/erno/Projects/code/QuickBackup/Models/FileMetadata.cs) | `class` | Tracks single file diff state: `FilePath`, `FileSize`, `LastWriteTimeUtc`. Implements `IEquatable<FileMetadata>` with OS-specific path comparison and timestamp tolerance. |
| [`SnapshotItem`](file:///home/erno/Projects/code/QuickBackup/Models/SnapshotItem.cs) | `class` | Represents an existing `.zip` archive on disk: `FileName`, `FullPath`, `TimestampUtc`, `FileSizeBytes`, `FormattedSize`, `FormattedTimestamp`. |
| [`BackupProgressInfo`](file:///home/erno/Projects/code/QuickBackup/Models/BackupProgressInfo.cs) | `class` | Operational progress carried to UI: `Percentage`, `CurrentFileName`, `CurrentOperation`, `ProcessedFiles`, `TotalFiles`, `ProcessedBytes`, `TotalBytes`, `IsCancelled`, `IsCompleted`. |
| [`AppConfiguration`](file:///home/erno/Projects/code/QuickBackup/Models/AppConfiguration.cs) | `class` | Root serialized container for `profiles.json` containing `Version` and `Profiles`. |
| [`DiffResult`](file:///home/erno/Projects/code/QuickBackup/Services/IDiffEngine.cs) | `class` | Outcome of diff inspection: `AddedFiles`, `ModifiedFiles`, `RemovedFiles`, `UnchangedFiles`, and `HasChanges`. |

---

## 4. Key Runtime Workflows

### 4.1. Scheduled Interval Check & Zero-Write Idle Flow

```mermaid
sequenceDiagram
    autonumber
    participant T as SchedulerService (PeriodicTimer)
    participant BC as BackupController
    participant DE as DiffEngine
    participant PC as ProfileController
    participant AE as ArchiveEngine
    participant UI as MainWindow

    T->>T: Tick interval expires
    T->>T: Check IsProfileDue(profile, DateTime.UtcNow)
    T-->>BC: Dispatch event ProfileDue(profile)
    BC->>BC: Check if profile already running (lock)
    BC->>UI: Dispatch ProgressChanged ("Checking for file changes...")
    BC->>DE: ScanSourcesAsync(profile.SourcePaths)
    DE-->>BC: Return currentSnapshot
    BC->>DE: ComputeDiff(profile.LastSnapshot, currentSnapshot)
    DE-->>BC: Return DiffResult

    alt DiffResult.HasChanges == false (Zero-Write Idle)
        BC->>PC: UpdateProfileAsync(profile with updated LastRunUtc)
        BC->>UI: Dispatch ProgressChanged ("Idle: No changes detected. Backup skipped.")
        BC->>UI: Dispatch BackupCompleted (HasChanges=false, ArchiveCreated=false)
    else DiffResult.HasChanges == true
        BC->>UI: Dispatch ProgressChanged ("Compressing backup archive...")
        BC->>AE: CreateArchiveAsync(dst, name, sources, progressRelay, linkedCts)
        loop Buffered Stream Compression
            AE-->>BC: Report progress (percentage, file name)
            BC-->>UI: Forward ProgressChanged to UIThread
        end
        AE->>AE: Finalize zip & atomic File.Move(.tmp -> .zip)
        AE-->>BC: Return archivePath
        BC->>PC: UpdateProfileAsync(LastSnapshot=currentSnapshot, LastRunUtc=Now)
        BC->>UI: Dispatch BackupCompleted (Success=true, ArchivePath=archivePath)
    end
```

---

### 4.2. Cancellation & Atomic Cleanup Flow

```mermaid
sequenceDiagram
    autonumber
    participant User as User
    participant UI as MainWindow
    participant CD as ConfirmDialog
    participant BC as BackupController
    participant AE as ArchiveEngine

    User->>UI: Click "Cancel Backup"
    UI->>CD: ShowAsync("Are you sure you want to cancel?")
    CD-->>UI: User confirms "Yes, Cancel"
    UI->>BC: CancelBackup(activeProfileId)
    BC->>BC: _activeCts[profileId].Cancel()
    BC-->>AE: CancellationToken cancelled
    AE->>AE: Catch OperationCanceledException
    AE->>AE: Dispose zip streams & delete partial .tmp file
    AE-->>BC: Re-throw OperationCanceledException
    BC->>UI: Dispatch ProgressChanged (IsCancelled=true)
    BC->>UI: Dispatch BackupCompleted (IsCancelled=true)
    UI->>UI: Reset progress bar & hide Cancel button
```

---

## 5. Summary of Design Patterns Applied

1. **Model-View-Controller (MVC):**
   - **Models:** Pure data containers (`BackupProfile`, `FileMetadata`, `SnapshotItem`, `AppConfiguration`).
   - **Views:** XAML layouts (`MainWindow`, `ConfirmDialog`) bound via code-behind to controller interfaces.
   - **Controllers:** Business workflow coordination (`ProfileController`, `BackupController`) isolated from Avalonia UI types.
2. **Dependency Inversion Principle (SOLID DIP):**
   - Controllers and services communicate through interfaces (`IProfileStorageService`, `IDiffEngine`, `IArchiveEngine`, `ISchedulerService`, `IProfileController`, `IBackupController`).
3. **Atomic File Staging:**
   - Both `ProfileStorageService` and `ArchiveEngine` write output to `.tmp` files first and execute atomic renames (`File.Move(..., overwrite: true)`), guaranteeing zero partial or corrupt files on disk.
4. **Zero-Write Idle:**
   - Complete avoidance of unnecessary disk wear: backups are triggered strictly when `DiffEngine` detects discrepancies in file existence, size, or modification timestamps.
5. **Thread-Safe Cross-Thread UI Dispatching:**
   - All background events are posted via Avalonia's `Dispatcher.UIThread.Post`, ensuring silky-smooth 60+ fps performance without cross-thread exceptions.
