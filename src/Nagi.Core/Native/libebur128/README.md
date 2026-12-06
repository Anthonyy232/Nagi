# libebur128 native binaries

Built unmodified from [libebur128 v1.2.6](https://github.com/jiixyj/libebur128/releases/tag/v1.2.6), commit `67b33abe1558160ed76ada1322329b0e9e058b02`, with the static MSVC runtime so they import only `KERNEL32.dll`. Upstream's MIT licence and the bundled `queue/sys/queue.h` BSD-3-Clause notice are in [LICENSE](LICENSE).

To rebuild, run `build.ps1` once per architecture with a clean checkout of that commit:

```powershell
./build.ps1 -Architecture x64 -SourceRoot <libebur128 checkout>
./build.ps1 -Architecture ARM64 -SourceRoot <libebur128 checkout>
```

| File | SHA-256 |
| --- | --- |
| `x64/ebur128.dll` | `B5D2312C5629DCB5F8C69BF721F42EEC20128833F49698F088B74CF6893BE891` |
| `arm64/ebur128.dll` | `A6A1F2518728B1AB3019FE84F7D3D1EC1D02BC50760AABBCC566CA63DDE2D551` |
