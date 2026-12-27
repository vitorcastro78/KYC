#!/usr/bin/env bash
# Bootstrap da VPS: cria o .env (com passwords aleatórias) se ainda não existir.
# Uso: bash vps-bootstrap.sh   (executar em ~/kyc na VPS)
set -euo pipefail
cd "$(dirname "$0")/.."

if [ -f .env ]; then
  echo ".env já existe - nada a fazer."
  exit 0
fi

PW_DB="$(openssl rand -hex 24)"
PW_MQ="$(openssl rand -hex 24)"
PW_ADMIN="$(openssl rand -hex 24)"

cat > .env <<EOF
POSTGRES_HOST_PORT=5433
POSTGRES_USER=kyc
POSTGRES_PASSWORD=${PW_DB}
POSTGRES_DB=kyc
RABBITMQ_USER=kyc
RABBITMQ_PASSWORD=${PW_MQ}
RABBITMQ_MGMT_PORT=15672
KYC_WEB_PORT=8080
KYC_ADMIN_EMAIL=admin@kyc.local
KYC_ADMIN_PASSWORD=${PW_ADMIN}
EOF
chmod 600 .env
echo ".env criado com passwords aleatórias (valores apenas na VPS)."