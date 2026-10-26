# Running locally

Requirements: Docker Desktop (running), .NET SDK 10. All commands are run from
the repository root.

## Start

```bash
docker compose up -d --build
```

- First start downloads images (~8 GB) and builds service images (a few minutes).
- Check state: `docker compose ps` — infrastructure shows `healthy`,
  `kafka-init` shows `Exited (0)` (it only creates topics).
- Start only part of the stack: `docker compose up -d postgres redis kafka`
  or a single service with its dependencies: `docker compose up -d --build identity`.

## Stop

| Command | Effect |
|---|---|
| `docker compose stop` | stop containers, keep them and all data |
| `docker compose down` | remove containers, **keep data** (volumes) |
| `docker compose down -v` | remove containers **and delete all data** (databases, Elasticsearch, MinIO) |

## URLs

| What | URL |
|---|---|
| Identity Swagger | http://localhost:5001/swagger |
| Health | http://localhost:5001/health/live, http://localhost:5001/health/ready |
| Grafana | http://localhost:3000 (no login) |
| Jaeger (traces) | http://localhost:16686 |
| Prometheus | http://localhost:9090 |
| MinIO console | http://localhost:9001 (minioadmin / minioadmin) |
| Elasticsearch | http://localhost:9200 |
| PostgreSQL | localhost:5432, user/password `marketplace` |
| Kafka (from host) | localhost:9094 |

Dev admin account (Development only): `admin@marketplace.local` / `Admin12345!`.

## Quick check

```bash
curl -X POST localhost:5001/api/auth/register -H "Content-Type: application/json" -d '{"email":"me@test.local","password":"Passw0rd!"}'
```

Logs of one service: `docker compose logs -f identity`.
Logs in Grafana: Explore → Loki → `{service_name="identity"}`.

## Tests

```bash
dotnet test Marketplace.slnx                                  # all tests (Docker must be running: Testcontainers)
dotnet test Marketplace.slnx --filter "Category!=Integration" # unit tests only, no Docker
```

## Run a service without Docker (debugging)

Start infrastructure in Docker, then the service from the IDE or:

```bash
docker compose up -d postgres kafka otel-collector jaeger loki prometheus
dotnet run --project services/identity/Identity.Api
```

It uses `appsettings.Development.json` (localhost connection strings) and listens on
http://localhost:5001. Stop the `identity` container first if it is running —
the port is the same.

## Troubleshooting

- `failed to connect to the docker API` — Docker Desktop is not running.
- `docker: command not found` in an old terminal — open a new terminal
  (Docker Desktop adds itself to PATH on install).
- Port already in use — another container or local process uses it:
  `docker compose ps`, stop the conflicting one.
- Clean rebuild of an image: `docker compose build --no-cache identity`.
