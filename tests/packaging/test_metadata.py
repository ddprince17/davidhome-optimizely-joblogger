"""Exercise the gallery checks against a real packed Core library."""

import io
import os
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET
import zipfile

from verify import CMS13, CORE, MODULE, check_metadata


class PackageMetadataTests(unittest.TestCase):
    def setUp(self):
        feed = Path(os.environ.get("JOBLOGGER_PACKAGES", "artifacts/packages"))
        path, = feed.glob(f"{CORE}.*.nupkg")
        self.package = self.enterContext(zipfile.ZipFile(path))
        self.nuspec = self.package.read(CORE + ".nuspec")
        self.meta = ET.fromstring(self.nuspec).find("{*}metadata")
        self.version = self.meta.findtext("{*}version")
        self.commit = self.meta.find("{*}repository").get("commit")

    def test_required_gallery_fields(self):
        for field, reason in (("title", "title"), ("description", "description"), ("tags", "search tags"),
                              ("icon", "icon"), ("releaseNotes", "release notes"), ("readme", "readme"),
                              ("license", "license"), ("repository", "source repository")):
            with self.subTest(field=field):
                meta = ET.fromstring(self.nuspec).find("{*}metadata")
                meta.remove(meta.find("{*}" + field))
                with self.assertRaisesRegex(ValueError, reason):
                    check_metadata(self.package, meta, CORE, self.version, self.commit)

    def test_license_must_be_an_spdx_expression(self):
        self.meta.find("{*}license").set("type", "file")
        with self.assertRaisesRegex(ValueError, "license type"):
            check_metadata(self.package, self.meta, CORE, self.version, self.commit)

    def test_icon_file_must_be_embedded(self):
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as modified:
            for entry in self.package.namelist():
                if entry != "icon.png":
                    modified.writestr(entry, self.package.read(entry))
        with zipfile.ZipFile(data) as package, self.assertRaisesRegex(ValueError, "missing embedded icon"):
            check_metadata(package, self.meta, CORE, self.version, self.commit)

    def test_readme_with_obsolete_cms13_install_command_is_rejected(self):
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as modified:
            for entry in self.package.namelist():
                content = self.package.read(entry)
                if entry == "README.md":
                    command = f"dotnet add package {CMS13} --version".encode()
                    self.assertIn(command, content)
                    content = content.replace(command, f"dotnet add package {MODULE} --version".encode())
                modified.writestr(entry, content)
        with zipfile.ZipFile(data) as package, self.assertRaisesRegex(ValueError, "gallery README"):
            check_metadata(package, self.meta, CORE, self.version, self.commit)
