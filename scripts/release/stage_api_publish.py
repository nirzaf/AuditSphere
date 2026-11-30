#!/usr/bin/env python3
"""Stage the verified API publish archive from one successful fast CI attempt."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import zipfile


def stage(archive, digest, destination):
    with archive.open("rb") as stream:
        actual = hashlib.file_digest(stream, "sha256").hexdigest()
    if digest != f"sha256:{actual}":
        raise ValueError("API publish artifact digest mismatch")
    with zipfile.ZipFile(archive) as package:
        if package.namelist() != ["api-publish.tar"]:
            raise ValueError("unexpected API publish artifact members")
        with package.open("api-publish.tar") as payload, tarfile.open(fileobj=payload, mode="r|") as tar:
            for member in tar:
                if not (member.isfile() or member.isdir()):
                    raise ValueError("unsupported API publish file type")
                tar.extract(member, destination, filter="data")
    required = ("AuditSphereOps.Api.dll", "AuditSphereOps.Api.deps.json",
                "AuditSphereOps.Api.runtimeconfig.json", "ui/index.html")
    if not all((destination / path).is_file() and (destination / path).stat().st_size for path in required):
        raise ValueError("incomplete API publication")


def main():
    repo, source, run_id, scratch, destination = sys.argv[1:]
    root = f"repos/{repo}/actions/runs/{run_id}"
    run = json.loads(subprocess.check_output(["gh", "api", root]))
    if not (run["head_sha"] == source and run["repository"]["full_name"] == repo
            and run["head_repository"]["full_name"] == repo and run["head_branch"] == "master"
            and run["path"] == ".github/workflows/ci.yml"
            and run["event"] in {"push", "workflow_dispatch"}
            and run["status"] == "completed" and run["conclusion"] == "success"):
        raise ValueError("API publication must come from successful exact-source master CI")
    name = f"auditsphere-api-publish-{source}-{run_id}-{run['run_attempt']}"
    result = json.loads(subprocess.check_output(["gh", "api", f"{root}/artifacts?per_page=100"]))
    matches = [item for item in result["artifacts"] if item["name"] == name and not item["expired"]]
    if len(matches) != 1:
        raise ValueError("no unique retained API publication for this attempt")
    artifact = matches[0]
    archive = Path(scratch) / "api-publish.zip"
    with archive.open("wb") as stream:
        subprocess.run(["gh", "api", f"repos/{repo}/actions/artifacts/{artifact['id']}/zip"],
                       check=True, stdout=stream)
    stage(archive, artifact["digest"], Path(destination))
    print(f"Verified API publish artifact {artifact['id']} from CI {run_id}, attempt {run['run_attempt']}, source {source}.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError, tarfile.TarError, zipfile.BadZipFile) as error:
        print(f"API publication unavailable: {error}", file=sys.stderr)
        sys.exit(1)
