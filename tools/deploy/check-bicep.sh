#!/usr/bin/env bash
# Builds and lints the Bicep files without signing in to Azure. A warning fails too.
set -euo pipefail
cd "$(dirname "$0")/../../infra"

failed=0
for file in bootstrap platform apps; do
  for check in build lint; do
    out=()
    [ "$check" = lint ] || out=(--stdout)
    # az prints its own upgrade notices as "WARNING:", and Bicep's findings as "... : Warning ..." or "... : Error ...".
    if ! messages=$(az bicep "$check" --file "$file.bicep" "${out[@]}" 2>&1 > /dev/null) || grep -qE ' : (Warning|Error) ' <<< "$messages"; then
      echo "FAIL $check $file.bicep"
      echo "$messages"
      failed=1
    else
      echo "OK   $check $file.bicep"
    fi
  done
done
exit "$failed"
