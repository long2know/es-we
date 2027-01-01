#!/usr/bin/env bash
# From the repository root: ESWE_IMAGE=es-we:verify bash client/tests/esde/docker.sh
# Linux preflight without Docker: bash client/tests/esde/docker.sh --local <published directory>
set -euo pipefail

published=
if [[ $# == 2 && $1 == --local ]]; then
  published=$(realpath "$2")
  test -s "$published/EsWe.Service.dll"
  test -s "$published/wwwroot/index.html"
elif [[ $# != 0 ]]; then
  exit 2
else
  image=$(docker image inspect "${ESWE_IMAGE:?Set ESWE_IMAGE to the built image}" --format '{{.Id}}')
  test "$image" = "${EXPECTED_IMAGE_ID:-$image}"
fi

name="eswe-fixture-$(openssl rand -hex 12)"
results="$PWD/test-results"
root="$results/$name"
control="$root/control"
source="$root/source"
log="$root/service.log"
app_pid=
provider_pid=
umask 077
mkdir -p "$results"
test ! -L "$results"
mkdir "$root"
export TMPDIR="$root"

cleanup() {
  local status=$?
  trap - EXIT
  set +e
  if [[ -n $published ]]; then
    for pid in "$app_pid" "$provider_pid"; do
      if [[ -n $pid ]]; then kill "$pid"; wait "$pid"; fi
    done
  else
    if docker inspect "$name-app" >/dev/null 2>&1; then
      docker logs "$name-app" > "$log" 2>&1
      docker rm -fv "$name-app" >/dev/null
    fi
    docker rm -fv "$name-provider" >/dev/null 2>&1 || status=1
    docker network rm "$name-inner" "$name-front" >/dev/null 2>&1 || status=1
  fi
  if [[ $status != 0 ]]; then
    if [[ -s $control/calls ]]; then sort "$control/calls" | uniq -c; fi
    if [[ -s $log ]]; then grep -Eiv 'fixture-only-|password|token|https?://|private-upstream' "$log" | tail -40; fi
  fi
  if [[ $root == "$PWD/test-results/$name" && $name =~ ^eswe-fixture-[0-9a-f]{24}$ ]]; then
    rm -rf -- "$root" || status=1
  fi
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

snapshot() {
  (cd "$source" && find . -printf '%y %m %T@ %p\n' | LC_ALL=C sort &&
    find . -type f -print0 | LC_ALL=C sort -z | xargs -0 sha256sum)
}

mkdir "$control" "$source"
node client/tests/esde/fixture.ts "$source"
snapshot > "$root/before"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=eswe-fixture \
  -addext 'subjectAltName=DNS:api.screenscraper.fr,DNS:api.thegamesdb.net,DNS:cdn.thegamesdb.net' \
  -keyout "$control/server.key" -out "$control/server.crt" 2>/dev/null

export ESWE_ESDE_LOCAL_ENV=0
if [[ -n $published ]]; then
  if [[ $(stat -c %a "$control/server.key") != 600 ]]; then
    echo 'Local filesystem lacks owner-only modes: testing environment defaults and refused settings writes.'
    export ESWE_ESDE_LOCAL_ENV=1
  fi
  node client/tests/esde/provider.ts "$control" --local &
  provider_pid=$!
  for attempt in {1..100}; do
    if [[ -s $control/proxy ]]; then break; fi
    kill -0 "$provider_pid"
    sleep 0.1
  done
  proxy=$(cat "$control/proxy")
  cert="$control/server.crt"
  paths="$source"
else
  uid="$(id -u):$(id -g)"
  docker network create --internal "$name-inner" >/dev/null
  docker network create "$name-front" >/dev/null
  node_image=$(awk '$1 == "FROM" && $2 ~ /^node:/ {print $2; exit}' Dockerfile)
  docker run -d --name "$name-provider" --network "$name-front" --publish 127.0.0.1::3000 \
    --user "$uid" --cap-drop ALL --sysctl net.ipv4.ip_unprivileged_port_start=0 \
    --mount "type=bind,src=$PWD/client/tests/esde,dst=/tests/esde,readonly" \
    --mount "type=bind,src=$PWD/client/tests/nes.ts,dst=/tests/nes.ts,readonly" \
    --mount "type=bind,src=$control,dst=/control" \
    "$node_image" node /tests/esde/provider.ts /control >/dev/null
  docker network connect --alias api.screenscraper.fr --alias api.thegamesdb.net --alias cdn.thegamesdb.net \
    "$name-inner" "$name-provider"
  origin="http://$(docker port "$name-provider" 3000/tcp)"
  cert=/app/fixture-ca.crt
  paths=/app
fi

start() {
  local network=$1
  local settings=(
    "EsWe__BaseUrl=$prefix" "EsWe__DataDirectory=$data" "EsWe__SharedLibraryOnly=${2:-true}"
    EsWe__EnableSharedRomLibrary=true "EsWe__SharedRomMetadataEnabled=$network"
    "EsWe__SharedRomDirectory=$paths/roms" "EsWe__SharedBiosDirectory=$paths/bios"
    "EsWe__EsdeGamelistsDirectory=$paths/gamelists" "EsWe__EsdeMediaDirectory=$paths/media"
    EsWe__MsleuthHost= EsWe__MsleuthFallbackHost= "SSL_CERT_FILE=$cert"
  )
  if [[ -n $published ]]; then
    if [[ $ESWE_ESDE_LOCAL_ENV == 1 && $phase != provision && $phase != systems ]]; then
      settings+=(EsWe__ScreenScraperDevId=fixture-only-dev EsWe__ScreenScraperDevPassword=fixture-only-dev-password
        EsWe__ScreenScraperUser=fixture-only-user EsWe__ScreenScraperPassword=fixture-only-user-password
        EsWe__TheGamesDbApiKey=fixture-only-games-db)
      if [[ $phase != scrape ]]; then settings+=(EsWe__ScraperProvider=thegamesdb); fi
    fi
    (cd "$published" && exec env -i PATH="$PATH" HOME="$data" TMPDIR="$root" DOTNET_ROOT="${DOTNET_ROOT:-}" \
      ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=http://127.0.0.1:0 \
      HTTPS_PROXY="$proxy" ALL_PROXY="$proxy" NO_PROXY=127.0.0.1,localhost "${settings[@]}" \
      dotnet EsWe.Service.dll) > "$log" 2>&1 &
    app_pid=$!
    origin=
  else
    local args=()
    for entry in "${settings[@]}"; do args+=(-e "$entry"); done
    for dir in roms bios gamelists media; do
      args+=(--mount "type=bind,src=$source/$dir,dst=/app/$dir,readonly")
    done
    docker run -d --pull never --name "$name-app" --network "$name-inner" --network-alias eswe-app \
      --user "$uid" --cap-drop ALL --security-opt no-new-privileges:true \
      --mount "type=bind,src=$host_data,dst=/app/data" \
      --mount "type=bind,src=$control/server.crt,dst=$cert,readonly" "${args[@]}" "$image" >/dev/null
    docker inspect "$name-app" | jq -e --arg image "$image" '.[0] |
      .Image == $image and (.Mounts | map({key: .Destination, value: .RW}) | from_entries ==
        {"/app/data":true, "/app/roms":false, "/app/bios":false, "/app/gamelists":false,
         "/app/media":false, "/app/fixture-ca.crt":false})' >/dev/null
  fi
  for attempt in {1..180}; do
    if [[ -n $app_pid && -z $origin ]]; then
      kill -0 "$app_pid"
      origin=$(grep -om1 'http://127\.0\.0\.1:[0-9]\+' "$log" || true)
    fi
    url="$origin${prefix%/}"
    if [[ -n $origin ]] && curl --noproxy '*' -fs --max-time 2 "$url/health" | jq -e '.status == "ok"' >/dev/null; then
      return
    fi
    sleep 0.25
  done
  echo "ES-WE did not become healthy at $prefix" >&2
  exit 1
}

stop() {
  if [[ -n $app_pid ]]; then
    kill "$app_pid"
    wait "$app_pid"
    app_pid=
  else
    docker stop --time 10 "$name-app" >/dev/null
    docker logs "$name-app" > "$log" 2>&1
    docker rm -v "$name-app" >/dev/null
  fi
  if grep -Eiq 'fixture-only-|api\.screenscraper\.fr|thegamesdb\.net|private-upstream' "$log"; then
    echo 'Provider secrets or URLs leaked into service logs' >&2
    exit 1
  fi
  snapshot > "$root/after"
  diff -u "$root/before" "$root/after"
}

fresh_data() {
  host_data="$root/$1-${prefix##*/}"
  mkdir "$host_data"
  data=/app/data
  if [[ -n $published ]]; then data="$host_data"; fi
}

for prefix in / /games/es-we; do
  fresh_data data
  rm -f "$control/release"
  : > "$control/calls"
  # Start offline to persist automaticMetadata=false. Only explicit scrapes may
  # contact the fixture when server policy is subsequently enabled.
  for phase in provision scrape batch restart; do
    if [[ $phase == scrape || $phase == batch ]]; then start true; else start false; fi
    echo "ES-DE $phase at $prefix"
    (cd client && ESWE_TEST_URL="$url" ESWE_ESDE_FIXTURE="$root" ESWE_ESDE_DATA="$host_data" \
      npm run test:e2e -- esde.spec.ts --grep "@$phase" --output="$results/esde-${prefix##*/}-$phase")
    stop
    case $phase in
      provision) test ! -s "$control/calls" ;;
      batch)
        for call in crc ambiguous image video gamesdb gamesdb-cover; do grep -Fxq "$call" "$control/calls"; done
        if grep -q unexpected "$control/calls"; then exit 1; fi
        cp "$control/calls" "$root/online" ;;
      restart) diff -u "$root/online" "$control/calls" ;;
    esac
  done
done

# A separate catalog keeps the scrape fixture and its exact counts untouched.
# Allow personal uploads here so mounted-only controls have a positive control.
phase=systems
source="$root/systems"
if [[ -n $published ]]; then paths="$source"; fi
mkdir "$source"
node client/tests/esde/systems.ts "$source"
snapshot > "$root/before"
for prefix in / /games/es-we; do
  fresh_data systems-data
  start false false
  echo "Mounted systems at $prefix"
  (cd client && ESWE_TEST_URL="$url" ESWE_ESDE_SYSTEMS="$root" \
    npm run test:e2e -- systems.spec.ts --output="$results/esde-${prefix##*/}-systems")
  stop
  diff -u "$root/online" "$control/calls"
done
