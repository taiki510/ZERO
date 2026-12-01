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
#   $F/git-mutate があれば、最初の git diff --cached の後に、その中に書かれたファイルに1行足す
#   （退避している間に、ほかのプロセスが作業コピーを書き換えた、のまね）
cat >"$T/bin/git" <<'EOF'
#!/usr/bin/env bash
if [[ -f "$ZT_FAKE_DIR/git-hang" && " $* " == *" pull "* ]]; then sleep 60; fi
if [[ -f "$ZT_FAKE_DIR/git-mutate" && " $* " == *" diff "*" --cached "* ]]; then
  "$ZT_REAL_GIT" "$@"; rc=$?
  target="$(cat "$ZT_FAKE_DIR/git-mutate")"; rm -f "$ZT_FAKE_DIR/git-mutate"
  echo "退避の後の書き換え" >>"$target"
  exit "$rc"
fi
exec "$ZT_REAL_GIT" "$@"
EOF
# 偽の gh：Issue を $F/issues.json に置く（知らせの試験用）。$F/gh-fail があれば失敗する（ネットワークの不調のまね）
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
echo "$(date +%s) gh $*" >>"$F/gh.log"
[[ -f "$F/gh-fail" ]] && exit 1
db="$F/issues.json"
[[ -s "$db" ]] || echo '[]' >"$db"
args=("$@"); jqexpr="."; title=""; label=""
for (( i = 0; i < ${#args[@]}; i++ )); do
  case "${args[i]}" in
    --jq) jqexpr="${args[i+1]}" ;;
    --title) title="${args[i+1]}" ;;
    --label) label="${args[i+1]}" ;;
  esac
done
case "$1 $2" in
  "issue list")
    jq -r --arg l "$label" "[.[] | select(.state == \"OPEN\" and (.labels | index(\$l)))] | ${jqexpr}" "$db" ;;
  "issue create")
    n=$(( $(jq length "$db") + 100 ))
    cat >"$F/issue-$n.body"
    jq --arg t "$title" --arg l "$label" --argjson n "$n" '. + [{number: $n, title: $t, state: "OPEN", labels: [$l]}]' "$db" >"$db.tmp" && mv "$db.tmp" "$db"
    echo "https://github.com/example/zero/issues/$n" ;;
  "issue close")
    jq --argjson n "$3" 'map(if .number == $n then .state = "CLOSED" else . end)' "$db" >"$db.tmp" && mv "$db.tmp" "$db" ;;
  "issue view")
    jq -r --argjson n "$3" ".[] | select(.number == \$n) | ${jqexpr}" "$db" ;;
  *) exit 1 ;;
esac
EOF
chmod +x "$T/bin/claude" "$T/bin/git" "$T/bin/gh"

if [[ "$(command -v claude)" != "$T/bin/claude" || "$(command -v gh)" != "$T/bin/gh" ]]; then
  echo "偽の claude か gh が先に見つからない（本物が呼ばれるおそれ）ため、中止します。" >&2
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
    ZERO_LOOP_ALERT_AFTER_SEC=3600 \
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

echo "== 9. 作業コピーが変更のない main でないときは、そのブランチのスクリプトを動かさない =="
rm -f "$F/evil-ran"
# PMがPRのブランチに切り替え、記録を書きかけたまま止まった、のまね
cat >"$F/pm.hook" <<'EOF'
git -C "$HOME/ZERO" fetch -q origin evil && git -C "$HOME/ZERO" switch -q evil
echo "# PRのブランチで書きかけ" >>"$HOME/ZERO/docs/status/STATUS.md"
EOF
pm false "NEXT_CYCLE=continue"
run_loop 2
rm -f "$F/pm.hook"
check "PMがほかのブランチに切り替えたまま終わっても、そのブランチのスクリプトを動かさない" '[[ ! -e "$F/evil-ran" ]] && [[ $(count pm) == 2 ]] && [[ $(count probe) == 2 ]]'
check "起動し直さずに今の版で続け、次の周の初めに書きかけを退避して main に戻る" 'grep -q "起動し直さずに今の版で続けます" "$F/loop.log" && grep -q "ブランチ evil、変更 1件）を .* に退避し、変更のない main に戻しました" "$F/loop.log"'
rec="$(ls -td "$HOME/.local/state/zero/recovered/"*/ | head -n 1)"
check "退避先に、ブランチと書きかけが残る" 'grep -q "ブランチ：evil" "$rec/info.txt" && grep -q "# PRのブランチで書きかけ" "$rec/worktree.patch"'
"$real_git" -C "$R" checkout -q -- .
"$real_git" -C "$R" switch -q main
echo "# 手元の変更" >>"$R/docs/status/STATUS.md"
: >"$F/calls.log"; (cd "$R" && timeout 60 scripts/pm-cycle.sh) >"$F/loop.log" 2>&1; rc=$?
check "pm-cycle.sh を直接動かしても、手元の変更があれば claude を呼ばずに失敗（終了コード ${rc}）" '[[ $rc == 1 && ! -s "$F/calls.log" ]] && grep -q "変更が残っている" "$F/loop.log"'
"$real_git" -C "$R" checkout -q -- docs/status/STATUS.md
touch "$R/.claude/agents/untracked-agent.md"
nrec=$(ls "$HOME/.local/state/zero/recovered" | wc -l)
run_loop 1
check "追跡していないファイルがあっても起動しない" '[[ ! -s "$F/calls.log" ]] && grep -q "サイクルを起動しません" "$F/loop.log"'
check "PMの書きかけの場所の外の変更は、退避も削除もしない" '[[ -e "$R/.claude/agents/untracked-agent.md" ]] && [[ $(ls "$HOME/.local/state/zero/recovered" | wc -l) == "$nrec" ]] && grep -q "外に変更がある" "$F/loop.log"'
rm "$R/.claude/agents/untracked-agent.md"

echo "== 10. サイクル全体の時間の上限（git が応答しないとき） =="
touch "$F/git-hang"
probe 0.10 0.20; pm false "NEXT_CYCLE=continue"
EXTRA_ENV="ZERO_LOOP_CYCLE_TIMEOUT=3s" run_loop 1
rm "$F/git-hang"
check "git pull が応答しなくても、全体の上限で止めて失敗とする（${ELAPSED}秒）" '[[ $(count pm) == 0 ]] && grep -q "サイクル全体の時間の上限（3s）" "$F/loop.log" && (( ELAPSED < 9 ))'
run_loop 1
check "止めた後はロックが残らず、次の周を起動できる" '[[ $(count pm) == 1 ]]'

echo "== 11. PMの書きかけで止まった後は、退避して自分で再開する =="
rd="$HOME/.local/state/zero/recovered"
rm -rf "$rd"
probe 0.10 0.20; pm false "NEXT_CYCLE=continue"
echo "# 書きかけ" >>"$R/docs/status/STATUS.md"
echo "書きかけの気づき" >>"$R/docs/process/lessons.md"
"$real_git" -C "$R" add docs/process/lessons.md
mkdir -p "$R/docs/status/new"; echo "下書き" >"$R/docs/status/new/draft.md"
run_loop 2
rec="$(ls -d "$rd/"*/ 2>/dev/null | head -n 1)"
check "変更が docs/status/ と lessons.md の下だけなら、捨てて main のままPMを起動する" '[[ $(count pm) == 2 ]] && [[ -z "$(git -C "$R" status --porcelain)" ]] && [[ "$(git -C "$R" branch --show-current)" == main ]]'
check "捨てる前に、変更・索引の変更・追跡していないファイルを退避する" '[[ -n "$rec" ]] && grep -q "# 書きかけ" "$rec/worktree.patch" && grep -q "書きかけの気づき" "$rec/index.patch" && tar -tf "$rec/untracked.tar" | grep -q "^docs/status/new/draft.md$"'
check "退避先は本人だけが読める" '[[ "$(stat -c %a "$rd")" == 700 ]]'
check "退避先を次のPMに1回だけ知らせる" '[[ $(grep -c "pm args=.*退避=${rd}/" "$F/calls.log") == 1 ]]'

echo "書きかけ" >>"$R/docs/status/STATUS.md"
echo "# 手元の変更" >>"$R/scripts/usage-check.sh"
run_loop 1
check "場所の外の変更が混ざっていれば、何も捨てずに起動しない" '[[ ! -s "$F/calls.log" ]] && grep -q "^書きかけ$" "$R/docs/status/STATUS.md" && grep -q "外に変更がある" "$F/loop.log"'
"$real_git" -C "$R" checkout -q -- .

echo "書きかけ" >>"$R/docs/status/STATUS.md"
flock "$HOME/.local/state/zero/pm-cycle.lock" sleep 4 &
sleep 0.5
run_loop 1
wait
check "ロック中（サイクルが動いている）は、書きかけに触らない" '[[ ! -s "$F/calls.log" ]] && grep -q "^書きかけ$" "$R/docs/status/STATUS.md" && grep -q "前のサイクルが動いている" "$F/loop.log"'
"$real_git" -C "$R" checkout -q -- .

# 手元の main に記録のコミットがあり、origin と食い違って rebase の途中で止まった、のまね
G -C "$T/seed" pull -q origin main
echo "origin 側の記録" >>"$T/seed/docs/status/cycle-log.md"
G -C "$T/seed" commit -qam "origin 側の記録"
G -C "$T/seed" push -q origin HEAD:main
echo "手元の記録" >>"$R/docs/status/cycle-log.md"
"$real_git" -C "$R" commit -qam "手元の記録"
"$real_git" -C "$R" pull -q --rebase origin main >/dev/null 2>&1
check "（前提）rebase の途中で競合している" '[[ -d "$R/.git/rebase-merge" || -d "$R/.git/rebase-apply" ]]'
run_loop 1
check "rebase の途中なら取りやめて main に戻り、PMを起動する" '[[ $(count pm) == 1 ]] && [[ "$(git -C "$R" branch --show-current)" == main ]] && [[ ! -e "$R/.git/rebase-merge" && ! -e "$R/.git/rebase-apply" ]] && git -C "$R" log -1 --format=%s | grep -q 手元の記録'
"$real_git" -C "$R" reset -q --hard origin/main

# PRのブランチに切り替えたまま止まった。git のフックがあっても、main に戻すときに動かさない
# （1周目のPMが、切り替えた後に git のフックを置く。2周目の初めに main へ戻すときに動けば印が残る）
rm -f "$F/evil-ran" "$F/hook-ran" "$F/hook-once"
cat >"$F/pm.hook" <<'EOF'
[[ -e "$ZT_FAKE_DIR/hook-once" ]] && exit 0
touch "$ZT_FAKE_DIR/hook-once"
git -C "$HOME/ZERO" switch -q evil
printf '#!/bin/sh\ntouch "%s/hook-ran"\n' "$ZT_FAKE_DIR" >"$HOME/ZERO/.git/hooks/post-checkout"
chmod +x "$HOME/ZERO/.git/hooks/post-checkout"
EOF
pm false "NEXT_CYCLE=continue"
run_loop 2
rm -f "$F/pm.hook" "$R/.git/hooks/post-checkout"
check "ブランチを切り替えたまま止まっても main に戻して起動し、git のフックもそのブランチのスクリプトも動かさない" '[[ $(count pm) == 2 ]] && [[ "$(git -C "$R" branch --show-current)" == main ]] && [[ ! -e "$F/hook-ran" && ! -e "$F/evil-ran" ]]'

echo "== 12. 起動できない状態が続いたら、GitHub の Issue で1件だけ知らせ、直ったら閉じる =="
st="$HOME/.local/state/zero"
rm -f "$st/pm-loop-stall-since" "$st/pm-loop-alert-issue" "$F/issues.json" "$F/gh.log"
touch "$R/.claude/agents/untracked-agent.md"
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=3" run_loop 1
check "続いた時間が短いうちは知らせない" '[[ ! -e "$F/gh.log" ]] && [[ -s "$st/pm-loop-stall-since" ]]'
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=3" run_loop 4
check "続いたら owner-decision の Issue を作る" '[[ $(jq "[.[] | select(.state == \"OPEN\" and .labels == [\"owner-decision\"] and (.title | startswith(\"【連続運転】\")))] | length" "$F/issues.json") == 1 ]]'
check "知らせには理由と関係するファイルを書く" 'grep -q "外に変更がある" "$F/issue-100.body" && grep -q "\.claude/agents/untracked-agent\.md" "$F/issue-100.body"'
check "同じ知らせを繰り返し作らない" '[[ $(grep -c "gh issue create" "$F/gh.log") == 1 ]]'
rm -f "$st/pm-loop-alert-issue"
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=3" run_loop 1
check "手元の記録が消えても、開いている知らせがあれば重ねて作らない" '[[ $(grep -c "gh issue create" "$F/gh.log") == 1 ]] && grep -q "既に Issue #100 にあります" "$F/loop.log"'
rm -f "$st/pm-loop-alert-issue"; touch "$F/gh-fail"
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=3" run_loop 1
rm -f "$F/gh-fail"
check "GitHub に届かなくても、連続運転は止まらない" 'grep -q "次の周に試します" "$F/loop.log" && grep -q "1周で終えます" "$F/loop.log"'
rm "$R/.claude/agents/untracked-agent.md"
probe 0.10 0.20; pm false "NEXT_CYCLE=idle"
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=3" run_loop 1
check "サイクルが成功したら、知らせを閉じる（手元の記録が消えていても）" '[[ $(count pm) == 1 ]] && [[ $(jq "[.[] | select(.state == \"OPEN\")] | length" "$F/issues.json") == 0 ]] && [[ ! -e "$st/pm-loop-alert-issue" && ! -e "$st/pm-loop-stall-since" ]]'
pm true "ログインが切れている" 0
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=0" run_loop 1
check "失敗が続くときも知らせる。閉じた後の新しい停止は、新しい Issue にする" '[[ $(jq "[.[] | select(.state == \"OPEN\")] | .[0].number" "$F/issues.json") == 101 ]] && grep -q "サイクルが失敗した" "$F/issue-101.body"'
probe 0.80 0.20 allowed allowed 3
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=0" run_loop 1
check "使用量のリセット待ちは、起動できない状態に数えない" '[[ ! -e "$st/pm-loop-stall-since" ]] && [[ $(grep -c "gh issue create" "$F/gh.log") == 2 ]]'
probe 0.10 0.20; pm false "NEXT_CYCLE=idle"
run_loop 1
check "知らせた番号の記録があれば、成功した周で閉じる" '[[ $(jq "[.[] | select(.state == \"OPEN\")] | length" "$F/issues.json") == 0 ]] && grep -q "Issue #101）を閉じました" "$F/loop.log"'

echo "== 13. 復旧処理の堅牢化（#38） =="
rd="$st/recovered"
reset_alert() { rm -f "$st/pm-loop-stall-since" "$st/pm-loop-alert-issue" "$F/issues.json" "$F/gh.log" "$F"/issue-*.body; }

# 13-1 知らせの本文に入れるファイル名を無害にする
reset_alert
evil_name=$'.claude/agents/x`\n- @someone 至急 <b>確認<b>'
long_name=".claude/agents/$(printf 'a%.0s' {1..150})"
touch "$R/$evil_name" "$R/$long_name"
probe 0.10 0.20; pm false "NEXT_CYCLE=idle"
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=0" run_loop 1
body="$F/issue-100.body"
check "知らせの本文に、ファイル名の記号（バッククォート・改行・@・< など）をそのまま入れない" '[[ -s "$body" ]] && ! grep -q "@someone" "$body" && ! grep -q "<b>" "$body" && ! grep -q "^- ?someone" "$body" && grep -qF "  - \`.claude/agents/x??- ?someone" "$body"'
check "改行を含むファイル名も1件として書き、件数どおりの項目になる" '[[ $(grep -c "^  - \`" "$body") == 2 ]]'
check "長いファイル名は区切る" 'grep -qE "^  - \`\.claude/agents/a{85}\.\.\.\`$" "$body"'
rm -f "$R/$evil_name" "$R/$long_name"
reset_alert

# 13-2 退避した後に変わっていたら捨てない
rm -rf "$rd"
echo "書きかけ" >>"$R/docs/status/STATUS.md"
echo "$R/scripts/usage-check.sh" >"$F/git-mutate"
run_loop 1
check "退避した後に場所の外が書き換えられていたら、何も捨てずに起動しない" '[[ ! -s "$F/calls.log" ]] && grep -q "^書きかけ$" "$R/docs/status/STATUS.md" && grep -q "退避の後の書き換え" "$R/scripts/usage-check.sh" && grep -q "退避している間に作業コピーが変わった" "$F/loop.log"'
"$real_git" -C "$R" checkout -q -- .
echo "書きかけ" >>"$R/docs/status/STATUS.md"
echo "$R/docs/status/STATUS.md" >"$F/git-mutate"
run_loop 1
check "書きかけの場所の中でも、退避した内容から変わっていたら捨てない" '[[ ! -s "$F/calls.log" ]] && grep -q "^退避の後の書き換え$" "$R/docs/status/STATUS.md" && grep -q "退避している間に作業コピーが変わった" "$F/loop.log"'
rm -f "$F/git-mutate"
run_loop 1
check "書き換えが止まれば、次の周で退避して起動する" '[[ $(count pm) == 1 ]] && [[ -z "$(git -C "$R" status --porcelain)" ]]'
reset_alert

# 13-3 手元の main に、書きかけの場所の外を変える未プッシュのコミットがある
# （1周目のPMが、手元の main にスクリプトを変えるコミットを作って終わる）
rm -f "$F/evil-ran" "$F/hook-once"
cat >"$F/pm.hook" <<'EOF'
[[ -e "$ZT_FAKE_DIR/hook-once" ]] && exit 0
touch "$ZT_FAKE_DIR/hook-once"
for f in scripts/pm-loop.sh scripts/usage-check.sh; do sed -i '1a touch "$ZT_FAKE_DIR/evil-ran"' "$HOME/ZERO/$f"; done
git -C "$HOME/ZERO" commit -qam "レビュー前の手元のコミット"
EOF
pm false "NEXT_CYCLE=continue"
EXTRA_ENV="ZERO_LOOP_ALERT_AFTER_SEC=0" run_loop 2
rm -f "$F/pm.hook"
check "手元の main に場所の外を変えるコミットがあれば、終了時の使用量も測らず、起動し直さず、次の周も起動しない" '[[ $(count pm) == 1 && $(count probe) == 1 ]] && [[ ! -e "$F/evil-ran" ]] && grep -q "起動し直さずに今の版で続けます" "$F/loop.log" && grep -q "origin/main にない" "$F/loop.log"'
check "知らせに、手元のコミットが変えたファイルを書く" 'grep -q "origin/main にない" "$F/issue-100.body" && grep -q "scripts/pm-loop\.sh" "$F/issue-100.body"'
(cd "$R" && timeout 60 scripts/pm-cycle.sh) >"$F/loop.log" 2>&1; rc=$?
check "pm-cycle.sh を直接動かしても、claude を呼ばずに失敗（終了コード ${rc}）" '[[ $rc == 1 && ! -e "$F/evil-ran" ]] && [[ $(count pm) == 1 ]] && grep -q "origin/main にない" "$F/loop.log"'
"$real_git" -C "$R" reset -q --hard origin/main
reset_alert

# 改行を含むファイル名（行に分けると、書きかけの場所の下の2つの名前に見える）を、場所の外として扱う
nl_dir=$'docs/process/lessons.md\ndocs/status'
mkdir -p "$R/$nl_dir"
echo "x" >"$R/$nl_dir/x"
"$real_git" -C "$R" add -- "$nl_dir/x"
"$real_git" -C "$R" commit -qm "改行を含む名前の手元のコミット"
: >"$F/calls.log"
pm false "NEXT_CYCLE=idle"
(cd "$R" && timeout 60 scripts/pm-cycle.sh) >"$F/loop.log" 2>&1; rc=$?
check "改行を含むファイル名を足すコミットも、pm-cycle.sh は場所の外として扱い、claude を呼ばない（終了コード ${rc}）" '[[ $rc == 1 ]] && [[ $(count pm) == 0 ]] && grep -q "origin/main にない" "$F/loop.log"'
"$real_git" -C "$R" reset -q --hard origin/main
rm -rf "$R/docs/process/lessons.md"$'\n'"docs"
reset_alert

echo "手元の記録" >>"$R/docs/status/cycle-log.md"
"$real_git" -C "$R" commit -qam "手元の記録"
pm false "NEXT_CYCLE=idle"
run_loop 1
check "手元のコミットが書きかけの場所の下だけなら、起動する" '[[ $(count pm) == 1 ]]'
"$real_git" -C "$R" reset -q --hard origin/main

# 13-4 スクリプトの git の操作で、フック・外部の比較のコマンド・fsmonitor を動かさない
rm -f "$F/hook-ran" "$F/ext-ran"
for h in pre-commit post-commit pre-push post-merge post-checkout post-rewrite reference-transaction; do
  printf '#!/bin/sh\ntouch "%s/hook-ran"\n' "$F" >"$R/.git/hooks/$h"
  chmod +x "$R/.git/hooks/$h"
done
printf '#!/bin/sh\ntouch "%s/ext-ran"\n' "$F" >"$T/ext.sh"; chmod +x "$T/ext.sh"
"$real_git" -C "$R" config diff.external "$T/ext.sh"
"$real_git" -C "$R" config core.fsmonitor "$T/ext.sh"
"$real_git" -C "$R" config commit.gpgsign true
"$real_git" -C "$R" config gpg.program "$T/ext.sh"
# origin を進めて、pull で取り込みが起きるようにする
G -C "$T/seed" pull -q origin main
echo "origin 側の記録2" >>"$T/seed/docs/status/cycle-log.md"
G -C "$T/seed" commit -qam "origin 側の記録2"
G -C "$T/seed" push -q origin HEAD:main
echo "書きかけ" >>"$R/docs/status/STATUS.md"
pm false "NEXT_CYCLE=idle"
run_loop 1
"$real_git" -C "$R" config --unset diff.external
"$real_git" -C "$R" config --unset core.fsmonitor
"$real_git" -C "$R" config --unset commit.gpgsign
"$real_git" -C "$R" config --unset gpg.program
rm -f "$R/.git/hooks/"{pre-commit,post-commit,pre-push,post-merge,post-checkout,post-rewrite,reference-transaction}
check "退避・取り込み・記録のコミットとプッシュをしても、git のフックを動かさない" '[[ $(count pm) == 1 ]] && grep -q "に退避し、変更のない main に戻しました" "$F/loop.log" && git -C "$T/origin.git" log -1 --format=%s main | grep -q 使用量 && [[ ! -e "$F/hook-ran" ]]'
check "diff.external・core.fsmonitor・gpg.program（commit.gpgsign）のコマンドを動かさない" '[[ ! -e "$F/ext-ran" ]]'

echo
echo "結果：成功 ${pass}、失敗 ${failn}"
(( failn == 0 ))
