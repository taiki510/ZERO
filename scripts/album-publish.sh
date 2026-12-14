#!/usr/bin/env bash
# 撮影集（#665。scripts/dev-app.sh album が作る）を、このリポジトリのブランチ screen-album に置く。
# CI（.github/workflows/screen-album.yml の publish）が使う。手元では使わない（置き場は CI だけが書く）。
#
# 使い方: scripts/album-publish.sh <撮影集のフォルダ> <送り先のリポジトリ（https://github.com/<持ち主>/<名前>.git か、試験ではフォルダ）>
#   環境変数 ALBUM_PUSH_TOKEN があれば、github.com への送信にだけ使う（コマンドの引数やログには出さない）。
#   環境変数 ALBUM_SOURCE_COMMIT（40桁の16進）があれば、コミットの説明に入れる。
#
# 置き場の考え方（理由は .claude/skills/browser/SKILL.md の「撮影集」と PR #665 の設計）：
#   - main の履歴に画像を入れない。screen-album は main と履歴を共有しない独立したブランチ（親のないコミット1つ）で、
#     毎回、新しい1コミットで置き換える（古い撮影集の画像を履歴に積まない）。
#   - 送り先のブランチの名前は screen-album に決め打ちし、引数でも環境変数でも変えられない（main などを書き換えない）。
#   - 送るのは、撮影集の形に合うファイルだけ：入口と各ページの Markdown（README.md・mocks.md・flows-<名前>.md）と、
#     mocks/<名前>.png・flows/<名前>/<名前>.png。
#   - 画像の置き場（mocks/・flows/）の中と、送るページに、形に合わないもの（中身が PNG でないもの、リンク、大きすぎるもの、
#     名前・場所の違うもの）が混ざっていたら、送らずに止める（黙って省かない）。
#   - 入口の階層のそのほかのファイルとフォルダ（失敗の記録 test-results/ など）と、撮影の記録 flows/index.jsonl は、
#     撮影集の材料・副産物なので、止めずに送らない（省く）。
set -euo pipefail

readonly BRANCH="screen-album"
readonly MAX_PNG_BYTES=$((8 * 1024 * 1024))
readonly MAX_MD_BYTES=$((1024 * 1024))
readonly MAX_TOTAL_BYTES=$((300 * 1024 * 1024))

die() { printf 'album-publish: %s\n' "$*" >&2; exit 1; }

[[ $# -eq 2 ]] || die "使い方: scripts/album-publish.sh <撮影集のフォルダ> <送り先のリポジトリ>"
src="$1"
remote="$2"
[[ ! -L "$src" && -d "$src" ]] || die "撮影集のフォルダがありません（リンクは受け付けません）: $src"
src="$(cd "$src" && pwd -P)"
[[ -f "$src/README.md" && ! -L "$src/README.md" ]] || die "撮影集の入口（README.md）がありません: $src"
case "$remote" in
  https://github.com/*/*.git)
    [[ "$remote" =~ ^https://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9._-]+\.git$ ]] || die "送り先の形が違います: $remote" ;;
  /*) [[ -d "$remote" ]] || die "送り先のフォルダがありません: $remote" ;;
  *) die "送り先は https://github.com/<持ち主>/<名前>.git か、絶対パスのフォルダにしてください: $remote" ;;
esac
commit_note=""
if [[ -n "${ALBUM_SOURCE_COMMIT:-}" ]]; then
  [[ "$ALBUM_SOURCE_COMMIT" =~ ^[0-9a-f]{40}$ ]] || die "ALBUM_SOURCE_COMMIT は40桁の16進にしてください"
  commit_note="$ALBUM_SOURCE_COMMIT"
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
stage="$work/album"
mkdir -p "$stage"

# 送るファイルを選ぶ。撮影集の形のファイル（ページと画像）だけを集め、形に合わないページ・画像の置き場のファイルがあれば止める。
total=0
count=0
is_png() { [[ "$(head -c 8 -- "$1" | od -An -tx1 | tr -d ' \n')" == "89504e470d0a1a0a" ]]; }
take() { # $1 = 撮影集の中の相対パス
  local rel="$1" f="$src/$1" size
  [[ -f "$f" && ! -L "$f" ]] || die "通常のファイルではありません（リンクなど）: $rel"
  size="$(stat -c '%s' -- "$f")"
  case "$rel" in
    *.png)
      is_png "$f" || die "中身が PNG ではありません: $rel"
      (( size <= MAX_PNG_BYTES )) || die "画像が大きすぎます（${size} バイト）: $rel" ;;
    *.md)
      (( size <= MAX_MD_BYTES )) || die "ページが大きすぎます（${size} バイト）: $rel"
      (( $(LC_ALL=C tr -d '\000' <"$f" | wc -c) == size )) || die "ページに文字でないものが入っています: $rel" ;;
    *) die "送らない種類のファイルです: $rel" ;;
  esac
  total=$((total + size)); count=$((count + 1))
  (( total <= MAX_TOTAL_BYTES )) || die "撮影集が大きすぎます（合計 ${total} バイト）"
  mkdir -p "$stage/$(dirname "$rel")"
  cp -- "$f" "$stage/$rel"
}

while IFS= read -r -d '' path; do
  rel="${path#"$src"/}"
  name="$(basename "$rel")"
  case "$rel" in
    README.md|mocks.md) take "$rel" ;;
    flows-*.md)
      [[ "$name" =~ ^flows-[a-z0-9-]+\.md$ ]] || die "ページの名前が想定の形ではありません: $rel"
      take "$rel" ;;
    *) ;; # 入口の階層のほかのファイル（なし）は送らない
  esac
done < <(find "$src" -mindepth 1 -maxdepth 1 \( -type f -o -type l \) -print0)

for dir in mocks flows; do
  [[ -e "$src/$dir" ]] || continue
  [[ -d "$src/$dir" && ! -L "$src/$dir" ]] || die "画像の置き場がフォルダではありません（リンクなど）: $dir"
  while IFS= read -r -d '' path; do
    rel="${path#"$src"/}"
    # リンク（ファイルへのもの・フォルダへのもの）は、名前の形を見る前に断る
    [[ ! -L "$path" ]] || die "通常のファイルではありません（リンクなど）: $rel"
    if [[ "$dir" == mocks ]]; then
      [[ "$rel" =~ ^mocks/[A-Za-z0-9_-]+-[0-9]{3,4}x[0-9]{3,4}\.png$ ]] || die "見本の画像の名前・場所が想定の形ではありません: $rel"
      take "$rel"
    else
      case "$rel" in
        flows/index.jsonl) ;; # 撮影の記録（ページの材料）。送らない
        *)
          [[ "$rel" =~ ^flows/[a-z0-9-]+/[0-9]{2}-[0-9]{2}-[a-z0-9-]+-[0-9]{3,4}x[0-9]{3,4}\.png$ ]] \
            || die "流れの画像の名前・場所が想定の形ではありません: $rel"
          take "$rel" ;;
      esac
    fi
  done < <(find "$src/$dir" -mindepth 1 \( -type f -o -type l \) -print0)
done

printf 'album-publish: 送るファイル %s 件（合計 %s バイト）\n' "$count" "$total"

git_() { git -C "$stage" -c core.hooksPath=/dev/null -c commit.gpgsign=false "$@"; }
git_ init -q -b "$BRANCH"
git_ add -A
GIT_AUTHOR_NAME="github-actions[bot]" GIT_AUTHOR_EMAIL="41898282+github-actions[bot]@users.noreply.github.com" \
GIT_COMMITTER_NAME="github-actions[bot]" GIT_COMMITTER_EMAIL="41898282+github-actions[bot]@users.noreply.github.com" \
  git_ commit -q -m "撮影集${commit_note:+（main の ${commit_note:0:12}）}" \
    -m "scripts/dev-app.sh album が作り、.github/workflows/screen-album.yml が置いた。このブランチは毎回置き換わる（手で書き換えない。main と履歴を共有しない）。"

# 送る。書き換えてよいのは screen-album だけ（参照の名前は決め打ち）。
if [[ -n "${ALBUM_PUSH_TOKEN:-}" && "$remote" == https://github.com/* ]]; then
  # トークンはコマンドの引数に載せず、git の設定の環境変数で github.com への送信にだけ渡す
  basic="$(printf 'x-access-token:%s' "$ALBUM_PUSH_TOKEN" | base64 -w0)"
  GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0="http.https://github.com/.extraheader" GIT_CONFIG_VALUE_0="AUTHORIZATION: basic $basic" \
    git_ push -q --force "$remote" "HEAD:refs/heads/$BRANCH"
else
  git_ push -q --force "$remote" "HEAD:refs/heads/$BRANCH"
fi
printf 'album-publish: ブランチ %s に置きました（%s）\n' "$BRANCH" "$(git_ rev-parse HEAD)"
