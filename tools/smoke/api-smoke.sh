#!/usr/bin/env bash
# Walks through the API the way a client does: health, token, deposit and its webhook, transfer, replay, reconciliation.
# Needs bash and curl only, because in Azure it runs in a small container inside the environment.
#
# It works as the user "smoke", which the migrate command creates, on two accounts of its own. Alice's and Bob's
# accounts are never touched. The Admin only reads reconciliation.
#
# Usage: API_URL=http://localhost:8080 DEMO_PASSWORD=... api-smoke.sh
set -euo pipefail

api="${API_URL:?Set API_URL}/api/v1"
: "${DEMO_PASSWORD:?Set DEMO_PASSWORD}"

# How long a paused database or an app at zero replicas may take to answer.
wake_seconds="${WAKE_SECONDS:-300}"
headers=$(mktemp)
trap 'rm -f "$headers"' EXIT

ok() { echo "OK   $*"; }
fail() { echo "FAIL $*"; exit 1; }

# The value of a JSON field in a flat object. Good enough for our own DTOs, and it saves installing jq.
field() { sed -nE "s/.*\"$1\":\"?([^\",}]*).*/\1/p" | head -n 1; }

new_key() { echo "smoke-$(cat /proc/sys/kernel/random/uuid)"; }

# call <method> <path> <token> [body] [idempotency key]: sets $status and $body. The token and the body go in through
# curl's config on stdin, so a password never shows up in a process list. curl's own error names the host, and the deploy
# log is public, so only its exit code is printed.
call() {
  local method="$1" path="$2" token="$3" data="${4:-}" key="${5:-}" answer
  answer=$(
    {
      [ -z "$token" ] || echo "header = \"Authorization: Bearer $token\""
      [ -z "$key" ] || echo "header = \"Idempotency-Key: $key\""
      if [ -n "$data" ]; then
        echo 'header = "Content-Type: application/json"'
        echo "data = \"$(sed 's/\\/\\\\/g; s/"/\\"/g' <<<"$data")\""
      fi
    } | curl --silent --max-time 240 --config - --request "$method" --dump-header "$headers" \
      --write-out '\n%{http_code}' "$api$path"
  ) || {
    echo "     curl exit $? on $method $path"
    answer=$'\n000'
  }
  status="${answer##*$'\n'}"
  body="${answer%$'\n'*}"
}

# Money calls answer 409 or 503 while something is busy or still starting, and ask for a retry with the same key.
call_money() {
  local deadline=$((SECONDS + wake_seconds))
  while true; do
    call "$@"
    case "$status" in 000 | 409 | 429 | 503) ;; *) return ;; esac
    [ "$SECONDS" -lt "$deadline" ] || return 0
    echo "     $2 answered $status, trying again with the same key"
    sleep 5
  done
}

token_for() {
  call POST /auth/token "" "{\"userName\":\"$1\",\"password\":\"$DEMO_PASSWORD\"}"
  [ "$status" = 200 ] || fail "token for $1: $status $body"
  token=$(field accessToken <<<"$body")
}

account_named() {
  call GET "/accounts?limit=100" "$token"
  [ "$status" = 200 ] || fail "account list: $status $body"
  account=$(tr '{' '\n' <<<"$body" | grep -F "\"name\":\"$1\"" | field id || true)
  if [ -z "$account" ]; then
    call POST /accounts "$token" "{\"name\":\"$1\",\"currency\":\"EUR\"}"
    [ "$status" = 201 ] || fail "create account $1: $status $body"
    account=$(field id <<<"$body")
  fi
}

balance_of() {
  call GET "/accounts/$1" "$token"
  [ "$status" = 200 ] || fail "balance: $status $body"
  balance=$(field balance <<<"$body")
}

started=$SECONDS
while true; do
  code=0
  status=$(curl --silent --max-time 30 --output /dev/null --write-out '%{http_code}' "${API_URL}/health/ready") || code=$?
  [ "$status" != 200 ] || break
  [ $((SECONDS - started)) -lt "$wake_seconds" ] || fail "/health/ready isn't 200 after $wake_seconds s: $status, curl exit $code"
  sleep 2
done
ok "/health/ready is 200 after $((SECONDS - started)) s"

token_for smoke
ok "token for the smoke user"

account_named "Smoke source"
source="$account"
account_named "Smoke destination"
destination="$account"
balance_of "$source"
before_source="$balance"
balance_of "$destination"
before_destination="$balance"

# The FakeProvider declines some charges on purpose, so a declined deposit is tried again with a new key.
deposited=""
for attempt in 1 2 3 4 5; do
  call_money POST /deposits "$token" "{\"accountId\":\"$source\",\"amount\":1000,\"currency\":\"EUR\"}" "$(new_key)"
  [ "$status" = 202 ] || fail "deposit: $status $body"
  deposit=$(field id <<<"$body")
  state=Pending
  for _ in $(seq 1 30); do
    call GET "/deposits/$deposit" "$token"
    state=$(field status <<<"$body")
    [ "$state" = Pending ] || break
    sleep 2
  done
  echo "     deposit attempt $attempt is $state $(field failureReason <<<"$body")"
  if [ "$state" = Succeeded ]; then
    deposited=yes
    break
  fi
  [ "$state" = Failed ] || fail "deposit $deposit is still $state after a minute: the provider's webhook didn't arrive"
done
[ -n "$deposited" ] || fail "five deposits in a row were declined"
ok "deposit charged by the provider and credited by its webhook"

key=$(new_key)
transfer="{\"sourceAccountId\":\"$source\",\"destinationAccountId\":\"$destination\",\"amount\":1000,\"currency\":\"EUR\"}"
call_money POST /transfers "$token" "$transfer" "$key"
[ "$status" = 201 ] || fail "transfer: $status $body"
first="$body"
call_money POST /transfers "$token" "$transfer" "$key"
[ "$status" = 201 ] || fail "replayed transfer: $status $body"
[ "$body" = "$first" ] || fail "the replay returned another transfer"
grep -qi '^idempotent-replayed: true' "$headers" || fail "the replay has no Idempotent-Replayed header"
ok "transfer, and its replay with the same key returns the same response"

call POST /transfers "$token" "${transfer/1000/1001}" "$key"
[ "$status" = 422 ] || fail "the same key with another body: expected 422, got $status"
ok "the same key with another body is refused"

balance_of "$source"
[ "$balance" = "$before_source" ] || fail "source balance: expected $before_source, got $balance"
balance_of "$destination"
[ "$balance" = $((before_destination + 1000)) ] || fail "destination balance: expected $((before_destination + 1000)), got $balance"
ok "balances moved by exactly one deposit and one transfer"

token_for admin
call GET /reconciliation "$token"
[ "$status" = 200 ] || fail "reconciliation: $status $body"
[ "$(field isBalanced <<<"$body")" = true ] || fail "reconciliation found a mismatch: $body"
ok "reconciliation is balanced"
echo "The API smoke run passed in $((SECONDS - started)) s"
