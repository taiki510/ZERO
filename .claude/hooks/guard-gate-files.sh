#!/usr/bin/env bash
# PreToolUse（Edit / Write / NotebookEdit）：開発担当・テスト担当が関門のファイルを編集するのを止める。
# 関門のファイルの一覧は scripts/protected-paths.regex（CIの gate-guard と共通）。
set -uo pipefail

input="$(cat)"
file="$(jq -r '.tool_input.file_path // .tool_input.notebook_path // empty' <<<"$input")"
[[ -z "$file" ]] && exit 0

cwd="$(jq -r '.cwd // empty' <<<"$input")"
dir="$(dirname "$file")"
while [[ ! -d "$dir" && "$dir" != "/" ]]; do dir="$(dirname "$dir")"; done
root="$(git -C "$dir" rev-parse --show-toplevel 2>/dev/null || git -C "${cwd:-.}" rev-parse --show-toplevel 2>/dev/null || true)"
[[ -z "$root" ]] && exit 0

rel="${file#"$root"/}"
regex_file="$root/scripts/protected-paths.regex"
[[ -f "$regex_file" ]] || exit 0
regex="$(tr -d '\n' < "$regex_file")"

if [[ "$rel" =~ $regex ]]; then
  echo "このファイル（$rel）は関門の一部なので、この役割では編集できません。必要だと考えた理由を最終報告に書き、PMに基盤担当への依頼を求めてください。" >&2
  exit 2
fi
exit 0
