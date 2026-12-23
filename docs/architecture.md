# Architecture

```mermaid
flowchart LR
    client[Client] -->|HTTPS + JWT| api[API pods]
    api --> pg[(PostgreSQL)]
    api --> redis[(Redis: rate limits)]
    worker[Worker pods] --> pg
    worker -->|publish outbox| mq[[RabbitMQ]]
    mq -->|settlement-requested| worker
    worker --> pay[Payment gateway]
    mq --> others[Other services]
```

The API and the worker are the same image with a different setting (`Workers__Enabled`).

## Dependencies

```
Claims.API ──► Claims.Infrastructure ──► Claims.Application ──► Claims.Domain
```

`ArchitectureTests` enforces the last two arrows: Domain references only the base class library, and Application
references no framework.

| Module | Owns | Does not contain |
|---|---|---|
| Domain | Rules, state, events | Persistence attributes, HTTP, clocks |
| Application | Use cases, access scope, ports, message contracts | EF Core, ASP.NET Core |
| Infrastructure | Adapters for every port, background jobs | Business decisions |
| API | HTTP contracts, validation of shape, policies, composition root | Queries, business rules |

**Mapping** is explicit code (`ToCommand`, `From`). A renamed property is a compile error, not a silent null.
**Configuration** comes from `appsettings.json` and environment variables, and settings that affect safety are
checked at startup.

## Decisions

### ADR 1: one aggregate, one repository, no generic repository
The rules span decisions, settlements and recoveries, so they share a transaction. `IClaimRepository` exists because
every load must be complete and must apply the access scope. EF Core is already a unit of work, so there is no wrapper
around it. *Cost:* loading a claim reads eight tables. A claim is small, so this is acceptable.

### ADR 2: separate reads, but no CQRS framework
Commands load the aggregate. Queries project straight from the same tables into read models. There is no second store,
no mediator and no command bus, because nothing here needs them. *Cost:* cross-cutting behaviour lives in endpoint
filters instead of pipeline behaviours.

### ADR 3: minimal APIs with URL versioning
Route groups give `/api/v1`. A breaking change gets a `V2` contracts folder and a second group. No versioning package
is needed for one version.

### ADR 4: `Revision` instead of PostgreSQL's `xmin` as the concurrency token
`xmin` changes only when the claim's own row changes. Adding evidence touches only a child table, so two writers could
both succeed. The domain increases `Revision` on every change, which also gives a readable ETag.

### ADR 5: idempotency record in the same transaction as the command
The key, the change and the stored response commit together. There is no "in progress" state to clean up, and a failed
command frees its key. *Cost:* a duplicate request waits for the first to finish.

### ADR 6: transactional outbox and inbox instead of a messaging framework
About 500 lines make delivery guarantees visible and testable. *Cost:* you own that code. If the number of consumers
grows, consider a framework.

### ADR 7: settlement is asynchronous, everything else is synchronous
Only settlement depends on a slow, fallible outside system. The other steps change one claim and answer immediately.

### ADR 8: column encryption in the application
Database disk encryption does not protect against a leaked dump or a curious query. AES-GCM with key ids does, and it
allows rotation. *Cost:* encrypted columns cannot be searched, so search uses the customer id.

### ADR 9: rate limits in Redis
The built-in ASP.NET Core limiter counts per process, so the real limit would grow with every new pod.
