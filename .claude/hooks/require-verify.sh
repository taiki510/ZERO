#!/usr/bin/env bash
# SubagentStop（担当の定義の Stop フック）：変更があるのに scripts/verify.sh が通らない状態では、作業を終えさせない。
# 同じ作業コピーで3回続けて失敗したら、無限に続かないよう終了を認める（その場合、担当は最終報告に失敗と書く決まり）。
set -uo pipefail

input="$(cat)"
cwd="$(jq -r '.cwd // empty' <<<"$input")"
cd "${cwd:-.}" 2>/dev/null || exit 0
root="$(git rev-parse --show-toplevel 2>/dev/null)" || exit 0
cd "$root" || exit 0

# 変更がなければ確認しない（未コミットの変更がなく、main より先のコミットもない）
if [[ -z "$(git status --porcelain)" ]]; then
  ahead="$(git rev-list --count origin/main..HEAD 2>/dev/null || git rev-list --count main..HEAD 2>/dev/null || echo 1)"
  [[ "$ahead" == "0" ]] && exit 0
fi

key="$(printf '%s' "$root" | shasum | cut -c1-16)"
counter="${TMPDIR:-/tmp}/zero-verify-${key}.count"
failures="$(cat "$counter" 2>/dev/null || echo 0)"

log="$(mktemp)"
if scripts/verify.sh >"$log" 2>&1; then
  rm -f "$counter" "$log"
  exit 0
fi

failures=$((failures + 1))
if (( failures >= 3 )); then
  rm -f "$counter" "$log"
  exit 0
fi
echo "$failures" >"$counter"

{
  echo "scripts/verify.sh が通っていません（${failures}回目）。直してから終えてください。直せない場合は、3回目で終了が認められるので、最終報告に「失敗」と原因を書いてください。"
  echo "---- verify の出力（末尾） ----"
  tail -n 60 "$log"
} >&2
rm -f "$log"
exit 2
