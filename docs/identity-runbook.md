# LOLA Identity Runbook (M3)

Operational notes for the control-plane identity surface: OIDC clients,
token endpoints, signing material, tenant provisioning, and borrower
invites. Everything here is dev-environment; production deltas are
flagged where they apply.

## OIDC endpoints and clients

Endpoints (all behind `auth-tight` per-IP rate limits where noted):

| Endpoint | Purpose |
|---|---|
| `GET /connect/authorize` | authorization-code + PKCE start (login cookie required) |
| `POST /connect/token` | code exchange, refresh, client-credentials — **10/min/IP** |
| `GET /connect/userinfo` | `sub`, `name`, `tid`, `roles` |
| `GET /connect/logout` | end session |
| `POST /connect/revoke` | token revocation |
| `GET|POST /account/login` | dev login form (Argon2 verify → `lola.auth` cookie) |
| `POST /bff-sessions` | create a BFF session row (opaque handle → grant custody) |
| `POST /bff-sessions/resolve` | handle → usable access token; revalidates `auth_version` live |
| `POST /bff-sessions/touch` | slide the idle bound on live traffic |
| `DELETE /bff-sessions/{handle}` | revoke the row + upstream refresh grant (logout) |

Seeded clients (`OidcClientSeeder`, idempotent at boot):

- `lola-officer-console` — public, `http://localhost:3200/callback`, PKCE required
- `lola-borrower-portal` — public, `http://localhost:3300/callback`, PKCE required
- `lola-bff-console` / `lola-bff-portal` — confidential, client-credentials
  + `lola-bff` scope; minted tokens carry a `lola_bff_ns` claim pinning
  the session namespace (ADR-0005, MPE-289). Secrets from
  `OIDC_BFF_{CONSOLE,PORTAL}_SECRET`.
- `lola-svc` — confidential, client-credentials, secret from `OIDC_SEED_SVC_SECRET`
- `svc-{tenant}` — confidential, created per tenant by the provisioning
  pipeline; its tokens carry `tid={tenant}` and scope to that tenant only

`svc-{tenant}` is a machine principal, not a headless loan officer
(MPE-271 security-remediation decision). It may use the application and
`AdminRead` surfaces inside its own tenant, but `TenantStaff` surfaces —
staff workflow detail, condition mutations/detail, retention reporting,
and the human task queue — require an interactive TenantAdmin or
LoanOfficer. Fleet lifecycle operations are narrower still: tenant-bound
service clients are denied `PlatformOps`; only designated global clients
such as `lola-ops`/`lola-svc` can provision, backup/restore, migrate, or
erase across the fleet.

Registering a new client: insert via `IOpenIddictApplicationManager`
(the seeder and `TenantServiceClientProvisioner` show the pattern) —
secrets are hashed by the manager, never stored plaintext.

**BFF session custody (MPE-289/290):** the browser holds only an opaque
`__Host-` handle; access/refresh tokens live in control-plane
`bff_sessions` rows as transit ciphertext. The `/bff-sessions` surface
requires the `BffStore` policy (a `lola-bff`-scoped client-credentials
token carrying `lola_bff_ns`) and is exempt from the global limiter —
resolve traffic scales with user requests. Handles are looked up by
SHA-256 hash; a resolve revalidates the stored `auth_version` against
the live user directory and revokes on drift.

Refresh tokens rotate; a redeemed refresh is refused **immediately**
(`RefreshTokenReuseLeeway = 0`) — strict reuse detection is an M3
acceptance criterion, so callers must retry on concurrency, not replay.

## Dev signing and encryption keys

`OIDC_SIGNING_KEY_PATH` / `OIDC_ENCRYPTION_KEY_PATH` (default
`data/oidc/`, gitignored). `DevSigningKey.LoadOrCreate` generates an
RSA-2048 key on first run, writes it atomically, and regenerates on a
corrupt file. Deleting a key file rotates it on next boot — all
outstanding tokens issued under the old key become invalid (dev: fine;
prod: needs a proper key source — see below).

**Production (MPE-277):** `DevSigningKey.LoadOrCreate` never runs in
Production — `OidcKeyMaterial` resolves protected material from
`OIDC_{SIGNING,ENCRYPTION}_KEY`/`_FILE` (PEM, RSAParameters JSON, or a
`vault:v1:` transit-wrapped blob under `oidc-signing`/`oidc-encryption`)
and fails the boot on anything missing/corrupt. Rotation and recovery:
`docs/deployment-runbook.md`.

## Tenant provisioning

`POST /api/admin/tenants` (`PlatformOps` policy) runs the re-entrant
pipeline:

`registry → transit-keys → data-file → activate → svc-client`

- Steps are idempotent; a row stuck in `provisioning` IS the failure
  state — re-POST to resume.
- `serviceClientSecret` is returned **once**, on first creation;
  re-runs return `null`. Record it immediately — only its hash is kept.
- `GET /api/admin/tenants/{id}` — status view (own-tenant for user
  tokens, any for Service).

Env: `TENANT_DATA_DIR` (default `data/tenants`) — the directory holding
SQLCipher files, one per tenant.

## Borrower invites

`POST /api/admin/tenants/{id}/invites` (TenantAdmin/LoanOfficer):

- 256-bit token; only its SHA-256 hash is stored (a DB read can never
  yield a usable token), 72h TTL, single-use enforced atomically.
- `PORTAL_BASE_URL` (default `http://localhost:3300`) builds the link —
  in dev the link is returned in the response for the officer to hand
  over; a real impl swaps `IInviteDelivery` to send email.
- `POST /api/invites/accept` (public, **10/min/IP**) — set-password;
  creates an active Borrower in the tenant's `borrowers` group.

Ops: an unused/expired invite is inert — re-invite creates a fresh
token (the unique constraint is on `token_hash`, not email).

## Rates and limits

- `auth-tight` partition: 10/min per IP **per endpoint** on
  `/connect/token`, `/api/invites/accept`, and `/account/login`
  (brute-force surface).
- Global limiter: 200/min fixed window.

## Deployment requirements

- **Production profile is validated at boot (MPE-277).**
  `ProductionProfile.Validate` requires https issuer/callbacks,
  protected OIDC key material, scoped OpenBao, `DP_KEY_DIR`, real-or-
  `disabled` adapters, and no dev affordances — see
  `docs/deployment-runbook.md` for the full matrix, and `.env.example`'s
  PRODUCTION PROFILE block.
- **TLS at the edge is mandatory (invariant 5).** The OpenIddict server
  disables its own transport-security check because Kestrel sees plain
  HTTP in dev/tests and behind a TLS-terminating proxy — tokens would
  flow plaintext if the API were ever exposed over bare HTTP. Never
  bind the API directly to an untrusted network without TLS in front.
  `TRUSTED_PROXIES` is the only way the app honors `X-Forwarded-*` —
  explicit IPs/CIDRs, validated at boot, ignored otherwise.
- **`lola.auth` session cookie** is `Secure` outside Development; the
  same edge-TLS assumption applies.
- **OpenAPI document** is served in Development only.
- **Key material:** file-based dev keys under `data/oidc/` are dev-only.
  Production resolves via `OidcKeyMaterial` (see above); seed clients
  use `OIDC_*_CALLBACK_URI`/`*_POST_LOGOUT_URI`, never hardcoded hosts,
  and `DevUserSeeder`/`DEV_SEED_*` are rejected outside Development.

## Related docs

- `docs/openbao-runbook.md` — transit keys, unseal, crypto-shred
- ADR-0005 (identity), ADR-0008 (masked-by-default), ADR-0011 (seams)
