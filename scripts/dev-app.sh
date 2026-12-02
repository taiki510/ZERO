#!/usr/bin/env bash
# 作業コピーごとに、架空データ入りでアプリ（API・画面・DB）を起動する（#164、ADR-0019。使い方は .claude/skills/dev-app/SKILL.md）。
#
# 使い方: scripts/dev-app.sh <コマンド>
#   up       ビルドして起動し、架空のデータを入れ、ブラウザで開くURLとログインの情報を出す（何度動かしてもよい）
#   url      ブラウザで開くURL（http://127.0.0.1:<ポート>/）を1行で出す。起動していなければ終了コード1
#   status   コンテナの状態とURL
#   code     2つ目の要素のワンタイムコード（6桁）を出す。--next を付けると、次の30秒の刻みまで待ってから出す
#   login    架空の利用者でログインできるかをAPIで確かめる（利用者ID を省くと dev-doctor）
#   logs     アプリのログ（docker compose logs の引数をそのまま渡せる。例: logs --tail 50）
#   psql     作業コピーのDBに psql でつなぐ（管理用の利用者。引数はそのまま psql に渡す）
#   stop     止める（コンテナとDBの中身は残す。up で再開）
#   down     コンテナを消す（DBの中身は残す）
#   destroy  コンテナ・DBの中身・この作業コピー用にビルドしたイメージを消す
#   name     この作業コピーの compose のプロジェクト名を出す
#   config   重ね合わせた後の compose の構成を JSON で出す（docker compose config。試験と確かめ用）
#
# 作業コピーの分け方：compose のプロジェクト名を、作業コピーの絶対パスから決める（zero-wt-<フォルダ名>-<パスのSHA-256の先頭8桁>）。
# コンテナ・ネットワーク・DBのボリューム・イメージの名前はプロジェクト名で分かれる。アプリのポートは、ホストの 127.0.0.1 の空いている
# ポートを Docker が割り当てる（deploy/compose.worktree.yaml）。DBのポートはホストに出さない。
# 共有の開発用DB（プロジェクト zero、deploy/compose.yaml の db）と CI のDBには触れない：このスクリプトは必ず -p で別のプロジェクト名を渡し、
# その名前が zero なら止まる。
#
# 架空の利用者のパスワードと2つ目の要素の鍵は開発専用の値（src/Zero.Api/DevelopmentSeed.cs と同じ。試験で照合する）。
# 本番の構成では使えない（--seed-dev-data は開発・試験の環境名と開発用DBの資格情報のときだけ動く）。
set -euo pipefail

readonly DEV_TENANT="kakuu-dev"
readonly DEV_PASSWORD="Kakuu-Pass-Dev01"
readonly DEV_SECOND_FACTOR_TEXT="Kakuu-Pass-Totp00001"
readonly DEV_USERS="dev-admin dev-doctor dev-nurse dev-dietitian dev-clerk"

die() { printf 'dev-app: %s\n' "$*" >&2; exit 1; }

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
# 作業コピーの根は、このスクリプトの1つ上（リンクをたどった実際のパス。同じ作業コピーを別の名前で開いても同じプロジェクト名になる）。
root="$(cd "$script_dir/.." && pwd -P)"
[[ -f "$root/deploy/compose.yaml" && -f "$root/deploy/compose.worktree.yaml" ]] || die "作業コピーの場所が分かりません: $root"

project_name() {
  local base hash
  base="$(basename "$1" | tr '[:upper:]' '[:lower:]' | tr -c 'a-z0-9\n' '-' | sed -e 's/--*/-/g' -e 's/^-//' -e 's/-$//' | cut -c1-30)"
  base="${base%-}"
  hash="$(printf '%s' "$1" | sha256sum | cut -c1-8)"
  printf 'zero-wt-%s-%s\n' "${base:-x}" "$hash"
}

project="$(project_name "$root")"
# 共有の開発用DB（deploy/compose.yaml の name: zero）と同じプロジェクトには、どんな場合も向けない。
[[ "$project" =~ ^zero-wt-[a-z0-9-]+-[0-9a-f]{8}$ ]] || die "プロジェクト名が想定の形ではありません: $project"
[[ "$project" != "zero" ]] || die "共有の開発用DBのプロジェクト名にはしません"

compose() {
  docker compose -p "$project" -f "$root/deploy/compose.yaml" -f "$root/deploy/compose.worktree.yaml" --profile app "$@"
}

app_url() {
  local mapped
  mapped="$(compose port app 8080 2>/dev/null)" || return 1
  [[ "$mapped" =~ ^127\.0\.0\.1:([0-9]+)$ ]] || return 1
  printf 'http://127.0.0.1:%s/\n' "${BASH_REMATCH[1]}"
}

totp_code() {
  # RFC 6238（HMAC-SHA1、30秒、6桁）。src/Modules/Zero.Modules.Access/OneTimeCode.cs と同じ計算。
  # 引数: 刻みをずらす数（0 なら今の刻み）。出力: "<コード> <この刻みの残り秒>"
  command -v python3 >/dev/null 2>&1 || die "python3 が要ります（ワンタイムコードの計算）"
  python3 -I -c '
import hmac, hashlib, struct, sys, time
secret = sys.argv[1].encode("ascii")
now = time.time()
step = int(now // 30) + int(sys.argv[2])
h = hmac.new(secret, struct.pack(">q", step), hashlib.sha1).digest()
o = h[-1] & 0x0F
b = ((h[o] & 0x7F) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3]
print("%06d %d" % (b % 1000000, max(0, int((step + 1) * 30 - now))))
' "$DEV_SECOND_FACTOR_TEXT" "${1:-0}"
}

print_info() {
  local url="$1"
  cat <<EOF

起動しました（プロジェクト $project）。
  ブラウザで開くURL : $url
  医療機関コード    : $DEV_TENANT
  利用者ID          : ${DEV_USERS// /・}（職種ごとに1人。dev-admin は管理者で、診療の操作はできない）
  パスワード        : $DEV_PASSWORD（全員共通。開発専用の値）
  ワンタイムコード  : scripts/dev-app.sh code で出す（同じ利用者で続けてログインするときは code --next）
  患者              : まだ入っていない（患者のモジュール #87 と生成器 #91 の後）
止める: scripts/dev-app.sh stop ／ 消す: scripts/dev-app.sh destroy
EOF
}

cmd_up() {
  command -v curl >/dev/null 2>&1 || die "curl が要ります"
  printf 'dev-app: ビルドして起動します（プロジェクト %s。初回は数分かかります）\n' "$project"
  compose up -d --build --quiet-pull app
  local url
  url="$(app_url)" || die "アプリのポートが分かりません（scripts/dev-app.sh logs で確かめてください）"
  local i
  for i in $(seq 1 120); do
    if curl -fs -o /dev/null --max-time 2 "${url}healthz"; then
      break
    fi
    [[ "$i" -lt 120 ]] || die "アプリが2分以内に応答しませんでした（scripts/dev-app.sh logs で確かめてください）"
    sleep 1
  done
  printf 'dev-app: 架空のデータを入れます\n'
  # 移行のサービス（所有者の接続と環境名 LocalCompose を持つ）で、運用者の手順 --seed-dev-data を動かす。
  compose run --rm --no-deps app-migrate --seed-dev-data
  print_info "$url"
}

cmd_login() {
  local user="${1:-dev-doctor}" url jar code status
  url="$(app_url)" || die "起動していません（scripts/dev-app.sh up）"
  jar="$(mktemp)"
  trap 'rm -f "$jar"' RETURN
  # 利用者IDは JSON に埋め込むので、利用者IDの形（LoginId.Pattern）に限る。
  [[ "$user" =~ ^[a-z0-9][a-z0-9._-]{2,63}$ ]] || die "利用者IDの形ではありません: $user"
  # 未ログインの GET /api/auth/session は 401 を返し、偽造リクエスト対策のトークンを Cookie で渡す。
  curl -sS -o /dev/null -c "$jar" "${url}api/auth/session"
  local token
  token="$(awk '$6 == "XSRF-TOKEN" { print $7 }' "$jar")"
  [[ -n "$token" ]] || die "偽造リクエスト対策のトークンを受け取れませんでした"
  read -r code _ < <(totp_code 0)
  status="$(curl -sS -o /dev/null -w '%{http_code}' -b "$jar" -c "$jar" -H "X-XSRF-TOKEN: $token" -H 'Content-Type: application/json' \
    --data "{\"tenantCode\":\"$DEV_TENANT\",\"userId\":\"$user\",\"password\":\"$DEV_PASSWORD\",\"secondFactorCode\":\"$code\"}" \
    "${url}api/auth/login")"
  if [[ "$status" == "200" ]]; then
    printf 'dev-app: %s でログインできました（%s）。セッション：' "$user" "$url"
    curl -sS -b "$jar" "${url}api/auth/session"
    printf '\n'
  else
    die "$user でログインできませんでした（HTTP $status）。同じ30秒の刻みで同じ利用者が使ったコードは使えないので、少し待って試し直してください"
  fi
}

case "${1:-}" in
  up) cmd_up ;;
  url) app_url || die "起動していません（scripts/dev-app.sh up）" ;;
  status)
    compose ps -a
    app_url || printf 'dev-app: アプリは起動していません\n'
    ;;
  code)
    if [[ "${2:-}" == "--next" ]]; then
      read -r _ left < <(totp_code 0)
      sleep "$((left + 1))"
    fi
    read -r code left < <(totp_code 0)
    printf '%s\n' "$code"
    printf 'dev-app: このコードはあと約%s秒の刻みのもの（前後1刻みまで通る。同じ利用者・同じ刻みのコードは一度しか使えない）\n' "$left" >&2
    ;;
  login) cmd_login "${2:-}" ;;
  logs) shift; compose logs "$@" app ;;
  psql) shift; compose exec db psql -U zero -d zero "$@" ;;
  stop) compose stop ;;
  down) compose down --remove-orphans ;;
  destroy) compose down --volumes --rmi local --remove-orphans ;;
  name) printf '%s\n' "$project" ;;
  config) compose config --format json ;;
  *)
    sed -n '2,17p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
    [[ -n "${1:-}" ]] && exit 2
    exit 0
    ;;
esac
