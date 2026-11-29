<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/hero-dark.png">
  <img src=".github/readme/hero-light.png" alt="Nagi: a calm home for your music. A fast, private music player for your local library on Windows, shown with the library, the Up Next pane and the player.">
</picture>

<p align="center">
  <a href="https://github.com/Anthonyy232/Nagi/releases/latest"><img src="https://img.shields.io/github/v/release/Anthonyy232/Nagi?style=flat-square" alt="Latest release"></a>
  <a href="https://github.com/Anthonyy232/Nagi/releases"><img src="https://img.shields.io/github/downloads/Anthonyy232/Nagi/total?style=flat-square" alt="Total downloads"></a>
  <a href="https://github.com/Anthonyy232/Nagi/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/Anthonyy232/Nagi/build.yml?style=flat-square&label=CI" alt="CI"></a>
  <a href="https://crowdin.com/project/nagi"><img src="https://badges.crowdin.net/nagi/localized.svg" alt="Crowdin"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Anthonyy232/Nagi?style=flat-square" alt="License"></a>
</p>

<p align="center">
  <a href="https://apps.microsoft.com/detail/9P1V1PPML3QT"><b>Get Nagi from the Microsoft Store</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Anthonyy232/Nagi/releases/latest"><b>Download from GitHub</b></a>
  &nbsp;·&nbsp;
  <a href="https://anthonyy232.github.io/Nagi/"><b>Website</b></a>
</p>

Windows 10 (1809 or later) or Windows 11, on x64 or ARM64. The Store version updates through the Store. From GitHub, install `Nagi.appinstaller` from the latest release so it updates itself. More on the [website](https://anthonyy232.github.io/Nagi/).

Nagi plays the music already on your computer, and can stream from your own Navidrome or Jellyfin server. Point it at your folders and it builds and maintains the library, plays almost any format through LibVLC, and stays offline unless you add a server or turn on an online service. The [privacy policy](PRIVACY.md) lists what each service sends.

## Using Nagi

On first launch Nagi asks where your music is: add one or more folders and it scans them into the library. Add or remove folders later, or add a Navidrome or Jellyfin server, on the Folders page.

Browse by songs, folders, playlists, artists, albums or genres, and open Up Next from the player to see and reorder the queue. Right-click a song for more actions.

Settings is grouped into:

- **Appearance**: theme, language, window backdrop, colors from album art, song list columns, and which pages the navigation shows.
- **Player Management**: volume normalization, WASAPI exclusive output and the output device, fades, and how Nagi starts, minimizes and hides to the tray.
- **Data Management**: how artist and genre tags are split, online metadata and lyrics sources, romanization packs, playlist import and export, and backup and restore.
- **Integrations**: Last.fm, ListenBrainz and Discord Rich Presence.

## Features

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-library-dark.png">
  <img src=".github/readme/feature-library-light.png" alt="01. Your folders, your library. The Albums page with twelve albums.">
</picture>

**Library**

- Folder-based library that rescans automatically when files change.
- Streaming from your own Navidrome or other OpenSubsonic server, or Jellyfin 10.11 and later, alongside your local music. Favorites and play counts sync both ways, the server's playlists show up read-only next to yours, and lyrics stored on the server are used first.
- MP3, FLAC, AAC, OGG, WAV, AIFF, APE, DSD, M4A, WMA, WavPack and more.
- Artists and genres in separate tags stay separate; the split settings also divide several names packed into one tag.
- Sort by title, artist, album, year, or when the files were created or last modified. Artists sort by their ARTISTSORT tags while Ignore Articles When Sorting is on.
- Playlists, rule-based smart playlists, and M3U import and export.
- Smart playlists as custom views: filter and sort by any other tag in your files with the Custom Tag field, and show the playlist in the navigation menu. Run Rescan Metadata once so songs already in the library get their other tags read.
- Favorites (Ctrl+D), stored in Nagi's database without touching your files.
- Searchable listening history and an Insights page.
- Choose which columns song lists show, such as BPM, plays or date added, and open Song Info for a track's tags and file details.

**Playback**

- Up Next pane with reordering, shuffle and repeat. Drop files or folders on the player to queue them without importing.
- Listening mixes: **More Variety** spaces out artists and skips recent plays, **Rediscover** picks songs not heard in 30 days, **Unheard** plays songs you've never played.
- **Play for…** builds a queue that fits a chosen duration.
- Sleep timer: after the current song, at the end of the queue, or after a set time.
- 10-band equalizer with preamp, ReplayGain normalization measured locally, and 0.5× to 2× speed without pitch change.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-lyrics-dark.png">
  <img src=".github/readme/feature-lyrics-light.png" alt="02. Lyrics, in time. Synced lyrics with the current line highlighted.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-color-dark.png">
  <img src=".github/readme/feature-color-light.png" alt="03. Color from the cover. Three player bars, each tinted by its album art.">
</picture>

**Lyrics and appearance**

- Lyrics from `.lrc` and `.ttml` files beside the song, which take precedence, then embedded tags or optional online providers, highlighted word by word when the lyrics time each word. Click a synced line to seek to it.
- Local romanization for Japanese, Korean and Hindi lyrics via downloadable packs.
- Mica, Mica Alt and Acrylic backdrops, with colors taken from the current album art.
- Resizable always-on-top mini-player.
- Full screen (F11, or the button at the right of the player): the album art on its colors beside the lyrics, with the player below. Esc or F11 leaves it.

**Windows integration**

- Tray popup, media keys, system media controls and taskbar thumbnail buttons.
- Jump list entries to shuffle the library or open the mini-player.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/readme/feature-insights-dark.png">
  <img src=".github/readme/feature-insights-light.png" alt="04. Every play, remembered. The Insights page with listening time, top songs and top artists.">
</picture>

**Optional online services** (off by default)

- Last.fm and ListenBrainz scrobbling, with an offline queue.
- Discord Rich Presence, which can hide itself while music is paused.
- Artist images, biographies and album covers from MusicBrainz, Wikipedia, Cover Art Archive, fanart.tv, TheAudioDB, Deezer, Apple Music and Last.fm.
- Lyrics from LRCLIB and NetEase.

## Built with

[.NET 11](https://dotnet.microsoft.com/), [WinUI 3](https://learn.microsoft.com/windows/apps/winui/winui3/), [LibVLCSharp](https://github.com/videolan/libvlcsharp), [EF Core](https://learn.microsoft.com/ef/core/) with SQLite, [ATL](https://github.com/Zeugma440/atldotnet), [libebur128](https://github.com/jiixyj/libebur128), [ModernLrc](https://github.com/Anthonyy232/ModernLrcParser), [ImageSharp](https://github.com/SixLabors/ImageSharp), [Material Color Utilities](https://github.com/albi005/MaterialColorUtilities), [Windows Community Toolkit](https://github.com/CommunityToolkit/Windows), [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon) and [Serilog](https://serilog.net/).

## Building from source

You need Visual Studio 2026 or later with the **.NET Desktop Development** and **Universal Windows Platform development** workloads, and the .NET 11 SDK.

```bash
git clone https://github.com/Anthonyy232/Nagi.git
```

Open `Nagi.sln`, set the platform to `x64` or `ARM64`, and run **Nagi (Package)**. To build and test from a terminal:

```bash
dotnet build Nagi.sln -c Debug -p:Platform=x64
dotnet test --solution Nagi.sln -p:Platform=x64 --no-build
```

Some tests need `ffmpeg` on `PATH`.

## Contributing

Contributions are welcome. Report bugs in [issues](https://github.com/Anthonyy232/Nagi/issues), suggest features in [Discussions](https://github.com/Anthonyy232/Nagi/discussions), and read [AGENTS.md](AGENTS.md) before opening a pull request. Translations are handled on [Crowdin](https://crowdin.com/project/nagi) and need no code changes.

If Nagi is useful to you, you can support it through [GitHub Sponsors](https://github.com/sponsors/Anthonyy232).

## License

Copyright (c) 2025-2026 Anthony La.

Nagi is free software, licensed under the [GNU General Public License v3.0](LICENSE) only, and comes with no warranty.
