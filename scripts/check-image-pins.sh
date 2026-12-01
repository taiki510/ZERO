#!/usr/bin/env bash
# コンテナイメージの固定を確かめる（#17）。
# Dependabot は deploy/compose.yaml のイメージを更新するが、ワークフロー（.github/workflows/*.yml）の
# services 欄などのイメージは見ない。そこで、ワークフローで使うイメージは compose.yaml と同じ参照
# （タグとダイジェスト）にそろえることにし、ここで食い違いを止める。Dependabot が compose.yaml だけを
# 更新したPRはこの検査で落ちるので、同じPRでワークフロー側もそろえる。
#
# 確かめること：
#   1. compose.yaml のイメージは、すべてダイジェスト（@sha256:）で固定されている
#   2. ワークフローのイメージ（${{ }} を含む、CIの中で作るイメージは除く）は、すべてダイジェストで固定され、
#      compose.yaml に同じ参照がある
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

[[ -f "$compose" ]] || { echo "compose のファイルがありません: $compose" >&2; exit 1; }
[[ -d "$workflows" ]] || { echo "ワークフローのフォルダがありません: $workflows" >&2; exit 1; }

# `image: <参照>` の行から参照だけを取り出す（引用符と行末のコメントは外す）
images_in() {
  sed -nE 's/^[[:space:]]*(-[[:space:]]+)?image:[[:space:]]*["'\'']?([^"'\''[:space:]#]+)["'\'']?.*$/\2/p' "$@"
}
digest_re='@sha256:[0-9a-f]{64}$'

errors=()

compose_images="$(images_in "$compose")"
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

shopt -s nullglob
wf_files=("$workflows"/*.yml "$workflows"/*.yaml)
if [[ ${#wf_files[@]} -gt 0 ]]; then
  while IFS=$'\t' read -r file ref; do
    [[ -z "$ref" || "$ref" == *'${{'* ]] && continue
    where="${file#"$root"/}"
    if [[ ! "$ref" =~ $digest_re ]]; then
      errors+=("${where} のイメージがダイジェストで固定されていません: $ref")
    elif ! grep -qxF -- "$ref" <<<"$compose_images"; then
      errors+=("${where} のイメージが compose.yaml と一致しません（Dependabot の更新が漏れます）: $ref")
    fi
  done < <(for f in "${wf_files[@]}"; do images_in "$f" | sed "s|^|${f}\t|"; done)
fi

if [[ ${#errors[@]} -gt 0 ]]; then
  echo "コンテナイメージの固定に問題があります:"
  printf '  - %s\n' "${errors[@]}"
  echo "ワークフローのイメージは deploy/compose.yaml と同じ参照（タグとダイジェスト）にそろえてください。"
  exit 1
fi
echo "コンテナイメージの固定: 問題はありません。"
