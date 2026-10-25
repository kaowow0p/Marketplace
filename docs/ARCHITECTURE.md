# Architecture

Flash-sale marketplace backend: many buyers compete for a small, limited stock
of products at the same moment. The two hardest requirements are
**no overselling** and **a consistent order outcome** (either the buyer paid
and got the item, or nothing was charged and the stock went back).

## 1. System context

```mermaid
flowchart LR
    client([Client / k6])
    subgraph edge[Edge]
        gw[Gateway<br/>YARP, JWT, rate limiting]
    end
    subgraph services[Services]
        id[Identity]
        cat[Catalog]
        srch[Search]
        cart[Cart]
        inv[Inventory]
        ord[Orders<br/>saga orchestrator]
        pay[Payments<br/>fake gateway]
        notif[Notifications]
    end
    subgraph data[Data & messaging]
        pg[(PostgreSQL<br/>database per service)]
        redis[(Redis)]
        kafka[[Kafka]]
        es[(Elasticsearch)]
        minio[(MinIO)]
    end

    client --> gw
    gw --> id & cat & srch & cart & inv & ord & notif

    ord -- gRPC: GetProducts --> cat
    ord -- gRPC: Reserve/Commit/Release --> inv
    ord -- HTTP + Idempotency-Key --> pay

    id --> pg
    cat --> pg & redis & minio
    inv --> pg & redis
    ord --> pg
    pay --> pg
    notif --> pg
    cart --> redis
    srch --> es

    id -. outbox .-> kafka
    cat -. outbox .-> kafka
    ord -. outbox .-> kafka
    kafka -. inbox .-> srch & notif & cart
```

Observability (not drawn above): every service sends traces, metrics and logs
over OTLP to the **OpenTelemetry Collector**, which forwards traces to
**Jaeger**, metrics to **Prometheus** and logs to **Loki**. **Grafana** reads
Prometheus and Loki.

```mermaid
flowchart LR
    svc[All services<br/>OpenTelemetry SDK + Serilog] -- OTLP gRPC --> col[OTel Collector]
    col -- traces --> jaeger[Jaeger]
    col -- metrics /metrics --> prom[Prometheus]
    col -- logs OTLP --> loki[Loki]
    graf[Grafana] --> prom & loki & jaeger
```

## 2. Services

| Service | Responsibility | Storage | Sync API | Publishes | Consumes |
|---|---|---|---|---|---|
| Gateway | Single entry point, routing, JWT check, rate limiting, correlation id | – | HTTP (YARP) | – | – |
| Identity | Register, login, JWT access + rotating refresh tokens, roles `Customer`/`Admin` | PostgreSQL `identity` | REST | `UserRegistered` | – |
| Catalog | Product CRUD (admin), images in MinIO, read cache in Redis | PostgreSQL `catalog`, Redis, MinIO | REST, gRPC `GetProducts` | `ProductCreated`, `ProductUpdated`, `ProductDeleted` | – |
| Search | Full-text search and filters over products | Elasticsearch | REST | – | `catalog.products` |
| Cart | Per-user cart | Redis | REST | – | `OrderConfirmed` (clears cart) |
| Inventory | Stock levels, reservations with TTL, **no oversell** | PostgreSQL `inventory` (truth) + Redis (fast gate) | REST (admin), gRPC `Reserve/Commit/Release` | – | – |
| Orders | Order lifecycle, saga orchestration | PostgreSQL `orders` | REST | `OrderConfirmed`, `OrderCancelled` | – |
| Payments | Fake payment gateway: random delay, random decline, random transient errors, idempotency keys | PostgreSQL `payments` | REST | – | – |
| Notifications | "Sends" e-mails (log + stored record), user can list them | PostgreSQL `notifications` | REST | – | `identity.users`, `orders.events` |

Why gRPC between Orders and Inventory/Catalog: internal, latency-sensitive,
strongly typed contract (`.proto`). Why HTTP for Payments: it imitates an
external payment provider, and idempotency keys are a natural HTTP header.

## 3. Ports

| Component | Host port | Notes |
|---|---|---|
| Gateway | 8080 | the only port clients need |
| Identity | 5001 | |
| Catalog | 5002 (REST), 5102 (gRPC) | |
| Search | 5003 | |
| Cart | 5004 | |
| Inventory | 5005 (REST), 5105 (gRPC) | |
| Orders | 5006 | |
| Payments | 5007 | |
| Notifications | 5008 | |
| PostgreSQL | 5432 | one server, one database per service |
| Redis | 6379 | |
| Kafka | 9094 (host), 9092 (in network) | KRaft, single broker |
| Elasticsearch | 9200 | |
| MinIO | 9000 (S3), 9001 (console) | |
| OTel Collector | 4317 / 4318 | |
| Prometheus | 9090 | |
| Grafana | 3000 | |
| Loki | 3100 | |
| Jaeger UI | 16686 | |

Inside the Docker network every service listens on `8080` (HTTP/1.1, REST,
health, Swagger) and services with gRPC also on `8081` (HTTP/2 cleartext).

## 4. Event catalog

All events are wrapped in one envelope and serialized as JSON.

```json
{
  "messageId": "0b6c1c4e-...",          // unique, used by the inbox for dedup
  "type": "OrderConfirmed",             // event type name
  "occurredAt": "2026-10-25T12:00:00Z",
  "correlationId": "c1f2...",           // request correlation id
  "traceParent": "00-...-...-01",       // W3C trace context, links traces across Kafka
  "payload": { }
}
```

| Topic | Key | Event | Payload | Producer | Consumers |
|---|---|---|---|---|---|
| `identity.users` | userId | `UserRegistered` | userId, email | Identity | Notifications |
| `catalog.products` | productId | `ProductCreated` | productId, name, description, category, price, imageUrl | Catalog | Search |
| `catalog.products` | productId | `ProductUpdated` | same as created | Catalog | Search |
| `catalog.products` | productId | `ProductDeleted` | productId | Catalog | Search |
| `orders.events` | orderId | `OrderConfirmed` | orderId, userId, items[], totalAmount | Orders | Notifications, Cart |
| `orders.events` | orderId | `OrderCancelled` | orderId, userId, reason | Orders | Notifications |

The message key is the aggregate id, so all events of one product/order go to
the same partition and keep their order.

Delivery guarantee: **at-least-once** (transactional outbox on the producer
side, offsets committed after processing on the consumer side) +
**idempotent consumers** (inbox table / Redis set) = effectively-once processing.

## 5. Transactional outbox and inbox

```mermaid
sequenceDiagram
    participant API as Service API
    participant DB as Service DB
    participant W as OutboxPublisher (background)
    participant K as Kafka
    participant C as Consumer service
    participant CDB as Consumer DB

    API->>DB: BEGIN; business change; INSERT outbox_messages; COMMIT
    loop every 500 ms
        W->>DB: SELECT ... WHERE processed_at IS NULL FOR UPDATE SKIP LOCKED LIMIT 100
        W->>K: produce(topic, key, envelope)
        K-->>W: ack (acks=all)
        W->>DB: UPDATE processed_at = now()
    end
    K->>C: poll message
    C->>CDB: BEGIN; INSERT inbox_messages(message_id, consumer) ON CONFLICT DO NOTHING
    alt already processed
        C->>CDB: ROLLBACK (skip)
    else new message
        C->>CDB: handle; COMMIT
    end
    C->>K: commit offset
```

- The business change and the event are in **one local transaction**, so we
  never publish an event for a change that was rolled back, and never lose an
  event for a committed change.
- If the publisher crashes after producing but before marking the row, the
  message is produced again → duplicates are possible by design and handled by
  the inbox.
- `FOR UPDATE SKIP LOCKED` lets several instances of a service publish in
  parallel without sending the same row twice at the same time.
- Search stores documents with the product id as the document id and keeps
  `version` (`updatedAt` ticks) — an older event never overwrites a newer
  document, so it does not need a separate inbox table. Cart has no SQL
  database; it keeps processed message ids in Redis (`SET NX` with TTL).

## 6. Inventory: no overselling

Two layers:

1. **Redis gate** — key `stock:{productId}` holds the available quantity.
   A Lua script checks and decrements all items of the order atomically
   (Redis executes a script as one operation). 900 out of 1000 buyers of a
   100-item product are rejected here in microseconds, without touching
   PostgreSQL.
2. **PostgreSQL source of truth** — for requests that passed the gate, one
   transaction runs a conditional update per item:

   ```sql
   UPDATE stock_items
      SET reserved = reserved + @qty, version = version + 1
    WHERE product_id = @productId
      AND total - reserved - sold >= @qty;   -- 0 rows => not enough stock
   ```

   and inserts the reservation. The `WHERE` clause makes overselling
   impossible even if Redis is wrong or unavailable: the row lock serializes
   concurrent updates of the same product.

```mermaid
sequenceDiagram
    participant O as Orders
    participant I as Inventory
    participant R as Redis
    participant P as PostgreSQL
    O->>I: Reserve(orderId, items)
    I->>P: reservation for orderId exists? (idempotency)
    alt exists
        I-->>O: same result as before
    end
    I->>R: EVAL reserve.lua (check & DECRBY all items)
    alt not enough in Redis
        I-->>O: OUT_OF_STOCK
    else Redis down
        Note over I: degrade: skip gate, go to PostgreSQL directly
    end
    I->>P: BEGIN; conditional UPDATE per item; INSERT reservation (expires_at = now + TTL); COMMIT
    alt PostgreSQL says not enough
        I->>R: INCRBY back (undo gate)
        I-->>O: OUT_OF_STOCK
    else ok
        I-->>O: RESERVED (expiresAt)
    end
```

Reservation states: `Pending → Committed` (paid) or
`Pending → Released` (cancelled) or `Pending → Expired` (TTL, default 10 min).
A background worker expires reservations and returns stock to both PostgreSQL
and Redis. On startup and every minute Redis is re-synced from PostgreSQL
(`available = total - reserved - sold`), so drift caused by crashes heals
itself.

## 7. Orders saga (orchestration)

Orders is the orchestrator: it decides the next step and stores saga state in
its own database after every step, so it can resume after a crash.

### 7.1 Order state machine

```mermaid
stateDiagram-v2
    [*] --> Pending: POST /orders
    Pending --> Rejected: reserve failed (out of stock / inventory unavailable)
    Pending --> Reserved: reserve ok
    Reserved --> Paid: payment succeeded
    Reserved --> Cancelling: payment declined / payment timeout
    Paid --> Confirmed: commit reservation ok
    Paid --> Cancelling: commit impossible (reservation expired and stock gone)
    Cancelling --> Cancelled: refund (if paid) + release reservation
    Confirmed --> [*]
    Cancelled --> [*]
    Rejected --> [*]
```

`Cancelling` is persisted: if the service crashes during compensation, the
saga processor finishes it after restart. All compensation calls are
idempotent (`Release` of an unknown/already released reservation is a no-op,
`Refund` of an unknown/already refunded payment is a no-op).

### 7.2 Happy path

```mermaid
sequenceDiagram
    actor U as Buyer
    participant O as Orders
    participant C as Catalog
    participant I as Inventory
    participant P as Payments
    participant K as Kafka

    U->>O: POST /api/orders (items, Idempotency-Key)
    O->>C: gRPC GetProducts(ids) → current prices
    O->>O: INSERT order (Pending)
    O->>I: gRPC Reserve(orderId, items)
    I-->>O: RESERVED
    O->>O: UPDATE order → Reserved
    O-->>U: 202 Accepted {orderId, status: Reserved}
    Note over O: SagaProcessor (background) picks Reserved orders
    O->>P: POST /api/payments (Idempotency-Key = orderId)
    P-->>O: 200 Succeeded
    O->>O: UPDATE order → Paid
    O->>I: gRPC Commit(orderId)
    I-->>O: COMMITTED
    O->>O: BEGIN; UPDATE → Confirmed; INSERT outbox OrderConfirmed; COMMIT
    O--)K: OrderConfirmed (via outbox)
    U->>O: GET /api/orders/{id} → Confirmed
```

Reserve is done synchronously inside `POST /orders` on purpose: in a flash
sale the buyer must learn "sold out" immediately (409), and losers never
create work for payment.

### 7.3 Failure paths

| # | Failure | Detection | Action | Final state |
|---|---|---|---|---|
| F1 | Not enough stock | Reserve returns `OUT_OF_STOCK` | nothing to compensate | `Rejected`, HTTP 409 |
| F2 | Product does not exist / inactive | Catalog returns unknown id | – | HTTP 400, no order |
| F3 | Inventory down / timeout on Reserve | Polly timeout, retries exhausted or circuit open | best-effort `Release(orderId)` (a reserve may have succeeded but the reply was lost); TTL expiry is the safety net | `Rejected` (reason `InventoryUnavailable`), HTTP 503 |
| F4 | Orders crashes right after Reserve | order stays `Pending` | SagaProcessor finds `Pending` orders older than 30 s → `Release` → `Rejected`. Reservation TTL frees stock even if Orders never comes back | `Rejected` |
| F5 | Payment declined (business failure) | Payments returns `Declined` | `Release(orderId)` | `Cancelled` (reason `PaymentDeclined`), `OrderCancelled` event |
| F6 | Payments transient error (5xx / timeout) | Polly retries with the **same idempotency key** (no double charge) | if still failing: saga retries on next tick with backoff; after the payment deadline (5 min) → `Refund(orderId)` (no-op if never charged) + `Release` | `Cancelled` (reason `PaymentTimeout`) |
| F7 | Payment succeeded but response lost | retry with same key returns the stored result | – | continues happy path |
| F8 | Inventory down on Commit | retries; saga keeps state `Paid` and retries on next ticks (forward recovery — money is already taken, we prefer to finish the order) | – | `Confirmed` when Inventory is back |
| F9 | Reservation expired before Commit | Commit returns `EXPIRED`; Inventory first tries to re-acquire the stock with the same conditional update | if stock is gone → `Refund` + `Cancelled` (reason `ReservationExpired`) | `Confirmed` or `Cancelled` |
| F10 | Kafka down | outbox rows stay unprocessed | publisher retries with backoff; nothing lost, events are delivered when Kafka is back | order state is not affected |
| F11 | Duplicate `POST /orders` (client retry) | unique `(user_id, idempotency_key)` | return the existing order | – |
| F12 | Orders crashes during compensation | state `Cancelling` persisted | SagaProcessor repeats idempotent `Refund` + `Release` | `Cancelled` |

```mermaid
sequenceDiagram
    participant O as Orders
    participant I as Inventory
    participant P as Payments
    participant K as Kafka
    Note over O: F5 — payment declined
    O->>P: POST /api/payments (key = orderId)
    P-->>O: 402 Declined
    O->>O: UPDATE → Cancelling
    O->>I: Release(orderId)
    I-->>O: RELEASED (or NOT_FOUND — both fine)
    O->>O: BEGIN; UPDATE → Cancelled; INSERT outbox OrderCancelled; COMMIT
    O--)K: OrderCancelled
```

```mermaid
sequenceDiagram
    participant O as Orders
    participant I as Inventory
    participant P as Payments
    Note over O: F9 — commit after reservation expired
    O->>I: Commit(orderId)
    I->>I: reservation Expired → try conditional UPDATE again
    alt stock still available
        I-->>O: COMMITTED
        O->>O: Confirmed
    else sold out meanwhile
        I-->>O: FAILED
        O->>O: UPDATE → Cancelling
        O->>P: POST /api/payments/{key}/refund
        O->>O: Cancelled (ReservationExpired)
    end
```

## 8. Database schemas

One PostgreSQL server, separate database and user-visible schema per service.
No service reads another service's database.

### identity
```
users          (id uuid PK, email text UNIQUE, password_hash text, role text, created_at timestamptz)
refresh_tokens (id uuid PK, user_id uuid FK, token_hash text UNIQUE, family_id uuid,
                expires_at timestamptz, created_at timestamptz, revoked_at timestamptz NULL,
                replaced_by_id uuid NULL)
outbox_messages
```

### catalog
```
products (id uuid PK, name text, description text, category text, price numeric(12,2),
          image_object_key text NULL, is_active bool, created_at, updated_at, version int)
outbox_messages
```

### inventory
```
stock_items  (product_id uuid PK, total int, reserved int, sold int, version int,
              CHECK (reserved >= 0 AND sold >= 0 AND reserved + sold <= total))
reservations (order_id uuid PK, status text, expires_at timestamptz, created_at, updated_at)
reservation_items (order_id uuid FK, product_id uuid, quantity int, PK(order_id, product_id))
```
The `CHECK` constraint is a second, database-level guarantee against oversell.

### orders
```
orders      (id uuid PK, user_id uuid, status text, total_amount numeric(12,2),
             idempotency_key text NULL, failure_reason text NULL,
             attempts int, next_attempt_at timestamptz, payment_deadline timestamptz,
             created_at, updated_at, row_version xmin,
             UNIQUE (user_id, idempotency_key))
order_items (order_id uuid FK, product_id uuid, product_name text, unit_price numeric(12,2),
             quantity int, PK(order_id, product_id))
outbox_messages
```
The saga state lives in the `orders` row itself (status + attempts +
next_attempt_at) — one aggregate, no separate saga table needed.

### payments
```
payments (id uuid PK, idempotency_key text UNIQUE, order_id uuid, amount numeric(12,2),
          status text /* Succeeded | Declined | Refunded */, created_at, refunded_at NULL)
```

### notifications
```
notifications  (id uuid PK, user_id uuid, channel text, subject text, body text, created_at)
inbox_messages
```

### Shared outbox / inbox tables
```
outbox_messages (id uuid PK, type text, topic text, message_key text, payload jsonb,
                 occurred_at timestamptz, processed_at timestamptz NULL, attempts int, last_error text NULL)
                 INDEX ON (occurred_at) WHERE processed_at IS NULL
inbox_messages  (message_id uuid, consumer text, processed_at timestamptz, PK(message_id, consumer))
```

### Redis keys
| Key | Owner | Type | Meaning |
|---|---|---|---|
| `stock:{productId}` | Inventory | string (int) | available quantity gate |
| `catalog:product:{id}` | Catalog | string (JSON), TTL 5 min | cache-aside product |
| `cart:{userId}` | Cart | hash productId → JSON item, TTL 7 days | cart |
| `cart:inbox:{messageId}` | Cart | string, TTL 7 days | processed message marker |

## 9. Cross-cutting concerns

- **Auth**: Identity issues JWT (HS256, 15 min) + refresh token (opaque, 7 days,
  stored as SHA-256 hash, rotated on every use, reuse of an old token revokes
  the whole family). Gateway validates JWT; services validate it again
  (defense in depth) and authorize by role.
- **Correlation id**: Gateway accepts or creates `X-Correlation-Id`; every
  service puts it into the log scope and forwards it on outgoing HTTP/gRPC
  calls and into event envelopes.
- **Health checks**: `/health/live` (process is up, no dependencies) and
  `/health/ready` (database, Redis, Kafka, etc. reachable).
- **Resilience**: Polly pipelines (timeout → retry with exponential backoff
  and jitter → circuit breaker) on every outgoing call. Behaviour with Redis /
  Kafka / Payments down is documented in `docs/RESILIENCE.md`.
- **Migrations**: EF Core migrations are applied on startup in Development
  (`Database:MigrateOnStartup=true`), seed data by `scripts/seed.ps1` /
  `scripts/seed.sh` via public APIs.

## 10. Repository structure

```
Marketplace/
├─ Marketplace.slnx
├─ Directory.Build.props / Directory.Packages.props   # shared settings, central package versions
├─ docker-compose.yml                                 # one-command start
├─ building-blocks/
│  ├─ Marketplace.BuildingBlocks/     # observability, health, auth, Kafka, outbox/inbox, correlation id
│  └─ Marketplace.Contracts/          # integration events + .proto files
├─ services/
│  ├─ identity/      Identity.Api/ Identity.Tests/ Dockerfile
│  ├─ catalog/       Catalog.Api/ Catalog.Tests/ Dockerfile
│  ├─ search/        ...
│  ├─ cart/
│  ├─ inventory/
│  ├─ orders/
│  ├─ payments/
│  ├─ notifications/
│  └─ gateway/
├─ deploy/
│  ├─ observability/  # otel-collector, prometheus, loki, grafana provisioning + dashboards
│  └─ k8s/            # Kubernetes manifests
├─ load/              # k6 scripts
├─ scripts/           # seed, chaos helpers
└─ docs/              # ARCHITECTURE, STATUS, INTERVIEW, LOADTEST, RESILIENCE
```
