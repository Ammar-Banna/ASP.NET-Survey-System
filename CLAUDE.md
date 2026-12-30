# Survey System: instructions for agents and new contributors

ASP.NET Core 10 Razor Pages + Dapper + SQL Server. One web project (`src/SurveySystem.Web`), one test project (`tests/SurveySystem.Tests`). Read `docs/HANDOFF.md` first for the current state, and `docs/DECISIONS.md` before changing anything structural.

## Release process (set by the owner, do not change)
1. Implement the requested change on a `claude/*` branch.
2. When every test passes, squash-merge into `main` without waiting.
3. The owner tries `main`.
4. Only when the owner says «ارفع» or «انشر», dispatch `.github/workflows/deploy-monsterasp.yml`. A merge never deploys.
5. Never set or change the `MONSTERASP_DEPLOY` variable: it is the owner's safety switch.

## Hard rules
- The repository is public: no secrets, connection strings, account subdomains or personal e-mail addresses in commits.
- Strict CSP: no inline `<script>`, no `style=` attributes, no third-party scripts unless a decision in `docs/DECISIONS.md` allows one.
- Every user-visible string goes through `Localization/Strings-en.json` and `Strings-ar.json` (English is the default; Arabic is right-to-left).
- Migrations are embedded SQL files `Data/Migrations/NNNN_*.sql`, run once, in order, and only add (D-12).
- CI builds with `-warnaserror`.

## Commands
```bash
# SQL Server for tests (once per machine)
docker run -d --name sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='Dev_Passw0rd!' -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest
# Full suite
TEST_SQL_SERVER="Server=localhost,1433;User ID=sa;Password=Dev_Passw0rd!;TrustServerCertificate=True" dotnet test SurveySystem.sln -c Release
# Build like CI
dotnet build SurveySystem.sln -c Release -warnaserror
# Whole stack with load balancer, mail catcher and E2E (see docs/OPERATIONS.md)
docker compose up --build
```

## Changing code safely (refactor protocol)
1. Pin today's behaviour with a test before moving code.
2. Change structure without changing behaviour; keep the commit small.
3. Run the full suite; behaviour changes go in their own commit with their own test.
4. Comments say *why*, never *what*; delete comments that no longer match the code.

## Where things are
| Area | Path |
|---|---|
| Start-up (services, sign-in, rate limits, request pipeline, logs) | `src/SurveySystem.Web/Program.cs` calls one file per topic in `Startup/` |
| Options and production checks | `Infrastructure/Options.cs`, `Infrastructure/StartupChecks.cs` |
| Member accounts | `Features/Accounts` (`AccountRegistration`: sign-up, confirming, reset; `AccountService`: sign-in and settings) |
| Survey builder, answering, results | `Features/Forms`, `Pages/Me`, `Pages/S` |
| Browser scripts | `wwwroot/js`: `site.js` on every page; `builder.js`, `respond.js`, `live.js`, `form-checks.js` and `dashboard.js` only where used |
| E-mail outbox | `Features/Notifications` |
| Load tests (k6) | `tests/load` |
| Deploy | `.github/workflows/deploy-monsterasp.yml`, `docs/DEPLOY-MONSTERASP.md` |
