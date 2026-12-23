# Operations

## First deployment to an environment

1. Create the GitHub Environment (`development` or `production`) with the secret `KUBECONFIG_B64`. Add required
   reviewers to `production`.
2. Create the namespace and the Secret. The keys become environment variables.

```bash
kubectl create namespace claims-dev
kubectl create secret generic claims-api-secrets -n claims-dev \
  --from-literal=ConnectionStrings__Claims='Host=...;Database=claims;Username=...;Password=...;SSL Mode=VerifyFull' \
  --from-literal=ConnectionStrings__Redis='...:6380,password=...,ssl=true' \
  --from-literal=RabbitMq__Uri='amqps://user:password@host:5671/' \
  --from-literal=PiiEncryption__ActiveKeyId='k1' \
  --from-literal=PiiEncryption__Keys__k1="$(openssl rand -base64 32)"
```

**Back up the encryption key in your vault. Without it, names, emails and account numbers cannot be recovered.**

3. Give the migration its own database user. Create a second Secret with a schema owner, and set
   `migration.existingSecret`. The API's own user then needs only SELECT, INSERT and UPDATE, plus DELETE on
   `outbox_messages`, `inbox_messages` and `idempotency_records`. This matters for the audit trail: a table owner can
   switch the append-only triggers off.

4. Adjust `networkPolicy` in the values to the labels of your ingress and monitoring namespaces.

## Deploy

Run the **Deploy** workflow with the environment, the image repository, the digest from the CI summary and the OIDC
issuer. Helm runs the migration job, then replaces pods one by one, and rolls back by itself if they do not become
ready. Always deploy a digest, never a tag.

If you prefer plain Kubernetes manifests, for example for a GitOps repository, render them from the chart:

```bash
helm template claims-api deploy/helm/claims-api -f deploy/helm/claims-api/values-prod.yaml \
  --set image.repository=docker.io/<user>/claims-processing-api --set image.digest=sha256:... \
  --set config.Auth__Authority=https://login.example.com > manifests.yaml
```

A production deployment stops at startup until a real `IPaymentGateway` exists. This is intentional.

## Roll back

```bash
helm history claims-api -n claims-prod
helm rollback claims-api <revision> -n claims-prod --wait
```

This restores the application, **not** the database. It is safe as long as migrations only add things. For a
migration that must be undone, write a new one that repairs forward. Use `dotnet ef database update <previous>` only
when you have checked that no data is lost.

## Migrations

The job runs before the new pods start. If it fails, the upgrade stops and the old version keeps running.

```bash
kubectl logs -n claims-prod job/claims-api-migrate
```

Build an index on a large table with `CREATE INDEX CONCURRENTLY` in a migration of its own, using
`migrationBuilder.Sql(..., suppressTransaction: true)`.

## Backup and restore

- Use continuous archiving with point-in-time recovery (built into managed PostgreSQL). A nightly dump alone can lose
  a day of claims.
- Back up the encryption keys **separately** from the database.
- RabbitMQ and Redis need no backup. The outbox and reconciliation rebuild what matters.

After a restore to an earlier point: stop the workers, restore, compare settlements with the payment system for the
lost period, then start the workers. Rows restored as unpublished are sent again, which consumers must tolerate.
Practise this at least twice a year.

## Runbooks

Start every incident with the correlation id. It is in the response, the logs, the outbox row and the message.

### High error rate
1. `kubectl logs -n claims-prod -l app.kubernetes.io/component=api --tail=200 | grep '"LogLevel":"Error"'`
2. Check `/health/ready` and PostgreSQL connections, locks and disk space.
3. If it began with a deployment, roll back first and investigate later.

### Slow requests
1. Look at the traces: is the time in the database or before it?
2. Check `pg_stat_statements` for the slowest query and `pg_stat_activity` for lock waits.
3. Searches without a status or branch filter on a large table are the usual suspect ([review.md](review.md), finding 4).

### Outbox is not draining
1. Are worker pods running? Do their logs mention RabbitMQ?
2. Look at the rows:

```sql
SELECT routing_key, count(*), min(occurred_at), max(attempts), max(last_error)
FROM claims.outbox_messages WHERE published_at IS NULL GROUP BY routing_key;
```

3. No data is lost. The backlog drains by itself when the broker is back.

### Dead-lettered settlements
A customer may be waiting for money.
1. Read the worker's error log for the message id. Fix the cause, which is usually the payment system.
2. Nothing needs to be replayed. Reconciliation requests every open settlement again within 30 minutes, and the
   settlement id prevents a double payment.
3. When the claims are settled, purge `claims.settlement.dlq`.
4. A **poison** message is a bug. Keep it for analysis.

### Suspected exposure of personal data
1. Involve security and data protection now. Reporting deadlines can be short.
2. Do not delete anything. Export the evidence:

```sql
SELECT * FROM claims.access_audit WHERE user_id = '...' ORDER BY occurred_at;
```

3. Disable the user at the identity provider. Tokens that already exist stay valid until they expire.
4. Rotate the encryption key if it could be involved ([security.md](security.md)).
