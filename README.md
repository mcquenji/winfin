<p align="center"><img src="assets/icon-256.png" width="128" height="128" alt="Winfin icon"></p>

<h1 align="center">Winfin</h1>
<p align="center">A fast, beautiful Jellyfin app for Windows, made with anime fans in mind.<br>
<a href="https://winfin.mcquenji.dev"><b>Download / install</b></a></p>

> [!WARNING]
> **This project was entirely vibe coded.** Every line of code, every script, the icon, the website and this README
> were written by an AI coding agent (Claude, via Claude Code) from high-level prompts. A human steered and tested it
> but did not hand-write or review the code line by line. Treat it accordingly: expect rough edges, read the code
> before trusting it with anything important, and please file issues.

## What you get

- **Smooth playback, every time.** Your PC does the heavy lifting, so videos start instantly in their original quality, even when your server is small, busy or has no graphics card.
- **Anime subtitles done right.** Fansub styling, signs, karaoke and special fonts look exactly as the subbers intended. Winfin picks the full dialogue track instead of "Signs & Songs" for you.
- **Your languages, your order.** Rank the audio and subtitle languages you like (e.g. Japanese audio, English subtitles). *Smart* mode turns subtitles on automatically when the audio is in another language: Japanese audio gets English subtitles, English audio only gets signs.
- **It remembers your choices.** Switch to a different subtitle track once, and the rest of the series uses it too.
- **Missing subtitles? Found for you.** If an episode has no subtitles in your language, Winfin searches subtitle sites (Jimaku, OpenSubtitles, SubDL, or your server's own plugins), adds the best match and saves it to Jellyfin so every device gets it. You can also search by hand.
- **Binge-friendly.** Skip intros, recaps, credits and ads with one click or automatically, and the next episode starts on its own.
- **Collections.** See what else belongs to a movie's collection right on its page, and play a whole collection back to back.
- **Find it, play it.** Results drop down while you type; open one, or press its play button to start watching right away.
- **Pick up where you left off.** Progress and watched status sync with Jellyfin, so you can continue on any device.
- **Feels like Windows.** Clean Fluent design with light and dark mode, seek previews, chapters, keyboard shortcuts and fullscreen. Sign in with your password or a Quick Connect code.
- **Always up to date.** Winfin updates itself whenever a new version is released.

<details>
<summary><b>Under the hood</b> (for the curious)</summary>

- Playback uses libmpv through its Direct3D 11 render API, drawn into a WinUI `SwapChainPanel`, with zero-copy d3d11va hardware decoding (NVDEC / software as fallback).
- Everything is direct-played (`/Videos/{id}/stream?static=true`). The server never transcodes, remuxes, burns in or extracts subtitles. mpv reads embedded subtitles and fonts straight from the file.
- libass for ASS/SSA. PGS, VobSub, DVB, SRT, WebVTT and external subtitles stored in Jellyfin are supported too.
- Skip buttons use Jellyfin media segments (server 10.10+ / 12.x). Seek previews use Jellyfin trickplay images.
- Downloaded subtitles are uploaded with `POST /Videos/{id}/Subtitles` (needs the user's subtitle-management permission), or downloaded server-side for Jellyfin providers.

</details>

## Install

[Download Winfin for Windows 10/11 x64](https://github.com/mcquenji/winfin/releases/latest/download/McQuenji.Winfin-win-Setup.exe),
run the installer and sign in to your Jellyfin server. The installer is unsigned, so Windows SmartScreen may show a warning.
You no longer need PowerShell or a trusted certificate.

**Moving from MSIX?** Close Winfin and run the new installer once. Open the new copy **before uninstalling the old one**.
On first launch, Winfin imports the old settings if they are newer than any local settings. Check your preferences before
removing the MSIX copy. You may need to sign in again and re-enter subtitle credentials. MSIX cannot switch itself to Velopack.

Winfin checks GitHub Releases on startup and downloads new versions in the background. Restart from the update prompt
or let Winfin apply the update next time you open it. Settings lets you disable startup checks or check manually.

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
dotnet build src/Winfin -c Debug
dotnet run --project tests/Playback  # tests autoplay with the pinned libmpv, no server required
pwsh build/pack.ps1                 # self-contained Velopack installer and updates in artifacts/releases
```

Development builds skip update checks. `build/generate-icons.ps1` regenerates icons from `assets/icon.svg` (needs Microsoft Edge).

## Releases

Every push to `main` runs [.github/workflows/release.yml](.github/workflows/release.yml). It bumps `version.txt`,
updates `CHANGELOG.md` from Conventional Commits and tags `vX.Y.Z` using [commit-and-tag-version](https://github.com/absolute-version/commit-and-tag-version).
After testing playback and building the installer, it pushes the tag, publishes the installer and Velopack feed on GitHub Releases,
and deploys the download page to GitHub Pages (`winfin.mcquenji.dev`). The previous full package provides the base for a delta when available.

Use conventional commit messages (`feat:`, `fix:`, `perf:`, …) so the changelog stays meaningful.

## Architecture

```
src/Winfin
├─ Player/Mpv      libmpv P/Invoke, event loop, D3D11 SwapChainPanel renderer
├─ Player          track model + language-preference track selector
├─ Jellyfin        hand-written REST client + DTOs (System.Text.Json source-gen)
├─ Subtitles       providers (Jellyfin, Jimaku, OpenSubtitles, SubDL), archive unpacking, scoring, auto-download
├─ Core            settings, secrets (Windows Credential Locker), languages, logging
├─ Services        self-update via Velopack and GitHub Releases
└─ Views           WinUI 3 pages (home, library, item, search, player, settings)
```

Winfin is an unofficial client and is not affiliated with the Jellyfin project. libmpv is LGPL/GPL licensed. See
[mpv-player/mpv](https://github.com/mpv-player/mpv) and [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake).
