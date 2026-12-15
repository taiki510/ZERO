#!/usr/bin/env bash
# 確認の式は check で後から eval するので、単一引用符の中の $ は意図どおり（SC2016）
# shellcheck disable=SC2016
# 連続運転の止まりの知らせ（scripts/host/stall-watch.sh。#277）を、偽の状況で試す。
# 偽の gh（GitHub の様子をファイルで返す）と偽の curl（送った JSON を書き留める）を使い、本物の ntfy や GitHub には
# 送らない。担当は、偽のプロセス（agents.sh _run <ID> の形のコマンド行で眠るだけ）と、本物の git で作った作業コピー・
# 偽の origin へのプッシュで作る。時間は、記録の時刻を過去にずらして進める。所要は数秒。
#
# 使い方（Linux。bash・git・jq・flock・timeout が要る）：scripts/host/test-stall-watch.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
real_git="$(command -v git)"
for cmd in git jq flock timeout; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "${cmd} がありません。" >&2; exit 1; }
done

T="$(mktemp -d)"
pids=()
cleanup() { local p; for p in "${pids[@]}"; do kill "$p" 2>/dev/null; done; rm -rf "$T"; }
trap cleanup EXIT
mkdir -p "$T/bin" "$T/home" "$T/fake" "$T/x"
export HOME="$T/home"
export PATH="$T/bin:/usr/local/bin:/usr/bin:/bin"
export ZT_FAKE_DIR="$T/fake" GIT_CONFIG_NOSYSTEM=1
unset ZERO_NTFY_TOPIC zero_ntfy_topic ZERO_STALL_PROGRESS_SEC ZERO_STALL_AGENT_SEC ZERO_STALL_CYCLE_SEC
F="$T/fake"
G() { "$real_git" -c user.name=test -c user.email=test@example.invalid "$@"; }

# 偽の gh：pr list は $F/prs.json、api は道筋ごとに $F/main.json・$F/compare.json・$F/status.md を返す（--jq を当てる）。
#   $F/gh-fail があれば失敗する（GitHub に届かない、のまね）
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
echo "gh $*" >>"$F/gh.log"
[[ -f "$F/gh-fail" ]] && exit 1
args=("$@"); jqexpr="."; path=""
for (( i = 0; i < ${#args[@]}; i++ )); do
  case "${args[i]}" in
    --jq) jqexpr="${args[i+1]}" ;;
    repos/*) path="${args[i]}" ;;
  esac
done
case "$1" in
  pr) cat "$F/prs.json" ;;
  api)
    case "$path" in
      */commits/main) jq -r "$jqexpr" "$F/main.json" ;;
      */compare/*) jq -r "$jqexpr" "$F/compare.json" ;;
      */contents/docs/status/STATUS.md) cat "$F/status.md" ;;
      *) exit 1 ;;
    esac ;;
  *) exit 1 ;;
esac
EOF
# 偽の curl：引数を $F/curl-args.log に、送る JSON を $F/ntfy.log に1行ずつ書き、HTTP 200 を返す。$F/curl-fail があれば失敗
cat >"$T/bin/curl" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
echo "$*" >>"$F/curl-args.log"
if [[ -f "$F/curl-fail" ]]; then exit 7; fi
printf '%s\n' "$(cat)" >>"$F/ntfy.log"
printf '200'
EOF
# 偽の担当のプロセス：コマンド行が「agents.sh _run <ID>」の形で、眠るだけ
printf '#!/usr/bin/env bash\nsleep 600\n' >"$T/x/agents.sh"
chmod +x "$T/bin/gh" "$T/bin/curl" "$T/x/agents.sh"
if [[ "$(command -v gh)" != "$T/bin/gh" || "$(command -v curl)" != "$T/bin/curl" ]]; then
  echo "偽の gh・curl が先に見つからない（本物が呼ばれるおそれ）ため、中止します。" >&2
  exit 1
fi

export ZERO_NOTIFY_GH_REPO=example/zero
log() { echo "$*" >>"$F/log"; }
# shellcheck source=scripts/host/owner-notify.sh
. "$src/scripts/host/owner-notify.sh"
# shellcheck source=scripts/host/stall-watch.sh
. "$src/scripts/host/stall-watch.sh"
st="$HOME/.local/state/zero"
mkdir -p "$st/agents"
topic="ztStallTopic77"

pass=0; failn=0
check() {
  if eval "$2"; then echo "  OK  $1"; pass=$((pass+1))
  else echo "  NG  $1"; failn=$((failn+1)); sed 's/^/      | /' "$F/log" 2>/dev/null | tail -n 20; fi
}
nmsg() { if [[ -f "$F/ntfy.log" ]]; then wc -l <"$F/ntfy.log"; else echo 0; fi; }
last() { tail -n 1 "$F/ntfy.log" | jq -r "$1"; }
now() { date +%s; }
sha() { printf '%040d' "$1"; }
set_main() { printf '{"sha":"%s"}\n' "$(sha "$1")" >"$F/main.json"; }
set_compare() { jq -n '{files: [$ARGS.positional[] | {filename: .}]}' --args "$@" >"$F/compare.json"; }
set_prs() { jq -n '[$ARGS.positional[] | split(":") | {number: (.[0] | tonumber), headRefOid: .[1]}]' --args "$@" >"$F/prs.json"; }
# add_agent <ID> <開始（今からの秒数。負で過去）> [作業コピー] [exit の値（なければ動いている）]
add_agent() {
  local d="$st/agents/$1" role ticket
  role="$(sed -E 's/^[0-9]{8}T[0-9]{6}Z-([a-z-]+)-([0-9]+)$/\1/' <<<"$1")"
  ticket="$(sed -E 's/^[0-9]{8}T[0-9]{6}Z-([a-z-]+)-([0-9]+)$/\2/' <<<"$1")"
  mkdir -p "$d"
  printf 'role=%s\nticket=%s\nmodel=\nworktree=%s\nbase=x\nstarted=%s\n' "$role" "$ticket" "${3:-$T/none}" "$(( $(now) + $2 ))" >"$d/meta"
  if [[ -n "${4:-}" ]]; then
    echo "$4" >"$d/exit"; echo 1 >"$d/pid"
  else
    setsid bash "$T/x/agents.sh" _run "$1" </dev/null >/dev/null 2>&1 &
    pids+=($!); echo "$!" >"$d/pid"
  fi
}
watch_loop() { stall_watch loop "${1:-10}" "${2:-0}" "${3:-}"; }

# GitHub の様子の初め（PR 2件、main）
set_prs "300:$(sha 1)" "301:$(sha 2)"; set_main 10; set_compare
echo "- 運転：稼働中" >"$F/status.md"

echo "== 1. 設定（ZERO_NTFY_TOPIC）がなければ、何も見ず、何も送らない =="
add_agent 20261204T010000Z-developer-245 -6000
watch_loop
check "送らず、GitHub にも問い合わせない" '[[ $(nmsg) == 0 && ! -s "$F/gh.log" ]]'
zero_ntfy_topic="$topic"

echo "== 2. 担当がプッシュも最終報告もないまま90分動いている =="
watch_loop
check "1回送る（担当のID・役割・チケット番号・経過時間、チケットの URL）" '[[ $(nmsg) == 1 ]] && [[ "$(last .title)" == "ZERO：担当が止まっているようです（#245）" ]] && last .message | grep -q "担当 20261204T010000Z-developer-245（developer、#245）が100分、プッシュも最終報告もないまま" && [[ "$(last .click)" == "https://github.com/example/zero/issues/245" ]]'
watch_loop
check "同じ止まりは重ねて送らない" '[[ $(nmsg) == 1 ]]'
add_agent 20261204T020000Z-reviewer-250 -3000
add_agent 20261204T020000Z-developer-251 -9000 "" 0
watch_loop
check "90分に満たない担当と、終わった（最終報告のある）担当は送らない" '[[ $(nmsg) == 1 ]]'
rm -rf "$st/agents/20261204T020000Z-reviewer-250" "$st/agents/20261204T020000Z-developer-251"

echo "== 3. 担当のプッシュは、git の記録から読む（作業コピーの git は動かさない） =="
G init -q --bare -b main "$T/origin.git"
G clone -q "$T/origin.git" "$T/repo" 2>/dev/null
G -C "$T/repo" commit -q --allow-empty -m seed
G -C "$T/repo" push -q origin HEAD:main
G -C "$T/repo" worktree add -q -b dev/260-x "$T/repo/.claude/worktrees/w-a" main
wt="$T/repo/.claude/worktrees/w-a"
add_agent 20261204T030000Z-developer-260 -7000 "$wt"
G -C "$wt" commit -q --allow-empty -m "作業"
G -C "$wt" push -q -u origin dev/260-x 2>/dev/null
watch_loop
check "起動から90分を過ぎても、プッシュしたばかりなら送らない" '[[ $(nmsg) == 1 ]]'
reflog="$T/repo/.git/logs/refs/remotes/origin/dev/260-x"
old=$(( $(now) - 5500 ))
sed -i -E "s/ [0-9]+ ([+-][0-9]{4})\t/ ${old} \1\t/" "$reflog"
watch_loop
check "最後のプッシュから90分たったら、1回送る（最後のプッシュの時刻を書く）" '[[ $(nmsg) == 2 ]] && last .message | grep -q "^担当 20261204T030000Z-developer-260（developer、#260）が116分動いていますが、最後のプッシュ（.*）から91分、プッシュも最終報告もありません"'
# ブランチなし（HEAD のコミット）で git push origin HEAD:<ブランチ> とした担当
G -C "$wt" switch -q --detach
G -C "$wt" commit -q --allow-empty -m "ブランチなしの作業"
G -C "$wt" push -q origin HEAD:dev/260-x 2>/dev/null
watch_loop
check "ブランチなしで送ったプッシュも読む（送らない）" '[[ $(nmsg) == 2 ]]'
rm -rf "$st/agents/20261204T030000Z-developer-260"

echo "== 4. 同じチケットの担当が、起動し直された後に再び止まった（2回目） =="
# #245 の1人目（知らせ済み）のプロセスが消えた（中断）。2人目を起動し直した
kill "${pids[0]}" 2>/dev/null; wait "${pids[0]}" 2>/dev/null
add_agent 20261204T050000Z-developer-245 -5500
# #270 は、1人目が時間切れで終わり（知らせていない）、2人目が止まった。ほかのチケット・役割の担当は数えない
add_agent 20261204T040000Z-developer-270 -20000 "" 124
add_agent 20261204T040000Z-reviewer-270 -20000 "" 124
add_agent 20261204T040000Z-developer-271 -20000 "" 124
add_agent 20261204T060000Z-developer-270 -5500
watch_loop
check "2回目であることを書いて送る（知らせた後に中断した担当の次）" 'grep "\"title\":\"ZERO：同じチケットの担当が再び止まっています（#245、2回目）\"" "$F/ntfy.log" | jq -r .message | grep -q "20261204T050000Z-developer-245"'
check "2回目であることを書いて送る（時間切れの担当の次。ほかの役割・チケットは数えない）" 'grep -q "\"title\":\"ZERO：同じチケットの担当が再び止まっています（#270、2回目）\"" "$F/ntfy.log" && [[ $(nmsg) == 4 ]]'
watch_loop
check "2回目も重ねて送らない" '[[ $(nmsg) == 4 ]]'
for p in "${pids[@]}"; do kill "$p" 2>/dev/null; done
rm -rf "$st/agents"/*

echo "== 5. PMの周は回るのに、実質の変化がない =="
: >"$F/log"
watch_loop
check "初めは、今の様子を基準として記録するだけ" '[[ $(nmsg) == 4 ]] && grep -q "^since=" "$st/stall-watch-progress"'
since=$(( $(now) - 6000 ))
sed -i "s/^since=.*/since=${since}/" "$st/stall-watch-progress"
watch_loop
check "90分たっても、PMの周が2回回っていなければ送らない（周が回らない止まりは別に知らせる）" '[[ $(nmsg) == 4 ]]'
for i in 1 2 3; do echo $(( since + i * 1200 )) >>"$st/stall-watch-pm-cycles"; done
add_agent 20261204T070000Z-developer-280 -600
watch_loop 10
check "周が回っているのに90分変化がなければ、1回送る（周の数・動いている担当、PR の一覧の URL）" '[[ $(nmsg) == 5 ]] && [[ "$(last .title)" == "ZERO：連続運転が進んでいません" ]] && last .message | grep -q "^PMの周は3回回っていますが、.*から100分、PR の更新・取り込みと main への実質のコミットがありません。" && last .message | grep -q "直近の周：作業なし" && last .message | grep -q "動いている担当：developer #280（10分）" && [[ "$(last .click)" == "https://github.com/example/zero/pulls" ]]'
watch_loop
check "同じ止まりは重ねて送らない" '[[ $(nmsg) == 5 ]]'
set_main 11; set_compare docs/status/STATUS.md docs/status/cycle-log.md docs/process/lessons.md
watch_loop
check "main に PMの周の記録だけが入っても、変化とみなさない" '[[ $(nmsg) == 5 ]] && grep -qx "since=${since}" "$st/stall-watch-progress" && grep -qx "main=$(sha 11)" "$st/stall-watch-progress"'
cp "$st/stall-watch-progress" "$F/progress.before"
touch "$F/gh-fail"
watch_loop
rm -f "$F/gh-fail"
check "GitHub に問い合わせられないときは、記録を変えず、送らない" '[[ $(nmsg) == 5 ]] && cmp -s "$F/progress.before" "$st/stall-watch-progress" && grep -q "集められませんでした" "$F/log"'
set_main 12; set_compare docs/status/STATUS.md src/Modules/Zero.Modules.Patients/Patient.cs
watch_loop
check "main に PMの周の記録の外のコミットが入ったら、変化とみなして数え直す" '! grep -qx "since=${since}" "$st/stall-watch-progress" && [[ $(nmsg) == 5 ]]'
# 止まりの始まりは、前の止まりと別の秒にずらす（同じ秒だと同じ止まりのキーになる。速いランナーでは同じ秒に動くため）
since=$(( $(now) - 6600 )); sed -i "s/^since=.*/since=${since}/" "$st/stall-watch-progress"
for i in 1 2; do echo $(( since + i * 1200 )) >>"$st/stall-watch-pm-cycles"; done
watch_loop 0
check "変化の後に、また止まったら、新しい止まりとして1回送る" '[[ $(nmsg) == 6 ]] && last .message | grep -q "直近の周：続けて次の周"'
set_prs "300:$(sha 1)" "301:$(sha 3)"
watch_loop
check "PR にプッシュされたら、変化とみなす" '! grep -qx "since=${since}" "$st/stall-watch-progress"'
since=$(( $(now) - 7200 )); sed -i "s/^since=.*/since=${since}/" "$st/stall-watch-progress"
set_prs "300:$(sha 1)"; set_main 13; set_compare src/x.cs
watch_loop
check "PR が取り込まれたら、変化とみなす" '! grep -qx "since=${since}" "$st/stall-watch-progress" && [[ $(nmsg) == 6 ]]'

echo "== 5b. 使用量の待ち・停止・緊急停止の間は、実質の変化がなくても送らない（PMの周が回っていないため） =="
# それぞれ、PMの周が2回回った後に90分を過ぎた止まりを作ってから、待ちの終了コードで見る（止まりの始まりは別の秒にずらす）
off=7800
for r in 12 11 15; do
  since=$(( $(now) - off )); off=$(( off + 600 ))
  sed -i "s/^since=.*/since=${since}/" "$st/stall-watch-progress"
  for i in 1 2; do echo $(( since + i * 1200 )) >>"$st/stall-watch-pm-cycles"; done
  : >"$F/gh.log"
  watch_loop "$r"
  check "終了コード ${r} の待ちの間は送らず、GitHub にも問い合わせず、止まりの始まりを今に進める" '[[ $(nmsg) == 6 ]] && ! grep -q "^gh " "$F/gh.log" && s=$(sed -n "s/^since=//p" "$st/stall-watch-progress") && (( s > since ))'
done
watch_loop 0
check "待ちが明けた最初の周では送らない（待ちの前の周を数えない）" '[[ $(nmsg) == 6 ]]'
since=$(( $(now) - 9600 )); sed -i "s/^since=.*/since=${since}/" "$st/stall-watch-progress"
for i in 1 2; do echo $(( since + i * 1200 )) >>"$st/stall-watch-pm-cycles"; done
watch_loop 13
watch_loop 1 1 ""
check "失敗・人が直す状態の周でも送らない（周が回らない止まりとして別に知らせる）" '[[ $(nmsg) == 6 ]] && grep -qx "since=${since}" "$st/stall-watch-progress"'
for p in "${pids[@]}"; do kill "$p" 2>/dev/null; done
rm -rf "$st/agents"/*

echo "== 6. 運転は稼働中なのに、PMの周が3時間回っていない（連続運転が待ちの理由を渡す） =="
touch "$F/gh-fail"   # 実質の変化の見張りは、ここでは動かさない
rm -f "$st/stall-watch-started"   # 5b の停止で、停止が明けた時刻（今）が基準になっているため消す
echo $(( $(now) - 11000 )) >>"$st/stall-watch-pm-cycles"
resume=$(( $(now) + 3600 ))
watch_loop 12 0 "$resume"
check "使用量の待ちであることと、再開の見込みを書いて、1回送る" '[[ $(nmsg) == 7 ]] && [[ "$(last .title)" == "ZERO：PMの周が3時間回っていません" ]] && last .message | grep -q "^運転は稼働中ですが、.*からPMの周が回っていません。" && last .message | grep -qF "待ちの理由：使用量の待ち（枠のリセットの後、$(TZ=Asia/Tokyo date -d "@$resume" "+%m-%d %H:%M")ごろに自動で再開する見込み）" && [[ "$(last .click)" == "https://github.com/example/zero" ]]'
watch_loop 12 0 "$resume"
watch_loop 13 0 ""
check "同じ止まりは、待ちの理由が変わっても重ねて送らない" '[[ $(nmsg) == 7 ]]'
echo $(( $(now) - 20000 )) >>"$st/stall-watch-pm-cycles"
watch_loop 11 0 ""
watch_loop 15 0 ""
check "運転設定の「停止」と、監視役の緊急停止の間は送らない" '[[ $(nmsg) == 7 ]]'
watch_loop 12 0 ""
check "停止が明けた最初の周が使用量の待ちでも、すぐには送らない（停止の前の周から数えない）" '[[ $(nmsg) == 7 ]]'
# 停止が明けてから3時間20分たった、とする
stop_end=$(( $(now) - 12000 )); echo "$stop_end" >"$st/stall-watch-started"
watch_loop 10 0 ""
check "停止が明けてから3時間たてば、作業なしの待ちであることを書いて送る（停止が明けた時刻を書く）" '[[ $(nmsg) == 8 ]] && [[ "$(last .title)" == "ZERO：PMの周が3時間回っていません" ]] && last .message | grep -qF "$(TZ=Asia/Tokyo date -d "@$stop_end" "+%m-%d %H:%M")からPMの周が回っていません" && last .message | grep -q "待ちの理由：作業なしの待ち"'
rm -f "$st/stall-watch-started"
echo $(( $(now) - 30000 )) >>"$st/stall-watch-pm-cycles"
watch_loop 1 1 ""
check "人が直す状態であることを書いて送る" '[[ $(nmsg) == 9 ]] && last .message | grep -q "待ちの理由：人が直す状態"'
echo $(( $(now) - 100 )) >>"$st/stall-watch-pm-cycles"
watch_loop 12 0 ""
check "PMの周が回ったばかりなら送らない" '[[ $(nmsg) == 9 ]]'
rm -f "$F/gh-fail"

echo "== 7. 連続運転が動いた記録（心拍）が3時間途絶えた（監視役の起動から見る） =="
stall_heartbeat
stall_watch external
check "心拍が新しければ送らない" '[[ $(nmsg) == 9 ]]'
hb=$(( $(now) - 11000 )); echo "$hb" >"$st/pm-loop-heartbeat"
stall_watch external
check "途絶えたら1回送る（仮想マシンで確かめること）" '[[ $(nmsg) == 10 ]] && [[ "$(last .title)" == "ZERO：連続運転が3時間動いていません" ]] && last .message | grep -q "systemctl status zero-pm-loop.service"'
stall_watch external
check "同じ止まりは重ねて送らない" '[[ $(nmsg) == 10 ]]'
echo "- 運転：停止（オーナー）" >"$F/status.md"
echo $(( $(now) - 12000 )) >"$st/pm-loop-heartbeat"
stall_watch external
check "運転設定が「停止」なら送らない" '[[ $(nmsg) == 10 ]]'
echo "- 運転：稼働中" >"$F/status.md"
touch "$F/curl-fail"
stall_watch external
rm -f "$F/curl-fail"
check "送れなければ記録せず、ログに書く" '[[ $(nmsg) == 10 ]] && grep -q "止まりの知らせを送れませんでした（curl の終了コード 7" "$F/log" && ! grep -q "^loop-silent:$(( $(now) - 12000 ))" "$st/stall-watch-sent"'
stall_watch external
check "届くようになったら、1回送る" '[[ $(nmsg) == 11 ]]'

echo "== 8. トピック名の扱い（owner-notify.sh の決まり） =="
check "トピック名は送る JSON の中だけにあり、curl の引数・ログに出ない" '[[ "$(jq -r .topic "$F/ntfy.log" | sort -u)" == "$topic" ]] && ! grep -q "$topic" "$F/curl-args.log" "$F/log" && grep -q "https://ntfy.sh/" "$F/curl-args.log"'
check "知らせたものは、状態のフォルダに1行ずつ記録する" '[[ $(wc -l <"$st/stall-watch-sent") == 11 ]]'
zero_ntfy_topic='bad topic/../x'
hb=$(( $(now) - 50000 )); echo "$hb" >"$st/pm-loop-heartbeat"
stall_watch external
check "トピック名の形が正しくなければ送らない" '[[ $(nmsg) == 11 ]]'

echo "== 9. 担当の作業コピーの記録にある、今より先の時刻はプッシュとして数えない =="
zero_ntfy_topic="$topic"
touch "$F/gh-fail"   # 実質の変化の見張りは、ここでは動かさない
add_agent 20261204T080000Z-developer-290 -6000 "$wt"
sed -i -E "s/ [0-9]+ ([+-][0-9]{4})\t/ 99999999999 \1\t/" "$reflog"
watch_loop
rm -f "$F/gh-fail"
check "未来の時刻のプッシュがあっても、起動から90分で送る" '[[ $(nmsg) == 12 ]] && [[ "$(last .title)" == "ZERO：担当が止まっているようです（#290）" ]] && last .message | grep -q "プッシュも最終報告もないまま動いています"'

echo "== 10. 担当の止まりは、まずPMが扱う（#311。docs/specs/agent-supervision.md の3.5） =="
touch "$F/gh-fail"   # 実質の変化の見張りは、ここでは動かさない
for p in "${pids[@]}"; do kill "$p" 2>/dev/null; done
rm -rf "$st/agents"/* "$st/pm-wake.log" "$st/pm-wake.txt"
date +%s >>"$st/stall-watch-pm-cycles"   # PMの周が回っている
# sup_agent <ID> <開始（今からの秒数）> [exit]：見張りが様子を読める担当（stream.jsonl と持ち時間がある）
sup_agent() { add_agent "$@"; echo '{"type":"system"}' >"$st/agents/$1/stream.jsonl"; echo "timebox_sec=3600" >>"$st/agents/$1/meta"; }
handed() { printf '%s\t無言\t%s\tdeveloper\t#1\tx\n' "$2" "$1" >>"$st/pm-wake.log"; }   # handed <ID> <渡した時刻>
acted() { mkdir -p "$st/agents/$1"; printf '%s %s\n' "$2" "$3" >>"$st/agents/$1/messages.log"; }   # acted <ID> <時刻> <keep 理由|queued f tell|stopped pm>
n0=$(nmsg); : >"$F/log"
sup_agent 20261205T010000Z-developer-401 -6000
watch_loop 10
check "見張りが様子を読める担当で、まだPMに渡していない止まりは知らせず、PMに任せたとログに書く（N1：見張りが「プッシュのないまま動いている」としてPMに渡す）" '[[ $(nmsg) == "$n0" ]] && grep -q "担当 20261205T010000Z-developer-401 の止まりはPMに任せました" "$F/log"'
echo "#	まだ渡していない行" >"$st/pm-wake.txt"; printf '無言\t20261205T010000Z-developer-401\n' >>"$st/pm-wake.txt"
watch_loop 10
check "pm-wake.txt に書いただけの出来事は、渡した時刻に数えない（1時間の数え始めは pm-wake.log に移った時刻）" '[[ $(nmsg) == "$n0" ]]'
handed 20261205T010000Z-developer-401 $(( $(now) - 1800 ))
watch_loop 10
check "PMに渡してから1時間たっていなければ知らせない" '[[ $(nmsg) == "$n0" ]]'
sed -i "s/^[0-9]*\t無言\t20261205T010000Z-developer-401/$(( $(now) - 3700 ))\t無言\t20261205T010000Z-developer-401/" "$st/pm-wake.log"
watch_loop 10
check "PMに渡してから1時間、PMが何も手を打っていなければ知らせる（理由を書く）" '[[ $(nmsg) == $(( n0 + 1 )) ]] && [[ "$(last .title)" == "ZERO：担当が止まっているようです（#401）" ]] && last .message | grep -q "知らせた理由：PMに知らせてから61分、PMが手を打っていません"'
watch_loop 10
check "同じ止まりは重ねて送らない" '[[ $(nmsg) == $(( n0 + 1 )) ]]'
j=0
for kind in keep tell wrapup stop; do
  j=$(( j + 1 )); aid="20261205T010000Z-developer-41$j"
  sup_agent "$aid" -6000
  handed "$aid" $(( $(now) - 3700 ))
  case "$kind" in
    keep) acted "$aid" $(( $(now) - 3000 )) "keep 全件の試験を実行中" ;;
    tell) acted "$aid" $(( $(now) - 3000 )) "queued 1-tell.txt tell" ;;
    wrapup) acted "$aid" $(( $(now) - 3000 )) "queued 1-wrapup.txt wrapup" ;;
    stop) acted "$aid" $(( $(now) - 3000 )) "stopped pm" ;;
  esac
done
watch_loop 10
check "PMが渡された後に keep・tell・wrapup・stop をしていれば知らせない" '[[ $(nmsg) == $(( n0 + 1 )) && $(grep -c "止まりはPMに任せました" "$F/log") -ge 4 ]] && grep -q "developer-414 の止まりはPMに任せました" "$F/log"'
sup_agent 20261205T010000Z-developer-420 -6000
acted 20261205T010000Z-developer-420 $(( $(now) - 5000 )) "keep 前の出来事への判断"
acted 20261205T010000Z-developer-420 $(( $(now) - 4000 )) "queued 1-wrapup-limit.txt wrapup-limit"
handed 20261205T010000Z-developer-420 $(( $(now) - 3700 ))
watch_loop 10
check "手を打った後に新しい出来事を渡したら、そこから数え直す（上限の区切りはPMの手当てに数えない）" '[[ $(nmsg) == $(( n0 + 2 )) ]] && [[ "$(last .title)" == "ZERO：担当が止まっているようです（#420）" ]]'
# ここまでの担当は終わったことにする（次の場合分けで数えないため）
for d in "$st"/agents/*/; do [[ -f "$d/exit" ]] || { echo 0 >"$d/exit"; }; done
# PMの周が回っていない間（運転設定の「停止」11・使用量の待ち12・緊急停止15・失敗）は、1回目の止まりでもすぐ知らせる
i=0
for r in 11 12 15 1; do
  i=$(( i + 1 ))
  sup_agent "20261205T010000Z-developer-43$i" -6000
  watch_loop "$r"
  check "PMの周が回っていない間（終了コード ${r}）の1回目の止まりは知らせる" '[[ $(nmsg) == $(( n0 + 2 + i )) ]] && last .message | grep -q "知らせた理由：PMの周が回っていない"'
  echo 0 >"$st/agents/20261205T010000Z-developer-43$i/exit"
done
echo $(( $(now) - 11000 )) >>"$st/stall-watch-pm-cycles"
sup_agent 20261205T010000Z-developer-440 -6000
watch_loop 10
check "直近のPMの周が ZERO_STALL_CYCLE_SEC より前なら、作業なしの待ちでも知らせる" '[[ $(nmsg) == $(( n0 + 7 )) ]] && [[ "$(last .title)" == "ZERO：担当が止まっているようです（#440）" ]]'
echo 0 >"$st/agents/20261205T010000Z-developer-440/exit"
date +%s >>"$st/stall-watch-pm-cycles"
add_agent 20261205T010000Z-developer-450 -6000   # stream.jsonl のない担当（この変更の前に起動した担当）
watch_loop 10
check "見張りが様子を読めない担当（stream.jsonl がない）の止まりは、今のとおり知らせる" '[[ $(nmsg) == $(( n0 + 8 )) ]] && last .message | grep -q "知らせた理由：見張りがこの担当の様子を読めない"'
echo 0 >"$st/agents/20261205T010000Z-developer-450/exit"
# 2回目：前の担当が「区切った（上限）」「止めた（区切りの猶予切れ）」なら数え、「区切った（PMの wrapup）」なら数えない
sup_agent 20261205T000000Z-developer-460 -20000 "" 0; printf 'deadline=1\nby=limit\n' >"$st/agents/20261205T000000Z-developer-460/wrapup"
sup_agent 20261205T010000Z-developer-460 -6000
sup_agent 20261205T000000Z-developer-461 -20000 "" 143; touch "$st/agents/20261205T000000Z-developer-461/stopped"; echo wrapup-timeout >"$st/agents/20261205T000000Z-developer-461/stopped_reason"
sup_agent 20261205T010000Z-developer-461 -6000
sup_agent 20261205T000000Z-developer-462 -20000 "" 0; printf 'deadline=1\nby=pm\n' >"$st/agents/20261205T000000Z-developer-462/wrapup"
sup_agent 20261205T010000Z-developer-462 -6000
watch_loop 10
check "前の担当が「区切った（上限）」「止めた（区切りの猶予切れ）」なら2回目として知らせる" 'grep -q "\"title\":\"ZERO：同じチケットの担当が再び止まっています（#460、2回目）\"" "$F/ntfy.log" && grep -q "\"title\":\"ZERO：同じチケットの担当が再び止まっています（#461、2回目）\"" "$F/ntfy.log"'
check "前の担当が「区切った（PMの wrapup）」なら2回目に数えず、PMに任せる" '! grep -q "#462" "$F/ntfy.log" && [[ $(nmsg) == $(( n0 + 10 )) ]]'
rm -f "$F/gh-fail"

echo "== 専用 VM の心拍を独立監視役から確認する =="
# shellcheck source=scripts/host/watch-wake-hosts.sh
. "$src/scripts/host/watch-wake-hosts.sh"
cat >"$T/bin/ssh" <<'EOF'
#!/usr/bin/env bash
case "${!#}" in
  zero-wake-m1|zero-wake-m2) cat "$ZT_FAKE_DIR/${!#}" ;;
  *) exit 1 ;;
esac
EOF
chmod +x "$T/bin/ssh"
mkdir -p "$HOME/.config/zero"
printf 'Host zero-wake-m1 zero-wake-m2\n' >"$HOME/.config/zero/wake-monitor.ssh"
zero_ntfy_topic="$topic"
n0="$(nmsg)"
printf '%s\n' "$(( $(now) - 12000 ))" >"$F/zero-wake-m1"
date +%s >"$F/zero-wake-m2"
watch_wake_hosts
check "m1 の古い心拍は m2 が元気でも知らせる" '[[ $(nmsg) == $(( n0 + 1 )) && "$(last .title)" == "ZERO：起こし役 m1 の停止" && "$(last .topic)" == "$topic" ]]'
watch_wake_hosts
check "同じ停止で通知を繰り返さない" '[[ $(nmsg) == $(( n0 + 1 )) ]]'
date +%s >"$F/zero-wake-m1"
rm -f "$F/zero-wake-m2"
watch_wake_hosts
check "復旧で記録を消し、SSH の一時失敗では知らせない" '[[ ! -e "$st/wake-monitor/m1.sent" && -e "$st/wake-monitor/m2.since" && $(nmsg) == $(( n0 + 1 )) ]]'
printf '%s\n' "$(( $(now) - 12000 ))" >"$st/wake-monitor/m2.since"
: >"$F/curl-fail"
watch_wake_hosts
check "通知に失敗しても送信済みにしない" '[[ ! -e "$st/wake-monitor/m2.sent" && $(nmsg) == $(( n0 + 1 )) ]]'
rm -f "$F/curl-fail"
watch_wake_hosts
check "m2 へ SSH できない状態が続けば、次の監視で通知を再試行する" '[[ $(nmsg) == $(( n0 + 2 )) && "$(last .title)" == "ZERO：起こし役 m2 の停止" ]]'

echo
echo "結果：成功 ${pass}、失敗 ${failn}"
(( failn == 0 ))
