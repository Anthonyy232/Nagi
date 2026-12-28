# Nagi media

The images Nagi's README, website, app package and releases use, and the scripts that draw them. Kept off `main` so it stays light.

| Path | What it is |
| --- | --- |
| `readme/build.cjs` | Draws the README panels, the site images and the app icon set into a Nagi checkout. |
| `readme/inputs/` | The app screenshots the panels and banners are made from. |
| `releases/banner.cjs`, `releases/banners.json` | Draws the release banners, 1280x640 at 2x, `releases/<tag>.png`. `releases/GetItOnGitHub.png` is the download button the release notes show. |
| `store/build.cjs` | Draws the Microsoft Store logos and the five listing screenshots into `store/`: `node store/build.cjs <nagi>` followed by `oxipng -o 4 store/screenshot-*.png`. They are uploaded to Partner Center by hand. |
| `lib.cjs` | Fonts, colours and page helpers both scripts share. |
| `social-preview.png` | The repository social preview, 1280x640, drawn by `readme/build.cjs` with `site/img/social.png`. |
| `fonts/` | Figtree, under the SIL Open Font License (`fonts/OFL.txt`). |
| `issues/` | Evidence images linked from a bug report upstream (microsoft/microsoft-ui-xaml#12668). |
| `sandbox/` | Runs a development build in Windows Sandbox and captures `readme/inputs/`. |

## Setup

Use Windows for the Cascadia Code or Consolas labels. Figtree is bundled in `fonts/`, so drawing works offline.

```sh
git worktree add ../nagi-media media     # from a Nagi checkout
cd ../nagi-media
npm ci
npx playwright install --only-shell chromium
```

The commands below use [OxiPNG](https://github.com/oxipng/oxipng/releases/tag/v10.2.1) for lossless compression. The bundled Latin font comes from `@fontsource-variable/figtree` 6.0.0 and matches `site/fonts/figtree-latin.woff2` in the app checkout.

The scripts take the path of a Nagi checkout on `main` as their first argument. They read the logo from its `assets/logo.svg` and `assets/logo-small.svg`, so the logo has one source.

## README, site and app icons

```sh
node readme/build.cjs <nagi>
oxipng -o 4 <nagi>/.github/readme/*.png social-preview.png <nagi>/site/img/social.png
```

The build writes these files into the Nagi checkout.

- `.github/readme/hero-{light,dark}.png` and `feature-{library,lyrics,color,insights}-{light,dark}.png`, 1280 CSS px wide at 1.6x with transparent rounded corners: the stage 28 px in from the card on every side, the product whole on it with at least 40 px around, screenshots 1:1 or shrunk, never enlarged.
- `site/img/*.webp`, the stage part of each panel, and `site/img/social.png`, the 1280x640 link preview; the same render goes to `social-preview.png` here, the repository's social preview (uploaded by hand in the repository settings).
- `src/Nagi.WinUI/Assets/`: `AppLogo.png`, the 50 tile, splash, store and taskbar PNGs, and `AppLogo.ico` (the five unplated target sizes). The logo is drawn from `logo-small.svg` where it is under 40px.

Commit the app assets with the app and the social preview on `media`.

## Release banners

```sh
node releases/banner.cjs <nagi> vX.Y.Z "Short *highlight*" [scene]
oxipng -o 4 releases/vX.Y.Z.png
```

The words between asterisks take the accent colour. Scenes: `mark` (the logo, the default), `library`, `queue`, `albums`, `lyrics`, `insights`, `player`. The banner is recorded in `releases/banners.json`; `node releases/banner.cjs <nagi>` with no tag redraws them all. Look at `releases/vX.Y.Z.png`, commit and push `media`, and open the release notes with:

```
![Nagi X.Y.Z](https://raw.githubusercontent.com/Anthonyy232/Nagi/media/releases/vX.Y.Z.png)
```

## Screenshots

`readme/inputs/` holds the app's own pixels: the whole 1440x880 window (1800x1100 at 125%), light and dark. `readme/build.cjs` shows the library whole in the hero and crops the panels from the rest (its `crops`).

| File | Shows |
| --- | --- |
| `library-{theme}.png` | Library page with Up Next open, *Harbour at Six* paused at 1:00. |
| `albums-{theme}.png` | Albums page, the same song paused. |
| `insights-{theme}.png` | Insights, Last 30 Days. |
| `lyrics-{theme}.png` | The lyrics page of *Marigold Static*, *Sunlight folded in the wire* current. |
| `player-{theme}.png` | *Token Machine* paused at 1:35, for its player bar. |

They are captured from a Release build running in Windows Sandbox on an invented library, by the script in `sandbox/`; its README has the details.

```powershell
powershell -ExecutionPolicy Bypass -File sandbox\run.ps1 <nagi> -Inputs
node readme/build.cjs <nagi>
```

Look at every input and every rebuilt image, then commit the inputs here and the images on `main`, and run `node releases/banner.cjs <nagi>` and `node store/build.cjs <nagi>` so the banners and store images follow. The capture needs the host's main display at 125% and at least 1440 px high: the sandbox screen then fits the window at 1800x1100.
