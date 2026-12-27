#!/usr/bin/env bash
# Deploy do KYC na VPS (Linux) usando as imagens GHCR publicadas.
# Uso:  ./scripts/deploy-vps.sh [caminho-do-.env]
# Requer: docker + docker compose v2 na VPS, e um .env configurado (copie de .env.example).
set -euo pipefail

ENV_FILE="${1:-.env}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

if [ ! -f "$ENV_FILE" ]; then
  echo "Ficheiro $ENV_FILE em falta. Copie .env.example para .env e configure." >&2
  exit 1
fi

# Override opcional para a VPS (ex.: reutilizar volume/banco existentes).
COMPOSE_FILES=(-f docker-compose.ghcr.yml)
if [ -f docker-compose.vps.yml ]; then
  COMPOSE_FILES+=(-f docker-compose.vps.yml)
fi

echo "A puxar imagens GHCR..."
docker compose --env-file "$ENV_FILE" "${COMPOSE_FILES[@]}" pull

echo "A iniciar serviços..."
docker compose --env-file "$ENV_FILE" "${COMPOSE_FILES[@]}" up -d

echo "A verificar saúde..."
sleep 5
docker compose --env-file "$ENV_FILE" "${COMPOSE_FILES[@]}" ps

WEB_PORT="$(grep -E '^KYC_WEB_PORT=' "$ENV_FILE" | cut -d= -f2 | head -n1)"
WEB_PORT="${WEB_PORT:-8080}"
echo "Deploy concluído. Web: http://localhost:${WEB_PORT}  Health: http://localhost:${WEB_PORT}/health"