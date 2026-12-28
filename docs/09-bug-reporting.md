---
title: Bug Reporting System
nav_order: 10
---

# 9. Bug Reporting System

The application has a built-in, automatic bug-reporting channel that forwards **warning-and-above** log events to the PureLogicCode BugReport API. This page documents the full pipeline, the API contract, and — importantly — the noise-filtering rules.

---

## 9.1 Pipeline

```
LogMessage / LogWarning / LogError        (MainWindow.axaml.cs:606–622)
        │  (Serilog: Information / Warning / Error)
        ▼
Serilog Logger                             (App.axaml.cs:56–78)
        ├── Debug sink
        ├── File sink  → %LocalAppData%\CHDStudio\logs\CHDStudio-YYYYMMDD.log
        └── BugReportApiSink.Emit           (Services/BugReportApiSink.cs:33)
             ├─ ignore events below Warning
             ├─ ignore messages matching exclusion patterns
             └─ fire-and-forget SendBugReportAsync (single in-flight send via interlocked flag)
                      │
                      ▼
              BugReportService.SendBugReportAsync  (Services/BugReportService.cs:94)
                      │  POST https://www.purelogiccode.com/bugreport/api/send-bug-report
                      ▼
              BugReport API (server)
```

Additionally, **unhandled exceptions** are reported directly (not via the sink):

- `AppDomain.CurrentDomain.UnhandledException` → `Log.Fatal` + synchronous `ReportException` (the process is about to terminate, so the report must complete inline — `App.axaml.cs:236–250`). For dispatcher and task-scheduler exceptions the report is fire-and-forget to avoid blocking the UI thread.
- `Dispatcher.UIThread.UnhandledException` → `Log.Error` + `ReportException`, then `e.Handled = true` so the application survives the exception (`CHDStudio/App.axaml.cs`). There is no framework-specific suppression allowlist: every dispatcher exception is logged and reported, and known-noise filtering happens downstream in the Serilog sink's exclusion patterns (see §9.4).
- `TaskScheduler.UnobservedTaskException` → `Log.Error` + `ReportException`, then `SetObserved()`.
- **Stats-rate-limit handling**: `StatsService.RecordUsageAsync` returns early on HTTP 429 (Too Many Requests) and logs at Debug level, so these transient conditions never reach the warning-level sink.

## 9.2 API Contract

`SendBugReportAsync` (`BugReportService.cs:94`) POSTs JSON with header `X-API-KEY`:

| Field | Source |
|-------|--------|
| `message` | `BuildFormattedReport` — three sections: `=== Environment Details ===` (includes both the **process** and the **OS** architecture, so a crash report from an emulated build is instantly classifiable), `=== Error Details ===` (the raw message), `=== Exception Details ===` (inner-exception chain, max depth 5) |
| `applicationName` | `AppConfig.ApplicationName` = `"CHDStudio"` |
| `version` | Assembly version (e.g. `3.4.0.0`) |
| `userInfo` | `Environment.UserName` |
| `environment` | `"Production"` (release) / `"Development"` (DEBUG build) |
| `stackTrace` | Formatted exception details, or `"N/A"` |

Environment Details includes: date/time, app name + version, OS version, architecture, bitness, Windows version, processor count, base directory, temp path.

## 9.3 Flood Control & Failure Semantics

- Only **one** bug report is in flight at a time (`BugReportApiSink` interlocked flag); bursts of warnings are coalesced. A 12-second safety timer clears the flag even if the HTTP call hangs, preventing indefinite throttling.
- **Duplicate suppression**: an identical message already forwarded within the last 10 minutes (`DuplicateWindow`) is dropped — a failing batch that retries the same input, or a loop logging the same warning per file, sends one report instead of one per occurrence. The sink remembers every recent message, not only the last one, so two alternating failures cannot keep re-sending each other's report.
- **Unhandled exceptions are sent once**: the `Log.Fatal`/`Log.Error` events for `AppDomain.UnhandledException`, `Dispatcher.UnhandledException` and `TaskScheduler.UnobservedTaskException` are skipped by the sink (`IsDirectlyReportedByApp`) because `App` already reports them through `ReportException`; without the skip every crash landed in the tracker twice, once from the sink and once from the direct send.
- Sending is fire-and-forget from the sink; failures are logged at `Debug` and never surface to the user.
- Cancellation tokens are respected; `OperationCanceledException` is rethrown only when the caller's token is cancelled.

## 9.4 Exclusion Patterns

`IsExcludedFromBugReport` (`BugReportService.cs:187`) performs a case-insensitive substring match against `ExcludedMessagePatterns` in `BugReportService.cs`. Any match → the report is **dropped entirely** (no HTTP call). The categories:

| Category | Example patterns |
|----------|------------------|
| **Stats noise** | `"Failed to record usage statistics"` |
| **Drive / temp-space info** | `"Temp drive ("`, `"Output drive ("`, `"drive has "`, `"drive ("`, `"input files total"`, `"CHD files total"`, `"You may run out of disk space"`, `"disk space"`, `"disk full"`, `"free on"` |
| **Encoder presence / start** | `"chdman.exe not found"`, `"chdman.exe was not found"`, `"Failed to start chdman"` — the built-in CHDSharp encoder always exists, so only chdman-presence notices remain. |
| **Extraction outcomes** | `"No supported primary files found in archive"`, `"Partial extraction:"`, `"File not found, skipping:"` |
| **Tooling** | `"CRITICAL ERROR: The following required component"` |
| **Corrupt/unopenable CHD data** | `"Not a valid CHD file"`, `"Invalid or corrupt data"`, `"Cannot open file"`, `"Failed to open '"` (CHD open/read failures during extraction), `"The CHD header could not be read"` (the parent/child pre-flight could not read a selected file; extraction is still attempted), `"no longer exists"` (a stale extraction or recompression list after the source was deleted or moved) |
| **chdman output (user data)** | `"Fatal error occurred"` (chdman exit summary), `"cannot create std::vector"` (chdman C++ crash on user input), `"libc++abi"`, `"Pure virtual function called"`, `"terminate called after throwing"`, `"terminate called without an active exception"` (a C++ runtime abort inside the bundled chdman build - the app logs one actionable crash notice and switches the rest of the batch to the built-in encoder), `"Error during compression"`, `"Error parsing input file"`, `"failed due to an I/O error"`, `"fatal device hardware error"`, `"I/O device error"` (Windows storage failures on a bad sector/failing disk; the app logs the I/O-error guidance), `"its output is not a valid CHD"` (the validation notice for a partial output - the classified final message that follows reports the real cause) |
| **Encoder fallback (routine)** | `"chdman failed for"`, `"Falling back to the built-in CHDSharp"` - when both encoders fail, the classified error reported afterwards still reaches the API |
| **Preset policy (by design)** | `"Uncompressed output is not supported for laserdisc images"` - AVHuff is the only laserdisc codec; the app falls back to the compatible set |
| **File moves (environment)** | `"Failed to move temp output to destination"`, `"Failed to move CHDSharp output to destination"`, `"Could not move '"`, `"is already in the Failed folder"`, `"is already in that folder"`, `"failed file(s) could not be moved"`, `"Could not move the failed files"` - locked files, permissions, already-moved entries and sets outside their folder are environment/user conditions |
| **Best-effort cleanup/report writes** | `"Could not delete the temporary sample ZIP"`, `"Could not write the checksum report"` - antivirus/indexer locks or a read-only destination; the operation itself continues or is already reported |
| **Duplicate batch products (by design)** | `"was already produced earlier in this batch"` — two inputs resolved to the same CHD (typically an archive whose contents were not known at the collision preflight); the duplicate is skipped before conversion, the first product is kept, and the notice is logged at Information level; the pattern remains as a safety net should it ever be logged as a warning |
| **CHDSharp device/permission errors** | `"CHDSharp could not read or write"` — the drive vanished, the disk failed, the destination is full or access was denied; an environment condition, not an encoder defect |
| **Cue/dependency validation** | `"referenced files are missing"`, `"could not be resolved"`, `"the .mdf data file was not found"` (Alcohol descriptor without its data file), `"could not validate referenced files"`, `"declares no TRACK entries"` (a malformed cue/toc that chdman would spin on forever), `"MP3 audio track could not be decoded"`, `"is not divisible by"`, `"The file or directory is corrupted and unreadable"`, `"Retry via temp failed"`, `"Source file appears to be corrupt"` (a CRC/data error while copying the source for the retry — a damaged file or failing disk) |
| **Archive errors** | `"archive file may be corrupted"`, `"archive is invalid or corrupt"`, `"archive file appears to be incomplete"`, `"multi-part RAR with a missing volume"`, `"unavailable network location"`, `"Archive is encrypted"`, `"compression method that is not supported"`, `"CCDSharp: Conversion error"`, `"the bundled 7-Zip extractor"` (the tool is missing or unstartable because the release archive was not extracted completely or the app was launched from inside an archive manager) |
| **Transient network hiccups** | `"Direct extraction failed"`, `"will fall back to temp-copy extraction"` — a failed direct NAS extraction is demoted to `Debug` and the automatic temp-copy fallback (with retries) takes over; a genuinely broken network path is reported by the classified failure afterwards |
| **Split volume sets (extracted in-app)** | `"the extracted set contained no supported disc image"`, `"The split archive may be corrupted or incomplete"`, `"the split archive cannot be extracted"` — skips of user-data origin (missing volumes, no convertible image inside, no 7za on disk) |
| **Extension mismatch (skip by design)** | `"and it is not a usable disc image"`, `"this file is already a CHD"` (an existing CHD is skipped on purpose and the user is told to copy it), `"is not a valid CSO image"` (a `.cso` with a missing or damaged header is an incomplete download; a `.cso` that really contains another format is routed by content first), and `"CSOSharp failed to decompress"` + `"InvalidHeader"` (a missing/damaged header only; genuine CSOSharp decode failures remain reportable) |
| **Encoder startup incompatibility** | `"terminated abnormally during the startup check"` — a negative exit code during the startup probe (0xC0000139 entry point not found, illegal instruction, …) means the bundled chdman build does not run on the user's CPU/Windows version. The conversion-time counterpart `"chdman terminated abnormally"` (the `help` probe does not exercise the SIMD paths) is the same installation problem; the batch switches to the built-in encoder for its remainder. The related warning, `"may be incompatible with this computer's CPU"`, is excluded for the same reason. |
| **Output folder environment** | `"output folder is not available"` (the drive holding the destination is gone — USB unplugged, network drive dropped), `"output folder is not writable"` (root of `C:\`, `Program Files`, read-only drive — the batch-start probe already shows one actionable dialog, so nothing was converted yet) |
| **Device disappears mid-conversion** | `"A device which does not exist was specified"` — chdman's Win32 error for a source/output drive that was unplugged or a network share that dropped while converting. The classified message the conversion path logs (`"drive or device is no longer available"`) is excluded too. |
| **Corrupt Alcohol descriptors / password-protected MDS v2** | `"so it is corrupt or truncated"`, `"could not be read as an Alcohol descriptor"` (a corrupt descriptor), `"track data is encrypted"` (an MDS v2/MDX image whose track data needs a password the app cannot prompt for), `"not a whole number of"` (an .mdf whose size matches neither the descriptor's per-track layout nor a standard sector size: truncated, still being copied, or mismatched), `"cannot be split into tracks"` (mixed per-track sector sizes with no recorded lengths) |
| **Malformed GDI descriptor** | `"out of expected range of"`, `"GDI's first line declares"`, `"the GDI file is empty"`, `"is not a track count"`, `"the GDI lists no track entries"`, `"the GDI's track entries are not numbered"` - the descriptor's first line disagrees with the track entries it lists, or the entries are not a consecutive 1..N list. The app rejects it before either encoder sees it and names the correction. |
| **Truncated ECM data** | `"ends part way through a block"` - the decoder already tells the user to re-download the file. |
| **Native library / incomplete extraction** | `"Unable to load shared library"`, `"libHarfBuzzSharp"`, `"libSkiaSharp"`, `"libAvaloniaNative"` - the release bundle was not extracted in full; the startup guard reports the missing files. |
| **Temp cleanup (environment)** | `"Could not delete temp dir"` - antivirus or an indexer still holds a file; the OS reclaims the folder later. |
| **Damaged CHD/CD source data** | `"CD track metadata is missing or damaged"`, `"session lead-out values leave a negative"`, `"unable to determine size of track"`, `"CHDSharp encoding failed: Unexpected end of file"`, `"Unrecognized ISO sector size"` (the image is not a whole number of CD/DVD sectors), `"Unknown track type ["` (the cue has a TRACK type neither encoder accepts), `"does not match the hashes recorded in the CHD header"` (the CHD is corrupt or was modified) - the user's image is damaged, truncated, or has inconsistent cue metadata (a cue that gives two tracks the same start position cannot be laid out by either encoder). |
| **Damaged/unsupported laserdisc AVI** | `"Error opening AVI file"`, `"Not an AVI file"`, `"AVI file contains no "`, `"AVI file has no "`, `"AVI file has incompatible audio streams"`, `"Unexpected end of AVI file"`, `"AVI chunk at "`, `"Video geometry "`, `"Video width "` - a malformed, truncated or non-AVI file was rejected by chdman/CHDSharp; the capture must be re-created or re-encoded, not an application defect. |
| **Parent/child selection (user action)** | `"This is a child CHD"`, `"The selected parent CHD does not exist"`, `"The selected parent is not a readable CHD"` - the message already tells the user which parent to select. |

**Design intent**: the exclusion list only contains messages that describe **user-data or environmental conditions** (corrupt files, full disks, missing volumes, rate limits) - conditions the application handles gracefully and that would otherwise flood the bug database. Genuine code defects (exceptions, unexpected failures) still reach the API - including **CHDSharp, PBPSharp and CSOSharp extraction/decoding failures**, which are reported by design (with debug details such as file size, disc index/count, and numeric error codes) so the library maintainer can fix them. Two exceptions are deliberate: a CHDSharp **extraction** decode failure whose automatic **chdman fallback succeeds** is not reported (the extraction worked), and a PBP that turns out to be an **incomplete/truncated download or a non-disc PBP** (`InvalidPsarHeader`/`TruncatedPsar`) is a user-data condition logged without a report; likewise a `.cso` with a missing/damaged header (`InvalidHeader`) is user data, while every other CSOSharp failure stays reportable. By contrast, **CHDSharp encoder defects are never suppressed just because a retry or recovery produced a valid CHD**: failed verification recovered by the compatible-codec retry, and an unreadable hunk map recovered by the uncompressed retry, are logged at Warning level and reported. Every exclusion is covered by unit tests (`BugReportServiceTests`).

### CHDSharp encoder diagnostics

CHD Studio is the companion GUI for the CHDSharp library, so every CHDSharp encoder failure and recovered defect is reported to the library maintainer with an `[encoder diagnostics: ...]` suffix on the Warning/Error message (`EncoderDiagnostics`, `Services/EncoderDiagnostics.cs`). The suffix is compact, whitespace-collapsed and capped so the full report stays under the bug-report API's 4000-character message limit. It contains:

- CHDSharp library version, encoder command, original input filename/size, effective prepared input (when different), resolved hunk/unit sizes, worker count and delta flag.
- Codec lists for all three attempts: default, compatible-codec retry (`zlib`/`cdzl`) and uncompressed (`none`/AVHuff).
- The preceding chdman failure context when chdman ran first (executable, command, input, exit code, truncated stderr, options and any staged CHD header), embedded as `previousChdman=...`.
- Each attempt's distinct failure reason (first verification failure, compatible-codec retry, uncompressed retry) and raw staged CHD header/map-header fields parsed directly from the bytes (size, version, compressors, logical length, hunk/unit, map/meta offsets, `complen`, `firstoffs`, `mapcrc`, `lengthbits`, `selfbits`, `parentbits`, `reserved`, payload availability). The parser never throws and still works when CHDSharp rejected its own output map.

Exclusion matching runs on the base message before the `[encoder diagnostics:` marker, so `Error parsing input file` or other excluded phrases inside the preceding chdman stderr cannot accidentally suppress a genuine CHDSharp report. After any reportable CHDSharp defect - including one the app recovered from - the conversion path asks the user for explicit consent to upload the source sample (cue/gdi/toc/ccd/mds sets and split volumes are zipped first) through the same private sample service as **Submit Sample**. The prompt appears before `Delete originals` can remove the source and is shown at most once per affected input per batch.

## 9.5 Server-Side Notes

- **Timestamps** in reports are local time formatted `yyyy-MM-dd HH:mm:ss` inside the message body; the API's own `reportedAt` is UTC ISO-8601.
- Bug reports are stored per application and can be retrieved/deleted via the agent API (`https://www.purelogiccode.com/bugreport/api/agent/...`) — see `InstructionsToRetrieveBugs.md` in the AspNet_BugReportEmailService repository.
- Depending on server-side storage settings, non-ASCII characters in messages (e.g. the em dash in "— referenced files are missing") can be mangled (U+FFFD) on retrieval; messages containing them are excluded from reporting anyway.
