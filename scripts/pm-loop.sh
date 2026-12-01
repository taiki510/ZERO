#!/usr/bin/env bash
# PMの定例サイクルを、使用量を見張りながら続けて回す（ADR-0011）。仮想マシンでは systemd のサービス
# zero-pm-loop から起動する（scripts/host/install-pm-loop.sh）。
#
# 1周ごとに scripts/pm-cycle.sh を実行し、その終了コードで次の周までの待ち方を決める。
#   成功して、PMが「次の周をすぐ始めてよい」とした → 待たずに次の周
#   成功したが、PMが「今は進められる作業がない」とした → ZERO_LOOP_IDLE_WAIT_SEC 待つ
#   運転設定が「停止」 → Claude を起動せず、ZERO_LOOP_STOPPED_WAIT_SEC 待つ
#   使用量が「区切る」 → 上限を超えた枠のリセット時刻＋ZERO_LOOP_RESET_MARGIN_SEC まで待つ
#   使用量が「測れない」 → ZERO_LOOP_UNKNOWN_WAIT_SEC 待つ
#   前のサイクルが動いている → ZERO_LOOP_BUSY_WAIT_SEC 待つ
#   失敗 → ZERO_LOOP_FAIL_WAIT_SEC から、続けて失敗するたびに倍にして待つ（ZERO_LOOP_FAIL_WAIT_MAX_SEC まで）
# 待った後は、使用量と運転設定を確かめ直してから次の周に入る（pm-cycle.sh が毎回確かめる）。
#
# pm-cycle.sh は、作業コピーが変更のない main のときだけ実行する。ほかのブランチや手元の変更には、
# レビュー前のスクリプトや Claude の設定が含まれうるため。
# 各周の初めに、作業コピーが変更のない main でなければ、PMの書きかけとして扱える状態かを確かめる（#31）。
#   PMの書きかけ：変更が docs/status/ と docs/process/lessons.md の下だけ（PMがPRを通さずに main へ直接
#     コミットしてよい場所）。ブランチは問わない（PRのブランチに切り替えたまま止まった場合を含む）。
#     取り込み・競合の解消の途中（rebase など）なら、取りやめる
#   → 変更を ~/.local/state/zero/recovered/<時刻>/ に退避してから捨て、main に戻して、そのまま続ける。
#     退避先は、次に起動するPMに引数「退避=<パス>」で知らせる（PMがサイクルの記録に書く）。
#     どのブランチのファイルも実行・読み込みはしない（git の操作だけ。git のフックも動かさない）
#   それ以外（PMの書きかけの場所の外に変更がある、など）→ 何も触らず、失敗として待つ（人が直す）。
# 作業コピーが変更のない main のときに限り、1周ごとにこのスクリプト自身を起動し直す（main に取り込まれた
# このスクリプトの変更は次の周から効く）。そうでないときは、起動し直さずに今の版のまま続ける。
#
# サイクルを起動できない状態（上の「人が直す」状態、失敗、使用量を測れない、前のサイクルが動いている）が
# ZERO_LOOP_ALERT_AFTER_SEC 続いたら、GitHub に判断待ち（owner-decision）の Issue を1件だけ作って
# オーナーに知らせる。サイクルが成功したら、その Issue を閉じる。運転設定の「停止」と、使用量で区切って
# リセットを待っている間は、起動できない状態に数えない（意図した待ちのため）。
#
# 環境変数（~/.config/zero/pm.env に書く。待ち時間は秒）：
#   ZERO_LOOP_IDLE_WAIT_SEC       既定 1200（20分）
#   ZERO_LOOP_STOPPED_WAIT_SEC    既定 900（15分）
#   ZERO_LOOP_UNKNOWN_WAIT_SEC    既定 600（10分）
#   ZERO_LOOP_BUSY_WAIT_SEC       既定 600（10分）
#   ZERO_LOOP_RESET_MARGIN_SEC    既定 300（5分）
#   ZERO_LOOP_FAIL_WAIT_SEC       既定 600（10分）
#   ZERO_LOOP_FAIL_WAIT_MAX_SEC   既定 10800（3時間）
#   ZERO_LOOP_CYCLE_TIMEOUT       pm-cycle.sh 全体（git の操作や使用量の確認を含む）の時間の上限
#                                 （timeout コマンドの書き方。既定 4h。ZERO_PM_TIMEOUT より長くする）
#   ZERO_LOOP_ALERT_AFTER_SEC     サイクルを起動できない状態がこの長さ続いたら知らせる（既定 14400（4時間））
#   ZERO_LOOP_MAX_ITERATIONS      この周の数で終える（試験用。既定 0 は終えない）
set -uo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=scripts/host/load-env.sh
. "$repo/scripts/host/load-env.sh"
# 無人なので、git が資格情報を端末で尋ねて待ち続けないようにする
export GIT_TERMINAL_PROMPT=0

idle_wait="${ZERO_LOOP_IDLE_WAIT_SEC:-1200}"
stopped_wait="${ZERO_LOOP_STOPPED_WAIT_SEC:-900}"
unknown_wait="${ZERO_LOOP_UNKNOWN_WAIT_SEC:-600}"
busy_wait="${ZERO_LOOP_BUSY_WAIT_SEC:-600}"
reset_margin="${ZERO_LOOP_RESET_MARGIN_SEC:-300}"
fail_wait="${ZERO_LOOP_FAIL_WAIT_SEC:-600}"
fail_wait_max="${ZERO_LOOP_FAIL_WAIT_MAX_SEC:-10800}"
cycle_timeout="${ZERO_LOOP_CYCLE_TIMEOUT:-4h}"
max_iterations="${ZERO_LOOP_MAX_ITERATIONS:-0}"
alert_after="${ZERO_LOOP_ALERT_AFTER_SEC:-14400}"
[[ "$alert_after" =~ ^[0-9]+$ ]] || alert_after=14400
# リセットまで待つのは、この長さまで（週間枠の7日＋余裕）。これより先の時刻は、形の変わった値とみなす
max_pause=$(( 8 * 86400 ))
# 起動し直しても引き継ぐ値
fails="${ZERO_LOOP_FAILS:-0}"
iteration="${ZERO_LOOP_ITERATION:-0}"

log() { echo "$(TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M:%S') [pm-loop] $*"; }

# 状態の置き場（pm-cycle.sh と同じ。環境変数に頼らず決める）
state_dir="$HOME/.local/state/zero"
recovered_root="$state_dir/recovered"
stall_file="$state_dir/pm-loop-stall-since"   # 起動できない状態が始まった時刻（秒）
alert_file="$state_dir/pm-loop-alert-issue"   # 知らせた Issue の番号
mkdir -p "$state_dir"
# PMの書きかけとして退避して捨ててよい場所（PMがPRを通さずに main へ直接コミットしてよい場所。
# .claude/skills/pm-cycle/SKILL.md の手順7-5）
pm_wip_re='^(docs/status/|docs/process/lessons\.md$)'
pm_wip_paths=(docs/status/ docs/process/lessons.md)
alert_title="【連続運転】PMの定例サイクルを起動できない状態が続いています"
recover_rc=0; recovered_dir=""; stall_reason=""; stall_detail=""

# 作業コピーが、変更のない main か
on_clean_main() {
  [[ "$(git -C "$repo" branch --show-current 2>/dev/null)" == "main" ]] \
    && [[ -z "$(git -C "$repo" status --porcelain 2>/dev/null)" ]] \
    && git -C "$repo" rev-parse --verify -q HEAD >/dev/null
}

# 作業コピーを書き換える git の操作。git のフック（.git/hooks や core.hooksPath の先）は動かさない
g() { git -C "$repo" -c core.hooksPath=/dev/null "$@"; }

# PMの書きかけを退避して捨て、変更のない main に戻す。
#   戻せたら 0（退避先を recovered_dir に入れる）。戻さない・戻せないなら 1（理由を stall_reason と
#   stall_detail に入れる）。作業コピーの中身は、どのブランチのものも実行・読み込みしない。
recover_wip() {
  local list e p branch head git_dir dest
  local -a entries=() bad=()
  head="$(g rev-parse --verify -q HEAD)" || { stall_reason="作業コピーの HEAD を読めない"; return 1; }
  list="$(mktemp)" || { stall_reason="一時ファイルを作れない"; return 1; }
  if ! g status --porcelain=v1 -z --no-renames --untracked-files=all >"$list"; then
    rm -f "$list"; stall_reason="git status が失敗した"; return 1
  fi
  mapfile -d '' -t entries <"$list"
  rm -f "$list"
  for e in "${entries[@]}"; do
    p="${e:3}"
    [[ "$p" =~ $pm_wip_re ]] || bad+=("$p")
  done
  if (( ${#bad[@]} > 0 )); then
    stall_reason="PMの書きかけとして扱える場所（docs/status/、docs/process/lessons.md）の外に変更がある"
    stall_detail="$(printf '%s\n' "${bad[@]:0:10}")"
    if (( ${#bad[@]} > 10 )); then stall_detail+=$'\n'"ほか $(( ${#bad[@]} - 10 ))件"; fi
    return 1
  fi

  # 退避する（退避できなければ、何も捨てない）
  branch="$(g branch --show-current)"
  dest="$recovered_root/$(date -u +%Y%m%dT%H%M%SZ)-$$"
  if ! { mkdir -p "$dest" && chmod 700 "$recovered_root" \
      && printf '退避した時刻：%s（日本時間）\nブランチ：%s\nHEAD：%s\n' \
           "$(TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M:%S')" "${branch:-（ブランチなし）}" "$head" >"$dest/info.txt" \
      && g status --porcelain=v1 --no-renames --untracked-files=all >"$dest/status.txt" \
      && g diff --binary HEAD >"$dest/worktree.patch" \
      && g diff --binary --cached HEAD >"$dest/index.patch" \
      && g ls-files -z -o --exclude-standard -- "${pm_wip_paths[@]}" \
           | tar -C "$repo" --null -T - -cf "$dest/untracked.tar"; }; then
    stall_reason="書きかけを退避できない（${dest}）"
    return 1
  fi

  # 取り込み・競合の解消の途中なら取りやめる
  git_dir="$(g rev-parse --absolute-git-dir)" || { stall_reason="git のフォルダを読めない"; return 1; }
  if [[ -e "$git_dir/rebase-merge" || -e "$git_dir/rebase-apply" ]]; then
    g rebase --abort >/dev/null 2>&1 || g am --abort >/dev/null 2>&1
  fi
  if [[ -e "$git_dir/MERGE_HEAD" ]]; then g merge --abort >/dev/null 2>&1; fi
  if [[ -e "$git_dir/CHERRY_PICK_HEAD" ]]; then g cherry-pick --abort >/dev/null 2>&1; fi
  if [[ -e "$git_dir/REVERT_HEAD" ]]; then g revert --abort >/dev/null 2>&1; fi
  # 書きかけを捨てる。変更は PMの書きかけの場所の下だけと確かめてあるので、--hard で戻るのもその場所だけ
  if ! { g reset -q --hard HEAD && g clean -fdq -- "${pm_wip_paths[@]}"; }; then
    stall_reason="書きかけを捨てられない（退避先：${dest}）"
    return 1
  fi
  if [[ "$(g branch --show-current)" != "main" ]] && ! g switch -q main; then
    stall_reason="main に戻れない（退避先：${dest}）"
    return 1
  fi
  if ! on_clean_main; then
    stall_reason="戻した後も変更のない main にならない（退避先：${dest}）"
    return 1
  fi
  log "前の周の書きかけ（ブランチ ${branch:-なし}、変更 ${#entries[@]}件）を ${dest} に退避し、変更のない main に戻しました。"
  recovered_dir="$dest"
  # 古い退避（30日より前）は消す
  find "$recovered_root" -mindepth 1 -maxdepth 1 -type d -mtime +30 -exec rm -rf -- {} + 2>/dev/null
  return 0
}

# recover_wip を、サイクルのロックを取ってから行う（動いているサイクルの作業コピーに触らないため）。
#   変更のない main になった（はじめからを含む）なら 0、戻さない・戻せないなら 1、ロックを取れないなら 2
recover_wip_locked() {
  local rc=0
  stall_reason=""; stall_detail=""; recovered_dir=""
  if command -v flock >/dev/null 2>&1; then
    exec 8>"$state_dir/pm-cycle.lock"
    if ! flock -n 8; then
      exec 8>&-
      stall_reason="前のサイクルが動いている（ロック ${state_dir}/pm-cycle.lock）"
      return 2
    fi
  fi
  on_clean_main || recover_wip || rc=1
  # pm-cycle.sh が同じロックを取るので、起動する前に閉じる
  exec 8>&-
  return "$rc"
}

# 知らせの Issue の本文
alert_body() {
  local since=$1 since_text p
  since_text="$(TZ=Asia/Tokyo date -d "@${since}" '+%Y-%m-%d %H:%M')"
  printf '連続運転（`scripts/pm-loop.sh`、仮想マシンの `zero-pm-loop.service`）が、%s（日本時間）ごろから、PMの定例サイクルを起動できていません（%s時間ほど）。止まっている間は、PMが動かず週次報告も出ません。\n\n' \
    "$since_text" "$(( ($(date +%s) - since) / 3600 ))"
  printf -- '- 直近の理由：%s\n' "${stall_reason:-不明}"
  if [[ -n "$stall_detail" ]]; then
    printf -- '- 関係するファイル：\n'
    while IFS= read -r p; do printf -- '  - `%s`\n' "$p"; done <<<"$stall_detail"
  fi
  printf '\n確かめ方（仮想マシンで）：\n\n'
  printf -- '- `journalctl -u zero-pm-loop.service --since @%s`\n' "$since"
  printf -- '- `git -C ~/ZERO status`\n\n'
  printf '直し方の目安は `docs/process/host-setup.md` の手順13にあります。\n\n'
  printf 'この Issue は連続運転が自動で作りました。サイクルが成功すると、連続運転が自分で閉じます。閉じるまでは、同じ知らせを重ねて作りません。\n'
}

# 起動できない状態が続いていることを、GitHub の Issue で知らせる（1件だけ）
notify_owner() {
  local since=$1 number url
  [[ -s "$alert_file" ]] && return 0
  if ! command -v gh >/dev/null 2>&1; then
    log "gh がないため、起動できない状態が続いていることを GitHub で知らせられません。"
    return 0
  fi
  # 既に開いている知らせがあれば、それを使う（手元の記録が消えていても重ねて作らない）
  if ! number="$(find_alert)"; then
    log "GitHub の Issue を確かめられなかったため、知らせは次の周に試します。"
    return 0
  fi
  if [[ -z "$number" ]]; then
    if ! url="$(alert_body "$since" | (cd "$repo" && timeout 60 gh issue create --title "$alert_title" \
        --label owner-decision --body-file -))"; then
      log "知らせの Issue を作れなかったため、次の周に試します。"
      return 0
    fi
    number="${url##*/}"
    log "起動できない状態が続いているため、オーナーに知らせました（${url}）。"
  else
    log "起動できない状態の知らせは、既に Issue #${number} にあります。"
  fi
  if [[ "$number" =~ ^[0-9]+$ ]]; then echo "$number" >"$alert_file"; fi
  return 0
}

# 開いている知らせの Issue の番号（なければ空）
find_alert() {
  (cd "$repo" && timeout 60 gh issue list --label owner-decision --state open --limit 100 \
    --json number,title --jq "map(select(.title == \"${alert_title}\"))[0].number // empty")
}

# サイクルが成功したら、知らせの Issue を閉じる。
#   手元に番号の記録がなくても、起動できない状態が知らせる長さまで続いていたなら、GitHub で探して閉じる
#   （知らせを作った直後に記録が残らなかった場合のため）
close_alert() {
  local now=$1 number="" state since
  since="$(head -n 1 "$stall_file" 2>/dev/null)"
  command -v gh >/dev/null 2>&1 || return 0
  if [[ -s "$alert_file" ]]; then
    number="$(head -n 1 "$alert_file")"
  elif [[ "$since" =~ ^[0-9]+$ ]] && (( now - since >= alert_after )); then
    number="$(find_alert)" || number=""
  fi
  if ! [[ "$number" =~ ^[0-9]+$ ]]; then rm -f "$alert_file"; return 0; fi
  if (cd "$repo" && timeout 60 gh issue close "$number" \
      --comment "連続運転が、PMの定例サイクルを再び起動できました（$(TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M')、日本時間）。自動で閉じます。" >/dev/null); then
    rm -f "$alert_file"
    log "起動できない状態の知らせ（Issue #${number}）を閉じました。"
  elif state="$(cd "$repo" && timeout 60 gh issue view "$number" --json state --jq .state)" && [[ "$state" == "CLOSED" ]]; then
    rm -f "$alert_file"
  else
    log "知らせの Issue #${number} を閉じられなかったため、次に成功した周で試します。"
  fi
}

# 起動できない状態の始まりを記録し、続いていれば知らせる
track_stall() {
  local now=$1 since
  since="$(head -n 1 "$stall_file" 2>/dev/null)"
  if ! [[ "$since" =~ ^[0-9]+$ ]] || (( since > now )); then
    since=$now
    echo "$since" >"$stall_file"
  fi
  if (( now - since >= alert_after )); then
    notify_owner "$since"
  fi
}

# 指定の時刻まで待つ。仮想マシンの一時停止や時計の補正があっても大きくずれないよう、10分ずつ時計を見直す。
sleep_until() {
  local target=$1 now
  while now=$(date +%s); (( now < target )); do
    sleep $(( target - now < 600 ? target - now : 600 ))
  done
}

while true; do
  iteration=$(( iteration + 1 ))
  log "${iteration}周目を始めます。"
  recover_wip_locked
  recover_rc=$?
  if [[ -n "$recovered_dir" ]]; then
    # 次に起動するPMに知らせる（PMが最後まで動いた周で消す）
    export ZERO_PM_RECOVERED="$recovered_dir"
  fi
  if (( recover_rc == 2 )); then
    rc=14
  elif (( recover_rc == 0 )) && on_clean_main; then
    # pm-cycle.sh 全体に時間の上限をかける（Claude の上限は pm-cycle.sh の中にある。git が応答を待ち続けたときなどのため）
    timeout --kill-after=5m "$cycle_timeout" "$repo/scripts/pm-cycle.sh"
    rc=$?
  else
    log "作業コピーが main 以外のブランチにあるか、変更が残っているため、サイクルを起動しません（${stall_reason:-理由不明}。git -C ${repo} status で確かめ、人が直してください）。"
    recover_rc=1
    rc=1
  fi

  now=$(date +%s)
  wait=0
  case "$rc" in
    0)
      fails=0
      log "次の周をすぐ始めます。" ;;
    10)
      fails=0
      wait=$idle_wait
      log "PMが「今は進められる作業がない」としたため、待ちます。" ;;
    11)
      wait=$stopped_wait
      log "運転設定が「停止」のため、待ちます。" ;;
    12)
      resume_at="$(sed -n 's/^resume_at=//p' "$HOME/.local/state/zero/usage-check.kv" 2>/dev/null | head -n 1)"
      if [[ "$resume_at" =~ ^[0-9]+$ ]] && (( resume_at + reset_margin > now && resume_at <= now + max_pause )); then
        wait=$(( resume_at + reset_margin - now ))
        log "使用量が上限に近いため、枠のリセットまで待ちます。"
      else
        wait=$unknown_wait
        log "使用量が上限に近いが、リセット時刻を読み取れないため、少し待って確かめ直します。"
      fi ;;
    13)
      wait=$unknown_wait
      log "使用量を測れなかったため、少し待って確かめ直します。" ;;
    14)
      wait=$busy_wait
      log "前のサイクルが動いているため、待ちます。" ;;
    *)
      fails=$(( fails + 1 ))
      wait=$fail_wait
      for (( i = 1; i < fails && wait < fail_wait_max; i++ )); do wait=$(( wait * 2 )); done
      (( wait > fail_wait_max )) && wait=$fail_wait_max
      if (( rc == 124 || rc == 137 )); then
        log "サイクル全体の時間の上限（${cycle_timeout}）を超えたため、止めました（${fails}回続けて失敗）。"
      else
        log "サイクルが失敗しました（終了コード ${rc}、${fails}回続けて）。"
      fi ;;
  esac

  # 起動できない状態が続いていないかを見る
  case "$rc" in
    0|10)
      unset ZERO_PM_RECOVERED
      close_alert "$now"
      rm -f "$stall_file" ;;
    11|12)
      # 意図した待ち（停止、使用量のリセット待ち）は数えない
      rm -f "$stall_file" ;;
    *)
      if (( recover_rc != 1 )); then
        stall_detail=""
        case "$rc" in
          13) stall_reason="使用量を測れない（Claude Code の更新で使用量の行の形が変わった可能性がある。ADR-0011）" ;;
          14) stall_reason="前のサイクルが動いている（ロック ${state_dir}/pm-cycle.lock）" ;;
          124|137) stall_reason="サイクル全体の時間の上限（${cycle_timeout}）を超えた" ;;
          *) stall_reason="サイクルが失敗した（終了コード ${rc}、${fails}回続けて。ログイン切れなど）" ;;
        esac
      fi
      track_stall "$now" ;;
  esac

  if (( wait > 0 )); then
    log "次の周は $(TZ=Asia/Tokyo date -d "@$(( now + wait ))" '+%Y-%m-%d %H:%M')（日本時間）ごろに始めます（${wait}秒後）。"
    sleep_until $(( now + wait ))
  fi

  if (( max_iterations > 0 && iteration >= max_iterations )); then
    log "${iteration}周で終えます（ZERO_LOOP_MAX_ITERATIONS）。"
    exit 0
  fi
  if on_clean_main; then
    export ZERO_LOOP_FAILS="$fails" ZERO_LOOP_ITERATION="$iteration"
    exec "$repo/scripts/pm-loop.sh"
  fi
  log "作業コピーが変更のない main ではないため、起動し直さずに今の版で続けます。"
done
