# Status

Honest list of what is done and what is not.

| Stage | Status | Notes |
|---|---|---|
| 0. Architecture | done | `docs/ARCHITECTURE.md`, `DECISIONS.md` |
| 1. Skeleton, building blocks, compose | done | 11 tests green (7 unit, 4 Testcontainers outbox/inbox). `docker compose up` smoke-checked: all infra healthy, 6 databases and 3 topics created. |
| 2. Identity | not started | |
| 3. Catalog | not started | |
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

- Docker Desktop 29.9.2 is installed (2026-10-26). Its disk image is on C:, which has little free space; images take ~6.3 GB.
