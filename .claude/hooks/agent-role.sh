#!/usr/bin/env bash
# scripts/agents.sh が別のプロセスとして起動した担当（環境変数 ZERO_AGENT_ROLE）に、役割の定義（.claude/agents/<役割>.md）の
# フックと同じものをかける（ADR-0025）。担当の定義を主のセッションとして動かす（claude --agent）ときに、定義に書いた
# フックが効くかを確かめられていないため、プロジェクトの設定（.claude/settings.json）からも同じフックを呼ぶ。
# 両方で効いた場合も、require-verify.sh は同じ状態の2回目の確かめを省くので、verify が2回走ることはない。
#   pre   PreToolUse（Edit・Write・NotebookEdit）：developer・qa は関門のファイルを変えられない（guard-gate-files.sh）
#   stop  Stop：developer・qa は scripts/verify.sh が通らないと終われない（require-verify.sh）
# 担当でないセッション（PM、オーナーの端末、Agent ツールの担当）では何もしない（Agent ツールの担当には、定義のフックが効く）。
set -uo pipefail
hooks_dir="$(cd "$(dirname "$0")" && pwd)"
case "${ZERO_AGENT_ROLE:-}" in
  developer|qa)
    case "${1:-}" in
      pre) exec "$hooks_dir/guard-gate-files.sh" ;;
      stop) exec "$hooks_dir/require-verify.sh" ;;
    esac ;;
esac
cat >/dev/null
exit 0
