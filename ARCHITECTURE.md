# Project Specification: QuickBackup (Cross-Platform Backup Tool)

## 1. Overview
QuickBackup is a lightweight, cross-platform backup utility built with **C# / .NET 10** and **Avalonia UI** targeting both Windows and Linux. The tool allows users to define custom backup profiles to periodically inspect and back up configured directories and individual files into a designated target directory.

Whenever changes are detected, the tool creates a **compressed archive (.zip) with a unique timestamped filename** inside the profile's destination directory. The process runs quietly in the background on user-defined intervals, and the GUI provides active visibility (progress bar) and user control (cancellation with confirmation).

---

## 2. Core Functional Requirements

* **Profile Management:**
  * Support multiple independent backup profiles.
  * Allow creating, editing, and deleting profiles directly from the UI.
* **Profile Configuration (`profiles.json`):**
  * **Profile Name:** Descriptive label (e.g., "Game Saves", "Work Docs").
  * **Destination Path:** Target root directory where compressed backup archives will be stored.
  * **Backup Interval:** Check frequency in minutes (e.g., 5 min, 15 min, 60 min).
  * **Source Items:** A list of directory paths (traversed recursively) and/or individual file paths.
  * **Last State / Checksum / Modification Map:** State tracking to detect whether source files have changed since the previous backup.
  * **Last Successful Run:** Timestamp of the most recent backup archive creation.
* **Diff Detection & Compressed Archive Creation:**
  * Periodically inspects source files against the last recorded backup state.
  * Change criteria: File existence, file size (`FileInfo.Length`), and last modified timestamp (`FileInfo.LastWriteTimeUtc`).
  * **Zero-Write Idle:** If no changes are detected, no backup is triggered and no disk space is consumed.
  * **Timestamped Archive:** When changes exist, create a unique, timestamped compressed file in the destination path:
    * Format: `<ProfileName>_YYYY-MM-DD_HH-mm-ss.zip` (e.g., `GrimDawn_2026-09-06_03-15-00.zip`).
    * Preserves internal relative directory structures inside the archive.
    * While the backup trigger is change-driven (no zip is created if nothing changed), each generated .zip archive must be a complete, self-contained, and full snapshot containing all files and subdirectories (recursively) from the configured source paths, not just the modified delta files.
* **Headless-Friendly Configuration:**
  * All configurations and profile states persist in human-readable JSON (`profiles.json`), allowing manual editing without starting the GUI.

---

## 3. UI & User Interaction Requirements

* **Main Interface Layout:**
  * **Profile Sidebar (Left):** Profile list with active toggle (Enabled/Disabled) and status badges (Idle, Checking, Compressing).
  * **Profile Configuration (Right):** Name input, file/directory pickers using Avalonia's `StorageProvider`, backup interval selector, and a manual "Backup Now" trigger button.
  * **Activity & Progress Section (Bottom/Center):**
    * **Progress Bar:** Real-time visual progress indicator (determinate percentage during scanning and compression).
    * **Status Label:** Displays current operation (e.g., "Compressing: save_01.dat (45%)").
    * **Cancel Operation:** A visible "Cancel" button during active backups.
    * **Confirmation Dialog:** Clicking "Cancel" pops up an Avalonia modal dialog: *"Are you sure you want to cancel the current backup process? Partial files will be discarded."* [Yes / No].
    * Clean-up handling: If canceled, the partial `.zip` file must be safely deleted to avoid corrupted archives.

---

## 4. Architecture & Design Pattern (MVC)

The solution adheres strictly to the **Model-View-Controller (MVC)** separation of concerns:

### Models (`/Models`)
* `BackupProfile`: Stores profile configuration (Name, DestinationPath, IntervalMinutes, SourcePaths, LastRunUtc).
* `FileMetadata`: Lightweight record holding file path, size, and `LastWriteTimeUtc` for state diffing.
* `BackupProgressInfo`: Data model carrying progress percentage, current file name, and cancellation state.
* `AppConfiguration`: Root configuration container serializable to/from `profiles.json`.

### Services & Engine (`/Services`)
* `ProfileStorageService`: Handles atomic read/write operations for `profiles.json` using `System.Text.Json`.
* `DiffEngine`: Traverses source trees and determines if any file has been added, modified, or removed compared to the last backup snapshot.
* `ArchiveEngine`: Creates `.zip` archives using `System.IO.Compression`, reporting progress per entry and accepting a `CancellationToken` for responsive aborts.
* `SchedulerService`: Background timer (`System.Threading.PeriodicTimer`) dispatching interval checks for each active profile.

### Views (`/Views`)
* Built with Avalonia UI XAML.
* `MainWindow.axaml`: Main window layout with profile management, directory tree view, and live progress bar.
* `ConfirmDialog.axaml`: Reusable modal dialog for critical actions (e.g., canceling an in-progress backup, deleting a profile).

### Controllers (`/Controllers`)
* `ProfileController`: Manages profile creation, modification, validation, and JSON persistence.
* `BackupController`: Coordinates triggers from the `SchedulerService` or UI, drives `DiffEngine` and `ArchiveEngine`, binds cancellation tokens, and pushes progress updates to the View.

---

## 5. Non-Functional Requirements
* **Single-File Self-Contained Deployment:**
  * Compiles to a single standalone executable for Windows (`win-x64`) and Linux (`linux-x64`) with no runtime dependencies.
* **Thread-Safe & Responsive UI:**
  * All I/O, diff checks, and compression run asynchronously on background threads (`Task.Run`) to keep the Avalonia UI silky smooth at 60+ fps.
* **Safe Cleanup:**
  * Handles unexpected errors or user cancellations cleanly by removing incomplete `.tmp` / `.zip` files from the destination directory.
