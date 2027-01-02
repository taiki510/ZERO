#!/usr/bin/env bash
# scripts/ci-backend-tests.sh（CI のバックエンドの試験を組に分けて流す。#947・#1054）と、ci.yml からそこまでのつなぎ目の試験。
# 偽の dotnet（絞り込みを本物と同じ意味で読み、呼ばれた引数と流した試験を記録する）で動かす。本物の試験・DB は使わない。
#   - 一覧の突き合わせ：足りない・重なる・空・読めない・取れないとき、試験を流さずに失敗で返す
#   - 流した結果：試験の失敗、流れた件数の不足をそのまま失敗で返す。件数と飛ばした件数を要約に書く
#   - つなぎ目（check_wiring）：マトリクスの番号 → 環境変数 → スクリプトの引数 → 絞り込み。スクリプトの一覧の確かめは
#     「ジョブがそれぞれ別の組を流した」ことを見ていないので、ここで1つずつ確かめる（設計 docs/specs/ci-backend-test-split.md の 3.4）
#   - わざと壊す：ci.yml とスクリプトの写しを壊し、check_wiring が決まった理由で落ちることを確かめる
# CI（.github/workflows/ci.yml の ops-scripts）と verify.sh で動く。
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/home"

fails=0
check() {
  if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; fails=$((fails + 1)); fi
}

# 偽の試験の一覧（クラスの名前<TAB>表示名）。下の名前空間、似た名前（OrdersExtra）、名前空間なし（直下）、同じ表示名の重複、空白を含む名前を入れる
cat >"$T/catalog" <<'EOF'
Zero.Api.Tests.Orders.A	Zero.Api.Tests.Orders.A.注文を登録する
Zero.Api.Tests.Orders.A	Zero.Api.Tests.Orders.A.注文を直す(value: "a b")
Zero.Api.Tests.Orders.Labs.B	Zero.Api.Tests.Orders.Labs.B.検査
Zero.Api.Tests.BillingLink.C	Zero.Api.Tests.BillingLink.C.長い引数(x: "同じ"···)
Zero.Api.Tests.BillingLink.C	Zero.Api.Tests.BillingLink.C.長い引数(x: "同じ"···)
Zero.Api.Tests.Reception.D	Zero.Api.Tests.Reception.D.受付
Zero.Api.Tests.Records.E	Zero.Api.Tests.Records.E.記録
Zero.Api.Tests.OrdersExtra.F	Zero.Api.Tests.OrdersExtra.F.似た名前
Zero.Api.Tests.Patients.G	Zero.Api.Tests.Patients.G.患者
Zero.Api.Tests.Patients.G	Zero.Api.Tests.Patients.G.患者
Zero.Api.Tests.Auth.H	Zero.Api.Tests.Auth.H.ログイン
Zero.Api.Tests.I	Zero.Api.Tests.I.直下
EOF
# つなぎ目の確かめ（5）で使う一覧：上に、試験のフォルダ（＝名前空間）ごとに1件を足したもの。本物の組の一覧をどう入れ替えても、
# どの組にも試験があり、どのフォルダの試験もどれか1つの組で流れることを確かめられる
cp "$T/catalog" "$T/catalog-all"
for d in "$src"/tests/Zero.Api.Tests/*/; do
  d="$(basename "$d")"
  case "$d" in bin | obj) continue ;; esac
  printf 'Zero.Api.Tests.%s.Z\tZero.Api.Tests.%s.Z.フォルダごとの1件\n' "$d" "$d" >>"$T/catalog-all"
done
# 名前空間の中をクラスの名前の頭で分ける組があるので、本物の試験のファイル名（＝クラスの名前）ごとにも1件を足す（#1684）
(cd "$src/tests/Zero.Api.Tests" && find . -mindepth 2 -name '*Tests.cs' ! -path './bin/*' ! -path './obj/*') |
  sed -E 's|^\./||; s|\.cs$||; s|\.[^/]*$||; s|/|.|g' | LC_ALL=C sort -u |
  while read -r c; do printf 'Zero.Api.Tests.%s\tZero.Api.Tests.%s.クラスごとの1件\n' "$c" "$c"; done >>"$T/catalog-all"
# クラスの名前（チケットの番号）で組に分ける名前空間は、番号の頭ごとに1件を足す
for n in TenantExport BillingLink Orders; do
  for d in 1 2 3 4 5 6 7 8 9; do
    printf 'Zero.Api.Tests.%s.Issue%s00X\tZero.Api.Tests.%s.Issue%s00X.番号の頭ごとの1件\n' "$n" "$d" "$n" "$d" >>"$T/catalog-all"
  done
done
LC_ALL=C sort <(cut -f2 "$T/catalog-all") >"$T/catalog-all.sorted"

# 1〜4の確かめで動かすスクリプトの写し。組の一覧だけを決まったものに替える（本物の一覧で名前空間を移しても、件数の期待値が変わらないように）。
# 件数は、全件 12、組1 4（Orders 2・Orders.Labs 1・Reception 1）、組2 2、組3 1、組4 5
fixed="$T/fixed"
mkdir -p "$fixed/scripts"
perl -0pe 's/part_classes=\(\n.*?\n\)/part_classes=("Orders.* Reception.*" "BillingLink.*" "Reco*")/s' "$src/scripts/ci-backend-tests.sh" >"$fixed/scripts/ci-backend-tests.sh"
chmod +x "$fixed/scripts/ci-backend-tests.sh"
grep -qxF 'part_classes=("Orders.* Reception.*" "BillingLink.*" "Reco*")' "$fixed/scripts/ci-backend-tests.sh" || { echo "FAIL - 組の一覧を替えた写しを作れない"; exit 1; }

# 偽の dotnet。1回の呼び出しごとに、引数をタブでつないだ1行を calls に、流した試験の表示名を ran に書く。
#   一覧の番号（1〜4）は、all の後に絞り込み付きで一覧を取った順番
#   FAKE_LIST_RC=<all|番号>:<終了コード>  その一覧を取るときに失敗する
#   FAKE_LIST=<all|番号>:<empty|noend|short|shape>  その一覧の形を崩す
#   FAKE_DROP=<数>  流す件数を減らす   FAKE_RUN_RC=<終了コード>   FAKE_SKIP=<数>   FAKE_SUMMARY=none
cat >"$T/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
(IFS=$'\t'; printf '%s\n' "$*") >>"$FAKE_DIR/calls"
list=no; sel=all; which=all; mode=""; min=0; names=()
while (( $# )); do
  case "$1" in
    --list-tests) list=yes; mode="" ;;
    --filter-class) sel=in; mode=in ;;
    --filter-not-class) sel=out; mode=out ;;
    --minimum-expected-tests) min="$2"; shift; mode="" ;;
    -*) mode="" ;;
    *) [[ -z "$mode" ]] || names+=("$1") ;;
  esac
  shift
done
[[ "$sel" == all ]] || which="$(grep -- "--list-tests" "$FAKE_DIR/calls" | grep -c -- "--filter-")"
# 一覧と絞り込みが大きいので、1件ずつ bash で回さず awk で選ぶ
mapfile -t picked < <(awk -F'\t' -v sel="$sel" -v names="${names[*]}" '
  BEGIN { n = split(names, a, " ") }
  { hit = 0
    for (i = 1; i <= n; i++) {
      p = a[i]
      if (substr(p, length(p)) == "*") { if (index($1, substr(p, 1, length(p) - 1)) == 1) hit = 1 }
      else if ($1 == p) hit = 1
    }
    if (sel == "all") hit = 1; else if (sel == "out") hit = !hit
    if (hit) print $2 }' "$FAKE_CATALOG")
if [[ "$list" == yes ]]; then
  if [[ "${FAKE_LIST_RC:-}" == "$which:"* ]]; then echo "一覧を取れない"; exit "${FAKE_LIST_RC#*:}"; fi
  shape=""; [[ "${FAKE_LIST:-}" == "$which:"* ]] && shape="${FAKE_LIST#*:}"
  [[ "$shape" == empty ]] && picked=()
  # 本物（.NET SDK 10.0.405・xunit.v3 4.0.4）の出力と同じ形
  printf 'Discovering tests from /x/Zero.Api.Tests.dll (net10.0|x64)\n\nDiscovered %d tests in assembly - /x/Zero.Api.Tests.dll (net10.0|x64)\n' "${#picked[@]}"
  for p in "${picked[@]}"; do
    if [[ "$shape" == shape ]]; then echo "* $p"; else echo "  $p"; fi
  done
  echo
  n=${#picked[@]}
  [[ "$shape" == short ]] && n=$((n + 1))
  [[ "$shape" == noend ]] || printf '\033[32mDiscovered %d tests.\033[m\n' "$n"
  exit 0
fi
total=$(( ${#picked[@]} - ${FAKE_DROP:-0} ))
for ((i = 0; i < total; i++)); do printf '%s\n' "${picked[$i]}" >>"$FAKE_DIR/ran"; done
echo "fake-run-started"
[[ -z "${FAKE_RUN_RC:-}" ]] || echo "failed 落ちた試験の理由"
if [[ "${FAKE_SUMMARY:-}" != none ]]; then
  printf '\033[32mTest run summary: Passed!\n\033[m  total: %d\n  failed: 0\n\033[32m  succeeded: %d\n\033[m  skipped: %d\n  duration: 1s\n' \
    "$total" "$((total - ${FAKE_SKIP:-0}))" "${FAKE_SKIP:-0}"
fi
echo "fake-run-last-line"
[[ -z "${FAKE_RUN_RC:-}" ]] || exit "$FAKE_RUN_RC"
(( total >= min )) || exit 9
exit 0
EOF
chmod +x "$T/bin/dotnet"

# run_part <作業コピー> <組…> [-- 環境変数の指定…]：スクリプトを直接動かす。結果は $rc と $R（calls・ran・out・summary）
R="$T/r"
run_part() {
  local root="$1" envs=(); local args=()
  shift
  while (( $# )) && [[ "$1" != -- ]]; do args+=("$1"); shift; done
  (( $# )) && { shift; envs=("$@"); }
  rm -rf "$R"; mkdir -p "$R"; : >"$R/calls"; : >"$R/ran"; : >"$R/summary"
  env "${envs[@]}" FAKE_DIR="$R" FAKE_CATALOG="$T/catalog" PATH="$T/bin:$PATH" GITHUB_STEP_SUMMARY="$R/summary" \
    timeout 60 "$root/scripts/ci-backend-tests.sh" "${args[@]}" >"$R/out" 2>&1
  rc=$?
}
not_run() { ! grep -qv -- '--list-tests' "$R/calls" && [[ ! -s "$R/ran" ]]; }

# 1. ふつうに流す
run_part "$fixed" 1
check "組1は、組1の4件だけを流して通る" '[[ $rc == 0 && $(wc -l <"$R/ran") == 4 ]] && ! grep -qvE "Tests[.](Orders|Reception)[.]" "$R/ran" && grep -q "Orders.Labs" "$R/ran"'
check "要約に、組の番号、この組の件数、流れた件数、飛ばした件数、組の内訳を書く" \
  'grep -q "組1：通過" "$R/summary" && grep -qxF "| 4 | 4 | 0 | 全件 12、組1 4、組2 2、組3 1、組4 5 |" "$R/summary" && ! grep -q "::warning::" "$R/out"'
check "dotnet の出力を、最後の行まで出す" 'grep -q "fake-run-started" "$R/out" && grep -q "fake-run-last-line" "$R/out"'
run_part "$fixed" 2
check "組2は、同じ表示名の2件を両方流して通る" '[[ $rc == 0 && $(wc -l <"$R/ran") == 2 ]] && ! grep -qv "BillingLink" "$R/ran"'
run_part "$fixed" 4
check "最後の組は、残りの5件（似た名前・直下・知らない名前空間を含む）を流して通る" \
  '[[ $rc == 0 && $(wc -l <"$R/ran") == 5 ]] && grep -q "OrdersExtra" "$R/ran" && grep -q "直下" "$R/ran" && grep -qF "| 5 | 5 | 0 |" "$R/summary"'

# 2. 組の番号の誤り
bad=0
for a in "" 0 5 12 01 "1 2" x; do
  # shellcheck disable=SC2086
  run_part "$fixed" $a
  [[ $rc == 2 && ! -s "$R/calls" ]] || bad=$((bad + 1))
done
run_part "$fixed" ""; [[ $rc == 2 && ! -s "$R/calls" ]] || bad=$((bad + 1))
check "組の番号が1〜4以外（なし・空・2つを含む）なら、dotnet を呼ばずに終了コード2" '[[ $bad == 0 ]]'

# 3. 一覧の確かめ：試験を流さずに失敗で返す（どの理由で落ちたかまで照らす）
for w in all 1 2 3 4; do
  label="$w"; [[ "$w" == all ]] || label="part$w"
  run_part "$fixed" 1 -- FAKE_LIST_RC="$w:3"
  check "一覧（$label）を取る dotnet が失敗したら、流さずに落ちる" \
    '[[ $rc == 1 ]] && not_run && grep -q "試験の一覧（$label）を取れない（dotnet の終了コード 3）" "$R/summary"'
  run_part "$fixed" 2 -- FAKE_LIST="$w:empty"
  check "一覧（$label）が空なら、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "試験の一覧（$label）が空" "$R/summary"'
  run_part "$fixed" 1 -- FAKE_LIST="$w:noend"
  check "一覧（$label）に件数の行がなければ、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "試験の一覧（$label）に件数の行" "$R/summary"'
  run_part "$fixed" 2 -- FAKE_LIST="$w:short"
  check "一覧（$label）の行の数が件数の行と違えば、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "試験の一覧（$label）を読めない" "$R/summary"'
done
run_part "$fixed" 1 -- FAKE_LIST="all:shape"
check "表示名の行の形が変わって読めなければ、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "を読めない（読めた行 0、件数の行 12）" "$R/summary"'

# 4. 流した結果
# 1件だけ減らす。どちらの組でも、最小の件数に一覧の件数より小さい値を渡していれば通ってしまい、ここで気づく
for p in 1 2 3 4; do
  run_part "$fixed" "$p" -- FAKE_DROP=1
  check "組${p}で流れた件数が一覧より1件でも少なければ、失敗（終了コード9）で返す" '[[ $rc == 9 ]] && grep -q "組${p}：失敗（dotnet の終了コード 9）" "$R/summary"'
done
run_part "$fixed" 1 -- FAKE_RUN_RC=2
check "試験が落ちたら、dotnet の終了コードのまま失敗で返し、理由の行も出す" \
  '[[ $rc == 2 ]] && grep -q "落ちた試験の理由" "$R/out" && grep -q "組1：失敗（dotnet の終了コード 2）" "$R/summary"'
run_part "$fixed" 2 -- FAKE_SKIP=1
check "飛ばした試験があれば、件数を要約に書き、警告を出す" '[[ $rc == 0 ]] && grep -q "::warning::.*飛ばした試験が 1 件" "$R/out" && grep -qF "| 2 | 2 | 1 | 全件 12、" "$R/summary"'
run_part "$fixed" 2 -- FAKE_SUMMARY=none
check "流した後のまとめを読めなければ、読めないと要約に書き、警告を出す" '[[ $rc == 0 ]] && grep -q "::warning::.*読めない" "$R/out" && grep -q "読めない |" "$R/summary"'

# 5. つなぎ目。check_wiring <作業コピー> は、崩れているところを1行ずつ出す（何も出なければよい）。
#    ci.yml は YAML の解析器を使わずに行で読むので、許す形だけを並べ、ほかの書き方（引用符付きの鍵、フロー形式など）は落とす
check_wiring() {
  local root="$1" ci job step run lines n p flag rc
  ci="$(grep -vE '^ *#' "$root/.github/workflows/ci.yml")"
  [[ "$(grep -cE '^  ["'\'']?backend["'\'']? *:' <<<"$ci")" == 1 ]] || echo "backend のジョブがちょうど1つでない"
  job="$(awk '/^  backend:$/{f=1; next} f && /^ ? ?[^ ]/{exit} f' <<<"$ci")"
  # ジョブの鍵は許すものだけ（continue-on-error・env などを足すと落ちる）
  lines="$(sed -nE 's/^    ([^ ][^:]*):.*$/\1/p; t; s/^    ([^ ].*)$/\1/p' <<<"$job" | tr '\n' ' ')"
  [[ "$lines" == "name needs if strategy runs-on timeout-minutes services steps " ]] || echo "backend のジョブの鍵が決まった並びでない：$lines"
  grep -qxF "    if: \${{ !cancelled() && needs.changes.outputs.backend != 'false' }}" <<<"$job" || echo "backend のジョブの if が決まった形でない"
  # マトリクス → ジョブ。組の番号は1からの続き番号で、数はジョブの名前と同じ。スクリプトの組の数と同じことは、下の「全件になる」で確かめる
  lines="$(awk '/^    strategy:/{f=1} f && /^    [^ ]/ && !/^    strategy:/{exit} f' <<<"$job")"
  n="$(grep -oE '[0-9]+' <<<"$(grep -E '^        part: ' <<<"$lines")" | tail -n1)"
  n="${n:-0}"
  p="$(seq -s ', ' 1 "$n")"
  [[ "$lines" == $'    strategy:\n      fail-fast: false\n      matrix:\n        part: ['"$p"']' ]] || echo "マトリクスが決まった形（fail-fast: false と、1からの続き番号の part だけ）でない"
  grep -qxF "    name: バックエンド（ビルド・テスト \${{ matrix.part }}/$n）" <<<"$job" || echo "ジョブの名前の組の数が、マトリクスと違う"
  # ジョブ → 環境変数。読む形（$ZERO_TEST_PART・${ZERO_TEST_PART}）を除いて残るのは、手順の env の1行だけ
  lines="$(sed -E 's/\$\{ZERO_TEST_PART\}//g; s/\$ZERO_TEST_PART([^A-Za-z0-9_]|$)/\1/g' <<<"$ci" | grep -F ZERO_TEST_PART)"
  [[ "$lines" == '          ZERO_TEST_PART: ${{ matrix.part }}' ]] || echo "ZERO_TEST_PART が、手順の env の \${{ matrix.part }} の1か所だけで決まっていない"
  # 手順が流れることと、環境変数 → スクリプトの引数。手順の中身を丸ごと決まった形と比べる（if・continue-on-error・ほかの env・|| true などは落ちる）
  [[ "$(grep -cE '^ *- .*name: *["'\'']?テスト["'\'']? *$' <<<"$job")" == 1 ]] || echo "「テスト」の手順がちょうど1つでない"
  step="$(awk '/^      - name: テスト$/{f=1; next} f && /^ {0,6}[^ ]/{exit} f' <<<"$job")"
  run='scripts/ci-backend-tests.sh "$ZERO_TEST_PART"'
  lines="        env:
          ZERO_TEST_DB: Host=localhost;Port=\${{ job.services.postgres.ports['5432'] }};Username=zero;Password=zero_ci
          ZERO_TEST_PART: \${{ matrix.part }}
        run: $run"
  [[ "$step" == "$lines" ]] || echo "「テスト」の手順が決まった形でない"
  # スクリプトの引数 → 絞り込み。手順の run を、マトリクスの番号ごとに動かす
  : >"$T/ran-all"
  for ((p = 1; p <= n; p++)); do
    run_step "$root" "$run" "$p"
    (( rc == 0 )) || echo "組${p}の手順が通らない（終了コード ${rc}）：$(grep -m1 '::error::' "$R/out")"
    cat "$R/ran" >>"$T/ran-all"
    flag=--filter-class; (( p < n )) || flag=--filter-not-class
    # 流す呼び出し（--list-tests のないもの）はちょうど1つ。その組の一覧を取ったとき（絞り込み付きの p 番目）と、絞り込みの引数が同じ
    lines="$(grep -v -- '--list-tests' "$R/calls" | sed -E 's/\t--max-threads\t[0-9]+\t--minimum-expected-tests\t[0-9]+$//')"
    [[ "$lines" == $'test\t--no-build\t-c\tRelease\t'"$flag"$'\t'* && "$(wc -l <<<"$lines")" == 1 ]] || echo "組${p}の実行が $flag で1回だけ呼ばれていない"
    [[ "$(sed -E 's/^(test\t--no-build\t-c\tRelease)/\1\t--list-tests/' <<<"$lines")" == "$(grep -- '--list-tests' "$R/calls" | grep -- '--filter-' | sed -n "${p}p")" ]] \
      || echo "組${p}の実行の絞り込みが、一覧を取ったときと違う"
    # 試験の失敗が、手順の失敗になる
    run_step "$root" "$run" "$p" FAKE_RUN_RC=2
    (( rc == 2 )) || echo "組${p}の試験が落ちても、手順が失敗で返らない（終了コード ${rc}）"
  done
  LC_ALL=C sort "$T/ran-all" | cmp -s - "$T/catalog-all.sorted" || echo "すべてのジョブで流れた試験を合わせても、全件が1回ずつにならない"
}
# run_step <作業コピー> <run の中身> <組> [環境変数の指定…]：手順の run を、GitHub と同じ bash -e で動かす
run_step() {
  local root="$1" run="$2" p="$3"
  shift 3
  rm -rf "$R"; mkdir -p "$R"; : >"$R/calls"; : >"$R/ran"; : >"$R/summary"
  (cd "$root" && env "$@" FAKE_DIR="$R" FAKE_CATALOG="$T/catalog-all" HOME="$T/home" PATH="$T/bin:$PATH" GITHUB_STEP_SUMMARY="$R/summary" \
    ZERO_TEST_PART="$p" timeout 60 bash -e -c "$run") >"$R/out" 2>&1
  rc=$?
}
wiring="$(check_wiring "$src")"
check "つなぎ目：マトリクスの番号から絞り込みまでがつながり、すべてのジョブを合わせて全件が1回ずつ流れる" '[[ -z "$wiring" ]]'
[[ -z "$wiring" ]] || sed 's/^/       /' <<<"$wiring"

# 6. わざと壊す。broken <説明> <落ちる理由> <壊すファイル> <perl の式>：写しを壊し、check_wiring がその理由を出すこと
#    （写しが変わっていなければ、壊せていないので失敗にする）
copy() {
  rm -rf "$T/copy"; mkdir -p "$T/copy/.github/workflows" "$T/copy/scripts"
  cp "$src/.github/workflows/ci.yml" "$T/copy/.github/workflows/"
  cp "$src/scripts/ci-backend-tests.sh" "$T/copy/scripts/"
}
broken() {
  local reason="$2"
  copy
  perl -0pi -e "$4" "$T/copy/$3"
  if cmp -s "$src/$3" "$T/copy/$3"; then echo "FAIL - 壊せていない：$1"; fails=$((fails + 1)); return; fi
  wiring="$(check_wiring "$T/copy")"
  check "壊すと落ちる：$1" 'grep -qF -- "$reason" <<<"$wiring"'
  grep -qF -- "$reason" <<<"$wiring" || sed 's/^/       /' <<<"$wiring"
}
Y=.github/workflows/ci.yml
S=scripts/ci-backend-tests.sh
reason="マトリクスが決まった形"
broken "マトリクスから途中の組を消す" "$reason" $Y 's/part: \[1, 2, /part: [1, /'
broken "マトリクスに同じ組を2回書く" "$reason" $Y 's/part: \[1, 2, 3, /part: [1, 2, 2, /'
broken "マトリクスに exclude を足す" "$reason" $Y 's/(        part: \[[0-9, ]+\]\n)/$1        exclude: [{part: 2}]\n/'
broken "マトリクスに include を足す" "$reason" $Y 's/(        part: \[[0-9, ]+\]\n)/$1        include: [{part: 1}]\n/'
broken "max-parallel を足す" "$reason" $Y 's/(      fail-fast: false\n)/$1      max-parallel: 1\n/'
reason="全件が1回ずつにならない"
broken "マトリクスから最後の組を消す（名前も合わせる）" "$reason" $Y 's/, 14\]\n/]\n/; s|matrix.part \}\}/14）|matrix.part }}/13）|'
broken "スクリプトの組だけを1つ減らす（2つの組が1つにまとまる）" "組14の手順が通らない（終了コード 2）" $S 's/"\n  "/ /'
broken "マトリクスに組を足して、スクリプトに足さない" "組15の手順が通らない（終了コード 2）" $Y 's/, 14\]\n/, 14, 15]\n/'
broken "ジョブの名前の組の数を変えない" "ジョブの名前の組の数が、マトリクスと違う" $Y 's|matrix.part \}\}/14）|matrix.part }}/13）|'
reason="backend のジョブの鍵が決まった並びでない"
broken "ジョブに continue-on-error を足す" "$reason" $Y 's/(    timeout-minutes: \d+\n    services:)/    continue-on-error: true\n$1/'
broken "ジョブに引用符付きの鍵で continue-on-error を足す" "$reason" $Y 's/(    timeout-minutes: \d+\n    services:)/    "continue-on-error": true\n$1/'
broken "ジョブの env で組を決める" "$reason" $Y 's/(    timeout-minutes: \d+\n    services:)/    env: { ZERO_TEST_PART: 1 }\n$1/'
reason="ZERO_TEST_PART が、手順の env"
broken "ZERO_TEST_PART を 1 に固定する" "$reason" $Y 's/ZERO_TEST_PART: \$\{\{ matrix\.part \}\}/ZERO_TEST_PART: "1"/'
broken "前の手順が GITHUB_ENV で ZERO_TEST_PART を決める" "$reason" $Y 's/(      - name: 復元（ロックファイル固定)/      - run: echo ZERO_TEST_PART=1 >>"\$GITHUB_ENV"\n$1/'
reason="「テスト」の手順が決まった形でない"
broken "run の中で ZERO_TEST_PART に代入する" "$reason" $Y 's/run: (scripts\/ci-backend-tests\.sh)/run: ZERO_TEST_PART=1; $1/'
broken "「テスト」の手順に if: matrix.part == 1 を足す" "$reason" $Y 's/(      - name: テスト\n)/$1        if: matrix.part == 1\n/'
broken "「テスト」の手順に continue-on-error を足す" "$reason" $Y 's/(      - name: テスト\n)/$1        continue-on-error: true\n/'
broken "「テスト」の手順の後ろに if を足す" "$reason" $Y 's/(tests\.sh "\$ZERO_TEST_PART"\n)/$1        "if": matrix.part == 1\n/'
broken "「テスト」の手順の env を足す" "$reason" $Y 's/(          ZERO_TEST_PART: \$)/          BASH_ENV: x\n$1/'
broken "スクリプトに固定の番号を渡す" "$reason" $Y 's/(ci-backend-tests\.sh) "\$ZERO_TEST_PART"/$1 1/'
broken "スクリプトの失敗を握りつぶす（|| true）" "$reason" $Y 's/(tests\.sh "\$ZERO_TEST_PART")\n/$1 || true\n/'
broken "スクリプトの失敗を、次の行に続けて握りつぶす" "$reason" $Y 's/(tests\.sh "\$ZERO_TEST_PART")\n/$1\n          || true\n/'
broken "スクリプトが試験の失敗を握りつぶす" "組1の試験が落ちても、手順が失敗で返らない" $S 's/exit "\$run_rc"/exit 0/'
reason="組14の実行が --filter-not-class で1回だけ呼ばれていない"
broken "スクリプトが、いつも組1の絞り込みで流す" "$reason" $S 's/set_filter "\$part"/set_filter 1/'
reason="組2の実行の絞り込みが、一覧を取ったときと違う"
broken "流す側だけ、絞り込みを1つ足す" "$reason" $S 's/"\$\{filter\[@\]\}" --max/"\${filter[@]}" Zero.Api.Tests.Nothing --max/'
broken "組2と組3で同じ絞り込みを流す" "$reason" $S 's/set_filter "\$part"/set_filter \$(( part == 2 ? 3 : part ))/'
reason="すべての組を合わせたものが全件と違う（足りない 0 件、余分"
broken "同じ名前空間を2つの組に書く（重なり）" "$reason" $S 's/(part_classes=\(\n  "[^"]*)("\n  ")/$1 TenantIsolation.*$2TenantIsolation.* /'
check "重なりのとき、試験を流さない" 'not_run'
broken "否定の側だけ一覧を1行減らす（重なり）" "$reason" $S 's/names <<<"\$\{part_classes\[\*\]\}"/names <<<"\${part_classes[*]:1}"/'
reason="すべての組を合わせたものが全件と違う（足りない"
broken "否定の側だけ一覧を1つ増やす（足りない）" "$reason" $S 's/names <<<"\$\{part_classes\[\*\]\}"/names <<<"\${part_classes[*]} TenantIsolation.*"/'
check "足りないとき、試験を流さない" 'not_run'

# 一覧の打ち間違いは、その名前空間が最後の組に移るだけで、全件が流れる（壊れない）
copy
perl -0pi -e 's/"Reception\.\*/"Recepton.*/' "$T/copy/$S"
wiring="$(check_wiring "$T/copy")"
check "一覧の名前を1つ打ち間違えても、最後の組に移るだけで全件が流れる" '! cmp -s "$src/$S" "$T/copy/$S" && [[ -z "$wiring" ]]'
[[ -z "$wiring" ]] || sed 's/^/       /' <<<"$wiring"
# 打ち間違いで組が空になるとき（名前が1つだけの組）は、抜けるのでなく、試験を流さずに落ちる
broken "組の名前を全部打ち間違える" "が空（組8。試験は流していない" $S 's/"Patients\.\* FhirApi\.\*"/"Patinets.* FhirApl.*"/'
# 新しい名前空間の試験は、一覧に書かなくても流れる
printf 'Zero.Api.Tests.Atarashii.N\tZero.Api.Tests.Atarashii.N.書き忘れ\n' >>"$T/catalog-all"
LC_ALL=C sort <(cut -f2 "$T/catalog-all") >"$T/catalog-all.sorted"
wiring="$(check_wiring "$src")"
check "一覧に書いていない新しい名前空間の試験も、どれか1つの組で流れる" '[[ -z "$wiring" ]] && grep -q "Atarashii" "$T/ran-all"'

if (( fails > 0 )); then
  echo "test-ci-backend-tests: ${fails} 件失敗" >&2
  exit 1
fi
echo "test-ci-backend-tests: すべて通過"
