const { test, expect } = require("@playwright/test");
const { signUp } = require("./helpers");

const option = (key, label, goto) => ({ key, label: { en: label }, goto });
const definition = (sections) => ({ v: 1, primary: "en", languages: ["en"], title: { en: "Old title" }, settings: { showProgress: true }, sections });

// q1 can jump over "middle", whose question is required.
const BRANCHING = definition([
  { key: "first", title: { en: "First" }, questions: [
    { key: "q1", type: "single", title: { en: "Pet?" }, options: [option("yes", "Yes"), option("no", "No", "last")] },
    { key: "name", type: "short_text", title: { en: "Your name" } }] },
  { key: "middle", title: { en: "Middle" }, questions: [{ key: "q2", type: "short_text", required: true, title: { en: "Pet name" } }] },
  { key: "last", title: { en: "Last" }, questions: [{ key: "q3", type: "short_text", required: true, title: { en: "Anything else" } }] },
]);

test.describe.serial("builder and answering", () => {
  let page, edit, link;

  /** Stores a definition through the builder's own API, then opens the builder on it. */
  async function load(def) {
    await page.goto(edit);
    const status = await page.evaluate(async (d) => {
      const b = document.getElementById("builder").dataset;
      const res = await fetch(b.api, { method: "PUT", headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": b.csrf }, body: JSON.stringify({ definition: d, revision: b.revision }) });
      return res.status;
    }, def);
    expect(status).toBe(200);
    await page.goto(edit);
  }
  const title = () => page.locator(".b-head input").first();
  const status = () => page.locator("[data-save-status]");
  const publish = () => page.locator("[data-publish-form] button");
  const published = async () => { await publish().click(); await expect(page).toHaveURL(/\/Share$/); };

  test.beforeAll(async ({ browser, request }, info) => {
    test.setTimeout(60_000);
    page = await browser.newPage({ ...info.project.use, baseURL: info.project.use.baseURL });
    await signUp(page, request);
    await page.goto("/Me/New");
    await page.locator('form:has(input[name="template"]) button[type="submit"]').first().click();
    await expect(page).toHaveURL(/\/Edit/);
    edit = page.url().replace(/\?.*/, "");
  });
  test.afterAll(() => page.close());

  test("publishing with edits the server refused is stopped, and works once they are fixed", async () => {
    const slider = definition([{ key: "s1", questions: [{ key: "q1", type: "slider", title: { en: "How much" }, min: 0, max: 10, step: 1 }] }]);
    await load(slider);
    await title().fill("New title");
    const max = page.getByLabel("Maximum", { exact: false }).first();
    await max.fill("-5");
    await expect(status()).toHaveAttribute("data-kind", "error");

    await publish().click();
    await expect(page.locator(".builder-issues")).toBeVisible();
    await expect(publish()).not.toHaveClass(/is-busy/);
    await expect(page).toHaveURL(/\/Edit/);

    await max.fill("10");
    await published();
    link = await page.locator("#share-link").inputValue();
    await page.goto(new URL(link).pathname);
    await expect(page.locator("h1")).toHaveText("New title");
  });

  test("publishing while offline can be tried again without reloading", async () => {
    await page.goto(edit);
    await page.route("**/Me/api/**", (r) => r.abort());
    await title().fill("Typed offline");
    await publish().click();
    await expect(status()).toHaveAttribute("data-kind", "error");
    await expect(publish()).not.toHaveClass(/is-busy/);
    await page.unroute("**/Me/api/**");
    await published();
  });

  test("removing an option or moving a question never leaves a rule nobody can see", async () => {
    await load(definition([
      { key: "s1", questions: [{ key: "q1", type: "multi", maxPicks: 3, title: { en: "Pick" }, options: [option("a", "A"), option("b", "B"), option("c", "C")] }] },
      { key: "s2", questions: [{ key: "q2", type: "single", title: { en: "Go" }, options: [option("a", "A", "s3"), option("b", "B")] }] },
      { key: "s3", questions: [] },
    ]));
    await page.locator('[data-qcard="q1"] .b-option .btn-danger-ghost').last().click();
    await page.locator('[data-qcard="q2"] .b-q-head .b-tools button').nth(1).click(); // down, into the section it jumps to
    await expect(page.locator('[data-section="s3"] [data-qcard="q2"]')).toBeVisible();
    await expect(status()).toHaveAttribute("data-kind", "ok");
    await expect(page.locator('[data-qcard="q1"] .b-row select').last()).toHaveValue("2");
  });

  test("Enter goes to the next section instead of sending a half-finished survey", async () => {
    await load(BRANCHING);
    await published();
    await page.goto(new URL(link).pathname);
    await page.getByLabel("Your name").press("Enter");
    await expect(page.locator('[data-section="middle"]')).toBeVisible();
    await expect(page).not.toHaveURL(/done/);
    await page.getByLabel("Pet name").press("Enter"); // required and empty: stays
    await expect(page.locator('[data-section="middle"] .field-error')).toBeVisible();
    await page.getByLabel("Pet name").fill("Rex");
    await page.getByLabel("Pet name").press("Enter");
    await page.getByLabel("Anything else").fill("No");
    await page.getByLabel("Anything else").press("Enter");
    await expect(page).toHaveURL(/\/done/);
  });

  test("after a server error, a section the answers skip does not block sending", async () => {
    await page.goto(new URL(link).pathname);
    await page.locator('input[value="no"]').check({ force: true });
    // Send it as a browser without the script's checks would: the required last question is empty.
    await page.evaluate(() => document.querySelector("[data-respond]").submit());
    await expect(page.locator(".respond-form .notice-danger")).toBeVisible();
    await expect(page.locator('[data-section="middle"]')).toBeHidden();
    await page.getByLabel("Anything else").fill("Done now");
    await page.locator("[data-submit-row] button[type=submit]").click();
    await expect(page).toHaveURL(/\/done/);
  });

  test("the closing time is kept on the other side of a clock change", async ({ browser }, info) => {
    const berlin = await browser.newContext({ ...info.project.use, timezoneId: "Europe/Berlin", storageState: await page.context().storageState() });
    const p = await berlin.newPage();
    const year = new Date().getFullYear() + 1;
    for (const value of [`${year}-01-15T12:00`, `${year}-07-01T12:00`]) {
      await p.goto(edit.replace("Edit", "Share"));
      await p.locator("#CloseAt").evaluate((el, v) => { el.value = v; }, value);
      await p.locator('form:has(#CloseAt) button[type="submit"]').click();
      await expect(p.locator(".toast")).toBeVisible();
      await expect(p.locator("#CloseAt")).toHaveValue(value);
    }
    await berlin.close();
  });

  test("a plain click on delete asks first, a second one confirms", async () => {
    await page.goto(edit);
    const del = page.locator(".hold-button").last();
    await del.dispatchEvent("click");
    await expect(del).toContainText("Press again to confirm");
    await expect(page).toHaveURL(/\/Edit/);
    await page.waitForTimeout(700);
    await del.dispatchEvent("click");
    await expect(page).toHaveURL(/\/Me$/);
  });
});
