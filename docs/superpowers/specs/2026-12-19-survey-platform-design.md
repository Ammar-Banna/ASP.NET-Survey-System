# Survey platform: accounts, survey builder, owner dashboards

Status: approved by the owner on 2026-12-19 ("implement the whole design").

## Intent

Turn the single fixed survey into a small Google-Forms-like platform. Anyone can open an account with their e-mail, verify it securely, build their own surveys, publish them by link, and read the results in their own dashboard. Answering a survey never requires an account. The project doubles as a portfolio piece, so the platform must be polished and safe to open to strangers.

## Goals

- Self-service accounts: register with e-mail and password, verify the e-mail by link, sign in, reset a forgotten password, optional TOTP two-factor, change password, delete account (and all its data).
- Up to **4 surveys per account** (configurable: `Platform:MaxSurveysPerAccount`).
- A survey builder with the question types and ideas listed below.
- A public answer page per survey (`/s/{publicId}`), no sign-in, works without JavaScript.
- An owner dashboard (`/Me`) with per-survey results, charts, filters, individual responses, CSV export.
- Open to strangers: abuse limits, reporting, platform-admin takedown.

## Non-goals

- Deployment to Cloudflare (deferred by the owner; keep the app host-agnostic).
- Collaborators / shared editing of one survey.
- File-upload questions (storage cost, malware risk).
- Payment or paid tiers.

## Anti-goals

- One owner ever seeing another owner's surveys or responses.
- Editing a published survey silently corrupting or orphaning existing responses.
- The platform becoming a free phishing host or a spam relay.
- Breaking the existing hardened skills survey, the platform admin area, or their tests.

## Constraints

- Stay on ASP.NET Core 10 Razor Pages + Dapper + SQL Server (embedded, ordered migrations).
- Strict CSP (`script-src 'self'; style-src 'self'`): no inline scripts or `style` attributes. Charts are server-rendered SVG with presentation attributes; widths via SVG attributes, never CSS `style`.
- English default, Arabic toggle; every UI string in `tools/strings.py`.
- Stateless instances behind a load balancer (no in-memory session state).

## Approaches considered

1. **Extend the fixed schema** (add columns per question type): impossible for user-defined questions.
2. **Survey definition as a JSON document + normalized answer rows** *(chosen)*. The definition (sections, questions, options, logic, translations) is one validated JSON document per version; each answer is a row (`FormAnswers`) so results are aggregated in SQL and filterable. Versions are immutable once published.
3. **Fully relational questions/options tables**: many joins and migrations for every new question type, and versioning becomes a copy-many-tables exercise. Rejected.

For answering: a **single page with sections**. JavaScript turns it into a one-section-at-a-time stepper with branching and live piping; without JavaScript every section shows. The server recomputes the branching path from the submitted answers, enforces "required" only on sections on that path and discards answers to skipped sections, so both modes give the same, correct result.

For the builder: a **JavaScript editor** (external, CSP-compliant, vanilla JS) that edits the JSON draft and autosaves it; the server validates every save. The builder requires JavaScript (stated on the page); answering does not.

## Accounts and sign-in

- Table `Accounts` (separate from `AdminUsers`, which become "platform admins").
- E-mail is the login. Normalized (trim, lowercase domain and local part) and unique.
- Passwords: same PBKDF2 hasher, 12–128 chars, must not contain the e-mail local part; lockout after 5 failures (atomic counter); constant-time path for unknown e-mails.
- Verification: random 32-byte token, only its SHA-256 is stored (`AccountTokens`), single use, 24 h expiry, sent through the existing outbox. The link inside the outbox payload is encrypted with Data Protection, so a database reader cannot verify or reset accounts.
- Sign-in requires a verified e-mail; an unverified account gets "check your inbox" with a resend button (cooldown 60 s per account).
- No account enumeration: register, resend and forgot-password always answer the same. Registering an existing address sends that owner an "you already have an account" e-mail instead.
- Password reset: 1 h token; a successful reset rotates the security stamp (signs out every session) and clears lockout.
- Optional TOTP 2FA, reusing the existing `Totp` code and pending-2FA cookie pattern.
- One cookie scheme; claim `kind` = `admin` or `member`. Policies `Admin` and `Member`. Admin sessions: 30 min sliding (as today). Member sessions: 12 h sliding, or 14 days with "keep me signed in".
- Unverified accounts are deleted after 7 days; expired tokens cleaned by the retention worker.
- Account deletion requires the password and deletes surveys and responses (FK cascade).

## Surveys

- Table `Surveys`: `SurveyID`, `PublicId` (10 random base32 chars, unguessable), `OwnerID`, `Title` (denormalized for lists), `Status` (0 draft, 1 open, 2 closed, 3 suspended by platform admin), `DraftJson`, `PublishedVersion`, `ResponseCount`, `MaxResponses`, `CloseAt`, timestamps.
- Table `SurveyVersions(SurveyID, Version, DefinitionJson, PublishedAt)`: immutable. Each response stores its version.
- Quota of 4 surveys is enforced atomically in the INSERT (`WHERE (SELECT COUNT(*) ...) < @max` under an update lock on the owner row), so parallel requests cannot exceed it.
- Limits (configurable): 60 questions per survey, 30 options per question, 10 matrix rows, 2,000 chars per text answer, 128 KB per definition, 5,000 responses per survey.

### Question types

| Type | Answer rows |
|---|---|
| Short text, long text, e-mail, number, date | `TextValue` / `NumberValue` |
| Single choice, dropdown | `OptionKey` |
| Multiple choice (with optional min/max picks) | one row per `OptionKey` |
| Linear scale (2–11 points, end labels) | `NumberValue` |
| Star rating (3–10 stars) | `NumberValue` |
| Emoji mood (5 faces) | `NumberValue` 1–5 |
| NPS (0–10) | `NumberValue` |
| Slider (min, max, step, end labels) | `NumberValue` |
| Matrix (rows × columns, one pick per row) | `RowKey` + `OptionKey` |
| Ranking (order the options) | `OptionKey` + `NumberValue` = rank |
| This or that (pairwise duels between options) | `OptionKey` = winner, `RowKey` = loser |
| Statement (text block, no answer) | none |

### Distinctive features

- **Sections + branching:** a single-choice or dropdown option can jump to a later section or to the end.
- **Answer piping:** `{{q:KEY}}` in a question title or description is replaced by an earlier answer, live in the browser and in the stored rendering.
- **Bilingual surveys:** each text has `en` and/or `ar`; the respondent sees their UI language, falling back to the survey's primary language.
- **Quiz mode:** points and correct answers on choice questions, an explanation per question, score shown on the thank-you page, score stored per response.
- **Duplicate policy per survey:** none, once per browser (random cookie, stored only as a salted hash), or once per e-mail (asks for an e-mail; stored as a salted hash plus the address, consent required).
- **Auto-close:** at a date and/or after N responses, enforced atomically with the response insert.
- **Live results wall** (`/s/{id}/live`): a big-screen view with a QR code, auto-refreshing charts; owner-only unless the owner makes results public.
- **Results dashboard:** summary tiles, per-question SVG charts with tables, cross-filter every chart by one answer, word cloud for text answers using the same Arabic/Latin folding as the admin search, individual responses with delete, CSV export.
- **Templates:** skills survey (the original one), event feedback, course quiz, NPS, team retro "this or that"; all bilingual.
- **Preview** as a respondent before publishing; **share** panel with link, copy button and QR code.
- **Estimated time** shown to respondents, computed from the question mix.

## Respondent page

- `/s/{publicId}`: title, description, sections, progress, answer controls; `noindex`.
- Footer on every user survey: "Created by a user of Survey System. Never enter passwords here." plus a **Report** link (`/s/{id}/report`), stored in `SurveyReports` for the platform admin.
- Idempotency token (unique), rate limit per IP (`RateLimiting:RespondPerHour`, default 60, higher than the skills survey because classrooms share an IP).
- Submit transaction: increment `ResponseCount` with a guarded UPDATE (open, not past `CloseAt`, under `MaxResponses`), insert the response, insert answers via OPENJSON. If the guard fails, the survey is shown as closed and nothing is stored.

## Platform admin

- Existing `/Admin` keeps the skills survey. New `/Admin/Platform`: counts, open reports, suspend or restore a survey, disable or enable an account (disabling rotates its stamp and suspends its surveys).

## Routing

- `/` becomes the platform landing page (what it is, templates, sign-up call to action).
- The original skills survey moves to `/skills`, unchanged in behaviour; its admin stays at `/Admin`.
- `/Account/*` sign-up/sign-in pages; `/Me` dashboard and `/Me/Surveys/{id}/{Edit|Results|Share|Responses}`.

## Security tests to add

Ownership isolation (another owner gets 404 on every survey URL and API), quota race (20 parallel creates → exactly 4), max-responses race, enumeration-safe register/forgot, token single use and expiry, unverified cannot sign in, reset rotates the stamp, definition validator rejects oversize and malformed input, XSS payloads in titles render inert, suspended survey returns 410, branching skips required questions on skipped sections.

## Left to the builder

Exact visual layout within the existing design system, chart details within the dataviz rules, wording of strings (English + Arabic), template contents.
