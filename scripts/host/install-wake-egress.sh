#!/usr/bin/env bash
# WARP を使う VM で、指定された利用者の外向き通信を WARP に限定する。
# 使い方：install-wake-egress.sh [<Claude の利用者> <作業 VM の IPv4>]
set -euo pipefail
uid="$(id -u)"
[[ "$uid" != 0 && ( "$#" == 0 || "$#" == 2 ) ]] || {
  echo "管理に使う一般ユーザーで実行してください。" >&2
  exit 1
}
command -v nft >/dev/null || { echo "nftables が必要です。" >&2; exit 1; }
systemctl cat warp-svc.service >/dev/null || { echo "WARP を先に設定してください。" >&2; exit 1; }
runtime_rule=""
if (( $# == 2 )); then
  runtime_uid="$(id -u "$1")"
  [[ "$runtime_uid" != 0 && "$runtime_uid" != "$uid" &&
     "$2" =~ ^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.)[0-9.]+$ ]] || {
    echo "専用ユーザーと作業 VM のプライベート IPv4 を指定してください。" >&2; exit 1;
  }
  runtime_rule="add rule inet zero_wake output meta skuid $runtime_uid oifname { \"lo\", \"CloudflareWARP\" } return
add rule inet zero_wake output meta skuid $runtime_uid ip daddr $2 tcp dport { 22, 2049 } return
add rule inet zero_wake output meta skuid $runtime_uid ip daddr $2 tcp sport 22 ct state established return
add rule inet zero_wake output meta skuid $runtime_uid reject"
elif [[ -r /etc/zero/wake-egress.nft ]]; then
  # 旧起動サービスだけを設定し直しても、別の利用者に設定済みの遮断を残す。
  runtime_rule="$(awk -v manager="$uid" '$1=="add" && $2=="rule" && $3=="inet" &&
    $4=="zero_wake" && $5=="output" && $6=="meta" && $7=="skuid" &&
    $8 ~ /^[0-9]+$/ && $8 != manager' /etc/zero/wake-egress.nft)"
fi

# 専用 VM の Ubuntu 標準設定と、導入済みの設定を扱う。独自の定義を
# 読み込む場合は、WARP の管理テーブルを消さないかを管理者が確認する。
config=/etc/nftables.conf
include='include "/etc/zero/wake-egress.nft"'
global_flush='^[[:space:]]*flush[[:space:]]+ruleset[[:space:]]*;?[[:space:]]*(#.*)?$'
managed_reset='^[[:space:]]*destroy table inet filter[[:space:]]*$'
default_lines='^[[:space:]]*($|#.*|table inet filter \{|chain (input|forward|output) \{|type filter hook (input|forward|output) priority filter;|\}|include "/etc/zero/wake-egress.nft")[[:space:]]*$'
if grep -Evq -e "$default_lines" -e "$global_flush" -e "$managed_reset" "$config" ||
    ! grep -Eq -e "$global_flush" -e "$managed_reset" "$config"; then
  echo "nftables.conf に独自設定があります。WARP の管理テーブルを消さないよう確認してください。" >&2
  exit 1
fi
candidate="$(mktemp)"
fragment=""
trap 'rm -f "$candidate"; if [[ -n "$fragment" ]]; then sudo rm -f "$fragment"; fi' EXIT
# 全体を消さず、標準設定が持つ inet filter だけを置き換える。
sed -E "s/$global_flush/destroy table inet filter/" "$config" >"$candidate"
if ! grep -qxF "$include" "$candidate"; then
  printf '\n%s\n' "$include" >>"$candidate"
fi

sudo install -d -m 0755 /etc/zero
fragment="$(sudo mktemp /etc/zero/.wake-egress.XXXXXX)"
sudo tee "$fragment" >/dev/null <<EOF
add table inet zero_wake
flush table inet zero_wake
add chain inet zero_wake output { type filter hook output priority filter; policy accept; }
add rule inet zero_wake output meta skuid $uid oifname { "lo", "CloudflareWARP" } return
# VMware NAT の管理用 SSH への応答だけを残す。起こし役の外向き接続には適用されない。
add rule inet zero_wake output meta skuid $uid ip daddr 192.168.0.0/16 tcp sport 22 ct state established return
add rule inet zero_wake output meta skuid $uid reject
$runtime_rule
EOF
sudo nft -c -f "$fragment"
sudo chmod 0644 "$fragment"
sudo mv -f -- "$fragment" /etc/zero/wake-egress.nft
fragment=""
sudo nft -c -f "$candidate"
if ! cmp -s "$candidate" "$config"; then
  sudo install -m 0755 "$candidate" /etc/.zero-nftables.conf
  sudo mv -f -- /etc/.zero-nftables.conf "$config"
fi
sudo install -d -m 0755 /etc/systemd/system/nftables.service.d
sudo tee /etc/systemd/system/nftables.service.d/zero-preserve-rules.conf >/dev/null <<'EOF'
[Service]
# 停止や再起動で WARP のテーブルを消さず、遮断もカーネルに残す。
ExecStop=
EOF
sudo tee /etc/systemd/system/zero-wake-egress.service >/dev/null <<'EOF'
[Unit]
Description=ZERO: require WARP for configured Claude users
BindsTo=nftables.service
After=nftables.service
Before=zero-cloud-wake.service

[Service]
Type=oneshot
ExecStart=/usr/sbin/nft list chain inet zero_wake output
RemainAfterExit=yes

[Install]
WantedBy=multi-user.target
EOF
sudo systemctl daemon-reload
sudo systemctl enable --now nftables.service
sudo systemctl reload nftables.service
sudo systemctl enable --now zero-wake-egress.service
sudo nft list chain inet zero_wake output >/dev/null
