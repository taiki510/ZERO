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
#   使わせるものは下の許可の一覧で数え、それ以外は聞かずに拒否する（--permission-mode dontAsk）。git の履歴などは、
#   このスクリプトが材料（.audit-facts/facts.md）に書き出して渡す
# - 3日続けて成功していなければ、オーナーに知らせる Issue を1件だけ作る（監視役そのものが止まったことに気づくため）
# - 監視の後に、オーナーの作業が要る Issue（audit-stop・owner-decision）を ntfy で知らせる（scripts/host/owner-notify.sh。#176）
# - 起動のたびに（監視の間隔とは別に）、連続運転が動いた記録（心拍）が途絶えていないかを見て、途絶えていれば ntfy で
#   知らせる（scripts/host/stall-watch.sh。#277。連続運転のプロセスが止まると、連続運転の中からは知らせられないため）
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
# shellcheck source=scripts/host/owner-notify.sh
. "$repo/scripts/host/owner-notify.sh"
# shellcheck source=scripts/host/stall-watch.sh
. "$repo/scripts/host/stall-watch.sh"

now_jst() { TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M'; }
log() { echo "$(now_jst) [audit] $*"; }

if [[ "$(cd "$repo" && pwd -P)" == "$(realpath -m "$HOME/ZERO")" ]]; then
  log "PMの作業コピー（~/ZERO）では動かしません。scripts/host/install-audit.sh で作る ~/ZERO-audit から動かしてください。"
  exit 1
fi

exec 9>"$state_dir/audit.lock"
if ! flock -n 9; then
  log "前の監視が動いているため、今回は動かしません。"
  exit 0
fi

# 連続運転が動いた記録が途絶えていないか（#277）。監視の間隔を待たずに、起動のたびに見る
if [[ "${ZERO_AUDIT_EXTERNAL_WAKE:-0}" == 1 ]]; then
  # shellcheck source=scripts/host/watch-wake-hosts.sh
  . "$repo/scripts/host/watch-wake-hosts.sh"
  watch_wake_hosts
else
  stall_watch external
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
if [[ -e "$zero_runtime_config" ]]; then
  export ZERO_CLAUDE_RUNTIME="${ZERO_AUDIT_CLAUDE_RUNTIME:-}"
  if ! zero_runtime_known "$ZERO_CLAUDE_RUNTIME"; then
    log "監視役の Claude Code の実行先を確かめられません。"
    alert_if_stalled
    exit 1
  fi
fi
usage_text="$(ZERO_USAGE_LIMIT_5H="${ZERO_AUDIT_LIMIT_5H:-90}" ZERO_USAGE_LIMIT_7D="${ZERO_AUDIT_LIMIT_7D:-95}" \
  "$repo/scripts/usage-check.sh" --audit 2>&1)"
case $? in
  0) ;;
  3) log "使用量が上限に近いため、今回は動かしません。"; alert_if_stalled; exit 0 ;;
  6) log "$usage_text"; exit 0 ;;
  *) log "使用量を測れなかったため、今回は動かしません。"; alert_if_stalled; exit 0 ;;
esac

# 監視の材料のうち、監視役が自分では読めないもの（git の履歴、連続運転のログ、設定ファイル）を集めて渡す。
# 監視役には git を使わせない（git のオプションや別名で、任意のコマンドやプッシュを動かせるため）
facts_dir="$repo/.audit-facts"
since="${last:-$(( now - 3 * 86400 ))}"
billing_re='ANTHROPIC_API_KEY|ANTHROPIC_AUTH_TOKEN|ANTHROPIC_BASE_URL|CLAUDE_CODE_USE_BEDROCK|CLAUDE_CODE_USE_VERTEX|CLAUDE_CODE_USE_FOUNDRY|apiKeyHelper|primaryApiKey'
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
  echo "## main の履歴（$(TZ=Asia/Tokyo date -d "@$since" '+%Y-%m-%d %H:%M') 以降。新しい順。長ければ500行で切る）"
  echo '```'
  TZ=Asia/Tokyo g log --since="@$since" --no-ext-diff --no-textconv --stat=120,60 \
    --format='%n%h %ad %an%n    %s' --date=format-local:'%m-%d %H:%M' HEAD 2>&1 | head -n 500
  echo '```'
  echo
  echo "## PMの連続運転のログ（直近60行）"
  echo '```'
  journalctl -u zero-pm-loop.service -n 60 --no-pager -o short-iso 2>&1 | tail -n 60
  echo '```'
  echo
  echo "## 従量課金の経路の設定が書かれたファイル（名前だけ。空なら見つからない）"
  echo "（APIキー、別の接続先、Bedrock・Vertex。settings.json の env に書かれたものは load-env.sh では消せない）"
  echo '```'
  grep -lE "$billing_re" "$HOME"/.config/zero/*.env "$HOME/.bashrc" "$HOME/.profile" "$HOME/.claude.json" \
    "$HOME/.claude/settings.json" "$HOME/.claude/settings.local.json" \
    "$HOME/ZERO/.claude/settings.local.json" 2>/dev/null || true
  env | grep -oE "^(${billing_re})=" | sed 's/^/環境変数：/' || true
  echo '```'
} >"$facts_dir/facts.md"

budget="${ZERO_AUDIT_BUDGET_USD:-15}"
out="$state_dir/audit-runs/$(date -u +%Y%m%dT%H%M%SZ).json"
# 監視役に使わせるものは、許可の一覧で数える（拒否の一覧では、書き方を変えれば外せるため。#127 のレビュー）。
# - プロジェクトや利用者の設定（.claude/settings.json の広い許可、フック）は読み込まない（--setting-sources に何も渡さない）
# - 許可の一覧にないものは、聞かずに拒否する（--permission-mode dontAsk）。git・gh の直接の呼び出し・ファイルの編集・
#   担当の起動・ウェブは使えない
# - gh は scripts/host/audit-gh.sh を通してだけ使わせる。台本が引数の並びで確かめ、GitHub の読み取りと Issue の作成・
#   コメント・クローズ・再オープンだけを通し、対象を ZERO に固定する（番号の代わりの URL を拒み、Issue への書き込みは
#   PR でないことを確かめる）。オプションはサブコマンドごとに許す一覧で確かめる
#   （-Rowner/repo・-F/path のように値を続けて書く形は、Claude Code の文字列の一致では拒めないため。PR #127 のレビュー）
# - ファイルの読み取りは作業コピーの中だけ。認証情報の置き場所と .git も拒否する
# 手順は、設定を読み込まないのでスキルとしては呼ばず、本文をそのまま渡す
allow=(
  "Read(./**)" "Grep(./**)" "Glob(./**)"
  "Bash(scripts/host/audit-gh.sh *)"
)
deny=(
  Edit Write NotebookEdit
  "Read(~/.config/**)" "Read(~/.claude/**)" "Read(~/.claude.json)" "Read(~/.ssh/**)" "Read(~/.local/**)"
  "Read(~/.gitconfig)" "Read(~/ZERO/**)" "Read(./.git/**)"
)
skill="$repo/.claude/skills/audit-cycle/SKILL.md"
prompt="$(awk 'n >= 2 { print; next } /^---$/ { n++ }' "$skill")"
if [[ -z "$prompt" ]]; then
  log "手順（${skill}）を読めませんでした。"
  alert_if_stalled
  exit 1
fi
# 上位のモデルで動かす（#138）。設定を読み込まないので、指定しないと既定のモデルになり、初回の監視は浅かった
model_args=(--model opus)
# 接続先などが出うるので、監視役が読める作業コピーの中には置かない
err="$state_dir/audit-stderr.txt"
run_claude() {
  # ロックのファイル記述子（9）は Claude に渡さない（scripts/pm-cycle.sh と同じ理由）
  (cd "$repo" && zero_claude timeout --kill-after=5m "${ZERO_AUDIT_TIMEOUT:-1h}" \
    claude -p "$prompt" "${model_args[@]}" \
      --setting-sources "" \
      --permission-mode dontAsk \
      --permission-prompts none \
      --max-budget-usd "$budget" \
      --output-format json \
      --allowedTools "${allow[@]}" \
      --disallowedTools "${deny[@]}" </dev/null >"$out" 2>"$err" 9>&-)
  status=$?
  cat "$err" >&2
}
log "監視を始めます。"
run_claude
# 実行 VM の中継プログラム（claude-transport.py）は管理者が入れ直すまで古いままで、古い版は監視役の --model を断る。
# 監視を止めないよう、引数の照合で断られたとき（Claude は起動していない）だけ、モデルの指定なしで1回やり直す。
# #1232 より前の版は、断った場所を出さない。送る側（この作業コピーの版）は必ず場所を出すので、場所のない行は古い受け側のもの
# で、その版の ValueError はどれも Claude の起動より前に出る。別の理由なら、2回目も断られて失敗になる
if (( status == 125 )) \
  && grep -qE '^Claude transport failed \(ValueError\)( in receive-launch at claude_args:[0-9]+)?\.$' "$err"; then
  log "実行 VM の中継プログラムが監視役のモデルの指定を断りました（版が古い）。モデルの指定なしでやり直します。"
  {
    echo
    echo "## 監視役のモデル"
    echo "モデルの指定なしで動いている（実行 VM の claude-transport.py が古い。管理者が入れ直すと opus で動く。#138）"
  } >>"$facts_dir/facts.md"
  model_args=()
  run_claude
fi

# 監視役が緊急停止（audit-stop）や判断待ちの Issue を作っていれば、すぐにオーナーに知らせる（#176）。連続運転と同じ
# 仕組み（scripts/host/owner-notify.sh）と同じ送った記録を使うので、重ねて送らない。PR の判定は連続運転に任せる
owner_notify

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
