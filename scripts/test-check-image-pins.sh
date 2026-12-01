#!/usr/bin/env bash
# scripts/check-image-pins.sh の試験（#17、#35）。一時フォルダに compose.yaml とワークフローを作り、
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

# raw <名前> <期待する終了コード> <出力に含まれるべき文字列> <compose.yaml の中身> <ci.yml の中身>
raw() {
  local name="$1" want="$2" pattern="$3"
  n=$((n + 1))
  local dir="$T/$n"
  mkdir -p "$dir/wf"
  printf '%s\n' "$4" >"$dir/compose.yaml"
  printf '%s\n' "$5" >"$dir/wf/ci.yml"
  local out rc
  out="$("$check" "$dir/compose.yaml" "$dir/wf" 2>&1)"; rc=$?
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
raw "run: | の中の docker pull でダイジェストがないと落ちる（次の行の固定した参照で隠れない）" 1 "docker のコマンドのイメージが$not_pinned: docker pull alpine:3" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          docker pull alpine:3\n          docker run --rm '"$gl"$' version'
raw "run: | の中の行末 \\ でつないだ docker run は1つのコマンドとして読む" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          docker run --rm \\\n            -w /repo \\\n            '"$gl"$' version\n          echo done'
raw "docker container run / docker image pull / docker create も読む" 1 "docker image pull alpine:3" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: |\n          docker container run --rm alpine:3 true\n          docker image pull alpine:3\n          docker create alpine:3'
raw "docker run で CIの中で作るイメージは通る" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker run --rm "zero:ci-${{ github.run_id }}" --version'
raw "docker build・docker image rm・docker compose run は対象外" 0 "" "$compose_ok" \
  $'jobs:\n  a:\n    steps:\n      - run: docker build -t "zero:ci-${{ github.run_id }}" .\n      - run: docker image rm -f "zero:ci-${{ github.run_id }}" || true\n      - run: docker compose -f deploy/compose.yaml run --rm gitleaks'
raw "コメントの中の固定した参照も compose.yaml との一致を確かめる" 1 "$mismatch: redis:8@$d1" "$compose_ok" \
  $'# 例: redis:8@'"$d1"$'\njobs:\n  a:\n    steps:\n      - run: true'

# --- compose.yaml の読み取り ---
raw "compose.yaml からイメージを1つも読めないと落ちる" 1 "1つも読めません" "services: {}" \
  $'jobs:\n  a:\n    steps:\n      - run: true'

# --- リポジトリの実物 ---
n=$((n + 1))
out="$("$check" 2>&1)"; rc=$?
judge "リポジトリの compose.yaml とワークフローが一致している" 0 "" "$rc" "$out"

# 実物のワークフローを読めていること（読めずに素通りしていないこと）：ダイジェストを書き換えた写しは落ちる
real_case() { # <名前> <書き換えるワークフロー> <元の参照の名前（@ の前）>
  n=$((n + 1))
  rm -rf "$T/real"; mkdir -p "$T/real/wf"
  cp "$here/../deploy/compose.yaml" "$T/real/compose.yaml"
  cp "$here/../.github/workflows/"*.yml "$T/real/wf/"
  sed -i -E "s/@sha256:[0-9a-f]{64}/@$d2/" "$T/real/wf/$2"
  out="$("$check" "$T/real/compose.yaml" "$T/real/wf" 2>&1)"; rc=$?
  judge "$1" 1 "$mismatch: $3@$d2" "$rc" "$out"
}
real_case "実物の ci.yml（PostgreSQL）のダイジェストを書き換えると落ちる" ci.yml "postgres:17-trixie"
real_case "実物の secrets.yml（gitleaks）のダイジェストを書き換えると落ちる" secrets.yml "zricethezav/gitleaks:v8.30.1"

echo "${n} 件中 $((n - fails)) 件が通過"
[[ "$fails" -eq 0 ]]
