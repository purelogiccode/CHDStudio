---
title: Application Data
nav_order: 13
---

# 12. Application Data

Everything the application persists lives under the per-user AppData folder:

```
%LocalAppData%\CHDStudio\
├── logs\                          # Serilog rolling log files
│   └── CHDStudio-YYYYMMDD.log   (daily roll, 10 MB size roll, 7 files retained)
├── donation.json                  # donation email and last recognized status
├── options.json                   # operation options restored on the next launch
└── screenshots\                   # F8 captures
    └── screenshot_yyyy-MM-dd_HH-mm-ss-fff.png
```

`%LocalAppData%` resolves to `C:\Users\<user>\AppData\Local` on a standard install. F8 screenshots are saved into the `screenshots` folder beside `logs`; a `screenshots` folder next to the executable is used only when AppData cannot be written.

## 12.1 Logs

- Configured in `App.axaml.cs` `ConfigureSerilog`.
- **File sink**: `%LocalAppData%\CHDStudio\logs\CHDStudio-.log`, daily rolling (`RollingInterval.Day`) with a 10 MB size roll (`rollOnFileSizeLimit`), **7 files retained**, minimum level **Debug**, invariant-culture timestamps `{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}`.
- **Debug sink** (visible in the Visual Studio debugger output) and the **BugReportApiSink** (warning+, see [Bug Reporting System](09-bug-reporting.md)).
- The in-app **LogViewer** shows the same messages. Lines are queued (oldest dropped past 2,000) and flushed in batches of at most 200 lines every 100 ms, a single line is capped at 2,000 characters, and the text is capped at 50,000 characters (`MaxLogLength`), so a large log cannot freeze the window; the **AppData** title-bar button opens `%LocalAppData%\CHDStudio` in Explorer.

## 12.2 Screenshots

- While the application window is focused, **F8** captures that window with Avalonia's `RenderTargetBitmap` and saves it as `screenshot_yyyy-MM-dd_HH-mm-ss-fff.png` in `%LocalAppData%\CHDStudio\screenshots` (folder created on demand).
- When that folder cannot be written, the capture falls back to a `screenshots` folder next to the executable.
- The saved path is logged in the app ("Screenshot saved: ...").

## 12.3 Donation State

- `donation.json` stores the email entered in the donation banner, whether a completed donation was recognized (`HasDonated`) and the UTC time of the last check. It is read by `DonationStateStore` and is never written when the file cannot be read.
- The email is sent to the website only when the user clicks **I already donated** or when a previously saved email is refreshed silently at startup. It is never included in log messages.
- Deleting the file removes the saved email and makes the banner visible again on the next launch.

## 12.4 Saved Options

- `options.json` stores the option controls from the Convert, Verify, Extract and Recompress tabs: subfolder search, delete-originals toggles, smaller-files-first, the per-file time limit, Force CD/DVD and PSP hunk mode, conversion slice start/length, compression presets, checksum and header-repair choices, the parent auto-detection toggles, the extraction output format, raw-frame mode, CUE style, extraction slice start/length, the delta-child option, the recompression hunk-size override, recompression delta output, and recompression slice start/length.
- `AppOptionsStore` writes the file when the window closes and applies it at startup before the window is shown. Selected folders and parent CHD paths are intentionally not persisted.
- A missing or unreadable file falls back to the defaults (recursive search off, originals kept, 15-minute time limit, Default compression, Auto extraction format, parent auto-detection on). Read and write failures are logged at warning level and never block startup or shutdown.
- Deleting the file restores the defaults.

## 12.5 Temporary Directories

Temp directories use the **system temp folder** by default; a folder at a drive root is only created when the system temp path is unsafe to hand to chdman (non-ASCII or near MAX_PATH) or its volume cannot hold the operation:

- Pattern: `CHDStudio_Temp_<guid>` under the system temp folder, or `{drive}\CHDStudio_Temp\` as the fallback (`PathUtils.GetBestTempDirectory`, see [Utilities Reference](08-utilities-reference.md#81-pathutils)).
- Downloaded automatic updates are staged separately in `CHDStudio_Update_<guid>` under the system temp folder (private permissions on Unix) and removed after a successful install or when preparation fails/cancels.
- Raw CD images that need a generated cue are staged in `{drive}\CHDStudio_Temp\` on the image's own volume, because chdman resolves a cue's `FILE` entry relative to the cue's directory.
- Used for: archive extraction, CSO decompression, PBP/CCD cue generation, retry-via-temp-copy fallback, and cue work directories.
- **Cleanup**: temp dirs are deleted after each file is processed; an emptied `CHDStudio_Temp` folder is removed with them, and at startup leftover `CHDStudio_Temp_*` and stale `CHDStudio_Update_*` folders older than one hour (plus stale Explorer extractions older than a day) are removed (`CleanupLeftoverTempDirectories`, `MainWindow.axaml.cs`). Fresh folders are kept so an in-flight conversion's output is never unlinked.

## 12.6 What Lives Next to the Executable

| Item | Purpose |
|------|---------|
| `CHDStudio.exe` | The application |
| `chdman.exe` / `chdman_arm64.exe` | MAME CHD tool (Windows; must stay next to the exe) |
| `7za.exe` / `7za_arm64.exe` | 7-Zip fallback extractor (Windows) |
| `7zz` + `7-Zip-License.txt` | Official 7-Zip 26.03 console build (Linux/macOS) |
| `CHDSharp.dll`, `Avalonia` assemblies, etc. | Managed dependencies (copy-local); CHDSharp powers the built-in in-process encoder |
| `CCDSharp.dll`, `CSOSharp.dll`, `PBPSharp.dll`, `MDSSharp.dll`, `ISZSharp.dll` | In-house libraries |

Legacy leftovers (`logs` and `Resources` folders; `maxcso.exe`, `psxpackager.exe`) are deleted automatically at startup by `LegacyCleanupService` (see [Services Reference](07-services-reference.md#76-legacycleanupservice)). A `Screenshot` folder next to the executable is left alone because it is the fallback location for F8 captures.

## 12.7 Network Endpoints

| Endpoint | Purpose |
|----------|---------|
| `https://www.purelogiccode.com/bugreport/api/send-bug-report` | Bug reports (POST, `X-API-KEY` header) |
| `https://www.purelogiccode.com/api/samples` | Diagnostic sample uploads: create ticket, request presigned part URLs, complete/abort (POST, `X-API-KEY` header); file parts go directly to private Cloudflare R2 storage |
| `https://www.purelogiccode.com/ApplicationStats/stats` | Anonymous usage stats (POST, Bearer token) |
| `https://www.purelogiccode.com/api/donations/verify` | Donation recognition (POST, `X-API-KEY` header and the saved email) |
| `https://api.github.com/repos/purelogiccode/CHDStudio/releases/latest` | Update checks (GET, User-Agent, strict-TLS `UpdateHttpClient`) |
| `https://github.com/purelogiccode/CHDStudio/releases/download/...` | Automatic update downloads after user approval (GET, User-Agent, strict TLS; SHA-256 digest required and verified against the release asset) |

Bug reports, stats and donation verification go through the shared `AppHttpClient` singleton; update checks and downloads go through the dedicated strict-TLS `UpdateHttpClient` (see [Services Reference](07-services-reference.md#71-apphttpclient)).
