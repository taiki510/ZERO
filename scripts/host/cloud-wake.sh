#!/usr/bin/env bash
# 仮想マシンの起こし役（#691・ADR-0046）。自律開発の PM の周をクラウド（当番のメンバーのアカウントの定期実行）で
# 動かすとき、GitHub の出来事を見て、当番の PM の周を定期実行の API で起こす。仮想マシンでは Claude を動かさない。
# systemd のサービス zero-cloud-wake から起動する（scripts/host/install-cloud-wake.sh）。
#
# ZERO_WAKE_POLL_SEC（既定1分）ごとに見るもの：
#   - origin の main：運転設定（STATUS.md の「- 運転：」の括弧より前）、当番（docs/status/duty.md）、PM の周の記録
#     （docs/status/cycle-log.md を変えた最後のコミットの時刻。PM の周は毎周これを書いてプッシュする）
#   - 監視役の緊急停止（audit-stop の Issue）
#   - GitHub の出来事：PR のワークフロー（CI・関門の変更検知など。イベントが pull_request のもの）の終わり
#     （先端のコミットごとに、その実行がすべて終わったときに1回だけ。取り消された実行は数えない。#746）、
#     main へのプッシュなどで動いたワークフローが落ちたこと、
#     エージェント（ZERO_WAKE_AGENT_LOGIN）とボット以外の人のコメント・Issue と PR の出来事（ラベル・閉じる・担当など）・
#     新しい Issue と PR、担当の最終報告のコメント（`【最終報告】` で始まるもの。scripts/cloud/worker-report.sh）。
#     main へのプッシュのワークフローは、通ったものは数えない（PM の周は毎周 main に記録を
#     プッシュするので、数えると自分の記録で起き続ける）。メンションで付く出来事（mentioned・subscribed）も数えない
#   - PM 活動中フラグ（フラグのブランチ status/pm-cycle。scripts/cloud/pm-cycle-mark.sh status。#701）
# 起こすとき（文の頭は【起こし役】。PM は起こされた理由として読む）：
#   - 当番が替わった：すぐ（間隔の下限を待たない）
#   - 出来事があった：前に起こそうとしてから ZERO_WAKE_MIN_GAP_SEC（既定5分）たっていれば。それまでの出来事はまとめて送る
#   - PM の周が ZERO_WAKE_IDLE_SEC（既定20分）起きていない（前に起こした時刻、周の記録、フラグを下ろした時刻のいちばん
#     新しいものから数える）
#   - PM の周が、フラグに「続き：あり」と書いて終えた（すぐ続けられる作業が残っている）
#   - 運転設定の「停止」か緊急停止に入った：入ったときと、その後15分ごとに、交代の順の全員（当番が先）の PM の周を
#     起こす。各メンバーの周が、自分のアカウントの担当を区切らせ、区切りに従わない担当を止める（PM の周が区切れるのは
#     自分のアカウントの担当だけで、人の手の交代の後は前の当番のアカウントにも担当が残りうるため。.claude/skills/pm-cycle/
#     cloud.md の「止まっているとき」）。担当の時間の上限（天井4時間）を過ぎる4時間半で打ち切る
# 定期実行には時刻での起動を付けない（#694）。PM の周を起こすのは、この起こし役だけ（担当と PM の周は、自分では
# 起こさない。#701）。PM の周が動いている間（フラグが「動いている」）は起こさず、その間の出来事はためておいて、フラグが
# 下りたらまとめて1回起こす。起こした周がフラグを立てるまで（ZERO_WAKE_START_SEC、既定15分まで）も、次を起こさない
# （当番の交代は除く。交代は前の当番の周が終わった合図）。フラグが古い（90分を超えて「動いている」）ときは、止まった周と
# みなしてオーナーに知らせ、起こす（起きた周がフラグを引き継ぎ、前の周を止める）
# 起こさないとき：停止・緊急停止の間、当番の上限枠のリセット予定（duty.md）から2分が経つ前、運転設定・当番を読めない、直近1時間に
#   起こした回数が ZERO_WAKE_MAX_PER_HOUR（既定10）に着いた（定期実行の API は1つにつき1時間30回まで。当番の交代と
#   停止は、この上限の外）。起こせなかった後は、交代も間隔の下限を待つ
#   （停止の起こしは、断られたら次の15分の回で起こし直す）
#   当番が上限で待っていても、ほかのメンバーの待ちが明けていれば、当番の周を起こして交代させる
# 停止の起こしは、フラグを見ずに起こす（停止の起こしで起きた周はフラグを立てず、ほかの周が動いていても、自分のアカウントの
# 担当を区切る・止める。重なっても害がない）。人が画面の「今すぐ実行」で起こした周もフラグを立てるので、その間は起こさない。
#
# 起動用トークン：~/.config/zero/cloud-routines に「<呼び名> <定期実行の ID（trig_…）> <トークン>」を1行ずつ書く
#   （# で始まる行は読まない）。ほかの利用者が読める権限なら使わない（chmod 600）。トークンは curl の設定として
#   標準入力から渡し、コマンドの引数・環境変数・ログに出さない。
#
# 合わせて受け持つこと（仮想マシンの連続運転が受け持っていたもの。#689）：
#   - オーナーへの知らせ（scripts/host/owner-notify.sh。ZERO_WAKE_NOTIFY_SEC ごと、既定10分）
#   - 止まりの見張り（scripts/host/stall-watch.sh）：心拍を書き（監視役の loop-silent が見る）、周の記録が増えたら
#     PM の周として数え、10分ごとに「進まない」「周が回っていない」を見る
#   - 起こせないとき（トークンがない、API が断った）の知らせ（同じものは1日1回まで）
#
# 作業コピー：~/ZERO-wake（install-cloud-wake.sh が作る、起こし役専用の写し）。毎回 origin の main にそろえ、版が
# 変わったら、その版のこのスクリプトで起動し直す。PM の作業コピー（~/ZERO）では動かさない（仮想マシンへ戻すときに
# 連続運転が使うため）。
#
# 環境変数（~/.config/zero/pm.env に書く。秒）：
#   ZERO_WAKE_POLL_SEC 60、ZERO_WAKE_IDLE_SEC 1200、ZERO_WAKE_MIN_GAP_SEC 300、ZERO_WAKE_MAX_PER_HOUR 10、ZERO_WAKE_START_SEC 900、
#   ZERO_WAKE_NOTIFY_SEC 600、ZERO_WAKE_STOP_EVERY_SEC 900、ZERO_WAKE_STOP_WINDOW_SEC 16200、
#   ZERO_WAKE_AGENT_LOGIN taiki510-agent
#   試験用：ZERO_WAKE_ONCE=1（1回見て終える）、ZERO_WAKE_REPO（作業コピーの場所）
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="${ZERO_WAKE_REPO:-$(cd "$here/../.." && pwd)}"
state_dir="$HOME/.local/state/zero"
wake_dir="$state_dir/cloud-wake"
routines_file="$HOME/.config/zero/cloud-routines"
api_base="https://api.anthropic.com/v1/claude_code/routines"
mkdir -p "$wake_dir" || exit 1

now_jst() { TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M'; }
log() { echo "$(now_jst) [wake] $*"; }

# shellcheck source=scripts/host/load-env.sh
. "$here/load-env.sh"
# shellcheck source=scripts/host/owner-notify.sh
. "$here/owner-notify.sh"
# shellcheck source=scripts/host/stall-watch.sh
. "$here/stall-watch.sh"
# shellcheck source=scripts/cloud/duty.sh
. "$here/../cloud/duty.sh"

num() { [[ "$1" =~ ^[1-9][0-9]*$ ]] && echo "$1" || echo "$2"; }
poll=$(num "${ZERO_WAKE_POLL_SEC:-}" 60)
idle=$(num "${ZERO_WAKE_IDLE_SEC:-}" 1200)
gap=$(num "${ZERO_WAKE_MIN_GAP_SEC:-}" 300)
start_window=$(num "${ZERO_WAKE_START_SEC:-}" 900)
stop_every=$(num "${ZERO_WAKE_STOP_EVERY_SEC:-}" 900)
stop_window=$(num "${ZERO_WAKE_STOP_WINDOW_SEC:-}" 16200)
max_hour=$(num "${ZERO_WAKE_MAX_PER_HOUR:-}" 10)
notify_every=$(num "${ZERO_WAKE_NOTIFY_SEC:-}" 600)
agent_login="${ZERO_WAKE_AGENT_LOGIN:-taiki510-agent}"
member="${ZERO_WAKE_MEMBER:-}"
warp_required="${ZERO_WAKE_REQUIRE_WARP:-0}"
monitor="${ZERO_WAKE_MONITOR:-1}"
if [[ ( -n "$member" && ! "$member" =~ $duty_name_re ) ||
      ( "$warp_required" != 0 && "$warp_required" != 1 ) ]]; then
  log "起こし役のメンバーまたは WARP の設定が不正です。"
  exit 1
fi
gh_repo="$owner_notify_repo"
topic="${zero_ntfy_topic:-}"

if [[ "$(cd "$repo" && pwd -P)" == "$(cd "$HOME/ZERO" 2>/dev/null && pwd -P)" ]]; then
  log "PMの作業コピー（~/ZERO）では動かしません。scripts/host/install-cloud-wake.sh で作る ~/ZERO-wake から動かしてください。"
  exit 1
fi
exec 8>"$wake_dir/lock"
if ! flock -n 8; then
  log "ほかの起こし役が動いているため、終えます。"
  exit 0
fi

st_get() { head -n 1 "$wake_dir/$1" 2>/dev/null; }
st_put() { printf '%s\n' "$2" >"$wake_dir/$1.tmp" && mv -f "$wake_dir/$1.tmp" "$wake_dir/$1"; }
# GitHub への問い合わせは、作業コピーの外で GH_REPO を決めて行う（owner-notify.sh と同じ）
ghq() { (cd "$wake_dir" && GH_REPO="$gh_repo" timeout 60 gh "$@"); }
iso_at() { date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ 2>/dev/null || date -u -r "$1" +%Y-%m-%dT%H:%M:%SZ; }

# notify_once <キー> <タイトル> <本文>：同じキーは24時間に1回だけオーナーに知らせる（ntfy の設定がなければログだけ）
notify_once() {
  local f="$wake_dir/sent" t
  t="$(awk -F'\t' -v k="$1" '$1 == k { print $2 }' "$f" 2>/dev/null | tail -n 1)"
  if [[ "$t" =~ ^[0-9]+$ ]] && (( now - t < 86400 )); then return 0; fi
  log "$2：$3"
  [[ -n "$topic" ]] || return 0
  if owner_notify_send "$2" "$3" "https://github.com/$gh_repo"; then
    { grep -v -F "$1"$'\t' "$f" 2>/dev/null; printf '%s\t%s\n' "$1" "$now"; } >"$f.tmp" && mv -f "$f.tmp" "$f"
  else
    log "知らせを送れませんでした（${owner_notify_error}）。次の回に送り直します。"
  fi
}

# 作業コピーを origin の main にそろえる。版が変わったら、その版のこのスクリプトで起動し直す
sync_repo() {
  local head new
  if ! timeout 120 git -C "$repo" fetch -q origin main 2>/dev/null; then
    log "origin の main を取れませんでした。次の回に試します。"
    return 1
  fi
  head="$(git -C "$repo" rev-parse HEAD 2>/dev/null)"
  new="$(git -C "$repo" rev-parse origin/main 2>/dev/null)" || return 1
  [[ "$head" == "$new" ]] && return 0
  if ! git -C "$repo" checkout -q --force --detach origin/main 2>/dev/null || ! git -C "$repo" clean -qfdx 2>/dev/null; then
    log "作業コピー（${repo}）を origin の main にそろえられませんでした。"
    return 1
  fi
  if [[ -z "${ZERO_WAKE_ONCE:-}" && "$(cd "$here" && pwd -P)" == "$(cd "$repo/scripts/host" 2>/dev/null && pwd -P)" ]]; then
    log "main が ${new:0:8} に進んだため、その版で起動し直します。"
    exec 8>&-
    exec "$repo/scripts/host/cloud-wake.sh"
  fi
  return 0
}

# routine <呼び名>：設定から「<定期実行の ID> <トークン>」を出す。なければ（権限が緩い、形が違う）1
routine() {
  local perm line
  [[ -f "$routines_file" ]] || return 1
  perm="$(stat -c %a "$routines_file" 2>/dev/null || stat -f %Lp "$routines_file" 2>/dev/null)"
  if ! [[ "$perm" =~ ^[0-7]{3,4}$ ]] || (( 8#$perm & 077 )); then
    notify_once "perm" "ZERO：起こし役の設定の権限が緩い" "~/.config/zero/cloud-routines をほかの利用者が読めるため、使いません。chmod 600 にしてください。"
    return 1
  fi
  line="$(awk -v m="$1" '$1 == m && NF == 3 { print $2, $3; exit }' "$routines_file")"
  [[ "$line" =~ ^trig_[A-Za-z0-9]+\ [A-Za-z0-9_-]+$ ]] || return 1
  printf '%s\n' "$line"
}

# fire <呼び名> <文>：その人の PM の周の定期実行を起こす。起こせたら 0
fire() {
  local m="$1" text="$2" conf trig code url
  [[ -z "$member" || "$member" == "$m" ]] || return 1
  if [[ "$warp_required" == 1 ]] && ! (
    set -o pipefail
    curl --noproxy '*' -fsS --max-time 8 https://www.cloudflare.com/cdn-cgi/trace |
      grep -x 'warp=on' >/dev/null
  ); then
    notify_once warp "ZERO：WARP を確認できず PM の起動を保留" "起こし役 ${member} の WARP 接続を確かめてください。"
    return 1
  fi
  if ! conf="$(routine "$m")"; then
    notify_once "routine:$m" "ZERO：起こし役が当番の PM の周を起こせません" \
      "当番 ${m} の起動用トークンが、仮想マシンの ~/.config/zero/cloud-routines にない（形が違う）。docs/process/host-setup.md の「起こし役」のとおりに置いてください。"
    return 1
  fi
  trig="${conf%% *}"
  rm -f "$wake_dir/fire-response"
  code="$(printf 'header = "Authorization: Bearer %s"\n' "${conf#* }" \
    | timeout 60 curl --noproxy '*' -sS -o "$wake_dir/fire-response" -w '%{http_code}' --max-time 45 -K - \
        -H 'anthropic-beta: experimental-cc-routine-2026-04-01' -H 'anthropic-version: 2023-06-01' \
        -H 'Content-Type: application/json' --data-binary "$(jq -nc --arg t "$text" '{text: $t}')" \
        "$api_base/$trig/fire" 2>/dev/null)"
  if [[ "$code" =~ ^2[0-9][0-9]$ ]]; then
    url="$(jq -r '.claude_code_session_url // empty' "$wake_dir/fire-response" 2>/dev/null)"
    log "${m} の PM の周を起こしました（${text}）。${url}"
    return 0
  fi
  log "${m} の PM の周を起こせませんでした（HTTP ${code:-なし}）。"
  notify_once "fire:$m:${code:-none}" "ZERO：起こし役が当番の PM の周を起こせません" \
    "当番 ${m} の定期実行の API が HTTP ${code:-なし} を返しました。401・403 はトークン、404 は定期実行の ID、429 は1時間の回数の上限を確かめてください（docs/process/host-setup.md の「起こし役」）。"
  return 1
}

# try_fire <呼び名> <文> [force]：回数の上限と間隔の下限を守って起こす。force（当番の交代）は、回数の上限を
# 見ず、前の試しが断られていなければ間隔の下限も見ない（断られた後に毎分試し直さないため）。停止の起こしは
# try_fire を通らず、停止の分岐が15分ごとに fire を呼ぶ
try_fire() {
  local count last
  if [[ "${3:-}" != force ]]; then
    count="$(awk -v t=$(( now - 3600 )) '$1 ~ /^[0-9]+$/ && $1 >= t' "$wake_dir/fires" 2>/dev/null | wc -l)"
    if (( count >= max_hour )); then
      [[ "$(st_get capped)" == "$(( now / 3600 ))" ]] || log "直近1時間に${count}回起こしたため、起こすのを控えます（ZERO_WAKE_MAX_PER_HOUR）。"
      st_put capped "$(( now / 3600 ))"
      return 1
    fi
  fi
  last="$(st_get last-attempt)"
  if [[ "${3:-}" != force || -e "$wake_dir/last-failed" ]] && [[ "$last" =~ ^[0-9]+$ ]] && (( now - last < gap )); then return 1; fi
  st_put last-attempt "$now"
  if ! fire "$1" "$2"; then
    : >"$wake_dir/last-failed"
    return 1
  fi
  rm -f "$wake_dir/last-failed"
  st_put last-fire "$now"
  # 起こしたときに見えていたフラグの始めた時刻（iteration の m_started）。これが変わるまでは、起こした周がフラグを立てていない
  st_put fire-mark "${m_started:-0}"
  st_put fire-mark-session "${m_session:-}"
  { awk -v t=$(( now - 7200 )) '$1 ~ /^[0-9]+$/ && $1 >= t' "$wake_dir/fires" 2>/dev/null; echo "$now"; } >"$wake_dir/fires.tmp" \
    && mv -f "$wake_dir/fires.tmp" "$wake_dir/fires"
  rm -f "$wake_dir/pending"
  return 0
}

# add_reason <理由>：起こす理由をためる（同じものは1つ。20件まで）
add_reason() {
  grep -qxF -- "$1" "$wake_dir/pending" 2>/dev/null && return 0
  (( $(wc -l 2>/dev/null <"$wake_dir/pending" || echo 0) < 20 )) && printf '%s\n' "$1" >>"$wake_dir/pending"
  return 0
}
# human <ログイン名>：エージェントとボット以外の人か
human() { [[ "$1" =~ ^[A-Za-z0-9-]+$ && "$1" != "$agent_login" ]]; }
# seen <キー>：前に見た出来事なら 0。見ていなければ記録して 1
seen() {
  grep -qxF -- "$1" "$wake_dir/seen.new" 2>/dev/null && return 0
  grep -q -F -- "$1"$'\t' "$wake_dir/seen" 2>/dev/null && { awk -F'\t' -v k="$1" '$1 == k' "$wake_dir/seen" >>"$wake_dir/seen.keep"; return 0; }
  printf '%s\n' "$1" >>"$wake_dir/seen.new"
  return 1
}

# ワークフローの実行の一覧（actions/runs。新しい順）から、起こす理由になる「CI の終わり」を1行ずつ出す（#746）。
#   - PR の実行（event が pull_request）は、先端のコミット（head_sha）ごとにまとめ、そのコミットの実行がすべて
#     終わった（結果待ち・実行中が残っていない）ときだけ1行出す。Gate guard・Secrets・CI が順に終わっても、PM は
#     最後の1つが終わってから1回だけ起きる。取り消された実行（cancelled）は結果に数えない（取り消しだけのコミットは
#     出さない）。同じ PR に後のコミットの実行があれば、前のコミットは出さない（新しいプッシュで取り消された回など）
#   - main へのプッシュなど、PR 以外の実行は、落ちた（failure）ものだけを1件ずつ出す（今までどおり）
# 同じワークフローが同じコミットで流れ直したとき（ラベルの付け直しの Gate guard など）は、ワークフローごとに最新の回
# （取り消し以外）だけで結果を決める（古い回の失敗を数えない）。
# 出す欄：種類（commit・run）、見たかの鍵、時刻、名前、PR の番号、結果。commit の鍵は「コミット:取り消し以外の実行の
# いちばん大きい ID」。ラベルの付け直しで Gate guard だけが流れ直したときは、鍵が変わるので、終わったときにもう一度出す。
# commit の時刻は、そのコミットの実行のいちばん遅い終わり（取り消しを含む。取り消しが最後に終わってすべてそろった
# ときも、その時刻で見る）。名前は、通らなかった実行の「名前：結果」（なければ「-」）。結果は success か failure。
# 欄が空だとタブが詰まって読み違えるので、空の欄は「-」にする。名前から【】を除く（起こす文の見出しをまねさせない）
# gh の --jq（gojq）でも jq でも動く関数だけを使う
# shellcheck disable=SC2016  # jq の $ 変数
runs_jq='def clean: gsub("[\t\n【】]"; "");
def ok: .conclusion == "success" or .conclusion == "skipped" or .conclusion == "neutral";
def dash: if . == "" then "-" else . end;
.workflow_runs as $r
| [$r[] | select(.event == "pull_request")] as $pr
| (reduce ($pr[] | {id, sha: .head_sha, n: (.pull_requests[]?.number | tostring)}) as $x ({};
    if (.[$x.n].id // 0) < $x.id then .[$x.n] = {id: $x.id, sha: $x.sha} else . end)) as $head
| ( ($r[] | select(.event != "pull_request" and .conclusion == "failure")
      | ["run", (.id | tostring), .updated_at, (.name | clean), "-", "failure"]),
    ($pr | group_by(.head_sha)[]
      | select(all(.[]; .status == "completed"))
      | .[0].head_sha as $sha
      | ([.[] | select(.conclusion != "cancelled")] | group_by(.workflow_id // .name) | map(max_by(.id))) as $live
      | select(($live | length) > 0)
      | ([.[] | .pull_requests[]?.number | tostring] | unique) as $n
      | select(all($n[]; $head[.].sha == $sha))
      | ["commit", "\($sha):\([$live[].id] | max)", ([.[].updated_at] | max),
         ([$live[] | select(ok | not) | "\(.name | clean)：\(.conclusion // "-")"] | join("、") | dash),
         ($n | join(",") | dash),
         (if all($live[]; ok) then "success" else "failure" end)]) )
| @tsv'

# GitHub の出来事を集め、起こす理由をためる。前に見た時刻の2分前からを見る（同じ出来事は seen で除く）
collect_events() {
  local prev since out ok=1 id t name prs concl login n ev kind
  prev="$(st_get poll-at)"
  [[ "$prev" =~ ^[0-9]+$ ]] || prev=$now
  since="$(iso_at $(( prev - 120 )))"
  : >"$wake_dir/seen.new"; : >"$wake_dir/seen.keep"
  # 結果待ち・実行中の実行も見るため、status で絞らずに読む（問い合わせは今までどおり1回）
  if out="$(ghq api "repos/$gh_repo/actions/runs?per_page=50" --jq "$runs_jq")"; then
    while IFS=$'\t' read -r kind id t name prs concl; do
      [[ "$t" > "$since" ]] || continue
      [[ "$prs" =~ ^[0-9]+(,[0-9]+)*$ ]] || prs=""
      [[ "$name" == - ]] && name=""
      if [[ "$kind" == run && "$id" =~ ^[0-9]+$ ]]; then
        seen "run:$id:$t" && continue
        add_reason "CI の終わり：${name:0:40}${prs:+（#${prs//,/・#}）}：${concl}"
      elif [[ "$kind" == commit && "$id" =~ ^[0-9a-f]{40}:[0-9]+$ && "$concl" =~ ^(success|failure)$ ]]; then
        seen "ci:$id" && continue
        add_reason "CI の終わり：${prs:+#${prs//,/・#} の}コミット ${id:0:8}：${concl}${name:+（${name:0:80}）}"
      fi
    done <<<"$out"
  else ok=0; fi
  # 担当の最終報告（【最終報告】で始まるコメント。担当はエージェントの名義で書く）は、担当の終わりとして数える（#701）
  if out="$(ghq api "repos/$gh_repo/issues/comments?since=$since&per_page=50" \
      --jq '.[] | [.id, .updated_at, .user.login, (.issue_url | split("/") | last),
        (if ((.body // "") | startswith("【最終報告】")) then "report" else "-" end)] | @tsv')"; then
    while IFS=$'\t' read -r id t login n kind; do
      [[ "$id" =~ ^[0-9]+$ && "$t" > "$since" && "$n" =~ ^[0-9]+$ && "$login" =~ ^[A-Za-z0-9-]+$ ]] || continue
      if [[ "$kind" == report ]]; then
        seen "comment:$id:$t" && continue
        add_reason "担当の終わり：#${n}"
      elif human "$login"; then
        seen "comment:$id:$t" && continue
        add_reason "人の動き：#${n} のコメント（${login}）"
      fi
    done <<<"$out"
  else ok=0; fi
  if out="$(ghq api "repos/$gh_repo/issues/events?per_page=50" \
      --jq '.[] | [(.id | tostring), .created_at, (.actor.login // "-"), (.event // "-"), ((.issue.number // 0) | tostring)] | @tsv')"; then
    while IFS=$'\t' read -r id t login ev n; do
      [[ "$id" =~ ^[0-9]+$ && "$t" > "$since" && "$n" =~ ^[0-9]+$ && "$ev" =~ ^[a-z_]+$ ]] && human "$login" || continue
      # エージェントが @ で名前を書くと、書かれた人の出来事として付く（人の動きではない）
      [[ "$ev" == mentioned || "$ev" == subscribed || "$ev" == unsubscribed ]] && continue
      seen "event:$id" && continue
      add_reason "人の動き：#${n}（${ev}、${login}）"
    done <<<"$out"
  else ok=0; fi
  if out="$(ghq api "repos/$gh_repo/issues?state=all&since=$since&per_page=50" \
      --jq '.[] | [.number, .created_at, .user.login, (if .pull_request then "PR" else "Issue" end)] | @tsv')"; then
    while IFS=$'\t' read -r n t login kind; do
      [[ "$n" =~ ^[0-9]+$ && "$t" > "$since" ]] && human "$login" || continue
      seen "new:$n" && continue
      add_reason "人の動き：新しい ${kind} #${n}（${login}）"
    done <<<"$out"
  else ok=0; fi
  # 見た出来事の記録：今回も見えたもの（seen.keep）と新しいもの（seen.new）だけを残す
  { cat "$wake_dir/seen.keep"; sed "s/\$/	$now/" "$wake_dir/seen.new"; } | sort -u >"$wake_dir/seen.tmp" && mv -f "$wake_dir/seen.tmp" "$wake_dir/seen"
  rm -f "$wake_dir/seen.new" "$wake_dir/seen.keep"
  if (( ok )); then st_put poll-at "$now"; else log "GitHub の出来事の一部を集められませんでした。次の回に、同じ時刻から見直します。"; fi
}

iteration() {
  local status_doc duty_doc cycle_at seen_cycle op audit mode prev_mode duty prev_duty stall_rc=10 resume="" wait last base reasons next
  local mark k v m_state=none m_started=0 m_ended=0 m_cont=0 m_stale=0 m_session="" running=0 starting=0
  local draining="" not_before="" mark_ok=1
  now=$(date +%s)
  stall_heartbeat
  if ! sync_repo; then
    if [[ "$monitor" == 1 ]]; then stall_watch_during_wait 16 0 ""; fi
    return 0
  fi
  status_doc="$(git -C "$repo" show origin/main:docs/status/STATUS.md 2>/dev/null)"
  duty_doc="$(git -C "$repo" show origin/main:docs/status/duty.md 2>/dev/null)"
  cycle_at="$(git -C "$repo" log -1 --format=%ct origin/main -- docs/status/cycle-log.md 2>/dev/null)"

  # PM の周の記録が増えていれば、PM の周が1回回ったとして数える（止まりの見張り）
  seen_cycle="$(st_get cycle-at)"
  if [[ "$cycle_at" =~ ^[0-9]+$ && "$cycle_at" != "$seen_cycle" ]]; then
    [[ -n "$seen_cycle" && "$monitor" == 1 ]] && stall_note_pm_cycle
    st_put cycle-at "$cycle_at"
  fi
  [[ "$cycle_at" =~ ^[0-9]+$ ]] || cycle_at=0

  op="$(grep -m 1 '^- 運転：' <<<"$status_doc")"
  op="${op#- 運転：}"
  op="${op%%（*}"
  mode=run
  audit="$(ghq issue list --label audit-stop --state open --json number --jq 'map(.number) | join(",")' 2>/dev/null)" || mode=unknown
  if [[ -z "$op" ]]; then mode=unknown
  elif [[ "$audit" =~ ^[0-9]+(,[0-9]+)*$ ]]; then mode=audit
  elif [[ "$op" == *停止* ]]; then mode=stop; fi
  prev_mode="$(st_get mode)"
  st_put mode "$mode"
  duty="$(duty_field 当番 "$duty_doc" 2>/dev/null || true)"
  [[ "$duty" =~ $duty_name_re ]] || duty=""
  prev_duty="$(st_get duty)"
  # 当番の交代で起こせたとき（交代でなければすぐ）に、見た当番を記録する。起こせなければ次の回にまた交代として起こす
  if [[ -n "$duty" && ( "$mode" != run || -z "$prev_duty" || "$prev_duty" == "$duty" ) ]]; then st_put duty "$duty"; fi

  case "$mode" in
    unknown)
      stall_rc=16
      [[ "$prev_mode" == unknown ]] || log "運転設定（origin の main の STATUS.md の「- 運転：」の行）を読めません。起こさずに待ちます。" ;;
    stop|audit)
      if [[ "$mode" == audit ]]; then stall_rc=15; else stall_rc=11; fi
      # 稼働中から入ったら、そのときと15分ごとに、交代の順の全員を起こす（4時間半まで。回数の上限・間隔の下限の外。
      # 起こせなかった人は次の回に起こし直す）
      if [[ ! -e "$wake_dir/stop-since" && ( "$prev_mode" == run || -n "$member" ) ]]; then
        st_put stop-since "$now"; st_put stop-next "$now"
      fi
      if [[ "$mode" == audit ]]; then reasons="監視役の緊急停止（#${audit//,/、#}）"; else reasons="運転設定の停止"; fi
      base="$(st_get stop-since)"; last="$(st_get stop-next)"
      if [[ "$base" =~ ^[0-9]+$ && "$last" =~ ^[0-9]+$ ]] && (( now - base < stop_window && now >= last )); then
        st_put stop-next "$(( now + stop_every ))"
        for next in $( { [[ -n "$duty" ]] && echo "$duty"; duty_members "$duty_doc"; } | awk '!seen[$0]++'); do
          [[ -z "$member" || "$member" == "$next" ]] || continue
          fire "$next" "【起こし役】${reasons}（自分のアカウントの担当を区切らせ、区切りから10分を過ぎて動いている担当は止めてください）" || true
        done
      fi ;;
    run)
      rm -f "$wake_dir/stop-since" "$wake_dir/stop-next"
      if [[ "$prev_mode" != run ]]; then st_put poll-at "$now"; rm -f "$wake_dir/pending"; fi
      if [[ -z "$duty" ]]; then
        notify_once "duty" "ZERO：起こし役が当番を読めません" "origin の main の docs/status/duty.md の「- 当番：」の行がないか、形が違います。PM の周を起こせません。"
      elif [[ -z "$member" || "$member" == "$duty" ]]; then
        collect_events
        wait="$(duty_wait_until "$duty" "$duty_doc")"
        draining="$(duty_drain_since "$duty" "$duty_doc" || true)"
        not_before="$(duty_not_before "$duty" "$duty_doc" || true)"
        last="$(st_get last-fire)"
        [[ "$last" =~ ^[0-9]+$ ]] || last=0
        # PM 活動中フラグ（#701）。読めなければフラグなしとして扱う（起きた周が、フラグを立てるときに重なりを防ぐ）
        if mark="$(ZERO_MARK_REPO="$repo" "$here/../cloud/pm-cycle-mark.sh" status 2>/dev/null)"; then
          while IFS='=' read -r k v; do
            case "$k" in
              state) [[ "$v" =~ ^(none|running|ended)$ ]] && m_state="$v" ;;
              started) [[ "$v" =~ ^[0-9]+$ ]] && m_started="$v" ;;
              ended) [[ "$v" =~ ^[0-9]+$ ]] && m_ended="$v" ;;
              continue) [[ "$v" == 1 ]] && m_cont=1 ;;
              stale) [[ "$v" == 1 ]] && m_stale=1 ;;
              session) [[ "$v" =~ ^[A-Za-z0-9_-]+$ ]] && m_session="$v" ;;
            esac
          done <<<"$mark"
        else
          mark_ok=0
          [[ "$(st_get mark-error)" == "$(( now / 3600 ))" ]] || log "PM 活動中フラグ（status/pm-cycle）を読めませんでした。次の回に見直します。"
          st_put mark-error "$(( now / 3600 ))"
        fi
        if [[ "$m_state" == running ]] && (( ! m_stale )); then
          running=1
          [[ "$(st_get running-logged)" == "$m_started" ]] || log "PM の周が動いています（セッション ${m_session:-不明}）。終わるまで起こさず、出来事をためます。"
          st_put running-logged "$m_started"
        elif [[ "$m_state" == running ]]; then
          notify_once "stale:$m_started" "ZERO：PM の周が終わっていない" \
            "PM の周（セッション ${m_session:-不明}）が $(( (now - m_started) / 60 ))分たってもフラグを下ろしていません。止まったとみなして当番の PM の周を起こします（起きた周がフラグを引き継ぎ、前の周を止める）。続くなら、そのセッションを見てください。"
          add_reason "前の PM の周（${m_session:-不明}）がフラグを下ろさないまま古くなった（止まったとみなして引き継ぐ）"
        elif [[ "$m_state" == ended ]] && (( m_cont && m_ended > last )); then
          add_reason "前の PM の周の続き"
        fi
        # 起こした周がフラグを立てるまでは、次を起こさない（ZERO_WAKE_START_SEC まで。何もせずに終えた周はフラグを立てない）。
        # 起こしたときに見えていたフラグから、始めた時刻が変わっていなければ、まだ立てていない
        k="$(st_get fire-mark)"
        if (( last > 0 && now - last < start_window )) &&
            [[ "$k" =~ ^[0-9]+$ && "$k" == "$m_started" ]] &&
            { [[ ! -e "$wake_dir/fire-mark-session" ]] || [[ "$(st_get fire-mark-session)" == "$m_session" ]]; }; then
          starting=1
        fi
        base=$(( last > cycle_at ? last : cycle_at ))
        (( m_ended > base )) && base=$m_ended
        if (( running || ! mark_ok )); then
          :
        elif (( now < ${not_before:-0} )); then
          stall_rc=12
          resume=$not_before
        elif [[ -n "$draining" ]]; then
          if (( ! starting )) && { [[ -s "$wake_dir/pending" ]] || (( now - base >= idle )); }; then
            try_fire "$duty" "【起こし役】引き継ぎ準備中。担当の終了と最終報告を確認してください。"
          fi
        # 当番が上限で待っていても、ほかのメンバーの待ちが明けていれば、当番の周を起こして交代させる
        elif [[ -z "$member" && -n "$wait" ]] && (( wait > now )) && [[ -z "$prev_duty" || "$prev_duty" == "$duty" ]] \
            && next="$(duty_next "$duty" "$duty_doc" "$now")" && [[ -n "$next" ]]; then
          (( starting )) || try_fire "$duty" "【起こし役】当番が上限で待っている間に、${next} の待ちが明けました（交代してください）"
        elif [[ -n "$wait" ]] && (( wait > now )); then
          stall_rc=12
          resume=$wait
        elif [[ -z "$member" && -n "$prev_duty" && "$prev_duty" != "$duty" ]]; then
          try_fire "$duty" "【起こし役】当番の交代（${prev_duty}→${duty}）" force && st_put duty "$duty"
        elif (( starting )); then
          :
        elif [[ -n "$not_before" && "$not_before" != "$(st_get handover-fired)" ]]; then
          try_fire "$duty" "【起こし役】引き継ぎ後の起動" && st_put handover-fired "$not_before"
        elif duty_preferred_ready "$duty" "$duty_doc" "$now" >/dev/null; then
          try_fire "$duty" "【起こし役】優先メンバーの回復予定時刻を過ぎました。引き継ぎを確認してください。"
        elif [[ -s "$wake_dir/pending" ]]; then
          reasons="$(awk 'NR > 1 { printf "、" } { printf "%s", $0 }' "$wake_dir/pending" | cut -c1-900)"
          try_fire "$duty" "【起こし役】${reasons}"
        elif (( now - base >= idle )); then
          try_fire "$duty" "【起こし役】見回り（PM の周の記録が$(( (now - base) / 60 ))分増えていない）"
        fi
      fi ;;
  esac

  last="$(st_get notify-at)"
  if [[ "$monitor" == 1 ]] && { ! [[ "$last" =~ ^[0-9]+$ ]] || (( now - last >= notify_every )); }; then
    st_put notify-at "$now"
    owner_notify prs
  fi
  # shellcheck disable=SC2034  # stall-watch.sh の stall_check_cycle が読む
  stall_idle_reason="クラウドの PM の周の記録（docs/status/cycle-log.md）が増えていない。起こし役は当番（${duty:-不明}）の定期実行を起こしている。定期実行が止まっていないか、起動用トークン、そのメンバーの使用量を確かめる"
  if [[ "$monitor" == 1 ]]; then
    # 非当番側でも通知は継続し、停止中の誤検出を避けるため共有の待ち時刻を見る。
    if [[ "$mode" == run && -n "$duty" ]] && ! duty_drain_since "$duty" "$duty_doc" >/dev/null; then
      wait="$(duty_wait_until "$duty" "$duty_doc")"
      not_before="$(duty_not_before "$duty" "$duty_doc" || true)"
      if (( ${not_before:-0} > ${wait:-0} )); then wait=$not_before; fi
      if (( now < ${wait:-0} )); then stall_rc=12; resume=$wait; fi
    fi
    stall_watch_during_wait "$stall_rc" 0 "$resume"
  fi
  return 0
}

log "起こし役を始めます（作業コピー：${repo}、見る間隔：${poll}秒、作業なしの待ち：${idle}秒）。"
if [[ -n "${ZERO_WAKE_ONCE:-}" ]]; then
  iteration
  exit 0
fi
while true; do
  iteration
  sleep "$poll"
done
