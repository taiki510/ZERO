#!/usr/bin/env bash
# 仮想マシンの起こし役（scripts/host/cloud-wake.sh。#691・ADR-0046）を、systemd のサービス zero-cloud-wake として
# 登録し、起動する。自律開発の PM をクラウドで動かしているときに使う（仮想マシンの連続運転 zero-pm-loop とは
# 同時に動かさない）。仮想マシンの起動時から自動で動き、異常終了したら1分後に起動し直す。
#
# - 起こし役専用の作業コピー（既定 ~/ZERO-wake）を、~/ZERO と同じ origin から複製する（すでにあれば何もしない）
# - 起動用トークンの設定（~/.config/zero/cloud-routines）がなければ、書き方を示す（サービスは登録する。トークンが
#   置かれるまで、起こし役はオーナーに知らせて待つ）
# 何度実行してもよい（設定を書き直して読み込み直す）。
#
# 使い方：~/ZERO/scripts/host/install-cloud-wake.sh
# 止めるとき：sudo systemctl disable --now zero-cloud-wake.service
# 記録を見るとき：journalctl -u zero-cloud-wake.service
set -euo pipefail
user="$(id -un)"
src="$(cd "$(dirname "$0")/../.." && pwd)"
dest="${ZERO_WAKE_DIR:-$HOME/ZERO-wake}"
conf="$HOME/.config/zero/cloud-routines"

if [[ "$user" == "root" ]]; then
  echo "root ではなく、エージェントを動かすユーザー（zero）で実行してください。" >&2
  exit 1
fi
for cmd in jq flock timeout curl gh; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "${cmd} がありません。先に scripts/host/setup-dev.sh を実行してください。" >&2
    exit 1
  fi
done
if systemctl is-active --quiet zero-pm-loop.service 2>/dev/null; then
  echo "仮想マシンの連続運転（zero-pm-loop）が動いています。PM が重なるので、先に止めてください：sudo systemctl disable --now zero-pm-loop.service" >&2
  exit 1
fi
if [[ ! -d "$dest/.git" ]]; then
  git clone -q "$(git -C "$src" remote get-url origin)" "$dest"
  echo "作業コピーを作りました：${dest}"
fi
mkdir -p "$(dirname "$conf")"
if [[ ! -f "$conf" ]]; then
  echo "注意：起動用トークンの設定（${conf}）がありません。メンバーごとに「<呼び名> <定期実行の ID> <トークン>」を1行ずつ書き、chmod 600 にしてください（docs/process/host-setup.md の「起こし役」）。" >&2
fi

unit="/etc/systemd/system/zero-cloud-wake.service"
sudo tee "$unit" >/dev/null <<EOF
[Unit]
Description=ZERO: クラウドの PM の周を、GitHub の出来事を見て起こす（起こし役。ADR-0046）
Wants=network-online.target
After=network-online.target

[Service]
Type=simple
User=${user}
WorkingDirectory=${dest}
ExecStart=${dest}/scripts/host/cloud-wake.sh
Restart=on-failure
RestartSec=1min
TimeoutStopSec=1min

[Install]
WantedBy=multi-user.target
EOF

sudo systemctl daemon-reload
sudo systemctl enable --now zero-cloud-wake.service
sudo systemctl restart zero-cloud-wake.service
systemctl status --no-pager --lines=5 zero-cloud-wake.service || true
