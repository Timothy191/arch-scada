#!/usr/bin/env bash
# Shared self-test fixture: writes a structurally valid ControlAuditEntry JSONL chain.
#
# Shell cannot reproduce ControlAuditLogger.ComputeHash, so the digests here chain correctly but are
# not the hashes the C# logger would produce. That is exactly the scope of what the backup scripts can
# prove on their own (linkage from GENESIS, anchor agreement); cryptographic re-derivation is
# ArchScada.Desktop --verify-audit, invoked through ARCHSCADA_AUDIT_VERIFIER.

make_mock_chain() {
    local target="$1"
    local entries="$2"
    local previous="GENESIS"
    : > "${target}"

    for (( index = 1; index <= entries; index++ )); do
        local digest
        digest="$(printf '%s|%s' "${previous}" "self-test-${index}" | sha256sum | cut -d' ' -f1)"
        printf '{"auditId":"self-test-%s","timestamp":"2026-11-16T0%s:00:00+00:00","user":"operator","command":"START","equipment":"CHPP-MILL-01","parameters":{},"result":"SUCCESS","validationStatus":"AUTHORIZED","previousHash":"%s","hash":"%s"}\n' \
            "${index}" "${index}" "${previous}" "${digest}" >> "${target}"
        previous="${digest}"
    done

    printf '%s|%s' "${entries}" "${previous}" > "${target}.head"
}
