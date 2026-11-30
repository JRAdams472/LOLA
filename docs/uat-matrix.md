# LOLA UAT Matrix — M14 Phase 3 + M20 Phase 3 extension

Every acceptance bullet on every milestone ticket (M0–M14, MPE-64…78)
was re-verified **live** on the dev compose stack on 2026-11-19; the M20
extension below re-verifies M15–M19 live on 2026-11-30. Each row: the
bullet, the check that ran, the result, and where the evidence lives.

Legend — ✅ verified live this sweep · 🧪 verified by green test/e2e (named)
· 🔗 verified by recent drill/phase proof (linked) · ⚠️ verified live with a
tracked finding

**Environment:** `lola-api` :8200 healthy (`db:up`, `bao:unsealed`), web :3200,
portal :3300, OpenBao :8300, Seq :5441, Jaeger :17686, MinIO :9200, ClamAV
:3310 — plus live MPEx/Zara/ISPPr sibling stacks.

**Heavyweight re-runs (once, this sweep):**

| Suite | Result |
|---|---|
| `dotnet test -c Release` + XPlat coverage | **416/416**, coverage **89.7%** overall — Api 81.3, Application 92.9, ControlPlane 97.2, DataPlane 88.5, Domain 97.2, Infrastructure 87.6; floor 80%/area green |
| web `npx jest` | **79/79** |
| portal `npx jest` | **45/45** |
| web e2e `marquee` + `vendor-marquee` | **5/5** |
| portal e2e `marquee` + `vendor-denial` + `session` | **4/4** |
| `dotnet format --verify-no-changes` | clean |
| gitleaks 124 commits | **no leaks** |

Scratch tenant **`uat`** was provisioned, exercised end-to-end, then
crypto-shredded as part of this sweep (transcripts on MPE-235).

---

# M20 Phase 3 extension — M15–M19 (MPE-349)

Every acceptance bullet on the M15–M19 milestone tickets (MPE-243…247)
and every phase subticket (MPE-249…268) — 89 acceptance/evidence rows in the
extension below — re-verified against the current compose stack on 2026-11-30.
Scratch tenant **`uat22`** was provisioned,
seeded, mutated, partner-scoped, document-classified, validation-feedback
exercised, and inspected directly in the tenant/control-plane databases.

**M20 evidence keys used below:**

| Key | Evidence |
|---|---|
| `L-seed` | `uat22` live seed transcript — application patched twice/submitted; manual conditions opened/closed/waived; signed validation feedback + replay; W2 uploaded/classified clean; broker invited/accepted/linked; preapproval letter completed; initial tasks `condition_blocking`, `trid_deadline`, `validation_exception`; event chain 61/61 clean and audit chain 15/15 clean |
| `L-sweep` | `uat22` live sweep transcript — 40 scripted REST/GraphQL checks over mutations, condition lifecycle/guards, failed-PATCH atomicity, queue claim/complete, signed/forged/unsigned/replay/oversize validation feedback, W2/expired-doc classification, distance-check, partner isolation deny matrix, own-uploads-only, letter generation/download, borrower stripped projection, deny-after-unlink, final chains clean |
| `L-supp` | supplemental live transcript correcting three sweep-script assertion artifacts — unique W2 bytes auto-closed the linked `doc_required`; officer masked read contains three `•••` markers while partner projection omits SSN entirely; partner `preapproval_requested` loan-event actor readback is `partner:<userid>` |
| `L-validation` | validation supplemental transcript — signed MPEx `cleared` auto-closed its linked condition (`action=condition_closed`); signed ISPPr `exception` opened a condition and produced `validation_exception` queue work |
| `L-stub` | live classifier env-swap transcript — API recreated with `DOC_CLASSIFIER=stub`, upload classified through the stub seam, then API restored to `rule` |
| `UI-queue` | live officer-console Queue browser transcript/screenshot — highest-priority row first and do-next navigation to the application workspace |
| `UI-borrower-docs` | live borrower-portal documents/conditions browser transcript/screenshot — open-condition copy visible, no extracted values/internal detail |
| `DB-scan` | direct SQLCipher row inspection of copied `uat22` tenant/control-plane DBs — 86 loan_events, 57 audit events, 13 conditions, 2 vendor_feedback rows, 5 classified vault docs, 5/5 `classification_json` values `vault:`-prefixed, zero plaintext marker hits in loan events/classifications, 11 control-plane tasks with zero PII marker hits, partner link soft-revoked |
| `T:<name>` | named test(s) green in this sweep's full Release .NET suite |
| `E:<spec>` | named Playwright spec green against the live compose stack this sweep |
| `LOG` | extended observability audit — Seq 2,000-event sample, 113,907 docker-log lines, 2,040 Jaeger spans across mutation/condition/task/validation/classification/partner routes: zero seeded-PII markers, zero dashed SSN shapes, zero bare 9-digit shapes except Wolverine's own node-id line, zero concrete app/user ids in span operation names |
| `V` | `node tools/verify.mjs` green this sweep (ADRs, format, Release build/test, both clients lint/typecheck/test/build) |
| `LIN` | Linear live readback during this sweep — gate comment present / parent Done |

`data/…` artifact names below are the gitignored local evidence files from the sweep; they are not committed. The operative excerpts and acceptance-mapped output are posted on MPE-349/MPE-354 so the matrix rows remain tied to durable ticket evidence.

---

## M0 — Workspace & tooling (MPE-64)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Repo `JRAdams472/LOLA` private, pushed, CI green | `gh repo view` + `gh run list` | ⚠️ pushed + CI green, but visibility is **public** — see Finding F1 | `gh run list`: PR #108 run green |
| `docker compose config` valid; infra healthy alongside ISPPr | `docker compose config -q`; `docker ps` | ✅ valid; lola + isppr + mpex + zara all Up | compose check; `docker ps` |
| All milestone tickets exist under MPE-63; megaplan attached | `list_issues parentId=MPE-63`; `get_issue MPE-63` | ✅ 15 milestone tickets; "LOLA Megaplan (MPE-63)" attachment present | Linear |

## M1 — Solution scaffold (MPE-65)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| api healthy on :8200, spans in Jaeger, logs in Seq | `GET /healthz` + `/api/health`; Jaeger `/api/v3/services`; Seq `/api/events` | ✅ `db:up, bao:unsealed`; `lola` service w/ 30-trace sample; 2000 Seq events | curl + Seq/Jaeger API |
| format/build/test green locally + CI | `dotnet format`, Release suite, PR #108 CI | ✅ clean; 416/416; CI 5/5 | this sweep + actions run |

## M2 — OpenBao & encryption (MPE-66)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Round-trip encrypt/decrypt per tenant | `FieldCipherTests` in suite | 🧪 green (Infrastructure 83/83) | test run |
| Rotation rewraps ciphertext | `FieldCipherTests` rotation cases | 🧪 green | test run |
| Destroyed key → unrecoverable | uat erase → `tenant-uat*` transit keys absent; restore 400 | ✅ live on scratch tenant | Linear transcript |
| Blind index: SSN lookup returns row while stored SSN is ciphertext | `PATCH` synthetic ssn `000123456` on uat → `GET /search?field=ssn` → hit; raw `uat.db` bytes scanned | ✅ `applicationIds:[app-…]`; file has no SQLite header, zero plaintext probes | curl transcript |
| No secrets in repo | gitleaks full-history scan | ✅ no leaks, 124 commits | gitleaks run |

## M3 — Control plane, identity, provisioning (MPE-67)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| OIDC login flows for both audiences; client-credentials | officer auth-code+PKCE login (authorize→login→code→token); `lola-ops`, `lola-svc` mints; portal invite login via e2e setup | ✅ all three flows mint valid tokens | `/connect/token` + seeder login() |
| Provisioning creates isolated tenant end-to-end | `POST /api/admin/tenants {tenantId:"uat"}` → 8 steps (registry→vault-bucket), svc client issued | ✅ live | Linear transcript |
| Role→visibility enforced in responses | svc `GET /applications/{id}` → `ssn:"•••3456"`, names `•••`, income masked | ✅ masked-by-default | curl transcript |
| Tenant A cannot reach tenant B data | svc-uat token → `GET /api/tenants/demo/applications` | ✅ **403** "request tenant does not match the resolved tenant"; `TenantAccessTests`/`TenantRepositoryIsolationTests` green | curl + tests |

## M4 — Tenant data plane (MPE-68)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Migrations roll across N tenant files w/ status tracking | `tenant_migrations` control-plane rows for uat | ✅ 13 rows, all `applied`, per-tenant | sqlite dump |
| Restored backup opens only with correct key | M14 P2 drill (backup→mutate→restore→mutation gone, sha256 manifest verified) + `BackupEndpointTests` | 🔗 live-proven on `drill` | MPE-234 comment |
| `secure_delete` — no plaintext recoverable | uat.db byte scan: no SQLite magic, no field plaintext | ✅ file fully opaque | byte-scan transcript |
| Cross-tenant impossible | svc-uat→demo 403 + isolation tests | ✅ | above |

## M5 — MISMO domain, intake API (MPE-69)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Full lifecycle incl. operator correction | uat: PATCH→submit→422 field errors→PATCH fix→submit→v4 | ✅ structured `path/code/message` errors | curl transcript |
| MISMO XML round-trip; ULDD structurally valid | `export-mismo`→200 MISMO 3.4; `import-mismo`→200 `app-cf68011d`, 10 fields; `export-uldd`→200 | ✅ live round-trip | curl transcript |
| PII ciphertext at rest; blind-index search | uat.db opaque; `search?field=ssn|first_name|phone|email` live | ✅ ssn hit on uat; `first_name=Ada`→5+ hits on demo; invalid field→400 | transcripts |
| Immutable submitted snapshot; TRID clock | PATCH submitted app→**400 "only drafts can be patched"**; `tridClockStart`/`tridDeadlineUtc` set when 6 triggers complete | ✅ live | transcripts |

## M6 — Audit, masking, data-map, retention (MPE-70)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Audit chain verifies; tamper detection | `GET /api/tenants/demo/applications/audit/verify` | ✅ `{ok:true, eventCount:938, firstBrokenSeq:null}`; hash-chained events incl. `prev_hash` | curl + control.db dump |
| Data-map enumerates every PII field | `docs/pii-data-map.json` present; `PiiDataMapTests` green | 🧪 | repo + tests |
| Masking per role; authorized reveal audited | masked GET→`•••3456`; `POST /reveal {reason:"uat verify"}`→plaintext + `reveal` audit event w/ actor+reason+classes | ✅ live | transcript |
| Erasure post-retention irrecoverable | uat: erase→409 in-window; force w/o reason→400; force+reason→200; file+backups gone, transit keys destroyed, `svc-uat`→`invalid_client`, restore→fail; spine `retention_override`→`isppr_key_revoked`→`vault_purged`→`tenant_erased` | ✅ live | transcript |

## M7 — Pricing adapter & MPEx (MPE-71)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Eval round-trip vs live MPEx | `POST …/price`→202→`done`: CONV30 @ 6.25 eligible | ✅ live sibling | transcript |
| PII firewall CI test | `PricingFirewallTests` + `VendorFirewallTests` green | 🧪 | suite |
| Lock persists + freezes; retries idempotent | `POST …/lock`→200 `lockId`, `expiresUtc`; lock tests green | ✅ + 🧪 | transcript + suite |
| Adapter swap = one interface | `AltStubPricingAdapter` + stub tests green | 🧪 | repo + suite |

## M8 — Fee engine adapter (MPE-75)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Fee request → LE cost-block sections | `POST …/fees`→202→`done`: sections A(1245) B(710) C(1550) E(485) F G H | ✅ live Zara | transcript |
| Override persists, audits, survives recalc | `FeeMarqueeTests`/`FeeRepositoryTests` override legs green | 🧪 | suite |
| Adapter swap = one interface | `IFeeService` + stub/provider pair | 🧪 | suite |

## M9 — Document adapter & ISPPr (MPE-72)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Package retrievable only via ≤15-min presigned URL | `GET …/documents/{docId}/download`→302 → `X-Amz-Expires=900` | ✅ exactly 900s | header transcript |
| Registry lists packages w/ timestamps + download; delivery audited | `GET …/documents` → `doc-a9d0…`, `le-package`, completed w/ createdUtc+completedUtc; audit `doc` events | ✅ | transcript |
| Adapter swap = one interface | `AltStubDocumentService` tests green | 🧪 | suite |

## M10 — Borrower document vault (MPE-73)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| EICAR quarantined, never reaches clean bucket | `VaultLiveTests`/`VaultMarqueeTests` EICAR legs green in suite | 🧪 | suite |
| Uploads never unencrypted; presigned expiry | `.txt`→**415** allowlist; `.pdf`→202 `quarantined`→`clean`; objects encrypted in MinIO; presigned GET ≤15m | ✅ live upload on demo | transcript |
| Doc list + download; classification recorded | `GET …/uploads` → `uat-paystub.pdf`, `paystub`, `clean` | ✅ | transcript |

## M11 — Officer console (MPE-74)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Three views functional vs live API; TRID countdown | web e2e `marquee` (pipeline→workspace→closing) green; `tridClockStart`/`tridDeadlineUtc` in API responses | ✅ | playwright + curl |
| Search by SSN/phone/email/name/address | blind fields `ssn,phone,email,first_name,last_name,street` live; `first_name=Ada`→hits; invalid field→400 | ✅ | transcripts |
| Masked default; reveal authorized + audited | masked GET + `POST /reveal` + audit event (above) | ✅ | transcript |
| Playwright proof | `marquee.spec.ts` 1/1 | ✅ | run |

## M12 — Borrower portal (MPE-76)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Intake end-to-end from invite link | portal `marquee.spec.ts`: invite→apply→submit→package→documents→download | ✅ 3/3 | playwright |
| Uploads → vault; disclosures downloadable; session expiry | uploads covered via marquee; `session.spec.ts` on idle-short :3301 instance → idle session rejected server-side | ✅ | playwright |
| No officer fields/internal status in borrower payloads | `vendor-denial.spec.ts` — vendor order invisible to borrower | ✅ | playwright |

## M13 — Vendor adapter seam (MPE-77)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Stub order completes full lifecycle | uat `POST …/vendor-orders {kind:credit}`→202→`completed` `stub-credit-f1b1…` summary "score 744 · 3 bureaus" | ✅ live | transcript |
| Webhook + poll channels | web `vendor-marquee` 4/4 poll+push; signed replay idempotent, forged→401, unknown→404 | ✅ | playwright |
| Adding a vendor = one interface; creds never in config/DB/repo | `AltStubVendorAdapter`; creds under `lola-kv/vendors/*` only | ✅ + 🧪 | KV listing + suite |

## M14 — Hardening, UAT, close-out (MPE-78)

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Threat model + runbooks committed; drills w/ proof | `docs/threat-model.md`, `docs/openbao-runbook.md`, `docs/data-plane-runbook.md` on main; 4 drill transcripts on MPE-234 | ✅ merged via PR #104/#108 | repo + Linear |
| All milestone bullets verified during UAT | **this matrix** | ✅ | — |
| Close-out tickets in correct projects | MPE-238 filed (rate-limit finding); remaining close-out tickets are P5 scope | ⏳ pending P5 | Linear |

---

## Observability sanity (M14 scope)

| Check | Result |
|---|---|
| Seq queryable, 2000-event sample | ✅ events flowing, all `Information` |
| Jaeger `lola` service, 30-trace sample | ✅ route templates only (`{id}`, `{appId}`) — no values in span names |
| **PII-in-logs audit (broadened)** | ✅ **clean** — Seq sample + `docker logs` (45,916 lines) + span attrs scanned for `\d{3}-\d{2}-\d{4}`, `\d{9}`, seed SSNs, synthetic names, DOB/account shapes → **0 hits** (one 9-digit hit was Wolverine's own node-id) |

## Findings

| # | Severity | Finding | Disposition |
|---|---|---|---|
| F1 | medium | Repo `JRAdams472/LOLA` is **public** — M0 bullet requires private | escalate to user (repo visibility is an org decision); tracked on MPE-235 |
| F2 | low | Global rate limiter also 429s `/healthz` + `/account/login` under burst → probe flapping | **MPE-238** filed |
| F3 | info | Local Debug-config coverage under-reports (Api 78.8%) vs CI Release (81.3%) — instrumentation line-map noise, not a real drop | documented; no action (gate uses Release) |

---

## M20 — M15 mutation event log + conditions domain

### Milestone parent — MPE-243

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Draft PATCH writes `loan_events` rows with hashed before/after for PII fields, plaintext for non-PII — verifiable in tenant DB | `uat22` draft patched twice before submit; event rows read back; tenant DB inspected for plaintext markers | ✅ | `L-seed`; `DB-scan` (86 loan_events, 0 plaintext marker hits); `T:LoanEventWriterTests.Pii_and_plain_paths_encode_differently` |
| Events are hash-chained and a verify endpoint passes | `GET /api/tenants/uat22/events/verify` before/after the sweep | ✅ | `L-seed` initial 61/61 clean; `L-sweep` final 82/82 clean |
| Conditions CRUD with state guards; waive requires reason + audit event | live open → waive-without-reason 400 → close → reopen → waive → terminal reopen 400; audit readback | ✅ | `L-sweep` condition lifecycle + audit readback; `T:ConditionEndpointTests.Lifecycle_open_close_waive_reopen_guards` |
| Submitted-snapshot immutability untouched — events never rewrite a snapshot | PATCH on submitted `uat22` app rejected and event count unchanged (77→77) | ✅ | `L-sweep` failed-PATCH atomicity check; `T:ApplicationLifecycleTests` |

### MPE-249 — Phase 1: schema + domain + writer port

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Migration applies cleanly on a fresh tenant file; both tables present with indexes | `uat22` provisioned fresh; tenant-copy row inspection found populated `loan_events`, `conditions`; migration tests green | ✅ + 🧪 | `DB-scan`; `T:MigrationRunnerTests`, `T:LoanEventLogTests` |
| `LoanEvent` hashes via blind-index HMAC for PII fields — domain test proves it | hash-canonicalization suite | 🧪 | `T:EventChainTests.Pii_field_values_are_hmac_tokens`, `T:EventChainTests.Hash_covers_mutation_fields` |
| `EventChain.FirstBroken` detects a tampered row | tamper cases green; endpoint behavior proven in API tests | 🧪 | `T:EventChainTests.Tampered_row_reports_its_seq`, `T:ConditionEndpointTests.Chain_verify_reports_first_broken_seq` |

### MPE-250 — Phase 2: event emission on mutation paths

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| PATCH on a PII field → HMAC'd before/after; non-PII field → plaintext — verifiable in DB | live PATCHes emitted `field_change`; tenant-copy scan found no synthetic PII plaintext in event values | ✅ + 🧪 | `L-seed`; `DB-scan`; `T:LoanEventWriterTests.Pii_and_plain_paths_encode_differently` |
| Failed PATCH → no event row (same-tx proof) | live PATCH of submitted app rejected; event count unchanged | ✅ | `L-sweep` 77→77; `T:LoanEventWriterTests` rollback/atomicity cases |
| Fee override + transition + reveal each emit their event kind | live transition/reveal/override behavior covered by suite; submitted app lifecycle exercised on compose | 🧪 + ✅ | `T:LoanEventWriterTests.Pipeline_advance_emits_transition`, `T:LoanEventWriterTests.Reveal_emits_one_event_per_pii_class`, `T:FeeMarqueeTests`; `L-seed` lifecycle |
| Zero plaintext PII in `loan_events` (scan test) | direct DB scan + test scan | ✅ + 🧪 | `DB-scan` zero marker hits; `T:EventChainTests`, `T:LoanEventWriterTests` |

### MPE-251 — Phase 3: conditions lifecycle + read surface

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Create/close/waive/reopen all work with correct guards + audit events | live lifecycle on a fresh manual condition | ✅ | `L-sweep`; `T:ConditionEndpointTests.Lifecycle_open_close_waive_reopen_guards` |
| Event list returns emission rows; verify endpoint reports clean/tampered correctly | staff `GET …/events` returned 73 then 82 rows; verify clean before/after | ✅ + 🧪 | `L-sweep`; `T:ConditionEndpointTests.Event_list_and_chain_verify`, `T:Chain_verify_reports_first_broken_seq` |
| Borrower view returns own conditions with internal fields stripped | live borrower invite/accept/own draft; officer-added condition visible without `detail/openedBy/closeReason` | ✅ | `L-sweep` borrower stripped projection; `T:ConditionEndpointTests.Borrower_view_strips_internal_fields` |
| GraphQL fields return for staff, null/denied for borrower | staff GraphQL returned conditions/events; borrower `tasks/nextTask` null and REST staff surfaces 403 | ✅ | `L-sweep` GraphQL/deny checks; `T:ConditionEndpointTests.Graphql_conditions_and_events_are_staff_only` |

### MPE-252 — Phase 4: marquee e2e + gate + close-out

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Live e2e proves every M15 acceptance bullet on MPE-243 | composed live walk: patch/events, conditions, chain verify, immutable submitted app | ✅ | `L-seed` + `L-sweep` rows above |
| Gate comment posted; no criticals open | Linear hardening-gate readback | 🔗 | `LIN` — M15 gate/proof on MPE-243 |
| MPE-243 → Done | Linear status readback | 🔗 | `LIN` — MPE-243 Done |

---

## M20 — M16 task engine + Next-Best-Task queue

### Milestone parent — MPE-244

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Open blocking condition produces a queue task visible to staff with matching skill tags | seeded open blocking manual condition produced `condition_blocking`; task row carried `processing` skill | ✅ | `L-seed` task kinds/titles; `T:TaskEndpointTests.Open_blocking_condition_surfaces_in_queue` |
| Claim/complete transitions are audited; completed tasks leave the queue | live claim → complete on the validation-exception task; task absent from queue readback | ✅ | `L-sweep`; `T:TaskEndpointTests.Claim_complete_arc_is_audited_and_leaves_queue` |
| Officer UI shows the single highest-priority task first; “do next” navigates to the work item | officer Queue page opened against `uat22`; top card/list order and navigation exercised | ✅ | `UI-queue`; `E:web queue surface` |
| Zero PII in control-plane `tasks` — verified by row inspection + PII-scan test | direct control-plane row inspection: 11 rows, generated titles only, zero synthetic-PII marker hits | ✅ + 🧪 | `DB-scan`; `T:TaskFirewallTests.Task_types_carry_no_pii_members` |

### MPE-253 — Phase 1: tasks schema + domain + port

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| `tasks` table exists with all columns + indexes | live control-plane query returned schema-shaped rows for `uat22` | ✅ + 🧪 | `DB-scan` column list; `T:MigrationTests`, `T:TaskQueueTests` |
| PII-scan test green — no PII path can be written | reflection/schema scan plus direct row inspection | 🧪 + ✅ | `T:TaskFirewallTests.Task_types_carry_no_pii_members`; `DB-scan` zero hits |

### MPE-254 — Phase 2: task evaluator

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Open blocking condition produces a queue task visible to matching skill tags | live seeded/created blocking conditions converged into `condition_blocking` rows | ✅ | `L-seed`; `L-sweep`; `T:TaskEvaluatorTests.Open_blocking_condition_produces_tagged_task` |
| Source-clearing resolves the task; no duplicates across re-evaluation | condition close/waive and repeated queue reads in live sweep; evaluator dedupe tests | ✅ + 🧪 | `L-sweep`; `T:TaskEvaluatorTests.Closing_condition_resolves_its_task`, `T:Reevaluation_dedupes_not_duplicates` |

### MPE-255 — Phase 3: queue read + claim/complete

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Claim/complete audited; completed tasks leave the queue | live claim/complete arc and post-complete queue read | ✅ | `L-sweep`; `T:TaskEndpointTests.Claim_complete_arc_is_audited_and_leaves_queue` |
| `next` returns the single highest-priority task | `GET /tasks/next` returned one `trid_deadline` row live | ✅ | `L-sweep`; `T:TaskEndpointTests.Queue_lists_ranked_and_next_returns_highest` |
| Borrower → 403/null on all surfaces | live borrower REST 403 + GraphQL nulls | ✅ | `L-sweep`; `T:TaskEndpointTests.Borrower_denied_on_rest_and_graphql` |

### MPE-256 — Phase 4: console Queue + marquee + gate + close-out

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Officer UI shows highest-priority task first; do-next navigates to the work item | browser Queue check on live compose | ✅ | `UI-queue` |
| Gate comment posted; no criticals open; MPE-244 → Done | Linear readback | 🔗 | `LIN` — M16 gate/proof; MPE-244 Done |

---

## M20 — M17 downstream validation feedback loop

### Milestone parent — MPE-245

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Signed MPEx validation webhook auto-closes a matching open condition — event + audit written | fresh officer-opened data-validation condition + signed `cleared` webhook carrying `condition_id` → `action=condition_closed`, condition readback closed | ✅ | `L-validation`; `T:ValidationWebhookTests.Signed_mpex_clear_auto_closes_the_condition` |
| ISPPr exception feedback creates an open condition and a queue task | signed ISPPr `exception` → `action=condition_opened`; queue readback had `validation_exception` rows | ✅ | `L-validation`; `L-seed`; `T:ValidationWebhookTests.Signed_isppr_exception_opens_condition_and_task` |
| Forged/replayed feedback → 401/no-op; unsigned → rejected | live forged 401, missing-signature 401, replay 200 `duplicate` | ✅ | `L-sweep`; `T:ValidationWebhookTests.Forged_signature_is_401_and_touches_nothing`, `Replay_is_a_200_duplicate_with_no_second_write` |
| Zero PII in feedback payload — reflection firewall extended | contract scan plus payload-minimal live envelope (refs/enums only) | 🧪 + ✅ | `T:VendorFirewallTests`, `T:ValidationWebhookTests`; `L-validation` metadata-only payloads |

### MPE-257 — Phase 1: ValidationFeedback contract + dedupe ledger

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Migration applies; dedupe insert + lookup enforced by unique `feedback_id` | tenant-copy `vendor_feedback` rows present; replay returned duplicate without a second write | ✅ + 🧪 | `DB-scan` (2 rows); `L-sweep` replay; `T:VendorFeedbackRepositoryTests` |
| Firewall test proves the contract carries no PII-class members | reflection firewall suite | 🧪 | `T:VendorFirewallTests`; `T:ValidationWebhookTests` |

### MPE-258 — Phase 2: RecordValidationFeedback handler

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Cleared finding auto-closes the linked open condition with event + audit | live linked-clear arc | ✅ | `L-validation`; `T:RecordValidationFeedbackTests.Cleared_finding_auto_closes_the_linked_condition` |
| Exception finding opens a condition AND lands a ranked queue task | live ISPPr exception arc; seeded MPEx exception also produced `validation_exception` | ✅ | `L-validation`; `L-seed`; `T:RecordValidationFeedbackTests.Exception_finding_opens_condition_and_queue_task` |
| Replay of the same `feedback_id` is a no-op | live replay → 200 `duplicate` | ✅ | `L-sweep`; `T:RecordValidationFeedbackTests.Replay_is_a_noop_before_any_domain_write` |

### MPE-259 — Phase 3: validation webhook ingress

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Signed MPEx webhook reaches the handler end-to-end | signed clear/exception arcs returned 200 and mutated conditions/tasks | ✅ | `L-validation`; `L-seed` |
| Forged/replayed/unsigned → 401/no-op | live negative matrix | ✅ | `L-sweep` forged 401, unsigned 401, replay duplicate |
| Over-64KiB body → 413 | live oversize body | ✅ | `L-sweep` status 413; `T:ValidationWebhookTests.Oversized_body_is_413` |

### MPE-260 — Phase 4: adapter contract doc + marquee + gate + close-out

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Marquee proves both acceptance arcs end-to-end on live stack | MPEx clear-close + ISPPr exception-condition/task arcs reran live | ✅ | `L-validation`; `L-sweep` negative matrix |
| Gate comment posted; no criticals open; MPE-245 → Done | Linear readback | 🔗 | `LIN` — M17 gate/proof; MPE-245 Done |

---

## M20 — M18 local document intelligence + auto-conditions

### Milestone parent — MPE-246

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Uploaded W2 classified `w2` with extracted fields; doc-required condition auto-closes | unique W2 upload → clean → `intel.kind=w2`, extracted field names only; linked `doc_required` closed “satisfied by vlt-…” | ✅ | `L-supp`; `L-sweep` W2 metadata |
| Expired/unreadable doc opens a condition visible to borrower + officer | expired paystub → `expired_doc` blocking replace-doc condition; stripped borrower projection live | ✅ | `L-sweep`; `T:RuleDocClassifierTests.Binary_head_falls_back_and_flags_unreadable` |
| Classification happens before `clean`; findings on the encrypted doc record | upload status became `clean` only with populated `intel`; direct DB scan: 5/5 classification rows `vault:`-prefixed, zero plaintext markers | ✅ | `L-sweep`; `L-supp`; `DB-scan` |
| Second classifier impl swaps via env without pipeline code changes | live `DOC_CLASSIFIER=stub` container swap + upload/readback; env-selection tests | ✅ + 🧪 | `L-stub`; `T:RuleDocClassifierTests.Stub_selects_stub`, `Stub_echoes_declared_kind` |

### MPE-261 — Phase 1: IDocClassifier seam + rule classifier

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Synthetic W2 head → kind `w2` + extracted fields at high confidence | live W2 `confidence=1`, field names `employer_name/employer_address/tax_year/wages` | ✅ + 🧪 | `L-supp`; `T:RuleDocClassifierTests.W2_classifies_with_extracted_fields` |
| Image/empty head → fallback + `unreadable` finding | classifier unit coverage | 🧪 | `T:RuleDocClassifierTests.Binary_head_falls_back_and_flags_unreadable` |
| `DOC_CLASSIFIER=stub` returns stub impl — no pipeline changes | live env swap | ✅ + 🧪 | `L-stub`; `T:RuleDocClassifierTests.Stub_selects_stub` |
| Deterministic: same input → same output | deterministic classifier test | 🧪 | `T:RuleDocClassifierTests.Deterministic_same_input_same_output` |

### MPE-262 — Phase 2: vault pipeline classify step + encrypted persistence

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Classification runs before `clean`; persisted result `vault:`-encrypted at rest | live clean rows carry intel; direct tenant DB classification values all `vault:`-prefixed | ✅ | `L-sweep`; `DB-scan` |
| `doc_classified` event + audit per doc; no plaintext field values in spines | event list includes `doc_classified`; audit actions include it; direct scan zero plaintext markers | ✅ + 🧪 | `L-sweep`; `DB-scan`; `T:RecordDocClassificationTests.Persists_result_and_emits_metadata_only_spines` |
| Classifier exception path still promotes doc and audits failure | failure-path handler/drain tests | 🧪 | `T:RecordDocClassificationTests.Classifier_failure_propagates_for_drain_audit`, `T:DocWorkerTests` |

### MPE-263 — Phase 3: auto-conditions from classification findings

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Matching-kind upload auto-closes linked `doc_required` condition (event + audit) | unique W2 live arc | ✅ | `L-supp`; `T:RecordDocClassificationTests.Matching_kind_auto_closes_doc_required` |
| `expired_doc` / `kind_mismatch` / `unreadable` findings open blocking replace-doc conditions | expired paystub live; mismatch/unreadable handler tests | ✅ + 🧪 | `L-sweep`; `T:RecordDocClassificationTests.Expired_and_unreadable_open_blocking_replace`, `Kind_mismatch_blocks_close_and_opens_replace` |
| Employer-vs-property divergence opens `distance_check` | W2 employer locality OR vs subject-property IL → live distance-check condition | ✅ | `L-sweep`; `T:RecordDocClassificationTests.Distance_check_on_employer_property_divergence` |
| Replays/no-findings paths emit no conditions — convergent, not accumulating | repeated uploads/reclassification in sweep did not accumulate duplicate clean-W2 conditions; convergence tests | ✅ + 🧪 | `L-sweep`; `DB-scan`; `T:RecordDocClassificationTests.No_findings_emits_no_conditions`, `Reclassify_converges_instead_of_accumulating` |

### MPE-264 — Phase 4: surfaces + marquee + gate + close-out

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Marquee proves W2 → `w2` + auto-close, expired → condition, env-swap end-to-end | live W2/expired/doc-classifier arcs plus stub swap | ✅ | `L-supp`; `L-sweep`; `L-stub` |
| Officer + borrower surfaces verified live, PII-safe | officer upload row exposes metadata/field names only; borrower documents/conditions surface stripped, no extracted values | ✅ | `L-sweep`; `UI-borrower-docs`; `T:VaultEndpointTests.Staff_reads_classification_intel_borrower_sees_none` |
| Gate comment posted; no criticals open; MPE-246 → Done | Linear readback | 🔗 | `LIN` — M18 gate/proof; MPE-246 Done |

---

## M20 — M19 TPO sub-tenancy + pre-approval letters

### Milestone parent — MPE-247

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Broker account sees only linked loans; cross-link access → 403 | live partner list contained only the linked app; unlinked detail 403; deny-after-unlink 403 | ✅ | `L-sweep`; `E:portal/e2e/partner-marquee.spec.ts` |
| Masked-by-default for partner roles; reveal unavailable | partner detail is an allowlisted metadata projection with no SSN/party/staff payload; reveal 403; officer contrast remains masked | ✅ | `L-sweep`; `L-supp`; `T:PartnerTests.Linked_partner_denied_privileged_outputs` |
| Pre-approval letter generates via ISPPr minimal payload and downloads via presigned URL | partner-triggered letter completed and download 302ed to a signed capability/presigned URL | ✅ + 🧪 | `L-sweep`; `E:partner-marquee`; `T:DisclosurePayloadBuilderTests.Preapproval_payload_is_the_minimal_letter_shape` |
| Partner actions audited with external-actor attribution | `preapproval_requested` audit + loan-event actor `partner:<userid>` read back | ✅ | `L-supp`; `E:partner-marquee` audit/event assertions |

### MPE-265 — Phase 1: partner identity + application_partners link plumbing

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Partner invite → accept → broker group membership + role claim in token | broker invite/accept/login drove live scoped access; realtor variant in e2e | ✅ | `L-seed`; `E:partner-marquee`; `T:PartnerTests.Marquee_partner_invite_link_scope_revoke` |
| Linked partner passes `RequireAppAsync`; unlinked → 403 | linked detail 200, unlinked detail 403 live | ✅ | `L-sweep`; `T:PartnerScopeTests` |
| Link/unlink emits events + audit | event list includes `partner_linked`; unlink readback closed access | ✅ | `L-sweep`; `DB-scan` soft-revoked link row |
| No `role_visibility` rows for partner roles | migration test proves partner grant CHECK refusal; masked live projection confirms construction | 🧪 + ✅ | `T:IdentityMigrationTests`; `L-sweep` minimal projection |
| Suite green; coverage ≥80% new code | full verify green; coverage evidence exposes the portal partner-detail floor gap | ⚠️ | `V`; coverage table below; F6/MPE-355 |

### MPE-266 — Phase 2: partner-scoped surfaces + TPO portal area

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Broker list shows only linked apps; detail masked; cross-link 403 | live list/detail/cross-link probes | ✅ | `L-sweep`; `E:partner-marquee` |
| Partner upload accepted on linked app; partner sees only own uploads | officer/staff uploads absent from partner list; partner's own upload appears alone | ✅ | `L-sweep`; `E:partner-marquee` own-upload assertion |
| Portal `/partner` renders linked loans + conditions + upload | real browser e2e invite→login→`/partner` list/detail/upload flow | ✅ | `E:portal/e2e/partner-marquee.spec.ts` |
| Suite green both clients; coverage ≥80% new code | full verify green both clients; coverage evidence exposes the portal partner-detail floor gap | ⚠️ | `V`; coverage table below; F6/MPE-355 |
| Linked/unlinked/revoked and cross-tenant rows stay correctly scoped across page boundaries; deny immediately after unlink | live linked/unlinked/revoked arcs; paged endpoint tests incl. page bounds; cross-tenant isolation tests | ✅ + 🧪 | `L-sweep`; `E:partner-marquee`; `T:PartnerTests.Partner_surface_paged_detail_conditions_uploads`, `T:TenantAccessTests` |
| Recording cipher proves unrelated name/document ciphertexts are never decrypted for borrower/partner lists/detail | scoped-query cipher tests | 🧪 | `T:ScopedQueryTests.Partner_list_filters_in_sql_and_never_decrypts`, `Scoped_meta_and_doc_value_skip_the_cipher` |
| Serialized DTO key assertions reject staff payloads/internal fields; borrower-own and staff regressions pass | live exact key set `[currentVersion,id,loanAmount,pipelineStep,status,submittedUtc]`; API tests | ✅ + 🧪 | `L-sweep`; `T:PartnerTests.Partner_surface_paged_detail_conditions_uploads` |
| Partner upload/list/detail/download obey active link + own-upload restriction; no broad package/export permission | live upload/list/letter download + deny matrix; generated-package surface remains narrow | ✅ + 🧪 | `L-sweep`; `E:partner-marquee`; `T:PartnerTests.Preapproval_letters_partner_channel_and_scope` |
| Full repo checks, coverage floor, green CI, acceptance-mapped evidence/code-shape; real synthetic screenshots for user-facing changes | this sweep's gate + M19 proof artifacts readback; verify/CI green, but portal partner-detail coverage floor now fails | ⚠️ + 🔗 | `V`; `LIN`; `E:partner-marquee` synthetic live flow; F6/MPE-355 |

### MPE-267 — Phase 3: pre-approval letters via ISPPr minimal payload

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Staff trigger → letter doc → presigned download | seed officer trigger completed; partner download path also proven live | ✅ | `L-seed`; `L-sweep` |
| Partner trigger on linked app works; unlinked app → 403 | linked 202, unlinked 403 live | ✅ | `L-sweep`; `E:partner-marquee` |
| Payload builder test asserts minimal field list/no extra PII | manifest/minimal-shape tests | 🧪 | `T:DisclosurePayloadBuilderTests.Preapproval_payload_is_the_minimal_letter_shape`, `Payloads_never_emit_undeclared_pii_even_when_present` |
| Events + audit carry external-actor attribution | partner actor readback on both spines | ✅ | `L-supp`; `E:partner-marquee` |
| Suite green; coverage ≥80% new code | full verify green; coverage evidence exposes the portal partner-detail floor gap | ⚠️ | `V`; coverage table below; F6/MPE-355 |

### MPE-268 — Phase 4: live marquee + hardening gate + close-out

| Bullet | Live check | Result | Evidence |
|---|---|---|---|
| Marquee proves invite→link→scoped access→letter→audit end-to-end on live stack | `partner-marquee` broker + realtor variants green on live compose | ✅ | `E:portal/e2e/partner-marquee.spec.ts` (2 passed incl. setup) |
| Screenshots inspected — no spinners, synthetic-only data | M19 close-out artifact readback; this sweep reran the same synthetic browser flow | 🔗 + ✅ | `LIN`; `E:partner-marquee` |
| Gate comment posted; no criticals open; MPE-247 → Done | Linear readback | 🔗 | `LIN` — M19 gate/proof; MPE-247 Done |


---

## M20 sweep evidence — heavyweight re-runs

Heavyweight checks were run once for the M20 sweep and then cited by row instead of repeated per row.

| Check | Result | Evidence |
|---|---|---|
| `.NET` Release suite with live fixtures | **990/990 passed** on the post-remediation branch, including the new SQLCipher fee-repository regression test | `V`; `data/uat349-verify-final2.log` |
| Web unit suites | **211/211 passed** (`clients/web`); **90/90 passed** (`clients/portal`) | `V`; fresh coverage runs 2026-11-30 |
| Officer/vendor live marquees | initially exposed two real regressions; after MPE-354 remediation, **5/5 passed** | `data/uat349-web-e2e-final2.log`; MPE-354 |
| Portal borrower/partner marquees | **6/6 passed** borrower portal specs; **2/2 passed** partner marquee incl. setup | `data/uat22-portal-e2e-rerun.log`; `data/uat349-partner-e2e-final.log` |
| `node tools/verify.mjs` | **green** on the final MPE-349 branch: ADRs, format, Release build/test, web+portal lint/typecheck/test/build | `data/uat349-verify-final2.log` |
| Linear hardening-gate/closeout readback | M15–M19 parents all Done; hardening/gate comments present on MPE-243…247 | `LIN`; `data/uat349-linear-readback.json` |

## M20 sweep evidence — coverage

| Area | Coverage | Floor result |
|---|---:|---|
| `src/Lola.Api` | 81.5% | ✅ |
| `src/Lola.Application` | 91.1% | ✅ |
| `src/Lola.ControlPlane` | 96.0% | ✅ |
| `src/Lola.DataPlane` | 84.1% | ✅ |
| `src/Lola.Domain` | 95.2% | ✅ |
| `src/Lola.Infrastructure` | 86.0% | ✅ |
| `.NET overall` | **88.7%** | ✅ over the 85% directional goal |
| Web/portal overall | **88.8%** | ✅ over the 85% directional goal |
| `clients/portal app/partner/[appId]` | **73.5%** | ❌ below the 80% area floor — Finding F6 |

Coverage inputs were fresh 2026-11-30 lcov runs. The .NET floor is green across all module areas. The web overall number is green, but the partner application-detail directory fails the uniform per-area floor. That is a pre-existing coverage regression, not caused by the MPE-354 marquee fixes; it is recorded here instead of hidden by the overall average.

## M20 extended PII-in-logs/traces audit

The extended audit ran after the `uat22` mutation/condition/task/validation/classification/partner exercise, so the event-log write paths were specifically covered.

| Surface | Sample | Result |
|---|---:|---|
| Seq | 2,000 events | zero seeded-PII marker hits; zero dashed SSN shapes; zero bare nine-digit shapes |
| Docker logs | 113,907 lines / 9.65 MB | zero seeded-PII marker hits; zero dashed SSN shapes; one bare nine-digit shape was Wolverine's own node-id line and is excluded as non-PII |
| Jaeger | 2,040 spans / 1.37 MB | zero seeded-PII marker hits; zero dashed or bare nine-digit shapes; route operation names use `{id}`/`{appId}` templates, with zero concrete app/user ids |
| Audit spine | live readback + chain verify | 49/49 final chain clean; audit rows carry actions/field classes/metadata, not values |
| Loan-event spine | live readback + chain verify + direct DB scan | 82/82 final chain clean; mutation columns are inside the chain hash; direct scan found zero plaintext markers in loan events/classifications |

**Result:** ✅ `data/uat22-log-audit.json` reports `ok=true`, `total_marker_hits=0`, `total_dashed_ssn_shapes=0`, and only the explained Wolverine node-id bare-digit shape.

## M20 partner isolation / deny matrix

| Surface | Expected | Live result |
|---|---|---|
| Partner list | linked applications only | only the linked app; total 1 |
| Partner detail | allowlisted metadata projection | exact keys `[currentVersion,id,loanAmount,pipelineStep,status,submittedUtc]`; no SSN/party/staff payload |
| Cross-link detail | 403 without existence leak | 403 |
| PATCH/submit/reveal/tasks/events/audit | denied | every probe 403 |
| Upload list | own uploads only | staff W2/paystub never appeared; partner's own upload did |
| Conditions | stripped projection | no `detail`, `openedBy`, or `closeReason` fields |
| Linked preapproval letter | allowed | 202, completed, signed download redirect |
| Unlinked preapproval letter | denied | 403 |
| Immediately after unlink | denied | detail readback 403 |
| Borrower staff surfaces | denied | events/tasks 403; GraphQL staff task fields null |

## M20 UAT findings

| Finding | Status |
|---|---|
| F4 — fee override PATCH threw a Dapper positional record materialization 500 in live officer marquee | **fixed separately in MPE-354**; SQLCipher regression test added and officer/vendor marquees green |
| F5 — vendor credit summary expected the removed top-level `decisionScore` instead of canonical per-bureau scores | **fixed separately in MPE-354**; representative-score derivation restored and vendor marquee green |
| F6 — portal `app/partner/[appId]` coverage is 73.5%, below the 80% uniform area floor | **tracked in MPE-355**; pre-existing coverage gap, documented rather than masked by the 88.8% web overall |

## M20 sweep disposition

Every M15–M19 acceptance bullet above has a live-evidence row. Rows whose original sweep-script assertions were too strict are backed by the supplemental live transcript (`L-supp`) rather than marked pass on inspection. The two live marquee regressions were split into MPE-354 and fixed with regression tests. The remaining open sweep output is the coverage-floor gap F6, which is tracked as MPE-355 rather than left as an unverified matrix row.
