# PC Doctor Ultimate

**A free, privacy-friendly health check and safe maintenance tool for Windows 11.**
PC Doctor Ultimate checks your processor, memory, disks and Windows logs, shows their usage live, turns
the result into a simple 0–100 health score, and helps you clean temporary files and manage startup apps — always with a preview
and your confirmation, never behind your back.

[Русская версия](README.ru.md) · [Download](#download) · [Screenshots](#screenshots) · [Privacy](#privacy-and-safety) · [License](#license)

![PC Doctor Ultimate — home screen](docs/screenshots/dashboard-en.png)

## Features

- **Health score at a glance.** The home screen shows a 0–100 score, the problems that need attention
  and how much space temporary files take.
- **Read-only diagnostics.** Processor load, memory usage, free space on every local drive, drive health
  reported by Windows, and errors from the Windows *System* and *Application* logs for the last 7 days.
  Each finding comes with a plain-language explanation and a recommendation.
- **Live monitoring.** Real-time processor and memory usage with charts, and used/free space on every
  local and removable drive. Start and stop it at any time and choose a 1, 2 or 5 second interval; the
  charts keep the most recent 120 measurements (2 to 10 minutes). Collection stops when you leave the
  page, and nothing is saved or sent anywhere.
- **Safe cleanup of temporary files.** User temp files, GPU shader cache, Windows error reports, browser
  caches and crash dumps — only from an allow-list of known folders and only files older than 24 hours.
  You see every category and file before anything happens. Files go to the **Recycle Bin** by default,
  and every file is re-checked right before it is moved.
- **Startup apps manager.** See what starts with Windows, who published it (verified digital signature),
  and turn entries off or on again. Turning off is **reversible** — it uses the same mechanism as Task
  Manager and never deletes the entry. Windows security components cannot be turned off.
- **Check history and PDF reports.** Every check is saved with the values measured at that moment.
  Search, filter and sort the history, open any past check and export a PDF report.
- **Activity log.** Every change the app makes is recorded: file cleanup, startup changes, deleted checks,
  PDF reports (including failed ones), clearing and exporting the log itself. Search, filter by category,
  result and period, sort, open the details of any record and export exactly what is shown to CSV (UTF-8,
  opens correctly in Excel). Diagnostics runs and live monitoring are not recorded — they change nothing.
- **Three languages and two themes.** English, Russian and French, switchable on the fly; light, dark
  or the Windows setting; native Windows 11 look.
- **Your data is protected.** The local database is backed up and verified before every update of its
  structure; uninstalling or updating never deletes your data.

What PC Doctor Ultimate is **not**: it is not an antivirus, it does not "clean the registry", it does
not apply hidden "speed-up tweaks", and it does not replace professional diagnostic tools.

## Screenshots

| | |
|---|---|
| ![Home](docs/screenshots/dashboard-ru.png) **Home** — health score, cleanup summary and problems that need attention | ![Diagnostics](docs/screenshots/diagnostics-ru.png) **Diagnostics** — processor, memory, disks, drive health and Windows logs |
| ![Monitoring](docs/screenshots/monitoring-ru.png) **Live monitoring** — processor and memory charts, drive usage, start/stop and interval | ![Cleanup](docs/screenshots/cleanup-ru.png) **Cleanup** — categories, file counts and sizes before anything is touched |
| ![Cleanup confirmation](docs/screenshots/cleanup-confirm-ru.png) **Cleanup confirmation** — summary and Recycle Bin by default | ![Startup apps](docs/screenshots/startup-ru.png) **Startup apps** — publisher, verified signature, path and source |
| ![Turning off a startup app](docs/screenshots/startup-confirm-ru.png) **Confirmation** before a startup app is turned off | ![Protected security component](docs/screenshots/startup-protected-ru.png) **Protected** — Windows Security cannot be turned off |
| ![History](docs/screenshots/history-ru.png) **Check history** with search, filter and sorting | ![Check details](docs/screenshots/history-detail-ru.png) **Check details** exactly as measured, with PDF export |
| ![Delete confirmation](docs/screenshots/history-delete-confirm-ru.png) **Deleting a history entry** always asks first | ![Settings](docs/screenshots/settings-ru.png) **Settings** — language, theme, data folder, About |
| ![Dark theme](docs/screenshots/dashboard-dark-ru.png) **Dark theme** | ![Diagnostics in English](docs/screenshots/diagnostics-en.png) **Diagnostics** in English |
| ![History in English](docs/screenshots/history-en.png) **History** in English | ![Home in French](docs/screenshots/dashboard-fr.png) **Home** in French |
| ![Activity log](docs/screenshots/action-log-ru.png) **Activity log** — what the app changed, with search, filters, details and CSV export | |

The screenshots were taken from the real application running with a separate demo data folder, so they
contain test history instead of personal data.

## System requirements

| | |
|---|---|
| Operating system | **Windows 11 x64** (officially supported) |
| Windows 10 | Windows 10 22H2 x64 works in practice, but .NET 10 does not officially support Windows 10 Home/Pro — use at your own discretion |
| Processor | x64 (ARM64 is not built yet) |
| Disk space | about 140 MB for the program, plus a few MB for your data |
| Administrator rights | **not required** — the program never asks for them |
| .NET | **not required** — the runtime is included |
| Internet | **not required** |

## Download

Get the latest version from **[GitHub Releases](https://github.com/Oleksii-2025/PC-Doctor-Ultimate/releases/latest)**.

| File | What it is |
|---|---|
| `PcDoctorUltimate-1.1.0-win-x64.zip` | The program — unzip and run, no installation needed |
| `SHA256SUMS.txt` | Checksums to verify the download |

### Install and run the ZIP version

1. Download `PcDoctorUltimate-1.1.0-win-x64.zip` (and `SHA256SUMS.txt`) from the Releases page.
2. *(Recommended)* Verify the download in PowerShell and compare the result with the value in `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\PcDoctorUltimate-1.1.0-win-x64.zip -Algorithm SHA256
   ```
   For version 1.1.0 the SHA256 is `b5f685821dcc84dd505520eb50d84151dbd99abe7b84584282a62459e0ca1d60`.
3. Right-click the ZIP → **Extract All…** and choose a folder, for example
   `%LocalAppData%\Programs\PC Doctor Ultimate`.
4. Open the extracted folder `PcDoctorUltimate-1.1.0-win-x64` and run **`PcDoctorUltimate.exe`**.
5. The program is not code-signed yet, so Windows SmartScreen may show *“Windows protected your PC”*.
   Click **More info → Run anyway** if you downloaded the file from the official Releases page.
6. *(Optional)* Right-click `PcDoctorUltimate.exe` → **Show more options → Send to → Desktop (create shortcut)**.

**Updating:** close the program and replace the program folder with the new version. **Removing:** close
the program and delete the program folder. In both cases your history, settings and reports are kept —
see [Your data](#your-data-and-backups).

### Why no .NET installation is needed

PC Doctor Ultimate is published as a **self-contained** application: the .NET 10 runtime and WPF are
included in the program folder. You do not need to install .NET or any other component, and other
programs on your computer are not affected. This is also why the folder is about 140 MB.

## Privacy and safety

- **Everything stays on your computer.** The program has no accounts, no cloud features, no telemetry
  and no network code. Diagnostics, history and reports are processed and stored locally.
- The only time the program opens a web page is when *you* click **Source code** in Settings.
- **Nothing is deleted without your confirmation.** Cleanup shows a preview, asks for confirmation and
  uses the Recycle Bin by default; permanent deletion needs a separate explicit choice.
- **Documents, desktop, pictures, system folders and Windows Update folders are protected** by an
  allow-list and path checks; links and junctions are never followed.
- **Startup changes are reversible** and are saved in a journal before they are applied.
- **No registry cleaning and no dubious “optimizations”.**
- Diagnostics are **read-only**. The program runs without administrator rights; operations that would need
  them are simply skipped with a clear message.
- Passwords and tokens found in startup commands are masked before the command is saved in the startup
  and activity journals. The activity log masks them again when records are shown or exported, so older
  records are protected too; file paths are not written to the log.
- CSV exports are protected against formula injection: values that a spreadsheet could run as a formula
  (starting with `=`, `+`, `-`, `@`) are saved as plain text.
- Clearing the activity log always asks for confirmation (Cancel is the default). It removes only the log
  records — check history, settings and database backups are not touched — and leaves one record saying
  how many records were deleted.

## Your data and backups

All data lives in your user profile, separate from the program folder:

```
%LocalAppData%\PcDoctorUltimate\
  Data\pcdoctor.db        settings, check history, activity journal (SQLite)
  Data\Backups\           automatic database backups
  Logs\                   program logs, kept for 14 days
```

PDF reports are saved wherever you choose.

**Automatic backups.** Before the database structure is updated by a new version, PC Doctor Ultimate
creates a consistent copy with the SQLite Online Backup API and verifies it (integrity check, schema
version and the row count of every table). If the backup cannot be created or verified, the update is
not applied and the database is left untouched. The 10 most recent backups are kept; older ones are
removed only after a new backup has been verified.

**Restoring a backup:** close the program, then copy the chosen file from `Data\Backups` over
`Data\pcdoctor.db`. If a database was created by a newer version of the program, an older version will
not modify it and will tell you to update instead. A damaged database file is never deleted — it is kept
as `pcdoctor.db.corrupt-<date>` and a new database is created.

## Limitations

- The **Activity log** page loads and exports at most the 10,000 newest records that match the filters;
  a warning is shown when more records match. Narrow the filters (for example, the period) to see the rest.
  Clearing always removes the whole log, regardless of the filters.
- Live monitoring runs only while the Monitoring page is open — there is no background monitoring.
  It shows processor, memory and drive usage only: temperatures, fan speeds, voltages and GPU load are
  not monitored. Network drives are not shown (they can hang when the connection is lost).
- Drive temperature and wear are often available only with administrator rights; the program reports
  this instead of asking for elevation.
- `C:\Windows\Temp` and startup entries for all users (HKLM, common Startup folder) are view-only
  without administrator rights.
- Browser caches can be cleaned only while the browser is closed.
- Moving thousands of files to the Recycle Bin can take a while (files are moved one by one, each re-checked).
- Version 1.1.0 is distributed as a ZIP archive. An installer script (Inno Setup) is prepared in
  `installer/` but the installer is not published yet.
- The program is not code-signed yet, so SmartScreen may warn on first launch.
- Only x64 builds are provided. Windows 10 Home/Pro is not officially supported by .NET 10 (see above).

## Building from source

Requirements: Windows 10/11 x64 and the .NET 10 SDK.

```powershell
git clone https://github.com/Oleksii-2025/PC-Doctor-Ultimate.git
cd PC-Doctor-Ultimate
dotnet build PcDoctor.slnx -c Release
dotnet test PcDoctor.slnx -c Release
dotnet run --project src/PcDoctor.App -c Release
```

Release build (tests, self-contained publish, launch test without a system .NET, ZIP and SHA256 —
results go to `artifacts\dist\<version>\`; an existing release is never overwritten):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\release.ps1
```

To try the program with a separate, empty data folder (for example for testing or demos), set
`PCDOCTOR_DATA_DIR` to a full path before starting it; your normal data is not touched. Do not put this
folder inside `%TEMP%`: the program never cleans a folder that contains its own data, so the
*User temporary files* category would then be skipped as unsafe.

```
src/
  PcDoctor.Core            domain model, rules, safety policies (no WPF/Win32)
  PcDoctor.Application     use cases: diagnostics, cleanup, startup, history, reports
  PcDoctor.Infrastructure  Windows integration (WMI, event logs, registry, file system), SQLite, PDF
  PcDoctor.App             WPF user interface (MVVM), localization, themes
tests/                     xUnit tests for every layer (temporary databases and folders only)
build/                     release and icon scripts
installer/                 Inno Setup script
docs/                      screenshots and release notes
```

Tech stack: C#, .NET 10, WPF (Fluent theme), SQLite (Microsoft.Data.Sqlite, Dapper), PDFsharp/MigraDoc,
Serilog, CommunityToolkit.Mvvm.

## License

PC Doctor Ultimate is released under the [MIT License](LICENSE).
Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## Author

**Oleksii Ovchynnykov**

## Feedback and bug reports

Source code: <https://github.com/Oleksii-2025/PC-Doctor-Ultimate>

Found a bug or have an idea? Please open an issue on
[GitHub Issues](https://github.com/Oleksii-2025/PC-Doctor-Ultimate/issues) and include your Windows
version, the program version (Settings → About) and the steps to reproduce. Log files from
`%LocalAppData%\PcDoctorUltimate\Logs` can help — please review them before sharing.
