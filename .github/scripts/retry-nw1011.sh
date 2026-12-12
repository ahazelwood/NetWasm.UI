#!/usr/bin/env bash
# Runs a command, and runs it once more if it failed because nwc crashed (NW1011). nwc 0.16.1 rarely crashes while it
# loads metadata (an OutOfMemoryException with gigabytes free), and the same compile then passes. Any other failure
# fails at once. Builds and publishes are incremental, so the second run redoes only what failed.
# Usage: .github/scripts/retry-nw1011.sh <command> [args...]
set -uo pipefail
log=$(mktemp)
"$@" 2>&1 | tee "$log"
status=${PIPESTATUS[0]}
if [ "$status" -ne 0 ] && grep -q 'error NW1011' "$log"; then
  rm -f "$log"
  echo "::warning::nwc crashed (NW1011); running again: $*"
  exec "$@"
fi
rm -f "$log"
exit "$status"
