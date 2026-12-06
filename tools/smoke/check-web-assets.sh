#!/usr/bin/env bash
# Fetches every script and stylesheet the given dashboard pages reference and fails unless each one returns 200.
# Checking the HTML alone missed a missing _framework/blazor.web.js (postmortem 2026-12-06).
#
# Usage: check-web-assets.sh <base-url> <path>...
#   COOKIE_JAR=<file> to send a signed-in session, e.g. for "/".
set -euo pipefail

base="${1:?usage: check-web-assets.sh <base-url> <path>...}"
shift
curl_args=(--silent --show-error)
if [ -n "${COOKIE_JAR:-}" ]; then
  curl_args+=(--cookie "$COOKIE_JAR")
fi

failed=0
for path in "$@"; do
  html=$(curl "${curl_args[@]}" "$base$path")
  assets=$(grep -oE '(src|href)="[^"]+\.(js|css)"' <<<"$html" | sed -E 's/^(src|href)="//; s/"$//' | sort -u || true)
  if [ -z "$assets" ]; then
    echo "FAIL $path references no scripts or stylesheets"
    failed=1
    continue
  fi

  for asset in $assets; do
    status=$(curl "${curl_args[@]}" --output /dev/null --write-out '%{http_code}' "$base/$asset")
    echo "$status $path -> $asset"
    if [ "$status" != 200 ]; then
      failed=1
    fi
  done
done

exit "$failed"
