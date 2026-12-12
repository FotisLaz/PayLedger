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

started=$SECONDS
until [ "$(curl --silent --max-time 60 --output /dev/null --write-out '%{http_code}' "$base/health/live" || true)" = 200 ]; do
  [ $((SECONDS - started)) -lt "$wake_seconds" ] || fail "/health/live isn't 200 after $wake_seconds s"
  sleep 1
done
echo "OK   /health/live is 200 after $((SECONDS - started)) s"

"$(dirname "$0")/check-web-assets.sh" "$base" /login

# A fingerprinted file never changes under its name, so browsers may keep it without asking again.
framework=$(MSYS_NO_PATHCONV=1 docker run --rm --entrypoint ls "$WEB_IMAGE" /app/wwwroot/_framework)
file=$(grep -E '^dotnet\.native\.[a-z0-9]+\.wasm$' <<<"$framework" | head -n 1 || true)
[ -n "$file" ] || fail "$WEB_IMAGE has no fingerprinted dotnet.native.wasm"
cache=$(curl --silent --show-error --output /dev/null --write-out '%header{cache-control}' "$base/_framework/$file")
[[ "$cache" == *immutable* ]] || fail "_framework/$file has cache-control: $cache"
echo "OK   _framework/$file is cached as immutable"

# Behind the ingress the app sees plain http. HSTS shows that it trusts the ingress to say the browser used https.
if [[ "$base" == https://* ]]; then
  hsts=$(curl --silent --show-error --output /dev/null --write-out '%header{strict-transport-security}' "$base/login")
  [ -n "$hsts" ] || fail "no Strict-Transport-Security header: ReverseProxy:TrustedNetworks doesn't cover the ingress"
  echo "OK   the app knows it is served over https"
fi
