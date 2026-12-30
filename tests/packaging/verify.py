"""Verify one local JobLogger release and run its sample with each supported binding."""

import argparse
import base64
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[2]
MODULE = "DavidHome.Optimizely.JobLogger"
CMS12 = MODULE + ".CMS12"
CMS13 = MODULE + ".CMS13"
MODELS = MODULE + ".Models"
CONTRACTS = MODULE + ".Contracts"
CORE = MODULE + ".Core"
AZURE = MODULE + ".Storage.AzureBlob"
TELEMETRY = MODULE + ".Telemetry.ApplicationInsights"
SHARED = (MODELS, CONTRACTS, CORE, AZURE, TELEMETRY)
LOGGING = "Microsoft.Extensions.Logging.Abstractions"
REPOSITORY = "https://github.com/ddprince17/davidhome-optimizely-joblogger"
SHARED_TAGS = {"DavidHome", "Optimizely", "EPiServer", "scheduled-jobs", "logging"}
PACKAGE_METADATA = {
    CMS13: ("Optimizely CMS 13", "CMS 13", {"CMS13", "Monaco", "log-viewer"}),
    CMS12: ("Optimizely CMS 12", "CMS 12", {"CMS12", "Monaco", "log-viewer"}),
    MODELS: ("Models", "execution reports", {"models", "execution-reports", "log-entries"}),
    CONTRACTS: ("Contracts", "typed job loggers", {"contracts", "abstractions", "structured-logging"}),
    CORE: ("Core", "structured job logs", {"structured-logging", "execution-reports", "dependency-injection"}),
    AZURE: ("Azure Blob Storage", "Azure Blob Storage", {"Azure", "Blob-Storage", "append-blobs"}),
    TELEMETRY: ("Application Insights", "Application Insights", {"Azure-Monitor", "Application-Insights", "telemetry"}),
}
MODULE_PATH = f"modules/_protected/{MODULE}/{MODULE}.zip"
FRAMEWORKS = {
    CMS13: {"net10.0"},
    CMS12: {"net8.0"},
    **{name: {"net8.0", "net10.0"} for name in SHARED},
}
INTERNAL_DEPS = {
    CMS13: (CORE, AZURE), CMS12: (CORE, AZURE), CORE: (CONTRACTS,), CONTRACTS: (MODELS,),
    MODELS: (), AZURE: (CORE,), TELEMETRY: (CORE,),
}


def check(actual, expected, label):
    if actual != expected:
        raise ValueError(f"{label}: expected {expected!r}, got {actual!r}")


def check_metadata(package, meta, name, version, expected_commit):
    title_role, description_role, role_tags = PACKAGE_METADATA[name]
    title = meta.findtext("{*}title", "")
    check(title.startswith("DavidHome JobLogger") and title_role in title, True, name + " title")
    description = meta.findtext("{*}description", "")
    check(description_role in description and description != title, True, name + " description")
    tags = set(meta.findtext("{*}tags", "").split())
    check((SHARED_TAGS | role_tags) - tags, set(), name + " missing search tags")
    check(meta.findtext("{*}authors"), "ddprince", name + " authors")
    check("davidhome.net" in meta.findtext("{*}copyright", ""), True, name + " copyright")
    check(meta.findtext("{*}projectUrl"), REPOSITORY, name + " project URL")
    repository = meta.find("{*}repository")
    if repository is None:
        raise ValueError(f"{name} has no source repository")
    check(repository.get("type"), "git", name + " repository type")
    check(repository.get("url"), REPOSITORY, name + " repository URL")
    commit = repository.get("commit")
    if expected_commit is not None:
        check(commit, expected_commit, name + " repository commit")

    check(meta.findtext("{*}license"), "MIT", name + " license")
    check(meta.find("{*}license").get("type"), "expression", name + " license type")
    check(meta.findtext("{*}readme"), "README.md", name + " readme")
    check(meta.findtext("{*}icon"), "icon.png", name + " icon")
    for asset in ("README.md", "LICENSE", "icon.png"):
        if asset not in package.namelist():
            raise ValueError(f"{name} is missing embedded {asset}")
    check(package.read("LICENSE") == (ROOT / "LICENSE").read_bytes(), True, name + " license text")
    icon = package.read("icon.png")
    check(icon[:16], b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR", name + " PNG header")
    check(struct.unpack(">II", icon[16:24]), (180, 180), name + " icon dimensions")
    check(icon == (ROOT / "assets/icon.png").read_bytes(), True, name + " embedded icon")

    source = f"{REPOSITORY}/tree/{commit}" if commit else REPOSITORY
    template = (ROOT / "assets/README.md").read_text(encoding="utf-8")
    expected_readme = template.replace("{{version}}", version).replace("{{source}}", source)
    readme = package.read("README.md").decode("utf-8-sig").strip()
    check(readme.splitlines(), expected_readme.strip().splitlines(), name + " gallery README")
    for package_id in (CMS12, CMS13, CONTRACTS, MODELS):
        check(f"dotnet add package {package_id} --version {version}" in readme, True, name + " install command")
    check(f"dotnet add package {MODULE} " in readme, False, name + " legacy install command")
    check(f"]({source})" in readme, True, name + " documentation link")

    notes = (ROOT / "CHANGELOG").read_text(encoding="utf-8").strip()
    if commit:
        notes += f"\n\n{REPOSITORY}/blob/{commit}/CHANGELOG"
    check(meta.findtext("{*}releaseNotes", "").splitlines(), notes.splitlines(), name + " release notes")


def check_module(blob, version, client_files):
    with zipfile.ZipFile(io.BytesIO(blob)) as module:
        manifest = ET.fromstring(module.read("module.config"))
        check(manifest.get("name"), MODULE, "Module name")
        check(manifest.get("clientResourceRelativePath"), version, "Client resource version")
        check(manifest.find("assemblies/add").get("assembly"), MODULE, "Module assembly")
        status = manifest.find("clientResources/add[@name='admin'][@resourceType='Script']")
        check(status is not None and status.get("path"), "joblogger-status.js", "CMS live status script")
        files = {item.filename for item in module.infolist() if not item.is_dir()}
        check(files, {"module.config"} | {f"{version}/{name}" for name in client_files}, "Module contents")
        for name, path in client_files.items():
            check(hashlib.sha256(module.read(f"{version}/{name}")).digest(),
                  hashlib.sha256(path.read_bytes()).digest(), name)


def inspect_packages(feed, expected_version, expected_commit):
    frontend = ROOT / "src" / MODULE / "ClientResources"
    client_files = {p.relative_to(frontend).as_posix(): p for p in frontend.rglob("*") if p.is_file()}
    for required in ("joblogger.js", "joblogger-status.js", "joblogger.css", "editor.worker.js"):
        if required not in client_files:
            raise ValueError(f"Build the frontend first. Missing {required}")

    versions, hashes, modules = set(), {}, {}
    for path in sorted(feed.glob("*.nupkg")):
        with zipfile.ZipFile(path) as package:
            nuspec, = (n for n in package.namelist() if n.endswith(".nuspec"))
            meta = ET.fromstring(package.read(nuspec)).find("{*}metadata")
            name, version = meta.findtext("{*}id"), meta.findtext("{*}version")
            if name not in FRAMEWORKS:
                raise ValueError(f"Unexpected package in release feed: {name}")
            if expected_version is not None:
                check(version, expected_version, name + " release version")
            check(path.name, f"{name}.{version}.nupkg", name + " filename")
            versions.add(version)
            if name in hashes:
                raise ValueError(f"Use a feed containing one release. Duplicate {name}")
            hashes[name] = base64.b64encode(hashlib.sha512(path.read_bytes()).digest()).decode()
            check_metadata(package, meta, name, version, expected_commit)
            adapter = name in (CMS12, CMS13)
            assembly = MODULE if adapter else name
            libs = {n for n in package.namelist() if n.startswith("lib/") and n.endswith(".dll")}
            check(libs, {f"lib/{tfm}/{assembly}.dll" for tfm in FRAMEWORKS[name]}, name + " libraries")
            groups = meta.findall("{*}dependencies/{*}group")
            check({g.get("targetFramework") for g in groups}, FRAMEWORKS[name], name + " dependency groups")
            if name in (MODELS, CONTRACTS):
                check(meta.findall(".//{*}frameworkReference"), [], name + " shared framework references")
            for group in groups:
                deps = {d.get("id"): d.get("version") for d in group}
                check({n: v for n, v in deps.items() if n.startswith(MODULE)},
                      {n: version for n in INTERNAL_DEPS[name]}, name + " release dependencies")
                if name in (MODELS, CONTRACTS):
                    check(set(deps), {LOGGING, *INTERNAL_DEPS[name]}, name + " dependency boundary")
                cms = {n: v for n, v in deps.items() if n.lower().startswith(("episerver.", "optimizely."))}
                if adapter:
                    major = 12 if name == CMS12 else 13
                    check(set(cms), {"EPiServer.CMS.AspNetCore.Mvc", "EPiServer.CMS.UI.Core"}, name + " CMS dependencies")
                    for dep, bounds in cms.items():
                        if not bounds.startswith(f"[{major}.") or not bounds.endswith(f", {major + 1}.0.0)"):
                            raise ValueError(f"{name}: unexpected {dep} range {bounds}")
                elif cms:
                    raise ValueError(f"{name} introduced CMS dependencies: {cms}")
            if adapter:
                targets = {entry for entry in package.namelist() if entry.startswith("buildTransitive/") and entry.endswith(".targets")}
                check(targets, {f"buildTransitive/{name}.targets"}, name + " transitive target")
                blob = package.read("contentFiles/any/any/" + MODULE_PATH)
                check_module(blob, version, client_files)
                modules[name] = hashlib.sha256(blob).digest()
    check(set(hashes), set(FRAMEWORKS), "Release packages")
    if len(versions) != 1:
        raise ValueError(f"Expected one release version, got {versions}")
    return versions.pop(), hashes, modules


def check_portable_consumer(folder, tfm, package, release, hashes, env):
    """Install a single public API package into a non-web app and exercise it."""
    folder.mkdir()
    config = folder.parent / "nuget.config"
    symbol = "CONTRACTS" if package == CONTRACTS else "MODELS"
    (folder / "Portable.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <OutputType>Exe</OutputType>
    <DefineConstants>{symbol}</DefineConstants>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{package}" Version="[{release}]" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    shutil.copy(ROOT / "tests/packaging/PortableConsumer.cs", folder)
    subprocess.run(["dotnet", "restore", "--configfile", str(config)], cwd=folder, env=env, check=True)
    assets = json.loads((folder / "obj/project.assets.json").read_text())
    allowed = {MODELS, package, LOGGING, "Microsoft.Extensions.DependencyInjection.Abstractions"}
    check({key.split("/")[0] for key in assets["targets"][tfm]}, allowed, f"{tfm} {package} package graph")
    check(set(assets["project"]["frameworks"][tfm]["frameworkReferences"]), {"Microsoft.NETCore.App"},
          f"{tfm} {package} framework references")
    for name in {MODELS, package}:
        check(assets["libraries"][f"{name}/{release}"]["sha512"], hashes[name], name + " portable package hash")
    subprocess.run(["dotnet", "build", "-c", "Release", "--no-restore"], cwd=folder, env=env, check=True)
    subprocess.run(["dotnet", str(folder / "bin/Release" / tfm / "Portable.dll")], cwd=folder, env=env, check=True)
    print(f"{tfm} {package} runs with only the base .NET runtime.", flush=True)


def write_consumer_project(project, tfm, major, adapter, release):
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <DefineConstants>CMS{major}</DefineConstants>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <NuGetAuditMode>all</NuGetAuditMode>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{adapter}" Version="[{release}]" />
    <PackageReference Include="{TELEMETRY}" Version="[{release}]" />
  </ItemGroup>
</Project>
""", encoding="utf-8")


def check_consumer(folder, tfm, major, release, hashes, modules, env, *, migrate_from=None):
    folder.mkdir()
    adapter = CMS12 if major == 12 else CMS13
    project = folder / "Consumer.csproj"
    output = folder / "bin/Release" / tfm
    published = folder.parent / (folder.name + "-publish")
    shutil.copy(ROOT / "tests/packaging/Program.cs", folder)
    shutil.copy(ROOT / "samples" / (MODULE + ".Examples") / "ProductImportJob.cs", folder)
    shutil.copy(ROOT / "tests" / (MODULE + ".Tests") / "TestStorage.cs", folder)

    def dotnet(*args):
        subprocess.run(["dotnet", *args], cwd=folder, env=env, check=True)

    if migrate_from:
        write_consumer_project(project, tfm, major, MODULE, migrate_from)
        dotnet("restore", "--use-lock-file", "--configfile", str(ROOT / "nuget.config"))
        dotnet("build", "-c", "Release", "--no-restore")
        dotnet("publish", "-c", "Release", "--no-build", "--no-restore", "-o", str(published))
        for root in (folder, output, published):
            with zipfile.ZipFile(root / MODULE_PATH) as previous:
                check(ET.fromstring(previous.read("module.config")).get("clientResourceRelativePath"),
                      migrate_from, f"{root} installed legacy CMS 13 module")

    write_consumer_project(project, tfm, major, adapter, release)
    config = str(folder.parent / "nuget.config")
    dotnet("restore", "--use-lock-file", "--configfile", config)
    dotnet("restore", "--locked-mode", "--configfile", config)
    assets = json.loads((folder / "obj/project.assets.json").read_text())
    target = assets["targets"][tfm]
    resolved = {k.split("/")[0].lower(): k for k in target}
    check({k for k in resolved if k.startswith(MODULE.lower())},
          {n.lower() for n in (adapter, *SHARED)}, f"{tfm} installed JobLogger packages")
    imports = ET.parse(folder / "obj/Consumer.csproj.nuget.g.targets").findall(".//{*}Import")
    targets = {e.get("Project").replace("\\", "/").split("/")[-1] for e in imports}
    check({t for t in targets if t.startswith(MODULE)}, {adapter + ".targets"}, f"{tfm} imported adapter target")
    for cms_pkg in ("EPiServer.CMS.AspNetCore.Mvc", "EPiServer.CMS.Core", "EPiServer.CMS.UI.Core"):
        key = resolved[cms_pkg.lower()]
        check(int(key.split("/")[1].split(".")[0]), major, f"{tfm} {key}")
    installed_libraries = {}
    for name in (adapter, *SHARED):
        key = resolved[name.lower()]
        check(assets["libraries"][key]["sha512"], hashes[name], key + " restored package hash")
        lib_tfm, assembly = ("net8.0" if name == CMS12 else tfm), (MODULE if name == adapter else name)
        library = f"lib/{lib_tfm}/{assembly}.dll"
        for kind in ("compile", "runtime"):
            check(set(target[key][kind]), {library}, f"{key} {kind}")
        relative = Path(assets["libraries"][key]["path"]) / library
        installed = next(Path(root) / relative for root in assets["packageFolders"] if (Path(root) / relative).is_file())
        installed_libraries[assembly + ".dll"] = hashlib.sha256(installed.read_bytes()).digest()

    dotnet("build", "-c", "Release", "--no-restore")
    dotnet("publish", "-c", "Release", "--no-build", "--no-restore", "-o", str(published))
    for root in (folder, output, published):
        check(hashlib.sha256((root / MODULE_PATH).read_bytes()).digest(), modules[adapter], f"{root} deployed module")
    for root in (output, published):
        for dll, digest in installed_libraries.items():
            check(hashlib.sha256((root / dll).read_bytes()).digest(), digest, f"{root} deployed {dll}")
    dotnet(str(published / "Consumer.dll"), str(major))
    print(f"{tfm} restored {adapter} with {resolved['episerver.cms.aspnetcore.mvc']} and {resolved['episerver.cms.ui.core']}", flush=True)
    if migrate_from:
        print(f"Migrated a CMS 13 consumer from {MODULE} {migrate_from} to {adapter} {release}.", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path, help="Directory containing all packages from one pack")
    parser.add_argument("--version", help="Expected release version in every package")
    parser.add_argument("--commit", help="Expected source commit in every package")
    parser.add_argument("--migrate-from", help="Also upgrade a CMS 13 consumer from this published unsuffixed beta")
    parser.add_argument("--write-checksums", action="store_true", help="Write SHA256SUMS after all consumers pass")
    args = parser.parse_args()
    feed = args.feed.resolve()
    version, hashes, modules = inspect_packages(feed, args.version, args.commit)
    with tempfile.TemporaryDirectory(prefix="joblogger-consumers-") as scratch:
        root = Path(scratch)
        config = ET.parse(ROOT / "nuget.config")
        ET.SubElement(config.find("packageSources"), "add", key="joblogger", value=str(feed))
        mapping = ET.SubElement(config.find("packageSourceMapping"), "packageSource", key="joblogger")
        ET.SubElement(mapping, "package", pattern=MODULE + "*")
        config.write(root / "nuget.config", encoding="utf-8", xml_declaration=True)
        env = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
        for package in (MODELS, CONTRACTS):
            for tfm in sorted(FRAMEWORKS[package]):
                check_portable_consumer(root / f"{package}-{tfm}", tfm, package, version, hashes, env)
        for tfm, major in (("net8.0", 12), ("net10.0", 12), ("net10.0", 13)):
            check_consumer(root / f"CMS{major}-{tfm}", tfm, major, version, hashes, modules, env)
        if args.migrate_from:
            check_consumer(root / "CMS13-upgrade", "net10.0", 13, version, hashes, modules, env,
                           migrate_from=args.migrate_from)
    if args.write_checksums:
        lines = [f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}\n" for p in sorted(feed.glob("*.nupkg"))]
        (feed / "SHA256SUMS").write_text("".join(lines), encoding="utf-8")
    consumers = "three fresh CMS projects and four plain .NET projects"
    if args.migrate_from:
        consumers += ", plus a CMS 13 upgrade"
    print(f"Verified {len(hashes)} JobLogger {version} packages in {consumers}.")


if __name__ == "__main__":
    main()
