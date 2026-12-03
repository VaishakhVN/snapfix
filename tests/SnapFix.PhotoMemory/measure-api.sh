#!/usr/bin/env bash
# The same measurement through the real upload route: the stack's own API container, limited to 2 GiB and restarted for
# each format. Needs the isolated stack and SEED_OWNER_PASSWORD. Run measure.sh or variants.py first for the photos.
set -euo pipefail
export MSYS_NO_PATHCONV=1
api=snapfix-e2e-api-1
here=$(pwd -W 2>/dev/null || pwd)
: "${SEED_OWNER_PASSWORD:?}"
run() { docker run --rm --network snapfix-e2e_default -v "$here/out:/out" -e SEED_OWNER_PASSWORD --entrypoint dotnet "$@"; }

dotnet publish -c Release -o out/host -v q
mkdir -p out/photos
[ -f out/photos/jpeg.bin ] || run --user 0 snapfix-e2e-api /out/host/SnapFix.PhotoMemory.dll generate /out/photos
docker update --memory 2g --memory-swap 2g "$api" >/dev/null
formats=("$@")
[ $# -gt 0 ] || formats=($(cd out/photos && ls *.bin | sed s,.bin,,))
for format in "${formats[@]}"; do
  docker restart "$api" >/dev/null
  until [ "$(docker inspect -f '{{.State.Health.Status}}' "$api")" = healthy ]; do sleep 1; done
  run snapfix-e2e-api /out/host/SnapFix.PhotoMemory.dll load-api http://api:8080 /out/photos "$format" owner@northside.test || echo "$format FAILED"
  echo "$format: peak $(($(docker exec "$api" cat /sys/fs/cgroup/memory.peak) / 1048576)) MiB of $(($(docker exec "$api" cat /sys/fs/cgroup/memory.max) / 1048576))," \
    "$(docker exec "$api" cat /sys/fs/cgroup/memory.events | tr '\n' ' ')" "killed: $(docker inspect -f '{{.State.OOMKilled}}, restarts {{.RestartCount}}' "$api")"
done
