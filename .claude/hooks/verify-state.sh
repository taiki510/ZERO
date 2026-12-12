# shellcheck shell=bash
# scripts/verify.sh と .claude/hooks/require-verify.sh が共有する、作業コピーの状態と、verify の記録の置き場（#685）。
# verify が通ったら、流し始めの状態を記録する。担当の終わりのフック（require-verify.sh）は、今の状態が記録と同じなら
# 流し直さない。クラウドのセッションでは、終わりのフックで verify を流せない（10分で打ち切られる）ので、この記録だけを確かめる。
# 古い bash（macOS の 3.2）でも読める書き方にする（.claude/hooks/test-old-bash.sh が構文を確かめる）。

# 記録の置き場の頭（作業コピーの根の絶対パスごと）。$1：作業コピーの根（git rev-parse --show-toplevel の値）
verify_record_prefix() {
  printf '%s/zero-verify-%s' "${TMPDIR:-/tmp}" "$(printf '%s' "$1" | shasum | cut -c1-16)"
}

# 今いる作業コピーの状態（HEAD、変更、追跡していないファイルの中身から作る40桁）
verify_worktree_state() {
  { git rev-parse HEAD; git status --porcelain; git diff HEAD --no-ext-diff --no-textconv
    git ls-files -o --exclude-standard -z | xargs -0 -r shasum; } 2>/dev/null | shasum | cut -c1-40
}

# verify が通った状態を記録し、前の失敗の数え・記録を消す。$1：作業コピーの根、$2：状態
verify_record_pass() {
  local prefix
  [[ -n "$1" && -n "$2" ]] || return 0
  prefix="$(verify_record_prefix "$1")"
  rm -f "${prefix}.count" "${prefix}.failed" "${prefix}.failed.log" "${prefix}.released" "${prefix}.noslot" "${prefix}.noslot.log"
  echo "$2" >"${prefix}.passed"
}
