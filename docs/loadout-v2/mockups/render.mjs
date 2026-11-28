// Renders the loadout mockups to PNG (docs/LOADOUT_V2.md §7).
//   node docs/loadout-v2/mockups/render.mjs            every page
//   node docs/loadout-v2/mockups/render.mjs kit rifle  just these
// Then shrink.py palette-quantizes them (Pillow); SHRINK=0 skips it.
// Needs Playwright and Chromium (both preinstalled in the cloud container; elsewhere
// `npm i -g playwright && npx playwright install chromium`). Fonts: Inter, JetBrains Mono.
import { execFileSync } from "node:child_process";
import { createRequire } from "node:module";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const require = createRequire(import.meta.url);
const { chromium } = require("playwright");
const here = path.dirname(fileURLToPath(import.meta.url));

const PAGES = {
  kit: "01-kit.png",
  rig: "02-rig.png",
  rifle: "03-rifle-bench.png",
  pump: "04-pump-bench.png",
  entry: "05-entry-points.png",
  hud: "06-hud.png",
};

const wanted = process.argv.slice(2);
const names = wanted.length ? wanted : Object.keys(PAGES);
const out = process.env.OUT_DIR || path.join(here, "..");

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1600, height: 1000 }, deviceScaleFactor: Number(process.env.SCALE || 2) });
const written = [];
for (const name of names) {
  const file = PAGES[name] ? path.join(here, `${name}.html`) : path.resolve(name);
  const png = PAGES[name] ? path.join(out, PAGES[name]) : path.join(out, path.basename(name, ".html") + ".png");
  const errors = [];
  page.removeAllListeners("pageerror");
  page.on("pageerror", (e) => errors.push(e.message));
  await page.goto(pathToFileURL(file).href);
  await page.evaluate(() => document.fonts.ready);
  if (errors.length) throw new Error(`${name}: ${errors.join("; ")}`);
  await page.screenshot({ path: png });
  written.push(png);
  console.log(png);
}
await browser.close();
if (process.env.SHRINK !== "0") execFileSync("python3", ["-I", path.join(here, "shrink.py"), ...written], { stdio: "inherit" });
