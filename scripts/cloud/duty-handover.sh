#!/usr/bin/env bash
# 当番の PM が使用量の上限に着いたとき、当番を次のメンバーに渡す（.claude/skills/pm-cycle/cloud.md の「当番の交代」。
# ADR-0046）。scripts/cloud/pm-cycle-start.sh が終了コード 6 で終えた周で、PM が実行する。
#
# 使い方：scripts/cloud/duty-handover.sh <自分の呼び名> [<動いている担当（例：developer #530、qa #533）>]
#   1. origin の main の docs/status/duty.md で、自分が当番であることを確かめる
#   2. 「上限の待ち」に、自分の再開の時刻を書く。時刻は pm-cycle-start.sh が残した使用量の resume_at（読めなければ
#      1時間後。そのときにまた確かめる）。時刻を過ぎた人の待ちは消す
#   3. 「交代の順」で自分の次の、上限で待っていないメンバーを当番にし、「前の交代」に時刻・誰から誰へ・動いている
#      担当を書く。全員が待っていれば当番は替えない（自分の待ちだけ書く。仮想マシンの起こし役が、待ちの時刻まで
#      起こさない）
#   4. main に直接プッシュする（docs/status/duty.md だけの変更）。先に誰かが main を進めていれば、取り直して3回まで試す
# 終了コード：0 渡した、2 渡せる人がいない（自分の待ちだけ書いた）、1 失敗（当番でない、記録を読めない、プッシュできない）
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="${CLAUDE_PROJECT_DIR:-$(cd "$here/../.." && pwd)}"
# shellcheck source=scripts/cloud/duty.sh
. "$here/duty.sh"

me="${1:-}"
if ! [[ "$me" =~ $duty_name_re ]]; then
  echo "使い方：scripts/cloud/duty-handover.sh <自分の呼び名> [<動いている担当>]" >&2
  exit 1
fi
# 動いている担当の説明は1行・200文字までにする（記録の1行に入れるため）
workers="$(printf '%s' "${2:-}" | tr '\n\r\t' '   ' | cut -c1-200)"
[[ -n "${workers// /}" ]] || workers="なし"

now=$(date +%s)
resume="$(sed -n 's/^resume_at=//p' "$HOME/.local/state/zero/cloud/usage.kv" 2>/dev/null | head -n 1)"
if ! [[ "$resume" =~ ^[0-9]+$ ]] || (( resume <= now )); then resume=$(( now + 3600 )); fi

wt="$(mktemp -d "${TMPDIR:-/tmp}/zero-duty.XXXXXX")"
cleanup() { git -C "$root" worktree remove --force "$wt" >/dev/null 2>&1; rm -rf "$wt"; }
trap cleanup EXIT

result=1
for attempt in 1 2 3; do
  cleanup
  if ! timeout 60 git -C "$root" fetch -q origin main \
      || ! git -C "$root" worktree add -q --detach "$wt" origin/main >/dev/null 2>&1; then
    echo "origin の main を取れませんでした（${attempt}回目）。" >&2
    continue
  fi
  cur="$(cat "$wt/docs/status/duty.md" 2>/dev/null)"
  duty="$(duty_field 当番 "$cur" || true)"
  if [[ "$duty" != "$me" ]]; then
    echo "当番は「${duty:-記録なし}」で、自分（${me}）ではありません。交代はしません。" >&2
    exit 1
  fi
  waits=""
  for item in $(duty_field 上限の待ち "$cur" || true); do
    name="${item%%=*}"
    t="$(duty_epoch "${item#*=}")" || continue
    [[ "$name" =~ $duty_name_re && "$name" != "$me" ]] && (( t > now )) && waits+="$item "
  done
  waits+="$me=$(duty_iso "$resume")"
  content="$(duty_set 上限の待ち "$waits" "$cur")"
  next="$(duty_next "$me" "$content" "$now")"
  if [[ -n "$next" ]]; then
    content="$(duty_set 当番 "$next" "$content")"
    content="$(duty_set 前の交代 "$(duty_iso "$now") ${me}→${next}（使用量の上限。動いていた担当：${workers}）" "$content")"
    msg="当番：${me} → ${next}（使用量の上限。#687）"
    result=0
  else
    msg="当番：${me} は使用量の上限で $(duty_iso "$resume") まで待つ（ほかのメンバーも上限。#687）"
    result=2
  fi
  printf '%s\n' "$content" >"$wt/docs/status/duty.md"
  if git -C "$wt" add docs/status/duty.md \
      && git -C "$wt" commit -q -m "$msg" -m "Co-Authored-By: Claude <noreply@anthropic.com>" \
      && timeout 60 git -C "$wt" push -q origin HEAD:main; then
    if (( result == 0 )); then
      echo "当番を ${next} に渡しました。自分の再開の見込み：$(duty_iso "$resume")"
    else
      echo "ほかのメンバーも上限で待っているため、当番は ${me} のままです。$(duty_iso "$resume") まで待ちます。"
    fi
    exit "$result"
  fi
  echo "main にプッシュできませんでした（${attempt}回目）。取り直します。" >&2
done
echo "当番の交代を記録できませんでした。cloud.md の「当番の交代」のとおり、チケットかオーナーへの判断待ちで知らせてください。" >&2
exit 1
