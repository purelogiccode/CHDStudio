[![NuGet](https://img.shields.io/nuget/v/PBPSharp.svg)](https://www.nuget.org/packages/PBPSharp)
[![NuGet Downloads](https://img.shields.io/nuget/dt/PBPSharp.svg)](https://www.nuget.org/packages/PBPSharp)
[![CI](https://img.shields.io/github/actions/workflow/status/purelogiccode/CHDStudio/ci.yml?label=CI)](https://github.com/purelogiccode/CHDStudio/actions/workflows/ci.yml)
[![CodeQL](https://github.com/purelogiccode/CHDStudio/actions/workflows/codeql.yml/badge.svg)](https://github.com/purelogiccode/CHDStudio/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://api.securityscorecards.dev/projects/github.com/purelogiccode/CHDStudio/badge)](https://securityscorecards.dev/viewer/?uri=github.com/purelogiccode/CHDStudio)
[![Security Policy](https://img.shields.io/badge/Security-Policy-blue.svg)](https://github.com/purelogiccode/CHDStudio/blob/master/SECURITY.md)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/purelogiccode/CHDStudio)
[![.NET 8 | 9 | 10 | 11](https://img.shields.io/badge/.NET-8.0%20%7C%209.0%20%7C%2010.0%20%7C%2011.0-512bd4.svg)](https://dotnet.microsoft.com/download)
[![Platform: Windows | Linux | macOS](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078d7.svg)](https://github.com/purelogiccode/CHDStudio)
[![GitHub last commit](https://img.shields.io/github/last-commit/purelogiccode/CHDStudio)](https://github.com/purelogiccode/CHDStudio/commits/master)
[![GitHub stars](https://img.shields.io/github/stars/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/stargazers)
[![GitHub issues](https://img.shields.io/github/issues/purelogiccode/CHDStudio.svg)](https://github.com/purelogiccode/CHDStudio/issues)
[![Release](https://img.shields.io/github/actions/workflow/status/purelogiccode/CHDStudio/release.yml?label=Release)](https://github.com/purelogiccode/CHDStudio/actions/workflows/release.yml)
[![Docs](https://img.shields.io/github/actions/workflow/status/purelogiccode/CHDStudio/docs.yml?label=Docs)](https://github.com/purelogiccode/CHDStudio/actions/workflows/docs.yml)
[![Part of CHD Studio](https://img.shields.io/badge/Part%20of-CHD%20Studio-blue.svg)](https://github.com/purelogiccode/CHDStudio)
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
[![CHD Studio release](https://img.shields.io/github/v/release/purelogiccode/CHDStudio?label=CHD%20Studio&sort=semver)](https://github.com/purelogiccode/CHDStudio/releases)
[![Latest tag](https://img.shields.io/github/v/tag/purelogiccode/CHDStudio?label=latest%20tag&sort=semver)](https://github.com/purelogiccode/CHDStudio/tags)
[![Release downloads](https://img.shields.io/github/downloads/purelogiccode/CHDStudio/total?label=release%20downloads)](https://github.com/purelogiccode/CHDStudio/releases)
[![Release date](https://img.shields.io/github/release-date/purelogiccode/CHDStudio?label=released)](https://github.com/purelogiccode/CHDStudio/releases)
[![C#](https://img.shields.io/badge/C%23-100%25-239120?logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![NuGet TFMs](https://img.shields.io/badge/NuGet-net8.0%20%7C%20net9.0%20%7C%20net10.0%20%7C%20net11.0-004880?logo=nuget&logoColor=white)](https://www.nuget.org/packages/PBPSharp)
[![Format](https://img.shields.io/badge/format-PBP%20%2F%20EBOOT-6f42c1)](https://www.nuget.org/packages/PBPSharp)
[![Disc](https://img.shields.io/badge/disc-PlayStation%201%20%2F%20PSP-003791)](https://www.nuget.org/packages/PBPSharp)

# PBPSharp

**PBPSharp** is a managed, read-only C# library for reading PlayStation Portable **PBP** (`EBOOT.PBP`) containers and extracting the PlayStation disc images they carry. It handles both single-disc and multi-disc PBPs, parses the embedded `PARAM.SFO` metadata, decodes the PSAR ISO block index, and writes the extracted disc as a BIN file with a matching CUE sheet.

The library is the PBP extraction engine used by [CHD Studio](https://github.com/purelogiccode/CHDStudio), where it serves as an intermediate step before converting PBP discs to CHD with `chdman` or [CHDSharp](https://www.nuget.org/packages/CHDSharp).

- Repository: <https://github.com/purelogiccode/CHDStudio>
- Package: <https://www.nuget.org/packages/PBPSharp>

## Table of contents

- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Quick start](#quick-start)
- [Usage examples](#usage-examples)
  - [Read the metadata of a PBP](#read-the-metadata-of-a-pbp)
  - [Extract a single-disc PBP to BIN/CUE](#extract-a-single-disc-pbp-to-bincue)
  - [Extract every disc of a multi-disc PBP](#extract-every-disc-of-a-multi-disc-pbp)
  - [Extract to a stream with progress and cancellation](#extract-to-a-stream-with-progress-and-cancellation)
  - [Open a PBP from a stream](#open-a-pbp-from-a-stream)
  - [Generate a CUE sheet from the disc TOC](#generate-a-cue-sheet-from-the-disc-toc)
  - [Read raw ISO blocks](#read-raw-iso-blocks)
  - [Enumerate all SFO metadata entries](#enumerate-all-sfo-metadata-entries)
- [Error handling](#error-handling)
- [API reference](#api-reference)
  - [PbpFile](#pbpfile)
  - [PbpDiscInfo](#pbpdiscinfo)
  - [CueSheetWriter](#cuesheetwriter)
  - [PbpDiagnostics](#pbpdiagnostics)
  - [Models](#models)
- [Supported PBP variants](#supported-pbp-variants)
- [How it works](#how-it-works)
- [Building from source](#building-from-source)
- [Version history](#version-history)
- [License](#license)

## Features

- **Single-disc and multi-disc PBP support** — `PSISOIMG0000` containers open as one disc, `PSTITLEIMG000000` containers expose every disc found in the multi-disc position table (up to 5 discs).
- **SFO metadata parsing** — reads `PARAM.SFO` entries (`TITLE`, `DISC_ID`, `CATEGORY`, `BOOTABLE`, `REGION`, and any custom key) as UTF-8 strings or 32-bit integers, with well-known keys exposed through `SfoData.Keys`. String lengths are bounded by the SFO region and a 1 MB cap before allocation.
- **Disc ID and TOC parsing** — reads the PSAR game ID (for example `SCUS94163`) and the full track table, including audio tracks, with best-effort tolerance for malformed data.
- **ISO extraction with CUE generation** — `ExtractToBinCue` writes the disc as a BIN file and generates a matching CUE sheet, including `INDEX 00` positions for audio tracks.
- **Stream-friendly** — extract to any writable `Stream`, or open a PBP from a `Stream` you own, so it works with archives, network streams, and in-memory data.
- **Progress and cancellation** — every long-running extraction accepts a byte-progress callback and a `CancellationToken`.
- **Authoring-tool compatibility** - reads PSAR block indexes written by popstation, PSX2PSP, iPoPS and pop-fe (both the 16-bit and 32-bit index layouts, stored/uncompressed blocks, and zlib-wrapped or raw-deflate blocks). A block is accepted as soon as its expected output length has been decoded, so writer padding after the stream, a length that lags the next index entry, a stream that never sets BFINAL, or a short final block (fewer than 16 sectors) do not fail the file.
- **No native dependencies** — pure managed code, cross-platform, read-only by design.

## Requirements

| Requirement | Value |
|---|---|
| Target frameworks | `net8.0`, `net9.0`, `net10.0`, `net11.0` |
| Runtime | .NET 8, .NET 9, .NET 10 or .NET 11 |
| Platforms | Windows, Linux, macOS (pure managed code) |
| Dependencies | [SharpZipLib](https://www.nuget.org/packages/SharpZipLib) 1.4.2 |

The package contains a separate assembly for each target framework, so the correct build is selected automatically by NuGet.

> **Read-only:** PBPSharp can open, inspect and extract PBP files. It cannot create, modify or repack them.

## Installation

```powershell
dotnet add package PBPSharp
```

or with the Package Manager console:

```powershell
Install-Package PBPSharp
```

## Quick start

```csharp
using PBPSharp;
using PBPSharp.Models;

var error = PbpFile.Open(@"C:\Games\EBOOT.PBP", out var pbp);
if (error != PbpError.None || pbp is null)
{
    Console.Error.WriteLine($"Could not open the PBP: {error}");
    return;
}

using (pbp)
{
    Console.WriteLine($"{pbp.Title} ({pbp.DiscId}) - {pbp.Discs.Count} disc(s)");

    var disc = pbp.Discs[0];
    var result = disc.ExtractToBinCue(@"C:\Games\Game.bin");
    Console.WriteLine(result == PbpError.None ? "Extracted." : $"Failed: {result}");
}
```

## Usage examples

### Read the metadata of a PBP

`PbpFile.Open` parses the container, the `PARAM.SFO` metadata and every disc up front, so the overview properties are available without touching the disc payload.

```csharp
using PBPSharp;
using PBPSharp.Models;

var error = PbpFile.Open(pbpPath, out var pbp);
if (error != PbpError.None || pbp is null)
{
    Console.Error.WriteLine($"Could not open '{pbpPath}': {error}");
    return;
}

using (pbp)
{
    Console.WriteLine($"Title:     {pbp.Title ?? "(unknown)"}");
    Console.WriteLine($"Disc ID:   {pbp.DiscId ?? "(unknown)"}");
    Console.WriteLine($"Category:  {pbp.Category ?? "(unknown)"}");
    Console.WriteLine($"Multi-disc:{pbp.IsMultiDisc}");

    foreach (var disc in pbp.Discs)
    {
        Console.WriteLine($"  Disc {disc.Index}: {disc.DiscId}, " +
                          $"{disc.BlockCount} blocks, {disc.IsoSize:N0} bytes, " +
                          $"{disc.Toc.Count} tracks");
    }
}
```

> A missing or corrupt `PARAM.SFO` does not fail the open. Metadata-dependent properties simply return `null` while the disc images remain extractable.

### Extract a single-disc PBP to BIN/CUE

`PbpDiscInfo.ExtractToBinCue` writes the BIN file and, when no cue path is given, a CUE file next to it with the `.cue` extension.

```csharp
using PBPSharp;
using PBPSharp.Models;

var error = PbpFile.Open(pbpPath, out var pbp);
if (error != PbpError.None || pbp is null)
{
    Console.Error.WriteLine($"Could not open '{pbpPath}': {error}");
    return;
}

using (pbp)
{
    var binPath = Path.ChangeExtension(pbpPath, ".bin"); // cue becomes .cue

    var result = pbp.Discs[0].ExtractToBinCue(binPath);
    if (result != PbpError.None)
    {
        Console.Error.WriteLine($"Extraction failed: {result}");
        return;
    }

    Console.WriteLine($"Extracted {pbp.Discs[0].IsoSize:N0} bytes to {binPath}");
}
```

### Extract every disc of a multi-disc PBP

Multi-disc PBPs expose one `PbpDiscInfo` per disc in `PbpFile.Discs`. The `Index` property is 1-based and can be used to build the usual `- Disc N` file names.

```csharp
using PBPSharp;
using PBPSharp.Models;

var outputDir = @"D:\PS1 Rips";
Directory.CreateDirectory(outputDir);

var error = PbpFile.Open(pbpPath, out var pbp);
if (error != PbpError.None || pbp is null)
{
    Console.Error.WriteLine($"Could not open '{pbpPath}': {error}");
    return;
}

using (pbp)
{
    var baseName = Path.GetFileNameWithoutExtension(pbpPath);

    foreach (var disc in pbp.Discs)
    {
        var suffix = pbp.IsMultiDisc ? $" - Disc {disc.Index}" : string.Empty;
        var binPath = Path.Combine(outputDir, $"{baseName}{suffix}.bin");
        var cuePath = Path.ChangeExtension(binPath, ".cue");

        var result = disc.ExtractToBinCue(
            binPath,
            cuePath,
            bytesWritten =>
                Console.WriteLine($"Disc {disc.Index}: {bytesWritten:N0} bytes written")
        );

        Console.WriteLine(
            result == PbpError.None
                ? $"Disc {disc.Index} -> {binPath}"
                : $"Disc {disc.Index} failed: {result}"
        );
    }
}
```

### Extract to a stream with progress and cancellation

`PbpDiscInfo.ExtractTo` writes the raw ISO sectors to any writable stream. The optional callback reports the total bytes written so far, and the cancellation token is checked before every block.

```csharp
using PBPSharp;
using PBPSharp.Models;

using var source = File.OpenRead(pbpPath);
var error = PbpFile.Open(source, ownsStream: false, out var pbp);
if (error != PbpError.None || pbp is null)
{
    Console.Error.WriteLine($"Could not open '{pbpPath}': {error}");
    return;
}

using (pbp)
using (var cts = new CancellationTokenSource())
using (var output = File.Create(@"C:\Games\Game.iso"))
{
    var disc = pbp.Discs[0];

    disc.ExtractTo(
        output,
        bytesWritten =>
        {
            var percent = disc.IsoSize == 0 ? 100 : (bytesWritten * 100.0) / disc.IsoSize;
            Console.Write($"\r{percent,6:0.0}%");
        },
        cts.Token
    );

    Console.WriteLine();
}
```

> `ExtractTo` can throw `OperationCanceledException` when the token is cancelled and `InvalidDataException` when a compressed block cannot be decoded. Use `ExtractToBinCue` when you prefer an error code over exceptions, or trim the partial output file yourself after a failure.

### Open a PBP from a stream

Both overloads require a **readable, seekable** stream. The `ownsStream` flag decides whether disposing the `PbpFile` also disposes the stream.

```csharp
using PBPSharp;
using PBPSharp.Models;

using var file = File.OpenRead(pbpPath);
var error = PbpFile.Open(file, ownsStream: false, out var pbp);

if (error != PbpError.None || pbp is null)
{
    Console.Error.WriteLine($"Could not open the PBP: {error}");
    return;
}

using (pbp)
{
    Console.WriteLine(pbp.Title);
}

// The stream is still usable here because ownsStream was false.
```

You can also open a PBP that is already in memory:

```csharp
var bytes = await File.ReadAllBytesAsync(pbpPath);
using var memory = new MemoryStream(bytes);
var error = PbpFile.Open(memory, ownsStream: false, out var pbp);
```

### Generate a CUE sheet from the disc TOC

`CueSheetWriter.GenerateCueSheet` produces the CUE text without extracting anything, which is useful when the BIN already exists or when you need to inspect the track layout.

```csharp
using PBPSharp;
using PBPSharp.Models;

var error = PbpFile.Open(pbpPath, out var pbp);
if (error != PbpError.None || pbp is null)
    return;

using (pbp)
{
    var disc = pbp.Discs[0];

    foreach (var track in disc.Toc)
    {
        Console.WriteLine(
            $"Track {track.TrackNo:00}: {track.TrackType}, " +
            $"{track.Minutes:00}:{track.Seconds:00}:{track.Frames:00}"
        );
    }

    var cue = CueSheetWriter.GenerateCueSheet("Game.bin", disc.Toc);
    File.WriteAllText(@"C:\Games\Game.cue", cue);
}
```

A generated CUE looks like this:

```cue
FILE "Game.bin" BINARY
  TRACK 01 MODE2/2352
    INDEX 01 00:02:00
  TRACK 02 AUDIO
    INDEX 00 04:11:72
    INDEX 01 04:12:72
```

### Read raw ISO blocks

For advanced scenarios you can read and decompress individual 16-sector blocks. Each block is up to `16 * PbpDiscInfo.IsoBlockSize` bytes. The last block may be shorter; always use the returned `bytesRead`.

```csharp
using PBPSharp;
using PBPSharp.Models;

var error = PbpFile.Open(pbpPath, out var pbp);
if (error != PbpError.None || pbp is null)
    return;

using (pbp)
{
    var disc = pbp.Discs[0];
    var buffer = new byte[16 * PbpDiscInfo.IsoBlockSize];

    for (var i = 0; i < disc.BlockCount; i++)
    {
        disc.ReadBlock(i, buffer, out var bytesRead);

        // Process buffer[0..bytesRead]
    }
}
```

### Enumerate all SFO metadata entries

`SfoData.Entries` contains every entry in file order, including keys that are not in the well-known list.

```csharp
using PBPSharp;
using PBPSharp.Models;

var error = PbpFile.Open(pbpPath, out var pbp);
if (error != PbpError.None || pbp is null)
    return;

using (pbp)
{
    foreach (var entry in pbp.SfoData.Entries)
    {
        var type = entry.Format == 0x0404 ? "uint32" : "string";
        Console.WriteLine($"{entry.Key,-16} {type,-6} ({entry.Length,4} bytes) = {entry.Value}");
    }

    // Well-known keys are available as constants.
    var title = pbp.SfoData.GetString(SfoData.Keys.Title);
    var bootable = pbp.SfoData.GetUInt32(SfoData.Keys.Bootable);
}
```

## Error handling

`PbpFile.Open` and `PbpDiscInfo.ExtractToBinCue` return a `PbpError` value instead of throwing for data-related problems. Corrupt containers, unsupported PSAR headers, truncated downloads and decompression failures are all reported through the enum, which makes batch processing straightforward.

```csharp
var error = PbpFile.Open(path, out var pbp);

switch (error)
{
    case PbpError.None:
        // pbp is ready to use
        break;
    case PbpError.FileNotFound:
        Console.Error.WriteLine("The file does not exist.");
        break;
    case PbpError.TruncatedPsar:
        Console.Error.WriteLine("The PBP looks truncated - re-download it.");
        break;
    case PbpError.InvalidPsarHeader:
        Console.Error.WriteLine("Not a PlayStation disc image (PSP app or unsupported PBP).");
        break;
    default:
        Console.Error.WriteLine($"Could not open the PBP: {error}");
        break;
}
```

| `PbpError` | Value | Meaning |
|---|---:|---|
| `None` | 0 | Success. |
| `InvalidHeader` | 1 | Missing or invalid PBP magic/header. |
| `FileNotFound` | 2 | The file does not exist or could not be opened. |
| `IoError` | 3 | An I/O error occurred (also returned for non-readable/non-seekable streams). Data that ends early is reported as `TruncatedPsar`, not here. |
| `CorruptFile` | 4 | The container is corrupt or its internal structure is invalid. |
| `InvalidPsarHeader` | 5 | The PSAR is not a PlayStation disc image (for example a PSP application). |
| `DiscOutOfRange` | 6 | The requested disc index does not exist. |
| `ResourceNotFound` | 7 | The requested resource is not present. |
| `DecompressionError` | 8 | An ISO block could not be decompressed. |
| `TruncatedPsar` | 9 | The file ends before the disc data it declares: a valid PSAR with no ISO index, an index that runs past the end of the file, or a block read that hits end-of-stream - typically a truncated/incomplete download. |
| `InvalidSfo` | 10 | Retained for API compatibility; `Open` no longer returns it (SFO problems are tolerated). |

Notes:

- `ReadBlock` throws `ArgumentOutOfRangeException` for an out-of-range `blockIndex` and `InvalidDataException` when the index entry is corrupt.
- Opening a PBP never decompresses disc data: `IsoSize` is computed lazily and returns `0` when block 1 cannot be decoded, so a readable container still opens and extraction reports the actual block failure.
- `ExtractTo` propagates `OperationCanceledException` and `InvalidDataException`.
- `ExtractToBinCue` writes the BIN first and deletes the partial file when extraction fails or is cancelled, so a returned error never leaves a short BIN behind.
- A disc whose volume descriptor declares zero sectors (size unknown) has every index entry written in full instead of producing an empty BIN; a declared size stops extraction once it has been reached, so index-area data appended by an authoring tool is not read as image data.
- `NoIsoIndexException` is what the PSAR parser throws internally when a valid disc container carries no ISO index. `PbpFile.Open` catches it and reports `PbpError.TruncatedPsar`.
- When a block fails to decompress, `PbpDiagnostics.TakeDetail()` returns a one-line description of the failing block - its index and count, absolute file offset, index-entry length, stored flag, ISO size, disc id and a hex preview of the first bytes, plus the raw-deflate and zlib error messages. When a file or stream operation fails with `PbpError.IoError`, it returns the path and the underlying OS error text instead. The detail is per-thread and cleared when read, so it is never reported twice. Attach it to logs or bug reports; the `PbpError` code alone cannot identify the cause.

## API reference

All types live in the `PBPSharp` namespace; the model types live in `PBPSharp.Models`.

### PbpFile

The entry point. Represents an opened PBP container and owns the underlying stream when it was opened from a path.

| Member | Description |
|---|---|
| `static PbpError Open(string path, out PbpFile? pbp)` | Opens a PBP from disk. The returned instance owns the file stream. |
| `static PbpError Open(Stream stream, bool ownsStream, out PbpFile? pbp)` | Opens a PBP from a readable, seekable stream. `ownsStream` controls whether the stream is disposed with the instance. |
| `PbpHeader Header` | Parsed PBP header with the offsets of the embedded resources (SFO, ICON0, ICON1, PIC0, PIC1, SND0, DATA.PSP, DATA.PSAR) and the version. |
| `SfoData SfoData` | Parsed `PARAM.SFO` metadata. Never null; empty when the SFO is missing or corrupt. |
| `IReadOnlyList<PbpDiscInfo> Discs` | All discs found in the PSAR, in disc order. |
| `bool IsMultiDisc` | `true` when more than one disc was found. |
| `string? Title` | `TITLE` from the SFO, or `null`. |
| `string? DiscId` | `DISC_ID` from the SFO (the first disc for multi-disc PBPs), or `null`. |
| `string? Category` | `CATEGORY` from the SFO (for example `ME`), or `null`. |
| `void Dispose()` | Releases the stream when the instance owns it. Safe to call multiple times. |

### PbpDiscInfo

Represents one disc inside a PBP.

| Member | Description |
|---|---|
| `const int IsoBlockSize` | Size of one ISO sector in bytes (`0x930` = 2352). One PSAR block holds 16 sectors. |
| `int Index` | 1-based disc index within the PBP. |
| `string DiscId` | Disc ID read from the PSAR image header (for example `SCUS94163`). |
| `IReadOnlyList<TocEntry> Toc` | Track entries of the disc, including data and audio tracks. Empty when the TOC is malformed. |
| `uint IsoSize` | Total uncompressed ISO size in bytes, resolved on first use from the ISO9660 volume descriptor in block 1. `0` when the size cannot be derived (fewer than two indexed blocks, or block 1 cannot be decoded); callers must treat `0` as "unknown" and extract every index entry. |
| `int BlockCount` | Number of indexed ISO blocks. |
| `void ReadBlock(int blockIndex, byte[] buffer, out int bytesRead)` | Reads and decompresses one block. The buffer must be at least `16 * IsoBlockSize` bytes. |
| `void ExtractTo(Stream outputStream, Action<uint>? progress = null, CancellationToken cancellationToken = default)` | Extracts the full ISO to a stream, reporting cumulative bytes written and honoring cancellation. |
| `PbpError ExtractToBinCue(string binPath, string? cuePath = null, Action<uint>? progress = null, CancellationToken cancellationToken = default)` | Extracts to a BIN file and generates a CUE. When `cuePath` is `null`, the BIN path with a `.cue` extension is used. |

### CueSheetWriter

| Member | Description |
|---|---|
| `static string GenerateCueSheet(string binFileName, IReadOnlyList<TocEntry> tocEntries)` | Generates the complete CUE sheet text for the given BIN name and TOC. Data tracks become `MODE2/2352`, audio tracks become `AUDIO`, and audio tracks get an `INDEX 00` position 150 frames before `INDEX 01`. |

### PbpDiagnostics

| Member | Description |
|---|---|
| `static void SetDetail(string detail)` | Records a failure detail for the current thread. Called internally when a block fails to inflate. |
| `static string? TakeDetail()` | Returns the most recent failure detail for the current thread and clears it, or `null` when none was recorded. |

### Models

| Type | Description |
|---|---|
| `PbpHeader` | Read-only struct with the parsed PBP header fields: `Version`, `SfoOffset`, `Icon0Offset`, `Icon1Offset`, `Pic0Offset`, `Pic1Offset`, `Snd0Offset`, `DataPspOffset`, `DataPsarOffset`, `IsValid`, plus the `MagicValue` and `HeaderSize` constants. |
| `PbpError` | Result/error enum returned by `Open` and `ExtractToBinCue` (see the table above). |
| `SfoData` | Parsed `PARAM.SFO`: `Magic`, `Version`, `KeyTableOffset`, `DataTableOffset`, `Entries`, `Size`, `GetString(key)`, `GetUInt32(key)` and the `Keys` constants (`Bootable`, `Category`, `DiscId`, `DiscVersion`, `License`, `ParentalLevel`, `PspSystemVer`, `Region`, `Title`). |
| `SfoEntry` | One SFO entry: `Key`, `Format` (`0x0204` UTF-8 string, `0x0404` uint32), `Length`, `MaxLength`, `Value`. |
| `TocEntry` | One TOC track: `TrackType`, `TrackNo`, `Minutes`, `Seconds`, `Frames`. |
| `TrackType` | `Data = 0x41`, `Audio = 0x01`. |
| `NoIsoIndexException` | Thrown when a valid PSAR disc container has no ISO index entries; surfaces as `PbpError.TruncatedPsar` from `Open`. |

## Supported PBP variants

PBP files are produced by several authoring tools, and PBPSharp reads the layouts each of them writes:

- **popstation / PSX2PSP / iPoPS** — 32-bit ISO index size field, raw deflate blocks.
- **pop-fe** — official 16-bit index size field with a stored/uncompressed flag byte, uncompressed (stored) blocks when compression is disabled, zlib-wrapped deflate blocks, and multi-disc `PSTITLEIMG` headers with zeroed template fields.
- **Unfinished deflate streams** - a raw stream whose final block never sets BFINAL (a writer that flushed with `Z_SYNC_FLUSH` instead of finishing the stream) is accepted once the expected output length has been decoded; SharpZipLib's stream wrapper would report it as "Unexpected EOF" even though every byte is present.
- **Short final blocks** - the block that contains the end of the image may store fewer than 16 sectors when the disc's ISO9660 sector count is not a multiple of 16. The expected length comes from the declared image size and the block's own position, so it still works when an authoring tool leaves non-zero entries after the image data. The block is complete at that shorter length while a cut-short earlier block is still rejected.
- **Trailing bytes after a block** — padding a writer appended to a block, or the first bytes of the next stream when an index length overstates the block, are not parsed as a continuation. Inflation stops at the full 16-sector block, so those bytes cannot turn a valid block into a bogus "unknown block type"/"invalid codelength" error.
- **Under-stated index lengths** — when the next index entry starts after the declared length, the reader takes the block's stored data up to that offset, so a length recorded before the writer's last flush still yields the whole stream.
- **Incompressible blocks** — deflate streams a few bytes larger than the raw 16-sector block are accepted.
- **Strict inflater edge cases** — a complete block that SharpZipLib rejects is retried with the runtime's .NET zlib implementation, and is accepted when it produces the full 16-sector block.
- **Truncated PBPs** — a valid disc container with no ISO index, an index that points past the end of the file, or a block whose data runs past end-of-stream is reported as `PbpError.TruncatedPsar` rather than a generic corruption or I/O error.
- **Trailing index-area data** — entries listed after the ISO size the disc declares (for example the subchannel blob pop-fe can append to the index area) are not image data and are not read, so a complete image still extracts.
- **PSP applications** — PBPs whose PSAR is not a PlayStation disc image are reported as `PbpError.InvalidPsarHeader` and are skipped cleanly.

## How it works

A PBP file starts with a 40-byte header whose magic is `0x50425000` ("`\0PBP`") and whose fields are file offsets to `PARAM.SFO`, the icon/picture/sound resources, `DATA.PSP` and `DATA.PSAR`. PBPSharp reads that header, parses the SFO (best effort), and then looks at the PSAR section:

1. `PSISOIMG0000` marks a single-disc image; `PSTITLEIMG000000` marks a multi-disc container whose disc positions are read from the table at PSAR+`0x200`.
2. Each disc has a game ID at PSAR+`0x400`, a TOC at PSAR+`0x800`, an ISO block index at PSAR+`0x4000`, and the ISO data at PSAR+`0x100000`.
3. Each 32-byte index entry gives the block offset, stored length and (in the pop-fe layout) a stored/uncompressed flag. Blocks are either copied verbatim or inflated from raw deflate, with zlib-wrapped and .NET zlib-compatible retries for the variants tools actually write.
4. The total ISO size is derived from the sector count stored at bytes 104-107 of the second ISO block, matching the popstation reference implementation.

All offsets are computed with 64-bit math, so multi-gigabyte images cannot overflow.

## Building from source

The library lives in the [CHD Studio repository](https://github.com/purelogiccode/CHDStudio) under `PBPSharp/`.

```powershell
git clone https://github.com/purelogiccode/CHDStudio.git
cd CHDStudio
dotnet build PBPSharp/PBPSharp.csproj -c Release
dotnet pack PBPSharp/PBPSharp.csproj -c Release -o artifacts
```

The test suite for the library lives in `CHDStudio.Tests/`:

```powershell
dotnet test CHDStudio.Tests/CHDStudio.Tests.csproj -c Release --filter "FullyQualifiedName~Pbp"
```

## Version history

### 1.1.10

- PARAM.SFO `0x0204` string values are decoded as UTF-8 instead of ASCII, so non-ASCII titles and metadata are preserved.
- Declared SFO string lengths are bounded by the SFO region (ending at `DATA.PSAR`) and a 1 MB cap, so a corrupt entry cannot cross into the PSAR or drive a huge allocation.
- Path-based `PbpFile.Open` and `PbpDiscInfo.ExtractToBinCue` map permission, path and unsupported-path exceptions to `PbpError.IoError`.
- No public API changes.

### 1.1.9

- Adds the `net11.0` target framework, so .NET 11 consumers get the matching assembly and XML documentation.
- The ISO block that contains the end of the image may now decompress to fewer than 16 sectors. When the ISO9660 volume descriptor declares a sector count that is not a multiple of 16, its expected length is derived from the image size and the block's position, so a PBP that stores only the sectors it actually contains no longer fails with `DecompressionError` ("the deflate stream produced only N of 37,632 bytes"). Position-based detection also keeps this working when an authoring tool leaves non-zero entries after the image data. This matches the documented `ReadBlock` contract that the last block may be shorter.
- A truncated compressed block still fails: short output is accepted only for the block the declared image size ends in, and only when that shorter length is complete.
- `EndOfStreamException` while reading a block now carries the block index, disc, file offset, requested length and stream length, so a truncated PBP is immediately identifiable in diagnostics.
- No public API changes.

### 1.1.8

- `PbpFile.Open(string path, out PbpFile?)` now disposes the file stream when the container is rejected, so a failed open no longer leaves the PBP locked until process exit.
- `OutOfMemoryException` is no longer converted into a `CorruptFile` result; genuine memory exhaustion propagates instead of being reported as damaged user data.
- No public API changes.

### 1.1.7

- `PbpFile.Open` no longer decompresses ISO block 1. `PbpDiscInfo.IsoSize` is resolved on first use and returns `0` when it cannot be derived (fewer than two indexed blocks, or block 1 cannot be decoded), so a PBP whose container is readable but whose first block is unusual opens and extracts instead of failing with `PbpError.CorruptFile`. Callers must treat `0` as "unknown size" and extract every index entry, which `ExtractTo` already does.
- A fully populated ISO index area (32,256 entries) is accepted. The parser previously rejected the last legal entry as an overflow, so such a disc could not be opened at all.
- Every invalid block-length rejection now records the block index, block count, disc, disc id and stored length in `PbpDiagnostics`. `PbpFile.Open` records the exception type and message for `InvalidDataException` and unexpected failures instead of returning a bare error code; a precise inner detail is never replaced by a generic wrapper.
- `PbpDiagnostics.SetDetailIfEmpty` was added for the outer structure parsers.
- `Open` semantics changed: a corrupt block no longer makes the container unopenable. This is a behavioural change for callers that treated `CorruptFile` as the signal for a bad block; check `IsoSize == 0` or let `ExtractTo` report the failure.

### 1.1.6

- A block is now accepted as soon as it has produced one full 16-sector block; inflation no longer parses bytes that follow it. Writer padding, the next stream's first bytes when an index length overstates a block, and an unfinished deflate stream therefore stop producing bogus `DecompressionError` failures ("broken uncompressed block", "Unknown block type 6/7", "Encountered invalid codelength 0", "Illegal rep dist code", and similar) once the block itself was complete. This matches the popstation/PSX2PSP/iPoPS reference readers, which stop when the output is full.
- A compressed block is read up to the next index entry's offset when that offset is later than the entry's declared length, so a writer that under-states a length (a lagging length or a final flush not included in the index) no longer fails with a short stream.
- A zero-length compressed index entry is rejected as corrupt instead of reading the following block's stream as this block, which would silently shift the extracted image.
- The `.NET` zlib fallback accepts a stream that throws at its unfinished tail after producing the full block, matching the SharpZipLib path.
- Block failure diagnostics now record both the index length (`length=`) and the number of bytes actually read (`read=`), and a short block reports how many bytes it produced of the expected 16-sector block.
- No public API changes.

### 1.1.5

- Multi-gigabyte PBPs are supported end to end: the PSAR base and every per-disc position are widened to 64-bit before arithmetic, so a later disc beyond the signed 32-bit boundary no longer seeks to a negative offset or fails with a bogus I/O error.
- Disc positions are checked against the stream length before the first read. A truncated multi-disc PBP now returns `PbpError.TruncatedPsar` instead of seeking past the end or producing a partial BIN.
- Blocks rejected by SharpZipLib are retried with the runtime's .NET `DeflateStream`/`ZLibStream`; a block is accepted only when it expands to exactly one complete 16-sector block.
- The computed SFO section size is clamped without an unchecked cast, so a corrupt data-table size cannot wrap the public `SfoData.Size` value.
- No public API changes.

### 1.1.4

- Blocks whose raw deflate stream never sets BFINAL (a writer that flushed with `Z_SYNC_FLUSH` instead of finishing the stream) now extract: the raw inflater is driven directly so a full block is accepted even though the stream never reports finished, while a block cut short still fails instead of yielding partial data.
- The decompressed block buffer is bounded to exactly one 16-sector block, so a stream that expands past it is rejected instead of shifting every later block in the extracted image.
- A stored index entry that declares zero bytes is rejected as a corrupt index instead of silently writing no data for that block.

### 1.1.3

- `PbpDiagnostics` now records the underlying OS error text when an open or extraction fails with `PbpError.IoError` (locked file, failing disk, no free space), so the bare error code can be diagnosed from logs and bug reports.
- Cue-sheet write failures record the failing path and OS error too.

### 1.1.2

- A disc whose volume descriptor declares zero sectors no longer extracts an empty BIN and reports success; every index entry is written when the size is unknown.
- Extraction stops once the declared ISO size is reached, so trailing index-area data is not read as image data.
- `ExtractToBinCue` deletes the partial BIN when extraction fails or is cancelled, and `EndOfStreamException` is reported as `PbpError.TruncatedPsar`.
- SFO string values are bounded by the bytes left in the file, so a corrupt entry length cannot drive a huge allocation.
- `PbpFile`/`PbpDiscInfo`/`PbpDiagnostics`/`CueSheetWriter` documented, and `PbpHeader`'s header size comment corrected to 40 bytes.

### 1.1.1

- Packaging/documentation release: XML docs, README and icon shipped with the package.

### 1.1.0

- API refactor into `PBPSharp` and `PBPSharp.Models`, with the SFO models (`SfoData`, `SfoEntry`), `PbpHeader` and the per-disc TOC exposed publicly.

## License

PBPSharp is released under the [MIT license](https://github.com/purelogiccode/CHDStudio).
