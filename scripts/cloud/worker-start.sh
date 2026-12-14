#!/usr/bin/env bash
# クラウドの担当のセッションの中継役が、役割の担当を起こす前に実行する（.claude/skills/pm-cycle/cloud-worker.md の手順1。#677）。
# 担当のフック（.claude/hooks/cloud-agent-budget.sh）が使う、持ち時間と時間の上限の記録を作る。
# 時間の上限は scripts/agents.sh と同じ決め方：持ち時間＋余裕（持ち時間の半分。30分を下回らない）、天井4時間。
# 持ち時間は10分から「天井 − 30分」（3時間30分）まで。
# 使い方：scripts/cloud/worker-start.sh <役割> <番号> <持ち時間（90m・2h の形。数字だけなら分）>
set -euo pipefail
role="${1:-}"; num="${2:-}"; box="${3:-}"
die() { echo "worker-start: $*" >&2; exit 2; }
[[ "$role" =~ ^[a-z][a-z-]*$ ]] || die "役割の名前が正しくありません：$role"
num="${num#\#}"
[[ "$num" =~ ^[0-9]+$ ]] || die "番号が正しくありません：${2:-}"
if [[ "$box" =~ ^([0-9]+)h$ ]]; then sec=$((BASH_REMATCH[1] * 3600))
elif [[ "$box" =~ ^([0-9]+)m?$ ]]; then sec=$((BASH_REMATCH[1] * 60))
else die "持ち時間は 90m・2h の形で書いてください：$box"; fi
ceil=14400
((sec >= 600 && sec <= ceil - 1800)) || die "持ち時間は10分から3時間30分までです：$box"
margin=$((sec / 2)); ((margin >= 1800)) || margin=1800
limit=$((sec + margin)); ((limit <= ceil)) || limit=$ceil
d="$HOME/.local/state/zero/cloud"
mkdir -p "$d"
# main-sync は、この後に scripts/cloud/sync-main.sh が作る（前の担当の記録を、この担当のものと取り違えないように消す。#791）
rm -rf "$d"/notified-* "$d/usage" "$d/usage.lock" "$d/wrapup" "$d/main-sync"
printf 'role=%s\nnumber=%s\nstarted=%s\ntimebox_sec=%s\nlimit_sec=%s\n' "$role" "$num" "$(date +%s)" "$sec" "$limit" >"$d/worker"
echo "担当の記録を作りました：$role #$num、持ち時間 $((sec / 60))分、時間の上限 $((limit / 60))分"
