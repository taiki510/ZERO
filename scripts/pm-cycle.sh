#!/usr/bin/env bash
# PMの定例サイクルを、ヘッドレスの Claude Code で1回実行する。
# 新しいプロセスとして起動するので、.claude/ の役割定義・手順書・フックがすべて読み込まれる。
# --bare は使わない（CLAUDE.md・スキル・役割定義・フックが読み込まれなくなるため）。
#
# 環境変数：
#   ZERO_PM_BUDGET_USD  1回の費用の上限（Claude Code の概算。担当の分も含む。既定 40）
#   ZERO_PM_LOG_DIR     実行結果（JSON）の保存先（既定 ~/.local/state/zero/pm-cycles）
set -uo pipefail
cd "$(dirname "$0")/.."

if ! command -v dotnet >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  export PATH="$HOME/.dotnet:$PATH"
fi

budget="${ZERO_PM_BUDGET_USD:-40}"
log_dir="${ZERO_PM_LOG_DIR:-$HOME/.local/state/zero/pm-cycles}"
mkdir -p "$log_dir"
out="$log_dir/$(date -u +%Y%m%dT%H%M%SZ).json"

status=0
claude -p "/pm-cycle" \
  --permission-mode auto \
  --permission-prompts none \
  --max-budget-usd "$budget" \
  --output-format json >"$out" || status=$?

if jq -e . "$out" >/dev/null 2>&1; then
  jq -r '"結果: \(.subtype // .type)  費用の概算: $\(.total_cost_usd // "不明")  ターン数: \(.num_turns // "不明")  所要: \(((.duration_ms // 0) / 60000) | floor)分"' "$out"
  jq -r '.result // empty' "$out"
else
  echo "実行結果をJSONとして読めませんでした（終了コード ${status}）。"
fi
echo "実行記録: $out"
exit "$status"
