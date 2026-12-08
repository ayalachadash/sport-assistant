#!/usr/bin/env bash
# Deletes everything gcp-deploy.sh created, to stop the costs (Cloud SQL is billed even when idle).
set -euo pipefail
REGION="${REGION:-me-west1}"
DB_INSTANCE="${DB_INSTANCE:-sport-store-db}"

read -r -p "Delete sport-web, sport-agent, sport-tools, the $DB_INSTANCE database and both secrets? [y/N] " answer
[[ "$answer" == "y" ]] || exit 0

for service in sport-web sport-agent sport-tools; do
  gcloud run services delete "$service" --region "$REGION" --quiet || true
done
gcloud sql instances delete "$DB_INSTANCE" --quiet || true
gcloud secrets delete store-connection --quiet || true
gcloud secrets delete llm-api-key --quiet || true
