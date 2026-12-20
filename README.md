# Survey System

A bilingual (English / العربية) **survey platform**: anyone can sign up with a verified e-mail, build up to 4 surveys with a visual builder, share them by link or QR code, and watch the results live. Respondents never need an account. The original skills survey and its admin dashboard are still there (`/skills`, `/Admin`). It started as an ASP.NET WebForms university assignment and was rebuilt on **ASP.NET Core 10** to production standards: tested under load, hardened against attackers, accessible, and documented.

| Survey (English, desktop) | Admin dashboard | Survey (Arabic, phone) |
|---|---|---|
| ![Survey form in English](docs/images/survey-en.jpg) | ![Admin dashboard](docs/images/dashboard-en.jpg) | ![Survey form in Arabic on a phone](docs/images/survey-ar-mobile.jpg) |

## Highlights

- **Self-service surveys, like a friendlier Google Forms:** e-mail sign-up with verification links, a visual builder with autosave and undo, 17 question types including creative ones (*this-or-that* duels, drag-to-rank, emoji mood, sliders, grids, NPS), branching between sections, answer piping (`{{q:key}}`), quiz mode with scores and explanations, five bilingual templates, six colour themes.
- **Results that answer questions:** charts per question, cross-filtering (click an answer to see how that group answered everything else), word clouds, a projector-friendly live wall with QR code, CSV export, and versioned publishing that never loses earlier answers.
- **Fast and scalable:** ≈ 350–400 submissions/s on two single-CPU instances (> 1.2 M/hour), p95 < 20 ms at normal load. Stateless instances behind a load balancer; killing one mid-load caused 0 failed requests. [Load test report](docs/LOAD-TEST-REPORT.md)
- **Correct under races:** one response per e-mail is enforced by the database. 500 simultaneous submissions produce exactly 1 row; double-clicks and retries are idempotent.
- **Resilient:** e-mail goes through a transactional outbox with retries, a circuit breaker, dead letters and a daily cost cap. During a database outage people get a friendly 503 with their answers kept, and the app recovers without a restart.
- **Secure:** strict CSP, antiforgery, per-IP rate limits, PBKDF2 passwords, TOTP 2FA with replay protection, lockout, audit log, no PII in logs. [Security review](docs/SECURITY.md)
- **Accessible and bilingual:** WCAG 2.2 AA checked automatically (axe) on every page, desktop and mobile, in both languages; full RTL; Arabic-aware search that ignores harakat and letter variants.
- **Private by default:** no trackers or third-party scripts/fonts; under-18 answers are never stored; automatic deletion after 24 months. [Privacy review](docs/PRIVACY-COMPLIANCE.md)
- **Observable:** structured JSON logs with trace ids, OpenTelemetry, Prometheus metrics and ready-made alert rules. [Operations runbook](docs/OPERATIONS.md)

## Quick start

### Option A: full stack with Docker (production-like)

```bash
docker compose up -d --build
```

| URL | What |
|---|---|
| http://localhost:8080 | The survey (2 app instances behind Caddy) |
| http://localhost:8080/Admin | Admin. User `admin`, password `ChangeMe-Dev-Only-2026` (**local only**) |
| http://localhost:8025 | Mailpit: see the confirmation e-mails |

### Option B: run from source

Requirements: .NET 10 SDK and a SQL Server (the Docker one-liner below is fine).

```bash
docker run -d --name sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='Dev_Passw0rd!' -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest
dotnet run --project src/SurveySystem.Web          # http://localhost:5000, creates + migrates the DB
# optional: 320 realistic responses for the dashboard
sqlcmd -S localhost -U sa -P 'Dev_Passw0rd!' -C -I -d SurveyDb -i tools/seed-dev.sql
```

The Development settings (`appsettings.Development.json`) use the connection string and bootstrap admin above.

## Tests

| Suite | Command | What it covers |
|---|---|---|
| Unit + integration (97) | `dotnet test` | Real SQL Server via Testcontainers (Docker needed), or set `TEST_SQL_SERVER` to a server connection string. Security, races, idempotency, outbox, retention, migrations, rate limits, DB outage, multi-instance key ring |
| E2E + accessibility | `cd tests/e2e && npm ci && npx playwright test` | Against a running stack; desktop + mobile, English + Arabic, axe WCAG 2.2 AA |
| Load (k6) | see [tests/load/README.md](tests/load/README.md) | Submit, dashboard, login, worst-day mix, failure drills |
| Design tokens | `node tools/palette.mjs` | Palette from one hue (HSB rule) + WCAG contrast checks |

CI (`.github/workflows/ci.yml`) runs all of it on every push, plus a secret scan and a vulnerable-package gate.

## Configuration

Settings live in `appsettings.json` and can be overridden with environment variables (`Section__Key`).

| Setting | Default | Purpose |
|---|---|---|
| `ConnectionStrings:Survey` | — | SQL Server connection string |
| `Survey:PublicBaseUrl` | — | Base URL used in e-mails |
| `Survey:RetentionDays` | 730 | Responses are deleted after this many days |
| `Survey:ConsentVersion` | `2026-12` | Stored with each response; bump when the privacy notice changes |
| `Caching:Enabled` / `LookupTtlSeconds` / `StatsTtlSeconds` | true / 600 / 30 | In-memory caches |
| `RateLimiting:Enabled` / `GeneralPerMinute` / `SubmitPerHour` / `LoginPer15Minutes` | true / 300 / 10 / 10 | Per-IP limits |
| `Security:CookieSecure` | `Always` | `SameAsRequest` only for local HTTP |
| `Security:KnownProxies` / `KnownNetworks` | [] | Only these may set the client IP (`X-Forwarded-For`) |
| `Security:MetricsToken` | — | Bearer token for `/metrics` (404 if unset outside Development) |
| `Email:Provider` | `Log` | `Log`, `File`, `Smtp` (+ `Email:Smtp:*`) or `Brevo` (+ `Email:Brevo:ApiKey`, HTTPS API for hosts that block SMTP) |
| `Email:DailyCap` | 500 | Hard cap on e-mails per UTC day (cost guard) |
| `Outbox:Enabled` | true | Kill switch for outgoing e-mail |
| `Database:MigrateOnStartup` / `CreateIfMissing` | true / true | Turn off when migrations run as a release step |
| `Platform:RegistrationOpen` | true | Close new sign-ups without a deploy |
| `Platform:MaxSurveysPerAccount` | 4 | Survey quota per member (enforced in the database transaction) |
| `Platform:MaxQuestions` / `MaxOptions` / `MaxResponsesPerSurvey` | 60 / 30 / 5000 | Builder and collection limits |
| `Platform:UnverifiedAccountDays` | 7 | Unverified sign-ups are deleted after this many days |
| `RateLimiting:AccountPerHour` / `RespondPerHour` | 10 / 60 | Sign-up/reset/report and answer limits per IP |

### Admin CLI

```bash
dotnet SurveySystem.Web.dll migrate                               # apply migrations and exit
ADMIN_PASSWORD='…' dotnet SurveySystem.Web.dll admin create <name>  # or pipe the password on stdin
dotnet SurveySystem.Web.dll admin unlock <name>
dotnet SurveySystem.Web.dll admin reset-2fa <name>
```

## Project layout

```
src/SurveySystem.Web/        the application (Razor Pages, modular monolith)
  Features/Accounts           member sign-up, verification, sign-in, 2FA
  Features/Forms              survey definitions, builder API, answering, results, moderation
  Features/Survey|Admin|Notifications   the original skills survey, its admin and e-mail outbox
  Infrastructure/            DB, migrations, metrics, security middleware, CLI
  Localization/              English + Arabic strings (generated by tools/strings.py)
  Data/Migrations/           ordered SQL scripts, applied once
tests/SurveySystem.Tests/    xUnit unit + integration tests (real SQL Server)
tests/e2e/                   Playwright + axe
tests/load/                  k6 scripts
deploy/                      Caddy LB, Prometheus config, alert rules; cloudflare/ Worker front for Cloudflare Containers
docs/                        architecture, security, operations, privacy, load test report
tools/                       palette generator, string generator, dev seed data
```

## Documentation

- [Architecture and decisions](docs/ARCHITECTURE.md): the 15 scalability topics (apply / defer / not needed), availability, UX, ecosystem and costs
- [Security review](docs/SECURITY.md): attack surface, each threat, the fix, the proving test, residual risk
- [Load and failure test report](docs/LOAD-TEST-REPORT.md): measured before/after numbers
- [Operations runbook](docs/OPERATIONS.md): deploy, backups and restore drill, SPOFs, alerts, cost caps
- [Deploying to MonsterASP.NET](docs/DEPLOY-MONSTERASP.md): free hosting, automatic deploy after every green merge to main
- [Deploying to Cloudflare](docs/DEPLOY-CLOUDFLARE.md): Worker + container, Azure SQL free offer, one-click GitHub Actions deploy
- [Privacy and compliance](docs/PRIVACY-COMPLIANCE.md): what the code handles vs. what needs a lawyer

---

<div dir="rtl" lang="ar">

## ملخص بالعربية

**منصة استبيانات** ثنائية اللغة: يسجّل أي شخص ببريده بعد تأكيده، وينشئ حتى 4 استبيانات بمنشئ مرئي، ويشاركها برابط أو رمز QR، ويتابع النتائج مباشرة، والمجيبون لا يحتاجون إلى حساب. وما زال **نظام الاستبيان** الأصلي ثنائي اللغة (الإنجليزية افتراضياً، مع زر للتبديل إلى العربية واتجاه من اليمين لليسار)، ومعه لوحة تحكم للمسؤول. بدأ كواجب جامعي بتقنية WebForms، وأُعيد بناؤه على **ASP.NET Core 10** مع **SQL Server** بمعايير الإنتاج.

- **المنصة:** 17 نوعاً من الأسئلة منها أنواع مبتكرة (مواجهات «هذا أم ذاك»، والترتيب بالسحب، والمزاج بالرموز التعبيرية، وأشرطة التمرير، والشبكات، ومؤشر التوصية)، وتفرّع بين الأقسام، وإظهار إجابات سابقة داخل الأسئلة، ووضع اختبار بالدرجات، وقوالب جاهزة، وشاشة نتائج حية، وتصفية تفاعلية للنتائج، وتصدير CSV.
- **الأداء:** نحو 350–400 إجابة في الثانية على نسختين صغيرتين، وزمن استجابة أقل من 20 ملّي ثانية في الحمل العادي. إيقاف نسخة أثناء الحمل لم يُفشل أي طلب.
- **الصحة تحت التزامن:** إجابة واحدة لكل بريد تفرضها قاعدة البيانات نفسها. 500 إرسال متزامن بالبريد نفسه تنتج صفاً واحداً فقط، والضغط المزدوج على زر الإرسال لا يكرر الإجابة.
- **المرونة:** البريد يمر عبر Outbox مع إعادة محاولة وقاطع دائرة وسقف يومي للتكلفة. وعند تعطل قاعدة البيانات تظهر رسالة ودّية مع بقاء الإجابات في النموذج، ثم يتعافى النظام تلقائياً.
- **الأمان:** CSP صارمة، وحماية CSRF، وحدود معدل لكل عنوان IP، وتحقق بخطوتين يمنع إعادة استخدام الرمز، وقفل للحساب، وسجل تدقيق، ولا بيانات شخصية في السجلات.
- **سهولة الوصول:** فحص آلي وفق WCAG 2.2 AA لكل صفحة باللغتين على الحاسوب والجوال، وبحث عربي يتجاهل الحركات واختلاف الهمزات والتاء المربوطة.
- **الخصوصية:** بلا أدوات تتبع أو خطوط وسكربتات خارجية، ولا تُحفظ إجابات من هم دون 18 عاماً، وتُحذف الإجابات تلقائياً بعد 24 شهراً.

**التشغيل السريع:** `docker compose up -d --build` ثم افتح http://localhost:8080. التفاصيل الكاملة في الوثائق داخل مجلد `docs/`.

</div>
