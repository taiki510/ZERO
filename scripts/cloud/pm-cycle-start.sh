#!/usr/bin/env bash
# クラウドの PM の周の始めに、ほかの手順より先に実行する（.claude/skills/pm-cycle/cloud.md の手順0。#677）。
# 1. このセッションが PM の周であることの印を残す。.claude/hooks/guard-pm-agent.sh は、印のあるクラウドのセッションでは
#    Agent ツールで担当を起こさせない（クラウドの担当は create_session で、別のセッションとして起こす。PM の周の
#    セッションが終わっても担当が止まらないように）。クラウドのセッションは周ごとに新しいので、印は周をまたがない。
# 2. 仮想マシンで scripts/pm-cycle.sh が PM を起動する前に確かめること（監視役の緊急停止、運転設定、使用量）を確かめる。
#    クラウドでは PM の周がもう起きているので、ここで確かめ、止まっているときは文書を読む前に分かるようにする（#680 の
#    レビュー）。判定の決め方は scripts/pm-cycle.sh と同じ。
# 終了コード：
#   0  続ける
#   3  止まっている（監視役の緊急停止、運転設定が停止）。cloud.md の「止まっているとき」に従う
#   4  使用量が上限に近い、または運転設定・使用量を確かめられない。何もせずに終える（動いている担当は、それぞれの
#      フックが使用量で区切る・止める）
set -uo pipefail
root="${CLAUDE_PROJECT_DIR:-$(cd "$(dirname "$0")/../.." && pwd)}"
d="$HOME/.local/state/zero/cloud"
mkdir -p "$d"
date -u +%FT%TZ >"$d/pm-cycle"
echo "PM の周の印を付けました（このセッションでは、担当を Agent ツールでなく create_session で起こします）"

# 監視役の緊急停止（ADR-0017）。GitHub に問い合わせられないときは、scripts/pm-cycle.sh と同じく止めずに続ける
stop="$(timeout 60 gh issue list --label audit-stop --state open --json number --jq 'map(.number) | join(",")' 2>/dev/null)"
if [[ "$stop" =~ ^[0-9]+(,[0-9]+)*$ ]]; then
  echo "判定：止まっている（監視役の緊急停止 #${stop//,/、#}）。担当を起こさず、cloud.md の「止まっているとき」に従ってください。"
  exit 3
fi

# 運転設定。origin の main の STATUS.md の「- 運転：」の行の、括弧より前だけを見る（scripts/pm-cycle.sh と同じ）
status=""
if timeout 60 git -C "$root" fetch -q origin main 2>/dev/null; then
  status="$(git -C "$root" show origin/main:docs/status/STATUS.md 2>/dev/null)"
fi
operation="$(grep -m 1 '^- 運転：' <<<"$status")"
if [[ -z "$operation" ]]; then
  echo "判定：運転設定を確かめられない（origin の main を読めないか、STATUS.md に「- 運転：」の行がない）。何もせずに終えてください。"
  exit 4
fi
operation="${operation#- 運転：}"
operation="${operation%%（*}"
if [[ "$operation" == *停止* ]]; then
  echo "判定：止まっている（運転設定が停止）。担当を起こさず、cloud.md の「止まっているとき」に従ってください。"
  exit 3
fi

# 使用量（終了コード 0 続行、3 区切る・止める、そのほか 測れない）
kv="$("$root/scripts/usage-check.sh" --kv 2>/dev/null)"
rc=$?
printf '%s\n' "$kv"
case "$rc" in
  0) echo "判定：続ける" ;;
  3) echo "判定：使用量が上限に近い。何もせずに終えてください（動いている担当は、フックが区切らせる）。"; exit 4 ;;
  *) echo "判定：使用量を測れない。何もせずに終えてください。"; exit 4 ;;
esac
