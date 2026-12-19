# Survey Platform Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Accounts with verified e-mail, a survey builder (up to 4 surveys per account), public answer pages and per-owner results dashboards.

**Architecture:** Survey definitions are versioned JSON documents validated by one C# validator; answers are normalized rows aggregated in SQL. One cookie scheme with a `kind` claim separates platform admins from members. All new mail goes through the existing outbox.

**Tech Stack:** ASP.NET Core 10 Razor Pages, Dapper, SQL Server 2022, vanilla JS (CSP `'self'`), xUnit + Testcontainers, Playwright.

**Spec:** `docs/superpowers/specs/2026-12-19-survey-platform-design.md`

## Global Constraints

- Max surveys per account: 4 (`Platform:MaxSurveysPerAccount`).
- Limits: 60 questions, 30 options, 10 matrix rows, 2,000 chars per text answer, 128 KB definition, 5,000 responses per survey.
- Tokens: 32 random bytes, SHA-256 stored, verify 24 h, reset 1 h, single use; resend cooldown 60 s.
- Member session 12 h sliding, 14 days with "keep me signed in"; admin 30 min sliding.
- Unverified accounts deleted after 7 days.
- `RateLimiting:RespondPerHour` = 60, `RateLimiting:AccountPerHour` = 10.
- No inline script/style; every string in `tools/strings.py` (en + ar).
- Existing skills survey moves to `/skills`; `/` becomes the landing page.

## Review Focus

1. Owner B requesting any URL or API of owner A's survey → 404, never data. (Task 4, 6 tests.)
2. Publishing a new version after responses exist → old responses still shown in results. (Task 4 test.)
3. Branch skips a section with a required question → submit succeeds, skipped answers discarded. (Task 5 test.)
4. Arabic + HTML payloads in titles/options → rendered escaped, layout RTL. (Task 5 test.)
5. Max-responses reached under concurrency → never exceeded. (Task 5 test.)

---

### Task 1: Schema migration 0005

**Files:** Create `src/SurveySystem.Web/Data/Migrations/0005_platform.sql`.
Tables: `Accounts`, `AccountTokens`, `Surveys`, `SurveyVersions`, `FormResponses`, `FormAnswers`, `SurveyReports` (cascade from Accounts → Surveys → Versions/Responses → Answers).
- [ ] Migration count test is dynamic; run the full test suite: all existing tests pass.
- [ ] Commit.

### Task 2: Accounts (register, verify, sign in, reset, 2FA, delete)

**Files:** Create `Features/Accounts/AccountService.cs`, `Features/Accounts/AccountTokens.cs`, `Pages/Account/*`; modify `Program.cs` (policies, kind claim, login redirects, rate-limit policy `account`), `OutboxWorker.Compose` (types `account-verify`, `account-exists`, `password-reset`), `RetentionWorker`.
**Produces:** `AccountService.RegisterAsync(email, password, culture) -> string? errorKey`, `VerifyAsync(token) -> bool`, `PasswordSignInAsync(email, password) -> LoginResult<Account>`, `RequestResetAsync(email, culture)`, `ResetAsync(token, password) -> string?`, `DeleteAsync(id, password) -> bool`.
- [ ] Tests `AccountTests`: register sends a verify mail with a working single-use link; unverified cannot sign in; register of an existing address answers identically and sends `account-exists`; reset rotates the stamp (old cookie rejected); expired token rejected; member cannot open `/Admin`, admin cannot open `/Me`.
- [ ] Implement; run; commit.

### Task 3: Definition model + validator + templates

**Files:** Create `Features/Forms/FormDefinition.cs` (records), `Features/Forms/DefinitionValidator.cs`, `Features/Forms/Templates.cs` + embedded `Features/Forms/Templates/*.json`.
**Produces:** `DefinitionValidator.Validate(string json, PlatformOptions) -> (FormDefinition? def, List<string> errors)`; `FormDefinition.Text(LocalizedText, culture)`.
- [ ] Unit tests: rejects unknown type, duplicate keys, branch to an earlier section, oversize, >60 questions; every template validates.
- [ ] Implement; run; commit.

### Task 4: Owner surveys (create with quota, draft save, publish versions, close, delete, duplicate)

**Files:** Create `Features/Forms/SurveyStore.cs`, `Pages/Me/*` (Index, Edit, Share, Results, Responses), `wwwroot/js/builder.js`, `wwwroot/css/` additions.
- [ ] Tests: 20 parallel creates → exactly 4; another owner → 404 on Edit/Results/Share/save/export; publish v2 keeps v1 responses in results.
- [ ] Implement; run; commit.

### Task 5: Respondent flow

**Files:** Create `Features/Forms/ResponseService.cs`, `Features/Forms/FormRenderer` partials, `Pages/S/*` (Answer, Thanks, Live, Report), `wwwroot/js/respond.js`.
- [ ] Tests: branching skip, max-responses race (30 parallel, max 10 → 10 rows), closed/suspended survey, duplicate per browser/e-mail, quiz score, XSS escaped, piping.
- [ ] Implement; run; commit.

### Task 6: Results analytics + CSV + live wall + QR

**Files:** `Features/Forms/ResultsService.cs`, `Features/Forms/Charts.cs` (SVG), `Features/Forms/QrSvg.cs`.
- [ ] Tests: aggregates per type, cross-filter, word cloud folding, CSV escapes formulas.
- [ ] Implement; run; commit.

### Task 7: Landing page, routing move, platform admin, docs, E2E

- [ ] `/` landing, skills survey at `/skills` (tests, k6, E2E updated), `/Admin/Platform` (reports, suspend, disable account).
- [ ] E2E: sign up → verify (file mail drop) → create from template → publish → answer as anonymous → see result; axe passes.
- [ ] README + SECURITY + ARCHITECTURE updates; full suite; push.
