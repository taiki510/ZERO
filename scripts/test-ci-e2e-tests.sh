#!/usr/bin/env bash
# scripts/ci-e2e-tests.sh（CI のブラウザの通し試験を組に分けて流す。#1179）と、ci.yml からそこまでのつなぎ目の試験。
# 偽の scripts/dev-app.sh（--shard を Playwright と同じ数え方で読み、呼ばれた引数と流した試験を記録する）で動かす。ブラウザ・DB は使わない。
#   - 一覧の突き合わせ：足りない・重なる・空・読めない・取れない・ファイルが漏れるとき、試験を流さずに失敗で返す
#   - 流した結果：試験の失敗と、流れた件数の不足を失敗で返す
#   - つなぎ目（check_wiring）：マトリクスの番号 → 環境変数 → スクリプトの引数 → --shard。すべてのジョブを合わせて全件が1回ずつ流れること
#   - わざと壊す：ci.yml とスクリプトの写しを壊し、check_wiring が決まった理由で落ちることを確かめる
# 作りは scripts/test-ci-backend-tests.sh と同じ。CI（ci.yml の ops-scripts）と verify.sh で動く。
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT

fails=0
check() {
  if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; fails=$((fails + 1)); fi
}

Y=.github/workflows/ci.yml
S=scripts/ci-e2e-tests.sh

# 使い捨ての作業コピー：本物の ci.yml とスクリプトの写しに、偽の dev-app.sh と、偽の試験のファイルを置く
copy() {
  rm -rf "$T/copy"; mkdir -p "$T/copy/.github/workflows" "$T/copy/scripts" "$T/copy/web/e2e/deep"
  cp "$src/$Y" "$T/copy/.github/workflows/"
  cp "$src/$S" "$T/copy/scripts/"
  cp "$T/dev-app.sh" "$T/copy/scripts/dev-app.sh"
  local f
  for f in $(cut -d: -f1 "$T/catalog" | sort -u); do : >"$T/copy/web/e2e/$f"; done
}

# 偽の試験の一覧（ファイル:行:桁 › 名前）。同じ名前の重複、「:」と「›」の入った名前、下のフォルダのファイルを入れる。
# 組の件数（6つに分けたとき。区切りは 0・4・8・12・16・20）：a は 0 から・b は 3 からで組1、c は 5 から・d は 6 からで組2、deep/e は 8 から・f は 10 からで組3、
# g は 12 からで組4、h は 16 からで組5、i は 20 から・j は 22 からで組6。1件減らす試験があるので、どの組も2件以上にする
cat >"$T/catalog" <<'EOF'
a.e2e.ts:10:1 › REQ-1：受付を作る
a.e2e.ts:20:3 › 同じ名前
a.e2e.ts:20:3 › 同じ名前
b.e2e.ts:5:1 › NFR-2：名前に › と b.e2e.ts:9:9 が入る
b.e2e.ts:9:1 › b の2つ目
c.e2e.ts:1:1 › c だけ
d.e2e.ts:1:1 › d の1つ目
d.e2e.ts:2:1 › d の2つ目
deep/e.e2e.ts:1:1 › 下のフォルダ
deep/e.e2e.ts:2:1 › 下のフォルダの2つ目
f.e2e.ts:1:1 › f の1つ目
f.e2e.ts:2:1 › f の2つ目
g.e2e.ts:1:1 › g の1つ目
g.e2e.ts:2:1 › g の2つ目
g.e2e.ts:3:1 › g の3つ目
g.e2e.ts:4:1 › g の4つ目
h.e2e.ts:1:1 › h の1つ目
h.e2e.ts:2:1 › h の2つ目
h.e2e.ts:3:1 › h の3つ目
h.e2e.ts:4:1 › h の4つ目
i.e2e.ts:1:1 › i の1つ目
i.e2e.ts:2:1 › i の2つ目
j.e2e.ts:1:1 › j の1つ目
j.e2e.ts:2:1 › j の2つ目
EOF

# 偽の dev-app.sh。1回の呼び出しごとに引数の1行を calls に、流した試験を ran に書く。<番号> は all か組の番号
#   FAKE_LIST_RC=<番号>:<終了コード>   その一覧を取るときに失敗する
#   FAKE_LIST=<番号>:<empty|noend|short|drop|dup>   その一覧の形を崩す（drop は1件減らし、dup は1件重ねる。件数の行もそろえる）
#   FAKE_RUN_DROP=<数>   流す件数を減らす   FAKE_RUN_RC=<終了コード>   FAKE_SKIP=<数>   FAKE_SUMMARY=none
cat >"$T/dev-app.sh" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE_DIR/calls"
[[ "$1" == e2e ]] || exit 99
shift
list=no; which=all; i=1; n=1
for a in "$@"; do
  case "$a" in
    --list) list=yes ;;
    --shard=*) a="${a#--shard=}"; i="${a%/*}"; n="${a#*/}"; which="$i" ;;
    *) exit 98 ;;
  esac
done
(( i <= n )) || { echo "Error: --shard が範囲の外"; exit 1; }
mapfile -t all <"$FAKE_CATALOG"
size=$(( ${#all[@]} / n )); extra=$(( ${#all[@]} % n ))
lo=$(( size * (i - 1) + (i - 1 < extra ? i - 1 : extra) )); hi=$(( lo + size + (i - 1 < extra ? 1 : 0) ))
picked=(); prev=""; start=0
for k in "${!all[@]}"; do
  f="${all[k]%%:*}"
  [[ "$f" == "$prev" ]] || { start=$k; prev="$f"; }
  (( start >= lo && start < hi )) && picked+=("${all[k]}")
done
if [[ "$list" == yes ]]; then
  if [[ "${FAKE_LIST_RC:-}" == "$which:"* ]]; then echo "一覧を取れない"; exit "${FAKE_LIST_RC#*:}"; fi
  shape=""; [[ "${FAKE_LIST:-}" == "$which:"* ]] && shape="${FAKE_LIST#*:}"
  case "$shape" in empty) picked=() ;; drop) unset 'picked[-1]' ;; dup) picked+=("${picked[0]}") ;; esac
  echo "dev-app: ブラウザの通し試験を流します"
  echo " Container x-browser-run-1 Created "
  echo "Listing tests:"
  for p in "${picked[@]}"; do echo "  [chromium] › $p"; done
  c=${#picked[@]}; [[ "$shape" == short ]] && c=$((c + 1))
  [[ "$shape" == noend ]] || echo "Total: $c tests in 2 files"
  exit 0
fi
total=$(( ${#picked[@]} - ${FAKE_RUN_DROP:-0} ))
for ((k = 0; k < total; k++)); do printf '%s\n' "${picked[k]}" >>"$FAKE_DIR/ran"; done
echo "Running $total tests using 1 worker"
# 名前に「passed」が入る試験の行を、まとめと取り違えない
echo "  ✓  1 [chromium] › a.e2e.ts:1:1 › 99 passed (1.0s)"
if [[ -n "${FAKE_RUN_RC:-}" ]]; then echo "落ちた試験の理由"; echo "  1 failed"; echo "  $((total - 1)) passed (1.0m)"; exit "$FAKE_RUN_RC"; fi
if [[ "${FAKE_SUMMARY:-}" != none ]]; then
  [[ -z "${FAKE_SKIP:-}" ]] || echo "  $FAKE_SKIP skipped"
  printf '\033[32m  %d passed\033[39m\033[2m (12.3m)\033[22m\n' "$((total - ${FAKE_SKIP:-0}))"
fi
exit 0
EOF
chmod +x "$T/dev-app.sh"

# run_part <組…> [-- 環境変数の指定…]：写しのスクリプトを直接動かす。結果は $rc と $R（calls・ran・out・summary）
R="$T/r"
fresh() { rm -rf "$R"; mkdir -p "$R"; : >"$R/calls"; : >"$R/ran"; : >"$R/summary"; }
run_part() {
  local envs=() args=()
  while (( $# )) && [[ "$1" != -- ]]; do args+=("$1"); shift; done
  (( $# )) && { shift; envs=("$@"); }
  fresh
  env "${envs[@]}" FAKE_DIR="$R" FAKE_CATALOG="$T/catalog" GITHUB_STEP_SUMMARY="$R/summary" \
    timeout 60 "$T/copy/$S" "${args[@]}" >"$R/out" 2>&1
  rc=$?
}
not_run() { ! grep -qv -- '--list' "$R/calls" && [[ ! -s "$R/ran" ]]; }
copy

# 1. ふつうに流す
run_part 1
check "組1は、組1の5件（同じ名前の2件を含む）だけを流して通る" '[[ $rc == 0 && $(wc -l <"$R/ran") == 5 ]] && ! grep -qv "^[ab]\.e2e" "$R/ran"'
check "要約に、件数と組の内訳を書く" 'grep -qxF "| 5 | 5 | 0 | 全件 24、組1 5、組2 3、組3 4、組4 4、組5 4、組6 4 |" "$R/summary" && ! grep -q "::warning::" "$R/out"'
check "流すときの引数は --shard=1/6 だけ" '[[ "$(grep -v -- --list "$R/calls")" == "e2e --shard=1/6" ]]'
run_part 3
check "組3は、下のフォルダのファイルの2件を含む4件を流して通る" '[[ $rc == 0 && $(wc -l <"$R/ran") == 4 && $(grep -c "^deep/" "$R/ran") == 2 ]] && ! grep -qvE "^(deep/e|f)\.e2e" "$R/ran"'

# 2. 組の番号の誤り
bad=0
for a in "" 0 7 12 01 "1 2" x; do
  # shellcheck disable=SC2086
  run_part $a
  [[ $rc == 2 && ! -s "$R/calls" ]] || bad=$((bad + 1))
done
run_part ""; [[ $rc == 2 && ! -s "$R/calls" ]] || bad=$((bad + 1))
check "組の番号が1〜6以外（なし・空・2つを含む）なら、何も呼ばずに終了コード2" '[[ $bad == 0 ]]'

# 3. 一覧の確かめ：試験を流さずに失敗で返す（どの理由で落ちたかまで照らす）
for w in all 1 2 3 4 5 6; do
  label="$w"; [[ "$w" == all ]] || label="part$w"
  run_part 1 -- FAKE_LIST_RC="$w:3"
  check "一覧（$label）を取れなければ、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "一覧（$label）を取れない（終了コード 3）" "$R/summary"'
  run_part 2 -- FAKE_LIST="$w:empty"
  check "一覧（$label）が空なら、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "一覧（$label）が空" "$R/summary"'
  run_part 1 -- FAKE_LIST="$w:noend"
  check "一覧（$label）に件数の行がなければ、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "一覧（$label）に件数の行" "$R/summary"'
  run_part 2 -- FAKE_LIST="$w:short"
  check "一覧（$label）の行の数が件数の行と違えば、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "一覧（$label）を読めない" "$R/summary"'
done
for w in 1 2 3 4 5 6; do
  run_part 1 -- FAKE_LIST="$w:drop"
  check "組${w}の一覧から1件漏れたら、どのジョブでも流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "全件と違う（足りない 1 件、余分 0 件）" "$R/summary"'
  run_part 1 -- FAKE_LIST="$w:dup"
  check "組${w}の一覧で1件重なったら、流さずに落ちる" '[[ $rc == 1 ]] && not_run && grep -q "全件と違う（足りない 0 件、余分 1 件）" "$R/summary"'
done
: >"$T/copy/web/e2e/deep/moreta.e2e.ts"
run_part 1
check "一覧に出ない試験のファイル（設定で外された・中が空）があれば、名前を出し、流さずに落ちる" \
  '[[ $rc == 1 ]] && not_run && grep -q "試験のファイルと、一覧に出たファイルが違う" "$R/summary" && grep -q "deep/moreta.e2e.ts" "$R/out"'
rm "$T/copy/web/e2e/deep/moreta.e2e.ts"

# 4. 流した結果
for p in 1 2 3 4 5 6; do
  run_part "$p" -- FAKE_RUN_DROP=1
  check "組${p}で流れた件数が一覧より1件でも少なければ、終了コードが0でも失敗で返す" '[[ $rc == 1 && -s "$R/ran" ]] && grep -q "が一覧（.*）と違う" "$R/summary"'
  run_part "$p" -- FAKE_RUN_RC=7
  check "組${p}の試験が落ちたら、その終了コードのまま失敗で返し、理由の行も出す" '[[ $rc == 7 ]] && grep -q "落ちた試験の理由" "$R/out" && grep -q "組${p}：失敗（終了コード 7）" "$R/summary"'
done
run_part 2 -- FAKE_SKIP=1
check "飛ばした試験があれば、件数を要約に書き、警告を出す" '[[ $rc == 0 ]] && grep -q "::warning::.*飛ばした試験が 1 件" "$R/out" && grep -qF "| 3 | 2 | 1 |" "$R/summary"'
run_part 2 -- FAKE_SUMMARY=none
check "まとめを読めなければ、失敗で返す" '[[ $rc == 1 ]] && grep -q "通った件数を、まとめから読めない" "$R/summary"'

# 5. つなぎ目。check_wiring は、写しの ci.yml の崩れているところを1行ずつ出す（何も出なければよい）。
#    YAML の解析器を使わずに行で読むので、許す形だけを並べ、ほかの書き方（引用符付きの鍵、フロー形式など）は落とす
check_wiring() {
  local ci job step run lines n p
  ci="$(grep -vE '^ *#' "$T/copy/$Y")"
  [[ "$(grep -cE '^  ["'\'']?e2e["'\'']? *:' <<<"$ci")" == 1 ]] || echo "e2e のジョブがちょうど1つでない"
  job="$(awk '/^  e2e:$/{f=1; next} f && /^ ? ?[^ ]/{exit} f' <<<"$ci")"
  # ジョブの鍵は許すものだけ（continue-on-error・env などを足すと落ちる）
  lines="$(sed -nE 's/^    ([^ ][^:]*):.*$/\1/p; t; s/^    ([^ ].*)$/\1/p' <<<"$job" | tr '\n' ' ')"
  [[ "$lines" == "name strategy runs-on timeout-minutes needs if steps " ]] || echo "e2e のジョブの鍵が決まった並びでない：$lines"
  lines="$(awk '/^    if:/{f=1} /^    steps:/{exit} f' <<<"$job")"
  [[ "$lines" == "    if: >-
      \${{ !cancelled() && needs.changes.outputs.e2e != 'false'
      && (needs.backend.result == 'success' || needs.backend.result == 'skipped')
      && (needs.frontend.result == 'success' || needs.frontend.result == 'skipped') }}" ]] || echo "e2e のジョブの if が決まった形でない"
  # マトリクス → ジョブ。組の番号は1からの続き番号で、数はジョブの名前と同じ。スクリプトの組の数と同じことは、下の「全件」で確かめる
  lines="$(awk '/^    strategy:/{f=1} f && /^    [^ ]/ && !/^    strategy:/{exit} f' <<<"$job")"
  n="$(grep -oE '[0-9]+' <<<"$(grep -E '^        part: ' <<<"$lines")" | tail -n1)"
  n="${n:-0}"
  p="$(seq -s ', ' 1 "$n")"
  [[ "$lines" == $'    strategy:\n      fail-fast: false\n      matrix:\n        part: ['"$p"']' ]] || echo "マトリクスが決まった形（fail-fast: false と、1からの続き番号の part だけ）でない"
  grep -qxF "    name: 画面の通し試験（ブラウザ \${{ matrix.part }}/$n）" <<<"$job" || echo "ジョブの名前の組の数が、マトリクスと違う"
  # ジョブ → 環境変数。読む形を除いて残るのは、手順の env の1行だけ
  lines="$(sed -E 's/\$\{ZERO_E2E_PART\}//g; s/\$ZERO_E2E_PART([^A-Za-z0-9_]|$)/\1/g' <<<"$ci" | grep -F ZERO_E2E_PART)"
  [[ "$lines" == '          ZERO_E2E_PART: ${{ matrix.part }}' ]] || echo "ZERO_E2E_PART が、手順の env の \${{ matrix.part }} の1か所だけで決まっていない"
  # 手順の中身を丸ごと決まった形と比べる（if・continue-on-error・ほかの env・|| true などは落ちる）
  [[ "$(grep -cE '^ *- .*name: *["'\'']?通し試験' <<<"$job")" == 1 ]] || echo "「通し試験」の手順がちょうど1つでない"
  step="$(awk '/^      - name: 通し試験（web\/e2e\/\*\.e2e\.ts）$/{f=1; next} f && /^ {0,6}[^ ]/{exit} f' <<<"$job")"
  run='scripts/ci-e2e-tests.sh "$ZERO_E2E_PART"'
  lines="        env:
          ZERO_SCREENS_ROOT: \${{ runner.temp }}/zero-screens
          ZERO_E2E_PART: \${{ matrix.part }}
        run: $run"
  [[ "$step" == "$lines" ]] || echo "「通し試験」の手順が決まった形でない"
  # 失敗の記録の名前は組ごとに分ける（同じ名前だと、2つ目の組の記録を残せない）
  grep -qxF "          name: e2e-results-\${{ matrix.part }}" <<<"$job" || echo "失敗の記録の名前が組ごとに分かれていない"
  # スクリプトの引数 → --shard。手順の run を、マトリクスの番号ごとに、GitHub と同じ bash -e で動かす
  : >"$T/ran-all"
  for ((p = 1; p <= n; p++)); do
    run_step "$run" "$p"
    (( rc == 0 )) || echo "組${p}の手順が通らない（終了コード ${rc}）：$(grep -m1 '::error::' "$R/out")"
    cat "$R/ran" >>"$T/ran-all"
    run_step "$run" "$p" FAKE_RUN_RC=7
    (( rc == 7 )) || echo "組${p}の試験が落ちても、手順が失敗で返らない（終了コード ${rc}）"
  done
  LC_ALL=C sort "$T/ran-all" | cmp -s - <(LC_ALL=C sort "$T/catalog") || echo "すべてのジョブで流れた試験を合わせても、全件が1回ずつにならない"
}
run_step() { # <run の中身> <組> [環境変数の指定…]
  local run="$1" p="$2"
  shift 2
  fresh
  (cd "$T/copy" && env "$@" FAKE_DIR="$R" FAKE_CATALOG="$T/catalog" GITHUB_STEP_SUMMARY="$R/summary" ZERO_E2E_PART="$p" \
    timeout 60 bash -e -c "$run") >"$R/out" 2>&1
  rc=$?
}
copy
wiring="$(check_wiring)"
check "つなぎ目：マトリクスの番号から --shard までがつながり、すべてのジョブを合わせて全件が1回ずつ流れる" '[[ -z "$wiring" ]]'
[[ -z "$wiring" ]] || sed 's/^/       /' <<<"$wiring"

# 6. わざと壊す。broken <説明> <落ちる理由> <壊すファイル> <perl の式>：写しを壊し、check_wiring がその理由を出すこと
#    （写しが変わっていなければ、壊せていないので失敗にする）。e2e のジョブより後ろだけを変えるときは (?<=\n  e2e:\n) から数える
broken() {
  local reason="$2"
  copy
  perl -0pi -e "$4" "$T/copy/$3"
  if cmp -s "$src/$3" "$T/copy/$3"; then echo "FAIL - 壊せていない：$1"; fails=$((fails + 1)); return; fi
  wiring="$(check_wiring)"
  check "壊すと落ちる：$1" 'grep -qF -- "$reason" <<<"$wiring"'
  grep -qF -- "$reason" <<<"$wiring" || sed 's/^/       /' <<<"$wiring"
}
reason="マトリクスが決まった形"
broken "マトリクスから途中の組を消す" "$reason" $Y 's/part: \[1, 2, 3, 4, 5, 6\]\n/part: [1, 3, 4, 5, 6]\n/'
broken "マトリクスに同じ組を2回書く" "$reason" $Y 's/part: \[1, 2, 3, 4, 5, 6\]\n/part: [1, 1, 3, 4, 5, 6]\n/'
broken "マトリクスに exclude を足す" "$reason" $Y 's/(        part: \[1, 2, 3, 4, 5, 6\]\n)/$1        exclude: [{part: 2}]\n/'
broken "マトリクスから最後の組を消す（名前も合わせる）" "全件が1回ずつにならない" $Y 's/part: \[1, 2, 3, 4, 5, 6\]\n/part: [1, 2, 3, 4, 5]\n/; s|(ブラウザ \$\{\{ matrix.part \}\})/6|$1/5|'
broken "マトリクスに組を足して、スクリプトに足さない" "組7の手順が通らない（終了コード 2）" $Y 's/part: \[1, 2, 3, 4, 5, 6\]\n/part: [1, 2, 3, 4, 5, 6, 7]\n/'
broken "ジョブの名前の組の数を変えない" "ジョブの名前の組の数が、マトリクスと違う" $Y 's|(ブラウザ \$\{\{ matrix.part \}\})/6|$1/5|'
broken "スクリプトの組の数だけを増やす（最後の組が流れない）" "全件が1回ずつにならない" $S 's/\nparts=6\n/\nparts=7\n/'
broken "スクリプトの組の数だけを減らす" "組6の手順が通らない（終了コード 2）" $S 's/\nparts=6\n/\nparts=5\n/'
reason="e2e のジョブの鍵が決まった並びでない"
broken "ジョブに continue-on-error を足す" "$reason" $Y 's/(\n  e2e:\n)/$1    continue-on-error: true\n/'
broken "ジョブに引用符付きの鍵で continue-on-error を足す" "$reason" $Y 's/(\n  e2e:\n)/$1    "continue-on-error": true\n/'
broken "ジョブの env で組を決める" "$reason" $Y 's/(\n  e2e:\n)/$1    env: { ZERO_E2E_PART: 1 }\n/'
broken "ジョブの if に組の条件を足す" "e2e のジョブの if が決まった形でない" $Y 's/(needs\.changes\.outputs\.e2e != .false.)/$1 && matrix.part == 1/'
reason="ZERO_E2E_PART が、手順の env"
broken "ZERO_E2E_PART を 1 に固定する" "$reason" $Y 's/ZERO_E2E_PART: \$\{\{ matrix\.part \}\}/ZERO_E2E_PART: "1"/'
broken "前の手順が GITHUB_ENV で ZERO_E2E_PART を決める" "$reason" $Y 's/(      - name: アプリを架空データで起動する\n)/      - run: echo ZERO_E2E_PART=1 >>"\$GITHUB_ENV"\n$1/'
reason="「通し試験」の手順が決まった形でない"
broken "手順に continue-on-error を足す" "$reason" $Y 's/(      - name: 通し試験（web[^\n]*\n)/$1        continue-on-error: true\n/'
broken "手順に if を足す" "$reason" $Y 's/(      - name: 通し試験（web[^\n]*\n)/$1        if: matrix.part == 1\n/'
broken "スクリプトに固定の番号を渡す" "$reason" $Y 's/(ci-e2e-tests\.sh) "\$ZERO_E2E_PART"/$1 1/'
broken "スクリプトの失敗を握りつぶす（|| true）" "$reason" $Y 's/(ci-e2e-tests\.sh "\$ZERO_E2E_PART")/$1 || true/'
broken "スクリプトを通さず、全体を流さない dev-app.sh の1つの組だけにする" "$reason" $Y 's/run: scripts\/ci-e2e-tests\.sh "\$ZERO_E2E_PART"/run: scripts\/dev-app.sh e2e --shard=1\/6/'
broken "失敗の記録の名前を1つにする" "失敗の記録の名前が組ごとに" $Y 's/e2e-results-\$\{\{ matrix\.part \}\}/e2e-results/'
broken "スクリプトが試験の失敗を握りつぶす" "組1の試験が落ちても、手順が失敗で返らない" $S 's/exit "\$run_rc"/exit 0/'
broken "スクリプトのパイプの失敗を見ない" "組1の試験が落ちても、手順が失敗で返らない" $S 's/set -euo pipefail/set -eu/'
broken "スクリプトが、いつも組1を流す" "が一覧（3）と違う" $S 's/e2e "--shard=\$part/e2e "--shard=1/'
broken "流す側の組の数が、一覧の側と違う" "が一覧（5）と違う" $S 's/e2e "--shard=\$part\/\$parts"/e2e "--shard=\$part\/4"/'

if (( fails > 0 )); then
  echo "test-ci-e2e-tests: ${fails} 件失敗" >&2
  exit 1
fi
echo "test-ci-e2e-tests: すべて通過"
