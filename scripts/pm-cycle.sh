#!/usr/bin/env bash
# PMの定例サイクルを、ヘッドレスの Claude Code で1回実行する。
# 新しいプロセスとして起動するので、.claude/ の役割定義・手順書・フックがすべて読み込まれる。
# --bare は使わない（CLAUDE.md・スキル・役割定義・フックが読み込まれなくなるため）。
#
# 環境変数：
#   ZERO_PM_BUDGET_USD  1回の費用の上限（Claude Code の概算。担当の分も含む。既定 40）
#   ZERO_PM_LOG_DIR     実行結果（JSON）の保存先（既定 ~/.local/state/zero/pm-cycles）
#   ZERO_PM_RUNNER      実行方法の名前。PMがサイクルの記録に書く（既定「ヘッドレス（scripts/pm-cycle.sh）」）
set -uo pipefail
cd "$(dirname "$0")/.."

if ! command -v dotnet >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  export PATH="$HOME/.dotnet:$PATH"
fi

budget="${ZERO_PM_BUDGET_USD:-40}"
runner="${ZERO_PM_RUNNER:-ヘッドレス（scripts/pm-cycle.sh）}"
log_dir="${ZERO_PM_LOG_DIR:-$HOME/.local/state/zero/pm-cycles}"
mkdir -p "$log_dir"
out="$log_dir/$(date -u +%Y%m%dT%H%M%SZ).json"

started_at="$(TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M')"
started=$SECONDS
status=0
claude -p "/pm-cycle 実行方法=${runner}" \
  --permission-mode auto \
  --permission-prompts none \
  --max-budget-usd "$budget" \
  --output-format json >"$out" || status=$?
elapsed_min=$(( (SECONDS - started) / 60 ))

# JSON の duration_ms は最後の応答の時間だけなので、所要時間はこのスクリプトで測る。
result="不明"; cost="不明"; api_min="不明"
if jq -e . "$out" >/dev/null 2>&1; then
  result="$(jq -r 'if .is_error then "失敗（\(.subtype // "不明")）" else "成功" end' "$out")"
  cost="$(jq -r '.total_cost_usd // "不明"' "$out")"
  api_min="$(jq -r '((.duration_api_ms // 0) / 60000) | floor' "$out")"
  echo "結果: ${result}  費用の概算: \$${cost}  所要（実時間）: ${elapsed_min}分  API時間の合計: ${api_min}分"
  jq -r '.result // empty' "$out"
else
  result="失敗（結果を読めない、終了コード ${status}）"
  echo "実行結果をJSONとして読めませんでした（終了コード ${status}、所要 ${elapsed_min}分）。"
fi
echo "実行記録: $out"

# 費用と所要時間を docs/status/run-costs.md に残す（PMは自分の費用を知らないため、ここで記録する）。
# main にいて最新にできるときだけ、このファイルだけをコミットしてプッシュする。
record="docs/status/run-costs.md"
if [[ "$(git branch --show-current)" == "main" ]] && git pull -q --ff-only origin main; then
  printf '| %s | %s | %s | %s | %s分 | %s分 |\n' \
    "$started_at" "$runner" "$result" "$cost" "$elapsed_min" "$api_min" >>"$record"
  if git add "$record" \
    && git commit -q -m "PMの定例サイクルの費用と所要時間を記録する" -m "Co-Authored-By: Claude <noreply@anthropic.com>" -- "$record" \
    && git push -q origin main; then
    echo "費用と所要時間を ${record} に記録しました。"
  else
    echo "費用と所要時間の記録をコミット・プッシュできませんでした。"
  fi
else
  echo "main 以外にいるか、main を最新にできなかったため、${record} には記録していません。"
fi

exit "$status"
