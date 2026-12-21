# Load and failure test report

All numbers below were **measured**, not estimated. Raw k6 summaries are written to `tests/load/results/` (git-ignored); the commands to reproduce each run are at the end.

## Test setup

| Item | Value |
|---|---|
| Host | One 4 vCPU / 16 GB Linux VM, **shared** by everything below (so results are conservative) |
| App | 2 instances of the production image (`Dockerfile`), each capped at **1 CPU / 512 MB** |
| Load balancer | Caddy 2, `least_conn`, active health check on `/health/live`, 3 s retry on connection failure |
| Database | SQL Server 2022 (container, no limits) |
| E-mail | Mailpit (SMTP sink); daily cap 500 |
| Load generator | k6 2.4 (Docker, same host) |
| Data size | Grew from 320 to **141,437** responses during the tests (≈ 100× the expected size of a real survey) |
| Rate limiting | **Disabled for load runs** (all synthetic traffic comes from one IP and would be throttled after 10 submits/hour). Throttling is proven separately by integration tests. |

Thresholds used as pass/fail: error rate < 1 %, checks > 99 %, submit p95 < 800 ms (worst day: < 1 s), page p95 < 500 ms.

---

## 1. Public survey submit (critical path)

Each iteration = `GET /` (form, antiforgery + idempotency token) + `POST /` (validate, transaction: response + skills + outbox row) + redirect.

| Target rate | Achieved | Errors | Submit p50 / p95 / p99 | Form GET p95 | Verdict |
|---:|---:|---:|---|---:|---|
| 50 /s | 42.6 /s ¹ | 0 % | 7 / 9 / 13 ms | 3 ms | ✅ |
| 100 /s | 85 /s ¹ | 0 % | 7 / 9 / 12 ms | 3 ms | ✅ |
| 200 /s | 170 /s ¹ | 0 % | 6 / 10 / 17 ms | 3 ms | ✅ |
| 400 /s | 336 /s | 0 % | 45 / 289 / 522 ms | 73 ms | ✅ knee: p95 still < 800 ms |
| 700 /s | 409 /s | 0 % | 582 / 1,359 / 1,809 ms | 237 ms | ❌ saturated (CPU), queueing, **no errors** |

¹ Average over the whole run including the 15 s ramp; the plateau ran at the target rate.

> **Tested limit:** about **350–400 submissions per second** with 2 single-CPU instances, i.e. **> 1.2 million submissions per hour**. Past that, requests queue (latency grows); nothing fails or is lost.

## 2. Before / after comparisons

### 2a. Horizontal scaling: 1 vs 2 instances (300 submits/s offered)

| | 1 instance | 2 instances |
|---|---:|---:|
| Submit p95 | 400 ms | **82 ms** |
| Form GET p95 | 196 ms | **23 ms** |
| Dropped iterations | 181 | 31 |
| Errors | 0 % | 0 % |

Instances are stateless (shared Data Protection keys in SQL, no session state), so adding one is a config change.

### 2b. Caching: lookup cache off vs on (2 instances, 300 submits/s offered)

| | Cache **off** | Cache **on** |
|---|---:|---:|
| Achieved rate | 215 /s | 254 /s |
| Submit p95 | 1,981 ms | **82 ms** |
| Form GET p95 | 728 ms | **23 ms** |
| Dropped iterations | 2,560 | 31 |

The four lookup lists (ages, genders, countries, skills) are read on every form render and every validation. Caching them (10 min TTL ± 10 % jitter, single-flight refresh) is the single biggest win in the system.

### 2c. Admin dashboard at 131k rows: the bug load testing found

The first dashboard run **failed badly**: 43–63 % errors, p95 ≈ 37 s, and the load balancer returned `503 no upstreams available` for *every* page, including static ones.

Root causes (all fixed, all covered by tests):

| # | Problem | Fix |
|---|---|---|
| 1 | List query used `COUNT(*) OVER()` and a per-row `STRING_AGG` subquery, so SQL built skills strings for **all** matching rows to show 25 (435–1,169 ms SQL CPU per request) | Page keys first from a narrow ordered index, then enrich only those 25 rows; separate count, skipped when the first page is short |
| 2 | Search used an accent-insensitive collation `LIKE '%term%'` (≈ 0.9 s CPU per search) | Persisted, pre-folded `SearchKey` column (lower case, accents, harakat, tatweel, Arabic letter variants) compared in a binary collation. Same results (verified: 8,855 rows both ways), ⅓ of the CPU |
| 3 | Dashboard stats ran 6 aggregate scans per page view | Cached 30 s per culture with single-flight (eventually consistent by design) |
| 4 | **Cascading failure:** LB health check used `/health/ready` (needs SQL) and ejected instances on 5xx. When SQL was slow, *both* instances were ejected at once → total outage | LB checks `/health/live`; 5xx no longer ejects an instance. Readiness stays for orchestrators and alerts |
| 5 | Admin queries could hold pooled connections for 30 s | 10 s command timeout on admin queries |

Same harness, same data (131k rows), old code vs new code:

| Signed-in admins (no think time) | Metric | Before | After |
|---|---|---:|---:|
| 5 | Dashboard + search per second | 2.4 | **44** (18×) |
| 5 | Dashboard p95 | 1,721 ms | **52 ms** |
| 5 | Live search p95 | 2,225 ms | **166 ms** |
| 20 | Dashboard + search per second | 2.7 | **54** |
| 20 | Dashboard p95 | 6,147 ms | **135 ms** |
| 20 | Live search p95 | 6,435 ms | **541 ms** |

Errors: 0 % in all four runs.

## 3. Admin sign-in

| Offered | Achieved | Errors | p50 / p95 / p99 (all requests) |
|---:|---:|---:|---|
| 10 logins/s | 10 /s | 0 % | 71 / 103 / 181 ms |
| 30 logins/s | 22.6 /s | 0 % | 1,309 / 4,735 / 5,751 ms |

Password hashing (PBKDF2) is deliberately expensive, so ≈ 22 logins/s is the CPU ceiling of two single-CPU instances. A real deployment has a handful of admins. An attacker is held far below this by the per-IP login limit (10 per 15 min) and account lockout. See residual risk "login CPU" in `SECURITY.md`.

## 4. Worst-day scenario

The link is shared university-wide while admins watch the dashboard, all at once for 80 s:

| Stream | Load |
|---|---|
| Submissions | ramp to **60 /s**, hold 60 s |
| People who open the form and leave | ramp to **180 /s** |
| Admins | 5 signed-in admins refreshing and searching non-stop |
| Double-submit race | 50 forms, each posted **5× in parallel** (double click / flaky mobile retry) |

| Result | Value |
|---|---|
| Requests | ≈ 25,000, **0 % errors**, 100 % of 25,062 checks passed |
| Submit p50 / p95 / p99 | 25 / 67 / 124 ms |
| Form GET p95 | 19 ms |
| Dashboard p95 | 118 ms |
| Race outcome | 50 forms × 5 copies → **exactly 50 rows**, 50 distinct e-mails; every copy answered with the thank-you redirect |

## 5. Failure drills

| Drill | What happened | Verdict |
|---|---|---|
| **Kill one instance** (`docker kill`, SIGKILL) at +15 s during 100 submits/s, restart at +30 s | 10,014 requests, **0 failed**. Caddy retried the 3 in-flight requests on the surviving instance; the submit idempotency key makes a retried POST safe | ✅ |
| **Database down 20 s** during 10 submits/s, *before* fix | Form page and static pages stayed up (lookups served from cache), but each submit hung up to 13.7 s (15 s connect timeout) and showed a generic error page. Typed answers were lost | ⚠️ fixed |
| **Database down 20 s**, *after* fix | Submits answer **503 + Retry-After within p95 2.4 s** with the form still filled in and a clear "couldn't save, nothing is lost" message (same idempotency key, so a retry after recovery cannot double-count). Recovered automatically when SQL returned, with no app restart | ✅ |
| **E-mail provider down / failing** | Covered by integration tests: retries with exponential backoff + jitter, circuit breaker stops calling the provider, dead letters visible to admins and re-drivable, no duplicate sends with two workers | ✅ (tests) |
| **E-mail flood / cost** | During the load test the daily cap (500) was reached: 140k confirmation e-mails were **held, not sent**, and the worker logged and counted it. That is the cost kill-switch working | ✅ |
| **Fresh server** (empty SQL Server) | Found a crash: the app expected the database to exist (error 4060). Fixed: the migrator creates it; two instances racing on first boot are safe | ✅ fixed |
| **Fresh database, 2 instances booting together** (found by the CI load smoke: 2 % of submits failed with 400) | Each instance created its own Data Protection key, so a form rendered by one instance failed antiforgery on the other. Fixed: the first key is created once under a database lock. Same smoke after the fix: **1,614/1,614 checks**, exactly 1 key | ✅ fixed |
| **500 concurrent submissions of one e-mail** on a busy database | SQL Server picked deadlock victims (error 1205) instead of reporting duplicates; reproduced 6/6 under CPU contention. Fixed: the insert first takes an update range lock on that e-mail key (`UPDLOCK, HOLDLOCK`), so racers queue on one lock in one order; bounded retry kept as a safety net. After: 6/6 pass, test suite 2.7× faster | ✅ fixed |

## 6. Regression check on the final build

Fresh database, final code (all fixes above), same harness:

| Run | Achieved | Errors | Submit p50 / p95 / p99 |
|---|---:|---:|---|
| 200 submits/s | 170 /s | 0 % | 6 / 18 / 42 ms |
| 400 submits/s | 337 /s | 0 % | 35 / 270 / 467 ms (was 45 / 289 / 522) |
| Worst day (60 submits/s + 180 reads/s + 5 admins + races) | 264 it/s | 0 %, 29,479/29,479 checks | 20 / 48 / 66 ms; race → exactly 50 rows |

## 7. What held, what is fragile, limits

**Held**
- Submit path: linear to ≈ 350 /s, no errors even when overloaded, exactly-once under races.
- Instance loss: invisible to users.
- DB outage: degrades to a friendly, answer-preserving 503; self-heals.
- Cost: e-mail cap held under a 140k-message flood.

**Fragile / limits**
- **Leading-wildcard search scans the table.** At 141k rows a search costs ≈ 0.3 s SQL CPU; 20 admins searching non-stop reach p95 ≈ 0.5 s. Fine for a survey (real size ≪ 10k rows). Beyond ~1M rows, add SQL Server Full-Text Search or a trigram index.
- **SQL Server is the single shared dependency** (one container here). See `OPERATIONS.md` for HA options and the restore drill.
- **Rate limits are per instance** (in memory). With N instances an IP gets up to N× the limit. Acceptable at 2–3 instances; for more, put the limits at the edge (CDN/WAF) or move them to a shared store.
- **Login CPU**: ≈ 22 logins/s ceiling (by design).
- The load generator shared the CPU with the system under test, so real capacity on dedicated hosts is higher than shown.

## 8. Platform paths on a MonsterASP-sized instance (2026-12-21)

The sections above test the original survey. This one tests the self-service platform (answering a user-built survey, owners watching results, sign-ups) on **one** instance shaped like the MonsterASP free plan: **1 CPU, 256 MB, workstation GC** (`tests/load/monsterasp-like.yml`). SQL Server had no limits; MonsterASP's shared SQL may be slower. Script: `tests/load/platform.js`.

### 8a. Each path alone

| Scenario | Throughput | p95 | Errors | Peak memory / CPU |
|---|---|---|---|---|
| Answer a survey (GET + POST), 20/s | 17 it/s | GET 6 ms · POST 11 ms | 0 % | 118 MB / 6 % |
| Answer a survey, 100/s | 81 it/s | GET 3 ms · POST 8 ms | 0 % | 130 MB / 43 % |
| Answer a survey, 200/s | 157 it/s | GET 11 ms · POST 21 ms | 0 % | 131 MB / 74 % |
| 10 owners, no pause at all (results, live wall, autosave) | 66 it/s | results 60 ms · autosave 57 ms | 0 % | 116 MB / 100 % |
| Sign-ups, 2/s | 2 it/s | 87 ms | 0 % | 127 MB / 25 % |

Answering is cheap: a guarded counter update and two inserts. 200 answers a second is far beyond what a free-plan survey will see.

### 8b. Worst day: everything at once (before / after)

100 answers/s offered, 20 owners refreshing results and saving the builder every 1–3 s, 5 sign-ups/s, for 60 s. Both builds warmed up for 30 s first, same machine, same commands.

| p95 | Before | After |
|---|---|---|
| Submit an answer | **841 ms** (fails the 800 ms threshold) | **309 ms** |
| Open the answer page | 422 ms | 153 ms |
| Results page | 579 ms | 181 ms |
| Builder autosave | 704 ms | 201 ms |
| Sign-up | 247 ms | 231 ms |
| Median submit | 172 ms | 6 ms |
| Errors / dropped iterations | 0 % / 79 | 0 % / 45 |
| Peak memory | 199 MB | 189 MB |

**What was wrong:** every results view and every live-wall poll re-ran the full aggregation (six grouped queries), and any number of password hashes (≈ 75 ms of CPU each) could run at once. On one core both competed with people answering.

**Fixes:**
1. Results are cached for `Caching:ResultsTtlSeconds` (5 s) per survey version, culture and filter, with single-flight: one computation serves every caller in that window. Proven by `Results_are_computed_once_per_interval_for_everyone`.
2. A global bulkhead lets at most `RateLimiting:HashingConcurrency` (one per core) sign-ins, sign-ups and password changes hash at a time; the rest queue (up to 100) or get 429 with `Retry-After: 2`. Proven by `Parallel_sign_ins_beyond_the_bulkhead_are_told_to_retry`.

No out-of-memory kill or restart in any run. The first run after a cold start is slower while .NET compiles hot paths; IIS on MonsterASP has the same warm-up after it stops an idle site.

### 8c. Races on the platform (integration tests, real SQL Server)

| Race | Result |
|---|---|
| 30 sign-ups with one address at once | One account; all 30 callers get the same answer |
| One verification link posted 10 times at once | Works once |
| One reset link posted 10 times at once | One password set |
| Survey closed in the middle of 20 simultaneous answers | Count and rows match exactly; nothing gets in afterwards |
| 20 survey creations at the quota (existing) | Exactly 4 |
| Response cap 3 with 12 simultaneous answers (existing) | Exactly 3 |

## Reproduce

```bash
# stack with 2 instances; rate limits off for synthetic load from one IP
RATE_LIMITING_ENABLED=false docker compose up -d --build
k6() { docker run --rm --network host -v "$PWD/tests/load:/scripts" -w /scripts "$@"; }

k6 -e SCENARIO=submit -e RATE=200 -e DURATION=45s grafana/k6 run critical-paths.js
k6 -e SCENARIO=dashboard -e VUS=5 -e DURATION=40s grafana/k6 run critical-paths.js
k6 -e SCENARIO=login -e RATE=10 -e DURATION=30s grafana/k6 run critical-paths.js
k6 -e PEAK=60 -e HOLD=60s grafana/k6 run worst-day.js

# 1 vs 2 instances:     docker compose stop app2
# cache off vs on:      CACHING_ENABLED=false RATE_LIMITING_ENABLED=false docker compose up -d
# instance failure:     docker kill survey-system-app1-1   (during a submit run)
# database outage:      docker compose stop sql; sleep 20; docker compose start sql

# section 8: one MonsterASP-sized instance on :8081
RATE_LIMITING_ENABLED=false docker compose -f docker-compose.yml -f tests/load/monsterasp-like.yml up -d --build sql app1 mailpit
k6 -e BASE_URL=http://localhost:8081 -e SCENARIO=respond -e RATE=200 -e DURATION=45s grafana/k6 run platform.js
k6 -e BASE_URL=http://localhost:8081 -e SCENARIO=mixed -e RATE=100 -e VUS=20 -e THINK=2 -e SIGNUP_RATE=5 -e DURATION=60s grafana/k6 run platform.js
```
