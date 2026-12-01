#!/usr/bin/env bash
# scripts/check-image-pins.sh の試験（#17）。一時フォルダに compose.yaml とワークフローを作り、
# 通るべき場合と落ちるべき場合を確かめる。最後にリポジトリの実物も確かめる。CI（.github/workflows/ci.yml）でも動く。
# 使い方: scripts/test-check-image-pins.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
check="$here/check-image-pins.sh"

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT

d1="sha256:$(printf 'a%.0s' {1..64})"
d2="sha256:$(printf 'b%.0s' {1..64})"
fails=0
n=0

# case <名前> <期待する終了コード> <compose の image 行> <ワークフローの image 行...>
case_() {
  local name="$1" want="$2" compose_img="$3"; shift 3
  n=$((n + 1))
  local dir="$T/$n"
  mkdir -p "$dir/wf"
  printf 'services:\n  db:\n    image: %s\n  app:\n    build:\n      context: ..\n' "$compose_img" >"$dir/compose.yaml"
  : >"$dir/wf/ci.yml"
  local img
  for img in "$@"; do
    printf 'jobs:\n  a:\n    services:\n      postgres:\n        image: %s\n' "$img" >>"$dir/wf/ci.yml"
  done
  local out rc
  out="$("$check" "$dir/compose.yaml" "$dir/wf" 2>&1)"; rc=$?
  if [[ "$rc" == "$want" ]]; then
    echo "ok   - $name"
  else
    echo "FAIL - $name（終了コード $rc、期待 $want）"
    printf '%s\n' "$out" | sed 's/^/       /'
    fails=$((fails + 1))
  fi
}

case_ "同じ参照なら通る" 0 "postgres:17-trixie@$d1" "postgres:17-trixie@$d1"
case_ "引用符とコメントがあっても同じ参照なら通る" 0 "\"postgres:17-trixie@$d1\" # 開発用" "'postgres:17-trixie@$d1'"
case_ "CIの中で作るイメージ（\${{ }} を含む）は対象外" 0 "postgres:17-trixie@$d1" 'zero:ci-${{ github.run_id }}'
case_ "PostgreSQL 17 の修正版のタグも通る" 0 "postgres:17.7-trixie@$d1" "postgres:17.7-trixie@$d1"
case_ "ワークフローのダイジェストが compose.yaml と違うと落ちる" 1 "postgres:17-trixie@$d2" "postgres:17-trixie@$d1"
case_ "ワークフローのタグが compose.yaml と違うと落ちる" 1 "postgres:17-trixie@$d1" "postgres:17-bookworm@$d1"
case_ "ワークフローのイメージがダイジェストで固定されていないと落ちる" 1 "postgres:17-trixie@$d1" "postgres:17-trixie"
case_ "compose.yaml にないイメージをワークフローで使うと落ちる" 1 "postgres:17-trixie@$d1" "redis:8@$d1"
case_ "compose.yaml のイメージがダイジェストで固定されていないと落ちる" 1 "postgres:17-trixie"
case_ "PostgreSQL 18 は落ちる" 1 "postgres:18-trixie@$d1" "postgres:18-trixie@$d1"
case_ "PostgreSQL 170 のような別の版は落ちる" 1 "postgres:170@$d1"
case_ "タグのない PostgreSQL は落ちる" 1 "postgres@$d1"
case_ "レジストリ付きの PostgreSQL 18 も落ちる" 1 "registry.example.invalid:5000/library/postgres:18@$d1"

n=$((n + 1))
if out="$("$check" 2>&1)"; then
  echo "ok   - リポジトリの compose.yaml とワークフローが一致している"
else
  echo "FAIL - リポジトリの compose.yaml とワークフローが一致している"
  printf '%s\n' "$out" | sed 's/^/       /'
  fails=$((fails + 1))
fi

# 実物のワークフローを読めていること（読めずに素通りしていないこと）：ダイジェストを書き換えた写しは落ちる
n=$((n + 1))
mkdir -p "$T/real/wf"
cp "$here/../deploy/compose.yaml" "$T/real/compose.yaml"
cp "$here/../.github/workflows/"*.yml "$T/real/wf/"
sed -i -E "s/@sha256:[0-9a-f]{64}/@$d2/" "$T/real/wf/ci.yml"
if "$check" "$T/real/compose.yaml" "$T/real/wf" >/dev/null 2>&1; then
  echo "FAIL - 実物の ci.yml のダイジェストを書き換えると落ちる"
  fails=$((fails + 1))
else
  echo "ok   - 実物の ci.yml のダイジェストを書き換えると落ちる"
fi

echo "${n} 件中 $((n - fails)) 件が通過"
[[ "$fails" -eq 0 ]]
