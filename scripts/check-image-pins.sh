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
#   - `container:` に直接書いた値（短縮形）
#   - `uses: docker://<参照>`
#   - `docker run` / `docker create` / `docker pull`（`docker container run` などの形も）のコマンド。
#     コマンドの中にダイジェストで固定した参照がなければ落とす。ブロック（`run: |` や `>-`）の中の
#     行の折り返し（`>`）と行末の `\` はつなげて1つのコマンドとして読む
#   - ファイルのどこにあっても、`<名前>@sha256:<64桁>` の形の参照（コメントの中も含む）
# 対象外にするのは、CIの中で作るイメージ `zero:ci-${{ github.run_id }}` だけ。ほかの `${{ }}` を含む値
# （リポジトリ変数や matrix から渡すイメージ）は、ダイジェストで固定されていないものとして落とす。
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
#   key    : image: / container: / uses: docker:// の値（引用符と行末のコメントは外す）
#   docker : docker run / create / pull のコマンド（つなげた1行）
# mawk でも動くよう、POSIX の awk の機能だけを使う。
scan() {
  awk '
    function trim(s) { sub(/^[ \t]+/, "", s); sub(/[ \t\r]+$/, "", s); return s }
    function nocomment(s) { sub(/(^|[ \t]+)#.*$/, "", s); return s }
    function unquote(s) {
      if (length(s) >= 2 && ((substr(s, 1, 1) == "\"" && substr(s, length(s), 1) == "\"") || (substr(s, 1, 1) == "\047" && substr(s, length(s), 1) == "\047")))
        s = substr(s, 2, length(s) - 2)
      return s
    }
    function indent(s) { match(s, /^[ ]*/); return RLENGTH }
    function emit_docker(text, ln) {
      text = nocomment(text)
      if (text ~ /(^|[^A-Za-z0-9_-])docker[ \t]+((container[ \t]+)?(run|create)|(image[ \t]+)?pull)([ \t]|$)/)
        printf "docker\t%d\t%s\n", ln, trim(text)
    }
    function flush() { if (cur != "") emit_docker(cur, curln); cur = "" }
    {
      line = $0; sub(/\r$/, "", line)
      if (inblock) {
        if (line ~ /^[ \t]*$/) { flush(); next }
        ind = indent(line)
        if (blockind < 0) blockind = ind
        if (ind >= blockind) {
          content = substr(line, blockind + 1)
          if (style == ">" && ind == blockind && cur != "" ) { cur = cur " " content; next }
          if (style == "|" && cur ~ /\\[ \t]*$/) { sub(/\\[ \t]*$/, "", cur); cur = cur " " content; next }
          flush(); cur = content; curln = NR; next
        }
        flush(); inblock = 0
      }
      body = nocomment(line)
      if (match(body, /^[ \t]*(-[ \t]+)?(image|container):([ \t]|$)/)) {
        key = substr(body, RSTART, RLENGTH); sub(/^[ \t]*(-[ \t]+)?/, "", key); sub(/:.*$/, "", key)
        v = unquote(trim(substr(body, RSTART + RLENGTH)))
        # container: の下に書く形（値なし）は、下の image: で読む
        if (!(key == "container" && v == "")) printf "key\t%d\t%s\n", NR, v
      } else if (match(body, /^[ \t]*(-[ \t]+)?uses:[ \t]*["\047]?docker:\/\//)) {
        v = unquote(trim(substr(body, RSTART + RLENGTH)))
        sub(/["\047]$/, "", v)
        printf "key\t%d\t%s\n", NR, v
      }
      if (body ~ /:[ \t]*[|>][-+0-9]*[ \t]*$/) {
        inblock = 1; blockind = -1; cur = ""
        style = (body ~ /:[ \t]*\|[-+0-9]*[ \t]*$/) ? "|" : ">"
        next
      }
      emit_docker(line, NR)
    }
    END { if (inblock) flush() }
  ' "$1"
}
digest_re='@sha256:[0-9a-f]{64}$'
# ファイルのどこにあっても拾う、ダイジェスト付きの参照
pinned_tokens() {
  grep -noE '[A-Za-z0-9][A-Za-z0-9._/:-]*@sha256:[0-9a-f]{64}' "$1" | sed -E 's|^([0-9]+):(docker://)?|\1\t|' || true
}

errors=()

compose_images="$(scan "$compose" | awk -F'\t' '$1 == "key" && $3 != "" { print $3 }')"
[[ -n "$compose_images" ]] || errors+=("compose.yaml からイメージを1つも読めません: $compose")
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

check_ref() { # <場所> <参照>
  local where="$1" ref="$2"
  [[ "$ref" == "$built_ref" ]] && return 0
  if [[ -z "$ref" ]]; then
    errors+=("${where} のイメージの値を読めません（同じ行に参照を書いてください）")
  elif [[ ! "$ref" =~ $digest_re ]]; then
    errors+=("${where} のイメージがダイジェストで固定されていません: $ref")
  elif ! grep -qxF -- "$ref" <<<"$compose_images"; then
    errors+=("${where} のイメージが compose.yaml と一致しません（Dependabot の更新が漏れます）: $ref")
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
      docker)
        if [[ "$val" != *"$built_ref"* ]] && ! grep -qE '@sha256:[0-9a-f]{64}' <<<"$val"; then
          errors+=("${rel}:${ln} の docker のコマンドのイメージがダイジェストで固定されていません: $val")
        fi ;;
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
