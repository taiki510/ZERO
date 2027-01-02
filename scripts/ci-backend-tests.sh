#!/usr/bin/env bash
# CI のバックエンドの試験を14の組に分け、指定した組だけを流す（#947・#1054・#1258・#1684。設計は docs/specs/ci-backend-test-split.md）。
# ci.yml の backend のジョブ（マトリクス part: [1, …, 14]）の「テスト」の手順が、組の番号を渡して呼ぶ。手元の verify.sh は使わない（流す試験を変更から選ぶ。#1031）。
# 使い方：scripts/ci-backend-tests.sh <組の番号>（先に dotnet build -c Release を済ませておく。テスト用DBは ZERO_TEST_DB）
#
# 分け方：最後の組のほかは下の一覧（part_classes）に当たるクラス、最後の組はその全部の否定（残りの全部）。最後の組は一覧を持たないので、
# 新しい名前空間も、一覧の打ち間違いも、最後の組で流れるだけで抜けない（打ち間違いで組が空になれば、流さずに失敗で返す）。組の時間の偏りが続いたら、一覧の中身を移す（設計の 3.8）。
# 組の数を変えるときは、一覧の行を足す・減らし、ci.yml のマトリクスとジョブの名前を合わせる（scripts/test-ci-backend-tests.sh が合っているかを見る）。
#
# 試験を流す前に、全件と、すべての組の一覧を取り、組を合わせたものが全件と1行も違わないことを確かめる（同じ名前の重複も数える）。
# 一覧を取れない・読めない・空・足りない・重なるときは、試験を流さずに失敗で返す。流れた件数が一覧より少なければ、
# --minimum-expected-tests により失敗（終了コード9）になる。試験の失敗は dotnet の終了コードのまま返す。
# ここで分からないのは「ジョブがそれぞれ別の組を流したか」で、scripts/test-ci-backend-tests.sh が ci.yml からここまでのつなぎ目を確かめる。
# 終了コード：0（通過）、2（使い方の誤り）、1（一覧の確かめで失敗）、ほかは dotnet test の終了コード
set -euo pipefail
cd "$(dirname "$0")/.."

# 組ごとのクラスの名前の模様（Zero.Api.Tests. の下。1行が1つの組で、上から組1・組2…）。ここだけに書く。
# 末尾の * は続く何にでも当たる：「Records.*」は Records の名前空間とその下の全部、「TenantExport.Issue5*」は TenantExport の Issue5 で始まるクラス
part_classes=(
  "BillingLink.Issue1* BillingLink.Issue4* BillingLink.Issue6* BillingLink.ReceiptSystemContract.*"
  "Orders.Issue4* Orders.Issue5* Orders.Issue7*"
  "TenantExport.Issue3* TenantExport.Issue5*"
  "Documents.Issue1* Documents.Issue550C* Documents.Issue550D* Documents.Issue550E* Documents.Issue550F* Documents.Issue550H* Documents.Issue550I* Documents.Issue550N* Documents.Issue550O* Documents.Issue550S* Documents.Issue550T* Documents.Issue550W* BillingLink.Issue2*"
  "Reception.* Audit.* TenantExport.Issue9*"
  "CareSupport.* Access.Issue84A* Access.Issue84D* Access.Issue84O*"
  "Records.* Authorization.*"
  "Patients.* FhirApi.*"
  "TenantExport.Issue1* TenantExport.Issue4* TenantExport.Issue7*"
  "Documents.Issue550P* Documents.Issue550R* Orders.Issue9*"
  "Orders.Issue1* Auth.*"
  "Access.Issue1643* Access.Issue84R* Access.Issue84S* Access.Issue84U*"
  "TenantExport.Issue6* TenantExport.Issue8* BillingLink.Issue5*"
)
# 同時に動かす試験の数。既定（tests/Zero.Api.Tests/TestParallelization.cs の16）は16コアの作業 VM で決めた値なので、4コアの
# ホストランナーでは減らす（測った値は設計の 2節。#1054）
max_threads=8
parts=$(( ${#part_classes[@]} + 1 ))  # 最後の組は、上の一覧の否定

part="${1:-}"
if (( $# != 1 )) || ! [[ "$part" =~ ^[1-9][0-9]?$ ]] || (( part > parts )); then
  echo "使い方: $0 <組の番号（1〜${parts}）>（今は「$*」）" >&2
  exit 2
fi

# まとめの行を読むため、dotnet の文を英語にそろえる（端末の言語で文が変わる）
export DOTNET_CLI_UI_LANGUAGE=en

# set_filter <組>：その組の絞り込みを filter に入れる。一覧を取るときと流すときで、同じものを使う
set_filter() {
  local names=()
  # 模様の * がファイル名に展開されないよう、read で分ける
  if (( $1 < parts )); then
    read -r -a names <<<"${part_classes[$1 - 1]}"; filter=(--filter-class)
  else
    read -r -a names <<<"${part_classes[*]}"; filter=(--filter-not-class)
  fi
  filter+=("${names[@]/#/Zero.Api.Tests.}")
}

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

echo "== 試験の一覧の突き合わせ（全件と、組1〜組${parts}の合計） =="
list_tests all
part_files=()
counts=()
for ((p = 1; p <= parts; p++)); do
  set_filter "$p"
  list_tests "part$p" "${filter[@]}"
  part_files+=("$work/part$p.names")
  counts+=("$(wc -l <"$work/part$p.names")")
done
LC_ALL=C sort "${part_files[@]}" >"$work/joined.names"
all_count="$(wc -l <"$work/all.names")"
breakdown=""
for ((p = 1; p <= parts; p++)); do breakdown+="、組$p ${counts[p - 1]}"; done
echo "全件 ${all_count}${breakdown}"
if ! cmp -s "$work/all.names" "$work/joined.names"; then
  LC_ALL=C comm -23 "$work/all.names" "$work/joined.names" >"$work/missing"
  LC_ALL=C comm -13 "$work/all.names" "$work/joined.names" >"$work/extra"
  echo "どの組でも流れない試験（先頭20件）："; head -n 20 "$work/missing"
  echo "2つ以上の組に入る試験・全件にない試験（先頭20件）："; head -n 20 "$work/extra"
  fail "すべての組を合わせたものが全件と違う（足りない $(wc -l <"$work/missing") 件、余分 $(wc -l <"$work/extra") 件）"
fi

set_filter "$part"
expected=${counts[part - 1]}

echo "== 組${part} の試験を流す（${expected}件） =="
# 流れた件数を読むために出力をファイルにも残す。パイプ（tee）にしないのは、dotnet が裏に残すプロセスが口を持ち続けると
# 終わりを待ち続けうるため（verify.sh のビルドと同じ理由）。tail は、目印のプロセス（sentinel）が消えると残りを出し切って終わる
: >"$work/run.out"
sleep infinity &
sentinel=$!
tail -n +1 -s 0.5 -f --pid="$sentinel" "$work/run.out" &
tail_pid=$!
run_rc=0
dotnet test --no-build -c Release "${filter[@]}" --max-threads "$max_threads" --minimum-expected-tests "$expected" >"$work/run.out" 2>&1 || run_rc=$?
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
    echo "| この組の一覧の件数 | 流れた件数（飛ばした分を含む） | うち飛ばした件数 | 組の内訳 |"
    echo "| --- | --- | --- | --- |"
    echo "| $expected | ${total:-読めない} | ${skipped:-読めない} | 全件 ${all_count}${breakdown} |"
  } >>"$GITHUB_STEP_SUMMARY"
fi
echo "組${part}：${result}。流れた件数 ${total:-読めない}（飛ばした分を含む。一覧 ${expected}）、うち飛ばした件数 ${skipped:-読めない}"
exit "$run_rc"
