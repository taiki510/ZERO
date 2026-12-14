#!/usr/bin/env bash
# 当番の PM が引き継ぎの開始と完了を main に記録する。cloud.md の「当番の交代」を参照。
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="${CLAUDE_PROJECT_DIR:-$(cd "$here/../.." && pwd)}"
# shellcheck source=scripts/cloud/duty.sh
. "$here/duty.sh"

me="${1:-}"
action="${2:-}"
[[ "$me" =~ $duty_name_re && "$action" =~ ^(begin|summary-marker|finish)$ ]] || {
  echo "使い方：$0 <呼び名> begin|summary-marker|finish" >&2
  exit 1
}
now=$(date +%s)
sample="$HOME/.local/state/zero/cloud/usage.kv"
resume="$(sed -n 's/^resume_at=//p' "$sample" 2>/dev/null | head -n1 || true)"
local_mark="$(cat "$HOME/.local/state/zero/cloud/pm-mark" 2>/dev/null || true)"
sid="$(sed -n 's/^session=//p' <<<"$local_mark")"
[[ "$sid" =~ ^[A-Za-z0-9_-]+$ ]] || { echo "この周は PM 活動中フラグを持っていません。" >&2; exit 1; }
if [[ -n "${CLAUDE_CODE_REMOTE_SESSION_ID:-}" && "$sid" != "$CLAUDE_CODE_REMOTE_SESSION_ID" ]]; then
  echo "この周のセッションと PM 活動中フラグが一致しません。" >&2
  exit 1
fi
local_started="$(sed -n 's/^started=//p' <<<"$local_mark")"
[[ "$local_started" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || exit 1
mark_started="$(date -u -d "$local_started" +%s 2>/dev/null ||
  date -u -j -f '%Y-%m-%dT%H:%M:%SZ' "$local_started" +%s 2>/dev/null)" || exit 1
[[ "$mark_started" =~ ^[0-9]{10}$ ]] || exit 1

# 小数秒は使わず、終了処理を再試行しても同じ待機時間を使う。
delay=$((180 + RANDOM % 1621))
wt="$(mktemp -d "${TMPDIR:-/tmp}/zero-duty.XXXXXX")"
cleanup() { git -C "$root" worktree remove --force "$wt" >/dev/null 2>&1 || true; rmdir "$wt" 2>/dev/null || true; }
trap cleanup EXIT

for attempt in 1 2 3; do
  cleanup
  if ! timeout 60 git -C "$root" fetch -q origin main ||
      ! git -C "$root" worktree add -q --detach "$wt" origin/main; then
    continue
  fi
  cur="$(cat "$wt/docs/status/duty.md")"
  [[ "$(duty_field 当番 "$cur")" == "$me" ]] || { echo "当番が替わっています。" >&2; exit 1; }
  status="$(cat "$wt/docs/status/STATUS.md")"
  reason=""
  cloud_stop_reason "$status" || reason=$?
  [[ "$reason" == 1 ]] || { echo "運転中であることを確認できません。" >&2; exit 1; }
  mark="$("$here/pm-cycle-mark.sh" status)"
  grep -qxF "session=$sid" <<<"$mark" && grep -qxF "member=$me" <<<"$mark" &&
    grep -qxF "started=$mark_started" <<<"$mark" &&
    grep -qxF 'state=running' <<<"$mark" && grep -qxF 'stale=0' <<<"$mark" || {
    echo "この周の PM 活動中フラグを確認できません。" >&2
    exit 1
  }

  # 5時間枠・週間枠のうち、上限に達した枠の最後のリセット時刻を保持する。
  old_reset="$(duty_reset_at "$me" "$cur")"
  content="$cur"
  if [[ "$resume" =~ ^[0-9]{10}$ ]] && (( resume > now && resume > ${old_reset:-0} )); then
    waits=""
    for item in $(duty_field 上限の待ち "$cur" || true); do
      [[ "${item%%=*}" == "$me" ]] || waits+="$item "
    done
    # 分単位の既存フォーマットなので、秒があれば次の分に切り上げる。
    content="$(duty_set 上限の待ち "${waits}$me=$(duty_iso $(((resume + 59) / 60 * 60)))" "$cur")"
  fi

  started="$(duty_drain_since "$me" "$cur" || true)"
  if [[ "$action" == begin ]]; then
    content="$(duty_set 交代準備 "$me=${started:-$now}" "$content")"
    message="当番：${me} が引き継ぎ準備を開始"
  else
    [[ -n "$started" ]] || { echo "引き継ぎ準備の記録がありません。" >&2; exit 1; }
    marker="<!-- zero-handover-complete member=$me session=$sid cycle=$mark_started drain=$started remaining=0 -->"
    if [[ "$action" == summary-marker ]]; then
      printf '%s\n' "$marker"
      exit 0
    fi
    # 最終総括の表の行にある現在の周・今回の準備に対応した印だけを受理する。
    # 通常のログ、保留の行、別のセッションや過去の引き継ぎの印では交代しない。
    awk -v suffix=" $marker |" '
      /^\| / && length($0)>length(suffix) {
        prefix=substr($0, 1, length($0)-length(suffix))
        if (substr($0, length(prefix)+1)==suffix && prefix ~ /\| [^|[:space:]][^|]*$/) count++
      }
      END {exit !(count==1)}
    ' "$wt/docs/status/cycle-log.md" || {
      echo "この周の終了確認と最終総括の印を cycle-log.md に記録してから実行してください。" >&2
      exit 1
    }
    finished=$(date +%s)
    earliest=$((finished + delay))
    (( earliest >= started + 1800 )) || earliest=$((started + 1800))
    preferred="$(duty_field 優先 "$content" || true)"
    next=""; next_at=0; available_at=0
    while read -r candidate; do
      wait="$(duty_wait_until "$candidate" "$content")"
      ready=$finished
      (( ${wait:-0} <= ready )) || ready=$wait
      if [[ -z "$next" ]] || (( ready < available_at )) ||
          { (( ready == available_at )) && [[ "$candidate" == "$preferred" ]]; }; then
        next=$candidate
        available_at=$ready
      fi
    done < <(duty_members "$content")
    [[ -n "$next" ]] || { echo "交代の順にメンバーがいません。" >&2; exit 1; }
    next_at=$earliest
    (( available_at <= next_at )) || next_at=$available_at
    content="$(duty_set 交代準備 "" "$content")"
    content="$(duty_set 起動可能時刻 "$next=$next_at" "$content")"
    content="$(duty_set 当番 "$next" "$content")"
    if [[ "$next" != "$me" ]]; then
      content="$(duty_set 前の交代 "$(duty_iso "$finished") ${me}→${next}（総括済み。動いていた担当：なし）" "$content")"
    fi
    message="当番：${me} の総括完了。次の起動は ${next}"
  fi

  [[ "$content" != "$cur" ]] || exit 0
  printf '%s\n' "$content" >"$wt/docs/status/duty.md"
  if git -C "$wt" add docs/status/duty.md &&
      git -C "$wt" commit -q -m "$message" -m "Co-Authored-By: Claude <noreply@anthropic.com>" &&
      timeout 60 git -C "$wt" push -q origin HEAD:main; then
    echo "$message"
    exit 0
  fi
  echo "引き継ぎを記録できませんでした（${attempt}回目）。取り直します。" >&2
done
exit 1
