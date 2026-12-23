#!/usr/bin/env bash
# Walks one claim from registration to settlement against a running API.
#   usage: scripts/smoke-test.sh [base-url]
set -euo pipefail
cd "$(dirname "$0")/.."
base="${1:-http://localhost:8080}"

# "<user> <token>". The API reads the token, or the user name when Auth__Disabled is true.
token() { echo "$1 $(scripts/dev-token.sh "$@")"; }
uuid() { cat /proc/sys/kernel/random/uuid 2>/dev/null || uuidgen; }
field() { python3 -c 'import json,sys; print(json.load(sys.stdin)[sys.argv[1]])' "$1"; }
post() { # "<user> <token>" path [json]
  local args=(-X POST -H "Authorization: Bearer ${1#* }" -H "X-Dev-User: ${1%% *}" -H "Idempotency-Key: $(uuid)")
  if [[ $# -gt 2 ]]; then
    args+=(-H "Content-Type: application/json" -d "$3")
  fi
  curl --fail-with-body --silent --show-error "${args[@]}" "$base/api/v1/claims$2"
}

processor="$(token processor-1 CLAIMS_PROCESSOR)"
investigator="$(token investigator-1 INVESTIGATOR)"
approver="$(token approver-1 APPROVER)"
settler="$(token processor-2 CLAIMS_PROCESSOR)"

curl --fail --silent --show-error "$base/health/ready" > /dev/null
today="$(date -u +%F)"
id="$(post "$processor" "" "{
  \"branchCode\": \"LDN01\", \"type\": \"CardDispute\", \"segment\": \"Consumer\",
  \"claimant\": { \"customerId\": \"CUST-1001\", \"fullName\": \"Asha Example\", \"email\": \"asha@example.com\", \"accountNumber\": \"GB00EXMP00000012345678\" },
  \"transaction\": { \"reference\": \"TXN-$(uuid)\", \"amount\": 250.00, \"postedOn\": \"$today\" },
  \"claimedAmount\": { \"amount\": 250.00, \"currency\": \"GBP\" },
  \"description\": \"Goods never arrived.\" }" | field id)"
echo "Registered $id"

sha="$(printf '%s' "$id" | openssl dgst -sha256 | awk '{print $NF}')"
post "$processor" "/$id/evidence" "{ \"fileName\": \"receipt.pdf\", \"contentType\": \"application/pdf\", \"sizeBytes\": 48213, \"sha256\": \"$sha\", \"storageKey\": \"evidence/receipt.pdf\" }" > /dev/null
post "$processor" "/$id/validate" > /dev/null
post "$processor" "/$id/submit" > /dev/null
post "$investigator" "/$id/investigate" '{}' > /dev/null
post "$investigator" "/$id/investigation/complete" '{ "findings": "Delivery was not proven.", "recommendation": "Approve" }' > /dev/null
post "$approver" "/$id/approve" '{ "approvedAmount": { "amount": 250.00, "currency": "GBP" }, "reason": "Supported by evidence." }' > /dev/null
echo "Settlement requested: $(post "$settler" "/$id/settle" | field status)"

for _ in $(seq 1 30); do
  status="$(curl --fail --silent "$base/api/v1/claims/$id" -H "Authorization: Bearer ${processor#* }" -H "X-Dev-User: ${processor%% *}" | python3 -c 'import json,sys; print(json.load(sys.stdin)["summary"]["status"])')"
  if [[ "$status" == Settled ]]; then
    echo "Claim $id is Settled. Smoke test passed."
    exit 0
  fi
  sleep 1
done
echo "Claim $id is still $status after 30 seconds." >&2
exit 1
