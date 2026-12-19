// Shared helpers for the k6 load tests. See tests/load/README.md.
import http from "k6/http";
import { check } from "k6";
import exec from "k6/execution";

export const BASE = __ENV.BASE_URL || "http://localhost:8080";
export const ADMIN_USER = __ENV.ADMIN_USER || "admin";
export const ADMIN_PASSWORD = __ENV.ADMIN_PASSWORD || "ChangeMe-Dev-Only-2026";

export function hidden(html, name) {
  const m = html.match(new RegExp(`name="${name.replace(".", "\\.")}"[^>]*value="([^"]*)"`)) ||
            html.match(new RegExp(`value="([^"]*)"[^>]*name="${name.replace(".", "\\.")}"`));
  return m ? m[1] : "";
}

const FIRST = ["Sara", "Omar", "Lina", "Yusuf", "Maya", "Khalid", "Noor", "Daniel", "Aisha", "Chen", "Fatima", "Lucas"];
const LAST = ["Al-Harbi", "Haddad", "Nguyen", "Okafor", "Schmidt", "Al-Qahtani", "Rossi", "Kowalski", "Tanaka", "Mansour"];
const AR = ["سارة العتيبي", "محمد آل سعود", "ليلى حداد", "يوسف القحطاني", "نورة الشمري"];

/** One realistic survey submission: GET the form (token + antiforgery), POST it. Returns the POST response. */
export function submitSurvey(tags = {}) {
  const form = http.get(`${BASE}/skills`, { tags: { name: "GET /skills", ...tags } });
  check(form, { "form 200": (r) => r.status === 200 });
  const html = form.body || "";
  const id = `${exec.vu.idInTest}-${exec.vu.iterationInScenario}-${Date.now()}-${Math.floor(Math.random() * 1e6)}`;
  const arabic = Math.random() < 0.25;
  const payload = {
    __RequestVerificationToken: hidden(html, "__RequestVerificationToken"),
    "Input.SubmissionToken": hidden(html, "Input.SubmissionToken"),
    "Input.Email": `load.${id}@example.com`,
    "Input.FullName": arabic ? AR[id.length % AR.length] : `${FIRST[Math.floor(Math.random() * FIRST.length)]} ${LAST[Math.floor(Math.random() * LAST.length)]}`,
    "Input.AgeId": String(2 + Math.floor(Math.random() * 5)),
    "Input.GenderId": String(1 + Math.floor(Math.random() * 3)),
    "Input.CountryId": String([1, 2, 3, 4, 5, 6, 99][Math.floor(Math.random() * 7)]),
    "Input.SkillIds": String(1 + Math.floor(Math.random() * 8)),
    "Input.Consent": "true",
  };
  const res = http.post(`${BASE}/skills`, payload, { redirects: 0, tags: { name: "POST /skills (submit)", ...tags } });
  check(res, { "submit 302 → /Thanks": (r) => r.status === 302 && (r.headers["Location"] || "").includes("/Thanks") });
  return res;
}

/** Logs this VU in (cookie jar keeps the auth cookie). */
export function login() {
  const page = http.get(`${BASE}/Admin/Login`, { tags: { name: "GET /Admin/Login" } });
  const res = http.post(`${BASE}/Admin/Login`, {
    __RequestVerificationToken: hidden(page.body || "", "__RequestVerificationToken"),
    UserName: ADMIN_USER,
    Password: ADMIN_PASSWORD,
  }, { redirects: 0, tags: { name: "POST /Admin/Login" } });
  check(res, { "login 302": (r) => r.status === 302 });
  return res;
}
