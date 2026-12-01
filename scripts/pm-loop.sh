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
# 作業コピーが main 以外のブランチにあるか、変更が残っているときは、そこにあるスクリプトや Claude の設定が
# レビュー前のものかもしれないので、pm-cycle.sh を実行せずに失敗として待つ。
# 作業コピーが変更のない main のときに限り、1周ごとにこのスクリプト自身を起動し直す（main に取り込まれた
# このスクリプトの変更は次の周から効く）。そうでないときは、起動し直さずに今の版のまま続ける。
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
# リセットまで待つのは、この長さまで（週間枠の7日＋余裕）。これより先の時刻は、形の変わった値とみなす
max_pause=$(( 8 * 86400 ))
# 起動し直しても引き継ぐ値
fails="${ZERO_LOOP_FAILS:-0}"
iteration="${ZERO_LOOP_ITERATION:-0}"

log() { echo "$(TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M:%S') [pm-loop] $*"; }

# 作業コピーが、変更のない main か
on_clean_main() {
  [[ "$(git -C "$repo" branch --show-current 2>/dev/null)" == "main" ]] \
    && [[ -z "$(git -C "$repo" status --porcelain 2>/dev/null)" ]] \
    && git -C "$repo" rev-parse --verify -q HEAD >/dev/null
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
  if on_clean_main; then
    # pm-cycle.sh 全体に時間の上限をかける（Claude の上限は pm-cycle.sh の中にある。git が応答を待ち続けたときなどのため）
    timeout --kill-after=5m "$cycle_timeout" "$repo/scripts/pm-cycle.sh"
    rc=$?
  else
    log "作業コピーが main 以外のブランチにあるか、変更が残っているため、サイクルを起動しません（git -C ${repo} status で確かめ、人が直してください）。"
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
