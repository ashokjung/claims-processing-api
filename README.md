# Claims Processing API

A reference implementation of a banking claims and disputes platform on .NET 10: intake, validation, evidence,
investigation, adjudication, dispute, settlement, recovery and audit.

It is a solid starting point, not a finished banking product. It does not make an organisation compliant with any
regulation, the business thresholds are examples, and **the payment gateway is simulated**. The API refuses to
start in the Production environment until that is replaced ([details](docs/review.md)).

## Quick start

You need Docker, the .NET 10 SDK, and a Bash shell with `openssl`, `curl` and `python3` (on Windows, use WSL).

```bash
scripts/init-dev.sh                  # creates .env with random local secrets
docker compose up -d --build         # PostgreSQL, RabbitMQ, Redis, migrations, API
scripts/smoke-test.sh                # walks one claim from registration to settlement
dotnet test ClaimsProcessing.slnx    # unit and integration tests (Testcontainers needs Docker)
```

With `make`, the same steps are `make up`, `make smoke` and `make test`. Run `make` to list every command.

| What | Where |
|---|---|
| API | http://localhost:8080 |
| OpenAPI document | http://localhost:8080/openapi/v1.json |
| RabbitMQ console | http://localhost:15672 (user `claims`, password in `.env`) |
| Sample requests | [requests/claims.http](requests/claims.http) |

## Documentation

| Document | Read it to |
|---|---|
| [Build guide](docs/build-guide.md) | build this solution yourself, step by step |
| [Requirements and domain](docs/requirements.md) | see the rules, states, SLAs and exceptions |
| [Architecture](docs/architecture.md) | understand the structure and the decisions behind it |
| [API](docs/api.md) | call the endpoints, retry safely, handle errors |
| [Data and messaging](docs/data-and-messaging.md) | work on persistence, the outbox and consumers |
| [Security](docs/security.md) | see roles, resource access and personal data protection |
| [Testing](docs/testing.md) | run and extend the tests, and understand the coverage gate |
| [CI](docs/ci.md) | set up the pipeline and publish images |
| [Operations](docs/operations.md) | deploy, roll back, restore and respond to alerts |
| [Engineering review](docs/review.md) | see the known gaps, ranked, before you rely on this |

## Layout

```
src/Claims.Domain            Aggregate, value objects, rules, domain events. No dependencies.
src/Claims.Application       Use cases, access scope, ports, message contracts.
src/Claims.Infrastructure    EF Core, outbox, RabbitMQ, Redis, encryption, background jobs.
src/Claims.API               Endpoints, contracts, validation, authentication, observability.
tests/Claims.UnitTests       Domain and application rules. Runs in under a second.
tests/Claims.IntegrationTests  The real API against PostgreSQL, RabbitMQ and Redis.
deploy/                      Helm chart, Prometheus alerts, Grafana dashboard.
```
