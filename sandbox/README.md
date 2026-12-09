# Nagi in Windows Sandbox

A disposable Windows to run a development build of Nagi in. A build has the same package identity as the Store install, so on the host it would replace it and share its data; in the sandbox it touches nothing of the host's. The run here installs the build, gives it an invented library, drives it with UI Automation and saves screenshots, which is also how `readme/inputs/` is made. A second run, with networking on, checks everything in the trimmed package that talks to a server.

## Run

Windows 11 with Windows Sandbox turned on, the .NET SDK the Nagi checkout asks for, Node with this branch's `npm ci` done (for Playwright), and `ffmpeg` on `PATH`.

```powershell
powershell -ExecutionPolicy Bypass -File sandbox\run.ps1 <nagi-checkout> [-Inputs]
```

It takes about ten minutes, and the sandbox window has to stay unminimized while it runs (the script restores it behind your other windows if it is minimized; a minimized sandbox stops drawing and the app stalls). The screenshots land in `sandbox\.work\out\shots`, with `mini-player.png` and the app's log beside them. `-Inputs` also copies them over `readme\inputs\`; then run `node readme/build.cjs <nagi-checkout>` and look at every image.

Nothing is installed on the host. The only files written outside the sandbox are under `sandbox\.work\` (ignored by git): the test certificate, the demo library, the package and the results.

## What it does

| File | Where | What |
| --- | --- | --- |
| `run.ps1` | host | Makes the certificate and library if missing, builds the x64 package signed with the certificate and without `appsettings.json` (`no-appsettings.targets` drops it), writes `.work\nagi.wsb`, starts the sandbox maximized and waits for it. |
| `cert.ps1` | host | A self-signed code-signing certificate whose subject is the manifest's `Publisher`, written as files only (no certificate store). |
| `library.cjs` | host | The invented library: 80 songs on 12 albums of short quiet tones, tagged with made-up artists and titles, each album with generated flat cover art, and a synced `.lrc` for *Marigold Static*. |
| `logon.ps1` | sandbox | The sandbox's logon command: `setup.ps1`, then `capture.ps1`, then shuts the sandbox down. |
| `setup.ps1` | sandbox | Turns on sideloading, trusts the certificate, installs the package and copies the library to `C:\Music`. |
| `capture.ps1` | sandbox | Onboards with `C:\Music`, closes Nagi once the artwork has settled, writes a month of listening with `seed.ps1`, then for light and dark plays and pauses the same songs and saves the whole 1800x1100 window for each screenshot. Ends with the mini-player. |
| `seed.ps1` | sandbox | Fills the listening history Insights reads, through the SQLite built into Windows, the same plays every run. |
| `onboard.ps1`, `ui.ps1` | sandbox | First-run setup through the folder picker, and the UI Automation, input and capture helpers. |
| `db.ps1` | sandbox | Reads and writes Nagi's database through the SQLite built into Windows. |

The package is the Release x64 build without `appsettings.json`, even when the checkout has one, so no online keys go in, and the sandbox has no network. The app is self-contained, so the sandbox needs no Windows App SDK runtime or VC libraries. The sandbox shows Mica, light and dark and the app's colours as on a real PC; it runs at the host's display scale, which should be 125%, on a display at least 1440 px high: the window only fits a maximized sandbox.


## Network run

```powershell
powershell -ExecutionPolicy Bypass -File sandbox\run-network.ps1 <nagi-checkout>
```

The same package with the checkout's `src\Nagi.WinUI\appsettings.json` (the run stops without one), in a sandbox with networking on. It needs internet access from the sandbox and the public demo servers `https://demo.jellyfin.org/stable` (user `demo`, no password) and `https://demo.navidrome.org` (`demo`/`demo`); if one is down, its checks fail. It takes about fifteen minutes, with the same rules for the sandbox window. Each check writes a `PASS`, `FAIL` or `INFO` line to `sandbox\.work\out-network\results.txt`, and the script fails if any check did. Beside it are the screenshots (`shots`), evidence for the checks (`evidence`), the app's logs and database, the Application event log, and every frame Nagi sent to Discord (`discord-frames.jsonl`, one JSON line per frame, and the raw bytes in `discord-frames.bin`).

It checks, in order:

- the sandbox reaches GitHub, LRCLIB and both demo servers;
- onboarding, with five songs tagged as real releases added to the library (tones, no cover art);
- that settings of each kind (switches, the navigation list, theme, equalizer) are still set after the app restarts, and that Integrations lists ListenBrainz;
- online lyrics for a real song, artist biographies, and album art fetched for songs with none;
- adding the Jellyfin and Navidrome demo servers through the app, syncing them and playing a song from each for 20 seconds;
- closing the window during the Navidrome sync, during an artist lookup and during a rescan of every folder: the process has to leave within 15 seconds with exit code 0 and nothing in the event log, and the next start has to show the library. The rescan covers a second folder of 480 songs written straight into the database, which must have its songs after a full rescan;
- Discord Rich Presence against a stand-in pipe: a handshake, an activity, and the cleared activity of a pause, every frame parsing with snake_case keys and no nulls.

It does not cover backup export and import, or adding a folder through the app: both need the Windows folder picker, which UI Automation cannot type into in the sandbox. Installing a romanization pack is not covered either, as its list is not exposed to UI Automation. There is no scrobbling check, which would need a personal ListenBrainz account.

| File | Where | What |
| --- | --- | --- |
| `run-network.ps1` | host | Builds the package with `appsettings.json`, writes `.work\nagi-network.wsb` with networking on, starts the sandbox and waits for it. |
| `real-library.ps1` | host | Five songs of quiet tones tagged as real releases, so online lookups find something. |
| `logon-network.ps1` | sandbox | Installs the package, copies both libraries to `C:\Music`, runs `network.ps1`, then collects the logs, the database and the event log and shuts the sandbox down. |
| `network.ps1` | sandbox | The checks above. |
| `discord-mock.ps1` | sandbox | Listens on `discord-ipc-0`, answers the handshake with `READY` and each command with its nonce, and records every frame. |