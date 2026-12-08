#!/usr/bin/env bash
# Deploys the three services to Cloud Run and the database to Cloud SQL (PostgreSQL).
# Run it in Google Cloud Shell (it already has gcloud), from the repository root:
#
#   bash deploy/gcp-deploy.sh
#
# Builds run in Cloud Build with Google's buildpacks, straight from the source: no Dockerfiles.
# The script is safe to run again; it skips what already exists and redeploys the services.
set -euo pipefail

PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null)}"
REGION="${REGION:-me-west1}"                     # Tel Aviv
DB_INSTANCE="${DB_INSTANCE:-sport-store-db}"
DB_NAME=store
DB_USER=store
LLM_BASE_URL="${LLM_BASE_URL:-https://api.groq.com/openai/v1}"
LLM_MODEL="${LLM_MODEL:-openai/gpt-oss-120b}"
LLM_FALLBACK_MODELS="${LLM_FALLBACK_MODELS:-qwen/qwen3.8-27b,openai/gpt-oss-20b}"

[[ -n "$PROJECT_ID" ]] || { echo "Set a project first: gcloud config set project <id>"; exit 1; }
echo "Project $PROJECT_ID, region $REGION"
gcloud config set run/region "$REGION" >/dev/null

echo "== APIs"
gcloud services enable run.googleapis.com sqladmin.googleapis.com secretmanager.googleapis.com \
  cloudbuild.googleapis.com artifactregistry.googleapis.com

PROJECT_NUMBER=$(gcloud projects describe "$PROJECT_ID" --format='value(projectNumber)')
SA="${PROJECT_NUMBER}-compute@developer.gserviceaccount.com"   # Cloud Run's default identity
for role in roles/cloudsql.client roles/secretmanager.secretAccessor; do
  gcloud projects add-iam-policy-binding "$PROJECT_ID" --member="serviceAccount:$SA" --role="$role" --condition=None >/dev/null
done

echo "== Cloud SQL (PostgreSQL, smallest tier)"
if ! gcloud sql instances describe "$DB_INSTANCE" >/dev/null 2>&1; then
  gcloud sql instances create "$DB_INSTANCE" --database-version=POSTGRES_16 --edition=ENTERPRISE \
    --tier=db-f1-micro --region="$REGION" --storage-size=10
fi
gcloud sql databases describe "$DB_NAME" --instance="$DB_INSTANCE" >/dev/null 2>&1 \
  || gcloud sql databases create "$DB_NAME" --instance="$DB_INSTANCE"
CONNECTION_NAME=$(gcloud sql instances describe "$DB_INSTANCE" --format='value(connectionName)')

echo "== Secrets"
if ! gcloud secrets describe store-connection >/dev/null 2>&1; then
  DB_PASSWORD=$(openssl rand -base64 24 | tr -d '/+=')
  gcloud sql users create "$DB_USER" --instance="$DB_INSTANCE" --password="$DB_PASSWORD"
  printf 'Host=/cloudsql/%s;Database=%s;Username=%s;Password=%s' "$CONNECTION_NAME" "$DB_NAME" "$DB_USER" "$DB_PASSWORD" \
    | gcloud secrets create store-connection --data-file=-
  unset DB_PASSWORD
fi
if ! gcloud secrets describe llm-api-key >/dev/null 2>&1; then
  read -r -s -p "LLM API key (not shown, saved only in Secret Manager): " LLM_KEY; echo
  printf '%s' "$LLM_KEY" | gcloud secrets create llm-api-key --data-file=-
  unset LLM_KEY
fi

echo "== tools-api (.NET): private, only the agent may call it"
gcloud run deploy sport-tools --source tools-api/src --no-allow-unauthenticated \
  --add-cloudsql-instances "$CONNECTION_NAME" \
  --set-env-vars Database__Provider=postgres \
  --set-secrets ConnectionStrings__Store=store-connection:latest \
  --memory 512Mi --max-instances 3
TOOLS_URL=$(gcloud run services describe sport-tools --format='value(status.url)')

echo "== agent (Python): private, only the web server may call it"
gcloud run deploy sport-agent --source agent --no-allow-unauthenticated \
  --set-env-vars "^@^TOOLS_API_URL=$TOOLS_URL@TOOLS_AUTH=true@LLM_BASE_URL=$LLM_BASE_URL@LLM_MODEL=$LLM_MODEL@LLM_FALLBACK_MODELS=$LLM_FALLBACK_MODELS" \
  --set-secrets LLM_API_KEY=llm-api-key:latest \
  --memory 512Mi --timeout 120 --max-instances 3
AGENT_URL=$(gcloud run services describe sport-agent --format='value(status.url)')

echo "== web (Angular + Node proxy): public"
gcloud run deploy sport-web --source web --allow-unauthenticated \
  --set-env-vars "AGENT_URL=$AGENT_URL,AGENT_AUTH=true" \
  --memory 512Mi --timeout 120 --max-instances 3

for service in sport-tools sport-agent; do
  gcloud run services add-iam-policy-binding "$service" --member="serviceAccount:$SA" --role=roles/run.invoker >/dev/null
done

echo
echo "Done: $(gcloud run services describe sport-web --format='value(status.url)')"
