#!/usr/bin/env python3
"""Stage a verified deployment artifact from one successful fast CI attempt."""

import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import zipfile


def stage(archive, digest, destination, kind):
    with archive.open("rb") as stream:
        actual = hashlib.file_digest(stream, "sha256").hexdigest()
    if digest != f"sha256:{actual}":
        raise ValueError(f"{kind} artifact digest mismatch")
    with zipfile.ZipFile(archive) as package:
        member = {"api-publish": "api-publish.tar", "worker-publish": "worker-publish.tar", "migration-bundle": "efbundle"}[kind]
        if package.namelist() != [member]:
            raise ValueError(f"unexpected {kind} artifact members")
        with package.open(member) as payload:
            if kind == "migration-bundle":
                stage_bundle(payload, destination)
            else:
                stage_publication(payload, destination, kind)


def stage_bundle(payload, destination):
    header = payload.read(20)
    if not header.startswith(b"\x7fELF\x02\x01") or header[18:20] != b"\x3e\x00":
        raise ValueError("expected a Linux x64 migration bundle")
    destination.mkdir(exist_ok=True)
    with (destination / "efbundle").open("xb") as output:
        output.write(header)
        shutil.copyfileobj(payload, output)


def stage_publication(payload, destination, kind):
    with tarfile.open(fileobj=payload, mode="r|") as tar:
        for member in tar:
            if not (member.isfile() or member.isdir()):
                raise ValueError("unsupported publish file type")
            tar.extract(member, destination, filter="data")
    assembly = "AuditSphereOps.Worker" if kind == "worker-publish" else "AuditSphereOps.Api"
    required = [f"{assembly}.{suffix}" for suffix in ("dll", "deps.json", "runtimeconfig.json")]
    if kind == "api-publish":
        required.append("ui/index.html")
    if not all((destination / path).is_file() and (destination / path).stat().st_size for path in required):
        raise ValueError(f"incomplete {kind} publication")


def main():
    kind, repo, source, run_id, scratch, destination = sys.argv[1:]
    if kind not in {"api-publish", "worker-publish", "migration-bundle"}:
        raise ValueError("unknown fast CI deployment artifact")
    root = f"repos/{repo}/actions/runs/{run_id}"
    run = json.loads(subprocess.check_output(["gh", "api", root]))
    if not (run["head_sha"] == source and run["repository"]["full_name"] == repo
            and run["head_repository"]["full_name"] == repo and run["head_branch"] == "master"
            and run["path"] == ".github/workflows/ci.yml"
            and run["event"] in {"push", "workflow_dispatch"}
            and run["status"] == "completed" and run["conclusion"] == "success"):
        raise ValueError("deployment artifact must come from successful exact-source master CI")
    name = f"auditsphere-{kind}-{source}-{run_id}-{run['run_attempt']}"
    result = json.loads(subprocess.check_output(["gh", "api", f"{root}/artifacts?per_page=100"]))
    matches = [item for item in result["artifacts"] if item["name"] == name and not item["expired"]]
    if len(matches) != 1:
        raise ValueError(f"no unique retained {kind} artifact for this attempt")
    artifact = matches[0]
    archive = Path(scratch) / f"{kind}.zip"
    with archive.open("wb") as stream:
        subprocess.run(["gh", "api", f"repos/{repo}/actions/artifacts/{artifact['id']}/zip"],
                       check=True, stdout=stream)
    stage(archive, artifact["digest"], Path(destination), kind)
    print(f"Verified {kind} artifact {artifact['id']} from CI {run_id}, attempt {run['run_attempt']}, source {source}.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError, tarfile.TarError, zipfile.BadZipFile) as error:
        print(f"Fast CI deployment artifact unavailable: {error}", file=sys.stderr)
        sys.exit(1)
