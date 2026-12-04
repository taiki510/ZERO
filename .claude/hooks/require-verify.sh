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

# 作業コピーの今の状態（HEAD、変更、追跡していないファイルの中身）。前に verify が通った状態と同じなら、もう一度は流さない
# （別プロセスの担当では、役割の定義と .claude/settings.json の両方からこのフックが呼ばれうるため。ADR-0025）
passed="${TMPDIR:-/tmp}/zero-verify-${key}.passed"
state="$({ git rev-parse HEAD; git status --porcelain; git diff HEAD --no-ext-diff --no-textconv
  git ls-files -o --exclude-standard -z | xargs -0 -r shasum; } 2>/dev/null | shasum | cut -c1-40)"
if [[ -n "$state" && "$(cat "$passed" 2>/dev/null)" == "$state" ]]; then
  exit 0
fi

log="$(mktemp)"
if scripts/verify.sh >"$log" 2>&1; then
  rm -f "$counter" "$log"
  echo "$state" >"$passed"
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
