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
#   browse <手順のファイル> [--size 幅x高さ]
#            画面を出さないブラウザでアプリを開き、手順のとおりに操作・撮影する（#165。使い方は .claude/skills/browser/SKILL.md）。
#            撮影した画像の場所を出す（リポジトリの外。ZERO_SCREENS_ROOT で変えられる）
#   e2e [引数]  ブラウザの通し試験（web/e2e/*.e2e.ts）を流す。引数は playwright test にそのまま渡す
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

# ---- 画面の確かめ用のブラウザ（#165） ----
# ブラウザは deploy/compose.yaml の browser（Playwright の公式イメージ）で、このプロジェクトの中で動かす。
# つながるのは外への出口のないネットワーク（browser-only）だけで、開けるのはこの作業コピーのアプリだけ（コンテナの中の 127.0.0.1:8080 から app:8080 へ中継する）。

browser_image_version() {
  # compose.yaml の browser のイメージの版（mcr.microsoft.com/playwright:v<版>-<土台>@sha256:…）。
  sed -n 's#^[[:space:]]*image:[[:space:]]*mcr\.microsoft\.com/playwright:v\([0-9][0-9.]*\)-[a-z]*@sha256:[0-9a-f]\{64\}[[:space:]]*$#\1#p' \
    "$root/deploy/compose.yaml" | head -1
}

check_browser_ready() {
  local image_version installed
  image_version="$(browser_image_version)"
  [[ -n "$image_version" ]] || die "deploy/compose.yaml の browser のイメージ（ダイジェスト付き）が読めません"
  [[ -f "$root/web/node_modules/@playwright/test/package.json" ]] \
    || die "web の依存部品が入っていません（cd web && npm ci）"
  installed="$(sed -n 's/^[[:space:]]*"version":[[:space:]]*"\([^"]*\)".*/\1/p' "$root/web/node_modules/@playwright/test/package.json" | head -1)"
  [[ "$installed" == "$image_version" ]] \
    || die "@playwright/test の版（web/node_modules: $installed）とブラウザのイメージの版（deploy/compose.yaml: $image_version）が違います。cd web && npm ci で入れ直すか、両方をそろえてください"
  app_url >/dev/null || die "起動していません（scripts/dev-app.sh up）"
}

screens_dir() {
  # 撮影の置き場。リポジトリの外（既定は ${TMPDIR:-/tmp}/zero-screens/<プロジェクト名>/<日時>）。本人だけが読める。
  local base dir
  base="${ZERO_SCREENS_ROOT:-${TMPDIR:-/tmp}/zero-screens}"
  case "$base" in /*) ;; *) die "ZERO_SCREENS_ROOT は絶対パスで指定してください: $base" ;; esac
  # リンク・.. ・二重のスラッシュを実体のパスに直してから比べる（リポジトリの外のリンクがリポジトリの中を指す場合も断る）。
  command -v realpath >/dev/null 2>&1 || die "realpath が要ります"
  base="$(realpath -m -- "$base")"
  case "$base/" in "$root/"*) die "撮影の置き場をリポジトリの中にしません: $base" ;; esac
  dir="$base/$project/$(date +%Y%m%d-%H%M%S)-$$"
  (umask 077 && mkdir -p "$dir")
  printf '%s\n' "$dir"
}

browser_run() { # $1 = 撮影の置き場、残り = run に渡す引数（-v など）と、コンテナの中で動かすコマンド
  local out="$1"; shift
  compose --profile browser run --rm --no-deps -T \
    --user "$(id -u):$(id -g)" \
    -v "$out:/out" -e "ZERO_SCREENS_HOST_DIR=$out" \
    "$@"
}

cmd_browse() {
  local task="${1:-}" size="1280x800"
  [[ -n "$task" ]] || die "手順のファイルを指定してください（scripts/dev-app.sh browse <ファイル> [--size 幅x高さ]）"
  shift
  while [[ $# -gt 0 ]]; do
    case "$1" in
      --size) size="${2:-}"; shift 2 || die "--size の値がありません" ;;
      *) die "知らない引数です: $1" ;;
    esac
  done
  [[ "$size" =~ ^[0-9]{3,4}x[0-9]{3,4}$ ]] || die "画面の大きさは <幅>x<高さ>（例 1280x800、390x844）で指定します: $size"
  [[ ! -L "$task" ]] || die "手順のファイルはシンボリックリンクにできません（実体のファイルを指定してください）: $task"
  [[ -f "$task" && -r "$task" ]] || die "手順のファイルが読めません: $task"
  # 実体が自分のファイルで、別の名前（ハードリンク）がないこと。他の人が書き換えられるファイルや、別の場所と実体を共有するファイルは渡さない。
  [[ "$(stat -c '%u' -- "$task")" == "$(id -u)" ]] || die "手順のファイルの持ち主が自分ではありません: $task"
  [[ "$(stat -c '%h' -- "$task")" == "1" ]] || die "手順のファイルにハードリンクがあります（リンク数が1ではありません）: $task"
  local ext="${task##*.}"
  case "$ext" in ts|mts|mjs|js) ;; *) die "手順のファイルは .ts・.mts・.mjs・.js のどれかにしてください: $task" ;; esac
  local abs
  abs="$(cd "$(dirname "$task")" && pwd -P)/$(basename "$task")"
  check_browser_ready
  local out
  out="$(screens_dir)"
  printf 'dev-app: ブラウザで開きます（%s の画面の大きさ。撮影の置き場：%s）\n' "$size" "$out"
  # 手順のファイルだけを読み取り専用で渡す（そのフォルダの他のファイルは見せない）。
  browser_run "$out" -v "$abs:/task/task.$ext:ro" browser node /web/e2e/browse.ts "/task/task.$ext" --size "$size"
}

cmd_e2e() {
  check_browser_ready
  local out
  out="$(screens_dir)"
  printf 'dev-app: ブラウザの通し試験を流します（失敗したときの画面と記録の置き場：%s/test-results）\n' "$out"
  browser_run "$out" browser node /web/node_modules/@playwright/test/cli.js test "$@"
}

cmd_login() {
  local user="${1:-dev-doctor}" url code status
  url="$(app_url)" || die "起動していません（scripts/dev-app.sh up）"
  jar="$(mktemp)" # EXIT の後始末から見えるよう、局所変数にしない
  trap 'rm -f "$jar"' EXIT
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
    if [[ "$status" == "401" ]]; then
      die "$user でログインできませんでした（HTTP 401）。同じ30秒の刻みで使ったコードの再利用か、利用者ID・パスワードの誤りです。少し待って試し直し、通らなければ scripts/dev-app.sh logs で確かめてください"
    fi
    die "$user でログインできませんでした（HTTP $status）。アプリの状態を scripts/dev-app.sh logs で確かめてください"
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
  browse) shift; cmd_browse "$@" ;;
  e2e) shift; cmd_e2e "$@" ;;
  *)
    sed -n '2,21p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
    [[ -n "${1:-}" ]] && exit 2
    exit 0
    ;;
esac
