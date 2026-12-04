#!/usr/bin/env bash
set -euo pipefail
umask 077

case ${1:-all} in
    12|13) majors=("$1") ;;
    all) majors=(12 13) ;;
    *) echo "Usage: tests/Alloy/run.sh [12|13|all]" >&2; exit 2 ;;
esac

here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)
dotnet=$(realpath "$(command -v "${JOBLOGGER_DOTNET:-dotnet}")")
logs=$(mktemp -d "${JOBLOGGER_LOGS_PARENT:-${TMPDIR:-/tmp}}/joblogger-alloy-logs.XXXXXXXX")
work=$(mktemp -d "${TMPDIR:-/tmp}/joblogger-alloy.XXXXXXXX")
echo "Verification logs: $logs"
source "$here/services.sh"
cleanup() {
    local status=$?
    if stop_services; then
        rm -rf -- "$work"
    else
        echo "Cleanup failed; container IDs are in $work" >&2
        status=1
    fi
    exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

logged() {
    local log=$1
    shift
    if ! "$@" >>"$log" 2>&1; then
        tail -60 "$log" >&2
        return 1
    fi
}

fallback=${NUGET_PACKAGES:-$HOME/.nuget/packages}
restore_args=()
if [[ -d $fallback ]]; then
    restore_args+=("-p:RestoreFallbackFolders=$fallback")
fi
export DOTNET_CLI_HOME="$work/cli" NUGET_PACKAGES="$work/packages"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
export ASPNETCORE_ENVIRONMENT=Production DOTNET_ENVIRONMENT=Production
for major in "${majors[@]}"; do
    runtime=10
    if [[ $major == 12 ]]; then runtime=8; fi
    if ! "$dotnet" --list-runtimes | grep -q "^Microsoft.AspNetCore.App $runtime\."; then
        echo "Install ASP.NET Core $runtime or point JOBLOGGER_DOTNET at an installation with that runtime." >&2
        exit 1
    fi
done

# Archive the exact local production tree so building or packing cannot modify a developer's checkout.
if [[ -z ${JOBLOGGER_FEED:-} ]]; then
    sha=$(git -C "$repo" rev-parse --verify "${JOBLOGGER_SOURCE_REF:-HEAD}^{commit}")
    export JOBLOGGER_FEED="$work/feed"
    version="0.1.0-alloy.g${sha:0:12}"
    mkdir -p "$work/source" "$JOBLOGGER_FEED"
    git -C "$repo" archive "$sha" | tar -xC "$work/source"
    printf 'JobLogger package source %s\n' "$sha" | tee "$logs/packages.log"
    adapter=DavidHome.Optimizely.JobLogger
    frontend="$work/source/src/$adapter/Frontend"
    logged "$logs/packages.log" npm ci --prefix "$frontend" --no-audit --no-fund
    logged "$logs/packages.log" npm run --prefix "$frontend" build
    projects=("$adapter.Core" "$adapter.Storage.AzureBlob")
    for major in "${majors[@]}"; do
        if [[ $major == 12 ]]; then projects+=("$adapter.CMS12"); else projects+=("$adapter"); fi
    done
    for name in "${projects[@]}"; do
        project="$work/source/src/$name/$name.csproj"
        [[ -f $project ]] || { echo "Missing $name at $sha. Set JOBLOGGER_SOURCE_REF to the adapter commit." >&2; exit 1; }
        logged "$logs/packages.log" "$dotnet" pack "$project" -c Release -o "$JOBLOGGER_FEED" \
            "-p:PackageVersion=$version" "${restore_args[@]}"
    done
else
    export JOBLOGGER_FEED
    version=${JOBLOGGER_PACKAGE_VERSION:?Set JOBLOGGER_PACKAGE_VERSION when using an existing local feed}
fi

# Run against the sibling browser worker's commit or the integrated working tree.
shared_ui=src/DavidHome.Optimizely.JobLogger/Frontend/test/viewer.browser.cjs
if [[ -n ${JOBLOGGER_BROWSER_REF:-} ]]; then
    browser_sha=$(git -C "$repo" rev-parse --verify "$JOBLOGGER_BROWSER_REF^{commit}")
    echo "Browser scenario source $browser_sha"
    git -C "$repo" archive "$browser_sha" tests/browser "$shared_ui" | tar -xC "$work"
else
    mkdir -p "$work/tests/browser" "$work/$(dirname "$shared_ui")"
    tar -C "$repo/tests/browser" --exclude=node_modules --exclude=test-results --exclude=playwright-report -cf - . | tar -xC "$work/tests/browser"
    cp "$repo/$shared_ui" "$work/$shared_ui"
fi
browser="$work/tests/browser"
logged "$logs/browser-install.log" npm ci --prefix "$browser" --no-audit --no-fund
logged "$logs/browser-install.log" npm --prefix "$browser" run install:browsers

mkdir -p "$work/hosts/Shared"
cp "$here/AlloyHost.props" "$work/hosts/"
cp "$here"/Shared/*.cs "$work/hosts/Shared/"
for major in "${majors[@]}"; do
    host="$work/hosts/Cms$major"
    mkdir -p "$host"
    cp "$here/Cms$major/Alloy.Cms$major.csproj" "$host/"
    if [[ $major == 12 ]]; then
        template=1.7.2
        digest=69d028cb5bd9dbfeeee9e2401da7bacdaceff2f70bf6e0628e7731ae6496ae5c
    else
        template=2.0.1
        digest=d4312cca488ecbda162951c766e335dfd785cd70888b8a4e37d3d55c12760459
    fi
    archive="$work/EPiServer.Templates.$template.nupkg"
    curl --fail --silent --show-error --location --retry 3 \
        "https://api.nuget.org/v3-flatcontainer/episerver.templates/$template/episerver.templates.$template.nupkg" -o "$archive"
    printf '%s  %s\n' "$digest" "$archive" | sha256sum --check --status
    log="$logs/build-cms$major.log"
    hive="$work/templates$major"
    logged "$log" "$dotnet" new install "$archive" --debug:custom-hive "$hive"
    logged "$log" "$dotnet" new epi-alloy-mvc --name Alloy --output "$host/Site" --no-update-check --debug:custom-hive "$hive"
    project="$host/Alloy.Cms$major.csproj"
    logged "$log" "$dotnet" restore "$project" --configfile "$here/NuGet.Config" "-p:JobLoggerPackageVersion=$version" "${restore_args[@]}"
    logged "$log" "$dotnet" publish "$project" --no-restore -c Release -o "$work/site$major" "-p:JobLoggerPackageVersion=$version"
    module=modules/_protected/DavidHome.Optimizely.JobLogger/DavidHome.Optimizely.JobLogger.zip
    [[ -s "$work/site$major/$module" && -s "$work/site$major/App_Data/DefaultSiteContent.episerverdata" ]] || {
        echo "CMS $major publish is missing the protected module or Alloy content archive." >&2; exit 1;
    }
    echo "Published Alloy CMS $major with JobLogger $version."
done

start_services
for major in "${majors[@]}"; do
    start_host "$major" "$work/site$major"
    npm --prefix "$browser" run live -- --url "$JOBLOGGER_BASE_URL" --cms "$major" |& tee "$logs/browser-cms$major.log"
    stop_host
done
