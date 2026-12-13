#!/usr/bin/env bash
# 役割ごとの関門のフック（.claude/hooks/agent-role.sh。ADR-0025、#676）の試験。
# 役割を、仮想マシンの別プロセスの担当（環境変数 ZERO_AGENT_ROLE）と、Agent ツールで動かした担当（フックの入力の
# agent_type）の両方で見分け、developer・qa にだけ関門のファイルを守るフックと verify の必須をかけることを確かめる。
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
# 実際のパス（Mac の /var → /private/var）にそろえる。git の作業コピーの根と、書き込み先のパスを比べるため
T="$(cd "$(mktemp -d)" && pwd -P)"
trap 'rm -rf "$T"' EXIT
fails=0
check() { if [[ "$2" == "$3" ]]; then echo "  ok: $1"; else echo "  NG: $1（期待：$3 / 実際：$2）"; fails=$((fails + 1)); fi; }
unset ZERO_AGENT_ROLE ZERO_AGENT_ID

# 呼び分けを見るため、agent-role.sh を写し、呼ぶ先を記録だけするものに置き換える
mkdir -p "$T/hooks"
cp "$here/agent-role.sh" "$T/hooks/"
for h in guard-gate-files require-verify; do
  printf '#!/usr/bin/env bash\necho "%s $(cat)" >>"%s/called"\nexit 2\n' "$h" "$T" >"$T/hooks/$h.sh"
  chmod +x "$T/hooks/$h.sh"
done
run() { # run <モード> <入力> [環境変数...]：終了コードと、呼ばれたもの（なければ none）
  local mode="$1" in="$2" rc
  shift 2
  : >"$T/called"
  printf '%s' "$in" | env "$@" "$T/hooks/agent-role.sh" "$mode"; rc=$?
  echo "$rc $(if [[ -s "$T/called" ]]; then cut -d' ' -f1 "$T/called"; else echo none; fi)"
}
edit_dev='{"hook_event_name":"PreToolUse","agent_type":"developer","tool_name":"Edit","tool_input":{"file_path":"/x/a"}}'

echo "1. Agent ツールで動かした担当（入力の agent_type）"
check "developer の編集は、関門のファイルのフックに通す" "$(run pre "$edit_dev")" "2 guard-gate-files"
check "qa の終わり（SubagentStop）は、verify の必須に通す" "$(run subagent-stop '{"hook_event_name":"SubagentStop","agent_type":"qa","cwd":"/x"}')" "2 require-verify"
check "入力はそのまま渡す" "$(run pre "$edit_dev" >/dev/null; cut -d' ' -f2- "$T/called")" "$edit_dev"
check "devops には何もしない" "$(run pre '{"agent_type":"devops","tool_input":{"file_path":"/x/a"}}')" "0 none"
check "code-reviewer の終わりには何もしない" "$(run subagent-stop '{"agent_type":"code-reviewer","cwd":"/x"}')" "0 none"
check "役割のないセッション（PM・オーナーの端末の主のセッション）には何もしない" "$(run pre '{"tool_input":{"file_path":"/x/a"}}')" "0 none"
check "役割のないセッションの終わりには何もしない" "$(run stop '{"cwd":"/x"}')" "0 none"

echo "2. 仮想マシンの別プロセスの担当（ZERO_AGENT_ROLE）は今のまま"
check "環境変数の developer の終わりは verify の必須に通す" "$(run stop '{"cwd":"/x"}' ZERO_AGENT_ROLE=developer)" "2 require-verify"
check "環境変数が別の役割（dev-lead）でも、入力の agent_type が developer ならかける" "$(run pre "$edit_dev" ZERO_AGENT_ROLE=dev-lead)" "2 guard-gate-files"
check "環境変数が dev-lead で、agent_type が qa の終わりも verify の必須に通す" "$(run subagent-stop '{"agent_type":"qa","cwd":"/x"}' ZERO_AGENT_ROLE=dev-lead)" "2 require-verify"
check "環境変数が developer なら、agent_type が別の役割でもかける" "$(run pre '{"agent_type":"Explore","tool_input":{"file_path":"/x/a"}}' ZERO_AGENT_ROLE=developer)" "2 guard-gate-files"
check "環境変数も agent_type も developer・qa でなければ何もしない" "$(run pre '{"agent_type":"Explore","tool_input":{"file_path":"/x/a"}}' ZERO_AGENT_ROLE=dev-lead)" "0 none"
id="20261212T010203Z-developer-676"
mkdir -p "$T/home/.local/state/zero/agents/$id" && touch "$T/home/.local/state/zero/agents/$id/wrapup"
check "PMが区切りを頼んだ担当は引き止めない" "$(run stop '{"cwd":"/x"}' ZERO_AGENT_ROLE=developer ZERO_AGENT_ID="$id" HOME="$T/home")" "0 none"

echo "3. 本物の関門のファイルのフックで止まる"
# 使い捨てのリポジトリに向ける（本物の作業コピーは、古い bash の試験のコンテナでは持ち主が違い、git が読まない。#678 のレビュー）
git init -q "$T/repo" && mkdir -p "$T/repo/scripts" && cp "$root/scripts/protected-paths.regex" "$T/repo/scripts/"
in="{\"hook_event_name\":\"PreToolUse\",\"agent_type\":\"developer\",\"tool_name\":\"Write\",\"cwd\":\"$T/repo\",\"tool_input\":{\"file_path\":\"$T/repo/.claude/settings.json\"}}"
printf '%s' "$in" | "$here/agent-role.sh" pre 2>/dev/null; check "developer のサブエージェントは .claude/settings.json を変えられない" "$?" "2"
in="{\"hook_event_name\":\"PreToolUse\",\"agent_type\":\"developer\",\"tool_name\":\"Write\",\"cwd\":\"$T/repo\",\"tool_input\":{\"file_path\":\"$T/repo/docs/a.md\"}}"
printf '%s' "$in" | "$here/agent-role.sh" pre 2>/dev/null; check "関門でないファイルは変えられる" "$?" "0"

echo "4. 設定から呼ばれる"
check "SubagentStop に agent-role.sh subagent-stop がある" \
  "$(jq -r '[.hooks.SubagentStop[].hooks[].command | select(test("agent-role.sh\" subagent-stop$"))] | length' "$root/.claude/settings.json")" "1"

if ((fails > 0)); then echo "役割のフックの試験：$fails 件が失敗"; exit 1; fi
echo "役割のフックの試験：すべて通った"
