#!/usr/bin/env bash
# CI（.github/workflows/ci.yml）のPRで、変更に合わせて流すジョブを決める（#620）。ci.yml の最初のジョブ（changes）が使う。
# 取り込みの検査（.claude/hooks/check-merge-ready.sh）も、受入テストのブランチの規則で重い検査を外したPRを見分けるのに使う。
# 関門のファイル（scripts/protected-paths.regex）。規則を書き換えると、関門の変更として検知される。
#
# 決め方
#   - 変わったファイルごとに種類を決め、種類ごとに流すジョブを足し合わせる（下の kind_of と jobs_of）。
#   - main へのプッシュでは、scripts/ci-main-jobs.sh（#1031）が、最後に通った main からの差をこの規則に当てる。
#   - 迷ったら流す側に倒す。pull_request 以外のイベント、差分を取れない・空、どの種類にも当てはまらない
#     ファイルがあるときは、すべて流す。
#   - 受入テストのブランチ（test/ で始まる）で、変わったファイルが試験と文書だけのときは、実装がないと落ちるジョブ
#     （バックエンド・画面・通し試験・コンテナ）を外し、acceptance=true を出す。実装のファイル（src/ など）を含めば、
#     ふつうの規則どおりに流す（受入テストのブランチに実装を足して取り込むPRもあるため）。acceptance=true のPRは、
#     試験を一度も流していないので、取り込みの検査が止める（試験の直しなどを test/ のブランチで出したPRも含む）。
#
# 使い方
#   scripts/ci-select-jobs.sh <イベント名> <PRのブランチ名> --git <PRの先端のハッシュ>
#       作業コピーの HEAD を、pull_request で actions/checkout が取り出す試しの取り込みのコミット（1つ目の親が比較元の先端、
#       2つ目の親がPRの先端）とみなし、1つ目の親との差分（取り込むと比較元に入る変更）から決める。HEAD の親が2つでない、
#       2つ目の親がPRの先端でない（取り込みのコミットでないものを取り出した）ときは「判定できない」としてすべて流す。
#   scripts/ci-select-jobs.sh <イベント名> <PRのブランチ名> --files
#       標準入力の、変わったファイルの一覧（1行1件）から決める。
# 出力（標準出力。$GITHUB_OUTPUT にそのまま足せる形）
#   backend= frontend= e2e= container_job= ops=   それぞれのジョブを流すか（true か false）
#     コンテナのジョブだけ名前に _job を付ける。ワークフローの outputs の鍵を container: と書くと、イメージの固定の検査
#     （scripts/check-image-pins.sh）が、コンテナのイメージの指定（ジョブの container:）と読んで落とすため
#   acceptance=                               受入テストのブランチの規則で、実装がないと落ちるジョブを外したか
#   決めた理由とファイルごとの種類は標準エラーに書く。
# 終了コード：0（判定できないときも、すべて流す答えを出して 0）、2（使い方の誤り）
set -uo pipefail

usage() { echo "使い方: $0 <イベント名> <PRのブランチ名> (--git <PRの先端のハッシュ> | --files)" >&2; exit 2; }
(( $# >= 3 )) || usage
event="$1"; branch="$2"; mode="$3"
case "$mode" in
  --git) (( $# == 4 )) || usage; head_sha="$4" ;;
  --files) (( $# == 3 )) || usage ;;
  *) usage ;;
esac

backend=false; frontend=false; e2e=false; container_job=false; ops=false; acceptance=false

emit() {
  printf 'backend=%s\nfrontend=%s\ne2e=%s\ncontainer_job=%s\nops=%s\nacceptance=%s\n' \
    "$backend" "$frontend" "$e2e" "$container_job" "$ops" "$acceptance"
  exit 0
}
run_all() {
  echo "すべて流す：$1" >&2
  backend=true; frontend=true; e2e=true; container_job=true; ops=true; acceptance=false
  emit
}

# kind_of <パス>：ファイルの種類。上から順に、最初に当てはまったもの
# バックエンドの試験（tests/）が src/・tests/ の外から読むファイルは、バックエンドも流す種類にする。どの試験が読むかを各行に書く。
# 試験が読むパスと、この表の答えの突き合わせは scripts/test-ci-select-jobs.sh が機械で確かめる（拾える書き方に限る）
kind_of() {
  local lower
  lower="$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')"
  # web/ の下の端末向けのインストーラの形のファイル（ClientRequirementsTests.cs の InstallerExtensions。大文字・小文字を問わない）
  case "$lower" in
    web/*.msi|web/*.msix|web/*.exe|web/*.dmg|web/*.pkg|web/*.appimage|web/*.deb|web/*.rpm|web/*.apk) echo web-read-by-tests; return ;;
  esac
  case "$1" in
    .github/*) echo workflow ;;                    # CIの定義そのもの。どのジョブの振る舞いも変えうる
    deploy/*) echo deploy ;;                       # Dockerfile・compose（イメージの固定、通し試験の起動、開発用DB）。DeploymentConfigTests・AuditStorageTests・ClientRequirementsTests も読む
    src/*) echo product ;;
    tests/*) echo test-backend ;;
    web/package.json) echo web-package ;;          # ClientRequirementsTests が読む。scripts/test-dev-app.sh も @playwright/test の版を読む
    web/package-lock.json) echo web-lock ;;        # scripts/test-dev-app.sh が @playwright/test の版を読む
    web/index.html|web/public/*) echo web-read-by-tests ;;   # ClientRequirementsTests が読む（index.html、public/manifest.*）
    # 撮影集の publish（書き込みの権限を持つジョブ）で動くコード。関門の一覧との突き合わせ（scripts/test-album-merge.sh）も流す
    web/e2e/album/build.ts|web/e2e/support/albumPages.ts) echo album-publish-code ;;
    web/e2e/*|web/src/*.test.ts|web/src/*.test.tsx) echo test-web ;;
    web/*) echo web ;;
    scripts/dev-app.sh) echo dev-app ;;            # 通し試験はこのスクリプトでアプリを起動して流す。DevelopmentSeedTests も読み、動かす
    scripts/fetch-fhir-packages.sh) echo fhir-fetch ;;   # バックエンドの試験（FhirPackages.cs）が呼ぶ
    scripts/ci-backend-tests.sh) echo backend-runner ;;  # バックエンドのジョブの「テスト」の手順が呼ぶ（#947）。つなぎ目の試験は運用のスクリプトのジョブで流れる
    scripts/ci-e2e-tests.sh) echo e2e-runner ;;          # 通し試験のジョブの手順が呼ぶ（#1179）。つなぎ目の試験は運用のスクリプトのジョブで流れる
    scripts/protected-paths.regex) echo gate-list ;;     # DatabasePrivilegeRulesTests が読む
    .claude/skills/dev-app/*) echo dev-app-skill ;;      # DevelopmentSeedTests が SKILL.md を読む
    scripts/*|.claude/*) echo ops ;;
    # バックエンドの試験が読む文書（AuditStorageTests.cs・UnauthenticatedConnectionBudgetTests.cs）
    docs/adr/*|docs/specs/*|docs/operations/*|docs/guides/*|docs/manual/*) echo doc-read-by-tests ;;
    docs/*) echo doc ;;
    experiments/*) echo experiment ;;              # Zero.slnx にも Dockerfile にも入っておらず、CIのどのジョブも読まない
    */*) echo unknown ;;
    # ここから下はリポジトリ直下のファイル
    Directory.Build.props|Directory.Build.targets|Directory.Build.rsp|Directory.Packages.props|global.json|*.slnx|*.sln|\
    dotnet-tools.json|nuget.config|NuGet.config|.editorconfig|.globalconfig) echo build-config ;;
    .dockerignore) echo dockerignore ;;
    *.md) echo doc ;;
    *) echo unknown ;;
  esac
}

# jobs_of <種類>：その種類のファイルが変わったときに流すジョブ（空白区切り）。unknown はすべて
jobs_of() {
  case "$1" in
    workflow) echo "backend frontend e2e container_job ops" ;;
    deploy) echo "backend e2e container_job ops" ;;
    product|build-config) echo "backend e2e container_job" ;;
    test-backend|doc-read-by-tests) echo "backend" ;;
    web-package) echo "backend frontend e2e container_job ops" ;;
    web-lock) echo "frontend e2e container_job ops" ;;
    web-read-by-tests) echo "backend frontend e2e container_job" ;;
    test-web|web) echo "frontend e2e container_job" ;;
    dev-app) echo "backend e2e ops" ;;
    fhir-fetch|backend-runner|gate-list|dev-app-skill) echo "backend ops" ;;
    e2e-runner) echo "e2e ops" ;;
    album-publish-code) echo "frontend e2e container_job ops" ;;
    ops) echo "ops" ;;
    dockerignore) echo "e2e container_job" ;;
    doc|experiment) echo "" ;;
    *) echo "backend frontend e2e container_job ops" ;;
  esac
}

# 試験と文書の種類（受入テストのブランチで、これだけなら実装がないと落ちるジョブを外す）
test_or_doc() { case "$1" in test-backend|test-web|doc|doc-read-by-tests) return 0 ;; *) return 1 ;; esac; }

[[ "$event" == pull_request ]] || run_all "イベントが pull_request でない（$event。main へのプッシュで流すものは scripts/ci-main-jobs.sh が決める）"

if [[ "$mode" == --git ]]; then
  [[ "$head_sha" =~ ^[0-9a-f]{40}$ ]] || run_all "PRの先端のハッシュを読めない（$head_sha）"
  parents="$(git rev-list --parents -n1 HEAD 2>/dev/null)" || run_all "作業コピーの HEAD を読めない"
  read -r -a p <<<"$parents"
  (( ${#p[@]} == 3 )) || run_all "HEAD が試しの取り込みのコミットでない（親が $(( ${#p[@]} - 1 )) つ。差分の起点を決められない）"
  [[ "${p[2]}" == "$head_sha" ]] || run_all "HEAD の2つ目の親（${p[2]:0:7}）がPRの先端（${head_sha:0:7}）と違う"
  # --no-renames：名前を変えたファイルは、元の名前と新しい名前の両方を数える（src/ から外へ動かしたものも src/ の変更に数える）。
  # 引用符で囲まれる名前（改行・タブ・" などを含む）は、どの種類にも当てはまらず、すべて流す側に倒れる
  files="$(git -c core.quotePath=false diff --no-renames --no-relative --name-only "${p[1]}" "${p[0]}" 2>/dev/null)" \
    || run_all "比較元の先端（${p[1]:0:7}）との差分を取れない"
  echo "差分：比較元の先端 ${p[1]:0:7} と、試しの取り込み ${p[0]:0:7}（PRの先端 ${head_sha:0:7}）" >&2
else
  files="$(cat)"
fi

[[ -n "${files//[[:space:]]/}" ]] || run_all "変わったファイルが空（差分を取り違えているおそれがある）"

only_test_or_doc=true
unknown=""
while IFS= read -r f; do
  [[ -n "$f" ]] || continue
  k="$(kind_of "$f")"
  echo "  $k	$f" >&2
  [[ "$k" == unknown ]] && unknown+="${unknown:+ }$f"
  test_or_doc "$k" || only_test_or_doc=false
  for j in $(jobs_of "$k"); do
    case "$j" in
      backend) backend=true ;; frontend) frontend=true ;; e2e) e2e=true ;; container_job) container_job=true ;; ops) ops=true ;;
    esac
  done
done <<<"$files"

[[ -z "$unknown" ]] || run_all "どの種類にも当てはまらないファイルがある（$unknown）"

if [[ "$branch" == test/* && "$only_test_or_doc" == true ]]; then
  echo "受入テストのブランチ（$branch）で、変わったのは試験と文書だけ：実装がないと落ちるジョブ（バックエンド・画面・通し試験・コンテナ）を流さない。取り込みの検査はこのPRを止める" >&2
  backend=false; frontend=false; e2e=false; container_job=false; acceptance=true
fi
emit
