#!/usr/bin/env bash
# scripts/dev-app.sh（作業コピーごとのアプリの起動、#164）の試験。
#  - 偽の docker・curl で、どのコマンドも作業コピー専用のプロジェクト名と重ね合わせのファイルを渡すこと、
#    共有の開発用DB（プロジェクト zero）に向かないこと、止める・消すの違い、公開先が 127.0.0.1 でなければ止まることを確かめる。
#  - 本物の docker compose で、重ね合わせた後の構成（docker compose config。デーモンは要らない）を読み、DBのポートを出さない、
#    アプリは 127.0.0.1 の空いているポート、ボリュームの名前がプロジェクトで分かれる、環境名が LocalCompose のまま、を確かめる。
#  - 画面の確かめ用のブラウザ（browse・e2e、#165）：偽の docker で、作業コピーのプロジェクトの中で動かす、手順のファイルを読み取り専用で
#    渡す、版が食い違えば動かさない、撮影の置き場をリポジトリの中にしない、を確かめる。本物の構成で、ブラウザのつながる先が外への出口のない
#    ネットワークだけであること、@playwright/test（web/package-lock.json）とイメージの版がそろっていることを確かめる。
# 使い方: scripts/test-dev-app.sh（docker compose と python3 が要る）
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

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
  cp "$root/deploy/compose.yaml" "$root/deploy/compose.worktree.yaml" "$d/deploy/"
  # ブラウザの版の確かめ用（中身は版だけ。compose.yaml のイメージと同じ版にしておく）
  mkdir -p "$d/web/node_modules/@playwright/test"
  printf '{\n  "name": "@playwright/test",\n  "version": "%s"\n}\n' "$(image_version "$root")" >"$d/web/node_modules/@playwright/test/package.json"
  printf '%s\n' "$d"
}

run_fake() { # $1 = コピーの場所、残り = dev-app.sh の引数。記録を $work/log に残す
  local d="$1"; shift
  : >"$work/log"
  : >"$work/log.curl"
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

echo "== 画面の確かめ用のブラウザ（browse・e2e） =="
printf 'export default async () => {}\n' >"$work/task.ts"
for c in "browse $work/task.ts" "browse $work/task.ts --size 390x844" "e2e" "e2e --grep NFR-012"; do
  # shellcheck disable=SC2086 # 引数を語に分けて渡す
  ZERO_SCREENS_ROOT="$work/screens" run_fake "$a" $c || true
  check "$c：docker の呼び出しはすべて -p $na と2つの構成ファイル付き" 'all_calls_scoped "$a" "$na"'
  check "$c：ブラウザのサービスを、依存を起こさず、自分の利用者で動かす" \
    'has_call "--profile browser run --rm --no-deps -T --user $(id -u):$(id -g)"'
  check "$c：撮影の置き場（リポジトリの外、本人だけが読める）を /out に渡す" \
    'grep -qF -- "$work/screens/$na/" "$work/log" && [[ "$(stat -c %a "$(find "$work/screens/$na" -mindepth 1 -maxdepth 1 -type d | head -1)")" == 700 ]]'
  rm -rf "$work/screens"
done
ZERO_SCREENS_ROOT="$work/screens" run_fake "$a" browse "$work/task.ts" || true
check "browse：手順のファイルだけを読み取り専用で渡す" 'has_call "-v $work/task.ts:/task/task.ts:ro browser node /web/e2e/browse.ts /task/task.ts --size 1280x800"'
should_stop() { # $1 = 説明、残り = dev-app.sh の引数。止まり、ブラウザを動かさないこと
  local what="$1"; shift
  set +e
  ZERO_SCREENS_ROOT="${SCREENS_ROOT:-$work/screens}" run_fake "$a" "$@"
  st=$?
  set -e
  check "$what" '[[ $st -ne 0 ]] && ! grep -q "browser" "$work/log"'
}
should_stop "browse：画面の大きさの形が違えば止まる" browse "$work/task.ts" --size 1280
should_stop "browse：手順のファイルがなければ止まる" browse "$work/no-such.ts"
printf 'x\n' >"$work/task.sh"
should_stop "browse：手順のファイルが .ts・.mjs など以外なら止まる" browse "$work/task.sh"
SCREENS_ROOT="$a/screens" should_stop "browse：撮影の置き場をリポジトリの中にしない" browse "$work/task.ts"
SCREENS_ROOT="relative/dir" should_stop "browse：撮影の置き場が絶対パスでなければ止まる" browse "$work/task.ts"
ln -s "$a" "$work/repo-link"
SCREENS_ROOT="$work/repo-link/screens" should_stop "browse：リポジトリの中を指すリンク経由の置き場も断る" browse "$work/task.ts"
SCREENS_ROOT="$work/x/../repo-link/screens" should_stop "browse：.. とリンクを含む置き場も、実体にして比べて断る" browse "$work/task.ts"
SCREENS_ROOT="$a//screens/../screens" should_stop "browse：.. と二重スラッシュを含む置き場も断る" browse "$work/task.ts"
SCREENS_ROOT="$work/x/../$(basename "$a")/screens" should_stop "browse：リポジトリから .. で出て戻る置き場は、実体にして比べて断る（文字列の前方一致では通る形）" browse "$work/task.ts"
if [[ "$(id -u)" -ne 0 ]]; then # root は /etc/hostname の持ち主と同じなので、この試験は root では成り立たない
  should_stop "browse：持ち主が自分でない手順のファイルは、その理由で止まる" browse /etc/hostname
  check "browse：持ち主が自分でない手順のファイルの理由が出力にある（拡張子など別の確かめで止まったのではない）" 'grep -q "持ち主が自分ではありません" "$work/out"'
else
  printf 'skip   browse：持ち主の試験2件（root では /etc/hostname の持ち主が自分になり成り立たない）\n'
fi
ln -s "$work/task.ts" "$work/task-link.ts"
should_stop "browse：手順のファイルがシンボリックリンクなら止まる" browse "$work/task-link.ts"
ln "$work/task.ts" "$work/task-hard.ts"
should_stop "browse：手順のファイルにハードリンクがあれば（リンク数が1でなければ）止まる" browse "$work/task.ts"
rm "$work/task-hard.ts"
sed -i 's/"version": "[^"]*"/"version": "0.0.1"/' "$a/web/node_modules/@playwright/test/package.json"
should_stop "browse：@playwright/test とブラウザのイメージの版が違えば止まる" browse "$work/task.ts"
should_stop "e2e：@playwright/test とブラウザのイメージの版が違えば止まる" e2e
rm -rf "$a/web/node_modules"
should_stop "e2e：web の依存部品が入っていなければ止まる" e2e

lock_version="$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))["packages"]["node_modules/@playwright/test"]["version"])' "$root/web/package-lock.json")"
check "web/package-lock.json の @playwright/test（$lock_version）と、compose.yaml のブラウザのイメージの版がそろっている" \
  '[[ -n "$lock_version" && "$lock_version" == "$(image_version "$root")" ]]'

echo "== ワンタイムコード =="
code="$("$a/scripts/dev-app.sh" code 2>/dev/null)"
check "code：6桁の数字を出す" '[[ "$code" =~ ^[0-9]{6}$ ]]'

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
