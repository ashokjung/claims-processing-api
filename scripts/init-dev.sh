#!/usr/bin/env bash
# Creates .env with random local secrets. An existing .env is never overwritten.
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ -f .env ]]; then
  echo ".env already exists. Nothing to do."
  exit 0
fi

umask 077
cat > .env <<EOF
POSTGRES_PASSWORD=$(openssl rand -hex 16)
RABBITMQ_PASSWORD=$(openssl rand -hex 16)
DEV_SIGNING_KEY=$(openssl rand -base64 32)
PII_KEY=$(openssl rand -base64 32)
EOF
echo "Created .env with random secrets for local development."
