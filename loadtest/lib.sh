# Sourced by the load-test scripts. Expects $project to be set before it's sourced.
set -euo pipefail

# Git Bash would turn container paths like /loadtest/sql into Windows paths.
export MSYS_NO_PATHCONV=1

: "${LOADTEST_DEMO_PASSWORD:?Set LOADTEST_DEMO_PASSWORD, the demo password of the load-test database}"
export LOADTEST_DEMO_PASSWORD

cd "$(dirname "${BASH_SOURCE[0]}")/.."

counters_version=10.0.750501
diag_image="payledger-diag:counters-$counters_version"

compose() {
  docker compose -p "$project" -f docker-compose.yml -f loadtest/compose.loadtest.yml "$@"
}

# sqlcmd inside the sql container. The SA password comes from the container's own environment.
sql() {
  compose exec -T sql sh -c 'exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -I "$@"' sqlcmd "$@"
}

# A path Docker Desktop can bind-mount: C:/... on Windows, the plain path elsewhere.
host_path() {
  (cd "$1" && (pwd -W 2>/dev/null || pwd))
}

k6() {
  compose run --rm --no-deps -T k6 run --quiet -e DEMO_PASSWORD="$LOADTEST_DEMO_PASSWORD" "$@"
}
