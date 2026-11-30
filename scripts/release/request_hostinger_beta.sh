#!/usr/bin/env bash
# Canonical workflow transport. No passwords, remote shell arguments or user-settable host.
set -euo pipefail
umask 077
[[ "$GITHUB_REPOSITORY" == nirzaf/AuditSphere && "$GITHUB_REF" == refs/heads/master ]]
[[ "$SOURCE_SHA" =~ ^[a-f0-9]{40}$ && "$(git rev-parse HEAD)" == "$SOURCE_SHA" ]]
if [[ "${BETA_HOLD,,}" == true ]]; then
  echo 'Beta deployment is held.' >> "$GITHUB_STEP_SUMMARY"
  exit 0
fi
if [[ "$(gh api "repos/$GITHUB_REPOSITORY/branches/master" --jq .commit.sha)" != "$SOURCE_SHA" ]]; then
  echo 'A newer master superseded this beta rollout.' >> "$GITHUB_STEP_SUMMARY"
  exit 0
fi
if [[ -z "${BETA_DEPLOY_KEY:-}" || -z "${BETA_KNOWN_HOSTS:-}" ]]; then
  echo '::error::BLOCKED_EXTERNAL: hostinger-production-beta requires an enrolled forced-command SSH key and pinned host key.'
  exit 1
fi
work="$(mktemp -d)"
trap 'rm -f "$work/identity" "$work/known_hosts" "$work/request.json"; rmdir "$work"' EXIT
printf '%s\n' "$BETA_DEPLOY_KEY" > "$work/identity"
printf '%s\n' "$BETA_KNOWN_HOSTS" > "$work/known_hosts"
unset BETA_DEPLOY_KEY BETA_KNOWN_HOSTS
ssh-keygen -F 72.62.252.165 -f "$work/known_hosts" >/dev/null

manifest="$RUNNER_TEMP/beta-manifest/hostinger-image-manifest.json"
if [[ "$RELEASE_MODE" == probe ]]; then
  manifest=/dev/null
  IMAGE_RUN_ID=null
  IMAGE_RUN_ATTEMPT=null
else
  python3 scripts/release/hostinger_image_manifest.py verify --manifest "$manifest" \
    --repository "$GITHUB_REPOSITORY" --source-sha "$SOURCE_SHA" --run-id "$IMAGE_RUN_ID" --run-attempt "$IMAGE_RUN_ATTEMPT"
fi
full="$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/release-verification.yml/runs?head_sha=$SOURCE_SHA&branch=master&per_page=10" \
  --jq 'first(.workflow_runs[] | select(.head_repository.full_name == "nirzaf/AuditSphere") | .status + ":" + (.conclusion // "")) // ""')"
case "$full" in
  completed:success) verification=PASSED ;;
  completed:failure)
    echo '::error::Full regression has an observed failure for this source. Diagnose before release.'
    exit 1 ;;
  completed:*) verification=NOT_RUN ;;
  "") verification=NOT_RUN ;;
  *) verification=PENDING ;;
esac
requested="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID" --jq .created_at)"
jq -n --arg sha "$SOURCE_SHA" --arg inputs "$RUNTIME_INPUTS" --arg verification "$verification" --arg requested "$requested" \
  --argjson run "$GITHUB_RUN_ID" --argjson attempt "$GITHUB_RUN_ATTEMPT" --argjson ci "$CI_RUN_ID" \
  --argjson imageRun "$IMAGE_RUN_ID" --argjson imageAttempt "$IMAGE_RUN_ATTEMPT" --slurpfile manifest "$manifest" \
  '{sourceSha:$sha,runtimeInputs:$inputs,runId:$run,runAttempt:$attempt,ciRunId:$ci,imageRunId:$imageRun,
    imageRunAttempt:$imageAttempt,manifest:($manifest[0] // null),requestedAt:$requested,fullVerification:$verification}' > "$work/request.json"

# A forced command ignores remote shell commands and accepts bounded JSON via stdin.
ssh -T -i "$work/identity" -o BatchMode=yes -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes \
  -o UserKnownHostsFile="$work/known_hosts" -o GlobalKnownHostsFile=/dev/null -o ConnectTimeout=10 \
  -o ServerAliveInterval=15 -o ServerAliveCountMax=3 auditsphere-beta-release@72.62.252.165 \
  < "$work/request.json" > .beta-release-receipt.json
jq -e --arg sha "$SOURCE_SHA" --arg mode "$RELEASE_MODE" '
  .requestedSha == $sha and .target == "https://audit.steaudit.com" and
  .composeProject == "auditsphere-gbs-beta" and .internalHealth == "PASS" and
  .httpsReadiness == "PASS" and .imageIdentity == "PASS" and
  ((.status == "DEPLOYED" and .deployedSha == $sha) or
   (.status == "VERIFIED_NO_OP" and ($mode == "probe" or .deployedSha == $sha)))
' .beta-release-receipt.json >/dev/null
jq -r '"Beta \(.status) · requested \(.requestedSha) · observed \(.deployedSha) · \(.durationSeconds)s host rollout · full regression \(.fullVerification)"' \
  .beta-release-receipt.json >> "$GITHUB_STEP_SUMMARY"
