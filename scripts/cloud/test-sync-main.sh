#!/usr/bin/env bash
# クラウドのセッションの作業コピーを最新の origin の main にそろえるスクリプト（scripts/cloud/sync-main.sh。#791）の試験。
# 使い捨ての origin と、そこから浅く取った作業コピーで、クラウドのセッションの始まり方（作り置きの古い main に、後から
# 浅く取った origin/main。履歴がつながらず `git pull --ff-only` が失敗する）を作って確かめる。
#   - 古い main で始まった作業コピーが、最新の origin の main にそろうこと（main 以外のブランチで始まったときも）
#   - 書きかけ（コミットしていない変更、追跡していないファイル、origin の main にない手元のコミット、rebase の途中）が
#     あれば、何も変えずに止まること（PM の周の記録だけの手元のコミットも消さない）
#   - origin に届かないとき・クラウドのセッションでないときは、何も変えないこと
# 通信は使わない（origin は使い捨てのフォルダ）。
# 使い方：scripts/cloud/test-sync-main.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp/home"
mkdir -p "$HOME"
export CLAUDE_CODE_REMOTE=true
unset CLAUDE_PROJECT_DIR
export GIT_CONFIG_NOSYSTEM=1 GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.invalid GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.invalid
git config --global init.defaultBranch main
git config --global protocol.file.allow always
s="$root/scripts/cloud/sync-main.sh"
rec="$HOME/.local/state/zero/cloud/main-sync"

fails=0
pass() { echo "  通過：$1"; }
fail() { echo "  失敗：$1" >&2; fails=$((fails + 1)); }

# origin（使い捨て）。commits <数>：main に記録のコミットを足す
git init -q "$tmp/origin"
commits() { local i; for ((i = 0; i < $1; i++)); do echo "$RANDOM $i" >>"$tmp/origin/docs.txt"; git -C "$tmp/origin" add docs.txt; git -C "$tmp/origin" commit -qm "記録 $i"; done; }
commits 30
old_main="$(git -C "$tmp/origin" rev-parse main)"
git -C "$tmp/origin" branch -q old-main "$old_main"   # 作り置きの古い main（浅く取る元）

# 作業コピー：クラウドのセッションのように、古い main を浅く取り、origin が進んだ後に origin/main だけを浅く取り直す。
# make_work <名前>
make_work() {
  local w="$tmp/$1"
  rm -rf "$w"
  git clone -q --depth 5 --branch old-main "file://$tmp/origin" "$w"
  git -C "$w" branch -q -m old-main main
  git -C "$w" config remote.origin.fetch "+refs/heads/*:refs/remotes/origin/*"
  git -C "$w" fetch -q --depth 5 origin +refs/heads/main:refs/remotes/origin/main
  git -C "$w" branch -q --set-upstream-to=origin/main main
  W="$w"
}
run() { rc=0; out="$(ZERO_SYNC_REPO="$W" "$s" 2>&1)" || rc=$?; }
rget() { sed -n "s/^$1=//p" "$rec" 2>/dev/null; }

commits 80
new_main="$(git -C "$tmp/origin" rev-parse main)"

echo "== 古い main で始まった作業コピー"
make_work w1
if git -C "$W" merge-base --is-ancestor main origin/main 2>/dev/null || git -C "$W" pull -q --ff-only origin main >/dev/null 2>&1; then
  fail "前提：古い main と浅く取った origin/main の履歴がつながってしまい、クラウドの始まり方を作れていない"
else
  pass "前提：浅い作業コピーで、古い main から git pull --ff-only が失敗する（クラウドの始まり方）"
fi
commits 3   # 浅く取った後に origin がさらに進んでも、取り直してそろえる
new_main="$(git -C "$tmp/origin" rev-parse main)"
run
[[ $rc == 0 && "$(git -C "$W" rev-parse HEAD)" == "$new_main" && "$(git -C "$W" symbolic-ref --short HEAD)" == main ]] \
  && pass "最新の origin の main にそろえて、main に切り替える" || fail "そろえる（$rc：$out）"
[[ "$(git -C "$W" rev-parse '@{upstream}' 2>/dev/null)" == "$new_main" ]] && pass "main は origin/main を追う" || fail "追う先"
[[ "$(rget result)" == synced && "$(rget main)" == "$new_main" && "$(rget before)" == "$old_main" ]] \
  && pass "そろえたことと、そろえた後の main・もとのコミットを記録に残す" || fail "記録（$(cat "$rec" 2>/dev/null)）"
[[ "$out" == *"${new_main:0:12}"* ]] && pass "そろえた後の main のコミットを出力に出す" || fail "出力（$out）"
run
[[ $rc == 0 && "$(git -C "$W" rev-parse HEAD)" == "$new_main" ]] && pass "もとからそろっていれば、そのまま 0 で終える" || fail "2回目（$rc：$out）"

echo "== main 以外のブランチで始まった作業コピー"
make_work w2
git -C "$W" switch -q -c claude/session-branch
run
[[ $rc == 0 && "$(git -C "$W" rev-parse HEAD)" == "$new_main" && "$(git -C "$W" symbolic-ref --short HEAD)" == main ]] \
  && pass "main に切り替えてそろえる" || fail "ほかのブランチから（$rc：$out）"
[[ "$(git -C "$W" rev-parse claude/session-branch)" == "$old_main" ]] && pass "もとのブランチは消さない" || fail "もとのブランチ"

# 止まることの確かめ。stopped <説明> <終了コード>：HEAD・ブランチ・main・ファイルが変わっていないこと
snapshot() { printf '%s %s %s\n' "$(git -C "$W" rev-parse HEAD)" "$(git -C "$W" symbolic-ref -q --short HEAD || echo detached)" "$(git -C "$W" rev-parse -q --verify refs/heads/main || echo none)"; git -C "$W" status --porcelain=v1 --untracked-files=all; cat "$W/docs.txt" "$W"/*.local 2>/dev/null || true; }
stopped() {
  local want="${2:-3}"
  before_snap="$(snapshot)"; run
  if [[ $rc == "$want" && "$(snapshot)" == "$before_snap" ]]; then pass "$1：何も変えずに止まる（終了コード $want）"; else fail "$1（$rc：$out）"; fi
}

echo "== 書きかけがあるとき"
make_work w3
echo "書きかけ" >>"$W/docs.txt"
stopped "コミットしていない変更"
[[ "$(rget result)" == stopped && "$out" == *"コミットしていない変更"* ]] && pass "止まった理由を出し、記録に残す" || fail "止まった理由（$out：$(cat "$rec")）"
git -C "$W" add docs.txt
stopped "ステージした変更"

make_work w4
echo "メモ" >"$W/note.local"
stopped "追跡していないファイル"

make_work w5
mkdir -p "$W/docs/status"; echo "| 記録 |" >"$W/docs/status/cycle-log.md"
git -C "$W" add docs/status/cycle-log.md; git -C "$W" commit -qm "記録：PM の周"
mine="$(git -C "$W" rev-parse HEAD)"
stopped "手元の main に origin の main にないコミット（PM の周の記録だけでも）"
[[ "$(git -C "$W" rev-parse main)" == "$mine" && "$out" == *"origin の main にないコミット"* ]] && pass "記録のコミットを消さない" || fail "記録のコミット（$out）"

make_work w6
git -C "$W" switch -q -c infra/1-x; echo x >"$W/x.txt"; git -C "$W" add x.txt; git -C "$W" commit -qm "作業"
stopped "今のブランチに origin の main にないコミット"

make_work w7
git -C "$W" switch -q -c claude/s
git -C "$W" switch -q main; echo y >"$W/y.txt"; git -C "$W" add y.txt; git -C "$W" commit -qm "手元だけ"; git -C "$W" switch -q claude/s
stopped "今のブランチは古い main でも、手元の main に origin の main にないコミット"
[[ "$out" == *"手元の main"* ]] && pass "どちらのコミットかを出す" || fail "どちら（$out）"

make_work w8
mkdir -p "$W/.git/rebase-merge"
stopped "rebase の途中"
rmdir "$W/.git/rebase-merge"

echo "== そろえられないとき"
make_work w9
git -C "$W" remote set-url origin "file://$tmp/no-such-origin"
stopped "origin に届かない" 4
[[ "$(rget result)" == failed ]] && pass "そろえられなかったことを記録に残す" || fail "失敗の記録（$(cat "$rec")）"

make_work w10
before_snap="$(snapshot)"; rc=0; out="$(CLAUDE_CODE_REMOTE= ZERO_SYNC_REPO="$W" "$s" 2>&1)" || rc=$?
[[ $rc == 4 && "$(snapshot)" == "$before_snap" ]] && pass "クラウドのセッションでなければ何もしない" || fail "クラウドでない（$rc：$out）"

echo "== 作業コピーのフックを動かさない"
make_work w11
mkdir -p "$W/.git/hooks"
printf '#!/bin/sh\ntouch "%s"\n' "$tmp/hook-ran" >"$W/.git/hooks/post-checkout"; chmod +x "$W/.git/hooks/post-checkout"
run
[[ $rc == 0 && ! -e "$tmp/hook-ran" ]] && pass "post-checkout のフックを動かさない" || fail "フック（$rc）"

if ((fails > 0)); then echo "失敗：$fails 件" >&2; exit 1; fi
echo "すべて通りました。"
