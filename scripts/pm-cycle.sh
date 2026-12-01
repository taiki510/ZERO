#!/usr/bin/env bash
# PMの定例サイクルを、ヘッドレスの Claude Code で1回実行する。
# 新しいプロセスとして起動するので、.claude/ の役割定義・手順書・フックがすべて読み込まれる。
# --bare は使わない（CLAUDE.md・スキル・役割定義・フックが読み込まれなくなるため）。
#
# 環境変数：
#   ZERO_PM_BUDGET_USD  1回の使用量の上限（Claude Code がAPIの定価で換算した概算。担当の分も含む。既定 40）
#                       サブスクリプションで動かす場合、この額が請求されるわけではない（使用量の枠を消費する）
#   ZERO_PM_LOG_DIR     実行結果（JSON）の保存先（既定 ~/.local/state/zero/pm-cycles）
#   ZERO_PM_RUNNER      実行方法の名前。PMがサイクルの記録に書く（既定「ヘッドレス（scripts/pm-cycle.sh）」）
# 無人の端末では、claude setup-token で作ったトークンを ~/.config/zero/claude.env に
# CLAUDE_CODE_OAUTH_TOKEN=... の形で置くと読み込む（docs/process/host-setup.md）。
set -uo pipefail
cd "$(dirname "$0")/.." || exit 1

# PATH の末尾に足す（試験で偽の claude を PATH の先頭に置いたとき、本物が優先されないように）
for dir in "$HOME/.local/bin" "$HOME/.dotnet"; do
  if [[ -d "$dir" && ":$PATH:" != *":$dir:"* ]]; then export PATH="$PATH:$dir"; fi
done
if [[ -f "$HOME/.config/zero/claude.env" ]]; then
  set -a
  # shellcheck disable=SC1091
  . "$HOME/.config/zero/claude.env"
  set +a
fi

# 同時に2つ動かさない（前の回が長引いているときは、今回は起動しない）。
# ロックの置き場は環境変数に頼らず決める（systemd のタイマーから起動すると XDG_RUNTIME_DIR が設定されず、
# 手で起動した回と別のファイルになってしまうため）。
if command -v flock >/dev/null 2>&1; then
  mkdir -p "$HOME/.local/state/zero"
  exec 9>"$HOME/.local/state/zero/pm-cycle.lock"
  if ! flock -n 9; then
    echo "$(date '+%Y-%m-%d %H:%M') 前のサイクルが動いているため、今回は起動しません。"
    exit 0
  fi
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
# 成功か失敗かは is_error で判定する（ログイン切れでも subtype が success になることがあるため）。
result="不明"; cost="不明"; api_min="不明"
if jq -e . "$out" >/dev/null 2>&1; then
  result="$(jq -r 'if .is_error then (if (.subtype // "") == "success" or (.subtype // "") == "" then "失敗" else "失敗（\(.subtype)）" end) else "成功" end' "$out")"
  cost="$(jq -r 'if .total_cost_usd == null then "不明" else ((.total_cost_usd * 100 | round) / 100 | tostring) end' "$out")"
  api_min="$(jq -r '((.duration_api_ms // 0) / 60000) | floor' "$out")"
  echo "結果: ${result}  使用量の概算: \$${cost}  所要（実時間）: ${elapsed_min}分  API時間の合計: ${api_min}分"
  jq -r '.result // empty' "$out"
else
  result="失敗（結果を読めない、終了コード ${status}）"
  echo "実行結果をJSONとして読めませんでした（終了コード ${status}、所要 ${elapsed_min}分）。"
fi
echo "実行記録: $out"

# 使用量と所要時間を docs/status/run-costs.md に残す（PMは自分の使用量を知らないため、ここで記録する）。
# main にいて、最新にでき、手元に未プッシュのコミットがないときだけ、このファイルだけをコミットしてプッシュする。
# （git push は未プッシュのコミットを全部送り、main へのプッシュでは関門の変更検知が動かないため）
record="docs/status/run-costs.md"
if [[ "$(git branch --show-current)" != "main" ]]; then
  echo "main 以外のブランチにいるため、${record} には記録していません。"
elif ! git pull -q --ff-only origin main; then
  echo "main を最新にできなかったため、${record} には記録していません。"
elif [[ -n "$(git rev-list origin/main..HEAD)" ]]; then
  echo "手元の main に未プッシュのコミットがあるため、${record} には記録していません（巻き込んで送らないため）。"
else
  printf '| %s | %s | %s | %s | %s分 | %s分 |\n' \
    "$started_at" "$runner" "$result" "$cost" "$elapsed_min" "$api_min" >>"$record"
  if git add "$record" \
    && git commit -q -m "PMの定例サイクルの使用量と所要時間を記録する" -m "Co-Authored-By: Claude <noreply@anthropic.com>" -- "$record" \
    && git push -q origin main; then
    echo "使用量と所要時間を ${record} に記録しました。"
  else
    echo "使用量と所要時間の記録をコミット・プッシュできませんでした。"
  fi
fi

exit "$status"
