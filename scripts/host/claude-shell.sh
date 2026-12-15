#!/usr/bin/env bash
# CLAUDE_CODE_SHELL_PREFIX の引数を SSH で作業 VM に渡す。
set -euo pipefail
exec /usr/bin/python3 "$(dirname -- "$0")/claude-transport.py" shell "$@"
