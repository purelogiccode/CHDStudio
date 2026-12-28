---
title: Testing
nav_order: 12
---

# 11. Testing

The solution contains a single test project, `CHDStudio.Tests` (xUnit, `net11.0-windows`), with **1,746 tests**: 1,717 unit tests plus 29 integration tests that need a local sample folder (see §11.5), plus the shared `FakeHttpMessageHandler` and `IszImageBuilder` helpers. The unit suite includes 47 headless Avalonia UI tests and 5 diagnostic sample upload tests.

> **Expected result on a machine without the local sample folders:** the 1,717 unit tests pass and the 29 integration tests early-return (reported as passed) because their sample folders are absent. CI excludes them with `--filter "Category!=Integration"`.

## 11.1 Running the Tests

```bash
dotnet test CSharp_CHDStudio.sln -c Release
# or, faster, without rebuilding:
dotnet test CHDStudio.Tests/CHDStudio.Tests.csproj --no-build
```

Requirements: the tests are run on Windows (the app project is `net11.0-windows`). Some tests need the app's output directory to contain `chdman.exe` (it is copied by the build).

## 11.2 How Tests Are Structured

- Plain xUnit `[Fact]` / `[Theory]` + `[InlineData]`.
- Filesystem-dependent tests create a GUID temp directory per test class (`Path.GetTempPath() + $"{ClassName}_{Guid:N}"`) and clean it up in `Dispose`.
- HTTP-dependent tests inject an `HttpClient` backed by `FakeHttpMessageHandler` (the only shared helper): a `Func<HttpRequestMessage, HttpResponseMessage>` or a convenience `(HttpStatusCode, string content, string contentType)` constructor, plus a static `WithAsyncHandler` helper.
- Internals are tested because the Avalonia project (`CHDStudio.csproj`) grants `InternalsVisibleTo("CHDStudio.Tests")`.
- **Integration tests** are tagged `[Trait("Category", "Integration")]` and read real sample files from fixed absolute directories (`D:\Emulators\...`). They **early-return when the samples are absent**, so on machines without the sample folders they are effectively skipped (reported as passed) — see [§11.5](#115-integration-sample-folders).
- **Headless UI tests** (`MainWindowUiTests` and `AppOptionsUiTests`) run the real compiled XAML through `Avalonia.Headless`. `UiTestApplication` builds the actual `App` with `UseHeadless`, and `UiTestSession` dispatches every test body onto one headless UI thread; the tests are in the `Avalonia UI` collection with parallelization disabled. They assert the donation banner states and dismiss button, donation email validation/keyboard paths, wrapped failure-action buttons and tooltips, button enablement, Select Failed, an end-to-end Move Failed set move, the About donation link, and that saved operation options are applied to and captured from every tab. The project stays on xUnit 2.9.3, so it uses `Avalonia.Headless` with a small dispatcher helper rather than the xUnit v3-only `Avalonia.Headless.XUnit` adapter.
- **Committed fixtures** live in `CHDStudio.Tests/Fixtures/` and are copied to the output directory by the csproj. There are four groups: `ecm-sample.ecm`, so the ECM decoder can be verified against the reference implementation's own output without that tool being installed; `rar-multipart/set.part1.rar`…`set.part5.rar`, a real WinRAR store-mode volume set holding a known 3500-byte payload, so multi-volume RAR extraction can be tested without WinRAR at test time; `MdsV2/` (the MIT-licensed mdsx test images: plain, compressed, single-file `.mdx`, and password-encrypted), so the v2/MDX decryption pipeline is pinned to real files; and `laserdisc-small.avi`, a 4-frame YUY2 + PCM AVI written with CHDSharp's own test writer, so the `createld` path is exercised without needing a real laserdisc dump.
- **Format fixtures are built in code** rather than committed where the format allows it: `IszImageBuilder` writes ISZ files the way real UltraISO files are laid out (spec-conformant headers, obfuscated tables, stripped bzip2 headers, optional UltraISO checksums), and `MdsTests`/`RawCdImageDetectorTests`/`SplitImageJoinerTests` synthesise their descriptors and sector data. This keeps the repository free of disc-sized binaries.

## 11.3 Coverage by File

### Application-level tests

| File | Focus |
|------|-------|
| `AppConfigTests.cs` | Arm64 detection, chdman/7za exe names, API URLs/keys, app name, interval/timeout constants |
| `AppOptionsStoreTests.cs` | Options round trip, default path, defaults on missing/invalid files |
| `AppOptionsUiTests.cs` | Headless Avalonia UI: saved options applied to every tab, current controls captured for saving |
| `AppHttpClientTests.cs` | Singleton behavior, Accept header, TLS 1.2+1.3, dispose semantics, thread safety |
| `ArchiveServiceTests.cs` | ZIP extraction (real ZIPs built in-test), ZIP extraction progress reporting, corrupt/unsupported/missing archives, bin-only archives → auto-cue, `ExtractCsoAsync` failure/cancellation, 7za fallback matrix (including a missing bundled tool with extraction-bundle guidance), real multi-part RAR extraction from the first **and** a later volume, missing-volume / missing-first-volume classification, renamed `.001` RAR sets, SharpCompress decoder-crash rethrow, multi-part RAR / network detection, disk-full errors |
| `BinCueGeneratorTests.cs` | Auto-cue marker, cue content, mode alternation, read/rewrite |
| `BugReportApiSinkTests.cs` | Sink forwards Warning/Error/Fatal, ignores Debug/Info, passes exceptions, and suppresses repeated or interleaved duplicate messages |
| `BugReportServiceTests.cs` | Report formatting (inner exceptions, depth), HTTP method/header/body, success/failure mapping, the full exclusion-pattern list (incl. case-insensitivity, malformed AVI/GDI descriptors, Move Failed errors, missing bundled 7-Zip extractor, best-effort cleanup/report warnings, CSO `InvalidHeader` and storage device I/O errors; genuine CSOSharp decode failures stay reportable), diagnostics-suffix matching (excluded terms inside diagnostics do not suppress a report; an excluded base message stays excluded), no-HTTP-call for excluded messages |
| `CancellationHandlingTests.cs` | `IsCancellationException`, `IsDiskSpaceException`, `IsCorruptionException`, `IsCrcErrorException` and their mutual exclusivity |
| `CcdParserTests.cs` / `CcdModelTests.cs` | CloneCD `.ccd` parsing (disc/session/track fields, MSF formatting), track-count bounds and overflow-safe parsing, track rebuilding from `[Entry N]` TOC-only descriptors (trurip) with sector-header mode detection, multi-session session-relative index shifting via `PLBA`, data-track `INDEX 00`, relative cue output paths, case-insensitive companion files, `SubcodeParser` bounds, rejection of a cue request for a descriptor with no tracks or no `INDEX 01`, and `IsoWriter` output: whole-sector extraction, next-track pregap boundary, Mode 2 Form 2 rejection and rejection of a partial trailing sector |
| `ChdSharpEncoderServiceTests.cs` | In-process `createcd`/`createdvd`/`createhd`/`createraw`/`createld` round-trips verified with `Chd.CheckFile`, header unit sizes, per-hunk progress callbacks, custom codec-tag output, extraction-command detection for CD/DVD/laserdisc CHDs, unsupported-command rejection, rejection of inputs whose size is not a whole number of units, non-AVI `createld` rejection, slice validation (including a start offset at end of input), and diagnostic codec/geometry helpers |
| `EncoderDiagnosticsTests.cs` | Raw V5 CHD header/map-header parsing (valid, non-V5, out-of-range, too short, bad magic, missing, null), input descriptions, chdman/CHDSharp diagnostic contexts (codecs, attempts, previous chdman, whitespace collapse, truncation), and appended-suffix length cap (including overlong base messages) |
| `ChdRecompressServiceTests.cs` | Recompression with the Compatible preset (zlib output), uncompressed CD output with deep verification, child-source consolidation into a standalone CHD, deep verification of the output, hunk-size override, byte-sliced recompression (rejecting CD and laserdisc sources, stripping stale layout metadata while keeping generic tags and the DVD marker), delta child output against an output parent, and stale missing-source reporting |
| `ParentChdResolverTests.cs` | Sibling parent lookup by hash, explicit parent, disabled auto-detection, standalone CHDs, child-before-parent batch ordering, batch plans, and V1-V5 header hash offsets |
| `ChdCompressionPresetsTests.cs` | Default/null mapping, Compatible zlib/cdzl tags, Smallest zstd/cdzs tags, uncompressed support for all media except laserdisc |
| `ConversionReportTests.cs` | Batch source-size measurement (cue plus referenced bin, per-input sizes, unreadable descriptor), savings formatting for smaller/larger/equal/zero inputs, and `failed-conversions.txt` write/delete/no-op behaviour |
| `ChdPlatformMappingTests.cs` | Platform-to-parser mapping for PS1/PS2/PSP/Saturn/Dreamcast/3DO/Mega CD/Neo Geo CD/PC Engine, unknown returns null |
| `ChdSharpLoggerFactoryTests.cs` | CHDSharp `ILoggerFactory` bridge: Warning+ messages are captured and cleared after one use, Information is not captured, and the newest warning wins |
| `ChdSharpProgressLoggerTests.cs` | 10%-step throttling for reader and encoder reports, cumulative encoder ratio, repeated percents logged once, zero-total/zero-hunk edge cases, byte-count formatting |
| `ChdChecksumReportTests.cs` | Report path/name, whole-image SHA-1/SHA-256 equals a fresh `ComputeHashes` pass, per-track blocks for CD, whole-image-only blocks for DVD, all four algorithms present |
| `ChdMetadataServiceTests.cs` | Metadata load/add/replace/delete/export, duplicate tag indexing, combined SHA-1 recompute while raw SHA-1 and image data stay unchanged, 4-character ASCII tag and 64 KiB payload validation, text encoding (trailing NUL, printable ASCII), child-CHD and unreadable-file messages |
| `ChdExtractionServiceTests.cs` | Single-BIN and split-BIN CUE cooked/raw extraction, TOC output, GDI rejection for non-GD-ROM and raw frames plus successful GD-ROM GDI extraction, GD-ROM Redump CUE/BIN extraction (density markers, sequential track files and raw-frame Redump track boundaries), CUE style conversion (Redump/CATALOG), layout resolution, split CUE pregap/postgap formatting, and CUE reference parsing |
| `MetadataEditorUiTests.cs` | Headless UI: Explorer metadata button exists and starts disabled, dialog lists entries, switches between replace and new-entry modes, disables editing for read-only V1/V2 snapshots, adds a text entry through Apply, confirms/cancels deletion, and adds a binary entry plus exports its raw payload |
| `ChdInfoReportTests.cs` | CD report (version/type/metadata/tracks/hunks/SHA-1, track LBA/MSF), DVD report without a track section, raw-versus-laserdisc type/flag detection, unreadable-header text instead of an exception, the richer raw-hash/unit-count/map-offset/hunk details, and image flags plus decoded IDNT/KEY/CIS metadata and AVAV/AVLD laserdisc metadata |
| `ChdInspectionServiceTests.cs` | Sector/MSF/raw-frame reads, LBA validation against track table and bounds, TOC summary/descriptor export, GD-ROM track layout, cache/preload option parsing and limit fallback, hunk details and raw stored hunk reads |
| `ChdQuickInfoTests.cs` | Header-only CD/DVD/HDD quick info, raw-versus-laserdisc classification, parent-aware child CHD display without opening the parent, unreadable file reporting, and `FileItem.ApplyQuickInfo` |
| `CueStyleServiceTests.cs` | CUE style matching against normalized hashes for all three styles, no-match reporting, conversion output, single-track FILE-reference preservation when the renamed BIN is absent or present, and file save round-trip |
| `InspectorUiTests.cs` | Headless UI: Explorer inspection/cache controls start disabled, invalid cache options keep the open image, Sector Inspector navigation/raw-frame toggle/save/validation, Hunk Viewer details/raw save, and CUE Tools browse/detect/convert (including keeping an existing BIN reference) |
| `CueNormalizerTests.cs` | Encoding detection (CP949/CP1251/CP932/UTF-8/UTF-32LE BOM), canonicalization, zero-padding resolution, unresolved names, MP3 transform hook, canonical write format, cdrdao TOC `DATAFILE`/`AUDIOFILE` normalization (offset/length arguments preserved), type-less `FILE` lines (type inferred), backslash-escaped quotes, wrapped quoted `FILE` names across physical lines (UTF-8 and CP932) |
| `CueWorkDirectoryTests.cs` | Work-dir creation rules, in-place BOM fast path, MP3→WAV decoding (fake + real NAudio decoders), over-declared-WAVE repair (rework fast path with in-place binaries, full-copy fallback, intact files untouched), non-standard-WAVE normalization (22.05 kHz mono → 44.1 kHz stereo, both the rework fast path and the full-copy fallback, original untouched), **end-to-end tests running real `chdman.exe`** (BOM regression, cue/bin/mp3, cue/iso/mp3, over-declared WAVE; skipped when chdman is absent), wrapped `FILE` line staging creating the work dir with a copied bin |
| `FileExtensionsTests.cs` | All extension constants and sets via reflection, cross-consistency, no duplicates |
| `FileItemTests.cs` | INotifyPropertyChanged, `DisplaySize` formatting (0 B … 1.5 TB), `Status` change notification |
| `FileWatcherServiceTests.cs` | Start/Stop/Dispose, `GetContextForMissingFile` diagnostics with a real `FileSystemWatcher`, history eviction at 1000 entries, buffer-overflow clearing |
| `GameFileParserTests.cs` | cue/gdi/toc referenced-file extraction (quoted/unquoted/spaces/multi-file), cdrdao `DATAFILE`/`AUDIOFILE` scanning, backslash-escaped quotes, encoding detection, `CueDeclaresTracksAsync` (TRACK line present/absent, UTF-16 cues), and GDI track-count validation (matching header, undercount, overcount, non-consecutive track numbers), wrapped quoted `FILE` line healing and reference resolution |
| `GitHubReleaseTests.cs` | Model defaults, release and asset JSON (de)serialization, null assets handling |
| `IsoSectorValidatorTests.cs` | Sector-size alignment warnings; descriptors/empty/missing not validated |
| `MainWindowHelperTests.cs` | `StripUtf8BomIfPresentAsync`, `SelectChdmanErrorLine` (skips progress lines, picks last real error), staged delta validation against its parent, CHD write/PBP damage and storage I/O error classification (`IsIoError`, including fatal device hardware errors), chdman copy/extract arguments (including split-bin `-sb`/`%02t`, output-parent `-op`, hunk-size `-hs`, and slice `-isb`/`-ib`/`-isf`/`-if`), slice/hunk-size parsing, single-file byte-slice extraction, and CUE/TOC/single-file fallback output validation |
| `LayoutUiTests.cs` | Headless UI: expanded Options panels stay inside the tab and scroll at small window heights |
| `MainWindowUiTests.cs` | Headless Avalonia UI: donation banner visible/dismissed/donor states, banner and button tooltips, failure action wrapping and enablement, Select Failed, Move Failed end-to-end, donation dialog prefill/validation/Enter/Escape/typing, About donation link (metadata editor UI tests live in `MetadataEditorUiTests.cs`) |
| `SampleUploadServiceTests.cs` | Multipart create/parts/PUT/complete sequence, request bodies, ETag and SHA-256 handoff, progress reporting, server error messages, unsupported part sizes, empty files, abort on part failure |
| `PathUtilsTests.cs` | `SanitizeFileName`, `GetSafeTempFileName`, path validation, relative paths, best-temp-directory selection, and `CreateTempDirectoryOnSameVolume` — including the property that actually matters: a cue written in the returned directory can reach the image by a **non-rooted** relative path, checked for every ready fixed volume |
| `PbpExtractionResultTests.cs` | Result-model defaults/setters |
| `RetryingFileOperationsTests.cs` | `TryDeleteAsync`/`TryMoveAsync` with real file locks (`FileShare.None`), read-only attribute clearing, retry-then-give-up, success-after-lock-release, the final-failure callback, delete-failure reason mapping (sharing violation, lock, write-protect, access denied), missing-source/missing-destination semantics |
| `StatsServiceTests.cs` | POST method/URL/Bearer header/body, no-throw on 429/401/400/500/network errors |
| `UpdateInstallerServiceTests.cs` | Streaming download with progress, required SHA-256 success/mismatch/malformed/missing digest, trusted-URL and HTTP/truncation failures, Windows setup/portable ZIP staging, Linux tar.gz/AppImage staging, AppImage staging next to the target, and per-user install detection |
| `UpdatePackageSelectorTests.cs` | Platform, architecture and installation-style asset selection (Windows installer/portable, Linux AppImage/tar.gz, macOS DMG), Flatpak/unsupported-OS/architecture rejection, missing-asset and untrusted-URL rejection |
| `UpdateServiceTests.cs` | Version parsing/normalization theories, new/older/minor/major comparisons, draft/prerelease skip, rate-limit and 5xx handling (no bug report), bug-report paths, invalid tags |
| `WavHeaderSanitizerTests.cs` | RIFF chunk walk (standard, extra-chunk and odd-sized padded chunk layouts), over-declaration detection, clamping of the data and RIFF size fields to the actual bytes, byte-identical no-op on intact files, non-WAVE rejection |

### Format detection and recovery tests

| File | Focus |
|------|-------|
| `DiscImageSignatureTests.cs` | Magic-byte identification of every `DiscImageKind`, `IsArchive` grouping, `Describe` phrasing, unknown/short/missing files |
| `RawCdImageDetectorTests.cs` | Sync-mark and mode-byte sniffing (MODE1/MODE2), rejection of cooked 2048-byte images and non-sector-aligned files, candidate extensions, generated cue content, and the cross-volume refusal that returns `null` |
| `RecoveredImageClassifierTests.cs` | Recovery layout routing: raw 2352 sniffing, 2048 DVD classification, 2336/2324 Mode 2 cues, 2448/2368 subchannel stripping down to a cued 2352 image, and the skip reason for sizes that fit no layout |
| `InputFileFilterTests.cs` | A raw image is dropped when a sibling descriptor covers it (by base name and by exact parsed reference), kept when nothing covers it, matching is directory-scoped and case-insensitive; unrelated same-named images and substring names (e.g. `foo.bin` inside `barfoo.bin`) are kept; a `.ccd` is dropped when a same-named `.cue` describes the same disc; `RemoveRarVolumeParts` keeps only the first `partNN` volume per set (the lowest when the first is missing) and leaves lone parts and plain archives alone - and `ResolveOutputCollisions` keeps the first non-archive input of each colliding output group, order-independently, including three-way collisions and all-archive groups |
| `IoThroughputCounterTests.cs` | Throughput sampling math (bytes/delta, zero/negative deltas), counter reset, the platform availability probe, and child-process sampling (the chdman speed fix) |
| `LegacyCleanupServiceTests.cs` | Removal of the legacy `logs`/`Resources` folders and `maxcso.exe`/`psxpackager.exe`, missing paths, in-use files, and never throwing |
| `ScreenshotServiceTests.cs` | Preferred/fallback directory layout (`%LocalAppData%\CHDStudio\screenshots` first), timestamped file names, directory creation, fallback on unwritable folders, and null when both fail |
| `SplitImageJoinerTests.cs` | `.001`/`.002` and `.i00`/`.i01` set discovery and ordering, gaps, single-file non-sets, byte totals, join output equality, destination-alias rejection, and partial-output deletion when a part is missing |
| `RarVolumeSetTests.cs` | `partNN.rar` name parsing (padding, case, rejects), first-volume resolution from a later part, sets kept apart within a folder, ordered `.partNN` / `.001` / old-style `.rNN` volume enumeration, total sizes, and first-volume name reconstruction |
| `TrackBinCueBuilderTests.cs` | `(Track N)` set recognition and ordering, multi-FILE cue content, data track mode vs. AUDIO tracks, non-track-set rejection |
| `MdsTests.cs` | `.mds` header/session/track parsing, medium type, low-nibble mode-to-cue mapping, sector-size classification (2352 / 2448 / 2368 / 2336 / 2048, mixed cooked/raw not treated as a cooked CD), implausible session counts, `.mdf` lookup (declared footer names incl. UTF-16 and `*.mdf` wildcards, exact, decorated, ambiguous, subdirectory, split `.i00`, Unicode composition, multi-file join, `..` traversal rejection), per-track subchannel stripping for mixed 2448/2352 layouts, truncated/wrong-size diagnostics, pregap rebuild (`INDEX 00` with and without `.pregap.bin`), offset-aware handling for multi-session and unknown-length descriptors, MSF formatting, and the prepared shapes |
| `MdsPregapLayoutTests.cs` | Per-track v2 pregap layout from `StoredDataSectors`: mixed stored/missing pregaps are rebuilt selectively with every `INDEX 00` at the right LBA, all-stored images get `INDEX 00` without a rebuild, and the first track's pregap before LBA 0 is not materialized; v1 whole-file classification also ignores the first track's pre-LBA-0 pregap while preserving later tracks' pregaps |
| `MdsV2Tests.cs` | MDS v2 / MDX: RIPEMD-160 known vectors, descriptor decryption and parsing, encrypted/compressed detection, an MDX container larger than the v1 descriptor cap, byte-for-byte decoding of the mdsx plain / compressed / password-encrypted fixtures, and the wrong-password failure |
| `IszHeaderTests.cs` | **Every header field read at its documented offset** (the test that catches an offset mistake), the 64-byte UltraISO checksum fields, 64-bit image-size arithmetic for dual-layer sizes, signature and short-input rejection, legal no-chunk-table headers, and each refusal in `GetUnusableReason`: all four encryption modes, version ≠ 1, a later segment opened directly, zero-sector headers, zero/implausible chunk sizes and unreadable pointer widths |
| `IszDecoderTests.cs` | Chunk-entry bit-packing for 2/3/4-byte pointers, the table obfuscation itself, segment naming for the `.i01` (preserving case) and both `.partNN` schemes, round trips for zlib / bzip2 (stripped `BZh`) / stored / all-zero (with and without recorded lengths) and mixed chunk types, all-zero images with no stored bytes (whole and split), trailing partial chunks, checksummed images (whole, split and no-table), images with no chunk table, two-segment images with a chunk straddling the boundary, header `segment_size` images without a chunk table, and the refusals: not-an-ISZ, encrypted, truncated file, truncated segment table, wrong segment number, overlapping chunk data, truncated chunk table, corrupt compressed data, checksum mismatch, missing segment, output aliasing the ISZ, and a segment from a different image |
| `CdSectorEccEdcTests.cs` | Sync/mode layout, EDC accumulation equivalence whole vs. in pieces, and the parity distinction that matters: **Mode 1 parity covers the address, Mode 2 Form 1 parity does not** and restores it afterwards; Form 2 gets an EDC and no parity |
| `EcmImageDecoderTests.cs` | Decoding the committed reference fixture to an expected SHA1, a guard asserting the fixture still contains all four block kinds, repeatability, output naming, and the refusals: no signature, truncated, wrong trailing checksum, corrupt data, missing file |
| `CueNormalizerFallbackTests.cs` | `FILE`-line fallbacks: bare name beside the cue, extension swap, single-FILE match by elimination — and that audio tracks and multi-FILE cues are deliberately **not** guessed |

> **How the ECM decoder is verified.** `EcmImageDecoderTests.BuildReferenceImage()` rebuilds, in code, the 12-sector image (4 Mode 1, 4 Mode 2 Form 1, 4 Mode 2 Form 2) that `Fixtures/ecm-sample.ecm` was encoded from by Neill Corlett's own encoder. Decoding the fixture and comparing proves both the block parsing and the regenerated EDC/parity match the reference implementation. The fixture was produced in a run that also confirmed the reverse direction: the real encoder reported stripping the parity from all twelve sectors — which it only does for sectors whose parity it agrees with — and the real decoder produced the identical SHA1. Regenerating the fixture requires that tool and is documented in the repository's working notes; the guard test exists so a regeneration from a simpler image cannot quietly stop exercising the Mode 2 branches.

### Library tests (MDSSharp / CSOSharp / PBPSharp / ISZSharp)

| File | Focus |
|------|-------|
| `CsoFileTests.cs` | Open-error mapping, standard-header-size check, v1/v2/ZSO open and LZ4 (including aligned padding)/stored block reads, short-stored-block and block-source-alias rejection, short-output rejection with partial-output deletion, header/index overflow and span validation, dispose behavior, block reads |
| `CsoStreamTests.cs` | Full stream contract: seek/read/zero-length, cross-block reads, throw semantics |
| `CsoHeaderTests.cs` | Header constants, v1/v2/ZSO validity, total blocks (including overflow), index offset shift |
| `CsoFileIntegrationTests.cs` | Real `.cso` files: **byte-for-byte block comparison vs. paired `.iso`**, full extraction equality, stream parity |
| `PbpFileTests.cs` | Open errors, header/SFO/disc parsing (UTF-8 SFO metadata, SFO-region length bounds), **PbpError enum ordinal assertions**, extraction (short final blocks, size checks, output aliases, multi-disc with zero positions, corrupt index constraints), synthetic PBP+SFO builders |
| `PbpDiagnosticsTests.cs` | Diagnostics classification of PBP failure codes into user-data vs. app-bug conditions |
| `PbpHeaderTests.cs` | Magic, size (0x28), defaults, validity |
| `SfoDataTests.cs` / `SfoEntryTests.cs` / `TocEntryTests.cs` | SFO lookups (incl. type mismatch), entry formats, TOC/track types |
| `CueSheetWriterTests.cs` | Generated CUE content: data/audio tracks, INDEX 00 with 150-frame lead-in, zero-clamp, padding |
| `PbpFileIntegrationTests.cs` | Real `.pbp` files: header/SFO/TOC, `ExtractToBinCue` byte-equality vs. original BIN, normalized CUE equality |

> **CCDSharp is covered in the unit suite** (`CcdParserTests`, `CcdModelTests`, `IsoWriter` whole/partial-sector tests); the library is referenced by the test project. The older note that no CCDSharp tests existed is obsolete.

## 11.4 Writing New Tests — Quick Conventions

1. File-scoped namespace `CHDStudio.Tests`; `using Xunit` is global.
2. For filesystem tests, mirror the GUID-temp-dir + `IDisposable` pattern.
3. For HTTP tests, use `FakeHttpMessageHandler` and pass the `HttpClient` to the internal constructor overloads (`StatsService`, `BugReportService`, `UpdateService`, `AppHttpClient`).
4. For chdman-dependent tests, early-return when `chdman.exe` is absent from `AppContext.BaseDirectory`.
5. Prefer building binary fixtures in code (see `IszImageBuilder`) over committing them. Commit one only when the format cannot be generated trustworthily in-repo, as with `ecm-sample.ecm` (the reference encoder's own output) or the WinRAR-produced RAR volume set (there is no RAR writer in the repository).
6. When a fixture asserts agreement with an outside implementation, add a **guard test** that the fixture still covers the cases it is meant to. A fixture can be regenerated more simply and silently stop testing anything.
7. Run the full suite before pushing. On the maintainer's machine a full run is **1,746 passed / 0 failed** (1,717 unit including the headless UI tests + 29 integration); CI runs the unit tests only, via `--filter "Category!=Integration"` (1,717 tests). The integration classes' behaviour without samples is described in §11.5.

### Analyzer constraints worth knowing

The test project runs `Meziantou.Analyzer` too, and a few rules bite:

- One top-level type per file (nested types are fine).
- An `internal` type cannot appear in a public xUnit `[Theory]` signature (CS0051) — use a `[Fact]`.
- `StringBuilder.AppendLine($"...")` trips MA0011; pass an `IFormatProvider` or build the string first.
- `Assert.SkipUnless` is xUnit v3; this project is on 2.9.3, so conditional tests early-return instead.

---

## 11.5 Integration Sample Folders

The integration groups read real files from fixed local folders and **early-return when the folder or its samples are absent**, so a full run on a machine without them reports every test as passed instead of failing. `PbpFileIntegrationTests` reads `.pbp` files from `D:\Emulators\...\PsxPackager` and `CsoFileIntegrationTests` reads `.cso`/`.iso` pairs from `D:\Emulators\...\maxcso`; the PBP group previously asserted on its discovered-sample collection first, so an absent folder surfaced as `Assert.NotEmpty() Failure: Collection was empty` — it now uses the same early-return guard as the CSO group. The `chdman`-dependent `CueWorkDirectoryTests` integration cases return early when the bundled `chdman.exe` is not in the test output. To exercise the sample-dependent groups, copy the real sample files into those folders; without them the tests pass without validating anything, so run the full suite on a machine that has them before a release.

---

## 11.6 CHDBattleTest Battleground (historical)

The `CHDBattleTest` console harness (`chdbattle`) that pitted **`chdman` (MAME)** against the CHDSharp encoder — which at the time shipped as the standalone **`CHDSharp.exe`** CLI — on a corpus of real CHDs was removed from the solution in 3.5.1 — its purpose was fulfilled. Per file it ran timed decode battles (`extractraw`, `extractcd`, `extractdvd`, `extracthd`), encode battles (`copy`, `createcd`, `createdvd`, `createhd` with a chosen codec), SHA-256 product-parity checks, and 224+ cross-verifications. Results landed as `results.csv`, `report.md`, `battle.log`, `console.log` in the output root, resume-safe.

**Final status (CHDSharp 1.4.3, corpus of 56 discs — 43 CD + 3 GD-ROM, 10 DVD, 3 HDD): zero mismatches.** Every parity battle passed byte-identically and all cross-verifications agreed, i.e. the CHDSharp encoder produces byte-identical CHDs to `chdman` 0.289 on this corpus. History: 1.4.1 had 46 parity fails (`createdvd` 10, `copy:zstd` 18, `createcd:cdzl` 18), 1.4.2 fixed the DVD group (36 remaining), and 1.4.3's stale work-buffer + LZMA match-finder fix closed the rest. Descriptor-format fixes after that corpus run — Redump multi-cue, cdrdao `START`, multisession cues — landed in CHDSharp 1.4.4/1.4.5 ([Embedded Libraries §10.4](10-libraries.md#104-chdsharp-nuget)), each verified by dedicated `chdman createcd` byte-parity tests rather than the battle harness.

The `CHDSharp.exe` CLI itself was later removed from the repository and the release bundles; the encoder now runs in-process through `ChdSharpEncoderService` (CHDSharpLib). `ChdSharpEncoderServiceTests` covers the replacement: in-process `createcd`, `createdvd`, `createhd`, `createraw` and `createld` round-trips, each verified with `Chd.CheckFile` (the laserdisc case uses the committed `laserdisc-small.avi` fixture).
