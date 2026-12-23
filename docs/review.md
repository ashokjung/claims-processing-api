# Engineering review

A critical review of the finished code. "Test" says how to prove the fix and keep it fixed.

## Open findings

| # | Severity | Finding |
|---|---|---|
| 1 | Critical for production | The payment gateway is simulated |
| 2 | High | The audit triggers protect only against users who do not own the tables |
| 3 | High | Evidence metadata is trusted without checking the file |
| 4 | Medium | Search uses offset paging and an exact count |
| 5 | Medium | Behind an ingress, anonymous callers share one rate limit |
| 6 | Medium | Free text can contain unencrypted personal data |
| 7 | Medium | Performance is not measured |
| 8 | Low | Role changes take effect only when the token expires |
| 9 | Low | Event order is not guaranteed |
| 10 | Low | Base images are pinned by tag, not by digest |

**1. Simulated payments.** *Evidence:* `SimulatedPaymentGateway`. *Impact:* claims become Settled and no money moves.
*Fix:* write an adapter for your payment system that sends the settlement id as its idempotency key and separates
declines from faults. The startup guard in `AddPayments` blocks Production until then. *Test:* a contract test against
the bank's sandbox that sends the same settlement id twice and expects one payment.

**2. Audit integrity.** *Evidence:* with one database user, the API owns the tables and could drop the triggers.
*Impact:* an attacker with the API's credentials could rewrite history. *Fix:* use separate migration and runtime users
([operations.md](operations.md)), and copy the history to write-once storage. *Test:* connect as the runtime user and
assert that `ALTER TABLE ... DISABLE TRIGGER` fails.

**3. Unverified evidence.** *Evidence:* `AttachEvidence` stores the hash, size and key that the client sends.
*Impact:* a decision could rest on a file that is missing, changed or infected. *Fix:* issue pre-signed upload URLs, and
confirm the evidence only after a scanner has read the object and computed its hash. *Test:* attach a key that does not
exist, then assert that `validate` fails.

**4. Paging.** *Evidence:* `ClaimQueries.SearchAsync` uses `Skip`, `Take` and `CountAsync`. *Impact:* late pages and
unfiltered counts get slower as the table grows. *Fix:* add keyset paging on `(created_at, id)` and make the total
optional. *Test:* load a million rows and assert a time budget for a deep page.

**5. Client address.** *Evidence:* `RateLimitMiddleware` uses `RemoteIpAddress`, which is the ingress. Signed-in users
are counted individually, so they are not affected. *Impact:* one anonymous attacker can use up the limit for other
anonymous callers, who would only get a 401 anyway. *Fix:* enable forwarded headers for your known proxies only.
*Test:* send `X-Forwarded-For` from an untrusted address and assert that it is ignored.

**6. Free text.** *Evidence:* `description`, `findings`, `reason` and `note` are plain columns, and auditors can read
them. *Impact:* users will paste personal data there. *Fix:* encrypt them like the claimant columns, or detect account
numbers on input. *Test:* extend `Personal_data_is_encrypted_in_the_database`.

**7. Performance.** *Evidence:* there is no load test. The indexes follow the queries, but the plans were not checked on
a large data set. *Fix:* add a k6 or NBomber scenario and record a baseline. *Test:* run it nightly against a fixed
budget.

**8. Token lifetime.** *Impact:* a person who leaves keeps access for the rest of the token's life. *Fix:* use access
tokens of 5 to 15 minutes. *Test:* a configuration check at the identity provider.

**9. Event order.** *Impact:* a consumer that applies events blindly could end with an old status. *Fix:* add the claim's
`revision` to the contracts as an optional field. *Test:* deliver two events in reverse and assert that the newer wins.

**10. Base images.** *Impact:* two builds of one commit can differ. *Fix:* pin digests and let Dependabot update them.

## Checked and found sound

| Area | Evidence |
|---|---|
| Domain leakage | `ArchitectureTests`. EF configuration is outside the domain |
| CQRS | Reads are projections on the same store. No bus, no second model to keep in sync |
| Transactions | Claim, history, outbox and idempotency record commit together. The loser of a race leaves nothing behind |
| Concurrency | Competing decisions, duplicate registrations and duplicate keys are tested in parallel |
| Authorization | Full matrix of endpoints and roles, plus identical 404s across branches |
| Messaging | Duplicate, poison, retry, dead-letter, broker outage and crash-after-payment tests |

## Defects found and fixed while building

| Defect | How it showed up |
|---|---|
| Trivy silently skipped the Helm chart, because the chart needs values to render | Reading the scanner's log, not only its result. Fixed with `trivy.yaml` |
| The "worker is down" alert could never fire, because API-only pods reported an empty outbox | Reading the metrics of a running API |
| The outbox sent at most one batch of 50 each second | Review. It now drains until it is empty |
| The correlation id disappeared from error responses, because the exception handler clears headers | Review, now covered by a test |

## Scores

| Area | Score | Why not higher |
|---|---|---|
| Architecture | 8 | You own the messaging code |
| Security | 7 | Findings 2, 3 and 6 |
| Reliability | 8 | Disaster recovery is described, not rehearsed |
| Scalability | 6 | Findings 4 and 7. No measurements |
| Maintainability | 9 | – |
| Production readiness | 5 | Finding 1 blocks it, and nothing here has run on a real cluster |

## Definition of done

| Criterion | Status |
|---|---|
| Lifecycle and invariants are explicit and tested | Done: 100 action and status combinations, plus every rule |
| Access to sensitive data is controlled and audited | Done, see finding 2 for the limit |
| Stable, documented contracts | Done: versioned DTOs, OpenAPI, contract tests |
| Concurrency and transactions are tested | Done, against real PostgreSQL |
| Events are reliable, versioned and consumed idempotently | Done, against real RabbitMQ |
| CI has quality and security gates | Written and linted. The first run in your repository confirms it |
| Docker and Helm instructions are reproducible | Written. The chart renders and scans clean. Confirm with steps 8 and 10 of the build guide |
