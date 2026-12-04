#!/usr/bin/env bash
# 確認の式は check で後から eval するので、単一引用符の中の $ は意図どおり（SC2016）
# shellcheck disable=SC2016
# 別のプロセスの担当（scripts/agents.sh）と、それに関わるフック（.claude/hooks/guard-pm-agent.sh・agent-role.sh・
# require-verify.sh）を、偽の claude で試す（ADR-0025）。本物の claude は呼ばない。
# 一時フォルダに偽の origin と作業コピーを作り、HOME と PATH を一時フォルダに向けて動かす。所要は30秒ほど。
#
# 使い方（Linux。bash・git・jq・setsid・timeout・pkill・flock が要る）：scripts/host/test-agents.sh
#   作業コピーの今のファイル（コミットしていない変更も含む）を試す。CI（.github/workflows/ci.yml）でも動く。
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
real_git="$(command -v git)"
for cmd in git jq setsid timeout pkill tar flock; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "${cmd} がありません。" >&2; exit 1; }
done

T="$(mktemp -d)"
trap 'pkill -f "$T/" 2>/dev/null; rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/home" "$T/fake"
export HOME="$T/home"
export PATH="$T/bin:/usr/local/bin:/usr/bin:/bin"
export ZT_FAKE_DIR="$T/fake" GIT_CONFIG_NOSYSTEM=1
# 本物の連続運転・担当の値を引き継がない
unset CLAUDE_CODE_OAUTH_TOKEN ANTHROPIC_API_KEY ZERO_PM_CYCLE ZERO_AGENTS_MANUAL ZERO_AGENT_ROLE ZERO_AGENT_ID \
  ZERO_AGENTS_MAX ZERO_AGENT_TIMEOUT ZERO_AGENT_BUDGET_USD ZERO_USAGE_LIMIT_5H ZERO_USAGE_LIMIT_7D ZERO_NTFY_TOPIC
F="$T/fake"
G() { "$real_git" -c user.name=test -c user.email=test@example.invalid "$@"; }

# 偽の claude：使用量の問い合わせ（stream-json）には $F/probe.out を返す。担当の起動では、引数・標準入力（指示）・
#   環境・場所を $F/agent-<回>.txt に書き、$F/agent.sleep 秒待ち、$F/agent.dirty があれば作業コピーにファイルを残し、
#   $F/agent.nested があれば作業コピーの中の .claude/worktrees/ に別の作業コピーを作り、$F/agent.rc の終了コードで終わる
cat >"$T/bin/claude" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
if [[ " $* " == *" stream-json "* ]]; then
  echo probe >>"$F/calls.log"
  cat "$F/probe.out"; exit 0
fi
n=$(( $(cat "$F/agent.n" 2>/dev/null || echo 0) + 1 )); echo "$n" >"$F/agent.n"
echo agent >>"$F/calls.log"
{ echo "pwd=$PWD"; echo "head=$(git rev-parse HEAD)"; printf 'arg=%s\n' "$@"; sed 's/^/stdin=/'
  env | grep -E '^(ZERO_|CLAUDE_CODE_)' ; } >"$F/agent-$n.txt"
sleep "$(cat "$F/agent.sleep" 2>/dev/null || echo 0)"
[[ -f "$F/agent.dirty" ]] && echo "書きかけ" >"$PWD/wip.txt"
if [[ -f "$F/agent.nested" ]]; then
  git worktree add -q --detach "$PWD/.claude/worktrees/agent-x" HEAD && echo "中の書きかけ" >"$PWD/.claude/worktrees/agent-x/wip.txt"
fi
echo "エラーの出力" >&2
printf '{"type":"result","is_error":false,"total_cost_usd":2.5,"modelUsage":{"claude-opus":{}},"result":"結果：完了 #%s"}\n' "$n"
exit "$(cat "$F/agent.rc" 2>/dev/null || echo 0)"
EOF
chmod +x "$T/bin/claude"
[[ "$(command -v claude)" == "$T/bin/claude" ]] || { echo "偽の claude が先に見つからないため、中止します。" >&2; exit 1; }

probe() { # probe <5時間枠の割合>
  local r=$(( $(date +%s) + 3600 ))
  printf '{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","resetsAt":%s,"rateLimitType":"five_hour","unifiedWindows":{"five_hour":{"utilization":%s,"resetsAt":%s,"status":"allowed"},"seven_day":{"utilization":0.1,"resetsAt":%s,"status":"allowed"}}},"uuid":"x"}\n' \
    "$r" "$1" "$r" "$(( r + 86400 ))" >"$F/probe.out"
}

# 偽の origin と、本体の作業コピー（$R）。作業コピーの今のファイルを使う
G init -q --bare -b main "$T/origin.git"
G clone -q "$T/origin.git" "$T/seed" 2>/dev/null
"$real_git" -C "$src" ls-files -z -co --exclude-standard \
  | tar -C "$src" --null --ignore-failed-read -T - -cf - 2>/dev/null | tar -C "$T/seed" -xf -
G -C "$T/seed" add -A && G -C "$T/seed" commit -qm seed && G -C "$T/seed" push -q origin HEAD:main
G clone -q "$T/origin.git" "$HOME/ZERO"
R="$HOME/ZERO"
A="$R/scripts/agents.sh"
st="$HOME/.local/state/zero/agents"
origin_head="$(G -C "$T/origin.git" rev-parse main)"
# 手元の FETCH_HEAD と origin/main を、origin と違うコミットにしておく（作業コピーの元に使わないことの確かめ）
G -C "$R" commit -q --allow-empty -m "手元だけのコミット"
G -C "$R" update-ref refs/remotes/origin/main HEAD
prompt="指示：#185 を実装してください"
# 手で使う印（PMの周の印の代わり）。19-3 で外して確かめる
export ZERO_AGENTS_MANUAL=1

pass=0; failn=0; OUT=""
check() {
  if eval "$2"; then echo "  OK  $1"; pass=$((pass+1))
  else echo "  NG  $1"; failn=$((failn+1)); printf '%s\n' "$OUT" | sed 's/^/      | /'; fi
}
wait_done() { # wait_done <ID>：担当が終わるまで待つ（最大20秒）
  local i
  for (( i = 0; i < 40; i++ )); do [[ -f "$st/$1/exit" ]] && return 0; sleep 0.5; done
  return 1
}
reset_fake() { rm -f "$F/agent.sleep" "$F/agent.dirty" "$F/agent.nested" "$F/agent.rc" "$F/calls.log"; }
start() { (cd "$R" && "$A" start "$@" <<<"$prompt"); }

echo "== 1. 起動・最終報告・片付け =="
probe 0.10
OUT="$(ZERO_AGENTS_MANUAL= ZERO_PM_CYCLE=1 start developer 185 --model opus 2>&1)"; RC=$?
ID1="$(tail -n 1 <<<"$OUT")"
check "PMの周の印で起動して、担当のIDを出す" '[[ $RC == 0 && "$ID1" =~ ^[0-9]{8}T[0-9]{6}Z-developer-185$ ]]'
check "終わりを記録する" 'wait_done "$ID1" && [[ $(cat "$st/$ID1/exit") == 0 ]]'
a="$F/agent-1.txt"
check "役割の定義・モデル・権限の指定で claude を起動し、指示は標準入力から渡す" 'grep -qx "arg=--agent" "$a" && grep -qx "arg=developer" "$a" && grep -qx "arg=opus" "$a" && grep -qx "arg=auto" "$a" && grep -qx "stdin=$prompt" "$a" && ! grep -qx "arg=$prompt" "$a"'
check "PMの周・手で使う印を外し、役割を知らせ、裏の担当を待つ上限を担当の時間にそろえる" '! grep -q "^ZERO_PM_CYCLE=" "$a" && ! grep -q "^ZERO_AGENTS_MANUAL=" "$a" && grep -qx "ZERO_AGENT_ROLE=developer" "$a" && grep -qx "CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS=14400000" "$a"'
check "origin に尋ねた main（手元の FETCH_HEAD や origin/main ではない）から作った、専用の作業コピーで動く" 'grep -qx "pwd=$R/.claude/worktrees/w-$ID1" "$a" && grep -qx "head=$origin_head" "$a"'
check "書きかけのない作業コピーは片付ける" '[[ ! -d "$R/.claude/worktrees/w-$ID1" ]] && ! G -C "$R" worktree list | grep -q "w-$ID1"'
OUT="$("$A" list)"
check "list に、成功・費用・未読を出す" 'grep -q "$ID1  developer  #185  成功 .* \$2.5  未読" <<<"$OUT"'
OUT="$("$A" show "$ID1")"
check "show に最終報告とモデルを出す" 'grep -q "結果：完了 #1" <<<"$OUT" && grep -q "claude-opus" <<<"$OUT"'
"$A" ack "$ID1"
check "読んだ印を付けると list に出ない。--all には出る" '[[ -z "$("$A" list)" ]] && "$A" list --all | grep -q "$ID1"'
reset_fake
ID1b="$(cd "$R" && "$A" start code-reviewer 263 <<'EOF'
- PR #263 をレビューしてください
EOF
)"
check "- で始まる指示も、そのまま標準入力で渡す" 'wait_done "$ID1b" && grep -qx -- "- PR #263 をレビューしてください" "$st/$ID1b/prompt.txt" && grep -qx -- "stdin=- PR #263 をレビューしてください" "$F/agent-2.txt"'
"$A" ack "$ID1b"

echo "== 2. 起動したセッションが終わっても止まらない =="
reset_fake; echo 4 >"$F/agent.sleep"
# timeout が自分のプロセスグループごと止める（PMの周の時間切れや、Claude Code の終了のまね）
OUT="$(cd "$R" && timeout 2 bash -c "\"$A\" start qa 186 <<<\"$prompt\"; sleep 30" 2>&1)"
ID2="$(head -n 1 <<<"$OUT")"
check "起動したプロセスが止められても、担当は最後まで動く" '[[ "$ID2" == *-qa-186 ]] && wait_done "$ID2" && [[ $(cat "$st/$ID2/exit") == 0 ]] && [[ $("$A" show "$ID2" | head -n 1) == *成功* ]]'
"$A" ack "$ID2"

echo "== 3. 起動しない場合 =="
reset_fake; echo 6 >"$F/agent.sleep"
ID3="$(start developer 187)"
OUT="$(start developer 187 2>&1)"; RC=$?
check "同じ役割・同じ番号の担当が動いていれば起動しない" '[[ $RC == 6 ]] && grep -q "$ID3" <<<"$OUT"'
check "list に実行中を出す" '"$A" list | grep -q "$ID3  developer  #187  実行中"'
OUT="$(ZERO_AGENTS_MAX=1 start developer 188 2>&1)"; RC=$?
check "動いている担当が上限の数なら起動しない" '[[ $RC == 5 ]]'
OUT="$(ZERO_AGENTS_MANUAL= start developer 188 2>&1)"; RC=$?
check "PMの周の印も手で使う印もなければ起動しない（担当が担当を起動し続けない）" '[[ $RC == 4 ]]'
probe 0.90
: >"$F/calls.log"
OUT="$(start developer 189 2>&1)"; RC=$?
check "使用量が上限に近ければ起動しない（担当の claude を呼ばない）" '[[ $RC == 3 ]] && ! grep -qx agent "$F/calls.log"'
probe 0.10
mv "$T/origin.git" "$T/origin.moved"
OUT="$(start developer 189 2>&1)"; RC=$?
mv "$T/origin.moved" "$T/origin.git"
check "origin の main を今尋ねられなければ起動しない" '[[ $RC == 1 ]] && grep -q "origin の main を確かめられない" <<<"$OUT"'
OUT="$(start "../x" 1 2>&1)"; r1=$?
OUT="$(start nosuchrole 1 2>&1)"; r2=$?
OUT="$(start developer 1a 2>&1)"; r3=$?
OUT="$(start developer 1 --model gpt 2>&1)"; r4=$?
OUT="$(start developer 1 --worktree "$R" 2>&1)"; r5=$?
OUT="$(cd "$R" && "$A" start developer 1 </dev/null 2>&1)"; r6=$?
check "役割・番号・モデルの誤り、知らない指定（--worktree）、空の指示では起動しない" '[[ "$r1$r2$r3$r4$r5$r6" == 222222 ]]'
"$A" stop "$ID3" >/dev/null
check "stop で止め、止めたと記録する" 'wait_done "$ID3" && [[ $("$A" show "$ID3" | head -n 1) == *止めた* ]]'
"$A" ack "$ID3"

echo "== 4. 書きかけのある作業コピーは残す =="
reset_fake; touch "$F/agent.dirty"; echo 1 >"$F/agent.rc"
ID4="$(start developer 190)"
wait_done "$ID4"
OUT="$("$A" show "$ID4")"
check "失敗を記録し、エラー出力を出す" '[[ $(head -n 1 <<<"$OUT") == *失敗* ]] && grep -q "エラーの出力" <<<"$OUT"'
check "書きかけのある作業コピーは残す" '[[ -f "$R/.claude/worktrees/w-$ID4/wip.txt" ]]'
reset_fake; touch "$F/agent.nested"
ID5="$(start developer 191)"
wait_done "$ID5"
check "中に別の作業コピーがあれば、作業コピーを残す（中の書きかけを消さない）" '[[ -f "$R/.claude/worktrees/w-$ID5/.claude/worktrees/agent-x/wip.txt" ]]'
"$A" ack "$ID4" "$ID5"

echo "== 5. 中断の扱い =="
mkdir -p "$st/20260101T000000Z-developer-192"
printf 'role=developer\nticket=192\nstarted=1\n' >"$st/20260101T000000Z-developer-192/meta"
echo 999999 >"$st/20260101T000000Z-developer-192/pid"
check "終わりの記録がなく、プロセスもない担当は中断と出す" '"$A" list | grep -q "developer-192  developer  #192  中断"'

echo "== 6. フック =="
hk="$R/.claude/hooks"
echo '{}' | ZERO_PM_CYCLE=1 "$hk/guard-pm-agent.sh" 2>/dev/null; r1=$?
echo '{}' | "$hk/guard-pm-agent.sh"; r2=$?
check "PMの周（ZERO_PM_CYCLE=1）でだけ Agent ツールを止める" '[[ $r1 == 2 && $r2 == 0 ]]'
edit_json="{\"tool_input\":{\"file_path\":\"$R/scripts/pm-loop.sh\"},\"cwd\":\"$R\"}"
echo "$edit_json" | ZERO_AGENT_ROLE=developer "$hk/agent-role.sh" pre 2>/dev/null; r1=$?
echo "$edit_json" | ZERO_AGENT_ROLE=devops "$hk/agent-role.sh" pre; r2=$?
echo "$edit_json" | "$hk/agent-role.sh" pre; r3=$?
check "別のプロセスの developer・qa には関門のファイルを変えさせない（devops と担当でないセッションは止めない）" '[[ $r1 == 2 && $r2 == 0 && $r3 == 0 ]]'
# require-verify.sh：役割の定義と設定の両方から、同時に呼ばれても、verify は1回だけ流す
V="$T/verify-repo"
G init -q "$V" && mkdir -p "$V/scripts"
cat >"$V/scripts/verify.sh" <<EOF
#!/usr/bin/env bash
echo start >>"$F/verify.log"; sleep 2; echo end >>"$F/verify.log"
# dotnet build のように、終わった後も裏に残るプロセスを起動する（ロックを持ち越さないことの確かめ）
[[ -f "$F/verify.linger" ]] && { sleep 30 >/dev/null 2>&1 </dev/null & }
exit "\$(cat "$F/verify.rc" 2>/dev/null || echo 0)"
EOF
chmod +x "$V/scripts/verify.sh"
echo a >"$V/a.txt"; G -C "$V" add -A; G -C "$V" commit -qm a
export TMPDIR="$T/tmp"; mkdir -p "$TMPDIR"
both() { # 2つの Stop フックを同時に呼び、終了コードを r1・r2 に入れる
  echo "{\"cwd\":\"$V\"}" | ZERO_AGENT_ROLE=developer "$hk/agent-role.sh" stop 2>/dev/null & p1=$!
  echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh" 2>/dev/null & p2=$!
  wait "$p1"; r1=$?; wait "$p2"; r2=$?
}
echo b >>"$V/a.txt"
both
check "同時に呼ばれても verify は1回だけ流し、どちらも通す" '[[ $r1$r2 == 00 && $(grep -c start "$F/verify.log") == 1 ]]'
echo c >>"$V/a.txt"
echo 1 >"$F/verify.rc"; : >"$F/verify.log"
both
check "同時に呼ばれて落ちたときも verify は1回で、どちらも止め、失敗の数は1つだけ進める" '[[ $r1$r2 == 22 && $(grep -c start "$F/verify.log") == 1 && $(cat "$TMPDIR"/zero-verify-*.count) == 1 ]]'
rm -f "$F/verify.rc"; echo d >>"$V/a.txt"; : >"$F/verify.log"
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh"; r1=$?
check "状態が変われば流し直す" '[[ $r1 == 0 && $(grep -c start "$F/verify.log") == 1 ]]'
touch "$F/verify.linger"; echo e >>"$V/a.txt"
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh"; r1=$?
rm -f "$F/verify.linger"; echo f >>"$V/a.txt"; t0=$(date +%s)
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh"; r2=$?; t1=$(date +%s)
check "verify が裏に残したプロセスがあっても、次の確かめは待たされない" '[[ $r1$r2 == 00 && $(( t1 - t0 )) -lt 15 ]]'

echo
echo "結果：成功 ${pass}、失敗 ${failn}"
(( failn == 0 ))
