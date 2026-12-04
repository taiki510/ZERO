#!/usr/bin/env bash
# 担当（.claude/agents/ の役割）を、PMのセッションから切り離した別のプロセスとして動かす（ADR-0025）。
# PMの周が終わっても担当は止まらず、PMは次の周で状態と最終報告を読む。
#
# 使い方：
#   scripts/agents.sh start <役割> <番号> <指示のファイル> [--model opus|sonnet|haiku] [--worktree <パス>]
#       担当を起動して、担当のIDを出す。<番号> は、担当が受け持つチケットかPRの番号（記録と、同じ担当の重複の
#       確かめに使う）。<指示のファイル> を - にすると、指示を標準入力から読む（ヒアドキュメントで渡せる）。
#       作業コピーは、origin の main から新しく作る（.claude/worktrees/w-<ID>）。
#       --worktree で、残っている作業コピー（.claude/worktrees/ の下）の続きから起動する。
#       使用量が上限に近い（scripts/usage-check.sh が「続行」以外）、動いている担当が上限の数に達している、
#       同じ役割・同じチケットの担当が動いている、のどれかなら起動しない。
#   scripts/agents.sh list [--all]
#       動いている担当と、終わってまだ読んだ印（ack）のない担当を1行ずつ出す。--all は7日以内のすべて。
#   scripts/agents.sh show <ID>
#       担当の状態と最終報告を出す。失敗していれば、エラー出力の末尾も出す。
#   scripts/agents.sh ack <ID>...
#       最終報告を読んで記録した印を付ける（list に出なくなる）。
#   scripts/agents.sh stop <ID>
#       動いている担当を止める。
#
# 終了コード（start）：0 起動した、2 引数の誤り、3 使用量が上限に近い・測れない、5 数の上限、6 同じ担当が動いている、1 そのほか
#
# 環境変数（~/.config/zero/pm.env に書いてもよい）：
#   ZERO_AGENTS_MAX         同時に動かす担当の数の上限（レビュー担当を含む。既定 8。開発担当の数はPMが運転設定に従って決める）
#   ZERO_AGENT_TIMEOUT      担当1人の時間の上限（timeout コマンドの書き方。既定 4h）
#   ZERO_AGENT_BUDGET_USD   担当1人の使用量の上限（APIの定価での換算。既定 30）
#
# 担当の記録は ~/.local/state/zero/agents/<ID>/ に置く（meta・prompt.txt・out.json・err.log・exit・acked）。
set -uo pipefail
script_dir="$(cd "$(dirname "$0")" && pwd)"
# 担当の作業コピーからこのスクリプトを呼んでも、作業コピーは本体（~/ZERO）の .claude/worktrees/ の下に作る
common="$(git -C "$script_dir" rev-parse --path-format=absolute --git-common-dir 2>/dev/null)" || {
  echo "git のリポジトリの中から呼んでください。" >&2; exit 1; }
repo="$(dirname "$common")"
state_dir="$HOME/.local/state/zero"
agents_dir="$state_dir/agents"
worktrees_dir="$repo/.claude/worktrees"
mkdir -p "$agents_dir"
# shellcheck source=scripts/host/load-env.sh
. "$repo/scripts/host/load-env.sh"
# shellcheck source=scripts/host/git-guard.sh
. "$repo/scripts/host/git-guard.sh"

max_agents="${ZERO_AGENTS_MAX:-8}"
agent_timeout="${ZERO_AGENT_TIMEOUT:-4h}"
agent_budget="${ZERO_AGENT_BUDGET_USD:-30}"
id_re='^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$'

now_jst() { TZ=Asia/Tokyo date -d "@$1" '+%m-%d %H:%M'; }
meta_get() { sed -n "s/^$2=//p" "$agents_dir/$1/meta" 2>/dev/null | tail -n 1; }
num() { if [[ "${1:-}" =~ ^[0-9]+$ ]]; then echo "$1"; else echo 0; fi; }

# 担当の状態：実行中・成功・失敗・時間切れ・中断（終わりの記録がないまま、プロセスがない）
agent_state() {
  local d="$agents_dir/$1" rc pid
  if [[ -f "$d/exit" ]]; then
    rc="$(cat "$d/exit")"
    if [[ -e "$d/stopped" ]]; then echo "止めた"; return; fi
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
  elif [[ ! -f "$d/pid" ]] && (( $(date +%s) - $(num "$(meta_get "$1" started)") < 60 )); then
    # 起動した直後（pid を書く前）
    echo "実行中"
  else
    # 終わりの記録がないまま、プロセスがない（仮想マシンの起動し直し、サービスの停止など）
    echo "中断"
  fi
}

all_ids() {
  local d
  for d in "$agents_dir"/*/; do
    d="${d%/}"; d="${d##*/}"
    [[ "$d" =~ $id_re ]] && echo "$d"
  done
}

running_ids() {
  local id
  while read -r id; do
    [[ -n "$id" && "$(agent_state "$id")" == "実行中" ]] && echo "$id"
  done < <(all_ids)
}

summary_line() {
  local id=$1 st started finished cost mins mark=""
  st="$(agent_state "$id")"
  started="$(num "$(meta_get "$id" started)")"
  finished="$(meta_get "$id" finished)"
  [[ "$finished" =~ ^[0-9]+$ ]] || finished="$(date +%s)"
  mins=$(( (finished - started) / 60 ))
  cost="$(jq -r 'if .total_cost_usd == null then "-" else ((.total_cost_usd * 100 | round) / 100 | tostring) end' \
    "$agents_dir/$id/out.json" 2>/dev/null)"
  [[ "$st" != "実行中" && ! -e "$agents_dir/$id/acked" ]] && mark="  未読"
  printf '%s  %s  #%s  %s  開始 %s  %s分  $%s%s\n' "$id" "$(meta_get "$id" role)" "$(meta_get "$id" ticket)" \
    "$st" "$(now_jst "$started")" "$mins" "${cost:--}" "$mark"
}

cmd_list() {
  local all=0 id st cutoff
  [[ "${1:-}" == "--all" ]] && all=1
  cutoff=$(( $(date +%s) - 7 * 86400 ))
  while read -r id; do
    [[ -n "$id" ]] || continue
    st="$(agent_state "$id")"
    if (( all )); then
      (( $(num "$(meta_get "$id" started)") >= cutoff )) || continue
    elif [[ "$st" != "実行中" && -e "$agents_dir/$id/acked" ]]; then
      continue
    fi
    summary_line "$id"
  done < <(all_ids)
}

check_id() {
  [[ "${1:-}" =~ $id_re && -d "$agents_dir/$1" ]] || { echo "担当のIDが正しくありません：${1:-（なし）}" >&2; exit 2; }
}

cmd_show() {
  local id=$1 d st
  check_id "$id"
  d="$agents_dir/$id"
  st="$(agent_state "$id")"
  summary_line "$id"
  echo "作業コピー：$(meta_get "$id" worktree)$( [[ -d "$(meta_get "$id" worktree)" ]] || echo "（片付け済み）")"
  echo "モデル：$(jq -r '(.modelUsage // {}) | keys | join("、")' "$d/out.json" 2>/dev/null)"
  if [[ "$st" == "実行中" ]]; then
    return 0
  fi
  echo "---- 最終報告 ----"
  jq -r '.result // "（最終報告がありません）"' "$d/out.json" 2>/dev/null || echo "（結果を読めません）"
  if [[ "$st" != "成功" ]]; then
    echo "---- エラー出力（末尾） ----"
    tail -n 20 "$d/err.log" 2>/dev/null
  fi
}

cmd_ack() {
  local id
  [[ $# -gt 0 ]] || { echo "担当のIDを指定してください。" >&2; exit 2; }
  for id in "$@"; do
    check_id "$id"
    touch "$agents_dir/$id/acked"
  done
}

cmd_stop() {
  local id=$1 pid
  check_id "$id"
  if [[ "$(agent_state "$id")" != "実行中" ]]; then
    echo "${id} は動いていません。"; return 0
  fi
  pid="$(cat "$agents_dir/$id/pid" 2>/dev/null)"
  [[ "$pid" =~ ^[0-9]+$ ]] || { echo "${id} のプロセスを確かめられません。" >&2; exit 1; }
  # _run の子の timeout を止める（timeout が担当の Claude を止める）。_run は残り、終わりと片付けを記録する
  touch "$agents_dir/$id/stopped"
  if ! pkill -TERM -P "$pid" -x timeout; then
    echo "${id} のプロセスを止められませんでした。" >&2; exit 1
  fi
  echo "${id} を止めました。"
}

cmd_start() {
  local role="" ticket="" prompt_file="" model="" worktree="" base id d n
  while (( $# > 0 )); do
    case "$1" in
      --model) model="${2:-}"; shift 2 ;;
      --worktree) worktree="${2:-}"; shift 2 ;;
      -?*) echo "知らない指定です：$1" >&2; exit 2 ;;
      *)
        if [[ -z "$role" ]]; then role=$1
        elif [[ -z "$ticket" ]]; then ticket=$1
        elif [[ -z "$prompt_file" ]]; then prompt_file=$1
        else echo "引数が多すぎます：$1" >&2; exit 2; fi
        shift ;;
    esac
  done
  if ! [[ "$role" =~ ^[a-z][a-z-]*$ && -f "$repo/.claude/agents/$role.md" ]]; then
    echo "役割が正しくありません（.claude/agents/ にある名前）：${role:-（なし）}" >&2; exit 2
  fi
  [[ "$ticket" =~ ^[0-9]+$ ]] || { echo "番号が正しくありません：${ticket:-（なし）}" >&2; exit 2; }
  if [[ "$prompt_file" == "-" ]]; then
    stdin_prompt="$(mktemp)"
    trap 'rm -f "$stdin_prompt"' EXIT
    cat >"$stdin_prompt"
    prompt_file="$stdin_prompt"
  fi
  if [[ ! -s "$prompt_file" ]] || (( $(wc -c <"$prompt_file") > 65536 )); then
    echo "指示のファイルが空か、ないか、大きすぎます（64KBまで）：${prompt_file:-（なし）}" >&2; exit 2
  fi
  case "$model" in ""|opus|sonnet|haiku) ;; *) echo "モデルは opus・sonnet・haiku のどれかです：$model" >&2; exit 2 ;; esac

  # 同じ役割・同じチケットの担当が動いていれば起動しない。動いている数が上限なら起動しない
  local running=() rid
  mapfile -t running < <(running_ids)
  for rid in "${running[@]}"; do
    if [[ "$(meta_get "$rid" role)" == "$role" && "$(meta_get "$rid" ticket)" == "$ticket" ]]; then
      echo "同じ役割（${role}）・同じチケット（#${ticket}）の担当 ${rid} が動いているため、起動しません。" >&2; exit 6
    fi
  done
  if (( ${#running[@]} >= max_agents )); then
    echo "動いている担当が上限（${max_agents}）に達しているため、起動しません。" >&2; exit 5
  fi

  if [[ -n "$worktree" ]]; then
    # 続きから：.claude/worktrees/ の下にある、git の作業コピーとして登録されたフォルダだけ
    local wt_root
    worktree="$(cd "$worktree" 2>/dev/null && pwd -P)" || { echo "作業コピーが見つかりません。" >&2; exit 2; }
    wt_root="$(cd "$worktrees_dir" 2>/dev/null && pwd -P)"
    if [[ -z "$wt_root" || "$worktree" != "$wt_root/"* ]] \
        || ! g worktree list --porcelain | grep -qxF "worktree $worktree"; then
      echo "作業コピーは ${worktrees_dir} の下の、登録された作業コピーを指定してください：$worktree" >&2; exit 2
    fi
    for rid in "${running[@]}"; do
      if [[ "$(meta_get "$rid" worktree)" == "$worktree" ]]; then
        echo "その作業コピーは、動いている担当 ${rid} が使っています。" >&2; exit 6
      fi
    done
  fi

  # 使用量（scripts/usage-check.sh）。「続行」のときだけ起動する（ADR-0011）
  "$repo/scripts/usage-check.sh" >/dev/null 2>&1
  n=$?
  if (( n != 0 )); then
    echo "使用量が上限に近いか、測れないため、起動しません（scripts/usage-check.sh の終了コード ${n}）。" >&2; exit 3
  fi

  id="$(date -u +%Y%m%dT%H%M%SZ)-${role}-${ticket}"
  d="$agents_dir/$id"
  if ! mkdir "$d" 2>/dev/null; then
    id="${id}-$$"; d="$agents_dir/$id"
    mkdir "$d" || exit 1
  fi
  if [[ -z "$worktree" ]]; then
    g_net fetch -q origin main || { echo "origin の main を取り込めません。" >&2; rm -rf "$d"; exit 1; }
    base="$(g rev-parse --verify -q 'FETCH_HEAD^{commit}')" || { rm -rf "$d"; exit 1; }
    worktree="$worktrees_dir/w-$id"
    mkdir -p "$worktrees_dir"
    g worktree add -q --detach "$worktree" "$base" || { echo "作業コピーを作れません。" >&2; rm -rf "$d"; exit 1; }
  else
    base="$(git -C "$worktree" rev-parse HEAD)"
  fi
  cp "$prompt_file" "$d/prompt.txt"
  printf 'role=%s\nticket=%s\nmodel=%s\nworktree=%s\nbase=%s\nstarted=%s\n' \
    "$role" "$ticket" "$model" "$worktree" "$base" "$(date +%s)" >"$d/meta"
  # PMのセッション（Claude Code の Bash）が終わっても止まらないよう、新しいセッションで起動する
  setsid -f "$repo/scripts/agents.sh" _run "$id" </dev/null >/dev/null 2>&1 9>&-
  echo "$id"
}

# 担当1人を動かす（start が新しいセッションで起動する。直接は呼ばない）
cmd_run() {
  local id=$1 d wt role model prompt rc head base branch
  check_id "$id"
  d="$agents_dir/$id"
  echo "$$" >"$d/pid"
  wt="$(meta_get "$id" worktree)"; role="$(meta_get "$id" role)"; model="$(meta_get "$id" model)"
  base="$(meta_get "$id" base)"
  prompt="$(cat "$d/prompt.txt")"
  cd "$wt" || { echo "finished=$(date +%s)" >>"$d/meta"; echo 1 >"$d/exit"; return; }
  # PMの周の印を外す（.claude/hooks/guard-pm-agent.sh）。役割を、役割ごとのフックに知らせる（.claude/hooks/agent-role.sh）。
  # 担当がさらに起動した裏の担当（サブエージェント）を、Claude Code が既定の10分で打ち切らず、終わるまで待たせる
  unset ZERO_PM_CYCLE ZERO_PM_RECOVERED
  export ZERO_AGENT_ROLE="$role" ZERO_AGENT_ID="$id" CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS=0
  local args=(-p "$prompt" --agent "$role" --permission-mode auto --permission-prompts none
    --max-budget-usd "$agent_budget" --output-format json)
  [[ -n "$model" ]] && args+=(--model "$model")
  zero_claude timeout --kill-after=5m "$agent_timeout" claude "${args[@]}" </dev/null >"$d/out.json" 2>"$d/err.log"
  rc=$?
  echo "finished=$(date +%s)" >>"$d/meta"
  # 作業コピーに書きかけがなければ片付ける。ブランチは消さない。ブランチに乗らないコミットがあれば残す
  head="$(git -C "$wt" rev-parse HEAD 2>/dev/null)"
  branch="$(git -C "$wt" branch --show-current 2>/dev/null)"
  if [[ -z "$(git -C "$wt" -c core.fsmonitor=false status --porcelain 2>/dev/null)" ]] \
      && [[ -n "$branch" || "$head" == "$base" ]]; then
    g worktree remove "$wt" >/dev/null 2>&1 || true
  fi
  echo "$rc" >"$d/exit.tmp" && mv "$d/exit.tmp" "$d/exit"
}

case "${1:-}" in
  start) shift; cmd_start "$@" ;;
  list) shift; cmd_list "$@" ;;
  show) cmd_show "${2:-}" ;;
  ack) shift; cmd_ack "$@" ;;
  stop) cmd_stop "${2:-}" ;;
  _run) cmd_run "${2:-}" ;;
  *) sed -n '2,24p' "$0" | sed 's/^# \{0,1\}//'; exit 2 ;;
esac
