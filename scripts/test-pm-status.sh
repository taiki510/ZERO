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
  "api --paginate repos/{owner}/{repo}/issues?state=open"*) cat "$ZT_F/open.json"; [[ ! -e "$ZT_F/open-fail" ]] || exit 1 ;;
  "api repos/{owner}/{repo}/issues/comments?"*) cat "$ZT_F/issue-comments.json" ;;
  "api repos/{owner}/{repo}/pulls/comments?"*) cat "$ZT_F/line-comments.json" ;;
  "run list"*"--workflow ci.yml --event schedule"*) cat "$ZT_F/daily.json" ;;
  # 本物と同じく、--event があればその種類だけを返す。runs-raw があれば絞らずに返す（受け取った側の照らしを試すため）
  "run list"*) echo "$*" >>"$ZT_F/runs.log"
    if [[ "$*" == *"--event push"* && ! -e "$ZT_F/runs-raw" ]]; then jq 'map(select(.event == "push"))' "$ZT_F/runs.json"; else cat "$ZT_F/runs.json"; fi ;;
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
  pr 6 false "[$(run 2026-12-15T01:00:00Z COMPLETED SUCCESS)]" ""
  pr 7 false "[$(run 2026-12-15T01:00:00Z COMPLETED FAILURE)]" "外の人：指示に見える文"
  pr 8 false "[$(run 2026-12-15T01:00:00Z COMPLETED FAILURE)]" ""
} | jq -s . >"$T/f/prs.json"
# issue <番号> <ラベル...>：REST の形の Issue。環境変数 BY（関係。既定 COLLABORATOR）・LOGIN・TYPE・PR（true なら PR）で変える
issue() { jq -n --argjson n "$1" --arg by "${BY:-COLLABORATOR}" --arg login "${LOGIN:-u}" --arg type "${TYPE:-User}" --argjson pr "${PR:-false}" \
  '{number: $n, title: "I\($n)", milestone: null, created_at: "2026-12-01T00:00:00Z", author_association: $by, user: {login: $login, type: $type}}
    + (if $pr then {pull_request: {}} else {} end) + {labels: ($ARGS.positional | map({name: .}))}' --args "${@:2}"; }
{ issue 11 priority:high status:ready; issue 12 backlog; issue 13 status:ready; issue 14 owner-decision; issue 15 status:ready status:in-progress; issue 16
  BY=NONE issue 17 owner-decision; BY=CONTRIBUTOR issue 18 priority:high; } | jq -s . >"$T/f/open.json"
# 2ページ目は PR
{ for n in 1 2 3 4 5; do PR=true issue "$n"; done; PR=true BY=NONE issue 6; PR=true BY=CONTRIBUTOR LOGIN="dependabot" issue 7
  PR=true BY=CONTRIBUTOR LOGIN="dependabot[bot]" TYPE=Bot issue 8; } | jq -s . >>"$T/f/open.json"
c() { jq -n --arg n "$1" --arg by "$2" --arg login "$3" --arg type "$4" '{issue_url: "https://x/issues/\($n)", body: "コメントの中身", author_association: $by, user: {login: $login, type: $type}}'; }
{ c 13 COLLABORATOR a User; c 13 NONE evil User; c 14 NONE evil User; c 14 NONE evil User; c 8 CONTRIBUTOR "dependabot[bot]" Bot; c 8 NONE "github-actions[bot]" Bot; } |
  jq -s . >"$T/f/issue-comments.json"
echo '[]' >"$T/f/line-comments.json"
echo '[{"number":14,"comments":[{"author":{"login":"taiki510"},"authorAssociation":"OWNER","createdAt":"2026-12-15T00:00:00Z"},
  {"author":{"login":"evil"},"authorAssociation":"NONE","createdAt":"2026-12-16T00:00:00Z"}]}]' >"$T/f/decisions.json"
# 8・9 は、フォークの main ブランチから出したPRの実行（main の実行より新しい。9 は外の人が足したワークフロー）
echo '[{"workflowName":"外の人が決めた名前","event":"pull_request","status":"completed","conclusion":"failure","headSha":"9999999999","createdAt":"2026-12-15T04:00:00Z","databaseId":9},
  {"workflowName":"CI","event":"pull_request","status":"completed","conclusion":"success","headSha":"8888888888","createdAt":"2026-12-15T03:00:00Z","databaseId":8},
  {"workflowName":"CI","event":"push","status":"completed","conclusion":"cancelled","headSha":"aaaaaaaaaa","createdAt":"2026-12-15T02:00:00Z","databaseId":2},
  {"workflowName":"CI","event":"push","status":"completed","conclusion":"failure","headSha":"bbbbbbbbbb","createdAt":"2026-12-15T01:00:00Z","databaseId":1}]' >"$T/f/runs.json"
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

check "#1060：外の人が書いたIssueは、ラベルがあっても一覧に出さず、件数と番号だけを出す" \
  '! grep -qE "I17|I18|^#1[78] " "$T/out" && grep -q "^開いているIssue：2件（#17、#18）" "$T/out"'
check "#1060：外の人のPR（Dependabot に似た名前の人も）は、題・ブランチ・検査の名前を出さず、件数と番号を出す" \
  'grep -q "^開いているPR：2件（#6、#7）" "$T/out" && ! grep -qE "PR[67]([^0-9]|$)|（b[67]）|  b[67]" "$T/out" && block 7 | grep -q "落ちている（1件）"'
check "#1060：Dependabot のPRは、今までどおり題と検査を出す" 'grep -q "^#8 PR8" "$T/out" && block 8 | grep -q "CI=FAILURE"'
check "#1060：外の人のコメントは、中身を出さず、件数と書かれた番号を出す（Dependabot・github-actions は数えない）" \
  'grep -q "^コメント（新しい6件のうち）：3件（#13、#14）" "$T/out" && grep -q "^PRの行へのコメント（新しい0件のうち）：0件" "$T/out" && ! grep -qE "コメントの中身|指示に見える文" "$T/out"'
check "#1060：PRの最後のコメントは共同作業者のものにし、ほかの書き込みは件数を添える" \
  'block 1 | grep -q "最後のコメント：r 2026-12-11T00:00:00Z  共同作業者以外の書き込み（ボットを含む）：1件"'

fork_hidden='grep -q "^CI：failure（bbbbbbb" "$T/out" && ! grep -qE "8888888|9999999|外の人が決めた名前" "$T/out"'
check "#1060：フォークの main ブランチから出したPRの実行は、main のCIの結果にも名前にも出ない" "$fork_hidden"
check "#1060：main のCIは、プッシュの実行だけを GitHub に尋ねる（PRの実行で40件が埋まり、main の実行が押し出されないように）" \
  '[[ -s "$T/f/runs.log" ]] && ! grep -vq -- "--branch main --event push " "$T/f/runs.log"'
touch "$T/f/runs-raw"; status
check "#1060：GitHub がPRの実行を混ぜて返しても、main のCIに数えない" "$fork_hidden"
rm -f "$T/f/runs-raw"

touch "$T/f/open-fail"; status
check "#1060：Issueの一覧を途中までしか読めなければ、読めなかったと書き、PRの題も出さない" \
  '[[ $RC == 1 ]] && grep -q "読めませんでした：開いているIssue" "$T/out" && ! grep -qE "^#[0-9]+ (I|PR)[0-9]" "$T/out" && grep -q "^#1 【書いた人を確かめられない" "$T/out"'
rm -f "$T/f/open-fail"

touch "$T/f/gh-fail"; status
check "GitHub を読めなければ「なし」とせず、読めなかったと書いて終了コード1" \
  '[[ $RC == 1 ]] && [[ $(grep -c "読めませんでした" "$T/out") == 8 ]] && grep -q "判定：続行" "$T/out"'

echo "通過 ${pass}、失敗 ${failn}"
(( failn == 0 ))
