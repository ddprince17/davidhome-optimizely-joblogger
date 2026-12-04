# Sourced by run.sh. All mutable service state belongs to the current temporary directory.
start_services() {
    local label="ao.session=${AO_SESSION_ID:-joblogger-alloy-local}"
    export MSSQL_SA_PASSWORD="Jl1!$(openssl rand -hex 18)"
    export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"
    local blob_key
    blob_key=$(openssl rand -base64 48)
    export AZURITE_ACCOUNTS="joblogger:$blob_key"
    local sql_image=mcr.microsoft.com/mssql/server@sha256:4525e3efac9f3e241cb003bb2ff2a82818b502f37e12049d788b1a9fa7e13b7f
    local blob_image=mcr.microsoft.com/azure-storage/azurite@sha256:c26024d62bf4a5b88a40968afd217234c00e1fc9a4790dc6105d1ca7979f6eec
    docker run -d --cidfile "$work/sql.cid" --label "$label" --hostname jobloggersql -p 127.0.0.1::1433 \
        --mount type=volume,destination=/var/opt/mssql \
        -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_SA_PASSWORD \
        "$sql_image" >/dev/null
    docker run -d --cidfile "$work/blob.cid" --label "$label" -p 127.0.0.1::10000 \
        -e AZURITE_ACCOUNTS "$blob_image" azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck >/dev/null
    local blob_address i
    sql_address=$(docker port "$(cat "$work/sql.cid")" 1433/tcp)
    blob_address=$(docker port "$(cat "$work/blob.cid")" 10000/tcp)
    export ConnectionStrings__JobLogBlobs="DefaultEndpointsProtocol=http;AccountName=joblogger;AccountKey=$blob_key;BlobEndpoint=http://$blob_address/joblogger"
    for ((i=0; i<120; i++)); do
        if sql 'SELECT 1' >/dev/null 2>&1 && curl -s --max-time 2 "http://$blob_address/" -o /dev/null; then
            echo "Disposable SQL Server and Azurite are ready." | tee -a "$logs/services.log"
            return
        fi
        if [[ $(docker inspect -f '{{.State.Running}}' "$(cat "$work/sql.cid")") == false ]]; then
            break
        fi
        sleep 1
    done
    echo "SQL Server or Azurite failed to become ready." >&2
    docker logs "$(cat "$work/sql.cid")" >"$logs/sql-startup.log" 2>&1
    docker logs "$(cat "$work/blob.cid")" >"$logs/blob-startup.log" 2>&1
    return 1
}

sql() {
    docker exec -e SQLCMDPASSWORD "$(cat "$work/sql.cid")" /opt/mssql-tools18/bin/sqlcmd \
        -S localhost -U sa -l 2 -C -b -Q "$1"
}

start_host() {
    local major=$1 site=$2 i observed runtime expected_runtime
    sql "CREATE DATABASE [JobLoggerAlloy$major]"
    export ConnectionStrings__EPiServerDB="Server=${sql_address/:/,};Database=JobLoggerAlloy$major;User ID=sa;Password=$MSSQL_SA_PASSWORD;Encrypt=True;TrustServerCertificate=True"
    export JOBLOGGER_CMS_MAJOR=$major
    export JOBLOGGER_RELEASE_FILE="$work/release-$major"
    export JOBLOGGER_ADMIN_USER=alloy.admin@example.test JOBLOGGER_DENIED_USER=alloy.editor@example.test
    export JOBLOGGER_EDITOR_USER="$JOBLOGGER_DENIED_USER"
    export JOBLOGGER_PASSWORD="Jl1!$(openssl rand -hex 18)"
    export JOBLOGGER_ADMIN_PASSWORD="$JOBLOGGER_PASSWORD" JOBLOGGER_DENIED_PASSWORD="$JOBLOGGER_PASSWORD"
    local host_log="$logs/cms$major.log"
    (cd "$site" && exec "$dotnet" "Alloy.Cms$major.dll" --urls http://127.0.0.1:0) >"$host_log" 2>&1 &
    host_pid=$!
    for ((i=0; i<180; i++)); do
        if grep -q '^ALLOY_READY ' "$host_log"; then
            local ready
            ready=$(grep -m1 '^ALLOY_READY ' "$host_log")
            echo "$ready"
            read -r _ JOBLOGGER_BASE_URL _ observed _ runtime _ <<< "$ready"
            expected_runtime=10
            if [[ $major == 12 ]]; then expected_runtime=8; fi
            if [[ ${observed%%.*} != "$major" || ${runtime%%.*} != "$expected_runtime" ]]; then
                echo "Expected CMS $major on .NET $expected_runtime, got CMS $observed on .NET $runtime." >&2
                return 1
            fi
            export JOBLOGGER_BASE_URL
            return
        fi
        kill -0 "$host_pid" 2>/dev/null || break
        sleep 1
    done
    tail -65 "$host_log" >&2
    return 1
}

stop_host() {
    if [[ -n ${host_pid:-} ]]; then
        kill "$host_pid" 2>/dev/null || true
        wait "$host_pid" 2>/dev/null || true
        echo "Stopped CMS $JOBLOGGER_CMS_MAJOR host (PID $host_pid)." | tee -a "$logs/services.log"
        host_pid=
    fi
}

stop_services() {
    stop_host
    local type id status=0
    for type in blob sql; do
        if [[ -s $work/$type.cid ]]; then
            id=$(cat "$work/$type.cid")
            if docker rm --force --volumes "$id" >/dev/null; then
                echo "Removed $type test container ${id:0:12} and its volumes." | tee -a "$logs/services.log"
            else
                status=1
            fi
        fi
    done
    return "$status"
}
