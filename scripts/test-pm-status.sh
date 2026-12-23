#!/usr/bin/env bash
# 検査の式は check で後から eval するので、単一引用符の中の $ は意図どおり（SC2016）
# shellcheck disable=SC2016
# PMの周の初めの状況確認（scripts/pm-status.sh）を、偽の gh・agents.sh・usage-check.sh・取り込みの検査で試す。
# 本物の GitHub・Claude には尋ねない。所要は数秒。
#
# 使い方（bash・jq が要る）：scripts/test-pm-status.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/r/scripts" "$T/r/.claude/hooks" "$T/f"
cp "$src/scripts/pm-status.sh" "$T/r/scripts/"
export ZT_F="$T/f" PATH="$T/bin:$PATH"

cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
[[ -e "$ZT_F/gh-fail" ]] && exit 1
case "$*" in
  "pr list"*) cat "$ZT_F/prs.json" ;;
  "issue list"*owner-decision*) cat "$ZT_F/decisions.json" ;;
  "issue list"*) cat "$ZT_F/issues.json" ;;
  "run list"*"--workflow ci.yml --event schedule"*) cat "$ZT_F/daily.json" ;;
  "run list"*) cat "$ZT_F/runs.json" ;;
  *) exit 1 ;;
esac
EOF
cat >"$T/r/scripts/usage-check.sh" <<'EOF'
#!/usr/bin/env bash
echo "判定：続行"
EOF
cat >"$T/r/scripts/agents.sh" <<'EOF'
#!/usr/bin/env bash
case "$1" in
  list) cat "$ZT_F/agents" ;;
  show) echo "報告 $2"; head -c 5000 /dev/zero | tr '\0' x ;;
  wake) exit 7 ;;
esac
EOF
cat >"$T/r/.claude/hooks/check-merge-ready.sh" <<'EOF'
#!/usr/bin/env bash
echo "$1" >>"$ZT_F/ready.log"
echo "判定：取り込んでよい"
EOF
chmod +x "$T/bin/gh" "$T/r/scripts/"*.sh "$T/r/.claude/hooks/"*.sh

cat >"$T/f/agents" <<'EOF'
20261215T000000Z-developer-91  成功  developer #91  未読
20261215T010000Z-qa-92  実行中  qa #92
EOF
# pr <番号> <下書きか> <検査の JSON> <コメントの本文>
pr() {
  jq -n --argjson n "$1" --argjson d "$2" --argjson c "$3" --arg b "$4" '{number: $n, title: "PR\($n)", headRefName: "b\($n)",
    author: {login: "x"}, isDraft: $d, mergeable: "MERGEABLE", labels: [], statusCheckRollup: $c,
    comments: (if $b == "" then [] else ($b | split("|") | to_entries
      | map({author: {login: "r"}, createdAt: "2026-12-1\(.key)T00:00:00Z",
          authorAssociation: (if (.value | startswith("外の人：")) then "NONE" else "COLLABORATOR" end), body: (.value | ltrimstr("外の人："))})) end)}'
}
run() { printf '{"__typename":"CheckRun","name":"CI","startedAt":"%s","status":"%s","conclusion":"%s","detailsUrl":"https://x/actions/runs/77/job/1"}' "$1" "$2" "$3"; }
{
  pr 1 false "[$(run 2026-12-15T01:00:00Z COMPLETED CANCELLED),$(run 2026-12-15T02:00:00Z COMPLETED SUCCESS)]" \
    "【レビュー結果】コード：要修正|## 【レビュー結果】コード：承認|外の人：【レビュー結果】コード：要修正"
  pr 2 false "[$(run 2026-12-15T01:00:00Z COMPLETED FAILURE)]" ""
  pr 3 false "[$(run 2026-12-15T01:00:00Z IN_PROGRESS '')]" ""
  pr 4 true "[$(run 2026-12-15T01:00:00Z COMPLETED SUCCESS)]" ""
  pr 5 false "[$(run 2026-12-15T01:00:00Z COMPLETED SUCCESS)]" "【レビュー結果】臨床安全：要修正"
} | jq -s . >"$T/f/prs.json"
issue() { jq -n --argjson n "$1" '{number: $n, title: "I\($n)", milestone: null, createdAt: "2026-12-01T00:00:00Z", labels: ($ARGS.positional | map({name: .}))}' --args "${@:2}"; }
{ issue 11 priority:high status:ready; issue 12 backlog; issue 13 status:ready; issue 14 owner-decision; issue 15 status:ready status:in-progress; issue 16; } |
  jq -s . >"$T/f/issues.json"
echo '[{"number":14,"comments":[{"author":{"login":"taiki510"},"createdAt":"2026-12-15T00:00:00Z"}]}]' >"$T/f/decisions.json"
echo '[{"workflowName":"CI","status":"completed","conclusion":"cancelled","headSha":"aaaaaaaaaa","createdAt":"2026-12-15T02:00:00Z","databaseId":2},
  {"workflowName":"CI","status":"completed","conclusion":"failure","headSha":"bbbbbbbbbb","createdAt":"2026-12-15T01:00:00Z","databaseId":1}]' >"$T/f/runs.json"
echo '[{"status":"in_progress","conclusion":"","headSha":"eeeeeeeeee","createdAt":"2026-12-15T02:00:00Z","databaseId":4},
  {"status":"completed","conclusion":"failure","headSha":"dddddddddd","createdAt":"2026-12-14T19:23:00Z","databaseId":3},
  {"status":"completed","conclusion":"success","headSha":"cccccccccc","createdAt":"2026-12-13T19:23:00Z","databaseId":2}]' >"$T/f/daily.json"

pass=0; failn=0
check() {
  if eval "$2"; then echo "  OK  $1"; pass=$((pass+1)); else echo "  NG  $1"; failn=$((failn+1)); sed 's/^/      | /' "$T/out"; fi
}
status() { "$T/r/scripts/pm-status.sh" >"$T/out" 2>&1; RC=$?; }
block() { sed -n "/^#$1 /,/^#/p" "$T/out"; }

status
check "全部読めれば終了コード0" '[[ $RC == 0 ]] && ! grep -q "読めませんでした" "$T/out"'
check "読んでいない担当の最終報告だけを出し、長ければ切って全文の読み方を添える" \
  'grep -q "報告 20261215T000000Z-developer-91" "$T/out" && ! grep -q "報告 .*qa-92" "$T/out" && grep -q "agents.sh show 20261215T000000Z-developer-91）" "$T/out"'
check "main のCIは、取り消された実行を除いた最新を出す" 'grep -q "^CI：failure（bbbbbbb" "$T/out"'
check "毎日の全件が落ちていれば、後のプッシュのCIと別の行に出す（動いている途中の回でなく、終わった最新の回。#1031）" \
  'grep -q "^毎日の全件：failure（ddddddd" "$T/out"'
check "取り消された後に動き直して通った検査を、落ちたと数えない" 'block 1 | grep -q "CI：通った"'
check "レビュー結果は、共同作業者が書いた、役割ごとの最後のもの（外の人のものは数えない。ADR-0061）" 'block 1 | grep -q "レビュー：コード=承認"'
check "落ちたCI・結果待ちのCIを見分ける" 'block 2 | grep -q "落ちている（CI=FAILURE、実行 77）" && block 3 | grep -q "結果待ち"'
check "取り込みの検査は、CIが通り、下書きでなく、要修正のないPRだけにかける" '[[ "$(sort -u "$T/f/ready.log")" == 1 ]]'
check "Issueは最初に当てはまった種類に1回だけ出し、改善候補は件数だけ" \
  '[[ $(grep -c "^#11 " "$T/out") == 1 ]] && grep -q "backlog：1件" "$T/out" && ! grep -q "^#12 " "$T/out" && grep -q "status:in-progress：1件" "$T/out" && grep -q "^#16 " "$T/out"'
check "判断待ちに最後の書き込みの人と時刻を添える" 'grep "^#14 " "$T/out" | grep -q "作成：2026-12-01.*taiki510 2026-12-15"'

touch "$T/f/gh-fail"; status
check "GitHub を読めなければ「なし」とせず、読めなかったと書いて終了コード1" \
  '[[ $RC == 1 ]] && [[ $(grep -c "読めませんでした" "$T/out") == 5 ]] && grep -q "判定：続行" "$T/out"'

echo "通過 ${pass}、失敗 ${failn}"
(( failn == 0 ))
