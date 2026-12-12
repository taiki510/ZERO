#!/usr/bin/env bash
# クラウドの gh（scripts/cloud/gh-path/gh。REST）の出力を、本物の gh（GraphQL）と項目ごとに比べる（#675）。
# GraphQL が使える場所（仮想マシン・オーナーの端末）で、GitHub の実際の PR と Issue を読んで流す。読むだけで、書き込まない。
# GitHub の応答の形が変わっていないかを確かめ直すときに使う。違いが出た項目を並べ、1つでもあれば終了コード1。
#
# 使い方: scripts/cloud/compare-gh-rest.sh <PR番号...> -- <Issue番号...>
# 次は比べない：statusCheckRollup（本物の gh との違いとして決めているもの。scripts/cloud/gh-path/gh の冒頭）、
# mergeable・mergeStateStatus（GitHub が後から計算するので、GraphQL では UNKNOWN が多く、読む時刻でも変わる）。
# コミットはハッシュだけを比べる（GraphQL は長い見出しを70字ほどで切って本文に回すが、REST は切らない）。
# files・commits・comments は、本物の gh が切れる件数（100件）より少ない PR で比べる。
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
shim="$here/gh-path/gh"
real="$(command -v gh)" || { echo "gh がありません" >&2; exit 1; }
[[ "$real" != "$shim" ]] || { echo "PATH の gh がクラウドの gh です。本物の gh が先に見つかる PATH で流してください" >&2; exit 1; }

pr_fields="number,id,title,body,url,state,author,labels,assignees,milestone,headRefName,headRefOid,baseRefName,isDraft,isCrossRepository,createdAt,updatedAt,closedAt,mergedAt,closed,changedFiles,additions,deletions,comments,reviews,files,commits,closingIssuesReferences"
issue_fields="number,id,title,body,url,state,stateReason,author,labels,assignees,milestone,createdAt,updatedAt,closedAt,closed,comments"
# 比べるときに揃える形：コメント・レビューは中身（作成者・本文・時刻・状態）、コミットはハッシュと見出し、
# 閉じる Issue は番号、作成者は login と is_bot だけ
norm='
  (if has("author") then .author |= {login, is_bot} else . end)
  | (if has("comments") then .comments |= map({a: .author.login, b: .body, t: .createdAt, assoc: .authorAssociation}) else . end)
  | (if has("reviews") then .reviews |= map({a: .author.login, b: .body, t: .submittedAt, s: .state, c: .commit.oid}) else . end)
  | (if has("commits") then .commits |= map(.oid) else . end)
  | (if has("files") then .files |= map({path, additions, deletions}) else . end)
  | (if has("labels") then .labels |= (map(.name) | sort) else . end)
  | (if has("assignees") then .assignees |= map(.login) else . end)
  | (if has("milestone") and .milestone != null then .milestone |= {number, title} else . end)
  | (if has("closingIssuesReferences") then .closingIssuesReferences |= (map(.number) | sort) else . end)'

prs=(); issues=(); seen=false
for a in "$@"; do
  if [[ "$a" == -- ]]; then seen=true; elif [[ "$seen" == true ]]; then issues+=("$a"); else prs+=("$a"); fi
done

bad=0
compare() { # compare <pr|issue> <番号> <項目>
  local kind="$1" n="$2" fields="$3" a b f
  a="$("$real" "$kind" view "$n" --json "$fields" | jq -S "$norm")" || { echo "#$n：本物の gh で読めません"; bad=1; return; }
  b="$("$shim" "$kind" view "$n" --json "$fields" | jq -S "$norm")" || { echo "#$n：クラウドの gh で読めません"; bad=1; return; }
  for f in ${fields//,/ }; do
    if [[ "$(jq -c --arg f "$f" '.[$f]' <<<"$a")" != "$(jq -c --arg f "$f" '.[$f]' <<<"$b")" ]]; then
      echo "$kind #$n の $f が違う"
      echo "  本物：$(jq -c --arg f "$f" '.[$f]' <<<"$a" | cut -c1-300)"
      echo "  REST：$(jq -c --arg f "$f" '.[$f]' <<<"$b" | cut -c1-300)"
      bad=1
    fi
  done
  echo "$kind #$n：比べ終わり"
}
for n in ${prs[@]+"${prs[@]}"}; do compare pr "$n" "$pr_fields"; done
for n in ${issues[@]+"${issues[@]}"}; do compare issue "$n" "$issue_fields"; done
exit "$bad"
