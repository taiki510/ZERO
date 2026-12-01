# 設計メモ：DBの利用者の分け方（実行用・移行用・管理用・破棄用）

- 関連：Issue #79（T-02）、ADR-0012（決定と理由の正本）、ADR-0002、ADR-0009
- 状態：設計（実装前）

決定の理由と採らなかった案は ADR-0012 に書いた。このメモは、実装担当とテスト担当が使う細部（手順、試験、チケットの分割案）を書く。PostgreSQL の仕様の出典は ADR-0012 の「前提にした PostgreSQL の仕様」（P1〜P14）にまとめ、このメモではその番号で指す。

## 1. 目的と関連する要求

アプリの実行に使う DB 利用者から、テーブルの所有者の権限と、行単位のセキュリティ（RLS）を素通りする属性を外す。これにより次をDBの権限で守れるようにする。

| 要求 | この設計で用意するもの |
| --- | --- |
| NFR-017 の1 | 監査ログの表に `zero_app` が INSERT・SELECT しか持たない（列単位の権限も含む）ことと、その試験の形 |
| NFR-023 の1 | 確定版の表に `zero_app` が UPDATE・DELETE を持たない（または所有者のトリガーで拒む）こと、外部キーの連鎖で確定版が変わらないこと、移行で確定版を書き換えないことの試験と決まり。表の形は T-04 |
| NFR-034 の2 | 保存期間のある表に `zero_app` が DELETE・TRUNCATE を持たず、外部キーの連鎖でも消えないことの試験の形 |
| NFR-063 の2 | 破棄用の役割 `zero_purge` と、`zero_app` が破棄の関数を実行できないことの試験の形 |
| NFR-015 の2（T-01・T-10 の前提） | 実行用の利用者が所有者でも `BYPASSRLS` でもなく、既定の役割（`pg_write_all_data` など）の一員でもないこと |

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

ADR-0012 の表のとおり。属性はすべて明示して作る（`CREATE ROLE … NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOREPLICATION INHERIT`）。`zero_app`・`zero_purge` は NOLOGIN。`zero_owner`・`zero_app_login`・`zero_purge_login` は、パスワードを受け取ったときだけ LOGIN にし、受け取らなかったときは NOLOGIN にする（`trust` の経路からパスワードなしでログインできるため。P14）。

所属は次の2つだけ。選択肢を明示して付与する（`WITH ADMIN FALSE, INHERIT TRUE, SET FALSE`。P12）。ほかの所属（`pg_` で始まる既定の役割への所属を含む）があれば初期化で取り除き、試験と起動時の確かめで落とす。

- `zero_app_login` は `zero_app` の一員
- `zero_purge_login` は `zero_purge` の一員（本番前に作る）

### 3.2 初期化（`--bootstrap-db`）の手順

管理用の接続（`ConnectionStrings:ZeroAdmin`）で、対象のDBに接続して行う。1つのトランザクションにまとめられるものはまとめる。何度実行しても同じ結果になる。

1. ロールがなければ作り、あれば `ALTER ROLE` で属性を表のとおりに直す。同じサーバーで初期化が同時に走ると `CREATE ROLE` が重複の誤り（SQLSTATE 42710）に、`ALTER ROLE`・`GRANT` が「tuple concurrently updated」（XX000）になりうる。42710 は「既にある」として続ける。同時実行そのものは 6.1 の仕組みで避ける。
2. 所属をそろえる（3.1）。
3. DB単位の権限：`REVOKE ALL ON DATABASE <db> FROM PUBLIC`、`GRANT CONNECT ON DATABASE <db> TO zero_owner, zero_app`（`zero_purge` を作ったら `zero_purge` も）、`GRANT CREATE ON DATABASE <db> TO zero_owner`。TEMPORARY は誰にも与えない。`zero_app`・`zero_purge` には CREATE も与えない。
4. `public` スキーマ：`REVOKE ALL ON SCHEMA public FROM PUBLIC`（PostgreSQL 15 以降の新しいDBでは CREATE は既定で無いが、古い版から上げたDBに備えて明示する。P7）。`public` には何も置かない。
5. パスワード：環境変数 `ZERO_DB_OWNER_PASSWORD`・`ZERO_DB_APP_PASSWORD`（または `_FILE` の付いた名前で指すファイル）があるときだけ設定し、LOGIN にする。起動引数では受け取らない（プロセスの一覧に出るため。`docs/process/lessons.md`）。平文がサーバーの記録に残らないよう、SCRAM-SHA-256 の検証子を .NET の標準機能（PBKDF2・HMAC）で作って `PASSWORD 'SCRAM-SHA-256$…'` で送る。作れないことが分かったら、パスワードの設定はこの手順から外し、運用の手順書に回す（その場合もアプリはパスワードを記録に出さない）。
6. 実行した内容をロールの名前だけで記録に出す（パスワードは出さない）。

DBそのものの作成は初期化に含めない（環境ごとに作り方が違うため。テストは `TestDatabase` が作る）。拡張機能（`CREATE EXTENSION`）が要るようになったら、管理用の権限が要るので初期化に足す。

### 3.3 移行（`--migrate`）

- 移行用の接続（`ConnectionStrings:ZeroMigration`）で動く。最初に `SELECT current_user` が `zero_owner` であることを確かめ、違えば移行せずに終了コード1で止める。
- 既にあるモジュールのスキーマや移行の履歴表の所有者が `zero_owner` でなければ（分ける前の開発用DBなど）、移行せずに止め、開発用DBのボリュームを作り直すよう記録に出す。
- ホストは、移行用の接続文字列で各モジュールの DbContext を作って `MigrateAsync` を呼ぶ。開発とテストの起動時の移行（`Database:MigrateOnStartup`）も同じく移行用の接続を使い、実行用の接続では移行しない。
- 権限を与える移行の書き方（例）：

```csharp
migrationBuilder.Sql("GRANT USAGE ON SCHEMA platform TO zero_app;");
migrationBuilder.Sql("GRANT SELECT ON platform.instance TO zero_app;");
```

- `migrationBuilder.Sql` で書いた権限は EF のモデルに出ない。エンティティ側に「`zero_app` の権限は移行で与えている」と一文残す（`docs/process/lessons.md` の PR #14 の気づき）。
- 列を指定した `GRANT`（`GRANT UPDATE (列) ON …`）は書かない（P8）。
- 連番の列は `identity` 列を使い、`zero_app` に順序の権限を与えない（P11。`setval` で番号を戻す経路も閉じる）。
- ビューを作るときは `WITH (security_invoker = true)` を付け、`zero_app` には SELECT だけを与える。
- 外部キーは、性格を付けた表に関わるもの（3.4）について `OnDelete(DeleteBehavior.Restrict)` を明示する。EF Core は `ON UPDATE` を指定しない（`NO ACTION` になる）ので、そのままでよい。
- 監査ログ・確定版の性格を持つ表について、既存の行の UPDATE・DELETE、既存の値が変わりうる列の型の変更、列・表の削除を書かない（ADR-0012「移行ファイルで確定版・監査ログを書き換えない」）。どうしても要るときは、新しい版として追加する形にし、リスクAとしてオーナーの判断待ちにする。

### 3.4 表ごとの権限の目安

ADR-0012 の表のとおり。表を足す設計メモには、各表の「性格」（監査ログ／確定版／保存期間あり／その他。複数を持てる）と `zero_app` に与える権限を書く。

- 「保存期間あり」で UPDATE を許す表（患者の登録の情報など）は、UPDATE で中身を空にすれば実質的に消せる。その表の設計メモで、変更の履歴をどう残すか（NFR-034 の3）を書く。
- 外部キー：監査ログ・確定版・保存期間ありの性格を持つ表から出る外部キーと、それらの表を指す外部キーは、`ON DELETE`・`ON UPDATE` を `NO ACTION` か `RESTRICT` にする（P9）。`zero_app` に DELETE を与えた表（下書き、記録の見出し、患者の登録など）を確定版が参照していても、親の削除が拒まれ、確定版は残る。

確定版の守り方（NFR-023 の1）は T-04 で次のどちらかに決める。

- (a) 確定版だけを入れる表を分け、`zero_app` には INSERT・SELECT だけを与える。表の権限と外部キーの動作で守れる。
- (b) 下書きと確定版を同じ表に置き、`zero_owner` が持つトリガーで、確定した行の UPDATE・DELETE を拒む。実行用の利用者はトリガーを外せない（所有者でなく（P6）、`session_replication_role` も変えられない（P5））。外部キーの連鎖で行が変わる経路にもトリガーが効くことを試験で確かめる。

この設計の立場では (a) を勧める（権限の一覧と外部キーの試験だけで守りを確かめられるため）。

### 3.5 破棄（本番前）

- 各モジュールの移行で、`zero_owner` が持つ `SECURITY DEFINER` の関数を作る。関数には `SET search_path = pg_catalog, <モジュールのスキーマ>, pg_temp` を付ける（呼び出し側が検索の順や一時表で別のものを差し込むのを防ぐ。P13）。
- `REVOKE EXECUTE ON FUNCTION … FROM PUBLIC` を明示し、`GRANT EXECUTE … TO zero_purge` だけを与える。
- 関数は医療機関の範囲と対象を引数で受け取り、保存期間が過ぎていることと、関連するデータの整合（NFR-034 の3）を中で確かめてから消す。破棄したことを記録する（記録の置き場所は T-03・T-14 の監査ログの方式に従う）。
- 破棄の手順は、アプリの別の起動引数として作り、`zero_purge_login` の資格情報で動かす。アプリの実行用のコンテナには渡さない。
- NFR-063 の設計のときに、次を受入条件に入れる：対象の一覧を先に出して確かめてから実行する手順（試しの実行）、保存期間内の記録を関数の中で必ず拒むことの試験、複数のモジュールにまたがる記録の整合（NFR-034 の3）。破棄は取り消せないので、患者ID・医療機関・対象の取り違えがそのまま失われる記録になるため。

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
| 通常の起動で、接続した利用者がスーパーユーザー・`BYPASSRLS`・CREATEROLE・CREATEDB・REPLICATION のどれかを持つ、たどれる所属（`pg_auth_members` を再帰で）が `zero_app` ちょうど1つでない（`zero_owner` や `pg_` の既定の役割を含む）、またはそのDBで何かを所有している | 起動を止める（終了コード1）。理由をロールの名前と属性だけで記録に出す |
| `Development`・`Testing` 以外の環境の通常の起動で、`ZeroMigration` か `ZeroAdmin` が設定されている | 起動を止める。実行用のコンテナに要らない資格情報が渡っている設定の誤りのため |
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
- ロールの作成・属性・所属・パスワードの部分（サーバー全体に効く部分）は、テストの処理全体で1回だけ動かす（静的な `Lazy<Task>` などで、xUnit が並行に動かすテストのクラスが同じロールに同時に `ALTER ROLE`・`GRANT` を出さないようにする）。DB単位の部分（3.2 の3・4）は、DBを作るたびに動かす。勧告的なロック（advisory lock）はDBごとに分かれるので、別のDBどうしの排他には使わない。
- `ZeroApiFactory` は、`ConnectionStrings:ZeroMigration` に所有者、`ConnectionStrings:Zero` に実行用の接続文字列を渡す。これで、すべての結合テストが実行用の利用者の権限で動き、権限の書き忘れはふつうのテストでも落ちる。
- DBの制約そのものを確かめる今の試験（`InstanceSingleRowTests` など）は、所有者の接続で行う。

### 6.2 試験の一覧（受入テストの案）

試験で「表」と言うときは、`pg_class` の relkind が `r`（表）・`p`（パーティションの親）・`v`（ビュー）・`m`（具体化ビュー）・`f`（外部表）のものを指す。パーティションの子（`r` で `relispartition` が真）も含め、親と同じ一覧を当てる。対象のスキーマは、モジュールのスキーマ（`pg_namespace` のうち `pg_`・`information_schema`・`public` 以外）と `public`。`public` は「何もない」ことを確かめる。

調べる役割は、`zero_app`、`zero_app_login`、`PUBLIC` の3つ。ログインする利用者に直接与えた権限や、`PUBLIC` に与えた権限は、`zero_app` を調べても見えないため。

| 試験 | 確かめること | 要求 |
| --- | --- | --- |
| 実行用の利用者の属性 | `pg_roles` で `zero_app_login` と `zero_app` が `rolsuper`・`rolbypassrls`・`rolcreaterole`・`rolcreatedb`・`rolreplication` のどれも持たない | NFR-015 の2 |
| 所属 | `zero_app_login` のたどれる所属（`pg_auth_members` を再帰で）が `zero_app` だけ。`zero_app` 自身はどこにも所属しない。所属の選択肢が 3.1 のとおり（`admin_option`・`inherit_option`・`set_option`） | NFR-015 の2 |
| 所有 | 対象のスキーマと、その中のすべての表・順序・関数の所有者が `zero_owner`。`zero_app_login`・`zero_app` が何も所有しない | NFR-015 の2 |
| 表の権限の一覧との完全一致 | すべての表について、`has_table_privilege(役割, …)` で SELECT・INSERT・UPDATE・DELETE・TRUNCATE・REFERENCES・TRIGGER・MAINTAIN を調べ、`DatabasePrivilegeManifest` と完全に一致する。一覧にない表、表にない一覧の行があれば落ちる | NFR-017 の1、NFR-023 の1、NFR-034 の2 |
| 列単位の権限 | すべての表について、`has_any_column_privilege(役割, …)` で SELECT・INSERT・UPDATE・REFERENCES を調べ、表単位の結果と食い違わない。あわせて `pg_attribute.attacl` に、3つの役割への付与が1つもない | NFR-017 の1、NFR-023 の1 |
| 順序・スキーマ・関数の権限 | すべての順序について `has_sequence_privilege` で USAGE・SELECT・UPDATE がない。対象のスキーマについて `has_schema_privilege` で CREATE がなく、USAGE が一覧のとおり。関数の EXECUTE が一覧のとおり | NFR-017 の1 ほか |
| ビュー | すべてのビューに `security_invoker = true` が付き、書き込みの権限がない | NFR-017 の1、NFR-023 の1 |
| 性格ごとの禁止 | `DatabasePrivilegeRules` の規則で、「監査ログ」「確定版」の表に UPDATE・DELETE・TRUNCATE が、「保存期間あり」の表に DELETE・TRUNCATE が、どの表にも TRUNCATE・REFERENCES・TRIGGER・MAINTAIN がない。`DatabasePrivilegeRules` に名前のある表は、一覧でも同じ性格を持つ | NFR-017 の1、NFR-023 の1、NFR-034 の2 |
| 外部キーの動作 | `pg_constraint`（`contype = 'f'`）で、性格（監査ログ・確定版・保存期間あり）を持つ表を子または親とする外部キーの `confdeltype`・`confupdtype` が `a`（NO ACTION）か `r`（RESTRICT）だけ。`c`・`n`・`d` があれば落ちる | NFR-023 の1、NFR-034 の2、NFR-017 の1 |
| 実際の拒否 | 実行用の接続で、`platform.instance` の UPDATE・DELETE、表の作成（`CREATE TABLE platform.x`）、一時表の作成、`ALTER TABLE … DISABLE TRIGGER`、`SET ROLE zero_owner`、`SET ROLE zero_app`、`SET session_replication_role = replica`、`GRANT` が、SQLSTATE 42501 などで拒まれる。監査ログの表ができたら、その UPDATE・DELETE・TRUNCATE を足す。確定版の表ができたら、参照される側の行を消しても確定版の行が残る（削除が拒まれる）ことを足す | NFR-017 の1 ほか |
| 破棄の関数 | `zero_app` が `SECURITY DEFINER` の関数を1つも実行できない（一覧に載せたものを除く）。`SECURITY DEFINER` の関数の `proconfig` に、`pg_temp` を最後に置いた `search_path` がある | NFR-063 の2 |
| 起動時の確かめ | `ConnectionStrings:Zero` に所有者・管理用の接続文字列を渡して起動すると止まる。使い捨てのログインする利用者を作り、`zero_app` と `pg_write_all_data` の一員にして起動すると止まる。`Production` 環境で `ZeroMigration` を設定して起動すると止まる | NFR-015 の2 |
| 移行の確かめ | `--migrate` を管理用（スーパーユーザー）の接続で動かすと、移行せずに止まる | ― |
| 初期化の再実行 | `--bootstrap-db` を2回動かしても失敗せず、属性・所属・DB単位の権限が同じ。余分な所属（`pg_read_all_data` など）を足してから動かすと取り除かれる。パスワードを渡さないと、ログインする役割が NOLOGIN になる | ― |

`DatabasePrivilegeManifest`（表ごとの期待の権限）はテストのコードに置き、モジュールの移行と別に書く。移行の権限を変えるPRは、この一覧も変えることになり、レビューで権限の変更として見える。

`DatabasePrivilegeRules`（性格ごとの禁止の規則と、監査ログ・確定版・保存期間ありとして扱う表の名前）は、`DatabasePrivilegeManifest` と別のファイルにし、関門のファイル（`scripts/protected-paths.regex`）に入れる。同じPRで表の性格を「その他」に書き換えて UPDATE を足すと、一覧と規則が1つのファイルなら両方の試験が通ってしまうため。ふつうの表の追加では規則のファイルは変わらないので、`gate-change-approved` が要るのは、性格を持つ表の追加と規則の変更のときだけになる。

## 7. 未決事項

- パスワードの SCRAM 検証子をクライアント側で作れるか（3.2 の5）。実装で確かめる。
- 所有者に `FORCE ROW LEVEL SECURITY` を効かせるか（T-01 で決める）。
- 本番の秘密情報の置き場所（クラウドの秘密情報の管理サービスなど）は、配布の形を決めるとき（本番前）に決める。ここでは「イメージに入れず、実行時に手順ごとに渡す」までを決めた。
- 本番での設定の入れ替えの手順（新しい設定を切り替える前に起動時の確かめを通し、落ちたら古い版で動かし続ける）。本番前の配布・業務継続の設計で決める。
- 保存期間を過ぎた記録の破棄を、どの職種が実行・承認できるか（1人で実行できるか、2人の確認を要するか）。NFR-063 の設計で、オーナーの判断待ちにする。

決まったこと（前の版の未決事項）：

- `identity` 列の挿入に順序の権限は要らない（P11）。順序の権限は与えない。
- `DatabasePrivilegeManifest` は関門のファイルに入れず、性格ごとの規則だけを別のファイル `DatabasePrivilegeRules` にして関門のファイルに入れる（6.2）。

## 8. チケットの分割案

### T-02a DBの利用者の分離（バックエンドとテスト）

- 目的：ADR-0012 の役割・初期化・移行・起動時の確かめを実装し、すべての結合テストを実行用の利用者で動かす。
- 受入条件：
  1. `--bootstrap-db` が 3.1・3.2 のとおりロール・所属・DB単位の権限を作り、2回動かしても同じ結果になる。余分な所属を取り除き、パスワードがなければ NOLOGIN にする。
  2. `--migrate` と起動時の移行が `ConnectionStrings:ZeroMigration` で動き、`zero_owner` でなければ止まる。既にあるスキーマの所有者が `zero_owner` でなければ止まる。
  3. Platform の新しい移行で、関数の実行権限の既定の取り消しと、`platform` スキーマの USAGE・`platform.instance` の SELECT を `zero_app` に与える。
  4. 通常の起動が 5節の確かめ（たどれる所属が `zero_app` だけであること、REPLICATION を含む）を行い、当たれば止まる。
  5. `TestDatabase`・`ZeroApiFactory` が 6.1 のとおりに動き（ロールの部分はテストの処理全体で1回）、今の試験がすべて実行用の利用者で通る。
  6. 6.2 の試験（破棄の関数・監査ログ・確定版の試験は、まだないので「1つもない」ことを確かめる形で）がある。
  7. `appsettings.Development.json` に3つの接続文字列（開発用の値）がある。
  8. `DatabasePrivilegeRules` を別のファイルとして作る。関門のファイルへの追加は、このチケットの中で基盤担当が行う（関門を強める変更だが `scripts/protected-paths.regex` の変更なので `gate-change-approved` が要る）。
- 依存：このPR（ADR-0012）。受入テストはテスト担当が先に書く。
- リスク：A
- 影響するモジュール：`src/Zero.Api`、`Zero.Modules.Platform`、`tests/Zero.Api.Tests`、`scripts/protected-paths.regex`（受入条件8のみ、基盤担当）
- 担当：開発担当（関門のファイルには触らない）。受入条件8の関門のファイルの変更は基盤担当

### T-02b 開発用の構成の分離（基盤担当）

- 目的：`deploy/compose.yaml` の `app` を、初期化・移行・実行の3つのサービスに分け、実行のサービスには `ConnectionStrings__Zero` だけを渡す。
- 受入条件：
  1. `docker compose --profile app up` で、初期化 → 移行 → 実行の順に動き、実行のサービスの環境変数に移行用・管理用の接続文字列がない。
  2. 実行のサービスが、初期化・移行の成功（`service_completed_successfully`）を待つ。
  3. 分ける前に作った開発用DBのボリュームの作り直しの手順（`docker compose -f deploy/compose.yaml down -v` の後に起動し直す）を、開発の手引きに書く。
  4. `scripts/verify.sh --full` が通る。
- 依存：T-02a
- リスク：A（関門のファイルの変更。コードレビューとセキュリティの承認と `gate-change-approved`）
- 影響：`deploy/compose.yaml`

T-10（医療機関による分離）と T-14（監査ログ）は T-02a の取り込みを待つ。T-02b は T-10・T-14 を止めない。
