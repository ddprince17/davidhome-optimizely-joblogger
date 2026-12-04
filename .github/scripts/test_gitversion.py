"""Exercise the pinned GitVersion tool against disposable branch and tag history."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

import release


ROOT = Path(__file__).resolve().parents[2]


class GitVersionTests(unittest.TestCase):
    def test_release_branch_first_beta_retry_and_next_commit(self):
        with tempfile.TemporaryDirectory(prefix="joblogger-gitversion-") as directory:
            repo = Path(directory)
            (repo / ".config").mkdir()
            shutil.copy(ROOT / ".config/dotnet-tools.json", repo / ".config")
            shutil.copy(ROOT / "GitVersion.yml", repo)
            env = {k: v for k, v in os.environ.items() if not k.startswith("GITHUB_")}

            def git(*args):
                return subprocess.check_output(["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                                                *args], cwd=repo, env=env, text=True).strip()

            def version(branch, event="push"):
                sha = git("rev-parse", "HEAD")
                ref = f"refs/{branch}" if event == "pull_request" else f"refs/heads/{branch}"
                runner = env | {"GITHUB_ACTIONS": "true", "GITHUB_WORKSPACE": str(repo), "GITHUB_REF": ref,
                                "GITHUB_SHA": sha, "GITHUB_EVENT_NAME": event}
                raw = subprocess.check_output(["dotnet", "tool", "run", "dotnet-gitversion", "--", "/nofetch",
                                               "/nonormalize", "/nocache", "/output", "json"], cwd=repo, env=runner, text=True)
                result = json.loads(raw)
                kind = release.push_kind(event, ref, "main")
                package = release.version_values(result, sha, kind, git("tag", "--points-at", sha).splitlines(), ref=ref)
                if kind == "beta":
                    self.assertEqual(package["version"], result["SemVer"])
                return package["version"]

            git("init", "-q", "-b", "main")
            git("add", ".")
            git("commit", "-qm", "Baseline")
            self.assertEqual(version("main"), "0.1.0")
            git("switch", "-qc", "release/0.1.0")
            git("commit", "-q", "--allow-empty", "-m", "First beta")
            first = version("release/0.1.0")
            self.assertRegex(first, r"^0\.1\.0-beta\.\d+$")
            self.assertEqual(version("release/0.1.0"), first)
            git("commit", "-q", "--allow-empty", "-m", "Next beta")
            self.assertEqual(version("release/0.1.0"), f"0.1.0-beta.{int(first.rsplit('.', 1)[1]) + 1}")
            git("switch", "-qc", "feature/example", "main")
            git("commit", "-q", "--allow-empty", "-m", "Ordinary branch")
            self.assertRegex(version("feature/example"), r"^0\.1\.0-ci\.\d+\.g[0-9a-f]{12}$")
            git("switch", "-qc", "pull/42/merge", "main")
            git("merge", "-q", "--no-ff", "release/0.1.0", "-m", "PR merge")
            self.assertRegex(version("pull/42/merge", "pull_request"), r"^0\.1\.0-ci\.\d+\.g[0-9a-f]{12}$")
            git("switch", "-q", "main")
            git("tag", "0.1.0")
            self.assertEqual(version("main"), "0.1.0")
            git("commit", "-q", "--allow-empty", "-m", "Next stable")
            self.assertEqual(version("main"), "0.1.1")
