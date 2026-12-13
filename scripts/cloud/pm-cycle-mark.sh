#!/usr/bin/env bash
# PM 活動中フラグ（#701）。クラウドの PM の周が、始めに「動いている」フラグを立て、終わりに下ろす。仮想マシンの起こし役
# （scripts/host/cloud-wake.sh）は、フラグが「動いている」の間は PM の周を起こさない（起こすのは起こし役だけ）。
# フラグは、フラグのためだけのブランチ（status/pm-cycle）の pm-cycle.md に置く（main の履歴を周ごとの書き換えで汚さない）。
# 書き換えは、読んだ版を親にしたコミットを、強制せずにプッシュする。間にほかの周が書き換えていればプッシュが断られる
# ので、読み直してやり直す（同時に2つの周がフラグを立てることはない）。作業コピーと HEAD は変えない。
#
# 使い方：
#   pm-cycle-mark.sh start <呼び名>   フラグを立てる（scripts/cloud/pm-cycle-start.sh が、続けるときに呼ぶ）
#     0 立てた（前の周のフラグが古ければ引き継ぎ、そのことを出力に書く）、7 ほかの周が動いている、1 読めない・書けない
#   pm-cycle-mark.sh end [continue]   自分のフラグを下ろす。continue なら「続き：あり」にする（起こし役がすぐ次の周を起こす）。
#     フラグがほかの周に引き継がれていれば触らない。フラグを持っていなければ何もしない。0 下ろした・何もしない、1 書けない
#   pm-cycle-mark.sh end-if-logged    終わりのフック（.claude/hooks/cloud-pm-cycle-end.sh）が使う。この周がフラグを立てた後に
#     origin の main のサイクルの記録（docs/status/cycle-log.md）が書かれていれば、「続き：なし」で外す。書かれていなければ
#     外さない（応答を一度終えても、背景のコマンドの終わりで起き直して周を続けることがあるため。記録は周の終わりに書く）
#   pm-cycle-mark.sh status           フラグを読み、key=value の行で出す（起こし役が使う）。1 読めない
#     state=none|running|ended、started・ended（Unix 時刻。なければ 0）、continue=0|1、stale=0|1（動いているのに
#     ZERO_PM_MARK_STALE_SEC を超えた）、session、member
#
# 環境変数：ZERO_PM_MARK_STALE_SEC（既定 5400 = 90分。これより古い「動いている」は止まった周とみなす）、
#   ZERO_MARK_REPO（作業コピー。既定は CLAUDE_PROJECT_DIR か、このスクリプトのリポジトリ）。
# フラグのブランチは担当と同じ名義でも書けるので、中身を信用しすぎない：始めた時刻が読めない・先の時刻なら古いフラグとして
# 扱い（いつまでも古くならないフラグで止められないように）、セッション・メンバーは英数字などに絞ってから出力に入れる。
# 読み方は read_mark の1か所にまとめる（#702 のレビュー）。
#   自分のセッションの ID は CLAUDE_CODE_REMOTE_SESSION_ID（クラウドのセッションが持つ）。
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="${ZERO_MARK_REPO:-${CLAUDE_PROJECT_DIR:-$(cd "$here/../.." && pwd)}}"
branch="status/pm-cycle"
file="pm-cycle.md"
ref="refs/remotes/origin/$branch"
mine="$HOME/.local/state/zero/cloud/pm-mark"
stale=5400
[[ "${ZERO_PM_MARK_STALE_SEC:-}" =~ ^[1-9][0-9]*$ ]] && stale="$ZERO_PM_MARK_STALE_SEC"

g() { git -C "$root" "$@"; }
field() { sed -n "s/^- $1：//p" <<<"$2" | head -n 1; }
iso() { date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ 2>/dev/null || date -u -r "$1" +%Y-%m-%dT%H:%M:%SZ; }
epoch() {
  [[ "$1" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || { echo 0; return; }
  date -u -d "$1" +%s 2>/dev/null || date -u -j -f '%Y-%m-%dT%H:%M:%SZ' "$1" +%s 2>/dev/null || echo 0
}

# read_mark：$doc から欄を読む（m_state・m_started・m_started_raw・m_ended・m_cont・m_session・m_member）。
# 始めた時刻・終えた時刻は、読めないか、今より5分を超えて先なら 0（古い）にする
read_mark() {
  local now
  now=$(date +%s)
  case "$(field 状態 "$doc")" in 動いている) m_state=running ;; 終わった) m_state=ended ;; *) m_state=none ;; esac
  m_started_raw="$(field 始めた時刻 "$doc")"
  m_started="$(epoch "$m_started_raw")"; (( m_started > now + 300 )) && m_started=0
  m_ended="$(epoch "$(field 終えた時刻 "$doc")")"; (( m_ended > now + 300 )) && m_ended=0
  [[ "$(field 続き "$doc")" == あり ]] && m_cont=1 || m_cont=0
  m_session="$(field セッション "$doc" | tr -cd 'A-Za-z0-9_-' | cut -c1-80)"
  m_member="$(field メンバー "$doc" | tr -cd 'a-z0-9_-' | cut -c1-16)"
}

# fetch_mark：origin のフラグを読む。0 読んだ（$doc・$parent）、2 フラグのブランチがない、1 読めない
fetch_mark() {
  local rc=0
  doc=""; parent=""
  timeout 60 git -C "$root" ls-remote --exit-code -q origin "refs/heads/$branch" >/dev/null 2>&1 || rc=$?
  if [[ $rc == 2 ]]; then
    g update-ref -d "$ref" 2>/dev/null
    return 2
  fi
  [[ $rc == 0 ]] || return 1
  timeout 60 git -C "$root" fetch -q origin "+refs/heads/$branch:$ref" 2>/dev/null || return 1
  parent="$(g rev-parse -q --verify "$ref^{commit}")" || return 1
  doc="$(g show "$ref:$file" 2>/dev/null)"
  return 0
}

# write_mark <状態> <メンバー> <セッション> <始めた時刻> <終えた時刻> <続き> <コミットの題>：$parent を親にして
# プッシュする。0 書いた、1 断られた（ほかの周が先に書いた）か書けない
write_mark() {
  local body blob tree commit ident=()
  body="$(printf '%s\n' "# PM 活動中フラグ" "" \
    "クラウドの PM の周が、始めと終わりに書き換える（scripts/cloud/pm-cycle-mark.sh。#701）。仮想マシンの起こし役は、「動いている」の間は PM の周を起こさない。人の手では書き換えない。" "" \
    "- 状態：$1" "- メンバー：$2" "- セッション：$3" "- 始めた時刻：$4" "- 終えた時刻：$5" "- 続き：$6")"
  g config user.email >/dev/null 2>&1 || ident=(-c user.name=ZERO-PM -c user.email=noreply@anthropic.com)
  blob="$(printf '%s\n' "$body" | g hash-object -w --stdin)" || return 1
  tree="$(printf '100644 blob %s\t%s\n' "$blob" "$file" | g mktree)" || return 1
  if [[ -n "$parent" ]]; then
    commit="$(git "${ident[@]}" -C "$root" commit-tree "$tree" -p "$parent" -m "$7")" || return 1
  else
    commit="$(git "${ident[@]}" -C "$root" commit-tree "$tree" -m "$7")" || return 1
  fi
  timeout 60 git -C "$root" push -q origin "$commit:refs/heads/$branch" 2>/dev/null
}

cmd_start() {
  local me="$1" sid now try
  [[ "$me" =~ ^[a-z][a-z0-9_-]{0,15}$ ]] || { echo "PM 活動中フラグ：呼び名が正しくありません：$me" >&2; return 1; }
  sid="${CLAUDE_CODE_REMOTE_SESSION_ID:-}"
  [[ "$sid" =~ ^[A-Za-z0-9_-]+$ ]] || sid="unknown-$$-$(date +%s)"  # フラグを読むときの絞り方（英数字など）を通る形にする
  for try in 1 2 3; do
    now=$(date +%s)
    fetch_mark
    case $? in
      1) echo "PM 活動中フラグ：origin のフラグ（$branch）を読めませんでした。"; return 1 ;;
    esac
    read_mark
    if [[ "$m_state" == running && "$m_session" != "$sid" ]]; then
      if (( m_started > 0 && now - m_started < stale )); then
        echo "PM 活動中フラグ：ほかの PM の周が動いています（${m_member:-不明}、セッション ${m_session:-不明}、$(( (now - m_started) / 60 ))分前から）。"
        return 7
      fi
      echo "PM 活動中フラグ：前の PM の周（${m_member:-不明}、セッション ${m_session:-不明}）が $(( stale / 60 ))分を超えて終わっていない（または始めた時刻が読めない）ので、止まったとみなして引き継ぎます。そのセッションが自分のアカウントで動いていれば、interrupt_session で止めてください。"
    fi
    if write_mark 動いている "$me" "$sid" "$(iso "$now")" - なし "PM 活動中フラグ：動いている（$me）"; then
      mkdir -p "$(dirname "$mine")"
      printf 'session=%s\nstarted=%s\n' "$sid" "$(iso "$now")" >"$mine"
      echo "PM 活動中フラグ：この周のフラグを立てました（セッション ${sid}）。"
      return 0
    fi
    sleep $(( try * 2 ))
  done
  echo "PM 活動中フラグ：フラグを書けませんでした（プッシュが3回断られた）。"
  return 1
}

cmd_end() {
  local cont=なし sid started try logged
  [[ "${1:-}" == continue ]] && cont=あり
  [[ -f "$mine" ]] || { echo "PM 活動中フラグ：この周はフラグを持っていません。"; return 0; }
  sid="$(sed -n 's/^session=//p' "$mine")"; started="$(sed -n 's/^started=//p' "$mine")"
  if [[ "${1:-}" == if-logged ]]; then
    # この周がフラグを立てた後に、サイクルの記録が origin の main に書かれたか
    timeout 60 git -C "$root" fetch -q origin main 2>/dev/null || { echo "PM 活動中フラグ：origin の main を読めないので、下ろしません。"; return 0; }
    logged="$(g log -1 --format=%ct origin/main -- docs/status/cycle-log.md 2>/dev/null)"
    if ! [[ "$logged" =~ ^[0-9]+$ ]] || (( logged < $(epoch "$started") )); then
      echo "PM 活動中フラグ：この周のサイクルの記録がまだないので、下ろしません（周が続いているかもしれないため）。"
      return 0
    fi
  fi
  for try in 1 2 3; do
    fetch_mark || { echo "PM 活動中フラグ：origin のフラグを読めませんでした。"; return 1; }
    read_mark
    if [[ "$m_state" != running || "$m_session" != "$sid" || "$m_started_raw" != "$started" ]]; then
      echo "PM 活動中フラグ：フラグはもうこの周のものではありません（引き継がれたか、下ろされている）。触りません。"
      rm -f "$mine"
      return 0
    fi
    if write_mark 終わった "$m_member" "$sid" "$started" "$(iso "$(date +%s)")" "$cont" "PM 活動中フラグ：終わった（続き：$cont）"; then
      rm -f "$mine"
      echo "PM 活動中フラグ：この周のフラグを下ろしました（続き：${cont}）。"
      return 0
    fi
    sleep $(( try * 2 ))
  done
  echo "PM 活動中フラグ：フラグを下ろせませんでした（プッシュが3回断られた）。"
  return 1
}

cmd_status() {
  local rc=0
  fetch_mark || rc=$?
  [[ $rc == 1 ]] && return 1
  if [[ $rc == 2 ]]; then
    printf 'state=none\nstarted=0\nended=0\ncontinue=0\nstale=0\nsession=\nmember=\n'
    return 0
  fi
  read_mark
  printf 'state=%s\nstarted=%s\nended=%s\ncontinue=%s\n' "$m_state" "$m_started" "$m_ended" "$m_cont"
  [[ $m_state == running ]] && (( $(date +%s) - m_started >= stale )) && echo stale=1 || echo stale=0
  printf 'session=%s\nmember=%s\n' "$m_session" "$m_member"
}

case "${1:-}" in
  start) cmd_start "${2:-}" ;;
  end) cmd_end "${2:-}" ;;
  end-if-logged) cmd_end if-logged ;;
  status) cmd_status ;;
  *) echo "使い方：pm-cycle-mark.sh start <呼び名> | end [continue] | end-if-logged | status" >&2; exit 2 ;;
esac
