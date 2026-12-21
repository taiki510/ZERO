#!/usr/bin/env bash
# 仮想マシンの起こし役（scripts/host/cloud-wake.sh。#691・#701）の試験。使い捨ての HOME・origin・作業コピーと、偽の gh・
# curl（定期実行の API と ntfy の代わり）で、1回ずつ動かして（ZERO_WAKE_ONCE）、起こす・起こさないを確かめる。
# 本物の API・GitHub・ntfy には送らない。
# 使い方：scripts/host/test-cloud-wake.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp/home"
mkdir -p "$HOME/.config/zero" "$tmp/bin" "$tmp/src/docs/status"
w="$HOME/.local/state/zero/cloud-wake"
token='sk-ant-test-TOKEN-must-not-leak'

git_t() { git -c user.name=test -c user.email=test@example.invalid "$@"; }
iso() { date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ 2>/dev/null || date -u -r "$1" +%Y-%m-%dT%H:%M:%SZ; }
# shellcheck source=scripts/cloud/duty.sh
. "$root/scripts/cloud/duty.sh"

# origin（使い捨て）と、起こし役の作業コピー
git_t init -q -b main "$tmp/src"
printf '# 状況\n\n- 運転：稼働中\n' >"$tmp/src/docs/status/STATUS.md"
printf -- '- 当番：m1\n- 交代の順：m1 m2\n- 上限の待ち：\n- 前の交代：\n' >"$tmp/src/docs/status/duty.md"
echo '| 周 |' >"$tmp/src/docs/status/cycle-log.md"
git_t -C "$tmp/src" add -A
GIT_COMMITTER_DATE="@$(( $(date +%s) - 3600 )) +0000" git_t -C "$tmp/src" commit -qm init
git_t clone -q --bare "$tmp/src" "$tmp/origin.git"
git_t -C "$tmp/src" remote add origin "$tmp/origin.git"
git_t clone -q "$tmp/origin.git" "$tmp/wake"
# origin を書き換える：commit_origin <ファイル> <中身> [<コミットの時刻（Unix 時刻）>]
commit_origin() {
  printf '%s\n' "$2" >"$tmp/src/$1"
  git_t -C "$tmp/src" add -A
  GIT_COMMITTER_DATE="@${3:-$(date +%s)} +0000" git_t -C "$tmp/src" commit -qm c
  git_t -C "$tmp/src" push -q origin HEAD:main
}

# 起動用トークンの設定
printf '# 呼び名 定期実行 トークン\nm1 trig_AAA %s\nm2 trig_BBB %s\n' "$token" "$token" >"$HOME/.config/zero/cloud-routines"
chmod 600 "$HOME/.config/zero/cloud-routines"

# 偽の gh：緊急停止の一覧は $HOME/fake-audit。出来事は $HOME/gh-<種類>.tsv（--jq を当てた後の形）。
# ワークフローの実行だけは、API の応答の形（$HOME/gh-runs.json）に、起こし役が渡した --jq をそのまま当てる（#746。
# コミットごとにまとめる絞り込みそのものを試す）。$HOME/gh-fail があれば、出来事の問い合わせを失敗させる
cat >"$tmp/bin/gh" <<'EOF'
#!/usr/bin/env bash
echo "$*" >>"$HOME/gh-calls"
case "$1 $2" in
  "issue list") [[ "$*" == *audit-stop* ]] && cat "$HOME/fake-audit" 2>/dev/null; exit 0 ;;
  "api "*)
    [[ -e "$HOME/gh-fail" ]] && exit 1
    case "$2" in
      *actions/runs*)
        q=""; prev=""
        for a in "$@"; do [[ "$prev" == --jq ]] && q="$a"; prev="$a"; done
        [[ -n "$q" && -f "$HOME/gh-runs.json" ]] && { jq -r "$q" "$HOME/gh-runs.json" || exit 1; } ;;
      *issues/comments*) cat "$HOME/gh-comments.tsv" 2>/dev/null ;;
      *issues/events*) cat "$HOME/gh-events.tsv" 2>/dev/null ;;
      *issues\?*) cat "$HOME/gh-issues.tsv" 2>/dev/null ;;
      *) exit 1 ;;
    esac
    exit 0 ;;
  *) exit 1 ;;
esac
EOF
# 偽の curl：引数を curl-args に、標準入力を curl-stdin に1回ずつ残す。定期実行の API には $HOME/fire-code の状態
# （既定 200）と、セッションの URL の入った応答を返す。ntfy には 200 を返し、送った本文を ntfy に残す
cat >"$tmp/bin/curl" <<'EOF'
#!/usr/bin/env bash
out=""; prev=""; url=""
for a in "$@"; do
  [[ "$prev" == -o ]] && out="$a"
  [[ "$a" == https://* ]] && url="$a"
  prev="$a"
done
printf '%s\n' "$*" >>"$HOME/curl-args"
if [[ "$url" == */cdn-cgi/trace ]]; then
  printf 'warp=%s\n' "$(cat "$HOME/fake-warp" 2>/dev/null || echo off)"
  exit 0
fi
in="$(cat)"
if [[ "$url" == *ntfy* ]]; then
  printf '%s\n' "$in" >>"$HOME/ntfy"
  printf 200
  exit 0
fi
printf '%s\n' "$in" >>"$HOME/curl-stdin"
printf '%s\n' "$url" >>"$HOME/fired"
code="$(cat "$HOME/fire-code" 2>/dev/null || echo 200)"
[[ -n "$out" ]] && printf '{"type":"routine_fire","claude_code_session_id":"session_X","claude_code_session_url":"https://claude.ai/code/session_X"}' >"$out"
printf '%s' "$code"
EOF
chmod +x "$tmp/bin/gh" "$tmp/bin/curl"
# flock のない端末（macOS）で手元から流すときだけ、何もしない flock を置く
command -v flock >/dev/null 2>&1 || { printf '#!/bin/sh\nexit 0\n' >"$tmp/bin/flock"; chmod +x "$tmp/bin/flock"; }

fails=0
pass() { echo "  通過：$1"; }
fail() { echo "  失敗：$1" >&2; fails=$((fails + 1)); }
# run：起こし役を1回動かす（出力は $tmp/out）。fired_n：起こした回数
run() {
  rc=0
  ZERO_WAKE_ONCE=1 ZERO_WAKE_REPO="${repo_override:-$tmp/wake}" PATH="$tmp/bin:$PATH" \
    "$root/scripts/host/cloud-wake.sh" >"$tmp/out" 2>&1 || rc=$?
}
fired_n() { wc -l <"$HOME/fired" 2>/dev/null | tr -d ' ' || echo 0; }
last_fired() { tail -n 1 "$HOME/fired" 2>/dev/null; }
last_text() { tail -n 1 "$HOME/curl-args" | grep -o '{"text":.*}' | jq -r .text 2>/dev/null; }
ago() { st="$1"; printf '%s\n' "$(( $(date +%s) - $2 ))" >"$w/$st"; }
# ワークフローの実行：wr <ID> <event> <status> <conclusion（なければ -）> <コミット> <名前> <PR の番号（なければ -）>
# を1件ずつ並べて $HOME/gh-runs.json に書く（終わった時刻は今。API と同じく新しい順）
wr() {
  local line out=""
  for line in "$@"; do
    out+="$(read -r id ev st co sha name pr <<<"$line"; jq -nc --argjson id "$id" --arg ev "$ev" --arg st "$st" --arg co "$co" \
      --arg sha "$sha" --arg name "$name" --arg pr "$pr" --arg t "$(iso "$(date +%s)")" \
      '{id: $id, event: $ev, status: $st, conclusion: (if $co == "-" then null else $co end), head_sha: $sha, name: $name,
        updated_at: $t, pull_requests: (if $pr == "-" then [] else [{number: ($pr | tonumber)}] end)}')"$'\n'
  done
  printf '%s' "$out" | jq -s '{workflow_runs: sort_by(-.id)}' >"$HOME/gh-runs.json"
}
sha() { printf "$1%.0s" {1..40}; }

echo "== 作業なしの待ちと、送り方"
run
[[ $rc == 0 && "$(fired_n)" == 1 && "$(last_fired)" == "https://api.anthropic.com/v1/claude_code/routines/trig_AAA/fire" ]] \
  && pass "PM の周の記録が20分以上増えていなければ、当番（m1）の定期実行を起こす" || fail "見回り（$rc：$(cat "$tmp/out")）"
[[ "$(last_text)" == "【起こし役】見回り"* ]] && pass "起こす文に、起こし役と理由を書く" || fail "起こす文（$(last_text)）"
grep -qF "$token" "$HOME/curl-args" "$tmp/out" && fail "トークンが curl の引数かログに出た" || pass "トークンを curl の引数・ログに出さない"
grep -qF "Authorization: Bearer $token" "$HOME/curl-stdin" && pass "トークンは curl の設定として標準入力から渡す" || fail "トークンの渡し方"
grep -q 'anthropic-beta: experimental-cc-routine-2026-04-01' "$HOME/curl-args" && pass "定期実行の API の beta のヘッダーを付ける" || fail "beta のヘッダー"
grep -q 'session_X' "$tmp/out" && pass "起こしたセッションの URL をログに書く" || fail "URL のログ（$(cat "$tmp/out")）"
[[ "$(git -C "$tmp/wake" rev-parse HEAD)" == "$(git -C "$tmp/origin.git" rev-parse main)" ]] && pass "作業コピーを origin の main にそろえる" || fail "作業コピーのそろえ"
run
[[ "$(fired_n)" == 1 ]] && pass "起こしたばかりなら、出来事がなければ起こさない" || fail "起こしすぎ（$(fired_n)）"

echo "== GitHub の出来事"
now=$(date +%s)
wr "101 pull_request completed success $(sha a) CI 12" "102 push completed failure $(sha c) Gate-guard -" \
  "103 push completed success $(sha c) Secrets -"
printf '201\t%s\ttaiki510\t40\n202\t%s\ttaiki510-agent\t41\n203\t%s\tdependabot[bot]\t42\n' "$(iso "$now")" "$(iso "$now")" "$(iso "$now")" >"$HOME/gh-comments.tsv"
printf '301\t%s\ttaiki510\tlabeled\t43\n302\t%s\ttaiki510\tlabeled\t44\n303\t%s\ttaiki510\tmentioned\t45\n' "$(iso "$now")" "$(iso $(( now - 7200 )))" "$(iso "$now")" >"$HOME/gh-events.tsv"
printf '50\t%s\ttaiki510\tIssue\n51\t%s\ttaiki510-agent\tPR\n' "$(iso "$now")" "$(iso "$now")" >"$HOME/gh-issues.tsv"
run
[[ "$(fired_n)" == 1 ]] && pass "前に起こそうとしてから5分たっていなければ、出来事があっても起こさない（ためておく）" || fail "間隔の下限（$(fired_n)）"
p="$(cat "$w/pending" 2>/dev/null)"
[[ "$p" == *"CI の終わり：#12 のコミット aaaaaaaa：success"* && "$p" == *"#40 のコメント（taiki510）"* && "$p" == *"#43（labeled、taiki510）"* && "$p" == *"新しい Issue #50（taiki510）"* ]] \
  && pass "PR の CI の終わり・人のコメント・人のラベル・人の新しい Issue を理由にためる" || fail "ためた理由（$p）"
[[ "$p" != *"#45"* ]] && pass "メンションで付く出来事（mentioned）は人の動きとして数えない" || fail "メンション（$p）"
[[ "$p" == *"CI の終わり：Gate-guard：failure"* ]] && pass "main へのプッシュなどで落ちたワークフローは、今までどおり1件ずつ理由にする" || fail "main で落ちた（$p）"
[[ "$p" != *"Secrets"* ]] && pass "main へのプッシュのワークフローは、通ったものを数えない" || fail "ワークフローの絞り（$p）"
[[ "$p" != *"#41"* && "$p" != *"#42"* && "$p" != *"#44"* && "$p" != *"#51"* ]] \
  && pass "エージェントとボットの動き、前に見た時刻より古い出来事は理由にしない" || fail "除くもの（$p）"
ago last-attempt 400; ago last-fire 1000
run
[[ "$(fired_n)" == 2 && "$(last_text)" == *"CI の終わり"*"#40 のコメント"* ]] && pass "5分たてば、ためた理由をまとめて起こす" || fail "ためた理由で起こす（$(fired_n)：$(last_text)）"
[[ ! -s "$w/pending" ]] && pass "起こしたら、ためた理由を消す" || fail "理由が残った"
ago last-attempt 400; ago last-fire 1000
run
[[ "$(fired_n)" == 2 ]] && pass "同じ出来事では、もう一度起こさない" || fail "同じ出来事（$(fired_n)：$(cat "$w/pending" 2>/dev/null)）"
rm -f "$HOME"/gh-*.tsv "$HOME/gh-runs.json"

echo "== CI の終わりはコミットごとに1回（#746）"
# この節で起こした回は、後の節の回数に入れない（節の終わりで戻す）
cp "$HOME/fired" "$tmp/fired.keep"; cp "$w/fires" "$tmp/fires.keep"
# 1つのコミット（PR #20）で、Secrets・Gate guard・CI が順に終わる
ago last-attempt 1000; ago last-fire 1000
wr "201 pull_request completed success $(sha b) Secrets 20" "202 pull_request completed success $(sha b) Gate-guard 20" \
  "203 pull_request in_progress - $(sha b) CI 20"
run
[[ "$(fired_n)" == 2 && "$(cat "$w/pending" 2>/dev/null)" != *bbbbbbbb* ]] \
  && pass "1つのコミットのワークフローが途中まで終わっても、実行中が残っていれば起こさない" || fail "途中の終わり（$(fired_n)：$(cat "$w/pending" 2>/dev/null)）"
wr "201 pull_request completed success $(sha b) Secrets 20" "202 pull_request completed success $(sha b) Gate-guard 20" \
  "203 pull_request queued - $(sha b) CI 20"
run
[[ "$(fired_n)" == 2 ]] && pass "結果待ち（queued）が残っていても起こさない" || fail "結果待ち（$(fired_n)）"
wr "201 pull_request completed success $(sha b) Secrets 20" "202 pull_request completed success $(sha b) Gate-guard 20" \
  "203 pull_request completed failure $(sha b) CI 20"
run
[[ "$(fired_n)" == 3 && "$(last_text)" == "【起こし役】CI の終わり：#20 のコミット bbbbbbbb：failure（CI：failure）" ]] \
  && pass "すべてが終わったときに1回だけ起こす（通らなかったワークフローの名前を添える）" || fail "すべての終わり（$(fired_n)：$(last_text)）"
ago last-attempt 1000; ago last-fire 1000
run
[[ "$(fired_n)" == 3 ]] && pass "同じコミットの終わりでは、もう一度起こさない" || fail "同じコミット（$(fired_n)）"
# 取り消し：PR #21 のコミットは、取り消された実行だけ。PR #20 のコミットは、ラベルの付け直しで Gate guard が流れ直し、
# 前の回が取り消された
wr "201 pull_request completed success $(sha b) Secrets 20" "202 pull_request completed success $(sha b) Gate-guard 20" \
  "203 pull_request completed failure $(sha b) CI 20" "204 pull_request completed cancelled $(sha d) Gate-guard 21" \
  "205 pull_request completed cancelled $(sha b) Gate-guard 20" "206 pull_request in_progress - $(sha b) Gate-guard 20"
run
[[ "$(fired_n)" == 3 && "$(cat "$w/pending" 2>/dev/null)" != *dddddddd* && "$(cat "$w/pending" 2>/dev/null)" != *bbbbbbbb* ]] \
  && pass "取り消された実行の終わりでは起こさない" || fail "取り消し（$(fired_n)：$(cat "$w/pending" 2>/dev/null)）"
wr "201 pull_request completed success $(sha b) Secrets 20" "202 pull_request completed success $(sha b) Gate-guard 20" \
  "203 pull_request completed failure $(sha b) CI 20" "204 pull_request completed cancelled $(sha d) Gate-guard 21" \
  "205 pull_request completed cancelled $(sha b) Gate-guard 20" "206 pull_request completed success $(sha b) Gate-guard 20"
run
[[ "$(fired_n)" == 4 && "$(last_text)" == *"#20 のコミット bbbbbbbb：failure（CI：failure）" ]] \
  && pass "流し直した実行が終われば、そのコミットでもう一度1回だけ起こす（取り消しは数えない）" || fail "流し直し（$(fired_n)：$(last_text)）"
# 関門のファイルに触る PR #23：初めの Gate guard は落ち、ラベルを付けて流れ直した回が通った
ago last-attempt 1000; ago last-fire 1000
wr "209 pull_request completed failure $(sha 9) Gate-guard 23" "210 pull_request completed success $(sha 9) Secrets 23" \
  "211 pull_request completed success $(sha 9) CI 23" "212 pull_request completed success $(sha 9) Gate-guard 23"
run
[[ "$(fired_n)" == 5 && "$(last_text)" == "【起こし役】CI の終わり：#23 のコミット 99999999：success" ]] \
  && pass "同じワークフローが流れ直したら、最新の回の結果で知らせる（古い回の失敗を数えない）" || fail "最新の回（$(fired_n)：$(last_text)）"
# 新しいプッシュ：PR #22 の前のコミット（e）が終わっても、後のコミット（f）の実行があれば起こさない
ago last-attempt 1000; ago last-fire 1000
wr "207 pull_request completed success $(sha e) CI 22" "208 pull_request in_progress - $(sha f) CI 22"
run
[[ "$(fired_n)" == 5 && "$(cat "$w/pending" 2>/dev/null)" != *eeeeeeee* ]] \
  && pass "同じ PR に後のコミットの実行があれば、前のコミットの終わりでは起こさない" || fail "前のコミット（$(fired_n)：$(cat "$w/pending" 2>/dev/null)）"
rm -f "$HOME/gh-runs.json" "$w/pending"
mv -f "$tmp/fired.keep" "$HOME/fired"; mv -f "$tmp/fires.keep" "$w/fires"

echo "== 当番の交代"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m2\n- 交代の順：m1 m2\n- 上限の待ち：m1=%s\n- 前の交代：x\n' "$(duty_iso $(( now + 7200 )))")"
run
[[ "$(fired_n)" == 3 && "$(last_fired)" == *trig_BBB* && "$(last_text)" == *"当番の交代（m1→m2）"* ]] \
  && pass "当番が替わったら、間隔の下限を待たずに新しい当番を起こす" || fail "交代（$(fired_n)：$(last_fired)：$(last_text)）"
ago last-attempt 400; ago last-fire 400
run
[[ "$(fired_n)" == 3 ]] && pass "交代を起こした後は、交代として起こし直さない" || fail "交代の重ね（$(fired_n)）"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：\n- 前の交代：x\n')"
run
[[ "$(fired_n)" == 3 && "$(cat "$tmp/out")" == *"m3 の起動用トークン"* ]] && pass "当番のトークンがなければ起こさず、知らせる" || fail "トークンなし（$(fired_n)：$(cat "$tmp/out")）"
printf 'm3 trig_CCC %s\n' "$token" >>"$HOME/.config/zero/cloud-routines"
run
[[ "$(fired_n)" == 3 ]] && pass "起こせなかった後は、交代でも間隔の下限まで試し直さない" || fail "交代の試し直しの間隔（$(fired_n)）"
ago last-attempt 400
run
[[ "$(fired_n)" == 4 && "$(last_fired)" == *trig_CCC* && "$(last_text)" == *"当番の交代（m2→m3）"* ]] \
  && pass "トークンが置かれたら、間隔の下限の後に交代として起こし直す" || fail "交代の起こし直し（$(fired_n)：$(last_text)）"

echo "== 起こさないとき"
later="$(duty_iso $(( now + 7200 )))"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：m1=%s m2=%s m3=%s\n- 前の交代：x\n' "$later" "$later" "$later")"
ago last-attempt 3000; ago last-fire 3000
run
[[ "$(fired_n)" == 4 ]] && pass "全員が上限の待ちの時刻の前なら、作業なしの待ちでも起こさない" || fail "上限の待ち（$(fired_n)）"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：m1=%s m2=%s m3=%s\n- 前の交代：x\n' "$(duty_iso $(( $(date +%s) - 15 )))" "$later" "$later")"
run
[[ "$(fired_n)" == 4 ]] && pass "ほかのメンバーのリセット直後は当番を起こさない" || fail "ほかのメンバーのリセット直後（$(fired_n)）"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：m1=%s m2=%s m3=%s\n- 前の交代：x\n' "$(duty_iso $(( now - 180 )))" "$later" "$later")"
run
[[ "$(fired_n)" == 5 && "$(last_fired)" == *trig_CCC* && "$(last_text)" == *"m1 の待ちが明けました"* ]] \
  && pass "当番が待っていても、ほかのメンバーの待ちが明けたら、当番の周を起こして交代させる" || fail "待ちが明けた（$(fired_n)：$(last_text)）"
ago last-attempt 3000; ago last-fire 3000
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：m1=%s m2=%s m3=%s\n- 前の交代：x\n' "$later" "$later" "$(duty_iso $(( $(date +%s) - 15 )))")"
run
[[ "$(fired_n)" == 5 ]] && pass "当番のリセット直後は自動起動しない" || fail "当番のリセット直後（$(fired_n)）"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：m3=%s\n- 前の交代：x\n' "$(duty_iso $(( now - 180 )))")"
run
[[ "$(fired_n)" == 6 ]] && pass "リセットから2分が経てば起こす" || fail "待ちの後（$(fired_n)）"
ago last-attempt 3000; ago last-fire 3000
echo 'ZERO_NTFY_TOPIC=zero-test' >"$HOME/.config/zero/pm.env"
echo 429 >"$HOME/fire-code"
run
[[ "$(fired_n)" == 7 && "$(st=$(cat "$w/last-fire"); echo $(( $(date +%s) - st )))" -ge 2900 ]] \
  && pass "API が断ったら（429）、起こした時刻を進めない" || fail "断られたとき（$(cat "$tmp/out")）"
grep -q 'HTTP 429' "$tmp/out" && pass "断られたことをログに書く" || fail "断りのログ"
n429="$(grep -c 'HTTP 429' "$HOME/ntfy" 2>/dev/null || true)"
[[ "$n429" == 1 ]] && pass "断られたことを ntfy でオーナーに知らせる" || fail "断りの知らせ（$n429）"
ago last-attempt 400
run
[[ "$(fired_n)" == 8 && "$(grep -c 'HTTP 429' "$HOME/ntfy")" == 1 ]] && pass "同じ断りの知らせは1日1回にする" || fail "知らせの回数（$(fired_n)：$(grep -c 'HTTP 429' "$HOME/ntfy")）"
rm -f "$HOME/fire-code" "$HOME/.config/zero/pm.env"
run
[[ "$(fired_n)" == 8 ]] && pass "断られた後も、起こそうとした時刻から5分は試し直さない" || fail "試し直しの間隔（$(fired_n)）"
ago last-attempt 400
for _ in 1 2 3 4 5 6 7 8 9 10; do date +%s; done >"$w/fires"
run
[[ "$(fired_n)" == 8 && "$(cat "$tmp/out")" == *"控えます"* ]] && pass "直近1時間に10回起こしていれば控える" || fail "1時間の上限（$(fired_n)：$(cat "$tmp/out")）"
: >"$w/fires"
chmod 644 "$HOME/.config/zero/cloud-routines"
run
[[ "$(fired_n)" == 8 ]] && pass "トークンの設定をほかの利用者が読めるなら使わない" || fail "設定の権限（$(fired_n)）"
chmod 600 "$HOME/.config/zero/cloud-routines"

echo "== 停止と緊急停止"
# 当番は m3、交代の順は m1 m2 m3（3人ともトークンあり）。起こした先は fired の URL で数える
commit_origin docs/status/STATUS.md "$(printf '# 状況\n\n- 運転：停止（オーナーの指示）\n')"
for _ in 1 2 3 4 5 6 7 8 9 10; do date +%s; done >"$w/fires"
n0="$(fired_n)"
echo 429 >"$HOME/fire-code"
run
[[ "$(( $(fired_n) - n0 ))" == 3 && "$(tail -n 3 "$HOME/fired" | head -n 1)" == *trig_CCC* ]] \
  && pass "停止に入ったら、1時間の上限に着いていても、当番を先に交代の順の全員を起こしに行く" || fail "停止に入った（$(( $(fired_n) - n0 ))）"
rm -f "$HOME/fire-code"
run
[[ "$(( $(fired_n) - n0 ))" == 3 ]] && pass "次の回までは、断られても起こし直さない（毎分 API を叩かない）" || fail "停止の起こし直しの間隔（$(( $(fired_n) - n0 ))）"
ago stop-next 0
run
[[ "$(( $(fired_n) - n0 ))" == 6 && "$(last_text)" == *"運転設定の停止"*"区切りから10分を過ぎて動いている担当は止めてください"* ]] \
  && pass "停止の間は15分ごとに、全員をもう一度起こす（断られた起こしも、区切りに従わない担当もここで拾う）" || fail "停止の次の回（$(( $(fired_n) - n0 ))：$(last_text)）"
grep -q trig_AAA <(tail -n 3 "$HOME/fired") && grep -q trig_BBB <(tail -n 3 "$HOME/fired") \
  && pass "当番でないメンバー（前の当番のアカウントの担当）にも届ける" || fail "当番でないメンバー"
: >"$w/fires"
ago last-attempt 3000; ago last-fire 3000
run
[[ "$(( $(fired_n) - n0 ))" == 6 ]] && pass "停止の間、次の回の前は起こさない（見回りもしない）" || fail "停止の間（$(( $(fired_n) - n0 ))）"
ago stop-since 16300; ago stop-next 0
run
[[ "$(( $(fired_n) - n0 ))" == 6 ]] && pass "停止に入ってから4時間半を過ぎたら、もう起こさない（担当は時間の上限で終わっている）" || fail "停止の打ち切り（$(( $(fired_n) - n0 ))）"
commit_origin docs/status/STATUS.md "$(printf '# 状況\n\n- 運転：稼働中（説明に停止の語があってもよい）\n')"
run
[[ "$(( $(fired_n) - n0 ))" == 7 && "$(last_text)" == *"見回り"* ]] && pass "稼働中に戻れば起こす（括弧の中の「停止」は見ない）" || fail "稼働中に戻る（$(( $(fired_n) - n0 ))：$(last_text)）"
[[ ! -e "$w/stop-since" && ! -e "$w/stop-next" ]] && pass "稼働中に戻ったら、停止の記録を消す" || fail "停止の記録が残った"
echo 77 >"$HOME/fake-audit"
run
[[ "$(( $(fired_n) - n0 ))" == 10 && "$(last_text)" == *"緊急停止（#77）"* ]] && pass "監視役の緊急停止に入ったら、全員を起こす" || fail "緊急停止（$(( $(fired_n) - n0 ))：$(last_text)）"
run
[[ "$(( $(fired_n) - n0 ))" == 10 ]] && pass "緊急停止の間も、次の回の前は起こさない" || fail "緊急停止の間（$(( $(fired_n) - n0 ))）"
rm -f "$HOME/fake-audit"

echo "== PM の周の記録と止まりの見張り"
ago last-attempt 10; ago last-fire 10
run
before="$(wc -l 2>/dev/null <"$HOME/.local/state/zero/stall-watch-pm-cycles" || echo 0)"
commit_origin docs/status/cycle-log.md "$(printf '| 周 |\n| 1 |\n')"
run
after="$(wc -l 2>/dev/null <"$HOME/.local/state/zero/stall-watch-pm-cycles" || echo 0)"
(( after == before + 1 )) && pass "周の記録（cycle-log.md）が増えたら、PM の周として数える" || fail "周の数え（$before→$after）"
[[ -s "$HOME/.local/state/zero/pm-loop-heartbeat" ]] && pass "心拍を書く（監視役が起こし役の止まりを見つける）" || fail "心拍"

echo "== PM 活動中フラグ（#701）"
# フラグは、クラウドの PM の周と同じく scripts/cloud/pm-cycle-mark.sh で origin（のフラグのブランチ）に書く
pm_mark() { HOME="$tmp/pmhome" CLAUDE_CODE_REMOTE_SESSION_ID="${PM_SID:-cse_P}" ZERO_MARK_REPO="$tmp/src" "$root/scripts/cloud/pm-cycle-mark.sh" "$@" >/dev/null 2>&1; }
rm -f "$HOME"/gh-*.tsv "$w/pending"
n0="$(fired_n)"
pm_mark start m3
ago last-attempt 3000; ago last-fire 3000
printf '211\t%s\ttaiki510\t60\t-\n' "$(iso "$(date +%s)")" >"$HOME/gh-comments.tsv"
run
[[ "$(fired_n)" == "$n0" && "$(cat "$tmp/out")" == *"PM の周が動いています"* ]] \
  && pass "フラグが「動いている」の間は、出来事があっても、見回りの時間を過ぎていても起こさない" || fail "動いている間（$(( $(fired_n) - n0 ))：$(cat "$tmp/out")）"
[[ "$(cat "$tmp/out")" != *"No such file"* && "$(cat "$tmp/out")" != *"pending"* ]] \
  && pass "ためた理由のファイルがないときに理由をためても、エラーを出さない（#708）" || fail "pending がないときのエラー（$(cat "$tmp/out")）"
[[ "$(cat "$w/pending" 2>/dev/null)" == *"#60 のコメント（taiki510）"* ]] && pass "動いている間の出来事はためておく" || fail "動いている間の出来事（$(cat "$w/pending" 2>/dev/null)）"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m1\n- 交代の順：m1 m2 m3\n- 上限の待ち：\n- 前の交代：x\n')"
run
[[ "$(fired_n)" == "$n0" ]] && pass "動いている間は、当番が替わっても起こさない" || fail "動いている間の交代（$(( $(fired_n) - n0 ))）"
commit_origin docs/status/duty.md "$(printf -- '- 当番：m3\n- 交代の順：m1 m2 m3\n- 上限の待ち：\n- 前の交代：x\n')"
printf '212\t%s\ttaiki510-agent\t61\treport\n213\t%s\ttaiki510-agent\t62\t-\n' "$(iso "$(date +%s)")" "$(iso "$(date +%s)")" >"$HOME/gh-comments.tsv"
run
p="$(cat "$w/pending" 2>/dev/null)"
[[ "$p" == *"担当の終わり：#61"* && "$p" != *"#62"* ]] && pass "エージェントの名義でも、担当の最終報告のコメントは担当の終わりとしてためる（ほかのコメントは数えない）" || fail "最終報告（$p）"
pm_mark end continue
run
[[ "$(( $(fired_n) - n0 ))" == 1 && "$(last_text)" == *"#60 のコメント"*"担当の終わり：#61"*"前の PM の周の続き"* ]] \
  && pass "フラグが下りたら、ためた理由（担当の終わりと「続き」を含む）をまとめて1回で起こす" || fail "下りた後（$(( $(fired_n) - n0 ))：$(last_text)）"
printf '214\t%s\ttaiki510\t63\t-\n' "$(iso "$(date +%s)")" >"$HOME/gh-comments.tsv"
ago last-attempt 400
run
[[ "$(( $(fired_n) - n0 ))" == 1 ]] && pass "起こした周がフラグを立てるまでは、間隔の下限を過ぎても次を起こさない" || fail "フラグを立てる前（$(( $(fired_n) - n0 ))）"
PM_SID=cse_Q pm_mark start m3
run
[[ "$(( $(fired_n) - n0 ))" == 1 ]] && pass "起こした周がフラグを立てたら、その周が終わるまで起こさない" || fail "起こした周の間（$(( $(fired_n) - n0 ))）"
PM_SID=cse_Q pm_mark end
run
[[ "$(( $(fired_n) - n0 ))" == 2 && "$(last_text)" == *"#63 のコメント"* && "$(last_text)" != *"続き"* ]] \
  && pass "その周がフラグを下ろしたら、ためた理由で起こす（「続き」がなければ続きとは書かない）" || fail "次の周（$(( $(fired_n) - n0 ))：$(last_text)）"
printf '215\t%s\ttaiki510\t64\t-\n' "$(iso "$(date +%s)")" >"$HOME/gh-comments.tsv"
ago last-attempt 400
run
[[ "$(( $(fired_n) - n0 ))" == 2 ]] && pass "（もう一度）起こした周がフラグを立てるまでは起こさない" || fail "フラグを立てる前2（$(( $(fired_n) - n0 ))）"
ago last-attempt 1000; ago last-fire 1000
run
[[ "$(( $(fired_n) - n0 ))" == 3 && "$(last_text)" == *"#64 のコメント"* ]] \
  && pass "起こした周が15分たってもフラグを立てなければ（何もせずに終えた）、ためた理由で起こす" || fail "フラグを立てない周（$(( $(fired_n) - n0 ))：$(last_text)）"
rm -f "$HOME"/gh-*.tsv
PM_SID=cse_R pm_mark start m3
ago last-attempt 3000; ago last-fire 3000
sleep 2
export ZERO_PM_MARK_STALE_SEC=1
run
unset ZERO_PM_MARK_STALE_SEC
[[ "$(( $(fired_n) - n0 ))" == 4 && "$(last_text)" == *"cse_R"*"止まったとみなして引き継ぐ"* && "$(cat "$tmp/out")" == *"PM の周が終わっていない"* ]] \
  && pass "フラグが古ければ、止まった周とみなして知らせ、起こす" || fail "古いフラグ（$(( $(fired_n) - n0 ))：$(last_text)：$(cat "$tmp/out")）"
commit_origin docs/status/STATUS.md "$(printf '# 状況\n\n- 運転：停止（オーナーの指示）\n')"
run
[[ "$(( $(fired_n) - n0 ))" == 7 ]] && pass "停止の起こしは、フラグが「動いている」でも全員を起こす" || fail "停止とフラグ（$(( $(fired_n) - n0 ))）"
commit_origin docs/status/STATUS.md "$(printf '# 状況\n\n- 運転：稼働中\n')"
PM_SID=cse_R pm_mark end

echo "== メンバーごとの起こし役"
n0="$(fired_n)"
ready=$(( $(date +%s) + 1800 ))
commit_origin docs/status/duty.md "$(printf -- '- 当番：m2\n- 交代の順：m1 m2\n- 起動可能時刻：m2=%s\n' "$ready")"
ago last-attempt 3000; ago last-fire 3000
ZERO_WAKE_MEMBER=m1 run
[[ "$(fired_n)" == "$n0" ]] && pass "非当番の起こし役は別メンバーを起こさない" || fail "非当番からの起動"
ZERO_WAKE_MEMBER=m2 ZERO_WAKE_REQUIRE_WARP=1 run
[[ "$(fired_n)" == "$n0" ]] && pass "交代の待ち時刻を過ぎるまで起こさない" || fail "交代の待ちを無視"
ready=$(( $(date +%s) - 60 ))
commit_origin docs/status/duty.md "$(printf -- '- 当番：m2\n- 交代の順：m1 m2\n- 起動可能時刻：m2=%s\n' "$ready")"
ZERO_WAKE_MEMBER=m2 ZERO_WAKE_REQUIRE_WARP=1 run
[[ "$(fired_n)" == "$n0" && "$(cat "$tmp/out")" == *"WARP を確認できず"* ]] &&
  pass "WARP が切れていたら起動 API を呼ばない" || fail "WARP の確認（$(cat "$tmp/out")）"
echo on >"$HOME/fake-warp"
ago last-attempt 3000
ZERO_WAKE_MEMBER=m2 ZERO_WAKE_REQUIRE_WARP=1 run
[[ "$(( $(fired_n) - n0 ))" == 1 && "$(last_fired)" == *trig_BBB* && "$(last_text)" == *"引き継ぎ後の起動"* ]] &&
  pass "待ち明けに WARP 経由で m2 だけを起こす" || fail "m2 の起動（$(cat "$tmp/out")）"
ZERO_WAKE_MEMBER=m2 ZERO_WAKE_REQUIRE_WARP=1 run
[[ "$(( $(fired_n) - n0 ))" == 1 ]] && pass "再起動でも同じ交代の起動を重ねない" || fail "交代の二重起動"
commit_origin docs/status/STATUS.md "$(printf '# 状況\n\n- 運転：停止（オーナーの指示）\n')"
ZERO_WAKE_MEMBER=m2 ZERO_WAKE_REQUIRE_WARP=1 run
[[ "$(( $(fired_n) - n0 ))" == 2 && "$(last_fired)" == *trig_BBB* ]] &&
  pass "緊急時も自分の PM だけを起こす" || fail "m2 の停止処理"

echo "== 作業コピー"
mkdir -p "$HOME/ZERO"
repo_override="$HOME/ZERO" run
[[ $rc == 1 && "$(cat "$tmp/out")" == *"~/ZERO"* ]] && pass "PM の作業コピー（~/ZERO）では動かさない" || fail "~/ZERO（$rc）"

if (( fails > 0 )); then echo "失敗：$fails 件" >&2; exit 1; fi
echo "すべて通った"
