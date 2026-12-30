#!/usr/bin/env bash
# 実行 VM のディスクの設定（scripts/host/install-storage-limits.sh と new-wake-vms.ps1。#1446）の試験。
# 偽の systemctl・rsyslogd・getent と使い捨ての置き場で動かす。会話記録の行は、本物の systemd-tmpfiles でも確かめる。
set -uo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
S="$src/scripts/host/install-storage-limits.sh"
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
fail=0
ok() { echo "ok: $1"; }
ng() { echo "NG: $1" >&2; fail=1; }
check() { local name=$1; shift; if "$@"; then ok "$name"; else ng "$name"; fi; }

mkdir -p "$T/bin"
export F="$T"
real_tmpfiles="$(command -v systemd-tmpfiles)"
cat >"$T/bin/id" <<'EOF'
#!/bin/sh
case "$2" in runner-x) echo 1999 ;; root) echo 0 ;; *) exit 1 ;; esac
EOF
cat >"$T/bin/getent" <<'EOF'
#!/bin/sh
echo "$2:x:1999:1999::$(cat "$F/home-path"):/bin/bash"
EOF
cat >"$T/bin/systemctl" <<'EOF'
#!/bin/sh
echo "systemctl $*" >>"$F/calls"
case "$*" in "cat warp-svc.service") [ -e "$F/warp" ] ;; "cat rsyslog.service") [ ! -e "$F/no-rsyslog" ] ;; is-active*) [ ! -e "$F/timer-off" ] ;; esac
EOF
cat >"$T/bin/systemd-tmpfiles" <<'EOF'
#!/bin/sh
echo "systemd-tmpfiles $*" >>"$F/calls"
EOF
cat >"$T/bin/rsyslogd" <<'EOF'
#!/bin/sh
echo "rsyslogd $*" >>"$F/calls"
[ ! -e "$F/rsyslog-bad" ]
EOF
chmod +x "$T/bin/"*
echo "$T/home" >"$T/home-path"
run() { # run <置き場> <引数…>
  local etc=$1; shift
  : >"$T/calls"
  PATH="$T/bin:$PATH" ZERO_ETC_DIR="$etc" bash "$S" "$@" >"$T/out" 2>&1
}
called() { grep -Fxq "$1" "$T/calls"; }
not_called() { ! called "$1"; }
absent() { [[ ! -e "$1" ]]; }

# 期待する中身（2026-12-30 に実機へ入れたもの。#1446）
mkdir -p "$T/want/tmpfiles.d" "$T/want/systemd/journald.conf.d"
echo "e $T/home/.local/state/zero/claude-profile/projects - - - 7d" >"$T/want/tmpfiles.d/zero-claude-projects.conf"
printf '[Journal]\nSystemMaxUse=200M\n' >"$T/want/systemd/journald.conf.d/10-zero-size.conf"

# WARP を使わない VM
check "WARP なし：成功する" run "$T/plain" runner-x
check "WARP なし：会話記録7日と journal 200MB だけが入る" diff -r "$T/want" "$T/plain"
check "その場で会話記録の片付けを動かす" called "systemd-tmpfiles --clean $T/plain/tmpfiles.d/zero-claude-projects.conf"
check "journald に読み直させる" called "systemctl restart systemd-journald.service"
check "WARP なし：rsyslog に触らない" not_called "systemctl restart rsyslog.service"

# WARP を使う VM。2回目と、すでに設定が入っている VM
touch "$T/warp"
mkdir -p "$T/want/rsyslog.d"
echo ':programname, isequal, "warp-svc" stop' >"$T/want/rsyslog.d/10-zero-warp.conf"
check "WARP あり：成功する" run "$T/warp-etc" runner-x
check "WARP あり：syslog の設定も入る" diff -r "$T/want" "$T/warp-etc"
check "WARP あり：rsyslog に読み直させる" called "systemctl restart rsyslog.service"
check "2回目も成功する" run "$T/warp-etc" runner-x
check "2回目も同じ中身のまま" diff -r "$T/want" "$T/warp-etc"
mkdir -p "$T/warp-etc/rsyslog.d" "$T/want/rsyslog.d"
echo keep | tee "$T/warp-etc/rsyslog.d/50-default.conf" >"$T/want/rsyslog.d/50-default.conf"
echo old >"$T/warp-etc/systemd/journald.conf.d/10-zero-size.conf"
check "古い中身が入っていても成功する" run "$T/warp-etc" runner-x
check "古い中身は置き換え、ほかの設定は残す" diff -r "$T/want" "$T/warp-etc"

touch "$T/no-rsyslog"
check "WARP あり・rsyslog なし：成功する" run "$T/no-rsyslog-etc" runner-x
check "WARP あり・rsyslog なし：syslog の設定は書かない" absent "$T/no-rsyslog-etc/rsyslog.d"
rm "$T/no-rsyslog"

# 失敗を成功と言わない
touch "$T/rsyslog-bad"
if run "$T/bad" runner-x; then ng "rsyslog の設定の誤りで止まる"; else check "rsyslog の設定の誤りで、読み直させずに止まる" not_called "systemctl restart rsyslog.service"; fi
rm "$T/rsyslog-bad"
touch "$T/timer-off"
if run "$T/off" runner-x; then ng "毎日の片付けが止まっていたら失敗にする"; else check "毎日の片付けが止まっていたら失敗にする" grep -q 'systemd-tmpfiles-clean.timer が動いていません' "$T/out"; fi
rm "$T/timer-off"
refuse() { # refuse <名前> <引数…>
  local name=$1; shift
  if run "$T/refused" "$@"; then ng "$name"; else check "$name（何も書かない）" absent "$T/refused"; fi
}
refuse "引数がなければ断る"
refuse "root を断る" root
refuse "いない利用者を断る" nobody-x
for bad in / "/srv/a b" '/srv/%h' '/srv/*' /srv/../etc; do
  echo "$bad" >"$T/home-path"
  refuse "ホームのパス「$bad」を断る" runner-x
done

# 本物の systemd-tmpfiles：7日の行は新しい記録を残し、期間だけ縮めた同じ行は消す。
# ファイルの古さは inode の変更時刻も見るので、日付を過去にした記録では試せない。
if [[ -n "$real_tmpfiles" ]]; then
  projects="$T/home/.local/state/zero/claude-profile/projects"
  conf="$T/want/tmpfiles.d/zero-claude-projects.conf"
  mkdir -p "$projects/p"
  echo x >"$projects/p/session.jsonl"
  echo x >"$projects/../keep"
  sleep 2
  check "本物：7日の行を受け付ける" "$real_tmpfiles" --clean "$conf"
  check "本物：新しい記録は残る" test -e "$projects/p/session.jsonl"
  sed 's/7d$/1s/' "$conf" >"$T/short.conf"
  check "本物：期間を1秒にした行を受け付ける" "$real_tmpfiles" --clean "$T/short.conf"
  check "本物：期間を過ぎた記録は消える" absent "$projects/p/session.jsonl"
  check "本物：projects の外は残る" test -e "$projects/../keep"
elif [[ "${GITHUB_ACTIONS:-}" == true ]]; then
  ng "systemd-tmpfiles がない（CI では要る）"
else
  echo "飛ばす: systemd-tmpfiles がないので、本物での確かめは CI に任せる"
fi

# VM を作るスクリプト（PowerShell はここでは動かせないので、書き方だけを見る）
ps1="$src/scripts/host/new-wake-vms.ps1"
check "VM のディスクは既定30GBで、それより小さくできない" \
  grep -Pzq '\[ValidateRange\(30, \d+\)\]\s*\[int\]\$DiskGB = 30\b' "$ps1"
check "ディスクの大きさは DiskGB で決まる" grep -Fq "@('-x', \"\${DiskGB}GB\", \$disk)" "$ps1"

(( fail == 0 )) && echo "test-install-storage-limits: すべて通過"
exit "$fail"
