# Testing

```bash
dotnet test tests/Claims.UnitTests           # under a second, no Docker
dotnet test tests/Claims.IntegrationTests    # starts PostgreSQL, RabbitMQ and Redis with Testcontainers
dotnet test ClaimsProcessing.slnx            # both
```

| Suite | Covers |
|---|---|
| `ClaimLifecycleTests`, `ClaimRuleTests` | Every action in every status, every business rule and its boundaries |
| `UseCaseTests` | Use cases with Moq |
| `ClaimScopeTests` | Who sees which claim |
| `IntegrationEventTests` | Published contracts, no personal data |
| `ArchitectureTests` | Dependency direction |
| `ApiTests` | HTTP behaviour, idempotency, paging, errors |
| `AuthorizationTests`, `OidcTests` | 15 endpoints × 6 roles, branch isolation, forged tokens, OIDC discovery |
| `PersistenceTests` | Concurrency, migrations up and down, encryption, append-only audit |
| `MessagingTests`, `WorkflowTests` | Outbox, duplicates, retries, dead letters, crash after payment, end to end |
| `PlatformTests` | Health, metrics, OpenAPI, rate limits, refusal to start when unsafe |

## Without Docker

Point the tests at servers that already run. They create a database of their own.

```bash
export CLAIMS_TEST_POSTGRES="Host=localhost;Username=postgres;Password=...;Database=postgres"
export CLAIMS_TEST_RABBITMQ="amqp://guest:guest@localhost:5672/"
export CLAIMS_TEST_REDIS="localhost:6379"
```

## Coverage

CI requires 80% line coverage over the whole solution. The platform's gate **adds up** the reports of all test
projects. It does not merge them, so a line covered by one project and missed by the other would count as half
covered. That is why each project has a `coverage.runsettings` that measures different assemblies:

| Test project | Measures |
|---|---|
| `Claims.UnitTests` | Domain, Application |
| `Claims.IntegrationTests` | API, Infrastructure (without migrations) |

If you add a test project or an assembly, keep each assembly in exactly one file.

## Conventions

- Test names are sentences that state the rule.
- No test depends on another. Each creates its own claim with a random transaction reference.
- Time is injected. Tests move the clock instead of sleeping. Only the workflow tests poll, with a 30 second limit.
- In a new integration test, leave the workers off and call the job directly, unless the workers are what you test.
