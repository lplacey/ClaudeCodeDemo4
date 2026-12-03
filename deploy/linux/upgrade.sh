#!/usr/bin/env bash
# Upgrades a Tome Foundry Docker install to a new image version. Takes a backup first.
#
#   sudo ./upgrade.sh --version 0.2.0 [--data-root DIR] [--skip-backup]
#
# Database migrations run automatically when the new version starts.

set -euo pipefail
# shellcheck source=common.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

DATA_ROOT=""
VERSION=""
SKIP_BACKUP=0

while [ $# -gt 0 ]; do
    case "$1" in
        --data-root) DATA_ROOT="${2:?}"; shift 2 ;;
        --version) VERSION="${2:?}"; shift 2 ;;
        --skip-backup) SKIP_BACKUP=1; shift ;;
        -h|--help) sed -n '2,6p' "$0"; exit 0 ;;
        *) die "Unknown option: $1" ;;
    esac
done

[ -n "$DATA_ROOT" ] || { [ -f "$TF_DEPLOY_DIR/.env" ] && DATA_ROOT="$TF_DEPLOY_DIR"; } || true
[ -n "$DATA_ROOT" ] || die "Pass --data-root (the folder that contains Tome Foundry's .env)."
[ -n "$VERSION" ] || die "Pass --version, e.g. --version 0.2.0"
[[ "$VERSION" =~ ^[A-Za-z0-9._-]+$ ]] || die "Invalid version: $VERSION"
ENV_FILE="$DATA_ROOT/.env"
[ -f "$ENV_FILE" ] || die "$ENV_FILE not found. Was Tome Foundry installed with install.sh?"
require_root

PLATFORM="$(env_value "$ENV_FILE" TOMEFOUNDRY_PLATFORM)"
CURRENT="$(env_value "$ENV_FILE" TOMEFOUNDRY_VERSION)"
IMAGE="$(env_value "$ENV_FILE" TOMEFOUNDRY_IMAGE)"
info "Upgrading Tome Foundry from $CURRENT to $VERSION"

if [ "$SKIP_BACKUP" -eq 0 ]; then
    "$TF_SCRIPT_DIR/backup.sh" --data-root "$DATA_ROOT"
fi

if [ "$PLATFORM" = "truenas" ]; then
    set_env_value "$ENV_FILE" TOMEFOUNDRY_VERSION "$VERSION"
    step "Finish the upgrade in TrueNAS"
    info "Open Apps > tomefoundry > Edit, change the image line to:"
    info "  image: \"$IMAGE:$VERSION\""
    info "and save. TrueNAS pulls the new image and restarts the app."
    exit 0
fi

[ -f "$DATA_ROOT/compose.yaml" ] || die "$DATA_ROOT/compose.yaml not found."
set_env_value "$ENV_FILE" TOMEFOUNDRY_VERSION "$VERSION"
step "Pulling $IMAGE:$VERSION"
tf_compose "$DATA_ROOT" pull web
tf_compose "$DATA_ROOT" up -d
wait_healthy "$DATA_ROOT" web 300 || die "The new version did not become healthy. Roll back with: $0 --version $CURRENT --skip-backup"
ok "Tome Foundry $VERSION is running"
