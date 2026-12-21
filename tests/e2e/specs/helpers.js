const { expect } = require("@playwright/test");
const AxeBuilder = require("@axe-core/playwright").default;

/** WCAG 2.2 A/AA via axe-core. Fails the test with a readable list of violations. */
async function expectAccessible(page, label) {
  // Audit the page as first seen: content scrolled under the sticky header would otherwise be reported as overlapping targets.
  await page.evaluate(() => window.scrollTo(0, 0));
  // Fade-ins start at opacity 0: measured mid-animation, text "fails" contrast it passes a moment later.
  await page.evaluate(() => Promise.all(document.getAnimations().map((a) => a.finished.catch(() => {}))));
  const results = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  const summary = results.violations.map((v) => `${v.id} (${v.impact}): ${v.nodes.length}× ${v.help}\n   ${v.nodes.slice(0, 3).map((n) => n.target.join(" ")).join("\n   ")}`);
  expect(summary, `axe violations on ${label}`).toEqual([]);
}

/** No horizontal scrolling: the classic RTL/mobile layout bug. */
async function expectNoHorizontalOverflow(page, label) {
  const { sw, cw } = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, cw: document.documentElement.clientWidth }));
  expect(sw, `horizontal overflow on ${label}`).toBeLessThanOrEqual(cw + 1);
}

const unique = () => `${Date.now()}.${Math.floor(Math.random() * 1e6)}`;

module.exports = { expectAccessible, expectNoHorizontalOverflow, unique };
