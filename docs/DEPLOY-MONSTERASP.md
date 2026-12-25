# Deploying to MonsterASP.NET (free plan)

```
change ─▶ ci green ─▶ merge to main ─▶ owner tries it ─▶ "ارفع" / "انشر" ─▶ Deploy to MonsterASP
                                                          (manual run)       Web Deploy, port 8172
```

**Release process:** tested changes are merged into `main`, the owner tries `main`, and only an explicit request to release ("ارفع" or "انشر") starts **Actions → Deploy to MonsterASP → Run workflow**. A merge never deploys by itself.

The free plan used here: 1 site, 256 MB RAM, 1 GB SQL Server database, a `*.runasp.net` address, no card required. The free plan **does not allow sending e-mail over SMTP**. The app therefore sends mail through **Brevo's HTTPS API**, which has a free tier of about 300 e-mails a day.

## 1. MonsterASP (once)

1. Create a free account and a **website**, then pick **.NET 10** as the runtime.
2. **Databases → Create → MS SQL**. Open the database and copy its **connection string**, with the password filled in.
3. **HTTPS:** the free plan needs a support ticket asking for "manual HTTPS activation" for your site. Ask before the first deploy. The app sends sign-in cookies only over HTTPS, so **sign-in does not work over plain HTTP**.
4. **Deploy → WebDeploy → Enable**. Write down the four values it shows:
   - the site name, for example `site12345`
   - the server, for example `site12345.siteasp.net`
   - the login
   - the password. It must not contain quote characters (`'` or `"`); regenerate it if it does.

## 2. Brevo (once, for e-mail)

1. Create a free account at brevo.com.
2. Verify the sender address you want to send from, under **Senders**.
3. Go to **SMTP & API → API Keys → Generate**, and copy the key.

Without Brevo, sign-up confirmation e-mails are not sent. New members then can't confirm their address or sign in.

## 3. GitHub (once)

Go to **Settings → Secrets and variables → Actions**.

| Kind | Name | Value |
|---|---|---|
| Secret | `MONSTERASP_SITE` | site name, for example `site12345` |
| Secret | `MONSTERASP_SERVER` | server, for example `site12345.siteasp.net` |
| Secret | `MONSTERASP_USERNAME` | WebDeploy login |
| Secret | `MONSTERASP_PASSWORD` | WebDeploy password |
| Secret | `MONSTERASP_SQL_CONNECTION_STRING` | database connection string |
| Variable | `PUBLIC_BASE_URL` | `https://<your-site>.runasp.net` |
| Secret | `BREVO_API_KEY` | Brevo API key |
| Variable | `EMAIL_FROM` / `EMAIL_FROM_NAME` | the verified Brevo sender address, and a display name |
| Secret | `BOOTSTRAP_ADMIN_USER` / `BOOTSTRAP_ADMIN_PASSWORD` | first platform admin, created only if none exists |
| Secret | `METRICS_TOKEN` | optional, protects `/metrics` |
| Variable + Secret | `TURNSTILE_SITE_KEY` + `TURNSTILE_SECRET_KEY` | optional CAPTCHA on sign-up. Create a free widget in the Cloudflare dashboard (Turnstile → Add widget, hostname = the site's address). Without both, sign-up has no CAPTCHA. |
| Variable | `DB_LIMIT_MB` | optional, default 1024: the database size the storage guard protects |
| Secret | `ALERT_EMAIL` | optional: where error and storage alerts go (at most 5 a day). A secret so the public run log never shows it |
| Variable + Secrets | `BACKUP_ENABLED=true` + `BACKUP_CONNECTION_STRING` + `BACKUP_PASSPHRASE` | optional weekly encrypted backup (workflow *Weekly encrypted backup*). Use the **remote** connection string from the MonsterASP database panel. The passphrase must be 20+ characters; keep a copy in a password manager, since backups cannot be read without it |
| Variable | **`MONSTERASP_DEPLOY`** | safety switch: while it is not `true`, a manual run deploys nothing. The owner decides when to set it. |

## 4. Releasing

Once `MONSTERASP_DEPLOY` is `true`: **Actions → Deploy to MonsterASP → Run workflow** on `main`. The job:
1. Builds the app on a Windows runner.
2. Writes `appsettings.Production.json` from the secrets into the published folder only. It never enters the repository.
3. Copies the site with Web Deploy, taking it offline for a few seconds.
4. Waits until `PUBLIC_BASE_URL/health/ready` answers 200 **and** `/health/live` reports the commit just deployed, then checks that the home, sign-in, sign-up and privacy pages answer 200.
5. Tags the commit `release-YYYYMMDD-HHMM-<sha>`. The tags are the release history.

Database tables are created automatically on the first start. In Production the app refuses to start on settings that would break quietly (a `PublicBaseUrl` that is not https or still `example.com`, Brevo selected without a key); the reason is in the host's stdout log.

### Rolling back

Run the workflow again with **ref** set to an earlier `release-…` tag. The code goes back; the database stays as it is, which is safe because migrations only ever add tables and columns (see `docs/DECISIONS.md`, D-12). A release that would drop or rename anything is split in two: first stop using it, later remove it.

The downtime per deploy is the few seconds Web Deploy keeps the site offline. A zero-downtime switch needs two instances, which the free plan does not have.

## Notes

| | |
|---|---|
| Sleep | IIS stops the app after a quiet period. The first visit afterwards takes a few seconds. Queued e-mails go out once the app is awake. |
| Space | Only answers are stored, as text. 1 GB holds hundreds of thousands of responses. Members' answers stay until they delete the survey or account (D-28); the storage guard stops new content before the limit. |
| Somee | Nothing here touches Somee. Keep the old site until the new one works. |
| Turning it off | Set the `MONSTERASP_DEPLOY` variable to anything but `true`. |
