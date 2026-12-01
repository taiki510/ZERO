#!/usr/bin/env bash
# 確認の式は check で後から eval するので、単一引用符の中の $ は意図どおり（SC2016）。USAGE_RC はその式の中で使う（SC2034）
# shellcheck disable=SC2016,SC2034
# 連続運転の仕組み（scripts/pm-loop.sh・pm-cycle.sh・usage-check.sh）を、偽の claude で試す（ADR-0011）。
# 本物の claude は呼ばない。一時フォルダに、偽の origin（ただのフォルダの bare リポジトリ）と、その複製を作り、
# HOME と PATH を一時フォルダに向けて動かす。待ち時間は数秒に縮める。所要は2分ほど。
#
# 使い方（Linux。bash・git・jq・flock・timeout が要る）：scripts/host/test-pm-loop.sh
#   作業コピーの今のファイル（コミットしていない変更も含む）を試す。CI（.github/workflows/ci.yml）でも動く。
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
real_git="$(command -v git)"
for cmd in git jq flock timeout tar; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "${cmd} がありません。" >&2; exit 1; }
done

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/home" "$T/fake"
export HOME="$T/home"
export PATH="$T/bin:/usr/local/bin:/usr/bin:/bin"
export ZT_FAKE_DIR="$T/fake" ZT_REAL_GIT="$real_git"
export GIT_CONFIG_NOSYSTEM=1
unset CLAUDE_CODE_OAUTH_TOKEN ANTHROPIC_API_KEY ZERO_LOOP_FAILS ZERO_LOOP_ITERATION
F="$T/fake"
G() { "$real_git" -c user.name=test -c user.email=test@example.invalid "$@"; }

# 偽の claude：使用量の問い合わせ（stream-json）には $F/probe.out を、PMの起動には $F/pm.out を返す
cat >"$T/bin/claude" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
if [[ " $* " == *" stream-json "* ]]; then
  echo "$(date +%s) probe cwd=$PWD files=$(ls -A | wc -l) args=$*" >>"$F/calls.log"
  cat "$F/probe.out" 2>/dev/null
  exit "$(cat "$F/probe.rc" 2>/dev/null || echo 0)"
fi
echo "$(date +%s) pm args=$*" >>"$F/calls.log"
ls -l "/proc/$$/fd" >"$F/fds.txt" 2>/dev/null
if [[ -f "$F/pm.hook" ]]; then bash "$F/pm.hook"; fi
sleep "$(cat "$F/pm.sleep" 2>/dev/null || echo 0)"
cat "$F/pm.out"
exit "$(cat "$F/pm.rc" 2>/dev/null || echo 0)"
EOF
# 偽の git：$F/git-hang があれば、pull で応答を待ち続ける（ネットワークの不調のまね）
cat >"$T/bin/git" <<'EOF'
#!/usr/bin/env bash
if [[ -f "$ZT_FAKE_DIR/git-hang" && " $* " == *" pull "* ]]; then sleep 60; fi
exec "$ZT_REAL_GIT" "$@"
EOF
chmod +x "$T/bin/claude" "$T/bin/git"

if [[ "$(command -v claude)" != "$T/bin/claude" ]]; then
  echo "偽の claude が先に見つからない（本物が呼ばれるおそれ）ため、中止します。" >&2
  exit 1
fi

# 偽の origin と、PMの作業コピー（$R）を作る
G init -q --bare -b main "$T/origin.git"
G clone -q "$T/origin.git" "$T/seed" 2>/dev/null
"$real_git" -C "$src" ls-files -z -co --exclude-standard \
  | tar -C "$src" --null --ignore-failed-read -T - -cf - 2>/dev/null | tar -C "$T/seed" -xf -
sed -i 's/^- 運転：.*/- 運転：稼働中（試験）/' "$T/seed/docs/status/STATUS.md"
G -C "$T/seed" add -A
G -C "$T/seed" commit -qm seed
G -C "$T/seed" push -q origin HEAD:main
# レビュー前のブランチのまね：スクリプトが動いたら印を残す
G -C "$T/seed" switch -q -c evil
for f in scripts/pm-loop.sh scripts/pm-cycle.sh scripts/usage-check.sh; do
  sed -i '1a touch "$ZT_FAKE_DIR/evil-ran"' "$T/seed/$f"
done
G -C "$T/seed" commit -qam "レビュー前の変更"
G -C "$T/seed" push -q origin evil
G -C "$T/seed" switch -q main
G clone -q "$T/origin.git" "$HOME/ZERO"
G -C "$HOME/ZERO" config user.name test
G -C "$HOME/ZERO" config user.email test@example.invalid
R="$HOME/ZERO"

# probe <5時間枠の割合> <週間枠の割合> [5時間枠の状態] [週間枠の状態] [5時間枠のリセット] [週間枠のリセット]
#   リセットは「今からの秒数」。先頭に = を付けると、その値をそのまま使う
probe() {
  local now r5 r7; now=$(date +%s)
  r5="${5:-3600}"; r7="${6:-86400}"
  if [[ "$r5" == =* ]]; then r5="${r5#=}"; else r5=$(( now + r5 )); fi
  if [[ "$r7" == =* ]]; then r7="${r7#=}"; else r7=$(( now + r7 )); fi
  {
    echo '{"type":"system","subtype":"init","cwd":"/tmp/x"}'
    echo '{"type":"assistant","message":{"content":[{"type":"text","text":"OK"}]}} 壊れた行 {"type":"rate_limit_event"'
    printf '{"type":"rate_limit_event","rate_limit_info":{"status":"%s","resetsAt":%s,"rateLimitType":"five_hour","unifiedWindows":{"five_hour":{"utilization":%s,"resetsAt":%s,"status":"%s"},"seven_day":{"utilization":%s,"resetsAt":%s,"status":"%s"}}},"uuid":"x"}\n' \
      "${3:-allowed}" "$r5" "$1" "$r5" "${3:-allowed}" "$2" "$r7" "${4:-allowed}"
    echo '{"type":"result","is_error":false}'
  } >"$F/probe.out"
  echo 0 >"$F/probe.rc"
}
pm() { # pm <is_error> <最終出力の文> [終了コード]
  printf '{"type":"result","subtype":"success","is_error":%s,"total_cost_usd":1.234,"duration_api_ms":120000,"result":"%s"}\n' "$1" "$2" >"$F/pm.out"
  echo "${3:-0}" >"$F/pm.rc"
}
count() { grep -c " $1 " "$F/calls.log" 2>/dev/null || true; }
run_loop() { # run_loop <周の数>
  : >"$F/calls.log"
  local s=$SECONDS
  # shellcheck disable=SC2086
  env ZERO_LOOP_IDLE_WAIT_SEC=3 ZERO_LOOP_STOPPED_WAIT_SEC=4 ZERO_LOOP_UNKNOWN_WAIT_SEC=2 ZERO_LOOP_BUSY_WAIT_SEC=2 \
    ZERO_LOOP_RESET_MARGIN_SEC=2 ZERO_LOOP_FAIL_WAIT_SEC=1 ZERO_LOOP_FAIL_WAIT_MAX_SEC=4 ZERO_LOOP_MAX_ITERATIONS="$1" \
    ${EXTRA_ENV:-} timeout 120 "$R/scripts/pm-loop.sh" >"$F/loop.log" 2>&1
  ELAPSED=$(( SECONDS - s ))
}
usage_kv() { # usage_kv：使用量の確認だけを --kv で実行し、結果を $F/kv に置く
  : >"$F/calls.log"
  (cd "$R" && timeout 60 scripts/usage-check.sh --kv) >"$F/kv" 2>"$F/loop.log"
  USAGE_RC=$?
}
pass=0; failn=0
check() {
  if eval "$2"; then echo "  OK  $1"; pass=$((pass+1))
  else echo "  NG  $1"; failn=$((failn+1)); sed 's/^/      | /' "$F/loop.log"; fi
}

echo "== 1. 続行（待たずに次の周） =="
probe 0.10 0.20; pm false "取り込んだPR: なし\nNEXT_CYCLE=continue"
run_loop 2
check "PMを2回起動" '[[ $(count pm) == 2 ]]'
check "使用量を周ごとに開始・終了の2回確かめる（4回）" '[[ $(count probe) == 4 ]]'
check "待ちなし（${ELAPSED}秒）" '(( ELAPSED < 5 ))'
check "問い合わせは空のフォルダで最小のモデル" 'grep -q "probe cwd=/tmp/tmp\.[^ ]*/empty files=0 args=-p OK --model haiku --tools  --setting-sources  " "$F/calls.log"'
check "run-costs.md に開始→終了の使用率を記録" '[[ $(grep -c "| 10%→10% | 20%→20% |" "$R/docs/status/run-costs.md") == 2 ]]'
check "記録を origin に送った" '[[ -z "$(git -C "$R" rev-list origin/main..HEAD)" ]] && git -C "$T/origin.git" log -1 --format=%s main | grep -q 使用量'
check "自分を起動し直して2周目" 'grep -q "2周目を始めます" "$F/loop.log"'

echo "== 2. 作業なし（20分の代わりに3秒待つ） =="
probe 0.10 0.20; pm false "CI待ちだけ。\nNEXT_CYCLE=idle"
run_loop 2
check "PMを2回起動" '[[ $(count pm) == 2 ]]'
check "周ごとに3秒待つ（${ELAPSED}秒）" '(( ELAPSED >= 6 && ELAPSED < 12 ))'
pm false "NEXT_CYCLE を書き忘れた"
run_loop 1
check "書かれていなければ作業なしとして待つ（${ELAPSED}秒）" '(( ELAPSED >= 3 )) && grep -q "判断が書かれていない" "$F/loop.log"'

echo "== 3. 区切る（リセット＋余裕まで待つ。Claude のPMは起動しない） =="
probe 0.80 0.20 allowed allowed 3; pm false "NEXT_CYCLE=continue"
run_loop 1
check "5時間枠75%以上でPMを起動しない" '[[ $(count pm) == 0 ]]'
check "リセット3秒＋余裕2秒を待つ（${ELAPSED}秒）" '(( ELAPSED >= 4 && ELAPSED < 9 ))'
probe 0.10 0.91 allowed allowed 3600 3; run_loop 1
check "週間枠90%以上でPMを起動せず、週間枠のリセットまで待つ（${ELAPSED}秒）" '[[ $(count pm) == 0 ]] && grep -q "上限に達した枠：週間枠" "$F/loop.log" && (( ELAPSED >= 4 && ELAPSED < 9 ))'
probe 0.10 0.20 rejected allowed 2; run_loop 1
check "状態が rejected ならPMを起動しない" '[[ $(count pm) == 0 ]] && grep -q "区切る" "$F/loop.log"'
probe 0.50 0.20 allowed allowed 2; EXTRA_ENV="ZERO_USAGE_LIMIT_5H=50" run_loop 1
check "上限を環境変数で変えられる（50%）" '[[ $(count pm) == 0 ]] && grep -q "上限 50%" "$F/loop.log"'
mkdir -p "$HOME/.config/zero"; echo "ZERO_USAGE_LIMIT_5H=95" >"$HOME/.config/zero/pm.env"
probe 0.80 0.20; pm false "NEXT_CYCLE=idle"; run_loop 1
check "pm.env（~/.config/zero）の上限（95%）が効く" '[[ $(count pm) == 1 ]]'
rm "$HOME/.config/zero/pm.env"
probe 0.7496 0.20; usage_kv
check "境界：74.96% は 75.0% に丸めて区切る" '[[ $USAGE_RC == 3 ]] && grep -q "^five_hour_pct=75$" "$F/kv"'
probe 0.7449 0.20; usage_kv
check "境界：74.49% は続行" '[[ $USAGE_RC == 0 ]] && grep -q "^decision=continue$" "$F/kv"'

echo "== 4. 測れない（少し待って確かめ直す。続行として扱わない） =="
: >"$F/probe.out"; echo 1 >"$F/probe.rc"
run_loop 1
check "問い合わせの失敗でPMを起動しない" '[[ $(count pm) == 0 ]] && grep -q "測れない" "$F/loop.log"'
check "2秒待つ（${ELAPSED}秒）" '(( ELAPSED >= 2 && ELAPSED < 6 ))'
echo '{"type":"result","is_error":false}' >"$F/probe.out"; echo 0 >"$F/probe.rc"
run_loop 1
check "使用量の行がなければPMを起動しない" '[[ $(count pm) == 0 ]] && grep -q "rate_limit_event" "$F/loop.log"'
echo '{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","unifiedWindows":{"five_hour":{"utilization":0.1}}}}' >"$F/probe.out"
run_loop 1
check "週間枠を読めなければPMを起動しない" '[[ $(count pm) == 0 ]]'
ms=$(( ($(date +%s) + 3600) * 1000 ))
probe 0.80 0.20 allowed allowed "=$ms"; run_loop 1
check "リセット時刻がミリ秒で来たら、区切らず測れないとして2秒待つ（${ELAPSED}秒）" '[[ $(count pm) == 0 ]] && grep -q "ありえない値" "$F/loop.log" && (( ELAPSED < 6 ))'
probe 0.10 0.20 allowed allowed 3600 $(( 9 * 86400 )); usage_kv
check "リセット時刻が8日より先なら測れない" '[[ $USAGE_RC == 4 ]] && grep -q "^decision=unknown$" "$F/kv"'
probe 0.10 0.20 allowed allowed -60; usage_kv
check "リセット時刻が過去なら測れない" '[[ $USAGE_RC == 4 ]]'
probe 0.10 0.20; ZERO_USAGE_LIMIT_7D=abc usage_kv
check "上限の設定の誤りは測れない" '[[ $USAGE_RC == 4 ]] && [[ $(count probe) == 0 ]]'

echo "== 5. 失敗（続けて失敗するほど長く待つ。上限あり） =="
probe 0.10 0.20; pm false "" 1
run_loop 4
check "待ち時間が 1→2→4→4 秒" '[[ "$(grep -o "（[0-9]*秒後）" "$F/loop.log" | tr -d "（秒後）" | tr "\n" " ")" == "1 2 4 4 " ]]'
pm true "ログインが切れている" 0
run_loop 1
check "is_error なら失敗として待つ" 'grep -q "失敗しました" "$F/loop.log"'
pm false "NEXT_CYCLE=continue"; echo 5 >"$F/pm.sleep"
EXTRA_ENV="ZERO_PM_TIMEOUT=2s" run_loop 1
check "Claude の時間の上限を超えたら止めて失敗とする（${ELAPSED}秒）" 'grep -q "時間の上限（2s）を超えた" "$F/loop.log" && (( ELAPSED < 7 ))'
rm "$F/pm.sleep"
pm false "NEXT_CYCLE=continue" 0
EXTRA_ENV="ZERO_LOOP_FAILS=3" run_loop 1
check "成功すると失敗の回数が戻る" 'grep -q "次の周をすぐ始めます" "$F/loop.log"'

echo "== 6. 停止（Claude を一切起動しない） =="
G -C "$T/seed" pull -q origin main
sed -i 's/^- 運転：.*/- 運転：停止（試験）/' "$T/seed/docs/status/STATUS.md"
G -C "$T/seed" commit -qam "停止"
G -C "$T/seed" push -q origin HEAD:main
run_loop 1
check "GitHub 側の停止を取り込んで、claude を一度も呼ばない" '[[ ! -s "$F/calls.log" ]] && grep -q "停止" "$F/loop.log"'
check "4秒待つ（${ELAPSED}秒）" '(( ELAPSED >= 4 && ELAPSED < 8 ))'
sed -i 's/^- 運転：.*/- 運転：稼働中（試験）/' "$T/seed/docs/status/STATUS.md"
G -C "$T/seed" commit -qam "再開"
G -C "$T/seed" push -q origin HEAD:main

echo "== 7. 前のサイクルが動いている（同時に2つ動かさない） =="
mkdir -p "$HOME/.local/state/zero"
flock "$HOME/.local/state/zero/pm-cycle.lock" sleep 6 &
sleep 0.5
probe 0.10 0.20; pm false "NEXT_CYCLE=continue"
run_loop 1
check "ロック中はPMも使用量の確認も起動しない" '[[ ! -s "$F/calls.log" ]] && grep -q "前のサイクルが動いている" "$F/loop.log"'
wait

echo "== 8. Claude にロックを渡さない =="
pm false "NEXT_CYCLE=idle"; rm -f "$F/fds.txt"
run_loop 1
check "claude の起動時にロックのファイル記述子9が閉じている" '[[ -s "$F/fds.txt" ]] && ! grep -q " 9 -> .*pm-cycle.lock" "$F/fds.txt"'

echo "== 9. 作業コピーが変更のない main でないときは起動しない =="
rm -f "$F/evil-ran"
cat >"$F/pm.hook" <<'EOF'
git -C "$HOME/ZERO" fetch -q origin evil && git -C "$HOME/ZERO" switch -q evil
EOF
pm false "NEXT_CYCLE=continue"
run_loop 2
rm -f "$F/pm.hook"
check "PMがほかのブランチに切り替えたまま終わっても、そのブランチのスクリプトを動かさない" '[[ ! -e "$F/evil-ran" ]] && [[ $(count pm) == 1 ]] && [[ $(count probe) == 1 ]]'
check "起動し直さずに今の版で続け、次の周は失敗として待つ" 'grep -q "起動し直さずに今の版で続けます" "$F/loop.log" && grep -q "サイクルを起動しません" "$F/loop.log"'
"$real_git" -C "$R" switch -q main
echo "# 手元の変更" >>"$R/docs/status/STATUS.md"
: >"$F/calls.log"; (cd "$R" && timeout 60 scripts/pm-cycle.sh) >"$F/loop.log" 2>&1; rc=$?
check "pm-cycle.sh を直接動かしても、手元の変更があれば claude を呼ばずに失敗（終了コード ${rc}）" '[[ $rc == 1 && ! -s "$F/calls.log" ]] && grep -q "変更が残っている" "$F/loop.log"'
"$real_git" -C "$R" checkout -q -- docs/status/STATUS.md
touch "$R/.claude/agents/untracked-agent.md"
run_loop 1
check "追跡していないファイルがあっても起動しない" '[[ ! -s "$F/calls.log" ]] && grep -q "サイクルを起動しません" "$F/loop.log"'
rm "$R/.claude/agents/untracked-agent.md"

echo "== 10. サイクル全体の時間の上限（git が応答しないとき） =="
touch "$F/git-hang"
probe 0.10 0.20; pm false "NEXT_CYCLE=continue"
EXTRA_ENV="ZERO_LOOP_CYCLE_TIMEOUT=3s" run_loop 1
rm "$F/git-hang"
check "git pull が応答しなくても、全体の上限で止めて失敗とする（${ELAPSED}秒）" '[[ $(count pm) == 0 ]] && grep -q "サイクル全体の時間の上限（3s）" "$F/loop.log" && (( ELAPSED < 9 ))'
run_loop 1
check "止めた後はロックが残らず、次の周を起動できる" '[[ $(count pm) == 1 ]]'

echo
echo "結果：成功 ${pass}、失敗 ${failn}"
(( failn == 0 ))
