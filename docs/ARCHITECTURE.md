# Architecture

## Summary

A **modular monolith** on ASP.NET Core 10 (LTS) with Razor Pages, Dapper and SQL Server 2022. Stateless instances run behind a load balancer. Slow work (e-mail) goes through a transactional outbox. Everything a request needs is either in SQL Server or in a per-instance memory cache that is safe to lose.

```mermaid
flowchart LR
  U[Browser] -->|HTTPS| E[Edge / CDN / WAF<br/>optional in prod]
  E --> LB[Load balancer<br/>Caddy · least_conn · /health/live]
  LB --> A1[App instance 1]
  LB --> A2[App instance N]
  subgraph App [Each instance: same image, no local state]
    P[Razor Pages<br/>Survey · Admin] --> S[Features<br/>Survey · Admin · Notifications]
    S --> C[(Memory cache<br/>lookups 10 min · stats 30 s)]
    W[Background workers<br/>Outbox · Retention]
  end
  A1 & A2 --> DB[(SQL Server<br/>responses · outbox · DP keys · audit)]
  W -->|lease + UPDLOCK/READPAST| DB
  W -->|timeout · retry · circuit breaker · daily cap| SMTP[E-mail provider]
  A1 & A2 -. /metrics · OTLP .-> O[Prometheus / OTel collector]
```

### Code layout

| Folder | Responsibility |
|---|---|
| `Startup` | One file per start-up topic, called in order from `Program.cs`: observability, sign-in, rate limits, services, request pipeline, small endpoints |
| `Features/Accounts` | Member accounts: sign-up and e-mail links, sign-in and two-step verification, settings |
| `Features/Forms` | The survey builder's model and checks, publishing, answering, results |
| `Features/Survey` | Input rules (normalisation, search folding), validation, atomic submit, lookup cache |
| `Features/Admin` | Accounts, password + TOTP 2FA, responses repository, CSV export, audit log |
| `Features/Notifications` | E-mail senders (Log/File/SMTP), outbox worker, retention worker, dead-letter admin |
| `Infrastructure` | Options, DB access, migrations, Data Protection key store, metrics, PII masking, middleware, CLI |
| `Localization` | JSON localizer (English default, Arabic RTL), number and date formatting |
| `Data/Migrations` | Embedded, ordered SQL scripts, applied once under an app lock |
| `Pages` | Razor Pages: public survey and admin area |

Modules talk through plain C# classes in one process. There is no shared mutable state between requests other than the cache. That keeps a later split possible, but nothing here needs one.

---

## Survey platform (members build their own surveys)

- **Definition as a document, answers as rows.** A survey is a JSON definition (sections → questions → options, bilingual texts, settings) validated by `DefinitionValidator` (lenient for drafts, strict for publishing). Publishing copies it into an immutable `SurveyVersions` row; each response records its version, so editing a live survey never corrupts earlier answers and retired questions stay in the results. Answers are normalised into `FormAnswers` (question, option, row, number, text), so every chart is one grouped SQL query, and a cross-filter is one extra `EXISTS`.
- **One page, server-authoritative branching.** The answer page renders every section; `respond.js` turns it into a stepper with progress, piping, sliders, drag-to-rank and one-at-a-time duels. Without JavaScript it still works: the server recomputes the path from the posted answers, enforces "required" only on visited sections and discards answers to skipped ones.
- **Builder.** A vanilla-JS editor (`builder.js`) over a small JSON API (`GET/PUT /Me/api/surveys/{id}/draft`) with debounced autosave, optimistic concurrency, undo, and inline validation issues mapped back to the question.
- **Limits in the database, not just the UI.** The per-account quota (4) and per-survey response caps are enforced inside transactions so they hold under parallel requests.
- **Privacy by default.** Results are private unless the owner opts in; the live wall never shows raw text; respondents need no account; browser dedup stores only a per-survey hash.

## The 15 scalability topics: decisions

**Now** = implemented and tested. **Deferred** = designed, with a trigger that says when. **No** = not needed, with the reason.

| # | Topic | Decision | What exactly, and why |
|---|---|---|---|
| 1 | **Load balancing** | **Now** | Caddy `least_conn` (requests are short and uneven, so least-connections beats round-robin). Active health check on `/health/live`, passive ejection on connection failure, 3 s retry onto another instance. Readiness (`/health/ready`, needs SQL) is **not** used for LB ejection, because all instances share one DB and would be ejected together (found and fixed in the load test). Instances are stateless, so no sticky sessions. |
| 2 | **CDN** | **Now (app side) / Deferred (edge)** | Static files are fingerprinted (`site.<hash>.css`), served `Cache-Control: max-age=31536000, immutable` with pre-compressed Brotli/Gzip. Invalidation is automatic: a changed file gets a new URL. HTML is `no-store`. Putting Cloudflare/Front Door/CloudFront in front is a DNS change. Trigger: users far from the server, or the need for a WAF. Total static payload is small (one CSS, one JS, 4 self-hosted fonts). |
| 3 | **Caching** | **Now** | *Lookups* (ages, genders, countries, skills): read on every page, change only with a migration. Key `lookups:v1`, TTL 10 min ± 10 % jitter (no synchronized expiry), single-flight refresh (no stampede), bounded `MemoryCache` (`SizeLimit`, LRU-like compaction). *Dashboard stats*: 30 s per culture, single-flight, invalidated on delete. Hit/miss counted in `cache_requests_total`. Measured effect: submit p95 1,981 → 82 ms. No distributed cache: per-instance copies of tiny, rarely changing data are cheaper and remove a dependency. |
| 4 | **Rate limiting** | **Now** | Per IP: general 300/min, submit 10/hour, login+2FA 10 per 15 min. `429` with `Retry-After` and a localised page that says when to retry. Only trusted proxies may set the client IP. Per-instance counters (documented limit). |
| 5 | **Horizontal scaling** | **Now** | Order of moves: (1) bigger box, a config change with no code change, fine as a quick fix; (2) more identical instances behind the LB (done); (3) only then the database. Measured: 1 → 2 instances cut submit p95 from 400 to 82 ms at 300 submits/s. Auto-scaling works because nothing is stored locally: Data Protection keys live in SQL, sessions are signed cookies, workers coordinate through DB leases. |
| 6 | **Indexing** | **Now** | Indexes come from real queries: unique `EmailNormalized` (one response per person, race winner), unique `SubmissionToken` (idempotency), `(SubmissionDate DESC, ResponseID DESC) INCLUDE (SearchKey, EmailNormalized)` (newest-first paging and search scan on a narrow index), `CountryID`, `ResponseSkills(SkillID)`, a filtered outbox index on pending rows. No N+1 anywhere: skills are inserted with one `OPENJSON` statement and read with `STRING_AGG` for the 25 rows on screen. Execution plans were checked with `SET STATISTICS TIME` during the load test (see report). |
| 7 | **Replication** | **Deferred** | Reads are tiny (admins) and writes dominate (submissions), so read replicas buy little. What matters is **availability and backups**: see `OPERATIONS.md` (point-in-time restore, tested restore drill, managed-SQL HA or Always On). Trigger for read replicas: dashboard/reporting load that hurts submit latency; then route `ResponsesRepository` reads to a replica and accept seconds of lag on the dashboard (already eventually consistent). |
| 8 | **Sharding** | **No** | 1.2M submissions/hour was the tested ceiling on 2 small instances; a survey will not approach a single SQL Server's limits. If it ever did, partition by `SubmissionDate` (time-based, archival) before sharding; sharding by e-mail hash would break the uniqueness guarantee across shards. |
| 9 | **Consistent hashing** | **No** | There is no distributed cache or data spread over a changing set of nodes. Revisit only together with a distributed cache cluster. |
| 10 | **Eventual consistency** | **Now (explicit per data type)** | *Strong*: responses, uniqueness, idempotency, admin edits (`rowversion` optimistic concurrency, conflicts shown to the admin). *Eventual, bounded*: dashboard stats (≤ 30 s), lookups (≤ 10 min, change only via deploy), confirmation e-mail (seconds to minutes; held under the daily cap). Conflict rule: the database decides (unique index / rowversion), never last-write-wins silently. |
| 11 | **Message queues** | **Now (transactional outbox)** | The confirmation e-mail is written in the same transaction as the response, then sent by a background worker: claim with `UPDLOCK, READPAST` and a lease (safe with N instances), exponential backoff with jitter, dead-letter after 5 attempts, visible and re-drivable in Admin → E-mail delivery, deterministic `Message-ID` so a retry after a crash can't send a visibly different duplicate. No broker: one table does the job with full atomicity and one less moving part. Trigger for a real broker (Azure Service Bus/SQS/RabbitMQ): many message types or consumers outside this app. |
| 12 | **Idempotency and atomicity** | **Now** | Each form carries an idempotency key; replays return the same success page and store nothing new (unique index, not a check-then-insert). The contested resource is "one response per e-mail": the unique index picks exactly one winner, others get a clear message. Proven: 500 concurrent submissions with the same e-mail → 1 row; 50 forms × 5 parallel copies → 50 rows. |
| 13 | **Microservices** | **No** | One small team, one deployable, one database, no independent scaling needs. A modular monolith gives clear boundaries (`Features/*`) without network calls, distributed transactions or extra ops. Splitting e-mail out would be the first candidate if it ever needed its own scaling or isolation. |
| 14 | **Circuit breakers** | **Now** | Polly v8 pipeline around the e-mail provider: 10 s SMTP socket timeout inside a 15 s overall timeout, breaker opens at 50 % failures over ≥ 3 calls in 60 s and stays open 60 s, retries are the outbox's backoff (no retry storms inside a request). SQL: 5 s connect timeout in the container config, 10 s command timeout on admin queries, and a friendly answer-preserving 503 on outage. |
| 15 | **Observability** | **Now** | Structured JSON logs with TraceId/SpanId and no PII; OpenTelemetry traces (ASP.NET Core, HttpClient, SqlClient) and metrics; Prometheus `/metrics` behind a bearer token; OTLP export when configured; health endpoints; actionable alert rules in `deploy/alerts` (validated with `promtool`), each with a runbook link. |

### Where the bottleneck moves

| Step | Bottleneck before | After | Next bottleneck |
|---|---|---|---|
| 1 instance | App CPU (Razor + validation) | 2+ instances behind LB | Lookup reads hitting SQL |
| Add lookup cache | SQL reads | Served from memory | App CPU again (scale out) |
| Outbox for e-mail | Slow SMTP inside the request | Background, retried | E-mail provider limits (daily cap protects cost) |
| Admin list/search rewrite | SQL CPU on 131k rows | Narrow index + 25-row enrichment | Leading-wildcard scan (≈ 0.3 s CPU at 141k rows) → full-text index when > ~1M rows |
| DB HA | Single SQL Server | Managed SQL with zone redundancy / Always On | Write throughput of one primary (far beyond survey needs) |

---

## Availability fundamentals

| Topic | Decision |
|---|---|
| **Simplest architecture first** | One app tier + one database. The data tier is already separate (own container/server). Every addition above was triggered by a measured bottleneck in the load test. |
| **Stateless instances** | Sessions are signed, encrypted cookies (Data Protection keys shared via SQL). No sticky sessions. Workers coordinate through row leases. Killing an instance mid-load caused 0 failed requests. |
| **Single points of failure** | See the SPOF table in `OPERATIONS.md`: app (removed: N instances), LB (managed LB or 2 Caddy nodes + DNS/VIP), database (the real SPOF: managed HA or Always On + tested restores), session store (none needed), data centre/region (backups geo-replicated; warm standby region only if the business needs it). |
| **Object storage** | **Not applicable today**: the survey has no images, videos or attachments. If uploads are ever added: store blobs in S3/R2/Azure Blob, keep key + metadata + owner + permissions + SHA-256 in SQL, serve through the CDN, use short-lived signed URLs for private files, and delete blob and row together (outbox-style job) so nothing is orphaned. |

---

## UX and front-end performance: what was applied

| Area | Applied | Not applicable (and why) |
|---|---|---|
| **States** | All seven designed: empty (dashboard first-use explains the next step, never `NaN%`), loading (skeleton for live search), error with fix instructions (field-level + summary with links), success (thank-you page), disabled with a reason, offline banner that keeps the page as is, skeleton | — |
| **Forms** | Labels above fields; inline validation on blur, progress shown while typing; errors explain the fix; e-mail tolerates spaces/case; smart defaults; required marked; progress indicator; one primary button in the same place; the submit button turns into a progress state; answers kept on server errors and on DB outage | Address autocomplete (no address field) |
| **Motion** | Press scale 0.97, enter from 0.95 + opacity 0, ease-out, everything < 300 ms, exits shorter than entries, list rows staggered ~50 ms, tabs indicator slides leading edge first, numbers roll like a counter, hold-to-confirm for delete; `prefers-reduced-motion` turns all of it off (E2E-tested) | Menus/modals/switches growing from their trigger: the product has no dropdown menus, modals or toggles |
| **Visual polish** | Tabular numbers, concentric radii, translucent borders, layered soft shadows, balanced headings, scroll-edge fades that hint at more content, side-scroll rows that peek the next card on phones | — |
| **Palette** | Generated from one hue by the HSB rule (primary S55 B89, text = swapped, background S5 B100, accent +144°) by `tools/palette.mjs`; all 11 contrast pairs pass WCAG 2.2 (checked in CI) | — |
| **Real data** | Long names show first + family with the full name on hover/focus; big numbers abbreviated (141K) with the exact value available; month names, not ambiguous numeric dates (Gregorian in Arabic too); green/red only where up/down means better/worse; peak in the chart explained in a line next to it | — |
| **Performance** | Self-hosted fonts (2 families × 2 weights, WOFF2, subset), Brotli/Gzip, fingerprinted immutable assets, one small JS file (no framework, no third-party scripts), debounced search with request cancellation, pagination, parallel independent queries, SSR | Images (none), code splitting (one 16 KB script, 5 KB compressed), virtualisation (pages are 25 rows) |
| **Accessibility** | Keyboard reachable everything, visible focus, skip link, semantic landmarks, labelled forms, `aria-live` results, bidi isolation for mixed Arabic/English, 44 px targets; automated axe (WCAG 2.2 AA) on every page in both languages, desktop and mobile, in CI | — |
| **AI features** | — | The product has no AI feature, so none was added for decoration |
| **Annoyances avoided** | No autoplay, no notification prompts, no layout shift while loading (reserved space, skeletons), no inputs rejecting spaces, password rules shown before typing | Phone numbers, date-of-birth pickers, app nagging: not present |

---

## Ecosystem: one tool per layer

Costs are approximate list prices (December 2026) for a small production deployment; check the vendor before buying.

| Layer | In this repo | Recommended for production | Alternative | Approx. cost / month |
|---|---|---|---|---|
| Source control + CI | GitHub + Actions (`.github/workflows/ci.yml`) | same | GitLab CI | $0 (public) / included |
| Design system | `site.css` tokens + `tools/palette.mjs` | same | — | $0 |
| App hosting | Docker image (chiseled, non-root) | Azure Container Apps or App Service (2 × B1/P0v3) | AWS ECS Fargate, Fly.io, a VPS + compose | $25–80 |
| Database | SQL Server 2022 (Developer in containers) | Azure SQL Database (General Purpose serverless, zone-redundant optional) | SQL Server on a VM; AWS RDS for SQL Server | $5–60 (serverless, small) |
| Auth (admins) | Built-in: PBKDF2 + TOTP 2FA + lockout | same (a few admins) | Entra ID / Auth0 if SSO is needed | $0 |
| File storage | Not needed | — | S3 / R2 / Azure Blob if uploads appear | $0 |
| Edge: DNS, TLS, CDN, WAF | Caddy (local) | Cloudflare Free/Pro in front of the app | Azure Front Door, CloudFront + WAF | $0–25 |
| Background jobs | In-process hosted services + SQL outbox | same | Azure Functions / Hangfire | $0 |
| Transactional e-mail | MailKit SMTP | Amazon SES, Postmark, or Azure Communication Services | SendGrid, Mailgun | < $1 per 1,000 e-mails (SES) to $15 |
| Payments/subscriptions | Not needed | — | — | $0 |
| Product analytics | None (privacy by default) | Only if needed: self-hosted Plausible/Umami, cookieless | — | $0–9 |
| SEO | Server-rendered pages, `lang`/`dir`, titles, descriptions | same | — | $0 |
| Monitoring + alerts | OpenTelemetry + Prometheus rules | Grafana Cloud free tier (Prometheus + alerting), or Azure Monitor | Datadog, New Relic | $0–20 |
| Error tracking | Structured logs with trace ids | Sentry (developer plan) or Application Insights | — | $0–26 |

**Worst-case monthly spend** with the caps in this repo is bounded by: fixed hosting + SQL (known), e-mail ≤ `Email:DailyCap` × 31 (300 × 31 = 9,300 e-mails, inside the Brevo free quota), no metered serverless functions, no AI calls. See "Cost caps" in `OPERATIONS.md`.

### Why not a BaaS (Supabase/Firebase)?

Decided by the data model, not popularity:

- The data is **relational** (responses ↔ skills, lookups, foreign keys), needs **transactions** (response + skills + outbox atomically) and **database-enforced uniqueness** (race winner). That favours a relational SQL database.
- The owner chose to **stay on SQL Server**. Supabase is PostgreSQL, so adopting it would mean a migration with no functional gain. Firebase/Firestore (document store, real-time sync, offline-first) fits none of the needs: there is no real-time collaboration and no offline-first client.
- Lock-in: the current stack is portable (any container host, any SQL Server, including on-prem). Supabase is self-hostable but would couple auth/storage APIs to its SDK; Firebase is not self-hostable and has the highest exit cost.

If a BaaS is ever wanted, **Supabase** (PostgreSQL, self-hostable) is the better match for this data model, with RLS enabled on every exposed table and the service key kept server-side.

---

## Maintainability rules followed

- Small, reviewable commits; each phase builds with zero warnings and passes the full test suite.
- Behaviour is pinned by tests before and after each change (unit, integration on real SQL Server, E2E, load).
- One place per concern: input rules in `InputRules`, all admin SQL in `ResponsesRepository`, all strings in `Localization/Strings-en.json` and `Strings-ar.json` (tests fail if a key is missing in either language or if placeholders differ).
- When a change started touching unrelated code (e.g. the admin list rewrite), it was done as its own commit with its own before/after measurement.
