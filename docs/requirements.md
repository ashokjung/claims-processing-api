# Requirements and domain

## Scope

| Capability | In this solution |
|---|---|
| Intake and validation | Register a draft, attach evidence metadata, check the filing rules, submit |
| Investigation | Assign an investigator, record findings and a recommendation |
| Adjudication | Approve or reject, with two approvers for large claims |
| Dispute | The customer contests a rejection once, which starts a new round with new people |
| Settlement | Pay asynchronously, retry, reconcile |
| Recovery | Record money recovered from merchants, banks or insurers |
| Audit | Append-only history of every change, and a log of every look at personal data |

Out of scope: storing evidence files, customer notifications, accounting entries, a user interface.

## Main journeys

1. **Card dispute.** A processor registers the claim and attaches the receipt, then validates and submits it. An
   investigator completes the investigation. An approver approves. A different processor requests settlement, and the
   claim becomes Settled when the payment is confirmed.
2. **Large commercial claim.** As above, but the claimed amount is above the threshold, so the claim stays in
   PendingDecision until a second approver confirms the same amount.
3. **Disputed rejection.** The customer contests the rejection. The claim goes to an investigator and an approver
   who have not worked on it before.
4. **Failed payment.** The bank declines the payment. The claim returns to Approved with the reason, and settlement
   can be requested again.

## Bounded contexts

This service owns the **Claims** context. It meets its neighbours only through ports and events.

| Context | Relationship |
|---|---|
| Identity | Supplies users, roles and branches in the token |
| Payments | Called through `IPaymentGateway`, with the settlement id as the idempotency key |
| Document storage | Holds the files. This service keeps a key and a SHA-256 hash |
| Customer | Referenced by customer id. Claimant details are a copy taken at registration |
| Notifications, reporting, finance | Subscribe to integration events |

## Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Draft: register
    Draft --> Validated: validate
    Validated --> Submitted: submit
    Submitted --> UnderInvestigation: investigate
    UnderInvestigation --> PendingDecision: complete investigation
    PendingDecision --> PendingDecision: first of two approvals
    PendingDecision --> Approved: approve
    PendingDecision --> Rejected: reject
    Rejected --> Disputed: dispute (once)
    Disputed --> UnderInvestigation: investigate
    Approved --> SettlementPending: settle
    SettlementPending --> Settled: payment confirmed
    SettlementPending --> Approved: payment declined
    Settled --> Settled: record recovery
```

## Model

`Claim` is the only aggregate root. It contains `EvidenceItem`, `Investigation`, `Decision`, `Settlement`, `Recovery`
and `ClaimHistoryEntry`, because the rules below span them and must hold in one transaction. The value objects are
`ClaimId`, `Money`, `Claimant` and `DisputedTransaction`. There is one domain event for each business step
(`DomainEvents.cs`).

## Business rules

| Rule | Error code |
|---|---|
| The claimed amount is above zero and not more than the transaction | `claim.amount_zero`, `claim.amount_exceeds_transaction` |
| Consumer claims are filed within 120 days, commercial within 60 | `claim.outside_filing_window` |
| Every claim type except a fee dispute needs evidence | `evidence.required` |
| One open claim per transaction | `claim.duplicate` |
| Whoever registers a claim cannot investigate or decide it, and whoever decides it cannot settle it | `claim.segregation_of_duties` |
| A disputed claim is investigated and decided by new people | `investigation.independent_review`, `decision.independent_review` |
| A claim above 10,000 needs two approvers who agree on the amount. The claimed amount counts, not the approved one | `decision.same_approver`, `decision.amount_mismatch` |
| The approved amount is not more than the claimed amount | `decision.amount_exceeds_claim` |
| A claim has at most one live settlement | Database index |
| Total recoveries are not more than the settlement | `recovery.exceeds_settlement` |

The threshold compares the number only and does not convert currencies. All numbers are examples in `Policies.cs`.

## SLA and escalation

| Stage | Consumer | Commercial |
|---|---|---|
| Submitted | 2 days | 3 days |
| Under investigation | 10 days | 20 days |
| Pending decision | 3 days | 5 days |
| Disputed | 5 days | 5 days |
| Approved, not yet settled | 2 days | 2 days |
| Settlement pending | 1 day | 1 day |

These are calendar days. An overdue claim escalates one level a day, up to level 3. Each level adds a history line and
publishes `claims.claim-escalated.v1`. Moving to the next stage resets the level.

## Exception scenarios

| Situation | Behaviour |
|---|---|
| Two people act on one claim at the same time | One succeeds, the other gets 409 and nothing of theirs is saved |
| A client retries after a timeout | The same Idempotency-Key returns the first result |
| RabbitMQ is down | Commands still work. Events wait in the outbox |
| Redis is down | Rate limits are counted per process |
| The payment system is down | Three delayed retries, then the dead-letter queue. Reconciliation asks again after 15 minutes |
| The process dies after paying and before saving | Redelivery repeats the call with the same settlement id |

## Non-functional requirements

| Area | Target or approach |
|---|---|
| Latency | p95 below 500 ms (alert threshold, not yet load tested) |
| Consistency | Strong within a claim, eventual between services |
| Availability | Stateless pods, no single instance, health probes, rolling updates |
| Security | OIDC, role policies, branch scope, column encryption, audited access |
| Testability | At least 80% line coverage, enforced in CI |
| Observability | JSON logs with correlation ids, traces, metrics, alerts with runbooks |

## Regulatory notes

Rules on card disputes, unauthorised transactions, complaint handling, data protection and record keeping differ by
country and product. This design gives you useful building blocks: traceable decisions, segregation of duties,
append-only history, data minimisation and SLA tracking. It does not make you compliant. Your compliance team must
confirm deadlines, notices to customers, provisional credits, retention periods and reporting before any real use.
