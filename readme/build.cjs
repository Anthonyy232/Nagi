// node readme/build.cjs <nagi-checkout> : writes the README panels, the site images and the app icons into that checkout.
const fs = require('fs');
const path = require('path');
const { base, themes, input, dataUrl, checkout, browser, open } = require('../lib.cjs');

const nagi = checkout();
const out = (...p) => path.join(nagi, ...p);
const logo = dataUrl(out('assets', 'logo.svg'), 'image/svg+xml');
const scale = 1.6;
// Drawn at 1.6x with CSS zoom rather than deviceScaleFactor, which resamples images by a pixel here and there.
// Geometry below is in image pixels so the screenshots land 1:1.
const px = n => `${n / scale}px`;
const margin = 28 * scale;

const page = (t, body, css, zoom = scale) => `${base}<style>
  body { background: transparent; color: ${t.ink}; }
  .card { zoom: ${zoom}; position: relative; overflow: hidden; border-radius: 28px; background: ${t.bg}; }
  .serif i { color: ${t.accent}; }
  .stage { position: absolute; overflow: hidden; border-radius: 20px; background: ${t.stage}; }
  .shot { position: absolute; overflow: hidden; border-radius: 12px; box-shadow: 0 24px 60px -24px rgb(0 0 0 / .5), 0 0 0 1px ${t.edge}; }
  .shot img { position: absolute; }
  .window { border-radius: 7px; }
  ${css}
</style>${body}`;

// The regions of the 1440x880 window the panels show: [x, y, width, height] in the input's pixels.
const crops = {
  // the window less its 1 px border, which lets the desktop through
  window: [1, 1, 1798, 1098],
  albums: [350, 52, 800, 700],
  lyrics: [620, 52, 880, 700],
  insights: [346, 52, 714, 700],
  // the player bar's cover, title and transport
  player: [337, 919, 880, 165],
};

// The part `crop` of input `name` at x, y, shrunk by `k` (never enlarged).
const shot = (name, crop, x, y, k = 1, cls = '') => {
  const { src, width, height } = input(name);
  const [cx, cy, cw, ch] = crop || [0, 0, width, height];
  return `<div class="shot ${cls}" style="left: ${px(x)}; top: ${px(y)}; width: ${px(Math.round(cw * k))}; height: ${px(Math.round(ch * k))}">`
    + `<img src="${src}" style="left: ${px(-cx * k)}; top: ${px(-cy * k)}; width: ${px(width * k)}; height: ${px(height * k)}"></div>`;
};

// The 1440x880 window centred on a stage 28 px in from the card's sides and bottom.
const [, , heroW, heroH] = crops.window;
const heroClear = (2048 - 2 * margin - heroW) / 2;
const heroStageTop = 704.8;
const heroHeight = heroStageTop + 2 * heroClear + heroH + margin;

const hero = (t, theme) => page(t, `<div class="card">
  <div class="brand"><img src="${logo}" alt="">Nagi</div>
  <h1 class="serif">a <i>calm</i> home<br>for your music</h1>
  <p>A fast, private music player for your local library on Windows.</p>
  <div class="stage"></div>${shot(`library-${theme}`, crops.window, margin + heroClear, heroStageTop + heroClear, 1, 'window')}
</div>`, `
  .card { width: 1280px; height: ${px(heroHeight)}; text-align: center; }
  .brand { display: inline-flex; align-items: center; gap: 10px; margin-top: 48px; font-size: 22px; font-weight: 700; letter-spacing: -0.02em; }
  .brand img { width: 30px; height: 30px; }
  h1 { margin-top: 30px; font-size: 116px; line-height: 0.98; }
  p { margin: 22px auto 0; max-width: 560px; font-size: 20px; line-height: 1.45; color: ${t.muted}; }
  .stage { left: 28px; right: 28px; top: ${px(heroStageTop)}; bottom: 28px; }`);

// The social preview: the hero's words beside the window, at 1x on a square-cornered card.
const social = t => page(t, `<div class="card">
  <div class="copy"><div class="brand"><img src="${logo}" alt="">Nagi</div><h1 class="serif">a <i>calm</i> home<br>for your music</h1><p>A fast, private music player for your local library on Windows.</p></div>
  <div class="stage">${shot('library-light', crops.window, 0, 0, 612 * scale / heroW, 'window')}</div>
</div>`, `
  .card { width: 1280px; height: 640px; border-radius: 0; display: grid; grid-template-columns: 1fr 720px; }
  .copy { padding: 0 40px 0 72px; display: flex; flex-direction: column; justify-content: center; }
  .brand { display: flex; align-items: center; gap: 10px; font-size: 22px; font-weight: 700; letter-spacing: -0.02em; }
  .brand img { width: 30px; height: 30px; }
  h1 { margin-top: 22px; font-size: 84px; line-height: 0.98; }
  p { margin-top: 20px; font-size: 19px; line-height: 1.45; text-wrap: balance; color: ${t.muted}; }
  .stage { position: relative; margin: 28px 28px 28px 0; display: grid; place-items: center; }
  .stage .shot { position: relative; }`, 1);

// Feature panels: the stage is the 640 px column less a 28 px margin; the product is centred on it.
const stage = { x: 640 * scale, y: margin, w: (640 - 28) * scale, h: (560 - 56) * scale };
// At least 40 px of stage around the product; above 1:1 a region is shrunk a little to fit.
const room = { w: stage.w - 2 * 40 * scale, h: stage.h - 2 * 40 * scale };
const centred = (w, h) => [Math.round(stage.x + (stage.w - w) / 2), Math.round(stage.y + (stage.h - h) / 2)];
const pageShot = (name, crop) => {
  const k = Math.min(1, room.w / crop[2], room.h / crop[3]);
  return shot(name, crop, ...centred(Math.round(crop[2] * k), Math.round(crop[3] * k)), k);
};
// The paused song's player bar in three inputs.
const players = theme => {
  const [, , w, h] = crops.player;
  const gap = 40;
  const k = Math.min(1, room.w / w, (room.h - 2 * gap) / (3 * h));
  const [x, y] = centred(Math.round(w * k), 3 * Math.round(h * k) + 2 * gap);
  return ['albums', 'player', 'lyrics'].map((n, i) => shot(`${n}-${theme}`, crops.player, x, y + i * (Math.round(h * k) + gap), k)).join('');
};

const features = [
  ['library', '01', 'Your folders,<br><i>your</i> library', 'Point Nagi at your music and it builds the library, watches for changes and plays almost any format. Your own Navidrome or Jellyfin server sits alongside.', theme => pageShot(`albums-${theme}`, crops.albums)],
  ['lyrics', '02', 'Lyrics, <i>in time</i>', 'Synced lyrics from tags, .lrc and .ttml files or optional online providers, highlighted as they are sung. Click a line to jump to it.', theme => pageShot(`lyrics-${theme}`, crops.lyrics)],
  ['color', '03', 'Color from <i>the cover</i>', 'The player and accents follow the album that is playing, on Mica, Mica Alt or Acrylic, in light and dark.', players],
  ['insights', '04', 'Every play,<br><i>remembered</i>', 'Listening history and Insights are kept on your PC. Nagi stays offline unless you add a server or turn on an online service.', theme => pageShot(`insights-${theme}`, crops.insights)],
];

const feature = (t, theme, [, num, title, text, product]) => page(t, `<div class="card">
  <div class="copy"><div class="num">${num}</div><h2 class="serif">${title}</h2><p>${text}</p></div>
  <div class="stage"></div>${product(theme)}
</div>`, `
  .card { width: 1280px; height: 560px; }
  .copy { position: absolute; left: 0; top: 0; bottom: 0; width: 640px; padding: 0 56px 0 72px; display: flex; flex-direction: column; justify-content: center; }
  .num { font: 500 15px ui-monospace, 'Cascadia Code', Consolas, monospace; color: ${t.muted}; }
  h2 { margin-top: 14px; font-size: 64px; line-height: 1.02; }
  p { margin-top: 20px; font-size: 19px; line-height: 1.5; color: ${t.muted}; }
  .stage { left: 640px; top: 28px; right: 28px; bottom: 28px; }`);

// Encodes a PNG screenshot region as WebP in the page's own canvas.
const webp = (page, png, [x, y, w, h], file) => page.evaluate(async ({ src, x, y, w, h }) => {
  const img = new Image();
  img.src = src;
  await img.decode();
  const canvas = Object.assign(document.createElement('canvas'), { width: w, height: h });
  canvas.getContext('2d').drawImage(img, x, y, w, h, 0, 0, w, h);
  return canvas.toDataURL('image/webp', 0.9).split(',')[1];
}, { src: `data:image/png;base64,${png.toString('base64')}`, x, y, w, h }).then(b64 => fs.writeFileSync(file, Buffer.from(b64, 'base64')));
// The stages, for the site: whole pixels just inside their edges.
const inside = (x, y, w, h) => [Math.ceil(x), Math.ceil(y), Math.floor(x + w) - Math.ceil(x), Math.floor(y + h) - Math.ceil(y)];
const heroStage = inside(margin, heroStageTop, 2048 - 2 * margin, heroHeight - heroStageTop - margin);
const featureStage = inside(stage.x, stage.y, stage.w, stage.h);

// MSIX assets: [file, width, height, logo size as a share of the shorter side].
const icons = [['AppLogo.png', 1024, 1024, 1]];
const scaled = (name, w, h, share) => [100, 125, 150, 200, 400].forEach(s => icons.push([`${name}.scale-${s}.png`, Math.round(w * s / 100), Math.round(h * s / 100), share]));
scaled('LargeTile', 310, 310, 1 / 3);
scaled('Square150x150Logo', 150, 150, 1 / 3);
scaled('Wide310x150Logo', 310, 150, 1 / 3);
scaled('SplashScreen', 620, 300, 1 / 3);
scaled('SmallTile', 71, 71, 1 / 2);
scaled('Square44x44Logo', 44, 44, 3 / 4);
scaled('StoreLogo', 50, 50, 1);
for (const t of [16, 24, 32, 48, 256]) {
  icons.push([`Square44x44Logo.targetsize-${t}.png`, t, t, 3 / 4]);
  icons.push([`Square44x44Logo.altform-unplated_targetsize-${t}.png`, t, t, 1]);
  icons.push([`Square44x44Logo.altform-lightunplated_targetsize-${t}.png`, t, t, 1]);
}
const svg = name => fs.readFileSync(out('assets', name), 'utf8').replace(/<title>.*?<\/title>/, '');
const marks = { large: svg('logo.svg'), small: svg('logo-small.svg') };

// PNG-compressed entries; a size of 256 is stored as 0.
const ico = pngs => {
  const head = Buffer.alloc(6 + 16 * pngs.length);
  head.writeUInt16LE(1, 2);
  head.writeUInt16LE(pngs.length, 4);
  let offset = head.length;
  pngs.forEach(([size, png], i) => {
    const entry = 6 + 16 * i;
    head.writeUInt8(size % 256, entry);
    head.writeUInt8(size % 256, entry + 1);
    head.writeUInt16LE(1, entry + 4);
    head.writeUInt16LE(32, entry + 6);
    head.writeUInt32LE(png.length, entry + 8);
    head.writeUInt32LE(offset, entry + 12);
    offset += png.length;
  });
  return Buffer.concat([head, ...pngs.map(([, png]) => png)]);
};

(async () => {
  const b = await browser();
  for (const [theme, t] of Object.entries(themes)) {
    let p = await open(b, hero(t, theme), 2048, Math.round(heroHeight));
    fs.writeFileSync(out('.github', 'readme', `hero-${theme}.png`), await p.screenshot({ omitBackground: true }));
    await webp(p, await p.screenshot(), heroStage, out('site', 'img', `hero-${theme}.webp`));
    await p.close();
    for (const f of features) {
      p = await open(b, feature(t, theme, f), 2048, 896);
      fs.writeFileSync(out('.github', 'readme', `feature-${f[0]}-${theme}.png`), await p.screenshot({ omitBackground: true }));
      await webp(p, await p.screenshot(), featureStage, out('site', 'img', `${f[0]}-${theme}.webp`));
      await p.close();
    }
  }
  const p = await open(b, social(themes.light), 1280, 640);
  const preview = await p.screenshot();
  fs.writeFileSync(out('site', 'img', 'social.png'), preview);
  fs.writeFileSync(path.join(__dirname, '..', 'social-preview.png'), preview);
  await p.close();

  const unplated = [];
  for (const [file, w, h, share] of icons) {
    const size = Math.min(w, h) * share;
    const page = await b.newPage({ viewport: { width: w, height: h } });
    // below 40px the large mark's inner shapes blur together, so the small cut is drawn
    await page.setContent(`<style>* { margin: 0; } svg { position: absolute; left: ${(w - size) / 2}px; top: ${(h - size) / 2}px; width: ${size}px; height: ${size}px; }</style>${size < 40 ? marks.small : marks.large}`);
    const png = await page.screenshot({ omitBackground: true });
    fs.writeFileSync(out('src', 'Nagi.WinUI', 'Assets', file), png);
    if (file.includes('altform-unplated')) unplated.push([w, png]);
    await page.close();
  }
  fs.writeFileSync(out('src', 'Nagi.WinUI', 'Assets', 'AppLogo.ico'), ico(unplated));
  await b.close();
})();
