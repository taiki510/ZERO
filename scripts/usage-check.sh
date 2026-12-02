#!/usr/bin/env bash
# Claude Code の使用枠（5時間枠と週間枠）の使用率を確かめ、新しい作業を始めてよいかを判定する（ADR-0011）。
# 使用率を直接取る公式の方法がないため、空のフォルダで最小のモデルに1往復だけ問い合わせ、
# 出力（stream-json）に含まれる rate_limit_event の行から読み取る。1回の消費は入力400トークンほど。
#
# 使い方：scripts/usage-check.sh [--kv]
#   既定：人が読む形で表示する
#   --kv：ほかのスクリプトが読む「名前=値」の行を標準出力に出す（人が読む形は標準エラーに出す）
#     decision=continue|pause|unknown
#     five_hour_pct / seven_day_pct            使用率（%、小数1桁まで。読めなければ空）
#     five_hour_resets_at / seven_day_resets_at リセット時刻（Unix 時刻、秒）
#     five_hour_status / seven_day_status       allowed / allowed_warning / rejected など
#     paused_by                                 区切る理由になった枠（five_hour,seven_day など）
#     resume_at                                 区切る理由になった枠がすべてリセットされる時刻（Unix 時刻、秒）
#     reason                                    測れないときの理由
#
# 終了コード：0 続行、3 区切る、4 測れない（そのほかの値も「測れない」として扱うこと）
#
# 環境変数（~/.config/zero/pm.env に書いてもよい）：
#   ZERO_USAGE_LIMIT_5H     5時間枠で、新しい作業を始めてよい使用率の上限（%、既定 75）
#   ZERO_USAGE_LIMIT_7D     週間枠で、同じく上限（%、既定 90。オーナーが自分で使う分を残すため）
#   ZERO_USAGE_MODEL        問い合わせに使うモデル（既定 haiku）
#   ZERO_USAGE_TIMEOUT      問い合わせの時間の上限（timeout コマンドの書き方、既定 2m）
set -uo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=scripts/host/load-env.sh
. "$repo/scripts/host/load-env.sh"

format=human
case "${1:-}" in
  "") ;;
  --kv) format=kv ;;
  *) echo "使い方：scripts/usage-check.sh [--kv]" >&2; exit 4 ;;
esac

limit_5h="${ZERO_USAGE_LIMIT_5H:-75}"
limit_7d="${ZERO_USAGE_LIMIT_7D:-90}"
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

for limit in "$limit_5h" "$limit_7d"; do
  if ! [[ "$limit" =~ ^[0-9]+$ ]] || (( limit < 1 || limit > 100 )); then
    unknown "上限の設定（ZERO_USAGE_LIMIT_5H / ZERO_USAGE_LIMIT_7D）は 1〜100 の整数で書く"
  fi
done
for cmd in claude jq timeout; do
  command -v "$cmd" >/dev/null 2>&1 || unknown "${cmd} が見つからない"
done

# プロジェクトの CLAUDE.md や設定を読み込まないよう、空のフォルダで、道具も設定も使わずに問い合わせる
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir "$work/empty"
probe_status=0
(
  cd "$work/empty" || exit 1
  zero_claude timeout "$probe_timeout" claude -p "OK" \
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
    unknown "問い合わせが失敗した（終了コード ${probe_status}）"
  fi
  unknown "出力に使用量の行（rate_limit_event）がない"
fi

# 判定は jq で行う（小数を扱うため）。使用率は 0〜1 の割合で来るので、% にして小数1桁に丸める。
# リセット時刻（秒）は、今より後で8日以内でなければ、ありえない値（ミリ秒になったなど、形の変化）とみなして
# 「測れない」にする。そのまま待つと、連続運転が実質的に止まり続けるため。
kv="$(jq -r --argjson l5 "$limit_5h" --argjson l7 "$limit_7d" --argjson now "$(date +%s)" '
  def valid_reset: type == "number" and . > $now and . <= $now + 8 * 86400;
  def pct: if type == "number" then ((. * 1000 | round) / 10) else null end;
  def fmt: if . == null then "" else tostring end;
  . as $i
  | [["five_hour", $l5], ["seven_day", $l7]]
  | map(. as [$name, $limit]
        | ($i.unifiedWindows[$name]? // (if $i.rateLimitType == $name then $i else {} end)) as $w
        | {name: $name, limit: $limit, pct: ($w.utilization | pct),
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
  | "decision=\($decision)",
    ($wins[] | "\(.name)_pct=\(.pct | fmt)", "\(.name)_resets_at=\(.resets | fmt)", "\(.name)_status=\(.status | fmt)"),
    "paused_by=\($over | map(.name) | join(","))",
    "resume_at=\(if $decision == "pause" then ($over | map(.resets) | max) else null end | fmt)",
    (if $reason != null then "reason=\($reason)" else empty end)
' <<<"$info")" || unknown "使用量の行を解釈できない"

value() { sed -n "s/^$1=//p" <<<"$kv" | head -n 1; }
jst() { if [[ "$1" =~ ^[0-9]+$ ]]; then TZ=Asia/Tokyo date -d "@$1" '+%Y-%m-%d %H:%M'; else echo "不明"; fi; }
describe() {
  local label=$1 name=$2 limit=$3 pct status
  pct="$(value "${name}_pct")"
  status="$(value "${name}_status")"
  human "${label}：使用率 ${pct:-不明}%（新しい作業を始める上限 ${limit}%）、状態 ${status:-不明}、リセット $(jst "$(value "${name}_resets_at")")（日本時間）"
}
describe "5時間枠" five_hour "$limit_5h"
describe "週間枠" seven_day "$limit_7d"

decision="$(value decision)"
case "$decision" in
  continue)
    human "判定：続行"
    rc=0 ;;
  pause)
    over="$(value paused_by | sed 's/five_hour/5時間枠/; s/seven_day/週間枠/; s/,/・/g')"
    human "判定：区切る（上限に達した枠：${over}。$(jst "$(value resume_at)") にリセット）"
    rc=3 ;;
  *)
    human "判定：測れない（$(value reason)）"
    rc=4 ;;
esac
if [[ "$format" == kv ]]; then
  printf '%s\n' "$kv"
fi
exit "$rc"
