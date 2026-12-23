#!/usr/bin/env bash
# Prints a one-hour token for local development, signed with DEV_SIGNING_KEY from .env.
# The API accepts such tokens only when ASPNETCORE_ENVIRONMENT is Development.
#
#   usage: scripts/dev-token.sh <user> <role> [branch]
#   roles: CLAIMS_ADMIN CLAIMS_PROCESSOR INVESTIGATOR APPROVER AUDITOR
set -euo pipefail

user="${1:?usage: dev-token.sh <user> <role> [branch]}"
role="${2:?usage: dev-token.sh <user> <role> [branch]}"
branch="${3:-LDN01}"

if [[ -z "${DEV_SIGNING_KEY:-}" ]]; then
  DEV_SIGNING_KEY="$(sed -n 's/^DEV_SIGNING_KEY=//p' "$(dirname "$0")/../.env")"
fi

b64url() { openssl base64 -A | tr '+/' '-_' | tr -d '='; }

now="$(date +%s)"
header="$(printf '{"alg":"HS256","typ":"JWT"}' | b64url)"
payload="$(printf '{"iss":"claims-dev","aud":"claims-api","sub":"%s","roles":["%s"],"branches":["%s"],"iat":%d,"nbf":%d,"exp":%d}' \
  "$user" "$role" "$branch" "$now" "$now" "$((now + 3600))" | b64url)"
key_hex="$(printf '%s' "$DEV_SIGNING_KEY" | openssl base64 -d -A | od -An -vtx1 | tr -d ' \n')"
signature="$(printf '%s.%s' "$header" "$payload" | openssl dgst -sha256 -mac HMAC -macopt "hexkey:$key_hex" -binary | b64url)"
printf '%s.%s.%s\n' "$header" "$payload" "$signature"
