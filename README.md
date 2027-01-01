<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/hero-dark.png">
  <img src=".github/readme/hero-light.png" alt="Nagi: a calm home for your music. The Nagi window with the library's song list, the Up Next pane and the player.">
</picture>

<p align="center">
  <a href="https://github.com/Anthonyy232/Nagi/releases/latest"><img src="https://img.shields.io/github/v/release/Anthonyy232/Nagi?style=flat-square" alt="Latest release"></a>
  <a href="https://github.com/Anthonyy232/Nagi/releases"><img src="https://img.shields.io/github/downloads/Anthonyy232/Nagi/total?style=flat-square" alt="Total downloads"></a>
  <a href="https://github.com/Anthonyy232/Nagi/actions/workflows/checks.yml"><img src="https://img.shields.io/github/actions/workflow/status/Anthonyy232/Nagi/checks.yml?style=flat-square&label=CI" alt="CI"></a>
  <a href="https://crowdin.com/project/nagi"><img src="https://badges.crowdin.net/nagi/localized.svg" alt="Translated on Crowdin"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Anthonyy232/Nagi?style=flat-square" alt="License"></a>
</p>

<p align="center">
  <a href="https://apps.microsoft.com/detail/9P1V1PPML3QT"><img src="https://img.shields.io/badge/Microsoft%20Store-111111?style=for-the-badge" alt="Microsoft Store"></a>
  <a href="https://github.com/Anthonyy232/Nagi/releases/latest"><img src="https://img.shields.io/badge/GitHub%20Releases-111111?style=for-the-badge&logo=github&logoColor=white" alt="GitHub Releases"></a>
  <a href="https://anthonyy232.github.io/Nagi/"><img src="https://img.shields.io/badge/Website-111111?style=for-the-badge" alt="Website"></a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-library-dark.png">
  <img src=".github/readme/feature-library-light.png" alt="01. Your folders, your library. The Albums page with a grid of album covers.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-lyrics-dark.png">
  <img src=".github/readme/feature-lyrics-light.png" alt="02. Lyrics, in time. Synced lyrics with the current line highlighted.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-color-dark.png">
  <img src=".github/readme/feature-color-light.png" alt="03. Color from the cover. Three player bars, each tinted by its album art.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-insights-dark.png">
  <img src=".github/readme/feature-insights-light.png" alt="04. Every play, remembered. The Insights page with listening time, top songs and top artists.">
</picture>

## Moving to Nagi 3

**Nagi 3 starts with an empty library.** Before updating, save a 2.x backup outside the app and export any playlists you want to keep as M3U files. A 2.x backup requires a compatible 2.x installation. Windows can remove both profiles when you uninstall or reset the package.

**Already updated from 2.9?** If your previous database is still on this PC, choose **Export Nagi 2.9 data…** on the welcome screen or in Settings. Pick a private folder outside the app. Nagi reads a copy of the old database and saves a new folder containing your file paths and listening activity. It leaves the original database and your music files in place.

1. Open `Folders.txt` and add those music folders to Nagi 3. Wait for the scan to finish.
2. In Settings, find **Import & Export Playlists** and import the exported M3U8 files. Songs match by file path. Favorites become a regular playlist. Play counts and listening history are saved as JSON Lines for your records and cannot be imported into Nagi 3.

The export includes only paths with a drive letter. It skips UNC paths, server tracks and smart playlists. Reconnect your servers to sync their playlists, sign in to Last.fm or ListenBrainz again and choose your settings. Your queue, preferences and downloaded packs stay in the previous profile.

Use a Nagi 3 backup to restore your new library and settings. Back up your music separately. Nagi backups exclude audio files and sign-in credentials.

## Adding your music

On first launch Nagi asks where your music is: add one or more folders and it scans them into the library, then keeps it up to date as files change. It plays MP3, FLAC, AAC, OGG, WAV, AIFF, APE, DSD, M4A, WMA, WavPack and more. Add or remove folders later, or connect your own Navidrome, OpenSubsonic or Jellyfin (10.11 or later) server, on the Folders page.

You can search without accents. For example, typing `Bjork` finds Björk. Your tags and saved smart playlist rules stay the same.

## Online services

Nagi stays offline unless you add a server or turn on an online service in Settings: Last.fm and ListenBrainz scrobbling, Discord Rich Presence, artist images and album covers, and online lyrics. All are off by default, and the [privacy policy](PRIVACY.md) lists what each one sends.

## Install

Windows 10 (version 1809 or later) or Windows 11, on x64 or ARM64.

- **Microsoft Store:** [get Nagi](https://apps.microsoft.com/detail/9P1V1PPML3QT). It updates through the Store.
- **GitHub:** install `Nagi.appinstaller` from the [latest release](https://github.com/Anthonyy232/Nagi/releases/latest), so Nagi updates itself.

## Translations

Nagi is translated on [Crowdin](https://crowdin.com/project/nagi). Join the project to add or improve a language; no code changes are needed.

## Feedback

Report bugs in [issues](https://github.com/Anthonyy232/Nagi/issues) and suggest features in [Discussions](https://github.com/Anthonyy232/Nagi/discussions).

## License

Copyright (c) 2025-2026 Anthony La.

Nagi is free software, licensed under the [GNU General Public License v3.0](LICENSE) only, and comes with no warranty.
