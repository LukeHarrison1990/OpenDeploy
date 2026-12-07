// Makes guide/OpenDeploy-User-Guide.pdf from guide/index.html, using Chrome's own print engine.
//
//   cd website/tools
//   npm install
//   npm run pdf
//
// It uses the Chrome or Edge already installed. Set CHROME_PATH to choose which.

import { chromium } from "playwright-core";
import { PDFDocument, rgb } from "pdf-lib";
import { existsSync } from "node:fs";
import { writeFile } from "node:fs/promises";
import { fileURLToPath, pathToFileURL } from "node:url";
import path from "node:path";

const here = path.dirname(fileURLToPath(import.meta.url));
const guide = path.resolve(here, "..", "guide", "index.html");
const output = path.resolve(here, "..", "guide", "OpenDeploy-User-Guide.pdf");

const candidates = [
  process.env.CHROME_PATH,
  "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
  "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe",
  "/usr/bin/google-chrome",
  "/usr/bin/chromium",
  "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
].filter(Boolean);
const executablePath = candidates.find((p) => existsSync(p));
if (!executablePath) {
  console.error("Couldn't find Chrome or Edge. Set CHROME_PATH to its full path.");
  process.exit(1);
}

const footer = `
  <div style="width:100%; font-family:'Segoe UI',Arial,sans-serif; font-size:8px; color:#565C73; padding:0 18mm; display:flex; justify-content:space-between;">
    <span>OpenDeploy user guide</span><span class="pageNumber"></span>
  </div>`;

const browser = await chromium.launch({ executablePath });
try {
  const page = await browser.newPage();
  await page.goto(pathToFileURL(guide).href, { waitUntil: "networkidle" });
  await page.evaluate(() => document.fonts.ready);
  await page.emulateMedia({ media: "print" });

  const bytes = await page.pdf({
    format: "A4",
    printBackground: true,
    preferCSSPageSize: true,
    outline: true,
    tagged: true,
    displayHeaderFooter: true,
    headerTemplate: "<span></span>",
    footerTemplate: footer,
  });

  // Fill in the document's details, which Chrome leaves blank.
  const pdf = await PDFDocument.load(bytes, { updateMetadata: false });
  // Chrome prints the footer on every page: paint over it on the cover.
  const cover = pdf.getPage(0);
  cover.drawRectangle({ x: 0, y: 0, width: cover.getWidth(), height: 60, color: rgb(0x1e / 255, 0x1b / 255, 0x4b / 255) });

  pdf.setTitle("OpenDeploy user guide");
  pdf.setAuthor("The OpenDeploy project");
  pdf.setSubject("Installing OpenDeploy, building packages, deploying them and following the results");
  pdf.setLanguage("en-GB");
  await writeFile(output, await pdf.save());
  console.log(`Wrote ${path.relative(process.cwd(), output)} (${pdf.getPageCount()} pages)`);
} finally {
  await browser.close();
}
