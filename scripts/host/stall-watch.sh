# shellcheck shell=bash
# 連続運転が同じ状態で止まっていることを見つけ、オーナーに ntfy で知らせる（#277）。
# scripts/pm-loop.sh（1周ごとと、待っている間の10分ごと）と scripts/host/audit-cycle.sh（2時間ごとの起動のたび）が
# 読み込む。読み込む側で、load-env.sh（zero_ntfy_topic）、owner-notify.sh（owner_notify_send・owner_notify_repo）、
# log 関数を用意しておくこと。
#
# 見つける止まり（キーは「種類:…」。同じキーは1回だけ知らせる）
#   progress:<始まり>    PMの周は回っている（始まりから2周以上）のに、実質の変化が ZERO_STALL_PROGRESS_SEC ない。
#                        実質の変化：開いている PR の顔ぶれ・先端のコミットが変わった（作られた、プッシュされた、
#                        取り込まれた、閉じられた）か、main に docs/status/・docs/process/lessons.md（PMの周の記録）の
#                        外を変えるコミットが入った。PMの周が回っている（直近の周の終了コードが 0・10）ときだけ見る。
#                        使用量の待ち（12）・運転設定の「停止」（11）・監視役の緊急停止（15）の間は、止まりの始まりを
#                        今に進める（再開した後に、2周回って90分たつまで知らせない）。失敗などで周が回っていない間は
#                        送らず、nocycle に任せる
#   agent:<ID>:<基準>    担当（scripts/agents.sh）が、起動か最後のプッシュ（基準）から ZERO_STALL_AGENT_SEC、プッシュも
#                        最終報告もないまま動いている。まずPMが扱い（#311）、知らせるのは、同じ役割・同じチケットで2回目
#                        （前の担当が中断・時間切れ・止めた・上限で区切ったで終わったか、止まりとして知らせた。
#                        agent_counts_as_stall）、PMの周が回っていない、見張りがその担当の様子を読めない、PMに出来事を
#                        渡してから ZERO_STALL_PM_GRACE_SEC 手を打っていない、のどれかのときだけ（stall_check_agents）
#   nocycle:<最後の周>   運転は稼働中なのに、PMの周（Claude のPMが最後まで動いた周）が ZERO_STALL_CYCLE_SEC 回っていない。
#                        連続運転が知っている待ちの理由（使用量の待ち、作業なしの待ち、失敗など）を書く。運転設定の
#                        「停止」と監視役の緊急停止（それぞれオーナーが決めたもの・別に知らせるもの）は知らせない。
#                        その間は stall-watch-started を今に書き直し、停止が明けた時刻を基準にする（最後の周と比べて
#                        新しいほう。停止の前の周から数えて、再開した直後に知らせないため）
#   loop-silent:<心拍>   連続運転が ZERO_STALL_CYCLE_SEC、動いた記録（心拍）を残していない（プロセスが止まった、周の
#                        中で止まった）。連続運転の中からは見つけられないので、監視役の起動（2時間ごと）で見る
#
# 送り方は owner-notify.sh の決まりに従う：本文は番号・状況・URL だけ。トピック名は pm.env の ZERO_NTFY_TOPIC
# （シェルの変数 zero_ntfy_topic）で、送る JSON の中にだけ入れる。設定がなければ何もしない（設定がないことは
# owner-notify.sh がログに書く）。送れなかったら記録せず、次の回に送り直す。通知の失敗で周を止めない。
#
# 記録（~/.local/state/zero/）
#   stall-watch-sent       知らせたキー<TAB>送った時刻。14日より古いものは消す
#   stall-watch-progress   実質の変化を見た時刻（since）と、そのときの main と PR の顔ぶれ
#   stall-watch-pm-cycles  PMの周が終わった時刻（1行1周。新しい200行だけ残す）
#   stall-watch-started    見張りを始めた時刻か、停止・緊急停止が最後に続いていた時刻（PMの周が回っていない長さの基準。
#                          最後のPMの周より新しいときに使う）
#   pm-loop-heartbeat      連続運転が最後に動いた時刻（周の初めと、待っている間の1分〜10分ごとに書く）
#   pm-wake.log            連続運転の見張りがPMに渡した出来事（行の頭に渡した時刻。scripts/pm-loop.sh が書く。読むだけ）
#
# 作業コピー（担当のものを含む）の git のコマンドは動かさない。担当のプッシュは、git が書く記録のファイル
# （リポジトリの logs/refs/remotes/origin/ の下）を読んで知る。GitHub への問い合わせは状態のフォルダで行う
# （owner-notify.sh と同じ理由）。
#
# 環境変数（~/.config/zero/pm.env に書いてもよい。秒）：
#   ZERO_STALL_PROGRESS_SEC  既定 5400（90分）
#   ZERO_STALL_AGENT_SEC     既定 5400（90分）
#   ZERO_STALL_CYCLE_SEC     既定 10800（3時間）
#   ZERO_STALL_PM_GRACE_SEC  既定 3600（1時間）。担当の止まりの出来事をPMに渡してから、PMが手を打つのを待つ長さ

stall_progress_after="${ZERO_STALL_PROGRESS_SEC:-5400}"
stall_agent_after="${ZERO_STALL_AGENT_SEC:-5400}"
stall_cycle_after="${ZERO_STALL_CYCLE_SEC:-10800}"
[[ "$stall_progress_after" =~ ^[1-9][0-9]*$ ]] || stall_progress_after=5400
[[ "$stall_agent_after" =~ ^[1-9][0-9]*$ ]] || stall_agent_after=5400
[[ "$stall_cycle_after" =~ ^[1-9][0-9]*$ ]] || stall_cycle_after=10800
stall_pm_grace="${ZERO_STALL_PM_GRACE_SEC:-3600}"
[[ "$stall_pm_grace" =~ ^[1-9][0-9]*$ ]] || stall_pm_grace=3600
stall_state="$HOME/.local/state/zero"
stall_last_watch=0
zero_agents_dir="$stall_state/agents"
# shellcheck source=scripts/host/agent-status.sh
. "$(dirname "${BASH_SOURCE[0]}")/agent-status.sh"

# 連続運転が動いていることを記録する（心拍）
stall_heartbeat() {
  mkdir -p "$stall_state" 2>/dev/null && date +%s >"$stall_state/pm-loop-heartbeat" 2>/dev/null
  return 0
}

# PMの周が終わった（Claude のPMが最後まで動いた）ことを記録する
stall_note_pm_cycle() {
  local f="$stall_state/stall-watch-pm-cycles"
  mkdir -p "$stall_state" 2>/dev/null || return 0
  date +%s >>"$f" 2>/dev/null || return 0
  if (( $(wc -l <"$f") > 200 )); then
    tail -n 200 "$f" >"$f.tmp" 2>/dev/null && mv -f "$f.tmp" "$f"
  fi
  return 0
}

# 待っている間に呼ぶ：心拍を書き、前に見てから10分たっていれば止まりを見る（引数は stall_watch loop と同じ）
stall_watch_during_wait() {
  local now
  stall_heartbeat
  now=$(date +%s)
  if (( now - stall_last_watch >= 600 )); then
    stall_watch_cycle "$@"
  fi
  return 0
}

# 周の終わりに呼ぶ：止まりを見る（引数は stall_watch loop と同じ）
stall_watch_cycle() {
  stall_last_watch=$(date +%s)
  stall_watch loop "$@"
}

# stall_watch loop <周の終了コード> <人が直す状態なら1> <使用量の待ちの再開時刻（なければ空）>
#   連続運転の中から：progress・agent・nocycle を見る
# stall_watch external
#   監視役の起動から：loop-silent だけを見る
# いつも 0 を返す。中身はサブシェルで動かす（変数を呼ぶ側に漏らさない。ロックのファイル記述子 7 も終わると閉じる）
stall_watch() (
  set -uo pipefail
  local mode="${1:-}" rc="${2:-}" manual="${3:-0}" resume_at="${4:-}"
  local topic="${zero_ntfy_topic:-}"
  # 設定がない・形が違うときのログは owner-notify.sh が書く
  [[ "$topic" =~ ^[A-Za-z0-9_-]{1,64}$ ]] || return 0
  local cmd
  for cmd in curl jq gh flock timeout; do
    command -v "$cmd" >/dev/null 2>&1 || return 0
  done
  [[ "$owner_notify_repo" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]] || return 0
  mkdir -p "$stall_state" || return 0
  # owner-notify.sh と同じロック（連続運転と監視役が同時に記録を書かない）
  exec 7>"$stall_state/owner-notify.lock" || return 0
  flock -w 120 7 || { log "止まりの見張り：ロックを取れないため、次の回に見ます。"; return 0; }

  local now sent_file="$stall_state/stall-watch-sent" gh_url="https://github.com/$owner_notify_repo"
  now=$(date +%s)
  local -A sent=()
  local key t
  if [[ -f "$sent_file" ]]; then
    while IFS=$'\t' read -r key t; do
      [[ -n "$key" && "$t" =~ ^[0-9]+$ ]] && (( now - t < 14 * 86400 )) && sent[$key]=$t
    done <"$sent_file"
  fi
  # stall_send <キー> <タイトル> <本文> <URL>：まだ送っていなければ送り、送れたら記録する
  stall_send() {
    [[ -z "${sent[$1]:-}" ]] || return 0
    if owner_notify_send "$2" "$3" "$4"; then
      sent[$1]=$now
      log "止まりをオーナーに知らせました（${1%%:*}）。"
    else
      log "止まりの知らせを送れませんでした（${owner_notify_error}）。次の回に送り直します。"
    fi
  }
  jst() { TZ=Asia/Tokyo date -d "@$1" '+%m-%d %H:%M'; }

  if [[ "$mode" == external ]]; then
    stall_check_silent
  elif [[ "$mode" == loop ]]; then
    stall_check_agents
    stall_check_progress
    stall_check_cycle
  fi

  local tmp="$sent_file.tmp"
  : >"$tmp" || return 0
  for key in "${!sent[@]}"; do printf '%s\t%s\n' "$key" "${sent[$key]}" >>"$tmp"; done
  mv -f "$tmp" "$sent_file" 2>/dev/null || log "止まりの見張り：記録（${sent_file}）を書けませんでした。"
  return 0
)

# ---- 担当 ----
# 担当の状態・ID・最後のプッシュは scripts/host/agent-status.sh（agents.sh・pm-loop.sh と同じ決め方）
stall_meta() { as_meta "$@"; }
stall_agent_state() { agent_state "$@"; }
stall_agent_ids() { agent_ids; }
stall_agent_last_push() { agent_last_push "$@"; }

# 動いている担当の一覧（PMの周の止まりの知らせに添える）：役割 #番号（N分）。5人まで
stall_running_summary() {
  local id out=() started
  while read -r id; do
    [[ -n "$id" && "$(stall_agent_state "$id")" == "実行中" ]] || continue
    started="$(stall_meta "$id" started)"; [[ "$started" =~ ^[0-9]+$ ]] || started=$now
    out+=("$(stall_meta "$id" role | tr -cd 'a-z-') #$(stall_meta "$id" ticket | tr -cd '0-9')（$(( (now - started) / 60 ))分）")
  done < <(stall_agent_ids)
  if (( ${#out[@]} == 0 )); then echo "なし"; return; fi
  local s="" i
  for (( i = 0; i < ${#out[@]} && i < 5; i++ )); do s+="${s:+、}${out[i]}"; done
  (( ${#out[@]} > 5 )) && s+="、ほか$(( ${#out[@]} - 5 ))人"
  echo "$s"
}

# PMの周が回っているか：直近の周の終了コードが 0・10 で、人が直す状態でなく、直近のPMの周が ZERO_STALL_CYCLE_SEC より新しい。
# 運転設定の「停止」・使用量の待ち・緊急停止・失敗の待ちの間はPMを起こさない（pm-loop.sh）ので、回っていないとみなす
stall_pm_cycling() {
  local last
  case "$rc" in 0|10) ;; *) return 1 ;; esac
  [[ "$manual" == 1 ]] && return 1
  last="$(tail -n 1 "$stall_state/stall-watch-pm-cycles" 2>/dev/null)"
  [[ "$last" =~ ^[0-9]+$ ]] && (( now - last < stall_cycle_after ))
}
# その担当についての出来事を、PMに最後に渡した時刻（pm-wake.log の行の頭。なければ 0）
stall_handed_at() {
  awk -F'\t' -v id="$1" -v now="$now" '$3 == id && $1 ~ /^[0-9]+$/ && $1 + 0 <= now + 0 { if ($1 + 0 > m) m = $1 + 0 } END { print m + 0 }' \
    "$stall_state/pm-wake.log" 2>/dev/null || echo 0
}
# PMがその担当に最後に手を打った時刻（keep・tell・wrapup・stop。担当の messages.log。なければ 0）。上限の区切り
# （wrapup-limit）は数えない
stall_pm_action_at() {
  awk -v now="$now" '$1 ~ /^[0-9]+$/ && $1 + 0 <= now + 0 && ($2 == "keep" || ($2 == "queued" && ($4 == "tell" || $4 == "wrapup")) || ($2 == "stopped" && $3 == "pm")) { if ($1 + 0 > m) m = $1 + 0 } END { print m + 0 }' \
    "$stall_state/agents/$1/messages.log" 2>/dev/null || echo 0
}

# 担当の止まり（起動か最後のプッシュから ZERO_STALL_AGENT_SEC、プッシュも最終報告もないまま動いている）。
# 止まりはまずPMが扱う（#311。docs/specs/agent-supervision.md の3.5）。次のどれかのときだけオーナーに知らせる：
#   1. 同じ役割・同じチケットで2回目（前の担当が「数える終わり方」で終わったか、止まりとして知らせた）
#   2. PMの周が回っていない（stall_pm_cycling）
#   3. 見張りがこの担当の出来事を作れない（stream.jsonl がない＝この変更の前に起動した担当、jq がない）
#   4. PMに出来事を渡してから ZERO_STALL_PM_GRACE_SEC たっても、その後にPMが手を打っていない
# 見張りが出来事を作れる担当で、まだPMに渡していないときは知らせない：同じ基準の止まりを、連続運転の見張り
# （pm-loop.sh の supervise_agents）が「プッシュのないまま動いている」としてPMに渡し、4で数える（code-reviewer の
# 申し送り N1。道具を使い続けていてほかの出来事のない担当でも、まずPMに渡るようにする）
stall_check_agents() {
  local id role ticket started push base n oid ost ostarted title msg why handed acted
  local -a ids=()
  mapfile -t ids < <(agent_ids)
  for id in "${ids[@]}"; do
    [[ -n "$id" && "$(agent_state "$id")" == "実行中" ]] || continue
    role="$(as_meta "$id" role)"; ticket="$(as_meta "$id" ticket)"; started="$(as_meta "$id" started)"
    [[ "$role" =~ ^[a-z][a-z-]*$ && "$ticket" =~ ^[0-9]+$ && "$started" =~ ^[0-9]+$ ]] || continue
    push="$(agent_last_push "$id")"
    base=$started
    (( push > base )) && base=$push
    (( now - base >= stall_agent_after )) || continue
    key="agent:$id:$base"
    [[ -z "${sent[$key]:-}" ]] || continue
    # 同じ役割・同じチケットの前の担当（7日以内）が、数える終わり方で終わったか、止まりとして知らせたもの
    n=1
    for oid in "${ids[@]}"; do
      [[ -n "$oid" && "$oid" != "$id" ]] || continue
      [[ "$(as_meta "$oid" role)" == "$role" && "$(as_meta "$oid" ticket)" == "$ticket" ]] || continue
      ostarted="$(as_meta "$oid" started)"
      [[ "$ostarted" =~ ^[0-9]+$ ]] && (( ostarted < started && ostarted >= now - 7 * 86400 )) || continue
      ost="$(agent_state "$oid")"
      if agent_counts_as_stall "$ost" || printf '%s\n' "${!sent[@]}" | grep -q "^agent:$oid:"; then
        n=$(( n + 1 ))
      fi
    done
    why=""
    if (( n >= 2 )); then
      why="同じチケットで${n}回目"
    elif ! stall_pm_cycling; then
      why="PMの周が回っていないため、PMは手を打てません"
    elif ! agent_supervisable "$id"; then
      why="見張りがこの担当の様子を読めないため、PMに渡せていません"
    else
      handed="$(stall_handed_at "$id")"; acted="$(stall_pm_action_at "$id")"
      if (( handed > 0 && acted < handed && now - handed >= stall_pm_grace )); then
        why="PMに知らせてから$(( (now - handed) / 60 ))分、PMが手を打っていません"
      fi
    fi
    if [[ -z "$why" ]]; then
      log "止まりの見張り：担当 ${id} の止まりはPMに任せました。"
      continue
    fi
    if (( push > 0 )); then
      msg="担当 ${id}（${role}、#${ticket}）が$(( (now - started) / 60 ))分動いていますが、最後のプッシュ（$(jst "$push")）から$(( (now - push) / 60 ))分、プッシュも最終報告もありません。"
    else
      msg="担当 ${id}（${role}、#${ticket}）が$(( (now - started) / 60 ))分、プッシュも最終報告もないまま動いています。"
    fi
    if (( n >= 2 )); then
      title="ZERO：同じチケットの担当が再び止まっています（#${ticket}、${n}回目）"
      msg+=$'\n'"同じチケットの前の担当も、中断・時間切れ・止めた・上限で区切ったか、止まったまま終わっています（${n}回目）。担当の権限では直せない問題か、持ち時間の中で終えられない指示かもしれません。"
    else
      title="ZERO：担当が止まっているようです（#${ticket}）"
      msg+=$'\n'"知らせた理由：${why}"
    fi
    stall_send "$key" "$title" "$msg" "$gh_url/issues/$ticket"
  done
}

# ---- 実質の変化 ----
stall_check_progress() {
  local pfile="$stall_state/stall-watch-progress" out main prs since="" old_main="" old_prs="" files changed=0 cycles last_kind
  # PMの周が回っていない間は、「周は回っているのに進まない」に当たらない（受入条件1）。人が直す状態も同じ
  [[ "$manual" == 1 ]] && return 0
  case "$rc" in
    0|10) ;;
    11|12|15)
      # 意図した待ち（停止・使用量の待ち・緊急停止）：止まりの始まりを今に進める。GitHub には問い合わせない
      if [[ -f "$pfile" ]] && grep -q '^since=' "$pfile"; then
        sed "s/^since=.*/since=${now}/" "$pfile" >"$pfile.tmp" && mv -f "$pfile.tmp" "$pfile"
      fi
      return 0 ;;
    *) return 0 ;;   # 失敗など：周が回らない止まり（nocycle）として知らせる
  esac
  out="$(cd "$stall_state" && GH_REPO="$owner_notify_repo" timeout 60 gh pr list --state open --limit 100 \
      --json number,headRefOid 2>/dev/null)" \
    && prs="$(jq -r 'sort_by(.number) | map("\(.number):\(.headRefOid)") | join(",")' <<<"$out" 2>/dev/null)" \
    && main="$(cd "$stall_state" && timeout 60 gh api "repos/$owner_notify_repo/commits/main" --jq .sha 2>/dev/null)" \
    && [[ "$main" =~ ^[0-9a-f]{40}$ && "$prs" =~ ^[0-9a-f:,]*$ ]] \
    || { log "止まりの見張り：PR と main の様子を GitHub から集められませんでした。次の回に見ます。"; return 0; }
  if [[ -f "$pfile" ]]; then
    since="$(sed -n 's/^since=//p' "$pfile" | head -n 1)"
    old_main="$(sed -n 's/^main=//p' "$pfile" | head -n 1)"
    old_prs="$(sed -n 's/^prs=//p' "$pfile" | head -n 1)"
  fi
  if ! [[ "$since" =~ ^[0-9]+$ ]] || (( since > now )); then
    changed=1
  elif [[ "$prs" != "$old_prs" ]]; then
    changed=1
  elif [[ "$main" != "$old_main" ]]; then
    # main が進んだ：PMの周の記録の外を変えていれば実質の変化。比べられなければ（履歴の書き換えなど）変化とみなす
    if ! [[ "$old_main" =~ ^[0-9a-f]{40}$ ]] \
        || ! files="$(cd "$stall_state" && timeout 60 gh api "repos/$owner_notify_repo/compare/${old_main}...${main}" \
              --jq '.files[].filename' 2>/dev/null)" \
        || grep -vE '^(docs/status/|docs/process/lessons\.md$)' <<<"$files" | grep -q .; then
      changed=1
    fi
  fi
  (( changed )) && since=$now
  printf 'since=%s\nmain=%s\nprs=%s\n' "$since" "$main" "$prs" >"$pfile.tmp" && mv -f "$pfile.tmp" "$pfile"
  (( changed )) && return 0
  (( now - since >= stall_progress_after )) || return 0
  cycles="$(awk -v s="$since" '$1 ~ /^[0-9]+$/ && $1 >= s' "$stall_state/stall-watch-pm-cycles" 2>/dev/null | wc -l)"
  (( cycles >= 2 )) || return 0
  case "$rc" in
    10) last_kind="作業なし" ;;
    0) last_kind="続けて次の周" ;;
    *) last_kind="PMは起動していない（終了コード ${rc}）" ;;
  esac
  stall_send "progress:$since" "ZERO：連続運転が進んでいません" \
    "PMの周は${cycles}回回っていますが、$(jst "$since")から$(( (now - since) / 60 ))分、PR の更新・取り込みと main への実質のコミットがありません。"$'\n'"直近の周：${last_kind}"$'\n'"動いている担当：$(stall_running_summary)" \
    "$gh_url/pulls"
}

# ---- PMの周が回っていない（連続運転の中から） ----
stall_check_cycle() {
  local ref started reason started_file="$stall_state/stall-watch-started"
  # 運転設定の「停止」と、監視役の緊急停止（監視役と owner-notify.sh が知らせる）は、意図した止まり。
  # 停止が明けた時刻を基準にするため、停止の間は基準を今に書き直す
  if [[ "$rc" == 11 || "$rc" == 15 ]]; then echo "$now" >"$started_file"; return 0; fi
  ref="$(tail -n 1 "$stall_state/stall-watch-pm-cycles" 2>/dev/null)"
  started="$(head -n 1 "$started_file" 2>/dev/null)"
  if [[ "$started" =~ ^[0-9]+$ ]] && (( started > now )); then echo "$now" >"$started_file"; started=$now; fi
  if [[ "$started" =~ ^[0-9]+$ ]] && { ! [[ "$ref" =~ ^[0-9]+$ ]] || (( started > ref )); }; then ref=$started; fi
  if ! [[ "$ref" =~ ^[0-9]+$ ]]; then echo "$now" >"$started_file"; return 0; fi
  (( now - ref >= stall_cycle_after )) || return 0
  if [[ "$manual" == 1 ]]; then
    reason="人が直す状態（作業コピーや git の設定。仮想マシンのログを見てください）"
  else
    case "$rc" in
      10) reason="${stall_idle_reason:-作業なしの待ち}" ;;
      12)
        if [[ "$resume_at" =~ ^[0-9]+$ ]]; then
          reason="使用量の待ち（枠のリセットの後、$(jst "$resume_at")ごろに自動で再開する見込み）"
        else
          reason="使用量の待ち（リセット時刻は読み取れていない）"
        fi ;;
      13) reason="使用量を測れない" ;;
      14) reason="前のサイクルが動いている" ;;
      16) reason="運転設定を確かめられない（main を最新にできないなど）" ;;
      124|137) reason="サイクル全体の時間の上限を超えた" ;;
      *) reason="サイクルの失敗（終了コード ${rc}。ログイン切れなど）" ;;
    esac
  fi
  stall_send "nocycle:$ref" "ZERO：PMの周が$(( (now - ref) / 3600 ))時間回っていません" \
    "運転は稼働中ですが、$(jst "$ref")からPMの周が回っていません。"$'\n'"待ちの理由：${reason}" "$gh_url"
}

# ---- 連続運転が動いた記録が途絶えた（監視役の起動から） ----
stall_check_silent() {
  local hb mode_line
  hb="$(head -n 1 "$stall_state/pm-loop-heartbeat" 2>/dev/null)"
  [[ "$hb" =~ ^[0-9]+$ ]] || return 0
  (( now - hb >= stall_cycle_after )) || return 0
  [[ -z "${sent[loop-silent:$hb]:-}" ]] || return 0
  # 運転設定（main の docs/status/STATUS.md の「- 運転：」の行）が停止なら知らせない。読めなければ知らせる
  mode_line="$(cd "$stall_state" && timeout 60 gh api -H 'Accept: application/vnd.github.raw' \
    "repos/$owner_notify_repo/contents/docs/status/STATUS.md" 2>/dev/null | grep -m 1 '^- 運転：')"
  [[ "$mode_line" == *停止* ]] && return 0
  stall_send "loop-silent:$hb" "ZERO：連続運転が$(( (now - hb) / 3600 ))時間動いていません" \
    "連続運転（zero-pm-loop）が、$(jst "$hb")から動いた記録を残していません。プロセスが止まっているか、周の中で止まっています。仮想マシンで systemctl status zero-pm-loop.service を確かめてください（PM をクラウドで動かしているときは、起こし役の systemctl status zero-cloud-wake.service）。" \
    "$gh_url"
}
