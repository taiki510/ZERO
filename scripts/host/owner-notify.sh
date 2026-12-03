# shellcheck shell=bash
# オーナーの作業が要るものを GitHub から集め、まだ知らせていないものだけを ntfy でオーナーのスマートフォンに
# 知らせる（#176）。scripts/pm-loop.sh（1周ごと）と scripts/host/audit-cycle.sh（監視の後）が読み込み、
# owner_notify を呼ぶ。読み込む側で、load-env.sh（zero_ntfy_topic）と log 関数を用意しておくこと。
#
# 知らせるもの（キーは「種類:番号」）
#   decision:N    開いている owner-decision の Issue（連続運転の【連続運転】の Issue を含む）
#   audit-stop:N  開いている audit-stop の Issue（監視役の緊急停止）
#   pr-label:N    owner-approved がないために取り込めない PR
#   pr-relabel:N  owner-approved の付け直しが要るために取り込めない PR
#   PR は .claude/hooks/check-merge-ready.sh の判定から拾う。owner-approved のほかに止めている理由（レビュー、CI、
#   gate-change-approved など）が残っている間は知らせない（オーナーが付けた後に中身が変わって付け直しになる手間を
#   避けるため。ほかの理由がなくなった周で知らせる）。check-merge-ready.sh は作業コピーのファイルなので、
#   呼ぶ側が「作業コピーを信用できる」（変更のない main で、git の設定も手元のコミットも確かめた）ときだけ
#   owner_notify prs で呼ぶ。そうでないときは Issue だけを集める
#
# 送り方
#   - 新しいものは1件ずつ送る。本文は番号・タイトル・何をしてほしいかだけで、Issue・PR の本文は送らない。
#     GitHub の URL を click（ntfy の Click ヘッダーと同じ働き。通知を押すと開く）に入れる
#   - 知らせたものは ~/.local/state/zero/owner-notify-sent に「キー<TAB>最初に送った時刻<TAB>最後に送った時刻」で記録し、
#     同じものを重ねて送らない。24時間たっても残っているものは、1日1回まとめて1件で送り直す
#   - 集めたときに残っていなかったものは記録から消す（後でまた要るようになったら、新しいものとして送る）。
#     その種類を集められなかったとき（GitHub に問い合わせられない、判定できない）は、記録を消さない
#   - 1回に個別に送るのは 10件まで。残りは次の回に送る
#   - 送れなかったら、ログに書いて終える（記録しないので、次の回に送り直す）。通知の失敗で周を止めない
#
# トピック名の扱い（トピック名を知る人は誰でも、この通知を読み、偽の通知を送れる）
#   - ~/.config/zero/pm.env の ZERO_NTFY_TOPIC を load-env.sh がシェルの変数 zero_ntfy_topic に移し、環境変数からは消す
#     （Claude などの子のプロセスに渡さない）
#   - ntfy には JSON で送り（https://ntfy.sh/ に POST）、トピック名は JSON の本文に入れて標準入力から curl に渡す。
#     URL やコマンドの引数（ps で見える）に入れない。curl のエラー出力は捨て、終了コードと HTTP の状態だけをログに書く
#   - 設定がなければ送らず、ログに1回だけ書く（設定されるまで、同じことを書かない）
#
# GitHub への問い合わせは、作業コピーの外（状態のフォルダ）で GH_REPO を決めて行う。gh が作業コピーの git の
# 設定を読まないようにするため（作業コピーを信用できない周でも Issue は集めるので）。

owner_notify_server="https://ntfy.sh/"
owner_notify_repo="${ZERO_NOTIFY_GH_REPO:-taiki510/ZERO}"
owner_notify_max_each=10
owner_notify_remind_sec=86400

# owner_notify [prs]：集めて送る。いつも 0 を返す（失敗はログに書くだけ）。
#   中身はサブシェルで動かす（変数を呼ぶ側に漏らさない。ロックのファイル記述子 7 も終わると閉じる）
owner_notify() (
  set -uo pipefail
  local mode="${1:-}"
  local state="$HOME/.local/state/zero"
  local sent_file="$state/owner-notify-sent"
  local unset_mark="$state/owner-notify-unset" bad_mark="$state/owner-notify-bad-topic"
  local topic="${zero_ntfy_topic:-}"
  mkdir -p "$state" || return 0

  if [[ -z "$topic" ]]; then
    if [[ ! -e "$unset_mark" ]]; then
      log "オーナーへの通知（ntfy）は送りません（~/.config/zero/pm.env に ZERO_NTFY_TOPIC がない）。設定されるまで、このことは書きません。"
      : >"$unset_mark"
    fi
    return 0
  fi
  rm -f "$unset_mark"
  # ntfy のトピック名に使える文字と長さ。違えば送らない（中身はログに書かない）
  if ! [[ "$topic" =~ ^[A-Za-z0-9_-]{1,64}$ ]]; then
    if [[ ! -e "$bad_mark" ]]; then
      log "オーナーへの通知（ntfy）は送りません（ZERO_NTFY_TOPIC の形が正しくない。英数字と _ - の64文字まで）。"
      : >"$bad_mark"
    fi
    return 0
  fi
  rm -f "$bad_mark"
  local cmd
  for cmd in curl jq gh flock timeout; do
    command -v "$cmd" >/dev/null 2>&1 || { log "オーナーへの通知を送れません（${cmd} がない）。"; return 0; }
  done
  # 連続運転と監視役が同時に送らないよう、記録をロックする
  exec 7>"$state/owner-notify.lock" || return 0
  flock -w 120 7 || { log "オーナーへの通知を送れません（ロックを取れない）。次の回に試します。"; return 0; }

  local now items
  now=$(date +%s)
  items="$(mktemp)" || return 0
  # shellcheck disable=SC2064
  trap "rm -f '$items' '$items.new'" EXIT
  # 集められた種類（記録を消してよい種類）と、判定できなかった PR の番号
  local ok_decision=0 ok_stop=0 ok_prs=0
  local -A keep_pr=()

  # 1行1件：キー<TAB>URL<TAB>依頼<TAB>タイトル。タイトルは制御文字を除いて80文字までにする。
  # URL は ZERO の Issue・PR の形のときだけ使う
  local jq_lines='
    def clean: tostring | gsub("[\u0000-\u001f\u007f]"; " ") | .[0:80];
    .[] | (.number | tostring) as $num | select($num | test("^[0-9]+$"))
    | [ ($kind + ":" + $num),
        (if (.url // "" | test("^https://github\\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/(issues|pull)/[0-9]+$")) then .url else "" end),
        ($ask | gsub("#N"; "#" + $num)),
        (.title // "" | clean) ]
    | @tsv'
  local out
  # owner-decision の Issue。連続運転の知らせは、依頼の言い方を変える
  if out="$(cd "$state" && GH_REPO="$owner_notify_repo" timeout 60 gh issue list --label owner-decision --state open \
      --limit 100 --json number,title,url 2>/dev/null)" \
    && jq -r --arg kind decision --arg ask "判断待ち #N に答えてください" "$jq_lines" <<<"$out" >>"$items" 2>/dev/null; then
    ok_decision=1
    sed -i 's/\t判断待ち \(#[0-9]*\) に答えてください\t\(【連続運転】\)/\t連続運転が止まっています。\1 を見て、仮想マシンで直してください\t\2/' "$items"
  else
    log "オーナーへの通知：owner-decision の Issue を集められませんでした。"
  fi
  if out="$(cd "$state" && GH_REPO="$owner_notify_repo" timeout 60 gh issue list --label audit-stop --state open \
      --limit 100 --json number,title,url 2>/dev/null)" \
    && jq -r --arg kind audit-stop --arg ask "監視役の緊急停止 #N を確かめてください（閉じるまでPMは止まります）" "$jq_lines" <<<"$out" >>"$items" 2>/dev/null; then
    ok_stop=1
  else
    log "オーナーへの通知：audit-stop の Issue を集められませんでした。"
  fi

  # owner-approved を待っている PR（作業コピーを信用できるときだけ。check-merge-ready.sh は作業コピーのファイル）
  if [[ "$mode" == prs ]]; then
    local checker="$repo/.claude/hooks/check-merge-ready.sh" prs n title url verdict rc ng other owner_ng
    if out="$(cd "$state" && GH_REPO="$owner_notify_repo" timeout 60 gh pr list --state open --limit 50 \
        --json number,title,url,isDraft 2>/dev/null)" \
      && prs="$(jq -r '.[] | select(.isDraft | not) | .number | tostring | select(test("^[0-9]+$"))' <<<"$out" 2>/dev/null)"; then
      ok_prs=1
      for n in $prs; do
        verdict="$(cd "$repo" && timeout 180 "$checker" "$n" 2>/dev/null)"; rc=$?
        if (( rc == 0 )); then continue; fi
        if (( rc != 1 )); then keep_pr[$n]=1; continue; fi
        ng="$(grep -E '^  NG  ' <<<"$verdict")"
        owner_ng="$(grep -F 'owner-approved' <<<"$ng")"
        other="$(grep -vF 'owner-approved' <<<"$ng")"
        [[ -n "$owner_ng" && -z "$other" ]] || continue
        if grep -qF '付け直' <<<"$owner_ng"; then
          jq -r --arg kind pr-relabel --arg ask "PR #N の owner-approved を付け直してください（付けた後に方針の文書が変わったか、付けた人・時刻を確かめられない）" \
            --argjson n "$n" "[.[] | select(.number == \$n)] | $jq_lines" <<<"$out" >>"$items" 2>/dev/null
        else
          jq -r --arg kind pr-label --arg ask "PR #N に owner-approved を付けてください" \
            --argjson n "$n" "[.[] | select(.number == \$n)] | $jq_lines" <<<"$out" >>"$items" 2>/dev/null
        fi
      done
    else
      log "オーナーへの通知：PR を集められませんでした。"
    fi
  fi

  # 送った記録を読む
  local -A first=() last=()
  local key f l
  if [[ -f "$sent_file" ]]; then
    while IFS=$'\t' read -r key f l; do
      [[ "$key" =~ ^(decision|audit-stop|pr-label|pr-relabel):[0-9]+$ && "$f" =~ ^[0-9]+$ && "$l" =~ ^[0-9]+$ ]] || continue
      first[$key]=$f; last[$key]=$l
    done <"$sent_file"
  fi

  local sent_now=() remind_keys=() remind_lines=() failed="" remind_url=""
  local ask k
  local -A seen=()
  while IFS=$'\t' read -r key url ask title; do
    [[ -n "$key" && -z "${seen[$key]:-}" ]] || continue
    seen[$key]=1
    if [[ -z "${first[$key]:-}" ]]; then
      [[ -z "$failed" ]] || continue
      if (( ${#sent_now[@]} >= owner_notify_max_each )); then continue; fi
      if owner_notify_send "ZERO：オーナーの作業" "${ask}"$'\n'"${title}" "$url"; then
        first[$key]=$now; last[$key]=$now
        sent_now+=("${key}")
      else
        failed="$owner_notify_error"
      fi
    elif (( now - ${last[$key]} >= owner_notify_remind_sec )); then
      remind_keys+=("$key")
      remind_lines+=("- ${ask}（${title}）")
      [[ -n "$remind_url" ]] || remind_url="${url%/*/*}"
    fi
  done <"$items"

  if [[ -z "$failed" && ${#remind_keys[@]} -gt 0 ]]; then
    # まとめの通知は、リポジトリのページを開く（URL の形を確かめてあるので、末尾の「/issues/N」を除いた形）
    if owner_notify_send "ZERO：24時間以上残っているオーナーの作業（${#remind_keys[@]}件）" \
        "$(printf '%s\n' "${remind_lines[@]}")" "$remind_url"; then
      for k in "${remind_keys[@]}"; do last[$k]=$now; done
      log "オーナーへの通知：24時間以上残っているもの ${#remind_keys[@]}件を、まとめて送り直しました（${remind_keys[*]}）。"
    else
      failed="$owner_notify_error"
    fi
  fi
  if (( ${#sent_now[@]} > 0 )); then
    log "オーナーへの通知を ${#sent_now[@]}件送りました（${sent_now[*]}）。"
  fi
  if [[ -n "$failed" ]]; then
    log "オーナーへの通知を送れませんでした（${failed}）。次の回に送り直します。"
  fi

  # 記録を書き直す：今あるものと、集められなかった種類のものを残す
  : >"$items.new" || return 0
  for k in "${!first[@]}"; do
    case "$k" in
      decision:*)   (( ok_decision )) && [[ -z "${seen[$k]:-}" ]] && continue ;;
      audit-stop:*) (( ok_stop )) && [[ -z "${seen[$k]:-}" ]] && continue ;;
      pr-label:*|pr-relabel:*)
        if [[ "$mode" == prs ]] && (( ok_prs )) && [[ -z "${seen[$k]:-}" && -z "${keep_pr[${k#*:}]:-}" ]]; then continue; fi ;;
    esac
    printf '%s\t%s\t%s\n' "$k" "${first[$k]}" "${last[$k]}" >>"$items.new"
  done
  mv -f "$items.new" "$sent_file" 2>/dev/null || log "オーナーへの通知：送った記録（${sent_file}）を書けませんでした。"
  return 0
)

# owner_notify_send <タイトル> <本文> <URL（空なら付けない）>：ntfy に1件送る。送れたら 0。
#   送れなかったら 1 を返し、理由（トピック名を含まない）を owner_notify_error に入れる
owner_notify_send() {
  local code rc
  code="$(printf '%s' "$topic" \
    | jq -Rsc --arg title "$1" --arg msg "$2" --arg click "$3" \
        '{topic: ., title: $title, message: $msg, tags: ["bell"]} + (if $click == "" then {} else {click: $click} end)' \
    | timeout 40 curl -sS -o /dev/null -w '%{http_code}' --max-time 30 -H 'Content-Type: application/json' \
        --data-binary @- "$owner_notify_server" 2>/dev/null)"
  rc=$?
  if (( rc == 0 )) && [[ "$code" =~ ^2[0-9][0-9]$ ]]; then return 0; fi
  owner_notify_error="curl の終了コード ${rc}、HTTP の状態 ${code:-なし}"
  return 1
}
