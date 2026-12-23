# API

Base path `/api/v1/claims`. The OpenAPI document with examples is at `/openapi/v1.json` in Development.

| Method and path | Purpose | Roles | Success |
|---|---|---|---|
| `POST /` | Register a draft | Admin, Processor | 201 |
| `GET /` | Search | All | 200 |
| `GET /{id}` | Read one claim, masked | All | 200 |
| `GET /{id}/history` | Audit history | All | 200 |
| `GET /{id}/claimant` | Unmasked personal data, audited | Admin, Processor | 200 |
| `POST /{id}/evidence` | Attach evidence metadata | Admin, Processor | 200 |
| `POST /{id}/validate` | Check the intake rules | Admin, Processor | 200 |
| `POST /{id}/submit` | Submit | Admin, Processor | 200 |
| `POST /{id}/investigate` | Start an investigation (body `{}` takes it yourself) | Admin, Investigator | 200 |
| `POST /{id}/investigation/complete` | Record findings | Investigator | 200 |
| `POST /{id}/approve` | Approve | Approver | 200 |
| `POST /{id}/reject` | Reject | Approver | 200 |
| `POST /{id}/dispute` | Contest a rejection | Admin, Processor | 200 |
| `POST /{id}/settle` | Request payment | Admin, Processor | **202** |
| `POST /{id}/recoveries` | Record a recovery | Admin, Processor | 200 |

"All" means the five defined roles. Every role is also limited to the claims in its scope ([security.md](security.md)).

## Headers

| Header | Use |
|---|---|
| `Idempotency-Key` | Required on every POST. 8 to 100 printable characters, new for each logical request. Reuse it when you retry |
| `Idempotency-Replayed: true` | In a response: this is the stored result of an earlier request |
| `If-Match` | Optional. Send the last `ETag`, and the command fails with 412 if the claim has changed since |
| `X-Correlation-ID` | Optional, 8 to 64 letters, digits, `-` or `_`. Returned, logged and passed to events |
| `X-Access-Purpose` | Required on `/claimant`. Stored in the access audit |

Keys are remembered for 7 days.

## Search

`status`, `type`, `branchCode`, `createdFrom`, `createdTo`, `overdue`, `page`, `pageSize` (up to 100) and `sort`
(`createdAt`, `updatedAt`, `claimedAmount`, `slaDueAt`, with a leading `-` for descending).

## Errors

Errors are problem details (RFC 9457) with a stable `code` and the `correlationId`. Use `code` in client logic, and
never parse `detail`.

| Status | Meaning | Retry? |
|---|---|---|
| 400 | Malformed or invalid request, or no usable Idempotency-Key | After fixing it |
| 401, 403 | No valid token, or the role is not allowed | No |
| 404 | The claim does not exist **or is outside your scope** | No |
| 409 `claim.concurrency_conflict` | Someone else changed the claim | Yes, after reading it again |
| 409 `claim.invalid_transition`, `claim.duplicate` | Not possible in this state | No |
| 412 | `If-Match` is out of date | Yes, after reading it again |
| 422 | A business rule was not met | After fixing it |
| 429 | Too many requests. Wait for `Retry-After` seconds | Yes |
| 500 | Unexpected. Quote the correlation id | Yes, with the same key |

## Synchronous and asynchronous

Every command changes the claim before it answers. Only the **payment** is asynchronous:

1. `POST /{id}/settle` returns 202 with status `SettlementPending` and a `Location` header.
2. Poll that URL. The claim becomes `Settled`, or returns to `Approved` with a `failureReason` on the settlement.
3. Other systems can subscribe to `claims.settlement-completed.v1` and `claims.settlement-failed.v1` instead.

Events for other services usually arrive within seconds, so a subscriber can briefly be behind the API.
