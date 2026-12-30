// "Worst day": the survey link is shared widely (e.g. a university-wide announcement) while admins
// watch the dashboard. Mixed open-model traffic + an idempotency race, all at once.
//   submit spike: ramps to PEAK submits/s, holds, then drops
//   readers:      people who open the form and leave (3x the submitters)
//   admins:       5 admins refreshing/searching the dashboard
//   race:         the same form posted 5x in parallel (double-click / flaky mobile retry) → exactly one row
import http from "k6/http";
import { check } from "k6";
import { Counter } from "k6/metrics";
import { BASE, hidden, submitSurvey } from "./lib.js";
import { dashboard } from "./critical-paths.js";

const PEAK = Number(__ENV.PEAK || 40);
const HOLD = __ENV.HOLD || "60s";
const raceAttempts = new Counter("race_forms");

export const options = {
  noCookiesReset: true, // keep each admin VU signed in across iterations (k6 clears the jar per iteration by default)
  scenarios: {
    submit_spike: { executor: "ramping-arrival-rate", exec: "submit", startRate: 2, timeUnit: "1s", preAllocatedVUs: 100, maxVUs: 800,
                    stages: [{ target: PEAK, duration: "10s" }, { target: PEAK, duration: HOLD }, { target: 2, duration: "10s" }] },
    readers: { executor: "ramping-arrival-rate", exec: "read", startRate: 6, timeUnit: "1s", preAllocatedVUs: 50, maxVUs: 400,
               stages: [{ target: PEAK * 3, duration: "10s" }, { target: PEAK * 3, duration: HOLD }, { target: 6, duration: "10s" }] },
    admins: { executor: "constant-vus", exec: "admin", vus: 5, duration: "80s" },
    race: { executor: "per-vu-iterations", exec: "race", vus: 10, iterations: 5, startTime: "15s", maxDuration: "60s" },
  },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    "http_req_duration{name:POST /skills (submit)}": ["p(95)<1000"],
    "http_req_duration{name:GET /skills}": ["p(95)<800"],
    "http_req_duration{name:GET /Admin}": ["p(95)<1500"],
  },
  summaryTrendStats: ["avg", "med", "p(90)", "p(95)", "p(99)", "max"],
};

export function submit() { submitSurvey(); }
export function read() { check(http.get(`${BASE}/skills`, { tags: { name: "GET /skills" } }), { "form 200": (r) => r.status === 200 }); }
export function admin() { dashboard(); }

export function race() {
  const html = http.get(`${BASE}/skills`, { tags: { name: "GET /skills" } }).body || "";
  const email = `race.${__VU}.${__ITER}.${Date.now()}@example.com`;
  const body = {
    __RequestVerificationToken: hidden(html, "__RequestVerificationToken"),
    "Input.SubmissionToken": hidden(html, "Input.SubmissionToken"),
    "Input.Email": email, "Input.FullName": "Race Condition", "Input.AgeId": "3", "Input.GenderId": "1",
    "Input.CountryId": "1", "Input.SkillIds": "2", "Input.Consent": "true",
  };
  const req = { method: "POST", url: `${BASE}/skills`, body, params: { redirects: 0, tags: { name: "POST /skills (race)" } } };
  const responses = http.batch([req, req, req, req, req]);
  raceAttempts.add(1);
  // Every copy must land on /Thanks (the replay is answered as success), none may error.
  check(responses, { "race: all 5 copies answered 302": (rs) => rs.every((r) => r.status === 302) });
}
