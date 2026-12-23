---
title: Extraction & Verification
nav_order: 7
---

# 6. Extraction & Verification (Technical)

This page covers the internals of the two CHD-consuming workflows. References are to `CHDStudio/MainWindow.axaml.cs` unless noted.

---

## 6.1 Extraction

### Entry & batch loop

`StartExtractionButton_ClickAsync` (`:693`) validates paths, reads options (subfolders, delete original, optional parent CHD and auto-detection), and calls `PerformBatchExtractionAsync` (`:1355`), which runs `CheckDiskSpaceAsync` off the UI thread (extraction mode: warns when output free space < total input size) and then loops per file with `ExtractChdAsync` (`:2123`). Before the loop, `ParentChdResolver.PrepareBatch` runs off the UI thread: it reads each CHD header once, resolves parents (and orders children before their parents), and the loop reuses those resolutions. A child without a parent fails with a clear message instead of a bare `Chderrrequiresparent`. The built-in reader opens the file with `ChdFile.Open(chd, parentPath, ...)`, laserdisc extraction uses the parent-aware `ExtractLaserDisc` overload, and the chdman fallback adds `-ip <parent>`.

### Format selection

`GetSelectedExtractCommandAsync`:

| UI choice | chdman command |
|-----------|----------------|
| Auto | `DetectChdExtractCommandAsync` — CHD flag detection |
| CD (.cue) | `extractcd` — single BIN for CD, Redump split CUE/BIN for GD-ROM |
| CD split BIN/CUE (.cue) | `extractcd` — one BIN per track (GD-ROM Redump layout) |
| TOC (.toc) | `extractcd` — TOC descriptor plus single BIN |
| DVD (.iso) | `extractdvd` |
| GDI (.gdi) | `extractcd` — requires a GD-ROM image |
| HDD (.img) | `extracthd` |
| Laserdisc (.avi) | `extractld` |

Detection opens the CHD with CHDSharp and reads its flags: `IsDvd` → `extractdvd`; `IsHdd` → `extracthd`; `IsCd`/`IsGdRom` → `extractcd`; **no CD/DVD/HDD metadata** → `extractld` (A/V laserdisc). Output extension: explicit per radio button, or for Auto derived from the detected command — and when Auto yields `extractcd` with `ChdFile.IsGdRom` (`IsGdRomChdAsync`), the extension becomes `.gdi` instead of `.cue`. A GD-ROM selected as CD or split BIN/CUE uses `ChdExtractionLayout.GdRomCue` (Redump CUE/BIN) rather than GDI.

### Output path

The subfolder structure of the input is preserved under the output folder (`GetSafeRelativePath`). Nothing existing is deleted to make room: an extraction whose output would land on files of the same name is diverted into a subfolder instead (see below).

### Extracting into the source folder

The output folder may be the same as the input folder. Extraction is the workflow where that needs care, because **the output takes the CHD's base name**: extracting `Game.chd` produces `Game.cue` plus its track files, so left alone it would replace a cue/bin set kept beside the CHD.

Rather than overwrite those files, or stop to ask, the extraction is diverted. When any file it is about to write already exists, the whole set goes into a subfolder named after the disc — `Game\Game.cue`, `Game\Game (Track 1).bin` and so on — and the existing files are left untouched. `PathUtils.ReserveFreeSubdirectory` chooses the name, stepping to `Game (2)`, `Game (3)` and so on when something already occupies it.

The diversion happens only when there is a real clash. Extractions with nothing in their way still land directly in the output folder, so the layout is unchanged for everyone else, and no setting controls this. One line in the log says where the files went.

Two properties make it safe to do without asking:

*   A descriptor's `FILE` entries are relative and the track files travel with it, so a diverted `.cue`/`.gdi` set stays valid with no rewriting.
*   The clash is tested after extraction into the temp directory but before anything is moved, so the decision uses the real output names rather than a guess at the extension.

### Single-file extraction (DVD/HDD)

`ExtractChdToSingleFile`: a `FileStream` is created with `FileMode.Create`, and the CHD is streamed out in 4 MB buffers with a per-chunk `token.ThrowIfCancellationRequested()` and `CHDSHARP: Extracting, N% complete...` progress. Cancellation deletes the partially extracted file.

### Laserdisc extraction (A/V)

When the detected command is `extractld` (or the user forced **Laserdisc (.avi)**), the built-in encoder calls `ChdEncoder.ExtractLaserDisc(chdFile, outputFile, 0, null, token)` — CHDSharp's MAME-parity AVI writer — so A/V CHDs extract in-process even where no chdman is installed. The reader is configured with read-ahead first (see below), and a failure falls through to the same chdman fallback as any other decode failure.

### Multi-track extraction (CD/GDI/TOC)

`ExtractChdTracksToDirectory`:

1. Creates `_extract_temp_<guid>` **inside the target directory**.
2. Calls `ChdExtractionService.ExtractCdToDirectory` with the resolved `ChdExtractionLayout`, the optional raw-frame flag (not supported by GDI), and the selected `ChdCueStyle`:
   - **SingleCd** - `chd.ExtractToDirectoryWithReporting(..., cooked: !rawFrames)` writes one `<base>.bin` plus `<base>.cue`; `cooked:true` matches `chdman extractcd` (each 2448-byte frame is stripped to its `DataSize` bytes, subcode omitted, audio byte-swapped). `rawFrames` keeps full 2448-byte frames. Non-default CUE styles are generated with `ChdFile.GenerateCueSheet(name, CueStyle)` (`CueConverter`).
   - **SplitCd** - writes one `<base>NN.bin` per track with `WriteTrackToFile(..., cooked: !rawFrames)` and builds a multi-`FILE` CUE from the CHD track metadata (including `PREGAP`, `INDEX 00/01` and `POSTGAP`), then applies the selected `ChdCueStyle` (Redump + CATALOG prepends `CATALOG 0000000000000`).
   - **GdRomCue** - `GetTracksForCue()`, per-track `WriteGdRomTrack(..., cooked: true)` or the raw-frame writer using the same Redump track-boundary/pregap fixup when raw frames are requested, then `GenerateGdRomCueSheet` creates the Redump split CUE with `REM SINGLE-DENSITY/HIGH-DENSITY AREA` markers and pregap fixup, with the selected CUE style applied. Regular CD and GD-ROM `<base>.cue` selections use this layout for GD-ROM, instead of silently producing a GDI.
   - **Gdi** - `ExtractToDirectoryWithReporting(..., cooked: true)` writes the per-track 2352-byte files and `<base>.gdi`; it requires a GD-ROM image and rejects raw 2448-byte frames because the GDI descriptor declares 2352-byte tracks.
   - **Toc** - `chd.ExtractToc` writes `<base>.toc` and a single `<base>.bin` with subcode preserved (`cooked` does not apply to TOC).
3. Picks the destination: the target dir, or a fresh subfolder named after the disc when any extracted file would clash with something already there (`ReserveFreeSubdirectory`). Then moves each extracted file into it.
4. On success the temp dir is deleted; on failure the temp dir is **kept** and a warning logs the number of remaining files ("Partial extraction: N file(s) remain in temp directory: ...") so the user can inspect/clean up.
5. Moves go through `RetryingFileOperations.TryMoveAsync` (retry with backoff, ~45 s) so transient locks (antivirus/indexer) don't abort the whole disc extraction; a move that still fails after retries throws and the partial-extraction path handles the rest. The `TryDeleteAsync` on the destination remains only as a guard against a file appearing between the clash test and the move - after step 3 the destination is expected to be free.

### Read performance

Before extracting, the app calls `chd.ConfigureReadAhead(16)` (`ExtractionReadAheadHunks`): CHDSharp pre-decompresses the next 16 hunks in the background on its own workers, so sequential reads are not gated on one hunk at a time. This applies to the single-file (DVD/HDD) and multi-track (CD/GDI) paths; the laserdisc writer opens its own reader inside CHDSharp.

Single-file extraction supports a slice: `extractdvd`/`extracthd` (and the `extractraw` fallback) take a byte range through `ExtractChdToSingleFile(startOffset, length)`, validating the start/length against `TotalBytes`; `extractld` passes the frame start/length directly to `ChdEncoder.ExtractLaserDisc`. CD/GDI/TOC extraction ignores the slice options.

### Archive extraction responsiveness

Archive preflight no longer runs on the UI thread. `PathUtils.GetBestTempDirectory` only considers the input, output and system-temp drives, filters `DriveType.Network` before touching `IsReady`, and therefore cannot stall on a disconnected mapped drive. `ArchiveService.CheckTempDiskSpaceAsync` computes the ZIP uncompressed size in `Task.Run`, and `ExtractZipWithOpenRead` copies each entry with a cancellation check and reports `ArchiveProgress` bytes/entries. `ArchiveProgressLogger` logs every 10%, so a long ZIP extraction visibly updates the log instead of looking frozen until it finishes. This was the cause of the repeated ~21-second stalls in batches whose input folder sat beside a disconnected network drive.

### CHD open failures

`ChdFile.Open` errors are logged with the CHDSharp message and the file is marked failed; the batch continues. Typical messages: "Not a valid CHD file" (bad magic), "Invalid or corrupt data" (structure broken), "Cannot open file" (locked/unreadable). These are user-data conditions — the app never crashes on them and they are excluded from bug reports (see [Bug Reporting System](09-bug-reporting.md)).

### Decompression failures and the chdman fallback

When CHDSharp fails to decode a hunk during extraction ("Failed to read hunk N: Chderrdecompressionerror"), the error is mapped through `GetChdExtractionErrorMessage` (`:6188`) into a user-friendly message, logged at informational level, **and the extraction is retried with chdman** (`TryExtractWithChdmanAsync`, `:6260`) when a chdman binary is available — the bundled one on Windows, or a system `chdman` on `PATH` elsewhere (verification stays library-only):

1. chdman runs the user's selected command (`extractcd`/`extractdvd`/`extracthd`/`extractld`, `-f` to force overwrite). `extractcd` pins the bin name with `-ob` for single-bin output, or adds `-sb` with an `%02t` track template for split-BIN CD and GD-ROM Redump CUE output. For single-file extraction, the selected slice adds `-isb`/`-ib` (raw/HDD/DVD bytes) or `-isf`/`-if` (`extractld` frames); the A/V `extractraw` fallback is not frame-sliced. GDI and raw-frame output skip the fallback because chdman cannot produce them.
2. If the CHD carries **no CD/DVD/HDD metadata** (`IsAvChdAsync`) it is an A/V (laserdisc) CHD: `extractld` (writes an `.avi`, MAME 0.285+) and then `extractraw` (raw dump) are appended to the attempts, skipping any command already selected.
3. Expected outputs are validated before success is reported: single files must be non-empty; TOC mode requires the `.toc` and its `.bin`; CUE mode requires the cue and every binary file referenced by its `FILE` lines to exist and be non-empty. Invalid/partial outputs (including referenced track files) are removed before treating the attempt as failed. A non-default CUE style is applied to successful CUE fallback output with `ChdExtractionService.ApplyCueStyle` (renaming a single referenced track file when the style change alters its `FILE` line).
4. On failure, truncated outputs are deleted; on success the file is marked extracted and the batch continues normally (including the "delete original" option).

The CHDSharp failure is reported to the bug API **only when the chdman fallback also fails** — if chdman extracts the file, the extraction succeeded and nothing went wrong that needs the maintainer's attention. The reader's failure reason still reaches the user's log file at informational level.

---

## 6.2 Verification

### Entry & batch loop

`StartVerificationButton_ClickAsync` (`:1110`) reads the move options, creates the `Success`/`Failed` folders up front when requested (`:2022–2030`), and calls `PerformBatchVerificationAsync` (`:2011`). The batch is prepared once with `ParentChdResolver.PrepareBatch` on a background task (header-only reads, child-before-parent order); the loop uses the precomputed resolution for each file.

### VerifyChdAsync

`VerifyChdAsync` opens the file read-only and calls `Chd.CheckFile(stream, fileName, true, progress, token)` for a standalone CHD (CHDSharp, in-process - **no** chdman process), logging `CHDSHARP: Verifying, N% complete...` every 10%. A differential child is resolved with `ParentChdResolver` and verified with `Chd.CheckFileWithParent`; when header repair is enabled, standalone V3-V5 files use `Chd.CheckFileAndRepair` (`chdman verify --fix` parity), while child files skip repair because their data comes from the parent. On success it logs `V{version} - SHA1: {hex}` and returns the `ChdResult`; failures log `result.Error.GetMessage()` or the exception message. The per-file read speed is sampled via the read performance counter.

Verify checks internal consistency (decompression plus header hashes), not Redump correctness: a CHD rebuilt from a bad extraction is self-consistent and still verifies (see 3.9.4 / issue #11). The logged SHA1 is the header's combined hash, not the file hash shown by 7-Zip.

### Checksum report

When **Write a checksum report** is enabled, `ChdChecksumReport.Write` (`Utilities/ChdChecksumReport.cs`) runs `Chd.ComputeHashes` with `ChdHashType.Sha1 | Sha256 | Crc32 | Xxh3`, passing the resolved parent path for a child CHD, and writes `<name>.checksums.txt` next to the verified CHD (after the move, so it follows the file). CD/GD-ROM images get one block per track plus the whole-image hashes; other types get the whole-image hashes. `perTrack: true` returns only the per-track entries for a CD, so the whole-image hashes are computed in a second `perTrack: false` pass - the report's top SHA-1/SHA-256/CRC-32/XXH3-64 then describe the decompressed image itself rather than the CHD header's combined SHA-1 (which would not match a hash of the extracted data). A report failure is logged as a warning and never fails the verification.

### Moving verified files

`MoveVerifiedFileAsync`:

- Destination: `inputFolder\Success` or `inputFolder\Failed`; with subfolder search the relative directory is preserved under the target folder.
- Existing destination files are deleted with `RetryingFileOperations.TryDeleteAsync` (result checked — a locked destination fails fast with a clear error instead of a misleading move failure).
- The move uses `RetryingFileOperations.TryMoveAsync` (10 attempts, backoff 500 ms → 8 s, ~45 s total) because the freshly verified file may still be held by antivirus or the indexer.
- On persistent failure, the exception is logged and reported via `ReportBugAsync` ("Failed to move file ..."), but the batch continues.
- Returns the destination path on success (or `null` when the move failed). The checksum report is written against that returned path, so it follows the CHD into the `Success` folder; when the move failed, the report stays beside the original file.

### Scan exclusions

The verification and extraction file lists exclude anything under a first-level `Success` or `Failed` subfolder when recursive search is on (`:884–896`, `:941–952`), so organized output isn't reprocessed.

---

## 6.3 Startup & Shutdown Housekeeping

- **Leftover temp directories** from crashed sessions are deleted at startup: `CleanupLeftoverTempDirectories` (`:304`) scans `PathUtils.GetPossibleTempBasePaths()` (system temp + any existing `X:\CHDStudio_Temp` folders on fixed drives) for `CHDStudio_Temp_*` entries older than one hour. Fresh directories are kept so a conversion that started while cleanup was pending cannot have its output unlinked.
- **Legacy files** next to the exe are removed by `LegacyCleanupService` (`logs` and `Resources` folders; `maxcso.exe`, `psxpackager.exe`). A `Screenshot` folder next to the exe is not touched — it is the fallback location for F8 screenshots.
- On `Dispose` (`:3552`) the app unregisters the F8 hotkey, cancels the operation token, disposes services, and calls `KillOrphanedProcesses` (`:3579`) to kill leftover `chdman`/`7za` processes before exiting.
