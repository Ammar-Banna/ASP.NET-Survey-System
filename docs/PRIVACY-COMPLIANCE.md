# Privacy and compliance review

> **Not legal advice.** This is an engineering review that maps common legal requirements onto what the code does. The owner's and users' countries were not specified. It therefore covers the regimes most likely to apply to an Arabic/English survey: **Saudi Arabia's PDPL**, the **EU/UK GDPR** (if EU/UK residents can answer), and the **US COPPA / CAN-SPAM** rules. Have a qualified lawyer in the operating country confirm before a public launch.

## What data the product handles

| Data | Why | Where | Kept |
|---|---|---|---|
| E-mail | One confirmation message; one response per person | `SurveyResponses.Email` (+ normalised copy) | 24 months, then deleted automatically |
| Full name, age range, gender, country, skills | The survey itself (aggregate statistics) | `SurveyResponses`, `ResponseSkills` | 24 months |
| Consent version + time, UI language | Proof of consent; reply in the right language | `SurveyResponses` | 24 months |
| Outgoing e-mail copy | Delivery and retries | `OutboxMessages` | 14 days after sending |
| Admin actions (edit, delete, export) | Accountability | `AuditEvents` (masked e-mails) | 12 months |
| Member account: e-mail, display name, password hash, language, terms version + time | Signing in; proof of which terms were accepted | `Accounts` | Until the member deletes the account; unverified accounts after 7 days |
| Questions and answers of member-built surveys | The member's survey (the member is the controller, we are the processor) | `Surveys`, `FormResponses` | Until the member deletes the survey (then a 7-day trash) or the account; no automatic expiry (D-28) |
| IP address | Rate limiting only | Memory, minutes; **never stored** | — |

Logs never contain e-mails or names (masked/scrubbed, tested). There are no analytics, trackers, ads, session replay, third-party scripts or third-party fonts.

---

## Topic by topic

| Topic | Status | Fixed in code | Needs a business / legal decision |
|---|---|---|---|
| **Children, age gate, parental consent (COPPA, PDPL, GDPR Art. 8)** | ✅ Handled conservatively | The survey is 18+. Choosing "Under 18" shows a kind message and **stores nothing**: no row, no e-mail (test `Under_18_is_not_stored_at_all`). So COPPA's under-13 verifiable-consent duty never triggers, and no parental-consent flow is needed | If the survey must include minors (e.g. a school study), it needs a parental-consent design and probably ethics approval. That is a product decision, not a toggle |
| **Leaking visitor data to third parties** | ✅ None | Fonts (Inter, IBM Plex Sans Arabic), icons and scripts are **self-hosted**; strict CSP (`default-src 'self'`) makes third-party loads fail even if someone adds one by mistake; no CDN-hosted libraries | If a CDN/WAF is put in front, it processes IPs as a processor: list it in the privacy notice and sign its DPA |
| **Analytics and session replay** | ✅ Not used | Nothing is recorded by default; no hidden tracking | If analytics are added later: cookieless/self-hosted (Plausible/Umami), opt-in consent where required, **mask all form inputs** in any replay tool, document it in the notice |
| **E-mail** | ✅ Transactional only | One confirmation per response; it says why it was received, that no further mail will follow, how to delete the response, and includes the sender's identity + **postal address** (`Email:SenderPostalAddress`); deterministic `Message-ID`; daily cap | No marketing e-mail exists. If added: separate, unticked opt-in; working one-click unsubscribe (`List-Unsubscribe` + `List-Unsubscribe-Post`); honour within 10 days (CAN-SPAM) or immediately; keep consent records. **Fill in the real postal address** |
| **Marketing SMS** | ✅ Not applicable | No phone numbers are collected | Never send marketing SMS without explicit, recorded consent |
| **Subscriptions / payments** | ✅ Not applicable | No payments | If added: total price, renewal terms and how to cancel shown next to the subscribe button; cancellation as easy as sign-up |
| **User uploads, copyright, DMCA** | ✅ Not applicable | No uploads | If added: copyright/takedown policy, report button, and (US) register a DMCA agent with the Copyright Office |
| **Cookies** | ✅ Strictly necessary only | Antiforgery (`SameSite=Strict`), language choice, sign-in, one-answer-per-browser (`SameSite=Lax`). All `HttpOnly`/`Secure` in production. Listed on `/Privacy` | Strictly necessary cookies normally need no consent banner (ePrivacy Art. 5(3) exemption; PDPL has no cookie-banner rule). Confirm with counsel |
| **Transparency (notice)** | ✅ Plain-language notice at `/Privacy` in both languages, linked from the form | What, why, legal basis, retention, rights, cookies, third parties, children, contact | **Name the controller** (person/organisation) and a contact address on the notice; it currently points to "the survey owner shown in the e-mail" |
| **Consent and lawful basis** | ✅ | Explicit, unticked consent checkbox, required; consent **version and timestamp** stored per response (`Survey:ConsentVersion`) | Confirm consent is the right basis (likely yes for a voluntary survey). Bump `ConsentVersion` whenever the notice changes materially |
| **Sensitive data** | ✅ Minimised | Gender always offers "Prefer not to say"; no religion, health, ethnicity, ID numbers | If any sensitive field is added, PDPL/GDPR require extra safeguards and often explicit consent |
| **Data subject rights** (access, correction, deletion, withdrawal) | ⚠️ Manual | Admins can find (tolerant search), edit, delete (audited) and export a response; the confirmation e-mail explains how to ask | Commit to a response time (notice says 30 days; PDPL and GDPR allow 30 days / 1 month). A self-service "delete my response" link (signed, expiring) is a possible future feature |
| **Retention / storage limitation** | ✅ Enforced by code | Skills survey: automatic deletion after 24 months. Member surveys: kept until their owner deletes them (D-28); outbox copies after 14 days; audit after 12 months; tested (`Expired_responses_and_old_outbox_rows_are_purged`) | Confirm 24 months fits the skills survey's purpose, and that owner-controlled retention is acceptable for member surveys |
| **Security of processing** | ✅ | See `SECURITY.md`: encryption in transit, hashed admin passwords, 2FA, audit log, least privilege, backups | Encrypt Data Protection keys at rest; use a least-privilege DB login (both listed as residual risks) |
| **Cross-border transfer** (PDPL Art. 29, GDPR Ch. V) | ⚠️ Depends on hosting | Region is a deployment setting | **Choose the hosting region deliberately.** For Saudi users, hosting in-Kingdom (or a provider with an approved transfer mechanism) avoids PDPL transfer restrictions; for EU users, an EU region or SCCs |
| **Processors** (hosting, e-mail provider, CDN) | ⚠️ Business | Listed on `/Privacy`: MonsterASP.NET (hosting and database), Brevo (e-mail), Cloudflare Turnstile (sign-up page only, when its keys are set) | Accept each provider's DPA in its dashboard |
| **Open sign-up: age, terms, creator responsibility** | ✅ | Members must tick "I am 13 or older and accept the terms"; the accepted `Platform:TermsVersion` and time are stored (tests in `PlatformTermsTests`). `/Terms` makes creators responsible for their respondents' data and bans collecting passwords, payment or ID numbers, and sensitive or children's data without a lawful basis. `/Privacy` has sections for creators and for respondents | The terms are a template: have them reviewed. When they change materially, bump `Platform:TermsVersion` (a re-acceptance prompt is not built yet) |
| **Breach response** | ⚠️ Business | Audit log + structured logs with trace ids support investigation | Write a 72-hour breach procedure (PDPL and GDPR both require timely notification to the regulator; SDAIA in Saudi Arabia) |
| **Accessibility law** | ✅ | WCAG 2.2 AA checked automatically (axe) on every page in both languages and on mobile; keyboard and screen-reader friendly | Some jurisdictions require an accessibility statement; easy to add |

---

## Summary for the owner

**Already done in code**
- Minors' data is never stored.
- No third-party trackers, fonts or scripts.
- Consent is recorded with its version.
- Retention is automatic.
- The only e-mail is a one-time transactional message with sender details.
- Cookies are strictly necessary.
- Logs carry no PII.
- Accessibility is tested.

**Needs a decision or a lawyer**
- Who the data controller is, and the contact address on the privacy notice.
- The sender's postal address for e-mails.
- The hosting region and cross-border transfers.
- DPAs with the hosting, e-mail and CDN providers.
- A breach-notification procedure.
- Confirmation that consent is the right legal basis and 24 months the right retention period.
