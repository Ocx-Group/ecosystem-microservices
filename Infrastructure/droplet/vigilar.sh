#!/usr/bin/env bash
# Docker no reinicia un contenedor que sigue vivo pero ya no responde.
set -euo pipefail
docker ps --filter label=com.docker.compose.project=ecosystem --filter health=unhealthy --format '{{.Names}}' |
  while read -r nombre; do
    echo "Reiniciando $nombre: no responde a su comprobacion"
    docker restart "$nombre"
  done
