# Operations runbook

## Deploy

| Step | Command / setting |
|---|---|
| Build | `docker build -t survey-system:<git-sha> .` (CI builds it on every push) |
| Configure | Environment variables (below) from a secret store, **never** from the image or the repo |
| Migrate | Automatic on start (`Database:MigrateOnStartup=true`, guarded by `sp_getapplock`). For a least-privilege runtime login, set it to `false` and run `dotnet SurveySystem.Web.dll migrate` as a release step with a DDL-capable login |
| First admin | `ADMIN_PASSWORD='…' dotnet SurveySystem.Web.dll admin create <name>` (or `Bootstrap__AdminUserName`/`Bootstrap__AdminPassword` once, then remove them) |
| Roll out | Start new instances, wait for `/health/ready` = 200, then drain old ones. Instances are stateless, so rolling updates need no session migration |
| Roll back | Redeploy the previous image tag. Migrations are additive (new columns/indexes only); none so far needs a down-migration |

### Required production settings

| Variable | Value |
|---|---|
| `ConnectionStrings__Survey` | `Server=…;Database=SurveyDb;User Id=survey_app;Password=…;Encrypt=True;Connect Timeout=5` |
| `Survey__PublicBaseUrl` | `https://your-domain` (used in e-mails; the `Host` header is never trusted) |
| `AllowedHosts` | `your-domain` |
| `Security__KnownProxies__0` / `Security__KnownNetworks__0` | Address/CIDR of your load balancer, so client IPs are trusted only from it |
| `Security__MetricsToken` | Long random string; Prometheus sends it as a bearer token |
| `Email__Provider` | `Smtp` (plus `Email__Smtp__Host/Port/UserName/Password`), `Email__FromAddress`, `Email__SenderPostalAddress` |
| `Email__DailyCap` | Hard cap on e-mails per UTC day (default 300, the Brevo free quota) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Optional: send traces/metrics to a collector |

### Least-privilege SQL login

```sql
CREATE LOGIN survey_app WITH PASSWORD = '<from secret store>';
USE SurveyDb;
CREATE USER survey_app FOR LOGIN survey_app;
ALTER ROLE db_datareader ADD MEMBER survey_app;
ALTER ROLE db_datawriter ADD MEMBER survey_app;
-- migrations then run separately (Database:MigrateOnStartup=false) with a login that has db_ddladmin.
```

The compose file uses `sa` only because it is a local, throw-away stack.

---

## Backups and disaster recovery

### On MonsterASP (what actually runs, D-16)
| Target | Value |
|---|---|
| **RPO** | 7 days: the workflow *Weekly encrypted backup* runs Sundays 02:17 UTC (or on demand from the Actions tab) |
| **RTO** | 2 hours: download, decrypt, import, point the connection string at it |
| Kept | 30 days as GitHub artifacts, encrypted with AES-256 (the repository is public: anyone signed in to GitHub can download an artifact, nobody can read it without the passphrase) |
| Proof | Every run imports the backup into a throwaway SQL Server and runs `DBCC CHECKDB`; the counts are in the artifact's `.txt`. A separate job does a full round trip whenever the backup scripts change |

Turn it on: variable `BACKUP_ENABLED=true`, secrets `BACKUP_CONNECTION_STRING` (the panel's **remote** connection string) and `BACKUP_PASSPHRASE` (20+ characters, also stored in a password manager). If the export cannot connect, the host's database firewall is blocking GitHub's runners: allow remote access in the MonsterASP database panel.

A bacpac export is not a point-in-time snapshot; Sunday 02:17 UTC is chosen because almost nothing is written then.

**Restore** (to a new, empty database):
```bash
dotnet tool install -g microsoft.sqlpackage
BACKUP_PASSPHRASE='…' deploy/backup/backup.sh decrypt survey-backup-YYYYMMDD-HHMM.bacpac.enc restore.bacpac
sqlpackage /Action:Import /SourceFile:restore.bacpac /TargetConnectionString:"<new empty database>"
```
Then put the new connection string in the `MONSTERASP_SQL_CONNECTION_STRING` secret and deploy. Data Protection keys are inside the backup, so existing sign-ins and two-factor secrets keep working.

### For a larger deployment

| Target | Value | How |
|---|---|---|
| **RPO** (max data loss) | ≤ 5 minutes | Full backup daily + log backups every 5 min (`FULL` recovery model), or the managed service's point-in-time restore (Azure SQL: automatic, 7–35 days) |
| **RTO** (max downtime) | ≤ 1 hour for a full restore; minutes for an instance or zone failure | Restore to a new database, point the connection string at it, restart instances |
| Retention | 35 days of PITR + monthly long-term copies for 12 months | Matches the 24-month data retention policy, so deleted data also ages out of backups within a year |
| Geo | Backups stored geo-redundantly (GRS) | Survives loss of the primary region |

### Restore drill (performed 2026-12-18, repeat quarterly)

```sql
BACKUP DATABASE SurveyDb TO DISK = '/var/opt/mssql/data/drill.bak' WITH INIT, COMPRESSION, CHECKSUM;
RESTORE VERIFYONLY FROM DISK = '/var/opt/mssql/data/drill.bak' WITH CHECKSUM;
RESTORE DATABASE SurveyDb_drill FROM DISK = '/var/opt/mssql/data/drill.bak'
  WITH MOVE 'SurveyDb' TO '/var/opt/mssql/data/drill.mdf', MOVE 'SurveyDb_log' TO '/var/opt/mssql/data/drill_log.ldf';
DBCC CHECKDB('SurveyDb_drill') WITH NO_INFOMSGS;
-- compare row counts with production, then DROP DATABASE SurveyDb_drill;
```

| Measured | Result |
|---|---|
| Rows in source / restored | 37,943 / **37,943** (skills and schema versions also match) |
| Backup | 0.4 s (6,522 pages, compressed) |
| Verify + restore | 1.1 s |
| `DBCC CHECKDB` | clean |

At real survey sizes restores take seconds; the RTO is dominated by people and DNS, not data size. **A backup that has never been restored is not a backup:** keep doing the drill.

---

## Single points of failure

| Component | SPOF today (compose) | Production answer |
|---|---|---|
| App instance | No: 2+ instances; killing one caused 0 failed requests | Run ≥ 2, across availability zones |
| Load balancer | Yes (one Caddy) | Managed LB (Azure Front Door/App Gateway, AWS ALB), or 2 Caddy nodes behind DNS failover |
| **Database** | **Yes (the main one)** | Azure SQL with zone redundancy, or SQL Server Always On availability group (synchronous replica in a 2nd zone, automatic failover). **Test failover** with the provider's "failover" action and watch the app recover (it reconnects; the friendly 503 covers the gap) |
| Session store | None needed | Signed cookies; keys shared via SQL |
| Data Protection keys | Live in the DB (covered by DB HA and backups) | Encrypt them at rest with a certificate or KMS (see `SECURITY.md`) |
| E-mail provider | Isolated by the outbox | Outage only delays e-mails; they retry, then dead-letter visibly |
| Region / data centre | Yes | Geo-redundant backups (restore in another region within the RTO). A warm standby region is only worth it if the business needs < 1 h regional RTO |

---

## Uptime monitoring (D-15)

The only alarm that still works when the app is down must live outside it. Create a free UptimeRobot account (owner action):
1. **Add New Monitor** → type **HTTP(s)**, URL `https://<site>/health/ready`, interval **5 minutes**.
2. Alert contact: the owner's e-mail (and the mobile app for push).
3. Optional second monitor on `/` with keyword `Survey` to catch a page that answers 200 but renders wrong.

`/health/ready` returns 503 when the database is unreachable, so one monitor covers both the app and the database. Expect a few seconds of downtime per deploy (D-17); UptimeRobot only alerts after a failed check is confirmed.

## Errors and admin alerts (D-14, D-21)

Every `Error` log entry is also saved to `dbo.ErrorLog` (personal data scrubbed, kept 14 days) and shown in Admin → **Health**, grouped by problem, with the trace id to find the request. The same page shows daily counters for 14 days: sign-ups, surveys created, answers, e-mails sent, errors.

With the `ALERT_EMAIL` secret set, the admin gets an e-mail for each **new** problem and when the database passes 85 % or 95 %: at most one per problem per day and at most `Alerts:MaxPerDay` (5) per day in total, because alerts share the provider's 300/day quota with real users' mail.

## Alerts and what to do

Rules live in `deploy/alerts/survey-system.rules.yml` (checked with `promtool`). Scrape each instance's `/metrics` with the bearer token (`deploy/prometheus.yml`). Route `severity: page` to a phone (PagerDuty/Opsgenie/Grafana OnCall), `ticket` to chat/e-mail.

### Instance down
`InstanceDown` / `AllInstancesDown`. Check the platform's container logs; `GET /health/live` on the instance. If all are down: is the image bad (roll back), or did the host/LB fail? The LB only routes to instances that answer `/health/live`.

### 5xx or slow
`HighServerErrorRate` / `SlowPages`. Normal p95 is < 100 ms. Look at logs by `TraceId`. Usual suspects: database (CPU, blocking: `sys.dm_exec_requests`), a deploy, or a traffic spike (add instances: config only).

### Database outage
`SubmitFailures` (metric `survey_submissions_total{result="unavailable"}`) and `/health/ready` = 503. Users see "We couldn't save your answers just now; nothing is lost" with their form still filled in (HTTP 503 + `Retry-After`). Restore the database or fail over; the app reconnects by itself, with no restart needed (tested).

### Database nearly full
Admin → **Platform** shows a warning at `Platform:StorageWarnPercent` (85 %) of `Platform:StorageLimitMb`, and at `StorageFullPercent` (95 %) the app stops accepting new surveys and new answers; everything else keeps working. Metric `database_used_bytes`. Free space by deleting old surveys or lowering `Survey:RetentionDays`, or move to a larger database and raise the limit (variable `DB_LIMIT_MB` on MonsterASP).

### Sign-in or sign-up flood
Password hashing runs behind a global bulkhead (`RateLimiting:HashingConcurrency`, default one per core; queue `HashingQueue`, default 100). Beyond it callers get 429 with `Retry-After: 2` and people answering surveys are unaffected. Many 429s on `/Account/*` with `http_rate_limited_total` rising mean a flood: per-IP limits already apply; for a distributed one turn on CAPTCHA (D-13).

### E-mail dead letters
`OutboxDeadLetters` / `OutboxBacklog`. Admin → **E-mail delivery** shows each failed message with a scrubbed error. Fix the cause (credentials, provider status, sending domain), then **Retry**. The circuit breaker pauses sending for 60 s after repeated failures, so a provider outage does not hammer it.

### Cost caps
`EmailDailyCapReached` is informational: sending pauses until UTC midnight and nothing is lost. If the traffic is legitimate, raise `Email__DailyCap` deliberately; if it is a bot flood, the rate limits and the edge WAF should be tightened instead.

### Rate limits
`RateLimitingActive`. Many 429s can be abuse, or many real people behind one NAT (e.g. a campus network). Check `http_rate_limited_total` by policy. Raise `RateLimiting__SubmitPerHour` only if real users are affected.

### Admin locked out
```bash
dotnet SurveySystem.Web.dll admin unlock <name>
dotnet SurveySystem.Web.dll admin reset-2fa <name>   # lost authenticator
```
Both rotate the security stamp, which signs out existing sessions.

---

## Cost caps and the kill switch

| Risk | Hard limit in place | Worst case |
|---|---|---|
| Bot flood on the form | 10 submits/hour/IP, 300 requests/min/IP, 64 KB bodies; put a WAF/bot rule at the edge in production | Database growth is bounded by real IP count; each row is < 1 KB |
| E-mail bill | `Email:DailyCap` (default 300/day). Held messages wait; nothing loops | 300 × 31 = 9,300 e-mails/month (free on Brevo) |
| Runaway retries | Outbox: max 5 attempts with exponential backoff, then dead-letter; breaker stops calls for 60 s | 5 sends per message at most, then a human decides |
| Background loops | Workers poll on a fixed interval with a batch limit (20) and a lease; no self-triggering jobs, no recursion | Constant, small |
| Compute | Fixed instance count (or autoscale with a **max** replica limit set in the platform) | Known monthly price |
| Metered AI/API calls | None in this product | $0 |

**Kill switches** (config only, take effect on restart):
- `Outbox__Enabled=false`: stop all outgoing e-mail immediately.
- `Email__DailyCap=0`: same effect, keeps the worker running for metrics.
- Scale to 0 instances, or put the LB/edge in maintenance mode, to stop all traffic.
- Set a budget **with an action** in the cloud provider (e.g. Azure budget → automation that stops the app), not only an e-mail alert.

---

## Data retention jobs

`RetentionWorker` runs every 6 hours:

| Data | Kept for | Setting |
|---|---|---|
| Skills survey responses | 730 days | `Survey:RetentionDays` |
| Member surveys and their answers | Until the owner deletes the survey (+ 7 days in the trash) or the account | D-28 |
| Sent / dead outbox rows | 14 days | built-in |
| Audit events | 365 days | built-in |

---

## Useful commands

```bash
docker compose up -d --build                 # full local stack: http://localhost:8080, mail UI :8025
docker compose logs -f app1                  # JSON logs (TraceId, no PII)
curl -H "Authorization: Bearer $TOKEN" localhost:8080/metrics   # from inside the network
dotnet SurveySystem.Web.dll migrate          # apply migrations and exit
```
