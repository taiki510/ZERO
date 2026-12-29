#!/usr/bin/env bash
# CI のブラウザの通し試験（web/e2e/*.e2e.ts）を6つの組に分け、指定した組だけを流す（#1179・#1435）。関門のファイル（scripts/protected-paths.regex）。
# ci.yml の e2e のジョブ（マトリクス part: [1, 2, 3, 4, 5, 6]）の「通し試験」の手順が、組の番号を渡して呼ぶ。手元では scripts/dev-app.sh e2e を使う。
# 使い方：scripts/ci-e2e-tests.sh <組の番号>（先に scripts/dev-app.sh deps と up を済ませておく）
#
# 分け方：Playwright の --shard=<組>/<組の数>。試験のファイルを名前の順に並べ、件数がほぼ同じになるところで区切る（1つのファイルは分かれない）。
# 試験のファイルを足しても、一覧の手直しは要らない。
# 件数で分けるので、組の時間はそろわない。組の数は、CI の記録のファイルごとの時間を足し直して、いちばん重い組で選ぶ（#1435：4組では、重い組がほとんど短くならない）。
# 組の数を変えるときは、下の parts、ci.yml のマトリクスとジョブの名前を合わせる
# （scripts/test-ci-e2e-tests.sh が合っているかを見る）。
#
# 試験を流す前に、全件と、すべての組の一覧を取り、組を合わせたものが全件と1行も違わないことと、web/e2e の *.e2e.ts がすべて
# 全件の一覧に出ることを確かめる。一覧を取れない・読めない・空・足りない・重なるときは、試験を流さずに失敗で返す。
# 流した後は、通った件数と飛ばした件数の和が一覧と同じことを確かめる。試験の失敗は、その終了コードのまま返す。
# ここで分からないのは「ジョブがそれぞれ別の組を流したか」で、scripts/test-ci-e2e-tests.sh が ci.yml からここまでのつなぎ目を確かめる。
# 終了コード：0（通過）、2（使い方の誤り）、1（一覧・件数の確かめで失敗）、ほかは通し試験の終了コード
set -euo pipefail
cd "$(dirname "$0")/.."

parts=6

part="${1:-}"
if (( $# != 1 )) || ! [[ "$part" =~ ^[1-9]$ ]] || (( part > parts )); then
  echo "使い方: $0 <組の番号（1〜${parts}）>（今は「$*」）" >&2
  exit 2
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

fail() {
  echo "::error::ci-e2e-tests: $1（組${part}。#1179）"
  [[ -z "${GITHUB_STEP_SUMMARY:-}" ]] || echo "### 通し試験 組${part}：$1（#1179）" >>"$GITHUB_STEP_SUMMARY"
  exit 1
}

# 色の指定と CR を除く
plain() { sed -E $'s/\x1b\\[[0-9;]*m//g; s/\r$//' "$1"; }

# list_tests <名前> [--shard=…]：試験を動かさずに一覧を取り、並べ替えて $work/<名前>.names に書く
list_tests() {
  local name="$1" rc=0 declared count
  shift
  scripts/dev-app.sh e2e --list "$@" >"$work/$name.out" 2>&1 || rc=$?
  if (( rc != 0 )); then
    cat "$work/$name.out"
    fail "試験の一覧（$name）を取れない（終了コード $rc）。試験は流していない"
  fi
  plain "$work/$name.out" >"$work/$name.txt"
  # 試験の行は「  [chromium] › <ファイル>:<行>:<桁> › <名前>」。最後の「Total: N tests in M files」の数と合わせ、出力の形が変わったら落とす
  sed -nE 's/^ +(\[[^]]+\] › .*)$/\1/p' "$work/$name.txt" | LC_ALL=C sort >"$work/$name.names"
  declared="$(sed -nE 's/^Total: ([0-9]+) tests? in [0-9]+ files?$/\1/p' "$work/$name.txt" | tail -n1)"
  count="$(wc -l <"$work/$name.names")"
  if [[ -z "$declared" ]]; then
    tail -n 20 "$work/$name.txt"
    fail "試験の一覧（$name）に件数の行（Total: N tests）がない（出力の形が変わった）。試験は流していない"
  fi
  (( count == declared )) || fail "試験の一覧（$name）を読めない（読めた行 $count、件数の行 $declared）。試験は流していない"
  (( count > 0 )) || fail "試験の一覧（$name）が空。試験は流していない"
}

echo "== 試験の一覧の突き合わせ（全件と、組1〜組${parts}の合計） =="
list_tests all
part_files=()
counts=()
for ((p = 1; p <= parts; p++)); do
  list_tests "part$p" "--shard=$p/$parts"
  part_files+=("$work/part$p.names")
  counts+=("$(wc -l <"$work/part$p.names")")
done
all_count="$(wc -l <"$work/all.names")"
breakdown=""
for ((p = 1; p <= parts; p++)); do breakdown+="、組$p ${counts[p - 1]}"; done
echo "全件 ${all_count}${breakdown}"
LC_ALL=C sort "${part_files[@]}" >"$work/joined.names"
if ! cmp -s "$work/all.names" "$work/joined.names"; then
  LC_ALL=C comm -23 "$work/all.names" "$work/joined.names" >"$work/missing"
  LC_ALL=C comm -13 "$work/all.names" "$work/joined.names" >"$work/extra"
  echo "どの組でも流れない試験（先頭20件）："; head -n 20 "$work/missing"
  echo "2つ以上の組に入る試験・全件にない試験（先頭20件）："; head -n 20 "$work/extra"
  fail "すべての組を合わせたものが全件と違う（足りない $(wc -l <"$work/missing") 件、余分 $(wc -l <"$work/extra") 件）。試験は流していない"
fi
# 全件の一覧も Playwright の設定（web/playwright.config.ts）で決まるので、設定で外されたファイルがないかを、ファイルの側から確かめる
(cd web/e2e && find . -name '*.e2e.ts' -type f | sed 's#^\./##') | LC_ALL=C sort >"$work/files.repo"
sed -E 's/^\[[^]]+\] › ([^:]+):.*$/\1/' "$work/all.names" | LC_ALL=C sort -u >"$work/files.listed"
if ! cmp -s "$work/files.repo" "$work/files.listed"; then
  LC_ALL=C comm -3 "$work/files.repo" "$work/files.listed"
  fail "web/e2e の試験のファイルと、一覧に出たファイルが違う（上のファイル）。試験は流していない"
fi

expected=${counts[part - 1]}
echo "== 組${part} の試験を流す（${expected}件） =="
run_rc=0
scripts/dev-app.sh e2e "--shard=$part/$parts" 2>&1 | tee "$work/run.out" || run_rc=$?

# 最後のまとめの数（「  84 passed (12.3m)」「  1 skipped」）
number_of() { plain "$work/run.out" | sed -nE "s/^ +([0-9]+) $1( \(.*\))?\$/\\1/p" | tail -n1; }
passed="$(number_of passed)"
skipped="$(number_of skipped)"
skipped="${skipped:-0}"
result="通過"
(( run_rc == 0 )) || result="失敗（終了コード ${run_rc}）"
if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  {
    echo "### 通し試験 組${part}：${result}"
    echo
    echo "| この組の一覧の件数 | 通った件数 | 飛ばした件数 | 組の内訳 |"
    echo "| --- | --- | --- | --- |"
    echo "| $expected | ${passed:-読めない} | $skipped | 全件 ${all_count}${breakdown} |"
  } >>"$GITHUB_STEP_SUMMARY"
fi
echo "組${part}：${result}。通った件数 ${passed:-読めない}（一覧 ${expected}）、飛ばした件数 ${skipped}"
(( run_rc == 0 )) || exit "$run_rc"
[[ -n "$passed" ]] || fail "通った件数を、まとめから読めない（出力の形が変わった）"
(( passed + skipped == expected )) || fail "流れた件数（通った ${passed}、飛ばした ${skipped}）が一覧（${expected}）と違う"
(( skipped == 0 )) || echo "::warning::ci-e2e-tests: 飛ばした試験が ${skipped} 件ある（組${part}。#1179）"
