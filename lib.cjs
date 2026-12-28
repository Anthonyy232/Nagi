const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const dataUrl = (file, type) => `data:${type};base64,${fs.readFileSync(file).toString('base64')}`;

exports.dataUrl = dataUrl;

exports.themes = {
  light: { bg: '#f4f6f3', ink: '#171a18', muted: '#59615b', accent: '#26854d', stage: '#a9dfbd', edge: 'rgb(20 70 40 / .16)' },
  dark: { bg: '#131614', ink: '#e9ede9', muted: '#98a19a', accent: '#63c488', stage: '#1d4f31', edge: 'rgb(0 0 0 / .4)' },
};

exports.input = name => {
  const file = path.join(__dirname, 'readme', 'inputs', `${name}.png`);
  const png = fs.readFileSync(file);
  return { src: dataUrl(file, 'image/png'), width: png.readUInt32BE(16), height: png.readUInt32BE(20) };
};

exports.base = `<!doctype html><meta charset="utf-8">
<style>
  @font-face { font-family: Figtree; font-weight: 300 900;
    src: url(${dataUrl(path.join(__dirname, 'fonts', 'figtree-latin.woff2'), 'font/woff2')}) format('woff2'); }
  * { margin: 0; box-sizing: border-box; }
  body { overflow: hidden; font-family: Figtree, system-ui, sans-serif; }
  .headline { font-weight: 600; letter-spacing: -0.035em; }
</style>`;

exports.checkout = () => {
  const dir = process.argv[2];
  if (!dir || !fs.existsSync(path.join(dir, 'assets', 'logo.svg'))) throw new Error('Pass the path of a Nagi checkout first.');
  return path.resolve(dir);
};

exports.launch = () => chromium.launch({ args: ['--num-raster-threads=1'] });
exports.open = async (browser, html, width, height, scale = 1) => {
  const page = await browser.newPage({ viewport: { width, height }, deviceScaleFactor: scale });
  await page.setContent(html, { waitUntil: 'load' });
  await page.evaluate(() => Promise.all([...document.fonts].map(f => f.load())));
  return page;
};
