#!/usr/bin/env bash
# 組に分けて撮った撮影集（#665・#1179。.github/workflows/screen-album.yml の build）を、1つの撮影集にまとめる。
# publish のジョブが、置き場に送る前（scripts/album-publish.sh の前）に使う。トークンは要らない（このスクリプトには渡さない）。
#
# 使い方: scripts/album-merge.sh <組ごとの撮影集を置いたフォルダ> <組の数> <まとめる先のフォルダ（まだないこと）>
#   組ごとの撮影集は <フォルダ>/screen-album-part-<番号>/。中の album-exit は、撮影のコマンドの終了コード（0 でなければ、入口に
#   「途中で止まったものがあります」と書く）。環境変数 ZERO_ALBUM_COMMIT・ZERO_ALBUM_RUN_URL は build.ts にそのまま渡る。
#
# 組の番号は1から組の数まで全部そろっていること。1つでも足りなければ、まとめずに止める（欠けた撮影集で、置き場の前のものを
# 置き換えないため）。流れの画像は試験のファイルごとのフォルダに分かれ、1つのファイルは1つの組でだけ流れるので、重なれば止める。
# 見本（mocks/）はどの組も同じものを撮るので、組1のものを使う。
set -euo pipefail
cd "$(dirname "$0")/.."

die() { printf 'album-merge: %s\n' "$*" >&2; exit 1; }

[[ $# -eq 3 && "$2" =~ ^[1-9]$ ]] || die "使い方: scripts/album-merge.sh <組ごとの撮影集を置いたフォルダ> <組の数> <まとめる先のフォルダ>"
src="$1"
parts="$2"
out="$3"
[[ ! -e "$out" ]] || die "まとめる先が既にあります: $out"
for ((p = 1; p <= parts; p++)); do
  [[ -d "$src/screen-album-part-$p" ]] || die "組${p}の撮影集がありません（全部で${parts}組）。まとめません"
done

mkdir -p "$out/flows"
exit_code=0
for ((p = 1; p <= parts; p++)); do
  dir="$src/screen-album-part-$p"
  [[ "$(cat "$dir/album-exit" 2>/dev/null)" == 0 ]] || exit_code=1
  for spec in "$dir"/flows/*/; do
    [[ -d "$spec" ]] || continue
    name="$(basename "$spec")"
    [[ ! -e "$out/flows/$name" ]] || die "同じ試験のファイルの流れが、2つの組にあります: $name"
    cp -R -- "$dir/flows/$name" "$out/flows/$name"
  done
  [[ ! -f "$dir/flows/index.jsonl" ]] || cat -- "$dir/flows/index.jsonl" >>"$out/flows/index.jsonl"
done
[[ ! -d "$src/screen-album-part-1/mocks" ]] || cp -R -- "$src/screen-album-part-1/mocks" "$out/mocks"

ZERO_ALBUM_FLOWS_EXIT="$exit_code" node web/e2e/album/build.ts "$out"
printf 'album-merge: %s組をまとめました（%s）\n' "$parts" "$out"
