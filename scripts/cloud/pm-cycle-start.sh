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
#   4  使用量・運転設定・当番を確かめられないか、起動可能時刻までの待ち
#   5  当番でない。何もせずに終える
#   6  当番の引き継ぎ準備中。cloud.md の「当番の交代」に従って報告をまとめる
#   7  ほかの PM の周が動いている（フラグ。scripts/cloud/pm-cycle-mark.sh。#701）。何もせずに終える
# 続けるとき（0）は、終わる前に PM 活動中フラグを立てる。フラグを立てられなければ（読めない・書けない）4 にする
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

# 監視役の緊急停止（ADR-0017）と運転設定（origin の main の STATUS.md。手元の古い版では判断しない）。duty.sh の
# cloud_stop_reason で、担当を起こす・取り込む直前の確かめ（duty-check.sh）と同じに判定する
status=""
if timeout 60 git -C "$root" fetch -q origin main 2>/dev/null; then
  status="$(git -C "$root" show origin/main:docs/status/STATUS.md 2>/dev/null)"
fi
reason="$(cloud_stop_reason "$status")"
case $? in
  0)
    echo "判定：止まっている（${reason}）。担当を起こさず、cloud.md の「止まっているとき」に従ってください。"
    exit 3 ;;
  2)
    echo "判定：運転設定を確かめられない（origin の main を読めないか、STATUS.md に「- 運転：」の行がない）。何もせずに終えてください。"
    exit 4 ;;
esac

# 当番（origin の main の docs/status/duty.md）。記録がない・読めないときは、ほかのアカウントの PM と重ならないよう
# 何もせずに終える
duty_doc="$(git -C "$root" show origin/main:docs/status/duty.md 2>/dev/null)"
duty="$(duty_field 当番 "$duty_doc" 2>/dev/null || true)"
if ! [[ "$me" =~ $duty_name_re ]]; then
  echo "判定：自分の呼び名が渡されていない（起動の文の「当番の呼び名」を引数に渡す。cloud.md の「PM の周の定期実行の作り方」）。何もせずに終えてください。"
  exit 4
fi
if ! [[ "$duty" =~ $duty_name_re ]]; then
  echo "判定：当番を確かめられない（origin の main に docs/status/duty.md がないか、「当番」の行がないか、形が違う）。何もせずに終えてください。"
  exit 4
fi
if [[ "$duty" != "$me" ]]; then
  echo "判定：当番でない（当番は ${duty}、自分は ${me}）。何もせずに終えてください。"
  exit 5
fi
echo "当番：${me}（自分）"

now="$(date +%s)"
not_before="$(duty_not_before "$me" "$duty_doc" || true)"
draining="$(duty_drain_since "$me" "$duty_doc" || true)"
wait_until="$(duty_wait_until "$me" "$duty_doc")"
if [[ -z "$draining" ]] && (( now < ${not_before:-0} || now < ${wait_until:-0} )); then
  echo "判定：次の起動可能時刻まで待ちます。"
  exit 4
fi

# 交代準備中も測れる範囲で測り、最後に達した枠のリセット時刻を記録できるようにする。
kv="$("$root/scripts/usage-check.sh" --kv 2>/dev/null)"
rc=$?
printf '%s\n' "$kv" | tee "$d/usage.kv"
preferred="$(duty_preferred_ready "$me" "$duty_doc" "$now" || true)"
if [[ "$rc" != 0 && "$rc" != 3 && -z "$draining" ]]; then
  echo "判定：使用量を測れない。何もせずに終えてください。"
  exit 4
fi

"$here/pm-cycle-mark.sh" start "$me"
case $? in
  0) ;;
  7) echo "判定：ほかの PM の周が動いている。何もせずに終えてください。"; exit 7 ;;
  *) echo "判定：PM 活動中フラグを立てられません。"; exit 4 ;;
esac

if [[ "$rc" == 3 || -n "$draining" || -n "$preferred" ]]; then
  : >"$d/pm-drain"
  if ! "$here/duty-handover.sh" "$me" begin; then
    "$here/pm-cycle-mark.sh" end
    exit 4
  fi
  echo "判定：引き継ぎ準備中です。cloud.md の「当番の交代」だけを実行してください。"
  exit 6
fi

# 取得後に人の手で当番や運転が変わった場合も、通常の周を始めない。
"$here/duty-check.sh" "$me"
rc=$?
if (( rc != 0 )); then
  "$here/pm-cycle-mark.sh" end
  if [[ "$rc" == 6 ]]; then exit 4; fi
  exit "$rc"
fi
rm -f "$d/pm-drain"
echo "判定：続ける"
