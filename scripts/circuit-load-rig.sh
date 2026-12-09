#!/usr/bin/env bash
# A copy of the demo stack to load test, so the test never touches the demo's own app or database. It starts a Postgres
# container and an app container (both from the images the demo stack uses), copies the demo databases and roles into the
# copy, and leaves the app on http://127.0.0.1:8081. Run it from Git Bash or WSL: it pipes pg_dump between containers, which
# PowerShell's pipeline would corrupt.
#
#   scripts/circuit-load-rig.sh [DB_CPUS] [APP_CPUS] [POOL] [MAX_CONNECTIONS]
#   scripts/circuit-load-rig.sh 4 0 100 400        # database limited to 4 CPUs, app unlimited, pool 100, 400 connections
#
# 0 CPUs means no limit. The demo stack must be running (docker compose -f docker-compose.demo.yml up). The copy reads the
# demo's databases and writes nothing to them. The scheduled refresh is off in the copy, so it doesn't write to its own.
# Run it again to rebuild from scratch, which is also how to clear one run's connections and memory before the next.
# Remove the copy with:  docker rm -f linkbase-load-app linkbase-load-db
set -euo pipefail

DB_CPUS=${1:-0}
APP_CPUS=${2:-0}
POOL=${3:-100}
MAX_CONNECTIONS=${4:-400}
NETWORK=${NETWORK:-linkbase-demo_default}
SOURCE_DB=${SOURCE_DB:-linkbase-demo-db-1}
IMAGE=${IMAGE:-linkbase-demo:local}
export MSYS_NO_PATHCONV=1

docker rm -f linkbase-load-app linkbase-load-db >/dev/null 2>&1 || true

db_limit=(); [ "$DB_CPUS" != "0" ] && db_limit=(--cpus "$DB_CPUS")
app_limit=(); [ "$APP_CPUS" != "0" ] && app_limit=(--cpus "$APP_CPUS")

# pg_stat_statements is loaded so a run can say which queries cost the most (see performance.md).
docker run -d --name linkbase-load-db --network "$NETWORK" --network-alias loaddb "${db_limit[@]}" \
  -e POSTGRES_USER=linkbase -e POSTGRES_PASSWORD=demo-only -e POSTGRES_DB=postgres postgres:16-alpine \
  -c max_connections="$MAX_CONNECTIONS" -c shared_buffers=512MB -c shared_preload_libraries=pg_stat_statements >/dev/null
until docker exec linkbase-load-db pg_isready -U linkbase >/dev/null 2>&1; do sleep 1; done

# Roles first, so the copied databases keep their grants and row policies.
docker exec "$SOURCE_DB" pg_dumpall -U linkbase --roles-only | docker exec -i linkbase-load-db psql -U linkbase -d postgres >/dev/null 2>&1 || true
for db in consultancy climbing_demo linkbase_code archimate; do
  docker exec linkbase-load-db psql -U linkbase -d postgres -c "create database $db" >/dev/null
  docker exec "$SOURCE_DB" pg_dump -U linkbase -Fc "$db" | docker exec -i linkbase-load-db pg_restore -U linkbase -d "$db" --no-owner >/dev/null 2>&1 || true
done
docker exec linkbase-load-db psql -U linkbase -d archimate -c "create extension if not exists pg_stat_statements" >/dev/null

docker run -d --name linkbase-load-app --network "$NETWORK" -p 127.0.0.1:8081:8080 --read-only --tmpfs /tmp "${app_limit[@]}" \
  -e ASPNETCORE_ENVIRONMENT=Demo -e Extraction__Enabled=false -e Refresh__Enabled=false \
  -e "ConnectionStrings__ClimbingDemo=Host=loaddb;Database=climbing_demo;Username=linkbase;Password=demo-only" \
  -e "ConnectionStrings__Consultancy=Host=loaddb;Database=consultancy;Username=linkbase;Password=demo-only" \
  -e "ConnectionStrings__LinkbaseCode=Host=loaddb;Database=linkbase_code;Username=linkbase;Password=demo-only" \
  -e "ConnectionStrings__ArchiMate=Host=loaddb;Database=archimate;Username=linkbase;Password=demo-only;Maximum Pool Size=$POOL" \
  "$IMAGE" >/dev/null
until curl -s -o /dev/null http://127.0.0.1:8081/signin; do sleep 1; done

echo "Ready on http://127.0.0.1:8081 (database CPUs: $DB_CPUS, app CPUs: $APP_CPUS, pool: $POOL, max connections: $MAX_CONNECTIONS)."
echo "Which queries cost the most after a run:"
echo "  docker exec linkbase-load-db psql -U linkbase -d archimate -c \"select calls, round(total_exec_time) ms, left(query, 100) from pg_stat_statements order by total_exec_time desc limit 7\""
