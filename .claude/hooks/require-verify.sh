#!/usr/bin/env bash
# SubagentStop（担当の定義の Stop フック）：変更があるのに scripts/verify.sh が通らない状態では、作業を終えさせない。
# 同じ作業コピーで3回続けて失敗したら、無限に続かないよう終了を認める（その場合、担当は最終報告に失敗と書く決まり）。
# 別プロセスの担当では、役割の定義と .claude/settings.json の両方からこのフックが呼ばれうる（ADR-0025）。Claude Code は
# 同じ出来事のフックを並行に動かすので、作業コピーごとのロックで1つずつにし、同じ状態の確かめを2回しない。
set -uo pipefail

input="$(cat)"
# PMが区切りを頼んだ担当（scripts/agents.sh wrapup）は引き止めない（#319。agent-role.sh と同じ確かめ。役割の定義の
# Stop フックから呼ばれた場合のため）
if [[ "${ZERO_AGENT_ID:-}" =~ ^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$ \
    && -f "$HOME/.local/state/zero/agents/$ZERO_AGENT_ID/wrapup" ]]; then
  exit 0
fi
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
prefix="${TMPDIR:-/tmp}/zero-verify-${key}"
counter="${prefix}.count"
# 後から来た方は、先の方の verify が終わるのを待ってから状態を見る
if command -v flock >/dev/null 2>&1; then
  exec 8>"${prefix}.lock"
  flock 8
fi
failures="$(cat "$counter" 2>/dev/null || echo 0)"

# 作業コピーの今の状態（HEAD、変更、追跡していないファイルの中身）
state="$({ git rev-parse HEAD; git status --porcelain; git diff HEAD --no-ext-diff --no-textconv
  git ls-files -o --exclude-standard -z | xargs -0 -r shasum; } 2>/dev/null | shasum | cut -c1-40)"
# 前に verify が通った状態と同じなら、流し直さない
if [[ -n "$state" && "$(cat "${prefix}.passed" 2>/dev/null)" == "$state" ]]; then
  exit 0
fi
# 同じ状態で、直前（2分以内）に落ちたばかりなら、流し直さず同じ結果を返す（並行に呼ばれた2つ目。失敗の数も進めない）
read -r failed_state failed_at < <(cat "${prefix}.failed" 2>/dev/null) || true
if [[ -n "$state" && "${failed_state:-}" == "$state" && "${failed_at:-0}" =~ ^[0-9]+$ ]] \
    && (( $(date +%s) - failed_at < 120 )); then
  {
    echo "scripts/verify.sh が通っていません（${failures}回目。同じ状態の確かめの結果）。直してから終えてください。"
    echo "---- verify の出力（末尾） ----"
    cat "${prefix}.failed.log" 2>/dev/null
  } >&2
  exit 2
fi

log="$(mktemp)"
# ロックの記述子8は verify に渡さない（dotnet build が裏に残す MSBuild のノードなどが引き継ぐと、そのプロセスが
# 終わるまでロックが外れず、次の確かめが待たされるため。scripts/pm-cycle.sh の 9>&- と同じ理由）
if scripts/verify.sh 8>&- >"$log" 2>&1; then
  rm -f "$counter" "$log" "${prefix}.failed" "${prefix}.failed.log"
  echo "$state" >"${prefix}.passed"
  exit 0
fi

failures=$((failures + 1))
if (( failures >= 3 )); then
  rm -f "$counter" "$log" "${prefix}.failed" "${prefix}.failed.log"
  exit 0
fi
echo "$failures" >"$counter"
echo "$state $(date +%s)" >"${prefix}.failed"
tail -n 60 "$log" >"${prefix}.failed.log"

{
  echo "scripts/verify.sh が通っていません（${failures}回目）。直してから終えてください。直せない場合は、3回目で終了が認められるので、最終報告に「失敗」と原因を書いてください。"
  echo "---- verify の出力（末尾） ----"
  cat "${prefix}.failed.log"
} >&2
rm -f "$log"
exit 2
