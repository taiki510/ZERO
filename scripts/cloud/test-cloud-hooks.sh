#!/usr/bin/env bash
# クラウドの PM の周と担当のセッションで使うフックとスクリプトの試験（#677）。
#   - .claude/hooks/cloud-agent-budget.sh：担当（サブエージェント）への持ち時間と使用量の知らせ、上限での止め
#   - .claude/hooks/guard-pm-agent.sh：クラウドの PM の周の印があるときだけ Agent ツールを止める
#   - scripts/cloud/worker-start.sh：持ち時間から時間の上限を決める（scripts/agents.sh と同じ決め方）
#   - .claude/settings.json に登録してあること
# 使い捨ての HOME と、偽の scripts/usage-check.sh（決めた段階を返す）で試す。通信も本物の使用量も使わない。
# 使い方：scripts/cloud/test-cloud-hooks.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp/home"
mkdir -p "$HOME" "$tmp/proj/scripts"
d="$HOME/.local/state/zero/cloud"
# 偽の使用量の確かめ：$HOME/fake-stage の段階を返す
cat >"$tmp/proj/scripts/usage-check.sh" <<'EOF'
#!/usr/bin/env bash
printf 'decision=continue\nstage=%s\n' "$(cat "$HOME/fake-stage" 2>/dev/null || echo ok)"
EOF
chmod +x "$tmp/proj/scripts/usage-check.sh"

fails=0
pass() { echo "  通過：$1"; }
fail() { echo "  失敗：$1" >&2; fails=$((fails + 1)); }
budget="$root/.claude/hooks/cloud-agent-budget.sh"
sub='{"tool_name":"Bash","tool_input":{"command":"ls"},"agent_id":"a1","agent_type":"developer"}'
main='{"tool_name":"Bash","tool_input":{"command":"ls"}}'
# run <入力> [環境変数...]：終了コードを rc、標準出力を out、標準エラーを err に入れる
run() {
  local in="$1"; shift
  rc=0
  out="$(printf '%s' "$in" | env CLAUDE_CODE_REMOTE=true CLAUDE_PROJECT_DIR="$tmp/proj" "$@" "$budget" 2>"$tmp/err")" || rc=$?
  err="$(cat "$tmp/err")"
}
# worker <経過秒> <持ち時間秒> <上限秒>：担当の記録を作り直す（知らせの印も消す）
worker() {
  mkdir -p "$d"
  rm -rf "$d"/notified-*
  printf 'role=developer\nnumber=1\nstarted=%s\ntimebox_sec=%s\nlimit_sec=%s\n' "$(( $(date +%s) - $1 ))" "$2" "$3" >"$d/worker"
}
stage() { echo "$1" >"$HOME/fake-stage"; printf 'decision=continue\nstage=%s\n' "$1" >"$d/usage"; }
ctx() { jq -r '.hookSpecificOutput.additionalContext // empty' <<<"$out"; }

echo "== 持ち時間と使用量のフック（cloud-agent-budget.sh）"
worker 7000 3600 5400; stage ok
rc=0; out="$(printf '%s' "$sub" | env -u CLAUDE_CODE_REMOTE CLAUDE_PROJECT_DIR="$tmp/proj" "$budget" 2>&1)" || rc=$?
[[ $rc == 0 && -z "$out" ]] && pass "クラウドでなければ、上限を過ぎていても何もしない" || fail "クラウドでない（$rc：$out）"
run "$main"
[[ $rc == 0 && -z "$out" ]] && pass "中継役（agent_id なし）には、上限を過ぎていても何もしない" || fail "中継役（$rc：$out）"
rm -f "$d/worker"
run "$sub"
[[ $rc == 0 && -z "$out" ]] && pass "担当の記録がなければ何もしない" || fail "記録なし（$rc：$out）"

worker 600 3600 5400
run "$sub"
[[ $rc == 0 && -z "$out" ]] && pass "持ち時間の8割より前は何もしない" || fail "8割より前（$rc：$out）"
worker 2900 3600 5400
run "$sub"
[[ $rc == 0 && "$(ctx)" == *"8割を過ぎました"* ]] && pass "持ち時間の8割で「区切る準備を」を知らせる" || fail "8割（$rc：$out）"
run "$sub"
[[ $rc == 0 && -z "$out" ]] && pass "同じ知らせは1回だけ" || fail "8割の2回目（$rc：$out）"
worker 3700 3600 5400
run "$sub"
[[ $rc == 0 && "$(ctx)" == *"区切って終えてください"* && "$(ctx)" != *"8割"* ]] && pass "持ち時間を過ぎたら「区切って終える」を知らせ、道具は止めない" || fail "持ち時間（$rc：$out）"
worker 5500 3600 5400
run "$sub"
[[ $rc == 2 && "$err" == *"時間の上限"* ]] && pass "時間の上限を過ぎたら道具を止める" || fail "時間の上限（$rc：$err）"
run '{"tool_name":"SubagentHandback","tool_input":{},"agent_id":"a1","agent_type":"developer"}'
[[ $rc == 0 ]] && pass "時間の上限を過ぎても、報告を返す道具（SubagentHandback）は止めない" || fail "SubagentHandback（$rc：$err）"

worker 60 3600 5400; stage wrapup
run "$sub"
[[ $rc == 0 && "$(ctx)" == *"使用量が上限に達しました"* ]] && pass "使用量が区切る段階なら「区切って終える」を知らせる" || fail "使用量の区切り（$rc：$out）"
stage wrapup
run "$sub"
[[ $rc == 0 && -z "$out" ]] && pass "使用量の知らせも1回だけ" || fail "使用量の2回目（$rc：$out）"
stage stop
run "$sub"
[[ $rc == 2 && "$err" == *"使用量"* ]] && pass "使用量が止める段階なら道具を止める" || fail "使用量の止め（$rc：$err）"
run '{"tool_name":"SubagentHandback","tool_input":{},"agent_id":"a1","agent_type":"developer"}'
[[ $rc == 0 ]] && pass "使用量で止めても、報告を返す道具は止めない" || fail "使用量の止めと SubagentHandback（$rc：$err）"
stage near
run "$sub"
[[ $rc == 0 ]] && pass "使用量が上限の手前（near）なら止めない" || fail "near（$rc：$err）"
rm -f "$d/usage"
run "$sub"
[[ $rc == 0 && -z "$out" ]] && pass "使用量の記録がまだなければ（測れない）何もしない" || fail "使用量の記録なし（$rc：$out）"
for _ in 1 2 3 4 5 6 7 8 9 10; do [[ -f "$d/usage" ]] && break; sleep 0.3; done
[[ "$(sed -n 's/^stage=//p' "$d/usage" 2>/dev/null)" == near ]] && pass "使用量の記録が古ければ、背景で測り直す" || fail "背景の測り直し（$(cat "$d/usage" 2>/dev/null)）"

echo "== Agent ツールの止め（guard-pm-agent.sh）"
guard="$root/.claude/hooks/guard-pm-agent.sh"
rm -f "$d/pm-cycle"
rc=0; printf '{}' | env -u ZERO_PM_CYCLE CLAUDE_CODE_REMOTE=true "$guard" 2>/dev/null || rc=$?
[[ $rc == 0 ]] && pass "クラウドでも、PM の周の印がなければ止めない（担当のセッションの中継役）" || fail "印なし（$rc）"
"$root/scripts/cloud/pm-cycle-start.sh" >/dev/null
rc=0; printf '{}' | env -u ZERO_PM_CYCLE CLAUDE_CODE_REMOTE=true "$guard" 2>/dev/null || rc=$?
[[ $rc == 2 ]] && pass "クラウドの PM の周の印があれば止める" || fail "印あり（$rc）"
rc=0; printf '{}' | env -u CLAUDE_CODE_REMOTE -u ZERO_PM_CYCLE "$guard" 2>/dev/null || rc=$?
[[ $rc == 0 ]] && pass "クラウドでなければ、印があっても止めない" || fail "クラウドでない（$rc）"

echo "== 持ち時間と時間の上限（worker-start.sh）"
ws="$root/scripts/cloud/worker-start.sh"
for c in "30m 1800 3600" "90m 5400 8100" "2h 7200 10800" "150 9000 13500" "3h 10800 14400"; do
  set -- $c
  "$ws" developer 12 "$1" >/dev/null
  b="$(sed -n 's/^timebox_sec=//p' "$d/worker")"; l="$(sed -n 's/^limit_sec=//p' "$d/worker")"
  [[ "$b" == "$2" && "$l" == "$3" ]] && pass "持ち時間 $1 → 上限 $(( $3 / 60 ))分" || fail "持ち時間 $1（$b・$l）"
done
mkdir -p "$d/notified-timebox"
"$ws" qa '#7' 1h >/dev/null
[[ ! -e "$d/notified-timebox" && "$(sed -n 's/^number=//p' "$d/worker")" == 7 ]] && pass "前の知らせの印を消し、番号の # を外す" || fail "印・番号"
for bad in "developer 1 5m" "developer 1 4h" "developer x 1h" "Developer 1 1h" "developer 1 1d"; do
  set -- $bad
  if "$ws" "$@" >/dev/null 2>&1; then fail "正しくない引数を受けた（$bad）"; else pass "正しくない引数を断る（$bad）"; fi
done

echo "== 設定への登録"
s="$root/.claude/settings.json"
jq -e '[.hooks.PreToolUse[] | select(.matcher == "*") | .hooks[].command] | any(test("cloud-agent-budget\\.sh"))' "$s" >/dev/null \
  && pass "cloud-agent-budget.sh がすべての道具の PreToolUse に登録されている" || fail "cloud-agent-budget.sh の登録"
jq -e '[.hooks.PreToolUse[] | select(.matcher | test("Agent")) | .hooks[].command] | any(test("guard-pm-agent\\.sh"))' "$s" >/dev/null \
  && pass "guard-pm-agent.sh が Agent の PreToolUse に登録されている" || fail "guard-pm-agent.sh の登録"

if (( fails > 0 )); then echo "失敗：$fails 件" >&2; exit 1; fi
echo "すべて通った"
