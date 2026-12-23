---
title: Overview
nav_order: 2
---

# 1. Project Overview

**CHD Studio** is a high-performance cross-platform desktop utility designed to streamline the conversion of various disk image formats into the **Compressed Hunks of Data (CHD)** format — the format used by MAME, and increasingly by emulation frontends for PlayStation, Dreamcast, and other systems.

Developed by [Pure Logic Code](https://www.purelogiccode.com), the application combines a modern cross-platform Avalonia dashboard with battle-tested MAME tooling (`chdman`) and pure-C# libraries (CHDSharp, CCDSharp, CSOSharp, PBPSharp, MDSSharp, ISZSharp) for a fully local, offline-capable conversion experience.

---

## 1.1 Key Features

### Modern Side-by-Side Dashboard
- **Dual-pane interface** — settings and file list on the left, real-time terminal-style log on the right.
- **Interactive file selection** — automatically scans folders; the user picks exactly which files to process via a detailed list with checkboxes.
- **Refresh without reselecting** — **Refresh** on any input tab (or **F5**) rescans the current folder for files added, removed or renamed outside the app; unchecked rows stay unchecked and new files start checked.
- **Chunked file loading** — directory scans with thousands of files are loaded in chunks of 100 items at background priority to keep the UI responsive (`MainWindow.axaml.cs:820–975`).
- **Resizable layout** — built-in grid splitter between file explorer and log view.

### Multi-Architecture Support
- **Native x64 & ARM64** — on Windows, `AppConfig.IsArm64` selects `chdman_arm64.exe`/`7za_arm64.exe` on ARM64 hardware, `chdman.exe`/`7za.exe` elsewhere (`AppConfig.cs:17–29`). Linux/macOS use the bundled managed encoder plus the platform `7zz`.

### Intelligent Conversion & Extraction
- **Automated batch processing** — convert entire directories with real-time progress, immediate cancellation, and per-file timeouts.
- **Built-in encoder** - the [CHDSharp](https://www.nuget.org/packages/CHDSharp) library (CHDSharpLib 1.7.9) encodes in-process: the automatic fallback behind chdman on Windows and the only encoder on Linux/macOS. Its output is byte-identical to `chdman` 0.289, and because it is managed code there is no encoder executable to ship or probe.
- **Codec presets** - Default (chdman-compatible), Smallest (zstd/cdzs), Most compatible (zlib/cdzl), Auto (per-platform), and Uncompressed (raw/DVD/HDD/CD) are available for new conversions and recompression; laserdisc output always uses AVHuff.
- **Blank hard-disk creation** - the Convert tab's **Create Blank HD CHD...** dialog creates zero-filled `.chd` images from a size, explicit CHS geometry or a built-in disk template, with validated sector/hunk sizes, a `none` default codec (chdman-compatible), optional 512-byte ATA IDENTIFY DEVICE (`IDNT`) metadata, staged output and deep verification.
- **Parent/child CHD support** - differential child images can be verified, extracted, hashed and consolidated with their parent; new conversions and recompression can write delta children (`copy -op`), and recompression can override the output hunk size (`copy -hs`) or copy a byte slice (`copy -isb/-ib`); recompression slicing rejects CD/GD-ROM and laserdisc sources and strips stale layout metadata from sliced raw/HDD/DVD output. Conversion and extraction slicing support raw/HDD/DVD byte ranges and AVI laserdisc frame ranges.
- **Recompression** - existing CHDs can be recompressed with a different codec set or consolidated into standalone files, preserving metadata and optionally upgrading legacy CD/GD tags.
- **Platform detection** - the Explorer detects the disc platform, preselects the matching file-system parser, and reports the detected title and serial; conversion logs the platform when the Auto preset is selected.
- **Recursive structure preservation** — the output folder mirrors the input folder's directory hierarchy (`PathUtils.GetSafeRelativePath`).
- **Robust extraction** — CHD → `.cue` (CD), split BIN/CUE (one BIN per track), `.toc` (cdrdao TOC + BIN), `.iso` (DVD), `.gdi` (Dreamcast/Naomi), `.img` (HDD), `.avi` (laserdisc A/V), with automatic flag-based command detection via CHDSharp. GD-ROM **CD (.cue)** output uses the Redump split CUE/BIN layout; Auto keeps GDI. Raw 2448-byte frames are optional for CD/GD-ROM CUE and split-BIN output (GDI rejects them because its descriptor declares 2352-byte tracks), and the CUE style can be chdman, Redump, or Redump + CATALOG. Laserdisc A/V CHDs extract in-process, so they no longer need chdman.
- **Laserdisc support** — `.avi` inputs convert with `createld` (A/V `avhu` codec), and A/V CHDs extract back to AVI, all through the built-in encoder.
- **Checksum reports** — optional whole-image plus per-track SHA-1/SHA-256/CRC-32/XXH3 report (`.checksums.txt`) written next to each verified CHD.
- **CHD Explorer** - browse the file system inside a CHD, read an Image Info report (header, offsets, hashes, image flags, codecs, metadata including decoded ATA IDENTIFY, KEY/CIS previews, AVAV/AVLD laserdisc details, track pregaps/padding plus LBA/MSF addresses, per-codec hunk distribution, and detected platform/title/serial), and edit metadata entries (add, replace, delete, export) through CHDSharp's atomic rewrite. The platform detector preselects the matching file-system parser. Inspection tools include a **Sector Inspector** (LBA/MSF navigation, 2352-byte sectors and 2448-byte raw frames, hex/text views, save actions), a developer **Hunk Viewer**, **Copy TOC** / **Export TOC**, and cache/preload settings with a memory limit and fallback status.
- **Quick CHD info** - Convert, Verify, Extract and Recompress file lists show header-only CHD type, version, sizes, codecs and parent linkage in a CHD Info column/tooltip without decompressing the image or opening a child's parent. Raw CHDs are reported as Raw; only images carrying `AVAV`/`AVLD` metadata are labeled A/V (laserdisc).
- **CUE tools** - the Extract tab's CUE Tools dialog detects chdman, Redump or Redump + CATALOG style against a known SHA-1 hash and converts an existing `.cue` file to another style; a single-track conversion keeps the original BIN `FILE` reference when the style-renamed file is not present.
- **Custom conversion geometry** - raw, HDD and DVD conversions accept optional custom hunk and unit sizes alongside the chdman-compatible defaults and PSP 2048-byte preset.
- **Laserdisc details** - conversion logs report FPS, resolution, interlacing, channels, sample rate, frame range and hunk size; Image Info decodes `AVAV` parameters and `AVLD` VBI records.
- **Archive integration** — `.zip`, `.7z`, `.rar` are extracted and processed transparently (SharpCompress, with a bundled 7-Zip fallback — `7za` on Windows, `7zz` on Linux/macOS — for archives the built-in extractor cannot read); multi-part RAR sets (`.partNN.rar`, renamed `.001` volumes) are decoded from their first volume.
- **CloneCD support** - `.ccd` sets are parsed by CCDSharp and converted via an auto-generated CUE/BIN, including multi-session discs with session-relative track indexes.
- **CSO decompression** - `.cso`/`.ciso` and ZSO via CSOSharp (deflate/zlib and LZ4).
- **PBP extraction** - PlayStation `.pbp` via PBPSharp, including blocks written without a final deflate block, zlib-wrapped blocks, pop-fe's 16-bit index layout, and 64-bit disc offsets for multi-gigabyte multi-disc files; PSP-homebrew-style files (no PlayStation disc image) are detected and skipped with a clear message.
- **Smart CUE normalization** — encoding detection (UTF-8, Shift-JIS, Korean CP949, Cyrillic CP1251, Latin-1, …), UTF-8 BOM stripping, case-insensitive and zero-padding-tolerant reference resolution, canonicalization into a self-contained work directory. WAVE tracks whose header declares more audio than the file contains (the widely distributed Policenauts Saturn English patch) are repaired automatically in a private copy, so `Error reading input file (...wav)` / `Unexpected end of file (...wav)` can no longer block the conversion.
- **Archive dependency validation** — cue/GDI/TOC entries extracted from archives are validated up front; entries with missing referenced files are skipped with a warning instead of failing inside chdman.
- **MP3 and non-standard WAV audio track support** — cue/MP3 sets are decoded to chdman-compatible WAV (44.1 kHz, 16-bit, stereo) automatically, with a built-in decoder fallback. WAVE tracks that are not already in that format (22.05 kHz, mono, 8/24-bit or float) are normalized the same way, because both encoders reject "unsupported samplerate".
- **bin-only archives** — archives containing only `.bin` files get an auto-generated MODE2/2352 cue (with MODE1/2352 fallback) and convert automatically.

### Content-Based Format Detection
A file's extension is the least reliable thing about it. Every input's leading bytes are inspected **before** the extension is trusted (`MainWindow.TryResolveByContentAsync`), which turns several "corrupt file" failures into successful conversions.

- **Raw CD dumps with the wrong name** — a 2352-bytes-per-sector CD dump saved as `.iso`, `.img`, `.bin` or `.isz` is recognised from its sector sync mark and mode byte and converted as the CD it is, with a generated cue. Previously these went to `createdvd`/`createhd` and failed on `Data size ... is not divisible by sector size`.
- **Disc images wearing an archive extension** — a `.rar`/`.zip` that is really a plain disc image, or a byte-split set that was never an archive, is detected and converted instead of being reported as corrupt.
- **Bare `.bin` files** — accepted as a standalone input with a generated cue. When a sibling `.cue`/`.ccd`/`.mds` already covers the `.bin`, it is dropped from the batch so the disc converts once, through its descriptor (`InputFileFilter`).
- **Honest reporting** — a truncated download, a mislabelled file and a genuinely unsupported format each read differently in the log, naming what was found and what to do about it.

### Awkward Format Support
- **Alcohol 120%** - `.mds`/`.mdf` sets convert directly. The descriptor's track table is parsed into a matching cue; each track is processed at its own stored sector size, so images mixing 2448-byte subchannel-bearing data sectors with 2352-byte audio have their subchannel tail stripped per track (chdman cannot read the 2448/2368 tails), and a `.mdf` that is really an ISO converts as a DVD image. A mismatched `.mdf` is reported as truncated, still being copied or not the image the descriptor describes, with re-copy/re-download guidance.
- **ISZ decompression** — UltraISO `.isz` images are decompressed in-process (zlib, bzip2, stored and all-zero chunks), including images split across `.i01`/`.i02` or `.part01.isz`/`.part001.isz` segments. The obfuscated tables, stripped bzip2 headers and no-chunk-table layout real files use are handled, UltraISO's checksum is validated when present, segments are matched by volume serial number, a missing one is named, and an encrypted image says so.
- **ECM decoding** — `.ecm` files are decoded in-process, with no external tool to install. The per-sector EDC and Reed-Solomon parity that ECM discards are regenerated, verified byte for byte against Neill Corlett's reference implementation.
- **Split volume sets** — images split into `.001`/`.002` or `.i00`/`.i01` pieces are rejoined before conversion; a set with a missing part is reported rather than handed to chdman half-complete. Only the first volume appears in the file list.
- **Split-track discs** — a `(Track 1)`, `(Track 2)`, … bin set gets a multi-track cue, so discs with CDDA keep their audio instead of converting as a single data track.
- **Broken cue descriptors** — a `FILE` line naming something that is not there is resolved against what is actually on disk: by name beside the cue, by extension swap, and for a single-FILE cue by elimination. Audio tracks and multi-FILE cues are left alone, because guessing there could silently drop a track.

### Integrity, Safety & Verification
- **A good CHD is never destroyed** — conversions are written to a `.chdtmp` staging file and moved into place only on success. chdman runs with `-f` and truncates its output before it can fail, so without staging a second input mapping to the same output name could wipe out a working CHD produced by the first.
- **Output collision warnings** — the output name comes from the input's base name, so `Game.cue`, `Game.zip` and `Game.ccd` in one folder all target `Game.chd`. Colliding inputs are reported at the start of the batch, before time is spent on them; archives are judged by what they actually contain, and a duplicate that only surfaces after extraction is skipped before it is encoded, so the first product is kept without wasting a second conversion.
- **In-place conversion and extraction** — the output folder may be the same as the source folder, or inside it. Conversion is inherently safe there (the output is always `<base>.chd`, which is never an input, and it is staged before replacing anything). Extraction takes the CHD's base name, so when its output would land on existing files (a cue/bin or gdi/bin set included) the whole disc is diverted into a subfolder named after it instead. Nothing is overwritten, nothing is asked, and the layout only changes for the discs that actually clash.
- **Disk-space preflight** — free space on the output drive is checked immediately before chdman starts; clearly insufficient space skips the file with both figures named instead of failing an hour in.
- **Output-folder preflight** — the destination is probed for write access before a batch starts; an unwritable folder (e.g. inside `Program Files` without elevation) produces one clear message instead of a run of per-file "Permission denied" failures.
- **chdman-safe path handling** — non-ASCII characters anywhere along a path (`C:\Users\Kauê Chacon\...`, `D:\Emulátory\...`) and paths at or beyond MAX_PATH are routed through short ASCII staging directories, because older chdman builds mangle or cannot open such paths. Cue work directories avoid a non-ASCII system temp folder the same way.
- **Crash-aware error reporting** — when Windows kills chdman outright (e.g. exit code `0xC000001D` on a CPU lacking the build's instruction sets), the built-in CHDSharp encoder takes over automatically and the crash is decoded into plain language with guidance; a startup check warns when the bundled chdman cannot run. Startup logs record the process and OS architectures and which tool binary was selected.
- **Safe deletion** - source files (and dependencies such as `.bin`, `.sub`) are only deleted after confirmed success, and a dependency a descriptor points at outside the selected input folder is kept and reported rather than deleted.
- **CHDSharp defect reporting and sample upload** - every CHDSharp encoder defect (including recovered verification or hunk-map retries) carries compact `[encoder diagnostics: ...]` context in its Warning/Error message so it reaches the bug-report API, and the app asks once per affected input, while the source still exists, whether to upload an opt-in diagnostic sample for the library maintainer. Known user-data/environment conditions (including a missing bundled 7-Zip extractor or damaged AVI) are excluded from automatic reports.
- **Batch verification** - checksums and structural integrity of existing CHD files via CHDSharp, including parent-aware verification for differential children.
- **Header repair** - standalone V3-V5 CHDs can repair mismatched header hash fields (`chdman verify --fix` parity); child CHDs are verified against their parent instead.
- **Optional checksum report** - whole-image SHA-1, SHA-256, CRC-32 and XXH3 hashes plus per-track hashes for CD/GD-ROM images, written next to each verified CHD.
- **Automated organization** — optionally move verified/failed files into `Success`/`Failed` subfolders; these folders are excluded from subsequent scans.
- **Empty-folder cleanup** — empty subdirectories are removed after files are moved or deleted.
- **Dependency check at startup** - on Windows the user is notified if `chdman.exe` is missing; conversions then run on the always-available built-in CHDSharp encoder, so a batch never refuses to start for a missing encoder. Missing native Avalonia/HarfBuzz/Skia libraries are reported with the files that must sit beside the executable, so an incomplete zip extraction is self-explanatory.
- **File-system monitoring** — the input folder is watched during batch processing to explain why a file went missing mid-operation.
- **Corrupt-image early warning** — ISO sizes that don't match any standard sector layout are flagged before conversion.
- **Resilient file operations** — deletions and moves retry with backoff (~45 s) against transient locks (antivirus, indexer) and clear read-only attributes when needed.

### Performance & UI
- **Real-time telemetry** — disk write/read speeds and elapsed time during operations.
- **Read-ahead extraction** — CHDSharp pre-decompresses the next 16 hunks in the background while extracting, so sequential reads overlap the writes.
- **High-performance logging** — Serilog with a batched UI log capped at 50,000 characters, so a large log cannot freeze the window.
- **Avalonia Fluent theming** — dark theme with a static dark background and rounded corners on Windows, Linux and macOS.

### Updates & Stability
- **Automatic updates** - GitHub releases are checked at startup; newer Windows, Linux AppImage/tar.gz and macOS DMG builds are downloaded over HTTPS, SHA-256 verified against GitHub's asset digest, installed after the app exits and restarted automatically. Flatpak and unsupported layouts fall back to the release page.
- **Automated bug reporting** — warning-and-above log events are forwarded to the PureLogicCode BugReport API (see [Bug Reporting System](09-bug-reporting.md)).

---

## 1.2 Supported Formats

| Category | Formats |
|----------|---------|
| **Standard images** | `.iso`, `.cue` (+`.bin`), `.img`, `.ccd` (+`.img`), `.raw`, `.toc`, bare `.bin` |
| **Console-specific** | `.gdi` (Dreamcast), `.pbp` (PlayStation) |
| **Compressed** | `.cso` (Compressed ISO), `.isz` (UltraISO), `.ecm` (Error Code Modeler) |
| **Alcohol 120%** | `.mds` (+`.mdf`), including 2448-byte subchannel sectors |
| **Laserdisc** | `.avi` (A/V CHD input/output via `createld`/`extractld`) |
| **Split sets** | `.001`/`.002`…, `.i00`/`.i01`… (add the first volume; the rest are found) |
| **Archives** | `.zip`, `.7z`, `.rar` |
| **Output** | `.chd` |

The full input set is defined in `FileExtensions.AllSupportedInputExtensionsForConversion`: `.cue`, `.iso`, `.img`, `.gdi`, `.toc`, `.raw`, `.ccd`, `.bin`, `.mds`, `.ecm`, `.isz`, `.avi`, `.001`, `.i00`, `.zip`, `.7z`, `.rar`, `.cso`, `.pbp`. All extension checks are case-insensitive.

Only the descriptor or first volume of a multi-file set is listed for conversion: the `.mdf` behind a `.mds`, the `.bin` behind a `.cue`, and the later parts of a split set are found automatically, so each disc converts once. Every format above is handled in-process — the built-in CHDSharp encoder, plus the bundled `chdman` (Windows) and 7-Zip (`7za` on Windows, `7zz` on Linux/macOS), are all that ship; there is nothing else to install, and x64 and ARM64 get the same feature set.

---

## 1.3 Technical Logic (Command Selection)

Content is inspected first; the extension only decides the outcome for files whose content did not settle it.

1. **Content inspection** — the leading bytes are read. A raw CD image, an Alcohol descriptor, an ISZ, an ECM, an archive or an existing CHD is routed on what it *is*, whatever it is called. A raw CD image gets a generated cue and goes to `createcd`.
2. **Split volume sets** — numbered pieces are rejoined into one image, which is then classified as above.
3. **Compressed containers** — `.isz`, `.ecm` and `.cso` are decompressed in-process and the restored image is classified as above.
4. **Descriptors** — `.cue`/`.gdi`/`.toc` → `createcd` after cue normalization. `.ccd` becomes a cue via CCDSharp, `.mds` via the Alcohol parser, `.pbp` is extracted to CUE/BIN via PBPSharp.
5. **`.iso` (DVD images)** → `createdvd`, once content inspection has ruled out a mislabelled raw CD dump
6. **`.img` (hard disk images)** → `createhd`, unless an accompanying `.cue` exists → `createcd`
7. **`.raw` (raw data)** → `createraw` (with an explicit unit size `-us 2352`). Cue descriptors referencing `.raw` audio tracks convert through the cue, whose track types already carry the 2352-byte unit size (`createcd` rejects `-us`).
8. **`.avi` (laserdisc)** → `createld` (A/V `avhu` codec, one frame per hunk), always, regardless of the Force CD/DVD checkboxes.

The user can override 5-7 via **Force CD** / **Force DVD** checkboxes. The **PSP 2048 hunk** checkbox selects `createdvd -hs 2048` for PPSSPP-compatible PSP ISOs. PBP always extracts first.

Generated cue sheets reference the disc image where it already lies rather than copying it, because chdman resolves a cue's `FILE` entry against the cue's own directory. That also means such a cue must be written on the **same volume** as the image: chdman joins the `FILE` string to the cue's directory unconditionally, so an absolute path becomes `C:\temp\D:\game.iso` and fails.

---

## 1.4 Project History Highlights

- Migrated from external `chdman`-based verification to the pure C# **CHDSharp** library.
- Replaced `maxcso` and `psxpackager` executables with the in-house **CSOSharp** and **PBPSharp** libraries.
- Added CloneCD support via **CCDSharp**.
- Introduced CUE normalization, MP3 decoding, archive dependency validation, and a file watcher for missing-file diagnostics.
- Added content-based format detection, so inputs are routed by their leading bytes rather than their extension.
- Added Alcohol 120% (`.mds`/`.mdf`), split volume sets, in-process ISZ decompression and in-process ECM decoding, removing the last external-tool dependency.
- Made conversion output non-destructive by staging to `.chdtmp` and moving into place only on success.
- Added raw-audio-track detection in cue files; `-us 2352` is applied to `createraw` and cue descriptors are converted through their cue (which carries the unit size in its track types).
- Added retry logic to CloneCD bin-file copies and overflow-safe arithmetic in PBP TOC parsing.
- Normalised endianness across CSO/PBP parsers (replaced endianness-dependent `BitConverter` with explicit `BinaryPrimitives.ReadUInt32LittleEndian`).
