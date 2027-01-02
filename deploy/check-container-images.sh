#!/bin/sh
set -eu

api_image=${1:-hbg-csm-api:local}
web_image=${2:-hbg-csm-web:local}

for image in "$api_image" "$web_image"; do
    printf '\nChecking %s\n' "$image"
    docker image inspect --format '{{.Config.User}} {{json .Config.Entrypoint}} {{json .Config.Healthcheck}}' "$image"
    docker run --rm --network none --cap-drop=ALL \
        --security-opt=no-new-privileges:true --entrypoint /bin/sh "$image" -ec '
        test "$(id -u)" -ne 0
        id
        test ! -w /app
        test -w /tmp
        command -v dotnet
        command -v curl
        test -z "$(find /app -type f             \( -name "appsettings.*.json" -o -name "*.pfx" -o -name "*.pem"             -o -name "*.dump" -o -name ".env" -o -name "*.env" \) -print -quit)"
    '
done

docker run --rm --network none --cap-drop=ALL \
    --security-opt=no-new-privileges:true --entrypoint /bin/sh "$api_image" -ec '
    pg_dump --version | grep -E "PostgreSQL\) 18([.]|$)"
    pg_restore --version | grep -E "PostgreSQL\) 18([.]|$)"
    test -w /app/App_Data/daily-progress
    test -w /app/wwwroot/uploads/documents
    test -w /app/wwwroot/uploads/daily-progress
    test -z "$(find /app/App_Data /app/wwwroot/uploads -type f -print -quit)"
'

docker run --rm --network none --cap-drop=ALL \
    --security-opt=no-new-privileges:true --entrypoint /bin/sh "$web_image" -ec '
    if command -v pg_dump || command -v pg_restore; then exit 1; fi
'

printf '\nImage smoke checks passed. Application startup is not tested.\n'
