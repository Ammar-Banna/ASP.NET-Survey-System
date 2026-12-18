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
| `worst-day.js` | `k6 -e PEAK=60 -e HOLD=60s worst-day.js` | Submit spike + 3× readers + 5 admins + double-submit races, all at once |

Thresholds (error rate < 1 %, checks > 99 %, p95 limits) fail the run, so the scripts double as CI gates (CI runs a 20/s submit smoke).

After `worst-day.js`, verify exactly-once on the race forms:

```sql
SELECT COUNT(*), COUNT(DISTINCT EmailNormalized) FROM SurveyResponses WHERE Email LIKE 'race.%';  -- both must equal 50
```

Results and before/after numbers: [docs/LOAD-TEST-REPORT.md](../../docs/LOAD-TEST-REPORT.md).
