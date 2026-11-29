<p align="center"><img src="assets/icon-256.png" width="128" height="128" alt="Winfin icon"></p>

<h1 align="center">Winfin</h1>
<p align="center">A fast, Fluent (WinUI 3) Jellyfin client for Windows, built on mpv.<br>
<a href="https://winfin.mcquenji.dev"><b>Download / install</b></a></p>

> [!WARNING]
> **This project was entirely vibe coded.** Every line of code, every script, the icon, the website and this README
> were written by an AI coding agent (Claude, via Claude Code) from high-level prompts. A human steered and tested it
> but did not hand-write or review the code line by line. Treat it accordingly: expect rough edges, read the code
> before trusting it with anything important, and please file issues.

## Features

**Playback (mpv, direct play only, light on the server)**
- libmpv embedded through its **Direct3D 11 render API** into a WinUI `SwapChainPanel`. Frames are decoded with
  **d3d11va on the same GPU device** (zero-copy), with automatic fallback to NVDEC/copy-back/software.
- Every file is **direct-played** from `/Videos/{id}/stream?static=true`. The server never transcodes, remuxes, burns
  in or extracts subtitles. Embedded subtitles and fonts are read by mpv straight from the container.
- Large read-ahead cache (configurable) so slow servers don't stall playback.
- High-quality scaling profile, debanding, optional smooth motion (display-resample + interpolation).
- Trickplay seek previews, chapter markers, skip intro/recap/credits/preview (Jellyfin media segments, server 10.10+/12.x),
  auto-skip, up-next countdown, previous/next episode, playback speed, volume boost to 150 %, stats overlay, screenshots.
- Progress, pause and track changes are reported to Jellyfin (resume, Next Up and watched state stay in sync).

**Subtitles (anime-first)**
- Full ASS/SSA typesetting via libass, with MKV-embedded fonts. Also PGS, VobSub, DVB, SRT, WebVTT and external subtitles stored in Jellyfin.
- **Ordered language preferences** for audio and subtitles, plus subtitle modes: *Smart* (subtitles only when you don't
  understand the audio), *Always*, *Only forced / signs & songs*, *File default*, *Off*.
- Prefers full dialogue over *Signs & Songs* tracks, styled ASS over SRT, avoids SDH. All of these can be toggled.
- **Remembers your track choice per series**, so switching to e.g. "Dialogue [Group]" carries over to the next episodes.
- Secondary subtitles, subtitle delay, size, position, and ASS style override.
- **Subtitle downloads** from Jellyfin's server providers (e.g. OpenSubtitles plugin), **Jimaku** (anime),
  **OpenSubtitles.com** and **SubDL**: manual search, plus **automatic download** when your preferred language is missing.
  Downloads are **uploaded to Jellyfin** so every client gets them (needs subtitle-management permission).

**Library**
- Home (continue watching, next up, recently added per library), library grids with sort/filter/genre, favourites,
  search, series → seasons → episodes, cast & crew, similar items, media info, mark watched/favourite.
- Sign in with username/password or **Quick Connect**.

## Install

```powershell
irm https://winfin.mcquenji.dev/install.ps1 | iex
```

The script trusts the self-signed package certificate once (admin prompt), then installs through the
`.appinstaller` feed, so Windows checks for updates on every launch. *Settings → Updates* can also install them in-app.

## Keyboard shortcuts (player)

| Key | Action | Key | Action |
| --- | --- | --- | --- |
| Space / K | Play / pause | F, F11, Alt+Enter | Fullscreen |
| ← / → | Seek 5 s (Shift: 1 s) | Ctrl + ← / → | Previous / next chapter |
| J / L | Seek by *Seek step* | 0 – 9 | Jump to 0 % – 90 % |
| ↑ / ↓, wheel | Volume | M | Mute |
| S / A | Cycle subtitles / audio | V | Toggle subtitle visibility |
| Z / X | Subtitle delay −/+ 100 ms | [ / ] / Backspace | Speed −/+ / reset |
| N / P | Next / previous episode | I | Statistics |
| , / . | Frame step back / forward | Ctrl+S | Screenshot (Pictures\Winfin) |
| Esc | Leave fullscreen / close player | | |

## Building

Requirements: Windows 10/11 x64, .NET SDK 10, 7-Zip (for extracting libmpv).

```powershell
pwsh build/fetch-libmpv.ps1        # downloads the pinned libmpv-2.dll (not committed, ~120 MB)
dotnet build src/Winfin/Winfin.csproj -c Debug -p:WindowsPackageType=None   # unpackaged dev build
# signed MSIX:
dotnet publish src/Winfin/Winfin.csproj -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true `
  -p:PackageCertificateKeyFile=<pfx> -p:PackageCertificatePassword=<password>
```

`build/generate-icons.ps1` regenerates all icon assets from `assets/icon.svg` (needs Microsoft Edge).

## Releases

Every push to `main` runs [.github/workflows/release.yml](.github/workflows/release.yml), which:
1. uses [commit-and-tag-version](https://github.com/absolute-version/commit-and-tag-version) to bump `version.txt`,
   update `CHANGELOG.md` from **Conventional Commits**, and tag `vX.Y.Z`,
2. builds and signs the MSIX and publishes a GitHub release,
3. deploys the landing page, `Winfin.appinstaller` and the MSIX to GitHub Pages (`winfin.mcquenji.dev`).

Use conventional commit messages (`feat:`, `fix:`, `perf:`, …) so the changelog stays meaningful.

## Architecture

```
src/Winfin
├─ Player/Mpv      libmpv P/Invoke, event loop, D3D11 SwapChainPanel renderer
├─ Player          track model + language-preference track selector
├─ Jellyfin        hand-written REST client + DTOs (System.Text.Json source-gen)
├─ Subtitles       providers (Jellyfin, Jimaku, OpenSubtitles, SubDL), archive unpacking, scoring, auto-download
├─ Core            settings, secrets (Windows Credential Locker), languages, logging
├─ Services        self-update via App Installer
└─ Views           WinUI 3 pages (home, library, item, search, player, settings)
```

Winfin is an unofficial client and is not affiliated with the Jellyfin project. libmpv is LGPL/GPL licensed. See
[mpv-player/mpv](https://github.com/mpv-player/mpv) and [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake).
