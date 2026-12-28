#!/usr/bin/env bash
# Lee `terraform show -json <plan>` por stdin y falla si el plan:
#   - destruye o reemplaza un recurso protegido, o
#   - crea de nuevo una pieza base que ya existe en produccion, que es lo que
#     propone Terraform cuando el estado esta vacio, incompleto o danado.
#
# Los registros DNS y el dominio estan protegidos porque dependen de un modulo
# condicional (count sobre k8s_lb_ip): si esa variable llega vacia, el plan
# destruye ecosystemfx.net, incluido api.ecosystemfx.net, el gateway de las webs.
set -euo pipefail

plan=$(cat)

if ! jq -e '.format_version' >/dev/null 2>&1 <<<"$plan"; then
  echo "::error::No se pudo leer el plan de Terraform. No se aplica nada."
  exit 1
fi

blocked=$(jq -r '
  ["digitalocean_kubernetes_cluster", "digitalocean_database_cluster",
   "digitalocean_container_registry", "digitalocean_spaces_bucket",
   "digitalocean_domain"] as $base
  | ($base + ["digitalocean_record", "digitalocean_database_db"]) as $protected
  | .resource_changes[]?
  | .type as $type
  | .change.actions as $actions
  | select(
      (($actions | index("delete")) and ($protected | index($type)))
      or (($actions | index("create")) and ($base | index($type))))
  | "  \($actions | join("+"))  \(.address)"
' <<<"$plan")

if [ -n "$blocked" ]; then
  echo "::error::El plan toca recursos protegidos. Revisar a mano:"
  echo "$blocked"
  exit 1
fi

echo "El plan no destruye ni recrea recursos protegidos."
