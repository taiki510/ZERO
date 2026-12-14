#!/usr/bin/env bash
# PreToolUse（すべての道具）：クラウドの担当のセッションで、役割の担当（中継役が Agent ツールで背景に起こした
# サブエージェント）に、持ち時間と使用量を知らせ、上限を過ぎたら道具を止める（#677。.claude/skills/pm-cycle/cloud-worker.md）。
# 仮想マシンでは、見張り（scripts/agents.sh・scripts/pm-loop.sh）と agent-inbox.sh が同じことをする。クラウドには
# 見張りがいないので、担当が道具を使うたびに、担当自身のフックで確かめる。
#   - 記録（~/.local/state/zero/cloud/worker）は scripts/cloud/worker-start.sh が作る。なければ何もしない
#     （PM の周、担当でないセッション、仮想マシン、オーナーの端末）。
#   - 中継役（入力に agent_id がない）には、持ち時間と使用量の止めをかけない（最終報告のコメントは、上限の後でも
#     書けるように）。代わりに、Claude_Code_Remote の道具は使わせない（中継役が担当の報告に影響されても、定期実行や
#     セッションを変えられないように。#680 のレビュー）。中継役は道具が要らない：自分のセッションの ID は環境変数から
#     取り（scripts/cloud/worker-report.sh）、PM の周は起こさない（仮想マシンの起こし役が、最終報告のコメントを見て
#     起こす。#701）。許していない道具を呼ぶと、確認待ちで止まりうるので、ここで先に断る。
#     担当を起こす Agent ツールは、中継役からでもサブエージェント（dev-lead など）からでも、effort が medium か high で、
#     model が opus・sonnet・付けない（役割の定義のとおり）のどれかのときだけ通す（モデルと考える深さは SKILL.md の
#     手順4・5の選び方で使い分ける。考える深さは medium を基本にし、見落としの代償が大きい所だけ high。付け忘れと、
#     low・max などの決まりにない値を止める。オーナー判断 2026-12-14。#755。前は #744 で high だけを通していた）。
#   - 持ち時間の8割で「区切る準備を」、持ち時間で「区切って終える」を1回ずつ知らせる（道具は止めない）。
#     時間の上限（持ち時間＋余裕）を過ぎたら、道具を止める（担当は最終報告を書いて終えるしかなくなる）。ただし、
#     報告を中継役に返す道具（SubagentHandback）は止めない（止めると、最終報告が中継役に届かない。2026-12-12 の
#     クラウドでの試し）。
#   - 使用量：3分ごとに scripts/usage-check.sh --kv を背景で流し、前の結果を使う。区切る（stage=wrapup）で
#     「区切って終える」を1回知らせ、知らせてから猶予（10分。仮想マシンの ZERO_STOP_WRAPUP_GRACE_SEC と同じ）を
#     過ぎても区切る段階のままなら、道具を止める。止める（stage=stop）ではすぐ道具を止める。測れないときは何もしない
#     （測れないことを理由に担当を止めない。仮想マシンでも、測れないときは新しい担当を起こさないだけ）。
#   - 「区切って終える」を知らせた（持ち時間を過ぎた、使用量が区切る段階）・道具を止めたときは、印 wrapup を残す。
#     require-verify.sh は、印のある担当を verify で引き止めない（仮想マシンの scripts/agents.sh wrapup の印と同じ扱い。
#     #319、#680 のレビュー）。8割の「区切る準備を」では付けない（仮想マシンの agent-inbox.sh の知らせも付けない）。
#     中継役も、PM の【区切り】を渡すときに同じ印を付ける（cloud-worker.md）。
#   - 担当を作る道具（Claude_Code_Remote の create_session）は、PM の周の定期実行の「許す道具」で確認なしに通る
#     （cloud.md の「PM の周の定期実行の作り方」。#699・#701）。担当の記録がない
#     セッション（PM の周など）では、手順書（cloud.md の手順4）の引数（title・model・prompt・source_url・tags）だけを
#     通し、題が「ZERO 担当 」で始まり、model が sonnet、source_url が ZERO のリポジトリのものに限る（担当のセッションの
#     主は中継役で、作業をしないので sonnet で足りる。役割の担当のモデルは、中継役が Agent ツールで渡す。考える深さは
#     .claude/settings.json の effortLevel で決める。先に許した create_session は effort を付けると断られる。
#     オーナー判断 2026-12-14。#744）。source_url がないと、定期実行のセッションから作った
#     担当のセッションにはリポジトリが入らず、中継役が手順書を読めないまま、セッションを調べる・リポジトリを足す道具の
#     確認待ちで止まる（2026-12-13）。環境・権限のモード・許す道具などを変える引数や、別のリポジトリを付けたものは止める
#     （紛れ込んだ指示で、ZERO の外や確認なしの権限のセッションを無人で作らせないため。#699 のレビュー）。担当の記録が
#     あるセッションの中継役は、下で create_session ごと止める。
#   - 失敗しても担当の作業は止めない（止めるとき以外は、いつも0で終わる）。
#   - 弱いところ：担当は記録のファイルを書き換えて、このフックを外せる（仮想マシンの見張りは、起動したときに読んだ
#     時間の上限を使うので外せない）。外からの止めは、PM の interrupt_session（時間の上限を過ぎた担当）だけ。
#     害は使用量にとどまり、わざと書き換えないと外れないので、段階2（#674）で見直す。
set -uo pipefail
input="$(cat)"
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] || exit 0
d="$HOME/.local/state/zero/cloud"
if [[ ! -f "$d/worker" ]] && grep -qi 'create_session' <<<"$input"; then
  shopt -s nocasematch
  if command -v jq >/dev/null 2>&1; then
    [[ "$(jq -r '.tool_name // empty' <<<"$input" 2>/dev/null)" =~ ^mcp__(.*[-_])?claude[-_]code[-_]remote__create_session$ ]] && cs=1
  else
    grep -qiE '"tool_name" *: *"mcp__(.*[-_])?claude[-_]code[-_]remote__create_session"' <<<"$input" && cs=1
  fi
  shopt -u nocasematch
  if [[ -n "${cs:-}" && -f "$d/pm-drain" ]]; then
    echo "引き継ぎ準備中です。新しい担当を起こせません。" >&2
    exit 2
  fi
  if [[ -n "${cs:-}" ]] && ! jq -e '(.tool_input // {}) as $a | ($a | type == "object")
      and ((($a | keys) - ["title", "model", "prompt", "source_url", "tags"]) | length == 0)
      and ($a.title | type == "string" and startswith("ZERO 担当 "))
      and ($a.model == "sonnet")
      and ($a.source_url == "https://github.com/taiki510/ZERO")' <<<"$input" >/dev/null 2>&1; then
    echo "create_session は、title（「ZERO 担当 」で始まる）・model（sonnet）・prompt・source_url（https://github.com/taiki510/ZERO）・tags だけを付けて呼んでください。source_url がないと、担当のセッションにリポジトリが入りません。環境・権限のモード・許す道具・考える深さ（effort）などの引数は付けません（PM のセッションのものを引き継ぎ、考える深さは .claude/settings.json で決まる。.claude/skills/pm-cycle/cloud.md の手順4。#699・#744）。" >&2
    exit 2
  fi
  exit 0
fi
[[ -f "$d/worker" ]] || exit 0
command -v jq >/dev/null 2>&1 || exit 0
tool="$(jq -r '.tool_name // empty' <<<"$input" 2>/dev/null)"
# 担当のセッションでは、中継役も役割の担当（サブエージェント）も Claude_Code_Remote の道具を使わない（#702 のレビュー。
# 前は中継役だけを止めていた）。名前の頭が違う形（mcp__claude_ai_Claude_Code_Remote__ など）も拾う
shopt -s nocasematch
if [[ "$tool" =~ ^mcp__(.*[-_])?claude[-_]code[-_]remote__ ]]; then
  echo "担当のセッションでは、Claude_Code_Remote の道具（$tool）を使いません。最終報告は scripts/cloud/worker-report.sh で書けば足ります（セッションの ID は環境変数から取り、PM の周は仮想マシンの起こし役が起こす。.claude/skills/pm-cycle/cloud-worker.md）。" >&2
  exit 2
fi
shopt -u nocasematch
# 担当を起こす Agent ツールは、中継役からでも、dev-lead などのサブエージェントからでも、effort が medium か high で、
# model が opus・sonnet・付けないのどれかのときだけ通す（#702 のレビュー、#744、#755）
if [[ "$tool" =~ ^(Agent|Task)$ ]] && ! jq -e '(.tool_input.effort == "medium" or .tool_input.effort == "high")
    and ((.tool_input.model // "") as $m | $m == "" or $m == "opus" or $m == "sonnet")' <<<"$input" >/dev/null 2>&1; then
  echo "担当は、Agent ツールに effort（medium か high）を付けて起こしてください（起動の文の「考える深さ：」の行のとおり。行がなければ medium）。model は opus・sonnet のどちらかを付けるか、付けずに役割の定義のとおりにします（起動の文の「モデル：」の行のとおり。.claude/skills/pm-cycle/cloud-worker.md の手順2）。" >&2
  exit 2
fi
[[ -n "$(jq -r '.agent_id // empty' <<<"$input" 2>/dev/null)" ]] || exit 0

get() { sed -n "s/^$1=//p" "$2" 2>/dev/null | tail -n 1; }
num() { if [[ "${1:-}" =~ ^[0-9]+$ ]]; then echo "$1"; else echo 0; fi; }
now="$(date +%s)"
started="$(num "$(get started "$d/worker")")"
box="$(num "$(get timebox_sec "$d/worker")")"
limit="$(num "$(get limit_sec "$d/worker")")"
(( started > 0 && box > 0 && limit > 0 )) || exit 0
elapsed=$(( now - started ))

deny() {
  : >"$d/wrapup"
  [[ "$tool" == SubagentHandback ]] && exit 0
  echo "$1" >&2
  exit 2
}
# 1回だけの知らせ（同時に呼ばれても、mkdir に勝った呼び出しだけが知らせる）。知らせた時刻を中に残す
notes=""
once() { if mkdir "$d/notified-$1" 2>/dev/null; then echo "$now" >"$d/notified-$1/at"; notes="$notes$2 "; fi; }

# 使用量（前の結果を読み、古ければ背景で測り直す）
root="${CLAUDE_PROJECT_DIR:-$(cd "$(dirname "$0")/../.." && pwd)}"
stage=""
if [[ -f "$d/usage" ]]; then stage="$(get stage "$d/usage")"; fi
age=$(( now - $(num "$(stat -c %Y "$d/usage" 2>/dev/null || echo 0)") ))
# 測っている途中で止められると印が残り、二度と測らなくなるので、5分より古い印は捨てる
if [[ -d "$d/usage.lock" ]] && (( now - $(num "$(cat "$d/usage.lock/at" 2>/dev/null)") >= 300 )); then rm -rf "$d/usage.lock"; fi
if (( age >= 180 )) && mkdir "$d/usage.lock" 2>/dev/null; then
  echo "$now" >"$d/usage.lock/at"
  ( "$root/scripts/usage-check.sh" --kv >"$d/usage.tmp" 2>/dev/null; mv -f "$d/usage.tmp" "$d/usage"; rm -rf "$d/usage.lock" ) \
    </dev/null >/dev/null 2>&1 &
fi

report="ここまでの作業を最終報告（何をしたか、成果の場所、確かめたこと・確かめていないこと、残り）にまとめ、中継役に返して終えてください。"
if (( elapsed >= limit )); then
  deny "時間の上限（$(( limit / 60 ))分）を過ぎたので、道具は使えません。$report"
fi
if [[ "$stage" == stop ]]; then
  deny "使用量が止める段階に達したので、道具は使えません。$report"
fi
if [[ "$stage" == wrapup && -f "$d/notified-usage/at" ]] && (( now - $(num "$(cat "$d/notified-usage/at")") >= 600 )); then
  deny "使用量が上限に達したと知らせてから10分を過ぎたので、道具は使えません。$report"
fi
wrap="今の作業を区切りのよいところでまとめ、書きかけをコミットしてブランチをプッシュし（verify が通っていなくてよい。main にはプッシュしない）、最終報告の初めに「結果：区切った」と書いて、済んだこと・残り・次の一手を中継役に返して終えてください。verify を通していないなら、そう書いてください。"
if [[ "$stage" == wrapup ]]; then
  : >"$d/wrapup"
  once usage "使用量が上限に達しました。区切って終えてください。$wrap 10分を過ぎると、道具が使えなくなります。"
fi
if (( elapsed >= box )); then
  : >"$d/wrapup"
  once timebox "持ち時間（$(( box / 60 ))分）を過ぎました。区切って終えてください。$wrap 時間の上限（$(( limit / 60 ))分）を過ぎると、道具が使えなくなります。"
elif (( elapsed * 10 >= box * 8 )); then
  once prepare "持ち時間（$(( box / 60 ))分）の8割を過ぎました。区切る準備をしてください（残りの作業を絞り、成果を出せる形にする）。"
fi
[[ -n "$notes" ]] || exit 0
text="【担当の持ち時間と使用量】${notes% }"
jq -n --arg c "$text" '{hookSpecificOutput: {hookEventName: "PreToolUse", additionalContext: $c}}'
exit 0
