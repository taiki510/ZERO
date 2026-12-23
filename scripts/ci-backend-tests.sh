#!/usr/bin/env bash
# CI のバックエンドの試験を2つの組に分け、指定した組だけを流す（#947。設計は docs/specs/ci-backend-test-split.md）。
# ci.yml の backend のジョブ（マトリクス part: [1, 2]）の「テスト」の手順が、組の番号を渡して呼ぶ。手元の verify.sh は使わない（流す試験を変更から選ぶ。#1031）。
# 使い方：scripts/ci-backend-tests.sh <1|2>（先に dotnet build -c Release を済ませておく。テスト用DBは ZERO_TEST_DB）
#
# 分け方：組1は下の一覧の名前空間、組2はその否定（残りの全部）。組2は一覧を持たないので、新しい名前空間も、一覧の打ち間違いも、
# 組2で流れるだけで抜けない。組の時間の差が2割を超えて続いたら、名前空間を1つ移す（設計の 3.8）。
#
# 試験を流す前に、全件・組1・組2の一覧を取り、組1と組2を合わせたものが全件と1行も違わないことを確かめる（同じ名前の重複も数える）。
# 一覧を取れない・読めない・空・足りない・重なるときは、試験を流さずに失敗で返す。流れた件数が一覧より少なければ、
# --minimum-expected-tests により失敗（終了コード9）になる。試験の失敗は dotnet の終了コードのまま返す。
# ここで分からないのは「2つのジョブが別々の組を流したか」で、scripts/test-ci-backend-tests.sh が ci.yml からここまでのつなぎ目を確かめる。
# 終了コード：0（通過）、2（使い方の誤り）、1（一覧の確かめで失敗）、ほかは dotnet test の終了コード
set -euo pipefail
cd "$(dirname "$0")/.."

# 組1の名前空間（Zero.Api.Tests. の下）。下の名前空間も含める。ここだけに書く
part1_namespaces=(Orders BillingLink Reception Records)

part="${1:-}"
if (( $# != 1 )) || ! [[ "$part" =~ ^[12]$ ]]; then
  echo "使い方: $0 <組の番号（1 か 2）>（今は「$*」）" >&2
  exit 2
fi

# まとめの行を読むため、dotnet の文を英語にそろえる（端末の言語で文が変わる）
export DOTNET_CLI_UI_LANGUAGE=en

names=()
for ns in "${part1_namespaces[@]}"; do
  # --filter-namespace は下の名前空間を含まないので、.* も書く
  names+=("Zero.Api.Tests.$ns" "Zero.Api.Tests.$ns.*")
done
# 一覧を取るときと流すときで、同じ変数を使う
part1_filter=(--filter-namespace "${names[@]}")
part2_filter=(--filter-not-namespace "${names[@]}")

work="$(mktemp -d)"
sentinel=""
cleanup() {
  [[ -z "$sentinel" ]] || kill "$sentinel" 2>/dev/null || true
  rm -rf "$work"
}
trap cleanup EXIT

fail() {
  echo "::error::ci-backend-tests: $1（組${part}。試験は流していない。#947）"
  [[ -z "${GITHUB_STEP_SUMMARY:-}" ]] || echo "### バックエンドの試験 組${part}：$1。試験は流していない（#947）" >>"$GITHUB_STEP_SUMMARY"
  exit 1
}

# 色の指定と CR を除く
plain() { sed -E $'s/\x1b\\[[0-9;]*m//g; s/\r$//' "$1"; }

# list_tests <名前> [絞り込み…]：試験を動かさずに一覧を取り、表示名を並べ替えて $work/<名前>.names に書く
list_tests() {
  local name="$1" rc=0 declared count
  shift
  dotnet test --no-build -c Release --list-tests "$@" >"$work/$name.out" 2>&1 || rc=$?
  if (( rc != 0 )); then
    cat "$work/$name.out"
    fail "試験の一覧（$name）を取れない（dotnet の終了コード $rc）"
  fi
  plain "$work/$name.out" >"$work/$name.txt"
  # 表示名の行は字下げした行。最後の「Discovered N tests.」の数と合わせ、出力の形が変わったら落とす
  sed -nE 's/^ {2,}([^ ].*)$/\1/p' "$work/$name.txt" | LC_ALL=C sort >"$work/$name.names"
  declared="$(sed -nE 's/^Discovered ([0-9]+) tests\.$/\1/p' "$work/$name.txt" | tail -n1)"
  count="$(wc -l <"$work/$name.names")"
  if [[ -z "$declared" ]]; then
    tail -n 20 "$work/$name.txt"
    fail "試験の一覧（$name）に件数の行（Discovered N tests.）がない（出力の形が変わった）"
  fi
  (( count == declared )) || fail "試験の一覧（$name）を読めない（読めた行 $count、件数の行 $declared）"
  (( count > 0 )) || fail "試験の一覧（$name）が空"
}

echo "== 試験の一覧の突き合わせ（全件と、組1＋組2） =="
list_tests all
list_tests part1 "${part1_filter[@]}"
list_tests part2 "${part2_filter[@]}"
LC_ALL=C sort "$work/part1.names" "$work/part2.names" >"$work/both.names"
all_count="$(wc -l <"$work/all.names")"
part1_count="$(wc -l <"$work/part1.names")"
part2_count="$(wc -l <"$work/part2.names")"
echo "全件 $all_count、組1 $part1_count、組2 $part2_count"
if ! cmp -s "$work/all.names" "$work/both.names"; then
  LC_ALL=C comm -23 "$work/all.names" "$work/both.names" >"$work/missing"
  LC_ALL=C comm -13 "$work/all.names" "$work/both.names" >"$work/extra"
  echo "どちらの組でも流れない試験（先頭20件）："; head -n 20 "$work/missing"
  echo "両方の組に入る試験・全件にない試験（先頭20件）："; head -n 20 "$work/extra"
  fail "組1と組2を合わせたものが全件と違う（足りない $(wc -l <"$work/missing") 件、余分 $(wc -l <"$work/extra") 件）"
fi

if [[ "$part" == 1 ]]; then
  filter=("${part1_filter[@]}"); expected=$part1_count
else
  filter=("${part2_filter[@]}"); expected=$part2_count
fi

echo "== 組${part} の試験を流す（${expected}件） =="
# 流れた件数を読むために出力をファイルにも残す。パイプ（tee）にしないのは、dotnet が裏に残すプロセスが口を持ち続けると
# 終わりを待ち続けうるため（verify.sh のビルドと同じ理由）。tail は、目印のプロセス（sentinel）が消えると残りを出し切って終わる
: >"$work/run.out"
sleep infinity &
sentinel=$!
tail -n +1 -s 0.5 -f --pid="$sentinel" "$work/run.out" &
tail_pid=$!
run_rc=0
dotnet test --no-build -c Release "${filter[@]}" --minimum-expected-tests "$expected" >"$work/run.out" 2>&1 || run_rc=$?
kill "$sentinel" 2>/dev/null || true
wait "$tail_pid" || true
sentinel=""

# 最後のまとめ（Test run summary）の数。total は飛ばした分を含む（--minimum-expected-tests も飛ばした分を数えるので、飛ばしただけでは落ちない）。
# 読めなくても件数は上の --minimum-expected-tests が守るので、落とさずに警告する
plain "$work/run.out" | sed -n '/^Test run summary:/,$p' >"$work/summary"
number_of() { sed -nE "s/^ +$1: ([0-9]+)\$/\\1/p" "$work/summary" | tail -n1; }
total="$(number_of total)"
skipped="$(number_of skipped)"
result="通過"
(( run_rc == 0 )) || result="失敗（dotnet の終了コード ${run_rc}）"
if [[ -z "$total" || -z "$skipped" ]]; then
  echo "::warning::ci-backend-tests: 流れた件数・飛ばした件数を、まとめから読めない（組${part}。出力の形が変わった。#947）"
elif (( skipped != 0 )); then
  echo "::warning::ci-backend-tests: 飛ばした試験が ${skipped} 件ある（組${part}。#947）"
fi
if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  {
    echo "### バックエンドの試験 組${part}：${result}"
    echo
    echo "| 全件 | 組1 | 組2 | この組で流れた件数（飛ばした分を含む） | うち飛ばした件数 |"
    echo "| --- | --- | --- | --- | --- |"
    echo "| $all_count | $part1_count | $part2_count | ${total:-読めない} | ${skipped:-読めない} |"
  } >>"$GITHUB_STEP_SUMMARY"
fi
echo "組${part}：${result}。流れた件数 ${total:-読めない}（飛ばした分を含む。一覧 ${expected}）、うち飛ばした件数 ${skipped:-読めない}"
exit "$run_rc"
