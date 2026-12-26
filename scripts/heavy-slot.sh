# shellcheck shell=bash
# 担当が手元で流す重い試験の同時実行の上限（#638）。scripts/verify.sh が source して使う。
# 同じ仮想マシンで複数の担当の verify.sh が重なると、負荷が跳ね上がり、試験が時間の上限で打ち切られる。
# 重い区間（バックエンドのビルド・試験、コンテナのビルドと通し試験）に入る前に「枠」を1つ取り、枠が空くまで待つ。
#
#   heavy_slot_acquire <説明>   空いている枠を1つ取り、記述子9で持つ。全部ふさがっているか、先に待っている人がいれば、順番を待つ
#   heavy_slot_release          枠を返す（記述子9を閉じる）
#
# 設定（環境変数）
#   ZERO_HEAVY_SLOTS     同時に流せる数（既定 1。1以上の整数）。CI が同じ仮想マシンで動いていたとき、CI の2本と合わせて3本までに
#                        するため、2から1にした（#812）。CI は GitHub のホストランナーに移り（ADR-0061）、この枠を通さない（#1054）
#   ZERO_HEAVY_WAIT_MAX  待ちの上限（秒。既定 3600。0以上の整数）。超えたら試験を流さずに失敗で返す（verify は通らない）。
#                        全件の試験1本が枠を40〜50分持つことがあり、900秒では前の1本が終わるのも待てなかったので延ばした（#1223）
#   ZERO_HEAVY_WAIT_UNTIL  待ちの締め切り（UNIX 時刻の秒。既定なし）。この時刻を過ぎたら、WAIT_MAX の前でも待つのをやめる。
#                        担当の終わりのフック（.claude/hooks/require-verify.sh）が、フックの時間の上限から逆算して渡す
#                        （待ちと試験の合計がフックの上限を超えて、フックごと打ち切られないように。#638 のレビュー）
#
# 待ちの上限・締め切りで止まったときは、終了コード 75（heavy_slot_wait_exhausted）で返す。設定の誤りなどほかの失敗は 1。
# verify.sh は set -e なのでこの終了コードのまま止まり、require-verify.sh は「試験を流していない」として失敗に数えずに止める。
#   ZERO_HEAVY_POLL      空きを見に行く間隔（秒。既定 5。1以上の整数）
#   ZERO_HEAVY_SLOT_DIR  枠のファイルを置く場所（既定 ~/.local/state/zero/heavy-slots。仮想マシンの担当で共通）
#
# 枠は、枠の数だけあるファイル（slot-<番号>）への flock（排他のロック）。ロックはファイルを開いたプロセスが終われば OS が外すので、
# 担当が区切り・時間切れで止められても（SIGKILL でも）残らない。後片付けは要らない。
# 枠を持ったまま動かすコマンドには 9>&- を付け、記述子を子に渡さない。dotnet build が裏に残す MSBuild のノードや
# ビルドサーバーが引き継ぐと、そのプロセスが終わるまで枠が外れないため（require-verify.sh の 8>&- と同じ理由）。
# flock がない端末（macOS の標準など。自律開発には使わない）では、上限なしで流すことを出力に出して進む。
#
# 順番（#1223）：待つ人は番号札（wait-<番号>。番号は今ある札の最大＋1）を作り、待つ間は記述子7で flock し続ける。
# 自分より小さい番号の「ロックされている札」がなくなった人だけが、枠を取りに行く。
#   - 待っていた人が終わった・止められたら、札のロックは OS が外す。ロックのない札は数えないので、後ろを止めない。
#   - 待ちの上限や締め切りで止まった人の札は、ファイルだけ残る。同じ作業コピーから heavy_slot_keep 秒のうちに待ち直すと、
#     その番号に戻れる（戻らない間は数えない）。フックの待ちは約9分で打ち切られるので、これがないと、し直すたびに最後尾に
#     回り、いつまでも順番が来ない。
#   - 札を作る・数える・枠を取る・札を捨てる操作は、queue.lock（記述子6。一瞬だけ持つ）の中で行う。

heavy_slot_wait_exhausted=75
heavy_slot_keep=1800

# 札 $1 を、今も待っている人が持っているか（queue.lock の中で呼ぶ。記述子5は確かめる間だけ使う）
heavy_slot_ticket_live() {
  local live=1
  { exec 5>>"$1"; } 2>/dev/null || return 1
  flock -n 5 || live=0
  exec 5>&-
  return "$live"
}

# 1回分の試み（heavy_slot_acquire の局所変数を使う）。取れたら 0、順番か空きがまだなら 1、続けられない誤りは 2
heavy_slot_try() {
  local f n max=0 mine="" now seen where i
  exec 6>>"$dir/queue.lock" || { echo "heavy-slot: 順番のファイルを開けません（$dir/queue.lock）" >&2; return 2; }
  # 持つのは一瞬なので、ふつうは待たない。取れなければ、この回は見送る
  if ! flock -w 10 6; then exec 6>&-; return 1; fi
  now="$(date +%s)"

  if [[ -z "$ticket" ]]; then
    for f in "$dir"/wait-*; do
      n="${f##*/wait-}"
      [[ "$n" =~ ^[1-9][0-9]{0,15}$ ]] || continue
      if (( n > max )); then max=$n; fi
      if heavy_slot_ticket_live "$f"; then continue; fi
      seen="" where=""
      read -r seen where <"$f" || true
      if [[ "$seen" =~ ^[1-9][0-9]{0,11}$ ]] && (( now >= seen && now - seen <= heavy_slot_keep )); then
        if [[ "$where" == "$PWD" ]] && { [[ -z "$mine" ]] || (( n < mine )); }; then mine=$n; fi
      else
        rm -f "$f"
      fi
    done
    n="${mine:-$((max + 1))}"
    if ! exec 7>>"$dir/wait-$n" || ! flock -n 7; then
      echo "heavy-slot: 番号札を作れません（$dir/wait-$n）" >&2; exec 6>&-; return 2
    fi
    ticket=$n
    if [[ -n "$mine" ]]; then echo "heavy-slot: 前に待っていた順番（番号 ${ticket}）に戻りました"; fi
  fi
  # 待っている時刻を書き直す（待ち直しで順番に戻れる期限の起点）
  printf '%s %s\n' "$now" "$PWD" >"$dir/wait-$ticket"

  ahead=0
  for f in "$dir"/wait-*; do
    n="${f##*/wait-}"
    [[ "$n" =~ ^[1-9][0-9]{0,15}$ ]] || continue
    if (( n < ticket )) && heavy_slot_ticket_live "$f"; then ahead=$((ahead + 1)); fi
  done
  if (( ahead == 0 )); then
    for ((i = 1; i <= slots; i++)); do
      # >> で開く（> だと、ほかの担当が持っている枠のファイルの中身＝誰が持っているかを消してしまう）
      exec 9>>"$dir/slot-$i" || { echo "heavy-slot: 枠のファイルを開けません（$dir/slot-$i）" >&2; exec 6>&- 7>&-; return 2; }
      if flock -n 9; then
        got=$i
        rm -f "$dir/wait-$ticket"
        exec 7>&- 6>&-
        return 0
      fi
      exec 9>&-
    done
  fi
  exec 6>&-
  return 1
}

heavy_slot_acquire() {
  local what="${1:-重い試験}"
  local slots="${ZERO_HEAVY_SLOTS:-1}" max_wait="${ZERO_HEAVY_WAIT_MAX:-3600}" poll="${ZERO_HEAVY_POLL:-5}"
  local deadline="${ZERO_HEAVY_WAIT_UNTIL:-}"
  local dir="${ZERO_HEAVY_SLOT_DIR:-$HOME/.local/state/zero/heavy-slots}"
  local start i waited reported=0 next_report ticket="" ahead=0 got="" rc

  if ! [[ "$slots" =~ ^[1-9][0-9]*$ ]]; then
    echo "heavy-slot: ZERO_HEAVY_SLOTS は1以上の整数にしてください（今は「$slots」）" >&2; return 1
  fi
  if ! [[ "$max_wait" =~ ^[0-9]+$ ]]; then
    echo "heavy-slot: ZERO_HEAVY_WAIT_MAX は0以上の整数（秒）にしてください（今は「$max_wait」）" >&2; return 1
  fi
  if ! [[ "$poll" =~ ^[1-9][0-9]*$ ]]; then
    echo "heavy-slot: ZERO_HEAVY_POLL は1以上の整数（秒）にしてください（今は「$poll」）" >&2; return 1
  fi
  if [[ -n "$deadline" ]] && ! [[ "$deadline" =~ ^[0-9]+$ ]]; then
    echo "heavy-slot: ZERO_HEAVY_WAIT_UNTIL は UNIX 時刻の秒（0以上の整数）にしてください（今は「$deadline」）" >&2; return 1
  fi
  if ! command -v flock >/dev/null 2>&1; then
    echo "heavy-slot: flock がないため、同時実行の上限なしで流します（${what}）" >&2
    return 0
  fi
  if ! mkdir -p "$dir" 2>/dev/null; then
    echo "heavy-slot: 枠のファイルを置く場所を作れません（$dir）" >&2; return 1
  fi

  start=$SECONDS
  next_report=60
  while :; do
    rc=0
    heavy_slot_try || rc=$?
    waited=$((SECONDS - start))
    if (( rc == 0 )); then
      # 誰が持っているかを書いておく（待つ側が出力に出す。枠を持っている間だけ書き換える）
      printf 'pid=%s 取った時刻=%s 作業コピー=%s 区間=%s\n' "$$" "$(date '+%F %T')" "$PWD" "$what" >"$dir/slot-$got"
      echo "heavy-slot: 枠 ${got}/${slots} を取りました（${what}。待った時間 ${waited}秒）"
      return 0
    elif (( rc == 2 )); then
      return 1
    fi
    if (( reported == 0 )); then
      reported=1
      echo "heavy-slot: 重い試験の枠（${slots}つ）がすべて使われているか、先に待っている人がいるので、順番が来て空くまで待ちます（${what}。先に待っている人 ${ahead}人。待ちの上限 ${max_wait}秒${deadline:+。締め切り $(date -d "@$deadline" '+%F %T' 2>/dev/null || echo "$deadline")}）。今の持ち主："
      for ((i = 1; i <= slots; i++)); do
        printf '  枠 %d: %s\n' "$i" "$(head -n1 "$dir/slot-$i" 2>/dev/null)"
      done
    elif (( waited >= next_report )); then
      echo "heavy-slot: まだ待っています（${waited}秒。先に待っている人 ${ahead}人）"
      next_report=$((next_report + 60))
    fi
    if (( waited >= max_wait )); then
      exec 7>&-
      echo "heavy-slot: 待ちの上限（${max_wait}秒）に達したため、${what}を流さずに止めます。試験は流していないので、verify は通っていません。" >&2
      echo "heavy-slot: 流し直してください。同じ作業コピーから$((heavy_slot_keep / 60))分以内に流し直せば、今の順番に戻ります（上限は ZERO_HEAVY_WAIT_MAX で変えられます）。" >&2
      return "$heavy_slot_wait_exhausted"
    fi
    if [[ -n "$deadline" ]] && (( $(date +%s) >= deadline )); then
      exec 7>&-
      echo "heavy-slot: 待ちの上限（締め切り。${waited}秒待った）に達したため、${what}を流さずに止めます。試験は流していないので、verify は通っていません。" >&2
      echo "heavy-slot: 締め切りは、担当の終わりのフックが、フックの時間の上限から逆算して決めています。終えようとし直してください（$((heavy_slot_keep / 60))分以内なら、今の順番に戻ります）。" >&2
      return "$heavy_slot_wait_exhausted"
    fi
    # 札の記述子7を sleep に渡さない（待つ人が SIGKILL で止められた後も、sleep が終わるまで札が残って後ろを止めるため）
    sleep "$poll" 7>&-
  done
}

heavy_slot_release() {
  exec 9>&-
}

# 直接動かしたとき（#807）：bash scripts/heavy-slot.sh run <説明> -- <コマンド> [引数…]
# 枠を1つ取ってからコマンドを動かし、終わったら枠を返して、コマンドの終了コードで終わる。担当が verify.sh の外で重い試験
# （dotnet test・dotnet build の全体、不安定な試験を確かめるための繰り返し、コンテナのビルド）を流すときに使う。繰り返すときは
# 1回ごとにこれを通す（全部を1つの枠で包むと、その間ほかの担当とフックの verify が待たされる）。待ちの上限・締め切りで止まったら、
# コマンドを動かさずに終了コード 75。コマンドには記述子9を渡さない（上の 9>&- と同じ理由）。引数の誤りは終了コード 2
if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
  if [[ "${1:-}" != run || -z "${2:-}" || "${3:-}" != -- || $# -lt 4 ]]; then
    echo "使い方：bash scripts/heavy-slot.sh run <説明> -- <コマンド> [引数…]" >&2
    exit 2
  fi
  heavy_slot_what=$2
  shift 3
  heavy_slot_acquire "$heavy_slot_what" >&2 || exit $?
  "$@" 9>&-
  heavy_slot_rc=$?
  heavy_slot_release
  exit "$heavy_slot_rc"
fi
