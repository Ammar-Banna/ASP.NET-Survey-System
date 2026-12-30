const { test, expect } = require("@playwright/test");
const { expectAccessible, expectNoHorizontalOverflow, signUp } = require("./helpers");

async function scan(page, label) {
  await expectAccessible(page, label);
  await expectNoHorizontalOverflow(page, label);
}

test.describe("member", () => {
  test("every signed-in page is accessible in both languages, including the trash and its undo", async ({ page, request }) => {
    test.setTimeout(120_000);
    await signUp(page, request);
    await scan(page, "member home (welcome)");

    await page.goto("/Me/New");
    await scan(page, "new survey");
    await page.locator('form:has(input[name="template"]:not([value=""])) button[type="submit"]').first().click();
    await expect(page).toHaveURL(/\/Me\/Surveys\/\d+\/Edit/);
    const id = page.url().match(/Surveys\/(\d+)/)[1];
    await scan(page, "builder");

    await page.locator("form[data-publish-form] button[type=submit]").click();
    await page.waitForLoadState();
    for (const tab of ["Share", "Results", "Responses"]) {
      await page.goto(`/Me/Surveys/${id}/${tab}`);
      await scan(page, tab);
    }
    await page.goto("/Me/Settings");
    await scan(page, "settings");

    // Hold to delete: the survey goes to the trash, with an Undo that stays on the page.
    await page.goto(`/Me/Surveys/${id}/Edit`);
    const hold = page.locator(".hold-button[data-hold-to-confirm]").last();
    await hold.scrollIntoViewIfNeeded();
    await hold.hover();
    await page.mouse.down();
    await page.waitForURL(/\/Me$/, { timeout: 5000 });
    await page.mouse.up();
    await expect(page.locator(".undo-notice")).toBeVisible();
    await expect(page.locator(".trash-item")).toHaveCount(1);
    await scan(page, "home with undo and trash");

    await page.locator(".lang-switch button").click();
    await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
    await scan(page, "Arabic home with trash");
    await page.locator(".undo-notice button, .trash-item button").first().click();
    await expect(page.locator(".trash-item")).toHaveCount(0);
    await page.goto(`/Me/Surveys/${id}/Edit`);
    await scan(page, "Arabic builder");
    await page.goto(`/Me/Surveys/${id}/Results`);
    await scan(page, "Arabic results");
    await page.locator(".lang-switch button").click();
  });
});
