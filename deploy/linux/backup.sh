#!/usr/bin/env bash
# Backs up the Tome Foundry database (SQL Server BACKUP) and media files into <data root>/backups/<timestamp>/.
#
#   sudo ./backup.sh [--data-root DIR] [--keep N]
#
# Works for both generic Linux and TrueNAS installs (finds the SQL Server container by its compose labels).

set -euo pipefail
# shellcheck source=common.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

DATA_ROOT=""
KEEP=7

while [ $# -gt 0 ]; do
    case "$1" in
        --data-root) DATA_ROOT="${2:?}"; shift 2 ;;
        --keep) KEEP="${2:?}"; shift 2 ;;
        -h|--help) sed -n '2,6p' "$0"; exit 0 ;;
        *) die "Unknown option: $1" ;;
    esac
done

[ -n "$DATA_ROOT" ] || { [ -f "$TF_DEPLOY_DIR/.env" ] && DATA_ROOT="$TF_DEPLOY_DIR"; } || true
[ -n "$DATA_ROOT" ] || die "Pass --data-root (the folder that contains Tome Foundry's .env)."
ENV_FILE="$DATA_ROOT/.env"
[ -f "$ENV_FILE" ] || die "$ENV_FILE not found. Was Tome Foundry installed with install.sh?"
[[ "$KEEP" =~ ^[0-9]+$ ]] && [ "$KEEP" -ge 1 ] || die "--keep must be a positive number."
require_root

PROJECT="$(env_value "$ENV_FILE" TOMEFOUNDRY_COMPOSE_PROJECT)"
PASSWORD="$(env_value "$ENV_FILE" MSSQL_SA_PASSWORD)"
container="$(docker ps -q --filter "label=com.docker.compose.project=${PROJECT:-tomefoundry}" --filter "label=com.docker.compose.service=mssql" | head -n 1)"
[ -n "$container" ] || die "The SQL Server container isn't running (compose project '${PROJECT:-tomefoundry}')."

stamp="$(date +%Y%m%d-%H%M%S)"
dest="$DATA_ROOT/backups/$stamp"
mkdir -p "$dest"

step "Backing up the database"
docker exec "$container" mkdir -p /var/opt/mssql/backup
docker exec -e SQLCMDPASSWORD="$PASSWORD" "$container" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b \
    -Q "BACKUP DATABASE [TomeFoundry] TO DISK = N'/var/opt/mssql/backup/TomeFoundry-$stamp.bak' WITH INIT, CHECKSUM"
mv "$DATA_ROOT/mssql/backup/TomeFoundry-$stamp.bak" "$dest/"
ok "Database: $dest/TomeFoundry-$stamp.bak"

step "Backing up media files"
tar -czf "$dest/media.tar.gz" -C "$DATA_ROOT" media
ok "Media: $dest/media.tar.gz"
chmod -R go-rwx "$dest"

# Keep the newest N backups.
mapfile -t old < <(find "$DATA_ROOT/backups" -mindepth 1 -maxdepth 1 -type d -name '20*' | sort | head -n -"$KEEP")
for dir in "${old[@]}"; do rm -rf "$dir"; done
[ "${#old[@]}" -gt 0 ] && info "Removed ${#old[@]} older backup(s); keeping $KEEP."
ok "Backup complete"
