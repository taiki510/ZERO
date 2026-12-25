#!/usr/bin/env bash
# SubagentStop（担当の定義の Stop フック）：変更があるのに scripts/verify.sh が通らない状態では、作業を終えさせない。
# テスト担当が、GitHub にあるPRの版を変えずに動作確認を終えるときは流さない（CIが同じ版を確かめているため。#621）。
# 同じ作業コピーで3回続けて失敗したら、無限に続かないよう終了を認める（その場合、担当は最終報告に失敗と書く決まり）。
# 作業コピーを変えずに終えようとし直した場合も1回と数える（#406。前は同じ状態の結果を返すだけで数が進まず、終われなかった）。
# 別プロセスの担当では、役割の定義と .claude/settings.json の両方からこのフックが呼ばれうる（ADR-0025）。Claude Code は
# 同じ出来事のフックを並行に動かすので、作業コピーごとのロックで1つずつにし、同じ状態の確かめを2回しない。
set -uo pipefail
# 作業コピーの状態と verify の記録の置き場は、scripts/verify.sh と共有する（#685）
# shellcheck source=.claude/hooks/verify-state.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/verify-state.sh" || exit 1

# 今の時刻（ナノ秒。%N のない date では秒から作る）
now() { local t; t="$(date +%s%N)"; [[ "$t" =~ ^[0-9]+$ ]] || t="$(( $(date +%s) * 1000000000 ))"; echo "$t"; }
# 呼ばれた時刻。並行に呼ばれた2つ目かどうかを、この時刻と失敗・終了の記録の時刻で見分けるので、何より先に取る
started="$(now)"
# 並行とみなす幅（ナノ秒）。先の方が verify を流さずに数えると、数十ミリ秒で記録を書くので、2つのフックの起動が少しずれる
# だけで、後の方の呼ばれた時刻が記録より後になる（#409 のレビュー）。担当が止められてから終えようとし直すまでには、
# 少なくとも1回の応答（秒の単位）がはさまるので、記録から5秒以内に呼ばれたものは同じ停止の並行の呼び出しとみなす。
# 幅を外れても、し直しが並行とみなされて数えない（＝止める）側に倒れるだけで、早く終われることはない。
parallel_window=5000000000
# フックの時間の上限（秒）。.claude/settings.json の Stop（agent-role.sh stop）・SubagentStop（agent-role.sh subagent-stop）と、
# .claude/agents/developer.md・qa.md の Stop の timeout と同じ値にする（scripts/test-heavy-slot.sh が確かめる）。打ち切られると、Claude Code は
# 止めない誤りとして扱い、担当は verify を通さずに終われてしまうので、「待ち＋ビルド・試験 < この上限」になるようにする。
hook_timeout=3600
# 重い試験の枠（scripts/heavy-slot.sh。#638）を取ってから verify が終わるまでに見込む時間（秒）。手元の verify は、関係する
# 試験を選べないとき（#1031）に全件を1つのプロセスで流すので、CI（組に分けて流す。#947・#1054）の上限には連動させない。手元の実測はまだないので、
# 当面は CI の測った値で代える：ビルド90秒＋作業 VM で2つの組に分けていたときの試験の段の最長の和 2446秒（20分10秒＋20分36秒）＋
# 軽い手順（スクリプトの試験・画面の検査）300秒＝2836秒を、3000秒に切り上げた。verify.sh が実測を出力と
# ~/.local/state/zero/verify-durations.log に残すので、たまったら置き換える。
# 枠の待ちは「呼ばれてから hook_timeout − heavy_reserve − 60秒」までで打ち切る（ZERO_HEAVY_WAIT_UNTIL）。理由と根拠は
# docs/process/gate-details.md の「手元の重い試験の同時実行の上限」
heavy_reserve=3000

input="$(cat)"
# PMが区切りを頼んだ担当（scripts/agents.sh wrapup）は引き止めない（#319。agent-role.sh と同じ確かめ。役割の定義の
# Stop フックから呼ばれた場合のため）
if [[ "${ZERO_AGENT_ID:-}" =~ ^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$ \
    && -f "$HOME/.local/state/zero/agents/$ZERO_AGENT_ID/wrapup" ]]; then
  exit 0
fi
# クラウドの担当のセッションで、区切りを知らせた担当（持ち時間・使用量のフックか、PM の【区切り】を渡した中継役が
# 印 wrapup を付ける。.claude/hooks/cloud-agent-budget.sh、.claude/skills/pm-cycle/cloud-worker.md）も同じく引き止めない
# （#680 のレビュー。引き止めると、時間の上限で道具を止められた担当が verify で何度も止められ、終われない）
if [[ "${CLAUDE_CODE_REMOTE:-}" == true && -f "$HOME/.local/state/zero/cloud/worker" \
    && -e "$HOME/.local/state/zero/cloud/wrapup" ]]; then
  exit 0
fi
cwd="$(jq -r '.cwd // empty' <<<"$input")"
cd "${cwd:-.}" 2>/dev/null || exit 0
root="$(git rev-parse --show-toplevel 2>/dev/null)" || exit 0
cd "$root" || exit 0

# 変更がなければ確認しない（未コミットの変更がなく、main より先のコミットもない）
if [[ -z "$(git status --porcelain)" ]]; then
  ahead="$(git rev-list --count origin/main..HEAD 2>/dev/null || git rev-list --count main..HEAD 2>/dev/null || echo 1)"
  [[ "$ahead" == "0" ]] && exit 0
fi

# テスト担当の動作確認（.claude/agents/qa.md の「実装の後に動かして確かめるとき」）は、PRの版を取り出して動かし、
# ファイルを変えずに終える。そのときの作業コピーは GitHub にあるPRの版そのもので、その版はPRのCIが同じ検査で
# 確かめ、取り込みの検査（check-merge-ready.sh）もCIが通ったことを求める。ここで流し直しても関門は強くならず、
# 同じ仮想マシンで動くCIを遅らせるだけなので、次のすべてに当たるときは流さない（#621）。
#   1. 担当の役割が qa（scripts/agents.sh が付けた ZERO_AGENT_ID の役割の部分。クラウドでは、中継役が
#      scripts/cloud/worker-start.sh で作った担当の記録の role。#685 のレビュー。Agent ツールの担当と端末のセッションにはない）
#   2. 未コミットの変更と、追跡していないファイルがない
#   3. HEAD が、今のブランチの origin/<ブランチ>（GitHub から取ってきた・プッシュした先端）と同じ
#   4. HEAD のコミットが、担当の起動（ZERO_AGENT_ID の時刻）より前に作られた。担当が受入テストや試験の直しを
#      コミットしてプッシュした後は 3 にも当たるが、自分の書いたものなので今までどおり流す
# どれかを確かめられないとき（ID の形が違う、ブランチにいない、日時を読めない）は流す側に倒す。
qa_on_pushed_pr() {
  local id_re='^([0-9]{8})T([0-9]{6})Z-([a-z][a-z-]*)-[0-9]+(-[0-9]+)?$' started="" started_epoch="" branch remote committed
  local cw="$HOME/.local/state/zero/cloud/worker"
  if [[ "${ZERO_AGENT_ID:-}" =~ $id_re && "${BASH_REMATCH[3]}" == qa ]]; then
    started="${BASH_REMATCH[1]}${BASH_REMATCH[2]}"
  elif [[ "${CLAUDE_CODE_REMOTE:-}" == true && -f "$cw" && "$(sed -n 's/^role=//p' "$cw")" == qa ]]; then
    started_epoch="$(sed -n 's/^started=//p' "$cw")"
    [[ "$started_epoch" =~ ^[0-9]+$ ]] || return 1
  else
    return 1
  fi
  [[ -z "$(git status --porcelain --untracked-files=normal 2>/dev/null)" ]] || return 1
  branch="$(git symbolic-ref --quiet --short HEAD 2>/dev/null)" && [[ -n "$branch" ]] || return 1
  remote="$(git rev-parse --verify --quiet "refs/remotes/origin/${branch}^{commit}" 2>/dev/null)" || return 1
  [[ "$(git rev-parse --verify --quiet 'HEAD^{commit}' 2>/dev/null)" == "$remote" ]] || return 1
  # クラウド：担当の記録の起動時刻（UNIX 時刻）と、コミットした時刻を比べる
  if [[ -n "$started_epoch" ]]; then
    committed="$(git log -1 --no-show-signature --format=%ct HEAD 2>/dev/null)"
    [[ "$committed" =~ ^[0-9]+$ ]] && (( committed < started_epoch ))
    return
  fi
  # コミットした日時（UTC）を ID の時刻と同じ並びの14桁にして比べる（日付の読み取りの GNU と BSD の違いを避ける）
  committed="$(TZ=UTC git log -1 --no-show-signature --format=%cd --date=format-local:%Y%m%d%H%M%S HEAD 2>/dev/null)"
  [[ "$committed" =~ ^[0-9]{14}$ ]] && (( 10#$committed < 10#$started ))
}
if qa_on_pushed_pr; then
  exit 0
fi

prefix="$(verify_record_prefix "$root")"
counter="${prefix}.count"
# 記録の時刻 $1 が、この呼び出しと同じ停止のもの（並行のもう一方が書いた）か。ロックを待っている間に書かれたか、
# 呼ばれる少し前（parallel_window 以内）に書かれたもの
same_stop() { (( $1 >= started || started - $1 < parallel_window )); }
# 後から来た方は、先の方の verify が終わるのを待ってから状態を見る
if command -v flock >/dev/null 2>&1; then
  exec 8>"${prefix}.lock"
  flock 8
fi
failures="$(cat "$counter" 2>/dev/null || echo 0)"

# 作業コピーの今の状態（追跡しているファイルと、追跡していないファイルの中身。コミットの有無には左右されない）
state="$(verify_worktree_state)"
# 前に verify が通った状態と同じなら、流し直さない（このフックが流して通したときと、担当が自分で流した
# scripts/verify.sh が通ったときに記録が残る。#685）
# （担当が流したときは、一時フォルダが違えば失敗の数えが残るので、ここで片付ける）
if [[ -n "$state" && "$(cat "$(verify_passed_file "$root")" 2>/dev/null)" == "$state" ]]; then
  verify_record_pass "$root" "$state"
  exit 0
fi
# 並行に呼ばれた先の方が、この呼び出しを待たせている間に3回目として終了を認めたなら、こちらも認める
read -r released_state released_at < <(cat "${prefix}.released" 2>/dev/null) || true
if [[ -n "$state" && "${released_state:-}" == "$state" && "${released_at:-}" =~ ^[0-9]+$ ]] \
    && same_stop "$released_at"; then
  exit 0
fi

# 止める（担当への知らせは、並行の2つ目でも数えた方でも同じ形にする。$1 は回数の後に添える説明）
block() {
  {
    echo "scripts/verify.sh が通っていません（${failures}回目${1:-}）。直してから終えてください。直せない場合は、3回目で終了が認められるので、最終報告に「失敗」と原因を書いてください。"
    echo "---- verify の出力（末尾） ----"
    cat "${prefix}.failed.log" 2>/dev/null
  } >&2
  exit 2
}

# 失敗を1回数え、3回目なら終了を認め、そうでなければ止める
count_failure() {
  failures=$((failures + 1))
  rm -f "${prefix}.released"
  if (( failures >= 3 )); then
    rm -f "$counter" "${prefix}.failed" "${prefix}.failed.log"
    echo "$state $(now)" >"${prefix}.released"
    exit 0
  fi
  echo "$failures" >"$counter"
  echo "$state $(now)" >"${prefix}.failed"
  block "${1:-}"
}

# 重い試験の枠が空かず、試験を流さずに止まったとき（verify の終了コード 75 と heavy-slot の文言）。失敗に数えずに止める。
# 数えると、流していないのに3回目の「終了を認める」に届きうるため（#638 のレビュー）。止める側に倒れるので、通ることはない
block_no_slot() {
  {
    echo "scripts/verify.sh は、重い試験の枠（ほかの担当が使っている）が空かなかったため、試験を流さずに止まりました${1:-}。失敗には数えていません。数分おいてから終えようとし直してください。"
    echo "---- verify の出力（末尾） ----"
    cat "${prefix}.noslot.log" 2>/dev/null
  } >&2
  exit 2
}
read -r noslot_state noslot_at < <(cat "${prefix}.noslot" 2>/dev/null) || true
if [[ -n "$state" && "${noslot_state:-}" == "$state" && "${noslot_at:-}" =~ ^[0-9]+$ ]] && same_stop "$noslot_at"; then
  # 並行に呼ばれた2つ目：先の方が枠を待って締め切りを過ぎたので、こちらも流さずに同じ結果を返す
  block_no_slot "（同じ停止で並行に呼ばれた確かめの結果）"
fi

read -r failed_state failed_at < <(cat "${prefix}.failed" 2>/dev/null) || true
if [[ -n "$state" && "${failed_state:-}" == "$state" && "${failed_at:-}" =~ ^[0-9]+$ ]]; then
  # 並行に呼ばれた2つ目（待っている間か、呼ばれる直前に先の方が落ちた）：同じ結果を返し、失敗の数は進めない
  if same_stop "$failed_at"; then
    block "。同じ停止で並行に呼ばれた確かめの結果"
  fi
  # 前に落ちた状態のまま終えようとし直した：2分以内なら流し直さず同じ結果とし、失敗を1回数える（#406）
  if (( $(now) - failed_at < 120000000000 )); then
    count_failure "。作業コピーが前に落ちたときと同じなので、流し直さずに同じ結果としました"
  fi
fi

# クラウドのセッション（CLAUDE_CODE_REMOTE=true）では、終わりのフックで verify を流さない（#685）。背景の担当は、
# 10分進みがないとフックごと打ち切られ（2026-12-12 の試しで hook_cancelled、600秒）、verify（クラウドで約40分）を
# 流し終えられないため。担当が自分で流した scripts/verify.sh が今の状態で通った記録（上の .passed）がなければ、
# 流さずに引き止める。3回目で終了を認める点は、仮想マシンと同じ（担当は最終報告に「verify 未通過」と原因を書く）
if [[ "${CLAUDE_CODE_REMOTE:-}" == true ]]; then
  echo "この作業コピーの今の状態で scripts/verify.sh が通った記録がありません。クラウドのセッションでは、終わりのフックは verify を流しません（10分で打ち切られるため。#685）。scripts/verify.sh を自分で流して通してから終えてください（約40分かかるので、裏で流して終わりを待つ。通った後にファイルの中身を変えたら、流し直す。コミットするだけなら流し直さなくてよい）。" >"${prefix}.failed.log"
  count_failure
fi

log="$(mktemp)"
# ロックの記述子8は verify に渡さない（dotnet build が裏に残す MSBuild のノードなどが引き継ぐと、そのプロセスが
# 終わるまでロックが外れず、次の確かめが待たされるため。scripts/pm-cycle.sh の 9>&- と同じ理由）
# 枠の待ちの締め切り：この呼び出しが始まった時刻から、フックの上限 − 枠を取った後の見込み − 余裕60秒
wait_until=$(( started / 1000000000 + hook_timeout - heavy_reserve - 60 ))
ZERO_HEAVY_WAIT_UNTIL="$wait_until" scripts/verify.sh 8>&- >"$log" 2>&1
rc=$?
if (( rc == 0 )); then
  rm -f "$log"
  verify_record_pass "$root" "$state"
  exit 0
fi
if (( rc == 75 )) && grep -q '^heavy-slot: 待ちの上限' "$log"; then
  tail -n 20 "$log" >"${prefix}.noslot.log"
  rm -f "$log"
  echo "$state $(now)" >"${prefix}.noslot"
  block_no_slot
fi
rm -f "${prefix}.noslot" "${prefix}.noslot.log"
tail -n 60 "$log" >"${prefix}.failed.log"
rm -f "$log"
count_failure
