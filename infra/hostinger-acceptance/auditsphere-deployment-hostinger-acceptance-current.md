# Hostinger acceptance deployment

For a new customer tenant, start with the [CLI setup runbook](../../docs/operations/auditsphere-operations-runbook-client-tenant-microsoft365-current.md) and [configuration inventory](../../docs/operations/auditsphere-operations-reference-microsoft365-configuration-current.md). They explain Entra registrations/consent, certificates, exact SharePoint grants, email authorization/DNS, worker activation and rotation. This guide's dated observations are acceptance history, not new-customer verification. Current base Compose narrows API credentials to six read-only capability mounts. Prepare protected empty capability directories before approved API recreation; inspect actual mounts before staging privileged keys, since older containers can retain the parent mount. The [isolation example](m365-isolation.override.example.yaml) remains available for older base revisions. Microsoft's current Exchange RBAC recommendation and AuditSphere's legacy mail-verifier compatibility limit are documented in the new runbook.

## Approved unattended GBS beta policy

The 30 November 2026 owner decision supersedes earlier software deployment approval, backup, restore and data-preservation gates for **only** `https://audit.steaudit.com`, Hostinger Compose project `auditsphere-gbs-beta`, and its enrolled PostgreSQL 19 `auditsphere` database. [The target record](beta-target.json) binds the machine, original cluster and volume, and installed Compose files. The separate retained-data stack and all professional, tenant, provider, legal and production obligations keep their respective controls.

### Entry points and release evidence

- An authorized change pushed to `master` enters [Hostinger acceptance images](../../.github/workflows/hostinger-acceptance-images.yml) after that commit's trusted fast CI. The beta lane reuses exact-source build artifacts when available and verifies immutable image provenance, deployment readiness and runtime health. Full regression runs on its scheduled/manual lane and for owner-designated high-risk changes; its status is recorded separately from each low-risk beta rollout. Pull requests have no deployment access. Check for a live matching run first.
- Set the environment variable `AUDITSPHERE_BETA_HOLD=true` before a held push. A no-deployment gate reads this protected environment variable before image builds. While held, the run reports `NO_DEPLOYMENT`, skips image publication and the deployment job, and creates no GitHub deployment record. The transport-only check also uses the environment without creating a deployment record. The rollout helper independently fails closed if called while held. A root-owned `private/beta-release/HOLD` on the enrolled host fences queued or direct rollout requests. Remove the applicable hold only on owner instruction.
- For an explicit release with no matching live run, use:

  ```bash
  git fetch origin master
  gh workflow run hostinger-acceptance-images.yml --ref master -f source_sha="$(git rev-parse origin/master)"
  ```

- The lane joins exact-source CI, starts a missing CI run for repair, and reuses existing immutable image manifests. If GitHub's SHA filter returns no matching run, the resolver also checks the workflow's 30 most recent runs for the same trusted repository, master branch and source. It uses the selected CI run metadata to locate the retained build artifact. Docs-only changes can return `VERIFIED_NO_OP` after matching the runtime inputs and checking live images and health. A docs change that cannot be shown equivalent takes the normal build path. Task cards bundled by the API count as runtime inputs.
- Read the run's `hostinger-beta-receipt-<run>-<attempt>` artifact for requested and observed source, image references, migration, reset, health, smoke outcome and attributed timing. Real-user acceptance is performed on beta. Record the exact source and observed outcome separately. Fast CI success alone has no production or professional meaning.
- The run summary links the exact candidate's [improvement notes](../../docs/operations/auditsphere-operations-tracker-beta-release-notes-current.md) and records the verified outcome. Use the receipt to distinguish the requested and observed source when the run verifies a no-op.

### Enrolled transport and recovery

The production beta workflow reaches Hostinger through `beta-ssh.steaudit.com`. The dedicated Cloudflare Tunnel routes only to `ssh://127.0.0.1:2226`. The Access app uses a Service Auth policy scoped to the AuditSphere GitHub beta service token. GitHub stores that token as `AUDITSPHERE_ACCESS_CLIENT_ID` and `AUDITSPHERE_ACCESS_CLIENT_SECRET` in the master-only `hostinger-production-beta` environment. The separate `AUDITSPHERE_BETA_DEPLOY_KEY` authenticates the SSH account. The workflow downloads the SHA-256-pinned cloudflared build used by the Garrison deployment and verifies the Hostinger host key pinned under the Access hostname in `AUDITSPHERE_BETA_KNOWN_HOSTS`. Keep the administrator key and Garrison credentials outside this environment. The workflow has no direct SSH fallback.

The [host configuration](beta-ssh/) supplies a loopback-only SSH daemon, the forced command, exact sudo rules, and the dedicated tunnel service. Install the SSH public key in root-owned `/etc/auditsphere-beta-ssh/authorized_keys` with the `restrict` option. Give the deployment account a root-owned empty home and no membership in privileged groups. The only accepted operations are the JSON rollout request on standard input and the read-only `probe` command. Install the tunnel credential as root-readable `/etc/auditsphere-beta-ssh/tunnel-token`. Test the SSH configuration and sudoers before starting the dedicated services. The existing administrative SSH service stays separate.

The rollout job retries an OpenSSH banner timeout once after rechecking the exact master commit. A connection loss after the remote command starts is handled through the canonical repair workflow and receipt verification.

Run a transport-only check without building or deploying:

```bash
gh workflow run hostinger-acceptance-images.yml --ref master -f transport_check=true
```

The probe checks the live enrolled target, denies unauthenticated Access and an unapproved SSH key, and verifies that the forced command rejects an arbitrary command. For transport rollback, set the beta deployment hold and stop the two dedicated units from the independently pinned administrative session. The application stack and its proxy do not depend on these units.

Install the checked-in `deploy_hostinger_beta.py` and `hostinger_image_manifest.py` into the root-owned helper directory, and the target JSON into the stack's private release directory. Run the helper's administrative `--preflight` before the first request and after host-side configuration changes. Compare deployed helper hashes to the reviewed source. This bootstrap uses the existing pinned administrative path, separate from the workflow key. Verify the actual account restrictions and host pin before enabling unattended rollout.

The helper checks current master before changing the target, verifies the enrolled live cluster and mounts, pulls missing digests before stopping services, and clones only the dedicated PG19 volume when a migration bundle changes. It migrates the candidate copy while preserving the predecessor volume, the installed proxy, protected configuration and unrelated mutable volumes. It restores the predecessor image and database on a failed rollout. The narrowly recognized fiscal-calendar data incompatibility can select a new empty beta volume only when the deployed configuration binds an authorized bootstrap administrator and the copied data confirms the diagnosed violation. Other migration errors fail closed for repair. Leave all external-effect workers inactive. Keep an explicit record of any beta reset or volume switch.

The enrolled beta API sets `WorkflowExperience__Enabled=true` in its root-owned `compose.transferred-images.json` override. It enables My Work, reviewed task plans and PBC pack preparation under the existing roles. Verify the effective value and updated fingerprint in the enrolled target record before the normal rollout. After deployment, open My Work in a staff browser and verify that the task views load. `WorkflowReminders` remains off and external effects retain their existing controls. The shared Compose and retained-data settings keep their own defaults.

### API image build

Fast CI retains its verified Linux API publication with the Angular browser assets already included. The beta image job checks the successful master run, exact SHA and attempt, and the GitHub artifact SHA-256 before packaging those bytes in the Docker runtime stage. A missing or rejected publication falls back to the source build. The image manifest and live rollout checks apply to either path.

### Migration image build

Fast CI also packages the Linux x64 EF migration bundle from the verified Release assemblies. The beta migration image checks the same run, source, attempt and artifact digest before copying the bundle into its runtime stage. A missing or rejected bundle uses the existing Dockerfile source build. Both paths run the same EF migrator with the deployment connection and keep migration success and health checks in the rollout gate.

### Timing baseline

For the Worker, fast CI publishes the compiled Linux output and retains it for the successful master attempt. The image job verifies the artifact digest and runtime files before building the runtime image. If the publication is unavailable, the job uses the existing verified Release build and publishes it in Docker.

The last directly comparable pre-lane run measured about 30 minutes from fast CI creation to completion, with 26 minutes 40 seconds in the .NET Release producer. Image publication followed in about four minutes, with API and migration jobs taking around 80 seconds and the worker job taking 2 minutes 42 seconds. These are observed durations for the 29 November 2026 exact-source runs and omit any target rollout. Measure the new lane separately. Existing bounded compiler settings and all essential checks remain in place. The lane eliminates rebuilds for verified exact-source retries and skips the compile swap setup for the prebuilt worker path. See [fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46289517182) and [image publication](https://github.com/nirzaf/AuditSphere/actions/runs/46292302377).

## Historical source verification and release boundary (2026-11-26)

The verified current `master` candidate is `ba6c2fb5083b5bb020b88ffe817cb2298996c5a5`; `origin/master` matched at observation. Exact-source fast CI [45755904221](https://github.com/nirzaf/AuditSphere/actions/runs/45755904221), image publication [45758769834](https://github.com/nirzaf/AuditSphere/actions/runs/45758769834), and full release verification [45755939166](https://github.com/nirzaf/AuditSphere/actions/runs/45755939166), attempt 1, passed. Full verification reported Domain 2,076/2,076, API 444/444, Chrome/PostgreSQL E2E 351/351, and the complete Angular specs and production build; zero failures or skips. Evidence is retained under `.local/autonomous/evidence/release-ba6c2fb5-20261126/`.

The image manifest SHA-256 is `f0a6ac62516e64a09ea8beeeb8002e1d5d08d7ef18bade5b1c4e57c206d9681b` (artifact digest `sha256:1547f2cba34518f9fdc1e18a91e821bf95864e757394ea7056b428d17c7954e9`). Exact immutable pins are:

- API: `ghcr.io/nirzaf/auditsphere-acceptance-api:ba6c2fb5083b5bb020b88ffe817cb2298996c5a5@sha256:4d6912ca6b03d6ebf25687214afb9b8e3a33fbdbbf5bd6ad0ae6b8bbd2d60066`
- Worker: `ghcr.io/nirzaf/auditsphere-acceptance-worker:ba6c2fb5083b5bb020b88ffe817cb2298996c5a5@sha256:11c43e4ba7670f34717833ade3bc9b7e7e26dc1199e8681ad58c9efe3ab67027`
- Migrations: `ghcr.io/nirzaf/auditsphere-acceptance-migrations:ba6c2fb5083b5bb020b88ffe817cb2298996c5a5@sha256:dfc92ec9443204752501c4251c75f7dc1bd5ad6a6d148e599c6dd627ae1d1724`

This candidate is **not recorded as deployed**. The latest recorded GBS beta readback remains the 2026-11-24 deployment at `https://audit.steaudit.com`, source `fb0697b1f188d7d41c3ff16acc78ed245d53ebd1`, PostgreSQL 19.0, 329 applied migrations; its receipt is linked below. At the 2026-11-26 check, public readiness returned HTTP 200 `Healthy`, but authenticated application acceptance was not verified. No Hostinger deployment workflow or protected GitHub deployment environment was present, and fresh quiesced backup/independent restore evidence was unavailable. Deployment remains `BLOCKED_EXTERNAL`; CI and image publication do not constitute a deployment receipt or application acceptance. See `.local/autonomous/evidence/release-ba6c2fb5-20261126/release-review.json`.

## GBS beta deployment readback (2026-11-24)

The public beta at `https://audit.steaudit.com` was verified at source `fb0697b1f188d7d41c3ff16acc78ed245d53ebd1`. The `auditsphere-gbs-beta` Compose project used PostgreSQL 19.0 on its own volume with 329 applied migrations. HTTPS readiness and GBS Entra sign-in succeeded, and the initial firm-wide AuditSphere Administrator grant was read back. The previous AuditSphere database was retained. The deployment receipt is recorded in `.local/autonomous/evidence/hostinger-release-fb0697b1-gbs-beta/public-beta-admin-verified-receipt.json`.

GitHub reported zero configured deployment environments during the 2026-11-24 review. A manual workflow for this beta needs a protected GitHub Environment, a verified target and host key, and the beta's reviewed Compose deployment procedure. The retained-data acceptance procedure below concerns a separate stack and volume.

## Historical retained-data preflight and automation review (2026-11-23)

- **FAST_ITERATION:** inactive until an explicitly authorized disposable Hostinger VM and resettable volume are identified. Gmail and the current account inventory did not map another VM to this task. The production VM's SSH identity and pinned host key were verified for read-only access; that does not establish a protected GitHub deployment environment or authorize a fast path.
- **PROTECTED_RELEASE:** requires current-source fast/full/image gates, immutable images, fresh quiesced database/catalog and actual mutable-volume/configuration/credential/overlay backups, independent restore rehearsal, approved maintenance/recovery targets, least-privilege roles, runtime guards and authenticated acceptance. Green CI alone does not authorize deployment.
- **Candidate observed on 2026-11-23 (historical):** `d59d6be05e30a6dc84f146ee3861cf0ec994d8e6`. Docs-only fast run [45170320366](https://github.com/nirzaf/AuditSphere/actions/runs/45170320366) passed in 101s with three actual checkouts; application builds correctly skipped. Image run [45171439332](https://github.com/nirzaf/AuditSphere/actions/runs/45171439332) passed in 71s with four actual checkouts. Manifest SHA-256 `6105dc708eca2d78c4a3a1db8e7b8e20594d3b02dc816130922f6e56afc0e240`. Immutable pins:
  - API: `ghcr.io/nirzaf/auditsphere-acceptance-api:d59d6be05e30a6dc84f146ee3861cf0ec994d8e6@sha256:dbbbf318e7f7f1761f646dcf4c482cc79a8b0d5d3cb982b766c53359e6f8dc08`
  - Migrations: `ghcr.io/nirzaf/auditsphere-acceptance-migrations:d59d6be05e30a6dc84f146ee3861cf0ec994d8e6@sha256:1e0d6162792d0e318f3542467266f563239057a48d0b2957b1afe699ab25cb78`
  - Worker: `ghcr.io/nirzaf/auditsphere-acceptance-worker:d59d6be05e30a6dc84f146ee3861cf0ec994d8e6@sha256:2549543a9a280fe3b8a5a42e878ba1e3b412bb231462a81c347f12a356d67bf3`
- **Exact full release:** run [45171994342](https://github.com/nirzaf/AuditSphere/actions/runs/45171994342), attempt 1, PASS for d59; requested/resolved/workflow and all eight checkouts match. Angular 2,138/2,138 (200 files), Domain 2,071/2,071, API 441/441 (35 shards), Chrome/PostgreSQL E2E 351/351; zero failures/skips; 6,425s wall. Proof `.local/autonomous/evidence/pg19-role-bootstrap-followup-20261123/ci-d59d6be0-full-20261123/full-terminal-review.json` (SHA-256 `cf7f9ab1c6121d693bd268bb285bfbb604ca8065ba17107a104442a4d6d89017).
- **Pinned synthetic rehearsal:** PostgreSQL 19.0 initialized 392 tables and applied 329 migrations; defaults observed as `io_method=worker`, JIT off and LZ4. Runtime role had no elevated flags; internal API became Healthy; independent cleanup found no containers, volumes or networks. Synthetic data only, no Hostinger mounts/credentials or retained data. Not restore proof. Evidence `.local/autonomous/evidence/pg19-image-rehearsal-d59d6be0-internal/attempt-01/result-review.json` (SHA-256 `e6859c325d0a3a0779e881483aaf60bc5bd58e2f74109cf3176e0719d45d67a5).
- **Predecessor:** `59abbeb007b96f6b4ab8a8c094c2b588463d74e4` passed its own fast/images/full and synthetic rehearsal; it is not current d59 verification. Intervening `fe9c3f0f` fast pass is also historical only.
- **Hostname observation on 2026-11-23:** public and direct-origin `/health/ready` returned 200 for `https://audit.steaudit.com`; `crm.steaudit.com` returned 525 because the observed Caddy config had no `crm` site block. This is historical; Cloudflare Full (strict) was unchanged at that observation. No authenticated browser acceptance was recorded. Do not weaken TLS, alter DNS or restore the retired route as a workaround.
- **Hostinger retained-data baseline and PG19 preflight (read-only, observed 2026-11-23 14:57Z):** strict pinned SSH to VM `1304586` confirms PG `18.6` on mutable RW volume `auditsphere-acceptance_postgres_data`; database is 40,883,903 bytes, with 392 public tables and 327 EF migrations. Three idle client sessions remain; it is not quiesced. Only login is the elevated `auditsphere` superuser; runtime/migrator roles are absent. The exact repository preflight ran in both connectable databases and found no invalid newline identifiers or `btree_gist` GiST `inet`/`cidr` index candidates; it returns `REVIEW_REQUIRED` and `cutoverQualified=false`. Provider backups listed are Nov 20 and Nov 13 only. Docker Manager cannot inventory this VM (`VPS:2044`); strict SSH works through the provider address. No production mutation. Evidence `.local/autonomous/evidence/pg19-hostinger-live-readonly-20261123T145823Z/live-readonly-preflight.json`.
- **Pipeline timings (observations, not controlled before/after):** d59 docs-only fast 101s, images 71s, full 6,425s. Earlier exact fast 1,554s, cached image critical path 36s, full 5,221s are different candidates. Job times overlap; deployment time is unmeasured. Do not reduce the complete suite or raise parallelism on this evidence alone.
- **Release status at the 2026-11-23 observation:** fresh quiesced database/catalog and actual mutable-volume/configuration/credential/overlay backups, independent restored-copy rehearsal, approved RPO/RTO/maintenance/rollback, protected deploy path, live runtime/migrator role proof, genuine D-OV04, runtime/cleanup guards and authenticated Chrome/public HTTPS acceptance remain open. Production was observed at PG18.6 at 14:57Z. Preserve overlays, credentials, access and stopped mail worker; never point PG19 at PG18 files.

## PostgreSQL 19 data boundary

The checked-in Acceptance Compose pins the official PostgreSQL `19.0-alpine3.24` image by its
immutable multi-platform OCI index digest
`sha256:8b0ff4cdf221f0c53d7fcda681d3b461be725c492cd881c5ec9c0ad25023f188`. It sets
`PGDATA=/var/lib/postgresql/19/docker` and runs a guard before the official image entrypoint. The Compose service explicitly passes `command: ["postgres"]`; [Docker Compose ignores the image's default command when a custom entrypoint is set](https://docs.docker.com/reference/compose-file/services/#entrypoint). The guard
allows an empty volume or an existing PostgreSQL 19 cluster at that exact path. It refuses to
initialize PostgreSQL 19 when it finds a PostgreSQL 18 or legacy cluster elsewhere in the mounted
volume. A changed image tag or `PGDATA` is **not** a major-version migration. Preserve the existing
volume and the previous working image until a copied-data rehearsal and verified recovery path
complete; never point PostgreSQL 19 at PostgreSQL 18 data files. Follow the [major-version upgrade
runbook](../../docs/operations/auditsphere-operations-runbook-postgresql-major-upgrade.md) and
inspect the actual Docker volume and mounts before any maintenance. No existing Acceptance volume
has been migrated by changing this Compose file.

### Database credentials and service roles

The PG19 candidate keeps the `auditsphere` bootstrap superuser inside the database container. The
one-shot migration service connects as `auditsphere_migrator`; the API and every worker connect as
`auditsphere_runtime`. Only the database service receives the bootstrap, runtime and migration
password variables. Do not copy `POSTGRES_PASSWORD` into an application service or use the
bootstrap login from the API or workers.

`postgres-role-bootstrap.sh` creates the two non-superuser logins, removes `PUBLIC` schema-creation
access, makes the migration role own the application schema, and gives the runtime role only table
DML, sequence usage/select, function execution and type usage. Before any role DDL it refuses servers
other than PostgreSQL 19; after grants it validates role attributes, both directions of role
membership, database/schema ownership, the `PUBLIC` schema ACL and effective grants on existing tables
and sequences. It
also sets corresponding default privileges for objects created by the migration role. PostgreSQL
applies defaults from the current object-creating role, not from its memberships; see the official
[`ALTER DEFAULT PRIVILEGES`](https://www.postgresql.org/docs/19/sql-alterdefaultprivileges.html),
[privileges](https://www.postgresql.org/docs/19/ddl-priv.html) and
[`CREATE EXTENSION`](https://www.postgresql.org/docs/19/sql-createextension.html) references.
The roles use SCRAM authentication and neither service login can create roles/databases, replicate,
bypass row security or assume the other login. Runtime has no schema `CREATE`, `TRUNCATE` or
`SET ROLE` grant. `scripts/db/tests/verify_postgres_role_bootstrap.sh` verifies bootstrap reruns,
new and pre-existing object grants and runtime denials using a disposable PG19 database; the full
release workflow executes it in the API matrix job's isolated PG19 service. This is role-boundary
verification, not production data restore or release acceptance.

Set three independent high-entropy, shell-safe values in the protected mode-`0600` `.env` file:
`POSTGRES_PASSWORD`, `AUDITSPHERE_MIGRATOR_DB_PASSWORD` and
`AUDITSPHERE_RUNTIME_DB_PASSWORD`. Hex-encoded 32-byte random values avoid semicolons and whitespace
in Npgsql connection strings. Never reuse a value or place one in the repository, chat or command
history. The init script runs automatically only while initializing an empty PGDATA. On a restored
PG19 target, an operator must apply it explicitly before restoring or migrating; never run it
against the live PG18 source. The live Hostinger PG18.6 superuser credential and roles remain
unchanged until a separately authorized cutover.

Azure is reserved for Microsoft Entra and SharePoint integration. Azure database resources and
their existing Bicep templates are outside this deployment scope and remain unchanged.

## Required owner configuration

Before startup, create an Entra confidential-client application for the acceptance tenant and
register `https://audit.steaudit.com/signin-oidc` as its web redirect URI. Keep its client secret
in a protected server-side `.env` file; never put it in this repository or chat. The first
administrator must be an existing user in the same tenant. Generate the bootstrap proof hash
using the application's approved setup procedure and place it in `.env` alongside the tenant,
application, administrator object, firm and installation IDs. Use fresh synthetic identifiers
and data only.

## Candidate deployment outline (requires a fresh target preflight)

This is a manual candidate procedure, not a verified routine deployment or automated Hostinger
workflow. Before using it, verify the exact VPS, project, mounted volumes, data classification,
host key, protected credentials and deployment authority. For the retained-data host, complete the
protected-release gates above; never infer a disposable target from the Compose project name.

Run commands from `/opt/auditsphere/repo/infra/hostinger-acceptance` on the VPS. The deployment
operator must first install Git and Docker Compose if unavailable, create `/opt/auditsphere` with
owner-only access, and check out the approved source revision there. Do not run OS upgrades or
restart the VPS as part of this deployment.

For a successful partial fast-CI rerun, an image build may reuse the earlier
Release artifact only when both attempt records prove the same successful
.NET producer execution and upload window for the exact current source. The
artifact manifest must still verify the original producer attempt and digest.
If that evidence is missing, rerun all CI jobs on the exact candidate before
trying the image workflow again; do not substitute an artifact from another
commit or workflow.

Before an upgrade, verify the exact candidate's fast CI, full release contract and immutable image checkouts/digests, then its restored-copy migration rehearsal and independently checked cleanup. Revalidate the live baseline before a source/image-bound plan and preflight are used. A release containing Administrator oversight history also requires the actual retention and independent-history-reviewer policy recorded for that rollout; a technical pass supplies neither policy nor professional EQR approval. Current implementation retains this history without automatic expiry, blocks modification/deletion/truncation and restricts history reading to current firm-wide Staff Administrators. Finite disposal or additional reviewer access requires implementation and verification before adoption.

The storage layout below is the checked-in provisioning configuration, not proof of an existing server's volume backing. Inspect actual container mounts and Docker volume driver options before every backup; existing named volumes can retain earlier options. Quiesce the relevant application writers for the final database dump/catalog and capture all actual mutable volume contents, mounted credentials, private configuration and overlays. Preserve prior images and existing access. Do not assume that backing up only the storage image covers every active mount, or recreate existing volumes to make them match the template. Rehearsal backups are separate from final cutover backups.

The acceptance deployment has one 30 GB ext4 filesystem mounted at `/opt/auditsphere/storage`.
Its PostgreSQL, data-protection, PBC staging and release-checkpoint bind volumes all live there.
The filesystem is backed by `/opt/auditsphere/auditsphere-acceptance-storage.img`, so the data
area has a hard 30 GB capacity while retaining the VPS's existing root filesystem and Docker
data layout. The image file is preallocated to reserve the requested host capacity.

Create and mount the storage filesystem once, before starting Compose:

```bash
sudo install -d -m 0700 /opt/auditsphere/storage
sudo truncate -s 30G /opt/auditsphere/auditsphere-acceptance-storage.img
sudo chmod 0600 /opt/auditsphere/auditsphere-acceptance-storage.img
sudo mkfs.ext4 -F -m 0 /opt/auditsphere/auditsphere-acceptance-storage.img
sudo fallocate -l 30G /opt/auditsphere/auditsphere-acceptance-storage.img
sudo mount -o loop /opt/auditsphere/auditsphere-acceptance-storage.img /opt/auditsphere/storage
sudo install -d -o root -g root -m 0700 /opt/auditsphere/storage/postgres
sudo install -d -o 1654 -g 1654 -m 0700 /opt/auditsphere/storage/{data-protection,pbc-staging,release-checkpoints}
```

Persist the mount across restarts by adding this exact line to `/etc/fstab`, then verify it with
`findmnt /opt/auditsphere/storage` and `df -h /opt/auditsphere/storage`:

Run `fallocate` after `mkfs.ext4`; formatting the image can discard preallocated blocks.

```text
/opt/auditsphere/auditsphere-acceptance-storage.img /opt/auditsphere/storage ext4 loop,defaults,nofail 0 2
```

1. Create `.env` with `umask 077` and mode `0600`. Set `RELEASE_TAG` to the full source commit,
   independently generated `POSTGRES_PASSWORD`, `AUDITSPHERE_MIGRATOR_DB_PASSWORD` and
   `AUDITSPHERE_RUNTIME_DB_PASSWORD`, `FIRM_ID`, `INSTALLATION_ID`, `BOOTSTRAP_PROOF_HASH`,
   `IDENTITY_TENANT_ID`, `IDENTITY_CLIENT_ID`, `IDENTITY_CLIENT_SECRET`,
   `INITIAL_ADMIN_OBJECT_ID`, and a positive `DEPLOYMENT_EPOCH`. For dedicated new-client sites,
   set `CLIENT_SITES_ENABLED=true` (the default) and an explicitly approved UTC
   `CLIENT_SITES_CLIENTS_CREATED_AFTER` boundary. Do not backdate the boundary to include existing
   clients. Configure `CLIENT_SITES_CLIENT_ID`, `CLIENT_SITES_SITE_HOST`,
   `CLIENT_SITES_CUSTODIAN_OBJECT_ID`, and `CLIENT_SITES_ADMINISTRATOR_USER_ID`; place the
   dedicated provisioner certificate/key and separate directory-reader certificate/key under their
   respective protected host directories. On an existing installation, verify that the API no
   longer mounts the parent credential directory before staging the privileged provisioner key;
   use the reviewed API-only recreation procedure first if needed. Leave capability configuration incomplete until the
   exact Entra permissions and site policy are approved. Use synthetic values only. Before any
   API startup or recreation, create all six protected capability directories, including empty
   directories for disabled capabilities, using the [host setup procedure](../../docs/operations/auditsphere-operations-runbook-client-tenant-microsoft365-current.md#5-configure-the-customer-host).
   Missing host directories refuse startup; older containers keep their mounts until recreated.
2. Build the three `linux/amd64` images from the approved source commit using the GitHub Actions
   workflow `Hostinger acceptance images`. It publishes them to private GitHub Container Registry
   packages. On the VPS, authenticate Docker to `ghcr.io` with a GitHub token that has only
   `read:packages` access. Enter the token at the VPS terminal prompt and keep it out of
   `.env`, source control and shell history. Verify the retained image manifest against
   the approved source SHA, image workflow run, attempt and manifest JSON SHA-256:

   ```bash
   python3 scripts/release/hostinger_image_manifest.py verify --manifest "$image_manifest" \
     --manifest-sha256 "$approved_manifest_sha256" --repository nirzaf/AuditSphere \
     --source-sha "$approved_source_sha" --run-id "$approved_image_run_id" \
     --run-attempt "$approved_image_run_attempt" --emit-references
   ```

   Copy the verified `api`, `worker` and `migrations` values into `API_IMAGE`,
   `WORKER_IMAGE` and `MIGRATIONS_IMAGE`. Keep `RELEASE_TAG` equal to the approved source
   SHA for mail evidence. Run `docker compose config -q` and compare the sanitized rendered
   model using `Test-DeploymentBindings.ps1 -Mode Verify` with the same manifest file,
   digest, run and attempt. This verifies declarations while deployed runtime acceptance
   remains separate. An authorized operator can pull the pinned images with
   `docker compose --profile migration pull` after the deployment prerequisites are met.
3. Start only PostgreSQL, wait for its healthy status, then run the one-shot migration job:
   `docker compose up -d db`; `docker compose --profile migration run --rm migrate`.
   Application containers never apply schema changes at startup.
4. Start the API, three core workers and isolated client-sites worker with
   `docker compose up -d api worker-general worker-processing worker-records worker-client-sites`.
   The isolated worker starts with no shared credential mount. Its existing binds allow Docker
   to create missing host directories; absent certificate files or rollout configuration produce
   a blocked heartbeat and no provisioning. Prepare those directories with protected ownership
   before staging credentials. The API's six binds separately refuse missing directories. The same explicit cutoff is passed
   to the API and optional `worker-pbc`, which refuse shared-site folder creation for an eligible client
   until its dedicated site is verified. Verify the worker state in the
   Administration client-sites panel. Verify the API logs and `http://127.0.0.1:18080/health/ready`
   locally on the VPS before changing DNS or Caddy.
5. Add the Caddy site block from `Caddyfile.audit.steaudit.com` to the existing host Caddyfile.
   Back up that file first, validate the complete config with `caddy validate`, then reload Caddy.
   Do not replace the existing Caddyfile or modify any existing site block.
6. Add a Cloudflare proxied `A` record `audit` → `72.62.252.165`, then verify HTTPS and the Entra
   sign-in flow in a browser. Ensure Cloudflare's origin mode is Full (strict) so the Caddy
   certificate is validated.
7. For a newly provisioned, isolated synthetic acceptance target only, bootstrap the initial firm
   administrator through the application's proof-backed setup flow. Confirm only synthetic records
   are present. Do not apply this step to the identified retained-data VPS.

## Microsoft 365 capability setup

Microsoft 365 is configured capability by capability. OIDC sign-in, tenant consent, a Graph
application permission, a SharePoint site grant, library access, mail transport and AuditSphere
workspace activation are separate states. Never set the saved Mail or Records setup draft to
Configured as a substitute for external verification.

### Acceptance deployment observation (2026-10-10)

The deployed `Administration → Microsoft 365 → Tenant connection` page and Hostinger web terminal
were inspected read-only. Sign-in was Enabled and Verified. The tenant connection showed Consent
Required, no recorded attempt, and directory verification `NOT_VERIFIED`. The `Sites.Selected`
capability was Enabled but Not Verified; its site URL, site ID, drive/library ID and root folder ID
were blank. Directory reading, outbound mail, user provisioning, guest invitations and group
membership were Disabled. Mail and Records setup drafts were Not Configured. No client or
engagement workspace intents were present.

The current Entra registration page for the selected-site app showed tenant consent for
`Sites.Selected` and delegated `User.Read`. That consent is not an exact SharePoint site grant and
does not prove access to a library or root folder. The Directory Reader registration listed
`User.Read.All`, but the portal did not show a tenant grant for it. The Mail registration listed
`Mail.Send`, but the portal did not show a tenant grant for it. The Administration registration
showed all three application roles (`User.Create`, `User.Invite.All`,
`GroupMember.ReadWrite.All`) granted; this combined identity does not meet the current
one-role-per-app policy and must remain disabled until split. The server `.env` inspection found no
M365 capability key names, and a file-name-only search under `/opt/auditsphere` found no PEM, CRT
or key files. No secret values were displayed. Therefore the acceptance server had no usable Graph
capability credentials at this observation. No Graph capability or external effect was enabled
by this inspection.

### Portal and SharePoint follow-up (2026-10-10)

A later read-only Entra review showed tenant admin consent on the dedicated Directory Reader
`User.Read.All` application permission and the dedicated Mail `Mail.Send` application permission.
A dedicated Guest Invitation registration was created with `User.Invite.All` as its only
application role (plus delegated `User.Read` for sign-in), and Entra confirmed tenant-wide admin
consent. These portal grants do not enable the corresponding AuditSphere capabilities. The page
still showed the tenant connection as Consent Required with no recorded attempt and directory
verification `NOT_VERIFIED`. Directory reading, mail, user provisioning, guest invitations and
group membership were Disabled. The saved Mail and Records setup drafts remained Not Configured,
and no client workspace intents existed.

The tenant-connection page explicitly showed `BLOCKED_EXTERNAL: configure the separately approved
consent identity and fixed callback`; the Connect action was not available, so the nonce-bound
handshake has not begun. A read-only check in the Hostinger terminal confirmed that the deployment
`.env` exists, but no M365 configuration-key names or capability enable flags are present. A
file-count check under `/opt/auditsphere/storage/m365-credentials` found no PEM, CRT or key files.
No values were read, and no server setting or credential was changed. This identifies the immediate
blocker: the consent app ID/enablement and its certificate-backed credential are not configured on
the server. The fixed callback settings are present in the repository Compose definition; the live
handshake remains unstarted.

The group-membership registration is prepared in Entra but is not registered: Microsoft displays
its Platform Policies assent on the final Register action, which remains a user hand-off. The
existing Administration registration still carries `User.Create`, `User.Invite.All` and
`GroupMember.ReadWrite.All` together. Do not enable it or remove roles until the dedicated group
registration is registered, has only `GroupMember.ReadWrite.All`, and its tenant consent is
verified; then leave the old registration with `User.Create` only.

SharePoint Admin Center confirmed an existing synthetic development site and an empty workpapers
library; a separate same-tenant site is available as the negative control. No new site was created.
The target and library were saved as the selected-resource draft using the App mediated profile
(revision 4, state `VALIDATING`). The latest selected-site result is `BLOCKED_EXTERNAL` with
diagnostic `selected-resource-draft-edited`; AuditSphere application consent still reads `REQUIRED`.
The user authorized granting `write` only to the selected site and a single disposable file
create/read/delete probe, plus verification that access to the unrelated control site is denied.
Neither the grant nor the probe has run because the selected-site certificate is not installed and
the app is not configured on the server. The SharePoint tenant consent for `Sites.Selected` does
not itself authorize a site.

No M365 credential or capability flag was installed or enabled on the VPS during this follow-up.
The checked `.env` contained no M365 key names or enable flags, and the configured credential store
contained zero PEM, CRT or key files. No values were displayed or changed. The repository Compose
wiring remains disabled by default and has not been confirmed deployed to the VPS.

### Follow-up: Selected Site credential provisioned (2026-10-10)

With the owner's explicit authorization, a dedicated RSA certificate was created on the VPS for the
Selected Site app. The private key remains in the VPS credential store with owner/group-only read
permissions for the API identity; only the public certificate was uploaded to the matching Entra app.
The protected `.env` now contains that non-secret app ID and the separate control-site URL. The
Selected Site enablement flag remains off; no capability was enabled and no service was restarted.
Certificate contents, IDs and exact tenant resource URLs are intentionally omitted.

A read-only inspection of the current API container found no `/run/auditsphere/m365` mount and no
Selected Site app ID or certificate-path environment setting. The checked-in Compose file declares
the mount and settings, but the running container is not using that configuration. Recreating the
API container from the current Compose configuration requires separate owner approval. The service
was left untouched, the capability flag remains off, and the credential is not runtime-available.

No exact-site permission or test file has been created. Microsoft Graph's site-permission creation
API requires `Sites.FullControl.All` for the grant operation. The Selected Site app was not given
that tenant-wide permission; the grant must use a separately approved administrator mechanism.
Until that exact `write` grant exists, the disposable create/read/delete probe and denial check at the
unrelated control site cannot run. AuditSphere remains `BLOCKED_EXTERNAL` for this capability.

### Follow-up: directory mutation permission split (2026-10-11)

The owner authorized registering and consenting to three one-role identities and removing the two
extra roles from the former combined Administration registration. The Entra API-permission pages
now show:

| Registration | Application permission | Entra consent |
|---|---|---|
| `AuditSphereOps Development Administration` | `User.Create` only | Granted |
| `AuditSphereOps Acceptance Guest Invitation` | `User.Invite.All` only, plus delegated `User.Read` | Granted |
| `AuditSphereOps Acceptance Group Membership` | `GroupMember.ReadWrite.All` only, plus delegated `User.Read` | Granted |

For the former combined app, `User.Invite.All` and `GroupMember.ReadWrite.All` were removed from
configured permissions and their leftover tenant grants were revoked. The group registration was
created and tenant consent was granted. This completes Entra permission separation; it does not
configure role-specific credentials on the VPS. A fresh AuditSphere page observation still shows
the consent attempt as `None · Not attempted`, directory verification as `NOT_VERIFIED`, and
User.Create, guest invitation and group membership as Disabled. No capability was enabled and no
directory mutation was performed. Keep these capabilities disabled until their credentials and
synthetic target checks are separately configured and verified.

### Follow-up: safe API runtime state after approved recreation (2026-10-11)

The owner-approved API-only recreation has completed from the repository Compose configuration;
`/health/ready` returned HTTP 200. The database and workers were not recreated and no migration ran.
The API received the read-only credential mount, but `SELECTED_SITE_CLIENT_ID` was cleared from the
protected `.env` pending the exact-site grant, so the selected-site provider is not configured in
the running API. `ExternalEffects`, Directory Reader, user provisioning, guest invitation, group
membership, outbound mail and live PBC transfer remain false. A fresh AuditSphere page still reports
consent `REQUIRED` with no attempt, directory `NOT_VERIFIED`, selected resource `BLOCKED_EXTERNAL`,
and activation unavailable. No Graph call, site grant, file probe or workspace activation occurred.
Restore the Selected Site app ID privately only after the user grants the exact approved site; then
run the already-authorized positive target and unrelated-site denial probe. Do not add
`Sites.FullControl.All` to the runtime app.

### Follow-up: upgrade rehearsal and exact-site access check (2026-10-11)

Owner-authorized SSH access succeeded while the Hostinger browser terminal remained expired.
The published API and migration images were pulled. A private custom-format database backup was
catalog-checked, restored to a disposable database, and upgraded with the release migration bundle.
The release API passed `/health/ready` against that copy. The temporary API, database and environment
files were removed. The live database and existing containers were unchanged; applying the pending
live migrations requires approval beyond the earlier API-only recreation scope. The execution
ledger records the image, migration head and backup location.

The selected-site certificate matched the public certificate in Entra, and its token held exactly
`Sites.Selected`. A read-only check returned HTTP 403 `accessDenied` for the approved site as well
as the unrelated control. The positive site grant is therefore still missing. No file was created,
no site permission changed, and the runtime app ID remains unset. After the user grants the exact
site, repeat the target and unrelated-site checks before activating the resource or attempting the
already-authorized disposable file probe.

### Configure a capability

1. **Use a dedicated app identity.** Keep the OIDC sign-in application separate. Give each Graph
   identity exactly one application role: `User.Read.All`, `Sites.Selected`, `Mail.Send`,
   `User.Create`, `User.Invite.All` or `GroupMember.ReadWrite.All`. The three directory-mutation
   registrations are now split as recorded above; configure a matching role-specific credential
   before enabling any capability. Do not grant `Directory.ReadWrite.All`, broad SharePoint scopes
   or directory-role assignment.
2. **Create and install a certificate per Graph identity.** The API and optional M365 workers read
   only individually allowed read-only capability mounts under `/run/auditsphere/m365/`;
   host directories are `/opt/auditsphere/storage/m365-credentials/<capability>/`. Create protected
   empty directories for disabled API capabilities as well; absent directories fail closed. Keep
   each private key in its capability subdirectory and inspect actual mounts after recreation.
   Upload only the public
   certificate to the matching Entra app. The repository and browser/chat are not credential
   stores. The compose wiring maps certificate paths for Directory Reader, Selected Site,
   provisioning, guest invitation, group membership and outbound mail. All corresponding switches
   default to `false`.
3. **Set deployment configuration privately.** Use `.env` for non-secret enablement flags,
   application IDs, sender mailbox and approved resource targets. The consent callback uses the
   Directory Reader app ID and certificate; `TENANT_CONSENT_ENABLED` controls the flow, while
   `TenantConsent__ClientId` is bound to `DIRECTORY_READER_CLIENT_ID` in Compose. Configure
   `DIRECTORY_READER_*`, `SELECTED_SITE_*`, `TENANT_ADMINISTRATION_*` and `OUTBOUND_MAIL_*` only
   after the matching registration, certificate and consent are ready. Never print or commit `.env`.
   Keep `ExternalEffects__Enabled=false` for the API and core workers.
4. **Complete the consent handshake.** Register the fixed callback
   `https://audit.steaudit.com/auth/m365-consent/callback` and identity callback
   `https://audit.steaudit.com/auth/m365-consent/identity-callback`. From the tenant-connection
   page, start the reviewed consent flow, complete the Microsoft administrator step, return to
   the app, and finish the nonce-bound identity check. Then use **Verify all enabled capabilities**
   and refresh persisted status. A portal consent receipt alone does not update AuditSphere's
   verification rows.
5. **Verify Selected SharePoint separately.** For this acceptance, the existing synthetic
   development site and its empty workpapers library are the reviewed target; a separate
   same-tenant site is the negative control. Confirm the server-side selected-site app ID,
   certificate paths and `SelectedSite:CredentialReference` match the persisted connection
   revision before probing. The AuditSphere boundary check reads only the saved site, drive and
   root, then requires HTTP 403 from the unrelated same-tenant site; it writes trusted evidence
   only when both results pass. A separate disposable file probe requires explicit authorization,
   an empty test library, read-back verification and confirmed deletion. Never grant the control
   site or activate a workspace from the boundary check alone.
6. **Verify outbound mail separately.** The owner must identify one approved sender mailbox.
   Keep the `Mail.Send` app restricted to that mailbox through the approved Exchange application
   access control, and configure the isolated Acceptance mail worker. The optional `worker-mail`
   service is excluded from default startup; it can run only through the `m365-mail` Compose
   profile. Send only a reviewed test to a controlled synthetic recipient. Do not start that
   profile until the permission, mailbox restriction, recipient and queued operation have been
   reviewed.
7. **Keep directory mutations off until individually reviewed.** Provisioning, invitations and
   group membership each need their own one-role app and consent. Use only synthetic test users,
   a designated test group and an HTTPS guest redirect. Review the exact target before enabling
   any operation; do not infer an AuditSphere role from Microsoft group membership.

The optional `worker-pbc` service is also excluded from default startup and requires the
`m365-pbc` profile. `PBC_TRANSFER_LIVE_PROVIDER` defaults to `false`; enabling it changes new
client uploads from a local queue disposition to live SharePoint delivery. Start that worker only
after the approved site and negative-control checks pass, and after reviewing the exact queued
synthetic transfer. The `client-sites` privileged worker remains a separate owner-approved rollout.

The Compose changes in the repository remain disabled by default. A deployed status changes only
after the approved revision is deployed and the relevant capability is freshly verified in the UI.
The portal grants above do not change the server configuration or verify capability access. The
live connection remains Consent Required, and the saved selected-site draft remains
`BLOCKED_EXTERNAL` until the exact site grant, certificate-backed probe and nonce-bound consent are
completed.

## Live upgrade and Directory Reader verification — 2026-10-11

This follow-up supersedes earlier observations that the live upgrade or Directory Reader setup
awaited approval. Exact image, database head, backup and persisted check timestamps are recorded
in [`status.json`](../../docs/execution/status.json).

1. On the VPS, retain a fresh private PostgreSQL custom-format backup and check its catalog.
   The approved migration bundle had already passed against a restored disposable copy.
   With the approved release tag in the protected environment, run
   `docker compose --profile migration run --rm migrate` from this guide's Compose directory.
   The bundle completed. Recreate only the API with `docker compose up -d --no-deps api`.
   Public readiness returned HTTP 200; worker container IDs were unchanged.
2. On the dedicated Directory Reader app's Web authentication configuration, save both fixed
   callbacks listed in the capability setup section. Create a dedicated RSA certificate under the
   protected VPS credential directory. Match its group to the API process, restrict private-key
   access, and verify the API can read the mount. Upload only the public certificate in Entra's
   Certificates and secrets page. Keep the private key on the VPS.
3. Set `DIRECTORY_READER_CLIENT_ID` privately to the dedicated registration and enable
   `DIRECTORY_READER_ENABLED` and `TENANT_CONSENT_ENABLED`. Validate Compose configuration
   with `docker compose config -q`, then recreate only the API. Readiness passed again.
   Keep outbound mail, directory mutations and live PBC transfer disabled.
4. On AuditSphere's tenant-connection page, review the exact tenant and permissions, select
   **Connect Microsoft 365 tenant**, complete Microsoft consent using the approved signed-in
   administrator, and finish the identity callback. Then select **Verify all enabled capabilities**.
   AuditSphere persisted verified consent, consenting identity and `bounded-read-succeeded`.
   Browser console error checks were empty. The connection/resource revision is a separate state;
   verified directory consent does not activate SharePoint or the workspace.
5. Selected Site is now configured and independently verified as described in
   [Selected-site grant and runtime verification](#selected-site-grant-and-runtime-verification--2026-10-11).
   The exact approved site is allowed and the unrelated control site is denied. The disposable file
   probe was created, read and deleted, and the library was confirmed empty afterward. Directory
   Reader freshness showed `STALE` at the latest tenant-page observation; refresh and verify it
   before relying on current directory data. Records remains `NOT_CONFIGURED`, no client workspace
   was activated, and broader M365 and production acceptance remain open.

The time page renders the FSLI attribution fields. End-of-service access is correctly restricted
by Finance/Partner grants. The commercial settings screen also renders the pricing
policy form and reports that no actual pricing policy has been configured. These observations do not replace workflow acceptance with reviewed
business records or the firm's professional decisions.

## Mail staging and Exchange sign-in prerequisite — 2026-10-11

The owner approved the same existing mailbox as sender and controlled recipient. Exchange's
mailbox inventory confirmed the mailbox exists. The dedicated Mail app already has a current
certificate matching the locally configured credential, so no additional Entra credential was
created. The credential was transferred privately into the protected outbound-mail VPS mount;
private-key access follows the API process group and restricted permissions. The protected
environment now contains the app and sender settings with `OUTBOUND_MAIL_ENABLED=false`.
Compose configuration validation passed. No service was recreated and no mail was sent.

Mailbox-scoping verification must precede enabling Mail or its isolated worker. Exchange Cloud
Shell was unavailable because there is no valid Azure subscription. Local PowerShell and the
ExchangeOnlineManagement module are installed; the supported device sign-in is awaiting the
administrator. Inspect the existing policy for the exact Mail app, check the approved sender,
and require an unrelated mailbox denial before proceeding. Microsoft documents this restriction
and its verification in [Application Access Policies](https://learn.microsoft.com/en-us/exchange/permissions-exo/application-access-policies)
and [Test-ApplicationAccessPolicy](https://learn.microsoft.com/en-us/powershell/module/exchangepowershell/test-applicationaccesspolicy?view=exchange-ps).
A policy test alone does not establish message delivery.

A fresh Selected Site check after the owner's grant report still denied both the approved target
and unrelated control. Investigate the exact app/site grant before another probe. Do not broaden
permissions to make the positive check pass. Exact outcomes are in the execution ledger.

## Exchange authentication outcome — 2026-10-11

The Microsoft device sign-in page showed success, but the local Exchange PowerShell connection
reported `Broken` and an expired token. The preceding object-not-found policy response is not a
mailbox-isolation pass. Duplicate authentication retries were stopped. No Exchange policy or group
was changed, no mail capability was enabled, and no message was sent. Obtain a working supported
Exchange administrator connection before policy verification; retain the protected staged
credential and disabled settings. Do not use browser token extraction or expand application roles
to bypass this authentication failure.

## Verified sender restriction and synthetic delivery — 2026-10-11

This follow-up supersedes the earlier authentication blocker. Exact deployment observations,
request correlation and persisted capability checks are in the execution ledger.

1. Use a temporary official Microsoft PowerShell Linux container on the VPS when the local
   authentication library rejects the operator's Mac OS. This run used the official PowerShell
   Debian image and ExchangeOnlineManagement from PSGallery. Install/import the module, then
   run `Connect-ExchangeOnline -Device -ShowBanner:$false`; the administrator completes the
   specific device sign-in. Require an active connection before policy commands. No app
   credentials need to be mounted into this administrator container.
2. Inspect mailbox scope with
   `Test-ApplicationAccessPolicy -Identity <APPROVED_SENDER> -AppId <MAIL_APP_ID>` and the same
   command for `<UNRELATED_SYNTHETIC_MAILBOX>`. Both initially returned Granted. Create a
   mail-enabled security group containing only the approved sender, with closed join/departure
   settings. Check its membership before applying a policy; refuse an existing broader group.
3. Apply `New-ApplicationAccessPolicy -AppId <MAIL_APP_ID> -PolicyScopeGroupId <SCOPE_GROUP_EMAIL>
   -AccessRight RestrictAccess -Description <REVIEWED_DESCRIPTION>` only for the approved Mail
   identity. Check the approved sender is Granted and the unrelated fixture Denied. Then check
   Graph authorization separately: an unrelated-mailbox request with no recipients returned
   `403 ErrorAccessDenied`. An empty body instead returned a parser error and was not counted
   as an authorization pass. Never send a negative-control message or treat parsing failure as
   proof of isolation.
4. Send only the reviewed synthetic message from the approved sender to its approved controlled
   recipient. This self-addressed test returned Graph acceptance; a filtered Exchange Message
   Trace confirmed Delivered. Include the actual send time in the trace interval, accounting for
   the portal's displayed timezone. An initially stale trace end time excluded this message and
   was corrected. Do not confuse Graph acceptance with delivery.
5. With the existing matching certificate in the protected mount, set `OUTBOUND_MAIL_ENABLED=true`
   in the private environment. Validate Compose and recreate only the API. Readiness and key
   readability passed, and existing workers were unchanged. Use **Verify all enabled capabilities**
   in AuditSphere; Outbound Mail now reports verified application permission. Review/save the
   Mail local metadata and acknowledge its immutable receipt before refreshing the displayed
   configuration. Records remains unconfigured until its separate provider checks pass.
6. Disconnect Exchange and remove the temporary container and verification files. Retain the
   protected app credential and environment backups. The live mail worker was not started;
   review queued recipients and exact durable operations before enabling that separate profile.
   A direct transport test does not establish proposal/PBC workflow delivery or receipt integration.

The restrictive policy affects every use of the existing dedicated Mail identity, including its
local development use: it can send only from the approved sender. No tenant role or additional
Graph permission was granted. SharePoint access and directory mutations remain separate work.

## Separated directory capability setup — 2026-10-11

The owner specifically approved public certificate uploads and API enablement for the separated
Guest Invitation and Group Membership registrations, alongside the existing User Creation identity.
This supersedes the earlier disabled-state observations; full mutation workflows remain untested.

1. Inspect each exact registration and its existing credentials. The User Creation registration's
   certificate matched the locally configured credential and was privately staged on the VPS.
   Create separate RSA key pairs for Guest Invitation and Group Membership in their protected
   capability directories. Match private-key group readability to the API process and keep the
   keys on the VPS. Do not reuse the old combined Administration identity for the two new roles.
2. Upload only each public certificate to its corresponding Entra registration after exact owner
   confirmation. Verify the saved public thumbprint matches its VPS certificate. No new API
   permission or tenant role was requested in this credential step.
3. Save distinct app IDs in the protected environment. Acquire certificate-backed tokens privately
   and require the configured tenant and exactly one role: `User.Create`, `User.Invite.All`, or
   `GroupMember.ReadWrite.All` for the corresponding identity. Stop before enablement if any
   role is missing or an extra role appears. Never log tokens or assertions.
4. Enable the three reviewed `TENANT_ADMINISTRATION_*_ENABLED` flags, validate Compose, and
   recreate only the API. Readiness and key readability passed; existing workers were unchanged.
   In AuditSphere select **Verify all enabled capabilities**. User Creation and Guest Invitation
   verified their app permissions; Group Membership verified a bounded read. Browser console
   checks were empty. Exact timestamps and diagnostics are in the execution ledger.
5. Keep actual directory actions behind their application preview/review gates. This run created
   no user, invitation or group membership change and did not establish full mutation-journey
   acceptance. Microsoft permissions do not assign AuditSphere roles or Entra administrator roles.

The selected SharePoint target still requires exact-app grant investigation. No permission was
changed through its site-admin panel, and no further duplicate provider probe was run.

## Isolated worker credential mounts

The live mail profile mounts only the outbound-mail certificate directory through
`m365_mail_credentials`; it cannot read Directory Reader, User Creation, invitation, group or
Selected Site keys. The optional PBC profile mounts only its Selected Site certificate directory
through `m365_selected_site_credentials`. Both mounts are read-only. At that historical activation,
the API retained the parent credential mount. Current source instead
uses six narrow read-only API capability mounts; applying source requires explicit API recreation
and actual mount inspection. Missing capability directories must be prepared privately beforehand.

Before starting the mail profile, inspect current-firm pending durable mail operations and queued
commercial/PBC notifications, including whether any queued recipient is outside the approved test
scope. Refuse activation when an unreviewed send is pending. Validate both optional profiles with
`docker compose --profile m365-mail --profile m365-pbc config -q`, then start only the reviewed
mail service with `docker compose --profile m365-mail up -d --no-deps worker-mail`.
Check the worker is running without restart or failure, can read its own key, and cannot see
sibling credential directories. Preserve the existing API and other worker containers. A running
idle worker proves deployment readiness, not an unexecuted business-mail workflow.

## Live isolated mail worker activation — 2026-10-11

This follow-up supersedes earlier statements that the mail worker remained stopped. Current-firm
queued commercial/PBC rows, pending durable mail operations and unreviewed recipients were checked
before activation and were empty. The exact image was pulled and only `worker-mail` started through
its optional profile. A credential-boundary review identified the broad parent mount; the canonical
Compose definition now limits the mail worker to its own certificate directory and the PBC worker
to its own Selected Site directory.

After validating both profile definitions against the private server environment, the clean VPS
checkout was fast-forwarded and only the new mail worker recreated. Dynamic checks confirmed its
own key was readable, all sibling credential paths were absent and the credential mount read-only.
The container remained running without restarts or failure log entries; successful database polling
queries were observed. API readiness passed and the existing API/other worker containers were
unchanged. The administrator Operations screen also passed a browser access/error check.
No queued business mail was executed, so this does not establish complete proposal/PBC workflow
acceptance. The PBC worker remains stopped pending SharePoint verification.

SharePoint consent for the runtime identity is recorded in Entra, but a separate exact-site grant
is still required, as described in Microsoft's
[Selected permissions overview](https://learn.microsoft.com/en-us/graph/permissions-selected-overview).
The owner-reported grant still produced approved-site denial. Request the exact grant receipt for
the reviewed app and site; do not repeat admin consent, broaden the runtime scopes, or repeatedly
probe an unchanged denial. Exact deployment and queue facts are in the execution ledger.

## Selected-site grant and runtime verification — 2026-10-11

This observation supersedes earlier statements in this guide that the selected-site app ID was
unset, the target was denied, or the grant and probe had not run. With the owner's authorization,
the temporary single-tenant public-client grantor received delegated `Sites.FullControl.All`
consent only for creating the one approved site grant. It granted `write` to the `AuditSphere
Development` site for the dedicated `AuditSphere SharePoint UAT` runtime app. The temporary
registration and its delegated consent were then deleted and the Entra enterprise-application
search confirmed it was absent. No application `Sites.FullControl.All` role was granted; the
runtime token continued to contain exactly `Sites.Selected`. The unrelated control site received
no grant.

The VPS already held the matching certificate and private key. The initial application check
exposed a credential-reference mismatch: the saved AuditSphere connection expects
`configuration:SelectedSite`, while Compose defaults to
`hostinger-acceptance-selected-site-certificate`. The protected `.env` was updated with the
selected-site app ID and `SELECTED_SITE_CREDENTIAL_REFERENCE=configuration:SelectedSite`; its
mode is `0600`. Only the API container was recreated. Its certificate and private-key files were
readable, its provider settings matched the saved connection, and `/health/ready` returned HTTP
200. The database and other worker containers were left running; no migration ran.

The built-in AuditSphere verification recorded the saved resource as `VERIFIED` at draft revision
7 with diagnostic `exact-resource-and-control-denial`. The app token's tenant and Graph audience
matched, and its only application role was `Sites.Selected`. Graph returned HTTP 200 for the exact
approved site, `Internal Workpapers` drive and saved root folder, and HTTP 403 for the unrelated
same-tenant control site. AuditSphere persisted the positive resource reads and control denial.

The separately authorized disposable-file check used the empty `Internal Workpapers` library. One
uniquely named text file uploaded with HTTP 201, its content read back byte-for-byte, and it was
deleted with HTTP 204. A follow-up item read returned HTTP 404; the SharePoint library browser
again showed an empty list. No client workspace was activated and the PBC worker remains stopped.
The current tenant page shows connection and consent `VERIFIED`; the Directory Reader freshness
label showed `STALE` at the latest page observation and needs its own refresh before relying on
current directory-verification recency. This selected-site result does not complete the wider
M365 or production acceptance gates.

SharePoint consent for the runtime identity is recorded in Entra, but the exact-site grant was
required separately, as described in Microsoft's
[Selected permissions overview](https://learn.microsoft.com/en-us/graph/permissions-selected-overview).
The site grant is now verified as described above. Do not repeat admin consent or broaden the
runtime scopes. Exact deployment and queue facts are in the execution ledger.

## Operational boundaries

- PostgreSQL is not published on a host port. The API is published only on host loopback port
  `18080`; host Caddy is the only public route.
- The network uses `172.29.91.0/24`; the API trusts forwarded headers only from its Docker
  gateway `172.29.91.1`. Change both the Compose subnet and trusted proxy together if the range
  conflicts with the VPS.
- Keep `ExternalEffects__Enabled=false` on the API and core workers, `DevelopmentIdentity__Enabled=false`,
  and `AllowSimulationAdapters=false`. The dedicated client-sites worker alone uses external effects
  and only the approved isolated certificate mounts; do not add production client data or approved
  release data to this environment.
- Set both `ASPNETCORE_ENVIRONMENT=Acceptance` and `DOTNET_ENVIRONMENT=Acceptance` for worker
  containers. The API uses the ASP.NET Core host; the Worker uses the Generic Host, which reads
  `DOTNET_ENVIRONMENT`.
- Persistent Compose volumes are `auditsphere-acceptance_postgres_data`,
  `auditsphere-acceptance_data_protection`, `auditsphere-acceptance_pbc_staging`, and
  `auditsphere-acceptance_release_checkpoints`, backed by the 30 GB filesystem under
  `/opt/auditsphere/storage`. Back up that filesystem before upgrades and retain the exact image
  tag for rollback. Keep at least 30 GB free on the root filesystem before creating the preallocated
  image file.
- This VPS has existing services. Do not alter their containers, databases, ports, Caddy routes,
  firewall rules or host packages as part of this app deployment.
