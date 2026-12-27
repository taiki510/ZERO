# shellcheck shell=bash
# 担当（scripts/agents.sh。ADR-0025・ADR-0030）の記録を、同じ決め方で読むための関数（#311。docs/specs/agent-supervision.md の3.2）。
# scripts/agents.sh・scripts/pm-loop.sh・scripts/host/stall-watch.sh（監視役の scripts/host/audit-cycle.sh も
# stall-watch.sh を通して）が読み込む。作業コピーのスクリプトは動かさず、状態のフォルダのファイルだけを読む。
#
# 読み込む前に zero_agents_dir を決めておいてもよい（既定 ~/.local/state/zero/agents）。
# 担当の作業から取った文（コマンド・ファイル名など）は、agent_sanitize で無害化してから出す（制御文字と行の区切りに
# 見える文字を除き、秘密情報に見える形を伏せ、80文字で切る）。状態のフォルダのファイルは担当にも書けるので、
# ここで読んだものは手がかりで、境界ではない（ADR-0025・ADR-0030）。
#
# 主な関数
#   agent_state <ID>            実行中・成功・失敗・時間切れ・中断・止めた（…）・区切った（…）・失敗（区切りの依頼後）など。
#                               連続運転が使用量・運転の停止・緊急停止で区切らせた・止めたものは、区切った（使用量）・
#                               止めた（緊急停止）などと出す（#320）
#   agent_counts_as_stall <状態> 同じチケットの「2回目の止まり」に数える終わり方なら 0（設計メモの3.4「数える終わり方」）
#   agent_last_activity <ID>    最後に動いた時刻（stream.jsonl の更新時刻。今より先は今に丸める。なければ空）
#   agent_recent_tools <ID> <数> 最後の数手の道具（時刻<TAB>道具<TAB>要約<TAB>済み|実行中）
#   agent_last_push <ID> [push-only]  最後のプッシュの時刻（なければ 0）。取得（fetch）で追跡ブランチが進んだ時刻も含む。
#                               push-only なら、この機械からのプッシュの記録だけを見る
#   agent_last_output <ID>      頼んだ成果（meta の deliver）が出た最後の時刻（なければ空）
#   agent_usage <ID>            ここまでの使用量（入力<TAB>出力。トークン数。読めなければ空）
#   agent_wrapup_active <ID>    区切りを頼み済みで、その期限が過ぎていなければ 0
#   agent_supervisable <ID>     見張りがこの担当の出来事を作れる（stream.jsonl があり jq がある）なら 0
#   agent_proc_ids <ID> <作業コピー>  この機械で動く、その担当のプロセスの番号（#807。下の説明）
#   agent_end_hook_since <ID> <作業コピー>  終わりのフック（require-verify.sh）が動いていれば、その始まりの時刻

zero_agents_dir="${zero_agents_dir:-$HOME/.local/state/zero/agents}"
agent_id_re='^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$'

as_meta() { sed -n "s/^$2=//p" "$zero_agents_dir/$1/meta" 2>/dev/null | tail -n 1; }
as_num() { if [[ "${1:-}" =~ ^[0-9]+$ ]]; then echo "$1"; else echo 0; fi; }
as_hm() { TZ=Asia/Tokyo date -d "@$1" '+%H:%M'; }
as_now_jst() { TZ=Asia/Tokyo date -d "@$1" '+%m-%d %H:%M'; }

agent_ids() {
  local d
  for d in "$zero_agents_dir"/*/; do
    d="${d%/}"; d="${d##*/}"
    [[ "$d" =~ $agent_id_re ]] && echo "$d"
  done
}

# 連続運転が区切らせた理由（wrapup の by=。#320）を、状態に添える言葉にする。PMの wrapup・上限は空
agent_stage_cause() {
  case "$1" in
    usage) echo "使用量" ;;
    stop) echo "運転の停止" ;;
    audit) echo "緊急停止" ;;
    runtime) echo "実行先の休止" ;;
  esac
}

# 担当の状態：実行中・成功・失敗・時間切れ・中断（終わりの記録がないまま、プロセスがない）。止めたものは止めた理由を、
# 区切りを頼んだ後に終わったものは、誰が区切ったか（PMの wrapup か、時間の上限か、連続運転の段階か）を分けて出す
agent_state() {
  local d="$zero_agents_dir/$1" rc pid reason by cause
  if [[ -f "$d/exit" ]]; then
    rc="$(cat "$d/exit")"
    by="$(sed -n 's/^by=//p' "$d/wrapup" 2>/dev/null | tail -n 1)"
    cause="$(agent_stage_cause "$by")"
    if [[ -e "$d/stopped" ]]; then
      reason="$(cat "$d/stopped_reason" 2>/dev/null)"
      case "$reason" in
        usage-stop) echo "止めた（使用量）" ;;
        audit-stop) echo "止めた（緊急停止）" ;;
        # 連続運転の段階で区切らせた後の猶予切れは、その段階の理由で出す（担当の止まりではないため）
        wrapup-timeout) if [[ -n "$cause" ]]; then echo "止めた（${cause}）"; else echo "止めた（区切りの猶予切れ）"; fi ;;
        limit-timeout) echo "止めた（上限の猶予切れ）" ;;
        *) echo "止めた" ;;
      esac
      return
    fi
    # 区切りを頼んだ後に終わった担当：正しく終わった（終了コード0で is_error でない）ときだけ「区切った」。
    # 失敗で終わったものを区切りと取り違えないよう分ける（プッシュされていない書きかけを見落とさないため。#328）
    if [[ -f "$d/wrapup" && "$rc" != 124 && "$rc" != 137 ]]; then
      if [[ "$rc" == 0 ]] && ! jq -e '.is_error == true' "$d/out.json" >/dev/null 2>&1; then
        if [[ "$by" == limit ]]; then echo "区切った（上限）"
        elif [[ -n "$cause" ]]; then echo "区切った（${cause}）"
        else echo "区切った"; fi
      elif [[ "$by" == limit ]]; then echo "失敗（上限の区切りの後）"
      else echo "失敗（区切りの依頼後）"; fi
      return
    fi
    case "$rc" in
      0) if jq -e '.is_error == true' "$d/out.json" >/dev/null 2>&1; then echo "失敗"; else echo "成功"; fi ;;
      124|137) echo "時間切れ" ;;
      *) echo "失敗" ;;
    esac
    return
  fi
  pid="$(cat "$d/pid" 2>/dev/null)"
  if [[ "$pid" =~ ^[0-9]+$ ]] && kill -0 "$pid" 2>/dev/null \
      && tr '\0' ' ' <"/proc/$pid/cmdline" 2>/dev/null | grep -q "agents.sh _run $1"; then
    echo "実行中"
  elif [[ ! -f "$d/pid" ]] && (( $(date +%s) - $(as_num "$(as_meta "$1" started)") < 60 )); then
    # 起動した直後（pid を書く前）
    echo "実行中"
  else
    echo "中断"
  fi
}

# 同じ役割・同じチケットの「2回目の止まり」に数える終わり方（設計メモの3.4）。PMの wrapup で区切った・成功・
# 失敗（is_error を含む）は数えない（PMが判断して区切った、担当が自分で終えた）。上限で区切られたものは数える。
# 連続運転が使用量・運転の停止・緊急停止・実行先の休止で区切らせた・止めたものは数えない（#320）
agent_counts_as_stall() {
  case "$1" in
    止めた（使用量）|止めた（運転の停止）|止めた（緊急停止）|止めた（実行先の休止）) return 1 ;;
    中断|時間切れ|止めた|止めた（*|区切った（上限）|失敗（上限の区切りの後）) return 0 ;;
    *) return 1 ;;
  esac
}

agent_running_ids() {
  local id
  while read -r id; do
    [[ -n "$id" && "$(agent_state "$id")" == "実行中" ]] && echo "$id"
  done < <(agent_ids)
}

agent_supervisable() {
  command -v jq >/dev/null 2>&1 && [[ -f "$zero_agents_dir/$1/stream.jsonl" ]]
}

# 担当のプロセス（#807）：agent_proc_ids <ID> <作業コピー>
# この機械で動く、呼び出した利用者のプロセスのうち、次のどちらかに当たるものの番号を1行ずつ出す。
#   1. 環境に ZERO_AGENT_ID=<ID> を持つ（項目の完全一致。scripts/agents.sh が担当の claude に渡し、担当の Bash とフックは
#      SSH の先の作業 VM でも claude-transport.py が同じ値を渡す。子は環境を引き継ぐ）
#   2. 今いるフォルダが、作業コピーそのものか、その下（「/」で区切って比べる。w-<ID>-123 は w-<ID> の下ではない）
# 作業コピーは呼び出し元が ID から決めて渡す（担当の記録の meta の worktree= は担当にも書けるので使わない）。
# 呼び出したプロセスとその親（scripts/agents.sh の _run など）は除く。ほかの利用者のプロセスは見ない（止められもしない）
agent_proc_ids() {
  local id=${1:-} wt=${2:-} wtp p d cwd e found
  local -A skip=()
  [[ "$id" =~ $agent_id_re && "$wt" == /?* ]] || return 0
  wt="${wt%/}"
  # 実体のパス（pwd -P）は、作業コピーがシンボリックリンクでなく、実体の名前も w-<ID> のときだけ使う（#813 セキュリティの
  # レビュー）。作業コピーは担当にも書けるので、担当が w-<ID> をほかの場所（本体の作業コピーや /）へのリンクに置き換えると、
  # 比べる先がリンクの先になり、ほかの担当・PMの周のプロセスまで止める範囲に入るため。使わないときは、そのまま書いた
  # パスでの比べと環境の印だけで見分ける（readlink の cwd は実体のパスなので、リンクの先にいるものは書いたパスに当たらない）
  [[ "${wt##*/}" == "w-$id" ]] || wt=""
  wtp=""
  if [[ -n "$wt" && ! -L "$wt" ]]; then
    wtp="$(cd "$wt" 2>/dev/null && pwd -P)"
    [[ "${wtp##*/}" == "w-$id" ]] || wtp=""
  fi
  p=$BASHPID
  while [[ "$p" =~ ^[0-9]+$ ]] && (( p > 1 )) && [[ -z "${skip[$p]:-}" ]]; do
    skip[$p]=1
    p="$(sed -n 's/^PPid:[[:space:]]*//p' "/proc/$p/status" 2>/dev/null)"
  done
  for d in /proc/[0-9]*; do
    p=${d#/proc/}
    [[ -z "${skip[$p]:-}" && -O "$d" ]] || continue
    found=0
    cwd="$(readlink "$d/cwd" 2>/dev/null)"
    cwd="${cwd% (deleted)}"
    if [[ -n "$cwd" ]] && { [[ "$cwd" == "$wt" || "$cwd" == "$wt"/* ]] \
        || [[ -n "$wtp" && ( "$cwd" == "$wtp" || "$cwd" == "$wtp"/* ) ]]; }; then
      found=1
    else
      while IFS= read -r -d '' e; do
        [[ "$e" == "ZERO_AGENT_ID=$id" ]] && { found=1; break; }
      done 2>/dev/null <"$d/environ"
    fi
    (( found )) && echo "$p"
  done
  return 0
}

# 終わりのフックの最中か（#807）：agent_end_hook_since <ID> <作業コピー>
# その担当のプロセス（agent_proc_ids）のうち、bash で .claude/hooks/require-verify.sh を動かしているもの（agent-role.sh が
# exec で渡すので、コマンドの形は「bash <パス>/.claude/hooks/require-verify.sh」）の、いちばん早い始まりの時刻（UNIX 時刻）を
# 出す。なければ何も出さない。担当が同じ形のプロセスを自分で起こせば「検査中」に見えるので、手がかりで、境界ではない
# （見せかけても、時間の上限はそのまま働く）
agent_end_hook_since() {
  local p a0 el earliest="" now
  local -a argv
  now=$(date +%s)
  while read -r p; do
    [[ -n "$p" ]] || continue
    mapfile -d '' -t argv 2>/dev/null <"/proc/$p/cmdline" || continue
    (( ${#argv[@]} >= 2 )) || continue
    a0="${argv[0]##*/}"
    [[ "$a0" == bash && "${argv[1]}" == */.claude/hooks/require-verify.sh ]] || continue
    el="$(ps -o etimes= -p "$p" 2>/dev/null | tr -d ' ')"
    [[ "$el" =~ ^[0-9]+$ ]] || continue
    if [[ -z "$earliest" ]] || (( now - el < earliest )); then earliest=$(( now - el )); fi
  done < <(agent_proc_ids "$@")
  [[ -n "$earliest" ]] && echo "$earliest"
  return 0
}

agent_last_activity() {
  local f="$zero_agents_dir/$1/stream.jsonl" m now
  [[ -f "$f" ]] || return 0
  m="$(stat -c %Y "$f" 2>/dev/null)" || return 0
  now=$(date +%s)
  (( m > now )) && m=$now
  echo "$m"
}

# 区切りを頼み済みで、期限が読めて、まだ過ぎていない（期限が読めない・過ぎたものは「頼み済み」として扱わない。
# 担当が wrapup のファイルを置いて見張りを外すのを防ぐため。設計メモの3.3）
# 期限が遠すぎるもの（担当が自分で置いたものなど）は頼み済みとみなさない（#339 R1）。PMの wrapup の猶予は1時間まで、
# 上限の区切りの期限は「起動＋上限＋猶予」なので、期限が「今から1時間（＋時計のずれ1分）」と「起動＋上限＋猶予」の
# どちらかの内にあるものだけを数える
agent_wrapup_active() {
  local f="$zero_agents_dir/$1/wrapup" dl now started lim
  [[ -f "$f" ]] || return 1
  dl="$(sed -n 's/^deadline=//p' "$f" 2>/dev/null | tail -n 1)"
  [[ "$dl" =~ ^[0-9]+$ ]] || return 1
  now="$(date +%s)"
  (( now < dl )) || return 1
  (( dl <= now + 3660 )) && return 0
  started="$(as_num "$(as_meta "$1" started)")"; lim="$(as_num "$(as_meta "$1" limit_sec)")"
  (( started > 0 && lim > 0 && dl <= started + lim + $(as_num "$(as_meta "$1" limit_grace_sec)") ))
}

# 担当の作業から取った文の無害化に使う jq の関数（文字列を受けて文字列を返す）。
# 0. 長すぎる文は、初めの2000文字で切り、切り口の語（秘密情報の切れ端かもしれない）を落とす。無害化の正規表現が
#    とても長い行で失敗し（jq の retry-limit）、その後の手が表示から消えるのを防ぐ。切ったら「…」を付ける。失敗しても「（要約を出せません）」に
#    する（#339 のセキュリティレビューの推奨1。#320 で直した）
# 1. 制御文字と行の区切りに見える文字（Cc・Cf・Zl・Zp）を除く
# 2. 秘密情報に見える形を伏せる（伏せる語を並べるのではなく形で。lessons）：Bearer・Basic・token の後ろの語、
#    名前に TOKEN・SECRET・PASSWORD・PASSWD・KEY・AUTH・CREDENTIAL・COOKIE を含む「名前=値」「名前: 値」の値と、
#    同じ語を名前に含む「--名前 値」の値、「-u 利用者:パスワード」、URL の利用者情報、記号（_・- を除く）で区切った語の
#    うち英数字が20文字以上続くもの（#339 の推奨2の形もここで拾う）
# 3. 80文字で切る（伏せた後に切る）
agent_jq_sanitize='def sanitize_core:
  tostring
  | (if length > 2000 then (.[0:2000] | sub("[^\\s]*$"; "")) + "…" else . end)
  | gsub("[\\p{Cc}\\p{Cf}\\p{Zl}\\p{Zp}]"; "")
  | gsub("(?i)(?<k>\\b(bearer|basic|token))\\s+[^\\s\"'"'"']+"; "\(.k) ***")
  | gsub("(?i)(?<k>[A-Za-z0-9_.-]*(token|secret|password|passwd|key|auth|credential|cookie)[A-Za-z0-9_.-]*[\"'"'"']?\\s*[=:]\\s*)(\"[^\"]*\"?|'"'"'[^'"'"']*'"'"'?|[^\\s;&|]+)"; "\(.k)***")
  | gsub("(?i)(?<k>(^|\\s)--?[A-Za-z0-9_-]*(token|secret|password|passwd|key|auth|credential|cookie)[A-Za-z0-9_-]*\\s+)[^\\s-][^\\s]*"; "\(.k)***")
  | gsub("(?<k>(^|\\s)-u\\s*)[^\\s:]+:[^\\s]+"; "\(.k)***")
  | gsub("(?<k>[A-Za-z][A-Za-z0-9+.-]*://)[^/\\s@]+@"; "\(.k)***@")
  | gsub("[A-Za-z0-9_-]*[A-Za-z0-9]{20,}[A-Za-z0-9_-]*"; "***")
  | .[0:80];
def sanitize: try sanitize_core catch "（要約を出せません）";'

# 文字列（引数）を無害化して出す
agent_sanitize() {
  jq -rn --arg s "$1" "$agent_jq_sanitize"' $s | sanitize'
}

# 最後の数手の道具：時刻（秒。なければ空）<TAB>道具の名前<TAB>要約<TAB>済み|実行中。古い順（stream.jsonl に出た順。
# 同じ呼び出しが繰り返し出たら初めの1回）。stream.jsonl の末尾（最後の400行）だけを読む
agent_recent_tools() {
  local id=$1 n=${2:-5} f="$zero_agents_dir/$1/stream.jsonl" wt
  [[ -f "$f" ]] && command -v jq >/dev/null 2>&1 || return 0
  wt="$(as_meta "$id" worktree)"
  tail -n 400 "$f" | jq -rRn --arg wt "${wt%/}/" --argjson n "$n" "$agent_jq_sanitize"'
    def ts: (.timestamp // null) | if type == "number" then floor
      elif type == "string" then (try (sub("\\.[0-9]+"; "") | sub("\\+00:00$"; "Z") | fromdateiso8601) catch null)
      else null end;
    def short($wt): tostring | if startswith($wt) then .[($wt | length):] else . end;
    [inputs | fromjson? | select(type == "object")] as $lines
    | ([$lines[] | select(.type == "user") | .message.content[]? | objects | select(.type == "tool_result") | .tool_use_id]) as $done
    | [$lines[] | select(.type == "assistant") | ts as $t | .message.content[]? | objects | select(.type == "tool_use")
        | {t: $t, id: .id, name: (.name // "?"), input: (.input // {})}]
    | reduce .[] as $u ([]; if any(.[]; .id == $u.id) then . else . + [$u] end) | .[-$n:][]
    | (.input | if type == "object" then . else {} end) as $in
    | (if .name == "Bash" then ($in.command // "" | tostring | split("\n")[0])
       elif (.name == "Read" or .name == "Edit" or .name == "Write" or .name == "NotebookEdit") then ($in.file_path // $in.notebook_path // "" | short($wt))
       elif (.name == "Grep" or .name == "Glob") then ($in.pattern // "")
       elif (.name == "Agent" or .name == "Task") then ($in.description // "")
       elif .name == "WebFetch" then ($in.url // "" | tostring | capture("^[A-Za-z]+://(?<h>[^/:@]+)").h? // "")
       else "" end) as $s
    | [(.t // "" | tostring), (.name | sanitize | .[0:40]), ($s | sanitize),
       (if (.id as $i | $done | index($i)) then "済み" else "実行中" end)] | @tsv' 2>/dev/null
}

# 道具の1手を表示の形にする：「道具 実行中 12:02〜「要約」」か「道具 12:01「要約」」
agent_format_tool() {
  local t=$1 name=$2 summary=$3 status=$4 tm=""
  [[ "$t" =~ ^[0-9]+$ ]] && tm="$(as_hm "$t")"
  if [[ "$status" == 実行中 ]]; then
    printf '%s 実行中 %s〜「%s」' "$name" "$tm" "$summary"
  else
    printf '%s %s「%s」' "$name" "$tm" "$summary"
  fi
}

# 担当が最後にプッシュした時刻（なければ 0）。担当の作業コピーの HEAD（ブランチ、またはブランチなしのコミット）を
# ファイルから読み、origin の追跡ブランチの記録（git が push・fetch のたびに書く reflog）から時刻を拾う。
# 今より先の時刻は捨てる（担当が書き換えられるファイルなので、未来の時刻で見張りを止められないようにする）。
# 作業コピーの git のコマンドは動かさない。2つ目の引数が push-only なら、git push が書いた行（update by push）だけを見る
agent_last_push() {
  local wt gd common head branch logs best=0 ts f now only=${2:-}
  now=$(date +%s)
  wt="$(as_meta "$1" worktree)"
  [[ -n "$wt" && -f "$wt/.git" ]] || { echo 0; return; }
  gd="$(sed -n 's/^gitdir: //p' "$wt/.git" | head -n 1)"
  [[ -n "$gd" && -f "$gd/HEAD" && -f "$gd/commondir" ]] || { echo 0; return; }
  [[ "$gd" == /* ]] || gd="$wt/$gd"
  common="$(cd "$gd" 2>/dev/null && cd "$(head -n 1 commondir)" 2>/dev/null && pwd)" || { echo 0; return; }
  logs="$common/logs/refs/remotes/origin"
  [[ -d "$logs" ]] || { echo 0; return; }
  head="$(head -n 1 "$gd/HEAD")"
  if [[ "$head" =~ ^ref:\ refs/heads/(.+)$ ]]; then
    branch="${BASH_REMATCH[1]}"
    [[ "$branch" != *..* && -f "$logs/$branch" ]] || { echo 0; return; }
    ts="$(awk -F'\t' -v now="$now" -v only="$only" '{ n = split($1, a, " "); if ((only == "" || $2 ~ /^update by push/) && a[n-1] ~ /^[0-9]+$/ && a[n-1] + 0 <= now + 0) print a[n-1] }' "$logs/$branch" | sort -n | tail -n 1)"
    [[ "$ts" =~ ^[0-9]+$ ]] && best=$ts
  elif [[ "$head" =~ ^[0-9a-f]{40}$ ]]; then
    # ブランチなしで「git push origin HEAD:<ブランチ>」とした場合：今の HEAD を新しい値として記録した行を探す
    while IFS= read -r -d '' f; do
      ts="$(awk -F'\t' -v h="$head" -v now="$now" -v only="$only" '{ n = split($1, a, " "); if ((only == "" || $2 ~ /^update by push/) && a[2] == h && a[n-1] ~ /^[0-9]+$/ && a[n-1] + 0 <= now + 0) print a[n-1] }' "$f" | sort -n | tail -n 1)"
      [[ "$ts" =~ ^[0-9]+$ ]] && (( ts > best )) && best=$ts
    done < <(find "$logs" -type f -print0 2>/dev/null)
  fi
  echo "$best"
}

# 頼んだ成果（meta の deliver）が出た最後の時刻。none と、見つからないときは空。push は、成功した git push の結果と
# agent_last_push（push-only）の新しい方。ただし後者は、担当の開始（meta の started）より後のものだけを数える。既にあるPRの
# ブランチで直す担当では、前の担当のプッシュが同じ記録に残っているため（#1037）。stream-json では道具の呼び出し（assistant の tool_use）と結果（user の tool_result）が
# 別の行に出て、結果の行にはコマンドの文がないので、2段で読む（設計メモの3.2）：
#   1. gh pr・gh issue・git push を含む行に絞り、成果の種類に合う Bash の tool_use の id を集める
#   2. id ごとにその id を含む行を拾い、is_error でない tool_result の行の timestamp を成果の時刻にする
#      （timestamp がなければ、初めて見た時刻を担当の記録 output-seen に書いて代える。結果の行がないものは成果にしない）
agent_last_output() {
  local id=$1 d="$zero_agents_dir/$1" deliver re best=0 uid t seen now push
  deliver="$(as_meta "$id" deliver)"
  case "$deliver" in
    pr) re='gh pr create' ;;
    push) re='git push' ;;
    comment) re='gh (pr (comment|review|edit)|issue (comment|edit))' ;;
    *) return 0 ;;
  esac
  now=$(date +%s)
  if [[ -f "$d/stream.jsonl" ]] && command -v jq >/dev/null 2>&1; then
    while read -r uid; do
      [[ "$uid" =~ ^[A-Za-z0-9_-]+$ ]] || continue
      t="$(grep -F -- "$uid" "$d/stream.jsonl" | jq -rR --arg id "$uid" '
        fromjson? | select(type == "object" and .type == "user") | . as $l
        | .message.content[]? | objects | select(.type == "tool_result" and .tool_use_id == $id and .is_error != true)
        | ($l.timestamp // null) | if type == "number" then floor
          elif type == "string" then (try (sub("\\.[0-9]+"; "") | sub("\\+00:00$"; "Z") | fromdateiso8601) catch "seen")
          else "seen" end' 2>/dev/null | tail -n 1)"
      [[ -n "$t" ]] || continue
      if [[ "$t" == seen ]]; then
        seen="$(awk -F'\t' -v k="$uid" '$1 == k { print $2 }' "$d/output-seen" 2>/dev/null | tail -n 1)"
        if ! [[ "$seen" =~ ^[0-9]+$ ]]; then
          seen=$now
          printf '%s\t%s\n' "$uid" "$seen" >>"$d/output-seen" 2>/dev/null
        fi
        t=$seen
      fi
      [[ "$t" =~ ^[0-9]+$ ]] || continue
      (( t > now )) && t=$now
      (( t > best )) && best=$t
    done < <(grep -F -e 'gh pr' -e 'gh issue' -e 'git push' "$d/stream.jsonl" 2>/dev/null | jq -rR --arg re "$re" '
      fromjson? | select(type == "object" and .type == "assistant") | .message.content[]? | objects
      | select(.type == "tool_use" and .name == "Bash" and ((.input.command // "") | tostring | test($re))) | .id // empty' 2>/dev/null | sort -u)
  fi
  if [[ "$deliver" == push ]]; then
    push="$(agent_last_push "$id" push-only)"
    (( push > $(as_num "$(as_meta "$id" started)") && push > best )) && best=$push
  fi
  (( best > 0 )) && echo "$best"
  return 0
}

# ここまでの使用量（入力<TAB>出力。トークン数）。assistant の行の message.usage を message.id ごとに1回だけ数える
# （同じメッセージが内容のかたまりごとに繰り返し出るため。後の行の値を使う）。全体を読むので、list・show のときだけ使う
agent_usage() {
  local f="$zero_agents_dir/$1/stream.jsonl"
  [[ -f "$f" ]] && command -v jq >/dev/null 2>&1 || return 0
  jq -rRn 'reduce (inputs | fromjson? | select(type == "object" and .type == "assistant" and (.message.id // null) != null
              and (.message.usage | type) == "object")) as $l ({}; .[$l.message.id | tostring] = $l.message.usage)
    | [.[]] | [(map((.input_tokens // 0) + (.cache_read_input_tokens // 0) + (.cache_creation_input_tokens // 0)) | add // 0),
               (map(.output_tokens // 0) | add // 0)] | @tsv' "$f" 2>/dev/null
}

# トークン数を短く（3100000 → 3.1M、48000 → 48k）
agent_tokens_short() {
  local v=$1
  if (( v >= 1000000 )); then printf '%d.%dM' $(( v / 1000000 )) $(( v % 1000000 / 100000 ))
  elif (( v >= 1000 )); then printf '%dk' $(( v / 1000 ))
  else printf '%d' "$v"; fi
}

# 動いている担当の様子（2行。字下げつき）：最後の動き・最後のプッシュ・成果・使用量と、直近の道具（数）
agent_detail_lines() {
  local id=$1 n=${2:-3} now la push out deliver usage line1 tools=() t name s status
  now=$(date +%s)
  la="$(agent_last_activity "$id")"
  push="$(agent_last_push "$id")"
  deliver="$(as_meta "$id" deliver)"
  if ! agent_supervisable "$id"; then
    line1="様子は読めません（stream.jsonl がないか、jq がない）"
    (( push > 0 )) && line1+="  最後のプッシュ $(as_hm "$push")"
    printf '    %s\n' "$line1"
    return 0
  fi
  if [[ -n "$la" ]]; then line1="最後の動き $(as_hm "$la")（$(( (now - la) / 60 ))分前）"; else line1="最後の動き なし"; fi
  if (( push > 0 )); then line1+="  最後のプッシュ $(as_hm "$push")"; else line1+="  最後のプッシュ なし"; fi
  if [[ -n "$deliver" && "$deliver" != none ]]; then
    out="$(agent_last_output "$id")"
    if [[ -n "$out" ]]; then line1+="  成果（${deliver}）$(as_hm "$out")"; else line1+="  成果（${deliver}）なし"; fi
  fi
  usage="$(agent_usage "$id")"
  if [[ "$usage" =~ ^([0-9]+)$'\t'([0-9]+)$ ]]; then
    line1+="  使用量 入力$(agent_tokens_short "${BASH_REMATCH[1]}")・出力$(agent_tokens_short "${BASH_REMATCH[2]}") トークン"
  fi
  printf '    %s\n' "$line1"
  while IFS=$'\t' read -r t name s status; do
    [[ -n "$name" ]] || continue
    tools=("$(agent_format_tool "$t" "$name" "$s" "$status")" "${tools[@]}")
  done < <(agent_recent_tools "$id" "$n")
  if (( ${#tools[@]} > 0 && n > 3 )); then
    # 手の数が多いとき（show）は、1手1行で新しい順に出す
    printf '    直近の動き（新しい順）：\n'
    printf '      %s\n' "${tools[@]}"
  elif (( ${#tools[@]} > 0 )); then
    printf '    直近：%s\n' "$(IFS=$'\x1f'; s="${tools[*]}"; echo "${s//$'\x1f'/／}")"
  else
    printf '    直近：（道具の呼び出しはまだありません）\n'
  fi
}
