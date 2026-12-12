#!/usr/bin/env bash
# 当番がまだ自分かを確かめる。クラウドの PM が、担当を起こす直前と取り込みの直前に流す（周の途中で人の手で
# 交代されたときに、2つのアカウントの PM が同時に進めないため。.claude/skills/pm-cycle/cloud.md の「4. 割当の読み替え」）。
# 当番の読み方は周の始め（pm-cycle-start.sh）と同じ duty.sh の関数を使う。
#
# 使い方：scripts/cloud/duty-check.sh <自分の呼び名>
# 終了コード：0 当番が自分／5 当番でない／4 確かめられない（呼び名の形、origin の main を取り出せない、記録がない・形が違う）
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
duty="$(duty_field 当番 "$(git -C "$root" show origin/main:docs/status/duty.md 2>/dev/null)" 2>/dev/null || true)"
if ! [[ "$duty" =~ $duty_name_re ]]; then
  echo "判定：当番を確かめられない（origin の main の docs/status/duty.md）。担当を起こさず、取り込みもせずに終えてください。"
  exit 4
fi
if [[ "$duty" != "$me" ]]; then
  echo "判定：当番でない（当番は ${duty}、自分は ${me}）。担当を起こさず、取り込みもせずに終えてください。"
  exit 5
fi
echo "当番：${me}（自分）"
