[![Platform: Windows | Linux | macOS](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d7.svg)](https://github.com/purelogiccode/CHDStudio)
[![.NET 11.0](https://img.shields.io/badge/.NET-11.0-512bd4.svg)](https://dotnet.microsoft.com/download/dotnet/11.0)
[![CI](https://img.shields.io/github/actions/workflow/status/purelogiccode/CHDStudio/ci.yml?label=CI)](https://github.com/purelogiccode/CHDStudio/actions/workflows/ci.yml)
[![CodeQL](https://github.com/purelogiccode/CHDStudio/actions/workflows/codeql.yml/badge.svg)](https://github.com/purelogiccode/CHDStudio/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://api.securityscorecards.dev/projects/github.com/purelogiccode/CHDStudio/badge)](https://securityscorecards.dev/viewer/?uri=github.com/purelogiccode/CHDStudio)
[![Security Policy](https://img.shields.io/badge/Security-Policy-blue.svg)](SECURITY.md)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE.txt)
[![GitHub release](https://img.shields.io/github/v/release/purelogiccode/CHDStudio)](https://github.com/purelogiccode/CHDStudio/releases)
[![Downloads](https://img.shields.io/github/downloads/purelogiccode/CHDStudio/total.svg)](https://github.com/purelogiccode/CHDStudio/releases)
[![GitHub last commit](https://img.shields.io/github/last-commit/purelogiccode/CHDStudio)](https://github.com/purelogiccode/CHDStudio/commits/master)
[![GitHub stars](https://img.shields.io/github/stars/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/stargazers)
[![GitHub issues](https://img.shields.io/github/issues/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/issues)
[![UI: Avalonia 12](https://img.shields.io/badge/UI-Avalonia%2012-8b44ac.svg)](https://avaloniaui.net)
[![Release](https://img.shields.io/github/actions/workflow/status/purelogiccode/CHDStudio/release.yml?label=Release)](https://github.com/purelogiccode/CHDStudio/actions/workflows/release.yml)
[![Docs](https://img.shields.io/github/actions/workflow/status/purelogiccode/CHDStudio/docs.yml?label=Docs)](https://github.com/purelogiccode/CHDStudio/actions/workflows/docs.yml)
[![GitHub release date](https://img.shields.io/github/release-date/purelogiccode/CHDStudio)](https://github.com/purelogiccode/CHDStudio/releases)
[![GitHub contributors](https://img.shields.io/github/contributors/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/graphs/contributors)
[![GitHub forks](https://img.shields.io/github/forks/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/network/members)
[![GitHub watchers](https://img.shields.io/github/watchers/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/watchers)
[![GitHub pull requests](https://img.shields.io/github/issues-pr/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/pulls)
[![GitHub repo size](https://img.shields.io/github/repo-size/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio)
[![GitHub code size](https://img.shields.io/github/languages/code-size/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio)
[![Top language](https://img.shields.io/github/languages/top/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio)
[![GitHub commit activity](https://img.shields.io/github/commit-activity/m/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/graphs/commit-activity)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](https://github.com/purelogiccode/CHDStudio/pulls)
[![Maintained](https://img.shields.io/badge/Maintained-yes-green.svg)](https://github.com/purelogiccode/CHDStudio)
[![Donate](https://img.shields.io/badge/Donate-purelogiccode.com-ff69b4.svg)](https://www.purelogiccode.com/donate)

# CHD Studio

**CHD Studio** is a high-performance cross-platform desktop utility designed to streamline the conversion of various disk image formats into the **Compressed Hunks of Data (CHD)** format.

![CHD Studio Screenshot](screenshot.png)
![CHD Studio Screenshot](screenshot2.png)
![CHD Studio Screenshot](screenshot3.png)
![CHD Studio Screenshot](screenshot4.png)

## 🚀 Key Features

### 💻 Modern Side-by-Side Dashboard
*   **Dual-Pane Interface**: View your settings and file list on the left, while monitoring real-time process logs on the right.
*   **Interactive File Selection**: Automatically scans folders and allows you to manually pick exactly which files to process via a detailed file list.
*   **Refresh Without Reselecting**: **Refresh** or **F5** rescans the active tab for files added, removed or renamed outside the app, keeping manually unchecked rows unchecked and selecting newly found files.
*   **Remembered Options**: Every tab's option toggles and codec presets are saved when the app closes and restored on the next launch, so recursive search, delete-originals and the rest stay as you left them. Folder and parent-CHD selections are not saved.
*   **Optimized File Loader**: Utilizes a chunked loading strategy to maintain UI responsiveness even when scanning directories with thousands of files.
*   **Resizable Layout**: Includes a built-in grid splitter to adjust the balance between the file explorer and the terminal view.

### 💻 Multi-Architecture Support
*   **Native ARM64 & x64**: Automatically detects your system architecture and uses the matching native `chdman` build for conversion on Windows.
*   **OS-Native Tool Selection**: On Windows ARM64 machines the native `chdman_arm64.exe` is preferred even when the app itself runs emulated as x64, and a missing preferred binary falls back to the other architecture's build instead of failing. The built-in CHDSharp encoder is managed code, so it runs natively on every architecture.
*   **Optimized Performance**: Leverages native instructions on ARM64 hardware to reduce overhead during heavy compression tasks.

### 🛠️ Intelligent Conversion & Extraction
*   **Automated Batch Processing**: Convert entire directories of disk images with real-time progress monitoring and immediate cancellation response.
*   **chdman Primary Encoding (Windows)**: On Windows conversions run on the bundled `chdman`, the reference MAME CHD encoder. If chdman is missing or fails, the conversion automatically falls back to the built-in [CHDSharp](https://www.nuget.org/packages/CHDSharp) encoder (CHDSharpLib v1.7.9) running in-process - the project's own managed CHD encoder, whose output is byte-identical to `chdman` (verified across a 56-disc battle corpus). On Linux and macOS the built-in CHDSharp encoder is always used. An encoder always exists, so a batch never refuses to start for a missing encoder.
*   **Blank Hard-Disk CHD Creation**: The Convert tab's **Create Blank HD CHD...** button creates zero-filled `.chd` hard disks from a requested size (bytes or K/M/G/T suffix, with CHS geometry guessed like `chdman createhd`), explicit CHS geometry, or one of CHDSharp's 17 built-in hard-disk templates. Sector and hunk sizes are validated, compression defaults to `none` (matching `chdman`), and an optional 512-byte ATA IDENTIFY DEVICE file can be embedded as `IDNT` metadata. Output is staged, deep-verified, then moved into place.
*   **Recursive Structure Preservation**: Maintains your original directory hierarchy in the output folder when processing subfolders.
*   **Robust Extraction**: Supports extracting CHD files back to **.cue (CD)**, **split BIN/CUE** (one BIN per track), **.toc (cdrdao TOC + BIN)**, **.iso (DVD)**, **.gdi (Dreamcast/Naomi)**, **.img (HDD)**, and **.avi (laserdisc A/V)** with intelligent flag-based auto-detection using the [CHDSharp](https://www.nuget.org/packages/CHDSharp) library. **CD (.cue)** on a GD-ROM CHD produces the Redump split CUE/BIN layout (density markers and pregap fixup, track files numbered by sequence), while **Auto** keeps Dreamcast GDI as its default GD-ROM output. The **CUE style** option writes generated CD CUE sheets in chdman, Redump, or Redump + CATALOG form. CD and split-BIN extraction write cooked sectors like `chdman extractcd` by default; the **Write raw 2448-byte frames (include subcode)** option keeps full frames for CD/GD-ROM CUE and split-BIN output, while GDI output always writes 2352-byte tracks and rejects raw frames; TOC output always preserves subcode. The **Slice start** / **Slice length** options extract only a byte range from raw/HDD/DVD images or a frame range from AVI laserdiscs, with matching chdman `-isb/-ib` or `-isf/-if` fallback arguments. CD/GDI track names and descriptors are numbered by sequence exactly like `chdman`, even when a CHD stores non-sequential track metadata. A/V (laserdisc) CHDs extract **in-process** with CHDSharp's MAME-parity AVI writer, so they no longer need `chdman`; if the built-in reader cannot decode a CHD (corrupt file or an unsupported variant), extraction automatically falls back to `chdman` (not for raw-frame or GDI output).
*   **Laserdisc A/V Support**: `.avi` laserdisc captures (Daphne-style dumps) convert with `createld` - the A/V `avhu` codec (delta-RLE Huffman video + mono FLAC audio), one frame per hunk - through the built-in CHDSharp encoder on every platform, with output that is byte-identical to `chdman createld`. The Convert tab's slice start/length fields encode only a byte range (raw/HDD/DVD) or frame range (AVI laserdisc) of the input.
*   **Archive Integration**: Transparently handles `.zip`, `.7z`, and `.rar` archives, extracting and processing contents automatically while respecting cancellation tokens. Includes a bundled 7-Zip fallback (`7za.exe` on Windows, `7zz` on Linux/macOS) for archives the built-in extractor cannot read, including unsupported ZIP compression methods and `.7z` files; if the bundled extractor is missing or unstartable (for example the app was launched from inside an archive manager's temporary folder), the failure names the tool and explains how to extract the complete release bundle instead of filing a bug report. Split 7-Zip and ZIP volume sets (`.7z.001`/`.zip.001` with later parts beside them) are extracted with that bundled 7-Zip and converted like any other input; multi-part RAR sets (`.partNN.rar`, sets renamed to `.001`, and old-style `.rar` + `.rNN`) are decoded from their first volume, whichever part the batch offers, and only the first volume stays in the list so a set is converted once.
*   **CloneCD Support**: Convert CloneCD `.ccd` disc images to CHD format via the [CCDSharp](https://www.nuget.org/packages/CCDSharp) library. Automatically generates CUE/BIN from `.ccd`/`.img` sets, including trurip-style descriptors that carry the layout only as TOC entries (no track sections), multi-session discs with session-relative track indexes, and case-insensitive companion `.img`/`.sub` lookup.
*   **CSO Decompression**: Built-in support for `.cso`, `.ciso` and ZSO (`.zso`/`ZISO`) files via the [CSOSharp](https://www.nuget.org/packages/CSOSharp) library (supports deflate/zlib and LZ4).
*   **PBP Extraction**: Convert PlayStation `.pbp` files to CHD format via the [PBPSharp](https://www.nuget.org/packages/PBPSharp) library. Single- and multi-disc images authored by popstation, PSX2PSP, iPoPS and pop-fe all extract - including multi-gigabyte files with 64-bit disc offsets, pop-fe's multi-disc containers, uncompressed/stored blocks, zlib-wrapped blocks, and raw streams left unfinished by a writer that flushed with `Z_SYNC_FLUSH` - and a missing or corrupt PARAM.SFO leaves the disc convertible with empty metadata. Files without a PlayStation disc image (PSP homebrew applications, unsupported or corrupt variants) are detected and skipped with a clear message instead of a generic failure.
*   **Smart CUE Normalization**: Detects the actual encoding of `.cue`/`.toc` files (UTF-8, Shift-JIS, Korean CP949, Cyrillic CP1251, Latin-1 and more), strips UTF-8 BOMs (which chdman's parser cannot handle — they produced the "couldn't find bin file []" error), resolves referenced files case-insensitively and zero-padding-tolerantly (`(Track 2)` vs `(Track 02)`), and hands chdman a self-contained, canonicalized cue set — eliminating the common "couldn't find bin file" failures on non-ASCII and BOM-prefixed cues. Bins are referenced in place via relative paths when possible, so no multi-hundred-MB copies are needed for BOM-only cues. WAVE tracks whose header declares more audio than the file contains (the widely distributed Policenauts Saturn English patch ships exactly this shape) are detected and repaired automatically in a private copy, so `Error reading input file (...wav)` and `Unexpected end of file (...wav)` can no longer block a conversion; the original files are never modified.
*   **Raw Audio Track Handling**: Cue files referencing `.raw` audio tracks (common in multi-track CD audio rips) are detected via `GameFileParser`; chdman derives the 2352-byte unit size from the cue's track types, and the `-us 2352` unit-size flag is passed only to `createraw` (which requires it).
*   **Archive Dependency Validation**: Cues, GDI and TOC files extracted from archives are validated before conversion — if the referenced data files are missing from the archive (incomplete download, separate bin archive), the entry is skipped with a clear warning instead of failing inside chdman.
*   **MP3 and Non-Standard WAV Audio Track Support**: Cue sheets with MP3 audio tracks — `cue/bin/mp3` and `cue/iso/mp3` sets (common in Neo Geo CD and older PS1 rips) — are automatically decoded to WAV before conversion, because chdman cannot read MP3 tracks. WAVE tracks that are not already 44.1 kHz stereo 16-bit PCM (22.05 kHz, mono, 8/24-bit or float rips) are re-encoded the same way, because both encoders reject them with "unsupported samplerate". Every normalized track uses chdman's exact requirements (44.1 kHz, stereo, 16-bit PCM), with a built-in decoder fallback for systems without Media Foundation.
*   **bin-only Archives**: Archives that contain only `.bin` files (no `.cue`/`.iso` descriptor) now get an auto-generated cue and convert automatically (MODE2/2352 with automatic MODE1/2352 fallback).

### 🔎 Content-Based Format Detection
A file's extension is the least reliable thing about it. Every input is identified by its leading bytes before the extension is trusted, which turns several "corrupt file" failures into successful conversions.

*   **Raw CD Dumps With the Wrong Name**: A 2352-bytes-per-sector CD dump saved as `.iso`, `.img`, `.bin` or even `.isz` is recognised from its sector sync mark and mode byte, and converted as the CD it is with a generated cue. Previously these went to `createdvd` or `createhd` and failed on `Data size ... is not divisible by sector size`.
*   **Disc Images Wearing an Archive Extension**: A `.rar` or `.zip` that is really a plain disc image, or a byte-split set that was never an archive, is detected and converted instead of being reported as corrupt.
*   **Bare `.bin` Files**: A raw `.bin` with no descriptor is accepted as an input and given a generated cue. When a sibling `.cue`/`.ccd`/`.mds` already covers it, the `.bin` is dropped from the batch so the disc converts once, through its descriptor.
*   **Honest Reporting**: A truncated download, a file with the wrong extension and a genuinely unsupported format read differently in the log, each naming what was found and what to do about it.

### 💿 Awkward Format Support
*   **Alcohol 120% / Daemon Tools**: `.mds`/`.mdf` sets convert directly. The descriptor's track table is parsed to build a matching cue, descriptors that record pregaps get `INDEX 00` (or have the missing pregap sectors rebuilt as zeros) — for MDS v2 the footer's stored length tells which pregaps are in the file, so the layout is resolved per track even when some pregaps are stored and others are not — descriptors naming several data files are joined in track order, images storing 2448 or 2368 bytes per sector have their subchannel tail stripped **per track** (chdman cannot read those; a disc can mix a 2448-byte data track with plain 2352-byte audio), and a `.mdf` that is really an ISO is converted as a DVD image. An `.mdf` whose size matches none of the descriptor's per-track layouts is reported as truncated, still being copied or mismatched, with re-copy/re-download guidance, instead of being filed as an application bug. MDS v2 images are decrypted and decompressed in-process (AES-256 + LRW, zlib), including single-file `.mdx` containers whose whole image is embedded, with the footer's real stored track length used so pregaps kept in the data file are preserved.
*   **ISZ Decompression**: UltraISO `.isz` images are decompressed in-process (zlib, bzip2, stored and zero chunks), including images split across `.i01`/`.i02` or `.part01.isz`/`.part001.isz` segments. The obfuscated tables and stripped bzip2 headers real UltraISO files carry are handled, and UltraISO's own checksum is validated when present. Segments are matched by volume serial number, a missing one is named, and an encrypted image says so rather than failing obscurely. Written against the EZB Systems ISZ File Format Specification 1.00 and checked against libMirage and isz-tool.
*   **Split Volume Sets**: Images split into `.001`/`.002` or `.i00`/`.i01` pieces are rejoined before conversion, and a set with a missing part is reported as such instead of being handed to chdman half-complete. Split 7-Zip/ZIP *archive* sets (`.7z.001`) are extracted with the bundled 7-Zip (`7za.exe` on Windows, `7zz` on Linux/macOS) and converted rather than refused. Only the first volume appears in the file list, so a set is offered once rather than once per piece.
*   **ECM Decoding**: `.ecm` files are decoded in-process, with no external tool to install. ECM works by discarding each sector's EDC checksum and Reed-Solomon parity, so decoding means regenerating them; the implementation is verified byte for byte against Neill Corlett's original encoder and decoder, and the checksum ECM stores for the whole image is validated at the end, so a damaged file is reported rather than turned into a plausible-looking one.
*   **Split-Track Discs**: A `(Track 1)`, `(Track 2)`, ... bin set gets a multi-track cue, so discs with CDDA audio keep their audio tracks instead of converting as a single data track.
*   **Broken Cue Descriptors**: A cue whose `FILE` line names something that is not there is resolved against what is actually on disk, by name beside the cue, by swapping the extension, and for a single-file cue by elimination. Audio tracks and multi-file cues are left alone, because guessing there could silently drop a track.

### ✅ Integrity, Safety & Verification
*   **A Good CHD Is Never Destroyed**: Conversions are written to a staging file and moved into place only after success. Because chdman truncates its output file before it can fail, a second input that maps to the same output name can no longer wipe out the working CHD produced by the first.
*   **Output Collision Warnings**: The output `.chd` name comes from the input's base name, so `Game.cue`, `Game.zip` and `Game.ccd` in one folder all target `Game.chd`. Inputs that would collide are reported at the start of the batch, before any time is spent on them; a collision that only becomes visible once an archive is extracted is detected before that duplicate is encoded, so no time is wasted producing a product that would be discarded.
*   **Failed-File Workflow**: The list keeps the reason each input failed (the last error or warning the converter logged) in a **Reason** column with the full text in its tooltip. `failed-conversions.txt` repeats every failure with that reason, **Select Failed** selects exactly those rows for a retry, **Move Failed** moves every failed input — with its cue/gdi/toc/ccd/mds data files and split volumes — into a `Failed` folder inside the source folder, preserving the relative subfolders its descriptor uses and keeping a descriptor set together even when one of its data files is also listed as failed, **Copy Failure Details** puts the failure list and reasons on the clipboard, and **Submit Sample** uploads one checked failed file (with the user's consent) to private Cloudflare R2 storage so the maintainer can reproduce the failure; descriptor sets and split volumes are packed into one ZIP first. When CHDSharp reports an internal encoder defect — even one the app recovered from with a compatible-codec or uncompressed retry — the app asks once per affected input (before originals can be deleted) whether to submit the source sample for debugging the library defect.
*   **Convert and Extract In Place**: The output folder can be the same as the source folder, or inside it. Conversion is safe there by construction: the output is always `<name>.chd`, which is never itself an input, and it is written to a staging file so an existing CHD is only replaced after success. Extraction takes the CHD's base name, so when its output would land on files that already exist, the whole disc is written to a subfolder named after it instead — existing files are never overwritten, nothing has to be confirmed, and discs with nothing in their way still land directly in the output folder.
*   **Disk Space Preflight**: Free space on the output drive is checked immediately before chdman starts. Clearly insufficient space skips the file with both figures named, rather than discovering the problem an hour into a large conversion. PBP extraction additionally estimates each disc's declared ISO size before writing anything.
*   **Output Folder Preflight**: The destination is probed for existence and write access before a batch starts, so an unwritable folder (e.g. inside `Program Files` without elevation) produces one clear message instead of a run of per-file "Permission denied" failures — and a disconnected drive (unplugged USB stick, dropped network share) is reported once with reconnect guidance instead of failing every file.
*   **chdman-Safe Path Handling**: Non-ASCII characters anywhere along a path (`C:\Users\Kauê Chacon\...`, `D:\Emulátory\...`) and paths at or beyond the 260-character MAX_PATH limit — including the longer staging name — are routed through short ASCII staging directories. If chdman still cannot create its output file, the conversion retries once with the output in an ASCII-safe temporary folder before falling back to the built-in encoder; older chdman builds mangle or cannot open some paths and fail with a misleading "No such file or directory". Cue work directories avoid a non-ASCII system temp folder the same way.
*   **Crash-Aware Error Reporting**: When Windows kills chdman outright (e.g. exit code `-1073741795` = `0xC000001D`, illegal instruction — typically an older CPU missing instructions the bundled build requires), the built-in CHDSharp encoder takes over automatically and the crash is decoded into plain language with actionable guidance. A startup check warns when the bundled chdman cannot run, and startup logs record the process/OS architectures plus which tool binary was selected.
*   **Safe Deletion**: Source files (and their dependencies like `.bin`, `.sub`, etc.) are only deleted if the conversion/extraction is confirmed successful. If Windows still holds the source (a mounted ISO, antivirus scan, read-only file or another program), the app keeps it, logs the operating-system reason with the full path and tells you to close/unmount it and delete it manually — it never reports this environment condition as an application bug.
*   **Batch Verification**: Validate the checksums and structural integrity of existing CHD files using the [CHDSharp](https://www.nuget.org/packages/CHDSharp) library. Differential child CHDs can be verified against a selected or auto-detected parent, and standalone V3-V5 files can repair mismatched header hash fields (`chdman verify --fix` parity).
*   **Parent/Child CHD Support**: Open, verify, extract, hash and inspect differential child CHDs by selecting the parent or letting the app find it by SHA-1/MD5 in the child's folder. The Recompress tab consolidates a child and its parent into a standalone CHD.
*   **Recompress & Codec Selection**: Recompress existing CHDs with the chdman-compatible defaults, the smallest codec set (zstd/cdzs), the most compatible set (zlib/cdzl), a per-platform auto preset, or no compression. The same presets are available for new conversions, and legacy CD/GD metadata can be upgraded during recompression. Recompression can also override the output hunk size (`copy -hs`), write a delta (child) CHD against an output parent (`copy -op`), or copy only a byte range (`copy -isb/-ib`); byte slicing is rejected for CD/GD-ROM and laserdisc sources and removes stale layout metadata (`GDDD`, `IDNT`, `KEY `, `CIS `, `AVAV`, `AVLD` and CD/GD track tags) from sliced raw/HDD/DVD output. A source CHD deleted, moved or renamed after the folder was scanned is skipped with a rescan prompt instead of being reported as an encoder failure.
*   **Platform Detection**: The Explorer detects the disc platform from sector content, preselects the matching file-system parser, and shows the detected title and serial in Image Info. Conversion logs the detected platform when the Auto codec preset is selected.
*   **Optional Checksum Reports**: Write a `<name>.checksums.txt` next to each verified CHD with the whole-image SHA-1, SHA-256, CRC-32 and XXH3-64 plus per-track SHA-1, SHA-256, CRC-32 and XXH3-64 for CD/GD-ROM images. The whole-image hashes cover the decompressed image (not the CHD header's combined hash), the report follows the file into the `Success` folder, and a write failure is only a warning.
*   **CHD Image Info**: The Explorer's **Image Info** expander shows a read-only report built from the CHD header and map - version, hunk/unit sizes, logical size, unit count, header/map/metadata offsets, raw and combined SHA-1, image type and flags (CD/GD-ROM/DVD/HDD/A-V, child, legacy endianness), codecs, metadata tags, decoded ATA IDENTIFY (`IDNT`) model/serial/firmware/geometry/LBA fields plus `KEY` and `CIS` hex previews, decoded laserdisc `AVAV` parameters and `AVLD` VBI records, the CD/GD-ROM track table (including pregap/postgap/start/padding, start LBA and MSF), the per-codec hunk distribution with stored bytes, and the detected platform/title/serial (capped at the first 1,000,000 hunks).
*   **CHD Explorer Inspection Tools**: The Explorer adds a **Sector Inspector** for CD/GD-ROM images (LBA/MSF navigation, 2352-byte sectors and raw 2448-byte frames, hex/text views, save sector/frame, track-table and image-bounds validation), a developer **Hunk Viewer** (map type, codec, raw/compressed length and stored bytes), **Copy TOC** / **Export TOC** actions, and **Cache & Preload** controls with a memory limit and fallback status.
*   **Quick CHD Info**: The Convert, Verify, Extract and Recompress file lists show header-only CHD type, version, hunk size, logical size, codecs and parent linkage in a CHD Info column and tooltip without decompressing the image; child CHDs show their parent requirement without opening the parent.
*   **CUE Style Tools**: The Extract tab's **CUE Tools...** dialog detects whether an existing `.cue` matches chdman, Redump or Redump + CATALOG style against a known SHA-1 hash and converts a `.cue` to another style without extracting a CHD. A single-track conversion keeps the original `FILE` reference when the style-renamed BIN does not exist next to the saved CUE.
*   **Custom Conversion Geometry**: Raw, hard-disk and DVD conversions accept optional custom hunk and unit sizes (validated centrally; chdman-compatible defaults remain unchanged).
*   **Laserdisc Details**: Conversion logs report the laserdisc FPS, resolution, interlacing, channels, sample rate, frame range and hunk size returned by `ChdEncoder.EncodeLaserDisc`.
*   **CHD Metadata Editor**: The Explorer's **Edit Metadata...** dialog lists every metadata entry and adds, replaces, deletes or exports entries (text or binary, with the checksum flag). CHD v3-V5 files are rewritten atomically through CHDSharp's metadata API, which updates only the metadata chain and recomputes the combined SHA-1; the image data, map and raw SHA-1 stay unchanged. Large CHDs are copied to a temporary file while applying a change, so the dialog shows progress and prevents closing mid-write.
*   **Automated Organization**: Optionally move verified or failed files into dedicated subfolders (`Success`/`Failed`) while ignoring these special folders during subsequent scans.
*   **Cleanup**: Automatically removes empty subdirectories left behind after files are moved or deleted.
*   **Dependency Protection**: Performs a dependency check on startup and notifies you on Windows when `chdman.exe` is missing; every conversion then runs on the built-in CHDSharp encoder, so conversion never fails for a missing encoder. If the release archive was not fully extracted, a startup guard names the missing native rendering libraries and writes `startup-error.log` instead of crashing.
*   **File System Monitoring**: Automatically monitors the input folder for file changes (deletions, renames, creations) during batch processing and provides diagnostic context when a file goes missing mid-operation.
*   **Corrupt Image Detection**: Warns early when a disc image's size does not match any standard sector layout, so you can spot truncated or corrupt files before the conversion runs.
*   **GDI Descriptor Validation**: A Dreamcast `.gdi` whose first line declares a different number of tracks than it lists is rejected before encoding with the exact first-line correction (or a re-create/re-download hint when the track entries themselves have gaps), instead of the encoders' opaque `Track N is out of expected range of 1 to M` failure. The malformed-input message is excluded from automatic bug reports.
*   **Resilient File Deletion**: Source-file deletion retries with backoff for up to ~45 seconds (handles transient antivirus/file-explorer locks) and automatically clears the read-only attribute when needed.
*   **Resilient File Copy**: CloneCD `.img` → `.bin` copies retry with backoff (4 attempts), preventing transient locking failures during conversion.
*   **Clear Error Messages**: Precise, actionable messages for data-side failures — missing volumes in multi-part RAR archives, disconnected network drives, and locked files — instead of generic errors.

### 📊 Performance & UI
*   **Real-time Telemetry**: Monitor disk write/read speeds and elapsed time during operations.
*   **Live Tool Output**: Every `chdman` output line reaches the activity log, progress included, with completion lines marked with a check; the built-in CHDSharp encoder/reader logs progress every 10% for conversion, verification, extraction and hashing.
*   **Optimized Logging**: Log lines are batched, each line is capped at 2,000 characters, at most 200 lines are appended per UI flush, and the on-screen text is capped — so a very large log never freezes the window during long-running tasks. The rolling file sink rotates at 10 MB.
*   **Read-ahead Extraction**: CHDSharp pre-decompresses the next 16 hunks in the background while extracting, overlapping decompression with the disk writes.
*   **Responsive Archive Extraction**: Drive probing and ZIP central-directory sizing run off the UI thread, network drives are filtered before readiness checks, and ZIP extraction reports progress every 10% with cancellation checks inside each entry. A disconnected network drive can no longer freeze the window for the SMB timeout before an archive starts.
*   **AppData Storage**: Logs are stored under `%LocalAppData%\CHDStudio\logs` and F8 screenshots under `%LocalAppData%\CHDStudio\screenshots` (a `screenshots` folder next to the app is the fallback when AppData is not writable). The title-bar **AppData** button opens the folder. Temporary work folders prefer the system temp directory and only fall back to a `CHDStudio_Temp` folder on a drive root when the system temp path is unusable for chdman; empty fallback folders are cleaned up automatically.
*   **Donation Banner**: The main window shows a dismissible donation banner instead of a title-bar button. **Donate** opens the CHD Studio donation page with the application preselected; **I already donated** stores the email you used in `%LocalAppData%\CHDStudio\donation.json`, checks the website's existing donation API, and hides the banner once a completed donation is recognized. Donations are optional and never unlock additional features. A previously saved email is rechecked silently at startup.
*   **Avalonia Theming**: Modern dark-themed UI powered by [Avalonia](https://avaloniaui.net/) 12.2 with its Fluent theme, a static dark background, rounded corners, and a custom title bar.

### 🔄 Updates & Stability
*   **Automatic Updates**: At startup CHD Studio checks GitHub releases over strict TLS and offers to download, verify GitHub's required SHA-256 asset digest, install and restart automatically. Windows installers and portable ZIPs, Linux AppImage and tar.gz builds, and macOS DMG builds update themselves; Flatpak and unsupported layouts open the release page.
*   **Automated Bug Reporting**: Built-in error reporting system helps improve the application by automatically sending crash reports (no personal data collected). Known OS-level issues and user-data conditions (corrupt files, chdman's own failures, stats API rate limits, a missing bundled extractor or damaged AVI) are filtered out automatically, while genuine application defects — including CHDSharp/PBPSharp extraction failures (with debug details) — still reach the developer. Every CHDSharp encoder defect carries compact `[encoder diagnostics: ...]` context (command, input, geometry, codecs, chdman fallback, attempt failures and raw staged CHD header/map fields); recovered defects (compatible-codec or uncompressed retries) are still logged at Warning level and reported with diagnostics rather than downgraded to Information. After a reportable CHDSharp defect, the app asks once per affected input, while the source still exists, whether to upload an opt-in diagnostic sample for the library maintainer. By-design notices, such as skipping a duplicate output, are logged at information level and never leave the app. A safety timer prevents the report throttle from hanging indefinitely on network issues.

---

## 📂 Supported Formats

| Category             | Formats                                                                          |
|:---------------------|:---------------------------------------------------------------------------------|
| **Standard Images**  | `.iso`, `.cue` (+`.bin`), `.img`, `.ccd` (+`.img`), `.raw`, `.toc`, bare `.bin`   |
| **Console Specific** | `.gdi` (Dreamcast), `.pbp` (PlayStation)                                          |
| **Compressed**       | `.cso` (Compressed ISO), `.isz` (UltraISO), `.ecm` (Error Code Modeler)           |
| **Alcohol 120%**     | `.mds` (+`.mdf`), `.mdx` (Daemon Tools v2 single-file), including 2448-byte subchannel sectors |
| **Laserdisc**        | `.avi` (A/V CHD input/output via `createld`/`extractld`)                           |
| **Split Sets**       | `.001`/`.002`..., `.i00`/`.i01`... (add the first volume; the rest are found)       |
| **Archives**         | `.zip`, `.7z`, `.rar`                                                             |
| **Output**           | `.chd` (Compressed Hunks of Data)                                                 |

Only the descriptor or first volume of a multi-file set is listed for conversion. The `.mdf` behind a `.mds`, the `.bin` behind a `.cue`, and the later parts of a split set are found automatically, so each disc is converted once.

---

## 🛠️ Technical Logic

The application implements priority-based logic to ensure compatibility. Content is inspected first, and the extension only decides the outcome for files whose content did not settle it:

1.  **Content Inspection**: The leading bytes are read. A raw CD image, an Alcohol descriptor, an ISZ, an ECM, an archive or an existing CHD is routed on what it is, whatever it is called. A raw CD image gets a generated cue and goes to `createcd`.
2.  **Split Volume Sets**: Numbered pieces are rejoined into a single image, which is then classified as above.
3.  **Compressed Containers**: `.isz`, `.ecm` and `.cso` are all decompressed in-process, and the restored image is classified as above.
4.  **Descriptors**: `.cue`, `.gdi` and `.toc` go to `createcd` after cue normalization. `.ccd` becomes a cue via CCDSharp, `.mds` via the Alcohol parser, and `.pbp` is extracted to CUE/BIN via PBPSharp.
5.  **DVD Images (`.iso`)**: Defaults to `createdvd`, once content inspection has ruled out a mislabelled raw CD dump.
6.  **Hard Disk Images (`.img`)**: Defaults to `createhd` unless an accompanying `.cue` file is detected, in which case `createcd` is used.
7.  **Raw Data (`.raw`)**: Defaults to `createraw` with `-us 2352`. Cue descriptors referencing `.raw` audio tracks are converted through the cue, which carries the 2352-byte unit size in its track types.
8.  **Laserdisc (`.avi`)**: Always converts with `createld` (A/V `avhu` codec, one frame per hunk), regardless of the Force CD/DVD checkboxes.

Generated cue sheets reference the disc image where it already lies rather than copying it, because chdman resolves a cue's `FILE` entry against the cue's own directory. That also means such a cue has to be written on the same volume as the image, since chdman cannot follow an absolute `FILE` path.

*Note: Users can manually override these settings via the UI to force specific modes (except for PBP which always extracts first).*

---

## 💻 Requirements

*   **Operating System**: Windows 10 / 11 (x64 or ARM64), Linux (x64 or ARM64) and macOS (Intel or Apple silicon); release bundles are published for all six runtime identifiers (Windows `.zip` + setup executable, Linux `.tar.gz`/AppImage/Flatpak, macOS `.dmg`).
*   **Runtime**: [.NET 11.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0) on Windows (required by both the portable `.zip` and the setup executable); the .NET 11.0 runtime on Linux and macOS
*   **Bundled Dependencies**:
    *   `chdman.exe` / `chdman_arm64.exe` (MAME Project — primary encoder on Windows, extraction fallback)
    *   `7za.exe` / `7za_arm64.exe` (Windows) or `7zz` (official 7-Zip 26.03, Linux/macOS) — 7-Zip fallback extraction
*   **Built-in Encoder**: [CHDSharp](https://www.nuget.org/packages/CHDSharp) (CHDSharpLib 1.7.9) runs in-process on every platform — the automatic fallback behind chdman on Windows and the primary encoder on Linux/macOS.
*   **No Other Dependencies**: every format above is handled inside the application. There is nothing else to download, and both x64 and ARM64 get the same feature set.
*   **Library Dependencies**:
    * [Avalonia](https://avaloniaui.net/) (v12.2.2) - Cross-platform Fluent Design UI framework and controls
    * [CHDSharp](https://www.nuget.org/packages/CHDSharp) (v1.7.9) - Pure C# CHD reading, verification, extraction, and in-process creation (chdman byte-identical output)
    * [CSOSharp](https://www.nuget.org/packages/CSOSharp) (v1.2.0) - Pure C# CSO/CISO/ZSO decompression (deflate + LZ4)
    * [PBPSharp](https://www.nuget.org/packages/PBPSharp) (v1.1.10) - Pure C# PBP extraction and SFO parsing
    * [CCDSharp](https://www.nuget.org/packages/CCDSharp) (v1.0.5) — Pure C# CloneCD (.ccd/.img/.sub) parsing and conversion
    * [MDSSharp](https://www.nuget.org/packages/MDSSharp) (v1.3.3) - Pure C# Alcohol 120% / Daemon Tools (.mds/.mdf/.mdx) parsing, v2 decryption and cue preparation
    * [ISZSharp](https://www.nuget.org/packages/ISZSharp) (v1.0.5) — Pure C# UltraISO ISZ decompression
    * [SharpCompress](https://github.com/adamhathcock/sharpcompress) (v0.50.12) - Archive extraction, and bzip2 decompression for ISZ images
    * [NAudio](https://github.com/naudio/NAudio) (v3.4.0) - MP3 audio track decoding on Windows (Media Foundation); Linux and macOS use `ffmpeg` from `PATH`
    * [VideoGameFileSystemParser](https://www.nuget.org/packages/VideoGameFileSystemParser) (v1.4.0) - Console file-system parser used by the CHD Explorer
    * [Serilog](https://serilog.net/) (v4.4.2) - Structured diagnostic logging

---

## 📥 Installation

1.  Download the latest bundle from the [Releases](https://github.com/purelogiccode/CHDStudio/releases) page: the `-setup.exe` installer or `.zip` for Windows (`win-x64` or `win-arm64`), the `.tar.gz` for Linux (`linux-x64` or `linux-arm64`), the `.dmg` for macOS (`osx-x64` or `osx-arm64`), or the `.AppImage`/`.flatpak` for portable Linux use.
2.  **Windows installer:** run `release_<version>_win-x64-setup.exe` (or `win-arm64-setup.exe`) and follow the wizard; it installs to `Program Files\CHD Studio` (per-user install available with `/CURRENTUSER`) and requires the .NET 11 Desktop Runtime. For the portable `.zip`, extract it to a permanent folder. For Linux/macOS extract the archive or mount the disk image and move the contents to a permanent folder. For AppImage, mark the file executable and run it; for Flatpak, install the bundle with `flatpak install --user <bundle>.flatpak`.
3.  **Important** (Windows): ensure the tool `.exe` files (including ARM64 variants) remain in the same directory as `CHDStudio.exe`. On Linux and macOS, keep `7zz` next to the app inside the `CHDStudio` folder; nothing else is required because the CHDSharp encoder is built in.
4.  Launch the application.

Each release bundle is named `release_<version>_<rid>.<ext>` (for example `release_3.23.0_win-x64.zip`, `release_3.23.0_win-x64-setup.exe`, `release_3.23.0_linux-x64.tar.gz` or `release_3.23.0_osx-arm64.dmg`) and contains the framework-dependent single-file app, the native Avalonia libraries, the matching `chdman`/7-Zip tools, and this `ReadMe.md`, `LICENSE.txt` and `WhatsNew.md`. The .NET 11 runtime is **not** embedded in the `.zip`/`-setup.exe`/`.tar.gz`/`.dmg` executables. The Linux `.AppImage` and `.flatpak` are self-contained and include the runtime.

Every release bundle (including both Windows setup executables) is built by GitHub Actions and gets a signed build-provenance attestation. Verify a download with the GitHub CLI:

```sh
gh attestation verify release_<version>_<rid>.<ext> --repo purelogiccode/CHDStudio
```

---

## 📖 Usage

The application also accepts a folder path as a command-line argument to quickly populate the source directory:
```sh
CHDStudio.exe "C:\ROMs\MyGames"
```

### Conversion Workflow
1.  Navigate to the **Convert to CHD** tab.
2.  Select your **Source Folder** (containing images or archives).
3.  Select your **Output Folder**.
4.  *(Optional)* Check "Process smaller files first" to sort by file size.
5.  *(Optional)* Check "Force CD" or "Force DVD" to override automatic command detection. For PSP ISOs intended for PPSSPP, enable **PSP 2048 hunk** (forces `createdvd -hs 2048`).
6.  *(Optional)* Choose a **Compression** preset (Default, Smallest, Most compatible, Auto or Uncompressed).
7.  *(Optional)* Enable **Create a delta (child) CHD against a parent** and select the parent CHD.
8.  *(Optional)* Set **Slice start** / **Slice length** to encode only part of a raw/HDD/DVD input (bytes) or AVI laserdisc input (frames); leave length blank to encode to the end.
9.  *(Optional)* Set a time limit per file to abort conversions that exceed the specified duration.
10. *(Optional)* Enable "Delete original files" to clean up source data after a successful conversion.
11. Click **Start Conversion**.
12. Review the **Status** and **Reason** columns and the batch summary. Failed rows are marked `Failed`, the Reason column shows the last error or warning logged for the file, and `failed-conversions.txt` in the output folder lists every failure with its reason. **Select Failed** selects only those rows for a retry; **Move Failed** moves every failed input (with its cue/gdi/toc/ccd/mds data files and split volumes) into a `Failed` folder inside the source folder, so a difficult set can be examined separately. To have a failing file investigated, check exactly one failed row and click **Submit Sample**; the app uploads it directly to the maintainer's private Cloudflare R2 storage with progress and a consent prompt. The summary reports the measured source size, CHD output size and space saved.

### Extraction Workflow
1.  Navigate to the **Extract CHD Files** tab.
2.  Select your **Source Folder** (containing `.chd` files).
3.  Select your **Output Folder**.
4.  Choose the desired output format (Auto-detect, CD `.cue`, CD split BIN/CUE `.cue`, TOC `.toc`, DVD `.iso`, Dreamcast `.gdi`, HDD `.img`, Laserdisc `.avi`), plus the **CUE style** for CD descriptors (chdman, Redump, or Redump + CATALOG) and the optional raw 2448-byte frame mode.
5.  *(Optional)* Set **Slice start** / **Slice length** to extract only part of a raw/HDD/DVD image (bytes) or AVI laserdisc (frames); leave length blank to extract to the end.
6.  *(Optional)* Enable "Include subfolders" to process nested directories.
7.  *(Optional)* Enable "Delete original CHD files" to clean up after successful extraction.
8.  *(Optional)* For a differential child CHD, select its **Parent CHD** or leave auto-detection enabled.
9.  Click **Start Extraction**.

### Verification Workflow
1.  Navigate to the **Verify CHD Files** tab.
2.  Select the folder containing your `.chd` files.
3.  Configure folder organization options (Success/Failed folders).
4.  *(Optional)* Enable "Write a checksum report (.checksums.txt) next to each verified CHD".
5.  *(Optional)* For a differential child CHD, select its **Parent CHD** or leave auto-detection enabled.
6.  *(Optional)* Enable "Repair header hashes when verification finds a mismatch".
7.  Click **Start Verification**.

### Recompression Workflow
1.  Navigate to the **Recompress CHD** tab.
2.  Select the folder containing `.chd` files and an output folder.
3.  Choose a **Compression** preset.
4.  *(Optional)* For a child CHD, select its **Parent CHD** or leave auto-detection enabled; the output is written as a standalone CHD.
5.  *(Optional)* Enter a **Hunk size (bytes)** override (`copy -hs`), enable **Write as a delta (child) CHD against an output parent** and select the parent (`copy -op`), or set **Slice start** / **Slice length** (`copy -isb/-ib`) to recompress only a byte range of the source CHD.
6.  *(Optional)* Enable deep verification, legacy metadata upgrade, or deleting the original after success.
7.  Click **Start Recompression**.

---

## 📖 Documentation

The full project documentation (user guide, architecture, developer references, and troubleshooting) lives in the **[`docs/`](docs/index.md) wiki**:

* [Project Overview](docs/01-overview.md)
* [Getting Started](docs/02-getting-started.md)
* [Architecture](docs/03-architecture.md)
* [User Guide](docs/04-user-guide.md)
* [Conversion Pipeline](docs/05-conversion-pipeline.md)
* [Extraction & Verification](docs/06-extraction-and-verification.md)
* [Services Reference](docs/07-services-reference.md)
* [Utilities Reference](docs/08-utilities-reference.md)
* [Bug Reporting System](docs/09-bug-reporting.md)
* [Embedded Libraries](docs/10-libraries.md)
* [Testing](docs/11-testing.md)
* [Application Data](docs/12-application-data.md)
* [Troubleshooting](docs/13-troubleshooting.md)
* [Release & Deployment](docs/14-release-and-deployment.md)
* [Security & Quality](docs/15-security-and-quality.md)

The changelog for each release lives in [WhatsNew.md](WhatsNew.md).

---

## 🔐 Security

Security reports are handled privately through GitHub's vulnerability reporting. Do **not** open a public issue for a security problem. See [SECURITY.md](SECURITY.md) for the supported versions, scope and response timeline, and [Security & Quality](docs/15-security-and-quality.md) for the repository's CodeQL, Dependency Review, Scorecard, secret scanning, branch protection and release-provenance setup.

---

## 🤝 Contributing & Support

If you encounter issues or have feature requests, please use the [GitHub Issues](https://github.com/purelogiccode/CHDStudio/issues) tracker.

**Support the Project:**
If this tool saves you time, consider supporting further development:
*   ⭐ **Star this repository** on GitHub.
*   ☕ **Donate**: [www.purelogiccode.com/donate](https://www.purelogiccode.com/donate)

---

## 📜 License

This project is licensed under the **GNU General Public License v3.0**. See the [LICENSE.txt](LICENSE.txt) file for details.

**Acknowledgements:**
*   [MAME Team](https://www.mamedev.org/) for `chdman`.
*   [CHDSharp](https://www.nuget.org/packages/CHDSharp) by Peterson Fernandes — Pure C# CHD library supporting V1-V5, all 10 codecs, parent/child chaining, parallel verification, and CHD creation that is byte-identical to `chdman` (verified across a 56-disc battle corpus).
*   [Avalonia](https://avaloniaui.net/) by the Avalonia community — Cross-platform .NET UI framework powering the application front end.
*   [CSOSharp](https://www.nuget.org/packages/CSOSharp) by Peterson Fernandes — Pure C# CSO/CISO decompression library.
*   [PBPSharp](https://www.nuget.org/packages/PBPSharp) by Peterson Fernandes — Pure C# PlayStation PBP extraction library.
*   [CCDSharp](https://www.nuget.org/packages/CCDSharp) by Peterson Fernandes — Pure C# CloneCD disc image parsing and conversion library.
*   [SharpCompress](https://github.com/adamhathcock/sharpcompress) for archive handling and bzip2 decompression.
*   [EZB Systems](https://www.ezbsystems.com/) for publishing the [ISZ File Format Specification](https://www.ezbsystems.com/isz/iszspec.txt), which the ISZ decompressor is written against.
*   [libMirage](https://github.com/cdemu/cdemu) by Henrik Stokseth and [isz-tool](https://github.com/oserres/isz-tool) by Olivier Serres, whose independent ISZ readers the decoder was checked against for the behaviours the specification omits (obfuscated tables, stripped bzip2 headers, the checksum calculation).
*   Neill Corlett for ECM. His GPL-2.0-or-later reference implementation defines the format the in-process `.ecm` decoder implements, and was used to verify it byte for byte.
*   [NAudio](https://github.com/naudio/NAudio) by Mark Heath — MP3 decoding via Windows Media Foundation.
*   [Serilog](https://serilog.net/) for structured logging.
*   [Igor Pavlov](https://www.7-zip.org/) for the 7-Zip command-line tools (`7za.exe` / `7zz`).

---
Developed by [Pure Logic Code](https://www.purelogiccode.com)
