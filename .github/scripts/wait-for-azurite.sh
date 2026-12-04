#!/usr/bin/env bash
set -euo pipefail

container=${1:?Expected the Azurite container ID}
url="http://127.0.0.1:${JOBLOGGER_AZURITE_BLOB_PORT:?}/devstoreaccount1?comp=list"
status=000
deadline=$((SECONDS + 60))
while (( SECONDS < deadline )); do
    state=$(docker inspect --format '{{.State.Status}}' "$container" 2>/dev/null) || state=missing
    [[ $state == running ]] || break
    # A ready Blob service rejects an unsigned container-list request with HTTP 403.
    status=$(curl --silent --connect-timeout 1 --max-time 2 --output /dev/null --write-out '%{http_code}' "$url") || status=000
    if [[ $status == 403 ]]; then
        echo "Azurite Blob is ready."
        exit 0
    fi
    sleep 1
done

echo "Azurite Blob did not become ready (container ${state:-unknown}, last HTTP status $status)." >&2
docker logs --tail 50 "$container" >&2 || true
exit 1
