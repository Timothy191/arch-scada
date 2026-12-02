#!/usr/bin/env bash
# ==============================================================================
# Arch SCADA - Production Database & Configuration Backup Verification Script
# ==============================================================================
# Verifies backup presence, freshness, non-zero size, mandatory SHA-256 checksum sidecars,
# PostgreSQL dump catalog integrity (pg_restore --list / gzip -t), SQLite fallback database
# integrity (PRAGMA integrity_check), and control audit log continuity: every entry links to the
# previous one back to GENESIS and the archived .head anchor agrees with the entry count and head
# hash. Set ARCHSCADA_AUDIT_VERIFIER to an ArchScada.Desktop binary to additionally re-derive each
# entry's SHA-256 (`--verify-audit`), which is the only check that detects a field edited without
# re-chaining.
#
# Usage:
#   ./deploy/scripts/verify-backup.sh [--backup-dir /var/backups/archscada] [--max-age-hours 26]
#   ./deploy/scripts/verify-backup.sh --self-test
#   ARCHSCADA_AUDIT_VERIFIER=/path/to/ArchScada.Desktop ./deploy/scripts/verify-backup.sh
# ==============================================================================

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=deploy/scripts/audit-chain-fixture.sh
source "${SCRIPT_DIR}/audit-chain-fixture.sh"

BACKUP_DIR="${ARCHSCADA_BACKUP_DIR:-/var/backups/archscada}"
MAX_AGE_HOURS="${ARCHSCADA_BACKUP_MAX_AGE_HOURS:-26}"
PG_CONTAINER="${ARCHSCADA_PG_CONTAINER:-archscada-historian-pg}"
AUDIT_VERIFIER="${ARCHSCADA_AUDIT_VERIFIER:-}"
AUDIT_VERIFIER_TIMEOUT="${ARCHSCADA_AUDIT_VERIFIER_TIMEOUT:-120}"
SKIP_AUDIT_VERIFIER=0
SELF_TEST=0

usage() {
    cat <<EOF
Usage: $(basename "$0") [OPTIONS]

Options:
  --backup-dir <path>      Directory containing Arch SCADA backups (default: ${BACKUP_DIR})
  --max-age-hours <hours>  Maximum allowed age of latest backup in hours (default: ${MAX_AGE_HOURS})
  --self-test              Run an isolated temporary backup verification self-test
  --no-audit-verifier      Skip ArchScada.Desktop hash re-derivation (linkage + anchor checks only)
  -h, --help               Show this help message
EOF
}

log_info() {
    printf '[%s] [INFO] %s\n' "$(date -u +'%Y-%m-%dT%H:%M:%SZ')" "$*"
}

log_error() {
    printf '[%s] [ERROR] %s\n' "$(date -u +'%Y-%m-%dT%H:%M:%SZ')" "$*" >&2
}

log_warn() {
    printf '[%s] [WARN] %s\n' "$(date -u +'%Y-%m-%dT%H:%M:%SZ')" "$*" >&2
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --backup-dir)
            BACKUP_DIR="$2"
            shift 2
            ;;
        --max-age-hours)
            MAX_AGE_HOURS="$2"
            shift 2
            ;;
        --self-test)
            SELF_TEST=1
            shift
            ;;
        --no-audit-verifier)
            AUDIT_VERIFIER=""
            SKIP_AUDIT_VERIFIER=1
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

verify_checksum() {
    local file_path="$1"
    local sha_file="${file_path}.sha256"

    # The producer always writes the sidecar, so an absent one means the backup is incomplete or its
    # integrity evidence was removed. Printing the digest and passing would certify what was never checked.
    if [[ ! -f "${sha_file}" ]]; then
        log_error "Missing checksum sidecar ${sha_file} (actual digest: $(sha256sum "${file_path}" | awk '{print $1}'))"
        return 1
    fi

    log_info "Verifying SHA-256 checksum for $(basename "${file_path}")"
    (
        cd "$(dirname "${file_path}")"
        sha256sum --status -c "$(basename "${sha_file}")"
    ) || {
        log_error "SHA-256 mismatch for ${file_path}"
        return 1
    }
}

verify_freshness_and_size() {
    local file_path="$1"
    local max_age_seconds=$(( MAX_AGE_HOURS * 3600 ))

    if [[ ! -s "${file_path}" ]]; then
        log_error "Backup artifact is missing or empty: ${file_path}"
        return 1
    fi

    local now_epoch file_epoch age_seconds
    now_epoch="$(date +%s)"
    file_epoch="$(stat -c %Y "${file_path}")"
    age_seconds=$(( now_epoch - file_epoch ))

    if (( age_seconds > max_age_seconds )); then
        log_error "Backup artifact ${file_path} is stale (age: ${age_seconds}s > max: ${max_age_seconds}s)"
        return 1
    fi

    log_info "Freshness OK for $(basename "${file_path}") (age: ${age_seconds}s, size: $(stat -c %s "${file_path}") bytes)"
}

verify_postgres_backup() {
    local pg_backup="$1"
    verify_freshness_and_size "${pg_backup}" || return 1
    verify_checksum "${pg_backup}" || return 1

    case "${pg_backup}" in
        *.dump|*.backup|*.pgdump)
            if command -v pg_restore >/dev/null 2>&1; then
                log_info "Validating PostgreSQL custom dump TOC via pg_restore --list"
                pg_restore --list "${pg_backup}" >/dev/null
            elif command -v docker >/dev/null 2>&1 && [[ -n "$(docker ps -q --filter "name=^${PG_CONTAINER}$" --filter "status=running" 2>/dev/null || true)" ]]; then
                log_info "Validating PostgreSQL custom dump TOC via docker exec ${PG_CONTAINER} pg_restore --list"
                docker exec -i "${PG_CONTAINER}" pg_restore --list < "${pg_backup}" >/dev/null
            else
                log_info "pg_restore not installed; verifying PostgreSQL dump header signature"
                head -c 5 "${pg_backup}" | grep -q "PGDMP" || {
                    log_error "Invalid PostgreSQL custom dump header in ${pg_backup}"
                    return 1
                }
            fi
            ;;
        *.sql.gz)
            log_info "Testing gzip archive integrity and SQL header for $(basename "${pg_backup}")"
            gzip -t "${pg_backup}"
            gzip -dc "${pg_backup}" | head -n 50 | grep -Eiq "(PostgreSQL database dump|CREATE TABLE|BEGIN)" || {
                log_error "SQL dump header validation failed for ${pg_backup}"
                return 1
            }
            ;;
        *.sql)
            grep -Eiq "(PostgreSQL database dump|CREATE TABLE|BEGIN)" "${pg_backup}" || {
                log_error "SQL dump validation failed for ${pg_backup}"
                return 1
            }
            ;;
        *)
            log_error "Unrecognized PostgreSQL backup extension: ${pg_backup}"
            return 1
            ;;
    esac

    log_info "PostgreSQL backup verified successfully: ${pg_backup}"
}

verify_sqlite_backup() {
    local sqlite_backup="$1"
    verify_freshness_and_size "${sqlite_backup}" || return 1
    verify_checksum "${sqlite_backup}" || return 1

    if command -v sqlite3 >/dev/null 2>&1; then
        log_info "Running SQLite PRAGMA integrity_check on $(basename "${sqlite_backup}")"
        local integrity_result
        integrity_result="$(sqlite3 -readonly "${sqlite_backup}" "PRAGMA integrity_check;")"
        if [[ "${integrity_result}" != "ok" ]]; then
            log_error "SQLite integrity_check failed for ${sqlite_backup}: ${integrity_result}"
            return 1
        fi
    else
        head -c 16 "${sqlite_backup}" | grep -q "SQLite format 3" || {
            log_error "Invalid SQLite header signature in ${sqlite_backup}"
            return 1
        }
    fi

    log_info "SQLite fallback backup verified successfully: ${sqlite_backup}"
}

audit_verifier_supports_flag() {
    local verifier="$1"
    if ! command -v timeout >/dev/null 2>&1; then
        log_warn "timeout(1) unavailable; skipping the verifier capability probe and relying on shell checks"
        return 1
    fi

    # An installed Desktop build older than this flag does not recognize --verify-audit and falls through
    # to the desktop lifetime, which hangs a backup timer instead of reporting anything. Probing with no
    # path expects the usage exit (2) before ever handing it a real archive.
    local probe status=0
    probe="$(env -u DISPLAY -u WAYLAND_DISPLAY timeout -k 5 30 "${verifier}" --verify-audit 2>&1)" || status=$?
    if (( status == 2 )) && grep -q -- "--verify-audit" <<<"${probe}"; then
        return 0
    fi

    log_warn "Verifier ${verifier} does not implement --verify-audit (probe exit ${status}); falling back to linkage and anchor checks. Update the installed Desktop build for hash re-derivation."
    return 1
}

resolve_audit_verifier() {
    if (( SKIP_AUDIT_VERIFIER == 1 )); then
        log_info "Audit hash re-derivation skipped (--no-audit-verifier): checking GENESIS linkage and anchor agreement only"
        return 0
    fi

    if [[ -n "${AUDIT_VERIFIER}" ]]; then
        if [[ ! -x "${AUDIT_VERIFIER}" ]]; then
            log_error "ARCHSCADA_AUDIT_VERIFIER is set but not executable: ${AUDIT_VERIFIER}"
            return 1
        fi
        if audit_verifier_supports_flag "${AUDIT_VERIFIER}"; then
            log_info "Audit hash re-derivation via configured verifier: ${AUDIT_VERIFIER}"
        else
            AUDIT_VERIFIER=""
        fi
        return 0
    fi

    # Auto-discovery keeps production backups hash-verified without extra configuration, while a
    # missing verifier is reported instead of passing silently as a full check.
    local candidates=(
        "${HOME}/.local/share/archscada/ArchScada.Desktop/ArchScada.Desktop"
        "${SCRIPT_DIR}/../../ArchScada/ArchScada.Desktop/bin/Release/net10.0/ArchScada.Desktop"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -x "${candidate}" ]] && audit_verifier_supports_flag "${candidate}"; then
            AUDIT_VERIFIER="${candidate}"
            log_info "Audit hash re-derivation via discovered verifier: ${AUDIT_VERIFIER}"
            return 0
        fi
    done

    log_warn "No ArchScada.Desktop verifier supporting --verify-audit found: audit entries are checked for GENESIS linkage and anchor agreement only. Edited fields inside a still-linked chain need ARCHSCADA_AUDIT_VERIFIER (or an up-to-date Desktop build) to be detected."
}

verify_audit_backup() {
    local audit_backup="$1"
    verify_freshness_and_size "${audit_backup}" || return 1
    verify_checksum "${audit_backup}" || return 1

    if [[ -n "${AUDIT_VERIFIER}" ]]; then
        log_info "Re-deriving audit hash chain via ${AUDIT_VERIFIER}"
        env -u DISPLAY -u WAYLAND_DISPLAY timeout -k 10 "${AUDIT_VERIFIER_TIMEOUT}" "${AUDIT_VERIFIER}" --verify-audit "${audit_backup}" || {
            log_error "Audit hash chain re-derivation failed for ${audit_backup} (exit $? within ${AUDIT_VERIFIER_TIMEOUT}s)"
            return 1
        }
        log_info "Control audit backup verified successfully: ${audit_backup}"
        return 0
    fi

    if ! command -v python3 >/dev/null 2>&1; then
        # Without a verifier this script cannot check the chain at all, and reporting success would
        # certify an audit archive nobody examined.
        log_error "Cannot verify audit chain: python3 is required, or set ARCHSCADA_AUDIT_VERIFIER to an 'ArchScada.Desktop' binary for full hash re-derivation"
        return 1
    fi

    local chain_report
    chain_report="$(
        python3 - "${audit_backup}" <<'PYEOF'
import json, sys

path = sys.argv[1]
expected = "GENESIS"
count = 0
last_hash = ""

with open(path, encoding="utf-8") as handle:
    for lineno, raw in enumerate(handle, 1):
        line = raw.strip()
        if not line:
            continue
        try:
            entry = json.loads(line)
        except json.JSONDecodeError as exc:
            print(f"Corrupt audit JSON at line {lineno}: {exc}", file=sys.stderr)
            sys.exit(1)
        for field in ("auditId", "timestamp", "previousHash", "hash"):
            if field not in entry:
                print(f"Audit line {lineno} is missing required field '{field}'", file=sys.stderr)
                sys.exit(1)
        if entry["previousHash"] != expected:
            print(
                f"Broken audit hash chain at line {lineno}: expected '{expected}', "
                f"found '{entry['previousHash']}'",
                file=sys.stderr,
            )
            sys.exit(1)
        digest = entry["hash"]
        if len(digest) != 64 or any(ch not in "0123456789abcdef" for ch in digest):
            print(f"Audit line {lineno} hash is not a lowercase SHA-256 digest: {digest!r}", file=sys.stderr)
            sys.exit(1)
        expected = digest
        last_hash = digest
        count += 1

print(f"{count}|{last_hash}")
PYEOF
    )" || {
        log_error "Audit chain structure check failed for ${audit_backup}"
        return 1
    }

    log_info "Audit chain linkage OK for $(basename "${audit_backup}") (${chain_report%%|*} entries linked from GENESIS)"

    local anchor_file="${audit_backup}.head"
    if [[ -f "${anchor_file}" ]]; then
        local anchor
        anchor="$(tr -d '[:space:]' < "${anchor_file}")"
        if [[ "${anchor}" != "${chain_report}" ]]; then
            log_error "Audit chain anchor disagrees with the archived log: anchor '${anchor}', archive '${chain_report}' (entries removed, rewritten in place, or anchor from a different log)"
            return 1
        fi
        log_info "Audit chain anchor agrees with archived log ($(cut -d'|' -f1 <<<"${anchor}") entries)"
    else
        log_warn "No $(basename "${anchor_file}") anchor archived with $(basename "${audit_backup}"): tail truncation cannot be detected in this backup"
    fi

    log_info "Control audit backup verified successfully: ${audit_backup}"
}

run_self_test() {
    local tmp_dir
    tmp_dir="$(mktemp -d -t archscada-backup-verify-XXXXXX)"
    trap 'rm -rf "${tmp_dir:-}"' RETURN

    # The fixture is chained in shell, so its digests are structurally valid but are not what
    # ControlAuditLogger.ComputeHash would produce. Re-derivation is covered by the C# tests and by
    # verifying real archives; honoring an exported or discovered verifier here would fail the gate on its own fixture.
    # The process exits as soon as this function returns, so the override needs no restore.
    AUDIT_VERIFIER=""

    log_info "Running isolated backup verification self-test in ${tmp_dir}"

    local sql_file="${tmp_dir}/archscada_historian_20261116.sql"
    cat > "${sql_file}" <<'EOSQL'
-- PostgreSQL database dump
BEGIN;
CREATE TABLE IF NOT EXISTS telemetry_archive (
    tag_id TEXT NOT NULL,
    recorded_at TIMESTAMPTZ NOT NULL,
    val DOUBLE PRECISION NOT NULL
);
COMMIT;
EOSQL
    gzip -f "${sql_file}"
    (
        cd "${tmp_dir}"
        sha256sum "$(basename "${sql_file}.gz")" > "$(basename "${sql_file}.gz").sha256"
    )

    BACKUP_DIR="${tmp_dir}"
    verify_postgres_backup "${sql_file}.gz"

    local audit_file="${tmp_dir}/archscada_control_audit_20261116.jsonl"
    make_mock_chain "${audit_file}" 4
    (
        cd "${tmp_dir}"
        sha256sum "$(basename "${audit_file}")" > "$(basename "${audit_file}").sha256"
    )
    verify_audit_backup "${audit_file}" || return 1

    # Negative path: a verifier that never rejects anything is not a verifier. Entry 2 removed from the
    # middle leaves a valid-looking prefix, which is exactly the tamper the chain exists to catch.
    local tampered_dir="${tmp_dir}/tampered"
    mkdir -p "${tampered_dir}"
    local tampered="${tampered_dir}/archscada_control_audit_20261115.jsonl"
    grep -v '"auditId":"self-test-2"' "${audit_file}" > "${tampered}"
    (
        cd "${tampered_dir}"
        sha256sum "$(basename "${tampered}")" > "$(basename "${tampered}").sha256"
    )
    if verify_audit_backup "${tampered}" 2>/dev/null; then
        log_error "Self-test FAILED: verifier accepted an audit log with a deleted middle entry"
        return 1
    fi
    log_info "Self-test: verifier rejected a chain with a deleted middle entry (expected)"

    local no_checksum="${tmp_dir}/unsigned/archscada_control_audit_20261114.jsonl"
    mkdir -p "$(dirname "${no_checksum}")"
    cp "${audit_file}" "${no_checksum}"
    if verify_audit_backup "${no_checksum}" 2>/dev/null; then
        log_error "Self-test FAILED: verifier accepted an audit log with no checksum sidecar"
        return 1
    fi
    log_info "Self-test: verifier rejected an archive missing its checksum sidecar (expected)"

    # Deleting the tail leaves a perfectly valid prefix from GENESIS; only the anchor proves entries
    # are missing, which is why the producer archives the .head file with the log.
    local truncated_dir="${tmp_dir}/truncated"
    mkdir -p "${truncated_dir}"
    local truncated="${truncated_dir}/archscada_control_audit_20261113.jsonl"
    head -n 3 "${audit_file}" > "${truncated}"
    cp "${audit_file}.head" "${truncated}.head"
    (
        cd "${truncated_dir}"
        sha256sum "$(basename "${truncated}")" > "$(basename "${truncated}").sha256"
    )
    if verify_audit_backup "${truncated}" 2>/dev/null; then
        log_error "Self-test FAILED: verifier accepted a log truncated below its anchor count"
        return 1
    fi
    log_info "Self-test: verifier rejected a tail-truncated log via its anchor (expected)"

    log_info "Self-test completed successfully."
}

if (( SELF_TEST == 1 )); then
    run_self_test
    exit 0
fi

if [[ ! -d "${BACKUP_DIR}" ]]; then
    log_error "Backup directory does not exist: ${BACKUP_DIR}"
    exit 1
fi

latest_pg="$(find "${BACKUP_DIR}" -maxdepth 2 -type f \( -name '*.dump' -o -name '*.pgdump' -o -name '*.sql.gz' -o -name '*.sql' \) -printf '%T@ %p\n' 2>/dev/null | sort -nr | head -n 1 | cut -d' ' -f2- || true)"
latest_sqlite="$(find "${BACKUP_DIR}" -maxdepth 2 -type f \( -name '*.sqlite' -o -name '*.db' \) -printf '%T@ %p\n' 2>/dev/null | sort -nr | head -n 1 | cut -d' ' -f2- || true)"
latest_audit="$(find "${BACKUP_DIR}" -maxdepth 2 -type f -name 'archscada_control_audit_*.jsonl' -printf '%T@ %p\n' 2>/dev/null | sort -nr | head -n 1 | cut -d' ' -f2- || true)"

if [[ -z "${latest_pg}" && -z "${latest_sqlite}" ]]; then
    log_error "No PostgreSQL or SQLite backup artifacts found in ${BACKUP_DIR}"
    exit 1
fi

if [[ -n "${latest_pg}" ]]; then
    verify_postgres_backup "${latest_pg}"
fi

if [[ -n "${latest_sqlite}" ]]; then
    verify_sqlite_backup "${latest_sqlite}"
fi

# The producer copies an audit log only when one exists, so absence is reported rather than counted
# as a passed continuity check.
if [[ -n "${latest_audit}" ]]; then
    resolve_audit_verifier || exit 1
    verify_audit_backup "${latest_audit}" || exit 1
else
    log_warn "No control audit backup in ${BACKUP_DIR}: audit continuity was not verified"
fi

log_info "All Arch SCADA database backup verification checks passed."
