# shellcheck shell=bash
# 実行先の優先順は作業 VM の設定で持つ。各行に SSH の別名を書く。
zero_runtime_config="$HOME/.config/zero/claude-runtimes"
zero_runtime_state="$HOME/.local/state/zero/claude-runtime-current"
zero_transport="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/claude-transport.py"

zero_runtime_names() {
  [[ -e "$zero_runtime_config" ]] || return 1
  local name seen=" "
  local -a names=()
  while IFS= read -r name || [[ -n "$name" ]]; do
    [[ -z "$name" || "$name" == \#* ]] && continue
    if ! [[ "$name" =~ ^[a-z][a-z0-9_-]{0,31}$ && "$name" != local && "$seen" != *" $name "* ]]; then
      return 1
    fi
    seen+="$name "
    names+=("$name")
  done <"$zero_runtime_config"
  (( ${#names[@]} > 0 )) || return 1
  printf '%s\n' "${names[@]}"
}

zero_runtime_known() {
  local names
  names="$(zero_runtime_names)" || return 1
  grep -Fxq -- "$1" <<<"$names"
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

zero_runtime_has_pending_quota_action() {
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
# 戻り値は usage-check.sh と同じ。呼び出し元は同じ実行先を起動時にも使う。
zero_runtime_select() {
  local probe=$1 on_pause=${2:-} names name kv rc earliest="" reset pause="" unknown=""
  local state="$HOME/.local/state/zero" probe_tmp selected="" selected_usage=""
  unset ZERO_CLAUDE_RUNTIME
  names="$(zero_runtime_names)" || return 4
  while read -r name; do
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
  done <<<"$names"
  if [[ -n "$selected" ]]; then
    export ZERO_CLAUDE_RUNTIME="$selected"
    zero_selected_usage="$selected_usage"
    return 0
  fi
  zero_selected_usage="$pause"
  [[ -n "$pause" && -z "$unknown" ]] && return 3
  return 4
}
