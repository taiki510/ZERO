#!/usr/bin/env bash
# PreToolUse（Bash。全セッション・全担当にかかる）：PRの取り込みと main への直接プッシュを、機械で確かめてから通す。
#   - gh pr merge <番号>：check-merge-ready.sh が「取り込んでよい」と判定しなければ止める
#   - main へのプッシュ：まだ送っていない main のコミットに、docs/status/ と docs/process/lessons.md 以外の
#     ファイルが含まれていれば止める（それ以外はPRを通す決まり。.claude/skills/pm-cycle/SKILL.md の手順7）
# GitHub の無料の非公開リポジトリでは main を保護できないため、その代わりにエージェントの側で止める。
# うっかりの取り込みを防ぐためのもので、わざと回り道をする操作（gh api での取り込みなど）までは見ない。
set -uo pipefail

input="$(cat)"
# 該当しないコマンドはすぐ通す（ほとんどの Bash の呼び出しはここで終わる）
case "$input" in
  *"gh pr merge"*|*"git push"*) ;;
  *) exit 0 ;;
esac
# jq がない環境（オーナーの Windows 端末など）では確かめずに通す。仮想マシンには必ずある（他のフックも使う）
command -v jq >/dev/null 2>&1 || exit 0

block() { printf '%s\n' "$@" >&2; exit 2; }

cmd="$(jq -r '.tool_input.command // empty' <<<"$input")"
cwd="$(jq -r '.cwd // empty' <<<"$input")"
[[ -n "$cwd" ]] && cd "$cwd" 2>/dev/null
here="$(cd "$(dirname "$0")" && pwd)"

re_merge='gh[[:space:]]+pr[[:space:]]+merge([^;&|]*)'
re_push='git[[:space:]]+push([^;&|]*)'

if [[ "$cmd" =~ $re_merge ]]; then
  args="${BASH_REMATCH[1]}"
  if [[ "$args" =~ (^|[[:space:]])#?([0-9]+)([[:space:]]|$) ]]; then
    pr="${BASH_REMATCH[2]}"
  else
    block "gh pr merge には PR番号を明示してください（取り込む前に、完了の定義を機械で確かめるため）。"
  fi
  out="$("$here/check-merge-ready.sh" "$pr" 2>&1)"
  rc=$?
  if (( rc != 0 )); then
    block "PR #$pr はまだ取り込めません（.claude/hooks/check-merge-ready.sh の判定）。" "$out" \
      "足りないものをそろえてから取り込んでください。確かめられない（GitHubに問い合わせられない）ときは取り込まず、サイクルの記録に書いて次の周に回してください。"
  fi
fi

if [[ "$cmd" =~ $re_push ]]; then
  args="${BASH_REMATCH[1]}"
  branch="$(git rev-parse --abbrev-ref HEAD 2>/dev/null || true)"
  ranges=()
  [[ "$branch" == main ]] && ranges+=(origin/main..main)
  [[ "$args" =~ (^|[[:space:]:])main([[:space:]]|$) ]] && ranges+=(origin/main..main origin/main..HEAD)
  if (( ${#ranges[@]} > 0 )); then
    files="$(git log --format= --name-only "${ranges[@]}" 2>/dev/null)" \
      || block "main に送ろうとしているコミットを確かめられません（${ranges[*]}）。"
    bad="$(grep -vE '^(docs/status/|docs/process/lessons\.md$)' <<<"$files" | grep -v '^$' | sort -u)"
    if [[ -n "$bad" ]]; then
      block "main に直接プッシュできるのは docs/status/ と docs/process/lessons.md の更新だけです。次のファイルの変更はPRを通してください。" "$bad"
    fi
  fi
fi
exit 0
