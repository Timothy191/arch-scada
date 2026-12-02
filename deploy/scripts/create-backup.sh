#!/usr/bin/env bash
# ==============================================================================
# Arch SCADA - Automated Database & Configuration Backup Producer Script
# ==============================================================================
# Generates timestamped PostgreSQL dump (archscada_historian_<YYYYMMDD_HHMMSS>.sql.gz),
# SQLite fallback database backup (if present), and control audit JSONL copy plus its chain anchor
# (.head, if present) with SHA-256 checksums in ${ARCHSCADA_BACKUP_DIR:-/var/backups/archscada}.
# The anchor is archived because it is the only evidence that detects a truncated audit tail.
# Includes an isolated end-to-end --self-test mode validated by verify-backup.sh.
#
# Usage:
#   ./deploy/scripts/create-backup.sh [--backup-dir /var/backups/archscada]
#   ./deploy/scripts/create-backup.sh --self-test
# ==============================================================================

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=deploy/scripts/audit-chain-fixture.sh
source "${SCRIPT_DIR}/audit-chain-fixture.sh"
BACKUP_DIR="${ARCHSCADA_BACKUP_DIR:-/var/backups/archscada}"
DATA_DIR="${ARCHSCADA_DATA_DIR:-/var/lib/archscada}"
LOG_DIR="${ARCHSCADA_LOG_DIR:-/var/log/archscada}"
PGHOST_WAS_SET="${PGHOST+1}"
PGPORT_WAS_SET="${PGPORT+1}"
PGHOST="${PGHOST:-localhost}"
PGPORT="${PGPORT:-${ARCHSCADA_PGPORT:-5432}}"
PGDATABASE="${PGDATABASE:-archscada_historian}"
PGUSER="${PGUSER:-archscada}"
PG_CONTAINER="${ARCHSCADA_PG_CONTAINER:-archscada-historian-pg}"
SELF_TEST=0

usage() {
    cat <<EOF
Usage: $(basename "$0") [OPTIONS]

Options:
  --backup-dir <path>  Target directory for backups (default: ${BACKUP_DIR})
  --data-dir <path>    Data directory containing SQLite DBs (default: ${DATA_DIR})
  --log-dir <path>     Log directory containing audit logs (default: ${LOG_DIR})
  --self-test          Run an isolated temporary backup generation and verification self-test
  -h, --help           Show this help message
EOF
}

log_info() {
    printf '[%s] [INFO] %s\n' "$(date -u +'%Y-%m-%dT%H:%M:%SZ')" "$*"
}

log_warn() {
    printf '[%s] [WARN] %s\n' "$(date -u +'%Y-%m-%dT%H:%M:%SZ')" "$*" >&2
}

log_error() {
    printf '[%s] [ERROR] %s\n' "$(date -u +'%Y-%m-%dT%H:%M:%SZ')" "$*" >&2
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --backup-dir)
            BACKUP_DIR="$2"
            shift 2
            ;;
        --data-dir)
            DATA_DIR="$2"
            shift 2
            ;;
        --log-dir)
            LOG_DIR="$2"
            shift 2
            ;;
        --self-test)
            SELF_TEST=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            log_error "Unknown argument: $1"
            usage
            exit 2
            ;;
    esac
done

generate_checksum() {
    local target_file="$1"
    (
        cd "$(dirname "${target_file}")"
        sha256sum "$(basename "${target_file}")" > "$(basename "${target_file}").sha256"
    )
}

run_self_test() {
    local tmp_dir
    tmp_dir="$(mktemp -d -t archscada-backup-producer-selftest-XXXXXX)"
    trap 'rm -rf "${tmp_dir:-}"' EXIT INT TERM RETURN

    log_info "Running isolated backup producer self-test in ${tmp_dir}"

    local timestamp
    timestamp="$(date -u +'%Y%m%d_%H%M%S')"

    # 1. Mock PostgreSQL dump with valid header
    local pg_sql="${tmp_dir}/archscada_historian_${timestamp}.sql"
    cat > "${pg_sql}" <<'EOSQL'
-- PostgreSQL database dump
-- Arch SCADA Historian Automated Backup Self-Test
BEGIN;
CREATE TABLE IF NOT EXISTS telemetry_archive (
    tag_id TEXT NOT NULL,
    recorded_at TIMESTAMPTZ NOT NULL,
    val DOUBLE PRECISION NOT NULL
);
INSERT INTO telemetry_archive (tag_id, recorded_at, val)
VALUES ('CHPP_ROM_FEED_RATE', NOW(), 1250.5);
COMMIT;
EOSQL
    gzip -9f "${pg_sql}"
    local pg_gz="${pg_sql}.gz"
    generate_checksum "${pg_gz}"
    log_info "Generated mock PostgreSQL dump: $(basename "${pg_gz}") and $(basename "${pg_gz}").sha256"

    # 2. Mock SQLite fallback database
    local sqlite_db="${tmp_dir}/archscada_fallback_${timestamp}.db"
    if command -v sqlite3 >/dev/null 2>&1; then
        sqlite3 "${sqlite_db}" <<'EOSQLITE'
CREATE TABLE IF NOT EXISTS telemetry_cache (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    tag_id TEXT NOT NULL,
    val REAL NOT NULL
);
INSERT INTO telemetry_cache (tag_id, val) VALUES ('CHPP_MILL_CURRENT', 48.2);
EOSQLITE
    else
        printf 'SQLite format 3\000\004\000\001\001\000@  \000\000\000\001' > "${sqlite_db}"
    fi
    generate_checksum "${sqlite_db}"
    log_info "Generated mock SQLite backup: $(basename "${sqlite_db}") and $(basename "${sqlite_db}").sha256"

    # 3. Mock control audit JSONL copy, chained the way ControlAuditLogger writes it so the
    #    verification pass in verify-backup.sh has something real to reject or accept.
    local audit_jsonl="${tmp_dir}/archscada_control_audit_${timestamp}.jsonl"
    make_mock_chain "${audit_jsonl}" 2
    generate_checksum "${audit_jsonl}"
    generate_checksum "${audit_jsonl}.head"
    log_info "Generated mock control audit log: $(basename "${audit_jsonl}"), $(basename "${audit_jsonl}.head") and checksums"

    # 4. Locate verify-backup.sh
    local verify_script=""
    if [[ -x "${SCRIPT_DIR}/verify-backup.sh" ]]; then
        verify_script="${SCRIPT_DIR}/verify-backup.sh"
    elif [[ -x "./deploy/scripts/verify-backup.sh" ]]; then
        verify_script="./deploy/scripts/verify-backup.sh"
    elif [[ -x "/opt/archscada/deploy/scripts/verify-backup.sh" ]]; then
        verify_script="/opt/archscada/deploy/scripts/verify-backup.sh"
    else
        log_error "Could not locate verify-backup.sh executable"
        return 1
    fi

    log_info "Executing validation via ${verify_script} --backup-dir ${tmp_dir}"
    # The fixture chain is linked in shell, so its digests are not the ones ControlAuditLogger.ComputeHash
    # produces; re-derivation is exercised by the C# tests and by verifying real archives instead.
    "${verify_script}" --backup-dir "${tmp_dir}" --no-audit-verifier

    log_info "Backup producer self-test completed successfully."
}

create_production_backup() {
    log_info "Initiating Arch SCADA production backup to ${BACKUP_DIR}"
    mkdir -p "${BACKUP_DIR}"

    local timestamp
    timestamp="$(date -u +'%Y%m%d_%H%M%S')"
    local backed_up_any=0

    # 1. PostgreSQL Database Dump
    local pg_backup="${BACKUP_DIR}/archscada_historian_${timestamp}.sql.gz"
    local pg_tmp="${pg_backup}.tmp"
    local pg_container_running=0
    if command -v docker >/dev/null 2>&1 && [[ -n "$(docker ps -q --filter "name=^${PG_CONTAINER}$" --filter "status=running" 2>/dev/null || true)" ]]; then
        pg_container_running=1
    fi

    local pg_dumped=0

    # provision-postgres.sh may place the historian on an alternate port. Without an explicit
    # override, read the port the container actually publishes rather than guessing 5432, hitting an
    # unrelated server, and skipping the dump.
    if [[ -z "${PGPORT_WAS_SET}" && -z "${ARCHSCADA_PGPORT:-}" && "${pg_container_running}" -eq 1 ]] &&
        command -v docker >/dev/null 2>&1; then
        local published_port
        published_port="$(docker port "${PG_CONTAINER}" 5432/tcp 2>/dev/null | head -n 1 | sed 's/.*://')"
        if [[ -n "${published_port}" ]]; then
            PGPORT="${published_port}"
            log_info "Historian port resolved from container ${PG_CONTAINER}: ${PGPORT}"
        fi
    fi

    local pg_err="${pg_tmp}.err"
    if command -v pg_dump >/dev/null 2>&1 && pg_isready -h "${PGHOST}" -p "${PGPORT}" >/dev/null 2>&1; then
        # Avoid hitting an unrelated server on default port 5432 when archscada-historian-pg is running
        if [[ -n "${PGHOST_WAS_SET}" || -n "${PGPORT_WAS_SET}" || -n "${ARCHSCADA_PGPORT:-}" || "${pg_container_running}" -eq 0 ]]; then
            log_info "Creating PostgreSQL dump for database '${PGDATABASE}' via host pg_dump (${PGHOST}:${PGPORT})"
            if pg_dump -h "${PGHOST}" -p "${PGPORT}" -U "${PGUSER}" -d "${PGDATABASE}" --clean --if-exists > "${pg_tmp}" 2>"${pg_err}"; then
                rm -f "${pg_err}"
                gzip -9f "${pg_tmp}"
                mv -f "${pg_tmp}.gz" "${pg_backup}"
                generate_checksum "${pg_backup}"
                log_info "PostgreSQL backup created: ${pg_backup}"
                backed_up_any=1
                pg_dumped=1
            else
                local dump_reason
                dump_reason="$(tail -n 3 "${pg_err}" 2>/dev/null | tr '\n' ' ')"
                rm -f "${pg_tmp}" "${pg_tmp}.gz" "${pg_err}"
                log_warn "Host pg_dump failed against ${PGHOST}:${PGPORT}: ${dump_reason:-no diagnostics captured}; checking container fallback"
            fi
        fi
    fi

    if (( pg_dumped == 0 )) && (( pg_container_running == 1 )); then
        if docker exec "${PG_CONTAINER}" pg_isready -U "${PGUSER}" -d "${PGDATABASE}" >/dev/null 2>&1; then
            log_info "Creating PostgreSQL dump for database '${PGDATABASE}' via docker exec ${PG_CONTAINER}"
            if docker exec "${PG_CONTAINER}" pg_dump -U "${PGUSER}" -d "${PGDATABASE}" --clean --if-exists > "${pg_tmp}" 2>"${pg_err}"; then
                rm -f "${pg_err}"
                gzip -9f "${pg_tmp}"
                mv -f "${pg_tmp}.gz" "${pg_backup}"
                generate_checksum "${pg_backup}"
                log_info "PostgreSQL backup created: ${pg_backup}"
                backed_up_any=1
                pg_dumped=1
            else
                local container_dump_reason
                container_dump_reason="$(tail -n 3 "${pg_err}" 2>/dev/null | tr '\n' ' ')"
                rm -f "${pg_tmp}" "${pg_tmp}.gz" "${pg_err}"
                log_error "docker exec pg_dump failed in container ${PG_CONTAINER}: ${container_dump_reason:-no diagnostics captured}"
                return 1
            fi
        fi
    fi

    if (( pg_dumped == 0 )); then
        if (( pg_container_running == 1 )); then
            # A running historian that produced nothing is a backup failure, not a soft path: the
            # unit reports Result=success and the gap stays invisible until a restore is attempted.
            log_error "Historian container ${PG_CONTAINER} is running but no PostgreSQL dump was produced (${PGHOST}:${PGPORT})"
            return 1
        fi
        log_warn "No PostgreSQL data in this backup: ${PGHOST}:${PGPORT} is not reachable and container ${PG_CONTAINER} is not running"
    fi

    # 2. SQLite Fallback Database Backup (if present)
    local sqlite_candidates=(
        "${DATA_DIR}/archscada.db"
        "${DATA_DIR}/historian.db"
        "${DATA_DIR}/archscada_fallback.db"
        "${DATA_DIR}/fallback.sqlite"
    )
    for src_db in "${sqlite_candidates[@]}"; do
        if [[ -f "${src_db}" ]]; then
            local sqlite_backup="${BACKUP_DIR}/archscada_fallback_${timestamp}.db"
            log_info "Found SQLite database at ${src_db}; creating backup at ${sqlite_backup}"
            if command -v sqlite3 >/dev/null 2>&1; then
                sqlite3 -readonly "${src_db}" ".backup '${sqlite_backup}'"
            else
                cp "${src_db}" "${sqlite_backup}"
            fi
            generate_checksum "${sqlite_backup}"
            log_info "SQLite backup created: ${sqlite_backup}"
            backed_up_any=1
            break
        fi
    done

    # 3. Control Audit Log Backup (if present)
    local audit_candidates=(
        "${LOG_DIR}/control_audit.jsonl"
        "${DATA_DIR}/control_audit.jsonl"
        "${LOG_DIR}/audit.jsonl"
    )
    for src_audit in "${audit_candidates[@]}"; do
        if [[ -f "${src_audit}" ]]; then
            local audit_backup="${BACKUP_DIR}/archscada_control_audit_${timestamp}.jsonl"
            log_info "Found control audit log at ${src_audit}; copying to ${audit_backup}"
            cp "${src_audit}" "${audit_backup}"
            generate_checksum "${audit_backup}"
            # The chain anchor is what makes tail truncation detectable off-host, so a backup without it
            # can only prove the surviving prefix is self-consistent.
            if [[ -f "${src_audit}.head" ]]; then
                cp "${src_audit}.head" "${audit_backup}.head"
                generate_checksum "${audit_backup}.head"
            else
                log_warn "Audit log ${src_audit} has no ${src_audit}.head anchor; this backup cannot detect tail truncation"
            fi
            log_info "Control audit backup created: ${audit_backup}"
            break
        fi
    done

    if (( backed_up_any == 0 )); then
        log_error "No database backup could be created (neither reachable PostgreSQL nor SQLite database found in ${DATA_DIR})"
        return 1
    fi

    log_info "Arch SCADA backup generation completed successfully in ${BACKUP_DIR}"
}

if (( SELF_TEST == 1 )); then
    run_self_test
    exit 0
fi

create_production_backup
exit 0
