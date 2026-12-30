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

const MAILPIT = process.env.MAILPIT_URL || "http://localhost:8025";
const PASSWORD = "Purple-Monkey-Dish-42";

async function verificationLink(request, email) {
  for (let i = 0; i < 30; i++) {
    const found = await (await request.get(`${MAILPIT}/api/v1/search?query=${encodeURIComponent("to:" + email)}`)).json();
    if (found.messages && found.messages.length) {
      const message = await (await request.get(`${MAILPIT}/api/v1/message/${found.messages[0].ID}`)).json();
      const m = (message.Text || "").match(/\/Account\/Verify\?token=[^\s]+/);
      if (m) return m[0];
    }
    await new Promise((r) => setTimeout(r, 1000));
  }
  throw new Error("no verification mail for " + email);
}

/** Creates and confirms a member account; the page ends signed in on /Me. */
async function signUp(page, request) {
  const email = `member.${unique()}@example.com`;
  await page.goto("/Account/Register");
  await page.locator("#DisplayName").fill("Axe Member");
  await page.locator("#Email").fill(email);
  await page.locator('input[name="Password"]').fill(PASSWORD);
  await page.locator('input[name="ConfirmPassword"]').fill(PASSWORD);
  await page.locator("#AcceptTerms").check();
  await page.locator('form:has(#Email) button[type="submit"]').click();
  await expect(page).toHaveURL(/Account\/CheckEmail/);
  await page.goto(await verificationLink(request, email));
  await page.locator('form button[type="submit"]').last().click();
  await expect(page).toHaveURL(/\/Me/);
}

module.exports = { expectAccessible, expectNoHorizontalOverflow, signUp, unique };
