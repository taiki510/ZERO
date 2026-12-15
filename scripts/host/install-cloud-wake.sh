#!/usr/bin/env bash
# Linux VM にメンバー専用の起こし役を登録する。--enable で再起動後も自動で動く。
set -euo pipefail
user="$(id -un)"
src="$(cd "$(dirname "$0")/../.." && pwd)"
dest="${ZERO_WAKE_DIR:-$HOME/ZERO-wake}"
conf="$HOME/.config/zero/cloud-routines"
member="${1:-}"
action="${2:---prepare}"
warp=0
[[ "${3:-}" != --warp ]] || warp=1

[[ "$member" =~ ^[a-z][a-z0-9_-]{0,15}$ && "$action" =~ ^(--prepare|--enable)$ &&
   ( "$#" -le 2 || ( "$#" == 3 && "$warp" == 1 ) ) ]] || {
  echo "使い方：$0 <実行先の別名> [--prepare|--enable] [--warp]" >&2
  exit 1
}
[[ "$user" != root ]] || { echo "起こし役専用の利用者で実行してください。" >&2; exit 1; }
for cmd in git jq flock timeout curl gh; do
  command -v "$cmd" >/dev/null || { echo "${cmd} がありません。" >&2; exit 1; }
done
if systemctl is-active --quiet zero-pm-loop.service; then
  echo "先に旧連続運転を停止してください。" >&2
  exit 1
fi
if [[ "$action" == --enable ]]; then
  [[ -r "$conf" && "$(stat -c %a "$conf")" == 600 ]] &&
    awk -v m="$member" '!/^ *#/ && NF {n++; if ($1==m && NF==3 && $2~/^trig_[A-Za-z0-9]+$/ && $3~/^[A-Za-z0-9_-]+$/) good++}
      END {exit !(n==1 && good==1)}' "$conf" || {
    echo "$conf に ${member} の起動先だけを設定してください（権限 600）。" >&2
    exit 1
  }
fi
if [[ ! -d "$dest/.git" ]]; then
  git clone -q "$(git -C "$src" remote get-url origin)" "$dest"
fi
# main で新しい起こし役が利用できることを確認してからサービスを登録する。
git -C "$dest" fetch -q origin main
[[ "$(git -C "$dest" show origin/main:scripts/host/cloud-wake.sh)" == *'ZERO_WAKE_MEMBER'* ]] || {
  echo "GitHub の main にメンバー専用起動の実装がありません。" >&2
  exit 1
}
git -C "$dest" checkout -q --detach origin/main
install -d -m 700 "$(dirname "$conf")"

monitor="${ZERO_WAKE_MONITOR:-1}"
if (( warp )); then
  systemctl cat warp-svc.service >/dev/null || { echo "WARP を先にセットアップしてください。" >&2; exit 1; }
  bash "$src/scripts/host/install-wake-egress.sh"
fi
unit="/etc/systemd/system/zero-cloud-wake.service"
{
  cat <<EOF
[Unit]
Description=ZERO: ${member} 専用のクラウド PM 起動役
Wants=network-online.target
After=network-online.target
EOF
  if (( warp )); then
    printf '%s\n' 'Wants=warp-svc.service' 'BindsTo=zero-wake-egress.service' 'After=warp-svc.service zero-wake-egress.service'
  fi
  cat <<EOF

[Service]
Type=simple
User=${user}
WorkingDirectory=${dest}
ExecStart=${dest}/scripts/host/cloud-wake.sh
Environment=ZERO_WAKE_MEMBER=${member}
Environment=ZERO_WAKE_REQUIRE_WARP=${warp}
Environment=ZERO_WAKE_MONITOR=${monitor}
UMask=0077
NoNewPrivileges=yes
Restart=always
RestartSec=1min
TimeoutStopSec=1min
EOF
  printf '\n[Install]\nWantedBy=multi-user.target\n'
} | sudo tee "$unit" >/dev/null
sudo systemd-analyze verify "$unit"
sudo systemctl daemon-reload
if [[ "$action" == --enable ]]; then
  sudo systemctl enable "$unit"
  sudo systemctl restart zero-cloud-wake.service
  systemctl is-active zero-cloud-wake.service
fi
