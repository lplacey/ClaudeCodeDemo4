#!/usr/bin/env bash
# Shared helpers for the Tome Foundry Docker-edition scripts. Sourced, not run directly.

TF_SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TF_DEPLOY_DIR="$(cd "$TF_SCRIPT_DIR/.." && pwd)"
TF_MSSQL_UID=10001
TF_APP_UID=1654

if [ -t 1 ]; then
    TF_BOLD=$'\033[1m'; TF_RED=$'\033[31m'; TF_YELLOW=$'\033[33m'; TF_GREEN=$'\033[32m'; TF_RESET=$'\033[0m'
else
    TF_BOLD=""; TF_RED=""; TF_YELLOW=""; TF_GREEN=""; TF_RESET=""
fi

info() { printf '%s\n' "$*"; }
step() { printf '\n%s==> %s%s\n' "$TF_BOLD" "$*" "$TF_RESET"; }
ok()   { printf '%s✓%s %s\n' "$TF_GREEN" "$TF_RESET" "$*"; }
warn() { printf '%sWarning:%s %s\n' "$TF_YELLOW" "$TF_RESET" "$*" >&2; }
die()  { printf '%sError:%s %s\n' "$TF_RED" "$TF_RESET" "$*" >&2; exit 1; }

is_truenas() {
    command -v midclt >/dev/null 2>&1 || grep -qi truenas /etc/version 2>/dev/null
}

require_root() {
    [ "$(id -u)" -eq 0 ] || die "Run this script as root (for example with sudo)."
}

# Reads KEY from an env file without executing it.
env_value() {
    local file="$1" key="$2"
    sed -n "s/^${key}=//p" "$file" | tail -n 1
}

# Sets KEY=value in an env file, adding the line if needed.
set_env_value() {
    local file="$1" key="$2" value="$3"
    if grep -q "^${key}=" "$file"; then
        sed -i "s|^${key}=.*|${key}=${value}|" "$file"
    else
        printf '%s=%s\n' "$key" "$value" >> "$file"
    fi
}

# Runs docker compose for an installed generic-Linux instance.
tf_compose() {
    local root="$1"; shift
    docker compose --project-directory "$root" -f "$root/compose.yaml" --env-file "$root/.env" "$@"
}

# Waits until a compose service reports healthy (default 5 minutes).
wait_healthy() {
    local root="$1" service="$2" timeout="${3:-300}" id status waited=0
    while [ "$waited" -lt "$timeout" ]; do
        id="$(tf_compose "$root" ps -q "$service" 2>/dev/null || true)"
        if [ -n "$id" ]; then
            status="$(docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' "$id" 2>/dev/null || true)"
            [ "$status" = "healthy" ] && return 0
            [ "$status" = "unhealthy" ] && return 1
        fi
        sleep 5
        waited=$((waited + 5))
    done
    return 1
}
