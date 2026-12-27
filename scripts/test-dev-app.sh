#!/usr/bin/env bash
# scripts/dev-app.sh（作業コピーごとのアプリの起動、#164）の試験。
#  - 偽の docker・curl で、どのコマンドも作業コピー専用のプロジェクト名と重ね合わせのファイルを渡すこと、
#    共有の開発用DB（プロジェクト zero）に向かないこと、止める・消すの違い、公開先が 127.0.0.1 でなければ止まることを確かめる。
#  - 本物の docker compose で、重ね合わせた後の構成（docker compose config。デーモンは要らない）を読み、DBのポートを出さない、
#    アプリは 127.0.0.1 の空いているポート、ボリュームの名前がプロジェクトで分かれる、環境名が LocalCompose のまま、を確かめる。
#  - 画面の確かめ用のブラウザ（browse・e2e、#165）：偽の docker で、作業コピーのプロジェクトの中で動かす、手順のファイルを読み取り専用で
#    渡す、版が食い違えば動かさない、撮影の置き場をリポジトリの中にしない、を確かめる。本物の構成で、ブラウザのつながる先が外への出口のない
#    ネットワークだけであること、@playwright/test（web/package-lock.json）とイメージの版がそろっていることを確かめる。
#  - クラウドのセッション（#717）：印（CLAUDE_CODE_REMOTE=true）があるときだけ、3つ目の重ね合わせ（deploy/compose.cloud.yaml）を重ね、
#    イメージのビルドにセッションの網とプロキシの環境変数が渡ること、それ以外の構成は変わらないことを、偽の docker と本物の構成で確かめる。
#    証明書の束（#785）：証明書の塊だけを集めてリポジトリの外に作り、ビルドの秘密として渡し、終われば消すこと、中身を出力に出さないこと、
#    印がなければ作らず渡さないこと。docker.io の取得の上限（429）のときだけ待ってやり直し、回数を超えたら分かる文で止まること。
#  - 古い環境の片付け（prune、#266）：偽の docker で、消すのは作業コピーが無い・担当が終わった・決まった時間を過ぎた環境だけで、
#    動いている担当・自分・共有の開発用DB・ほかのリポジトリ・持ち主の分からない環境は消さないこと、up が起動の前に片付けることを確かめる。
#  - 作業場（.dev-app/）・deps・api（#799）：撮影の既定の置き場が作業コピーの中の作業場で、git に無視されていなければ・リンクなら
#    止まること、deps が web で npm ci を動かすこと、api がこのアプリの api/ の下だけを呼び、ログインを使い回し、トークンを付けることを、
#    偽の npm・curl で確かめる。
# 使い方: scripts/test-dev-app.sh（docker compose・python3・git が要る。KEEP_WORK=1 で一時フォルダを残す）
set -euo pipefail
# 印のない形（仮想マシン・CI）を基準に試す。クラウドの形は、印を明示して試す（下の「クラウドのセッション」）
unset CLAUDE_CODE_REMOTE
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
work="$(mktemp -d)"
trap '[[ -n "${KEEP_WORK:-}" ]] || rm -rf "$work"' EXIT

pass=0
fail=0
ok() { pass=$((pass + 1)); printf 'ok   %s\n' "$1"; }
ng() { fail=$((fail + 1)); printf 'NG   %s\n' "$1"; }
check() { if eval "$2"; then ok "$1"; else ng "$1"; fi; }

# ---- 偽の docker・curl ----
mkdir -p "$work/bin"
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
# 引数を1行に（区切りは US 文字）記録する。compose の port には FAKE_PORT を返す。
( IFS=$'\x1f'; printf '%s\n' "$*" ) >>"$FAKE_LOG"
# ビルドに渡す証明書の束（#785）：呼ばれた時点の場所と中身を残す（束はスクリプトの終わりに消えるので、ここで写す）
if [[ -n "${ZERO_BUILD_CA_FILE:-}" ]]; then
  printf '%s\n' "$ZERO_BUILD_CA_FILE" >>"$FAKE_LOG.ca-path"
  cat "$ZERO_BUILD_CA_FILE" >"$FAKE_LOG.ca"
fi
# docker.io の取得の上限（#785）：FAKE_429=N なら、up を N 回まで 429 の文で落とす
if [[ -n "${FAKE_429:-}" && " $* " == *" up "* ]]; then
  n="$(cat "$FAKE_LOG.429" 2>/dev/null || echo 0)"
  if [[ "$n" -lt "$FAKE_429" ]]; then
    printf '%s\n' "$((n + 1))" >"$FAKE_LOG.429"
    printf 'failed to resolve source metadata for docker.io/library/debian: 429 Too Many Requests - Server message: toomanyrequests: You have reached your unauthenticated pull rate limit.\n' >&2
    exit 1
  fi
fi
# ほかの失敗（FAKE_UP_FAIL=1 なら up を 429 でない理由で落とす）
if [[ -n "${FAKE_UP_FAIL:-}" && " $* " == *" up "* ]]; then
  printf 'Error response from daemon: all predefined address pools have been fully subnetted\n' >&2
  exit 1
fi
for a in "$@"; do
  if [[ "$a" == "port" ]]; then printf '%s\n' "${FAKE_PORT:-127.0.0.1:43210}"; exit 0; fi
done
exit 0
EOF
cat >"$work/bin/curl" <<'EOF'
#!/usr/bin/env bash
printf 'curl %s\n' "$*" >>"$FAKE_LOG.curl"
exit 0
EOF
chmod +x "$work/bin/docker" "$work/bin/curl"

image_version() { # compose.yaml の browser のイメージの版
  sed -n 's#^[[:space:]]*image:[[:space:]]*mcr\.microsoft\.com/playwright:v\([0-9][0-9.]*\)-[a-z]*@sha256:[0-9a-f]\{64\}[[:space:]]*$#\1#p' "$1/deploy/compose.yaml" | head -1
}

make_copy() {
  local d="$work/$1"
  mkdir -p "$d/scripts" "$d/deploy"
  cp "$root/scripts/dev-app.sh" "$d/scripts/"
  cp "$root/deploy/compose.yaml" "$root/deploy/compose.worktree.yaml" "$root/deploy/compose.cloud.yaml" "$d/deploy/"
  # ブラウザの版の確かめ用（中身は版だけ。compose.yaml のイメージと同じ版にしておく）
  mkdir -p "$d/web/node_modules/@playwright/test"
  printf '{\n  "name": "@playwright/test",\n  "version": "%s"\n}\n' "$(image_version "$root")" >"$d/web/node_modules/@playwright/test/package.json"
  printf '%s\n' "$d"
}

run_fake() { # $1 = コピーの場所、残り = dev-app.sh の引数。記録を $work/log に残す
  local d="$1"; shift
  : >"$work/log"
  : >"$work/log.curl"
  rm -f "$work/log.ca" "$work/log.ca-path" "$work/log.429"
  PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$d/scripts/dev-app.sh" "$@" >"$work/out" 2>&1
}

# すべての docker の呼び出しが、そのコピー専用のプロジェクト名と2つの構成ファイルで始まるか
all_calls_scoped() { # $1 = コピーの場所、$2 = プロジェクト名
  local prefix line n=0
  prefix="compose"$'\x1f'"-p"$'\x1f'"$2"$'\x1f'"-f"$'\x1f'"$1/deploy/compose.yaml"$'\x1f'"-f"$'\x1f'"$1/deploy/compose.worktree.yaml"$'\x1f'"--profile"$'\x1f'"app"$'\x1f'
  while IFS= read -r line; do
    n=$((n + 1))
    [[ "$line" == "$prefix"* ]] || return 1
  done <"$work/log"
  [[ "$n" -gt 0 ]]
}

has_call() { grep -qF -- "$(printf '%s' "$1" | tr ' ' $'\x1f')" "$work/log"; }

echo "== プロジェクト名 =="
a="$(make_copy "wt-a")"
b="$(make_copy "wt-b")"
j="$(make_copy "作業 コピー")"
u="$(make_copy "UPPER Case")"
mkdir -p "$work/nest/wt-a"
n="$(make_copy "nest/wt-a")"
ln -s "$a" "$work/link-to-a"
na="$("$a/scripts/dev-app.sh" name)"
nb="$("$b/scripts/dev-app.sh" name)"
nj="$("$j/scripts/dev-app.sh" name)"
nu="$("$u/scripts/dev-app.sh" name)"
nn="$("$n/scripts/dev-app.sh" name)"
nl="$("$work/link-to-a/scripts/dev-app.sh" name)"
for v in "$na" "$nb" "$nj" "$nu" "$nn"; do
  check "名前の形（zero-wt-<フォルダ名>-<8桁>）：$v" '[[ "$v" =~ ^zero-wt-[a-z0-9-]+-[0-9a-f]{8}$ && "$v" != zero ]]'
done
check "作業コピーごとに名前が違う（同じフォルダ名でも場所が違えば違う）" \
  '[[ $(printf "%s\n" "$na" "$nb" "$nj" "$nu" "$nn" | sort -u | wc -l) -eq 5 ]]'
check "同じ作業コピーは何度でも同じ名前" '[[ "$("$a/scripts/dev-app.sh" name)" == "$na" ]]'
check "リンクを通して開いても同じ名前" '[[ "$nl" == "$na" ]]'

echo "== どのコマンドも作業コピー専用のプロジェクトだけを扱う =="
for c in up status stop down destroy url config "logs --tail 5" "psql -c select1"; do
  # shellcheck disable=SC2086 # 引数を語に分けて渡す
  run_fake "$a" $c || true
  check "$c：docker の呼び出しはすべて -p $na と2つの構成ファイル付き" 'all_calls_scoped "$a" "$na"'
  check "$c：共有の開発用DBのプロジェクト（-p zero）を渡さない" '! grep -qE "(^|\x1f)-p\x1fzero(\x1f|$)" "$work/log"'
done

echo "== 起動・止める・消す =="
run_fake "$a" up
check "up：アプリをビルドして起動する" 'has_call "up -d --build --quiet-pull app"'
check "up：移行のサービスで架空のデータを入れる（--seed-dev-data）" 'has_call "run --rm --no-deps app-migrate --seed-dev-data"'
check "up：ブラウザで開くURLを出す" 'grep -qF "http://127.0.0.1:43210/" "$work/out"'
run_fake "$a" stop
check "stop：止めるだけ（消さない）" 'has_call "--profile app stop" && ! grep -q "down" "$work/log"'
run_fake "$a" down
check "down：コンテナを消し、DBの中身は残す（--volumes を付けない）" 'has_call "down --remove-orphans" && ! grep -q -- "--volumes" "$work/log"'
run_fake "$a" destroy
check "destroy：プロファイルのサービスも含めて、DBの中身とビルドしたイメージまで消す" 'has_call "--profile app down --volumes --rmi local --remove-orphans"'

echo "== 止まるべきとき =="
set +e
PATH="$work/bin:$PATH" FAKE_LOG="$work/log" FAKE_PORT="0.0.0.0:43210" "$a/scripts/dev-app.sh" up >"$work/out" 2>&1
st=$?
set -e
check "公開先が 127.0.0.1 でなければ、URLを出さずに止まり、データも入れない" '[[ $st -ne 0 ]] && ! grep -q "seed-dev-data" "$work/log"'
set +e
: >"$work/log"
PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" no-such-command >"$work/out" 2>&1
st=$?
set -e
check "知らないコマンドは終了コード2で、docker を呼ばない" '[[ $st -eq 2 && ! -s "$work/log" ]]'
set +e
PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" login 'x"y' >"$work/out" 2>&1
st=$?
set -e
check "login：利用者IDの形でない値は JSON に入れずに止まる" '[[ $st -ne 0 && ! -s "$work/log.curl" ]]'
rm "$b/deploy/compose.worktree.yaml"
set +e
: >"$work/log"
PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$b/scripts/dev-app.sh" up >"$work/out" 2>&1
st=$?
set -e
check "重ね合わせのファイルがなければ、docker を呼ばずに止まる（共有の構成だけで起動しない）" '[[ $st -ne 0 ]] && ! grep -q "compose" "$work/log"'

echo "== クラウドのセッション（#717） =="
# 3つの構成ファイル（最後がクラウドの重ね合わせ）で始まるか
all_calls_cloud() { # $1 = コピーの場所、$2 = プロジェクト名
  local prefix line n=0
  prefix="compose"$'\x1f'"-p"$'\x1f'"$2"$'\x1f'"-f"$'\x1f'"$1/deploy/compose.yaml"$'\x1f'"-f"$'\x1f'"$1/deploy/compose.worktree.yaml"$'\x1f'"-f"$'\x1f'"$1/deploy/compose.cloud.yaml"$'\x1f'"--profile"$'\x1f'"app"$'\x1f'
  while IFS= read -r line; do
    n=$((n + 1))
    [[ "$line" == "$prefix"* ]] || return 1
  done <"$work/log"
  [[ "$n" -gt 0 ]]
}
CLAUDE_CODE_REMOTE=true run_fake "$a" up
check "クラウド：up は、3つ目の重ね合わせ（compose.cloud.yaml）を重ねてビルドし起動する" 'all_calls_cloud "$a" "$na" && has_call "up -d --build --quiet-pull app"'
CLAUDE_CODE_REMOTE=false run_fake "$a" up
check "印が true でなければ、重ね合わせは今までどおり2つだけ" 'all_calls_scoped "$a" "$na" && ! grep -q "compose.cloud.yaml" "$work/log"'
cp "$a/deploy/compose.cloud.yaml" "$work/compose.cloud.yaml.bak"
rm "$a/deploy/compose.cloud.yaml"
set +e
: >"$work/log"
CLAUDE_CODE_REMOTE=true PATH="$work/bin:$PATH" FAKE_LOG="$work/log" ZERO_DEV_APP_NO_PRUNE=1 "$a/scripts/dev-app.sh" up >"$work/out" 2>&1
st=$?
set -e
check "クラウド：重ね合わせのファイルがなければ、docker compose を呼ばずに止まる（プロキシなしでビルドしない）" '[[ $st -ne 0 ]] && ! grep -q "^compose" "$work/log"'
mv "$work/compose.cloud.yaml.bak" "$a/deploy/compose.cloud.yaml"

# ビルドに渡す証明書の束（#785）。偽の証明書の塊と、混ぜた偽の秘密の鍵の塊で確かめる（どちらも中身は意味のない文字）
mkdir -p "$work/ca"
printf -- '-----BEGIN CERTIFICATE-----\nRkFLRS1QUk9YWS1DQQ==\n-----END CERTIFICATE-----\n' >"$work/ca/proxy.pem"
printf -- 'note\n-----BEGIN CERTIFICATE-----\nRkFLRS1TWVNURU0tQ0E=\n-----END CERTIFICATE-----\n-----BEGIN PRIVATE KEY-----\nFAKE-KEY-MUST-NOT-PASS\n-----END PRIVATE KEY-----\n' >"$work/ca/mixed.pem"
printf -- '-----BEGIN CERTIFICATE-----\nRkFLRS1PVVRTSURFLUJVTkRMRQ==\n-----END CERTIFICATE-----\n' >"$work/ca/outside.pem"
ca_env=(NODE_EXTRA_CA_CERTS="$work/ca/proxy.pem" SSL_CERT_FILE="$work/ca/mixed.pem" ZERO_SYSTEM_CA_BUNDLE="$work/ca/none.pem"
  ZERO_BUILD_CA_FILE="$work/ca/outside.pem")
: >"$work/log"; rm -f "$work/log.ca" "$work/log.ca-path"
env "${ca_env[@]}" CLAUDE_CODE_REMOTE=true ZERO_DEV_APP_NO_PRUNE=1 PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" up >"$work/out" 2>&1
ca_path="$(head -1 "$work/log.ca-path" 2>/dev/null || true)"
check "クラウド：ビルドの間、証明書の束の場所が compose に渡り、中身は集めた元の証明書の塊だけ（2件）" \
  '[[ -n "$ca_path" ]] && grep -q RkFLRS1QUk9YWS1DQQ== "$work/log.ca" && grep -q RkFLRS1TWVNURU0tQ0E= "$work/log.ca" && [[ "$(grep -c "^-----BEGIN CERTIFICATE-----$" "$work/log.ca")" == 2 ]]'
check "クラウド：束には秘密の鍵の塊も、証明書の外の行も入らない" '! grep -qE "PRIVATE KEY|FAKE-KEY|^note$" "$work/log.ca"'
check "クラウド：外から渡した ZERO_BUILD_CA_FILE は使わず、自分で作った束を渡す" '[[ "$ca_path" != "$work/ca/outside.pem" ]] && ! grep -q RkFLRS1PVVRTSURFLUJVTkRMRQ== "$work/log.ca"'
check "クラウド：束はリポジトリの外に作り、終わったら消える" '[[ "$ca_path" != "$a"/* && ! -e "$ca_path" && ! -e "$(dirname "$ca_path")" ]]'
check "クラウド：束の中身は出力に出さず、件数だけ出す" '! grep -qE "RkFL|BEGIN CERTIFICATE" "$work/out" && grep -q "証明書 2 件" "$work/out"'
: >"$work/log"; rm -f "$work/log.ca" "$work/log.ca-path"
env "${ca_env[@]}" CLAUDE_CODE_REMOTE=true PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" url >"$work/out" 2>&1
ca_path="$(head -1 "$work/log.ca-path" 2>/dev/null || true)"
check "クラウド：\$(…) の中で compose を呼ぶコマンド（url）でも、束を作って渡し、終われば消える" '[[ -n "$ca_path" && ! -e "$(dirname "$ca_path")" ]]'
: >"$work/log"; rm -f "$work/log.ca" "$work/log.ca-path"
env "${ca_env[@]}" CLAUDE_CODE_REMOTE=true PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" code >"$work/out" 2>&1
check "クラウド：compose を使わないコマンド（code）では、束を作らない" '[[ ! -e "$work/log.ca-path" ]] && grep -qE "^[0-9]{6}$" "$work/out"'
set +e
env NODE_EXTRA_CA_CERTS="$work/ca/none.pem" SSL_CERT_FILE= ZERO_SYSTEM_CA_BUNDLE="$work/ca/none.pem" CLAUDE_CODE_REMOTE=true ZERO_DEV_APP_NO_PRUNE=1 \
  PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" up >"$work/out" 2>&1
st=$?
set -e
check "クラウド：渡す証明書が1つもなければ、分かる文で止まる" '[[ $st -ne 0 ]] && grep -q "証明書が見つかりません" "$work/out"'
: >"$work/log"; rm -f "$work/log.ca" "$work/log.ca-path"
env "${ca_env[@]}" CLAUDE_CODE_REMOTE=false ZERO_DEV_APP_NO_PRUNE=1 PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" up >"$work/out" 2>&1
check "印がなければ（仮想マシン・オーナーの端末）、証明書の束を作らず渡さない（環境に証明書の変数があっても）" '[[ ! -e "$work/log.ca-path" ]] && ! grep -q "証明書" "$work/out"'

# docker.io の取得の上限（#785）：429 のときだけ待ってやり直し、回数を超えたら分かる文で止まる。ほかの失敗はやり直さない
FAKE_429=2 ZERO_DEV_APP_429_WAITS="0 0" ZERO_DEV_APP_NO_PRUNE=1 run_fake "$a" up
check "429 で落ちたら待ってやり直し、3回目で起動に進む" '[[ "$(grep -c "up.-d.--build" "$work/log")" == 3 ]] && grep -q "429）に当たりました" "$work/out" && grep -q "seed-dev-data" "$work/log"'
set +e
FAKE_429=9 ZERO_DEV_APP_429_WAITS="0 0" ZERO_DEV_APP_NO_PRUNE=1 run_fake "$a" up
st=$?
set -e
check "429 が続けば、決めた回数（既定の形で3回）で、上限に当たったことと次にすることを書いて止まる" \
  '[[ $st -ne 0 && "$(grep -c "up.-d.--build" "$work/log")" == 3 ]] && grep -q "取得の上限（429 Too Many Requests）に当たり、3 回試しても" "$work/out" && ! grep -q "seed-dev-data" "$work/log"'
set +e
FAKE_UP_FAIL=1 ZERO_DEV_APP_429_WAITS="0 0" ZERO_DEV_APP_NO_PRUNE=1 run_fake "$a" up
st=$?
set -e
check "429 でない失敗はやり直さず、今までどおりの文ですぐ止まる" '[[ $st -ne 0 && "$(grep -c "up.-d.--build" "$work/log")" == 1 ]] && grep -q "address pools" "$work/out"'

echo "== 画面の確かめ用のブラウザ（browse・e2e） =="
printf 'export default async () => {}\n' >"$a/task.ts"
for c in "browse $a/task.ts" "browse $a/task.ts --size 390x844" "e2e" "e2e --grep NFR-012"; do
  # shellcheck disable=SC2086 # 引数を語に分けて渡す
  ZERO_SCREENS_ROOT="$work/screens" run_fake "$a" $c || true
  check "$c：docker の呼び出しはすべて -p $na と2つの構成ファイル付き" 'all_calls_scoped "$a" "$na"'
  check "$c：ブラウザのサービスを、依存を起こさず、自分の利用者で動かす" \
    'has_call "--profile browser run --rm --no-deps -T --user $(id -u):$(id -g)"'
  check "$c：撮影の置き場（リポジトリの外、本人だけが読める）を /out に渡す" \
    'grep -qF -- "$work/screens/$na/" "$work/log" && [[ "$(stat -c %a "$(find "$work/screens/$na" -mindepth 1 -maxdepth 1 -type d | head -1)")" == 700 ]]'
  rm -rf "$work/screens"
done
ZERO_SCREENS_ROOT="$work/screens" run_fake "$a" browse "$a/task.ts" || true
check "browse：手順のファイルだけを読み取り専用で渡す" 'has_call "-v $a/task.ts:/task/task.ts:ro browser node /web/e2e/browse.ts /task/task.ts --size 1280x800"'
should_stop() { # $1 = 説明、残り = dev-app.sh の引数。止まり、ブラウザを動かさないこと
  local what="$1"; shift
  set +e
  ZERO_SCREENS_ROOT="${SCREENS_ROOT:-$work/screens}" run_fake "$a" "$@"
  st=$?
  set -e
  check "$what" '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log"'
}
should_stop "browse：画面の大きさの形が違えば止まる" browse "$a/task.ts" --size 1280
should_stop "browse：手順のファイルがなければ止まる" browse "$work/no-such.ts"
printf 'x\n' >"$a/task.sh"
should_stop "browse：手順のファイルが .ts・.mjs など以外なら止まる" browse "$a/task.sh"
SCREENS_ROOT="$a/screens" should_stop "browse：撮影の置き場をリポジトリの中にしない" browse "$a/task.ts"
SCREENS_ROOT="relative/dir" should_stop "browse：撮影の置き場が絶対パスでなければ止まる" browse "$a/task.ts"
ln -s "$a" "$work/repo-link"
SCREENS_ROOT="$work/repo-link/screens" should_stop "browse：リポジトリの中を指すリンク経由の置き場も断る" browse "$a/task.ts"
SCREENS_ROOT="$work/x/../repo-link/screens" should_stop "browse：.. とリンクを含む置き場も、実体にして比べて断る" browse "$a/task.ts"
SCREENS_ROOT="$a//screens/../screens" should_stop "browse：.. と二重スラッシュを含む置き場も断る" browse "$a/task.ts"
SCREENS_ROOT="$work/x/../$(basename "$a")/screens" should_stop "browse：リポジトリから .. で出て戻る置き場は、実体にして比べて断る（文字列の前方一致では通る形）" browse "$a/task.ts"
if [[ "$(id -u)" -ne 0 ]]; then # root は /etc/hostname の持ち主と同じなので、この試験は root では成り立たない
  should_stop "browse：持ち主が自分でない手順のファイルは、その理由で止まる" browse /etc/hostname
  check "browse：持ち主が自分でない手順のファイルの理由が出力にある（拡張子など別の確かめで止まったのではない）" 'grep -q "持ち主が自分ではありません" "$work/out"'
else
  printf 'skip   browse：持ち主の試験2件（root では /etc/hostname の持ち主が自分になり成り立たない）\n'
fi
ln -s "$a/task.ts" "$a/task-link.ts"
should_stop "browse：手順のファイルがシンボリックリンクなら止まる" browse "$a/task-link.ts"
ln "$a/task.ts" "$a/task-hard.ts"
should_stop "browse：手順のファイルにハードリンクがあれば（リンク数が1でなければ）止まる" browse "$a/task.ts"
rm "$a/task-hard.ts"
# 作業コピーの外の手順のファイルは読まない（担当のプロファイルが断る外の読み取りを、このスクリプトが代わりにしない。#799）
printf 'export default async () => {}\n' >"$work/outside-task.ts"
should_stop "browse：作業コピーの外の手順のファイルは断る" browse "$work/outside-task.ts"
check "browse：作業コピーの外の手順のファイルの理由が出力にある" 'grep -q "作業コピーの中" "$work/out"'
mkdir -p "$work/outside-dir"
printf 'export default async () => {}\n' >"$work/outside-dir/task.ts"
ln -s "$work/outside-dir" "$a/dir-link"
should_stop "browse：作業コピーの中のフォルダのリンクを通して外の手順のファイルを指しても、実体にして断る" browse "$a/dir-link/task.ts"
should_stop "browse：.. で作業コピーの外に出る手順のファイルは断る" browse "$a/../outside-task.ts"
rm "$a/dir-link"
sed -i 's/"version": "[^"]*"/"version": "0.0.1"/' "$a/web/node_modules/@playwright/test/package.json"
should_stop "browse：@playwright/test とブラウザのイメージの版が違えば止まる" browse "$a/task.ts"
should_stop "e2e：@playwright/test とブラウザのイメージの版が違えば止まる" e2e
rm -rf "$a/web/node_modules"
should_stop "e2e：web の依存部品が入っていなければ止まる" e2e

lock_version="$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))["packages"]["node_modules/@playwright/test"]["version"])' "$root/web/package-lock.json")"
check "web/package-lock.json の @playwright/test（$lock_version）と、compose.yaml のブラウザのイメージの版がそろっている" \
  '[[ -n "$lock_version" && "$lock_version" == "$(image_version "$root")" ]]'

echo "== 作業場（.dev-app/）と画面の依存部品（#799） =="
# 担当の実行環境は作業フォルダの外を読み書きできないので、撮影の既定の置き場を作業コピーの中の作業場にする。
# 作業場は git に無視されているときだけ使う（画像・ログインの記録をコミットしない）。
c="$(make_copy "wt-c")"
nc="$("$c/scripts/dev-app.sh" name)"
git -C "$c" init -q
printf '/.dev-app/\n' >"$c/.gitignore"
printf 'export default async () => {}\n' >"$c/task.ts"
run_fake "$c" browse "$c/task.ts" || true
shot_dir="$(find "$c/.dev-app/screens/$nc" -mindepth 1 -maxdepth 1 -type d 2>/dev/null | head -1)"
check "browse：ZERO_SCREENS_ROOT がなければ、作業コピーの中の作業場（.dev-app/screens/<プロジェクト名>/）に撮る" \
  '[[ -n "$shot_dir" ]] && has_call "-v $shot_dir:/out"'
check "作業場と撮影の置き場は本人だけが読める（0700）" \
  '[[ "$(stat -c %a "$c/.dev-app")" == 700 && "$(stat -c %a "$c/.dev-app/screens")" == 700 && "$(stat -c %a "$shot_dir")" == 700 ]]'
check "作業場は git の変更に出ない（.gitignore の /.dev-app/）" '[[ -z "$(git -C "$c" status --porcelain --untracked-files=all -- .dev-app)" ]]'
check "このリポジトリの .gitignore が作業場を無視している" 'git -C "$root" check-ignore -q -- .dev-app/screens/x.png'
check "このリポジトリの .dockerignore が作業場をイメージのビルドに渡さない" 'grep -qx ".dev-app/" "$root/.dockerignore"'
rm -rf "$c/.dev-app"
set +e
ZERO_SCREENS_ROOT="$c/.dev-app/screens" run_fake "$c" browse "$c/task.ts"; st=$?
set -e
check "browse：ZERO_SCREENS_ROOT で作業場を含むリポジトリの中を指せば、今までどおり断る" '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log"'
set +e
d="$(make_copy "wt-d")" # git の作業コピーでない（無視の設定がない）コピー
printf 'export default async () => {}\n' >"$d/task.ts"
run_fake "$d" browse "$d/task.ts"; st=$?
set -e
check "browse：作業場が git に無視されていない（無視の設定がない）なら、撮らずに止まる" \
  '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log" && grep -q "無視の対象になっていません" "$work/out" && [[ ! -e "$d/.dev-app" ]]'
mkdir -p "$work/elsewhere"
ln -s "$work/elsewhere" "$c/.dev-app"
set +e
run_fake "$c" browse "$c/task.ts"; st=$?
set -e
check "browse：作業場がリンク（作業コピーの外を指す）なら止まる" '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log" && [[ -z "$(ls -A "$work/elsewhere")" ]]'
rm "$c/.dev-app"
mkdir -p "$c/.dev-app"
ln -s "$work/elsewhere" "$c/.dev-app/screens"
set +e
run_fake "$c" browse "$c/task.ts"; st=$?
set -e
check "browse：作業場の中の置き場がリンクなら止まる" '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log" && [[ -z "$(ls -A "$work/elsewhere")" ]]'
rm -rf "$c/.dev-app"

mkdir -p "$work/bin3"
cat >"$work/bin3/npm" <<'EOF'
#!/usr/bin/env bash
printf 'npm cwd=%s args=%s\n' "$PWD" "$*" >>"$FAKE_LOG.npm"
EOF
chmod +x "$work/bin3/npm"
: >"$work/log.npm"
PATH="$work/bin3:$PATH" FAKE_LOG="$work/log" "$c/scripts/dev-app.sh" deps >"$work/out" 2>&1
check "deps：作業コピーの web で npm ci を動かす（相対パスへの cd なしで入れられる）" 'grep -qx "npm cwd=$c/web args=ci" "$work/log.npm"'
: >"$work/log.npm"
PATH="$work/bin3:$PATH" FAKE_LOG="$work/log" "$c/scripts/dev-app.sh" deps --no-audit >"$work/out" 2>&1
check "deps：残りの引数は npm ci に渡す" 'grep -qx "npm cwd=$c/web args=ci --no-audit" "$work/log.npm"'

echo "== 決まった手順で撮る（shot、#799） =="
run_fake "$c" shot --as dev-nurse --size 390x844 --full /reception
check "shot：決まった手順のファイルを作業場（.dev-app/tasks/）に書いて、読み取り専用で渡す" \
  'grep -qP "(^|\x1f)-v\x1f$c/\.dev-app/tasks/shot\.[A-Za-z0-9]+:/task/task\.mjs:ro\x1fbrowser\x1fnode\x1f/web/e2e/browse\.ts\x1f/task/task\.mjs\x1f--size\x1f390x844" "$work/log"'
check "shot：利用者・画面のパス・ページ全体の指定を環境変数で渡す" \
  'has_call "-e ZERO_SHOT_USER=dev-nurse -e ZERO_SHOT_PATH=/reception -e ZERO_SHOT_FULL=1"'
check "shot：撮った後に手順のファイルを消す" '[[ -z "$(find "$c/.dev-app/tasks" -name "shot.*")" ]]'
check "shot：撮影の置き場は作業場" 'grep -qF -- "$c/.dev-app/screens/$nc/" "$work/log"'
run_fake "$c" shot --no-login
check "shot：--no-login はログインせずに / を開く" 'has_call "-e ZERO_SHOT_USER= -e ZERO_SHOT_PATH=/ -e ZERO_SHOT_FULL=0"'
# クラウドのセッション（#785 と #799 の組み合わせ）：shot は compose を同じシェルで呼び、証明書の束を作る。後始末が1つにまとまって
# いて、束と手順のファイルの両方が消えること（trap を別々に掛けると、後のものが前のものを消して片方が残る）
: >"$work/log"; rm -f "$work/log.ca" "$work/log.ca-path"
env "${ca_env[@]}" CLAUDE_CODE_REMOTE=true PATH="$work/bin:$PATH" FAKE_LOG="$work/log" "$c/scripts/dev-app.sh" shot /reception >"$work/out" 2>&1
ca_all_gone() { # 記録した束の場所が1つ以上あり、どれもフォルダごと消えている
  local p n=0
  while IFS= read -r p; do n=$((n + 1)); [[ ! -e "$(dirname "$p")" ]] || return 1; done <"$work/log.ca-path"
  [[ $n -gt 0 ]]
}
check "クラウド：shot は証明書の束を渡し、終われば束も手順のファイルも消える" \
  'ca_all_gone && [[ -z "$(find "$c/.dev-app/tasks" -name "shot.*")" ]]'
shot_should_stop() { # $1 = 説明、残り = shot の引数。ブラウザを動かさずに止まること
  local what="$1"; shift
  set +e
  run_fake "$c" shot "$@"; st=$?
  set -e
  check "$what" '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log"'
}
shot_should_stop "shot：/ で始まらないパスは断る" reception
shot_should_stop "shot：ほかのホストを指す形（//）は断る" //example.com/
shot_should_stop "shot：URL をまるごと渡す形は断る" http://example.com/
shot_should_stop "shot：/ の後をスキームとして読める形（/https:example.com/）は断る" /https:example.com/x
shot_should_stop "shot：/ の後をファイルの URL として読める形（/file:///…）は断る" /file:///etc/hostname
run_fake "$c" shot /reception?at=10:30
check "shot：最初の区切りより後の : は通す（クエリの時刻など）" 'has_call "-e ZERO_SHOT_PATH=/reception?at=10:30"'
check "shot：手順は / で始まるパスのまま new URL(path, app) にする（常にアプリのオリジンの中のパス）" \
  'grep -qF "new URL(path, app)" "$c/scripts/dev-app.sh" && ! grep -qF "path.slice(1)" "$c/scripts/dev-app.sh"'
shot_should_stop "shot：.. を含むパスは断る" /a/../b
shot_should_stop "shot：引用符を含むパスは断る（手順のファイルに入れない）" "/a'b"
shot_should_stop "shot：利用者IDの形でなければ断る" --as 'x"y' /
shot_should_stop "shot：画面の大きさの形が違えば断る" --size 1280 /
shot_should_stop "shot：パスは1つだけ" /a /b

echo "== API を呼ぶ口（api、#799） =="
# 偽の curl（api 用）：-o・-w・-b・-c と URL を読み、-c の記録に XSRF-TOKEN を書く。状態の番号は URL ごとに
# FAKE_SESSION（api/auth/session。既定 401）、FAKE_LOGIN（api/auth/login。既定 200）、FAKE_STATUS（そのほか。既定 200）。
mkdir -p "$work/bin4"
cat >"$work/bin4/curl" <<'EOF'
#!/usr/bin/env bash
( IFS=$'\x1f'; printf '%s\n' "$*" ) >>"$FAKE_LOG.curl"
out="" w="" jar="" url=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    -o) out="$2"; shift 2 ;;
    -w) w="$2"; shift 2 ;;
    -c) jar="$2"; shift 2 ;;
    -b|-H|-X|--data|--data-binary) shift 2 ;;
    -*) shift ;;
    *) url="$1"; shift ;;
  esac
done
case "$url" in
  */api/auth/session) st="${FAKE_SESSION:-401}" ;;
  */api/auth/login) st="${FAKE_LOGIN:-200}" ;;
  *) st="${FAKE_STATUS:-200}" ;;
esac
[[ -z "$jar" ]] || printf '127.0.0.1\tFALSE\t/\tFALSE\t0\tXSRF-TOKEN\tfake-token-%s\n' "$st" >>"$jar"
if [[ -n "$out" && "$out" != /dev/null ]]; then printf '{"ok":true}' >"$out"; fi
[[ -z "$w" ]] || printf '%s' "$st"
EOF
chmod +x "$work/bin4/curl"
run_api() { # 残り = api の引数。出力を $work/out、標準エラーを $work/err、終了コードを st に
  : >"$work/log"; : >"$work/log.curl"
  set +e
  PATH="$work/bin4:$work/bin:$PATH" FAKE_LOG="$work/log" "$c/scripts/dev-app.sh" api "$@" >"$work/out" 2>"$work/err"
  st=$?
  set -e
}
curl_called() { grep -qF -- "$(printf '%s' "$1" | tr ' ' $'\x1f')" "$work/log.curl"; }
run_api GET api/patients
check "api：ログインして呼び、応答の本文を出す（終了コード0）" '[[ $st -eq 0 && "$(cat "$work/out")" == "{\"ok\":true}" ]]'
check "api：状態の番号を標準エラーに出す" 'grep -qF "HTTP 200" "$work/err"'
check "api：ワンタイムコードを付けて api/auth/login でログインする" 'grep -q "api/auth/login" "$work/log.curl" && grep -q "secondFactorCode" "$work/log.curl"'
check "api：ログインの記録を作業場（.dev-app/api/<利用者ID>.cookies）に、本人だけが読める形で残す" \
  '[[ -f "$c/.dev-app/api/dev-doctor.cookies" && "$(stat -c %a "$c/.dev-app/api/dev-doctor.cookies")" == 600 ]]'
check "api：応答を受けた一時ファイルを残さない" '[[ -z "$(find "$c/.dev-app/api" -name "response.*")" ]]'
# クラウドのセッション（#785 と #799 の組み合わせ）：証明書の束と応答の一時ファイルの両方が消える
rm -f "$work/log.ca-path"
set +e
env "${ca_env[@]}" CLAUDE_CODE_REMOTE=true FAKE_SESSION=200 PATH="$work/bin4:$work/bin:$PATH" FAKE_LOG="$work/log" "$c/scripts/dev-app.sh" api GET api/patients >"$work/out" 2>"$work/err"
st=$?
set -e
check "クラウド：api は証明書の束を渡し、終われば束も応答の一時ファイルも消える" \
  '[[ $st -eq 0 ]] && ca_all_gone && [[ -z "$(find "$c/.dev-app/api" -name "response.*")" ]]'
FAKE_SESSION=200 run_api GET api/patients
check "api：ログインが続いていれば入り直さない（同じ刻みのワンタイムコードを使い回さない）" \
  '[[ $st -eq 0 ]] && ! grep -q "api/auth/login" "$work/log.curl" && curl_called "-X GET"'
check "api：URL は、このアプリ（compose が出した 127.0.0.1 のポート）の api/ の下" 'grep -qF "http://127.0.0.1:43210/api/patients" "$work/log.curl"'
check "api：GET には偽造リクエスト対策のトークンを付けない" '! grep -q "X-XSRF-TOKEN" "$work/log.curl"'
check "api：GET にも、画面の利用者（医療機関コード/利用者ID）の申告を付ける（#1287）" \
  'grep -F "api/patients" "$work/log.curl" | grep -qF "X-Zero-Screen-User: kakuu-dev/dev-doctor"'
FAKE_SESSION=200 run_api --as dev-nurse POST /api/patients '{"name":"x"}'
check "api：--as の利用者で、利用者ごとのログインの記録を使う" '[[ -f "$c/.dev-app/api/dev-nurse.cookies" ]]'
check "api：--as の利用者を申告する（#1287）" 'grep -F "api/patients" "$work/log.curl" | grep -qF "X-Zero-Screen-User: kakuu-dev/dev-nurse"'
check "api：GET 以外は、記録のトークンを X-XSRF-TOKEN に付け、本文を JSON で送る" \
  'curl_called "-X POST -H X-XSRF-TOKEN:" && grep -qF "Content-Type: application/json" "$work/log.curl" && curl_called "--data-binary"'
mkdir -p "$c/.dev-app/tasks"
printf '{"from":"file"}\n' >"$c/.dev-app/tasks/body.json"
FAKE_SESSION=200 run_api PUT api/patients/1 "@$c/.dev-app/tasks/body.json"
check "api：@<ファイル> の本文はファイルから送る" 'curl_called "--data-binary @$c/.dev-app/tasks/body.json"'
: >"$work/log.curl"
set +e
(cd "$c" && FAKE_SESSION=200 PATH="$work/bin4:$work/bin:$PATH" FAKE_LOG="$work/log" scripts/dev-app.sh api PUT api/patients/1 @.dev-app/tasks/body.json) >"$work/out" 2>"$work/err"
st=$?
set -e
check "api：@<ファイル> は作業コピーからの相対パス（手順書の形 @.dev-app/tasks/…）でも送れる" \
  '[[ $st -eq 0 ]] && curl_called "--data-binary @$c/.dev-app/tasks/body.json"'
FAKE_SESSION=200 FAKE_STATUS=403 run_api GET api/admin
check "api：2xx・3xx でなければ終了コード1で、本文と状態の番号は出す" '[[ $st -eq 1 ]] && grep -qF "HTTP 403" "$work/err" && grep -qF "{\"ok\":true}" "$work/out"'
FAKE_LOGIN=500 run_api GET api/patients
check "api：ログインできなければ止まり、API を呼ばない" '[[ $st -ne 0 ]] && ! grep -q "api/patients" "$work/log.curl"'
api_should_stop() { # $1 = 説明、残り = api の引数。curl を呼ばずに止まること
  local what="$1"; shift
  run_api "$@"
  check "$what" '[[ $st -ne 0 ]] && [[ ! -s "$work/log.curl" ]]'
}
api_should_stop "api：知らない方法（HEAD）は断る" HEAD api/patients
api_should_stop "api：api/ の下でないパスは断る" GET healthz
api_should_stop "api：ほかのホストを指す形は断る" GET //example.com/api/x
api_should_stop "api：URL をまるごと渡す形は断る" GET http://example.com/api/x
api_should_stop "api：.. を含むパスは断る" GET api/../healthz
api_should_stop "api：空白を含むパスは断る" GET "api/a b"
api_should_stop "api：GET に本文は付けない" GET api/patients '{"x":1}'
api_should_stop "api：利用者IDの形でなければ断る" --as 'Bad"User' GET api/patients
api_should_stop "api：引数が足りなければ断る" GET
ln -s "$c/.dev-app/tasks/body.json" "$c/.dev-app/tasks/body-link.json"
FAKE_SESSION=200 api_should_stop "api：本文のファイルがリンクなら断る" POST api/patients "@$c/.dev-app/tasks/body-link.json"
rm "$c/.dev-app/tasks/body-link.json"
# 作業コピーの外のファイルは読まない（必須の指摘、#806）。担当のプロファイルが断る外の読み取りを、このスクリプトが代わりにしない
printf '{"secret":"outside"}\n' >"$work/outside-body.json"
FAKE_SESSION=200 api_should_stop "api：作業コピーの外の本文のファイル（絶対パス）は断り、curl を呼ばない" POST api/patients "@$work/outside-body.json"
check "api：作業コピーの外の本文のファイルの理由が出力にある" 'grep -q "作業コピーの中" "$work/err"'
FAKE_SESSION=200 api_should_stop "api：.. で作業コピーの外に出る本文のファイルは断る" POST api/patients "@$c/.dev-app/../../outside-body.json"
mkdir -p "$work/outside-dir"
printf '{"secret":"outside"}\n' >"$work/outside-dir/body.json"
ln -s "$work/outside-dir" "$c/.dev-app/tasks/dir-link"
FAKE_SESSION=200 api_should_stop "api：作業コピーの中のフォルダのリンクを通して外のファイルを指しても、実体にして断る" POST api/patients "@$c/.dev-app/tasks/dir-link/body.json"
rm "$c/.dev-app/tasks/dir-link"
ln "$work/outside-body.json" "$c/.dev-app/tasks/hard.json"
FAKE_SESSION=200 api_should_stop "api：外のファイルと実体を共有する（ハードリンクの）本文のファイルは断る" POST api/patients "@$c/.dev-app/tasks/hard.json"
rm "$c/.dev-app/tasks/hard.json"
if [[ "$(id -u)" -ne 0 ]]; then
  FAKE_SESSION=200 api_should_stop "api：持ち主が自分でない本文のファイルは断る" POST api/patients "@/etc/hostname"
fi
# 作業場の無視の設定がないコピー（git の作業コピーでもない $a）で試す
: >"$work/log.curl"
set +e
PATH="$work/bin4:$work/bin:$PATH" FAKE_LOG="$work/log" "$a/scripts/dev-app.sh" api GET api/patients >"$work/out" 2>"$work/err"
st=$?
set -e
check "api：作業場が git に無視されていなければ、ログインの記録を作らずに止まる" '[[ $st -ne 0 ]] && [[ ! -s "$work/log.curl" ]] && [[ ! -e "$a/.dev-app" ]]'

echo "== ワンタイムコード =="
code="$("$a/scripts/dev-app.sh" code 2>/dev/null)"
check "code：6桁の数字を出す" '[[ "$code" =~ ^[0-9]{6}$ ]]'

echo "== 古い環境の片付け（prune、#266） =="
# 偽の docker（片付け用）：$FAKE_FIX の1行が1つの物（種類|プロジェクト|ID|時刻1|時刻2|作業フォルダ）。
#   種類 c=コンテナ（作成|起動|作業フォルダ）、n=ネットワーク（作成の秒）、v=ボリューム（作成）、i=イメージ。消すと行が消え、記録に RM が残る。
#   FAKE_FAIL_INSPECT の ID は、時刻を読む inspect で「見つからない」扱い（本物と同じく、ほかのIDの分は出してから終了コード1）。
#   FAKE_FAIL_RM の ID は、消すときに失敗する。
mkdir -p "$work/bin2"
cat >"$work/bin2/docker" <<'EOF'
#!/usr/bin/env bash
( IFS=$'\x1f'; printf '%s\n' "$*" ) >>"$FAKE_LOG"
K="com.docker.compose.project"
kind_of() { case "$1" in ps|rm|inspect|container) echo c ;; network) echo n ;; volume) echo v ;; image) echo i ;; esac; }
filter_project() { # 引数から --filter label=K=P の P を出す（なければ空）
  local a prev=""
  for a in "$@"; do
    if [[ "$prev" == "--filter" && "$a" == "label=$K="* ]]; then printf '%s' "${a#label=$K=}"; fi
    prev="$a"
  done
}
rows() { awk -F'|' -v k="$1" '$1 == k' "$FAKE_FIX"; }
remove_ids() { # $1 = 種類、残り = ID
  local k="$1" id; shift
  for id in "$@"; do
    [[ " ${FAKE_FAIL_RM:-} " != *" $id "* ]] || { echo "fake: in use: $id" >&2; exit 1; }
    grep -q "^$k|[^|]*|$id|" "$FAKE_FIX" || { echo "no such object: $id" >&2; exit 1; }
    printf 'RM %s %s\n' "$k" "$(awk -F'|' -v k="$k" -v i="$id" '$1 == k && $3 == i { print $2 }' "$FAKE_FIX")" >>"$FAKE_LOG.rm"
    awk -F'|' -v k="$k" -v i="$id" '!($1 == k && $3 == i)' "$FAKE_FIX" >"$FAKE_FIX.tmp" && mv "$FAKE_FIX.tmp" "$FAKE_FIX"
  done
}
if [[ "$1" == "compose" ]]; then
  for a in "$@"; do [[ "$a" != "port" ]] || { printf '127.0.0.1:43210\n'; break; }; done
  exit 0
fi
k="$(kind_of "$1")"
case "$1" in container|network|volume|image) shift ;; esac
case "$1" in
  ls|ps)
    p="$(filter_project "$@")"
    if [[ -n "$p" ]]; then rows "$k" | awk -F'|' -v p="$p" '$2 == p { print $3 }'
    else rows "$k" | cut -d'|' -f2; fi ;;
  inspect)
    shift; fmt="$2"; shift 2
    st=0
    for id in "$@"; do
      if [[ "$fmt" != *working_dir* && " ${FAKE_FAIL_INSPECT:-} " == *" $id "* ]]; then echo "Error: No such object: $id" >&2; st=1; continue; fi
      line="$(rows "$k" | awk -F'|' -v i="$id" '$3 == i')"
      [[ -n "$line" ]] || { echo "no such object: $id" >&2; exit 1; }
      IFS='|' read -r _ _ _ t1 t2 wd <<<"$line"
      case "$fmt" in
        *working_dir*) printf '%s\n' "$wd" ;;
        *StartedAt*) printf '%s|%s\n' "$t1" "$t2" ;;
        *) printf '%s\n' "$t1" ;;
      esac
    done
    exit "$st" ;;
  rm)
    shift
    while [[ "${1:-}" == -* ]]; do shift; done
    remove_ids "$k" "$@" ;;
  *) echo "fake docker: unexpected $*" >&2; exit 1 ;;
esac
EOF
chmod +x "$work/bin2/docker"

rfc() { date -u -d "@$(( $(date +%s) - $1 ))" +%Y-%m-%dT%H:%M:%S.123456789Z; } # $1 秒前
ago() { printf '%s\n' "$(( $(date +%s) - $1 ))"; }
repo="$(make_copy "repo")"
git -C "$repo" init -q
wts="$repo/.claude/worktrees"
mkdir -p "$wts/recent" "$wts/old" "$wts/w-20261204T000000Z-qa-1" "$wts/w-20261204T000001Z-qa-2" \
  "$wts/w-20261204T000002Z-qa-3" "$wts/w-20261204T000000Z-qa-1/.claude/worktrees/agent-nested" "$wts/started" "$wts/netnew" "$wts/badtime" \
  "$work/other/deploy" "$wts/ifail" "$wts/nfail" "$wts/vfail" "$wts/notime"
agents="$work/home/.local/state/zero/agents"
mkdir -p "$agents/20261204T000000Z-qa-1" "$agents/20261204T000001Z-qa-2" "$agents/20261204T000002Z-qa-3"
# qa-1 は終わった。qa-2 は動いている（exit がない）。qa-3 は exit があるが、記録の作業コピーが別の場所（同じ名前の別物とみなさない）
printf 'worktree=%s\n' "$wts/w-20261204T000000Z-qa-1" >"$agents/20261204T000000Z-qa-1/meta"; echo 0 >"$agents/20261204T000000Z-qa-1/exit"
printf 'worktree=%s\n' "$wts/w-20261204T000001Z-qa-2" >"$agents/20261204T000001Z-qa-2/meta"
printf 'worktree=%s\n' "/elsewhere/w-20261204T000002Z-qa-3" >"$agents/20261204T000002Z-qa-3/meta"; echo 0 >"$agents/20261204T000002Z-qa-3/exit"
self="$("$repo/scripts/dev-app.sh" name)"
# コンテナのない環境（#1030）。名前は作業コピーのパスから dev-app.sh と同じ決め方で作る（ここでは別に書いて、決め方の食い違いも見つける）
env_name() { # $1 = 作業コピーのパス
  local base
  base="$(basename "$1" | tr '[:upper:]' '[:lower:]' | sed -e 's/[^a-z0-9]/-/g' | cut -c1-30)"
  printf 'zero-wt-%s-%s\n' "${base%-}" "$(printf '%s' "$1" | sha256sum | cut -c1-8)"
}
check "コンテナのない環境の試験に使う名前の決め方が dev-app.sh と同じ" '[[ "$(env_name "$repo")" == "$self" ]]'
# 担当の記録だけがある（作業コピーは片付き済み。名前が30文字で切れる長い役割）
gone_id="20261205T000000Z-clinical-safety-reviewer-1030"
mkdir -p "$agents/$gone_id"; printf 'worktree=%s\n' "$wts/w-$gone_id" >"$agents/$gone_id/meta"; echo 0 >"$agents/$gone_id/exit"
no_gone="$(env_name "$wts/w-$gone_id")"
# 作業コピーが残っている：担当が終わった・その中の作業コピー・動いている担当・担当のものでない。git の一覧に載せる
git -C "$repo" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m init
done_id="20261205T000001Z-ux-designer-2"; run_id="20261205T000002Z-ux-designer-3"
for d in "w-$done_id" "w-$done_id/.claude/worktrees/agent-n" "w-$run_id" plain pruned; do git -C "$repo" worktree add -q --detach "$wts/$d"; done
mkdir -p "$agents/$done_id" "$agents/$run_id"
printf 'worktree=%s\n' "$wts/w-$done_id" >"$agents/$done_id/meta"; echo 0 >"$agents/$done_id/exit"
printf 'worktree=%s\n' "$wts/w-$run_id" >"$agents/$run_id/meta"
no_done="$(env_name "$wts/w-$done_id")"; no_nested="$(env_name "$wts/w-$done_id/.claude/worktrees/agent-n")"
no_running="$(env_name "$wts/w-$run_id")"; no_plain="$(env_name "$wts/plain")"
# フォルダは消えたが git の一覧には残っている
rm -rf "$wts/pruned"; no_pruned="$(env_name "$wts/pruned")"
# 残すもの：別のリポジトリの同じ名前の作業コピー、名前の前半だけ同じ（ハッシュが違う）、記録も作業コピーもない担当
no_other="$(env_name "$work/other/.claude/worktrees/w-$gone_id")"
no_fakehash="${no_done%-*}-0123abcd"
no_norecord="$(env_name "$wts/w-20261205T000009Z-qa-9")"
h=3600 never="0001-01-01T00:00:00Z"
write_fixture() {
  cat >"$work/fix" <<EOF
c|zero-wt-recent-00000001|c01|$(rfc $((1 * h)))|$(rfc $((1 * h)))|$wts/recent/deploy
n|zero-wt-recent-00000001|n01|$(ago $((1 * h)))
c|zero-wt-old-00000002|c02|$(rfc $((7 * h)))|$(rfc $((7 * h)))|$wts/old/deploy
c|zero-wt-old-00000002|c02b|$(rfc $((8 * h)))|$never|$wts/old/deploy
n|zero-wt-old-00000002|n02|$(ago $((7 * h)))
n|zero-wt-old-00000002|n02b|$(ago $((7 * h)))
v|zero-wt-old-00000002|v02|$(rfc $((7 * h)))
i|zero-wt-old-00000002|i02|
c|zero-wt-gone-00000003|c03|$(rfc 60)|$(rfc 60)|$wts/gone/deploy
n|zero-wt-gone-00000003|n03|$(ago 60)
c|zero-wt-done-00000004|c04|$(rfc 60)|$(rfc 60)|$wts/w-20261204T000000Z-qa-1/deploy
c|zero-wt-nested-00000005|c05|$(rfc 60)|$(rfc 60)|$wts/w-20261204T000000Z-qa-1/.claude/worktrees/agent-nested/deploy
c|zero-wt-running-00000006|c06|$(rfc 60)|$(rfc 60)|$wts/w-20261204T000001Z-qa-2/deploy
c|zero-wt-elsewhere-00000007|c07|$(rfc 60)|$(rfc 60)|$wts/w-20261204T000002Z-qa-3/deploy
c|zero-wt-started-00000008|c08|$(rfc $((9 * h)))|$(rfc $((1 * h)))|$wts/started/deploy
c|zero-wt-netnew-00000009|c09|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/netnew/deploy
n|zero-wt-netnew-00000009|n09|$(ago $((1 * h)))
c|zero-wt-badtime-0000000a|c0a|kowareta|$never|$wts/badtime/deploy
c|zero-wt-other-0000000b|c0b|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$work/other/deploy
c|zero-wt-dotdot-0000000c|c0c|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/../../../other/deploy
c|zero-wt-mixed-0000000d|c0d|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/old/deploy
c|zero-wt-mixed-0000000d|c0d2|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$work/zz-other/deploy
v|zero-wt-volonly-0000000e|v0e|$(rfc $((9 * h)))
n|$no_gone|n21|$(ago 60)
v|$no_gone|v21|$(rfc 60)
n|$no_done|n22|$(ago 60)
n|$no_nested|n23|$(ago 60)
n|$no_pruned|n24|$(ago 60)
n|$no_running|n25|$(ago $((9 * h)))
n|$no_plain|n26|$(ago $((9 * h)))
n|$no_other|n27|$(ago $((9 * h)))
n|$no_fakehash|n28|$(ago $((9 * h)))
n|$no_norecord|n29|$(ago $((9 * h)))
c|$self|cself|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$repo/deploy
c|zero-wt-main-0000000f|c0f|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$repo/deploy
c|zero|cz|$(rfc $((99 * h)))|$(rfc $((99 * h)))|$repo/deploy
n|zero|nz|$(ago $((99 * h)))
c|zero-wt-ifail-00000011|c11|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/ifail/deploy
c|zero-wt-ifail-00000011|c11b|$(rfc 60)|$(rfc 60)|$wts/ifail/deploy
n|zero-wt-ifail-00000011|n11|$(ago $((9 * h)))
c|zero-wt-nfail-00000012|c12|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/nfail/deploy
n|zero-wt-nfail-00000012|n12|$(ago 60)
c|zero-wt-vfail-00000013|c13|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/vfail/deploy
v|zero-wt-vfail-00000013|v13|$(rfc 60)
c|zero-wt-notime-00000014|c14|||$wts/notime/deploy
c|zero-wt-dotend-00000015|c15|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/../deploy
c|zero-wt-Bad-00000010|cbad|$(rfc $((9 * h)))|$(rfc $((9 * h)))|$wts/gone/deploy
EOF
}
run_prune() { # 引数は dev-app.sh に渡す
  : >"$work/log"; : >"$work/log.rm"
  FAKE_FAIL_INSPECT="${FAKE_FAIL_INSPECT-c11b n12 v13}" PATH="$work/bin2:$work/bin:$PATH" HOME="$work/home" FAKE_LOG="$work/log" FAKE_FIX="$work/fix" "$repo/scripts/dev-app.sh" "$@" >"$work/out" 2>&1
}
removed_projects() { sed -n 's/^RM [a-z] //p' "$work/log.rm" | sort -u | tr '\n' ' '; }
sorted_names() { printf '%s\n' "$@" | sort -u | tr '\n' ' '; }
containerless=("$no_gone" "$no_done" "$no_nested" "$no_pruned")
expected="$(sorted_names zero-wt-done-00000004 zero-wt-gone-00000003 zero-wt-main-0000000f zero-wt-nested-00000005 zero-wt-old-00000002 "${containerless[@]}")"

write_fixture
run_prune prune --dry-run
check "prune --dry-run：何も消さない" '[[ ! -s "$work/log.rm" ]] && ! grep -q $'"'"'\x1f'"'"'rm'"'"'\x1f'"'"' "$work/log"'
check "prune --dry-run：消すものと理由を出す" 'grep -q "消す zero-wt-gone-00000003：作業コピーがもう無い" "$work/out" && grep -q "消す zero-wt-done-00000004：作業コピーの担当が終わっている" "$work/out" && grep -q "消す zero-wt-old-00000002：最後の動きから6時間を過ぎた" "$work/out"'
check "prune --dry-run：inspect の失敗・時刻なしは、残す理由を出す" 'grep -q "残す zero-wt-ifail-00000011：コンテナの時刻を読めない" "$work/out" && grep -q "残す zero-wt-nfail-00000012：ネットワークの時刻を読めない" "$work/out" && grep -q "残す zero-wt-vfail-00000013：ボリュームの時刻を読めない" "$work/out" && grep -q "残す zero-wt-notime-00000014：時刻を1つも読めない" "$work/out"'
check "prune --dry-run：残すものと理由を出す" 'grep -q "残す zero-wt-running-00000006：最後の動きから6時間以内" "$work/out" && grep -q "残す $self：自分の環境" "$work/out"'

write_fixture
run_prune prune
check "prune：消すのは、作業コピーが無い・担当が終わった（中の作業コピーも）・6時間を過ぎた（本体の作業コピーも）ものだけ" '[[ "$(removed_projects)" == "$expected" ]]'
check "prune：動いている担当（exit がない）の環境は消さない" '! grep -q "running-00000006" "$work/log.rm"'
check "prune：exit があっても記録の作業コピーが違う担当の環境は消さない" '! grep -q "elsewhere-00000007" "$work/log.rm"'
check "prune：作成が古くても、最近起動したコンテナのある環境は消さない" '! grep -q "started-00000008" "$work/log.rm"'
check "prune：最近作られたネットワークのある環境は消さない" '! grep -q "netnew-00000009" "$work/log.rm"'
check "prune：時刻が読めない環境は消さない" '! grep -q "badtime-0000000a" "$work/log.rm"'
check "prune：ほかのリポジトリ・.. を含む・作業フォルダが混ざった環境は消さない" '! grep -qE "other-0000000b|dotdot-0000000c|mixed-0000000d" "$work/log.rm"'
check "prune：時刻を読む inspect が失敗した環境は消さない（コンテナ・ネットワーク・ボリュームのどれでも。一部の時刻が古くても）" '! grep -qE "ifail-00000011|nfail-00000012|vfail-00000013" "$work/log.rm"'
check "prune：時刻を1つも数えられない（inspect が何も返さない）環境は消さない" '! grep -q "notime-00000014" "$work/log.rm"'
check "prune：作業フォルダが /.. で終わる環境は消さない" '! grep -q "dotend-00000015" "$work/log.rm"'
check "prune：コンテナがなく持ち主の分からない環境は消さない" '! grep -q "volonly-0000000e" "$work/log.rm"'
check "prune：コンテナのない環境は、作業コピーが片付いた担当のものなら、ネットワークもボリュームも消す（#1030）" 'grep -qx "RM n $no_gone" "$work/log.rm" && grep -qx "RM v $no_gone" "$work/log.rm"'
check "prune：コンテナのない環境は、担当が終わった作業コピー（中の作業コピーも）・フォルダが消えて git の一覧に残るもののも消す（#1030）" 'grep -qx "RM n $no_done" "$work/log.rm" && grep -qx "RM n $no_nested" "$work/log.rm" && grep -qx "RM n $no_pruned" "$work/log.rm"'
check "prune：コンテナのない環境は、動いている担当・担当のものでない作業コピーのものなら、古くても消さない（#1030）" '! grep -qE " ($no_running|$no_plain)$" "$work/log.rm"'
check "prune：コンテナのない環境は、別のリポジトリ・ハッシュの違う名前・記録のない担当のものなら消さない（#1030）" '! grep -qE " ($no_other|$no_fakehash|$no_norecord)$" "$work/log.rm"'
check "prune：自分の環境・共有の開発用DB（zero）・名前の形が違うものは消さない" '! grep -qE " ($self|zero|zero-wt-Bad-00000010)$" "$work/log.rm"'
check "prune：コンテナ・ネットワーク・ボリューム・イメージをそろって消す" 'grep -qx "RM c zero-wt-old-00000002" "$work/log.rm" && grep -qx "RM n zero-wt-old-00000002" "$work/log.rm" && grep -qx "RM v zero-wt-old-00000002" "$work/log.rm" && grep -qx "RM i zero-wt-old-00000002" "$work/log.rm" && ! grep -q "zero-wt-old-00000002" "$work/fix"'
check "prune：compose のファイルを読まない（ほかの作業コピーの compose を動かさない）" '! grep -q "^compose" "$work/log"'
run_prune prune
check "prune：2回目は何も消さない" '[[ ! -s "$work/log.rm" ]]'

write_fixture
ZERO_DEV_APP_STALE_HOURS=10 run_prune prune
check "prune：時間を延ばすと、その時間を過ぎていないものは消さない" '[[ "$(removed_projects)" == "$(sorted_names zero-wt-done-00000004 zero-wt-gone-00000003 zero-wt-nested-00000005 "${containerless[@]}")" ]]'
write_fixture
check "prune：時間の指定が整数でなければ止まる" '! ZERO_DEV_APP_STALE_HOURS=0 run_prune prune && ! ZERO_DEV_APP_STALE_HOURS="1;x" run_prune prune && [[ ! -s "$work/log.rm" ]]'
check "prune：知らない引数では止まる" '! run_prune prune --force && [[ ! -s "$work/log.rm" ]]'
check "prune：git の作業コピーの外では止まる" '! PATH="$work/bin2:$PATH" HOME="$work/home" FAKE_LOG="$work/log" FAKE_FIX="$work/fix" "$a/scripts/dev-app.sh" prune >/dev/null 2>&1'

write_fixture
set +e
FAKE_FAIL_RM="n02" run_prune prune
st=$?
set -e
check "prune：ネットワークを消せなかったら「消せませんでした」と出し、失敗を数えて終了コードが0でない" '[[ $st -ne 0 ]] && grep -q "古い環境を消せませんでした zero-wt-old-00000002" "$work/out" && ! grep -q "古い環境を消しました zero-wt-old-00000002" "$work/out" && grep -q "1件失敗" "$work/out"'
check "prune：1つの環境で失敗しても、ほかの古い環境は消す" 'grep -qx "RM c zero-wt-gone-00000003" "$work/log.rm" && grep -qx "RM c zero-wt-main-0000000f" "$work/log.rm"'

write_fixture
run_prune up || true
check "up：起動の前に古い環境を片付ける" '[[ "$(removed_projects)" == "$expected" ]] && [[ "$(grep -n "^ps" "$work/log" | head -1 | cut -d: -f1)" -lt "$(grep -n "^compose.*up" "$work/log" | head -1 | cut -d: -f1)" ]]'
write_fixture
ZERO_DEV_APP_NO_PRUNE=1 run_prune up || true
check "up：ZERO_DEV_APP_NO_PRUNE=1 なら片付けない" '[[ ! -s "$work/log.rm" ]] && ! grep -q "^ps" "$work/log"'

echo "== アプリなしでブラウザを動かした後のネットワーク（ui-book・album --mocks-only、#1030） =="
# 見本帳のビルド（node）は偽物にする。compose run は偽の docker が成功で返す
printf '#!/usr/bin/env bash\nexit 0\n' >"$work/bin2/node"; chmod +x "$work/bin2/node"
mkdir -p "$repo/design/mocks"
self_net="n|$self|nself|$(ago 60)"
for c in "ui-book" "album --mocks-only"; do
  printf '%s\n' "$self_net" "n|$no_running|n25|$(ago 60)" >"$work/fix"
  # shellcheck disable=SC2086 # 引数を語に分けて渡す
  ZERO_SCREENS_ROOT="$work/screens" run_prune $c && st=0 || st=$?
  check "$c：コンテナがなければ、終わりに自分のネットワークだけを消す" '[[ $st -eq 0 && "$(cat "$work/log.rm")" == "RM n $self" ]] && grep -q "^compose.*browser" "$work/log"'
  printf '%s\n' "$self_net" "c|$self|cself|$(rfc 60)|$(rfc 60)|$repo/deploy" >"$work/fix"
  # shellcheck disable=SC2086
  ZERO_SCREENS_ROOT="$work/screens" run_prune $c && st=0 || st=$?
  check "$c：自分のコンテナ（起動中・停止中のアプリ）があれば、ネットワークを消さない" '[[ $st -eq 0 && ! -s "$work/log.rm" ]] && grep -q "^compose.*browser" "$work/log"'
done
printf '%s\n' "$self_net" >"$work/fix"
ZERO_SCREENS_ROOT="$work/screens" FAKE_FAIL_RM="nself" run_prune ui-book && st=0 || st=$?
check "ui-book：ネットワークを消せなくても、撮影の結果（終了コード）は変えない" '[[ $st -eq 0 ]] && grep -q "^network.*rm" "$work/log"'

echo "== 本物の docker compose で読んだ構成 =="
command -v docker >/dev/null 2>&1 || { ng "docker がありません"; printf '\n結果：通過 %d、失敗 %d\n' "$pass" "$fail"; exit 1; }
"$a/scripts/dev-app.sh" config >"$work/config.json"
if python3 -I - "$work/config.json" "$na" <<'EOF'
import json, sys
c = json.load(open(sys.argv[1], encoding="utf-8"))
project = sys.argv[2]
errors = []
if c.get("name") != project:
    errors.append(f"プロジェクト名が {c.get('name')}")
s = c["services"]
if s["db"].get("ports"):
    errors.append(f"DBのポートをホストに出している: {s['db'].get('ports')}")
ports = s["app"].get("ports") or []
if len(ports) != 1 or ports[0].get("host_ip") != "127.0.0.1" or ports[0].get("published") not in (None, "") or ports[0].get("target") != 8080:
    errors.append(f"アプリのポートが 127.0.0.1 の空きポートでない: {ports}")
for name, svc in s.items():
    if name == "db":
        continue
    if (svc.get("environment") or {}).get("ASPNETCORE_ENVIRONMENT") != "LocalCompose":
        errors.append(f"{name} の環境名が LocalCompose でない")
    if svc.get("image"):
        errors.append(f"{name} に image がある（重ね合わせでイメージを差し替えない）")
for key, vol in (c.get("volumes") or {}).items():
    if not str(vol.get("name", "")).startswith(project + "_"):
        errors.append(f"ボリューム {key} の名前がプロジェクトで分かれていない: {vol.get('name')}")
if set(s) != {"db", "app-bootstrap", "app-migrate", "app"}:
    errors.append(f"サービスの一覧が想定と違う: {sorted(s)}")
for e in errors:
    print("  " + e)
sys.exit(1 if errors else 0)
EOF
then ok "重ね合わせた構成：DBのポートなし・アプリは 127.0.0.1 の空きポート・ボリュームはプロジェクトごと・環境名 LocalCompose"
else ng "重ね合わせた構成：DBのポートなし・アプリは 127.0.0.1 の空きポート・ボリュームはプロジェクトごと・環境名 LocalCompose"
fi

# クラウドの重ね合わせ（#717）：プロキシの環境変数を、偽の値で渡して読む。ビルドの網と引数のほかは、印のない構成と同じこと
proxy_env=(HTTP_PROXY=http://fake-proxy.invalid:3128 HTTPS_PROXY=http://fake-proxy.invalid:3128 NO_PROXY=localhost,127.0.0.1
  http_proxy=http://fake-proxy.invalid:3128 https_proxy=http://fake-proxy.invalid:3128 no_proxy=localhost,127.0.0.1)
env "${proxy_env[@]}" CLAUDE_CODE_REMOTE=true "$a/scripts/dev-app.sh" config >"$work/config-cloud.json"
env "${proxy_env[@]}" "$a/scripts/dev-app.sh" config >"$work/config-vm-proxy.json"
if python3 -I - "$work/config.json" "$work/config-cloud.json" "$work/config-vm-proxy.json" "$root/scripts/cloud/remote-flag.sh" "$a" <<'EOF'
import copy, json, os, re, sys
base = json.load(open(sys.argv[1], encoding="utf-8"))
cloud = json.load(open(sys.argv[2], encoding="utf-8"))
vm = json.load(open(sys.argv[3], encoding="utf-8"))
names = re.search(r"^ZERO_PROXY_VARS=\(([^)]*)\)", open(sys.argv[4], encoding="utf-8").read(), re.M).group(1).split()
errors = []
built = ["app-bootstrap", "app-migrate", "app"]
for name in built:
    b = cloud["services"][name].get("build") or {}
    if b.get("network") != "host":
        errors.append(f"{name}：ビルドの網が host でない: {b.get('network')}")
    if sorted(b.get("args") or {}) != sorted(names):
        errors.append(f"{name}：ビルドの引数が remote-flag.sh の ZERO_PROXY_VARS と違う: {sorted(b.get('args') or {})} / {sorted(names)}")
    if (b.get("args") or {}).get("HTTP_PROXY") != "http://fake-proxy.invalid:3128":
        errors.append(f"{name}：プロキシの値が環境から渡っていない")
    # 証明書の束（#785）：ビルドの秘密 zero_build_ca だけ。サービスの実行時の secrets（コンテナに残る形）にはしない
    if [s.get("source") for s in (b.get("secrets") or [])] != ["zero_build_ca"]:
        errors.append(f"{name}：ビルドの秘密が zero_build_ca だけでない: {b.get('secrets')}")
    if "secrets" in cloud["services"][name]:
        errors.append(f"{name}：実行時の secrets が付いた（証明書の束はビルドの間だけ渡す）")
    for key in ("network", "args", "secrets"):
        if key in (vm["services"][name].get("build") or {}):
            errors.append(f"{name}：印がないのに、ビルドに {key} が付いた（環境にプロキシ・証明書があっても、仮想マシン・CI では渡さない）")
ca = (cloud.get("secrets") or {}).get("zero_build_ca") or {}
if sorted(cloud.get("secrets") or {}) != ["zero_build_ca"] or not ca.get("file") or os.path.realpath(ca["file"]).startswith(os.path.realpath(sys.argv[5]) + "/"):
    errors.append(f"最上位の secrets が、リポジトリの外の束を指す zero_build_ca だけでない: {cloud.get('secrets')}")
if "secrets" in vm:
    errors.append("印がないのに、最上位の secrets がある")
if vm != base:
    errors.append("印がなければ、環境にプロキシがあっても構成は変わらないはずが、違いがある")
# ビルドの網・引数・秘密を除けば、印のない構成と同じ（公開先・環境変数・つながる先などを変えない）
stripped = copy.deepcopy(cloud)
stripped.pop("secrets", None)
for name in built:
    stripped["services"][name]["build"].pop("network", None)
    stripped["services"][name]["build"].pop("args", None)
    stripped["services"][name]["build"].pop("secrets", None)
if stripped != base:
    errors.append("ビルドの網・引数・秘密のほかにも、印のない構成との違いがある")
for e in errors:
    print("  " + e)
sys.exit(1 if errors else 0)
EOF
then ok "クラウドの構成：3つのサービスのビルドだけに host の網・プロキシの環境変数・証明書の束（ビルドの秘密）が渡り、ほかは印のない構成と同じ。印がなければ渡さない"
else ng "クラウドの構成：3つのサービスのビルドだけに host の網・プロキシの環境変数・証明書の束（ビルドの秘密）が渡り、ほかは印のない構成と同じ。印がなければ渡さない"
fi

docker compose -p "$na" -f "$a/deploy/compose.yaml" -f "$a/deploy/compose.worktree.yaml" --profile app --profile browser \
  config --format json >"$work/config-browser.json"
if python3 -I - "$work/config-browser.json" "$a/web" <<'EOF'
import json, os, sys
c = json.load(open(sys.argv[1], encoding="utf-8"))
errors = []
b = c["services"]["browser"]
nets = c.get("networks") or {}
if sorted(b.get("networks") or {}) != ["browser-only"]:
    errors.append(f"ブラウザのつながる先が browser-only だけでない: {sorted(b.get('networks') or {})}")
if (nets.get("browser-only") or {}).get("internal") is not True:
    errors.append("browser-only が外への出口のないネットワーク（internal）でない")
for name, svc in c["services"].items():
    if name not in ("app", "browser") and "browser-only" in (svc.get("networks") or {}):
        errors.append(f"{name} が browser-only につながっている（ブラウザから届く）")
if sorted(c["services"]["app"].get("networks") or {}) != ["browser-only", "default"]:
    errors.append(f"アプリのつながる先が default（DB・ホストへの公開）と browser-only（ブラウザ）でない: {sorted(c['services']['app'].get('networks') or {})}")
# 許すものだけを書く：下の項目以外の設定（ports・network_mode・privileged・cap_add・devices・ipc・pid・extra_hosts・userns_mode など）が
# 1つでも増えたら落ちる。増やすときは、ここと理由を同じPRで直す。
allowed_keys = {"profiles", "restart", "cap_drop", "command", "entrypoint", "environment", "image", "init", "networks",
                "security_opt", "shm_size", "volumes", "working_dir"}
extra = sorted(set(b) - allowed_keys)
if extra:
    errors.append(f"ブラウザに許していない設定がある: {extra}")
if b.get("cap_drop") != ["ALL"]:
    errors.append(f"cap_drop が ALL だけでない: {b.get('cap_drop')}")
if b.get("security_opt") != ["no-new-privileges:true"]:
    errors.append(f"security_opt が no-new-privileges だけでない: {b.get('security_opt')}")
if b.get("init") is not True:
    errors.append("init がない")
if str(b.get("shm_size")) != str(1024 ** 3):
    errors.append(f"shm_size が 1gb でない: {b.get('shm_size')}")
if b.get("profiles") != ["browser"]:
    errors.append(f"profiles が browser だけでない: {b.get('profiles')}")
vols = b.get("volumes") or []
if len(vols) != 1 or vols[0].get("type") != "bind" or vols[0].get("target") != "/web" or vols[0].get("read_only") is not True:
    errors.append(f"ボリュームが /web の読み取り専用だけでない: {vols}")
elif os.path.realpath(vols[0].get("source", "")) != os.path.realpath(sys.argv[2]):
    errors.append(f"ボリュームのマウント元が、作業コピーの web だけでない: {vols[0].get('source')}")
elif not set(vols[0]) <= {"type", "source", "target", "read_only", "bind"} or set(vols[0].get("bind") or {}) - {"create_host_path"}:
    errors.append(f"ボリュームに許していない項目がある: {vols[0]}")
env_ok = {"HOME", "PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD", "ZERO_APP_UPSTREAM", "ZERO_APP_URL", "ZERO_SCREENS_DIR"}
if set(b.get("environment") or {}) != env_ok:
    errors.append(f"環境変数が想定と違う: {sorted(b.get('environment') or {})}")
for e in errors:
    print("  " + e)
sys.exit(1 if errors else 0)
EOF
then ok "ブラウザの構成：つながるのは外への出口のない browser-only だけで、そこにはアプリだけ。権限を落とし、web は読み取り専用"
else ng "ブラウザの構成：つながるのは外への出口のない browser-only だけで、そこにはアプリだけ。権限を落とし、web は読み取り専用"
fi

printf '\n結果：通過 %d、失敗 %d\n' "$pass" "$fail"
[[ "$fail" -eq 0 ]]
