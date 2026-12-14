#!/usr/bin/env bash
# Canonical workflow transport. No passwords, remote shell arguments or user-settable host.
set -euo pipefail
umask 077
[[ "$GITHUB_REPOSITORY" == nirzaf/AuditSphere && "$GITHUB_REF" == refs/heads/master ]]
transport_check=${BETA_TRANSPORT_CHECK:-false}
if [[ "$transport_check" != true ]]; then
  [[ "$SOURCE_SHA" =~ ^[a-f0-9]{40}$ && "$(git rev-parse HEAD)" == "$SOURCE_SHA" ]]
  if [[ "${BETA_HOLD,,}" == true ]]; then
    echo '::error::Beta deployment is held; no rollout was attempted.'
    echo 'Beta deployment is held; no rollout was attempted.' >> "$GITHUB_STEP_SUMMARY"
    exit 1
  fi
  if [[ "$(gh api "repos/$GITHUB_REPOSITORY/branches/master" --jq .commit.sha)" != "$SOURCE_SHA" ]]; then
    echo 'A newer master superseded this beta rollout.' >> "$GITHUB_STEP_SUMMARY"
    exit 0
  fi
fi
if [[ -z "${BETA_DEPLOY_KEY:-}" || -z "${BETA_KNOWN_HOSTS:-}" ||
      -z "${TUNNEL_SERVICE_TOKEN_ID:-}" || -z "${TUNNEL_SERVICE_TOKEN_SECRET:-}" ]]; then
  echo '::error::BLOCKED_EXTERNAL: enroll the beta SSH key, pinned host key and Cloudflare Access service token.'
  exit 1
fi
work="$(mktemp -d)"
trap 'rm -f "$work/identity" "$work/known_hosts" "$work/request.json" "$work/cloudflared" "$work/wrong_key" "$work/wrong_key.pub" "$work/ssh-client.log" "$work/ssh-stderr.log"; rmdir "$work"' EXIT
printf '%s\n' "$BETA_DEPLOY_KEY" > "$work/identity"
printf '%s\n' "$BETA_KNOWN_HOSTS" > "$work/known_hosts"
unset BETA_DEPLOY_KEY BETA_KNOWN_HOSTS
wrapper_started=$SECONDS
host=beta-ssh.steaudit.com
cloudflared_started=$SECONDS
ssh-keygen -F "$host" -f "$work/known_hosts" >/dev/null
version=2026.10.7
checksum=1f99fb518b83dec2ba8d870a7cc991d82a77e6196295a3d2754ba17ab9f91872
cache_directory="${RUNNER_TEMP:-$work}/auditsphere-cloudflared-$version"
cache_file="$cache_directory/cloudflared"
cache_state=MISS
if [[ -f "$cache_file" ]]; then
  if printf '%s  %s\n' "$checksum" "$cache_file" | sha256sum --check --status; then
    cp -- "$cache_file" "$work/cloudflared"
    cache_state=HIT
  else
    cache_state=INVALID_FALLBACK
  fi
fi
if [[ "$cache_state" != HIT ]]; then
  curl --fail --silent --show-error --location --retry 2 --max-time 90 \
    "https://github.com/cloudflare/cloudflared/releases/download/$version/cloudflared-linux-amd64" \
    --output "$work/cloudflared"
  printf '%s  %s\n' "$checksum" "$work/cloudflared" | sha256sum --check --status
  mkdir -p "$cache_directory"
  cp -- "$work/cloudflared" "$cache_file"
  chmod 0700 "$cache_file"
fi
chmod 0700 "$work/cloudflared"
cloudflared_setup_seconds=$((SECONDS - cloudflared_started))

ssh_args=(-T -F /dev/null -i "$work/identity" -o BatchMode=yes -o IdentitiesOnly=yes
  -o StrictHostKeyChecking=yes -o "UserKnownHostsFile=$work/known_hosts" -o GlobalKnownHostsFile=/dev/null
  -o ConnectTimeout=15 -o ServerAliveInterval=15 -o ServerAliveCountMax=3
  -o "ProxyCommand=$work/cloudflared access ssh --hostname %h" "auditsphere-beta-release@$host")
if [[ "$transport_check" == true ]]; then
  ssh "${ssh_args[@]}" probe
  denied=$(curl --silent --show-error --max-time 15 -o /dev/null -w '%{http_code}' "https://$host")
  [[ "$denied" == 403 ]]
  status=0
  ssh "${ssh_args[@]}" id || status=$?
  [[ "$status" == 64 ]]
  ssh-keygen -q -t ed25519 -N '' -f "$work/wrong_key"
  # Swap the identity argument so the authorized key is never offered by this test.
  wrong_args=("${ssh_args[@]}")
  wrong_args[4]="$work/wrong_key"
  status=0
  denial=$(ssh "${wrong_args[@]}" probe 2>&1) || status=$?
  [[ "$status" == 255 && "$denial" == *"Permission denied (publickey)"* ]]
  echo 'Access without a token, an unapproved SSH key, and an arbitrary SSH command were refused.'
  exit
fi

source_started=$SECONDS
manifest="$RUNNER_TEMP/beta-manifest/hostinger-image-manifest.json"
if [[ "$RELEASE_MODE" == probe ]]; then
  manifest=/dev/null
  IMAGE_RUN_ID=null
  IMAGE_RUN_ATTEMPT=null
else
  python3 scripts/release/hostinger_image_manifest.py verify --manifest "$manifest" \
    --repository "$GITHUB_REPOSITORY" --source-sha "$SOURCE_SHA" --run-id "$IMAGE_RUN_ID" --run-attempt "$IMAGE_RUN_ATTEMPT"
fi
verification="$(python3 "$(dirname "${BASH_SOURCE[0]}")/beta_release_source.py" full-verification "$SOURCE_SHA")"
if [[ "$verification" == FAILED ]]; then
  echo '::error::Full regression has an observed failure for this source. Diagnose before release.'
  exit 1
fi
requested="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID" --jq .created_at)"
jq -n --arg sha "$SOURCE_SHA" --arg inputs "$RUNTIME_INPUTS" --arg verification "$verification" --arg requested "$requested" \
  --argjson run "$GITHUB_RUN_ID" --argjson attempt "$GITHUB_RUN_ATTEMPT" --argjson ci "$CI_RUN_ID" \
  --argjson imageRun "$IMAGE_RUN_ID" --argjson imageAttempt "$IMAGE_RUN_ATTEMPT" --slurpfile manifest "$manifest" \
  '{sourceSha:$sha,runtimeInputs:$inputs,runId:$run,runAttempt:$attempt,ciRunId:$ci,imageRunId:$imageRun,
    imageRunAttempt:$imageAttempt,manifest:($manifest[0] // null),requestedAt:$requested,fullVerification:$verification}' > "$work/request.json"
source_evidence_seconds=$((SECONDS - source_started))

# A forced command ignores remote shell commands and accepts bounded JSON via stdin.
ssh_started=$SECONDS
send_rollout() {
  : > "$work/ssh-client.log" &&
    : > "$work/ssh-stderr.log" &&
    ssh -E "$work/ssh-client.log" "${ssh_args[@]}" < "$work/request.json" \
      > .beta-release-receipt.json 2> "$work/ssh-stderr.log"
}
ssh_status=0
send_rollout || ssh_status=$?
[[ ! -f "$work/ssh-stderr.log" ]] || cat "$work/ssh-stderr.log" >&2 || true
# OpenSSH reports this before the remote command channel exists.
# Use the client log to tie the retry to the handshake.
if (( ssh_status == 255 )) && [[ ! -s .beta-release-receipt.json ]] &&
    grep -Fxq 'Connection timed out during banner exchange' "$work/ssh-client.log"; then
  sleep 2
  if [[ "$(gh api "repos/$GITHUB_REPOSITORY/branches/master" --jq .commit.sha)" == "$SOURCE_SHA" ]]; then
    cat "$work/ssh-client.log" >&2
    echo 'Retrying the beta SSH handshake once.' >&2
    ssh_status=0
    send_rollout || ssh_status=$?
    [[ ! -f "$work/ssh-stderr.log" ]] || cat "$work/ssh-stderr.log" >&2 || true
  else
    echo 'Could not reconfirm master for the beta SSH retry.' >&2
  fi
fi
if [[ -f "$work/ssh-client.log" ]]; then
  cat "$work/ssh-client.log" >&2
fi
if (( ssh_status != 0 )); then
  # Add a fixed operator hint for the known host refusal, not for SSH or ambiguous failures.
  if (( ssh_status == 1 )) && [[ ! -s .beta-release-receipt.json ]] &&
      grep -Fxq 'Beta release refused: insufficient free capacity' "$work/ssh-stderr.log"; then
    echo '::error::BETA_CAPACITY_REFUSED: Inspect verified beta capacity and retention before retrying; see docs/release-runbook.md.'
    printf '%s\n' '### Beta release blocked by capacity' \
      'The host refused this rollout. Verify capacity and retained recovery points before retrying; see `docs/release-runbook.md`.' \
      >> "$GITHUB_STEP_SUMMARY" || true
  fi
  exit "$ssh_status"
fi
ssh_request_seconds=$((SECONDS - ssh_started))
jq_started=$SECONDS
jq -e --arg sha "$SOURCE_SHA" --arg mode "$RELEASE_MODE" '
  .requestedSha == $sha and .target == "https://audit.steaudit.com" and
  .composeProject == "auditsphere-gbs-beta" and .internalHealth == "PASS" and
  .httpsReadiness == "PASS" and .imageIdentity == "PASS" and
  ((.status == "DEPLOYED" and .deployedSha == $sha) or
   (.status == "VERIFIED_NO_OP" and ($mode == "probe" or .deployedSha == $sha)))
' .beta-release-receipt.json >/dev/null
jq_seconds=$((SECONDS - jq_started))
wrapper_seconds=$((SECONDS - wrapper_started))
jq --arg cache "$cache_state" \
  --argjson source "$source_evidence_seconds" \
  --argjson cloudflared "$cloudflared_setup_seconds" \
  --argjson host "$ssh_request_seconds" \
  --argjson validation "$jq_seconds" \
  --argjson total "$wrapper_seconds" \
  '. + {
    cloudflaredCache: $cache,
    workflowStageSeconds: {
      sourceEvidence: $source,
      cloudflaredSetup: $cloudflared,
      hostRequest: $host,
      receiptValidation: $validation,
      wrapperTotal: $total
    }
  }' .beta-release-receipt.json > "$work/receipt-enriched.json"
mv -- "$work/receipt-enriched.json" .beta-release-receipt.json
jq -r --arg repo "$GITHUB_REPOSITORY" '
  "## AuditSphere beta release notes",
  "",
  "- Outcome `\(.status)` at \(.finishedAt)",
  "- Requested source `\(.requestedSha)` and observed live source `\(.deployedSha)`",
  "- Internal health, public HTTPS readiness and image identity passed",
  "- Recorded migration `\(.migration.status)` and beta data-reset flag `\(.betaReset)`",
  "- Host rollout \(.durationSeconds)s and full regression `\(.fullVerification)` at rollout",
  "- Cloudflare tunnel-client cache `\(.cloudflaredCache)`; workflow stages (s): `\(.workflowStageSeconds | tojson)`",
  "- Optimization assessment: tunnel client is checksum-verified on every use, with a pinned-download fallback; compare a later cache-hit release before claiming savings",
  "- [Improvement notes for the requested source](https://github.com/\($repo)/blob/\(.requestedSha)/docs/operations/auditsphere-operations-tracker-beta-release-notes-current.md)",
  "- [Exact-source fast CI](https://github.com/\($repo)/actions/runs/\(.fastCiRunId))",
  "- Verified receipt artifact `hostinger-beta-receipt-\(.workflowRunId)-\(.workflowRunAttempt)`"
' .beta-release-receipt.json >> "$GITHUB_STEP_SUMMARY"
