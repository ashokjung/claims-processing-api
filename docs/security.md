# Security

## Authentication

The API accepts JWT access tokens from any OIDC provider. Set `Auth__Authority` to the issuer. Signing keys come from
its discovery document, and only RS256, PS256 and ES256 are accepted. The token needs:

| Claim | Example | Setting |
|---|---|---|
| `aud` | `claims-api` | `Auth__Audience` |
| `sub` | Stable user id. It appears in history and in the segregation of duties checks | – |
| `roles` | `["APPROVER"]` | `Auth__RoleClaim` |
| `branches` | `["LDN01", "LDN02"]` | `Auth__BranchClaim` |

In Keycloak, add a user attribute mapper for `branches` and a role mapper with the token claim name `roles`. In
Microsoft Entra ID, app roles arrive in `roles`, and `branches` needs a claims mapping policy or a directory
extension.

For local work, `scripts/dev-token.sh` signs tokens with a random key from `.env`. The API accepts that key only in the
Development environment and only when no authority is set. Any other combination stops startup.

### Sign-in switched off for local work

`Auth__Disabled=true` accepts every request without a token, with all roles. It is currently set in
`launchSettings.json`, `docker-compose.yml` and `scripts/run-api.sh`; remove it there to require tokens again. Outside
Development it stops startup. Callers are `dev-user` unless they send `X-Dev-User: <name>`, which you need because
segregation of duties still applies.

## Authorization in three layers

1. **Policy per endpoint** decides which roles may call it. Everything needs a login unless it says otherwise.
2. **Scope per claim** (`ClaimScope`) decides which claims exist for the caller.
3. **Domain rules** decide whether this person may do this to this claim (segregation of duties).

| Role | Claims in scope |
|---|---|
| CLAIMS_ADMIN, AUDITOR | All |
| CLAIMS_PROCESSOR, APPROVER | Own branches |
| INVESTIGATOR | Claims assigned to them, plus claims in their own branches that wait for an investigator |

A claim outside the scope returns the same 404 as one that does not exist.

## Personal data

| Measure | Where |
|---|---|
| Minimisation | Normal responses contain the customer id and a masked account number. Events contain neither |
| Audited access | `/claimant` needs a purpose and writes `access_audit` before it returns data |
| Encryption | Name, email and account number are AES-256-GCM encrypted. The key id is stored with each value |
| Logs | Claimants and payment instructions never print personal data. EF Core parameter logging stays off |
| Errors | Unknown errors return a correlation id and nothing else |

`description`, `findings` and `reason` are free text and are **not** encrypted. Tell users not to enter personal data
there.

### Rotate the encryption key

1. Create a second entry under `PiiEncryption__Keys`, for example with the id `k2`. Keep the old entry.
2. Set `PiiEncryption__ActiveKeyId` to `k2`. New values use it, and old values still open with their own key.
3. Rewrite the old rows with a one-off job, then remove the old key.

## Secrets

Nothing secret is in the repository. Local secrets are random, in `.env`, which Git ignores. In Kubernetes they come
from a Secret that you create, ideally with External Secrets and your vault. CI scans every commit with Gitleaks.

## Other controls

- Rate limit per user, 100 requests a minute by default. A 256 KB request body limit.
- Metrics on a separate port that the Service and Ingress do not expose.
- Container: non-root, read-only file system, no capabilities, no shell, network policy.
- Dependencies: Trivy, CodeQL, Semgrep and dependency review in CI, and weekly Dependabot updates.
