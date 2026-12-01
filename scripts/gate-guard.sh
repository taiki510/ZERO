#!/usr/bin/env bash
# 関門を弱めうる変更を検知する。検知したら、gate-change-approved ラベルがない限り失敗させる。
# ラベルは、PMが独立レビュー（コードレビューと、必要ならセキュリティ）の承認を確認してから付ける。
# 使い方: scripts/gate-guard.sh <比較元のコミット> <ラベルの有無 true|false>
set -euo pipefail

base="${1:?比較元のコミットを指定してください}"
approved="${2:-false}"

# 関門そのもの、または関門の強さを決めるファイル（一覧はフックと共通）
protected_regex="$(tr -d '\n' < "$(dirname "$0")/protected-paths.regex")"

findings=()

while IFS=$'\t' read -r status path rest; do
  target="${rest:-$path}"
  if [[ "$path" =~ $protected_regex || "$target" =~ $protected_regex ]]; then
    findings+=("関門のファイルを変更: ${status} ${target}")
  fi
  if [[ "$status" == D* && "$path" =~ (^tests/|\.test\.tsx?$) ]]; then
    findings+=("テストファイルを削除: ${path}")
  fi
done < <(git diff --name-status "$base"...HEAD)

# 追加された行に、テストを飛ばす・警告を抑える記述がないか。
# 例外は1つだけ：EF Core が移行のたびに自動生成する src/Modules/<モジュール>/Migrations/ の
# *.Designer.cs と *ModelSnapshot.cs にある「#pragma warning disable 612, 618」の行（#19）。
# 612・618 は「古い（Obsolete）APIを使っている」警告で、生成コードがEF自身の古いAPIを呼ぶために入る。
# 行全体がこの文と完全に一致するときだけ外す。番号が違う・増えている・後ろに何かある行や、
# ほかの場所のファイルは、これまでどおり検知する。試験は scripts/test-gate-guard.sh。
ef_generated_regex='^src/Modules/[^/]+/Migrations/[^/]+(\.Designer|ModelSnapshot)\.cs$'
added=$(git -c core.quotePath=true diff --no-ext-diff --no-color --no-textconv --src-prefix=a/ --dst-prefix=b/ -U0 "$base"...HEAD -- . \
  | EF_RE="$ef_generated_regex" awk '
      /^diff --git / { inhdr = 1; file = ""; next }
      inhdr && /^\+\+\+ / { file = substr($0, 5); sub(/^b\//, "", file); next }
      /^@@/ { inhdr = 0; next }
      inhdr { next }
      /^\+/ {
        line = substr($0, 2); sub(/\r$/, "", line)
        if (file ~ ENVIRON["EF_RE"] && line ~ /^[ \t]*#pragma warning disable 612, 618[ \t]*$/) next
        print line
      }')
if grep -qE '\[Fact\(Skip|\[Theory\(Skip|Skip *= *"' <<<"$added"; then findings+=("C#のテストをスキップする記述を追加"); fi
if grep -qE '\b(it|test|describe)\.(skip|todo)\(|\bx(it|describe)\(' <<<"$added"; then findings+=("画面のテストをスキップする記述を追加"); fi
if grep -qE '#pragma warning disable|SuppressMessage|NoWarn|oxlint-disable|@ts-(ignore|expect-error)' <<<"$added"; then findings+=("警告・型検査を抑制する記述を追加"); fi

if [[ ${#findings[@]} -eq 0 ]]; then
  echo "関門を弱めうる変更はありません。"
  exit 0
fi

echo "関門を弱めうる変更を検知しました:"
printf '  - %s\n' "${findings[@]}"

if [[ "$approved" == "true" ]]; then
  echo "gate-change-approved ラベルがあるため通過させます（独立レビュー済みの前提）。"
  exit 0
fi

echo "独立レビューで妥当と確認されたら、PMが gate-change-approved ラベルを付けてください。"
exit 1
