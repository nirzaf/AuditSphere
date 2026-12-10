# AuditSphere production deployment

This is the entry point for self-hosted AuditSphereOps deployment. The active repository stack is .NET 11 / C# 15, Angular 22, EF Core 10, and PostgreSQL 19 for current self-managed acceptance. Exact SDK and package versions come from [global.json](../../global.json), [Directory.Packages.props](../../Directory.Packages.props), and the [Angular manifest](../../src/AuditSphereOps.Ui/package.json).

Use the [Hostinger acceptance record](../../infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md) for the target and supported procedure, and the [execution ledger](../execution/status.json) for observed source and verification. An image publication does not show what is running. Establish the active revision and schema separately for the beta and any retained-data target. If the database major version changes, follow the [PostgreSQL upgrade runbook](auditsphere-operations-runbook-postgresql-major-upgrade.md).

**Hosting boundary:** use the existing self-hosted deployment. Microsoft Azure is limited to Microsoft Entra ID and the existing SharePoint Online integration. The retained Azure hosting/database templates are not an approved deployment path under this boundary; do not provision or deploy them. This statement does not assert that existing Azure resources have been inventoried or removed.

This Wiki is the primary source for deployment-guidance documentation. Update these pages first; Google Docs and other copied guides are non-authoritative convenience copies and may be stale.

## Release lanes

The [enrolled Hostinger GBS beta release lane](../../infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md#approved-unattended-gbs-beta-policy) deploys trusted completed master changes automatically. Its job verifies exact-source evidence and observed runtime health. Use the pages below for protected retained-data/production procedures and the applicable external/provider requirements.

## Pages

- [Development Tenant and Local Verification](auditsphere-m365-development-verification-historical.md) — non-production Entra sign-in, scoped synthetic fixtures, and local capacity evidence
- [Production Configuration Guide](auditsphere-deployment-guide-production-current.md)
- [Production Environment Settings](auditsphere-m365-reference-production-environment-current.md)
- [Production Entra ID Configuration](auditsphere-m365-runbook-client-tenant-current.md)
- [Production SharePoint Configuration](auditsphere-m365-sharepoint-runbook-current.md)
- [Production Readiness Checklist](auditsphere-deployment-readiness-checklist-current.md)
- [PostgreSQL 18-to-19 Upgrade](auditsphere-operations-runbook-postgresql-major-upgrade.md) — current Hostinger target, compatibility practices, and cutover gates

## Safety boundary

These pages explain configuration. They are not evidence that a tenant is production-ready and do not replace owner, compliance, signing, recovery, or independent-review approval.

Never put passwords, client secrets, certificates, private keys, access tokens, cookies, bootstrap proofs, or connection-string values in this Wiki, Git, issues, or logs. Keep `ExternalEffects__Enabled=false` until the approved live provider composition exists and the applicable external gates have observed evidence.

Use the [requirements index](../requirements/auditsphere-requirements-index-current.md) for functional authority: Revision 2.3 is the approved baseline, applicable approved ADRs take precedence within scope, and the index separates requirements from implementation and external-acceptance evidence. The [implementation architecture](../architecture/auditsphere-architecture-current-architecture.md) and [execution ledger](../execution/status.json) record architecture and observed implementation/gates. Purview and eSignature provider integrations are outside the approved product scope.

## Scope baseline

The repository owner approved the seven-module STE-R2R-ARCH-001 scope baseline, accepting the reviewed current-code inventory and the architectural direction. This accepts the scope baseline only: it does not accept the remaining R2R tasks, the transaction-owner/shared-contract/professional-role handoffs, or any live tenant or production capability. The exact reviewed commits, decisions, and open gates are volatile project state recorded in the [execution ledger](https://github.com/nirzaf/AuditSphere/blob/master/docs/execution/status.json) and the [documentation index](https://github.com/nirzaf/AuditSphere/blob/master/docs/auditsphere-docs-index.md); this page does not duplicate them.
