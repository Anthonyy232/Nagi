# Audio-only libmpv experiment

The recipe builds mpv 0.42.0 and statically links a subset of
[FFmpeg at baa68e6](https://github.com/FFmpeg/FFmpeg/commit/baa68e68b34e2de912eb7e94342cebd2545f05ed),
the revision reported by Nagi's upstream x64 DLL. It leaves Nagi's package
pins unchanged.

## Results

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

## Build and test

Run from the repository root on x86-64 Linux or WSL with Bash, Python 3.12,
curl, tar, xz, patch, make, a native C compiler, pkg-config and standard Unix
tools. The x64 build also needs NASM (tested with 2.16.01).

```bash
bash tools/libmpv/build.sh x64
bash tools/libmpv/build.sh ARM64
```

Each run creates a fresh directory under `/tmp/nagi-mpv-slim`, downloads
LLVM-MinGW and the source archives, verifies their SHA-256 hashes and installs
Python build tools into a local virtual environment. It copies the DLL and
mpv license into the ignored `tools/libmpv/bin/<platform>` directory.
The temporary build tree is left available for inspection.

On Windows, follow the [benchmark prerequisites](../../benchmarks/Nagi.Audio.Benchmarks/README.md)
and compare the pinned and custom libraries in separate temporary apps.

```powershell
python benchmarks/Nagi.Audio.Benchmarks/run.py --suite all --rounds 1 --out tools/libmpv/bin/upstream.json
python benchmarks/Nagi.Audio.Benchmarks/run.py --suite all --rounds 1 --libmpv tools/libmpv/bin/x64/libmpv-2.dll --out tools/libmpv/bin/custom.json
```

## Scope

The build disables GPL features, scripting, graphics backends and video
decoders. mpv still requires libass, libplacebo and swscale. The patch selects
libplacebo's existing floating-point conversion fallbacks to avoid linking
the C++ exception runtime and its embedded build paths. WASAPI and PCM
output are included. HTTP and HTTPS use FFmpeg with Windows Schannel.
The AA demuxer supports MP3 payloads in this build. SIPR is omitted.
The codec, demuxer, protocol and filter lists in `build.sh` define the supported
subset. Before distributing a build, review dependency licenses and source
availability, replace the notice for the unmodified upstream binary, and
test playback on Windows ARM64.
