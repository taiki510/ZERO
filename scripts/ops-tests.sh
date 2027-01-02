#!/usr/bin/env bash
# 運用のスクリプトとフックの試験を、まとめて流す（#1031。設計は docs/specs/ci-verify-dedup.md の5）。CI の ops-scripts のジョブと、
# 手元の scripts/verify.sh が使う。試験の一覧はここだけに書く。関門のファイル（scripts/protected-paths.regex）。
#
# 同時に2本まで流す（ZERO_OPS_TESTS_PARALLEL で変えられる）。多くは実際の時間を待つ試験で、CPU はほとんど使わない。最も長い1本
# （連続運転の試験、約10分）と残りの合計（約9分）が同じくらいなので、2本で足りる。どの試験も、自分の一時フォルダとホームの中で動く。
# 1つ落ちても、残りは最後まで流す。出力は試験ごとにまとめて出す。
#
# 使い方：scripts/ops-tests.sh [--local]
#   --local  手元の検査の分だけ（下の一覧で both のもの）。時間のかかるもの・専用の道具が要るもの（ci）は、CIだけで流す
# 終了コード：すべて通れば 0、1つでも通らなければ 1、使い方・一覧の誤りは 2
set -uo pipefail
cd "$(dirname "$0")/.." || exit 2

# <流す場所：ci か both>|<試験>|<何を確かめるか>。長いものから並べる（後に残すと、全体が延びる）
tests='
ci|scripts/host/test-pm-loop.sh|連続運転（pm-loop.sh・pm-cycle.sh・usage-check.sh。偽の claude で）
ci|scripts/host/test-agents.sh|別のプロセスの担当（scripts/agents.sh と関わるフック。ADR-0025）
both|.claude/hooks/test-guard-pm-actions.sh|取り込み前の検査とフック（偽の gh で）
both|scripts/test-check-image-pins.sh|コンテナイメージの固定（検査そのものの試験と、ワークフローと compose.yaml の一致）
both|scripts/test-release.sh|リリースのひとまとまりと、部品表の脆弱性の確かめ（偽の docker で。#1628）
both|scripts/test-ci-backend-tests.sh|バックエンドの試験を組に分けるスクリプトと ci.yml のつなぎ目（#947・#1054）
both|scripts/test-ci-e2e-tests.sh|ブラウザの通し試験を組に分けるスクリプトと ci.yml のつなぎ目（#1179）
ci|scripts/host/test-cloud-wake.sh|仮想マシンの起こし役（#691）
both|scripts/test-heavy-slot.sh|重い試験の同時実行の上限（使い捨ての枠の置き場で。#638）
both|scripts/test-dev-app.sh|作業コピーごとのアプリの起動（偽の docker と、重ね合わせた compose の構成）
both|scripts/test-gate-guard.sh|関門の変更検知（使い捨てのリポジトリで）
both|scripts/test-ci-select-jobs.sh|PRのCIで流すジョブの選び方と、試験が読むファイルとの突き合わせ（#620）
both|scripts/test-ci-main-jobs.sh|main のCIで流すジョブの選び方（偽の gh で。#1031）
both|scripts/test-verify-scope.sh|手元の検査で流すものの選び方（#1031）
both|scripts/test-ops-tests.sh|このスクリプト（全部流れること、落ちたら落ちること、一覧の漏れ。#1031）
ci|scripts/host/test-stall-watch.sh|連続運転の止まりの知らせ（#277）
ci|scripts/host/test-claude-transport.py|作業 VM と Claude Code の実行環境の SSH 通信
both|scripts/host/test-cleanup-leftovers.sh|作業 VM の残りものの片付け（偽の docker で。#812）
both|scripts/host/test-install-storage-limits.sh|実行 VM の会話記録の保存期間とログの上限（偽の systemctl で。#1446）
both|scripts/test-ticket-metrics.sh|チケットごとの総量の記録（#276）
both|scripts/test-pm-status.sh|PMの周の初めの状況確認
both|scripts/test-read-thread.sh|Issue・PR を共同作業者の書き込みだけに絞って読む（#1060）
both|scripts/cloud/test-gh-rest.sh|クラウドのセッションで使う gh の代わり（#675）
both|scripts/test-album-merge.sh|組に分けて撮った撮影集を1つにまとめる手順（#1179）
both|scripts/test-album-publish.sh|撮影集を置き場に置く手順（使い捨ての送り先で。#665）
both|scripts/cloud/test-cloud-hooks.sh|クラウドの PM の周と担当のフック（#677）
both|scripts/cloud/test-cloud-verify.sh|クラウドのセッションで verify を環境の理由で落とさない仕組み（#747）
both|scripts/cloud/test-session-usage.sh|PM の周の使用量の数え方（#746）
both|scripts/cloud/test-sync-main.sh|クラウドの作業コピーを最新の main にそろえる（#791）
both|.claude/hooks/test-guard-credentials.sh|トークンを外へ送らせない設定とフック
both|.claude/hooks/test-agent-role.sh|役割ごとの関門のフック（#676）
ci|.claude/hooks/test-old-bash.sh|フックを古い bash（macOS 標準の 3.2）で試す（#232）
'

local_only=false
case "$#:${1:-}" in
  0:) ;;
  1:--local) local_only=true ;;
  *) echo "使い方: $0 [--local]" >&2; exit 2 ;;
esac
parallel="${ZERO_OPS_TESTS_PARALLEL:-2}"
[[ "$parallel" =~ ^[1-9]$ ]] || { echo "ops-tests: ZERO_OPS_TESTS_PARALLEL は 1〜9（今は「$parallel」）" >&2; exit 2; }

paths=(); descs=()
while IFS='|' read -r where path desc; do
  [[ -n "$where" ]] || continue
  [[ -x "$path" ]] || { echo "ops-tests: 一覧の試験がないか、実行できない：$path" >&2; exit 2; }
  if [[ "$local_only" == false || "$where" == both ]]; then paths+=("$path"); descs+=("$desc"); fi
done <<<"$tests"
(( ${#paths[@]} > 0 )) || { echo "ops-tests: 流す試験がない" >&2; exit 2; }

work="$(mktemp -d)"
declare -A running=()   # プロセスID → 番号
stop_all() { local p; for p in "${!running[@]}"; do pkill -TERM -P "$p" 2>/dev/null; kill "$p" 2>/dev/null; done; }
trap 'rm -rf "$work"' EXIT
trap 'stop_all; exit 143' INT TERM

group() { [[ "${GITHUB_ACTIONS:-}" == true ]] && echo "::group::$1" || printf '\n== %s ==\n' "$1"; }
failed=(); started=(); table=""; ran=0
start_all=$SECONDS
# finish：どれか1つが終わるのを待ち、その出力を出す
finish() {
  local pid="" rc=0 i took mark=通過
  wait -n -p pid "${!running[@]}" || rc=$?
  i="${running[$pid]}"; unset "running[$pid]"
  took=$((SECONDS - started[i])); ran=$((ran + 1))
  (( rc == 0 )) || { mark="失敗（終了コード $rc）"; failed+=("${paths[i]}"); }
  group "$mark ${took}秒：${descs[i]}（${paths[i]}）"
  cat "$work/$i.out"
  [[ "${GITHUB_ACTIONS:-}" != true ]] || echo "::endgroup::"
  (( rc == 0 )) || [[ "${GITHUB_ACTIONS:-}" != true ]] || echo "::error::${paths[i]} が失敗した（${descs[i]}）"
  table+="| $mark | $took | \`${paths[i]}\` |"$'\n'
}
for i in "${!paths[@]}"; do
  while (( ${#running[@]} >= parallel )); do finish; done
  started[i]=$SECONDS
  "${paths[i]}" >"$work/$i.out" 2>&1 </dev/null &
  running[$!]=$i
done
while (( ${#running[@]} > 0 )); do finish; done

if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  printf '### 運用のスクリプトの試験（%s本、全体で%s秒）\n\n| 結果 | 秒 | 試験 |\n| --- | --- | --- |\n%s' "$ran" "$((SECONDS - start_all))" "$table" >>"$GITHUB_STEP_SUMMARY"
fi
echo
echo "ops-tests: ${ran}本のうち失敗 ${#failed[@]}本（同時に${parallel}本、全体で$((SECONDS - start_all))秒）"
(( ran == ${#paths[@]} )) || { echo "ops-tests: 流れた本数（$ran）が一覧（${#paths[@]}）と違う" >&2; exit 1; }
if (( ${#failed[@]} > 0 )); then printf '  失敗：%s\n' "${failed[@]}"; exit 1; fi
