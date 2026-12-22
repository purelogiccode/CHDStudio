# Missing Features and Remaining Tasks

_Last updated: 2026-12-22_

This file tracks features and follow-ups that are not yet implemented in CHD Studio.
The current application version is **3.22.1**; no release tag has been created for the
unreleased work on `master`.

## Recently completed (for context)

These features are already implemented and covered by tests:

- Blank hard-disk CHD creation (size, CHS, templates, optional IDENT metadata, staging and verification).
- Extraction improvements: split BIN/CUE, TOC, GD-ROM Redump CUE/BIN, GDI, raw 2448-byte frames, and CUE style conversion.
- Metadata editor (add/replace/delete/export, atomic CHDSharp rewrite).
- SHA-256 checksum reports alongside SHA-1, CRC-32 and XXH3-64.
- Recompress hunk-size override (`copy -hs`), delta output (`copy -op`), and byte slicing (`copy -isb/-ib`).
- Conversion slicing (raw/HDD/DVD bytes, AVI laserdisc frames) and extraction slicing (raw/HDD/DVD bytes, laserdisc frames).
- Richer Image Info: image flags, ATA IDENTIFY (`IDNT`) decoding, and `KEY`/`CIS` previews.

## Priority features

### 1. CD/GD-ROM sector and frame inspector

Expose CHDSharp's random-access disc reads in the Explorer:

- `ChdFile.ReadSector(lba, ...)` for 2352-byte sector data.
- `ChdFile.ReadSectorMsf(m, s, f, ...)` for BCD MSF addressing.
- `ChdFile.ReadFrame(lba, ...)` for full 2448-byte frames including subcode.
- `CdRomAddress` for LBA/MSF conversion.

Suggested UI: a **Sector Inspector** dialog or Explorer panel with LBA/MSF navigation,
hex/text views, a raw 2448-byte frame toggle, and save-sector/save-frame actions.
Validate addresses against the track table and image bounds.

### 2. TOC export and richer track addressing

- Add a **Copy/Export TOC** action using `ChdFile.ExportToc()` or
  `ChdFile.GenerateTocFileContents(binFileName)`.
- Add LBA and MSF columns/fields to the Image Info track table using track
  `StartFrame` plus `CdRomAddress`.
- Include unit tests for CD and GD-ROM track layouts.

### 3. Quick CHD details in file lists

Use header-only CHDSharp APIs to show CHD information without opening or decoding
the image:

- `Chd.Classify(path, out classification)` for CD/DVD/HDD/GD-ROM type.
- `Chd.ReadHeader` / `Chd.ReadHeaderAsync` for version, hunk size, total size,
  codecs and parent linkage.

Suggested UI: optional columns or tooltips in the Convert/Verify/Extract/Recompress
file lists, or a lightweight "Quick Info" dialog. Keep child CHDs parent-aware in
the display without forcing a full open.

### 4. Explorer caching and preload options

CHDSharp supports larger hunk caches and whole-file preloading:

- `ChdFile.ConfigureCache(int maxHunks)` for a larger decompressed-hunk LRU cache.
- `ChdFile.Precache(long maxBytes)` to load the compressed CHD into memory.
- `ChdFile.FlushReadAhead()` where seeks invalidate read-ahead state.

Suggested UI: choose a cache size or enable an optional "Cache image in memory for
browsing" mode for smaller CHDs, with a clear memory limit and fallback when the
image exceeds it.

### 5. Laserdisc metadata details

- Surface `ChdEncoder.EncodeLaserDisc`'s `LaserDiscEncodingInfo` (FPS, resolution,
  interlacing, channels, sample rate, frame range, hunk size) in conversion logs.
- Decode and display `AVLD`/VBI metadata in Image Info.
- Add tests for the reported laserdisc properties.

## Lower-priority / optional

### 6. CUE style matching and validation

- Add a CUE style detector/validator using `CueConverter.MatchCue(cueText, dbHash)`
  to identify chdman, Redump, or Redump + CATALOG style against a known hash.
- Optionally expose CUE conversion for an existing `.cue` file outside extraction.

### 7. Hunk-level inspection / debugging

- Developer-oriented hunk viewer using `ReadRawHunk`, `GetHunkCompressionType` and
  `GetHunkCompressedLength`.
- Show per-hunk codec, raw/compressed length and map type for troubleshooting
  encoder or corruption reports.

### 8. Additional conversion geometry options

- Consider exposing custom hunk/unit sizes for raw/HDD/DVD creation beyond the
  existing PSP 2048-byte hunk preset and Recompress hunk-size override.
- Only add if needed; keep chdman-compatible defaults and validation central.

## Release follow-ups (not tagged yet)

When preparing the next release:

1. Bump `AssemblyVersion` / `FileVersion` in `CHDStudio/CHDStudio.csproj` and
   `CHDStudio.Tests/CHDStudio.Tests.csproj`.
2. Add the next `WhatsNew.md` section covering:
   - metadata editor and SHA-256 checksum reports;
   - blank hard-disk CHD creation;
   - split BIN/CUE, TOC, GD-ROM Redump CUE/BIN, GDI, raw frames and CUE styles;
   - conversion/extraction/recompression slicing;
   - recompress hunk-size override and delta output;
   - richer Image Info (flags, IDNT, KEY, CIS).
3. Copy `WhatsNew.md` byte-for-byte to `docs/WhatsNew.md` and update current-version
   documentation tables as needed.
4. Run the full suite, `node scripts/ci/version.mjs`, and
   `jb inspectcode --output=InspectCode.log CSharp_CHDStudio.sln` (0 warnings/errors).
5. Commit, tag `release_<version>`, push the tag, and let the `Release` workflow
   build the twelve native bundles.
6. Download the CI assets into `CHDStudio/bin/Release/` without deleting anything.

Do not tag until the release checklist above is complete.
