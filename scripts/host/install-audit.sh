#!/usr/bin/env bash
# 監視役（ADR-0017、scripts/host/audit-cycle.sh）を仮想マシンに入れる。sudo は要らない。
# 仮想マシンの利用者 zero で、PMの作業コピーから実行する：~/ZERO/scripts/host/install-audit.sh
#
# - 監視役専用の作業コピー（既定 ~/ZERO-audit）を、~/ZERO と同じ origin から複製する（すでにあれば何もしない）
# - 利用者の crontab に、2時間ごとの起動を1行足す（すでにあれば足さない）
# 監視役はプロジェクトの設定を読み込まず、許可の一覧を起動の引数で渡すので、Claude Code の「信頼したフォルダ」に
# 加える必要はない
#
# 外すとき：crontab -e で audit-cycle.sh の行を消す。作業コピーは rm -rf ~/ZERO-audit で消してよい。
set -euo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
dest="${ZERO_AUDIT_DIR:-$HOME/ZERO-audit}"
state_dir="$HOME/.local/state/zero"
mkdir -p "$state_dir"

if [[ ! -d "$dest/.git" ]]; then
  git clone -q "$(git -C "$src" remote get-url origin)" "$dest"
  echo "作業コピーを作りました：${dest}"
fi

line="17 */2 * * * ${dest}/scripts/host/audit-cycle.sh >>${state_dir}/audit.log 2>&1"
current="$(crontab -l 2>/dev/null || true)"
if grep -qF "scripts/host/audit-cycle.sh" <<<"$current"; then
  echo "crontab には、すでに監視役の行があります。"
else
  { [[ -n "$current" ]] && printf '%s\n' "$current"; printf '%s\n' "$line"; } | crontab -
  echo "crontab に足しました：${line}"
fi
echo "初回をすぐ動かすときは：${dest}/scripts/host/audit-cycle.sh"
