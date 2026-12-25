#!/usr/bin/env bash
# scripts/album-merge.sh（組に分けて撮った撮影集を1つにまとめる。#1179）と、screen-album.yml のつなぎ目の試験。
# ページを書く node は偽物に替える（渡した引数と環境変数だけを確かめる。ページの中身は web/e2e/support/albumPages.test.ts）。
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
fails=0
check() { if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; fails=$((fails + 1)); fi; }

mkdir -p "$T/bin"
cat >"$T/bin/node" <<'EOF'
#!/usr/bin/env bash
echo "$* exit=$ZERO_ALBUM_FLOWS_EXIT commit=${ZERO_ALBUM_COMMIT:-}" >>"$FAKE_LOG"
EOF
chmod +x "$T/bin/node"

# 組ごとの撮影集を作る：組1は a と b、組2は c、組3は d。見本はどの組にもある
make() {
  rm -rf "$T/in" "$T/out"; : >"$T/log"
  local p s
  for p in 1 2 3; do
    mkdir -p "$T/in/screen-album-part-$p/mocks" "$T/in/screen-album-part-$p/test-results"
    echo "見本 $p" >"$T/in/screen-album-part-$p/mocks/m-1366x768.png"
    echo 0 >"$T/in/screen-album-part-$p/album-exit"
  done
  for s in 1:a 1:b 2:c 3:d; do
    p="$T/in/screen-album-part-${s%:*}/flows"
    mkdir -p "$p/${s#*:}"
    echo "画像 $s" >"$p/${s#*:}/01-01-x-1366x768.png"
    echo "{\"spec\":\"${s#*:}\"}" >>"$p/index.jsonl"
  done
}
merge() { env FAKE_LOG="$T/log" ZERO_ALBUM_COMMIT=abc PATH="$T/bin:$PATH" "$src/scripts/album-merge.sh" "$@" >"$T/msg" 2>&1; rc=$?; }

make; merge "$T/in" 3 "$T/out"
check "3組の流れの画像と記録が、1つにまとまる" \
  '[[ $rc == 0 && "$(ls "$T/out/flows" | tr "\n" " ")" == "a b c d index.jsonl " && "$(wc -l <"$T/out/flows/index.jsonl")" -eq 4 && -f "$T/out/flows/d/01-01-x-1366x768.png" ]]'
check "見本は組1のものを使い、ほかのもの（test-results・album-exit）は入れない" \
  '[[ "$(cat "$T/out/mocks/m-1366x768.png")" == "見本 1" && "$(ls "$T/out" | tr "\n" " ")" == "flows mocks " ]]'
check "すべて通っていれば、止まったものはないと渡してページを書く" '[[ "$(cat "$T/log")" == "web/e2e/album/build.ts $T/out exit=0 commit=abc" ]]'
make; echo 1 >"$T/in/screen-album-part-2/album-exit"; merge "$T/in" 3 "$T/out"
check "途中で止まった組があれば、まとめたうえで、止まったものがあると渡す" '[[ $rc == 0 && "$(cat "$T/log")" == *"exit=1"* ]]'
make; rm "$T/in/screen-album-part-3/album-exit"; merge "$T/in" 3 "$T/out"
check "終了コードの記録がない組は、止まったものとして扱う" '[[ $rc == 0 && "$(cat "$T/log")" == *"exit=1"* ]]'
for p in 1 2 3; do
  make; rm -r "$T/in/screen-album-part-$p"; merge "$T/in" 3 "$T/out"
  check "組${p}がなければ、まとめずに止まる" '[[ $rc == 1 && ! -e "$T/out" && ! -s "$T/log" ]] && grep -q "組${p}の撮影集がありません" "$T/msg"'
done
make; mkdir -p "$T/in/screen-album-part-3/flows/a"; merge "$T/in" 3 "$T/out"
check "同じ試験のファイルが2つの組にあれば、止まる" '[[ $rc == 1 && ! -s "$T/log" ]] && grep -q "2つの組にあります: a" "$T/msg"'

# screen-album.yml とのつなぎ目：マトリクス・--shard の分母・まとめる組の数が同じ
# shellcheck disable=SC2016
wired() {
  local y="$1"
  grep -qxF '        part: [1, 2, 3]' "$y" && grep -qxF '          ZERO_ALBUM_PART: ${{ matrix.part }}' "$y" \
    && grep -qxF '          scripts/dev-app.sh album "--shard=$ZERO_ALBUM_PART/3" || rc=$?' "$y" \
    && grep -qxF '          name: screen-album-part-${{ matrix.part }}' "$y" \
    && grep -qxF '          pattern: screen-album-part-*' "$y" \
    && grep -qxF '        run: scripts/album-merge.sh "$RUNNER_TEMP/screen-album-parts" 3 "$RUNNER_TEMP/screen-album-publish"' "$y"
}
Y="$src/.github/workflows/screen-album.yml"
check "screen-album.yml の組の番号・--shard の分母・まとめる組の数が合っている" 'wired "$Y"'
for e in 's/part: \[1, 2, 3\]/part: [1, 2]/' 's#ZERO_ALBUM_PART/3#ZERO_ALBUM_PART/4#' 's/screen-album-parts" 3/screen-album-parts" 2/'; do
  sed "$e" "$Y" >"$T/broken.yml"
  check "壊すと落ちる：$e" '! cmp -s "$Y" "$T/broken.yml" && ! wired "$T/broken.yml"'
done

if (( fails > 0 )); then echo "test-album-merge: ${fails} 件失敗" >&2; exit 1; fi
echo "test-album-merge: すべて通過"
