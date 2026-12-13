#!/usr/bin/env bash
# scripts/album-publish.sh（撮影集をブランチ screen-album に置く。#665）の試験。
# 使い捨ての送り先（ローカルの bare リポジトリ。main を持つ）に送り、次を確かめる。本物の GitHub には送らない。
#   - 撮影集の形のファイル（ページと PNG）だけが screen-album に載り、失敗の記録・撮影の記録は載らない
#   - screen-album は親のないコミット1つで、送り直すと置き換わる（履歴を積まない）。main は変わらない
#   - 形に合わないもの（PNG でない画像、リンク、名前・場所の違うもの、大きすぎるもの、入口がない）は、送らずに止める
#   - 送り先の形が違うものは断る
# CI（.github/workflows/ci.yml の ops-scripts）で動く。
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
publish="$src/scripts/album-publish.sh"

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
fails=0
check() {
  if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; fails=$((fails + 1)); fi
}
unset ALBUM_PUSH_TOKEN ALBUM_SOURCE_COMMIT
export GIT_CONFIG_NOSYSTEM=1 HOME="$T/home"
mkdir -p "$HOME"

png() { printf '\x89PNG\r\n\x1a\n%s' "${2:-x}" >"$1"; }

# 送り先：main に1コミットあるリポジトリ
git init -q --bare -b main "$T/remote.git"
git init -q -b main "$T/seed"
git -C "$T/seed" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m 初め
git -C "$T/seed" push -q "$T/remote.git" main
main_before="$(git -C "$T/remote.git" rev-parse main)"

album() { # $1 = 作る場所。正しい形の撮影集に、送らないもの（失敗の記録・撮影の記録）を混ぜる
  local d="$1"
  mkdir -p "$d/mocks" "$d/flows/flow" "$d/test-results/x"
  printf '# 撮影集\n' >"$d/README.md"
  printf '# 見本\n' >"$d/mocks.md"
  printf '# 流れ\n' >"$d/flows-flow.md"
  png "$d/mocks/exam-1366x768.png"
  png "$d/mocks/exam-1920x1080.png"
  png "$d/flows/flow/01-01-login-1366x768.png"
  png "$d/flows/flow/01-01-login-1920x1080.png"
  printf '{}\n' >"$d/flows/index.jsonl"
  png "$d/test-results/x/test-failed-1.png"
  printf 'trace' >"$d/test-results/x/trace.zip"
}

album "$T/a"
out="$(ALBUM_SOURCE_COMMIT="$(printf 'a%.0s' {1..40})" "$publish" "$T/a" "$T/remote.git" 2>&1)"; rc=$?
check "正しい形の撮影集を送れる" "[[ $rc == 0 ]]"
# 並べる順を言語の設定に左右させない（CI のランナーは en_US.UTF-8 で、記号を無視して大文字小文字を区別せずに並べる）
files="$(git -C "$T/remote.git" ls-tree -r --name-only screen-album 2>/dev/null | LC_ALL=C sort | tr '\n' ' ')"
check "ページと PNG だけが載り、失敗の記録・撮影の記録は載らない（$files）" \
  "[[ '$files' == 'README.md flows-flow.md flows/flow/01-01-login-1366x768.png flows/flow/01-01-login-1920x1080.png mocks.md mocks/exam-1366x768.png mocks/exam-1920x1080.png ' ]]"
check "screen-album は親のないコミット1つ" "[[ \$(git -C '$T/remote.git' rev-list --count screen-album) == 1 ]]"
check "コミットの説明に main のコミットが入る" "git -C '$T/remote.git' log -1 --format=%s screen-album | grep -q 'aaaaaaaaaaaa'"
check "main は変わらない" "[[ \$(git -C '$T/remote.git' rev-parse main) == '$main_before' ]]"
check "main と履歴を共有しない" "! git -C '$T/remote.git' merge-base main screen-album >/dev/null 2>&1"

first="$(git -C "$T/remote.git" rev-parse screen-album)"
printf '# 撮影集（2回目）\n' >"$T/a/README.md"
"$publish" "$T/a" "$T/remote.git" >/dev/null 2>&1; rc=$?
check "送り直すと置き換わり、コミットは1つのまま（履歴を積まない）" \
  "[[ $rc == 0 && \$(git -C '$T/remote.git' rev-parse screen-album) != '$first' && \$(git -C '$T/remote.git' rev-list --count screen-album) == 1 ]]"

refuse() { # $1 = 説明、$2 = 撮影集を壊す命令（$d が撮影集）、$3 = 止めた理由として出るはずの文言
  local d="$T/r$RANDOM$RANDOM" before
  album "$d"
  ( eval "$2" )
  before="$(git -C "$T/remote.git" rev-parse screen-album)"
  "$publish" "$d" "$T/remote.git" >"$T/refuse.out" 2>&1; rc=$?
  # 止めた理由が、送る前の確かめの、その場合に当たる規則（album-publish: <文言>）であること
  # （ほかの理由の失敗や、別の規則で止まったものを取り違えない。lessons「検査の作り方」#42）
  check "止める：$1（$(head -c 200 "$T/refuse.out" | tr '\n' ' ')）" "[[ $rc != 0 && \$(git -C '$T/remote.git' rev-parse screen-album) == '$before' ]] && grep -qF 'album-publish: $3' '$T/refuse.out' && ! grep -q '送るファイル' '$T/refuse.out'"
}
refuse "中身が PNG でない画像" "printf 'GIF89a' >\"\$d/mocks/exam-1366x768.png\"" "中身が PNG ではありません: mocks/exam-1366x768.png"
refuse "画像の置き場のリンク（撮影集の外のファイルを指す）" "ln -s /etc/hostname \"\$d/mocks/evil-1366x768.png\"" "通常のファイルではありません（リンクなど）: mocks/evil-1366x768.png"
refuse "画像の置き場のフォルダへのリンク" "ln -s /etc \"\$d/flows/etc\"" "通常のファイルではありません（リンクなど）: flows/etc"
refuse "画像の置き場の、名前の形に合うフォルダへのリンク" "ln -s /etc \"\$d/flows/flow2\"" "通常のファイルではありません（リンクなど）: flows/flow2"
refuse "画像の置き場そのものがリンク" "rm -rf \"\$d/mocks\" && ln -s /etc \"\$d/mocks\"" "画像の置き場がフォルダではありません（リンクなど）: mocks"
refuse "入口のページがリンク" "rm \"\$d/README.md\" && ln -s /etc/hostname \"\$d/README.md\"" "撮影集の入口（README.md）がありません"
refuse "入口のページがない" "rm \"\$d/README.md\"" "撮影集の入口（README.md）がありません"
refuse "見本の画像の名前の形が違う" "png \"\$d/mocks/exam.png\"" "見本の画像の名前・場所が想定の形ではありません: mocks/exam.png"
refuse "流れの画像の場所が違う（深い階層）" "mkdir -p \"\$d/flows/flow/sub\" && png \"\$d/flows/flow/sub/01-01-a-1366x768.png\"" "流れの画像の名前・場所が想定の形ではありません: flows/flow/sub/01-01-a-1366x768.png"
refuse "画像の置き場に画像でないファイル" "printf 'x' >\"\$d/flows/flow/note.txt\"" "流れの画像の名前・場所が想定の形ではありません: flows/flow/note.txt"
refuse "ページの名前の形が違う" "printf '# x\n' >\"\$d/flows-ABC.md\"" "ページの名前が想定の形ではありません: flows-ABC.md"
refuse "ページに文字でないもの" "printf 'a\0b' >\"\$d/mocks.md\"" "ページに文字でないものが入っています: mocks.md"
refuse "大きすぎる画像" "{ printf '\x89PNG\r\n\x1a\n'; head -c \$((9 * 1024 * 1024)) /dev/zero; } >\"\$d/mocks/exam-1366x768.png\"" "画像が大きすぎます"

album "$T/b"
"$publish" "$T/b" "relative/path" >/dev/null 2>&1; rc=$?
check "送り先が相対パスなら断る" "[[ $rc != 0 ]]"
"$publish" "$T/b" "https://example.com/o/r.git" >/dev/null 2>&1; rc=$?
check "送り先が github.com でない URL なら断る" "[[ $rc != 0 ]]"
ALBUM_SOURCE_COMMIT="main; rm -rf /" "$publish" "$T/b" "$T/remote.git" >/dev/null 2>&1; rc=$?
check "ALBUM_SOURCE_COMMIT が16進40桁でなければ断る" "[[ $rc != 0 ]]"
check "送り先のブランチの名前は決め打ち（引数や環境変数で変えるところがない）" \
  "grep -q '^readonly BRANCH=\"screen-album\"\$' '$publish' && [[ \$(grep -c 'refs/heads/\$BRANCH' '$publish') == 2 ]]"

if (( fails > 0 )); then echo "test-album-publish: $fails 件失敗"; exit 1; fi
echo "test-album-publish: すべて通りました"
