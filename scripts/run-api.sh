#!/usr/bin/env bash
# Runs the API from source against the Compose databases, using the secrets in .env.
#   usage: scripts/run-api.sh             start the API on http://localhost:8080
#          scripts/run-api.sh --migrate   apply database migrations and exit
set -euo pipefail
cd "$(dirname "$0")/.."
set -a
. ./.env
set +a

export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Claims="Host=localhost;Port=5433;Database=claims;Username=claims;Password=${POSTGRES_PASSWORD}"
export ConnectionStrings__Redis="localhost:6379"
export RabbitMq__Uri="amqp://claims:${RABBITMQ_PASSWORD}@localhost:5672/"
export Auth__DevelopmentSigningKey="${DEV_SIGNING_KEY}"
export Auth__Disabled=true # No sign-in, for now. Remove this line to require tokens again.
export PiiEncryption__ActiveKeyId="dev1"
export PiiEncryption__Keys__dev1="${PII_KEY}"

exec dotnet run --project src/Claims.API -- "$@"
