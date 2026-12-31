# Ecosystem en un solo servidor

Todo corre en un Droplet: Docker Compose con las tres webs, los seis servicios, RabbitMQ,
Redis y Caddy. PostgreSQL sigue siendo el administrado de DigitalOcean y Spaces no cambia.

| Archivo | Para qué |
|---|---|
| `compose.yaml` | Todos los contenedores y sus límites de memoria |
| `Caddyfile` | HTTPS y reparto por dominio |
| `cloud-init.yaml` | Primer arranque del servidor: Docker, swap y parches |
| `actualizar.sh` | Baja imágenes nuevas, migra la base y cambia los servicios |
| `vigilar.sh` | Reinicia un servicio que no responde |

## Recuperar el servidor

Los secretos solo están en el servidor, en `/opt/ecosystem/secrets`, y en sus copias. No están en el repositorio.

1. Crear un Droplet desde la última copia (semanal, los domingos) o desde el snapshot, en la misma red privada y
   con la etiqueta `ecosystem-droplet`, que le aplica el firewall. Trae los secretos y los certificados.
2. Permitirle entrar en la base, que solo admite los servidores e IP de su lista:
   `doctl databases firewalls append ID_BASE --rule droplet:ID_DROPLET`
3. Cambiar a su IP los registros A `@` y `www` de los tres dominios y `api` de `ecosystemfx.net`.

La base de datos es aparte y no se pierde con el servidor.

## Día a día

- **Desplegar**: igual que antes. Al publicar en la rama principal, el servidor toma la imagen nueva en
  unos dos minutos. Con una sola copia, el servicio que cambia no responde mientras reinicia.
- **Volver a una versión**: `TAG_SERVICIOS=sha-xxxxxxxx` en `/opt/ecosystem/.env` y `./actualizar.sh`.
- **Ver qué pasa**: `docker compose ps`, `docker compose logs -f wallet-service`, `docker stats`.
- **Registros**: se guardan 90 días o 5 GB y sobreviven a los despliegues (`systemd/journald-ecosystem.conf`, que
  va en `/etc/systemd/journald.conf.d/ecosystem.conf`). `docker compose logs` solo enseña el contenedor actual;
  para lo anterior, `journalctl -t ecosystem-wallet-service-1 --since "2 days ago"`. Las visitas, con IP, ruta y
  resultado, están en `journalctl -t ecosystem-caddy-1 -o cat`, sin claves ni cabeceras. Las tres webs no se
  guardan aparte: sus visitas ya están en las de Caddy.
- **Conexiones a la base**: 15 para `wallet-service` y 5 para cada uno de los demás, por la red privada,
  porque la base admite 50 en total. Los topes están al final de `secrets/db.env` y `secrets/db-wallet.env`.
- **SSH y la base solo admiten tu IP.** Si cambia, desde tu equipo:
  `doctl databases firewalls append ID_BASE --rule ip_addr:TU_IP` y
  `doctl compute firewall add-rules ID --inbound-rules "protocol:tcp,ports:22,address:TU_IP/32"`
