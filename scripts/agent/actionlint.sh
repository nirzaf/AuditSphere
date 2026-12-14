#!/usr/bin/env bash
set -euo pipefail

readonly version='1.7.12'
readonly checksum='8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8'
readonly repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
readonly tool_dir="$repo_root/.local/tools/actionlint/$version"
readonly archive="$tool_dir/actionlint_${version}_linux_amd64.tar.gz"
readonly binary="$tool_dir/actionlint"

if [[ "$(uname -s)/$(uname -m)" != 'Linux/x86_64' ]]; then
  echo "actionlint $version bootstrap currently supports Linux/x86_64; install that pinned release for this host." >&2
  exit 2
fi

mkdir -p "$tool_dir"
if [[ ! -f "$archive" ]] || ! printf '%s  %s\n' "$checksum" "$archive" | sha256sum --check --status; then
  curl --fail --location --silent --show-error \
    "https://github.com/rhysd/actionlint/releases/download/v${version}/actionlint_${version}_linux_amd64.tar.gz" \
    --output "$archive.download"
  printf '%s  %s\n' "$checksum" "$archive.download" | sha256sum --check --status
  mv "$archive.download" "$archive"
fi

if [[ ! -x "$binary" ]]; then
  tar --extract --gzip --file "$archive" --directory "$tool_dir" actionlint
fi

if ! "$binary" -version | grep -Fx "$version" >/dev/null; then
  echo "The cached actionlint executable does not match pinned version $version." >&2
  exit 1
fi
exec "$binary" "$@"
