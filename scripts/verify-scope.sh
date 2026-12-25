#!/usr/bin/env bash
# scripts/verify.sh（手元の検査）で、変わったファイルから流す検査を選ぶ（#1031。設計は docs/specs/ci-verify-dedup.md）。
# 手元の検査は、書いた担当が早く間違いに気づくためのもの。全件の試験は、PRのCIが取り込みの前に必ず流す（取り込みの検査
# .claude/hooks/check-merge-ready.sh が、最後のコミットでCIが通ったことを求める）。関門のファイル（scripts/protected-paths.regex）。
#
# 決め方
#   - 画面・運用のスクリプトを流すかは、CIと同じ scripts/ci-select-jobs.sh の答えを使う。
#   - バックエンドの試験は、名前空間（tests/Zero.Api.Tests/ の下のフォルダ）の単位で選ぶ。
#       製品のモジュール → そのモジュールの試験（下の module_tests）。DBの形・書き出しに関わるファイルなら、全部の表を見る試験も足す
#       試験のファイル → その試験のフォルダ。tests/fixtures/ と、直下の共通の部品は全件
#       試験が読む文書・設定 → その名前を書いている試験のフォルダ
#     直下の名前空間（Zero.Api.Tests。モジュールの構造など、数十件）は、バックエンドを流すときはいつも足す。
#   - 迷ったら全件に倒す。変わったファイルが空・CIの選び方で種類が分からない・下の表にない製品のファイルは、全件を流す。
#     CIの定義（.github/）だけは、手元の試験の結果に関わらないので、バックエンドを流す理由にしない（CIが全部のジョブを流す）。
#
# 使い方：変わったファイルの一覧（リポジトリの根からのパス。1行1件）を標準入力で渡す
#   scripts/verify-scope.sh <ブランチ名>
# 出力（標準出力）：
#   backend=all | some | none
#   namespaces=<名前空間（Zero.Api.Tests. の下）を空白区切り>    some のときだけ値がある
#   frontend=true | false
#   ops=true | false
#   決めた理由は標準エラーに書く。
# 終了コード：0、2（使い方の誤り）
set -uo pipefail
cd "$(dirname "$0")/.." || exit 2
(( $# == 1 )) || { echo "使い方: $0 <ブランチ名> < 変わったファイルの一覧" >&2; exit 2; }
tests=tests/Zero.Api.Tests

all() {
  echo "手元の検査：全部を流す（$1）" >&2
  printf 'backend=all\nnamespaces=\nfrontend=true\nops=true\n'
  exit 0
}

# モジュール → 試験の名前空間。モジュールを足したら、ここにも足す（scripts/test-verify-scope.sh が漏れを落とす）
module_tests() {
  case "$1" in
    Orders|Documents|BillingLink|Reception|Records|Patients|CareSupport|FhirApi) echo "$1" ;;
    Access) echo "Access Auth Authorization" ;;   # 利用者・ログイン・権限
    Audit) echo "Audit Authorization" ;;          # 監査の操作の一覧は、権限の表の試験も読む
    Tenancy|Platform) echo "TenantIsolation" ;;
    *) return 1 ;;
  esac
}
# 全部の表・列を見る試験（権限の一覧、書き出しと取り込み、相互運用の列の分類）
schema_tests="TenantIsolation TenantExport FhirApi"

# product_tests <src/ の下のパス>：その製品のファイルに関係する名前空間。分からなければ 1（全件）
product_tests() {
  local p="$1" m
  case "$p" in
    src/Modules/Zero.Modules.*/*)
      m="${p#src/Modules/Zero.Modules.}"
      module_tests "${m%%/*}" || return 1 ;;
    src/Zero.ReceiptSystem.*/*) echo BillingLink ;;
    src/Zero.LabResultFiles/*) echo Orders ;;
    src/Zero.ImageFiles/*) echo Reception ;;
    src/CareSupport/*|src/Zero.Contracts.FhirRead/*) echo "CareSupport FhirApi" ;;
    src/Zero.SyntheticData/*) echo "SyntheticData DevApp" ;;
    src/Zero.Api/DevelopmentSeed.cs) echo DevApp ;;
    src/Zero.Api/TenantPortabilityCommands.cs) echo TenantExport ;;
    *) return 1 ;;   # Zero.Kernel、起動・接続の守りなど、どこにでも効くもの
  esac
  case "$p" in
    */Migrations/*|*DbContext*|*Portability*|*Export*|*Import*) echo "$schema_tests" ;;
  esac
}

# readers_of <パス>：その名前（ファイル名）を文字列に書いている試験のフォルダ。直下の試験だけなら空（直下はいつも流す）。
# コメントで文書を挙げているだけの試験は数えない
readers_of() {
  local name="${1##*/}"
  name="${name//./\\.}"
  grep -rlE --include='*.cs' --exclude-dir=bin --exclude-dir=obj -e "^[^/]*(/[^/]+)*\"([^\"]*/)?$name\"" "$tests" 2>/dev/null \
    | sed -nE "s#^$tests/([^/]+)/.*#\\1#p" | sort -u | tr '\n' ' '
}

changed="$(cat)"
[[ -n "${changed//[[:space:]]/}" ]] || all "変わったファイルが空"
jobs_out="$(printf '%s\n' "$changed" | scripts/ci-select-jobs.sh pull_request "$1" --files 2>/dev/null)" || all "CIの選び方を読めない"
job() { sed -nE "s/^$1=(true|false)\$/\\1/p" <<<"$jobs_out"; }
# 受入テストのブランチ（acceptance=true）では、CIの答えはバックエンドなどを外している。手元では流すので、種類だけを見直す
[[ "$(job acceptance)" != true ]] \
  || jobs_out="$(printf '%s\n' "$changed" | scripts/ci-select-jobs.sh pull_request "x/$1" --files 2>/dev/null)"
frontend="$(job frontend)"; ops="$(job ops)"
[[ -n "$frontend" && -n "$ops" ]] || all "CIの選び方を読めない"

picked=""        # 名前空間（重複あり）
need=false       # バックエンドを流すか
front_need=false # CIの定義（全部のジョブが true になる）を除いて、画面を流すか
add() { local n; need=true; for n in $1; do picked+="$n"$'\n'; done; }
while IFS= read -r f; do
  [[ -n "$f" ]] || continue
  case "$f" in web/*) front_need=true ;; esac
  case "$f" in
    .github/*) ;;
    src/*) t="$(product_tests "$f")" || all "関係する試験を決められない製品のファイル：$f"; add "$t" ;;
    "$tests"/*/*) t="${f#"$tests"/}"; add "${t%%/*}" ;;
    tests/*) all "試験の共通の部品：$f" ;;
    deploy/*) add "Audit Auth Authorization $(readers_of "$f")" ;;   # フォルダごと読む試験がある（AuditStorageTests・DeploymentConfigTests・ClientRequirementsTests）
    docs/operations/*|docs/guides/*|docs/manual/*) add "Audit $(readers_of "$f")" ;;   # 同じく AuditStorageTests
    web/package.json|web/index.html|web/public/*) add Authorization ;;   # ClientRequirementsTests が、配るファイルを見る
    docs/adr/*|docs/specs/*|scripts/*|.claude/skills/dev-app/*)
      t="$(readers_of "$f")"; [[ -z "$t" ]] || add "$t" ;;
    docs/*|.claude/*|web/*|design/*|experiments/*|.dockerignore|*.md) ;;
    *)
      # リポジトリ直下のビルドの設定（Directory.*、global.json、Zero.slnx など）と、知らないファイル
      all "全体に関わるファイルか、種類の分からないファイル：$f" ;;
  esac
done <<<"$changed"
# 種類の分からないファイルがあると、CIの選び方は全部 true を返す。design/ の見本のように手元の検査に関わらないものは、
# 上の表で決める（画面は web/ が変わったときだけ、運用のスクリプトは今までどおりCIの答え）
[[ "$front_need" == true ]] || frontend=false

if [[ "$need" == false ]]; then
  echo "手元の検査：バックエンドに関係する変更がない（全件はPRのCIが必要に応じて流す）" >&2
  printf 'backend=none\nnamespaces=\n'
else
  # 消したフォルダ・試験のないフォルダを指すと、絞り込みに当たる試験がなく誤って落ちるので、今あるものだけにする
  ns=""
  while IFS= read -r n; do
    [[ -z "$n" ]] || [[ ! -d "$tests/$n" ]] || ns+="${ns:+ }$n"
  done < <(printf '%s' "$picked" | sort -u)
  echo "手元の検査：バックエンドは関係する試験だけ（${ns:-直下だけ}）。全件はPRのCIが流す" >&2
  printf 'backend=some\nnamespaces=%s\n' "$ns"
fi
printf 'frontend=%s\nops=%s\n' "$frontend" "$ops"
