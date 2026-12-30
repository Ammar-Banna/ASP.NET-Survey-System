# Handoff

Where the project stands, for whoever picks it up next. Update it at the end of each piece of work.

## State (2026-12-30)
- `main` holds the full platform: accounts, survey builder, public answering, results, moderation, the `/demo` tour, Arabic/English.
- Production: MonsterASP free plan at `PUBLIC_BASE_URL`. HTTPS is active, plain HTTP answers with a 308 redirect, and rate limits see the visitor's own address (no `Security:KnownNetworks` entry was needed).
- The light production load test ran after HTTPS (5 VUs, 2 minutes, read-only: 278 requests, 0 errors, p95 168 ms).
- The owner approved showing the public site address in `README.md` (2026-12-25). Other account details stay out of the repository.
- A full line-by-line review was done on 2026-12-30; its fixes are on `main` and go live with the next deploy.

## Open items
| Item | What to do |
|---|---|
| Planned decisions | Every row with status **planned** in `docs/DECISIONS.md`. |
| Owner actions | All optional, each off until set (see `docs/DEPLOY-MONSTERASP.md`): UptimeRobot monitor on `/health/ready`; Turnstile keys; secret `ALERT_EMAIL`; backup (`BACKUP_ENABLED` + `BACKUP_CONNECTION_STRING` + `BACKUP_PASSPHRASE`). |

## Gotchas
- Dapper sends strings as NVARCHAR. For VARCHAR/CHAR key columns (`OutboxMessages.DedupKey`, `Surveys.PublicId`) pass `Db.Key(...)` or a `DbString { IsAnsi = true }`, or SQL Server scans the table and waits on rows other requests are inserting. Tests named `*_does_not_wait_*` pin this.
- Deleted surveys are only hidden (`Surveys.DeletedAt`); every owner and public query must filter `DeletedAt IS NULL`. The retention job purges them after 7 days.
- Colours: use the tokens at the top of `site.css`; no raw hex outside `:root` and the accent themes.
- Errors (level Error and above) are also written to `dbo.ErrorLog` through `ErrorLogSink` → `ErrorLogWorker`; the worker's own failures are logged as warnings so they cannot loop. Admin → Health shows them.
- Admin alerts go through the outbox as `admin-alert` and count against the daily e-mail cap; they are capped at `Alerts:MaxPerDay`.
- The outbox sends account mail (verify, reset) before survey confirmations; the daily cap still covers both. The compose stack lifts the cap because the load smokes queue hundreds of confirmations.
- Sign-up requires `AcceptTerms=true` and `ConfirmPassword` equal to `Password` (reset and settings ask twice too). Test helpers and `tests/load/platform.js` send both; any new sign-up helper must too.
- Unfinished answers are kept in `sessionStorage` (`respond.js`) and restored only after a refresh or a language switch; `site.js` deletes them on any other page (the owner's rule: leaving means withdrawing). A new question widget must read its starting state from its inputs, because the restore runs before the widgets start.
- `/demo` is the public platform tour: on start, `Showcase` creates the survey from `Templates/showcase.json` under a system owner (`showcase@survey-system.invalid`, no usable password), publishes it with public results, and republishes whenever the template changes. Edit the tour by editing the JSON. Off in tests (`Showcase:Enabled=false`) except `ShowcaseTests`. The legacy `/skills` survey still works but is no longer linked.
- Turnstile runs only when both `Captcha:SiteKey` and `Captcha:SecretKey` are set; the widget's origin is added to the CSP on the sign-up page only.
- `INSERT … SELECT FROM OPENJSON` into a table with a foreign key needs `OPTION (LOOP JOIN)`. Without it SQL Server may check the key by scanning the parent table, and every submission then waits for every other unfinished one. This was the cause of the k6 smoke's occasional SQL timeouts; if they return, look for a scan, do not just re-run.
- Kestrel limits (`Startup/Pipeline.cs`) do not apply under IIS in-process hosting; IIS limits do.
- Results are read per published version and merged by `QuestionHistory`; question and option keys are the identity, so never reuse a key for something else.
- The live-results model is cached and shared between requests: build a new view model, never change the cached one.
- The outbox stops sending when a batch comes close to its lease and hands the rest back, so a second instance cannot send them twice.
