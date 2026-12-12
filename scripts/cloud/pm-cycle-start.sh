#!/usr/bin/env bash
# クラウドの PM の周の始めに、ほかの手順より先に実行する（.claude/skills/pm-cycle/cloud.md の手順0。#677）。
# 1. このセッションが PM の周であることの印を残す。.claude/hooks/guard-pm-agent.sh は、印のあるクラウドのセッションでは
#    Agent ツールで担当を起こさせない（クラウドの担当は create_session で、別のセッションとして起こす。PM の周の
#    セッションが終わっても担当が止まらないように）。クラウドのセッションは周ごとに新しいので、印は周をまたがない。
# 2. 仮想マシンで scripts/pm-cycle.sh が PM を起動する前に確かめること（監視役の緊急停止、運転設定、使用量）を確かめる。
#    クラウドでは PM の周がもう起きているので、ここで確かめ、止まっているときは文書を読む前に分かるようにする（#680 の
#    レビュー）。判定の決め方は scripts/pm-cycle.sh と同じ。
# 3. 当番（docs/status/duty.md。ADR-0046）を確かめる。引数は、この定期実行のメンバーの呼び名（起動の文にある）。
#    当番でなければ何もせずに終える（別のアカウントの PM の周と重ならないように）。止まっているとき（終了コード 3）は
#    当番でなくても知らせる（自分のアカウントで動いている担当を区切らせるため）。
# 使い方：scripts/cloud/pm-cycle-start.sh <呼び名>
# 終了コード：
#   0  続ける
#   3  止まっている（監視役の緊急停止、運転設定が停止）。cloud.md の「止まっているとき」に従う
#   4  使用量を測れない、運転設定・当番を確かめられない、または当番で使用量が上限に近いが交代の相手がいない
#      （上限の待ちに入っている）。何もせずに終える（動いている担当は、それぞれのフックが使用量で区切る・止める）
#   5  当番でない。何もせずに終える
#   6  当番で、使用量が上限に近い。cloud.md の「当番の交代」で次のメンバーに渡してから終える
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="${CLAUDE_PROJECT_DIR:-$(cd "$here/../.." && pwd)}"
# shellcheck source=scripts/cloud/duty.sh
. "$here/duty.sh"
me="${1:-}"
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

# 当番（origin の main の docs/status/duty.md）。記録がなければ、交代の仕組みを入れる前と同じく当番を見ない
duty_doc="$(git -C "$root" show origin/main:docs/status/duty.md 2>/dev/null)"
if [[ -n "$duty_doc" ]]; then
  duty="$(duty_field 当番 "$duty_doc" || true)"
  if ! [[ "$me" =~ $duty_name_re ]]; then
    echo "判定：自分の呼び名が渡されていない（起動の文の「当番の呼び名」を引数に渡す。cloud.md の「PM の周の定期実行の作り方」）。何もせずに終えてください。"
    exit 4
  fi
  if ! [[ "$duty" =~ $duty_name_re ]]; then
    echo "判定：当番を確かめられない（docs/status/duty.md の「当番」の行がないか、形が違う）。何もせずに終えてください。"
    exit 4
  fi
  if [[ "$duty" != "$me" ]]; then
    echo "判定：当番でない（当番は ${duty}、自分は ${me}）。何もせずに終えてください。"
    exit 5
  fi
  echo "当番：${me}（自分）"
fi

# 使用量（終了コード 0 続行、3 区切る・止める、そのほか 測れない）。結果は交代（duty-handover.sh）が再開の時刻に使う
kv="$("$root/scripts/usage-check.sh" --kv 2>/dev/null)"
rc=$?
printf '%s\n' "$kv"
printf '%s\n' "$kv" >"$d/usage.kv" 2>/dev/null
case "$rc" in
  0) echo "判定：続ける" ;;
  3)
    now=$(date +%s)
    if [[ -n "$duty_doc" ]] && [[ -n "$(duty_next "$me" "$duty_doc" "$now")" ]]; then
      echo "判定：使用量が上限に近い。cloud.md の「当番の交代」で、次のメンバーに当番を渡してから終えてください。"
      exit 6
    fi
    wait_until="$(duty_wait_until "$me" "$duty_doc")"
    if [[ -n "$duty_doc" ]] && { [[ -z "$wait_until" ]] || (( wait_until <= now )); }; then
      # 交代の相手はいないが、自分の待ちが記録されていない（過ぎている）：待ちを記録して、起こし役が待ちの時刻まで
      # 起こさないようにする
      echo "判定：使用量が上限に近い。交代の相手がいないので、cloud.md の「当番の交代」で自分の待ちだけを記録してから終えてください。"
      exit 6
    fi
    echo "判定：使用量が上限に近い。何もせずに終えてください（動いている担当は、フックが区切らせる）。"
    exit 4 ;;
  *) echo "判定：使用量を測れない。何もせずに終えてください。"; exit 4 ;;
esac
