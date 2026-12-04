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
source "$here/stage.sh"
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

# Stage production sources before building the frontend or packing the adapters.
if [[ -z ${JOBLOGGER_FEED:-} ]]; then
    export JOBLOGGER_FEED="$work/feed"
    mkdir -p "$work/source" "$JOBLOGGER_FEED"
    if [[ -n ${JOBLOGGER_SOURCE_REF:-} ]]; then
        sha=$(git -C "$repo" rev-parse --verify "$JOBLOGGER_SOURCE_REF^{commit}")
        git -C "$repo" archive "$sha" | tar -xC "$work/source"
        version="0.1.0-alloy.g${sha:0:12}"
        source_label="$sha"
    else
        stage_working_tree "$repo" "$work/source"
        version="0.1.0-alloy.w$(openssl rand -hex 8)"
        source_label="working tree at $(git -C "$repo" rev-parse HEAD)"
    fi
    printf 'JobLogger package source %s\n' "$source_label" | tee "$logs/packages.log"
    shared_project=DavidHome.Optimizely.JobLogger
    frontend="$work/source/src/$shared_project/Frontend"
    logged "$logs/packages.log" npm ci --prefix "$frontend" --no-audit --no-fund
    logged "$logs/packages.log" npm run --prefix "$frontend" build
    projects=("$shared_project.Core" "$shared_project.Storage.AzureBlob")
    for major in "${majors[@]}"; do
        if [[ $major == 12 ]]; then projects+=("$shared_project.CMS12"); else projects+=("$shared_project"); fi
    done
    for name in "${projects[@]}"; do
        project="$work/source/src/$name/$name.csproj"
        [[ -f $project ]] || { echo "Missing $name in $source_label. Set JOBLOGGER_SOURCE_REF to the adapter commit." >&2; exit 1; }
        logged "$logs/packages.log" "$dotnet" pack "$project" -c Release -o "$JOBLOGGER_FEED" \
            "-p:PackageVersion=$version" "${restore_args[@]}"
    done
else
    export JOBLOGGER_FEED
    version=${JOBLOGGER_PACKAGE_VERSION:?Set JOBLOGGER_PACKAGE_VERSION when using an existing local feed}
fi

# Host definitions always come from this checkout. The browser suite can also be pinned independently.
stage_working_tree "$repo" "$work" tests/Alloy
shared_ui=src/DavidHome.Optimizely.JobLogger/Frontend/test
if [[ -n ${JOBLOGGER_BROWSER_REF:-} ]]; then
    browser_sha=$(git -C "$repo" rev-parse --verify "$JOBLOGGER_BROWSER_REF^{commit}")
    echo "Browser scenario source $browser_sha"
    git -C "$repo" archive "$browser_sha" tests/browser "$shared_ui" | tar -xC "$work"
else
    stage_working_tree "$repo" "$work" tests/browser "$shared_ui"
fi
browser="$work/tests/browser"
logged "$logs/browser-install.log" npm ci --prefix "$browser" --no-audit --no-fund
logged "$logs/browser-install.log" npm --prefix "$browser" run install:browsers

for major in "${majors[@]}"; do
    host="$work/tests/Alloy/Cms$major"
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
    logged "$log" "$dotnet" restore "$project" --configfile "$work/tests/Alloy/NuGet.Config" "-p:JobLoggerPackageVersion=$version" "${restore_args[@]}"
    logged "$log" "$dotnet" publish "$project" --no-restore -c Release -o "$work/site$major" "-p:JobLoggerPackageVersion=$version"
    adapter="DavidHome.Optimizely.JobLogger.CMS$major"
    module=modules/_protected/DavidHome.Optimizely.JobLogger/DavidHome.Optimizely.JobLogger.zip
    unzip -p "$JOBLOGGER_FEED/$adapter.$version.nupkg" "contentFiles/any/any/$module" | cmp - "$work/site$major/$module"
    [[ -s "$work/site$major/App_Data/DefaultSiteContent.episerverdata" ]] || {
        echo "CMS $major publish is missing the Alloy content archive." >&2; exit 1;
    }
    echo "Published Alloy CMS $major with $adapter $version and its verified protected module."
done

start_services
for major in "${majors[@]}"; do
    start_host "$major" "$work/site$major"
    npm --prefix "$browser" run live -- --url "$JOBLOGGER_BASE_URL" --cms "$major" |& tee "$logs/browser-cms$major.log"
    stop_host
done
