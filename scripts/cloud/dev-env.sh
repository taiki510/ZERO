#!/usr/bin/env bash
# クラウドのセッション（Anthropic のクラウドで動く Claude Code。CLAUDE_CODE_REMOTE=true）で、scripts/verify.sh を流せる
# ようにする（#681）。担当のセッションの中継役が、担当を起こす前に流す（.claude/skills/pm-cycle/cloud-worker.md）。
# 何度流してもよい（済んでいることは飛ばす）。
#   1. dockerd を起こす。環境の準備のスクリプトで起こしたものは作り置き（ファイルの写し）に残らず、Bash の道具の背景で
#      起こすと背景の上限で止められる（DB ごと落ちる）ので、setsid で切り離して起こす。DB は verify.sh が起こす。
#   2. Node の版を web/.node-version に合わせる。ZERO env の準備のスクリプトが入れた Node（/usr/local/bin）より、
#      もとからある Node 22（/opt/node22/bin）が PATH で先に見つかるため、Node 22 の入口を入れた Node に向ける。
#      このセッションの使い捨ての仮想マシンの中だけの変更。準備のスクリプトで同じことをすれば、ここでは何もしない
#      （docs/process/host-setup.md の「クラウドの環境（ZERO env）」）。
# 仮想マシン・オーナーの端末では何もしない。
set -uo pipefail
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] || { echo "クラウドのセッションではないので、何もしません。"; exit 0; }
root="$(cd "$(dirname "$0")/../.." && pwd)"
bad=0

# 1. dockerd
if ! command -v docker >/dev/null 2>&1; then
  echo "docker がありません（ZERO env の準備のスクリプトを確かめてください）。" >&2; bad=1
elif docker info >/dev/null 2>&1; then
  echo "dockerd は動いています。"
else
  setsid nohup dockerd >/tmp/dockerd.log 2>&1 </dev/null &
  for _ in $(seq 60); do docker info >/dev/null 2>&1 && break; sleep 1; done
  if docker info >/dev/null 2>&1; then echo "dockerd を起こしました（記録は /tmp/dockerd.log）。"
  else echo "dockerd を起こせませんでした（/tmp/dockerd.log を見てください）。" >&2; bad=1; fi
fi

# 2. Node の版
want="$(tr -dc '0-9' <"$root/web/.node-version" 2>/dev/null)"
major() { "$1" -v 2>/dev/null | sed -n 's/^v\([0-9]*\).*/\1/p'; }
have="$(major node)"
if [[ -z "$want" ]]; then
  echo "web/.node-version を読めません。" >&2; bad=1
elif [[ "$have" == "$want" ]]; then
  echo "Node は $want です。"
elif [[ "$(major /usr/local/bin/node)" == "$want" && "$(command -v node)" == /opt/node22/bin/node ]]; then
  for b in node npm npx; do
    [[ -e "/usr/local/bin/$b" ]] && ln -sfn "/usr/local/bin/$b" "/opt/node22/bin/$b"
  done
  echo "PATH で先に見つかる Node $have（/opt/node22/bin）の入口を、Node $want（/usr/local/bin）に向けました。"
  [[ "$(major node)" == "$want" ]] || { echo "Node の版を合わせられませんでした。" >&2; bad=1; }
else
  echo "Node の版が合いません（求める版 $want、使われる版 ${have:-なし}：$(command -v node)）。" >&2; bad=1
fi
exit "$bad"
