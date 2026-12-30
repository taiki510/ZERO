#!/usr/bin/env bash
# scripts/heavy-slot.sh（担当が手元で流す重い試験の同時実行の上限。#638）の試験。
# 使い捨ての枠の置き場（ZERO_HEAVY_SLOT_DIR）で、本物の flock を使って確かめる。重い試験そのものは流さない。
#   - 上限まで取れ、上限に達したら空くまで待ち、待ったことと待った時間を出す
#   - 待ち始めた順に枠が渡る。待つ人が止められた・待ちの上限で止まったら、その順番は後ろを止めない（#1223）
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
unset ZERO_HEAVY_SLOTS ZERO_HEAVY_WAIT_UNTIL
# 順番や枠の外し方が壊れたときに、試験が既定の60分待ち続けず、落ちるようにする（既定の値は 10f で見る）
export ZERO_HEAVY_WAIT_MAX=60

# 枠を取って、合図のファイルができるまで持ち続けるプロセスを裏で動かす（$1：名前。残りは環境変数の指定。HOLD_DIR：動かす場所）
# 取った順を order に書く。
# 枠を持つ間は子を作らずに待つ（空の名前付きパイプを、時間を区切って読む）。sleep を子で動かすと、9>&- を付けていても、fork してから
# 9 を閉じるまでの間は子も枠を持つ。その間に親が SIGKILL されると、親が終わった後も枠が一瞬残り、3 が落ちた（#714）
hold() {
  local name="$1"; shift
  env "$@" bash -c '
    cd "${HOLD_DIR:-.}" || exit 1
    source "$1/scripts/heavy-slot.sh"
    mkfifo "$3/$2.idle" && exec 8<>"$3/$2.idle" || exit 1
    heavy_slot_acquire "持ち主 $2" >"$3/$2.out" 2>&1 || exit 1
    echo "$2" >>"$3/order"
    : >"$3/$2.got"
    while [[ ! -e "$3/$2.release" ]]; do read -r -t 0.2 -u 8; done
  ' _ "$src" "$name" "$T" &
  pids+=($!)
}
# 裏で動かした子（$1）が sleep になるのを待つ。リダイレクトは exec の前に済むので、sleep になっていれば 9>&- も済んでいる（#714）
wait_sleep() { local i; for ((i = 0; i < 100; i++)); do [[ "$(cat "/proc/$1/comm" 2>/dev/null)" == sleep ]] && return 0; sleep 0.1; done; return 1; }
wait_for() { local i; for ((i = 0; i < 100; i++)); do [[ -e "$1" ]] && return 0; sleep 0.1; done; return 1; }
acquire_once() { timeout 30 bash -c 'source "$1/scripts/heavy-slot.sh"; heavy_slot_acquire "試し"' _ "$src"; }
# 出力（$1）が、待たずに（1回目の試みで）枠を取れたものか。1回目で取れなければ必ず「空くまで待ちます」を出すので、それがないことで見る。
# 「待った時間 0秒」では見ない：整数秒の差なので、一瞬で取れても秒の境目をまたぐと1秒になる（#1453）
first_try() { [[ "$1" == *"を取りました"* && "$1" != *"空くまで待ちます"* ]]; }

# 1. 既定は1つ（#812 で2つから減らした）。上限まで取られていると次は待ち、1つ空くと取れる
#    （上限が2つのときの振る舞いは、b を ZERO_HEAVY_SLOTS=2 で取って確かめる。既定の数は 1b で確かめる）
hold a; wait_for "$T/a.got"
hold b ZERO_HEAVY_SLOTS=2
wait_for "$T/b.got"; r=$?
check "上限までは待たずに取れる（既定の1つ目、上限2つの2つ目）" '[[ $r == 0 ]] && first_try "$(<"$T/a.out")" && first_try "$(<"$T/b.out")" && grep -q "枠 1/1" "$T/a.out" && grep -q "枠 2/2" "$T/b.out"'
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
check "締め切り（ZERO_HEAVY_WAIT_UNTIL）を過ぎたら、待ちの上限（ここでは60秒）の前でも、流さずに終了コード75で返す" \
  '[[ $r4b == 75 && $el -ge 1 && $el -le 6 ]] && grep -q "待ちの上限（締め切り" <<<"$out4b"'
out5="$(ZERO_HEAVY_SLOTS=2 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r5=$?
check "ZERO_HEAVY_SLOTS で上限を変えられる（1つ持たれていても、2つにすれば取れる）" '[[ $r5 == 0 ]] && grep -q "枠 2/2" <<<"$out5"'

# 3. 枠を持ったプロセスを SIGKILL で止めると、枠が外れる（区切り・時間切れで止められた担当）
kill -9 "${pids[0]}"; wait "${pids[0]}" 2>/dev/null
out6="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r6=$?
check "枠を持ったプロセスが止められたら（SIGKILL）、枠は残らず、すぐ取れる" '[[ $r6 == 0 ]] && first_try "$out6"'

# 4. 9>&- を付けて動かした子が残っても、枠は外れる。付けないと子が持ち続ける（verify.sh が付ける理由）
bash -c 'source "$1/scripts/heavy-slot.sh"; ZERO_HEAVY_SLOTS=1 heavy_slot_acquire "子を残す" >/dev/null
  sleep 30 9>&- >/dev/null 2>&1 &
  echo $! >"$2/child1.pid"' _ "$src" "$T"
pids+=("$(cat "$T/child1.pid")")
wait_sleep "$(cat "$T/child1.pid")"; r7w=$?
out7="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=0 acquire_once 2>&1)"; r7=$?
check "9>&- を付けて動かした子が残っても、親が終われば枠は外れる" '[[ $r7w == 0 && $r7 == 0 ]]'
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
# 手元の verify は選べないときに全件を流し、CI は組に分けて流すので、見込み（heavy_reserve）は CI の上限でなく手元の時間に合わせる
# （#947 の段2）。手元の実測がたまるまでは CI の測った値で代える：ビルドと全件の試験 2536秒（90＋1210＋1236）と軽い手順 300秒
heavy_max=2536
light_allowance=300
check "枠を取った後の見込み（heavy_reserve）が、重い区間の最長と軽い手順の和以上で、枠の待ちに540秒以上残る" \
  '[[ -n "$hr" ]] && (( hr >= heavy_max + light_allowance && ht - hr - 60 >= 540 ))'
# CI の上限は「準備3分＋試験の段の最長の1.5倍」以上（設計の 3.7。1.5倍は #603）。最長は GitHub のホストランナーで測った値で（5組のときの最長。6組にして短くなったが、余裕として残す）、
# 延びたら上限と合わせて直す
ci_test_max=790
check "CI のバックエンドのジョブの上限が、準備＋試験の段の最長の1.5倍以上" \
  '[[ -n "$ci_backend" ]] && (( ci_backend * 60 >= 180 + ci_test_max * 3 / 2 ))'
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
check "run が終わると枠を返し、次がすぐ取れる" '[[ $r == 0 ]] && first_try "$out_run"'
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

# 10. 順番（#1223）：待ち始めた順に渡る。止められた・待つのをやめた人の順番は残らず、後ろを止めない。
#     空きを見に行く間隔を先の人ほど長くするので、順番がなければ（空いた瞬間に見に来た人が取るなら）後の人が先に取る
# 待っている（番号札を取って、待つ知らせを出した）ことを確かめてから次に進む
waiting() { local i; for ((i = 0; i < 100; i++)); do grep -q "空くまで待ちます" "$T/$1.out" 2>/dev/null && return 0; sleep 0.1; done; return 1; }
queue() { local n="$1"; hold "$@"; waiting "$n"; }
mkdir -p "$T/w1" "$T/w2"

# 10a. 3人が順に待つ
export ZERO_HEAVY_SLOT_DIR="$T/slots-a"
hold o0; wait_for "$T/o0.got"
queue o1 ZERO_HEAVY_POLL=4; q1=$?
queue o2 ZERO_HEAVY_POLL=2; q2=$?
queue o3 ZERO_HEAVY_POLL=1; q3=$?
touch "$T/o1.release" "$T/o2.release" "$T/o3.release"
: >"$T/order"
touch "$T/o0.release"
wait_for "$T/o3.got"
check "待ち始めた順に枠が渡る（後から来て、短い間隔で見に来る人が先に取らない）" \
  '[[ "$q1$q2$q3" == 000 && "$(tr "\n" " " <"$T/order")" == "o1 o2 o3 " ]]'
check "待つ人に、先に待っている人の数を出す" 'grep -q "先に待っている人 0人" "$T/o1.out" && grep -q "先に待っている人 2人" "$T/o3.out"'
check "枠を取った人の番号札は残らない" '! ls "$T/slots-a"/wait-* >/dev/null 2>&1'

# 10b. 先に待っていた人が、SIGKILL で止められた（sleep の途中。sleep が札を持ち続けない）・待ちの上限でやめた
export ZERO_HEAVY_SLOT_DIR="$T/slots-b"
hold p0; wait_for "$T/p0.got"
queue p1 ZERO_HEAVY_POLL=30; p1pid="${pids[-1]}"
queue p2 ZERO_HEAVY_WAIT_MAX=2; p2pid="${pids[-1]}"
# p3 は別の作業コピーから待つ。同じだと、混んで p3 が並ぶ前に p2 が上限でやめたとき、p3 が p2 の札に戻り、残る札が1枚減って落ちる（#1453）
queue p3 HOLD_DIR="$T/w1"
sleep 0.5 # p1 が sleep に入るのを待つ（入る前に止めても結果は同じで、確かめが弱くなるだけ）
kill -9 "$p1pid"; wait "$p1pid" 2>/dev/null
wait "$p2pid"; p2rc=$?
left="$(ls "$T/slots-b" | grep -c '^wait-')"
touch "$T/p3.release" "$T/p0.release"
wait_for "$T/p3.got"; r=$?
check "先に待っていた人が止められた（SIGKILL）・待ちの上限でやめたとき、札のファイルが残っていても、次の人がすぐ取れる" \
  '[[ $p2rc == 1 && $left == 3 && $r == 0 && ! -e "$T/p1.got" && ! -e "$T/p2.got" ]]'

# 10c. 待ちの上限でやめた人が、同じ作業コピーから待ち直すと、前の順番に戻る。期限を過ぎた札には戻れない
for keep in fresh stale; do
  export ZERO_HEAVY_SLOT_DIR="$T/slots-$keep"
  hold "$keep-0"; wait_for "$T/$keep-0.got"
  queue "$keep-1" HOLD_DIR="$T/w1" ZERO_HEAVY_WAIT_MAX=0; wait "${pids[-1]}"
  queue "$keep-2" HOLD_DIR="$T/w2" ZERO_HEAVY_POLL=2
  [[ "$keep" == stale ]] && echo "$(( $(date +%s) - 1801 )) $T/w1" >"$T/slots-$keep/wait-1"
  queue "$keep-3" HOLD_DIR="$T/w1"
  touch "$T/$keep-2.release" "$T/$keep-3.release"
  : >"$T/order"
  touch "$T/$keep-0.release"
  wait_for "$T/$keep-2.got"; wait_for "$T/$keep-3.got"
  cp "$T/order" "$T/order-$keep"
done
check "待ちの上限でやめた人が、同じ作業コピーから待ち直すと、前の順番に戻る" \
  '[[ "$(tr "\n" " " <"$T/order-fresh")" == "fresh-3 fresh-2 " ]] && grep -q "前に待っていた順番" "$T/fresh-3.out"'
check "30分を過ぎた札の順番には戻れず、後ろに並ぶ" \
  '[[ "$(tr "\n" " " <"$T/order-stale")" == "stale-2 stale-3 " ]] && ! grep -q "前に待っていた順番" "$T/stale-3.out"'

# 10d. 同じ作業コピーから2つ同時に待っても、待っている人の札は横取りしない（別の番号になる）
export ZERO_HEAVY_SLOT_DIR="$T/slots-d"
hold s0; wait_for "$T/s0.got"
queue s1; queue s2
check "今も待っている人の番号には、同じ作業コピーからでも割り込めない" \
  '[[ -e "$T/slots-d/wait-1" && -e "$T/slots-d/wait-2" ]] && ! grep -q "前に待っていた順番" "$T/s2.out"'
touch "$T/s0.release" "$T/s1.release" "$T/s2.release"
wait_for "$T/s2.got"

# 10e. verify.sh と同じ set -euo pipefail の下でも、待ってから取れる（途中の条件式の偽で止まらない）。取った後に札の記述子を残さない
export ZERO_HEAVY_SLOT_DIR="$T/slots-e"
hold e0; wait_for "$T/e0.got"
( sleep 2; touch "$T/e0.release" ) &
pids+=($!)
oute="$(timeout 30 bash -c 'set -euo pipefail; source "$1/scripts/heavy-slot.sh"; heavy_slot_acquire "厳しい設定"
  for fd in 5 6 7; do [[ ! -e "/proc/$$/fd/$fd" ]] || echo "残り $fd"; done; echo 続き' _ "$src" 2>&1)"; re=$?
check "set -euo pipefail の下でも待ってから取れ、順番の記述子（5〜7）を残さない" \
  '[[ $re == 0 ]] && grep -q "続き" <<<"$oute" && ! grep -q "残り" <<<"$oute"'
export ZERO_HEAVY_SLOT_DIR="$T/slots"

# 10f. 待ちの上限の既定は、全件の試験1本が枠を持つ時間（#1223 で報告された最長50分）より長い
wm="$(sed -nE 's/.*ZERO_HEAVY_WAIT_MAX:-([0-9]+)\}.*/\1/p' "$hs")"
check "待ちの上限の既定が、全件の試験1本が枠を持つ時間（50分）より長い" '[[ -n "$wm" ]] && (( wm > 3000 && wm > heavy_max ))'

# 11. CI のバックエンドのジョブは、ジョブごとに別の仮想マシン（GitHub のホストランナー）で動くので、この枠を通さない（#1054）。
#     「テスト」の手順の中身と、試験の失敗が失敗で返ることは scripts/test-ci-backend-tests.sh が見る
CI="$src/.github/workflows/ci.yml"
check "CI のバックエンドのジョブは、ホストランナーに固定され、枠の設定（ZERO_HEAVY_*）を持たない" \
  '[[ "$(awk "/^  backend:/{b=1} b && /^    runs-on:/{print \$2; exit}" "$CI")" == ubuntu-24.04 ]] && ! grep -q "ZERO_HEAVY_" "$CI"'
check "CI のバックエンドの DB は、データを tmpfs に置き、名前のないボリュームを残さない" \
  'awk "/^  backend:/{b=1} b && /^    steps:/{exit} b" "$CI" | grep -qE "^          --tmpfs /var/lib/postgresql/data(:|$)"'

if (( fails > 0 )); then
  echo "test-heavy-slot: ${fails} 件失敗" >&2
  exit 1
fi
echo "test-heavy-slot: すべて通過"
