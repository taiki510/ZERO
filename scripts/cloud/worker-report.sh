#!/usr/bin/env bash
# クラウドの担当のセッションの中継役が、担当の最終報告をチケットか PR にコメントする（cloud-worker.md の手順5。#677）。
# 報告は担当が書いたもの（外部の文章に影響されうる）なので、そのまま貼らない（#680 のレビュー）：
#   - 各行を引用（> ）にする。行の頭の【レビュー結果】などを、取り込みの検査がレビュー結果として数えないように
#   - @ を全角の ＠ にする。GitHub の通知（メンション）を飛ばさないように
# 使い方：scripts/cloud/worker-report.sh <役割> <番号> [<セッションの ID>] < 最終報告のファイル
#   セッションの ID を渡さなければ、クラウドのセッションの環境変数 CLAUDE_CODE_REMOTE_SESSION_ID を使う（#701）。
#   報告はヒアドキュメントで渡さない（報告の中に区切りの行があると、その後ろがシェルで動く）。Write でファイルに書いて渡す。
set -euo pipefail
role="${1:-}"; num="${2:-}"; sid="${3:-${CLAUDE_CODE_REMOTE_SESSION_ID:-}}"
die() { echo "worker-report: $*" >&2; exit 2; }
[[ "$role" =~ ^[a-z][a-z-]*$ ]] || die "役割の名前が正しくありません：$role"
num="${num#\#}"
[[ "$num" =~ ^[0-9]+$ ]] || die "番号が正しくありません：${2:-}"
[[ "$sid" =~ ^[A-Za-z0-9_-]+$ ]] || die "セッションの ID が正しくありません：$sid"
body="$(mktemp)"
trap 'rm -f "$body"' EXIT
report="$(cat)"
[[ -n "${report//[[:space:]]/}" ]] || report="（担当の最終報告はありませんでした）"
# 終わり方（PM が「時間切れ」「2回目の止まり」などを数えるため。仮想マシンでは見張りの記録で分かる）。
# 印は .claude/hooks/cloud-agent-budget.sh が残す
d="$HOME/.local/state/zero/cloud"
get() { sed -n "s/^$1=//p" "$2" 2>/dev/null | tail -n 1; }
how=""
started="$(get started "$d/worker")"; limit="$(get limit_sec "$d/worker")"
if [[ "$started" =~ ^[0-9]+$ && "$limit" =~ ^[0-9]+$ ]] && (( $(date +%s) - started >= limit )); then how="${how}時間の上限で道具を止めた・"; fi
[[ "$(get stage "$d/usage")" == stop ]] && how="${how}使用量で道具を止めた・"
[[ -d "$d/notified-usage" ]] && how="${how}使用量で区切りを知らせた・"
[[ -d "$d/notified-timebox" ]] && how="${how}持ち時間を過ぎた・"
how="${how%・}"
[[ -n "$how" ]] || how="持ち時間の中で終えた"
# 作業コピー（担当を起こす前に scripts/cloud/sync-main.sh で最新の origin の main にそろえたか。#791）。
# 記録は worker-start.sh が消し、sync-main.sh が作る
ms="$d/main-sync"; [[ -f "$ms" ]] || ms=/dev/null
case "$(get result "$ms")" in
  synced) wc="origin の main（$(get main "$ms" | cut -c1-12)）にそろえてから担当を起こした（もとは $(get before "$ms" | cut -c1-12)）" ;;
  stopped|failed) wc="origin の main にそろえられなかった（$(get reason "$ms")）。もとは $(get before "$ms" | cut -c1-12)" ;;
  *) wc="そろえた記録がない（scripts/cloud/sync-main.sh を流していない）" ;;
esac
# 区切りの印があると、require-verify.sh は verify を通さずに終わらせる（PM が verify の有無を知る手がかり）
[[ -e "$d/wrapup" ]] && how="${how}（区切ったので、verify を通さずに終えられる）"
{
  printf '【最終報告】%s（クラウドの担当）\nセッション：%s\n終わり方：%s\n作業コピー：%s\n\n' "$role" "$sid" "$how" "${wc//@/＠}"
  printf '%s\n' "$report" | sed -e 's/@/＠/g' -e 's/^/> /'
} >"$body"
if gh pr view "$num" --json number >/dev/null 2>&1; then
  gh pr comment "$num" --body-file "$body"
else
  gh issue comment "$num" --body-file "$body"
fi
