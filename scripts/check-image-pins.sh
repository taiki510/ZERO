#!/usr/bin/env bash
# コンテナイメージの固定を確かめる（#17、#35）。
# Dependabot は deploy/compose.yaml のイメージを更新するが、ワークフロー（.github/workflows/*.yml）の中の
# イメージは見ない。そこで、ワークフローで使うイメージは compose.yaml と同じ参照（タグとダイジェスト）に
# そろえることにし、ここで食い違いを止める。ワークフローでしか使わないイメージ（gitleaks など）も、
# compose.yaml に profiles 付きのサービスとして置き、Dependabot の監視に入れる。
# Dependabot が compose.yaml だけを更新したPRはこの検査で落ちるので、同じPRでワークフロー側もそろえる。
#
# ワークフローの中でイメージとして読むもの：
#   - `image:` の値（services 欄、`container:` の下、アクションの `with:` の引数）
#   - `container:` に直接書いた値（短縮形）。値のない `container:` は、その下に `image:` がなければ落とす
#     （ジョブやサービスの名前としての `container:` は除く）
#   - `uses: docker://<参照>`
#   - `docker run` / `docker create` / `docker pull`（`docker container run`・`docker image pull` も）の
#     イメージの位置の引数。シェルのように引用符・`\`・区切り（`;` `&&` `|` など）を解いて1つずつのコマンドに
#     分け、オプションを読み飛ばしてイメージの引数を取り出し、`image:` の値と同じ基準で確かめる。
#     知らないオプション（docker の全体のオプションを含む）があると、引数の位置を決められないので落とす。
#     ブロック（`run: |`、`>-`）の折り返しと行末の `\`、ブロック記号なしの複数行の値（引用符付きを含む）は
#     つなげて読む
#   - ファイルのどこにあっても、`<名前>@sha256:<64桁>` の形の参照（コメントの中も含む）
# キーは引用符で包んだもの（`"image":`）と、コロンの前に空白があるもの（`image :`）も読む。
# 読めない書き方は通さない側に倒す：`image`・`container` がキーらしく現れたのに上の形で読めなかった行
# （フロー形式の `{image: x}` など）と、`uses: docker://` の形で読めなかった `docker://` は落とす。
# 対象外にするのは、CIの中で作るイメージ `zero:ci-${{ github.run_id }}` だけで、値（docker のコマンドでは
# イメージの位置の引数）との完全一致で判定する。ほかの `${{ }}` を含む値（リポジトリ変数や matrix から渡す
# イメージ）は、ダイジェストで固定されていないものとして落とす。
#
# 残る限界（行ごとに読む簡易な解析なので、ワークフローの変更は関門の独立レビューで見る前提とする）：
#   - YAML のエスケープを使ったキー（`"image"`）、明示キー（`? image`）、マージキーで別の場所から
#     持ち込む値は読まない
#   - シェルスクリプトのファイルの中の docker のコマンド、変数・関数・別名を通した呼び出し（`$DOCKER run`）、
#     `docker` 以外のコマンド（podman など）は読まない。`docker` の語を `d\ocker` のように崩した場合も読まない
#
# 確かめること：
#   1. compose.yaml のイメージは、すべてダイジェスト（@sha256:）で固定されている
#   2. ワークフローのイメージは、すべてダイジェストで固定され、compose.yaml に同じ参照がある
#   3. PostgreSQL のメジャー版は 17（ADR-0001。次のメジャー版への移行は設計判断として扱う）
#
# 使い方: scripts/check-image-pins.sh [compose.yaml のパス] [ワークフローのフォルダ]
#   引数を省くと、リポジトリの deploy/compose.yaml と .github/workflows を調べる。
# 終了コード：問題がなければ 0、あれば 1
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
compose="${1:-$root/deploy/compose.yaml}"
workflows="${2:-$root/.github/workflows}"
postgres_major="17"
# CIの中で `docker build -t` で作るイメージ。レジストリから取ってこないので固定の対象外
built_ref='zero:ci-${{ github.run_id }}'

[[ -f "$compose" ]] || { echo "compose のファイルがありません: $compose" >&2; exit 1; }
[[ -d "$workflows" ]] || { echo "ワークフローのフォルダがありません: $workflows" >&2; exit 1; }

# YAML を行ごとに読み、イメージとして扱う値を「種類<TAB>行番号<TAB>値」で出す。
#   key    : image: / container: / uses: docker:// の値（引用符と行末のコメントは外す。空なら読めない）
#   dimg   : docker run / create / pull のイメージの位置の引数（空なら読めない）
#   dbad   : docker のコマンドを解析できなかった理由
#   unread : image・container・docker:// が現れたのに、決まった形で読めなかった行
# mawk・busybox の awk でも動くよう、POSIX の awk の機能だけを使う。
scan() {
  awk -v built_ref="$built_ref" '
    BEGIN {
      built_compact = built_ref; gsub(/[ \t]/, "", built_compact)
      # docker のオプション。ここにないオプションがあるとイメージの引数の位置を決められないので落とす
      # （新しいオプションを使うときは、値を取るかどうかを確かめてここに足す）
      G_VAL  = "^(-H|--host|--context|-c|--config|-l|--log-level|--tlscacert|--tlscert|--tlskey)$"
      G_BOOL = "^(-D|--debug|--tls|--tlsverify)$"
      R_BOOL = "^(--rm|-d|--detach|-i|--interactive|-t|--tty|--init|--privileged|--read-only|-P|--publish-all|--no-healthcheck|--oom-kill-disable|--disable-content-trust|-q|--quiet|--sig-proxy|--use-api-socket)$"
      R_VAL  = "^(-v|--volume|-w|--workdir|-e|--env|--env-file|--name|--network|--net|--network-alias|-u|--user|--entrypoint|--platform|-p|--publish|--mount|-l|--label|--label-file|--cpus|-c|--cpu-shares|-m|--memory|--memory-swap|--memory-reservation|--pull|--add-host|--cap-add|--cap-drop|--security-opt|--tmpfs|--ulimit|-h|--hostname|--domainname|--pids-limit|--shm-size|--stop-timeout|--stop-signal|--restart|--log-driver|--log-opt|--volumes-from|--device|--dns|--gpus|--ipc|--pid|--runtime|--group-add|--userns|--uts|--cidfile|--cgroupns|--expose|--link|-a|--attach|--health-cmd|--health-interval|--health-retries|--health-timeout|--mac-address|--ip|--ip6|--storage-opt|--sysctl)$"
      P_BOOL = "^(-a|--all-tags|-q|--quiet|--disable-content-trust)$"
      P_VAL  = "^(--platform)$"
      KEY_RE = "^[ \t]*(-[ \t]+)*[\"\047]?(image|container)[\"\047]?[ \t]*:([ \t]|$)"
      USES_RE = "^[ \t]*(-[ \t]+)*[\"\047]?uses[\"\047]?[ \t]*:[ \t]*[\"\047]?docker://"
      UNREAD_RE = "(^|[^A-Za-z0-9_.-])[\"\047]?(image|container)[\"\047]?[ \t]*:"
      ANYKEY_RE = "^[ \t]*(-[ \t]+)*(\"[^\"]*\"|\047[^\047]*\047|[^ \t#\"\047-][^:#]*)[ \t]*:([ \t]|$)"
      BLOCK_RE = "(:|^[ \t]*-)[ \t]*[|>][-+0-9]*[ \t]*$"
      depth = 0
    }
    function trim(s) { sub(/^[ \t]+/, "", s); sub(/[ \t\r]+$/, "", s); return s }
    function indent(s) { match(s, /^[ ]*/); return RLENGTH }
    function lead(s) { match(s, /^[ \t]*(-[ \t]+)*/); return RLENGTH }
    function unquote(s) {
      if (length(s) >= 2 && ((substr(s, 1, 1) == "\"" && substr(s, length(s), 1) == "\"") || (substr(s, 1, 1) == "\047" && substr(s, length(s), 1) == "\047")))
        s = substr(s, 2, length(s) - 2)
      return s
    }
    # YAML のコメントを外す。語の頭で始まる引用符の中の # はコメントとみなさない
    function ynocomment(s,   i, n, c, q, prev) {
      q = ""; n = length(s)
      for (i = 1; i <= n; i++) {
        c = substr(s, i, 1)
        if (q == "\"") { if (c == "\\") i++; else if (c == "\"") q = ""; continue }
        if (q == "\047") { if (c == "\047") q = ""; continue }
        prev = (i == 1) ? " " : substr(s, i - 1, 1)
        if ((c == "\"" || c == "\047") && prev ~ /[ \t\[{,]/) { q = c; continue }
        if (c == "#" && prev ~ /[ \t]/) return substr(s, 1, i - 1)
      }
      return s
    }
    function emit(kind, ln, v) { printf "%s\t%d\t%s\n", kind, ln, v }
    function T(j) { return (j <= nt) ? tok[j] : "" }
    function optname(o) { sub(/=.*$/, "", o); return o }
    # docker run / create / pull の、オプションを読み飛ばした後のイメージの引数を出す
    function parse_image(j, ln, isrun,   o, name) {
      while (j <= nt && T(j) ~ /^-/) {
        o = T(j)
        if (o == "--") { j++; break }
        name = optname(o)
        if (isrun && o ~ /^-[a-zA-Z][a-zA-Z]+$/) {
          if (o ~ /^-[ditPq]+$/) { j++; continue }          # -it のような真偽のオプションのまとめ書き
          if (("-" substr(o, 2, 1)) ~ R_VAL) { j++; continue } # -eX=1 のような値の続け書き
          emit("dbad", ln, "オプション " o " を解析できません"); return
        }
        if (name ~ (isrun ? R_BOOL : P_BOOL)) { j++; continue }
        if (name ~ (isrun ? R_VAL : P_VAL)) { j += (o ~ /=/) ? 1 : 2; continue }
        emit("dbad", ln, "オプション " o " を解析できません"); return
      }
      o = T(j)
      if (o == built_compact) o = built_ref
      emit("dimg", ln, o)
    }
    # 1つのコマンド（tok[1..nt]）の中の docker を調べる
    function analyze(ln,   i, j, o, name, sc) {
      for (i = 1; i <= nt; i++) {
        if (tok[i] != "docker" && tok[i] !~ /\/docker$/) continue
        j = i + 1
        while (j <= nt && T(j) ~ /^-/) {
          o = T(j); name = optname(o)
          if (name ~ G_BOOL) j++
          else if (name ~ G_VAL) j += (o ~ /=/) ? 1 : 2
          else { emit("dbad", ln, "docker の全体のオプション " o " を解析できません"); j = -1; break }
        }
        if (j < 0) continue
        sc = T(j)
        if (sc == "container" && T(j + 1) ~ /^(run|create)$/) { j++; sc = T(j) }
        else if (sc == "image" && T(j + 1) == "pull") { j++; sc = "pull" }
        if (sc == "run" || sc == "create") parse_image(j + 1, ln, 1)
        else if (sc == "pull") parse_image(j + 1, ln, 0)
      }
    }
    # ${{ ... }} の中の空白を詰める（シェルの語の区切りと取り違えないため）
    function compact(s,   out, e) {
      out = ""
      while (match(s, /\$\{\{[^}]*\}\}/)) {
        e = substr(s, RSTART, RLENGTH); gsub(/[ \t]/, "", e)
        out = out substr(s, 1, RSTART - 1) e; s = substr(s, RSTART + RLENGTH)
      }
      return out s
    }
    # シェルのように語に分け、コマンドの区切りごとに analyze する。dry なら分けるだけ（コメントの有無を sh_comment に）
    function shell_scan(text, ln, dry,   i, n, c, q, tk, intok) {
      text = compact(text); nt = 0; tk = ""; intok = 0; q = ""; sh_comment = 0; n = length(text)
      for (i = 1; i <= n; i++) {
        c = substr(text, i, 1)
        if (q == "\047") { if (c == "\047") q = ""; else tk = tk c; continue }
        if (q == "\"") {
          if (c == "\\" && i < n) { i++; tk = tk substr(text, i, 1); continue }
          if (c == "\"") q = ""; else tk = tk c
          continue
        }
        if (c == "\047" || c == "\"") { q = c; intok = 1; continue }
        if (c == "\\") { if (i < n) { i++; tk = tk substr(text, i, 1) } intok = 1; continue }
        if (c == " " || c == "\t") { if (intok) { tok[++nt] = tk; tk = ""; intok = 0 } continue }
        if (c ~ /[;&|()`<>]/) {
          if (intok) { tok[++nt] = tk; tk = ""; intok = 0 }
          if (!dry) analyze(ln)
          nt = 0; continue
        }
        if (c == "#" && !intok) { sh_comment = 1; break }
        tk = tk c; intok = 1
      }
      if (intok) tok[++nt] = tk
      if (!dry) analyze(ln)
      nt = 0
    }
    function has_comment(s) { shell_scan(s, 0, 1); return sh_comment }
    function flush() { if (cur != "") shell_scan(cur, curln, 0); cur = "" }
    function close_container() {
      if (cpend && !cseen) emit("key", cln, "")
      cpend = 0
    }
    # ブロックの外の1つの論理行（複数行の値はつなげたもの）を読む
    function logical(text, ln,   body, col, key, v, parent, isname) {
      body = ynocomment(text)
      col = lead(body)
      if (match(body, ANYKEY_RE)) {
        key = substr(body, col + 1, RLENGTH - col); sub(/[ \t]*:[ \t]*$/, "", key); key = unquote(key)
        while (depth > 0 && lvl_ind[depth] >= col) depth--
        parent = (depth > 0) ? lvl_key[depth] : ""
        depth++; lvl_ind[depth] = col; lvl_key[depth] = key
        v = trim(substr(body, RSTART + RLENGTH))
      } else { key = ""; v = trim(substr(body, col + 1)) }
      if (body ~ KEY_RE) {
        v = unquote(v)
        # ジョブやサービスの名前としての image: / container:（値なし）はキーではない
        isname = (v == "" && (parent == "jobs" || parent == "services"))
        if (key == "container" && v == "" && !isname) { close_container(); cpend = 1; cind = col; cln = ln; cseen = 0 }
        else if (!isname) {
          if (key == "image" && cpend && col > cind) cseen = 1
          emit("key", ln, v)
        }
      } else if (body ~ USES_RE) {
        match(body, USES_RE); v = trim(substr(body, RSTART + RLENGTH)); sub(/["\047]$/, "", v)
        emit("key", ln, "docker://" v)
      } else {
        if (body ~ UNREAD_RE || body ~ /docker:\/\//) emit("unread", ln, trim(body))
        if (v != "") shell_scan(unquote(v), ln, 0)
      }
    }
    {
      line = $0; sub(/\r$/, "", line)
      if (inblock) {
        if (line ~ /^[ \t]*$/) { flush(); next }
        ind = indent(line)
        if (ind > blockpar && (blockind < 0 || ind >= blockind)) {
          if (blockind < 0) blockind = ind
          content = substr(line, blockind + 1)
          if (content ~ /docker:\/\//) emit("unread", NR, trim(content))
          if (style == ">" && ind == blockind && cur != "") { cur = cur " " content; next }
          if (style == "|" && cur ~ /\\$/ && !has_comment(cur)) { sub(/\\$/, "", cur); cur = cur " " content; next }
          flush(); cur = content; curln = NR; next
        }
        flush(); inblock = 0
      }
      if (line ~ /^[ \t]*(#.*)?$/) next
      ind = indent(line)
      if (pl != "") {
        # ブロック記号なしの複数行の値：キーより深い行は値の続き
        if (ind > plind && ind != plcol) { pl = pl " " trim(line); next }
        logical(pl, plln); pl = ""
      }
      if (cpend && ind <= cind) close_container()
      body = ynocomment(line)
      if (body ~ BLOCK_RE) {
        logical(line, NR)
        inblock = 1; blockind = -1; blockpar = ind; cur = ""
        style = (body ~ /\|[-+0-9]*[ \t]*$/) ? "|" : ">"
        next
      }
      # 値のないキー（アンカーやタグだけのものを含む）と、「-」だけの行は、その下に入れ子が続くのですぐ読む
      if (body ~ /^[ \t]*-[ \t]*$/ || (match(body, ANYKEY_RE) && trim(substr(body, RSTART + RLENGTH)) ~ /^([&!][^ \t]*)?$/)) { logical(line, NR); next }
      pl = line; plln = NR; plind = ind
      plcol = match(body, ANYKEY_RE) ? lead(body) : -1
    }
    END {
      if (inblock) flush()
      if (pl != "") logical(pl, plln)
      close_container()
    }
  ' "$1"
}
digest_re='@sha256:[0-9a-f]{64}$'
# ファイルのどこにあっても拾う、ダイジェスト付きの参照
pinned_tokens() {
  grep -noE '[A-Za-z0-9][A-Za-z0-9._/:-]*@sha256:[0-9a-f]{64}' "$1" | sed -E 's|^([0-9]+):(docker://)?|\1\t|' || true
}

errors=()
unread_msg="にイメージの指定らしい書き方がありますが、決まった形で読めません（\`image: <参照>\` のように1行に書いてください）"

compose_scanned="$(scan "$compose")"
compose_images="$(awk -F'\t' '$1 == "key" && $3 != "" { print $3 }' <<<"$compose_scanned")"
[[ -n "$compose_images" ]] || errors+=("compose.yaml からイメージを1つも読めません: $compose")
while IFS=$'\t' read -r kind ln val; do
  case "$kind" in
    key) [[ -z "$val" ]] && errors+=("compose.yaml:${ln} のイメージの値を読めません（同じ行に参照を書いてください）") ;;
    unread) errors+=("compose.yaml:${ln} ${unread_msg}: $val") ;;
  esac
done <<<"$compose_scanned"
while IFS= read -r ref; do
  [[ -z "$ref" ]] && continue
  if [[ ! "$ref" =~ $digest_re ]]; then
    errors+=("compose.yaml のイメージがダイジェストで固定されていません: $ref")
  fi
  name="${ref%%@*}"; repo="${name%:*}"; tag="${name##*:}"
  # タグがない参照（レジストリのポート番号の : だけがある場合を含む）
  if [[ "$name" == "$repo" || "$tag" == */* ]]; then repo="$name"; tag=""; fi
  if [[ "${repo##*/}" == "postgres" && ! "$tag" =~ ^${postgres_major}($|[.-]) ]]; then
    errors+=("PostgreSQL のメジャー版が ${postgres_major} ではありません: $ref（移行は設計判断として ADR で扱う）")
  fi
done <<<"$compose_images"

check_ref() { # <場所> <参照> [<種類の説明（例：docker のコマンドの）>]
  local where="$1" ref="${2#docker://}" label="${3:-}"
  [[ "$ref" == "$built_ref" ]] && return 0
  if [[ -z "$ref" ]]; then
    errors+=("${where} の${label}イメージの値を読めません（同じ行に参照を書いてください）")
  elif [[ ! "$ref" =~ $digest_re ]]; then
    errors+=("${where} の${label}イメージがダイジェストで固定されていません: $ref")
  elif ! grep -qxF -- "$ref" <<<"$compose_images"; then
    errors+=("${where} の${label}イメージが compose.yaml と一致しません（Dependabot の更新が漏れます）: $ref")
  fi
}

shopt -s nullglob
wf_files=("$workflows"/*.yml "$workflows"/*.yaml)
for f in "${wf_files[@]}"; do
  rel="${f#"$root"/}"
  scanned="$(scan "$f")"
  while IFS=$'\t' read -r kind ln val; do
    [[ -z "$kind" ]] && continue
    case "$kind" in
      key) check_ref "${rel}:${ln}" "$val" ;;
      dimg) check_ref "${rel}:${ln}" "$val" " docker のコマンドの" ;;
      dbad) errors+=("${rel}:${ln} の docker のコマンドのイメージの引数を決められません: $val（scripts/check-image-pins.sh のオプションの一覧を確かめてください）") ;;
      unread) errors+=("${rel}:${ln} ${unread_msg}: $val") ;;
    esac
  done <<<"$scanned"
  while IFS=$'\t' read -r ln ref; do
    [[ -z "$ref" ]] && continue
    check_ref "${rel}:${ln}" "$ref"
  done < <(pinned_tokens "$f")
done

if [[ ${#errors[@]} -gt 0 ]]; then
  echo "コンテナイメージの固定に問題があります:"
  printf '%s\n' "${errors[@]}" | awk '!seen[$0]++' | sed 's/^/  - /'
  echo "ワークフローのイメージは deploy/compose.yaml と同じ参照（タグとダイジェスト）にそろえてください。"
  echo "ワークフローでしか使わないイメージは、compose.yaml に profiles 付きのサービスとして置きます（gitleaks の例を参照）。"
  exit 1
fi
echo "コンテナイメージの固定: 問題はありません。"
