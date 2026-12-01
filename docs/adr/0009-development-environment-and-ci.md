# ADR-0009 開発環境と自動検査の基本構成

- 状態：採用
- 日付：2026-12-01
- 決定者：AI（区分1・2）

## 背景（論点）

Notion 10 は、依存関係とサポート期限の管理、SBOM（部品表）、脆弱性通知、回帰試験、コンテナの再構築を、試作の最初から実装・検証することを求めている。エージェントが自律的に開発するため、関門は機械的に強制する必要がある。

## 決定

- .NET SDK の版は `global.json` で固定する（同じ機能帯の新しい修正版は許す）。
- NuGet の部品の版は `Directory.Packages.props` で一元管理し、ロックファイル（`packages.lock.json`）で固定する。CIは `--locked-mode` で復元する。復元時に、推移的な依存も含めて中程度以上の既知の脆弱性を検出し、ビルドを失敗させる。
- nullable参照型、警告をエラーとして扱う設定、.NET の推奨の解析規則（`AnalysisMode=Recommended`）を全プロジェクトに適用する（`Directory.Build.props`）。
- テストは xUnit v3 と Microsoft Testing Platform で動かす。結合テストは、テストごとに使い捨てのDBを作り、`WebApplicationFactory` でアプリ全体を起動する。DBの接続先は環境変数 `ZERO_TEST_DB` で受け取り、特定のコンテナ管理の部品（Testcontainers など）に依存しない。どの環境（手元、CI、クラウド）でもDBさえあれば動くようにするため。
- 画面は、Vite の標準テンプレートのリンター（oxlint）、TypeScript の型検査、Vitest による単体テストを使う。npm の部品は完全な版で固定する（`.npmrc` の `save-exact`）。
- CIは GitHub Actions。ジョブは、バックエンド、画面、コンテナと部品表（Syft、CycloneDX形式）、秘密情報の混入検査（gitleaks）、関門の変更検知（`scripts/gate-guard.sh`。CIでは `scripts/gate-guard-from-base.sh` を通して、比較元（main）の版のスクリプトと関門のファイルの一覧で動かす。#46）。外部アクションはコミットのハッシュで、コンテナはダイジェストで固定する。
- 依存部品の更新は Dependabot が週1回提案し、保守サイクルで処理する。.NET 系の部品はメジャー版の更新を提案させない（10 LTS 系にとどめる）。PostgreSQL のイメージも 17 系にとどめる。
- コンテナイメージは、Dockerfile と `deploy/compose.yaml` を Dependabot の監視対象にする。Dependabot はワークフローの services 欄のイメージを見ないので、ワークフローで使うイメージは `deploy/compose.yaml` と同じ参照（タグとダイジェスト）にそろえ、`scripts/check-image-pins.sh` が CI と `scripts/verify.sh` で確かめる（#17）。
- 手元とCIで同じ検査を `scripts/verify.sh` で通せるようにする。

## 根拠

Notion 10「脆弱性管理とソフトウェア供給網」、04「nullable参照型・コンパイル時型検査・回帰テストをCIで強制」。

## 影響

- 部品を追加するたびにロックファイルが変わる。ロックファイルの変更はPRで確認する。
- 新しい脆弱性が公表されると、関係のない作業のビルドも失敗しうる。その場合は保守サイクルを優先して直す。

## 見直す条件

CIの実行時間や無料枠が問題になったとき。依存部品の脆弱性検出で誤検出が続いたとき。
