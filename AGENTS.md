# Working on Nagi

A local-first music player for Windows: C#, .NET, WinUI 3, packaged as MSIX. Published on the Microsoft Store and GitHub; it has real users.

## Building

You need Visual Studio 2026 or later with the **.NET Desktop Development** and **Universal Windows Platform development** workloads, and the .NET 11 SDK. Open `Nagi.sln`, set the platform to `x64` or `ARM64`, and run **Nagi (Package)**. To build and test from a terminal:

```bash
dotnet build Nagi.sln -c Debug -p:Platform=x64
dotnet test --solution Nagi.sln -p:Platform=x64 --no-build
```

Some tests need `ffmpeg` on `PATH`.

Run `dotnet tool restore`, then `prek run --all-files` for repository, Ruff, C# and XAML checks. CI checks C# whitespace and XAML separately.

Run `prek run actionlint --all-files` to check workflow syntax and expressions. Run `ruby .github/check-workflows.rb` to check job timeouts and action pins.

## Nagi

- A dev build shares the package identity, and so the data, of the owner's Store install. Never deploy over that install or touch its data or the owner's music library: run it in Windows Sandbox with the scripts on the `media` branch.
- Add English strings only; Crowdin opens its own pull request with translations. A locale file fixed by hand must also be uploaded to Crowdin or the next sync reverts it, and the sync must never delete a translation from the repo.
- Installed copies update from the latest release's assets by name, and the app downloads lyrics packs from the `romanization-packs` release: never rename a tag or a release asset.

## Agents

- Pushing, amending and force-pushing are allowed. Ask before publishing a release or submitting to a store.
- The README is for users: update it only for a feature big enough that they would care.

## Release notes

Write the current highlights in `src/Nagi.Presentation/Resources/Strings.resx` using versioned keys such as `Release_3_0_0_New`. Replace the previous version’s keys with the new version and omit sections with no changes. The dialog reads these keys using the installed version. Use one change per line. Run `python .github/release-notes.py` to preview the GitHub draft sections.

Open with the release banner. If users need to act before updating, put a bold **Before updating** notice immediately below it with the steps and what happens if they skip them.

Use only the sections `### New`, `### Improved` and `### Fixed` that have changes. Write one line per change from the user's perspective. Finish with install links and a **Full changelog** comparison with the previous release.
