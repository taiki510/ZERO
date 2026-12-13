#!/usr/bin/env bash
# m2 専用 VM で、起こし役の利用者が WARP を通らず通信するのを防ぐ。
set -euo pipefail
uid="$(id -u)"
[[ "$uid" != 0 && "$(hostname -s)" == zero-wake-m2 ]] || {
  echo "zero-wake-m2 の起こし役ユーザーで実行してください。" >&2
  exit 1
}
command -v nft >/dev/null || { echo "nftables が必要です。" >&2; exit 1; }

sudo install -d -m 0755 /etc/zero
sudo tee /etc/zero/wake-egress.nft >/dev/null <<EOF
add table inet zero_wake
flush table inet zero_wake
add chain inet zero_wake output { type filter hook output priority filter; policy accept; }
add rule inet zero_wake output meta skuid $uid oifname { "lo", "CloudflareWARP" } return
# VMware NAT の管理用 SSH への応答だけを残す。起こし役の外向き接続には適用されない。
add rule inet zero_wake output meta skuid $uid ip daddr 192.168.0.0/16 tcp sport 22 ct state established return
add rule inet zero_wake output meta skuid $uid reject
EOF
sudo nft -c -f /etc/zero/wake-egress.nft
sudo tee /etc/systemd/system/zero-wake-egress.service >/dev/null <<'EOF'
[Unit]
Description=ZERO: require WARP for the m2 wake user
After=nftables.service
Before=zero-cloud-wake.service

[Service]
Type=oneshot
ExecStart=/usr/sbin/nft -f /etc/zero/wake-egress.nft
RemainAfterExit=yes

[Install]
WantedBy=multi-user.target
EOF
sudo systemctl daemon-reload
sudo systemctl enable zero-wake-egress.service
sudo systemctl restart zero-wake-egress.service
sudo nft list chain inet zero_wake output >/dev/null
