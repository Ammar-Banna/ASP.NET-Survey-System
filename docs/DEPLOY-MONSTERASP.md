# Deploying to MonsterASP.NET (free plan)

```
merge to main ─▶ ci (tests) ─▶ Deploy to MonsterASP ─▶ IIS site + SQL Server database
                  green           Web Deploy, port 8172      on MonsterASP
```

Once it is set up, **every change merged into `main` deploys itself** after the tests pass. You can also start a deploy by hand: **Actions → Deploy to MonsterASP → Run workflow**.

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
| Variable | **`MONSTERASP_DEPLOY`** | **`true`**: turns on automatic deploys |

## 4. First deploy

**Actions → Deploy to MonsterASP → Run workflow.** The job:
1. Builds the app on a Windows runner.
2. Writes `appsettings.Production.json` from the secrets into the published folder only. It never enters the repository.
3. Copies the site with Web Deploy, taking it offline for a few seconds.
4. Waits until `PUBLIC_BASE_URL/health/ready` answers 200.

Database tables are created automatically on the first start.

## Notes

| | |
|---|---|
| Sleep | IIS stops the app after a quiet period. The first visit afterwards takes a few seconds. Queued e-mails go out once the app is awake. |
| Space | Only answers are stored, as text. 1 GB holds hundreds of thousands of responses. Old data is removed after `Survey:RetentionDays` (730 days by default). |
| Somee | Nothing here touches Somee. Keep the old site until the new one works. |
| Turning it off | Set the `MONSTERASP_DEPLOY` variable to `false`. |
