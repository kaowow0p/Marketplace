# Status

Honest list of what is done and what is not.

| Stage | Status | Notes |
|---|---|---|
| 0. Architecture | done | `docs/ARCHITECTURE.md`, `DECISIONS.md` |
| 1. Skeleton, building blocks, compose | done | 11 tests green (7 unit, 4 Testcontainers outbox/inbox). `docker compose up` smoke-checked: all infra healthy, 6 databases and 3 topics created. |
| 2. Identity | done | 17 tests green (3 unit, 14 integration). Compose smoke: register/login/me/admin login, `UserRegistered` in Kafka, traces in Jaeger, metrics in Prometheus, logs with CorrelationId + trace_id in Loki. |
| 3. Catalog | done | 12 tests green (integration: PostgreSQL + Redis + MinIO containers). Compose smoke: admin create, Redis cache key, image upload/download via MinIO, `ProductCreated` in Kafka, health Healthy. Not done: Redis tracing instrumentation, gRPC smoke from host (covered by test only). |
| 4. Inventory | not started | |
| 5. Orders + Cart | not started | |
| 6. Payments | not started | |
| 7. Saga end to end | not started | |
| 8. Search + Notifications | not started | |
| 9. Gateway | not started | |
| 10. Observability dashboards | not started | |
| 11. Resilience + chaos | not started | |
| 12. Load tests | not started | |
| 13. CI + Kubernetes | not started | |
| 14. Docs | not started | |

## Environment notes

- Docker Desktop 29.9.2 (2026-10-26). Images take ~8 GB. First `dotnet restore` inside Docker took 22 min once (slow NuGet at that moment); Dockerfiles use a shared BuildKit NuGet cache mount, a cold build now takes ~3.5 min.
