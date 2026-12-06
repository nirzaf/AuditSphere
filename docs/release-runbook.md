# AuditSphere release runbook

This is a checklist and escalation index. It does not authorize a rollout, infrastructure change, or restore. The [deployment index](operations/auditsphere-deployment-index-current.md) and [enrolled beta policy](../infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md#approved-unattended-gbs-beta-policy) remain authoritative for operator procedures. Do not use the retained Azure workflow as an authorized alternative to Hostinger.

## Candidate and evidence checklist

1. Record the environment, immutable source SHA, run ID and attempt. Confirm that the branch/PR workflow covers the change and that the same source passed fast CI. Do not infer a full pass from fast CI or another commit.
2. Confirm manifest provenance for the API, Worker and migration image digests. Follow the applicable full-verification and approval requirements for the target. The enrolled disposable beta lane and a retained-data release have different gates.
3. Confirm the expected target and migration compatibility. For a live rollout, follow the authorized operator path; check the release hold, available capacity and required recovery evidence. Do not broaden SSH, modify production settings, or use data-reset or recovery exceptions to clear a failed check.
4. After an authorized rollout, verify the exact receipt, image identity, migration result, internal health and public HTTPS readiness. Record authenticated smoke and full regression as separate outcomes, including `NOT_RUN` where applicable. A published image is not a deployment.
5. Record source, workflow attempts, verified receipt and open risks in the [beta release notes](operations/auditsphere-operations-tracker-beta-release-notes-current.md). Never paste credentials, configuration dumps or client data into an incident, commit, or workflow summary.

## Respond to failures

| Signal | Evidence and action |
|---|---|
| Beta refused: insufficient free capacity | Examples: [47604139170](https://github.com/nirzaf/AuditSphere/actions/runs/47604139170/job/145939213618) and [47582319995](https://github.com/nirzaf/AuditSphere/actions/runs/47582319995/job/145869851018). The host guard requires free capacity of at least the larger of 5 GiB and three times the live database volume footprint. Verify the target filesystem, live and retained material, and the actual available bytes with the authorized operator. If capacity needs reclaiming, use the approved retention policy and protect the current release, verified predecessors and recovery copies. Do not rerun until capacity is confirmed; do not weaken the under-lock guard. |
| Build stops without a job log | [47670039623 attempt 1](https://github.com/nirzaf/AuditSphere/actions/runs/47670039623/job/146146856424). Record run/attempt, timestamps, last available step and artifact availability. Obtain available provider or existing diagnostic evidence before changing compiler or timeout settings. A similar elapsed time does not establish the same cause. |
| API shard hits its RSS ceiling | [47637638314](https://github.com/nirzaf/AuditSphere/actions/runs/47637638314/job/146045447176). Inspect the specific shard receipt, process-tree RSS and collection isolation. Keep the guard and inventory intact; use exact-source verification after a justified fix. The original shard-027 incident was corrected and verified in [47659365080 attempt 2](https://github.com/nirzaf/AuditSphere/actions/runs/47659365080/attempts/2). |
| Browser retry passes, or evidence download fails | [Browser timeout](https://github.com/nirzaf/AuditSphere/actions/runs/47659365080/job/146114278595) and [historical artifact 404](https://github.com/nirzaf/AuditSphere/actions/runs/47091680985/job/144230863390). Retain the failed attempt and diagnose the precise state/available artifacts. A green retry does not explain a timeout. Missing evidence is a blocked release gate, not a reason to bypass it. |

## Rollback and recovery

1. If the result is uncertain, stop dispatching. Reconcile the authoritative deployment journal, exact-source receipt and currently healthy runtime through the authorized operator path.
2. If rollback is warranted and authorized, use the existing environment-specific procedure from the deployment index. Verify the predecessor's image digests, database compatibility and required recovery copies before selecting it. Retain the failed attempt and its evidence.
3. An application image rollback is not a database downgrade. If the schema or data requires recovery, use only the approved [production guidance](operations/auditsphere-deployment-guide-production-current.md) and [PostgreSQL upgrade runbook](operations/auditsphere-operations-runbook-postgresql-major-upgrade.md), with the correct authorization and restore evidence. The [development restore drill](operations/auditsphere-operations-runbook-restore-drill.md) is local-only and is not proof of an isolated or live production restore.
4. After any authorized recovery, independently verify expected revision/images, migration/schema, health and applicable signed-in checks. Report the outcome and what remains unverified.
