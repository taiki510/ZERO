# shellcheck shell=bash
# scripts/cloud/gh-path/gh の gh pr（#675）。ZERO の手順・役割の定義・フックが使うものだけを REST で行う。

PR_FIELDS="number id title body url state author labels assignees milestone headRefName headRefOid baseRefName isDraft isCrossRepository createdAt updatedAt closedAt mergedAt closed mergeable mergeStateStatus changedFiles additions deletions comments reviews files commits closingIssuesReferences statusCheckRollup"
# 一覧（pulls）にはなく、PR 1件の詳細（pulls/N）にだけある項目
PR_DETAIL_FIELDS="mergeable mergeStateStatus changedFiles additions deletions"
# 検索の結果（Issue の形）にもある項目
PR_SEARCH_FIELDS="number id title body url state author labels assignees milestone createdAt updatedAt closedAt mergedAt closed"
PR_EXTRA_FIELDS="comments reviews files commits statusCheckRollup closingIssuesReferences"

# pr_extras：標準入力の PR のオブジェクトに、--json の項目に要るもの（コメント・レビュー・ファイル・コミット・CI・
# 閉じる Issue の候補のうち本当に Issue であるもの）を足して出す
pr_extras() {
  local b n sha k i
  b="$(mktemp "$TMPD/pr.XXXXXX")"
  cat >"$b"
  n="$(jq -r .number "$b")"; sha="$(jq -r '.head.sha // empty' "$b")"
  for k in c r f m u i; do echo '[]' >"$b.$k"; done
  if has_field closingIssuesReferences; then
    # GitHub が結びつけるのは Issue だけ（PR の番号やない番号は結びつけない）。同じ番号は1回だけ読む。
    # ない番号（404・410）だけを外し、ほかの失敗（5xx・回数制限・時間切れ）では止める。取り込みの検査は、ここに
    # 出た Issue のラベルでリスクを決めるので、読めなかった番号を黙って外すと緩む側に倒れる（#679 の再確認）
    : >"$b.ok"
    for i in $(jq -r -L "$GH_REST_LIB" --arg repo "$REPO" 'include "fields"; closing_candidates($repo)[]' "$b"); do
      if [[ ! -f "$TMPD/kind.$i" ]]; then
        if api "repos/$REPO/issues/$i" >"$TMPD/issue.$i" 2>"$TMPD/issue-err.$i"; then
          jq -r 'if .pull_request == null then "issue" else "pr" end' "$TMPD/issue.$i" >"$TMPD/kind.$i" || return 1
        elif grep -q 'HTTP 404\|HTTP 410' "$TMPD/issue-err.$i"; then
          echo none >"$TMPD/kind.$i"
        else
          cat "$TMPD/issue-err.$i" >&2
          echo "gh（REST）: #$i が Issue かどうかを読めません" >&2
          return 1
        fi
      fi
      if [[ "$(cat "$TMPD/kind.$i")" == issue ]]; then echo "$i" >>"$b.ok"; fi
    done
    jq -cs '.' "$b.ok" >"$b.i" || return 1
  fi
  if has_field comments; then get_all "repos/$REPO/issues/$n/comments" >"$b.c" || return 1; fi
  if has_field reviews; then get_all "repos/$REPO/pulls/$n/reviews" >"$b.r" || return 1; fi
  if has_field files; then get_all "repos/$REPO/pulls/$n/files" >"$b.f" || return 1; fi
  if has_field commits; then get_all "repos/$REPO/pulls/$n/commits" >"$b.m" || return 1; fi
  if has_field statusCheckRollup && [[ -n "$sha" ]]; then
    api -X GET "repos/$REPO/actions/runs" -f head_sha="$sha" -f per_page=100 | jq -c '.workflow_runs // []' >"$b.u" || return 1
  fi
  jq -c --slurpfile c "$b.c" --slurpfile r "$b.r" --slurpfile f "$b.f" --slurpfile m "$b.m" --slurpfile u "$b.u" --slurpfile i "$b.i" \
    '. + {_comments: $c[0], _reviews: $r[0], _files: $f[0], _commits: $m[0], _runs: $u[0], _closing_ok: $i[0]}' "$b"
}

pr_list() {
  local state limit q l items rest_state filter search=false full=false it n recs text=false
  parse_args "state limit json jq search author label base head assignee repo app" "draft web" \
    "s:state L:limit q:jq S:search A:author l:label B:base H:head a:assignee R:repo" "$@"
  reject draft web app assignee
  resolve_repo
  check_fields "$PR_FIELDS"
  want_json || { text=true; OPTS[json]="number,title,headRefName,state,createdAt"; }
  state="$(opt state)"; state="${state:-open}"
  limit="$(opt limit)"; limit="${limit:-30}"
  [[ "$limit" =~ ^[0-9]+$ ]] || die "--limit は数で指定してください"
  case "$state" in open|closed|merged|all) ;; *) die "--state は open・closed・merged・all です" ;; esac
  if has_opt search || has_opt label || has_opt author; then
    # ラベル・作成者・検索の条件は、REST の一覧では絞れないので検索で読む
    search=true
    q="repo:$REPO is:pr"
    case "$state" in open) q+=" is:open" ;; closed) q+=" is:closed" ;; merged) q+=" is:merged" ;; esac
    while read -r l; do [[ -n "$l" ]] && q+=" label:\"$l\""; done < <(opt_list label)
    has_opt author && q+=" author:$(opt author)"
    has_opt base && q+=" base:$(opt base)"
    has_opt head && q+=" head:$(opt head)"
    has_opt search && q+=" $(opt search)"
    [[ "$(opt search)" == *sort:* ]] || q+=" sort:created-desc"
    items="$(list_limited 'true' "$limit" -X GET search/issues -f q="$q")" || exit 1
  else
    # gh の closed は、取り込んだものも含む
    rest_state="$state"; filter='true'
    [[ "$state" == merged ]] && { rest_state=closed; filter='.merged_at != null'; }
    local args=(-X GET "repos/$REPO/pulls" -f state="$rest_state")
    has_opt base && args+=(-f base="$(opt base)")
    has_opt head && args+=(-f head="${REPO%%/*}:$(opt head)")
    items="$(list_limited "$filter" "$limit" "${args[@]}")" || exit 1
  fi
  # 検索の結果は Issue の形なので、PR だけの項目（ブランチなど）が要れば PR を読み直す。詳細の項目が要るときも同じ
  for l in $(fields_json | jq -r '.[]'); do
    # statusCheckRollup は先端のコミット（検索の結果にない）で読むので、検索のときは PR を読み直す
    if [[ "$search" == true && ( " $PR_SEARCH_FIELDS $PR_EXTRA_FIELDS " != *" $l "* || "$l" == statusCheckRollup ) ]] \
        || [[ " $PR_DETAIL_FIELDS " == *" $l "* ]]; then full=true; fi
  done
  recs="$(mktemp "$TMPD/recs.XXXXXX")"
  while read -r it; do
    if [[ "$full" == true ]]; then
      n="$(jq -r .number <<<"$it")"
      api "repos/$REPO/pulls/$n" >"$TMPD/one" || exit 1
    elif [[ "$search" == true ]]; then
      jq -c '{number, node_id, title, body, html_url, state, user, labels, assignees, milestone, created_at, updated_at, closed_at,
              merged_at: .pull_request.merged_at}' <<<"$it" >"$TMPD/one"
    else
      printf '%s\n' "$it" >"$TMPD/one"
    fi
    if need_any_field $PR_EXTRA_FIELDS; then pr_extras <"$TMPD/one" >>"$recs" || exit 1; else cat "$TMPD/one" >>"$recs"; fi
  done < <(jq -c '.[]' <<<"$items")
  jq -cs '.' "$recs" | map_fields pr >"$TMPD/out" || exit 1
  if [[ "$text" == true ]]; then
    jq -r '.[] | [.number, .title, .headRefName, .state, .createdAt] | @tsv' "$TMPD/out"
  else
    out_json <"$TMPD/out"
  fi
}

pr_view() {
  local n
  parse_args "json jq repo" "comments web" "q:jq R:repo c:comments w:web" "$@"
  reject web
  resolve_repo
  check_fields "$PR_FIELDS"
  n="$(pr_number "${ARGS[0]:-}")" || exit 1
  if want_json; then
    api "repos/$REPO/pulls/$n" | pr_extras | map_fields pr | out_json
    return
  fi
  # 文字の表示（本物の gh の、端末でないときの形に合わせる）
  OPTS[json]="number,title,state,author,labels,assignees,milestone,url,additions,deletions,body"
  has_opt comments && OPTS[json]+=",comments,reviews"
  api "repos/$REPO/pulls/$n" | pr_extras | map_fields pr | jq -r --arg c "$(opt comments)" '
    "title:\t\(.title)", "state:\t\(.state)", "author:\t\(.author.login)",
    "labels:\t\([.labels[].name] | join(", "))", "assignees:\t\([.assignees[].login] | join(", "))",
    "milestone:\t\(.milestone.title // "")", "number:\t\(.number)", "url:\t\(.url)",
    "additions:\t\(.additions)", "deletions:\t\(.deletions)", "--", .body,
    (if $c == "true" then
       ([((.comments // [])[] | {t: .createdAt, a: .author.login, s: "", b: .body}),
         ((.reviews // [])[] | {t: .submittedAt, a: .author.login, s: .state, b: .body})] | sort_by(.t)[]
        | "--", "author:\t\(.a)", (if .s != "" then "state:\t\(.s)" else empty end), "created:\t\(.t)", "--", .b)
     else empty end)'
}

pr_diff() {
  local n
  parse_args "repo color" "name-only patch web" "R:repo" "$@"
  reject web
  resolve_repo
  n="$(pr_number "${ARGS[0]:-}")" || exit 1
  if has_opt name-only; then
    get_all "repos/$REPO/pulls/$n/files" | jq -r '.[].filename'
  elif has_opt patch; then
    api -H "Accept: application/vnd.github.patch" "repos/$REPO/pulls/$n"
  else
    api -H "Accept: application/vnd.github.diff" "repos/$REPO/pulls/$n"
  fi
}

pr_comment() { comment_cmd pr "$@"; }
pr_edit() { edit_cmd pr "$@"; }
pr_close() { state_cmd pr close "$@"; }
pr_reopen() { state_cmd pr reopen "$@"; }

pr_create() {
  local head base f pr n l
  parse_args "title body body-file base head label assignee reviewer milestone project template repo" "draft fill fill-first fill-verbose web dry-run" \
    "t:title b:body F:body-file B:base H:head l:label a:assignee r:reviewer m:milestone p:project T:template d:draft f:fill w:web R:repo" "$@"
  reject fill fill-first fill-verbose web dry-run project template
  resolve_repo
  has_opt title || die "--title を指定してください"
  head="$(opt head)"; head="${head:-$(git branch --show-current 2>/dev/null)}"
  [[ -n "$head" ]] || die "ブランチを決められません。--head を指定してください"
  base="$(opt base)"
  [[ -n "$base" ]] || base="$(api "repos/$REPO" | jq -r .default_branch)" || exit 1
  f="$(body_file)"; [[ -n "$f" ]] || { f="$TMPD/empty"; : >"$f"; }
  mapfile -t l < <(opt_list label); check_labels ${l[@]+"${l[@]}"}
  pr="$(jq -n --arg t "$(opt title)" --arg h "$head" --arg b "$base" --argjson d "$(has_opt draft && echo true || echo false)" \
    --rawfile body "$f" '{title: $t, head: $h, base: $b, body: $body, draft: $d}' \
    | api -X POST "repos/$REPO/pulls" --input -)" || exit 1
  n="$(jq -r .number <<<"$pr")"
  mapfile -t l < <(opt_list label); add_labels "$n" ${l[@]+"${l[@]}"} || exit 1
  if has_opt assignee || has_opt reviewer || has_opt milestone; then
    local -a ea=()
    while read -r l; do ea+=(--add-assignee "$l"); done < <(opt_list assignee)
    while read -r l; do ea+=(--add-reviewer "$l"); done < <(opt_list reviewer)
    has_opt milestone && ea+=(--milestone "$(opt milestone)")
    (OPTS=(); ARGS=(); edit_cmd pr "$n" -R "$REPO" "${ea[@]}" >/dev/null) || exit 1
  fi
  jq -r .html_url <<<"$pr"
}

pr_checkout() {
  local n pr b
  parse_args "branch repo" "force detach recurse-submodules" "b:branch f:force R:repo" "$@"
  reject recurse-submodules
  resolve_repo
  n="$(pr_number "${ARGS[0]:-}")" || exit 1
  pr="$(api "repos/$REPO/pulls/$n")" || exit 1
  jq -e '(.head.repo.full_name // "") == .base.repo.full_name' >/dev/null <<<"$pr" \
    || die "PR #$n は別のリポジトリから出たものなので、取り出せません"
  b="$(jq -r .head.ref <<<"$pr")"
  git fetch -q origin "+refs/heads/$b:refs/remotes/origin/$b" || die "ブランチ $b を GitHub から取ってこられません"
  if has_opt detach; then git checkout -q --detach "origin/$b"; return; fi
  local local_b; local_b="$(opt branch)"; local_b="${local_b:-$b}"
  if git show-ref --verify --quiet "refs/heads/$local_b"; then
    git checkout -q "$local_b" || exit 1
    if has_opt force; then git reset -q --hard "origin/$b"; else git merge -q --ff-only "origin/$b"; fi
  else
    git checkout -q -b "$local_b" --track "origin/$b"
  fi
}

pr_merge() {
  local n pr method="" m title payload
  parse_args "subject body body-file match-head-commit author-email repo" "squash merge rebase delete-branch auto admin disable-auto" \
    "s:squash m:merge r:rebase d:delete-branch t:subject b:body F:body-file A:author-email R:repo" "$@"
  reject auto admin disable-auto author-email
  resolve_repo
  for m in squash merge rebase; do
    if has_opt "$m"; then
      [[ -z "$method" ]] || die "--squash・--merge・--rebase は1つだけ指定してください"
      method="$m"
    fi
  done
  [[ -n "$method" ]] || die "--squash・--merge・--rebase のどれかを指定してください"
  n="$(pr_number "${ARGS[0]:-}")" || exit 1
  pr="$(api "repos/$REPO/pulls/$n")" || exit 1
  title="$(jq -r .title <<<"$pr")"
  payload="$(jq -cn --arg m "$method" '{merge_method: $m}')"
  has_opt subject && payload="$(jq -c --arg s "$(opt subject)" '. + {commit_title: $s}' <<<"$payload")"
  local f; f="$(body_file)"
  [[ -n "$f" ]] && payload="$(jq -c --rawfile b "$f" '. + {commit_message: $b}' <<<"$payload")"
  has_opt match-head-commit && payload="$(jq -c --arg s "$(opt match-head-commit)" '. + {sha: $s}' <<<"$payload")"
  api -X PUT "repos/$REPO/pulls/$n/merge" --input - <<<"$payload" >/dev/null || exit 1
  case "$method" in squash) m="Squashed and merged" ;; rebase) m="Rebased and merged" ;; *) m="Merged" ;; esac
  printf '✓ %s pull request #%s (%s)\n' "$m" "$n" "$title"
  if has_opt delete-branch; then
    local hb; hb="$(head_branch_of <<<"$pr")"
    if [[ -n "$hb" ]]; then delete_branch "${hb%%$'\t'*}" "${hb#*$'\t'}" && printf '✓ Deleted branch %s\n' "${hb%%$'\t'*}"; fi
  fi
}

pr_update_branch() {
  local n pr behind
  parse_args "repo" "rebase" "R:repo" "$@"
  reject rebase
  resolve_repo
  n="$(pr_number "${ARGS[0]:-}")" || exit 1
  pr="$(api "repos/$REPO/pulls/$n")" || exit 1
  # main に新しいコミットがなければ、本物の gh と同じく何もせずに終える
  behind="$(api "repos/$REPO/compare/$(jq -r .head.sha <<<"$pr")...$(enc_ref "$(jq -r .base.ref <<<"$pr")")" | jq -r '.ahead_by')" || exit 1
  if [[ "$behind" == 0 ]]; then echo "✓ PR branch already up-to-date"; return 0; fi
  jq -cn --arg s "$(jq -r .head.sha <<<"$pr")" '{expected_head_sha: $s}' \
    | api -X PUT "repos/$REPO/pulls/$n/update-branch" --input - >/dev/null || exit 1
  echo "✓ PR branch updated"
}

# gh pr checks：ワークフローの実行（REST）で見る。エージェントのトークンでは検査（check run）を読めないため
pr_checks() {
  local n pr out
  parse_args "repo json jq" "required fail-fast watch web" "R:repo q:jq" "$@"
  reject watch web json jq
  resolve_repo
  n="$(pr_number "${ARGS[0]:-}")" || exit 1
  pr="$(api "repos/$REPO/pulls/$n")" || exit 1
  out="$(api -X GET "repos/$REPO/actions/runs" -f head_sha="$(jq -r .head.sha <<<"$pr")" -f per_page=100 \
    | jq -r --arg b "$(jq -r .head.ref <<<"$pr")" '
      [.workflow_runs[] | select(.head_branch == $b)] | group_by(.name) | map(max_by([.created_at, .id]))[]
      | [.name,
         (if .status != "completed" then "pending" elif .conclusion == "success" then "pass"
          elif .conclusion == "skipped" or .conclusion == "neutral" then "skipping"
          elif .conclusion == "cancelled" then "cancel" else "fail" end),
         "", .html_url] | @tsv')" || exit 1
  [[ -n "$out" ]] || { echo "no checks reported on the '$(jq -r .head.ref <<<"$pr")' branch" >&2; exit 1; }
  printf '%s\n' "$out"
  if grep -qE $'\t(fail|cancel)\t' <<<"$out"; then exit 1; fi
  if grep -qE $'\tpending\t' <<<"$out"; then exit 8; fi
  return 0
}
