#!/usr/bin/env bash
# チケットごとに、業務が一つ通るまでの総量と、受入条件の達成・取り込み後の不具合を集める（#276）。
# 手で書き写さず、担当の記録（scripts/agents.sh が ~/.local/state/zero/agents/ に残すもの）、PMの記録
# （docs/status/run-costs.md）、GitHub（チケット・PR・コメント・ラベルの履歴）から集める。
# 記録の置き場所・形・数え方の決まりは docs/process/ticket-metrics.md。
#
# 使い方：
#   scripts/ticket-metrics.sh row <チケット番号>
#       1件の行を計算して出す（ファイルは変えない）。
#   scripts/ticket-metrics.sh record <チケット番号>...
#       計算した行を docs/status/ticket-metrics.md に書く（同じチケットの行があれば置き換える）。
#       PMがチケットを閉じる周に動かす。担当の記録は仮想マシンにしか残らないので、閉じた時点で書き留める。
#   scripts/ticket-metrics.sh update
#       記録した全部の行の「取り込み後の不具合」を、GitHub の今の様子で数え直す。
#   scripts/ticket-metrics.sh weekly [--since YYYY-MM-DD] [--until YYYY-MM-DD]
#       update をしてから、週次報告に貼る形（チケットごとの数字、役割ごとの使用量、使用枠の使用率）を出す。
#       既定は、今日（日本時間）までの7日間。
#
# 終了コード：0 できた、2 引数の誤り、1 そのほか（GitHub に尋ねられない、など）
#
# 環境変数：
#   ZERO_METRICS_FILE        記録のファイル（既定 docs/status/ticket-metrics.md）
#   ZERO_METRICS_RUN_COSTS   PMの周の記録（既定 docs/status/run-costs.md）
#   担当の記録は $HOME/.local/state/zero/agents/ から読む（scripts/agents.sh と同じ場所）。
set -uo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
metrics_file="${ZERO_METRICS_FILE:-$repo/docs/status/ticket-metrics.md}"
run_costs="${ZERO_METRICS_RUN_COSTS:-$repo/docs/status/run-costs.md}"
agents_dir="$HOME/.local/state/zero/agents"
id_re='^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$'
header='| チケット | 題 | 種類・リスク | 着手 | 取り込み | 所要 | 起動した担当 | 使用量（ドル換算） | うちやり直し | レビュー往復 | 受入条件 | 取り込み後の不具合 |'
sep='| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |'

die() { echo "$*" >&2; exit 1; }
for cmd in gh jq; do command -v "$cmd" >/dev/null 2>&1 || die "${cmd} がありません。"; done

# ISO 8601 の時刻を Unix 時刻に。空なら空
epoch() { [[ -n "${1:-}" && "$1" != null ]] && date -d "$1" +%s 2>/dev/null; }
jst() { [[ -n "${1:-}" ]] && TZ=Asia/Tokyo date -d "@$1" '+%Y-%m-%d %H:%M'; }
meta_get() { sed -n "s/^$2=//p" "$agents_dir/$1/meta" 2>/dev/null | tail -n 1; }
# 数でなければ 0（scripts/agents.sh の num と同じ。担当の記録の値を算術式に入れる前に通す）
num() { if [[ "${1:-}" =~ ^[0-9]+$ ]]; then echo "$1"; else echo 0; fi; }
# 表の1つの欄に入れられるようにする（| と改行を除く）
# （tr はバイト単位で置き換えるので、全角の文字には sed を使う）
cell() { tr '\n' ' ' <<<"$1" | sed 's/|/／/g; s/[[:space:]]\{1,\}/ /g; s/^ //; s/ $//'; }

# 担当の終わり方（scripts/agents.sh の agent_state のうち、終わったものの分け方と同じ）
agent_end() {
  local d="$agents_dir/$1" rc
  [[ -f "$d/exit" ]] || { echo "未完"; return; }
  rc="$(cat "$d/exit")"
  if [[ -e "$d/stopped" ]]; then echo "止めた"; return; fi
  case "$rc" in
    0) if jq -e '.is_error == true' "$d/out.json" >/dev/null 2>&1; then echo "失敗"; else echo "成功"; fi ;;
    124|137) echo "時間切れ" ;;
    *) echo "失敗" ;;
  esac
}
# 担当の使用量（ドル換算）。記録がない（動作中、途中で止めて out.json が空、数でない）ときは空。
# 値は「役割<TAB>使用量」の行に入れて集めるので、数の形のものだけを通す（担当は自分の記録を書けるため）
agent_usage() {
  local c
  c="$(jq -r 'select(type == "object") | .total_cost_usd | select(type == "number")' "$agents_dir/$1/out.json" 2>/dev/null | head -n 1)"
  if [[ "$c" =~ ^[0-9]+(\.[0-9]+)?([eE][-+]?[0-9]+)?$ ]]; then echo "$c"; fi
}
agent_cost() { local c; c="$(agent_usage "$1")"; echo "${c:-0}"; }
# 担当の役割。scripts/agents.sh が起動のときに確かめる形（.claude/agents/ の名前の形）でなければ「不明」
# （担当は自分の meta を書けるので、表の区切りの | や改行を持ち込ませない）
agent_role() { local r; r="$(meta_get "$1" role)"; if [[ "$r" =~ ^[a-z][a-z-]*$ ]]; then echo "$r"; else echo "不明"; fi; }
# 役割ごとの使用量の内訳。「役割<TAB>使用量」の行を受け取り、役割ごとに足して、多い順（同じ額は役割の名前の順）に
# 「役割 $x.xx」を・でつなぐ
role_breakdown() {
  awk -F'\t' 'NF == 2 { s[$1] += $2 } END { for (r in s) printf "%s\t%.4f\n", r, s[r] }' \
    | LC_ALL=C sort -t $'\t' -k2,2nr -k1,1 \
    | awk -F'\t' '{ printf "%s%s $%.2f", (NR > 1 ? "・" : ""), $1, $2 }'
}

# 【レビュー結果】・【受入条件】の見出しは、行の頭（# の見出しや空白は可）にあるものだけを数える
# （.claude/hooks/check-merge-ready.sh と同じ読み方）
review_re='(?:^|\n)[ \t#]*【レビュー結果】[ \t]*([^：:\n]+?)[ \t]*[：:][ \t]*(承認|要修正)'

# 1件を計算して、表の行を出す
compute_row() {
  local n=$1 issue prs pr_nums timeline started merged closed_reason title kind risk
  issue="$(gh issue view "$n" --json number,title,url,labels,state,stateReason,closedAt,createdAt,body,comments)" \
    || die "チケット #${n} を読めません。"
  jq -e '.url | test("/issues/[0-9]+$")' <<<"$issue" >/dev/null || die "#${n} はチケットではありません（PRの番号は、そのPRが閉じるか参照するチケットの番号に直す）。"
  # この関数の jq は、失敗したら必ず die する（set -e がないので、続けると欄が空の行が書かれる。#1291）。
  # 大きくなりうる JSON（PRの本文など）は、引数（--argjson）でなく標準入力で渡す（1つの引数は128KBまで）
  local err="#${n} の記録を組み立てられません（jq の失敗）。"
  title="$(jq -r '.title' <<<"$issue")" || die "$err"
  kind="$(jq -r '[.labels[].name | select(startswith("type:")) | sub("^type:";"")] | join("・")' <<<"$issue")" || die "$err"
  risk="$(jq -r '[.labels[].name | select(startswith("risk:")) | sub("^risk:";"")] | join("・")' <<<"$issue")" || die "$err"

  # このチケットのPRの候補：本文に Closes・Fixes・Resolves・Refs #N があるか、取り込むとこのチケットを閉じるもの
  # （検索の上限に達したら、本当のPRが漏れているかもしれないので止める）
  prs="$(gh pr list --state all --search "$n in:body" --limit 200 \
      --json number,title,body,mergedAt,state,createdAt,closingIssuesReferences)" || die "#${n} のPRを読めません。"
  (( $(jq 'length' <<<"$prs") < 200 )) || die "#${n} を本文に含むPRが200件以上あり、数えきれません。"
  prs="$(jq --argjson n "$n" '[.[] | select(
      ((.body // "") | test("(?i)(close[sd]?|fix(e[sd])?|resolve[sd]?|refs?)[ \t]*:?[ \t]*#" + ($n|tostring) + "(?![0-9])"))
      or ([.closingIssuesReferences[]?.number] | index($n)))
    | .closes = (([.closingIssuesReferences[]?.number] | index($n)) != null
      or ((.body // "") | test("(?i)(close[sd]?|fix(e[sd])?|resolve[sd]?)[ \t]*:?[ \t]*#" + ($n|tostring) + "(?![0-9])")))]' <<<"$prs")" || die "$err"

  # チケットのPR：閉じるPRと、題に #N がある Refs のPR（このチケットの設計メモ・受入テストなど。PRの題には
  # チケットの番号を書く決まり）。題に #N がない Refs のPRは、別のチケットのPRが「関連」として並べたもの
  # （例：#243 の設計メモ #251 が Refs #244〜#247 と並べた）なので数えない
  prs="$(jq --argjson n "$n" '[.[] | select(.closes or ((.title // "") | test("#" + ($n|tostring) + "(?![0-9])")))]' <<<"$prs")" || die "$err"
  local pr_list
  pr_list="$(jq -r '.[].number' <<<"$prs")" || die "$err"
  pr_nums=()
  [[ -z "$pr_list" ]] || mapfile -t pr_nums <<<"$pr_list"

  # 着手：status:in-progress が最初に付いた時刻と、チケットのPRを作った最初の時刻の、早いほう
  # （設計メモや受入テストのPRを、ラベルを付ける前に出すことがあるため。例：#87）
  # GitHub に尋ねられなければ止める（0件として記録すると、誤った数字が正しい値のように残るため）
  timeline="$(gh api --paginate "repos/{owner}/{repo}/issues/$n/timeline")" || die "#${n} のラベルの履歴を読めません。"
  timeline="$(jq -s 'add // []' <<<"$timeline")" || die "#${n} のラベルの履歴を読めません。"
  started="$(jq -rn 'input as $prs | input | [(.[] | select(.event == "labeled" and .label.name == "status:in-progress") | .created_at),
      ($prs[].createdAt) | select(. != null) | fromdateiso8601] | min // empty' <<<"$prs $timeline")" || die "$err"
  # 取り込み：チケットを閉じるPRが取り込まれた最後の時刻（なければ、チケットを閉じた時刻）
  merged="$(jq -r '[.[] | select(.closes and .mergedAt != null) | .mergedAt] | sort | last // empty' <<<"$prs")" || die "$err"
  if [[ -z "$merged" ]]; then
    merged="$(jq -r 'if .state == "CLOSED" then .closedAt else empty end' <<<"$issue")" || die "$err"
  fi
  merged="$(epoch "$merged")"
  closed_reason="$(jq -r '.stateReason // ""' <<<"$issue")" || die "$err"

  local span="-"
  if [[ -n "$started" && -n "$merged" ]] && (( merged >= started )); then
    span="$(awk -v s=$(( merged - started )) 'BEGIN { printf "%.1f時間", s / 3600 }')"
  fi

  # レビュー往復：このチケットのPRに付いた「要修正」の数（役割ごとの往復の合計）
  local p comments rounds=0 by_role=() ngs te ng_times=()
  local -A first_ng_pr=()
  for p in "${pr_nums[@]}"; do
    comments="$(gh api --paginate "repos/{owner}/{repo}/issues/$p/comments")" || die "PR #${p} のコメントを読めません。"
    comments="$(jq -s 'add // []' <<<"$comments")" || die "PR #${p} のコメントを読めません。"
    ngs="$(jq -r --arg re "$review_re" '.[] | (.body // "") as $b | .created_at as $t
        | [$b | match($re; "g") | select(.captures[1].string == "要修正") | .captures[0].string] | .[] | "\($t)\t\(.)"' \
        <<<"$comments")" || die "$err"
    [[ -n "$ngs" ]] || continue
    while IFS=$'\t' read -r t role; do
      te="$(num "$(epoch "$t")")"
      rounds=$(( rounds + 1 ))
      by_role+=("$role")
      ng_times+=("$te")
      [[ -z "${first_ng_pr[$p]:-}" ]] || (( te < first_ng_pr[$p] )) && first_ng_pr[$p]="$te"
    done <<<"$ngs"
  done
  local rounds_cell="$rounds"
  if (( rounds > 0 )); then
    rounds_cell="${rounds}（$(printf '%s\n' "${by_role[@]}" | sort | uniq -c | awk '{printf "%s%s%s", (NR>1?"・":""), $2, $1}')）"
  fi

  # 担当：起動の記録の番号が、このチケットか、このチケットのPRのもの
  local nums=" $n ${pr_nums[*]} " id t st c s role is_redo agents=0 total=0 redo=0 roles=() any_unfinished=0 role_costs=""
  local -A first_role_start=()
  if [[ -d "$agents_dir" ]]; then
    # 起動の時刻の順に見る（同じ役割の「最初の起動」を決めるため）。started が数でない記録は 0 として扱う
    for id in $(for id in $(ls "$agents_dir" 2>/dev/null); do
                  [[ "$id" =~ $id_re ]] && printf '%s %s\n' "$(num "$(meta_get "$id" started)")" "$id"
                done | sort -n -k1,1 -k2,2 | awk '{ print $2 }'); do
      t="$(meta_get "$id" ticket)"
      [[ "$nums" == *" $t "* ]] || continue
      agents=$(( agents + 1 ))
      role="$(agent_role "$id")"
      roles+=("$role")
      s="$(num "$(meta_get "$id" started)")"
      st="$(agent_end "$id")"
      [[ "$st" == 未完 ]] && any_unfinished=1
      c="$(agent_cost "$id")"
      total="$(awk -v a="$total" -v b="$c" 'BEGIN { printf "%.4f", a + b }')"
      role_costs+="${role}"$'\t'"${c}"$'\n'
      # やり直し：うまく終わらなかった担当（失敗・時間切れ・止めた・未完のまま中断）と、「要修正」を受けて起動した担当。
      # - PRの番号で起動した担当（レビュー・動作確認・PRの修正）は、そのPRに付いた最初の「要修正」の後なら。
      # - チケットの番号で起動した担当（設計・受入テスト・実装・修正）は、同じ役割がこのチケットの番号で前に起動していて、
      #   その最初の起動から今回の起動までの間に「要修正」が付いたとき。役割ごとの最初の起動はやり直しにしない
      #   （設計メモや受入テストのPRの要修正の後に、実装を初めて起動するのは、決まった順番どおりの作業のため）。
      #   起動の時刻が分からない記録（started が数でない）は、時刻による判定をしない（並びの頭に来て、ほかの担当の判定を狂わせないため）。
      is_redo=0
      if [[ "$st" != 成功 ]]; then
        is_redo=1
      elif (( s == 0 )); then
        :
      elif [[ "$t" == "$n" ]]; then
        if [[ -n "${first_role_start[$role]:-}" ]]; then
          for te in "${ng_times[@]}"; do
            (( te >= first_role_start[$role] && te <= s )) && { is_redo=1; break; }
          done
        fi
      elif [[ -n "${first_ng_pr[$t]:-}" ]] && (( s >= first_ng_pr[$t] )); then
        is_redo=1
      fi
      [[ "$t" == "$n" && -z "${first_role_start[$role]:-}" ]] && (( s > 0 )) && first_role_start[$role]="$s"
      (( is_redo )) && redo="$(awk -v a="$redo" -v b="$c" 'BEGIN { printf "%.4f", a + b }')"
    done
  fi
  local agents_cell usage_cell redo_cell
  if (( agents == 0 )); then
    agents_cell="記録なし"; usage_cell="記録なし"; redo_cell="記録なし"
  else
    agents_cell="${agents}（$(printf '%s\n' "${roles[@]}" | sort | uniq -c | awk '{printf "%s%s%s", (NR>1?"・":""), $2, $1}')）"
    # 合計に、役割ごとの内訳を添える（#618）。合計は最初の「（」より前に置く（weekly はそこから読む）
    usage_cell="$(awk -v a="$total" 'BEGIN { printf "$%.2f", a }')（$(role_breakdown <<<"$role_costs")）"
    (( any_unfinished )) && usage_cell="${usage_cell}（動作中あり）"
    redo_cell="$(awk -v a="$redo" 'BEGIN { printf "$%.2f", a }')"
  fi

  # 受入条件：PMがチケットに書いた最後の【受入条件】のコメント
  local accept checked bugs
  accept="$(jq -r '[.comments[] | (.body // "") | capture("(?:^|\n)[ \t#]*【受入条件】[ \t]*(?<v>[^\n]*)") | .v] | last // empty' <<<"$issue")" || die "$err"
  if [[ -z "$accept" ]]; then
    if [[ "$closed_reason" == NOT_PLANNED ]]; then accept="取り込まずに閉じた"
    else
      checked="$(jq -r '(.body // "") | (test("- \\[[xX]\\]") and (test("- \\[ \\]") | not))' <<<"$issue")" || die "$err"
      if [[ "$checked" == true ]]; then accept="全部満たした（チェック欄）"; else accept="記録なし"; fi
    fi
  fi
  # printf の引数の中で呼ぶと、失敗しても行が出るので、先に変数に入れる
  bugs="$(bug_cell "$n")" || die "$err"

  printf '| #%s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s |\n' \
    "$n" "$(cell "$title")" "$(cell "${kind:--}・${risk:--}")" "$(jst "$started" || true)" "$(jst "$merged" || true)" \
    "$span" "$agents_cell" "$usage_cell" "$redo_cell" "$rounds_cell" "$(cell "${accept:0:80}")" "$bugs"
}

# 取り込み後の不具合：本文に「取り込み後の不具合：#N」と書いたチケット（docs/process/ticket-metrics.md）
bugs_json=""
load_bugs() {
  [[ -n "$bugs_json" ]] && return 0
  bugs_json="$(gh issue list --state all --limit 1000 --json number,body)" || die "不具合のチケットを読めません。"
  bugs_json="$(jq '[.[] | {number, refs: [(.body // "") | match("(?:^|\n)[ \t\\-*]*取り込み後の不具合[ \t]*[：:]([^\n]*)"; "g")
      | .captures[0].string | match("#([0-9]+)"; "g") | .captures[0].string | tonumber]} | select(.refs | length > 0)]' <<<"$bugs_json")" \
    || die "不具合のチケットを読めません。"
}
bug_cell() {
  load_bugs
  jq -r --argjson n "$1" '[.[] | select(.refs | index($n)) | "#\(.number)"] | if length == 0 then "0" else "\(length)（\(join("・"))）" end' <<<"$bugs_json"
}

ensure_file() {
  [[ -f "$metrics_file" ]] && grep -qxF -- "$header" "$metrics_file" && return 0
  [[ -f "$metrics_file" ]] && die "${metrics_file} に表の見出しがありません（決まった形で始まっているかを確かめてください）。"
  die "${metrics_file} がありません。"
}

# 同じチケットの行があれば置き換え、なければ末尾に足す
upsert() {
  local n=$1 line=$2 tmp
  tmp="$(mktemp)"
  if grep -q "^| #${n} |" "$metrics_file"; then
    key="| #${n} |" line="$line" awk 'index($0, ENVIRON["key"]) == 1 { print ENVIRON["line"]; next } { print }' "$metrics_file" >"$tmp"
  else
    cat "$metrics_file" >"$tmp"; printf '%s\n' "$line" >>"$tmp"
  fi
  cat "$tmp" >"$metrics_file"; rm -f "$tmp"
}

cmd_record() {
  local n line
  [[ $# -gt 0 ]] || { echo "チケット番号を指定してください。" >&2; exit 2; }
  for n in "$@"; do [[ "$n" =~ ^[0-9]+$ ]] || { echo "番号が正しくありません：$n" >&2; exit 2; }; done
  ensure_file
  load_bugs   # 行の計算はサブシェルで動くので、不具合のチケットは先に1回だけ読む
  for n in "$@"; do
    line="$(compute_row "$n")" || exit 1
    upsert "$n" "$line"
    echo "$line"
  done
}

cmd_update() {
  local tmp line n bugs
  ensure_file
  load_bugs
  tmp="$(mktemp)"
  while IFS= read -r line; do
    if [[ "$line" =~ ^\|\ \#([0-9]+)\ \| ]]; then
      n="${BASH_REMATCH[1]}"
      bugs="$(bug_cell "$n")" || { rm -f "$tmp"; die "#${n} の不具合を数え直せません。"; }
      line="$(sed 's/| [^|]* |$//' <<<"$line")| $bugs |"
    fi
    printf '%s\n' "$line"
  done <"$metrics_file" >"$tmp"
  cat "$tmp" >"$metrics_file"; rm -f "$tmp"
}

# 測った使用率の並び（時刻順）から、期間に使った分を足し上げる。下がったところは枠のリセットとみなし、リセット後の値を足す
# （2ポイント以内の下がりは、測り方の揺れとみなして足さない）
usage_consumed() { awk 'NR == 1 { prev = $1; next } { d = $1 - prev; if (d >= 0) sum += d; else if (d < -2) sum += $1; prev = $1 } END { printf "%.0f", sum }'; }

cmd_weekly() {
  local since="" until=""
  while (( $# > 0 )); do
    case "$1" in
      --since) since="${2:-}"; shift 2 ;;
      --until) until="${2:-}"; shift 2 ;;
      *) echo "知らない指定です：$1" >&2; exit 2 ;;
    esac
  done
  [[ -n "$until" ]] || until="$(TZ=Asia/Tokyo date +%Y-%m-%d)"
  [[ -n "$since" ]] || since="$(TZ=Asia/Tokyo date -d "$until -6 days" +%Y-%m-%d)"
  [[ "$since" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ && "$until" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] \
    || { echo "日付は YYYY-MM-DD で書いてください。" >&2; exit 2; }
  cmd_update

  # PMの周（run-costs.md）：期間に始めた周の、使用量と、測った使用率
  local rows pm_cost pm_n w5 w7 max5 last7 consumed5 consumed7
  rows="$(awk -F'|' -v s="$since" -v u="$until" '
      $2 ~ /^ [0-9]{4}-[0-9]{2}-[0-9]{2} / { d = substr($2, 2, 10); if (d >= s && d <= u) print }' "$run_costs" 2>/dev/null)"
  pm_n="$(grep -c . <<<"$rows")"; [[ -n "$rows" ]] || pm_n=0
  pm_cost="$(awk -F'|' '{ gsub(/ /, "", $5); s += $5 } END { printf "%.2f", s }' <<<"$rows")"
  # 「13%→18%」の並びを、時刻順の値の列にする（記録なしは飛ばす）
  w5="$(awk -F'|' '{ print $8 }' <<<"$rows" | grep -oE '[0-9]+(\.[0-9]+)?%' | tr -d '%')"
  w7="$(awk -F'|' '{ print $9 }' <<<"$rows" | grep -oE '[0-9]+(\.[0-9]+)?%' | tr -d '%')"
  max5="$(sort -n <<<"$w5" | tail -n 1)"; last7="$(tail -n 1 <<<"$w7")"
  consumed5="$(usage_consumed <<<"$w5")"; consumed7="$(usage_consumed <<<"$w7")"

  # 担当（agents.sh の記録）：期間に起動した担当の使用量。役割ごとの表（#618）は、使用量の記録がある担当だけで
  # 数える（動作中や途中で止めた担当は使用量が出ておらず、入れると1回あたりを小さく見せるため）
  local id st_e d u ag_cost=0 ag_n=0 s_epoch u_epoch role_costs="" no_usage=0 role_table
  s_epoch="$(TZ=Asia/Tokyo date -d "$since 00:00" +%s)"; u_epoch="$(TZ=Asia/Tokyo date -d "$until 00:00 +1 day" +%s)"
  for id in $(ls "$agents_dir" 2>/dev/null); do
    [[ "$id" =~ $id_re ]] || continue
    st_e="$(meta_get "$id" started)"; [[ "$st_e" =~ ^[0-9]+$ ]] || continue
    (( st_e >= s_epoch && st_e < u_epoch )) || continue
    ag_n=$(( ag_n + 1 ))
    u="$(agent_usage "$id")"
    if [[ -z "$u" ]]; then no_usage=$(( no_usage + 1 )); continue; fi
    ag_cost="$(awk -v a="$ag_cost" -v b="$u" 'BEGIN { printf "%.4f", a + b }')"
    role_costs+="$(agent_role "$id")"$'\t'"${u}"$'\n'
  done
  # 役割<TAB>起動の回数<TAB>使用量の合計 の行を、使用量の多い順（同じ額は役割の名前の順）に
  role_table="$(awk -F'\t' 'NF == 2 { n[$1]++; s[$1] += $2 } END { for (r in n) printf "%s\t%d\t%.4f\n", r, n[r], s[r] }' \
      <<<"$role_costs" | LC_ALL=C sort -t $'\t' -k3,3nr -k1,1)"
  local all_cost per_pct=""
  all_cost="$(awk -v a="$pm_cost" -v b="$ag_cost" 'BEGIN { printf "%.2f", a + b }')"
  if [[ -n "$w7" ]] && awk -v c="$all_cost" 'BEGIN { exit !(c > 0) }'; then
    per_pct="$(awk -v p="$consumed7" -v c="$all_cost" 'BEGIN { printf "%.4f", p / c }')"
  fi

  echo "#### チケットごとの総量（${since}〜${until} に取り込んだ・閉じたもの）"
  echo
  echo "週間枠の欄は、ドル換算の使用量を、この期間の「週間枠の消費 ÷ 使用量の合計」で割り振った目安（使用枠はアカウント単位で、チケットごとには測れないため）。PMの周の分はチケットに割り振っていない。"
  echo
  echo "| チケット | 題 | 種類・リスク | 所要 | 起動した担当 | 週間枠（目安） | 使用量（ドル換算・うちやり直し） | レビュー往復 | 受入条件 | 取り込み後の不具合 |"
  echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |"
  local count=0 line
  while IFS= read -r line; do
    [[ "$line" =~ ^\|\ \#[0-9]+\ \| ]] || continue
    IFS='|' read -r _ c_n c_title c_kind _ c_merged c_span c_agents c_usage c_redo c_rounds c_accept c_bugs _ <<<"$line"
    local md; md="$(sed 's/^ //; s/ .*//' <<<"$c_merged")"
    [[ -n "$md" && ! "$md" < "$since" && ! "$md" > "$until" ]] || continue
    count=$(( count + 1 ))
    local pct="-" usd usage_txt
    c_usage="$(cell "$c_usage")"; c_redo="$(cell "$c_redo")"
    # 使用量の欄は「合計」「合計（動作中あり）」（#618 より前の行）か、「合計（役割ごとの内訳）」「合計（内訳）（動作中あり）」。
    # どちらの形でも、合計は最初の「（」より前にある。週次報告には合計と「動作中あり」だけを出し、内訳は記録の行に残す
    usd="$(grep -oE '[0-9]+(\.[0-9]+)?' <<<"${c_usage%%（*}" | head -n 1)"
    if [[ -n "$usd" && -n "$per_pct" ]]; then pct="$(awk -v u="$usd" -v r="$per_pct" 'BEGIN { printf "約%.1f%%", u * r }')"; fi
    if [[ -n "$usd" ]]; then
      usage_txt="${c_usage%%（*}"
      [[ "$c_usage" == *動作中あり* ]] && usage_txt="${usage_txt}（動作中あり）"
      usage_txt="${usage_txt}（うちやり直し ${c_redo}）"
    else
      usage_txt="$c_usage"
    fi
    printf '|%s|%s|%s|%s|%s| %s | %s |%s|%s|%s|\n' "$c_n" "$c_title" "$c_kind" "$c_span" "$c_agents" "$pct" \
      "$usage_txt" "$c_rounds" "$c_accept" "$c_bugs"
  done <"$metrics_file"
  (( count > 0 )) || echo "| なし | | | | | | | | | |"
  echo
  echo "#### 役割ごとの使用量（${since}〜${until} に起動した担当。ドル換算）"
  echo
  if [[ -n "$role_table" ]]; then
    echo "| 役割 | 起動の回数 | 使用量の合計 | 1回あたり |"
    echo "| --- | --- | --- | --- |"
    awk -F'\t' '{ printf "| %s | %d | $%.2f | $%.2f |\n", $1, $2, $3, $3 / $2; n += $2; s += $3 }
      END { printf "| 計 | %d | $%.2f | $%.2f |\n", n, s, s / n }' <<<"$role_table"
    echo
    echo "- 1回あたりは、合計 ÷ 起動の回数。チケットごとの役割の内訳は docs/status/ticket-metrics.md の「使用量（ドル換算）」の欄にある"
  else
    echo "使用量の記録がある担当はいない。"
  fi
  if (( no_usage > 0 )); then
    [[ -n "$role_table" ]] || echo
    echo "- 使用量の記録がない担当（動作中、途中で止めた、など）${no_usage}人は、この表に入れていない（下の補足の人数には入る）"
  fi
  echo
  echo "#### 使用枠の使用率（${since}〜${until}。docs/status/run-costs.md の測った値から）"
  echo
  if [[ -n "$w7" ]]; then
    echo "- 週間枠：期間に使った分 約${consumed7}%（測った値の増分の合計。下がったところは枠のリセットとみなす）、最後に測った値 ${last7}%"
  else
    echo "- 週間枠：測った値なし"
  fi
  if [[ -n "$w5" ]]; then
    echo "- 5時間枠：期間に使った分 約${consumed5}%、測った値の最大 ${max5}%"
  else
    echo "- 5時間枠：測った値なし"
  fi
  echo "- 補足（ドル換算。サブスクリプションなので請求額ではない）：PMの周 \$${pm_cost}（${pm_n}周）、担当 \$$(awk -v a="$ag_cost" 'BEGIN { printf "%.2f", a }')（${ag_n}人）"
  [[ -n "$per_pct" ]] && echo "- 目安：使用量 \$1 あたり、週間枠の約$(awk -v r="$per_pct" 'BEGIN { printf "%.2f", r }')%"
  echo "- 使用枠はアカウント単位なので、オーナーが同じ時間に別の場所で使った分も含む。周と周の間に担当が使った分は、次の周の開始時の値に入る"
}

case "${1:-}" in
  row) [[ "${2:-}" =~ ^[0-9]+$ ]] || { echo "チケット番号を指定してください。" >&2; exit 2; }; load_bugs; compute_row "$2" ;;
  record) shift; cmd_record "$@" ;;
  update) cmd_update ;;
  weekly) shift; cmd_weekly "$@" ;;
  *) sed -n '2,25p' "$0" | sed 's/^# \{0,1\}//'; exit 2 ;;
esac
