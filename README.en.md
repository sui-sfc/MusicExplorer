# MusicExplorer

[日本語](README.md) | **English**

A Windows / macOS desktop application that **safely organizes messy music collections into clean, deterministic folder hierarchies** using audio tags and technical specs (DSD / Hi-Res / Lossless / Lossy). Built on the same safety-first philosophy as [PhotoExplorer](https://github.com/sui-sfc/PhotoExplorer) (DRY_RUN first, never overwrite, SHA-256 verification, full SQLite operation journal & Undo, fast library browsing), with first-class support for **audiophile workflows** such as placing album cover art in the album folder, tracking/renaming/exporting lyrics files, and preserving CUE sheets, ripping logs, and booklets.

---

## Key Features

- **Zero external dependencies, full audiophile format support** — Reads **DSD** (`.dsf`, `.dff`: DSD64–DSD512), **Hi-Res & Lossless** (`.flac`, `.wav`, `.alac`/`.m4a`, `.aiff`, `.wv`, `.ape`, `.tak`, `.tta`), and **Lossy** (`.mp3`, `.aac`, `.ogg`, `.opus`, `.wma`) directly via pure-C# ATL.NET (MIT).
- **Album cover art in the album folder** — Automatically carries over external artwork (`cover.*`, `folder.*`, `front.*`, `back.*`, `booklet*.*`, `obi.*`, etc.) into the destination album folder. For albums without external cover art, automatically extracts embedded front artwork and writes `cover.jpg` / `cover.png` (or `folder.*`, customizable) right beside the tracks.
- **Lyrics sidecar tracking, rename & export** — Moves/copies per-track lyrics files (`.lrc`, matching `.txt`, `.srt`, `.vtt`, `.krc`) alongside each track and automatically renames them to match when a filename template is used. Optionally exports embedded lyrics (synced SYLT → `.lrc`, unsynced USLT → `.txt`) for DAPs and network streamers that require sidecar lyrics.
- **CUE sheets, ripping logs & booklets** — Safely transfers `.cue`, EAC/XLD/dBpoweramp `.log`, `.accurip`, `.md5`, `.sfv`, `.ffp`, `.pdf`, `info.txt`, and `.m3u8` files per album folder, while guarding against ambiguous flat folders containing mixed albums.
- **DRY_RUN preview, never overwrite & full Undo (plus opt-in fast direct move)** — Preview every planned path before touching disk. Identical files are skipped, collisions get `_001` suffixes, copies are SHA-256 verified, and every operation (including exported `cover.jpg` and `.lrc` files) is journaled in SQLite for safe one-click Undo. Advanced users can also opt into **In-place direct MOVE** (zero-copy rename inside the same root folder on the same volume) and **Fast cross-volume MOVE** (skips SHA-256 re-read verification and `fsync`, at your own risk).
- **Audio Player (DAP) Multi-Storage Sync, Copy & Move** — Automatically detects connected MTP/WPD players (Walkman, Astell&Kern, FiiO, HiBy, Shanling, etc.), USB removable drives, and manually registered folders. Scans multiple storages (`Internal` + `microSD`) together against your PC library, explicitly highlights transferred tracks across the Player, Library, and Files tabs, copies or directly moves tracks from internal storage to PC or microSD, and transfers untransferred tracks with **Off Vocal / TV Size exclusion**, **on-the-fly DAP baseline JPEG artwork optimization**, **free-space capacity simulation & multi-storage auto-split**, and **relative-path `.m3u8` playlist conversion**.
- **Tag Enrichment, Notation Cleanup & Auto-Lyrics Download** — Built-in **Tag & Lyrics Manager** tailored for Japanese anime/game soundtracks and audiophile libraries (all batch edits are previewed and backed by SQLite Tag Undo):
  - **Composer / Arranger / Lyricist Credits** — Fetches per-track `Composer`, `Arranger`, `Lyricist`, `Conductor`, label, catalog number, and cover art from **MusicBrainz** (preferring Japanese primary aliases) and **VocaDB**, plus an offline **Credit Text Parser** for pasting VGMdb Notes / official booklet credits.
  - **Notation & CV Variant Unification** — Automatically detects Japanese name spacing variants (`神前 暁` vs `神前暁`) and character/voice-actor CV variants (`Character (CV.VoiceActor)` vs `VoiceActor`) across Artist, AlbumArtist, Composer, Arranger, and Lyricist, unifying tags in bulk and saving rules to `mappings.json`.
  - **AlbumArtist Split & Various Artists Cleanup** — Flags albums with inconsistent `AlbumArtist` tags (which split albums in players/DAPs) or generic `Various Artists`, suggesting unified artists, composers, or series titles.
  - **Automatic Lyrics Download (LRCLIB)** — Batch-downloads synced `.lrc` (or plain `.txt`) lyrics from LRCLIB next to each track without overwriting (with optional embedding).
- **Library Health Diagnostics & Quality Hygiene** — Built-in **Health & Quality** tab:
  - **Quality-Tier Duplicate Pruning** — Finds same-song multi-quality copies (e.g., old MP3 vs FLAC / Hi-Res) with configurable cutoff policies (default keeps both CD Lossless and Hi-Res/DSD while pruning Lossy copies to Recycle Bin or Trash).
  - **Album Integrity Checker & CUE Auto-Rewrite** — Flags missing track numbers, low-resolution or progressive-JPEG covers, and broken `.cue` references; automatically updates `FILE "..."` entries in destination `.cue` sheets when tracks are renamed.
  - **Series / Work (`Grouping` / `{series}`) & Mojibake Repair** — Bulk-assigns anime/game series titles for cross-album browsing and repairs Shift-JIS/UTF-8 mojibake tags with Undo.
  - **EBU R128 ReplayGain Batch Analysis** — Losslessly computes and writes track & album ReplayGain tags (`REPLAYGAIN_TRACK_GAIN` / `REPLAYGAIN_ALBUM_GAIN`) with Undo.
- **Audiophile Library & Statistics** — Browse your organized tracks with album art thumbnails, quality badges (`DSD64`, `HI-RES`, `FLAC`, etc.), technical specs (sample rate, bit depth, ReplayGain, DR), composer/arranger/lyricist credits, Series & Off-Vocal filters, and an integrated **Lyrics viewer**, plus rich charts for artists, genres, formats, quality tiers, sample-rate/bit-depth specs, labels, composers, arrangers, and companion coverage.
  - **Album view (default)** — Built for libraries of thousands of tracks: the Library shows one card per album (toggle 「アルバムごとに表示」 for one card per track). Double-click or press Enter on an album to open its track list; use 「アルバム一覧へ戻る」 or Backspace to go back. Per-disc folders such as `Disc 1` / `CD2` are merged into one album. The artist, album, series, and genre filters jump to matching entries as you type.
  - **Inline tag editing** — Select a track or album and edit title, artist, album artist, album, year, genre, series, composer, arranger, lyricist, label, and catalog number in the 「タグ編集」 (Edit tags) tab on the right, or right-click a card → 「タグを編集」. Selecting an album applies the entered values to every track (fields whose values differ across tracks are left unchanged unless you type a value). Previous tags are saved, so the edit can be undone from the 「タグ整備・歌詞」 tab. 「タグ整備で開く」 opens the Tag tools tab with that album selected (online credit lookup and more).

---

## Building & Testing

```bash
dotnet build MusicExplorer.sln -c Release
dotnet test MusicExplorer.Tests/MusicExplorer.Tests.csproj -c Release
dotnet publish MusicExplorer/MusicExplorer.csproj -c Release -o publish
```

### macOS

Runs on macOS 15 or later (Apple silicon and Intel). Download `MusicExplorer-macos-arm64.zip` (Apple silicon) or `MusicExplorer-macos-x64.zip` (Intel) from [Releases](https://github.com/sui-sfc/MusicExplorer/releases/latest). The app is not notarized, so on first launch press "Done", then choose System Settings → Privacy & Security → "Open Anyway". MTP players are not supported on macOS; use USB mass storage mode or the SD card.

To build it yourself on a Mac, run `MusicExplorer.Mac/macos/build-app.sh`.

---

## License

[MIT License](LICENSE) — Copyright (c) 2026 sui-sfc. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party licenses.
