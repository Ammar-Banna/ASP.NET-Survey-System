const { test, expect } = require("@playwright/test");
const { expectAccessible, expectNoHorizontalOverflow } = require("./helpers");

// The public tour (/demo) is a real survey with every question type, so it stands in for all of them.
const pick = (page, name, value) => page.locator(`input[name="${name}"][value="${value}"]`).check({ force: true });
const next = (page) => page.locator("[data-step-next]:visible").click();
const feature = (page, n) => page.locator('[data-q="features"] input').nth(n);

/** Section 1, then section 3 (the branch skips section 2), with something in most kinds of field. */
async function halfway(page) {
  await page.goto("/demo");
  await page.locator('input[name="a.name"]').fill("Sara");
  await pick(page, "a.mood", "4");
  await pick(page, "a.before", "o1");
  await next(page);
  await expect(page.locator('[data-section="s3"]')).toBeVisible();
  for (let i = 0; i < 3; i++) {
    await page.locator('[data-q="drink"] [data-duel]:visible label').first().click();
    await page.waitForTimeout(260);
  }
  await page.locator('[data-q="priorities"] .rank-move').nth(1).click(); // the first option moves down
  await page.locator('[data-q="monthly"] .range').fill("12");
  await feature(page, 1).check({ force: true });
  await page.locator('input[name="a.lastsurvey"]').fill("2026-11-05");
}

const answers = (page) => page.evaluate(() => {
  const kept = {};
  for (const el of document.querySelector("[data-respond]").elements) {
    if (!el.name.startsWith("a.")) continue;
    if (/radio|checkbox/.test(el.type) ? el.checked : el.value) (kept[el.name] ||= []).push(el.value);
  }
  return kept;
});
const rankOrder = (page) => page.locator('[data-q="priorities"] .rank-item').evaluateAll((l) => l.map((i) => i.dataset.option));

test.describe("answering a survey", () => {
  test("switching language and refreshing keep the answers and the place; leaving drops them", async ({ page }) => {
    await halfway(page);
    const before = await answers(page), order = await rankOrder(page);
    expect(Object.keys(before).length).toBeGreaterThan(10);

    const same = async (dir) => {
      await expect(page.locator("html")).toHaveAttribute("dir", dir);
      await expect(page.locator('[data-section="s3"]')).toBeVisible();
      await expect(page.locator('[data-section="s1"]')).toBeHidden();
      expect(await answers(page)).toEqual(before);
      expect(await rankOrder(page)).toEqual(order);
      await expect(page.locator('[data-q="monthly"] output')).toHaveText("12");
    };
    await page.locator(".lang-switch button").click();
    await same("rtl");
    await page.reload();
    await same("rtl");
    await page.reload();
    await same("rtl");
    await page.locator(".lang-switch button").click();
    await same("ltr");
    await page.locator("[data-step-back]:visible").click();
    await expect(page.locator('[data-section="s1"]')).toBeVisible(); // the skipped section stays skipped

    await page.goto("/About");
    expect(await page.evaluate(() => Object.keys(sessionStorage))).toEqual([]);
    await page.goto("/demo");
    await expect(page.locator('[data-section="s1"]')).toBeVisible();
    expect((await answers(page))["a.name"]).toBeUndefined();
    expect((await answers(page))["a.mood"]).toBeUndefined();
  });

  test("switching language comes back to the same question", async ({ page }) => {
    await halfway(page);
    // A direct click: Playwright's own would first scroll the page to the sticky button.
    await page.evaluate(() => {
      const q = document.querySelector('[data-q="features"]');
      window.scrollTo({ top: q.getBoundingClientRect().top + scrollY - 150, behavior: "instant" });
      document.querySelector(".lang-switch button").click();
    });
    await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
    await expect.poll(() => page.locator('[data-q="features"]').evaluate((q) => Math.round(q.getBoundingClientRect().top))).toBeGreaterThan(100);
    expect(await page.locator('[data-q="features"]').evaluate((q) => q.getBoundingClientRect().top)).toBeLessThan(260);
  });

  test("opening the survey link again starts afresh", async ({ page }) => {
    await halfway(page);
    const url = page.url();
    await page.goto("about:blank");
    await page.goto(url);
    expect((await answers(page))["a.name"]).toBeUndefined();
  });

  test("a full pick-up-to-3 question locks the rest until one is unchecked", async ({ page }) => {
    await halfway(page);
    await feature(page, 0).check({ force: true });
    await feature(page, 2).check({ force: true });
    for (const n of [3, 4, 5]) await expect(feature(page, n)).toBeDisabled();
    await page.locator('[data-q="features"] label').nth(4).click({ force: true });
    await expect(page.locator('[data-q="features"] input:checked')).toHaveCount(3);
    await expect(page.locator('[data-q="features"] .hint')).toContainText("Uncheck one");
    await expectAccessible(page, "full pick question");
    await page.reload();
    await expect(feature(page, 4)).toBeDisabled();
    await feature(page, 0).uncheck({ force: true });
    await expect(feature(page, 4)).toBeEnabled();
  });

  test("a number outside the range is stopped in its own section", async ({ page }) => {
    await halfway(page);
    await page.locator('input[name="a.monthly"]').fill("99");
    await next(page);
    await expect(page.locator('[data-section="s3"]')).toBeVisible();
    await expect(page.locator('[data-q="monthly"] .field-error')).toBeVisible();
    await page.locator('input[name="a.monthly"]').fill("٣٠");
    await next(page);
    await expect(page.locator('[data-section="s4"]')).toBeVisible();
  });

  test("an empty date shows our own words, a chosen date shows itself", async ({ page }) => {
    await halfway(page);
    await page.locator(".lang-switch button").click();
    const box = page.locator('[data-q="lastsurvey"] .date-box');
    await expect(box).not.toHaveClass(/is-empty/);
    await box.locator("input").fill("");
    await box.locator("input").blur();
    await expect(box.locator(".date-empty")).toBeVisible();
    await expect(box.locator(".date-empty")).toHaveText("اختر التاريخ");
    await expectNoHorizontalOverflow(page, "date question");
    await expectAccessible(page, "date question");
  });

  test("the live results stay still until an answer arrives, then only the changed parts move", async ({ page, browser }) => {
    test.setTimeout(60_000);
    const fragment = () => page.waitForResponse((r) => r.url().includes("handler=Fragment"));
    const settle = () => page.waitForTimeout(300);
    await page.goto("/demo");
    const id = new URL(page.url()).pathname;
    await page.goto(id + "/live");
    await fragment();
    await settle();
    await page.evaluate(() => {
      window.moves = 0;
      window.entrances = 0;
      const wall = document.querySelector("[data-live]");
      wall.querySelector(".results-grid > *").marked = true;
      new MutationObserver((l) => { window.moves += l.length; }).observe(wall, { childList: true, subtree: true, attributes: true, characterData: true });
      wall.addEventListener("animationstart", () => { window.entrances++; });
    });
    await fragment();
    await settle();
    expect(await page.evaluate(() => window.moves + window.entrances)).toBe(0);

    const count = page.locator(".live-count strong");
    const before = Number(await count.textContent());
    const other = await browser.newContext({ baseURL: new URL(page.url()).origin, reducedMotion: "reduce" }) /* no smooth scrolling under the clicks */;
    const visitor = await other.newPage();
    await visitor.goto(id);
    await visitor.locator('input[name="a.name"]').fill("Live");
    await pick(visitor, "a.mood", "5");
    await pick(visitor, "a.before", "o1");
    await next(visitor);
    for (let i = 0; i < 3; i++) { await visitor.locator('[data-q="drink"] [data-duel]:visible label').first().click(); await visitor.waitForTimeout(260); }
    await next(visitor);
    // Clicked inside the page: the real inputs are 1px and partly in a sideways-scrolling table.
    await visitor.evaluate(() => {
      document.querySelectorAll('[data-q="parts"] tbody tr').forEach((tr) => tr.querySelector("input:last-of-type").click());
      for (const q of ["easy", "stars", "recommend"]) document.querySelector(`input[name="a.${q}"][value="5"]`).click();
    });
    await next(visitor);
    await visitor.locator('.submit-row button[type="submit"]').click();
    await expect(visitor).toHaveURL(/done/);
    await other.close();

    await expect(count).toHaveText(String(before + 1), { timeout: 20_000 });
    const after = await page.evaluate(() => ({ entrances: window.entrances, kept: document.querySelector(".results-grid > *").marked === true }));
    expect(after.kept).toBe(true); // the same card, not a rebuilt one
    expect(after.entrances).toBe(0); // no chart entrance replayed
  });
});
