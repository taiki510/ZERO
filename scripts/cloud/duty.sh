# shellcheck shell=bash
# 当番の記録（docs/status/duty.md）を読む・書き換える関数（ADR-0046）。クラウドの PM の周の始め
# （scripts/cloud/pm-cycle-start.sh）と交代（scripts/cloud/duty-handover.sh）、仮想マシンの起こし役
# （scripts/host/cloud-wake.sh）が読み込む。記録の中身は文字列で受け渡す（origin の main から読んだもの）。
#
# 記録の形（1項目1行）：
#   - 当番：<呼び名>
#   - 交代の順：<呼び名> <呼び名> …
#   - 上限の待ち：<呼び名>=<UTC のリセット予定時刻 2026-12-15T03:00Z> …（起動はその2分後から）
#   - 前の交代：<自由な文>
# 呼び名は英小文字で始まる16文字までの英小文字・数字・_・-。形の違うものは無いものとして扱う。

duty_name_re='^[a-z][a-z0-9_-]{0,15}$'

# duty_field <項目名> <記録>：「- <項目名>：」の行の値（前後の空白を除く）。行がなければ 1 を返す
duty_field() {
  local line
  line="$(grep -m 1 "^- $1：" <<<"$2")" || return 1
  line="${line#- "$1"：}"
  line="${line#"${line%%[![:space:]]*}"}"
  line="${line%"${line##*[![:space:]]}"}"
  printf '%s\n' "$line"
}

# duty_epoch <UTC の時刻（2026-12-15T03:00Z）>：Unix 時刻（GNU と BSD の date のどちらでも）。形が違えば 1
duty_epoch() {
  [[ "$1" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}Z$ ]] || return 1
  date -u -d "${1%Z}:00" +%s 2>/dev/null || date -u -j -f '%Y-%m-%dT%H:%M:%S' "${1%Z}:00" +%s 2>/dev/null
}

# duty_iso <Unix 時刻>：UTC の時刻（2026-12-15T03:00Z の形）
duty_iso() {
  date -u -d "@$1" +%Y-%m-%dT%H:%MZ 2>/dev/null || date -u -r "$1" +%Y-%m-%dT%H:%MZ
}

# cloud_stop_reason <origin の main の STATUS.md の本文>：止まっていれば理由を出して 0、止まっていなければ 1、
# 運転設定を読めなければ 2 を返す。監視役の緊急停止（audit-stop の Issue。ADR-0017）を先に見る。GitHub に問い合わせ
# られないときは、scripts/pm-cycle.sh と同じく緊急停止はないものとして運転設定を見る。運転設定は「- 運転：」の行の
# 括弧より前だけを見る（周の始め pm-cycle-start.sh と、担当を起こす・取り込む直前の duty-check.sh が使う）
cloud_stop_reason() {
  local stop op
  stop="$(timeout 60 gh issue list --label audit-stop --state open --json number --jq 'map(.number) | join(",")' 2>/dev/null)"
  if [[ "$stop" =~ ^[0-9]+(,[0-9]+)*$ ]]; then
    echo "監視役の緊急停止 #${stop//,/、#}"
    return 0
  fi
  op="$(grep -m 1 '^- 運転：' <<<"$1")" || return 2
  op="${op#- 運転：}"
  op="${op%%（*}"
  if [[ "$op" == *停止* ]]; then
    echo "運転設定が停止"
    return 0
  fi
  return 1
}

# duty_members <記録>：交代の順の呼び名（1行に1人）
duty_members() {
  local m
  for m in $(duty_field 交代の順 "$1" || true); do
    [[ "$m" =~ $duty_name_re ]] && echo "$m"
  done
  return 0
}

# duty_reset_at <呼び名> <記録>：記録されたリセット予定時刻（Unix 時刻）。なければ何も出さない
duty_reset_at() {
  local item
  for item in $(duty_field 上限の待ち "$2" || true); do
    if [[ "${item%%=*}" == "$1" ]]; then
      duty_epoch "${item#*=}" || true
      return 0
    fi
  done
  return 0
}

# duty_wait_until <呼び名> <記録>：利用枠への反映を待つ2分を加えた時刻（Unix 時刻）
duty_wait_until() {
  local reset
  reset="$(duty_reset_at "$1" "$2")"
  if [[ -n "$reset" ]]; then printf '%s\n' "$((reset + 120))"; fi
}

# duty_next <自分> <記録> <今の Unix 時刻>：交代の順で自分の次から1周たどり、上限で待っていない（待ちの時刻を
# 過ぎた）最初の人。自分は選ばない。自分が順にいなければ先頭から。いなければ何も出さない
duty_next() {
  local ms i n start=0 m t
  # shellcheck disable=SC2207
  ms=($(duty_members "$2"))
  n=${#ms[@]}
  for (( i = 0; i < n; i++ )); do
    if [[ "${ms[$i]}" == "$1" ]]; then start=$(( i + 1 )); break; fi
  done
  for (( i = 0; i < n; i++ )); do
    m="${ms[$(( (start + i) % n ))]}"
    [[ "$m" == "$1" ]] && continue
    t="$(duty_wait_until "$m" "$2")"
    if [[ -z "$t" ]] || (( t <= $3 )); then
      echo "$m"
      return 0
    fi
  done
  return 0
}

# 交代の状態と時刻は main に残す。再起動した起こし役も同じ時刻を使う。
duty_drain_since() {
  local value
  value="$(duty_field 交代準備 "$2" || true)"
  [[ "${value%%=*}" == "$1" && "${value#*=}" =~ ^[0-9]{10}$ ]] && printf '%s\n' "${value#*=}"
}

duty_not_before() {
  local value
  value="$(duty_field 起動可能時刻 "$2" || true)"
  [[ "${value%%=*}" == "$1" && "${value#*=}" =~ ^[0-9]{10}$ ]] && printf '%s\n' "${value#*=}"
}

duty_preferred_ready() {
  local preferred wait
  preferred="$(duty_field 優先 "$2" || true)"
  [[ "$preferred" =~ $duty_name_re && "$preferred" != "$1" ]] || return 1
  duty_members "$2" | grep -qxF -- "$preferred" || return 1
  wait="$(duty_wait_until "$preferred" "$2")"
  [[ -z "$wait" ]] || (( wait <= $3 )) || return 1
  printf '%s\n' "$preferred"
}

# duty_set <項目名> <値> <記録>：その項目の行を書き換えた記録。行がなければ末尾に足す
duty_set() {
  local out
  if grep -q "^- $1：" <<<"$3"; then
    out="$(NAME="$1" VALUE="$2" awk 'index($0, "- " ENVIRON["NAME"] "：") == 1 && !done { print "- " ENVIRON["NAME"] "：" ENVIRON["VALUE"]; done = 1; next } { print }' <<<"$3")"
  else
    out="$(printf '%s\n- %s：%s' "$3" "$1" "$2")"
  fi
  printf '%s\n' "$out"
}
