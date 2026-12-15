#!/usr/bin/env bash
# Claude Code 自身が起動する Git も作業 VM で実行する。
set -euo pipefail
command='exec git'
for arg; do printf -v command '%s %q' "$command" "$arg"; done
exec /usr/local/libexec/zero/claude-shell.sh "$command"
