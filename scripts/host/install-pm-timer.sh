#!/usr/bin/env bash
# PMの定例サイクルを、systemd のタイマーで毎日決まった時刻に起動するよう登録する（ADR-0010）。
# 何度実行してもよい（設定を書き直して読み込み直す）。
#
# 使い方：~/ZERO/scripts/host/install-pm-timer.sh ["時刻の指定"]
#   時刻の指定は systemd の OnCalendar の書き方。既定は "*-*-* 09,15,21:00:00"（毎日 9時・15時・21時、日本時間）
#   例：~/ZERO/scripts/host/install-pm-timer.sh "*-*-* 08,20:00:00"
# 止めるとき：sudo systemctl disable --now zero-pm-cycle.timer
# 記録を見るとき：journalctl -u zero-pm-cycle.service
set -euo pipefail

schedule="${1:-*-*-* 09,15,21:00:00}"
user="$(id -un)"
repo_dir="$(cd "$(dirname "$0")/../.." && pwd)"

if [[ "$user" == "root" ]]; then
  echo "root ではなく、エージェントを動かすユーザー（zero）で実行してください。" >&2
  exit 1
fi
if [[ ! -f "$HOME/.config/zero/claude.env" ]]; then
  echo "注意：~/.config/zero/claude.env がありません。無人では Claude Code にログインできない可能性があります（手順書の手順8）。" >&2
fi

sudo tee /etc/systemd/system/zero-pm-cycle.service >/dev/null <<EOF
[Unit]
Description=ZERO: PMの定例サイクル（ADR-0010）
Wants=network-online.target docker.service
After=network-online.target docker.service

[Service]
Type=oneshot
User=${user}
WorkingDirectory=${repo_dir}
ExecStart=${repo_dir}/scripts/pm-cycle.sh
TimeoutStartSec=3h
EOF

sudo tee /etc/systemd/system/zero-pm-cycle.timer >/dev/null <<EOF
[Unit]
Description=ZERO: PMの定例サイクルを定時に起動する

[Timer]
OnCalendar=${schedule}
Persistent=true

[Install]
WantedBy=timers.target
EOF

sudo systemctl daemon-reload
sudo systemctl enable --now zero-pm-cycle.timer
systemctl list-timers --no-pager zero-pm-cycle.timer
