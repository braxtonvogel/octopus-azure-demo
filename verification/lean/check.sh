#!/usr/bin/env bash
# Checks the Paging proofs with Lean. Downloads the Lean 4.28.0 release once (SHA-256 pinned) into a cache folder.
# Fails if Lean reports an error or if any theorem depends on `sorryAx` (an unfinished proof).
set -euo pipefail
cd "$(dirname "$0")"

VERSION="4.28.0"
SHA256="b02b74bb23e93e5b05f03f51ad06274814337d107718a02b6f89dc4db1387416"
CACHE="${LEAN_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/lean-$VERSION}"
LEAN="$CACHE/lean-$VERSION-linux/bin/lean"

if [ ! -x "$LEAN" ]; then
  mkdir -p "$CACHE"
  curl -fsSL -o "$CACHE/lean.zip" "https://github.com/leanprover/lean4/releases/download/v$VERSION/lean-$VERSION-linux.zip"
  echo "$SHA256  $CACHE/lean.zip" | sha256sum -c - >/dev/null || { echo "The Lean download does not match the pinned SHA-256"; rm -f "$CACHE/lean.zip"; exit 1; }
  unzip -q -o "$CACHE/lean.zip" -d "$CACHE"
  rm -f "$CACHE/lean.zip"
fi

out="$("$LEAN" Paging.lean 2>&1 || true)"
echo "$out"
if grep -q -E "error|sorryAx" <<<"$out"; then
  echo "Lean check FAILED"
  exit 1
fi
echo "Lean check passed: $(grep -c 'depends on axioms' <<<"$out") theorems proved, none unfinished"
