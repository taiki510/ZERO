#!/usr/bin/env bash
# scripts/heavy-slot.sh（担当が手元で流す重い試験の同時実行の上限。#638）の試験。
# 使い捨ての枠の置き場（ZERO_HEAVY_SLOT_DIR）で、本物の flock を使って確かめる。重い試験そのものは流さない。
#   - 上限まで取れ、上限に達したら空くまで待ち、待ったことと待った時間を出す
#   - 待ちの上限を超えたら、流さずに失敗で返す（永久に待たない）
#   - 枠を持ったプロセスが止められたら（SIGKILL でも）枠が外れる
#   - 9>&- を付けて動かした子が残っても、枠は外れる（付けないと外れない＝付ける理由）
#   - 設定の誤りは失敗で返す
#   - 待ちの上限・締め切り（ZERO_HEAVY_WAIT_UNTIL）で止まったら、終了コード 75 で返す
#   - 担当の終わりのフック（require-verify.sh）：締め切りを「フックの上限 − 枠を取った後の見込み − 60秒」で渡し、
#     枠が空かずに止まった verify は失敗に数えずに止める。フックの上限の値が設定・役割の定義と一致する
#   - verify.sh が重い区間の前に枠を取り、ビルド・試験を今までどおり流す
# CI（.github/workflows/ci.yml の ops-scripts）と verify.sh で動く。
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
command -v flock >/dev/null 2>&1 || { echo "test-heavy-slot: flock がありません（util-linux）" >&2; exit 1; }

T="$(mktemp -d)"
pids=()
cleanup() { for p in "${pids[@]}"; do kill -9 "$p" 2>/dev/null; done; wait 2>/dev/null; rm -rf "$T"; }
trap cleanup EXIT

fails=0
check() {
  if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; fails=$((fails + 1)); fi
}

export ZERO_HEAVY_SLOT_DIR="$T/slots" ZERO_HEAVY_POLL=1
unset ZERO_HEAVY_SLOTS ZERO_HEAVY_WAIT_MAX ZERO_HEAVY_WAIT_UNTIL

# 枠を取って、合図のファイルができるまで持ち続けるプロセスを裏で動かす（$1：名前。残りは環境変数の指定）
hold() {
  local name="$1"; shift
  env "$@" bash -c '
    source "$1/scripts/heavy-slot.sh"
    heavy_slot_acquire "持ち主 $2" >"$3/$2.out" 2>&1 || exit 1
    touch "$3/$2.got"
    while [[ ! -e "$3/$2.release" ]]; do sleep 0.2 9>&-; done
  ' _ "$src" "$name" "$T" &
  pids+=($!)
}
wait_for() { local i; for ((i = 0; i < 100; i++)); do [[ -e "$1" ]] && return 0; sleep 0.1; done; return 1; }
acquire_once() { timeout 30 bash -c 'source "$1/scripts/heavy-slot.sh"; heavy_slot_acquire "試し"' _ "$src"; }

# 1. 既定は1つ（#812 で2つから減らした）。上限まで取られていると次は待ち、1つ空くと取れる
#    （上限が2つのときの振る舞いは、b を ZERO_HEAVY_SLOTS=2 で取って確かめる。既定の数は 1b で確かめる）
hold a; wait_for "$T/a.got"
hold b ZERO_HEAVY_SLOTS=2
wait_for "$T/b.got"; r=$?
check "上限までは待たずに取れる（既定の1つ目、上限2つの2つ目）" '[[ $r == 0 ]] && grep -q "待った時間 0秒" "$T/a.out" && grep -q "待った時間 0秒" "$T/b.out" && grep -q "枠 1/1" "$T/a.out" && grep -q "枠 2/2" "$T/b.out"'
out1b="$(ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r1b=$?
check "既定の上限は1つ（1つ持たれていれば、既定では取れない）" '[[ $r1b == 75 ]] && grep -q "枠（1つ）がすべて使われている" <<<"$out1b"'
( sleep 3; touch "$T/a.release" ) &
pids+=($!)
start=$SECONDS
out3="$(acquire_once 2>&1)"; r3=$?
el=$((SECONDS - start))
check "上限に達していると、空くまで待ってから取り、待っていることと待った時間を出す" \
  '[[ $r3 == 0 && $el -ge 2 ]] && grep -q "空くまで待ちます" <<<"$out3" && grep -Eq "待った時間 [2-9][0-9]*秒" <<<"$out3"'
check "待っている間、今の持ち主（作業コピー・区間）を出す" 'grep -q "区間=持ち主 a" <<<"$out3"'
touch "$T/b.release"; wait

# 2. 待ちの上限：上限を超えたら、流さずに失敗で返す
pids=()
hold c ZERO_HEAVY_SLOTS=1
wait_for "$T/c.got"
start=$SECONDS
out4="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=2 acquire_once 2>&1)"; r4=$?
el=$((SECONDS - start))
check "待ちの上限を超えたら、試験を流さずに失敗（終了コード75）で返す（永久に待たない）" \
  '[[ $r4 == 75 && $el -ge 2 && $el -le 6 ]] && grep -q "待ちの上限（2秒）に達した" <<<"$out4"'
start=$SECONDS
out4b="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_UNTIL=$(( $(date +%s) + 2 )) acquire_once 2>&1)"; r4b=$?
el=$((SECONDS - start))
check "締め切り（ZERO_HEAVY_WAIT_UNTIL）を過ぎたら、待ちの上限（既定900秒）の前でも、流さずに終了コード75で返す" \
  '[[ $r4b == 75 && $el -ge 1 && $el -le 6 ]] && grep -q "待ちの上限（締め切り" <<<"$out4b"'
out5="$(ZERO_HEAVY_SLOTS=2 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r5=$?
check "ZERO_HEAVY_SLOTS で上限を変えられる（1つ持たれていても、2つにすれば取れる）" '[[ $r5 == 0 ]] && grep -q "枠 2/2" <<<"$out5"'

# 3. 枠を持ったプロセスを SIGKILL で止めると、枠が外れる（区切り・時間切れで止められた担当）
kill -9 "${pids[0]}"; wait "${pids[0]}" 2>/dev/null
out6="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r6=$?
check "枠を持ったプロセスが止められたら（SIGKILL）、枠は残らず、すぐ取れる" '[[ $r6 == 0 ]] && grep -q "待った時間 0秒" <<<"$out6"'

# 4. 9>&- を付けて動かした子が残っても、枠は外れる。付けないと子が持ち続ける（verify.sh が付ける理由）
bash -c 'source "$1/scripts/heavy-slot.sh"; ZERO_HEAVY_SLOTS=1 heavy_slot_acquire "子を残す" >/dev/null
  sleep 30 9>&- >/dev/null 2>&1 &
  echo $! >"$2/child1.pid"' _ "$src" "$T"
pids+=("$(cat "$T/child1.pid")")
out7="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r7=$?
check "9>&- を付けて動かした子が残っても、親が終われば枠は外れる" '[[ $r7 == 0 ]]'
bash -c 'source "$1/scripts/heavy-slot.sh"; ZERO_HEAVY_SLOTS=1 heavy_slot_acquire "子を残す" >/dev/null
  sleep 30 >/dev/null 2>&1 &
  echo $! >"$2/child2.pid"' _ "$src" "$T"
pids+=("$(cat "$T/child2.pid")")
out8="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r8=$?
check "（対照）9>&- を付けずに動かした子は枠を持ち続ける" '[[ $r8 != 0 ]]'
kill -9 "$(cat "$T/child2.pid")" 2>/dev/null

# 5. heavy_slot_release で枠を返すと、同じプロセスが動いていても次が取れる
bash -c 'source "$1/scripts/heavy-slot.sh"; ZERO_HEAVY_SLOTS=1 heavy_slot_acquire "返す" >/dev/null; heavy_slot_release
  touch "$2/released"; sleep 3' _ "$src" "$T" &
pids+=($!)
wait_for "$T/released"
out9="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r9=$?
check "heavy_slot_release で返した枠は、すぐ次が取れる" '[[ $r9 == 0 ]]'

# 6. 設定の誤りは失敗で返す（上限なしに倒れない）
bad=0
for v in "ZERO_HEAVY_SLOTS=0" "ZERO_HEAVY_SLOTS=abc" "ZERO_HEAVY_WAIT_MAX=-1" "ZERO_HEAVY_POLL=0" "ZERO_HEAVY_WAIT_UNTIL=x1"; do
  env "$v" bash -c 'source "$1/scripts/heavy-slot.sh"; heavy_slot_acquire "誤り"' _ "$src" >/dev/null 2>&1; rc=$?
  # 誤りは 1（75 だと、フックが「枠が空かなかった」と取り違えて数えなくなる）
  [[ $rc == 1 ]] || bad=$((bad + 1))
done
check "上限・待ちの上限・間隔の値が誤っていたら、失敗で返す" '[[ $bad == 0 ]]'

# 7. verify.sh：重い区間の前に枠を取り、ビルド・試験はそのまま流し、枠を持つ間のコマンドは記述子9を渡さない
V="$src/scripts/verify.sh"
# 印を渡すための前置き（with_remote_flag。#747）は読み飛ばす
order="$(grep -nE '^ *(with_remote_flag )?(heavy_slot_acquire|heavy_slot_release|dotnet (build|test)|docker build|scripts/dev-app\.sh (up|e2e))' "$V" | sed -E 's/^[0-9]+: *//; s/^with_remote_flag //; s/ .*//')"
check "verify.sh は、バックエンドのビルド・試験とコンテナのビルド・通し試験の前に枠を取り、後で返す" \
  '[[ "$(tr "\n" " " <<<"$order")" == "heavy_slot_acquire dotnet dotnet dotnet dotnet dotnet heavy_slot_release heavy_slot_acquire docker scripts/dev-app.sh scripts/dev-app.sh heavy_slot_release " ]]'
# 行頭の空白を除いた verify.sh の行。許す形は完全一致で見る（前方一致には緩めない）
vlines="$(sed -E 's/^ +//' "$V")"
allowed_ok=true
for want in \
  'dotnet build --no-restore -c Release >"$build_log" 2>&1 9>&- || build_rc=$?' \
  'dotnet build-server shutdown 9>&- || true' \
  'dotnet build --no-restore -c Release -maxcpucount:2 9>&-' \
  'with_remote_flag dotnet test --no-build -c Release "${verify_filter[@]}" --filter-not-trait "Status=Pending" 9>&-' \
  'with_remote_flag dotnet test --no-build -c Release "${verify_filter[@]}" 9>&-'; do
  [[ "$(grep -cxF -- "$want" <<<"$vlines")" == 1 ]] || allowed_ok=false
done
check "verify.sh は、バックエンドのビルド・試験を流す（ビルド・MSB4166 の流し直し・受入ブランチの絞り込み・Release の試験。選んだ試験だけを流すことは scripts/test-verify-scope.sh が確かめる。許す5行の完全一致で、dotnet の行はそれだけ）" \
  '[[ "$allowed_ok" == true && "$(grep -E "^(with_remote_flag )?dotnet " <<<"$vlines" | grep -vcxF "dotnet restore --locked-mode")" == 5 ]]'
# コマンドの部分（||・;・| の前）が 9>&- で終わること。行のどこかにあればよい、にはしない
# （枠を取る前の dotnet restore は対象外。dotnet の行が増えれば、上の件数の検査が落ちる）
cmd_part() { grep -E "^ *(with_remote_flag )?(dotnet (build|test)|docker build|scripts/dev-app\.sh (up|e2e))" "$V" | sed -E 's/ *(\|\||;|\|).*$//'; }
check "verify.sh は、枠を持つ間のコマンド（dotnet・docker build・dev-app.sh）の、コマンドの部分が 9>&- で終わる" \
  '[[ -n "$(cmd_part)" && -z "$(cmd_part | grep -v "9>&-$")" ]]'

# 8. 担当の終わりのフック（require-verify.sh）と、フックの時間の上限（#638 のレビュー：待ち＋試験 < フックの上限）
RV="$src/.claude/hooks/require-verify.sh"
ht="$(sed -nE 's/^hook_timeout=([0-9]+)$/\1/p' "$RV")"
hr="$(sed -nE 's/^heavy_reserve=([0-9]+)$/\1/p' "$RV")"
ci_backend="$(awk '/^  backend:/{f=1} f && /timeout-minutes:/{print $2; exit}' "$src/.github/workflows/ci.yml")"
st_to="$(jq -r '.hooks.Stop[].hooks[] | select(.command | test("agent-role.sh\" stop$")) | .timeout' "$src/.claude/settings.json")"
sst_to="$(jq -r '.hooks.SubagentStop[].hooks[] | select(.command | test("agent-role.sh\" subagent-stop$")) | .timeout' "$src/.claude/settings.json")"
def_to="$(for f in developer qa; do awk '/require-verify.sh"/{getline; print $2}' "$src/.claude/agents/$f.md"; done | sort -u | tr '\n' ' ')"
check "フックの上限（require-verify.sh の hook_timeout）が、settings.json の Stop・SubagentStop と developer.md・qa.md の timeout と一致する" \
  '[[ -n "$ht" && "$st_to" == "$ht" && "$sst_to" == "$ht" && "$def_to" == "$ht " ]]'
# 手元の verify は全件を流し、CI は2つの組に分けて流すので、見込み（heavy_reserve）は CI の上限でなく手元の時間に合わせる
# （#947 の段2）。手元の実測がたまるまでは CI の測った値で代える：ビルドと全件の試験 2536秒（90＋1210＋1236）と軽い手順 300秒
heavy_max=2536
light_allowance=300
check "枠を取った後の見込み（heavy_reserve）が、重い区間の最長と軽い手順の和以上で、枠の待ちに540秒以上残る" \
  '[[ -n "$hr" ]] && (( hr >= heavy_max + light_allowance && ht - hr - 60 >= 540 ))'
# CI の上限は「準備2分＋枠の待ちの上限＋試験の段の最長の1.5倍」以上（設計の 3.7）。待ちの上限だけを延ばすと落ちる
ci_test_max=1236
ci_wait_max="$(sed -nE 's/^ +ZERO_HEAVY_WAIT_MAX: "([0-9]+)"$/\1/p' "$src/.github/workflows/ci.yml")"
check "CI のバックエンドのジョブの上限が、準備＋枠の待ちの上限＋試験の段の最長の1.5倍以上" \
  '[[ -n "$ci_backend" && "$ci_wait_max" =~ ^[0-9]+$ ]] && (( ci_backend * 60 >= 120 + ci_wait_max + ci_test_max * 3 / 2 ))'
# 時間切れの記録の手順（#946）が使う上限の値が、ジョブの timeout-minutes と一致する（推奨 R1：別々に直し忘れない）
ci_summary_to="$(grep -E '^ +ZERO_JOB_TIMEOUT_MINUTES: *' "$src/.github/workflows/ci.yml" | sed -E 's/^ +ZERO_JOB_TIMEOUT_MINUTES: *//' | sort -u | tr '\n' ' ')"
check "ci.yml の時間切れの記録の上限（ZERO_JOB_TIMEOUT_MINUTES）が、バックエンドのジョブの timeout-minutes と一致する" \
  '[[ -n "$ci_backend" && "$ci_summary_to" == "$ci_backend " ]]'

V="$T/rv-repo"
git init -q "$V" && mkdir -p "$V/scripts" || exit 1
# 偽の verify.sh：受け取った締め切りを書き、rc のファイルの終了コードで終わる（75 なら heavy-slot の文言も出す）
cat >"$V/scripts/verify.sh" <<FAKE
#!/usr/bin/env bash
echo "\${ZERO_HEAVY_WAIT_UNTIL:-なし}" >>"$T/rv-until"
rc="\$(cat "$T/rv-rc" 2>/dev/null || echo 0)"
[[ "\$rc" == 75 ]] && echo "heavy-slot: 待ちの上限（締め切り。540秒待った）に達したため、バックエンドのビルドと試験を流さずに止めます。" >&2
exit "\$rc"
FAKE
chmod +x "$V/scripts/verify.sh"
echo a >"$V/a.txt"
git -C "$V" add -A && git -C "$V" -c user.name=t -c user.email=t@example.invalid commit -qm a || exit 1
echo b >>"$V/a.txt"
rvt="$T/rv-tmp"; mkdir -p "$rvt"
rv() { echo "{\"cwd\":\"$V\"}" | env -u ZERO_AGENT_ID TMPDIR="$rvt" "$RV" 2>"$T/rv.err"; }
# 並行とみなす幅（5秒）の外で呼んだことにする（記録を10秒前に書いたことにする）
aged() { local f s t; for f in "$rvt"/zero-verify-*.noslot "$rvt"/zero-verify-*.failed; do
  [[ -f "$f" ]] || continue; read -r s t <"$f"; echo "$s $(( t - 10000000000 ))" >"$f"; done; }
echo 75 >"$T/rv-rc"
t0=$(date +%s); rv; r1=$?
u1="$(tail -n1 "$T/rv-until")"
check "フックは、枠の待ちの締め切りを「呼ばれた時刻＋フックの上限−見込み−60秒」で verify に渡す" \
  '[[ "$u1" =~ ^[0-9]+$ ]] && (( u1 >= t0 + ht - hr - 60 && u1 <= t0 + ht - hr - 58 ))'
check "枠が空かずに試験を流さなかった verify は、止めて（終わらせず）、失敗に数えない" \
  '[[ $r1 == 2 ]] && grep -q "試験を流さずに止まりました" "$T/rv.err" && ! ls "$rvt"/zero-verify-*.count >/dev/null 2>&1'
rv; r1b=$?
check "その直後（並行とみなす幅の中）に呼ばれたら、流さずに同じ結果で止める" '[[ $r1b == 2 && $(wc -l <"$T/rv-until") == 1 ]]'
n=0
for _ in 1 2 3; do aged; rv; [[ $? == 2 ]] && n=$((n + 1)); done
check "枠が空かないまま同じ状態で3回終えようとしても、毎回 verify を流し直して止める（3回目で終われる道に入らない）" \
  '[[ $n == 3 && $(wc -l <"$T/rv-until") == 4 ]] && ! ls "$rvt"/zero-verify-*.count >/dev/null 2>&1'
echo 1 >"$T/rv-rc"; aged
rv; r2=$?
check "（対照）ふつうの失敗（終了コード1）は、今までどおり失敗に数えて止める" '[[ $r2 == 2 && $(cat "$rvt"/zero-verify-*.count) == 1 ]]'
echo 0 >"$T/rv-rc"; echo c >>"$V/a.txt"
rv; r3=$?
check "verify が通れば終わりを認める" '[[ $r3 == 0 ]]'

# 9. 直接動かす形（#807）：bash scripts/heavy-slot.sh run <説明> -- <コマンド>
hs="$src/scripts/heavy-slot.sh"
o="$(ZERO_HEAVY_SLOTS=1 bash "$hs" run "試験の繰り返し" -- bash -c 'ls -l /proc/$$/fd/ | grep -c " 9 -> " ; exit 7' 2>"$T/run.err")"; r=$?
check "run は枠を取ってコマンドを動かし、コマンドの終了コードで終わり、記述子9を渡さない" '[[ $r == 7 && "$o" == 0 ]] && grep -q "枠 1/1 を取りました（試験の繰り返し" "$T/run.err"'
out_run="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 bash "$hs" run "続けて" -- true 2>&1)"; r=$?
check "run が終わると枠を返し、次がすぐ取れる" '[[ $r == 0 ]] && grep -q "待った時間 0秒" <<<"$out_run"'
hold r1 ZERO_HEAVY_SLOTS=1
wait_for "$T/r1.got"
ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=1 bash "$hs" run "ふさがり" -- touch "$T/run-ran" >/dev/null 2>&1; r=$?
check "枠がふさがったまま待ちの上限を過ぎたら、コマンドを動かさずに終了コード75" '[[ $r == 75 && ! -e "$T/run-ran" ]]'
touch "$T/r1.release"
bad=0
for a in "" "run" "run 説明" "run 説明 --" "run 説明 true" "go 説明 -- true"; do
  # shellcheck disable=SC2086
  bash "$hs" $a >/dev/null 2>&1; [[ $? == 2 ]] || bad=$((bad + 1))
done
check "run の引数の誤り（説明・-- ・コマンドがない、知らない動作）は終了コード2" '[[ $bad == 0 ]]'

# 10. CI のバックエンドのテストの手順（#812・#947）：同じ仮想マシンの CI の試験を2本までにする枠。枠を取れなければ、枠なしで流さず、
#     試験を流さずに失敗で返す（流さないまま通らない）。ci.yml から手順の run をそのまま取り出し、偽の dotnet で動かして確かめる。
#     組の番号から絞り込みまでのつなぎ目と、スクリプトの一覧の確かめは scripts/test-ci-backend-tests.sh が見る
CI="$src/.github/workflows/ci.yml"
ci_step="$(awk '/^  backend:/{b=1} b && /^      - name: テスト$/{s=1; next} s && /^      - /{exit} s && /^  [a-z]/{exit} s' "$CI")"
ci_run="$(awk '/^        run: \|$/{r=1; next} r && /^          /{sub(/^          /, ""); print; next} r{exit}' <<<"$ci_step")"
check "CI のテストの手順は、枠を2つ（ZERO_HEAVY_SLOTS）・待ちの上限を20分に決め、組ごとに流すスクリプトを、枠の記述子を渡さずに呼ぶ" \
  'grep -qx "          ZERO_HEAVY_SLOTS: \"2\"" <<<"$ci_step" && grep -qx "          ZERO_HEAVY_WAIT_MAX: \"1200\"" <<<"$ci_step" && grep -qxF "scripts/ci-backend-tests.sh \"\$ZERO_TEST_PART\" 9>&-" <<<"$ci_run"'
mkdir -p "$T/cibin" "$T/cihome"
# 偽の dotnet：一覧は組1・組2に1件ずつ（全件は2件）。流すときは FAKE_RC の終了コードで終わる
cat >"$T/cibin/dotnet" <<FAKE
#!/usr/bin/env bash
echo "dotnet \$*" >>"$T/ci-dotnet.log"
[[ -e /proc/\$\$/fd/9 ]] && echo "記述子9が渡っている" >>"$T/ci-dotnet.log"
case "\$*" in *--list-tests*) ;; *) exit "\${FAKE_RC:-0}" ;; esac
case "\$*" in
  *--filter-not-namespace*) printf '  B\nDiscovered 1 tests.\n' ;;
  *--filter-namespace*) printf '  A\nDiscovered 1 tests.\n' ;;
  *) printf '  A\n  B\nDiscovered 2 tests.\n' ;;
esac
FAKE
chmod +x "$T/cibin/dotnet"
ci_try() { # ci_try <待ちの上限> <組> [ホーム]：ci.yml の手順を、偽の dotnet と使い捨てのホームで動かす（枠の置き場はホームの下）
  rm -f "$T/ci-dotnet.log" "$T/ci-summary"
  (cd "$src" && env -u ZERO_HEAVY_SLOT_DIR HOME="${3:-$T/cihome}" PATH="$T/cibin:$PATH" GITHUB_RUN_ID=1 GITHUB_STEP_SUMMARY="$T/ci-summary" \
    ZERO_HEAVY_SLOTS=2 ZERO_HEAVY_WAIT_MAX="$1" ZERO_HEAVY_POLL=1 ZERO_TEST_PART="$2" timeout 60 bash -e -c "$ci_run") >"$T/ci.out" 2>&1
}
ran_part() { grep -v -- "--list-tests" "$T/ci-dotnet.log" 2>/dev/null; }
for p in 1 2; do
  flag=--filter-namespace; [[ $p == 1 ]] || flag=--filter-not-namespace
  ci_try 0 $p; r=$?
  check "CI の手順は、空いていれば枠を取って組${p}の試験を流す（枠の置き場は担当と別の ci-backend-slots）" \
    '[[ $r == 0 && "$(ran_part)" == "dotnet test --no-build -c Release $flag "*" --minimum-expected-tests 1" ]] && grep -q "枠 1/2 を取りました（CI のバックエンドの試験（組${p}。" "$T/ci.out" && [[ -e "$T/cihome/.local/state/zero/ci-backend-slots/slot-1" ]]'
  FAKE_RC=3 ci_try 0 $p; r=$?
  check "（対照）CI の手順は、組${p}の試験の失敗をそのまま失敗で返す" '[[ $r == 3 && -n "$(ran_part)" ]]'
done
hold ci1 ZERO_HEAVY_SLOTS=2 ZERO_HEAVY_SLOT_DIR="$T/cihome/.local/state/zero/ci-backend-slots"
hold ci2 ZERO_HEAVY_SLOTS=2 ZERO_HEAVY_SLOT_DIR="$T/cihome/.local/state/zero/ci-backend-slots"
wait_for "$T/ci1.got" && wait_for "$T/ci2.got"
for p in 1 2; do
  ci_try 1 $p; r=$?
  check "CI の手順は、2本が試験を流している間は待ち、待ちの上限を過ぎたら、dotnet を一度も呼ばずに失敗で返し、理由を要約に書く（組${p}）" \
    '[[ $r == 1 && ! -e "$T/ci-dotnet.log" ]] && grep -q "空くまで待ちます" "$T/ci.out" && grep -q "::error::枠が空かず" "$T/ci.out" && grep -q "^### 枠が空かず、試験を流していない（組${p}、待った 0 分）。失敗したジョブだけを流し直す" "$T/ci-summary"'
done
touch "$T/ci1.release" "$T/ci2.release"; wait
: >"$T/nothome"
ci_try 0 1 "$T/nothome"; r=$?
check "CI の手順は、枠のファイルを作れないときも、dotnet を一度も呼ばずに失敗で返し、理由を要約に書く" \
  '[[ $r == 1 && ! -e "$T/ci-dotnet.log" ]] && grep -q "^### 枠を取れず（終了コード 1）、試験を流していない（組1）" "$T/ci-summary"'
check "CI のバックエンドの DB は、データを tmpfs に置き、名前のないボリュームを残さない" \
  'awk "/^  backend:/{b=1} b && /^    steps:/{exit} b" "$CI" | grep -qE "^          --tmpfs /var/lib/postgresql/data(:|$)"'

if (( fails > 0 )); then
  echo "test-heavy-slot: ${fails} 件失敗" >&2
  exit 1
fi
echo "test-heavy-slot: すべて通過"
