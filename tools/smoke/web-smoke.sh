#!/usr/bin/env bash
# Checks a running dashboard from outside: it is up, the login page renders, and every script, stylesheet and
# WebAssembly file is there and cached for good. It doesn't sign in, so it never wakes the API or the database.
#
# Usage: WEB_IMAGE=<the image it runs> web-smoke.sh <base-url>
set -euo pipefail

base="${1:?usage: WEB_IMAGE=<image> web-smoke.sh <base-url>}"
: "${WEB_IMAGE:?Set WEB_IMAGE to the image the dashboard runs}"
wake_seconds="${WAKE_SECONDS:-180}"

fail() { echo "FAIL $*"; exit 1; }

# curl's own error names the host, and the deploy log is public. So a failure prints only the exit code and the path.
get() {
  local path="$1" code
  shift
  curl --silent "$@" "$base$path" || { code=$?; echo "FAIL curl exit $code on $path" >&2; return "$code"; }
}

started=$SECONDS
while true; do
  code=0
  status=$(curl --silent --max-time 60 --output /dev/null --write-out '%{http_code}' "$base/health/live") || code=$?
  [ "$status" != 200 ] || break
  [ $((SECONDS - started)) -lt "$wake_seconds" ] || fail "/health/live isn't 200 after $wake_seconds s: $status, curl exit $code"
  sleep 1
done
echo "OK   /health/live is 200 after $((SECONDS - started)) s"

"$(dirname "$0")/check-web-assets.sh" "$base" /login

# A fingerprinted file never changes under its name, so browsers may keep it without asking again.
framework=$(MSYS_NO_PATHCONV=1 docker run --rm --entrypoint ls "$WEB_IMAGE" /app/wwwroot/_framework)
file=$(grep -E '^dotnet\.native\.[a-z0-9]+\.wasm$' <<<"$framework" | head -n 1 || true)
[ -n "$file" ] || fail "$WEB_IMAGE has no fingerprinted dotnet.native.wasm"
cache=$(get "/_framework/$file" --output /dev/null --write-out '%header{cache-control}')
[[ "$cache" == *immutable* ]] || fail "_framework/$file has cache-control: $cache"
echo "OK   _framework/$file is cached as immutable"

# Behind the ingress the app sees plain http. HSTS shows that it trusts the ingress to say the browser used https.
if [[ "$base" == https://* ]]; then
  hsts=$(get /login --output /dev/null --write-out '%header{strict-transport-security}')
  [ -n "$hsts" ] || fail "no Strict-Transport-Security header: ReverseProxy:TrustedNetworks doesn't cover the ingress"
  echo "OK   the app knows it is served over https"
fi
