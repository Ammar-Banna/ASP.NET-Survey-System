// Draws the link-preview pictures. Needs Playwright with Chromium: node docs/social/render.js
const path = require("path");
const { chromium } = require("playwright");
(async () => {
  const b = await chromium.launch();
  const p = await b.newPage({ viewport: { width: 1200, height: 1260 } });
  await p.goto("file://" + path.join(__dirname, "cards.html"));
  await p.evaluate(() => document.fonts.ready);
  // Under 300 KB: messaging apps skip bigger pictures.
  for (const id of ["home", "survey"]) await p.locator("#" + id).screenshot({ path: path.join(__dirname, `../../src/SurveySystem.Web/wwwroot/img/share-${id}.jpg`), type: "jpeg", quality: 88 });
  await b.close();
})();
