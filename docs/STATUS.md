# Status

Honest list of what is done and what is not.

| Stage | Status | Notes |
|---|---|---|
| 0. Architecture | done | `docs/ARCHITECTURE.md`, `DECISIONS.md` |
| 1. Skeleton, building blocks, compose | code done, not verified | Builds, 7 unit tests green. NOT verified: `docker compose up` smoke check, 4 outbox/inbox integration tests (Testcontainers), MinIO image tag — Docker is not installed. |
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

- Docker is not installed on the development machine yet (2026-10-25), so
  `docker compose` smoke checks and Testcontainers tests cannot run until it is.
