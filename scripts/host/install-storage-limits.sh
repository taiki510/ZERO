#!/usr/bin/env bash
# 実行 VM のディスクが、Claude Code の会話記録とシステムのログで埋まらないようにする（#1446）。
# 何度流しても同じ結果になる。専用ユーザーのセッションが動いていても流せる。
# 手順と、効いているかの確かめ方は docs/process/claude-runtime.md の「実行 VM のディスク」。
set -euo pipefail
# ZERO_ETC_DIR は試験用（scripts/host/test-install-storage-limits.sh）。本番は /etc に書くので管理者で動かす。
etc="${ZERO_ETC_DIR:-/etc}"
if (( $# != 1 )) || [[ "$etc" == /etc && "$EUID" != 0 ]]; then
  echo "使い方: sudo bash $0 <専用ユーザー>" >&2
  exit 2
fi
uid="$(id -u "$1")"
home="$(getent passwd "$1" | cut -d: -f6)"
# tmpfiles.d は空白で欄を分け、% を置き換えに、* などを名前の一致に使うので、普通の文字のパスだけを通す。
[[ "$uid" != 0 && "$home" =~ ^(/[A-Za-z0-9_-][A-Za-z0-9._-]*)+$ ]] || {
  echo "専用の一般ユーザーを指定してください（ホームのパスは英数字と . _ - だけ）。" >&2
  exit 2
}

put() { # put <ファイル>：標準入力の中身を置く
  install -d -m 0755 "$(dirname "$1")"
  install -m 0644 /dev/stdin "$1"
}

# 会話記録：7日より古いものを消す。以後は毎日の systemd-tmpfiles-clean.timer が動かす。
tmpfiles="$etc/tmpfiles.d/zero-claude-projects.conf"
put "$tmpfiles" <<EOF
e $home/.local/state/zero/claude-profile/projects - - - 7d
EOF
systemd-tmpfiles --clean "$tmpfiles"
systemctl is-active --quiet systemd-tmpfiles-clean.timer || {
  echo "systemd-tmpfiles-clean.timer が動いていません。会話記録が毎日消えるように有効にしてください。" >&2
  exit 1
}

# journal：合計の上限。
put "$etc/systemd/journald.conf.d/10-zero-size.conf" <<'EOF'
[Journal]
SystemMaxUse=200M
EOF
systemctl restart systemd-journald.service

# WARP の記録は量が多い。journal にだけ残し、syslog に重ねて書かない。
if ! systemctl cat warp-svc.service >/dev/null 2>&1; then
  warp="WARP なし（syslog の設定は変えていない）"
elif ! systemctl cat rsyslog.service >/dev/null 2>&1; then
  warp="rsyslog なし（syslog に重ねて書かれない）"
else
  # 既定の書き出し（50-default.conf）より前に読ませるため、番号を小さくする。
  put "$etc/rsyslog.d/10-zero-warp.conf" <<'EOF'
:programname, isequal, "warp-svc" stop
EOF
  rsyslogd -N1 >/dev/null
  systemctl restart rsyslog.service
  warp="WARP の記録は syslog に書かない"
fi
echo "会話記録の保存期間 7日、journal の上限 200MB、$warp"
