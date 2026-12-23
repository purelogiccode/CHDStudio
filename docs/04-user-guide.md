---
title: User Guide
nav_order: 5
---

# 4. User Guide

The main window has five tabs: **Convert to CHD**, **Verify CHD Files**, **Extract CHD Files**, **Recompress CHD**, and **Explorer**. A terminal-style log view sits on the right, stat cards and the progress bar at the bottom, and a status bar with the CHDSharp and CHDMAN encoder indicators at the very bottom.

Each input tab can rescan its current folder with **Refresh** or **F5**, so files copied, removed or renamed outside CHD Studio appear without opening the folder picker again. Rows you unchecked stay unchecked; newly found files start checked. The options on every tab are remembered: the app writes them to `%LocalAppData%\CHDStudio\options.json` when it closes and restores them on the next launch. Folder and parent-CHD selections are not saved.

Title-bar buttons: **About** (info dialog, scrollable), **AppData** (opens `%LocalAppData%\CHDStudio`), **Exit**. A dismissible donation banner below the title bar offers **Donate** and **I already donated**; the latter stores your donation email locally and checks it against the website's donation API. A confirmed donation hides the banner.

---

## 4.1 Convert to CHD

### Workflow

1. **Source Files** — select the folder containing images/archives (or pass it as a command-line argument).
2. **Output CHD** — select the destination folder.
3. Adjust options (below).
4. Review the file list, uncheck anything you don't want, then click **Start Conversion**.

### Create a blank hard-disk CHD

**Create Blank HD CHD...** (next to **Start Conversion**) opens a dialog that creates a zero-filled hard-disk CHD without a source image:

- **Output CHD** - choose the destination `.chd` path.
- **Geometry** - choose one of:
  - **Size** - bytes or a `K`/`M`/`G`/`T` suffix (for example `100M`). CHS geometry is guessed like `chdman createhd`; the final logical size is the guessed CHS product, so a size that does not divide evenly can round up slightly.
  - **CHS geometry** - explicit cylinders, heads and sectors per track.
  - **Disk template** - one of the 17 MAME hard-disk templates (manufacturer/model, geometry and sector size).
- **Sector size** and **hunk size** - sector size is fixed by a selected template; hunk size must be between 16 bytes and 1 MiB and a whole multiple of the sector size.
- **Compression** - **Default** maps to `none` (chdman's blank `createhd` default); **Smallest** tries zstd/lzma/zlib/huff, **Most compatible** uses zlib, **Uncompressed** is `none`.
- **Optional IDENT file** - a 512-byte ATA IDENTIFY DEVICE file stored as the `IDNT` metadata entry.

The new CHD is written to a `.chdtmp` staging file, deep-verified with CHDSharp, and only then moved to the destination; failures leave any existing file untouched. Progress, cancellation and the result summary use the same status/log area as batch conversion.

### Options

| Option | Effect |
|--------|--------|
| **Search subfolders (recursive search)** | Recursively scans the source folder; the output mirrors the directory hierarchy (relative paths are preserved). |
| **Delete originals after a successful conversion** | Removes the source file — and its dependencies (`.bin`, `.sub`, etc. for cue sets; `.img`/`.sub` for CCD sets) — **only after** the CHD was produced successfully. |
| **Process smaller files first** | Sorts the batch by ascending file size so quick conversions finish first. |
| **Time limit per file** (minutes, default 15) | Aborts a single conversion that exceeds the limit; the file is marked failed and the batch continues. The app enforces a hard cap of 4 hours (`AppConfig.MaxConversionTimeoutHours`). |
| **Force CD** / **Force DVD** | Overrides automatic command detection (`createcd` / `createdvd`). The two checkboxes are mutually exclusive. |
| **PSP 2048 hunk** | Forces `createdvd` with `-hs 2048`, the hunk size PPSSPP recommends for PSP ISOs. The option checks **Force DVD** automatically and is disabled for delta CHDs, whose parent hunk size must match. |
| **Custom hunk size** / **Unit size** | Optional byte overrides for raw/HDD/DVD creation (16 bytes to 1 MiB, hunk a whole multiple of the unit). Leave blank for the chdman-compatible defaults. CD keeps its fixed 2448-byte unit; custom units for non-raw commands use the built-in CHDSharp encoder. Cannot be combined with the PSP preset or delta output. |
| **Compression** | Codec preset for new CHDs: **Default** (chdman-compatible), **Smallest** (zstd/cdzs, requires a recent MAME/libchdr reader), **Most compatible** (zlib/cdzl), **Auto** (per-platform preset), or **Uncompressed** (raw/DVD/HDD/CD; laserdisc output always uses AVHuff). |
| **Create a delta (child) CHD against a parent** | Stores only the hunks that differ from the selected parent. The parent's hunk and unit sizes must match the selected command. |
| **Slice start** / **Slice length** | Encodes only part of a raw/HDD/DVD input (`-isb`/`-ib`, in bytes) or an AVI laserdisc input (`-isf`/`-if`, in frames). Leave length blank to encode to the end; slice options do not apply to CD descriptors. |

### File list

- Every file matching the supported extensions (see [Overview → Supported Formats](01-overview.md#12-supported-formats)) is listed pre-selected.
- **Select All** / **Deselect All** toggle the whole list; **Select Failed** selects only the rows marked `Failed` after a batch (and clears every other selection) so they can be retried without reconverting the successful files. **Move Failed** moves every row marked `Failed` - regardless of which rows are checked - to a `Failed` folder inside the source folder; cue/gdi/toc/ccd/mds data files and split volume sets move with their input, relative subfolders used by the descriptor are preserved, descriptor sets go into a subfolder named after the input so they stay together, and sets already inside `Failed` are left where they are. A data file that is itself listed as failed and already moved with its descriptor's set is removed as moved instead of being reported as a second failure. **Copy Failure Details** copies every failed path, its reason and the application version to the clipboard for pasting into an issue or message. **Submit Sample** requires exactly one checked row marked `Failed`, packages its descriptor set and split volumes into a ZIP when needed, and uploads it to the developer's private storage so the failure can be reproduced.
- The **Status** column shows the outcome of the current or last batch: `Pending`, `Converting`, `OK`, `Failed`, or `Skipped` (a companion data file covered by a descriptor, or a duplicate output). The **Reason** column shows the last error or warning logged for a failed row, with the full text in its tooltip.
- The list is loaded in chunks (100 items at background priority) to stay responsive on huge folders.
- When recursive search is on, the **File Name** column shows the path relative to the source folder.

### What happens during conversion

1. **Archives** (`.zip`/`.7z`/`.rar`) are extracted to a temp directory first (SharpCompress, with a bundled 7-Zip fallback — `7za` on Windows, `7zz` on Linux/macOS — for archives the built-in extractor cannot read), then each supported file inside is converted. Multi-part RAR sets (`.partNN.rar`, `.001` volumes) are decoded from their first volume; only that volume is offered as an input. Cue/GDI/TOC entries whose referenced data files are missing are skipped with a warning.
2. **`.cso`** is decompressed to a temp ISO (CSOSharp), then converted.
3. **`.pbp`** is extracted to CUE/BIN (PBPSharp), then converted. Files without a PlayStation disc image (PSP homebrew, corrupt variants) are skipped with an informational message.
4. **`.ccd`** is converted to CUE/BIN (CCDSharp), then converted.
5. **Everything else** (`.cue`, `.gdi`, `.toc`, `.iso`, `.img`, `.raw`, `.avi`) goes straight to the encoder — `chdman` on Windows, the built-in CHDSharp encoder on Linux/macOS — after cue normalization when applicable and a dependent-file check. On Windows a missing or failing `chdman` also routes the file to the built-in encoder. A **laserdisc AVI** (`.avi`) is encoded with `createld` (the A/V `avhu` codec, one frame per hunk); this is how Daphne/laserdisc dumps are stored.

Each file's encoder mode is chosen automatically (see [Technical Logic](01-overview.md#13-technical-logic-command-selection)) unless Force CD/DVD is set.

### Advanced behaviors you may observe in the log

- **"Retrying with createdvd (unrecognized track type)"** — a `createcd` attempt failed because chdman did not recognize the track type; the app automatically retries with `createdvd`.
- **"chdman exited with code N but produced a valid output file"** — a non-zero exit that still produced a non-empty output CHD is treated as success.
- **"Falling back to the built-in CHDSharp encoder..."** and **"CHDSHARP: createcd game.cue"** - Windows: chdman failed or is missing, so the in-process CHDSharp encoder is encoding the file instead. This is routine and conversion continues automatically.
- **"CHDSHARP: the CHD created for '...' failed verification (...); the compatible-codec retry produced a valid CHD."** / **"CHDSHARP: both compressed attempts produced an unreadable hunk map ...; retrying without compression ..."** - a recovered CHDSharp encoder defect. The warning carries `[encoder diagnostics: ...]` context and reaches the bug-report API; the app asks for consent to upload the source sample once per affected input.
- **"CHDSHARP: Compressing, N% complete... (ratio=...)"** - progress from the built-in encoder, logged every 10% (chdman progress is shown as `[CHDMAN]` lines).
- **"Laserdisc: 29.970 fps, 720x480, interlaced, 2 channel(s), 48000 Hz, frames 0..3 (4 frames), hunk ..."** - after a successful `createld` encode, the derived laserdisc properties returned by CHDSharp's `LaserDiscEncodingInfo` are written to the conversion log.
- **"Prepared self-contained cue set ..."** — the cue was normalized (BOM, encoding, zero-padding, MP3 tracks) into a work directory before conversion.
- **"Falling back to system temp"** — the preferred temp drive was not writable; the system temp is used instead.
- **"TIMEOUT: Conversion ... exceeded N minute(s). Marking as failed."** — the per-file timeout fired.

### Space and failure summaries

The batch summary measures the source set (a cue and every data file it references, every part of a split image, or the archive/PBP/CSO itself) and the CHDs that were produced. The completion dialog and the activity log report the totals and the measured saving, for example:

```
Space: 22.8 GB of converted source -> 20.0 GB of CHD (saved 2.8 GB / 12.1%).
```

CHD is a container with compression, not a general-purpose archiver. It shrinks uncompressed BIN/CUE, ISO and raw images well, but it cannot shrink data that is **already compressed**: `.pbp`, `.cso`, `.isz`, `.ecm` and `.zip`/`.7z`/`.rar` inputs, and images whose payload is itself compressed or encrypted, can produce a CHD close to the source size. The summary says so explicitly when no space was saved. The space is only reclaimed when the sources are removed — enable **Delete originals after a successful conversion**, or delete them manually.

Files that fail are marked `Failed` in the list, the **Reason** column shows the last error or warning logged for the file, and `failed-conversions.txt` in the output folder (next to the CHDs) lists each failed input with its reason, the source and output folders, and the application version. Use **Select Failed** to select exactly those rows and click **Start Conversion** to retry them, or **Move Failed** to move them into a `Failed` folder inside the source folder for individual attention; the activity log and the application log file still contain the full per-file output.

To have one failure investigated, check exactly one row marked `Failed` and click **Submit Sample**. After a consent prompt, the file is uploaded directly to the maintainer's private Cloudflare R2 storage (with progress and a Cancel button), and the recorded failure reason is attached to the submission. A cue/gdi/toc/ccd/mds set (and any split volumes) is packed into one ZIP first so the descriptor and its data files stay together. Only submit files you have the right to share, and do not submit personal data.

When CHDSharp reports an internal encoder defect during conversion - even if the app recovered with a compatible-codec or uncompressed retry and the conversion succeeded - CHD Studio asks once per affected input (while the source still exists, before `Delete originals` runs) whether to send the source sample to the developer for debugging the library defect. Only after explicit approval is the sample uploaded through the same diagnostic sample service as **Submit Sample**. Declining only skips the upload; the conversion continues normally (and **Delete originals** still applies when enabled).

---

## 4.2 Verify CHD Files

### Workflow

1. **CHD Files** — select the folder containing `.chd` files.
2. Enable **Search subfolders** if needed.
3. Optionally enable **Move successful to 'Success' folder**, **Move failed to 'Failed' folder**, and/or **Write a checksum report (.checksums.txt) next to each verified CHD**.
4. For a differential child CHD, select its **Parent CHD** or leave **Find the parent automatically in the child's folder** enabled. Child CHDs cannot be verified without their parent.
5. Optionally enable **Repair header hashes when verification finds a mismatch** to rewrite only the V3-V5 header hash fields (`chdman verify --fix` parity). Child CHDs are verified against their parent and are not rewritten.
6. Click **Start Verification**.

### Details

- Verification is fully local: it uses the **CHDSharp** library (`Chd.CheckFile`, `Chd.CheckFileWithParent` or `Chd.CheckFileAndRepair`) to check structural integrity and checksums - no `chdman` process is launched.
- A differential child is verified against its parent; if auto-detection cannot find the parent, select it explicitly. Header repair is standalone-only because a child's data is resolved through its parent.
- Success lines show the CHD version and SHA-1, e.g. `V5 — SHA1: 1f2e3d...`.
- **Checksum report**: when enabled, each verified CHD gets a `<name>.checksums.txt` next to it (following the file into the Success folder) with the whole-image SHA-1, SHA-256, CRC-32 and XXH3-64 plus SHA-1, SHA-256, CRC-32 and XXH3-64 for every track of a CD/GD-ROM image. The whole-image hashes cover the decompressed image (the CHD header's combined SHA-1 is not a content hash, so it is not reused). The hashing pass logs `CHDSHARP: Hashing, N% complete...` and a failure to write the report is a warning, never a verification failure.
- Moved files land in `inputFolder\Success` and `inputFolder\Failed` (created automatically). These folders are excluded from subsequent recursive scans.
- With subfolder search, the relative directory structure is preserved under `Success`/`Failed`.
- Moving uses retry-with-backoff so transient locks (antivirus/indexer) don't fail the move; a persistent failure is logged and reported but does **not** abort the batch.

---

## 4.3 Extract CHD Files

### Workflow

1. **CHD Files** — select the folder containing `.chd` files.
2. **Output Folder** — where the extracted files go (structure is preserved when searching subfolders).
3. Choose the output format.
4. For a differential child CHD, select its **Parent CHD** or leave **Find the parent automatically in the child's folder** enabled.
5. Click **Start Extraction**.

### Output format

| Choice | Command | Output |
|--------|---------|--------|
| **Auto** (default) | Detected from CHD flags | `.cue`, `.iso`, `.gdi`, `.img`, or `.avi` |
| **CD (.cue)** | `extractcd` | `.cue` + `.bin` (single BIN for CD; Redump split CUE/BIN for GD-ROM) |
| **CD split BIN/CUE (.cue)** | `extractcd` | `.cue` + one `.bin` per track (GD-ROM uses the Redump CUE/BIN layout) |
| **TOC (.toc)** | `extractcd` | `.toc` + single `.bin` (subcode preserved) |
| **DVD (.iso)** | `extractdvd` | single `.iso` |
| **GDI (.gdi)** | `extractcd` | `.gdi` + track `.bin` files (GD-ROM only) |
| **HDD (.img)** | `extracthd` | single `.img` |
| **Laserdisc (.avi)** | `extractld` | single `.avi` (A/V CHD) |

Auto-detection reads the CHD flags (via CHDSharp: `ChdFile.IsDvd`, `IsHdd`, `IsCd`/`IsGdRom`): DVD → `.iso`, hard disk → `.img`, CD/GD-ROM → `.cue` (or `.gdi` when `ChdFile.IsGdRom` is true), and a CHD with no CD/DVD/HDD metadata is treated as an **A/V (laserdisc)** image and extracted to `.avi`. Choosing **CD (.cue)** explicitly on a GD-ROM emits the Redump split CUE/BIN format with `REM SINGLE-DENSITY AREA` / `REM HIGH-DENSITY AREA` markers and track files numbered by sequence.

The **Write raw 2448-byte frames (include subcode)** option under Options keeps full CD frames for CD, GD-ROM CUE and split-BIN extraction instead of cooked sectors; TOC output always preserves subcode, and GDI output always writes 2352-byte tracks (selecting raw frames with GDI is rejected). GDI output and raw-frame output require the built-in CHDSharp reader (chdman cannot produce them). The **CUE style** selector writes generated CD/GD-ROM CUE sheets as **chdman** (default), **Redump** (no CATALOG line), or **Redump + CATALOG** (adds `CATALOG 0000000000000`). **Slice start** / **Slice length** restrict raw/HDD/DVD extraction to a byte range and laserdisc AVI extraction to a frame range; blank length extracts to the end, and the chdman fallback receives the matching `-isb`/`-ib` or `-isf`/`-if` options.

### Notes

- Multi-track (CD/GDI/TOC) extraction writes into a `_extract_temp_<guid>` directory inside the target folder, then moves the files out; on success the temp dir is removed, on failure it is kept and a warning tells you how many files remain.
- **Split BIN/CUE** writes one `.bin` per track plus a multi-`FILE` CUE with pregap/postgap info. **CD (.cue)** on a GD-ROM CHD writes the Redump split CUE/BIN layout (including density markers) instead of GDI; **TOC (.toc)** writes a cdrdao descriptor plus a single bin with subcode preserved. **Write raw 2448-byte frames (include subcode)** keeps full raw frames for CD/GD-ROM CUE and split output (TOC always preserves subcode; GDI rejects raw frames). **CUE style** selects chdman, Redump, or Redump + CATALOG formatting for the generated CUE sheet (chdman fallback output is converted the same way). The **CUE Tools...** button detects a CUE's style against a known SHA-1 hash or converts an existing `.cue` file to another style without extracting a CHD; if a single-track style conversion renames the BIN and the renamed file does not exist, the original `FILE` reference is kept.
- A/V (laserdisc) CHDs are extracted **in-process** by CHDSharp (`ExtractLaserDisc`, MAME-parity AVI output) — chdman is only a fallback.
- Corrupt CHD files fail fast with the CHDSharp error message ("Not a valid CHD file", "Invalid or corrupt data", "Cannot open file", …) and the batch continues.
- **Delete original CHD after a successful extraction** removes the source CHD only on success.
- Cancellation deletes partially extracted single-file (DVD/HDD/laserdisc) outputs.
- Extraction enables CHDSharp read-ahead (16 hunks) so sequential decompression overlaps the disk writes.

---

## 4.4 Recompress CHD Files

1. **CHD Files** - select the folder containing `.chd` files.
2. **Output Folder** - where the recompressed CHDs go. If it is the same as the input folder, the output is named `<name>.recompressed.chd` so the source is never overwritten.
3. Choose a **Compression** preset (Default, Smallest, Most compatible, Auto, or Uncompressed).
4. For a differential child CHD, select its **Parent CHD** or leave auto-detection enabled. The output is written as a standalone CHD, which also makes it usable in the Explorer.
5. *(Optional)* Enter a **Hunk size (bytes)** override (`copy -hs`; 16 to 1 MiB and a multiple of the source's unit size), enable **Write as a delta (child) CHD against an output parent** and select the output parent CHD (`copy -op`), or set **Slice start** / **Slice length** (`copy -isb/-ib`) to recompress only a byte range of the decompressed source. Delta output is verified against that parent.
6. Optionally enable deep verification, legacy metadata upgrade, or deleting the original after success.
7. Click **Start Recompression**.

Recompression uses CHDSharp's `ChdEncoder.Copy`, so metadata is preserved (and legacy CD/GD tags can be upgraded). A child source is resolved through its parent and consolidated into a standalone output unless delta output is selected. Uncompressed output is available for raw/DVD/HDD and CD CHDs; laserdisc sources fall back to the compatible AVHuff codec set. A sliced output is a standalone CHD containing only the selected byte range and is verified as a normal image. Byte slicing is rejected for CD, GD-ROM and laserdisc A/V sources; sliced raw/HDD/DVD output strips stale layout metadata (`GDDD`, `IDNT`, `KEY `, `CIS `, `AVAV`, `AVLD` and CD/GD track tags) while keeping generic tags such as `GAME` and the `DVD ` marker.

## 4.5 Explorer

1. **CHD File** - pick a `.chd` image.
2. The app detects the disc platform from sector content and preselects the matching **File System** parser; you can still override it manually. PlayStation (Auto) remains the fallback and parses ISO 9660 on both CD and DVD images.
3. Browse folders in the grid; double-click a folder to enter it, a file to extract and open it, or use **Extract...** to save the selected file/folder.

**Image Info** (expander under the parser drop-down) shows a read-only report built from the CHD header and map: version, hunk/unit sizes, logical size, unit count, header/map/metadata offsets, raw and combined SHA-1, image type and image flags (CD/GD-ROM/DVD/HDD/A-V, differential child, legacy endianness), codecs, metadata tags, decoded ATA IDENTIFY (`IDNT`) model/serial/firmware/geometry/LBA fields plus `KEY` and PCMCIA `CIS` hex previews, decoded laserdisc `AVAV` parameters and `AVLD` VBI records, the CD/GD-ROM track table (including pregap/postgap/start/padding, start LBA and MSF), the per-codec hunk distribution with stored bytes, and the detected platform/title/serial (the scan is capped at the first 1,000,000 hunks for very large images).

**Inspection tools** (tool row under Image Info):
- **Sector Inspector...** reads CD/GD-ROM sectors (2352 bytes) or raw frames (2448 bytes including subcode) by LBA or decimal `MM:SS:FF` MSF address, shows hex and text views, validates addresses against the track table and image bounds, and saves the current sector or frame.
- **Hunk Viewer...** shows one block-map hunk's map type, codec name, raw/compressed lengths and raw stored bytes (with an optional save action).
- **Copy TOC** copies the human-readable CD/GD-ROM TOC summary; **Export TOC...** writes a cdrdao `.toc` descriptor referencing a sibling `.bin` name.
- **Cache & Preload** chooses the inspection LRU cache size in hunks (1-4096), optionally preloads the compressed CHD into memory up to a configurable MB limit (1-8192), and reports fallback to normal reads when the image exceeds the limit. **Apply** updates the open image immediately.

**Quick CHD Info** in the Convert, Verify, Extract and Recompress file lists shows header-only CHD type, version, hunk/logical size, codecs and parent linkage in the **CHD Info** column and tooltip; child CHDs show the parent requirement without opening the parent.

**Edit Metadata...** (next to Image Info) opens the metadata editor. It lists each entry with its tag, occurrence index, byte size, checksum flag and a text/binary preview, and lets you:
- add a new 4-character ASCII tag with a text value (stored as printable ASCII plus a trailing NUL like `chdman addmeta`) or a binary file value;
- replace the selected entry's value and checksum flag (the tag and occurrence index stay fixed);
- delete the selected entry after confirmation; or
- export the selected entry's raw bytes to a file.

Metadata editing requires CHD v3 or newer (v1/v2 files have no metadata section) and works on standalone images; consolidate a differential child on the Recompress tab first. Each change uses CHDSharp's atomic metadata rewrite: it copies the CHD to a temporary file, appends the new metadata chain, updates the combined SHA-1 for V4/V5 and replaces the original file, leaving the hunk map, image data and raw SHA-1 untouched. The dialog shows an indeterminate progress bar and blocks closing while the rewrite runs; the Explorer closes its image before editing and reopens it afterwards so the new metadata is reflected everywhere.

A differential child CHD cannot be parsed directly by the Explorer; use the **Recompress CHD** tab to consolidate it with its parent into a standalone CHD first.

---

## 4.6 Screenshot Hotkey (F8)

While the application window is focused, pressing **F8** captures that window and saves it as `screenshot_yyyy-MM-dd_HH-mm-ss-fff.png` in `%LocalAppData%\CHDStudio\screenshots`. When AppData is not writable, the capture falls back to a `screenshots` folder next to the executable.

The path is shown in the log ("Screenshot saved: ..."). Capture uses Avalonia's `RenderTargetBitmap`; if the capture fails, a message is logged instead.

## 4.7 Status Bar & Stats

- **Status bar**: current operation message + the CHDSharp and CHDMAN encoder indicators. CHDSharp is always green (built-in, always available). CHDMAN is green when found, red when missing on Windows (conversions then use the built-in encoder) and gray on Linux/macOS, where it is optional and never used for encoding.
- **Stat cards**: TOTAL FILES, SUCCESS, FAILED, ELAPSED, SPEED (disk write/read MB/s, sampled while an operation runs; for a chdman conversion the speed is read from the `chdman` child process, and for the in-process CHDSharp encoder from the app itself).
- **Progress bar**: per-batch progress with a **Cancel** button that stops the current operation (cancelling chdman kills the process and cleans up temp files).
