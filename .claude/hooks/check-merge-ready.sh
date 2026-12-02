#!/usr/bin/env bash
# PRを取り込んでよいかを、完了の定義（docs/process/definition-of-done.md）のうち機械で確かめられる部分について確かめる。
# PMは取り込む前にこれを実行する。取り込みのコマンド（gh pr merge）も、フック guard-pm-actions.sh がこれを通してから実行させる。
#
# 確かめること
#   1. CI：最後のコミットで動いたワークフローが、すべて通っている（結果待ち・失敗・取り消しが残っていない）
#      エージェントのトークンでは検査（check run）を読めないので、ワークフローの実行（gh run list）で見る
#      Gate guard と Secrets はすべてのPRで、CI は docs/ と .md 以外に触るPRで、必ず動いていること
#   2. レビュー：PRのコメントの、行の頭（# の見出しや空白は可）にある【レビュー結果】<役割>：承認／要修正 のうち、
#      役割ごとの最新のもの（役割はコード・セキュリティ・臨床安全・設計・保守。英語の担当名も可）
#      - 最新が「要修正」の役割が残っていない
#      - 必要な役割の最新が「承認」で、その本文に、最後の中身のあるコミットのハッシュ（7桁以上）が書かれている
#        （承認の後に足したコミットは、もう一度見てもらう。ただし main を衝突なく自動で取り込んだだけの
#        マージコミットは数えないので、その後のハッシュを書いてもよい）
#      必要な役割：
#        リスクA（PRか、PRが閉じるIssueのラベル）……………… コード・セキュリティ・臨床安全
#        関門のファイル（scripts/protected-paths.regex）に触る … コード・セキュリティ、と gate-change-approved ラベル
#        Dependabot のPR ……………………………………………………… 保守
#        リスクC 以外で、コード（src/ web/ tests/ deploy/ scripts/ など）に触る … コード
#        リスクC 以外で、それ以外の文書に触る ………………………… 上の5つの役割のどれか1つ
#   3. 方針の文書（.claude/hooks/policy-paths.regex）に触るPRには、owner-approved ラベル（オーナーだけが付ける）がある
#      ラベルがあるだけでなく、PR（か、PRが閉じるIssue）のイベントで、そのラベルを最後に付けた（labeled）のが
#      オーナーのアカウント（taiki510）で、エージェントが taiki510-agent に切り替えた後（2026-12-02T02:10Z 以降）で
#      あることを確かめる。それ以外が付けたものは「ない」として扱う（#141）。イベントを読めなければ「確かめられない」
#
# 使い方: .claude/hooks/check-merge-ready.sh <PR番号>
# 終了コード: 0＝取り込んでよい、1＝まだ取り込めない、3＝確かめられない（GitHubに問い合わせられない、時間切れなど）
# 問い合わせ1回ごとの時間の上限は ZERO_CHECK_TIMEOUT 秒（既定 25）。
set -uo pipefail

pr="${1:?PR番号を指定してください}"
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"

cannot() { echo "確かめられません：$1" >&2; exit 3; }
command -v jq >/dev/null 2>&1 || cannot "jq がありません"
command -v gh >/dev/null 2>&1 || cannot "gh がありません"
# 問い合わせに時間の上限をかける（フックが打ち切られると止める側に倒れる保証がないため、先に自分で終える）
tmo() { if command -v timeout >/dev/null 2>&1; then timeout "${ZERO_CHECK_TIMEOUT:-25}" "$@"; else "$@"; fi; }

protected_regex="$(tr -d '\r\n' < "$root/scripts/protected-paths.regex" 2>/dev/null)" || cannot "scripts/protected-paths.regex を読めません"
policy_regex="$(tr -d '\r\n' < "$here/policy-paths.regex" 2>/dev/null)" || cannot ".claude/hooks/policy-paths.regex を読めません"
[[ -n "$protected_regex" && -n "$policy_regex" ]] || cannot "関門・方針のファイルの一覧が空です"
# owner-approved を付けてよいアカウントと、それがオーナー本人だと言える時刻（それより前は、エージェントも
# 同じアカウントで書いていた）。変えると関門が緩みうるので、環境変数では変えさせない
owner_login="taiki510"
owner_since="2026-12-02T02:10:00Z"
code_regex='^(src/|tests/|web/|deploy/|scripts/|[^/]+\.(props|slnx|json)$)'
record_regex='^(docs/status/|docs/process/lessons\.md$)'

info="$(tmo gh pr view "$pr" --json headRefOid,url,author,labels,files,changedFiles,commits,comments,reviews,closingIssuesReferences 2>/dev/null)" \
  || cannot "PR #$pr の情報を読めません（gh pr view）"
jq -e '.commits | length > 0' >/dev/null 2>&1 <<<"$info" || cannot "PR #$pr のコミットを読めません"
# gh pr view はファイルとコミットを途中まで（100件ほど）しか返さない。取りこぼしたまま判定すると緩い側に倒れるので止める
jq -e '(.files | length) == .changedFiles' >/dev/null 2>&1 <<<"$info" \
  || cannot "PR #$pr の触ったファイルを全部は読めません（$(jq -r '"\(.files | length) / \(.changedFiles)"' <<<"$info" 2>/dev/null)件）。PRを分けてください"
jq -e '.commits[-1].oid == .headRefOid' >/dev/null 2>&1 <<<"$info" \
  || cannot "PR #$pr のコミットを最後まで読めません（コミットが多すぎるか、読んでいる間に更新された）"

ng=()
ok=()

# ---- ラベル（PR と、PRが閉じるIssue） ----
labels="$(jq -r '.labels[].name' <<<"$info")"
owner_label_on=()   # owner-approved が付いている PR・Issue の番号
grep -qxF owner-approved <<<"$labels" && owner_label_on+=("$pr")
for issue in $(jq -r '.closingIssuesReferences[]?.number' <<<"$info"); do
  il="$(tmo gh issue view "$issue" --json labels --jq '.labels[].name' 2>/dev/null)" || cannot "Issue #$issue のラベルを読めません"
  grep -qxF owner-approved <<<"$il" && owner_label_on+=("$issue")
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
# owner_label_by <番号>：その PR・Issue で owner-approved を最後に付けた（labeled）アカウントと時刻を
# 「アカウント<TAB>時刻」で出す。付けた記録がなければ空。イベントを読めなければ「確かめられない」で終える
repo="$(jq -r '.url // ""' <<<"$info" | sed -nE 's#^https://[^/]+/([^/]+/[^/]+)/pull/[0-9]+$#\1#p')"
owner_label_by() {
  local n="$1" ev
  [[ "$repo" =~ ^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$ ]] || cannot "PR #$pr のリポジトリを読めません（url）"
  ev="$(tmo gh api --paginate "repos/$repo/issues/$n/events?per_page=100" 2>/dev/null)" \
    || cannot "#$n のイベントを読めません（owner-approved を付けた人を確かめられない）"
  jq -rs 'if length > 0 and all(.[]; type == "array") then add else error("形が違う") end
          | map(select(.event == "labeled" and .label.name? == "owner-approved"))
          | sort_by(.created_at) | last
          | if . == null then "" else "\(.actor.login // "")\t\(.created_at // "")" end' <<<"$ev" 2>/dev/null \
    || cannot "#$n のイベントの形が想定と違います（owner-approved を付けた人を確かめられない）"
}
if touches "$policy_regex"; then
  policy_files="$(grep -E "$policy_regex" <<<"$files" | paste -sd' ' -)"
  if [[ ${#owner_label_on[@]} -eq 0 ]]; then
    ng+=("方針の文書（$policy_files）に触っているのに owner-approved ラベルがない。オーナーの承認を待つ（PMは付けない）")
  else
    owner_ok=""
    owner_why=""
    for n in "${owner_label_on[@]}"; do
      by="$(owner_label_by "$n")" || exit 3   # cannot は関数の中（サブシェル）で終わるので、ここで同じ終了コードで終える
      who="${by%%$'\t'*}"; at="${by#*$'\t'}"
      if [[ -z "$by" ]]; then why="#$n：付けた記録がイベントにない"
      elif [[ "$who" != "$owner_login" ]]; then why="#$n：付けたのが $who（$at）"
      elif [[ ! "$at" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]]; then why="#$n：付けた時刻を読めない（$at）"
      elif [[ "$at" < "$owner_since" ]]; then why="#$n：$owner_login が付けたが、エージェントも同じアカウントで書いていた時期（$at）"
      else owner_ok="#$n に $owner_login が付けた（$at）"; break
      fi
      owner_why+="${owner_why:+、}$why"
    done
    if [[ -n "$owner_ok" ]]; then ok+=("方針の文書の変更：owner-approved あり（$owner_ok）")
    else ng+=("方針の文書（$policy_files）に触っているが、owner-approved をオーナー（$owner_login）が付けていない（$owner_why）。オーナーの承認にならないので、オーナーが付け直すまで待つ（PMは付けない）"); fi
  fi
fi

# ---- 承認してよいコミット ----
# 最後の「中身のある」コミットと、その後の、main を衝突なく自動で取り込んだだけのマージコミット（gh pr update-branch など）。
# 後者はレビューした中身を変えないので、承認がそのどれかのハッシュを書いていればよい。
# 衝突を手で直したマージコミットは、直し方を見てもらうために中身のあるコミットとして数える。
# 手元の git で確かめられないときは、すべて中身のあるコミットとして数える（厳しい側）。
git_dir="${ZERO_GIT_DIR:-$root}"
tmo git -C "$git_dir" fetch -q origin main "+refs/pull/$pr/head" >/dev/null 2>&1 || true
clean_main_merge() { # clean_main_merge <コミット>：main を衝突なく取り込んだだけのマージなら 0
  local m="$1" parents tree
  git -C "$git_dir" cat-file -e "$m^{commit}" 2>/dev/null || return 1
  read -ra parents <<<"$(git -C "$git_dir" rev-list --parents -n1 "$m" 2>/dev/null)"
  (( ${#parents[@]} == 3 )) || return 1
  git -C "$git_dir" merge-base --is-ancestor "${parents[2]}" origin/main 2>/dev/null || return 1
  tree="$(git -C "$git_dir" merge-tree --write-tree "${parents[1]}" "${parents[2]}" 2>/dev/null)" || return 1
  [[ "$tree" == "$(git -C "$git_dir" rev-parse "$m^{tree}" 2>/dev/null)" ]]
}
reviewable=()   # 承認に書かれていてよいハッシュ（完全な形）
while read -r oid; do
  [[ "$oid" =~ ^[0-9a-f]{7,40}$ ]] || cannot "PR #$pr のコミットのハッシュを読めません"
  reviewable+=("$oid")
  clean_main_merge "$oid" || break
done < <(jq -r '.commits | reverse | .[].oid // ""' <<<"$info")
content_oid="${reviewable[-1]}"

# 1行1件：時刻<TAB>役割<TAB>結論<TAB>本文の中のハッシュ（空白区切り）。時刻の古い順
# 【レビュー結果】は行の頭（# の見出しや空白は可）にあるものだけを数える。本文の途中で触れたものは数えない
verdicts="$(jq -r '
  [ (.comments[]? | {t: .createdAt, b: .body}), (.reviews[]? | {t: .submittedAt, b: .body}) ]
  | map(select(.b != null) | . as $c
        | ([$c.b | match("(?:^|\n)[ \t#]*【レビュー結果】[ \t]*([^：:\n]+?)[ \t]*[：:][ \t]*(承認|要修正)")][0]) as $m
        | select($m != null)
        | [$c.t, $m.captures[0].string, $m.captures[1].string,
           ([$c.b | match("(?<![0-9a-zA-Z])[0-9a-f]{7,40}(?![0-9a-zA-Z])"; "g").string] | join(" "))])
  | sort_by(.[0]) | .[] | @tsv' <<<"$info")" || cannot "レビュー結果を読めません"

normalize_role() { # 決まった5つの役割の名前にそろえる。それ以外は空
  case "$1" in
    コード|code|code-reviewer) echo コード ;;
    セキュリティ|security|security-reviewer) echo セキュリティ ;;
    臨床安全|clinical-safety|clinical-safety-reviewer) echo 臨床安全 ;;
    設計|architect) echo 設計 ;;
    保守|devops|maintenance) echo 保守 ;;
    *) echo "" ;;
  esac
}
declare -A latest_verdict=() latest_time=() latest_hashes=()
while IFS=$'\t' read -r t role verdict hashes; do
  [[ -z "${t:-}" ]] && continue
  known="$(normalize_role "$role")"
  # 役割の名前が分からないもの（PMなど）は、要修正なら止める側に数え、承認には数えない
  if [[ -z "$known" ]]; then
    [[ "$verdict" == 要修正 ]] && ng+=("役割の名前が分からないレビュー結果（$role）が「要修正」（$t）")
    continue
  fi
  latest_verdict[$known]="$verdict"
  latest_time[$known]="$t"
  latest_hashes[$known]="$hashes"
done <<<"$verdicts"

for role in "${!latest_verdict[@]}"; do
  [[ "${latest_verdict[$role]}" == 要修正 ]] && ng+=("$role の最新のレビュー結果が「要修正」（${latest_time[$role]}）")
done

fresh_approval() { # 役割の最新が承認で、本文に承認してよいコミットのハッシュがある
  local h o
  [[ "${latest_verdict[$1]:-}" == 承認 ]] || return 1
  for h in ${latest_hashes[$1]:-}; do
    for o in "${reviewable[@]}"; do [[ "$o" == "$h"* ]] && return 0; done
  done
  return 1
}
short="${content_oid:0:7}"
declare -A seen=()
for role in "${required[@]}"; do
  [[ -n "${seen[$role]:-}" ]] && continue
  seen[$role]=1
  if fresh_approval "$role"; then ok+=("$role：承認（${latest_time[$role]}）")
  elif [[ "${latest_verdict[$role]:-}" == 承認 ]]; then
    ng+=("$role の承認（${latest_time[$role]}）に、最後の中身のあるコミット $short のハッシュが書かれていない。そのコミットを見てもらい、ハッシュを書いた承認をもらう")
  elif [[ -z "${latest_verdict[$role]:-}" ]]; then
    ng+=("$role のレビュー結果がない")
  fi
done
if [[ "$need_any" == true && ${#required[@]} -eq 0 ]]; then
  any=""
  for role in "${!latest_verdict[@]}"; do fresh_approval "$role" && any="$role"; done
  if [[ -n "$any" ]]; then ok+=("文書のレビュー：$any が承認")
  else ng+=("最後の中身のあるコミット $short のハッシュを書いた、どの役割の承認もない"); fi
fi

# ---- CI ----
head_sha="$(jq -r '.headRefOid' <<<"$info")"
runs="$(tmo gh run list --commit "$head_sha" --limit 100 --json workflowName,status,conclusion,createdAt 2>/dev/null)" \
  || cannot "CIの結果を読めません（gh run list）"
jq -e 'type == "array"' >/dev/null 2>&1 <<<"$runs" || cannot "CIの結果を読めません（gh run list の出力）"
# 必ず動くはずのワークフロー（.github/workflows/ の on: の条件に合わせる）
expected=("Gate guard" "Secrets")
grep -vE '^docs/|\.md$' <<<"$files" | grep -q . && expected+=(CI)
for w in "${expected[@]}"; do
  jq -e --arg w "$w" 'any(.[]; .workflowName == $w)' >/dev/null <<<"$runs" \
    || ng+=("最後のコミットで $w のワークフローが動いていない")
done
if [[ "$(jq 'length' <<<"$runs")" != 0 ]]; then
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
  if [[ -z "$bad" ]]; then ok+=("CI：動いたものはすべて通過（$(jq -r 'map(.workflowName) | unique | join("・")' <<<"$runs")）")
  else while IFS= read -r line; do ng+=("CIが通っていない：$line"); done <<<"$bad"; fi
fi

# ---- 結果 ----
echo "PR #$pr（リスク$risk、最後の中身のあるコミット $short）"
for line in "${ok[@]}"; do echo "  OK  $line"; done
for line in "${ng[@]}"; do echo "  NG  $line"; done
if [[ ${#ng[@]} -eq 0 ]]; then
  echo "判定：取り込んでよい"
  exit 0
fi
echo "判定：まだ取り込めない"
exit 1
