# Project Specification: QuickBackup (Cross-Platform Backup Tool)

## 1. Overview
QuickBackup is a lightweight, cross-platform backup utility built with **C# / .NET 10** and **Avalonia UI** targeting both Windows and Linux. The tool allows users to define custom backup profiles to recursively synchronize folders and individual files to a specified destination directory at defined intervals.

Synchronization is **change-driven**: the engine avoids unnecessary disk writes by comparing file metadata (file size and UTC modification timestamp) and only triggers a 1:1 mirror update when differences are detected.

---

## 2. Core Functional Requirements

* **Profile Management:**
  * Support multiple independent backup profiles.
  * Allow creating, editing, and deleting profiles directly from the UI.
* **Profile Configuration (`profiles.json`):**
  * **Profile Name:** Descriptive label (e.g., "Game Saves", "Work Docs").
  * **Destination Path:** Target root directory for the backup.
  * **Backup Interval:** Check frequency in minutes (e.g., 5 min, 15 min, 60 min).
  * **Source Items:** A list of directory paths (recursive) and/or individual file paths.
  * **Last Successful Run:** Timestamp of the most recent sync.
* **Diff & Sync Engine:**
  * Periodically inspects source files against destination files.
  * Comparison criteria: Relative path, file size (`FileInfo.Length`), and last modified timestamp (`FileInfo.LastWriteTimeUtc`).
  * Runs sync only when changes (new, modified, or missing destination files) are detected.
  * Produces an exact 1:1 mirror copy of the configured source tree at the target destination.
* **Headless-Friendly Configuration:**
  * All configuration persists to human-readable JSON (`profiles.json`) that can be edited manually without running the GUI.

---

## 3. Architecture & Design Pattern (MVC)

The solution follows a strict **Model-View-Controller (MVC)** separation of concerns:

### Models (`/Models`)
* `BackupProfile`: Holds configuration properties (Name, DestinationPath, IntervalMinutes, SourcePaths, LastRunUtc).
* `SyncItem`: Represents file metadata used for diff detection (RelativePath, Size, LastModifiedUtc).
* `BackupConfiguration`: Root configuration container serializable to/from `profiles.json`.

### Engine & Services (`/Services`)
* `ProfileStorageService`: Reads and writes configuration to `profiles.json` using `System.Text.Json`.
* `DiffEngine`: Traverses source and destination trees recursively to identify modified or missing files.
* `BackupWorker`: Performs the actual file copy operations and handles logging/status reporting.
* `SchedulerService`: Background timer (using `PeriodicTimer` or `CancellationToken`) that tracks intervals per profile and dispatches sync requests.

### Views (`/Views`)
* Built using Avalonia UI XAML.
* `MainWindow.axaml`:
  * Left pane: List of backup profiles with quick status indicators.
  * Right pane: Active profile details, directory pickers (`StorageProvider`), interval selector, and a manual "Backup Now" trigger.
  * Bottom pane: Minimal execution log / status output.

### Controllers (`/Controllers`)
* `ProfileController`: Handles profile CRUD operations and dispatches state changes to `ProfileStorageService`.
* `BackupController`: Coordinates triggers from the `SchedulerService` or user manual requests, invokes the `DiffEngine` and `BackupWorker`, and updates the View state.

---

## 4. Non-Functional Requirements
* **Single-File Self-Contained Deployment:**
  * Must compile down to a self-contained single-file binary for Windows (`win-x64`) and Linux (`linux-x64`) with zero external runtime dependencies.
* **Low Overhead:**
  * Minimal CPU and memory usage while idling in the background.
