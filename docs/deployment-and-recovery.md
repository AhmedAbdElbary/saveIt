# Restricted single-host deployment and recovery runbook

This runbook documents the approved `TA-034` ([P1-32 / #30](https://github.com/AhmedAbdElbary/saveIt/issues/30)) single-host Linux Docker Compose topology for `CuttingOptimizer.Web` (web + single-replica durable worker) and PostgreSQL 18.

> [!IMPORTANT]
> **Scope boundary:** This runbook covers core packaging, explicit schema migration, health/readiness probes, secret injection, loopback-only private access, backup/restore, and restart recovery. It does **not** authorize provisioning a host, exposing public ingress, or claiming end-user authentication (Phase 1 uses a trusted internal single-owner model). Full integrated UI acceptance belongs to [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37).

## Architecture and topology

| Component | Image / runtime | Network | Host ports | Persistence |
| --- | --- | --- | --- | --- |
| `postgres` | `postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5` | `internal` (`internal: true`) | **None** | Named volume `postgres-data` at `/var/lib/postgresql` |
| `migrate` (`ops` profile) | `saveit-cutting-optimizer:local` (`--migrate`, non-root `app`) | `internal` (`internal: true`) | **None** | None (one-shot exit) |
| `app` (1 replica) | `saveit-cutting-optimizer:local` (`mcr.microsoft.com/dotnet/aspnet:10.0` glibc, non-root `app`) | `internal`, `ingress` | `127.0.0.1:${APP_PORT:-8080}:8080` only | Named volume `dataprotection-keys` at `/home/app/.aspnet/DataProtection-Keys` |

Key properties:

- **Single replica only:** `deploy.replicas: 1` runs one durable background worker alongside the web host.
- **Zero CDN or host-font dependency:** Committed Carbon Design System assets (`src/CuttingOptimizer.Ui/wwwroot`) and embedded SIL OFL-1.1 IBM Plex Sans fonts (`src/CuttingOptimizer.Infrastructure/Reporting/Fonts`) are bundled into the published output; the `Dockerfile` has no Node/npm stage and installs no host fonts.
- **HTTP inside the container:** `app` listens on HTTP port `8080` bound strictly to host loopback (`127.0.0.1`). `compose.yaml` sets `CuttingOptimizer__DisableHttpsRedirection=true` explicitly for this HTTP-only container; normal hosting leaves `UseHttpsRedirection()` enabled so HTTPS discovery via `ASPNETCORE_URLS`, Kestrel endpoints, `ASPNETCORE_HTTPS_PORTS`, or `HTTPS_PORT` continues to work.
- **Host filtering:** `ALLOWED_HOSTS=localhost;127.0.0.1` restricts accepted `Host` headers for loopback / SSH tunnel access.

## Prerequisites

- Linux host (or Docker Desktop for isolated verification) with Docker Engine and Docker Compose v2+.
- Repository checked out at the target revision.
- No existing service bound to `127.0.0.1:8080` (or pick a free `APP_PORT` in `.env`).

## 1. Secret injection and `.env` setup

Secrets are never placed in `.env`, `appsettings.json`, or source control. Both `.env` and `secrets/` are gitignored.

1. Copy the non-secret environment template:

   ```bash
   cp .env.example .env
   ```

2. Create the read-only secret files (default paths `./secrets/postgres_password` and `./secrets/co_connection_string`, or override with `POSTGRES_PASSWORD_FILE` / `CO_CONNECTION_STRING_FILE` pointing outside the checkout):

   ```bash
   mkdir -p secrets
   chmod 700 secrets

   # Generate a random password (no quotes or shell metacharacters)
   openssl rand -base64 32 | tr -d '\n/+= ' > secrets/postgres_password
   chmod 600 secrets/postgres_password

   # Read POSTGRES_DB and POSTGRES_USER from .env (matching compose.yaml defaults)
   # and compose the Npgsql connection string referencing the Compose service name 'postgres'.
   PG_DB="$(grep -E '^POSTGRES_DB=' .env | tail -n 1 | cut -d= -f2- || true)"
   PG_USER="$(grep -E '^POSTGRES_USER=' .env | tail -n 1 | cut -d= -f2- || true)"
   PG_DB="${PG_DB:-cutting_optimizer}"
   PG_USER="${PG_USER:-cutting_optimizer}"
   PG_PW="$(cat secrets/postgres_password)"
   printf 'Host=postgres;Port=5432;Database=%s;Username=%s;Password=%s' "$PG_DB" "$PG_USER" "$PG_PW" > secrets/co_connection_string
   unset PG_DB PG_USER PG_PW
   chmod 600 secrets/co_connection_string
   ```

   Ensure the file permissions allow Docker Compose to mount them readable by container UID `1654` (`app`) or PostgreSQL inside `/run/secrets/`. On startup, `Program.cs` validates `CO_CONNECTION_STRING_FILE` fail-fast: if set to whitespace, a missing file, or an empty file, startup aborts before starting Kestrel or the worker without logging secret contents.

   > [!NOTE]
   > For direct local `dotnet` development outside Docker Compose, use `ConnectionStrings:CuttingOptimizer` via `dotnet user-secrets` or environment variable (`ConnectionStrings__CuttingOptimizer`), **not** `ConnectionStrings:DefaultConnection`. See [Developer setup and verification](development.md#local-developer-postgresql-18-setup).

## 2. Build, validate config, and start PostgreSQL

```bash
docker compose config --quiet
docker compose build --no-cache
docker compose up -d postgres
```

Wait until `postgres` reports `healthy`:

```bash
docker compose ps postgres
```

Verify PostgreSQL has **zero published host ports**:

```bash
docker compose port postgres 5432 || echo "No host port published (expected)"
```

## 3. Explicit schema migration

`CuttingOptimizer.Web` **never** runs EF Core migrations automatically during normal web startup. Apply schema migrations explicitly with the one-shot `migrate` service under the `ops` profile:

```bash
docker compose --profile ops run --rm migrate
```

The `--migrate` flag configures persistence without registering `DurableJobWorker`, runs `Database.MigrateAsync()`, logs completion (or redacted failure exception type), and exits `0` on success or `1` on failure without starting Kestrel. Running the command a second time is idempotent.

Apply migrations **before** starting `app` on a fresh database or after upgrading to a revision with new EF Core migrations.

## 4. Start the application and verify health

```bash
docker compose up -d app
docker compose ps
docker compose port app 8080
```

Expected port mapping: `127.0.0.1:8080` (never `0.0.0.0:8080`).

Check the operational endpoints (mapped outside `/api/v1`):

| Endpoint | Healthy response | Unhealthy response | Purpose |
| --- | --- | --- | --- |
| `GET /health/live` | `200` `{"status":"Healthy"}` | — | Process liveness probe (no DB check). |
| `GET /health/ready` | `200` `{"status":"Healthy"}` | `503` `{"status":"Unhealthy"}` | Readiness probe verifying `NpgsqlDataSource` and `SELECT 1` (2s timeout). Redacted: never emits SQL, connection strings, hosts, or stack traces. |

```bash
curl -fsS http://127.0.0.1:8080/health/live
curl -fsS http://127.0.0.1:8080/health/ready
```

## 5. Private access via SSH port forwarding

Do not expose port `8080` or `5432` to public networks or configure unauthenticated reverse-proxy ingress. Authorized operators access the loopback-bound service over an SSH local tunnel:

```bash
ssh -N -L 8080:127.0.0.1:8080 <operator>@<host>
```

Then browse `http://localhost:8080` or call `http://127.0.0.1:8080/api/v1/...` from the operator workstation. Because `ALLOWED_HOSTS=localhost;127.0.0.1`, requests with unexpected `Host` headers are rejected with `400`.

## 6. Smoke verification and restart recovery

Submit a durable job through the API (requires `Idempotency-Key` header):

```bash
curl -fsS -X POST http://127.0.0.1:8080/api/v1/jobs \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: smoke-001' \
  -d '{
    "schemaVersion": 1,
    "unit": "mm",
    "material": "Steel",
    "profile": "Tube",
    "settings": {
      "stockLength": "100",
      "bladeWidth": "3",
      "kerfAccountingMode": "ActualCut",
      "minReusableRemnant": "10"
    },
    "demand": [
      { "lineId": "A", "length": "48", "quantity": 1 },
      { "lineId": "B", "length": "49", "quantity": 1 }
    ]
  }'
```

Poll status, result, and usage:

```bash
curl -fsS http://127.0.0.1:8080/api/v1/jobs/<jobId>
curl -fsS http://127.0.0.1:8080/api/v1/jobs/<jobId>/result
curl -fsS http://127.0.0.1:8080/api/v1/jobs/<jobId>/usage
```

Cancel a queued or running job (idempotent):

```bash
curl -fsS -X POST http://127.0.0.1:8080/api/v1/jobs/<jobId>/cancel
```

Test restart recovery:

```bash
docker compose restart app
# Wait for healthy status, then re-read persisted job/result/usage records
docker compose ps app
curl -fsS http://127.0.0.1:8080/health/ready
curl -fsS http://127.0.0.1:8080/api/v1/jobs/<jobId>
```

Persisted jobs, attempts, committed results, and usage records survive container restarts because all durable state lives in PostgreSQL (`postgres-data`). On startup, `DurableJobWorker` runs recovery reconciliation for any expired or interrupted leases before claiming new work.

## 7. Backup and isolated restore verification

Always back up using PostgreSQL custom format (`-Fc`) with compression and without role/privilege bindings. Quiesce `app` while capturing both the dump and the baseline row counts so live worker writes cannot cause false mismatches during restore verification:

```bash
BACKUP_DIR=/var/backups/saveit
TIMESTAMP="$(date -u +%Y%m%dT%H%M%SZ)"
DUMP_FILE="${BACKUP_DIR}/cutting_optimizer_${TIMESTAMP}.dump"

(
  set -euo pipefail
  mkdir -p "$BACKUP_DIR"

  docker compose stop app
  trap 'docker compose start app' EXIT

  docker compose exec -T postgres sh -ec \
    'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc -Z 6 --no-owner --no-privileges' \
    > "$DUMP_FILE"

  sha256sum "$DUMP_FILE" > "${DUMP_FILE}.sha256"

  : > "${DUMP_FILE}.counts"
  for tbl in jobs job_attempts job_results job_usage_records; do
    COUNT=$(docker compose exec -T postgres sh -ec "psql -U \"\$POSTGRES_USER\" -d \"\$POSTGRES_DB\" -Atc \"SELECT count(*) FROM ${tbl};\"")
    echo "${tbl}=${COUNT}" >> "${DUMP_FILE}.counts"
  done
)
```

Verify every backup by restoring into a **fresh isolated database** (never overwrite the live database during verification) and comparing against the quiesced baseline counts in `"${DUMP_FILE}.counts"`:

```bash
(
  set -euo pipefail
  RESTORE_DB="co_restore_$(date -u +%Y%m%dT%H%M%SZ)_$$"

  # Verify checksum first
  sha256sum -c "${DUMP_FILE}.sha256"

  # Create a fresh empty database without dropping any existing database;
  # abort immediately if the name already exists (including if POSTGRES_DB matches it).
  docker compose exec -T postgres sh -ec \
    "psql -U \"\$POSTGRES_USER\" -d postgres -v ON_ERROR_STOP=1 -c 'CREATE DATABASE ${RESTORE_DB};'"

  # Register cleanup only after CREATE DATABASE succeeds so this run drops only the database it created.
  trap 'docker compose exec -T postgres sh -ec "psql -U \"\$POSTGRES_USER\" -d postgres -v ON_ERROR_STOP=1 -c '\''DROP DATABASE IF EXISTS ${RESTORE_DB};'\''" >/dev/null 2>&1 || true' EXIT

  # Restore transactionally
  docker compose exec -T postgres sh -ec \
    "pg_restore -U \"\$POSTGRES_USER\" -d '${RESTORE_DB}' --single-transaction --no-owner --no-privileges" \
    < "$DUMP_FILE"

  # Compare restored row counts against the quiesced baseline captured with the dump
  for tbl in jobs job_attempts job_results job_usage_records; do
    EXPECTED=$(awk -F= -v t="$tbl" '$1 == t { print $2 }' "${DUMP_FILE}.counts")
    RESTORED=$(docker compose exec -T postgres sh -ec "psql -U \"\$POSTGRES_USER\" -d '${RESTORE_DB}' -Atc \"SELECT count(*) FROM ${tbl};\"")
    echo "${tbl}: expected=${EXPECTED} restored=${RESTORED}"
    test "$EXPECTED" = "$RESTORED"
  done
)
```

When performing a **real disaster recovery**, stop `app` first (`docker compose stop app`), verify the backup SHA-256 and isolated restore counts, point `postgres` at a fresh database/volume, restore with `pg_restore --single-transaction --no-owner --no-privileges`, run `docker compose --profile ops run --rm migrate` if deploying a newer revision, and restart `app`.

## 8. Failure troubleshooting

| Symptom | Likely cause | Action |
| --- | --- | --- |
| `app` or `migrate` exits immediately with `CO_CONNECTION_STRING_FILE ...` error | Secret file path is blank, missing, unreadable, or empty | Check `secrets/co_connection_string` exists, is non-empty, and matches `CO_CONNECTION_STRING_FILE` in `compose.yaml`. |
| `GET /health/ready` returns `503 {"status":"Unhealthy"}` | Database unreachable, wrong password in `co_connection_string`, or query exceeded 2s | Check `docker compose ps postgres` and `docker compose logs --tail=50 app`. Confirm `POSTGRES_PASSWORD_FILE` and `co_connection_string` password match. |
| `migrate` exits `1` | PostgreSQL not ready, invalid credentials, or migration error | Check `docker compose logs --tail=50 postgres` and stderr from `docker compose --profile ops run --rm migrate`. Fix the root cause before starting `app`. |
| HTTP `400 Invalid Hostname` through tunnel | `Host` header not in `ALLOWED_HOSTS` | Access via `http://localhost:<port>` or `http://127.0.0.1:<port>`, or explicitly configure `ALLOWED_HOSTS` in `.env`. |
| `POST /api/v1/jobs` returns `503 persistence_unavailable` | `app` started without `CO_CONNECTION_STRING_FILE` or `ConnectionStrings:CuttingOptimizer` | Verify `CO_CONNECTION_STRING_FILE` is mounted and non-empty; restart `app`. |
| Data Protection key warning on restart | Named volume `dataprotection-keys` missing or wrong ownership | Confirm volume mounts at `/home/app/.aspnet/DataProtection-Keys` and is writable by UID `1654` (`app`). |

## Residual limitations

- Full integrated UI end-to-end acceptance is deferred to [P1-33 / #37](https://github.com/AhmedAbdElbary/saveIt/issues/37); this runbook only verifies the core packaged deployment, migration, health, API job lifecycle, restart recovery, and backup/restore workflow.
- Phase 1 assumes a trusted internal single-owner deployment behind private access; it provides no user authentication, RBAC, TLS termination, or multi-replica worker coordination.
- Cooperative solver deadlines are bounded by `OptimizationLimits`; process isolation / hard worker termination is not part of Phase 1.
