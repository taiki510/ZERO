#!/usr/bin/env bash
# 監視役（ADR-0017）が使ってよい gh の操作だけを通す。監視役の Claude には gh を直接許さず、この台本だけを許す
# （scripts/host/audit-cycle.sh）。許すかどうかを Claude Code の文字列の一致でなく、引数の並びで確かめるため
# （-Rowner/repo・-F/path のように値を続けて書く形で、文字列の一致の拒否は外せる。PR #127 のレビュー）。
#
# - 許すのは、GitHub の読み取り（pr list・view・diff・checks、run list・view、issue list・view）と、
#   Issue への書き込み（issue create・comment・close・reopen）だけ
# - 対象のリポジトリは ZERO_AUDIT_GH_REPO（既定 taiki510/ZERO）に固定する。-R・--repo は拒む
# - ファイルの中身を本文にする書き方（-F・--body-file）と、ブラウザを開く書き方（-w・--web）は拒む。
#   1文字のオプションをまとめた形（-wF<パス> など）も拒む
#
# 使い方：gh の代わりに書く（例：scripts/host/audit-gh.sh issue list --label audit-finding --json number,title）
# 終了コード：拒んだら 2。通したら gh の終了コード
set -uo pipefail

refuse() { echo "audit-gh.sh：$*（監視役には許していない操作です。ADR-0017）" >&2; exit 2; }

(( $# >= 2 )) || refuse "サブコマンドがない"
case "$1 $2" in
  "pr list"|"pr view"|"pr diff"|"pr checks"|"run list"|"run view") ;;
  "issue list"|"issue view"|"issue create"|"issue comment"|"issue close"|"issue reopen") ;;
  *) refuse "gh $1 $2" ;;
esac

for arg in "${@:3}"; do
  case "$arg" in
    --repo|--repo=*|--body-file|--body-file=*|--web) refuse "${arg%%=*}" ;;
  esac
  # 1文字のオプション（まとめた形を含む）に R・F・w があれば拒む。値として渡す本文が「-」で始まることは
  # あるが、「-」の直後に英字が続く本文はまれで、拒んでも閉じる側に倒れるだけ
  if [[ "$arg" =~ ^-[A-Za-z] && "$arg" =~ ^-[A-Za-z]*[RFw] ]]; then
    refuse "$arg"
  fi
done

export GH_REPO="${ZERO_AUDIT_GH_REPO:-taiki510/ZERO}"
exec gh "$@"
