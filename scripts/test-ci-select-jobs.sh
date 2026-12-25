#!/usr/bin/env bash
# scripts/ci-select-jobs.sh の試験（#620）。CIのPRで流すジョブを、変更の種類ごとの例で確かめる。
#   - 製品だけ・画面だけ・スクリプトだけ・文書と混ざったもの・ビルドの設定・CIの定義
#   - 受入テストのブランチ（test/）：試験と文書だけなら重いジョブを外す。実装やスクリプトを含めば、ふつうの規則どおり
#   - 判定できないとき（どの種類にも当てはまらないファイル、空の差分、pull_request 以外、取り込みのコミットでない HEAD、
#     PRの先端と合わない HEAD）は、すべて流す
#   - --git：使い捨てのリポジトリで試しの取り込みのコミットを作り、比較元の先端との差分から決める
#   - バックエンドの試験（tests/ の C#）がリポジトリの根から読むパスを拾い、そのパスを変えたPRでバックエンドが流れること
#     （表の漏れを機械で見つける。#626 のレビュー）
#
# 使い方（bash・git・perl が要る。GitHub には問い合わせない。所要は数秒）：scripts/test-ci-select-jobs.sh
#   CI（.github/workflows/ci.yml の ops-scripts と、tests/ を変えたPRで流れる backend）と verify.sh で動く。
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
sel="$src/scripts/ci-select-jobs.sh"
for c in git perl; do command -v "$c" >/dev/null 2>&1 || { echo "$c がありません。" >&2; exit 1; }; done

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
export GIT_CONFIG_NOSYSTEM=1 HOME="$T/home"
mkdir -p "$HOME"

pass=0; fail=0
ALL="backend frontend e2e container_job ops"

# want <説明> <流すジョブ（空白区切り。空なら1つも流さない）> <acceptance> <出力>
want() {
  local desc="$1" jobs="$2" acc="$3" out="$4" j expected="" got
  for j in $ALL; do
    if [[ " $jobs " == *" $j "* ]]; then expected+="$j=true"$'\n'; else expected+="$j=false"$'\n'; fi
  done
  expected+="acceptance=$acc"
  got="$(grep -E '^(backend|frontend|e2e|container_job|ops|acceptance)=' <<<"$out")"
  if [[ "$got" == "$expected" ]]; then pass=$((pass + 1)); echo "  通過：$desc"
  else fail=$((fail + 1)); echo "  失敗：$desc"; echo "    期待："; sed 's/^/      /' <<<"$expected"; echo "    実際："; sed 's/^/      /' <<<"$out"; fi
}
# files <ブランチ> <ファイル（,区切り）> [イベント]：--files で決めた結果
files() { tr ',' '\n' <<<"$2" | "$sel" "${3:-pull_request}" "$1" --files 2>/dev/null; }

echo "== 種類ごとの例（--files）"
want "製品だけ（src/）：バックエンド・通し試験・コンテナを流し、画面と運用のスクリプトは流さない" \
  "backend e2e container_job" false "$(files feat/1-x src/Modules/Zero.Modules.Patients/PatientService.cs,src/Zero.Api/Program.cs)"
want "画面だけ（web/src/）：画面・通し試験・コンテナを流し、バックエンドと運用のスクリプトは流さない" \
  "frontend e2e container_job" false "$(files feat/1-x web/src/patients/PatientScreen.tsx)"
want "画面の依存部品の固定（web/package-lock.json）：画面・通し試験・コンテナに加え、運用のスクリプト（ブラウザのイメージとの版の照合）も流す。バックエンドの試験は読まない" \
  "frontend e2e container_job ops" false "$(files fix/1-x web/package-lock.json)"
want "スクリプトだけ（scripts/）：運用のスクリプトだけを流す" \
  "ops" false "$(files infra/1-x scripts/pm-loop.sh,scripts/host/stall-watch.sh)"
want "フック・スキル（.claude/）：運用のスクリプトだけを流す" \
  "ops" false "$(files infra/1-x .claude/hooks/guard-pm-actions.sh,.claude/skills/pm-cycle/SKILL.md)"
want "試験だけ（tests/。test/ 以外のブランチ）：バックエンドを流す" \
  "backend" false "$(files fix/1-x tests/Zero.Api.Tests/Audit/AuditStorageTests.cs)"
want "文書と混ざったもの（スクリプトと docs/process/）：運用のスクリプトだけを流す" \
  "ops" false "$(files infra/1-x scripts/pm-cycle.sh,docs/process/workflow.md,CLAUDE.md)"
want "文書と混ざったもの（製品と docs/specs/・README）：製品の分を流す" \
  "backend e2e container_job" false "$(files feat/1-x src/Zero.Api/Program.cs,docs/specs/x.md,README.md)"
want "バックエンドの試験が読む文書（docs/adr/ など）とスクリプト：バックエンドも流す" \
  "backend ops" false "$(files infra/1-x docs/adr/0012-audit-transaction-and-hash-chain.md,scripts/pm-loop.sh)"
want "画面とスクリプトが混ざったもの：両方の分を足し合わせる" \
  "frontend e2e container_job ops" false "$(files feat/1-x web/src/a.ts,scripts/agents.sh)"
want "通し試験の起動の道具（scripts/dev-app.sh。バックエンドの DevelopmentSeedTests も読む）：バックエンド・通し試験・運用のスクリプトを流す" \
  "backend e2e ops" false "$(files infra/1-x scripts/dev-app.sh)"
want "起動の道具のスキル（.claude/skills/dev-app/。DevelopmentSeedTests が読む）：バックエンドと運用のスクリプトを流す" \
  "backend ops" false "$(files infra/1-x .claude/skills/dev-app/SKILL.md)"
want "関門のファイルの一覧（scripts/protected-paths.regex。DatabasePrivilegeRulesTests が読む）：バックエンドと運用のスクリプトを流す" \
  "backend ops" false "$(files infra/1-x scripts/protected-paths.regex)"
want "画面の部品の一覧（web/package.json。ClientRequirementsTests も読む）：すべて流す" \
  "$ALL" false "$(files fix/1-x web/package.json)"
want "画面の入口と公開のファイル（web/index.html・web/public/。ClientRequirementsTests が読む）：バックエンドも流す" \
  "backend frontend e2e container_job" false "$(files feat/1-x web/index.html,web/public/manifest.webmanifest)"
want "web/ の下のインストーラの形のファイル（大文字の拡張子でも。ClientRequirementsTests が探す）：バックエンドも流す" \
  "backend frontend e2e container_job" false "$(files feat/1-x web/public/Setup.EXE)"
want "web/e2e/ の下でもインストーラの形なら、試験のファイルとして扱わない（test/ でも重いジョブを流す）" \
  "backend frontend e2e container_job" false "$(files test/1-x web/e2e/x.dmg)"
want "バックエンドの試験が呼ぶスクリプト（scripts/fetch-fhir-packages.sh）：バックエンドと運用のスクリプトを流す" \
  "backend ops" false "$(files infra/1-x scripts/fetch-fhir-packages.sh)"
want "バックエンドの試験を組に分けて流すスクリプト（scripts/ci-backend-tests.sh。#947）：バックエンドと運用のスクリプト（つなぎ目の試験）を流す" \
  "backend ops" false "$(files infra/1-x scripts/ci-backend-tests.sh)"
want "そのつなぎ目の試験だけ（scripts/test-ci-backend-tests.sh）：運用のスクリプトだけを流す" \
  "ops" false "$(files infra/1-x scripts/test-ci-backend-tests.sh)"
want "通し試験を組に分けて流すスクリプト（scripts/ci-e2e-tests.sh。#1179）：通し試験と運用のスクリプト（つなぎ目の試験）を流す" \
  "e2e ops" false "$(files infra/1-x scripts/ci-e2e-tests.sh)"
want "撮影集の publish で動くコード（web/e2e/album/build.ts）：画面に加えて、運用のスクリプト（関門の一覧との突き合わせ）も流す" \
  "frontend e2e container_job ops" false "$(files infra/1-x web/e2e/album/build.ts)"
want "撮影集の publish で動くコード（web/e2e/support/albumPages.ts）：同じ" \
  "frontend e2e container_job ops" false "$(files infra/1-x web/e2e/support/albumPages.ts)"
want "ビルドの設定（Directory.Packages.props・global.json・Zero.slnx・.editorconfig）：バックエンド・通し試験・コンテナを流す" \
  "backend e2e container_job" false "$(files deps/1-x Directory.Packages.props,global.json,Zero.slnx,.editorconfig)"
want "配布の定義（deploy/）：画面以外のすべてを流す" \
  "backend e2e container_job ops" false "$(files infra/1-x deploy/compose.yaml)"
want "コンテナに入れるものの一覧（.dockerignore）：通し試験とコンテナを流す" \
  "e2e container_job" false "$(files infra/1-x .dockerignore)"
want "CIの定義（.github/）：すべて流す" \
  "$ALL" false "$(files infra/1-x .github/workflows/ci.yml)"
want "実験（experiments/。CIのどのジョブも読まない）とスクリプト：運用のスクリプトだけを流す" \
  "ops" false "$(files infra/1-x experiments/e1-fhir-roundtrip/Program.cs,scripts/pm-loop.sh)"

echo "== 受入テストのブランチ（test/）"
want "test/ で試験だけ（tests/）：実装がないと落ちるジョブを流さず、acceptance=true" \
  "" true "$(files test/532-lab-orders tests/Zero.Api.Tests/Orders/LabOrderAcceptanceTests.cs,tests/Zero.Api.Tests/Orders/LabOrderFixtures.cs)"
want "test/ で試験（tests/・画面の試験・通し試験）と文書だけ：流さず、acceptance=true" \
  "" true "$(files test/556-care-screen tests/Zero.Api.Tests/A.cs,web/src/care/CareScreen.test.tsx,web/e2e/care.e2e.ts,docs/specs/care.md)"
want "test/ で実装（src/）を含む（受入テストの上に実装を足したPR）：ふつうの規則どおりに流す" \
  "backend e2e container_job" false "$(files test/430-medical-data tests/Zero.Api.Tests/A.cs,src/Modules/Zero.Modules.Orders/Order.cs)"
want "test/ で画面の実装（試験でない web/src/）を含む：ふつうの規則どおりに流す" \
  "frontend e2e container_job" false "$(files test/88-banner web/src/patients/PatientScreen.test.tsx,web/src/shell/PatientBanner.tsx)"
want "test/ で画面の試験の準備（web/src/test-setup.ts。試験のファイルの形でない）を含む：ふつうの規則どおりに流す" \
  "frontend e2e container_job" false "$(files test/1-x web/src/a.test.ts,web/src/test-setup.ts)"
want "test/ でスクリプトを含む：ふつうの規則どおりに流す（試験の分のバックエンドも流す）" \
  "backend ops" false "$(files test/1-x tests/Zero.Api.Tests/A.cs,scripts/pm-loop.sh)"
want "testing/ のように test/ で始まらないブランチは、受入テストの規則を当てない" \
  "backend" false "$(files testing/1-x tests/Zero.Api.Tests/A.cs)"

echo "== 判定できないとき（すべて流す）"
want "どの種類にも当てはまらないファイル（リポジトリ直下の .gitignore）があれば、すべて流す" \
  "$ALL" false "$(files feat/1-x src/A.cs,.gitignore)"
want "知らないフォルダのファイルがあれば、すべて流す" \
  "$ALL" false "$(files infra/1-x scripts/a.sh,newdir/a.txt)"
want "test/ のブランチでも、当てはまらないファイルがあれば、すべて流す（acceptance=false）" \
  "$ALL" false "$(files test/1-x tests/A.cs,.gitattributes)"
want "変わったファイルが空なら、すべて流す" \
  "$ALL" false "$(printf '' | "$sel" pull_request feat/1-x --files 2>/dev/null)"
want "pull_request 以外（main へのプッシュ）なら、すべて流す" \
  "$ALL" false "$(files main docs/process/x.md push)"
want "pull_request 以外なら、test/ の名前でも受入テストの規則を当てない" \
  "$ALL" false "$(files test/1-x tests/A.cs push)"
"$sel" pull_request feat/1-x >/dev/null 2>&1; rc=$?
if [[ "$rc" == 2 ]]; then pass=$((pass + 1)); echo "  通過：使い方を誤ったら、終了コード2で止まる（何も答えない）"
else fail=$((fail + 1)); echo "  失敗：使い方を誤ったら、終了コード2で止まる（実際 $rc）"; fi

echo "== 差分から決める（--git。使い捨てのリポジトリの試しの取り込みのコミット）"
G() { git -C "$T/repo" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false "$@"; }
put() { mkdir -p "$T/repo/$(dirname "$1")"; printf '%s\n' "${2:-x}" >"$T/repo/$1"; }
mkdir -p "$T/repo"
G init -q -b main
put src/A.cs; put scripts/a.sh; put docs/a.md; put web/src/b.ts
G add -A; G commit -q -m base
# pr_merge <ブランチ> <コミットの準備をする関数>：main から切ったブランチでコミットし、main にも別のコミットを足してから、
# GitHub の試しの取り込みと同じく「1つ目の親が main の先端、2つ目の親がPRの先端」の取り込みのコミットを HEAD にする
pr_merge() {
  G checkout -q -B main "$(G rev-list --max-parents=0 HEAD)"
  G checkout -q -b "$1"
  "$2"
  G add -A; G commit -q -m pr
  pr_head="$(G rev-parse HEAD)"
  G checkout -q main
  put docs/main-moved.md "main の側の変更"; put scripts/main-only.sh "main の側の変更"
  G add -A; G commit -q -m main-moved
  G checkout -q --detach main
  G merge -q --no-ff --no-edit "$pr_head" >/dev/null
}
git_sel() { (cd "$T/repo" && "$sel" pull_request "$1" --git "$2" 2>/dev/null); }

change_product() { put src/A.cs changed; put docs/b.md new; }
pr_merge feat/1-x change_product
want "製品と文書を変えたPR：比較元の先端との差分で決め、main の側で変わったスクリプトは数えない" \
  "backend e2e container_job" false "$(git_sel feat/1-x "$pr_head")"
want "HEAD の2つ目の親がPRの先端と違えば、すべて流す" \
  "$ALL" false "$(git_sel feat/1-x "$(G rev-parse main)")"
want "PRの先端のハッシュの形がおかしければ、すべて流す" \
  "$ALL" false "$(git_sel feat/1-x "not-a-sha")"
G checkout -q "$pr_head"
want "HEAD が取り込みのコミットでない（PRの先端そのものを取り出した）なら、すべて流す" \
  "$ALL" false "$(git_sel feat/1-x "$pr_head")"

move_out_of_src() { G mv src/A.cs docs/moved-from-src.md; }
pr_merge feat/2-x move_out_of_src
want "src/ から文書へ名前を変えたファイルは、元の名前（src/）でも数える" \
  "backend e2e container_job" false "$(git_sel feat/2-x "$pr_head")"

add_tests() { put tests/Zero.Api.Tests/NewAcceptanceTests.cs; }
pr_merge test/3-x add_tests
want "受入テストのブランチで試験だけを足したPR：実装がないと落ちるジョブを流さない" \
  "" true "$(git_sel test/3-x "$pr_head")"

odd_name() { put "web/src/改行
を含む.ts"; }
pr_merge feat/4-x odd_name
want "引用符で囲まれる名前（改行を含む）は、どの種類にも当てはまらず、すべて流す" \
  "$ALL" false "$(git_sel feat/4-x "$pr_head")"

(cd "$T" && "$sel" pull_request feat/1-x --git "$pr_head" >"$T/out" 2>/dev/null)
want "git の作業コピーの外で動かしたら、すべて流す" "$ALL" false "$(cat "$T/out")"

echo "== バックエンドの試験が読むファイルとの突き合わせ（tests/ の C# から拾ったパス）"
# 拾い方：Path.Combine・Path.Join のうち、2つ目以降の引数が文字列だけのものを / でつなぐ。名前が …Directories・…Folders の
# 文字列の配列の要素も拾う。そのうち、リポジトリの最上位にある名前で始まるものを、リポジトリの根から読むパスとみなす。
# 拾えない書き方（変数に組み立てたパス、文字列の足し算、../ をたどる読み方）で外のファイルを読む試験を足したら、ここの拾い方を
# 足すか、選び方の表に手で足す（docs/process/gate-details.md）。
# 例外（そのパスを変えてもバックエンドが流れなくてよいもの）とその理由：
#   CLAUDE.md … リポジトリの根を探す目印。あるかどうかだけを見る
#   web       … ClientRequirementsTests の ShippedFolders。web/ の下の端末向けのインストーラの形のファイルだけを探すので、
#               拡張子の規則で拾う（上の「インストーラの形のファイル」の例で確かめる）
extract_reads() {
  find "$src/tests" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -print0 \
    | xargs -0 perl -0777 -ne '
        while (/Path\.(?:Combine|Join)\(\s*[^,()]+(?:\(\))?\s*((?:,\s*"[^"]*"\s*)+)\)/g) {
          my @p = ($1 =~ /"([^"]*)"/g); print "$ARGV\t", join("/", @p), "\n";
        }
        while (/(?:Directories|Folders)\s*=\s*\[([^\]]*)\]/g) { print "$ARGV\t$_\n" for ($1 =~ /"([^"]*)"/g); }'
}
top="$(ls -A "$src")"
reads="$(extract_reads | while IFS=$'\t' read -r file path; do
  grep -qxF -- "${path%%/*}" <<<"$top" && printf '%s\t%s\n' "$path" "${file#"$src"/}"
done | sort -u)"
# 拾い方が壊れて何も拾えなくなると、試験が素通りする。知っている読み方が拾えていることを先に確かめる
for known in scripts/protected-paths.regex docs/specs/audit-integrity-chain.md web/package.json scripts/dev-app.sh; do
  if grep -q "^$known	" <<<"$reads"; then pass=$((pass + 1)); echo "  通過：拾い方が、試験の読む $known を拾える"
  else fail=$((fail + 1)); echo "  失敗：拾い方が、試験の読む $known を拾えない（拾い方が壊れたか、試験が変わった）"; fi
done
while IFS=$'\t' read -r path file; do
  [[ -n "$path" ]] || continue
  case "$path" in CLAUDE.md|web) echo "  例外：$path（$file）"; continue ;; esac
  # フォルダ（あるもの、ないが拡張子のない名前）なら、その下のファイルを1つ例にとる
  probe="$path"
  if [[ -d "$src/$path" ]] || { [[ ! -f "$src/$path" ]] && [[ "${path##*/}" != *.* ]]; }; then probe="$path/x"; fi
  out="$(printf '%s\n' "$probe" | "$sel" pull_request feat/1-x --files 2>/dev/null)"
  if grep -qx 'backend=true' <<<"$out"; then pass=$((pass + 1)); echo "  通過：$probe を変えたら、読む試験（$file）のためにバックエンドが流れる"
  else fail=$((fail + 1)); echo "  失敗：$probe を変えても、読む試験（$file）があるのにバックエンドが流れない（scripts/ci-select-jobs.sh の表に足す）"; fi
  # 手元の検査（scripts/verify-scope.sh。#1031）でも、その文書・設定を読む試験のフォルダが選ばれること。src/ を広く読む構造の試験は、
  # 手元では選ばず、CIの全件に任せる。直下の試験は、バックエンドを流すときはいつも流れる
  dir="${file#tests/Zero.Api.Tests/}"
  [[ "$path" != src && "$path" != src/* && "$dir" == */* ]] || continue
  out="$(printf '%s\n' "$probe" | "$src/scripts/verify-scope.sh" feat/1-x 2>/dev/null)"
  if grep -qx 'backend=all' <<<"$out" || grep -qE "^namespaces=(.* )?${dir%%/*}( .*)?\$" <<<"$out"; then
    pass=$((pass + 1)); echo "  通過：$probe を変えたら、手元の検査でも読む試験（${dir%%/*}）が選ばれる"
  else fail=$((fail + 1)); echo "  失敗：$probe を変えても、手元の検査で読む試験（${dir%%/*}）が選ばれない（scripts/verify-scope.sh の表に足す）"; fi
done <<<"$reads"

echo
echo "通過 $pass 件、失敗 $fail 件"
(( fail == 0 ))
