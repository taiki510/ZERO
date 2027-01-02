#!/usr/bin/env bash
# 取り込み前の検査（check-merge-ready.sh）と、Bash のフック（guard-pm-actions.sh）を、偽の gh で試す。
# GitHub には問い合わせない。一時フォルダに偽の gh と、偽の origin・作業コピーを作って動かす。所要は数秒。
#
# 使い方（Linux。bash・git・jq が要る）：.claude/hooks/test-guard-pm-actions.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
# クラウドのセッション（CLAUDE_CODE_REMOTE=true）では、check-merge-ready.sh が gh の代わり（scripts/cloud/gh-path/gh。
# gh pr・gh issue を REST の gh api に置き換える）を PATH の先頭に置く。下の偽の gh は gh pr view などを直接受ける形なので、
# そのままでは REST の呼び出しを受けて失敗する（2026-12-12 のクラウドの試し（#674）で、verify のこの区間の123件が落ちた）。
# この試験は検査の判定を確かめるもので、クラウドの印を外して手元・CI と同じ形で流す。gh の代わりの働きは
# scripts/cloud/test-gh-rest.sh が確かめる
unset CLAUDE_CODE_REMOTE
hooks="$(cd "$(dirname "$0")" && pwd)"
for c in git jq; do command -v "$c" >/dev/null 2>&1 || { echo "$c がありません。" >&2; exit 1; }; done

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
F="$T/fake"
mkdir -p "$T/bin" "$F"
export ZT_FAKE_DIR="$F"
export PATH="$T/bin:$PATH"

# 偽の gh：pr view <番号> → $F/view-<番号>.json（なければ $F/view.json）、issue view → $F/issue-labels.txt（$F/issue.fail があれば失敗）、
# run list → $F/runs.json、api --paginate repos/o/r/issues/<番号>/events?… → $F/events-<番号>.json（なければ失敗）、
# api --paginate repos/o/r/activity?ref=refs/heads/feat/7-x&… → $F/activity.json（なければ失敗）。
# api --paginate repos/o/r/pulls/<番号>/files?… → $F/files-<番号>.json（なければ失敗）、api repos/o/r/pulls/<番号> → $F/pull-<番号>.json（同）。
# $F/view.fail・$F/runs.fail があれば失敗し、$F/view.slow があれば応答しない
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
if [[ "$1" == api ]]; then
  if [[ "$2" == --paginate && "$3" == "repos/o/r/activity?ref=refs/heads/feat/7-x&per_page=100" ]]; then
    [[ -f "$F/activity.json" ]] || exit 1
    exec cat "$F/activity.json"
  fi
  if [[ "$2" == --paginate && "$3" =~ ^repos/o/r/pulls/([0-9]+)/files\?per_page=100$ ]]; then
    [[ -f "$F/files-${BASH_REMATCH[1]}.json" ]] || exit 1
    exec cat "$F/files-${BASH_REMATCH[1]}.json"
  fi
  if [[ $# == 2 && "$2" =~ ^repos/o/r/pulls/([0-9]+)$ ]]; then
    [[ -f "$F/pull-${BASH_REMATCH[1]}.json" ]] || exit 1
    exec cat "$F/pull-${BASH_REMATCH[1]}.json"
  fi
  [[ "$2" == --paginate && "$3" =~ ^repos/o/r/issues/([0-9]+)/events\?per_page=100$ ]] || { echo "偽の gh が知らない呼び出し: $*" >&2; exit 1; }
  [[ -f "$F/events-${BASH_REMATCH[1]}.json" ]] || exit 1
  exec cat "$F/events-${BASH_REMATCH[1]}.json"
fi
case "$1 $2" in
  "pr view")    [[ -f "$F/view.fail" ]] && exit 1; [[ -f "$F/view.slow" ]] && exec sleep 30
                if [[ -f "$F/view-$3.json" ]]; then cat "$F/view-$3.json"; else cat "$F/view.json"; fi ;;
  "issue view") [[ -f "$F/issue.fail" ]] && exit 1; cat "$F/issue-labels.txt" ;;
  "run list")   [[ -f "$F/runs.fail" ]] && exit 1; cat "$F/runs.json" ;;
  *) echo "偽の gh が知らない呼び出し: $*" >&2; exit 1 ;;
esac
EOF
chmod +x "$T/bin/gh"
[[ "$(command -v gh)" == "$T/bin/gh" ]] || { echo "偽の gh が先に見つからないため中止します。" >&2; exit 1; }
# check-merge-ready.sh が、この作業コピーで GitHub から取ってこないように、空のリポジトリを見せる
git init -q "$T/nogit"
export ZERO_GIT_DIR="$T/nogit"

pass=0; fail=0
# フックは #!/usr/bin/env bash で動くので、PATH の先頭の bash の版を見る。4.4 より前（macOS 標準の 3.2 など）なら、
# check-merge-ready.sh は「確かめられない」で止まる（#232）。CI は bash 3.2 のコンテナでもこの試験を回す（.github/workflows/ci.yml）
OLD_BASH_VERSION="$(bash -c 'echo "$BASH_VERSION"')"
if bash -c '(( BASH_VERSINFO[0] < 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] < 4) ))'; then OLD_BASH=true; else OLD_BASH=false; fi
echo "bash の版：$OLD_BASH_VERSION（古い bash として試す：$OLD_BASH）"
# expect <期待する終了コード> <説明> <コマンド...>
# 環境変数 WANT を渡すと、出力にその文字列が含まれることも確かめる（終了コードだけでなく、止めた理由も照合する）
expect() {
  local want="$1" desc="$2"; shift 2
  local out rc
  out="$("$@" 2>&1)"; rc=$?
  if [[ "$rc" == "$want" && ( -z "${WANT:-}" || "$out" == *"$WANT"* ) ]]; then pass=$((pass + 1)); echo "  通過：$desc"
  else fail=$((fail + 1)); echo "  失敗：$desc（期待 $want${WANT:+・「$WANT」}、実際 $rc）"; sed 's/^/      /' <<<"$out"; fi
}

# merge_ok <説明> <コマンド...>：取り込める PR の gh pr merge が通ること。古い bash では check-merge-ready.sh が
# 「確かめられない」で止めるので、止まって、その理由が出ることを確かめる
merge_ok() {
  if [[ "$OLD_BASH" == true ]]; then WANT="bash 4.4 以降が要ります" expect 2 "$1（古い bash では止まる）" "${@:2}"
  else expect 0 "$@"; fi
}

C0="2026-12-01T10:00:00Z"   # 最後のコミット
BEFORE="2026-12-01T09:00:00Z"
AFTER="2026-12-01T11:00:00Z"
LATER="2026-12-01T12:00:00Z"
H0="c0ffee0123456789abcdef0123456789abcdef01"   # 既定の最後のコミット
H="${H0:0:7}"
HOLD="0ddba11000000000000000000000000000000000"  # 前のコミット

# rv <時刻> <役割> <結論> [ハッシュ]：レビュー結果のコメント（見出しと、読んだコミットのハッシュ）
rv() { printf '%s|## 【レビュー結果】%s：%s\n\n対象：%s\n' "$1" "$2" "$3" "${4-$H}"; }

# view <ファイル（,区切り）> <PRのラベル（,区切り）> [時刻|本文 ...]
# 環境変数 AUTHOR・ISSUE・COMMITS・CHANGED・HEADOID・OUT・CROSS・BODY・BRANCH で、作者・閉じるIssue・コミット・ファイル数・先端・出力先・
# 別のリポジトリからのPRか（true）・PRの本文・ブランチ名（既定 feat/7-x）を変える。ASSOC は、コメントを書いた人とリポジトリの
# 関係（既定 COLLABORATOR。「なし」なら項目ごと書かない）。REVIEW=true なら、コメントでなくPRのレビューとして書く
view() {
  local files="$1" labels="$2"; shift 2
  local comments='[]' c
  for c in "$@"; do comments="$(jq -c --arg t "${c%%|*}" --arg b "${c#*|}" '. + [{createdAt: $t, body: $b}]' <<<"$comments")"; done
  comments="$(jq -c --arg a "${ASSOC:-COLLABORATOR}" 'if $a == "なし" then . else map(. + {authorAssociation: $a}) end' <<<"$comments")"
  jq -n --arg f "$files" --arg l "$labels" --arg ct "$C0" --arg h0 "$H0" --argjson c "$comments" \
        --arg author "${AUTHOR:-taiki510}" --arg issue "${ISSUE:-}" '
    (env.COMMITS // "" | if . == "" then [{oid: $h0, committedDate: $ct}] else fromjson end) as $commits
    | ($f | split(",") | map({path: .})) as $files
    | {
    url: "https://github.com/o/r/pull/7",
    author: {login: $author, is_bot: ($author | test("dependabot"))},
    labels: ($l | split(",") | map(select(. != "")) | map({name: .})),
    files: $files, changedFiles: (env.CHANGED // "" | if . == "" then ($files | length) else tonumber end),
    headRefOid: (env.HEADOID // "" | if . == "" then $commits[-1].oid else . end), commits: $commits,
    headRefName: (env.BRANCH // "feat/7-x"), isCrossRepository: ((env.CROSS // "") == "true"),
    comments: (if env.REVIEW == "true" then [] else $c end),
    reviews: (if env.REVIEW == "true" then ($c | map(del(.createdAt) + {submittedAt: .createdAt})) else [] end), body: (env.BODY // ""),
    closingIssuesReferences: (if $issue == "" then [] else [{number: ($issue | tonumber)}] end)
  }' >"$F/${OUT:-view.json}"
}
# runs <ワークフロー> <状態> <結論> <時刻> ...（4つ組の繰り返し）を $F/runs.json に書く
# 実行のブランチは環境変数 RUN_BRANCH（既定 feat/7-x）。「<ワークフロー>@<ブランチ>」と書けば、その実行だけ別のブランチにする。
# 偽の gh は --branch で絞らずに全部を返す（check-merge-ready.sh が返った実行のブランチを照らすことを確かめるため）
runs() {
  local out='[]' w b
  while (( $# >= 4 )); do
    w="${1%@*}"; b="${RUN_BRANCH:-feat/7-x}"; [[ "$1" == *@* ]] && b="${1##*@}"
    out="$(jq -c --arg w "$w" --arg b "$b" --arg s "$2" --arg c "$3" --arg t "$4" '. + [{workflowName: $w, headBranch: $b, status: $s, conclusion: $c, createdAt: $t}]' <<<"$out")"
    shift 4
  done
  echo "$out" >"$F/runs.json"
}
checks_pass() { runs CI completed success "$AFTER" "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"; }
check() { "$hooks/check-merge-ready.sh" 7; }
# 試験の中の git（作者を決めて動かす。古い bash で check-merge-ready.sh の試験を飛ばすときも、後ろの試験が使う）
G() { git -c user.name=test -c user.email=test@example.invalid "$@"; }

echo "== check-merge-ready.sh"
if [[ "$OLD_BASH" == true ]]; then
  # 古い bash（macOS 標準の 3.2 など）では、連想配列を使えないので、何も確かめずに「確かめられない」で止めることだけを確かめる（#232）
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
  WANT="bash 4.4 以降が要ります" expect 3 "古い bash（$OLD_BASH_VERSION）では、取り込める PR でも「確かめられない」で止める（取り込んでよいと答えない）" check
else
: >"$F/issue-labels.txt"; checks_pass

view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "コードのPR：最後のコミットのハッシュを書いたコードの承認があり、CIが通っていれば取り込める" check
COMMITS='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")"
WANT="ハッシュが書かれていない" expect 1 "承認の後にコミットを足したら（承認が前のコミットのハッシュなら）、取り込めない" check
# #619：再確認（差分だけ）の本文の `対象：` には先端のハッシュだけを書き、起点は「（前の結果からの差分）」とだけ書く（レビュー担当の
# 定義の「再確認のとき」）。前のハッシュも書くと、検査は本文のハッシュをすべて照合に使うので、前が要修正のとき、先端がそのコミットに
# 戻されると、直す前の中身に承認が付く（PR #624 のコードのレビュー）。検査は変えずに、この形が通ることと、戻されたら止まることを確かめる
COMMITS='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 要修正 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認 "${H0:0:7}（前の結果からの差分）")"
expect 0 "#619：要修正の後の再確認の承認（対象：<先端>（前の結果からの差分））は、先端のハッシュで照合して取り込める" check
COMMITS='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 要修正 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認 "${H0:0:7}（前の結果からの差分）")"
WANT="ハッシュが書かれていない" expect 1 "#619：再確認の承認の後に、先端が要修正のコミットに戻されたら、取り込めない" check
COMMITS='[{"oid":"'"$H0"'","committedDate":"'"$LATER"'"}]' view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "コミットの時刻が承認より後でも、ハッシュが一致すれば取り込める（時刻では比べない）" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "")"
WANT="ハッシュが書かれていない" expect 1 "承認にコミットのハッシュがなければ、取り込めない" check
view "src/A.cs" "risk:B"
WANT="コード のレビュー結果がない" expect 1 "レビュー結果がなければ、取り込めない" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)" "$(rv "$LATER" セキュリティ 要修正)"
WANT="セキュリティ の最新のレビュー結果が「要修正」" expect 1 "どれかの役割の最新が要修正なら、取り込めない" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 要修正)" "$(rv "$LATER" code-reviewer 承認)"
expect 0 "要修正の後に同じ役割（英語の名前でもよい）が承認すれば、取り込める" check
view "src/A.cs" "risk:B" "$AFTER|PMより：【レビュー結果】コード：承認 をお願いします（$H）"
WANT="コード のレビュー結果がない" expect 1 "行の途中の【レビュー結果】は承認に数えない" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)" "$LATER|前回の【レビュー結果】コード：要修正 への対応を確かめました"
expect 0 "承認の後の、行の途中で触れた「要修正」は、承認を上書きしない" check
# 公開リポジトリの外の人の書き込み（ADR-0061）
for assoc in NONE CONTRIBUTOR FIRST_TIME_CONTRIBUTOR なし; do
  ASSOC="$assoc" view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
  WANT="コード のレビュー結果がない" expect 1 "ADR-0061：共同作業者でない人の承認は数えない（関係：$assoc）" check
done
ASSOC=NONE REVIEW=true view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="コード のレビュー結果がない" expect 1 "ADR-0061：共同作業者でない人の、PRのレビューの形の承認も数えない" check
ASSOC=OWNER view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "ADR-0061：持ち主の承認は数える" check
REVIEW=true view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "ADR-0061：共同作業者の、PRのレビューの形の承認は数える" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 要修正)" "$(rv "$LATER" コード 承認)"
jq '.comments[1].authorAssociation = "NONE"' "$F/view.json" >"$F/view.tmp" && mv "$F/view.tmp" "$F/view.json"
WANT="コード の最新のレビュー結果が「要修正」" expect 1 "ADR-0061：共同作業者の要修正は、外の人の後からの承認で消えない" check
view "docs/research/x.md" "" "$(rv "$AFTER" PM 承認)"
WANT="どの役割の承認もない" expect 1 "役割の名前が分からない承認（PMなど）は、文書のPRの承認に数えない" check
view "docs/research/x.md" "" "$(rv "$AFTER" 設計 承認)" "$(rv "$LATER" PM 要修正)"
WANT="役割の名前が分からないレビュー結果（PM）が「要修正」" expect 1 "役割の名前が分からない要修正は、止める側に数える" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" 動作確認 要修正)" "$(rv "$LATER" 動作確認 承認)" "$(rv "$AFTER" 画面 要修正)" "$(rv "$LATER" ux-designer 承認)"
expect 0 "動作確認・画面の要修正の後に、同じ役割（英語の担当名でもよい）が承認すれば、取り込める（ADR-0019）" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" 動作確認 承認)" "$(rv "$LATER" qa 要修正)"
WANT="動作確認 の最新のレビュー結果が「要修正」" expect 1 "動作確認の最新が要修正なら、取り込めない" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)" "$(rv "$LATER" 画面 要修正)"
WANT="画面 の最新のレビュー結果が「要修正」" expect 1 "画面の最新が要修正なら、取り込めない" check
view "src/A.cs" "risk:B" "$(rv "$AFTER" 動作確認 承認)" "$(rv "$AFTER" 画面 承認)"
WANT="コード のレビュー結果がない" expect 1 "動作確認・画面の承認は、必要な役割（コード）の承認の代わりにならない" check
view "docs/research/x.md" "" "$(rv "$AFTER" 動作確認 承認)" "$(rv "$AFTER" 画面 承認)"
WANT="どの役割の承認もない" expect 1 "動作確認・画面の承認は、文書のPRの「どれか1つの承認」に数えない" check
# #745：承認済みの役割は、承認の後の差分がその役割の観点に触れなければ起こし直さない（PMが決める）。検査は、必要な役割の
# 全員の承認（このPRのコミットを名指したもの）と、少なくとも1つの役割の、最後の中身のあるコミットを名指した承認を求める
HC='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]'
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${HOLD:0:7}")" \
  "$(rv "$AFTER" 臨床安全 承認 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認 "${H0:0:7}（前の結果からの差分）")"
WANT="セキュリティ：承認（$AFTER、その後に足した差分はこの役割の観点に触れないとPMが判断した前提）" \
  expect 0 "#745：リスクAで3者が承認した後のコミットを、コードだけが再確認して承認すれば、取り込める（承認済みの役割を起こし直さない）" check
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${HOLD:0:7}")" \
  "$(rv "$AFTER" 臨床安全 承認 "${HOLD:0:7}")"
WANT="必要な役割（コード セキュリティ 臨床安全）のどの承認にも、最後の中身のあるコミット $H のハッシュが書かれていない" \
  expect 1 "#745：承認の後に足した差分を、どの役割も先端で見ていなければ、取り込めない" check
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 要修正 "${HOLD:0:7}")" \
  "$(rv "$AFTER" 臨床安全 承認 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認 "${H0:0:7}（前の結果からの差分）")"
WANT="セキュリティ の最新のレビュー結果が「要修正」" \
  expect 1 "#745：要修正を出した役割は、ほかの役割が先端を承認しても、自分の新しい承認がなければ取り込めない（直しの再確認は今までどおり）" check
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 要修正 "${HOLD:0:7}")" \
  "$(rv "$AFTER" 臨床安全 承認 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認 "${H0:0:7}（前の結果からの差分）")" "$(rv "$LATER" セキュリティ 承認 "${HOLD:0:7}")"
WANT="セキュリティ の承認（$LATER）が、その前の要修正と同じコミットしか名指していない" \
  expect 1 "#745：要修正を出した役割の新しい承認が、要修正と同じコミットしか名指していなければ（直しを見ていなければ）、取り込めない" check
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 要修正 "${HOLD:0:7}")" \
  "$(rv "$AFTER" 臨床安全 承認 "${HOLD:0:7}")" "$(rv "$LATER" セキュリティ 承認 "${H0:0:7}（前の結果からの差分）")"
expect 0 "#745：要修正を出した役割が直しの後の先端を承認すれば、承認済みのほかの役割を起こし直さずに取り込める" check
COMMITS='[{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]' view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" \
  "$(rv "$AFTER" セキュリティ 承認 "${HOLD:0:7}")" "$(rv "$LATER" 臨床安全 承認)"
WANT="コード の承認（$AFTER）に、このPRのコミットのハッシュが書かれていない" \
  expect 1 "#745：強制プッシュで消えたコミット（PRのコミットにないもの）への承認は、承認に数えない" check
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "")" "$(rv "$AFTER" セキュリティ 承認 "${HOLD:0:7}")" "$(rv "$LATER" 臨床安全 承認)"
WANT="コード の承認（$AFTER）に、このPRのコミットのハッシュが書かれていない" \
  expect 1 "#745：ハッシュのない承認は、承認に数えない（ほかの役割が先端を承認していても）" check
# 要修正を出した役割が直し（C2）を承認した後に、ほかの役割の直し（C3）が足され、ほかの役割が先端で承認した（PR #750 のコードのレビュー）
HMID="5eed000000000000000000000000000000000000"
HC3='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$HMID"'","committedDate":"'"$C0"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]'
COMMITS="$HC3" view "src/A.cs" "risk:A" "$(rv "$BEFORE" セキュリティ 要修正 "${HOLD:0:7}")" "$(rv "$BEFORE" 臨床安全 承認 "${HOLD:0:7}")" \
  "$(rv "$AFTER" セキュリティ 承認 "${HMID:0:7}（前の結果からの差分）")" "$(rv "$AFTER" コード 要修正 "${HMID:0:7}")" "$(rv "$LATER" コード 承認 "${H0:0:7}（前の結果からの差分）")"
WANT="セキュリティ：承認（$AFTER、その後に足した差分はこの役割の観点に触れないとPMが判断した前提）" \
  expect 0 "#745：要修正を出した役割が直しを承認した後の、ほかの役割の直しは、ほかの役割が先端で承認すれば、起こし直さずに取り込める" check
COMMITS="$HC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" 臨床安全 承認 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認)"
WANT="セキュリティ のレビュー結果がない" expect 1 "#745：必要な役割のうち、まだ結果を書いていない役割があれば、取り込めない" check
COMMITS="$HC" view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$LATER" 動作確認 承認)"
WANT="必要な役割（コード）のどの承認にも" expect 1 "#745：先端を見た動作確認の承認は、必要な役割の先端の承認の代わりにならない" check

runs CI in_progress "" "$AFTER" "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="CI：結果待ち" expect 1 "CIが結果待ちなら、取り込めない" check
runs CI completed cancelled "$BEFORE" CI completed success "$AFTER" "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
expect 0 "取り消された古い回があっても、最後の回が通っていれば取り込める" check
runs "Gate guard" completed success "$BEFORE" "Gate guard" completed failure "$AFTER" CI completed success "$AFTER" Secrets completed success "$AFTER"
WANT="Gate guard：failure" expect 1 "最後の回が失敗なら、取り込めない" check
runs CI completed success "$C0" CI completed cancelled "$C0" CI completed cancelled "$C0" "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
expect 0 "同じ時刻に取り消された回が並んでいても、通った回があれば取り込める" check
runs CI completed cancelled "$C0" "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
WANT="取り消された回だけ" expect 1 "取り消された回しかなければ、取り込めない" check
runs
WANT="Gate guard のワークフローが動いていない" expect 1 "最後のコミットでCIが1つも動いていなければ、取り込めない" check
runs CI completed success "$AFTER" Secrets completed success "$AFTER"
WANT="Gate guard のワークフローが動いていない" expect 1 "必ず動くはずの Gate guard が動いていなければ、取り込めない" check
runs CI completed success "$AFTER" "Gate guard" completed success "$AFTER"
WANT="Secrets のワークフローが動いていない" expect 1 "必ず動くはずの Secrets が動いていなければ、取り込めない" check
runs "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
WANT="CI のワークフローが動いていない" expect 1 "コードに触るPRで CI が動いていなければ、取り込めない" check
view "docs/research/x.md" "" "$(rv "$AFTER" 設計 承認)"
expect 0 "文書だけのPRは、CI が動いていなくても（ci.yml の対象外）取り込める" check
touch "$F/runs.fail"
expect 3 "CIの結果を読めなければ「確かめられない」" check
rm -f "$F/runs.fail"; checks_pass

# #620：CI は変更に合わせてジョブを飛ばす。飛ばしたジョブがあっても、ワークフローの実行の結論は success なので、
# 取り込みの検査はふつうに通す（落ちたジョブがあれば実行の結論が failure になり、上の「最後の回が失敗」で止まる）。
# 受入テストのブランチ（test/）で試験と文書だけを変えたPRは、CI が試験を流していないので止める
BRANCH="test/7-x" view "tests/Zero.Api.Tests/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="受入テストのブランチ（test/7-x）で試験と文書だけを変えたPRなので、CI が試験を流していない" \
  expect 1 "#620：受入テストのブランチで試験だけを変えたPRは、CIが通っていても取り込めない" check
BRANCH="test/7-x" view "tests/Zero.Api.Tests/A.cs,web/src/a.test.tsx,docs/specs/x.md" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="CI が試験を流していない" expect 1 "#620：受入テストのブランチで試験と文書だけを変えたPRは、取り込めない" check
RUN_BRANCH="test/7-x" checks_pass
BRANCH="test/7-x" view "tests/Zero.Api.Tests/A.cs,src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "#620：受入テストのブランチでも、実装（src/）を含むPRは（CI がふつうの規則どおりに流すので）取り込める" check
checks_pass
view "tests/Zero.Api.Tests/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "#620：test/ 以外のブランチで試験だけを変えたPRは（CI がバックエンドを流すので）取り込める" check
runs CI completed failure "$AFTER" "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
view "scripts/ticket-metrics.sh" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="CI：failure" expect 1 "#620：ジョブを飛ばしたPRでも、流したジョブが落ちて CI の実行が failure なら、取り込めない" check
# CI の実行は、PRのブランチで動いたものだけを数える（#626 のレビュー）。test/ のブランチで重いジョブを飛ばして通った実行を、
# 同じコミットを別の名前のブランチで出したPRの CI として数えない
runs "CI@test/7-x" completed success "$BEFORE" "CI@fix/7-x" completed cancelled "$AFTER" \
  "Gate guard@fix/7-x" completed success "$AFTER" "Secrets@fix/7-x" completed success "$AFTER"
BRANCH="fix/7-x" view "tests/Zero.Api.Tests/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="CI：取り消された回だけ" expect 1 "#626：同じコミットの test/ のブランチの成功は数えず、このPRのブランチの実行が取り消しだけなら、取り込めない" check
RUN_BRANCH="test/7-x" checks_pass
BRANCH="fix/7-x" view "tests/Zero.Api.Tests/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="PRのブランチ（fix/7-x）での CI のワークフローが動いていない" \
  expect 1 "#626：ブランチの名前を test/ から変えた（このPRのブランチの実行がない）なら、取り込めない" check
runs "CI@test/7-x" completed failure "$LATER" "CI@fix/7-x" completed success "$AFTER" \
  "Gate guard@fix/7-x" completed success "$AFTER" "Secrets@fix/7-x" completed success "$AFTER"
BRANCH="fix/7-x" view "tests/Zero.Api.Tests/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
expect 0 "#626：別のブランチの実行（同じコミットの、より新しい失敗）は、このPRの判定に入れない" check
checks_pass

CHANGED=101 view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="触ったファイルを全部は読めません（1 / 101件。ファイルの一覧（REST）の問い合わせに失敗）" \
  expect 3 "触ったファイルの数が gh の返した件数より多く、REST でも読めなければ「確かめられない」" check
# #1694：100件を超えるPRは、gh pr view が先頭の100件しか返さないので、REST の全ページを読む
# many <全部の件数> <最後のファイル> [それ以外のファイルの形（N が番号に替わる）]：直前の view.json を、その件数のPR
# （files は先頭の100件だけ）に変え、全ページ（files-7.json）といまのPR（pull-7.json）を書く。最後のファイルは必ず101件目以降
many() {
  jq -nc --argjson n "$1" --arg last "$2" --arg p "${3:-src/FN.cs}" \
    '[range(1; $n) as $i | {filename: ($p | sub("N"; $i | tostring)), status: "modified"}] + [{filename: $last, status: "modified"}]' >"$F/all.json"
  jq -c '[range(0; length; 100) as $i | .[$i:$i + 100]][]' "$F/all.json" >"$F/files-7.json"
  jq --slurpfile a "$F/all.json" '.changedFiles = ($a[0] | length) | .files = ($a[0][:100] | map({path: .filename}))' "$F/view.json" >"$F/view.tmp"
  mv "$F/view.tmp" "$F/view.json"
  jq '{head: {sha: .headRefOid}, changed_files: .changedFiles}' "$F/view.json" >"$F/pull-7.json"
}
view x "risk:B" "$(rv "$AFTER" コード 承認)"; many 241 src/Z.cs
expect 0 "#1694：241件のPRでも、全部読めて承認とCIがそろえば取り込める" check
view x "risk:B" "$(rv "$AFTER" コード 承認)"; many 241 .github/workflows/ci.yml
WANT="関門のファイルに触っているのに gate-change-approved ラベルがない" expect 1 "#1694：101件目以降にだけ関門のファイルがあるPRは、関門に触るPRとして止める" check
WANT="セキュリティ のレビュー結果がない" expect 1 "#1694：101件目以降にだけ関門のファイルがあるPRは、セキュリティの承認も求める" check
view x "risk:B" "$(rv "$AFTER" コード 承認)"; many 101 docs/process/authority.md
WANT="方針の文書（docs/process/authority.md）に触っているのに owner-approved ラベルがない" expect 1 "#1694：101件目にだけ方針の文書があるPRは、owner-approved を求める" check
view x "" "$(rv "$AFTER" 設計 承認)"; many 241 src/Z.cs docs/research/xN.md
WANT="コード のレビュー結果がない" expect 1 "#1694：101件目以降にだけコードがあるPRは、文書だけのPRとして扱わない" check
# 一覧が長くても（grep の書き込みが1回で終わらない長さ）、コードに触るPRに CI を、文書のPRに承認を求める
runs "Gate guard" completed success "$AFTER" Secrets completed success "$AFTER"
view x "risk:B" "$(rv "$AFTER" コード 承認)"; many 2900 src/Z.cs "src/a-long-directory-name-to-make-the-list-longer-than-a-pipe/FN.cs"
WANT="CI のワークフローが動いていない" expect 1 "#1694：2900件のコードのPRで、CI が動いていなければ取り込めない" check
view x ""; many 2900 docs/research/z.md "docs/research/a-long-directory-name-to-make-the-list-longer-than-a-pipe/xN.md"
WANT="どの役割の承認もない" expect 1 "#1694：2900件の文書のPRで、承認がなければ取り込めない" check
checks_pass
# 全部読めたと確かめられなければ、今までどおり止める
view x "risk:B" "$(rv "$AFTER" コード 承認)"; many 241 src/Z.cs
head -n 2 "$F/files-7.json" >"$F/files.tmp"; mv "$F/files.tmp" "$F/files-7.json"
WANT="全部は読めません（200 / 241件）" expect 3 "#1694：REST で読めた件数が足りなければ「確かめられない」" check
many 241 src/Z.cs; jq -c 'if length == 41 then .[40] = .[0] else . end' "$F/files-7.json" >"$F/files.tmp"; mv "$F/files.tmp" "$F/files-7.json"
WANT="全部は読めません（240 / 241件）" expect 3 "#1694：件数が合っていても、同じファイルが重なっていれば（抜けがあるので）「確かめられない」" check
echo '{"message":"Not Found"}' >"$F/files-7.json"
WANT="一覧（REST）の形が想定と違う" expect 3 "#1694：REST の答えが配列でなければ「確かめられない」" check
many 241 src/Z.cs; rm -f "$F/files-7.json"
WANT="一覧（REST）の問い合わせに失敗" expect 3 "#1694：REST の問い合わせに失敗したら「確かめられない」" check
many 241 src/Z.cs; jq --arg h "$HOLD" '.head.sha = $h' "$F/pull-7.json" >"$F/pull.tmp"; mv "$F/pull.tmp" "$F/pull-7.json"
WANT="読んでいる間にPRが更新された" expect 3 "#1694：読んでいる間に先端が動いたら「確かめられない」" check
many 241 src/Z.cs; jq '.changed_files = 242' "$F/pull-7.json" >"$F/pull.tmp"; mv "$F/pull.tmp" "$F/pull-7.json"
WANT="読んでいる間にPRが更新された" expect 3 "#1694：読んでいる間にファイルの数が変わったら「確かめられない」" check
many 241 src/Z.cs; rm -f "$F/pull-7.json"
WANT="読んだ後のPRの先端を確かめられない" expect 3 "#1694：読んだ後の先端を読めなければ「確かめられない」" check
many 3000 src/Z.cs
WANT="GitHub の API で読めるのは3000件まで" expect 3 "#1694：API の上限（3000件）に届くPRは「確かめられない」" check
rm -f "$F/files-7.json" "$F/pull-7.json"
HEADOID="$HOLD" view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
WANT="コミットを最後まで読めません" expect 3 "読めたコミットの最後がPRの先端でなければ「確かめられない」" check
if command -v timeout >/dev/null 2>&1; then
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
  touch "$F/view.slow"
  ZERO_CHECK_TIMEOUT=1 WANT="PR #7 の情報を読めません" expect 3 "GitHub の応答が時間内になければ「確かめられない」" check
  rm -f "$F/view.slow"
fi

view ".github/workflows/ci.yml" "risk:C" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" security-reviewer 承認)"
WANT="gate-change-approved ラベルがない" expect 1 "関門のファイルに触るPRは、gate-change-approved がなければ取り込めない" check
# 承認のラベルを付けたイベントと、ブランチへのプッシュの記録（#47・#145）
# ev <アカウント> <時刻> [ラベル] [イベント]：イベント1件の JSON
ev() { jq -nc --arg a "$1" --arg t "$2" --arg l "${3:-owner-approved}" --arg e "${4:-labeled}" \
         '{event: $e, actor: {login: $a}, created_at: $t, label: {name: $l}}'; }
# events <番号> <1ページ目の配列> [2ページ目の配列 ...]：gh api --paginate と同じく、ページの配列を続けて書く
events() { local n="$1"; shift; printf '%s\n' "$@" >"$F/events-$n.json"; }
# ac <種類> <行き先のコミット> <時刻> [ref]：プッシュの記録1件。acts <1ページ目の配列> [...]：$F/activity.json に書く
Z40="0000000000000000000000000000000000000000"
ac() { jq -nc --arg k "$1" --arg a "$2" --arg t "$3" --arg z "$Z40" --arg r "${4:-refs/heads/feat/7-x}" \
         '{activity_type: $k, before: $z, after: $a, timestamp: $t, ref: $r, actor: {login: "taiki510-agent"}}'; }
acts() { printf '%s\n' "$@" >"$F/activity.json"; }
PUSHED="2026-12-01T09:30:00Z"   # 既定の先端（H0）をプッシュした時刻
acts "[$(ac branch_creation "$HOLD" 2026-12-01T09:00:00Z),$(ac push "$H0" "$PUSHED")]"
GATE_AT="2026-12-01T11:30:00Z"  # gate-change-approved を付けた時刻
events 7 "[$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認)"
WANT="セキュリティ のレビュー結果がない" expect 1 "関門のファイルに触るPRは、セキュリティの承認もなければ取り込めない" check
view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" security-reviewer 承認)"
WANT="その後に中身は変わっていない" expect 0 "関門のファイルに触るPRは、ラベルとコード・セキュリティの承認がそろえば取り込める" check
# 関門のPRは、コードとセキュリティの両方に先端の承認を求める（#745 でも緩めない。PR #750 のセキュリティのレビュー）
acts "[$(ac push "$HOLD" 2026-12-01T09:00:00Z),$(ac push "$H0" "$PUSHED")]"
COMMITS='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]' \
  view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$BEFORE" コード 承認 "${HOLD:0:7}")" "$(rv "$BEFORE" security-reviewer 承認 "${HOLD:0:7}")" "$(rv "$AFTER" コード 承認)"
WANT="関門のファイルに触るPRなので、セキュリティ の承認（$BEFORE）に、最後の中身のあるコミット $H のハッシュが要る" \
  expect 1 "#745：関門のPRで、セキュリティの承認の後にコミットを足したら、コードが先端を承認してラベルを付け直しても、取り込めない" check
COMMITS='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]' \
  view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$BEFORE" コード 承認 "${HOLD:0:7}")" "$(rv "$BEFORE" security-reviewer 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 承認)"
WANT="関門のファイルに触るPRなので、コード の承認（$BEFORE）に" \
  expect 1 "#745：関門のPRで、コードの承認の後にコミットを足したら、セキュリティだけが先端を承認しても、取り込めない" check
acts "[$(ac branch_creation "$HOLD" 2026-12-01T09:00:00Z),$(ac push "$H0" "$PUSHED")]"
view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" security-reviewer 承認)"

# #47：gate-change-approved を付けた後にコミットが足されたら、取り込めない（コミットの日時ではなく、プッシュの記録で見る）
acts "[$(ac push "$HOLD" "$PUSHED"),$(ac push "$H0" 2026-12-01T12:00:00Z)]"
WANT="gate-change-approved（$GATE_AT に taiki510-agent が付けた）の後にPRの中身が変わった：付けた後に先端が c0ffee0 に動いた（2026-12-01T12:00:00Z、push）" \
  expect 1 "gate-change-approved を付けた後にコミットが足されたら（コミットの日時が付ける前でも）、取り込めない" check
acts "[$(ac push "$HOLD" "$PUSHED"),$(ac push "$H0" "$GATE_AT")]"
WANT="付けた後に先端が c0ffee0 に動いた" expect 1 "ラベルと同じ秒のプッシュは、ラベルの後とみなして取り込めない" check
acts "[$(ac push "$H0" "$PUSHED"),$(ac force_push "$HOLD" 2026-12-01T12:00:00Z),$(ac force_push "$H0" 2026-12-01T12:05:00Z)]"
WANT="付けた後に先端が 0ddba11 に動いた（2026-12-01T12:00:00Z、force_push）" expect 1 "付けた後に強制プッシュがあれば、同じ先端に戻しても取り込めない" check
acts "[$(ac push "$HOLD" "$PUSHED"),$(ac force_push "$H0" 2026-12-01T11:00:00Z)]"
expect 0 "付ける前の強制プッシュは、付けた時点の先端がいまの先端なら取り込める" check
# 同じ秒に並んだものは、並べ替えた後の最後の1件だけでなく、どれも確かめる（両方の並び順で）
acts "[$(ac push "$H0" "$PUSHED"),$(ac push "$HOLD" "$PUSHED")]"
WANT="いまの中身のあるコミットではない" expect 1 "付ける前の最後のプッシュが同じ秒に並び、最後に並んだものが別の中身なら、取り込めない" check
acts "[$(ac push "$HOLD" "$PUSHED"),$(ac push "$H0" "$PUSHED")]"
WANT="いまの中身のあるコミットではない" expect 1 "付ける前の最後のプッシュが同じ秒に並び、最後でないものが別の中身でも、取り込めない" check
# 別のブランチへのプッシュの記録が混ざっても、このブランチの記録だけで判定する
acts "[$(ac push "$H0" "$PUSHED"),$(ac push "$HOLD" 2026-12-01T12:00:00Z refs/heads/other)]"
WANT="その後に中身は変わっていない" expect 0 "別のブランチへのプッシュの記録は、ラベルの後にあっても数えない" check
events 7 "[$(ev taiki510-agent "$PUSHED" gate-change-approved),$(ev taiki510-agent "$PUSHED" gate-change-approved unlabeled),$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
acts "[$(ac push "$HOLD" 2026-12-01T09:00:00Z),$(ac push "$H0" 2026-12-01T11:00:00Z)]"
expect 0 "コミットを足した後に、ラベルを外して付け直せば取り込める（最後に付けた時刻で見る）" check
events 7 "[$(ev taiki510-agent "$GATE_AT" risk:C)]"
WANT="gate-change-approved を付けた記録がPRのイベントにない" expect 1 "gate-change-approved を付けた記録がなければ取り込めない" check
events 7 "[$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
acts "[$(ac push "$HOLD" "$PUSHED")]"
WANT="PRの先端 c0ffee0 と合いません" expect 3 "プッシュの記録の最後がPRの先端でなければ「確かめられない」" check
acts '[]'
WANT="プッシュの記録の形が想定と違うか、空です" expect 3 "プッシュの記録が空なら「確かめられない」" check
acts '{"message":"Not Found"}'
WANT="プッシュの記録の形が想定と違うか、空です" expect 3 "プッシュの記録が配列でなければ「確かめられない」" check
rm -f "$F/activity.json"
WANT="プッシュの記録を読めません" expect 3 "プッシュの記録を取得できなければ「確かめられない」" check
acts "[$(ac push "$H0" "$PUSHED")]"
CROSS=true view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" security-reviewer 承認)"
WANT="別のリポジトリからのPR" expect 3 "別のリポジトリからのPRは、プッシュの記録を読めないので「確かめられない」" check
# #145：PRが閉じるIssueに付いた gate-change-approved は数えない
echo "gate-change-approved" >"$F/issue-labels.txt"
ISSUE=9 view ".github/workflows/ci.yml" "risk:C" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" security-reviewer 承認)"
WANT="PR に gate-change-approved ラベルがない（PRが閉じるIssueに付いたラベルは数えない）" expect 1 "PRが閉じるIssueの gate-change-approved を流用しても、取り込めない" check
: >"$F/issue-labels.txt"; rm -f "$F/events-7.json"

# 承認の後の、main を取り込むマージコミット：衝突なしの自動マージは数えず、手で衝突を直したものは数える
G init -q --bare -b main "$T/morigin.git"
G clone -q "$T/morigin.git" "$T/m" 2>/dev/null
M="$T/m"
echo 1 >"$M/a.txt"; G -C "$M" add -A; G -C "$M" commit -q -m base; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q -c feat
echo 1 >"$M/b.txt"; G -C "$M" add -A; G -C "$M" commit -q -m feat; c1="$(G -C "$M" rev-parse HEAD)"
G -C "$M" switch -q main; echo 1 >"$M/c.txt"; G -C "$M" add -A; G -C "$M" commit -q -m other; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q feat; G -C "$M" fetch -q origin; G -C "$M" merge -q --no-edit origin/main; m1="$(G -C "$M" rev-parse HEAD)"
export ZERO_GIT_DIR="$M"
COMMITS='[{"oid":"'"$c1"'","committedDate":"'"$C0"'"},{"oid":"'"$m1"'","committedDate":"'"$LATER"'"}]'   view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${c1:0:7}")"
expect 0 "承認したコミットの後に main を衝突なく取り込んだだけなら、取り込める" check
COMMITS='[{"oid":"'"$c1"'","committedDate":"'"$C0"'"},{"oid":"'"$m1"'","committedDate":"'"$LATER"'"}]'   view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "$m1")"
expect 0 "衝突のない main の取り込みの後の先端のハッシュを書いた承認でも、取り込める" check
events 7 "[$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
acts "[$(ac push "$c1" "$PUSHED"),$(ac push "$m1" 2026-12-01T12:00:00Z)]"
COMMITS='[{"oid":"'"$c1"'","committedDate":"'"$C0"'"},{"oid":"'"$m1"'","committedDate":"'"$LATER"'"}]' \
  view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認 "${c1:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${c1:0:7}")"
expect 0 "gate-change-approved の後に main を衝突なく取り込んだだけのプッシュなら、取り込める" check
acts "[$(ac push "$c1" "$PUSHED"),$(ac force_push "$m1" 2026-12-01T12:00:00Z)]"
WANT="付けた後に先端が ${m1:0:7} に動いた（2026-12-01T12:00:00Z、force_push）" expect 1 "main の取り込みでも、強制プッシュなら取り込めない" check
acts "[$(ac push "$m1" 2026-12-01T12:00:00Z)]"
WANT="付けた時点より前のプッシュの記録がない" expect 1 "付けた時点の先端がプッシュの記録から分からなければ、取り込めない" check
# #157：付けた後に、中身のあるコミット y（日時を c1 より前にした）の上で main を衝突なく取り込んだ m3 を、1回でプッシュする。
# gh がコミットを日時の順に [y, c1, m3] と返しても、m3 の次は並び順の c1 ではなく、1つ目の親の y として数える
G -C "$M" switch -q main; echo 1 >"$M/d.txt"; G -C "$M" add -A; G -C "$M" commit -q -m other2; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q -c feat-y "$c1"
echo 1 >"$M/y.txt"; G -C "$M" add -A
GIT_AUTHOR_DATE="2026-11-01T00:00:00Z" GIT_COMMITTER_DATE="2026-11-01T00:00:00Z" G -C "$M" commit -q -m y; y="$(G -C "$M" rev-parse HEAD)"
G -C "$M" fetch -q origin; G -C "$M" merge -q --no-edit origin/main; m3="$(G -C "$M" rev-parse HEAD)"
G -C "$M" switch -q feat
YC='[{"oid":"'"$y"'","committedDate":"2026-11-01T00:00:00Z"},{"oid":"'"$c1"'","committedDate":"'"$C0"'"},{"oid":"'"$m3"'","committedDate":"'"$LATER"'"}]'
acts "[$(ac push "$c1" "$PUSHED"),$(ac push "$m3" 2026-12-01T12:00:00Z)]"
COMMITS="$YC" view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認 "${m3:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${m3:0:7}")"
WANT="付けた時点の先端 ${c1:0:7}（$PUSHED のプッシュ）が、いまの中身のあるコミットではない" \
  expect 1 "gate-change-approved の後に、中身のあるコミットと main の取り込みを1回でプッシュしたら、並び順にかかわらず取り込めない" check
COMMITS="$YC" view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${c1:0:7}")"
WANT="最後の中身のあるコミット ${y:0:7} のハッシュが書かれていない" \
  expect 1 "承認の後に、中身のあるコミットと main の取り込みを足したら、並び順にかかわらず取り込めない（承認のハッシュ照合）" check
COMMITS="$YC" view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${y:0:7}")"
expect 0 "中身のあるコミットを承認した後の、main の衝突なしの取り込みは、並び順にかかわらず数えない" check
# 取り込みの1つ目の親がPRのコミットでない（main のコミット）なら、たどらずに、取り込みそのものを中身のあるコミットとして数える
G -C "$M" switch -q -c feat-z "$(G -C "$M" rev-parse origin/main~1)"
G -C "$M" merge -q --no-ff --no-edit origin/main; m4="$(G -C "$M" rev-parse HEAD)"; z="$(G -C "$M" rev-parse "$m4^1")"
G -C "$M" switch -q feat
COMMITS='[{"oid":"'"$m4"'","committedDate":"'"$LATER"'"}]' view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${z:0:7}")"
WANT="最後の中身のあるコミット ${m4:0:7} のハッシュが書かれていない" \
  expect 1 "main の取り込みの1つ目の親がPRのコミットでなければ、その親のハッシュを書いた承認では取り込めない" check
rm -f "$F/events-7.json" "$F/activity.json"
G -C "$M" switch -q main; echo 2 >"$M/a.txt"; G -C "$M" commit -q -am main-a; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q feat; echo 3 >"$M/a.txt"; G -C "$M" commit -q -am feat-a; c2="$(G -C "$M" rev-parse HEAD)"
G -C "$M" fetch -q origin; G -C "$M" merge -q --no-edit origin/main >/dev/null 2>&1
echo 23 >"$M/a.txt"; G -C "$M" commit -q -am "衝突を直す"; m2="$(G -C "$M" rev-parse HEAD)"
COMMITS='[{"oid":"'"$c2"'","committedDate":"'"$C0"'"},{"oid":"'"$m2"'","committedDate":"'"$LATER"'"}]'   view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${c2:0:7}")"
WANT="ハッシュが書かれていない" expect 1 "承認の後に main との衝突を手で直したら、取り込めない（もう一度見てもらう）" check
events 7 "[$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
acts "[$(ac push "$c2" "$PUSHED"),$(ac push "$m2" 2026-12-01T12:00:00Z)]"
COMMITS='[{"oid":"'"$c2"'","committedDate":"'"$C0"'"},{"oid":"'"$m2"'","committedDate":"'"$LATER"'"}]' \
  view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認 "${m2:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${m2:0:7}")"
WANT="付けた後に先端が ${m2:0:7} に動いた" expect 1 "gate-change-approved の後に main との衝突を手で直したら、承認が新しくても取り込めない（付け直す）" check
rm -f "$F/events-7.json" "$F/activity.json"

# #745：main との衝突を手で直したマージのうち、手で直したところが衝突した文書（docs/ と .md。関門のファイルと構想の写しを
# 除く）の中だけのものは、承認の照合では中身のあるコミットに数えない。gate-change-approved の後の確かめでは今までどおり数える
G init -q --bare -b main "$T/dorigin.git"
G clone -q "$T/dorigin.git" "$T/d" 2>/dev/null
D="$T/d"
mkdir -p "$D/docs" "$D/.claude/agents"
mkdir -p "$D/docs/vision"
for f in docs/x.md docs/y.md README.md .claude/agents/x.md docs/vision/r.md a.txt; do echo base >"$D/$f"; done
G -C "$D" add -A; G -C "$D" commit -q -m base; G -C "$D" push -q origin main 2>/dev/null
G -C "$D" switch -q -c feat
echo feat >"$D/src.txt"; G -C "$D" add -A; G -C "$D" commit -q -m feat; d1="$(G -C "$D" rev-parse HEAD)"
# main と PR の両方が同じファイルを変え、PR が main を取り込むときに衝突させて、手で直す
# conflict_merge <名前> <衝突させるファイル（空白区切り）> [直すときに足すファイル]：d1 から枝を切り、衝突を直したマージのハッシュを出す
conflict_merge() {
  local name="$1" f
  G -C "$D" switch -q main
  for f in $2; do echo "main-$name" >"$D/$f"; done
  G -C "$D" commit -q -am "main-$name"; G -C "$D" push -q origin main 2>/dev/null
  G -C "$D" switch -q -c "$name" "$d1"
  for f in $2; do echo "feat-$name" >"$D/$f"; done
  G -C "$D" commit -q -am "feat-$name"
  G -C "$D" fetch -q origin; G -C "$D" merge -q --no-edit origin/main >/dev/null 2>&1
  for f in $2; do echo "both-$name" >"$D/$f"; done
  [[ -n "${3:-}" ]] && echo "extra-$name" >"$D/$3"
  G -C "$D" add -A; G -C "$D" commit -q -m "衝突を直す（$name）"
  G -C "$D" rev-parse HEAD
}
dm="$(conflict_merge docs-conflict "docs/x.md README.md")"; dc="$(G -C "$D" rev-parse "$dm^1")"
export ZERO_GIT_DIR="$D"
DC='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dc"'","committedDate":"'"$C0"'"},{"oid":"'"$dm"'","committedDate":"'"$LATER"'"}]'
COMMITS="$DC" view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dc:0:7}")"
WANT="最後の中身のあるコミット ${dc:0:7}" expect 0 "#745：承認の後に、手で直したところが文書だけの main との衝突の解消を足しても、再確認なしで取り込める" check
COMMITS="$DC" view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認 "${dc:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${dc:0:7}")" "$(rv "$AFTER" 臨床安全 承認 "${dc:0:7}")"
expect 0 "#745：リスクAでも、文書だけの衝突の解消の後は、3者の再確認なしで取り込める" check
COMMITS="$DC" CROSS=true view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dc:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${dc:0:7}")"
WANT="最後の中身のあるコミット ${dm:0:7} のハッシュが要る" expect 1 "#1060：別のリポジトリからのPRでは、文書だけの衝突の解消も読み飛ばさず、先端の承認を求める" check
# その上に、main を衝突なく取り込んだだけのマージを重ねても、たどって数えない
G -C "$D" switch -q main; echo 1 >"$D/e.txt"; G -C "$D" add -A; G -C "$D" commit -q -m main-e; G -C "$D" push -q origin main 2>/dev/null
G -C "$D" switch -q docs-conflict; G -C "$D" fetch -q origin; G -C "$D" merge -q --no-edit origin/main; dm2="$(G -C "$D" rev-parse HEAD)"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dc"'","committedDate":"'"$C0"'"},{"oid":"'"$dm"'","committedDate":"'"$LATER"'"},{"oid":"'"$dm2"'","committedDate":"'"$LATER"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dc:0:7}")"
expect 0 "#745：文書だけの衝突の解消の上に、main の衝突なしの取り込みを重ねても、承認の後のコミットとして数えない" check
# gate-change-approved を付けた後の、文書だけの衝突の解消は、今までどおり「付けた後に先端が動いた」として止める（付け直す）
events 7 "[$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
acts "[$(ac push "$dc" "$PUSHED"),$(ac push "$dm" 2026-12-01T12:00:00Z)]"
COMMITS="$DC" view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$(rv "$AFTER" コード 承認 "${dc:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${dc:0:7}")"
WANT="付けた後に先端が ${dm:0:7} に動いた" expect 1 "#745：gate-change-approved の後に文書だけの衝突を直しても、ラベルは今までどおり無効（付け直す）" check
events 7 "[$(ev taiki510-agent 2026-12-01T12:30:00Z gate-change-approved)]"
WANT="その後に中身は変わっていない" \
  expect 0 "#745：関門のPRでも、文書だけの衝突の解消の後は、ラベルを付け直せば、コード・セキュリティを起こし直さずに取り込める" check
rm -f "$F/events-7.json" "$F/activity.json"
# 文書 A の衝突を直すついでに、衝突していない文書 B を書き換えたもの（PR #750 のセキュリティのレビュー）
db="$(conflict_merge docs-plus-docs "docs/x.md" docs/y.md)"; dbc="$(G -C "$D" rev-parse "$db^1")"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dbc"'","committedDate":"'"$C0"'"},{"oid":"'"$db"'","committedDate":"'"$LATER"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dbc:0:7}")"
WANT="最後の中身のあるコミット ${db:0:7} のハッシュが書かれていない" \
  expect 1 "#745：文書の衝突の解消のついでに、衝突していない文書を書き換えたマージは、中身のあるコミットとして数える" check
# 衝突のない main の取り込みの中で、文書を書き換えたもの
G -C "$D" switch -q main; echo 1 >"$D/f-$RANDOM.txt"; G -C "$D" add -A; G -C "$D" commit -q -m main-f; G -C "$D" push -q origin main 2>/dev/null
G -C "$D" switch -q -c clean-plus-docs "$d1"; echo cf >"$D/cf.txt"; G -C "$D" add -A; G -C "$D" commit -q -m clean-feat; dnc="$(G -C "$D" rev-parse HEAD)"
G -C "$D" fetch -q origin; G -C "$D" merge -q --no-edit origin/main
echo "1日3回" >"$D/docs/y.md"; G -C "$D" add -A; G -C "$D" commit -q --amend --no-edit; dn="$(G -C "$D" rev-parse HEAD)"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dnc"'","committedDate":"'"$C0"'"},{"oid":"'"$dn"'","committedDate":"'"$LATER"'"}]' \
  view "docs/y.md" "" "$(rv "$AFTER" 設計 承認 "${dnc:0:7}")"
WANT="最後の中身のあるコミット ${dn:0:7} のハッシュを書いた、どの役割の承認もない" \
  expect 1 "#745：衝突のない main の取り込みの中で文書を書き換えたマージは、中身のあるコミットとして数える" check
# 構想の写し（docs/vision/）の衝突を直したもの
dv="$(conflict_merge vision-conflict "docs/vision/r.md")"; dvc="$(G -C "$D" rev-parse "$dv^1")"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dvc"'","committedDate":"'"$C0"'"},{"oid":"'"$dv"'","committedDate":"'"$LATER"'"}]' \
  view "docs/vision/r.md" "" "$(rv "$AFTER" 設計 承認 "${dvc:0:7}")"
WANT="最後の中身のあるコミット ${dv:0:7} のハッシュを書いた設計かコードの承認がない" \
  expect 1 "#745：構想の写し（docs/vision/）の衝突を直したマージは、文書でも中身のあるコミットとして数える" check
# 衝突の解消のついでに、コードを変えたもの
dx="$(conflict_merge docs-plus-code "docs/x.md" a.txt)"; dxc="$(G -C "$D" rev-parse "$dx^1")"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dxc"'","committedDate":"'"$C0"'"},{"oid":"'"$dx"'","committedDate":"'"$LATER"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dxc:0:7}")"
WANT="最後の中身のあるコミット ${dx:0:7} のハッシュが書かれていない" \
  expect 1 "#745：文書の衝突の解消のついでにコードを変えたマージは、中身のあるコミットとして数える（再確認が要る）" check
# コードの衝突を直したもの
dk="$(conflict_merge code-conflict "a.txt")"; dkc="$(G -C "$D" rev-parse "$dk^1")"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dkc"'","committedDate":"'"$C0"'"},{"oid":"'"$dk"'","committedDate":"'"$LATER"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dkc:0:7}")"
WANT="最後の中身のあるコミット ${dk:0:7} のハッシュが書かれていない" \
  expect 1 "#745：コードの衝突を手で直したマージは、今までどおり中身のあるコミットとして数える" check
# 関門のファイルの .md（.claude/agents/ など）の衝突を直したもの
dg="$(conflict_merge gate-md-conflict ".claude/agents/x.md")"; dgc="$(G -C "$D" rev-parse "$dg^1")"
COMMITS='[{"oid":"'"$d1"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$dgc"'","committedDate":"'"$C0"'"},{"oid":"'"$dg"'","committedDate":"'"$LATER"'"}]' \
  view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${dgc:0:7}")"
WANT="最後の中身のあるコミット ${dg:0:7} のハッシュが書かれていない" \
  expect 1 "#745：関門のファイルに当たる .md（.claude/agents/）の衝突を直したマージは、中身のあるコミットとして数える" check
G -C "$D" switch -q feat
export ZERO_GIT_DIR="$M"
export ZERO_GIT_DIR="$T/nogit"

# #280：構想の写し（docs/vision/）は方針の文書でない。owner-approved なしで、設計かコードの承認で取り込める
view "docs/vision/README.md" "" "$(rv "$AFTER" 設計 承認)"
WANT="構想の写しの変更：設計が承認" expect 0 "#280：構想の写し（docs/vision/）だけに触るPRは、owner-approved なしで、設計の承認で取り込める" check
view "docs/vision/README.md" "risk:C" "$(rv "$AFTER" code-reviewer 承認)"
WANT="構想の写しの変更：コードが承認" expect 0 "#280：構想の写しだけに触るPRは、コードの承認でも取り込める" check
view "docs/vision/README.md" "" "$(rv "$AFTER" 臨床安全 承認)"
WANT="構想の写し（docs/vision/）に触っているのに、最後の中身のあるコミット $H のハッシュを書いた設計かコードの承認がない" \
  expect 1 "#280：構想の写しに触るPRは、設計・コード以外の承認だけでは取り込めない" check
view "docs/vision/README.md" "risk:C"
WANT="設計かコードの承認がない" expect 1 "#280：構想の写しに触るPRは、リスクCでも設計かコードの承認がなければ取り込めない" check
COMMITS='[{"oid":"'"$HOLD"'","committedDate":"'"$BEFORE"'"},{"oid":"'"$H0"'","committedDate":"'"$C0"'"}]' \
  view "docs/vision/README.md" "" "$(rv "$AFTER" 設計 承認 "${HOLD:0:7}")"
WANT="設計かコードの承認がない" expect 1 "#280：構想の写しの承認の後にコミットを足したら（承認が前のコミットのハッシュなら）、取り込めない" check
view "docs/vision/README.md,docs/process/authority.md" "" "$(rv "$AFTER" 設計 承認)"
WANT="方針の文書（docs/process/authority.md）に触っているのに owner-approved ラベルがない" \
  expect 1 "#280：構想の写しと一緒に authority.md に触るPRは、owner-approved がなければ取り込めない" check
view "docs/process/authority.md" "risk:B" "$(rv "$AFTER" 設計 承認)"
WANT="方針の文書（docs/process/authority.md）に触っているのに owner-approved ラベルがない" \
  expect 1 "#173：決裁権限（authority.md）に触るPRは、owner-approved がなければ取り込めない" check
view ".claude/hooks/policy-paths.regex" "risk:B,gate-change-approved" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)"
events 7 "[$(ev taiki510-agent "$GATE_AT" gate-change-approved)]"
acts "[$(ac push "$H0" "$PUSHED")]"
WANT="owner-approved ラベルがない" expect 1 "#173：方針の文書の一覧（policy-paths.regex）に触るPRは、関門の承認がそろっても owner-approved がなければ取り込めない" check
# #173：完了の定義は方針の文書から外し、関門のファイルとして扱う（コード・セキュリティの承認と gate-change-approved で取り込める）
view "docs/process/definition-of-done.md" "risk:B,gate-change-approved" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)"
WANT="関門のファイルの変更：gate-change-approved あり" expect 0 "#173：完了の定義だけに触るPRは、owner-approved なしで、コード・セキュリティの承認と gate-change-approved で取り込める" check
view "docs/process/definition-of-done.md" "risk:B" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)"
WANT="関門のファイルに触っているのに gate-change-approved ラベルがない" expect 1 "#173：完了の定義に触るPRは、gate-change-approved がなければ取り込めない" check
view "docs/process/definition-of-done.md" "risk:B,gate-change-approved" "$(rv "$AFTER" 設計 承認)"
WANT="セキュリティ のレビュー結果がない" expect 1 "#173：完了の定義に触るPRは、文書のレビュー1つだけでは取り込めない（コード・セキュリティが要る）" check
rm -f "$F/events-7.json" "$F/activity.json"

# ここから owner-approved の判定。付けた後に方針の文書が変わったかを手元の git で比べるので、本物のコミットを使う（#173）
#   base（main）……… docs/process/authority.md・.claude/hooks/policy-paths.regex・docs/vision/README.md・src/A.cs
#   HOLD ……………… authority.md を書き換える（方針の文書）
#   H0 ………………… authority.md をさらに書き換える（方針の文書）
P="$T/p"
G init -q -b main "$P"
mkdir -p "$P/docs/vision" "$P/docs/process" "$P/.claude/hooks" "$P/src"
echo r0 >"$P/docs/process/authority.md"; echo a0 >"$P/src/A.cs"; echo x0 >"$P/.claude/hooks/policy-paths.regex"; echo v0 >"$P/docs/vision/README.md"
G -C "$P" add -A; G -C "$P" commit -q -m base
G -C "$P" switch -q -c feat
echo r1 >"$P/docs/process/authority.md"; G -C "$P" commit -q -am hold; P_HOLD="$(G -C "$P" rev-parse HEAD)"
echo r2 >"$P/docs/process/authority.md"; G -C "$P" commit -q -am h0; P_H0="$(G -C "$P" rev-parse HEAD)"
SAVE_H0="$H0"; SAVE_HOLD="$HOLD"
H0="$P_H0"; H="${H0:0:7}"; HOLD="$P_HOLD"
export ZERO_GIT_DIR="$P"

# owner-approved を付けたアカウント（#141）
OWN="2026-12-02T03:00:00Z"   # オーナーが付けた時刻（切り替えの後）
acts "[$(ac push "$H0" "$PUSHED")]"
view "docs/process/authority.md" "owner-approved" "$(rv "$AFTER" 設計 承認)"
events 7 "[$(ev taiki510-agent 2026-12-02T01:00:00Z risk:B),$(ev taiki510 "$OWN")]"
WANT="#7 に taiki510 が付けた" expect 0 "方針の文書に触るPRは、taiki510 が付けた owner-approved と承認があれば取り込める" check
events 7 "[$(ev taiki510-agent "$OWN")]"
WANT="付けたのが taiki510-agent" expect 1 "taiki510 以外（taiki510-agent）が付けた owner-approved は、ないものとして取り込めない" check
events 7 "[$(ev taiki510 "$OWN"),$(ev taiki510 "$OWN" owner-approved unlabeled)]" "[$(ev taiki510-agent 2026-12-02T04:00:00Z)]"
WANT="付けたのが taiki510-agent" expect 1 "オーナーが付けた後に外され、別のアカウントが付け直したもの（2ページ目）は、ないものとして取り込めない" check
events 7 "[$(ev taiki510-agent 2026-12-02T04:00:00Z)]" "[$(ev taiki510 2026-12-02T05:00:00Z)]"
expect 0 "最後に付けたのが taiki510 なら（2ページ目にあっても）取り込める" check
events 7 "[$(ev taiki510 2026-12-02T02:05:00Z)]"
WANT="同じアカウントで書いていた時期" expect 1 "切り替え（2026-12-02T02:10Z）より前に taiki510 で付いたものは、エージェントの付与と区別できないので取り込めない" check
events 7 "[$(ev taiki510 "$OWN" gate-change-approved)]"
WANT="付けた記録がイベントにない" expect 1 "ラベルはあるが、owner-approved を付けたイベントがなければ取り込めない" check
events 7 "[$(ev taiki510 not-a-time)]"
WANT="付けた時刻を読めない" expect 1 "付けた時刻の形が読めなければ取り込めない" check
rm -f "$F/events-7.json"
WANT="#7 のイベントを読めません" expect 3 "イベントを取得できなければ「確かめられない」" check
events 7 '{"message":"Not Found"}'
WANT="イベントの形が想定と違います" expect 3 "イベントの形が配列でなければ「確かめられない」" check
: >"$F/events-7.json"
WANT="イベントの形が想定と違います" expect 3 "イベントが空の応答なら「確かめられない」" check
# #145：PRが閉じるIssue（閉じたIssueや別件のIssue）に付いた owner-approved は、オーナーが付けたものでも数えない
echo "owner-approved" >"$F/issue-labels.txt"
events 9 "[$(ev taiki510 "$OWN")]"
ISSUE=9 view "docs/process/authority.md" "" "$(rv "$AFTER" 設計 承認)"
WANT="PR に owner-approved ラベルがない（PRが閉じるIssueに付いたラベルは" expect 1 "別件のIssueの owner-approved を Closes #N で流用しても、取り込めない" check
events 7 "[$(ev taiki510-agent "$OWN")]"
ISSUE=9 view "docs/process/authority.md" "owner-approved" "$(rv "$AFTER" 設計 承認)"
WANT="#7：付けたのが taiki510-agent（$OWN）" expect 1 "PRのラベルを taiki510 以外が付けたなら、閉じるIssueにオーナーが付けていても取り込めない" check
: >"$F/issue-labels.txt"; rm -f "$F/events-9.json"
# #145・#47：owner-approved を付けた後にコミットが足されたら、取り込めない
view "docs/process/authority.md" "owner-approved" "$(rv "$AFTER" 設計 承認)"
events 7 "[$(ev taiki510 "$OWN")]"
acts "[$(ac push "$HOLD" "$PUSHED"),$(ac push "$H0" 2026-12-02T04:00:00Z)]"
WANT="owner-approved（$OWN に taiki510 が付けた）の後に方針の文書が変わった：付けた時点の先端 ${HOLD:0:7} から、いまの先端 $H までに方針の文書が変わった（docs/process/authority.md）" \
  expect 1 "owner-approved を付けた後に方針の文書を変えるコミットが足されたら、取り込めない" check
events 7 "[$(ev taiki510 "$OWN")]" "[$(ev taiki510 2026-12-02T05:00:00Z)]"
WANT="#7 に taiki510 が付けた（2026-12-02T05:00:00Z）、その後に方針の文書は変わっていない" expect 0 "コミットを足した後にオーナーが付け直せば、取り込める" check

# #173：付けた後に足したコミットが方針の文書に触らなければ（レビューの指摘の直し、main との衝突の解消）、ラベルは有効のまま
G -C "$P" switch -q main; echo a-main >"$P/src/A.cs"; G -C "$P" commit -q -am main-a
G -C "$P" switch -q feat; echo a-fix >"$P/src/A.cs"; G -C "$P" commit -q -am fix; P_FIX="$(G -C "$P" rev-parse HEAD)"
G -C "$P" merge -q --no-edit main >/dev/null 2>&1; echo a-both >"$P/src/A.cs"; G -C "$P" commit -q -am "衝突を直す"; P_MERGE="$(G -C "$P" rev-parse HEAD)"
G -C "$P" diff --quiet "$P_H0" "$P_MERGE" -- docs .claude || { echo "試験の準備が想定と違う（方針の文書が変わっている）" >&2; exit 1; }
PC='[{"oid":"'"$P_HOLD"'","committedDate":"'"$C0"'"},{"oid":"'"$P_H0"'","committedDate":"'"$C0"'"},{"oid":"'"$P_FIX"'","committedDate":"'"$LATER"'"},{"oid":"'"$P_MERGE"'","committedDate":"'"$LATER"'"}]'
events 7 "[$(ev taiki510 "$OWN")]"
acts "[$(ac push "$P_H0" "$PUSHED"),$(ac push "$P_FIX" 2026-12-02T04:00:00Z),$(ac push "$P_MERGE" 2026-12-02T04:10:00Z)]"
COMMITS="$PC" view "docs/process/authority.md,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${P_MERGE:0:7}")"
WANT="#7 に taiki510 が付けた（$OWN）、その後に方針の文書は変わっていない" \
  expect 0 "#173：owner-approved の後に、方針の文書に触らないコミット（指摘の直しと、main との衝突を手で直した取り込み）を足しても、取り込める" check
acts "[$(ac push "$P_H0" "$PUSHED"),$(ac force_push "$P_MERGE" 2026-12-02T04:00:00Z)]"
WANT="その後に方針の文書は変わっていない" expect 0 "#173：owner-approved の後の強制プッシュでも、方針の文書が付けた時点と同じなら取り込める" check
COMMITS="$PC" view "docs/process/authority.md,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${P_H0:0:7}")"
WANT="必要な役割（コード）のどの承認にも、最後の中身のあるコミット ${P_MERGE:0:7} のハッシュが書かれていない" \
  expect 1 "#173：owner-approved が有効のままでも、足したコミットへのレビューの承認は要る" check
# 付けた後に、方針の文書（付けた時点では触っていなかった policy-paths.regex）を変えるコミットを足すと、止まる
echo x1 >"$P/.claude/hooks/policy-paths.regex"; G -C "$P" commit -q -am policy; P_POL="$(G -C "$P" rev-parse HEAD)"
PC2="${PC%]},{\"oid\":\"$P_POL\",\"committedDate\":\"$LATER\"}]"
acts "[$(ac push "$P_H0" "$PUSHED"),$(ac push "$P_FIX" 2026-12-02T04:00:00Z),$(ac push "$P_POL" 2026-12-02T04:20:00Z)]"
COMMITS="$PC2" view "docs/process/authority.md,.claude/hooks/policy-paths.regex,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${P_POL:0:7}")"
WANT="までに方針の文書が変わった（.claude/hooks/policy-paths.regex）" \
  expect 1 "#173：owner-approved の後に方針の文書を変えるコミットを足すと、取り込めない" check
# 方針の文書を変えて、また元に戻したなら、付けた時点と同じ中身なので取り込める
G -C "$P" revert --no-edit HEAD >/dev/null; P_REV="$(G -C "$P" rev-parse HEAD)"
acts "[$(ac push "$P_H0" "$PUSHED"),$(ac push "$P_POL" 2026-12-02T04:20:00Z),$(ac push "$P_REV" 2026-12-02T04:30:00Z)]"
COMMITS="${PC2%]},{\"oid\":\"$P_REV\",\"committedDate\":\"$LATER\"}]" view "docs/process/authority.md,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${P_REV:0:7}")"
WANT="その後に方針の文書は変わっていない" expect 0 "#173：付けた後に方針の文書を変えても、付けた時点の中身に戻せば取り込める" check
# #280：owner-approved の後に、構想の写し（docs/vision/。方針の文書でない）だけを変えても、ラベルは有効のまま
G -C "$P" switch -q -c feat-vision "$P_REV"
echo v1 >"$P/docs/vision/README.md"; G -C "$P" commit -q -am vision; P_VIS="$(G -C "$P" rev-parse HEAD)"
G -C "$P" switch -q feat
acts "[$(ac push "$P_H0" "$PUSHED"),$(ac push "$P_VIS" 2026-12-02T04:40:00Z)]"
COMMITS="${PC2%]},{\"oid\":\"$P_REV\",\"committedDate\":\"$LATER\"},{\"oid\":\"$P_VIS\",\"committedDate\":\"$LATER\"}]" \
  view "docs/process/authority.md,docs/vision/README.md,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${P_VIS:0:7}")"
WANT="その後に方針の文書は変わっていない" \
  expect 0 "#280：owner-approved の後に構想の写しだけを変えるコミットを足しても、取り込める（写しは方針の文書でない）" check
# ASCII 以外の文字（日本語名）やタブを含む名前の方針の文書を付けた後に足しても、見落とさない（#177 のレビュー）。
# git の既定（core.quotePath）では "docs/policy-x/\346…" のように引用符で囲まれ、行で照らすと ^docs/policy-x/ に合わない。
# いまの方針の文書は決まった ASCII の名前だけ（#280）なので、フォルダを含む一覧に差し替えた写しの検査で、名前の扱いを確かめる
# （一覧にフォルダを戻したときに、見落としが戻らないように）
ALT="$T/alt"
mkdir -p "$ALT/.claude/hooks" "$ALT/scripts"
cp "$hooks/check-merge-ready.sh" "$ALT/.claude/hooks/"
cp "$hooks/../../scripts/protected-paths.regex" "$hooks/../../scripts/ci-select-jobs.sh" "$ALT/scripts/"
printf '%s\n' '^(docs/process/authority\.md$|\.claude/hooks/policy-paths\.regex$|docs/policy-x/)' >"$ALT/.claude/hooks/policy-paths.regex"
G -C "$P" switch -q -c feat-jp "$P_REV"
mkdir -p "$P/docs/policy-x"; echo x >"$P/docs/policy-x/方針.md"; G -C "$P" add -A; G -C "$P" commit -q -m jp; P_JP="$(G -C "$P" rev-parse HEAD)"
G -C "$P" switch -q -c feat-tab "$P_REV"
mkdir -p "$P/docs/policy-x"; echo x >"$P/docs/policy-x/a	b.md"; G -C "$P" add -A; G -C "$P" commit -q -m tab; P_TAB="$(G -C "$P" rev-parse HEAD)"
G -C "$P" switch -q -c feat-nl "$P_REV"
mkdir -p "$P/docs/policy-x"; echo x >"$P/docs/policy-x/a
b.md"; G -C "$P" add -A; G -C "$P" commit -q -m nl; P_NL="$(G -C "$P" rev-parse HEAD)"
G -C "$P" switch -q feat
for pair in "$P_JP|日本語の名前" "$P_TAB|タブを含む名前" "$P_NL|改行を含む名前"; do
  tip="${pair%%|*}"
  acts "[$(ac push "$P_H0" "$PUSHED"),$(ac push "$tip" 2026-12-02T04:40:00Z)]"
  COMMITS="${PC2%]},{\"oid\":\"$P_REV\",\"committedDate\":\"$LATER\"},{\"oid\":\"$tip\",\"committedDate\":\"$LATER\"}]" \
    view "docs/process/authority.md,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${tip:0:7}")"
  WANT="までに方針の文書が変わった（docs/policy-x/" expect 1 "#173：owner-approved の後に、${pair#*|}の方針の文書を足すと、取り込めない（フォルダを含む一覧の写しで）" "$ALT/.claude/hooks/check-merge-ready.sh" 7
done
COMMITS="${PC2%]},{\"oid\":\"$P_REV\",\"committedDate\":\"$LATER\"}]" view "docs/process/authority.md,src/A.cs" "owner-approved" "$(rv "$LATER" コード 承認 "${P_REV:0:7}")"
# 付けた時点の先端が同じ秒に2つ並び、どちらかがいまと方針の文書が違えば、止める（どちらが先端か決められない）
acts "[$(ac push "$P_HOLD" "$PUSHED"),$(ac push "$P_H0" "$PUSHED"),$(ac push "$P_REV" 2026-12-02T04:30:00Z)]"
WANT="付けた時点の先端 ${P_HOLD:0:7} から" expect 1 "#173：付けた時点の先端が同じ秒に並び、どれかの方針の文書がいまと違えば、取り込めない" check
# 付けた時点の先端を手元の git で読めなければ、止める
acts "[$(ac push "$SAVE_HOLD" "$PUSHED"),$(ac push "$P_REV" 2026-12-02T04:30:00Z)]"
WANT="付けた時点の先端 ${SAVE_HOLD:0:7} を手元の git で読めない" expect 1 "#173：付けた時点の先端を手元で読めなければ、取り込めない" check
acts "[$(ac push "$P_REV" 2026-12-02T04:30:00Z)]"
WANT="付けた時点より前のプッシュの記録がない" expect 1 "#173：付けた時点より前のプッシュの記録がなければ、取り込めない" check
rm -f "$F/events-7.json" "$F/activity.json"
H0="$SAVE_H0"; H="${H0:0:7}"; HOLD="$SAVE_HOLD"
export ZERO_GIT_DIR="$T/nogit"

view "docs/research/x.md" ""
WANT="どの役割の承認もない" expect 1 "調査報告のPRは、どの役割の承認もなければ取り込めない" check
view "docs/research/x.md" "" "$(rv "$AFTER" clinical-safety-reviewer 承認)"
expect 0 "調査報告のPRは、どれか1つの役割の承認があれば取り込める" check

echo "risk:A" >"$F/issue-labels.txt"
ISSUE=9 view "src/A.cs" "" "$(rv "$AFTER" コード 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "閉じるIssueがリスクAなら、セキュリティと臨床安全の承認もなければ取り込めない" check
ISSUE=9 view "src/A.cs" "" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)" "$(rv "$AFTER" 臨床安全 承認)"
expect 0 "リスクAは、3者の承認がそろえば取り込める" check
# 設計メモ・受入テストのPRは、実装のチケットを閉じずに「Refs #N」で参照する（#170）。参照先のリスクAは厳しい側として当てる。
# ただし文書（docs/ と .md）だけに触るPRには当てない（#745）。受入テスト（試験のコード）のPRには今までどおり当てる
BODY=$'## 関連チケット\n\nRefs #9' view "tests/A.cs" "" "$(rv "$AFTER" コード 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "#170：Refs #N のIssueがリスクAなら、受入テストのPRもリスクAとして3者の承認がなければ取り込めない" check
BODY=$'## 関連チケット\n\nRefs #9' view "docs/specs/x.md" "" "$(rv "$AFTER" 設計 承認)"
WANT="文書のレビュー：設計 が承認" expect 0 "#745：Refs #N のIssueがリスクAでも、文書だけのPR（設計メモ）は3役割を求めず、どれか1つの承認で取り込める" check
BODY="Refs #9" view "docs/specs/x.md,README.md" "" "$(rv "$AFTER" clinical-safety-reviewer 承認)"
WANT="リスクB" expect 0 "#745：docs/ と .md だけに触るPRは、Refs #N のリスクAを数えず（リスクB）、臨床安全の1つの承認で取り込める" check
BODY="Refs #9" view "docs/specs/x.md" ""
WANT="どの役割の承認もない" expect 1 "#745：Refs #N のリスクAを数えない文書だけのPRも、どの役割の承認もなければ取り込めない" check
BODY="Refs #9" view "docs/specs/x.md,src/A.cs" "" "$(rv "$AFTER" コード 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "#745：文書とコードに触るPRには、Refs #N のリスクAを今までどおり当てる" check
ISSUE=9 view "docs/specs/x.md" "" "$(rv "$AFTER" 設計 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "#745：文書だけのPRでも、閉じるIssueがリスクAなら、今までどおり3者の承認がなければ取り込めない" check
view "docs/specs/x.md" "risk:A" "$(rv "$AFTER" 設計 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "#745：文書だけのPRでも、PR自身がリスクAなら、今までどおり3者の承認がなければ取り込めない" check
BODY="Refs: #9" view "tests/A.cs" "" "$(rv "$AFTER" コード 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "Refs: #N（コロンつき）でも、受入テストのPRにリスクAを当てる" check
BODY="実装はrefs #9 で参照" view "tests/A.cs" "" "$(rv "$AFTER" コード 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "日本語の直後の小文字の refs #N でも、リスクAを当てる" check
BODY="Refs #9" view "tests/A.cs" "" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)" "$(rv "$AFTER" 臨床安全 承認)"
expect 0 "Refs #N のIssueがリスクAでも、3者の承認がそろえば取り込める" check
BODY="Prefs #9" view "tests/A.cs" "" "$(rv "$AFTER" コード 承認)"
expect 0 "単語の途中の refs（Prefs #9）は Refs と読まない" check
touch "$F/issue.fail"
BODY="Refs #9" view "tests/A.cs" "" "$(rv "$AFTER" コード 承認)"
WANT="Refs #9 のIssueのラベルを読めません" expect 3 "Refs #N のIssueのラベルを読めなければ「確かめられない」" check
rm -f "$F/issue.fail"
echo "risk:C" >"$F/issue-labels.txt"
CROSS=true ISSUE=9 view "src/A.cs" ""
WANT="コード のレビュー結果がない" expect 1 "ADR-0061：別のリポジトリからのPRでは、閉じるIssueの risk:C で区分を緩めない" check
# #1060：別のリポジトリからのPRには、触ったファイルやリスクによらず、コードとセキュリティの承認を求める
for f in src/A.cs docs/research/x.md docs/status/STATUS.md docs/vision/README.md README.md; do
  for risk in risk:B risk:C ""; do
    CROSS=true view "$f" "$risk" "$(rv "$AFTER" コード 承認)"
    WANT="セキュリティ のレビュー結果がない" expect 1 "#1060：別のリポジトリからのPRは、セキュリティの承認がなければ取り込めない（$f、${risk:-ラベルなし}）" check
    CROSS=true view "$f" "$risk" "$(rv "$AFTER" セキュリティ 承認)" "$(rv "$AFTER" 設計 承認)"
    WANT="コード のレビュー結果がない" expect 1 "#1060：別のリポジトリからのPRは、コードの承認がなければ取り込めない（$f、${risk:-ラベルなし}）" check
  done
done
CROSS=true view "docs/research/x.md" "risk:C" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)"
expect 0 "#1060：別のリポジトリからのPRも、コードとセキュリティが先端を承認すれば取り込める" check
CROSS=true view "src/A.cs" "risk:A" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)"
WANT="臨床安全 のレビュー結果がない" expect 1 "#1060：別のリポジトリからのリスクAのPRには、今までどおり臨床安全の承認も要る" check
CROSS=true ASSOC=CONTRIBUTOR view "docs/research/x.md" "" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" セキュリティ 承認)"
WANT="コード のレビュー結果がない" expect 1 "#1060：別のリポジトリからのPRに、出した本人（共同作業者でない）が書いた承認は数えない" check
COMMITS="$HC" CROSS=true view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認 "${HOLD:0:7}")" "$(rv "$AFTER" セキュリティ 承認 "${HOLD:0:7}")" "$(rv "$LATER" コード 承認)"
WANT="別のリポジトリからのPRなので、セキュリティ の承認（$AFTER）に、最後の中身のあるコミット $H のハッシュが要る" \
  expect 1 "#1060：別のリポジトリからのPRで、承認の後にコミットが足されたら、コードとセキュリティの両方が先端を見るまで取り込めない" check
view "docs/status/STATUS.md" "risk:C"
jq 'del(.isCrossRepository)' "$F/view.json" >"$F/view.tmp" && mv "$F/view.tmp" "$F/view.json"
WANT="セキュリティ のレビュー結果がない" expect 1 "#1060：どのリポジトリからのPRか分からなければ、別のリポジトリからのPRと同じに扱う" check
view "docs/status/STATUS.md" "risk:C"
expect 0 "#1060：同じリポジトリのPRの決まりは変わらない（リスクCの記録だけのPRは、承認なしで取り込める）" check
ISSUE=9 view "src/A.cs" ""
expect 0 "同じリポジトリのPRでは、閉じるIssueの risk:C を今までどおり区分に使う" check
BODY="Refs #9" view "src/A.cs" ""
WANT="コード のレビュー結果がない" expect 1 "Refs #N のIssueのリスクCは当てない（Refs で区分を緩められない）" check
echo "gate-change-approved" >"$F/issue-labels.txt"
BODY="Refs #9" view ".github/workflows/ci.yml" "" "$(rv "$AFTER" コード 承認)" "$(rv "$AFTER" security-reviewer 承認)"
WANT="関門のファイルに触っているのに gate-change-approved ラベルがない" expect 1 "Refs #N のIssueの gate-change-approved は数えない" check
: >"$F/issue-labels.txt"

view "docs/status/STATUS.md" "risk:C"
expect 0 "リスクCで記録だけのPRは、レビューなしで取り込める" check
AUTHOR="app/dependabot" view "web/package.json,web/package-lock.json" ""
WANT="保守 のレビュー結果がない" expect 1 "Dependabot のPRは、保守の承認がなければ取り込めない" check
AUTHOR="app/dependabot" view "web/package.json,web/package-lock.json" "" "$(rv "$AFTER" 保守 承認)" "$(rv "$AFTER" コード 承認)"
expect 0 "Dependabot のPRは、保守とコードの承認があれば取り込める" check

touch "$F/view.fail"
expect 3 "PRの情報を読めなければ「確かめられない」" check
rm -f "$F/view.fail"
fi   # 古い bash でなければ（check-merge-ready.sh の試験の終わり）

echo "== guard-pm-actions.sh"
G init -q --bare -b main "$T/origin.git"
G clone -q "$T/origin.git" "$T/repo" 2>/dev/null
R="$T/repo"
G -C "$R" commit -q --allow-empty -m init && G -C "$R" push -q origin main 2>/dev/null
mkdir -p "$T/elsewhere"
hook() { # hook <コマンド>（フックに渡す作業フォルダは HOOK_CWD、既定は $R）
  jq -n --arg c "$1" --arg cwd "${HOOK_CWD:-$R}" '{tool_name: "Bash", tool_input: {command: $c}, cwd: $cwd}' | "$hooks/guard-pm-actions.sh"
}
expect 0 "関係のないコマンドはそのまま通す" hook "ls -la && git status"
# #232：取り込みもプッシュもないコマンド（取り込みとプッシュの一覧が空）で落ちない。macOS の bash 3.2 では、
# set -u のもとで空の配列を "${a[@]}" と展開すると落ち、読み取りだけの gh pr list まで止めていた
expect 0 "#232：読み取りだけの gh pr list（mergedAt を含む）は通す" hook "gh pr list --state merged --json number,mergedAt --limit 5"
expect 0 "#232：git push の語を含むが、プッシュしないコマンド（git log の push）は通す" hook "git log --oneline -1 --grep push"

# PR 7 は取り込める、PR 8 はレビューがない
view "src/A.cs" "risk:B" "$(rv "$AFTER" コード 承認)"
OUT=view-8.json view "src/A.cs" "risk:B"
merge_ok "取り込める PR の gh pr merge は通す" hook "gh pr merge 7 --squash --delete-branch"
merge_ok "リダイレクトやパイプが続いても、取り込める PR なら通す" hook "gh pr merge 7 --squash --delete-branch 2>&1 | tail -3"
WANT="PR #8 はまだ取り込めません" expect 2 "取り込めない PR の gh pr merge は止める" hook "gh pr merge 8 --squash --delete-branch"
WANT="PR番号がない" expect 2 "番号のない gh pr merge は止める" hook "gh pr merge --squash"
WANT="1件ずつ" expect 2 "1回のコマンドに gh pr merge が2つ（&& でつなぐ）あれば止める" \
  hook "gh pr merge 7 --squash --delete-branch && gh pr merge 8 --squash --delete-branch"
WANT="1件ずつ" expect 2 "1回のコマンドに gh pr merge が2つ（改行で並べる）あれば止める" \
  hook $'gh pr merge 7 --squash\ngh pr merge 8 --squash'
WANT="PR #8 はまだ取り込めません" expect 2 "オプションの値に数字があっても、実際に取り込む PR（8）を確かめる" \
  hook 'gh pr merge --squash --subject "fix 7 things" 8'
WANT="2つ以上" expect 2 "引用符のないオプションの値と PR番号が並んで決められなければ止める" \
  hook "gh pr merge --squash --subject fix 7 8"
WANT="PR番号がない" expect 2 "オプションの値だけに数字がある（取り込むのは今のブランチの PR）なら止める" \
  hook "gh pr merge --squash --subject 7"
WANT="変数" expect 2 "PR番号が変数なら止める" hook 'gh pr merge "$n" --squash'
WANT="PR番号がない" expect 2 "# から後ろは注釈なので、gh pr merge #7 は番号のない取り込みとして止める" hook "gh pr merge #7 --squash"
WANT="PR #8 はまだ取り込めません" expect 2 "bash -c の中の gh pr merge も確かめる" hook "bash -c 'gh pr merge 8 --squash'"
expect 0 "PRのコメントの本文に書いた gh pr merge は、取り込みとみなさない" hook 'gh pr comment 8 --body "gh pr merge 8 は承認の後で"'
expect 0 "ヒアドキュメントの本文に書いた gh pr merge は、取り込みとみなさない" \
  hook $'cat >/tmp/memo.md <<\'EOF\'\ngh pr merge 8 --squash\nEOF\necho ok'
WANT="PR #8 はまだ取り込めません" expect 2 "ヒアドキュメントの後ろの gh pr merge は確かめる" \
  hook $'gh pr comment 8 --body "$(cat <<\'EOF\'\n取り込みます\nEOF\n)" && gh pr merge 8 --squash'
# シェルの予約語の後ろ、パスで呼んだ gh、xargs、行の継続
WANT="変数" expect 2 "for … do の中の gh pr merge（2件をまとめて取り込む）は止める" \
  hook 'for pr in 7 8; do gh pr merge $pr --squash --delete-branch; done'
WANT="PR #8 はまだ取り込めません" expect 2 "for … do の中の gh pr merge（数字1件）も確かめる" \
  hook 'for pr in 8; do gh pr merge 8 --squash; done'
WANT="PR #8 はまだ取り込めません" expect 2 "if … then の中の gh pr merge も確かめる" hook "if true; then gh pr merge 8 --squash; fi"
WANT="PR #8 はまだ取り込めません" expect 2 "else の後ろの gh pr merge も確かめる" hook "if false; then :; else gh pr merge 8 --squash; fi"
WANT="PR #8 はまだ取り込めません" expect 2 "{ } で囲んだ gh pr merge も確かめる" hook "{ gh pr merge 8 --squash; }"
WANT="PR #8 はまだ取り込めません" expect 2 "! を前に置いた gh pr merge も確かめる" hook "! gh pr merge 8"
WANT="PR #8 はまだ取り込めません" expect 2 "while … do の中の gh pr merge も確かめる" hook "while true; do gh pr merge 8 --squash; break; done"
WANT="PR #8 はまだ取り込めません" expect 2 "case の枝の gh pr merge も確かめる" hook 'case x in x) gh pr merge 8 --squash;; esac'
WANT="PR #8 はまだ取り込めません" expect 2 "until … do の中の gh pr merge も確かめる" hook "until false; do gh pr merge 8; done"
merge_ok "if … then の中でも、取り込める PR なら通す" hook "if true; then gh pr merge 7 --squash; fi"
WANT="PR #8 はまだ取り込めません" expect 2 "パスで呼んだ gh（/usr/bin/gh pr merge）も確かめる" hook "/usr/bin/gh pr merge 8 --squash"
WANT="書き方を確かめられません" expect 2 "xargs gh pr merge は、番号を確かめられないので止める" hook "echo 7 | xargs gh pr merge --squash"
WANT="書き方を確かめられません" expect 2 "xargs -n1 gh pr merge も止める" hook "printf '7 8' | xargs -n1 gh pr merge"
WANT="PR #8 はまだ取り込めません" expect 2 "行の継続（\\ と改行）で折り返した gh pr merge も確かめる" \
  hook $'gh pr merge 8 \\\n  --squash --delete-branch'
merge_ok "行の継続で折り返しても、取り込める PR なら通す（改行を引数と取り違えない）" \
  hook $'gh pr merge 7 \\\n  --squash --delete-branch'
expect 0 "gh pr の別の操作（view）は、語に merge があっても通す" hook "gh pr view 8 --json mergeable"
# コマンド置換（$( … ) と ` … `）の中身も同じに見る。二重引用符の中のものも
WANT="PR #8 はまだ取り込めません" expect 2 "引用符なしの x=\$(gh pr merge 8) も確かめる" hook 'x=$(gh pr merge 8)'
WANT="PR #8 はまだ取り込めません" expect 2 "二重引用符の中のコマンド置換 out=\"\$(gh pr merge 8 …)\" も確かめる" \
  hook 'out="$(gh pr merge 8 --squash 2>&1)"; echo "$out"'
WANT="PR #8 はまだ取り込めません" expect 2 "echo \"…\$(gh pr merge 8)\" のように文の中に置いたものも確かめる" \
  hook 'echo "結果: $(gh pr merge 8 --squash)"'
WANT="PR #8 はまだ取り込めません" expect 2 "バッククオートの x=\`gh pr merge 8\` も確かめる" hook 'x=`gh pr merge 8`'
WANT="PR #8 はまだ取り込めません" expect 2 "echo \`gh pr merge 8\` も確かめる" hook 'echo `gh pr merge 8`'
WANT="PR #8 はまだ取り込めません" expect 2 "二重引用符の中のバッククオートも確かめる" hook 'echo "結果: `gh pr merge 8`"'
WANT="PR #8 はまだ取り込めません" expect 2 "入れ子のコマンド置換の中も確かめる" hook 'echo "$(echo "$(gh pr merge 8)")"'
WANT="PR #8 はまだ取り込めません" expect 2 "コマンド置換の中で引用符付きの引数があっても確かめる" \
  hook 'out="$(gh pr merge 8 --squash --subject "fix (x)")"'
WANT="PR #8 はまだ取り込めません" expect 2 "PRの本文に \`gh pr merge 8\` と書いても、二重引用符の中のバッククオートは実行されるので確かめる" \
  hook 'gh pr comment 8 --body "次は `gh pr merge 8` で取り込む"'
merge_ok "コマンド置換の中でも、取り込める PR なら通す" hook 'out="$(gh pr merge 7 --squash --delete-branch 2>&1)"; echo "$out"'
merge_ok "入れ子のコマンド置換の1件を2件と数えない" hook 'echo "$(echo "$(gh pr merge 7)")"'
expect 0 "一重引用符の中のバッククオートはコマンドではないので通す" hook "gh pr comment 8 --body '次は \`gh pr merge 8\` で取り込む'"
expect 0 "\$(cat <<'EOF' … EOF) で渡した本文の gh pr merge は、取り込みとみなさない" \
  hook $'gh pr comment 8 --body "$(cat <<\'EOF\'\n`gh pr merge 8` は承認の後で\nEOF\n)"'
WANT="1件ずつ" expect 2 "コマンド置換の中と外に gh pr merge が1件ずつあれば2件として止める" \
  hook 'x="$(gh pr merge 7)"; gh pr merge 8'
# 区切りを引用符で囲まないヒアドキュメント（<<EOF）の本文では、bash がコマンド置換を実行する
WANT="PR #8 はまだ取り込めません" expect 2 "<<EOF の本文のバッククオート \`gh pr merge 8\` も確かめる" \
  hook $'gh pr comment 12 --body-file - <<EOF\nmemo: `gh pr merge 8`\nEOF'
WANT="PR #8 はまだ取り込めません" expect 2 "<<EOF の本文の \$(gh pr merge 8) も確かめる" \
  hook $'gh pr comment 12 --body-file - <<EOF\nmemo: $(gh pr merge 8)\nEOF'
WANT="PR #8 はまだ取り込めません" expect 2 "--body \"\$(cat <<EOF … EOF)\" の本文のバッククオートも確かめる" \
  hook $'gh pr comment 12 --body "$(cat <<EOF\nnote: `gh pr merge 8`\nEOF\n)"'
WANT="PR #8 はまだ取り込めません" expect 2 "<<-EOF（行頭のタブを除く）の本文のコマンド置換も確かめる" \
  hook $'cat <<-EOF\n\tmemo: $(gh pr merge 8)\n\tEOF\necho ok'
WANT="PR #8 はまだ取り込めません" expect 2 "<<EOF の本文の、二重引用符の中に見えるコマンド置換も確かめる（本文の \" は引用符ではない）" \
  hook $'cat <<EOF\nmemo: "$(gh pr merge 8)"\nEOF'
WANT="PR #8 はまだ取り込めません" expect 2 "<<EOF のヒアドキュメントの後ろの gh pr merge も確かめる" \
  hook $'cat >/tmp/memo.md <<EOF\n取り込みます\nEOF\ngh pr merge 8 --squash'
WANT="1件ずつ" expect 2 "<<EOF の本文と外に gh pr merge が1件ずつあれば2件として止める" \
  hook $'cat <<EOF\n$(gh pr merge 7)\nEOF\ngh pr merge 8'
merge_ok "<<EOF の本文でも、取り込める PR のコマンド置換なら通す" hook $'cat <<EOF\n$(gh pr merge 7 --squash)\nEOF'
expect 0 "<<EOF の本文にそのまま書いた gh pr merge（置換でないもの）は、取り込みとみなさない" \
  hook $'gh pr comment 12 --body-file - <<EOF\ngh pr merge 8 は承認の後で\nEOF'
expect 0 "<<EOF の本文の \\\$( と \\\` は置換にならないので通す" \
  hook $'cat <<EOF\nmemo: \\$(gh pr merge 8) \\`gh pr merge 8\\`\nEOF'
expect 0 "<<'EOF' の本文のコマンド置換は実行されないので通す" \
  hook $'gh pr comment 12 --body-file - <<\'EOF\'\nmemo: `gh pr merge 8` $(gh pr merge 8)\nEOF'
expect 0 "<<\"EOF\" の本文のコマンド置換は実行されないので通す" \
  hook $'cat <<"EOF"\nmemo: $(gh pr merge 8)\nEOF'
expect 0 "<<\\EOF の本文のコマンド置換は実行されないので通す" \
  hook $'cat <<\\EOF\nmemo: $(gh pr merge 8)\nEOF'
WANT="書き方を確かめられません" expect 2 "引用符の中の <<EOF（ヒアドキュメントではない）の後ろの行を読み飛ばさない" \
  hook $'echo \'a <<EOF\'\ngh pr merge 8'
WANT="書き方を確かめられません" expect 2 "注釈の中の <<EOF の後ろの行を読み飛ばさない" \
  hook $'echo a # <<EOF\ngh pr merge 8'
# #232：引用符の中の "… <<EOF" は、区切りが閉じる " まで食うので、後ろが閉じていない引用符に見える。後ろの gh pr merge・
# git push を見落とさないよう、閉じていない引用符があれば、元の文字列の語の並びで止める（前は取り込めない PR 8 でも通っていた）
WANT="書き方を確かめられません（閉じていない引用符" expect 2 "#232：1行だけのコマンドの引用符の中の <<EOF の後ろの gh pr merge 8 を見落とさない" \
  hook 'git commit --allow-empty -q -m "use <<EOF" && gh pr merge 8'
WANT="書き方を確かめられません（閉じていない引用符" expect 2 "#232：引用符の中の <<EOF の後ろの git push origin main を見落とさない" \
  hook 'echo "a <<EOF" && git push origin main'
WANT="書き方を確かめられません（閉じていない引用符" expect 2 "#232：閉じていない引用符の前の gh pr merge 8 も止める" \
  hook 'gh pr merge 8 --subject "unterminated'
expect 0 "#232：閉じていない引用符があっても、gh pr merge・git push の語の並びがなければ通す" hook 'echo "use <<EOF" && gh pr view 8 --json mergeable'
# 二重引用符の中の \ は、bash と同じく $ ` " \ の前では外す（bash -c の中を正しく見るため）
WANT="PR #8 はまだ取り込めません" expect 2 "bash -c \"echo \\\`gh pr merge 8\\\`\" も確かめる" hook 'bash -c "echo \`gh pr merge 8\`"'
# 置換の中の case の枝の ) は、置換の終わりと取り違えうるので、元の文字列を受け皿にかける
WANT="書き方を確かめられません" expect 2 "二重引用符の中の \$(case … in a) gh pr merge 8;; esac) は止める" \
  hook 'echo "$(case a in a) gh pr merge 8;; esac)"'
rm -f "$F/view-8.json"

mkdir -p "$R/docs/status" "$R/src"
echo x >"$R/docs/status/STATUS.md"; G -C "$R" add -A; G -C "$R" commit -q -m status
expect 0 "main への記録だけのプッシュは通す" hook "git push origin main"
HOOK_CWD="$T/elsewhere" expect 0 "別のフォルダから git -C で main への記録だけのプッシュは通す" hook "git -C '$R' push origin main"
echo x >"$R/src/A.cs"; G -C "$R" add -A; G -C "$R" commit -q -m code
WANT="src/A.cs" expect 2 "main へのコードのプッシュは止める" hook "git push"
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "別のフォルダから git -C <パス> push origin main でも止める" hook "git -C '$R' push origin main"
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "別のフォルダから git -C <パス> push（送り先の指定なし）でも止める" hook "git -C $R push"
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "cd <パス> && git push でも、cd の先で確かめて止める" hook "cd $R && git push"
WANT="src/A.cs" expect 2 "git -c <設定> push でも止める" hook "git -c push.default=simple push origin main"
WANT="src/A.cs" expect 2 "環境変数を前に置いた git push でも止める" hook "GIT_TRACE=0 git push"
WANT="確かめられません" expect 2 "cd の先が変数で決められなければ止める" hook 'cd "$REPO" && git push'
WANT="確かめられません" expect 2 "送り先が変数で決められなければ止める" hook 'git push origin "$BRANCH"'
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "if … then の中の git -C <パス> push origin main も止める" \
  hook "if true; then git -C '$R' push origin main; fi"
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "for … do の中の git -C <パス> push も止める" \
  hook "for r in a; do git -C '$R' push origin main; done"
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "{ } で囲んだ git -C <パス> push も止める" hook "{ git -C '$R' push origin main; }"
WANT="src/A.cs" expect 2 "パスで呼んだ git（/usr/bin/git push）も止める" hook "/usr/bin/git push origin main"
WANT="書き方を確かめられません" expect 2 "xargs git push は止める" hook "echo origin | xargs git push"
WANT="src/A.cs" expect 2 "行の継続で折り返した git push も止める" hook $'git \\\npush origin main'
WANT="src/A.cs" expect 2 "行の継続で折り返した git push（送り先の指定なし、main にいる）も止める" hook $'git push \\\n  -q'
expect 0 "コミットのメッセージに push と書いた git commit は、プッシュとみなさない" hook "git commit --allow-empty -m push -q"
WANT="src/A.cs" expect 2 "二重引用符の中のコマンド置換 out=\"\$(git push …)\" も止める" hook 'out="$(git push origin main 2>&1)"; echo "$out"'
WANT="src/A.cs" expect 2 "バッククオートの r=\`git push origin main\` も止める" hook 'r=`git push origin main`'
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "cd <パス> の後ろのコマンド置換の git push も、cd の先で確かめて止める" \
  hook "cd $R && out=\"\$(git push 2>&1)\""
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "コマンド置換の中の cd <パス> && git push も止める" hook "out=\"\$(cd $R && git push)\""
HOOK_CWD="$T/elsewhere" WANT="（$T/elsewhere）" expect 2 "コマンド置換の中の cd は外に効かない（後ろの git push は元のフォルダで見る）" \
  hook "x=\"\$(cd $R && pwd)\"; git push origin main"
HOOK_CWD="$T/elsewhere" WANT="src/A.cs" expect 2 "cd <パス> の後ろの <<EOF の本文の git push も、cd の先で確かめて止める" \
  hook "cd $R && cat <<EOF"$'\n$(git push 2>&1)\nEOF'
WANT="書き方を確かめられません" expect 2 "二重引用符の中の \$(case … esac) の後ろの git push は止める" \
  hook 'echo "$(case a in a) git push origin main;; esac)"'

G -C "$R" switch -q -c feat/1-x
echo y >"$R/src/B.cs"; G -C "$R" add -A; G -C "$R" commit -q -m code
expect 0 "作業ブランチのプッシュは通す" hook "git push -u origin HEAD"
expect 0 "#232：作業ブランチで引数のない git push は通す（引数の一覧が空でも落ちない）" hook "git push"
HOOK_CWD="$T/elsewhere" expect 0 "別のフォルダから git -C で作業ブランチをプッシュするのは通す" hook "git -C $R push -u origin feat/1-x"
WANT="src/B.cs" expect 2 "作業ブランチから main を指定したプッシュは止める" hook "git push origin HEAD:main"
WANT="src/B.cs" expect 2 "作業ブランチから refs/heads/main を指定したプッシュは止める" hook "git push origin HEAD:refs/heads/main"
WANT="強制プッシュ" expect 2 "作業ブランチから +HEAD:main（強制）を指定したプッシュは止める" hook "git push origin +HEAD:main"
WANT="src/B.cs" expect 2 "ブランチ名:main を指定したプッシュは止める" hook "git push origin feat/1-x:main"
WANT="強制プッシュ" expect 2 "作業ブランチにいても、+main（手元の main を強制で送る）は止める" hook "git push origin +main"
WANT="src/A.cs" expect 2 "作業ブランチにいても、refs/heads/main を送るのは止める" hook "git push origin refs/heads/main"
WANT="src/A.cs" expect 2 "作業ブランチにいても、--all は main を含むので止める" hook "git push --all origin"
WANT="main を消す" expect 2 "main を消すプッシュは止める" hook "git push origin :main"
WANT="強制プッシュ" expect 2 "--force-with-lease で main に送るのは止める" hook "git push --force-with-lease origin feat/1-x:main"
WANT="強制プッシュ" expect 2 "--force で main に送るのは止める" hook "git push --force origin feat/1-x:main"
WANT="強制プッシュ" expect 2 "-uf のようにまとめた -f で main に送るのは止める" hook "git push -uf origin feat/1-x:main"
expect 0 "作業ブランチへの --force-with-lease は通す" hook "git push --force-with-lease origin feat/1-x"
WANT="src/B.cs" expect 2 "コマンド置換の中で作業ブランチから HEAD:main に送るのは止める" hook 'out="$(git push origin HEAD:main 2>&1)"; echo "$out"'
WANT="src/B.cs" expect 2 "バッククオートの中で作業ブランチから HEAD:main に送るのは止める" hook 'r=`git push origin HEAD:main`'
expect 0 "コマンド置換の中でも、作業ブランチのプッシュは通す" hook 'out="$(git push -u origin HEAD 2>&1)"; echo "$out"'

# origin/main が送るものの祖先でない（main のコミットを消す）プッシュ：記録だけの古いブランチでも止める
G clone -q "$T/origin.git" "$T/other" 2>/dev/null
G -C "$T/other" commit -q --allow-empty -m "他の人の main" && G -C "$T/other" push -q origin main 2>/dev/null
G -C "$R" fetch -q origin
G -C "$R" switch -q -c old-status "$(G -C "$R" rev-parse origin/main~1)"
mkdir -p "$R/docs/status"; echo z >"$R/docs/status/STATUS.md"; G -C "$R" add -A; G -C "$R" commit -q -m status-old
WANT="origin/main の後に続いていない" expect 2 "origin/main より古いところから分かれた記録だけのブランチを main に送るのは止める" \
  hook "git push origin old-status:main"
G -C "$R" rebase -q origin/main 2>/dev/null
expect 0 "origin/main の上に積み直した記録だけのブランチは、main に送れる" hook "git push origin old-status:main"

# awk が失敗する環境（BSD 系の awk など）でも、何も確かめずに通さず止める（#497）。失敗する偽の awk を PATH の先頭に置く
mkdir -p "$T/badawk"
printf '#!/bin/sh\nexit 2\n' >"$T/badawk/awk"; chmod +x "$T/badawk/awk"
WANT="awk" expect 2 "awk が失敗するときは、gh pr merge を通さず止める" env PATH="$T/badawk:$PATH" bash -c 'echo "{\"tool_input\":{\"command\":\"gh pr merge 7\"},\"cwd\":\"$PWD\"}" | "$0"' "$hooks/guard-pm-actions.sh"
WANT="awk" expect 2 "awk が失敗するときは、main へのプッシュを通さず止める" env PATH="$T/badawk:$PATH" bash -c 'echo "{\"tool_input\":{\"command\":\"git push origin main\"},\"cwd\":\"$PWD\"}" | "$0"' "$hooks/guard-pm-actions.sh"
printf '#!/bin/sh\ncat >/dev/null\nexit 0\n' >"$T/badawk/awk"
WANT="awk" expect 2 "awk が何も出さずに成功しても、止める" env PATH="$T/badawk:$PATH" bash -c 'echo "{\"tool_input\":{\"command\":\"git push origin main\"},\"cwd\":\"$PWD\"}" | "$0"' "$hooks/guard-pm-actions.sh"

echo
echo "結果：通過 $pass、失敗 $fail"
[[ "$fail" -eq 0 ]]
