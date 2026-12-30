"""Version, verify and publish the packages from one GitHub Actions run."""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import Request, urlopen
import xml.etree.ElementTree as ET
import zipfile


NUMBER = r"(?:0|[1-9][0-9]*)"
STABLE = rf"{NUMBER}\.{NUMBER}\.{NUMBER}"
RELEASE_REF = "refs/heads/release/"
# Publish the new identities and their prerequisites before packages that require them.
PACKAGE_IDS = tuple(
    f"DavidHome.Optimizely.JobLogger.{suffix}"
    for suffix in ("Models", "Contracts", "Core", "Storage.AzureBlob", "Telemetry.ApplicationInsights", "CMS12", "CMS13")
)


def push_kind(event, ref, default_branch, deleted=False):
    if deleted or event != "push" or not ref.startswith("refs/heads/"):
        return None
    if ref.startswith(RELEASE_REF):
        return "beta"
    return "default" if ref == f"refs/heads/{default_branch}" else "branch"


def check_beta(ref, version):
    base = ref.removeprefix(RELEASE_REF)
    if not re.fullmatch(STABLE, base) or not re.fullmatch(rf"{re.escape(base)}-beta\.{NUMBER}", version):
        raise ValueError(f"{ref} requires a numbered beta of its exact branch version, got {version}")


def version_values(gitversion, sha, kind, tags=(), *, ref=""):
    if gitversion["Sha"] != sha or not re.fullmatch(r"[0-9a-f]{40}", sha):
        raise ValueError("GitVersion did not evaluate the checked-out event commit")
    version = gitversion["MajorMinorPatch"]
    if kind == "default":
        numbers = [tag for tag in tags if re.fullmatch(STABLE, tag)]
        if len(numbers) > 1:
            raise ValueError("The release commit has multiple stable version tags")
        if numbers:
            version = numbers[0]
        # A tag resets GitVersion's commit distance. The original and rebuilt stable DLLs must agree.
        return {"version": version, "assembly": f"{version}.0", "file": f"{version}.0"}
    if kind == "beta":
        if gitversion["BranchName"] != ref.removeprefix("refs/heads/"):
            raise ValueError("GitVersion did not evaluate the release branch")
        version = gitversion["SemVer"]
        check_beta(ref, version)
    else:
        distance = int(gitversion["CommitsSinceVersionSource"])
        version += f"-ci.{distance}.g{sha[:12]}"
    return {"version": version, "assembly": gitversion["AssemblySemVer"], "file": gitversion["AssemblySemFileVer"]}


def verified_files(feed, manifest_sha, version):
    manifest = (feed / "SHA256SUMS").read_bytes()
    if hashlib.sha256(manifest).hexdigest() != manifest_sha:
        raise ValueError("The downloaded checksum manifest differs from the tested artifact")
    expected = {f"{name}.{version}.nupkg": name for name in PACKAGE_IDS}
    files = []
    for line in manifest.decode("utf-8").splitlines():
        digest, filename = line.split("  ", 1)
        if Path(filename).name != filename or filename not in expected:
            raise ValueError(f"Unexpected package filename {filename!r}")
        path = feed / filename
        if hashlib.sha256(path.read_bytes()).hexdigest() != digest:
            raise ValueError(f"{filename} differs from the tested package")
        name = expected[filename]
        with zipfile.ZipFile(path) as package:
            if [p for p in package.namelist() if p.endswith(".nuspec")] != [name + ".nuspec"]:
                raise ValueError(f"{filename} has the wrong nuspec")
            meta = ET.fromstring(package.read(name + ".nuspec")).find("{*}metadata")
            if meta is None or meta.findtext("{*}id") != name or meta.findtext("{*}version") != version:
                raise ValueError(f"{filename} has the wrong NuGet identity")
        files.append(path)
    if (len(files) != len(expected) or {p.name for p in files} != set(expected)
            or set(files) != set(feed.glob("*.nupkg"))):
        raise ValueError(f"Expected exactly the {len(expected)} tested packages")
    return [feed / filename for filename in expected]


def github(method, path, data=None):
    url = f"{os.environ['GITHUB_API_URL']}/repos/{os.environ['GITHUB_REPOSITORY']}/{path}"
    headers = {"Authorization": "Bearer " + os.environ["GH_TOKEN"], "Accept": "application/vnd.github+json",
               "Content-Type": "application/json"}
    request = Request(url, method=method, headers=headers, data=json.dumps(data).encode() if data is not None else None)
    try:
        with urlopen(request, timeout=45) as response:
            return json.load(response)
    except HTTPError as error:
        if method == "GET" and error.code == 404:
            return None
        raise


def checked_tag(version, sha):
    ref = github("GET", "git/ref/tags/" + quote(version, safe=""))
    if ref is None:
        return False
    obj = ref["object"]
    while obj["type"] == "tag":
        obj = github("GET", "git/tags/" + obj["sha"])["object"]
    if obj["type"] != "commit" or obj["sha"] != sha:
        raise ValueError(f"Tag {version} already points to a different commit")
    return True


def published_package(name, version):
    package, version = name.lower(), version.lower()
    url = f"https://api.nuget.org/v3-flatcontainer/{package}/{version}/{package}.{version}.nupkg"
    try:
        with urlopen(url, timeout=45) as response:
            return response.read()
    except HTTPError as error:
        if error.code == 404:
            return None
        raise


def payload(data, *, nuget=True):
    # NuGet.org adds its repository signature. Compare the installable payload, including
    # the nuspec/commit and every module member, independently of ZIP timestamps.
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        result = {}
        for item in archive.infolist():
            name = item.filename
            if item.is_dir():
                continue
            if nuget and (name in {".signature.p7s", "[Content_Types].xml", "_rels/.rels"} or name.startswith("package/services/metadata/")):
                continue
            content = archive.read(item)
            result[name] = payload(content, nuget=False) if name.endswith(".zip") else hashlib.sha256(content).digest()
        return result


def publish(files, version):
    pending = []
    for path in files:
        package = path.name.removesuffix(f".{version}.nupkg")
        existing = published_package(package, version)
        if existing is None:
            pending.append(path)
        elif payload(existing) != payload(path.read_bytes()):
            raise ValueError(f"NuGet.org already has a different payload for {package} {version}")
        else:
            print(f"{package} {version} already contains the tested payload.")
    for path in pending:
        command = ["dotnet", "nuget", "push", str(path), "--source", "https://api.nuget.org/v3/index.json",
                   "--api-key", os.environ["NUGET_API_KEY"]]
        if subprocess.run(command).returncode:
            # A newly uploaded package may still be indexing. A rerun verifies it before skipping.
            raise RuntimeError(f"NuGet push failed for {path.name}")


def release(version, sha, notes):
    if not checked_tag(version, sha):
        try:
            github("POST", "git/refs", {"ref": f"refs/tags/{version}", "sha": sha})
        except HTTPError as error:
            if error.code != 422 or not checked_tag(version, sha):
                raise
    release_path = "releases/tags/" + quote(version, safe="")
    existing = github("GET", release_path)
    if existing is not None:
        if existing["draft"] or existing["prerelease"]:
            raise ValueError(f"Tag {version} has an existing draft or prerelease")
        print(f"Release {version} already exists at {sha}.")
        return
    github("POST", "releases", {"tag_name": version, "target_commitish": sha, "name": f"Release {version}", "body": notes})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("version").add_argument("gitversion", type=Path)
    for name in ("verify", "publish"):
        cmd = commands.add_parser(name)
        cmd.add_argument("feed", type=Path)
    commands.add_parser("release")
    args = parser.parse_args()
    ref = os.environ["GITHUB_REF"]
    kind = push_kind(os.environ["GITHUB_EVENT_NAME"], ref, os.environ["DEFAULT_BRANCH"],
                     os.environ.get("EVENT_DELETED") == "true")
    sha = os.environ["GITHUB_SHA"]
    if args.command == "version":
        tags = subprocess.check_output(["git", "tag", "--points-at", sha], text=True).splitlines() if kind == "default" else ()
        values = version_values(json.loads(args.gitversion.read_text()), sha, kind, tags, ref=ref)
        for key, value in values.items():
            print(f"{key}={value}")
        return
    version = os.environ["PACKAGE_VERSION"]
    if args.command == "release":
        if kind != "default":
            sys.exit("A release requires a default-branch push")
        release(version, sha, Path("CHANGELOG").read_text(encoding="utf-8"))
        return
    if args.command == "publish" and kind is None:
        sys.exit("Publication requires a branch push")
    if args.command == "publish" and kind == "beta":
        check_beta(ref, version)
    files = verified_files(args.feed, os.environ["MANIFEST_SHA"], version)
    if args.command == "publish":
        if kind == "default":
            checked_tag(version, sha)
        publish(files, version)


if __name__ == "__main__":
    main()
