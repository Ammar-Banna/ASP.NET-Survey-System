# Handoff

Where the project stands, for whoever picks it up next. Update it at the end of each piece of work.

## State (2026-12-21)
- `main` holds the full platform: accounts, survey builder, public answering, results, moderation, Arabic/English.
- Production target: MonsterASP free plan at `PUBLIC_BASE_URL`. Files are deployed; **HTTPS is not active yet** (host support ticket 13335). Until it is, the smoke test fails on the TLS handshake. Plain HTTP answers with a 308 redirect to HTTPS.
- A pre-launch review was approved by the owner on 2026-12-21; its decisions are D-08 to D-23 in `docs/DECISIONS.md`, built in phases.

## Open items
| Item | What to do |
|---|---|
| After HTTPS goes live | Check there is no redirect loop. If the host terminates TLS in front of IIS, add its proxy range to `Security:KnownNetworks`. Check that rate limits see the visitor's address, not the proxy's. |
| Planned decisions | Every row with status **planned** in `docs/DECISIONS.md`. |
| Light production load test | After HTTPS: `platform.js` `respond` at 5 VUs for 2 minutes off-peak, rate limits as deployed (D-23). |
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
- CI's k6 smoke in the container job sometimes times out on SQL; re-running the failed job passes. Pre-existing, not caused by changes.
- Kestrel limits in `Program.cs` do not apply under IIS in-process hosting; IIS limits do.
