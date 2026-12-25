#!/usr/bin/env bash
# Claude Code の使用枠（5時間枠と週間枠）の使用率を確かめ、新しい作業を始めてよいかを判定する（ADR-0011）。
# 使用率を直接取る公式の方法がないため、空のフォルダで最小のモデルに1往復だけ問い合わせ、
# 出力（stream-json）に含まれる rate_limit_event の行から読み取る。1回の消費は入力400トークンほど。
#
# 使い方：scripts/usage-check.sh [--kv|--accounts]
#   --accounts：登録順、稼働状態、PMと担当のしきい値を表示する（Claude への問い合わせなし）
#   既定：人が読む形で表示する
#   --kv：ほかのスクリプトが読む「名前=値」の行を標準出力に出す（人が読む形は標準エラーに出す）
#     decision=continue|pause|unknown|disabled
#     five_hour_pct / seven_day_pct            使用率（%、小数1桁まで。読めなければ空）
#     five_hour_resets_at / seven_day_resets_at リセット時刻（Unix 時刻、秒）
#     five_hour_status / seven_day_status       allowed / allowed_warning / rejected など
#     paused_by                                 区切る理由になった枠（five_hour,seven_day など）
#     resume_at                                 区切る理由になった枠がすべてリセットされる時刻（Unix 時刻、秒）
#     stage=ok|near|wrapup|stop                 使用量の段階（#320。docs/specs/agent-usage-stages.md）
#       ok      続行
#       near    続行だが上限に近い（5時間枠は上限の10ポイント手前、週間枠は2ポイント手前から）。連続運転は測る間隔を縮める
#       wrapup  上限に達した（decision=pause）。連続運転が、その実行先で動いている担当に「区切って終える」を送る
#       stop    止める使用率に達したか、5時間枠・週間枠の状態が rejected。まだ終わっていない担当を止める
#     stopped_by                                止める理由になった枠（stage=stop のとき）
#     reason                                    測れないときの理由
#     runtime_policy                            測定に使った実行先の設定（実行先を登録している場合）
#
# 終了コード：0 続行、3 区切る（stop を含む）、4 測れない、6 実行先が休止中
#
# 環境変数（~/.config/zero/pm.env に書いてもよい）：
#   ZERO_USAGE_LIMIT_5H     5時間枠で、新しい作業を始めてよい使用率の上限。ここから全担当を区切らせる（%、既定 95。
#                           2026-12-10 オーナー判断で90から変更。#588。90は 2026-12-05 オーナー判断。#320）
#   ZERO_USAGE_LIMIT_7D     週間枠で、同じく上限（%、既定 95。2026-12-04 オーナー判断。オーナーが自分で使う分を残すため）
#   ZERO_USAGE_STOP_5H      5時間枠で、まだ終わっていない担当を止める使用率（%、既定 98。2026-12-05 オーナー判断）
#   ZERO_USAGE_STOP_7D      週間枠で、同じく止める使用率（%、既定 98。#320 の設計で決めた値）
#   ZERO_USAGE_MODEL        問い合わせに使うモデル（既定 haiku）
#   ZERO_USAGE_TIMEOUT      問い合わせの時間の上限（timeout コマンドの書き方、既定 2m）
#   ZERO_CLAUDE_RUNTIME     実行先の設定（docs/process/claude-runtime.md）がある環境で、測る実行先の別名。渡されていなければ、
#                           担当のセッション（ZERO_AGENT_ID）ではその担当の実行先（担当の記録の meta の runtime=）、PMの周
#                           （ZERO_PM_CYCLE=1）ではその周の実行先（~/.local/state/zero/claude-runtime-current）を使う（#798）。
#                           実行先の設定のない環境では渡さない
set -uo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=scripts/host/load-env.sh
. "$repo/scripts/host/load-env.sh"

format=human
audit=0
case "${1:-}" in
  "") ;;
  --kv) format=kv ;;
  --accounts) format=accounts ;;
  --audit) audit=1 ;; # audit-cycle.sh から呼ぶ
  *) echo "使い方：scripts/usage-check.sh [--kv|--accounts]" >&2; exit 4 ;;
esac

model="${ZERO_USAGE_MODEL:-haiku}"
probe_timeout="${ZERO_USAGE_TIMEOUT:-2m}"

human() { if [[ "$format" == kv ]]; then echo "$*" >&2; else echo "$*"; fi; }

unknown() {
  human "判定：測れない（$1）"
  if [[ "$format" == kv ]]; then
    printf 'decision=unknown\nreason=%s\n' "$1"
  fi
  exit 4
}

usage_thresholds() {
  local five=$1 weekly=$2 value
  limit_5h="${ZERO_USAGE_LIMIT_5H:-95}"; stop_5h="${ZERO_USAGE_STOP_5H:-98}"
  limit_7d="${ZERO_USAGE_LIMIT_7D:-95}"; stop_7d="${ZERO_USAGE_STOP_7D:-98}"
  if [[ "$five" != - ]]; then
    if (( ! audit )); then
      limit_5h="${five%/*}"
    elif zero_usage_percent "$limit_5h" && (( ${five%/*} < limit_5h )); then
      limit_5h="${five%/*}"
    fi
    stop_5h="${five#*/}"
  fi
  if [[ "$weekly" != - ]]; then
    if (( ! audit )); then
      limit_7d="${weekly%/*}"
    elif zero_usage_percent "$limit_7d" && (( ${weekly%/*} < limit_7d )); then
      limit_7d="${weekly%/*}"
    fi
    stop_7d="${weekly#*/}"
  fi
  for value in "$limit_5h" "$limit_7d" "$stop_5h" "$stop_7d"; do
    zero_usage_percent "$value" || unknown "使用率のしきい値は 1〜100 の整数で書く"
  done
  if (( stop_5h < limit_5h || stop_7d < limit_7d )); then
    unknown "止める使用率は、新しい作業を始める上限以上にする"
  fi
}

if [[ "$format" == accounts ]]; then
  rows="$(zero_runtime_rows)" || exit 4
  printf '%-32s %-4s %-14s %s\n' '実行先' '状態' '5h (区切り/停止)' 'weekly (区切り/停止)'
  while read -r name enabled five weekly; do
    usage_thresholds "$five" "$weekly"
    printf '%-32s %-4s %-14s %s\n' "$name" "$enabled" "${limit_5h}/${stop_5h}%" "${limit_7d}/${stop_7d}%"
  done <<<"$rows"
  exit 0
fi

# 実行先の設定（~/.config/zero/claude-runtimes）がある環境で、実行先が渡されていないときの実行先（#798）。
# 実行先は claude-transport.py が PM・担当のシェルに渡さないため、ここで引く。名前は設定にあるものだけを使う。
#   - 担当のセッション（ZERO_AGENT_ID がある）：その担当に割り当てた実行先（担当の記録の meta の runtime=）。
#     分からなければ、PMの周の実行先で代えずに「測れない」（PMと担当の実行先は違うことがあるため）
#   - PMの周（ZERO_PM_CYCLE=1）：その周の実行先（scripts/pm-cycle.sh が選んで状態ファイルに書いたもの。
#     scripts/agents.sh start と同じ）
#   - どちらでもなければ今までどおり（実行先を渡さないと測れない）
if [[ -e "$zero_runtime_config" && -z "${ZERO_CLAUDE_RUNTIME:-}" ]]; then
  if [[ -n "${ZERO_AGENT_ID:-}" ]]; then
    ZERO_CLAUDE_RUNTIME="$(zero_runtime_for_agent "$ZERO_AGENT_ID")" || unknown "担当に割り当てた実行先が分からない（担当の記録の meta に runtime= がないか、設定にない名前）"
    export ZERO_CLAUDE_RUNTIME
  elif [[ "${ZERO_PM_CYCLE:-}" == 1 ]]; then
    ZERO_CLAUDE_RUNTIME="$(zero_runtime_current)" || unknown "PMの周の実行先が決まっていない（scripts/pm-cycle.sh が書く ${zero_runtime_state} がないか、設定にない名前）"
    export ZERO_CLAUDE_RUNTIME
  fi
fi

five=-; weekly=-; row=""
if [[ -e "$zero_runtime_config" ]]; then
  runtime="${ZERO_CLAUDE_RUNTIME:-}"
  row="$(zero_runtime_row "$runtime")" || unknown "実行先を確かめられない（${runtime:-指定なし}）"
  read -r _ enabled five weekly <<<"$row"
  if [[ "$enabled" == off ]]; then
    human "判定：実行先 ${runtime} は休止中"
    if [[ "$format" == kv ]]; then printf 'decision=disabled\n'; fi
    exit 6
  fi
fi
usage_thresholds "$five" "$weekly"
commands=(jq timeout)
if [[ -e "$zero_runtime_config" ]]; then commands+=(python3 ssh); else commands+=(claude); fi
for cmd in "${commands[@]}"; do
  command -v "$cmd" >/dev/null 2>&1 || unknown "${cmd} が見つからない"
done

# プロジェクトの CLAUDE.md や設定を読み込まないよう、空のフォルダで、道具も設定も使わずに問い合わせる
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir "$work/empty"
probe_status=0
(
  cd "$work/empty" || exit 1
  ZERO_CLAUDE_PROBE=1 zero_claude timeout "$probe_timeout" claude -p "OK" \
    --model "$model" \
    --tools "" \
    --setting-sources "" \
    --strict-mcp-config \
    --no-session-persistence \
    --system-prompt "Reply with one word." \
    --output-format stream-json --verbose </dev/null
) >"$work/out.ndjson" 2>"$work/err.txt" || probe_status=$?

# JSON として読めない行（rate_limit_event が別の行の途中に混ざる不具合の報告がある）は飛ばし、最後のものを使う
info="$(jq -R -c 'fromjson? | select(type == "object" and .type == "rate_limit_event") | .rate_limit_info | select(type == "object")' \
  "$work/out.ndjson" 2>/dev/null | tail -n 1)"
if [[ -z "$info" ]]; then
  if (( probe_status != 0 )); then
    head -c 500 "$work/err.txt" >&2
    # 中継プログラムの失敗の行（パスや秘密は含まない）は理由にも入れ、標準エラーを捨てる呼び出し元でも残るようにする（#1224）
    transport="$(LC_ALL=C grep -a -o -E '^Claude transport failed [][A-Za-z0-9_ (),:.<>-]{1,200}$' "$work/err.txt" | tail -n 1)"
    unknown "問い合わせが失敗した（終了コード ${probe_status}${transport:+。${transport}}）"
  fi
  unknown "出力に使用量の行（rate_limit_event）がない"
fi

# 判定は jq で行う（小数を扱うため）。使用率は 0〜1 の割合で来るので、% にして小数1桁に丸める。
# リセット時刻（秒）は、今より後で8日以内でなければ、ありえない値（ミリ秒になったなど、形の変化）とみなして
# 「測れない」にする。そのまま待つと、連続運転が実質的に止まり続けるため。
# 段階（stage）：止める（stop）は、5時間枠・週間枠のどちらかが止める使用率以上か rejected（上限に当たって担当は
# 進めない）。区切る（wrapup）は decision=pause と同じ。近い（near）は、上限の手前（5時間枠10ポイント・週間枠2ポイント）
kv="$(jq -r --argjson l5 "$limit_5h" --argjson l7 "$limit_7d" --argjson s5 "$stop_5h" --argjson s7 "$stop_7d" \
  --argjson now "$(date +%s)" '
  def valid_reset: type == "number" and . > $now and . <= $now + 8 * 86400;
  def pct: if type == "number" then ((. * 1000 | round) / 10) else null end;
  def fmt: if . == null then "" else tostring end;
  . as $i
  | [["five_hour", $l5], ["seven_day", $l7]]
  | map(. as [$name, $limit]
        | ($i.unifiedWindows[$name]? // (if $i.rateLimitType == $name then $i else {} end)) as $w
        | {name: $name, limit: $limit, stop: (if $name == "five_hour" then $s5 else $s7 end),
           near: (if $name == "five_hour" then $limit - 10 else $limit - 2 end), pct: ($w.utilization | pct),
           resets: ($w.resetsAt // (if $i.rateLimitType == $name then $i.resetsAt else null end)),
           status: ($w.status // (if $i.rateLimitType == $name then $i.status else null end))})
  | . as $wins
  # 上の2つ以外の枠（モデル別の枠など）が rejected のときも区切る
  | (if ($i.status == "rejected") and (($i.rateLimitType // "") as $t | any($wins[]; .name == $t) | not)
     then [{name: ($i.rateLimitType // "unknown"), resets: $i.resetsAt}] else [] end) as $other
  | ([$wins[] | select(.status == "rejected" or (.pct != null and .pct >= .limit))] + $other) as $over
  | (if any(($wins + $other)[]; .resets | valid_reset | not) then "リセット時刻がない、またはありえない値"
     elif ($over | length) == 0 and any($wins[]; .pct == null) then "使用率を読み取れない枠がある"
     else null end) as $reason
  | (if $reason != null then "unknown" elif ($over | length) > 0 then "pause" else "continue" end) as $decision
  | [$wins[] | select(.status == "rejected" or (.pct != null and .pct >= .stop))] as $stopped
  | (if $decision == "unknown" then "" elif ($stopped | length) > 0 then "stop" elif $decision == "pause" then "wrapup"
     elif any($wins[]; .pct != null and .pct >= .near) then "near" else "ok" end) as $stage
  | "decision=\($decision)",
    "stage=\($stage)",
    "stopped_by=\(if $stage == "stop" then ($stopped | map(.name) | join(",")) else "" end)",
    ($wins[] | "\(.name)_pct=\(.pct | fmt)", "\(.name)_resets_at=\(.resets | fmt)", "\(.name)_status=\(.status | fmt)"),
    "paused_by=\($over | map(.name) | join(","))",
    "resume_at=\(if $decision == "pause" then ($over | map(.resets) | max) else null end | fmt)",
    (if $reason != null then "reason=\($reason)" else empty end)
' <<<"$info")" || unknown "使用量の行を解釈できない"

value() { sed -n "s/^$1=//p" <<<"$kv" | head -n 1; }
jst() { if [[ "$1" =~ ^[0-9]+$ ]]; then TZ=Asia/Tokyo date -d "@$1" '+%Y-%m-%d %H:%M'; else echo "不明"; fi; }
describe() {
  local label=$1 name=$2 limit=$3 stop=$4 pct status
  pct="$(value "${name}_pct")"
  status="$(value "${name}_status")"
  human "${label}：使用率 ${pct:-不明}%（新しい作業を始める上限 ${limit}%、担当を止める ${stop}%）、状態 ${status:-不明}、リセット $(jst "$(value "${name}_resets_at")")（日本時間）"
}
describe "5時間枠" five_hour "$limit_5h" "$stop_5h"
describe "週間枠" seven_day "$limit_7d" "$stop_7d"

decision="$(value decision)"
case "$decision" in
  continue)
    human "判定：続行"
    rc=0 ;;
  pause)
    over="$(value paused_by | sed 's/five_hour/5時間枠/; s/seven_day/週間枠/; s/,/・/g')"
    human "判定：区切る（上限に達した枠：${over}。$(jst "$(value resume_at)") にリセット）"
    if [[ "$(value stage)" == stop ]]; then
      human "段階：止める（止める使用率に達したか、上限に当たった枠：$(value stopped_by | sed 's/five_hour/5時間枠/; s/seven_day/週間枠/; s/,/・/g')）"
    fi
    rc=3 ;;
  *)
    human "判定：測れない（$(value reason)）"
    rc=4 ;;
esac
if [[ "$format" == kv ]]; then
  printf '%s\n' "$kv"
  if [[ -n "$row" ]]; then printf 'runtime_policy=%s\n' "$row"; fi
fi
exit "$rc"
