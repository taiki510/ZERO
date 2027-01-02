# 設計メモ：DBの利用者の分け方（実行用・移行用・管理用・破棄用）

- 関連：Issue #79（T-02）、ADR-0013（決定と理由の正本）、ADR-0002、ADR-0009
- 状態：一部実装済み（#82・PR #104 と #105。済んだもの・残りは8節）

決まり（役割と属性、初期化で行うこと、表ごとの権限、外部キー、移行ファイル、破棄、起動時の確かめ、資格情報の渡し方、試験の形の原則）と、その理由・採らなかった案の正本は ADR-0013 にある。このメモは決まりを書き写さず、ADR の節の名前で指す。このメモに書くのは、実装担当とテスト担当が使う細部（手順の順番、EF Core での書き方、失敗時の扱い、試験の一覧、チケットの分割案）だけ。PostgreSQL の仕様の出典は ADR-0013 の「前提にした PostgreSQL の仕様」（P1〜P18）にまとめ、このメモではその番号で指す。

## 1. 目的と関連する要求

アプリの実行に使う DB 利用者から、テーブルの所有者の権限と、行単位のセキュリティ（RLS）を素通りする属性を外す。これにより次をDBの権限で守れるようにする。

| 要求 | この設計で用意するもの |
| --- | --- |
| NFR-017 の1 | 監査ログの表に `zero_app` が INSERT・SELECT しか持たない（列単位の権限も含む）ことと、その試験の形 |
| NFR-023 の1 | 確定版の表に `zero_app` が UPDATE・DELETE を持たない（または所有者のトリガーで拒む）こと、外部キーの連鎖で確定版が変わらないこと、移行で確定版を書き換えないことの試験と決まり。表の形は T-04 |
| NFR-034 の2 | 保存期間のある表に `zero_app` が DELETE・TRUNCATE を持たず、外部キーの連鎖でも消えないことの試験の形 |
| NFR-063 の2 | 破棄用の役割 `zero_purge` と、`zero_app` が破棄の関数を実行できないことの試験の形 |
| NFR-015 の2（T-01・T-10 の前提） | 実行用の利用者が、表の所有者でもDBの所有者でもなく、`BYPASSRLS` を持たず、既定の役割（`pg_write_all_data`、暗黙の `pg_database_owner` など）の一員でもないこと |

## 2. モジュールと責任

| 置き場所 | 責任 |
| --- | --- |
| `src/Zero.Api`（ホスト） | 起動引数で手順を選ぶ（通常の起動、`--migrate`、`--bootstrap-db`）。手順ごとに使う接続文字列を選ぶ。初期化の処理（`DatabaseBootstrapper`、internal）。通常の起動時の利用者の確かめ（`DatabaseRoleGuard`、internal） |
| 各モジュール | 自分の表・関数を作る移行ファイルの中で、`zero_app`（破棄の関数は `zero_purge`）に権限を与える。外部キーの削除・更新の動作を明示する。`MigrateAsync` は移行用の接続で動く |
| 基盤モジュール（Platform） | 関数の実行権限の既定の取り消し（`ALTER DEFAULT PRIVILEGES FOR ROLE zero_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC`）と、`platform` スキーマ・`platform.instance` の権限を、新しい移行で与える。Platform は最初に移行されるモジュール（`DatabaseMigrator`） |
| `tests/Zero.Api.Tests` | 権限の期待の一覧（`DatabasePrivilegeManifest`）、性格ごとの規則（`DatabasePrivilegeRules`。関門のファイル）、役割・所有・権限・外部キー・拒否・起動時の確かめの試験。`TestDatabase` が初期化を動かす |
| `deploy/compose.yaml`（基盤担当） | `app` を、初期化・移行・実行の3つのサービスに分け、それぞれに要る接続文字列だけを渡す |

モジュールは、ロールの名前を定数（`zero_app`、`zero_purge`）として移行ファイルに書く。名前は環境によって変えない（変えるのはログインする利用者の資格情報だけ）。

## 3. データモデル（ロール・権限）

### 3.1 ロール

役割・属性・所属とその選択肢は ADR-0013「役割」のとおり。作るときは属性をすべて明示する（`CREATE ROLE … NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOREPLICATION INHERIT` と、`LOGIN` か `NOLOGIN`）。所属は `GRANT zero_app TO zero_app_login WITH ADMIN FALSE, INHERIT TRUE, SET FALSE` の形で作る。もう1つ、`GRANT zero_app TO zero_owner WITH ADMIN FALSE, INHERIT FALSE, SET TRUE` を作る（ADR-0069、#1634）。医療機関の取り込みで、所有者の接続が、データを書く間だけ弱い役割 `zero_app` に切り替えるためだけに使う。INHERIT FALSE なので、切り替えない限り `zero_owner` の権限は増えない。逆向き（`zero_app`・`zero_app_login` から `zero_owner`）の所属はない。

### 3.2 初期化（`--bootstrap-db`）の手順

管理用の接続（`ConnectionStrings:ZeroAdmin`）で、対象のDBに接続して行う。何をそろえるかは ADR-0013「初期化」が正本で、ここでは順番と実装の注意だけを書く。1つのトランザクションにまとめられるものはまとめる。

1. DBの所有者を確かめる。ADR の「初期化」の1つめに当たれば、何も変えずに止める（5節）。
2. ロールを作るか、`ALTER ROLE` で属性を直す。同じサーバーで初期化が同時に走ると `CREATE ROLE` が重複の誤り（SQLSTATE 42710）に、`ALTER ROLE`・`GRANT` が「tuple concurrently updated」（XX000）になりうる。42710 は「既にある」として続ける。同時実行そのものは 6.1 の仕組みで避ける。
3. 所属をそろえ、余分な所属を取り除く。
4. DB単位の権限と `public` スキーマの権限をそろえる。
5. パスワード：環境変数 `ZERO_DB_OWNER_PASSWORD`・`ZERO_DB_APP_PASSWORD`（または `_FILE` の付いた名前で指すファイル）があるときだけ設定し、LOGIN にする。バックアップを取る役割 `zero_backup` は `ZERO_DB_BACKUP_PASSWORD`（#1643。属性と所属は ADR-0013 の役割の表、使い方は `db-backup-restore.md` 3.2）。起動引数では受け取らない（プロセスの一覧に出るため。`docs/process/lessons.md`）。平文がサーバーの記録に残らないよう、SCRAM-SHA-256 の検証子を .NET の標準機能（PBKDF2・HMAC）で作って `PASSWORD 'SCRAM-SHA-256$…'` で送る。作れないことが分かったら、パスワードの設定はこの手順から外し、運用の手順書に回す（その場合もアプリはパスワードを記録に出さない）。
6. 実行した内容をロールの名前だけで記録に出す（パスワードは出さない）。

DBそのものの作成は初期化に含めない（環境ごとに作り方が違うため。テストは `TestDatabase` が作る）。拡張機能（`CREATE EXTENSION`）が要るようになったら、管理用の権限が要るので初期化に足す。

### 3.3 移行（`--migrate`）

- 移行用の接続（`ConnectionStrings:ZeroMigration`）で動く。ADR-0013「その他」「影響」の決まり（`zero_owner` でなければ止まる、既にあるスキーマの所有者が `zero_owner` でなければ止まる）を、最初に `SELECT current_user` と、モジュールのスキーマ・移行の履歴表の所有者を調べて確かめる。止まるときは終了コード1にし、後者では開発用DBのボリュームを作り直すよう記録に出す。
- ホストは、移行用の接続文字列で各モジュールの DbContext を作って `MigrateAsync` を呼ぶ。開発とテストの起動時の移行（`Database:MigrateOnStartup`）も同じく移行用の接続を使い、実行用の接続では移行しない。
- 権限を与える移行の書き方（例）：

```csharp
migrationBuilder.Sql("GRANT USAGE ON SCHEMA platform TO zero_app;");
migrationBuilder.Sql("GRANT SELECT ON platform.instance TO zero_app;");
```

- 移行ファイルに書いてよいこと・いけないことは、ADR-0013「表ごとの権限は、その表を作る移行ファイルで与える」（外部キーの動作・確定版の守り方を含む）と「移行ファイルで確定版・監査ログを書き換えない」が正本。EF Core で書くときの注意は次のとおり。
  - `migrationBuilder.Sql` で書いた権限は EF のモデルに出ない。エンティティ側に「`zero_app` の権限は移行で与えている」と一文残す（`docs/process/lessons.md` の PR #14 の気づき）。
  - 連番の列は `identity` 列にする（Npgsql の `UseIdentityAlwaysColumn()` など）。
  - ビューは `migrationBuilder.Sql` で `CREATE VIEW … WITH (security_invoker = true)` と書く。
  - 外部キーの動作は、EF Core の既定（必須の参照は Cascade）に任せず `OnDelete(DeleteBehavior.Restrict)` を明示する。EF Core は `ON UPDATE` を指定しない（`NO ACTION` になる）ので、そのままでよい。
  - Platform の移行では、`ALTER DEFAULT PRIVILEGES … REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC` を、関数を作るより前に置く（後に作った関数だけが既定の取り消しを受けるため）。

### 3.4 表ごとの権限の目安

性格ごとの権限、外部キーの動作、確定版の守り方（(a)・(b)）は ADR-0013「表ごとの権限は、その表を作る移行ファイルで与える」のとおり。表を足す設計メモには、各表の「性格」（監査ログ／確定版／保存期間あり／その他。複数を持てる）と `zero_app` に与える権限を書く。

- 「保存期間あり」で UPDATE を許す表（患者の登録の情報など）は、UPDATE で中身を空にすれば実質的に消せる。その表の設計メモで、変更の履歴をどう残すか（NFR-034 の3）を書く。
- 判定のための状態だけを持つ「その他」の表（出来事は別の記録の表と監査ログに残っているもの。例：`access.login_source_state`）の古い行の片付けは、3.5 の破棄ではなく、ADR-0021 の形（`zero_app` に DELETE を与え、DELETE だけに効く RESTRICTIVE のポリシーで消せる行を絞り、アプリの背後の処理が医療機関ごとに消して記録する）で行う。`zero_app` がその表の UPDATE を持ち、行を消して起こせる害が UPDATE で起こせる害を超えない表に限る。

### 3.5 破棄（本番前）

関数の作り方・実行権限・使う資格情報は ADR-0013「データの破棄」のとおり。NFR-063 の設計のときに、次を受入条件に入れる。

- 関数は医療機関の範囲と対象を引数で受け取り、保存期間が過ぎていることと、関連するデータの整合（NFR-034 の3）を中で確かめてから消す。破棄したことを記録する（記録の置き場所は T-03・T-14 の監査ログの方式に従う）。
- 対象の一覧を先に出して確かめてから実行する手順（試しの実行）、保存期間内の記録を関数の中で必ず拒むことの試験、複数のモジュールにまたがる記録の整合。破棄は取り消せないので、患者ID・医療機関・対象の取り違えがそのまま失われる記録になるため。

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
| 通常の起動で、ADR-0013「アプリの起動時の確かめ」の1〜6のどれかに当たる | 起動を止める（終了コード1）。当たった条件の番号と、ロールの名前・属性・権限の種類・オブジェクトの名前だけを記録に出す（表の中身は出さない） |
| `Development`・`Testing` 以外の環境の通常の起動で、`ZeroMigration` か `ZeroAdmin` が設定されている | 起動を止める。実行用のコンテナに要らない資格情報が渡っている設定の誤りのため |
| `--bootstrap-db` で、対象のDBの所有者が ADR-0013 で作るロールのどれかである | 何も変えずに止める。DBの所有者を管理用に移す（`ALTER DATABASE … OWNER TO`）よう記録に出す |
| `--migrate` で、接続した利用者が `zero_owner` でない | 移行せずに止める |
| `--migrate` で、既にあるモジュールのスキーマの所有者が `zero_owner` でない | 移行せずに止め、開発用DBのボリュームの作り直しを促す |
| `--migrate` で、`zero_app` が存在しない（初期化していない） | 権限を与える移行が失敗する。初期化を先に動かすよう記録に出して止める |
| `--bootstrap-db` で権限が足りない（管理用でない接続） | 止める。途中までの変更は、トランザクションにまとめた範囲で取り消される |
| 実行中に、権限のない操作をした（実装の誤り） | PostgreSQL が拒む（SQLSTATE 42501）。アプリは 500 として扱い、患者情報を含めずに記録する。テストで見つかるべきもの。ただし本番で漏れた場合に備え、記録・処方の画面の設計（T-24 など）の受入条件に次を引き継ぐ：保存の失敗を「保存されていない」とはっきり示し、保存できたように見せない。自動の再送で二重の処方・会計を作らない |

起動時の確かめで止まる方針は、安全側に倒すもの。ただし診療時間中の設定の入れ替えで止まると、記録の作成も閲覧もできなくなる。本番前の配布・業務継続の設計で、「新しい設定は切り替える前に確かめ、確かめに落ちたら古い版のまま動かし続ける」手順を検討する（7節）。

## 6. テストの方針

リスクAなので、受入テストは実装の前にテスト担当が書く。試験名に要求IDを付ける（`[Trait("Req", "NFR-017")]` など）。

### 6.1 テストの準備

- `TestDatabase.CreateAsync` が、使い捨てのDBを作った後に `--bootstrap-db` と同じ処理を動かす。パスワードは開発用と同じ値（`zero_owner_dev`、`zero_app_dev`）を使う。ロールはサーバー全体で共有されるので、別の値にすると手元の開発用のアプリの接続が切れるため。
- ロールの作成・属性・所属・パスワードの部分（サーバー全体に効く部分）は、テストの処理全体で1回だけ動かす（静的な `Lazy<Task>` などで、xUnit が並行に動かすテストのクラスが同じロールに同時に `ALTER ROLE`・`GRANT` を出さないようにする）。DB単位の部分（3.2 の1・4）は、DBを作るたびに動かす。勧告的なロック（advisory lock）はDBごとに分かれるので、別のDBどうしの排他には使わない。
- サーバー全体のロールを書き換える前に、`ZERO_TEST_DB` の接続先が開発用・CI用（ホスト名が `localhost`・`127.0.0.1`・CI のサービス名 `postgres`。複数のホストを書いたときはすべて）であることを確かめ、違えば何も変えずに止める。使い捨てのサーバーを別の名前で使うときは、環境変数 `ZERO_TEST_DB_ALLOW_ROLE_CHANGES=1` で明示して許す（#105。`TestDatabase.EnsureServerMayHaveItsRolesChanged`、試験は `TestDatabaseHostTests`）。
- `ZeroApiFactory` は、`ConnectionStrings:ZeroMigration` に所有者、`ConnectionStrings:Zero` に実行用の接続文字列を渡す。これで、すべての結合テストが実行用の利用者の権限で動き、権限の書き忘れはふつうのテストでも落ちる。
- DBの制約そのものを確かめる今の試験（`InstanceSingleRowTests` など）は、所有者の接続で行う。

### 6.2 試験の一覧（受入テストの案）

ADR-0013 の「表」の範囲を `pg_class` で表すと、relkind が `r`（表）・`p`（パーティションの親）・`v`（ビュー）・`m`（具体化ビュー）・`f`（外部表）のものを指す。パーティションの子（`r` で `relispartition` が真）も含め、親と同じ一覧を当てる。対象のスキーマは、モジュールのスキーマ（`pg_namespace` のうち `pg_`・`information_schema`・`public` 以外）と `public`。`public` は「何もない」ことを確かめる。

調べる役割は、`zero_app`、`zero_app_login`、`PUBLIC` の3つ（ADR-0013「試験の形」）。ログインする利用者に直接与えた権限や、`PUBLIC` に与えた権限は、`zero_app` を調べても見えないため。

| 試験 | 確かめること | 要求 |
| --- | --- | --- |
| 実行用の利用者の属性 | `pg_roles` で `zero_app_login` と `zero_app` が `rolsuper`・`rolbypassrls`・`rolcreaterole`・`rolcreatedb`・`rolreplication` のどれも持たない | NFR-015 の2 |
| 所属 | `pg_has_role(…, oid, 'MEMBER')` で、`zero_app_login` の所属の集合（自分自身を除く）が `{zero_app}`、`zero_app` の集合が空、`zero_owner` の集合が `{zero_app}`（#1634）。`pg_auth_members` の所属の選択肢（`admin_option`・`inherit_option`・`set_option`）が ADR-0013「役割」のとおり。対象のDBの所有者が、ADR で作るロールのどれでもない | NFR-015 の2 |
| 所有 | 対象のスキーマ（`public` を除く）と、その中のすべての表・順序・関数・型の所有者が `zero_owner`。`zero_app_login`・`zero_app` が何も所有しない | NFR-015 の2 |
| 表の権限の一覧との完全一致 | すべての表について、`has_table_privilege(役割, …)` で SELECT・INSERT・UPDATE・DELETE・TRUNCATE・REFERENCES・TRIGGER・MAINTAIN を調べ、`DatabasePrivilegeManifest` と完全に一致する。一覧にない表、表にない一覧の行があれば落ちる | NFR-017 の1、NFR-023 の1、NFR-034 の2 |
| 列単位の権限 | すべての表について、`has_any_column_privilege(役割, …)` で SELECT・INSERT・UPDATE・REFERENCES を調べ、表単位の結果と食い違わない。あわせて `pg_attribute.attacl` に、3つの役割への付与が1つもない | NFR-017 の1、NFR-023 の1 |
| 順序・スキーマ・関数の権限 | すべての順序について `has_sequence_privilege` で USAGE・SELECT・UPDATE がない。対象のスキーマについて `has_schema_privilege` で CREATE がなく、USAGE が一覧のとおり。関数の EXECUTE が一覧のとおり | NFR-017 の1 ほか |
| ビュー | すべてのビューに `security_invoker = true` が付き、書き込みの権限がない | NFR-017 の1、NFR-023 の1 |
| 性格ごとの禁止 | `DatabasePrivilegeRules` に書いた規則（ADR-0013 の性格ごとの権限の表と、どの表にも与えない権限）を、一覧のすべての表に当てる。`DatabasePrivilegeRules` に名前のある表は、一覧でも同じ性格を持つ。SELECT・INSERT・UPDATE・REFERENCES は `has_table_privilege` に加えて `has_any_column_privilege` でも見て、列単位の付与を見落とさない（#152）。監査ログ・確定版の表に UPDATE（列単位を含む）・DELETE がないことは、`DatabasePrivilegeRules` のファイルの中の試験（`DatabasePrivilegeRulesDatabaseGateTests`）でも実DBで確かめる。関門の外の調べ方（`DatabasePrivilegeAudit`）と起動時の確かめ（`DatabaseRoleGuard` の7）を同じPRでいっしょに弱めても、関門のファイルに触れずには通らないようにするため | NFR-017 の1、NFR-023 の1、NFR-034 の2 |
| 外部キーの動作 | `pg_constraint`（`contype = 'f'`）で、性格（監査ログ・確定版・保存期間あり）を持つ表を子または親とする外部キーの `confdeltype`・`confupdtype` が `a`（NO ACTION）か `r`（RESTRICT）だけ。`c`・`n`・`d` があれば落ちる（ADR-0013「外部キーの削除・更新の動作」） | NFR-023 の1、NFR-034 の2、NFR-017 の1 |
| 実際の拒否 | 実行用の接続で、`platform.instance` の UPDATE・DELETE、表の作成（`CREATE TABLE platform.x`）、一時表の作成、`ALTER TABLE … DISABLE TRIGGER`、`SET ROLE zero_owner`、`SET ROLE zero_app`、`SET session_replication_role = replica`、`GRANT` が、SQLSTATE 42501 などで拒まれる。監査ログの表ができたら、その UPDATE・DELETE・TRUNCATE を足す。確定版の表ができたら、参照される側の行を消しても確定版の行が残る（削除が拒まれる）ことを足す | NFR-017 の1 ほか |
| 破棄の関数 | `zero_app` が `SECURITY DEFINER` の関数を1つも実行できない（一覧に載せたものを除く）。`SECURITY DEFINER` の関数の `proconfig` に、`pg_temp` を最後に置いた `search_path` がある | NFR-063 の2 |
| 起動時の確かめ | ADR-0013「アプリの起動時の確かめ」の条件ごとに1つ以上、使い捨てのDBとログインする利用者を作って、起動が止まることを確かめる。少なくとも次を含む：(1) `ConnectionStrings:Zero` に所有者・管理用の接続文字列を渡す。(2) `zero_app` に `BYPASSRLS` を付ける。(3) 利用者を `zero_app` と `pg_write_all_data` の一員にする。(4) 使い捨てのDBを初期化・移行した後に `ALTER DATABASE … OWNER TO <実行用の利用者>` で所有者を移し、その利用者で起動する（`pg_auth_members` に行が出ない暗黙の所属。P15）。(5) `zero_app` への所属を `SET TRUE` で作り直す。(6) 実行用の利用者に表の UPDATE を直接与える。(7) `PUBLIC` に表の SELECT を与える。(8) `Production` 環境で `ZeroMigration` を設定する。あわせて、正しく初期化したDBでは止まらないこと。サーバー全体のロールを変える試験（(2)・(5)）は、使い捨てのログインする利用者と受け皿の役割を別の名前で作れないため、並行に動かさない集まり（xUnit の `DisableParallelization` を付けたコレクション）に入れ、終わったら元に戻す | NFR-015 の2 |
| 移行の確かめ | `--migrate` を管理用（スーパーユーザー）の接続で動かすと、移行せずに止まる | ― |
| 初期化の再実行 | `--bootstrap-db` を2回動かしても失敗せず、属性・所属・DB単位の権限が同じ。余分な所属（`pg_read_all_data` など）を足してから動かすと取り除かれる。パスワードを渡さないと、ログインする役割が NOLOGIN になる | ― |
| 初期化でのDBの所有者 | 所有者を `zero_app_login`（または `zero_owner`）にした使い捨てのDBで `--bootstrap-db` を動かすと、何も変えずに止まる | NFR-015 の2 |

`DatabasePrivilegeManifest`（表ごとの期待の権限）はテストのコードに置き、モジュールの移行と別に書く。移行の権限を変えるPRは、この一覧も変えることになり、レビューで権限の変更として見える。`DatabasePrivilegeRules` を別のファイルにして関門のファイルにする決まりと理由は、ADR-0013「試験の形」のとおり。ふつうの表の追加では規則のファイルは変わらないので、`gate-change-approved` が要るのは、性格（監査ログ・確定版・保存期間あり）を持つ表の追加と規則の変更のときだけになる。

起動時の確かめ（`DatabaseRoleGuard`）の「直接の付与」（ADR の条件6）は、次の形で調べる。権限の配列が NULL のものは既定の権限を持つので、`acldefault` で補う（P18）。

```sql
-- 例：表と順序（relkind ごとの acldefault の種類は実装で合わせる）
SELECT n.nspname, c.relname, a.grantee, a.privilege_type
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,
  acldefault(CASE WHEN c.relkind = 'S' THEN 's' ELSE 'r' END, c.relowner))) a
WHERE <対象のスキーマ>
  AND a.grantee IN (0, (SELECT oid FROM pg_roles WHERE rolname = current_user));
```

列（`pg_attribute.attacl`）・スキーマ（`pg_namespace.nspacl`）・関数（`pg_proc.proacl`）も同じ形で調べる。

## 7. 未決事項

- パスワードの SCRAM 検証子をクライアント側で作れるか（3.2 の5）。実装で確かめる。
- 本番の秘密情報の置き場所（クラウドの秘密情報の管理サービスなど）は、配布の形を決めるとき（本番前）に決める。ここでは「イメージに入れず、実行時に手順ごとに渡す」までを決めた。
- 本番での設定の入れ替えの手順（新しい設定を切り替える前に起動時の確かめを通し、落ちたら古い版で動かし続ける）。本番前の配布・業務継続の設計で決める。
- 保存期間を過ぎた記録の破棄を、どの職種が実行・承認できるか（1人で実行できるか、2人の確認を要するか）。NFR-063 の設計で、オーナーの判断待ちにする。

決まったこと（前の版の未決事項）：

- 起動時に、`zero_app` の表ごとの権限を権限の一覧と照らすか（ADR-0013「アプリの起動時の確かめ」の「起動時に確かめないもの」）：照らさない（#105 で決めた）。代わりに、一覧がなくても決まる「どの表にも与えない権限」を、起動時の確かめの6に含めて止める。具体的には、対象のスキーマ（6.2節）で `zero_app` が、表（ビューなどを含む）の TRUNCATE・REFERENCES・TRIGGER・MAINTAIN、ビューの INSERT・UPDATE・DELETE、列単位の付与、順序の権限、スキーマの CREATE、`public` スキーマへのどの権限（USAGE を含む）のどれかを持てば止まる（ADR-0013「表ごとの権限は、その表を作る移行ファイルで与える」の禁止のうち、表の性格によらないもの。#112 のレビューでビューの書き込みと `public` を足した）。表・ビューごとの SELECT と、表ごとの INSERT・UPDATE・DELETE、性格ごとの禁止（監査ログ・確定版・保存期間あり）、ビューの `security_invoker` は起動時には照らさず、試験（6.2節の「表の権限の一覧との完全一致」「ビュー」「性格ごとの禁止」）と、本番の権限は移行ファイル以外で変えないという運用の決まりで守る。理由：表ごとの期待の権限の一覧（`DatabasePrivilegeManifest`）はテストのコードで、関門で守られていない（関門で守るのは性格ごとの規則の `DatabasePrivilegeRules` だけ。ADR-0013「試験の形」）。関門で守られていないテストのコードを、本番で起動を止めるかどうかの根拠にしない。本番で運用者が `GRANT SELECT|INSERT|UPDATE|DELETE … TO zero_app` を足しても起動は止まらないことは残る危険として受け入れる（その権限でできるのは、行単位のセキュリティの効いたままの読み書きに限られる）。性格を持つ表（監査ログなど）ができたら、その表の UPDATE・DELETE を起動時に止めるかを T-14（#86）・T-04 の設計で見直す（両方のチケットに書いた）。 → #86 で見直した：監査ログの表（`audit.audit_entry`・`audit.chain_checkpoint`・`audit.setting_change`）は、起動時の確かめの7として、`zero_app` が UPDATE（列単位を含む）・DELETE・TRUNCATE・TRIGGER のどれかを持てば止める（TRUNCATE・TRIGGER は PR #140 のコードレビューで足した）。表の名前は関門の外のテストのコードではなく、監査のモジュールのコード（`AuditModule.AppendOnlyTables`）から渡す（`docs/specs/audit-integrity-chain.md` 12節）。T-04 の確定版の表は T-04 で同じ形を足すかを決める。
- 起動時の確かめが効くのは起動の時点だけ（#105 で決めた範囲）。起動した後に `ALTER ROLE zero_app_login SET zero.tenant_id …` や `GRANT … TO zero_app` を足すと、プールが新しく開く接続にその値・権限が入るが、アプリは次の再起動まで止まらない。作業の単位の外の照会を拒む Kernel の守り（`docs/specs/tenant-isolation.md` 3.2節）は残るので、直ちに取り違えにはならない。本番の権限・ロールの設定は移行ファイルと `--bootstrap-db` 以外で変えないという運用の決まりで守り、稼働中に定期的に確かめるか（死活監視からの呼び出しなど）は本番前の監視の設計で決める（上の未決事項「本番での設定の入れ替えの手順」とあわせて）。
- 起動時の確かめで「直接の付与」（条件6）を調べる範囲：設計どおり対象のスキーマの表・列・順序・関数・スキーマを `aclexplode` と `acldefault` で調べ、加えて `pg_shdepend` の権限の依存（`deptype = 'a'`）で、接続した利用者が権限の配列に現れるもの（型などスキーマの外も含む）を拾う。所有（条件5）も `pg_shdepend` の所有の依存（`deptype = 'o'`）に、スキーマ・表など・関数・型の所有者の列を重ねて調べる。どちらも接続したDBの中だけを見る（同じサーバーの別のDBの所有は、そのDBに接続したときの条件4で止まる）。
- 起動時に、医療機関の設定（`zero.tenant_id`）の既定値も確かめる（`docs/specs/tenant-isolation.md` 3.2節。#105）。確かめの接続はプールを使わずに開き、ほかの照会より先に値を読む。

- 所有者に `FORCE ROW LEVEL SECURITY` を効かせるか：効かせる（ADR-0015）。移行でデータを書き換えるときと破棄の関数の手順は `docs/specs/tenant-isolation.md` 3.4節。
- `identity` 列の挿入に順序の権限は要らない（P11）。順序の権限は与えない。
- `DatabasePrivilegeManifest` は関門のファイルに入れず、性格ごとの規則だけを別のファイル `DatabasePrivilegeRules` にして関門のファイルに入れる（ADR-0013「試験の形」）。
- 起動時の所属の確かめは `pg_auth_members` の再帰ではなく `pg_has_role` で行い、DBの所有者の暗黙の所属も止める（ADR-0013「アプリの起動時の確かめ」）。

## 8. チケットの分割案と進み具合

### T-02a DBの利用者の分離（バックエンドとテスト）

- 目的：ADR-0013 の役割・初期化・移行・起動時の確かめを実装し、すべての結合テストを実行用の利用者で動かす。
- 済んだもの（#82・PR #104）：
  1. `--bootstrap-db` が ADR-0013「初期化」のとおり（手順は 3.2）ロール・所属・DB単位の権限を作る。余分な所属を取り除き、パスワードがなければ NOLOGIN にする。DBの所有者が ADR で作るロールなら止まる（試験は所有者の止まり方とパスワードの検証子だけ。2回動かしたときの同一性と余分な所属の除去の試験は下の #113）。
  2. `--migrate` と起動時の移行が `ConnectionStrings:ZeroMigration` で動き、`zero_owner` でなければ止まる。既にあるスキーマの所有者が `zero_owner` でなければ止まる。
  3. Platform の新しい移行で、関数の実行権限の既定の取り消しと、`platform` スキーマの USAGE・`platform.instance` の SELECT を `zero_app` に与える。
  4. 通常の起動の確かめの1〜4。
  5. `TestDatabase`・`ZeroApiFactory` が 6.1 のとおりに動き（ロールの部分はテストの処理全体で1回）、今の試験がすべて実行用の利用者で通る。
  6. `appsettings.Development.json` に3つの接続文字列（開発用の値）がある。
- 済んだもの（#105）：
  1. 起動時の確かめの5（所有）と6（直接の付与。7節で決めた「どの表にも与えない権限」を含む）。当たれば止まる。
  2. 6.2 の「起動時の確かめ」の(1)〜(8)の試験がそろった（(2)・(3)・(5) と PGOPTIONS は並行させない集まり `ServerWideChanges` に入れ、終わったら初期化と同じ処理でロールを戻す）。
  3. 起動時に、新しい接続で `zero.tenant_id` が NULL か空であることを確かめる。`AddZeroKernel` が `No Reset On Close=true` と、`zero.tenant_id` を含む `Options` を拒む。
  4. テストの準備が、開発用・CI用でない接続先のロールを書き換えない（6.1）。
- 済んだもの（#113・PR #124）：
  1. 6.2 の試験のうち、起動時の確かめ以外のもの：権限の期待の一覧 `DatabasePrivilegeManifest` との完全一致、列単位の権限、順序・スキーマ・関数の権限、ビュー、性格ごとの禁止、外部キーの動作、実際の拒否の一覧、破棄の関数、初期化の再実行（2回動かして同じ、余分な所属の除去、NOLOGIN）、初期化でのDBの所有者。どの調べ方にも、わざと崩すと当たることを確かめる試験がある。
  2. `DatabasePrivilegeRules` を `DatabasePrivilegeManifest` と別のファイルとして作った（`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`）。M2 時点では性格を持つ表はないので `Characters` は空。性格ごとの禁止の権限もこのファイルに置いた。
- 依存：ADR-0013。受入テストはテスト担当が先に書く。
- リスク：A
- 影響するモジュール：`src/Zero.Api`、`src/Zero.Kernel`、`Zero.Modules.Platform`、`tests/Zero.Api.Tests`
- 担当：開発担当（関門のファイルには触らない）

### T-02c 性格ごとの規則を関門のファイルにする（基盤担当）

- 状態：済み（#113・PR #124）。「T-02a と同じPRに入れない」は PM の判断で変え、T-02a の残りと同じPRに入れた。担当（基盤担当）と承認の経路（`gate-change-approved` と独立レビュー）は、コミットを分けて保った。
- 残る危険：関門で守るのは `DatabasePrivilegeRules` の中身だけで、性格と禁止の権限の対応づけ（監査ログ・確定版なら UPDATE・DELETE、保存期間ありなら DELETE）と、それを当てる調べ方（`DatabasePrivilegeAudit.RuleViolationsAsync`）、性格の名前の定数（`DatabasePrivilegeManifest.Audit` など）は関門の外にある。調べ方を書き換えて禁止を外す変更は、gate-guard では止まらず、独立レビューだけが止める。T-14 で性格を持つ表を足す前に、対応づけと性格の名前を `DatabasePrivilegeRules` 側へ寄せるか（基盤担当）、起動時の確かめで止めるかを決める。
- 目的：`DatabasePrivilegeRules` を `scripts/protected-paths.regex` に載せ、性格を持つ表の追加と規則の変更に `gate-change-approved` が要るようにする（ADR-0013「試験の形」）。
- 受入条件：
  1. `scripts/protected-paths.regex` に `DatabasePrivilegeRules` のファイルの道筋が入り、`DatabasePrivilegeManifest` は入らない。
  2. `scripts/gate-guard.sh` が、規則のファイルを変えたPRを検知する（試しのブランチで確かめる）。
- 依存：T-02a（ファイルの置き場所が決まった後）。T-02a と同じPRに入れない（担当と承認の経路を分けるため）。
- リスク：A（関門を強める変更でも、関門のファイルの変更なので `gate-change-approved` と独立レビューが要る。`docs/process/workflow.md` の「並行作業の決まり」）
- 影響：`scripts/protected-paths.regex`
- 担当：基盤担当。開発担当は触らない

### T-02b 開発用の構成の分離（基盤担当）

- 状態：済み（#106・PR #110）
- 目的：`deploy/compose.yaml` の `app` を、初期化・移行・実行の3つのサービスに分け、実行のサービスには `ConnectionStrings__Zero` だけを渡す。
- 受入条件：
  1. `docker compose --profile app up` で、初期化 → 移行 → 実行の順に動き、実行のサービスの環境変数に移行用・管理用の接続文字列がない。
  2. 実行のサービスが、初期化・移行の成功（`service_completed_successfully`）を待つ。
  3. 分ける前に作った開発用DBのボリュームの作り直しの手順（`docker compose -f deploy/compose.yaml down -v` の後に起動し直す）を、開発の手引きに書く。
  4. `scripts/verify.sh --full` が通る。
- 依存：T-02a
- リスク：A（関門のファイルの変更。コードレビューとセキュリティの承認と `gate-change-approved`）
- 影響：`deploy/compose.yaml`

T-10（医療機関による分離）と T-14（監査ログ）は T-02a の取り込みを待つ。T-14 は、監査ログの表を足すので T-02c の取り込みも待つ（性格を持つ表が関門で守られてから足すため）。T-02b は T-10・T-14 を止めない。
