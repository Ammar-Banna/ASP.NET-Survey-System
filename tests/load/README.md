# Load tests (k6)

Run against the compose stack. **Turn rate limiting off** for load runs: all synthetic traffic comes from one IP and would be throttled after 10 submits/hour, which would measure the limiter, not the app. Throttling itself is covered by integration tests.

```bash
RATE_LIMITING_ENABLED=false docker compose up -d --build
k6() { local envs=("${@:1:$#-1}"); docker run --rm --network host -v "$PWD/tests/load:/scripts" -w /scripts "${envs[@]}" grafana/k6 run --summary-export=/scripts/results/last.json "${@: -1}"; }
mkdir -p tests/load/results && chmod 777 tests/load/results
```

| Script / scenario | Command | What |
|---|---|---|
| `critical-paths.js` `submit` | `k6 -e SCENARIO=submit -e RATE=200 -e DURATION=45s critical-paths.js` | Open model: GET form + POST, ramp to RATE/s |
| `critical-paths.js` `dashboard` | `k6 -e SCENARIO=dashboard -e VUS=5 -e DURATION=40s critical-paths.js` | Fixed pool of signed-in admins: dashboard + live search, no think time |
| `critical-paths.js` `login` | `k6 -e SCENARIO=login -e RATE=10 -e DURATION=30s critical-paths.js` | Admin sign-ins (PBKDF2 is deliberately expensive) |
| `platform.js` `respond` | `k6 -e SCENARIO=respond -e RATE=100 platform.js` | People answering a user-built survey (setup creates and publishes it through Mailpit) |
| `platform.js` `owner` | `k6 -e SCENARIO=owner -e VUS=10 -e THINK=2 platform.js` | Owners on results, live wall and builder autosave (409 on a stale revision is expected) |
| `platform.js` `mixed` | `k6 -e SCENARIO=mixed -e RATE=100 -e VUS=20 -e THINK=2 -e SIGNUP_RATE=5 platform.js` | The platform's worst day: answers + owners + sign-ups at once |
| `worst-day.js` | `k6 -e PEAK=60 -e HOLD=60s worst-day.js` | Submit spike + 3× readers + 5 admins + double-submit races, all at once |

Thresholds (error rate < 1 %, checks > 99 %, p95 limits) fail the run, so the scripts double as CI gates (CI runs a 20/s submit smoke).

After `worst-day.js`, verify exactly-once on the race forms:

```sql
SELECT COUNT(*), COUNT(DISTINCT EmailNormalized) FROM SurveyResponses WHERE Email LIKE 'race.%';  -- both must equal 50
```

To measure one instance shaped like the MonsterASP free plan (1 CPU, 256 MB, workstation GC) instead of two behind Caddy, add the override and use `-e BASE_URL=http://localhost:8081`:

```bash
RATE_LIMITING_ENABLED=false docker compose -f docker-compose.yml -f tests/load/monsterasp-like.yml up -d --build sql app1 mailpit
```

Results and before/after numbers: [docs/LOAD-TEST-REPORT.md](../../docs/LOAD-TEST-REPORT.md).
