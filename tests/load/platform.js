// Platform paths under load: people answering a shared survey, its owner watching results, new sign-ups.
//   SCENARIO=respond   open model: GET /s/{id} + POST, ramp to RATE/s (a link going viral)
//   SCENARIO=owner     VUS owners: dashboard, results, live wall poll and a builder autosave, no think time
//   SCENARIO=signup    sign-ups at SIGNUP_RATE/s (password hashing + outbox insert)
//   SCENARIO=mixed     all three at once (the worst day)
// Setup creates one verified owner (through Mailpit) and publishes a two-question survey.
import http from "k6/http";
import { check, sleep, fail } from "k6";
import exec from "k6/execution";
import { BASE, hidden } from "./lib.js";

const MAILPIT = __ENV.MAILPIT_URL || "http://localhost:8025";
const SCENARIO = __ENV.SCENARIO || "respond";
const RATE = Number(__ENV.RATE || 20);
const VUS = Number(__ENV.VUS || 5);
const DURATION = __ENV.DURATION || "60s";
const THINK = Number(__ENV.THINK || 0);              // seconds an owner pauses between refreshes (0 = stress)
const SIGNUP_RATE = Number(__ENV.SIGNUP_RATE || 1);  // sign-ups per second in the signup and mixed scenarios
const PASSWORD = "Load-Test-Phrase-2026";

http.setResponseCallback(http.expectedStatuses({ min: 200, max: 399 }, 409)); // 409 = the builder's correct answer to a stale revision

const all = {
  respond: { executor: "ramping-arrival-rate", exec: "respond", startRate: 1, timeUnit: "1s", preAllocatedVUs: 50, maxVUs: 400,
             stages: [{ target: RATE, duration: "15s" }, { target: RATE, duration: DURATION }, { target: 0, duration: "5s" }] },
  owner: { executor: "constant-vus", exec: "owner", vus: VUS, duration: DURATION },
  signup: { executor: "constant-arrival-rate", exec: "signup", rate: SIGNUP_RATE, timeUnit: "1s",
            duration: DURATION, preAllocatedVUs: 20, maxVUs: 100 },
};
const scenarios = SCENARIO === "mixed" ? all : { [SCENARIO]: all[SCENARIO] };

export const options = {
  noCookiesReset: true,
  setupTimeout: "120s",
  scenarios,
  thresholds: {
    http_req_failed: ["rate<0.01"],
    checks: ["rate>0.99"],
    "http_req_duration{name:GET /s/{id}}": ["p(95)<500"],
    "http_req_duration{name:POST /s/{id}}": ["p(95)<800"],
    "http_req_duration{name:GET /Me/Surveys/{id}/Results}": ["p(95)<1000"],
    "http_req_duration{name:PUT draft}": ["p(95)<800"],
    "http_req_duration{name:POST /Account/Register}": ["p(95)<1500"],
  },
  summaryTrendStats: ["avg", "med", "p(90)", "p(95)", "p(99)", "max"],
};

const DEFINITION = {
  v: 1, primary: "en", languages: ["en"], title: { en: "Load test survey" },
  settings: { dedup: "none", showProgress: false },
  sections: [{ key: "a", questions: [
    { key: "rate", type: "single", title: { en: "How was it?" }, required: true,
      options: [{ key: "good", label: { en: "Good" } }, { key: "ok", label: { en: "OK" } }, { key: "bad", label: { en: "Bad" } }] },
    { key: "why", type: "long_text", title: { en: "Why?" } },
  ] }],
};

function register(email, name) {
  const page = http.get(`${BASE}/Account/Register`, { tags: { name: "GET /Account/Register" } });
  return http.post(`${BASE}/Account/Register`, {
    __RequestVerificationToken: hidden(page.body || "", "__RequestVerificationToken"),
    DisplayName: name, Email: email, Password: PASSWORD, ConfirmPassword: PASSWORD, AcceptTerms: "true",
  }, { redirects: 0, tags: { name: "POST /Account/Register" } });
}

function signIn(email) {
  const page = http.get(`${BASE}/Account/Login`, { tags: { name: "GET /Account/Login" } });
  const res = http.post(`${BASE}/Account/Login`, {
    __RequestVerificationToken: hidden(page.body || "", "__RequestVerificationToken"), Email: email, Password: PASSWORD,
  }, { redirects: 0, tags: { name: "POST /Account/Login" } });
  check(res, { "owner signed in": (r) => r.status === 302 });
}

export function setup() {
  const email = `owner.${Date.now()}@example.com`;
  if (register(email, "Load Owner").status !== 302) fail("register failed");
  let link = "";
  for (let i = 0; i < 30 && !link; i++) {
    sleep(1);
    const found = http.get(`${MAILPIT}/api/v1/search?query=${encodeURIComponent("to:" + email)}`).json("messages") || [];
    if (found.length) {
      const text = http.get(`${MAILPIT}/api/v1/message/${found[0].ID}`).json("Text") || "";
      const m = text.match(/(\/Account\/Verify\?token=[^\s]+)/);
      if (m) link = m[1];
    }
  }
  if (!link) fail("no verification mail in Mailpit");
  const verifyPage = http.get(`${BASE}${link}`);
  const token = decodeURIComponent(link.split("token=")[1]);
  const verified = http.post(`${BASE}/Account/Verify`, { __RequestVerificationToken: hidden(verifyPage.body, "__RequestVerificationToken"), token }, { redirects: 0 });
  if (verified.status !== 302) fail(`verify failed: ${verified.status}`);

  const newPage = http.get(`${BASE}/Me/New`);
  const created = http.post(`${BASE}/Me/New`, { __RequestVerificationToken: hidden(newPage.body, "__RequestVerificationToken") }, { redirects: 0 });
  const id = (created.headers["Location"] || "").match(/\/Me\/Surveys\/(\d+)\/Edit/)?.[1];
  if (!id) fail(`create failed: ${created.status}`);
  const edit = http.get(`${BASE}/Me/Surveys/${id}/Edit`);
  const csrf = (edit.body.match(/data-csrf="([^"]+)"/) || [])[1];
  const draft = http.get(`${BASE}/Me/api/surveys/${id}/draft`).json();
  const saved = http.put(`${BASE}/Me/api/surveys/${id}/draft`, JSON.stringify({ definition: DEFINITION, revision: draft.revision }),
    { headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf } });
  if (saved.status !== 200) fail(`save failed: ${saved.status} ${saved.body}`);
  const published = http.post(`${BASE}/Me/Surveys/${id}/Edit?handler=Publish`, { __RequestVerificationToken: hidden(edit.body, "__RequestVerificationToken") }, { redirects: 0 });
  if (published.status !== 302) fail(`publish failed: ${published.status}`);
  const share = http.get(`${BASE}/Me/Surveys/${id}/Share`);
  const pid = (share.body.match(/\/s\/([A-Za-z0-9_-]+)/) || [])[1];
  if (!pid) fail("no public link on the share page");
  return { email, id, pid };
}

const WORDS = ["Quick and clear", "Too long", "أعجبني التنظيم", "Loved the examples", "الصوت كان ضعيفاً", "Could use more breaks"];

export function respond(data) {
  http.cookieJar().clear(BASE); // every iteration is a new person
  const page = http.get(`${BASE}/s/${data.pid}`, { tags: { name: "GET /s/{id}" } });
  check(page, { "answer page 200": (r) => r.status === 200 });
  const body = page.body || "";
  const res = http.post(`${BASE}/s/${data.pid}`, {
    __RequestVerificationToken: hidden(body, "__RequestVerificationToken"),
    token: hidden(body, "token"),
    started: hidden(body, "started"),
    "a.rate": ["good", "ok", "bad"][exec.scenario.iterationInTest % 3],
    "a.why": WORDS[exec.scenario.iterationInTest % WORDS.length],
  }, { redirects: 0, tags: { name: "POST /s/{id}" } });
  check(res, { "answer accepted → done": (r) => r.status === 302 && (r.headers["Location"] || "").includes("/done") });
}

export function owner(data) {
  let me = http.get(`${BASE}/Me`, { redirects: 0, tags: { name: "GET /Me" } });
  if (me.status === 302) { signIn(data.email); me = http.get(`${BASE}/Me`, { redirects: 0, tags: { name: "GET /Me" } }); }
  check(me, { "dashboard 200": (r) => r.status === 200 });
  const results = http.get(`${BASE}/Me/Surveys/${data.id}/Results`, { tags: { name: "GET /Me/Surveys/{id}/Results" } });
  check(results, { "results 200": (r) => r.status === 200 });
  const live = http.get(`${BASE}/s/${data.pid}/live?handler=Fragment`, { headers: { "X-Requested-With": "fetch" }, tags: { name: "GET live fragment" } });
  check(live, { "live 200": (r) => r.status === 200 });
  // Autosave: several owners (tabs) race on one survey; 409 for the losers is the designed outcome.
  const edit = http.get(`${BASE}/Me/Surveys/${data.id}/Edit`, { tags: { name: "GET builder" } });
  const csrf = ((edit.body || "").match(/data-csrf="([^"]+)"/) || [])[1];
  const draft = http.get(`${BASE}/Me/api/surveys/${data.id}/draft`, { tags: { name: "GET draft" } }).json();
  const save = http.put(`${BASE}/Me/api/surveys/${data.id}/draft`, JSON.stringify({ definition: DEFINITION, revision: draft.revision }),
    { headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf }, tags: { name: "PUT draft" } });
  check(save, { "autosave saved or conflict": (r) => r.status === 200 || r.status === 409 });
  if (THINK > 0) sleep(THINK * (0.5 + Math.random()));
}

export function signup() {
  http.cookieJar().clear(BASE);
  const id = `${exec.vu.idInTest}.${exec.scenario.iterationInTest}.${Date.now()}`;
  const res = register(`load.${id}@example.com`, "Load Signup");
  check(res, { "sign-up → check e-mail": (r) => r.status === 302 && (r.headers["Location"] || "").includes("/Account/CheckEmail") });
}
