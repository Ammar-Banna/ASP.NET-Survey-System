# Security review

This review assumes an attacker. For every threat it states whether the threat **applies** here, what was **done**, the **test that proves it** (a test in `tests/SurveySystem.Tests` unless marked E2E or load), and what **risk remains**. Run everything with `dotnet test` (needs Docker, or set `TEST_SQL_SERVER`).

## Attack surface

| Surface | Who can reach it | Notes |
|---|---|---|
| `/skills` (built-in survey) | Anyone | Antiforgery token, idempotency token, rate limit 10 submits/hour/IP, 64 KB body limit |
| `/s/{id}`, `/s/{id}/live`, `/s/{id}/report` | Anyone with the link | 60 answers/hour/IP; live results only when the owner made them public; reports 10/hour/IP |
| `/Account/*` | Anyone | Sign-up, confirmation, reset 10/hour/IP; sign-in 10/15 min/IP with lockout; optional CAPTCHA on sign-up |
| `/Me/*`, `/Me/api/*` | Signed-in members | Every query is scoped to the owner; antiforgery on the JSON API |
| `/`, `/About`, `/Privacy`, `/Terms`, `/Thanks`, `/Status/{code}` | Anyone | Static content |
| `POST /culture` | Anyone | Sets the language cookie; `returnUrl` must be local |
| `/Admin/Login`, `/Admin/TwoFactor` | Anyone | Rate limit 10/15 min/IP, account lockout, constant-time failure path |
| `/Admin/*`, `GET /Admin/Export` | Signed-in admins | Cookie auth, security-stamp check on every request, audit log |
| `/health/live`, `/health/ready` | Anyone (meant for the LB) | Expose only `Healthy`/`Unhealthy` |
| `/metrics` | Bearer token only | 404 when no token is configured outside Development |
| SQL Server | App only | Not exposed by the compose stack (no host port) |
| SMTP provider | Outbound only | Behind timeout, retry and circuit breaker |
| CLI (`dotnet SurveySystem.Web.dll admin ...`) | Operators with shell access | Password from env or stdin, never from argv |

There is **no** public JSON API, GraphQL, WebSocket, file upload, XML input, SAML/OAuth/JWT, payment or browser-side database key. Threats that only exist on those surfaces are listed as *not applicable* below, with the reason, so the claim can be checked.

---

## Transport and HTTP layer

| Threat | Applies? | Fix | Proof | Residual risk |
|---|---|---|---|---|
| **HTTP/2 Rapid Reset** (CVE-2023-44487) | Yes, if HTTP/2 reaches Kestrel | Kestrel on .NET 10 is patched; `MaxStreamsPerConnection = 100`; header timeout 15 s; in production TLS/HTTP2 terminates at the LB/edge | Kestrel limits in `Startup/Pipeline.cs` | Volumetric DDoS needs an edge/CDN with DDoS protection; an app cannot absorb it |
| **Request smuggling** (CL.TE / TE.CL) | Yes, with a proxy in front | Kestrel rejects requests with both `Content-Length` and `Transfer-Encoding`; Caddy normalises requests; only one hop is trusted | Kestrel built-in behaviour; `ForwardLimit = 1` | Re-check if another proxy layer is added |
| **Cache poisoning** | Yes, with a CDN | HTML is `Cache-Control: no-cache, no-store`; only fingerprinted static files are cacheable (`immutable`, 1 year); links in e-mails use the configured `Survey:PublicBaseUrl`, never the `Host` header; `X-Forwarded-Host` is **not** trusted | `Security_headers_and_no_store_on_pages`; verified on the production image: `site.<hash>.css` → `max-age=31536000, immutable`, Brotli | Set `AllowedHosts` to the real domain in production (default `*`) |
| **Spoofed IP headers to dodge rate limits** | Yes | `X-Forwarded-For` honoured only from configured `KnownProxies`/`KnownNetworks`; Caddy overwrites client-sent XFF | `Submissions_beyond_the_limit_get_429_with_retry_after_and_spoofed_ips_do_not_help` | Limits are per instance (see "Rate limits" below) |
| **ReDoS** | Low | No user input is matched with backtracking regexes; e-mail validation is a linear scan; the only regex (`GO` splitter for migrations) has a timeout and runs on embedded files | `Email_check_is_linear_on_hostile_input` | None known |
| **Clickjacking / MIME sniffing / referrer leaks** | Yes | `frame-ancestors 'none'`, `X-Frame-Options: DENY`, `nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy` locked down, COOP/CORP same-origin | `Security_headers_and_no_store_on_pages`, E2E `static pages, 404 and security headers` | — |
| **XSS** | Yes (admins view user input) | Razor encodes all output; strict CSP with no inline scripts or styles (`script-src 'self'; style-src 'self'`); chart heights use classes, not inline styles; live search swaps in server-rendered, encoded HTML only | `Stored_xss_in_a_response_is_rendered_inert_in_the_dashboard` | — |
| **CSRF** | Yes | Antiforgery on every POST (forms + language switch + logout); the antiforgery cookie is `SameSite=Strict`, the sign-in cookie `Lax` (a link in an e-mail opens signed in; cross-site POSTs carry no cookie) | `Post_without_antiforgery_token_is_rejected` | — |
| **Open redirect** | Yes (`/culture?returnUrl=`) | Only local URLs accepted, otherwise `/` | `Culture_switch_refuses_open_redirects` | — |
| **CSV/formula injection** in exports | Yes | Cells starting with `= + - @ \t \r` are prefixed; UTF-8 BOM | `Csv_neutralises_formulas`, `Csv_export_escapes_formulas_and_includes_bom` | — |

## Admin authentication

| Threat | Applies? | Fix | Proof | Residual risk |
|---|---|---|---|---|
| **Brute force / credential stuffing** | Yes | Per-IP login limit (10/15 min) + per-account lockout after 5 failures (15 min), counted with one atomic `UPDATE` so parallel guesses can't slip through | `Login_endpoint_is_throttled`, `Account_locks_after_5_failures_even_for_the_right_password_then_unlocks_via_cli_service`, `Concurrent_failed_logins_are_all_counted_atomically` | Lockout can be abused to lock an admin out (DoS); mitigated by the CLI `admin unlock` and 2FA. Alert `LoginFailureSpike` |
| **Username truncation / collision** | Yes | Usernames are NFKC-normalised, ASCII-only, unique on the normalised form, and **rejected** (not truncated) when too long | `Usernames_are_rejected_not_truncated_when_too_long`, `Usernames_normalise` | — |
| **Unicode look-alike usernames** (`аdmin` with Cyrillic а) | Yes | Non-ASCII usernames rejected | `Usernames_reject_lookalikes_and_bad_shapes` | — |
| **2FA code replay** | Yes | RFC 6238 TOTP; the last accepted time-step is stored and advanced with an atomic compare-and-set, so a code works once | `Two_factor_is_required_and_codes_cannot_be_replayed`, `Totp_matches_rfc_vectors` | — |
| **2FA brute force** (incl. "many guesses in one request" à la GraphQL aliases) | Yes (the GraphQL vector itself does not exist) | One code per request; wrong codes count toward the same lockout; login rate limit applies to `/Admin/TwoFactor`; the pending-2FA cookie expires in 5 minutes | `Two_factor_is_required_and_codes_cannot_be_replayed` | — |
| **Timing attacks** (user enumeration, token compare) | Yes | Unknown users still run a full PBKDF2 verify against a dummy hash; generic error text; `FixedTimeEquals` for TOTP codes and the metrics token | `Login_succeeds_and_failure_message_does_not_reveal_which_part_was_wrong` | Network jitter hides the rest |
| **Session theft / stale sessions** | Yes | `HttpOnly`, `Secure` (`__Host-` prefix in production), `SameSite=Lax`, 30 min sliding; security stamp checked on every request, so a password change, 2FA change or CLI reset signs out every other session | `Changing_password_signs_out_other_sessions` | — |
| **Password storage** | Yes | ASP.NET Core Identity `PasswordHasher` (PBKDF2-HMAC-SHA512, salted, 100k iterations) | `Passwords_are_hashed_never_stored_in_plain_text` | Login is CPU-bound (≈ 22/s on 2×1 CPU, see load report). A distributed attacker could use it to burn CPU; the edge should rate-limit `/Admin/*` globally |
| **Insecure randomness** (`Math.random` etc.) | Yes | TOTP secrets: `RandomNumberGenerator` (160 bits). Cookies/tokens: Data Protection. No security value comes from `Math.random`; the builder's question keys (not secrets, validated by the server) use `crypto.getRandomValues` since 2026-12-21 | `Totp_secret_uses_csprng_and_is_160_bits` | The survey idempotency token is a `Guid` v4; it is not a secret (guessing one only makes *your own* post count as a replay) |
| **Padding oracle** | Low | Data Protection uses authenticated encryption (AES-256-CBC + HMAC-SHA256, encrypt-then-MAC); tampered cookies are rejected before decryption output is used | Framework guarantee | — |
| **SAML forgery, nOAuth unverified e-mail claims, JWT algorithm confusion** | **No** | There is no SAML, OAuth or JWT. Admin sign-in is local cookie auth | — | Re-review if SSO is added: then pin the IdP, require verified e-mail, and pin JWT algorithms |

## Data access and authorisation

| Threat | Applies? | Fix | Proof | Residual risk |
|---|---|---|---|---|
| **Broken access control** (each role) | Yes: roles are *anonymous* and *admin* | Every `/Admin` page and `/Admin/Export` requires auth by folder convention; anonymous users can only create a response, never read one | `Admin_pages_require_sign_in` (checks every admin route anonymously) | Single admin role: no per-admin data scoping (not needed for this product) |
| **RLS bypass via views / high-privilege functions** | **No** (in its classic form) | The database is never exposed to browsers or a public API; there is no anon key and no PostgREST-style surface. The one view (`v_SurveyResponses`) is read by the app only | — | The compose file connects as `sa` for convenience. **Production must use a least-privilege login** (`db_datareader`, `db_datawriter`, `EXECUTE`; DDL only for migrations, or run `migrate` with a separate login). See `OPERATIONS.md` |
| **SQL injection** | Yes | All queries are parameterised (Dapper); dynamic parts are fixed whitelisted fragments (culture column names); `LIKE` wildcards escaped | `Like_wildcards_are_escaped`, `Search_is_tolerant_of_arabic_variants_and_treats_wildcards_literally` | — |
| **Race conditions on contested resources** | Yes: "one response per e-mail" | The database picks the single winner with a unique index; the app never checks-then-inserts | `Worst_day_500_concurrent_submissions_with_one_email_have_exactly_one_winner`, worst-day load test (50 × 5 parallel → 50 rows) | — |
| **Duplicate effects from retries** | Yes | Submission idempotency key (unique index) + transactional outbox with dedup key; e-mails carry a deterministic `Message-ID` | `Concurrent_replays_of_one_token_create_exactly_one_row`, `Two_workers_never_send_the_same_message_twice` | — |
| **Lost updates** | Yes (admin edit) | Optimistic concurrency on `rowversion` | `Edit_uses_optimistic_concurrency` | — |

## Injection classes that do not apply

| Threat | Why not | Guard to keep it that way |
|---|---|---|
| **Prototype pollution** | The browser JS never merges untrusted objects; `JSON.parse` only reads values the same script wrote to `sessionStorage` | Keep `Object.assign`/deep-merge of untrusted input out of the scripts in `wwwroot/js` |
| **SSTI** | Razor views are compiled at build time; user input is only ever data, never a template | Never pass user input to a template engine at runtime |
| **XXE** | No XML is accepted from users. The only XML is the Data Protection key ring, written by the app itself; .NET's `XmlReader` prohibits DTDs by default | — |
| **WebSocket hijacking** | No WebSockets or SignalR | If added: check `Origin`, authenticate the handshake, validate each message, rate-limit messages |
| **File upload / malware / path traversal** | No uploads | If added: object storage + signed URLs (see `ARCHITECTURE.md`) |

## Secrets and information leakage

| Item | Status |
|---|---|
| Exception details in responses | Never; generic error page with a trace id only. Proof: `Errors_never_leak_exception_details` |
| PII in logs | E-mails masked (`s***@example.com`), error messages scrubbed before logging or storing. Proof: `Pii_is_masked_in_logs`, `Transient_failure_is_retried_then_delivered_once_with_pii_scrubbed_errors` |
| Metrics | Bearer token, fixed-time compare. Proof: `Metrics_require_the_bearer_token` |
| Secrets in code | None in the working tree; CI runs `gitleaks` on every push |
| **Data Protection keys at rest** | Stored in SQL (`DataProtectionKeys`) so every instance shares them. They are **not encrypted at rest** (startup logs "No XML encryptor configured"). Anyone with read access to the database could forge admin cookies. Fix for production: `ProtectKeysWithCertificate(...)` or a cloud KMS (Azure Key Vault / AWS KMS), and restrict who can read that table |

## Rate limits

An IPv6 client counts by its /64 network, so one subscriber cannot use a fresh address per request.

| Policy | Limit (per IP, per instance) | Answer when exceeded |
|---|---|---|
| General | 300 requests/min | `429` + `Retry-After` + localised page |
| Survey submit | 10/hour | same |
| Sign-in, 2FA codes, and forms that check a password while signed in | 10 per 15 min | same |
| Sign-up, confirmation, reset, reports | 10/hour | same |
| Answers to member surveys | 60/hour | same |

Counters live in each instance's memory. With N instances behind the LB an IP can get up to N× the limit. That is acceptable for 2–3 instances. For more, move the limits to the edge (Cloudflare/Front Door/AWS WAF rate rules) or to a shared store. University networks put many people behind one NAT IP; if that bites, raise `RateLimiting:SubmitPerHour` (config only).

## Member accounts and the survey platform

| Threat | Fix | Proving test |
|---|---|---|
| Account enumeration through sign-up, reset or login | Sign-up and reset always answer the same way; a taken address gets an "account exists" e-mail instead of an error; unknown e-mails cost the same PBKDF2 work; "please verify" is shown only after the password was proven | `Registering_a_taken_address_reveals_nothing_and_creates_no_account`, `Unverified_accounts_cannot_sign_in` |
| Stolen or replayed e-mail links | 32-byte random tokens; only the SHA-256 is stored; single use (`UPDATE … WHERE UsedAt IS NULL`); verify 24 h, reset 1 h; the link inside the outbox row is encrypted with Data Protection; opening a link only shows a button, the POST consumes it (mail scanners can't burn it) | `Verification_link_signs_in_once_and_cannot_be_replayed` |
| Session survives a password reset | Reset rotates the security stamp, which is checked on every request | `Password_reset_rotates_the_stamp_and_signs_out_other_sessions` |
| Member reaches admin pages or the reverse | One cookie, a `kind` claim, separate `Admin`/`Member` policies on whole folders; the admin cookie is short-lived | `Members_and_admins_stay_in_their_own_areas` |
| IDOR: opening another member's survey, results or export | Every owner query filters on `OwnerID`; other people's surveys answer 404, not 403 | `Another_members_survey_is_invisible` |
| Quota bypass with parallel requests | Account row locked (`UPDLOCK`) before counting, in one transaction | `Survey_quota_holds_under_a_burst_of_parallel_creates` (20 parallel → 4) |
| Over-collection past a response cap, double submits | Guarded `UPDATE … SET ResponseCount + 1 WHERE …` in the insert transaction; unique submission token | `Response_cap_holds_under_parallel_submissions`, `Double_submit_is_recorded_once` |
| Tampered answers (unknown options, skipped branches, oversize text) | The server re-parses everything against the published version, recomputes the branch path, drops answers to skipped sections, enforces lengths | `FormsRulesTests`, `Branching_skips_sections_and_their_stale_answers` |
| Stored XSS through survey or answer text | Razor encoding everywhere; builder data is a JSON island with `<` escaped; piping encodes before inserting; strict CSP blocks inline script anyway | `Survey_text_is_escaped_everywhere_it_is_shown` |
| CSRF on the builder's JSON API | Antiforgery token required in `X-CSRF-TOKEN`; optimistic concurrency on a row version | `Draft_saves_need_csrf_and_the_current_revision` |
| Leaking free-text answers through public results | Live wall never shows raw text; public visitors don't get the word cloud either; results are private unless the owner opts in | `Publishing_a_new_version_keeps_earlier_answers` |
| Phishing or abusive surveys | Report link on every survey (rate limited); moderators can suspend a survey or disable an account, which signs it out everywhere; moderators never see answers | `Reports_reach_the_moderator_who_can_suspend_the_survey` |
| Sign-up spam | Honeypot field, `account` rate limit (10/hour/IP), unverified accounts deleted after 7 days, registration kill switch | — |

Residual: a determined spammer with many IPs can still create unverified accounts (they expire); the built-in Turnstile check on sign-up stops most of it once its keys are set.

## Pre-launch attacker review (2026-12-21)

A second pass, done as an attacker would, before the MonsterASP launch.

| Attack | Finding | Fix | Proof | Residual risk |
|---|---|---|---|---|
| **Bidi / invisible characters in survey texts** (`Invoice\u202Efdp.exe`) | Names and answers were cleaned, survey titles and option labels were not | Every builder text loses control, format (except ZWNJ/ZWJ) and private-use characters when saved | `Saved_survey_texts_lose_bidi_overrides`, `Invisible_characters_are_removed` | Visually similar letters from one script stay possible; reports and moderation handle impersonation |
| **Password-reset poisoning** via `Host` / `X-Forwarded-Host` | Not exploitable | Stored links carry no host; `Survey:PublicBaseUrl` is prepended at send time | `Reset_link_ignores_a_forged_host_header` | — |
| **Truncation collisions** on member e-mail | Not exploitable | Over-long addresses are refused (422), never cut to the column size | `Overlong_email_is_refused_not_truncated` | — |
| **Server file disclosure** (`appsettings.Production.json`, `web.config`, `.git`) | Not exploitable | Only `wwwroot` is served | `Server_files_are_not_served` | The host's own IIS handlers; production keeps secrets only in that one settings file |
| **Secrets in error pages** | Not exploitable | Production error page is generic; exception text goes to the log only | `Errors_show_no_stack_trace_or_secret` | — |
| **Large bodies under IIS** | Kestrel's 64 KB body limit does not apply under IIS in-process hosting (IIS allows 30 MB) | The same 64 KB limit is set per request through `IHttpMaxRequestBodySizeFeature`, whatever the server | Code in `Startup/Pipeline.cs` | — |
| **Template injection** through `{{q:key}}` piping | Not exploitable | Text is HTML-encoded first; only `{{q:[a-z0-9_]{1,16}}}` becomes an inert placeholder | `Piped_text_is_encoded_before_placeholders_are_added` | — |
| **Prototype pollution, XXE, WebSockets, RLS bypass** | Do not apply | No JSON merge into JS objects from users, no XML input, no WebSockets, no BaaS row-level security (ownership is checked in every SQL statement and tested as IDOR) | IDOR tests in `PlatformTests` | — |

## Residual risks, by priority

1. **Data Protection keys unencrypted at rest** (high impact if the DB is read): add certificate/KMS key encryption before production.
2. **`sa` in the compose file**: use a least-privilege SQL login in production.
3. **No edge WAF/DDoS layer by default**: put the site behind a CDN/WAF; also gives global rate limits.
4. **Per-instance rate limits**: fine at 2–3 instances; revisit when scaling further.
5. **Admin lockout can be triggered by an attacker** (availability, not confidentiality): 2FA + CLI unlock + alert.
6. **Single admin role**: no fine-grained permissions (acceptable for this product).
