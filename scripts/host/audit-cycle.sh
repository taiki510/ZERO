#!/usr/bin/env bash
# 監視役のサイクルを1回動かす（ADR-0017）。仮想マシンの crontab から2時間ごとに呼ぶ（scripts/host/install-audit.sh）。
# 監視役は、PMの定例サイクルから独立して、開発が方針どおりに前へ進んでいるかを1日1回確かめ、結果を GitHub の
# Issue に書く。手順は .claude/skills/audit-cycle/SKILL.md。
#
# - PMの作業コピー（~/ZERO）とロックには触らない。監視役専用の作業コピー（このスクリプトがある場所。既定 ~/ZERO-audit）を
#   origin の main にそろえ、その版の手順で Claude を起動する
# - 前回の成功から ZERO_AUDIT_INTERVAL_SEC たっていなければ、何もせずに終える（呼び出しは2時間ごとなので、
#   失敗や使用量の待ちがあっても、次の呼び出しでやり直せる）
# - 使用量が上限に近いか測れなければ、何もせずに終える。監視は軽いので、上限はPMより高くする
# - Claude には、リポジトリへの書き込み（ファイルの編集、コミット、プッシュ、PRの操作）をさせない。書けるのは Issue だけ。
#   許可の一覧（.claude/settings.json）にないものは、聞かずに拒否する（--permission-mode dontAsk）
# - 3日続けて成功していなければ、オーナーに知らせる Issue を1件だけ作る（監視役そのものが止まったことに気づくため）
#
# 終了コード：0＝成功、または今回は動かす必要がない・動かせない（間隔、ロック、使用量）。1＝失敗
#
# 環境変数（~/.config/zero/pm.env に書いてもよい）：
#   ZERO_AUDIT_INTERVAL_SEC   前回の成功からの間隔（既定 72000＝20時間）
#   ZERO_AUDIT_LIMIT_5H       5時間枠の上限（%、既定 90）。pm.env に ZERO_USAGE_LIMIT_5H があれば、そちらが効く
#   ZERO_AUDIT_LIMIT_7D       週間枠の上限（%、既定 95）。同じく ZERO_USAGE_LIMIT_7D があれば、そちらが効く
#   ZERO_AUDIT_BUDGET_USD     1回の使用量の上限（APIの定価で換算した概算。既定 15）
#   ZERO_AUDIT_TIMEOUT        1回の時間の上限（timeout コマンドの書き方。既定 1h）
#   ZERO_AUDIT_ALERT_AFTER_SEC 成功していない期間がこの長さを超えたら知らせる（既定 259200＝3日）
set -uo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=scripts/host/load-env.sh
. "$repo/scripts/host/load-env.sh"
state_dir="$HOME/.local/state/zero"
mkdir -p "$state_dir/audit-runs"
# shellcheck source=scripts/host/git-guard.sh
. "$repo/scripts/host/git-guard.sh"

now_jst() { TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M'; }
log() { echo "$(now_jst) [audit] $*"; }

if [[ "$repo" == "$HOME/ZERO" ]]; then
  log "PMの作業コピー（~/ZERO）では動かしません。scripts/host/install-audit.sh で作る ~/ZERO-audit から動かしてください。"
  exit 1
fi

exec 9>"$state_dir/audit.lock"
if ! flock -n 9; then
  log "前の監視が動いているため、今回は動かしません。"
  exit 0
fi

last_file="$state_dir/audit-last-success"
interval="${ZERO_AUDIT_INTERVAL_SEC:-72000}"
alert_after="${ZERO_AUDIT_ALERT_AFTER_SEC:-259200}"
now=$(date +%s)
last="$(cat "$last_file" 2>/dev/null || true)"
[[ "$last" =~ ^[0-9]+$ ]] || last=""
if [[ -n "$last" ]] && (( now - last < interval )); then
  exit 0
fi

# 監視役が止まり続けていたら、オーナーに知らせる（同じ題の Issue が開いていれば作らない）
alert_title="【監視役】監視が3日以上動いていません"
alert_if_stalled() {
  local since="${last:-}"
  # まだ一度も成功していなければ、初めて動いた時刻から数える
  [[ -s "$state_dir/audit-first-attempt" ]] || echo "$now" >"$state_dir/audit-first-attempt"
  [[ -z "$since" ]] && since="$(cat "$state_dir/audit-first-attempt")"
  [[ "$since" =~ ^[0-9]+$ ]] || return 0
  (( now - since >= alert_after )) || return 0
  local open
  open="$(cd "$repo" && timeout 60 gh issue list --label owner-decision --state open \
    --json title --jq "map(select(.title == \"${alert_title}\")) | length" 2>/dev/null)" || return 0
  [[ "$open" == "0" ]] || return 0
  # 監視役が止まっただけなので、PMは止めない（audit-stop ではなく owner-decision で知らせる）
  (cd "$repo" && timeout 60 gh issue create --title "$alert_title" --label owner-decision --assignee taiki510 \
    --body-file - >/dev/null 2>&1) <<EOF || true
@taiki510 監視役（scripts/host/audit-cycle.sh）が、前回の成功から3日以上動いていません。

仮想マシンで \`tail -n 50 ~/.local/state/zero/audit.log\` を見て、原因を確かめてください（使用量の上限、Claude のトークンの期限、作業コピー ~/ZERO-audit の取得の失敗など）。直って監視が成功すると、監視役がこの Issue を閉じます。

PMの定例サイクルは止めていません。
EOF
}

# 作業コピーを origin の main にそろえる（監視役専用なので、手元の変更は捨てる）。
# そろえた版のこのスクリプトで起動し直す（main に取り込まれた変更が、次の呼び出しを待たずに効くように）
if [[ -z "${ZERO_AUDIT_SYNCED:-}" ]]; then
  if ! g_net fetch -q origin main || ! g checkout -q --force --detach FETCH_HEAD || ! g clean -qfdx; then
    log "作業コピー（${repo}）を origin の main にそろえられませんでした。"
    alert_if_stalled
    exit 1
  fi
  export ZERO_AUDIT_SYNCED=1
  exec 9>&-
  exec "$repo/scripts/host/audit-cycle.sh"
fi

# 使用量を確かめる。上限を超えていれば、次の呼び出しで確かめ直す
usage_text="$(ZERO_USAGE_LIMIT_5H="${ZERO_AUDIT_LIMIT_5H:-90}" ZERO_USAGE_LIMIT_7D="${ZERO_AUDIT_LIMIT_7D:-95}" \
  "$repo/scripts/usage-check.sh" 2>&1)"
case $? in
  0) ;;
  3) log "使用量が上限に近いため、今回は動かしません。"; alert_if_stalled; exit 0 ;;
  *) log "使用量を測れなかったため、今回は動かしません。"; alert_if_stalled; exit 0 ;;
esac

# 監視の材料のうち、リポジトリと GitHub からは読めないものを集めて渡す
facts_dir="$repo/.audit-facts"
mkdir -p "$facts_dir"
grep -qx '/.audit-facts/' "$repo/.git/info/exclude" 2>/dev/null || echo '/.audit-facts/' >>"$repo/.git/info/exclude"
{
  echo "# 監視の材料（scripts/host/audit-cycle.sh が $(now_jst) に集めたもの）"
  echo
  echo "## 前回の監視の成功"
  if [[ -n "$last" ]]; then TZ=Asia/Tokyo date -d "@$last" '+%Y-%m-%d %H:%M（日本時間）'; else echo "記録なし（初回）"; fi
  echo
  echo "## 使用量（今）"
  echo '```'
  echo "$usage_text"
  echo '```'
  echo
  echo "## PMの連続運転のログ（直近60行）"
  echo '```'
  journalctl -u zero-pm-loop.service -n 60 --no-pager -o short-iso 2>&1 | tail -n 60
  echo '```'
  echo
  echo "## 従量課金のAPIキーの設定が書かれたファイル（名前だけ。空なら見つからない）"
  echo '```'
  grep -lE '^[[:space:]]*(export[[:space:]]+)?(ANTHROPIC_API_KEY|ANTHROPIC_AUTH_TOKEN)=|apiKeyHelper' \
    "$HOME"/.config/zero/*.env "$HOME/.bashrc" "$HOME/.profile" "$HOME/.claude/settings.json" 2>/dev/null || true
  echo '```'
} >"$facts_dir/facts.md"

budget="${ZERO_AUDIT_BUDGET_USD:-15}"
out="$state_dir/audit-runs/$(date -u +%Y%m%dT%H%M%SZ).json"
# Claude に書き込みをさせない。Issue の作成・コメント・ラベル・クローズ（gh issue）と、読み取りだけを使わせる
deny=(
  Edit Write NotebookEdit Agent WebFetch WebSearch
  "Bash(git push *)" "Bash(git commit *)"
  "Bash(gh pr merge *)" "Bash(gh pr edit *)" "Bash(gh pr close *)" "Bash(gh pr reopen *)" "Bash(gh pr create *)"
  "Bash(gh pr review *)" "Bash(gh pr ready *)" "Bash(gh pr comment *)" "Bash(gh pr checkout *)"
  "Bash(gh api *)" "Bash(gh run rerun *)" "Bash(gh run cancel *)" "Bash(gh issue delete *)" "Bash(gh issue transfer *)"
  "Bash(gh label delete *)" "Bash(gh label edit *)"
  "Bash(docker *)" "Bash(dotnet *)" "Bash(npm *)" "Bash(scripts/*)" "Bash(./scripts/*)"
)
log "監視を始めます。"
status=0
# ロックのファイル記述子（9）は Claude に渡さない（scripts/pm-cycle.sh と同じ理由）
(cd "$repo" && timeout --kill-after=5m "${ZERO_AUDIT_TIMEOUT:-1h}" \
  claude -p "/audit-cycle 材料=.audit-facts/facts.md" \
    --permission-mode dontAsk \
    --permission-prompts none \
    --max-budget-usd "$budget" \
    --output-format json \
    --disallowedTools "${deny[@]}" </dev/null >"$out" 9>&-) || status=$?

if (( status == 0 )) && jq -e '.is_error == false' "$out" >/dev/null 2>&1; then
  date +%s >"$last_file"
  log "監視が終わりました（使用量の概算 \$$(jq -r '.total_cost_usd // "不明"' "$out")）。記録：${out}"
  jq -r '.result // empty' "$out" | tail -n 20
  # 監視役が止まっていた知らせが開いていれば閉じる
  (cd "$repo" && timeout 60 gh issue list --label owner-decision --state open \
    --json number,title --jq "map(select(.title == \"${alert_title}\")) | .[].number" 2>/dev/null) \
    | while read -r n; do
        [[ "$n" =~ ^[0-9]+$ ]] && (cd "$repo" && timeout 60 gh issue close "$n" --comment "監視が成功したので閉じます。" >/dev/null 2>&1)
      done
  exit 0
fi
log "監視が失敗しました（終了コード ${status}）。記録：${out}"
alert_if_stalled
exit 1
