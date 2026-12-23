---
title: Utilities Reference
nav_order: 9
---

# 8. Utilities Reference

All classes live in `CHDStudio/Utilities/` (and `Models/` where noted).

---

## 8.1 PathUtils

`internal static class PathUtils` (`PathUtils.cs:12`)

| Member | Behavior |
|--------|----------|
| `MaxChdmanPath` | Path length chdman handles reliably (260). Its CRT file APIs use ANSI paths capped at MAX_PATH; longer input/output paths fail with "No such file or directory" even when the file exists. |
| `IsAsciiPath(path)` | True when every character is ASCII (`&lt;=` 127). chdman converts its UTF-16 command line down to the ANSI code page, so non-ASCII characters anywhere along a path (accented user names such as `C:\Users\Kauê`, non-Latin folder names) can be mangled before they reach its file APIs. |
| `IsChdmanSafePath(path)` | True when the path can be handed to chdman as-is: pure ASCII **and** below `MaxChdmanPath`. |
| `CreateAsciiSafeTempDirectory(tempDirPrefix)` | Creates a unique staging directory whose full path is pure ASCII and well below MAX_PATH. Prefers the system temp location but falls back to `{drive}\CHDStudio_Temp` on fixed drives (roomiest first), because `%TEMP%` lives under the user profile and can contain exactly the characters this exists to avoid. The drive-root folders are the same ones startup cleanup knows about. |
| `SanitizeFileName(name)` | Replaces invalid filename chars with `_`; makes the final trailing period an `_` (one pass: `"file..."` → `"file.._"`, `"..."` → `".."_`), keeping names recognizable instead of collapsing them; falls back to a GUID when the result is empty/all underscores. |
| `GetSafeTempFileName(original, desiredExt, tempDir)` | Sanitized base name + desired extension (leading dot stripped), combined under `tempDir`. |
| `GetSafeRelativePath(relativeTo, path)` | `Path.GetRelativePath` when both paths share a root; otherwise `"."` (same folder). Used to preserve the directory structure in outputs. |
| `IsSameOrInsideDirectory(root, candidate)` | True when `candidate` is the same directory as `root` or nested inside it. Compares **normalized full paths**, so `D:\Games`, `D:\Games\` and `D:\Games\..\Games` all match, and appends the separator before the prefix test so `D:\Games2` is not read as being inside `D:\Games`. Never throws — a bad path returns false, because callers only use it to decide whether to log a note. |
| `ReserveFreeSubdirectory(parentDirectory, baseName)` | Returns a path under `parentDirectory` named after a sanitized `baseName` that nothing currently occupies, stepping through `Name (2)`, `Name (3)` … up to 999 and then falling back to a GUID suffix. Tests for both a directory **and** a file of that name, since an extension-less file would block the directory just as a folder would. Does **not** create the directory — the caller decides whether it is needed. Used by extraction to divert a disc that would otherwise overwrite existing files (see [Extraction §6](06-extraction-and-verification.md#extracting-into-the-source-folder)). |
| `GetBestTempDirectory(inputFilePath, outputFolderPath, tempDirPrefix, requiredBytes)` | Selects the best temp root from only the input drive, output drive and system temp. **The system temp folder is the default**: when its path is chdman-safe (pure ASCII, below MAX_PATH) and its volume has the required free space (≥ 1 GiB when `requiredBytes` is 0), `{system temp}\{tempDirPrefix}{guid}` is returned and no drive-root folder is touched. Otherwise the roomiest of those three ready drives is used, probing writability and returning `{root}\CHDStudio_Temp\{tempDirPrefix}{guid}`; if nothing works, system temp is used anyway. Other drives are deliberately not enumerated, because probing a disconnected network mapping or a sleeping external disk can block the UI for many seconds. |
| `GetPossibleTempBasePaths()` | System temp plus every existing `X:\CHDStudio_Temp` on fixed drives — used by startup cleanup. |
| `TryDeleteEmptyTempParent(tempDirectory)` / `TryDeleteEmptyTempFolder(folder)` | Removes a `CHDStudio_Temp` folder once it is empty (never any other folder name), so the drive-root fallback does not linger after a batch or a previous run. |
| `CreateTempDirectoryOnSameVolume(referencePath, tempDirPrefix)` | Creates and returns a temp directory **on the same volume as `referencePath`**, or `null` when none can be created there. Prefers the system temp directory when it already happens to be on that volume **and** its path is chdman-safe (no special permissions needed), otherwise `{root}\CHDStudio_Temp` — the same layout `GetBestTempDirectory` falls back to, so startup cleanup already finds it. An unsafe `%TEMP%` remains the last resort so a generated cue still gets a chance to convert. |
| `ValidateAndNormalizePath(path, pathName, onLog, onError)` | `GetFullPath` + existence check with friendly errors. |

> **`GetBestTempDirectory` vs `CreateTempDirectoryOnSameVolume`.** The first uses the system temp folder by default and only falls back to the roomiest of the input/output/system-temp drives when that is unsafe or too small. The second pins the directory to one volume, which is what a **generated cue** needs: chdman joins a cue's `FILE` entry to the cue's own directory and cannot follow an absolute path, so a cue on the wrong volume simply cannot reach its image (see [Conversion Pipeline §5.8](05-conversion-pipeline.md#58-generated-cues-and-the-same-volume-constraint)). Using the roomiest-drive helper for cue staging silently disabled the generated-cue feature whenever the source drive was not the emptiest drive.

---

## 8.2 CueNormalizer, CueWorkDirectory & WavHeaderSanitizer

### CueNormalizer (`CueNormalizer.cs`)

`internal static class CueNormalizer` — produces a canonical, chdman-safe cue or cdrdao TOC.

- `NormalizeAsync(cuePath, token, transform?)`:
  1. Reads lines with `GameFileParser.ReadLinesWithDetectedEncodingAsync` (encoding + BOM detection).
  2. Cues: processes lines starting with `FILE ` (case-insensitive); everything else passes through verbatim. cdrdao TOCs (`.toc`): processes `FILE`/`DATAFILE`/`AUDIOFILE` lines and keeps the argument tokens after the name (`SWAP`, `#decimal`/MSF offsets and lengths) verbatim — they describe positions inside the file, which copying does not change.
  3. Resolves each reference: **exact case-sensitive** match → **case-insensitive** match → **zero-padding-tolerant** match (`(Track 2)` ↔ `(Track 02)`/`(Track 002)` via `TrackNumberRegex`).
  4. Applies an optional transform (used to rewrite MP3 → WAV names and track types).
  5. Compares the canonical line with the original; flags `NeedsRewrite`/`ReferencesChanged`.
- A cue `FILE` line without a type token gets one inferred from the referenced extension (`BINARY` for bin/img/iso/raw, `WAVE`, `MP3`, `AIFF`); a name quoted with backslash-escaped quotes (`FILE \"track01.bin\"`, written by some tools) has the escape backslash removed so the reference resolves and the rewrite is consumable by both encoders.
- Two `FILE` lines that name **different** files never resolve to the same file: a repeated reference is accepted only when the cue names it the same way (case-insensitively). Collapsing different names onto one image would turn a multi-bin cue into a single-bin one and make both tracks start at the same position.
- `WriteCanonicalCueAsync` — writes **UTF-8 without BOM**, CRLF line endings.
- `GetTrackType` — token after the last quote, matched against `[BINARY, WAVE, MP3, AIFF, MOTOROLA, AUDIO]` (case-insensitive), upper-cased; tolerates cdrdao TOC extra columns.
- Result model `CueNormalizationResult` carries `SourceEncoding`, `HasBom`, `References`, `UnresolvedNames`, `CanonicalLines`, `NeedsRewrite`, `ReferencesChanged`, `CanonicalCueText`.
- Reference model `CueFileReference(ReferencedName, ResolvedName, FullPath, TrackType, WasNameCorrected)`.

### CueWorkDirectory (`CueWorkDirectory.cs`)

`internal static class CueWorkDirectory` — builds a self-contained ASCII work directory when the cue can't be handed to chdman as-is.

- `PrepareAsync(cuePath, tempDirPrefix, mp3Decoder?, onLog?, token)` → `CueWorkDirectoryResult(WorkCuePath, WorkDir, UnresolvedNames)`:
  - No work needed (UTF-8, no BOM, ASCII names, no corrections, no MP3, no over-declared or non-standard WAVE track, safe path lengths) → `(null, null, [])`.
  - **WAVE rework fast path**: when the only defect is one or more `WAVE` tracks that need a header repair or format normalization, the work directory is created **on the cue's own volume** and the canonical cue references every other file (the disc image included) **in place via relative paths**; only the affected WAVs are copied, and their headers are clamped in the copy or the files are re-encoded to 44.1 kHz stereo 16-bit PCM by `WavAudioNormalizer`. Declined when a reference cannot be reached relatively or when the same-volume directory cannot be created — then the full path below reworks the copies instead.
  - **BOM-only fast path**: writes a BOM-free canonical descriptor named `game.<ext>` into the work dir that references bins **in place via relative paths** — no bin copies. The source extension is kept (`.cue` stays `.cue`, cdrdao `.toc` stays `.toc`): both encoders dispatch parsers by extension, and a cdrdao `.toc` renamed to `.cue` would be read by the CUE parser and fail with `Malformed TRACK command`. Declined when any bin is on another drive or when the descriptor/references are at or beyond MAX_PATH (the relative references would rejoin into the same overlong paths).
  - Full path: copies every referenced file under safe `trackNN.ext` names (MP3 tracks decoded to `trackNN.wav` via the MP3 decoder, non-standard WAVE tracks re-encoded by `WavAudioNormalizer`, track type rewritten to `WAVE`), then writes the canonical descriptor. Overlong paths force this copy-based route so chdman only ever sees short ASCII names. Over-declared WAVE copies are clamped here as well.
  - Unresolved references → returned in `UnresolvedNames` (caller skips conversion).
  - On failure the work dir is deleted and the exception rethrown.
- `TryWriteInPlaceWorkCueAsync` — the BOM fast path above; `TryPrepareWaveWorkDirAsync` — the WAVE rework fast path; `CopyWithRetryAsync` copies bins with up to 4 attempts (300 ms × attempt backoff).

### WavHeaderSanitizer (`WavHeaderSanitizer.cs`)

`internal static class WavHeaderSanitizer` — repairs PCM WAVE files whose RIFF/data size fields declare more audio than the file actually contains. Both encoders read the declared length: chdman aborts mid-conversion with `Error reading input file (...)` and the built-in encoder reports `Unexpected end of file (...)`; some widely distributed rips (the Policenauts Saturn English patch ships one CD frame more than it holds on all three discs) fail every conversion because of it.

- `TryGetDataChunk(wavPath, out dataOffset, out declaredDataLength, out fileLength)` — walks the RIFF chunks exactly like the encoders' MAME-derived parser (`fmt ` payload skipped by its size field, non-`data` chunks skipped by theirs) and reports where the audio starts and what the data chunk declares. Returns `false` for non-WAVE, malformed or unreadable files.
- `TryGetFormat(wavPath, out WavFormatInfo)` — reads the `fmt ` chunk's format tag, channel count, sample rate and bit depth. Returns `false` for non-WAVE, malformed or unreadable files.
- `IsOverDeclared(wavPath)` — `true` when the data chunk's declared length runs past the end of the file.
- `ClampDeclaredSizes(wavPath)` — clamps the data size field (and the RIFF size when it over-declares too) to the bytes actually present and returns how many audio bytes were over-declared, or `0` when nothing changed. Files that are not over-declared are left byte-identical.

> **Where the repair is applied.** Only on the private work copy built by `CueWorkDirectory` — the user's originals are never modified. The clamped track simply contains the frames that exist; the header was wrong by exactly the missing frame in the real-world file, so the audio is complete.

### WavAudioNormalizer (`WavAudioNormalizer.cs`)

`internal static class WavAudioNormalizer` — rewrites `WAVE` tracks that neither encoder can consume: chdman rejects any sample rate other than 44100 Hz and requires stereo 16-bit PCM, while CHDSharp reports `Unsupported samplerate - only 44100 is supported`.

- `NeedsNormalization(wavPath)` — `true` when the file is a readable `RIFF/WAVE` whose `fmt ` fields are not PCM, 2 channels, 44100 Hz and 16 bits.
- `NormalizeAsync(sourcePath, destinationPath, onLog?, token)` — writes a 44100 Hz stereo 16-bit PCM copy. On Windows it uses NAudio (`WaveFileReader` + `NormalizeForChdman` + `CreateWaveFile16`), falling back to ffmpeg when the built-in reader cannot decode the source; on Linux/macOS it uses ffmpeg from `PATH`, the same dependency the MP3 decoder already needs.

### Why this exists

chdman's cue parser does **not** skip a UTF-8 BOM — the first token becomes `"\uFEFFFILE"` and chdman reports `couldn't find bin file []` even when every bin exists. Non-UTF-8 text (Korean/Cyrillic), non-ASCII names/paths, and zero-padding name mismatches produce the same class of failure. Normalization + work directories eliminate all of them.

---

## 8.3 GameFileParser

`internal static class GameFileParser` (`GameFileParser.cs:11`)

- `GetReferencedFilesFromCueAsync` / `FromGdiAsync` / `FromTocAsync` — extract referenced file names from descriptors:
  - **cue/toc**: `FILE ` lines; quoted or unquoted names; the last space-delimited token is stripped when it is a known track type. TOCs also recognize the cdrdao keywords `DATAFILE`/`AUDIOFILE` (unquoted names are a single token; offset/length arguments never become part of the name). A backslash directly before the closing quote is treated as the escape half of a quoted name (`FILE \"track01.bin\"` from tools that escape their quotes).
  - **gdi**: skips line 0 (track-count header); quoted names between first/last quote; unquoted lines need ≥ 5 whitespace parts, with names spanning parts 4..end when > 6 parts (spaces in filenames).
- `ReadLinesWithDetectedEncodingAsync` — BOM detection (UTF-8 → **UTF-32LE before UTF-16LE** → UTF-16LE → UTF-16BE), then strict UTF-8, then legacy codepages `[932, 949, 936, 1251, 866, 1252]` ("ordered by likelihood for game rips") scored +10 per `FILE` line whose name resolves to an existing file; ties broken by declared order; last resort `Encoding.Default`.
- `CueDeclaresTracksAsync` — true when a cue/toc descriptor has at least one `TRACK ` line. `ConvertToChdAsync` uses it to reject a track-less descriptor before starting chdman, which would otherwise read zero tracks and then loop forever on an empty disc.
- Used by the conversion pipeline for dependency validation, by `CueNormalizer`, by that track check, and by `DeleteOriginalGameFilesAsync`.

---

## 8.4 BinCueGenerator

`internal static class BinCueGenerator` (`BinCueGenerator.cs:13`)

Generates cue files for **bin-only archives** (no descriptor in the archive).

- Constants: `Mode2 = "MODE2/2352"`, `Mode1 = "MODE1/2352"`, auto-cue marker `".autocue"`.
- `GetAutoCuePath(binPath)` → `{bin}.autocue.cue`; `IsAutoCue(path)` → filename ends with `.autocue.cue`.
- `BuildCueContent(binFileName, mode)` → single-track `FILE ... BINARY / TRACK 01 {mode} / INDEX 01 00:00:00`.
- `ReadTrackModeAsync(cuePath)` — scans `TRACK ` lines for a `/` and returns the mode token after the last space; default MODE2/2352.
- `RewriteCueAsync(cuePath, mode)` — rewrites the whole auto-cue with a new mode.
- `GetAlternateMode(mode)` — MODE2 ↔ MODE1 swap.
- Auto-cue outputs map to `Game.chd` (not `Game.autocue.chd`), and a failed auto-cue conversion is retried once with the alternate track mode (`MainWindow.axaml.cs:1579–1627`).

---

## 8.5 IsoSectorValidator

`internal static class IsoSectorValidator` (`IsoSectorValidator.cs:14`)

- `StandardSectorSizes = [2352, 2048, 2336, 2324, 2448, 2368]` — raw CD, DVD/data, Mode 2 XA, Mode 2 Form 1, and the two subchannel-bearing layouts Alcohol images use (2352 + 96, 2352 + 16).
- `GetSectorSizeWarning(path)` — `null` for `.cue`/`.gdi`/`.toc` descriptors and for missing/unreadable files; otherwise warns when the size isn't divisible by any standard size. Used as an early warning (conversion still proceeds; the hard check happens after chdman fails).

---

## 8.6 Mp3ToWavDecoder & IMp3Decoder

`internal sealed class Mp3ToWavDecoder : IMp3Decoder` (`Mp3ToWavDecoder.cs:16`)

- `DecodeAsync(mp3Path, wavPath, onLog?, token)` — decodes an MP3 to a 16-bit PCM WAV; throws when undecodable.
- **Primary path**: NAudio Media Foundation (`MediaFoundationReader`), serialized under a static `Lock` because `MediaFoundationApi.Startup/Shutdown` are not thread-safe.
- **Fallback path**: `Mp3FileReader` (ACM codec) for Windows N / Server Core without Media Foundation; on Linux/macOS, ffmpeg from `PATH`.
- `NormalizeForChdman` — resamples to exactly **44 100 Hz** (`WdlResamplingSampleProvider`) and converts mono → stereo (`MonoToStereoSampleProvider`); `WaveFileWriter.CreateWaveFile16` forces 16-bit PCM (some MF codecs emit IEEE float, which chdman can't read).
- `ConvertToChdmanWavAsync(inputPath, wavPath, token)` — shared ffmpeg conversion to 44 100 Hz stereo 16-bit PCM; used for MP3 decoding on Linux/macOS and by `WavAudioNormalizer`.
- Both decoders failing → `InvalidDataException` (with the MF exception as inner).

---

## 8.7 RetryingFileOperations

`internal static class RetryingFileOperations` (`RetryingFileOperations.cs:10`)

File operations that survive transient locks (antivirus, indexer, explorer):

- `MaxDeleteAttempts = 10`; backoff `[500, 1000, 2000, 4000, 6000, 8000, 8000, ...]` ms — ≈ 45 s total.
- `TryDeleteAsync(path, token, onRetry?, backoffMsProvider?)`:
  - `FileNotFoundException`/`DirectoryNotFoundException` → `true` (already gone).
  - `IOException` → retry with backoff; `false` after the last attempt.
  - `UnauthorizedAccessException` → clears the **ReadOnly attribute once**, retries, then fails.
- `TryMoveAsync(source, dest, token, onRetry?, backoffMsProvider?)`:
  - `FileNotFoundException` → `true` (source already gone — nothing to move).
  - `IOException` (including `DirectoryNotFoundException`) → retry with backoff; `false` after the last attempt. A failed move is **never** reported as success — the source file still exists.
  - `UnauthorizedAccessException` → fail fast (ACL problems won't resolve).
- Used by: `TryDeleteFileAsync`/`TryDeleteDirectoryAsync`, `MoveVerifiedFileAsync`, `ExtractChdTracksToDirectory`, the ASCII-output move in `ConvertToChdAsync`, and destination-deletion before moves.

---

## 8.8 FileExtensions

`internal static class FileExtensions` (`FileExtensions.cs:11`)

All constants are lowercase; every lookup is case-insensitive (`StringComparer.OrdinalIgnoreCase`).

| Constant | Value | Constant | Value |
|----------|-------|----------|-------|
| `Cue` | `.cue` | `Zip` | `.zip` |
| `Iso` | `.iso` | `SevenZip` | `.7z` |
| `Img` | `.img` | `Rar` | `.rar` |
| `Gdi` | `.gdi` | `Cso` | `.cso` |
| `Toc` | `.toc` | `Pbp` | `.pbp` |
| `Raw` | `.raw` | `Isz` | `.isz` |
| `Ccd` | `.ccd` | `Bin` | `.bin` |
| `Mds` | `.mds` | `Sub` | `.sub` |
| `Ecm` | `.ecm` | `Chd` | `.chd` |
| `SplitFirstNumbered` | `.001` | `SplitFirstAlcohol` | `.i00` |

Sets (with `...Set` case-insensitive twins):

- `AllSupportedInputExtensionsForConversion` = `[.cue, .iso, .img, .gdi, .toc, .raw, .ccd, .bin, .mds, .ecm, .isz, .001, .i00, .zip, .7z, .rar, .cso, .pbp]`
- `ArchiveExtensions` = `[.zip, .7z, .rar]`
- `PrimaryTargetExtensions` (extraction targets from archives) = `[.cue, .iso, .img, .gdi, .toc, .raw, .ccd, .mds, .isz]`

Notes:

- `.sub` is a sidecar format and `.chd` is an output, so neither is an input. `.bin` **is** a standalone input now — a bare `.bin` gets a generated cue — but `InputFileFilter` drops it from the batch when a sibling descriptor already covers it.
- Only the **first** volume of a split set is registered (`.001`, `.i00`); later parts are found from it, so a set is offered once rather than once per piece.
- A `.mdf` is deliberately absent: the `.mds` descriptor drives Alcohol conversion, so an orphaned `.mdf` is skipped.
- The `.cdt` sibling of CCD sets is referenced literally in `MainWindow.axaml.cs` (no constant).

> **An extension missing from `AllSupportedInputExtensionsForConversion` is invisible.** This set gates the folder scan, so content-based handling for an unregistered extension can never run. `.isz` demonstrated the failure mode: the "genuinely compressed ISZ is not supported" message existed but was unreachable for actual `.isz` files, because they were never offered in the first place.

---

## 8.9 Content Identification

### DiscImageSignature & DiscImageKind (`DiscImageSignature.cs`, `DiscImageKind.cs`)

`internal static class DiscImageSignature` — identifies what a file actually is from its leading bytes, regardless of its name.

- `Detect(path)` → `DiscImageKind`: `Unknown`, `RawCd`, `AlcoholDescriptor`, `Rar`, `Zip`, `SevenZip`, `Isz`, `Ecm`, `Cso`, `Pbp`, `Chd`.
- `IsArchive(kind)` — true for `Rar`/`Zip`/`SevenZip`, used to tell a real archive from a disc image wearing an archive extension.
- `Describe(kind)` — a human phrase ("a raw CD disc image", "a ZIP archive") used in log messages when the content contradicts the name.

### RawCdImageDetector (`RawCdImageDetector.cs`)

Recognises raw 2352-byte CD sectors and stages a cue for them.

- `RawSectorSize = 2352`. The 12-byte sync mark (`00` + ten `FF` + `00`) and the mode byte at offset 15 are private details.
- `IsCandidateExtension(extension)` — whether an extension is one raw CD dumps get mislabelled with (`.iso`, `.img`, `.bin`).
- `DetectTrackMode(path)` — checks the sync mark, reads the mode byte, and confirms the file is a whole number of 2352-byte sectors; returns `MODE1/2352`, `MODE2/2352` or `null` (a cooked 2048-byte image, a DVD image, or an unknown layout).
- `TryWriteCueAsync(imagePath, trackMode, workDir, token)` — writes a cue in `workDir` that references the image **in place** via a relative path, returning `null` when the image cannot be reached relatively (different volume). BOM-free UTF-8, as always.

### RecoveredImageClassifier (`RecoveredImageClassifier.cs`)

Decides how an image recovered into a temp directory (rejoined split set, decoded ECM, decompressed ISZ, extracted archive) reaches chdman. These images can wear any sector layout and usually have no descriptor, so the size and, where possible, the sector header decide:

- Raw 2352-byte CD sectors are sniffed by `RawCdImageDetector` and get a generated single-track cue (`MODE1/2352`/`MODE2/2352`).
- A whole number of 2048-byte sectors converts as a DVD image.
- `Mode2XaSectorSize = 2336` and `Mode2Form1SectorSize = 2324` cover Mode 2 images whose sectors carry no header to sniff; a `MODE2/2336`/`MODE2/2324` cue describes them, and chdman accepts and round-trips both losslessly.
- `MdsDisc.RawPlusSubchannelSize` (2448) and `RawPlusShortSubchannelSize` (2368) rips are stripped to plain 2352 with `MdsInputPreparer.StripSubchannelAsync` — the same stripper the `.mds` path uses — then sniffed and cued.
- Anything else returns a skip result carrying the caller's "probably damaged" reason.

The checks run in that order, so when a size fits several layouts at once (a 2336-byte image is 2048-aligned every 64 sectors, for example) the 2048 DVD interpretation wins, matching the order the app has always used.

### SplitImageJoiner (`MDSSharp`)

- `TryGetVolumeSet(firstVolumePath)` — finds a numbered volume set (`.001`/`.002`…, `.i00`/`.i01`…) in order, or `null`.
- `GetTotalBytes(set)` / `JoinAsync(set, destination, token)` — concatenates the parts into one image and returns the byte count, so the caller can check it against a sector boundary.

### RarVolumeSet (`RarVolumeSet.cs`)

Locates the volumes of a multi-part RAR. SharpCompress can only decode a set when it is opened by path through the **first** volume, so any later part the batch offers has to be redirected before extraction.

- `TryGetPartInfo(path, out setBaseName, out partNumber)` — recognises `name.partNN.rar` (case-insensitive, any zero-padding); rejects other names.
- `IsLaterPart(path)` — true for a `partNN` volume with N > 1.
- `FindFirstVolume(path)` — the first (`part1`/`part01`) volume beside a later part, `null` when it is missing, or the input itself for a single archive, a `.001` set or an old-style `.rar`.
- `GetVolumePaths(path)` — every volume in order for the copy-to-temp fallback: `partNN.rar` sets, `.001`/`.002`… sets (whose pieces may be renamed volumes or plain byte-splits) and old-style `name.rar` + `name.rNN` sets.
- `GetTotalBytes(path)` / `GetFirstVolumeName(path)` — summed volume size for the disk-space check, and the first-volume file name for log messages, mirroring the observed zero-padding.

### TrackBinCueBuilder (`TrackBinCueBuilder.cs`)

- `TryGetTrackSet(binFiles)` — recognises a `(Track 1)`, `(Track 2)`, … bin set and orders it.
- `WriteCueAsync(set, dataTrackMode, token)` — writes a multi-FILE cue so a split-track disc keeps its CDDA instead of converting as a single data track.

> **Pregaps cannot be recovered from file names.** Each track is declared at the start of its own file, so an audio track whose pregap lived at the end of the previous track can start up to two seconds early. Nothing is lost, and the log states the assumption.

### InputFileFilter (`InputFileFilter.cs`)

- `RemoveCompanionDataFilesAsync(paths, onLog, token)` — drops a raw `.bin`/`.img`/`.iso`/`.raw` when a descriptor in the **same directory** covers it, matched by base name and then by the descriptor's text. Applied at the folder scan, at batch start, and in the archive loop, so a cue/bin or CloneCD set converts once through its descriptor instead of once per file with both attempts aimed at the same output name.
- `RemoveCloneCdDescriptorsCoveredByCues(files, onLog)` — applied by the method above: when `Game.cue` and `Game.ccd` sit in the same directory, the `.ccd` is dropped because both describe one disc and target `Game.chd`. The cue wins because it is the descriptor chdman reads natively and it states each track mode instead of leaving it to be inferred.
- `RemoveRarVolumeParts(paths, onLog)` — drops every `.partNN.rar` volume except the first of its set, keeping the lowest-numbered one when the first is missing so extraction still reports the incomplete set. Applied at the folder scan and at batch start, so a multi-part RAR is decoded once from its first volume rather than once per volume.
- `ResolveOutputCollisions(files, outputPathSelector)` — groups inputs that would all be written to the same output `.chd` and keeps only the **first non-archive input** of each colliding group (or the first input when every member is an archive). Returns the kept inputs plus one `SkippedDuplicate(SkippedFile, KeptFile, OutputPath)` per dropped input so the caller can log the resolution. Converting both would only overwrite one product with the other, so the redundant conversion — and, for archives, the redundant extraction — is skipped up front.

---

## 8.10 ISZ Support (`ISZSharp`)

Decompresses UltraISO `.isz` images. Lives in the standalone `ISZSharp` library (multi-targeted `net8.0;net9.0;net10.0;net11.0`, MIT-licensed, packable, with a README and icon like the other libraries) and is written against EZB Systems' ISZ File Format Specification 1.00 plus the real-file behaviours libMirage's ISZ filter and isz-tool agree on.

| Type | Role |
|------|------|
| `IszHeader` | The packed header, every field read at its documented offset: 48 bytes per the specification, 64 when UltraISO's checksum fields are present (`UncompressedCrc`, `DataSize`, `StoredCrc`, exposed as nullables). `ImageSizeBytes` (= `TotalSectors × SectorSize`, computed in 64-bit so dual-layer DVDs don't overflow), `IsEncrypted`, `IsSegmented`, `HasChecksums`, `EncryptionDescription`, `Summary`, and `GetUnusableReason()` which refuses encryption, a header version other than 1, a later segment opened in place of the first, a zero-sector header, an implausible chunk size, and a chunk table with no chunks or an unreadable pointer width. A missing chunk table is **valid** — the data is one raw run. |
| `IszChunkType` | The four storage kinds: `Zero`, `Stored`, `ZLib`, `BZip2` (spec names `ADI_ZERO`, `ADI_DATA`, `ADI_ZLIB`, `ADI_BZ2`). |
| `IszSegment` | One segment-table entry: size, chunk count, first chunk number, chunk offset, left-over bytes. `IsTerminator` marks the zero-size entry that ends the table. |
| `IszDecoder` | `TryReadHeaderAsync`, `GetDecodedFileName`, `GetSegmentPath`, `ReadChunkEntry` and `DecodeAsync`. |
| `IszDecodeResult` | `Success`, `OutputPath`, `SectorSize`, `FailureReason`. |

Behaviour worth knowing:

- A chunk table entry is a little-endian integer `PointerLength` bytes wide whose **top two bits are the storage kind**; the rest is the stored length. `ReadChunkEntry` is exposed for testing precisely because that bit-packing is easy to get subtly wrong.
- **Both tables are obfuscated.** The segment and chunk tables are XORed with `B6 8C A5 DE` (the complement of `IsZ!`, cycling), which the published specification never mentions but every independent reader undoes. Both are de-obfuscated on read.
- **Bzip2 chunks lack their header.** A bzip2 chunk is stored with the three-byte `BZh` stream header cleared; the decoder writes it back before decompressing, exactly as the reference readers do.
- Segment naming follows the first segment's own scheme: the spec's `game.isz`/`game.i01`/`game.i(n-1)`, or the `.part01.isz` and `.part001.isz` forms.
- Multi-segment images are read as one logical stream over a region per file, so a chunk straddling a boundary needs no special case. `left_size` is read but not used to drive reading — it would only be a redundant cross-check.
- A zero chunk stores no data; its entry may record the uncompressed length (as UltraISO does) or zero, and the decoder produces a whole chunk (or the correct partial final chunk) either way without consuming data bytes.
- The 64-byte header's CRC32 of the restored image is validated while writing; a mismatch deletes the output and fails, like a size shortfall. The spec caps a stored chunk at the chunk size, so a larger one is treated as a damaged table rather than read into a bigger buffer.
- A failed or cancelled decode deletes its partial output, so a short image never reaches the converter.

---

## 8.11 ECM Support (`Utilities/Ecm/`)

Decodes ECM (Error Code Modeler) files in-process — no external tool.

| Type | Role |
|------|------|
| `CdSectorEccEdc` | Regenerates a raw sector's error detection and correction fields: `ComputeEdc`, `WriteSyncAndMode`, `GenerateMode1`, `GenerateMode2Form1`, `GenerateMode2Form2`. `SectorSize = 2352`, `Mode2DataSize = 2336`. |
| `EcmImageDecoder` | `Signature` (`"ECM\0"`), `GetDecodedFileName`, `DecodeAsync`. Parses the block stream and writes the restored image. |
| `EcmDecodeResult` | `Success`, `OutputPath`, `BytesWritten`, `FailureReason`. |

The format: after the 4-byte signature comes a sequence of blocks, each introduced by a variable-length number whose low two bits give the kind — literal bytes, Mode 1, Mode 2 Form 1, Mode 2 Form 2 — and whose remaining bits give the count. A 4-byte checksum of the whole restored image closes the file.

- **Mode 1 parity covers the sector address; Mode 2 Form 1 parity does not** — Form 1 parity is computed with the address zeroed so it stays valid when the sector is read without its header, which is what lets ECM store Mode 2 sectors as 2336 bytes and emit the 16-byte sync and header as a literal run. Swapping those two behaviours yields an image that reads fine and never matches a known-good dump.
- The variable-length count is 5 bits plus 7 per continuation byte. A fifth continuation byte would shift by 33, which in C# wraps to 1 and would silently corrupt the count, so it is rejected as corrupt.
- The trailing checksum is **always** validated — it is the only end-to-end check that the regenerated parity and the recovered data are right.
- Decoding runs as one blocking job off the UI thread (`Task.Run`), because the format is a byte-at-a-time state machine over the whole image.

> **Why this is safe to hand-write.** Getting Reed-Solomon parity subtly wrong produces data that reads correctly while the image's hash never matches a known-good dump — which is why an earlier version drove Neill Corlett's external UNECM binary instead. The decoder is now verified byte for byte against that tool using a committed fixture the tool itself produced; see [Testing](11-testing.md).

---

## 8.12 Alcohol 120% Support (`MDSSharp`)

Lives in the standalone `MDSSharp` library (multi-targeted `net8.0;net9.0;net10.0;net11.0`, MIT-licensed, packable) together with `SplitImageJoiner`.

| Type | Role |
|------|------|
| `MdsParser` | Parses the `.mds` descriptor: signature, medium type, session table, track table, per-track extra blocks (pregap/length) and footer blocks (data file names, single-byte or UTF-16); resolves the data files from the declared names, then falls back to name matching (exact base name, unique decorated name like `Game (USA).mdf` beside `Game.mds` — Unicode composition ignored, alphanumeric continuations rejected — the lone `.mdf` in the folder, then an unambiguous exact-name match one folder down; split `.i00` first volumes are located the same way); rejects descriptors whose session count is implausible. Version 2 descriptors (Daemon Tools MDS v2 / MDX) are detected from the header before the v1 size cap and decrypted by `MdxCrypto`. |
| `MdsDisc` | The parsed model. `MediumType` (`Cd`/`CdR`/`CdRw`/`Dvd`/`DvdMinusR`/`Unknown`), `DataFilePaths`, `HasEncryptedTrackData`, `HasCompressedTrackData`, `IsMdxContainer`, `RawSectorSize = 2352`, `RawPlusSubchannelSize = 2448`, `RawPlusShortSubchannelSize = 2368`, `Mode2XaSectorSize = 2336`, `CookedSectorSize = 2048`; `SectorSize` (first track), `IsDvdImage`, `IsCookedCd`, `IsPlainRawCd` (every track), `NeedsSubchannelStrip` (any track), `AllTracksDescribable`, `HasPregapInfo`. |
| `MdsTrack` | One track: number, mode (low nibble, folded by 8), **stored sector size** (per track; Alcohol can mix them), start LBA, `PregapSectors`/`LengthSectors` from the extra block, subchannel mode, ADR/CTL, and `CueTrackType` (`null` when the mode or stored size cannot be expressed in a cue). |
| `MdsInputPreparer` | `PrepareAsync` → `Result(CuePath, DvdImagePath, FailureReason)`, plus `StripSubchannelAsync`, `WriteCueAsync(disc, workDir, reference, token, pregapsInFile, index00Tracks)` and `FormatMsf`. Subchannel stripping and pregap rebuilding follow each track's own sector size, so a 2448-byte data track beside 2352-byte audio is handled correctly. |
| `MdsV2DataDecoder` | Decodes MDS v2 / MDX track data: per-footer fragments with the footer's `track_data_length` (not the extra block's logical length), the zlib compression table (stored / RLE / deflate), AES-256-LRW decryption, and streaming output so a large track is never held in memory whole. |
| `MdxCrypto` | Decrypts the v2 descriptor (AES-256-CBC with the salt-derived key, then zlib) and the optional track-data encryption header (AES-256-LRW with the supplied password or the password-less TAGES derivation); reads only the header/descriptor regions so a multi-gigabyte MDX is never loaded whole. |

Behaviour worth knowing:

- The medium type decides DVD passthrough; a CD descriptor with 2048-byte sectors is a cooked data disc and gets a `MODE1/2048` cue instead.
- Track modes follow libmirage's reverse engineering: only the low nibble selects the mode (values 8–15 fold down by 8), so `0xA9` is audio, `0xAA`/`0xE2` Mode 1, and `0xEC`/`0xE3` the Mode 2 family.
- When the descriptor's track lengths add up to the data file without the recorded pregaps, the pregaps are rebuilt as zeros into a `.pregap.bin` (stripping subchannel in the same pass) so `INDEX 00` points at real sectors; pregaps that are already present are referenced in place. MDS v2 resolves this per track from the footer's stored length, so an image that keeps one track's pregap and omits another's is rebuilt selectively and still gets every `INDEX 00` right; a pregap before LBA 0 (the first track's) is never materialized.
- Descriptors that name several data files are joined in order before anything else happens.
- **MDS v2 / MDX**: the descriptor is AES-256-CBC decrypted and zlib-inflated; compressed track data is inflated through a per-footer compression table and encrypted track data is decrypted with AES-256-LRW. Each footer's `track_data_length` (sectors actually stored) is used for decoding and is summed into `MdsTrack.StoredDataSectors`, so a pregap kept in the data file is preserved and the pregap layout can be resolved per track (`length` = pregap missing, `length + pregap` = pregap stored, per libMirage). A track split over several files decodes every footer in order (only the first fragment starts at the track's start offset), a footer count of zero still reads footer 0 like mdsx, and a later fragment that names no file is reported instead of re-reading the first file. A `.mdx` container is read through a stream, so a multi-gigabyte file never loads into memory.

The three shapes it handles, and the reasoning, are in [Conversion Pipeline §5.7](05-conversion-pipeline.md#57-recovered-image-formats).

The `.mds` layout is not published; it was recovered by inspection and is documented here so the parser can be re-derived: signature `MEDIA DESCRIPTOR` at `0x00`; `u16` session count at `0x14`; `u32` session-block offset at `0x50`; session blocks are 24 bytes with the track count at `+0x0A` and a `u32` track-block offset at `+0x14`; track blocks are 80 bytes with the mode at `+0x00`, POINT at `+0x04`, a `u16` sector size at `+0x10` and a `u32` start LBA at `+0x24`. Mode bytes: `0xA9` audio, `0xAA` Mode 1, `0xEC` Mode 2, `0xE2` Mode 2 Form 1, `0xE3` Mode 2 Form 2. A POINT outside 1–99 is lead-in or lead-out.

Version 2 widens the blocks (32-byte session blocks, 80-byte track blocks whose mode byte uses its low three bits as the sector type, 32-byte footer blocks with UTF-16 names); the v2 descriptor lives behind a 512-byte encryption header and its own `MEDIA DESCRIPTOR` header, and the footer's `track_data_length` (u64 at `+0x10`), `blocks_in_compression_group` (`+0x0C`), `compression_table_offset` (`+0x18`) and flags byte (`+0x04`) drive the data decoder. The layout and algorithms follow libMirage's `image-mdx` parser and the MIT-licensed mdsx project, and are validated byte-for-byte against the mdsx test images (`Fixtures/MdsV2`).

---

## 8.13 CHD Helpers

Three UI-free helpers wrap the CHDSharp APIs the app uses outside the encoder service.

### ChdSharpProgressLogger (`Utilities/ChdSharpProgressLogger.cs`)

Throttles long-running built-in CHDSharp operations to one log line per 10%:

- `ReportHunk(HunkProgress)` — used as `ChdEncodeOptions.HunkCompleted`; keeps a running stored/raw byte total so each line shows the cumulative compression ratio (`CHDSHARP: Compressing, 40% complete... (ratio=45.2%)`).
- `ReportBytes(processed, total)` and `IProgress<ChdProgress>.Report` — used by verification, extraction and checksum hashing (`CHDSHARP: Verifying, 40% complete... (12,345,678 / 30,000,000 bytes)`).

The 10%-step rule matches `EcmImageDecoder`, so a CD-sized image produces about ten lines instead of tens of thousands.

### ChdChecksumReport (`Utilities/ChdChecksumReport.cs`)

`Write(chdPath, progress, token)` and `Write(chdPath, parentPath, progress, token)` compute `SHA-1 | SHA-256 | CRC-32 | XXH3-64` over the decompressed content with `Chd.ComputeHashes` and write `<name>.checksums.txt` next to the CHD. The parent overload resolves a differential child. Non-CD images get the whole-image hashes from a `perTrack: false` pass; CD/GD-ROM images get one block per track from a `perTrack: true` pass plus the whole-image hashes from a second `perTrack: false` pass, so the report's top hashes always describe the decompressed image (the CHD header's combined SHA-1 is not a content hash).

### ChdInfoReport (`Utilities/ChdInfoReport.cs`)

`Build(chdPath, parentPath = null)` produces the Explorer's Image Info text: header fields (`Chd.ReadHeader`), unit count, header/map/metadata offsets, raw and combined SHA-1, image type and image flags (CD/GD-ROM/DVD/HDD, A/V laserdisc only when `AVAV`/`AVLD` metadata is present, otherwise Raw; differential child, legacy little-endian CDDA), raw header flag decoding, codec list, metadata tags with short text previews, decoded ATA IDENTIFY (`IDNT`) model/serial/firmware/geometry/LBA fields and bounded hex previews for `KEY` and PCMCIA `CIS` metadata, decoded laserdisc `AVAV` parameters (FPS, resolution, interlacing, channels, sample rate) and `AVLD` VBI records (record count, frame range, white flag and code counts, sample records), the track table (start frame, LBA/MSF via `ChdTrackAddressing`, pregap/postgap, padding), the per-codec hunk distribution with stored bytes from `ChdFile.GetHunkInfo` (capped at the first 1,000,000 hunks), and the detected platform/title/serial from `DiscDetector`. It never throws - an unreadable header or failed open is described in the text.

### ChdQuickInfo (`Utilities/ChdQuickInfo.cs`)

`Describe(path)` reads the CHD header (`Chd.ReadHeader`), classifies CD/GD-ROM/DVD/HDD through CHDSharp's opened image, and distinguishes A/V (laserdisc) from Raw by the presence of `AVAV`/`AVLD` metadata, returning `Type`, a compact `Details` line and a multi-line `ToolTip` with version, hunk/logical sizes, codecs and parent linkage. Child CHDs are marked `Child (...)` with parent hashes and `parent required` without opening the parent. `FileItem.ApplyQuickInfo` populates the file-list columns.

### ChdTrackAddressing (`Utilities/ChdTrackAddressing.cs`)

Track/LBA/MSF helpers shared by Image Info and the inspection service: `GetBaseFrame`, `GetMaxLba`, `GetTrackStartLba`, `FormatMsf`/`TryFormatMsf`, `TryParseMsf` and `ValidateLba` (CD/GD-ROM track table and image-bounds checks) built on CHDSharp's `CdRomAddress`.

### ChdCompressionPresets (`Utilities/ChdCompressionPresets.cs`)

Maps `ChdCompressionPreset` values to CHDSharp codec tags and chdman `-c` arguments. `IsSupported` rejects uncompressed laserdisc output (AVHuff is required); CD output supports `none`. `GetCodecTags` returns `null` for the command defaults and filters `Auto` presets whose codecs do not match the command's CD/raw media type; `DetectPlatformAsync` runs `PlatformDetector.Detect` off the UI thread.

### ChdPlatformMapping (`Utilities/ChdPlatformMapping.cs`)

Maps CHDSharp's `DiscPlatform` to the Explorer's `ConsoleType` (`TryDetect`, `ToConsoleType`) and formats the detected platform/title/serial for Image Info (`Describe`). Generic CDs map to `GenericIsoRaw2352`, DVDs to `GenericIso9660`, and unknown platforms return `null`.

### ArchiveProgressLogger (`Utilities/ArchiveProgressLogger.cs`)

`IProgress<ArchiveProgress>` implementation that logs archive extraction at ten-percent steps. It reports bytes for ZIP extraction (or entry counts when byte totals are unavailable) and is used by `ArchiveService.ExtractArchiveAsync`.

### ConversionReport (`Utilities/ConversionReport.cs`)

Measures and reports what a conversion batch did:

- `GetSourceBytesAsync(files, token)` adds each input and the data files its cue/gdi/toc/ccd/mds descriptor references, expanding split-image volumes, and sums the distinct paths. `GetSourceBytesByInputAsync(files, token)` returns the same measurement per input, which lets the batch add only successful inputs while **Delete originals** is removing sources. Descriptor parse failures are ignored; the descriptor's own length still counts.
- `FormatSavings(sourceBytes, outputBytes)` returns `saved 1.5 GB (29.2%)`, `500 MB larger (5.1%)` or `no change` for the batch summary.
- `WriteFailureReportAsync(outputFolder, inputFolder, failedFiles, token)` writes `failed-conversions.txt` with the timestamp, application version, source/output folders and one `FailedConversion(File, Reason)` per failed input (the path followed by the last error/warning line logged for it); it returns the report path, or `null` when there are no failures or the file cannot be written. `DeleteFailureReport(outputFolder)` removes the previous batch's report so a clean run does not leave a stale list.

### SelectedInputMover (`Utilities/SelectedInputMover.cs`)

Moves the conversion inputs marked `Failed` into a `Failed` folder inside the source folder (the Convert tab's **Move Failed** button):

- A descriptor input takes its referenced data files with it (cue/gdi/toc through `GameFileParser`, ccd via `CcdConverter` plus `.cdt`, mds via `MdsParser`); a bare `.mdf`/`.mdx` takes its `.mds`, and a bare `.img`/`.sub` takes its `.ccd`.
- Split images (`SplitImageJoiner.TryGetVolumeSet`) and multi-part archives (`RarVolumeSet.GetVolumePaths`) are expanded so every volume moves with the set.
- A single image moves directly into the chosen folder; a descriptor set moves into a subfolder named after the input (unique ` (2)`, ` (3)`, ... on collision) so cue/bin and mds/mdf pairs stay together. Relative subfolders referenced by a descriptor are preserved under that set folder; a descriptor that references a file outside its own folder is left in place and reported, and a set already inside the destination is not renamed.
- Companions move first and the primary input last. If any move fails or is cancelled, the files already moved are put back, so a descriptor never loses its data files; a locked source reports which file blocked the set.
- Descriptor inputs are processed before raw data inputs, and a data file that was already moved as part of an earlier set is reported as moved with it. This keeps a cue together with a track bin in a subfolder when both are listed as failed inputs, a layout the batch filter does not collapse because it compares files in the same folder only.
- `GetUploadSetEntriesAsync` returns the same set with forward-slash ZIP entry names relative to the descriptor folder, so a diagnostic sample keeps `tracks/01.bin` instead of flattening it.
- `MoveSelectedResult` reports the primary inputs that moved and those that failed; the caller removes the moved rows from the conversion list.

---

## 8.14 Models

### FileItem (`Models/FileItem.cs`)

Bindable row for the file list DataGrids: `FileName` (relative path when searching subfolders), `FullPath`, `FileSize` (long), `IsSelected` (INotifyPropertyChanged), and `Status` (the batch outcome shown in the conversion list: `Pending`, `Converting`, `OK`, `Failed` or `Skipped`). `ChdType`, `ChdDetails` and `ChdToolTip` hold the header-only CHD quick info shown in the CHD Info column. `DisplaySize` formats bytes with binary units `B/KB/MB/GB/TB` (`{size:0.##} {suffix}`).

### PbpExtractionResult (`Models/PbpExtractionResult.cs`)

`Success`, `CueFilePaths` (list), `OutputFolder`, `ErrorCode` (`PbpError?` - distinguishes "not a PlayStation disc image" from real failures), `Error` (human-readable failure description preserved from PBPSharp).

### ChdMetadataEntryItem and ChdMetadataSnapshot (`Models/ChdMetadataEntryItem.cs`, `Models/ChdMetadataSnapshot.cs`)

`ChdMetadataEntryItem` is one metadata row in the metadata editor: `Tag`, `Index` (occurrence index among entries with the same tag), `Data`, `IsText`, `Checksummed`, `Length`, `Preview` (single-line text or hex preview), and `GetEditableText()` (ASCII text without trailing NULs). `ChdMetadataSnapshot` carries `Version`, `CanEdit` (V3+) and the ordered `Entries` list returned by `ChdMetadataService.Load`.

### Blank HD models (`Models/BlankHdGeometryMode.cs`, `Models/BlankHdCreateRequest.cs`, `Models/BlankHdCreateResult.cs`)

`BlankHdGeometryMode` (`Size`, `Chs`, `Template`) selects how the blank disk geometry is derived. `BlankHdCreateRequest` carries the output path, geometry fields, sector/hunk sizes, optional template ID, optional 512-byte IDENT data and compression preset. `BlankHdCreateResult` reports the resolved logical size, CHS geometry, sector/hunk sizes and codec names.

### Extraction format models (`Models/ChdExtractionFormat.cs`, `Models/ChdExtractionLayout.cs`, `Models/ChdCueStyle.cs`)

`ChdExtractionFormat` is the UI selection: `Auto`, `Cd`, `CdSplit`, `Toc`, `Dvd`, `Gdi`, `Hd`, `Avi`. `ChdExtractionLayout` is the concrete CD/GD-ROM layout: `SingleCd`, `SplitCd`, `GdRomCue`, `Gdi`, `Toc`; `ChdExtractionService.ResolveLayout` maps between them. `ChdCueStyle` selects the generated CUE sheet style (`Chdman`, `Redump`, `RedumpCatalog`); `ChdCueStyleInfo` provides the UI display list.
