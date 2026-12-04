#!/usr/bin/env bash
# Measures preparing photos for a model (ADR 0010): both assistant slots prepare three 40-megapixel stored photos at once,
# while one request of three photos is ingested, in the real runtime image limited to 2 GiB.
# Needs the isolated stack (COMPOSE_PROJECT_NAME=snapfix-e2e docker compose up -d --build --wait). Run from this directory.
#   ./measure-prepare.sh [formats...]   default: every photo in out/photos
set -euo pipefail
export MSYS_NO_PATHCONV=1
image=snapfix-e2e-api network=snapfix-e2e_default
here=$(pwd -W 2>/dev/null || pwd)
storage=(
  -e Storage__ServiceEndpoint=http://azurite:10000/devstoreaccount1
  -e Storage__PublicEndpoint=http://127.0.0.1:10000/devstoreaccount1
  -e Storage__AccountName=devstoreaccount1
  -e Storage__AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==
  -e Storage__AllowHttpLinks=true
)

dotnet publish -c Release -o out/host -v q
mkdir -p out/photos
run() { docker run --network "$network" -v "$here/out:/out" --entrypoint dotnet "$@"; }
[ -f out/photos/jpeg.bin ] || run --rm --user 0 "$image" /out/host/SnapFix.PhotoMemory.dll generate /out/photos

formats=("$@")
[ $# -gt 0 ] || formats=($(cd out/photos && ls *.bin | sed s,.bin,,))
for format in "${formats[@]}"; do
  docker rm -f snapfix-photo-memory >/dev/null 2>&1 || true
  run -d --name snapfix-photo-memory --memory 2g --memory-swap 2g "${storage[@]}" -e Logging__LogLevel__Default=Warning \
    "$image" /out/host/SnapFix.PhotoMemory.dll >/dev/null
  run --rm "${storage[@]}" "$image" /out/host/SnapFix.PhotoMemory.dll load-prepare http://snapfix-photo-memory:8080 /out/photos "$format" || true
  docker inspect -f 'status {{.State.Status}}, killed for memory: {{.State.OOMKilled}}' snapfix-photo-memory
  docker rm -f snapfix-photo-memory >/dev/null
done
