# AuditSphereOps — HTTP Boundary and OpenAPI Contract Architecture

**Status: CURRENT architecture and contract reference.** Describes the implemented HTTP
boundary and canonical OpenAPI contract; exact build and contract verification is recorded in
[`docs/execution/status.json`](../execution/status.json). Production infrastructure as code is specified in
`infra/auditsphere-deployment-iac-runbook.md` and remains a compiled (not deployed) baseline.

---

## 1. Purpose and Authority

This document is the architecture authority for:

- the authenticated `/api/ui` and `/api/setup` HTTP boundary;
- the boundary rate-limit policy catalog and request-size policy;
- centralized browser-security headers and cache policy;
- the standardized boundary error shape;
- the canonical OpenAPI 3.1 contract and its drift protection.

It does not replace the business authorization model: `TrustedActorResolver`,
`AuthorizationDecision`, `RoleGrant` scope validation, firm/client/engagement isolation,
session-epoch validation and every professional gate remain the exclusive authority of the
Application layer. HTTP authorization answers only one question — *does this request belong to
an authenticated AuditSphere browser session?* The browser never becomes a business
authorization authority.

## 2. Authenticated Endpoint Groups

All `/api/ui` endpoints are registered on a single route group carrying
`RequireAuthorization(HttpPolicies.AuthenticatedSession())`
(`src/AuditSphereOps.Api/HttpBoundary/HttpPolicies.cs`); `/api/setup` reuses the same policy.
The policy requires an authenticated cookie session and nothing more: no role, scope or firm
decision is expressed at the HTTP layer. Unauthenticated requests are refused by the
authorization middleware before any business handler, workspace query or database command runs;
an established-but-revoked session intentionally passes the HTTP boundary and is refused by
`TrustedActorResolver` inside the handler — the two refusal sources are deliberately distinct
and covered by `HttpBoundarySecurityTests`.

### Reviewed command boundaries

Secondary archive resources have an explicit Administrator-only command:
`POST /api/ui/administration/microsoft365/resources/activate-archive`.
Its reviewed body includes `draftId`, decimal-string `expectedRevision`,
`connectionRevisionId`, `capabilityVerificationId`, `tenantId`, `siteId`, `driveId`,
`rootFolderId`, `displayUrl`, `accessProfile` and `reviewed: true`. The existing resources
projection includes `verification.verificationId` for this exact proof selection. The
returned GUID identifies the activated connection, not a working workspace. The ordinary
`resources/activate` route continues to require an approved working-folder template and
selects the default for future clients; archive activation does neither.

Use a separately prepared draft and connection with completed consent and an exact-resource
boundary check for the separate archive library. Archive admission refuses any known working
drive, and working admission refuses a drive reserved by an active archive-purpose activation.
An exact archive replay uses the original pre-activation revision and proof, and succeeds only
while the same actor remains authorized and that proof remains current. Selected-site proof
supersession remains tenant-wide: a newer pending, failed or different-connection observation
can block an older archive activation or copy. This command configures no tenant permission,
makes no provider call and establishes no live read-only or retention claim. Client-bound
target revision creation and copy-time evidence, staff scope and safety gates remain separate.

Several capabilities expose one shared transport pattern: `state` returns the current server-projected capabilities, `preview` returns the exact canonical request hash, `actions` requires fresh assent plus that hash, and `receipts/{requestId}` returns the retained original outcome so a lost response is recovered rather than blindly retried.

| Prefix under `/api/ui` | Owner | Notes |
| --- | --- | --- |
| `/procedures/{id}/commands` | `AuditProcedureCommandWorkspace` (`UiEndpoints.Fieldwork.cs`) | Only accepted mutation path for procedure results and reviews. The legacy `/procedures/{id}/results` and `/procedure-results/{id}/review` routes fail closed and must not be reintroduced. |
| `/engagements/{engagementId}/audit-plan/commands` | `AuditPlanningCommandWorkspace` (`UiEndpoints.AuditPlan.cs`) | Materiality, risk and procedure-risk planning actions. |
| `/findings/{findingId}/commands` | `FindingCommandWorkspace` (`UiEndpoints.AuditRecords.cs`) | Finding responses and management-letter designation. |
| `/reviews/{reviewPointId}/commands` | `ReviewPointCommandWorkspace` (`UiEndpoints.AuditRecords.cs`) | Clear/reopen; `/reviews/{id}/disposition` delegates to the same workspace. |
| `/audit/workpapers/{id}/commands` | `WorkpaperCommandWorkspace` (`UiEndpoints.AuditRecords.cs`) | Adds `prepare-save` and `recover`; draft history is never a substitute receipt. |
| `/operations/commands` | `OperationCommandWorkspace` (`UiEndpoints.OperationCommands.cs`) | Retry, cancel, lift quarantine, approve recovery restart. Older per-operation routes in `UiEndpoints.Operations.cs` refuse without a current preview and explicit assent. |
| `/administration/pbc-storage/commands` | `PbcStorageCommandWorkspace` (`UiEndpoints.PbcStorage.cs`) | Administrator-only, no UI: activate/revert remote reads, release a staged copy, backfill a registration. Read-only `cleanup/plan` and `backfill/plan` dry runs sit beside it. |

Billing mutations use request-identity receipts without a preview route: `GET /finance/commands/receipts/{requestId}` (`BillingCommandWorkspace`) recovers record-receipt, allocation and credit-note outcomes. Application authorization, freshness, freeze, independence and current-evidence gates remain authoritative behind every route above; the HTTP shape grants nothing.

Commercial engagement-letter terms use `GET /api/ui/proposals/{id}/documents` and reviewed POST commands at `/api/ui/proposals/{id}/documents/{documentId}/authorization`, `/dispatch` and `/acceptance`. The Application service requires current firm-wide and client-scoped Partner authority, rechecks the exact letter SHA and current offer/risk evidence, and routes dispatch through the designated commercial signatory record. The dispatch request records an approved channel and source-evidence reference; exact replay must match both. Acceptance records the exact dispatched letter and the client's response channel, source-evidence reference and timestamp. These endpoints do not send correspondence, claim provider disposition, invoke an e-signature provider or decide legal sufficiency.

Conditional task applicability is an additive family under `/api/ui/engagements/{engagementId}/workflow/tasks/{taskId}/applicability`, owned by `UiEndpoints.WorkflowApplicability.cs`. GET reads the workspace and optional accepted-source preview; `/history` reads retained events and `/receipts/{key}` recovers the current actor's original request. POST `/proposals` and `/decisions` require explicit review, exact task/head/basis pins and a saved request key. Positive Int64 revisions and versions are strings. Historical receipts never establish current applicability, and none of these routes changes task status or supplies professional approval.

Registered Administrator oversight GETs are gated at response publication by `UiEndpoints.OversightAccess.cs`: a separate writer retains disclosure authorization and current administrative authority is checked again before protected metadata is returned. Failure to retain that event withholds the response with the shared `ApiError` service-unavailable contract and correlation identity. `GET /api/ui/administration/oversight-access` is bounded read-only history, not a recursive disclosure event or an edit/export permission. The operation inventory is in the [roles reference](auditsphere-architecture-user-roles-and-privileges-current.md#explicit-administrator-read-only-oversight).

## 3. Rate-Limit Policy Catalog

Native ASP.NET Core rate limiting (`AddRateLimiter`/`UseRateLimiter`) is configured as one
chained global limiter (`src/AuditSphereOps.Api/HttpBoundary/ApiRateLimiter.cs`). The repository
targets ASP.NET Core 11; the limiter chain is global because partition factories cannot return
chained policies, and each stage no-ops outside its class. Only `/api` and `/auth` paths are limited;
static assets, health probes and the SPA shell are not.

| Class | Window (per identity) | Concurrency | Assignment |
| --- | --- | --- | --- |
| `NormalRead` | 240 / min | — | GET/HEAD under the API by default |
| `Command` | 60 / min | — | state-changing methods by default |
| `Search` | 30 / min | — | `/api/ui/search` via `ApiRateClassAttribute` |
| `Export` | 20 / min | 4 concurrent | CSV/financial-package/deliverable endpoints via endpoint metadata |
| `FileUpload` | 120 / min | 4 concurrent | GL CSV upload and PBC chunk streaming via endpoint metadata |
| `Authentication` | 60 / min | — | `/auth/sign-in` (IP-partitioned; shared origins tolerated) |
| `M365Administration` | 30 / min | — | `/api/ui/administration/microsoft365|directory`, `/auth/m365-consent` |

Partitioning uses the immutable authenticated identity (`tid`/`oid` claims) with a bounded
remote-IP fallback for anonymous authentication traffic. Browser-supplied firm, client or
engagement identifiers are never rate-limit identities. Behind a reverse proxy the anonymous
IP partition is the proxy address; deployments that need per-client IP partitioning must
configure forwarded headers with explicit known proxies. All budgets are overridable through
configuration (`HttpBoundary:RateLimit`).

Rejections return `429` with a `Retry-After` header and the standard error body
(`request.throttled`); rejected commands are never retried automatically by the client.

## 4. Request Size Policy

`HttpBoundary:BodyLimits` defines a host-level ceiling (`MaxRequestBodyBytes`, enforced by
Kestrel) and a JSON command ceiling (`MaxJsonBodyBytes`). JSON command bodies over the ceiling
are refused with a structured `413` (`request.too-large`) before business processing;
undeclared-length bodies are capped by bounded buffering. Multipart uploads and the PBC chunk
stream are exempt here because they carry explicit per-endpoint bounds and stream through
bounded staging writes.

## 5. Security Headers and Cache Policy

`SecurityHeadersMiddleware` (`src/AuditSphereOps.Api/HttpBoundary/`) applies to every response:
`X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, a restrictive
`Permissions-Policy`, `X-Frame-Options: DENY`, and — for HTML documents only — a
`Content-Security-Policy` with `frame-ancestors 'none'`, `object-src 'none'`,
`base-uri 'self'`, `form-action 'self'` and `default-src 'self'`.

The CSP keeps `script-src` strict without `'unsafe-inline'` or `'unsafe-eval'`: SHA-256 hashes
of inline scripts are computed at startup from the approved Angular build, so newly built
assets are re-hashed automatically. `style-src 'self' 'unsafe-inline'` is a reviewed,
documented need: the Angular production build inlines critical CSS and Angular Material
injects component styles at runtime, which style hashing cannot cover.

Cache policy: `/api` and `/auth` responses are `no-store` unless a handler set an explicit
policy; SPA shell responses remain `no-store`; fingerprinted Angular static assets are
`public, max-age=31536000, immutable` (previous-build fallback assets included), while
non-fingerprinted files are never cached.

## 6. Standardized Boundary Error Body

Boundary-produced refusals use the bounded `ApiError` record
(`src/AuditSphereOps.Api/HttpBoundary/ApiError.cs`):

```json
{ "code": "request.throttled", "message": "…", "correlationId": "…" }
```

`code` is stable; `message` is safe for display and never exposes SQL, stack traces, provider
exception bodies, tokens, secrets, internal paths or out-of-scope tenant details; and
`correlationId` matches the `X-Correlation-Id` response header and telemetry events. Existing
capability endpoints already use the same `{ code, message }` shape and are migrated
incrementally; the OpenAPI document registers `ApiError` as the shared schema.

## 7. Canonical OpenAPI 3.1 Contract

The API explicitly selects OpenAPI 3.1 so the ASP.NET Core 11 default of 3.2 does not change the published specification version.

`src/AuditSphereOps.Api/Contracts/ApiContract.cs` configures native ASP.NET Core OpenAPI
(`Microsoft.AspNetCore.OpenApi`) to generate the `auditsphere` document from the actual
endpoints, exposed at `/api/contract/auditsphere.json` outside production (production exposure
is disabled by default). The document describes transport behavior only — URL, method,
parameters, request body, response status, content type and authentication requirement — and is
never the business authorization authority.

- Protected operations carry the `sessionCookie` security requirement and the boundary-produced
  `401`/`429` responses; JSON-bodied POST commands additionally declare `413`.
- `/auth/sign-in` and other anonymous endpoints declare no security.
- The `ApiError` schema is registered in components.
- Financial decimal schemas are exact strings (`type: string` with
  `^-?[0-9]{1,29}(?:\.[0-9]{1,28})?$`), matching the `DecimalStringConverter` wire behavior —
  financial values are never coerced to JavaScript numbers.

### Contract generation policy

The committed artifact `contracts/auditsphere-openapi.json` is the drift-detection reference.
`scripts/contracts/verify-openapi.sh` regenerates the document in memory (no database) and
fails on any diff; CI runs it after the Release build. Decision: **commit the artifact and
verify currency in CI** (option 1 of the contract policy). Generated transport types were not
introduced: the Angular `Api` service remains the request-execution authority with its
existing command/outcome handling — no automatic retries, `outcome.unknown` semantics, session
invalidation fences, timeouts, safe messages, download-context validation and antiforgery
integration — and runtime decoders remain in place for IDs, enums, revisions, durable-operation
outcomes and exact decimal strings.

## 8. Test Coverage

`tests/AuditSphereOps.Api.Tests/HttpBoundarySecurityTests.cs` and `OpenApiContractTests.cs`
cover: unauthenticated refusal before handlers, established-cookie reachability, revoked
session refusals at the Application layer, per-class rate rejection with safe bodies, search
budget independence, anonymous IP partitioning, export concurrency chaining, rate-class
resolution, global security headers, strict CSP hashing, asset cacheability, oversized-command
refusal, contract generation from real endpoints, protected-operation security declarations,
the error schema, decimal-as-string schemas, and serialization determinism.

Rate limiting and the new middleware do not change business authorization semantics; the
existing PostgreSQL-backed authorization and E2E suites remain the regression authority.

### Acceptance question evidence

The existing client-scoped multipart evidence command accepts optional PDF, DOC, DOCX, JPG, JPEG and PNG files up to 10 MiB. Each replacement appends a revision. The authorized download route supports ?preview=true for validated PDFs and images. Word files download as attachments. Historical explicit deferrals remain readable. Missing question attachments do not waive or satisfy independent compliance and specialist evidence requirements.
