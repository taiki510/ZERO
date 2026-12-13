#!/usr/bin/env bash
# PM の周の印（#701）。クラウドの PM の周が、始めに「動いている」印を取り、終わりに外す。仮想マシンの起こし役
# （scripts/host/cloud-wake.sh）は、印が「動いている」の間は PM の周を起こさない（起こすのは起こし役だけ）。
# 印は、印のためだけのブランチ（status/pm-cycle）の pm-cycle.md に置く（main の履歴を周ごとの書き換えで汚さない）。
# 書き換えは、読んだ版を親にしたコミットを、強制せずにプッシュする。間にほかの周が書き換えていればプッシュが断られる
# ので、読み直してやり直す（同時に2つの周が印を取ることはない）。作業コピーと HEAD は変えない。
#
# 使い方：
#   pm-cycle-mark.sh start <呼び名>   印を取る（scripts/cloud/pm-cycle-start.sh が、続けるときに呼ぶ）
#     0 取った（前の周の印が古ければ引き継ぎ、そのことを出力に書く）、7 ほかの周が動いている、1 読めない・書けない
#   pm-cycle-mark.sh end [continue]   自分の印を外す。continue なら「続き：あり」にする（起こし役がすぐ次の周を起こす）。
#     印がほかの周に引き継がれていれば触らない。印を持っていなければ何もしない。0 外した・何もしない、1 書けない
#   pm-cycle-mark.sh status           印を読み、key=value の行で出す（起こし役が使う）。1 読めない
#     state=none|running|ended、started・ended（Unix 時刻。なければ 0）、continue=0|1、stale=0|1（動いているのに
#     ZERO_PM_MARK_STALE_SEC を超えた）、session、member
#
# 環境変数：ZERO_PM_MARK_STALE_SEC（既定 5400 = 90分。これより古い「動いている」は止まった周とみなす）、
#   ZERO_MARK_REPO（作業コピー。既定は CLAUDE_PROJECT_DIR か、このスクリプトのリポジトリ）。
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

# fetch_mark：origin の印を読む。0 読んだ（$doc・$parent）、2 印のブランチがない、1 読めない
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
  body="$(printf '%s\n' "# PM の周の印" "" \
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
  local me="$1" sid now st started osid try
  [[ "$me" =~ ^[a-z][a-z0-9_-]{0,15}$ ]] || { echo "印：呼び名が正しくありません：$me" >&2; return 1; }
  sid="${CLAUDE_CODE_REMOTE_SESSION_ID:-}"
  [[ "$sid" =~ ^[A-Za-z0-9_-]+$ ]] || sid="不明-$$-$(date +%s)"
  for try in 1 2 3; do
    now=$(date +%s)
    fetch_mark
    case $? in
      1) echo "印：origin の印（$branch）を読めませんでした。"; return 1 ;;
    esac
    st="$(field 状態 "$doc")"; started="$(epoch "$(field 始めた時刻 "$doc")")"; osid="$(field セッション "$doc")"
    if [[ "$st" == 動いている && "$osid" != "$sid" ]]; then
      if (( started > 0 && now - started < stale )); then
        echo "印：ほかの PM の周が動いています（$(field メンバー "$doc")、セッション ${osid}、$(( (now - started) / 60 ))分前から）。"
        return 7
      fi
      echo "印：前の PM の周（$(field メンバー "$doc")、セッション ${osid}）が $(( stale / 60 ))分を超えて終わっていないので、止まったとみなして引き継ぎます。そのセッションが自分のアカウントで動いていれば、interrupt_session で止めてください。"
    fi
    if write_mark 動いている "$me" "$sid" "$(iso "$now")" - なし "PM の周の印：動いている（$me）"; then
      mkdir -p "$(dirname "$mine")"
      printf 'session=%s\nstarted=%s\n' "$sid" "$(iso "$now")" >"$mine"
      echo "印：この周の印を取りました（セッション ${sid}）。"
      return 0
    fi
    sleep $(( try * 2 ))
  done
  echo "印：印を書けませんでした（プッシュが3回断られた）。"
  return 1
}

cmd_end() {
  local cont=なし sid started try
  [[ "${1:-}" == continue ]] && cont=あり
  [[ -f "$mine" ]] || { echo "印：この周は印を持っていません。"; return 0; }
  sid="$(sed -n 's/^session=//p' "$mine")"; started="$(sed -n 's/^started=//p' "$mine")"
  for try in 1 2 3; do
    fetch_mark || { echo "印：origin の印を読めませんでした。"; return 1; }
    if [[ "$(field 状態 "$doc")" != 動いている || "$(field セッション "$doc")" != "$sid" || "$(field 始めた時刻 "$doc")" != "$started" ]]; then
      echo "印：印はもうこの周のものではありません（引き継がれたか、外されている）。触りません。"
      rm -f "$mine"
      return 0
    fi
    if write_mark 終わった "$(field メンバー "$doc")" "$sid" "$started" "$(iso "$(date +%s)")" "$cont" "PM の周の印：終わった（続き：$cont）"; then
      rm -f "$mine"
      echo "印：この周の印を外しました（続き：${cont}）。"
      return 0
    fi
    sleep $(( try * 2 ))
  done
  echo "印：印を外せませんでした（プッシュが3回断られた）。"
  return 1
}

cmd_status() {
  local rc=0 st started ended now
  fetch_mark || rc=$?
  [[ $rc == 1 ]] && return 1
  if [[ $rc == 2 ]]; then
    printf 'state=none\nstarted=0\nended=0\ncontinue=0\nstale=0\nsession=\nmember=\n'
    return 0
  fi
  now=$(date +%s)
  case "$(field 状態 "$doc")" in 動いている) st=running ;; 終わった) st=ended ;; *) st=none ;; esac
  started="$(epoch "$(field 始めた時刻 "$doc")")"; ended="$(epoch "$(field 終えた時刻 "$doc")")"
  printf 'state=%s\nstarted=%s\nended=%s\n' "$st" "$started" "$ended"
  [[ "$(field 続き "$doc")" == あり ]] && echo continue=1 || echo continue=0
  [[ $st == running ]] && (( now - started >= stale )) && echo stale=1 || echo stale=0
  printf 'session=%s\nmember=%s\n' "$(field セッション "$doc" | tr -cd 'A-Za-z0-9_-')" "$(field メンバー "$doc" | tr -cd 'a-z0-9_-')"
}

case "${1:-}" in
  start) cmd_start "${2:-}" ;;
  end) cmd_end "${2:-}" ;;
  status) cmd_status ;;
  *) echo "使い方：pm-cycle-mark.sh start <呼び名> | end [continue] | status" >&2; exit 2 ;;
esac
