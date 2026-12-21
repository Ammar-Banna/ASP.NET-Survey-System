const { test, expect } = require("@playwright/test");
const { expectAccessible, expectNoHorizontalOverflow } = require("./helpers");

const USER = process.env.ADMIN_USER || "admin";
const PASSWORD = process.env.ADMIN_PASSWORD || "ChangeMe-Dev-Only-2026";

test.describe("admin", () => {
  test("login page is accessible and a wrong password gives a generic error", async ({ page }) => {
    await page.goto("/Admin/Login");
    await expectAccessible(page, "login");
    await page.locator("#UserName").fill("nobody-" + Date.now());
    await page.locator("#Password").fill("wrong-password");
    await page.locator('form button[type="submit"]').last().click();
    await expect(page.locator('[role="alert"]')).toBeVisible();
    await expectAccessible(page, "login with error");
  });

  test("dashboard: stats, chart with table alternative, live search, Arabic, logout", async ({ page }) => {
    await page.goto("/Admin/Login");
    await page.locator("#UserName").fill(USER);
    await page.locator("#Password").fill(PASSWORD);
    await page.locator('form button[type="submit"]').last().click();
    await expect(page).toHaveURL(/\/Admin\/?$/);
    await expect(page.locator("h1")).toBeVisible();
    await expectAccessible(page, "dashboard");
    await expectNoHorizontalOverflow(page, "dashboard");

    // Live search re-renders only the results region.
    await page.locator("#q").fill("zz-no-such-person-zz");
    await expect(page.locator("[data-results]")).toHaveAttribute("aria-busy", "false", { timeout: 5000 });
    await expect(page.locator("[data-results]")).not.toContainText("@example.com", { timeout: 5000 });
    await expectAccessible(page, "dashboard empty search state");
    await page.locator("#q").fill("");

    await page.locator(".lang-switch button").click();
    await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
    await expectNoHorizontalOverflow(page, "Arabic dashboard");
    await expectAccessible(page, "Arabic dashboard");
    await page.locator(".lang-switch button").click();

    for (const path of ["/Admin/Security", "/Admin/Outbox", "/Admin/Platform", "/Admin/Health"]) {
      await page.goto(path);
      await expectAccessible(page, path);
      await expectNoHorizontalOverflow(page, path);
    }

    await page.goto("/Admin");
    await page.locator('form[action*="Logout"] button').click();
    await page.goto("/Admin");
    await expect(page).toHaveURL(/\/Admin\/Login/);
  });
});
