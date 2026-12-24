const { test, expect } = require("@playwright/test");
const { expectAccessible, expectNoHorizontalOverflow, unique } = require("./helpers");

test.describe("public survey", () => {
  test("happy path in English: fill, submit, thank-you page (accessible at every step)", async ({ page }) => {
    await page.goto("/skills");
    await expect(page.locator("html")).toHaveAttribute("lang", "en");
    await expectAccessible(page, "survey form");
    await expectNoHorizontalOverflow(page, "survey form");

    await page.getByLabel(/e-?mail/i).fill(`e2e.${unique()}@example.com`);
    await page.getByLabel(/full name/i).fill("Sara Al-Harbi");
    await page.locator("#AgeId").selectOption({ index: 3 });
    await page.locator("#CountryId").selectOption({ index: 2 });
    await page.locator('input[name="Input.GenderId"]').first().check({ force: true });
    await page.locator('input[name="Input.SkillIds"]').nth(1).check({ force: true });
    await page.locator("#Consent").check({ force: true });
    await page.locator("#submit").click();

    await expect(page).toHaveURL(/\/Thanks/);
    await expect(page.locator("h1")).toBeVisible();
    await expectAccessible(page, "thank-you page");
  });

  test("empty submit shows errors that are announced and keyboard reachable", async ({ page }) => {
    await page.goto("/skills");
    await page.locator("#submit").click();
    // Client-side validation (or server 422) marks fields invalid and moves focus to the problem.
    const invalid = page.locator('[aria-invalid="true"]');
    await expect(invalid.first()).toBeVisible();
    expect(await invalid.count()).toBeGreaterThan(1);
    const focusedIsInvalidOrSummary = await page.evaluate(() => {
      const a = document.activeElement;
      return !!a && (a.getAttribute("aria-invalid") === "true" || a.matches("[role=alert], .notice"));
    });
    expect(focusedIsInvalidOrSummary).toBe(true);
    await expectAccessible(page, "survey form with errors");
  });

  test("language switch to Arabic: RTL, translated, no overflow, accessible; and back", async ({ page }) => {
    await page.goto("/skills");
    await page.locator(".lang-switch button").click();
    await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
    await expect(page.locator("html")).toHaveAttribute("lang", "ar");
    await expect(page.locator("h1")).toContainText(/[\u0600-\u06FF]/);
    await expectNoHorizontalOverflow(page, "Arabic survey form");
    await expectAccessible(page, "Arabic survey form");
    for (const path of ["/", "/demo", "/About", "/Privacy", "/Terms", "/Account/Register", "/Account/Login"]) {
      await page.goto(path);
      await expectNoHorizontalOverflow(page, `Arabic ${path}`);
      await expectAccessible(page, `Arabic ${path}`);
    }
    await page.locator(".lang-switch button").click();
    await expect(page.locator("html")).toHaveAttribute("dir", "ltr");
  });

  test("skip link is the first stop and lands on main content", async ({ page, isMobile }) => {
    test.skip(isMobile, "keyboard flow is a desktop concern");
    await page.goto("/skills");
    await page.keyboard.press("Tab");
    const skip = page.locator(".skip-link");
    await expect(skip).toBeFocused();
    await expect(skip).toBeVisible();
    await page.keyboard.press("Enter");
    await expect(page).toHaveURL(/#main$/);
  });

  test("respects prefers-reduced-motion", async ({ browser }) => {
    const context = await browser.newContext({ reducedMotion: "reduce" });
    const page = await context.newPage();
    await page.goto(test.info().project.use.baseURL + "/");
    const longest = await page.evaluate(() => {
      let max = 0;
      for (const el of document.querySelectorAll("body *")) {
        const s = getComputedStyle(el);
        for (const d of (s.transitionDuration + "," + s.animationDuration).split(",")) max = Math.max(max, parseFloat(d) || 0);
      }
      return max;
    });
    expect(longest).toBeLessThanOrEqual(0.01);
    await context.close();
  });

  test("static pages, 404 and security headers", async ({ page, request }) => {
    for (const path of ["/", "/demo", "/About", "/Privacy", "/Terms", "/Account/Register", "/Account/Login"]) {
      await page.goto(path);
      await expectAccessible(page, path);
      await expectNoHorizontalOverflow(page, path);
    }
    const missing = await page.goto("/definitely-not-here");
    expect(missing.status()).toBe(404);
    await expectAccessible(page, "404 page");
    const res = await request.get("/");
    expect(res.headers()["content-security-policy"]).toContain("frame-ancestors 'none'");
    expect(res.headers()["x-content-type-options"]).toBe("nosniff");
  });
});
