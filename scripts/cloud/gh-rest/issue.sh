# shellcheck shell=bash
# scripts/cloud/gh-path/gh の gh issue（#675）。ZERO の手順・役割の定義・フックが使うものだけを REST で行う。

ISSUE_FIELDS="number id title body url state stateReason author labels assignees milestone createdAt updatedAt closedAt closed comments isPinned"

# issue_extras：標準入力の Issue のオブジェクトに、--json の項目に要るもの（コメント）を足して出す
issue_extras() {
  local b n
  b="$(mktemp "$TMPD/issue.XXXXXX")"
  cat >"$b"
  echo '[]' >"$b.c"
  if has_field comments; then
    n="$(jq -r .number "$b")"
    get_all "repos/$REPO/issues/$n/comments" >"$b.c" || return 1
  fi
  jq -c --slurpfile c "$b.c" '. + {_comments: $c[0]}' "$b"
}

issue_list() {
  local state limit q l items recs it text=false
  parse_args "state limit json jq search author label assignee milestone mention app repo" "web" \
    "s:state L:limit q:jq S:search A:author l:label a:assignee m:milestone R:repo" "$@"
  reject web app mention
  resolve_repo
  check_fields "$ISSUE_FIELDS"
  want_json || { text=true; OPTS[json]="number,state,title,labels,updatedAt"; }
  state="$(opt state)"; state="${state:-open}"
  limit="$(opt limit)"; limit="${limit:-30}"
  [[ "$limit" =~ ^[0-9]+$ ]] || die "--limit は数で指定してください"
  case "$state" in open|closed|all) ;; *) die "--state は open・closed・all です" ;; esac
  if has_opt search; then
    q="repo:$REPO is:issue"
    case "$state" in open) q+=" is:open" ;; closed) q+=" is:closed" ;; esac
    while read -r l; do [[ -n "$l" ]] && q+=" label:\"$l\""; done < <(opt_list label)
    has_opt author && q+=" author:$(opt author)"
    has_opt assignee && q+=" assignee:$(opt assignee)"
    has_opt milestone && q+=" milestone:\"$(opt milestone)\""
    q+=" $(opt search)"
    [[ "$(opt search)" == *sort:* ]] || q+=" sort:created-desc"
    items="$(list_limited 'true' "$limit" -X GET search/issues -f q="$q")" || exit 1
  else
    local args=(-X GET "repos/$REPO/issues" -f state="$state")
    has_opt label && args+=(-f labels="$(opt_list label | paste -sd, -)")
    has_opt author && args+=(-f creator="$(opt author)")
    has_opt assignee && args+=(-f assignee="$(opt assignee)")
    if has_opt milestone; then
      case "$(opt milestone)" in
        none|'*') args+=(-f milestone="$(opt milestone)") ;;
        *) args+=(-f milestone="$(milestone_number "$(opt milestone)")") || exit 1 ;;
      esac
    fi
    # REST の Issue の一覧には PR も入るので除く
    items="$(list_limited '.pull_request == null' "$limit" "${args[@]}")" || exit 1
  fi
  recs="$(mktemp "$TMPD/recs.XXXXXX")"
  if has_field comments; then
    while read -r it; do issue_extras <<<"$it" >>"$recs" || exit 1; done < <(jq -c '.[]' <<<"$items")
    items="$(jq -cs '.' "$recs")"
  fi
  map_fields issue <<<"$items" >"$TMPD/out" || exit 1
  if [[ "$text" == true ]]; then
    jq -r '.[] | [.number, .state, .title, ([.labels[].name] | join(", ")), .updatedAt] | @tsv' "$TMPD/out"
  else
    out_json <"$TMPD/out"
  fi
}

issue_view() {
  local n
  parse_args "json jq repo" "comments web" "q:jq R:repo c:comments w:web" "$@"
  reject web
  resolve_repo
  check_fields "$ISSUE_FIELDS"
  n="$(issue_number "${ARGS[0]:-}")" || exit 1
  if want_json; then
    api "repos/$REPO/issues/$n" | issue_extras | map_fields issue | out_json
    return
  fi
  # 文字の表示（本物の gh の、端末でないときの形に合わせる）
  OPTS[json]="number,title,state,author,labels,assignees,milestone,url,body"
  has_opt comments && OPTS[json]+=",comments"
  api "repos/$REPO/issues/$n" | issue_extras | map_fields issue | jq -r --arg c "$(opt comments)" '
    "title:\t\(.title)", "state:\t\(.state)", "author:\t\(.author.login)",
    "labels:\t\([.labels[].name] | join(", "))", "assignees:\t\([.assignees[].login] | join(", "))",
    "milestone:\t\(.milestone.title // "")", "number:\t\(.number)", "url:\t\(.url)", "--", .body,
    (if $c == "true" then ((.comments // [])[] | "--", "author:\t\(.author.login)", "created:\t\(.createdAt)", "--", .body) else empty end)'
}

issue_create() {
  local f l payload
  parse_args "title body body-file label assignee milestone project template recover repo" "web editor" \
    "t:title b:body F:body-file l:label a:assignee m:milestone p:project T:template e:editor w:web R:repo" "$@"
  reject project template recover web editor
  resolve_repo
  has_opt title || die "--title を指定してください"
  f="$(body_file)"; [[ -n "$f" ]] || { f="$TMPD/empty"; : >"$f"; }
  # 本文は長くなりうるので、引数でなくファイルで受け渡す
  payload="$TMPD/payload"
  jq -cn --arg t "$(opt title)" --rawfile b "$f" '{title: $t, body: $b}' >"$payload"
  if has_opt label; then
    local -a ls; mapfile -t ls < <(opt_list label); check_labels ${ls[@]+"${ls[@]}"}
    opt_list label | jq -Rcs --slurpfile p "$payload" '$p[0] + {labels: (split("\n") | map(select(. != "")))}' >"$payload.2" && mv "$payload.2" "$payload"
  fi
  if has_opt assignee; then
    opt_list assignee | jq -Rcs --slurpfile p "$payload" '$p[0] + {assignees: (split("\n") | map(select(. != "")))}' >"$payload.2" && mv "$payload.2" "$payload"
  fi
  if has_opt milestone; then
    l="$(milestone_number "$(opt milestone)")" || exit 1
    jq -c --argjson m "$l" '. + {milestone: $m}' "$payload" >"$payload.2" && mv "$payload.2" "$payload"
  fi
  api -X POST "repos/$REPO/issues" --input "$payload" | jq -r .html_url
}

issue_comment() { comment_cmd issue "$@"; }
issue_edit() { edit_cmd issue "$@"; }
issue_close() { state_cmd issue close "$@"; }
issue_reopen() { state_cmd issue reopen "$@"; }
