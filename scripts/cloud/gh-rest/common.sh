# shellcheck shell=bash
# scripts/cloud/gh-path/gh の共通部分（#675）：リポジトリの決め方、引数の読み方、REST の呼び方、--json・--jq の出し方。
# REST は本物の gh の gh api で呼ぶ（認証と中継は本物の gh に任せる）。本物の gh の場所は ZERO_REAL_GH。

die() { echo "gh（REST）: $*" >&2; exit 1; }
unsupported() { die "$1 は、クラウドの gh（scripts/cloud/gh-path/gh。GraphQL の代わりに REST を使う）では使えません。${2:-}"; }

TMPD="$(mktemp -d)" || die "一時フォルダを作れません"
trap 'rm -rf "$TMPD"' EXIT

# api <gh api の引数...>：本物の gh api を呼ぶ。失敗したら応答をエラー出力に出して 1 を返す
api() {
  local out
  if out="$("$ZERO_REAL_GH" api "$@")"; then
    printf '%s\n' "$out"
  else
    [[ -n "$out" ]] && printf '%s\n' "$out" >&2
    return 1
  fi
}

# get_all <パス>：全ページを読んで1つの配列にする
get_all() {
  local p="$1" sep='?'
  [[ "$p" == *\?* ]] && sep='&'
  api --paginate "${p}${sep}per_page=100" | jq -cs 'add // []'
}

# list_limited <jq の絞り込み> <最大件数> <gh api の引数（-X GET と -f …）...>
# ページを順に読み、絞り込んだものを最大件数まで1つの配列にする。検索（search/issues）の応答は .items を見る
list_limited() {
  local filter="$1" limit="$2" page=1 got=0 n chunk f
  shift 2
  f="$(mktemp "$TMPD/list.XXXXXX")"
  while :; do
    chunk="$(api "$@" -f per_page=100 -f page="$page" | jq -c 'if type == "object" then .items else . end')" || return 1
    printf '%s\n' "$chunk" >>"$f"
    n="$(jq 'length' <<<"$chunk")"
    got=$((got + $(jq "map(select($filter)) | length" <<<"$chunk")))
    ((n < 100 || got >= limit)) && break
    ((++page))
    # 検索は1000件（10ページ）までしか読めない
    [[ "$*" == *search/* ]] && ((page > 10)) && break
  done
  jq -cs --argjson l "$limit" "add | map(select($filter)) | .[:\$l]" "$f"
}

# ---- リポジトリ ----
# -R・GH_REPO・origin の URL の順に決める。クラウドの origin は中継の URL（http://…/git/<owner>/<name>）なので、
# URL の最後の2つの部分を owner/name とみなす
resolve_repo() {
  local r="${OPTS[repo]:-${GH_REPO:-}}" url
  if [[ -z "$r" ]]; then
    url="$(git remote get-url origin 2>/dev/null)" \
      || die "リポジトリを決められません（origin がない）。-R <owner>/<name> か GH_REPO で指定してください"
    url="${url%/}"; url="${url%.git}"; url="${url//:/\/}"
    r="${url%/*}"; r="${r##*/}/${url##*/}"
  fi
  r="${r#https://github.com/}"
  [[ "$r" =~ ^[^/]+/[^/]+/[^/]+$ ]] && r="${r#*/}"
  [[ "$r" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]] || die "リポジトリの名前を読めません（$r）"
  REPO="$r"
}

# ---- 引数 ----
# parse_args "<値を取る名前...>" "<値を取らない名前...>" "<短い名前:長い名前...>" 引数...
# --name 値・--name=値・-x 値を受ける。繰り返したもの（--label a --label b）は区切りの文字（0x1f）でつなぐ。
# 改行でつながないのは、--body・--comment などの1つの値が改行を含むため（#679 のレビュー）。位置引数は ARGS。
# 値を取らない名前の --name=true・--name=false も受ける（false なら指定しなかったのと同じ）
declare -A OPTS=()
ARGS=()
parse_args() {
  local valued=" $1 " bools=" $2 " shorts=" $3 " a name m
  shift 3
  while (($#)); do
    a="$1"; shift
    case "$a" in
      --) ARGS+=("$@"); break ;;
      --*=*)
        name="${a%%=*}"; name="${name#--}"
        if [[ "$bools" == *" $name "* ]]; then
          case "${a#*=}" in true) add_opt "$name" true ;; false) unset "OPTS[$name]" ;; *) die "--$name の値は true か false です" ;; esac
          continue
        fi
        [[ "$valued" == *" $name "* ]] || die "知らないオプションです：--$name"
        add_opt "$name" "${a#*=}"; continue ;;
      --*) name="${a#--}" ;;
      -[A-Za-z])
        m="${shorts##* ${a#-}:}"
        [[ "$m" != "$shorts" ]] || die "知らないオプションです：$a"
        name="${m%% *}" ;;
      -*) die "この書き方のオプションは読めません：$a（-L 5 のように、値を分けて書いてください）" ;;
      *) ARGS+=("$a"); continue ;;
    esac
    if [[ "$valued" == *" $name "* ]]; then
      (($#)) || die "--$name に値がありません"
      add_opt "$name" "$1"; shift
    elif [[ "$bools" == *" $name "* ]]; then
      add_opt "$name" true
    else
      die "知らないオプションです：--$name"
    fi
  done
}
SEP=$'\x1f'
add_opt() { if [[ -n "${OPTS[$1]+x}" ]]; then OPTS[$1]+="$SEP$2"; else OPTS[$1]="$2"; fi; }
has_opt() { [[ -n "${OPTS[$1]+x}" ]]; }
# opt <名前>：最後に指定した値
opt() { [[ -n "${OPTS[$1]+x}" ]] && printf '%s' "${OPTS[$1]##*"$SEP"}"; return 0; }
# opt_list <名前>：繰り返しとカンマで分けた値を1行に1つ
opt_list() {
  has_opt "$1" || return 0
  tr ",$SEP" '\n\n' <<<"${OPTS[$1]}" | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//' | grep -v '^$' || true
}
# reject <名前...>：使えないオプションが指定されていれば止める
reject() { local o; for o in "$@"; do has_opt "$o" && unsupported "--$o"; done; return 0; }

# ---- --json・--jq ----
want_json() { has_opt json; }
fields_json() { jq -cn --arg f "$(opt json)" '$f | split(",") | map(gsub("^\\s+|\\s+$"; "")) | map(select(. != ""))'; }
has_field() { [[ ",$(opt json | tr -d ' ')," == *",$1,"* ]]; }
need_any_field() { local f; for f in "$@"; do has_field "$f" && return 0; done; return 1; }
# check_fields "<使える項目...>"：知らない項目があれば止める（本物の gh と同じく、黙って null を返さない）
check_fields() {
  has_opt jq && ! want_json && die "--jq は --json と一緒に使ってください"
  want_json || return 0
  [[ -n "$(opt json | tr -d ' ,')" ]] || die "--json に項目を指定してください。使える項目：$1"
  local f
  while read -r f; do
    [[ " $1 " == *" $f "* ]] || die "Unknown JSON field: \"$f\"（使える項目：$1）"
  done < <(fields_json | jq -r '.[]')
}
# out_json：標準入力の JSON を、--jq があれば jq で（文字列はそのまま）、なければ本物の gh と同じく、端末なら整えて、
# そうでなければ1行で出す
out_json() { if has_opt jq; then jq -rc "$(opt jq)"; elif [[ -t 1 ]]; then jq .; else jq -c .; fi; }
# map_fields <pr|issue>：標準入力の記録（1件か配列）を、--json の項目にする
map_fields() {
  local fn=pr_fields
  [[ "$1" == issue ]] && fn=issue_fields
  jq -c -L "$GH_REST_LIB" --argjson f "$(fields_json)" --arg repo "$REPO" \
    "include \"fields\"; if type == \"array\" then map($fn(\$f; \$repo)) else $fn(\$f; \$repo) end" 2>"$TMPD/jqerr" \
    || die "$(sed -E 's/^jq: error \(at [^)]*\): //' "$TMPD/jqerr")"
}

# ---- 番号 ----
# same_repo_url <引数>：URL なら、このリポジトリのものか確かめる（別のリポジトリの同じ番号に書かないように）
same_repo_url() {
  [[ "${1:-}" == http*://* ]] || return 0
  local r="${1#*://}"; r="${r#*/}"; r="${r%%/issues/*}"; r="${r%%/pull/*}"
  [[ "${r,,}" == "${REPO,,}" ]] || die "別のリポジトリの URL です（$r）。このリポジトリ（$REPO）の番号を指定してください"
}
# enc_ref <ブランチ名>：REST のパスに入れる形にする（/ で分けた部分ごとに符号化する。gh api は # から後ろを捨て、
# GitHub は %xx を戻して読むので、そのまま入れると別のブランチに届く。#679 のレビュー）
enc_ref() { jq -rn --arg s "$1" '$s | split("/") | map(@uri) | join("/")'; }
# issue_number <引数>：番号・#番号・Issue の URL から番号
issue_number() {
  local a="${1:-}"
  same_repo_url "$a"
  a="${a#\#}"; [[ "$a" == http*://*/issues/* || "$a" == http*://*/pull/* ]] && { a="${a##*/issues/}"; a="${a##*/pull/}"; a="${a%%[/?#]*}"; }
  [[ "$a" =~ ^[0-9]+$ ]] || die "番号を読めません：${1:-（なし）}"
  printf '%s\n' "$a"
}
# pr_number <引数>：番号・#番号・URL・ブランチ名から PR の番号。引数がなければ今のブランチの PR（開いているものを先に）
pr_number() {
  local a="${1:-}" b n
  if [[ -z "$a" ]]; then
    b="$(git branch --show-current 2>/dev/null)"
    [[ -n "$b" ]] || die "今のブランチを決められません。PR の番号を指定してください"
  else
    same_repo_url "$a"
    a="${a#\#}"
    [[ "$a" == http*://*/pull/* ]] && { a="${a##*/pull/}"; a="${a%%[/?#]*}"; }
    [[ "$a" =~ ^[0-9]+$ ]] && { printf '%s\n' "$a"; return 0; }
    b="$a"
  fi
  n="$(api -X GET "repos/$REPO/pulls" -f head="${REPO%%/*}:$b" -f state=all -f per_page=100 \
    | jq -r 'sort_by(.state != "open") | .[0].number // empty')" || exit 1
  [[ -n "$n" ]] || die "ブランチ $b の PR が見つかりません"
  printf '%s\n' "$n"
}

# ---- 本文・ラベル・マイルストーン ----
# body_file：--body-file（- は標準入力）か --body を一時ファイルに書き、そのパスを出す。どちらもなければ空
body_file() {
  local f
  if has_opt body-file; then
    f="$(mktemp "$TMPD/body.XXXXXX")"
    if [[ "$(opt body-file)" == - ]]; then cat >"$f"; else cat -- "$(opt body-file)" >"$f" || die "本文のファイルを読めません：$(opt body-file)"; fi
    printf '%s\n' "$f"
  elif has_opt body; then
    f="$(mktemp "$TMPD/body.XXXXXX")"
    printf '%s' "$(opt body)" >"$f"
    printf '%s\n' "$f"
  fi
}
# add_labels <番号> <ラベル...>
# check_labels <ラベル...>：ないラベルがあれば止める（本物の gh と同じく、作る・足す前に）。ほかの失敗も止める
check_labels() {
  local l
  for l in "$@"; do
    [[ -z "$l" ]] && continue
    if ! api "repos/$REPO/labels/$(jq -rn --arg s "$l" '$s | @uri')" >/dev/null 2>"$TMPD/label-err"; then
      grep -q 'HTTP 404' "$TMPD/label-err" && die "could not add label: '$l' not found"
      cat "$TMPD/label-err" >&2; die "ラベル $l を確かめられません"
    fi
  done
}
add_labels() {
  local n="$1"; shift
  (($#)) || return 0
  check_labels "$@"
  printf '%s\n' "$@" | jq -Rcs '{labels: (split("\n") | map(select(. != "")))}' \
    | api -X POST "repos/$REPO/issues/$n/labels" --input - >/dev/null
}
# remove_labels <番号> <ラベル...>：付いていないラベルは飛ばす
remove_labels() {
  local n="$1" l enc
  shift
  for l in "$@"; do
    enc="$(jq -rn --arg s "$l" '$s | @uri')"
    if ! api -X DELETE "repos/$REPO/issues/$n/labels/$enc" >/dev/null 2>"$TMPD/err"; then
      grep -q 'Label does not exist\|HTTP 404' "$TMPD/err" || { cat "$TMPD/err" >&2; return 1; }
    fi
  done
}
# milestone_number <名前>：マイルストーンの名前から番号
milestone_number() {
  local n
  n="$(api -X GET "repos/$REPO/milestones" -f state=all -f per_page=100 | jq -r --arg t "$1" 'map(select(.title == $t)) | .[0].number // empty')" || exit 1
  [[ -n "$n" ]] || die "マイルストーンが見つかりません：$1"
  printf '%s\n' "$n"
}
# post_comment <番号> <本文のファイル>：コメントを書き、その URL を出す
post_comment() {
  jq -n --rawfile b "$2" '{body: $b}' | api -X POST "repos/$REPO/issues/$1/comments" --input - | jq -r '.html_url'
}
# comment_cmd <引数...>：gh pr comment・gh issue comment
comment_cmd() {
  local kind="$1" n f
  shift
  parse_args "body body-file repo" "edit-last web editor" "b:body F:body-file R:repo e:editor w:web" "$@"
  reject edit-last web editor
  resolve_repo
  if [[ "$kind" == pr ]]; then n="$(pr_number "${ARGS[0]:-}")" || exit 1; else n="$(issue_number "${ARGS[0]:-}")" || exit 1; fi
  f="$(body_file)"
  [[ -n "$f" ]] || die "--body か --body-file を指定してください"
  post_comment "$n" "$f"
}
# edit_cmd <pr|issue> <引数...>：gh pr edit・gh issue edit
edit_cmd() {
  local kind="$1" n f patch='{}' l
  shift
  parse_args "title body body-file base add-label remove-label add-assignee remove-assignee add-reviewer remove-reviewer milestone add-project remove-project repo" \
    "remove-milestone" "t:title b:body F:body-file B:base m:milestone R:repo" "$@"
  reject add-project remove-project
  resolve_repo
  if [[ "$kind" == pr ]]; then n="$(pr_number "${ARGS[0]:-}")" || exit 1; else n="$(issue_number "${ARGS[0]:-}")" || exit 1; fi
  has_opt title && patch="$(jq -c --arg t "$(opt title)" '. + {title: $t}' <<<"$patch")"
  f="$(body_file)"
  [[ -n "$f" ]] && patch="$(jq -c --rawfile b "$f" '. + {body: $b}' <<<"$patch")"
  if has_opt milestone; then patch="$(jq -c --argjson m "$(milestone_number "$(opt milestone)")" '. + {milestone: $m}' <<<"$patch")"; fi
  has_opt remove-milestone && patch="$(jq -c '. + {milestone: null}' <<<"$patch")"
  if [[ "$patch" != '{}' ]]; then api -X PATCH "repos/$REPO/issues/$n" --input - <<<"$patch" >/dev/null || exit 1; fi
  if has_opt base; then
    [[ "$kind" == pr ]] || die "--base は PR だけに使えます"
    jq -n --arg b "$(opt base)" '{base: $b}' | api -X PATCH "repos/$REPO/pulls/$n" --input - >/dev/null || exit 1
  fi
  mapfile -t l < <(opt_list add-label); add_labels "$n" ${l[@]+"${l[@]}"} || exit 1
  mapfile -t l < <(opt_list remove-label); remove_labels "$n" ${l[@]+"${l[@]}"} || exit 1
  mapfile -t l < <(opt_list add-assignee)
  ((${#l[@]})) && { printf '%s\n' "${l[@]}" | jq -Rcs '{assignees: (split("\n") | map(select(. != "")))}' | api -X POST "repos/$REPO/issues/$n/assignees" --input - >/dev/null || exit 1; }
  mapfile -t l < <(opt_list remove-assignee)
  ((${#l[@]})) && { printf '%s\n' "${l[@]}" | jq -Rcs '{assignees: (split("\n") | map(select(. != "")))}' | api -X DELETE "repos/$REPO/issues/$n/assignees" --input - >/dev/null || exit 1; }
  if [[ "$kind" == pr ]]; then
    mapfile -t l < <(opt_list add-reviewer)
    ((${#l[@]})) && { printf '%s\n' "${l[@]}" | jq -Rcs '{reviewers: (split("\n") | map(select(. != "")))}' | api -X POST "repos/$REPO/pulls/$n/requested_reviewers" --input - >/dev/null || exit 1; }
    mapfile -t l < <(opt_list remove-reviewer)
    ((${#l[@]})) && { printf '%s\n' "${l[@]}" | jq -Rcs '{reviewers: (split("\n") | map(select(. != "")))}' | api -X DELETE "repos/$REPO/pulls/$n/requested_reviewers" --input - >/dev/null || exit 1; }
  fi
  printf 'https://github.com/%s/%s/%s\n' "$REPO" "$([[ "$kind" == pr ]] && echo pull || echo issues)" "$n"
}
# state_cmd <pr|issue> <close|reopen> <引数...>：gh pr close・reopen、gh issue close・reopen
state_cmd() {
  local kind="$1" action="$2" n f body b
  shift 2
  parse_args "comment reason duplicate-of repo" "delete-branch" "c:comment r:reason d:delete-branch R:repo" "$@"
  reject duplicate-of
  resolve_repo
  if [[ "$kind" == pr ]]; then n="$(pr_number "${ARGS[0]:-}")" || exit 1; else n="$(issue_number "${ARGS[0]:-}")" || exit 1; fi
  if has_opt comment; then
    f="$(mktemp "$TMPD/body.XXXXXX")"; printf '%s' "$(opt comment)" >"$f"
    post_comment "$n" "$f" >/dev/null || exit 1
  fi
  if [[ "$action" == close ]]; then
    body='{"state": "closed"}'
    if has_opt reason; then
      [[ "$kind" == issue ]] || die "--reason は Issue だけに使えます"
      case "$(opt reason)" in
        completed) body='{"state": "closed", "state_reason": "completed"}' ;;
        "not planned"|not_planned) body='{"state": "closed", "state_reason": "not_planned"}' ;;
        *) die "--reason は completed か \"not planned\" です" ;;
      esac
    fi
  else
    body='{"state": "open"}'
  fi
  if [[ "$kind" == pr ]]; then
    if [[ "$action" == close ]] && has_opt delete-branch; then b="$(api "repos/$REPO/pulls/$n" | head_branch_of)" || exit 1; fi
    api -X PATCH "repos/$REPO/pulls/$n" --input - <<<"$body" >/dev/null || exit 1
    [[ -n "${b:-}" ]] && delete_branch "${b%%$'\t'*}" "${b#*$'\t'}"
  else
    api -X PATCH "repos/$REPO/issues/$n" --input - <<<"$body" >/dev/null || exit 1
  fi
  printf '%s #%s を%s\n' "$([[ "$kind" == pr ]] && echo PR || echo Issue)" "$n" "$([[ "$action" == close ]] && echo 閉じました || echo 開き直しました)"
}
# head_branch_of：標準入力の PR の「ブランチ<TAB>取り込み先」。別のリポジトリから出た PR なら空（このリポジトリの
# 同じ名前のブランチを消さない。本物の gh も、別のリポジトリのブランチは消さない）
head_branch_of() { jq -r 'if (.head.repo.full_name // "" | ascii_downcase) == (.base.repo.full_name | ascii_downcase) then "\(.head.ref)\t\(.base.ref)" else empty end'; }
# delete_branch <ブランチ> <取り込み先>：GitHub のブランチを消す（もうなければ飛ばす）。手元に同じ名前のブランチが
# あれば消す（そのブランチにいれば、本物の gh と同じく取り込み先に切り替えてから）
delete_branch() {
  local b="$1" base="${2:-main}" cur
  if ! api -X DELETE "repos/$REPO/git/refs/heads/$(enc_ref "$b")" >/dev/null 2>"$TMPD/err"; then
    grep -q 'Reference does not exist\|HTTP 422\|HTTP 404' "$TMPD/err" || { cat "$TMPD/err" >&2; return 1; }
  fi
  if git show-ref --verify --quiet "refs/heads/$b" 2>/dev/null; then
    cur="$(git branch --show-current 2>/dev/null)"
    if [[ "$cur" == "$b" ]]; then
      git checkout -q "$base" 2>/dev/null \
        || { echo "手元のブランチ $b を消せません（$base に切り替えられない）" >&2; return 0; }
    fi
    git branch -q -D "$b" || true
  fi
  return 0
}
