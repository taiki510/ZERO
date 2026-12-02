#!/usr/bin/env bash
# scripts/dev-app.sh（作業コピーごとのアプリの起動、#164）の試験。
#  - 偽の docker・curl で、どのコマンドも作業コピー専用のプロジェクト名と重ね合わせのファイルを渡すこと、
#    共有の開発用DB（プロジェクト zero）に向かないこと、止める・消すの違い、公開先が 127.0.0.1 でなければ止まることを確かめる。
#  - 本物の docker compose で、重ね合わせた後の構成（docker compose config。デーモンは要らない）を読み、DBのポートを出さない、
#    アプリは 127.0.0.1 の空いているポート、ボリュームの名前がプロジェクトで分かれる、環境名が LocalCompose のまま、を確かめる。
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

make_copy() {
  local d="$work/$1"
  mkdir -p "$d/scripts" "$d/deploy"
  cp "$root/scripts/dev-app.sh" "$d/scripts/"
  cp "$root/deploy/compose.yaml" "$root/deploy/compose.worktree.yaml" "$d/deploy/"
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

printf '\n結果：通過 %d、失敗 %d\n' "$pass" "$fail"
[[ "$fail" -eq 0 ]]
