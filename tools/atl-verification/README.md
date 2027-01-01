# ATL concurrency check

Run from the repository root with the .NET 11 SDK, Python 3, FFmpeg and FFprobe on `PATH`.
The first build uses Nagi's package pin. For a comparison, point `AtlProject` at a separate
upstream checkout and build to a different directory.

```powershell
$tool = "tools/atl-verification"
$out = "$PWD/BenchmarkDotNet.Artifacts/atl"
dotnet build "$tool/Verify.csproj" -c Release -o "$out/package"
dotnet build "$tool/Verify.csproj" -c Release -o "$out/source" -p:AtlProject=C:/src/atldotnet/ATL/ATL.csproj
python "$tool/verify.py" "$out/package/Verify.dll" "$out/source/Verify.dll" > "$out/results.jsonl"
```

Pass just one `Verify.dll` to test a single build. The defaults are `--runs 10 --workers 1 8 16`,
with at most one worker per file. Each JSON line describes a fresh process. The SHA-256
identifies its ATL DLL. Timing starts at the worker barrier and ends when all workers finish.

The driver generates silent audio in a temporary directory. Import checks 80 tagged MP3s
and 12 tagged FLACs separately. The write check uses six fresh untagged files of each type
and distinct synthetic gain and peak values. FFprobe checks both values after process exit.
The driver exits nonzero on any exception, failed save, wrong title, unreadable audio,
wrong metadata format or codec, or tag mismatch on disk.

[Nagi #285](https://github.com/Anthonyy232/Nagi/issues/285) also requires packaged scans,
gain calculation and SQLite verification. This tool exercises ATL directly.
