#!/usr/bin/env bash
# PreToolUse（すべての道具）：クラウドの担当のセッションで、役割の担当（中継役が Agent ツールで背景に起こした
# サブエージェント）に、持ち時間と使用量を知らせ、上限を過ぎたら道具を止める（#677。.claude/skills/pm-cycle/cloud-worker.md）。
# 仮想マシンでは、見張り（scripts/agents.sh・scripts/pm-loop.sh）と agent-inbox.sh が同じことをする。クラウドには
# 見張りがいないので、担当が道具を使うたびに、担当自身のフックで確かめる。
#   - 記録（~/.local/state/zero/cloud/worker）は scripts/cloud/worker-start.sh が作る。なければ何もしない
#     （PM の周、担当でないセッション、仮想マシン、オーナーの端末）。
#   - 中継役（入力に agent_id がない）には何もしない。最終報告のコメントと PM を起こすことは、上限の後でもできるように。
#   - 持ち時間の8割で「区切る準備を」、持ち時間で「区切って終える」を1回ずつ知らせる（道具は止めない）。
#     時間の上限（持ち時間＋余裕）を過ぎたら、道具を止める（担当は最終報告を書いて終えるしかなくなる）。ただし、
#     報告を中継役に返す道具（SubagentHandback）は止めない（止めると、最終報告が中継役に届かない。2026-12-12 の
#     クラウドでの試し）。
#   - 使用量：3分ごとに scripts/usage-check.sh --kv を背景で流し、前の結果を使う。区切る（stage=wrapup）で
#     「区切って終える」を1回知らせ、止める（stage=stop）で道具を止める。測れないときは何もしない
#     （測れないことを理由に担当を止めない。仮想マシンでも、測れないときは新しい担当を起こさないだけ）。
#   - 失敗しても担当の作業は止めない（止めるとき以外は、いつも0で終わる）。
set -uo pipefail
input="$(cat)"
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] || exit 0
d="$HOME/.local/state/zero/cloud"
[[ -f "$d/worker" ]] || exit 0
command -v jq >/dev/null 2>&1 || exit 0
[[ -n "$(jq -r '.agent_id // empty' <<<"$input" 2>/dev/null)" ]] || exit 0
tool="$(jq -r '.tool_name // empty' <<<"$input" 2>/dev/null)"

get() { sed -n "s/^$1=//p" "$2" 2>/dev/null | tail -n 1; }
num() { if [[ "${1:-}" =~ ^[0-9]+$ ]]; then echo "$1"; else echo 0; fi; }
now="$(date +%s)"
started="$(num "$(get started "$d/worker")")"
box="$(num "$(get timebox_sec "$d/worker")")"
limit="$(num "$(get limit_sec "$d/worker")")"
(( started > 0 && box > 0 && limit > 0 )) || exit 0
elapsed=$(( now - started ))

deny() {
  [[ "$tool" == SubagentHandback ]] && exit 0
  echo "$1" >&2
  exit 2
}
# 1回だけの知らせ（同時に呼ばれても、mkdir に勝った呼び出しだけが知らせる）
notes=""
once() { if mkdir "$d/notified-$1" 2>/dev/null; then notes="$notes$2 "; fi; }

# 使用量（前の結果を読み、古ければ背景で測り直す）
root="${CLAUDE_PROJECT_DIR:-$(cd "$(dirname "$0")/../.." && pwd)}"
stage=""
if [[ -f "$d/usage" ]]; then stage="$(get stage "$d/usage")"; fi
age=$(( now - $(num "$(stat -c %Y "$d/usage" 2>/dev/null || echo 0)") ))
if (( age >= 180 )) && mkdir "$d/usage.lock" 2>/dev/null; then
  ( "$root/scripts/usage-check.sh" --kv >"$d/usage.tmp" 2>/dev/null; mv -f "$d/usage.tmp" "$d/usage"; rmdir "$d/usage.lock" ) \
    </dev/null >/dev/null 2>&1 &
fi

if (( elapsed >= limit )); then
  deny "時間の上限（$(( limit / 60 ))分）を過ぎたので、道具は使えません。ここまでの作業を最終報告（何をしたか、成果の場所、確かめたこと・確かめていないこと、残り）にまとめ、最後の返答に書いて終えてください。"
fi
if [[ "$stage" == stop ]]; then
  deny "使用量が止める段階に達したので、道具は使えません。ここまでの作業を最終報告にまとめ、最後の返答に書いて終えてください。"
fi
wrap="今の作業を区切りのよいところでまとめ、成果をプッシュ・コメントし、最終報告を最後の返答に書いて終えてください。"
if [[ "$stage" == wrapup ]]; then
  once usage "使用量が上限に達しました。区切って終えてください。$wrap"
fi
if (( elapsed >= box )); then
  once timebox "持ち時間（$(( box / 60 ))分）を過ぎました。区切って終えてください。$wrap 時間の上限（$(( limit / 60 ))分）を過ぎると、道具が使えなくなります。"
elif (( elapsed * 10 >= box * 8 )); then
  once prepare "持ち時間（$(( box / 60 ))分）の8割を過ぎました。区切る準備をしてください（残りの作業を絞り、成果を出せる形にする）。"
fi
[[ -n "$notes" ]] || exit 0
text="【担当の持ち時間と使用量】${notes% }"
jq -n --arg c "$text" '{hookSpecificOutput: {hookEventName: "PreToolUse", additionalContext: $c}}'
exit 0
