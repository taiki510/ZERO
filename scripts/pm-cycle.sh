#!/usr/bin/env bash
# PMの定例サイクルを、ヘッドレスの Claude Code で1回実行する。続けて回すときは scripts/pm-loop.sh から呼ぶ（ADR-0011）。
# 新しいプロセスとして起動するので、.claude/ の役割定義・手順書・フックがすべて読み込まれる。
# --bare は使わない（CLAUDE.md・スキル・役割定義・フックが読み込まれなくなるため）。
#
# Claude を起動する前に、運転設定（docs/status/STATUS.md）、監視役の緊急停止（ADR-0017）、使用量
# （scripts/usage-check.sh）を確かめ、停止中や使用量の上限が近いときは起動しない。
#
# 終了コード（scripts/pm-loop.sh が、次の周までの待ち方を決めるのに使う）：
#   0   サイクルが成功し、PMが「次の周をすぐ始めてよい」とした（NEXT_CYCLE=continue）
#   1   サイクルが失敗した（Claude Code の異常終了、時間切れ、結果を読めない、is_error）。
#       作業コピーが main 以外のブランチにあるか、変更が残っているため起動しなかったときも 1。
#       手元の main に、origin/main にない、PMの書きかけの場所の外を変えるコミットがあるため起動しなかったときも 1。
#       git の設定か origin の宛先が、連続運転の記録した基準から変わっていたため起動しなかったときも 1（#94）
#   10  サイクルは成功したが、PMが「今は進められる作業がない」とした（NEXT_CYCLE=idle、または書かれていない）
#   11  運転設定が「停止」のため、Claude を起動しなかった
#   12  使用量が上限に近い（区切る）ため、起動しなかった。判定の詳細は ~/.local/state/zero/usage-check.kv
#   13  使用量を測れなかったため、起動しなかった
#   14  前のサイクルが動いているため、起動しなかった
#   15  監視役の緊急停止（ラベル audit-stop の開いた Issue）があるため、起動しなかった（ADR-0017）
#   16  運転設定を確かめられないため、起動しなかった（#169。main を最新にできず、origin にも尋ねられない、
#       STATUS.md に運転設定の行がない、など。手元の古い運転設定では判断しない）
#   17  上限に達したか休止中の実行先の担当を処理してから、起動先を選び直す
#   18  登録済みの実行先がすべて休止中
#
# 環境変数（~/.config/zero/pm.env に書いてもよい）：
#   ZERO_PM_BUDGET_USD  1回の使用量の上限（Claude Code がAPIの定価で換算した概算。既定 40。scripts/agents.sh で
#                       別のプロセスとして起動した担当の分は含まない。担当ごとの上限は scripts/agents.sh を参照）
#                       サブスクリプションで動かす場合、この額が請求されるわけではない（使用量の枠を消費する）
#   ZERO_PM_TIMEOUT     1回の時間の上限（timeout コマンドの書き方。既定 3h）。超えたら止めて失敗とする
#   ZERO_PM_LOG_DIR     実行結果（JSON）の保存先（既定 ~/.local/state/zero/pm-cycles）
#   ZERO_PM_RUNNER      実行方法の名前。PMがサイクルの記録に書く（既定「ヘッドレス（scripts/pm-cycle.sh）」）
#   ZERO_PM_RECOVERED   前の周の書きかけの退避先。scripts/pm-loop.sh が設定し、PMに「退避=<パス>」で渡す
#   ZERO_PM_WAKE        担当の見張りがPMを起こした理由のファイル（~/.local/state/zero/pm-wake.txt）。scripts/pm-loop.sh が
#                       設定し、PMに「起こした理由=<パス>」で渡す（#311）
#   使用量の上限は scripts/usage-check.sh を参照
# 無人の端末では、claude setup-token で作ったトークンを ~/.config/zero/claude.env に
# CLAUDE_CODE_OAUTH_TOKEN=... の形で置くと読み込む（docs/process/host-setup.md）。
set -uo pipefail
cd "$(dirname "$0")/.." || exit 1
# shellcheck source=scripts/host/load-env.sh
. scripts/host/load-env.sh

now_jst() { TZ=Asia/Tokyo date '+%Y-%m-%d %H:%M'; }
# 状態の置き場は環境変数に頼らず決める（systemd から起動すると XDG_RUNTIME_DIR が設定されず、
# 手で起動した回と別のファイルになってしまうため）。
state_dir="$HOME/.local/state/zero"
mkdir -p "$state_dir"
repo="$(pwd)"
# PMの書きかけの場所（docs/status/、docs/process/lessons.md。scripts/pm-loop.sh と同じ）
pm_wip_re='^(docs/status/|docs/process/lessons\.md$)'
# このスクリプトが行う git の操作（pull・add・commit・push と確認）は g で行い、git のフック・fsmonitor・
# 署名のコマンドを動かさない（#38）。git の設定（.git/config とその読み込み先、利用者の設定）と origin の
# 宛先が、連続運転の記録した基準から変わっていたら、作業コピーに対する git の操作をせずに止める（#94）。
# どちらも scripts/host/git-guard.sh（scripts/pm-loop.sh と共通。範囲は ADR-0011）。
# （Claude と担当がセッションの中で行う git の操作は、ふつうの設定のまま）
# shellcheck source=scripts/host/git-guard.sh
. scripts/host/git-guard.sh
# 作業コピーが、変更のない main か
on_clean_main() { [[ "$(g branch --show-current)" == "main" && -z "$(g status --porcelain)" ]]; }
# 手元の main の、origin の main にない変更（共通の祖先からの差分）が、PMの書きかけの場所の下だけか（#38）。
# 確かめられなければ偽。場所の外を変えるコミットはレビュー前の中身なので、その上で Claude もスクリプトも動かさない。
# 比べる相手は、scripts/pm-loop.sh が git ls-remote で確かめて渡したハッシュ（ZERO_LOOP_ORIGIN_MAIN）。
# 渡されていなければ（手で起動したとき）、ここで同じように確かめる。手元の refs/remotes/origin/main は
# セッションから書き換えられるので使わない（#94）
local_commits_ok() { guard_local_commits "$trusted_origin"; }

# 同時に2つ動かさない（前の回が長引いているときは、今回は起動しない）。
if command -v flock >/dev/null 2>&1; then
  exec 9>"$state_dir/pm-cycle.lock"
  if ! flock -n 9; then
    echo "$(now_jst) 前のサイクルが動いているため、今回は起動しません。"
    exit 14
  fi
fi

# 作業コピーが変更のない main のときだけ起動する。ほかのブランチや手元の変更には、レビュー前の
# .claude/ の設定・フック・役割定義が含まれうるため（無人の --permission-mode auto で読み込まれてしまう）。
if ! git_config_ok; then
  echo "$(now_jst) ${guard_reason}。Claude を起動しません。"
  exit 1
fi
[[ -n "$guard_note" ]] && echo "$(now_jst) ${guard_note}"
if ! on_clean_main; then
  echo "$(now_jst) 作業コピーが main 以外のブランチにあるか、変更が残っているため、Claude を起動しません（git status で確かめ、人が直してください）。"
  exit 1
fi
if [[ "${ZERO_LOOP_ORIGIN_MAIN:-}" =~ $guard_hash_re ]] && g cat-file -e "${ZERO_LOOP_ORIGIN_MAIN}^{commit}" 2>/dev/null; then
  trusted_origin="$ZERO_LOOP_ORIGIN_MAIN"
elif ! fetch_trusted_origin; then
  echo "$(now_jst) ${guard_reason}ため、Claude を起動しません。"
  exit 1
fi
if ! local_commits_ok; then
  echo "$(now_jst) 手元の main に、origin/main にない、PMの書きかけの場所の外を変えるコミットがあるか、それを確かめられないため、Claude を起動しません（git log origin/main..HEAD で確かめ、人が直してください）。"
  exit 1
fi

# 運転設定を確かめる。オーナーが GitHub 上で「停止」に書き換えた場合に気づけるよう、先に main を最新にする。
# 最新にできなければ、手元の古い運転設定では判断しない（#169。手元の「稼働中」は、オーナーが送った「停止」より
# 古いかもしれないため）。
#   - 手元の main が origin とずれている（fast-forward できない）が、origin には今尋ねられた：origin の main の
#     版の運転設定で判断する（手元の main にある、PMの書きかけの場所の下だけを変えるコミットは、そのPMが直す）
#   - origin に届かない：起動しない側に倒す（終了コード 16）。scripts/pm-loop.sh が少し待ってから確かめ直すので、
#     ネットワークの一時の不調で止まり続けはしない。続けば起動できない状態として知らせる
status_file="docs/status/STATUS.md"
if g pull -q --ff-only origin main; then
  status_text="$(cat "$status_file" 2>/dev/null)"
elif fetch_trusted_origin && (( trusted_origin_fresh )) && guard_local_commits "$trusted_origin" \
    && status_text="$(g show "${trusted_origin}:${status_file}" 2>/dev/null)"; then
  echo "$(now_jst) 手元の main が origin とずれていて最新にできないため、origin の main（${trusted_origin:0:12}）の運転設定で判断します。"
else
  echo "$(now_jst) main を最新にできず（origin に届かないか、手元の main を確かめられない）、運転設定を確かめられないため、Claude を起動しません（git -C ${repo} status と git -C ${repo} log origin/main..HEAD で確かめられます）。"
  exit 16
fi
# 「- 運転：稼働中（…）」の行の、括弧より前だけを見る（括弧の中の説明にも「停止」の語があるため）。
# 行が見つからなければ、運転設定を確かめられないとして起動しない
operation="$(grep -m 1 '^- 運転：' <<<"$status_text")"
if [[ -z "$operation" ]]; then
  echo "$(now_jst) ${status_file} に運転設定の行（「- 運転：」）が見つからないため、Claude を起動しません。"
  exit 16
fi
operation="${operation#- 運転：}"
operation="${operation%%（*}"
if [[ "$operation" == *停止* ]]; then
  echo "$(now_jst) 運転設定が「停止」のため、Claude を起動しません。"
  exit 11
fi

# 監視役の緊急停止（ラベル audit-stop の開いた Issue）があれば起動しない（ADR-0017）。
# GitHub に問い合わせられないときは、止めずに続ける（PMも GitHub を使えないので、周は進まず失敗で待つことになる）
audit_stop="$(timeout 60 gh issue list --label audit-stop --state open --json number --jq 'map(.number) | join(",")' 2>/dev/null)"
if [[ "$audit_stop" =~ ^[0-9]+(,[0-9]+)*$ ]]; then
  echo "$(now_jst) 監視役の緊急停止（#${audit_stop//,/、#}）が開いているため、Claude を起動しません。"
  exit 15
fi

# 作業 VM の残りもの（止められた試験の DB、使っていないボリューム、古いビルドのキャッシュ）を、1時間に1回、裏で片付ける（#812）。
# 何を消すか・何に触れないかは scripts/host/cleanup-leftovers.sh。ここまでで作業コピーがレビューを経た main であることを確かめている。
# 周を待たせないよう裏で動かし、周の排他のロック（記述子9）は渡さない（渡すと、片付けが終わるまで次の周が起動できない）。
# 止めるときは ZERO_CLEANUP_LEFTOVERS=0（~/.config/zero/pm.env）。記録は ~/.local/state/zero/cleanup-leftovers.log
cleanup_stamp="$state_dir/cleanup-leftovers.stamp"
if [[ "${ZERO_CLEANUP_LEFTOVERS:-1}" != 0 && -x scripts/host/cleanup-leftovers.sh ]] &&
    { [[ ! -e "$cleanup_stamp" ]] || (( $(date +%s) - $(stat -c %Y "$cleanup_stamp" 2>/dev/null || echo 0) >= 3600 )); }; then
  touch "$cleanup_stamp"
  # 記録は1MBを超えたら1つ前の分だけ残す（一覧が長いので、ためすぎない）
  if (( $(stat -c %s "$state_dir/cleanup-leftovers.log" 2>/dev/null || echo 0) > 1048576 )); then
    mv -f "$state_dir/cleanup-leftovers.log" "$state_dir/cleanup-leftovers.log.1"
  fi
  setsid -f timeout 1800 scripts/host/cleanup-leftovers.sh --apply </dev/null >>"$state_dir/cleanup-leftovers.log" 2>&1 9>&-
fi

# 使用量を確かめる。判定の詳細は、scripts/pm-loop.sh が待つ時間を決めるのに使う。
if [[ -e "$zero_runtime_config" ]]; then
  # shellcheck source=scripts/host/agent-status.sh
  . scripts/host/agent-status.sh
  zero_selected_usage=""
  zero_runtime_select "$repo/scripts/usage-check.sh" zero_runtime_has_pending_action
  usage_rc=$?
  usage_kv="$zero_selected_usage"
  if (( usage_rc == 0 )); then
    runtime_tmp="$(mktemp "$zero_runtime_state.XXXXXX")" || exit 13
    if ! printf '%s\n' "$ZERO_CLAUDE_RUNTIME" >"$runtime_tmp" ||
        ! mv -f -- "$runtime_tmp" "$zero_runtime_state"; then
      rm -f -- "$runtime_tmp"
      exit 13
    fi
  else
    rm -f -- "$zero_runtime_state"
  fi
else
  usage_kv="$(scripts/usage-check.sh --kv)"
  usage_rc=$?
fi
printf '%s\n' "$usage_kv" >"$state_dir/usage-check.kv"
case "$usage_rc" in
  0) ;;
  3) echo "$(now_jst) 使用量が上限に近いため、Claude を起動しません。"; exit 12 ;;
  5) echo "$(now_jst) 使用量または休止設定に従って担当を区切るか止めてから、次の周を起動します。"; exit 17 ;;
  6) echo "$(now_jst) 登録済みの実行先がすべて休止中のため、Claude を起動しません。"; exit 18 ;;
  *) echo "$(now_jst) 使用量を測れなかったため、Claude を起動しません。"; exit 13 ;;
esac
kv_value() { sed -n "s/^$2=//p" <<<"$1" | head -n 1; }
pct_text() { local v; v="$(kv_value "$1" "$2")"; echo "${v:-不明}%"; }
start_5h="$(pct_text "$usage_kv" five_hour_pct)"
start_7d="$(pct_text "$usage_kv" seven_day_pct)"

budget="${ZERO_PM_BUDGET_USD:-40}"
cycle_timeout="${ZERO_PM_TIMEOUT:-3h}"
# PMのモデルと考える深さ（オーナー判断 2026-12-16）。PMは周の数が多く、Opus では1周の費用が Sonnet の数倍になって週間枠を
# 使い切るため、Sonnet の high にする。作業 VM の pm.env の古い値（ZERO_PM_MODEL）で変わらないよう、ここで決める
model_args=(--model sonnet --effort high)
runner="${ZERO_PM_RUNNER:-ヘッドレス（scripts/pm-cycle.sh）}"
# 連続運転が前の周の書きかけを退避していたら、その場所をPMに知らせる（scripts/pm-loop.sh が設定する）。
# PMへの指示に混ざるので、パスとして普通の文字だけのときに限る
prompt="/pm-cycle 実行方法=${runner}"
# コメントや本文の下書きの置き場。専用の実行環境の PM は /tmp に書けず、作業コピーの中に置いた下書きが「変更のない main」を
# 崩して次の周から起動できなくなった（2026-12-15 の9周目）。git が無視する artifacts/ の下に決める
prompt+=" 下書きの置き場=artifacts/pm-tmp/（作業コピーのほかの場所に下書きを残すと、次の周が起動できない）"
if [[ "${ZERO_PM_RECOVERED:-}" =~ ^/[A-Za-z0-9_./-]+$ ]]; then
  prompt+=" 退避=${ZERO_PM_RECOVERED}"
fi
# 連続運転の担当の見張りがPMを起こした理由（scripts/pm-loop.sh が設定する。#311）。渡すのはパスだけ。中身は担当にも
# 書けるので、PMは手がかりとして読み、scripts/agents.sh list・show と GitHub で確かめてから手を打つ。
# ファイルは作業フォルダの外にあり、PMのファイルの道具からは読めないので、PMは scripts/agents.sh wake で読む（#798）。
# 読み方も指示に書く。専用の実行環境の手順書は、レビュー済みの版の写しで、main を取り込んでも自動では新しくならないため
if [[ "${ZERO_PM_WAKE:-}" =~ ^/[A-Za-z0-9_./-]+$ && -f "${ZERO_PM_WAKE}" ]]; then
  prompt+=" 起こした理由=${ZERO_PM_WAKE}（読み方：scripts/agents.sh wake）"
fi
log_dir="${ZERO_PM_LOG_DIR:-$state_dir/pm-cycles}"
mkdir -p "$log_dir"
out="$log_dir/$(date -u +%Y%m%dT%H%M%SZ).json"

started_at="$(now_jst)"
started=$SECONDS
status=0
# ロックのファイル記述子（9）は Claude に渡さない。Claude が残した子プロセスがロックを持ち続けると、
# 以後のサイクルが「前のサイクルが動いている」と見なされて起動しなくなるため。
# Claude のトークンは環境変数ではなく、zero_claude がパイプから渡す（#149。scripts/host/load-env.sh）。
# ZERO_PM_CYCLE=1 は、PMの周であることの印。この周では Agent ツールで担当を起動させず（.claude/hooks/guard-pm-agent.sh）、
# 担当は scripts/agents.sh で周から切り離して起動させる（ADR-0025）。
export ZERO_PM_CYCLE=1
zero_claude timeout --kill-after=5m "$cycle_timeout" \
  claude -p "$prompt" \
    --permission-mode auto \
    --permission-prompts none \
    "${model_args[@]}" \
    --max-budget-usd "$budget" \
    --output-format json </dev/null >"$out" 9>&- || status=$?
unset ZERO_PM_CYCLE
elapsed_min=$(( (SECONDS - started) / 60 ))

# JSON の duration_ms は最後の応答の時間だけなので、所要時間はこのスクリプトで測る。
# 成功か失敗かは is_error で判定する（ログイン切れでも subtype が success になることがあるため）。
result="不明"; cost="不明"; api_min="不明"; next=""
if (( status == 124 || status == 137 )); then
  result="失敗（時間の上限 ${cycle_timeout} を超えた）"
  echo "時間の上限（${cycle_timeout}）を超えたため、止めました（所要 ${elapsed_min}分）。"
elif jq -e . "$out" >/dev/null 2>&1; then
  result="$(jq -r 'if .is_error then (if (.subtype // "") == "success" or (.subtype // "") == "" then "失敗" else "失敗（\(.subtype)）" end) else "成功" end' "$out")"
  cost="$(jq -r 'if .total_cost_usd == null then "不明" else ((.total_cost_usd * 100 | round) / 100 | tostring) end' "$out")"
  api_min="$(jq -r '((.duration_api_ms // 0) / 60000) | floor' "$out")"
  echo "結果: ${result}  使用量の概算: \$${cost}  所要（実時間）: ${elapsed_min}分  API時間の合計: ${api_min}分"
  jq -r '.result // empty' "$out"
  # PMは最終出力の最後に NEXT_CYCLE=continue か NEXT_CYCLE=idle を書く（.claude/skills/pm-cycle/SKILL.md）
  next="$(jq -r '.result // ""' "$out" | grep -oE 'NEXT_CYCLE=(continue|idle)' | tail -n 1 | cut -d= -f2)"
else
  result="失敗（結果を読めない、終了コード ${status}）"
  echo "実行結果をJSONとして読めませんでした（終了コード ${status}、所要 ${elapsed_min}分）。"
fi
if (( status != 0 )) && [[ "$result" == "成功" ]]; then
  result="失敗（終了コード ${status}）"
fi
echo "実行記録: $out"

# 終わった時点の使用量も記録する（上限の既定値を、実際の消費量から見直せるようにするため）。
# PMがほかのブランチに切り替えたまま終わった場合は、そのブランチのスクリプトを動かさないよう、測らない。
# セッションが git の設定を書き換えていたら、作業コピーに対する git の操作もしない（#94）。
# 比べる相手の origin の main は、ここで尋ね直す（PMが周の中でPRを取り込み、手元の main を進めるため。
# 周の初めのハッシュと比べると、取り込んだPRの変更を未レビューと見誤る）。尋ねられなければ、
# 記録したハッシュ（周の初めのもの）と比べるので、取り込みがあれば測らない側に倒れる。
end_kv=""
config_changed=0
git_config_ok || config_changed=1
if (( ! config_changed )) && on_clean_main && fetch_trusted_origin && local_commits_ok; then
  end_kv="$(scripts/usage-check.sh --kv)"
else
  echo "git の設定が基準から変わったか、作業コピーが変更のない main ではないか、手元のコミットを確かめられないため、終了時の使用量は測りません。"
fi
end_5h="$(pct_text "$end_kv" five_hour_pct)"
end_7d="$(pct_text "$end_kv" seven_day_pct)"

# 使用量と所要時間を docs/status/run-costs.md に残す（PMは自分の使用量を知らないため、ここで記録する）。
# 変更のない main にいて、最新にでき、手元に未プッシュのコミットがないときだけ、このファイルだけをコミットして
# プッシュする（git push は未プッシュのコミットを全部送り、main へのプッシュでは関門の変更検知が動かないため）。
# 送れなかったら（最新にしてから送るまでの間に、オーナーが「停止」を送るなどで origin が進んだ、など）、記録の
# コミットを取り消して手元の main を元に戻し、最新にし直してから記録をやり直す（#169）。やり直しても送れなければ、
# コミットを取り消したまま終える。手元の main に送れなかったコミットを残すと、次の周の pull --ff-only が失敗し、
# 運転設定を読めなくなるため。
# 取り消すのは、このスクリプトが作った記録のコミットと、その記録のファイルだけ（reset --keep。記録を書く前に
# 確かめた「変更のない main」から、送るまでの間に、ほかのプロセスや人が追跡中のファイルを書き換えていても、
# その変更は消さずに残す。記録のファイル自体が書き換えられていれば、取り消しを中止する。どちらも、人が直す扱いにする）。
# やり直すたびに、git の設定・変更のない main・未プッシュのコミットがないことを確かめ直す（待っている間に、
# 残ったプロセスが手元の main にコミットを足しても、それを記録と一緒に main へ直接送らないため）
record="docs/status/run-costs.md"
record_tries="${ZERO_PM_RECORD_TRIES:-3}"
[[ "$record_tries" =~ ^[1-9][0-9]*$ ]] || record_tries=3
record_line="$(printf '| %s | %s | %s | %s | %s分 | %s分 | %s→%s | %s→%s |' \
  "$started_at" "$runner" "$result" "$cost" "$elapsed_min" "$api_min" \
  "$start_5h" "$end_5h" "$start_7d" "$end_7d")"
# 記録を1回試す。main を最新にした直後に呼ぶ。
#   0  送れた
#   1  送れなかったので、記録のコミットを取り消して元の HEAD に戻した（やり直せる）
#   2  戻せなかったか、作業コピーが変更のない main でない（人が直す）
#   3  確かめ直しで、記録を送ってよい状態でなくなった（git の設定が変わったか、未プッシュのコミットがある）。
#      何も書かずに終える。理由は record_reason に入れる
#   4  記録の行が、試す前より増えて origin の main にある（前の回の push が、手元では失敗と返ったが origin には
#      届いていた）
record_reason=""
record_once() {
  local before
  record_reason=""
  if ! git_config_ok; then
    record_reason="git の設定が基準から変わったため（${guard_reason}）"
    return 3
  fi
  on_clean_main || return 2
  before="$(g rev-parse --verify -q HEAD)" || return 2
  if [[ -n "$(g rev-list origin/main..HEAD)" ]]; then
    record_reason="手元の main に未プッシュのコミットがあるため（巻き込んで送らないため）"
    return 3
  fi
  # 同じ分に始めた周は同じ行になるため、行があるかではなく、記録を試す前より行が増えたかで見る
  (( $(grep -cxF -- "$record_line" "$record" 2>/dev/null) > record_base )) && return 4
  printf '%s\n' "$record_line" >>"$record"
  if g add "$record" \
    && g commit -q -m "PMの定例サイクルの使用量と所要時間を記録する" -m "Co-Authored-By: Claude <noreply@anthropic.com>" -- "$record"; then
    # 送るのは、記録のファイルだけを変える、記録のコミット1つだけ。ほかのコミットが重なっていたら、送らず、
    # 取り消しもしない（そのコミットを消さないため。人が直す）
    if [[ "$(g rev-list --count "${before}..HEAD")" != "1" \
        || "$(g diff --no-ext-diff --no-textconv --name-only "$before" HEAD)" != "$record" ]]; then
      return 2
    fi
    g push -q origin main && return 0
  fi
  if g reset -q --keep "$before" && [[ "$(g rev-parse HEAD)" == "$before" ]] && on_clean_main; then
    return 1
  fi
  return 2
}
if (( config_changed )); then
  echo "git の設定が基準から変わったため、${record} には記録していません（${guard_reason}）。"
elif ! on_clean_main; then
  echo "作業コピーが変更のない main ではないため、${record} には記録していません。"
elif ! g pull -q --ff-only origin main; then
  echo "main を最新にできなかったため、${record} には記録していません。"
elif [[ -n "$(g rev-list origin/main..HEAD)" ]]; then
  echo "手元の main に未プッシュのコミットがあるため、${record} には記録していません（巻き込んで送らないため）。"
else
  # 記録を試す前に、同じ行がいくつあるか（やり直しで、前の送信が届いていたかを見分けるため）
  record_base="$(grep -cxF -- "$record_line" "$record" 2>/dev/null)"
  [[ "$record_base" =~ ^[0-9]+$ ]] || record_base=0
  try=1
  while :; do
    record_once
    record_rc=$?
    if (( record_rc == 0 )); then
      echo "使用量と所要時間を ${record} に記録しました。"
      break
    elif (( record_rc == 4 )); then
      echo "使用量と所要時間の記録は、前の送信で origin に届いていたため、足さずに終えます（${record}）。"
      break
    elif (( record_rc == 3 )); then
      echo "${record_reason}、${record} には記録していません。"
      break
    elif (( record_rc == 2 )); then
      echo "使用量と所要時間の記録を送れず、手元の記録のコミットも取り消せないか、作業コピーに記録のほかの変更があります（git -C ${repo} status と git -C ${repo} log origin/main..HEAD で確かめ、人が直してください）。"
      break
    elif (( try >= record_tries )); then
      echo "使用量と所要時間の記録を ${try}回試しても送れなかったため、記録のコミットを取り消しました（手元の main は origin に合わせられる状態のまま）。"
      break
    fi
    echo "使用量と所要時間の記録を送れなかったため（origin が先に進んだ可能性がある）、記録のコミットを取り消し、main を最新にしてからやり直します。"
    sleep "$(( try * 2 ))"
    if ! g pull -q --ff-only origin main; then
      echo "main を最新にし直せなかったため、${record} には記録していません（記録のコミットは取り消し済み）。"
      break
    fi
    try=$(( try + 1 ))
  done
fi

if [[ "$result" != "成功" ]]; then
  exit 1
fi
if [[ "$next" == "continue" ]]; then
  echo "PMの判断：次の周をすぐ始めてよい。"
  exit 0
fi
echo "PMの判断：今は進められる作業がない（${next:-判断が書かれていない}）。"
exit 10
