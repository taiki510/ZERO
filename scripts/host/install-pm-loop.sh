#!/usr/bin/env bash
# PMの定例サイクルを続けて回す systemd のサービス（zero-pm-loop）を登録し、起動する（ADR-0011）。
# 仮想マシンの起動時から自動で動き、異常終了したら5分後に起動し直す。
# 以前の定時起動（zero-pm-cycle.timer）が残っていれば、止めて無効にし、設定ファイルを消す。
# 何度実行してもよい（設定を書き直して読み込み直す。動いているサービスは止めない）。
#
# 使い方：~/ZERO/scripts/host/install-pm-loop.sh [--prepare]
# --prepare はサービスを登録するだけで、自動起動を有効にしない。
# 上限や待ち時間を変えるとき：~/.config/zero/pm.env に書く（docs/process/host-setup.md の手順13）。
#   次の周から効く（サービスの起動し直しは要らない）
# 止めるとき：sudo systemctl disable --now zero-pm-loop.service
# 記録を見るとき：journalctl -u zero-pm-loop.service
set -euo pipefail

user="$(id -un)"
repo_dir="$(cd "$(dirname "$0")/../.." && pwd)"
prepare=0
if [[ "${1:-}" == --prepare && $# == 1 ]]; then
  prepare=1
elif (( $# > 0 )); then
  echo "使い方：$0 [--prepare]" >&2
  exit 2
fi

if [[ "$user" == "root" ]]; then
  echo "root ではなく、エージェントを動かすユーザー（zero）で実行してください。" >&2
  exit 1
fi
if [[ -f "$HOME/.config/zero/claude-runtimes" ]]; then
  for cmd in python3 ssh; do
    command -v "$cmd" >/dev/null || { echo "${cmd} がありません。" >&2; exit 1; }
  done
  [[ -r "$HOME/.config/zero/claude-runtime.ssh" ]] || {
    echo "Claude Code 実行先の SSH 設定がありません。" >&2; exit 1;
  }
elif [[ ! -f "$HOME/.config/zero/claude.env" ]]; then
  echo "注意：~/.config/zero/claude.env がありません。無人では Claude Code にログインできない可能性があります（手順書の手順8）。" >&2
fi
for cmd in jq flock timeout; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "${cmd} がありません。先に scripts/host/setup-dev.sh を実行してください。" >&2
    exit 1
  fi
done
if ! gh auth status >/dev/null 2>&1; then
  echo "注意：gh にログインしていません。サイクルを起動できない状態が続いても、GitHub の Issue で知らせられません（手順書の手順6）。" >&2
fi

# 以前の定時起動を止める（ADR-0011 で連続運転に置き換えた）
if [[ -f /etc/systemd/system/zero-pm-cycle.timer ]]; then
  sudo systemctl disable --now zero-pm-cycle.timer
fi
sudo rm -f /etc/systemd/system/zero-pm-cycle.timer /etc/systemd/system/zero-pm-cycle.service

if systemctl is-active --quiet zero-cloud-wake.service 2>/dev/null; then
  echo "クラウドの PM の周を起こす起こし役（zero-cloud-wake）が動いています。クラウドの PM と重なるので、先に起こし役と定期実行を止めてください（docs/process/host-setup.md の「クラウドへの切り替えと戻し方」）。" >&2
  exit 1
fi

unit="/etc/systemd/system/zero-pm-loop.service"
before="$(cat "$unit" 2>/dev/null || true)"
sudo tee "$unit" >/dev/null <<EOF
[Unit]
Description=ZERO: PMの定例サイクルを使用量を見張りながら続けて回す（ADR-0011）
Wants=network-online.target docker.service
After=network-online.target docker.service

[Service]
Type=simple
User=${user}
WorkingDirectory=${repo_dir}
ExecStart=${repo_dir}/scripts/pm-loop.sh
Restart=on-failure
RestartSec=5min
TimeoutStopSec=2min

[Install]
WantedBy=multi-user.target
EOF

sudo systemctl daemon-reload
if (( ! prepare )); then sudo systemctl enable --now zero-pm-loop.service; fi
if [[ -n "$before" && "$before" != "$(cat "$unit")" ]]; then
  echo "サービスの設定が変わりました。動いているサイクルを止めてよいときに、sudo systemctl restart zero-pm-loop.service で反映してください。"
fi
systemctl status --no-pager --lines=0 zero-pm-loop.service || true
