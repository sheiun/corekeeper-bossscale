#!/bin/bash
# CKBossScale self-test on a throwaway private server (Docker image escaping/core-keeper-dedicated).
#
#   sudo SERVER_FILES=/path/to/server-files bash selftest/run-docker-selftest.sh
#
# SERVER_FILES is an installed Core Keeper dedicated server (what the image mounts at
# /home/steam/core-keeper-dedicated). It is copied and never modified. The test server runs with
# its own empty world, a random password, no port mapping and no Discord settings, at low CPU
# priority, then the container and the copy are removed. It takes about a minute.
# Exit code 0 = "selftest ... done ... fail=0".
set -u
REPO=$(cd "$(dirname "$0")/.." && pwd)
SERVER_FILES=${SERVER_FILES:?set SERVER_FILES to an installed dedicated server folder}
IMAGE=${IMAGE:-escaping/core-keeper-dedicated:latest}
C=ckbs-selftest-$$
T=$(mktemp -d /tmp/ckbs-selftest.XXXXXX)
trap 'docker rm -f "$C" >/dev/null 2>&1; rm -rf "$T"' EXIT

# Test copy of the mod: the release script, the self-test script and the test manifest.
mkdir -p "$T/mod/Scripts" "$T/data"
cp "$REPO/CKBossScale/Scripts/CKBossScale.cs" "$REPO/selftest/CKBossScaleSelfTest.cs" "$T/mod/Scripts/"
cp "$REPO/selftest/ModManifest.json" "$T/mod/"
cp -a "$SERVER_FILES" "$T/server-files"
rm -rf "$T/server-files/logs" "$T/server-files/CoreKeeperServer_Data/StreamingAssets/Mods"
mkdir -p "$T/server-files/logs" "$T/server-files/CoreKeeperServer_Data/StreamingAssets/Mods/CKBossScale"
chown -R 1000:1000 "$T"
chmod -R a+rX "$T/mod"

PW=$(head -c 24 /dev/urandom | base64 | tr -dc A-Za-z0-9 | head -c 16)
# The entrypoint override starts the server directly, skipping the image's SteamCMD update.
docker run -d --name "$C" --cpus=1 --cpu-shares=256 --memory=2g \
  -v "$T/server-files:/home/steam/core-keeper-dedicated" \
  -v "$T/data:/home/steam/core-keeper-data" \
  -v "$T/mod:/home/steam/core-keeper-dedicated/CoreKeeperServer_Data/StreamingAssets/Mods/CKBossScale:ro" \
  -e WORLD_INDEX=0 -e WORLD_NAME=ckbs-selftest -e WORLD_MODE=1 -e MAX_PLAYERS=2 -e "PASSWORD=$PW" \
  --entrypoint gosu "$IMAGE" steam bash -c 'cd $STEAMAPPDIR && bash $SCRIPTSDIR/launch.sh' >/dev/null || exit 2
echo "started $C"

LOG=""
for i in $(seq 1 96); do
  sleep 5
  LOG=$(ls -t "$T"/server-files/logs/*.log 2>/dev/null | head -1)
  if [ -n "$LOG" ] && grep -qaE 'selftest t=[0-9]+ done|\[CKBossScale\] 1 err|Failed to compile CKBossScale' "$LOG"; then
    sleep 2
    break
  fi
  docker ps -q -f "name=$C" | grep -q . || { echo "container exited"; break; }
done
[ -n "$LOG" ] || { echo "no server log"; exit 2; }

grep -a 'Game version:' "$LOG" | head -1
grep -aE 'compiled CKBossScale|Failed to compile CKBossScale' "$LOG" | head -3
grep -a '^\[CKBossScale\] 1 ' "$LOG"
grep -qaE 'selftest t=[0-9]+ done .*fail=0( |$)' "$LOG"
