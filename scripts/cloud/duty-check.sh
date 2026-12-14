#!/usr/bin/env bash
# 当番がまだ自分か、止まっていないかを確かめる。クラウドの PM が、担当を起こす直前と取り込みの直前に流す（周の途中で
# 人の手で交代されたとき、停止・緊急停止に入ったときに、そのまま進めないため。.claude/skills/pm-cycle/cloud.md の
# 「4. 割当の読み替え」）。停止と当番の読み方は、周の始め（pm-cycle-start.sh）と同じ duty.sh の関数を使う。
#
# 使い方：scripts/cloud/duty-check.sh <自分の呼び名>
# 終了コード：0 当番が自分で、止まっていない／3 止まっている（緊急停止・運転設定の停止）／5 当番でない／
#   4 確かめられない（呼び名の形、origin の main を取り出せない、運転設定・当番の記録がない・形が違う）
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="${CLAUDE_PROJECT_DIR:-$(cd "$here/../.." && pwd)}"
# shellcheck source=scripts/cloud/duty.sh
. "$here/duty.sh"

me="${1:-}"
if ! [[ "$me" =~ $duty_name_re ]]; then
  echo "判定：自分の呼び名が渡されていないか、形が違う。担当を起こさず、取り込みもせずに終えてください。"
  exit 4
fi
if ! timeout 60 git -C "$root" fetch -q origin main 2>/dev/null; then
  echo "判定：origin の main を取り出せない。担当を起こさず、取り込みもせずに終えてください。"
  exit 4
fi
reason="$(cloud_stop_reason "$(git -C "$root" show origin/main:docs/status/STATUS.md 2>/dev/null)")"
case $? in
  0)
    echo "判定：止まっている（${reason}）。担当を起こさず、取り込みもせずに、cloud.md の「止まっているとき」に従ってください。"
    exit 3 ;;
  2)
    echo "判定：運転設定を確かめられない。担当を起こさず、取り込みもせずに終えてください。"
    exit 4 ;;
esac
duty="$(duty_field 当番 "$(git -C "$root" show origin/main:docs/status/duty.md 2>/dev/null)" 2>/dev/null || true)"
if ! [[ "$duty" =~ $duty_name_re ]]; then
  echo "判定：当番を確かめられない（origin の main の docs/status/duty.md）。担当を起こさず、取り込みもせずに終えてください。"
  exit 4
fi
if [[ "$duty" != "$me" ]]; then
  echo "判定：当番でない（当番は ${duty}、自分は ${me}）。担当を起こさず、取り込みもせずに終えてください。"
  exit 5
fi
doc="$(git -C "$root" show origin/main:docs/status/duty.md 2>/dev/null)"
not_before="$(duty_not_before "$me" "$doc" || true)"
if duty_drain_since "$me" "$doc" >/dev/null || [[ -n "$not_before" && "$not_before" -gt "$(date +%s)" ]]; then
  echo "判定：引き継ぎ中です。新しい担当を起こさず、取り込みもせずに終えてください。"
  exit 6
fi
echo "当番：${me}（自分）"
