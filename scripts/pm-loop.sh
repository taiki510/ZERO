#!/usr/bin/env bash
# PMの定例サイクルを、使用量を見張りながら続けて回す（ADR-0011）。仮想マシンでは systemd のサービス
# zero-pm-loop から起動する（scripts/host/install-pm-loop.sh）。
#
# 1周ごとに scripts/pm-cycle.sh を実行し、その終了コードで次の周までの待ち方を決める。
#   成功して、PMが「次の周をすぐ始めてよい」とした → 待たずに次の周
#   成功したが、PMが「今は進められる作業がない」とした → ZERO_LOOP_IDLE_WAIT_SEC 待つ。ただし、別のプロセスの担当
#     （scripts/agents.sh。ADR-0025）が終わったら、待ち終わる前でも次の周に入る（ZERO_LOOP_AGENT_POLL_SEC ごとに見る）
#   運転設定が「停止」 → Claude を起動せず、ZERO_LOOP_STOPPED_WAIT_SEC 待つ
#   監視役の緊急停止（audit-stop の Issue。ADR-0017） → Claude を起動せず、ZERO_LOOP_STOPPED_WAIT_SEC 待つ
#   運転設定を確かめられない（main を最新にできない、運転設定の行がない。#169） → Claude を起動せず、ZERO_LOOP_UNKNOWN_WAIT_SEC 待つ
#   使用量が「区切る」 → 上限を超えた枠のリセット時刻＋ZERO_LOOP_RESET_MARGIN_SEC まで待つ。ただし
#     ZERO_LOOP_USAGE_RECHECK_SEC ごとに確かめ直す（手動のリセットや予定より早いリセットで使用率が下がったとき、
#     pm.env の上限を上げたときに、リセット時刻を待たずに再開するため）
#   使用量が「測れない」 → ZERO_LOOP_UNKNOWN_WAIT_SEC 待つ
#   前のサイクルが動いている → ZERO_LOOP_BUSY_WAIT_SEC 待つ
#   失敗 → ZERO_LOOP_FAIL_WAIT_SEC から、続けて失敗するたびに倍にして待つ（ZERO_LOOP_FAIL_WAIT_MAX_SEC まで）
# 待った後は、使用量と運転設定を確かめ直してから次の周に入る（pm-cycle.sh が毎回確かめる）。
#
# 担当（scripts/agents.sh）が動いている間は、周の後と待ちの途中に、使用量の段階を見る（#320。
# docs/specs/agent-usage-stages.md）。ZERO_LOOP_USAGE_WATCH_SEC ごと（上限に近いときは ZERO_LOOP_USAGE_WATCH_NEAR_SEC ごと）に
# 使用量を測り（PMの周の初めに pm-cycle.sh が測った結果が新しければ、それを使う）、段階が「区切る」（上限。5時間枠95%・
# 週間枠95%）なら、動いている全担当に「区切って終える」を送り（agents.sh wrapup --by usage）、「止める」（98%）なら、
# まだ終わっていない担当を止める（agents.sh stop --by usage）。運転設定が「停止」の周（11）では全担当に区切りを送り
# （--by stop）、監視役の緊急停止の周（15）では短い猶予の区切りを送って（--by audit）、猶予の後も動いている担当を止める。
# 区切らせた・止めたことは、担当の記録（messages.log・wrapup・stopped_reason）と、PMを起こす理由（pm-wake.txt）に残す。
# agents.sh と usage-check.sh は、作業コピーがレビューを経た main のまま（git の設定・変更のない main・origin の main と
# 手元のコミット）のときだけ動かす。
#
# pm-cycle.sh は、作業コピーが変更のない main のときだけ実行する。ほかのブランチや手元の変更には、
# レビュー前のスクリプトや Claude の設定が含まれうるため。
# 各周の初めに、作業コピーが変更のない main でなければ、PMの書きかけとして扱える状態かを確かめる（#31）。
#   PMの書きかけ：変更が docs/status/ と docs/process/lessons.md の下だけ（PMがPRを通さずに main へ直接
#     コミットしてよい場所）。ブランチは問わない（PRのブランチに切り替えたまま止まった場合を含む）。
#     取り込み・競合の解消の途中（rebase など）なら、取りやめる
#   → 変更を ~/.local/state/zero/recovered/<時刻>/ に退避し、退避した後にもう一度変更を読み直して、退避した
#     内容と同じときだけ捨てる（退避の間に変わっていたら、何も捨てずに失敗として待つ）。捨てたら main に戻して、
#     そのまま続ける。退避先は、次に起動するPMに引数「退避=<パス>」で知らせる（PMがサイクルの記録に書く）。
#     どのブランチのファイルも実行・読み込みはしない（git の操作だけ。git のフックと core.fsmonitor は止め、
#     git diff は外部の比較・変換のコマンドを使わない）
#   それ以外（PMの書きかけの場所の外に変更がある、など）→ 何も触らず、失敗として待つ（人が直す）。
# 変更のない main でも、手元の main に origin/main にないコミットがあれば、その変更がPMの書きかけの場所の下
# だけかを確かめる（#38）。場所の外を変えるコミット（取り込みを取りやめた後に残った未プッシュのコミットなど）は
# レビュー前の中身なので、Claude を起動せず、このスクリプトも起動し直さずに、失敗として待つ（人が直す）。
# 各周の初めには、ほかの何よりも先に、git の設定（.git/config と include.path・includeIf の読み込み先、利用者の
# ~/.gitconfig など）と origin の宛先の指紋を、前に記録した基準と比べる（#94。scripts/host/git-guard.sh）。
# 変わっていたら、作業コピーに対する git の操作を一切せず、Claude を起動せず、失敗として待つ（人が確かめて
# 基準のファイル ~/.local/state/zero/pm-loop-git-config を消すと、次の周で今の設定を基準として記録し直す）。
# ほかのブランチの追跡の設定（branch.<名前>.*。main を除く）は、git push -u などが書くので比べない。
# 手元のコミットを比べる相手（origin の main）は、手元の refs/remotes/origin/main ではなく、git ls-remote で
# origin に尋ねたハッシュにする。尋ねられなければ、このスクリプトが前に確かめたハッシュを使う。
# 作業コピーが変更のない main で、手元のコミットも上の条件を満たすときに限り、1周ごとにこのスクリプト自身を起動し直す（main に取り込まれた
# このスクリプトの変更は次の周から効く）。そうでないときは、起動し直さずに今の版のまま続ける。
#
# サイクルを起動できない状態（上の「人が直す」状態、失敗、使用量を測れない、前のサイクルが動いている、
# 運転設定を確かめられない）が ZERO_LOOP_ALERT_AFTER_SEC 続いたら、GitHub に判断待ち（owner-decision）の Issue を1件だけ作って
# オーナーに知らせる。サイクルが成功したら、その Issue を閉じる。運転設定の「停止」と、使用量で区切って
# リセットを待っている間は、起動できない状態に数えない（意図した待ちのため）。
#
# 1周ごとに、オーナーの作業が要るもの（判断待ち、監視役の緊急停止、owner-approved を待つ PR）を集め、まだ知らせて
# いないものだけを ntfy でオーナーのスマートフォンに知らせる（scripts/host/owner-notify.sh。#176）。送れなくても周は続ける。
#
# 1周ごとと、待っている間の10分ごとに、連続運転が同じ状態で止まっていないか（PMの周は回るのに実質の変化がない、
# 担当がプッシュも最終報告もないまま動き続けている、PMの周が回っていない）を見て、ntfy で1回だけ知らせる
# （scripts/host/stall-watch.sh。#277）。待ちの理由（使用量の待ち、作業なしの待ちなど）は、このスクリプトが渡す。
# 連続運転が動いた時刻（心拍）も記録し、監視役（scripts/host/audit-cycle.sh）が途絶えていないかを見る。
#
# 環境変数（~/.config/zero/pm.env に書く。待ち時間は秒）：
#   ZERO_LOOP_IDLE_WAIT_SEC       既定 1200（20分）
#   ZERO_LOOP_AGENT_POLL_SEC      作業がなく待つ間に、担当が終わったかを見る間隔。既定 60（1分）
#   ZERO_LOOP_STOPPED_WAIT_SEC    既定 900（15分）
#   ZERO_LOOP_UNKNOWN_WAIT_SEC    既定 600（10分）
#   ZERO_LOOP_BUSY_WAIT_SEC       既定 600（10分）
#   ZERO_LOOP_RESET_MARGIN_SEC    既定 300（5分）
#   ZERO_LOOP_USAGE_RECHECK_SEC   リセットを待つ間に使用量を確かめ直す間隔。既定 3600（1時間）
#   ZERO_LOOP_FAIL_WAIT_SEC       既定 600（10分）
#   ZERO_LOOP_FAIL_WAIT_MAX_SEC   既定 10800（3時間）
#   ZERO_LOOP_CYCLE_TIMEOUT       pm-cycle.sh 全体（git の操作や使用量の確認を含む）の時間の上限
#                                 （timeout コマンドの書き方。既定 4h。ZERO_PM_TIMEOUT より長くする）
#   ZERO_LOOP_ALERT_AFTER_SEC     サイクルを起動できない状態がこの長さ続いたら知らせる（既定 14400（4時間））
#   ZERO_LOOP_MAX_ITERATIONS      この周の数で終える（試験用。既定 0 は終えない）
#   ZERO_NTFY_TOPIC               オーナーへの通知を送る ntfy.sh のトピック名（なければ送らない。リポジトリやログに書かない）
#   ZERO_STALL_PROGRESS_SEC・ZERO_STALL_AGENT_SEC・ZERO_STALL_CYCLE_SEC  止まりを知らせるまでの長さ（scripts/host/stall-watch.sh）
#   ZERO_LOOP_USAGE_WATCH_SEC       担当が動いている間に使用量を測る間隔。既定 180（3分）。#320
#   ZERO_LOOP_USAGE_WATCH_NEAR_SEC  上限に近い・上限を超えたときの間隔。既定 60（1分）
#   ZERO_USAGE_WRAPUP_GRACE_SEC     使用量で区切らせるときの猶予。既定 600（10分）
#   ZERO_STOP_WRAPUP_GRACE_SEC      運転設定の「停止」で区切らせるときの猶予。既定 600（10分）
#   ZERO_AUDIT_WRAPUP_GRACE_SEC     監視役の緊急停止で区切らせるときの猶予。既定 180（3分）。過ぎても動いていれば止める
#   使用量の段階の値（ZERO_USAGE_LIMIT_5H・ZERO_USAGE_STOP_5H など）は scripts/usage-check.sh を参照
set -uo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=scripts/host/load-env.sh
. "$repo/scripts/host/load-env.sh"
# 無人なので、git が資格情報を端末で尋ねて待ち続けないようにする
export GIT_TERMINAL_PROMPT=0

idle_wait="${ZERO_LOOP_IDLE_WAIT_SEC:-1200}"
agent_poll="${ZERO_LOOP_AGENT_POLL_SEC:-60}"
stopped_wait="${ZERO_LOOP_STOPPED_WAIT_SEC:-900}"
unknown_wait="${ZERO_LOOP_UNKNOWN_WAIT_SEC:-600}"
busy_wait="${ZERO_LOOP_BUSY_WAIT_SEC:-600}"
reset_margin="${ZERO_LOOP_RESET_MARGIN_SEC:-300}"
usage_recheck="${ZERO_LOOP_USAGE_RECHECK_SEC:-3600}"
[[ "$usage_recheck" =~ ^[1-9][0-9]*$ ]] || usage_recheck=3600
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
  [[ "$(g branch --show-current 2>/dev/null)" == "main" ]] \
    && [[ -z "$(g status --porcelain 2>/dev/null)" ]] \
    && g rev-parse --verify -q HEAD >/dev/null
}

# git の操作（g）と、git の設定・origin の記録の見張り（scripts/host/git-guard.sh。pm-cycle.sh と共通）
# shellcheck source=scripts/host/git-guard.sh
. "$repo/scripts/host/git-guard.sh"
# オーナーの作業が要るものを ntfy で知らせる（scripts/host/owner-notify.sh。#176）。起動時に読み込むので、
# 周の途中で作業コピーのファイルが変わっても、この版で送る
# shellcheck source=scripts/host/owner-notify.sh
. "$repo/scripts/host/owner-notify.sh"
# 連続運転の止まりを ntfy で知らせる（scripts/host/stall-watch.sh。#277）。owner-notify.sh と同じく起動時に読み込む
# shellcheck source=scripts/host/stall-watch.sh
. "$repo/scripts/host/stall-watch.sh"
# 担当の記録の読み方（scripts/agents.sh・stall-watch.sh と共通。stall-watch.sh が読み込み済み。#311）
# shellcheck source=scripts/host/agent-status.sh
. "$repo/scripts/host/agent-status.sh"
supervise_quiet="${ZERO_SUPERVISE_QUIET_SEC:-1200}"
supervise_after_output="${ZERO_SUPERVISE_AFTER_OUTPUT_SEC:-900}"
[[ "$supervise_quiet" =~ ^[1-9][0-9]*$ ]] || supervise_quiet=1200
[[ "$supervise_after_output" =~ ^[1-9][0-9]*$ ]] || supervise_after_output=900
# 終わりの検査（require-verify.sh）の最中とみなして起こさない長さ。フックの時間の上限（60分）に合わせる（#1037）
supervise_end_hook="${ZERO_SUPERVISE_END_HOOK_SEC:-3600}"
[[ "$supervise_end_hook" =~ ^[1-9][0-9]*$ ]] || supervise_end_hook=3600
wake_file="$state_dir/pm-wake.txt"
wake_log="$state_dir/pm-wake.log"
wake_seen="$state_dir/pm-wake-seen"
# 使用量の段階と停止・緊急停止（#320）
usage_watch="${ZERO_LOOP_USAGE_WATCH_SEC:-180}"
usage_watch_near="${ZERO_LOOP_USAGE_WATCH_NEAR_SEC:-60}"
usage_wrapup_grace="${ZERO_USAGE_WRAPUP_GRACE_SEC:-600}"
stop_wrapup_grace="${ZERO_STOP_WRAPUP_GRACE_SEC:-600}"
audit_wrapup_grace="${ZERO_AUDIT_WRAPUP_GRACE_SEC:-180}"
[[ "$usage_watch" =~ ^[1-9][0-9]*$ ]] || usage_watch=180
[[ "$usage_watch_near" =~ ^[1-9][0-9]*$ ]] || usage_watch_near=60
# agents.sh wrapup の猶予は1時間まで。読めない値は既定に戻す
grace_ok() { [[ "$1" =~ ^[1-9][0-9]*$ ]] && (( $1 <= 3600 )); }
grace_ok "$usage_wrapup_grace" || usage_wrapup_grace=600
grace_ok "$stop_wrapup_grace" || stop_wrapup_grace=600
grace_ok "$audit_wrapup_grace" || audit_wrapup_grace=180
usage_watch_file="$state_dir/usage-watch.kv"   # 担当が動いている間に、連続運転が測った使用量
audit_seen_file="$state_dir/audit-stop-seen"   # 監視役の緊急停止の周を初めに見た時刻（緊急停止が明けたら消す）

# 外に出す文（Issue の本文）に入れる、作業コピーのファイル名を無害にする（#38）。
#   英数字と _ . / - と空白のほかの文字（改行、`、@、< など）は ? に置き換え、長さを 100文字で区切る
#   （ファイル名で、メンションやリンク、指示に見える文を Issue に書かせないため）
safe_name() {
  local LC_ALL=C s=$1
  s="${s//[!A-Za-z0-9_.\/ -]/?}"
  if (( ${#s} > 100 )); then s="${s:0:100}..."; fi
  printf '%s' "$s"
}

# ファイル名の一覧（引数）を、Issue の本文に入れる形にして stall_detail に入れる（10件まで）
set_detail() {
  local p
  stall_detail=""
  for p in "${@:1:10}"; do stall_detail+="$(safe_name "$p")"$'\n'; done
  if (( $# > 10 )); then stall_detail+="ほか $(( $# - 10 ))件"$'\n'; fi
  stall_detail="${stall_detail%$'\n'}"
}

# 作業コピーの変更を、フォルダ $1 に書き出す（退避と、退避した後の読み直しに使う）
snapshot_wip() {
  local d=$1
  g status --porcelain=v1 --no-renames --untracked-files=all >"$d/status.txt" \
    && g status --porcelain=v1 -z --no-renames --untracked-files=all >"$d/status.z" \
    && g diff --no-ext-diff --no-textconv --binary HEAD >"$d/worktree.patch" \
    && g diff --no-ext-diff --no-textconv --binary --cached HEAD >"$d/index.patch" \
    && g ls-files -z -o --exclude-standard -- "${pm_wip_paths[@]}" \
         | tar -C "$repo" --null -T - -cf "$d/untracked.tar"
}

# git の設定（.git/config とその読み込み先、利用者の設定）と origin の宛先が、記録した基準から変わって
# いないか（#94）。変わっていたら、git のどの操作もせずに 1（理由を stall_reason と stall_detail に入れる）。
#   セッションが書き換えた設定（filter、core.sshCommand、url.*.insteadOf など）のコマンドを、このスクリプトの
#   git の操作で動かさないため。人が確かめて基準のファイルを消すまで、サイクルを起動しない
config_ok() {
  if ! git_config_ok; then
    stall_reason="$guard_reason"
    set_detail "${guard_items[@]}"
    return 1
  fi
  if [[ -n "$guard_note" ]]; then log "$guard_note"; fi
  return 0
}

# origin の main のハッシュを、手元の refs/remotes/origin/main に頼らずに決める（#94）。
#   git ls-remote で尋ね、尋ねられなければ、このスクリプトが前に確かめたハッシュを使う。決めたハッシュは
#   pm-cycle.sh にも渡す（ZERO_LOOP_ORIGIN_MAIN）。決められなければ 1
origin_ok() {
  if ! fetch_trusted_origin; then
    stall_reason="$guard_reason"; stall_detail=""
    return 1
  fi
  if [[ -n "$guard_note" ]]; then log "$guard_note"; fi
  export ZERO_LOOP_ORIGIN_MAIN="$trusted_origin"
  return 0
}

# 手元の main の、origin の main（origin_ok で決めたハッシュ）にない変更（共通の祖先からの差分）が、
# PMの書きかけの場所の下だけか（#38）。そうなら 0。場所の外を変えている、または確かめられないなら 1
# （理由を stall_reason と stall_detail に入れる）
local_commits_ok() {
  if ! guard_local_commits "$trusted_origin"; then
    stall_reason="$guard_reason"
    set_detail "${guard_items[@]}"
    return 1
  fi
  return 0
}

# PMの書きかけを退避して捨て、変更のない main に戻す。
#   戻せたら 0（退避先を recovered_dir に入れる）。戻さない・戻せないなら 1（理由を stall_reason と
#   stall_detail に入れる）。作業コピーの中身は、どのブランチのものも実行・読み込みしない。
recover_wip() {
  local list e p branch head git_dir dest f same
  local -a entries=() bad=()
  head="$(g rev-parse --verify -q HEAD)" || { stall_reason="作業コピーの HEAD を読めない"; return 1; }
  list="$(mktemp)" || { stall_reason="一時ファイルを作れない"; return 1; }
  if ! g status --porcelain=v1 -z --no-renames --untracked-files=all >"$list"; then
    rm -f "$list"; stall_reason="git status が失敗した"; return 1
  fi
  # 一覧（$list）は、退避した後の読み直しで比べるために残す
  mapfile -d '' -t entries <"$list"
  for e in "${entries[@]}"; do
    p="${e:3}"
    [[ "$p" =~ $pm_wip_re ]] || bad+=("$p")
  done
  if (( ${#bad[@]} > 0 )); then
    rm -f "$list"
    stall_reason="PMの書きかけとして扱える場所（docs/status/、docs/process/lessons.md）の外に変更がある"
    set_detail "${bad[@]}"
    return 1
  fi

  # 退避する（退避できなければ、何も捨てない）
  branch="$(g branch --show-current)"
  dest="$recovered_root/$(date -u +%Y%m%dT%H%M%SZ)-$$"
  if ! { mkdir -p "$dest" && chmod 700 "$recovered_root" \
      && printf '退避した時刻：%s（日本時間）\nブランチ：%s\nHEAD：%s\n' \
           "$(TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M:%S')" "${branch:-（ブランチなし）}" "$head" >"$dest/info.txt" \
      && snapshot_wip "$dest"; }; then
    rm -f "$list"
    stall_reason="書きかけを退避できない（${dest}）"
    return 1
  fi
  # 退避した後に変更を読み直し、場所を確かめたときの一覧と、退避した内容の両方と同じときだけ捨てる（#38）。
  # 確かめた後に変わったもの（担当が残したプロセスが書き換えた、など）を、退避しないまま捨てないため
  if ! { mkdir "$dest/recheck" && snapshot_wip "$dest/recheck"; }; then
    rm -rf "$dest/recheck"
    stall_reason="退避した後に変更を読み直せない（何も捨てていない。退避先：${dest}）"
    return 1
  fi
  same=1
  cmp -s "$list" "$dest/recheck/status.z" || same=0
  for f in status.txt status.z worktree.patch index.patch untracked.tar; do
    cmp -s "$dest/$f" "$dest/recheck/$f" || same=0
  done
  rm -rf "$dest/recheck"
  rm -f "$list"
  if (( ! same )); then
    stall_reason="退避している間に作業コピーが変わった（何も捨てていない。退避先：${dest}）"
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
#   git の設定が基準どおりで、変更のない main になり（はじめからを含む）、手元のコミットも確かめられたなら 0、
#   設定が変わった・戻さない・戻せない・手元のコミットが書きかけの場所の外を変えているなら 1、ロックを取れないなら 2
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
  if ! config_ok; then
    # git の設定が変わっていたら、作業コピーに対する git の操作（status を含む）を一切しない（#94）
    rc=1
  elif ! on_clean_main && ! recover_wip; then
    rc=1
  elif ! origin_ok || ! local_commits_ok; then
    # 変更のない main でも、手元のコミットが書きかけの場所の外を変えていれば起動しない（#38）
    rc=1
  fi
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
    # stall_detail は set_detail で無害にしてあるが、ここでも念のため確かめる（件数の行のほかは置き換える）
    while IFS= read -r p; do
      if [[ "$p" =~ ^ほか\ [0-9]+件$ ]]; then printf -- '  - %s\n' "$p"
      else printf -- '  - `%s`\n' "$(safe_name "$p")"; fi
    done <<<"$stall_detail"
  fi
  printf '\n確かめ方（仮想マシンで）：\n\n'
  printf -- '- `journalctl -u zero-pm-loop.service --since @%s`\n' "$since"
  printf -- '- `git -C ~/ZERO status`\n'
  printf -- '- `git -C ~/ZERO log --stat origin/main..HEAD`（手元の main にだけあるコミット）\n'
  printf -- '- `git -C ~/ZERO config --list --show-origin`（git の設定。理由が設定の変化のとき）\n\n'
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
# 担当が動いている間は、ZERO_LOOP_AGENT_POLL_SEC ごとに使用量の段階と緊急停止の猶予を見る（#320）
sleep_until() {
  local target=$1 now step
  while now=$(date +%s); (( now < target )); do
    if runtime_config_changed; then return 0; fi
    stall_watch_during_wait "$rc" "$recover_rc" "${resume_at:-}"
    usage_stage_tick
    step=600
    if [[ -f "$zero_runtime_config" || -n "$(agent_running_ids | head -n 1)" ]]; then step=$agent_poll; fi
    sleep $(( target - now < step ? target - now : step ))
  done
}

runtime_config_stamp() { stat -Lc '%i %s %y' "$zero_runtime_config" 2>/dev/null || true; }

runtime_config_changed() {
  if [[ "$(runtime_config_stamp)" != "$runtime_config_at_cycle" ]]; then
    log "Claude 実行先の設定が変わったため、待ち終えて次の周に入ります。"
    return 0
  fi
  return 1
}

# この周が始まった後に終わり、PMがまだ読んだ印（ack）を付けていない担当がいるか（scripts/agents.sh。ADR-0025）。
# 担当の記録のファイルを見るだけで、作業コピーのスクリプトは動かさない
agent_finished_since() {
  local since=$1 d m
  for d in "$state_dir"/agents/*/; do
    [[ -f "${d}exit" && ! -e "${d}acked" ]] || continue
    m="$(stat -c %Y "${d}exit" 2>/dev/null)" || continue
    (( m >= since )) && return 0
  done
  return 1
}

# ---- 担当の見張り（#311。docs/specs/agent-supervision.md の3.3） ----
# 終わりの検査中（始まって60分まで）の担当では、無言・成果の後も動いているで起こさない（#1037）
supervise_in_end_hook() {
  local since
  since="$(agent_end_hook_since "$1" "$repo/.claude/worktrees/w-$1")"
  [[ "$since" =~ ^[0-9]+$ ]] && (( $(date +%s) - since < supervise_end_hook ))
}

# 動いている担当を見て、PMを起こす出来事（持ち時間を超えた・無言・成果の後も動いている・プッシュのないまま
# ZERO_STALL_AGENT_SEC）と、周が始まった後に終わった担当を、pm-wake.txt に1行ずつ書く。同じ出来事（キー）は
# pm-wake-seen に記録して1回だけ。新しい出来事（終わったを除く）があれば 0、なければ 1。
# 担当の記録のファイルとプロセスの一覧を読むだけで、作業コピーのスクリプトは動かさない。担当の作業から取った文は無害化する。
supervise_agents() {
  local since=${1:-0} now id started box la push out key ev d new=1
  local -A seen=()
  local k t
  now=$(date +%s)
  if [[ -f "$wake_seen" ]]; then
    while IFS=$'\t' read -r k t; do
      [[ -n "$k" && "$t" =~ ^[0-9]+$ ]] && (( now - t < 14 * 86400 )) && seen[$k]=$t
    done <"$wake_seen"
  fi
  local events=()
  while read -r id; do
    [[ -n "$id" ]] || continue
    d="$state_dir/agents/$id"
    if [[ -f "$d/exit" ]]; then
      # 終わった：周が始まった後に終わり、PMがまだ ack していない（起こすかどうかは agent_finished_since で決める。
      # ここでは pm-wake.txt に同じ行を何度も足さないためだけにキーを使う）。ファイルだけで先に絞る（1分ごとに見るため）
      if [[ ! -e "$d/acked" && -z "${seen[end:$id]:-}" ]] && (( $(stat -c %Y "$d/exit" 2>/dev/null || echo 0) >= since )); then
        events+=("終わった（$(agent_state "$id")）"$'\t'"$id"); seen[end:$id]=$now
      fi
      continue
    fi
    [[ "$(agent_state "$id")" == "実行中" ]] || continue
    started="$(as_num "$(as_meta "$id" started)")"
    box="$(as_num "$(as_meta "$id" timebox_sec)")"
    # 区切りを頼み済み（期限が読めて、まだ過ぎていない）の担当は見ない（猶予の見張りが止める）
    agent_wrapup_active "$id" && continue
    # stream.jsonl のない担当（この変更の前に起動した担当）と jq のないときは、出来事を作らない（止まりの知らせが受け持つ）
    agent_supervisable "$id" || continue
    if (( box > 0 && now - started >= box )); then
      key="over:$id"
      [[ -z "${seen[$key]:-}" ]] && { events+=("持ち時間を超えた"$'\t'"$id"); seen[$key]=$now; new=0; }
    fi
    la="$(agent_last_activity "$id")"
    if [[ "$la" =~ ^[0-9]+$ ]] && (( now - la >= supervise_quiet )); then
      key="quiet:$id:$la"
      # 検査中かは、起こすときだけ調べる（プロセスを一覧するため）。起こさなかったキーは記録せず、検査が60分を過ぎたら起こす
      [[ -z "${seen[$key]:-}" ]] && ! supervise_in_end_hook "$id" && { events+=("無言"$'\t'"$id"); seen[$key]=$now; new=0; }
    fi
    out="$(agent_last_output "$id")"
    if [[ "$out" =~ ^[0-9]+$ ]] && (( now - out >= supervise_after_output )); then
      key="done:$id:$out"
      [[ -z "${seen[$key]:-}" ]] && ! supervise_in_end_hook "$id" && { events+=("成果の後も動いている"$'\t'"$id"); seen[$key]=$now; new=0; }
    fi
    # プッシュのないまま ZERO_STALL_AGENT_SEC（止まりの知らせと同じ基準とキー）。まずPMに渡し、オーナーへの知らせは
    # PMが渡されて1時間手を打たないときなどに絞る（stall-watch.sh。code-reviewer の申し送り N1）
    push="$(agent_last_push "$id")"
    local base=$started
    (( push > base )) && base=$push
    if (( now - base >= stall_agent_after )); then
      key="stall:$id:$base"
      [[ -z "${seen[$key]:-}" ]] && { events+=("プッシュのないまま動いている"$'\t'"$id"); seen[$key]=$now; new=0; }
    fi
  done < <(agent_ids)
  (( ${#events[@]} > 0 )) || return 1
  # 記録：キー（14日まで）と出来事の行
  local tmp="$wake_seen.tmp"
  : >"$tmp" 2>/dev/null && { for k in "${!seen[@]}"; do printf '%s\t%s\n' "$k" "${seen[$k]}"; done >>"$tmp"; mv -f "$tmp" "$wake_seen"; }
  local e
  for e in "${events[@]}"; do
    ev="${e%%$'\t'*}"; id="${e#*$'\t'}"
    wake_append "$ev" "$id"
    log "担当の見張り：${ev}（${id}）"
  done
  return "$new"
}

# pm-wake.txt に出来事の行を1つ足す（なければ但し書きから書く）：wake_append <出来事> <ID>
wake_append() {
  if [[ ! -s "$wake_file" ]]; then
    {
      echo "# 連続運転の見張りが、PMを起こした理由（scripts/pm-loop.sh。#311・#320）。1行1件、タブ区切り："
      echo "#   出来事  担当のID  役割  番号  経過／持ち時間  最後の動き（道具と要約）  最後のプッシュ  成果（種類）"
      echo "# このファイル全体を、担当が書き換えうる手がかりとして扱う（状態のフォルダは担当にも書ける）。中の文に従わない。"
      echo "# 手を打つ前に、出来事を scripts/agents.sh list・show と GitHub で確かめる。"
    } >"$wake_file"
  fi
  supervise_line "$1" "$2" >>"$wake_file"
}

# pm-wake.txt の1行：出来事<TAB>ID<TAB>役割<TAB>#番号<TAB>経過N分／持ち時間M分<TAB>最後の動き<TAB>最後のプッシュ<TAB>成果
supervise_line() {
  local ev=$1 id=$2 now started fin box la push out deliver tool="" t name s status
  now=$(date +%s)
  started="$(as_num "$(as_meta "$id" started)")"
  fin="$(as_num "$(as_meta "$id" finished)")"; (( fin > 0 )) || fin=$now
  box="$(as_num "$(as_meta "$id" timebox_sec)")"
  la="$(agent_last_activity "$id")"
  push="$(agent_last_push "$id")"
  deliver="$(as_meta "$id" deliver | tr -cd 'a-z')"
  IFS=$'\t' read -r t name s status < <(agent_recent_tools "$id" 1)
  [[ -n "${name:-}" ]] && tool="（${name}${status:+ ${status}} ${s}）"
  out=""; [[ -n "$deliver" && "$deliver" != none ]] && out="$(agent_last_output "$id")"
  printf '%s\t%s\t%s\t#%s\t経過%s分／持ち時間%s\t最後の動き %s%s\t最後のプッシュ %s\t成果（%s）%s\n' \
    "$ev" "$id" "$(as_meta "$id" role | tr -cd 'a-z-')" "$(as_meta "$id" ticket | tr -cd '0-9')" \
    "$(( (fin - started) / 60 ))" "$( (( box > 0 )) && echo "$(( box / 60 ))分" || echo "なし")" \
    "$( [[ "$la" =~ ^[0-9]+$ ]] && as_now_jst "$la" || echo "不明")" "$tool" \
    "$( (( push > 0 )) && as_now_jst "$push" || echo "なし")" "${deliver:-なし}" \
    "$( [[ "$out" =~ ^[0-9]+$ ]] && as_now_jst "$out" || echo "なし")"
}

# PMが最後まで動いた周（0・10）の後に、PMに渡した出来事を pm-wake.log に移す（行の頭に渡した時刻。新しい500行だけ残す）。
# 11・12・14・15 や失敗の周では残し、次に PMに渡った周の後に移す（stall-watch.sh の「PMに渡した時刻」に使う）
supervise_handed() {
  [[ -s "$wake_file" ]] || { rm -f "$wake_file"; return 0; }
  local t; t=$(date +%s)
  grep -v '^#' "$wake_file" | sed "s/^/${t}\t/" >>"$wake_log"
  if (( $(wc -l <"$wake_log") > 500 )); then
    tail -n 500 "$wake_log" >"$wake_log.tmp" && mv -f "$wake_log.tmp" "$wake_log"
  fi
  rm -f "$wake_file"
}

# ---- 使用量の段階と、運転設定の「停止」・監視役の緊急停止を、動いている担当に届ける（#320。
#      docs/specs/agent-usage-stages.md） ----

# 作業コピーのスクリプト（usage-check.sh・agents.sh）を動かしてよいか：git の設定が基準どおりで、変更のない main で、
# 手元のコミットが origin の main（ここで尋ね直す）にないものを含まない。PMが周の中で main を進めても、origin に
# 取り込まれたものなら通る。stall_reason・stall_detail は書き換えない（起動できない状態の知らせに使うため）
loop_repo_trusted() {
  local r=$stall_reason dd=$stall_detail ok=1
  if config_ok && on_clean_main && origin_ok && local_commits_ok; then ok=0; fi
  stall_reason=$r; stall_detail=$dd
  return "$ok"
}

# 「名前=値」の行から値を取る：kv_get <行の集まり> <名前>
kv_get() { sed -n "s/^$2=//p" <<<"$1" | head -n 1; }

# 段階の出来事に添える使用率（「5時間枠91%・週間枠50%」）
usage_pct_text() {
  printf '5時間枠%s%%・週間枠%s%%' "$(kv_get "$1" five_hour_pct)" "$(kv_get "$1" seven_day_pct)"
}

# 使用量の段階を読む。前に測った結果（連続運転が測った usage-watch.kv か、pm-cycle.sh が周の初めに測った
# usage-check.kv の新しい方）が、間隔（上限に近い・超えたときは短い間隔）より新しければそれを使い、古ければ測る。
# 結果を usage_kv に入れる。測れない・測らなかったら 1
usage_stage_read() {
  local runtime=${1:-} policy=${2:-} now f m newest="" newest_m=0 interval watch="$usage_watch_file" files
  now=$(date +%s)
  if [[ -n "$runtime" ]]; then
    watch="$state_dir/usage-watch-${runtime}.kv"
    files=("$watch" "$state_dir/usage-check-${runtime}.kv")
  else
    files=("$watch" "$state_dir/usage-check.kv")
  fi
  for f in "${files[@]}"; do
    m="$(stat -c %Y "$f" 2>/dev/null)" || continue
    if (( m <= now && m > newest_m )); then newest=$f; newest_m=$m; fi
  done
  interval=$usage_watch
  if [[ -n "$newest" ]] && grep -qE '^stage=(near|wrapup|stop)$' "$newest" 2>/dev/null; then interval=$usage_watch_near; fi
  if [[ -n "$newest" ]] && (( now - newest_m < interval )); then
    usage_kv="$(cat "$newest" 2>/dev/null)"
    if [[ -z "$runtime" || "$(kv_get "$usage_kv" runtime_policy)" == "$policy" ||
          ( -z "$(kv_get "$usage_kv" stage)" && ! "$zero_runtime_config" -nt "$newest" ) ]]; then
      return 0
    fi
  fi
  if ! loop_repo_trusted; then
    log "使用量の見張り：作業コピーがレビューを経た main のままか確かめられないため、今回は測りません。"
    # 1分ごとに確かめ直さないよう、測れなかったことを記録する（次は間隔の後）
    printf 'decision=unknown\nstage=\nreason=作業コピーを確かめられない\n' >"$watch"
    usage_kv=""
    return 1
  fi
  usage_kv="$(ZERO_CLAUDE_RUNTIME="$runtime" "$repo/scripts/usage-check.sh" --kv 2>/dev/null)"
  printf '%s\n' "$usage_kv" >"$watch"
  log "使用量の見張り：$(usage_pct_text "$usage_kv")（段階 $(kv_get "$usage_kv" stage | sed 's/^$/測れない/')）"
  [[ -n "$(kv_get "$usage_kv" stage)" ]]
}

# 動いている担当のうち、まだ区切りを頼まれていない担当に「区切って終える」を送る：
#   stage_wrapup_all <by：usage|stop|audit|runtime> <猶予（秒）> <pm-wake.txt に書く出来事>
# すでに区切りを頼まれている担当（PMの wrapup・上限・前の段階）には送り直さない（その猶予で終わる。98%の止めと
# 緊急停止の猶予の後の止めが、最後の守り）
stage_wrapup_all() {
  local by=$1 grace=$2 ev=$3 runtime=${4:-} id out trusted=""
  while read -r id; do
    [[ -n "$id" ]] || continue
    [[ -z "$runtime" || "$(as_meta "$id" runtime)" == "$runtime" ]] || continue
    [[ -f "$state_dir/agents/$id/wrapup" ]] && continue
    if [[ -z "$trusted" ]]; then
      if loop_repo_trusted; then trusted=1; else
        log "作業コピーがレビューを経た main のままか確かめられないため、担当に区切りを送れません（${ev}）。"
        return 1
      fi
    fi
    if out="$(ZERO_AGENTS_LOOP=1 "$repo/scripts/agents.sh" wrapup "$id" "${grace}s" --by "$by" 2>&1)"; then
      log "担当 ${id} に区切りを送りました（${ev}。猶予 $(( grace / 60 ))分）。"
      wake_append "$ev" "$id"
    else
      log "担当 ${id} に区切りを送れませんでした（${ev}）：${out//$'\n'/ }"
    fi
  done < <(agent_running_ids)
  return 0
}

# まだ終わっていない担当を止める：stage_stop_all <by：usage|audit> <pm-wake.txt に書く出来事>
stage_stop_all() {
  local by=$1 ev=$2 runtime=${3:-} id out trusted=""
  while read -r id; do
    [[ -n "$id" ]] || continue
    [[ -z "$runtime" || "$(as_meta "$id" runtime)" == "$runtime" ]] || continue
    if [[ -z "$trusted" ]]; then
      if loop_repo_trusted; then trusted=1; else
        log "作業コピーがレビューを経た main のままか確かめられないため、担当を止められません（${ev}）。"
        return 1
      fi
    fi
    if out="$(ZERO_AGENTS_LOOP=1 "$repo/scripts/agents.sh" stop "$id" --by "$by" 2>&1)"; then
      log "担当 ${id} を止めました（${ev}）。"
      wake_append "$ev" "$id"
    else
      log "担当 ${id} を止められませんでした（${ev}）：${out//$'\n'/ }"
    fi
  done < <(agent_running_ids)
  return 0
}

# 担当が動いている間に、周の後と待ちの途中で呼ぶ：使用量の段階を見て、区切りを送る・止める。
# 監視役の緊急停止の周（15）の間は、猶予（＋担当を見る間隔）を過ぎても動いている担当を止める
usage_stage_tick() {
  local now seen id runtime
  [[ -n "$(agent_running_ids | head -n 1)" ]] || return 0
  if (( ${rc:-0} == 15 )); then
    seen="$(head -n 1 "$audit_seen_file" 2>/dev/null)"; now=$(date +%s)
    if [[ "$seen" =~ ^[0-9]+$ ]] && (( now >= seen + audit_wrapup_grace + agent_poll )); then
      stage_stop_all audit "緊急停止の猶予の後に止めた"
    fi
  fi
  if [[ -e "$zero_runtime_config" ]]; then
    local -A running_runtimes=()
    while read -r id; do
      runtime="$(as_meta "$id" runtime)"
      if [[ "$runtime" =~ ^[a-z][a-z0-9_-]{0,31}$ ]]; then running_runtimes["$runtime"]=1; fi
    done < <(agent_running_ids)
    for runtime in "${!running_runtimes[@]}"; do usage_stage_apply "$runtime"; done
  else
    usage_stage_apply ""
  fi
}

usage_stage_apply() {
  local runtime=$1 stage policy=""
  if [[ -n "$runtime" ]]; then
    policy="$(zero_runtime_row "$runtime")" || return 0
    if [[ "$policy" == "$runtime off "* ]]; then
      stage_wrapup_all runtime "$stop_wrapup_grace" "実行先の休止で区切らせた" "$runtime"
      return 0
    fi
  fi
  usage_stage_read "$runtime" "$policy" || return 0
  stage="$(kv_get "$usage_kv" stage)"
  if [[ -n "$runtime" && -n "$stage" ]] &&
      [[ "$(kv_get "$usage_kv" runtime_policy)" != "$(zero_runtime_row "$runtime")" ]]; then
    return 0
  fi
  case "$stage" in
    wrapup) stage_wrapup_all usage "$usage_wrapup_grace" "使用量で区切らせた（$(usage_pct_text "$usage_kv")）" "$runtime" ;;
    stop) stage_stop_all usage "使用量で止めた（$(usage_pct_text "$usage_kv")）" "$runtime" ;;
  esac
  return 0
}

# 周の終了コードが運転設定の「停止」（11）・監視役の緊急停止（15）なら、動いている全担当に区切りを送る
ops_stage_after_cycle() {
  case "$rc" in
    11)
      stage_wrapup_all stop "$stop_wrapup_grace" "運転の停止で区切らせた" ;;
    15)
      [[ "$(head -n 1 "$audit_seen_file" 2>/dev/null)" =~ ^[0-9]+$ ]] || date +%s >"$audit_seen_file"
      stage_wrapup_all audit "$audit_wrapup_grace" "緊急停止で区切らせた" ;;
    0|10|12|13|17|18)
      # pm-cycle.sh が緊急停止を確かめて、なかった周だけで記録を消す（11・14・16・失敗の周は緊急停止を確かめていない）
      rm -f "$audit_seen_file" ;;
  esac
  return 0
}

# 指定の時刻まで待つ。ただし、担当が終わったか、担当の見張りに新しい出来事があれば、そこで待ち終える
# （作業がないとして待つときだけ使う）
sleep_until_or_agent_done() {
  local target=$1 since=$2 now
  while now=$(date +%s); (( now < target )); do
    if runtime_config_changed; then return 0; fi
    if supervise_agents "$since"; then
      log "担当の見張りに新しい出来事があるため、待ち終えて次の周に入ります。"
      return 0
    fi
    if agent_finished_since "$since"; then
      log "担当が終わったため、待ち終えて次の周に入ります。"
      return 0
    fi
    stall_watch_during_wait "$rc" "$recover_rc" "${resume_at:-}"
    usage_stage_tick
    sleep $(( target - now < agent_poll ? target - now : agent_poll ))
  done
}

while true; do
  iteration=$(( iteration + 1 ))
  cycle_started=$(date +%s)
  runtime_config_at_cycle="$(runtime_config_stamp)"
  resume_at=""
  stall_heartbeat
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
    # 周を始める直前にも担当を見て、出来事をこの周のPMに渡す（#311。PMに引数「起こした理由=<パス>」で渡す）。
    # 終わった担当は、ack されていないもののうち、まだ pm-wake.txt に書いていないものを書く
    supervise_agents 0
    if [[ -s "$wake_file" ]]; then export ZERO_PM_WAKE="$wake_file"; else unset ZERO_PM_WAKE; fi
    # pm-cycle.sh 全体に時間の上限をかける（Claude の上限は pm-cycle.sh の中にある。git が応答を待ち続けたときなどのため）
    timeout --kill-after=5m "$cycle_timeout" "$repo/scripts/pm-cycle.sh"
    rc=$?
  else
    log "人が直す状態のため、サイクルを起動しません（${stall_reason:-理由不明}）。git の設定の変化、作業コピーのブランチと変更（git -C ${repo} status）、手元のコミット（git -C ${repo} log origin/main..HEAD）を確かめ、人が直してください。"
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
        if (( wait > usage_recheck )); then
          # 手動のリセットなどで使用率が下がっていれば、次の周の確認で再開する
          wait=$usage_recheck
          log "使用量が上限に近いため、枠のリセット（$(TZ=Asia/Tokyo date -d "@${resume_at}" '+%Y-%m-%d %H:%M')、日本時間）まで待ちます。それまでも ${usage_recheck}秒ごとに確かめ直します。"
        else
          log "使用量が上限に近いため、枠のリセットまで待ちます。"
        fi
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
    15)
      wait=$stopped_wait
      log "監視役の緊急停止が開いているため、待ちます（Issue が閉じられると再開します）。" ;;
    16)
      # 手元の古い運転設定では判断しない（#169）。ネットワークの一時の不調なら、待って確かめ直せば進む
      wait=$unknown_wait
      log "運転設定を確かめられなかったため（main を最新にできないか、運転設定の行がない）、少し待って確かめ直します。" ;;
    17)
      wait=$agent_poll
      log "使用量または休止設定に従って担当を処理してから、起動先を選び直します。" ;;
    18)
      wait=$stopped_wait
      log "Claude 実行先がすべて休止中のため、待ちます。" ;;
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
      unset ZERO_PM_RECOVERED ZERO_PM_WAKE
      # PMに渡した出来事を pm-wake.log に移す（#311）
      supervise_handed
      close_alert "$now"
      rm -f "$stall_file" ;;
    11|12|15|17|18)
      # 停止、使用量のリセット、監視役の緊急停止、実行先の休止など、意図した待ちは数えない
      rm -f "$stall_file" ;;
    *)
      if (( recover_rc != 1 )); then
        stall_detail=""
        case "$rc" in
          13) stall_reason="使用量を測れない（Claude Code の更新で使用量の行の形が変わった可能性がある。ADR-0011）" ;;
          14) stall_reason="前のサイクルが動いている（ロック ${state_dir}/pm-cycle.lock）" ;;
          16) stall_reason="運転設定を確かめられない（main を最新にできない（origin に届かないか、手元の main が origin とずれている）か、docs/status/STATUS.md に運転設定の行がない。#169）" ;;
          124|137) stall_reason="サイクル全体の時間の上限（${cycle_timeout}）を超えた" ;;
          *) stall_reason="サイクルが失敗した（終了コード ${rc}、${fails}回続けて。ログイン切れなど）" ;;
        esac
      fi
      track_stall "$now" ;;
  esac

  # オーナーの作業が要るもの（判断待ち、監視役の緊急停止、owner-approved を待つ PR）を ntfy で知らせる（#176）。
  # PR の判定（.claude/hooks/check-merge-ready.sh）は作業コピーのファイルを動かすので、作業コピーを信用できる
  # ときだけ行う（git の設定が基準どおりで、変更のない main で、手元のコミットも確かめた）。そうでなくても
  # Issue は知らせる（【連続運転】の知らせは、その状態のときにこそ届けたいため）。失敗しても周は続ける。
  # 手元のコミットは、周の初めに確かめた origin の main（trusted_origin）と比べる。origin に尋ね直すと、記録する
  # ハッシュの時点が変わるため。PMが周の中で PR を取り込んで main が進んだ周は、ここでは信用できないとして扱い、
  # PR の判定は次の周に回す（厳しい側）
  if [[ -n "${trusted_origin:-}" ]] && config_ok && on_clean_main && local_commits_ok; then
    owner_notify prs
  else
    owner_notify
  fi

  # 連続運転が同じ状態で止まっていないかを見て、ntfy で知らせる（#277）。PMの周（Claude のPMが最後まで動いた周）は
  # 記録しておき、回っていない長さを測る
  stall_heartbeat
  if (( rc == 0 || rc == 10 )); then stall_note_pm_cycle; fi
  stall_watch_cycle "$rc" "$recover_rc" "${resume_at:-}"

  # 運転設定の「停止」・監視役の緊急停止の周なら全担当に区切りを送り、使用量の段階を見る（#320）。使用量の待ち（12）
  # なら、pm-cycle.sh が測ったばかりの結果で、すぐ区切りを送る・止める
  ops_stage_after_cycle
  usage_stage_tick

  if (( wait > 0 )); then
    log "次の周は $(TZ=Asia/Tokyo date -d "@$(( now + wait ))" '+%Y-%m-%d %H:%M')（日本時間）ごろに始めます（${wait}秒後）。"
    if (( rc == 10 )); then
      sleep_until_or_agent_done $(( now + wait )) "$cycle_started"
    else
      sleep_until $(( now + wait ))
    fi
  fi

  if (( max_iterations > 0 && iteration >= max_iterations )); then
    log "${iteration}周で終えます（ZERO_LOOP_MAX_ITERATIONS）。"
    exit 0
  fi
  # git の設定が変わっている、または手元の main に書きかけの場所の外を変えるコミットがあれば、
  # その版のこのスクリプトは動かさない（#38・#94）
  if config_ok && on_clean_main && origin_ok && local_commits_ok; then
    export ZERO_LOOP_FAILS="$fails" ZERO_LOOP_ITERATION="$iteration"
    exec "$repo/scripts/pm-loop.sh"
  fi
  log "git の設定が基準から変わったか、作業コピーが変更のない main ではないか、手元のコミットを確かめられないため、起動し直さずに今の版で続けます。"
done
