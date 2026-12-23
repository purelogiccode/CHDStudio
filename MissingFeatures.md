# Missing Features and Remaining Tasks

_Last updated: 2026-12-22_

This file tracks features and follow-ups that are not yet implemented in CHD Studio.
The current application version is **3.23.0**; the `release_3.23.0` release is prepared from `master`.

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

## Release follow-ups

No release follow-ups remain for 3.23.0; follow the routine in
[`docs/14-release-and-deployment.md`](docs/14-release-and-deployment.md) for future releases.
