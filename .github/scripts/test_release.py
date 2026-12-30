import hashlib
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import release


SHA = "a" * 40
VERSION = "0.1.0"


def archive(files):
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as entries:
        for name, content in files.items():
            entries.writestr(name, content)
    return data.getvalue()


class ReleaseTests(unittest.TestCase):
    def test_only_branch_pushes_publish_and_only_the_default_branch_is_stable(self):
        for event, ref, expected in (
            ("push", "refs/heads/main", "default"), ("push", "refs/heads/feature/one", "branch"),
            ("push", "refs/heads/release/0.1.0", "beta"),
            ("pull_request", "refs/pull/1/merge", None), ("pull_request_target", "refs/heads/main", None),
            ("push", "refs/tags/0.1.0", None), ("workflow_dispatch", "refs/heads/main", None),
        ):
            with self.subTest(event=event, ref=ref):
                self.assertEqual(release.push_kind(event, ref, "main"), expected)
        gitversion = {"Sha": SHA, "MajorMinorPatch": VERSION, "CommitsSinceVersionSource": 2,
                      "AssemblySemVer": "0.1.0.2", "AssemblySemFileVer": "0.1.0.2"}
        self.assertEqual(release.version_values(gitversion, SHA, "default")["version"], VERSION)
        first = release.version_values(gitversion, SHA, "branch")
        self.assertEqual(first, release.version_values(gitversion, SHA, "branch"))
        other = "b" * 40
        self.assertNotEqual(first["version"], release.version_values(dict(gitversion, Sha=other), other, "branch")["version"])
        with self.assertRaisesRegex(ValueError, "event commit"):
            release.version_values(gitversion, other, "default")

    def test_default_branch_rebuild_after_tag_uses_original_package_and_dll_versions(self):
        original = {"Sha": SHA, "MajorMinorPatch": VERSION, "CommitsSinceVersionSource": 9,
                    "AssemblySemVer": "0.1.0.9", "AssemblySemFileVer": "0.1.0.9"}
        tagged = dict(original, MajorMinorPatch="0.1.1", CommitsSinceVersionSource=0)
        self.assertEqual(release.version_values(original, SHA, "default"),
                         release.version_values(tagged, SHA, "default", ["other", VERSION]))
        with self.assertRaisesRegex(ValueError, "multiple stable"):
            release.version_values(tagged, SHA, "default", [VERSION, "0.1.1"])

    @patch("release.publish")
    def test_release_branch_refuses_other_versions_and_never_creates_a_release(self, upload):
        ref = "refs/heads/release/0.1.0"
        gitversion = {"Sha": SHA, "BranchName": "release/0.1.0", "MajorMinorPatch": VERSION,
                      "SemVer": "0.1.0-beta.12", "AssemblySemVer": "0.1.0.12", "AssemblySemFileVer": "0.1.0.12"}
        self.assertEqual(release.version_values(gitversion, SHA, "beta", ref=ref)["version"], gitversion["SemVer"])
        with self.assertRaisesRegex(ValueError, "release branch"):
            release.version_values(dict(gitversion, BranchName="main"), SHA, "beta", ref=ref)
        context = {"GITHUB_EVENT_NAME": "push", "GITHUB_REF": ref, "DEFAULT_BRANCH": "main", "GITHUB_SHA": SHA}
        for version in (VERSION, "0.1.1-beta.12", "0.1.0-ci.12.gabcdef", "0.1.0-beta", "0.1.0-beta.01"):
            with self.subTest(version=version), self.assertRaisesRegex(ValueError, "numbered beta"):
                release.version_values(dict(gitversion, SemVer=version), SHA, "beta", ref=ref)
            with patch.dict("os.environ", context | {"PACKAGE_VERSION": version}), \
                    patch("sys.argv", ["release.py", "publish", "feed"]), self.assertRaisesRegex(ValueError, "numbered beta"):
                release.main()
        with patch.dict("os.environ", context | {"PACKAGE_VERSION": gitversion["SemVer"]}), \
                patch("sys.argv", ["release.py", "release"]), self.assertRaises(SystemExit):
            release.main()
        upload.assert_not_called()

    def test_all_seven_artifacts_are_required_after_download(self):
        self.assertEqual(len(release.PACKAGE_IDS), 7)
        self.assertIn("DavidHome.Optimizely.JobLogger.Contracts", release.PACKAGE_IDS)
        self.assertIn("DavidHome.Optimizely.JobLogger.Models", release.PACKAGE_IDS)
        with tempfile.TemporaryDirectory() as directory:
            feed = Path(directory)
            files = []
            for name in sorted(release.PACKAGE_IDS):
                path = feed / f"{name}.{VERSION}.nupkg"
                metadata = f"<package><metadata><id>{name}</id><version>{VERSION}</version></metadata></package>"
                path.write_bytes(archive({name + ".nuspec": metadata}))
                files.append(path)
            manifest = "".join(f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}\n" for p in files).encode()
            (feed / "SHA256SUMS").write_bytes(manifest)
            digest = hashlib.sha256(manifest).hexdigest()
            verified = release.verified_files(feed, digest, VERSION)
            self.assertCountEqual(verified, files)
            self.assertEqual([path.name for path in verified], [f"{name}.{VERSION}.nupkg" for name in release.PACKAGE_IDS])
            with self.assertRaisesRegex(ValueError, "manifest"):
                release.verified_files(feed, "0" * 64, VERSION)
            files[0].write_bytes(b"different")
            with self.assertRaisesRegex(ValueError, "tested package"):
                release.verified_files(feed, digest, VERSION)

    def test_legacy_cms13_identity_is_rejected_even_with_a_matching_checksum(self):
        legacy = "DavidHome.Optimizely.JobLogger"
        adapter = legacy + ".CMS13"
        with tempfile.TemporaryDirectory() as directory:
            feed = Path(directory)
            for filename_id, nuspec_id, expected_error in (
                (legacy, legacy, "Unexpected package filename"),
                (adapter, legacy, "wrong NuGet identity"),
            ):
                with self.subTest(filename_id=filename_id):
                    path = feed / f"{filename_id}.{VERSION}.nupkg"
                    metadata = f"<package><metadata><id>{nuspec_id}</id><version>{VERSION}</version></metadata></package>"
                    path.write_bytes(archive({filename_id + ".nuspec": metadata}))
                    manifest = f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.name}\n".encode()
                    (feed / "SHA256SUMS").write_bytes(manifest)
                    with self.assertRaisesRegex(ValueError, expected_error):
                        release.verified_files(feed, hashlib.sha256(manifest).hexdigest(), VERSION)

    @patch("release.github")
    def test_release_at_exact_sha_is_idempotent_and_refuses_a_conflicting_tag(self, api):
        refs, releases = {}, {}
        writes = []

        def handle(method, path, data=None):
            if method == "GET":
                return {**refs, **releases}.get(path)
            writes.append((path, data))
            if path == "git/refs":
                refs["git/ref/tags/0.1.0"] = {"object": {"type": "commit", "sha": data["sha"]}}
            if path == "releases":
                releases["releases/tags/0.1.0"] = {"draft": False, "prerelease": False}

        api.side_effect = handle
        release.release(VERSION, SHA, "Changelog notes")
        release.release(VERSION, SHA, "Changelog notes")
        self.assertEqual(writes, [
            ("git/refs", {"ref": "refs/tags/0.1.0", "sha": SHA}),
            ("releases", {"tag_name": VERSION, "target_commitish": SHA, "name": "Release 0.1.0", "body": "Changelog notes"}),
        ])
        with self.assertRaisesRegex(ValueError, "different commit"):
            release.release(VERSION, "b" * 40, "Other notes")
        self.assertEqual(len(writes), 2)

    @patch("release.github")
    def test_annotated_tags_are_peeled_before_comparing_the_commit(self, api):
        api.side_effect = [{"object": {"type": "tag", "sha": "tag-object"}}, {"object": {"type": "commit", "sha": SHA}}]
        self.assertTrue(release.checked_tag(VERSION, SHA))

    @patch("release.publish")
    @patch("release.verified_files")
    @patch("release.github")
    def test_entry_points_exclude_pr_tag_deletion_and_a_conflicting_stable_tag(self, api, verify, upload):
        context = {"DEFAULT_BRANCH": "main", "GITHUB_SHA": SHA, "PACKAGE_VERSION": VERSION,
                   "MANIFEST_SHA": "0" * 64}
        for event, ref, deleted in (("pull_request", "refs/pull/42/merge", "false"),
                                    ("push", "refs/tags/0.1.0", "false"), ("push", "refs/heads/main", "true")):
            with self.subTest(event=event, ref=ref), patch.dict("os.environ", context | {
                    "GITHUB_EVENT_NAME": event, "GITHUB_REF": ref, "EVENT_DELETED": deleted}):
                for args in (["publish", "local-feed"], ["release"]):
                    with patch("sys.argv", ["release.py", *args]), self.assertRaises(SystemExit):
                        release.main()
        verify.assert_not_called()
        api.assert_not_called()
        api.return_value = {"object": {"type": "commit", "sha": "b" * 40}}
        with patch.dict("os.environ", context | {"GITHUB_EVENT_NAME": "push", "GITHUB_REF": "refs/heads/main",
                                                  "EVENT_DELETED": "false"}), \
                patch("sys.argv", ["release.py", "publish", "local-feed"]), self.assertRaisesRegex(ValueError, "different commit"):
            release.main()
        upload.assert_not_called()

    @patch.dict("os.environ", {"NUGET_API_KEY": "unused-in-test"})
    @patch("release.subprocess.run")
    @patch("release.published_package")
    def test_retry_pushes_only_missing_packages_and_checks_all_existing_payloads_first(self, get_package, push):
        with tempfile.TemporaryDirectory() as directory:
            files = [Path(directory) / f"{name}.{VERSION}.nupkg" for name in ("Core", "Adapter")]
            blobs = {"Core.nuspec": "metadata", "lib/net8.0/Core.dll": b"IL", "module.zip": archive({"module.config": "config"})}
            for path in files:
                path.write_bytes(archive(blobs))
            signed = archive({**blobs, ".signature.p7s": "repository signature"})
            push.return_value.returncode = 0
            get_package.side_effect = [signed, None]
            release.publish(files, VERSION)
            self.assertEqual(push.call_count, 1)
            self.assertIn(str(files[1]), push.call_args.args[0])
            push.reset_mock()
            get_package.side_effect = [None, archive({**blobs, "module.zip": archive({"module.config": "changed"})})]
            with self.assertRaisesRegex(ValueError, "different payload"):
                release.publish(files, VERSION)
            push.assert_not_called()
