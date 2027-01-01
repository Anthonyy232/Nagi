# Comparing LibVLC and libmpv in Nagi

**Choose libmpv for Nagi’s next playback engine. Keep LibVLC as the 3.0 default.** Gapless albums and faster control feedback justify the migration work. On this PC, mpv cut FLAC startup from 140 to 73 ms and live EQ response from 1,260 to 280 ms. With Nagi’s queue the gap fell from 200 to 64 ms. With the next file already queued, mpv had no detectable gap and VLC still left 197 ms.

- **While 3.0 ships on VLC, test the small fixes separately.** Adding one omitted plugin restored the three- and six-second raw AAC samples. A shorter cache helped short files and seeks.
- **Keep the prototype opt-in until queue and device tests pass.** The full native build adds 38.4 MiB to the x64 MSIX and 23.7 MiB to ARM64. The remaining release risks are audio at track boundaries, Windows device switching and the provenance of the native build.

This experiment starts at `release/3.0` commit `3cd81106`. It compares the [LibVLC player Nagi ships](../../src/Nagi.Audio.LibVlc) with an [opt-in libmpv player](../../src/Nagi.Audio.Mpv) behind the same [`IAudioPlayer` contract](../../src/Nagi.Core/Playback/IAudioPlayer.cs). The prototype calls the in-process C API. A separate `mpv.exe` would require process supervision and IPC. Signed stream URLs passed as command-line arguments could also become visible to other processes.

[Timing](#responsiveness) · [Smaller VLC fixes](#smaller-changes-to-test-on-libvlc) · [Resource use](#playback-cost-and-distribution) · [Gapless playback](#what-gapless-playback-requires) · [Feature checks](#features-and-regressions) · [Native libraries](#binding-and-native-dependency-audit) · [Reproduce](#reproduce)

## Migration decision

Use the handwritten in-process binding. A full switch should make mpv the only native playback engine in a new build. The opt-in flag here allows direct comparisons and keeps the release package small. Differences in EQ shape, sub-decibel mixer rounding and a few milliseconds on Previous do not justify emulating VLC.

| Owner | Decision and reason |
| --- | --- |
| [Nagi playback service](../../src/Nagi.Core/Playback/MusicPlaybackService.cs#L413) | Keep the playlist, repeat, shuffle, listen history and the three-second Previous rule in one place. mpv can hold a prepared successor while Nagi retains the queue. Replacing the app queue with an mpv playlist would leave edits, stop modes and listen history split across two owners. |
| [Audio adapter](../../src/Nagi.Audio.Mpv/MpvAudioPlayer.cs#L153) | Track the play or pause request while a URL opens. Let mpv’s seek and restart events describe seeks it actually performs. A [command can succeed before the demuxer declines a seek](https://github.com/mpv-player/mpv/blob/v0.42.0/player/playloop.c#L368-L445). Waiting for a restart in that case blocks progress and lyrics. |
| Native client | Give a single worker ownership of the handle, event queue and per-entry state. The benchmark chooses the staging mode and observes the audio clock. The regular player needs neither benchmark telemetry nor a second native process. |
| Build and verification | Select one backend per build and run both through the same contract. A runtime switch would require packaging, supporting and updating both. Flag audible regressions in the runner while reporting the known baseline gaps separately. |

**Before changing the release default**, demonstrate uninterrupted playback through Nagi’s real queue with different track gains and cancellation, verify final samples and volume on physical outputs, and own a maintainable native build. Exercise the packaged UI and media controls on both architectures. Retire the VLC adapter and its demux hints once those checks pass.

## Responsiveness

| Operation in ms | LibVLC | libmpv |
| --- | ---: | ---: |
| Initial player setup | 47.5 (47.0–49.2) | 20.5 (19.6–23.8) |
| Load + play to audio | 139.7 (139.2–140.0) | 72.7 (72.3–75.4) |
| Load + play to first progress | 1293.9 (1293.2–1294.8) | 120.5 (120.2–123.3) |
| Seek to audio | 59.1 (43.4–125.0) | 32.2 (31.8–33.3) |
| Seek to progress at target | 1292.0 (1291.1–1292.4) | 29.6 (29.0–50.6) |
| Previous to audio | 41.2 (40.7–42.8) | 38.8 (38.0–39.8) |
| Previous to progress near zero | 267.1 (266.6–267.7) | 50.4 (50.0–50.6) |
| Live EQ, +6 dB at 1 kHz | 1260 (1260–1260) | 280 (280–280) |
| Flatten EQ and set −6 dB ReplayGain | 1260 (1260–1260) | 300 (300–300) |
| Stop call returns | 10.77 (10.26–11.83) | 1.96 (1.81–2.24) |

Each cell shows the median and min–max in milliseconds for eight fresh processes. Audio means first signal in Windows process loopback. Setup covers initial volume, mute and EQ after service construction. The harness requests exclusive read access to the file immediately after Stop returns.

- Startup progress requires a position of at least 50 ms. Seeking jumps from silence to a tone at second four.
- [Previous](../../src/Nagi.Core/Playback/MusicPlaybackService.cs#L289) restarts the current song after three seconds. The test calls the real playback service during a silent stretch, with a tone at the start.
- EQ latency measures the time to four consecutive 20 ms windows within 0.25 dB of target. A seek between adjustments tests whether the band gain survives a filter reset.

Previous restarted audio in about 40 ms on both engines in a typical run. mpv reported progress sooner. The [player view](../../src/Nagi.Presentation/Player/PlayerViewModel.cs#L692) throttles position updates and also has a 250 ms timer. In a separate four-run probe reading the position every 10 ms, the first reading past 50 ms took 1,119 ms on VLC and 117 ms on mpv. After a seek, the mpv adapter exposes the requested position immediately and confirms progress later. Event timings alone cannot predict when the slider or [lyrics](../../src/Nagi.Presentation/Lyrics/LyricsPageViewModel.cs#L240) move.

Immediately after Stop, the first prototype still held the file in all four checks. The [revised adapter](../../src/Nagi.Audio.Mpv/MpvAudioPlayer.cs#L87) waits for the matching native end event once playback has started. Exclusive reopening succeeded in eight follow-up probes.

Replacing mpv's entire filter list took 80 ms and silenced the test signal for 70–81 ms on each change. The final adapter sends [live gain commands](https://mpv.io/manual/stable/#command-interface-af-command) to ten named FFmpeg filters. [mpv rebuilds the filter graph on reset](https://github.com/mpv-player/mpv/blob/v0.42.0/filters/f_lavfi.c), so the adapter also reapplies changed settings on seek, device selection and new tracks. All eight runs retained the boost across a seek. Neither player showed a detectable EQ dropout in these runs.

**Flat EQ precision mattered.** In a separate test with the ten filters at zero gain, automatic precision lowered quiet 16-bit WAV and AIFF by 2.4 dB and MP2 by 4.6 dB. The MP2 signal had extra zero crossings. Selecting [32-bit floating-point processing](https://ffmpeg.org/ffmpeg-filters.html#equalizer) restored the levels and the expected 1 kHz count. Setting `o=[threads=1]` on this filter graph reduced the FLAC process from 40 threads to 28 in the same test. The measurements here use both changes.

### Smaller changes to test on LibVLC

These x64 experiments used a temporary build and isolated one change at a time. The plugin list and caching defaults are unchanged. The branch also lets Pause act during an open. VLC checks that it can pause before starting a fade to silence.

| Change | Result | What to check next |
| --- | --- | --- |
| Add `--file-caching=100` to the [VLC options](../../src/Nagi.Audio.LibVlc/LibVlcAudioPlayerService.cs#L104) | Restored both one-second tracks. Eight-run medians were 139 ms to start, 40 ms to hear a seek, 1,083 ms to receive seek progress and 199 ms between songs. Live EQ took 360 ms in four runs. | Test slow drives, network shares and underruns before making this the default. |
| Include [VLC's MPEG-4 audio packetizer](https://github.com/videolan/vlc/blob/c3002b8be9/modules/packetizer/mpeg4audio.c) | Copying only `plugins/packetizer/libpacketizer_mpeg4audio_plugin.dll` from the same NuGet package restored the three- and six-second raw AAC files. It adds 66 KiB on x64 and 41.5 KiB on ARM64. Adding the shorter cache too restored the one-second file. | Retest ADTS variants and duration. |
| Omit `:avformat-format` for a mismatched HTTP response | A stream labelled FLAC that delivered MP3 started playing. | Preserve the existing fix for problem MP3 files. Test probing on servers with and without range support. |

## Playback cost and distribution

| File and engine | CPU, % of a core (range) | Working set, MiB | Private, MiB | Threads | Position events/s |
| --- | ---: | ---: | ---: | ---: | ---: |
| FLAC / LibVLC | 1.64 (0.94–2.19) | 47.6 | 34.4 | 25 | 3.9 |
| FLAC / libmpv | 1.41 (0.63–2.66) | 54.3 | 29.4 | 28 | 17.1 |
| MP3 / LibVLC | 1.87 (0.78–2.34) | 47.5 | 34.2 | 25 | 3.8 |
| MP3 / libmpv | 1.09 (0.16–4.53) | 54.4 | 29.1 | 28 | 16.6 |

CPU ranges overlapped, and process CPU accounting advanced in 15.625 ms steps. The samples do not establish a general CPU advantage. During FLAC playback, mpv's median working set was 6.6 MiB higher and private memory was 5.0 MiB lower. mpv sent over four times as many position events, which can increase UI work. The existing view model already throttles updates.

The steady-state tests use 15-second stereo files of seeded pink noise. After playback passes one second, the harness samples process CPU for ten seconds without loopback and reads process memory and thread count at the end. CPU is a percentage of one logical processor. Working set includes shared pages. Private bytes and working set describe different costs. These are whole benchmark processes, including .NET. They exclude the WinUI window, library database and Windows audio service.

| Signed Release build | LibVLC | libmpv | Change |
| --- | ---: | ---: | ---: |
| x64 MSIX | 84.7 MiB | 123.1 MiB | +38.4 MiB |
| ARM64 MSIX | 81.2 MiB | 104.8 MiB | +23.7 MiB |
| x64 native playback files | 30.8 MiB | 120.0 MiB | +89.1 MiB |
| ARM64 native playback files | 25.4 MiB | 74.5 MiB | +49.1 MiB |

MSIX figures are file sizes from local `3.0.0.0` sideload builds with a disposable test certificate. Store delivery and differential update sizes can differ. Each package contained one backend. The VLC packages matched the original 43-file list, including 41 plugins. Both mpv DLLs matched the signed archives. The VLC sizes are the baseline builds from before the slow-open change. The full mpv DLL includes unused video and scripting support. A smaller custom build would need its own audit and benchmark.

## What gapless playback requires

[Nagi finishes the listen](../../src/Nagi.Core/Playback/MusicPlaybackService.AudioEvents.cs#L9) and then [chooses the next queue item](../../src/Nagi.Core/Playback/MusicPlaybackService.cs#L313). Both adapters follow that contract. The benchmark runs the actual playback service with in-memory substitutes for the library, server lookup, listening store and Windows media controls. Database, server and UI delays can add to the gap. The mpv adapter uses `gapless-audio=no` so the native end event waits until mpv reports that its queue has drained. The native queue tests give both engines a second file in advance, using [LibVLC 4's next media API](https://github.com/videolan/vlc/blob/c3002b8be9/include/vlc/libvlc_media_player.h#L725-L742) or mpv's `loadfile append` and [playlist prefetch](https://mpv.io/manual/stable/#options-prefetch-playlist). They bypass Nagi's queue and per-track processing.

| Time between FLAC tracks in ms | LibVLC | libmpv |
| --- | ---: | ---: |
| Current Nagi queue | 200.0 (198.8–209.7) | 64.1 (63.5–64.5) |
| Native queue, next file ready | 196.9 (194.6–199.0) | under 1 in all runs |

For the same FLAC pair, turning on `gapless-audio=weak` in Nagi without staging the second track still left 53–63 ms in three additional runs. Staging both files with gapless mode disabled left 62 ms.

| Native queue, one pair per format in ms | LibVLC | libmpv |
| --- | ---: | ---: |
| MP3 · 48 kHz | 172 | under 1 |
| AAC in M4A · 48 kHz | 200 | under 1 |
| Opus · 48 kHz | 209 | under 1 |
| FLAC · 44.1 kHz | 139 | under 1 |
| MP3 · 44.1 kHz | 176 | under 1 |

- For matching 48 kHz stereo FLAC, MP3, Opus and AAC in M4A pairs, mpv wrote 288,000 stereo frames per pair to its PCM output. The 32-bit samples matched the two files separately decoded with FFmpeg and concatenated, byte for byte. This checks decoded samples independently of Windows output.
- Switching from 48 to 44.1 kHz left 61 ms of silence with `gapless-audio=weak`. Forcing `yes` kept the output rate and reduced the measured gap below 1 ms. [mpv documents the format choice](https://mpv.io/manual/stable/#options-gapless-audio). Resampling is a policy decision for exclusive output.
- mpv sent the first native end event a median 253 ms before the sound changed. [mpv deliberately emits EOF before the output drains in gapless mode](https://github.com/mpv-player/mpv/blob/v0.42.0/player/audio.c#L993-L1003). Driving the UI, scrobbling, stop-after-track or the next track's gain directly from this event would shift them early.
- **The tail of a track needs further investigation.** Loopback captured about 2,929 ms of a three-second unpadded FLAC on mpv and 3,000 ms on VLC. A rising frequency sweep located the missing time at the tail. When the same adapter wrote directly to PCM, its unpadded FLAC, MP3, WAV and MP2 samples all contained the full 144,000 frames. The one-second FLAC contained all 48,000 frames. With 200 ms of silence either side of the tone, both delivered the full three seconds. A separate test keeping a silent stream active in the same process recovered about 50 ms. Keeping the last file open with `keep-open=yes`, `keep-open-pause=no` and `gapless-audio=weak` also captured all three seconds, but it withheld `END_FILE`. Appending 100 ms of silence with `apad` preserved the tone and delayed EOF. The capture depends on how long the stream stays open. What reached the speakers remains uncertain. Check with independent hardware capture before promising gapless or sample-accurate output.

The native queue test observes [mpv's `audio-pts` property](https://mpv.io/manual/stable/#command-interface-audio-pts) alongside `time-pos`. On the matching FLAC pair, the first nonnegative `time-pos` for track two arrived a median 252 ms before the recorded boundary. The first nonnegative `audio-pts` was within 17 ms of that boundary across the eight runs. In separate MP3, AAC and Opus trials, the first nonnegative `audio-pts` arrived between 12 ms early and 37 ms late. Changing `audio-buffer` from 0.05 to 0.5 seconds moved the end event from 103 to 553 ms early. A fixed delay would fail here.

For [gapless albums (#126)](https://github.com/Anthonyy232/Nagi/issues/126), keep the next-track decision in Nagi. Stage one cancellable successor with a native entry ID. Invalidate it on skips, edits, repeat, shuffle and stop-mode changes. Use the next entry’s audio clock to test when to change the displayed song and listening session. Attach the next track’s processing to its audio before it enters the shared output queue. Test cancellation, slow servers and a failed second track through the full service. Recheck the successor on repeat and stop-mode changes even when the queue ID stays the same. Crossfade would also need overlapping playback and mixing.

### Changing gain at an album boundary

**Use a per-file filter for the successor.** A separate queue test kept the ten flat EQ bands active, appended a second FLAC and requested a 6 dB cut for that track only. It measured when the new level arrived relative to the change from 1 kHz to 500 Hz.

| How the second song receives −6 dB | Measured switch in three runs each |
| --- | ---: |
| Set `volume-gain` at the first `END_FILE` | 198 ms early |
| Pass `volume-gain=-6` to the second `loadfile` | 198 ms early |
| Set `volume-gain` at the first nonnegative `audio-pts` | 42 ms late |
| Give the second file a `lavfi` volume filter | At the boundary |
| Append that filter to the existing EQ with `af-add` | At the boundary |

The last approach appends to the existing EQ configuration. The [per-file options](https://mpv.io/manual/stable/#command-interface-loadfile) used in the probe were `mpv.LoadFile(path, "append", "af-add=lavfi=[volume=-6dB]:o=[threads=1]")`. All six filter runs had no detectable gap. The 20 ms windows on either side measured 0 dB and −6 dB relative to track one. The switch detector checked 4 ms windows at 2 ms intervals within 0.1 dB of target. The test resolves a switch within a few milliseconds. The prototype’s regular, single-track mode still uses output gain. A queued implementation must apply the per-track correction only once.

## Features and regressions

| Area | Observed on Windows x64 |
| --- | --- |
| File support | mpv produced the expected tone on all 19 three-second fixtures and VLC on 18. Tested 19 of [24 extensions](../../src/Nagi.Core/Metadata/FileExtensions.cs). The fixtures used common codecs, one stream per file. `.aa`, `.ape`, `.dsf`, `.mpc` and `.mpp` remain untested. |
| Sample rates and channels | Both played 24-bit 96 kHz FLAC, a 5.1 FLAC through stereo output and mono 22.05 kHz MP3. The mono signal was 3.0 dB lower on mpv. These checks establish shared-mode playback only. |
| Short tracks | VLC signalled EOF in about 130 ms with no audio for one-second FLAC and MP3. mpv played both. |
| Raw AAC | VLC produced no signal from three- and six-second ADTS files. mpv played them, but both reported 4.01 and 8.97 seconds. [Nagi prefers a positive engine duration](../../src/Nagi.Core/Playback/MusicPlaybackService.cs#L97) over stored metadata. Containerized AAC played on both. |
| Servers | Both played FLAC and M4A on a local HTTP server, sent a Nagi user agent and byte-range requests, and reported HTTP 404 as an error. Both rejected an untrusted loopback TLS certificate before sending a GET. Both switched away from a five-second stalled HTTP response. Explicit Stop also cancelled a separate ten-second stall and allowed local playback without spurious errors. |
| Unexpected stream format | With the [format hint](../../src/Nagi.Audio.LibVlc/LibVlcAudioPlayerService.cs#L263) derived from a FLAC library path and an MP3 HTTP body, VLC reached EOF without audio. mpv played it. [OpenSubsonic](../../src/Nagi.Core/MusicServers/OpenSubsonicClient.cs#L156) and [Jellyfin](../../src/Nagi.Core/MusicServers/JellyfinClient.cs#L147) currently request original files. The test deliberately returned the wrong format. |
| Controls | Both accepted a 4.125 s staged start, held a paused seek, resumed, cancelled a pending fade, stopped explicitly and recovered from a missing file. Twenty rapid replacements produced no spurious end events. Both played a Unicode path with punctuation and a file beside a TTML sidecar. Corrupt MP3 raised an error. |
| Speed, EQ and gain | Both preserved the 1 kHz pitch at 1.5× speed. A +6 dB boost at 1 kHz, a 6 dB preamp cut and −6 dB ReplayGain each measured within 0.01 dB of target. Embedded ReplayGain metadata did not double the gain correction. Boosting 500 Hz by 6 dB raised the 1 kHz signal by 1.88 dB on VLC and 1.13 dB on mpv. Saved bands and preamp remain usable. With a +14 dB correction on a quiet tone, VLC provided +10 dB because the default +10 dB preamp shares its +20 dB ceiling. mpv provided +14 dB. The adapter limits EQ preamp and [output gain](https://mpv.io/manual/stable/#options-volume-gain-max) separately. Preset curves and fades can sound different. The adapter preserves the saved loudness reference using [VLC's 0.25 multiplier](https://github.com/videolan/vlc/blob/c3002b8be9/modules/audio_filter/equalizer.c#L128) and uses [FFmpeg peaking filters](https://ffmpeg.org/ffmpeg-filters.html#equalizer). |
| Windows mixer | Windows read 49.3% on VLC and 50% on mpv for a 50% request. A separate Windows session API call set the level to 35% and muted playback. Both kept mute on the next song, at 34.3% and 35%. At 10%, 25%, 50% and 75%, the in-app setting matched the external Windows session level within 0.5 dB on VLC and 0.01 dB on mpv. Nagi polls the mpv session every 250 ms outside fades. VLC uses callbacks. These are relative session measurements. For software-only gain the adapter reverses [mpv’s cubic volume transform](https://github.com/mpv-player/mpv/blob/v0.42.0/player/audio.c#L173-L184) to target the [linear Windows session scalar](https://learn.microsoft.com/en-us/windows/win32/coreaudio/session-volume-controls). Check physical levels before allowing switches to exclusive output. These checks cover [volume persistence](https://github.com/Anthonyy232/Nagi/issues/125) and [volume scaling](https://github.com/Anthonyy232/Nagi/issues/229). |
| Output devices | Both enumerated one endpoint, rejected a missing ID, selected the available endpoint and returned to default. The adapter maps saved endpoint IDs to [mpv’s WASAPI IDs](https://github.com/mpv-player/mpv/blob/v0.42.0/audio/out/ao_wasapi_utils.c#L989-L1001). [mpv's device property](https://mpv.io/manual/stable/#command-interface-audio-device) records the requested route. A fallback after disconnection may go unreported. [Bluetooth hot unplug (#129)](https://github.com/Anthonyy232/Nagi/issues/129), multiple endpoints and exclusive playback need hardware testing. |

Historical reports of [stalled progress](https://github.com/Anthonyy232/Nagi/issues/155), [incorrect MP3 duration](https://github.com/Anthonyy232/Nagi/issues/112) and [a delayed Previous button](https://github.com/Anthonyy232/Nagi/issues/275) motivated separate audio, duration and event checks. These tickets are closed. This test used synthetic files on a different machine. Faster position updates may improve feedback. The three-second Previous rule, queue selection, [cover import](https://github.com/Anthonyy232/Nagi/issues/279), metadata parsing and [FFmpeg loudness scan](../../src/Nagi.Core/Playback/FFmpegLoudnessAnalyzer.cs) remain Nagi concerns.

mpv also exposes [audio parameters and chapter metadata](https://mpv.io/manual/stable/#properties), [per-request HTTP options](https://mpv.io/manual/stable/#options-http-header-fields), filters and album ReplayGain. These are future options. The existing UI and [track gain and peak limiting](../../src/Nagi.Core/Playback/MusicPlaybackService.AudioEvents.cs#L103) stay in place. Moving credentials into headers would require changing the URI-only server contract and checking redirects. The prototype leaves native mpv logging disabled. Support loses VLC's redacted module-level diagnostics until an equivalent is implemented.

## Binding and native dependency audit

- The baseline uses `LibVLCSharp 4.0.0-alpha-20261104-10492` and `VideoLAN.LibVLC.Windows 4.0.0-alpha-20261110` from [the pinned packages](../../Directory.Packages.props). The loaded VLC revision was `c3002b8be9`.
- [`MpvClient.cs`](../../src/Nagi.Audio.Mpv/MpvClient.cs) binds 12 exports from [mpv's ISC-licensed client header](https://github.com/mpv-player/mpv/blob/v0.42.0/include/mpv/client.h) with `LibraryImport` and a safe handle. Both Windows DLLs have the expected machine type and all 12 export names. The binding requires client API 2.6 or newer in major version 2, frees returned nodes and copies borrowed event data before waiting again. A single worker owns commands and events. Entry IDs and track identity suppress events from replaced tracks. No third-party .NET wrapper or installed mpv executable is used.
- The [opt-in build target](../../src/Nagi.Audio.Mpv/LibMpv.Windows.targets) obtains x86_64 and aarch64 LGPL archives from [mpv v0.42.0](https://github.com/mpv-player/mpv/releases/tag/v0.42.0). The x64 DLL reported API 2.6, `-Dgpl=false` and FFmpeg `git-2026-11-04-baa68e6`. Both archive SHA-256 digests matched GitHub release metadata. Both detached OpenPGP signatures verified with signing subkey `D83F25E44BD6B948724AB75F6580132338ABD4E2` of [the maintainer's published key](https://github.com/kasper93.gpg), primary fingerprint `DE537FA4CD83E657227D6461D6CA75F6505F42A5`. The ZIPs include LGPL 2.1 license text. The DLLs have no Authenticode signatures. MSBuild checks pinned hashes of both the archive and the extracted DLL. Separate tamper tests failed at the expected checks.
- The adapter accepts fully qualified local paths and HTTP(S) server URIs. It keeps [libmpv's configuration isolation](https://github.com/mpv-player/mpv/blob/v0.42.0/include/mpv/client.h#L447-L452) and disables video, subtitle and sidecar loading, file references, automatic user scripts, the online extractor and media key handling. It uses argument arrays, enables TLS verification and never forwards raw stream URLs to its logger. A native decoder crash would still bring down Nagi. In exclusive mode the adapter uses software gain and mute because [mpv can otherwise control the physical endpoint](https://github.com/mpv-player/mpv/blob/v0.42.0/audio/out/ao_wasapi_utils.c#L660-L689).
- [mpv describes its CI builds as primarily for testing](https://mpv.io/installation/). The [Windows build script](https://github.com/mpv-player/mpv/blob/v0.42.0/ci/build-mingw64-full.sh) uses an external build image and checks out moving dependencies. Pinning the resulting bytes leaves upstream build reproducibility unresolved. Before distribution, pin and audit transitive inputs, record provenance, check notices, corresponding source and Store obligations, and assign security updates. [Nagi’s Dependabot configuration](../../.github/dependabot.yml#L10-L21) tracks the VLC NuGet dependencies. It does not track the mpv archive. [Linked dependencies can affect licensing](https://github.com/mpv-player/mpv/blob/v0.42.0/Copyright), and [only the latest stable mpv receives security fixes](https://github.com/mpv-player/mpv/security/policy).

## Reproduce

Run from the repository root with the normal Nagi build prerequisites, Python 3 and FFmpeg with LAME, Vorbis and Opus encoders. The benchmark uses [Windows process loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) on build 20348 or newer and needs an active shared audio output. It plays very quiet generated tones through the default device, changes only its own mixer session and stores fixtures in a temporary directory. It does not open a Nagi profile, scan a library or capture other applications.

```powershell
dotnet build Nagi.sln -c Debug -p:Platform=x64
dotnet test --solution Nagi.sln -p:Platform=x64 --no-build
dotnet build Nagi.sln -c Debug -p:Platform=x64 -p:UseLibMpv=true
dotnet test --solution Nagi.sln -p:Platform=x64 -p:UseLibMpv=true --no-build
python benchmarks/Nagi.Audio.Benchmarks/run.py --suite quick
python benchmarks/Nagi.Audio.Benchmarks/run.py --suite all --rounds 8
```

Rebuild when changing the flag. Omitting it selects VLC. Only the opt-in application and this benchmark fetch the native mpv archives. The benchmark sits outside the main solution. `--suite features` and `--suite timing` run independently, and `--out` changes the default `bin/measurements.json` path. The runner flags tones outside 1,000 ± 3 Hz, unexpected silence, leaking mute and incorrect mixer restoration. Five known silent VLC cases print as warnings so an improvement can pass. Check those lines even when the command succeeds.

[Raw measurements](results.json) come from Windows 11 Pro build 26300, Ryzen 5 5600 (6 cores, 12 logical processors), 16 GB RAM, .NET SDK 11.0.101, runtime 11.0.1, Python 3.13.18 and FFmpeg N-129398-gbfce5ca571-20261129. The Python runner launches a fresh Release x64 console process for each case and alternates engine order each round. The tests used local files with a warm OS cache. Feature checks ran once per case unless specified. The 223-case comparison used the float EQ build. After an interruption the runner continued at the next case with the same generated files and executable. I repeated the HTTP cases with the same executable to capture request headers. Both runs agreed on playback and error outcomes. All eight timing rounds ran together. The last pass separated playback requests from actual progress, clarified native command handling and allowed more positive ReplayGain. The two `level/quiet` rows were added with that revision. A separate quick run checked both adapters after those edits.

For the non-seekable server check, a loopback server sent six seconds of a 180-second WAV, followed by real-time audio. It omitted Content-Length and rejected ranges. The old command-based state stayed at a requested 90 seconds with zero position changes in 1.5 seconds. The revised state returned to 1.71 seconds with 27 updates. A second test held back headers for 1.2 seconds and paused through Nagi. There was no signal until Resume. These probes used temporary harnesses, as did the output-tail and queued-gain checks. They ran separately from the eight timing rounds, with builds in progress.

The [supplementary measurements](probes.json) cover stream controls, gain timing, PCM tails, package sizes, reduced caching, replacing mpv filters, EQ precision, reading position every 10 ms, gapless mode without preloading, audio clocks and volume curves. The runtime probes used temporary builds during development. Clock differences use the first nonnegative double property update after the first `END_FILE`, minus the recorded transition time. The volume probe set the same levels through Nagi's player and then through `ISimpleAudioVolume` directly. The packetizer, format hint, file lock, invalid TLS certificate, stalled requests, sweep and silent stream were separate checks. Stress tests also changed EQ settings during seeks, replacements and ten natural track endings. An earlier build threw when filters were being torn down. The revised player completed these cases without command errors.

The [capture code](ProcessAudio.cs) reads the left channel of a 48 kHz stereo float stream using the performance-counter timestamp on each packet. It counts intervals without packets when the device reopens. Tone frequency is the number of rising zero crossings in the middle half-second, multiplied by two. The gap is the longest interval below an absolute amplitude of 0.000002 within one second either side of the expected change, excluding one sample period. A zero crossing can count as one silent sample. Values under 1 ms mean no detectable interruption with this test. In an earlier MP3 run during competing builds we observed a 20 ms interruption. The dedicated timing runs had no concurrent builds.

The x64 Debug builds had zero warnings. All 1,801 tests passed on VLC and 1,803 on mpv. The embedded signatures on all four Release packages verified against the expected disposable test certificates. This checks the local signer only. The audio DLLs matched their MSIX block maps. Both backends produced the same trim warnings and skipped symbol packages because `mspdbcmf.exe` was missing. ARM64 was cross-built only.

Windows Sandbox installed earlier x64 builds of both variants, then [Smart App Control](https://learn.microsoft.com/en-us/windows/apps/develop/smart-app-control/code-signing-for-smart-app-control) blocked both executables before the UI opened (`0x800711C7`). The packaged UI, SMTC, Windows 10 build 17763, live server accounts and redirects still need verification.

Never deploy a test MSIX over a Store installation. Use the `media` branch's Windows Sandbox scripts with a disposable library.
