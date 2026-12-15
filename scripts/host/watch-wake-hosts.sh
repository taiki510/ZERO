# shellcheck shell=bash
# v2 の監視役から、PM や起こし役に依存せず専用 VM の心拍を確認する。
watch_wake_hosts() (
  local config="$HOME/.config/zero/wake-monitor.ssh"
  local state="$HOME/.local/state/zero/wake-monitor"
  local topic="${zero_ntfy_topic:-}"
  local threshold="${ZERO_WAKE_HOST_STALE_SEC:-10800}" now
  local member hb since reason host
  [[ "$threshold" =~ ^[1-9][0-9]{0,6}$ ]] || threshold=10800
  now="$(date +%s)" || return 0
  mkdir -p "$state" || return 0
  exec 8>"$state/watch.lock" || return 0
  flock -n 8 || return 0
  # SSH の Host 行に、監視する VM をそれぞれ明示する。
  [[ -r "$config" ]] || return 0
  while read -r host; do
    [[ "$host" =~ ^zero-wake-([a-z][a-z0-9_-]{0,15})$ ]] || continue
    member="${BASH_REMATCH[1]}"
    hb=""
    if [[ -r "$config" ]]; then
      hb="$(timeout 10 ssh -n -T -F "$config" -o BatchMode=yes -o StrictHostKeyChecking=yes \
        -o ConnectTimeout=5 -o IdentitiesOnly=yes -o IdentityAgent=none "zero-wake-$member" 2>/dev/null)" || hb=""
    fi
    if [[ "$hb" =~ ^[1-9][0-9]{9}$ ]] && (( hb <= now + 60 )); then
      if (( now - hb < threshold )); then
        rm -f -- "$state/$member.since" "$state/$member.sent"
        continue
      fi
      reason="心拍が更新されていません"
    else
      reason="監視用 SSH で心拍を確認できません"
      hb=$now
    fi
    since="$(cat "$state/$member.since" 2>/dev/null)" || since=""
    if [[ ! "$since" =~ ^[1-9][0-9]{9}$ ]] || (( since > now || hb < since )); then
      since=$hb
      printf '%s\n' "$since" >"$state/$member.since" || continue
    fi
    (( now - since >= threshold )) || continue
    [[ ! -f "$state/$member.sent" ]] || continue
    log "起こし役 ${member}：${reason}。"
    if [[ "$topic" =~ ^[A-Za-z0-9_-]{1,64}$ ]]; then
      if owner_notify_send "ZERO：起こし役 ${member} の停止" \
          "${reason}。zero-wake-${member} VM と zero-cloud-wake.service を確認してください。" \
          "https://github.com/$owner_notify_repo"; then
        : >"$state/$member.sent"
      else
        log "起こし役 ${member} の通知に失敗しました（${owner_notify_error}）。次の監視で再試行します。"
      fi
    fi
  done < <(awk 'tolower($1) == "host" { for (i = 2; i <= NF; i++) print $i }' "$config" | sort -u)
  return 0
)
