#!/usr/bin/env bash
# 完了前の確認をまとめて行う。CIと同じ検査を手元で通す。開発担当は作業の終わりに必ずこれを通す。
# 使い方: scripts/verify.sh [--full]
#   --full  コンテナイメージのビルドと、ブラウザの通し試験（scripts/dev-app.sh up・e2e）も行う
# テスト用DB: 環境変数 ZERO_TEST_DB があればそれを使い、なければ deploy/compose.yaml の開発用DBを起動して使う。
set -euo pipefail
cd "$(dirname "$0")/.."

if ! command -v dotnet >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  export PATH="$HOME/.dotnet:$PATH"
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

step() { printf '\n== %s ==\n' "$1"; }

step "コンテナイメージの固定（ワークフローと compose.yaml の一致。検査そのものの試験も含む）"
scripts/test-check-image-pins.sh

if [[ -z "${ZERO_TEST_DB:-}" ]]; then
  step "テスト用DBの起動"
  docker compose -f deploy/compose.yaml up -d --wait db
fi

step "バックエンド: 復元（ロックファイル固定・脆弱性検査）"
dotnet restore --locked-mode
step "バックエンド: ビルド（警告はエラー）"
dotnet build --no-restore -c Release
step "バックエンド: テスト"
dotnet test --no-build -c Release

step "関門の変更検知の試験"
scripts/test-gate-guard.sh

step "CIで流すジョブの選び方の試験（種類ごとの例と、使い捨てのリポジトリの試しの取り込み）"
scripts/test-ci-select-jobs.sh

step "作業コピーごとのアプリの起動の試験（偽の docker と、重ね合わせた compose の構成）"
scripts/test-dev-app.sh

step "チケットごとの総量の記録の試験（偽の gh と偽の担当の記録）"
scripts/test-ticket-metrics.sh

step "取り込み前の検査とフックの試験"
.claude/hooks/test-guard-pm-actions.sh

step "トークンを外へ送らせない設定とフックの試験"
.claude/hooks/test-guard-credentials.sh

step "画面: lint・型検査・テスト・ビルド"
(cd web && npm ci --no-audit --no-fund && npm run check)

if [[ "${1:-}" == "--full" ]]; then
  step "コンテナイメージのビルド"
  docker build -f deploy/Dockerfile -t zero:verify .
  # CI の e2e と同じ。作業コピーのアプリを起動（または作り直し）し、起動したままにする（止めるのは scripts/dev-app.sh stop・destroy）。
  step "ブラウザの通し試験（作業コピーのアプリを架空データで起動して、ブラウザのコンテナから開く）"
  scripts/dev-app.sh up
  scripts/dev-app.sh e2e
fi

printf '\nverify: すべて通過\n'
