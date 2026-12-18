#!/usr/bin/env bash
# Runs a command, and runs it once more if it failed because nwc misread its input. nwc 0.16.1 rarely fails while it
# loads metadata from valid assemblies: NW1011 (an OutOfMemoryException with gigabytes free) or NW1003 (a framework
# assembly "is not a valid managed assembly"), and the same compile then passes. Any other failure fails at once; a
# really invalid assembly fails again. Builds and publishes are incremental, so the second run redoes only what failed.
# Usage: .github/scripts/retry-nwc.sh <command> [args...]
set -uo pipefail
log=$(mktemp)
"$@" 2>&1 | tee "$log"
status=${PIPESTATUS[0]}
if [ "$status" -ne 0 ] && grep -qE 'error NW10(11|03)' "$log"; then
  rm -f "$log"
  echo "::warning::nwc failed reading metadata (NW1011/NW1003); running again: $*"
  exec "$@"
fi
rm -f "$log"
exit "$status"
