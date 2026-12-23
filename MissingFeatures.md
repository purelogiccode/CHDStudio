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
- CD/GD-ROM **Sector Inspector** dialog with LBA/MSF navigation, 2352-byte sector and 2448-byte raw-frame reads, hex/text views, track-table/bounds validation and save actions.
- TOC actions in the Explorer: **Copy TOC** (`ExportToc`) and **Export TOC** (`GenerateTocFileContents`), plus LBA/MSF fields in the Image Info track table.
- Header-only **Quick CHD Info** columns and tooltips in the Convert, Verify, Extract and Recompress file lists (`Chd.ReadHeader`, `Chd.Classify`), including parent-aware child CHD display without opening the parent.
- Explorer inspection cache and preload controls (`ConfigureCache`, `Precache` with a memory limit and fallback status, `FlushReadAhead`), persisted in options.
- Laserdisc details: conversion logs report `LaserDiscEncodingInfo` (FPS, resolution, interlacing, channels, sample rate, frame range and hunk size), and Image Info decodes `AVAV` parameters and `AVLD` VBI records.
- CUE style detector and converter dialog using `CueConverter.MatchCue` and `ConvertCue` for existing `.cue` files.
- Developer **Hunk Viewer** dialog showing map type, codec, raw/compressed lengths and raw stored bytes (`ReadRawHunk`, `GetHunkCompressionType`, `GetHunkCompressedLength`).
- Custom hunk and unit sizes for raw/HDD/DVD conversion (validated centrally; non-raw custom units use the built-in CHDSharp encoder).

## Priority features

None of the previously listed roadmap features remain outstanding.

## Lower-priority / optional

None of the previously listed optional items remain outstanding.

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
   - richer Image Info (flags, IDNT, KEY, CIS, LBA/MSF tracks, AVAV/AVLD laserdisc details);
   - Explorer sector inspector, hunk viewer, TOC export, cache/preload options and quick CHD info;
   - CUE style tools and custom conversion geometry.
3. Copy `WhatsNew.md` byte-for-byte to `docs/WhatsNew.md` and update current-version
   documentation tables as needed.
4. Run the full suite, `node scripts/ci/version.mjs`, and
   `jb inspectcode --output=InspectCode.log CSharp_CHDStudio.sln` (0 warnings/errors).
5. Commit, tag `release_<version>`, push the tag, and let the `Release` workflow
   build the twelve native bundles.
6. Download the CI assets into `CHDStudio/bin/Release/` without deleting anything.

Do not tag until the release checklist above is complete.
