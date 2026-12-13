#!/usr/bin/env bash
# Fetches every script and stylesheet the given dashboard pages reference and fails unless each one returns 200.
# Checking the HTML alone missed a missing _framework/blazor.web.js (postmortem 2026-12-06).
#
# Usage: check-web-assets.sh <base-url> <path>...
#   COOKIE_JAR=<file> to send a signed-in session, e.g. for "/".
#   WEB_IMAGE=<image> to also check the WebAssembly files of the account page. No page's HTML names them:
#     blazor.web.js loads dotnet.js at runtime, and the .wasm list is inside dotnet.js. So the file names come
#     from the image's wwwroot/_framework, and each one is fetched from <base-url> without a cookie.
set -euo pipefail

base="${1:?usage: check-web-assets.sh <base-url> <path>...}"
shift
curl_args=()
if [ -n "${COOKIE_JAR:-}" ]; then
  curl_args+=(--cookie "$COOKIE_JAR")
fi

# curl's own error names the host, and the deploy log is public. So a failure prints only the exit code and the path.
get() {
  local path="$1" code
  shift
  curl --silent "$@" "$base$path" || { code=$?; echo "FAIL curl exit $code on $path" >&2; return "$code"; }
}

failed=0
for path in "$@"; do
  html=$(get "$path" "${curl_args[@]}")
  assets=$(grep -oE '(src|href)="[^"]+\.(js|css)"' <<<"$html" | sed -E 's/^(src|href)="//; s/"$//' | sort -u || true)
  if [ -z "$assets" ]; then
    echo "FAIL $path references no scripts or stylesheets"
    failed=1
    continue
  fi

  for asset in $assets; do
    status=$(get "/$asset" "${curl_args[@]}" --output /dev/null --write-out '%{http_code}')
    echo "$status $path -> $asset"
    if [ "$status" != 200 ]; then
      failed=1
    fi
  done
done

if [ -n "${WEB_IMAGE:-}" ]; then
  # MSYS_NO_PATHCONV keeps Git Bash on Windows from rewriting the container path.
  framework=$(MSYS_NO_PATHCONV=1 docker run --rm --entrypoint ls "$WEB_IMAGE" /app/wwwroot/_framework)
  # The runtime's loader, the runtime itself, and the account page's own assembly. The last two are fingerprinted.
  for pattern in '^dotnet\.js$' '^dotnet\.native\.[a-z0-9]+\.wasm$' '^PayLedger\.Web\.Client\.[a-z0-9]+\.wasm$'; do
    name=$(grep -E "$pattern" <<<"$framework" | head -n 1 || true)
    if [ -z "$name" ]; then
      echo "FAIL $WEB_IMAGE has no _framework file matching $pattern"
      failed=1
      continue
    fi

    case "$name" in
      *.wasm) expected=application/wasm ;;
      *) expected=text/javascript ;;
    esac
    result=$(get "/_framework/$name" --output /dev/null --write-out '%{http_code} %{content_type}')
    echo "$result $WEB_IMAGE -> _framework/$name"
    if [[ "$result" != "200 $expected"* ]]; then
      failed=1
    fi
  done
fi

exit "$failed"
