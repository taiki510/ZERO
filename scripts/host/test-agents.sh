#!/usr/bin/env bash
# 確認の式は check で後から eval するので、単一引用符の中の $ は意図どおり（SC2016）
# shellcheck disable=SC2016
# 別のプロセスの担当（scripts/agents.sh）と、それに関わるフック（.claude/hooks/guard-pm-agent.sh・agent-role.sh・
# require-verify.sh）と、動いている担当への連絡・区切り（tell・wrapup・agent-inbox.sh。#319）を、偽の claude で試す（ADR-0025）。本物の claude は呼ばない。
# 一時フォルダに偽の origin と作業コピーを作り、HOME と PATH を一時フォルダに向けて動かす。所要は30秒ほど。
#
# 使い方（Linux。bash・git・jq・setsid・timeout・pkill・pgrep・flock が要る）：scripts/host/test-agents.sh
#   作業コピーの今のファイル（コミットしていない変更も含む）を試す。CI（.github/workflows/ci.yml）でも動く。
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
real_git="$(command -v git)"
for cmd in git jq setsid timeout pkill pgrep tar flock; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "${cmd} がありません。" >&2; exit 1; }
done

T="$(mktemp -d)"
# zt807-<番号>：20 で担当が裏に残すプロセスの印（#807）。試験が途中で落ちても残さない
M="zt807-$$"
trap 'pkill -f "$T/" 2>/dev/null; pkill -KILL -f "$M-" 2>/dev/null; rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/home" "$T/fake"
export HOME="$T/home"
export PATH="$T/bin:/usr/local/bin:/usr/bin:/bin"
export ZT_FAKE_DIR="$T/fake" GIT_CONFIG_NOSYSTEM=1
# 本物の連続運転・担当の値を引き継がない
unset CLAUDE_CODE_OAUTH_TOKEN ANTHROPIC_API_KEY ZERO_PM_CYCLE ZERO_AGENTS_MANUAL ZERO_AGENT_ROLE ZERO_AGENT_ID \
  ZERO_AGENTS_MAX ZERO_AGENT_TIMEOUT ZERO_AGENT_BUDGET_USD ZERO_USAGE_LIMIT_5H ZERO_USAGE_LIMIT_7D ZERO_NTFY_TOPIC \
  ZERO_AGENTS_LOOP ZERO_USAGE_STOP_5H ZERO_USAGE_STOP_7D
# 試験を流すセッションの Claude Code の値も引き継がない（#769）。ここで試すのは仮想マシンの担当とフックの振る舞いで、
# クラウドのセッションの印 CLAUDE_CODE_REMOTE=true が残ると、require-verify.sh が verify を流さないクラウドの道に入り
# （#685）、区切り6・8・9・18が落ちる。印のほか、フックとスクリプトが読むセッションの ID（CLAUDE_CODE_REMOTE_SESSION_ID
# など）や CLAUDE_PROJECT_DIR も、Claude Code のセッションの中で流すかどうかで変わるので、名前が CLAUDE で始まる
# 環境変数をまとめて消す（仮想マシン・CI には元々ないので、そこでの結果は変わらない）。
while IFS= read -r v; do unset "$v"; done < <(compgen -e | grep -E '^CLAUDE')
F="$T/fake"
G() { "$real_git" -c user.name=test -c user.email=test@example.invalid "$@"; }

# 偽の claude：使用量の問い合わせ（--agent のない呼び出し）には $F/probe.out を返す。担当の起動では、引数・標準入力（指示）・
#   環境・場所を $F/agent-<回>.txt に書き、stream-json の system の行を出し、$F/agent.script があればその行を順に出し
#   （「sleep <秒>」の行は待つだけ）、$F/agent.sleep 秒待ち、$F/agent.dirty があれば作業コピーにファイルを残し、
#   $F/agent.nested があれば作業コピーの中の .claude/worktrees/ に別の作業コピーを作り、$F/agent.noresult がなければ
#   最後に result の行を出して、$F/agent.rc の終了コードで終わる
cat >"$T/bin/claude" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
if [[ " $* " != *" --agent "* ]]; then
  echo probe >>"$F/calls.log"
  cat "$F/probe.out"; exit 0
fi
n=$(( $(cat "$F/agent.n" 2>/dev/null || echo 0) + 1 )); echo "$n" >"$F/agent.n"
echo agent >>"$F/calls.log"
{ echo "pwd=$PWD"; echo "head=$(git rev-parse HEAD)"; printf 'arg=%s\n' "$@"; sed 's/^/stdin=/'
  env | grep -E '^(ZERO_|CLAUDE_CODE_)' ; echo "umask=$(umask)"; } >"$F/agent-$n.txt"
echo '{"type":"system","subtype":"init","cwd":"'"$PWD"'"}'
if [[ -f "$F/agent.script" ]]; then
  while IFS= read -r line; do
    if [[ "$line" == "sleep "* ]]; then sleep "${line#sleep }"; else printf '%s\n' "${line//@WT@/$PWD}"; fi
  done <"$F/agent.script"
fi
# $F/agent.hookloop があれば、その回数だけ、道具を使ったときのように受け箱のフックを呼び、渡された連絡を $F/hook-<回>.jsonl に
# 書く。$F/agent.obey があれば、「区切って終える」を受け取ったところで終える（#319）
if [[ -f "$F/agent.hookloop" ]]; then
  for (( i = 0; i < $(cat "$F/agent.hookloop"); i++ )); do
    out="$(echo '{"tool_name":"Bash"}' | "$PWD/.claude/hooks/agent-inbox.sh" PostToolUse)"
    [[ -n "$out" ]] && echo "$out" >>"$F/hook-$n.jsonl"
    if [[ -f "$F/agent.obey" ]] && grep -q '区切って終える' <<<"$out"; then break; fi
    sleep 0.3
  done
fi
# #807：番号ごとの $F/spawn-<番号>.sh があれば、作業コピーで動かす（裏にプロセスを残す担当のまね）。$F/sleep-<番号> があれば、
# agent.sleep の代わりにその秒数待つ（同時に動く担当ごとに長さを変える）
tk="${ZERO_AGENT_ID##*-}"
[[ -f "$F/spawn-$tk.sh" ]] && bash "$F/spawn-$tk.sh" </dev/null >/dev/null 2>&1
sleep "$(cat "$F/sleep-$tk" 2>/dev/null || cat "$F/agent.sleep" 2>/dev/null || echo 0)"
[[ -f "$F/agent.dirty" ]] && echo "書きかけ" >"$PWD/wip.txt"
if [[ -f "$F/agent.nested" ]]; then
  git worktree add -q --detach "$PWD/.claude/worktrees/agent-x" HEAD && echo "中の書きかけ" >"$PWD/.claude/worktrees/agent-x/wip.txt"
fi
echo "エラーの出力" >&2
[[ -f "$F/agent.noresult" ]] || printf '{"type":"result","is_error":false,"total_cost_usd":2.5,"modelUsage":{"claude-opus":{}},"result":"結果：完了 #%s"}\n' "$n"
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
agent_n() { # agent_n <ID>：その担当を偽の claude が何回目に動かしたか（起動を待つ。最大10秒）
  local i f
  for (( i = 0; i < 40; i++ )); do
    f="$(grep -lx "ZERO_AGENT_ID=$1" "$F"/agent-*.txt 2>/dev/null | head -n 1)"
    [[ -n "$f" ]] && { f="${f##*/agent-}"; echo "${f%.txt}"; return 0; }
    sleep 0.25
  done
}
reset_fake() { rm -f "$F/agent.sleep" "$F/agent.dirty" "$F/agent.nested" "$F/agent.rc" "$F/calls.log" "$F/agent.hookloop" "$F/agent.obey" "$F/agent.script" "$F/agent.noresult"; }
start() { (cd "$R" && "$A" start "$@" <<<"$prompt"); }
# a_grep <agents.sh の引数…> -- <grep の引数…>：agents.sh を動かし、終了コードが0で、かつ出力に見つかれば成功。
# 出力を変数で受けてから探す（`"$A" list | grep -q` だと、grep -q が先に閉じたときに list が SIGPIPE で落ちうる）。
# 終了コードも見るので、list・show が出力は正しいまま1で終わる退行（#339 M1）も見つける
a_grep() {
  local args=() o
  while (( $# )) && [[ "$1" != -- ]]; do args+=("$1"); shift; done
  shift
  o="$("$A" "${args[@]}")" || return 1
  grep -q "$@" <<<"$o"
}

echo "== 1. 起動・最終報告・片付け =="
probe 0.10
OUT="$(ZERO_AGENTS_MANUAL= ZERO_PM_CYCLE=1 start developer 185 --model opus --effort high 2>&1)"; RC=$?
ID1="$(tail -n 1 <<<"$OUT")"
check "PMの周の印で起動して、担当のIDを出す" '[[ $RC == 0 && "$ID1" =~ ^[0-9]{8}T[0-9]{6}Z-developer-185$ ]]'
check "終わりを記録する" 'wait_done "$ID1" && [[ $(cat "$st/$ID1/exit") == 0 ]]'
a="$F/agent-1.txt"
check "役割の定義・モデル・考える深さ・権限の指定で claude を起動し、指示は標準入力から渡す" 'grep -qx "arg=--agent" "$a" && grep -qx "arg=developer" "$a" && grep -qx "arg=opus" "$a" && grep -qx "arg=--effort" "$a" && grep -qx "arg=high" "$a" && grep -qx "arg=auto" "$a" && grep -qx "stdin=$prompt" "$a" && ! grep -qx "arg=$prompt" "$a"'
check "PMの周・手で使う印を外し、役割を知らせ、裏の担当を待つ上限を担当の時間にそろえる" '! grep -q "^ZERO_PM_CYCLE=" "$a" && ! grep -q "^ZERO_AGENTS_MANUAL=" "$a" && grep -qx "ZERO_AGENT_ROLE=developer" "$a" && grep -qx "CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS=14400000" "$a"'
check "origin に尋ねた main（手元の FETCH_HEAD や origin/main ではない）から作った、専用の作業コピーで動く" 'grep -qx "pwd=$R/.claude/worktrees/w-$ID1" "$a" && grep -qx "head=$origin_head" "$a"'
check "書きかけのない作業コピーは片付ける" '[[ ! -d "$R/.claude/worktrees/w-$ID1" ]] && ! G -C "$R" worktree list | grep -q "w-$ID1"'
OUT="$("$A" list)"; RC=$?
check "list に、成功・費用・未読を出す（終わった担当だけでも終了コード0）" '[[ $RC == 0 ]] && grep -q "$ID1  developer  #185  成功 .* \$2.5  未読" <<<"$OUT"'
OUT="$("$A" show "$ID1")"; RC=$?
check "show に最終報告とモデルを出す（終わった担当で終了コード0）" '[[ $RC == 0 ]] && grep -q "結果：完了 #1" <<<"$OUT" && grep -q "claude-opus" <<<"$OUT"'
"$A" ack "$ID1"
check "読んだ印を付けると list に出ない。--all には出る（どちらも終了コード0）" 'o="$("$A" list)" && [[ -z "$o" ]] && a_grep list --all -- "$ID1"'
reset_fake
ID1b="$(cd "$R" && "$A" start code-reviewer 263 <<'EOF'
- PR #263 をレビューしてください
EOF
)"
check "- で始まる指示も、そのまま標準入力で渡す" 'wait_done "$ID1b" && grep -qx -- "- PR #263 をレビューしてください" "$st/$ID1b/prompt.txt" && grep -qx -- "stdin=- PR #263 をレビューしてください" "$F/agent-2.txt"'
"$A" ack "$ID1b"
reset_fake
ID1c="$(cd "$R" && "$A" start code-reviewer 264 <<<'PR #264 の再確認（差分だけ）。前の結果：0123456')"
check "再確認の担当にだけ、固定の文書を渡さない印を付ける" 'wait_done "$ID1c" && grep -qx "ZERO_AGENT_RECHECK=1" "$F/agent-$(cat "$F/agent.n").txt" && [[ -s "$a" ]] && ! grep -q "^ZERO_AGENT_RECHECK=" "$a"'
"$A" ack "$ID1c"

echo "== 2. 起動したセッションが終わっても止まらない =="
reset_fake; echo 4 >"$F/agent.sleep"
# 起動したプロセスを、timeout がプロセスグループごと止める（PMの周の時間切れや、Claude Code の終了のまね）。
# 止めるのは、start が担当のIDを出して戻った後（担当の claude が動いている間）。止める時刻を秒数で決め打ちすると
# （以前は timeout 2）、負荷の高いときに start がIDを出す前に止まり、担当が作られずに落ちていた（#716）。
# timeout は、自分が SIGTERM を受けたときも、時間切れと同じく子とプロセスグループの全体に送る。60秒は start が戻らないときの守り
rm -f "$T/start2.out" "$T/start2.done"
(cd "$R" && exec timeout 60 bash -c "\"$A\" start qa 186 <<<\"$prompt\" >\"$T/start2.out\" 2>&1; touch \"$T/start2.done\"; sleep 30") &
tpid=$!
for (( i = 0; i < 240; i++ )); do [[ -f "$T/start2.done" ]] && break; sleep 0.25; done
OUT="$(cat "$T/start2.out" 2>/dev/null)"
ID2="$(head -n 1 <<<"$OUT")"
[[ -n "$ID2" && -d "$st/$ID2" && ! -f "$st/$ID2/exit" ]]; alive2=$?   # 止める時点で、担当はまだ動いている
kill -TERM "$tpid" 2>/dev/null; wait "$tpid"; trc=$?
check "起動したプロセスが止められても、担当は最後まで動く" '[[ "$ID2" == *-qa-186 && $alive2 == 0 && $trc == 143 ]] && wait_done "$ID2" && [[ $(cat "$st/$ID2/exit") == 0 ]] && [[ $("$A" show "$ID2" | head -n 1) == *成功* ]]'
"$A" ack "$ID2"

echo "== 3. 起動しない場合 =="
reset_fake; echo 6 >"$F/agent.sleep"
ID3="$(start developer 187)"
OUT="$(start developer 187 2>&1)"; RC=$?
check "同じ役割・同じ番号の担当が動いていれば起動しない" '[[ $RC == 6 ]] && grep -q "$ID3" <<<"$OUT"'
check "list に実行中を出す" 'a_grep list -- "$ID3  developer  #187  実行中"'
OUT="$(ZERO_AGENTS_MAX=1 start developer 188 2>&1)"; RC=$?
check "動いている担当が上限の数なら起動しない" '[[ $RC == 5 ]]'
OUT="$(ZERO_AGENTS_MANUAL= start developer 188 2>&1)"; RC=$?
check "PMの周の印も手で使う印もなければ起動しない（担当が担当を起動し続けない）" '[[ $RC == 4 ]]'
probe 0.95
: >"$F/calls.log"
OUT="$(start developer 189 2>&1)"; RC=$?
check "使用量が上限（既定の5時間枠95%）に達していれば起動しない（担当の claude を呼ばない）" '[[ $RC == 3 ]] && ! grep -qx agent "$F/calls.log"'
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

echo "== 4b. 下書き・PRの版・まとめての片付け（#1267） =="
W="$R/.claude/worktrees"
# after <番号> <<'EOF'：担当が、終わる前に作業コピーで動かすコマンド
after() { cat >"$F/spawn-$1.sh"; }
run1() { local i; i="$(start "$1" "$2")"; wait_done "$i"; "$A" ack "$i"; echo "$i"; } # run1 <役割> <番号>：起動して終わりまで待つ
export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=t@example.invalid GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=t@example.invalid
# 手元のどの ref からも届かず、GitHub の PR の先端（refs/pull/7/head）からだけ届くコミット
G clone -q "$T/origin.git" "$T/pr" 2>/dev/null
G -C "$T/pr" commit -q --allow-empty -m "PRの版"
G -C "$T/pr" push -q origin HEAD:refs/pull/7/head
reset_fake
echo 'mkdir .drafts && echo 本文 >.drafts/review.md' | after 1901
echo 'mkdir .drafts && echo 本文 >.drafts/review.md; grep -v drafts .gitignore >g; mv g .gitignore; git switch -qc old-ignore; git commit -qam x' | after 1902
echo 'git fetch -q origin refs/pull/7/head; git checkout -q --detach FETCH_HEAD' | after 1903
echo 'git fetch -q origin refs/pull/7/head; git checkout -q --detach FETCH_HEAD; git commit -q --allow-empty -m 書きかけ' | after 1904
echo 'echo 変更 >>README.md; mkdir .drafts; echo 本文 >.drafts/a.md' | after 1905
echo 'echo 本文 >review-1.md; mkdir .review-1; echo 本文 >".review-1/c.md"' | after 1906
echo 'echo 本文 >review-1.md; mkdir -p docs; echo 設計 >docs/review-new.md' | after 1907
echo 'rm .git' | after 1908
echo 'mkdir .drafts && echo 本文 >.drafts/review.md' | after 1909
D1="$(run1 code-reviewer 1901)"; D2="$(run1 code-reviewer 1902)"; D3="$(run1 code-reviewer 1903)"
D4="$(run1 code-reviewer 1904)"; D5="$(run1 developer 1905)"; D6="$(run1 code-reviewer 1906)"
D7="$(run1 developer 1907)"; D8="$(run1 developer 1908)"
echo 1 >"$F/agent.rc"; D9="$(run1 code-reviewer 1909)"; rm -f "$F/agent.rc"
OUT="$(ls "$W")"
check "下書きの置き場（.drafts/）だけに残して終われば片付ける" '[[ ! -e "$W/w-$D1" ]]'
check ".gitignore に置き場のない古い版を取り出していても片付ける" '[[ ! -e "$W/w-$D2" ]] && G -C "$R" rev-parse -q --verify old-ignore >/dev/null'
check "PRの版をブランチなしで取り出して終わっても片付ける" '[[ ! -e "$W/w-$D3" ]]'
check "ブランチにもPRにもないコミットがあれば残す" '[[ -d "$W/w-$D4" ]]'
check "追跡中のファイルの変更があれば、下書きごと残す" '[[ -f "$W/w-$D5/.drafts/a.md" ]]'
check "置き場の外の未追跡のファイルがあれば残す" '[[ -f "$W/w-$D6/review-1.md" && -f "$W/w-$D7/docs/review-new.md" ]]'
check "作業コピーとして読めない（.git がない）ものは残す" '[[ -d "$W/w-$D8" ]]'
check "失敗して終わった担当の下書きは残す" '[[ -f "$W/w-$D9/.drafts/review.md" ]]'
# まとめての片付け。動いている担当（下書きだけ）と、担当のものでない作業コピーも置く
echo 'echo 本文 >review-1.md' | after 1910
echo 60 >"$F/sleep-1910"
D10="$(start code-reviewer 1910)"
for (( i = 0; i < 40; i++ )); do [[ -f "$W/w-$D10/review-1.md" ]] && break; sleep 0.25; done
G -C "$R" worktree add -q --detach "$W/agent-y" HEAD
# 前の版が残した、変更のない PR の版（今の終わりの片付けなら消えるもの）
G -C "$R" worktree add -q --detach "$W/w-$D3" "$(G -C "$T/pr" rev-parse HEAD)"
before="$(ls "$W")"
OUT="$("$A" prune)"; RC=$?
check "prune は消すものと残すものを出すだけで、何も消さない" '[[ $RC == 0 && "$(ls "$W")" == "$before" && -f "$W/w-$D6/review-1.md" ]] && grep -q "^消す  w-$D3 .*変更なし" <<<"$OUT" && grep -q "^消す  w-$D6 .*下書きだけ" <<<"$OUT" && [[ $(grep -c "^消す " <<<"$OUT") == 2 ]]'
check "prune は残す理由を出す" 'grep -q "^残す  w-$D4 .*ブランチにもPRにもないコミット" <<<"$OUT" && grep -q "^残す  w-$D5 .*追跡中のファイルに変更" <<<"$OUT" && grep -q "^残す  w-$D7 .*docs/review-new.md" <<<"$OUT" && grep -q "^残す  w-$D8 .*読めない" <<<"$OUT" && grep -q "^残す  w-$D9 .*成功せずに終わった" <<<"$OUT" && grep -q "^残す  w-$D10 .*動いている" <<<"$OUT" && grep -q "^残す  w-$ID5 .*中に別の作業コピー" <<<"$OUT" && grep -q "^残す  agent-y .*担当の作業コピーではない" <<<"$OUT"'
OUT="$(ZERO_AGENTS_MANUAL= "$A" prune --run 2>&1)"; RC=$?
check "PMの周の印も手で使う印もなければ prune --run は消さない" '[[ $RC == 4 && "$(ls "$W")" == "$before" ]]'
OUT="$("$A" prune --run)"; RC=$?
check "prune --run は「消す」と出したものだけを消す" '[[ $RC == 0 && ! -e "$W/w-$D3" && ! -e "$W/w-$D6" && "$(ls "$W")" == "$(grep -vxF -e "w-$D3" -e "w-$D6" <<<"$before")" && -f "$W/w-$D10/review-1.md" && -f "$W/w-$D7/review-1.md" && -f "$W/w-$ID4/wip.txt" ]]'
"$A" stop "$D10" >/dev/null; wait_done "$D10"; "$A" ack "$D10"
rm -f "$F"/spawn-19*.sh "$F"/sleep-1910
unset GIT_AUTHOR_NAME GIT_AUTHOR_EMAIL GIT_COMMITTER_NAME GIT_COMMITTER_EMAIL

echo "== 5. 中断の扱い =="
mkdir -p "$st/20260101T000000Z-developer-192"
printf 'role=developer\nticket=192\nstarted=1\n' >"$st/20260101T000000Z-developer-192/meta"
echo 999999 >"$st/20260101T000000Z-developer-192/pid"
check "終わりの記録がなく、プロセスもない担当は中断と出す" 'a_grep list -- "developer-192  developer  #192  中断"'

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
# #406：作業コピーを変えずに終えようとし直したときも失敗を数え、3回目で終われる（同じ状態の結果を返すだけで数が進まなかった）
# aged：失敗・終了の記録を10秒前に書かれたことにする（担当がし直すまでの応答の時間を、待たずに試すため。フックは
#   記録から5秒以内に呼ばれたものを同じ停止の並行の呼び出しとみなす）
aged() { local f t s; for f in "$TMPDIR"/zero-verify-*.failed "$TMPDIR"/zero-verify-*.released; do
  [[ -f "$f" ]] || continue; read -r s t <"$f"; echo "$s $(( t - 10000000000 ))" >"$f"; done; }
: >"$F/verify.log"
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh" 2>/dev/null; r1=$?
check "落ちた直後（5秒以内）に同じ状態で呼ばれたら、同じ停止の並行の呼び出しとみなし、止めて数を進めない（#409）" '[[ $r1 == 2 && $(grep -c start "$F/verify.log") == 0 && $(cat "$TMPDIR"/zero-verify-*.count) == 1 ]]'
aged
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh" 2>"$F/rv2.err"; r1=$?
check "同じ状態で終えようとし直すと、流し直さずに止め、失敗の数を2に進める（#406）" '[[ $r1 == 2 && $(grep -c start "$F/verify.log") == 0 && $(cat "$TMPDIR"/zero-verify-*.count) == 2 ]] && grep -q "2回目" "$F/rv2.err"'
aged; both
check "同じ状態の3回目は、同時に2つ呼ばれても、どちらも終わりを認め、数を片付ける（#406）" '[[ $r1$r2 == 00 && $(grep -c start "$F/verify.log") == 0 ]] && ! ls "$TMPDIR"/zero-verify-*.count >/dev/null 2>&1'
aged; echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh" 2>/dev/null; r1=$?
check "終わりを認めた後に同じ状態で呼ばれたら、数え直しを1回目から始める（#406）" '[[ $r1 == 2 && $(grep -c start "$F/verify.log") == 1 && $(cat "$TMPDIR"/zero-verify-*.count) == 1 ]]'
# #409：並行の2つ目の起動が少し遅れ、先の方が流し直さずに数えて記録を書いた後に呼ばれても、同じ停止として数えない
skewed() { # 2つの Stop フックを、2つ目を $1 秒遅らせて呼び、終了コードを r1・r2 に入れる
  echo "{\"cwd\":\"$V\"}" | ZERO_AGENT_ROLE=developer "$hk/agent-role.sh" stop 2>/dev/null & p1=$!
  sleep "$1"; echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh" 2>"$F/rv-skew.err" & p2=$!
  wait "$p1"; r1=$?; wait "$p2"; r2=$?
}
for d in 0.1 0.3; do
  # 1回目（verify を流して落ちる。0.3 の回は、前の回で終わりを認めた後の数え直し）
  aged; : >"$F/verify.log"
  [[ $d == 0.1 ]] || { echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh" 2>/dev/null; aged; }
  skewed "$d"
  check "2回目のし直しで、2つ目が${d}秒遅れて呼ばれても、どちらも止め、数はちょうど2（#409）" '[[ $r1$r2 == 22 && $(cat "$TMPDIR"/zero-verify-*.count) == 2 ]] && grep -q "2回目" "$F/rv-skew.err" && grep -q "3回目で終了が認められる" "$F/rv-skew.err"'
  aged; : >"$F/verify.log"
  skewed "$d"
  check "3回目のし直しで、2つ目が${d}秒遅れて呼ばれても、どちらも終わりを認め、verify を流さない（#409）" '[[ $r1$r2 == 00 && $(grep -c start "$F/verify.log") == 0 ]] && ! ls "$TMPDIR"/zero-verify-*.count >/dev/null 2>&1'
done
aged
rm -f "$F/verify.rc"; echo d >>"$V/a.txt"; : >"$F/verify.log"
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh"; r1=$?
check "状態が変われば流し直す" '[[ $r1 == 0 && $(grep -c start "$F/verify.log") == 1 ]]'
touch "$F/verify.linger"; echo e >>"$V/a.txt"
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh"; r1=$?
rm -f "$F/verify.linger"; echo f >>"$V/a.txt"; t0=$(date +%s)
echo "{\"cwd\":\"$V\"}" | "$hk/require-verify.sh"; r2=$?; t1=$(date +%s)
check "verify が裏に残したプロセスがあっても、次の確かめは待たされない" '[[ $r1$r2 == 00 && $(( t1 - t0 )) -lt 15 ]]'

echo "== 7. 動いている担当への連絡（tell）と受け箱のフック（#319） =="
reset_fake; echo 20 >"$F/agent.sleep"
ID7="$(start developer 193)"
n7="$(agent_n "$ID7")"
nonce7="$(sed -n 's/^nonce=//p' "$st/$ID7/meta")"
check "起動のときに合言葉（英数字10文字）と、役割の既定の持ち時間・成果の種類・時間の上限（秒）を記録する" '[[ "$nonce7" =~ ^[A-Za-z0-9]{10}$ ]] && grep -qx "limit_sec=10800" "$st/$ID7/meta" && grep -qx "timebox_sec=7200" "$st/$ID7/meta" && grep -qx "deliver=pr" "$st/$ID7/meta"'
check "担当の標準入力に、PMの指示の後に連絡の受け取り方と合言葉を足す。prompt.txt はPMの指示のまま" 'grep -qx "stdin=$prompt" "$F/agent-$n7.txt" && grep -q "^stdin=.*【PMからの連絡 ${nonce7}】" "$F/agent-$n7.txt" && ! grep -q "合言葉" "$st/$ID7/prompt.txt"'
OUT="$(printf '範囲を変えます。\033[31m全件の試験は流さない\n' | "$A" tell "$ID7" 2>&1)"; RC=$?
inb=("$st/$ID7"/inbox/*-tell.txt)
check "担当の標準入力に、コマンドを1つずつ打つことと、断られたら単純なコマンドに分けることの指示を足す（#811）" 'grep -q "^stdin=## コマンドの打ち方" "$F/agent-$n7.txt" && grep -q "^stdin=- コマンドは1つずつ打つ。つないだ形" "$F/agent-$n7.txt" && grep -q "^stdin=- 断られたら、同じ操作を押し通さず、許可されている単純なコマンドに分けて" "$F/agent-$n7.txt" && ! grep -q "コマンドの打ち方" "$st/$ID7/prompt.txt"'
check "担当の標準入力に、道具を並べて呼ばないことと、接続の失敗の扱い（打ち直すのは実行前のフックの失敗だけ。検査をよけない）の指示を足す（#990）" 'grep -q "^stdin=- Bash・Edit・Write は同時に並べて呼ばず" "$F/agent-$n7.txt" && grep -q "^stdin=- .Connection closed by … port 22. は.*フック（.guard-….・.agent-role.sh.）の失敗ならコマンドは動いていない.*別の道具で検査をよけない.*動いたかを確かめてから" "$F/agent-$n7.txt"'
check "tell で受け箱に置く。見出しに合言葉を付け、制御文字を取り除く" '[[ $RC == 0 && -f "${inb[0]}" ]] && head -n 1 "${inb[0]}" | grep -q "^【PMからの連絡 ${nonce7}】（連絡。" && grep -qx "範囲を変えます。\[31m全件の試験は流さない" "${inb[0]}"'
check "list に未受領の連絡の数を出す" 'a_grep list -- "$ID7  developer  #193  実行中（連絡 未受領1件）"'
check "show に、送った連絡と未受領を出す" 'a_grep show "$ID7" -- "tell  未受領  範囲を変えます。"'
# PMのセッション・オーナーの端末・監視役（ZERO_AGENT_ID がない）と、担当の中のサブエージェント（入力に agent_id）には渡さない
o1="$(echo '{}' | ZERO_AGENT_ID= "$hk/agent-inbox.sh" PostToolUse)"
o2="$(echo '{"agent_id":"sub-1","agent_type":"developer"}' | ZERO_AGENT_ID="$ID7" "$hk/agent-inbox.sh" PostToolUse)"
o3="$(echo '{}' | ZERO_AGENT_ID="../$ID7" "$hk/agent-inbox.sh" PostToolUse)"
check "担当でないセッション・サブエージェント・形の違うIDには渡さず、受け箱に残す" '[[ -z "$o1$o2$o3" && -f "${inb[0]}" ]]'
# 同時に5回呼んでも1回だけ渡す（PreToolUse・PostToolUse・並行の道具の呼び出し）
for k in 1 2 3 4 5; do
  ( echo '{"tool_name":"Bash"}' | ZERO_AGENT_ID="$ID7" "$hk/agent-inbox.sh" PostToolUse >"$F/par-$k.out" ) &
done
wait
OUT="$(cat "$F"/par-*.out)"
check "同時に呼ばれても、連絡は1回だけ渡す" '[[ $(grep -l "範囲を変えます" "$F"/par-*.out | wc -l) == 1 ]] && [[ -z "$(ls "$st/$ID7/inbox/")" ]]'
check "渡すときは PostToolUse の additionalContext で、中身のとおりに渡す" '[[ $(jq -rs "map(select(.hookSpecificOutput.hookEventName == \"PostToolUse\")) | .[0].hookSpecificOutput.additionalContext" "$F"/par-*.out | grep -c "全件の試験は流さない") == 1 ]]'
o4="$(echo '{}' | ZERO_AGENT_ID="$ID7" "$hk/agent-inbox.sh" PostToolUse)"
check "渡した連絡は2回目には渡さない" '[[ -z "$o4" ]]'
check "送った時刻と受け取った時刻を記録し、show に出す" 'grep -q " queued .*-tell.txt tell$" "$st/$ID7/messages.log" && grep -q " delivered .*-tell.txt PostToolUse$" "$st/$ID7/messages.log" && a_grep show "$ID7" -- "tell  受け取り .*（PostToolUse）  範囲を変えます。"'
printf '2件目\n' | "$A" tell "$ID7" >/dev/null; printf '3件目\n' | "$A" tell "$ID7" >/dev/null
OUT="$(echo '{"stop_hook_active":false}' | ZERO_AGENT_ID="$ID7" "$hk/agent-inbox.sh" Stop)"
check "終えようとしたとき（Stop）は decision: block で、残っていた連絡を送った順にまとめて渡す" '[[ $(jq -r .decision <<<"$OUT") == block ]] && jq -r .reason <<<"$OUT" | tr "\n" " " | grep -q "2件目.*3件目"'
OUT="$(printf 'x\n' | ZERO_AGENTS_MANUAL= "$A" tell "$ID7" 2>&1)"; r1=$?
OUT="$(printf '  \n' | "$A" tell "$ID7" 2>&1)"; r2=$?
OUT="$(head -c 4001 /dev/zero | tr '\0' a | "$A" tell "$ID7" 2>&1)"; r3=$?
OUT="$(printf '\xff\xfe\n' | "$A" tell "$ID7" 2>&1)"; r4=$?
check "印のないとき・空・4000バイトを超える・UTF-8 でない連絡は断る" '[[ "$r1$r2$r3$r4" == 4222 ]]'
OUT="$(printf 'x\n' | "$A" tell "$ID1" 2>&1)"; RC=$?
check "動いていない担当への連絡は断る" '[[ $RC == 7 ]] && grep -q "動いていない" <<<"$OUT"'
sed -i '/^nonce=/d' "$st/$ID7/meta"
OUT="$(printf 'x\n' | "$A" tell "$ID7" 2>&1)"; RC=$?
check "合言葉のない（連絡を受け取れない版で起動した）担当への連絡は断る" '[[ $RC == 8 ]]'
echo "nonce=$nonce7" >>"$st/$ID7/meta"

echo "== 8. 区切って終える（wrapup） =="
OUT="$("$A" wrapup "$ID7" 0 2>&1)"; r1=$?
OUT="$("$A" wrapup "$ID7" 2h 2>&1)"; r2=$?
OUT="$("$A" wrapup "$ID7" 1x 2>&1)"; r3=$?
OUT="$(ZERO_AGENTS_MANUAL= "$A" wrapup "$ID7" 2>&1)"; r4=$?
check "猶予の誤り（0・1時間を超える・読めない形）と、印のないときは断る" '[[ "$r1$r2$r3$r4" == 2224 ]] && [[ ! -f "$st/$ID7/wrapup" ]]'
OUT="$(ZERO_WRAPUP_POLL_SEC=1 "$A" wrapup "$ID7" 3s 2>&1)"; RC=$?
inb=("$st/$ID7"/inbox/*-wrapup.txt)
check "wrapup で定型の「区切って終える」を、合言葉つきで受け箱に置く" '[[ $RC == 0 && -f "${inb[0]}" ]] && head -n 1 "${inb[0]}" | grep -q "^【PMからの連絡 ${nonce7}：区切って終える】" && grep -q "最終報告の初めに「結果：区切った（PMの指示）」" "${inb[0]}"'
check "list に区切り待ちを出す" 'a_grep list -- "$ID7  developer  #193  実行中（区切り待ち [0-9:]* まで、連絡 未受領1件）"'
OUT="$("$A" wrapup "$ID7" 2>&1)"; RC=$?
check "区切りを頼み済みなら送り直さない" '[[ $RC == 0 ]] && grep -q "頼み済み" <<<"$OUT" && [[ $(ls "$st/$ID7"/inbox/ | wc -l) == 1 ]]'
wait_done "$ID7"; OUT="$("$A" list; "$A" show "$ID7")"
check "猶予を過ぎても動いていれば止め、「止めた（区切りの猶予切れ）」と出す" 'grep -q "$ID7  developer  #193  止めた（区切りの猶予切れ）" <<<"$OUT" && grep -q "区切りの猶予を過ぎても動いていたため止めた" <<<"$OUT"'
"$A" ack "$ID7"
# 連絡に従う担当：「区切って終える」を受け取ったら終える
reset_fake; echo 100 >"$F/agent.hookloop"; touch "$F/agent.obey"
ID8="$(start developer 194)"
n8="$(agent_n "$ID8")"
OUT="$("$A" wrapup "$ID8" 30s 2>&1)"; RC=$?
check "動いている担当は次の道具の呼び出しで区切りを受け取り、猶予の中で終えれば「区切った」と出す" '[[ $RC == 0 ]] && wait_done "$ID8" && grep -q "区切って終える" "$F/hook-$n8.jsonl" && a_grep list -- "$ID8  developer  #194  区切った"'
check "区切った担当は止めない（stopped の印がない）" '[[ ! -e "$st/$ID8/stopped" ]]'
OUT="$("$A" show "$ID8")"
check "show に終了コードを出す" 'grep -qx "終了コード：0" <<<"$OUT"'
# 区切りを頼んだ後に失敗で終わった担当は「区切った」と出さない（#328 のレビュー。設計メモ 3.6）
jq -c '.is_error = true' "$st/$ID8/out.json" >"$st/$ID8/out.json.t" && mv "$st/$ID8/out.json.t" "$st/$ID8/out.json"
OUT="$("$A" list --all; "$A" show "$ID8")"
check "区切りの依頼後に is_error で終わった担当は「失敗（区切りの依頼後）」と出し、show に is_error を出す" 'grep -q "$ID8  developer  #194  失敗（区切りの依頼後）" <<<"$OUT" && grep -qx "終了コード：0（is_error）" <<<"$OUT"'
"$A" ack "$ID8"
reset_fake; echo 100 >"$F/agent.hookloop"; touch "$F/agent.obey"; echo 1 >"$F/agent.rc"
ID9="$(start developer 196)"
OUT="$("$A" wrapup "$ID9" 30s 2>&1)"; RC=$?
wait_done "$ID9"; OUT="$("$A" list; "$A" show "$ID9")"
check "区切りの依頼後に終了コード1で終わった担当は「失敗（区切りの依頼後）」と出し、show に終了コードを出す" '[[ $RC == 0 ]] && grep -q "$ID9  developer  #196  失敗（区切りの依頼後）" <<<"$OUT" && grep -qx "終了コード：1" <<<"$OUT" && ! grep -q "区切った  開始" <<<"$OUT"'
"$A" ack "$ID9"

echo "== 9. 区切りと verify のフック、持ち時間の8割の知らせ =="
FAKEID="20260101T000000Z-developer-195"
mkdir -p "$st/$FAKEID"
printf 'role=developer\nticket=195\nstarted=%s\nnonce=abcDEF1234\nlimit_sec=100\n' "$(( $(date +%s) - 10 ))" >"$st/$FAKEID/meta"
echo 1 >"$F/verify.rc"; : >"$F/verify.log"; echo g >>"$V/a.txt"
echo "{\"cwd\":\"$V\"}" | ZERO_AGENT_ROLE=developer ZERO_AGENT_ID="$FAKEID" "$hk/agent-role.sh" stop 2>/dev/null; r1=$?
check "区切りを頼んでいない developer は、verify が通らないと終われない（今のまま）" '[[ $r1 == 2 && $(grep -c start "$F/verify.log") == 1 ]]'
printf 'requested=1\ndeadline=2\ngrace=1\n' >"$st/$FAKEID/wrapup"; : >"$F/verify.log"; echo h >>"$V/a.txt"
echo "{\"cwd\":\"$V\"}" | ZERO_AGENT_ROLE=developer ZERO_AGENT_ID="$FAKEID" "$hk/agent-role.sh" stop 2>/dev/null; r1=$?
echo "{\"cwd\":\"$V\"}" | ZERO_AGENT_ID="$FAKEID" "$hk/require-verify.sh" 2>/dev/null; r2=$?
echo "{\"cwd\":\"$V\"}" | ZERO_AGENT_ROLE=developer "$hk/agent-role.sh" stop 2>/dev/null; r3=$?
check "区切りを頼んだ担当は、verify で引き止めない（agent-role.sh・require-verify.sh とも。担当のIDがなければ今のまま）" '[[ "$r1$r2$r3" == 002 && $(grep -c start "$F/verify.log") == 1 ]]'
rm -f "$F/verify.rc"
o1="$(echo '{}' | ZERO_AGENT_ID="$FAKEID" "$hk/agent-inbox.sh" PreToolUse)"
check "持ち時間の8割より前は知らせない" '[[ -z "$o1" && ! -d "$st/$FAKEID/timebox-notice" ]]'
sed -i "s/^started=.*/started=$(( $(date +%s) - 81 ))/" "$st/$FAKEID/meta"
o1="$(echo '{}' | ZERO_AGENT_ID="$FAKEID" "$hk/agent-inbox.sh" PreToolUse)"
o2="$(echo '{}' | ZERO_AGENT_ID="$FAKEID" "$hk/agent-inbox.sh" PostToolUse)"
check "時間の上限の8割を過ぎたら、「区切る準備を」を1回だけ渡す" '[[ -z "$o2" ]] && jq -r .hookSpecificOutput.additionalContext <<<"$o1" | grep -q "^【PMからの連絡 abcDEF1234】（持ち時間の知らせ。" && grep -q " delivered .*-timebox.txt PreToolUse$" "$st/$FAKEID/messages.log"'
rmdir "$st/$FAKEID/timebox-notice"; echo "timebox_sec=1000" >>"$st/$FAKEID/meta"
o1="$(echo '{}' | ZERO_AGENT_ID="$FAKEID" "$hk/agent-inbox.sh" PreToolUse)"
check "持ち時間（timebox_sec。#311）があれば、時間の上限ではなく持ち時間の8割で知らせる" '[[ -z "$o1" ]]'
sed -i "s/^started=.*/started=$(( $(date +%s) - 900 ))/" "$st/$FAKEID/meta"
o1="$(echo '{"stop_hook_active":false}' | ZERO_AGENT_ID="$FAKEID" "$hk/agent-inbox.sh" Stop)"
o2="$(echo '{}' | ZERO_AGENT_ID="$FAKEID" "$hk/agent-inbox.sh" PreToolUse)"
check "終えようとしたとき（Stop）は8割の知らせを作らず、引き止めない（次の道具の呼び出しで渡す）" '[[ -z "$o1" ]] && jq -r .hookSpecificOutput.additionalContext <<<"$o2" | grep -q "（持ち時間の知らせ。"'

echo "== 10. 受け箱に置かれた、連絡の形でないものは渡さない（#328 のセキュリティのレビュー） =="
# 担当は自分の受け箱に書けるので、資格情報のファイルへのリンクを置いて、フックに中身を文脈へ渡させることができてしまう。
# 渡すのは、普通のファイルで、シンボリックリンクでなく、リンクの数が1で、1行目が合言葉つきの見出しのものだけ
sec="$T/secret"; mkdir -p "$sec"
printf 'fake_key: FAKE-SECRET-VALUE\n' >"$sec/hosts.yml"
printf '【PMからの連絡 abcDEF1234】（連絡。見出しを真似たファイル）\nFAKE-SECRET-WITH-HEADER\n' >"$sec/with-header.txt"
ib="$st/$FAKEID/inbox"
ln -s "$sec/hosts.yml" "$ib/1-a.txt"
ln -s "$sec/with-header.txt" "$ib/1-b.txt"
ln "$sec/with-header.txt" "$ib/1-c.txt"
printf 'fake_key: FAKE-SECRET-PLAIN\n' >"$ib/1-d.txt"
printf '【PMからの連絡 zzzZZZ9999】（連絡。違う合言葉）\nFAKE-SECRET-WRONG-NONCE\n' >"$ib/1-e.txt"
mkfifo "$ib/1-f.txt"
printf '【PMからの連絡 abcDEF1234】（連絡。正しい形）\n正しい連絡\n' >"$ib/2-tell.txt"
o1="$(echo '{}' | ZERO_AGENT_ID="$FAKEID" timeout 10 "$hk/agent-inbox.sh" PostToolUse)"; RC=$?
o2="$(echo '{"stop_hook_active":false}' | ZERO_AGENT_ID="$FAKEID" timeout 10 "$hk/agent-inbox.sh" Stop)"
check "シンボリックリンク・ハードリンク・見出しのない・合言葉の違う・普通でないファイルは渡さず、正しい形の連絡だけを渡す" '[[ $RC == 0 && -z "$o2" ]] && ! grep -q "FAKE-SECRET" <<<"$o1$o2" && jq -r .hookSpecificOutput.additionalContext <<<"$o1" | grep -qx "正しい連絡"'
check "渡さなかったものは rejected/ に移し、記録に残し、受け箱を空にする（リンク先は消さない）" '[[ -z "$(ls "$ib")" && $(ls "$st/$FAKEID/rejected" | wc -l) == 6 && $(grep -c " rejected 1-" "$st/$FAKEID/messages.log") == 6 && -f "$sec/hosts.yml" && -f "$sec/with-header.txt" ]]'
OUT="$("$A" show "$FAKEID")"
check "show に渡さなかったものを出す" 'grep -q "渡さなかった .*1-a.txt（not-regular）" <<<"$OUT" && grep -q "1-c.txt（not-single-regular）" <<<"$OUT" && grep -q "1-d.txt（no-header）" <<<"$OUT"'

echo "== 11. 持ち時間と成果の種類（--timebox・--deliver。#311） =="
reset_fake
ID11="$(start developer 311 --timebox 45m --deliver push)"
wait_done "$ID11"
check "--timebox・--deliver を meta に残し、上限を持ち時間＋30分にする" 'grep -qx "timebox_sec=2700" "$st/$ID11/meta" && grep -qx "deliver=push" "$st/$ID11/meta" && grep -qx "limit_sec=4500" "$st/$ID11/meta"'
OUT="$("$A" list --all; "$A" show "$ID11")"
check "list・show に経過と持ち時間・上限、show に成果の種類を出す" 'grep -q "$ID11  developer  #311  成功  開始 .*  0分／持ち時間45分（上限75分）" <<<"$OUT" && grep -q "持ち時間：45分  成果の種類：push  時間の上限：75分" <<<"$OUT"'
ID11b="$(start code-reviewer 311)"; wait_done "$ID11b"
ID11c="$(start product-reviewer 311)"; wait_done "$ID11c"
ID11d="$(start dev-lead 311)"; wait_done "$ID11d"
ID11e="$(start qa 311)"; wait_done "$ID11e"
m() { printf '%s/%s/%s' "$(sed -n 's/^timebox_sec=//p' "$st/$1/meta")" "$(sed -n 's/^limit_sec=//p' "$st/$1/meta")" "$(sed -n 's/^deliver=//p' "$st/$1/meta")"; }
check "渡さなければ役割の既定（レビュー30分→上限60分・comment、product-reviewer 1時間→90分・comment、dev-lead 3時間→4時間・pr、qa 1時間・pr）" '[[ "$(m "$ID11b")" == 1800/3600/comment && "$(m "$ID11c")" == 3600/5400/comment && "$(m "$ID11d")" == 10800/14400/pr && "$(m "$ID11e")" == 3600/5400/pr ]]'
ID11f="$(ZERO_AGENT_TIMEOUT=3h start developer 312 --timebox 150m --deliver none)"; wait_done "$ID11f"
check "上限は天井（ZERO_AGENT_TIMEOUT）を超えない（2時間30分→天井3時間）" '[[ "$(m "$ID11f")" == 9000/10800/none ]]'
ID11g="$(start developer 313 --timebox 210)"; wait_done "$ID11g"
check "数字だけなら分。持ち時間は「天井 − 30分」まで渡せる（3時間30分→上限4時間）" '[[ "$(m "$ID11g")" == 12600/14400/pr ]]'
OUT="$(start developer 314 --timebox 211m 2>&1)"; r1=$?
OUT="$(start developer 314 --timebox 4h 2>&1)"; r2=$?
OUT="$(start developer 314 --timebox 9m 2>&1)"; r3=$?
OUT="$(start developer 314 --timebox 1x 2>&1)"; r4=$?
OUT="$(start developer 314 --deliver mail 2>&1)"; r5=$?
OUT="$(start developer 314 --timebox 2>&1)"; r6=$?
check "持ち時間が範囲の外（天井ちょうどを含む）・読めない形、成果の種類の誤りは終了コード2" '[[ "$r1$r2$r3$r4$r5$r6" == 222222 ]] && grep -q "持ち時間が正しくありません" <<<"$(start developer 314 --timebox 4h 2>&1)"'
check "stream.jsonl はほかの利用者から読めない（umask 077）。終わったら最後の result の行を out.json に書き出す" '[[ "$(stat -c %a "$st/$ID11/stream.jsonl")" == 600 ]] && [[ $(wc -l <"$st/$ID11/out.json") == 1 ]] && jq -e ".type == \"result\" and .total_cost_usd == 2.5" "$st/$ID11/out.json" >/dev/null && grep -q "\"subtype\":\"init\"" "$st/$ID11/stream.jsonl"'
check "担当の claude を stream-json で起動する" 'grep -qx "arg=stream-json" "$F/agent-$(agent_n "$ID11").txt" && grep -qx "arg=--verbose" "$F/agent-$(agent_n "$ID11").txt"'
reset_fake; touch "$F/agent.noresult"; echo 1 >"$F/agent.rc"
ID11h="$(start developer 315)"; wait_done "$ID11h"
OUT="$("$A" show "$ID11h")"
check "result の行がない（途中で止められた）ときは out.json が空で、今までどおり失敗と最終報告なしを出す" '[[ ! -s "$st/$ID11h/out.json" ]] && grep -q "#315  失敗" <<<"$OUT" && grep -q "（最終報告がありません）" <<<"$OUT"'
reset_fake; touch "$F/agent.noresult"; echo 124 >"$F/agent.rc"
ID11i="$(start developer 316)"; wait_done "$ID11i"
check "result の行がなく終了コード124なら時間切れ" 'a_grep list -- "$ID11i  developer  #316  時間切れ"'
reset_fake
"$A" ack "$ID11" "$ID11b" "$ID11c" "$ID11d" "$ID11e" "$ID11f" "$ID11g" "$ID11h" "$ID11i"

echo "== 12. 時間の上限で区切り、猶予の後に止める（_limit-timer。#311） =="
# 試験では秒の単位にする：持ち時間1秒＋余裕の下限2秒で上限3秒、猶予3秒
fast=(env ZERO_AGENT_TIMEBOX_MIN_SEC=1 ZERO_AGENT_LIMIT_MARGIN_MIN_SEC=2 ZERO_AGENT_LIMIT_GRACE_SEC=3 ZERO_LIMIT_POLL_SEC=1 ZERO_WRAPUP_POLL_SEC=1)
fstart() { (cd "$R" && "${fast[@]}" "$A" start "$@" <<<"$prompt"); }
reset_fake; echo 30 >"$F/agent.sleep"
ID12="$(fstart developer 320 --timebox 1s)"
sleep 1; sed -i 's/^limit_sec=.*/limit_sec=99999/' "$st/$ID12/meta"   # 担当が meta を書き換えた、のまね
t0=$(date +%s); wait_done "$ID12"; sleep 1; t1=$(date +%s)
OUT="$("$A" list --all; "$A" show "$ID12")"
check "上限に着くと「区切って終える」を送り（by=limit、messages.log に wrapup-limit）、猶予の後も動いていれば止める" 'grep -q " queued .*-wrapup-limit.txt wrapup-limit$" "$st/$ID12/messages.log" && grep -qx "by=limit" "$st/$ID12/wrapup" && grep -q "$ID12  developer  #320  止めた（上限の猶予切れ）" <<<"$OUT" && grep -q "時間の上限の猶予を過ぎても動いていたため止めた" <<<"$OUT"'
check "meta の limit_sec を書き換えても、区切りと止める時刻は変わらない（${t1}-${t0}秒）" '(( t1 - t0 <= 10 ))'
inb=("$st/$ID12"/inbox/*-wrapup-limit.txt "$st/$ID12"/delivered/*-wrapup-limit.txt)
check "上限の区切りの連絡は合言葉つきで、最終報告に「区切った（時間の上限）」と書かせる" 'f=$(ls "$st/$ID12"/inbox/*-wrapup-limit.txt 2>/dev/null | head -n 1) && head -n 1 "$f" | grep -q "^【PMからの連絡 [A-Za-z0-9]*：区切って終える】（時間の上限に着いたため" && grep -q "「結果：区切った（時間の上限）」" "$f"'
reset_fake; echo 100 >"$F/agent.hookloop"; touch "$F/agent.obey"
ID12b="$(fstart developer 321 --timebox 1s)"
wait_done "$ID12b"
check "上限の区切りを受け取って終えた担当は「区切った（上限）」と出す（2回目の止まりに数える）" 'a_grep list -- "$ID12b  developer  #321  区切った（上限）" && [[ ! -e "$st/$ID12b/stopped" ]]'
reset_fake; echo 30 >"$F/agent.sleep"
ID12c="$(fstart developer 322 --timebox 1s)"
OUT="$(ZERO_WRAPUP_POLL_SEC=1 "$A" wrapup "$ID12c" 1h 2>&1)"
check "上限の近くでPMが長い猶予の wrapup を頼むと、期限を「上限＋猶予」に丸め、出力と担当への知らせに書く" 'grep -q "丸めました" <<<"$OUT" && grep -q "丸めました" "$st/$ID12c"/inbox/*-wrapup.txt && (( $(sed -n "s/^deadline=//p" "$st/$ID12c/wrapup") <= $(sed -n "s/^started=//p" "$st/$ID12c/meta") + 6 ))'
wait_done "$ID12c"
check "PMが区切りを頼み済みなら、上限で送り直さず、上限＋猶予で止める" '! grep -q "wrapup-limit" "$st/$ID12c/messages.log" && [[ -e "$st/$ID12c/stopped" ]]'
reset_fake; echo 30 >"$F/agent.sleep"
ID12d="$(fstart developer 323 --timebox 1s)"
printf 'requested=1\ndeadline=%s\ngrace=1\n' "$(( $(date +%s) + 9999 ))" >"$st/$ID12d/wrapup"   # 担当が置いた偽の区切りの記録
t0=$(date +%s); wait_done "$ID12d"; t1=$(date +%s)
check "wrapup のファイルの期限が「上限＋猶予」より後でも、上限＋猶予で止める（${t1}-${t0}秒）" '[[ "$(cat "$st/$ID12d/stopped_reason")" == limit-timeout ]] && (( t1 - t0 <= 10 ))'
"$A" ack "$ID12" "$ID12b" "$ID12c" "$ID12d"

echo "== 13. 動いている担当の様子（list・show）、成果の時刻、使用量、要約の無害化（#311） =="
# 偽の動いている担当：コマンド行が「agents.sh _run <ID>」の形で眠るだけのプロセスと、台本どおりの stream.jsonl
# （子の timeout は、stop が止める相手。_run と同じ形）
mkdir -p "$T/x"; printf '#!/usr/bin/env bash\ntimeout 600 sleep 600\n' >"$T/x/agents.sh"; chmod +x "$T/x/agents.sh"
iso() { date -u -d "@$1" '+%Y-%m-%dT%H:%M:%S.123Z'; }
use() { # use <時刻> <メッセージID> <tool_use の id> <道具> <input の JSON>
  printf '{"type":"assistant","timestamp":"%s","message":{"id":"%s","usage":{"input_tokens":100,"cache_read_input_tokens":1000,"cache_creation_input_tokens":10,"output_tokens":50},"content":[{"type":"tool_use","id":"%s","name":"%s","input":%s}]}}\n' "$(iso "$1")" "$2" "$3" "$4" "$5"
}
res() { # res <時刻（空なら timestamp なし）> <tool_use の id> <is_error> <出力>
  if [[ -n "$1" ]]; then
    printf '{"type":"user","timestamp":"%s","message":{"content":[{"type":"tool_result","tool_use_id":"%s","is_error":%s,"content":"%s"}]}}\n' "$(iso "$1")" "$2" "$3" "$4"
  else
    printf '{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"%s","is_error":%s,"content":"%s"}]}}\n' "$2" "$3" "$4"
  fi
}
fake_agent() { # fake_agent <ID> <開始（今からの秒数）> <deliver> [timebox_sec]：動いている偽の担当を作る
  local d="$st/$1"
  mkdir -p "$d"
  printf 'role=developer\nticket=%s\nworktree=%s/w\nstarted=%s\nnonce=abcDEF1234\ntimebox_sec=%s\ndeliver=%s\nlimit_sec=%s\n' \
    "${1##*-}" "$T" "$(( $(date +%s) + $2 ))" "${4:-7200}" "$3" "$(( ${4:-7200} * 3 / 2 ))" >"$d/meta"
  setsid bash "$T/x/agents.sh" _run "$1" </dev/null >/dev/null 2>&1 &
  echo "$!" >"$d/pid"
}
now=$(date +%s)
A13="20261205T010000Z-developer-330"
fake_agent "$A13" -6000 pr 5400
{
  use $(( now - 3000 )) msg_1 toolu_01 Bash '{"command":"git status"}'
  use $(( now - 3000 )) msg_1 toolu_01 Bash '{"command":"git status"}'   # 同じメッセージが繰り返し出る（使用量は1回だけ数える）
  res $(( now - 2990 )) toolu_01 false "On branch dev/330"
  use $(( now - 2400 )) msg_2 toolu_02 Bash '{"command":"gh pr create --title x --body y"}'
  res $(( now - 2390 )) toolu_02 false "https://github.com/example/zero/pull/9"
  use $(( now - 1800 )) msg_3 toolu_03 Bash '{"command":"gh pr create --title x --body y"}'
  res $(( now - 1790 )) toolu_03 true "pull request create failed: already exists"
  use $(( now - 600 )) msg_4 toolu_04 Read "{\"file_path\":\"$T/w/src/Modules/Zero.Modules.Patients/Patient.cs\"}"
  res $(( now - 590 )) toolu_04 false "class Patient"
  use $(( now - 120 )) msg_5 toolu_05 Bash '{"command":"dotnet test --filter Category=Unit\nsecond line"}'
} >"$st/$A13/stream.jsonl"
touch -d "@$(( now - 120 ))" "$st/$A13/stream.jsonl"
(
  # shellcheck source=scripts/host/agent-status.sh
  zero_agents_dir="$st"; . "$R/scripts/host/agent-status.sh"
  echo "out=$(agent_last_output "$A13")"
  echo "la=$(agent_last_activity "$A13")"
  echo "usage=$(agent_usage "$A13" | tr '\t' ' ')"
  sed -i 's/^deliver=.*/deliver=comment/' "$st/$A13/meta"; echo "comment=$(agent_last_output "$A13")"
  sed -i 's/^deliver=.*/deliver=none/' "$st/$A13/meta"; echo "none=$(agent_last_output "$A13")"
  sed -i 's/^deliver=.*/deliver=pr/' "$st/$A13/meta"
) >"$F/a13.txt" 2>&1
OUT="$(cat "$F/a13.txt")"
check "成果（pr）の時刻は、呼び出しと別の行の結果の timestamp。後から is_error で終わった gh pr create は数えない" 'grep -qx "out=$(( now - 2390 ))" <<<"$OUT"'
check "成果の種類に合わないコマンド（comment に gh pr create）と none は成果にしない" 'grep -qx "comment=" <<<"$OUT" && grep -qx "none=" <<<"$OUT"'
check "最後に動いた時刻は stream.jsonl の更新時刻" 'grep -qx "la=$(( now - 120 ))" <<<"$OUT"'
check "使用量は message.id ごとに1回だけ数える（入力 1110×5、出力 50×5）" 'grep -qx "usage=5550 250" <<<"$OUT"'
OUT="$("$A" list)"
check "list に、経過／持ち時間（上限）、持ち時間の超過、最後の動き・最後のプッシュ・成果・使用量を出す" 'grep -q "$A13  developer  #330  実行中（持ち時間を超過（+10分））  開始 .*  100分／持ち時間90分（上限135分）" <<<"$OUT" && grep -q "^    最後の動き [0-9:]*（2分前）  最後のプッシュ なし  成果（pr）[0-9:]*  使用量 入力5k・出力250 トークン$" <<<"$OUT"'
check "list に直近の3手を出す（新しい順。結果の来ていない道具は「実行中」。コマンドは1行目だけ。パスは作業コピーから）" 'grep -q "^    直近：Bash 実行中 [0-9:]*〜「dotnet test --filter Category=Unit」／Read [0-9:]*「src/Modules/Zero.Modules.Patients/Patient.cs」／Bash [0-9:]*「gh pr create --title x --body y」$" <<<"$OUT"'
OUT="$("$A" show "$A13")"
check "show は動いている担当にも直近の動き（10手まで、1手1行）を出す" 'grep -q "^    直近の動き（新しい順）：" <<<"$OUT" && [[ $(grep -c "^      " <<<"$OUT") == 5 ]] && grep -q "^      Bash [0-9:]*「git status」$" <<<"$OUT"'
# 結果の行に timestamp がない成果：初めて見た時刻で代え、次に読んでも変わらない
A13b="20261205T010000Z-devops-331"
fake_agent "$A13b" -600 comment 1800
{
  use $(( now - 500 )) msg_1 toolu_11 Bash '{"command":"gh pr comment 9 --body ok"}'
  res "" toolu_11 false "https://github.com/example/zero/pull/9#issuecomment-1"
  use $(( now - 400 )) msg_2 toolu_12 Bash '{"command":"gh issue comment 9 --body later"}'
} >"$st/$A13b/stream.jsonl"
o1="$(zero_agents_dir="$st" bash -c '. "$1"; agent_last_output "$2"' _ "$R/scripts/host/agent-status.sh" "$A13b")"
sleep 1.1
o2="$(zero_agents_dir="$st" bash -c '. "$1"; agent_last_output "$2"' _ "$R/scripts/host/agent-status.sh" "$A13b")"
check "結果の行に timestamp のない成果は、初めて見た時刻で代え、次に読んでも変わらない。結果のない呼び出しは成果にしない" '[[ -n "$o1" && "$o1" == "$o2" ]] && (( o1 >= now ))'
# push：成功した git push の結果
A13c="20261205T010000Z-developer-332"
fake_agent "$A13c" -600 push 3600
{
  use $(( now - 300 )) msg_1 toolu_21 Bash '{"command":"git push origin dev/332"}'
  res $(( now - 290 )) toolu_21 false "To github.com:example/zero.git"
} >"$st/$A13c/stream.jsonl"
o1="$(zero_agents_dir="$st" bash -c '. "$1"; agent_last_output "$2"' _ "$R/scripts/host/agent-status.sh" "$A13c")"
check "成果（push）は成功した git push の結果の時刻" '[[ "$o1" == $(( now - 290 )) ]]'
# 要約の無害化
A13d="20261205T010000Z-developer-333"
fake_agent "$A13d" -60 none 3600
long="$(printf 'echo %s ' word{1..14})"
{
  use $(( now - 50 )) msg_1 toolu_31 Bash "$(jq -cn --arg c "$(printf 'ls‮​x y\tz')" '{command: $c}')"
  use $(( now - 40 )) msg_2 toolu_32 Bash "$(jq -cn --arg c "${long}GH_TOKEN=github_pat_11ABCDEFGHIJKLMNOPQRSTUV" '{command: $c}')"
  use $(( now - 30 )) msg_3 toolu_33 Bash '{"command":"curl -H \"Authorization: Bearer abc123\" https://user:pass@example.invalid/x"}'
} >"$st/$A13d/stream.jsonl"
OUT="$("$A" show "$A13d")"
check "直近の手の要約から制御文字（タブ、U+202E・U+200B、U+2028）を除き、80文字で切り、切り口をまたぐ秘密情報も伏せる" 'grep -q "Bash 実行中 [0-9:]*〜「lsxyz」" <<<"$OUT" && ! grep -q "github_pat\|ABCDEFGHIJ" <<<"$OUT" && ! grep -q "abc123\|user:pass" <<<"$OUT" && grep -q "「curl -H \"Authorization: \*\*\* \*\*\*\" https://\*\*\*@example.invalid/x」" <<<"$OUT"'
sanit() { zero_agents_dir="$st" bash -c '. "$1"; agent_sanitize "$2"' _ "$R/scripts/host/agent-status.sh" "$1"; }
ok=1
for v in "ghs_$(printf 'a%.0s' {1..36})" "github_pat_11$(printf 'B%.0s' {1..30})" "sk-ant-api03-$(printf 'c%.0s' {1..30})" "GH_TOKEN=shortval" "PASSWORD=hunter2" "Host=db;Password=s3cret;User=x" "token zzz999" "Authorization: Basic dXNlcjpw"; do
  o="$(sanit "x $v y")"
  if [[ "$o" != *'***'* ]] || grep -q "hunter2\|s3cret\|shortval\|zzz999\|dXNlcjpw\|aaaaaaaaaa\|BBBBBBBBBB\|cccccccccc" <<<"$o"; then ok=0; echo "      | 伏せていない：$o"; fi
done
for v in "dotnet test --filter Category=Unit" "cat src/Modules/Zero.Modules.Patients/Domain/Patient.cs" "git push origin infra/311-agent-supervision"; do
  o="$(sanit "$v")"; [[ "$o" == "$v" ]] || { ok=0; echo "      | 伏せすぎ：$o"; }
done
check "伏せ字は形で効く（ghs_・github_pat_・sk-ant-、名前に TOKEN・PASSWORD を含む値、接続文字列、token・Basic の後ろ）。ふつうのコマンドは伏せない" '(( ok ))'
"$A" stop "$A13d" >/dev/null 2>&1

echo "== 14. 続けさせる（keep。#311） =="
OUT="$("$A" keep "$A13" "全件の試験を実行中、持ち時間の6割" 2>&1)"; RC=$?
check "keep は messages.log に1行を足すだけで、担当には何も送らない" '[[ $RC == 0 ]] && grep -q "^[0-9]* keep 全件の試験を実行中、持ち時間の6割$" "$st/$A13/messages.log" && [[ -z "$(ls "$st/$A13/inbox" 2>/dev/null)" ]]'
check "show に続けさせる記録を出す" 'a_grep show "$A13" -- "^続けさせる .*  全件の試験を実行中"'
OUT="$("$A" keep "$A13" 2>&1)"; r1=$?
OUT="$(ZERO_AGENTS_MANUAL= "$A" keep "$A13" x 2>&1)"; r2=$?
OUT="$("$A" keep "$ID1" x 2>&1)"; r3=$?
check "理由がない・印がない・動いていない担当の keep は断る" '[[ "$r1$r2$r3" == 247 ]]'
"$A" stop "$A13" >/dev/null 2>&1
check "PMの stop も messages.log に記録する（見張りが「PMが手を打った」と読む）" 'grep -q "^[0-9]* stopped pm$" "$st/$A13/messages.log"'

echo "== 15. この変更の前に起動した担当の記録（stream.jsonl も持ち時間もない） =="
A15="20261205T000000Z-developer-340"
mkdir -p "$st/$A15"
printf 'role=developer\nticket=340\nworktree=%s/none\nstarted=%s\nnonce=abcDEF1234\nlimit_sec=14400\n' "$T" "$(( $(date +%s) - 600 ))" >"$st/$A15/meta"
setsid bash "$T/x/agents.sh" _run "$A15" </dev/null >/dev/null 2>&1 & echo "$!" >"$st/$A15/pid"
OUT="$("$A" list; "$A" show "$A15")"
check "list・show は今のとおりの1行に、様子が読めないことを添える（持ち時間・上限の表示はない）" 'grep -q "$A15  developer  #340  実行中  開始 .*  10分  \$-$" <<<"$OUT" && grep -q "様子は読めません" <<<"$OUT"'
kill "$(cat "$st/$A15/pid")" 2>/dev/null

echo "== 16. 連続運転の本体が区切らせる・止める（--by。#320） =="
reset_fake; echo 6 >"$F/agent.sleep"
ID16="$(start developer 360)"
OUT="$("$A" wrapup "$ID16" 2s --by usage 2>&1)"; r1=$?
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" wrapup "$ID16" 2s --by other 2>&1)"; r2=$?
OUT="$("$A" stop "$ID16" --by usage 2>&1)"; r3=$?
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" stop "$ID16" --by stop 2>&1)"; r4=$?
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" tell "$ID16" <<<"連絡" 2>&1)"; r5=$?
OUT="$(cd "$R" && ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" start developer 361 <<<"$prompt" 2>&1)"; r6=$?
check "--by は連続運転の印（ZERO_AGENTS_LOOP=1）がないと断り、理由の誤りも断る。連続運転の印では tell・start はできない" '[[ "$r1$r2$r3$r4$r5$r6" == 424244 ]] && [[ ! -f "$st/$ID16/wrapup" && ! -e "$st/$ID16/stopped" ]]'
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 ZERO_WRAPUP_POLL_SEC=1 "$A" wrapup "$ID16" 2s --by usage 2>&1)"; RC=$?
f16="$(ls "$st/$ID16"/inbox/*-wrapup-usage.txt 2>/dev/null | head -n 1)"
check "連続運転の印で、使用量の区切りを送る（by=usage、messages.log の種類 wrapup-usage、理由を見出しと最終報告に書かせる）" '[[ $RC == 0 && -n "$f16" ]] && grep -qx "by=usage" "$st/$ID16/wrapup" && grep -q " queued .*-wrapup-usage.txt wrapup-usage$" "$st/$ID16/messages.log" && head -n 1 "$f16" | grep -q "^【PMからの連絡 [A-Za-z0-9]*：区切って終える】（使用量の上限のため、" && grep -q "「結果：区切った（使用量の上限）」" "$f16"'
wait_done "$ID16"; OUT="$("$A" list)"
check "使用量の区切りの猶予を過ぎて止めた担当は「止めた（使用量）」と出し、2回目の止まりに数えない" 'grep -q "$ID16  developer  #360  止めた（使用量）" <<<"$OUT" && ! bash -c ". \"\$1\"; agent_counts_as_stall \"止めた（使用量）\"" _ "$R/scripts/host/agent-status.sh"'
"$A" ack "$ID16"
reset_fake; echo 100 >"$F/agent.hookloop"; touch "$F/agent.obey"
ID16b="$(start developer 362)"
agent_n "$ID16b" >/dev/null
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" wrapup "$ID16b" 30s --by stop 2>&1)"; RC=$?
check "運転の停止の区切りを受け取って終えた担当は「区切った（運転の停止）」と出し、2回目の止まりに数えない" '[[ $RC == 0 ]] && wait_done "$ID16b" && a_grep list -- "$ID16b  developer  #362  区切った（運転の停止）" && ! bash -c ". \"\$1\"; agent_counts_as_stall \"区切った（運転の停止）\"" _ "$R/scripts/host/agent-status.sh"'
"$A" ack "$ID16b"
reset_fake; echo 6 >"$F/agent.sleep"
ID16c="$(start developer 363)"
ID16d="$(start developer 364)"
agent_n "$ID16c" >/dev/null; agent_n "$ID16d" >/dev/null
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" stop "$ID16c" --by usage 2>&1)"; r1=$?
OUT="$(ZERO_AGENTS_MANUAL= ZERO_AGENTS_LOOP=1 "$A" stop "$ID16d" --by audit 2>&1)"; r2=$?
wait_done "$ID16c"; wait_done "$ID16d"; OUT="$("$A" list)"
check "連続運転の stop は止めた理由を残し（止めた（使用量）・止めた（緊急停止））、messages.log には「stopped usage|audit」と書く（PMの手当てに数えない）" '[[ "$r1$r2" == 00 ]] && grep -q "$ID16c  developer  #363  止めた（使用量）" <<<"$OUT" && grep -q "$ID16d  developer  #364  止めた（緊急停止）" <<<"$OUT" && grep -q "^[0-9]* stopped usage$" "$st/$ID16c/messages.log" && grep -q "^[0-9]* stopped audit$" "$st/$ID16d/messages.log" && ! grep -q "stopped pm" "$st/$ID16c/messages.log"'
check "連続運転が止めた担当は2回目の止まりに数えない（PMの区切りの猶予切れ・ただの止めたは今のまま数える）" '! bash -c ". \"\$1\"; agent_counts_as_stall \"止めた（緊急停止）\"" _ "$R/scripts/host/agent-status.sh" && bash -c ". \"\$1\"; agent_counts_as_stall \"止めた（区切りの猶予切れ）\" && agent_counts_as_stall 止めた" _ "$R/scripts/host/agent-status.sh"'
"$A" ack "$ID16c" "$ID16d"

echo "== 17. 要約の無害化の申し送り（#339 のセキュリティレビューの推奨1・2） =="
ok=1
# 利用者:パスワード の組は変数に分けて組み立てる（curl -u と一続きに書くと、gitleaks の規則 curl-auth-user に当たる。#343）
cred="admin:s3""cret"
for v in "curl -u $cred https://example.invalid" "mysql --password hunter2 -h db" "curl -H 'Cookie: session=zzz999'" "psql --db-password=shortval"; do
  o="$(sanit "x $v y")"
  if [[ "$o" != *'***'* ]] || grep -q "hunter2\|s3cret\|shortval\|zzz999" <<<"$o"; then ok=0; echo "      | 伏せていない：$o"; fi
done
for v in "git push -u origin infra/320-usage-stages" "mkdir -p src/x" "dotnet test --filter Category=Unit"; do
  o="$(sanit "$v")"; [[ "$o" == "$v" ]] || { ok=0; echo "      | 伏せすぎ：$o"; }
done
check "「-u 利用者:パスワード」「--password 値」「Cookie:」の値も伏せ、ふつうのコマンド（git push -u、mkdir -p）は伏せない" '(( ok ))'
# #339 のレビューで失敗を確かめた形（token を2万回、空白なしで並べた10万文字の行）
long="$(printf 'token%.0s' {1..20000})"
o="$(sanit "$long")"; rc_long=$?
o2="$(sanit "x $(printf 'token %.0s' {1..20000})")"
check "とても長い文（10万文字）でも無害化が失敗せず、切ったことを示す要約を出す（伏せる形は今のとおり効く）" '[[ $rc_long == 0 && "$o" == "…" && "$o2" == "x token *** token ***"* ]] && (( ${#o2} <= 80 ))'
A17="20261206T000000Z-developer-370"
mkdir -p "$st/$A17"
printf 'role=developer\nticket=370\nworktree=%s/none\nstarted=%s\ntimebox_sec=3600\ndeliver=pr\nlimit_sec=5400\nnonce=abcDEF1234\n' "$T" "$(( $(date +%s) - 60 ))" >"$st/$A17/meta"
{
  printf '{"type":"assistant","message":{"id":"m1","content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"echo first"}}]}}\n'
  jq -cn --arg c "$long" '{type:"assistant",message:{id:"m2",content:[{type:"tool_use",id:"t2",name:"Bash",input:{command:$c}}]}}'
  printf '{"type":"assistant","message":{"id":"m3","content":[{"type":"tool_use","id":"t3","name":"Bash","input":{"command":"ls third"}}]}}\n'
} >"$st/$A17/stream.jsonl"
OUT="$(zero_agents_dir="$st" bash -c '. "$1"; agent_recent_tools "$2" 3' _ "$R/scripts/host/agent-status.sh" "$A17")"
check "とても長い道具の呼び出しがあっても、その後の手が直近の動きから消えない" '[[ $(wc -l <<<"$OUT") == 3 ]] && tail -n 1 <<<"$OUT" | grep -q "ls third"'
rm -rf "$st/$A17"

echo "== 18. テスト担当が GitHub にあるPRの版のまま終えるときは、verify を流し直さない（#621） =="
# 偽の origin と、PRのブランチを取り出した作業コピー（$Q）。PRのコミットは、テスト担当の起動の1時間前に開発担当が作ってプッシュした
Q="$T/qa-repo"; QT="$T/tmp-qa"; mkdir -p "$QT"
G init -q --bare -b main "$T/qa-origin.git"
G clone -q "$T/qa-origin.git" "$Q" 2>/dev/null
mkdir -p "$Q/scripts"
printf '#!/usr/bin/env bash\necho start >>"%s/verify-qa.log"\nexit "$(cat "%s/verify-qa.rc" 2>/dev/null || echo 0)"\n' "$F" "$F" >"$Q/scripts/verify.sh"
chmod +x "$Q/scripts/verify.sh"
echo base >"$Q/a.txt"
G -C "$Q" add -A && G -C "$Q" commit -qm base && G -C "$Q" push -q origin HEAD:main
G -C "$Q" checkout -q -b dev/621-x
echo pr >>"$Q/a.txt"
old="$(( $(date +%s) - 3600 )) +0000"
GIT_AUTHOR_DATE="$old" GIT_COMMITTER_DATE="$old" G -C "$Q" commit -qam "開発担当のコミット"
G -C "$Q" push -q origin dev/621-x
QA_ID="$(date -u +%Y%m%dT%H%M%SZ)-qa-621"
qv() { # qv <ZERO_AGENT_ID> [役割]：Stop フックを1回呼び、終了コードを rc、verify を流した回数を nv に入れる。役割を渡せば
  # settings.json の agent-role.sh stop から、渡さなければ役割の定義の require-verify.sh を直接呼ぶ。前に通った状態の記録は
  # 消しておく（同じ状態の2回目は流し直さないので、消さないと条件ごとの判断を見られない）。通った記録は、作業コピーの
  # git のフォルダにある（#685）
  rm -f "$QT"/zero-verify-* "$(G -C "$Q" rev-parse --absolute-git-dir)/zero-verify.passed"; : >"$F/verify-qa.log"
  if [[ -n "${2:-}" ]]; then
    echo "{\"cwd\":\"$Q\"}" | TMPDIR="$QT" ZERO_AGENT_ID="$1" ZERO_AGENT_ROLE="$2" "$hk/agent-role.sh" stop 2>/dev/null; rc=$?
  else
    echo "{\"cwd\":\"$Q\"}" | TMPDIR="$QT" ZERO_AGENT_ID="$1" "$hk/require-verify.sh" 2>/dev/null; rc=$?
  fi
  nv=$(grep -c start "$F/verify-qa.log")
}
qv "$QA_ID" qa; o1="$rc/$nv"
qv "$QA_ID"; o2="$rc/$nv"
check "テスト担当が、プッシュ済みのPRの版（自分の起動より前のコミット）を変えずに終えるときは、verify を流さずに終わりを認める（agent-role.sh・require-verify.sh とも）" '[[ "$o1 $o2" == "0/0 0/0" ]]'
qv "${QA_ID/-qa-/-developer-}" developer; o1="$rc/$nv"
qv ""; o2="$rc/$nv"
qv "../$QA_ID"; o3="$rc/$nv"
check "開発担当、担当のIDのないセッション（Agent ツールの担当・端末のセッション）、形の違うIDは、同じ状態でも今までどおり流す" '[[ "$o1 $o2 $o3" == "0/1 0/1 0/1" ]]'
echo x >"$Q/untracked.txt"; qv "$QA_ID" qa; o1="$rc/$nv"; rm -f "$Q/untracked.txt"
echo y >>"$Q/a.txt"; qv "$QA_ID" qa; o2="$rc/$nv"; G -C "$Q" checkout -q -- a.txt
G -C "$Q" checkout -q --detach; qv "$QA_ID" qa; o3="$rc/$nv"; G -C "$Q" checkout -q dev/621-x
check "テスト担当でも、追跡していないファイル・未コミットの変更があるとき、ブランチにいないときは流す" '[[ "$o1 $o2 $o3" == "0/1 0/1 0/1" ]]'
echo z >>"$Q/a.txt"
GIT_AUTHOR_DATE="$old" GIT_COMMITTER_DATE="$old" G -C "$Q" commit -qam "プッシュしていないコミット"
qv "$QA_ID" qa; o1="$rc/$nv"
G -C "$Q" reset -q --hard HEAD~1
check "テスト担当でも、プッシュしていないコミットがあり HEAD が origin/<ブランチ> と違えば流す" '[[ "$o1" == 0/1 ]]'
echo w >>"$Q/a.txt"; G -C "$Q" commit -qam "テスト担当の試験の直し"; G -C "$Q" push -q origin dev/621-x
echo 1 >"$F/verify-qa.rc"
qv "$QA_ID" qa; o1="$rc/$nv"
qv "$QA_ID"; o2="$rc/$nv"
rm -f "$F/verify-qa.rc"
check "テスト担当が自分のコミット（試験の直し）を足してプッシュした後は、HEAD が origin/<ブランチ> と同じでも流し、通らなければ止める" '[[ "$o1 $o2" == "2/1 2/1" && $(G -C "$Q" rev-parse HEAD) == $(G -C "$Q" rev-parse origin/dev/621-x) ]]'

echo "== 19. PMの周の使用量の確かめは、その周の実行先で測る。起こした理由を wake で読む（#798） =="
# 偽の実行先：本物の claude-transport.py を通し、ssh だけを偽物にする。偽の ssh は宛先の別名を記録し、受け側
# （receive-launch）をこの場で動かす。受け側は設定の claude（偽物。$RT/probe.out を返す）を空のフォルダで起動する
RT="$T/rt"; mkdir -p "$RT/bin"
echo dummy >"$RT/token"
cat >"$RT/claude" <<EOF
#!/usr/bin/env bash
echo "\$*" >>"$RT/claude.log"
cat "$RT/probe.out"
EOF
printf '{"roots":["%s"],"claude":"%s","token":"%s"}\n' "$R" "$RT/claude" "$RT/token" >"$RT/runtime.json"
cat >"$RT/bin/ssh" <<EOF
#!/usr/bin/env bash
echo "\${!#}" >>"$RT/ssh.log"
exec python3 "$R/scripts/host/claude-transport.py" receive-launch "$RT/runtime.json"
EOF
chmod +x "$RT/claude" "$RT/bin/ssh"
rt_probe() { probe "$1"; cp "$F/probe.out" "$RT/probe.out"; }
cfg="$HOME/.config/zero"; cur="$HOME/.local/state/zero/claude-runtime-current"
mkdir -p "$cfg" "${cur%/*}"
printf 'rta\nrtb\n' >"$cfg/claude-runtimes"
# uc [環境変数…]：PMのシェルと同じく、実行先を渡さずに usage-check.sh を引数なしで動かす（RC・OUT・宛先 DEST）
uc() {
  rm -f "$RT/ssh.log" "$F/calls.log"
  OUT="$(cd "$R" && env -u ZERO_CLAUDE_RUNTIME PATH="$RT/bin:$PATH" "$@" scripts/usage-check.sh 2>&1)"; RC=$?
  DEST="$(cat "$RT/ssh.log" 2>/dev/null)"
}
rt_probe 0.2; echo rtb >"$cur"
uc ZERO_PM_CYCLE=1
check "19-1 PMの周（ZERO_PM_CYCLE=1）で実行先を渡さずに動かすと、その周の実行先（claude-runtime-current）で測って「続行」を返す" '[[ $RC == 0 && "$DEST" == rtb ]] && grep -q "判定：続行" <<<"$OUT" && [[ ! -e "$F/calls.log" ]]'
rt_probe 0.97
uc ZERO_PM_CYCLE=1
check "19-2 その周の実行先が上限なら「区切る」を返す" '[[ $RC == 3 && "$DEST" == rtb ]] && grep -q "判定：区切る" <<<"$OUT"'
rt_probe 0.2
uc ZERO_PM_CYCLE=1 ZERO_CLAUDE_RUNTIME=rta
check "19-3 実行先を渡したときは、渡した実行先で測る" '[[ $RC == 0 && "$DEST" == rta ]]'
rm -f "$cur"; uc ZERO_PM_CYCLE=1; o1="$RC/$DEST"
echo evil >"$cur"; uc ZERO_PM_CYCLE=1; o2="$RC/$DEST"
check "19-4 その周の実行先が決まっていない・設定にない名前なら、問い合わせずに「測れない」を返す" '[[ "$o1 $o2" == "4/ 4/" ]] && grep -q "PMの周の実行先が決まっていない" <<<"$OUT"'
AID=20261215T010000Z-dev-lead-798
mkdir -p "$st/$AID"; printf 'role=dev-lead\nruntime=rta\n' >"$st/$AID/meta"; echo rtb >"$cur"
uc ZERO_AGENT_ID="$AID"
check "19-5a 担当のセッション（ZERO_AGENT_ID）で実行先を渡さずに動かすと、その担当の実行先（meta の runtime=）で測る（PMの周の実行先ではない）" '[[ $RC == 0 && "$DEST" == rta ]]'
printf 'role=dev-lead\nruntime=\n' >"$st/$AID/meta"; uc ZERO_AGENT_ID="$AID" ZERO_PM_CYCLE=1; o1="$RC/$DEST"
printf 'role=dev-lead\nruntime=evil\n' >"$st/$AID/meta"; uc ZERO_AGENT_ID="$AID"; o2="$RC/$DEST"
uc ZERO_AGENT_ID="../$AID"; o3="$RC/$DEST"
check "19-5b 担当の実行先が分からない（runtime= が空・設定にない名前・形の違うID）なら、PMの周の実行先で代えずに「測れない」" '[[ "$o1 $o2 $o3" == "4/ 4/ 4/" ]] && grep -q "担当に割り当てた実行先が分からない" <<<"$OUT"'
rm -rf "${st:?}/$AID"
echo rtb >"$cur"; uc
check "19-5 PMの周でなければ、実行先を渡さないと今までどおり「測れない」（状態ファイルを読まない）" '[[ $RC == 4 && -z "$DEST" ]]'
rm -f "$cfg/claude-runtimes"
uc ZERO_PM_CYCLE=1; o1="$RC"; c1="$(cat "$F/calls.log" 2>/dev/null)"
uc ZERO_PM_CYCLE=1 ZERO_CLAUDE_RUNTIME=rtb; o2="$RC"
check "19-6 実行先の設定のない単体の環境では、今までどおり手元の claude で測り、実行先を渡すと測らない" '[[ "$o1/$c1/$o2" == "0/probe/4" && -z "$DEST" ]]'
rm -f "$cur"

ws="$HOME/.local/state/zero/pm-wake.txt"; rm -f "$ws"
OUT="$(cd "$R" && ZERO_PM_CYCLE=1 "$A" wake 2>&1)"; RC=$?
check "19-7 起こした理由のファイルがなければ、終了コード7" '[[ $RC == 7 ]]'
printf '# 但し書き\n無言\t20261215T010000Z-developer-798\t\033[31m赤\033]0;題\007\r\n' >"$ws"
OUT="$(cd "$R" && ZERO_PM_CYCLE=1 "$A" wake /etc/passwd 2>&1)"; RC=$?
check "19-8 wake は決まった場所の起こした理由を、手がかりの但し書きをつけ、制御文字（タブ・改行のほか）を除いて出す。引数のパスは読まない" '[[ $RC == 0 ]] && grep -q "^# 以下は .*pm-wake.txt の写し" <<<"$OUT" && grep -qP "^無言\t20261215T010000Z-developer-798\t" <<<"$OUT" && ! grep -qP "[\x00-\x08\x0b-\x1f\x7f]" <<<"$OUT" && ! grep -q "root:" <<<"$OUT"'
rm -f "$ws"; ln -s /etc/passwd "$ws"
OUT="$(cd "$R" && ZERO_PM_CYCLE=1 "$A" wake 2>&1)"; RC=$?
check "19-9 起こした理由のファイルがシンボリックリンクなら読まない" '[[ $RC == 7 ]] && ! grep -q "root:" <<<"$OUT"'
rm -f "$ws"

echo "== 20. 担当が裏に残したプロセスを止める（#807） =="
# 本物では、担当の Bash とフックは SSH の先（作業 VM。agents.sh と同じ機械）で、環境に ZERO_AGENT_ID を持って動く。
# 偽の claude は agents.sh の子として同じ環境で動くので、ここから起こしたプロセスが「担当が作業 VM で動かしたもの」に当たる。
# 印（$M-…）は argv[0]（exec -a）か bash -c の $0 に入れ、pgrep -f で探す
reset_fake
alive() { pgrep -f -- "$M-$1" >/dev/null; }
wait_gone() { local i; for (( i = 0; i < 40; i++ )); do alive "$1" || return 0; sleep 0.25; done; return 1; }
wait_up() { local i; for (( i = 0; i < 40; i++ )); do alive "$1" && return 0; sleep 0.25; done; return 1; }
# 終わりのフックのまね：bash で <どこか>/.claude/hooks/require-verify.sh を動かす（中身は待つだけ。印は引数で渡す）
mkdir -p "$T/stub/.claude/hooks"
# 待つ子にも印（<引数>-sleep）を付け、出力を閉じる：最後の pkill で親のフックだけが止まると、子の sleep が残って
# 試験の出力の管を5分つかんだままになり、呼び出し側（パイプの先の grep や CI）が終わらなかったため
cat >"$T/stub/.claude/hooks/require-verify.sh" <<'EOF'
#!/usr/bin/env bash
bash -c 'exec -a "$1-sleep" sleep 300' _ "${1:-zt807}" </dev/null >/dev/null 2>&1 &
wait
EOF
export ZERO_AGENT_REAP_GRACE_SEC=2
# 担当 A（#8071）：すぐ終わる。裏に、(a) 新しいセッションで動く dotnet test のまね（環境に ID）、(b) 担当の印を外して
# 作業コピーの下のフォルダで動くもの、(c) SIGTERM を無視するもの（SIGKILL が要る）を残す
cat >"$F/spawn-8071.sh" <<EOF
setsid -f bash -c 'exec -a "$M-a-env" sleep 300'
mkdir -p sub && cd sub && setsid -f env -u ZERO_AGENT_ID bash -c 'exec -a "$M-a-cwd" sleep 300'
setsid -f env -u ZERO_AGENT_ID bash -c 'trap "" TERM; while :; do sleep 0.2; done' "$M-a-noterm"
EOF
echo 6 >"$F/sleep-8071"
# 担当 B（#8072）：長く動く。裏に1つ残し、終わりのフックのまねを動かす
cat >"$F/spawn-8072.sh" <<EOF
setsid -f bash -c 'exec -a "$M-b-env" sleep 300'
setsid -f bash "$T/stub/.claude/hooks/require-verify.sh" "$M-hook-b"
EOF
echo 60 >"$F/sleep-8072"
# 担当でないプロセス：PMの周・CIのまね（本体の作業コピーで、担当の印なし）と、担当でないフックのまね
# （disown：最後に止めたときに、シェルが「Killed」と出さないように）
(cd "$R" && exec -a "$M-pm" sleep 300) & disown
(cd "$T" && exec bash "$T/stub/.claude/hooks/require-verify.sh" "$M-hook-pm") & disown
IDB="$(start developer 8072)"
wait_up b-env && wait_up hook-b
OUT="$("$A" list)"; RC=$?
check "20-1 終わりのフックの最中の担当は、list の状態に「終わりの検査中 ○分」と出る" '[[ $RC == 0 ]] && grep -q "$IDB  developer  #8072  実行中（終わりの検査中 0分）" <<<"$OUT"'
IDA="$(start developer 8071)"
wait_up a-env && wait_up a-cwd && wait_up a-noterm
# A の ID に似ているが A のものではないプロセス：ID の後ろが違う（w-<ID>-1 の作業コピーにいて、ID=<ID>-1）、印の値を
# 別の変数の中に持つだけのもの
mkdir -p "$R/.claude/worktrees/w-$IDA-1"
(cd "$R/.claude/worktrees/w-$IDA-1" && ZERO_AGENT_ID="$IDA-1" exec -a "$M-near" sleep 300) & disown
(X="ZERO_AGENT_ID=$IDA" exec -a "$M-substr" sleep 300) & disown
wait_up near && wait_up substr
OUT="$("$A" list)"
check "20-2 終わりのフックの最中でない担当には「終わりの検査中」と出さない（担当でないフックのプロセスがあっても）" '! grep "$IDA" <<<"$OUT" | grep -q "終わりの検査中"'
wait_done "$IDA"
check "20-3 担当が終わったら、裏に残したプロセス（新しいセッションのもの・作業コピーの中のもの・SIGTERM を無視するもの）を止める" 'wait_gone a-env && wait_gone a-cwd && wait_gone a-noterm'
check "20-4 ほかの担当（動いている B と、その裏のプロセス）、PMの周・CIのまね、ID の似たもの・印を別の変数に持つものは止めない" 'a_grep list -- "$IDB  developer  #8072  実行中" && alive b-env && alive hook-b && alive hook-pm && alive pm && alive near && alive substr'
OUT="$("$A" show "$IDA")"
check "20-5 show に、終わった後に止めたプロセスの数と SIGKILL を出し、reaped.log に記録する" 'grep -q "終わった後に残っていたプロセスを止めた：[3-9]件（SIGKILL [1-9]" <<<"$OUT" && grep -q " KILL " "$st/$IDA/reaped.log"'
# 担当 C（#8073）：終わる前に、自分の作業コピー w-<ID> を本体の作業コピー（$R）を指すシンボリックリンクに置き換える
# （#813 セキュリティのレビュー）。実体のパスに直して比べると、止める範囲が $R の下全体（B・PMの周・CIのまね）に広がる
cat >"$F/spawn-8073.sh" <<EOF
w="\$PWD"; cd .. && mv "\$w" "\$w.x" && ln -s "$R" "\$w"
EOF
echo 0 >"$F/sleep-8073"
IDC="$(start developer 8073)"
wait_done "$IDC"
# 止める処理（SIGTERM の後、猶予2秒で SIGKILL）が _run の終わりの記録より前に済むので、待たずに見てよい
check "20-6 作業コピーをほかの場所（本体の作業コピー）へのシンボリックリンクに置き換えた担当が終わっても、ほかの担当・PMの周・CIのまねは止めない" '[[ -L "$R/.claude/worktrees/w-$IDC" ]] && a_grep list -- "$IDB  developer  #8072  実行中" && alive b-env && alive hook-b && alive hook-pm && alive pm'
rm -f "$R/.claude/worktrees/w-$IDC"; mv "$R/.claude/worktrees/w-$IDC.x" "$R/.claude/worktrees/w-$IDC"
"$A" stop "$IDB" >/dev/null
check "20-7 stop で止めた担当も、裏に残したプロセスと終わりのフックを止める（PMの周・CIのまねは残る）" 'wait_done "$IDB" && wait_gone b-env && wait_gone hook-b && alive hook-pm && alive pm && alive near'
"$A" ack "$IDA" "$IDB" "$IDC"
pkill -KILL -f -- "$M-" 2>/dev/null
rm -f "$F"/spawn-807*.sh "$F"/sleep-807*
unset ZERO_AGENT_REAP_GRACE_SEC

echo
echo "結果：成功 ${pass}、失敗 ${failn}"
(( failn == 0 ))
