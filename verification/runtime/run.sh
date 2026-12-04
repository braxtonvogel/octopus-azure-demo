#!/usr/bin/env bash
# Starts the real app on a real port (SQLite in memory), runs the browser checks, stops the app.
# Needs: dotnet, node, and Playwright with Chromium (see README.md).
set -euo pipefail
cd "$(dirname "$0")"
PORT="${PORT:-5088}"
export BASE_URL="http://127.0.0.1:${PORT}"
LOG="$(mktemp)"

dotnet build RuntimeHost --nologo -v q
# exec, so the PID we kill is the app itself and not a "dotnet run" wrapper around it
( exec dotnet RuntimeHost/bin/Debug/net11.0/RuntimeHost.dll "$PORT" >"$LOG" 2>&1 ) &
APP=$!
trap 'kill -9 "$APP" 2>/dev/null || true; wait "$APP" 2>/dev/null || true' EXIT

for _ in $(seq 1 90); do
  grep -q '^READY' "$LOG" && break
  kill -0 "$APP" 2>/dev/null || { echo "The app stopped early:"; cat "$LOG"; exit 1; }
  sleep 1
done
grep -q '^READY' "$LOG" || { echo "The app did not start in 90 seconds:"; cat "$LOG"; exit 1; }

node verify.cjs
