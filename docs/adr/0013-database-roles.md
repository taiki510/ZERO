# ADR-0013 DBの利用者を、テーブルの所有者（スキーマ移行用）とアプリの実行用に分ける

- 状態：採用
- 日付：2026-12-01
- 決定者：AI（区分1。採用済みの技術の範囲での選択。後続の設計 T-01・T-03・T-04 と実装の前提になるので、週次報告で知らせる）

## 背景（論点）

いまはアプリの実行もスキーマの移行も、同じ DB 利用者（開発用DBでは `zero`。スーパーユーザー）で動いている（`src/Zero.Api/appsettings.Development.json`、`deploy/compose.yaml`、`tests/Zero.Api.Tests/ZeroApiFactory.cs`）。この形では、次の要求をDBの側で守れない。

- NFR-017 の1：アプリのDB利用者は、監査ログに追加しかできない。
- NFR-023 の1：確定版の更新・削除の権限が、アプリの利用者にない。
- NFR-034 の2：保存期間中の記録の削除の権限が、アプリの利用者にない。
- NFR-063 の2：データの破棄は、実行用の利用者とは別の権限・別の手順で行う。
- NFR-015 の2（T-01・T-10）：行単位のセキュリティ（RLS。行ごとに読める条件をDBが強制する仕組み）は、スーパーユーザー、`BYPASSRLS` 属性を持つ役割、テーブルの所有者には効かない（所有者は `FORCE ROW LEVEL SECURITY` を付けない限り素通りする）。

また、テーブルの所有者は権限の付与・トリガーの無効化・テーブルの変更や削除ができるので、所有者として動くアプリは、DBの制約やトリガーで守る不変条件を自分で外せる。

### 前提にした PostgreSQL の仕様（出典）

守りの正しさを左右するので、出典を付ける。公式文書は P1〜P14 を 2026-12-01、P15〜P18 を 2026-12-02 に確認した。「実験」は、手元の開発用DB（PostgreSQL 17）に使い捨てのDBとロールを作って確かめ、確かめた後に消したもの。

| 番号 | 事実 | 出典 |
| --- | --- | --- |
| P1 | スーパーユーザーと `BYPASSRLS` の役割は行単位のセキュリティを常に素通りし、表の所有者もふつうは素通りする | https://www.postgresql.org/docs/17/ddl-rowsecurity.html 「Superusers and roles with the BYPASSRLS attribute always bypass the row security system when accessing a table. Table owners normally bypass row security as well」 |
| P2 | ロールの属性（SUPERUSER・CREATEDB・CREATEROLE・BYPASSRLS・REPLICATION など）は、一員になっても受け継がれない。ただし所属に SET の選択肢があれば `SET ROLE` で使える | https://www.postgresql.org/docs/17/sql-createrole.html の Notes「The role attributes defined here are non-inheritable … if the membership grant has the SET option the member role would be able to SET ROLE」 |
| P3 | 関数の EXECUTE と、DBの CONNECT・TEMPORARY は、既定で `PUBLIC` に与えられる。表・列・順序・スキーマには既定で何も与えられない | https://www.postgresql.org/docs/17/ddl-priv.html |
| P4 | 既定の権限（`ALTER DEFAULT PRIVILEGES`）を変えられるのは、自分自身と、自分が一員である役割の分だけ | https://www.postgresql.org/docs/17/sql-alterdefaultprivileges.html 「you can change your own default privileges and the defaults of roles that you are a member of」 |
| P5 | `session_replication_role` を変えられるのは、スーパーユーザーと、その設定の SET 権限を与えられた利用者だけ | https://www.postgresql.org/docs/17/runtime-config-client.html |
| P6 | `ALTER TABLE`（`DISABLE TRIGGER` を含む）は表の所有者が使える。スーパーユーザーが要るのは、外部キーなどの内部の制約トリガーを止めるときだけ | https://www.postgresql.org/docs/17/sql-altertable.html |
| P7 | PostgreSQL 15 以降の新しいDBでは、`public` スキーマの CREATE が `PUBLIC` にない。古い版から上げたDBにはある | https://www.postgresql.org/docs/17/ddl-schemas.html 5.10.4・5.10.6 |
| P8 | 列を指定して与えた権限は `has_table_privilege` では見えず、`has_any_column_privilege` で見える。列単位の UPDATE だけで、その列を書き換えられる | 実験（`GRANT UPDATE (note) ON audit` の後、`has_table_privilege(…,'UPDATE')` は f、`has_any_column_privilege(…,'UPDATE')` は t、実際の UPDATE は成功）。関数の説明は https://www.postgresql.org/docs/17/functions-info.html 表9.70 |
| P9 | 外部キーの参照の動作（`ON DELETE CASCADE` など）は、親の行を消した利用者が子の表に DELETE を持たなくても、子の行を消す | 実験（子の表に SELECT・INSERT だけの役割が親の行を消すと、子の行が0件になった。`ON DELETE RESTRICT` では親の削除が拒まれた）。公式文書には権限の扱いの明記を見つけていない。行単位のセキュリティについては P1 のページに「Referential integrity checks … always bypass row security」とある |
| P10 | `pg_read_all_data`・`pg_write_all_data` の一員は、表ごとの権限と関係なく、全表を読める・書ける | https://www.postgresql.org/docs/17/predefined-roles.html |
| P11 | `GENERATED ALWAYS AS IDENTITY` の表には、順序の権限なしで INSERT できる | 実験（順序に何も与えていない役割で INSERT が成功） |
| P12 | 所属の付与には ADMIN・INHERIT・SET の選択肢があり、既定は ADMIN が偽、SET が真、INHERIT は一員になる側の属性に従う | https://www.postgresql.org/docs/17/sql-grant.html |
| P13 | `SECURITY DEFINER` の関数は、`search_path` の最後に `pg_temp` を書いて、一時表による差し替えを防ぐ | https://www.postgresql.org/docs/17/sql-createfunction.html 「Writing SECURITY DEFINER Functions Safely」 |
| P14 | 接続の認証の方式が `trust` の経路では、パスワードがなくても任意の利用者でログインできる | https://www.postgresql.org/docs/17/auth-pg-hba-conf.html |
| P15 | 既定の役割 `pg_database_owner` には、接続しているDBの所有者が暗黙に一員として入る。この所属は `pg_auth_members` に行として現れない。初めは `public` スキーマを `pg_database_owner` が所有する | https://www.postgresql.org/docs/17/predefined-roles.html 「The `pg_database_owner` role has one implicit, situation-dependent member, namely the owner of the current database」「Initially, this role owns the `public` schema」。実験（DBの所有者にした役割は `pg_auth_members` の行が0件、`pg_has_role(…,'pg_database_owner','MEMBER')` は t、`public` の所有者は `pg_database_owner`） |
| P16 | DBの所有者は、DB単位の設定（`ALTER DATABASE … SET` など）を変えられ、別のDBに接続して `DROP DATABASE` を実行できる | https://www.postgresql.org/docs/17/sql-alterdatabase.html 「Only the database owner or a superuser can change the session defaults for a database」、https://www.postgresql.org/docs/17/sql-dropdatabase.html 「It can only be executed by the database owner」 |
| P17 | `pg_has_role(利用者, 役割, 'MEMBER')` は直接・間接の所属を、`'SET'` は `SET ROLE` で切り替えられるかを返す。暗黙の所属（P15）も真になる | https://www.postgresql.org/docs/17/functions-info.html 表9.70。暗黙の所属は実験（P15 と同じ） |
| P18 | `aclexplode` は権限の配列を行に分け、`PUBLIC` への付与を受け手の番号0で表す。権限の配列が NULL（既定のまま）のときは行を返さないので、既定の権限は `acldefault` で補って調べる | https://www.postgresql.org/docs/17/functions-info.html 表9.72。NULL のときの扱いは実験（新しい関数で `aclexplode(proacl)` は0行、`aclexplode(coalesce(proacl, acldefault('f', proowner)))` は `PUBLIC` の EXECUTE を含む2行） |

## 選択肢

1. 今のまま1つの利用者で動かす。アプリの認可とトリガーで守る。
2. 実行用と移行用（所有者）を分け、実行用には表ごとに必要な権限だけを、移行ファイルで明示して与える。破棄は別の役割で行う。
3. 2と同じく分けるが、実行用の権限は `ALTER DEFAULT PRIVILEGES` で「新しい表すべてに SELECT・INSERT・UPDATE・DELETE」を与え、守りたい表だけ取り消す。
4. 2と同じく分けるが、表ごとの権限を移行ファイルではなく、DBの初期化スクリプトでまとめて与える。
5. 所有者も、ログインしない役割（NOLOGIN）にし、移行用のログイン用の利用者から `SET ROLE` で所有者になって移行する。

## 決定

選択肢2を採る。

### 役割（PostgreSQL のロール）

| 役割 | ログイン | 属性 | 持つもの | 使う場面 |
| --- | --- | --- | --- | --- |
| 管理用（環境ごとの既存の管理者。開発用DBとCIの `zero`、クラウドの管理ユーザー） | する | スーパーユーザー、またはクラウドでは CREATEROLE 等 | DBそのもの（DBの所有者） | DBの初期化（下の「初期化」）だけ。アプリ・移行には使わない |
| `zero_owner` | パスワードを受け取ったときだけする | NOSUPERUSER、NOCREATEDB、NOCREATEROLE、NOBYPASSRLS、NOREPLICATION、INHERIT | モジュールのスキーマ、表、索引、関数、移行の履歴表。DBへの CONNECT と CREATE | スキーマの移行（`--migrate`）だけ |
| `zero_app` | しない | NOSUPERUSER、NOCREATEDB、NOCREATEROLE、NOBYPASSRLS、NOREPLICATION、INHERIT | 実行用の権限（表ごとに明示したもの）の受け皿 | ― |
| `zero_app_login` | パスワードを受け取ったときだけする | `zero_app` と同じ | `zero_app` の一員であることだけ。自分では何も所有せず、直接の権限も持たない | アプリの実行 |
| `zero_purge` | しない | `zero_app` と同じ | 破棄用の関数の実行権限と、DBへの CONNECT だけ（本番前に作る） | ― |
| `zero_purge_login` | パスワードを受け取ったときだけする | `zero_app` と同じ | `zero_purge` の一員であることだけ | 破棄の手順（本番前に作る） |
| `zero_backup`（#1643 で追加） | パスワードを受け取ったときだけする | `zero_app` と同じ。ただし **BYPASSRLS**。`default_transaction_read_only = on` | 既定の役割 `pg_read_all_data` の一員であることと、DBへの CONNECT だけ。書き込みと `SECURITY DEFINER` の関数の実行の権限は持たない | バックアップを取るだけ（`docs/specs/db-backup-restore.md` 3.2）。アプリ・移行・復元には使わない |

- 実行用の利用者（`zero_app_login`）は、どの表の所有者でもなく、`zero_owner` の一員でもなく、`BYPASSRLS` を持たない。属性は一員になっても受け継がれない（P2）ので、ログインする利用者そのものに付いていないことを確かめる。
- （#1643 で追加）`zero_backup` だけが `BYPASSRLS` を持つ。行単位のセキュリティが効いたまま写しを取ると、行が黙って欠けるため。守りの本体は、書き込みの権限を1つも持たないこと（`default_transaction_read_only` は接続の側で外せるので、念のための設定）。全医療機関の患者の情報を読める資格情報になるので、アプリの構成に入っていたら起動を止める。
- 所属は `GRANT zero_app TO zero_app_login WITH ADMIN FALSE, INHERIT TRUE, SET FALSE` のように、選択肢をすべて明示して作る（P12）。`zero_purge_login` も同じ。`SET FALSE` にするのは、受け皿の役割に `SET ROLE` で切り替える必要がないため。（ADR-0069 で足した：`zero_owner` を `zero_app` の一員にする。`ADMIN FALSE, INHERIT FALSE, SET TRUE`。医療機関の取り込みで、所有者から弱い役割へ切り替えるためだけに使う。）
- ログインする役割は、パスワードを受け取らなかったときは `NOLOGIN` にする。パスワードを付けないだけでは、認証の方式が `trust` の経路（公式の PostgreSQL のコンテナの中のソケット接続など）からログインできてしまう（P14）。
- 権限は、ログインしない役割（`zero_app`、`zero_purge`）に与え、ログインする利用者はその一員にする。資格情報を入れ替えるとき（NFR-046）や、将来、外部連携やAIの処理を別のプロセスに分けたとき（ADR-0002）に、移行ファイルの権限を書き換えずに、ログインする利用者だけを足し替えられるようにするため。
- 所有者（`zero_owner`）はログインする役割のまま直接使う（選択肢5は採らない。理由は「根拠」）。

### 初期化（ロールの作成とDB単位の設定）

アプリに管理用の手順 `--bootstrap-db` を設け、管理用の接続で次を行う。何度実行しても同じ結果になるように作る。手順の順番とテストでの動かし方は設計メモ 3.2・6.1 に書く。

- 対象のDBの所有者（`pg_database.datdba`）が、ここで作るロール（`zero_owner`、`zero_app`、`zero_app_login`、`zero_backup`、`zero_purge`、`zero_purge_login`）のどれかなら、何も変えずに止める。DBの所有者は `pg_database_owner` の一員として扱われ、DB単位の設定の変更とDBの削除ができる（P15・P16）。マネージドの PostgreSQL では `CREATE DATABASE zero OWNER <アプリの利用者>` がよくある手順なので、ここで気づけるようにする。
- 上のロールがなければ作り、属性を表のとおりにそろえる（既にあれば `ALTER ROLE` で直す）。
- 所属を上のとおりにそろえる。それ以外の所属（`pg_` で始まる既定の役割への所属を含む。`zero_backup` の `pg_read_all_data` だけを除く。#1643）があれば取り除く。
- そのDBで `PUBLIC` の権限を取り消す（`REVOKE ALL ON DATABASE … FROM PUBLIC`、一時表の作成 `TEMPORARY` を含む。P3）。`zero_owner`・`zero_app`（`zero_purge` を作ったら `zero_purge` も。#1643 から `zero_backup` も）に CONNECT、`zero_owner` に CREATE（スキーマを作るため）を与える。TEMPORARY は誰にも与えない。`zero_app`・`zero_purge` には CREATE も与えない。
- `public` スキーマの `PUBLIC` の権限を取り消す（`REVOKE ALL ON SCHEMA public FROM PUBLIC`。新しいDBでは CREATE は既定でないが、古い版から上げたDBに備えて明示する。P7）。
- ログインする利用者のパスワードは、環境変数またはファイルで受け取ったときだけ設定する。平文をサーバーの記録に残さないよう、SCRAM の検証子に変換してから送る（実装で確かめる。できなければ、パスワードの設定はこの手順から外し、運用の手順にする）。

初期化はロールとDB単位の設定だけを扱い、表ごとの権限は扱わない（選択肢4を採らない理由は「根拠」）。

### 表ごとの権限は、その表を作る移行ファイルで与える

- 表・関数を作るモジュールの移行ファイルが、同じ移行の中で `GRANT` を書く（`migrationBuilder.Sql`）。スキーマへの USAGE も、そのスキーマを作る移行で与える。
- 与えてよい権限は、表ごとに必要なものだけにする。目安は次のとおりで、表の性格は設計メモに書く。1つの表が複数の性格を持つときは、すべての性格の禁止を重ねて当てる。

| 表の性格 | `zero_app` に与える権限 | 根拠 |
| --- | --- | --- |
| 監査ログ | INSERT、SELECT だけ | NFR-017 の1 |
| 確定版を持つ表（確定した版だけを入れる表） | INSERT、SELECT だけ | NFR-023 の1 |
| 保存期間のある記録の表 | DELETE と TRUNCATE を与えない | NFR-034 の2 |
| 移行の履歴表 `__ef_migrations_history` | 何も与えない | ― |
| 基盤の識別情報 `platform.instance`（移行で1行を入れる） | SELECT だけ | 今の作り |
| その他の業務の表 | 必要な分（SELECT、INSERT、UPDATE、DELETE から選ぶ） | ― |

- TRUNCATE、REFERENCES、TRIGGER、MAINTAIN は、どの表にも `zero_app` に与えない。
- 列を指定した権限（`GRANT UPDATE (列) ON …`）は使わない。表単位の権限の確かめをすり抜けるため（P8）。
- 「表」には、ふつうの表・パーティションの親と子・ビュー・具体化ビュー・外部表を含む。ビューは所有者の権限で元の表を読み書きするので、`zero_app` にビューの書き込みの権限（INSERT・UPDATE・DELETE）を与えない。ビューを作るときは `security_invoker = true`（呼び出した利用者の権限で元の表を読む設定）を付ける。パーティションの子は直接読み書きできるので、親と同じ権限の一覧を子にも当てる。
- 順序（シーケンス）には `zero_app` に何も与えない。連番は `identity` 列で作り、順序の権限なしで挿入できる（P11）。`setval` で番号を戻す経路も閉じる。
- スキーマの CREATE は `zero_app` に与えない。`public` スキーマには何も置かず、`zero_app` に権限を与えない。

#### 外部キーの削除・更新の動作

`zero_app` が DELETE・UPDATE を持つ表の行を消すと、外部キーの参照の動作によって、`zero_app` が DELETE を持たない表の行が消えたり書き換わったりする（P9）。EF Core は必須の参照の既定を連鎖削除（Cascade）にするので、何もしないとこの形が生まれる。そこで次のように決める。

- 監査ログ・確定版・保存期間ありの性格を持つ表を子とする外部キー（その表から出る参照）は、`ON DELETE` と `ON UPDATE` を `NO ACTION` か `RESTRICT` にする。`CASCADE`・`SET NULL`・`SET DEFAULT` は使わない。EF Core では `OnDelete(DeleteBehavior.Restrict)` を明示する。
- これらの表を親とする外部キー（その表を指す参照）も同じにする（確定版を消すことはないが、所有者の移行や破棄の関数が親として消したときに、連鎖で他の記録が消えないように）。
- 試験で `pg_constraint` の `confdeltype`・`confupdtype` を調べ、上の外部キーに連鎖・NULL化・既定値化がないことを確かめる。

#### 確定版の守り方

確定版の守り方（NFR-023 の1）は、T-04（記録の状態と版）で次のどちらかに決める。どちらでも、確定版の更新・削除が拒まれることを試験で確かめる。

- (a) 確定版だけを入れる表を分け、`zero_app` には INSERT・SELECT だけを与える。表の権限と外部キーの動作で守れる。
- (b) 下書きと確定版を同じ表に置き、行の状態で更新の可否を分ける。表の権限だけでは守れないので、`zero_owner` が持つトリガー（または行単位のセキュリティの規則）で、確定した行の UPDATE・DELETE を拒む。実行用の利用者はトリガーを外せない（所有者でない（P6）。`session_replication_role` も変えられない（P5））。外部キーの連鎖で行が変わる経路にもトリガーが効くことを試験で確かめる。

この設計の立場では (a) を勧める（権限の一覧と外部キーの試験だけで守りを確かめられるため）。

#### その他

- `ALTER DEFAULT PRIVILEGES` で表の権限を一括して与えることはしない（選択肢3を採らない）。関数については、基盤モジュール（Platform）の移行で `ALTER DEFAULT PRIVILEGES FOR ROLE zero_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC` を一度だけ行い、関数の実行権限も明示して与えたものだけにする（既定では全員に与えられるため。P3）。これは `zero_owner` として動く移行の中で行う（P4）。
- 移行は必ず `zero_owner` として動かす。`--migrate` は、接続した利用者が `zero_owner` であることを確かめてから移行し、違えば止まる（スーパーユーザーで移行すると、表の所有者がスーパーユーザーになり、この分け方が崩れるため）。

### 移行ファイルで確定版・監査ログを書き換えない

移行は `zero_owner` として動き、すべての表に全権限を持つ。レビューを通った移行ファイルは普段から流れる経路なので、ここで確定した記録が版を増やさず・訂正の理由も訂正者も残さずに変わることを、決まりとして閉じる。

- 移行ファイルは、監査ログ・確定版の性格を持つ表の既存の行を UPDATE・DELETE しない。既存の値が変わりうる列の型の変更（桁や小数点以下の桁を減らす、単位の換算を伴う作り直しなど）と、列の削除・表の削除もしない。
- どうしても要る場合は、既存の行を残したまま新しい版として追加する形にし、そのチケットをリスクAとして、オーナーの判断待ちにする。
- レビュー担当は、性格を付けた表に触れる移行を、この観点で読む（権限の一覧の変更と同じ扱い）。
- 確定版の改変検出（NFR-029、T-25）ができた段階で、移行の後にその検出が通ることを試験に加える。

### データの破棄（NFR-063 の2）

- 破棄は、所有者が持つ `SECURITY DEFINER` の関数（作った役割の権限で動く関数）として各モジュールの移行で作る。関数の中で、保存期間が過ぎていること（NFR-034）などの条件を確かめ、破棄の記録を残す。関数には `SET search_path = pg_catalog, <モジュールのスキーマ>, pg_temp` を付ける（P13）。
- その関数の実行権限は、`REVOKE EXECUTE ON FUNCTION … FROM PUBLIC` を明示したうえで、`zero_purge` にだけ与える。`zero_app` には与えず、`zero_app` に保存期間のある表の DELETE も与えない。
- 破棄は、アプリの通常の実行とは別の手順（別の起動引数）で、`zero_purge_login` の資格情報を使って行う。この資格情報は、アプリの実行用のコンテナには渡さない。
- 作るのは本番前（NFR-063 の段階）。いまはロールの名前と、実行用の利用者に破棄の権限がないことの試験だけを決める。破棄の関数は所有者の権限で動くため、行単位のセキュリティを素通りする。医療機関の範囲は関数の引数で明示して受け取り、関数の中で絞る（T-01 の方式に合わせる）。（補足：T-01 の ADR-0015 で所有者にも FORCE を効かせると決めたので、素通りはしない。関数は引数の医療機関を `set_config('zero.tenant_id', …, true)` で設定してから表に触る。`docs/specs/tenant-isolation.md` 3.4節）

### アプリの起動時の確かめ

アプリは通常の起動（`--migrate`・`--bootstrap-db` 以外）で、DBに接続して次を確かめ、どれかに当たれば起動を止める。開発・テストでも同じにする。条件の正本はこの節で、設計メモ（5節・6.2）はここを指す。

1. 属性：接続した利用者か `zero_app` が、スーパーユーザー、`BYPASSRLS`、CREATEROLE、CREATEDB、REPLICATION のどれかを持つ。
2. 所属：`pg_roles` のうち `pg_has_role(current_user, oid, 'MEMBER')` が真になる役割の集合（自分自身を除く）が、`{zero_app}` と一致しない。`zero_owner`、`pg_write_all_data`・`pg_read_all_data` などの既定の役割（P10）、DBの所有者の暗黙の所属 `pg_database_owner`（P15）が含まれれば止まる。`pg_auth_members` を再帰でたどる方法は使わない（暗黙の所属が見えないため。P15・P17）。
3. 切り替え：自分自身以外に、`pg_has_role(current_user, oid, 'SET')` が真になる役割がある（`zero_app` への所属が `SET TRUE` で作り直された場合など。P2・P12）。
4. DBの所有者：接続したDBの所有者（`pg_database.datdba`）が、接続した利用者か、2の集合に入る役割である（P16。2と重ねて確かめる）。
5. 所有：接続したDBの中に、接続した利用者か `zero_app` が所有するもの（スキーマ、表・順序・ビューなど、関数、型）がある。
6. 直接の付与：対象のスキーマ（モジュールのスキーマと `public`）と、その中の表・列・順序・関数について、接続した利用者への直接の付与か、`PUBLIC` への付与がある。DBへの CREATE・TEMPORARY を接続した利用者が持つ。付与は `aclexplode` で調べ、権限の配列が NULL のものは `acldefault` で既定の権限に置き換えて調べる（P3・P18）。

本番では、テスト用のDBでの試験は動かないので、運用で付けてしまった所属・属性・付与は、この確かめだけが止める。そのため、所属は「禁止のものがない」ではなく「許したものだけ」で確かめる。

起動時に確かめないもの：`zero_app` に表ごとに与えた権限が、試験の権限の一覧と一致するか。一覧はテストのコードにあり、アプリに持たせていないため。本番で運用者が `GRANT … TO zero_app` を実行すると、起動は止まらない。そこで、本番の権限は移行ファイル以外で変えないことを運用の決まりにする。一覧をアプリの実行時にも使える形にして起動時に照らすかは、T-02a で決めてよい（設計メモ 7節）。#105 で、照らさず、表の性格によらない禁止だけを6に含めて止めると決めた（設計メモ 7節「決まったこと」）。

また、`Development` と `Testing` 以外の環境では、通常の起動の設定に移行用・管理用の接続文字列が入っていたら起動を止める。

### 接続文字列と資格情報の渡し方

| 接続文字列の名前 | 使う手順 | 利用者 |
| --- | --- | --- |
| `ConnectionStrings:Zero` | 通常の起動 | `zero_app_login` |
| `ConnectionStrings:ZeroMigration` | `--migrate`、開発とテストの起動時の移行（`Database:MigrateOnStartup`） | `zero_owner` |
| `ConnectionStrings:ZeroAdmin` | `--bootstrap-db` | 管理用 |
| `ConnectionStrings:ZeroBackup`（#1643。名前だけを先に決めた） | バックアップのスクリプト（分2で作る）。アプリの構成に入っていたら起動を止める | `zero_backup` |

| 環境 | 渡し方 |
| --- | --- |
| 開発用DB（`deploy/compose.yaml`） | 管理用は今の `zero`／`zero_dev`。`zero_owner`／`zero_owner_dev`、`zero_app_login`／`zero_app_dev` を開発用の値として `appsettings.Development.json` と `compose.yaml` に書く（開発用DBの資格情報なので、CLAUDE.md の例外に当たる）。`compose.yaml` の `app` は、初期化・移行・実行を別のサービスに分け、それぞれに要る接続文字列だけを渡す |
| テスト（`ZERO_TEST_DB`） | `ZERO_TEST_DB` は今と同じく管理用の接続（DBとロールを作れる権限が要る。スーパーユーザーか CREATEDB と CREATEROLE）。テストはDBを作るたびに `--bootstrap-db` と同じ処理を動かし、開発用と同じ値のパスワードで移行用・実行用の接続文字列を組み立てる。アプリ全体を起動するテストは、実行用の利用者で動く |
| CI | `ci.yml` の PostgreSQL のサービスの管理用の利用者 `zero`（パスワード `zero_ci`）は今のまま。CIの設定は変えない |
| 配布用コンテナ | イメージに資格情報を入れない。実行時に、手順ごとに要る接続文字列だけを環境変数（`ConnectionStrings__Zero` など）または秘密情報のファイルで渡す。実行用のコンテナには `ConnectionStrings:Zero` だけを渡す。本番の値はリポジトリに置かない |

ロールはDBサーバー全体で共有される。テストとその接続先のサーバーは使い捨てのものに限り、本物の環境と共有しない（ADR-0009 のとおり）。

### 試験の形

`tests/Zero.Api.Tests/` に、要求IDを付けた試験を置く。試験の一覧は設計メモ `docs/specs/db-roles.md` の 6.2 を正本とし、ここでは形を決める原則だけを書く。

- 権限は、試験のコードに書いた期待の一覧（`DatabasePrivilegeManifest`）と完全に一致することで確かめる。書き忘れ（足りない）も与えすぎも落ちる。一覧にない表ができても落ちる。
- 調べる役割は、`zero_app`、`zero_app_login`、`PUBLIC` の3つ。表単位に加えて、列単位の付与がないことも調べる（P8）。
- 表の性格（監査ログ・確定版・保存期間あり・その他。複数可）ごとの禁止の規則と、「監査ログ・確定版・保存期間あり」として扱う表の名前は、一覧と別のファイル（`DatabasePrivilegeRules`）に置き、関門のファイル（`scripts/protected-paths.regex` に載せるファイル）にする。同じPRで表の性格を「その他」に書き換えて禁止の権限を足すと、一覧と規則が1つのファイルなら両方の試験が通ってしまうため。
- 属性・所属・所有、外部キーの動作、実際の拒否（SQLSTATE 42501 など）、上の「起動時の確かめ」の各条件で起動が止まることを、それぞれ試験にする。

## 根拠

- 選択肢1を採らない：所有者として動くアプリには行単位のセキュリティが効かず（P1）、トリガーや権限による守りもアプリ自身が外せる（P6）。NFR-017 の1・NFR-023 の1・NFR-034 の2 の「DBでも権限がない」を満たせない。
- 選択肢3を採らない：書き忘れたときに与えすぎる側（開いた側）に倒れる。監査ログのように取り消し忘れが重大な表で、取り消しを書き忘れても気づけない。選択肢2は書き忘れると権限が足りずに試験が落ちる（閉じた側に倒れる）。さらに一覧との完全一致の試験で、与えすぎも止める。
- 選択肢4を採らない：表を作る移行と権限が別の場所になり、表を足すたびに2か所を直す必要がある。初期化は表ができる前に動くこともあり、順序に依存する。権限を表の定義と同じ移行に置けば、レビューで一緒に見られ、モジュールの境界（ADR-0002）とも合う。
- 選択肢5を採らない：所有者をログインしない役割にして `SET ROLE` で切り替える形は、接続の再利用時にセッションの状態が初期化されて役割が戻りうる（Npgsql は接続を接続プール（接続を使い回す仕組み）に返すときに状態を初期化する。【要確認：実装で確かめる】）ことへの手当てが要り、構成が複雑になる。所有者の資格情報を持つ者は、どちらの形でも所有者として動けるので、守りの強さは変わらない。構成の単純さ（Notion 10 の優先順位）を取る。
- 実行用だけ「ログインしない役割＋ログインする利用者」に分けるのは、移行ファイルに書く名前（`zero_app`）を固定したまま、資格情報の入れ替え（NFR-046）や、将来の別プロセスの利用者の追加ができるようにするため。
- 破棄を `SECURITY DEFINER` の関数にするのは、DELETE の権限そのものを誰にも配らずに済み、保存期間の確かめをDBの中で強制できるため（NFR-034 の3：一部の不適切な破棄で他の情報が読めなくなることを防ぐ）。
- 外部キーの動作と列単位の権限を決めに入れるのは、表単位の権限の一覧だけでは、別の書き方で同じ守りを素通りできるため（P8・P9。`docs/process/lessons.md` の「別の書き方で素通りしないか」）。
- 起動時の確かめは、設定の誤り（実行用の接続文字列に管理用の値を入れる、運用で既定の役割を付ける、アプリの利用者をDBの所有者にする）で、ここで決めた守りが黙って外れることを防ぐため。所属を `pg_has_role` で調べるのは、DBの所有者の暗黙の所属（P15）を見落とさないため。アプリの利用者がDBの所有者だと、資格情報が漏れたときに、DB単位の設定を戻され、`DROP DATABASE` で診療録ごと消されうる（P16）。
- DBの所有者を、ここで作るロール（`zero_owner` を含む）のどれにもしないのは、DBの所有者はDB単位の設定の変更やDBの削除ができ（P16）、移行にも実行にもそれが要らないため。DBの所有者は管理用のままにする。
- マネージドのPostgreSQL（Notion 02・04 の「パブリッククラウドのマネージドサービスで動く構成」）でも、管理ユーザーはスーパーユーザーでないことが多い。初期化は CREATEROLE とDBの所有者の権限の範囲で動くように作る。

## 影響

- 実装のチケット（設計メモ `docs/specs/db-roles.md` の分割案）を、T-10（医療機関による分離）と T-14（監査ログ）より先に済ませる。
- `Zero.Api` の起動引数に `--bootstrap-db` が増え、接続文字列が3つになる。モジュールの `MigrateAsync` は、移行用の接続で動く。
- 新しい表を足すPRは、同じ移行に `GRANT` を書き、試験の権限の一覧にも行を足す。レビュー担当は、一覧の変更を権限の変更として読む。監査ログ・確定版・保存期間ありの性格を持つ表を足すPRは、関門のファイル（`DatabasePrivilegeRules`）も変えるので `gate-change-approved` が要る。
- 外部キーを持つ表を足すPRと、性格を付けた表に触れる移行は、上の「外部キーの削除・更新の動作」「移行ファイルで確定版・監査ログを書き換えない」に従う。
- `deploy/compose.yaml` の変更は関門のファイルの変更になる（基盤担当が行い、`gate-change-approved` が要る）。
- 今の開発用DB（ボリューム `zero-db`）の `platform` スキーマと表はスーパーユーザーの `zero` が持っている。切り替えのときは、開発用DBのボリュームを作り直す（中身は架空のデータだけで、移行で作り直せる）。`--migrate` は、モジュールのスキーマの所有者が `zero_owner` でないことを見つけたら、作り直しを促す記録を出して止まる。
- `ZERO_TEST_DB` の利用者に CREATEROLE（またはスーパーユーザー）が要る。手元の開発用DBとCIの `zero` はスーパーユーザーなので、今の設定のままで足りる。
- T-01（医療機関ごとの分離）は、行単位のセキュリティの規則を `zero_app` に対して書く。所有者（`zero_owner`）に `FORCE ROW LEVEL SECURITY` を効かせるかは T-01 で決める（移行では全行を扱うことがあるため）。（補足：ADR-0015 で効かせると決めた。ポリシーは役割を限らずに書き、所有者にも実行用の利用者にも同じ条件が効く）
- T-03（監査ログのトランザクション）と T-04（記録の状態と版）は、ここで決めた権限の目安を前提にする。

## 見直す条件

- 外部連携・AI・ファイルの取込を別のプロセスに分けたとき（その処理用のログインしない役割を足す）。AIの処理の役割には、確定版の表への INSERT を与えない（AIの出力は下書きの表にだけ書け、医師の確定を経ないと確定版にならない）。
- 研究・品質評価のための読み取りを作るとき。診療用の `zero_app` を使い回さず、別の役割にする（診療目的と二次利用の区別をDBの側でも保つ）。
- マネージドのPostgreSQLで、初期化の操作（ロールの作成、`PUBLIC` の権限の取り消し、既定の役割の所属の取り除き）が許されないことが分かったとき。
- 資格情報の管理を、パスワードから別の方式（クラウドの認証基盤との連携など）に変えるとき。
