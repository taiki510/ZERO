# 設計メモ：DBの利用者の分け方（実行用・移行用・管理用・破棄用）

- 関連：Issue #79（T-02）、ADR-0012（決定と理由の正本）、ADR-0002、ADR-0009
- 状態：設計（実装前）

決定の理由と採らなかった案は ADR-0012 に書いた。このメモは、実装担当とテスト担当が使う細部（手順、試験、チケットの分割案）を書く。

## 1. 目的と関連する要求

アプリの実行に使う DB 利用者から、テーブルの所有者の権限と、行単位のセキュリティ（RLS）を素通りする属性を外す。これにより次をDBの権限で守れるようにする。

| 要求 | この設計で用意するもの |
| --- | --- |
| NFR-017 の1 | 監査ログの表に `zero_app` が INSERT・SELECT しか持たないことと、その試験の形 |
| NFR-023 の1 | 確定版の表に `zero_app` が UPDATE・DELETE を持たない（または所有者のトリガーで拒む）ことの試験の形。表の形は T-04 |
| NFR-034 の2 | 保存期間のある表に `zero_app` が DELETE・TRUNCATE を持たないことの試験の形 |
| NFR-063 の2 | 破棄用の役割 `zero_purge` と、`zero_app` が破棄の関数を実行できないことの試験の形 |
| NFR-015 の2（T-01・T-10 の前提） | 実行用の利用者が所有者でも `BYPASSRLS` でもないこと |

## 2. モジュールと責任

| 置き場所 | 責任 |
| --- | --- |
| `src/Zero.Api`（ホスト） | 起動引数で手順を選ぶ（通常の起動、`--migrate`、`--bootstrap-db`）。手順ごとに使う接続文字列を選ぶ。初期化の処理（`DatabaseBootstrapper`、internal）。通常の起動時の利用者の確かめ（`DatabaseRoleGuard`、internal） |
| 各モジュール | 自分の表・関数を作る移行ファイルの中で、`zero_app`（破棄の関数は `zero_purge`）に権限を与える。`MigrateAsync` は移行用の接続で動く |
| 基盤モジュール（Platform） | 関数の実行権限の既定の取り消し（`ALTER DEFAULT PRIVILEGES FOR ROLE zero_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC`）と、`platform` スキーマ・`platform.instance` の権限を、新しい移行で与える。Platform は最初に移行されるモジュール（`DatabaseMigrator`） |
| `tests/Zero.Api.Tests` | 権限の期待の一覧（`DatabasePrivilegeManifest`）と、役割・所有・権限・拒否・起動時の確かめの試験。`TestDatabase` が初期化を動かす |
| `deploy/compose.yaml`（基盤担当） | `app` を、初期化・移行・実行の3つのサービスに分け、それぞれに要る接続文字列だけを渡す |

モジュールは、ロールの名前を定数（`zero_app`、`zero_purge`）として移行ファイルに書く。名前は環境によって変えない（変えるのはログインする利用者の資格情報だけ）。

## 3. データモデル（ロール・権限）

### 3.1 ロール

ADR-0012 の表のとおり。属性はすべて明示して作る（`CREATE ROLE … NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOREPLICATION`）。`zero_owner`・`zero_app_login`・`zero_purge_login` は LOGIN、`zero_app`・`zero_purge` は NOLOGIN。

所属は次の2つだけ。ほかの所属があれば初期化で取り除き、試験で落とす。

- `zero_app_login` は `zero_app` の一員
- `zero_purge_login` は `zero_purge` の一員（本番前に作る）

### 3.2 初期化（`--bootstrap-db`）の手順

管理用の接続（`ConnectionStrings:ZeroAdmin`）で、対象のDBに接続して行う。1つのトランザクションにまとめられるものはまとめる。何度実行しても同じ結果になる。

1. ロールがなければ作り、あれば `ALTER ROLE` で属性を表のとおりに直す。同じサーバーで初期化が同時に走ると `CREATE ROLE` が重複の誤り（SQLSTATE 42710）になりうるので、その場合は「既にある」として続ける。
2. 所属をそろえる（3.1）。
3. DB単位の権限：`REVOKE ALL ON DATABASE <db> FROM PUBLIC`、`GRANT CONNECT ON DATABASE <db> TO zero_owner, zero_app`、`GRANT CREATE ON DATABASE <db> TO zero_owner`。`zero_app` には CREATE も TEMPORARY も与えない。
4. `public` スキーマ：`REVOKE CREATE ON SCHEMA public FROM PUBLIC`（PostgreSQL 15 以降は既定で無いが、明示する）。
5. パスワード：環境変数 `ZERO_DB_OWNER_PASSWORD`・`ZERO_DB_APP_PASSWORD`（または `_FILE` の付いた名前で指すファイル）があるときだけ設定する。起動引数では受け取らない（プロセスの一覧に出るため。`docs/process/lessons.md`）。平文がサーバーの記録に残らないよう、SCRAM-SHA-256 の検証子を .NET の標準機能（PBKDF2・HMAC）で作って `PASSWORD 'SCRAM-SHA-256$…'` で送る。作れないことが分かったら、パスワードの設定はこの手順から外し、運用の手順書に回す（その場合もアプリはパスワードを記録に出さない）。
6. 実行した内容をロールの名前だけで記録に出す（パスワードは出さない）。

DBそのものの作成は初期化に含めない（環境ごとに作り方が違うため。テストは `TestDatabase` が作る）。拡張機能（`CREATE EXTENSION`）が要るようになったら、管理用の権限が要るので初期化に足す。

### 3.3 移行（`--migrate`）

- 移行用の接続（`ConnectionStrings:ZeroMigration`）で動く。最初に `SELECT current_user` が `zero_owner` であることを確かめ、違えば移行せずに終了コード1で止める。
- ホストは、移行用の接続文字列で各モジュールの DbContext を作って `MigrateAsync` を呼ぶ。開発とテストの起動時の移行（`Database:MigrateOnStartup`）も同じく移行用の接続を使い、実行用の接続では移行しない。
- 権限を与える移行の書き方（例）：

```csharp
migrationBuilder.Sql("GRANT USAGE ON SCHEMA platform TO zero_app;");
migrationBuilder.Sql("GRANT SELECT ON platform.instance TO zero_app;");
```

- `migrationBuilder.Sql` で書いた権限は EF のモデルに出ない。エンティティ側に「`zero_app` の権限は移行で与えている」と一文残す（`docs/process/lessons.md` の PR #14 の気づき）。
- 連番の列が要るときは、`identity` 列を使う。`zero_app` に順序（シーケンス）の権限が要るかは実装で確かめ、要るなら USAGE だけを与える（UPDATE は `setval` で番号を戻せるので与えない）。

### 3.4 表ごとの権限の目安

ADR-0012 の表のとおり。表を足す設計メモには、各表の「性格」（監査ログ／確定版／保存期間あり／その他）と `zero_app` に与える権限を書く。

確定版の守り方（NFR-023 の1）は T-04 で次のどちらかに決める。

- (a) 確定版だけを入れる表を分け、`zero_app` には INSERT・SELECT だけを与える。表の権限だけで守れる。
- (b) 下書きと確定版を同じ表に置き、`zero_owner` が持つトリガーで、確定した行の UPDATE・DELETE を拒む。実行用の利用者はトリガーを外せない（所有者でなく、`session_replication_role` も変えられない）。

この設計の立場では (a) を勧める（権限の一覧の試験だけで守りを確かめられるため）。

### 3.5 破棄（本番前）

- 各モジュールの移行で、`zero_owner` が持つ `SECURITY DEFINER` の関数を作る。関数には `SET search_path = pg_catalog, <モジュールのスキーマ>` を付ける（呼び出し側が検索の順を変えて別の関数を差し込むのを防ぐ）。
- `REVOKE EXECUTE ON FUNCTION … FROM PUBLIC` を明示し、`GRANT EXECUTE … TO zero_purge` だけを与える。
- 関数は医療機関の範囲と対象を引数で受け取り、保存期間が過ぎていることと、関連するデータの整合（NFR-034 の3）を中で確かめてから消す。破棄したことを記録する（記録の置き場所は T-03・T-14 の監査ログの方式に従う）。
- 破棄の手順は、アプリの別の起動引数として作り、`zero_purge_login` の資格情報で動かす。アプリの実行用のコンテナには渡さない。

## 4. API

HTTP の API は増えない。起動引数が増える。

| 起動引数 | 使う接続文字列 | 終了 |
| --- | --- | --- |
| なし（通常の起動） | `Zero` | 動き続ける。起動時の確かめ（5節）に当たれば止まる |
| `--migrate` | `ZeroMigration` | 移行して終了 |
| `--bootstrap-db` | `ZeroAdmin` | 初期化して終了 |

## 5. 失敗したときの扱い

| 場面 | 扱い |
| --- | --- |
| 通常の起動で、接続した利用者がスーパーユーザー・`BYPASSRLS`・CREATEROLE・CREATEDB のどれかを持つ、`zero_owner` の一員である、またはそのDBで何かを所有している | 起動を止める（終了コード1）。理由をロールの名前と属性だけで記録に出す |
| `Development`・`Testing` 以外の環境の通常の起動で、`ZeroMigration` か `ZeroAdmin` が設定されている | 起動を止める。実行用のコンテナに要らない資格情報が渡っている設定の誤りのため |
| `--migrate` で、接続した利用者が `zero_owner` でない | 移行せずに止める |
| `--migrate` で、`zero_app` が存在しない（初期化していない） | 権限を与える移行が失敗する。初期化を先に動かすよう記録に出して止める |
| `--bootstrap-db` で権限が足りない（管理用でない接続） | 止める。途中までの変更は、トランザクションにまとめた範囲で取り消される |
| 実行中に、権限のない操作をした（実装の誤り） | PostgreSQL が拒む（SQLSTATE 42501）。アプリは 500 として扱い、患者情報を含めずに記録する。テストで見つかるべきもので、利用者向けの扱いは作らない |

## 6. テストの方針

リスクAなので、受入テストは実装の前にテスト担当が書く。試験名に要求IDを付ける（`[Trait("Req", "NFR-017")]` など）。

### 6.1 テストの準備

- `TestDatabase.CreateAsync` が、使い捨てのDBを作った後に `--bootstrap-db` と同じ処理を動かす。パスワードは開発用と同じ値（`zero_owner_dev`、`zero_app_dev`）を使う。ロールはサーバー全体で共有されるので、別の値にすると手元の開発用のアプリの接続が切れるため。
- `ZeroApiFactory` は、`ConnectionStrings:ZeroMigration` に所有者、`ConnectionStrings:Zero` に実行用の接続文字列を渡す。これで、すべての結合テストが実行用の利用者の権限で動き、権限の書き忘れはふつうのテストでも落ちる。
- DBの制約そのものを確かめる今の試験（`InstanceSingleRowTests` など）は、所有者の接続で行う。

### 6.2 試験の一覧（受入テストの案）

| 試験 | 確かめること | 要求 |
| --- | --- | --- |
| 実行用の利用者の属性 | `pg_roles` で `zero_app_login` と `zero_app` が `rolsuper`・`rolbypassrls`・`rolcreaterole`・`rolcreatedb`・`rolreplication` のどれも持たない | NFR-015 の2 |
| 所属 | `zero_app_login` が `zero_owner` の一員でない（`pg_has_role(…, 'MEMBER')`）。所属が 3.1 の2つだけ | NFR-015 の2 |
| 所有 | モジュールのスキーマ（`pg_namespace` のうち `pg_`・`information_schema`・`public` 以外）と、その中のすべての表・順序・関数の所有者が `zero_owner`。`zero_app_login`・`zero_app` が何も所有しない | NFR-015 の2 |
| 権限の一覧との完全一致 | モジュールのスキーマのすべての表について、`has_table_privilege('zero_app', …)` で SELECT・INSERT・UPDATE・DELETE・TRUNCATE・REFERENCES・TRIGGER を調べ、`DatabasePrivilegeManifest` と完全に一致する。一覧にない表、表にない一覧の行があれば落ちる。関数の EXECUTE も同じ | NFR-017 の1、NFR-023 の1、NFR-034 の2 |
| 性格ごとの禁止 | 一覧で「監査ログ」「確定版」の表に UPDATE・DELETE・TRUNCATE が、「保存期間あり」の表に DELETE・TRUNCATE が、どの表にも TRUNCATE・REFERENCES・TRIGGER がない。一覧の期待値そのものを緩める変更も、この試験で止まる | NFR-017 の1、NFR-023 の1、NFR-034 の2 |
| 実際の拒否 | 実行用の接続で、`platform.instance` の UPDATE・DELETE、表の作成（`CREATE TABLE platform.x`）、一時表の作成、`ALTER TABLE … DISABLE TRIGGER`、`SET ROLE zero_owner`、`SET session_replication_role = replica`、`GRANT` が、SQLSTATE 42501 などで拒まれる。監査ログの表ができたら、その UPDATE・DELETE・TRUNCATE を足す | NFR-017 の1 ほか |
| 破棄の関数 | `zero_app` が `SECURITY DEFINER` の関数を1つも実行できない（一覧に載せたものを除く） | NFR-063 の2 |
| 起動時の確かめ | `ConnectionStrings:Zero` に所有者・管理用の接続文字列を渡して起動すると止まる。`Production` 環境で `ZeroMigration` を設定して起動すると止まる | ― |
| 移行の確かめ | `--migrate` を管理用（スーパーユーザー）の接続で動かすと、移行せずに止まる | ― |
| 初期化の再実行 | `--bootstrap-db` を2回動かしても失敗せず、属性・所属・DB単位の権限が同じ | ― |

`DatabasePrivilegeManifest` はテストのコードに置き、モジュールの移行と別に書く。移行の権限を変えるPRは、この一覧も変えることになり、レビューで権限の変更として見える。

## 7. 未決事項

- パスワードの SCRAM 検証子をクライアント側で作れるか（3.2 の5）。実装で確かめる。
- `identity` 列の挿入に順序の権限が要るか（3.3）。実装で確かめる。
- `DatabasePrivilegeManifest` を関門のファイル（`scripts/protected-paths.regex`）に入れるか。入れると、権限の期待値の変更すべてに `gate-change-approved` が要る。表を足すたびに要るので負担が大きい。いまは入れず、リスクAの3者レビューで見る。PMの判断に委ねる。
- 所有者に `FORCE ROW LEVEL SECURITY` を効かせるか（T-01 で決める）。
- 本番の秘密情報の置き場所（クラウドの秘密情報の管理サービスなど）は、配布の形を決めるとき（本番前）に決める。ここでは「イメージに入れず、実行時に手順ごとに渡す」までを決めた。

## 8. チケットの分割案

### T-02a DBの利用者の分離（バックエンドとテスト）

- 目的：ADR-0012 の役割・初期化・移行・起動時の確かめを実装し、すべての結合テストを実行用の利用者で動かす。
- 受入条件：
  1. `--bootstrap-db` が 3.1・3.2 のとおりロール・所属・DB単位の権限を作り、2回動かしても同じ結果になる。
  2. `--migrate` と起動時の移行が `ConnectionStrings:ZeroMigration` で動き、`zero_owner` でなければ止まる。
  3. Platform の新しい移行で、関数の実行権限の既定の取り消しと、`platform` スキーマの USAGE・`platform.instance` の SELECT を `zero_app` に与える。
  4. 通常の起動が 5節の確かめを行い、当たれば止まる。
  5. `TestDatabase`・`ZeroApiFactory` が 6.1 のとおりに動き、今の試験がすべて実行用の利用者で通る。
  6. 6.2 の試験（破棄の関数の試験は、関数がまだないので「1つもない」ことを確かめる形で）がある。
  7. `appsettings.Development.json` に3つの接続文字列（開発用の値）がある。
- 依存：このPR（ADR-0012）。受入テストはテスト担当が先に書く。
- リスク：A
- 影響するモジュール：`src/Zero.Api`、`Zero.Modules.Platform`、`tests/Zero.Api.Tests`
- 担当：開発担当（関門のファイルに触らない）

### T-02b 開発用の構成の分離（基盤担当）

- 目的：`deploy/compose.yaml` の `app` を、初期化・移行・実行の3つのサービスに分け、実行のサービスには `ConnectionStrings__Zero` だけを渡す。
- 受入条件：
  1. `docker compose --profile app up` で、初期化 → 移行 → 実行の順に動き、実行のサービスの環境変数に移行用・管理用の接続文字列がない。
  2. 実行のサービスが、初期化・移行の成功（`service_completed_successfully`）を待つ。
  3. `scripts/verify.sh --full` が通る。
- 依存：T-02a
- リスク：A（関門のファイルの変更。コードレビューとセキュリティの承認と `gate-change-approved`）
- 影響：`deploy/compose.yaml`

T-10（医療機関による分離）と T-14（監査ログ）は T-02a の取り込みを待つ。T-02b は T-10・T-14 を止めない。
