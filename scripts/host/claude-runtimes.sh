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

# 優先順で利用できる実行先を選ぶ。すべて上限なら最短の再開時刻を返す。
# 戻り値は usage-check.sh と同じ。呼び出し元は同じ実行先を起動時にも使う。
zero_runtime_select() {
  local probe=$1 names name kv rc earliest="" reset pause="" unknown=""
  local state="$HOME/.local/state/zero" probe_tmp
  unset ZERO_CLAUDE_RUNTIME
  names="$(zero_runtime_names)" || return 4
  while read -r name; do
    kv="$(ZERO_CLAUDE_RUNTIME="$name" "$probe" --kv 2>/dev/null)"
    rc=$?
    if probe_tmp="$(mktemp "$state/.usage-check.XXXXXX")"; then
      printf '%s\n' "$kv" >"$probe_tmp" && mv -f -- "$probe_tmp" "$state/usage-check-${name}.kv"
      rm -f -- "$probe_tmp"
    fi
    case "$rc" in
      0)
        export ZERO_CLAUDE_RUNTIME="$name"
        zero_selected_usage="$kv"
        return 0 ;;
      3)
        reset="$(sed -n 's/^resume_at=//p' <<<"$kv")"
        [[ "$reset" =~ ^[0-9]+$ ]] || continue
        if [[ -z "$earliest" ]] || (( reset < earliest )); then
          earliest="$reset"
          pause="$kv"
        fi ;;
      *) unknown=1 ;;
    esac
  done <<<"$names"
  zero_selected_usage="$pause"
  [[ -n "$pause" && -z "$unknown" ]] && return 3
  return 4
}
