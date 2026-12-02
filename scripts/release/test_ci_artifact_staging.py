import hashlib
import io
from pathlib import Path
import tarfile
import tempfile
import unittest
import zipfile

from stage_fast_ci_artifact import stage


class ArtifactStagingTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.archive = root / "artifact.zip"
        self.destination = root / "staged"

    def package(self, names, kind="api-publish"):
        payload = io.BytesIO()
        with tarfile.open(fileobj=payload, mode="w") as tar:
            for name in names:
                member = tarfile.TarInfo(name)
                member.size = 1
                tar.addfile(member, io.BytesIO(b"x"))
        with zipfile.ZipFile(self.archive, "w") as archive:
            archive.writestr(f"{kind}.tar", payload.getvalue())
        return "sha256:" + hashlib.sha256(self.archive.read_bytes()).hexdigest()

    def test_reuses_complete_publication(self):
        digest = self.package(["AuditSphereOps.Api.dll", "AuditSphereOps.Api.deps.json",
                               "AuditSphereOps.Api.runtimeconfig.json", "ui/index.html"])
        stage(self.archive, digest, self.destination, "api-publish")
        self.assertEqual((self.destination / "ui/index.html").read_bytes(), b"x")

    def test_worker_requires_its_own_runtime_publication(self):
        files = ["AuditSphereOps.Worker.dll", "AuditSphereOps.Worker.deps.json"]
        with self.assertRaisesRegex(ValueError, "incomplete worker-publish"):
            stage(self.archive, self.package(files, "worker-publish"), self.destination, "worker-publish")
        files.append("AuditSphereOps.Worker.runtimeconfig.json")
        stage(self.archive, self.package(files, "worker-publish"), self.destination, "worker-publish")
        self.assertTrue((self.destination / files[-1]).is_file())

    def test_rejects_modified_archive_before_extraction(self):
        self.package(["ui/index.html"])
        with self.assertRaisesRegex(ValueError, "digest mismatch"):
            stage(self.archive, "sha256:" + "0" * 64, self.destination, "api-publish")
        self.assertFalse(self.destination.exists())

    def test_rejects_escape_and_incomplete_publication(self):
        with self.assertRaises(tarfile.FilterError):
            stage(self.archive, self.package(["../escaped"]), self.destination, "api-publish")
        with self.assertRaisesRegex(ValueError, "incomplete"):
            stage(self.archive, self.package(["ui/index.html"]), self.destination, "api-publish")

    def test_stages_only_the_verified_linux_x64_bundle(self):
        # ELF magic, 64-bit little-endian layout, then the x86-64 machine ID at byte 18.
        bundle = b"\x7fELF\x02\x01" + b"\x00" * 12 + b"\x3e\x00"
        with zipfile.ZipFile(self.archive, "w") as archive:
            archive.writestr("efbundle", bundle)
        digest = "sha256:" + hashlib.sha256(self.archive.read_bytes()).hexdigest()

        stage(self.archive, digest, self.destination, "migration-bundle")

        self.assertEqual((self.destination / "efbundle").read_bytes(), bundle)

    def test_rejects_a_wrong_architecture_or_unexpected_bundle_members(self):
        arm64_bundle = b"\x7fELF\x02\x01" + b"\x00" * 12 + b"\xb7\x00"
        with zipfile.ZipFile(self.archive, "w") as archive:
            archive.writestr("efbundle", arm64_bundle)
        digest = "sha256:" + hashlib.sha256(self.archive.read_bytes()).hexdigest()
        with self.assertRaisesRegex(ValueError, "Linux x64"):
            stage(self.archive, digest, self.destination, "migration-bundle")
        with zipfile.ZipFile(self.archive, "a") as archive:
            archive.writestr("../escaped", b"x")
        digest = "sha256:" + hashlib.sha256(self.archive.read_bytes()).hexdigest()
        with self.assertRaisesRegex(ValueError, "artifact members"):
            stage(self.archive, digest, self.destination, "migration-bundle")
        self.assertFalse(self.destination.exists())
