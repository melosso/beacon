#!/usr/bin/env bash
# usage: record.sh [OUTPUT], needs the .NET SDK, Node and curl
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
OUT=$(realpath -m "${1:-$ROOT/.github/images/beacon.gif}")
CACHE=${BEACON_RECORD_DIR:-$HOME/.cache/beacon-record}
export API_PORT=${BEACON_RECORD_API_PORT:-8090} ADMIN_PORT=${BEACON_RECORD_ADMIN_PORT:-8091} WORK=$CACHE/work
export ADMIN_API_KEY=recording-key-0123456789abcdef0123456789abcdef

for port in "$API_PORT" "$ADMIN_PORT"; do
  curl -s -o /dev/null "http://localhost:$port" && { echo "port $port is in use, set BEACON_RECORD_API_PORT or BEACON_RECORD_ADMIN_PORT" >&2; exit 1; }
done

rm -rf "$WORK"; mkdir -p "$WORK/frames"
dotnet publish "$ROOT/Source/Beacon" -c Release -o "$WORK/app" --nologo -v quiet
npm install --prefix "$CACHE" --no-audit --no-fund --silent playwright@1.66.1 ffmpeg-static@5.2.0
"$CACHE/node_modules/.bin/playwright" install chromium

cd "$WORK/app"
key() { printf "%032d" "$1" | base64; }
ASPNETCORE_ENVIRONMENT=Production SIGNING_KEY=$(key 1) ENCRYPTION_KEY=$(key 2) PEPPER=$(key 3) \
  PUBLIC_URL=https://consent.acme-corporation.com DATABASE_PROVIDER=sqlite CONNECTION_STRING="Data Source=$WORK/beacon.db" \
  RATE_LIMIT_PER_MINUTE=100000 ./Beacon > "$WORK/beacon.log" 2>&1 &
trap 'kill %1 2>/dev/null' EXIT
for _ in $(seq 1 60); do curl -sf "http://localhost:$ADMIN_PORT/health" >/dev/null && break; sleep 0.5; done

cp "$ROOT/.github/images/record.mjs" "$CACHE/record.mjs"
node "$CACHE/record.mjs"

"$CACHE/node_modules/ffmpeg-static/ffmpeg" -y -v error -framerate 25 -i "$WORK/frames/%04d.png" \
  -vf "split[a][b];[a]palettegen=stats_mode=full[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle" "$OUT"
for name in screenshot screenshot2; do
  "$CACHE/node_modules/ffmpeg-static/ffmpeg" -y -v error -i "$WORK/$name.png" -quality 92 "$(dirname "$OUT")/$name.webp"
done
du -h "$OUT" "$(dirname "$OUT")"/screenshot*.webp
