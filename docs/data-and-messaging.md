# Data and messaging

## Tables (schema `claims`)

| Table | Holds | Notable constraint |
|---|---|---|
| `claims` | Aggregate root | One open claim per transaction (partial unique index), amount checks |
| `claimants` | Encrypted personal data | Separate table, so database grants can restrict it |
| `evidence` | File metadata | Same file once per claim |
| `investigations`, `decisions` | One row per round, one decision per person per round | Unique indexes |
| `settlements` | Payment attempts | One that has not failed per claim |
| `recoveries` | Recovered money | – |
| `claim_history`, `access_audit` | Audit trail | Triggers reject UPDATE, DELETE and TRUNCATE |
| `outbox_messages`, `inbox_messages`, `idempotency_records` | Delivery guarantees | Cleaned up by `RetentionJob` |

The database repeats the most important rules, so a bug or a manual script cannot break them unnoticed. A side
effect of the history trigger is that claims cannot be deleted.

## When to use what

| Tool | Use it when | Example |
|---|---|---|
| Tracking query | You will change and save the aggregate | `ClaimRepository` |
| `AsNoTracking` | You only read entities. It saves memory and change detection | `ClaimQueries` |
| Projection with `Select` | You need some columns. EF never tracks a projection to a read model | `SearchAsync` |
| `AsSplitQuery` | You load several collections and one join would multiply rows | `ClaimRepository.LoadAsync` |
| Plain `SaveChanges` | One save is the whole unit. It is already a transaction | Every use case |
| Explicit transaction | Several statements must commit together | `IdempotencyStore`, `OutboxPublisher` |
| Concurrency token | Two people may edit the same thing, which is rare, and nobody should wait | `Claim.Revision` |
| Row lock | Workers compete for rows, which is normal | `FOR UPDATE SKIP LOCKED` in the outbox |

EF's automatic connection retry is off. It cannot replay the idempotency transaction, and clients already retry
safely with the same key.

## Change the schema

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/Claims.Infrastructure --output-dir Persistence/Migrations
scripts/run-api.sh --migrate
```

A test fails if the model and the migrations differ. During a rolling update old and new pods run together, so make
breaking changes in two releases: first add the new column and write both, later remove the old one.

## Messages

Exchange `claims.events` (topic). The routing key is the event name with its version, for example
`claims.claim-approved.v1`.

```json
{
  "id": "0197...", "type": "claims.claim-approved.v1", "envelopeVersion": 1,
  "occurredAt": "2026-03-16T09:00:00+00:00", "correlationId": "abc12345",
  "data": { "claimId": "0197...", "approvedAmount": 250.00, "currency": "GBP" }
}
```

**Contract rules.** Within a version, only add optional fields. For a breaking change, publish `V2` next to `V1`
until every consumer has moved. Never add personal data. `IntegrationEventTests` fails if a published field changes.

## Delivery

```mermaid
sequenceDiagram
    participant API
    participant DB as PostgreSQL
    participant W as Worker
    participant MQ as RabbitMQ
    participant Pay as Payment gateway
    API->>DB: claim + history + outbox (one transaction)
    W->>DB: lock unpublished rows (SKIP LOCKED)
    W->>MQ: publish and wait for the confirm
    W->>DB: mark as published
    MQ->>W: settlement-requested
    W->>DB: already in the inbox?
    W->>Pay: pay (key = settlement id)
    W->>DB: claim + inbox + outbox (one transaction)
    W->>MQ: ack
```

Delivery is **at least once**, so every consumer must ignore repeats by message `id`. The order of events is **not
guaranteed** when several workers publish or a message is retried. Compare `occurredAt`, or read the claim.

| Failure | What happens |
|---|---|
| Broker unreachable | Rows stay in the outbox, commands continue |
| Broker rejects a message | Retried after 1 s, 2 s, 4 s and so on, up to 5 minutes. Never dropped |
| Consumer throws | Retry queues of 5 s, 30 s and 5 min, then `claims.settlement.dlq` |
| Message can never succeed | Straight to `claims.settlement.dlq` |
| Settlement still open after 15 minutes | `SettlementReconciliationJob` sends a new request |

## Add a consumer

1. Declare its queue in `Topology` with a dead-letter route, and bind it to the routing keys it needs.
2. Write a handler like `SettlementMessageHandler`, with its own consumer name for the inbox.
3. Add tests for a duplicate, a poison message and a temporary failure.
