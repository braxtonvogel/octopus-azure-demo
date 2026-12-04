#!/usr/bin/env bash
# Checks the Paging proofs with Lean. Downloads the Lean 4.28.0 release once (SHA-256 pinned) into a cache folder.
# Fails closed: on a Lean error or crash, on any warning (including "declaration uses sorry"), on a theorem that depends
# on `sorryAx`, on a theorem count other than the expected one, and when the clamps in the C# no longer match the proof.
set -euo pipefail
cd "$(dirname "$0")"

VERSION="4.28.0"
SHA256="b02b74bb23e93e5b05f03f51ad06274814337d107718a02b6f89dc4db1387416"
EXPECTED_THEOREMS=6
CACHE="${LEAN_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/lean-$VERSION}"
LEAN="$CACHE/lean-$VERSION-linux/bin/lean"

# The proof's constants are hypotheses in Lean, so tie them to the C# they describe.
CS="../../DemoApp/Pages/Index.cshtml.cs"
grep -q 'private const int MaxPage = 1000;' "$CS" || { echo "MaxPage in $CS is no longer 1000: update Paging.lean (fits_in_int32) and this check"; exit 1; }
grep -q 'Math.Clamp(size, 1, 200)' "$CS" || { echo "The page size clamp in $CS is no longer 1..200: update Paging.lean (fits_in_int32) and this check"; exit 1; }
grep -q '(hp : p ≤ 1000) (hs : s ≤ 200)' Paging.lean || { echo "fits_in_int32 in Paging.lean no longer states 1000 and 200"; exit 1; }

if [ ! -x "$LEAN" ]; then
  mkdir -p "$CACHE"
  curl -fsSL --retry 3 --retry-delay 2 -o "$CACHE/lean.zip.part" "https://github.com/leanprover/lean4/releases/download/v$VERSION/lean-$VERSION-linux.zip"
  echo "$SHA256  $CACHE/lean.zip.part" | sha256sum -c - >/dev/null || { echo "The Lean download does not match the pinned SHA-256"; rm -f "$CACHE/lean.zip.part"; exit 1; }
  mv "$CACHE/lean.zip.part" "$CACHE/lean.zip"
  unzip -q -o "$CACHE/lean.zip" -d "$CACHE"
  rm -f "$CACHE/lean.zip"
fi

status=0
out="$("$LEAN" Paging.lean 2>&1)" || status=$?
echo "$out"
if [ "$status" -ne 0 ]; then
  echo "Lean check FAILED (lean exited with $status)"
  exit 1
fi
if grep -q -i -E "error|warning|sorry" <<<"$out"; then
  echo "Lean check FAILED (error, warning or unfinished proof)"
  exit 1
fi
count="$(grep -c -E 'depends on axioms|does not depend on any axioms' <<<"$out" || true)"
if [ "$count" -ne "$EXPECTED_THEOREMS" ]; then
  echo "Lean check FAILED: expected $EXPECTED_THEOREMS checked theorems, saw $count"
  exit 1
fi
echo "Lean check passed: $count theorems proved, none unfinished"
