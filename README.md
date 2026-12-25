# Survey System

A bilingual (English / العربية) **survey platform**: anyone can sign up with a verified e-mail, build up to 4 surveys with a visual builder, share them by link or QR code, and watch the results live. Respondents never need an account.

**[Open the live site](https://surveyasp8.runasp.net)** · **[Try the demo survey](https://surveyasp8.runasp.net/demo)** (a short tour of what the platform can do, no account needed)

| Home | Results | Answering in Arabic, on a phone |
|---|---|---|
| ![Home page in English](docs/images/home-en.jpg) | ![Results with charts for each question](docs/images/results-en.jpg) | ![Answering the demo survey in Arabic on a phone](docs/images/answer-ar-phone.jpg) |

It started as an ASP.NET WebForms university assignment and was rebuilt on **ASP.NET Core 10** to production standards: tested under load, hardened against attackers, accessible, and documented. The assignment's original skills survey still works at `/skills`.

## Highlights

- **Self-service surveys, like a friendlier Google Forms:** e-mail sign-up with verification links, a visual builder with autosave and undo, 17 question types including creative ones (*this-or-that* duels, drag-to-rank, emoji mood, sliders, grids, NPS), branching between sections, answer piping (`{{q:key}}`), quiz mode with scores and explanations, six bilingual templates, six colour themes.
- **Kind to respondents:** refreshing the page or switching language keeps unfinished answers; a full pick list locks instead of failing on submit; shared links show a preview picture.
- **Results that answer questions:** charts per question, cross-filtering (click an answer to see how that group answered everything else), word clouds, a projector-friendly live wall with QR code, CSV export, and versioned publishing that never loses earlier answers.
- **Fast and scalable:** ≈ 350–400 submissions/s on two single-CPU instances (> 1.2 M/hour), p95 < 20 ms at normal load. Stateless instances behind a load balancer; killing one mid-load caused 0 failed requests. [Load test report](docs/LOAD-TEST-REPORT.md)
- **Correct under races:** one response per e-mail is enforced by the database. 500 simultaneous submissions produce exactly 1 row; double-clicks and retries are idempotent.
- **Resilient:** e-mail goes through a transactional outbox with retries, a circuit breaker, dead letters and a daily cost cap. During a database outage people get a friendly 503 with their answers kept, and the app recovers without a restart.
- **Recoverable:** deleted surveys can be restored for 7 days, optional weekly encrypted backups, tagged releases with rollback, and a storage guard that stops new content before the database fills up.
- **Secure:** strict CSP, antiforgery, per-IP rate limits, PBKDF2 passwords, TOTP 2FA with replay protection, lockout, audit log, no PII in logs. [Security review](docs/SECURITY.md)
- **Accessible and bilingual:** WCAG 2.2 AA checked automatically (axe) on every page, desktop and mobile, in both languages; full RTL; Arabic-aware search that ignores harakat and letter variants.
- **Private by default:** no trackers, no analytics, no third-party fonts. The only third-party script is Cloudflare Turnstile on the sign-up page, and only if you set its keys. Members must be 13 or older. In the original skills survey, under-18 answers are never stored and responses are deleted after 24 months; a member's survey keeps its answers until the survey or the account is deleted. [Privacy review](docs/PRIVACY-COMPLIANCE.md)
- **Observable:** structured JSON logs with trace ids, OpenTelemetry, Prometheus metrics and ready-made alert rules. [Operations runbook](docs/OPERATIONS.md)

## Quick start

### Option A: full stack with Docker (production-like)

```bash
docker compose up -d --build
```

| URL | What |
|---|---|
| http://localhost:8080 | The platform (2 app instances behind Caddy) |
| http://localhost:8080/demo | The demo survey, created on first start |
| http://localhost:8080/Admin | Admin. User `admin`, password `ChangeMe-Dev-Only-2026` (**local only**) |
| http://localhost:8025 | Mailpit: see the verification and confirmation e-mails |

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
| Unit + integration (200+) | `dotnet test` | Real SQL Server via Testcontainers (Docker needed), or set `TEST_SQL_SERVER` to a server connection string. Security, races, idempotency, outbox, retention, migrations, rate limits, DB outage, multi-instance key ring |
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
| `Survey:RetentionDays` | 730 | Responses to the original skills survey are deleted after this many days |
| `Survey:ConsentVersion` | `2026-12` | Stored with each response; bump when the privacy notice changes |
| `Caching:Enabled` / `LookupTtlSeconds` / `StatsTtlSeconds` | true / 600 / 30 | In-memory caches |
| `RateLimiting:Enabled` / `GeneralPerMinute` / `SubmitPerHour` / `LoginPer15Minutes` | true / 300 / 10 / 10 | Per-IP limits |
| `Security:CookieSecure` | `Always` | `SameAsRequest` only for local HTTP |
| `Security:KnownProxies` / `KnownNetworks` | [] | Only these may set the client IP (`X-Forwarded-For`) |
| `Security:MetricsToken` | — | Bearer token for `/metrics` (404 if unset outside Development) |
| `Email:Provider` | `Log` | `Log`, `File`, `Smtp` (+ `Email:Smtp:*`) or `Brevo` (+ `Email:Brevo:ApiKey`, HTTPS API for hosts that block SMTP) |
| `Email:DailyCap` | 300 | Hard cap on e-mails per UTC day (cost guard) |
| `Outbox:Enabled` | true | Kill switch for outgoing e-mail |
| `Database:MigrateOnStartup` / `CreateIfMissing` | true / true | Turn off when migrations run as a release step |
| `Platform:RegistrationOpen` | true | Close new sign-ups without a deploy |
| `Platform:MaxSurveysPerAccount` | 4 | Survey quota per member (enforced in the database transaction) |
| `Platform:MaxQuestions` / `MaxOptions` / `MaxResponsesPerSurvey` | 60 / 30 / 5000 | Builder and collection limits |
| `Platform:UnverifiedAccountDays` | 7 | Unverified sign-ups are deleted after this many days |
| `Platform:StorageLimitMb` | 0 (off) | Database size limit; warns at 85 %, stops new surveys and answers at 95 % |
| `Showcase:Enabled` | true | Create and serve the demo survey at `/demo` |
| `Captcha:SiteKey` / `SecretKey` | — | Cloudflare Turnstile on sign-up; off until both are set |
| `Alerts:AdminEmail` / `MaxPerDay` | — / 5 | E-mail the admin about new problems; off until set |
| `Bootstrap:AdminUserName` / `AdminPassword` | — | Creates the first admin when none exists |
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
  Localization/              English + Arabic strings, edited directly in the two JSON files
  Data/Migrations/           ordered SQL scripts, applied once
tests/SurveySystem.Tests/    xUnit unit + integration tests (real SQL Server)
tests/e2e/                   Playwright + axe
tests/load/                  k6 scripts
deploy/                      Caddy LB, Prometheus config, alert rules; cloudflare/ Worker front for Cloudflare Containers
docs/                        architecture, security, operations, privacy, load test report
tools/                       palette generator, dev seed data
```

## Documentation

- [Handoff](docs/HANDOFF.md): the current state and the gotchas; start here
- [Decisions](docs/DECISIONS.md): why things are the way they are
- [Architecture and decisions](docs/ARCHITECTURE.md): the 15 scalability topics (apply / defer / not needed), availability, UX, ecosystem and costs
- [Security review](docs/SECURITY.md): attack surface, each threat, the fix, the proving test, residual risk
- [Load and failure test report](docs/LOAD-TEST-REPORT.md): measured before/after numbers
- [Operations runbook](docs/OPERATIONS.md): deploy, backups and restore drill, SPOFs, alerts, cost caps
- [Deploying to MonsterASP.NET](docs/DEPLOY-MONSTERASP.md): free hosting, manual release after the owner has tried main
- [Deploying to Cloudflare](docs/DEPLOY-CLOUDFLARE.md): Worker + container, Azure SQL free offer, one-click GitHub Actions deploy
- [Privacy and compliance](docs/PRIVACY-COMPLIANCE.md): what the code handles vs. what needs a lawyer

---

<div dir="rtl" lang="ar">

## ملخص بالعربية

**منصة استبيانات** ثنائية اللغة: يسجّل أي شخص ببريده بعد تأكيده، وينشئ حتى 4 استبيانات بمنشئ مرئي، ويشاركها برابط أو رمز QR، ويتابع النتائج مباشرة، والمجيبون لا يحتاجون إلى حساب. الإنجليزية هي اللغة الافتراضية، مع زر للتبديل إلى العربية واتجاه من اليمين لليسار. بدأ المشروع كواجب جامعي بتقنية WebForms، وأُعيد بناؤه على **ASP.NET Core 10** مع **SQL Server** بمعايير الإنتاج، وما زال استبيان المهارات الأصلي يعمل على `/skills`.

**[افتح الموقع](https://surveyasp8.runasp.net)** · **[جرّب الاستبيان التجريبي](https://surveyasp8.runasp.net/demo)** من دون حساب.

- **المنصة:** 17 نوعاً من الأسئلة منها أنواع مبتكرة (مواجهات «هذا أم ذاك»، والترتيب بالسحب، والمزاج بالرموز التعبيرية، وأشرطة التمرير، والشبكات، ومؤشر التوصية)، وتفرّع بين الأقسام، وإظهار إجابات سابقة داخل الأسئلة، ووضع اختبار بالدرجات، و6 قوالب جاهزة، وشاشة نتائج حية، وتصفية تفاعلية للنتائج، وتصدير CSV.
- **راحة المجيب:** لا تضيع الإجابات غير المرسلة عند تحديث الصفحة أو تغيير اللغة، ويمنع السؤال تجاوز الحد الأعلى للاختيارات، ولرابط المشاركة صورة معاينة.
- **الاسترجاع:** يمكن استعادة الاستبيان المحذوف خلال 7 أيام، مع نسخ احتياطي أسبوعي مشفّر (اختياري).
- **الأداء:** نحو 350–400 إجابة في الثانية على نسختين صغيرتين، وزمن استجابة أقل من 20 ملّي ثانية في الحمل العادي. إيقاف نسخة أثناء الحمل لم يُفشل أي طلب.
- **الصحة تحت التزامن:** إجابة واحدة لكل بريد تفرضها قاعدة البيانات نفسها. 500 إرسال متزامن بالبريد نفسه تنتج صفاً واحداً فقط، والضغط المزدوج على زر الإرسال لا يكرر الإجابة.
- **المرونة:** البريد يمر عبر Outbox مع إعادة محاولة وقاطع دائرة وسقف يومي للتكلفة. وعند تعطل قاعدة البيانات تظهر رسالة ودّية مع بقاء الإجابات في النموذج، ثم يتعافى النظام تلقائياً.
- **الأمان:** CSP صارمة، وحماية CSRF، وحدود معدل لكل عنوان IP، وتحقق بخطوتين يمنع إعادة استخدام الرمز، وقفل للحساب، وسجل تدقيق، ولا بيانات شخصية في السجلات.
- **سهولة الوصول:** فحص آلي وفق WCAG 2.2 AA لكل صفحة باللغتين على الحاسوب والجوال، وبحث عربي يتجاهل الحركات واختلاف الهمزات والتاء المربوطة.
- **الخصوصية:** بلا أدوات تتبع ولا خطوط خارجية. السكربت الخارجي الوحيد هو Cloudflare Turnstile في صفحة التسجيل، ولا يعمل إلا إذا ضُبطت مفاتيحه. الحد الأدنى لعمر صاحب الحساب 13 عاماً. وفي استبيان المهارات الأصلي لا تُحفظ إجابات من هم دون 18 عاماً، وتُحذف الإجابات بعد 24 شهراً. أما استبيانات الأعضاء فتبقى إجاباتها حتى يُحذف الاستبيان أو الحساب.

**التشغيل السريع:** `docker compose up -d --build` ثم افتح http://localhost:8080. التفاصيل الكاملة في الوثائق داخل مجلد `docs/`.

</div>
