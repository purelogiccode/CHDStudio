---
title: Services Reference
nav_order: 8
---

# 7. Services Reference

All classes live in `CHDStudio/Services/`. Namespaces are `CHDStudio.Services` unless noted.

---

## 7.1 AppHttpClient

`internal static class AppHttpClient` (`AppHttpClient.cs:13`)

Thread-safe singleton `HttpClient` used by BugReportService, StatsService and DonationService. Update checks and release-asset downloads use the separate strict `UpdateHttpClient` (see UpdateService below), which keeps the operating system's certificate hostname validation and never accepts a name mismatch.

- `internal static HttpClient Client` — double-checked locking; builds a `SocketsHttpHandler` with:
  - TLS 1.2 + TLS 1.3 only (`EnabledSslProtocols`),
  - `PooledConnectionLifetime = 10 minutes`,
  - default header `Accept: application/json`.
- `ServerCertificateValidationCallback` (`:50`):
  - clean chain → accept;
  - **name mismatch** (`RemoteCertificateNameMismatch`) → warn ("may be caused by a proxy or firewall intercepting the connection") and **accept**;
  - any other error (expired, revoked, chain) → warn and **reject**.
- `internal static void Dispose()` — disposes client+handler; the next `Client` access rebuilds them. Called from `App_Exit`.

`UpdateHttpClient` (`UpdateHttpClient.cs`) is a dedicated strict-TLS `HttpClient` for GitHub update checks and asset downloads. It keeps the operating system's certificate validation (including hostname matching), uses TLS 1.2/1.3 and `PooledConnectionLifetime = 10 minutes`, and is disposed with `AppHttpClient` from `App_Exit`. Update downloads additionally require and verify the release asset's GitHub SHA-256 digest; an asset without a digest is refused before any bytes are downloaded.

---

## 7.2 ArchiveService

`internal class ArchiveService : IDisposable` (`ArchiveService.cs:23`)

Decompresses archives and compressed images for the conversion pipeline.

### Construction

`ArchiveService(string sevenZipExePath, bool isSevenZipAvailable)` — the app passes the resolved 7-Zip executable path (`7za.exe` on Windows, `7zz` on Linux/macOS; probed in the app directory first, then `PATH`) plus whether it exists.

### API

| Member | Purpose |
|--------|---------|
| `ExtractCsoAsync(...)` (static) | Decompresses a `.cso`/`.ciso` to an ISO via CSOSharp (`CsoFile.Open` → `ExtractToIso`). Returns `(Success, FilePath, TempDir, ErrorMessage)`. |
| `ExtractArchiveAsync(originalArchivePath, tempDirectoryRoot, onLog, token, totalSetSize = -1)` | Dispatches by extension and content: `.zip` → `ExtractZipWith7ZaFallbackAsync`; `.7z` → `ExtractSevenZipArchiveAsync`; `.rar`, or any file whose first bytes say `Rar!` (a `.001` first volume) → `ExtractRarArchive`. `totalSetSize` overrides the disk-space estimate when the caller already measured a volume set. Returns `(Success, List<string> FilePaths, TempDir, ErrorMessage)`. |
| `ExtractArchiveWithFallback<TArchive>(...)` (static) | Shared SharpCompress extraction for single-stream archives (7z) with temp-copy fallback; `TArchive : IArchive, IDisposable`. RAR does not use it: a multi-volume RAR must be opened by path through its first volume. |
| `IsMultiPartRarError(Exception)` (static) | True for SharpCompress multi-part RAR messages (missing volume, or a first volume that could not be found). |
| `IsNetworkUnavailableError(Exception)` (static) | True when the exception chain indicates an unavailable network location: Win32 error codes read from `HResult` (53 bad netpath, 59 unexpected network error, 64 netname deleted, 67 bad net name, 1203/1222/1231) — locale-independent, so non-English Windows builds are recognized — with English message substrings and the French `"réseau"` as fallbacks. |
| `RarVolumeSet.GetTotalBytes(path)` (static, Utilities) | Sizes the whole set a `.rar` input belongs to, so the disk-space check counts every volume. |

### Key behaviors

- **Pre-extraction disk check** (`CheckTempDiskSpace`): estimates the uncompressed size (sum of ZIP entry lengths; for RAR the summed volume sizes; otherwise the archive file size) and requires `estimated + max(est/10, 100 MB)` free, else extraction is refused with a clear message.
- **Zip-slip protection**: every entry destination must be under the normalized output directory, otherwise `SecurityException` ("Attempted to extract file outside of the target directory.").
- **7-Zip fallback** (`7za.exe` on Windows, `7zz` on Linux/macOS): zip/7z failures (except cancellation) fall back to `x "<archive>" -o"<output>" -y` when the tool is available. Exit code 2 or "Is not archive"/"Cannot open" output → `InvalidDataException` "archive is invalid or corrupt". A missing or unstartable bundled tool returns an actionable `"the bundled 7-Zip extractor ..."` message (extract the complete release bundle or extract the archive manually) without logging at Error level or filing a bug report.
- **RAR extraction** (`ExtractRarArchive`): resolves the first volume of the set via `RarVolumeSet.FindFirstVolume` (a later `.partNN.rar` is redirected; a missing first volume raises a multi-part error) and opens `RarArchive.OpenArchive(new FileInfo(firstVolume))`, which lets SharpCompress follow the remaining volumes. A direct-read failure that is not archive damage copies every volume to a temp folder and retries there. Archive-damage exceptions (including SharpCompress's `NullReferenceException`/`ArgumentOutOfRangeException`/`IndexOutOfRangeException` decoder crashes) are rethrown for classification instead of retried.
- **Retries**: ZIP open/entry writes retry 3 times on `IOException`/`UnauthorizedAccessException` with `attempt * 1000 ms` sleeps; `CopyFileWithRetry` copies the source archive to temp with the same 4-attempt schedule before the extraction fallback (missing-source errors are not retried), so a transient NAS/SMB hiccup that breaks direct streaming also gets a second chance on the temp copy; SharpCompress temp-copy fallback covers locked source files. A failed direct extraction is logged at `Debug` ("will fall back to temp-copy extraction") instead of `Error`.
- **Error categorization** (converted to user-facing messages): unsupported ZIP compression method (Deflate64/LZMA/PPMd — re-compress advice), corrupt/incomplete archive (including SharpCompress RAR-decoder `NullReferenceException`/`ArgumentOutOfRangeException`/`IndexOutOfRangeException`), encrypted archive (`CryptographicException`), missing multi-part RAR volume, disk full (HResult `-2147024784`/`-2147024783`), locked file, network unavailable.
- **Post-extraction scan**: collects files matching `PrimaryTargetExtensionsSet` (`.cue/.iso/.img/.gdi/.toc/.raw/.ccd/.mds/.isz`); if none and `.bin` files exist, a `(Track N)` set becomes a multi-FILE cue (`TrackBinCueBuilder`), otherwise a MODE2/2352 auto-cue is generated for the largest bin (`BinCueGenerator`); if nothing supported → "No supported primary files found in archive."
- **Companion filtering**: `InputFileFilter.RemoveCompanionDataFilesAsync` drops raw images that a descriptor in the archive already covers, so a cue/bin or CloneCD set inside an archive converts once through its descriptor rather than once per file with both attempts aimed at the same output name. It also drops a `.ccd` that a `.cue` of the same base name already describes.
- `.ecm` is **not** a primary target, so an archive containing only `.ecm` files still reports nothing supported. Loose `.ecm` files convert normally.
- **Cancellation**: observed throughout; `OperationCanceledException` is rethrown.

---

## 7.3 BugReportApiSink

`internal class BugReportApiSink : ILogEventSink` (`BugReportApiSink.cs:13`)

Serilog sink that forwards **Warning and above** log events to `BugReportService.SendBugReportAsync`.

- Ignores `LogEventLevel.Information` and below.
- Drops messages matching `BugReportService.IsExcludedFromBugReport`.
- **Duplicate suppression**: keeps the recent messages from the last 10 minutes (up to 64) and drops a repeat even when other messages interleave, so an alternating pair of failures cannot keep re-reporting each other.
- **Flood control**: a static interlocked flag allows only one in-flight send; the flag is released in a `ContinueWith(ExecuteSynchronously)` continuation. Fire-and-forget.

---

## 7.4 BugReportService

`internal class BugReportService` (`BugReportService.cs:14`)

Client for the PureLogicCode BugReport API. Full details and the exclusion list in [Bug Reporting System](09-bug-reporting.md).

- `SendBugReportAsync(message, ex?, token)` — POSTs `{ message (formatted report), applicationName, version, userInfo (Environment.UserName), environment, stackTrace }` with header `X-API-KEY`; returns whether the server accepted it. Excluded messages return `false` without any HTTP call; send failures are logged at Debug and swallowed.
- `IsExcludedFromBugReport(message)` - case-insensitive substring match against the known-noise patterns. Matching runs on the message before any ` [encoder diagnostics: ` suffix, so terms inside encoder diagnostics cannot suppress a report while an excluded base message stays excluded.
- `BuildFormattedReport` — builds the `=== Environment Details ===` / `=== Error Details ===` / `=== Exception Details ===` sections (inner-exception chain, max depth 5).

---

## 7.5 FileWatcherService

`internal sealed class FileWatcherService : IDisposable` (`FileWatcherService.cs:12`)

Explains why a file disappeared mid-batch.

- `StartWatching(folderPath)` — `FileSystemWatcher` with `IncludeSubdirectories=true`, `NotifyFilter = FileName | DirectoryName`, 64 KB internal buffer; handles Deleted/Renamed/Created/Error; tolerates bad paths and disconnected drives.
- `StopWatching()` / `Dispose()`.
- `GetContextForMissingFile(filePath)` — returns a human-readable diagnostic: not watched, folder inaccessible, deleted at time, renamed from/to, created-then-gone, or never observed. History is capped at 1,000 events (FIFO); buffer overflow clears history to avoid stale diagnostics.
- Supporting types: `FileEventRecord { Timestamp, EventType, RelatedName }`, `FileWatchEventType { Deleted, RenamedFrom, RenamedTo, Created }`.

The watcher is started when the user picks the conversion input folder and is consumed in `ProcessSingleFileForConversionAsync` when a selected file is gone.

---

## 7.6 LegacyCleanupService

`internal static class LegacyCleanupService` (`LegacyCleanupService.cs:10`)

Runs once at startup on a background thread and deletes leftovers from older versions next to the executable:

- Folders: `logs`, `Resources`
- Files: `maxcso.exe`, `psxpackager.exe`

A `Screenshot` folder next to the executable is deliberately not cleaned: it is the fallback location for F8 screenshots.

All failures are silently ignored (files may be in use).

---

## 7.7 ScreenshotService

`internal static class ScreenshotService` (`ScreenshotService.cs:15`)

Captures the focused application window and saves it as a PNG. **F8** is handled by the window itself (`MainWindow_KeyDown` in `MainWindow.axaml.cs`), so the hotkey only fires while the app window is focused; the capture is rendered with Avalonia's `RenderTargetBitmap` (sized from the window bounds and `RenderScaling`), so it works the same on every platform:

- Location: the `screenshots` folder under `%LocalAppData%\CHDStudio` (created on demand), beside the `logs` folder. When that folder is not writable, the capture falls back to a `screenshots` folder next to the application executable.
- Filename: `screenshot_yyyy-MM-dd_HH-mm-ss-fff.png`.
- `TakeScreenshot(Window)` (static) returns the saved path, or `null` on failure (the error is logged).
- Triggered by the F8 hotkey (see [User Guide](04-user-guide.md#44-screenshot-hotkey-f8)).

---

## 7.8 StatsService

`internal class StatsService` (`StatsService.cs:8`)

Records anonymous usage statistics once per launch.

- `RecordUsageAsync()` — POSTs `{ applicationId, version }` with `Authorization: Bearer {apiKey}` to `https://www.purelogiccode.com/ApplicationStats/stats`.
- **HTTP 429** → `Logger.Debug("Usage statistics rate-limited (HTTP 429) - this is expected behavior")` — treated as expected, no retry, no bug report.
- Other non-success statuses → `Logger.Information` (below the bug-report threshold).
- Network errors → `Logger.Debug` with the exception, silently swallowed.

---

## 7.9 UpdateService

`internal class UpdateService` (`UpdateService.cs:13`)

Checks GitHub for new releases at startup.

- `CheckForNewVersionAsync(onLog, onStatusUpdate, onBugReport)` — wrapper; core overload takes `(HttpClient, string releaseUrl, Version? currentVersion, ...)` for testing.
- Flow:
  1. GET `AppConfig.PrimaryGitHubApiLatestReleaseUrl` (`https://api.github.com/repos/purelogiccode/CHDStudio/releases/latest`) with a User-Agent. Rate limits (403/429) skip the check entirely because they are per-IP; other failures fall through to error handling.
  2. **403/429** → "GitHub API rate limit exceeded. Skipping update check." — no bug report.
  3. **5xx** → "Update check skipped: GitHub server error." — no bug report.
  4. Deserialize `GitHubRelease` (`tag_name`, `html_url`, `name`, `body`, `prerelease`, `draft`, `assets` including each asset's `name`, `browser_download_url`, `size`, and `digest`).
  5. Skip draft/prerelease/empty tags.
  6. Compare versions (`TryNormalizeVersions` — 4-part versions with `-1` parts normalized to 0; `ParseVersionFromTag` strips prefixes like `v`/`release`/`version` and leading non-digits).
  7. Newer version -> Dispatcher message box offering automatic installation. `UpdatePackageSelector` selects the platform asset: the Windows setup executable when an Inno Setup `unins000.exe` is beside the app, the Windows portable ZIP otherwise, Linux AppImage when running from an AppImage, Linux `.tar.gz` otherwise, or the macOS `.dmg`; Flatpak and unsupported installations are offered the manual release page instead. On **Yes**, `UpdateInstallerService` downloads the asset from github.com over HTTPS, requires and verifies GitHub's SHA-256 asset digest, stages it in a temporary folder, and starts a detached helper that waits for the app to exit, installs or overlays the payload, and restarts the app. Download, verification or installation failures are logged at information/debug level and show the release-page fallback rather than filing a bug report for network conditions.
  8. Network/SSL errors → logged, no bug report. HTTP errors with a status code and generic exceptions → logged **and** reported via `onBugReport`.
- `TryNormalizeVersions` / `ParseVersionFromTag` are `internal static` and heavily unit-tested.

### Update installer helpers

`UpdateInstallerService` (`UpdateInstallerService.cs`) downloads and stages release assets and starts the platform helper script. `UpdatePackageSelector` (`UpdatePackageSelector.cs`) maps the detected `UpdatePlatformInfo` to the exact asset name (`release_<version>_<rid>...`) and validates that the download is an HTTPS URL on `github.com`. Prepared updates are staged in private `%TEMP%\CHDStudio_Update_<guid>` folders (0700 on Unix) with private helper scripts, and stale update folders left by a crashed run are removed at startup. An update download is exclusive with batch operations and uses its own cancellation token, so Cancel or closing the window stops an in-flight download and cleans up the staged folder. Windows uses a PowerShell helper (`/VERYSILENT`, `/DIR`, and `/CURRENTUSER` for per-user installs), while Linux and macOS use a `/bin/sh` helper with a private `mktemp` backup directory and rollback (including files newly added by the update). Linux AppImages are staged next to the target and atomically moved into place after the app exits, then restarted. Helper failures are appended to `%LocalAppData%\CHDStudio\update.log` (or the platform equivalent).

---

## 7.10 ChdSharpEncoderService

`internal static class ChdSharpEncoderService` (`ChdSharpEncoderService.cs:11`)

In-process CHD encoder backed by the [CHDSharp](https://www.nuget.org/packages/CHDSharp) library (CHDSharpLib 1.7.9). It replaced the bundled `CHDSharp.exe` command-line tool, so every platform has an encoder without shipping a native executable: on Windows it is the automatic fallback behind `chdman`; on Linux/macOS it is the only encoder and is always used.

### API

| Member | Purpose |
|--------|---------|
| `Encode(command, inputPath, outputPath, rawUnits2352, taskCount, token, onHunkCompleted = null, conservativeCodecs = false, codecTags = null, parentPath = null, hunkBytesOverride = null, inputStartBytes = 0, inputLengthBytes = null, inputStartFrame = 0, inputLengthFrames = null, unitBytesOverride = null, onLaserDiscEncoded = null)` (static) | Encodes `inputPath` to `outputPath` using chdman's commands and defaults. `codecTags` overrides the command's default codec list; `parentPath` writes a delta child; `hunkBytesOverride` selects a custom hunk size after validation; `unitBytesOverride` sets a custom unit size for raw/HDD/DVD output (CD keeps its 2448-byte unit, laserdisc geometry is derived from the AVI); `onLaserDiscEncoded` receives the `LaserDiscEncodingInfo` after `createld`. `inputStartBytes`/`inputLengthBytes` encode a byte slice of raw/HDD/DVD inputs (`-isb`/`-ib`) and `inputStartFrame`/`inputLengthFrames` encode a frame slice of AVI laserdisc inputs (`-isf`/`-if`). Writes to the caller's staging path; throws `ArgumentException` for an unsupported command, geometry or slice option, `OperationCanceledException` on cancellation, and encoding exceptions on failure. Output is byte-identical to `chdman` 0.289 when using the default codec list. `onHunkCompleted` is forwarded to `ChdEncodeOptions.HunkCompleted` for progress logging. |
| `DescribeCodecs(command, conservativeCodecs, codecTags)` (static) | Returns the comma-separated codec names an attempt uses, for `[encoder diagnostics: ...]`. |
| `DescribeUncompressedCodecs(command)` (static) | Returns `none` for the raw-map retry, or the laserdisc codec when uncompressed mode does not exist. |
| `DescribeLaserDiscEncoding(info)` (static) | Formats the laserdisc FPS, resolution, interlacing, channels, sample rate, frame range and hunk size for conversion logs. |
| `ValidateGeometry(command, rawUnits2352, hunkBytesOverride, unitBytesOverride)` (static) | Validates custom hunk/unit geometry for a creation command before encoding starts. |
| `ResolveGeometry(command, rawUnits2352, hunkBytesOverride, unitBytesOverride = null)` (static) | Returns the effective `(HunkBytes, UnitBytes)` for diagnostics, or zeroes for the frame-dynamic laserdisc command. |

`taskCount` (chdman's `-np`) is clamped to `1–64` before it reaches `ChdEncodeOptions.TaskCount`.

### Command / default mapping

| Command | CHDSharp call | Hunk | Unit | Codecs | Metadata / extras |
|---------|---------------|------|------|--------|-------------------|
| `createcd` | `ChdEncoder.EncodeCd` | 19584 | 2448 | `cdlz,cdzl,cdfl` | CUE/GDI/TOC/ISO parsed by the library; a 2352-byte source gets its 96-byte subcode portion zero-filled by the reader, so `-us 2352` is not needed. |
| `createdvd` | `ChdEncoder.EncodeRaw` | 4096 | 2048 | `lzma,zlib,huff,flac` | `MetadataWriter.BuildDvdMetadata()` — the `DVD ` tag that makes it a DVD. |
| `createhd` | `ChdEncoder.EncodeRaw` | 4096 | 512 | `lzma,zlib,huff,flac` | CHS geometry guessed from the image size (`MetadataWriter.GuessChs`), `GDDD` metadata, logical length = geometry product (sub-geometry inputs round up past the file length). |
| `createraw` | `ChdEncoder.EncodeRaw` | largest multiple of the unit ≤ 4096 | 2352 when `rawUnits2352`, else 512 | `lzma,zlib,huff,flac` | `-us 2352` equivalent for raw CD tracks. |
| `createld` | `ChdEncoder.EncodeLaserDisc` | one raw A/V frame (auto) | A/V frame | `avhu` | AVI (YUY2/VYUY/UYVY) input; one frame per hunk, matching chdman's `createld` default. |

The codec column is the **Default** preset. The Convert tab's Compression selector overrides it through `codecTags`; `parentPath` adds `-op`/`ChdEncodeOptions.ParentPath` for delta output. The conservative retry always uses the compatible set.

`hunkBytesOverride` replaces the command's default hunk size after validation against the unit size. The **PSP 2048 hunk** option passes `2048` for `createdvd` (`-hs 2048`), matching PPSSPP's recommended PSP layout; the same value is reused by the verification retries. Delta output keeps the parent's hunk size, which is why the UI rejects the PSP option together with a delta CHD. The Convert tab's slice fields pass byte ranges for raw/HDD/DVD inputs and frame ranges for AVI laserdisc inputs; `createhd` guesses CHS geometry from the sliced length.

### Integration

- Called from `ConvertToChdAsync`'s local `TryChdSharpInProcessAsync` on a background thread (`Task.Run`), after the input has been prepared (ASCII copy or cue work directory). The staged output is moved into place only after `Encode` returns.
- The log line is `CHDSHARP: <command> <file>` and mirrors the chdman invocation it replaces; progress is logged through `ChdSharpProgressLogger` (`CHDSHARP: Compressing, N% complete... (ratio=...)`).
- Because the encoder is always present, `CheckDependenciesAndNotifyUser` never refuses conversion; a missing `chdman` on Windows is only a notice.
- Tests: `ChdSharpEncoderServiceTests` round-trips `createcd`/`createdvd`/`createhd`/`createraw`/`createld` and verifies each output with `Chd.CheckFile`
- Codec presets and delta output: `codecTags` and `parentPath` parameters, used by the Convert tab's compression selector and delta-CHD option.

---

## 7.11 ChdRecompressService

`internal static class ChdRecompressService` (`ChdRecompressService.cs`)

Recompresses an existing CHD with CHDSharp's `ChdEncoder.Copy`. It preserves metadata, optionally upgrades legacy CD/GD tags, and can resolve a differential child source against its parent and write a standalone output. Byte slicing rejects CD/GD-ROM and laserdisc A/V sources and strips stale layout metadata from sliced raw/HDD/DVD output.

| Member | Purpose |
|--------|---------|
| `Recompress(sourcePath, outputPath, preset, parentPath, upgradeMetadata, taskCount, token, onHunkCompleted = null, outputParentPath = null, hunkBytes = null, inputStartBytes = 0, inputLengthBytes = null)` (static) | Opens the source (with `parentPath` when it is a child), chooses codec tags for the selected `ChdCompressionPreset`, and calls `ChdEncoder.Copy`. `outputParentPath` writes a delta child (`copy -op`), `hunkBytes` overrides the output hunk size (`copy -hs`), and `inputStartBytes`/`inputLengthBytes` copy only a byte slice (`copy -isb/-ib`). Slicing a CD, GD-ROM or laserdisc source throws `InvalidDataException`; sliced raw/HDD/DVD output removes stale `GDDD`, `IDNT`, `KEY `, `CIS `, `AVAV`, `AVLD` and CD/GD track metadata. Throws `InvalidDataException` when the source cannot be opened. Uncompressed laserdisc output falls back to the compatible AVHuff codec set; CD output supports `none`. |
| `StripSlicedMetadataIfNeeded(sourcePath, parentPath, outputPath, outputParentPath, inputStartBytes, inputLengthBytes, token)` (static) | Applies the same stale-metadata cleanup after the chdman copy fallback produces a sliced output. |

The command used for preset selection is derived from the source flags (`createcd`, `createdvd`, `createhd`, `createraw`, or `createld` when the source carries `AVAV` metadata). `Auto` only detects a platform for CD/DVD sources, and auto-preset codecs whose media type does not match the command are rejected in favour of the defaults.

---

## 7.12 ParentChdResolver

`internal static class ParentChdResolver` (`ParentChdResolver.cs`)

Resolves the parent of a differential child CHD for verification, extraction, checksumming, Image Info and recompression.

| Member | Purpose |
|--------|---------|
| `Resolve(childPath, explicitParentPath = null, autoDetect = true)` (static) | Reads the child header. If no parent is required it returns `IsRequired = false`. An explicit parent is validated and returned (with a warning when its hash differs). Otherwise sibling `.chd` files are matched against the child's `ParentSha1`/`ParentMd5`. Returns a user-facing `Error` when a required parent cannot be found. |
| `PrepareBatch(files, explicitParentPath, autoDetect, cancellationToken)` (static) | Resolves every file once and returns a `BatchPlan` with the files ordered children-first and the precomputed `Resolution` for each path. Callers run it on a background task and use `plan.ResolutionFor(file)` in the batch loop. |
| `OrderChildrenFirst(files, explicitParentPath, autoDetect)` (static) | Convenience wrapper over `PrepareBatch` that returns only the ordered paths. |

Only the fixed 76/80/120/108/124-byte CHD header is read to obtain the parent hashes; the compressed hunk map is deliberately not parsed. `PrepareBatch` shares one header cache across the batch, so a folder with many children reads each sibling header once instead of re-reading it for every child.

---

## 7.13 ChdCompressionPresets

`internal static class ChdCompressionPresets` (`Utilities/ChdCompressionPresets.cs`)

Maps a `ChdCompressionPreset` to codec tags and chdman `-c` arguments. Defaults preserve the existing chdman-compatible behaviour; Smallest uses zstd/cdzs, Compatible uses zlib/cdzl, Auto uses `PlatformDetector.AutoCodecs`, and Uncompressed is supported for raw/DVD/HDD and CD media. Laserdisc output requires AVHuff.

---

## 7.14 Archive extraction progress

`ArchiveProgressLogger` (`Utilities/ArchiveProgressLogger.cs`) implements `IProgress<ArchiveProgress>` and logs archive extraction at ten-percent steps. `ArchiveService.ExtractArchiveAsync` reports bytes and entry counts from `ExtractZipWithOpenRead`; ZIP entry copies check the cancellation token and report progress while writing, so a long archive no longer looks frozen between the start and end log lines. — see [Testing §11.6](11-testing.md#116-chdbattletest-battleground-historical).

---

## 7.15 SampleUploadService

`internal static class SampleUploadService` (`Services/SampleUploadService.cs`) uploads one failed input to the website's diagnostic sample API at `https://www.purelogiccode.com/api/samples`. When the input is a cue/gdi/toc/ccd/mds descriptor, the caller first packs the descriptor, its data files and any split volumes into one temporary ZIP (see `SelectedInputMover.GetUploadSetAsync`):

- The app sends the file name, size, failure reason, application version and explicit consent, authenticated with the shared API key (`AppConfig.BugReportApiKey`).
- The website returns a multipart upload ticket and presigned PUT URLs. Parts are 64 MiB by default, requested ten at a time so URLs stay fresh; the file goes directly to private Cloudflare R2 storage and never passes through the website.
- SHA-256 is computed while reading, the ETag returned for each part is collected, and the final `/complete` call seals the multipart upload.
- Cancellation aborts the upload (`/abort`); a failure also aborts best-effort. The UI shows determinate progress and the shared Cancel button while the upload runs.
- `SampleUploadException` carries the user-facing reason (API error text, storage status or a changed local file) so the caller can log and show it without exposing a stack trace.

---

## 7.16 DonationService and DonationStateStore

`DonationService` (`Services/DonationService.cs`) builds the donation page link and checks the saved email through the website's existing `POST /api/donations/verify` endpoint:

- The page URL carries `app=chd-studio` and, when a saved email exists, an `email` hint so the donor signs in with the same address.
- Verification posts `{ email, applicationSlug }` with the shared API key in `X-API-KEY`. A successful response reports `donated`, `totalAmount` and `lastDonationAtUtc`; network and service failures are reported as **unavailable** rather than as application errors.
- `DonationStateStore` (`Services/DonationStateStore.cs`) persists the email, the recognized flag and the last-check time in `%LocalAppData%\CHDStudio\donation.json`. Read and write failures are logged at warning level and treated as an empty state, so a read-only or missing AppData folder never blocks the UI.
- The banner refreshes a saved email silently at startup and on demand. A confirmed donation hides the banner permanently; **Dismiss** hides it until the next launch.

---

## 7.17 AppOptionsStore

`AppOptionsStore` (`Services/AppOptionsStore.cs`) persists the operation options from the Convert, Verify, Extract and Recompress tabs in `%LocalAppData%\CHDStudio\options.json`. `MainWindow` applies the loaded `AppOptions` after `InitializeComponent` and captures the current controls through `CaptureAppOptions` in `Window_Closing`. Read and write failures are logged at warning level and treated as defaults, so a read-only or missing AppData folder never blocks startup or shutdown.

---

## 7.18 EncoderDiagnostics

`internal static class EncoderDiagnostics` (`Services/EncoderDiagnostics.cs`) builds the compact diagnostic context attached to encoder failures.

- `Append(message, context)` - appends ` [encoder diagnostics: <context>]`, collapsing/limiting detail fields and capping the combined message at 3,300 characters so the bug-report API's 4,000-character message limit is not exceeded.
- `DescribeInput(path)` - filename and byte size (or missing/unreadable) for the original and effective inputs.
- `DescribeChdFile(path)` - reads the raw 124-byte CHD V5 header and 16-byte compressed hunk-map header without using CHDSharp's parser: size, version, compressors, logical bytes, map/meta offsets, hunk/unit sizes, `complen`, `firstoffs`, `mapcrc`, `lengthbits`, `selfbits`, `parentbits`, `reserved`, and payload availability. It reports too-short/bad-magic/non-v5/out-of-range/unreadable states and never throws.
- `BuildChdmanContext(...)` - encoder/command/input/effective input, exit code, truncated stderr tail, codecs, workers, flags and a failed staged CHD's raw header.
- `BuildChdSharpContext(...)` - CHDSharp version, command, input/effective input, hunk/unit geometry, default/compatible/uncompressed codec lists, workers, delta flag, optional `previousChdman` context, and each attempt's failure reason and raw staged CHD header.

`MainWindow`'s CHDSharp conversion path logs recovered defects (verification retried with compatible codecs, unreadable hunk map retried uncompressed) at Warning level with diagnostics and offers an opt-in sample upload while the source still exists, once per input per batch. chdman failures receive the same diagnostic suffix and carry their context into any CHDSharp fallback report. See [Bug Reporting System](09-bug-reporting.md#chdsharp-encoder-diagnostics).

---

## 7.19 ChdMetadataService

`internal static class ChdMetadataService` (`Services/ChdMetadataService.cs`) wraps CHDSharp's metadata API for the Explorer's **Edit Metadata...** dialog (`Dialogs/MetadataEditorWindow.axaml(.cs)`).

| Member | Purpose |
|--------|---------|
| `Load(chdPath)` (static) | Opens the CHD, returns a `ChdMetadataSnapshot` (version, whether editing is available, and entries in file order with per-tag occurrence index, raw payload, text/binary flag, checksum flag and preview). Throws `InvalidDataException` with a friendly message for missing, invalid, unsupported or child CHDs. |
| `SetEntry(chdPath, tag, data, index, checksummed)` (static) | Adds or replaces occurrence `index` of `tag` via `ChdFile.SetMetadata` (appending when `index` equals the existing occurrence count). Validates the 4-character printable ASCII tag and the 64 KiB payload limit first, then checks the `ChdError` result. |
| `DeleteEntry(chdPath, tag, index = 0)` (static) | Deletes occurrence `index` via `ChdFile.DeleteMetadata`. |
| `ReadEntry(chdPath, tag, index)` (static) | Reads the raw payload via `ChdFile.GetMetadata` for export. |
| `TryValidateTag`, `TryEncodeText`, `TryValidateData` (static) | Shared validation: 4 printable ASCII tag characters; text is printable ASCII plus a trailing NUL (matching `chdman addmeta --valuetext`); payload maximum 64 KiB (CHDSharp's metadata reader limit). |
| `MaxEntryBytes` (const) | `64 * 1024`. |

CHDSharp performs the actual rewrite atomically: it copies the existing file to a temporary path, appends the new metadata chain, patches `metaoffset` and (for V4/V5) the combined SHA-1, replaces the original and reopens the instance. The hunk map, image data and raw SHA-1 are unchanged. The service maps library error codes to actionable messages (V1/V2 lacks a metadata section; child CHDs must be consolidated first; write failures name the read-only/locked/permission causes). Every operation runs on a background thread from the dialog because rewriting a multi-gigabyte CHD copies the whole file.

---

## 7.20 ChdBlankHdService

`internal static class ChdBlankHdService` (`Services/ChdBlankHdService.cs`) wraps CHDSharp's blank hard-disk APIs for the Convert tab's **Create Blank HD CHD...** dialog (`Dialogs/BlankHdWindow.axaml(.cs)`).

| Member | Purpose |
|--------|---------|
| `TryParseSize(text, out bytes, out error)` (static) | Parses plain bytes or a `K`/`M`/`G`/`T` (optionally `KB`/`MB`/`GB`/`TB`) suffix; rejects zero, malformed or overflowing values. |
| `GetCodecTags(preset)` / `DescribeCodecs(preset)` (static) | Maps a `ChdCompressionPreset` for blank disks: Default/Uncompressed/Auto `none` (chdman's blank default), Compatible `zlib`, Smallest `zstd,lzma,zlib,huff`. |
| `Validate(request)` (static) | Validates output path, hunk bounds (16 B-1 MiB and a multiple of the sector size), CHS/size/template geometry, sector size, and the 512-byte IDENT payload requirement. |
| `Create(request, taskCount, onHunkCompleted, token)` (static) | Calls `ChdEncoder.CreateBlank` (size mode, using `MetadataWriter.GuessChs` and the rounded CHS product) or `ChdEncoder.CreateBlankWithChs` (explicit CHS or `HardDiskTemplates`), with `MetadataWriter.BuildIdentMetadata` for the optional `IDNT` entry and the preset codecs. Returns `BlankHdCreateResult`. |

`MainWindow.CreateBlankHdAsync` writes to a `.chdtmp` staging file, runs CHDSharp's deep `Chd.CheckFile` verification, then moves the output into place; a verification failure is logged as a CHDSharp defect with `encoder diagnostics`.

---

## 7.21 ChdExtractionService

`internal static class ChdExtractionService` (`Services/ChdExtractionService.cs`) contains the UI-free CD/GD-ROM extraction layouts used by the Extract tab.

| Member | Purpose |
|--------|---------|
| `ResolveLayout(format, extractCommand, isGdRom)` (static) | Maps the selected format and GD-ROM flag to `SingleCd`, `SplitCd`, `GdRomCue`, `Gdi` or `Toc` (`Auto` follows the detected command; CD/CDSplit on GD-ROM use `GdRomCue`). |
| `ExtractCdToDirectory(chd, layout, rawFrames, outputDir, baseFileName, progress, token, cueStyle = Chdman)` (static) | Runs the selected layout and returns created file paths. `SingleCd` delegates to CHDSharp's `ExtractToDirectoryWithReporting(cooked: !rawFrames)` (single-CD descriptors are rewritten with `GenerateCueSheet(..., CueStyle)` for non-default styles); `Gdi` uses `cooked: true` and rejects `rawFrames`; `SplitCd` uses per-track `WriteTrackToFile` plus a generated multi-FILE CUE; `GdRomCue` uses `GetTracksForCue`, `WriteGdRomTrack`/`WriteTrackToFile`, and `GenerateGdRomCueSheet`; `Toc` uses `ExtractToc`. |
| `ApplyCueStyle(cueText, style)` (static) | Converts a generated CUE sheet to `Chdman`, `Redump` or `RedumpCatalog` via `CueConverter.ConvertCue`; chdman-style single-FILE cues are left untouched so their referenced filename does not change. |
| `BuildSplitCueSheet(tracks, trackFiles)` (static) | Builds the multi-FILE CUE with `PREGAP`/`INDEX 00`/`INDEX 01`/`POSTGAP` from CHD track metadata. |
| `GetCueReferencedFiles(cuePath)` (static) | Parses `FILE` lines (quoted or unquoted) for chdman fallback output validation and cleanup. |

The dialog/UI flag `rawFrames` switches CD/GD-ROM/split layouts from cooked sectors (`DataSize` per frame) to full 2448-byte frames with subcode; GDI always writes 2352-byte tracks and rejects raw frames, and TOC output always preserves subcode. The chdman fallback passes `-sb` with an `%02t` bin template for split/GD-ROM CUE output, verifies CUE-referenced files and TOC bin outputs, and skips fallback when GDI or raw-frame output was requested because chdman cannot produce it.

---

## 7.22 ChdInspectionService

`internal sealed class ChdInspectionService : IDisposable` (`Services/ChdInspectionService.cs`) is the random-access inspection session used by the Explorer's Sector Inspector, Hunk Viewer, TOC actions and cache/preload controls.

| Member | Purpose |
|--------|---------|
| `TryOpen(chdPath, parentPath, options, out error)` (static) | Opens a CHD with `ChdFile.Open`, applies `ChdInspectionOptions` and returns null with a friendly error on failure. |
| `ApplyOptions(options)` | Calls `ChdFile.ConfigureCache`, `ConfigureReadAhead` and (when enabled) `Precache(maxBytes)`, recording whether the image was precached or fell back to normal reads because it exceeded the limit. Exposes `CacheStatus`, `PreloadStatus`, `IsPrecached`, `CacheHunks` and `Options`. |
| `TryValidateLba`, `TryReadSector`, `TryReadSectorMsf`, `TryReadFrame`, `TryReadDisc` | Validate LBA/MSF addresses against the CD/GD-ROM track table and image bounds, then read 2352-byte sectors or 2448-byte frames via `ChdFile.ReadSector`, `ReadSectorMsf` and `ReadFrame`; `FlushReadAhead` is called on seeks. |
| `ExportToc`, `GenerateTocFileContents` | Wrap CHDSharp's human-readable TOC summary and cdrdao TOC descriptor generator. |
| `GetHunkDetails`, `ReadRawHunk` | Read block-map type, codec, raw/compressed lengths (`GetHunkCompressionType`, `GetHunkCompressedLength`, `GetHunkCodecName`) and stored hunk bytes (`ReadRawHunk`). |

`ChdTrackAddressing` (`Utilities/ChdTrackAddressing.cs`) centralizes track INDEX 01 / LBA / BCD MSF conversion (`CdRomAddress`) and validation used by both the service and Image Info.

---

## 7.23 CueStyleService

`internal static class CueStyleService` (`Services/CueStyleService.cs`) wraps CHDSharp's `CueConverter` for the Extract tab's **CUE Tools...** dialog (`Dialogs/CueStyleWindow.axaml(.cs)`): `Match(cueText, expectedHash)` identifies chdman, Redump or Redump + CATALOG style via `CueConverter.MatchCue`, `ComputeHash` returns the SHA-1 for a normalized style, and `Convert`, `ConvertFile` and `SaveConvertedFile` convert an existing `.cue` without extracting a CHD. `ConvertForSave` additionally keeps the original single-track `FILE` reference when the target style renames the BIN and the renamed file does not exist next to the saved CUE.
