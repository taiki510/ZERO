#!/usr/bin/env bash
# 開発担当（developer）とテスト担当（qa）に、役割ごとの関門のフックをかける（ADR-0025、#676）。
#   pre            PreToolUse（Edit・Write・NotebookEdit）：関門のファイルを変えられない（guard-gate-files.sh）
#   stop           Stop：scripts/verify.sh が通らないと終われない（require-verify.sh）。ただし、PMが区切りを
#                  頼んだ担当（scripts/agents.sh wrapup。担当の記録に wrapup がある）は引き止めない（#319。猶予の中で
#                  終われなくなるため。区切った担当は verify を通していないことを最終報告に書き、PRのCIが同じ検査をする）
#   subagent-stop  SubagentStop：stop と同じ。Agent ツールで動かした担当（サブエージェント）が終わるとき
# 役割は次の順に決める。どちらでもなければ何もしない（PM、オーナーの端末の主のセッション、ほかの役割）。
#   1. 環境変数 ZERO_AGENT_ROLE：仮想マシンの scripts/agents.sh が、別のプロセスとして起動した担当に付ける
#   2. フックの入力の agent_type：Agent ツールで動かした担当（オーナーの端末、クラウドのセッション）。サブエージェントの
#      道具の使用（PreToolUse）と終わり（SubagentStop）の入力に、役割の名前が入る。cwd はその担当の作業コピー
#      （isolation: worktree のときは担当の worktree）になる
# 役割の定義（.claude/agents/<役割>.md）に書いたフックは、どちらの動かし方でも呼ばれなかった（--agent の主のセッション：
# 2026-12-05 の仮想マシンでの試し、docs/specs/agent-messaging.md の2.2。サブエージェント：2026-12-12 のオーナーの端末と
# クラウドでの試し、#676）。そこで、プロジェクトの設定（.claude/settings.json）から、このスクリプトを通して呼ぶ。
# 定義のフックも効いた場合は、require-verify.sh が同じ状態の2回目の確かめを省くので、verify が2回走ることはない。
# オーナーの端末の bash 3.2 でも動く書き方にする（.claude/hooks/test-old-bash.sh）。
set -uo pipefail
hooks_dir="$(cd "$(dirname "$0")" && pwd)"
input="$(cat)"
role="${ZERO_AGENT_ROLE:-}"
if [[ -z "$role" ]] && command -v jq >/dev/null 2>&1; then
  role="$(jq -r '.agent_type // empty' <<<"$input" 2>/dev/null)"
fi
case "$role" in
  developer|qa)
    case "${1:-}" in
      pre) exec "$hooks_dir/guard-gate-files.sh" <<<"$input" ;;
      stop|subagent-stop)
        if [[ "${ZERO_AGENT_ID:-}" =~ ^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$ \
            && -f "$HOME/.local/state/zero/agents/$ZERO_AGENT_ID/wrapup" ]]; then
          exit 0
        fi
        exec "$hooks_dir/require-verify.sh" <<<"$input" ;;
    esac ;;
esac
exit 0
