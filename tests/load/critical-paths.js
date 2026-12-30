// Critical paths under realistic concurrency, one scenario at a time:
//   SCENARIO=submit     public survey submit (GET form + POST), open-model arrival rate
//   SCENARIO=dashboard  VUS signed-in admins loading the dashboard and live-searching back-to-back
//   SCENARIO=login      admins signing in (PBKDF2 is deliberately expensive)
import http from "k6/http";
import { check, sleep } from "k6";
import { BASE, submitSurvey, login } from "./lib.js";

const SCENARIO = __ENV.SCENARIO || "submit";
const RATE = Number(__ENV.RATE || 20);          // iterations per second at plateau
const DURATION = __ENV.DURATION || "60s";

const scenarios = {
  submit: { executor: "ramping-arrival-rate", exec: "submit", startRate: 1, timeUnit: "1s", preAllocatedVUs: 50, maxVUs: 400,
            stages: [{ target: RATE, duration: "15s" }, { target: RATE, duration: DURATION }, { target: 0, duration: "5s" }] },
  // Closed model: a fixed pool of signed-in admins hammering the dashboard with no think time.
  // (An open model keeps adding VUs under latency, and every new VU pays a PBKDF2 login: that measures
  // login CPU, not the dashboard. Real deployments have a handful of admins.)
  dashboard: { executor: "constant-vus", exec: "dashboard", vus: Number(__ENV.VUS || 10), duration: DURATION },
  login: { executor: "constant-arrival-rate", exec: "loginOnly", rate: RATE, timeUnit: "1s", duration: DURATION, preAllocatedVUs: 20, maxVUs: 200 },
};

export const options = {
  noCookiesReset: true, // keep each admin VU signed in across iterations (k6 clears the jar per iteration by default)
  scenarios: { [SCENARIO]: scenarios[SCENARIO] },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    checks: ["rate>0.99"],
    "http_req_duration{name:POST /skills (submit)}": ["p(95)<800"],
    "http_req_duration{name:GET /skills}": ["p(95)<500"],
    "http_req_duration{name:GET /Admin}": ["p(95)<800"],
    "http_req_duration{name:GET /Admin?handler=Rows}": ["p(95)<500"],
  },
  summaryTrendStats: ["avg", "med", "p(90)", "p(95)", "p(99)", "max"],
};

export function submit() { submitSurvey(); }

const TERMS = ["sara", "omar", "سارة", "محمد", "example.com", "al-", "nguyen", "zz-no-match"];
export function dashboard() {
  // First iteration of a VU (or an expired session) is redirected to login; sign in once and keep the cookie.
  let res = http.get(`${BASE}/Admin`, { redirects: 0, tags: { name: "GET /Admin" } });
  if (res.status === 302) { login(); res = http.get(`${BASE}/Admin`, { redirects: 0, tags: { name: "GET /Admin" } }); }
  check(res, { "dashboard 200": (r) => r.status === 200 });
  const q = encodeURIComponent(TERMS[Math.floor(Math.random() * TERMS.length)]);
  const rows = http.get(`${BASE}/Admin?handler=Rows&q=${q}`, { headers: { "X-Requested-With": "fetch" }, tags: { name: "GET /Admin?handler=Rows" } });
  check(rows, { "search 200": (r) => r.status === 200 });
}

export function loginOnly() { http.cookieJar().clear(BASE); login(); }
