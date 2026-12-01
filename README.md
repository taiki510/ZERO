# ZERO（仮称）

一般内科・糖尿病内科を重点とする医科無床診療所に向けた、OSSの電子カルテと診療支援基盤の試作です。個人の研究開発プロジェクトで、架空のデータだけを扱います。実際の診療には使えません。

開発は、PMを頂点とするAIエージェント（Claude Code）の組織が進めています。進め方は [docs/process/workflow.md](docs/process/workflow.md)、現在の状況は [docs/status/STATUS.md](docs/status/STATUS.md) にあります。

## 動かし方

必要なもの：.NET 10 SDK、Node.js 26、Docker

```bash
docker compose -f deploy/compose.yaml up -d --wait db   # 開発用DB（PostgreSQL 17）
dotnet run --project src/Zero.Api                        # バックエンド（http://localhost:5080）
cd web && npm ci && npm run dev                          # 画面（http://localhost:5173）
```

コンテナで全体を動かす場合：

```bash
docker compose -f deploy/compose.yaml --profile app up -d --build   # http://localhost:8080
```

CIと同じ検査を手元で通す場合：

```bash
scripts/verify.sh
```

## 構成

| 場所 | 中身 |
| --- | --- |
| `src/Zero.Api` | ASP.NET Core のアプリ本体（モジュールを組み込み、画面を配信する） |
| `src/Modules/` | 業務ごとのモジュール |
| `tests/` | 自動テスト |
| `web/` | 画面（React + TypeScript） |
| `deploy/` | コンテナの定義 |
| `docs/` | 構想の要点、開発の進め方、設計判断、要求、調査、状況 |
| `.claude/` | AIエージェントの役割定義、手順書、フック |

ライセンスは未定です。
