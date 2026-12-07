#!/usr/bin/env bash
# SubagentStop（担当の定義の Stop フック）：変更があるのに scripts/verify.sh が通らない状態では、作業を終えさせない。
# 同じ作業コピーで3回続けて失敗したら、無限に続かないよう終了を認める（その場合、担当は最終報告に失敗と書く決まり）。
# 作業コピーを変えずに終えようとし直した場合も1回と数える（#406。前は同じ状態の結果を返すだけで数が進まず、終われなかった）。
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
# 今の時刻（ナノ秒。%N のない date では秒から作る）
now() { local t; t="$(date +%s%N)"; [[ "$t" =~ ^[0-9]+$ ]] || t="$(( $(date +%s) * 1000000000 ))"; echo "$t"; }
# 呼ばれた時刻（ロックを待つ前）。並行に呼ばれた2つ目かどうかを、失敗・終了の記録がこの時刻より後に書かれたかで見分ける
started="$(now)"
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
# 並行に呼ばれた先の方が、この呼び出しを待たせている間に3回目として終了を認めたなら、こちらも認める
read -r released_state released_at < <(cat "${prefix}.released" 2>/dev/null) || true
if [[ -n "$state" && "${released_state:-}" == "$state" && "${released_at:-}" =~ ^[0-9]+$ ]] \
    && (( released_at >= started )); then
  exit 0
fi

# 失敗を1回数え、3回目なら終了を認め、そうでなければ止める
count_failure() {
  failures=$((failures + 1))
  rm -f "${prefix}.released"
  if (( failures >= 3 )); then
    rm -f "$counter" "${prefix}.failed" "${prefix}.failed.log"
    echo "$state $(now)" >"${prefix}.released"
    exit 0
  fi
  echo "$failures" >"$counter"
  echo "$state $(now)" >"${prefix}.failed"
  {
    echo "scripts/verify.sh が通っていません（${failures}回目${1:-}）。直してから終えてください。直せない場合は、3回目で終了が認められるので、最終報告に「失敗」と原因を書いてください。"
    echo "---- verify の出力（末尾） ----"
    cat "${prefix}.failed.log" 2>/dev/null
  } >&2
  exit 2
}

read -r failed_state failed_at < <(cat "${prefix}.failed" 2>/dev/null) || true
if [[ -n "$state" && "${failed_state:-}" == "$state" && "${failed_at:-}" =~ ^[0-9]+$ ]]; then
  # 並行に呼ばれた2つ目（待っている間に先の方が落ちた）：同じ結果を返し、失敗の数は進めない
  if (( failed_at >= started )); then
    {
      echo "scripts/verify.sh が通っていません（${failures}回目。同じ状態の確かめの結果）。直してから終えてください。"
      echo "---- verify の出力（末尾） ----"
      cat "${prefix}.failed.log" 2>/dev/null
    } >&2
    exit 2
  fi
  # 前に落ちた状態のまま終えようとし直した：2分以内なら流し直さず同じ結果とし、失敗を1回数える（#406）
  if (( $(now) - failed_at < 120000000000 )); then
    count_failure "。作業コピーが前に落ちたときと同じなので、流し直さずに同じ結果としました"
  fi
fi

log="$(mktemp)"
# ロックの記述子8は verify に渡さない（dotnet build が裏に残す MSBuild のノードなどが引き継ぐと、そのプロセスが
# 終わるまでロックが外れず、次の確かめが待たされるため。scripts/pm-cycle.sh の 9>&- と同じ理由）
if scripts/verify.sh 8>&- >"$log" 2>&1; then
  rm -f "$counter" "$log" "${prefix}.failed" "${prefix}.failed.log" "${prefix}.released"
  echo "$state" >"${prefix}.passed"
  exit 0
fi
tail -n 60 "$log" >"${prefix}.failed.log"
rm -f "$log"
count_failure
