#!/usr/bin/env bash
# Alinha a password do usuário PostgreSQL com o .env.
# Necessário quando o banco foi inicializado com outra password (deploy manual anterior).
# Uso: bash vps-align-db-password.sh   (executar em ~/kyc na VPS, após o postgres estar up)
set -euo pipefail
cd "$(dirname "$0")/.."

set -a
. ./.env
set +a

docker exec -e PGPASSWORD="$POSTGRES_PASSWORD" kyc-postgres \
  psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" \
  -c "ALTER USER $POSTGRES_USER PASSWORD '$POSTGRES_PASSWORD';"

echo "Password do banco alinhada com .env."