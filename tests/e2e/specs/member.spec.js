const { test, expect } = require("@playwright/test");
const { expectAccessible, expectNoHorizontalOverflow, unique } = require("./helpers");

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

async function scan(page, label) {
  await expectAccessible(page, label);
  await expectNoHorizontalOverflow(page, label);
}

test.describe("member", () => {
  test("every signed-in page is accessible in both languages, including the trash and its undo", async ({ page, request }) => {
    test.setTimeout(120_000);
    const email = `member.${unique()}@example.com`;

    await page.goto("/Account/Register");
    await page.locator("#DisplayName").fill("Axe Member");
    await page.locator("#Email").fill(email);
    await page.locator('input[name="Password"]').fill(PASSWORD);
    await page.locator('input[name="ConfirmPassword"]').fill(PASSWORD);
    await page.locator("#AcceptTerms").check();
    await page.locator('form:has(#Email) button[type="submit"]').click();
    await expect(page).toHaveURL(/Account\/(CheckEmail|Registered|Login)|Me/);

    await page.goto(await verificationLink(request, email));
    await page.locator('form button[type="submit"]').last().click();
    await expect(page).toHaveURL(/\/Me/);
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
