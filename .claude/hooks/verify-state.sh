# shellcheck shell=bash
# scripts/verify.sh と .claude/hooks/require-verify.sh が共有する、作業コピーの状態と、verify の記録の置き場（#685）。
# 通った記録は、作業コピーの git のフォルダに置く（一時フォルダは、Bash の道具とフックで違いうるため）。失敗の数えなど、
# フックだけが読み書きする記録は、今までどおり一時フォルダに置く。
# verify が通ったら、流し始めの状態を記録する。担当の終わりのフック（require-verify.sh）は、今の状態が記録と同じなら
# 流し直さない。クラウドのセッションでは、終わりのフックで verify を流せない（10分で打ち切られる）ので、この記録だけを確かめる。
# 古い bash（macOS の 3.2）でも読める書き方にする（.claude/hooks/test-old-bash.sh が構文を確かめる）。

# フックの記録（失敗の数え・ロックなど）の置き場の頭（作業コピーの根の絶対パスごと）。$1：作業コピーの根
verify_record_prefix() {
  printf '%s/zero-verify-%s' "${TMPDIR:-/tmp}" "$(printf '%s' "$1" | shasum | cut -c1-16)"
}

# verify が通った記録のファイル（作業コピーごとの git のフォルダの中）。$1：作業コピーの根
verify_passed_file() {
  local gd
  gd="$(git -C "$1" rev-parse --absolute-git-dir 2>/dev/null)" && [[ -n "$gd" ]] || return 1
  printf '%s/zero-verify.passed' "$gd"
}

# 今いる作業コピーの状態：追跡しているファイルと、追跡していない（無視しない）ファイルの中身から作る木のハッシュ。
# コミットの有無には左右されない（verify を通してからコミットしても、中身が同じなら同じ値。#685 のレビュー）。
# 一時の索引に HEAD を読み、git add -A で今のファイルを載せて git write-tree で作る（本物の索引は変えない）
verify_worktree_state() {
  local idx tree
  idx="$(mktemp "${TMPDIR:-/tmp}/zero-verify-index.XXXXXX")" || return 1
  rm -f "$idx"
  tree="$({ GIT_INDEX_FILE="$idx" git read-tree HEAD 2>/dev/null || true
    GIT_INDEX_FILE="$idx" git add -A >/dev/null 2>&1 && GIT_INDEX_FILE="$idx" git write-tree 2>/dev/null; })"
  rm -f "$idx" "$idx.lock"
  [[ "$tree" =~ ^[0-9a-f]{40,64}$ ]] || return 1
  printf '%s\n' "$tree"
}

# verify が通った状態を記録し、前の失敗の数え・記録を消す。$1：作業コピーの根、$2：状態
verify_record_pass() {
  local prefix passed
  [[ -n "$1" && -n "$2" ]] || return 0
  prefix="$(verify_record_prefix "$1")"
  rm -f "${prefix}.count" "${prefix}.failed" "${prefix}.failed.log" "${prefix}.released" "${prefix}.noslot" "${prefix}.noslot.log"
  passed="$(verify_passed_file "$1")" || return 0
  echo "$2" >"$passed"
}
