#!/usr/bin/env bash
# Claude Code 自身が起動する Git も作業 VM で実行する。
# 中継は環境変数を決まったものしか渡さないので、索引とリポジトリの場所の指定はコマンドに書いて渡す。落とすと、
# 一時の索引への git add が本物の索引に入る（#1534）
set -euo pipefail
command='exec env'
for name in GIT_INDEX_FILE GIT_DIR GIT_WORK_TREE GIT_COMMON_DIR GIT_OBJECT_DIRECTORY GIT_ALTERNATE_OBJECT_DIRECTORIES; do
  if [[ -n "${!name+x}" ]]; then printf -v command '%s %s=%q' "$command" "$name" "${!name}"; fi
done
command+=' git'
for arg; do printf -v command '%s %q' "$command" "$arg"; done
exec /usr/local/libexec/zero/claude-shell.sh "$command"
