#!/usr/bin/env bash
# 作業コピーごとに、架空データ入りでアプリ（API・画面・DB）を起動する（#164、ADR-0019。使い方は .claude/skills/dev-app/SKILL.md）。
#
# 使い方: scripts/dev-app.sh <コマンド>
#   up       ビルドして起動し、架空のデータを入れ、ブラウザで開くURLとログインの情報を出す（何度動かしてもよい）
#   url      ブラウザで開くURL（http://127.0.0.1:<ポート>/）を1行で出す。起動していなければ終了コード1
#   status   コンテナの状態とURL
#   code     2つ目の要素のワンタイムコード（6桁）を出す。--next を付けると、次の30秒の刻みまで待ってから出す
#   login    架空の利用者でログインできるかをAPIで確かめる（利用者ID を省くと dev-doctor）
#   api [--as <利用者ID>] <GET|POST|PUT|PATCH|DELETE> <api/…> [<JSONの本文> | @<ファイル>]
#            架空の利用者（省くと dev-doctor）でログインして API を1回呼び、応答の本文を出す（#799）。状態の番号は
#            標準エラーに「HTTP <番号>」で出し、2xx・3xx でなければ終了コード1。ログインの記録は作業場（.dev-app/api/）に
#            利用者ごとに残して使い回す（続けて呼んでも、同じ刻みのワンタイムコードを使い回さない）
#   deps     画面の依存部品を入れる（web で npm ci。browse・e2e・album・ui-book の前に要る。#799）
#   logs     アプリのログ（docker compose logs の引数をそのまま渡せる。例: logs --tail 50）
#   generate <医療機関コード> <人数> <種>
#            架空の患者を足す（#91・#849。運用者の手順 --generate-synthetic-patients を移行のサービスで動かす）。同じ種なら同じ患者に
#            なり、もう一度流しても増えない。人数は 1〜50000、種は 0 以上の整数。本番の構成では動かない。先に up しておく
#   psql     作業コピーのDBに psql でつなぐ（管理用の利用者。引数はそのまま psql に渡す）
#   stop     止める（コンテナとDBの中身は残す。up で再開）
#   down     コンテナを消す（DBの中身は残す）
#   destroy  コンテナ・DBの中身・この作業コピー用にビルドしたイメージを消す
#   prune [--dry-run]
#            このリポジトリの他の作業コピーの、もう使われていない環境を消す（#266）。up も最初にこれを動かす。
#            --dry-run は消さずに、消すもの・残すものと理由を出す
#   name     この作業コピーの compose のプロジェクト名を出す
#   config   重ね合わせた後の compose の構成を JSON で出す（docker compose config。試験と確かめ用）
#   browse <手順のファイル> [--size 幅x高さ]
#            画面を出さないブラウザでアプリを開き、手順のとおりに操作・撮影する（#165。使い方は .claude/skills/browser/SKILL.md）。
#            撮影した画像の場所を出す（既定は作業コピーの中の作業場 .dev-app/screens/。git には入らない。
#            ZERO_SCREENS_ROOT でリポジトリの外の絶対パスに変えられる）。手順のファイルは .dev-app/tasks/ に置く（#799）
#   shot [--as <利用者ID> | --no-login] [--size 幅x高さ] [--full] [<画面のパス>]
#            手順のファイルを書かずに撮る（#799）：架空の利用者（省くと dev-doctor）でログインし、画面のパス（省くと /）を
#            開いて1枚撮る。Write を持たない担当向け。置き場は browse と同じ
#   e2e [引数]  ブラウザの通し試験（web/e2e/*.e2e.ts）を流す。引数は playwright test にそのまま渡す
#   album [--mocks-only] [引数]
#            撮影集を作る（#665）：見本（design/mocks/*.html）と、通し試験の流れを 1366×768 と 1920×1080 で撮り、
#            Markdown のページ（README.md が入口）にまとめる。--mocks-only なら見本だけ（アプリは要らない）。
#            残りの引数は playwright test に渡す（例: --grep 受付）。置き場は browse と同じ
#   ui-book  部品の見本帳（#664。web/ui-book.html）を本番と別に静的にビルドし、1366×768 と 1920×1080 で撮る
#            （全体と、確かめのダイアログを開いたところ）。アプリは要らない。置き場は browse と同じ。
#            手元で操作して見るなら cd web && npm run dev で http://localhost:5173/ui-book.html を開く
#
# 作業場（.dev-app/、#799）：撮影した画像・手順のファイル・API のログインの記録の既定の置き場。作業コピーの中に置くのは、
# 担当の Claude Code が作業フォルダの外を読み書きできない（docs/process/claude-runtime.md）ため。.gitignore で git の外にし、
# 無視されていなければ使わずに止まる（画像やログインの記録をコミットしないため）。本人だけが読める（0700）。リンクにはできない。
# 作業コピーを消すと一緒に消える。
#
# 古い環境の片付け（prune、#266）：環境（ネットワーク2つ・DBのボリューム・イメージ）が残り続けると、Docker のネットワークの
# 割り当て範囲（既定で約30個）を使い切り、誰も up できなくなる。次の環境を「使われていない」として消す。
#   - 対象は、プロジェクト名が zero-wt-… で、コンテナの作業フォルダがこのリポジトリの本体（<本体>/deploy）か、その作業コピー
#     （<本体>/.claude/worktrees/ の下）のものだけ。共有の開発用DB（zero）、自分の環境、ほかのリポジトリ（CIの作業場など）の環境、
#     持ち主の分からない環境には触れない。
#   - コンテナのない環境（ネットワークやボリュームだけが残ったもの。#1030）は、作業フォルダのラベルがないので、プロジェクト名から
#     持ち主を確かめる。名前の末尾は作業コピーの絶対パスのハッシュなので、このリポジトリの作業コピーのパス（git の一覧と、担当の
#     記録の ID から組み立てたもの）から作った名前と全体が一致したものだけを、その作業コピーの環境とみなす。
#     最後に使った時刻が分からないので、消すのは下の (1) と (2) のときだけで、(3) では消さない。
#   - 消すのは、(1) 作業コピーのフォルダがもう無い、(2) 作業コピーが scripts/agents.sh の担当のもの（w-<ID>）で、その担当が
#     終わっている（終わりの記録 exit がある）、(3) 最後の動き（コンテナの作成・起動、ネットワーク・ボリュームの作成）から
#     ZERO_DEV_APP_STALE_HOURS 時間（既定6）を過ぎた、のどれか。担当は時間の上限（ZERO_AGENT_TIMEOUT、既定4時間）で必ず止まり、
#     環境を作った担当はその前に起動しているので、(3) で動いている担当の環境は消えない。上限を延ばすときは、この時間も延ばす。
#   - 消し方は Docker のラベル（com.docker.compose.project）で引く。ほかの作業コピーの compose のファイルは読まない（書きかけの
#     ファイルを動かさないため）。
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

# 終わるときに消す一時ファイル・フォルダ（EXIT の後始末を1か所にまとめる。trap を別々に置くと後のものが前のものを消すため）
cleanup_paths=()
own_networks_cleanup=0 # 1 なら、終わるときに自分の環境のネットワークも片付ける（remove_idle_browser_network。#1030）
cleanup() {
  if [[ ${#cleanup_paths[@]} -gt 0 ]]; then rm -rf -- "${cleanup_paths[@]}"; fi
  if [[ "$own_networks_cleanup" == 1 ]]; then remove_idle_browser_network; fi
}
trap cleanup EXIT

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

# クラウドのセッション（CLAUDE_CODE_REMOTE=true）では、イメージを作るときにセッションのプロキシを渡す重ね合わせ
# （deploy/compose.cloud.yaml）を最後に重ねる（#717）。仮想マシン・CI・オーナーの端末では重ねない（今までどおり2つだけ）。
compose_files=(-f "$root/deploy/compose.yaml" -f "$root/deploy/compose.worktree.yaml")
cloud_session=false
if [[ "${CLAUDE_CODE_REMOTE:-}" == true ]]; then
  cloud_session=true
  compose_files+=(-f "$root/deploy/compose.cloud.yaml")
fi

# クラウドのセッションのプロキシは TLS を中継し、自前の認証局の証明書で署名し直す。ビルドの中の npm・dotnet はその認証局を
# 知らないので、npm ci が SELF_SIGNED_CERT_IN_CHAIN で落ちる（#785）。そこで、セッションが信頼している証明書を1つの束にまとめ、
# ビルドの秘密（BuildKit の secret。RUN の間だけ /run/secrets/ に見え、イメージの層・履歴・ビルドのキャッシュの鍵に残らない）として
# 渡す（deploy/compose.cloud.yaml・deploy/Dockerfile）。
#   - 集める元：環境変数 NODE_EXTRA_CA_CERTS・SSL_CERT_FILE・REQUESTS_CA_BUNDLE・CURL_CA_BUNDLE が指すファイルと、OS の証明書の束
#     （/etc/ssl/certs/ca-certificates.crt）。どこに足されているかは環境で違うので、あるものをすべて集める（重なってもよい）。
#   - 取り出すのは「BEGIN CERTIFICATE」から「END CERTIFICATE」までの塊だけ。指す先を誤って秘密の鍵などを含むファイルにしても、
#     鍵はビルドに渡らない。
#   - 束はリポジトリの外の一時フォルダ（本人だけが読める）に作り、このスクリプトが終わるときに消す。中身はログに出さない（件数だけ）。
#   - 仮想マシン・CI・オーナーの端末（印がない）では作らない・渡さない。
build_ca_sources() {
  local v
  for v in NODE_EXTRA_CA_CERTS SSL_CERT_FILE REQUESTS_CA_BUNDLE CURL_CA_BUNDLE; do
    if [[ -n "${!v:-}" ]]; then printf '%s\n' "${!v}"; fi
  done
  printf '%s\n' "${ZERO_SYSTEM_CA_BUNDLE:-/etc/ssl/certs/ca-certificates.crt}"
}

prepare_build_ca() {
  local dir file src n
  dir="$(mktemp -d)"
  cleanup_paths+=("$dir")
  # $(…) の中（サブシェル）では、外側の EXIT の後始末が引き継がれないので、ここで掛け直す（外側で掛け直しても同じ）
  trap cleanup EXIT
  chmod 700 "$dir"
  file="$dir/build-ca.pem"
  : >"$file"
  chmod 600 "$file"
  while IFS= read -r src; do
    [[ -f "$src" && -r "$src" ]] || continue
    awk '/^-----BEGIN CERTIFICATE-----[[:space:]]*$/ { inside = 1 }
         inside { print }
         /^-----END CERTIFICATE-----[[:space:]]*$/ { inside = 0 }' "$src" >>"$file"
  done < <(build_ca_sources)
  n="$(grep -c '^-----BEGIN CERTIFICATE-----' "$file" || true)"
  [[ "$n" -gt 0 ]] || die "クラウドのセッションで、ビルドに渡す証明書が見つかりません（NODE_EXTRA_CA_CERTS・SSL_CERT_FILE・/etc/ssl/certs/ca-certificates.crt を確かめてください）"
  export ZERO_BUILD_CA_FILE="$file"
  ZERO_BUILD_CA_COUNT="$n"
}

# 外から渡された束の場所は使わない（必ず上の形で作り直す。証明書の塊だけにする約束を外から外させない）
unset ZERO_BUILD_CA_FILE
ZERO_BUILD_CA_COUNT=0

compose() {
  if [[ "${CLAUDE_CODE_REMOTE:-}" == true ]]; then
    [[ -f "$root/deploy/compose.cloud.yaml" ]] || die "クラウドのセッションの重ね合わせ（deploy/compose.cloud.yaml）がありません"
    # 重ね合わせが束のファイルを名指しするので、どのコマンド（config・logs なども）でも compose の前に作る。compose を使わない
    # コマンド（code・name など。バックエンドの試験が呼ぶ code を含む）では作らない
    if [[ -z "${ZERO_BUILD_CA_FILE:-}" ]]; then prepare_build_ca; fi
  fi
  docker compose -p "$project" "${compose_files[@]}" --profile app "$@"
}

# ---- 古い環境の片付け（#266） ----

readonly PROJECT_LABEL="com.docker.compose.project"
readonly WORKDIR_LABEL="com.docker.compose.project.working_dir"
readonly AGENT_ID_RE='^[0-9]{8}T[0-9]{6}Z-[a-z][a-z-]*-[0-9]+(-[0-9]+)?$'

to_epoch() { # 時刻を秒に。読めなければ今の時刻（残す側に倒す）
  local t
  t="$(date -d "$1" +%s 2>/dev/null)" || t=""
  [[ "$t" =~ ^-?[0-9]+$ ]] || t="$(date +%s)"
  printf '%s\n' "$t"
}

repo_root() { # このリポジトリの本体の場所（作業コピーから見ても本体）
  local common
  common="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir 2>/dev/null)" || return 1
  [[ "$common" == /* && "$(basename "$common")" == ".git" ]] || return 1
  (cd "$(dirname "$common")" 2>/dev/null && pwd -P)
}

agent_finished_for() { # $1 = 作業コピー。それか、それを含む w-<ID> の担当が終わっていれば 0
  local d="$1" id agents="$HOME/.local/state/zero/agents"
  while [[ "$d" == /* && "$d" != "/" ]]; do
    id="$(basename "$d")"
    if [[ "$id" == w-* ]]; then
      id="${id#w-}"
      if [[ "$id" =~ $AGENT_ID_RE && -f "$agents/$id/exit" ]] \
          && [[ "$(sed -n 's/^worktree=//p' "$agents/$id/meta" 2>/dev/null | tail -n 1)" == "$d" ]]; then
        return 0
      fi
    fi
    d="$(dirname "$d")"
  done
  return 1
}

# コンテナのない環境の持ち主の作業コピーを、プロジェクト名から確かめて出す（#1030）。分からなければ 1
containerless_worktree() { # $1 = プロジェクト名、$2 = 本体の場所
  local p="$1" repo="$2" wt listed d id hash agents="$HOME/.local/state/zero/agents"
  local -a candidates=()
  # (1) git が知っている作業コピー（フォルダが消えても、git が記録を片付けるまでは載っている）
  listed="$(git -C "$root" worktree list --porcelain 2>/dev/null)" || listed=""
  while IFS= read -r wt; do
    [[ "$wt" != "worktree "* ]] || candidates+=("${wt#worktree }")
  done <<<"$listed"
  # (2) 担当の作業コピー（w-<ID>）。片付いた後は git の一覧にないので、名前の中の時刻が同じ担当の記録の ID からパスを組み立てる
  if [[ "$p" =~ ^zero-wt-w-([0-9]{8})t([0-9]{6})z- ]]; then
    for d in "$agents/${BASH_REMATCH[1]}T${BASH_REMATCH[2]}Z-"*/; do
      [[ -d "$d" ]] || continue
      id="$(basename "$d")"
      [[ ! "$id" =~ $AGENT_ID_RE ]] || candidates+=("$repo/.claude/worktrees/w-$id")
    done
  fi
  for wt in "${candidates[@]}"; do
    # 作業コピーは多いので、先にハッシュだけを比べ、合ったものだけ名前の全体を比べる
    hash="$(printf '%s' "$wt" | sha256sum)"
    [[ "${p: -8}" == "${hash:0:8}" && "$(project_name "$wt")" == "$p" ]] || continue
    printf '%s\n' "$wt"
    return 0
  done
  return 1
}

# 判定：1行目に keep か remove、2行目に理由
prune_decide() { # $1 = プロジェクト名、$2 = 本体の場所
  local p="$1" repo="$2" ids nets vols line created started wd="" wds last=0 counted=0 t hours now wt out
  hours="${ZERO_DEV_APP_STALE_HOURS:-6}"
  if [[ ! "$p" =~ ^zero-wt-[a-z0-9-]+-[0-9a-f]{8}$ || "$p" == "zero" ]]; then printf 'keep\n作業コピーの環境の名前ではない\n'; return; fi
  if [[ "$p" == "$project" ]]; then printf 'keep\n自分の環境\n'; return; fi
  ids="$(docker ps -aq --filter "label=$PROJECT_LABEL=$p")" || { printf 'keep\nコンテナを読めない\n'; return; }
  if [[ -z "$ids" ]]; then
    wt="$(containerless_worktree "$p" "$repo")" || { printf 'keep\nコンテナがなく持ち主が分からない（必要なら docker compose -p %s down --volumes --rmi local）\n' "$p"; return; }
    wd="$wt/deploy"
  else
    # shellcheck disable=SC2086 # ID の並び（空白区切り）
    wds="$(docker inspect --format "{{index .Config.Labels \"$WORKDIR_LABEL\"}}" $ids | sort -u)" || { printf 'keep\nコンテナを読めない\n'; return; }
    [[ "$(printf '%s\n' "$wds" | grep -c .)" == "1" ]] || { printf 'keep\nコンテナの作業フォルダが1つに決まらない\n'; return; }
    wd="$wds"
  fi
  case "$wd" in
    "$repo/deploy") wt="$repo" ;;
    "$repo/.claude/worktrees/"*/deploy) wt="${wd%/deploy}" ;;
    *) printf 'keep\nこのリポジトリの作業コピーのものではない（%s）\n' "$wd"; return ;;
  esac
  [[ "$wt" != *"/../"* && "$wt" != *"/./"* && "$wt" != */.. && "$wt" != */. ]] || { printf 'keep\n作業フォルダの形が想定外（%s）\n' "$wd"; return; }
  if [[ ! -d "$wt" ]]; then printf 'remove\n作業コピーがもう無い（%s）\n' "$wt"; return; fi
  if agent_finished_for "$wt"; then printf 'remove\n作業コピーの担当が終わっている（%s）\n' "$wt"; return; fi
  if [[ -z "$ids" ]]; then printf 'keep\nコンテナはないが、使っている担当がいるかもしれない（%s）\n' "$wt"; return; fi
  # 時刻は、inspect の出力をいったん変数に取ってから数える（プロセス置換では失敗が伝わらず、何も返らないと「古い」と判定してしまう）。
  # inspect が失敗したとき（判定の途中で持ち主が up し直してIDが変わった、デーモンの一時的な失敗など）は、一部の出力があっても残す。
  # shellcheck disable=SC2086 # ID の並び（空白区切り）
  out="$(docker inspect --format '{{.Created}}|{{.State.StartedAt}}' $ids)" || { printf 'keep\nコンテナの時刻を読めない\n'; return; }
  while IFS='|' read -r created started; do
    for t in "$created" "$started"; do
      [[ -n "$t" ]] || continue
      t="$(to_epoch "$t")"; counted=$((counted + 1))
      if (( t > last )); then last="$t"; fi
    done
  done <<<"$out"
  nets="$(docker network ls -q --filter "label=$PROJECT_LABEL=$p")" || { printf 'keep\nネットワークを読めない\n'; return; }
  if [[ -n "$nets" ]]; then
    # shellcheck disable=SC2086
    out="$(docker network inspect --format '{{.Created.Unix}}' $nets)" || { printf 'keep\nネットワークの時刻を読めない\n'; return; }
    while IFS= read -r line; do
      [[ -n "$line" ]] || continue
      [[ "$line" =~ ^[0-9]+$ ]] || line="$(date +%s)"
      counted=$((counted + 1))
      if (( line > last )); then last="$line"; fi
    done <<<"$out"
  fi
  vols="$(docker volume ls -q --filter "label=$PROJECT_LABEL=$p")" || { printf 'keep\nボリュームを読めない\n'; return; }
  if [[ -n "$vols" ]]; then
    # shellcheck disable=SC2086
    out="$(docker volume inspect --format '{{.CreatedAt}}' $vols)" || { printf 'keep\nボリュームの時刻を読めない\n'; return; }
    while IFS= read -r line; do
      [[ -n "$line" ]] || continue
      t="$(to_epoch "$line")"; counted=$((counted + 1))
      if (( t > last )); then last="$t"; fi
    done <<<"$out"
  fi
  # 時刻を1つも数えられなければ、古いとは言えないので残す
  if (( counted == 0 )); then printf 'keep\n時刻を1つも読めない（%s）\n' "$wt"; return; fi
  now="$(date +%s)"
  if (( now - last > hours * 3600 )); then
    printf 'remove\n最後の動きから%s時間を過ぎた（%s）\n' "$hours" "$wt"
  else
    printf 'keep\n最後の動きから%s時間以内（使っている担当がいるかもしれない。%s）\n' "$hours" "$wt"
  fi
}

prune_remove() { # $1 = プロジェクト名。ラベルで引いて、コンテナ・ネットワーク・ボリューム・イメージを消す。どれかに失敗したら 1
  # 呼び出し側は if の条件の中で呼ぶので set -e が効かない。各段の失敗を rc に集めて返す。
  local p="$1" ids rc=0
  [[ "$p" =~ ^zero-wt-[a-z0-9-]+-[0-9a-f]{8}$ && "$p" != "zero" && "$p" != "$project" ]] || die "消さない名前です: $p"
  ids="$(docker ps -aq --filter "label=$PROJECT_LABEL=$p")" || rc=1
  # shellcheck disable=SC2086
  if [[ -n "$ids" ]]; then docker rm -f -v $ids >/dev/null || rc=1; fi
  ids="$(docker network ls -q --filter "label=$PROJECT_LABEL=$p")" || rc=1
  # shellcheck disable=SC2086
  if [[ -n "$ids" ]]; then docker network rm $ids >/dev/null || rc=1; fi
  ids="$(docker volume ls -q --filter "label=$PROJECT_LABEL=$p")" || rc=1
  # shellcheck disable=SC2086
  if [[ -n "$ids" ]]; then docker volume rm $ids >/dev/null || rc=1; fi
  ids="$(docker image ls -q --filter "label=$PROJECT_LABEL=$p" | sort -u)" || true
  # shellcheck disable=SC2086 # ほかで使われているイメージは消えない（エラーは無視する）
  if [[ -n "$ids" ]]; then docker image rm $ids >/dev/null 2>&1 || true; fi
  return "$rc"
}

cmd_prune() { # $1 = --dry-run なら消さない
  local dry=0 repo projects p decision reason removed=0 failed=0
  case "${1:-}" in
    "") ;;
    --dry-run) dry=1 ;;
    *) die "知らない引数です: $1（prune [--dry-run]）" ;;
  esac
  repo="$(repo_root)" || die "git のリポジトリの作業コピーの中で動かしてください（片付けの対象を、このリポジトリの作業コピーに限るため）"
  local hours="${ZERO_DEV_APP_STALE_HOURS:-6}" listed kind all
  [[ "$hours" =~ ^[1-9][0-9]{0,3}$ ]] || die "ZERO_DEV_APP_STALE_HOURS は1以上の整数（時間）にしてください: $hours"
  projects=""
  for kind in container network volume; do
    all=()
    [[ "$kind" != container ]] || all=(-a)
    listed="$(docker "$kind" ls "${all[@]}" --filter "label=$PROJECT_LABEL" \
      --format "{{.Label \"$PROJECT_LABEL\"}}")" || die "Docker の環境の一覧を読めません"
    projects+="$listed"$'\n'
  done
  projects="$(printf '%s' "$projects" | grep -E '^zero-wt-' | sort -u || true)"
  while IFS= read -r p; do
    [[ -n "$p" ]] || continue
    # 消す直前に判定する（一覧を読んでから時間がたっても、その時点の状態で決める）
    { read -r decision; read -r reason; } < <(prune_decide "$p" "$repo")
    if [[ "$decision" != "remove" ]]; then
      (( dry )) && printf 'dev-app: 残す %s：%s\n' "$p" "$reason"
      continue
    fi
    if (( dry )); then
      printf 'dev-app: 消す %s：%s\n' "$p" "$reason"
    elif prune_remove "$p"; then
      printf 'dev-app: 古い環境を消しました %s：%s\n' "$p" "$reason"
      removed=$((removed + 1))
    else
      printf 'dev-app: 古い環境を消せませんでした %s\n' "$p" >&2
      failed=$((failed + 1))
    fi
  done <<<"$projects"
  (( dry )) || (( removed == 0 && failed == 0 )) || printf 'dev-app: 古い環境の片付け：%s件消した、%s件失敗\n' "$removed" "$failed"
  (( failed == 0 ))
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
                      ほかに医師の2人目 dev-doctor-b（架空 医師B。代表症例の医師B。#396）
  パスワード        : $DEV_PASSWORD（全員共通。開発専用の値）
  ワンタイムコード  : scripts/dev-app.sh code で出す（同じ利用者で続けてログインするときは code --next）
  患者              : 架空の患者が30人入っている（生成器 #91。姓が「架空」で始まる。登録した職員は「架空 データ生成」。カナの先頭「カクウ」で探せる。
                      同じ種で同じ患者になり、もう一度入れても増えない）
  レセコンの受付    : 模擬の相手が、どの医療機関でも、その日に初めて触れたときに2件置く（#429。billing-link-m3.md 6.6）
                      RS0001（カクウ　レセタロウ・1960-04-01 と合う）、RS0002（合わない）。診療科 01・医師 D0001
                      上の氏名カナ・生年月日で患者を画面から登録し、RS0001 を対応づけると、持ち主が receipt_system の流れを試せる
                      （持ち主が zero のままこの患者を送ると、送る前の確かめで 409 receipt-visit-exists-elsewhere になる）
                      持ち主は dev-admin の［会計連携の設定］で変え、dev-clerk の［レセコンの受付］から照らし合わせる。
                      一覧は開くたびに、示した患者ごとの閲覧の記録が残る（日付を変えて何度も開くと記録が増える）
止める: scripts/dev-app.sh stop ／ 消す: scripts/dev-app.sh destroy
EOF
}

# docker.io の取得の上限（HTTP 429、toomanyrequests）の扱い（#785）：
#   上限は取得元の IP ごとに数えられ、クラウドのセッションのように出口を共有する環境で当たりやすい。資格情報で上限を上げることは
#   しない（秘密を扱わない）。429 と分かる失敗のときだけ、待って起動をやり直す（既定は 60 秒・120 秒待って2回。
#   ZERO_DEV_APP_429_WAITS="秒 秒 …" で変えられる。試験は 0 にする）。それでも駄目なら、上限に当たったことと次にすることを書いて止まる。
#   ほかの失敗はやり直さない（今までどおり、すぐ止まる）。出力は画面にもそのまま出す。
compose_up_with_retry() {
  local log waits w rc attempt=1
  log="$(mktemp)"
  cleanup_paths+=("$log")
  read -r -a waits <<<"${ZERO_DEV_APP_429_WAITS:-60 120}"
  while :; do
    rc=0
    compose up -d --build --quiet-pull app 2>&1 | tee "$log" || rc=$?
    [[ "$rc" -eq 0 ]] && return 0
    if ! grep -qiE 'toomanyrequests|429 Too Many Requests|pull rate limit' "$log"; then
      die "起動できませんでした。「address pools have been fully subnetted」なら、Docker のネットワークの空きがありません。scripts/dev-app.sh prune --dry-run で残っている環境を確かめてください"
    fi
    if [[ "$attempt" -gt "${#waits[@]}" ]]; then
      die "docker.io のイメージの取得の上限（429 Too Many Requests）に当たり、$attempt 回試しても起動できませんでした。上限は取得元の IP ごとに時間で戻ります。時間をおいて scripts/dev-app.sh up をやり直してください（取得できた分は残るので、次は早く進みます）"
    fi
    w="${waits[$((attempt - 1))]}"
    [[ "$w" =~ ^[0-9]+$ ]] || die "ZERO_DEV_APP_429_WAITS は秒の数を空白で区切って書いてください: $w"
    printf 'dev-app: docker.io の取得の上限（429）に当たりました。%s 秒待ってやり直します（%d 回目）\n' "$w" "$attempt" >&2
    sleep "$w"
    attempt=$((attempt + 1))
  done
}

cmd_up() {
  command -v curl >/dev/null 2>&1 || die "curl が要ります"
  # 使われていない他の作業コピーの環境を先に片付ける（ネットワークの割り当て範囲を空ける。#266）。片付けに失敗しても起動は試す。
  if [[ "${ZERO_DEV_APP_NO_PRUNE:-}" != "1" ]]; then
    if repo_root >/dev/null; then
      cmd_prune || printf 'dev-app: 古い環境の片付けに一部失敗しました（scripts/dev-app.sh prune --dry-run で確かめてください）\n' >&2
    else
      printf 'dev-app: git の作業コピーの外なので、古い環境の片付けは省きます\n' >&2
    fi
  fi
  printf 'dev-app: ビルドして起動します（プロジェクト %s。初回は数分かかります）\n' "$project"
  if [[ "$cloud_session" == true && -f "$root/deploy/compose.cloud.yaml" ]]; then
    prepare_build_ca
    printf 'dev-app: クラウドのセッションなので、プロキシの設定と証明書 %s 件を、ビルドの間だけ渡します\n' "$ZERO_BUILD_CA_COUNT"
  fi
  compose_up_with_retry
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
  check_playwright_version
  app_url >/dev/null || die "起動していません（scripts/dev-app.sh up）"
}

check_playwright_version() {
  local image_version installed
  image_version="$(browser_image_version)"
  [[ -n "$image_version" ]] || die "deploy/compose.yaml の browser のイメージ（ダイジェスト付き）が読めません"
  [[ -f "$root/web/node_modules/@playwright/test/package.json" ]] \
    || die "web の依存部品が入っていません（scripts/dev-app.sh deps）"
  installed="$(sed -n 's/^[[:space:]]*"version":[[:space:]]*"\([^"]*\)".*/\1/p' "$root/web/node_modules/@playwright/test/package.json" | head -1)"
  [[ "$installed" == "$image_version" ]] \
    || die "@playwright/test の版（web/node_modules: $installed）とブラウザのイメージの版（deploy/compose.yaml: $image_version）が違います。scripts/dev-app.sh deps で入れ直すか、両方をそろえてください"
}

work_dir() { # 作業場（.dev-app/、#799）の中のフォルダを1つ用意して、場所を出す：work_dir <screens|tasks|api>
  local top="$root/.dev-app" d="$root/.dev-app/$1"
  command -v realpath >/dev/null 2>&1 || die "realpath が要ります"
  # git に無視されていること（画像・ログインの記録・手順のファイルをコミットしない）。無視の設定のない古い版では使わない。
  git -C "$root" check-ignore -q -- ".dev-app/$1/x" 2>/dev/null \
    || die "作業場（.dev-app/）が git の無視の対象になっていません（.gitignore の /.dev-app/）。main を取り込むか、ZERO_SCREENS_ROOT でリポジトリの外を指定してください"
  [[ ! -L "$top" && ! -L "$d" ]] || die "作業場をリンクにしません: $d"
  (umask 077 && mkdir -p "$d")
  chmod 700 "$top" "$d"
  # 実体のパスが作業コピーの中のこの場所であること（途中のリンクで別の場所に向かない）
  [[ "$(realpath -e -- "$d")" == "$d" ]] || die "作業場の実体が作業コピーの中にありません: $d"
  printf '%s\n' "$d"
}

screens_dir() {
  # 撮影の置き場。既定は作業場（<作業コピー>/.dev-app/screens/<プロジェクト名>/<日時>。#799）。ZERO_SCREENS_ROOT を
  # 指定したときは、リポジトリの外の絶対パスに限る（CI はランナーの一時フォルダを指定する）。どちらも本人だけが読める。
  local base dir
  if [[ -z "${ZERO_SCREENS_ROOT:-}" ]]; then
    base="$(work_dir screens)" || exit 1
  else
    base="$ZERO_SCREENS_ROOT"
    case "$base" in /*) ;; *) die "ZERO_SCREENS_ROOT は絶対パスで指定してください: $base" ;; esac
    # リンク・.. ・二重のスラッシュを実体のパスに直してから比べる（リポジトリの外のリンクがリポジトリの中を指す場合も断る）。
    command -v realpath >/dev/null 2>&1 || die "realpath が要ります"
    base="$(realpath -m -- "$base")"
    case "$base/" in "$root/"*) die "ZERO_SCREENS_ROOT をリポジトリの中にしません（作業場を使うなら指定しない）: $base" ;; esac
  fi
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

remove_idle_browser_network() { # アプリなしでブラウザだけを動かした後の片付け（#1030）
  # compose run --rm はコンテナだけを消し、作ったネットワーク（browser-only）は残す。アプリを起動しない ui-book と
  # album --mocks-only では destroy を動かす機会もなく、作業コピーごとに1つずつ溜まる。自分の環境にコンテナが1つもないときだけ消す
  # （起動中・stop 中のアプリがあれば触れない）。消せなくても結果は変えない（後で prune が拾う）。
  local ids
  ids="$(docker ps -aq --filter "label=$PROJECT_LABEL=$project" 2>/dev/null)" || return 0
  [[ -z "$ids" ]] || return 0
  ids="$(docker network ls -q --filter "label=$PROJECT_LABEL=$project" --filter "label=com.docker.compose.network=browser-only" 2>/dev/null)" || return 0
  # shellcheck disable=SC2086 # ID の並び（空白区切り）
  if [[ -n "$ids" ]]; then docker network rm $ids >/dev/null 2>&1 || true; fi
}

input_file() { # 渡されたファイル（手順・本文）を確かめて、実体の絶対パスを出す：input_file <何のファイルか> <パス>
  # 担当のプロファイルは作業フォルダの外を読むことを権限の層で断っている（docs/process/claude-runtime.md）。このスクリプトが
  # 引数のパスを読んでアプリやブラウザに渡すと、その確かめを通らずに外のファイルの中身が出ていくので、作業コピーの中に限る（#799）。
  local what="$1" f="$2" real
  command -v realpath >/dev/null 2>&1 || die "realpath が要ります"
  [[ ! -L "$f" ]] || die "${what}はシンボリックリンクにできません（実体のファイルを指定してください）: $f"
  [[ -f "$f" && -r "$f" ]] || die "${what}が読めません: $f"
  # 実体が自分のファイルで、別の名前（ハードリンク）がないこと。他の人が書き換えられるファイルや、別の場所（作業コピーの外を含む）と
  # 実体を共有するファイルは渡さない。
  [[ "$(stat -c '%u' -- "$f")" == "$(id -u)" ]] || die "${what}の持ち主が自分ではありません: $f"
  [[ "$(stat -c '%h' -- "$f")" == "1" ]] || die "${what}にハードリンクがあります（リンク数が1ではありません）: $f"
  # 途中のフォルダのリンクと .. を実体に直してから、作業コピーの中かを比べる（root は pwd -P の実体のパス）
  real="$(realpath -e -- "$f")" || die "${what}の実体のパスが分かりません: $f"
  case "$real" in
    "$root"/*) ;;
    *) die "${what}は作業コピーの中（.dev-app/tasks/ など）に置いてください（作業コピーの外は読みません）: $f" ;;
  esac
  printf '%s\n' "$real"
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
  local abs
  abs="$(input_file "手順のファイル" "$task")" || exit 1
  local ext="${abs##*.}"
  case "$ext" in ts|mts|mjs|js) ;; *) die "手順のファイルは .ts・.mts・.mjs・.js のどれかにしてください: $task" ;; esac
  check_browser_ready
  local out
  out="$(screens_dir)"
  printf 'dev-app: ブラウザで開きます（%s の画面の大きさ。撮影の置き場：%s）\n' "$size" "$out"
  # 手順のファイルだけを読み取り専用で渡す（そのフォルダの他のファイルは見せない）。
  browser_run "$out" -v "$abs:/task/task.$ext:ro" browser node /web/e2e/browse.ts "/task/task.$ext" --size "$size"
}

cmd_shot() {
  # 決まった手順（ログインして、画面のパスを開いて1枚撮る）で撮る（#799）。手順のファイルを書かずに撮れるので、
  # Write を持たないレビュー担当も使える（担当の実行環境では、{ と引用符を含むヒアドキュメントがコマンドの確かめで止まる）。
  local user="dev-doctor" size="1280x800" full=0 path="/" dir out
  while [[ $# -gt 0 ]]; do
    case "$1" in
      --as) [[ $# -ge 2 ]] || die "--as の値がありません"; user="$2"; shift 2 ;;
      --no-login) user=""; shift ;;
      --size) [[ $# -ge 2 ]] || die "--size の値がありません"; size="$2"; shift 2 ;;
      --full) full=1; shift ;;
      -*) die "知らない引数です: $1" ;;
      *) path="$1"; shift; [[ $# -eq 0 ]] || die "画面のパスは1つだけ指定します" ;;
    esac
  done
  [[ -z "$user" ]] || check_user "$user"
  [[ "$size" =~ ^[0-9]{3,4}x[0-9]{3,4}$ ]] || die "画面の大きさは <幅>x<高さ>（例 1280x800、390x844）で指定します: $size"
  # 開けるのはこのアプリの中のパスだけ（ブラウザの中でも、アプリ以外のオリジンへの通信は止まる）
  # 「:」は最初の区切り（/ ? #）より後だけ（/https:example.com や /file:… のように、スキームに読める形を断る）。
  # 手順の側でも、/ で始まるまま new URL(path, app) にして、常にアプリのオリジンの中のパスとして読む。
  [[ "$path" =~ ^/[A-Za-z0-9._~%/?=\&:,+#-]*$ && "$path" != //* && "$path" != *..* && ! "$path" =~ ^/[^/?#]*: ]] \
    || die "画面のパスは / で始まり、URL の文字（英数字と ._~%/?=&:,+#-）だけにしてください（.. と、最初の区切りより前の : は使えません）: $path"
  check_browser_ready
  dir="$(work_dir tasks)" || exit 1
  task="$(mktemp "$dir/shot.XXXXXX")"
  cleanup_paths+=("$task") # 後始末は cleanup にまとめる（trap を掛け直すと、ビルドの証明書の束などの後始末が消える）
  cat >"$task" <<'TASK'
// scripts/dev-app.sh shot が書く決まった手順（#799）。値は環境変数で受け取る
export default async ({ page, app, shot, login }) => {
  const user = process.env.ZERO_SHOT_USER ?? ''
  const path = process.env.ZERO_SHOT_PATH ?? '/'
  await page.goto(app)
  if (user !== '') {
    await page.getByRole('form', { name: 'ログイン' }).waitFor()
    await login(user)
  }
  if (path !== '/') await page.goto(new URL(path, app).href)
  // 画面は定期的に問い合わせるので、通信が止むのは待たない。読み込みの後、表示が落ち着くまで少し待つ
  await page.waitForLoadState('load')
  await page.waitForTimeout(1500)
  await shot('screen', { fullPage: process.env.ZERO_SHOT_FULL === '1' })
}
TASK
  out="$(screens_dir)"
  printf 'dev-app: %s を開いて撮ります（%s、%s の画面の大きさ。撮影の置き場：%s）\n' "$path" "${user:-ログインなし}" "$size" "$out"
  browser_run "$out" -e "ZERO_SHOT_USER=$user" -e "ZERO_SHOT_PATH=$path" -e "ZERO_SHOT_FULL=$full" \
    -v "$task:/task/task.mjs:ro" browser node /web/e2e/browse.ts /task/task.mjs --size "$size"
}

cmd_e2e() {
  check_browser_ready
  local out
  out="$(screens_dir)"
  printf 'dev-app: ブラウザの通し試験を流します（失敗したときの画面と記録の置き場：%s/test-results）\n' "$out"
  local rc=0
  browser_run "$out" browser node /web/node_modules/@playwright/test/cli.js test "$@" || rc=$?
  if (( rc != 0 )); then
    # 試験が落ちたとき、アプリのログも置き場に残す（試験の画面側は 500 などの結果しか見えず、原因の例外が分からない。#714）。
    # 架空のデータの環境のログで、患者情報は出さない決まり。置けなくても試験の結果は変えない。
    mkdir -p "$out/test-results" 2>/dev/null || true
    compose logs --no-color --tail 3000 app > "$out/test-results/app.log" 2>&1 || true
    printf 'dev-app: 試験が落ちたので、アプリのログを %s/test-results/app.log に残しました\n' "$out" >&2
  fi
  return "$rc"
}

cmd_album() {
  # 撮影集（#665。使い方は .claude/skills/browser/SKILL.md の「撮影集」）。
  # 見本はアプリなしで撮れる。流れは通し試験を ZERO_ALBUM_DIR を付けて流し、試験の中の snap（web/e2e/support/album.ts）が撮る。
  # 途中で止まった試験があっても、撮れたところまででページを書き、最後に止まったことを終了コードで返す。
  local mocks_only=0
  if [[ "${1:-}" == "--mocks-only" ]]; then mocks_only=1; shift; fi
  check_playwright_version
  (( mocks_only )) || app_url >/dev/null || die "起動していません（scripts/dev-app.sh up）。見本だけなら album --mocks-only"
  (( ! mocks_only )) || own_networks_cleanup=1
  local out commit mocks_rc=0 flows_rc=0
  out="$(screens_dir)"
  mkdir -p "$out/mocks" "$out/flows"
  printf 'dev-app: 撮影集を作ります（置き場：%s）\n' "$out"
  if [[ -d "$root/design/mocks" ]]; then
    # design/ だけを読み取り専用で渡す（見本が design/ の下の共有の CSS などを読めるように）
    browser_run "$out" -v "$root/design:/design:ro" browser node /web/e2e/album/mocks.ts /design /out/mocks || mocks_rc=$?
  else
    printf 'dev-app: 見本はまだありません（design/mocks/）。見本の撮影は省きます\n'
  fi
  if (( ! mocks_only )); then
    printf 'dev-app: 通し試験の流れを撮ります（失敗したときの画面と記録：%s/test-results）\n' "$out"
    browser_run "$out" -e ZERO_ALBUM_DIR=/out browser node /web/node_modules/@playwright/test/cli.js test "$@" || flows_rc=$?
  fi
  commit="$(git -C "$root" rev-parse HEAD 2>/dev/null || true)"
  [[ "$commit" =~ ^[0-9a-f]{40}$ ]] || commit=""
  # 作った CI の実行の URL（CI だけが渡す。形は build.ts の側でも確かめる）
  local run_url="${ZERO_ALBUM_RUN_URL:-}"
  [[ "$run_url" =~ ^https://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9._-]+/actions/runs/[0-9]+(/attempts/[0-9]+)?$ ]] || run_url=""
  browser_run "$out" -e "ZERO_ALBUM_COMMIT=$commit" -e "ZERO_ALBUM_RUN_URL=$run_url" -e "ZERO_ALBUM_FLOWS_EXIT=$flows_rc" \
    browser node /web/e2e/album/build.ts /out
  printf 'dev-app: 撮影集：%s/README.md（画像は %s/mocks と %s/flows）\n' "$out" "$out" "$out"
  (( mocks_rc == 0 )) || printf 'dev-app: 撮れなかった見本があります（上の記録）\n' >&2
  (( flows_rc == 0 )) || printf 'dev-app: 通し試験に止まったものがあります。撮れたところまでで撮影集を書きました\n' >&2
  (( mocks_rc == 0 && flows_rc == 0 ))
}

cmd_ui_book() {
  # 部品の見本帳（#664）。本番のビルド（dist）には入らないので、撮影のためだけにリポジトリの外へビルドし、
  # ブラウザのコンテナの中の小さな配信役から開いて撮る（web/e2e/album/uiBookShots.ts）。
  check_playwright_version
  command -v node >/dev/null 2>&1 || die "node が要ります（見本帳のビルド）"
  local out site
  out="$(screens_dir)"
  site="$out/ui-book-site"
  printf 'dev-app: 部品の見本帳をビルドします（置き場：%s）\n' "$out"
  (cd "$root/web" && node e2e/album/buildUiBook.ts "$site") || die "部品の見本帳をビルドできませんでした"
  own_networks_cleanup=1
  browser_run "$out" -v "$site:/site:ro" browser node /web/e2e/album/uiBookShots.ts /site /out
  printf 'dev-app: 部品の見本帳の撮影：%s（Read で開いて見る）\n' "$out"
}

check_user() { # 利用者IDは JSON に埋め込むので、利用者IDの形（LoginId.Pattern）に限る。
  [[ "$1" =~ ^[a-z0-9][a-z0-9._-]{2,63}$ ]] || die "利用者IDの形ではありません: $1"
}

xsrf_token() { # Cookie の記録から、偽造リクエスト対策のトークンを出す
  awk '$6 == "XSRF-TOKEN" { print $7 }' "$1" | tail -n 1
}

login_status() { # $1 = URL、$2 = 利用者ID、$3 = Cookie の記録。ログインして、HTTP の状態の番号を出す
  local url="$1" user="$2" jar="$3" token code
  # 未ログインの GET /api/auth/session は 401 を返し、偽造リクエスト対策のトークンを Cookie で渡す。
  curl -sS -o /dev/null -c "$jar" "${url}api/auth/session"
  token="$(xsrf_token "$jar")"
  [[ -n "$token" ]] || die "偽造リクエスト対策のトークンを受け取れませんでした"
  read -r code _ < <(totp_code 0)
  curl -sS -o /dev/null -w '%{http_code}' -b "$jar" -c "$jar" -H "X-XSRF-TOKEN: $token" -H 'Content-Type: application/json' \
    --data "{\"tenantCode\":\"$DEV_TENANT\",\"userId\":\"$user\",\"password\":\"$DEV_PASSWORD\",\"secondFactorCode\":\"$code\"}" \
    "${url}api/auth/login"
}

cmd_login() {
  local user="${1:-dev-doctor}" url status
  url="$(app_url)" || die "起動していません（scripts/dev-app.sh up）"
  local jar
  jar="$(mktemp)"
  cleanup_paths+=("$jar")
  check_user "$user"
  status="$(login_status "$url" "$user" "$jar")" || exit 1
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

cmd_deps() {
  # 画面の依存部品（web/package-lock.json のとおり）を入れる（#799）。担当の実行環境では、相対パスへの cd を含む
  # コマンド（cd web && npm ci）が読み取りの範囲の確かめで止まるので、この口から入れる。引数は npm ci に渡す。
  command -v npm >/dev/null 2>&1 || die "npm が要ります"
  (cd "$root/web" && npm ci "$@")
}

api_session() { # $1 = URL、$2 = 利用者ID。ログインした Cookie の記録の場所を出す（あれば使い回し、切れていれば入り直す）
  local url="$1" user="$2" dir jar status="" left attempt
  dir="$(work_dir api)" || exit 1
  jar="$dir/$user.cookies"
  [[ ! -L "$jar" ]] || die "ログインの記録をリンクにしません: $jar"
  if [[ -s "$jar" ]] \
      && [[ "$(curl -sS -o /dev/null -w '%{http_code}' -b "$jar" -c "$jar" "${url}api/auth/session")" == "200" ]]; then
    printf '%s\n' "$jar"
    return
  fi
  for attempt in 1 2; do
    (umask 077 && : >"$jar")
    status="$(login_status "$url" "$user" "$jar")" || exit 1
    if [[ "$status" == "200" ]]; then printf '%s\n' "$jar"; return; fi
    # 401 は、同じ利用者が同じ30秒の刻みのコードを使った（login・browse の直後など）ことが多い。次の刻みで1回だけ入り直す
    [[ "$status" == "401" && "$attempt" == 1 ]] || break
    printf 'dev-app: %s のログインが断られました（HTTP 401）。次の30秒の刻みで入り直します\n' "$user" >&2
    read -r _ left < <(totp_code 0)
    sleep "$((left + 1))"
  done
  rm -f -- "$jar"
  die "$user でログインできませんでした（HTTP $status）。利用者ID を確かめ、scripts/dev-app.sh logs を見てください"
}

cmd_api() {
  # 架空の利用者でログインして API を1回呼ぶ（#799）。担当の実行環境では、変数を含むコマンド（curl -b "$jar" …）が
  # 読み取りの範囲の確かめで止まるので、ログイン・Cookie・偽造リクエスト対策のトークンをこの中で扱う。
  local user="dev-doctor" method path body="" url jar status token file
  local -a args
  while [[ $# -gt 0 && "$1" == --* ]]; do
    case "$1" in
      --as) [[ $# -ge 2 ]] || die "--as の値がありません"; user="$2"; shift 2 ;;
      *) die "知らない引数です: $1" ;;
    esac
  done
  [[ $# -eq 2 || $# -eq 3 ]] \
    || die "使い方: scripts/dev-app.sh api [--as <利用者ID>] <GET|POST|PUT|PATCH|DELETE> <api/…> [<JSONの本文> | @<ファイル>]"
  method="$1"; path="${2#/}"; body="${3-}"
  check_user "$user"
  [[ "$method" =~ ^(GET|POST|PUT|PATCH|DELETE)$ ]] || die "方法は GET・POST・PUT・PATCH・DELETE のどれかにしてください: $method"
  # 呼べるのはこのアプリの api/ の下だけ（URL の前半はこちらで付ける。ほかのホストや .. で外に出る形は断る）
  [[ "$path" =~ ^api/[A-Za-z0-9._~%/?=\&:,+-]*$ && "$path" != *..* ]] \
    || die "パスは api/ で始まり、URL の文字（英数字と ._~%/?=&:,+-）だけにしてください（.. は使えません）: $2"
  [[ "$method" != "GET" || -z "$body" ]] || die "GET には本文を付けません"
  if [[ "$body" == @* ]]; then
    file="$(input_file "本文のファイル" "${body#@}")" || exit 1
  fi
  url="$(app_url)" || die "起動していません（scripts/dev-app.sh up）"
  jar="$(api_session "$url" "$user")" || exit 1
  resp="$(mktemp "$(dirname "$jar")/response.XXXXXX")"
  cleanup_paths+=("$resp") # 後始末は cleanup にまとめる（trap を掛け直すと、ビルドの証明書の束などの後始末が消える）
  args=(-sS -o "$resp" -w '%{http_code}' -b "$jar" -c "$jar" -X "$method")
  if [[ "$method" != "GET" ]]; then
    token="$(xsrf_token "$jar")"
    [[ -n "$token" ]] || die "偽造リクエスト対策のトークンがありません（ログインの記録 $jar を消して試し直してください）"
    args+=(-H "X-XSRF-TOKEN: $token")
  fi
  # 画面と同じに、表示している利用者を「医療機関コード/利用者ID」で申告する（docs/specs/session-user-match.md 3.1。#1287）
  args+=(-H "X-Zero-Screen-User: $DEV_TENANT/$user")
  if [[ -n "$body" ]]; then
    args+=(-H 'Content-Type: application/json')
    if [[ "$body" == @* ]]; then
      args+=(--data-binary "@$file")
    else
      args+=(--data-binary "$body")
    fi
  fi
  status="$(curl "${args[@]}" "${url}${path}")" || die "呼び出せませんでした: $method /$path"
  cat -- "$resp"
  # 本文が改行で終わらなければ改行を足す（次の出力と混ざらないように）
  if [[ -s "$resp" && "$(tail -c 1 -- "$resp" | wc -l)" == 0 ]]; then printf '\n'; fi
  printf 'dev-app: HTTP %s（%s /%s、%s）\n' "$status" "$method" "$path" "$user" >&2
  [[ "$status" =~ ^[23][0-9][0-9]$ ]]
}

case "${1:-}" in
  up) cmd_up ;;
  deps) shift; cmd_deps "$@" ;;
  api) shift; cmd_api "$@" ;;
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
  generate)
    shift
    [[ "$#" -eq 3 ]] || die "使い方: scripts/dev-app.sh generate <医療機関コード> <人数> <種>（例: generate kakuu-dev 100 7）"
    app_url >/dev/null || die "起動していません（先に scripts/dev-app.sh up）"
    # up の --seed-dev-data と同じく、移行のサービス（所有者の接続と環境名 LocalCompose）で動かす。本番の構成で止める確かめは手順の側にある
    compose run --rm --no-deps app-migrate --generate-synthetic-patients "$1" "$2" "$3"
    ;;
  psql) shift; compose exec db psql -U zero -d zero "$@" ;;
  stop) compose stop ;;
  down) compose down --remove-orphans ;;
  destroy) compose down --volumes --rmi local --remove-orphans ;;
  prune) shift; cmd_prune "$@" ;;
  name) printf '%s\n' "$project" ;;
  config) compose config --format json ;;
  browse) shift; cmd_browse "$@" ;;
  shot) shift; cmd_shot "$@" ;;
  e2e) shift; cmd_e2e "$@" ;;
  album) shift; cmd_album "$@" ;;
  ui-book) cmd_ui_book ;;
  *)
    sed -n '2,/^# 作業場（/p' "${BASH_SOURCE[0]}" | sed '$d' | sed 's/^# \{0,1\}//'
    [[ -n "${1:-}" ]] && exit 2
    exit 0
    ;;
esac
