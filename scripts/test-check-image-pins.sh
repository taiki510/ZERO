#!/usr/bin/env bash
# scripts/check-image-pins.sh の試験（#17、#35、#53）。一時フォルダに compose.yaml とワークフローを作り、
# 通るべき場合と落ちるべき場合を確かめる。落ちる場合は、終了コードに加えて落ちた理由（出力の一部）も照合する。
# 最後にリポジトリの実物も確かめる。CI（.github/workflows/ci.yml）でも動く。
# 使い方: scripts/test-check-image-pins.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
check="$here/check-image-pins.sh"

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT

d1="sha256:$(printf 'a%.0s' {1..64})"
d2="sha256:$(printf 'b%.0s' {1..64})"
gl="zricethezav/gitleaks:v8.30.1@$d1"
fails=0
n=0

# 判定を照合する。<名前> <期待する終了コード> <出力に含まれるべき文字列（空なら照合しない）> <終了コード> <出力>
judge() {
  local name="$1" want="$2" pattern="$3" rc="$4" out="$5"
  if [[ "$rc" == "$want" && ( -z "$pattern" || "$out" == *"$pattern"* ) ]]; then
    echo "ok   - $name"
  else
    echo "FAIL - $name（終了コード $rc、期待 $want、期待する出力「${pattern}」）"
    printf '%s\n' "$out" | sed 's/^/       /'
    fails=$((fails + 1))
  fi
}

# 一時のリポジトリのルートに、固定を確かめる対象のない Dockerfile を置く（読むファイルはルートの中に限るため。#95）
mk_dockerfile() { # <リポジトリのルート>
  mkdir -p "$1/deploy"
  printf 'FROM scratch\n' >"$1/deploy/Dockerfile"
}

# raw <名前> <期待する終了コード> <出力に含まれるべき文字列> <compose.yaml の中身> <ci.yml の中身>
#   一時フォルダをリポジトリのルートとして渡す
raw() {
  local name="$1" want="$2" pattern="$3"
  n=$((n + 1))
  local dir="$T/$n"
  mkdir -p "$dir/wf"
  mk_dockerfile "$dir"
  printf '%s\n' "$4" >"$dir/compose.yaml"
  printf '%s\n' "$5" >"$dir/wf/ci.yml"
  local out rc
  out="$("$check" "$dir/compose.yaml" "$dir/wf" "$dir" 2>&1)"; rc=$?
  judge "$name" "$want" "$pattern" "$rc" "$out"
}

# compose.yaml の中身（db と gitleaks の2つのサービス）
compose_of() { # <db のイメージ>
  printf 'services:\n  db:\n    image: %s\n  app:\n    build:\n      context: ..\n  gitleaks:\n    profiles: ["tools"]\n    image: %s\n' "$1" "$gl"
}

# case_ <名前> <期待する終了コード> <出力に含まれるべき文字列> <compose の db の image 行> <ワークフローの services の image 行...>
case_() {
  local name="$1" want="$2" pattern="$3" compose_img="$4"; shift 4
  local wf="" img
  for img in "$@"; do
    wf+=$'jobs:\n  a:\n    services:\n      postgres:\n        image: '"$img"$'\n'
  done
  raw "$name" "$want" "$pattern" "$(compose_of "$compose_img")" "$wf"
}

not_pinned="ダイジェストで固定されていません"
mismatch="compose.yaml と一致しません（Dependabot の更新が漏れます）"

# --- services 欄（#17 からの試験）---
case_ "同じ参照なら通る" 0 "" "postgres:17-trixie@$d1" "postgres:17-trixie@$d1"
case_ "引用符とコメントがあっても同じ参照なら通る" 0 "" "\"postgres:17-trixie@$d1\" # 開発用" "'postgres:17-trixie@$d1'"
case_ "CIの中で作るイメージ（zero:ci-\${{ github.run_id }}）は対象外" 0 "" "postgres:17-trixie@$d1" 'zero:ci-${{ github.run_id }}'
case_ "PostgreSQL 17 の修正版のタグも通る" 0 "" "postgres:17.7-trixie@$d1" "postgres:17.7-trixie@$d1"
case_ "ワークフローのダイジェストが compose.yaml と違うと落ちる" 1 "$mismatch" "postgres:17-trixie@$d2" "postgres:17-trixie@$d1"
case_ "ワークフローのタグが compose.yaml と違うと落ちる" 1 "$mismatch" "postgres:17-trixie@$d1" "postgres:17-bookworm@$d1"
case_ "ワークフローのイメージがダイジェストで固定されていないと落ちる" 1 "$not_pinned: postgres:17-trixie" "postgres:17-trixie@$d1" "postgres:17-trixie"
case_ "compose.yaml にないイメージをワークフローで使うと落ちる" 1 "$mismatch" "postgres:17-trixie@$d1" "redis:8@$d1"
case_ "compose.yaml のイメージがダイジェストで固定されていないと落ちる" 1 "compose.yaml のイメージが$not_pinned" "postgres:17-trixie"
case_ "PostgreSQL 18 は落ちる" 1 "メジャー版が 17 ではありません" "postgres:18-trixie@$d1" "postgres:18-trixie@$d1"
case_ "PostgreSQL 170 のような別の版は落ちる" 1 "メジャー版が 17 ではありません" "postgres:170@$d1"
case_ "タグのない PostgreSQL は落ちる" 1 "メジャー版が 17 ではありません" "postgres@$d1"
case_ "レジストリ付きの PostgreSQL 18 も落ちる" 1 "メジャー版が 17 ではありません" "registry.example.invalid:5000/library/postgres:18@$d1"

# --- \${{ }} を含む値（#35）：対象外は zero:ci-\${{ github.run_id }} だけ ---
case_ "リポジトリ変数で渡すイメージ（\${{ vars.X }}）は落ちる" 1 "$not_pinned: \${{ vars.PG }}" "postgres:17-trixie@$d1" '${{ vars.PG }}'
case_ "matrix で渡すイメージ（\${{ matrix.img }}）は落ちる" 1 "$not_pinned: \${{ matrix.img }}" "postgres:17-trixie@$d1" '"${{ matrix.img }}"'
case_ "CIの中で作るイメージに似た別の名前（zero:ci-\${{ vars.X }}）は落ちる" 1 "$not_pinned" "postgres:17-trixie@$d1" 'zero:ci-${{ vars.X }}'
case_ "式の後ろにダイジェストを付けても compose.yaml になければ落ちる" 1 "$mismatch" "postgres:17-trixie@$d1" "\${{ vars.PG }}@$d1"
case_ "値のない image: は落ちる" 1 "値を読めません" "postgres:17-trixie@$d1" ""

db="postgres:17-trixie@$d1"
compose_ok="$(compose_of "$db")"

# --- container: の短縮形と uses: docker:// （#35）---
raw "container: の短縮形でダイジェストのないイメージは落ちる" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    runs-on: x\n    container: postgres:18          # 短縮形\n    steps:\n      - run: true'
raw "container: の短縮形で compose.yaml にないイメージは落ちる" 1 "$mismatch" "$compose_ok" \
  $'jobs:\n  a:\n    container: "postgres:16@'"$d1"$'"\n    steps:\n      - run: true'
raw "container: の短縮形で \${{ }} を使うと落ちる" 1 "$not_pinned: \${{ vars.IMG }}" "$compose_ok" \
  $'jobs:\n  a:\n    container: ${{ vars.IMG }}\n    steps:\n      - run: true'
raw "container: の短縮形でも compose.yaml と同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    container: '"$db"$'\n    steps:\n      - run: true'
raw "container: の下の image: も読む" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    container:\n      image: postgres:18\n      options: --cpus 1\n    steps:\n      - run: true'
raw "uses: docker:// でダイジェストのないイメージは落ちる" 1 "$not_pinned: alpine:3" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - uses: docker://alpine:3'
raw "uses: docker:// で compose.yaml と同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - uses: "docker://'"$gl"$'"'
raw "アクションの with: image: で CIの中で作るイメージは通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - uses: example/sbom@0123\n        with:\n          image: zero:ci-${{ github.run_id }}'

# --- docker run / pull / create（#35）---
raw "docker run の引数（>- の折り返し）で compose.yaml と同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - name: gitleaks\n        run: >-\n          docker run --rm -v "$PWD:/repo" -w /repo\n          '"$gl"$'\n          git --redact --exit-code 1 .'
raw "docker run の引数（>- の折り返し）のダイジェストが compose.yaml と違うと落ちる" 1 "$mismatch: zricethezav/gitleaks:v8.30.1@$d2" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - name: gitleaks\n        run: >-\n          docker run --rm -v "$PWD:/repo" -w /repo\n          zricethezav/gitleaks:v8.30.1@'"$d2"$'\n          git --redact --exit-code 1 .'
raw "docker run の引数（>- の折り返し）でダイジェストがないと落ちる" 1 "docker のコマンドのイメージが$not_pinned" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: >-\n          docker run --rm -v "$PWD:/repo"\n          zricethezav/gitleaks:v8.30.1\n          git .'
raw "1行の run: docker run でダイジェストがないと落ちる" 1 "docker のコマンドのイメージが$not_pinned" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm alpine:3 true'
raw "run: | の中の docker pull でダイジェストがないと落ちる（次の行の固定した参照で隠れない）" 1 "ci.yml:5 の docker のコマンドのイメージが$not_pinned: alpine:3" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          docker pull alpine:3\n          docker run --rm '"$gl"$' version'
raw "run: | の中の行末 \\ でつないだ docker run は1つのコマンドとして読む" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          docker run --rm \\\n            -w /repo \\\n            '"$gl"$' version\n          echo done'
three_cmds=$'jobs:\n  a:\n    steps:\n      - run: |\n          docker container run --rm alpine:3 true\n          docker image pull alpine:3\n          docker create alpine:3'
raw "docker container run も読む" 1 "ci.yml:5 の docker のコマンドのイメージが$not_pinned: alpine:3" "$compose_ok" "$three_cmds"
raw "docker image pull も読む" 1 "ci.yml:6 の docker のコマンドのイメージが$not_pinned: alpine:3" "$compose_ok" "$three_cmds"
raw "docker create も読む" 1 "ci.yml:7 の docker のコマンドのイメージが$not_pinned: alpine:3" "$compose_ok" "$three_cmds"
raw "docker run で CIの中で作るイメージは通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm "zero:ci-${{ github.run_id }}" --version'
raw "docker build・docker image rm・docker compose run は対象外" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker build -t "zero:ci-${{ github.run_id }}" .\n      - run: docker image rm -f "zero:ci-${{ github.run_id }}" || true\n      - run: docker compose -f deploy/compose.yaml run --rm gitleaks'
raw "コメントの中の固定した参照も compose.yaml との一致を確かめる" 1 "$mismatch: redis:8@$d1" "$compose_ok" \
  $'# 例: redis:8@'"$d1"$'\njobs:\n  a:\n    steps:\n      - run: true'

# --- 値のない container:（PR #49 のレビューの必須）---
cannot_read="イメージの値を読めません"
raw "値のない container: の次の行に短縮形を書くと落ちる" 1 "ci.yml:3 の$cannot_read" "$compose_ok" \
  $'jobs:\n  a:\n    container:\n      postgres:18\n    steps:\n      - run: true'
raw "値のない container: の下に image: がないと落ちる" 1 "ci.yml:3 の$cannot_read" "$compose_ok" \
  $'jobs:\n  a:\n    container:\n      options: --cpus 1\n    steps:\n      - run: true'
raw "値のない container: がファイルの最後で終わると落ちる" 1 "ci.yml:3 の$cannot_read" "$compose_ok" \
  $'jobs:\n  a:\n    container:'
raw "値のない container: の下の image: が compose.yaml と同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    container:\n      image: '"$db"$'\n      options: --cpus 1\n    steps:\n      - run: true'
raw "ジョブの名前の container: はキーとして扱わない" 0 "" "$compose_ok" \
  $'jobs:\n  container:\n    runs-on: x\n    steps:\n      - run: true'
raw "サービスの名前の image: はキーとして扱わない" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      image:\n        image: '"$db"$'\n    steps:\n      - run: true'

# --- YAML の別の書き方（PR #49 のレビューの推奨）：読むか、読めなければ落とす ---
raw "引用符で包んだキー（\"container\":）も読む" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    "container": postgres:18\n    steps:\n      - run: true'
raw "引用符で包んだキー（\x27image\x27:）も読む" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      pg:\n        \x27image\x27: postgres:18'
raw "コロンの前に空白があるキー（image :）も読む" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      pg:\n        image : postgres:18'
raw "フロー形式の services（{image: x}）は読めないので落ちる" 1 "ci.yml:3 にイメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    services: {pg: {image: postgres:18}}'
raw "複数行に分けたフロー形式も読めないので落ちる" 1 "イメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    services: {pg:\n      {image: postgres:18}}'
raw "値を次の行に書いた uses: docker:// は読めないので落ちる" 1 "ci.yml:5 にイメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - uses:\n          docker://alpine:3'
raw "ブロック（>-）に書いた uses: docker:// は読めないので落ちる" 1 "ci.yml:5 にイメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - uses: >-\n          docker://alpine:3'
raw "引用符で包んだキーの uses: docker:// も読む" 1 "$not_pinned: alpine:3" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - "uses": docker://alpine:3'
raw "中身のないブロックの後の image: を読み落とさない" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      pg:\n        env: |\n        image: postgres:18'
raw "アンカー付きの値のないキーの下の image: も読む（同じ参照なら通る）" 0 "" "$compose_ok" \
  $'x-pg: &pg\n  image: '"$db"$'\njobs:\n  a:\n    steps:\n      - run: true'

# --- docker のコマンドの別の書き方（PR #49 のレビューの推奨）---
docker_np="docker のコマンドのイメージが$not_pinned: alpine:3"
raw "docker の全体のオプション（--log-level）をはさんでも読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker --log-level error run alpine:3'
raw "docker の全体のオプション（-H）をはさんでも読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker -H unix:///x run alpine:3'
raw "知らない全体のオプションは解析できないので落ちる" 1 "イメージの引数を決められません: docker の全体のオプション --unknown" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker --unknown x run alpine:3'
raw "知らない run のオプションは解析できないので落ちる" 1 "イメージの引数を決められません: オプション --unknown" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --unknown x '"$gl"
raw "ブロック記号なしの複数行の値の docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker\n          run alpine:3'
raw "引用符の複数行の値の docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "docker\n          run alpine:3"'
raw "「-」の下の複数行の docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - docker\n        run alpine:3'
raw "コマンドの別の引数に固定した参照があっても、イメージの引数がタグだけなら落ちる" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm alpine:3 echo '"$gl"
raw "対象外は完全一致：イメージの後ろの引数に zero:ci-\${{ github.run_id }} があっても落ちる" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm alpine:3 zero:ci-${{ github.run_id }}'
raw "対象外は完全一致：-e の値に zero:ci-\${{ github.run_id }} があっても落ちる" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run -e X=zero:ci-${{ github.run_id }} alpine:3'
raw "対象外は完全一致：&& でつないだ別の docker run は別に確かめる" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm "zero:ci-${{ github.run_id }}" --version && docker run alpine:3'
raw "シェルのコメントの行末の \\ で次の行の docker run を隠せない" 1 "ci.yml:6 の $docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          # memo \\\n          docker run alpine:3'
raw "引用符の中の # で後ろの docker run を隠せない" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          echo "a #b"; docker run alpine:3'
raw "変数で渡すイメージは落ちる" 1 "docker のコマンドのイメージが$not_pinned: \$IMG" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm "$IMG"'
raw "イメージの引数のない docker run は落ちる" 1 "docker のコマンドの$cannot_read" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm'
raw "-it のまとめ書きと --opt=値 を読み飛ばして同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: sudo docker run -it --rm=true --network=none -v "$PWD:/repo" -- '"$gl"$' git .'

# --- 文字列として渡す docker のコマンド（#53）---
raw "bash -c で渡す docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: bash -c "docker run --rm alpine:3 true"'
raw "sh -c で渡す docker pull も読む（単一引用符）" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          sh -c \x27docker pull alpine:3\x27'
raw "eval で渡す docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: eval "docker run alpine:3"'
raw "入れ子の sh -c の中の bash -c の docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: sh -c "bash -c \x27docker run alpine:3\x27"'
raw "二重引用符の中の \$(docker run …) も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: echo "$(docker run alpine:3 cat /etc/os-release)"'
raw "bash の \$'…' のエスケープ（\\x63・\\165）で崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c $\x27do\\x63ker r\\165n alpine:3\x27'
raw "bash の \$\"…\" で渡す docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          eval $"docker run alpine:3"'
raw "シェルの \\ や引用符で崩した docker の語も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          d\\ocker \x27\x27"r"un alpine:3'
raw "bash -c で渡す docker run も、同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: bash -c "docker run --rm '"$gl"$' version"'
raw "docker.sock のような1語の引数は docker のコマンドとして読まない" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: ls "/var/run/docker.sock"'
# 組み合わせ（PR #54 のレビューの必須2）：文字列として渡す中で docker の語を崩す
raw "bash -c で渡す文字列の中の \\ で崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c \x27d\\ocker run alpine:3\x27'
raw "bash -c で渡す文字列の中の引用符（\x27\x27）で崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c "do\x27\x27cker run alpine:3"'
raw "bash -c で渡す文字列の中の \$'…'（\\x64）で崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c "$\x27\\x64ocker\x27 run alpine:3"'
raw "bash -c で渡す二重引用符の中の \\ で崩した docker run も読む（\\ は内側のシェルまで残る）" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c "d\\ocker run alpine:3"'
raw "入れ子の sh -c と bash -c の中の \\ で崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          sh -c "bash -c \x27d\\\\ocker run alpine:3\x27"'
raw "docker の語を含まない複数語の引数を読み直しても、問題がなければ通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c "echo hello world; ls -la"\n          echo "a b" \x27c d\x27'
# 引数をつないでから読み直すコマンドに、崩した docker を1語の引数で渡す（PR #54 の再レビューの必須1）
# join_case <名前> <run: | の中の1行>
join_case() {
  raw "$1" 1 "$docker_np" "$compose_ok" $'jobs:\n  a:\n    steps:\n      - run: |\n          '"$2"
}
join_case "eval に \\ で崩した docker を1語の引数で渡しても読む" 'eval d\\ocker run alpine:3'
join_case "eval に単一引用符の中の \\ で崩した docker を1語の引数で渡しても読む" "eval 'd\\ocker' run alpine:3"
join_case "eval に二重引用符の中の '' で崩した docker を1語の引数で渡しても読む" "eval \"do''cker\" run alpine:3"
join_case "eval に \$'…' のまま崩した docker を1語の引数で渡しても読む" "eval \"\$'\\x64ocker'\" run alpine:3"
join_case "ssh に \\ で崩した docker を1語の引数で渡しても読む" "ssh host 'd\\ocker' run alpine:3"
join_case "sh -c の中の eval に崩した docker を1語の引数で渡しても読む" "sh -c \"eval 'd\\\\ocker' run alpine:3\""
join_case "watch に崩した docker を1語の引数で渡しても読む" "watch -n 1 'd\\ocker' run alpine:3"
join_case "xargs で bash -c に崩した docker を渡しても読む" "echo x | xargs bash -c 'd\\ocker run alpine:3'"
join_case "env・nohup・timeout の後ろの eval に崩した docker を渡しても読む" "env A=1 nohup timeout 5 eval 'd\\ocker' run alpine:3"
join_case "env・nohup・timeout の後ろの docker run も読む" "env A=1 nohup timeout 5 docker run alpine:3"
join_case "echo の出力を bash に渡す形で崩した docker を1語の引数にしても読む" "echo 'd\\ocker' run alpine:3 | bash"
join_case "崩さない eval の docker run も読む（比べるため）" "eval docker run alpine:3"
raw "\\ や引用符を含む引数を読み直しても、docker がなければ通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          sed -e \x27s/\\.x/y/\x27 "it\x27s" a\\ b\n          eval "echo \x27a b\x27" \x27x\\y\x27'
raw "eval に崩した docker を1語の引数で渡しても、同じ参照なら通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          eval \x27d\\ocker\x27 run --rm '"$gl"$' version'

# 波かっこの展開（PR #54 の再レビューの推奨1）：展開はまねせず、引用符の外にあれば落とす
brace="波かっこの展開"
raw "波かっこの展開（{docker,run,x}）は落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          {docker,run,alpine:3}'
raw "bash -c に渡す波かっこの展開（{d\\\\ocker,run,x}）も落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          bash -c "{d\\\\ocker,run,alpine:3}"'
raw "語の途中の波かっこの展開（d{o,}cker）も落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          d{o,}cker run alpine:3'
raw "文字の範囲の波かっこの展開（{c..e}ocker）も落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          {c..e}ocker run alpine:3'
raw "docker の後ろの引数の波かっこの展開（docker {run,x} x）も落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          docker {run,x} alpine:3'
raw "eval に引用符で渡す波かっこ（\x27{docker,run,x}\x27）も、読み直すと展開されるので落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          eval \x27{docker,run,alpine:3}\x27'
raw "echo の出力を bash に渡す波かっこ（\x27{docker,run,x}\x27）も落とす" 1 "$brace" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          echo \x27{docker,run,alpine:3}\x27 | bash'
raw "引用符の中の波かっこ（JSON）、\${…}・\${{ }}、数の範囲、docker と関係ない「,」の展開は通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          curl -d \x27{"a":1,"b":2}\x27 "{x,y}" \\{p,q\\} "${A,,}" ${B:-x} ${{ github.run_id }}\n          for i in {1..3}; do echo "$i"; done\n          cp a.txt{,.bak}'

# --- YAML の二重引用符のエスケープ（#53）---
yaml_esc="二重引用符の値のエスケープ"
raw "YAML の二重引用符の \\x エスケープで docker の語を崩しても読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "do\\x63ker run alpine:3"'
raw "YAML の二重引用符の \\u エスケープで run の語を崩しても読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "docker r\\u0075n alpine:3"'
raw "YAML の二重引用符の \\x エスケープで書いたイメージの値も読む" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      pg:\n        image: "postgres\\x3a18"'
raw "YAML の二重引用符の \\\" と \\\\ は読んで通す" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "echo \\"a\\\\\\\\b\\""'
raw "YAML の二重引用符の行末の \\（改行のエスケープ）は読めないので落とす" 1 "$yaml_esc" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "do\\\n          cker run alpine:3"'
raw "YAML の二重引用符のエスケープで ASCII の外の文字にしたら落とす" 1 "$yaml_esc" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "docker run alpine:3\\u3042"'
raw "YAML の単一引用符の \x27\x27 は \x27 として読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: \x27sh -c \x27\x27docker run alpine:3\x27\x27\x27'
# 組み合わせ（PR #54 のレビューの必須1）：フロー形式（{ }・[ ]）の中の二重引用符のエスケープ
raw "フロー形式の中の二重引用符のエスケープで書いたキー（{\"\\x69mage\": x}）も読めないので落ちる" 1 "ci.yml:4 にイメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      pg: {"\\x69mage": postgres:18}'
raw "フロー形式の中の二重引用符のエスケープで書いた docker:// も読めないので落ちる" 1 "ci.yml:4 にイメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - {uses: "\\x64ocker://alpine:3"}'
raw "フロー形式の中の二重引用符のエスケープで崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - {run: "do\\x63ker run alpine:3"}'
raw "フロー形式の列（[ ]）の中の二重引用符のエスケープで崩した docker run も読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps: [{run: "do\\x63ker run alpine:3"}]'
raw "アンカー付きのフロー形式の中の二重引用符のエスケープで書いたキーも読めないので落ちる" 1 "にイメージの指定らしい書き方がありますが" "$compose_ok" \
  $'jobs:\n  a:\n    services:\n      pg: &pg {"\\x69mage": postgres:18}'
raw "フロー形式の中の二重引用符の読めないエスケープは落とす" 1 "$yaml_esc" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - {run: "docker run alpine:3\\u3042"}'
raw "フロー形式でない行の二重引用符はシェルの引用符なので、YAML のエスケープとして読まない" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: echo "\\$HOME [x]"'

# --- 「- key: |」のブロックの範囲（#53）---
raw "「- run: |」と同じ字下げの image: はブロックの外として読む（中身のないブロックの後）" 1 "$not_pinned: postgres:18" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n        image: postgres:18'
raw "「- run: |」の中身の docker run も読む（字下げがキーより深い）" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n         docker run alpine:3'
raw "「- |」のブロックの中身はブロックとして読む（キーとして読まない）" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - |\n        echo image: postgres:18'

# --- ローカルのアクション（uses: ./…。#53）---
# local_case <名前> <期待する終了コード> <出力に含まれるべき文字列> <ワークフロー> [<action.yml の置き場> <中身>]...
#   一時フォルダをリポジトリのルートとして、3つ目の引数で check-image-pins.sh に渡す。
local_case() {
  local name="$1" want="$2" pattern="$3" wf="$4"
  shift 4
  n=$((n + 1))
  local dir="$T/$n"
  mkdir -p "$dir/repo/.github/workflows"
  mk_dockerfile "$dir/repo"
  printf '%s\n' "$compose_ok" >"$dir/repo/compose.yaml"
  printf '%s\n' "$wf" >"$dir/repo/.github/workflows/ci.yml"
  while [[ $# -ge 2 ]]; do
    mkdir -p "$dir/repo/$1"
    printf '%s\n' "$2" >"$dir/repo/$1/action.yml"
    shift 2
  done
  local out rc
  out="$("$check" "$dir/repo/compose.yaml" "$dir/repo/.github/workflows" "$dir/repo" 2>&1)"; rc=$?
  judge "$name" "$want" "$pattern" "$rc" "$out"
}
uses_local=$'jobs:\n  a:\n    steps:\n      - uses: ./.github/actions/x'
local_case "ローカルのアクションの docker のイメージ（runs.image: docker://）も読む" 1 "action.yml:3 のイメージが$not_pinned: alpine:3" "$uses_local" \
  ".github/actions/x" $'runs:\n  using: docker\n  image: docker://alpine:3'
local_case "ローカルのアクションの Dockerfile（runs.image: Dockerfile）は固定を確かめられないので落とす" 1 "$not_pinned: Dockerfile" "$uses_local" \
  ".github/actions/x" $'runs:\n  using: docker\n  image: Dockerfile'
local_case "ローカルの複合アクションの中の docker run も読む" 1 "$docker_np" "$uses_local" \
  ".github/actions/x" $'runs:\n  using: composite\n  steps:\n    - run: docker run alpine:3\n      shell: bash'
local_case "ローカルのアクションの中のイメージも compose.yaml と同じ参照なら通る" 0 "" "$uses_local" \
  ".github/actions/x" $'runs:\n  using: composite\n  steps:\n    - run: docker run --rm '"$gl"$' version\n      shell: bash'
local_case "ローカルのアクションが見つからなければ落とす" 1 "ローカルのアクション（./.github/actions/x）の action.yml が見つかりません" "$uses_local"
local_case "ローカルのアクションがリポジトリの外を指せば落とす" 1 "リポジトリの外" \
  $'jobs:\n  a:\n    steps:\n      - uses: ./../outside'
local_case "ローカルのアクションから使う別のローカルのアクションも読む" 1 "$not_pinned: alpine:3" "$uses_local" \
  ".github/actions/x" $'runs:\n  using: composite\n  steps:\n    - uses: "./.github/actions/y"' \
  ".github/actions/y" $'runs:\n  using: docker\n  image: docker://alpine:3'
local_case "互いに使い合うローカルのアクションでも止まる" 0 "" "$uses_local" \
  ".github/actions/x" $'runs:\n  using: composite\n  steps:\n    - uses: ./.github/actions/y' \
  ".github/actions/y" $'runs:\n  using: composite\n  steps:\n    - uses: ./.github/actions/x'
local_case "ローカルの再利用ワークフロー（uses: ./.github/workflows/…）はワークフローとして読み、見つからないとはしない" 0 "" \
  $'jobs:\n  a:\n    uses: ./.github/workflows/ci.yml'

# リンクでリポジトリの外に出る（PR #54 のセキュリティレビューの推奨1）。外のファイルは読まず、中身も出さない
# link_case <名前> <リンクの置き場（リポジトリのルートから）> <ワークフロー>
link_case() {
  local name="$1" link="$2" wf="$3"
  n=$((n + 1))
  local dir="$T/$n"
  mkdir -p "$dir/repo/.github/workflows" "$dir/outside/x" "$(dirname "$dir/repo/$link")"
  mk_dockerfile "$dir/repo"
  printf '%s\n' "$compose_ok" >"$dir/repo/compose.yaml"
  printf '%s\n' "$wf" >"$dir/repo/.github/workflows/ci.yml"
  # 外のファイル。読めばイメージの指定として本文が出る行を入れておく
  printf 'image: OUTSIDE-SECRET-LINE\n' >"$dir/outside/x/action.yml"
  printf 'image: OUTSIDE-SECRET-LINE\n' >"$dir/outside/w.yml"
  case "$link" in
    */action.yml) ln -s "$dir/outside/x/action.yml" "$dir/repo/$link" ;;
    *.yml) ln -s "$dir/outside/w.yml" "$dir/repo/$link" ;;
    *) ln -s "$dir/outside/x" "$dir/repo/$link" ;;
  esac
  local out rc
  out="$("$check" "$dir/repo/compose.yaml" "$dir/repo/.github/workflows" "$dir/repo" 2>&1)"; rc=$?
  if [[ "$out" == *OUTSIDE-SECRET-LINE* ]]; then
    judge "$name（外のファイルの中身を出さない）" 1 "外のファイルの中身が出力に出た" 9 "$out"
  else
    judge "$name" 1 "リポジトリの外" "$rc" "$out"
  fi
}
link_case "ローカルのアクションの action.yml がリポジトリの外へのリンクなら落とし、外を読まない" \
  ".github/actions/x/action.yml" "$uses_local"
link_case "ローカルのアクションのフォルダがリポジトリの外へのリンクなら落とし、外を読まない" \
  ".github/actions/x" "$uses_local"
link_case "ローカルの再利用ワークフローがリポジトリの外へのリンクなら落とし、外を読まない" \
  ".github/reusable/w.yml" $'jobs:\n  a:\n    uses: ./.github/reusable/w.yml'

# --- ワークフロー本体・compose.yaml・Dockerfile がリンクでリポジトリの外を指す（#95）---
# outside_case <名前> <リンクにするもの（wf-file・wf-dir・compose・dockerfile）> <出力に含まれるべき文字列>
#   外のファイルには、読めばエラーとして本文が出る行を入れておき、出力に出ないことも確かめる
outside_case() {
  local name="$1" what="$2" pattern="$3"
  n=$((n + 1))
  local dir="$T/$n" r
  r="$dir/repo"
  mkdir -p "$r/.github" "$dir/outside/wf"
  mk_dockerfile "$r"
  printf '%s\n' "$compose_ok" >"$r/compose.yaml"
  # 外のファイル：どれも、読めば固定されていないイメージとして本文が出る
  printf 'jobs:\n  a:\n    services:\n      p:\n        image: OUTSIDE-SECRET-LINE\n' >"$dir/outside/wf/ci.yml"
  printf 'services:\n  db:\n    image: OUTSIDE-SECRET-LINE\n' >"$dir/outside/compose.yaml"
  printf 'FROM OUTSIDE-SECRET-LINE\n' >"$dir/outside/Dockerfile"
  case "$what" in
    wf-dir) ln -s "$dir/outside/wf" "$r/.github/workflows" ;;
    *) mkdir -p "$r/.github/workflows"; printf 'jobs:\n  a:\n    steps:\n      - run: true\n' >"$r/.github/workflows/ci.yml" ;;
  esac
  case "$what" in
    wf-file) ln -s "$dir/outside/wf/ci.yml" "$r/.github/workflows/x.yml" ;;
    compose) rm "$r/compose.yaml"; ln -s "$dir/outside/compose.yaml" "$r/compose.yaml" ;;
    dockerfile) rm "$r/deploy/Dockerfile"; ln -s "$dir/outside/Dockerfile" "$r/deploy/Dockerfile" ;;
  esac
  local out rc
  out="$("$check" "$r/compose.yaml" "$r/.github/workflows" "$r" 2>&1)"; rc=$?
  if [[ "$out" == *OUTSIDE-SECRET-LINE* ]]; then
    judge "$name（外のファイルの中身を出さない）" 1 "外のファイルの中身が出力に出た" 9 "$out"
  else
    judge "$name" 1 "$pattern" "$rc" "$out"
  fi
}
outside_case "ワークフローのファイルがリポジトリの外へのリンクなら落とし、外を読まない" wf-file "x.yml がリポジトリの外を指しています"
outside_case "ワークフローのフォルダがリポジトリの外へのリンクなら落とし、外を読まない" wf-dir "ci.yml がリポジトリの外を指しています"
outside_case "compose.yaml がリポジトリの外へのリンクなら止め、外を読まない" compose "compose のファイル がリポジトリの外を指しています"
outside_case "Dockerfile がリポジトリの外へのリンクなら止め、外を読まない" dockerfile "Dockerfile がリポジトリの外を指しています"
# リンクでも、たどった先がリポジトリの中なら読む（中のファイルへのリンクを一律に落とすのではない）
n=$((n + 1))
dir="$T/$n/repo"
mkdir -p "$dir/.github/workflows" "$dir/shared"
mk_dockerfile "$dir"
printf '%s\n' "$compose_ok" >"$dir/compose.yaml"
printf 'jobs:\n  a:\n    services:\n      p:\n        image: alpine:3\n' >"$dir/shared/w.yml"
ln -s "$dir/shared/w.yml" "$dir/.github/workflows/w.yml"
out="$("$check" "$dir/compose.yaml" "$dir/.github/workflows" "$dir" 2>&1)"; rc=$?
judge "ワークフローのリンクの先がリポジトリの中なら、その中身を読む" 1 "shared/w.yml:5 のイメージが$not_pinned: alpine:3" "$rc" "$out"

# --- 変数・ファイル名の展開で docker を組み立てる形（#95。PR #54 のレビューで限界としたもの）---
# 展開の形 × 書き方（そのまま、ブロック、bash -c、eval、フロー形式、YAML の二重引用符）を掛け合わせて落とす
expand_msg="docker になりうるので読みません"
expand_forms=(
  'd$@ocker run x'
  'd${X}ocker run x'
  'd$1ocker run x'
  '${X:-docker} run x'
  '${X-/usr/bin/docker} run x'
  '${X:=docker} run x'
  '${X:+docker} run x'
  'd${{ vars.X }}ocker run x'
  '/usr/bin/d?cker run x'
  '/usr/bin/d[o]cker run x'
  '/usr/*/d[o]cker run x'
  '/usr/bin/dock*r run x'
  '/usr/bin/d[!x]cker run x'
  'sudo /usr/bin/d?cker run x'
  # 文字の組の POSIX の種類と、先頭が「]」の組（PR #103 のレビューの必須3）
  '/usr/bin/d[[:lower:]]cker run x'
  '/usr/bin/d[[:alpha:]]cker run x'
  '/usr/bin/d[[.o.]]cker run x'
  '/usr/bin/d[[=o=]]cker run x'
  '/usr/bin/d[]o]cker run x'
  '/usr/bin/d[!]x]cker run x'
  # 語の途中のコマンド置換と算術展開（PR #103 のレビューの推奨4）
  'd$()ocker run x'
  'd``ocker run x'
  'd$((0))ocker run x'
  'd$(printf o)cker run x'
  'd$(echo $(true))ocker run x'
  # 中に「(」を含むコマンド置換と、エスケープしたバッククォートを含むバッククォート（PR #103 の再レビュー）
  'd$( (true) )ocker run x'
  'd$(:;(:))ocker run x'
  'd$(echo "(" >/dev/null)ocker run x'
  'd$(: "(")ocker run x'
  'd$(echo ")")ocker run x'
  'd`true \`true\``ocker run x'
  # 閉じないコマンド置換（残りは何にでもなるとみなす）
  'd$(true run x'
  # 拡張グロブ（shopt -s extglob の後なら docker になる。PR #103 の再レビューの推奨）
  '/usr/bin/d@(o)cker run x'
  '/usr/bin/d+(o)cker run x'
  '/usr/bin/d?(o)cker run x'
  '/usr/bin/d*(o)cker run x'
  '/usr/bin/d!(x)cker run x'
)
# YAML の二重引用符の中に書くため、\ と " をエスケープする（フロー形式の試験）
yaml_dq() { local v="${1//\\/\\\\}"; printf '%s' "${v//\"/\\\"}"; }
for f in "${expand_forms[@]}"; do
  raw "展開で組み立てた docker（${f}）をそのまま書くと落ちる" 1 "$expand_msg" "$compose_ok" \
    "$(printf 'jobs:\n  a:\n    steps:\n      - run: %s' "$f")"
  raw "展開で組み立てた docker（${f}）をブロックに書いても落ちる" 1 "$expand_msg" "$compose_ok" \
    "$(printf 'jobs:\n  a:\n    steps:\n      - run: |\n          echo start\n          %s' "$f")"
  raw "展開で組み立てた docker（${f}）を bash -c に単一引用符で渡しても落ちる" 1 "$expand_msg" "$compose_ok" \
    "$(printf "jobs:\n  a:\n    steps:\n      - run: bash -c '%s'" "$f")"
  raw "展開で組み立てた docker（${f}）を eval に二重引用符で渡しても落ちる" 1 "$expand_msg" "$compose_ok" \
    "$(printf 'jobs:\n  a:\n    steps:\n      - run: eval "%s"' "$f")"
  raw "展開で組み立てた docker（${f}）をフロー形式に書いても落ちる" 1 "$expand_msg" "$compose_ok" \
    "$(printf 'jobs:\n  a:\n    steps: [{run: "%s"}]' "$(yaml_dq "$f")")"
done
raw "単一引用符の語を eval でつないで読み直すとグロブになる形（eval /usr/bin/'d[o]cker' run x）も落ちる" 1 "$expand_msg" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: eval /usr/bin/\'d[o]cker\' run x'
raw "YAML の二重引用符のエスケープで書いたグロブ（\"/usr/bin/d\\x3fcker run x\"）も落ちる" 1 "$expand_msg" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: "/usr/bin/d\\x3fcker run x"'
raw "語の途中に変数を挟んだ docker を echo で | bash に渡す形も落ちる" 1 "$expand_msg" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: echo d${X}ocker run x | bash'
# 通るもの：docker になりえない展開（ふつうのワークフローの書き方）
raw "docker になりえない変数・グロブ（\$GITHUB_OUTPUT・src/*.cs・\${X:-default}・docs/**）は通る" 0 "" "$compose_ok" \
  $'on:\n  push:\n    paths-ignore: ["docs/**", "**/*.md"]\njobs:\n  a:\n    steps:\n      - run: |\n          echo "sha=$GITHUB_SHA" >> "$GITHUB_OUTPUT"\n          ls src/*.cs\n          echo ${X:-default} "${{ github.run_id }}"\n          scripts/x.sh "$BASE_SHA"'
raw "docker になりえない文字の組・コマンド置換（[main]・[[:digit:]]x・\$(date)）は通る" 0 "" "$compose_ok" \
  $'on:\n  push:\n    branches: [main]\njobs:\n  a:\n    steps:\n      - run: |\n          ls log[[:digit:]]x\n          echo "now=$(date)" `true`\n          echo $((1 + 2))'
raw "コマンド置換の中の docker のコマンドは、これまでどおり読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: echo "$(docker run alpine:3)"'
raw "中にかっこ・引用符を含む、docker になりえないコマンド置換と拡張グロブ（jq の '(.b)'・@(foo|bar)）は通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          echo "v=$(jq -r \'.a | (.b)\' f.json)" "$(echo ")")"\n          ls @(foo|bar).txt'
raw "中に「(」を含むコマンド置換の中の docker のコマンドも読む" 1 "$docker_np" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: echo "$( (docker run alpine:3) )"'
raw "語の全体が変数のもの（\$DOCKER run x）は、残る限界として読まない（通る）" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: $DOCKER run x'

# --- Dockerfile の FROM などの固定（#95）---
# df_case <名前> <期待する終了コード> <出力に含まれるべき文字列> <Dockerfile の中身>
df_case() {
  local name="$1" want="$2" pattern="$3"
  n=$((n + 1))
  local dir="$T/$n"
  mkdir -p "$dir/wf" "$dir/deploy"
  printf '%s\n' "$compose_ok" >"$dir/compose.yaml"
  printf 'jobs:\n  a:\n    steps:\n      - run: true\n' >"$dir/wf/ci.yml"
  printf '%s\n' "$4" >"$dir/deploy/Dockerfile"
  local out rc
  out="$("$check" "$dir/compose.yaml" "$dir/wf" "$dir" 2>&1)"; rc=$?
  judge "$name" "$want" "$pattern" "$rc" "$out"
}
df_np="deploy/Dockerfile:"
df_bad="の書き方を読めません"
a1="alpine:3@$d1"
df_case "ダイジェストで固定した FROM・前の段の名前・番号・scratch は通る" 0 "" \
  "FROM $a1 AS build"$'\nRUN true\nFROM --platform=linux/amd64 '"$a1"$' AS Run\nCOPY --from=build /a /a\nCOPY --from=0 /b /b\nFROM run\nFROM scratch\nCOPY --from=RUN /c /c\nRUN --mount=type=cache,target=/x --mount=type=bind,from=build,target=/y true'
# 数字だけの値を段の番号として読むのは COPY・ADD の --from だけ。FROM と --mount の from= では、BuildKit は
# イメージの名前（docker.io/library/<数字>）として読み、ダイジェストなしで取りに行く（PR #103 の4回目のレビューの必須1）
df_case "FROM 0（数字だけのイメージの名前）は段の番号とみなさず落とす" 1 "${df_np}2 のイメージが$not_pinned: 0" \
  "FROM $a1 AS s"$'\nFROM 0'
df_case "FROM 1 AS x も段の番号とみなさず落とす" 1 "${df_np}2 のイメージが$not_pinned: 1" \
  "FROM $a1 AS s"$'\nFROM 1 AS x'
df_case "RUN --mount の type=bind,from=0 は段の番号とみなさず落とす" 1 "${df_np}2 のイメージが$not_pinned: 0" \
  "FROM $a1 AS s"$'\nRUN --mount=type=bind,from=0,target=/x true'
df_case "RUN --mount の type=cache,from=7 も段の番号とみなさず落とす" 1 "${df_np}2 のイメージが$not_pinned: 7" \
  "FROM $a1 AS s"$'\nRUN --mount=type=cache,from=7,target=/x true'
df_case "ADD --from=0 は段の番号として通る" 0 "" \
  "FROM $a1 AS s"$'\nFROM scratch\nADD --from=0 /a /a'
df_case "数字だけの段の名前（AS 0）は登録せずに落とす" 1 "FROM の段の名前 0 を読めません" \
  "FROM $a1 AS 0"$'\nFROM 0'
df_case "数字で始まる段の名前（AS 1x）も落とす" 1 "FROM の段の名前 1x を読めません" \
  "FROM $a1 AS 1x"
df_case "BuildKit が受け付ける段の名前（大文字・数字・- _ . を含む）は通る" 0 "" \
  "FROM $a1 AS Build-1_a.b"$'\nFROM build-1_a.b'
df_case "ダイジェストで固定していない FROM は落ちる" 1 "${df_np}2 のイメージが$not_pinned: alpine:3" \
  "FROM $a1"$'\nFROM alpine:3'
df_case "タグだけの FROM（ダイジェストが短い）も落ちる" 1 "$not_pinned: alpine:3@sha256:abc" \
  $'FROM alpine:3@sha256:abc'
df_case "小文字の from も読む" 1 "$not_pinned: alpine:3" \
  $'from alpine:3 as x'
df_case "行頭の空白と行末の \\ の続きも読む" 1 "${df_np}1 のイメージが$not_pinned: alpine:3" \
  $'  FROM \\\n# 続きの中のコメント\n\n    alpine:3 \\\n    AS x'
df_case "FROM の --platform の後のイメージも読む" 1 "$not_pinned: alpine:3" \
  $'FROM --platform=$BUILDPLATFORM alpine:3'
df_case "FROM の知らないオプションは落とす" 1 "FROM のオプション --foo=1 を読めません" \
  "FROM --foo=1 $a1"
df_case "FROM の余分な語は落とす" 1 "FROM の書き方を読めません" \
  "FROM $a1 alpine:3"
df_case "ARG の変数を使った FROM は落とす" 1 "FROM のイメージに変数があります" \
  $'ARG BASE=alpine:3\nFROM ${BASE}'
df_case "後で定義する段の名前を先に使うと、イメージとして読んで落とす" 1 "$not_pinned: later" \
  "FROM later"$'\n'"FROM $a1 AS later"
df_case "COPY --from に外のイメージを書くと落ちる" 1 "${df_np}2 のイメージが$not_pinned: alpine:3" \
  "FROM $a1"$'\nCOPY --from=alpine:3 /a /a'
df_case "ADD --from に外のイメージを書くと落ちる" 1 "$not_pinned: alpine:3" \
  "FROM $a1"$'\nADD --chown=1:1 --from=alpine:3 /a /a'
df_case "COPY --from に変数を書くと落ちる" 1 "COPY の --from に変数があります" \
  "FROM $a1"$'\nCOPY --from=$X /a /a'
df_case "COPY --from の値を次の語に書く形は読めないので落とす" 1 "COPY の --from の書き方を読めません" \
  "FROM $a1"$'\nCOPY --from alpine:3 /a /a'
df_case "RUN --mount の from= に外のイメージを書くと落ちる" 1 "$not_pinned: alpine:3" \
  "FROM $a1"$'\nRUN --mount=type=bind,from=alpine:3,target=/x true'
# BuildKit は --mount のキーの大文字・小文字を区別せず、値を CSV として読む（PR #103 のレビューの必須2）
df_case "RUN --mount の FROM=（キーが大文字）も読んで落とす" 1 "$not_pinned: alpine:3" \
  "FROM $a1"$'\nRUN --mount=type=bind,FROM=alpine:3,target=/x true'
df_case "RUN --mount の From=（大文字混じり）も読んで落とす" 1 "$not_pinned: alpine:3" \
  "FROM $a1"$'\nRUN --mount=type=bind,From=alpine:3,target=/x true'
df_case "RUN --mount の項目を引用符で包む形（\"from=alpine:3\"）は読めないので落とす" 1 "の引用符を読めません" \
  "FROM $a1"$'\nRUN --mount=type=bind,"from=alpine:3",target=/x true'
df_case "RUN --mount の項目を単一引用符で包む形も読めないので落とす" 1 "の引用符を読めません" \
  "FROM $a1"$'\nRUN --mount=type=bind,\'from=alpine:3\',target=/x true'
df_case "COPY --from= の値を引用符で包む形も読めないので落とす" 1 "の引用符を読めません" \
  "FROM $a1"$'\nCOPY --from="alpine:3" /a /a'
df_case "RUN --MOUNT=（オプション名が大文字）も読んで落とす" 1 "$not_pinned: alpine:3" \
  "FROM $a1"$'\nRUN --MOUNT=type=bind,from=alpine:3,target=/x true'
df_case "RUN --mount の値を次の語に書く形は読めないので落とす" 1 "の書き方を読めません（--mount=<値> と書いてください）" \
  "FROM $a1"$'\nRUN --mount type=bind,from=alpine:3,target=/x true'
df_case "RUN --mount の from= に前の段の名前を書く形は通る（大文字のキーでも）" 0 "" \
  "FROM $a1 AS src"$'\nRUN --mount=type=bind,FROM=src,target=/x true'
# 行末の \ の続きを、語の途中で切る形（PR #103 の再レビューの必須）。BuildKit は空白を挟まずにつなぐので、
# 命令の名前・オプションの名前・--mount の項目・イメージの名前の途中で切っても、つないだ形で読む。
# FROM・COPY・ADD・RUN と掛け合わせる（2行目以降の行頭の空白は BuildKit も残すので、行頭から書く）
df_split_forms=(
  $'FR\\\nOM alpine:3 AS y'
  $'FROM alp\\\nine:3 AS y'
  $'FROM alpine:3 A\\\nS y'
  $'FROM --plat\\\nform=linux/amd64 alpine:3'
  $'FROM --platform=linux/amd64 alpi\\\nne:3'
  $'CO\\\nPY --from=alpine:3 /a /a'
  $'COPY --fr\\\nom=alpine:3 /a /a'
  $'COPY --from\\\n=alpine:3 /a /a'
  $'COPY --from=alp\\\nine:3 /a /a'
  $'COPY --link --fr\\\nom=alpine:3 /a /a'
  $'AD\\\nD --from=alpine:3 /a /a'
  $'ADD --fr\\\nom=alpine:3 /a /a'
  $'ADD --from=alp\\\nine:3 /a /a'
  $'R\\\nUN --mount=type=bind,from=alpine:3,target=/x true'
  $'RUN --mo\\\nunt=type=bind,from=alpine:3,target=/x true'
  $'RUN --mount=type=bind,\\\nfrom=alpine:3,target=/x true'
  $'RUN --mount=type=bind,fr\\\nom=alpine:3,target=/x true'
  $'RUN --mount=type=bind,from=alp\\\nine:3,target=/x true'
  $'RUN --mount=type=bind,from=alpine:3,\\\n# 続きの中のコメント\ntarget=/x true'
)
for f in "${df_split_forms[@]}"; do
  df_case "行末の \\ で語の途中を切っても、空白なしでつないで読む（${f//$'\n'/⏎}）" 1 "$not_pinned: alpine:3" \
    "FROM $a1 AS s"$'\n'"$f"
done
df_case "行末の \\ の前の空白は残し、語の切れ目として読む（固定した FROM は通る）" 0 "" \
  $'FROM \\\n'"$a1"$' \\\nAS s\nCOPY \\\n--from=s /a /a'
# COPY・ADD・RUN の知らないオプションは落とす（PR #103 の再レビューの必須）
df_case "COPY の知らないオプションは落とす" 1 "COPY のオプション --fr を読めません" \
  "FROM $a1"$'\nCOPY --fr om=alpine:3 /a /a'
df_case "ADD の知らないオプションは落とす" 1 "ADD のオプション --foo=1 を読めません" \
  "FROM $a1"$'\nADD --foo=1 /a /a'
df_case "RUN の知らないオプション（RUN にない --from=）は落とす" 1 "RUN のオプション --from=alpine:3 を読めません" \
  "FROM $a1"$'\nRUN --from=alpine:3 true'
df_case "オプションだけの「--」も落とす" 1 "COPY のオプション -- を読めません" \
  "FROM $a1"$'\nCOPY -- /a /a'
df_case "COPY・ADD・RUN の知っているオプションは通る" 0 "" \
  "FROM $a1 AS s"$'\nCOPY --link --chown=1:1 --chmod=644 --from=s /a /a\nADD --checksum=sha256:00 --keep-git-dir=true --chown=1 https://example.invalid/a /a\nRUN --network=none --security=sandbox --mount=type=cache,target=/c true'
# syntax の指示は、固定していても落とす（PR #103 の再々レビュー。別の読み取り部品が Dockerfile を読むので、この検査の
# 読み方が当てはまらない）。BuildKit は先頭の BOM と「#!」の行を読み飛ばし、「//」と JSON の形の指示も読む
# （PR #103 のレビューの必須1）。指示の位置を決めずに、ファイルのどこにあっても指示の形の行を落とす（厳しい側）
df_syn="syntax の指示は読みません"
df_case "syntax の指示（# syntax=）は落とす" 1 "${df_np}1 の書き方を読めません: $df_syn" \
  "# syntax=docker/dockerfile:1"$'\n'"FROM $a1"
df_case "大文字・空白入りの syntax の指示も落とす" 1 "${df_np}1 の書き方を読めません: $df_syn" \
  "#  SYNTAX = docker/dockerfile:1"$'\n'"FROM $a1"
df_case "ダイジェストで固定した syntax の指示も落とす（読み取り部品が変わると、この検査の読み方が当てはまらない）" 1 "${df_np}1 の書き方を読めません: $df_syn" \
  "# syntax=docker/dockerfile:1@$d1"$'\n'"FROM $a1"
df_case "コメントの後の「# syntax=」も指示として読んで落とす（厳しい側）" 1 "${df_np}2 の書き方を読めません: $df_syn" \
  "# 説明"$'\n'"# syntax=docker/dockerfile:1"$'\n'"FROM $a1"
df_case "「#!」の行の後の「# syntax=」も読んで落とす" 1 "${df_np}2 の書き方を読めません: $df_syn" \
  "#!/usr/bin/env x"$'\n'"# syntax=docker/dockerfile:1"$'\n'"FROM $a1"
df_case "「// syntax=」の形の指示も読んで落とす" 1 "${df_np}1 の書き方を読めません: $df_syn" \
  "// syntax=docker/dockerfile:1"$'\n'"FROM $a1"
df_case "先頭の BOM の後の「# syntax=」も読んで落とす" 1 "${df_np}1 の書き方を読めません: $df_syn" \
  $'\xef\xbb\xbf'"# syntax=docker/dockerfile:1"$'\n'"FROM $a1"
# 指示の行を読み飛ばすと、続きの行の読み方が BuildKit と変わる（BuildKit は「//」の行をコメントとみなさず、RUN の続きにする）
df_case "続きの途中の「//syntax=」（固定したもの）も落とし、続きの後の FROM も読む" 1 "${df_np}4 のイメージが$not_pinned: alpine:3" \
  "FROM $a1 AS s"$'\nRUN true ;\\\n'"//syntax=x@$d1"$'\nFROM alpine:3'
df_case "JSON の形の syntax の指示（ファイル全体が JSON）は落とす" 1 "JSON の形の Dockerfile は読みません" \
  $'{"syntax": "probe.invalid/df:1"}'
df_case "「#!」の行の後の JSON の形も落とす" 1 "${df_np}2 の書き方を読めません: JSON の形" \
  $'#!/usr/bin/env x\n  {"syntax":\n "probe.invalid/df:1"}'
df_case "先頭の BOM の後の 1 行目の FROM も読んで落とす" 1 "${df_np}1 のイメージが$not_pinned: alpine:3" \
  $'\xef\xbb\xbf'"FROM alpine:3"$'\n'"FROM $a1"
df_case "先頭の BOM の後の escape の指示も落とす" 1 "escape の指示は読みません" \
  $'\xef\xbb\xbf'"# escape=\`"$'\n'"FROM $a1"
df_case "先頭の BOM があっても、固定した FROM だけなら通る" 0 "" \
  $'\xef\xbb\xbf'"FROM $a1"
df_case "escape の指示は読めないので落とす" 1 "escape の指示は読みません" \
  "# escape=\`"$'\n'"FROM $a1"
df_case "FROM が1つもなければ落とす" 1 "FROM の命令を1つも読めません" \
  $'# 空\nRUN true'

# --- BuildKit と読み方が分かれる区切りの文字（PR #103 の再々レビューの必須1）---
# BuildKit は語を [ \t\v\f\r] で区切り、オプションの間では 0x85・0xA0 のバイトも、行頭・コメント・指示では Unicode の
# 空白も空白とみなす。区切りの文字 × 置く位置を掛け合わせ、どれも落ちること（と、その理由）を確かめる。
# 位置の「@」を区切りの文字に置き換える。1行目は固定した FROM
df_seps=(
  $'\f' $'\v' $'\r' $'\x01' $'\x1f' $'\x7f'   # 制御文字（改ページ・垂直タブ・行の途中の CR ほか）
  $'\xa0' $'\x85' $'\xc2\xa0' $'\xe3\x80\x80' $'\xe2\x80\x83'   # 0xA0・0x85 のバイト、UTF-8 の NBSP・全角の空白・EM SPACE
)
df_sep_names=(FF VT CR 01 1F 7F A0 85 C2A0 E38080 E28083)
df_sep_forms=(
  'FROM@alpine:3@AS@b'                                       # 命令の名前の後・語の間
  'COPY@--from=alpine:3 /x /x'
  'ADD@--from=alpine:3 /x /x'
  'RUN@--mount=type=bind,from=alpine:3,target=/m true'
  'COPY --chown=0@--from=alpine:3 /x /x'                      # オプションの間
  'ADD --chown=0@--from=alpine:3 /x /x'
  'RUN --network=none@--mount=type=bind,from=alpine:3,target=/m true'
  '@FROM alpine:3 AS b'                                      # 行頭
  $'RUN echo \\@\nFROM alpine:3 AS b'                          # 行の続きの記号の後
  $'#@escape=`\nRUN echo \\\nFROM alpine:3 AS b'               # 指示の「#」の後
  $'@# escape=`\nRUN echo \\\nFROM alpine:3 AS b'              # 指示の「#」の前
  '#@syntax=probe.invalid/df:1'
)
for si in "${!df_seps[@]}"; do
  s="${df_seps[$si]}"
  for f in "${df_sep_forms[@]}"; do
    body="${f//@/$s}"
    if [[ "$s" == $'\r' && "$f" == 'RUN echo \@'* ]]; then
      # 行末の CR は改行の一部（BuildKit も外す）。続きの記号として読み、次の行は RUN の続きになる（BuildKit と同じ）
      df_case "行末の CR は改行の一部として外し、その前の \\ を続きとして読む（${f//$'\n'/⏎}）" 0 "" \
        "FROM $a1 AS s"$'\n'"$body"
      continue
    fi
    if [[ "$si" -lt 6 ]]; then want="タブ以外の制御文字"
    elif [[ "$f" == *escape=* || "$f" == *syntax=* ]]; then want="の指示は読みません"
    else want="ASCII 以外の文字"
    fi
    df_case "区切りの文字 ${df_sep_names[$si]} を置いた形は落とす（${f//$'\n'/⏎}）" 1 "$want" \
      "FROM $a1 AS s"$'\n'"$body"
  done
done
# コメントの行の中の日本語と、タブの区切り、行末の CRLF は、ふつうに読んで通る（実物の Dockerfile のコメントと同じ）
df_case "コメントの中の日本語・タブの区切り・CRLF の行末は通る" 0 "" \
  $'# 説明：FOO=bar のような例（syntax の語を含む説明）\r\n'"FROM"$'\t'"$a1"$'\tAS s\r\n# 続き\r\nCOPY\t--from=s /a /a\r'
df_case "コメントの中で「#」の後に全角の空白を挟んだ escape の指示も落とす" 1 "escape の指示は読みません" \
  $'#\xe3\x80\x80escape=`\nFROM '"$a1"
df_case "ASCII 以外のバイトがコメントの外にあれば、空白の位置でなくても落とす" 1 "${df_np}2 の書き方を読めません: コメントの行の外に ASCII 以外の文字" \
  "FROM $a1 AS s"$'\nRUN echo \xe3\x81\x82'
# NUL のバイト（UTF-16 の Dockerfile も）は awk で読む前に落とす
n=$((n + 1))
dir="$T/$n"; mkdir -p "$dir/wf" "$dir/deploy"
printf '%s\n' "$compose_ok" >"$dir/compose.yaml"
printf 'jobs:\n  a:\n    steps:\n      - run: true\n' >"$dir/wf/ci.yml"
printf 'FROM %s\nRUN true\0\nFROM alpine:3\n' "$a1" >"$dir/deploy/Dockerfile"
out="$("$check" "$dir/compose.yaml" "$dir/wf" "$dir" 2>&1)"; rc=$?
judge "NUL のバイトを含む Dockerfile は落とす" 1 "NUL のバイトがあります" "$rc" "$out"
n=$((n + 1))
printf 'FROM %s\n' "$a1" | iconv -f UTF-8 -t UTF-16LE >"$dir/deploy/Dockerfile"
out="$("$check" "$dir/compose.yaml" "$dir/wf" "$dir" 2>&1)"; rc=$?
judge "UTF-16 の Dockerfile は落とす" 1 "NUL のバイトがあります" "$rc" "$out"

# --- 行の続き：BuildKit は行末の \ の前が \ なら続きとみなさない（PR #103 の再々レビュー）---
df_case "行末の「\\\\」は落とす（BuildKit では続きでなく、次の行の FROM が命令になる）" 1 "${df_np}2 の書き方を読めません: 行末の「\\\\」" \
  "FROM $a1 AS s"$'\nRUN echo \\\\\nFROM alpine:3'
df_case "行末の「\\\\\\」（3つ）も落とす" 1 "行末の「\\\\」は読みません" \
  "FROM $a1 AS s"$'\nRUN echo \\\\\\ \nFROM alpine:3'
df_case "行頭だけの「\\」は続きとして読む（固定した FROM は通る）" 0 "" \
  $'FROM \\\n\\\n'"$a1"

# --- ヒアドキュメント（PR #103 の再々レビューの必須2）---
# 中身の FROM … AS <名前> を段の名前として登録すると、後の --from=<名前>・FROM <名前> を確かめずに通す。
# BuildKit では、中身は段ではなく、<名前> は外のイメージとして取ってくる。「<<」を含む命令は落とす
df_heredoc_tails=(
  'COPY --from=alpine /a /a'
  'FROM alpine'
  'RUN --mount=type=bind,from=alpine,target=/x true'
)
for t in "${df_heredoc_tails[@]}"; do
  df_case "RUN のヒアドキュメントの中身の FROM を段の名前にしない（$t）" 1 "RUN のヒアドキュメント（<<）は読みません" \
    "FROM $a1 AS s"$'\nRUN <<EOF\nFROM scratch AS alpine\nEOF\n'"$t"
  df_case "COPY のヒアドキュメントの中身の FROM を段の名前にしない（$t）" 1 "COPY のヒアドキュメント（<<）は読みません" \
    "FROM $a1 AS s"$'\nCOPY <<EOF /x\nFROM scratch AS alpine\nEOF\n'"$t"
done
df_heredoc_forms=(
  $'ADD <<EOF /x\nx\nEOF'
  $'RUN <<-EOF\n\tx\n\tEOF'
  $'RUN 3<<EOF cat /dev/fd/3\nx\nEOF'
  $'RUN cat <<"EOF"\nx\nEOF'
  $'RUN <\\\n<EOF\nx\nEOF'
  $'ONBUILD RUN <<EOF\nx\nEOF'
)
for f in "${df_heredoc_forms[@]}"; do
  df_case "ヒアドキュメントの形は落とす（${f//$'\n'/⏎}）" 1 "のヒアドキュメント（<<）は読みません" \
    "FROM $a1 AS s"$'\n'"$f"
done

# --- ONBUILD（PR #103 の再々レビュー）：土台にした段で動き、COPY --from=… もイメージを取ってくる ---
df_case "ONBUILD COPY --from=… を落とす" 1 "${df_np}2 の書き方を読めません: ONBUILD は読みません" \
  "FROM $a1 AS s"$'\nONBUILD COPY --from=alpine:3 /a /a\nFROM s'
df_case "小文字の onbuild も落とす" 1 "ONBUILD は読みません" \
  "FROM $a1 AS s"$'\nonbuild RUN --mount=type=bind,from=alpine:3,target=/x true\nFROM s'

# --- 引用符と \（PR #103 の再々レビュー）：BuildKit はオプションとイメージの名前の引用符・\ を解く ---
df_quote_forms=(
  'COPY --chown="0 --from=alpine:3" /a /a'
  "COPY --chown='0' /a /a"
  'COPY --chown=0\ --from=alpine:3 /a /a'
  'COPY --from=al\pine:3 /a /a'
  'ADD --chown="0" /a /a'
  'RUN --network="none" true'
  'RUN --mount=type=bind,from=s,target="/x" true'
)
for f in "${df_quote_forms[@]}"; do
  df_case "オプションの引用符・\\ は落とす（$f）" 1 "の引用符を読めません" \
    "FROM $a1 AS s"$'\n'"$f"
done
df_case "オプションの名前の途中の引用符（--fr\"om\"=…）は知らないオプションとして落とす" 1 "COPY のオプション --fr\"om\"=alpine:3 を読めません" \
  "FROM $a1 AS s"$'\nCOPY --fr"om"=alpine:3 /a /a'
df_fromq_forms=(
  'FROM "alpine:3"'
  'FROM alp\ine:3'
  "FROM $a1 AS 'x'"
  'FROM --platform="linux/amd64" alpine:3'
)
for f in "${df_fromq_forms[@]}"; do
  df_case "FROM の引用符・\\ は落とす（$f）" 1 "FROM の引用符・\\ を読めません" \
    "FROM $a1 AS s"$'\n'"$f"
done
n=$((n + 1))
dir="$T/$n"
mkdir -p "$dir/wf"
printf '%s\n' "$compose_ok" >"$dir/compose.yaml"
printf 'jobs:\n  a:\n    steps:\n      - run: true\n' >"$dir/wf/ci.yml"
out="$("$check" "$dir/compose.yaml" "$dir/wf" "$dir" 2>&1)"; rc=$?
judge "Dockerfile がなければ落とす" 1 "Dockerfile がありません" "$rc" "$out"

# --- compose.yaml の読み取り ---
raw "compose.yaml からイメージを1つも読めないと落ちる" 1 "1つも読めません" "services: {}" \
  $'jobs:\n  a:\n    steps:\n      - run: true'
raw "compose.yaml のフロー形式のイメージは読めないので落ちる" 1 "compose.yaml:10 にイメージの指定らしい書き方がありますが" \
  "$(compose_of "$db")"$'\nx-other: {image: alpine:3}' \
  $'jobs:\n  a:\n    steps:\n      - run: true'

# --- リポジトリの実物 ---
n=$((n + 1))
out="$("$check" 2>&1)"; rc=$?
judge "リポジトリの compose.yaml とワークフローが一致している" 0 "" "$rc" "$out"

# 実物のワークフローを読めていること（読めずに素通りしていないこと）：ダイジェストを書き換えた写しは落ちる
real_case() { # <名前> <書き換えるワークフロー> <元の参照の名前（@ の前）>
  n=$((n + 1))
  rm -rf "$T/real"; mkdir -p "$T/real/wf" "$T/real/deploy"
  cp "$here/../deploy/compose.yaml" "$T/real/compose.yaml"
  cp "$here/../deploy/Dockerfile" "$T/real/deploy/Dockerfile"
  cp "$here/../.github/workflows/"*.yml "$T/real/wf/"
  sed -i -E "s/@sha256:[0-9a-f]{64}/@$d2/" "$T/real/wf/$2"
  out="$("$check" "$T/real/compose.yaml" "$T/real/wf" "$T/real" 2>&1)"; rc=$?
  judge "$1" 1 "$mismatch: $3@$d2" "$rc" "$out"
}
real_case "実物の ci.yml（PostgreSQL）のダイジェストを書き換えると落ちる" ci.yml "postgres:17-trixie"
real_case "実物の secrets.yml（gitleaks）のダイジェストを書き換えると落ちる" secrets.yml "zricethezav/gitleaks:v8.30.1"

# 実物の Dockerfile を読めていること：FROM ごとにダイジェストを外した写しは、その行で落ちる（#95）
mapfile -t real_from < <(grep -n '^FROM ' "$here/../deploy/Dockerfile" | cut -d: -f1)
if [[ ${#real_from[@]} -eq 0 ]]; then
  n=$((n + 1))
  judge "実物の Dockerfile に FROM がある" 1 "FROM がない" 9 ""
fi
for ln in "${real_from[@]}"; do
  n=$((n + 1))
  rm -rf "$T/real"; mkdir -p "$T/real/wf" "$T/real/deploy"
  cp "$here/../deploy/compose.yaml" "$T/real/compose.yaml"
  cp "$here/../.github/workflows/"*.yml "$T/real/wf/"
  sed -E "${ln}s/@sha256:[0-9a-f]{64}//" "$here/../deploy/Dockerfile" >"$T/real/deploy/Dockerfile"
  out="$("$check" "$T/real/compose.yaml" "$T/real/wf" "$T/real" 2>&1)"; rc=$?
  judge "実物の Dockerfile の ${ln} 行目の FROM のダイジェストを外すと落ちる" 1 "deploy/Dockerfile:${ln} のイメージが$not_pinned" "$rc" "$out"
done

echo "${n} 件中 $((n - fails)) 件が通過"
[[ "$fails" -eq 0 ]]
