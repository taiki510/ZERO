#!/usr/bin/env bash
# scripts/heavy-slot.sh（担当が手元で流す重い試験の同時実行の上限。#638）の試験。
# 使い捨ての枠の置き場（ZERO_HEAVY_SLOT_DIR）で、本物の flock を使って確かめる。重い試験そのものは流さない。
#   - 上限まで取れ、上限に達したら空くまで待ち、待ったことと待った時間を出す
#   - 待ちの上限を超えたら、流さずに失敗で返す（永久に待たない）
#   - 枠を持ったプロセスが止められたら（SIGKILL でも）枠が外れる
#   - 9>&- を付けて動かした子が残っても、枠は外れる（付けないと外れない＝付ける理由）
#   - 設定の誤りは失敗で返す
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
unset ZERO_HEAVY_SLOTS ZERO_HEAVY_WAIT_MAX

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

# 1. 既定は2つ。2つ取られていると3つ目は待ち、1つ空くと取れる
hold a; hold b
wait_for "$T/a.got" && wait_for "$T/b.got"; r=$?
check "既定の上限（2つ）までは待たずに取れる" '[[ $r == 0 ]] && grep -q "待った時間 0秒" "$T/a.out" && grep -q "待った時間 0秒" "$T/b.out"'
( sleep 3; touch "$T/a.release" ) &
pids+=($!)
start=$SECONDS
out3="$(acquire_once 2>&1)"; r3=$?
el=$((SECONDS - start))
check "上限に達していると、空くまで待ってから取り、待っていることと待った時間を出す" \
  '[[ $r3 == 0 && $el -ge 2 ]] && grep -q "空くまで待ちます" <<<"$out3" && grep -Eq "待った時間 [2-9][0-9]*秒" <<<"$out3"'
check "待っている間、今の持ち主（作業コピー・区間）を出す" 'grep -q "区間=持ち主 b" <<<"$out3"'
touch "$T/b.release"; wait

# 2. 待ちの上限：上限を超えたら、流さずに失敗で返す
pids=()
hold c ZERO_HEAVY_SLOTS=1
wait_for "$T/c.got"
start=$SECONDS
out4="$(ZERO_HEAVY_SLOTS=1 ZERO_HEAVY_WAIT_MAX=2 acquire_once 2>&1)"; r4=$?
el=$((SECONDS - start))
check "待ちの上限を超えたら、試験を流さずに失敗で返す（永久に待たない）" \
  '[[ $r4 != 0 && $el -ge 2 && $el -le 6 ]] && grep -q "待ちの上限（2秒）に達した" <<<"$out4"'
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
for v in "ZERO_HEAVY_SLOTS=0" "ZERO_HEAVY_SLOTS=abc" "ZERO_HEAVY_WAIT_MAX=-1" "ZERO_HEAVY_POLL=0"; do
  env "$v" bash -c 'source "$1/scripts/heavy-slot.sh"; heavy_slot_acquire "誤り"' _ "$src" >/dev/null 2>&1 && bad=$((bad + 1))
done
check "上限・待ちの上限・間隔の値が誤っていたら、失敗で返す" '[[ $bad == 0 ]]'

# 7. verify.sh：重い区間の前に枠を取り、ビルド・試験はそのまま流し、枠を持つ間のコマンドは記述子9を渡さない
V="$src/scripts/verify.sh"
order="$(grep -nE '^ *(heavy_slot_acquire|heavy_slot_release|dotnet (build|test)|docker build|scripts/dev-app\.sh (up|e2e))' "$V" | sed -E 's/^[0-9]+: *//; s/ .*//')"
check "verify.sh は、バックエンドのビルド・試験とコンテナのビルド・通し試験の前に枠を取り、後で返す" \
  '[[ "$(tr "\n" " " <<<"$order")" == "heavy_slot_acquire dotnet dotnet heavy_slot_release heavy_slot_acquire docker scripts/dev-app.sh scripts/dev-app.sh heavy_slot_release " ]]'
check "verify.sh は、バックエンドのビルド・試験を今までどおり流す（--no-build で Release の全件）" \
  'grep -qx "dotnet build --no-restore -c Release 9>&-" "$V" && grep -qx "dotnet test --no-build -c Release 9>&-" "$V"'
check "verify.sh は、枠を持つ間のコマンドに 9>&- を付ける" \
  '[[ -z "$(grep -E "^ *(dotnet (build|test)|docker build|scripts/dev-app\.sh (up|e2e))" "$V" | grep -v "9>&-$")" ]]'

if (( fails > 0 )); then
  echo "test-heavy-slot: ${fails} 件失敗" >&2
  exit 1
fi
echo "test-heavy-slot: すべて通過"
