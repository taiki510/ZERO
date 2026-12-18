# shellcheck shell=bash
# 作業 VM の設定に SSH の別名、稼働状態、使用率のしきい値を優先順で持つ。
zero_runtime_config="$HOME/.config/zero/claude-runtimes"
zero_runtime_state="$HOME/.local/state/zero/claude-runtime-current"
zero_transport="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/claude-transport.py"

zero_usage_percent() { [[ "$1" =~ ^([1-9][0-9]?|100)$ ]]; }

zero_runtime_rows() {
  local line line_no=0 name state five weekly field pair limit stop seen=" "
  local -a fields rows=()
  if [[ ! -f "$zero_runtime_config" || ! -r "$zero_runtime_config" ]]; then
    echo "実行先の設定を読めません（${zero_runtime_config}）。" >&2
    return 1
  fi
  while IFS= read -r line || [[ -n "$line" ]]; do
    line_no=$(( line_no + 1 ))
    line="${line%$'\r'}"
    IFS=$' \t' read -r -a fields <<<"${line%%#*}"
    (( ${#fields[@]} > 0 )) || continue
    name="${fields[0]}"; state="${fields[1]-on}"
    if ! [[ "$name" =~ ^[a-z][a-z0-9_-]{0,31}$ && "$name" != local && "$seen" != *" $name "* &&
            ( "$state" == on || "$state" == off ) ]]; then
      echo "実行先の設定 ${zero_runtime_config}:${line_no} の別名または on/off が正しくありません。" >&2
      return 1
    fi
    five=-; weekly=-
    for field in "${fields[@]:2}"; do
      pair="${field#*=}"; limit="${pair%/*}"; stop="${pair#*/}"
      if zero_usage_percent "$limit" && zero_usage_percent "$stop" && [[ "$pair" == "$limit/$stop" ]] && (( limit <= stop )); then
        case "${field%%=*}" in
          5h) if [[ "$five" == - ]]; then five="$pair"; continue; fi ;;
          weekly) if [[ "$weekly" == - ]]; then weekly="$pair"; continue; fi ;;
        esac
      fi
      echo "実行先の設定 ${zero_runtime_config}:${line_no} のしきい値が正しくありません。5h=区切り/停止 weekly=区切り/停止（1〜100、停止は区切り以上）。" >&2
      return 1
    done
    seen+="$name "
    rows+=("$name $state $five $weekly")
  done <"$zero_runtime_config"
  if (( ${#rows[@]} == 0 )); then
    echo "実行先の設定 ${zero_runtime_config} に登録がありません。" >&2
    return 1
  fi
  printf '%s\n' "${rows[@]}"
}

zero_runtime_row() {
  local rows row
  rows="$(zero_runtime_rows)" || return 1
  while IFS= read -r row; do
    if [[ "${row%% *}" == "$1" ]]; then printf '%s\n' "$row"; return 0; fi
  done <<<"$rows"
  return 1
}

zero_runtime_known() {
  zero_runtime_row "$1" >/dev/null
}

zero_runtime_enabled() {
  local row
  row="$(zero_runtime_row "$1")" || return 2
  [[ "$row" == "$1 on "* ]]
}

zero_runtime_current() {
  local name
  [[ -r "$zero_runtime_state" ]] || return 1
  IFS= read -r name <"$zero_runtime_state" && zero_runtime_known "$name" || return 1
  printf '%s\n' "$name"
}

# 担当に割り当てた実行先（scripts/agents.sh が起動時に担当の記録の meta に書く runtime=）。ID の形と、設定にある名前かを
# 確かめる（#798。担当のシェルには ZERO_CLAUDE_RUNTIME が渡らないため、ZERO_AGENT_ID から引く）
zero_runtime_for_agent() {
  local id=${1:-} name
  [[ "$id" =~ ^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$ ]] || return 1
  name="$(sed -n 's/^runtime=//p' "$HOME/.local/state/zero/agents/$id/meta" 2>/dev/null | tail -n 1)"
  zero_runtime_known "$name" || return 1
  printf '%s\n' "$name"
}

# agent-status.sh を読み込んだ PM の周が、見張り役に処理を譲る必要があるか。
zero_runtime_running_agents() {
  local runtime=$1 id
  while IFS= read -r id; do
    if [[ "$(as_meta "$id" runtime)" == "$runtime" ]]; then printf '%s\n' "$id"; fi
  done < <(agent_running_ids)
}

zero_runtime_has_pending_action() {
  local runtime=$1 kv=$2 id
  while IFS= read -r id; do
    if grep -qx 'stage=stop' <<<"$kv" ||
        { grep -qx 'stage=wrapup' <<<"$kv" && [[ ! -f "$zero_agents_dir/$id/wrapup" ]]; }; then
      return 0
    fi
  done < <(zero_runtime_running_agents "$runtime")
  return 1
}

# 優先順で利用できる実行先を選ぶ。すべて上限なら最短の再開時刻を返す。
# 戻り値は usage-check.sh と同じ。5 は動いている担当への区切り・停止が必要なとき。
# 呼び出し元は選んだ実行先を起動時にも使う。
zero_runtime_select() {
  local probe=$1 on_pause=${2:-} rows name enabled kv rc earliest="" reset pause="" unknown="" any_enabled=""
  local state="$HOME/.local/state/zero" probe_tmp selected="" selected_usage=""
  unset ZERO_CLAUDE_RUNTIME
  zero_selected_usage=""
  rows="$(zero_runtime_rows)" || return 4
  while read -r name enabled _; do
    if [[ "$enabled" == off ]]; then
      if [[ -n "$on_pause" ]] && "$on_pause" "$name" 'stage=wrapup'; then return 5; fi
      continue
    fi
    any_enabled=1
    # 選定後も、別の実行先に担当が残っていれば上限を確かめる。
    if [[ -n "$selected" && -z "$(zero_runtime_running_agents "$name")" ]]; then continue; fi
    kv="$(ZERO_CLAUDE_RUNTIME="$name" "$probe" --kv 2>/dev/null)"
    rc=$?
    if probe_tmp="$(mktemp "$state/.usage-check.XXXXXX")"; then
      printf '%s\n' "$kv" >"$probe_tmp" && mv -f -- "$probe_tmp" "$state/usage-check-${name}.kv"
      rm -f -- "$probe_tmp"
    fi
    case "$rc" in
      0)
        if [[ -z "$selected" ]]; then selected="$name"; selected_usage="$kv"; fi
        if [[ -z "$on_pause" ]]; then break; fi ;;
      3)
        if [[ -n "$on_pause" ]] && "$on_pause" "$name" "$kv"; then
          zero_selected_usage="$kv"
          return 5
        fi
        reset="$(sed -n 's/^resume_at=//p' <<<"$kv")"
        [[ "$reset" =~ ^[0-9]+$ ]] || continue
        if [[ -z "$earliest" ]] || (( reset < earliest )); then
          earliest="$reset"
          pause="$kv"
        fi ;;
      *) unknown=1 ;;
    esac
  done <<<"$rows"
  if [[ -n "$selected" ]]; then
    export ZERO_CLAUDE_RUNTIME="$selected"
    zero_selected_usage="$selected_usage"
    return 0
  fi
  zero_selected_usage="$pause"
  if [[ -z "$any_enabled" ]]; then
    zero_selected_usage='decision=disabled'
    return 6
  fi
  [[ -n "$pause" && -z "$unknown" ]] && return 3
  return 4
}
