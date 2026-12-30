#!/usr/bin/env bash
# Baja las imagenes nuevas, aplica las migraciones pendientes y cambia solo lo que cambio.
# Si una migracion falla, los servicios se quedan en la version que ya tenian.
set -euo pipefail
cd /opt/ecosystem
exec 9>/run/ecosystem-actualizar.lock
flock -n 9 || exit 0

docker compose --profile migrar pull --quiet

imagen=$(docker compose --profile migrar config --images migrator)
nueva=$(docker image inspect --format '{{.Id}}' "$imagen")
if [ "$nueva" != "$(cat .migracion-aplicada 2>/dev/null || true)" ]; then
  docker compose --profile migrar run --rm --no-deps migrator
  echo "$nueva" > .migracion-aplicada
fi

docker compose up -d --remove-orphans
docker image prune -f > /dev/null
