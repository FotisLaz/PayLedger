#!/usr/bin/env bash
# Builds a phase's base backup. Every run of the phase restores it, so each run starts from the same data.
#   loadtest/prepare.sh before          start sql, api and fakeprovider, seed, back up
#   loadtest/prepare.sh after before    restore the before phase's backup, let the API migrate, back up
# HISTORY_TRANSACTIONS sets the size of the seeded history (default 1000000).
phase=$1
from=${2:-}
project="plload-$phase"
source "$(dirname "$0")/lib.sh"

docker image inspect "$diag_image" > /dev/null 2>&1 \
  || docker build -t "$diag_image" --build-arg COUNTERS_VERSION="$counters_version" loadtest/diag

compose up -d --build --wait sql
compose exec -T sql mkdir -p /var/opt/mssql/backup

if [ -n "$from" ]; then
  source_sql=$(docker ps -aq --filter "label=com.docker.compose.project=plload-$from" --filter label=com.docker.compose.service=sql)
  mkdir -p loadtest/results/.tmp
  docker cp "$source_sql:/var/opt/mssql/backup/base.bak" loadtest/results/.tmp/base.bak
  docker cp loadtest/results/.tmp/base.bak "$(compose ps -q sql):/var/opt/mssql/backup/from-$from.bak"
  rm -f loadtest/results/.tmp/base.bak
  sql -Q "RESTORE DATABASE PayLedgerLoad FROM DISK = N'/var/opt/mssql/backup/from-$from.bak' WITH REPLACE"
  compose up -d --build --wait api fakeprovider
else
  compose up -d --build --wait api fakeprovider
  sql -d PayLedgerLoad -v HistoryTransactions="${HISTORY_TRANSACTIONS:-1000000}" -i /loadtest/sql/seed.sql
fi

compose stop api
sql -d PayLedgerLoad -i /loadtest/sql/base.sql
sql -Q "BACKUP DATABASE PayLedgerLoad TO DISK = N'/var/opt/mssql/backup/base.bak' WITH INIT, FORMAT"
echo "Base backup for $project is ready."
