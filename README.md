# ZERO（仮称）

一般内科・糖尿病内科を重点とする医科無床診療所に向けた、OSSの電子カルテと診療支援基盤の試作です。個人の研究開発プロジェクトで、架空のデータだけを扱います。実際の診療には使えません。

開発は、PMを頂点とするAIエージェント（Claude Code）の組織が進めています。進め方は [docs/process/workflow.md](docs/process/workflow.md)、現在の状況は [docs/status/STATUS.md](docs/status/STATUS.md) にあります。

## 動かし方

必要なもの：.NET 10 SDK、Node.js 26、Docker

```bash
docker compose -f deploy/compose.yaml up -d --wait db   # 開発用DB（PostgreSQL 17）
ZERO_DB_OWNER_PASSWORD=zero_owner_dev ZERO_DB_APP_PASSWORD=zero_app_dev \
  dotnet run --project src/Zero.Api -- --bootstrap-db    # 初回だけ：DBの利用者（移行用・実行用）を作る（ADR-0013）
dotnet run --project src/Zero.Api -- --create-tenant kakuu-01 架空第一医療機関   # 架空の医療機関を作る（任意）
dotnet run --project src/Zero.Api -- --create-initial-admin kakuu-01 test-admin-01 "試験 管理者"   # 最初の管理者（パスワードを標準入力で聞かれる）
dotnet run --project src/Zero.Api                        # バックエンド（http://localhost:5080）
cd web && npm ci && npm run dev                          # 画面（http://localhost:5173）
```

`--create-initial-admin` は、管理者の認証アプリに登録する2つ目の要素の鍵（`otpauth://…`）を一度だけ表示します。この出力は秘密です。端末の記録に残さず、コンテナで動かすときは `docker compose run --rm …` のように `--rm` を付けてください（付けないと、止まったコンテナの記録に鍵が残ります。`docs/specs/authentication.md` 7.6節）。

アプリは実行用の利用者（`zero_app_login`）で動き、起動時の移行は所有者（`zero_owner`）で行います。DBの利用者を分ける前（#82 より前）に作った開発用DBは、スキーマの所有者が違うので移行が止まります。そのときは `docker compose -f deploy/compose.yaml down -v` でボリュームを作り直してから、上の手順をやり直してください（中身は架空のデータだけです）。

コンテナで全体を動かす場合：

```bash
docker compose -f deploy/compose.yaml --profile app up -d --build --wait   # http://localhost:8080
```

コンテナは、初期化（`app-bootstrap`。`--bootstrap-db`）→ 移行（`app-migrate`。`--migrate`）→ 実行（`app`）の順に動きます。3つとも、手元の compose 専用の環境名 `LocalCompose` で動かす前提です（開発用DBの資格情報を許し、ほかの起動時の確かめは本番と同じに効きます。`docs/specs/authentication.md` 10節）。`deploy/compose.yaml` の3つのサービスに `ASPNETCORE_ENVIRONMENT: LocalCompose` がないと、開発用DBの資格情報の確かめ（NFR-060 の2）で止まります。初期化と移行は終わると止まり、実行の `app` は両方が成功したときだけ起動します。`app` には実行用の利用者（`zero_app_login`）の接続文字列だけを渡し、移行用・管理用の接続文字列は渡しません（ADR-0013）。

途中で止まったときは、次で原因を見ます。

```bash
docker compose -f deploy/compose.yaml --profile app ps -a          # どのサービスが失敗したか（終了コード）
docker compose -f deploy/compose.yaml logs app-bootstrap app-migrate
```

### 開発用DBのボリュームの作り直し

DBの利用者を分ける前（#82・#106 より前）に作った開発用DBのボリューム（`zero-db`）では、スキーマの所有者が管理用の `zero` のままなので、移行（`--migrate`、`app-migrate`、`dotnet run` の起動時の移行）が「スキーマ … の所有者が zero です」と出して止まります。そのときは、ボリュームを消して作り直します。中身は架空のデータだけで、移行で作り直せます。

```bash
docker compose -f deploy/compose.yaml --profile app down -v        # コンテナとボリューム（zero-db）を消す
docker compose -f deploy/compose.yaml --profile app up -d --build --wait   # 初期化 → 移行 → 実行をやり直す
```

コンテナを使わずに `dotnet run` で動かしている場合は、`down -v` の後に、上の「動かし方」の手順（DBの起動、`--bootstrap-db`）からやり直します。同じボリュームを、手元で動かすテストの接続先（`ZERO_TEST_DB` を付けないときの `scripts/verify.sh`）とエージェントの作業でも使っています。ほかの作業が使っている間に消さないでください。

CIと同じ検査を手元で通す場合（`--all` を付けないと、変更に関係する検査だけを流します）：

```bash
scripts/verify.sh --all
```

## 構成

| 場所 | 中身 |
| --- | --- |
| `src/Zero.Api` | ASP.NET Core のアプリ本体（モジュールを組み込み、画面を配信する） |
| `src/Zero.Kernel` | モジュール共通の基盤（識別子、医療機関の分離、作業の単位、書き出し・取り込みなど） |
| `src/Modules/` | 業務ごとのモジュール |
| `src/CareSupport/` | 診療支援（`Zero.CareSupport.Core`：事実と抽出の決まり、`Zero.CareSupport.Fhir`：FHIR の臨床情報の読み取り） |
| `src/Zero.ReceiptSystem.Mock` | 模擬のレセコン（試験・開発用） |
| `tests/` | 自動テスト |
| `web/` | 画面（React + TypeScript） |
| `deploy/` | コンテナの定義 |
| `docs/` | 構想の要点、開発の進め方、設計判断、要求、調査、状況 |
| `.claude/` | AIエージェントの役割定義、手順書、フック |

ライセンスは未定です。
