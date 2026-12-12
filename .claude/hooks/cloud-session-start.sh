#!/usr/bin/env bash
# SessionStart：クラウドのセッション（Anthropic のクラウドで動く Claude Code。CLAUDE_CODE_REMOTE=true）では、
# gh の代わり（scripts/cloud/gh-path/gh。gh pr・gh issue を REST で行う）を、Bash の道具の PATH の先頭に置く（#675）。
# クラウドでは GitHub への中継が GraphQL を断り、gh pr・gh issue がそのままでは動かないため。
# Bash の道具は、SessionStart のフックが CLAUDE_ENV_FILE に書いたものを読んでからコマンドを動かす。
# フックから動くもの（取り込みの検査 check-merge-ready.sh）は、それぞれ自分で PATH に足す。
set -uo pipefail
cat >/dev/null
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] || exit 0
root="$(cd "$(dirname "$0")/../.." && pwd -P)"
if [[ -z "${CLAUDE_ENV_FILE:-}" ]]; then
  echo "CLAUDE_ENV_FILE がないため、gh の代わり（scripts/cloud/gh-path/gh）を PATH に置けません。gh pr・gh issue は GraphQL で断られます。" >&2
  exit 0
fi
printf 'export PATH=%q:"$PATH"\n' "$root/scripts/cloud/gh-path" >>"$CLAUDE_ENV_FILE"
exit 0
