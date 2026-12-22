#!/usr/bin/env bash
# scripts/verify-scope.sh（手元の検査で流すものの選び方。#1031）の試験と、scripts/verify.sh がその答えのとおりに流すことの試験。
#   - 変更の種類ごとの例と、決められないときに全部を流すこと
#   - 製品のモジュールと試験のフォルダが、選び方の表から漏れていないこと
#   - verify.sh を使い捨てのリポジトリで動かし（dotnet・docker・npm と中の試験は偽物）、流したものを確かめる
# 試験が読む文書・設定との突き合わせは、パスの拾い方を持つ scripts/test-ci-select-jobs.sh で行う。
# 使い方（bash・git が要る）：scripts/test-verify-scope.sh。CI の ops-scripts・backend と verify.sh で動く。
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
pass=0; fail=0
ok() { pass=$((pass + 1)); echo "  通過：$1"; }
ng() { fail=$((fail + 1)); echo "  失敗：$1"; [[ -z "${2:-}" ]] || sed 's/^/      /' <<<"$2"; }

# want <説明> <backend> <名前空間> <frontend> <ops> <ファイル（,区切り）> [ブランチ]
want() {
  local got expected="backend=$2"$'\n'"namespaces=$3"$'\n'"frontend=$4"$'\n'"ops=$5"
  got="$(tr ',' '\n' <<<"$6" | "$src/scripts/verify-scope.sh" "${7:-feat/1-x}" 2>/dev/null)"
  if [[ "$got" == "$expected" ]]; then ok "$1"; else ng "$1（期待：$2 [$3] 画面=$4 運用=$5）" "$got"; fi
}
M=src/Modules/Zero.Modules

echo "== 種類ごとの例"
want "1つのモジュールの実装：そのモジュールの試験だけ" some "Orders" false false "$M.Orders/PrescriptionService.cs"
want "DBの形を変える：全部の表を見る試験（権限の一覧・書き出し・相互運用）も足す" \
  some "FhirApi Records TenantExport TenantIsolation" false false "$M.Records/Migrations/20261222_AddX.cs"
want "書き出しの実装：全部の表を見る試験も足す" \
  some "FhirApi Reception TenantExport TenantIsolation" false false "$M.Reception/ReceptionPortability.cs"
want "ログイン・権限：利用者・ログイン・権限の試験" some "Access Auth Authorization" false false "$M.Access/LoginService.cs"
want "2つのモジュールと画面：両方の試験と画面" some "BillingLink Orders" true false "$M.Orders/A.cs,$M.BillingLink/B.cs,web/src/a.tsx"
want "試験のファイルだけ：そのフォルダの試験" some "Audit" false false "tests/Zero.Api.Tests/Audit/AuditStorageTests.cs"
want "画面だけ：画面の検査だけで、バックエンドは流さない" none "" true false "web/src/a.tsx,web/src/a.test.tsx"
want "スクリプトだけ：スクリプトの試験だけ" none "" false true "scripts/pm-loop.sh,.claude/hooks/guard-pm-actions.sh"
want "CIの定義：手元の試験の結果に関わらないので、スクリプトの試験だけ" none "" false true ".github/workflows/ci.yml"
want "試験が読まない文書だけ：何も流さない" none "" false false "docs/process/workflow.md,README.md"
want "試験が読む文書：読む試験だけ" some "Audit" false false "docs/adr/0012-audit-transaction-and-hash-chain.md"
want "配布の定義：読む試験とスクリプトの試験" some "Audit Auth Authorization" false true "deploy/compose.yaml"
want "受入テストのブランチ：試験は流す（Pending を外すのは verify.sh）" \
  some "Orders" true false "tests/Zero.Api.Tests/Orders/A.cs,web/src/a.test.tsx" test/1-x
want "消したフォルダの試験：ない名前空間は渡さない" some "" false false "tests/Zero.Api.Tests/NoSuchFolder/A.cs"

echo "== 決められないとき（全部を流す）"
all() { want "$1" all "" true true "$2"; }
all "共通の土台（Zero.Kernel）" "$M.Orders/A.cs,src/Zero.Kernel/A.cs"
all "起動の設定（Zero.Api の Program.cs）" "src/Zero.Api/Program.cs"
all "表にないモジュール" "$M.NoSuchModule/A.cs"
all "試験の共通の部品" "tests/Zero.Api.Tests/ZeroApiFactory.cs"
all "試験の見本のデータ" "tests/fixtures/a.json"
all "依存部品の版" "Directory.Packages.props"
all "知らないフォルダ" "newdir/a.txt"
all "変わったファイルが空" ""
"$src/scripts/verify-scope.sh" </dev/null >/dev/null 2>&1; rc=$?
if [[ $rc == 2 ]]; then ok "使い方を誤ったら終了コード2"; else ng "使い方を誤ったら終了コード2（実際 $rc）"; fi

echo "== 選び方の表の漏れ"
for d in "$src"/$M.*/; do
  m="$(basename "$d")"; m="${m#Zero.Modules.}"
  got="$(echo "$M.$m/X.cs" | "$src/scripts/verify-scope.sh" feat/1-x 2>/dev/null)"
  if grep -qx 'backend=some' <<<"$got" && grep -qE '^namespaces=.+' <<<"$got"; then ok "モジュール $m の試験が決まっている"
  else ng "モジュール $m の試験が決まっていない（scripts/verify-scope.sh の module_tests に足す）" "$got"; fi
done
# フォルダ名で選ぶので、試験の名前空間がフォルダと違うと、選んだつもりで流れない
bad=""
for d in "$src"/tests/Zero.Api.Tests/*/; do
  n="$(basename "$d")"; [[ "$n" != bin && "$n" != obj ]] || continue
  bad+="$(grep -rnE --include='*.cs' '^namespace ' "$d" | grep -vE "namespace Zero\.Api\.Tests\.$n[.; ]*" || true)"
done
if [[ -z "$bad" ]]; then ok "試験の名前空間が、置いてあるフォルダの名前と合っている"; else ng "試験の名前空間とフォルダが違う" "$bad"; fi

echo "== verify.sh が、選んだものだけを流す（使い捨てのリポジトリと偽の道具）"
export GIT_CONFIG_NOSYSTEM=1 HOME="$T/home"; mkdir -p "$HOME" "$T/bin"
R="$T/repo"
g() { git -C "$R" -c user.name=t -c user.email=t@example.invalid "$@" >/dev/null 2>&1; }
mkdir -p "$R/web" "$R/$M.Orders" "$R/tests/Zero.Api.Tests/Orders" "$R/src/Zero.Kernel"
(cd "$src" && find scripts .claude/hooks -type f -print | tar cf - -T -) | tar xf - -C "$R"
# 中の試験は、呼ばれたことを書くだけの偽物にする
find "$R/scripts" "$R/.claude/hooks" -name 'test-*' -type f | while IFS= read -r f; do
  printf '#!/usr/bin/env bash\necho "%s" >>"%s/log"\n' "${f#"$R"/}" "$T" >"$f"; chmod +x "$f"
done
for c in dotnet docker npm; do printf '#!/usr/bin/env bash\necho "%s $*" >>"%s/log"\n' "$c" "$T" >"$T/bin/$c"; chmod +x "$T/bin/$c"; done
printf '#!/usr/bin/env bash\necho "scripts/dev-app.sh $*" >>"%s/log"\n' "$T" >"$R/scripts/dev-app.sh"
# flock のない端末（macOS）でも動くよう、枠はいつも取れることにする（枠そのものは scripts/test-heavy-slot.sh が確かめる）
printf '#!/usr/bin/env bash\nexit 0\n' >"$T/bin/flock"; chmod +x "$T/bin/flock"
echo x >"$R/web/a.ts"; echo x >"$R/$M.Orders/A.cs"; echo x >"$R/tests/Zero.Api.Tests/Orders/T.cs"; echo x >"$R/src/Zero.Kernel/K.cs"
git init -q -b main "$R"; g add -A; g commit -m base; g update-ref refs/remotes/origin/main HEAD
# run <ブランチ> <変えるファイル（,区切り。空なら変えない）> [引数]：verify.sh を流し、呼ばれたものを log に残す
run() {
  g checkout -q -f main; g clean -fdq; g checkout -q -B "$1"
  local f; for f in ${2//,/ }; do mkdir -p "$(dirname "$R/$f")"; echo y >>"$R/$f"; done
  : >"$T/log"; rc=0
  (cd "$R" && env -u ZERO_TEST_DB -u ZERO_HEAVY_WAIT_UNTIL PATH="$T/bin:$PATH" scripts/verify.sh ${3:-}) >"$T/out" 2>&1 || rc=$?
}
has() { grep -qxF -- "$1" "$T/log"; }
# check <説明> <条件>
check() { if [[ $rc == 0 ]] && eval "$2"; then ok "$1"; else ng "$1（終了コード $rc）" "$(tail -n 5 "$T/out"; cat "$T/log")"; fi; }
T_ALL="dotnet test --no-build -c Release"
OPS=.claude/hooks/test-guard-pm-actions.sh

run feat/1-x "$M.Orders/A.cs"
check "モジュールの変更：ビルドと、直下＋そのモジュールの試験だけを流し、画面とスクリプトの試験は流さない" \
  'has "dotnet build --no-restore -c Release" && has "$T_ALL --filter-namespace Zero.Api.Tests Zero.Api.Tests.Orders Zero.Api.Tests.Orders.*" && ! has "$OPS" && ! grep -q "^npm" "$T/log"'
check "全件を流していないことを、終わりの文で伝える" 'grep -q "全件は、PRのCIが流す" "$T/out" && ! grep -q "verify: すべて通過" "$T/out"'
run feat/1-x "$M.Orders/A.cs,tests/Zero.Api.Tests/Reception/New.cs"
check "git にまだ足していない新しい試験のファイルも、変更に数える" 'grep -q "Zero.Api.Tests.Reception " "$T/log" && grep -q "Zero.Api.Tests.Orders " "$T/log"'
run feat/1-x web/a.ts
check "画面だけの変更：画面の検査だけを流し、dotnet も DB も動かさない" 'has "npm run check" && ! grep -qE "^(dotnet|docker)" "$T/log" && ! has "$OPS"'
run infra/1-x scripts/pm-loop.sh
check "スクリプトだけの変更：スクリプトの試験を流し、dotnet は動かさない" 'has "$OPS" && has scripts/test-check-image-pins.sh && ! grep -q "^dotnet" "$T/log"'
run test/1-x tests/Zero.Api.Tests/Orders/T.cs
check "受入テストのブランチ：選んだ試験から Pending を外す" \
  'has "$T_ALL --filter-namespace Zero.Api.Tests Zero.Api.Tests.Orders Zero.Api.Tests.Orders.* --filter-not-trait Status=Pending"'
everything='has "$T_ALL" && has "$OPS" && has "npm run check" && grep -q "verify: すべて通過" "$T/out"'
run feat/1-x src/Zero.Kernel/K.cs
check "共通の土台の変更：全部を流す" "$everything"
run feat/1-x ""
check "main との差がない：全部を流す" "$everything"
run feat/1-x "$M.Orders/A.cs" --all
check "--all：選ばずに全部を流す" "$everything"
run feat/1-x "$M.Orders/A.cs" --full
check "--full：選ばずに全部と、コンテナ・通し試験を流す" "$everything"' && grep -q "^docker build" "$T/log" && has "scripts/dev-app.sh e2e"'
g update-ref -d refs/remotes/origin/main
run feat/1-x "$M.Orders/A.cs"
check "main の位置が分からない：全部を流す" "$everything"
g update-ref refs/remotes/origin/main main
printf '#!/usr/bin/env bash\nexit 1\n' >"$R/scripts/verify-scope.sh"; g add -A; g commit -m broken; g branch -f main HEAD; g update-ref refs/remotes/origin/main HEAD
run feat/1-x "$M.Orders/A.cs"
check "選び方が落ちて答えがない：全部を流す" "$everything"

echo
echo "通過 $pass 件、失敗 $fail 件"
(( fail == 0 ))
