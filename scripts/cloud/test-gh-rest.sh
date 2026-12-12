#!/usr/bin/env bash
# クラウドの gh（scripts/cloud/gh-path/gh。#675）の試験。偽の gh api で GitHub の応答を作り、送った要求と出力を確かめる。
# GitHub には問い合わせない。実際の GitHub の応答との一致は scripts/cloud/compare-gh-rest.sh で確かめる。
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
shim="$here/gh-path/gh"
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
fails=0
pass() { echo "  ok: $1"; }
fail() { echo "  NG: $1"; fails=$((fails + 1)); }
check() { if [[ "$2" == "$3" ]]; then pass "$1"; else fail "$1（期待：$3 / 実際：$2）"; fi; }
called() { if grep -qxF -- "$2" "$T/calls"; then pass "$1"; else fail "$1（送っていない：$2）"; echo "    送ったもの："; sed 's/^/      /' "$T/calls"; fi; }

# 偽の gh：gh api の要求を「方法 パス 問い合わせ 送った JSON」の1行で記録し、routes.sh の route の答えを返す
cat >"$T/fake-gh" <<'EOF'
#!/usr/bin/env bash
if [[ "$1" != api ]]; then echo "passthrough GH_REPO=${GH_REPO:-} $*" >>"$FAKE_DIR/calls"; exit 0; fi
shift
method=GET; path=""; q=(); input=""; paginate=false
while (($#)); do
  case "$1" in
    -X) method="$2"; shift 2 ;;
    -f) q+=("$2"); shift 2 ;;
    -H) shift 2 ;;
    --input) if [[ "$2" == - ]]; then input="$(cat)"; else input="$(cat "$2")"; fi; shift 2 ;;
    --paginate) paginate=true; shift ;;
    *) path="$1"; shift ;;
  esac
done
qs="$(IFS='&'; echo "${q[*]}")"
printf '%s %s %s %s\n' "$method" "$path" "$qs" "$(if [[ -n "$input" ]]; then jq -cS . <<<"$input"; fi)" | sed 's/ *$//' >>"$FAKE_DIR/calls"
# shellcheck source=/dev/null
source "$FAKE_DIR/routes.sh"
route "$method" "$path" "$qs"
EOF
chmod +x "$T/fake-gh"
export FAKE_DIR="$T" ZERO_REAL_GH="$T/fake-gh"
unset GH_REPO

# 作業コピー：origin はクラウドの中継の形の URL
git init -q -b main "$T/repo"
git -C "$T/repo" remote add origin "http://local_proxy@127.0.0.1:9/git/o/r"
git -C "$T/repo" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m init
git -C "$T/repo" checkout -q -b feat/x
cd "$T/repo" || exit 1

cat >"$T/routes.sh" <<'EOF'
route() {
  # FAKE_502 に書いたパスは、一時的な失敗（502）を返す
  if [[ -n "${FAKE_502:-}" && "$2" == "$FAKE_502" ]]; then echo '{"message":"Bad Gateway"}'; echo "gh: Bad Gateway (HTTP 502)" >&2; return 1; fi
  case "$1 $2" in
    "GET repos/o/r/pulls/7")
      cat <<'J'
{"number":7,"node_id":"PR_7","title":"題","body":"Closes #3\nfixes o/r#4、Refs #5、closes x/y#6、prefixes #8、Resolved: https://github.com/o/r/issues/9、fixes #10、`closes #12`\n```\ncloses #14\n```",
 "html_url":"https://github.com/o/r/pull/7","state":"closed","merged_at":"2026-12-12T01:00:00Z","closed_at":"2026-12-12T01:00:00Z",
 "created_at":"2026-12-11T01:00:00Z","updated_at":"2026-12-12T01:00:00Z","draft":false,
 "user":{"login":"dependabot[bot]","type":"Bot","node_id":"B1"},"labels":[{"name":"risk:B","node_id":"L1","color":"fff","description":null}],
 "assignees":[],"milestone":null,"mergeable":false,"mergeable_state":"dirty","changed_files":2,"additions":3,"deletions":1,
 "head":{"ref":"feat/x","sha":"abc","repo":{"full_name":"o/r"}},"base":{"ref":"main","repo":{"full_name":"o/r"}}}
J
      ;;
    "GET repos/o/r/issues/7/comments?per_page=100")
      # 2ページに分かれた応答（gh api --paginate は配列を続けて出す）
      echo '[{"node_id":"C1","user":{"login":"github-actions[bot]"},"author_association":"NONE","body":"一","created_at":"2026-12-11T02:00:00Z","updated_at":"2026-12-11T02:00:00Z","html_url":"u1"}]'
      echo '[{"node_id":"C2","user":{"login":"taiki510-agent"},"author_association":"COLLABORATOR","body":"二","created_at":"2026-12-11T03:00:00Z","updated_at":"2026-12-11T04:00:00Z","html_url":"u2"}]' ;;
    "GET repos/o/r/pulls/7/reviews?per_page=100")
      echo '[{"node_id":"R1","user":{"login":"a"},"body":"良い","state":"APPROVED","submitted_at":"2026-12-11T05:00:00Z","commit_id":"abc"},{"node_id":"R2","user":{"login":"b"},"body":"","state":"PENDING","commit_id":"abc"}]' ;;
    "GET repos/o/r/pulls/7/files?per_page=100")
      echo '[{"filename":".claude/hooks/x.sh","additions":1,"deletions":0,"status":"added"}]'; echo '[{"filename":"docs/a.md","additions":2,"deletions":1,"status":"modified"}]' ;;
    "GET repos/o/r/issues/3"|"GET repos/o/r/issues/4"|"GET repos/o/r/issues/9") echo '{"number":3}' ;;
    "GET repos/o/r/issues/10") echo '{"number":10,"pull_request":{"url":"x"}}' ;;
    "GET repos/o/r/labels/a"|"GET repos/o/r/labels/b"|"GET repos/o/r/labels/x") echo '{}' ;;
    "GET repos/o/r/pulls/8")
      echo '{"number":8,"title":"別のリポジトリから","state":"open","merged_at":null,"head":{"ref":"feat/x","sha":"f8","repo":{"full_name":"fork/r"}},"base":{"ref":"main","repo":{"full_name":"o/r"}},"user":{"login":"u","type":"User"},"labels":[]}' ;;
    "PUT repos/o/r/pulls/8/merge") echo '{"merged":true}' ;;
    "GET repos/o/r/pulls/13")
      echo '{"number":13,"title":"# を含むブランチ","state":"open","merged_at":null,"head":{"ref":"feat/700-a#b","sha":"f13","repo":{"full_name":"o/r"}},"base":{"ref":"main","repo":{"full_name":"o/r"}},"user":{"login":"u","type":"User"},"labels":[]}' ;;
    "PATCH repos/o/r/pulls/13") echo '{}' ;;
    "DELETE repos/o/r/git/refs/heads/feat/700-a%23b") echo '' ;;
    "GET search/issues")
      echo '{"items":[{"number":7,"node_id":"PR_7","title":"題","state":"open","pull_request":{"merged_at":null},"user":{"login":"u","type":"User"},"labels":[{"name":"risk:B"}]}]}' ;;
    "GET repos/o/r/actions/runs")
      # 同じ秒に始まった2回（取り消された回と、その後の失敗した回）
      echo '{"workflow_runs":[{"id":1,"name":"CI","status":"completed","conclusion":"cancelled","created_at":"2026-12-12T01:00:00Z","updated_at":"u","html_url":"h1","head_branch":"feat/x"},{"id":2,"name":"CI","status":"completed","conclusion":"failure","created_at":"2026-12-12T01:00:00Z","updated_at":"u","html_url":"h2","head_branch":"feat/x"}]}' ;;
    "GET repos/o/r/pulls/7/commits?per_page=100")
      echo '[{"sha":"abc","commit":{"message":"見出し\n\n本文","author":{"name":"n","email":"e","date":"d1"},"committer":{"date":"d2"}},"author":{"login":"l","node_id":"U1"}}]' ;;
    "GET repos/o/r/pulls")
      case "$3" in
        head=o:feat/x*) echo '[{"number":7,"state":"open"}]' ;;
        state=closed*) echo '[{"number":11,"title":"取り込み","merged_at":"2026-12-01T00:00:00Z","state":"closed","head":{"ref":"a","sha":"s","repo":{"full_name":"o/r"}},"base":{"ref":"main","repo":{"full_name":"o/r"}},"user":{"login":"u","type":"User"},"labels":[]},{"number":12,"title":"閉じただけ","merged_at":null,"state":"closed","head":{"ref":"b","sha":"s","repo":{"full_name":"o/r"}},"base":{"ref":"main","repo":{"full_name":"o/r"}},"user":{"login":"u","type":"User"},"labels":[]}]' ;;
        *) echo '[]' ;;
      esac ;;
    "GET repos/o/r/issues")
      echo '[{"number":21,"title":"課題","state":"open","labels":[],"user":{"login":"u","type":"User"},"updated_at":"t"},{"number":22,"title":"PR","state":"open","pull_request":{"url":"x"},"labels":[],"user":{"login":"u","type":"User"}},{"number":23,"title":"課題2","state":"closed","state_reason":"not_planned","labels":[{"name":"bug"}],"user":{"login":"u","type":"User"},"updated_at":"t"}]' ;;
    "PUT repos/o/r/pulls/7/merge") echo '{"merged":true}' ;;
    "DELETE repos/o/r/git/refs/heads/feat/x") echo '' ;;
    "POST repos/o/r/issues/7/labels") echo '[]' ;;
    "DELETE repos/o/r/issues/7/labels/status%3Ain-pr") echo '[]' ;;
    "DELETE repos/o/r/issues/7/labels/absent") echo '{"message":"Label does not exist"}'; echo "gh: Label does not exist (HTTP 404)" >&2; return 1 ;;
    "POST repos/o/r/issues") echo '{"number":30,"html_url":"https://github.com/o/r/issues/30"}' ;;
    "POST repos/o/r/issues/7/comments"|"POST repos/o/r/issues/9/comments") echo '{"html_url":"https://github.com/o/r/pull/7#issuecomment-1"}' ;;
    "PATCH repos/o/r/issues/9") echo '{}' ;;
    "GET repos/o/r/compare/abc...main") echo '{"ahead_by":0}' ;;
    *) echo '{"message":"Not Found"}'; echo "gh: Not Found (HTTP 404) $1 $2 $3" >&2; return 1 ;;
  esac
}
EOF

echo "1. gh pr・gh issue 以外は本物の gh にそのまま渡し、リポジトリは中継の URL から決める"
: >"$T/calls"; "$shim" run list --limit 1
called "gh run は本物に渡す" "passthrough GH_REPO=o/r run list --limit 1"

echo "2. gh pr view の --json を、本物の gh と同じ名前・形にする"
: >"$T/calls"
out="$("$shim" pr view 7 --json number,state,author,mergeable,mergeStateStatus,closingIssuesReferences,files,changedFiles,commits,comments,reviews,isCrossRepository,labels,body)"
check "取り込んだ PR は MERGED" "$(jq -r .state <<<"$out")" "MERGED"
check "Bot の作成者は app/<名前>" "$(jq -c '.author | {login, is_bot}' <<<"$out")" '{"login":"app/dependabot","is_bot":true}'
check "衝突は CONFLICTING・DIRTY" "$(jq -r '"\(.mergeable) \(.mergeStateStatus)"' <<<"$out")" "CONFLICTING DIRTY"
check "閉じる Issue は本文の Closes・fixes・Resolved: から（Refs・別のリポジトリ・prefixes・PR の番号・コードの中は拾わない）" \
  "$(jq -c '[.closingIssuesReferences[].number]' <<<"$out")" "[3,4,9]"
check "ファイルの変更の種類" "$(jq -c '[.files[].changeType]' <<<"$out")" '["ADDED","MODIFIED"]'
check "端末でなければ、本物の gh と同じく1行の JSON" "$("$shim" pr view 7 --json number)" '{"number":7}'
check "ファイルは全ページ" "$(jq -c '[.files[].path]' <<<"$out")" '[".claude/hooks/x.sh","docs/a.md"]'
check "コメントは全ページ、Bot の名前に [bot] を付けない" "$(jq -c '[.comments[] | .author.login]' <<<"$out")" '["github-actions","taiki510-agent"]'
check "書きかけのレビューは数えない" "$(jq -c '[.reviews[] | .state]' <<<"$out")" '["APPROVED"]'
check "コミットのハッシュと見出し" "$(jq -c '.commits[0] | {oid, messageHeadline, messageBody}' <<<"$out")" '{"oid":"abc","messageHeadline":"見出し","messageBody":"本文"}'
check "同じリポジトリの PR" "$(jq -r .isCrossRepository <<<"$out")" "false"
check "--jq は文字列をそのまま出す" "$("$shim" pr view 7 --json labels --jq '.labels[].name')" "risk:B"

echo "3. 知らない項目・使えないオプション・ないコマンドは止める"
"$shim" pr view 7 --json number,nosuch >/dev/null 2>"$T/err"; rc=$?
check "知らない項目は止める" "$rc $(grep -c 'Unknown JSON field' "$T/err")" "1 1"
"$shim" pr merge 7 --squash --auto >/dev/null 2>&1; check "--auto は止める" "$?" "1"
"$shim" pr review 7 --approve >/dev/null 2>&1; check "ないコマンドは止める" "$?" "1"
"$shim" pr view 7 --jq . >/dev/null 2>&1; check "--json のない --jq は止める" "$?" "1"
: >"$T/calls"; "$shim" pr merge 7 >/dev/null 2>&1; rc=$?
check "取り込みの方法がなければ止め、取り込まない" "$rc $(grep -c '^PUT' "$T/calls")" "1 0"

echo "4. 一覧"
: >"$T/calls"
check "Issue の一覧から PR を除き、件数で切る" "$("$shim" issue list --state all --limit 2 --label a --label b,c --json number --jq '[.[].number] | join(",")')" "21,23"
called "ラベルは AND でまとめて送る" "GET repos/o/r/issues state=all&labels=a,b,c&per_page=100&page=1"
check "stateReason" "$("$shim" issue list --state all --json number,stateReason --jq '.[1].stateReason')" "NOT_PLANNED"
check "取り込んだ PR だけ" "$("$shim" pr list --state merged --json number,state --jq '[.[] | "\(.number):\(.state)"] | join(",")')" "11:MERGED"
check "--json なしは本物の gh と同じ並びのタブ区切り" "$("$shim" issue list --limit 1 | cut -f1-3)" $'21\tOPEN\t課題'

echo "5. 書き込み"
: >"$T/calls"; "$shim" pr merge 7 --squash --delete-branch >/dev/null
called "取り込みは squash で送る" 'PUT repos/o/r/pulls/7/merge  {"merge_method":"squash"}'
called "ブランチを消す" "DELETE repos/o/r/git/refs/heads/feat/x"
check "手元のブランチも消し、取り込み先に戻る" "$(git branch --show-current) $(git branch --list feat/x | wc -l | tr -d ' ')" "main 0"
git checkout -q -b feat/x
: >"$T/calls"; "$shim" pr edit 7 --add-label "a, b" --remove-label status:in-pr --remove-label absent >/dev/null; rc=$?
called "ラベルを足す" 'POST repos/o/r/issues/7/labels  {"labels":["a","b"]}'
called "ラベルを外す（: を符号にする）" "DELETE repos/o/r/issues/7/labels/status%3Ain-pr"
check "付いていないラベルを外しても失敗にしない" "$rc" "0"
: >"$T/calls"; url="$(printf '本文\n' | "$shim" issue create --title 題 --body-file - --label x)"
called "Issue を作る（本文は標準入力から）" 'POST repos/o/r/issues  {"body":"本文\n","labels":["x"],"title":"題"}'
check "作った Issue の URL を出す" "$url" "https://github.com/o/r/issues/30"
: >"$T/calls"; "$shim" pr comment 7 --body "【レビュー結果】コード：承認" >/dev/null
called "コメントを書く" 'POST repos/o/r/issues/7/comments  {"body":"【レビュー結果】コード：承認"}'
: >"$T/calls"; "$shim" issue close 9 --reason "not planned" --comment 閉じる >/dev/null
called "閉じる前にコメントを書く" 'POST repos/o/r/issues/9/comments  {"body":"閉じる"}'
called "理由つきで閉じる" 'PATCH repos/o/r/issues/9  {"state":"closed","state_reason":"not_planned"}'
: >"$T/calls"; out="$("$shim" pr update-branch 7)"
check "main に新しいコミットがなければ取り込み直さない" "$out $(grep -c '^PUT' "$T/calls")" "✓ PR branch already up-to-date 0"

echo "6. 番号を書かなければ、今のブランチの PR を使う"
: >"$T/calls"
check "今のブランチの PR" "$("$shim" pr view --json number --jq .number)" "7"
called "ブランチで PR を探す" "GET repos/o/r/pulls head=o:feat/x&state=all&per_page=100"

echo "7. レビューの指摘（#679）"
: >"$T/calls"; "$shim" pr comment 7 --body "$(printf '一行目\nCloses #3\n\n最後')" >/dev/null
called "改行を含む --body をそのまま送る" 'POST repos/o/r/issues/7/comments  {"body":"一行目\nCloses #3\n\n最後"}'
: >"$T/calls"; "$shim" pr comment 7 --body a --body "$(printf 'b\nc')" >/dev/null
called "繰り返した --body は最後の値（改行を含んでも）" 'POST repos/o/r/issues/7/comments  {"body":"b\nc"}'
: >"$T/calls"; "$shim" pr merge 7 --squash --delete-branch=false >/dev/null
check "--delete-branch=false ならブランチを消さない" "$(grep -c '^DELETE' "$T/calls")" "0"
: >"$T/calls"; "$shim" pr merge 8 --squash --delete-branch >/dev/null; rc=$?
check "別のリポジトリから出た PR は、このリポジトリの同じ名前のブランチを消さない" "$rc $(grep -c '^DELETE' "$T/calls")" "0 0"
: >"$T/calls"; "$shim" pr close 13 --delete-branch >/dev/null
called "ブランチ名の # を符号にして消す（別のブランチに届かない）" "DELETE repos/o/r/git/refs/heads/feat/700-a%23b"
: >"$T/calls"; "$shim" pr comment https://github.com/x/y/pull/7 --body a >/dev/null 2>&1; rc=$?
check "別のリポジトリの URL には書かない" "$rc $(grep -c '^POST' "$T/calls")" "1 0"
: >"$T/calls"; "$shim" pr edit 7 --add-label nosuch >/dev/null 2>&1; rc=$?
check "ないラベルは足さずに止める" "$rc $(grep -c '^POST' "$T/calls")" "1 0"
check "検索の一覧でも CI の結果を読み、同じ秒の実行は後の回を使う" \
  "$("$shim" pr list --label risk:B --json number,statusCheckRollup --jq '.[0].statusCheckRollup[0].conclusion')" "FAILURE"
"$shim" pr view 7 --json closingIssuesReferences >/dev/null 2>&1; rc=$?
check "閉じる Issue の候補を読めないとき（502）は、黙って外さずに止める" "$(FAKE_502=repos/o/r/issues/3 "$shim" pr view 7 --json closingIssuesReferences >/dev/null 2>&1; echo $?) $rc" "1 0"
: >"$T/calls"; "$shim" issue create --title 題 --body 本文 --label nosuch >/dev/null 2>&1; rc=$?
check "Issue を作るときも、ないラベルなら作らずに止める" "$rc $(grep -c '^POST' "$T/calls")" "1 0"
: >"$T/calls"; "$shim" pr create --title 題 --body 本文 --base main --head feat/x --label nosuch >/dev/null 2>&1; rc=$?
check "PR を作るときも、ないラベルなら作らずに止める" "$rc $(grep -c '^POST' "$T/calls")" "1 0"
check "--jq の出力は、本物の gh と同じく1行" "$("$shim" pr view 7 --json labels --jq '.labels' | wc -l | tr -d ' ')" "1"
mkdir -p "$T/copy/scripts/cloud" "$T/bin" && cp -R "$here/gh-path" "$here/gh-rest" "$T/copy/scripts/cloud/" && cp "$T/fake-gh" "$T/bin/gh"
: >"$T/calls"
bash_dir="$(dirname "$(command -v bash)")"
( PATH="$T/copy/scripts/cloud/gh-path:$here/gh-path:$T/bin:$bash_dir:/usr/bin:/bin"; unset ZERO_REAL_GH; gh run list --limit 1 ) & p=$!
for _ in $(seq 50); do kill -0 "$p" 2>/dev/null || break; sleep 0.1; done
if kill -0 "$p" 2>/dev/null; then kill "$p" 2>/dev/null; fail "PATH に gh の代わりが2つあっても終わる（5秒で終わらなかった）"
else called "PATH に gh の代わりが2つあっても、本物の gh に渡す" "passthrough GH_REPO=o/r run list --limit 1"; fi

echo "8. クラウドのセッションの始めに、gh の代わりを PATH の先頭に置く"
: >"$T/env"
echo '{}' | CLAUDE_CODE_REMOTE=true CLAUDE_ENV_FILE="$T/env" "$root/.claude/hooks/cloud-session-start.sh"
# shellcheck source=/dev/null
check "クラウドでは PATH の先頭に置く" "$(PATH=/usr/bin:/bin; source "$T/env"; echo "${PATH%%:*}")" "$root/scripts/cloud/gh-path"
: >"$T/env"
echo '{}' | env -u CLAUDE_CODE_REMOTE CLAUDE_ENV_FILE="$T/env" "$root/.claude/hooks/cloud-session-start.sh"
check "クラウドでなければ何もしない" "$(wc -c <"$T/env" | tr -d ' ')" "0"

if ((fails > 0)); then echo "クラウドの gh の試験：$fails 件が失敗"; exit 1; fi
echo "クラウドの gh の試験：すべて通った"
