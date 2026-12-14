#!/usr/bin/env bash
# PM の周の使用量を数えるスクリプト（scripts/cloud/session-usage.sh。#746）の試験。使い捨ての HOME に、架空の
# セッションの記録（jsonl）を置いて確かめる。本物のセッションの記録は読まない。
# 使い方：scripts/cloud/test-session-usage.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp/home"
unset CLAUDE_CODE_SESSION_ID CLAUDE_SESSION_ID CLAUDE_CODE_REMOTE_SESSION_ID
export CLAUDE_PROJECT_DIR=/work/ZERO
proj="$HOME/.claude/projects/-work-ZERO"
mkdir -p "$proj"
s="$root/scripts/cloud/session-usage.sh"

fails=0
pass() { echo "  通過：$1"; }
fail() { echo "  失敗：$1" >&2; fails=$((fails + 1)); }
run() { rc=0; out="$("$s" "$@" 2>"$tmp/err")" || rc=$?; }
# a <メッセージの ID> <入力> <出力> <キャッシュ書き込み> <キャッシュ読み込み>：アシスタントの行（会話の中身つき）
a() {
  jq -nc --arg id "$1" --argjson i "$2" --argjson o "$3" --argjson cw "$4" --argjson cr "$5" \
    '{type: "assistant", uuid: ("u-" + $id), message: {id: $id, model: "claude-test", content: [{type: "text", text: "SECRET-CONVERSATION 架空の患者 山田"}],
      usage: {input_tokens: $i, output_tokens: $o, cache_creation_input_tokens: $cw, cache_read_input_tokens: $cr, service_tier: "standard"}}}'
}

echo "== 数え方"
{
  jq -nc '{type: "user", message: {content: "SECRET-CONVERSATION"}}'
  a msg_1 10 100 1000 10000
  a msg_1 10 100 1000 10000   # 同じ応答が2行に分かれたもの（同じ usage）
  a msg_2 1 20 300 4000
  echo '{"type":"assistant","message":{"id":"msg_3","usage":{"input_tok'   # 書きかけの最後の行
} >"$proj/old.jsonl"
run "$proj/old.jsonl"
[[ $rc == 0 && "$out" == "トークン 合計 15431（入力 11・出力 120・キャッシュ書き込み 1300・キャッシュ読み込み 14000。応答 2 件）" ]] \
  && pass "同じ応答（message.id）は1回だけ数え、4つを足す。書きかけの行は飛ばす" || fail "数え方（$rc：$out：$(cat "$tmp/err")）"
grep -q SECRET-CONVERSATION <(echo "$out"; cat "$tmp/err") && fail "会話の中身が出た" || pass "会話の中身を出さない"

echo "== どの記録を数えるか"
sleep 1
{ a msg_9 2 2 2 2; } >"$proj/newest.jsonl"
run
[[ "$out" == "トークン 合計 8（"* && "$(cat "$tmp/err")" == *newest.jsonl*"いちばん新しい記録"* ]] \
  && pass "環境変数がなければ、作業フォルダの名前のフォルダで、いちばん新しい記録を数える" || fail "いちばん新しい記録（$out：$(cat "$tmp/err")）"
CLAUDE_CODE_SESSION_ID=old run
[[ "$out" == "トークン 合計 15431（"* && "$(cat "$tmp/err")" == *"環境変数"* ]] \
  && pass "環境変数のセッションの ID の記録があれば、新しい記録よりそれを数える" || fail "環境変数（$out：$(cat "$tmp/err")）"
cp "$proj/old.jsonl" "$proj/01ABC.jsonl"
CLAUDE_CODE_REMOTE_SESSION_ID=cse_01ABC run
[[ "$out" == "トークン 合計 15431（"* ]] && pass "クラウドのセッションの ID は、頭の cse_ を除いた名前でも探す" || fail "cse_（$out）"
rm "$proj/01ABC.jsonl"
CLAUDE_CODE_SESSION_ID=nothing run
[[ "$out" == "トークン 合計 8（"* ]] && pass "環境変数の ID の記録がなければ、いちばん新しい記録に戻る" || fail "ID の記録なし（$out）"
mkdir -p "$proj/old/subagents"
{ a agent_1 5 5 5 5; a agent_1 5 5 5 5; } >"$proj/old/subagents/agent-x.jsonl"
run "$proj/old.jsonl"
[[ "$out" == "トークン 合計 15451（入力 16・出力 125・キャッシュ書き込み 1305・キャッシュ読み込み 14005。応答 3 件）" ]] \
  && pass "そのセッションのサブエージェントの記録も足す" || fail "サブエージェント（$out）"
mv "$proj" "$HOME/.claude/projects/-elsewhere"
run
[[ "$out" == "トークン 合計 8（"* ]] && pass "作業フォルダの名前のフォルダがなければ、どのフォルダでもいちばん新しい記録を数える" || fail "ほかのフォルダ（$out）"

echo "== 取れないとき"
run "$tmp/nothing.jsonl"
[[ $rc == 0 && "$out" == "トークン 記録なし（"* ]] && pass "記録のファイルがなければ「記録なし」と出して0で終える" || fail "ファイルなし（$rc：$out）"
jq -nc '{type: "user"}' >"$tmp/user-only.jsonl"
run "$tmp/user-only.jsonl"
[[ $rc == 0 && "$out" == "トークン 記録なし（記録に使用量の行がない）" ]] && pass "使用量の行がなければ「記録なし」" || fail "使用量なし（$rc：$out）"
rm -rf "$HOME/.claude"
run
[[ $rc == 0 && "$out" == "トークン 記録なし（セッションの記録が見つからない）" ]] && pass "セッションの記録の置き場がなければ「記録なし」" || fail "置き場なし（$rc：$out）"
if [[ "$(id -u)" != 0 ]]; then
  a m 1 1 1 1 >"$tmp/locked.jsonl"; chmod 000 "$tmp/locked.jsonl"
  run "$tmp/locked.jsonl"
  [[ $rc == 0 && "$out" == "トークン 記録なし（"* ]] && pass "読めない記録なら「記録なし」" || fail "読めない（$rc：$out）"
fi

if (( fails > 0 )); then echo "失敗：$fails 件" >&2; exit 1; fi
echo "すべて通った"
