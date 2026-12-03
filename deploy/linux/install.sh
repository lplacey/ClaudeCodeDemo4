#!/usr/bin/env bash
# Tome Foundry Docker-edition installer for TrueNAS SCALE and other x86-64 Linux hosts with Docker.
#
#   sudo ./install.sh                      interactive
#   sudo ./install.sh --yes --data-root /opt/tomefoundry --port 8080
#   ./install.sh --dry-run                 show what would happen without changing anything
#
# Run ./install.sh --help for all options.

set -euo pipefail
# shellcheck source=common.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

DATA_ROOT=""
PORT=""
VERSION=""
IMAGE="ghcr.io/OWNER/tomefoundry"
DEFAULT_VERSION="0.1.0"
HTTPS=""
DOMAIN=""
SA_PASSWORD=""
PLATFORM=""
TRUENAS_API=0
DRY_RUN=0
ASSUME_YES=0

usage() {
    cat <<'EOF'
Usage: install.sh [options]

  --data-root DIR      Folder for all Tome Foundry data (default /opt/tomefoundry, or /mnt/<pool>/apps/tomefoundry on TrueNAS)
  --port N             Host port for the web application (default 8080)
  --version V          Image version to install (default 0.1.0)
  --image NAME         Image repository (default ghcr.io/OWNER/tomefoundry)
  --https MODE         caddy = built-in automatic HTTPS, proxy = you have a reverse proxy, none = HTTP only (LAN)
  --domain NAME        Public domain name (required with --https caddy)
  --sa-password PW     SQL Server 'sa' password (default: generate a strong one)
  --platform P         truenas or linux (default: detected)
  --truenas-api        On TrueNAS, create the app through the middleware API instead of printing paste instructions (experimental)
  --dry-run            Print the checks, folders and rendered YAML without changing anything
  -y, --yes            Accept defaults without prompting
  -h, --help           Show this help
EOF
}

while [ $# -gt 0 ]; do
    case "$1" in
        --data-root) DATA_ROOT="${2:?}"; shift 2 ;;
        --port) PORT="${2:?}"; shift 2 ;;
        --version) VERSION="${2:?}"; shift 2 ;;
        --image) IMAGE="${2:?}"; shift 2 ;;
        --https) HTTPS="${2:?}"; shift 2 ;;
        --domain) DOMAIN="${2:?}"; shift 2 ;;
        --sa-password) SA_PASSWORD="${2:?}"; shift 2 ;;
        --platform) PLATFORM="${2:?}"; shift 2 ;;
        --truenas-api) TRUENAS_API=1; shift ;;
        --dry-run) DRY_RUN=1; shift ;;
        -y|--yes) ASSUME_YES=1; shift ;;
        -h|--help) usage; exit 0 ;;
        *) usage; die "Unknown option: $1" ;;
    esac
done

# In a dry run, problems are reported but don't stop the run.
problem() {
    if [ "$DRY_RUN" -eq 1 ]; then warn "$* (ignored in --dry-run)"; else die "$*"; fi
}

ask() {
    local prompt="$1" default="$2" answer=""
    if [ "$ASSUME_YES" -eq 1 ] || [ ! -r /dev/tty ]; then
        printf '%s\n' "$default"
        return
    fi
    read -r -p "$prompt [$default]: " answer </dev/tty || true
    printf '%s\n' "${answer:-$default}"
}

generate_password() {
    # Prefix guarantees upper case, lower case and a symbol; the random part adds letters and digits.
    printf 'Tf-%s\n' "$(LC_ALL=C tr -dc 'A-Za-z0-9' </dev/urandom | head -c 24)"
}

validate_password() {
    local p="$1" classes=0
    [ "${#p}" -ge 8 ] || return 1
    [[ "$p" =~ ^[A-Za-z0-9._@%+-]+$ ]] || return 1
    [[ "$p" =~ [A-Z] ]] && classes=$((classes + 1))
    [[ "$p" =~ [a-z] ]] && classes=$((classes + 1))
    [[ "$p" =~ [0-9] ]] && classes=$((classes + 1))
    [[ "$p" =~ [._@%+-] ]] && classes=$((classes + 1))
    [ "$classes" -ge 3 ]
}

truenas_default_root() {
    local pool=""
    if command -v midclt >/dev/null 2>&1 && command -v python3 >/dev/null 2>&1; then
        pool="$(midclt call pool.query 2>/dev/null | python3 -c 'import json,sys; p=json.load(sys.stdin); print(p[0]["name"] if p else "")' 2>/dev/null || true)"
    fi
    printf '/mnt/%s/apps/tomefoundry\n' "${pool:-tank}"
}

preflight() {
    step "Checking this machine"
    local arch mem_kb avail_kb parent
    arch="$(uname -m)"
    case "$arch" in
        x86_64|amd64) ok "CPU architecture: $arch" ;;
        *) problem "Tome Foundry needs an x86-64 machine (found $arch). SQL Server for Linux has no ARM build." ;;
    esac

    if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
        ok "Docker Engine with the Compose plugin: $(docker compose version --short 2>/dev/null || echo present)"
    elif [ "$PLATFORM" = "truenas" ] && [ "$TRUENAS_API" -eq 0 ]; then
        warn "Docker CLI not found; that's fine for pasting the YAML into the TrueNAS UI."
    else
        problem "Docker Engine and the 'docker compose' plugin are required (https://docs.docker.com/engine/install/)."
    fi

    if [ -r /proc/meminfo ]; then
        mem_kb="$(awk '/^MemTotal:/ {print $2}' /proc/meminfo)"
        if [ "$mem_kb" -lt 2097152 ]; then
            problem "SQL Server needs at least 2 GB of RAM (this machine has $((mem_kb / 1024)) MB)."
        elif [ "$mem_kb" -lt 4194304 ]; then
            warn "4 GB of RAM or more is recommended (this machine has $((mem_kb / 1024)) MB)."
        else
            ok "Memory: $((mem_kb / 1024)) MB"
        fi
    else
        warn "Could not read /proc/meminfo; make sure at least 2 GB of RAM is free for SQL Server."
    fi

    parent="$DATA_ROOT"
    while [ ! -d "$parent" ] && [ "$parent" != "/" ]; do parent="$(dirname "$parent")"; done
    avail_kb="$(df -Pk "$parent" 2>/dev/null | awk 'NR==2 {print $4}')"
    if [ -n "$avail_kb" ] && [ "$avail_kb" -lt 5242880 ]; then
        warn "Less than 5 GB free under $parent."
    elif [ -n "$avail_kb" ]; then
        ok "Free disk under $parent: $((avail_kb / 1048576)) GB"
    fi

    if command -v ss >/dev/null 2>&1 && ss -ltnH "sport = :$PORT" 2>/dev/null | grep -q .; then
        problem "Port $PORT is already in use. Choose another with --port."
    else
        ok "Port $PORT is free"
    fi

    if [ "$DRY_RUN" -eq 0 ]; then
        require_root
    fi
}

choose_settings() {
    step "Settings"
    if [ -z "$PLATFORM" ]; then
        if is_truenas; then PLATFORM="truenas"; else PLATFORM="linux"; fi
    fi
    [ "$PLATFORM" = "truenas" ] || [ "$PLATFORM" = "linux" ] || die "--platform must be truenas or linux."
    info "Platform: $PLATFORM"

    if [ -z "$DATA_ROOT" ]; then
        local suggested="/opt/tomefoundry"
        [ "$PLATFORM" = "truenas" ] && suggested="$(truenas_default_root)"
        DATA_ROOT="$(ask "Data folder" "$suggested")"
    fi
    [[ "$DATA_ROOT" = /* ]] || die "The data folder must be an absolute path."
    [[ "$DATA_ROOT" =~ ^[A-Za-z0-9._/-]+$ ]] || die "The data folder may only contain letters, digits and . _ - /"
    DATA_ROOT="${DATA_ROOT%/}"

    [ -n "$PORT" ] || PORT="$(ask "Web port" "8080")"
    [[ "$PORT" =~ ^[0-9]+$ ]] && [ "$PORT" -ge 1 ] && [ "$PORT" -le 65535 ] || die "Invalid port: $PORT"

    [ -n "$VERSION" ] || VERSION="$(ask "Tome Foundry version" "$DEFAULT_VERSION")"
    [[ "$VERSION" =~ ^[A-Za-z0-9._-]+$ ]] || die "Invalid version: $VERSION"
    if [[ "$IMAGE" == *OWNER* ]]; then
        problem "The image name is still the placeholder '$IMAGE'. Pass --image with the published image (e.g. ghcr.io/yourname/tomefoundry); release archives have this filled in."
    elif ! [[ "$IMAGE" =~ ^[a-z0-9._/:-]+$ ]]; then
        die "Invalid image name: $IMAGE (Docker image names are lower case)"
    fi

    if [ -z "$HTTPS" ]; then
        info "How should HTTPS be handled?"
        info "  caddy  built-in automatic HTTPS (needs a domain that points here, ports 80/443 open)"
        info "  proxy  I already have a reverse proxy in front of this server"
        info "  none   HTTP only, for a trusted home or office network"
        HTTPS="$(ask "HTTPS" "none")"
    fi
    case "$HTTPS" in
        caddy)
            [ -n "$DOMAIN" ] || DOMAIN="$(ask "Domain name" "")"
            [[ "$DOMAIN" =~ ^[A-Za-z0-9.-]+$ ]] || die "--https caddy needs a valid --domain."
            ;;
        proxy|none) ;;
        *) die "--https must be caddy, proxy or none." ;;
    esac
    [ "$HTTPS" = "none" ] && warn "HTTP only: don't expose this port to the internet. Sign-in arrives in Phase 1.8 and needs HTTPS outside a trusted network."

    if [ -z "$SA_PASSWORD" ]; then
        SA_PASSWORD="$(generate_password)"
        ok "Generated a SQL Server password (saved to $DATA_ROOT/.env, readable by root only)"
    fi
    validate_password "$SA_PASSWORD" || die "The SQL Server password needs 8+ characters, three of upper/lower/digits/symbols, and only letters, digits and - _ . @ % +"
}

run() {
    if [ "$DRY_RUN" -eq 1 ]; then printf '  [dry-run] %s\n' "$*"; else "$@"; fi
}

create_folders() {
    step "Creating data folders under $DATA_ROOT"
    local dirs=(mssql media index keys backups scripts)
    [ "$HTTPS" = "caddy" ] && dirs+=(caddy/data caddy/config)
    for d in "${dirs[@]}"; do run mkdir -p "$DATA_ROOT/$d"; done
    run chown -R "$TF_MSSQL_UID:0" "$DATA_ROOT/mssql"
    run chown -R "$TF_APP_UID:$TF_APP_UID" "$DATA_ROOT/media" "$DATA_ROOT/index" "$DATA_ROOT/keys" "$DATA_ROOT/backups"
    run chmod 700 "$DATA_ROOT/keys"
    ok "mssql owned by UID $TF_MSSQL_UID; media, index, keys, backups owned by UID $TF_APP_UID"
}

# Writes the settings file used by compose (generic Linux) and by the backup/upgrade scripts (both platforms).
write_env() {
    local target="$1" project="tomefoundry"
    [ "$PLATFORM" = "truenas" ] && project="ix-tomefoundry"
    (
        umask 077
        {
            printf '# Tome Foundry settings written by install.sh on %s. Keep private.\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
            printf 'TOMEFOUNDRY_PLATFORM=%s\n' "$PLATFORM"
            printf 'TOMEFOUNDRY_COMPOSE_PROJECT=%s\n' "$project"
            printf 'TOMEFOUNDRY_DATA_ROOT=%s\n' "$DATA_ROOT"
            printf 'TOMEFOUNDRY_IMAGE=%s\n' "$IMAGE"
            printf 'TOMEFOUNDRY_VERSION=%s\n' "$VERSION"
            printf 'TOMEFOUNDRY_PORT=%s\n' "$PORT"
            printf 'MSSQL_SA_PASSWORD=%s\n' "$SA_PASSWORD"
            if [ "$HTTPS" = "caddy" ]; then
                printf 'COMPOSE_PROFILES=https\n'
                printf 'TOMEFOUNDRY_DOMAIN=%s\n' "$DOMAIN"
            fi
        } > "$target"
    )
}

# Enables the optional Caddy block in the TrueNAS template by removing its "#HTTPS# " prefix.
enable_https_block() {
    if [ "$HTTPS" = "caddy" ]; then sed 's/^#HTTPS# //'; else cat; fi
}

render_truenas_yaml() {
    local source="$TF_DEPLOY_DIR/truenas/tomefoundry.yaml" target="$1"
    [ -f "$source" ] || die "Template not found: $source"
    {
        printf '# Tome Foundry %s for TrueNAS SCALE, generated by install.sh on %s.\n' "$VERSION" "$(date -u +%Y-%m-%d)"
        printf '# Paste into Apps > Discover Apps > Install via YAML (app name: tomefoundry). Contains the SQL password: keep private.\n\n'
        sed -n '/^services:/,$p' "$source"
    } | sed -e "s|CHANGE_ME_DATA_ROOT|$DATA_ROOT|g" \
        -e "s|CHANGE_ME_SA_PASSWORD|$SA_PASSWORD|g" \
        -e "s|ghcr.io/OWNER/tomefoundry:CHANGE_ME_VERSION|$IMAGE:$VERSION|g" \
        -e "s|CHANGE_ME_PORT|$PORT|g" \
        -e "s|CHANGE_ME_DOMAIN|$DOMAIN|g" \
        | enable_https_block > "$target"
}

mask() { sed "s|$SA_PASSWORD|********|g"; }

install_generic() {
    step "Installing with Docker Compose"
    local compose_source="$TF_DEPLOY_DIR/compose/compose.yaml"
    [ -f "$compose_source" ] || die "Template not found: $compose_source"

    if [ "$DRY_RUN" -eq 1 ]; then
        local tmp; tmp="$(mktemp)"
        write_env "$tmp"
        info "  [dry-run] would write $DATA_ROOT/.env (mode 600):"
        mask < "$tmp" | sed 's/^/      /'
        rm -f "$tmp"
        info "  [dry-run] would copy compose.yaml and the maintenance scripts to $DATA_ROOT"
        info "  [dry-run] would run: docker compose pull && docker compose up -d, then wait for both containers to be healthy"
        return
    fi

    cp "$compose_source" "$DATA_ROOT/compose.yaml"
    write_env "$DATA_ROOT/.env"
    cp "$TF_SCRIPT_DIR"/{common.sh,backup.sh,upgrade.sh,uninstall.sh} "$DATA_ROOT/scripts/"
    chmod 755 "$DATA_ROOT/scripts/"*.sh

    tf_compose "$DATA_ROOT" pull
    tf_compose "$DATA_ROOT" up -d
    info "Waiting for SQL Server and Tome Foundry to become healthy (first start can take a few minutes)…"
    wait_healthy "$DATA_ROOT" mssql 300 || die "SQL Server did not become healthy. See: docker compose --project-directory $DATA_ROOT logs mssql"
    ok "SQL Server is healthy"
    wait_healthy "$DATA_ROOT" web 300 || die "Tome Foundry did not become healthy. See: docker compose --project-directory $DATA_ROOT logs web"
    ok "Tome Foundry is healthy"
}

install_truenas() {
    step "Preparing the TrueNAS app"
    local filled="$DATA_ROOT/tomefoundry-truenas.yaml"
    if [ "$DRY_RUN" -eq 1 ]; then
        local tmp; tmp="$(mktemp)"
        render_truenas_yaml "$tmp"
        info "  [dry-run] would write $filled (mode 600):"
        mask < "$tmp" | sed 's/^/      /'
        rm -f "$tmp"
        return
    fi

    ( umask 077; render_truenas_yaml "$filled" )
    write_env "$DATA_ROOT/.env"
    cp "$TF_SCRIPT_DIR"/{common.sh,backup.sh,upgrade.sh,uninstall.sh} "$DATA_ROOT/scripts/"
    chmod 755 "$DATA_ROOT/scripts/"*.sh
    ok "Completed YAML written to $filled"

    if [ "$TRUENAS_API" -eq 1 ]; then
        command -v midclt >/dev/null 2>&1 && command -v python3 >/dev/null 2>&1 || die "--truenas-api needs midclt and python3."
        local payload
        payload="$(python3 -c 'import json,sys; print(json.dumps({"app_name": "tomefoundry", "custom_app": True, "custom_compose_config_string": open(sys.argv[1]).read()}))' "$filled")"
        midclt call -j app.create "$payload" >/dev/null || die "TrueNAS could not create the app. Paste $filled into Apps > Discover Apps > ⋮ > Install via YAML instead."
        ok "TrueNAS app 'tomefoundry' created; it appears under Apps."
    else
        info ""
        info "Next: in the TrueNAS web UI open Apps > Discover Apps > ⋮ > Install via YAML,"
        info "name the app 'tomefoundry' and paste the contents of:"
        info "  $filled"
        info "(view it with: sudo cat $filled)"
    fi
}

summary() {
    local host
    host="$(hostname -I 2>/dev/null | awk '{print $1}' || true)"
    step "Done"
    if [ "$HTTPS" = "caddy" ]; then
        info "Address:      https://$DOMAIN"
    else
        info "Address:      http://${host:-localhost}:$PORT"
    fi
    info "Data folder:  $DATA_ROOT  (images in $DATA_ROOT/media)"
    info "Settings:     $DATA_ROOT/.env  (contains the SQL Server password; root only)"
    info "Maintenance:  $DATA_ROOT/scripts/backup.sh, upgrade.sh, uninstall.sh"
}

choose_settings
preflight
create_folders
if [ "$PLATFORM" = "truenas" ]; then install_truenas; else install_generic; fi
summary
