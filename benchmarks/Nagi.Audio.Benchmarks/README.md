# Nagi audio regression checks

Run from the repository root with Nagi's build prerequisites, Python 3 and FFmpeg on PATH. The full suite needs the LAME, Vorbis and Opus encoders. [Process loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) requires Windows build 20348 or newer and an active shared audio output.

```powershell
python benchmarks/Nagi.Audio.Benchmarks/run.py
python benchmarks/Nagi.Audio.Benchmarks/run.py --suite all --rounds 6
python benchmarks/Nagi.Audio.Benchmarks/run.py --suite all --rounds 1 --libmpv C:\build\libmpv-2.dll
```

The runner builds a Release x64 console app and starts a fresh process per case. It plays quiet synthetic tones and noise through the default output, changes its own mixer session and captures that process's audio. Fixtures live in a temporary directory. Settings and the library stay in memory.

Use `--libmpv` to compare a trusted, self-contained x64 DLL from [Nagi.Native](https://github.com/Anthonyy232/Nagi.Native) or upstream mpv. The runner replaces only the temporary app's DLL and prints its size and SHA-256 before testing. The feature suite checks that the candidate can measure integrated loudness and peak as well as play the supported test formats. It also scans LATM AAC, QuickTime IMA in AIFF, G.726 in WAV and Wave64. These need separate demuxers or decoders from the common files with those extensions.

- `quick` checks controls, mixer state, short audio, start and seek latency, Previous, and a two-track FLAC album.
- `features` exercises formats, HTTP streams, errors, gain, EQ, speed, fades and transitions across sample rates.
- `timing` repeats the album transition, latency, Previous, live adjustments and steady playback costs. `all` combines the suites.

The runner exits nonzero on regressions and writes each case's runs to `bin/measurements.json` here. Use `--out` to keep a separate run. Repeated cases also print medians.

The `gap` cases play a 1 kHz tone followed by a 500 Hz tone through Nagi's playback queue. Each pair must stay below 1 ms of silence, including changes between 44.1, 48 and 96 kHz on shared WASAPI. The second track has a 6 dB ReplayGain cut, so the 20 ms windows around the pitch change should measure about 1.0 and 0.5 relative to the first tone. Negative `trackChangedMs` means Nagi announced the track early. The independent `pcm/*` cases compare libmpv's joined output byte for byte with the two files decoded separately by FFmpeg.

The `repeat` case starts the same album in repeat-one mode and turns repeat off one second into the replay. It checks that the first track plays twice and the second plays once, with both joins continuous and the track announcements within 250 ms of the expected boundaries.

## Nagi 3.0 migration measurements

One full run with `--rounds 1` and three quick runs on the same x64 PC gave the following medians. The earlier baseline used eight runs. Each run starts a new console process. The test excludes WinUI startup and database work.

| Measurement | Earlier baseline | Nagi 3.0 |
| --- | ---: | ---: |
| Gap between local 48 kHz FLAC tracks | 200 ms | <1 ms |
| Load and play to first sound | 140 ms | 62 ms |
| Seek to sound | 59 ms | 40 ms |
| First progress update | 1,294 ms | 111 ms |

The full run also measured gaps below 1 ms for matching MP3, M4A and Opus pairs. The native PCM checks matched FFmpeg for all four formats. Switching from 48 kHz to 44.1 kHz originally left a 56 ms gap. Keeping the shared output open brought that below 1 ms. Exclusive mode still renegotiates the format. Windows loopback captured about 980 ms of the one-second unpadded FLAC at the end of the queue. Server streams still advance after EOF.

The original engine comparison and raw measurements are preserved in Git at `9ea2107e` under this directory in `REPORT.md`, `results.json` and `probes.json`.

```powershell
git show 9ea2107e:benchmarks/Nagi.Audio.Benchmarks/REPORT.md
```

## Windows build experiment

These figures compare the original audio-only prototype against the upstream mpv 0.42.0 packages. The [production recipe](https://github.com/Anthonyy232/Nagi.Native) also includes additional decoders and HTTP proxy support.

The optimized build keeps FFmpeg's CPU dispatch and assembly. It saves
49.50 MiB per x64 package and 33.60 MiB per ARM64 package.

| Size in MiB | Upstream x64 | Optimized x64 | Upstream ARM64 | Optimized ARM64 |
| --- | ---: | ---: | ---: | ---: |
| DLL on disk | 119.96 | 7.85 | 74.46 | 6.67 |
| DLL inside MSIX | 53.16 | 3.72 | 37.03 | 3.47 |
| Complete MSIX | 122.67 | 73.17 | 104.42 | 70.82 |

For each architecture, MakeAppx packed the same release payload twice
without signing. Only `libmpv-2.dll` changed in the input. The block map
and content types were generated anew. Store downloads can differ.

| Median x64 scan time | Upstream | Optimized | Smallest trial |
| --- | ---: | ---: | ---: |
| FLAC | 446 ms | 387 ms | 629 ms |
| MP3 | 505 ms | 452 ms | 758 ms |

Each build analyzed the same three-minute synthetic noise files six times,
once in each ordering of the builds. Each process analyzed a short warm-up
file first. Upstream and optimized loudness and peak values matched exactly.
Timing ranges overlapped on this machine.

The smallest trial used FFmpeg 8.1.4 with size optimization, x86 assembly
disabled and no runtime CPU detection. Its DLLs reached 5.71 MiB on x64 and
5.35 MiB on ARM64. The extra savings were only 0.82 and 0.68 MiB in MSIX.
On x64 it added 768 frames across two M4A files and left an 8 ms gap.
The optimized build reproduced FFmpeg's reference PCM byte for byte across
FLAC, MP3, M4A and Opus transitions.
