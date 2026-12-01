#!/usr/bin/env bash
# 取り込み前の検査（check-merge-ready.sh）と、Bash のフック（guard-pm-actions.sh）を、偽の gh で試す。
# GitHub には問い合わせない。一時フォルダに偽の gh と、偽の origin・作業コピーを作って動かす。所要は数秒。
#
# 使い方（Linux。bash・git・jq が要る）：.claude/hooks/test-guard-pm-actions.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
hooks="$(cd "$(dirname "$0")" && pwd)"
for c in git jq; do command -v "$c" >/dev/null 2>&1 || { echo "$c がありません。" >&2; exit 1; }; done

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
F="$T/fake"
mkdir -p "$T/bin" "$F"
export ZT_FAKE_DIR="$F"
export PATH="$T/bin:$PATH"

# 偽の gh：pr view → $F/view.json、issue view → $F/issue-labels.txt、run list → $F/runs.json（$F/runs.fail があれば失敗）
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
case "$1 $2" in
  "pr view")    [[ -f "$F/view.fail" ]] && exit 1; cat "$F/view.json" ;;
  "issue view") cat "$F/issue-labels.txt" ;;
  "run list")   [[ -f "$F/runs.fail" ]] && exit 1; cat "$F/runs.json" ;;
  *) echo "偽の gh が知らない呼び出し: $*" >&2; exit 1 ;;
esac
EOF
chmod +x "$T/bin/gh"
[[ "$(command -v gh)" == "$T/bin/gh" ]] || { echo "偽の gh が先に見つからないため中止します。" >&2; exit 1; }

pass=0; fail=0
expect() { # expect <期待する終了コード> <説明> <コマンド...>
  local want="$1" desc="$2"; shift 2
  local out rc
  out="$("$@" 2>&1)"; rc=$?
  if [[ "$rc" == "$want" ]]; then pass=$((pass + 1)); echo "  通過：$desc"
  else fail=$((fail + 1)); echo "  失敗：$desc（期待 $want、実際 $rc）"; sed 's/^/      /' <<<"$out"; fi
}

C0="2026-12-01T10:00:00Z"   # 最後のコミット
BEFORE="2026-12-01T09:00:00Z"
AFTER="2026-12-01T11:00:00Z"
LATER="2026-12-01T12:00:00Z"

# view <ファイル（,区切り）> <PRのラベル（,区切り）> [時刻|本文 ...]   環境変数 AUTHOR・ISSUE で作者と閉じるIssueを変える
view() {
  local files="$1" labels="$2"; shift 2
  local comments='[]' c
  for c in "$@"; do comments="$(jq -c --arg t "${c%%|*}" --arg b "${c#*|}" '. + [{createdAt: $t, body: $b}]' <<<"$comments")"; done
  jq -n --arg f "$files" --arg l "$labels" --arg ct "$C0" --argjson c "$comments" \
        --arg author "${AUTHOR:-taiki510}" --arg issue "${ISSUE:-}" '{
    author: {login: $author, is_bot: ($author | test("dependabot"))},
    labels: ($l | split(",") | map(select(. != "")) | map({name: .})),
    files: ($f | split(",") | map({path: .})),
    headRefOid: "0123abcd", commits: (env.COMMITS // "" | if . == "" then [{committedDate: $ct}] else fromjson end),
    comments: $c, reviews: [],
    closingIssuesReferences: (if $issue == "" then [] else [{number: ($issue | tonumber)}] end)
  }' >"$F/view.json"
}
# run <ワークフロー> <状態> <結論> <時刻> ...（4つ組の繰り返し）を $F/runs.json に書く
runs() {
  local out='[]'
  while (( $# >= 4 )); do
    out="$(jq -c --arg w "$1" --arg s "$2" --arg c "$3" --arg t "$4" '. + [{workflowName: $w, status: $s, conclusion: $c, createdAt: $t}]' <<<"$out")"
    shift 4
  done
  echo "$out" >"$F/runs.json"
}
checks_pass() { runs CI completed success "$AFTER" "Gate guard" completed success "$AFTER"; }
check() { "$hooks/check-merge-ready.sh" 7; }

echo "== check-merge-ready.sh"
: >"$F/issue-labels.txt"; checks_pass

view "src/A.cs" "risk:B" "$AFTER|## 【レビュー結果】コード：承認"
expect 0 "コードのPR：最後のコミットより後にコードの承認があり、CIが通っていれば取り込める" check
view "src/A.cs" "risk:B" "$BEFORE|## 【レビュー結果】コード：承認"
expect 1 "承認の後にコミットを足したら、取り込めない" check
view "src/A.cs" "risk:B"
expect 1 "レビュー結果がなければ、取り込めない" check
view "src/A.cs" "risk:B" "$AFTER|## 【レビュー結果】コード：承認" "$LATER|## 【レビュー結果】セキュリティ：要修正"
expect 1 "どれかの役割の最新が要修正なら、取り込めない" check
view "src/A.cs" "risk:B" "$AFTER|## 【レビュー結果】コード：要修正" "$LATER|## 【レビュー結果】code-reviewer：承認"
expect 0 "要修正の後に同じ役割（英語の名前でもよい）が承認すれば、取り込める" check

runs CI in_progress "" "$AFTER"
expect 1 "CIが結果待ちなら、取り込めない" check
runs CI completed cancelled "$BEFORE" CI completed success "$AFTER"
expect 0 "取り消された古い回があっても、最後の回が通っていれば取り込める" check
runs "Gate guard" completed success "$BEFORE" "Gate guard" completed failure "$AFTER"
expect 1 "最後の回が失敗なら、取り込めない" check
runs CI completed success "$C0" CI completed cancelled "$C0" CI completed cancelled "$C0"
expect 0 "同じ時刻に取り消された回が並んでいても、通った回があれば取り込める" check
runs CI completed cancelled "$C0"
expect 1 "取り消された回しかなければ、取り込めない" check
runs
expect 1 "最後のコミットでCIが1つも動いていなければ、取り込めない" check
touch "$F/runs.fail"
expect 3 "CIの結果を読めなければ「確かめられない」" check
rm -f "$F/runs.fail"; checks_pass

view ".github/workflows/ci.yml" "risk:C" "$AFTER|【レビュー結果】コード：承認" "$AFTER|【レビュー結果】security-reviewer：承認"
expect 1 "関門のファイルに触るPRは、gate-change-approved がなければ取り込めない" check
view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$AFTER|【レビュー結果】コード：承認"
expect 1 "関門のファイルに触るPRは、セキュリティの承認もなければ取り込めない" check
view ".github/workflows/ci.yml" "risk:C,gate-change-approved" "$AFTER|【レビュー結果】コード：承認" "$AFTER|【レビュー結果】security-reviewer：承認"
expect 0 "関門のファイルに触るPRは、ラベルとコード・セキュリティの承認がそろえば取り込める" check

# 承認の後の、main を取り込むマージコミット：衝突なしの自動マージは数えず、手で衝突を直したものは数える
G() { git -c user.name=test -c user.email=test@example.invalid "$@"; }
G init -q --bare -b main "$T/morigin.git"
G clone -q "$T/morigin.git" "$T/m" 2>/dev/null
M="$T/m"
echo 1 >"$M/a.txt"; G -C "$M" add -A; G -C "$M" commit -q -m base; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q -c feat
echo 1 >"$M/b.txt"; G -C "$M" add -A; G -C "$M" commit -q -m feat; c1="$(G -C "$M" rev-parse HEAD)"
G -C "$M" switch -q main; echo 1 >"$M/c.txt"; G -C "$M" add -A; G -C "$M" commit -q -m other; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q feat; G -C "$M" fetch -q origin; G -C "$M" merge -q --no-edit origin/main; m1="$(G -C "$M" rev-parse HEAD)"
export ZERO_GIT_DIR="$M"
COMMITS='[{"oid":"'"$c1"'","committedDate":"'"$C0"'"},{"oid":"'"$m1"'","committedDate":"'"$LATER"'"}]'   view "src/A.cs" "risk:B" "$AFTER|【レビュー結果】コード：承認"
expect 0 "承認の後に main を衝突なく取り込んだだけなら、取り込める" check
G -C "$M" switch -q main; echo 2 >"$M/a.txt"; G -C "$M" commit -q -am main-a; G -C "$M" push -q origin main 2>/dev/null
G -C "$M" switch -q feat; echo 3 >"$M/a.txt"; G -C "$M" commit -q -am feat-a; c2="$(G -C "$M" rev-parse HEAD)"
G -C "$M" fetch -q origin; G -C "$M" merge -q --no-edit origin/main >/dev/null 2>&1
echo 23 >"$M/a.txt"; G -C "$M" commit -q -am "衝突を直す"; m2="$(G -C "$M" rev-parse HEAD)"
COMMITS='[{"oid":"'"$c2"'","committedDate":"'"$C0"'"},{"oid":"'"$m2"'","committedDate":"'"$LATER"'"}]'   view "src/A.cs" "risk:B" "$AFTER|【レビュー結果】コード：承認"
expect 1 "承認の後に main との衝突を手で直したら、取り込めない（もう一度見てもらう）" check
unset ZERO_GIT_DIR

view "docs/vision/README.md" "" "$AFTER|【レビュー結果】設計：承認"
expect 1 "方針の文書に触るPRは、owner-approved がなければ取り込めない" check
view "docs/vision/README.md" "owner-approved" "$AFTER|【レビュー結果】設計：承認"
expect 0 "方針の文書に触るPRは、owner-approved と承認があれば取り込める" check

view "docs/research/x.md" ""
expect 1 "調査報告のPRは、どの役割の承認もなければ取り込めない" check
view "docs/research/x.md" "" "$AFTER|## 【レビュー結果】clinical-safety-reviewer：承認"
expect 0 "調査報告のPRは、どれか1つの役割の承認があれば取り込める" check

echo "risk:A" >"$F/issue-labels.txt"
ISSUE=9 view "src/A.cs" "" "$AFTER|【レビュー結果】コード：承認"
expect 1 "閉じるIssueがリスクAなら、セキュリティと臨床安全の承認もなければ取り込めない" check
ISSUE=9 view "src/A.cs" "" "$AFTER|【レビュー結果】コード：承認" "$AFTER|【レビュー結果】セキュリティ：承認" "$AFTER|【レビュー結果】臨床安全：承認"
expect 0 "リスクAは、3者の承認がそろえば取り込める" check
: >"$F/issue-labels.txt"

view "docs/status/STATUS.md" "risk:C"
expect 0 "リスクCで記録だけのPRは、レビューなしで取り込める" check
AUTHOR="app/dependabot" view "web/package.json,web/package-lock.json" ""
expect 1 "Dependabot のPRは、保守の承認がなければ取り込めない" check
AUTHOR="app/dependabot" view "web/package.json,web/package-lock.json" "" "$AFTER|【レビュー結果】保守：承認" "$AFTER|【レビュー結果】コード：承認"
expect 0 "Dependabot のPRは、保守とコードの承認があれば取り込める" check

touch "$F/view.fail"
expect 3 "PRの情報を読めなければ「確かめられない」" check
rm -f "$F/view.fail"

echo "== guard-pm-actions.sh"
G init -q --bare -b main "$T/origin.git"
G clone -q "$T/origin.git" "$T/repo" 2>/dev/null
R="$T/repo"
G -C "$R" commit -q --allow-empty -m init && G -C "$R" push -q origin main 2>/dev/null
hook() { # hook <コマンド>
  jq -n --arg c "$1" --arg cwd "$R" '{tool_name: "Bash", tool_input: {command: $c}, cwd: $cwd}' | "$hooks/guard-pm-actions.sh"
}
expect 0 "関係のないコマンドはそのまま通す" hook "ls -la && git status"

view "src/A.cs" "risk:B" "$AFTER|## 【レビュー結果】コード：承認"
expect 0 "取り込める PR の gh pr merge は通す" hook "gh pr merge 7 --squash --delete-branch"
view "src/A.cs" "risk:B"
expect 2 "取り込めない PR の gh pr merge は止める" hook "gh pr merge 7 --squash --delete-branch"
expect 2 "番号のない gh pr merge は止める" hook "gh pr merge --squash"

mkdir -p "$R/docs/status" "$R/src"
echo x >"$R/docs/status/STATUS.md"; G -C "$R" add -A; G -C "$R" commit -q -m status
expect 0 "main への記録だけのプッシュは通す" hook "git push origin main"
echo x >"$R/src/A.cs"; G -C "$R" add -A; G -C "$R" commit -q -m code
expect 2 "main へのコードのプッシュは止める" hook "git push"
G -C "$R" reset -q --hard origin/main
G -C "$R" switch -q -c feat/1-x
mkdir -p "$R/src"; echo y >"$R/src/B.cs"; G -C "$R" add -A; G -C "$R" commit -q -m code
expect 0 "作業ブランチのプッシュは通す" hook "git push -u origin HEAD"
expect 2 "作業ブランチから main を指定したプッシュは止める" hook "git push origin HEAD:main"

echo
echo "結果：通過 $pass、失敗 $fail"
[[ "$fail" -eq 0 ]]
