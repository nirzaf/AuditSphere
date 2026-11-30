import hashlib
import io
from pathlib import Path
import tarfile
import tempfile
import unittest
import zipfile

from stage_api_publish import stage


class ApiPublishTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.archive = root / "api.zip"
        self.destination = root / "staged"

    def package(self, names):
        payload = io.BytesIO()
        with tarfile.open(fileobj=payload, mode="w") as tar:
            for name in names:
                member = tarfile.TarInfo(name)
                member.size = 1
                tar.addfile(member, io.BytesIO(b"x"))
        with zipfile.ZipFile(self.archive, "w") as archive:
            archive.writestr("api-publish.tar", payload.getvalue())
        return "sha256:" + hashlib.sha256(self.archive.read_bytes()).hexdigest()

    def test_reuses_complete_publication(self):
        digest = self.package(["AuditSphereOps.Api.dll", "AuditSphereOps.Api.deps.json",
                               "AuditSphereOps.Api.runtimeconfig.json", "ui/index.html"])
        stage(self.archive, digest, self.destination)
        self.assertEqual((self.destination / "ui/index.html").read_bytes(), b"x")

    def test_rejects_modified_archive_before_extraction(self):
        self.package(["ui/index.html"])
        with self.assertRaisesRegex(ValueError, "digest mismatch"):
            stage(self.archive, "sha256:" + "0" * 64, self.destination)
        self.assertFalse(self.destination.exists())

    def test_rejects_escape_and_incomplete_publication(self):
        with self.assertRaises(tarfile.FilterError):
            stage(self.archive, self.package(["../escaped"]), self.destination)
        with self.assertRaisesRegex(ValueError, "incomplete"):
            stage(self.archive, self.package(["ui/index.html"]), self.destination)
