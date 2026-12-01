#!/usr/bin/env bash
# Scan staged changes for secrets with gitleaks. CI runs the full action; this
# keeps the same policy available locally without making gitleaks mandatory.
set -euo pipefail

if ! command -v gitleaks >/dev/null 2>&1; then
  echo "WARN: gitleaks not installed; skipping staged secret scan." >&2
  echo "      Install it from https://github.com/gitleaks/gitleaks#installing" >&2
  exit 0
fi

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
exec gitleaks protect --staged --redact --no-banner --config "$repo_root/.gitleaks.toml" --source "$repo_root"
