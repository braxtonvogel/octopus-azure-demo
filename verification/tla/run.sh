#!/usr/bin/env bash
# Runs the TLA+ model checker (TLC) on NoteFlow and checks each config gives the expected result.
# Downloads the official tla2tools.jar once (release v1.8.0), and refuses to run it if its SHA-256 differs.
set -euo pipefail
cd "$(dirname "$0")"

VERSION="v1.8.0"
SHA256="05d7411488abe0abaa2a9f6c8cbb2a1cfa5003e25775b3b8e4c80999bb32f63e"
JAR="${TLA2TOOLS_JAR:-${XDG_CACHE_HOME:-$HOME/.cache}/tla2tools-$VERSION.jar}"

if [ ! -f "$JAR" ]; then
  mkdir -p "$(dirname "$JAR")"
  # Download to a temporary name, so an interrupted download never leaves a broken file in the cache.
  curl -fsSL --retry 3 --retry-delay 2 -o "$JAR.part" "https://github.com/tlaplus/tlaplus/releases/download/$VERSION/tla2tools.jar"
  mv "$JAR.part" "$JAR"
fi
echo "$SHA256  $JAR" | sha256sum -c - >/dev/null || { echo "tla2tools.jar does not match the pinned SHA-256"; exit 1; }

META="$(mktemp -d)"
trap 'rm -rf "$META"' EXIT

# config : what must happen
expect() {
  local cfg="$1" want="$2" out
  out="$(java -cp "$JAR" tlc2.TLC -workers 2 -noGenerateSpecTE -metadir "$META" -config "NoteFlow.$cfg.cfg" NoteFlow.tla 2>&1 || true)"
  if [ "$want" = "pass" ]; then
    grep -q "No error has been found" <<<"$out" || { echo "FAIL $cfg: expected no error"; echo "$out" | tail -20; exit 1; }
  else
    grep -q "$want" <<<"$out" || { echo "FAIL $cfg: expected \"$want\""; echo "$out" | tail -20; exit 1; }
  fi
  echo "ok   $cfg ($want)"
}

expect good pass
expect nonatomic "Invariant NoLostNote is violated"
expect nonidempotent "Invariant NoDuplicateRows is violated"
expect unfair "Temporal property EventuallyResolved was violated"
# Reachability: the model must be able to dead-letter a note and to store one. These "violations" are the point.
expect reach-NeverDeadLettered "Invariant NeverDeadLettered is violated"
expect reach-NeverStored "Invariant NeverStored is violated"
echo "TLA+ checks passed"
