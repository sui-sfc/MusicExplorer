# MusicExplorer

[日本語](README.md) | **English**

A Windows desktop application that **safely organizes messy music collections into clean, deterministic folder hierarchies** using audio tags and technical specs (DSD / Hi-Res / Lossless / Lossy). Built on the same safety-first philosophy as [PhotoExplorer](https://github.com/sui-sfc/PhotoExplorer) (DRY_RUN first, never overwrite, SHA-256 verification, full SQLite operation journal & Undo, fast library browsing), with first-class support for **audiophile workflows** such as placing album cover art in the album folder, tracking/renaming/exporting lyrics files, and preserving CUE sheets, ripping logs, and booklets.

---

## Key Features

- **Zero external dependencies, full audiophile format support** — Reads **DSD** (`.dsf`, `.dff`: DSD64–DSD512), **Hi-Res & Lossless** (`.flac`, `.wav`, `.alac`/`.m4a`, `.aiff`, `.wv`, `.ape`, `.tak`, `.tta`), and **Lossy** (`.mp3`, `.aac`, `.ogg`, `.opus`, `.wma`) directly via pure-C# ATL.NET (MIT).
- **Album cover art in the album folder** — Automatically carries over external artwork (`cover.*`, `folder.*`, `front.*`, `back.*`, `booklet*.*`, `obi.*`, etc.) into the destination album folder. For albums without external cover art, automatically extracts embedded front artwork and writes `cover.jpg` / `cover.png` (or `folder.*`, customizable) right beside the tracks.
- **Lyrics sidecar tracking, rename & export** — Moves/copies per-track lyrics files (`.lrc`, matching `.txt`, `.srt`, `.vtt`, `.krc`) alongside each track and automatically renames them to match when a filename template is used. Optionally exports embedded lyrics (synced SYLT → `.lrc`, unsynced USLT → `.txt`) for DAPs and network streamers that require sidecar lyrics.
- **CUE sheets, ripping logs & booklets** — Safely transfers `.cue`, EAC/XLD/dBpoweramp `.log`, `.accurip`, `.md5`, `.sfv`, `.ffp`, `.pdf`, `info.txt`, and `.m3u8` files per album folder, while guarding against ambiguous flat folders containing mixed albums.
- **DRY_RUN preview, never overwrite & full Undo (plus opt-in fast direct move)** — Preview every planned path before touching disk. Identical files are skipped, collisions get `_001` suffixes, copies are SHA-256 verified, and every operation (including exported `cover.jpg` and `.lrc` files) is journaled in SQLite for safe one-click Undo. Advanced users can also opt into **In-place direct MOVE** (zero-copy rename inside the same root folder on the same volume) and **Fast cross-volume MOVE** (skips SHA-256 re-read verification and `fsync`, at your own risk).
- **Audio Player (DAP) Multi-Storage Sync, Copy & Move** — Automatically detects connected MTP/WPD players (Walkman, Astell&Kern, FiiO, HiBy, Shanling, etc.), USB removable drives, and manually registered folders. Scans multiple storages (`Internal` + `microSD`) together against your PC library, explicitly highlights transferred tracks across the Player, Library, and Files tabs (with storage badges like `Internal`, `microSD`, or `Internal + microSD` for cross-storage duplicates), copies or directly moves tracks (+ lyrics & cover art) from internal storage to PC or microSD without overwriting, and transfers untransferred tracks to your player.
- **Audiophile Library & Statistics** — Browse your organized tracks with album art thumbnails, quality badges (`DSD64`, `HI-RES`, `FLAC`, etc.), technical specs (sample rate, bit depth, ReplayGain, DR), and an integrated **Lyrics viewer**, plus rich charts for artists, genres, formats, quality tiers, sample-rate/bit-depth specs, labels, and companion coverage.

---

## Building & Testing

```bash
dotnet build MusicExplorer.sln -c Release
dotnet test MusicExplorer.Tests/MusicExplorer.Tests.csproj -c Release
dotnet publish MusicExplorer/MusicExplorer.csproj -c Release -o publish
```

---

## License

[MIT License](LICENSE) — Copyright (c) 2026 sui-sfc. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party licenses.
