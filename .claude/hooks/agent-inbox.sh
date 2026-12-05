#!/usr/bin/env bash
# PreToolUse・PostToolUse・Stop：scripts/agents.sh が起動した担当（環境変数 ZERO_AGENT_ID）に、PMの連絡
# （scripts/agents.sh tell・wrapup が担当の受け箱に置いたもの）を渡す（#319。docs/specs/agent-messaging.md）。
#   使い方（.claude/settings.json から）：agent-inbox.sh <PreToolUse|PostToolUse|Stop>
#   - 受け箱（~/.local/state/zero/agents/<ID>/inbox/*.txt）の連絡を、名前の順に delivered/ へ mv し、mv できたもの
#     だけを渡す。同時に呼ばれても（PreToolUse と PostToolUse、並行の道具の呼び出し）、1件は1回だけ渡る。
#   - PreToolUse・PostToolUse は hookSpecificOutput.additionalContext、Stop は decision: block の reason で渡す
#     （Stop で渡すと、担当は続きを始めて連絡を読み、改めて終える）。
#   - 持ち時間（meta の timebox_sec。なければ時間の上限 limit_sec）の8割を過ぎたら、「区切る準備を」の知らせを
#     1回だけ受け箱に置いて渡す。
#   - 担当でないセッション（PMの周、オーナーの端末、監視役）と、担当の中のサブエージェント（入力に agent_id がある）
#     では何もしない。
#   - 失敗しても担当の作業は止めない（いつも0で終わる。渡せなかった連絡は受け箱に残り、agents.sh show に未受領と出る）。
set -uo pipefail
event="${1:-}"
input="$(cat)"
id="${ZERO_AGENT_ID:-}"
id_re='^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$'
[[ "$id" =~ $id_re ]] || exit 0
d="$HOME/.local/state/zero/agents/$id"
[[ -f "$d/meta" ]] || exit 0
case "$event" in PreToolUse|PostToolUse|Stop) ;; *) exit 0 ;; esac
command -v jq >/dev/null 2>&1 || exit 0
# サブエージェント（担当が Agent ツールで起動したもの。環境変数を受け継ぐ）には渡さない。連絡は担当の主のセッションへ
[[ -z "$(jq -r '.agent_id // empty' <<<"$input" 2>/dev/null)" ]] || exit 0

meta_get() { sed -n "s/^$1=//p" "$d/meta" 2>/dev/null | tail -n 1; }
num() { if [[ "${1:-}" =~ ^[0-9]+$ ]]; then echo "$1"; else echo 0; fi; }
log() { printf '%s %s\n' "$(date +%s)" "$*" >>"$d/messages.log"; }
nonce="$(meta_get nonce)"
[[ "$nonce" =~ ^[A-Za-z0-9]+$ ]] || exit 0
mkdir -p "$d/inbox" "$d/delivered" 2>/dev/null || exit 0

# 持ち時間の8割の知らせ（1回だけ。mkdir に勝った呼び出しだけが置く）
started="$(num "$(meta_get started)")"
box="$(num "$(meta_get timebox_sec)")"
(( box > 0 )) || box="$(num "$(meta_get limit_sec)")"
now="$(date +%s)"
if (( started > 0 && box > 0 && (now - started) * 10 >= box * 8 )) && mkdir "$d/timebox-notice" 2>/dev/null; then
  seq="$(date +%s%N)-$$"
  {
    printf '【PMからの連絡 %s】（持ち時間の知らせ。%s）\n' "$nonce" "$(TZ=Asia/Tokyo date -d "@$now" '+%m-%d %H:%M')"
    printf '持ち時間（%s分）の8割を過ぎました。区切る準備をしてください。今の一手を終えたら、書きかけをコミットしてプッシュし、最終報告に書くこと（済んだこと・残り・次の一手）をまとめておいてください。全件の試験の流し直しのような長い作業を新しく始めないでください。成果（PR、直しのプッシュ、レビューのコメント）がもう出ているなら、ここで終えてください。\n' "$(( box / 60 ))"
  } >"$d/inbox/.tmp-$seq" && mv "$d/inbox/.tmp-$seq" "$d/inbox/$seq-timebox.txt" && log "queued $seq-timebox.txt timebox"
fi

# 受け箱の連絡を渡す。1回に渡すのは8,000文字まで（Claude Code の上限は1万文字。超えるとファイルに逃がされる）
text=""
shopt -s nullglob
for f in "$d"/inbox/*.txt; do
  b="${f##*/}"
  body="$(cat "$f" 2>/dev/null)" || continue
  if [[ -n "$text" ]] && (( ${#text} + ${#body} > 8000 )); then break; fi
  mv "$f" "$d/delivered/$b" 2>/dev/null || continue
  log "delivered $b $event"
  text+="${text:+$'\n\n'}$body"
done
[[ -n "$text" ]] || exit 0
if [[ "$event" == Stop ]]; then
  jq -n --arg c "$text" '{decision: "block", reason: $c}'
else
  jq -n --arg ev "$event" --arg c "$text" '{hookSpecificOutput: {hookEventName: $ev, additionalContext: $c}}'
fi
exit 0
