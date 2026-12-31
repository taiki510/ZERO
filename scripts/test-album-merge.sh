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
  grep -qxF '        part: [1, 2, 3, 4, 5, 6]' "$y" && grep -qxF '          ZERO_ALBUM_PART: ${{ matrix.part }}' "$y" \
    && grep -qxF '          scripts/dev-app.sh album "--shard=$ZERO_ALBUM_PART/6" || rc=$?' "$y" \
    && grep -qxF '          name: screen-album-part-${{ matrix.part }}' "$y" \
    && grep -qxF '          pattern: screen-album-part-*' "$y" \
    && grep -qxF '        run: scripts/album-merge.sh "$RUNNER_TEMP/screen-album-parts" 6 "$RUNNER_TEMP/screen-album-publish"' "$y"
}
Y="$src/.github/workflows/screen-album.yml"
check "screen-album.yml の組の番号・--shard の分母・まとめる組の数が合っている" 'wired "$Y"'
for e in 's/part: \[1, 2, 3, 4, 5, 6\]/part: [1, 2, 3, 4, 5]/' 's#ZERO_ALBUM_PART/6#ZERO_ALBUM_PART/7#' 's/screen-album-parts" 6/screen-album-parts" 5/'; do
  sed "$e" "$Y" >"$T/broken.yml"
  check "壊すと落ちる：$e" '! cmp -s "$Y" "$T/broken.yml" && ! wired "$T/broken.yml"'
done

# publish は書き込みの権限（contents: write）を持つ。そこで動くリポジトリのコードが1つでも関門の一覧にないと、その1つだけを
# 変えるPRが、関門の検知にかからずに後の手順（トークンを持つ）を書き換えられる。unguarded <作業コピー> は崩れているところを出す
# （何も出なければよい）。run の中身は許す形だけを並べ、呼ぶファイルと、.ts が読み込むファイルを順にたどる
PUBLISH_RUN='git_dir="$GITHUB_WORKSPACE/.git"
[ -d "$git_dir" ] || exit 0
find "$git_dir" -type f -name '\''*.lock'\'' -print -delete
scripts/album-merge.sh "$RUNNER_TEMP/screen-album-parts" 6 "$RUNNER_TEMP/screen-album-publish"
scripts/album-publish.sh "$RUNNER_TEMP/screen-album-publish" "https://github.com/$REPOSITORY.git"
{
echo '\''### 撮影集を置きました'\''
echo
echo "https://github.com/$REPOSITORY/blob/screen-album/README.md"
} >>"$GITHUB_STEP_SUMMARY"
rm -rf "$RUNNER_TEMP/screen-album-parts" "$RUNNER_TEMP/screen-album-publish"'
unguarded() {
  local root="$1" job runs f line spec dep i
  job="$(awk '/^  publish:$/{f=1; next} f && /^ ? ?[^ #]/{exit} f' "$root/.github/workflows/screen-album.yml" | grep -vE '^ *(#|$)')"
  # run の書き方は「run: …」と「run: |」だけ（フロー形式・引用符付きの鍵・ローカルのアクションは落とす）
  if grep -E 'run["'\'']? *:|^ *- *\{|uses: *["'\'']?\.' <<<"$job" | grep -qvE '^ +(- )?run: [^{>"'\'']'; then
    echo "publish に、読めない形の手順がある"
  fi
  runs="$(awk '{ ind = match($0, /[^ ]/) - 1 }
    block && ind > at { sub(/^ +/, ""); print; next }
    { block = 0 }
    /^ +(- )?run: / { at = index($0, "run:") - 1; v = substr($0, at + 6); if (v == "|") block = 1; else print v }' <<<"$job")"
  [[ "$runs" == "$PUBLISH_RUN" ]] || echo "publish の run が決まった行でない"
  local files=()
  mapfile -t files < <(grep -oE '^(scripts|web)/[A-Za-z0-9_./-]+' <<<"$runs")
  for ((i = 0; i < ${#files[@]}; i++)); do
    f="${files[i]}"
    grep -qE -f "$root/scripts/protected-paths.regex" <<<"$f" || echo "関門の一覧にない：$f"
    [[ -f "$root/$f" ]] || { echo "ファイルがない：$f"; continue; }
    case "$f" in
      *.sh)
        while IFS= read -r dep; do
          [[ " ${files[*]} " == *" $dep "* ]] || files+=("$dep")
        done < <(grep -vE '^ *#' "$root/$f" | grep -oE '(^ *|(node|bash|sh|source|\.) +)(scripts|web)/[A-Za-z0-9_./-]+' | grep -oE '(scripts|web)/.*') ;;
      *.ts)
        # 「import type …」は実行時に読まないので除く。それ以外の読み込みは、node: の標準の部品か、相対パスの1行の形だけ
        while IFS= read -r line; do
          [[ "$line" =~ ^(import|export)\ type\  ]] && continue
          if [[ "$line" =~ ^(import|export)\ .*\ from\ \'([^\']+)\'$ ]]; then spec="${BASH_REMATCH[2]}"; else echo "読めない読み込み：$f：$line"; continue; fi
          case "$spec" in
            node:*) ;;
            .*) dep="$(realpath -m --relative-to="$root" "$root/$(dirname "$f")/$spec")"
              [[ " ${files[*]} " == *" $dep "* ]] || files+=("$dep") ;;
            *) echo "標準でない部品を読み込む：$f：$spec" ;;
          esac
        done < <(grep -E '^ *import\b|^ *export .* from |\bimport *\(|\brequire *\(|^\} *from ' "$root/$f") ;;
    esac
  done
  for f in scripts/album-merge.sh scripts/album-publish.sh web/e2e/album/build.ts web/e2e/support/albumPages.ts; do
    [[ " ${files[*]} " == *" $f "* ]] || echo "たどれていない：$f"
  done
}
copy() {
  rm -rf "$T/copy"; mkdir -p "$T/copy/.github/workflows" "$T/copy/scripts" "$T/copy/web/e2e/album" "$T/copy/web/e2e/support"
  local f
  for f in .github/workflows/screen-album.yml scripts/protected-paths.regex scripts/album-merge.sh scripts/album-publish.sh \
    web/e2e/album/build.ts web/e2e/support/albumPages.ts; do cp "$src/$f" "$T/copy/$f"; done
}
found="$(unguarded "$src")"
check "publish で動くリポジトリのコードは、読み込む先も含めてすべて関門の一覧にある" '[[ -z "$found" ]]'
[[ -z "$found" ]] || sed 's/^/       /' <<<"$found"
# broken <説明> <落ちる理由> <壊すファイル> <sed の式>
broken() {
  local reason="$2"
  copy
  sed -i "$4" "$T/copy/$3"
  if cmp -s "$src/$3" "$T/copy/$3"; then echo "FAIL - 壊せていない：$1"; fails=$((fails + 1)); return; fi
  found="$(unguarded "$T/copy")"
  check "壊すと落ちる：$1" 'grep -qF -- "$reason" <<<"$found"'
  grep -qF -- "$reason" <<<"$found" || sed 's/^/       /' <<<"$found"
}
for f in scripts/album-merge.sh scripts/album-publish.sh web/e2e/album/build.ts web/e2e/support/albumPages.ts; do
  e="${f//\//\\/}"; e="${e//./\\\\.}"
  broken "関門の一覧から $f を外す" "関門の一覧にない：$f" scripts/protected-paths.regex "s/|$e\\\$//"
done
L=.github/workflows/screen-album.yml
broken "publish に手順を足す" "publish の run が決まった行でない" $L '/^  publish:$/,$ s/^    steps:$/    steps:\n      - run: scripts\/other.sh/'
broken "publish にフロー形式の手順を足す" "読めない形の手順がある" $L '/^  publish:$/,$ s/^    steps:$/    steps:\n      - { run: scripts\/other.sh }/'
broken "publish にローカルのアクションを足す" "読めない形の手順がある" $L '/^  publish:$/,$ s/^    steps:$/    steps:\n      - uses: .\/web\/action/'
broken "build.ts が一覧にないファイルを読み込む" "関門の一覧にない：web/e2e/support/other.ts" web/e2e/album/build.ts "1i import { x } from '../support/other.ts'"
broken "albumPages.ts の型だけの読み込みを、実行時の読み込みにする" "関門の一覧にない：web/e2e/support/album.ts" web/e2e/support/albumPages.ts 's/^import type /import /'
broken "build.ts が動的に読み込む" "読めない読み込み" web/e2e/album/build.ts "1i const x = await import('../support/other.ts')"
broken "album-merge.sh が一覧にないスクリプトを呼ぶ" "関門の一覧にない：scripts/other.sh" scripts/album-merge.sh '$ a bash scripts/other.sh'

# cleanup（組ごとの撮影集を消す。#1059）：消す権限はこのジョブだけが持ち、リポジトリのコードも外部のアクションも動かさない。
# 決まった形から外れたところを出す（何も出なければよい）
cleanup_job() { awk '/^  cleanup:$/{f=1; next} f && /^ ? ?[^ #]/{exit} f' "$1" | grep -vE '^ *(#|$)'; }
cleanup_run() { cleanup_job "$1" | awk 'f { sub(/^ {10}/, ""); print } /^        run: \|$/ { f = 1 }'; }
cleanup_bad() {
  local y="$1" job
  job="$(cleanup_job "$y")"
  grep -qxF '    needs: [build, publish]' <<<"$job" || echo "publish の後でない"
  grep -qxF '    if: ${{ always() }}' <<<"$job" || echo "いつも動く形でない"
  [[ "$(grep -A2 -xF '    permissions:' <<<"$job")" == $'    permissions:\n      actions: write\n    steps:' ]] || echo "権限が actions: write だけでない"
  [[ "$(grep -vE '^ *#' "$y" | grep -cE 'actions["'\'']? *: *["'\'']?write|write-all')" == 1 ]] || echo "消す権限を持つジョブが1つでない"
  [[ "$(grep -cE '^      - ' <<<"$job")" == 1 ]] && ! grep -q 'uses' <<<"$job" || echo "手順が1つでない"
  grep -qE '(^|[^A-Za-z_/])(scripts|web|\.)/' <<<"$job" && echo "リポジトリのファイルを動かす"
  grep -qxF '          RUN_ID: ${{ github.run_id }}' <<<"$job" || echo "自分の実行を見ていない"
}
found="$(cleanup_bad "$Y")"
check "cleanup は、いつも動き、消す権限を1つだけのジョブで持ち、リポジトリのコードを動かさない" '[[ -z "$found" ]]'
[[ -z "$found" ]] || sed 's/^/       /' <<<"$found"
cleanup_broken() {
  local reason="$1"
  sed "$2" "$Y" >"$T/broken.yml"
  check "壊すと落ちる：cleanup（$1）" '! cmp -s "$Y" "$T/broken.yml" && [[ "$(cleanup_bad "$T/broken.yml")" == *"$reason"* ]]'
}
cleanup_broken "いつも動く形でない" 's/if: ${{ always() }}/if: ${{ !cancelled() }}/'
cleanup_broken "publish の後でない" 's/needs: \[build, publish\]/needs: [build]/'
cleanup_broken "権限が actions: write だけでない" 's/^      actions: write$/&\n      contents: write/'
cleanup_broken "消す権限を持つジョブが1つでない" 's/^      contents: write$/&\n      actions: write/'
cleanup_broken "手順が1つでない" '/^  cleanup:$/,$ s/^    steps:$/&\n      - uses: actions\/checkout@0123/'
cleanup_broken "リポジトリのファイルを動かす" '/^  cleanup:$/,$ s/^        run: |$/&\n          scripts\/other.sh/'
cleanup_broken "自分の実行を見ていない" 's/RUN_ID: ${{ github.run_id }}/RUN_ID: 1/'

# 消す手順を、偽の gh で動かす。$C/<番号> が成果物（中身は名前）、$C/list-fails と $C/delete-fails は失敗させる残りの回数
C="$T/artifacts"
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
flaky() { local n; n="$(cat "$C/$1" 2>/dev/null || echo 0)"; (( n > 0 )) || return 1; echo $((n - 1)) >"$C/$1"; }
echo "$*" >>"$C/log"
case "$*" in
  "api --paginate repos/o/r/actions/runs/77/artifacts?per_page=100 --jq "*)
    flaky list-fails && exit 1
    for f in "$C"/[0-9]*; do [[ -f "$f" ]] && jq -n --arg n "$(cat "$f")" --argjson i "${f##*/}" '{name: $n, id: $i}'; done \
      | jq -s '{artifacts: .}' | jq -r "${!#}" ;;
  "api -X DELETE repos/o/r/actions/artifacts/"*) flaky delete-fails && exit 1; rm "$C/${4##*/}" ;;
  *) echo "知らない呼び方: $*" >&2; exit 9 ;;
esac
EOF
printf '#!/bin/sh\n' >"$T/bin/sleep"
chmod +x "$T/bin/gh" "$T/bin/sleep"
cleanup_run "$Y" >"$T/cleanup.sh"
# GitHub の「shell: bash」と同じ形で動かす。引数は、一覧の失敗の回数と、消す操作の失敗の回数
clean() {
  rm -rf "$C"; mkdir "$C"
  echo screen-album-part-1 >"$C/11"; echo screen-album-part-2 >"$C/12"; echo other >"$C/13"
  echo "$1" >"$C/list-fails"; echo "$2" >"$C/delete-fails"
  env C="$C" REPOSITORY=o/r RUN_ID=77 PATH="$T/bin:$PATH" bash --noprofile --norc -eo pipefail "$T/cleanup.sh" >"$T/msg" 2>&1; rc=$?
}
clean 0 0; check "この実行の screen-album-part-* だけを消し、ほかの成果物は残す" '[[ $rc == 0 && ! -e "$C/11" && ! -e "$C/12" && -e "$C/13" ]]'
clean 1 1; check "一覧・消す操作が1回ずつ失敗しても、やり直して消す" '[[ $rc == 0 && ! -e "$C/11" && ! -e "$C/12" ]]'
clean 9 0; check "一覧を読めないままなら、消せたことにせず落ちる" '[[ $rc == 1 && -e "$C/11" ]] && grep -q "確かめられません" "$T/msg"'
clean 0 99; check "消せないままなら落ちる" '[[ $rc == 1 && -e "$C/11" ]] && grep -q "確かめられません" "$T/msg"'

if (( fails > 0 )); then echo "test-album-merge:${fails} 件失敗" >&2; exit 1; fi
echo "test-album-merge: すべて通過"
