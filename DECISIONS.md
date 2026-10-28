# Decisions

Short architecture decision log. Format: decision — why — trade-off.

1. **.NET 10 (LTS)** — current LTS, installed SDK 10.0.401.
2. **One PostgreSQL server, one database per service** — "database per
   service" is about ownership and isolation, not about physical servers;
   one container keeps the laptop setup light. Trade-off: one server is a
   shared failure point in dev; in production each database would be its own
   instance.
3. **Saga orchestration in Orders, steps over gRPC/HTTP** (not choreography,
   not Kafka commands) — one place that shows the whole flow and all failure
   paths; easier to read and test. Kafka is used for integration events
   (outbox → consumers). Trade-off: Orders depends on Inventory/Payments
   availability; mitigated by Polly, persisted saga state and reservation TTL.
4. **Reserve synchronously inside `POST /orders`, pay/commit in background** —
   buyers in a flash sale get "sold out" immediately; payment latency does not
   hold the HTTP request. Response is `202 Accepted`, client polls
   `GET /orders/{id}`.
5. **Saga state in the `orders` row** (status, attempts, next_attempt_at)
   instead of a separate saga table or a framework (MassTransit) — fewer moving
   parts, the state machine is plain code that is easy to explain.
6. **Inventory: Redis Lua gate + PostgreSQL conditional UPDATE + CHECK
   constraint** — Redis absorbs the stampede, PostgreSQL guarantees
   correctness. If Redis is down, Inventory degrades to PostgreSQL only (slower,
   still correct). Redis is re-synced from PostgreSQL periodically.
7. **Dapper in Inventory hot path, EF Core elsewhere** — conditional updates
   and Lua orchestration are clearer in SQL; CRUD is simpler in EF Core.
   Inventory still owns its schema through EF Core migrations (one migration
   mechanism for all services); Dapper only runs the hot-path queries.
8. **JWT HS256 with a shared secret** — simplest working setup for a demo.
   Trade-off: every validating service knows the signing key. Production would
   use RS256 + JWKS endpoint so only Identity can sign.
9. **Refresh token rotation with family revocation**, stored as SHA-256 hash.
10. **Password hashing with `PasswordHasher<T>`** from
    `Microsoft.Extensions.Identity.Core` (PBKDF2) without full ASP.NET Identity —
    less magic, small user table.
11. **Telemetry through the OpenTelemetry Collector** — services only know one
    OTLP endpoint; the collector fans out to Jaeger / Prometheus / Loki.
    Serilog writes to console and to OTLP.
12. **Kafka in KRaft mode, single broker** (no ZooKeeper) — enough for dev.
    Topics are auto-created by a compose init container with 3 partitions.
13. **Search does not need an inbox table** — Elasticsearch writes are
    idempotent upserts by product id, guarded by an external `version`
    (product `version` from Catalog), so duplicates and reordering are harmless.
14. **Cart uses Redis for idempotency markers** — it has no SQL database.
15. **Payments idempotency by unique `idempotency_key` column** — the first
    request inserts the row, concurrent duplicates hit the unique constraint and
    read the stored result.
16. **Swagger via Swashbuckle** on each service in Development; Gateway does not
    aggregate Swagger (each service exposes its own `/swagger`).
17. **xUnit + Testcontainers** for integration tests against real
    PostgreSQL/Redis/Kafka; unit tests for pure logic.
18. **Central Package Management** (`Directory.Packages.props`) — one place for
    package versions.
19. **MinIO image from `cgr.dev/chainguard/minio` (pinned by digest)** —
    official `minio/minio` images are no longer on Docker Hub/Quay. The image is
    distroless (no shell), so there is no compose healthcheck; Catalog creates its
    bucket itself and checks MinIO in `/health/ready`.
20. **OTel Collector exporters `otlp_grpc` / `otlp_http`** — the old `otlp` /
    `otlphttp` names are deprecated in collector 0.16x.
21. **Dockerfiles: build context = repo root, NuGet BuildKit cache mount** —
    services reference `building-blocks/`; the shared `id=nuget` cache makes
    restores fast across all service images.
22. **`GSS Encryption Mode=Disable` in container connection strings** — the
    ASP.NET runtime image has no Kerberos library; Npgsql would log a
    `libgssapi_krb5` error on every connect otherwise.
23. **Shared `Marketplace.Testing` library** — `ServiceFactory<TProgram>`
    (WebApplicationFactory + PostgreSQL Testcontainer + fake Kafka producer) and
    `TestTokens` so every service's integration tests look the same.
24. **Product images are served through Catalog** (`GET /api/products/{id}/image`),
    bucket stays private — no bucket policy or presigned URLs to manage. Each
    upload gets a new object key, so a stale image is never served.
    Trade-off: image bytes pass through the service (fine for ≤5 MB demo images;
    production would use presigned URLs or a CDN).
25. **Product `Version` is both the event version and the EF concurrency token** —
    one number protects concurrent admin edits and lets Search drop stale events.
26. **Redis optional in Catalog** — every Redis error is a cache miss (logged,
    counted in `marketplace.cache.requests{result="error"}`); health shows Degraded.
27. **BuildKit NuGet cache mount uses `sharing=locked`** — parallel image builds
    corrupted a shared cache without it.
