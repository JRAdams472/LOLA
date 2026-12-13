# LOLA December 2026 dependency security remediation — MPE-439

Emergency supply-chain remediation prompted by the December 2026 .NET
servicing release and the npm advisory failures currently blocking all open
Dependabot PRs. This is a patch-only plan: LOLA remains on **.NET 10**
(`net10.0`) per ADR-0001. A .NET 11 migration is explicitly out of scope and
would require an amended ADR plus separate approval.

## Locked decisions for this remediation

1. **Runtime line:** stay on .NET 10 LTS. Local and CI SDK resolution is the
   patched 10.0.405/10.0.16 line or later; Docker build/runtime images both
   use the .NET 10 image line rather than the accidental sdk:11/aspnet:10
   split.
2. **Prefer latest compatible versions, not stale pins:** use the newest
   package versions that explicitly support `net10.0`. For framework-coupled
   ASP.NET Core packages whose 11.x line targets only `net11.0`, the latest
   compatible version remains the 10.0.16 patch line. This is compatibility,
   not a security freeze.
3. **No architecture drift:** no EF Core, no datastore change, no identity
   replacement, no adapter bypass, no .NET 11 target-framework migration.
4. **Dev-only advisory disposition is explicit:** npm high/critical findings
   must be zero. Any remaining moderate advisories must be identified as
   dev-only, upstream-blocked, and non-production-bearing rather than silently
   ignored.

## Phase 1 — .NET/runtime/megaplan remediation

Branch: `MPE-440-phase-1`.

Scope:

* Align the API Dockerfile build image with the .NET 10 runtime line.
* Update security-relevant NuGet dependencies to the latest versions that
  support `net10.0`:
  * `Microsoft.Bcl.Cryptography` 11.0.1 as an explicit control-plane
    reference so the vulnerable transitive 10.0.2 resolution is superseded.
  * OpenIddict 7.10.1.
  * `Microsoft.Data.Sqlite.Core` 11.0.1.
  * `Microsoft.Extensions.Http`, `Microsoft.Extensions.Options`, and
    `Microsoft.Extensions.Options.ConfigurationExtensions` 11.0.1.
  * `Microsoft.AspNetCore.OpenApi` and `Microsoft.AspNetCore.Mvc.Testing`
    10.0.16 because their 11.x packages require `net11.0`.
* Update `docs/megaplan-mpe-281.md` so MPE-439 is an explicit prerequisite
  for the M27 compliance close-out gate.
* Do not update unrelated application dependencies in this phase; ordinary
  Dependabot bumps are rebased/recreated after the security base merges.

Acceptance:

* `dotnet --version` is 10.0.405 or newer in the implementation evidence.
* `dotnet list package --vulnerable --include-transitive` reports no
  vulnerable packages.
* `dotnet format --verify-no-changes`, `dotnet build -c Release`, and the
  required test gate pass.
* The Dockerfile no longer mixes `sdk:11.0` with `aspnet:10.0`.
* The megaplan diff records MPE-439 as an M27 prerequisite and documents the
  no-.NET-11 scope boundary.

## Phase 2 — web npm-audit remediation

Branch: `MPE-441-phase-2`.

Scope:

* In both `clients/web` and `clients/portal`, refresh the lockfiles so
  `cross-spawn` resolves to a patched 7.x release accepted by the existing
  dependency ranges.
* Update direct dev dependencies only where required for the audit
  remediation and compatible with the current Next.js/Jest toolchain —
  notably `eslint-plugin-jsx-a11y-x` 0.2.1 if it removes its vulnerable
  minimatch resolution.
* Prefer safe transitive updates inside existing semver ranges over forced
  major overrides. Do not downgrade Jest merely to satisfy audit metadata.
* Document remaining moderate dev-only advisories and why they are upstream
  blocked (Jest 30.5.x currently depends on vulnerable glob/minimatch major
  lines; production dependencies remain clean).

Acceptance:

* `npm audit --audit-level=high` exits zero in both clients.
* `npm audit --omit=dev --audit-level=moderate` exits zero in both clients.
* Remaining moderate dev-only advisories are enumerated in the completion
  proof with their upstream blocker.
* `npm ci`, `npm run lint`, `npm run typecheck`, `npm run test`, and
  `npm run build` pass in both clients.
* Both `package-lock.json` files are committed.

## Dependabot propagation after merge

After both phases merge, disposition every open Dependabot PR on MPE-439:

* close or recreate PRs superseded by the consolidated security update;
* rebase PRs still applicable so the fixed audit/vulnerability gates rerun;
* do not merge any Dependabot PR until its own checks are green and the
  normal approval rules are satisfied.

## Conformance

Conforms ADR-0001, ADR-0002, ADR-0005, ADR-0007, ADR-0010; invariants 5 and
7. The remediation changes dependency/toolchain patch posture only. It does
not alter data storage, identity architecture, adapter seams, audit behavior,
or PII handling.
