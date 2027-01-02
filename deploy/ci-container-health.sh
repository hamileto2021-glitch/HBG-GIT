#!/usr/bin/env bash
set -euo pipefail

# Only run on the disposable GitHub-hosted CI runner. No production inputs.
: "${CI_NETWORK:?Missing PostgreSQL service network}"
: "${RUNNER_TEMP:?Missing runner temporary directory}"
: "${GITHUB_ACTIONS:?This script requires GitHub Actions}"
[[ "$GITHUB_ACTIONS" == true ]]

api=csm-ci-api
web=csm-ci-web
cleanup() {
    local result=$?
    if (( result != 0 )); then
        docker logs --tail 100 "$api" >&2 || true
        docker logs --tail 100 "$web" >&2 || true
    fi
    docker rm -f "$web" "$api" >/dev/null 2>&1 || true
}
trap cleanup EXIT

connection='Host=postgres;Port=5432;Database=CSM_PHASE2_TEST;Username=u0_a407;SSL Mode=Disable'
common=(--network "$CI_NETWORK" --cap-drop=ALL --security-opt=no-new-privileges:true
        -e ASPNETCORE_ENVIRONMENT=Development -e DOTNET_ENVIRONMENT=Development
        -e ASPNETCORE_HTTP_PORTS=8080 -e 'AllowedHosts=*'
        -e Database__Provider=PostgreSQL -e Database__MaintenanceMode=false
        -e Database__ApplyMigrationsOnStartup=false -e Database__InitializeOnStartup=false
        -e "ConnectionStrings__DefaultConnection=$connection" -e PGPASSWORD)

wait_for_health() {
    local url=$1 status attempt
    for ((attempt=0; attempt<40; attempt++)); do
        status=$(curl --noproxy '*' --silent --max-time 4 --output /dev/null \
            --write-out '%{http_code}' "$url") || status=000
        if [[ "$status" == 200 ]]; then
            printf 'Healthy: %s\n' "$url"
            return 0
        fi
        sleep 2
    done
    printf 'Health probe failed: %s (last HTTP status %s)\n' "$url" "$status" >&2
    return 1
}

docker run -d --name "$api" --network-alias csm-api \
    -p 127.0.0.1:18080:8080 "${common[@]}" \
    -e Jwt__Issuer -e Jwt__Audience -e Jwt__SecretKey hbg-csm-api:local
wait_for_health http://127.0.0.1:18080/health/live
wait_for_health http://127.0.0.1:18080/health/ready
wait_for_health http://127.0.0.1:18080/health

docker run -d --name "$web" --network-alias csm-web \
    -p 127.0.0.1:18081:8080 "${common[@]}" \
    -e ApiSettings__BaseUrl=http://csm-api:8080/api/ hbg-csm-web:local
wait_for_health http://127.0.0.1:18081/health/live
wait_for_health http://127.0.0.1:18081/health/ready
wait_for_health http://127.0.0.1:18081/health

# Docker's own health checks must also succeed.
for container in "$api" "$web"; do
    healthy=false
    for ((attempt=0; attempt<40; attempt++)); do
        if [[ "$(docker inspect --format '{{.State.Health.Status}}' "$container")" == healthy ]]; then
            healthy=true
            break
        fi
        sleep 2
    done
    [[ "$healthy" == true ]] || { echo "Docker health check failed: $container" >&2; exit 1; }
done
printf 'Both containers passed liveness, readiness, alias and Docker health checks.\n'
