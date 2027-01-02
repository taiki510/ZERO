# 設計メモ：監査ログの書き込みとハッシュ値の連鎖

- チケット：#80（T-03）
- 判断の記録：ADR-0012（このメモは、その決定を実装できる細かさに落としたもの）
- 状態：提案（3者レビューの要修正と再レビューの指摘を受けて改訂。指摘：PR #96 のコメント）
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
| NFR-045 | 閲覧の fail-closed の害を抑える停止時の写しを、実患者使用前の関門の条件にする前提（判断待ち #101） |
| NFR-005 | ログインの失敗の繰り返しを、閲覧の連鎖と分けて記録する（3.1 の `chain_kind`） |

用語：

- 連鎖：ある記録のハッシュ値に、1つ前の記録のハッシュ値を含めてつないだ並び。途中を消したり変えたりすると、そこから先のつながりが合わなくなる。
- 要約値（チェックポイント）：連鎖のある時点の「番号とハッシュ値」の組。その時点までの連鎖全体を代表する。
- 作業の単位：1つのリクエストの中で、複数のモジュールが同じDB接続とトランザクションを使うための入れ物。

## 2. モジュールと責任

モジュールの名前は #78 の一覧に合わせる。ここでは仮に次の名前で書く。

| 部品 | 種類 | 責任 | 持つ表 |
| --- | --- | --- | --- |
| 作業の単位 | 表を持たない共通部品（`Zero.Kernel`。ADR-0016） | リクエストごとに1つのDB接続とトランザクションを開き、各モジュールの DbContext に使わせる。行単位のセキュリティのための「いまの医療機関」を、このトランザクション限りの設定（`SET LOCAL` か `set_config(..., true)`）で設定する（#78）。接続を使い回しても次の要求に引き継がれない。コミットの直前に、登録された処理（監査の書き出し）を呼ぶ | なし |
| 連鎖の共通部品 | 表を持たない共通部品（`Zero.Kernel`。ADR-0016） | 決まった並べ方（3.2節）とハッシュ値の計算、連鎖の末尾の取得（ロックつき）、検証、要約値の形 | なし |
| 監査のモジュール（`Zero.Modules.Audit`、スキーマ `audit`） | モジュール | 監査の記録を受け取る公開メソッド、監査の連鎖（種類 `audit` と `auth`）、要約値、検証、検索（T-14） | `audit.audit_entry`、`audit.chain_checkpoint` |
| 記録のモジュール（M3、名前は T-04） | モジュール | 確定記録の版の連鎖（T-25） | 自分のスキーマに、同じ形の連鎖の表と要約値の表 |
| 業務のモジュール（患者など） | モジュール | 業務の書き込みと、監査の記録の依頼 | 自分の表だけ。監査の表には直接書かない |

連鎖の表を各モジュールが自分のスキーマに持つのは、検証で記録の内容を読み直す必要があり、他のモジュールの表を読むことになる配置を避けるため（ADR-0002）。

## 3. データモデル

### 3.1 監査の記録 `audit.audit_entry`

| 列 | 型（DB） | 型（C#） | 制約 | 説明 |
| --- | --- | --- | --- | --- |
| `tenant_id` | uuid | `TenantId`（#78） | NOT NULL | 医療機関。行単位のセキュリティの対象 |
| `chain_kind` | text | `ChainKind` | NOT NULL、CHECK（`audit`・`auth`） | 連鎖の種類。認証前に誰でも起こせる出来事（ログインの成功・失敗、失敗の繰り返しによるアカウントの停止）は `auth`、それ以外（認証後の閲覧・書き込み・出力・ログアウト、アカウントの停止の解除など）は `audit`。どちらに入れるかは操作の種類ごとに固定し、T-14 の一覧に書く |
| `chain_seq` | bigint | `ChainSequence` | NOT NULL、CHECK (`chain_seq >= 1`) | 医療機関・連鎖の種類ごとの番号。1から連続 |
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
| `access_reason` | text | `AccessReason?` | CHECK（符号の一覧は T-14） | 受付のない患者を開いた理由（REQ-702 の2。選ばせるかどうかは医療機関の設定）。後から足すと `format_version` が上がるので、いま列だけ置く。自由記述にしない |
| `client_address` | inet | `IPAddress?` | ― | 接続元（NFR-016 の1）。`X-Forwarded-For` などの中継のヘッダは、信頼する中継（ASP.NET Core の `ForwardedHeadersOptions.KnownProxies`・`KnownNetworks` に登録した相手）から届いたものだけを使う。それ以外は接続してきた相手のアドレスをそのまま記録する（11節 [N3]） |
| `correlation_id` | uuid | `CorrelationId` | NOT NULL | アプリのログとの突き合わせ用 |
| `format_version` | smallint | `ChainFormatVersion` | NOT NULL、CHECK (`format_version = 1`) | 並べ方の版 |
| `prev_hash` | bytea | `ChainHash` | NOT NULL、CHECK (`octet_length(prev_hash) = 32`)、CHECK (`chain_seq > 1 OR prev_hash = '\x00…00'`（32バイトの0）) | 前の記録のハッシュ値。1番目は32バイトの0 |
| `entry_hash` | bytea | `ChainHash` | NOT NULL、CHECK (`octet_length(entry_hash) = 32`) | この記録のハッシュ値 |

- 主キー：(`tenant_id`, `chain_kind`, `chain_seq`)。同じ番号が2つできないことをDBで守る。
- 記録の本文・検査値・氏名などの中身は入れない（REQ-704 の2）。自由記述の列（jsonb など）も置かない。項目を足すときは移行で列を足し、`format_version` を上げる。
- アプリの実行用の DB 利用者には INSERT と SELECT だけを与える（NFR-017 の1。与え方は #79）。

### 3.2 決まった並べ方（ハッシュ値を計算するバイト列）

`entry_hash = SHA-256(並べたバイト列)`。並べ方は連鎖の共通部品に1か所だけ書く。

1. 先頭に固定の文字列 `ZERO-CHAIN`（ASCII）と、`format_version`（2バイト、ビッグエンディアン）
2. 連鎖の種類の符号（例：`audit`、`record_version`）
3. `tenant_id`、`chain_seq`、`prev_hash`
4. 連鎖の種類ごとに決めた順の項目（監査なら `audit`・`auth` とも、3.1 の表の `occurred_at` から `correlation_id` まで、表の順）

各項目の書き方：

- どの項目も「4バイトの長さ（ビッグエンディアン）＋中身」で書く。NULL は長さ `0xFFFFFFFF` で中身なし。長さを付けるのは、項目の境目をずらした別の内容が同じバイト列にならないようにするため。
- 文字列：UTF-8。正規化（NFC）を済ませた値だけを受け取る（境界で検証する）。
- uuid：RFC 4122 のバイト順の16バイト。.NET の `Guid.ToByteArray()` は先頭の4バイトとそれに続く2バイト・2バイトの部分を逆順にするので使わず、`Guid.TryWriteBytes(span, bigEndian: true, out _)`（.NET 8 以降）を使う（11節 [N1][N2]）。
- 時刻：協定世界時の1970年1月1日からのマイクロ秒を、8バイトの符号つき整数（ビッグエンディアン）で。PostgreSQL の `timestamptz` は精度が1マイクロ秒で、内部では協定世界時で持つ（11節 [P4]）。.NET の `DateTimeOffset` は100ナノ秒の精度を持つので、DBから読んだ値（マイクロ秒）を使い、アプリで作った時刻をそのまま使わない。
- 整数：ビッグエンディアンの固定長。
- `inet`：PostgreSQL が返す文字列の表現ではなく、アドレスのバイト列（IPv4 は4バイト、IPv6 は16バイト）。
- 列挙の値：3.1 の英字の符号の文字列。

### 3.3 要約値 `audit.chain_checkpoint`

| 列 | 型 | 制約 | 説明 |
| --- | --- | --- | --- |
| `tenant_id` | uuid | NOT NULL | 医療機関 |
| `chain_kind` | text | NOT NULL、CHECK（`audit`・`auth`） | 連鎖の種類。記録のモジュールの表では `record_version` |
| `chain_seq` | bigint | NOT NULL、CHECK (`chain_seq >= 1`) | 要約した時点の番号 |
| `entry_hash` | bytea | NOT NULL、CHECK (`octet_length = 32`) | その番号の記録のハッシュ値 |
| `created_at` | timestamptz | NOT NULL | DBの時計 |
| `format_version` | smallint | NOT NULL | 3.2 の版 |

- 主キー：(`tenant_id`, `chain_kind`, `chain_seq`)。実行用の DB 利用者には INSERT と SELECT だけを与える。
- 作る時機：定期（既定1時間ごと。医療機関の設定ではなくシステムの設定）と、検証を実行したとき。どちらも、作る前にその範囲を検証し、異常がなかったときだけ、検証した範囲の末尾の番号で作る。異常のある末尾を指す要約値を作ると、(b) で書き出したときに「この時点の連鎖は確かめ済み」に見えてしまうため。異常があれば要約値を作らず、異常を監査に残して運用の監視で知らせる。
- 検証の要求の中の順序：(1) 検証の対象の範囲を、その時点の末尾の番号 N までと決める。(2) 1〜N を検証する。(3) 異常がなければ N の要約値を作る。(4) 検証の実行の記録（`audit.chain_verified`）を連鎖の末尾（N+1 以降）に足す。検証の実行の記録は、その検証の対象にも要約値にも入らない（次の検証で対象になる）。これで検証の結果が実装によって揺れない。
- 検出の範囲の限界：最後の要約値より後ろの末尾の削除と、末尾の記録とそれを指す要約値をまとめて消す削除は、(a) では検出しない（ハッシュ値を書き直す必要もない）。検出の遅れの上限は要約値を作る間隔である（ADR-0012 の4）。間隔を短くすると上限は縮むが、(a) では要約値も同じDBにあるので、要約値ごと消す削除は残る。
- 書き出すときの形（(a) の表と (b) の保管先で同じ）は、次の項目を持つ1行の JSON とする。`{"v":1,"tenant":"<uuid>","kind":"audit","seq":<整数>,"hash":"<16進64桁>","at":"<ISO 8601、UTC>"}`。

### 3.4 医療機関に属さない出来事

存在しない利用者名でのログイン失敗のように、医療機関が決まらない出来事の記録先は未決（9節）。医療機関IDの非NULL（NFR-015 の3）は崩さない。

## 4. 書き込みの手順

1つのリクエストの中で、次の順に行う。

1. 作業の単位が接続を開き、トランザクションを始める（分離水準は READ COMMITTED）。いまの医療機関を、トランザクション限りの設定で設定する（#78）。`lock_timeout` もトランザクション限りで設定する。
2. 業務のモジュールが自分の表に書く（`SaveChanges`）。監査の記録は、監査のモジュールの公開メソッドで「依頼」として積むだけで、まだ書かない。閲覧のときは、ここで患者情報を読む（応答はまだ書き出さない）。
3. コミットの直前に、作業の単位が監査のモジュールを呼ぶ。監査のモジュールは：
   1. `SELECT pg_advisory_xact_lock(<key1>, <key2>)`（2引数の形。キーは下の「ロックのキー」）を1つの文として実行する。1つのリクエストは認証前か認証後のどちらかなので、積まれた記録は `audit` と `auth` のどちらか一方の種類だけになる。両方が積まれていたら、ロックを取る前に不具合として例外にし、トランザクションを取り消す（片方の種類のロックだけで、もう片方の連鎖に番号を振らないため。試験は 8.2 の `Recording_both_audit_and_auth_in_one_request_fails_before_writing`）。両方を1つのリクエストで記録する必要が出たら、このメモを直して、`key1` の小さい順に両方のロックを取る形にする。
   2. 次の別の文で、その医療機関・その連鎖の種類の末尾（最大の `chain_seq` と `entry_hash`）と `clock_timestamp()` を読む。
   3. 積まれた記録を順に、番号を1つずつ進め、3.2 のハッシュ値を計算して INSERT する。
4. コミットする。成功したら応答を返す。閲覧の応答も、コミットの成功の後にまとめて書き出す。`IAsyncEnumerable` を返す API や応答の逐次送信（ストリーミング）で、コミットの前に本文を送り始める形は、患者情報を返す API では使わない。

注意：

- 手順3の1（ロックを取る文）と手順3の2（末尾を読む文）を1つの文にしない。READ COMMITTED では文ごとに、その文が始まった時点の見える範囲が決まるので、ロックを待っている間に他がコミットした末尾が見えず、同じ番号を振ってしまう（そのときは主キーの一意制約で失敗する）（11節 [P1]）。
- REPEATABLE READ 以上の分離水準では、トランザクションの最初の文の時点で見える範囲が決まるので、同じ理由で失敗しうる（11節 [P1]）。分離水準を上げる処理は作らない（ADR-0012 の影響）。
- `pg_advisory_xact_lock` で取ったロックはトランザクションの終わりまで持たれ、途中で手で外せない（11節 [P2][P3]）。
- 監査の連鎖のロックを取った後に、ほかのロックを取らない（業務の書き込みは 2 で済ませておく）。これでデッドロックの輪ができない。
- 失敗・拒否の記録（ADR-0012 の1）は、業務のトランザクションを取り消した後、新しいトランザクションで手順1と3〜4を行う。手順1の「いまの医療機関」の設定を飛ばすと、行単位のセキュリティの下で末尾の読み取りが0件になり、番号1を振って主キー違反になる。認証後の失敗・拒否では、設定する医療機関を認証済みの利用者の所属から決め、要求に含まれる患者IDや対象のIDから決めない（他の医療機関の連鎖に拒否の記録を書き込ませないため）。ログインの失敗など認証前の出来事には認証済みの利用者がいないので、この規則は当てはまらない。それらは `auth` の連鎖に書き、医療機関の決め方は T-11 で決める（9節）。

ロックのキー：

- 2引数の形 `pg_advisory_xact_lock(integer, integer)` を使う。1引数（bigint）の形とはキーの空間が重ならない（11節 [P2]）。
- `key1` は連鎖の種類ごとの固定の定数で、連鎖の共通部品に1か所だけ書く。`audit` = `0x5A430001`、`auth` = `0x5A430002`、`record_version` = `0x5A430003`（`0x5A43` は ASCII の `ZC`）。このプロジェクトで advisory lock をほかの目的に使うときは、1引数の形を使うか、`key1` に `0x5A43xxxx` 以外の値を使い、この表に足す。
- `key2` は医療機関ID（uuid）の RFC 4122 のバイト順（3.2 と同じ）の末尾4バイトを、ビッグエンディアンの符号つき32ビット整数として読んだ値。先頭のバイトを使わないのは、時刻を先頭に持つ uuid（版7）では、近い時期に作った医療機関の値がそろってしまうため。計算は連鎖の共通部品の1か所で行い、`GetHashCode()` のようにプロセスごとに値が変わる計算を使わない。どのプロセス・どの再起動の後でも、同じ医療機関は同じキーになる。
- 32ビットに縮めるので、別の医療機関と同じ値になることがまれにある。そのときは余分に待つだけで、正しさは主キーで守られる。

認証前の出来事（`auth` の連鎖）：

- ログインの失敗を大量に送られても、混むのは `auth` のロックだけで、同じ医療機関の閲覧・書き込みの `audit` のロックは待たない。
- ただし `auth` の連鎖にはログインの成功も入る。ログインの失敗を多数の接続元から大量に送られると、同じ医療機関の `auth` のロックが混み、正しい職員のログインの記録が `lock_timeout` を超えて、新しくログインできなくなる経路が残る（すでにログインしている職員の閲覧は止まらない）。
- これを抑えるため、認証前の要求には、接続元と利用者名ごとの回数制限を境界で置く（T-11）。制限を超えた試行は1件ずつ連鎖に書かず、必ずまとめる。まとめ方は「試行ごとにロックを取って数を足す」形にせず、アプリの側で数え、一定の間隔で1件の記録として書く。件数と期間は必ず残す（NFR-016 の1を欠かさない）。認証前の要求が同時に使うDB接続の数にも上限を置き、業務の要求の接続を奪わない（値は T-11）。試験は 8.3 の `Valid_login_succeeds_within_lock_timeout_during_login_failure_flood`。
- まとめた記録にも、1件ずつの記録にも、打ち込まれた利用者名の文字列をそのまま残さない。利用者名の欄にパスワードを打ち込む誤りがあり、そのまま残すと消せない連鎖にパスワードが残るため（3.1 の「自由記述の列を置かない」と同じ考え）。存在する利用者なら利用者ID（`actor_user_id` と同じ型）だけを残し、存在しない利用者名は残さず件数だけにする。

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

- `AuditEvent` は 3.1 の項目のうち、DBが付けるもの（番号・時刻・ハッシュ値）と、連鎖の種類（操作の種類から決まる）を除いたもの。患者ID・対象のIDは専用の型で受け取り、素の `Guid` や `string` を受け取らない。
- 検証の結果 `ChainVerificationResult` は、異常の一覧（番号と種類）を返す。種類と判定のしかた：
  - `content_mismatch`：記録の項目から計算し直したハッシュ値が `entry_hash` と違う。
  - `gap`：1から最大の番号までの間で欠けている番号ごとに1件。
  - `link_mismatch`：記録の `prev_hash` が、それより前にある記録のうち番号が最も大きいもの（欠番を飛ばした直前の記録）の `entry_hash` と違う。前に記録がないときは、番号が1なら32バイトの0と比べ、1でなければ比べない（欠番は `gap` で出る）。
  - `shorter_than_checkpoint`：要約値の番号の記録がない。
  - `checkpoint_mismatch`：要約値の番号の記録の `entry_hash` が要約値と違う。(b) では、DBの要約値と書き出した要約値の食い違いも含む。
- 検証の実行と結果は、監査の記録（`action = audit.chain_verified`、異常の件数は `outcome` と対象のIDで表す）として残す（NFR-029 の3と同じ扱い）。この記録は検証の後に足し、その検証の対象に入れない（3.3 の「検証の要求の中の順序」）。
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
- (b) でも、最後に書き出してから後の改ざんは、次の書き出しまで検出できない。書き出しの間隔が検出の遅れの上限になることを、(b) の設計で文書にする（(a) の同じ限界は 3.3）。
- (b) でも、書き出した後に末尾へ足された偽の記録が正当か不当かは区別できない。アプリの実行用の資格情報を奪った者は、正しいハッシュ値を持つ記録を足せる（ADR-0012 の4）。

## 7. 失敗したときの扱い

| 場面 | 扱い |
| --- | --- |
| DBにつながらない、監査の INSERT がDBの障害で失敗 | トランザクション全体を取り消す。業務の書き込みも残らない。応答は 503（一時的な障害）。閲覧なら患者情報を返さない |
| 監査の INSERT が権限不足や CHECK 違反で失敗 | 設定か不具合で、繰り返しても直らない。トランザクション全体を取り消し、応答は 500。閲覧なら患者情報を返さない。運用の監視で知らせる |
| 連鎖の番号の一意制約違反 | 4節の手順の誤りか、分離水準の誤り。取り消して 500。自動の再試行はしない（不具合を隠さないため） |
| ロックの待ちが長い | DBの `lock_timeout` を作業の単位でトランザクション限りに設定し（値は T-14 で決める。11節 [P5]）、超えたら取り消して 503 |
| コミットの結果が分からない（COMMIT を送った後に接続が切れたなど） | 取り消したものとは扱わない。DB の側ではコミットが済んでいることがある。応答は 503 と区別できる「結果が分からない」の種類（問題の種類の符号は T-14 で決める）とし、画面は下の「画面の約束」に従う |
| 失敗・拒否の記録自体の失敗 | 応答は変えない（もともと失敗）。アプリのログに相関IDと「監査の書き込みに失敗」だけを出す。患者IDは出さない |
| 二重送信・再送 | 取り消しのきかない書き込み（記録の確定、処方の確定、会計への送信など）は、冪等キーを必須にする。業務のモジュールは「医療機関・利用者・操作の種類・冪等キー」の一意制約を自分の表に持ち、冪等キーと一緒に依頼の中身の要約（決まった並べ方で並べた依頼の中身の SHA-256 など）を残す（実装は各業務のチケット）。同じキーの2回目の依頼は、通常どおり認可を確かめてから（1回目と同じ利用者でも、権限が外れていれば拒む）、中身の要約を1回目と比べる。一致すれば1回目の結果を返し、業務の書き込みをしない。食い違えば 409（食い違い）で拒み、1回目の結果は返さない（直した用量が保存されないまま、保存されたように見えることを防ぐ）。「結果が分からない」の依頼が残っている間は、画面は内容を直した送信を出さず、先に同じキー・同じ内容の再送で1回目の結果を確定させる（下の「画面の約束」）。1回目が保存されていたと分かったら、内容を直す操作は新しい確定ではなく、その記録の訂正（理由・操作者・時刻・旧版が残るもの）として行う。監査は届いた依頼ごとに記録する（2回目は再送として、食い違いで拒んだものは `outcome = denied` で記録し、業務の操作が2回あったようには見せない。符号は T-14）。冪等キーのない書き込みは、画面が自動で再送しない |
| 検証で異常を見つけた | 異常の一覧を返し、検証の実行を監査に残す。自動で直さない（原状回復は運用の手順。NFR-029 のガイドラインの「原状回復の手順」は M4 の復旧手順で扱う） |

画面の約束（閲覧の fail-closed と、結果が分からない書き込みで、利用者が読み違えないため。ADR-0012 の1・2）：

- 閲覧のAPIが失敗したとき、画面はその欄を空として出さず、「読み込めなかった（データがないのではない）」と分かる表示にする。「登録なし」「該当なし」のような空の一覧の表示を出さない。
- アレルギー・禁忌・処方中の薬の欄が読めないときは、その欄だけでなく、その患者の画面全体で目立つ表示にする（例：画面上部の帯）。
- 書き込みの結果が分からないとき：冪等キーのある操作は、内容を変えずに同じキーで自動で再送してよい。
- 結果が分からない依頼が残っている間は、内容を直した送信を出さない：画面は、その依頼の結果が「保存された」か「保存されていない」かに決まるまで、内容（用量など）を直した送信（新しいキー）を受け付けない。先に、同じキー・同じ内容の再送で1回目の結果を確定させる（冪等キーがあるので二重にはならない）。再送できないとき（つながらない、利用者が画面を閉じたなど）は、下の「確かめる方法」で、保存されたかを利用者に確かめさせてから先へ進める。これは、1回目（用量A）が保存されていたのに、直した内容（用量B）を新しいキーで送って、両方が確定することを防ぐため（臨床安全の再レビューの必須1）。
- 1回目が保存されていたと分かったとき：内容を直す操作は、新しい確定としてではなく、その確定した記録の訂正（理由・操作者・時刻・旧版が残るもの）として行う。画面は、新しい確定の画面ではなく訂正の画面へ案内する。
- 1回目が保存されていないと分かったとき：利用者が内容を直したら、新しいキーを作って送る（同じキーを使い回さない）。内容を変えないなら同じキーのまま送る。
- 冪等キーのない操作は自動で再送せず、利用者に「保存されたか確かめてから操作し直す」よう示し、入力した内容（下書き）を画面から消さない。
- 確かめる方法：「結果が分からない」の応答を受けた画面から、その患者の直近の確定（記録・処方など）の一覧を開けるようにする。確かめる方法がないと、利用者はもう一度入力して二重にする。取り消しのきかない操作（処方の確定など）を扱う画面では、これを必須とする（再送できないときの確かめる手段になるため）。
- 409（食い違い）を受けたとき：画面は「この送信は保存していない。前の送信は保存されている可能性があるので確かめる」と分かる表示にし、入力した内容を残し、上の「確かめる方法」を開けるようにする。この送信が保存されたようにも、前の送信も保存されていないようにも見せない。前の送信が保存されていたら訂正へ、保存されていなければ新しいキーでの送信へ進める。

## 8. テストの方針

DBの要るテストは、テストごとの使い捨てのDB（`tests/Zero.Api.Tests/TestDatabase.cs`）で行う。壊す操作は、アプリの実行用の DB 利用者ではなく、所有者の利用者（#79 で決める移行用の利用者。テストでは使い捨てのDBの作成者）で直接 SQL を流す。ただし、偽の記録の追加の試験（8.1 の `Nfr017_4_Appending_forged_entry_with_valid_hash_is_out_of_scope`）だけは、アプリの実行用の資格情報を奪った者でもできることを示すため、実行用の利用者で INSERT する（所有者の利用者に直さない）。テストの名前の先頭に、確かめる受入条件の番号を付ける。

### 8.1 改ざんの検出（NFR-017 の3。T-25 では NFR-029 の2に読み替えて同じ形を使う）

前準備：医療機関Aの `audit` の連鎖に5件の記録を、アプリの公開メソッドで作る。要約値を、5番の時点で1つ作る。医療機関Bは記録なし。期待する結果は、検証が返す異常の一覧と「一致」で照合する（「含む」ではない）。

| テストの名前（例） | 壊し方 | 期待する検証の結果 |
| --- | --- | --- |
| `Nfr017_3_Untouched_chain_verifies_without_anomalies` | 壊さない（対照） | 異常なし |
| `Nfr017_3_Rewriting_only_the_content_is_detected` | 3番の `action` だけを UPDATE（ハッシュ値はそのまま） | 3番の `content_mismatch` |
| `Nfr017_3_Deleting_one_entry_is_detected` | 3番を DELETE | 3番の `gap`、4番の `link_mismatch` |
| `Nfr017_3_Deleting_the_tail_up_to_checkpoint_is_detected` | 5番（要約値の番号）を DELETE | 5番の `shorter_than_checkpoint` |
| `Nfr017_3_Moving_an_entry_to_another_tenant_is_detected` | 3番の `tenant_id` を医療機関Bに UPDATE | Aでは 3番の `gap`、4番の `link_mismatch`。Bでは 1番と2番の `gap`、3番の `content_mismatch`（医療機関IDがハッシュ値に入るため。Bに要約値はないので要約値の異常は出ない） |
| `Nfr017_3_Swapping_two_entries_is_detected` | 2番と3番の内容を入れ替える（ハッシュ値の列はそのまま） | 2番と3番の `content_mismatch` |
| `Nfr017_3_Checkpoint_is_not_created_when_verification_finds_anomalies` | 前準備の後に6番・7番を足し、3番の `action` だけを UPDATE してから検証を実行する | 3番の `content_mismatch`。要約値は5番のままで、7番の要約値が増えていないこと。検証の実行の記録（8番）は、この検証の結果に含まれないこと |

(a) の限界を示す試験（ADR-0012 の4。名前で「(a) の対象外」と分かるようにし、(b) を入れたら書き換える）：

| テストの名前（例） | 壊し方 | 期待する検証の結果 |
| --- | --- | --- |
| `Nfr017_4_Rewriting_content_hashes_and_checkpoints_together_is_out_of_scope_in_option_a` | 3番の内容を変え、3〜5番のハッシュ値と要約値を計算し直して書き直す | (a) では異常なし。(b) を入れたら、書き出した要約値との `checkpoint_mismatch` を検出する試験に書き換える |
| `Nfr017_4_Deleting_entries_after_last_checkpoint_is_out_of_scope_in_option_a` | 前準備の後に6番・7番を足し（要約値は5番のまま）、6番と7番を DELETE | (a) では異常なし。検出の遅れの上限が要約値を作る間隔であることを示す |
| `Nfr017_4_Deleting_tail_with_its_checkpoint_is_out_of_scope_in_option_a` | 5番と、5番の要約値の行をまとめて DELETE | (a) では異常なし |
| `Nfr017_4_Appending_forged_entry_with_valid_hash_is_out_of_scope` | 実行用の利用者で、正しく計算したハッシュ値を持つ偽の6番を INSERT | 異常なし（(a)・(b) とも、偽の追加は連鎖では見分けられない） |

### 8.2 トランザクションと失敗の応答（NFR-016 の3）

- `Nfr016_3_Business_write_is_rolled_back_when_audit_write_fails`：使い捨てのDBで実行用の利用者から `audit.audit_entry` への INSERT の権限を外し、業務の書き込みのAPIを呼ぶ。応答が 500 で、業務の表に行が増えていないこと。
- `Nfr016_3_Patient_data_is_not_returned_when_view_audit_fails`：同じ条件で閲覧のAPIを呼ぶ。応答の本文に患者情報が1バイトも含まれず、本文は失敗の説明だけであること（逐次送信で本文の一部が先に送られていないこと）。
- `Nfr016_3_Lock_timeout_returns_503_without_patient_data`：別のトランザクションで同じ医療機関の `audit` の連鎖のロックを持ったまま閲覧のAPIを呼び、`lock_timeout` の後に 503 で、患者情報を返さないこと。
- `Nfr016_3_Denied_operation_is_recorded_after_rollback`：認可で拒まれた操作が、`outcome = denied` で記録に残ること。
- `Nfr016_3_Denied_access_to_other_tenant_patient_is_recorded_in_actor_tenant`：医療機関Aの利用者が医療機関Bの患者IDを指定して拒まれたとき、拒否の記録がAの連鎖に入り、Bの連鎖には何も増えないこと。
- `Tenant_setting_does_not_leak_to_next_request_on_pooled_connection`：接続を使い回す設定で、医療機関Aの要求の後に、医療機関を設定しない経路で同じ接続を使うと、Aの行が見えないこと。
- `Commit_outcome_unknown_is_reported_distinctly`：作業の単位のコミットの後に接続の切断を起こす試験用の差し替えを使い、応答が「結果が分からない」の種類で、取り消しや通常の 503 と区別できること。
- `Idempotent_write_with_same_key_is_processed_once`（各業務のチケットで、取り消しのきかない操作ごとに繰り返す形）：同じ利用者が同じ冪等キーで同じ中身を2回送ると、業務の書き込みが1回だけで、2回目は1回目の結果を返すこと。
- `Idempotent_write_with_same_key_and_different_payload_is_rejected`（同じく各業務のチケットで繰り返す形）：同じ冪等キーで用量だけ違う依頼を送ると 409 になり、応答に1回目の結果が含まれず、業務の書き込みが増えないこと。
- `Idempotent_key_of_another_user_does_not_return_first_result`（同じく）：同じ医療機関の別の利用者が、他の利用者の冪等キーを付けて同じ操作を送っても、1回目の結果を受け取れないこと（一意制約が利用者ごとに閉じ、2回目も認可を確かめること）。
- `Recording_both_audit_and_auth_in_one_request_fails_before_writing`：1つの依頼に `audit` と `auth` の両方の記録を積むと、どちらの連鎖にも書く前に不具合として例外になり、トランザクションが取り消されること（4節の手順3の1）。

画面の試験（`web`）：

- `Nfr016_3_Failed_allergy_fetch_is_not_shown_as_no_allergies`：アレルギーのAPIが失敗の応答を返すとき、「登録なし」のような空の一覧の表示が出ず、「読み込めなかった」の表示と、患者の画面全体の目立つ表示が出ること。禁忌・処方中の薬の欄でも同じ形で確かめる。
- `Unknown_outcome_write_without_idempotency_key_is_not_retried`：冪等キーのない書き込みで「結果が分からない」の応答を受けたとき、画面が自動で再送せず、確かめるよう示し、入力した内容が残ること。
- `Edited_resubmission_is_blocked_until_unknown_result_is_resolved`：「結果が分からない」の応答を受けた後、結果が決まるまでは、利用者が内容（用量など）を直しても画面が新しいキーの送信を出さず、まず同じキー・同じ内容で再送すること。再送できないときは、直近の確定の一覧で確かめるよう示すこと。
- `Edited_resubmission_after_confirmed_saved_goes_to_correction`：再送や確かめで1回目が保存されていたと分かった後に内容を直すと、画面が新しい確定ではなく、その記録の訂正の操作へ案内すること（新しい確定の送信を出さないこと）。
- `Edited_resubmission_uses_new_idempotency_key`：1回目が保存されていないと分かった後に利用者が内容を直して送り直すと、画面が前と違う冪等キーを付けること。内容を変えない再送では同じキーを付けること。
- `Conflict_response_does_not_imply_previous_submission_was_not_saved`：409 を受けたとき、表示が「この送信は保存していない。前の送信は保存されている可能性がある」の趣旨で、確かめる方法を開けること。

### 8.3 連鎖の順序と並行

- `Chain_assigns_consecutive_numbers_under_concurrent_writes`：同じ医療機関で20本のトランザクションを同時に走らせ、番号が1〜20で欠けも重なりもなく、検証が通ること。
- `Chains_of_two_tenants_are_numbered_independently`：2つの医療機関の連鎖が、それぞれ1から始まり、互いに混ざらないこと。
- `Audit_and_auth_chains_are_numbered_independently`：同じ医療機関の `audit` と `auth` の連鎖が、それぞれ1から始まり、互いに混ざらないこと。
- `Rolled_back_business_transaction_leaves_no_gap_in_chain`：業務の側で取り消したトランザクションが、欠番を作らないこと。
- `Nfr016_3_Patient_view_returns_within_lock_timeout_during_login_failure_flood`：同じ医療機関の実在する利用者名で、誤ったパスワードのログインを多数同時に送り続けている間も、その医療機関の閲覧のAPIが `lock_timeout` 以内に成功し、`audit` の連鎖が検証を通ること。
- `Valid_login_succeeds_within_lock_timeout_during_login_failure_flood`（T-11 で作る）：多数の接続元から、同じ医療機関の複数の利用者名に誤ったパスワードを送り続けている間も、正しいパスワードのログインが `lock_timeout` 以内に成功し、`auth` の連鎖が検証を通ること。
- `Chain_lock_key_is_stable_for_fixed_tenant_id`：固定の医療機関IDから計算した `key2` が、テストに書いた固定の値と一致すること（プロセスや再起動で値が変わらないこと）。

### 8.4 並べ方の固定

- `Chain_encoding_matches_fixed_test_vector`：架空の値で作った記録のハッシュ値が、テストに書いた固定の値と一致すること。並べ方をうっかり変えると落ちる（変えるときは `format_version` を上げる）。uuid のバイト順、時刻のマイクロ秒の扱い、連鎖の種類、NULL の項目を含む値を使う。

### 8.5 権限（#79 と合わせる）

- 実行用の利用者が `audit.audit_entry` と `audit.chain_checkpoint` を UPDATE・DELETE・TRUNCATE できないこと（NFR-017 の1）。試験の形は #79 に従う。

## 9. 未決事項

| 事項 | 扱い |
| --- | --- |
| 閲覧の fail-closed の可否と、NFR-045 を実患者使用前の関門の条件に入れるか | 判断待ち #101。仮の方針（fail-closed のまま、NFR-045 を関門の条件にする）で書いている。安全上欠かせない情報に限った例外（ADR-0012 の案 B'）を採るなら ADR を置き換える |
| 医療機関が決まらない出来事（存在しない利用者名でのログイン失敗など）の記録先 | ログインのときの医療機関の決め方は #78 で決めた（ログインは医療機関コード・利用者ID・パスワードで行い、医療機関コードが有効な医療機関に当たればその医療機関の `auth` の連鎖に書く。当たらなければ医療機関に結びつかない記録に残す。`docs/specs/tenant-isolation.md` 3.3節の5、`docs/specs/m2-modules.md` 6節）。記録先の表の形は T-11 と #86 で決める。医療機関IDの非NULLは崩さない。決まった記録先も、閲覧の `audit` の連鎖のロックを取らない |
| 認証前の要求の回数制限の値、まとめた記録の形（アプリの側で数えて一定の間隔で書く、利用者名を残さない、は4節で決めた）、まとめて書く間隔、認証前の要求が使うDB接続の上限 | T-11 |
| 作業の単位と連鎖の共通部品の置き場所（プロジェクト名） | 決めた：`Zero.Kernel`（ADR-0016、`docs/specs/m2-modules.md` 2節） |
| 監査ログの保存期間と、古い記録を消すときの連鎖の扱い（要約値を新しい起点にするなど） | 保存期間（R-01、NFR-034）が決まってから、ADR-0012 を見直す |
| 操作の種類の符号の一覧（`audit`・`auth` のどちらに入るかを含む）、出力の目的の符号、開く理由（`access_reason`）の符号、「結果が分からない」の問題の種類の符号 | T-14（#86） |
| 確定記録の版の連鎖に入れる項目 | T-04 で版の持ち方と合わせて決め、T-25 で作る |
| (b) の保管先の種類と書き出しの間隔 | #56（OQ-01）の答えと、M4 の NFR-040 の設計で決める |
| `lock_timeout` の値 | T-14 の実装で、架空のデータの負荷で測って決める |

## 10. 後続のチケットへの影響

- #86（T-14）：このメモの 3〜8節に従って監査のモジュールを作る。(a) の範囲と限界（ADR-0012 の4）を利用者向けの文書と検証の結果の画面に書く。中継のヘッダは信頼する中継からのものだけを使う（3.1 の `client_address`）。推奨：各業務モジュールの受入条件に、「対象の記録が属する患者と、監査に渡す患者IDが同じ値から取られている」ことを確かめる試験を入れるよう、T-14 の公開メソッドの説明に書く（業務のモジュールが申告する患者IDの取り違えを防ぐため）。
- T-11（認証）：ログインの成功・失敗とアカウントの停止を `auth` の連鎖に記録する。回数制限、まとめた記録、認証前の要求のDB接続の上限を決める（4節）。制限を超えた試行は必ずまとめ、試行ごとにロックを取らずにアプリの側で数えて一定の間隔で1件書く。8.3 の `Valid_login_succeeds_within_lock_timeout_during_login_failure_flood` を受入条件に入れる（セキュリティのレビュー R-7）。記録には打ち込まれた利用者名の文字列を残さず、存在する利用者なら利用者IDだけ、存在しない利用者名は件数だけにする（同 R-9）。ログインの失敗を記録する医療機関の決め方も T-11 で決める（4節の注意、9節）。
- 画面のチケット（患者の要約、アレルギー・禁忌・処方の表示を含むもの）：7節の「画面の約束」と 8.2 の画面の試験を受入条件に入れる。取り消しのきかない操作（処方の確定など）を扱う画面では、「結果が分からない」の応答を受けた画面や 409 の表示から、その患者の直近の確定の一覧を開けることを受入条件に入れる（臨床安全の再レビューの必須1と推奨）。
- 業務のチケット（記録の確定、処方の確定、会計への送信など、取り消しのきかない操作）：冪等キーを必須にする。一意制約は「医療機関・利用者・操作の種類・冪等キー」とし、依頼の中身の要約を一緒に残す。2回目も認可を確かめ、中身が食い違えば 409 で拒んで1回目の結果を返さない（7節）。`Idempotent_write_with_same_key_is_processed_once`、`Idempotent_write_with_same_key_and_different_payload_is_rejected`、`Idempotent_key_of_another_user_does_not_return_first_result` の形の試験を受入条件に入れる（臨床安全のレビューの必須1、セキュリティのレビュー R-8）。1回目が保存されている状態で、直した内容を新しい確定として送って二重になることを防ぐため、確定した記録の内容を直す操作は訂正（理由・操作者・時刻・旧版が残るもの）として用意し、画面がそこへ案内できるようにする。画面は、結果が分からない依頼が残っている間は内容を直した送信を出さず、1回目が保存されていないと分かってから新しいキーを使う（8.2 の `Edited_resubmission_is_blocked_until_unknown_result_is_resolved`、`Edited_resubmission_after_confirmed_saved_goes_to_correction`、`Edited_resubmission_uses_new_idempotency_key`。臨床安全の再レビューの必須1）。
- T-25（M3）：連鎖の共通部品をそのまま使い、記録のモジュールのスキーマに同じ形の連鎖と要約値の表を持つ。8.1 の試験の形を NFR-029 の2で繰り返す。推奨：連鎖への書き込みに失敗して確定が失敗したとき、医師の入力した下書きが失われず、確定されていないことが画面ではっきり分かることを受入条件に入れる。
- #79（T-02）：`audit.audit_entry` と `audit.chain_checkpoint` は、実行用の利用者に INSERT と SELECT だけ。試験での改ざんは所有者の利用者で行う。
- #78（T-01）：「いまの医療機関」の設定を、作業の単位の接続とトランザクションで、トランザクション限りの設定として行う。監査のモジュールの名前とスキーマ（`audit`）を一覧に入れる。
- 要求の文書（#101 の答えの後）：NFR-045 を実患者使用前の関門の条件に入れる。なお、NFR-045 の区分 O は「運用の仕組み」の意味で「任意」ではない。いま足りないのは「関門の条件に入っていないこと」と「段階が M4 であること」である。

## 11. 出典（確認日：2026-12-01）

| 記号 | 事実 | 出典 |
| --- | --- | --- |
| P1 | READ COMMITTED では、SELECT はその文が始まる前にコミットされたデータだけを見る。REPEATABLE READ では、トランザクションの最初の（トランザクション制御以外の）文の時点の見える範囲を使い続ける | PostgreSQL 17「13.2 Transaction Isolation」 https://www.postgresql.org/docs/17/transaction-iso.html |
| P2 | `pg_advisory_xact_lock` は bigint 1つと integer 2つの形があり、トランザクション単位の排他ロックを取る。1つの64ビットのキーと2つの32ビットのキーは、キーの空間が重ならない | PostgreSQL 17「9.28.10 Advisory Lock Functions」 https://www.postgresql.org/docs/17/functions-admin.html |
| P3 | トランザクション単位の advisory lock はトランザクションの終わりに自動で外れ、明示的に外す操作はない | PostgreSQL 17「13.3.5 Advisory Locks」 https://www.postgresql.org/docs/17/explicit-locking.html |
| P4 | `timestamp with time zone` の精度は1マイクロ秒で、内部では協定世界時で持つ | PostgreSQL 17「8.5 Date/Time Types」 https://www.postgresql.org/docs/17/datatype-datetime.html |
| P5 | `lock_timeout` はロックの取得を待つ時間の上限で、超えた文を中止する。既定は0（無効） | PostgreSQL 17「19.11 Client Connection Defaults」 https://www.postgresql.org/docs/17/runtime-config-client.html |
| N1 | `Guid.ToByteArray()` のバイト列は、先頭の4バイトとそれに続く2バイト・2バイトの部分の順が文字列の表現と逆になる | .NET API「Guid.ToByteArray」 https://learn.microsoft.com/en-us/dotnet/api/system.guid.tobytearray?view=net-10.0 |
| N2 | `Guid.TryWriteBytes(Span<byte>, bool bigEndian, out int)` は .NET 8 以降にある | .NET API「Guid.TryWriteBytes」 https://learn.microsoft.com/en-us/dotnet/api/system.guid.trywritebytes?view=net-10.0 |
| N3 | 中継のヘッダは、接続元が `KnownProxies` か `KnownNetworks` に入っているときだけ処理される。既定はループバックだけ | ASP.NET Core「Configure ASP.NET Core to work with proxy servers and load balancers」 https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0 |

## 12. #86（T-14）の実装で決めたこと

このメモの 3〜8節に従って監査のモジュール（`Zero.Modules.Audit`）を作ったときに、9節で「T-14 で決める」とした点と、受入テスト（PR #140）の仮定を、次のとおり決めた。食い違いはこの節を正とし、上の節は書き換えていない。

### 12.1 (a) の範囲（#56 の仮の方針）

- 検出の対象は「アプリを通さない書き換えのうち、ハッシュ値まで書き直さないもの（誤操作・不完全な攻撃）」である。**DB管理者による改ざん（内容とハッシュ値・要約値をまとめて書き直すもの）は対象外**で、検証では見つけられない。最後の要約値より後ろの末尾の削除と、末尾をその要約値ごと消す削除も対象外。アプリの実行用の資格情報を奪った者が足した、正しいハッシュ値の偽の記録も見分けられない（ADR-0012 の4、8.1 の (a) の限界の試験）。
- 検証のAPIの応答（`limitation`）と、利用者向けの文書 `docs/operations/audit-log.md` にも同じことを書いた。(b) を入れたら、ここと応答の文言と試験を書き換える。

### 12.2 表と列

- `audit.audit_entry` と `audit.chain_checkpoint` は 3.1・3.3 のとおり。加えて、監査の設定の変更の記録 `audit.setting_change`（追記だけ。12.6）を置いた。3つとも医療機関で分ける表で、`zero_app` には INSERT と SELECT だけを与える。
- `entry_id` の一意は、全体ではなく医療機関の中（`(tenant_id, entry_id)`）にした。`docs/specs/tenant-isolation.md` 4.3節（一意制約の先頭は `tenant_id`）に合わせるため。全体で一意にすると、追加の重なりの失敗から、別の医療機関に同じIDの記録があるかを推し量れる。
- `action` の一覧は DB の CHECK にしない（長さ1〜100だけを確かめる）。操作の種類はモジュールが増えるたびに増え、古い符号も検証のために読めなければならず、CHECK にすると種類を足すたびに監査の表の移行が要るため。一覧はコードの型 `AuditAction`（種類ごとに入る連鎖を固定）で守り、記録の側は一覧にない種類を受け取らない。`purpose`・`access_reason`・`outcome`・`actor_kind`・`chain_kind` は CHECK で一覧を守る。
- `actor_kind` に `anonymous`（認証前で、利用者が特定できない出来事。存在しない利用者名でのログインの失敗）を足した。`staff`・`emergency` は利用者IDが必須、`system`・`anonymous` は利用者IDなし。`system` は運用者のコマンド（初期の管理者の作成）や、アプリの背後の定期処理（ログインの接続元の記録の片付け。#188、ADR-0021）など、操作した利用者がいない出来事。記録する側は `Actor` を入れず、`audit` の連鎖の種類なら記録の側が `system` にする。
- 自由記述の列はない。理由・前後の値・本人確認の方法などの中身は、各モジュールの履歴の表（`access.staff_role_change`、`access.password_reset`、`access.permission_setting_change`、`audit.setting_change`）に置き、監査ログには出来事と対象のIDだけを残す。

### 12.3 操作の種類の一覧（`AuditAction`）

| 連鎖 | 符号 |
| --- | --- |
| `audit` | `patient.viewed`、`patient.viewed_without_appointment`、`patient.registered`、`patient.demographics_corrected`、`patient.correction_review_acknowledged`、`patient.identity_link_added`、`patient.identity_link_removed`、`patient.searched`（患者IDなし。#87、`docs/specs/patients.md` 8節）、`patient.background_entry_created`・`patient.background_entry_corrected`・`patient.background_entry_retracted`・`patient.background_entry_reconfirmed`・`patient.background_entry_discontinued`・`patient.background_none_confirmed`・`patient.background_none_reconfirmed`・`patient.linked_allergy_checked`（#89、`docs/specs/patient-background.md` 9節。最後のものの患者IDは同一人物の疑いの相手）、`patient.insurance_recorded`・`patient.insurance_updated`・`patient.insurance_retracted`・`patient.insurance_verified`・`patient.insurance_review_acknowledged`（#90、`docs/specs/insurance.md` 7.3節。対象の種類は `insurance`・`insurance_version`・`insurance_verification`、保険の一覧の閲覧は `patient.viewed` の対象 `patient_insurances`。本文の患者とパスの患者が違うときは、試みた種類を結果「拒否」でパスの患者に書く）、`reception.encounter_created`・`reception.encounter_cancelled`・`reception.status_changed`・`reception.list_viewed`（最後のものは患者IDなし。#244、`docs/specs/visit-flow.md` 8節）、`reception.appointment_created`・`reception.appointment_changed`・`reception.appointment_status_changed`・`reception.appointment_list_viewed`・`reception.appointment_viewed`・`reception.patient_appointments_viewed`（`appointment_list_viewed` だけ患者IDなし。予約の種類による拒否は `authorization.denied` で、対象は予約。#345、`docs/specs/appointments.md` 8.2節）、`reception.appointment_inconsistency_detected`（受付の取消・記録の確定のときに予約が想定外の状態だった。対象は予約で、予約は変えない。#368、`docs/specs/appointments.md` 6.4・6.5・8.2節）、`care.tasks_listed`・`care.metrics_viewed`（#558。患者IDも対象もなし。`docs/specs/care-metrics.md` 4.3節）・`care.task_viewed`・`care.enrollment_created`・`care.enrollment_primary_staff_changed`・`care.enrollment_ended`・`care.enrollments_searched`・`care.extraction_run`・`care.source_patient_looked_up`・`care.task_assigned`・`care.task_handed_off`・`care.contact_recorded`・`care.contact_retracted`・`care.task_closed`・`care.task_cancelled`・`care.patient_mismatch_rejected`（どれも患者IDなし。診療支援層の患者は連携元の鍵で、本体の患者IDを持たないため、対象（作業・台帳・抽出の実行のID）からたどる。#273、`docs/specs/care-followup.md` 8.4節。`care.enrollments_searched` は返した登録ごとに1件で、対象は台帳のID。0件のときだけ対象なし。#557、`docs/specs/care-enrollment.md` 6.3節。`care.source_patient_looked_up` の対象は確かめの記録の行 `care_source_patient_lookup`。#308、`docs/specs/fhir-read-api.md` 8.2節）、`fhir.patient_read`・`fhir.patient_searched`・`fhir.appointments_searched`・`fhir.encounters_searched`・`fhir.patient_counted`・`fhir.service_requests_searched`・`fhir.diagnostic_reports_searched`・`fhir.follow_up_requests_searched`（本体の標準 API の読み。`fhir.patient_counted` は #557 の似た患者を数える検索で、患者IDなし、検索の値も件数も入れない。`docs/specs/care-enrollment.md` 5節。`fhir.service_requests_searched`・`fhir.diagnostic_reports_searched` は #562 の検査の指示・結果の有無の検索で、`docs/specs/missed-lab-follow-up.md` 4.3節。`fhir.follow_up_requests_searched` は #561 の次回の受診の目安の検索で、`docs/specs/next-visit-follow-up.md` 4.4節。成功の記録は `patient_searched` の0件のときだけ患者IDなし。拒んだ記録は、要求の患者がいまの医療機関にいるときだけ患者IDを入れるので、種類としては患者を必須にしない。対象・検索の引数・件数は入れない。#308、`docs/specs/fhir-read-api.md` 8.1節）、`record.created`、`record.updated`、`record.confirmed`、`record.corrected`、`record.cancelled`、`order.confirmed`、`prescription.printed`、`prescription.slip_handed_over`・`prescription.slip_settled`・`prescription.slip_waived`・`prescription.slip_attention_viewed`（#541。処方箋を渡した・始末した・出さないと決めた・始末の要る処方箋の一覧を見た。最後のものだけ患者IDなし。`prescription.printed` を含め、発行の番号・版・区分・始末の結果・出さない理由は対象の行から辿る。`docs/specs/prescription-slips.md` 9.2）、`nutrition_request.worklist_viewed`（#752・#960。管理栄養士の一覧を読んだ。患者IDなし。中身を入れた行の患者ごとの `patient.viewed` とは別に、一覧を読むたびに1件。`docs/specs/lab-orders-and-nutrition-requests.md` 6.8・8節）、`billing.sent`、`result.linked`、`output.printed`（目的が必須）、`data.exported`（目的が必須）、`audit.viewed`、`audit.exported`、`audit.screened`、`audit.chain_verified`、`authorization.denied`、`staff.roles_changed`、`staff.suspended`・`staff.resumed`・`staff.disabled`（#84。職員の利用停止・停止の解除・無効化。患者IDなし。対象は変更の行 `user_usage_change`。前後の状態・理由は入れない。`docs/specs/staff-administration.md` 13節）、`staff.reactivated`・`staff.change_requested`・`staff.change_approved`・`staff.change_rejected`・`staff.change_withdrawn`・`approval_policy.changed`（#84 の実装B。無効からの戻し、権限の変更の申請・承認・却下・取り下げ、兼務の変更。患者IDなし。申請の4つの対象は `staff_change_request`、兼務の変更の対象は `approval_policy_change`。前後の値・理由は入れない。同 13節）、`staff.registered`（#84 の実装C。職員の登録。患者IDなし。対象は職員 `staff`。氏名・利用者ID・理由は入れない。同 13節）、`staff.listed`・`staff.exported`（#84 の実装E。職員の一覧・管理者権限の一覧を読んだ、CSV に出した。患者IDなし。対象は医療機関 `tenant`。氏名・人数は入れない。同 13節）、`user.unlocked_by_operator`・`user.source_trusted_by_operator`・`admin.recovered`（#84 の実装D。運用者のコマンド `--unlock-user`（`--trust-source` を付けたときは2つ目も）・`--recover-admin`。操作した者は `system`。患者IDなし。対象は理由の行 `operator_account_action`。理由・アドレスは入れない。同 12・13節）、`settings.changed`、`settings.security_reviewed`（#84 の実装F。安全設定と職種の差を確かめた。患者IDなし。対象は `security_review` の行。設定の値は入れない。`docs/specs/staff-administration.md` 11.2・13節）、`facility.profile_recorded`（#910。医療機関の届け出た情報の版を記録した。患者IDなし。対象は版の行 `facility_profile_version`。名称・所在地・電話などの値は入れない。`docs/specs/prescription-slips.md` 9.2）、`initial_admin.created`、`tenant_export`・`tenant_import`・`tenant_import.clock_tolerance_widened`（#1634。時計のずれの幅を既定の10分より広げて取り込んだとき、`tenant_import` の次に残す。対象は同じ書き出しID。広げた分の値は入れない（`tenancy.import_event` にある）。`docs/specs/tenant-import-retry.md` 7.3節）・`imported_admin.reissued`（#274。運用者の手順で、操作した者は `system`。対象は書き出しIDと利用者。`docs/specs/tenant-export.md` 6.1・6.2・6.3.2節。前の2つは設計メモの文字列のままで点を含まないので、符号の形を「点で区切った1つ以上の語」に広げた）、`fhir_export`（#307。運用者の手順 `--export-fhir` で、操作した者は `system`。対象は書き出しID（対象の種類 `fhir_export`）で、書き出したフォルダの `summary.json` の `exportId` と同じ値。`docs/specs/fhir-interchange.md` 6節の5）、`master_load`・`master_switch`・`master_replaced`（#1668。運用者の手順 `--load-master`・`--use-master` で、マスタの版を読み込んだ・今の版にした・切り替えで今の版でなくなった。操作した者は `system`、患者IDなし。対象は版の行 `order_master_release`。出典・版・要約値は入れず、対象の行から辿る。何も変えなかったとき、開発の種まき、取り込みでは書かない。`docs/specs/order-master-loading.md` 6.3節）、`login_sources.cleaned`（#188。背後の定期処理。操作した者は `system`）、`session.logout`、`session.locked`、`session.expired`、`password.changed`、`password.change_failed`、`password.change_lockout`、`password.change_lockout_expired`、`password.reset`、`account.unlock`、`second_factor.enrol`、`second_factor.replace`、`second_factor.remove` |
| `auth` | `login.succeeded`、`login.failed`、`account.lockout`、`account.lockout_expired` |

- 1つのトランザクションに両方の連鎖の記録を積まない（4節の手順3の1）ため、ログインの中で起きる停止と期限切れの解除（`account.lockout`・`account.lockout_expired`）と、認証後のパスワードの変更の中で起きる停止と解除（`password.change_lockout`・`password.change_lockout_expired`）を別の符号にした。管理者の再設定で解ける停止は `account.unlock`（操作した管理者つき）。
- ログアウトは `session.logout`（`access.auth_event` の `logout` とは別の符号）。符号は「モジュールの範囲.出来事」の形にそろえた。
- `access.auth_event`・`access.authorization_denial`・`access.staff_role_change` は消さずに残した（詳しい中身の記録。既存の試験も読む）。監査ログ（連鎖）には、同じトランザクションで出来事とIDだけを積む。
- 出力の目的（`purpose`）：`disclosure_request`（開示の求め）、`referral`（紹介）、`other`。
- 受付のない患者を開いた理由（`access_reason`）【推測】：`emergency_contact`、`result_followup`、`document_preparation`、`visit_preparation`、`other`。医療機関の意見で見直す。
- 対象の種類（`target_type`）：`patient`、`record`、`user`、`staff`、`audit_setting_change`、`login_source_cleanup`（#188。`access.login_source_cleanup` の行）、`patient_demographics_version`・`identity_link`（#87。`patients.demographics_version`・`patients.identity_link` の行）、`encounter`・`encounter_status_change`（#244。`reception.encounter`・`reception.encounter_status_change` の行）、`appointment`・`appointment_event`（#345。`reception.appointment`・`reception.appointment_event` の行）、`care_enrollment`・`care_task`・`care_extraction_run`・`care_setting_change`（#273。`care.enrollment`・`care.task`・`care.extraction_run`・`care.setting_change` の行）、`care_source_patient_lookup`（#308。`care.source_patient_lookup` の行）、`receipt_visit_list_view`（#429。`billing_link.receipt_visit_list_view` の行。レセコンの受付の一覧を見た日付と件数）、`reconciliation_run`（#432。`billing_link.reconciliation_run` の行。台帳とレセコンの照合の実行）、`settlement_inquiry`・`settlement_confirmation`（#542。`billing_link.settlement_inquiry`・`billing_link.settlement_confirmation` の行。会計の結果の照会と会計済みの記録。docs/specs/billing-link-m3.md 14節）、`insurance_combination_link`（#611。`billing_link.insurance_combination_link` の行。保険の組合せ番号の対応の記録で、種類 `billing_link.insurance_combination_linked`・`_removed` の対象。docs/specs/insurance.md 9節）、`orders_setting_change`（#534。`orders.setting_change` の行。検査結果を目立たせる日数などの Orders の設定の変更で、種類 `settings.changed` の対象。docs/specs/lab-results-review.md 5.6）、`prescription_slip`（#541。`orders.prescription_slip` の行。処方箋の発行。`docs/specs/prescription-slips.md` 9.2）、`facility_profile_version`（#910。`access.facility_profile_version` の行。医療機関の届け出た情報の版で、種類 `facility.profile_recorded` の対象。docs/specs/prescription-slips.md 9.2）、`user_usage_change`（#84。`access.user_usage_change` の行。利用状態の変更で、種類 `staff.suspended`・`staff.resumed`・`staff.disabled`・`staff.reactivated` の対象。docs/specs/staff-administration.md 13節）、`staff_change_request`・`approval_policy_change`（#84 の実装B。`access.staff_change_request`・`access.approval_policy_change` の行。権限の変更の申請と、兼務の変更。同 13節）、`operator_account_action`（#84 の実装D。`access.operator_account_action` の行。運用者がロックを解いた・管理者を戻した理由。同 5.10・13節）、`auth_setting_change`・`security_review`（#84 の実装F。`access.auth_setting_change`・`access.security_review` の行。`auth.*` の設定の変更（種類 `settings.changed`）と、安全設定を確かめた記録。同 13・21.7節）、`tenant`（#84 の実装E。医療機関そのもの。種類 `staff.listed`・`staff.exported` の対象。同 13節）。業務のモジュールが足す、`patient_allergies`・`patient_allergies_refresh`・`patient_medical_background`・`patient_medical_background_refresh`・`patient_record_history`（#424。過去の記録の一覧の閲覧。対象のIDは患者ID）・`nutrition_worklist`（#537。管理栄養士の一覧の閲覧。中身を入れた行の患者ごとに1件で、対象のIDは患者ID。`docs/specs/lab-orders-and-nutrition-requests.md` 6.8 の6）・`patient_today_encounters`（#1302。患者ごとの今日の受付の閲覧。対象のIDは患者ID。`docs/specs/patient-today-encounters.md` 5節）（閲覧の記録の対象。読んだものの種類と自動の読み直しを見分ける）・`background_entry`・`background_section_event`（#89、`docs/specs/patient-background.md` 9節）。

- #550 で文書の操作（`document.*`・`document_template.*`。`documents.md` 9節の表）と、対象の種類 `document`・`document_template` を足した。理由の文・文書の中身・氏名は記録に入れない。
  - C（印刷・交付）で、操作 `document.printed`（渡すための印刷。写しは目的の要る `output.printed`）・`document.handed_over`・`document.handover_method_saved`（患者なし）と、対象の種類 `document_print`・`document_handover_method`・`patient_document_counts`・`documents_setting_change` を足した。`patient_document_counts` は、左の列などが患者を開くたびに読む件数の閲覧（医師には、療養計画書の直前の交付日と、受付ごとの下書きの数も返す。中身は返さない）で、文書の一覧を開いた記録（`patient_documents`）と分ける。**監査の検索・出力・抽出（時間外・大量の閲覧など）では人の閲覧と同じに数え、除く条件を作らない**（`documents.md` 9.1）。

### 12.4 公開の型（5節の形の具体）

- `IAuditRecorder.Record(AuditEvent)`：作業の単位のトランザクションの中で積み、コミットの直前に書く。トランザクションが開いていなければ例外。トランザクションを始めるたびに増える番号（`IUnitOfWork.TransactionNumber`）で、取り消したトランザクションで積んだものを持ち越さない（Npgsql はトランザクションの入れ物を使い回すので、入れ物の同一性では比べない）。
- `IAuditRecorder.RecordFailureAsync(AuditEvent)`：取り消した後の新しいトランザクションで書く。
- `AuditEvent`：操作の種類・成否・患者ID（`PatientId`）・対象（`AuditTarget`：種類と `AuditTargetId`）・目的・理由。操作した利用者は記録の側が `ICurrentUser` から読む。認証の前後で業務画面に進めるセッションがないとき（ログイン・ログアウト・セッションの失効など）だけ、Access が `Actor` を入れる。いまの利用者がいて、それと違う `Actor` を入れると例外（なりすましの記録を作らせない）。
- 推奨（10節）の申し送り：業務のモジュールは、対象の記録が属する患者と、`AuditEvent.Patient` に入れる患者IDを同じ値から取る。各業務のチケットの受入条件に、それを確かめる試験を入れる。
- `IPatientAccessAudit.OpenAsync(PatientId, hasAppointmentToday, accessReason)`：患者・記録のモジュールが、患者情報を読む前に呼ぶ。受付の有無は呼び出し側が決めて渡す（受付のモジュールはまだない）。受付がなければ `patient.viewed_without_appointment`。医療機関が理由を選ばせる設定で理由がなければ、拒否（`denied`）を記録して「理由が要る」を返す。一覧にない理由（自由記述）は記録せずに「理由が不正」を返す。
  - 「理由が要る」を返すときは、拒否を新しいトランザクションで書くため、呼び出し側が開いていたトランザクションは取り消されている（それまでの業務の書き込みは残らない。続けて書き込むと `CommitAsync` が例外になる）。公開の型の説明にも書いた（PR #140 の臨床安全の申し送り2・コードレビュー 推奨5）。
  - 設定の読み出しと拒否の記録は、呼び出し側の取り消しの合図と切り離し、上限の時間（10秒）だけで切る。`RequestAborted` を渡されても、送ってすぐ接続を切るだけで拒否の記録を避けられないようにするため（#85 の教訓。PR #140 のセキュリティレビュー R-1）。
- 接続元は、接続してきた相手のアドレス（`HttpContext.Connection.RemoteIpAddress`。IPv4 を写した IPv6 は IPv4 に戻す）。`ForwardedHeadersOptions` を登録していないので、`X-Forwarded-For` は使われない（受入テストで確かめた）。信頼する中継を置くときに登録する。→ #146 で、配置の設定に挙げた中継機から届いたときだけ処理する形に決めた（`docs/specs/authentication.md` 12.2節、ADR-0018）。設定がなければこれまでどおり読まない。この監査の連鎖の接続元（`denied` を含む）は、もともと IPv4 の形に直して写していたので、#190 の前後で形は変わらない（Access の `access.authorization_denial` と認証の出来事の記録は変わった。`docs/specs/authentication.md` 12.2節）。
- 相関IDは、HTTP の要求ごとに1つ（範囲が分かれても同じ値）。アプリのログには相関IDと操作の種類だけを出す。

### 12.5 失敗の応答と「結果が分からない」の種類（7節）

| 場面 | 応答 | 問題の種類（`type`） |
| --- | --- | --- |
| ロックの待ちが上限を超えた（SQLSTATE 55P03）、DBにつながらない・接続が切れた、直列化の失敗など | 503 | `urn:zero:problem:temporarily-unavailable` |
| COMMIT を送った後に接続が切れた（サーバーの応答でない失敗） | 503 | `urn:zero:problem:commit-outcome-unknown` |
| 権限不足（42501）・CHECK 違反・番号の一意制約の違反など | 500 | `urn:zero:problem:internal-error` |

- 作業の単位（`UnitOfWork.CommitAsync`）は、コミットの直前の処理の失敗と、COMMIT そのものの失敗を分ける。COMMIT に対してサーバーが誤りを返したとき（`PostgresException`）は取り消されているので、そのまま出す。それ以外の失敗（`NpgsqlException`・`IOException`・時間切れ）は、取り消しとは扱わず `CommitOutcomeUnknownException` にする（#104 の申し送り）。COMMIT には要求の取り消しの合図を渡さない（接続を切られて自分で「結果が分からない」を作らないため）。
- 本文は種類・題名・状態・追跡IDだけで、例外の文言・パス・要求の値を入れない（閲覧の失敗で患者IDや患者情報を返さない）。
- `lock_timeout` は5秒（作業の単位がトランザクション限りで設定する）。監査の連鎖のロックは1件の書き込みの間だけ持たれるので通常の待ちは短い。5秒は画面で待てる上限として仮に置いた。架空のデータの負荷での測定は M4 の性能の確認で見直す。

### 12.6 検索・出力・抽出・検証のAPI（`/api/admin/audit`）

- 管理者の職種だけの操作 `audit.read`（検索・出力・抽出）と `audit.verify`（検証）。監査のモジュールは Access を参照しないので、方針の名前（`AuditModule.ReadPolicy`・`VerifyPolicy`）だけを決め、Access が操作の認可を当てる。拒否は `authorization.denied` として記録される。
- `GET /api/admin/audit`：条件は `patientId`、`staffId`（操作した利用者のID。記録の `actor_user_id`）、`from`・`to`（ISO 8601、時差つき。[from, to)）、`action`、`kind`（`audit`・`auth`、既定 `audit`）。条件は AND。`limit`（既定100、上限1000）と `offset`。新しい順。医療機関の指定（`tenantId` など）は読まない。検索したこと自体を `audit.viewed` として残す。
- `GET /api/admin/audit/export`：同じ条件で CSV。5万件を上限にし、超えたら `X-Zero-Truncated: true`。表計算ソフトで式として読まれないよう、符号の欄の先頭の `=`・`+`・`-`・`@` には `'` を付ける。`audit.exported` を残す。
- `GET /api/admin/audit/screening?rule=…`：条件による抽出（NFR-019 の2）。`audit.screened` を残す。
  - `after_hours`：医療機関が設定した業務時間（設定 `audit.screening.after_hours` = `{ start: "HH:mm", end: "HH:mm", timeZone }`）の外に行われた、患者IDのある記録。
  - `bulk_view`：同じ利用者が、設定した分数の間に設定した人数以上の別々の患者を開いた閲覧（設定 `audit.screening.bulk_view` = `{ patients: 2〜1000, minutes: 1〜1440 }`）。
  - `reset_and_enrol`：同じ管理者が、同じ利用者（自分以外）のパスワードの再設定と、2つ目の要素の登録・再登録の両方を行った記録（`docs/specs/authorization.md` 7.1節）。値を持たない固定の条件。
  - 条件の値は決めていない（OQ-16）。設定がなければ `after_hours`・`bulk_view` は何も拾わない。試験は架空の設定例（09:00〜18:00、10分に5人）を入れるだけ。
- `POST /api/admin/audit/verify`（`{ kind }`）：3.3節の順序で検証し、`anomalies`（番号と種類）、`verifiedThroughSeq`、`checkpointSeq`（異常がなかったときだけ）、`truncated`、`limitation`（12.1）を返す。異常は1000件で数えるのをやめる（番号の大きく飛んだ記録1件の欠番を数えるときも、上限で止める）。記録は1件ずつ読みながら確かめ、全件をメモリに持たない（`ChainVerification`）。ただし1回の要求で1から末尾までを読むことと、その間トランザクションを持つことは変わらない。前の要約値から先だけを読む形は、要約値の定期の作成（12.9）と一緒に考える。

### 12.7 監査の設定

設定のモジュール（ADR-0014）がまだないので、Access の仮の置き場所 `PUT /api/settings/{key}` が、自分の知らないキーを Kernel の口 `ITenantSettingWriter` を持つモジュールに渡す。監査のモジュールは次のキーを持つ。変更は `audit.setting_change`（追記だけ。最も新しい revision がいまの値）に、理由と一緒に残し、監査ログには `settings.changed`（対象は変更の記録の行のID）を残す。キーは tenant-settings.md 7節の名前と違う仮の名前で、設定のモジュールを作るときにそろえる。

本文は `{ "value": …, "useDefault": false, "expectedRevision": <いまの revision>, "reason": "…" }`（既定値に戻すときは `value` を送らず `useDefault: true`）。`expectedRevision` がいまの revision と違えば 409（応答の `revision` がいまの値）、値の形が違えば 400 で、どちらも変更の記録も監査の記録も増えない。いまの値と revision を読む口はまだない（`GET /api/settings` は権限の設定だけを返す）。設定のモジュール（ADR-0014）で読む口を作る。それまでは、最初の保存は `expectedRevision: 0` で送り、409 の応答の `revision` で読み直す。

| キー | 値 | 既定 |
| --- | --- | --- |
| `audit.access_reason_required` | 真偽（tenant-settings.md 7.1 の `audit.unreceived_patient_access_reason` に当たる） | false（理由を選ばせない。記録は必ず残る）。保存値が読めなければ厳しい側（選ばせる） |
| `audit.screening.after_hours` | 業務時間 | 条件なし |
| `audit.screening.bulk_view` | 人数と分数 | 条件なし |

権限の設定（`access.permission_setting`）の変更も、`settings.changed` として監査ログに残す。#84 の実装Fからは、申請が承認されて設定が変わったときに残り、行為者は承認した管理者、対象はその申請（`staff_change_request`）になる。それより前の記録は、対象の ID が空（変更の記録の行が uuid でないため）。

### 12.8 起動時の確かめ（#105 の申し送りの見直し）

監査ログの表（`AuditModule.AppendOnlyTables`）に `zero_app` が UPDATE（列単位を含む）・DELETE・TRUNCATE・TRIGGER のどれかを持てば（TRUNCATE・TRIGGER は PR #140 のコードレビューで足した。直接の付与は6でも止まるが、ロールの継承で持つ場合もここで表ごとに確かめる）、起動時の確かめの7として起動を止める（`docs/specs/db-roles.md` 7節）。表の名前はモジュールのコードから渡す。性格「監査ログ」を関門のファイル `DatabasePrivilegeRules` に足すことは、関門のファイルの変更なので実装の PR では行っていない（PM が `gate-change-approved` と独立レビューで足す。権限の一覧 `DatabasePrivilegeManifest` の性格も同時に写す）。

### 12.9 まだ作っていないもの

- 要約値の定期の作成（3.3節の「既定1時間ごと」）：検証を実行したときだけ作る。定期の処理は、医療機関ごとに範囲を作って回す部品（tenant-isolation.md 3.3節の最後の項）と一緒に作る。それまでの検出の遅れの上限は、管理者が検証を実行する間隔になる。
- 医療機関に結びつかない事象の記録（存在しない医療機関コードでのログイン失敗。m2-modules.md 6節）：表を作っていない。いまは記録しない（アプリのログに種類だけ）。回数制限とまとめ方（T-11）と一緒に作る。
- 拒否の記録（`access.authorization_denial` と監査ログの `authorization.denied`）の件数・保存期間の上限（PR #125 の R-3）：保存期間（R-01、NFR-034）が決まってから、ADR-0012 の見直しと一緒に決める。
- NFR-019 の3（条件に当たったときの通知）：本番前の段階。
- 検証は連鎖の全体を一度に読む（記録の数に比例してメモリを使う）。記録が多くなったら、要約値から先だけを検証する形にする。
