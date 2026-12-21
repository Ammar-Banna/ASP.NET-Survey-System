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
| Owner actions | Create the UptimeRobot monitor; add the Turnstile and backup secrets when those phases land (each phase's doc says which). |

## Gotchas
- CI's k6 smoke in the container job sometimes times out on SQL; re-running the failed job passes. Pre-existing, not caused by changes.
- Kestrel limits in `Program.cs` do not apply under IIS in-process hosting; IIS limits do.
