#!/usr/bin/env bash
# PRを取り込んでよいかを、完了の定義（docs/process/definition-of-done.md）のうち機械で確かめられる部分について確かめる。
# PMは取り込む前にこれを実行する。取り込みのコマンド（gh pr merge）も、フック guard-pm-actions.sh がこれを通してから実行させる。
#
# 確かめること
#   1. CI：最後のコミットで動いたワークフローが、すべて通っている（結果待ち・失敗・取り消しが残っていない）
#      エージェントのトークンでは検査（check run）を読めないので、ワークフローの実行（gh run list）で見る
#   2. レビュー：PRのコメントの【レビュー結果】<役割>：承認／要修正 のうち、役割ごとの最新のもの
#      - 最新が「要修正」の役割が残っていない
#      - 必要な役割の「承認」が、最後のコミットより後に書かれている（承認の後に足したコミットは、もう一度見てもらう。
#        ただし main を衝突なく自動で取り込んだだけのマージコミットは数えない）
#      必要な役割：
#        リスクA（PRか、PRが閉じるIssueのラベル）……………… コード・セキュリティ・臨床安全
#        関門のファイル（scripts/protected-paths.regex）に触る … コード・セキュリティ、と gate-change-approved ラベル
#        Dependabot のPR ……………………………………………………… 保守
#        リスクC 以外で、コード（src/ web/ tests/ deploy/ scripts/ など）に触る … コード
#        リスクC 以外で、それ以外の文書に触る ………………………… どれか1つの役割
#   3. 方針の文書（.claude/hooks/policy-paths.regex）に触るPRには、owner-approved ラベル（オーナーだけが付ける）がある
#
# 使い方: .claude/hooks/check-merge-ready.sh <PR番号>
# 終了コード: 0＝取り込んでよい、1＝まだ取り込めない、3＝確かめられない（GitHubに問い合わせられないなど）
set -uo pipefail

pr="${1:?PR番号を指定してください}"
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"

cannot() { echo "確かめられません：$1" >&2; exit 3; }
command -v jq >/dev/null 2>&1 || cannot "jq がありません"
command -v gh >/dev/null 2>&1 || cannot "gh がありません"

protected_regex="$(tr -d '\r\n' < "$root/scripts/protected-paths.regex" 2>/dev/null)" || cannot "scripts/protected-paths.regex を読めません"
policy_regex="$(tr -d '\r\n' < "$here/policy-paths.regex" 2>/dev/null)" || cannot ".claude/hooks/policy-paths.regex を読めません"
[[ -n "$protected_regex" && -n "$policy_regex" ]] || cannot "関門・方針のファイルの一覧が空です"
code_regex='^(src/|tests/|web/|deploy/|scripts/|[^/]+\.(props|slnx|json)$)'
record_regex='^(docs/status/|docs/process/lessons\.md$)'

info="$(gh pr view "$pr" --json headRefOid,author,labels,files,commits,comments,reviews,closingIssuesReferences 2>/dev/null)" \
  || cannot "PR #$pr の情報を読めません（gh pr view）"
jq -e '.commits | length > 0' >/dev/null 2>&1 <<<"$info" || cannot "PR #$pr のコミットを読めません"

ng=()
ok=()

# ---- ラベル（PR と、PRが閉じるIssue） ----
labels="$(jq -r '.labels[].name' <<<"$info")"
for issue in $(jq -r '.closingIssuesReferences[]?.number' <<<"$info"); do
  il="$(gh issue view "$issue" --json labels --jq '.labels[].name' 2>/dev/null)" || cannot "Issue #$issue のラベルを読めません"
  labels+=$'\n'"$il"
done
has_label() { grep -qxF "$1" <<<"$labels"; }

risk=B
if has_label risk:A; then risk=A
elif has_label risk:C && ! has_label risk:B; then risk=C
fi

# ---- 触ったファイル ----
files="$(jq -r '.files[].path' <<<"$info")"
touches() { grep -qE "$1" <<<"$files"; }

# ---- 必要な役割 ----
required=()
need_any=false
[[ "$risk" == A ]] && required+=(コード セキュリティ 臨床安全)
if touches "$protected_regex"; then
  required+=(コード セキュリティ)
  if has_label gate-change-approved; then ok+=("関門のファイルの変更：gate-change-approved あり")
  else ng+=("関門のファイルに触っているのに gate-change-approved ラベルがない"); fi
fi
if jq -e '(.author.is_bot // false) or (.author.login | test("dependabot"))' >/dev/null <<<"$info"; then
  required+=(保守)
fi
if [[ "$risk" != C ]]; then
  if touches "$code_regex"; then required+=(コード)
  elif grep -vE "$record_regex" <<<"$files" | grep -q .; then need_any=true
  fi
fi
if touches "$policy_regex"; then
  if has_label owner-approved; then ok+=("方針の文書の変更：owner-approved あり")
  else ng+=("方針の文書（$(grep -E "$policy_regex" <<<"$files" | paste -sd' ' -)）に触っているのに owner-approved ラベルがない。オーナーの承認を待つ（PMは付けない）"); fi
fi

# ---- レビュー結果（役割ごとの最新） ----
# 承認と比べる時刻＝最後の「中身のある」コミットの時刻。
# main を衝突なく自動で取り込んだだけのマージコミット（gh pr update-branch など）は、レビューした中身を変えないので数えない。
# 衝突を手で直したマージコミットは、直し方を見てもらうために数える。手元の git で確かめられないときは、すべて数える。
git_dir="${ZERO_GIT_DIR:-$root}"
git -C "$git_dir" fetch -q origin main "+refs/pull/$pr/head" >/dev/null 2>&1 || true
clean_main_merge() { # clean_main_merge <コミット>：main を衝突なく取り込んだだけのマージなら 0
  local m="$1" parents tree
  git -C "$git_dir" cat-file -e "$m^{commit}" 2>/dev/null || return 1
  read -ra parents <<<"$(git -C "$git_dir" rev-list --parents -n1 "$m" 2>/dev/null)"
  (( ${#parents[@]} == 3 )) || return 1
  git -C "$git_dir" merge-base --is-ancestor "${parents[2]}" origin/main 2>/dev/null || return 1
  tree="$(git -C "$git_dir" merge-tree --write-tree "${parents[1]}" "${parents[2]}" 2>/dev/null)" || return 1
  [[ "$tree" == "$(git -C "$git_dir" rev-parse "$m^{tree}" 2>/dev/null)" ]]
}
head_time=""
while IFS=$'\t' read -r oid t; do
  clean_main_merge "$oid" && continue
  head_time="$t"; break
done < <(jq -r '.commits | reverse | .[] | "\(.oid // "")\t\(.committedDate)"' <<<"$info")
[[ -n "$head_time" ]] || head_time="$(jq -r '.commits[-1].committedDate' <<<"$info")"
# 1行1件：時刻<TAB>役割<TAB>結論。時刻の古い順
verdicts="$(jq -r '
  [ (.comments[]? | {t: .createdAt, b: .body}), (.reviews[]? | {t: .submittedAt, b: .body}) ]
  | map(select(.b != null) | . as $c
        | ($c.b | [match("【レビュー結果】[ \t]*([^：:\n]+?)[ \t]*[：:][ \t]*(承認|要修正)").captures[].string]) as $m
        | select($m | length == 2) | [$c.t, $m[0], $m[1]])
  | sort_by(.[0]) | .[] | @tsv' <<<"$info")" || cannot "レビュー結果を読めません"

normalize_role() {
  case "$1" in
    コード|code|code-reviewer) echo コード ;;
    セキュリティ|security|security-reviewer) echo セキュリティ ;;
    臨床安全|clinical-safety|clinical-safety-reviewer) echo 臨床安全 ;;
    設計|architect) echo 設計 ;;
    保守|devops|maintenance) echo 保守 ;;
    *) echo "$1" ;;
  esac
}
declare -A latest_verdict=() latest_time=()
while IFS=$'\t' read -r t role verdict; do
  [[ -z "${t:-}" ]] && continue
  role="$(normalize_role "$role")"
  latest_verdict[$role]="$verdict"
  latest_time[$role]="$t"
done <<<"$verdicts"

for role in "${!latest_verdict[@]}"; do
  [[ "${latest_verdict[$role]}" == 要修正 ]] && ng+=("$role の最新のレビュー結果が「要修正」（${latest_time[$role]}）")
done

fresh_approval() { # 役割の最新が承認で、最後のコミットより後
  [[ "${latest_verdict[$1]:-}" == 承認 && "${latest_time[$1]}" > "$head_time" ]]
}
declare -A seen=()
for role in "${required[@]}"; do
  [[ -n "${seen[$role]:-}" ]] && continue
  seen[$role]=1
  if fresh_approval "$role"; then ok+=("$role：承認（${latest_time[$role]}）")
  elif [[ "${latest_verdict[$role]:-}" == 承認 ]]; then
    ng+=("$role の承認（${latest_time[$role]}）が最後のコミット（$head_time）より前。足したコミットをもう一度見てもらう")
  elif [[ -z "${latest_verdict[$role]:-}" ]]; then
    ng+=("$role のレビュー結果がない")
  fi
done
if [[ "$need_any" == true && ${#required[@]} -eq 0 ]]; then
  any=""
  for role in "${!latest_verdict[@]}"; do fresh_approval "$role" && any="$role"; done
  if [[ -n "$any" ]]; then ok+=("文書のレビュー：$any が承認")
  else ng+=("最後のコミット（$head_time）より後の、どの役割の承認もない"); fi
fi

# ---- CI ----
head_sha="$(jq -r '.headRefOid' <<<"$info")"
runs="$(gh run list --commit "$head_sha" --limit 100 --json workflowName,status,conclusion,createdAt 2>/dev/null)" \
  || cannot "CIの結果を読めません（gh run list）"
jq -e 'type == "array"' >/dev/null 2>&1 <<<"$runs" || cannot "CIの結果を読めません（gh run list の出力）"
if [[ "$(jq 'length' <<<"$runs")" == 0 ]]; then
  ng+=("最後のコミットでCIが1つも動いていない")
else
  # 同じワークフローが何度も動いた（ラベルでの動かし直しなど）ときは、取り消された回を除いた最後の回だけを見る
  bad="$(jq -r 'group_by(.workflowName) | map(
                  (map(select(.conclusion != "cancelled"))) as $live
                  | if ($live | length) == 0 then {w: .[0].workflowName, s: "取り消された回だけ"}
                    else ($live | max_by(.createdAt)) as $r
                      | {w: $r.workflowName,
                         s: (if $r.status != "completed" then "結果待ち"
                             elif ($r.conclusion == "success" or $r.conclusion == "skipped") then "ok"
                             else $r.conclusion end)}
                    end)
                | map(select(.s != "ok")) | .[] | "\(.w)：\(.s)"' <<<"$runs")"
  if [[ -z "$bad" ]]; then ok+=("CI：すべて通過（$(jq -r 'map(.workflowName) | unique | join("・")' <<<"$runs")）")
  else while IFS= read -r line; do ng+=("CIが通っていない：$line"); done <<<"$bad"; fi
fi

# ---- 結果 ----
echo "PR #$pr（リスク$risk、最後の中身のあるコミット $head_time）"
for line in "${ok[@]}"; do echo "  OK  $line"; done
for line in "${ng[@]}"; do echo "  NG  $line"; done
if [[ ${#ng[@]} -eq 0 ]]; then
  echo "判定：取り込んでよい"
  exit 0
fi
echo "判定：まだ取り込めない"
exit 1
