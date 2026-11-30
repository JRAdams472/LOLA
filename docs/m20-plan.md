# LOLA M20 (MPE-248) — Phase-2 hardening, UAT & close-out

Four-phase plan closing the M15–M19 half of the MPE-83 megaplan: threat-model
delta for the Phase-2 surface, drill re-runs proving new tables shred, a
per-bullet UAT re-verification sweep of M15–M19, wiki verification, then the
program-level gate and Phase-3 close-out tickets. Mirrors the M14 close-out
shape (MPE-78) as a delta, not a rewrite.

## Context

M20 = "prove the Phase-2 posture end-to-end, then close the megaplan half
cleanly" (MPE-248). Docs/ops/verification milestone — no new features.

Sequencing note: M21–M26 implementation has already landed ahead of this
gate (MPE-296…309 merged). M20's scope stays **M15–M19 only** per the ticket
— the M21–M26 surface gets its own gate at M27 (MPE-305), which mirrors this
milestone. Where a Phase-2 drill or UAT bullet is affected by later code
(e.g. schema row counts), the current codebase is what gets verified.

### Existing surface (researched)

- `docs/threat-model.md` — M14-era STRIDE, refreshed once in MPE-279 (opaque
  handle custody, `/bff-sessions`). **No M15–M19 coverage**: zero mentions of
  `loan_events`, the task queue, validation webhooks, the doc classifier, or
  partner/broker/realtor roles. Residual register R1–R7 dispositions stale.
- `docs/uat-matrix.md` — covers M0–M14 only; needs M15–M19 extension.
- Runbooks all exist and were drill-proven in MPE-234 (M14): backup/restore,
  crypto-shred, retention, seal/unseal — but never re-run against Phase-2
  schema (`loan_events`, `conditions`, `tasks` (control plane),
  `vendor_feedback`, `classifications`, `application_partners`,
  preapproval letters).
- Wiki — per-milestone closeouts already refreshed pages (Conditions/Tasks,
  Document-Intelligence, TPO-Partners); M20 verifies completeness rather
  than rewriting, and fixes the stale sec-remediation row if any drift
  remains.
- Post-remediation world (MPE-270 done): keyed control plane, BFF custody,
  fleet/tenant authority split, `auth_version` — threat-model delta must be
  written against *this* shape, not the M14 original.
- Close-out tickets owed for Phase-3 leftovers per the megaplan non-goals:
  production ML classifier model, real TPO federation (cross-lender),
  e-signature integration.

## Conforming ADRs

| Concern | ADR |
|---|---|
| Event log + conditions in tenant boundary; task queue in control plane | 0003, 0005 |
| PII-free task queue proof (refs, never values) | 0005, 0008 |
| Validation-webhook ingress (signature, dedupe, rate) | 0007, 0011 |
| Doc classifier inside tenant boundary; no bytes egress | 0006, 0007 |
| TPO external roles — masked-by-default, audited access | 0003, 0005, 0008 |
| Drill/UAT re-verification of all invariants | 0002–0011 |

No deviations anticipated — this milestone verifies conformance rather than
adding architecture.

## Phases

### Phase 1 — Threat-model delta + residual reconciliation

Branch `MPE-<n>-phase-1`. Deliverables:

- `docs/m20-plan.md` — this plan, committed (convention).
- `docs/threat-model.md` — new **Phase-2 delta section** covering:
  - **Mutation event log** (`loan_events` append-only hash-chained, hashed
    PII refs) — tamper/spoof threats on the chain; verification path.
  - **Task queue** — control-plane placement; the PII-free proof: queue rows
    carry app refs never values; what a control-plane compromise can and
    cannot learn.
  - **Validation-webhook ingress** — MPEx/ISPPr → LOLA signed callbacks:
    spoofing, replay (dedupe), flooding (rate policy), condition auto-close
    abuse.
  - **Doc classifier boundary** — pipeline quarantine → ClamAV → classify →
    clean; classification inside tenant boundary, no bytes leave LOLA;
    misclassification → wrong-condition risk.
  - **TPO external roles** — broker/realtor row-scoped visibility; partner
    token theft, cross-link probing, upload-vault isolation, preapproval
    letter minimal-payload boundary, unlink lifecycle.
  - Written against the post-remediation shape (keyed control plane, BFF
    custody, fleet/tenant authority split) — reconcile any stale pre-MPE-270
    claims in the base model.
- **Residual-register reconciliation** — re-verify R1–R7 dispositions against
  current code/tickets (MPE-225/231/232 states); close or re-ticket as needed;
  add new residual rows the delta surfaces.

**Proof:** updated threat model committed; register rows each carry a live
disposition; no unresolved "stale" claims about pre-remediation custody.

### Phase 2 — Drill re-runs on a Phase-2 tenant

Branch `MPE-<n>-phase-2`. Per runbooks, transcripts pasted in Linear
comments (no committed drill scripts — M14 convention):

- **Backup/restore** — tenant with event log, conditions, tasks, vendor
  feedback, classifications, partner links, preapproval letters; backup →
  restore → verify hash-chain integrity + all Phase-2 tables intact.
- **Crypto-shred** — erase the drill tenant; prove: tenant file keys
  destroyed (all new tables unreadable with the file), control-plane task
  rows carry no PII (the queue is not a PII leak path after shred), audit
  attribution survives per design.
- **Retention** — 25-month report correct across Phase-2 entities.
- **Seal/unseal** — OpenBao seal → unseal → service recovery clean.

**Proof:** Linear comment per drill with real run output; any failure is a
blocking bug ticket, fixed before Phase 3.

### Phase 3 — UAT matrix extension (M15–M19)

Branch `MPE-<n>-phase-3`. Deliverables:

- `docs/uat-matrix.md` — extended with a row **per acceptance bullet** of
  every M15–M19 ticket (MPE-243…247 parents + phase subtickets), each
  re-verified **live** on the running stack (not inspection — run the
  command, hit the endpoint, open the page).
- **PII-in-logs audit re-run** — extended to the event log and partner
  channel: Seq/Jaeger sweep proving no PII values in logs/traces, audit rows
  carry classes only, `loan_events` carry hashed refs never values.
- **Partner-role isolation checks live** — cross-link probing 403s, upload
  vault own-docs-only, letter payload minimal-field proof, masked rendering.
- Heavyweight proofs re-run once as sweep evidence: full verify gate,
  coverage run, e2e marquee suite (incl. `partner-marquee`).

**Proof:** updated matrix committed; live-run output in Linear comments;
matrix shows no unverified rows.

### Phase 4 — Wiki verification, program gate & close-out

Branch `MPE-<n>-phase-4`. Deliverables:

- **Wiki verification sweep** — M15–M19 user-facing pages (Conditions/Tasks,
  Document-Intelligence, TPO-Partners, Officer-Console, Borrower-Portal)
  checked against current UI; screenshots refreshed where drifted; stale
  rows fixed.
- **Program-level gate** — OWASP + application hardening + ADR-drift comment
  on MPE-248 per the `milestone-hardening` skill; no critical findings open.
- **Close-out tickets for Phase-3 leftovers** — production ML classifier
  model, real TPO cross-lender federation, e-signature integration (plus
  anything the drills/UAT surfaced): ticketed in Linear, linked from the
  gate comment.
- MPE-248 marked Done with code-shape report; MPE-83 megaplan half closed.

**Proof:** gate comment posted on MPE-248, no criticals; close-out tickets
exist and are linked; wiki pushed.

## Risks / watch-items

- **Sequencing skew** — M21–M26 code is already in the tree; a Phase-2 drill
  failure could implicate later schema. Disposition: verify current code,
  ticket what fails, don't scope-creep into M27 territory.
- **Residual register** — R3 (MPE-225 borrower vocabulary) was partially
  addressed by the M19 partner projection work; re-check before re-ticketing.
- **Drill cost** — backup/restore + shred on a seeded tenant is the slowest
  leg; reuse the compose stack, don't build new fixtures.
