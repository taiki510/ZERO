#!/usr/bin/env bash
# クラウドのセッションの作業コピーを、最新の origin の main にそろえる（#791）。
# クラウドのセッションは、作り置きの古い main（浅い作業コピー）で始まることがある。そのまま担当がブランチを作ると、
# main で直っている問題を直し直したり、古い版で verify が落ちたと報告したりする（#788・PR #790）。浅い作業コピーでは、
# 古い main と、後で浅く取った origin/main の履歴がつながらず、`git pull --ff-only` も「分かれた」と言って失敗する。
#
# 使う場所：
#   - 担当のセッションの中継役が、役割の担当を起こす前（.claude/skills/pm-cycle/cloud-worker.md の手順1）
#   - PM の周の始め（.claude/skills/pm-cycle/cloud.md の手順0の4。`git switch main && git pull --ff-only` の代わり）
#
# 振る舞い：
#   1. origin の main を取り直す。
#   2. 書きかけがあれば、何も変えずに止まる（終了コード 3）。書きかけとは：
#      - コミットしていない変更（無視するファイルを除く、追跡していないファイルを含む）
#      - 取り込み・rebase・cherry-pick などの途中
#      - 今のコミット（HEAD）か手元の main に、origin の main にないコミットがある
#      origin の main にあるかは、浅い作業コピーで履歴がつながらずに分からないときは、履歴を深くして確かめ直す
#      （200 ずつ5回、それでも分からなければ全部）。分からないままなら、ないものとして止まる。
#   3. 書きかけがなければ、手元の main を origin の main に合わせて、main に切り替える（今のブランチは消さない。
#      そのブランチのコミットは、2で origin の main にあると確かめてある）。
#   4. 結果を ~/.local/state/zero/cloud/main-sync に残す（scripts/cloud/worker-report.sh が最終報告の見出しに写す）。
#
# git の操作では、作業コピーの git のフックと fsmonitor を動かさない（作業コピーの中身を実行しない。ADR-0011 と同じ考え）。
# クラウドのセッション（CLAUDE_CODE_REMOTE=true）でだけ動く。仮想マシンの ~/ZERO は連続運転（scripts/pm-loop.sh）が扱う。
#
# 使い方：scripts/cloud/sync-main.sh
#   作業コピーは、環境変数 ZERO_SYNC_REPO（試験用）、CLAUDE_PROJECT_DIR、このスクリプトのあるリポジトリの順に決める。
# 終了コード：
#   0  そろえた（もとからそろっていたときも）
#   3  書きかけがあるので、何も変えずに止まった
#   4  そろえられなかった（origin に届かない、main に切り替えられない、など）。作業コピーは変えていないか、
#      切り替えの途中で git が止めたまま
# 試験は scripts/cloud/test-sync-main.sh。
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="${ZERO_SYNC_REPO:-${CLAUDE_PROJECT_DIR:-$(cd "$here/../.." && pwd)}}"
d="$HOME/.local/state/zero/cloud"
rec="$d/main-sync"

if [[ "${CLAUDE_CODE_REMOTE:-}" != true ]]; then
  echo "sync-main: クラウドのセッションではないので、何もしません（仮想マシンの作業コピーは連続運転が扱います）。" >&2
  exit 4
fi

g() { git -C "$repo" -c core.hooksPath=/dev/null -c core.fsmonitor=false "$@"; }
short() { g rev-parse --short=12 "$1" 2>/dev/null; }
before="$(g rev-parse -q --verify HEAD 2>/dev/null || true)"

# 結果を記録し、知らせて終える。record <result> <終了コード> <理由>
record() {
  local result="$1" code="$2" reason="$3" main
  main="$(g rev-parse -q --verify refs/remotes/origin/main 2>/dev/null || true)"
  mkdir -p "$d"
  printf 'result=%s\nbefore=%s\nmain=%s\nat=%s\nreason=%s\n' \
    "$result" "$before" "$main" "$(date -u +%FT%TZ)" "${reason//$'\n'/ }" >"$rec"
  case "$result" in
    synced) echo "作業コピーを origin の main（$(short "$main")）にそろえました（もとは $(short "$before")）。" ;;
    stopped) echo "sync-main: 書きかけがあるので、作業コピーを変えずに止まりました：$reason" >&2 ;;
    *) echo "sync-main: 作業コピーを origin の main にそろえられませんでした：$reason" >&2 ;;
  esac
  exit "$code"
}

g rev-parse --git-dir >/dev/null 2>&1 || record failed 4 "git の作業コピーではありません（$repo）"

# 1. origin の main を取り直す（浅い作業コピーでも、取ったものは refs/remotes/origin/main に入る）
timeout 120 git -C "$repo" -c core.hooksPath=/dev/null fetch -q origin +refs/heads/main:refs/remotes/origin/main 2>/dev/null \
  || record failed 4 "origin の main を取れません"
origin_main="$(g rev-parse -q --verify refs/remotes/origin/main)" || record failed 4 "origin の main がありません"

# 2. 書きかけ
for p in MERGE_HEAD CHERRY_PICK_HEAD REVERT_HEAD rebase-merge rebase-apply BISECT_LOG; do
  [[ -e "$(g rev-parse --path-format=absolute --git-path "$p")" ]] && record stopped 3 "取り込み・rebase などの途中です（$p）"
done
dirty="$(g status --porcelain=v1 --untracked-files=all 2>/dev/null)" || record failed 4 "git status を読めません"
[[ -z "$dirty" ]] || record stopped 3 "コミットしていない変更があります（$(printf '%s\n' "$dirty" | head -n 3 | tr '\n' ' ')）"

# origin の main にないコミット。浅い作業コピーで分からないときは、履歴を深くして確かめ直す
in_main() { g merge-base --is-ancestor "$1" "$origin_main" 2>/dev/null; }
keep=()
[[ -n "$before" ]] && keep+=("$before")
local_main="$(g rev-parse -q --verify refs/heads/main 2>/dev/null || true)"
[[ -n "$local_main" ]] && keep+=("$local_main")
all_in_main() { local c; for c in "${keep[@]}"; do in_main "$c" || return 1; done; return 0; }
if ! all_in_main && [[ "$(g rev-parse --is-shallow-repository)" == true ]]; then
  for _ in 1 2 3 4 5; do
    timeout 120 git -C "$repo" -c core.hooksPath=/dev/null fetch -q --deepen=200 origin +refs/heads/main:refs/remotes/origin/main 2>/dev/null || break
    origin_main="$(g rev-parse -q --verify refs/remotes/origin/main)" || break
    all_in_main && break
    [[ "$(g rev-parse --is-shallow-repository)" == true ]] || break
  done
  if ! all_in_main && [[ "$(g rev-parse --is-shallow-repository)" == true ]]; then
    timeout 600 git -C "$repo" -c core.hooksPath=/dev/null fetch -q --unshallow origin +refs/heads/main:refs/remotes/origin/main 2>/dev/null || true
    origin_main="$(g rev-parse -q --verify refs/remotes/origin/main)" || record failed 4 "origin の main がありません"
  fi
fi
for c in "${keep[@]}"; do
  if ! in_main "$c"; then
    which="今のコミット（HEAD）"; [[ "$c" == "$local_main" && "$c" != "$before" ]] && which="手元の main"
    record stopped 3 "${which}に origin の main にないコミットがあります（$(short "$c")。git log origin/main..$(short "$c") で確かめる）"
  fi
done

# 3. 手元の main を origin の main に合わせて、main に切り替える
g switch -q --no-guess -C main "$origin_main" >/dev/null 2>&1 \
  || record failed 4 "main に切り替えられません（ほかの作業コピーが main を使っている、など）"
g branch -q --set-upstream-to=origin/main main >/dev/null 2>&1 || true
[[ "$(g rev-parse HEAD)" == "$origin_main" && "$(g symbolic-ref -q --short HEAD)" == main ]] \
  || record failed 4 "切り替えた後の main が origin の main と違います"
record synced 0 ""
