# 設計メモ：監査ログの書き込みとハッシュ値の連鎖

- チケット：#80（T-03）
- 判断の記録：ADR-0012（このメモは、その決定を実装できる細かさに落としたもの）
- 状態：提案（3者レビュー待ち）
- 前提にするもの：#79（T-02、DBの利用者の分け方）、#78（T-01、モジュールの一覧と医療機関ごとの分離）。どちらも並行して書かれている。名前や権限の細部が食い違ったら、先に取り込まれた方に合わせて、このメモを直す

## 1. 目的と関連する要求

| 要求 | このメモで決めること |
| --- | --- |
| NFR-016 の3 | 監査の記録に失敗したら操作を完了しない方式（同じトランザクション） |
| NFR-016 の2、REQ-702、REQ-704 | 閲覧も書き込みも同じ扱いにすること（ADR-0012 の2） |
| NFR-017 の1・3・4 | 監査ログの連鎖、検証、(a) の限界の明記 |
| NFR-018 の1・2 | 監査の時刻をDBの時計で付け、タイムゾーンつきで保存する |
| NFR-029 の1〜4 | 確定記録の版（T-25）が同じ共通方式に従うための口 |
| NFR-054 | 閲覧の記録に失敗したときの扱いとの関係（ADR-0012 の2） |

用語：

- 連鎖：ある記録のハッシュ値に、1つ前の記録のハッシュ値を含めてつないだ並び。途中を消したり変えたりすると、そこから先のつながりが合わなくなる。
- 要約値（チェックポイント）：連鎖のある時点の「番号とハッシュ値」の組。その時点までの連鎖全体を代表する。
- 作業の単位：1つのリクエストの中で、複数のモジュールが同じDB接続とトランザクションを使うための入れ物。

## 2. モジュールと責任

モジュールの名前は #78 の一覧に合わせる。ここでは仮に次の名前で書く。

| 部品 | 種類 | 責任 | 持つ表 |
| --- | --- | --- | --- |
| 作業の単位 | 表を持たない共通部品（置き場所は #78 で決める） | リクエストごとに1つのDB接続とトランザクションを開き、各モジュールの DbContext に使わせる。行単位のセキュリティのための「いまの医療機関」を、このトランザクションで設定する（#78）。コミットの直前に、登録された処理（監査の書き出し）を呼ぶ | なし |
| 連鎖の共通部品 | 表を持たない共通部品 | 決まった並べ方（3.2節）とハッシュ値の計算、連鎖の末尾の取得（ロックつき）、検証、要約値の形 | なし |
| 監査のモジュール（`Zero.Modules.Audit`、スキーマ `audit`） | モジュール | 監査の記録を受け取る公開メソッド、監査の連鎖、要約値、検証、検索（T-14） | `audit.audit_entry`、`audit.chain_checkpoint` |
| 記録のモジュール（M3、名前は T-04） | モジュール | 確定記録の版の連鎖（T-25） | 自分のスキーマに、同じ形の連鎖の表と要約値の表 |
| 業務のモジュール（患者など） | モジュール | 業務の書き込みと、監査の記録の依頼 | 自分の表だけ。監査の表には直接書かない |

連鎖の表を各モジュールが自分のスキーマに持つのは、検証で記録の内容を読み直す必要があり、他のモジュールの表を読むことになる配置を避けるため（ADR-0002）。

## 3. データモデル

### 3.1 監査の記録 `audit.audit_entry`

| 列 | 型（DB） | 型（C#） | 制約 | 説明 |
| --- | --- | --- | --- | --- |
| `tenant_id` | uuid | `TenantId`（#78） | NOT NULL | 医療機関。行単位のセキュリティの対象 |
| `chain_seq` | bigint | `ChainSequence` | NOT NULL、CHECK (`chain_seq >= 1`) | 医療機関ごとの連鎖の番号。1から連続 |
| `entry_id` | uuid | `AuditEntryId` | NOT NULL、UNIQUE | 記録のID（外から指すとき用） |
| `occurred_at` | timestamptz | `DateTimeOffset` | NOT NULL | DBの時計（`clock_timestamp()`）で付ける（NFR-018 の1・2）。マイクロ秒の精度 |
| `actor_kind` | text | `AuditActorKind` | NOT NULL、CHECK（`staff`・`system`・`emergency`） | 操作した者の種類 |
| `actor_user_id` | uuid | `UserId?` | `actor_kind = 'staff'` か `'emergency'` なら NOT NULL | 操作した利用者 |
| `action` | text | `AuditAction` | NOT NULL、CHECK（一覧は T-14 で決める） | 操作の種類。安定した英字の符号（例：`patient.viewed`）。数値にしない（並べ替えで意味が変わらないように） |
| `outcome` | text | `AuditOutcome` | NOT NULL、CHECK（`succeeded`・`denied`・`failed`） | 成否（REQ-704 の1） |
| `patient_id` | uuid | `PatientId?` | ― | 対象の患者 |
| `target_type` | text | `AuditTargetType?` | `target_id` と同時に NULL か非NULL | 対象の記録の種類 |
| `target_id` | uuid | `AuditTargetId?` | ― | 対象の記録のID |
| `purpose` | text | `OutputPurpose?` | CHECK（符号の一覧は T-14） | 出力の目的（REQ-704 の5） |
| `client_address` | inet | `IPAddress?` | ― | 接続元（NFR-016 の1） |
| `correlation_id` | uuid | `CorrelationId` | NOT NULL | アプリのログとの突き合わせ用 |
| `format_version` | smallint | `ChainFormatVersion` | NOT NULL、CHECK (`format_version = 1`) | 並べ方の版 |
| `prev_hash` | bytea | `ChainHash` | NOT NULL、CHECK (`octet_length(prev_hash) = 32`)、CHECK (`chain_seq > 1 OR prev_hash = '\x00…00'`（32バイトの0）) | 前の記録のハッシュ値。1番目は32バイトの0 |
| `entry_hash` | bytea | `ChainHash` | NOT NULL、CHECK (`octet_length(entry_hash) = 32`) | この記録のハッシュ値 |

- 主キー：(`tenant_id`, `chain_seq`)。同じ番号が2つできないことをDBで守る。
- 記録の本文・検査値・氏名などの中身は入れない（REQ-704 の2）。自由記述の列（jsonb など）も置かない。項目を足すときは移行で列を足し、`format_version` を上げる。
- アプリの実行用の DB 利用者には INSERT と SELECT だけを与える（NFR-017 の1。与え方は #79）。

### 3.2 決まった並べ方（ハッシュ値を計算するバイト列）

`entry_hash = SHA-256(並べたバイト列)`。並べ方は連鎖の共通部品に1か所だけ書く。

1. 先頭に固定の文字列 `ZERO-CHAIN`（ASCII）と、`format_version`（2バイト、ビッグエンディアン）
2. 連鎖の種類の符号（例：`audit`、`record_version`）
3. `tenant_id`、`chain_seq`、`prev_hash`
4. 連鎖の種類ごとに決めた順の項目（監査なら 3.1 の表の `occurred_at` から `correlation_id` まで、表の順）

各項目の書き方：

- どの項目も「4バイトの長さ（ビッグエンディアン）＋中身」で書く。NULL は長さ `0xFFFFFFFF` で中身なし。長さを付けるのは、項目の境目をずらした別の内容が同じバイト列にならないようにするため。
- 文字列：UTF-8。正規化（NFC）を済ませた値だけを受け取る（境界で検証する）。
- uuid：RFC 4122 のバイト順の16バイト。.NET の `Guid.ToByteArray()` は先頭の3つの部分を逆順にするので使わず、`Guid.TryWriteBytes(span, bigEndian: true, out _)` を使う。
- 時刻：協定世界時の1970年1月1日からのマイクロ秒を、8バイトの符号つき整数（ビッグエンディアン）で。.NET の `DateTimeOffset` は100ナノ秒の精度を持つので、DBから読んだ値（マイクロ秒）を使い、アプリで作った時刻をそのまま使わない。
- 整数：ビッグエンディアンの固定長。
- `inet`：PostgreSQL が返す文字列の表現ではなく、アドレスのバイト列（IPv4 は4バイト、IPv6 は16バイト）。
- 列挙の値：3.1 の英字の符号の文字列。

### 3.3 要約値 `audit.chain_checkpoint`

| 列 | 型 | 制約 | 説明 |
| --- | --- | --- | --- |
| `tenant_id` | uuid | NOT NULL | 医療機関 |
| `chain_kind` | text | NOT NULL、CHECK（`audit`） | 連鎖の種類。記録のモジュールの表では `record_version` |
| `chain_seq` | bigint | NOT NULL、CHECK (`chain_seq >= 1`) | 要約した時点の番号 |
| `entry_hash` | bytea | NOT NULL、CHECK (`octet_length = 32`) | その番号の記録のハッシュ値 |
| `created_at` | timestamptz | NOT NULL | DBの時計 |
| `format_version` | smallint | NOT NULL | 3.2 の版 |

- 主キー：(`tenant_id`, `chain_kind`, `chain_seq`)。実行用の DB 利用者には INSERT と SELECT だけを与える。
- 作る時機：定期（既定1時間ごと。医療機関の設定ではなくシステムの設定）と、検証を実行したとき。
- 書き出すときの形（(a) の表と (b) の保管先で同じ）は、次の項目を持つ1行の JSON とする。`{"v":1,"tenant":"<uuid>","kind":"audit","seq":<整数>,"hash":"<16進64桁>","at":"<ISO 8601、UTC>"}`。

### 3.4 医療機関に属さない出来事

存在しない利用者名でのログイン失敗のように、医療機関が決まらない出来事の記録先は未決（9節）。医療機関IDの非NULL（NFR-015 の3）は崩さない。

## 4. 書き込みの手順

1つのリクエストの中で、次の順に行う。

1. 作業の単位が接続を開き、トランザクションを始める（分離水準は READ COMMITTED）。いまの医療機関を設定する（#78）。
2. 業務のモジュールが自分の表に書く（`SaveChanges`）。監査の記録は、監査のモジュールの公開メソッドで「依頼」として積むだけで、まだ書かない。閲覧のときは、ここで患者情報を読む。
3. コミットの直前に、作業の単位が監査のモジュールを呼ぶ。監査のモジュールは：
   1. `SELECT pg_advisory_xact_lock(<連鎖の種類の定数>, <医療機関IDから計算した32ビットの値>)` を1つの文として実行する。
   2. 次の別の文で、その医療機関の連鎖の末尾（最大の `chain_seq` と `entry_hash`）と `clock_timestamp()` を読む。
   3. 積まれた記録を順に、番号を1つずつ進め、3.2 のハッシュ値を計算して INSERT する。
4. コミットする。成功したら応答を返す。閲覧の応答も、コミットの成功の後に返す。

注意：

- 3.1 と 3.2 を1つの文にしない。READ COMMITTED では文の始めに見える範囲が決まるので、ロックを待っている間に他がコミットした末尾が見えず、同じ番号を振ってしまう（そのときは主キーの一意制約で失敗する）。
- REPEATABLE READ 以上の分離水準ではトランザクションの始めに見える範囲が決まるので、同じ理由で失敗しうる。分離水準を上げる処理は作らない（ADR-0012 の影響）。
- ロックのキーは32ビットに縮めるので、別の医療機関と同じ値になることがある。そのときは余分に待つだけで、正しさは主キーで守られる。
- 監査の連鎖のロックを取った後に、ほかのロックを取らない（業務の書き込みは 2 で済ませておく）。これでデッドロックの輪ができない。
- 失敗・拒否の記録（ADR-0012 の1）は、業務のトランザクションを取り消した後、新しいトランザクションで 3〜4 を行う。

## 5. 公開する型とメソッド（概略）

名前は T-14 の実装で詰める。ここでは形だけ決める。

```csharp
// 作業の単位（共通部品）
public interface IUnitOfWork
{
    DbConnection Connection { get; }
    DbTransaction Transaction { get; }
    void OnBeforeCommit(Func<CancellationToken, Task> step); // 監査のモジュールが登録する
    Task CommitAsync(CancellationToken ct);
}

// 監査のモジュールの公開入口
public interface IAuditRecorder
{
    // コミット直前にまとめて書く。ここでは積むだけ
    void Record(AuditEvent auditEvent);
    // 取り消した後に、失敗・拒否を別のトランザクションで書く
    Task RecordFailureAsync(AuditEvent auditEvent, CancellationToken ct);
}

// 連鎖の共通部品
public static class HashChain
{
    public static ChainHash ComputeEntryHash(ChainKind kind, TenantId tenant, ChainSequence seq,
        ChainHash previous, ChainFormatVersion version, IReadOnlyList<ChainField> fields);
    public static Task<ChainHead> LockAndReadHeadAsync(IUnitOfWork uow, ChainKind kind, TenantId tenant,
        string headQuerySql, CancellationToken ct);
    public static ChainVerificationResult Verify(IEnumerable<ChainRecord> records,
        IReadOnlyList<ChainCheckpoint> checkpoints);
}
```

- `AuditEvent` は 3.1 の項目のうち、DBが付けるもの（番号・時刻・ハッシュ値）を除いたもの。患者ID・対象のIDは専用の型で受け取り、素の `Guid` や `string` を受け取らない。
- 検証の結果 `ChainVerificationResult` は、異常の一覧（番号と種類：`content_mismatch`・`gap`・`link_mismatch`・`shorter_than_checkpoint`・`checkpoint_mismatch`）を返す。
- 検証の実行と結果は、監査の記録（`action = audit.chain_verified`、異常の件数は `outcome` と対象のIDで表す）として残す（NFR-029 の3と同じ扱い）。
- 検証のAPI（画面から実行する口）と、その認可（NFR-017 の2）は T-14 で決める。

## 6. (b) へ広げる口

```csharp
public interface IChainCheckpointSink
{
    Task WriteAsync(ChainCheckpoint checkpoint, CancellationToken ct);
    IAsyncEnumerable<ChainCheckpoint> ReadAsync(TenantId tenant, ChainKind kind, CancellationToken ct);
}
```

- (a)：`chain_checkpoint` の表に書く実装だけを持つ。
- (b)（M4、NFR-040 と合わせる）：書き換えられない保管先（WORM）に 3.3 の JSON の行を書く実装を足す。書き出しはアプリ本体と別の処理で行い、その処理は DB を読み取りだけの利用者で読み、保管先への書き込みの資格情報はアプリ本体に渡さない（隔離の方針。ADR-0002 の最後の項）。
- 検証は、(b) では書き出した要約値とも突き合わせる。DBの要約値と書き出した要約値が食い違えば `checkpoint_mismatch` を出す。
- (b) でも、最後に書き出してから後の改ざんは、次の書き出しまで検出できない。書き出しの間隔が検出の遅れの上限になることを、(b) の設計で文書にする。

## 7. 失敗したときの扱い

| 場面 | 扱い |
| --- | --- |
| 監査の INSERT が失敗（権限、制約、DBの障害） | トランザクション全体を取り消す。業務の書き込みも残らない。応答は 503（一時的な障害）。閲覧なら患者情報を返さない |
| 連鎖の番号の一意制約違反 | 4節の手順の誤りか、分離水準の誤り。取り消して 500。自動の再試行はしない（不具合を隠さないため） |
| ロックの待ちが長い | DBの `lock_timeout` を作業の単位で設定し（値は T-14 で決める）、超えたら取り消して 503 |
| コミットの失敗 | 取り消したものとして扱う。応答は 503 |
| 失敗・拒否の記録自体の失敗 | 応答は変えない（もともと失敗）。アプリのログに相関IDと「監査の書き込みに失敗」だけを出す。患者IDは出さない |
| 二重送信 | 二重の業務の書き込みを防ぐのは業務のモジュールの責任（冪等キーなど）。監査は届いた操作ごとに記録する |
| 検証で異常を見つけた | 異常の一覧を返し、検証の実行を監査に残す。自動で直さない（原状回復は運用の手順。NFR-029 のガイドラインの「原状回復の手順」は M4 の復旧手順で扱う） |

## 8. テストの方針

DBの要るテストは、テストごとの使い捨てのDB（`tests/Zero.Api.Tests/TestDatabase.cs`）で行う。壊す操作は、アプリの実行用の DB 利用者ではなく、所有者の利用者（#79 で決める移行用の利用者。テストでは使い捨てのDBの作成者）で直接 SQL を流す。テストの名前の先頭に、確かめる受入条件の番号を付ける。

### 8.1 改ざんの検出（NFR-017 の3。T-25 では NFR-029 の2に読み替えて同じ形を使う）

前準備：1つの医療機関に5件の監査の記録を、アプリの公開メソッドで作る。要約値を、5番の時点で1つ作る。

| テストの名前（例） | 壊し方 | 期待する検証の結果 |
| --- | --- | --- |
| `Nfr017_3_Untouched_chain_verifies_without_anomalies` | 壊さない（対照） | 異常なし |
| `Nfr017_3_Rewriting_only_the_content_is_detected` | 3番の `action` だけを UPDATE（ハッシュ値はそのまま） | 3番の `content_mismatch` |
| `Nfr017_3_Deleting_one_entry_is_detected` | 3番を DELETE | 3番の `gap` と、4番の `link_mismatch` |
| `Nfr017_3_Deleting_the_tail_is_detected_by_checkpoint` | 5番を DELETE | `shorter_than_checkpoint` |
| `Nfr017_3_Moving_an_entry_to_another_tenant_is_detected` | 3番の `tenant_id` を別の医療機関に UPDATE | 元の医療機関で3番の `gap` と4番の `link_mismatch`（医療機関IDがハッシュ値に入るので、移した先で検証しても `content_mismatch`） |
| `Nfr017_3_Swapping_two_entries_is_detected` | 2番と3番の内容を入れ替える | 2番と3番の `content_mismatch` |
| `Nfr017_4_Rewriting_content_hashes_and_checkpoints_together_is_out_of_scope_in_option_a` | 3番の内容を変え、3〜5番のハッシュ値と要約値を計算し直して書き直す | (a) では異常なし。この試験は「(a) では DB管理者の改ざんを検出しない」限界を示すもので、(b) を入れたら書き出した要約値で `checkpoint_mismatch` を検出する試験に書き換える |

### 8.2 トランザクション（NFR-016 の3）

- `Nfr016_3_Business_write_is_rolled_back_when_audit_write_fails`：使い捨てのDBで実行用の利用者から `audit.audit_entry` への INSERT の権限を外し、業務の書き込みのAPIを呼ぶ。応答が失敗で、業務の表に行が増えていないこと。
- `Nfr016_3_Patient_data_is_not_returned_when_view_audit_fails`：同じ条件で閲覧のAPIを呼び、応答に患者情報が含まれないこと。
- `Nfr016_3_Denied_operation_is_recorded_after_rollback`：認可で拒まれた操作が、`outcome = denied` で記録に残ること。

### 8.3 連鎖の順序と並行

- `Chain_assigns_consecutive_numbers_under_concurrent_writes`：同じ医療機関で20本のトランザクションを同時に走らせ、番号が1〜20で欠けも重なりもなく、検証が通ること。
- `Chains_of_two_tenants_are_numbered_independently`：2つの医療機関の連鎖が、それぞれ1から始まり、互いに混ざらないこと。
- `Rolled_back_business_transaction_leaves_no_gap_in_chain`：業務の側で取り消したトランザクションが、欠番を作らないこと。

### 8.4 並べ方の固定

- `Chain_encoding_matches_fixed_test_vector`：架空の値で作った記録のハッシュ値が、テストに書いた固定の値と一致すること。並べ方をうっかり変えると落ちる（変えるときは `format_version` を上げる）。uuid のバイト順と時刻のマイクロ秒の扱いを含む値を使う。

### 8.5 権限（#79 と合わせる）

- 実行用の利用者が `audit.audit_entry` と `audit.chain_checkpoint` を UPDATE・DELETE・TRUNCATE できないこと（NFR-017 の1）。試験の形は #79 に従う。

## 9. 未決事項

| 事項 | 扱い |
| --- | --- |
| 医療機関が決まらない出来事（存在しない利用者名でのログイン失敗など）の記録先 | T-11（認証）と #78 で、ログインのときに医療機関をどう決めるかと合わせて決める。医療機関IDの非NULLは崩さない |
| 作業の単位と連鎖の共通部品の置き場所（プロジェクト名） | #78 のモジュールの一覧に合わせる |
| 監査ログの保存期間と、古い記録を消すときの連鎖の扱い（要約値を新しい起点にするなど） | 保存期間（R-01、NFR-034）が決まってから、ADR-0012 を見直す |
| 操作の種類の符号の一覧、出力の目的の符号 | T-14（#86） |
| 確定記録の版の連鎖に入れる項目 | T-04 で版の持ち方と合わせて決め、T-25 で作る |
| (b) の保管先の種類と書き出しの間隔 | #56（OQ-01）の答えと、M4 の NFR-040 の設計で決める |
| `lock_timeout` の値 | T-14 の実装で、架空のデータの負荷で測って決める |

## 10. 後続のチケットへの影響

- #86（T-14）：このメモの 3〜8節に従って監査のモジュールを作る。(a) の範囲であることを利用者向けの文書に書く。
- T-25（M3）：連鎖の共通部品をそのまま使い、記録のモジュールのスキーマに同じ形の連鎖と要約値の表を持つ。8.1 の試験の形を NFR-029 の2で繰り返す。
- #79（T-02）：`audit.audit_entry` と `audit.chain_checkpoint` は、実行用の利用者に INSERT と SELECT だけ。試験での改ざんは所有者の利用者で行う。
- #78（T-01）：「いまの医療機関」の設定を、作業の単位の接続とトランザクションで行う。監査のモジュールの名前とスキーマ（`audit`）を一覧に入れる。
