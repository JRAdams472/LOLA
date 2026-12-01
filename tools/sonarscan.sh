#!/usr/bin/env bash
set -euo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT"

: "${SONAR_HOST_URL:?SONAR_HOST_URL is required}"
: "${SONAR_TOKEN:?SONAR_TOKEN is required}"

export SONAR_PROJECT_KEY="${SONAR_PROJECT_KEY:-LOLA}"
export SONAR_PROJECT_NAME="${SONAR_PROJECT_NAME:-LOLA}"
PROJECT_VERSION="${SONAR_PROJECT_VERSION:-${GITHUB_SHA:-local}}"
COBERTURA_GLOB="${SONAR_CS_COBERTURA_REPORTS:-**/TestResults/**/coverage.cobertura.xml}"

EXCLUSIONS='**/.git/**,.sonarqube/**,**/bin/**,**/obj/**,**/TestResults/**,**/node_modules/**,**/.next/**,**/out/**,**/coverage/**,coverage/**,data/**,tools/wiki-shots/evidence/**,tools/wiki-shots/out/**,test-results/**,playwright-report/**,blob-report/**,.playwright-mcp/**,clients/*/e2e/.auth/**,.devin/mcp_config.local.json,.devin/config.local.json,**/.env,**/.env.local,**/.env.*.local,**/package-lock.json,**/packages.lock.json,**/project.assets.json'

echo "SonarScanner for .NET: begin/build/end for ${SONAR_PROJECT_KEY}"
dotnet tool restore

run_scanner() {
  local output rc
  set +e
  output=$(dotnet dotnet-sonarscanner "$@" 2>&1)
  rc=$?
  set -e
  output=${output//$SONAR_TOKEN/[redacted]}
  printf '%s\n' "$output"
  return "$rc"
}

run_scanner begin \
  -k:"$SONAR_PROJECT_KEY" \
  -n:"$SONAR_PROJECT_NAME" \
  -v:"$PROJECT_VERSION" \
  -d:sonar.host.url="$SONAR_HOST_URL" \
  -d:sonar.token="$SONAR_TOKEN" \
  -d:sonar.scanner.scanAll=false \
  "-d:sonar.exclusions=$EXCLUSIONS" \
  "-d:sonar.cs.cobertura.reportsPaths=$COBERTURA_GLOB"

dotnet build --no-incremental -c Release

run_scanner end \
  -d:sonar.token="$SONAR_TOKEN"

node tools/sonargate.mjs
