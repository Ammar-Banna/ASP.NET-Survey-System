# Decision log

Short records of decisions that shape the system. Newest at the bottom. Status: **done**, **planned** (approved, not built yet), **deferred** (reason given), **rejected**.

| ID | Decision | Why | Status |
|---|---|---|---|
| D-01 | Production is one instance on the MonsterASP free plan (256 MB, 1 GB SQL). The single point of failure is accepted. | Free hosting was a requirement. The app stays stateless, so more instances need no rewrite (compose already runs three behind Caddy). | done |
| D-02 | Stay on SQL Server. | Owner's choice; no ORM lock-in, Dapper with hand-written SQL. | done |
| D-03 | E-mail through a transactional outbox, not a message broker. | Same transaction as the data, exactly-once intent, nothing extra to host. | done |
| D-04 | No microservices, sharding, consistent hashing or read replicas. | One developer, 1 GB of data; each would add cost and failure modes for no gain. | rejected |
| D-05 | The live results wall polls every 5 s; no SSE or WebSockets. | Long-lived connections on a 256 MB IIS worker cost more than a cached JSON poll. | done |
| D-06 | Brevo HTTPS API for e-mail, `Email:DailyCap` = 300 (the free quota). | MonsterASP blocks SMTP. Over the cap, messages wait for the next UTC day instead of bouncing. | done |
| D-07 | Deploys are manual and only on the owner's word; `MONSTERASP_DEPLOY` is the owner's switch. | Owner's release process (see `CLAUDE.md`). | done |
| D-08 | In Production the app refuses to start on settings that would break quietly. | A wrong `PublicBaseUrl` would e-mail broken links for days before anyone notices. | done |
| D-09 | Every successful deploy is tagged `release-YYYYMMDD-HHMM-<sha>`; rollback = redeploy a tag. `/health/live` and every log line carry the version. | A rollback must be one click, and errors must map to a release. | done |
| D-10 | A deploy takes the site offline for a few seconds. | Zero-downtime needs two instances; not available for free. | done |
| D-11 | Storage guard: warn the admin at 85 % of the database size limit, refuse new surveys and answers at 95 %. | A full database stops every write at once, sign-in included. Refusing new content keeps the rest working. The deploy sets `Platform:StorageLimitMb` to 1024 (variable `DB_LIMIT_MB` overrides). | done |
| D-12 | Migrations only add (expand/contract). Dropping or renaming happens in a later release than the code that stops using it. | Code rollback stays safe without restoring the database. | done |
| D-13 | Cloudflare Turnstile on sign-up only; off until keys are configured. | Stops multi-IP sign-up spam that per-IP limits miss. Answering stays frictionless. Adds one third-party script on one page only (its CSP alone allows Cloudflare), named in the privacy notice. Fails closed if Cloudflare is unreachable. | done (off until keys are set) |
| D-14 | Unhandled errors are stored in the app's own database for 14 days and shown to admins. No external error service. | Keeps respondents' data on our side and needs no new account. IIS stdout logs are not kept on the host.  Done: `dbo.ErrorLog` (migration 0007), Admin → Health, PII scrubbed, purged after 14 days. | done |
| D-15 | Uptime is watched from outside (UptimeRobot free, `/health/ready` every 5 minutes); the owner creates the account. | The only alert that still works when the app itself is down.  Done in docs: `docs/OPERATIONS.md`, "Uptime monitoring"; the owner creates the monitor. | done |
| D-16 | Weekly database backup by GitHub Actions, encrypted before upload, kept 30 days; off until the owner adds the key. RPO 7 days, RTO 2 hours, restore tested in CI. | The repository is public, so artifacts must be encrypted.  Done: `.github/workflows/backup.yml` + `deploy/backup/backup.sh`; every run restores the backup into a throwaway SQL Server; a round-trip job runs when the scripts change. | done |
| D-17 | Encrypting the Data Protection key ring with a certificate is deferred. | Losing the certificate would lock out every session and every two-factor secret, and the certificate store of the shared Windows host cannot be tested from here. The database is reachable only with the app's own credentials. Revisit on a host we control. | deferred |
| D-18 | Account holders must confirm they are 13 or older and accept the terms; creators are responsible for their respondents' data. | Common minimum age; the platform is open to strangers. The terms are a template, not legal advice. Done: `/Terms`, a required checkbox on sign-up, `Accounts.TermsVersion`/`TermsAcceptedAt` (migration 0006, `Platform:TermsVersion`). | done |
| D-19 | Deleting a survey moves it to a trash for 7 days with an immediate Undo; afterwards it is purged. | Undo beats a confirmation dialog people click through. | planned |
| D-20 | No in-product AI, no webhooks, no third-party analytics. Admins see aggregate daily counters computed from our own tables. | Cost, privacy, and the e-mail quota.  Done (counters): Admin → Health, last 14 days. | done |
| D-21 | Operational alerts to an admin address, at most 5 per day; off until the address is set. | Problems should reach a person without exhausting the e-mail quota.  Done: `AdminAlerts`, via the outbox, one per problem per day; secret `ALERT_EMAIL`. | done |
| D-22 | Keep the existing colours; express them as design tokens following 60:30:10. | Consistency without a visual reset the owner did not ask for. | planned |
| D-23 | Heavy load tests run locally on a container limited to 256 MB; production gets only a light test after HTTPS is active. | Hammering a shared host breaks its terms and does not measure our code. Results: `docs/LOAD-TEST-REPORT.md` §8. | done (local); production light test after HTTPS |
| D-24 | Survey results and live walls are cached 5 s per survey version, culture and filter, with single-flight. | Found by load testing: every view re-ran six grouped queries; one shared live wall on many screens multiplied that. Owners see new answers within 5 s. | done |
| D-25 | Password hashing sits behind a global concurrency bulkhead (one per core, queue 100, then 429). | Found by load testing: a sign-up burst starved people answering surveys on one core. | done |
