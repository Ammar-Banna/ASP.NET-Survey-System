# Deploying to Cloudflare

```
Browser ──HTTPS──▶ Cloudflare Worker ──▶ Container (this repo's Dockerfile) ──TCP 1433──▶ Azure SQL
                   deploy/cloudflare/        one instance, sleeps when idle               free offer
```

- **App:** [Cloudflare Containers](https://developers.cloudflare.com/containers/). Needs the **Workers Paid plan ($5/month)**. The Worker in `deploy/cloudflare/src/index.ts` starts the container on the first request, forwards traffic to it, and lets it sleep after 15 minutes without requests.
- **Database:** Cloudflare has no SQL Server, so the database is **Azure SQL Database (free offer)**. The code doesn't change: migrations run automatically when the app starts.
- **Deploys:** GitHub Actions → *Deploy to Cloudflare* (`.github/workflows/deploy-cloudflare.yml`), run by hand. The runner builds the Docker image and pushes it to Cloudflare. Nothing has to be installed on your computer.

## 1. Azure SQL (once)

1. In the Azure portal, open **Azure SQL** → **Create** → **SQL databases / Single database**, then choose **Apply offer** (the free offer).
2. Create a new server and pick **Use SQL authentication**. Write down the admin login and the password (use a long, random password).
3. When the free monthly limit is reached, choose **Auto-pause the database until next month**. This keeps it free.
4. On the server, go to **Networking**:
   - Public access: **Selected networks**.
   - Add a firewall rule from `0.0.0.0` to `255.255.255.255`. Cloudflare containers don't have fixed outgoing IP addresses. The connection is still protected by TLS (`Encrypt=True`) and the SQL password.
5. Build the connection string from the server and database names:

   ```
   Server=tcp:<server>.database.windows.net,1433;Initial Catalog=<database>;User ID=<login>;Password=<password>;Encrypt=True;TrustServerCertificate=False;Connect Timeout=60;ConnectRetryCount=3;ConnectRetryInterval=10
   ```

   `Connect Timeout=60` gives a paused database time to resume, which takes about a minute after idle periods.

## 2. Cloudflare (once)

1. **Workers & Pages → Plans**: subscribe to **Workers Paid**.
2. **Account API tokens → Create token**:
   - Start from the **Edit Cloudflare Workers** template.
   - Add **Account → Workers Containers → Edit**.
   - Limit the token to your account.
3. Copy your **Account ID**, shown on the Workers & Pages overview page.

## 3. GitHub settings (once)

Go to **Settings → Secrets and variables → Actions**.

| Kind | Name | Value |
|---|---|---|
| Secret | `CLOUDFLARE_API_TOKEN` | token from step 2 |
| Secret | `CLOUDFLARE_ACCOUNT_ID` | account ID |
| Secret | `AZURE_SQL_CONNECTION_STRING` | connection string from step 1 |
| Variable | `PUBLIC_BASE_URL` | `https://survey-system.<your-subdomain>.workers.dev` (or your custom domain) |
| Secret | `BOOTSTRAP_ADMIN_USER` / `BOOTSTRAP_ADMIN_PASSWORD` | first platform admin, created only if none exists |
| Secret | `SMTP_HOST`, `SMTP_USER`, `SMTP_PASSWORD` | outgoing mail; without them, sign-up e-mails are only logged |
| Variable | `EMAIL_FROM`, `EMAIL_FROM_NAME`, `SMTP_PORT` | sender address, sender name, port (default 587) |
| Secret | `METRICS_TOKEN` | optional, protects `/metrics` |

Optional values can be left out.

## 4. Deploy

**Actions → Deploy to Cloudflare → Run workflow.** The job:
1. Type-checks the Worker.
2. Builds the image and deploys the Worker, container and secrets.
3. Waits until `PUBLIC_BASE_URL/health/ready` answers 200.

The first run takes a few minutes. Run the workflow again whenever you want to publish what is on `main`.

## Behaviour and costs

| | |
|---|---|
| Cold start | After 15 minutes without requests the container sleeps. The next visitor waits a few seconds, or about a minute if Azure SQL also paused, and sees a short "starting up" page that reloads itself. |
| Instance | `basic` (1/4 vCPU, 1 GiB). To make it faster, change `instance` in `src/index.ts` to `standard-1`. |
| One instance | All traffic goes to one container, so in-memory rate limits and caches stay correct. Sign-in cookies use keys stored in the database, so they survive restarts. |
| E-mail | Queued e-mails are sent while the container is awake. The request that queues them keeps it awake for 15 minutes. |
| Cost | Workers Paid at $5/month includes 25 GiB-hours of memory. A `basic` container awake about 8 hours a day stays around **$5–7/month** in total. Awake 24/7 it is roughly $12/month. Azure SQL stays $0 within the free offer. |

## Custom domain (optional)

Add the domain to Cloudflare, then go to **Workers & Pages → survey-system → Settings → Domains & Routes → Add custom domain**. Update the `PUBLIC_BASE_URL` variable and run the workflow again.
