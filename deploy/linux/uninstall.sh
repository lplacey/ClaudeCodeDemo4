#!/usr/bin/env bash
# Stops and removes the Tome Foundry containers. Data is kept unless --purge is given.
#
#   sudo ./uninstall.sh [--data-root DIR] [--purge]

set -euo pipefail
# shellcheck source=common.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

DATA_ROOT=""
PURGE=0

while [ $# -gt 0 ]; do
    case "$1" in
        --data-root) DATA_ROOT="${2:?}"; shift 2 ;;
        --purge) PURGE=1; shift ;;
        -h|--help) sed -n '2,4p' "$0"; exit 0 ;;
        *) die "Unknown option: $1" ;;
    esac
done

[ -n "$DATA_ROOT" ] || { [ -f "$TF_DEPLOY_DIR/.env" ] && DATA_ROOT="$TF_DEPLOY_DIR"; } || true
[ -n "$DATA_ROOT" ] || die "Pass --data-root (the folder that contains Tome Foundry's .env)."
ENV_FILE="$DATA_ROOT/.env"
[ -f "$ENV_FILE" ] || die "$ENV_FILE not found. Was Tome Foundry installed with install.sh?"
require_root

if [ "$(env_value "$ENV_FILE" TOMEFOUNDRY_PLATFORM)" = "truenas" ]; then
    step "Remove the TrueNAS app"
    info "Open Apps > tomefoundry > Delete (or run: midclt call -j app.delete tomefoundry)."
else
    step "Stopping and removing containers"
    tf_compose "$DATA_ROOT" down
    ok "Containers removed"
fi

if [ "$PURGE" -eq 1 ]; then
    warn "This permanently deletes $DATA_ROOT, including the database, all images and all backups."
    read -r -p "Type DELETE to confirm: " answer </dev/tty
    [ "$answer" = "DELETE" ] || die "Not confirmed; data kept."
    rm -rf --one-file-system "$DATA_ROOT"
    ok "Deleted $DATA_ROOT"
else
    info "Data kept in $DATA_ROOT. Run with --purge to delete it."
fi
