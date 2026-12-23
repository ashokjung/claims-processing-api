# Build guide

How to build this solution from an empty folder, in the order that keeps every step testable. Each step ends with
a checkpoint. Do not move on until it passes. The finished code for each step is in this repository, so you can
type it yourself and compare, or copy it and study it.

| Step | You build | Prompt |
|---|---|---|
| 0 | Tools and repository | – |
| 1 | Domain model | 1 |
| 2 | Solution structure and use cases | 2 |
| 3 | Persistence | 4 |
| 4 | API | 3 |
| 5 | Security | 6 |
| 6 | Messaging and workflow | 5 |
| 7 | Integration tests and coverage | 7 |
| 8 | Containers and local stack | 8 |
| 9 | CI and images | 8 |
| 10 | Kubernetes and observability | 8 |
| 11 | Review | 9 |

Persistence comes before the API because the idempotency and concurrency behaviour of the endpoints depends on it.

## Step 0: tools and repository

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), Docker Desktop (or Docker Engine) and
Git. On Windows, run the scripts in WSL.

```bash
dotnet --version        # 10.0.x
docker info             # must reach a running daemon
```

**If you use the finished code:** unzip it and publish it as a new GitHub repository.

```bash
cd claims-processing-api
git init -b main && git add . && git commit -m "Claims processing API"
```

**If you build it yourself:** create the skeleton.

```bash
mkdir claims-processing-api && cd claims-processing-api && git init -b main
dotnet new globaljson --sdk-version 10.0.100 --roll-forward latestFeature
dotnet new sln -n ClaimsProcessing                      # creates ClaimsProcessing.slnx
for p in Domain Application Infrastructure; do dotnet new classlib -o src/Claims.$p; done
dotnet new webapi -o src/Claims.API
dotnet new xunit -o tests/Claims.UnitTests
dotnet new xunit -o tests/Claims.IntegrationTests
dotnet sln add src/*/*.csproj tests/*/*.csproj
dotnet add src/Claims.Application reference src/Claims.Domain
dotnet add src/Claims.Infrastructure reference src/Claims.Application
dotnet add src/Claims.API reference src/Claims.Application src/Claims.Infrastructure
dotnet add tests/Claims.UnitTests reference src/Claims.Application
dotnet add tests/Claims.IntegrationTests reference src/Claims.API
```

Then copy `Directory.Build.props`, `Directory.Packages.props` and `.editorconfig` from this repository. They set
the shared compiler options, the package versions and the code style that CI checks. Remove the versions from the
generated project files, because `Directory.Packages.props` now owns them.

**Checkpoint:** `dotnet build ClaimsProcessing.slnx` succeeds.

## Step 1: domain model

Start with the rules, on paper: states, who may do what, and what must never happen. The result is
[requirements.md](requirements.md). Then write `Claims.Domain` in this order:

1. `DomainExceptions.cs`: errors with stable codes.
2. `ValueObjects.cs`: `Money`, `Claimant`, `DisputedTransaction`. Each one refuses to exist in an invalid state.
3. `Policies.cs`: thresholds and SLA targets in one place.
4. `Entities.cs` and `DomainEvents.cs`.
5. `Claim.cs`: the aggregate. Every public method checks the status, checks the rules, changes state, adds a
   history line, increases `Revision` and raises an event.

Write the tests as you go. The most useful one is in `ClaimLifecycleTests`: it runs all 10 actions in all 10
statuses, so no combination is left undefined.

**Checkpoint:** `dotnet test tests/Claims.UnitTests`. The domain project has no package references.

## Step 2: use cases

In `Claims.Application`, add the ports (`IClaimRepository`, `IClaimQueries`, `IPaymentGateway`), the use cases and
`ClaimScope`, the one expression that decides who can see which claim. There is no mediator library: use cases are
plain classes that endpoints call directly.

Test them with Moq. `UseCaseTests` checks what matters at this level: the caller's scope is used, a stale revision
changes nothing, and a finished settlement is never paid again.

**Checkpoint:** unit tests pass, and `ArchitectureTests` proves that neither layer references EF Core or ASP.NET Core.

## Step 3: persistence

1. Write `ClaimsDbContext` and `ClaimConfiguration`. Map child rows with `OwnsMany`, call `ValueGeneratedNever()`
   on their ids, and mark `Revision` as the concurrency token.
2. Write `AesGcmPiiProtector` and attach it to the personal data columns with a value converter.
3. Write `ClaimsDbContextFactory`, so that `dotnet ef` works without starting the API.
4. Create the migrations.

```bash
dotnet tool restore
dotnet ef migrations add InitialCreate --project src/Claims.Infrastructure --output-dir Persistence/Migrations
dotnet ef migrations add AddIntegrityGuards --project src/Claims.Infrastructure --output-dir Persistence/Migrations
```

The second migration is empty when generated. Fill it with the raw SQL that EF Core cannot express: the partial
unique index that allows one open claim per transaction, and the triggers that make the audit tables append-only.
In the finished code both migrations already exist, so skip this command.

5. Write `ClaimRepository`, `ClaimQueries` and `IdempotencyStore`. [data-and-messaging.md](data-and-messaging.md)
   explains the choices.

**Checkpoint:** start a database and apply the migrations.

```bash
scripts/init-dev.sh
docker compose up -d postgres rabbitmq redis
scripts/run-api.sh --migrate
```

## Step 4: API

1. `Contracts/V1`: requests, responses and FluentValidation validators. Validators check shape. Business rules stay
   in the domain.
2. `Middleware`: correlation id, exception handler (problem details), rate limit.
3. `Endpoints/EndpointFilters.cs`: validation and idempotency.
4. `Endpoints/ClaimEndpoints.cs`: 15 endpoints in one version group.
5. `OpenApi`: security scheme, command headers and examples.

**Checkpoint:** `scripts/run-api.sh`, then in a second terminal:

```bash
TOKEN=$(scripts/dev-token.sh processor-1 CLAIMS_PROCESSOR)
curl -s http://localhost:8080/api/v1/claims -H "Authorization: Bearer $TOKEN"
# {"items":[],"page":1,"pageSize":20,"totalItems":0,"totalPages":0}
```

(The API will not start without the security code of the next step, so write both before you run it.)

## Step 5: security

1. `Security/AuthenticationSetup.cs`: OIDC in shared environments, a random local key in Development only, and a
   startup failure when neither is safe.
2. One policy per kind of action, attached to the endpoints.
3. `ClaimScope` applied in every query and load.
4. The audited `/claimant` endpoint for unmasked data.

`AuthorizationTests` runs all 15 endpoints with 6 roles, and proves that a claim in another branch looks exactly
like a claim that does not exist.

**Checkpoint:** a call without a token returns 401, and `scripts/dev-token.sh auditor-1 AUDITOR` can read but not write.

## Step 6: messaging and workflow

1. `IntegrationEvents.cs`: versioned contracts without personal data.
2. Override `SaveChangesAsync` to write domain events to the outbox in the same transaction.
3. `RabbitMq.cs`: connection and topology. `OutboxPublisher.cs`: publisher confirms and `SKIP LOCKED`.
4. `SettlementMessageHandler.cs`: inbox check, use case, commit. `SettlementConsumer.cs`: acknowledgements, delayed
   retries and the dead-letter queue.
5. `Jobs.cs`: SLA escalation, settlement reconciliation and retention.

**Checkpoint:** with the API running, `scripts/smoke-test.sh` ends with `Claim ... is Settled`.

## Step 7: integration tests and coverage

`InfrastructureFixture` starts PostgreSQL, RabbitMQ and Redis once with Testcontainers. Most tests switch the
background workers off and run the jobs directly, so they do not depend on timing. `WorkflowTests` switches them on
and tests the whole loop.

```bash
dotnet test ClaimsProcessing.slnx --collect "XPlat Code Coverage"
dotnet format ClaimsProcessing.slnx --verify-no-changes
```

**Checkpoint:** all tests pass and line coverage is above 80% ([testing.md](testing.md)).

## Step 8: containers

The `Dockerfile` restores packages in their own layer and runs on a chiseled image: no shell, no package manager,
non-root user. The same image runs the API, the worker and the migration job.

```bash
docker compose up -d --build
scripts/smoke-test.sh
docker compose --profile observability up -d prometheus     # optional, http://localhost:9091
```

**Checkpoint:** the smoke test passes against the container.

## Step 9: CI and images

`.github/workflows/ci.yml` calls two reusable workflows of
[github-actions-platform](https://github.com/ashokjung/github-actions-platform). [ci.md](ci.md) has the details.

1. Create the GitHub repository `claims-processing-api`.
2. Create a Docker Hub access token with **Read & Write** permission.
3. In the GitHub repository, open Settings → Secrets and variables → Actions, and add `DOCKERHUB_USERNAME` and
   `DOCKERHUB_TOKEN`.
4. Push, and watch the Actions tab.

```bash
git remote add origin https://github.com/<your-user>/claims-processing-api.git
git push -u origin main
```

**Checkpoint:** the run is green, and `docker.io/<your Docker Hub user>/claims-processing-api` has the tags `main`,
`latest` and `sha-<commit>`.

## Step 10: Kubernetes and observability

Follow [operations.md](operations.md): create the namespace and the Secret, then run the **Deploy** workflow with the
digest from the CI summary. Import `deploy/observability/grafana-dashboard.json` into Grafana and load `alerts.yml`
into Prometheus.

**Checkpoint:** `kubectl get pods -n claims-dev` shows the api and worker pods ready.

## Step 11: review

Read [review.md](review.md) and decide which findings matter for your use. The simulated payment gateway is the one
that must be closed first.
