#!/usr/bin/env python3
"""Host-side rollout for the enrolled GBS beta. The SSH entry point accepts only JSON on stdin."""

import datetime as dt
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
import uuid

from hostinger_image_manifest import _object_without_duplicate_keys, verify_manifest

PROJECT = "auditsphere-gbs-beta"
REPOSITORY = "nirzaf/AuditSphere"
URL = "https://audit.steaudit.com"
INTERNAL = "http://127.0.0.1:18180"
ROOT = Path("/opt/auditsphere-gbs-beta")
BASE_VOLUME = PROJECT + "_postgres_data"
DB = PROJECT + "-db-1"
CORES = ("api", "worker-general", "worker-processing", "worker-records")
HEX40 = re.compile(r"[a-f0-9]{40}")
HEX64 = re.compile(r"[a-f0-9]{64}")
VOLUME = re.compile(rf"{BASE_VOLUME}(?:_[a-f0-9]{{12}}_[a-f0-9]{{8}})?")
OWN_LABEL = "com.auditsphere.beta"
LOCK_PATH = "release.lock"
STATE_PATH = "active.json"
JOURNAL_PATH = "pending.json"


class Refused(RuntimeError):
    pass


def require(condition, message):
    if not condition:
        raise Refused(message)


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def atomic_json(path, data):
    temp = path.with_name(f".{path.name}.{uuid.uuid4().hex}")
    with temp.open("x", encoding="utf-8") as handle:
        json.dump(data, handle, sort_keys=True)
        handle.write("\n")
        handle.flush()
        os.fsync(handle.fileno())
    temp.replace(path)
    fd = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def load(path):
    return json.loads(path.read_text(), object_pairs_hook=_object_without_duplicate_keys)


def request(raw):
    require(0 < len(raw) <= 65536, "request exceeds limit")
    data = json.loads(raw, object_pairs_hook=_object_without_duplicate_keys)
    require(isinstance(data, dict) and set(data) == {
        "sourceSha", "runtimeInputs", "runId", "runAttempt", "ciRunId", "manifest",
        "imageRunId", "imageRunAttempt", "requestedAt", "fullVerification",
    }, "unexpected release request shape")
    require(isinstance(data["sourceSha"], str) and HEX40.fullmatch(data["sourceSha"]), "invalid source SHA")
    require(isinstance(data["runtimeInputs"], str) and HEX64.fullmatch(data["runtimeInputs"]), "invalid runtime inputs")
    for field in ("runId", "runAttempt", "ciRunId"):
        require(type(data[field]) is int and data[field] > 0, "invalid Actions run identity")
    require(data["fullVerification"] in {"PENDING", "PASSED", "FAILED", "NOT_RUN"}, "invalid regression status")
    require(isinstance(data["requestedAt"], str) and re.fullmatch(r"[0-9TZ:-]{20}", data["requestedAt"]), "invalid request time")
    try:
        dt.datetime.strptime(data["requestedAt"], "%Y-%m-%dT%H:%M:%SZ")
    except ValueError as error:
        raise Refused("invalid request time") from error
    if data["manifest"] is None:
        require(data["imageRunId"] is None and data["imageRunAttempt"] is None, "probe includes unexpected image identity")
        return data, None
    for field in ("imageRunId", "imageRunAttempt"):
        require(type(data[field]) is int and data[field] > 0, "invalid image workflow identity")
    records = verify_manifest(
        manifest=data["manifest"], repository=REPOSITORY, source_sha=data["sourceSha"],
        run_id=data["imageRunId"], attempt=data["imageRunAttempt"],
    )
    return data, {key: item["immutableReference"] for key, item in records.items()}


def command(*args, timeout=120, output=None, check=True):
    # Never send Compose config or container diagnostics to the caller.
    result = subprocess.run(args, stdout=subprocess.PIPE if output is None else output,
                            stderr=subprocess.PIPE if output is None else subprocess.STDOUT, timeout=timeout)
    if check and result.returncode:
        raise Refused(f"{args[0]} step failed ({result.returncode})")
    return result


def output(*args, timeout=120):
    return command(*args, timeout=timeout).stdout.decode().strip()


def compose(overlay, *args, **kwargs):
    base = ["docker", "compose", "-p", PROJECT, "-f", "compose.yaml", "-f", "compose.transferred-images.json"]
    if overlay:
        require(re.fullmatch(r"candidate-[a-f0-9]{40}-[a-f0-9]{8}\.json", overlay), "unsafe overlay identity")
        base += ["-f", str(Path("private/beta-release") / overlay)]
    return command(*base, "--profile", "migration", *args, **kwargs)


def git_current():
    return output("git", "ls-remote", "--exit-code", f"https://github.com/{REPOSITORY}.git",
                  "refs/heads/master", timeout=15).split("\t", 1)[0]


def target_config(overlay, volume):
    config = json.loads(compose(overlay, "config", "--format", "json").stdout)
    require(config["name"] == PROJECT, "unexpected Compose project")
    services = config["services"]
    db = services["db"]
    require(not db.get("ports") and db["environment"]["POSTGRES_DB"] == "auditsphere"
            and db["environment"]["POSTGRES_USER"] == "auditsphere"
            and db["environment"]["PGDATA"] == "/var/lib/postgresql/19/docker", "unexpected database configuration")
    require(config["volumes"]["postgres_data"]["name"] == volume and VOLUME.fullmatch(volume),
            "unexpected Compose database volume")
    require(db["networks"].keys() == {"acceptance"}, "unexpected database network")
    for name in (*CORES, "migrate"):
        service = services[name]
        env = service["environment"]
        role = "auditsphere_migrator" if name == "migrate" else "auditsphere_runtime"
        require(env["ConnectionStrings__AuditSphere"].startswith(
            f"Host=db;Port=5432;Database=auditsphere;Username={role};Password="),
            "unexpected database connection scope")
        for key in ("ExternalEffects__Enabled", "AllowSimulationAdapters", "Application__AllowSimulationAdapters",
                    "DevelopmentIdentity__Enabled"):
            require(str(env.get(key, "false")).lower() == "false", "unsafe core provider or simulation setting")
    api = services["api"]
    require(api["environment"]["Application__PublicBaseUrl"] == URL
            and len(api["ports"]) == 1 and api["ports"][0]["host_ip"] == "127.0.0.1"
            and str(api["ports"][0]["published"]) == "18180", "unexpected API public binding")
    return config


def inspect(kind, name):
    return json.loads(output("docker", kind, "inspect", name))[0]


def db_query(sql):
    return output("docker", "exec", DB, "psql", "-XAt", "-v", "ON_ERROR_STOP=1", "-U", "auditsphere",
                  "-d", "auditsphere", "-c", sql, timeout=15)


def db_identity():
    return db_query("SELECT system_identifier FROM pg_control_system();")


def verify_db_roles():
    require(db_query("""
        SELECT count(*) FROM pg_roles WHERE rolname IN ('auditsphere_runtime','auditsphere_migrator')
          AND rolcanlogin AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls);
    """) == "2", "database service-role boundary differs")


def volume_path(volume):
    require(VOLUME.fullmatch(volume), "refusing unexpected volume")
    actual = inspect("volume", volume)
    labels = actual.get("Labels") or {}
    require(actual["Driver"] == "local" and not actual.get("Options")
            and actual["Mountpoint"] == f"/var/lib/docker/volumes/{volume}/_data",
            "volume is not an enrolled dedicated local volume")
    label_matches = (labels.get("com.docker.compose.project") == PROJECT
                     and labels.get("com.docker.compose.volume") == "postgres_data")
    require(label_matches if volume == BASE_VOLUME else labels.get(OWN_LABEL) == PROJECT,
            "database volume ownership mismatch")
    return Path(actual["Mountpoint"])


def verify_live_db(state):
    actual = inspect("container", DB)
    require(actual["Config"]["Labels"]["com.docker.compose.project"] == PROJECT
            and actual["Config"]["Labels"]["com.docker.compose.service"] == "db", "database container not owned by beta")
    require(set(actual["NetworkSettings"]["Networks"]) == {PROJECT}
            and not actual["HostConfig"]["PortBindings"], "database is connected outside the enrolled beta network")
    mounts = [mount for mount in actual["Mounts"] if mount["Type"] == "volume"]
    require(len(mounts) == 1 and mounts[0]["Name"] == state["volume"] and
            mounts[0]["Destination"] == "/var/lib/postgresql" and mounts[0]["RW"], "live PostgreSQL mount differs")
    path = volume_path(state["volume"])
    require((path / "19/docker/PG_VERSION").read_text().strip() == "19", "live PGDATA is not PostgreSQL 19")
    require(db_identity() == state["dbIdentity"], "database cluster identity mismatch")
    verify_db_roles()
    return path


def image_ids(config, names):
    return {name: inspect("image", config["services"][name]["image"])["Id"] for name in names}


def verify_runtime(expected):
    names = output("docker", "ps", "--filter", f"label=com.docker.compose.project={PROJECT}",
                   "--format", '{{.Label "com.docker.compose.service"}}').splitlines()
    require(sorted(names) == sorted((*CORES, "db")), "beta is missing a core service or has an unexpected service")
    for name, image in expected.items():
        actual = inspect("container", f"{PROJECT}-{name}-1")
        require(actual["State"]["Running"] and not actual["State"]["Restarting"]
                and actual["Image"] == image, f"{name} is unhealthy or running the wrong image")
    origin = output("curl", "--fail", "--silent", "--max-time", "8", "--resolve",
                    "audit.steaudit.com:443:127.0.0.1", URL + "/health/ready", timeout=10)
    require(origin == "Healthy", "verified TLS origin is not ready")
    for url in (INTERNAL + "/health/live", INTERNAL + "/health/ready", URL + "/health/ready"):
        require(output("curl", "--fail", "--silent", "--max-time", "8", url, timeout=10) == "Healthy",
                "readiness or liveness check did not report Healthy")


def wait_for_health(expected):
    deadline = time.monotonic() + 90
    while True:
        try:
            verify_runtime(expected)
            return
        except (Refused, subprocess.TimeoutExpired):
            if time.monotonic() >= deadline:
                raise
            time.sleep(3)


def secure_dir(path):
    path.mkdir(mode=0o700, exist_ok=True)
    stat = path.stat()
    require(not path.is_symlink() and stat.st_uid == 0 and stat.st_mode & 0o077 == 0,
            "deployment state directory must be root-owned and private")


def hold():
    require(not Path("private/beta-release/HOLD").exists(), "beta deployment is held")


def isolation(state, runtime):
    config = target_config(state["overlay"], state["volume"])
    require(config["services"]["db"]["image"].startswith("postgres:19."), "non-PG19 beta database")
    require(config["services"]["db"]["image"].find("@sha256:") > 0, "database image must be digest-pinned")
    peers = json.loads(output("docker", "network", "inspect", PROJECT))[0]["Containers"]
    for peer in peers.values():
        actual = inspect("container", peer["Name"])
        require(actual["Config"]["Labels"].get("com.docker.compose.project") == PROJECT,
                "unexpected container connected to beta network")
    if runtime:
        for name in ("api", *CORES[1:]):
            container = inspect("container", f"{PROJECT}-{name}-1")
            for mount in container["Mounts"]:
                if not mount["RW"]:
                    continue
                require(mount["Type"] == "volume" and mount["Name"] in {
                    PROJECT + "_data_protection", PROJECT + "_pbc_staging", PROJECT + "_release_checkpoints",
                }, "unexpected writable runtime mount")
    consumers = output("docker", "ps", "-a", "--filter", f"volume={state['volume']}", "--format", "{{.Names}}")
    require(consumers == DB, "database volume attached to an unexpected container")


def require_rollout_capacity(live_path):
    usage = int(output("du", "-sk", str(live_path)).split()[0]) * 1024
    require(shutil.disk_usage(live_path).free >= max(5 * 1024**3, usage * 3), "insufficient free capacity")


def create_copy(volume, source):
    path_exists = command("docker", "volume", "inspect", volume, check=False).returncode == 0
    require(not path_exists, "candidate volume already exists")
    command("docker", "volume", "create", "--label", f"{OWN_LABEL}={PROJECT}", volume)
    destination = volume_path(volume)
    if source is not None:
        command("cp", "-a", str(source) + "/.", str(destination), timeout=120)
    return destination


def image_overlay(path, images, volume):
    services = {name: {"image": images["api" if name == "api" else "worker"]} for name in CORES}
    services["migrate"] = {"image": images["migrations"]}
    atomic_json(path, {"services": services, "volumes": {"postgres_data": {"name": volume, "external": True}}})


def installation_id(value):
    try:
        identity = uuid.UUID(value)
    except (ValueError, AttributeError):
        return False
    return identity.int != 0 and str(identity) == value.lower()


def expected_reset_failure(log, config):
    # Reset only an identified retained-data exception, never a general build,
    # schema, connection, timeout or authorization error. Keep the old volume.
    text = log.read_text(errors="replace")
    api_env = config["services"]["api"]["environment"]
    tenant = api_env.get("Setup__InitialAdministratorTenantId", "")
    user = api_env.get("Setup__InitialAdministratorObjectId", "")
    has_bootstrap = (
        installation_id(tenant) and installation_id(user)
        and tenant == api_env.get("Identity__TenantId", "")
        and re.fullmatch(r"[0-9a-fA-F]{64}", api_env.get("Setup__BootstrapProofHash", ""))
    )
    return bool(has_bootstrap and "23514" in text
                and "ck_client_accounting_profile_values" in text
                and db_query("""
                    SELECT EXISTS (
                        SELECT FROM client_accounting_profiles
                        WHERE fiscal_year_start_month BETWEEN 1 AND 12
                        AND fiscal_year_start_day > CASE fiscal_year_start_month
                            WHEN 2 THEN 29 WHEN 4 THEN 30 WHEN 6 THEN 30
                            WHEN 9 THEN 30 WHEN 11 THEN 30 ELSE 31 END
                    );
                """) == "t")


def migrate(path, overlay):
    with path.open("wb") as log:
        return compose(overlay, "run", "--rm", "--no-deps", "-T", "migrate",
                       timeout=600, output=log, check=False).returncode


def start_db(overlay):
    compose(overlay, "up", "-d", "--no-deps", "--wait", "--wait-timeout", "70", "db")


def start_core(overlay):
    compose(overlay, "up", "-d", "--no-deps", *CORES)


def restore_previous(previous):
    running_migrations = output("docker", "ps", "--filter", f"label=com.docker.compose.project={PROJECT}",
                                "--filter", "label=com.docker.compose.service=migrate", "--quiet")
    require(not running_migrations, "migration may still be running; retained journal requires reconciliation")
    overlay = previous["overlay"]
    config = target_config(overlay, previous["volume"])
    compose(overlay, "stop", "-t", "20", *CORES)
    start_db(overlay)
    verify_live_db(previous)
    start_core(overlay)
    wait_for_health(image_ids(config, CORES))


def receipt(data, state, status, seconds, timings=None):
    now = dt.datetime.now(dt.timezone.utc)
    requested = dt.datetime.strptime(data["requestedAt"], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=dt.timezone.utc)
    return {
        "status": status, "requestedSha": data["sourceSha"], "deployedSha": state["sha"],
        "runtimeInputs": state["runtimeInputs"], "imageReferences": state["images"],
        "target": URL, "composeProject": PROJECT, "volume": state["volume"],
        "workflowRunId": data["runId"], "workflowRunAttempt": data["runAttempt"], "fastCiRunId": data["ciRunId"],
        "imageRunId": data["imageRunId"], "imageRunAttempt": data["imageRunAttempt"],
        "finishedAt": now.strftime("%Y-%m-%dT%H:%M:%SZ"), "requestedAt": data["requestedAt"],
        "durationSeconds": round(seconds, 2), "requestToHealthySeconds": max(0, round((now - requested).total_seconds())),
        "stageSeconds": timings or {},
        "migration": state["migration"], "betaReset": state["reset"], "internalHealth": "PASS",
        "httpsReadiness": "PASS", "imageIdentity": "PASS", "authenticatedSmoke": "NOT_RUN",
        "fullVerification": data["fullVerification"],
        "optimization": "Reuse exact-source image evidence and verified runtime-equivalent no-ops; compare stage timings before further changes.",
    }


def rollout(data, images, store):
    started = time.monotonic()
    policy = preflight(store)
    current_file = store / STATE_PATH
    pending_file = store / JOURNAL_PATH
    hold()
    require(git_current() == data["sourceSha"], "source is no longer master")
    current = load(current_file) if current_file.exists() else {
        "overlay": None, "volume": BASE_VOLUME, "dbIdentity": policy["initialClusterId"],
        "sha": None, "runtimeInputs": None, "images": None,
    }
    if pending_file.exists():
        pending = load(pending_file)
        # The healthy, committed release is authoritative even if its SSH response
        # was lost before the journal was cleared.
        if current["overlay"] not in pending["candidateOverlays"]:
            restore_previous(current)
        pending_file.unlink()
    live_path = verify_live_db(current)
    old_config = target_config(current["overlay"], current["volume"])
    old_ids = image_ids(old_config, CORES)
    verify_runtime(old_ids)
    isolation(current, True)
    if current["runtimeInputs"] == data["runtimeInputs"] and (
        images is None or current["sha"] == data["sourceSha"] and current["images"] == images
    ):
        return receipt(data, current, "VERIFIED_NO_OP", time.monotonic() - started)
    require(images is not None, "runtime differs; exact-source images required")
    require_rollout_capacity(live_path)
    timings = {}
    phase = time.monotonic()
    for image in images.values():
        if command("docker", "image", "inspect", image, check=False).returncode:
            command("docker", "pull", "--quiet", image, timeout=180)
    timings["pull"] = round(time.monotonic() - phase, 2)
    nonce = uuid.uuid4().hex[:8]
    sha = data["sourceSha"]
    overlay = f"candidate-{sha}-{nonce}.json"
    volume = f"{BASE_VOLUME}_{sha[:12]}_{nonce}"
    migration_needed = True
    if current["images"]:
        # Same local immutable migration image contents can be reused even when
        # registry manifest metadata changes for the new source tag.
        previous_migrator = inspect("image", current["images"]["migrations"])["Id"]
        migration_needed = inspect("image", images["migrations"])["Id"] != previous_migrator
    if not migration_needed:
        volume = current["volume"]
    image_overlay(store / overlay, images, volume)
    hold()
    require(git_current() == sha, "a newer master superseded this rollout")
    reset = False
    journal = {"candidateOverlays": [overlay]}
    atomic_json(pending_file, journal)
    phase = time.monotonic()
    try:
        if migration_needed:
            compose(current["overlay"], "stop", "-t", "20", *CORES, "db")
            db_state = inspect("container", DB)["State"]
            require(not db_state["Running"] and db_state["ExitCode"] == 0, "database did not stop cleanly")
            create_copy(volume, live_path)
            config = target_config(overlay, volume)
            start_db(overlay)
            copy_state = {"volume": volume, "dbIdentity": current["dbIdentity"]}
            verify_live_db(copy_state)
            log = store / f"migrate-{nonce}.log"
            if migrate(log, overlay) != 0:
                require(expected_reset_failure(log, config), f"migration failed; see private {log.name}")
                compose(overlay, "stop", "-t", "20", "db")
                nonce = uuid.uuid4().hex[:8]
                volume = f"{BASE_VOLUME}_{sha[:12]}_{nonce}"
                overlay = f"candidate-{sha}-{nonce}.json"
                journal["candidateOverlays"].append(overlay)
                atomic_json(pending_file, journal)
                create_copy(volume, None)
                image_overlay(store / overlay, images, volume)
                config = target_config(overlay, volume)
                start_db(overlay)
                verify_db_roles()
                reset_log = store / f"migrate-{nonce}.log"
                require(migrate(reset_log, overlay) == 0, f"fresh migration failed; see private {reset_log.name}")
                reset = True
            identity = db_identity()
        else:
            config = target_config(overlay, volume)
            identity = current["dbIdentity"]
        timings["migrationAndDbSwitch"] = round(time.monotonic() - phase, 2)
        phase = time.monotonic()
        verify_live_db({"volume": volume, "dbIdentity": identity})
        migration_head = db_query('SELECT max("MigrationId") FROM "__EFMigrationsHistory";')
        require(bool(migration_head), "database migration history is empty")
        start_core(overlay)
        wait_for_health(image_ids(config, CORES))
        timings["coreRolloutAndHealth"] = round(time.monotonic() - phase, 2)
        state = {"overlay": overlay, "sha": sha, "runtimeInputs": data["runtimeInputs"],
                 "volume": volume, "dbIdentity": identity, "images": images, "reset": reset,
                 "migration": {"status": "APPLIED" if migration_needed else "REUSED_IDENTICAL_IMAGE", "head": migration_head}}
        atomic_json(current_file, state)
    except (Refused, OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
        restore_previous(current)
        pending_file.unlink()
        reason = str(error) if isinstance(error, Refused) else type(error).__name__
        raise Refused(f"rollout failed; predecessor health restored: {reason}") from error
    pending_file.unlink()
    return receipt(data, state, "DEPLOYED", time.monotonic() - started, timings)


def preflight(store):
    policy = load(store / "target.json")
    require(policy["classification"] == "disposable-beta" and policy["project"] == PROJECT
            and policy["database"] == "auditsphere" and policy["initialVolume"] == BASE_VOLUME
            and policy["machineIdSha256"] == sha256(Path("/etc/machine-id"))
            and policy["baseComposeSha256"] == sha256(Path("compose.yaml"))
            and policy["baseOverrideSha256"] == sha256(Path("compose.transferred-images.json")),
            "host or operator-approved beta target configuration differs")
    return policy


def verify_enrolled_target(store):
    policy = preflight(store)
    current_file = store / STATE_PATH
    current = load(current_file) if current_file.exists() else {
        "overlay": None, "volume": BASE_VOLUME, "dbIdentity": policy["initialClusterId"],
    }
    verify_live_db(current)
    config = target_config(current["overlay"], current["volume"])
    isolation(current, True)
    verify_runtime(image_ids(config, CORES))
    return "Verified enrolled GBS beta target, runtime roles, mounts, and HTTPS readiness."


def main():
    try:
        os.umask(0o077)
        os.chdir(ROOT)
        store = Path("private/beta-release")
        secure_dir(store)
        require(sys.argv[1:] in ([], ["--preflight"]), "unsupported operation")
        data, images = (None, None) if sys.argv[1:] else request(sys.stdin.buffer.read(65537))
        with (store / LOCK_PATH).open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            if data is None:
                print(verify_enrolled_target(store))
                return 0
            result = rollout(data, images, store)
            atomic_json(store / f"receipt-{data['runId']}-{data['runAttempt']}.json", result)
            print(json.dumps(result, sort_keys=True))
    except (Refused, OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
        # Parsing errors and unexpected topology must not reveal Compose contents.
        detail = str(error) if isinstance(error, Refused) else type(error).__name__
        print(f"Beta release refused: {detail}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
