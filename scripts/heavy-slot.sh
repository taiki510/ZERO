# shellcheck shell=bash
# 担当が手元で流す重い試験の同時実行の上限（#638）。scripts/verify.sh が source して使う。
# 同じ仮想マシンで、CIのランナーと複数の担当の verify.sh が重なると、負荷が跳ね上がってCIのジョブが打ち切られる。
# 重い区間（バックエンドのビルド・試験、コンテナのビルドと通し試験）に入る前に「枠」を1つ取り、枠が空くまで待つ。
#
#   heavy_slot_acquire <説明>   空いている枠を1つ取り、記述子9で持つ。全部ふさがっていれば、空くまで待つ
#   heavy_slot_release          枠を返す（記述子9を閉じる）
#
# 設定（環境変数）
#   ZERO_HEAVY_SLOTS     同時に流せる数（既定 1。1以上の整数）。2から1にした（#812）：CI のバックエンドの試験（同じ仮想マシンで
#                        2本まで。.github/workflows/ci.yml のテストの手順が、別の枠で抑える）と担当の手元の試験を合わせて、
#                        同時に3本までにするため。3本の CI と担当の2本が重なって、CI が35分の上限で打ち切られ続けた
#   ZERO_HEAVY_WAIT_MAX  待ちの上限（秒。既定 900。0以上の整数）。超えたら試験を流さずに失敗で返す（verify は通らない）
#   ZERO_HEAVY_WAIT_UNTIL  待ちの締め切り（UNIX 時刻の秒。既定なし）。この時刻を過ぎたら、WAIT_MAX の前でも待つのをやめる。
#                        担当の終わりのフック（.claude/hooks/require-verify.sh）が、フックの時間の上限から逆算して渡す
#                        （待ちと試験の合計がフックの上限を超えて、フックごと打ち切られないように。#638 のレビュー）
#
# 待ちの上限・締め切りで止まったときは、終了コード 75（heavy_slot_wait_exhausted）で返す。設定の誤りなどほかの失敗は 1。
# verify.sh は set -e なのでこの終了コードのまま止まり、require-verify.sh は「試験を流していない」として失敗に数えずに止める。
#   ZERO_HEAVY_POLL      空きを見に行く間隔（秒。既定 5。1以上の整数）
#   ZERO_HEAVY_SLOT_DIR  枠のファイルを置く場所（既定 ~/.local/state/zero/heavy-slots。仮想マシンの担当で共通）
#
# 枠は、枠の数だけあるファイルへの flock（排他のロック）。ロックはファイルを開いたプロセスが終われば OS が外すので、
# 担当が区切り・時間切れで止められても（SIGKILL でも）残らない。後片付けは要らない。
# 枠を持ったまま動かすコマンドには 9>&- を付け、記述子を子に渡さない。dotnet build が裏に残す MSBuild のノードや
# ビルドサーバーが引き継ぐと、そのプロセスが終わるまで枠が外れないため（require-verify.sh の 8>&- と同じ理由）。
# flock がない端末（macOS の標準など。自律開発には使わない）では、上限なしで流すことを出力に出して進む。

heavy_slot_wait_exhausted=75

heavy_slot_acquire() {
  local what="${1:-重い試験}"
  local slots="${ZERO_HEAVY_SLOTS:-1}" max="${ZERO_HEAVY_WAIT_MAX:-900}" poll="${ZERO_HEAVY_POLL:-5}"
  local deadline="${ZERO_HEAVY_WAIT_UNTIL:-}"
  local dir="${ZERO_HEAVY_SLOT_DIR:-$HOME/.local/state/zero/heavy-slots}"
  local start i waited reported=0 next_report

  if ! [[ "$slots" =~ ^[1-9][0-9]*$ ]]; then
    echo "heavy-slot: ZERO_HEAVY_SLOTS は1以上の整数にしてください（今は「$slots」）" >&2; return 1
  fi
  if ! [[ "$max" =~ ^[0-9]+$ ]]; then
    echo "heavy-slot: ZERO_HEAVY_WAIT_MAX は0以上の整数（秒）にしてください（今は「$max」）" >&2; return 1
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
    for ((i = 1; i <= slots; i++)); do
      # >> で開く（> だと、ほかの担当が持っている枠のファイルの中身＝誰が持っているかを消してしまう）
      exec 9>>"$dir/slot-$i" || { echo "heavy-slot: 枠のファイルを開けません（$dir/slot-$i）" >&2; return 1; }
      if flock -n 9; then
        waited=$((SECONDS - start))
        # 誰が持っているかを書いておく（待つ側が出力に出す。枠を持っている間だけ書き換える）
        printf 'pid=%s 取った時刻=%s 作業コピー=%s 区間=%s\n' "$$" "$(date '+%F %T')" "$PWD" "$what" >"$dir/slot-$i"
        echo "heavy-slot: 枠 ${i}/${slots} を取りました（${what}。待った時間 ${waited}秒）"
        return 0
      fi
      exec 9>&-
    done
    waited=$((SECONDS - start))
    if (( reported == 0 )); then
      reported=1
      echo "heavy-slot: 重い試験の枠（${slots}つ）がすべて使われているので、空くまで待ちます（${what}。待ちの上限 ${max}秒${deadline:+。締め切り $(date -d "@$deadline" '+%F %T' 2>/dev/null || echo "$deadline")}）。今の持ち主："
      for ((i = 1; i <= slots; i++)); do
        printf '  枠 %d: %s\n' "$i" "$(head -n1 "$dir/slot-$i" 2>/dev/null)"
      done
    elif (( waited >= next_report )); then
      echo "heavy-slot: まだ待っています（${waited}秒）"
      next_report=$((next_report + 60))
    fi
    if (( waited >= max )); then
      echo "heavy-slot: 待ちの上限（${max}秒）に達したため、${what}を流さずに止めます。試験は流していないので、verify は通っていません。" >&2
      echo "heavy-slot: 少し時間をおいて流し直してください（上限は ZERO_HEAVY_WAIT_MAX で変えられます）。" >&2
      return "$heavy_slot_wait_exhausted"
    fi
    if [[ -n "$deadline" ]] && (( $(date +%s) >= deadline )); then
      echo "heavy-slot: 待ちの上限（締め切り。${waited}秒待った）に達したため、${what}を流さずに止めます。試験は流していないので、verify は通っていません。" >&2
      echo "heavy-slot: 締め切りは、担当の終わりのフックが、フックの時間の上限から逆算して決めています。少し時間をおいて終えようとし直してください。" >&2
      return "$heavy_slot_wait_exhausted"
    fi
    sleep "$poll"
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
