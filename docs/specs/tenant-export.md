# 医療機関単位の書き出しと、空の DB への取り込みの小さな実演

- チケット：#274（リスクA、データの移行・復元）
- 関連する要求：Notion 01 の成功の判断基準（全量移行・復元と別環境での運用の実演）、Notion 03 の受入条件（新規開業と承継の移行を別々に検証する）、REQ-703・NFR-015（医療機関ごとの分離）、NFR-016（監査）、NFR-017（改ざんの検出）、NFR-060 の1（初期の管理者）・NFR-006（管理者の再設定）・NFR-003（パスワードの条件）（6.3節）
- レビュー：6.3節は認証の約束に触れるので、設計・コードのレビューに加えてセキュリティのレビューを受ける
- 関連する ADR：ADR-0002、ADR-0003（業務データモデルが正本。標準で表せないものも独自の公開形式で全量を書き出す）、ADR-0004、ADR-0012（監査とハッシュ値の連鎖）、ADR-0013（DB の利用者）、ADR-0015（行単位のセキュリティ）、ADR-0016（モジュールをまたぐ実在の確認）、ADR-0022（患者の識別子と版）、ADR-0023（受付・記録のモジュール）、ADR-0024（記録の確定した版）、ADR-0028（この設計メモの判断。新規）、ADR-0036（処方とマスタ）、ADR-0039（処方を範囲に足すときのマスタの参照。15節）、ADR-0044（診療支援層の保存先を本体の書き出しの部分にする。17節）
- 関連する調査：`docs/research/e1-fhir-jpcore-roundtrip.md` 6節の1・2
- 関わるチケット：#447（処方を範囲に足す。15節）、#560（診療支援層の保存先を範囲に足す。17節）、#307（FHIR の変換。境界をそろえる）、#273（継続管理の通し。11節）、#272（代表症例）

用語：

- **書き出し（エクスポート）**：1つの医療機関のデータを、ZERO の外へ持ち出せるファイルの集まりにすること。
- **取り込み（インポート）**：書き出したファイルの集まりを、別の DB に入れること。
- **形（フォーマット）**：書き出したファイルの中身の決まり。版の番号を付ける。
- **項目の種類**：形の中のデータの種類（例：`patients.demographics_version`）。1つの種類が1つのファイルになる。
- **作り直す**：書き出さず、取り込み先で、書き出した他のデータから決まった規則で計算して作ること。

## 1. 目的と利用場面

### 1.1 目的

M2.5 で作った患者・受付・記録のデータを、欠けなく持ち出し、空の DB に戻せることを、今のうちに一度確かめる。作るほど、持ち出せない形が後から見つかったときの直しが大きくなるため（#274 の目的）。

この実演で約束するのは次の3つで、どれも M4 の全量書き出しにそのまま引き継ぐ。

1. 書き出しの形（版の番号つき）。独自の公開形式を正本にし、FHIR への変換は別に境界で行う（ADR-0003、E1 6節の1・2）。
2. データの種類ごとに、書き出す・書き出さない・作り直すの区別（4節）。
3. 元と取り込み先を比べる項目と、医療機関の分離の確かめ方（7節・8節）。

### 1.2 利用場面（この実演の範囲）

| 場面 | 誰が | この実演で |
| --- | --- | --- |
| 復元の演習：同じ版の ZERO を新しい環境に立て、書き出したものを戻す | 運用する人（開発の段階では担当と CI） | 作る（主な場面） |
| 別の環境への引っ越し（同じ版の ZERO） | 運用する人 | 同じ仕組みで足りる。手順書は `docs/operations/moving.md`（#1633） |
| 承継の移行（他の製品から来たデータ） | 運用する人 | 作らない。M4 で別の検証にする（ROADMAP の M4） |
| 新規開業の初期設定（空から始める） | 運用する人 | 作らない。M4 で別の検証にする（ROADMAP の M4） |
| 患者に渡す・他の医療機関に送る | 職員 | 作らない（FHIR の変換。#307） |

書き出しと取り込みは、運用者の手順（起動の引数）として作り、HTTP の API と画面は作らない（`src/Zero.Api/OperatorCommands.cs` の `--create-tenant` などと同じ形）。全患者の情報を一度に持ち出す操作を、職員の権限の一覧（REQ-701）に足すかどうかは、画面を作る M4 で決める。

## 2. 比べた案と選んだもの

### 2.1 書き出しの形

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 独自の公開形式：目録（`manifest.json`）と、項目の種類ごとに1ファイルの NDJSON（1行に1つの JSON） | 項目の種類ごとに読める・数えられる・検証できる。行の順を決めれば同じデータから同じバイト列が出るので、書き出し直しての比較に使える。件数が増えても1行ずつ読める（M4 で量が増えたとき） |
| B | 1つの大きな JSON | 全部を一度に読まないと検証できない。量が増えると扱えない |
| C | DB のダンプ（`pg_dump`） | 表と列の内部の形がそのまま約束になり、モジュールの中身を変えるたびに形が変わる。行単位のセキュリティの下で1つの医療機関だけを切り出す仕組みがない。公開形式にならない（ADR-0004 の「データ形式の公開」） |
| D | FHIR（Bulk Data の NDJSON）を正本にする | E1 で、ZERO の中だけの項目（登録の要求ID、重複の確かめの結果など）と SOAP の欄の区別・確定日時に、標準の載せ先がないことが分かった。独自の拡張だらけになり、受け手の役にも立たない（E1 6節の2）。FHIR は #307 で境界の変換として別に作る |

### 2.2 識別子と医療機関ID

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 内部のID（`PatientId` など）と医療機関IDを、書き出しでも取り込みでもそのまま保つ | 参照（受付→患者、記録→受付）を付け替えずに済み、付け替えの誤りで別の患者に結び付く危険がない。外で ZERO のIDを持っている相手（#273 の診療支援層など）の参照も、移った後に有効なまま。UUID なので別の医療機関とぶつかることは実際上なく、ぶつかったら取り込みを拒む |
| B | 取り込みで新しいIDを振り、対応表で付け替える | 承継の移行（他の製品から来る）では要るが、それは M4 の別の検証。付け替えは患者の取り違えの経路を新しく作る |

医療機関の項目は、各行に持たせない。目録に1つだけ書き、どの項目もその医療機関のものとして取り込む（形の上で、2つの医療機関のデータを1つの書き出しに入れられない。8節）。

### 2.3 監査ログの扱い

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 書き出す（ハッシュ値ごとそのまま、記録庫として）。取り込み先の稼働中の連鎖には入れない。取り込み先は新しい連鎖を始め、最初の記録に取り込みを残す | 書き出した記録庫は、連鎖の検証の部品でそのまま検証できる。稼働中の連鎖に「計算済みのハッシュ値を持つ記録を書く口」を作らずに済む（作ると、資格情報を奪った者が過去の記録を偽る経路になる。ADR-0012 の決定4） |
| B | 取り込み先の監査の表に、番号とハッシュ値ごとそのまま入れ、続きから連鎖を伸ばす | 取り込み先で過去の記録も検索できるが、上の「偽る口」が要る。医療機関IDが変わる移行（M4 の承継）では連鎖が壊れる |
| C | 書き出さない | ADR-0003 の「全量を書き出せる」に反する。監査ログの保存の義務を果たせない |

取り込み先で過去の監査ログを検索できるようにするか（別の表に読み取りだけで入れるか）は M4 で決める（12節の1）。

### 2.4 認証のデータ

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 利用者の識別（利用者ID・氏名・職種と、その変更の履歴）だけを書き出す。パスワードのハッシュ値と二要素認証の秘密は書き出さず、取り込み先で作り直す（再発行） | 書き出したファイルは持ち運ぶものなので、秘密を入れると、ファイル1つで全職員の二要素認証が破られ、パスワードのハッシュ値も手元で総当たりされうる。作り直しの手間は、移行が稀であることと見合う |
| B | 秘密も書き出す（ファイルを暗号化する） | 鍵の受け渡しの仕組みが新しく要る。暗号化しても、取り込み先が鍵を持つ限り露出は同じ |

### 2.5 書き出しと取り込みの置き場所

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 各モジュールが自分の項目の種類の書き出しと取り込みを受け持つ（公開の口）。順番に呼ぶまとめ役は `Zero.Api` の運用者の手順に置く | ADR-0002（他のモジュールの表を読み書きしない）を崩さない。取り込みの検証は、通常の書き込みと同じ型と DB の制約を使える |
| B | 新しいモジュール（例：Portability）が全部の表を読む | 他のモジュールの表を直接読むことになる（ADR-0002 違反） |
| C | SQL で全スキーマを読む外の道具 | 同上。行単位のセキュリティを越える利用者が要る |

## 3. モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Kernel` | 書き出し・取り込みの口の型（`ITenantPortableSection` など。表を持たない）、NDJSON の読み書きの共通部品（3.2節の決まり）、読み取りだけの一貫した時点で読む作業の単位（6.1節） |
| `Zero.Modules.Tenancy` | 目録の医療機関の情報。取り込み先での医療機関の作成と有効化（運用者の操作。`docs/specs/m2-modules.md` 4節の例外の1つ目「医療機関の作成」の中に入る）。今の `CreateTenantAsync`（IDを `TenantId.New()` で振り、有効で作る）と `--create-tenant` は流用しない（流用するとIDが変わり、2.2節の約束が崩れる）。新しく2つの運用者の口を足す：「IDと作った日時を指定して、無効の状態で作る」（`TenantImports.CreateInactiveTenantAsync`。取り込みの作業の単位の中で書く。#1634）と「有効にする」（`TenancyModule.ActivateTenantAsync(owner, TenantCode)` と `--activate-tenant <医療機関コード>`。無効にした医療機関を戻す口。取り込みは自分のトランザクションの最後に有効にするので使わない。#1634） |
| `Zero.Modules.Access` | 項目の種類 `access.*`（利用者の識別、職員、職種の変更の履歴）。認証の情報の作り直し（再発行を待つ状態で作る。6.3節）と、取り込んだ管理者を戻す運用者の口（6.3節） |
| `Zero.Modules.Patients` | `patients.*` |
| `Zero.Modules.Reception` | `reception.*`。受付のいまの状態と、同じ患者・同じ日のロックの行を作り直す |
| `Zero.Modules.Records` | `records.*` |
| `Zero.Modules.Audit` | `audit.*`（記録庫）。書き出しと取り込みの操作そのものの監査の記録 |
| `Zero.Api`（運用者の手順） | `--export-tenant`・`--import-tenant` の受け付け、目録とファイルの検証、モジュールを依存の順に呼ぶこと、一時フォルダからの入れ替え |

口（名前と引数は実装で決めてよい）：

```csharp
// Kernel。医療機関は ITenantContext から決まり、引数に取らない（m2-modules.md 4節）。
public interface ITenantPortableSection
{
    string Section { get; }                      // 例："patients"
    IReadOnlyList<PortableItemType> ItemTypes { get; } // 項目の種類と、行の並べ方の鍵
    Task ExportAsync(IPortableWriter writer, CancellationToken ct);
    Task ImportAsync(IPortableReader reader, CancellationToken ct);
}
```

- 呼ぶ順は ADR-0023 の依存の向きに従う：Tenancy → Access → Patients → Reception → Records。Audit の記録庫は最後に検証だけ行う（6.2節）。
- モジュールをまたぐ参照は、取り込むモジュールが、持ち主のモジュールの公開メソッドで確かめる（ADR-0016）。確かめるのは実在だけではない。参照どうしの組み合わせ（同じ患者を指しているか）も確かめる（3.3節）。取り込みは1つのトランザクションで依存の順に入れるので、先に入れた項目はその中で見える。行単位のセキュリティにより、見えるのは取り込み中の医療機関の行だけになる（8節の5）。件数が多いと1件ずつの確かめは遅いので、まとめて確かめる公開メソッド（例：`IPatientDirectory.ExistAllAsync`、`IEncounterDirectory.GetPatientsAsync`）を足してよい。
- BillingLink は v1 の範囲外（4節）。BL-7（#433）で範囲に足す（14節。呼ぶ順は 14.3）。
- Orders（処方）は #447 で範囲に足す（15節。呼ぶ順は Records の後、BillingLink の前。15.3）。
- CareSupport（診療支援層の保存先 `care`）は #560 で範囲に足す（17節。呼ぶ順は BillingLink の後、Audit の前。17.3）。

実装（#274）で決めた名前：口は `Zero.Kernel.Portability.ITenantPortableSection`（`Section`・`ItemTypes`・`ExportAsync`・`ValidateAsync`・`ImportAsync`。`ValidateAsync` は何かを書く前の確かめで、監査の記録庫の検証と管理者の有無を受け持つ）。まとめて確かめる公開の口は `IPortableStaffCheck`（Access。職員の実在と時点の職種）、`IPortablePatientCheck`（Patients。患者の実在、患者と基本情報の版の組と時点）、`IPortableEncounterCheck`（Reception。受付の患者・診療日・取消かどうか）。NDJSON の読み書きは `PortableFolderWriter`・`PortableFolderReader`（Kernel）。

### 3.1 運用者の手順

```
Zero.Api --export-tenant <医療機関コード> <書き出し先のフォルダ>
Zero.Api --import-tenant <書き出したフォルダ> [--clock-tolerance-minutes <10〜1440>]
Zero.Api --activate-tenant <医療機関コード>                     （有効にし直す。10節）
Zero.Api --reissue-imported-admin <医療機関コード> <利用者ID>   （取り込んだ管理者を1人ずつ戻す。6.3節）
```

- 接続：読み書きは実行用の利用者（`zero_app`）で、作業の単位を通して行う。追記だけの表には INSERT しかできないので、取り込みが誤って既存の行を書き換えることがない（ADR-0013・0024）。医療機関の作成と有効化だけは、今の `--create-tenant` と同じく移行用の利用者で行う。
- 医療機関の決め方：書き出しは、医療機関コードから有効な医療機関を引き、`ITenantContext` に1回だけ設定する（ログインの入口と同じ「未設定から設定済みへ1回だけ」。`docs/specs/tenant-isolation.md` 3.1節）。取り込みは、目録の医療機関IDで設定する。
- 書き出し先のフォルダは、空か存在しないものに限る。フォルダは所有者だけが読み書きできる権限（0700、ファイルは 0600）で作る。書き出したものは全患者の情報を含む（暗号化は M4。12節の4）。
- 職種の変更の履歴の番号（`access.staff_role_change.id`。DB 全体で1つの連番）は、2.2節の「IDをそのまま保つ」の例外として、取り込み先の連番（IDENTITY）で振り直す（#384）。書き出しの番号は、その医療機関の中での並びの順（同じ時点の変更の前後。`StaffRoleTimeline`・職種の変更の履歴の API は番号の順に並べる）を決めるのにだけ使い、番号の順に入れる。この番号を指す表はない（ほかの表の参照は職員・利用者の UUID だけ）ので、付け替えは要らず、2.2節の B の取り違えの経路は生まれない。書き出したまま入れる作りをやめた理由：番号は書き出した側が自由に書けるので（12節の4）、書き出したまま入れて連番をその後に進めると、細工した書き出しが連番を使い切らせて、すべての医療機関で職種を変えられなくする。上限を置いても、上限ちょうどの番号で連番を進めた後に取り込み先で振られる番号は上限を超え、その後はどの医療機関の正しい書き出しも取り込めなくなる（上限の値によらない。#394 のレビュー）。振り直せば、取り込みが連番を進めるのは入れた行の数だけで、通常の書き込みで振られた番号は必ず次の取り込みで受け付けられる。連番をトランザクションの外で進める手順（setval）もなくした。トランザクションの中で取り込みが失敗したときは、取り込みの中で引いた番号（行の数だけ）が飛ぶだけになる。6.2節の1〜3 の検証では、番号が 1 以上 2^53−1（9007199254740991。`AccessModule.MaxImportedRoleChangeId`）以下で、書き出しの中で重ならないこと（`value.out_of_range`・`value.duplicate`）と、職種の変更の行のほかの決まり（職員・変更した利用者の実在、履歴のつながり、変更した時点の管理者の職種）を確かめ、反すれば何も書かずに拒む。範囲は、通常の書き込みでは出ない番号（0 以下）とありえないほど大きな番号を入力の誤りとして拒むためのもので、取り込み先の連番を守るためのものではない。取り込み先が空であることは強制しない（空でない DB への取り込みも通る。8節の4）。そのため、取り込み先での番号は元の DB の番号と一致するとは限らない（7.1節の (1)(3)）。
- 監査の行為の名前は `tenant_export`・`tenant_import`・`imported_admin.reissued`（6.1・6.2・6.3.2節の文字列のまま）。点を含まない2つのために、行為の符号の形を「点で区切った1つ以上の語」に広げた（`AuditAction`）。
- 出力するのは、項目の種類ごとの件数と、書き出しID・ファイルのハッシュ値だけ。ただし、取り込みが成功したときに、拒まずに入れた食い違い（`docs/specs/appointments.md` 5.3 の、受付を取り消した受診とつながる「受診済み」の予約）があれば、その予約のIDと規則の符号（`reception.appointment_encounter_cancelled`）を出す（値・患者の情報は出さない）。患者の情報を標準出力・ログに出さない。取り込みの失敗の理由は「どのファイルの何行目の、どの項目が、どの規則に反したか」までにし、値を出さない。

### 3.2 決まった書き方（共通部品）

- 文字コードは UTF-8（BOM なし）、改行は LF、1行に1つの JSON オブジェクト。
- 項目名は小文字で始まる camelCase。どの項目も必ず書き、値がないときは `null` と書く（省略を「書き忘れ」と区別するため）。
- 日本語などは `\uXXXX` に置き換えずにそのまま書く（制御文字と `"` `\` は JSON の決まりどおりに逃がす）。目で見て確かめられ、生の本文での漏れの検査が正しく効く（`docs/process/lessons.md` の #218 の(1)）。
- 日時は UTC の RFC 3339 で、秒の小数は6桁（PostgreSQL の精度。例：`2026-12-05T01:02:03.456789Z`）。日付は `YYYY-MM-DD`。UUID は小文字のハイフンつき。ハッシュ値は小文字の16進。
- 文字列は保存されている値のまま書き、形をそろえない（氏名の全角空白、7桁の郵便番号のまま。形をそろえるのは FHIR の境界だけ。E1 6節の6、#307）。
- 行の順は、項目の種類ごとに決めた鍵（5節の表の「並べ方」）の昇順。同じデータからは同じバイト列が出る。

### 3.3 取り込みで確かめること（参照の組み合わせと、通常の書き込みの判断）

通常の書き込みでは、アプリが他の値から決めるために食い違いようがない値がある（例：記録の患者は、受付から決める。`RecordsEndpoints` が `IEncounterDirectory` から受付を引く）。取り込みでは、ファイルにそれぞれの値が別々に書かれているので、細工や書き出しの不具合で食い違った行がそのまま入りうる。DB の制約（同じモジュールの中の複合の外部キー）が確かめないものを、取り込むモジュールが次のとおり確かめる。どれかに反したら、取り込み全体を取り消す（10節）。

**(A) モジュールをまたぐ参照の、実在と組み合わせ**（患者の取り違えの経路を塞ぐ。必ず確かめる）

| 取り込む項目の種類 | 参照 | 確かめること | 使う公開の口（持ち主） |
| --- | --- | --- | --- |
| `reception.encounter` | `patientId` | 患者が実在する | Patients |
| `records.clinical_record` | (`encounterId`, `patientId`) | 受付が実在し、**その受付の患者が `patientId` と同じ** | Reception（受付の患者をまとめて返す口を足す） |
| `records.record_version` | (`patientId`, `patientDemographicsVersion`) | その患者の基本情報の版が実在する（**別の患者の版でない**）。その版の `recordedAt` が版の `finalizedAt` 以前である（確定した時点の版を指すため） | Patients（患者と版の組をまとめて確かめる口を足す） |
| `records.record_version`・`records.record_draft` の `patientId` | 記録の `patientId` | 記録の患者と同じ（Records の複合の外部キー `(tenant_id, record_id, patient_id)` が確かめる。モジュールの中なので DB に任せる） | — |
| 各行の作成者・確定者（`registeredBy`、`recordedBy`、`acceptedBy`、`attendingPhysician`、`changedBy`、`author`、`finalizedBy`、`createdBy`、`removedBy`、`acknowledgedBy`） | `StaffId`（`access.staff_role_change.changedBy` は利用者ID） | 職員（利用者）が実在する | Access |

**(B) 通常の書き込みでアプリが確かめていて、DB の制約にない判断**（取り込みでも確かめ直す）

| 判断 | 通常の書き込みでの場所 | 取り込みでの確かめ方 |
| --- | --- | --- |
| 担当医（`attendingPhysician`）が医師の職種の職員である | 受付の作成（`IStaffDirectory.IsActivePhysicianAsync`、`docs/specs/visit-flow.md`） | 受付の `acceptedAt` の時点の職種で確かめる。時点の職種は、取り込んだ職員の職種と職種の変更の履歴（`access.staff_role_change`）から決める（今の職種で確かめると、後で職種が変わった職員の過去の受付を誤って拒む）。Access に「職員と時点の組をまとめて、その時点の職種を返す」口を足す |
| 記録の作成者・確定者（`author`、`finalizedBy`）が、その時点で記録を書ける職種の職員である | 記録の作成・確定の権限の確かめ（`docs/specs/authorization.md`） | 上と同じく、行の日時の時点の職種で確かめる |
| 同じ受付への記録の作り方の決まり（記録の種類と受付の組、確定できる受付の状態など） | 記録の作成・確定（`docs/specs/visit-flow.md` 6節） | 実装のチケットで、通常の書き込みの判断のうち DB の制約にないものを1つずつ一覧にし、取り込みで確かめるか、確かめない理由（例：その後の状態の遷移で、確定した時点の受付の状態は後から変わるため、時点の状態を履歴から決めて確かめる、など）を書く。一覧はこの節に足す |
| 患者番号の検査用の数字 | 患者の登録（`PatientNumber`） | 専用の型に読むときに確かめる（6.2節の5） |

**(B) の一覧（#274 の実装で書いた。3行目の「1つずつ一覧にし」）**：通常の書き込みのアプリの判断のうち DB の制約にないものと、取り込みでの扱い。「時点の職種」は、職員のいまの職種と職種の変更の履歴から、行の日時の時点の職種を決めたもの（その時点より後の最初の変更の「変更前」。なければいまの職種）。職種で確かめる操作は REQ-701 の表（`PermissionTable`）の行で、「○」と「△」を許す（「△」は医療機関の設定で許せるもので、設定の書き出しが v1 の範囲外のため。医師だけの操作には「△」がない）。拒んだときの規則の符号を括弧に書く。

| モジュール | 通常の書き込みの判断 | 取り込みで |
| --- | --- | --- |
| Access | 職種を変えたのは、その時点で管理者の職種を持つ利用者（操作 `staff.roles.update`） | 確かめる（`role.not_held_at_time`）。同じ時刻の自分の変更は、まだ効いていないとして扱う |
| Access | 職種の変更の「変更後」は次の変更の「変更前」、最後の「変更後」はいまの職種（変更はロックの下で今の職種から作る） | 確かめる（`access.role_history_inconsistent`）。食い違った履歴では時点の職種を決められないため |
| Access | 管理者の職種を持ち、利用状態が有効な職員がいる（6.3.3。利用状態は版36から。版35以下は全員を有効と読む） | 何かを書く前に確かめる（`access.no_admin`） |
| Patients | 登録・基本情報の訂正・訂正後の確かめ終わりは、その時点で操作 `patient.register` を持つ職員、同一人物の疑いの印を付ける・外すのは `patient.duplicate_flag` | 確かめる（`role.not_held_at_time`） |
| Patients | 基本情報の版は患者ごとに1から欠けずに続く（今の版の次の番号で足す） | 確かめる（`patients.version_sequence_broken`） |
| Patients | 「別人として登録」のときに見せた候補は、重複の確かめの結果が `registered_as_distinct` の患者にだけある | 確かめる（`patients.dismissed_without_distinct_registration`） |
| Patients | 患者番号の検査用の数字 | 専用の型 `PatientNumber` に読む（`value.invalid_check_digit`） |
| Reception | 受付を作ったのは、その時点で操作 `appointment.manage` を持つ職員。担当医は医師の職種の職員（`IsActivePhysicianAsync`） | どちらも時点の職種で確かめる（`role.not_held_at_time`）。担当医は医師だけの操作 `record.physician.write` を持つことで確かめる |
| Reception | 診療日は、受け付けた時刻の Asia/Tokyo の日付（同じトランザクションの `now()`） | 確かめる（`reception.service_date_mismatch`） |
| Reception | 状態の遷移は、番号が1から欠けずに続き、決まった遷移（受付→診察中→診察終了→会計待ち、受付・診察中→診察終了、受付・診察中→取消）だけで、前の遷移の「後」が次の「前」 | 確かめる（`reception.status_sequence_broken`・`reception.transition_not_allowed`）。遷移のない受付は、いまの状態を作り直せないので拒む（`reception.status_history_missing`） |
| Reception | 遷移を行ったのは、診察の開始・記録の確定なら医師、受付・取消なら `appointment.manage` を持つ職員 | 時点の職種で確かめる。会計連携へ送った遷移は、Reception の取り込みでは職員の実在だけを確かめ、会計連携の取り込みが、`sourceId` が同じ受付の送信を指すこと（`billing_link.status_source_mismatch`）と、`changedBy` がその送信の `requestedBy` と同じこと（`billing_link.status_changed_by_mismatch`）を確かめる。`requestedBy` は時点の `billing.operate` を確かめてあるので、遷移の書き手の権限もこれで確かめたことになる。通常の書き込みでは、送信と遷移を同じトランザクションで同じ職員が書く（visit-flow.md 6.5。14.5） |
| Reception | 同じ日・同じ診療科の取り消されていない受付があれば、2件目は理由が要る | 確かめない。取り消しの時点と作成の時点の前後で決まる判断で、遷移の履歴の日時と DB の時計の精度に頼ることになり、誤って正しい受付を拒みうる。2件目の理由の有無は値として比べる（7.1節の (1)） |
| Reception | 同一人物の疑いの印のある患者は、確かめてから受け付ける（`identityLinkAcknowledged`） | 確かめない。受付の時点の印の有無は印と外した記録の日時から決まるが、確かめの操作は画面の手順で、取り違えの経路ではないため。値は比べる |
| Reception | 使っている（有効の）診療科だけを選べる | 確かめない。診療科の有効・無効は履歴がなく、いまの値しかないため |
| Reception | 予約から作った受付の予約（`appointmentId`）は、書き出しの中の予約で、予約の患者が受付の患者と同じ（`docs/specs/appointments.md` 5.3節。#368） | 確かめる（`reference.missing`。DB の外部キー `(tenant_id, appointment_id, patient_id)` でも止まる） |
| Reception | 予約の来院・受診済みの出来事の受付は、その予約から作った受付（同じ患者） | 確かめる（`reference.missing`。DB の外部キー `(tenant_id, encounter_id, appointment_id)` でも止まる） |
| Reception | 予約のいまの状態が来院・受診済みなら、最後の出来事の受付は取り消されていない（`appointments.md` 6.2節の 1(c)） | 拒まずに入れ、成功の出力に予約のIDと規則の符号 `reception.appointment_encounter_cancelled` を出す（3.1節。受付の取消が予約の食い違いを残しうるため。`appointments.md` 14節の8） |
| Records | 記録の作成・下書きの保存・確定は、その時点で医師の職種の職員（医師だけの操作 `record.physician.write`） | 時点の職種で確かめる（`role.not_held_at_time`。記録は作成の日時、下書きは最後の保存の日時、確定した版は確定の日時） |
| Records | 下書きの保存・確定は、その記録の作成者だけ。確定者は作成者（DB の CHECK も確定者 ＝ 版の作成者を見る） | 確かめる（`records.draft_author_not_record_author`・`records.finalizer_not_author`） |
| Records | 取り消した受付には記録を作れず、記録のある受付は取り消せない | 確かめる（`records.record_on_cancelled_encounter`） |
| Records | 確定した版は、下書きの中身（4欄・診療の日時・最後の保存の日時）・版の番号・`revision` を写したもので、下書きはその版を指す | 確かめる（`records.version_differs_from_draft`・`records.version_without_draft`） |
| Records | 確定できるのは、診療の日時が受付の診療日の中のときだけ | 確かめる（`records.clinical_at_outside_service_date`）。追記（`physician_addendum`）は除く（別の日に書けるため。`record-addenda.md` 3.5） |
| Records | 追記の元は同じ患者・同じ受付（または同じく受付なし）の医師の SOAP で、指す版はその元の版 | 確かめる（`records.addendum_original_mismatch`・`records.addendum_version_mismatch`。DB の外部キー・トリガーも守る） |
| Records | 取消した元の記録には生きている追記がない | 確かめる（`records.voided_original_has_live_addendum`） |
| Records | 確定できる受付の状態（取消でない）、4欄がすべて空でない | 状態は上の「取り消した受付」で、4欄は DB の CHECK で守る |

職種の変更の日時はアプリの時計（`TimeProvider`）、受付・記録の日時は DB の時計（`now()`）で書かれる。2つの時計がずれていると、職種の変更の前後に書いた正しい行を拒みうるので、時点の職種は**行の日時の前後10分の間のどこかで**要る操作を持っていればよいとする（#1634。運用者は `--clock-tolerance-minutes` で1440分まで広げられる。`tenant-import-retry.md` 7節）。前後の職種は合わせて1つの組にせず、その間に持っていた職種の組を1つずつ照らす。職員の作成の日時より前の行（作られる前の職員が書いた行）は確かめない。同じ理由で、作成の日時（アプリの時計）と行の日時（DB の時計）を比べると、正しい行を拒みうるため。

(B) は、(A) ほど直接の取り違えにはならないが、実装者が個々に判断すると抜けが出やすいので、ここで一覧にする。時点の判断を履歴から決める規則は、7.1節の (1) の比較では見つからない（元の DB に食い違いがないため）ので、8節の5の細工した書き出しで確かめる。

## 4. データの種類ごとの扱い

#274 の受入条件の5つの種類ごとの決定と、今ある表ごとの割り当て。v1 の範囲は「患者・受付・記録と、それが参照する職員・診療科」とする。

### 4.1 種類ごとの決定

| 種類 | 扱い | 理由 |
| --- | --- | --- |
| 診療のデータ（患者・受付・記録） | 書き出す。確定前の下書きも書き出す | 欠ければ記録の欠けになる。下書きは確定前でも医師が書いた内容で、移行で消えれば書き直しになる |
| 業務の履歴（基本情報の版、受付の状態の移り変わり、記録の確定した版、職種の変更、同一人物の疑いの印と外した記録） | 書き出す。履歴から計算できる「いまの状態」の行は作り直す | 履歴が正本で、いまの状態は履歴から決まる。いまの状態を両方書き出すと、食い違ったときにどちらが正しいか決められない |
| 監査ログ | 書き出す（記録庫として、ハッシュ値ごとそのまま）。取り込み先の稼働中の連鎖には入れず、記録庫として検証する。取り込み先は新しい連鎖を始め、最初の記録に取り込みを残す | 2.3節。ハッシュ値の計算には医療機関IDと番号が入っているので、そのまま残せば元の連鎖として検証できる |
| 認証のデータ（パスワードのハッシュ値、二要素認証の秘密、一時パスワード、失敗の数とロックの状態） | 書き出さない。取り込み先で作り直す（取り込んだ利用者は、再発行を待つ状態で作る。ログインはできない。取り込んだ管理者は全員を運用者の口で戻し、管理者でない職員は戻した管理者が再発行する。6.3節） | 2.4節 |
| 一時的な状態（セッション、パスワードの再設定の記録、ログインの接続元の状態、同じ患者・同じ日のロックの行） | 書き出さない。ロックの行は作り直す | 移った先で意味がない（セッションは移った時点で切れるべき）。ロックの行は受付の作成の正しさに要るので、受付から数え直す |

### 4.2 表ごとの割り当て（v1）

「書き出す」の表は、すべての列を書き出す。ただし「書き出さない列」に挙げた列を除く。医療機関ID（`tenant_id`）は各行に書かず目録に1つだけ書く（2.2節）。

| スキーマ.表 | 扱い | 項目の種類・作り直しの規則・書き出さない理由 |
| --- | --- | --- |
| `tenancy.tenant` | 書き出す（目録） | 目録の `tenant`（ID、コード、表示名、作った日時）。状態は書かない（取り込み先では、取り込みが終わってから有効にする） |
| `access.user_account` | 一部を書き出す | `access.user`：ID、利用者ID（ログインに使う名前）、氏名、作った日時、利用状態とその版番号・資格情報の版番号・最後のログイン（版36から。32節）。書き出さない列：`password_hash`、`must_change_password`、`temporary_until`、`temporary_issued_by`、`second_factor_secret`・`second_factor_enrolled_by`・`second_factor_last_step`、`unfamiliar_failure_count`・`unfamiliar_window_started_at`・`unfamiliar_locked_until`（認証のデータ）と、6.3節で足す `credential_status`（取り込み先で決まる状態）。取り込みでは、再発行を待つ状態（6.3節）の値で作り直す |
| `access.staff` | 書き出す（登録した人は版39から。35節） | `access.staff`。書き出さない列：`register_request_id`（登録の送り直しの照らしにだけ使う番号） |
| `access.staff_role_change` | 書き出す | `access.staff_role_change` |
| `access.user_usage_change` | 書き出す（版36から。32節） | `access.user_usage_change` |
| `access.staff_change_request`・`access.staff_change_decision` | 書き出す（版38から。34節） | `access.staff_change_request`・`access.staff_change_decision` |
| `access.approval_policy`・`access.approval_policy_change` | 範囲外（設定） | 取り込んだ先は「兼務を認めない」から始める（`staff-administration.md` 14節） |
| `access.session`、`access.password_reset`、`access.login_source_state`、`access.login_source_cleanup` | 書き出さない | 一時的な状態・認証のデータ |
| `access.auth_event`、`access.authorization_denial`、`access.second_factor_change`、`access.operator_account_action`、`access.user_notice_ack` | v1 の範囲外 | 認証と認可の出来事の履歴（`second_factor_change` は 35節。`operator_account_action` は、運用者がロックを解いた・管理者を戻した理由と、認めた接続元。`user_notice_ack` は、本人が知らせを確かめた記録。`staff-administration.md` 5.8・5.10・14節）。監査の記録庫と同じ扱いにするかを M4 で決める（12節の1） |
| `platform.environment_event`、`tenancy.tenant_origin`、`access.recovery_opening`、`access.recovery_reviewer`、`patients.patient_number_recovery` | 範囲外 | 写しから戻した環境かどうかと、その門を開けた記録（#1643、`db-backup-restore.md` 5.2）。環境に結び付くもので、移した先では、移した先の記録から始める。目録の `scope.excluded` の `auth_history` に載る |
| `access.auth_setting`、`access.auth_setting_change`、`access.permission_setting`、`access.permission_setting_change`、`access.security_review`、`audit.setting_change` | v1 の範囲外 | 医療機関の設定と、設定を確かめた記録（`staff-administration.md` 14節・21.7節）。設定の書き出しは、設定の画面を含めて M4 で範囲に足す。v1 の取り込み先は既定の設定で動く |
| `patients.patient` | 書き出す | `patients.patient` |
| `patients.patient_number_counter` | 書き出す | `patients.patient_number_counter`（1行）。患者番号の最大値から計算できるが、将来、破棄の手順（ADR-0013）で患者が消えると最大値が下がり、同じ患者番号を別の患者に振り直す危険があるので、作り直さず書き出す。取り込みでは「書き出した値」と「取り込んだ患者番号の最大の本体」の大きいほうにする |
| `patients.demographics_version` | 書き出す。`name_kana_key` だけ作り直す | `name_kana_key` は `name_kana` から決まる検索用の鍵。取り込み先の規則で作り直す |
| `patients.registration_dismissed_candidate` | 書き出す | E1 の「別人として登録のときに見せた候補」 |
| `patients.correction_review_acknowledgement` | 書き出す。`change_kind` は書かない | `change_kind` は常に `identity_correction`（CHECK）で、取り込みで入れる |
| `patients.identity_link` | 書き出す | |
| `patients.identity_link_removal` | 書き出す。`patient_low`・`patient_high` は書かない | 外した印（`link_id`）から決まる。取り込みで印から入れ、複合の外部キーで一致を DB が確かめる |
| `reception.department` | 書き出す | 受付が参照する |
| `reception.encounter` | 書き出す | |
| `reception.encounter_status_change` | 書き出す | `source_id` のうち会計連携（`cause = 'billing_submitted'`）を指すものは、範囲外の参照として値のまま保つ（目録の `externalReferences`）。遷移の主体の種類 `changed_by_kind`（`staff`・`system`）は形の版5で足した。版4以下の行は `staff` として読む（`docs/specs/billing-automation.md` 15.3）。手での戻し（`cause = 'manual_revert'`）の二重送信の鍵 `request_id` は形の版21で足した（#545、`reception-list-remaining.md` 10節）。版20以下の行は `requestId` なしで読み、手での戻しの行を持たない |
| `reception.setting_change` | 書き出す（`reception/setting_change.ndjson`。#545、形の版21） | 受付の設定の変更の記録（状態の表示名 `reception.status_labels`。`reception-list-remaining.md` 6.3）。`billing_link.setting_change` と同じ形。取り込みでは 6.3 の検証を値に当て、通らない行があればファイル全体を拒む。いまの値は最新の `revision` の行から決まる（作り直す表はない） |
| `reception.encounter_state` | 作り直す | 受付ごとに、遷移の番号が最大の行から：`status` ＝ その `to_status`、`last_sequence` ＝ その `sequence`、`updated_at` ＝ その `changed_at` |
| `reception.patient_day` | 作り直す | `encounter_count` ＝ 同じ患者・同じ受診日の受付の件数（取り消した受付も含む。今の書き込みが作成のたびに1足すのと同じ数え方） |
| `records.clinical_record` | 書き出す | |
| `records.record_draft` | 書き出す | 確定した後の下書きの行も書き出す（`finalized_version_id` で確定した版を指す） |
| `records.record_version` | 書き出す | |
| `records.record_draft_quotation`・`records.record_version_quotation` | 書き出す（形の版29。#535） | O欄への引用（外した引用も）。29節 |
| `records.record_version_print`・`records.record_version_print_lab_link` | 書き出す（形の版37。#550 の D） | 記録の版を刷った事実と、そのとき生きていた検査結果の結び付け。33節 |
| `audit.audit_entry`、`audit.chain_checkpoint` | 書き出す（記録庫） | `audit.audit_entry`・`audit.chain_checkpoint`。取り込み先の表には入れない（4.1節） |
| `patients.background_entry`、`patients.allergy_entry_version`、`patients.medical_history_entry_version`、`patients.outside_medication_entry_version`、`patients.background_section_event` | 書き出す（形の版31。#609） | アレルギー・既往歴・他院の処方薬の件・版・区分の台帳（#89、`docs/specs/patient-background.md` 4節）。全部の列を書き出す。項目の種類と取り込みの確かめは 30節 |
| `patients.insurance`、`patients.insurance_version`、`patients.insurance_verification`、`patients.insurance_review_acknowledgement` | 書き出す（形の版13。#612） | 保険の記録（#90、`docs/specs/insurance.md` 4節・8節）。全部の列を書き出す。今の版は作り直さない（版の表だけが正本で、今の版は照会で決まる）。項目の種類と取り込みの確かめは 19節。#90 の最初の PR では範囲の外（`excluded` の `patient_insurance`）に置き、#612 で範囲に足した |
| `billing_link.insurance_combination_link`、`billing_link.insurance_combination_member`、`billing_link.insurance_combination_link_removal` | 書き出す（形の版13。#612） | 保険の組合せ番号とレセコンの番号の対応（#611、`docs/specs/insurance.md` 9節）。指す先の保険の4表と一緒に範囲に足した（4表だけ足すと対応が黙って欠ける）。全部の列を書き出す。19節 |
| `orders.*` | v1 の範囲外 → #447 で処方、#554 で病名を範囲に足す | 処方の6つの表は書き出す。マスタの行は書き出さず、版の参照だけを書く。表ごとの割り当てと項目の種類は 15.4。病名の4つの表は #554 で範囲に足す（16.4）。検査は下の3行 |
| `orders.lab_test` | 書き出さない（`notExported` の `order_masters`） | 検査マスタの行（#532）。版の参照だけを `orders.master_reference`（`kind = 'lab'`）に書く（ADR-0039。15.4 のマスタの行と同じ） |
| `orders.lab_set`、`orders.lab_set_item`、`orders.lab_order`、`orders.lab_order_content`、`orders.lab_order_item`、`orders.lab_order_draft`、`orders.lab_order_version`、`orders.lab_order_cancellation` | 書き出す（`orders/<表の名前>.ndjson`。#733、形の版16） | 検査のセットと検査の指示（#532、`lab-orders-and-nutrition-requests.md` 5.3・5.4）。#532 の実装では範囲の外に置き、#733 で範囲に入れた。表ごとの割り当てと項目の種類は 20.4 |
| `orders.lab_order_number`、`orders.lab_order_number_counter` | 書き出す（`orders/<表の名前>.ndjson`。#1629、形の版41） | 検査の依頼番号と、医療機関ごとの連番（`specimen-collection.md` 3.1・8節）。項目の種類と取り込みの確かめは 37節 |
| `orders.lab_result_source`、`orders.lab_result_import`、`orders.lab_report`、`orders.lab_result`、`orders.lab_result_link`、`orders.lab_result_unlink`、`orders.lab_result_import_rejection` | 書き出す（`orders/<表の名前>.ndjson`。#733、形の版16） | 検査会社・検査結果の取り込みと照合（#533、`lab-results-import.md` 5節）。#533 の実装では検査の指示と同じく範囲の外に置き、#733 で範囲に入れた。表ごとの割り当てと項目の種類は 20.4 |
| `orders.lab_followup_kind`、`orders.lab_followup`、`orders.lab_followup_action`、`orders.lab_followup_withdrawal`、`orders.lab_followup_correction_ack`、`orders.lab_followup_unlink_ack`、`orders.lab_followup_blocked_ack` | 書き出す（`orders/<表の名前>.ndjson`。#949、形の版26） | 検査結果への対応の種類・指示・記録・取り下げ・3つの確かめ（#536、`lab-result-followups.md` 5節・12節）。全部の列を書き出す。#536 の実装では目録の試験の「まだ範囲に入れていない表」に置き、#949 で範囲に入れた。項目の種類と取り込みの確かめは 26節 |
| `orders.nutrition_request`、`orders.nutrition_request_draft`、`orders.nutrition_request_version`、`orders.nutrition_request_cancellation`、`orders.nutrition_request_acceptance` | 書き出す（`orders/<表の名前>.ndjson`。#733、形の版16） | 栄養指導の依頼と受け付け（#537、`lab-orders-and-nutrition-requests.md` 5.5）。#537 の実装が範囲の外（`orders_lab`）のまま #733 より先に入ったので、#733 で検査と同じ版で範囲に入れた（20.2 の A に伴う決まり）。項目の種類と取り込みの確かめは 20.11 |
| `orders.next_visit_guide`、`orders.next_visit_guide_version` | 書き出す（`orders/<表の名前>.ndjson`。#539、形の版19） | 次回の目安と版（`next-visit-guide.md` 5.2・5.5）。全部の列を書き出す。項目の種類と取り込みの確かめは 21節 |
| `orders.prescription_slip`、`orders.prescription_slip_handover`、`orders.prescription_slip_settlement`、`orders.prescription_slip_waiver` | 書き出す（`orders/<表の名前>.ndjson`。#541、形の版27） | 処方箋の発行・交付・始末・「出さない」の記録（`prescription-slips.md` 5節・13節）。全部の列を書き出す。項目の種類と取り込みの確かめは 27節 |
| `documents.template`、`documents.template_version`、`documents.template_field`、`documents.template_choice`、`documents.template_field_lab_item`、`documents.document`、`documents.document_draft`、`documents.draft_field`、`documents.draft_choice`、`documents.draft_source`、`documents.document_version`、`documents.version_field`、`documents.version_choice`、`documents.version_source`、`documents.draft_discard`、`documents.document_cancellation`、`documents.document_notice_ack` | 書き出す（`documents/<表の名前>.ndjson`。#550、形の版34） | 様式と、文書の下書き・確定した版・破棄・取消・確かめの記録（`documents.md` 5節・11節）。医療機関の ID を除く全部の列を書き出す。取り込みの確かめは 31節 |
| `orders.setting_change` | 書き出す（`orders/setting_change.ndjson`。#534、形の版18） | Orders の設定の変更の記録（#534 の `orders.lab_review.highlight_after_days`。#539 の `orders.next_visit_guide.overdue_after_days` も同じ表に入る。`lab-results-review.md` 5.6・12節）。値はキーごとの定義で確かめる |
| `orders.setting` | 作り直す | キーごとに、変更の記録の `revision` が最大の行から（`care.setting` と同じ） |
| `billing_link.*` | v1 の範囲外 → BL-7 で範囲に足す | 会計連携の台帳。#274 の範囲（患者・受付・記録）の外。M3 の区切りで最初に足す（9節）。表ごとの割り当てと項目の種類は 14.4（#433） |
| `care.*` | v1 の範囲外 → #560 で範囲に足す | 診療支援層の継続管理（#273、`docs/specs/care-followup.md`）の台帳・作業・拾った理由・割当と引継ぎ・連絡の記録・抽出の実行・設定・登録の前の照会の記録。#560 で、本体の書き出しの部分 `care` として書き出すと決めた（ADR-0044）。表ごとの割り当てと項目の種類は 17.4。範囲に足すまでは、目録の `excluded` に `care` として載せ、移った先で継続管理の記録が欠けることを利用者と運用者が分かるようにする |
| `platform.instance` | 書き出さない | システム全体の情報で、医療機関のデータではない |

「作り直す」と決めた列・表も、7節の比較で元の値と一致することを確かめる。一致しないなら規則の誤りである。

この表の振り分けは、試験のデータ `tests/Zero.Api.Tests/TenantExport/TenantExportTableCatalog.cs` に写してある（#597）。`TenantExportTableCoverageTests` が、DB のすべての表がそこに1つだけ振り分けられていること（両方向）、「書き出す」の表の項目の種類が実際の書き出しの目録の `files` にあること、「v1 の範囲外」「書き出さない」が目録の `scope.excluded`・`scope.notExported` に載っていること、関門の規則で性格（監査ログ・確定版・保存期間あり）を持つ表を「書き出さない」にしていないことを確かめる。新しい表を作るPRは、移行・権限の一覧と同じPRで、この一覧とこの表に振り分けを足す（足し忘れると、表の名前を挙げて試験が落ちる）。

## 5. 書き出しの形 v1

この節を形の版1の定義とする。形を変えるときは版を上げ、この節に版2の節を足す（5.4節）。リポジトリを公開するとき（#77）に、この節を独立した文書へ移す。

### 5.1 フォルダの中身

```
<書き出し先>/
  manifest.json
  access/user.ndjson
  access/staff.ndjson
  access/staff_role_change.ndjson
  access/user_usage_change.ndjson
  access/staff_change_request.ndjson
  access/staff_change_decision.ndjson
  patients/patient.ndjson
  patients/patient_number_counter.ndjson
  patients/demographics_version.ndjson
  patients/registration_dismissed_candidate.ndjson
  patients/correction_review_acknowledgement.ndjson
  patients/identity_link.ndjson
  patients/identity_link_removal.ndjson
  reception/department.ndjson
  reception/encounter.ndjson
  reception/encounter_status_change.ndjson
  records/clinical_record.ndjson
  records/record_draft.ndjson
  records/record_version.ndjson
  records/record_draft_quotation.ndjson
  records/record_version_quotation.ndjson
  audit/audit_entry.ndjson
  audit/chain_checkpoint.ndjson
```

件数が0の種類も、空のファイルを置く（ない＝書き忘れ、と区別する）。

### 5.2 目録（`manifest.json`）

```json
{
  "format": "zero.tenant-export",
  "formatVersion": 1,
  "exportId": "0b6f…",
  "createdAt": "2026-12-05T01:02:03.456789Z",
  "producer": {
    "application": "ZERO",
    "version": "<アプリの版>",
    "migrations": { "patients": "<最後の移行の名前>", "reception": "…", "records": "…", "access": "…", "audit": "…", "tenancy": "…" }
  },
  "tenant": { "id": "…", "code": "…", "displayName": "…", "createdAt": "…" },
  "scope": {
    "included": ["access", "patients", "reception", "records", "audit"],
    "excluded": [
      { "area": "billing_link", "reason": "v1 の範囲外" },
      { "area": "settings", "reason": "v1 の範囲外" },
      { "area": "auth_history", "reason": "v1 の範囲外" },
      { "area": "care", "reason": "v1 の範囲外" }
    ],
    "notExported": ["credentials", "sessions", "transient_state"]
  },
  "externalReferences": [
    { "itemType": "reception.encounter_status_change", "field": "sourceId", "when": "cause = billing_submitted", "target": "billing_link.submission" }
  ],
  "auditArchive": {
    "chains": [ { "chainKind": "audit", "lastSeq": 123, "lastHash": "…" }, { "chainKind": "auth", "lastSeq": 45, "lastHash": "…" } ]
  },
  "files": [
    { "path": "patients/patient.ndjson", "itemType": "patients.patient", "count": 12, "sha256": "…" }
  ]
}
```

- `format` と `formatVersion` で形を決める。`producer` は記録のためで、取り込みの可否の判断には使わない（判断は `formatVersion` だけ）。
- `files` の `sha256` は、ファイルのバイト列の SHA-256。取り込みは、書き込む前に全ファイルの件数とハッシュ値を確かめる。これは運ぶ途中の壊れを見つけるためで、改ざんを防ぐ署名ではない（12節の4）。
- バイト列の項目の種類（版24から。#546 の問診票の画像 `reception.questionnaire_image_content`。24節）は、1件1ファイルで、`files` に1件ごとに1行を置く。`path` は `<フォルダ>/<ID>`（ID は小文字の GUID）、`count` はバイト数、`sha256` はそのファイルの SHA-256。NDJSON の種類と違い、0件ならファイルも行もない。取り込みは、目録にないファイル・目録の行にないファイル・同じ ID の2行を拒み、読むときに大きさと SHA-256 をもう一度確かめる（`file.hash_mismatch`）。
- `tenant` は1つだけ。2つ以上の医療機関を書く場所がない。

### 5.3 項目の種類

列の値の意味と制約は、各モジュールの設計メモと DB の制約のとおり（`docs/specs/patients.md` 4節、`docs/specs/visit-flow.md` 5節）。符号（`changeKind`、`status`、`cause` など）は DB の CHECK の値そのものを書く。

| 項目の種類 | 項目（JSON の名前） | 並べ方 |
| --- | --- | --- |
| `access.user` | `id`, `loginId`, `displayName`, `createdAt`。版36から `usageStatus`, `usageRevision`, `credentialRevision`, `lastLoginAt`（null あり） | `id` |
| `access.staff` | `id`, `userId`, `roles`（文字列の配列。保存の順のまま）, `createdAt`。版38から `rolesRevision`。版39から `registeredBy`（利用者ID。運用者が作った人は null） | `id` |
| `access.staff_role_change` | `id`, `staffId`, `changedBy`（利用者ID）, `changedAt`, `rolesBefore`, `rolesAfter`, `reason`。版38から `changeRequestId`・`approvedBy`（利用者ID）・`approvalKind` | `id` |
| `access.staff_change_request`（版38から） | `id`, `kind`, `staffId`, `baseRoles`, `baseRolesRevision`, `baseUsageRevision`, `requestedRoles`, `settingKey`, `baseSettingRevision`, `baseSettingValue`・`requestedSettingValue`（JSON の文字列表現）, `basePolicyRevision`, `reason`, `requesterUsageRevision`, `requesterRolesRevision`, `requesterCredentialRevision`, `requestedBy`（利用者ID）, `requestedAt`, `expiresAt` | `id` |
| `access.staff_change_decision`（版38から） | `changeRequestId`, `outcome`, `requestedBy`・`decidedBy`（利用者ID）, `decidedAt`, `approvalKind`, `reason` | `changeRequestId` |
| `access.user_usage_change`（版36から） | `id`, `userId`, `revision`, `statusBefore`, `statusAfter`, `actorKind`, `changedBy`（利用者ID。運用者なら null）, `approvalKind`, `changeRequestId`, `approvedBy`, `reason`, `changedAt` | `id` |
| `patients.patient` | `id`, `patientNumber`（検査用の数字を含む整数。保存の値のまま）, `registrationRequestId`, `duplicateCheck`, `registeredAt`, `registeredBy` | `id` |
| `patients.patient_number_counter` | `lastBody` | （1行） |
| `patients.demographics_version` | `id`, `patientId`, `version`, `changeKind`, `name`, `nameKana`, `birthDate`, `sex`, `postalCode`, `address`, `phone`, `reason`, `recordedAt`, `recordedBy` | `patientId`, `version` |
| `patients.registration_dismissed_candidate` | `patientId`, `candidatePatientId` | `patientId`, `candidatePatientId` |
| `patients.correction_review_acknowledgement` | `id`, `patientId`, `version`, `acknowledgedAt`, `acknowledgedBy` | `patientId`, `version` |
| `patients.identity_link` | `id`, `patientLow`, `patientHigh`, `generation`, `reason`, `createdAt`, `createdBy` | `id` |
| `patients.identity_link_removal` | `linkId`, `reason`, `removedAt`, `removedBy` | `linkId` |
| `reception.department` | `id`, `code`, `name`, `displayOrder`, `active`。版40から `revision`（版の番号。版39以下は1） | `id` |
| `reception.department_change` | `id`, `departmentId`, `kind`, `name`, `previousName`, `displayOrder`, `active`, `revision`, `changedAt`, `changedBy`（版40から。36節） | `id` |
| `reception.encounter` | `id`, `patientId`, `serviceDate`, `acceptedAt`, `acceptedBy`, `departmentId`, `attendingPhysician`, `visitKind`, `sameDayReason`, `identityLinkAcknowledged`, `createRequestId` | `id` |
| `reception.encounter_status_change` | `id`, `encounterId`, `sequence`, `fromStatus`, `toStatus`, `cause`, `reason`, `sourceId`, `changedAt`, `changedBy`、`changedByKind`（版5から）、`requestId`（版21から。#545） | `encounterId`, `sequence` |
| `reception.setting_change`（版21から。#545） | `id`, `key`, `revision`, `oldValue`, `value`, `reason`, `changedBy`, `changedAt` | `key`, `revision` |
| `records.clinical_record` | `id`, `patientId`, `recordContext`, `encounterId`, `recordType`, `author`, `createdAt`, `createRequestId`、`addendumOfRecordId`・`addendumOfVersionId`・`addendumOfVersionNumber`（版15から。#548） | `id` |
| `records.record_draft` | `recordId`, `versionNumber`, `patientId`, `author`, `subjective`, `objective`, `assessment`, `plan`, `clinicalAt`, `revision`, `lastDraftedAt`, `finalizedVersionId` | `recordId`, `versionNumber` |
| `records.record_version` | `id`, `recordId`, `patientId`, `versionNumber`, `supersedesVersionId`, `correctionReason`, `subjective`, `objective`, `assessment`, `plan`, `clinicalAt`, `lastDraftedAt`, `author`, `finalizedAt`, `finalizedBy`, `patientDemographicsVersion`, `finalizedFromRevision`, `finalizeRequestId` | `recordId`, `versionNumber` |
| `audit.audit_entry` | `chainKind`, `chainSeq`, `entryId`, `occurredAt`, `actorKind`, `actorUserId`, `action`, `outcome`, `patientId`, `targetType`, `targetId`, `purpose`, `accessReason`, `clientAddress`, `correlationId`, `formatVersion`, `prevHash`, `entryHash` | `chainKind`, `chainSeq` |
| `audit.chain_checkpoint` | `chainKind`, `chainSeq`, `entryHash`, `createdAt`, `formatVersion` | `chainKind`, `chainSeq` |

E1 が全量書き出しで受け持つとした項目（E1 6節の2）の置き場所：

| E1 の項目 | 置き場所 |
| --- | --- |
| 登録の要求ID | `patients.patient.registrationRequestId` |
| 重複の確かめの結果 | `patients.patient.duplicateCheck` |
| 「別人として登録」のときに見せた候補 | `patients.registration_dismissed_candidate` |
| 訂正の後の確かめ終わり | `patients.correction_review_acknowledgement` |
| 記録の SOAP の欄の区別 | `records.record_version`・`records.record_draft` の `subjective`・`objective`・`assessment`・`plan`（欄ごとに別の項目） |
| 確定日時 | `records.record_version.finalizedAt` |

M2.5 の後に列が足された表（`encounter.identityLinkAcknowledged` など）も含め、上の表は 2026-12-05 の main の表の列から作った。実装の前に列が増えていたら、版1の定義として足す（実装までは版1は確定しない）。

### 5.4 版の決まり

- `formatVersion` は整数。項目の種類・項目・意味・決まった書き方のどれかを変えたら1つ上げる。足すだけの変更も上げる（古い取り込みが新しい項目を黙って捨てないように）。
- 書き出しは、今の版だけで書く。
- 取り込みは、読める版を明示した一覧で持ち（v1 の時点では `[1]`）、一覧にない版は、何も書かずに拒む。古い版を読むときは、取り込みの中で今の版の形に直してから入れる。古い版の読みは、リリースした版について残し続ける（試作の間は全部）。
- 次のどれかがあれば、何も書かずに拒む：知らない項目、足りない項目、知らない項目の種類のファイル、目録にないファイル、目録にあってないファイル、件数かハッシュ値の不一致。
- マイルストーンの区切りで範囲を足すとき（9節）は、版を上げ、`scope` と5.3節の表を直す。
- 版の履歴：版1（#274）。版2（#345）：予約の2つの項目の種類 `reception.appointment`（`reception/appointment.ndjson`）・`reception.appointment_event`（`reception/appointment_event.ndjson`。`startTime` は Asia/Tokyo の `HH:mm`）を足し、`reception.appointment_state` は最大の番号の出来事から作り直す（`docs/specs/appointments.md` 5.3節）。読める版は `[1, 2]`。版1の書き出しには予約のファイルがないので、取り込みでは0件として読む（項目の種類ごとに足した版を持つ。`PortableItemType.SinceFormatVersion`）。版1を名乗りながら予約のファイルを持つ書き出しは、知らない項目の種類として拒む。版3（#368）：受付（`reception/encounter.ndjson`）に予約への結び付き `appointmentId`（NULL 可）を足した（`docs/specs/appointments.md` 5.3節）。読める版は `[1, 2, 3]`。版1・2の受付の行には `appointmentId` がないので、取り込みでは null（予約なしの受付）として読む（項目ごとに足した版を持つ。`PortableItemType.FieldsSinceFormatVersion`）。版1・2を名乗りながら受付の行に `appointmentId` を持つ書き出しは、知らない項目として拒む。
- 版4（#433、BL-7）：会計連携の台帳（`billing_link/*.ndjson`。15の項目の種類）を足した。読める版は `[1, 2, 3, 4]`。版1〜3の書き出しには会計連携のファイルがないので、取り込みでは0件として読み、遷移 `billing_submitted` のある受付を知らせ `billing_link.submitted_without_ledger` で出す。中身と古い版の読み方は 14.6。
- 版6（#467、BL-4b）：会計連携の送った病名の明細の項目の種類 `billing_link.submission_disease_item`（`billing_link/submission_disease_item.ndjson`。項目は表の列と同じ。`billing-medical-data.md` 4.3）を足す。版1〜5の書き出しにはこのファイルがなく、0件として読む（版5までの中途データの送信は病名の件数がいつも0）。病名の ID・版の ID は Orders を指すので、Orders が範囲の外の間は目録の `externalReferences` に挙げる（14.6）。
- 版7（#447）：処方の項目の種類（`orders/*.ndjson`。マスタの版の参照 `orders.master_reference` と処方の6つ）を足した。マスタの行は書き出さない。読める版は `[1, …, 7]`。版1〜6の書き出しには Orders のファイルがなく、0件として読み、知らせ `orders.not_in_export`（明細が処方を指せば `billing_link.prescription_not_in_export` と件数も）を出す。版1〜6を名乗りながら `orders/` のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 15節。
- 版8（#542）：会計連携の会計の結果の照会と会計済みの4つの項目の種類（`billing_link/settlement_*.ndjson`）を足した。中身と古い版の読み方は `billing-link-m3.md` 14.11。
- 版9（#554。16節の設計では版8としていたが、#542 が先に版8を使ったので、その次。16.6）：病名の4つの項目の種類（`orders/disease.ndjson`・`disease_content.ndjson`・`disease_content_modifier.ndjson`・`disease_version.ndjson`）を足し、会計連携の病名の参照を範囲の中の参照にした（`externalReferences` は空の配列になった）。読める版は `[1, …, 9]`。版8以下の書き出しには病名のファイルがなく、0件として読み、版7・8では知らせ `orders.disease_not_in_export` を出す（版6以下は `orders.not_in_export` がこれを含む。明細・「直した」の記録が病名を指せば、どの古い版でも `billing_link.disease_not_in_export` と件数も）。版8以下を名乗りながら病名のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 16節。
- 版10（#531。実装の時点の main の版の次。#554 が版9を使った）：予診と測定の項目の6つの項目の種類（`records/measurement_item.ndjson`・`measurement_item_change.ndjson`・`preinterview.ndjson`・`preinterview_version.ndjson`・`preinterview_measurement.ndjson`・`preinterview_voiding.ndjson`）を足した。読める版は `[1, …, 10]`。版9以下の書き出しには予診のファイルがなく、0件として読む（予診と遷移 `preinterview_recorded` は版10と同時に作ったので、古い版の書き出しに予診はない。知らせは出さない）。版9以下を名乗りながら予診のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 18節。
- 版11（#560。実装の時点の main の版の次。#554 が版9、#531 が版10を使った）：診療支援層の保存先の8つの項目の種類（`care/*.ndjson`）を足し、`scope.excluded` から `care` を外す。`care.setting` は変更の記録から作り直す。版10以下の書き出しには `care` のファイルがなく、0件として読み、知らせ `care.not_in_export` を出す。版10以下を名乗りながら `care/` のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 17節。
- 版12（#540。実装の時点の main の版の次）：処方の取消の項目の種類 `orders.prescription_cancellation`（`orders/prescription_cancellation.ndjson`）を足し、処方の下書きに `attemptNumber`・`baseVersionId`・`baseVersionNumber`・`correctionReason`・`createRequestId`・`createdAt`、処方の版に `supersedesVersionNumber` を足した（`prescriptions.md` 15.10）。版11以前の書き出しは、取消0件・下書きは試み1・訂正なしとして読む。取り込みでは、訂正の下書きの元の版の食い違い（`orders.correction_base_mismatch`）、処方ごとに2つの生きている下書き（`orders.live_draft_duplicate`）、版の鎖の切れ（`orders.version_chain_broken`）、取消の食い違い・最新でない版の取消・訂正中の取消（`orders.cancellation_mismatch`・`orders.cancellation_not_latest`・`orders.cancellation_with_open_draft`）を拒む。
- 版13（#612。実装の時点の main の版の次）：保険の4つの項目の種類（`patients/insurance.ndjson`・`insurance_version.ndjson`・`insurance_verification.ndjson`・`insurance_review_acknowledgement.ndjson`）と、それを指す組合せ番号の対応の3つ（`billing_link/insurance_combination_link.ndjson`・`insurance_combination_member.ndjson`・`insurance_combination_link_removal.ndjson`）を足し、`scope.excluded` から `patient_insurance` を外した。読める版は `[1, …, 13]`。版12以下の書き出しには保険のファイルがなく、0件として読み、知らせ `patients.insurance_not_in_export` を出す。版12以下を名乗りながら保険のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 19節。
- 版14（#530）：受付の保険の選択・選択の中身・受付の資格確認の3つの項目の種類（`reception/encounter_insurance_selection.ndjson`・`encounter_insurance_selection_member.ndjson`・`encounter_eligibility_check.ndjson`）を足した（`reception-insurance.md` 8節）。
- 版15（#548。実装の時点の main の版の次。#530 が版14を使った）：`records/clinical_record.ndjson` に追記の3つの項目（`addendumOfRecordId`・`addendumOfVersionId`・`addendumOfVersionNumber`）を足した。読める版は `[1, …, 15]`。版14以下の書き出しにはこの項目がなく、追記のない記録として読む。版14以下を名乗りながらこの項目を持つ書き出しは、知らない項目として拒む。取り込みの順は、元の記録 → 版・下書き・破棄 → その元への追記（追記の取消を含む）→ 元の取消（`record-addenda.md` 10節）。
- 版16（#733。20節の設計では版14としていたが、#530 が版14、#548 が版15を先に使ったので、その次。20.6）：検査のセット・検査の指示・検査会社・検査結果の15の項目の種類（`orders/lab_*.ndjson`）を足し、`scope.excluded` から `orders_lab` を外した。読める版は `[1, …, 16]`。版15以下の書き出しには検査のファイルがなく、0件として読み、知らせ `orders.lab_not_in_export` を出す（版6以下は `orders.not_in_export` がこれを含む）。版15以下を名乗りながら検査のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 20節。同じ版で、栄養指導の依頼の5つの項目の種類（`orders/nutrition_request*.ndjson`）も足した（#537 の表が範囲の外のまま先に入っていたため。20.11）。版15以下は依頼を0件として読み、知らせ `orders.nutrition_request_not_in_export` を出し、依頼のファイルを持つ書き出しは拒む。
- 版18（#534。実装の時点の main の版17（#470）の次）：検査結果の訂正・医師の確認・既読・拒んだ訂正の6つの項目の種類（`orders/lab_report_correction.ndjson`・`lab_result_review.ndjson`・`lab_result_review_item.ndjson`・`lab_result_unlink_ack.ndjson`・`lab_result_import_rejection_report.ndjson`・`lab_result_blocked_correction_ack.ndjson`）と、`orders/lab_result.ndjson` の `correctionId`・`itemNo`・`orders/lab_result_import.ndjson` の `correctedReportCount` を足した。読める版は `[1, …, 18]`。版17以下は6つを0件、`correctedReportCount` を0として読む。中身は 20.12。
- 版19（#539。はじめ版17（#470）の次の版18で作ったが、#534 が先に版18を使ったので、その次）：次回の目安と版の2つの項目の種類（`orders/next_visit_guide.ndjson`・`next_visit_guide_version.ndjson`）を足した。読める版は `[1, …, 19]`。版18以下の書き出しには目安のファイルがなく、0件として読む（目安はこの版と同時に作ったので、古い版の医療機関に目安はない。知らせは出さない）。版18以下を名乗りながら目安のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 21節。
- 版21（#545。実装の時点の main の版20（#910 の医療機関の届け出た情報の版）の次。設計メモでは版19としていたが、#539 が版19、#910 が版20を先に使った）：受付の遷移（`reception/encounter_status_change.ndjson`）に手での戻しの二重送信の鍵 `requestId`（`manual_revert` の行だけ。ほかは null）を足し、受付の設定の変更の記録の項目の種類 `reception.setting_change`（`reception/setting_change.ndjson`）を足した。読める版は `[1, …, 21]`。版20以下の書き出しには設定のファイルがなく0件として読み、遷移の行は `requestId` なしで読む。版20以下を名乗りながら設定のファイルや `requestId` を持つ書き出しは、知らない項目の種類・項目として拒む。取り込みは手での戻しの行を業務の道と同じに確かめ（理由・`requestId`・職員ごとの重なり・戻した日・戻せる組・戻す先・時点の権限）、`examination_finished` からの戻しは BillingLink の取り込みが会計連携の行との前後を確かめる（`billing_link.revert_blocked_by_billing`）。中身は `reception-list-remaining.md` 10節。
- 版22（#538。はじめ main の版20の次の版21で作ったが、#545 が先に版21を使ったので、その次）：栄養指導の記録（`records/clinical_record.ndjson` の `nutritionRequestId`・`nutritionRequestedBy`、`records/record_draft.ndjson`・`records/record_version.ndjson` の `guidanceMinutes`・`guidanceForm`、`records/nutrition_record_read.ndjson`・`records/nutrition_record_void_ack.ndjson`・`orders/nutrition_request_cancellation_ack.ndjson`）を足した。読める版は `[1, …, 22]`。版21以下の書き出しには栄養指導の記録がなく、知らせは出さない。版21以下を名乗りながらこれらのファイル・項目を持つ書き出しは、知らない項目の種類・項目として拒む。中身と取り込みの確かめは 23節。
- 版23（#911。`prescription-slips.md` 13節）：処方の行（`orders/prescription_line.ndjson`）に投与総量の `totalAmount`（量と同じ小数点以下4桁の10進の文字列）・`totalUnit`・`totalUnitDecimals` を足した（投与総量のない行は3つとも null）。読める版は `[1, …, 23]`。版22以下の書き出しは投与総量なしとして取り込む（その時代の注射の確定版も、投与総量のない古い処方としてそのまま入る。確定版の `complete` の照合は、投与総量だけが欠けて揃わない中身に限って緩める）。版22以下を名乗りながらこれらの項目を持つ書き出しは、知らない項目として拒む。取り込みは API と同じ確かめをかける：数と単位は揃っているか、すべてないか（`orders.line_total_incomplete`）、単位は行の版のその薬の投与総量の単位で桁もマスタのとおり（`orders.line_total_unit_not_allowed`）、値は桁に収まる正の数（`orders.line_total_decimals`）。マスタの表 `orders.drug_total_unit` は書き出さず、取り込み先でマスタの目録から読み込む。
- 版24（#546。実装の時点の main の版23（#911）の次。はじめ版22で作ったが、#538 が版22、#911 が版23を先に使ったので、その次）：問診の11の項目の種類（`reception/questionnaire*.ndjson`）と、問診票の画像のバイト列の種類 `reception.questionnaire_image_content`（`reception/questionnaire_image_content/<画像ID>`。1枚1ファイル。5.2 のバイト列の行）を足した。読める版は `[1, …, 24]`。版23以下の書き出しには問診のファイルがなく0件として読む。版23以下を名乗りながら問診のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 24節。
- 版25（#543。はじめ版23で作ったが、#911 が版23、#546 が版24を先に使ったので、その次）：会計連携の送った検査・栄養指導の明細（`billing_link/submission_lab_item.ndjson`・`submission_nutrition_item.ndjson`）、送信の `labItemCount`・`nutritionItemCount`、「直した」の記録の `labOrderVersions`・`nutritionRecordVersions`。読める版は `[1, …, 25]`。版24以下の書き出しは、明細を0件、件数・写しを NULL として読む。版24以下を名乗りながらこれらを持つ書き出しは拒む。中身と取り込みの確かめは 25節。
- 版26（#949。実装の時点の main の版25（#543）の次）：検査結果への対応の7つの項目の種類（`orders/lab_followup_kind.ndjson`・`lab_followup.ndjson`・`lab_followup_action.ndjson`・`lab_followup_withdrawal.ndjson`・`lab_followup_correction_ack.ndjson`・`lab_followup_unlink_ack.ndjson`・`lab_followup_blocked_ack.ndjson`）を足した。読める版は `[1, …, 26]`。版25以下の書き出しには対応のファイルがなく、0件として読む。版16〜25では、知らせ `orders.lab_followup_not_in_export` をいつも出す。版25以下を名乗りながら対応のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 26節。
- 版27（#541。はじめ版26で作ったが、#949 が先に版26を使ったので、その次。`prescription-slips.md` 13節）：処方箋の発行・交付・始末・「出さない」の記録の4つの項目の種類（`orders/prescription_slip.ndjson`・`prescription_slip_handover.ndjson`・`prescription_slip_settlement.ndjson`・`prescription_slip_waiver.ndjson`）を足した。読める版は `[1, …, 27]`。版26以下の書き出しには処方箋のファイルがなく、0件として読む（発行はこの版と同時に作ったので、知らせは出さない）。版26以下を名乗りながらこれらを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 27節。
- 版28（#547。はじめ版26で作ったが、#949 が版26、#541 が版27を先に使ったので、その次）：記録のひな形の3つの項目の種類（`records/record_template.ndjson`・`record_template_item.ndjson`・`record_template_choice.ndjson`）を足した。読める版は `[1, …, 28]`。版27以下の書き出しにはひな形がなく0件として読む。版27以下を名乗りながらこれらのファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 28節。
- 版29（#535。はじめ版26で作ったが、#949 が版26、#541 が版27、#547 が版28を先に使ったので、その次）：O欄への引用の2つの項目の種類（`records/record_draft_quotation.ndjson`・`record_version_quotation.ndjson`）を足した。読める版は `[1, …, 29]`。版28以下の書き出しには引用のファイルがなく、0件として読む（引用はこの版と同時に作ったので、知らせは出さない）。版28以下を名乗りながら引用のファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 29節。
- 版30（#562。はじめ版29で作ったが、#535 が版29を先に使ったので、その次）：検査漏れの抽出の列を足した。`care/task.ndjson` の `labReasonsResolved`・`labUncoveredCount`、`care/enrollment.ndjson` の `stillMatchingClosedLabTaskId`、`care/extraction_run.ndjson` の `labOverdueDays`・`labCreatedCount`・`labAlreadyOpenCount`・`labSuppressedCount`・`labNotMatchingCount`。作業の種類・条件・基準・閉じ方に検査漏れの符号が加わり、検査漏れの作業の `factFingerprint` は null。読める版は `[1, …, 30]`。版29以下は、条件を使っていない・0件・印なしとして読む。版29以下を名乗りながらこれらの項目を持つ書き出しは、知らない項目として拒む。取り込みの確かめは 17.13。
- 版31（#609。実装の時点の main の版30（#562）の次）：患者の背景（アレルギー・既往歴・他院の処方薬）の5つの項目の種類（`patients/background_entry.ndjson`・`allergy_entry_version.ndjson`・`medical_history_entry_version.ndjson`・`outside_medication_entry_version.ndjson`・`background_section_event.ndjson`）を足した。読める版は `[1, …, 31]`。版30以下の書き出しは5つを0件として読み、知らせ `patients.background_not_in_export` をいつも出す（元に記録があったかが、古い目録からは分からないため）。版30以下を名乗りながらこれらのファイルを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 30節。
- 版32（#557。`care-enrollment.md` 8節。はじめ版31で作ったが、#609 が版31を先に使ったので、その次）：項目の種類 `care/enrollment_primary_staff_change.ndjson`（主担当の変更の履歴）を足した。`care/enrollment.ndjson` に `confirmedLookupId`、`care/source_patient_lookup.ndjson` に `sameKanaCount`・`sameBirthDateCount`・`sameKanaAndBirthDateCount` を足した。読める版は `[1, …, 32]`。版31以下は、確かめの参照なし・数なし・履歴なしとして読む。版31以下を名乗りながらこれらの項目・ファイルを持つ書き出しは、知らない項目・項目の種類として拒む。取り込みの確かめは 17.14。
- 版33（#561。実装の時点の main の版32（#557）の次）：次回の目安による抽出の列を足した。`care/task.ndjson` の `visitOrBookingFound`、`care/extraction_run.ndjson` の `nextVisitOverdueDays`。拾った理由の条件に `next_visit_unbooked`、基準に `next_visit_guide` が加わる。読める版は `[1, …, 33]`。版32以下は、確かめていない（偽）・使っていない（null）として読む。版32以下を名乗りながらこれらの項目を持つ書き出しは、知らない項目として拒む。取り込みの確かめは 17.15。
- 版34（#550。はじめ版33で作ったが、#561 が版33を先に使ったので、その次。`documents.md` 11節）：文書と様式の17の項目の種類（`documents/*.ndjson`）を足した。読める版は `[1, …, 34]`。版33以下の書き出しには文書のファイルがなく、0件として読む（文書はこの版と同時に作ったので、知らせは出さない）。版33以下を名乗りながらこれらを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 31節。
- 版35（#550 の C。`documents.md` 11節）：文書の印刷・交付・渡し方・設定の変更の記録の4つの項目の種類（`documents/document_print.ndjson`・`document_handover.ndjson`・`handover_method.ndjson`・`setting_change.ndjson`）を足した。読める版は `[1, …, 35]`。版34以下の書き出しでは0件として読む（印刷・交付の操作はこの版と同時に作ったので、知らせは出さない）。
- 版36（#84。はじめ版35で作ったが、#550 の C が版35を先に使ったので、その次。`staff-administration.md` 14節）：利用者の行（`access/user.ndjson`）に `usageStatus`・`usageRevision`・`credentialRevision`・`lastLoginAt` を、項目の種類 `access/user_usage_change.ndjson`（利用状態の変更の履歴）を足した。読める版は `[1, …, 36]`。版35以下の書き出しは、全員を有効・版0・履歴なし・最後のログインなしとして読む（その版には利用停止がなかったので、知らせは出さない）。版35以下を名乗りながらこれらを持つ書き出しは、知らない項目・項目の種類として拒む。取り込みの確かめは 32節。
- 版37（#550 の D。はじめ版36で作ったが、#84 が版36を先に使ったので、その次。`documents.md` 7.4.4）：記録の版の印刷の2つの項目の種類（`records/record_version_print.ndjson`・`record_version_print_lab_link.ndjson`）を足した。読める版は `[1, …, 37]`。版36以下の書き出しでは0件として読む（印刷の操作はこの版と同時に作ったので、知らせは出さない）。版36以下を名乗りながらこれらを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 33節。
- 版38（#84 の実装B。`staff-administration.md` 14節）：権限の変更の申請と決定の2つの項目の種類（`access/staff_change_request.ndjson`・`staff_change_decision.ndjson`）と、職員の `rolesRevision`、職種の変更の履歴の `changeRequestId`・`approvedBy`・`approvalKind` を足した。読める版は `[1, …, 38]`。版37以下の書き出しは、職種の変更をすべて「申請と承認の仕組みより前」（`before_approval`）、`rolesRevision` を履歴の行数、申請と決定を0件として読む（その版には申請がなかったので、知らせは出さない）。版37以下を名乗りながらこれらを持つ書き出しは、知らない項目・項目の種類として拒む。取り込みの確かめは 34節。
- 版39（#84 の実装C。`staff-administration.md` 14節）：職員の `registeredBy`（API で登録した管理者）を足した。読める版は `[1, …, 39]`。版38以下の書き出しは、だれが登録したか分からないもの（null）として読む。版38以下を名乗りながらこの項目を持つ書き出しは、知らない項目として拒む。取り込みの確かめは 35節。
- 版40（#1635）：診療科の `revision` と、`reception/department_change.ndjson` を足した。読める版は `[1, …, 40]`。版39以下の書き出しは、版の番号を1、変更の記録はないものとして読む。版39以下を名乗りながらこれらを持つ書き出しは、知らない項目・知らないファイルとして拒む。取り込みの確かめは 36節。
- 版41（#1629 の1つ目。`specimen-collection.md` 8節）：検査の依頼番号と連番の2つの項目の種類（`orders/lab_order_number.ndjson`・`lab_order_number_counter.ndjson`）を足した。読める版は `[1, …, 41]`。版40以下の書き出しには番号がないので、取り込みで、移行と同じ決まり（最初の確定の順）で確定した指示に付ける（番号はまだどの紙にも出ていないので、知らせは出さない）。版40以下を名乗りながらこれらを持つ書き出しは、知らない項目の種類として拒む。中身と取り込みの確かめは 37節。
- 版5（#434、BL-8。実装の PR で入れる予定）：会計連携の自動の処理の3つの項目の種類（`billing_link.auto_send_request`・`auto_send_outcome`・`auto_resend_stop`）と、送信・試行・照合の実行の主体の種類の項目（`requestedByKind`・`startedByKind`・`initiator`）と、受付の遷移の主体の種類 `reception.encounter_status_change.changedByKind`（`staff`・`system`）を足す。版1〜4の行の主体の種類は `staff` として読む。`billing_link.status_changed_by_mismatch` は主体の種類の対応を確かめる形に変わり、設定の変更の記録の値はキーごとに確かめ、取り込みは自動の処理を止める行（`imported`・`tenant-imported`）を足す。中身と取り込みの確かめは `docs/specs/billing-automation.md` 15.3。

## 6. 書き出しと取り込みの流れ

### 6.1 書き出し

1. 医療機関コードから有効な医療機関を引き、`ITenantContext` に設定する。
2. 読み取りだけのトランザクションを `REPEATABLE READ` で1つ始め（全部の項目の種類を同じ時点で読むため）、医療機関を設定し、Tenancy → Access → Patients → Reception → Records → Audit の順に書き出しの口を呼ぶ。各モジュールは自分の DbContext で、この作業の単位の接続とトランザクションを使って読む。監査の連鎖のロックは取らない（読むだけ。ADR-0012 の決定3の READ COMMITTED の決まりは書き込みのためのもので、この読みのトランザクションでは書かない）。Kernel の作業の単位に、この「読み取りだけ・一貫した時点」の形を足す。
3. ファイルは、書き出し先と同じ親フォルダの一時フォルダに書き、最後に目録を書く。
4. 別のトランザクションで、監査に「書き出した」（行為 `tenant_export`、行為者の種類 `system`、対象は書き出しID）を残す。監査に残せなかったら、一時フォルダを消して失敗にする（記録のない持ち出しを作らない。ADR-0012 の決定1・2）。
5. 一時フォルダを書き出し先の名前に変える。

書き出した後の監査の記録（4）は、書き出しの中の記録庫には入らない（書き出しの時点より後なので）。

### 6.2 取り込み

> #1634 で、4〜7 を1つのトランザクションにした（`tenant-import-retry.md` 4節、ADR-0069）。どこで失敗しても、取り込みの記録（`tenancy.import_event`）のほかは何も残らず、同じ DB でもう一度取り込める。細かい順番（始める前の確かめ、役割の切り替え、遅らせた制約の照らし）はその設計メモにある。

1. 目録を読み、`format` と `formatVersion` を確かめる。全ファイルの件数とハッシュ値を確かめる。どれかが合わなければ何も書かずに拒む。
2. 記録庫（`audit.*`）を、連鎖の共通部品の検証で確かめる（番号の連続、前のハッシュ値、各記録のハッシュ値、要約値、目録の `auditArchive` の末尾と一致すること）。異常があれば拒む。記録庫を取り込み先の表には入れない。
3. いま管理者の職種を持つ職員が書き出しに1人もいなければ拒む（6.3.3）。DB の役割が取り込める形になっていること（所有者の接続で、`zero_app` に切り替えられ、`zero_app` に分離を抜けうる属性がない）を確かめる。取り込み先に、目録の医療機関IDと医療機関コードのどちらかが既にあれば拒む（同じ書き出しを二重に取り込んだときも、ここで拒む。入っているのがこの書き出しか、別の書き出しかを分けて出す）。通ったら、取り込みを始めたことを別のトランザクションで残す。
4. 移行用の利用者（所有者 `zero_owner`）の接続で作業の単位のトランザクション（READ COMMITTED）を1つ始め、医療機関を無効の状態で作る（ID・コード・作った日時は目録のまま。3節の Tenancy の新しい口）。形の版7からは、続けて所有者のまま、書き出しが参照するマスタの版を取り込み先のマスタの目録から読み込む（15.7 の 4b）。
5. 同じトランザクションの中で実行用の役割 `zero_app` に切り替え（`SET LOCAL ROLE`。行単位のセキュリティと追記だけの権限が効く）、`ITenantContext` に設定した目録の医療機関について、Tenancy の後の順（Access → Patients → Reception → Records）に取り込みの口を呼ぶ。各モジュールは：
   - 各行を、通常の書き込みと同じ専用の型（`PatientId`、`StaffId`、`PatientNumber`（検査用の数字を確かめる）、状態の符号の列挙など）に読んでから入れる。素の文字列のまま DB に渡さない。
   - 書き出した日時・作成者・要求ID を、そのまま入れる（DB の既定値 `now()` に任せない）。
   - モジュールをまたぐ参照の実在と組み合わせ、通常の書き込みでアプリが確かめている判断を、3.3節の表のとおり確かめる。同じモジュールの中の参照は DB の複合の外部キーが確かめる。
   - 作り直す行（4.2節）を作る。
6. 同じトランザクションの最後に、監査に「取り込んだ」（行為 `tenant_import`、行為者の種類 `system`、対象は書き出しID）を書く。取り込み先のこの医療機関の連鎖は、この記録が番号1になる。
7. 遅らせた制約を `zero_app` のまま照らしてから所有者に戻り、医療機関を有効にして「成功した」を残し、コミットする。全部が入って使える状態になるか、何も入らないかのどちらかになる。
8. 標準出力に、項目の種類ごとの件数と、取り込んだ利用者は再発行を待つ状態であること（6.3節の手順で再発行する）を出す。拒まずに入れた食い違いがあれば、その予約のIDと規則の符号も出す（3.1節）。時計のずれの幅で通した行も知らせる（`tenant-import-retry.md` 7.3節）。

### 6.3 取り込んだ利用者の認証の作り直しと、取り込んだ管理者を戻す手順

取り込んだ利用者は、パスワードと二要素認証のない「再発行を待つ」状態で作り、ログインはできない（2.4節）。この節は、そこから誰がどの手順で戻すかを決める。認証の約束（NFR-060 の1、`docs/specs/authentication.md` 7.6節）と、管理者1人でのなりすましの防止（NFR-006、`docs/specs/authorization.md` 7節）に触れるので、この節はセキュリティのレビューを受ける。

**今の口では戻せない**：`--create-initial-admin`（`AccessModule.CreateInitialAdminAsync`）は、その医療機関に利用者が1人でもいれば失敗する（7.6節の「一度だけ」。`requireNoUsers`）。取り込んだ後は利用者がいるので、必ず失敗する。

#### 6.3.1 再発行を待つ状態の表し方

- `access.user_account` に `credential_status text NOT NULL DEFAULT 'active'`（CHECK：`'active'`・`'awaiting_reissue'`）を足す。`password_hash` は NULL を許す列に変え、次の2つを CHECK で縛る。
  - `credential_status = 'active'` なら `password_hash IS NOT NULL`（今の利用者の扱いと同じ）。
  - `credential_status = 'awaiting_reissue'` なら、`password_hash` と `second_factor_secret` の少なくとも片方が NULL（両方がそろった行は `awaiting_reissue` のままでいられない）。
  - 取り込んだ直後は両方が NULL。再発行の途中（仮のパスワードだけ、または鍵だけを持つ）も `awaiting_reissue` のままにする。途中で `active` にしないのは、「取り込みの後、資格情報がまだそろっていない」という意味を1つの値で表し、途中で止まった管理者を 6.3.2 の運用者のコマンド（条件は `awaiting_reissue`）で戻せるようにするため。HTTP の防止の判定（`authorization.md` 7節）はこの値を読まない（6.3.3）。
- 照合が必ず失敗する値を `password_hash` に入れる案は取らない。下の 6.3.2 の条件とログインの入口が「その値かどうか」に頼ることになり、値の取り違え（危ない値を素の文字列で表すこと）になるため。
- `awaiting_reissue` の行を作るのは取り込みだけ。`active` から `awaiting_reissue` に戻す口は作らない（HTTP にも運用者のコマンドにも）。取り込みは、医療機関IDもコードも取り込み先にない医療機関にしか書かない（6.2節の3）ので、今ある医療機関に `awaiting_reissue` の行が入ることもない。
- `awaiting_reissue` から `active` に移るのは次の2つだけ：6.3.2 の運用者のコマンドと、管理者の再設定（`authentication.md` 7.4節）・2つ目の要素の登録（同 7.5節）のうち、**パスワードと鍵の両方がそろった操作**（2つ目に行った方）。同じトランザクションで `active` にする（CHECK により、そろったのに `awaiting_reissue` のままの行は書けない）。
- 再発行の途中の利用者の鍵を管理者が外したとき（同 7.5節の解除）は、`awaiting_reissue` のまま（もともと `active` にならない）。
- ログインの入口（7.2節）は、`awaiting_reissue` の利用者を、パスワードの違いと同じ 401 にする。照合の手間も、利用者がいないときと同じく、ダミーの照合で同じにする（応答の時間で状態を探らせない）。失敗の回数とロックは数えない（数える対象のパスワードがない）。

#### 6.3.2 取り込んだ管理者を1人ずつ戻す運用者の口

```
Zero.Api --reissue-imported-admin <医療機関コード> <利用者ID>
```

- 実行できる人：運用者だけ。`--create-initial-admin` と同じく、移行用の利用者の接続（`ConnectionStrings:ZeroMigration`）で動く運用者のコマンドにし、HTTP の API にしない（取り込んだ直後に外から管理者を取られないため。`tenant-isolation.md` 3.4節）。
- 入力：パスワードは標準入力から1行で読む（起動の引数・環境変数で受け取らない。対話の端末では打った文字を表示しない）。パスワードの条件（NFR-003。利用者IDと氏名を含まないことを含む）を満たさなければ失敗する。
- 条件（すべて、利用者の作成と同じ勧告ロック `access.user_account:<医療機関ID>` を取った1つのトランザクションの中で確かめる。同時に呼ばれても1人だけ）：
  1. 医療機関が実在する（有効・無効は問わない。取り込みの 6.2節の7で有効にできなかったときも、先に管理者を戻せる）。
  2. 指定した利用者が `awaiting_reissue` で、結びつく職員が、いま管理者の職種を持つ。

  前の版にあった「その医療機関に `active` の利用者が1人もいない」は外した。取り込んだ管理者を全員この口で戻すため（6.3.3 の「取り込んだ管理者を全員この口で戻す理由」）。
- どれかに反したら何も変えずに失敗する。失敗の文に、患者の情報も、ほかの利用者の利用者IDも出さない。
- 行うこと：指定した利用者のパスワードを保存し（再発行の途中で仮のパスワードや鍵があれば、それも含めて置き換え、`temporary_until`・`temporary_issued_by`・`must_change_password` を消す）、二要素認証の新しい鍵を作り（`second_factor_enrolled_by` は NULL。運用者が登録したことを表す。`--create-initial-admin` と同じ）、`credential_status` を `active` にする。新しいパスワードを決め直させる印は付けない（運用者が本人と一緒に決めたパスワードで、`--create-initial-admin` と同じ扱い）。
- 鍵の `otpauth://` の URI を一度だけ表示する。表示の直前に、`--create-initial-admin` と同じく「この出力は秘密。`docker compose run` は `--rm` を付ける」旨を出す。パスワードは表示にもログにも出さない。
- 監査：同じトランザクションで、`access.auth_event` に `imported_admin.reissued`（対象の利用者）を、監査の連鎖に `AuditAction.ImportedAdminReissued`（行為者の種類 `system`、対象は利用者、成功）を残す。取り込み先の連鎖では、番号1の `tenant_import`（6.2節の6）の後に並ぶ。監査に残せなければ全体を取り消す。
- 監査の記録と運用の記録の突き合わせ（実装のチケットの受入条件。セキュリティのレビューの推奨1）：行為者の種類は `system` で、誰が実行したかは監査の記録に残らない（`--create-initial-admin` と同じ）。そこで、コマンドの最後に、残した監査の記録の連鎖の番号と記録の日時を標準出力に出す（秘密ではない値。患者の情報も含まない）。運用者は、その番号と日時を、実行した人・端末と一緒に運用の記録に書き、コンテナの実行の記録（`docker compose run` の日時）と突き合わせられるようにする。手順書（`docs/operations/moving.md` 11.1・16節）にこの書き方を入れた。実装のチケットの受入条件に「出力に連鎖の番号と日時が出ること」を入れる。
- 「一度だけ」の性質：条件2により、この口が成功するのは**取り込んだ管理者ごとに最大1回**。成功した利用者は `active` になり、`awaiting_reissue` に戻す口がない（6.3.1）ので、同じ利用者への2回目は必ず失敗する。`awaiting_reissue` の行は取り込みでしか作れず、取り込みは新しい医療機関にしか書かない（6.2節の3）ので、通常の医療機関（全員が `active`）では一度も成功しない。
- 管理者の職種を、取り込んだ後に足した職員：`active` の管理者が、取り込んだ職員 P（`awaiting_reissue`）に職種の変更（`PUT /api/admin/staff/{staffId}/roles`）で管理者の職種を足すと、条件2を満たし、この口で戻せるようになる。それでも、資格情報を受け取るのは運用者と一緒にいる P 本人で、職種を足した管理者は P の資格情報を得ないので、管理者のアカウントと人が1対1であることは崩れない。職種を足すこと自体の濫用は、今ある既知の限界（`authorization.md` 7.1節。職種の変更の記録で見つけ、#84 の権限付与の申請と承認で止める）の中にある。

**NFR-060 の1 との関係**：既定のパスワードを持つ利用者を同梱しないこと、最初の資格情報を運用者が設定するまで誰も使い始められないこと、HTTP の口がないこと、運用者が本人と一緒に資格情報を設定することは、`--create-initial-admin` と同じに保つ。「一度だけ」は、医療機関ごとではなく取り込んだ管理者ごとになる（通常の医療機関で成功しないことは同じ）。違いは「利用者がいない医療機関の新しい管理者を作る」か「取り込んだ管理者（元の医療機関で管理者だった人）の資格情報を設定する」かだけ。`authentication.md` 7.6節の約束を緩めるのではなく、取り込んだ医療機関について同じ約束を果たす口を足す。`authentication.md` 9節の「唯一の管理者が使えなくなったときの戻し方がない」は、条件2のため、この口では解かない（`awaiting_reissue` の利用者にしか使えず、通常の医療機関では使えない。#84・#63 のまま）。

比べた案：

| 案 | 評価 |
| --- | --- |
| A（採用）取り込んだ管理者を1人ずつ指名して、運用者が資格情報を設定する | 元の医療機関の職員の並びがそのまま残る（7.1節の (1) の比較が成り立つ）。記録の作成者・職種の変更の履歴の主と、ログインする人が同じになる |
| B `--create-initial-admin` を「`active` の利用者がいない」ときにも許す | 元にいなかった利用者が1人増え、職員の並びが元と食い違う。7.6節の「利用者が1人もいない」という分かりやすい条件を、全部の医療機関について変えることになる |
| C 取り込みの中で管理者のパスワードを受け取る | 取り込みが対話の入力を要するようになり、試験と自動の復元の演習がしにくい。取り込みの失敗と資格情報の設定の失敗が混ざる |

#### 6.3.3 取り込みの前提と、残りの職員の再発行

- 取り込みは、いま管理者の職種を持つ職員（結びつく利用者がいる）が1人もいない書き出しを、何も書かずに拒む（6.2節の1〜3 の検証に足す）。そのまま取り込むと、6.3.2 で戻せる人がおらず、ログインできる人のいない医療機関が残るため。
- **取り込んだ管理者を全員この口で戻す**：取り込んだ管理者（いま管理者の職種を持つ取り込んだ職員）は、全員を 6.3.2 の運用者のコマンドで、本人と一緒に戻す。戻した管理者どうしが HTTP で互いを戻すことは、手順として取らない。管理者でない職員は、戻した管理者が、今の再設定（`authentication.md` 7.4節）と二要素認証の登録（同 7.5節）で再発行する。
- **防止の判定は変えない**：`authorization.md` 7節の防止（同じ管理者が同じ利用者の再設定と2つ目の要素の登録の両方を持つことを、ほかに管理者がいれば 409 で拒む）の判定にも、「ほかに管理者がいるか」の数え方にも、手を入れない。判定は `credential_status` を読まない。取り込んだ医療機関でも、通常の医療機関と同じ判定になる。
  - 取り込んだ管理者が A・B の2人いれば、管理者でない職員 P の再設定と登録は、A と B で分けて行う（A 1人で両方を行うと片方が 409）。
  - B がまだ戻っていない（`awaiting_reissue`）うちも、B は今の判定で「ほかの管理者」に数えられるので、A 1人で P を戻すことはできない（片方が 409）。先に運用者が B を戻す。
  - A 1人で B の再設定と登録の両方を行うことも、B 自身が数えられて片方が 409 になる。A と、すでに戻った別の管理者 C が分けて行えば通るが、これは今の判定どおり2人で行う操作で、手順としては取らない（運用者のコマンドで戻す）。
  - 取り込んだ管理者が A だけなら、今の「管理者が1人の医療機関」と同じ扱い（止めずに、操作した管理者つきで記録し、監査の条件による抽出 `reset_and_enrol` に出る）。
  - 取り込んだ管理者のうち、もう使わない人（元の医療機関で辞めた人など）がいるときは、戻した管理者が、その人から管理者の職種を外す（職種の変更の記録に残る）。今ある医療機関で辞めた管理者の職種を外すのと同じ操作で、濫用は今ある既知の限界（`authorization.md` 7.1節）の中にある。手順書は `docs/operations/moving.md` 11.1。
- **取り込んだ管理者を全員この口で戻す理由**（セキュリティのレビュー S-1）：今の防止は「再設定と登録を別々の管理者のアカウントが行う」ことを確かめており、前提は**管理者のアカウントごとに人が別である**ことにある。前の版は、取り込んだ管理者 A が、取り込んだ管理者 B の再設定と登録の両方を1人で行えるよう、数え方をゆるめていた。そうすると A は B の仮のパスワードと鍵の両方を受け取り、B の名でログインしてパスワードを決め直せる。以後 A は、B として医師 P の再設定、A として P の登録を行えば、別の管理者どうしの操作として防止を通り、P の名で記録を確定できる。抽出に出るのは A→B の正規の手順だけで、P への操作は出ない。運用者が各管理者を本人と一緒に戻せば、どの管理者のアカウントも、運用者と本人のほかに資格情報を知る人がいない状態で始まり、前提が崩れない。
- 比べた案：

  | 案 | 評価 |
  | --- | --- |
  | 例1（採用）取り込んだ管理者は全員を運用者のコマンドで戻し、HTTP の防止の判定は変えない | 管理者のアカウントと人が1対1のまま始まる。`authorization.md` 7節の判定を変えないので、今ある医療機関の防止が弱まらないことを数え方の細部で確かめる必要がない。運用者（移行用の資格情報を持つ）は、もともと DB を直接書き換えられ、防止の外にいる。費用は、管理者の人数だけ運用者がコマンドを実行する手間（診療所の管理者は数人で、移行は稀） |
  | 例2 前の版の数え方を保ち、「A が B の名を使える」ことを既知の限界として書き、見つける抽出を足す | 防止を1人で満たせる経路が、取り込んだ医療機関ならどこでも残る。見つけるには、1人で戻された管理者と戻した管理者が組んだ操作を拾う抽出が要り、「B が本人のパスワードを変えるまで他人の資格情報を操作できない」などの止め方を足すと、判定が `credential_status` 以外の状態（仮のパスワードの途中）を読むことになる。止めるより見つける形になり、例1 より弱い |
  | 例3 取り込んだ利用者専用の再発行の操作（再設定と登録を1つの操作で行う）を HTTP に足す | 1つの操作でも、A が B の資格情報の両方を受け取ることは変わらず、S-1 の経路が残る |

- **防止の前提（管理者のアカウントと人が1対1）を崩しうる操作**（すべてを挙げて確かめた。前の版の表は、判定が読む値を書き換える口だけを挙げ、この前提を崩す操作を挙げていなかった）：

  | 操作 | 1人の管理者が別の管理者の資格情報を両方得るか |
  | --- | --- |
  | 管理者の再設定と登録（HTTP。7.4節・7.5節） | ほかに管理者がいれば、同じ管理者が両方を行うと 409（判定は変えない）。管理者が1人なら、対象の管理者はほかにいないので、管理者の資格情報は得られない（管理者でない職員の資格情報は得られる。今の「管理者が1人の医療機関」の扱いのまま） |
  | 2つ目の要素の解除（`DELETE /api/auth/second-factor/{userId}`） | 解除しても、続く登録は、再設定した管理者と別の管理者でないと 409（今の判定のまま。数え方は職種だけを見るので、鍵がない管理者も数えられる） |
  | 職種の変更（`PUT /api/admin/staff/{staffId}/roles`） | ほかの管理者から職種を外して1人になる道は、今ある既知の限界（`authorization.md` 7.1節）のまま。取り込んだ医療機関に固有の経路は足さない |
  | 運用者の `--reissue-imported-admin`・`--create-initial-admin` | 資格情報は運用者と本人だけが知る。管理者は受け取らない。運用者は移行用の資格情報を持ち、もともとこの表の外にいる（`authentication.md` 9節） |
  | 取り込み | 資格情報を書き出さない・作らない（2.4節） |
  | 開発用の種データ（`--seed-dev-data`） | 開発用の DB だけ。本番の手順に入らない |

  利用者を作る HTTP の口はない（ある管理者が別のアカウントを作って自分で持つ道はない）。
- 手順書（`docs/operations/moving.md` 11節）には、取り込んだ管理者を全員運用者が本人と一緒に戻すこと、使わない管理者の職種を外すこと、その後に管理者でない職員を2人の管理者で分けて再発行することを書く。
- 二要素認証の鍵がない利用者への再設定（7.4節）と、その後の登録（7.5節）と、仮のパスワードでのログインから新しいパスワードを決めるまでが通ることを、13.1節の試験で確かめる（12節の3 は、この試験に置き換えた）。
- `authentication.md` 7.6節・9節と `authorization.md` 7節の本文は、実装のPRで、この節に合わせて直す（このPRでは、それぞれに、この節への参照を足すだけにする）。

## 7. 元と比べる項目

実演の試験は、元の DB で架空のデータを作り、書き出し、空の DB に取り込み、次のすべてで比べる。

### 7.1 比べ方

| 比べ方 | 内容 | 見つけるもの |
| --- | --- | --- |
| (1) 行の比較 | v1 の範囲の表ごとに、元と取り込み先の、その医療機関の全行を主キーの順に読み、全部の列を比べる（試験の補助で、医療機関を設定した接続から読む）。作り直した表・列も元の値と比べる。取り込み先で番号を振り直す表（`access.staff_role_change`。3.1節）は、番号の値ではなく、その医療機関の中での番号の順位を比べる（並びの順まで比べる）。一部だけを書き出す表（`access.user_account`）は書き出した列だけを比べ（`credential_revision` だけは、取り込みで1つ進むのが正しい。32節）、書き出さない列は再発行を待つ状態の値になっていることを確かめる。記録庫として扱う監査の表は (5) で見る | 値・日時・作成者・参照・状態の欠けと変化、作り直しの規則の誤り |
| (2) 目録の網羅 | v1 の範囲の表について、DB のカタログ（`information_schema.columns`）の全部の列が、4.2節の「書き出す（項目の種類のどれか）」「書き出さない列」「作り直す」「目録に書く（`tenant_id`）」のどれかに割り当てられていることを確かめる | 表に列が足されたのに書き出しに入れ忘れたこと（(1) と (3) は、書き出しに入っていない列には気づけないため） |
| (3) 書き出し直し | 取り込み先から同じ医療機関を書き出し、元の書き出しと、目録の `exportId`・`createdAt`・`producer` と記録庫（`audit/*`）を除いてバイト単位で一致することを確かめる。職種の変更の番号は取り込み先で振り直す（3.1節）ので、バイト単位で一致するのは、元の DB でその医療機関の職種の変更の番号が1から欠けずに並び、空の DB に取り込んだとき（試験の場面）に限る。それ以外の場面の往復は (1) の順位の比較で確かめる | 書き出しと取り込みの往復で変わる値（日時の丸め、文字の正規化、並べ方） |
| (4) 使う形での確かめ | 取り込み先で、6.3節の手順（`--reissue-imported-admin` で取り込んだ管理者を全員戻し、管理者が医師を再設定と二要素認証の登録で再発行し、医師が仮のパスワードから新しいパスワードを決める）で医師をログインさせ、患者の基本情報・版の一覧・受付一覧・記録の確定した版を API で読み、元の DB で同じ API を読んだ本文と（トレースIDを除いて）一致することを確かめる | 行は戻っても、アプリから読めない・違って見えること |
| (5) 記録庫 | 書き出した記録庫を連鎖の検証の部品で確かめて異常がないこと。取り込み先の連鎖の番号1が `tenant_import` で、検証で異常がないこと | 記録庫が壊れずに運べること |

### 7.2 比べる項目と、それを確かめる比べ方

#274 の受入条件の「比べる項目」と対応させる。

| 比べる項目 | 確かめる列・行 | 比べ方 |
| --- | --- | --- |
| 値 | 基本情報の全項目、SOAP の4欄、診療科、来院の種類、同じ日の理由、同一人物の疑いの理由、取り消しの理由、訂正の理由 | (1)(3)(4) |
| 版（訂正の履歴） | 基本情報の版（`version`・`changeKind`・`reason`）、記録の版（`versionNumber`・`supersedesVersionId`・`correctionReason`）、下書きの `revision` と `finalizedFromRevision`、受付の状態の遷移の全部の行、職種の変更の履歴、同一人物の疑いの `generation` と外した記録 | (1)(3)。(4) で版の一覧 |
| 作成者・確定者 | `registeredBy`、`recordedBy`、`acceptedBy`、`attendingPhysician`、`changedBy`、`author`、`finalizedBy`、`createdBy`、`removedBy`、`acknowledgedBy` と、それらが指す職員が取り込み先にいること | (1)。参照先の実在は取り込みの時点（6.2節の5）でも確かめる |
| 日時 | `registeredAt`、`recordedAt`、`acceptedAt`、`changedAt`、`createdAt`、`clinicalAt`、`lastDraftedAt`、`finalizedAt` などを、マイクロ秒まで | (1)(3) |
| データどうしの参照 | 受付→患者、受付→診療科、記録→受付・患者、版→記録・前の版、下書き→確定した版、状態の遷移→受付、印→2人の患者、確かめ終わり→基本情報の版、記録の版→確定時点の患者の基本情報の版（`patientDemographicsVersion`）。書き出しの中で参照がすべて閉じていること（範囲外の参照として目録に挙げたものを除く） | (1)。閉じていることは書き出しのファイルを読んで確かめる |
| 確定した状態 | 記録の確定した版の行と、その中身（取り込み先でも `zero_app` に UPDATE・DELETE がないこと、ADR-0024）、受付のいまの状態（作り直した値）、取り消した受付 | (1)(4) |
| 医療機関ごとの分離 | 8節 | 8節 |

### 7.3 元のデータの作り方

- **決まった場面**：v1 の範囲のすべての項目の種類が1件以上あり、DB の CHECK の符号の一覧の値がすべて1回以上出るデータを、通常の API で作る。例：識別情報の訂正と連絡先の訂正と訂正後の確かめ終わり、別人として登録（候補つき）、同一人物の疑いの印と外した記録、受付の5つの状態すべて（取り消しは理由つき）、同じ患者・同じ日の2件目の受付、確定前の下書き、確定した記録、会計連携へ送った受付（`billing_submitted` の遷移）。氏名に全角空白、SOAP の欄に改行と全角文字、20000 字に近い欄を入れる。試験は、符号の一覧の値がすべて出たことを最初に確かめる（出ていなければ場面の作り方の誤りとして落とす）。#272 の代表症例 CASE-01 の場面で足りるものは、その場面を使ってよい。
- **乱数の列**（`docs/process/design-and-verification.md` 3.5節）：医療機関 A と B の職員の操作（登録、連絡先の訂正、識別情報の訂正、受付、取り消し、下書きの保存、確定）を、種を固定した `System.Random` で選んで並べ、A を書き出して取り込み、7.1節の (1)(2)(3) と 8節の 1〜3 が成り立つことを確かめる。種と操作の列（種類と順番。氏名などの値は出さない）を失敗の文に出す。数本で足りる。

## 8. 医療機関の分離の確かめ方

元の DB に医療機関 A と B を作り、どちらにも 7.3節のデータを作る。B のデータは、A と同じ患者番号（医療機関ごとの連番なので同じになる）、似た氏名を持つようにし、B だけに出る目印の文字列（架空のもの）を氏名・住所・SOAP の欄に入れる。

| 確かめること | 方法 |
| --- | --- |
| 1. 書き出しに他の医療機関が混ざらない | A の書き出しの全ファイルの生のバイト列に、B の行の UUID（患者・受付・記録・版・職員・監査の記録）と B の目印の文字列が1つも出ないこと。日本語を `\uXXXX` に置き換えない書き方（3.2節）なので、生のバイト列で確かめる |
| 2. 書き出しの中の参照が閉じている | A の書き出しのすべての参照が、A の書き出しの中の行を指すこと（範囲外の参照を除く） |
| 3. 取り込み先に他の医療機関が出ない | 空の DB に A を取り込んだ後、医療機関は A の1つだけで、v1 の範囲の各表の行数が元の A の行数と同じこと。B の UUID がどの表にもないこと（所有者の接続で、医療機関を B に設定して0行、A に設定して A の行数） |
| 4. 既にある医療機関に漏れない・混ざらない | 医療機関 C のデータが入った DB に A を取り込み、C の全行が取り込みの前後で変わらないこと（7.1節の (1) と同じ比較）。C の職員で A の患者IDを API で開くと、存在しないIDと同じ応答（ADR-0015）。A の職員で C の患者を検索して0件 |
| 5. 細工した書き出しを拒む | 次の書き出しは、何も書かずに拒み、取り込み先の各表の行が増えず、医療機関の行も作られない（#1634）こと：(a) 受付の `patientId` を C の患者の UUID に書き換えた（参照の実在を、行単位のセキュリティの内側の公開メソッドで確かめるので見つからない）、(b) 行に `tenantId` の項目を足した（知らない項目）、(c) 目録に2つ目の医療機関を足した、(d) ファイルのハッシュ値が合わない、(e) `formatVersion` が 2、(f) 目録の医療機関IDかコードが取り込み先に既にある（同じ書き出しの二重の取り込みを含む）、(g) 記録（`records/clinical_record.ndjson`）の `patientId` を、同じ医療機関の別の患者 Y に書き換えた（それに合わせて `record_version`・`record_draft` の `patientId` も Y にした。受付は患者 X のまま。どの参照も実在するので、組み合わせを確かめないと通る。3.3節の (A)）、(h) 記録の版の `patientDemographicsVersion` を、別の患者にだけある版の番号にした（その患者の版の数より大きい番号）、(i) 受付の `attendingPhysician` を、受付の時点で医師の職種を持たない職員にした（3.3節の (B)）、(j) いま管理者の職種を持つ職員が1人もいない（6.3.3）、(k) 記録の確定した版の `finalizedBy` を、`finalizedAt` の時点で記録を書ける職種を持たない職員（受付の職種だけの職員）にした（3.3節の (B)）、(l) 記録の確定した版の `finalizedBy` を、書き出しのどの職員でもない UUID にした（3.3節の (A)）、(m) 記録の確定した版の `finalizedBy` を、取り込み先に既にある医療機関 C の職員（医師の職種を持つ）の UUID にした（3.3節の (A)。職員の実在を行単位のセキュリティの内側で確かめないと、C の医師として通る）、(n) 確定前の下書きの `author` を、受付の職種だけの職員にした（3.3節の (B)）。(o) 職種の変更の履歴（`access/staff_role_change.ndjson`）の `id` を、範囲（1〜2^53−1。3.1節）の外の値（2^63−1、2^62、上限＋1、0 など）にした。拒んだ後も、DB 全体で共有する職種の変更の連番（`last_value`・`is_called`）は取り込みの前と同じで、取り込み先にいる医療機関 C で職種を変えられること（#384）。(p) 職種の変更の行の `staffId` を書き出しにない職員にした（範囲の中の `id` で）。この場合も連番は動かない（#384）。(q) 職種の変更の2つの行の `id` を同じ値にした（`value.duplicate`。番号は並びの順を決めるのに使うため）。あわせて、範囲の上限ちょうどの `id` は受け付け、取り込み先で振り直されて連番が入れた行の数だけ進むこと、その後に取り込み先の医療機関 C で職種を変え、C を書き出して空の DB に取り込めることを確かめる（#394 のレビュー）。(k)〜(n) は、元の DB にこの食い違いがないので往復の比較では見つからず、細工した書き出しでだけ確かめられる。(a)(b)(c)(g)(h)(i)(j)(k)(l)(m)(n)(o)(p)(q) は件数とハッシュ値を書き直して、目録の確かめを通した上で試す |
| 6. 書き出しが他の医療機関を指定できない | 書き出し・取り込みの口は医療機関を引数に取らず、`ITenantContext` からだけ決まる。`ITenantPortableSection` の実装のメソッドの引数に `TenantId` がないことを、モジュールの構造の試験（`tests/Zero.Api.Tests/ModuleStructureTests.cs`）に足して確かめる（今は、医療機関IDを引数に取る公開メソッドを見つける検査はない）。A の職員の権限・セッションでは呼べない（HTTP の口がない） |

3.5節の乱数の列の試験は、1〜3 を操作の列の後で確かめる。

主な防御（医療機関の分離）を新しい経路で作るので、実装のPRでは、わざと壊して試験が落ちることを確かめる（3.5節の後半）。壊す例：書き出しの読みの共通フィルタを外し、行単位のセキュリティも外した接続で読む → 1 が落ちる。取り込みの参照の確かめを外す → 5(a) が落ちる。記録の受付と患者の組み合わせの確かめを外し、実在だけを確かめる → 5(g) が落ちる。記録の版の患者と基本情報の版の組を確かめず、版の番号の実在だけを見る → 5(h) が落ちる。目録の網羅の割り当てから1列を消す → (2) が落ちる。

## 9. 範囲の広げ方

- 新しい関門（完了の定義、CI の必須の検査の追加）にはしない。実演の試験は、今ある試験のプロジェクト（`tests/Zero.Api.Tests`）の中に置き、今の CI の試験として流れる。
- 7.1節の (2) 目録の網羅は、v1 の範囲の表（4.2節で「書き出す」「作り直す」とした表）の列だけを見る。新しい表は、範囲に足すまで見ない。範囲の中の表に列を足したときに落ちるのは、実演の「範囲の中は欠けなく」という主張が崩れたことを示すためで、範囲を広げることを迫るものではない（列を4.2節に割り当てれば通る）。
- マイルストーンの区切りで、そのマイルストーンで増えたデータの種類を範囲に足す（版を上げ、4.2節・5節を直す）。ROADMAP の M3 の行と M4 の行には #271 で書いてある。実装のチケットで、M5 の行（診療支援層の保存先を含めるか。11節）にも同じ書き方があるかを確かめ、なければ足す。
- 次に足す候補：M3 の区切りで会計連携の台帳（`billing_link.*`。足し方は 14節）と M3 で増える種類（予約、病名、処方、検査など）。M4 で医療機関の設定、認証と認可の出来事の履歴、監査の記録庫の取り込み先での扱い。
- 新規開業の初期設定と承継の移行は、この実演とは別の検証として ROADMAP の M4 に残す（#271 で書いてある。実装のチケットで、実演の結果と合っているかを確かめる）。

## 10. 失敗したときの扱い

> 取り込みの行は要点だけ。場面ごとの文・終了コード・残る記録は `tenant-import-retry.md` 8節（#1634）。

| 場面 | 扱い |
| --- | --- |
| 書き出し先のフォルダが空でない | 何もせずに失敗 |
| 書き出しの途中で止まった | 一時フォルダが残るだけで、書き出し先の名前にはならない（6.1節の5）。一時フォルダは次の書き出しの前に消す。監査には残らない（書き出しは終わっていない） |
| 書き出しの監査の記録に失敗 | 一時フォルダを消して失敗（6.1節の4） |
| 取り込みの検証（6.2節の1〜3）で失敗 | 何も書かずに失敗（職種の変更の連番も動かさない。3.1節） |
| 取り込みのトランザクションの中で失敗（型の検証、参照の実在、DB の制約、マスタの読み込み、有効化） | トランザクションを取り消し、終了コード1。医療機関の行もマスタの版も残らない。残るのは取り込みの記録（始めた・失敗した理由の規則の符号）だけ。職種の変更の連番は、取り込みの中で引いた番号（入れようとした行の数まで）が飛ぶだけ（3.1節）。原因を直せば、同じ DB でもう一度取り込める |
| コミットの結果が分からない（接続が切れた） | 失敗と扱わず「結果が分からない」と出し、終了コード2。全部入ったか、何も入っていないかのどちらか。同じコマンドをもう一度流すと、入っていれば「取り込み済み」と出て何も変わらず、入っていなければ取り込む |
| 取り込んだ管理者を戻す口（6.3.2）の条件に反した | 何も変えずに失敗。失敗の文に患者の情報・ほかの利用者の利用者IDを出さない |
| 同じ書き出しを二重に取り込んだ | 6.2節の3 で何も書かずに拒む（医療機関ID・コードが既にある） |
| 書き出しと取り込みで ZERO の版が違い、DB の形が違う | 判断は `formatVersion` だけで行う。取り込みは今の DB の形に入れる（取り込み先は先に `--migrate` を済ませる）。v1 では同じ版どうしだけを試す |
| ログ・出力 | 患者の情報を出さない（3.1節） |

## 11. #273（継続管理の通し）との関わり

#273 は、診療支援層を本体の外に置き、自分の保存先に割当・連絡の結果・引継ぎを持つ（ADR-0007 の基本形）。この設計メモとの関わりは次のとおり。

- 診療支援層の保存先のデータ（`care` スキーマ。#273 で作った）は、この v1 の範囲に入れない。目録の `excluded` に `care` として載せる（4.2節）。診療支援層の保存先が決まったら、それを「医療機関の書き出し」の別の部分として書き出すか、診療支援層が自分で書き出すかを、M5 の区切りで決める（9節）。→ #560 で、医療機関の書き出しの部分 `care` として、宿主が自分の項目の種類を書き出すと決めた（17節、ADR-0044）。
- 本体の内部のID（`PatientId` など）は、書き出しと取り込みでそのまま保つ（2.2節）。診療支援層が本体の患者を内部のID（FHIR の `Patient.id` に当たるもの）で指すなら、移行の後もその参照は有効なまま。#273 の設計がこれと違う前提（移行でIDが変わる、患者番号で指す、など）を置くなら、そろえる。→ #273 は患者番号（連携元の業務上の識別子）で指す（ADR-0027）。患者番号も書き出しと取り込みで保つ（4.2節の `patients.patient`・`patient_number_counter`）ので、同じ書き出しで運べば同じ患者を指したまま。確かめ方は 17.2 の (2) と 17.9 の4。
- 正規URL・識別子の名前空間（#307）は、この形では使わない（形の名前は `zero.tenant-export` で、URL にしない）。

## 12. 未決事項

1. **取り込み先での過去の監査ログの扱い**（M4）：記録庫を、取り込み先の別の表に読み取りだけで入れて検索できるようにするか。入れるなら、稼働中の連鎖とは別の表にし、計算済みのハッシュ値を持つ行を書くのは取り込みの手順だけにする（2.3節）。`access.auth_event`・`access.authorization_denial`・`access.second_factor_change`・`access.operator_account_action`・`access.user_notice_ack` も同じときに決める。T-25 で記録の版のハッシュ値の連鎖（ADR-0024）ができたら、その連鎖も同じ問いを持つ（取り込み先で連鎖を続けるか、記録庫にするか）ので、T-25 の設計で決める。監査ログの保存期間の要求（NFR-017・NFR-029・NFR-040）と合わせる。
2. **同じ DB での取り込みのやり直し**：決めて、実装した（#1634。`tenant-import-retry.md`、ADR-0069）。取り込み全体を1つのトランザクションにして何も残さず、消す口は作らない。時計のずれ（#337）の扱いも同じ設計メモの7節。
3. **認証の再発行の手順**：6.3節で決めた（code レビューの必須2を受けて、未決から外した）。手順書は `docs/operations/moving.md`（#1633）。
4. **書き出したファイルの守り**（M4・本番前に必ず決める）：暗号化、署名（改ざんの検出）、置き場所と消し方。v1 はフォルダの権限だけで、ハッシュ値は運ぶ途中の壊れを見つけるだけ。書き出しのフォルダに書ける者は、目録の件数とハッシュ値を書き直せば、型として正しい値（たとえば取り込んだ職員の職種に管理者を足す）を拒まれずに入れられる。8節の5 の細工の試験は参照の細工を拒むが、正規の値の範囲の書き換えは試験では防げないので、署名で扱う（セキュリティのレビューの推奨2・3）。実際の受け渡しの方法と置き場所が決まる M4 で、本番前の受入条件にする。
5. **全患者の書き出しを職員の操作にするか**（M4 の画面）：権限の一覧（REQ-701）に足すか、運用者の手順のままにするか。
6. **量**：v1 は1つのトランザクションで全部を取り込む。実際の診療所の量（数万人・数十万の記録）で長いトランザクションにならないかは、M4 で規模を決めた架空のデータで測る。
7. **#307 との境界**：FHIR の変換が、DB を直接読む代わりにこの書き出しの項目の種類（または同じ公開の型）を入力にするか。入力をそろえれば、「書き出しに入っていて FHIR に落ちる項目」を項目の種類ごとに一覧にしやすい。#307 の設計メモで決める。

## 13. テストの方針と、実装の後に動かして確かめること

### 13.1 受入テスト（qa が先に書く。リスクA）

- 7節の (1)〜(5) と 8節の 1〜6 を、受入条件ごとに名前で分かる試験にする（例：`Export_ContainsNoRowOfOtherTenant`、`Import_RejectsReferenceToPatientOfExistingTenant`）。
- 4節の区別（書き出す・書き出さない・作り直す）のうち、書き出さないものが書き出しに入っていないことを確かめる：書き出しの生のバイト列に、元の DB の `password_hash` の値・二要素の秘密（Base32 と16進）・セッションIDが出ないこと。
- 7.3節の乱数の列の試験を数本。
- 二重に送った場合（完了の定義のリスクA）：`Import_RejectsTheSameExportImportedTwice`。同じ書き出しを2回取り込み、2回目が何も書かずに拒まれ、1回目の取り込みの行が変わらないこと（8節の5の (f)）。
- 6.3節の認証の作り直し：
  - `Import_CreatesImportedUsersAwaitingReissueAndTheyCannotLogIn`：取り込んだ利用者は、元のパスワードとワンタイムコードでも 401 で、応答がパスワードの違いと区別できないこと。
  - `ReissueImportedAdmin_SucceedsOncePerImportedAdmin`：取り込んだ管理者 A・B を順に戻せること（A が `active` になった後でも B を戻せる）。同じ利用者への2回目は失敗すること。同じ利用者に同時に2つ呼んで1つだけ成功すること。
  - `ReissueImportedAdmin_FailsOnATenantWithoutImportedUsers`：通常の医療機関（`--create-initial-admin` で作った）では、どの利用者を指しても失敗し、何も変わらないこと。
  - `ReissueImportedAdmin_RejectsAUserWithoutTheAdminRole`：管理者の職種のない取り込んだ利用者を指すと失敗すること。
  - `ReissueImportedAdmin_ReplacesAPartialReissue`：再発行の途中（仮のパスワードだけを持つ）の取り込んだ管理者を戻すと、仮のパスワードが使えなくなり、運用者が設定したパスワードと新しい鍵でログインできること。
  - `ReissueImportedAdmin_RecordsTheOperationInTheAuditChain`：`imported_admin.reissued` が認証の出来事と監査の連鎖に残り、出力と記録にパスワードが出ないこと。出力に、残した監査の記録の連鎖の番号と日時が出ること（6.3.2 の突き合わせ）。
  - 取り込んだ医療機関でも防止が今と同じに働くこと（6.3.3。セキュリティのレビュー S-1）：
    - `TwoPersonRule_AnImportedAdminCannotRestoreAnotherImportedAdminAlone`：戻した管理者 A が、まだ戻っていない取り込んだ管理者 B の再設定と登録の両方を行おうとすると、片方が 409 になり、B は `awaiting_reissue` のままでログインできないこと。
    - `TwoPersonRule_AnImportedAdminCannotRestoreANonAdminAloneWhileAnotherImportedAdminAwaits`：B がまだ戻っていないうちに、A が医師 P の再設定と登録の両方を行おうとすると片方が 409 になること。
    - `TwoPersonRule_AppliesAfterAllImportedAdminsAreRestored`：A・B を運用者が戻した後、A が P の再設定と登録の両方を行うと片方が 409 になり、A が再設定・B が登録と分ければ通って P が `active` になること。
    - `ImportedTenantWithASingleAdmin_AdminRestoresANonAdminAloneAndItIsRecorded`：取り込んだ管理者が A だけの医療機関では、A が P の再設定と登録の両方を行えて、`reset_and_enrol` の抽出に出ること（管理者が1人の医療機関と同じ）。
  - 今ある医療機関の防止が弱まらないこと（判定は変えないが、6.3.3 の「前提を崩しうる操作」の表の行を、退行を見つける試験として置く）：
    - `TwoPersonRule_StillAppliesAfterAnotherAdminsSecondFactorIsRemoved`：管理者 A・B の医療機関で、A が B の2つ目の要素を外した後も、A が医師 P の再設定と登録の両方を行うと片方が 409 になること。
    - `TwoPersonRule_StillAppliesWhileAnotherAdminHasNotEnrolledASecondFactor`：鍵を登録していない管理者 B がいる医療機関で、同じく片方が 409 になること。
    - `TwoPersonRule_StillAppliesWhileAnotherAdminIsOnATemporaryPassword`：B が仮のパスワードの途中でも、同じく片方が 409 になること。
    - `TwoPersonRule_AnAdminCannotRestoreAnotherActiveAdminAlone`：A が `active` の管理者 B の再設定と登録の両方を行うと片方が 409 になること。
  - `CredentialStatus_CannotStayAwaitingReissueWithBothCredentials`：`awaiting_reissue` の行にパスワードと鍵の両方を書くと DB の CHECK で拒まれること。
  - `ImportedPhysician_ReissuedByAdmin_CanLogInAndSetANewPassword`：二要素認証の鍵のない利用者への再設定・登録・仮のパスワードでのログイン・新しいパスワードの設定が通ること。
- 試験は空の DB を試験ごとに作る（`tests/Zero.Api.Tests/TestDatabase.cs` の仕組み）。

### 13.2 実装の後に動かして確かめること（実装者・qa）

- 開発用の DB で `--seed-dev-data` の後に CASE-01 の場面を画面で通し、`--export-tenant` で書き出し、新しい空の DB を `--bootstrap-db`・`--migrate` して `--import-tenant` し、`--reissue-imported-admin` で取り込んだ管理者を全員戻し、2人の管理者で医師を再発行し（6.3.3）、医師でログインして同じ患者の記録が同じに見えることを画面で確かめる（手順書の下書きになる）。
- 書き出したフォルダを目で開き、日本語がそのまま読めること、患者の情報が標準出力に出ていないこと、フォルダの権限が 0700 であることを見る。
- 8節の壊して確かめる3例を行い、PR 本文に壊した箇所と落ちた試験を書く。

## 14. 会計連携の台帳を範囲に足す（BL-7。#433 で決めた）

#433 の受入条件の1つ目（着手前の設計）。土台は ADR-0028（形と範囲。範囲はマイルストーンの区切りで版を上げて広げる）、ADR-0035（レセコンの受付の持ち主、受付の結び付け）、`docs/specs/billing-link-m3.md`（4節の表、9節の BL-7、12節・13節）、`docs/specs/billing-medical-data.md`（中途データの表）。危険事象は HZ-306（主）、HZ-107、HZ-305。この節は、1〜13節の決まり（2.2 のIDを保つ、3.2 の書き方、3.3 の確かめ、5.4 の版の決まり、6.2 の1つのトランザクション、10節の失敗の扱い）をそのまま当て、会計連携（`billing_link`）に固有のことだけを書く。

### 14.1 目的と利用場面

| 場面 | 守ること |
| --- | --- |
| 引っ越し・復元の演習で、会計連携を使っていた医療機関を取り込む | 取り込み先で、送った受付を「未送信」と見なして同じ受付をもう一度送らない。結び付けた受付を別のレセコンの受付に結び付け直さない（HZ-306） |
| 送った結果が分からないまま書き出した（送信中・不明） | 取り込み先で「不明」として照会を促し、「未送信」にしない |
| `receipt_system` の医療機関を取り込む | レセコンの受付の持ち主の設定が既定（`zero`）に戻らない。戻ると、取り込み先で ZERO から来院を送り、レセコンに同じ受付が2つできる（ADR-0035 決定2） |
| 照合・「レセコンで直した」・閲覧の記録を後から確かめる | 追記だけの記録が欠けずに移る（REQ-504 の3、REQ-505 の3） |

### 14.2 比べた案と選んだもの

**範囲**

| 案 | 評価 |
| --- | --- |
| A（採用）`billing_link` の全部の表を範囲に入れる。いまの対応の表（`*_current`）だけ作り直す | 送信・試行・結果・結び付けがそろって移り、取り込み先の重複の守り（一意の索引・送信のある受付への 409）がそのまま効く。4.1節の「履歴が正本、いまの状態は作り直す」に合う |
| B 送信の台帳と結び付けだけを入れ、照合・閲覧の記録・印の試みは外す | 外した記録は保存期間のある追記だけの記録（REQ-504 の3 など）で、移った先で欠ける。外す理由がない（量は小さい） |
| C 受理した送信だけを入れる | 不明・送信中の送信が消え、取り込み先で「未送信」に見えて二重に送る（受入条件2に反する） |

**M2.5 の形の送信の行**（受入条件3。`billing-link-m3.md` 4.2 の `ck_submission_new_visit_registration_required` は `NOT VALID` で、BL-1 より前に作られた行を検証していない。この CHECK を満たさない行は、取り込み先の INSERT で拒まれる）

対象は、この CHECK を満たさない送信の行全部とする：来院の送信で `visit_time`・`physician_code`・`physician_link_id`・`department_link_id`・`department_id` のどれかが NULL か `owner` が `zero` でない行（M2.5 の行）と、中途データの送信で `record_change_count` が NULL の行（BL-5 の移行より前の BL-4 の行）。

| 案 | 評価 |
| --- | --- |
| A（採用）書き出しで、この行が1件でもあれば何も書き出さずに失敗する（規則の符号 `billing_link.legacy_submission_present`、件数だけを出す）。取り込みでも、この形の行を書く前の確かめ（6.2節の1〜3）で拒む | この行ができるのは、BL-1 の移行（2026-12-08）より前に作った DB だけで、どれも架空のデータの開発・試験用の DB である。ZERO はまだ実際の診療に使われておらず、これから作る本番の DB は BL-1 の後の移行から始まるので、`NOT VALID` の CHECK がすべての行に効いており、この行は作れない（`NOT VALID` の CHECK は所有者の接続の新しい行にも効くので、CHECK を外さない限り）。本番で起こらない形のために形式や守りを広げない。起きたら「作れないはずの行がある」ことを知らせて止まる |
| B 範囲から外す（その行だけ書き出さない） | 取り込み先で、その受付に送信がないことになり「未送信」に見えて、同じ受付をもう一度送れる（受入条件2・HZ-306 に反する）。受付の遷移 `billing_submitted` の `sourceId` も宙に浮く |
| C 入れられるように CHECK を変える（「M2.5 の行」の印の列を足し、`VALIDATE` する） | 実行用の利用者が新しい M2.5 の行を書ける道が開く。塞ぐには日時の条件などが要り、取り込みが日時を書く以上、守りにならない。本番に存在しない行のために、関門（DB の制約）を緩めることになる |
| D 取り込みだけ所有者の接続で入れる（`NOT VALID` の CHECK は、所有者でも新しい行には効くので、実際には CHECK を外して入れることになる） | 取り込みが実行用の利用者の権限の外で書く道になる（3.1節の接続の決まりを崩す） |

開発用の DB で失敗したときは、DB を作り直して `--seed-dev-data` から始める（開発用の初期データは対応表だけを入れ、送信の行を作らない。`DevelopmentSeed`）。この形の行を持つ DB を移す必要が出たら（本番でないので起こらない見込み）、そのときに C を、関門の変更として独立のレビューつきで設計する（14.10 の1）。

**取り込み先で二重に送らないこと**（受入条件2）は、新しい仕組みを足さずに、次の3つで守る。

1. 書き出しは、受付（`reception.*`）と会計連携を、同じ `REPEATABLE READ` の時点で読む（6.1節の2）。元の DB では、送信の行・試行・受付の遷移 `billing_submitted` は1つのトランザクションで書かれ（visit-flow.md 6.5）、結果の行と `zero` の結び付けも1つのトランザクションで書かれる（billing-link-m3.md 4.1）。同じ時点で読めば、片方だけが書き出しに入ることはない。
2. 取り込みは、全部の項目の種類を1つのトランザクションで入れ（6.2節の5）、14.5 の確かめに1つでも反したら全体を取り消す。台帳だけ・結び付けだけが入った状態は作られない。
3. 取り込んだ行には、元の DB と同じ一意の索引（来院の鍵 `ux_submission_visit_key`・`ux_submission_visit_department`、中途データの鍵 `ux_submission_medical_data_key`、結び付けの `ux_visit_link_encounter`・`ux_visit_link_receipt_visit`）と、送信のある受付への 409 の判定（visit-flow.md 6.5）がそのまま効く。結果のない試行は、開始の時刻から期限までは「送信中」、期限を過ぎれば「不明」と読む（`BillingStatusRules.Decide`）ので、書き出しの時点で送信中だった試行は、取り込み先でも「送信中」か「不明」になり、期限の後は照会を促す（どちらも「未送信」にならない）。

書き出しの後に元の環境で送った分は、取り込み先にない（HZ-305 と同じ形）。持ち主が `zero` なら、取り込み先で送る前の確かめ（billing-link-m3.md 6.1）が、レセコンにすでにある受付を見つけて止める（2つ目の守り）。手順書（`docs/operations/moving.md` 7節）では、元の医療機関を無効にし、アプリを止めてから書き出す（HZ-305）。

**ほかのモジュール（Orders）を指す値**：中途データの明細（`submission_drug_item.prescription_id`・`prescription_version_id`）と「レセコンで直した」の記録（`manual_resolution.prescription_versions`・`disease_versions`）は、処方・病名（Orders）を指す。Orders は、まだ書き出しの範囲にない（#447）。

| 案 | 評価 |
| --- | --- |
| A（採用）Orders が範囲の外の間は、範囲の外の参照として目録の `externalReferences` に挙げ、値のまま保つ（今の `billing_submitted` の `sourceId` と同じ扱い）。Orders を範囲に足すチケット（#447）か BL-7 の、後に入る方が、これらを Orders の公開の確かめの口（実在と、患者・受付の組み合わせ）で確かめる参照に変え、`externalReferences` から外す | 明細は送ったときの写し（薬のコード・名前・量・用法）を自分の行に持つので、Orders がなくても「何を送ったか」は欠けない。BL-7 を #447 の後に待たせずに済む |
| B BL-7 を #447 の後に回す | 受入条件に Orders の依存はなく、待たせる理由が弱い |
| C 明細の Orders への参照を書き出さない | 送った処方と ZERO の処方の版を結べなくなり、送った後に変わった印（billing-link-m3.md 12.3）の比べが取り込み先でできない |

取り込み先で Orders の行がない間、送った後に変わった印は「変わった」の側に出る（送った版が見えないため）。これを安全の根拠にはしない（#483 のレビュー）。印を見た医事職員が中途データを削除すると、送り直しは処方がないので `medical-data-empty` で止まり、レセコンの中途データだけが消えるからである。

| 案 | 評価 |
| --- | --- |
| (a) 演習の取り込み先では会計連携を止める | 取り込み先が演習か引っ越しかを ZERO は区別できず、止める・戻す仕組み（設定か運用者の口）が新しく要る。引っ越しの先では照会・照合も止まる |
| (b)（採用。#433）ZERO に送り直す処方がない受付では、中途データの削除を送らない（409 `no-prescriptions-to-resend`。billing-link-m3.md 12.4） | 処方が見えない取り込み先でも、処方を全部やめた受付でも、レセコンの中途データを消してから送り直せない状態に入らない。処方を全部やめた受付は、レセコンで直接直して「レセコンで直した」を記録する（今もある道）。照会・照合・来院の送信は止めない（#540 で変更：処方をすべて取消した受付は削除を受ける。409 は処方の見えない取り込み先などに絞られる。`prescriptions.md` 15.8 の3・7） |

Orders を範囲に足したら（#447）、取り込み先でも送った版が見えるので、印の食い違いはなくなる。(b) の止め方はそのまま残す（処方を全部やめた受付の扱いとして意味がある）。

### 14.3 モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Modules.BillingLink` | 項目の種類 `billing_link.*`（14.4）の書き出しと取り込み（`ITenantPortableSection` の実装。`BillingLinkPortability` など）。M2.5 の形の行の確かめ（14.2）、いまの対応の作り直し、14.5 の確かめ |
| `Zero.Modules.Reception` | `IPortableEncounterCheck` の返す事実（`PortableEncounterFacts`）に、担当医（`AttendingPhysician`）と診療科（`DepartmentId`）を足す。診療科の実在をまとめて確かめる口（例：`IPortableDepartmentCheck`）と、取り込んだ受付の遷移のうち `cause = 'billing_submitted'` のものを `(encounterId, sourceId)` で返す口（例：`IPortableEncounterCheck.GetBillingSubmittedSourcesAsync`）を足す。Reception の取り込みの (B) の一覧（3.3節）の「会計連携へ送った遷移」の行は、14.5 のとおり会計連携の側で確かめる形に変える |
| `Zero.Modules.Access` | 今の `IPortableStaffCheck`（職員の実在、時点の職種）をそのまま使う |
| `Zero.Modules.Patients` | 今の `IPortablePatientCheck`（患者の実在）をそのまま使う |
| `Zero.Api`（運用者の手順） | 呼ぶ順に BillingLink を足す（`SectionOrder`）。目録の `scope`・`externalReferences` を直す（14.6） |

呼ぶ順：Tenancy → Access → Patients → Reception → Records →（Orders を範囲に足したら Orders）→ BillingLink。Audit は今のとおり最後に検証だけ。BillingLink は Reception・Records・Orders を参照し、ほかのモジュールは BillingLink を参照しない（ADR-0023 の依存の向き）。

### 14.4 表ごとの割り当てと項目の種類

医療機関ID（`tenant_id`）は各行に書かない（2.2節）。表はすべて 4.2節の割り当てに足す（4.2節の `billing_link.*` の行は、この節を指すように直す）。

| スキーマ.表 | 扱い | 理由・作り直しの規則 |
| --- | --- | --- |
| `billing_link.patient_link` | 書き出す | 患者の対応の記録（追記だけ） |
| `billing_link.patient_link_current` | 作り直す | 患者ごとに、その患者の対応の行（付け替えの列 `replaces_link_id` は CHECK で常に NULL なので、患者ごとに1行）から：`link_id` ＝ その `id`、`external_patient_number` ＝ その値。1人の患者に2行以上あれば拒む（`billing_link.patient_link_duplicate`）。患者番号の重なりは一意の索引 `ux_patient_link_current_number` が止める |
| `billing_link.physician_link`・`billing_link.department_link` | 書き出す | 医師・診療科の対応の記録（追記だけ） |
| `billing_link.physician_link_current`・`billing_link.department_link_current` | 作り直す | 職員（診療科）ごとに、付け替えの鎖（`replaces_link_id` でたどる）の先頭（ほかの行から置き換えられていない行）から：`link_id`・`receipt_physician_code`（`receipt_department_code`）。鎖の決まりは 14.5 の (B) |
| `billing_link.submission` | 書き出す。`previous_generation` は書かない | `previous_generation` は挿入の前のトリガー `submission_previous_generation` が `generation - 1` から入れる（書き出しても上書きされるので、書かずに作り直しとして扱う） |
| `billing_link.submission_attempt`・`billing_link.submission_attempt_result` | 書き出す | 試行と結果。結果のない試行も書き出す（14.2 の3） |
| `billing_link.submission_drug_item`・`billing_link.submission_drug_item_timing` | 書き出す | 送った中途データの明細の写し |
| `billing_link.submission_disease_item` | 書き出す（形の版6。#467） | 送った中途データの病名の明細の写し（BL-4b） |
| `billing_link.submission_lab_item` | 書き出す（形の版25。#543） | 送った中途データの当日の検査の明細の写し（`billing-medical-data.md` 12.4） |
| `billing_link.submission_nutrition_item` | 書き出す（形の版25。#543） | 送った中途データの栄養指導の明細の写し（実施の事実だけ。12.4） |
| `billing_link.visit_link` | 書き出す | 受付の結び付け |
| `billing_link.awaiting_billing_mark` | 書き出す | 「会計待ち」の印の試み（`receipt_system`） |
| `billing_link.manual_resolution` | 書き出す。`seq` は取り込み先で振り直す | `seq` は DB 全体で1つの連番（`GENERATED BY DEFAULT AS IDENTITY`）。`access.staff_role_change.id` と同じ理由（3.1節、#384）で、書き出しの値は並びの順を決めるのにだけ使い、その順に入れて取り込み先の連番で振り直す（行を指す参照は `id` だけで、`seq` を指す表はない）。範囲（1〜2^53−1）と重なりは同じく確かめる（`value.out_of_range`・`value.duplicate`） |
| `billing_link.setting_change` | 書き出す | レセコンの受付の持ち主の設定の変更の記録（`billing-link-m3.md` 4.3。値は最新の読める revision から決まる。`BillingLinkSettingStore.ReadOwnerAsync`）。書き出さないと、取り込み先が既定の `zero` で動く（14.1） |
| `billing_link.reconciliation_run`・`billing_link.reconciliation_item` | 書き出す | 照合の記録（REQ-504 の3） |
| `billing_link.receipt_visit_list_view` | 書き出す | レセコンの受付の一覧を見た記録（閲覧の記録の中身。監査の記録の `target_id` から指される） |
| `billing_link.__ef_migrations_history` | 書き出さない | 移行の記録（目録の `producer.migrations` に名前だけ書く） |

項目の種類（5.3節の表に足す。ファイルは `billing_link/<表の名前>.ndjson`）：

| 項目の種類 | 項目（JSON の名前） | 並べ方 |
| --- | --- | --- |
| `billing_link.patient_link` | `id`, `patientId`, `externalPatientNumber`, `linkedAt`, `linkedBy`, `verification`, `replacesLinkId`, `reason` | `id` |
| `billing_link.physician_link` | `id`, `staffId`, `receiptPhysicianCode`, `linkedAt`, `linkedBy`, `replacesLinkId`, `reason` | `id` |
| `billing_link.department_link` | `id`, `departmentId`, `receiptDepartmentCode`, `linkedAt`, `linkedBy`, `replacesLinkId`, `reason` | `id` |
| `billing_link.submission` | `id`, `encounterId`, `patientId`, `kind`, `generation`, `idempotencyKey`, `requestedAt`, `requestedBy`, `patientLinkId`, `externalPatientNumber`, `serviceDate`, `departmentCode`, `departmentId`, `departmentLinkId`, `attendingPhysician`, `physicianCode`, `physicianLinkId`, `visitKind`, `visitTime`, `owner`, `finalizedRecordCount`, `recordChangeCount`, `visitLinkId`, `drugItemCount`, `diseaseItemCount`, `targetSubmissionId`, `targetKind`, `previousGenerationId`, `cancellationReason` | `id` |
| `billing_link.submission_attempt` | `id`, `submissionId`, `submissionKind`, `attemptNumber`, `mode`, `attemptKey`, `startedAt`, `startedBy` | `submissionId`, `attemptNumber` |
| `billing_link.submission_attempt_result` | `attemptId`, `submissionKind`, `mode`, `outcome`, `externalVisitRef`, `externalDataRef`, `errorCode`, `unknownCause`, `differentItems`, `partialRegistered`, `finishedAt` | `attemptId` |
| `billing_link.submission_drug_item` | `submissionId`, `submissionKind`, `itemNo`, `prescriptionId`, `prescriptionVersionId`, `lineNo`, `drugCode`, `drugClaimCode`, `drugName`, `dispensing`, `route`, `doseMode`, `doseAmount`, `doseUnit`, `doseSubstance`, `dosePer`, `usageCode`, `timesPerDay`, `durationKind`, `durationValue`, `conversions` | `submissionId`, `itemNo` |
| `billing_link.submission_drug_item_timing` | `submissionId`, `itemNo`, `itemDoseMode`, `timing`, `amount` | `submissionId`, `itemNo`, `timing` |
| `billing_link.visit_link` | `id`, `encounterId`, `patientId`, `patientLinkId`, `externalPatientNumber`, `serviceDate`, `receiptDepartmentCode`, `externalVisitRef`, `owner`, `sourceAttemptId`, `sourceAttemptKind`, `linkedAt`, `linkedBy` | `id` |
| `billing_link.awaiting_billing_mark` | `id`, `submissionId`, `submissionKind`, `visitLinkId`, `outcome`, `errorCode`, `triedAt`, `triedBy` | `id` |
| `billing_link.manual_resolution` | `id`, `seq`, `encounterId`, `patientId`, `kind`, `submissionId`, `visitLinkId`, `recordChangeCount`, `prescriptionVersions`, `diseaseVersions`, `note`, `idempotencyKey`, `resolvedAt`, `resolvedBy` | `seq` |
| `billing_link.setting_change` | `id`, `key`, `revision`, `oldValue`, `value`, `reason`, `changedBy`, `changedAt` | `key`, `revision` |
| `billing_link.reconciliation_run` | `id`, `serviceDate`, `owner`, `outcome`, `unknownCause`, `itemCount`, `reconciledAt`, `reconciledBy` | `id` |
| `billing_link.reconciliation_item` | `id`, `runId`, `seq`, `kind`, `encounterId`, `patientId`, `submissionId`, `visitLinkId`, `externalVisitRef`, `zeroVisitState`, `zeroEncounterCancelled`, `reasons`, `ownerSplitSign`, `encounterAlreadyLinkedUnknown`, `receiptPatientNumber`, `receiptDepartmentCode`, `receiptPhysicianCode`, `receiptVisitTime`, `relatedEncounterId` | `runId`, `seq` |
| `billing_link.receipt_visit_list_view` | `id`, `serviceDate`, `patientFilterId`, `shownPatientCount`, `unmatchedRowCount`, `viewedAt`, `viewedBy` | `id` |

書き方（3.2節に足す）：

- 量（`doseAmount`・`amount`。`numeric(14,4)`）は、JSON の数ではなく、小数点以下4桁の10進の文字列で書く（例：`"0.5000"`）。JSON の数は読み手によって2進の浮動小数に丸められ、用量が変わりうるため（CLAUDE.md の「用量」は専用の型）。取り込みは、量の専用の型（Orders の `Dose` の量と同じ範囲・桁）に読んでから入れる。
- 時刻だけの値（`visitTime`・`receiptVisitTime`。`time`）は `HH:mm:ss`。
- 文字列の配列（`differentItems`・`partialRegistered`・`conversions`・`reasons`）と UUID の配列（`prescriptionVersions`・`diseaseVersions`）は、保存の順のままの JSON の配列。NULL は `null`、空の配列は `[]`（区別する）。
- 設定の値（`oldValue`・`value`）は、保存されている文字列（JSON の文字列を表す文字列。`BillingLinkSettingKeys` の注記）のまま書く。

### 14.5 取り込みで確かめること

DB の制約（同じモジュールの中の複合の外部キー、一意の索引、CHECK）が確かめることは DB に任せる。会計連携の表は、外部キーで同じ受付・同じ患者・同じ患者番号を縛っている（`fk_submission_visit_link`、`fk_visit_link_patient_link_*`、`fk_submission_patient_link_*`、`fk_submission_physician_link_*`、`fk_submission_department_link_*`、`fk_submission_target`、`fk_submission_previous_generation`、`fk_manual_resolution_*`、`fk_reconciliation_item_*` など）。入れる順は親から子：患者の対応 → 医師・診療科の対応（鎖の順。根から）→ いまの対応の作り直し → 来院の送信 → その試行 → その結果 → 受付の結び付け → 中途データ・削除・取消の送信（種類と世代の順）→ その試行・結果・明細・時点の量 → 印の試み → 「直した」の記録（書き出しの `seq` の順）→ 設定の変更（`key`・`revision` の順）→ 照合の実行・行 → 閲覧の記録。

**(A) モジュールをまたぐ参照の実在と組み合わせ**

| 項目の種類 | 参照 | 確かめること | 使う口（持ち主） |
| --- | --- | --- | --- |
| `patient_link` | `patientId` | 患者が実在する | Patients |
| `physician_link` | `staffId` | 職員が実在する | Access |
| `department_link` | `departmentId` | 診療科が実在する | Reception（足す口） |
| `submission` | (`encounterId`, `patientId`) | 受付が実在し、受付の患者が `patientId` と同じ。`serviceDate` が受付の診療日と同じ。`attendingPhysician` が受付の担当医と同じ。`departmentId` が NULL でなければ受付の診療科と同じ（通常の書き込みは、どれも受付から写す） | Reception（`PortableEncounterFacts` を広げる） |
| `visit_link` | (`encounterId`, `patientId`) | 受付が実在し、受付の患者が `patientId` と同じ。`serviceDate` が受付の診療日と同じ（`receipt_system` の結び付けは `ReceiptVisitOperations` が受付の診療日と比べてから作り、`zero` の結び付けは受付から写した送信の `service_date` を写す。DB の外部キーと一意の索引 `ux_visit_link_receipt_visit` はこの組み合わせを縛らない。中途データの送信と「会計待ち」の印は結び付けの `serviceDate` を使うので、違う日の結び付けが入ると、ある日の処方が別の日のレセコンの受付に送られる） | Reception（`PortableEncounterFacts`） |
| `manual_resolution`・`reconciliation_item` | (`encounterId`, `patientId`)、`relatedEncounterId` | 受付が実在し、患者が同じ（`patientId` が NULL でない行）。`relatedEncounterId` は受付が実在する | Reception |
| `receipt_visit_list_view` | `patientFilterId` | NULL でなければ患者が実在する | Patients |
| 各行の職員（`linkedBy`、`requestedBy`、`attendingPhysician`、`startedBy`、`triedBy`、`resolvedBy`、`changedBy`、`reconciledBy`、`viewedBy`） | `StaffId` | 職員が実在する | Access |
| `submission_drug_item`（`prescriptionId`・`prescriptionVersionId`）・`manual_resolution`（`prescriptionVersions`・`diseaseVersions`） | Orders | Orders が範囲の外の間は確かめない（範囲の外の参照。14.2）。Orders を範囲に足したら、実在と、処方の患者・受付が送信の患者・受付と同じことを確かめる | Orders（#447 で足す口）。#447 の形は 15.5 の (C) |
| 受付の遷移 `cause = 'billing_submitted'` の `sourceId`（Reception が先に入れたもの） | 送信 | 書き出しの中の送信で、同じ受付のもの（`kind` は `visit_registration` か `medical_data`。`receipt_system` では最初の中途データの送信が受付を「会計待ち」にする。`MedicalDataOperations`）。範囲の外の参照から、確かめる参照に変える（14.6） | Reception（足す口）から読み、BillingLink が確かめる（`billing_link.status_source_mismatch`）。遷移の `changedBy` が送信の `requestedBy` と同じことも確かめる（`billing_link.status_changed_by_mismatch`。3.3節） |

**(B) 通常の書き込みでアプリが確かめていて、DB の制約にない判断**（3.3節の (B) と同じ考え方。下は設計の時点の一覧で、実装で BillingLink の書き込みの口（`BillingOperations`、`MedicalDataOperations`、`CorrectionOperations`、`MappingOperations`、`ReceiptVisitOperations`、`ReconciliationOperations`、`BillingLinkSettingStore`）を1つずつ見て、足りない行を足し、確かめない行には理由を書く）

| 通常の書き込みの判断 | 取り込みで |
| --- | --- |
| M2.5 の形の送信の行は作れない（`NOT VALID` の CHECK） | 何かを書く前に拒む（`billing_link.legacy_submission_present`。14.2） |
| 医師の対応の職員は、対応づけた時点で医師（`IsActivePhysicianAsync`） | 時点の職種で確かめる（`role.not_held_at_time`。医師だけの操作 `record.physician.write` を持つこと） |
| 行を書いた職員は、その時点でその操作の権限を持つ：医師・診療科の対応表（`physician_link`・`department_link`）は `billing.mapping.manage`、患者の対応（`patient_link`。`POST /patients/{id}/receipt-system-link`）・送信・照会・結び付け・印・「直した」・照合・一覧の閲覧は `billing.operate`（実装で操作ごとに確かめる）、設定の変更は `settings.update` | 行の日時の時点の職種で確かめる（`role.not_held_at_time`。「○」と「△」を許す。3.3節の (B) と同じ） |
| 医師・診療科の付け替えは、同じ職員（診療科）のいまの対応を置き換える（PR #456 のセキュリティの推奨） | DB の制約を足して止める（14.7）。加えて、職員（診療科）ごとに鎖の根（`replacesLinkId` が null）がちょうど1つで、すべての行が根からたどれること（`billing_link.link_chain_broken`。根が2つ以上・輪になっていると、いまの対応を1つに決められない） |
| 結び付けの診療科の符号は、`zero` では元の送信の診療科の符号を写し（`SubmissionLedger.InsertZeroVisitLinkAsync`）、`receipt_system` では受付の診療科のいまの対応の符号と同じときだけ作る（`ReceiptVisitOperations`） | 確かめる（`billing_link.visit_link_department_mismatch`）。`zero`：結び付けの `receiptDepartmentCode` が、`sourceAttemptId` の試行の送信の `departmentCode` と同じ。`receipt_system`：結び付けの `receiptDepartmentCode` が、受付の診療科の対応の鎖（`department_link`）のどれかの行の符号と同じ。結び付けた時点の対応の行までは決めない（対応の付け替えと結び付けが同時に走ると、行の日時の前後で時点を正しく決められない。3.3節の後の段落の時計の問題と同じ）。受付の診療科は作った後に変わらないので、他の診療科の符号の結び付けはこれで止まる |
| 試行の番号は送信ごとに1から欠けずに続く | 確かめる（`billing_link.attempt_sequence_broken`） |
| `zero` の結び付けは、受理か一致した照会の結果（`accepted`・`accepted_with_warning`・`found`）と同じトランザクションで、その送信の受付に作る | 結び付けの `sourceAttemptId` の試行が、同じ受付の来院の送信の試行で、結果が上の3つのどれかで、結果の `externalVisitRef` が結び付けの `externalVisitRef` と同じ（`billing_link.visit_link_source_mismatch`。DB の外部キーは試行の種類までしか縛らない）。逆に、来院の送信に上の3つの結果があり、送信の `owner` が `zero` なら、その受付に `zero` の結び付けがある（`billing_link.visit_link_missing`。「送信の台帳と受付の結び付けがそろって入る」こと。受入条件2） |
| 設定のキーは定義のあるものだけ、値は定義の型に読める（`value` が NULL の行は既定に戻した記録で、正しい）、`revision` はキーごとに1から欠けずに続き、`oldValue` は1つ前の `value` | 確かめる（`value.unknown_setting_key`・`value.invalid`・`billing_link.setting_revision_broken`）。読めない値を「読めないときの値」に任せず、取り込みで拒む（取り込み先の持ち主の値が元と変わらないことを、書く前に決めるため） |
| 照合の実行の `itemCount` は行の数、行の `seq` は1から続く | 確かめる（`billing_link.reconciliation_count_mismatch`） |
| 来院の送信の日・診療科の 409（同じ日・同じ診療科）、送る前の確かめ（6.1）、対応表の 409 | 確かめない。送った時点の相手とアプリの状態で決まる判断で、一意の索引が二重の行を止める |
| 試行の結果の時刻と試行の開始の前後 | 確かめない。開始は `clock_timestamp()`、結果は `now()` で、時計の差の扱いが 3.3節の後の段落と同じ問題になる |

日時の時計の注意（3.3節の後の段落）はそのまま当てる。会計連携の行の日時は、設定の変更（アプリの時計）を除いて DB の時計で書かれる。

実装（#433）で足した確かめ：逆向きの組（`owner = zero` の来院の送信がある受付には、遷移 `billing_submitted` がある。`billing_link.status_transition_missing`）。来院を送れるのは診察終了の受付だけで、送信と遷移は1つのトランザクションで書き、会計待ちから戻る遷移はないので、通常の書き込みでは必ずそろう。

書き出しで、元の DB だけで判定できる規則（`visit_link_missing` など）を同じ符号で確かめるか（#483 のレビュー）：確かめない（#433）。書き出しが拒むのは、取り込みで入れられず、元の DB でも直せない M2.5 の形の行だけにする。ほかの規則は、通常の書き込みで反する行ができず（同じトランザクションで書く）、もし反していれば取り込み（演習を含む）が同じ符号で拒むので、書き出しの段で重ねても知る時点が少し早まるだけで、確かめの写しが2か所になる。

### 14.6 形の版と目録

- 形の版を1つ上げる（5.4節。実装の時点の main の版に1を足した版。#447 が先に入れば、その次）。読める版の一覧に足す。`billing_link.*` の項目の種類は、この版から（`PortableItemType.SinceFormatVersion`）。古い版を名乗りながら `billing_link/` のファイルを持つ書き出しは、知らない項目の種類として拒む。
- 目録：`scope.included` に `billing_link` を足し、`scope.excluded` から `billing_link` を外す。`settings` の除外の理由を「Access の権限・認証の設定（会計連携の設定は `billing_link` に含む）」に直す。`producer.migrations` に `billing_link` を足す。
- `externalReferences`：`reception.encounter_status_change` の `sourceId`（`billing_submitted`）の行を外す（範囲の中の参照になり、14.5 で確かめる）。Orders が範囲の外の間は、`billing_link.submission_drug_item` の `prescriptionId`・`prescriptionVersionId`（目標 `orders.prescription`・`orders.prescription_version`）と、`billing_link.manual_resolution` の `prescriptionVersions`・`diseaseVersions`（目標 `orders.prescription_version`・Orders の病名の版）を足す。
- 古い版の書き出しを取り込むとき：会計連携の項目の種類は0件として読む（5.4節の決まり）。このとき、遷移 `billing_submitted` のある受付があれば、取り込みは拒まずに入れ、成功の出力に、知らせとして受付のIDと規則の符号 `billing_link.submitted_without_ledger` を出す（`ITenantPortableSection.Notices`。値・患者の情報は出さない。3.1節の予約の知らせと同じ形）。その受付は取り込み先で「未送信」に見えるため、運用者が送る前に照会・照合で確かめられるようにする（古い版の書き出しは開発と試験の DB にしかないので、拒むほどではない。持ち主が `zero` なら送る前の確かめ（billing-link-m3.md 6.1）も止める）。持ち主の設定は既定（`zero`）になる。14.2 で M2.5 の形の行を書き出しで拒むのに、ここで古い版を拒まないのは、取り込みでしか判断できないから：M2.5 の形の行は書き出しで拒んでも元の DB が残り、作り直す道がある。古い版の書き出しは、元の DB がもうなく唯一の写しかもしれず、拒むと復元の道がなくなる（HZ-307）。取り込み先では送信のある受付への 409 が効かない（台帳がない）ので、知らせと送る前の確かめで補う。

### 14.7 DB の制約を足す（PR #456 のセキュリティの推奨。チケット #433 のコメント）

`physician_link.replaces_link_id` が同じ職員の前の行を指すことを、いまは DB が縛っていない（外部キーは `(tenant_id, replaces_link_id)` だけ）。取り込みは書き出しの値をそのまま入れるので、BL-7 の移行で次を足す（診療科も同じ形）。

- `UNIQUE (tenant_id, id, staff_id)` を足し、外部キー `(tenant_id, replaces_link_id, staff_id) REFERENCES billing_link.physician_link (tenant_id, id, staff_id)` に置き換える（`replaces_link_id` が NULL の行は外部キーの対象外）。診療科は `department_id` で同じ。
- `CREATE UNIQUE INDEX … ON billing_link.physician_link (tenant_id, replaces_link_id) WHERE replaces_link_id IS NOT NULL`（1つの行が置き換えられるのは1回だけ。鎖が枝分かれしない）。診療科も同じ。
- 制約は `NOT VALID` にせず、既存の行も検証する（通常の書き込みは、いまの対応の行をロックして置き換えるので、満たしている見込み。満たさない開発用の DB は作り直す）。

鎖の根が職員ごとに1つであることは、DB の制約で表しにくい（部分の一意の索引 `(tenant_id, staff_id) WHERE replaces_link_id IS NULL` で表せるが、将来「対応を外す・つけ直す」を作るときに外すことになる）。今は 14.5 の取り込みの確かめに置き、部分の一意の索引を足すかは実装で決めてよい（足すなら、移行のコメントに上の理由を書く）。

### 14.8 失敗したときの扱い（10節に足す）

| 場面 | 扱い |
| --- | --- |
| 書き出しで M2.5 の形の行が見つかった | 何も書き出さずに失敗（10節の「書き出しの途中で止まった」と同じく、一時フォルダを消し、監査に `tenant_export` を残さない）。出力は規則の符号と件数だけ |
| 取り込みで 14.5 の確かめに反した | 何も書かずに、またはトランザクションを取り消して失敗（10節と同じ）。どのファイルの何行目の、どの項目が、どの規則に反したかまでを出し、値を出さない |
| 古い版の書き出しに `billing_submitted` の遷移がある | 拒まずに入れ、知らせを出す（14.6） |

### 14.9 どう確かめるか

**受入テスト（qa が先に書く。リスクA）**。名前は受入条件が分かるように付ける（例は案。HZ-306 の行に、作った試験の名前を書き入れる）。

1. 往復（受入条件4。lessons の「境界の値の後に往復の試験」）：`BillingLink_RoundTrip_AllItemTypesAndCodesSurviveExportAndImport`。元の DB で、会計連携の全部の項目の種類が1件以上あり、DB の CHECK の符号の一覧（送信の種類、試行の種類、結果、不明の原因、相違の項目、一部だけの部分、印の結果、「直した」の種類、照合の種類・理由・状態、持ち主）がすべて1回以上出るデータを、通常の API と模擬の相手の故障の値で作る（7.3節の決まり。最初に、符号がすべて出たことを確かめる）。医師・診療科の付け替え（鎖の長さ2以上）、持ち主の設定の変更（`zero` → `receipt_system` → 既定に戻す（値が NULL）など revision 3以上）、結果のない試行、時点ごとの量の明細（`per_timing`）、小数の量（`0.5000` などの境界の値）を含める。書き出して空の DB に取り込み、7.1節の (1) 行の比較（作り直した `*_current` と `previous_generation` も、`manual_resolution.seq` は順位で）、(2) 目録の網羅（`billing_link` の全部の表と列）、(3) 書き出し直しのバイト一致を確かめる。
2. 二重に送らない（受入条件2）：
   - `BillingLink_Import_AcceptedVisitCannotBeSentAgainInTarget`：元で来院を送って受理された受付について、取り込み先で来院の送信を呼ぶと、送信のある受付の扱い（visit-flow.md 6.5）で拒まれ、模擬の相手が呼ばれない。同じ患者・日・診療科の別の受付から送っても、来院の鍵の一意の索引で止まる。
   - `BillingLink_Import_LinkedEncounterCannotBeLinkedAgainInTarget`：結び付けた受付（`zero`・`receipt_system` の両方）を、取り込み先で別のレセコンの受付に結び付けようとすると 409。同じレセコンの受付を別の ZERO の受付に結び付けようとしても 409。
   - `BillingLink_Import_InFlightAttemptIsUnknownNotUnsent`：元で結果のない試行（送信中）を残したまま書き出し、取り込み先で、連携の状態が「不明」（`unknown`）で「未送信」でなく、照会を受け付けることを確かめる。試行の開始の時刻は期限より前にして作る（または試験の時計を期限の後まで進める）。書き出してすぐ取り込むと「送信中」のままになるため。あわせて、期限の前では「送信中」で「未送信」でないことも確かめる。
   - `BillingLink_Import_UnknownAndRejectedOutcomesKeepTheirState`：不明・拒否・相違の送信の状態が、取り込み先でも同じ（受付一覧の連携の状態と API の `state` を元と比べる）。
   - `BillingLink_Import_ReceiptSystemOwnerIsKept`：持ち主が `receipt_system` の医療機関を取り込み、取り込み先で来院の送信が `receipt_system` の 409 になる（既定の `zero` に戻らない）。
   - `BillingLink_Import_MedicalDataGenerationsAndDeletionsAreKept`：中途データの世代・削除・受付の取消の送信が移り、取り込み先で同じ世代をもう一度送れない（一意の索引と 12.4 の判定）。
3. M2.5 の形の行（受入条件3）：
   - `BillingLink_Export_RefusesATenantWithALegacySubmissionAndWritesNothing`：管理用の接続で CHECK を外して行を M2.5 の形に書き換え、`NOT VALID` で付け直した医療機関（`Issue427LinkApiTests.MakeSubmissionsLegacyShapedAsync` と同じ作り方。`record_change_count` が NULL の中途データの行の医療機関も）を書き出すと、何も書き出さずに失敗し、出力が規則の符号と件数だけ。
   - `BillingLink_Import_RejectsALegacySubmissionRowAndImportsNothing`：書き出しのファイルの来院の送信の行の `physicianLinkId` を null にした（件数とハッシュ値を書き直した）ものを、何も書かずに拒む。
4. 細工した書き出しを拒む（8節の5に足す。件数とハッシュ値を書き直して目録の確かめを通した上で試す）：(r) 送信の `patientId` を、同じ医療機関の別の患者にした（受付の患者と違う。患者の対応・結び付けもそろえて書き換えて、DB の外部キーを通す）、(s) `zero` の結び付けの `sourceAttemptId` を、別の受付の送信の試行にした、(s2) 結び付け（`zero`・`receipt_system` の両方）の `serviceDate`（と `externalVisitRef`）を、同じ患者の別の日のレセコンの受付に書き換えた（受付の診療日と違う。一意の索引も外部キーも通る形）、(s3) 結び付けの `receiptDepartmentCode` を、受付の診療科と違う診療科の対応の符号にした、(t) 受理の結果があるのに結び付けの行を消した、(u) 医師の対応の `replacesLinkId` を別の職員の対応の行にした（DB の外部キーで止まる）、(v) 医師の対応の鎖の根を同じ職員に2つ作った、(w) 遷移 `billing_submitted` の `sourceId` を、書き出しにない UUID・別の受付の送信にした、(x) 設定の変更に知らないキーの行を足した・値を読めない文字列にした、(y) 「直した」の記録の `seq` を範囲の外の値にした（連番が動かないこと。#384 と同じ）、(z) 送信の `requestedBy` を、その時点で `billing.operate` を持たない職員にした。どれも、何も書かずに拒み、取り込み先の各表の行が増えず、医療機関の行も作られない（#1634）。
5. 古い版（受入条件の補い）：`BillingLink_Import_OldFormatWithBillingSubmittedReportsTheEncounters`：会計連携の前の版の書き出し（`billing_submitted` の遷移を含む）を取り込むと成功し、出力に受付のIDと `billing_link.submitted_without_ledger` だけが出る。
6. 分離（8節の1〜4 に足す）：医療機関 B の会計連携の行（患者番号・レセコンの受付の識別子は A と同じ値にする）が A の書き出しに1つも出ないこと、C の入った DB に A を取り込んでも C の台帳が変わらず、C の同じ患者番号・同じレセコンの受付の識別子と衝突しないこと（一意の索引は医療機関ごと）。

**実装の後に動かして確かめること（実装者・qa）**

- 13.2節の手順に、会計連携の場面を足す：開発用の DB で、模擬の相手を使って来院の送信（受理・不明・相違）と中途データを送り、照合を1回実行してから書き出し、空の DB に取り込み、取り込み先の受付一覧の連携の状態・画面B の台帳・照合の結果が元と同じに見えること、受理済みの受付で「送る」が出ないことを画面で確かめる。
- 書き出した `billing_link/` のファイルを目で開き、量が文字列の4桁で、患者の氏名などが入っていない（会計連携の表は氏名を持たない）ことを見る。
- 壊して確かめる（8節の後半）：14.5 の結び付けと試行の受付の確かめを外す → 4(s) が落ちる。結び付けの診療日の確かめを外す → 4(s2) が落ちる。結び付けの診療科の符号の確かめを外す → 4(s3) が落ちる。送信の受付と患者の組み合わせの確かめを外し、実在だけを見る → 4(r) が落ちる。M2.5 の形の行の書き出しの確かめを外す → 3 の書き出しの試験が落ちる（取り込みの試験は DB の CHECK で落ちるのでどちらも落ちることを見る）。PR 本文に壊した箇所と落ちた試験を書く。
- HZ-306 の行の「確かめている試験」「まだ確かめていないこと」を、作った試験で直す（受入条件5。analyst に頼むか、実装の PR で直す）。

### 14.10 未決事項

1. **M2.5 の形の行を持つ DB を移す必要が出たとき**：14.2 の C を、関門の変更（DB の制約）として独立のレビューつきで設計する。本番の DB では起こらない見込み。
2. **取り込み先が別のレセコン（試験用の ORCA など）につながっているとき**：復元の演習で、取り込み先を元と別のレセコンにつなぐと、台帳は「受理」なのに相手に受付がない。照合（BL-6）で「食い違い」に出るが、演習の取り込み先では会計連携を止めておく（接続の設定は DB の外。`BillingLinkOptions`）。引っ越しの予行では、アプリを起動せず、外へ出られないネットワークに置く（`docs/operations/moving.md` 6節）。復元の演習の手順は M4-01 で書く。
3. **Orders の参照の確かめ**：#447 と BL-7 の後に入る方で、14.5 の Orders の行を確かめる形に変え、14.6 の `externalReferences` を外す。#447 の設計に、この節を指す1行を足す。→ 15.5 の (C) と 15.6 で決めた（処方は確かめる参照に変え、病名は範囲の外の参照のまま）。
4. **書き出しの後に元で送った分**（HZ-305 と同じ）：手順書（`docs/operations/moving.md` 7節）で、書き出しの前に元を無効にしてアプリを止める。持ち主が `zero` なら送る前の確かめが2つ目の守りになるが、`receipt_system` の中途データには同じ守りがない（中途データの鍵の一意の索引は取り込み先の台帳の中だけ）。照合で見つける。

## 15. 処方を範囲に足す（#447。`prescriptions.md` 12節の P-5）

#447 の着手前の設計。土台は ADR-0028（形と範囲。範囲はマイルストーンの区切りで版を上げて広げる）、ADR-0036（処方を Orders に置き、マスタを医療機関ごとの版で持つ）、ADR-0039（この節の判断。マスタを書き出さず、出典と版で参照する。新規）、`docs/specs/prescriptions.md`（5節のデータモデル、3.2 のマスタの版、6.4 の写す）。危険事象は HZ-301〜307（書き出し・取り込み）、この節で足した HZ-308（取り込みで処方が別の患者・受付・職員に結び付く）・HZ-309（取り込み先のマスタの中身の違い、確定した処方の値の書き換え）・HZ-310（同じ版のマスタがなく取り込めない）、HZ-113（別の患者の処方を写す）、HZ-116（マスタの版の中身が後から変わる）、HZ-115（下書きが残った診察終了の受付）。この節は、1〜14節の決まり（2.2 のIDを保つ、3.2 の書き方、3.3 の確かめ、5.4 の版の決まり、6.2 の1つのトランザクション、10節の失敗の扱い）をそのまま当て、処方とマスタの参照に固有のことだけを書く。

範囲は処方の6つの表（`orders.prescription`・`prescription_content`・`prescription_line`・`prescription_line_timing_dose`・`prescription_draft`・`prescription_version`）。同じ Orders にある病名（#466。`orders.disease`・`disease_content`・`disease_content_modifier`・`disease_version`）は #447 の受入条件の外で、別のチケットで同じ形（この節の 15.3 のマスタの参照）で足す（15.10 の1）。それまでは目録の `excluded` に挙げる（15.6）。

### 15.1 目的と利用場面

| 場面 | 守ること |
| --- | --- |
| 引っ越し・復元の演習で、処方を入れていた医療機関を取り込む | 処方・下書き・確定した版が欠けずに移り、確定した版の中身（薬・量・単位・基準・用法・日数）の読み方が変わらない（HZ-116） |
| 取り込み先で前回の処方を写す（REQ-403） | 写した元のつながり（`copied_from_version_id`）が保たれ、別の患者の版を指す処方が入らない（HZ-113） |
| 取り込み先の医療機関に、元と同じ出典・版のマスタがない（取り込み先の ZERO が別の版のマスタしか持たない） | 何も書かずに止める。行の版を別の版に付け替えて入れない（付け替えると、確定した処方が医師の確定していない中身で読まれる） |
| 下書きのまま書き出された処方 | 取り込み先でも同じ作成者の下書きとして続きを書ける。診察終了の受付に開いた下書きがある書き出しは入れない（HZ-115） |

### 15.2 比べた案と選んだもの

**マスタの扱い**（ADR-0039）

マスタは医療機関ごとの表で（ADR-0036 の決定2）、版の ID（`master_release.id`）は読み込みのたびに振る UUID（`OrdersModule.LoadMasterAsync`）。取り込み先の医療機関は取り込みで作るので（6.2節の4）、取り込みの前にマスタを入れておく先がない。

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | マスタの行は書き出さない。書き出すのは「どの版を持っていたか」の参照（種類・出典・版・公開日・中身の要約値・今の版かどうか）と、行ごとの版の出典・版の文字だけ。取り込みは、取り込み先の ZERO が持つマスタのファイル（15.3 の「マスタの目録」）から同じ種類・出典・版を探し、中身の要約値が同じことを確かめてから、作った医療機関へ所有者の接続で読み込む。なければ・違えば何も書かずに止める | 確定した処方の読み方は「同じ出典・版で同じ中身のマスタ」にしか結び付かない（要約値で確かめる。HZ-116）。書き出しのファイルがマスタの配り方の経路にならない（本物のマスタは利用の条件があり、患者のデータと一緒に持ち運ぶ形にしない）。マスタの中身を書き出しの側から入れないので、細工したファイルが同じ出典・版で違う中身のマスタを持ち込めない |
| B | 行が指す版のマスタの行（薬・単位・用法）も書き出し、取り込みで入れる | 受入条件に反する。要約値もマスタの中身も同じ信頼できないファイルにあるので、同じ出典・版で中身を変えたマスタを細工で持ち込める（3.2 の「同じ出典・版で中身が違えば止める」を、書き出しの経路だけ破れる）。本物のマスタの再配布になる |
| C | 版の ID をそのまま書き出し、運用者が取り込みの前に取り込み先の医療機関へマスタを読み込んでおく | 取り込み先に同じ医療機関があれば拒む（6.2節の3）ので、前もって入れる先がない。版の ID は読み込みのたびに違うので、前もって入れても ID が合わない |
| D | A と同じく取り込み先で読み込むが、版の ID を書き出しの値のまま使う（行は版の ID で書く） | 付け替えがなくなるが、形の上で行の版が ID でしか分からず、公開の形として読めない（ID を版に引く表が書き出しにない）。M4 でマスタを医療機関に属さない共通の表に見直したとき（`prescriptions.md` 3.2 の B）、医療機関ごとの版の ID は意味を失う。出典と版の文字は、環境によらず同じ版を指す |

版の ID は書き出しの形に入れないので、2.2節の「ID を保つ」の例外ではなく、4.1節の「作り直す」に当たる（取り込み先で読み込んだときに振る）。実装（#447）では、版の ID を医療機関・種類・出典・版から決まる UUID（`OrdersModule.MasterReleaseIdOf`。SHA-256 から作る RFC 9562 の版8）にした。書き出しには入れないまま、取り込み先で同じ版を読み込むと元と同じ ID になり、画面・API が返す `releaseId` と行が指す版の ID が元と変わらない（取り込みの前に開いていた画面の保存が `master-release-changed` にならない。受入試験 `Orders_RoundTrip_TheAuthorCanContinueADraftAndTheListsLookTheSameInTheTarget` は一覧の本文を元と比べる）。この決め方の前に読み込んだ版（開発の DB の既存の版）は乱数の ID のままで、取り込み先では別の ID になる（行は (種類, 出典, 版) で引き直すので、指す版は変わらない）。行の版は、取り込み先の医療機関の中で (種類, 出典, 版) から版の ID を引いて入れる。(種類, 出典, 版) は医療機関の中で一意（`UNIQUE (tenant_id, kind, source, version)`）なので、引き先は1つに決まる。

**写した元が別の患者の版を指す行の拒み方**

| 案 | 評価 |
| --- | --- |
| A（採用）取り込みのアプリの確かめ（`orders.copy_source_patient_mismatch`）と DB の複合の外部キー `fk_prescription_copied_from` の二重 | 3.3節の (A) の「患者の取り違えの経路を塞ぐ。必ず確かめる」に当たる。アプリの確かめは、どのファイルの何行目かを出して拒める（DB の拒否は制約の名前しか出ない）。外部キーは、アプリの確かめを外しても残る2つ目の守り（壊して確かめる。15.9） |
| B DB の外部キーだけに任せる（3.3節の Records の `patientId` と同じ扱い） | 守りとしては足りるが、受入条件が名指しする危険（HZ-113）なので、拒んだ理由を規則の符号で出し、試験で照らせるようにする |

**入れる順**：`prescription.copied_from_version_id` は別の処方の版を指し、版は処方を指す。外部キーは遅らせない（DEFERRABLE でない）ので、処方ごとに「処方 → 中身 → 行 → 時点ごとの量 → 確定した版 → 下書き」を入れ、処方の順は、写した元の処方が先に来るように並べる（写した元のつながりでの順序づけ。時刻の順に頼らない）。つながりに輪があれば拒む（`orders.copy_cycle`。通常の書き込みでは、写した元は写す前に確定しているので輪はできない）。行・時点ごとの量は、中身を下書き・版が指す前に入れる（指された中身に行を足すとトリガー `orders.prescription_content_sealed` が `ZR003` で拒む）。下書きの UPDATE は使わない（最後の状態の行をそのまま INSERT する）。

### 15.3 モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Modules.Orders` | 項目の種類 `orders.*`（15.4）の書き出しと取り込み（`ITenantPortableSection` の実装。`OrdersPortability` など）。マスタの目録（`OrderMasterCatalog`。取り込み先の ZERO が持つマスタのファイルの一覧で、今はアセンブリに埋め込んだ `Masters/*.json`。(種類, 出典, 版) と要約値を返し、要約値は `LoadMasterAsync` と同じ正規化で計算する）。所有者の接続で、書き出しが参照する版を目録から読み込み、今の版を書き出しのとおりに設定する運用者の口（`OrdersPortability.LoadImportedMastersAsync`。取り込みの作業の単位の中で書く。#1634。今の `LoadMasterAsync` の、今の版を読み込んだファイルに切り替える動きは使わない）。15.5 の確かめ。BillingLink の取り込みが使う、処方の版の事実をまとめて返す公開の口（例：`IPortablePrescriptionCheck`。版ごとに処方・患者・受付と、行の番号ごとの薬のコード） |
| `Zero.Modules.Reception` | `PortableEncounterFacts` に受付のいまの状態（`Status`）を足す（15.5 の「診察終了の受付に開いた下書き」の確かめ。取消かどうかは今の `Cancelled`） |
| `Zero.Modules.Patients` | 今の `IPortablePatientCheck`（患者の実在、患者と基本情報の版の組と時点）をそのまま使う |
| `Zero.Modules.Access` | 今の `IPortableStaffCheck`（職員の実在、時点の職種）をそのまま使う |
| `Zero.Modules.BillingLink` | 14.5 の Orders の行を、確かめる形に変える（15.5 の (C)。14.10 の3） |
| `Zero.Api`（運用者の手順） | 呼ぶ順に Orders を足す（`SectionOrder`：access → patients → reception → records → orders → billing_link → audit）。6.2節の4の後に、マスタの読み込み（15.7 の手順4b）を足す。目録の `scope`・`notExported`・`externalReferences` を直す（15.6） |

**マスタの目録**（ADR-0039 の決定2）：目録は、Orders のアセンブリに埋め込んだ `Masters/*.json` だけにする。設定・環境変数・コマンドの引数で目録を足す口、試験のときだけ目録を差し替える口は作らない（同じ出典・版で中身の違うマスタを持ち込む道になる。`internal` の差し替え口も、`InternalsVisibleTo` で製品のアセンブリ `Zero.Api` から見えるので作らない）。外から足す形は 15.10 の3 で別に決める。一度埋め込んだ版のファイルは、中身を変えず、消さない（古い書き出しの取り込みが止まる。HZ-310）。

**試験の場面のための架空の版**：今の埋め込みの医薬品・用法のマスタ（`2026.12.1` と `2026.12.2`）は、違いが薬の `claimCode` だけで、写すときの付け替え（`PrescriptionViews` の `SameDrug`・`SameUsage`）は `claimCode` を比べない。このままでは「古い版を指したまま写した行（`release-outdated`）」を作れない。#447 の実装の PR で、架空の版 `2026.12.3`（`zero-fictional-master-2026.12.3.json`）を埋め込みに足す。中身は `2026.12.2` を元に、(1) 薬を1つ名前を変え（付け替わらず `release-outdated` になる）、(2) 別の薬を1つ `available = false` にし（`master-entry-unavailable` と 15.5 の (B) の「指す版の中で使える」の細工に使う）、(3) 用法を1つ名前を変え、(4) 会計連携の試験の場面に要る薬を4つ足す（下）。ほかは変えない。

- (1)(2) の薬は `ZX0001`〜`ZX0901` から、(3) の用法は `ZU0102`・`ZU0104`・`ZU0201` から選ぶ。会計連携の試験が使う用法 `ZU0101`・`ZU0103`・`ZU0900` と、(4) の薬は変えない。
- (4) の薬は、今の `Issue430Base.SeedMastersAsync` が入れている4つと、符号・名前・読み・単位（符号・表示・基準・桁）・含量・経路・使えるか・請求用コードを1字も変えずに写す。`ZXT001`（架空薬A錠 250、請求用コード 990000011）、`ZXN001`（含量なし、990000029）、`ZXI001`（架空インスリン注。単位で小数0桁、990000037）、`ZXC001`（架空薬C錠。`claimCode` を書かない＝請求用コードなし）。請求用コードのない薬は `2026.12.1` にもあり、`LoadMasterAsync` は `claimCode` のない行を NULL で読み込む。
- (4) の `ZXT001` は `ZX0001` と同じ名前になる。名前の一意の制約はなく、`2026.12.3` は開発の種まきに使わないので、画面の候補に同じ名前が2つ並ぶことはない。
- 別の版のファイル（会計連携の試験だけのための版）にしない理由：会計連携の試験は、薬と用法を同じ版から今の版にして使う。`2026.12.3` に入れれば、埋め込みに足すファイルは1つで済み、15.9 の1の場面（`2026.12.2` → `2026.12.3`）とも重ならない。開発の種まき（`SeedDevelopmentMastersAsync`）が読み込む版は `2026.12.2` のまま変えない（画面の通しの試験・開発の DB に影響しない）。架空の値だけを使う（`prescriptions.md` 3.2、オーナー判断 #64）。

呼ぶ順は 14.3 のとおり Records → Orders → BillingLink（Orders は Records が定める口を実装し、BillingLink は Orders の公開の口を使う。`ModuleStructureTests.AllowedReferences` の向きのまま）。

### 15.4 表ごとの割り当てと項目の種類

医療機関ID（`tenant_id`）は各行に書かない（2.2節）。4.2節の表に足す。

| スキーマ.表 | 扱い | 理由・作り直しの規則 |
| --- | --- | --- |
| `orders.master_release` | 書き出さない。参照だけを `orders.master_reference` に書く | 版の ID と `loaded_at` は取り込み先で読み込んだときに決まる（作り直す）。中身はマスタの目録から読み込む（15.2） |
| `orders.master_current` | 書き出さない。`orders.master_reference.current` に書く | 取り込み先で、書き出しで今の版だった版を今の版にする（取り込み先の目録に新しい版があっても切り替えない。切り替えると、写した行の「今の版でない」の印と確定の可否（`prescriptions.md` 6.3 の5）が元と変わる） |
| `orders.drug`・`orders.drug_unit`・`orders.drug_total_unit`・`orders.usage` | 書き出さない | マスタの行（受入条件）。取り込み先でマスタの目録から読み込む（`drug_total_unit` は #911。投与総量の単位） |
| `orders.disease_master`・`orders.disease_modifier_master` | 書き出さない | 病名のマスタの行。版は `orders.master_reference`（`kind = 'disease'`）に書き、取り込み先で読み込む（病名のデータを範囲に足す前から、取り込み先で病名を入れられるように） |
| `orders.prescription` | 書き出す | |
| `orders.prescription_content` | 書き出す | 下書き・版から指されていない、途中の保存の中身も書き出す（保存の履歴） |
| `orders.prescription_line` | 書き出す。`content_complete` は書かない。版の ID（`drug_release_id`・`usage_release_id`）は出典と版の文字で書く | `content_complete` は中身の `complete` を写した列で、取り込みで中身から入れる（複合の外部キーで一致を DB が確かめる）。版の ID は取り込み先で (種類, 出典, 版) から引く |
| `orders.prescription_line_timing_dose` | 書き出す。`line_dose_mode`・`unit_decimals` は書かない | どちらも行の `dose_mode`・`dose_unit_decimals` を写した列で、取り込みで行から入れる（複合の外部キーで一致を DB が確かめる） |
| `orders.prescription_draft` | 書き出す | 確定した後・破棄した後の下書きの行も書き出す |
| `orders.prescription_version` | 書き出す。`content_complete` は書かない | CHECK で常に true |
| `orders.disease`・`disease_content`・`disease_content_modifier`・`disease_version` | 範囲の外（15.10 の1）→ #554 で書き出す（16.4） | 版7では目録の `excluded` に挙げる |
| `orders.__ef_migrations_history` | 書き出さない | 目録の `producer.migrations` に名前だけ書く |

項目の種類（5.3節の表に足す。ファイルは `orders/<名前>.ndjson`）：

| 項目の種類 | 項目（JSON の名前） | 並べ方 |
| --- | --- | --- |
| `orders.master_reference` | `kind`, `source`, `version`, `publishedOn`, `contentSha256`, `current` | `kind`, `source`, `version` |
| `orders.prescription` | `id`, `patientId`, `encounterId`, `author`, `copiedFromVersionId`, `createdAt`, `createRequestId` | `id` |
| `orders.prescription_content` | `id`, `prescriptionId`, `patientId`, `dispensing`, `complete`, `createdAt`, `createdBy` | `id` |
| `orders.prescription_line` | `contentId`, `lineNo`, `drugMasterSource`, `drugMasterVersion`, `drugCode`, `drugName`, `doseMode`, `doseAmount`, `doseUnit`, `doseSubstance`, `doseUnitDecimals`, `dosePer`, `usageMasterSource`, `usageMasterVersion`, `usageCode`, `durationKind`, `durationValue`, `note` | `contentId`, `lineNo` |
| `orders.prescription_line_timing_dose` | `contentId`, `lineNo`, `timing`, `amount` | `contentId`, `lineNo`, `timing` |
| `orders.prescription_draft` | `prescriptionId`, `versionNumber`, `patientId`, `author`, `contentId`, `revision`, `lastDraftedAt`, `finalizedVersionId`, `discardedAt`, `discardedBy` | `prescriptionId`, `versionNumber` |
| `orders.prescription_version` | `id`, `prescriptionId`, `patientId`, `versionNumber`, `supersedesVersionId`, `correctionReason`, `contentId`, `author`, `finalizedBy`, `finalizedAt`, `finalizedFromRevision`, `finalizeRequestId`, `patientDemographicsVersion`, `acknowledgedNoteLines` | `prescriptionId`, `versionNumber` |

書き方（3.2節・14.4 に足す）：

- 量（`doseAmount`・`amount`。`numeric(14,4)`）は、14.4 と同じく小数点以下4桁の10進の文字列（例：`"0.5000"`）。JSON の数で書かれた量は拒む（`value.invalid`）。取り込みは、量の専用の型（Orders の `Dose` の量と同じ範囲・桁）に読んでから入れる。単位の桁（`doseUnitDecimals`）を超える桁は DB の CHECK も拒む。
- 行の版：`drugMasterSource`・`drugMasterVersion` は非 null。`usageMasterSource`・`usageMasterVersion` は、用法がまだない行（`usageCode` が null）では null、ある行では非 null（`ck_prescription_line_usage_set` と同じ「全部 null か全部ある」）。
- `contentSha256` は小文字の16進64桁（`master_release.content_sha256` のまま）。`publishedOn` は `YYYY-MM-DD`。`current` は真偽値。
- `acknowledgedNoteLines` は整数の配列（保存の順のまま。空は `[]`）。
- 符号（`dispensing`・`doseMode`・`doseSubstance`・`dosePer`・`durationKind`・`timing`・`kind`）は DB の CHECK の値そのもの。

### 15.5 取り込みで確かめること

DB の制約が確かめることは DB に任せる（中身・下書き・版は処方の患者に、行は中身の `complete` に、単位は選んだ薬の使える単位と基準・桁に、時点ごとの量は `per_timing` の行と桁に、写した元は同じ患者の版に、複合の外部キーで縛ってある。`prescriptions.md` 5.3）。そのうえで、次を確かめる。反したら取り込み全体を取り消す（10節）。

**(M) マスタの参照**（何かを書く前。`ValidateAsync`）

| 確かめること | 規則の符号 |
| --- | --- |
| `orders.master_reference` の各行の (種類, 出典, 版) が、取り込み先のマスタの目録にある | `orders.master_release_unavailable` |
| 目録の同じ (種類, 出典, 版) の要約値と公開日が、`contentSha256`・`publishedOn` と同じ | `orders.master_content_mismatch` |
| 種類ごとに、その種類の行があれば `current = true` の行がちょうど1つ（通常の書き込みでは、版を読み込んだ種類には必ず今の版がある） | 2つ以上は `value.duplicate`、0は `orders.master_current_missing` |
| 行の (出典, 版) が、`orders.master_reference` の同じ種類（薬は `drug`、用法は `usage`）の行にある | `reference.missing` |

出力は、ほかの規則と同じく、ファイル・行の番号・項目・規則の符号だけにし、種類・出典・版の文字は出さない（8節の「値を出さない」。信頼できないファイルの文字列で、運用者の出力やログの行を偽れないように）。運用者は、行の番号で書き出しのファイルを開いて版を見る。

**(A) モジュールをまたぐ参照の実在と組み合わせ**（3.3節の (A) に足す）

| 項目の種類 | 参照 | 確かめること | 使う口（持ち主） | 規則の符号 |
| --- | --- | --- | --- | --- |
| `orders.prescription` | (`encounterId`, `patientId`) | 受付が実在し、**受付の患者が `patientId` と同じ**（通常の書き込みは、ロックした受付の患者と照らしてから書く。スキーマをまたぐ外部キーはない） | Reception（`IPortableEncounterCheck`） | 受付がない・別の医療機関の受付は `reference.missing`、患者が違えば `reference.patient_mismatch`（Records の取り込みと同じ符号） |
| `orders.prescription_version` | (`patientId`, `patientDemographicsVersion`) | その患者の基本情報の版が実在し（**別の患者の版でない**）、その版の `recordedAt` が `finalizedAt` 以前 | Patients（`CheckDemographicsAsync`。記録の版と同じ） | 版がない・別の患者の版は `reference.missing`、時刻の前後は `orders.demographics_after_finalized`（Records の `records.demographics_after_finalized` と同じ確かめ） |
| 各行の職員（`author`、`createdBy`、`finalizedBy`、`discardedBy`） | `StaffId` | 職員が実在する（書き出しにない UUID は拒む。8節の (l)） | Access | `reference.missing`（別の医療機関の職員も、見えないのでこれになる） |

(A)(H)(B)(C) の確かめは、どれも手順5のトランザクションの中で、アプリの接続（行単位のセキュリティの内側）で引く。Orders の新しい口（`IPortablePrescriptionCheck` と Orders の中の参照の確かめ）も、版や受付の ID だけで引かず、取り込む医療機関の中でだけ引く。所有者の接続はマスタの読み込み（15.7 の 4b）だけに使う。別の医療機関 C の行を指す細工は、行が見えないので `reference.missing` などで拒まれる（8節の (a)・(m) と同じ守り。15.9 の4 の (p1)〜(p3)、口を直接呼ぶ試験と「壊して確かめる」で確かめる）。

**(H) 写した元**（受入条件3。HZ-113）

| 確かめること | 規則の符号 |
| --- | --- |
| `copiedFromVersionId` が null でなければ、書き出しの中の確定した版である | `reference.missing` |
| その版の処方の `patientId` が、写した処方の `patientId` と同じ（DB の `fk_prescription_copied_from` と同じ守りを、行の番号つきで先に確かめる） | `orders.copy_source_patient_mismatch` |
| その版の `finalizedAt` が、写した処方の `createdAt` 以前（どちらも DB の時計） | `orders.copy_source_finalized_after_copy` |
| 写した元のつながりに輪がない（15.2 の入れる順） | `orders.copy_cycle` |

**(B) 通常の書き込みでアプリが確かめていて、DB の制約にない判断**（3.3節の (B) の一覧に足す。下は設計の時点の一覧で、実装で Orders の書き込みの口（`PrescriptionsEndpoints`・`PrescriptionStore`・`PrescriptionInput`）を1つずつ見て、足りない行を足し、確かめない行には理由を書く）

| 通常の書き込みの判断 | 取り込みで |
| --- | --- |
| 作成・保存・確定・破棄は、その時点で操作 `order.confirm`（医師だけ。設定で変えられない）を持つ職員 | 時点の職種で確かめる（`role.not_held_at_time`。処方は `createdAt`、中身は `createdAt`、版は `finalizedAt`、破棄は `discardedAt`） |
| 保存・確定・破棄は下書きの作成者だけで、下書きは処方の作成者が作る。確定者は作成者（DB の CHECK は版の `finalized_by = author` だけ） | 確かめる（`orders.writer_not_author`）：下書きの `author`、中身の `createdBy`、版の `author`、下書きの `discardedBy` が、処方の `author` と同じ |
| 確定した版は、下書きのその時の中身・`revision`・版の番号を写したもので、下書きはその版を指す | 確かめる（`orders.version_differs_from_draft`・`orders.version_without_draft`）：版を指す下書きがちょうど1つあり、下書きの `contentId`・`revision`・`versionNumber` が版の `contentId`・`finalizedFromRevision`・`versionNumber` と同じ |
| 取り消した受付には処方を作れず、処方のある受付（破棄した下書きだけの処方も数える。`IEncounterRecordPresence`）は取り消せない | 確かめる（`orders.prescription_on_cancelled_encounter`） |
| 記録の確定の後（受付が `examination_finished`・`awaiting_billing`）は処方を作れず、確定も破棄もしていない下書きがあれば記録を確定できない（`prescriptions.md` 3.3 の不変条件。順番の試験の I4） | 確かめる（`orders.open_draft_on_finished_encounter`）：いまの状態がこの2つの受付に、確定も破棄もしていない下書きがない（時点の状態ではなく、いまの状態の不変条件なので時計に頼らない）。実装で、この不変条件を破る正しい書き込みの経路が見つかったら、確かめを緩めずに architect に相談する |
| 中身の `complete` は、行が1つ以上あり、すべての行に量と用法・日数があり、`per_timing` の行は用法の時点がすべて揃っているときだけ true（アプリが決める）。#911 からは、注射・外用の行に投与総量があることも求める | 確かめる（`orders.content_complete_mismatch`。true と false のどちらの食い違いも拒む。ただし、投与総量だけが欠ける中身の `complete = true` は受ける：#911 より前に確定・保存した正しい行がこの形で残るため。形の版によらず、そのような中身は確定のときに当て直して止まる。#911 の PR #945） |
| 時点ごとの量の時点は、行の用法の `timings` の中だけ | 確かめる（`orders.timing_not_in_usage`。用法は取り込み先に読み込んだマスタの行） |
| 行の `drugName` は、選んだときの薬の名前の写し（マスタの版の行は変わらない） | 確かめる（`orders.drug_name_mismatch`。取り込み先に読み込んだ同じ版の薬の名前と同じ） |
| 確定の `acknowledgedNoteLines` は、その中身の行の番号で、重なりがない（`prescriptions.md` 13節の22） | 確かめる（`orders.acknowledged_line_unknown`・`value.duplicate`） |
| 確定できるのは、各行の薬・用法が確定の時点の今の版にあり使えるとき（`master-entry-unavailable`。`PrescriptionViews.DrugState`・`UsageState` は、行の版が今の版で、その行が `available` のときだけ通す） | 時刻によらない部分だけを確かめる（`orders.finalized_line_unavailable`）：確定した版の中身の各行の薬・用法が、**行の指す版の中で** `available = true`。版の行は書き換えられない（`ZR002`）ので、これは時刻によらない不変条件になる。時刻に頼る部分（確定の時点に、行の版が今の版だったか）は確かめない。今の版の切り替えの履歴を持たない（`master_current` はいまの値しかない）ので、確定の時点の今の版を決められない。行が指す版の行が取り込み先にあることは外部キーが確かめる |
| 補足の量の検出に当たった行は、すべて確かめてから確定する（4.5） | 確かめない。検出の規則はコードの版で変わりうるので、取り込みの時点の規則で判定すると正しい版を拒みうる。確かめた行の番号が中身の行であることは上で確かめる |
| 写す元は、写した時点の今の確定版だけ（`copy-source-not-current`） | 確かめない。今は版1しかなく取消もない（REQ-405 の前）ので、どの版も今の確定版。REQ-405 のチケットで、訂正・取消の行の日時から写した時点の今の版を決めて確かめるかを決める（15.10 の2） |
| 時刻の前後：中身の `createdAt` は処方の `createdAt` 以後。版の `finalizedAt` は、処方と版の中身の `createdAt` 以後。破棄の `discardedAt` は下書きの `lastDraftedAt` 以後。写した処方の時刻と写した元の版は (H) で見る | 確かめる（`orders.time_out_of_order`。どれも DB の時計の値で、通常の書き込みでは必ず成り立つ）。実装で書き込みの口を1つずつ見るときに、ほかの時刻の前後があれば足す。DB の時計が動いている間に大きく戻ると（時刻合わせの大きな補正）、正しい処方でも前後が逆になり、取り込みが止まりうる。それでも拒む側にする：(1) 今ある時刻に頼る規則（`role.not_held_at_time`、`records.demographics_after_finalized`、(H) の `orders.copy_source_finalized_after_copy`）も同じ場面で止まり、この行だけを知らせにしても復元の道は開かない。(2) 仮想マシンのスナップショットからの戻しは、DB の中身も同じ時点に戻るので、前後の逆の行を作らない。(3) 前後の逆を知らせだけにすると、確定の前の中身を確定した版に見せる細工を通す。時計が戻る場面は HZ-310 の「まだ確かめていないこと」に書く |
| 保存のたびに中身が1つ増え、`revision` が1つ増える | 確かめない。中身の件数と `revision` の関係を使う判断はなく、途中の中身は履歴として値で比べる（7.1節の (1)） |

**(C) BillingLink の Orders の参照**（14.5 の (A) の Orders の行を置き換える。14.10 の3）

| 項目の種類 | 参照 | 確かめること | 使う口 |
| --- | --- | --- | --- |
| `billing_link.submission_drug_item` | `prescriptionId`・`prescriptionVersionId`・`lineNo`・`drugCode` | 版が実在し、版の処方が `prescriptionId`。**処方の患者・受付が、送信の `patientId`・`encounterId` と同じ**。版の中身に `lineNo` の行があり、その薬のコードが `drugCode` と同じ | Orders（`IPortablePrescriptionCheck`）。規則の符号は、版が取り込む医療機関の中に見えない（書き出しにない版、別の医療機関の版）なら `reference.missing`、見えるが処方・患者・受付・行・薬のコードのどれかが違えば `billing_link.drug_item_prescription_mismatch` |
| `billing_link.manual_resolution` | `prescriptionVersions` | 各版が実在し、版の処方の患者・受付が、行の `patientId`・`encounterId` と同じ | 同上（見えない版は `reference.missing`、見えるが患者・受付が違えば `billing_link.drug_item_prescription_mismatch`） |
| `billing_link.submission_disease_item`、`manual_resolution.diseaseVersions` | 病名 | 病名が範囲の外の間は確かめない（範囲の外の参照のまま。15.6）。#554（版8）で確かめる形に変える（16.5 の (C)。`IPortableDiseaseCheck`） | — |

「見えない」と「見えるが違う」で符号を分けるのは、口が医療機関の分離を守っていることを、細工の試験の符号で確かめるため。符号が1つだと、口が別の医療機関の版を返してしまっても、患者・受付の照合で同じ符号になって拒まれ、分離が破れたことに試験が気づかない（15.9 の4(p3) と「壊して確かめる」）。`IPortablePrescriptionCheck` は、見えない版について何も返さない（「見えない」と「実在しない」を区別しない。別の医療機関の版があることを漏らさない）。BillingLink は、返らなかった版を `reference.missing` にする。

送った明細のほかの項目（量・用法・換算）は、送った時点の `DoseRules` の結果の写しなので、版の行との一致までは確かめない（行と薬のコードまで）。

形の版6以下の書き出し（Orders のファイルがない）を取り込むときは、(C) を確かめない（処方が0件として入り、明細の処方は範囲の外の参照のまま）。このとき、次の2つの知らせを出す（14.6 の古い版の知らせと同じ考え方。古い版の書き出しは唯一の写しかもしれず、拒むと復元の道がなくなる。HZ-307）。
- いつも：規則の符号 `orders.not_in_export`（「処方・病名は書き出しにない」）。会計連携の参照がなくても出す。#421 の後の版6の書き出しは、処方を持っていた医療機関でも処方を含まない。送信のない医療機関を版6から復元すると、処方の履歴が黙って欠け、取り込み先で前回の処方を見られず、写す元の候補も空になる（HZ-305 と同じ害。HZ-310）。書き出しに処方があったかは版6の目録から分からないので、医療機関に処方があったかによらず出す。
- 明細か「直した」の記録が処方を指していれば、さらに規則の符号 `billing_link.prescription_not_in_export` と件数。

### 15.6 形の版と目録

- 形の版を1つ上げて **7** にする（実装の時点の main の版が6のとき。先に別の変更が版を上げていれば、その次）。読める版の一覧に足す。`orders.*` の項目の種類は、この版から（`PortableItemType.SinceFormatVersion`）。古い版を名乗りながら `orders/` のファイルを持つ書き出しは、知らない項目の種類として拒む。古い版の書き出しは Orders を0件として読み、マスタも読み込まない（取り込み先の医療機関はマスタのない状態で始まる。処方を入れるには、開発の種まきか、M4 のマスタの読み込みのコマンドで読み込む）。
- 目録：`scope.included` に `orders` を足す。`scope.excluded` に `{ "area": "orders_disease", "reason": "病名（Orders の病名の表）。別のチケットで足す" }` を足す。`scope.notExported` に `order_masters`（マスタの行。版の参照だけを書く）を足す。`producer.migrations` に `orders` を足す。
- `externalReferences`：`billing_link.submission_drug_item` の `prescriptionId`・`prescriptionVersionId` と、`billing_link.manual_resolution` の `prescriptionVersions` の行を外す（範囲の中の参照になり、15.5 の (C) で確かめる）。病名の行（`submission_disease_item` の `diseaseId`・`diseaseVersionId`、`manual_resolution` の `diseaseVersions`）は残す。
- 5.4節の版の履歴に版7を足す。
- main に前からある問題（このチケットで直す）：今の目録の `scope.excluded`（`TenantPortabilityCommands`）は、処方・病名（Orders）を挙げていない。運用者が版6の目録を見ても、処方が範囲の外だと分からない（`externalReferences` に処方の行があるだけ）。版7で `included` に `orders` を入れれば今後は直るが、版6の書き出しには残る。その分は 15.5 の最後の `orders.not_in_export` の知らせで補う。

### 15.7 取り込みの流れ（6.2節に足す）


- 手順1〜3（何も書かない検証）の中で、Orders の `ValidateAsync` が 15.5 の (M) を確かめる。マスタの目録にない版・要約値の違う版があれば、医療機関を作る前に止まる（取り込み先に何も残らない）。
- 手順4の後に **4b** を足す：移行用の利用者（所有者）の接続で、`orders.master_reference` の全部の版をマスタの目録から作った医療機関へ読み込み（要約値をもう一度確かめる）、`current = true` の版を種類ごとの今の版にする。マスタの表はアプリの役割では書けない（`zero_app` は SELECT だけ。`prescriptions.md` 5.1）ので、5 で `zero_app` に切り替える前に、所有者のまま書く。トランザクションは 5 と同じ1つ（#1634）。
  - 所有者の役割で書くのは、医療機関の行・マスタの版・取り込みの記録だけ（ADR-0069）。患者のデータは 5 で `zero_app` として書く。
  - 読み込みの途中で失敗すると、取り込み全体が取り消され、それまでに読み込んだ版も残らない（下の失敗の扱い）。
  - 今の `LoadMasterAsync` の、今の版を読み込んだファイルに切り替える動きは使わない（読み込む順で今の版が決まってしまう）。今の版は、全部を読み込んだ後に `current = true` の版に合わせる。
- 手順5の Orders の取り込みは、(種類, 出典, 版) から取り込み先の版の ID を引き、15.2 の入れる順で入れ、15.5 の (A)(H)(B) を確かめる。
- 5 で失敗したときも、4b で読み込んだマスタの版は残らない（1つのトランザクション。#1634 より前は残り、版の行は所有者にも消せない（`ZR002`）ので、DB を作り直すしかなかった）。
- 失敗の文言：「取り消しました。取り込みの記録のほかは何も残っていません。原因を直せば、同じ DB でもう一度取り込めます。」（`tenant-import-retry.md` 8節）。

### 15.8 失敗したときの扱い（10節に足す）

| 場面 | 扱い |
| --- | --- |
| マスタの目録に、書き出しが参照する版がない・中身の要約値が違う | 何も書かずに失敗（医療機関も作らない）。出力はファイル・行の番号・項目・規則の符号（種類・出典・版の文字は出さない。15.5 の (M)）。運用者は、取り込み先の ZERO を元と同じマスタを持つ版にするか、M4 のマスタの読み込みの口で足してからやり直す（15.10 の3） |
| 4b のマスタの読み込みに失敗 | 取り込み全体を取り消し、何も残らない（10節の「トランザクションの中で失敗」と同じ扱い）。読み込みの例外（`master-version-content-changed` など）は、値を含まない文言（規則の符号 `orders.master_load_failed`）に置き換えて出す |
| 15.5 の (A)(H)(B)(C) に反した | トランザクションを取り消して失敗。どのファイルの何行目の、どの項目が、どの規則に反したかまでを出し、値を出さない |
| 古い版（版6以下）の書き出し | 拒まずに入れ、`orders.not_in_export` の知らせをいつも出す。会計連携の明細が処方を指せば、`billing_link.prescription_not_in_export` と件数も出す（15.5 の最後） |

### 15.9 どう確かめるか

**受入テスト（qa が先に書く。リスクA）**。名前は受入条件が分かるように付ける（例は案）。

**元のマスタの用意**：書き出す元の医療機関のマスタは、マスタの目録のファイル（15.3 の埋め込みの `2026.12.2`・`2026.12.3`、病名の `2026.12.1`）を `OrdersModule.LoadMasterAsync` で読み込んで用意する。今の Orders の試験の補助（`OrdersTestBase.SeedMastersAsync`、`Issue430Base.SeedMastersAsync`）は、目録にない出典（`ZERO試験マスタ`）と偽の要約値でマスタを直接入れるので、これで作った元を書き出すと、正しい実装でも (M) の `orders.master_release_unavailable` で止まる。この節の試験では使わない（目録にないことで止まる試験の元として使うのはよい）。今の版の切り替えは、所有者の接続で `orders.master_current` を書き換える（`REQ402_9_switching_the_current_master_release_is_allowed_for_the_owner` と同じ形）。

**今ある試験の元と期待（版7で）**：版7では、処方のある医療機関の書き出しに `orders.master_reference` が入る。今ある会計連携の書き出しの試験（`Issue433BillingLinkExportTests`・`Issue434ExportTests`）は、`Issue431Base.Ready431Async` → `Issue430Base.SeedMastersAsync` の目録にないマスタで処方を作るので、このままでは正しい実装でも (M) で止まる。次のとおり直す。試験だけ目録を差し替える口は作らない（15.3、ADR-0039 の決定2）。

(i) 補助だけを変え、期待は変えないもの

| 補助 | 変え方 |
| --- | --- |
| `Issue430Base.SeedMastersAsync` | 埋め込みの `2026.12.3` を `OrdersModule.LoadMasterAsync`（所有者の接続）で読み込み、(kind, 出典, 版) で版の ID を引いて、今と同じ `Masters(DrugRelease, UsageRelease)` を返す。薬・用法の符号と名前の定数（`DrugA`・`ClaimA`・`Tid` など）は変えない（15.3 の (4) で、同じ値を `2026.12.3` に写すため）。引数 `version` を渡す呼び出しはないので外す。書き出しをする試験だけでなく、#430〜#434・#467 のこの補助を使う全部の試験を同じ道にする（2つの道を残すと、後から書き出しを足した試験が、また目録にないマスタで落ちる）。書き出しをしない試験の期待は、この変更で変わらないはず。落ちたら、その試験が出典の文字（`ZERO試験マスタ`）か偽の要約値に頼っていたことになるので、期待を直さずに architect に相談する |
| `Issue345FormatVersionTests.MakeVersion5`（`MakeVersion4`〜`1` はこれを呼ぶ） | 先に版7のものを除く：`orders/` のファイル、目録の `files` の行、`scope.included` の `orders`、`scope.excluded` の `orders_disease`、`scope.notExported` の `order_masters`、`producer.migrations` の `orders`。`externalReferences` は版6の形（処方の行あり）に戻す。版6に直す `MakeVersion6` を新しく作り（15.9 の5で使う）、`MakeVersion5` はこれを呼ぶ。古い版を名乗りながら `orders/` を持つ書き出しは拒まれる（15.6）ので、除かずに古い版にすると、今ある古い版の試験が正しい実装でも落ちる |
| `TenantExportRoundTripTests` の `ExpectedKeys`・対象の表、`TenantExportTestBase` の `InScope` | 処方の6つの表と `orders/master_reference.ndjson` を足す（15.9 の1） |

- 書き出しを取り込まない試験（#430〜#432 の送信など）は、上の補助の変更のほかは変えない。
- Orders の試験の補助 `OrdersTestBase.SeedMastersAsync` と、病名の `Issue467Base` の目録にない病名マスタは変えない。どちらも書き出しをする試験から使われていない。書き出しをする試験から使うようになったら、同じように目録のファイルから読み込む形に変える。
- `Issue433BillingLinkExportTests` の細工の試験（`BillingLink_Import_RefusesTamperedLedgersAndWritesNothing`）は、どの細工も今の規則の符号のまま拒まれる。(r)（送信の患者を変える）は来院の送信の行で、薬の明細を持たないので、15.5 の (C) に当たらない。実装の確かめの順で別の符号が先に出るようになったら、細工の期待を変えずに確かめの順を直す。

(ii) 版7で正しく変わる期待（実装の PR で変える。期待の変更は関門 `gate-guard.sh` に当たるので、PR 本文にこの一覧を理由として書き、独立レビューを受ける）

| 試験 | 今の期待 | 版7の期待 | 理由 |
| --- | --- | --- | --- |
| `TenantExportRoundTripTests.Export_WritesTheManifestAndOneFilePerItemTypeInTheCurrentFormatVersion` | `formatVersion` が 6。`included` に `orders` がない。`excluded` が `auth_history`・`care`・`settings` | 7。`included` に `orders`。`excluded` に `orders_disease` を足す。ファイルの一覧に処方とマスタの参照のファイル | 15.6 |
| `TenantExportRoundTripTests.Export_ReferencesAreClosedWithinTheExport` | `externalReferences` に `billing_link.submission_drug_item` の `prescriptionVersionId` がある | ない（`prescriptionId`・`manual_resolution` の `prescriptionVersions` もない）。病名の行（`diseaseVersionId` など）はある | 15.6 の `externalReferences` |
| `Issue434ExportTests.BL8_21_1_automation_rows_actor_kinds_system_transitions_and_new_setting_keys_survive_export_and_import` | `formatVersion` が 6 | 7 | 15.6 |
| `Issue345FormatVersionTests.A_version_1_export_without_appointment_files_is_still_imported_with_no_appointments` | 書き出しの `formatVersion` が 6 | 7 | 15.6 |
| `Issue433BillingLinkExportTests.BillingLink_Import_AcceptedVisitCannotBeSentAgainInTargetAndUnsettledOnesAreNotUnsent` | 送信の状態を、送った後に変わった印を除いて元と比べる。受理した受付の印に `prescriptions` が出て、中途データの削除が 409 `no-prescriptions-to-resend` | 処方が取り込み先にあるので、印も含めて元と比べる（病名の明細を持つ受付は、病名の部分だけ除く。病名は範囲の外のまま。HZ-306）。受理した受付の印に `prescriptions` が出ない。中途データの削除はこの試験では送らない（同じ試験が、模擬の相手が呼ばれないことを確かめている） | 処方が範囲に入る（15.1）。印の比べ方は強くなる |
| （新しく足す）`BillingLink_Import_OldFormatWithoutPrescriptionsCannotDeleteAcceptedMedicalData` | — | 上の試験から外した期待を、版6の書き出し（`MakeVersion6`）の取り込みで確かめる：受理した受付の印に `prescriptions` が出て、中途データの削除が 409 `no-prescriptions-to-resend`、模擬の相手は呼ばれない | 処方が見えない取り込み先で、削除の後に送り直せない守り（#433）は、版6の書き出しの取り込みで今も要る。消さずに場面を移す |

- 実装の PR で、ほかに版7で落ちる今の試験が見つかったら、期待を変える前に、この表に足す理由があるか（範囲が広がったことで正しく変わるか）を確かめ、PR 本文に書く。理由がなければ実装を直す。

1. 往復（受入条件1）：`Orders_RoundTrip_AllPrescriptionItemTypesSurviveExportAndImport`。元の DB で、処方の6つの表がすべて1行以上あり、DB の CHECK の符号（院外・院内、`uniform`・`per_timing`、製剤量・成分量、1回量・1日量、日数・回数、4つの時点）がすべて1回以上出るデータを、通常の API で作る（7.3節の決まり。最初に符号がすべて出たことを確かめる）。量のない行（下書き）、用法のない行、破棄した下書き、確定も破棄もしていない下書き（診察中の受付）、写した処方（写した元のつながりの長さ2以上）、古い版のマスタを指したまま写した行、補足の量を確かめた行、小数の量（`0.5000`）を含める。古い版を指したまま写した行は、`2026.12.2` と `2026.12.3` を読み込み、今の版を `2026.12.2` にして、`2026.12.3` で名前を変えた薬の処方を確定し、今の版を `2026.12.3` に切り替えてから写して作る（行は `2026.12.2` を指したまま、印は `release-outdated`。作った後に、行の版と印がそうなったことを確かめる）。書き出して空の DB に取り込み、7.1節の (1) 行の比較、(2) 目録の網羅（処方の6つの表と列。書かない列は 15.4 のとおり）、(3) 書き出し直しのバイト一致を確かめる。行の比較では、版の ID を (種類, 出典, 版) に置き換えて比べ、マスタの版の行（`master_release` の `id`・`loaded_at` を除く列、`master_current`、`drug`・`drug_unit`・`usage` の中身）も元と同じことを確かめる。`TenantExportRoundTripTests` の対象の表に処方の6つの表を足す。
2. マスタ（受入条件2）：
   - `Orders_Export_WritesNoMasterRowsAndNamesEachLineMasterBySourceAndVersion`：書き出しに `drug`・`drug_unit`・`usage` の行がなく、行の版が出典と版の文字で、`orders.master_reference` に元の全部の版がある。
   - `Orders_Import_StopsBeforeWritingWhenTheTargetHasNoMasterOfTheSameSourceAndVersion`：`master_reference` と行の版を、目録にない版の文字に書き換えた（件数とハッシュ値を書き直した）書き出しを、何も書かずに拒み、医療機関も作られない。規則の符号が `orders.master_release_unavailable` で、出力に版の文字が出ない。
   - `Orders_Import_StopsBeforeWritingWhenTheMasterContentHashDiffers`：`contentSha256` を書き換えた書き出しを同じく拒む（`orders.master_content_mismatch`）。
   - `Orders_Import_KeepsTheCurrentMasterReleaseOfTheSource`：2つの場合を確かめる。(i) 1 の元（`2026.12.2`・`2026.12.3` を読み込み、今の版は `2026.12.3`）を取り込むと、今の版は `2026.12.3` で、写した行の印（`release-outdated`）と確定の 409 `master-entry-unavailable` が元と同じ。(ii) 同じ元で今の版を `2026.12.2` に戻してから書き出すと、取り込み先の今の版は `2026.12.2`（目録に新しい `2026.12.3` があっても、読み込んだ順でも切り替わらない）。
3. 写した元（受入条件3）：`Orders_Import_RejectsAPrescriptionCopiedFromAnotherPatientsVersion`：写した処方の `copiedFromVersionId` を、同じ医療機関の別の患者の確定した版にした書き出しを、何も書かずに拒み、規則の符号が `orders.copy_source_patient_mismatch`。あわせて、書き出しにない版を指す（`reference.missing`）、輪にした（`orders.copy_cycle`）書き出しも拒む。
4. 細工した書き出しを拒む（8節の5に足す。件数とハッシュ値を書き直して目録の確かめを通した上で試す）。**決まり**：15.5 の (M)(A)(H)(B)(C) の規則の符号のそれぞれに、それで拒まれる細工を1つ以上置き、拒んだ理由の規則の符号（とファイル・行の番号）まで照らす。拒まれたことだけを見ると、DB の外部キーや別の規則が先に止めても通ってしまい、目当ての規則の確かめが抜けても気づかない（`docs/process/lessons.md` の「試験」。#274 の `Import_RejectsEachTamperForTheIntendedRule` と同じ形）。どれも、何も書かずに拒み、取り込み先の各表の行が増えず、医療機関の行も作られない（#1634）。少なくとも次を置く（括弧は目当ての規則の符号）。
   - (o1) 処方と子の行の `patientId` をそろえて別の患者にした（受付の患者と違う。DB の外部キーは通る形。`reference.patient_mismatch`）
   - (o2) 版の `patientDemographicsVersion` を、その患者の版がない番号にした（記録の版と同じ (A) の基本情報の版の符号。`reference.missing`）
   - (o3) 行の `drugName` を書き換えた（`orders.drug_name_mismatch`）
   - (o4) `acknowledgedNoteLines` に中身にない行の番号を入れた（`orders.acknowledged_line_unknown`）と、同じ番号を2つ入れた（`value.duplicate`）
   - (o5) 行のない中身の `complete` を true にした（`orders.content_complete_mismatch`。true の向き）
   - (o6) 診察終了の受付の処方の下書きの `finalizedVersionId` を null にした（開いた下書き。`orders.open_draft_on_finished_encounter`）
   - (o7) 取消の受付を指す処方（`orders.prescription_on_cancelled_encounter`）
   - (o8) 版の `finalizedBy`・`author` と処方の `author` を、その時点で医師でない職員にした（`role.not_held_at_time`）
   - (o9) 版の `contentId` を下書きの中身と違う同じ処方の中身にした（`orders.version_differs_from_draft`）
   - (o10) 量を JSON の数で書いた（`value.invalid`）
   - (o11) 会計連携の明細の `prescriptionVersionId` を、同じ医療機関の別の患者の処方の版にした（`billing_link.drug_item_prescription_mismatch`）
   - (o12) 版の `author`・`finalizedBy` を、同じ医療機関の別の医師 Y（その時点で医師）にした。処方の作成者 X の処方を Y が確定した形（`orders.writer_not_author`。時点の職種の確かめは通る）。下書きの `discardedBy` を別の医師にした破棄も1つ
   - (o13) 版を指す下書きを消した（`orders.version_without_draft`）
   - (o14) 写した元の版の `finalizedAt` を、写した処方の `createdAt` より後にした（`orders.copy_source_finalized_after_copy`）
   - (o15) `per_timing` の行に、用法の時点にない時点の量を足した（`orders.timing_not_in_usage`）
   - (o16) 確定した版の行の薬を、`2026.12.3` で `available = false` の薬にした（行の版も `2026.12.3`、`drugName` もその版の名前にして、ほかの規則を通す形。`orders.finalized_line_unavailable`）
   - (o17) 行がそろった中身の `complete` を false にした（`orders.content_complete_mismatch`。false の向き）
   - (o18) マスタの参照：種類ごとの `current = true` を2つにした（`value.duplicate`）、全部 false にした（`orders.master_current_missing`）、行の版が `master_reference` にない（`reference.missing`）、`publishedOn` を書き換えた（`orders.master_content_mismatch`）
   - (o19) 処方の `author` を、書き出しにない UUID の職員にした（`reference.missing`。8節の (l)）
   - (o20) 版の `finalizedAt` を処方の `createdAt` より前にした、破棄の `discardedAt` を `lastDraftedAt` より前にした（`orders.time_out_of_order`）
   - (o21) 版の `patientDemographicsVersion` を、その患者の基本情報の版のうち `finalizedAt` より後に記録した版にした（`orders.demographics_after_finalized`）
   - 医療機関の分離（8節の5の (a)・(m) と同じく、別の医療機関 C の入った DB に、A の書き出しを細工して取り込む。C の処方・受付・患者・職員の ID は、C を作った後に読んで細工に使う）：
     - (p1) 処方（と子の行）の (`encounterId`, `patientId`) を、C の受付・患者にした（`reference.missing`）
     - (p2) 版の `author`・`finalizedBy` と処方の `author` を、C の医師にした（`reference.missing`）
     - (p3) 会計連携の明細の `prescriptionId`・`prescriptionVersionId` と、「直した」の記録の `prescriptionVersions` を、C の処方の版にした（スキーマをまたぐ外部キーはないので、Orders の公開の口 `IPortablePrescriptionCheck` の確かめだけが止める。C の版は見えないので `reference.missing`。口が C の版を返してしまうと、患者・受付の照合で `billing_link.drug_item_prescription_mismatch` に変わって落ちる。明細と「直した」の記録は別々の細工にし、それぞれ符号と行の番号を照らす）

     どれも拒み、規則の符号を照らし、C の行（処方・会計連携の台帳・マスタ）が変わらないことも確かめる。
   - 口を直接呼ぶ（取り込みを通さずに、口そのものが分離を守ることを確かめる。後から別の呼び手がこの口を使っても関門で止まるように。ADR-0002 の、守りは行単位のセキュリティにあるという考え方）：`PortablePrescriptionCheck_ReturnsNothingForAnotherTenantsVersion`。医療機関 A と C に確定した処方を作り、A の医療機関の接続（アプリの接続で、A に限ったもの）で、A の版の ID と C の版の ID を一緒に渡して `IPortablePrescriptionCheck` を呼ぶ。A の版の事実だけが返り、C の版については何も返らない（処方・患者・受付・行の薬のコードのどれも返らない）ことを確かめる。A の版が返ることも見て、空を返すだけの実装では通らないようにする。
5. 古い版：`Orders_Import_OldFormatReportsPrescriptionsNotInExport`：(i) 版6の書き出し（会計連携の明細なし）を取り込むと成功し、出力に `orders.not_in_export` が出る。(ii) 会計連携の明細を含む版6の書き出しでは、さらに `billing_link.prescription_not_in_export` と件数だけが出る。
6. 分離（8節の1〜4に足す）：医療機関 B の処方とマスタの版の参照が A の書き出しに1つも出ないこと。C の入った DB に A を取り込んでも、C のマスタの版・今の版・処方が変わらないこと（同じ出典・版のマスタが C にもあっても、A の医療機関へ別の行として読み込まれる）。
7. 埋め込みのマスタを変えない・消さない（15.3、ADR-0039 の決定2。HZ-310）：`OrderMasterCatalog_EmbeddedReleasesAreNeverChangedOrRemoved`。試験の中に、埋め込みの全部のファイルの (種類, 出典, 版, 要約値) の一覧を固定値で持ち、目録（`OrderMasterCatalog`）が返す一覧と比べる。既にある版の要約値が変わった・版がなくなったら落ちる。新しいファイルを足したときは、この一覧に行を足す（足すだけで、既にある行は変えない。既にある行を変えるのは関門に当たる期待の変更になる）。要約値は 15.10 の4のとおりファイルから計算するので、正規化を変えたときもこの試験が落ちて気づける。

**実装の後に動かして確かめること（実装者・qa）**

- 13.2節の手順に処方の場面を足す：開発用の DB で、画面から処方を作り、写し、確定し、下書きを1つ残してから書き出し、空の DB に取り込む。取り込み先で、受付の処方の一覧・確定した版の中身（量・基準・単位・用法・日数・出典と版）・写す元の候補が元と同じに見えること、残した下書きの続きを保存して確定できることを画面で確かめる。
- 書き出した `orders/` のファイルを目で開き、量が4桁の文字列で、行の版が出典と版の文字で、マスタの行がないことを見る。
- 壊して確かめる（8節の後半）：
  - (H) のアプリの確かめを外す → 3 の試験は DB の外部キーで落ち続けるが、規則の符号の照らしで落ちる（2つ目の守りが効いていることも見る）。
  - 処方の受付と患者の組の確かめを外し、実在だけを見る → 4(o1) が落ちる。
  - `IPortablePrescriptionCheck` を行単位のセキュリティの外で引く（所有者の接続にする、または医療機関を限らずに版の ID だけで引く）→ 4(p3) が `reference.missing` でなく `billing_link.drug_item_prescription_mismatch` になって落ち、4 の `PortablePrescriptionCheck_ReturnsNothingForAnotherTenantsVersion` が C の版を返して落ちる。両方が落ちることを見る。主な防御（医療機関の分離）を新しい口で作るので、必ず行う。
  - `orders.writer_not_author` の確かめを外す → 4(o12) が落ちる。
  - マスタの要約値の確かめを外す → 2 の要約値の試験が落ちる。
  - 今の版を書き出しのとおりにせず、目録の新しい版か最後に読み込んだ版にする → 2 の今の版の試験の (ii) が落ちる。
  - PR 本文に壊した箇所と落ちた試験を書く。
- 危険事象の一覧の HZ-308〜310（この設計メモの PR で足した）の「確かめている試験」に、作った試験の名前を書き入れ、「まだ確かめていないこと」から試験のできたものを消す（実装の PR で）。

### 15.10 未決事項

1. **病名を範囲に足す**：#466 の病名（`orders.disease` など）は、この節と同じ形（マスタは `orders.master_reference` の `kind = 'disease'` で参照し、病名の版の患者・受付を確かめる）で、別のチケットで足す（形の版をもう1つ上げる）。`diseases.md` の書き出しの行（「処方メモ 12節の P-5 と同じ形」）に沿う。足したら、15.6 の `excluded` の `orders_disease` と、病名の `externalReferences` を外す。→ #554 で決めた（16節）。
2. **写した時点の今の確定版の確かめ**：REQ-405（訂正・取消）を作るチケットで、15.5 の (B) の「確かめない」の行を見直す。
3. **マスタの目録を外から足す**：本物のマスタの読み込みのコマンド（OQ-09、M4 の前）を作るとき、取り込みのマスタの目録に、運用者が渡すマスタのファイルの置き場所（例：`--import-tenant <フォルダ> --masters <フォルダ>`）を足すかを、そのチケットで決める。そのときも、要約値の確かめ（15.5 の (M)）と、外から来るファイルの検証（`prescriptions.md` 13節の24）を通す。 → #1668 で決めた（`order-master-loading.md` 7節、ADR-0071。実装はこれから）。
4. **要約値の計算の決まりと、ファイルから行への写し方**：要約値は `LoadMasterAsync` の正規化（JSON の直列化）で、マスタの**ファイル**から計算する。要約値が結び付けるのはファイルで、読み込んだ DB の行ではない。
   - 正規化を変えると、同じファイルの要約値が変わり、古い書き出しの取り込みが `orders.master_content_mismatch` で止まる（止める側に倒れる）。
   - ファイルから行への写し方を変えると（たとえば `claimCode` のように、読み込みのコードが新しい項目を読むようになる）、同じファイル（同じ要約値）からでも、元の DB と取り込み先で行の中身が違いうる。取り込みは要約値だけを照らすので、これは止まらない（HZ-309）。今の架空のマスタでは起きていない（`2026.12.1` には `claimCode` がなく、読み込みのコードもその後に変わっていない）。15.9 の1 の往復の試験は、同じコードの版の中でしか比べないので、これを見つけない。
   - どちらかを変えるときは、その変更のチケットで、古い正規化・写し方も残すか、要約値に写し方の版を含めるか、形の版を上げるかを決める。

## 16. 病名を範囲に足す（#554。M3-24、15.10 の1）

#554 の設計（受入試験 PR #571 が見つけた抜けを埋める）。土台は ADR-0028（形と範囲）、ADR-0039（マスタを書き出さず、出典と版で参照する。決定に病名のマスタを含む）、`docs/specs/diseases.md`（4.3 の公開の読み、5節のデータモデル、6節の手順）、`docs/specs/billing-medical-data.md`（`submission_disease_item`）。危険事象は HZ-308〜310（病名にも当てる。この節で病名の行を足した）、HZ-306（会計連携の台帳と送った病名の食い違い）。この節は 15節の決まり（マスタの目録と参照、4b の読み込み、拒む理由の出し方、確かめを行単位のセキュリティの内側で引く）をそのまま当て、病名に固有のことだけを書く。

範囲は病名の4つの表（`orders.disease`・`disease_content`・`disease_content_modifier`・`disease_version`）。病名のマスタの版は、版7から `orders.master_reference`（`kind = 'disease'`）に書いてあり、取り込みの 4b で読み込んでいる（15.4）。この節で足すのは病名のデータと、その確かめと、会計連携の病名の参照の確かめ。

### 16.1 目的と利用場面

| 場面 | 守ること |
| --- | --- |
| 引っ越し・復元の演習で、病名を付けていた医療機関を取り込む | 病名・中身・修飾語・版の連なり（付けた・転帰・変えた・直した）が欠けずに移り、取り込み先の一覧（今の版・転帰済み・訂正の履歴）が元と同じに見える。確定した版の傷病名コード・修飾語コードの読み方が変わらない（HZ-309） |
| 取り込み先で、取り込んだ病名を続けて変える | 今の版を指して新しい版を足せる。古い版を指す変更は 409（版の連なりが枝分かれしない） |
| 細工・不具合で、病名や版が別の患者・別の受付・別の職員・別の医療機関を指す書き出し | 何も書かずに止め、ファイル・行の番号・項目・規則の符号を出す（HZ-308） |
| 会計連携の送った病名の明細・「直した」の記録が、病名の版を指している | 指す版が取り込む医療機関の中にあり、送信・記録の患者・受付と同じで、送った値が版の値の写しであることを確かめる。範囲の外の参照（`externalReferences`）から外す |
| 病名が範囲の外だった書き出し（形の版7以下） | 拒まずに病名0件で入れ、「病名は書き出しにない」を知らせる |

### 16.2 比べた案と選んだもの

**会計連携の病名の参照を確かめる口**

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | Orders に、版の ID の集まりから版の事実（病名・患者・確定した受付・送る値）を返す口 `IPortableDiseaseCheck` を足す（処方の `IPortablePrescriptionCheck` と同じ形） | 明細・「直した」の記録が指すのは「その版」なので、版の ID で引くのが素直。見えない版は返さない（別の医療機関の版があることを漏らさない）。処方と同じ形なので、BillingLink の確かめ・試験・「壊して確かめる」を同じ形で書ける |
| B | 今の公開の読み `IEncounterDiseasesForBilling.ListAsync(受付)` を、送信の受付ごとに呼んで照らす | この口が返すのは「その受付で確定した版のうち病名ごとに番号のいちばん大きい版」（diseases.md 4.3 の2）で、「その版」を引く口ではない。送った後に同じ受付で病名を直した場合（送信の明細は古い版を指す）や、「直した」の記録の版を、正しい台帳でも見つけられず誤って拒む。送信のために作った口を取り込みの確かめに流用すると、送信の都合で口を変えたときに取り込みの確かめが黙って変わる |
| C | 病名の参照を範囲の外の参照（`externalReferences`）に残し、確かめない | 受入条件（HZ-308 の病名版）に反する。病名が書き出しに入るのに確かめないと、別の患者・別の医療機関の版を指す明細が入り、取り込み先の「送った後に変わった」（BL-5）の判断を誤らせる（HZ-306） |

`ListAsync` は取り込みの確かめに使わない。取り込み先でこの口が元と同じ版を返すこと（送信の続きが元と同じに動くこと）は、16.9 の6の分離の試験で確かめる。

**版の連なりの拒み方**：処方の写した元（15.2）と同じく、アプリの確かめ（`orders.disease_chain_broken`。どのファイルの何行目かを出せる）と DB の複合の外部キー `fk_disease_version_supersedes`・一意 `ak_disease_version_supersedes`（同じ病名の1つ前の番号の版だけを指し、枝分かれしない）の二重にする。受入条件が名指しする「病名の版が別の患者に結び付く」の経路なので、規則の符号で照らせるようにする。

**置き場所**：病名は Orders の書き出し・取り込みの部分（`OrdersPortableSection`）に項目の種類を足す（別の部分にしない）。マスタの参照の確かめ（15.5 の (M)）を処方と病名で1か所にでき、部分の呼ぶ順（access → patients → reception → records → orders → billing_link → audit）も変えずに済む。

### 16.3 モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Modules.Orders` | 病名の4つの項目の種類（16.4）の書き出しと取り込み。16.5 の (M)(A)(V)(B) の確かめ。BillingLink の取り込みが使う公開の口 `IPortableDiseaseCheck`（下） |
| `Zero.Modules.BillingLink` | 16.5 の (C)：送った病名の明細と「直した」の記録の `diseaseVersions` を、`IPortableDiseaseCheck` で確かめる。古い版の知らせ（16.6） |
| `Zero.Modules.Reception`・`Patients`・`Access` | 今の口（`IPortableEncounterCheck`、`IPortablePatientCheck`、`IPortableStaffCheck`）をそのまま使う。変えない |
| `Zero.Kernel`（`PortableFiles`） | 今の形の版と読める版の一覧に版8を足す |
| `Zero.Api`（運用者の手順） | 目録の `scope.excluded`・`externalReferences` を直す（16.6） |

公開の口（Orders。ほかの型は `internal`）：

```
public sealed record PortableDiseaseVersionFacts(
    DiseaseVersionId Version,
    DiseaseId Disease,
    PatientId Patient,
    EncounterId Encounter,                                  // その版を確定した受付（disease_version.encounter_id）
    DiseaseClaimCode ClaimCode,                             // 版の中身が指すマスタの行の傷病名コード。未コード化は DiseaseClaimCode.Uncoded
    string? UncodedName,                                    // 未コード化のときだけ。コード化は null
    IReadOnlyList<DiseaseModifierClaimCode> ModifierClaimCodes,  // 並びの番号の順
    DateOnly StartedOn, bool Suspected, bool Primary, DiseaseOutcomeOn Outcome);
    // ToString は版の ID だけを出す（病名はログに出さない。diseases.md 8節）

public interface IPortableDiseaseCheck
{
    // いまの医療機関の病名の版の事実。見えない版（存在しない・別の医療機関の版）は結果に含めない
    Task<IReadOnlyDictionary<DiseaseVersionId, PortableDiseaseVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken);
}
```

- 作業の単位のトランザクションの中で、アプリの接続（行単位のセキュリティの内側）で、取り込む医療機関の中だけを引く（版の ID だけで引かない。`IPortablePrescriptionCheck` と同じ二重の守り）。Orders の取り込みの後に呼ぶ。
- 値は送る明細を作る道（`MedicalDataOperations` が `IEncounterDiseasesForBilling` の結果から `MedicalDataDiseaseItem` を作る道）と同じ決め方にする：傷病名コード・修飾語コードは版の中身が指すマスタの行の値（今の版で引き直さない）、未コード化の名前は中身の `disease_name`。実装では、決め方を Orders の中の1か所（`ListAsync` と共用の読み）に置き、2つの道で決め方がずれないようにする。

### 16.4 表ごとの割り当てと項目の種類

4.2節・15.4 の表の病名の行を、次のとおりにする。

| スキーマ.表 | 扱い | 理由・作り直しの規則 |
| --- | --- | --- |
| `orders.disease` | 書き出す | |
| `orders.disease_content` | 書き出す。`disease_release_kind` は書かない。版の ID（`disease_release_id`）は出典と版の文字で書く | `disease_release_kind` は CHECK で常に `disease`。取り込みで `disease` を入れる。版の ID は取り込み先で (種類 `disease`, 出典, 版) から引く（15.2）。未コード化の中身は出典・版・符号の3つとも null |
| `orders.disease_content_modifier` | 書き出す。`modifier_release_kind` は書かない。版の ID は出典と版の文字で書く | 同上 |
| `orders.disease_version` | 書き出す。`supersedes_version_number` は書かない | 置き換える版の番号の写し。取り込みで、置き換える版の行の `versionNumber` から入れる（複合の外部キー `fk_disease_version_supersedes` で一致を DB が確かめる）。書くと、同じ事実が2か所に書かれ、食い違いの扱いが要るだけになる |
| `orders.disease_master`・`orders.disease_modifier_master` | 書き出さない（15.4 のまま） | マスタの行。版は `orders.master_reference` の `kind = 'disease'` の行 |

項目の種類（5.3節の表に足す。ファイルは `orders/<名前>.ndjson`）：

| 項目の種類 | 項目（JSON の名前） | 並べ方 |
| --- | --- | --- |
| `orders.disease` | `id`, `patientId`, `createdEncounterId`, `createdBy`, `createdAt`, `createRequestId` | `id` |
| `orders.disease_content` | `id`, `diseaseId`, `patientId`, `diseaseMasterSource`, `diseaseMasterVersion`, `diseaseCode`, `diseaseName`, `startedOn`, `suspected`, `isPrimary`, `outcome`, `outcomeOn`, `modifierCount`, `createdAt`, `createdBy` | `id` |
| `orders.disease_content_modifier` | `contentId`, `seq`, `modifierMasterSource`, `modifierMasterVersion`, `modifierCode` | `contentId`, `seq` |
| `orders.disease_version` | `id`, `diseaseId`, `patientId`, `versionNumber`, `supersedesVersionId`, `changeKind`, `correctionReason`, `contentId`, `encounterId`, `finalizedBy`, `finalizedAt`, `finalizeRequestId`, `patientDemographicsVersion` | `diseaseId`, `versionNumber` |

書き方（3.2節・15.4 に足す）：

- 項目名は列名の lowerCamelCase（`is_primary` は `isPrimary`。会計連携の `submission_disease_item` と同じ）。
- 中身の病名の版：`diseaseMasterSource`・`diseaseMasterVersion`・`diseaseCode` は「全部 null（未コード化）か全部ある（コード化）」。片方だけの null は `value.invalid`（DB の `ck_disease_content_coded` と同じ）。修飾語の3つは非 null。
- 日付（`startedOn`・`outcomeOn`）は `YYYY-MM-DD`。符号（`outcome`・`changeKind`）は DB の CHECK の値そのもの。`modifierCount`・`seq`・`versionNumber`・`patientDemographicsVersion` は JSON の整数。
- 未コード化の `diseaseName` と `correctionReason` は、API の入力と同じ文字の検査（使えない文字。`patient-background.md` の一覧）を通し、通らなければ `value.invalid`（取り込み先の画面に、細工した制御文字・向きを変える文字を出さない）。
  - 実装（#554）で決めた細部：長さも API と同じに確かめる（#575 のセキュリティのレビューの推奨1）。未コード化の `diseaseName` は前後の空白のない1〜200文字で使えない文字なし（`DiseaseInput`。API は前後の空白を除いて保存する）。`correctionReason` は訂正の版だけにあり、前後の空白のない1〜500文字（`DiseasesEndpoints`）。どれも反すれば `value.invalid`（DB の CHECK より先に、ファイル・行・項目を出して止める）。
  - `correctionReason` の使えない文字は、取り込みでは確かめない。今の API（`DiseasesEndpoints` の変える操作）が訂正の理由の使えない文字を確かめずに保存するため、取り込みだけで確かめると、API で書けた正しい版を拒み引っ越し・復元が止まる（HZ-310）。API の側で確かめるようにするかは別のチケットで決める（#554 の実装の PR の報告）。
- 取り込みで入れる順：病名 → 中身 → 修飾語 → 版（病名ごとに版の番号の順）。修飾語は、中身を版が指す前に入れる（封のトリガー `orders.disease_content_sealed` が `ZR003` で拒むため）。

### 16.5 取り込みで確かめること

DB の制約が確かめることは DB に任せる（中身・版は病名の患者に、版の中身は同じ病名・同じ患者の中身に、置き換える版は同じ病名の1つ前の番号の版に、枝分かれしない、中身・修飾語の病名・修飾語はマスタの行に、複合の外部キーと一意で縛ってある。diseases.md 5.3）。そのうえで、次を確かめる。反したら取り込み全体を取り消す（10節）。DB が守るものでも、受入条件が名指しする取り違えの経路（版の連なり・中身）は、アプリでも先に確かめて規則の符号を出す（DB の例外は制約の名前しか出ない）。

**(M) マスタの参照**（何かを書く前。`ValidateAsync`。15.5 の (M) に足す）

| 確かめること | 規則の符号 |
| --- | --- |
| 中身の (`diseaseMasterSource`, `diseaseMasterVersion`) と、修飾語の (`modifierMasterSource`, `modifierMasterVersion`) が、`orders.master_reference` の `kind = 'disease'` の行にある | `reference.missing` |

参照の行そのものの確かめ（目録にある、要約値と公開日が同じ、今の版がちょうど1つ）は 15.5 の (M) のまま種類 `disease` にも当てる（版7から）。

**(A) モジュールをまたぐ参照の実在と組み合わせ**

| 項目の種類 | 参照 | 確かめること | 使う口 | 規則の符号 |
| --- | --- | --- | --- | --- |
| `orders.disease` | (`createdEncounterId`, `patientId`) | 受付が実在し、受付の患者が `patientId` と同じ | Reception（`IPortableEncounterCheck`） | 受付がない・別の医療機関の受付は `reference.missing`、患者が違えば `reference.patient_mismatch` |
| `orders.disease_version` | (`encounterId`, `patientId`) | 同上（版を確定した受付） | 同上 | 同上 |
| `orders.disease_version` | (`patientId`, `patientDemographicsVersion`) | その患者の基本情報の版が実在し、その版の `recordedAt` が `finalizedAt` 以前 | Patients（`CheckDemographicsAsync`） | 版がない・別の患者の版は `reference.missing`、時刻の前後は `orders.demographics_after_finalized` |
| 各行の職員（`createdBy`、`finalizedBy`） | `StaffId` | 職員が実在する | Access | `reference.missing`（別の医療機関の職員も、見えないのでこれになる） |
| `orders.disease_content` の `diseaseCode`、`orders.disease_content_modifier` の `modifierCode` | 取り込み先に 4b で読み込んだマスタの行 | 指す版の中に、その符号の行がある | Orders の中 | `reference.missing` |

**(V) 版の連なりと中身**（受入条件「病名の版が別の患者・別の病名に結び付かない」。HZ-308）

| 確かめること | 規則の符号（項目） |
| --- | --- |
| `supersedesVersionId` が null でなければ、書き出しの中の版である | `reference.missing`（`supersedesVersionId`。取り込み先に別の医療機関の版があっても、書き出しの中にない版はこれ） |
| その版が同じ病名の版である（別の病名・別の患者の病名の版を置き換えない） | `orders.disease_chain_broken`（`supersedesVersionId`） |
| 同じ版を置き換える版が2つ以上ない（枝分かれしない）。2つ目以降の行で拒む | `orders.disease_chain_broken`（`supersedesVersionId`） |
| 版の番号が、置き換える版の番号 + 1。置き換える版がない版の番号は 1 | `orders.disease_chain_broken`（`versionNumber`） |
| どの病名にも版がちょうど1つの版1から続く連なりがある（版のない病名はない。通常の書き込みは、病名と版1を同じトランザクションで足す） | `orders.disease_chain_broken`（病名の行の `id`） |
| 版の `contentId` が、書き出しの中の、同じ病名の中身である | 中身がなければ `reference.missing`、別の病名の中身なら `orders.disease_content_mismatch`（`contentId`） |
| どの中身も、ちょうど1つの版から指される（通常の書き込みは、中身と版を同じトランザクションで足す。下書きはない） | `orders.disease_content_mismatch`（中身の行の `id`。2つ以上の版から指される場合は、2つ目の版の `contentId`） |

**(B) 通常の書き込みでアプリが確かめていて、DB の制約にない判断**（3.3節の (B) の一覧に足す。実装で `DiseasesEndpoints`・`DiseaseStore`・`DiseaseInput` を1つずつ見て、足りない行を足し、確かめない行には理由を書く）

| 通常の書き込みの判断 | 取り込みで |
| --- | --- |
| 付ける・変えるのは、その時点で操作 `order.confirm`（医師だけ）を持つ職員 | 時点の職種で確かめる（`role.not_held_at_time`。病名は `createdAt` の `createdBy`、中身は `createdAt` の `createdBy`、版は `finalizedAt` の `finalizedBy`） |
| 取り消した受付で病名を付けられず・変えられず、病名の版のある受付は取り消せない（diseases.md 4.4・6.5） | 確かめる（`orders.disease_on_cancelled_encounter`）：病名の `createdEncounterId` と版の `encounterId` の受付が取消でない（いまの `Cancelled`。取消は終わりの状態なので時計に頼らない）。ただし、その病名に取消の行がある場合は確かめない（#470。取消した病名の版しかない受付は取り消せる。diseases.md 15.9） |
| 版1は、病名を付けた操作で同じ受付・同じ職員・同じ要求IDで書く（6.2 の7） | 確かめる（`orders.disease_first_version_mismatch`）：版1の `encounterId` ＝ 病名の `createdEncounterId`、`finalizedBy` ＝ `createdBy`、`finalizeRequestId` ＝ `createRequestId` |
| 中身と版は同じ操作で同じ職員が書く | 確かめる（`orders.disease_writer_mismatch`。中身の `createdBy`）：中身の `createdBy` ＝ それを指す版の `finalizedBy` |
| 変わり方ごとに変えてよい項目（`outcome` は転帰と転帰日だけ、`updated` は疑い・主病だけ、`corrected` は何でも）、中身が前の版と同じ版は作らない（4.1） | 確かめる（`orders.disease_change_kind_mismatch`。版の `changeKind`）：版2以降の中身を、置き換える版の中身と比べる。病名・修飾語は、アプリの版を作る手順と同じく (出典, 版, 符号) の組で比べる（未コード化の病名は名前。修飾語は `seq` の順の並びで比べる）。アプリは、変わりなし（`disease-no-change`）を `DiseaseStore.cs` の `SameAs` で、`outcome`・`updated` で変えてよい項目を `SameNameModifiersStart` で確かめ、どちらも病名を `SameName`（マスタの版の ID と符号）、修飾語を `SameModifiers`（版の ID と符号の並び）で比べる。同じ病名・同じ修飾語を今のマスタの版で選び直す訂正（`corrected`。一覧の `release-outdated` を見て選び直す。diseases.md 6.4）は、`DiseasesEndpoints.cs` の `ResolveMastersAsync` で「変えた」扱いになり、今の版で使えることを確かめて書かれる。中身の違いがマスタの版だけの正しい版なので、取り込みで符号だけを比べると「前の版と同じ中身」として拒み、引っ越し・復元が止まる（HZ-310）。取り込み先では、書き出しの (出典, 版) で引いたマスタの版の ID と符号の組がアプリの比べ方と1対1に対応するので、文字の (出典, 版, 符号) で比べればよい。`outcome`・`updated` はアプリが版まで同じことを求めているので、版まで比べても正しい版は拒まない |
| コード化の病名の名前は、選んだときのマスタの名前の写し | 確かめる（`orders.disease_name_mismatch`。`diseaseName`）：取り込み先に読み込んだ同じ版の病名の行の名前と同じ |
| 修飾語の並びの番号は1から欠けずに続き、行の数は `modifierCount` と同じ（DB の CHECK は他の行を数えられない。5.3） | 確かめる（`orders.disease_modifier_count_mismatch`。中身の `modifierCount`） |
| 選んだ病名・修飾語は、選んだ時点の今の版で `available = true`。変えていない項目は前の版の行のまま受ける（6.2 の5・6.3 の6） | 時刻によらない部分だけを確かめる（`orders.disease_entry_unavailable`。`diseaseCode`・`modifierCode`）：中身・修飾語が指す版の行が `available = true`。前の版から持ち越した行も、最初に選んだときに使えた行で、版の行は書き換えられない（`ZR002`）ので、これは時刻によらない不変条件になる。選んだ時点に今の版だったかは確かめない（15.5 の (B) の処方と同じ理由） |
| 時刻の前後：中身・版は病名の後に作る。版は連なりの順に作る | 確かめる（`orders.time_out_of_order`。版の `finalizedAt`）：版の `finalizedAt` ≧ 病名の `createdAt`、版の `finalizedAt` ≧ その中身の `createdAt`、版の `finalizedAt` ≧ 置き換える版の `finalizedAt`。どれも DB の時計で、通常の書き込みでは必ず成り立つ（等しいことは求めない。15.5 の (B) の時刻の行と同じ扱い）。中身の `createdAt` ≧ 病名の `createdAt` も、実装の PR で足す（15.5 の (B) の処方の「中身の `createdAt` は処方の `createdAt` 以後」と同じ。中身の `createdAt` だけを前にずらすと、`role.not_held_at_time` を職種を持つ前の時刻で判定させうるため。通常の書き込みでは同じトランザクションの `now()` で成り立つ。細工を1つ置く） |
| 版を作れるのは、受付が `accepted`・`in_examination` のときだけ（4.4） | 確かめない。時点の状態で、遷移の `changedAt` と版の `finalizedAt` は別のトランザクションの開始の時刻なので、受付のロックで正しく並んだ書き込みでも前後が逆に記録されうる（正しい版を拒む）。患者の取り違えの経路ではない |
| 開始日・転帰日は受付の診療日以前（6.2 の5） | 確かめない。前の版から持ち越した日付を後の受付で確かめ直すかが変わり方で違い、取り込みで一律に確かめると正しい版を拒みうる。値は行の比較で保たれる（7.1節の (1)） |
| 同じ患者に同じ病名を重ねて付けるときは、確かめてから付ける（`disease-duplicate`） | 確かめない。知らせで、止める規則ではない（4.1） |

**確かめる順**（同じ行が2つの規則に当たるとき、どちらの符号を出すかを決める。細工の試験が目当ての符号で照らせるように）：

1. (M)（`ValidateAsync`。何かを書く前）
2. (A)：ファイルの順（病名 → 中身 → 修飾語 → 版）に、各ファイルの行の順で
3. (B) の時点の職種（`role.not_held_at_time`）：同じ順で
4. (V) と (B) のほかの行：病名 → 中身 → 修飾語 → 版の順に、版の行では「連なり（実在 → 同じ病名 → 枝分かれ → 番号）→ 中身 → 取消の受付 → 版1 → 書き手 → 変わり方 → 時刻」の順。中身の行では「名前 → 修飾語の数 → 使える」、修飾語の行では「使える」。最後に「版のない病名」「版から指されない中身」

この順は、職員の実在（2）が時点の職種（3）より先、受付と患者の組（2）が版1の受付（4）より先、取消の受付が版1の受付より先、になるように決めた（取消の受付を版1に書いた細工は、両方に当たる）。

**(C) BillingLink の病名の参照**（15.5 の (C) の病名の行を置き換える）

| 項目の種類 | 参照 | 確かめること | 規則の符号 |
| --- | --- | --- | --- |
| `billing_link.submission_disease_item` | `diseaseId`・`diseaseVersionId` と送った値 | 版が見え、版の病名が `diseaseId`。**版の患者・受付が、送信の `patientId`・`encounterId` と同じ**。送った値（`diseaseClaimCode`、`diseaseName`（未コード化のときだけ）、`modifierCodes`（順も）、`startedOn`、`suspected`、`isPrimary`、`outcome`、`outcomeOn`）が版の事実と同じ。同じ送信の中で同じ版が2行にない | 見えない版は `reference.missing`（`diseaseVersionId`）、見えるが違えば `billing_link.disease_item_mismatch`（`diseaseVersionId`）、同じ版の2行目は `value.duplicate` |
| `billing_link.manual_resolution` | `diseaseVersions` | 各版が見え、版の患者・受付が、行の `patientId`・`encounterId` と同じ（記録は、その受付の `ListAsync` の版を写す。`CorrectionOperations`） | 見えない版は `reference.missing`、見えるが違えば `billing_link.disease_item_mismatch`（どちらも `diseaseVersions`） |

- 「見えない」と「見えるが違う」で符号を分ける理由は 15.5 の (C) と同じ（口が別の医療機関の版を返してしまうと、細工の試験の符号が変わって気づける）。
- 処方と違い、送った病名の明細は版の値の写しで、換算がない（16.3）。送った値まで照らせるので、照らす。実装で、送る値を作る道に写しでない項目が見つかったら、その項目を照らしから外し、理由をこの節に書く（緩める変更なので architect に相談する）。

### 16.6 形の版と目録

- 形の版を1つ上げて **8** にする（実装の時点の main の版が7のとき。先に別の変更が版を上げていれば、その次）。実装（#554）の時点では #542 が版8を使っていたので **9** にした。この節の「版7」「版7以下」は、実装では「版7・8」「版8以下」と読む（病名がないのは版8以下。知らせ `orders.disease_not_in_export` は版7・8で出す）。読める版の一覧に足す。病名の4つの項目の種類は、この版から（`PortableItemType.SinceFormatVersion`）。古い版を名乗りながら病名のファイルを持つ書き出しは、知らない項目の種類として拒む（何も書かない）。
- 目録：`scope.excluded` から `orders_disease` を外す。`scope.included`・`notExported` は変えない（`orders`・`order_masters` は版7から）。
- `externalReferences`：病名の3行（`billing_link.submission_disease_item` の `diseaseId`・`diseaseVersionId`、`billing_link.manual_resolution` の `diseaseVersions`）を外す（範囲の中の参照になり、16.5 の (C) で確かめる）。ほかに行がなければ空の配列にする（項目は省かない。3.2節）。
- 5.4節の版の履歴に版8を足す。
- 古い版の書き出しの取り込み：
  - 版7以下は病名を0件として読み、(C) の病名の行を確かめない（明細の病名は範囲の外の参照のまま入る）。
  - 版7：知らせ `orders.disease_not_in_export`（「病名は書き出しにない」）を、医療機関に病名があったかによらずいつも出す（版7の目録からは分からない。15.5 の最後の `orders.not_in_export` と同じ考え方。病名の履歴が黙って欠けると、取り込み先で病名の一覧が空に見え、会計連携の送り直しで病名が抜ける。HZ-305・HZ-306）。版6以下は今の `orders.not_in_export`（「処方・病名は書き出しにない」）がこれを含むので、足さない。
  - 版7以下で、明細か「直した」の記録が病名の版を指していれば、さらに `billing_link.disease_not_in_export` と件数だけを出す（値は出さない）。

### 16.7 取り込みの流れ（15.7 に足す）

- 手順1〜3：Orders の `ValidateAsync` が (M) の病名の行を確かめる（医療機関を作る前に止まる）。
- 手順4b：変えない（版7から、`kind = 'disease'` の版も読み込み、今の版を書き出しのとおりにしている）。
- 手順5：Orders の取り込みが、処方の後に病名を 16.4 の順で入れ、16.5 の (A)(V)(B) を 16.5 の確かめる順で確かめる。そのあと BillingLink の取り込みが (C) を確かめる。

### 16.8 失敗したときの扱い（10節・15.8 に足す）

| 場面 | 扱い |
| --- | --- |
| 16.5 の (M) に反した | 何も書かずに失敗（医療機関も作らない）。出力はファイル・行の番号・項目・規則の符号（出典・版の文字は出さない） |
| 16.5 の (A)(V)(B)(C) に反した | トランザクションを取り消して失敗。どのファイルの何行目の、どの項目が、どの規則に反したかまでを出し、値（病名・患者・ID）を出さない。DB の外部キー・一意で止まる前に、アプリの確かめで止める（出力に DB の例外が出ない） |
| 古い版（版7以下）の書き出し | 拒まずに入れ、16.6 の知らせを出す |

### 16.9 どう確かめるか

**受入テスト（qa が先に書く。リスクA）**。PR #571 の `Issue554DiseaseExportTests` を土台にする。この節で決めたことに合わせて、次を直す・足す（試験の Q1〜Q6 の推測は、Q4 を除いてこの節のとおり。Q4 は下の1）。

1. 規則の符号を照らす（`family` をやめる）。`Disease_Import_RejectsEachTamperForTheIntendedRule` の細工と符号（項目）：

   | 細工 | 規則の符号（項目） |
   | --- | --- |
   | d9 別の病名の版を置き換える、d10 別の患者の病名の版を置き換える | `orders.disease_chain_broken`（`supersedesVersionId`） |
   | d11 同じ版を2つの版が置き換える | `orders.disease_chain_broken`（`supersedesVersionId`。2つ目の版の行） |
   | d12 版1の受付が付けた受付と違う | `orders.disease_first_version_mismatch`（`encounterId`） |
   | d13 別の病名の中身を指す | `orders.disease_content_mismatch`（`contentId`） |
   | d14 コード化の病名の名前を書き換える | `orders.disease_name_mismatch`（`diseaseName`） |
   | d15 修飾語の行を1つ消す | `orders.disease_modifier_count_mismatch`（`modifierCount`） |
   | d16 マスタにない修飾語の符号 | `reference.missing`（`modifierCode`） |
   | d17 版の受付を取消の受付にする（版1。版1の受付の規則にも当たるが、取消が先） | `orders.disease_on_cancelled_encounter`（`encounterId`） |
   | d18 版の番号を飛ばす | `orders.disease_chain_broken`（`versionNumber`） |
   | d19 版1の確定の時刻を病名を付けた時刻より前にする | `orders.time_out_of_order`（`finalizedAt`）。符号は今の試験のままだが、細工の幅を変える：V4a の `finalizedAt` を D4 の `createdAt` の **1マイクロ秒前**（`AddTicks(-10)`。DB の時刻の精度）にする。今の5分前（`AddMinutes(-5)`）では、場面が患者の登録から数秒で病名を付けるため、V4a が指す基本情報の版の `recordedAt` が `finalizedAt` より後になり、16.5 の確かめる順で先の (A) の `orders.demographics_after_finalized`（`patientDemographicsVersion`）で拒まれる。3 の時点の職種（`role.not_held_at_time`）も、医師の役割を付けた時刻によっては先に当たる。処方の o20（`Issue447PrescriptionExportTests`）と同じ形。確かめる順を変えて時刻を先にする案は、15.5 の処方と順がずれるので採らない |

   ほかの細工の符号は今の試験のまま（d1〜d8・p1〜p3）。乱数の試験の拒む符号は `reference.patient_mismatch` に絞る（病名の受付の患者と違う患者にそろえた細工は、16.5 の確かめる順で (A) の受付と患者の組が先に当たる）。
2. 細工を足す（16.5 の規則の符号のそれぞれに、それで拒まれる細工を1つ以上置く。15.9 の4の決まり）：
   - (d20) 版2以降の `changeKind` を `updated` のまま、中身の病名を別の病名にした（`diseaseName` も同じ版のその病名の名前にして、名前の規則を通す形。中身の行は版の行より先に確かめるので、`diseaseCode` だけを変えると先に `orders.disease_name_mismatch` に当たる。`orders.disease_change_kind_mismatch`）
   - (d21) 中身の `createdBy` を、同じ医療機関の別の医師にした（`orders.disease_writer_mismatch`）
   - (d22) 確定した版の中身の病名を、同じ版 `2026.12.1` の `available = false` の病名 `ZD0901` にした（`diseaseName` もその行の名前にして、名前の規則を通す形。`orders.disease_entry_unavailable`）。修飾語を `available = false` の `ZM0101` にした細工も1つ
   - (d23) 版から指されない中身を足した（`orders.disease_content_mismatch`）
   - (d24) 版のない病名を足した（`orders.disease_chain_broken`）
   - (d25) 未コード化の `diseaseName` に制御文字を入れた（`value.invalid`）、コード化の中身の `diseaseMasterVersion` だけを null にした（`value.invalid`）
   - (d26) 時刻の行に足す確かめ（16.5 の (B)）：中身の `createdAt` を病名の `createdAt` の1マイクロ秒前にした（`orders.time_out_of_order`（中身の `createdAt`））
   - 往復（細工ではなく、正しい版が通ること）：`Disease_Import_AcceptsCorrectionThatOnlyReselectsTheSameEntryFromTheCurrentRelease`。16.5 の (B) の `orders.disease_change_kind_mismatch` で、中身の違いがマスタの版だけの訂正を拒まないことを見る。今の埋め込みの病名のマスタは `2026.12.1` の1つだけで、この場面を作れない。そこで、#554 の実装の PR で、架空の病名のマスタ `2026.12.2`（`zero-fictional-disease-master-2026.12.2.json`）を埋め込みに足す。中身は `2026.12.1` を版と公開日だけ変えて写す（病名・修飾語の符号と名前は同じ。15.3 の `2026.12.3` と同じ考え方）。開発の種まき（`SeedDevelopmentMastersAsync`）が読み込む版は `2026.12.1` のまま変えない。目録の試験（`OrderMasterCatalog_EmbeddedReleasesAreNeverChangedOrRemoved`）に版を足すのは、関門を弱める変更ではない（既にある版の確かめは変えない）。場面：`2026.12.1` を読み込み、病名と修飾語を1つずつ付けて確定する → `2026.12.2` を読み込んで今の版にする → 同じ病名・同じ修飾語を `2026.12.2` で選び直す訂正（`corrected`、理由つき。ほかの項目は変えない）を API で確定する → 書き出して空の医療機関に取り込む。取り込めて、版2の中身の (出典, 版, 符号) が元と同じ（`2026.12.2`）であることを見る。あわせて、同じ形で `changeKind` を `updated` にし、中身の版だけを `2026.12.2` にした細工が `orders.disease_change_kind_mismatch` で拒まれることを見る（アプリも `updated` では版まで同じことを求める）。壊して確かめる：比べ方を符号だけにすると、往復の試験が落ちる
3. 会計連携の病名の参照（新しい試験のファイル。例 `Issue554BillingLinkDiseaseExportTests`。`Issue447BillingLinkPrescriptionExportTests` と同じ道で、元の台帳を通常の API と模擬の相手で作る）：
   - 元の病名は、未コード化の病名（`Issue433BillingLinkExportTests.AddUncodedDiseaseAsync` と同じ形。マスタが要らない）か、埋め込みの目録の病名のマスタ `2026.12.1` を `OrdersModule.LoadMasterAsync` で読み込んで作る。`Issue467Base.SeedDiseaseMasterAsync`（目録にない出典 `ZERO試験マスタ`）で作った元を書き出すと、正しい実装でも (M) の `orders.master_release_unavailable` で止まるので、この試験では使わない。`Issue467Base` は変えない（#467 の試験は試験のマスタの値を直に書いた期待を多く持ち、書き出しをしないため。15.9 の (i) の処方と違い、2つの道が残るが、書き出しをする試験が誤って使えば (M) で止まり、すぐ気づける）。
   - 往復：送った病名の明細と「直した」の記録（`diseaseVersions`）が書き出しに入り、取り込めて、行が元と同じ。`externalReferences` に病名の行がない。
   - 細工（どれも何も書かずに拒み、符号と行の番号を照らす）：(q1) 明細の `diseaseVersionId`（と `diseaseId`）を、同じ医療機関の別の患者の病名の版にした（`billing_link.disease_item_mismatch`）。(q2) 同じ患者の別の受付で確定した版にした（`billing_link.disease_item_mismatch`。受付だけが違う形。HZ-308 の「まだ確かめていないこと」の処方の推奨1を病名では最初から置く）。(q3) `diseaseClaimCode` だけを書き換えた（`billing_link.disease_item_mismatch`）。(q4) 同じ送信に同じ版の行を2つにした（`value.duplicate`）。(q5) 「直した」の記録の `diseaseVersions` を、別の患者の病名の版にした（`billing_link.disease_item_mismatch`）。(p4) 明細の版を、別の医療機関 C の病名の版にした（`reference.missing`。C の版は見えない）。(p5) 「直した」の記録の `diseaseVersions` を C の版にした（`reference.missing`）。C の台帳・病名が変わらないことも見る。
   - 古い版：版7の書き出し（`MakeVersion7`）で、明細が病名を指す場合、取り込みは成功し、出力に `orders.disease_not_in_export` と `billing_link.disease_not_in_export` と件数だけが出る（値・ID が出ない）。
4. 口を直接呼ぶ：`PortableDiseaseCheck_ReturnsNothingForAnotherTenantsVersion`。医療機関 A と C に病名の版を作り、A の医療機関の接続で、A の版の ID と C の版の ID を一緒に渡して `IPortableDiseaseCheck` を呼ぶ。A の版の事実だけが返り（空を返すだけの実装では通らない）、C の版については何も返らない（15.9 の4の処方と同じ形）。
5. 古い版：`Disease_Import_FormatVersion7ExportIsReadAsWithoutDiseasesAndAVersion7ExportWithDiseaseFilesIsRefused` の (i) に、出力に `orders.disease_not_in_export` が出ることを足す。
6. 分離：`Disease_Export_ContainsNoDiseaseOfOtherTenantAndImportDoesNotTouchOtherTenants` に、取り込み先で A の医療機関の接続から `IEncounterDiseasesForBilling.ListAsync` を呼ぶと、A の受付では元と同じ版（版の ID と、`IsCurrent` を除く中身）が返り、C の受付の ID を渡すと空であることを足す（取り込みの確かめには使わない口だが、取り込んだ病名で会計連携の送信が元と同じに動くことと、口が医療機関の分離を守ることを見る。16.2）。

**今ある試験の元と期待（版8で）**：PR #571 の本文の「実装の PR で期待が変わる既存の試験」のとおり。加えて：

- `Issue345FormatVersionTests`：版7に直す `MakeVersion7` を作り（病名の4つのファイル、目録の `files` の行を除き、`scope.excluded` に `orders_disease` を戻し、`externalReferences` に病名の3行を戻す）、`MakeVersion6` はこれを呼ぶ。
- `Issue433BillingLinkExportTests`：未コード化の病名の明細を持つ受付（`receiptOwned`）が、版8で (C) の確かめを通って往復する（期待は変えない。落ちたら実装を直す）。388〜389行の「病名は範囲の外のまま」の注記を直す（期待の変更ではない）。
- 実装の PR で、ほかに版8で落ちる今の試験が見つかったら、15.9 の (ii) の後の決まりのとおり扱う。

**実装の後に動かして確かめること（実装者・qa）**

- 13.2節の手順に病名の場面を足す：開発用の DB で、画面から病名を付け、転帰を付け、直し、未コード化の病名も付けてから書き出し、空の DB に取り込む。取り込み先で、受付の病名の一覧（今の版・転帰済み・版の履歴）が元と同じに見え、取り込んだ病名を変えられることを画面で確かめる。
- 書き出した `orders/disease*.ndjson` を目で開き、版の ID・マスタの行・病名のマスタの読みがなく、行の版が出典と版の文字であることを見る。
- 壊して確かめる（PR 本文に壊した箇所と落ちた試験を書く）：
  - (V) の連なりのアプリの確かめを外す → d9〜d11・d18 が DB の外部キー・一意で止まり続けるが、符号の照らしと「出力に DB の例外が出ない」で落ちる（2つ目の守りが効いていることも見る）。
  - 病名・版の受付と患者の組の確かめを外し、実在だけを見る → d1〜d3 が落ちる。
  - 版1の確かめを外す → d12 が通ってしまい落ちる（DB に2つ目の守りがない）。
  - `IPortableDiseaseCheck` を行単位のセキュリティの外で引く（所有者の接続、または医療機関を限らずに版の ID だけで引く）→ (p4)(p5) が `billing_link.disease_item_mismatch` になって落ち、4 の直接呼ぶ試験が C の版を返して落ちる。両方が落ちることを見る。
- 危険事象の一覧の HZ-308〜310 の病名の行（この設計メモの PR で足した）の「確かめている試験」に試験の名前を書き入れる（実装の PR で）。

### 16.10 未決事項

1. **版7の書き出しを取り込んだ先での、中途データの削除**：版7の書き出しは処方を持ち、病名を持たない。取り込み先で、処方と病名を送って受理された受付の中途データを削除すると、今の守り（`CorrectionOperations` の `no-prescriptions-to-resend`。送り直す処方・病名が1つもなければ削除を送らない）は処方があるので通り、送り直しが病名なしになり、レセコンの病名だけが消える（HZ-306）。16.6 の知らせ（`billing_link.disease_not_in_export`）で運用者に知らせるが、止める守りはない。削除の前に「送った病名の版が取り込み先に見えない」なら止める守りを足すかを、別のチケット（#582。本番前）で決める。版7の書き出しが実際に使われるのは、#447 の取り込みから #554 の取り込みまでの間の書き出しだけで、試作の間は影響が小さい（実装では版8（#542）の書き出しも病名を持たないので、同じ扱いになる。16.6）。
2. **代行入力・病名の取消**（diseases.md 12節）：`disease_draft`・`disease_cancellation` を足すチケットで、形の版を上げてこの節に項目の種類と確かめを足す。取消を足すと「今の版」の決め方が変わるので、16.5 の (V) の「版のない病名」と (C) の確かめを見直す。 → 病名の取消は #470 で決めた（`diseases.md` 15.9。項目の種類 `orders.disease_cancellation`、取り込みの確かめ、(B) の `orders.disease_on_cancelled_encounter` を取消した病名に当てない例外、形の版は実装の時点の main の次）。代行入力は未決のまま。

## 17. 診療支援層の保存先（`care`）を範囲に足す（#560。M5-06）

#560 の着手前の設計。土台は ADR-0028（形と範囲。範囲はマイルストーンの区切りで版を上げて広げる。決定7「各モジュールが自分の項目の種類を受け持つ」）、ADR-0027（診療支援層の置き場所。本体の診療のモジュールを参照せず、患者を連携元の業務上の識別子で指す）、ADR-0044（この節の判断。新規）、`docs/specs/care-followup.md`（5節のデータモデル、6節の振る舞い、7.1 の設定）。危険事象は HZ-313（この節で足した。取り込みで作業・連絡・割当が別の患者に結び付く）、HZ-203（閉じた作業の後の拾い直し）、HZ-213（台帳に載った患者が連携元で読めない）、HZ-302（医療機関の分離）、HZ-305（書き出しの後に続いた記録）。この節は、1〜16節の決まり（2.2 のIDを保つ、3.2 の書き方、3.3 の確かめ、5.4 の版の決まり、6.2 の1つのトランザクション、10節の失敗の扱い）をそのまま当て、診療支援層に固有のことだけを書く。

### 17.1 目的と利用場面

| 場面 | 守ること |
| --- | --- |
| 復元の演習・引っ越しで、継続管理を使っている医療機関を移す | 台帳・作業・拾った理由・割当と引継ぎ・連絡の試み（誤記の印を含む）・抽出の実行・継続管理の設定が欠けずに移り、**どの作業・連絡・割当も、元と同じ患者の鍵に結び付いたまま**になる（HZ-313） |
| 移した後の最初の抽出 | 閉じた作業と事実の指紋が移るので、元で「対応済み」にした患者に同じ事実のまま新しい作業が作られない（2人目の電話を生まない）。元で「閉じた後も条件に当たり続けている」とした患者は同じ欄に出る（HZ-203） |
| 移した後に、連携元で患者が読めない台帳の登録 | 黙って消えず、最初の抽出で「台帳の要確認」に出る（care-followup.md 6.7。HZ-213） |

今の目録は `care` を `excluded` に載せ、「移った先で継続管理の記録が欠ける」ことを知らせているだけである（4.2節）。継続管理の記録（誰に何度電話したか、誰に引き継いだか、なぜ閉じたか）は、職員の業務の記録として残す義務のある記録で、欠ければ ADR-0003 の「全量を書き出せる」に反する。設定が欠けると、取り込み先の抽出は条件を「使わない」に倒し、受診が途切れた患者を拾わない（HZ-202 の漏れの経路。画面には「条件が設定されていない」と出るが、設定したつもりの医療機関では気づきにくい）。

### 17.2 比べた案と選んだもの（ADR-0044）

**(1) 本体の書き出しの別の部分にするか、診療支援層が自分で書き出すか**

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 医療機関の書き出し（`zero.tenant-export`）の部分の1つにする。宿主 `Zero.Modules.CareSupport` が `ITenantPortableSection`（部分の名前 `care`）を実装し、項目の種類 `care.*` を `care/*.ndjson` に書く | ADR-0028 の決定7の「各モジュールが自分の項目の種類を受け持つ」がそのまま「診療支援層が自分の保存先を書き出す」になっている。宿主が参照するのは Kernel（口の型）と Access（職員の確かめ）だけで、ADR-0027 の決まり（本体の診療のモジュールを参照しない）を崩さない。1つの読み取りのトランザクション（6.1 の2）で本体と同じ時点を読むので、台帳の鍵（患者番号）と本体の患者番号が同じ時点のものになる。監査の記録庫（`audit.*`）は1つの連鎖で、診療支援層の操作の記録も同じ記録庫で運ばれる。職員（担当・記録した人）は同じ書き出しの `access.*` に閉じる。取り込みは1つのトランザクションで、継続管理だけが入った・入らなかった、の中途の状態がない |
| B | 診療支援層が自分の形・自分の運用者の手順（例：`--export-care`）で書き出す | 書き出しが2つになり、時点が別になる。本体を先に、継続管理を後に書き出す間に登録・連絡が増えると、取り込み先で食い違う（HZ-305 と同じ害が部分の間にも出る）。取り込みも2つのトランザクションになり、職員の実在は本体の取り込みの後でないと確かめられない。2つ目の取り込みを忘れる・別の医療機関の継続管理を取り込む経路ができる（医療機関IDの照らしを、2つの形でそれぞれ作ることになる）。監査の記録庫が2つに分かれるか、片方にしか入らない。目録・版の決まり・拒む規則・分離の試験を二重に作る |
| C | 書き出さない（`excluded` のまま） | 17.1 の欠けがそのまま残る。M5 の終了条件（ROADMAP。範囲に足している）を満たさない |

B の利点は、診療支援層を別のプロセス・別の DB に出したとき（ADR-0027 の見直す条件）にそのまま使えることだが、今は同じプロセス・同じ DB で、その時点ではない。A でも部分の中身（項目の種類と確かめ）は宿主の中に閉じているので、出すときは、同じ項目の種類を別のプロセスの書き出しとして書く形に移せる（ADR-0044 の見直す条件）。

**(2) 台帳の患者の鍵を、取り込みで本体の患者と照らすか**

| 案 | 評価 |
| --- | --- |
| a（採用）照らさない。患者の鍵が連携元で読めるかは、取り込み先の最初の抽出（care-followup.md 6.7）で確かめる。取り込みの出力に、連携元の構成と鍵の system の食い違いの知らせ（17.6）を出す | 鍵は「連携元の患者の業務上の識別子」で、連携元は本体（種類 `zero`）とは限らない（既存の電子カルテ。ADR-0027）。取り込みのトランザクションの中で連携元を読むことはできない（連携元の読みは DB のトランザクションの外。care-followup.md 4.2）。本体のときも、Patients の公開の口で照らすと ADR-0027 の参照の決まりを破る。読めない鍵は、黙って消えず「台帳の要確認」に出る仕組みが既にある |
| b 宿主が Patients の公開の口で患者番号の実在を確かめる | ADR-0027 の決まり（本体の診療のモジュールを参照しない）を破る。連携元が本体でないときには使えない |
| c まとめ役（`Zero.Api`）が、取り込みの後に部分をまたいで、鍵と `patients.patient.patientNumber` を照らす | まとめ役が業務の判断を持つことになる（2.5節の A は、確かめを持ち主のモジュールに置く）。実在を確かめても、細工した書き出しが鍵を**同じ医療機関の別の実在する患者番号**に書き換えた場合は通る（守れるのは署名。12節の4）。実在しない番号は a の「台帳の要確認」に出るので、c で足せるのは「取り込みの時点で止める」ことだけで、取り違えへの守りは増えない |

a で同じ患者に結び付くことの根拠は、本体を連携元にする医療機関では、**台帳の鍵（患者番号）と本体の患者番号が同じ書き出し・同じ時点から来て、取り込みでどちらも書き換えない**ことにある（2.2 の ID と患者番号を保つ。患者番号の連番も保つので、取り込み先で同じ番号を別の患者に振り直さない。4.2 の `patients.patient_number_counter`）。これを 17.9 の往復の試験の (4)（使う形の確かめ）で、作業の詳細に出る患者の表示（本体から読む氏名・生年月日・患者番号）が元と同じであることとして確かめる。

**連携元が本体でないとき、この根拠はない（PR #585 の臨床安全レビュー必須1）**。鍵の値は書き換えないが、鍵が同じ人を指すかは、取り込み先の運用者が置く連携元の構成（`CareSupport:Sources:<医療機関コード>`。配置の構成で、書き出さない。17.4）が、元と**同じ実体**（同じ既存の電子カルテの同じ患者の台帳）を指すことに頼る。system（患者番号の種類）が同じでも、接続先が別の実体（既存の電子カルテの検証用の環境、承継した別の院の環境など、番号の振り方が違うもの）なら、鍵は別の実在する患者に当たって読めてしまう。`care.key_system_differs` は system の文字列しか比べず、取り込みは連携元を読まない（トランザクションの外。上の a の評価）ので、**取り込みではこのことを確かめられない**。同じことは、連携元で番号を付け直し・使い回したときにも、取り込みと関係なく起きる。

**(3) 鍵が別の人を指すようになったことに、何で気づくか（必須1の守り）**

| 案 | 評価 |
| --- | --- |
| a（採用）登録のときに確かめた生年月日を台帳の登録に残し（`care.enrollment.identity_birth_date`。care-followup.md 5.2・5.3）、連携元を読むたびに比べる。合わなければ「台帳の要確認」に出し、作業の一覧・詳細に別の人の氏名・電話番号を出さない（care-followup.md 6.7） | 取り込み先の構成の誤りも、連携元での番号の使い回しも、取り込みの後の最初の読みで止まる（抽出を待たない）。値は登録の 6.5 で職員が確かめ、サーバーが連携元と照らした値なので、新しい入力は要らない。**後から古い登録へ遡って埋められない**（埋めるには、その時点で鍵が正しい人を指していたことを誰かが確かめ直す必要がある）ので、列を持つかは実装の前に決める。生年月日が同じ別の人では止まらない（17.10 の4） |
| b 台帳に値を持たず、移行の手順書（M4）で、取り込みの後に数人の作業の詳細を元の画面と比べる手順だけにする | DB の形は変わらないが、比べるのは数人で、比べなかった患者の取り違えは残る。手順を飛ばすと何も止めない。連携元での番号の使い回しには効かない。b を後から a に変えると、それまでの登録は照らしの値を持たない |
| c 連携元の構成に「実体の識別子」を足し、書き出しの目録に元の値を書いて照らす | 既存の電子カルテが実体の識別子を返す標準の口が決まっていない（#308 の範囲外）。運用者が同じ値を書けば通るので、構成の誤りを止める力は弱い |

a を採り、b の手順（数人の作業の詳細を元の画面と比べる）も手順書（`docs/operations/moving.md` 12.2）に残す（生年月日が同じ別の人への守りとして）。a は care-followup.md のデータモデルと振る舞いの変更なので、実装は #560 とは別のチケットにし、#560 の実装より先に入れる（17.10 の4）。部分 `care` は、この列を `care.enrollment` の列として運ぶだけで、取り込みでは比べない（連携元を読まないため）。

### 17.3 モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Modules.CareSupport`（宿主） | 部分 `care` の `ITenantPortableSection` の実装（`CareSupportPortability.cs`。`internal` の型で、ほかの部分と同じく `AddCareSupportPortability()` を設けて登録する。運用者の手順は Web の DI を使わないので、`AddCareSupportModule` には登録しない）。項目の種類 `care.*` の書き出し、`ValidateAsync`、取り込み、17.5 の確かめ、作り直し（`care.setting`）、17.6 の知らせ |
| `Zero.Modules.Access` | 今の `IPortableStaffCheck`（職員の実在と時点の職種。`StaffOfUsersAsync`）を使わせる。口は足さない |
| `Zero.Api`（運用者の手順） | `TenantPortabilityCommands` の部品の一覧（`AddAccessPortability()`〜`AddAuditPortability()`）に `AddCareSupportPortability()` を足し、17.6 の知らせ（`care.source_not_configured`・`care.key_system_differs`）が連携元の構成（`CareSupport:Sources`）を読めるよう、その一覧に構成の読み手も渡す。呼ぶ順の一覧（`SectionOrder`）に `care` を足す（部品の一覧に足さずに `SectionOrder` だけ足すと、`Sections()` が「登録が呼ぶ順の一覧と合いません」で止まる）。目録の `scope.excluded` から `care` を外す |
| `Zero.CareSupport.Core`・`Zero.CareSupport.Fhir` | 変えない（取り込みは連携元を読まない） |

- 呼ぶ順：Tenancy → Access → Patients → Reception → Records → Orders → BillingLink → **CareSupport** → Audit（検証だけ）。CareSupport は職員（Access）のほかに本体のどの部分にも依存しないので、Access の後のどこでもよいが、本体の診療の部分をすべて入れた後に置く（失敗したときの出力が、本体の部分の規則を先に出す）。
- 参照の向きの試験（`ModuleStructureTests`）は変えない。宿主の許す参照（Kernel・Audit・Tenancy・Access・Core・Fhir）の中で作れることを、実装の PR で試験が通ることとして確かめる。8節の6（部分の口に `TenantId` の引数がない）は、今の試験が `ITenantPortableSection` の実装すべてを見るので、そのまま当たる。

### 17.4 表ごとの割り当てと項目の種類

医療機関ID（`tenant_id`）は各行に書かない（2.2節）。符号は DB の CHECK の値そのまま（5.3節）。並べ方の鍵の昇順で書く（3.2節）。

| スキーマ.表 | 扱い | 項目の種類（`care/<表>.ndjson`）と項目 | 並べ方 |
| --- | --- | --- | --- |
| `care.setting_change` | 書き出す | `care.setting_change`：`id`, `key`, `revision`, `oldValue`, `value`, `reason`, `changedAt`, `changedBy`（利用者ID） | `key`, `revision` |
| `care.setting` | 作り直す | キーごとに、変更の記録の `revision` が最大の行から：`value` ＝ その `value`、`revision` ＝ その `revision`、`updated_at` ＝ その `changedAt`、`updated_by` ＝ その `changedBy`（今の書き込みは、設定の行と変更の記録を同じトランザクションで書く。`CareSettings`） | — |
| `care.extraction_run` | 書き出す | `care.extraction_run`：表の全部の列（`id`, `runAt`, `asOfDate`, `runBy`, 4つの日数, `failsafeSettingKeys`, `visitClasses`, `outcome`, 7つの件数） | `id` |
| `care.enrollment` | 書き出す | `care.enrollment`：表の全部の列（`id`, `patientKeySystem`, `patientKeyValue`, `program`, `status`, `primaryStaffId`, `startedAt`, `startedBy`, `endedAt`, `endedBy`, `endReason`, `endNote`, `lastRunId`, `lastSourceState`, `sourceStateSinceRunId`, `stillMatchingClosedTaskId`, `identityBirthDate`, `version`）。`identityBirthDate` は 17.2 の (3) で足す列で、書き換えずに運ぶ（取り込み先の照らしの値になる）。`last_*`・`still_matching_closed_task_id` は「いまの状態」だが、抽出ごとの結果の履歴を持たないので作り直せない。書き出す | `id` |
| `care.task` | 書き出す | `care.task`：表の全部の列（`id`, `kind`, `enrollmentId`, `patientKeySystem`, `patientKeyValue`, `status`, `assigneeStaffId`, `createdAt`, `createdByRunId`, `factFingerprint`, `outcome`, `outcomeAppointmentRef`, `cancelReason`, `closedAt`, `closedBy`, `closeNote`, `lastRunId`, `lastMatchState`, `version`）。`assigneeStaffId` は割当の履歴から決まるが、履歴に番号の列がないので作り直さず、書き出して履歴と照らす（17.5 の (B)） | `id` |
| `care.task_trigger` | 書き出す | `care.task_trigger`：`taskId`, `seq`, `conditionKind`, `referenceBasis`, `referenceRef`, `referenceDate`, `thresholdDays`, `elapsedDays`, `asOfDate` | `taskId`, `seq` |
| `care.task_assignment` | 書き出す | `care.task_assignment`：`id`, `taskId`, `fromStaffId`, `toStaffId`, `kind`, `memo`, `changedAt`, `changedBy` | `taskId`, `changedAt`, `id` |
| `care.contact_attempt` | 書き出す | `care.contact_attempt`：`id`, `taskId`, `entryKind`, `clientRequestId`, `attemptedAt`, `method`, `result`, `note`, `enteredInErrorOf`, `recordedAt`, `recordedBy` | `taskId`, `recordedAt`, `id` |
| `care.source_patient_lookup` | 書き出す | `care.source_patient_lookup`：`id`, `patientKeySystem`, `patientKeyValue`, `lookedUpBy`, `lookedUpAt`, `result`。登録の前の確かめで誰がどの鍵を引いたかの記録で、監査の記録庫の `care.source_patient_looked_up` の対象（fhir-read-api.md 3.6）。記録庫の対象のIDが取り込み先でも引けるよう書き出す | `id` |

- 列の名前と数は 2026-12-10 の main の移行ファイル（`InitialCareSupport`・`SourcePatientLookup`）から作った。実装の前に列が増えていたら、この版の定義として足す（5.3 の最後と同じ）。7.1 の (2) 目録の網羅の対象に `care` の全部の表を足す。
- 連携元の患者の氏名・電話番号などは、もともと `care` に持たない（care-followup.md 5.3）ので、書き出しにも出ない。`patientKeyValue`（患者番号）は患者を指す値なので、ほかの患者の情報と同じく出力・ログに出さない（3.1節）。
- 連携元の構成（`CareSupport:Sources:<医療機関コード>`。appsettings）は、医療機関のデータではなく配置の構成なので書き出さない（`notExported` には足さない。もともと DB にない）。取り込み先の運用者が、同じ医療機関コードで構成を置く（手順書は `docs/operations/moving.md` 5.4。17.6 の知らせで気づける）。

### 17.5 取り込みで確かめること

3.3節の (A)・(B) に、診療支援層の行を足す。どの確かめも、取り込み中の医療機関の行（行単位のセキュリティの内側）だけを見る。反したら取り込み全体を取り消し、ファイル・行の番号・項目・規則の符号だけを出す（値・患者の鍵を出さない）。DB の制約で止まるものも、アプリで先に確かめて符号で止める（出力に DB の例外を出さない。16.8 と同じ）。

**(P) 患者の鍵の結び付き**（この節の主。HZ-313）

| 取り込む行 | 確かめること | 規則の符号 | DB の2つ目の守り |
| --- | --- | --- | --- |
| `care.task` | `enrollmentId` が書き出しの中の登録で、作業の (`patientKeySystem`, `patientKeyValue`) がその登録の鍵と同じ | `care.task_patient_key_mismatch`（`patientKeyValue`）。登録がなければ `reference.missing` | 複合の外部キー `(tenant_id, enrollment_id, patient_key_system, patient_key_value)` |
| `care.task_trigger`・`care.task_assignment`・`care.contact_attempt` | `taskId` が書き出しの中の作業 | `reference.missing` | 外部キー `(tenant_id, task_id)` |
| `care.contact_attempt` の `retraction` | `enteredInErrorOf` が**同じ作業の** `attempt` の行 | 別の作業の行・ない行は `reference.missing`、印の行なら `care.retraction_of_retraction` | 複合の外部キー `(tenant_id, task_id, entered_in_error_of)` と、INSERT のトリガー（ZC006） |
| `care.enrollment` の `stillMatchingClosedTaskId` | 書き出しの中の、**この登録の**閉じた作業（`enrollmentId` が同じで、`status` が `done`） | `care.still_matching_task_mismatch` | 複合の外部キー `(tenant_id, id, still_matching_closed_task_id)` → `care.task (tenant_id, enrollment_id, id)`（#1019。別の登録・別の患者・別の医療機関の作業を指せない）。`status` が `done` であることは**アプリだけの守り**（取り消した作業を指しても DB は通す）。通常の書き込みは、抽出が同じ登録の対応済みの作業から決める（17.12） |
| `care.enrollment` | 同じ (`patientKeySystem`, `patientKeyValue`, `program`) の `active` の登録は1つ | `value.duplicate` | 部分一意 |
| `care.task` | 同じ (鍵, `kind`) の `open` の作業は1つ | `value.duplicate` | 部分一意 |
| `care.enrollment`・`care.task`・`care.source_patient_lookup` の鍵 | 鍵の形（system の長さ、value の文字の決まり）。今の型 `SourcePatientKey` に読む | `value.invalid` | 長さ・形の CHECK |

**作業・連絡・割当の行そのものの付け替え**（連絡の行の `taskId` を、同じ医療機関の別の患者の作業に書き換えた、作業の `enrollmentId` と鍵をそろえて別の患者の登録に付け替えた、など）は、上のどの規則も通る。連絡・割当・拾った理由の行は患者の鍵を持たず、作業を指す `taskId` だけで患者が決まるので、確かめに使える2つ目の値が書き出しの中にない（記録の版の `patientId` と受付の患者を照らす 8節の5の (g) にあたるものがない）。子の行に患者の鍵を足して照らす案は、細工する者が両方を書き換えれば通るので守りにならず、書き出しの不具合（結合の誤り）は 17.9 の往復の比較で見つかるので、採らない。守れるのは署名（12節の4。M4・本番前）で、HZ-313 の「まだ確かめていないこと」に書く。

**(A) 職員の参照**（今の `IPortableStaffCheck` で、実在と時点の職種をまとめて確かめる。3.3 の (B) の一覧の書き方）

| 項目 | 確かめること（時点） | 規則の符号 |
| --- | --- | --- |
| `care.enrollment.startedBy`・`endedBy` | 実在。`startedAt`・`endedAt` の時点で操作 `care.enrollment.manage` | `reference.missing`・`role.not_held_at_time` |
| `care.enrollment.primaryStaffId` | 実在だけ（主担当を決めた時点が残らないため。今の職種でも確かめない。辞めた・職種を外した主担当は、取り込み先の一覧で「担当が無効」と出る。care-followup.md 6.6） | `reference.missing` |
| `care.extraction_run.runBy` | 実在。`runAt` の時点で `care.extraction.run` | 同上 |
| `care.task_assignment.changedBy` | 実在。`changedAt` の時点で、`kind` が `auto` なら `care.extraction.run`（抽出した職員）、それ以外は `care.task.handle` | 同上 |
| `care.task_assignment.toStaffId` | 実在。`changedAt` の時点で `care.task.handle`（通常の書き込みの `CanStaffPerformAsync`。care-followup.md 6.5） | 同上 |
| `care.task_assignment.fromStaffId` | 実在だけ（前の担当で、その時点の職種は前の割当の行で確かめてある） | `reference.missing` |
| `care.task.assigneeStaffId` | 実在だけ（下の (B) の履歴の照らしで、最後の割当の `toStaffId` と同じであることを見る） | `reference.missing` |
| `care.task.closedBy` | 実在。`closedAt` の時点で `care.task.handle` | 同上 |
| `care.contact_attempt.recordedBy` | 実在。`recordedAt` の時点で `care.task.handle` | 同上 |
| `care.source_patient_lookup.lookedUpBy` | 実在。`lookedUpAt` の時点で `care.enrollment.manage` | 同上 |
| `care.setting_change.changedBy`（利用者ID） | 利用者が実在し職員に結び付く（`StaffOfUsersAsync`）。`changedAt` の時点で、そのキーの区分の設定を変えられる操作（`tenant-settings.md` の ClinicalRule・Operation の操作） | 同上 |

職員の実在を行単位のセキュリティの内側で確かめるので、取り込み先にある別の医療機関 C の職員を指す行は `reference.missing` になる（8節の5の (m) と同じ）。「△」の扱い・2つの時計のずれ・職員の作成より前の行は 3.3 の (B) の一覧の決まりのとおり。

**(B) 通常の書き込みでアプリが確かめていて、DB の制約にない判断**

| 通常の書き込みの判断 | 取り込みで | 規則の符号 |
| --- | --- | --- |
| 担当（`assigneeStaffId`）は、同じトランザクションで割当の履歴の最後の行の `toStaffId` に合わせる（care-followup.md 5.2） | 作業ごとに割当の行を `changedAt`・`id` の順に並べ、最初の行は `fromStaffId` が NULL（`assign`・`auto`）、2行目からは `handoff` で `fromStaffId` が前の行の `toStaffId`。最後の `toStaffId` が作業の `assigneeStaffId`（行がなければ NULL）と同じ | `care.assignment_history_inconsistent` |
| 閉じた作業には連絡の試み（`attempt`）を追記できない（宿主の確かめとトリガー ZC005） | `status` が `open` でない作業の `attempt` の行は、`recordedAt` が作業の `closedAt` 以前。取り込みは子の行を作業を閉じる前に入れる（17.7）ので、トリガーが効かない。**アプリで確かめる** | `care.attempt_after_close` |
| 閉じた作業は割当・引継ぎを受け付けない（`WHERE status='open'`） | 閉じた作業の割当の行は、`changedAt` が `closedAt` 以前 | `care.assignment_after_close` |
| 誤記の印は閉じた作業にも付けられる | 確かめない（`retraction` は `closedAt` の後でもよい）。`recordedAt` が印を付けた試みの `recordedAt` 以後であることだけ確かめる | `care.time_out_of_order` |
| 作業は抽出で作る（作った実行の `asOfDate` と拾った理由の `asOfDate` が同じ、作業の `createdAt` と実行の `runAt`） | `createdByRunId` が書き出しの中の実行で、拾った理由の `asOfDate` がその実行の `asOfDate` と同じ。拾った理由が1行以上あり、`seq` が1から欠けずに続く | `reference.missing`・`care.trigger_mismatch` |
| 設定の値は、定義の型・範囲を満たすときだけ保存する（`CareSettings`。`tenant-settings.md`） | 変更の記録の `value`（と `oldValue`）を、取り込み先の今の定義で読み直す。読めなければ拒む（取り込み先で「設定が読めない」の `FailSafe` に黙って倒れないため。care-followup.md 7.1） | `care.setting_invalid` |
| 設定の変更は、キーごとに `revision` が1つずつ上がり、`oldValue` は前の `value` | キーごとに `revision` が1から欠けずに続き、`oldValue` が前の行の `value`（最初の行は NULL） | `care.setting_history_inconsistent` |
| 抽出の件数・日数・`failsafeSettingKeys` は実行のときの写し | 確かめない（統計と写しで、患者の取り違えの経路ではない）。値は 7.1 の (1) で比べる | — |
| 閉じたときの予定の参照（`outcomeAppointmentRef`）は、連携元でその患者の予定であることを確かめた（care-followup.md 6.5） | 確かめない。連携元を読まないため（17.2 の (2)）。値は比べる。同じ医療機関の中での付け替えの細工は署名で守る（HZ-313） | — |

閉じた後の追記の2つの確かめ（`care.attempt_after_close`・`care.assignment_after_close`）は時刻で比べる。割当の時刻は同じ作業の前の行より必ず後にする（`CareDb.After`）ので、同じ時刻に続けて操作すると「いま」より後になりうる。#560 の実装で、閉じる・取り消すの `closed_at` を、閉じる前の割当・連絡の試みの時刻より後にそろえた（`CareTaskEndpoints.ClosedAtAsync`）。それより前の通常の書き込みで、同じ時刻（マイクロ秒）に割当と閉じるが続いた作業は、取り込みでこの規則に当たりうる（本番のデータはまだない）。

### 17.6 形の版と目録

- 形の版を1つ上げる（実装の時点の main の版の次。#554 の版8の後なら **9**）。実装（#560）の時点では #554 が版9、#531 が版10を使っていたので **11** にした。この節の「版8」「版8以下」は、実装では「版10」「版10以下」と読む。読める版の一覧に足す。`care.*` の8つの項目の種類（9つの表のうち、`care.setting` は作り直すので項目の種類にしない）は、この版から（`PortableItemType.SinceFormatVersion`）。古い版を名乗りながら `care/` のファイルを持つ書き出しは、知らない項目の種類として拒む（何も書かない）。
- 目録：`scope.included` に `care` が加わる（部分の一覧から作る今の作り方のまま）。`scope.excluded` から `care` を外す。`producer.migrations` に `care` の最後の移行の名前が加わる。`externalReferences` は足さない（`care` の行は本体の行を ID で指さない。鍵と連携元の参照は ID ではなく、連携元の値。17.2 の (2)）。
- 5.4節の版の履歴に、この版を足す。
- 古い版の書き出しの取り込み：`care` を0件として読み、知らせ `care.not_in_export`（「継続管理の記録は書き出しにない」）を、元の医療機関に継続管理の記録があったかによらずいつも出す（古い目録からは分からない。15.5 の `orders.not_in_export` と同じ考え方）。
- 取り込みの成功の出力に足す知らせ（拒まない。件数と規則の符号だけで、鍵の値は出さない）：
  - `care.source_not_configured`：書き出しに `active` の台帳の登録があり、取り込み先に、その医療機関コードの連携元の構成（`CareSupport:Sources:<医療機関コード>`）がない。構成を置くまで、継続管理の API は `care-source-not-configured` を返し、抽出しない（care-followup.md 4.3）。
  - `care.key_system_differs`（件数）：`active` の登録のうち、鍵の system が取り込み先の構成の system と違うもの。このままだと最初の抽出で「台帳の要確認」（`key_system_mismatch`）に出る。拒まないのは、構成は配置で決まり取り込みの後に直せるためと、読めない登録は黙って消えない仕組みが既にあるため（6.7）。
  - **この2つの知らせが出ないことは、鍵が同じ人を指すことを意味しない**。system が同じでも、取り込み先の構成が元と別の実体を指していれば、取り込みでは確かめられない（17.2 の (2) の最後）。守りは、取り込み先で連携元を読むたびの本人の照らし（17.2 の (3)。合わない登録は「台帳の要確認」に出て、作業に氏名・電話番号を出さない）と、手順書（`docs/operations/moving.md` 12.2）の元の画面との比べ。**抽出の条件を1つも使っていない医療機関では、抽出が連携元を読まないので、「台帳の要確認」はいつも 0件で、照らしたことにならない**（`ExtractionService.RunAsync`。#1633 でなぞって分かった）。成功の出力に、この旨の文（「連携元の構成が元と同じ実体を指すことは確かめていない。最初の抽出の『台帳の要確認』を確かめること」）を、`active` の登録があるときいつも出す（符号 `care.source_identity_not_verified`）。

### 17.7 取り込みの流れ（6.2節・15.7 に足す）

- 手順1〜3：宿主の `ValidateAsync` が、書き出しの中だけで決まる確かめ（鍵の形、(P) の書き出しの中の参照と鍵の一致、(B) の履歴・時刻・設定の値）を、医療機関を作る前に行う。
- 手順5：BillingLink の後に、宿主の取り込みが次の順で入れる。今ある DB のトリガーと権限は変えない（取り込みのための抜け道を作らない）。
  1. `care.setting_change` を入れ、`care.setting` を作り直す。
  2. `care.extraction_run`、`care.source_patient_lookup` を入れる。
  3. `care.enrollment` を、書き出しの状態のまま入れる（`enrollment_guard` は UPDATE だけを見る。`stillMatchingClosedTaskId` と実行を指す外部キーは遅らせて照らすので、作業より先に入る）。
  4. **閉じた作業を1件ずつ**：作業を `status = 'open'`（閉じた項目は NULL、`version` は書き出しの値）で入れ、拾った理由・割当・連絡の試み（`attempt` を先に、`retraction` を後に、それぞれ `recordedAt` の順）を入れ、同じトランザクションで作業を書き出しの閉じた状態に UPDATE する（`task_guard` が許す、開いた作業を閉じる更新）。1件ずつにするのは、同じ患者の閉じた作業を開いたまま2つ並べると、部分一意（開いた作業は1つ）に当たるため。
  5. 開いた作業を入れ、その子の行を入れる。4 を先にするので、開いた作業と、一時的に開いた閉じた作業が同じ患者で重ならない。
  6. 職員の参照 (A) を `IPortableStaffCheck` でまとめて確かめる（どこで確かめても、同じトランザクションの中なので結果は同じ。今のほかの部分と同じく、入れる前にまとめて引く）。
- 抽出の同時実行の鍵（care-followup.md 6.1 の7）は取らない。取り込み中の医療機関は無効で、職員の操作がない。
- 4 の UPDATE で連絡の試みのトリガー（ZC005）が効かない分を、17.5 の (B) の `care.attempt_after_close` で確かめる。

比べた案（4 の入れ方）：

| 案 | 評価 |
| --- | --- |
| a（採用）開いたまま入れて子の行を入れ、閉じる | DB のトリガー・権限を変えない。閉じた後の追記の禁止は、アプリの確かめ（`care.attempt_after_close`・`care.assignment_after_close`）に移る |
| b トリガーを「`recordedAt` が `closedAt` より後なら拒む」に変える | 実行用の利用者は `recorded_at` を自由に書けるので、過去の時刻を入れれば閉じた作業に追記できるようになる。通常の書き込みへの守りが弱まる |
| c 取り込みのときだけトリガーを外す設定（セッションの変数など） | 実行用の資格情報を奪った者が同じ変数を立てれば、閉じた作業に追記できる。抜け道になる |
| d 子の行を作業より先に入れる（作業を指す外部キーを遅らせて照らす形に変える） | 外部キーの定義を変え、通常の書き込みの照らしの時点も変わる。トリガーは作業がないので通るが、そのこと自体がトリガーの穴になる |

### 17.8 失敗したときの扱い（10節に足す）

| 場面 | 扱い |
| --- | --- |
| 17.5 の書き出しの中だけで決まる確かめに反した | 何も書かずに失敗（医療機関も作らない）。出力はファイル・行の番号・項目・規則の符号（鍵・メモ・連絡の内容は出さない） |
| 17.5 の (A)、DB の制約・トリガーに当たった | トランザクションを取り消して失敗。アプリの確かめで先に止め、出力に DB の例外を出さない |
| 古い版（版8以下）の書き出し | 拒まずに入れ、`care.not_in_export` を出す |
| 取り込みは成功したが、連携元の構成がない・鍵の system が違う | 拒まずに入れ、17.6 の知らせを出す。運用者が構成を置き、最初の抽出の「台帳の要確認」を確かめる（手順書は `docs/operations/moving.md` 8節・12.2） |
| 取り込みは成功し、知らせも出ないが、取り込み先の連携元の構成が元と別の実体を指している | **取り込みでは確かめられない**（17.2 の (2) の最後）。取り込みは成功し、`care.source_identity_not_verified` だけが出る。取り込み先で連携元を読むたびに本人の照らし（17.2 の (3)）が働き、生年月日の合わない登録は「台帳の要確認」（`identity_mismatch`）に出て、作業の一覧・詳細は氏名・電話番号を出さない。運用者は構成を元と同じ実体に直す。生年月日が同じ別の人は止まらないので、手順書（`docs/operations/moving.md` 12.2）の元の画面との比べで確かめる |

### 17.9 どう確かめるか

**受入テスト（qa が先に書く。リスクA）**。新しい試験のファイル（例 `tests/Zero.Api.Tests/TenantExport/Issue560CareExportTests.cs`）。元のデータは、継続管理の通常の API と架空の連携元（または種類 `zero` の連携元。下の (4)）で作る。

1. **決まった場面**（7.3節に足す）：`care` のすべての項目の種類が1件以上あり、CHECK の符号の一覧の値（作業の状態3つ、閉じ方の結果4つ、取消の理由3つ、割当の種類3つ、連絡の種類2つ・方法・結果、条件2つと基準3つ、台帳の状態2つと終えた理由、連携元の状態、抽出の結果2つ、照会の結果）がすべて1回以上出るデータ。同じ患者に「取り消した作業 → 対応済みの作業 → 開いた作業」の3つ、閉じた後に誤記の印が付いた作業、引継ぎを2回した作業、主担当が `auto` で割り当てた作業、「閉じた後も条件に当たり続けている」登録（`stillMatchingClosedTaskId`）、終えた登録と同じ鍵の新しい登録、設定の変更を2回したキーを含める。試験は符号の一覧の値がすべて出たことを最初に確かめる。
2. **往復**（7.1 の (1)〜(3)・(5)）：`Care_RoundTrip_RowsAreIdenticalAndReExportIsByteIdentical`。`care` の全部の表の行を全部の列で比べ（作り直した `care.setting` も）、書き出し直しがバイト単位で一致すること。目録の網羅（(2)）に `care` の全部の表の列が割り当てられていること（`CareExportCatalog`）。
3. **同じ患者に結び付いたまま**（この節の主）：`Care_RoundTrip_EveryTaskContactAndAssignmentStaysWithTheSamePatientKey`。元と取り込み先で、作業ごとに (作業のID → 鍵)、連絡の試み・割当・拾った理由ごとに (行のID → 作業のID → 鍵)、誤記の印ごとに (印 → 試み → 作業 → 鍵)、登録の `stillMatchingClosedTaskId` ごとに (登録の鍵 = 作業の鍵) を作り、すべてが一致すること。
4. **使う形での確かめ**（7.1 の (4)）：`Care_AfterImport_TaskDetailShowsTheSamePatientFromTheZeroSource`。元と取り込み先の両方で連携元を種類 `zero`（本体そのもの）にし、`GET /api/care/tasks?state=open`・`?state=closed`・`GET /api/care/tasks/{id}`・`POST /api/care/enrollments/search` の本文（連携元から読む患者の表示：氏名・カナ・生年月日・患者番号、連絡の全件、割当の履歴、閉じた理由）が、トレースIDを除いて一致すること。本体の患者番号と台帳の鍵が同じ時点で運ばれ、同じ患者を指すことを、利用者に見える形で確かめる（17.2 の (2)）。連携元を `zero` に限るのは、鍵が同じ人を指すことの根拠（本体の患者番号を同じ書き出しで運ぶこと）があるのが `zero` だけだからである。架空の連携元（`fixture`）では、表示は試験が連携元に入れた値をそのまま返すので、表示が一致しても鍵が一致したことしか言えず、確かめの足しにならない。
5. **移した後の最初の抽出**：`Care_AfterImport_FirstExtractionDoesNotRecreateClosedTasksWithUnchangedFacts`。時計を固定し、元と取り込み先で同じ日に抽出し、作られる作業・「閉じた後も条件に当たり続けている」・「台帳の要確認」の件数と鍵が同じであること（取り込み先で、対応済みの患者に新しい作業ができない。HZ-203）。
6. **細工した書き出しを拒む**（8節の5の形。件数とハッシュ値を書き直して目録の確かめを通した上で試す。どれも何も書かず、取り込み先の行が増えず、規則の符号と行の番号を照らす）：`Care_Import_RejectsEachTamperForTheIntendedRule`。
   - (c1) 作業の `patientKeyValue` を、同じ医療機関の別の登録の患者の鍵にした（登録はそのまま）→ `care.task_patient_key_mismatch`
   - (c2) 誤記の印の `taskId` を別の患者の作業にした（`enteredInErrorOf` は元の作業の試みのまま）→ `reference.missing`
   - (c3) 誤記の印の `enteredInErrorOf` を印の行にした → `care.retraction_of_retraction`
   - (c4) 登録の `stillMatchingClosedTaskId` を、別の患者の登録の閉じた作業にした → `care.still_matching_task_mismatch`（#1019 から、DB の複合の外部キーが2つ目の守り）
   - (c5) 閉じた作業に、`recordedAt` が `closedAt` より後の `attempt` を足した → `care.attempt_after_close`
   - (c6) 閉じた作業に、`changedAt` が `closedAt` より後の引継ぎを足した → `care.assignment_after_close`
   - (c7) 作業の `assigneeStaffId` を、最後の割当の `toStaffId` と違う職員にした。引継ぎの `fromStaffId` を前の担当と違う職員にした → `care.assignment_history_inconsistent`
   - (c8) 割当の `toStaffId`・連絡の `recordedBy` を、取り込み先にある医療機関 C の職員（`care.task.handle` を持つ）にした → `reference.missing`（C の職員は見えない）
   - (c9) 割当の `toStaffId` を、`changedAt` の時点で `care.task.handle` を持たない職員（管理者の職種だけ）にした → `role.not_held_at_time`
   - (c10) 同じ鍵・同じ種類の開いた作業を2つにした → `value.duplicate`
   - (c11) 設定の変更の `value` を範囲の外の日数（366）にした → `care.setting_invalid`。`revision` を飛ばした → `care.setting_history_inconsistent`
   - (c12) 拾った理由の `asOfDate` を作った実行の日と違う日にした → `care.trigger_mismatch`
   - (c13) 版8を名乗りながら `care/` のファイルを持つ → 知らない項目の種類
   - (c14) 誤記の印の `recordedAt` を、印を付けた試みの `recordedAt` より前にした → `care.time_out_of_order`
   - (c15) 作業の `createdByRunId` を、書き出しの中にない実行の ID にした → `reference.missing`
   - (c16) ある作業の拾った理由の `seq` を飛ばした（1・3）。別の作業の拾った理由を0行にした → どちらも `care.trigger_mismatch`
   - (c17) 設定の変更の `changedBy` を、`changedAt` の時点でそのキーの区分の設定を変えられる操作を持たない職員の利用者にした → `role.not_held_at_time`
7. **分離**（8節の1〜4）：`Care_Export_ContainsNoRowOfOtherTenantAndImportDoesNotTouchOtherTenants`。医療機関 A と B に、同じ患者番号（同じ鍵）の登録と作業を作り、B だけの目印の文字列（架空）を引継ぎのメモ・連絡のメモ・閉じたメモに入れる。A の書き出しの生のバイト列に B の行の UUID と目印が出ないこと。C の入った DB に A を取り込み、C の `care` の全行が変わらず、C の職員で `GET /api/care/tasks` に A の作業が出ないこと。
8. **乱数の列**（7.3節の2つ目）：`Care_RoundTrip_RandomOperationOrderNeverBindsATaskToAnotherPatientOrTenant`。A と B の職員の継続管理の操作（登録、抽出、割当、引継ぎ、連絡、誤記の印、閉じる、取り消す、登録を終える、設定の変更）を、種を固定した `System.Random` で並べ、A を書き出して取り込み、2・3・7 が成り立つこと。種と操作の列（種類と順番だけ）を失敗の文に出す。数本。
9. **古い版**：`Care_Import_OlderFormatIsReadWithoutCareAndSaysSo`。前の版の書き出しが取り込め、出力に `care.not_in_export` が出ること。
10. **知らせ**：`Care_Import_ReportsMissingSourceConfigurationAndKeySystemDifferences`。取り込み先に構成がないとき `care.source_not_configured`、system が違うとき `care.key_system_differs` と件数だけが出て（鍵の値が出ない）、取り込みは成功し、最初の抽出で該当の登録が「台帳の要確認」に出ること。`active` の登録があるときは、どちらの場合も `care.source_identity_not_verified` が出ること。
11. **取り込み先の構成が別の実体を指す**：`Care_AfterImport_SourcePointingToAnotherEntityShowsNoOtherPersonAndListsForReview`。元を架空の連携元 X、取り込み先を system が同じで中身の違う架空の連携元 Y（同じ患者番号に、生年月日の違う別の架空の患者）にする。取り込みは成功して `care.source_identity_not_verified` だけが出ること、最初の抽出の前に `GET /api/care/tasks/{id}` を読んでも Y の患者の氏名・電話番号が出ず `unreadableReason=identity-mismatch` であること、最初の抽出で該当の登録が「台帳の要確認」（`identity_mismatch`）に出て作業が作られないこと。本人の照らし（17.2 の (3)）の実装のチケットが入っていることが前提。

**今ある試験で期待が変わるもの**：`Issue345FormatVersionTests` に、前の版に直す関数（`care/` のファイルと目録の `files` の行を除き、`scope.excluded` に `care` を戻す）を足す。目録の `excluded` を照らしている試験は `care` の行が消えることに合わせる（期待の変更は、範囲を広げたことによるもので、関門を弱める変更ではない。PR 本文に一覧を書く）。

**実装の後に動かして確かめること（実装者・qa）**

- 13.2節の手順に継続管理の場面を足す：開発用の DB で、連携元を種類 `zero` にし、CASE-02 の場面（台帳の登録、抽出、割当、連絡、引継ぎ、閉じる）を画面で通してから書き出し、空の DB に取り込み、同じ構成を置いて、対応候補の一覧・作業の詳細が元と同じ患者・同じ連絡の経過に見えることを画面で確かめる。構成を置かずに取り込んだときの出力の知らせも見る。
- 書き出した `care/*.ndjson` を目で開き、連携元の患者の氏名・電話番号がないことと、設定の行（`care.setting`）のファイルがないこと（作り直すため）を見る。
- 壊して確かめる（PR 本文に壊した箇所と落ちた試験を書く）：
  - `stillMatchingClosedTaskId` の確かめを外す → (c4) が DB の複合の外部キーで止まり続けるが、符号の照らしで落ちる（#1019 より前は DB に2つ目の守りがなく、通ってしまっていた）。
  - 閉じた後の追記の確かめを外す → (c5) が通ってしまい落ちる（17.7 の入れ方でトリガーが効かないことの確かめ）。
  - 職員の確かめを行単位のセキュリティの外で引く → (c8) が通ってしまい落ちる。
  - 作業の鍵と登録の鍵の照らしを外す → (c1) が DB の複合の外部キーで止まり続けるが、符号の照らしと「出力に DB の例外が出ない」で落ちる（2つ目の守りが効いていることも見る）。
- 危険事象の一覧の HZ-313 の「確かめている試験」に試験の名前を書き入れる（実装の PR で）。

### 17.10 未決事項

1. **別のプロセスに出したとき**（ADR-0027 の見直す条件）：宿主を別のプロセス・別の DB に出すときは、部分 `care` を同じ項目の種類のまま、そのプロセスの書き出しに移す。そのとき、本体の書き出しと同じ時点で読めなくなるので、2つの書き出しを同じ時点にそろえる方法（本体の書き出しID を継続管理の書き出しの目録に書いて照らす、など）を決める（ADR-0044 の見直す条件）。
2. **承継の移行（M4）**：他の製品から来た患者に新しい患者番号を振るとき、台帳の鍵（患者番号）も付け替えが要る。ID と患者番号を保つ今の取り込み（2.2）とは別の取り込みの種類で決める（ADR-0028 の見直す条件と同じ）。
3. **署名**（12節の4）：17.5 の (P) の最後に書いた、作業・連絡・割当の行の付け替えの細工は、署名でしか守れない。12節の4 と同じく本番前に決める。
4. **取り込み先の連携元が元と同じ実体を指すこと**（PR #585 の臨床安全レビュー必須1。HZ-313）：取り込みでは確かめられない（17.2 の (2) の最後）。決めたこと：本人の照らしの値（登録のときに確かめた生年月日）を台帳に持つ（17.2 の (3)）。その実装（care-followup.md 5.2 の列・移行、6.7 の照らし、12.11 の8 の理由）は別のチケットにし、#560 の実装より先に入れる（PM がチケットを作る）。残ること：生年月日が同じ別の人は止まらない。引っ越しの手順書（`docs/operations/moving.md` 5.4・12.2。#1633）に、作業のある患者の氏名・生年月日・患者番号を元の画面と比べる手順（連携元が `zero` でなければ全員）と、構成を元と同じ実体に向ける確かめを入れた。連携元が `zero` でない場面でなぞってはいないので、実在の連携元につなぐ部品を作るときに、もう一度なぞる。

### 17.11 継続管理の画面（#556）で強めた記録の決まりと、前の書き出し

#556（PR #615）は、作業の閉じ方に `visit_confirmed`（受診を確かめた）・`declined`（本人が受診を望まない）を足し、「本人が望まない」「その他」で閉じる・「その他」で取り消す・方法か結果が「その他」の連絡を、メモ必須にした（`care-followup.md` 12.11 の7）。前の API は「その他」をメモなしで受け付けていたので、版11（#560）とそれより後の版の書き出しは、メモのない「その他」の作業・連絡の行を正しいものとして含みうる（PR #615 の臨床安全レビュー必須1。HZ-307 と同じ型）。

- **取り込みで受け入れる**：メモのない「その他」の閉じ方・取消の理由（`care.task` の `outcome`・`cancelReason` が `other` で `closeNote` が null）と、方法か結果が「その他」でメモのない連絡（`care.contact_attempt`）は、どの版でも拒まず、そのまま入れる。後からメモを作らない（確定した記録の書き換えになる）。DB にもこの行を止める CHECK を置かない（メモ必須は、新しく書く行だけをサーバーで確かめる。`care-followup.md` 12.11 の7）。前からある行を持つ DB の移行（`--migrate`）も同じ理由で止まらない。
- **拒む**：メモのない `declined` の作業。`declined` は #556 で足した値で、通常の書き込みでは作れず、前の書き出しにもない。DB の CHECK `ck_task_note_required` の前に、アプリで規則 `care.close_note_required`（項目 `closeNote`）で何も書かずに拒む（17.5 の「DB の制約で止まるものも、アプリで先に確かめて符号で止める」）。
- **形の版は上げない**。項目の種類・項目（列）・決まった書き方（符号は DB の CHECK の値そのまま、3.2節）は変えず、`care.task.outcome` の符号に2つの値が加わっただけで、前からある値の意味も変えない。上げなくても次のとおり何も黙って失われない。
  - 前の版の書き出し（版11と、main の版12）を今のアプリで読む：前の書き出しに新しい値はなく、メモのない「その他」の行も上のとおり入る。読み方は変わらない。
  - 今のアプリの書き出しを #556 より前のアプリで読む：新しい2つの値の行があると、前のアプリの DB の CHECK `ck_task_outcome` で取り込み全体が取り消される（黙って捨てない。5.4 の「足すだけの変更も上げる」の目的は、古い取り込みが新しいものを黙って捨てないこと）。前のアプリでは規則の符号でなく DB の例外で止まるが、5.4 は古い版を新しいアプリで読むことを約束していて、新しいアプリの書き出しを古いアプリで読むことは約束していない。
  - 版を上げると、版11・12を名乗る書き出しで新しい値を拒む確かめが要るが、通常の書き込みで作れない値なので守るものがない。
- 試験：`Issue556LegacyOtherWithoutNoteTests`（前の版の移行の状態にメモのない「その他」の行を入れて移行が通る、メモのない「その他」の行を含む書き出しを取り込めて行がそのまま、メモのない `declined` の書き出しを `care.close_note_required` で拒む）。

### 17.12 台帳を登録し直した患者がいる書き出し（#1019）

抽出は「最後の閉じた作業」を患者の鍵だけで選んでいた。台帳を終えて登録し直した患者では、新しい登録の `stillMatchingClosedTaskId` が前の登録の作業を指し、17.5 の (P) の規則 `care.still_matching_task_mismatch` で書き出し全体が拒まれた。通常の操作だけで起きる。

- **直し方**：抽出の側を、規則と同じ「この登録の作業」にそろえた（`care-followup.md` 6.4 の「登録し直した患者」）。DB の外部キーでも守る（`care-followup.md` 5.2）。**取り込みの規則は緩めない**。緩めると、別の患者の作業を指す細工との見分けが鍵の一致だけになり、「閉じた後も」の意味（この登録で対応済みにした）も失われる。
- **直す前の版で作られた DB**：移行 `StillMatchingTaskOfSameEnrollment`（`--migrate`）が、別の登録の作業を指す `still_matching_closed_task_id` だけを NULL にする。終えた登録の行も直す（終えた登録は次の抽出で直らず、書き換えはトリガー `enrollment_guard` が拒むので、移行のトランザクションの中でだけトリガーを止めて戻す）。消えるのは抽出が計算した印だけで、職員の記録ではない。作業・登録のほかの列・版の番号は変えない。登録が有効なら、次の抽出で新しい作業ができる。それまでの間、その患者は「閉じた後も」の欄に出ない（抽出は一覧を開くときに動く）。移行の後に作った書き出しは戻せる。外部キーの追加は、既にある行も照らすように、行単位のセキュリティの FORCE を外している間に行う（かかったままだと、所有者にも行が見えず、違反した行を残したまま追加が通る）。直し残しがあれば移行全体が止まる。
- **直す前の版で作り終えた書き出しのファイル**のうち、この形の行を含むものは、**戻せないまま残す**。理由：
  - 取り込みで黙って NULL に直すと、規則が守っている細工・不具合（別の患者の作業を指す）も同じ道で通りうる。前の登録を指す行だけを通すには、規則に「同じ鍵の別の登録なら直して入れる」という例外が要り、書き出しと取り込みの行が同じという約束（7.1）も崩れる。
  - 元の DB が残っていれば、版を上げて書き出し直せば戻せる。本番のデータはまだなく、守るべき古いファイルがない。
  - 拒むときは何も書かず、ファイル・行・規則の符号が出る。黙って欠けたまま入ることはない。
  - 代わりに受け入れること：元の DB を失い、この形の古いファイルだけが残った場合は戻せない。本番の運用を始めるときは、この版より後に作った書き出しだけを控えとして数える。
- 形の版は上げない（項目・列・書き方を変えていない）。
- 試験：`Issue1019ReenrollmentExportTests`。

### 17.13 検査漏れの作業（#562。`missed-lab-follow-up.md` 6.1）

項目の種類は増やさず、`care` の3表に列を足した（版30）。17.5 の確かめに、次を足す。どれも書き出し全体を拒み、何も入らない。

| 拒むもの | 規則の符号 |
| --- | --- |
| 作業の種類と、指紋の有無・閉じ方・理由の外の数・「理由の指示が済んだ」印の組が合わない（受診中断なのに `lab_resolved`、済んだ印のない `lab_resolved` など） | `value.invalid` |
| 作業の種類と、拾った理由の条件・基準の組が合わない。同じ作業に同じ指示の理由が2行ある | `care.trigger_mismatch` |
| `stillMatchingClosedLabTaskId` が、同じ登録の対応済みの検査漏れの作業でない（別の登録・別の患者・別の医療機関・受診中断の作業）。`stillMatchingClosedTaskId` が検査漏れの作業を指す | `care.still_matching_task_mismatch` |
| 抽出の実行の日数が 1〜180 でない | `value.out_of_range` |
| 条件を使っていない実行・失敗した実行に、検査漏れの件数がある | `value.invalid` |

指示の参照（`referenceRef`）は連携元の中の番号で、書き出しにその指示があるかは照らさない（受診の参照と同じ。連携元が外の電子カルテのときは、書き出しの中にない）。時刻の前後は規則にしない。

試験：`Issue562LabFollowUpExportTests`、目録の振り分けは `TenantExportTableCoverageTests`、形の版は `Issue345FormatVersionTests` などの版の数の試験。

### 17.14 台帳の登録の確かめと、主担当の履歴（#557。`care-enrollment.md` 8節）

項目の種類 `care.enrollment_primary_staff_change`（`care/enrollment_primary_staff_change.ndjson`。`id`, `enrollmentId`, `enrollmentVersion`, `fromStaffId`, `toStaffId`, `changedAt`, `changedBy`。`id` の昇順）と、`care.enrollment` の `confirmedLookupId`、`care.source_patient_lookup` の3つの数を足した（版32）。17.5 の確かめに、次を足す。どれも書き出し全体を拒み、何も入らない。値は出力に出さない。

| 拒むもの | 規則の符号 |
| --- | --- |
| `confirmedLookupId` の行が書き出しにない | `reference.missing` |
| `confirmedLookupId` の行の患者の鍵・職員が登録と違う、または結果が「見つかった」でない | `care.confirmation_mismatch` |
| 同じ確かめを2つの登録が指す | `value.duplicate` |
| 似た患者の数が負、または結果が「見つかった」でない行に数がある | `value.invalid` |
| 履歴の行の登録・職員がいない | `reference.missing` |
| 履歴の版が登録の版を超える・重なる、前の行の「後」と次の行の「前」が合わない、最後の「後」が今の主担当と違う、確かめのある登録に版1の行がない | `care.primary_staff_history_mismatch` |

- 確かめの参照がない登録、履歴がない・途中から始まる登録は、版32でも受け付ける（この変更より前に作った登録）。
- 確かめと登録の時刻の前後、30分の期限は確かめない（確かめの時刻は DB、登録の時刻はアプリの時計で付くので、正しいデータでも前後が逆になりうる）。

試験：`Issue557EnrollmentExportTests`、生年月日の訂正の後に登録し直した台帳の往復 `Issue557CorrectionRoundTripTests`、目録の振り分け `TenantExportTableCoverageTests`、1つ前の版 `Issue345FormatVersionTests`。

### 17.15 次回の目安による作業（#561。`next-visit-follow-up.md` 6.2）

項目の種類は増やさず、`care` の2表に列を1つずつ足した（版33）。17.5 の確かめに、次を足す。どれも書き出し全体を拒み、何も入らない。値は出力に出さない。

| 拒むもの | 規則の符号 |
| --- | --- |
| 拾った理由の条件 `next_visit_unbooked` と基準 `next_visit_guide` が組になっていない。その理由に参照がない。同じ作業に2行ある | `care.trigger_mismatch` |
| `visitOrBookingFound` が真なのに、検査漏れの作業か、最後の抽出で判定できていない作業（印が `matching`・`no_longer_matching` のどちらでもない） | `value.invalid` |
| 次回の目安の理由がある作業を「受診を確かめた」（`visit_confirmed`）で閉じたのに、`visitOrBookingFound` が偽 | `value.invalid` |
| 抽出の実行の日数が 1〜365 でない | `value.out_of_range` |

- 最後から2つ目の確かめは2つの表にまたがるので、DB の CHECK にはない（書き込みでは、作業の行をロックしてサーバーが確かめる）。
- **照らさないこと**：理由の目安の参照が Orders の目安の表にあるか（連携元は別の電子カルテでもありうる）。時刻の前後。次回の目安の理由がない作業を「受診を確かめた」で閉じたときの `visitOrBookingFound`（前からある正しいデータを拒まないため）。

試験：`Issue561NextVisitFollowUpExportTests`、目録の振り分けは `TenantExportTableCoverageTests`、1つ前の版は `Issue345FormatVersionTests`。

## 18. 予診と測定の項目を範囲に足す（#531。`preinterview.md` 14節）

設計は `preinterview.md` 14節。ここには実装（PR #593）で決めた形だけを書く。

### 18.1 項目の種類

Records の部分（`records`）に6つの項目の種類を足した。項目の名前は列の名前を lowerCamelCase にしたもの。`tenant_id` は書かない（2.2節）。

| 項目の種類 | ファイル | 並べ方 |
| --- | --- | --- |
| `records.measurement_item` | `records/measurement_item.ndjson` | `id` |
| `records.measurement_item_change` | `records/measurement_item_change.ndjson` | `id` |
| `records.preinterview` | `records/preinterview.ndjson` | `id` |
| `records.preinterview_version` | `records/preinterview_version.ndjson` | `preinterviewId`・`versionNumber` |
| `records.preinterview_measurement` | `records/preinterview_measurement.ndjson` | `versionId`・`id` |
| `records.preinterview_voiding` | `records/preinterview_voiding.ndjson` | `preinterviewId` |

- 値・範囲（`numeric(8,2)`）は小数点以下2桁の10進の文字列で書く（例：`"58.40"`）。JSON の数は受けず `value.not_text`、形が違えば `value.not_decimal`。項目の桁を超える値（桁0の脈拍に `"72.50"`）は DB の CHECK が拒む。
- 受付のいまの状態は、既存のとおり遷移から作り直す（`pre_examined`・`preinterview_recorded` を含む）。

### 18.2 取り込みで確かめること

`preinterview.md` 14節の表のとおり。符号：

| 確かめること | 符号 |
| --- | --- |
| 予診の受付が実在し、受付の患者が予診の患者と同じ。版・取消の患者・受付が予診と同じ。測定値の患者が版の患者と同じ | `reference.missing`、`reference.patient_mismatch` |
| 版の測った日時の日付（Asia/Tokyo）が受付の診療日と同じ | `records.preinterview_measured_at_outside_service_date` |
| 版の書き手が予診の作成者と同じ（訂正は書いた職員だけ。6.3） | `records.preinterview_recorded_by_not_author` |
| 版に測定値も聞き取りもない | `records.preinterview_empty` |
| どの予診にも版1がある | `records.preinterview_without_version` |
| 取消した職員が予診の作成者と同じ。取消の後に版がない | `records.preinterview_voided_by_not_author`、`records.preinterview_corrected_after_void` |
| 取り消した受付に、取消していない予診がない（6.7） | `records.preinterview_on_cancelled_encounter` |
| 測定の項目の名前が、項目と同じ `revision` の変更の履歴の行の**すべて**と同じ（項目の名前だけを書き換えると、過去の予診の名前がすべて変わる。#1244、`preinterview.md` 17.6） | `records.measurement_item_name_mismatch` |
| 変更の履歴が1行でもある測定の項目には、項目と同じ `revision` の履歴の行がある（履歴が1行もない項目は拒まない。同） | `records.measurement_item_without_current_change` |
| 作成者・書き手・取消した職員・項目の変更者が書き出しの職員として実在し、時点の職種で操作できた（作成は `preinterview.record.height_weight`、版と取消は版の中身に要る操作、項目の変更は `settings.update`） | `reference.missing`、`role.not_held_at_time` |
| 版の `recordedProfession` が、時点の職種から決まる値（看護師 → 医師 → 管理栄養士の順。5.3。時計の幅の間に持っていた、要る操作を許す組のどれかから決まればよい。3.3節の後の段落） | `records.preinterview_profession_mismatch` |
| 遷移 `preinterview_recorded` の `sourceId` が同じ受付の予診の版1で、`changedBy` がその版の書き手（Reception の口 `IPortableEncounterCheck.GetPreinterviewRecordedTransitionsAsync` で読む） | `records.status_source_mismatch`、`records.status_changed_by_mismatch` |

試験は `tests/Zero.Api.Tests/TenantExport/Issue531PreinterviewExportTests.cs`（測定の項目の名前の2行は `Issue1244MeasurementItemNameExportTests.cs`・`Issue1244CurrentChangeExportTests.cs`）。予診の表は、古い版の試験が使う共通の場面（`TenantExportTestBase.SeedScenarioAsync`）には入れない（予診の遷移が残った古い版の書き出しは、出どころの版がないので拒まれるため。`Issue345FormatVersionTests.MakeVersion9`）。そのため、表の全部の列が書き出しにあることも、この試験の中で確かめる。

## 19. 保険の記録と組合せ番号の対応を範囲に足す（#612。`insurance.md` 8節・9.5節）

設計は `insurance.md` 8節（範囲・取り込みで確かめること・比べる項目）と 9.5節（組合せ番号の対応）。ここには実装（#612）で決めた形だけを書く。1〜18節の決まり（2.2 の ID を保つ、3.2 の書き方、3.3 の確かめ、5.4 の版の決まり、6.2 の1つのトランザクション、10節の失敗の扱い）をそのまま当てる。危険事象は HZ-301〜303、HZ-314（この節で足した）、HZ-014。

### 19.1 範囲

保険の4表（Patients）と、それを指す組合せ番号の対応の3表（会計連携）を一緒に範囲に足す。組合せ番号の対応は保険の件・版を指すので、保険だけ足して対応を外に置くと、取り込み先で会計の組合せ番号が黙って欠ける（受入テスト PR #645 の前提1。臨床安全の実装前の確かめも同じ判断）。目録の `scope.excluded` から `patient_insurance` を外す。

### 19.2 項目の種類

項目の名前は列の名前を lowerCamelCase にしたもの。`tenant_id` は書かない（2.2節）。全部の列を書き出す（作り直す列・表はない）。

| 項目の種類 | ファイル | 並べ方 |
| --- | --- | --- |
| `patients.insurance` | `patients/insurance.ndjson` | `id` |
| `patients.insurance_version` | `patients/insurance_version.ndjson` | `insuranceId`・`version` |
| `patients.insurance_verification` | `patients/insurance_verification.ndjson` | `id` |
| `patients.insurance_review_acknowledgement` | `patients/insurance_review_acknowledgement.ndjson` | `id` |
| `billing_link.insurance_combination_link` | `billing_link/insurance_combination_link.ndjson` | `id` |
| `billing_link.insurance_combination_member` | `billing_link/insurance_combination_member.ndjson` | `linkId`・`position` |
| `billing_link.insurance_combination_link_removal` | `billing_link/insurance_combination_link_removal.ndjson` | `linkId` |

### 19.3 取り込みで確かめること

保険は Patients の部分、組合せ番号の対応は会計連携の部分が取り込む。会計連携は Patients の後に取り込み、組の中身が指す保険の版を Patients の公開の口 `IPortableInsuranceCheck.GetVersionsAsync`（行単位のセキュリティの内側。別の医療機関の版は「ない」）で読む。拒む規則と符号：

| 確かめること | 符号 |
| --- | --- |
| 件の患者が書き出しの中の患者。版・確かめの件が書き出しの中の件。確かめ終わりの版が書き出しの中の版 | `reference.missing` |
| 版・確かめの患者が件の患者と同じ。確かめ終わりの患者が版の患者と同じ（HZ-301。DB の複合の外部キーでも止まるが、先に規則の符号で拒む） | `reference.patient_mismatch` |
| 版の種類が件の種類と同じ | `patients.insurance_kind_mismatch` |
| どの件にも版がある（記録は件と版1を同時に作る。#612 の受入条件） | `patients.insurance_without_versions` |
| 版は件ごとに1から欠けずに続き、前の版の番号・状態が1つ前の版と同じ | `patients.insurance_version_sequence_broken` |
| 移り方は「作る（版1）→ 直す → 取り消す」だけで、取り消した件の後に版がない | `patients.insurance_version_transition_invalid` |
| 確かめ終わりは、直した・取り消した版にだけあり、変更の種類が版と同じ | `patients.insurance_acknowledgement_kind_mismatch` |
| 確かめた日が、記録した日時に時計の幅（10分。3.3節の後の段落）を足した時刻の日付（Asia/Tokyo）以前 | `patients.insurance_verified_on_after_recorded` |
| 値の形（種類、保険者番号・公費負担者番号・受給者番号・枝番の桁、記号・番号の保存の形、本人・家族、種類に合わない項目がない、有効期間の開始 ≦ 終了、理由、確かめの方法） | `value.invalid` |
| 件の作成者、版・確かめの記録者、確かめ終わりの職員が書き出しの職員として実在し、その時点で `insurance.record` を持つ | `reference.missing`、`role.not_held_at_time` |
| 組合せ番号の対応の患者番号の対応が、書き出しの中の同じ患者の対応（DB の複合の外部キーでも止まる） | `reference.missing`、`reference.patient_mismatch` |
| 組合せ番号が4桁の数字、確かめの種類が `not_verified`・`matched` | `value.invalid` |
| 付け替えた前の対応が、書き出しの中の同じ患者・同じ番号の対応で、1つの対応を付け替えるのは1回だけ。付け替えられた対応は外されていない。付け替えが輪にならない | `reference.missing`、`billing_link.insurance_combination_replaces_mismatch`、`value.duplicate` |
| 外した記録の対応が書き出しの中の対応で、患者が同じ | `reference.missing`、`reference.patient_mismatch` |
| 同じ患者・同じ番号の有効な対応（付け替えられず、外されていない）は1つ | `billing_link.insurance_combination_active_duplicate` |
| 組の中身は対応ごとに1〜5件で、位置0は主保険・1〜4は公費で1から詰める | `billing_link.insurance_combination_members_invalid` |
| 組の中身の版が取り込んだ保険にあり（`reference.missing`）、対応の患者の版で（`reference.patient_mismatch`。HZ-301）、件が版の件、種類が位置に合い、対応づけた日時より前に記録された版（`billing_link.insurance_combination_member_mismatch`） | 左のとおり |
| 対応の記録者・外した職員が実在し、その時点で `billing.operate` を持つ | `reference.missing`、`role.not_held_at_time` |

確かめないもの（理由）：
- 同じ患者に同じ番号の有効な件は1つ（`insurance.md` 8.2。ロックの下の判断で、元の DB に残りはありえない。値は 7.1節の (1) で比べる）。
- 確かめ・対応づけの時点で件が取り消されていなかったこと、組の中身の版が対応づけた時点の今の版だったこと。どちらも件の版の記録した日時との前後で決まり、DB の時計の精度に頼ると正しい行を拒みうる（3.3節の (B) の受付の2件目の理由と同じ考え方）。対応づけた日時より後に記録された版を指す細工だけは拒む（上の表）。古くなった対応は、読むときに今の版と比べて `stale` になる（`insurance.md` 9.3）。

### 19.4 形の版と目録

形の版13。読める版は `[1, …, 13]`。版12以下の書き出しには保険と組合せ番号の対応のファイルがなく、0件として読み、Patients が知らせ `patients.insurance_not_in_export`（件数なし）を出す。古い目録からは元に保険があったかは分からないので、いつも出す（`care.not_in_export` と同じ考え方）。版12以下を名乗りながら保険のファイルを持つ書き出しは、知らない項目の種類として拒む（5.4節）。

試験は `tests/Zero.Api.Tests/TenantExport/Issue612InsuranceExportTests.cs`（受入テスト PR #645、qa）と、実装で足した `Issue612InsuranceExportImplementationTests.cs`（組合せ番号の対応の細工・古い版の知らせ・組の中身の全列の往復）。共通の場面（`TenantExportTestBase.SeedScenarioAsync`、7.3節）にも、1人の患者に直した版・確かめ終わり・確かめを持つ主保険を足した（4表がすべての列の比較と目録の網羅の試験に入るため。`insurance.md` 8.3）。古い版の試験は `Issue345FormatVersionTests.MakeVersion12` で保険のファイルを除いてから版を下げる。

## 20. 検査の指示・検査のセット・検査結果を範囲に足す（#733。M3-25）

#733 の着手前の設計。#728（整合性の点検）で、検査の指示（#532）と検査結果（#533）の表が目録の `scope.excluded` の `orders_lab` のまま、範囲に入れるチケットがないことが分かり、ROADMAP の M3 の終了条件（「M3 で増えたデータの種類が #274 の実演の範囲に入っている」）に合わせて #733 を作った。土台は ADR-0028（形と範囲。範囲はマイルストーンの区切りで版を上げて広げる）、ADR-0039（マスタを書き出さず、出典と版で参照する）、ADR-0042（検査の指示を Orders に置く）、ADR-0045（検査結果を Orders に置く）、`docs/specs/lab-orders-and-nutrition-requests.md`（5節のデータモデル、13節）、`docs/specs/lab-results-import.md`（5節のデータモデル、11節）。危険事象は HZ-308（検査の行を実装の PR で `hazards.md` に足す）、HZ-309・HZ-310（検査マスタ）、HZ-302、HZ-305。この節は、1〜19節の決まり（2.2 の ID を保つ、3.2 の書き方、3.3 の確かめ、5.4 の版の決まり、6.2 の1つのトランザクション、10節の失敗の扱い）と、15節・16節の決まり（マスタの目録と参照、15.7 の手順4b の読み込み、拒む理由の出し方、確かめを行単位のセキュリティの内側で引く）をそのまま当て、検査に固有のことだけを書く。

### 20.1 目的と利用場面

| 場面 | 守ること |
| --- | --- |
| 引っ越し・復元の演習で、検査の指示と結果を持つ医療機関を取り込む | 指示（下書き・確定した版・取消）、セット、検査会社、取り込みの記録、報告と値、結び付けとその取消、拒んだ取り込みの記録が欠けずに移る。取り込み先の一覧（受付の検査の指示の一覧、受付一覧の「本日の検査あり」（`labDueCount`）、看護師の本日の検査、照合できなかった一覧と件数、指示の「結果あり」）が元と同じに見える。値の届いた文字・数・単位・基準範囲・検査会社の印が1字も変わらない |
| 取り込み先で続けて使う | 取り込んだ下書きを書き手が確定・破棄できる。照合できなかった報告を手で結び付けられ、番号が続く。元で取り込んだのと同じファイルを取り込み先でもう一度取り込むと、同じファイルとして扱われる（`file_sha256` の一意。二重に入らない） |
| 細工・不具合で、指示・結果・結び付けが別の患者・別の受付・別の指示・別の医療機関を指す書き出し | 何も書かずに止め、ファイル・行の番号・項目・規則の符号を出す（HZ-308） |
| 検査が範囲の外だった書き出し（形の版13以下） | 拒まずに検査0件で入れ、「検査の指示・結果は書き出しにない」を知らせる |

### 20.2 比べた案と選んだもの

**設計を書く場所**：この節に書く（15節〜19節と同じ）。書き出しの形（5節）は公開の形の正本で、項目の種類・拒む規則の符号を1つの文書で引けるようにする。`lab-orders-and-nutrition-requests.md` 13節と `lab-results-import.md` 11節は、この節を指すだけにする。新しい ADR は要らない（ADR-0028 の範囲の広げ方、ADR-0039 のマスタの参照、ADR-0045 の結果の置き場所に従い、判断はこの節の中で閉じる）。

**M3-05（#534）との順序**（検査結果の版2以降と医師の確認の表を、どちらが先に入れるか）

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | #733 を先にする（#534 を待たない）。今ある15の表（指示とセットの8、結果の7）を形の版14で範囲に入れる。#534 から後のチケットが検査の表・列を足す・変えるときは、そのチケットの PR が同じ PR で書き出しに足し、形の版を上げる（`orders_lab` を範囲の外に戻さない） | #534 は着手前（設計と画面の流れが先）で、M3-06・M3-07・検査の指示の訂正も検査の表を足す。どこまで待っても「最後の1回」にならない。版を2回上げる費用は小さい（5.4 の「足すだけの変更も上げる」と「古い版は0件として読む」の形が決まっている）。新しい表を作る PR が振り分けを足す決まり（4.2 の最後の段落、#597）があり、足し忘れれば目録の試験が表の名前を挙げて落ちる |
| B | #534 の後に、版を足した結果と一緒に1回で入れる | 待つ間、M3 の終了条件の確かめが最後に寄り、#728 が心配した「M3 の終わりまで気づかれない」形が残る。#534 の後にも M3-06・M3-07 が表を足すので、1回にはならない |
| C | #534 の PR に含める | リスクAの PR に、確認の状態の規則と書き出しの形という2つの長く残る約束が混ざり、レビューが重くなる |

A に伴う決まり：

- #733 の実装の時点で main にある `orders.lab_*` と検査結果の表は、すべて範囲に入れる（#534 などが先に取り込まれていれば、その表・列も含める。目録の試験がそれを強いる）。栄養指導の依頼（#537）の表が、範囲の外のまま #733 より先に main に入っていたら、それも #733 で一緒に入れる（`lab-orders-and-nutrition-requests.md` 13節が範囲に入れると決めている）。
- #733 の後に検査の表を作る・列を足す PR（#534 の確認の表と結果の版2以降、M3-07 の対応、検査の指示の訂正、#537 の栄養指導の依頼の表）は、その PR で 4.2 の表・この節の項目の種類・取り込みの確かめを足し、形の版を上げる。`excluded` に新しい区分を作って逃がさない（`lab-orders-and-nutrition-requests.md` 13節が依頼の表も範囲に入れると決めている）。
- 取り込みの確かめは、#534 で結果の版2以降ができても書き直さずに済む形にする：値の版は「同じ報告・同じ項目で1から欠けずに続く」を確かめる（20.5 の (R)）。今は DB の `CHECK (version_number = 1)` が版1だけにしているが、取り込みの規則は版1に決め打ちしない。#534 は、版2以降を入れた取り込みの記録（`importId`）と版の前後の確かめを足す。

**検査会社（`lab_result_source`）の扱い**

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 書き出す（全部の列、ID を保つ）。取り込み先の医療機関は取り込みで作る（6.2節の3）ので、取り込み先に検査会社は常になく、書き出しの行からそのまま作る | `lab-results-import.md` 11節の「取り込み先にない検査会社は、書き出しの `lab_result_source` から作る」は、いつもこの場合になる。報告・取り込みが指す検査会社の ID が変わらない（2.2） |
| B | マスタと同じく参照だけにする（ADR-0039） | 検査会社は医療機関の管理者が画面で作る設定で、配る元（埋め込みの目録）がない。参照だけでは取り込み先で作れず、報告・取り込みの指す先がなくなる。ADR-0039 は配られるマスタの話で、医療機関の設定には当てない（検査のセット・会計連携の設定と同じく書き出す） |
| C | 符号で、取り込み先の検査会社に付け替える | 付け替える先がいつもない。ID を保つ（2.2）を崩す |

`format` は取り込み先の ZERO が知っている形式に限る（DB の CHECK。今は `zero-fictional-v1`）。知らない形式は `value.invalid`。過去の結果を読むのに形式の読み方は要らないが、取り込み先で同じ検査会社から取り込みを続けるので、読めない形式の検査会社を有効のまま入れない。

**検査マスタ（`orders.lab_test`）**：行は書き出さない（ADR-0039。`notExported` の `order_masters`）。版の参照は、版7から種類を問わず `orders.master_reference` に書いているので、#532 で足した `kind = 'lab'` の版も既に書き出しに入り、取り込みの手順4b で読み込まれている（実装の PR で試験で確かめる。20.9 の2）。指示の行は、処方の行と同じく版の ID を出典と版の文字で書く。検査のセットの項目は符号だけで版を指さない（`lab-orders-and-nutrition-requests.md` 3.4）ので、取り込み先の版に符号がなくても取り込める（13節のとおり。読むときに `availability` の印が付く）。

**拒んだ取り込みの記録（`lab_result_import_rejection`）**：書き出す。監査の行（記録庫として書き出す）がこの行を対象として指すので、外すと記録庫から拒否の理由をたどれなくなる。

**取り込みの元のファイル名（`lab_result_import.file_name`）**：書き出す。患者の名前を含みうるが、書き出しは患者の情報そのものを含み、守りは12節の4と同じ。取り込みの出力・ログには値を出さない（10節）。

**入れる順**（DB のトリガーが、元の操作の順にしか通さない）

1. セット → セットの項目。
2. 指示ごとに、指示 → 中身 → 行 → 版 → 下書き（行は中身を下書き・版が指す前に入れる。指された中身に行を足すとトリガー `lab_order_content_sealed` が `ZR003` で拒む。下書きの UPDATE は使わず、最後の状態の行をそのまま INSERT する。15.2 の処方と同じ）。
   版を全部入れた後に、依頼番号（小さい順）→ 連番（#1629。37節）。
3. 検査会社 → 取り込み → 報告 → 値 → 報告ごとに番号の順で「結び付け n → その取消 → 結び付け n+1」（`lab_result_link_guard` は n-1 の取消がなければ n を拒み、`lab_result_unlink_guard` は後の番号のある結び付けの取消を拒む）→ 拒んだ取り込み。
4. 最後に指示の取消。結び付けは、取消のない・確定した版のある指示にだけ作れ（`lab_result_link_guard`）、取消は生きている結び付けがあると拒まれる（`lab_order_cancellation_no_live_results`）。元の DB でこの順に起きているので、取消を最後に入れれば正しい書き出しはいつも通る。

### 20.3 モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Modules.Orders` | 15の項目の種類（20.4）の書き出しと取り込み。今の Orders の部分（`OrdersPortableSection`）に足す（別の部分にしない。マスタの参照の確かめを処方・病名・検査で1か所にし、部分の呼ぶ順を変えない。16.2 と同じ理由）。20.5 の確かめ。結び付けの照らし直し（20.5 の (L)）は、通常の照合と同じ1か所の規則（`LabResultMatching`）を使う。そのために `LabResultMatching` の自動の照合を、6.2 の表の区切りのとおり3つの関数に分ける：「番号の照らし（6.2 の1〜7）」「状態の照らし（6.2 の8・9。指示が確定しているか、取り消されていないか）」「本人と検体の照らし（6.2 の10・11）」。番号の照らしと本人と検体の照らしは、指示・報告・患者の版の、後から変わらない値だけを見る（この2つを合わせて「識別の照らし」と呼ぶ）。通常の照合（`Auto`）は3つを 6.2 の表の順（1〜7 → 8・9 → 10・11）に呼び、最初に当たった理由を返す（返す理由の符号を今と変えない。8・9 と 10・11 の両方に当たる報告、例えば取り消された指示を指し生年月日も違う報告は、今と同じ `order-cancelled`）。識別の照らしを1つの関数にして先に呼ぶと、この報告が `demographics-mismatch` になり表の順が崩れるので、1つにしない（PR #734 のコードの確かめの推奨1）。取り込みは番号の照らしと本人と検体の照らしだけを、結び付けの `demographicsVersion` の版に対して呼ぶ（どちらかに当たれば `orders.lab_result_auto_link_mismatch`。取り込みは理由の符号を出さないので、2つの呼ぶ順は結果を変えない）。手の結び付けの違いの判定（`Differences`）は今のまま、通常の結び付けと取り込みが共有する |
| `Zero.LabResultFiles` | 結果のファイルの欄の決まり（`lab-results-import.md` 4.1 の欄の中の文字の決まりと、4.3 の欄ごとの長さ・書式。日付の「取り込む日以前」は除く）と、数の書式の確かめ・`numeric` への変換を、今は読み取り（`LabResultFileReader`）の非公開の関数にしているのを公開の関数にする。読み取りと書き出しの取り込み（20.4 の値の数、20.5 の (V)）が同じ関数を呼ぶ（決まりと変換を2つ書かない）。部品はファイルを読むだけで DB に触れない（`lab-results-import.md` 3.2）ことは変えない |
| `Zero.Modules.Patients` | 今の `IPortablePatientCheck` に、（患者、基本情報の版の番号）ごとの照合の情報（患者番号・カナ・生年月日・性別。今の `PatientMatchIdentity` と同じ形）を返す読みを足す（20.5 の (L)。今の `IPatientIdentityMatching` は今の版しか返さない）。行単位のセキュリティの内側で引き、見えない患者・版は返さない |
| `Zero.Modules.Reception`・`Access` | 今の口（`IPortableEncounterCheck`、`IPortableStaffCheck`）をそのまま使う |
| `Zero.Kernel`（`PortableFiles`） | 今の形の版と読める版の一覧に版14を足す（実装の時点の main の版の次） |
| `Zero.Api`（運用者の手順） | 目録の `scope.excluded` から `orders_lab` を外す（20.6） |

ほかのモジュールは検査の行を参照していない（会計連携が検査を送るのは M3-14、記録への引用は M3-06）。参照を足すチケットが、その確かめを足す。

### 20.4 表ごとの割り当てと項目の種類

医療機関ID（`tenant_id`）は各行に書かない（2.2節）。項目の名前は列の名前を lowerCamelCase にしたもの。書き方は 3.2節（日時は UTC・マイクロ秒の6桁、bytea は小文字の16進）と 14.4・15.4 のとおり。基準範囲の `numeric(15,6)` の値（`referenceLow`・`referenceHigh`）は小数点以下6桁の10進の文字列で書く（JSON の数は受けない。値の桁がずれる誤り（`lab-results-import.md` 12節）を書き出しの経路で起こさない）。

**値の数（`value_numeric`）は書き出さない**（PR #734 の臨床安全のレビューの必須1。HZ-529）。数は届いた文字（`value_text`）から一意に決まる写しで、`lab-results-import.md` 5.3 は、文字から数への変換を部品（`Zero.LabResultFiles`）の1か所に限ることで、桁のずれ（`7.40` を 74.0 と読む、など）を防いでいる。書き出しに数を書いて取り込みでそのまま入れると、数が部品の変換を通らずに DB に入る2つ目の入口になり、書き出す側の不具合や細工で文字と数が食い違った行（`valueText = "7.40"` に数 74）が、DB の CHECK（種類と NULL の組）も通って入る。取り込み先では、文字を出す画面と数を使う読み（M3-05 の推移、基準範囲との比べ）が別の値を見る。比べた案：

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A | 数を書き出し、取り込みで「`valueText` を部品の変換に通した数が `valueNumeric` と同じ」を確かめる | 食い違いは止まる。ただ同じ事実を2か所に書き、食い違いの扱い（符号・試験）が要るだけになる |
| B（採用） | 数を書き出さない。取り込みで、値の種類が `numeric` の行は `valueText` を部品の数の変換（`lab-results-import.md` 4.3 の14 の書式の確かめと `numeric` への変換。読み取りと同じ1か所の関数）に通して `value_numeric` を作る。`text` の行は NULL | 写しの列を書かない決まり（`content_complete`、16.4 の `supersedes_version_number`）と同じ。文字と数が食い違う行は、書き出しの形の上で作れない。数の変換の入口は部品の1か所のまま |

B に伴う決まり：値の種類が `numeric` の行の `valueText` が 4.3 の14 の数の書式に通らなければ `value.invalid`（20.5 の (V)。書式に通らない文字から数を作らない）。`valueNumeric` の項目を持つ行は、知らない項目として拒む（5.4 の決まりのとおり）。基準範囲の下限・上限は元の文字を持たない（`lab-results-import.md` 5.3。ファイルの文字は保存しない）ので、この形にできず、数のまま書く（照らせないことは 20.5 の「確かめないもの」）。部品の数の変換は、読み取り（`LabResultFileReader`）の中の非公開の関数なので、#733 の実装で部品の公開の関数にし、読み取りと取り込みが同じ関数を呼ぶ（変換を2つ書かない）。

| スキーマ.表 | 項目の種類（ファイルは `orders/<名前>.ndjson`） | 書かない列・書き方 | 並べ方 |
| --- | --- | --- | --- |
| `orders.lab_test` | 書き出さない | マスタの行。版は `orders.master_reference` の `kind = 'lab'` の行 | |
| `orders.lab_set` | `orders.lab_set` | | `id` |
| `orders.lab_set_item` | `orders.lab_set_item` | | `setId`・`itemNo` |
| `orders.lab_order` | `orders.lab_order` | | `id` |
| `orders.lab_order_content` | `orders.lab_order_content` | 下書き・版から指されていない、途中の保存の中身も書き出す | `id` |
| `orders.lab_order_item` | `orders.lab_order_item` | `content_complete` は書かない（中身の `complete` の写し。取り込みで中身から入れ、複合の外部キーで一致を DB が確かめる）。`test_release_id` は `testMasterSource`・`testMasterVersion` で書く | `contentId`・`itemNo` |
| `orders.lab_order_draft` | `orders.lab_order_draft` | | `labOrderId`・`versionNumber` |
| `orders.lab_order_version` | `orders.lab_order_version` | `content_complete` は書かない（CHECK で常に真。取り込みで中身から入れる） | `labOrderId`・`versionNumber` |
| `orders.lab_order_cancellation` | `orders.lab_order_cancellation` | | `labOrderId` |
| `orders.lab_result_source` | `orders.lab_result_source` | | `id` |
| `orders.lab_result_import` | `orders.lab_result_import` | | `id` |
| `orders.lab_report` | `orders.lab_report` | | `id` |
| `orders.lab_result` | `orders.lab_result` | `value_numeric` は書かない（届いた文字の写し。取り込みで `valueText` から部品の変換で作る。上の段落） | `reportId`・`itemCode`・`versionNumber` |
| `orders.lab_result_link` | `orders.lab_result_link` | | `reportId`・`linkNo` |
| `orders.lab_result_unlink` | `orders.lab_result_unlink` | | `linkId` |
| `orders.lab_result_import_rejection` | `orders.lab_result_import_rejection` | | `id` |

作り直す表はない（今の確定版・報告の今の状態・指示の「結果あり」・`labDueCount` は照会で決まり、表に持たない）。

### 20.5 取り込みで確かめること

DB の制約が確かめることは DB に任せる（指示の子の行は指示の患者に、版の中身は同じ指示・同じ患者の完成した中身に、取消は同じ指示・同じ患者の版に、結び付けの指示は結び付けの患者の指示に、取消は結び付けの患者・報告に、複合の外部キーで縛ってある。`lab-orders-and-nutrition-requests.md` 5.4、`lab-results-import.md` 5節）。そのうえで次を確かめる。反したら取り込み全体を取り消す（10節）。受入条件が名指しする取り違えの経路（患者・受付・指示）は、DB が守るものでもアプリで先に確かめて規則の符号を出す（DB の例外は制約の名前しか出ない。16.5 と同じ）。

**(M) マスタの参照**（何かを書く前。`ValidateAsync`。15.5 の (M) に足す）

| 確かめること | 規則の符号 |
| --- | --- |
| 指示の行の (`testMasterSource`, `testMasterVersion`) が、`orders.master_reference` の `kind = 'lab'` の行にある | `reference.missing` |

参照の行そのものの確かめ（目録にある、要約値と公開日が同じ、今の版がちょうど1つ）は 15.5 の (M) のまま種類 `lab` にも当てる。目録にない版は `orders.master_release_unavailable` で何も書かずに止める（HZ-310）。

**(V) 値の形**（行を読むときに確かめる。PR #734 のセキュリティのレビューの必須1）

DB の CHECK は文字の値の長さしか見ない（`ck_lab_report_subject_name`・`ck_lab_result_item_name` など）。書き出しの取り込みの `PortableRow.Text` も文字の種類を見ない。ここで確かめないと、結果のファイルの境界（`lab-results-import.md` 4.1）で `field-invalid` になる値（向きを変える文字 `U+202E`、幅のない文字 `U+200B` など）が、書き出しを通せば入る。取り込み先の照合できなかった一覧と並べの画面（`lab-results-import.md` 7.3・7.4）で氏名を実際と違う並びに見せ、職員の手の結び付け（6.3）を誤らせて別の患者に結び付ける（HZ-308 の取り違えが取り込み先で起きる）。そこで、文字の値の項目ごとに、**その値が通常に入る入口と同じ検査**をかけ、通らなければ `value.invalid`（ファイル・行・項目を出し、値は出さない）にする。16.4 の病名の `diseaseName` と同じ決まり。

| 項目の種類 | 項目 | 通常の入口 | 取り込みの検査（入口と同じ関数を呼ぶ） |
| --- | --- | --- | --- |
| `orders.lab_report` | `accessionNo`・`orderRefText`・`patientNumberText`・`subjectName`・`subjectNameKana` | 結果のファイル（4.1・4.3 の2〜6） | 4.1 の欄の中の文字の決まり（コンマ・二重引用符・制御文字・Cf・Zl・Zp を拒む）と、4.3 の欄ごとの長さ・書式。ファイルで空の欄は null（`orderRefText`・`patientNumberText`・`subjectName`）なので、空の文字は拒む |
| `orders.lab_report` | `subjectBirthDate`・`collectedOn`・`reportedOn` | 同上（4.3 の7・9・10） | 生年月日が 1900-01-01 以降。**「取り込む日以前」は当てない**（取り込みの日が変わるため。前後の関係は DB の CHECK） |
| `orders.lab_result` | `itemCode`・`itemName`・`valueText`・`unit`・`referenceText` | 同上（4.3 の11〜15・18） | 4.1 の文字の決まりと 4.3 の長さ・書式。`valueText` は、値の種類が `numeric` なら 4.3 の14 の数の書式（20.4 の値の数を作る前に）、`text` なら1〜200文字 |
| `orders.lab_result` | `referenceLow`・`referenceHigh` | 同上（4.3 の16・17） | 小数点以下6桁の10進の文字列で、整数の部分が 4.3 の14 の範囲（9桁まで） |
| `orders.lab_result_import` | `fileName` | 取り込みの API（`lab-results-import.md` 5.2。`LabResultsEndpoints` の `IsValidFileName`） | 同じ関数：1〜255文字、制御文字・Cf・Zl・Zp なし |
| `orders.lab_result_import` | `senderBatchId` | 結果のファイル（4.2 の5） | 4.2 の5 の書式 |
| `orders.lab_set` | `name` | セットの API（`LabOrdersEndpoints`。前後の空白を除いて保存） | 同じ関数：前後の空白がない1〜50文字、制御文字なし |
| `orders.lab_result_source` | `name` | 検査会社の API（`LabResultsEndpoints` の `ReadSourceName`） | 同じ関数：空白だけでない1〜60文字、制御文字なし |
| `orders.lab_order_cancellation` | `reason` | 指示の取消の API（`LabOrdersEndpoints`） | 同じ関数：空白だけでない、500文字まで、改行・タブ・CR のほかの制御文字なし |
| `orders.lab_result_link`・`orders.lab_result_unlink` | `reason` | 結び付け・取消の API（`LabResultsEndpoints` の `ReadReason`） | 同じ関数（結び付けの `reason` は null を許す。あれば全角の空白を含めて空白だけでない） |

- 実装は、入口の検査をそれぞれ1つの関数にして（結果のファイルの欄は 20.3 の部品の公開の関数、API の名前・理由は Orders の中の関数）、入口と取り込みが同じ関数を呼ぶ。取り込みのためだけに厳しい検査を足さない：入口が通す値を取り込みで拒むと、正しい書き出しを拒み、引っ越し・復元が止まる（HZ-310。16.4 の `correctionReason` と同じ理由。lessons「バックエンドとDB」の、システム自身が作った値を同じ検証が拒まないかの教訓）。往復の試験（20.9 の1）に、入口の境界の値（50文字のセットの名前、500文字の改行を含む理由、半角カナ・全角の空白を含む氏名）を置く。
- セット・検査会社の名前と理由は、今の API が制御文字（Cc）だけを拒み、向きを変える文字（Cf）を拒まない。取り込みもそれに合わせる（上のとおり、入口より厳しくしない）。API の側で Cf も拒むようにするかは別のチケットで決める（20.10 の5）。拒否の記録（`lab_result_import_rejection`）の `code`・`fieldName`・`accessionNo` は ASCII の書式の CHECK が DB にあり、足す検査はない。

**(A) モジュールをまたぐ参照の実在と組み合わせ**

| 項目の種類 | 参照 | 確かめること | 使う口 | 規則の符号 |
| --- | --- | --- | --- | --- |
| `orders.lab_order` | (`encounterId`, `patientId`) | 受付が実在し、受付の患者が `patientId` と同じ。`serviceDate` が受付の診療日と同じ（作成のときの写し） | Reception（`IPortableEncounterCheck`） | 受付がない・別の医療機関の受付は `reference.missing`、患者が違えば `reference.patient_mismatch`、診療日が違えば `orders.lab_order_service_date_mismatch` |
| `orders.lab_order_version` | (`patientId`, `patientDemographicsVersion`) | その患者の基本情報の版が実在し、その版の `recordedAt` が `finalizedAt` 以前 | Patients（`CheckDemographicsAsync`） | 版がない・別の患者の版は `reference.missing`、時刻の前後は `orders.demographics_after_finalized` |
| `orders.lab_result_link` | `patientId` と (`patientId`, `demographicsVersion`) | 患者が実在し、基本情報の版がその患者の版として実在する。版の `recordedAt` と `linkedAt` の前後は確かめない（下の「確かめないもの」の4つ目） | Patients | `reference.missing` |
| 各行の職員（指示の `author`、中身の `createdBy`、下書きの `discardedBy`、版の `finalizedBy`、取消の `cancelledBy`、セット・検査会社の `updatedBy`、取り込みの `importedBy`、結び付けの `reviewerStaffId`・`linkedBy`、取消の `unlinkedBy`、拒否の `rejectedBy`） | `StaffId` | 職員が実在する | Access | `reference.missing`（別の医療機関の職員も、見えないのでこれになる） |
| `orders.lab_order_item` の `testCode` | 取り込み先に 4b で読み込んだマスタの行 | 指す版の中に、その符号の行がある | Orders の中 | `reference.missing` |

**(O) 検査の指示の下書き・版・取消**（処方の 15.5 の (B) と #540 の確かめを、検査の指示に当てる。検査の指示には訂正がない（`CHECK (version_number = 1)`）ので、訂正の下書き・版の鎖の行は当てない）

| 通常の書き込みの判断 | 取り込みで |
| --- | --- |
| 作成・保存・確定・破棄・取消は、その時点で `order.confirm`（医師だけ）を持つ職員 | 時点の職種で確かめる（`role.not_held_at_time`。指示は `createdAt` の `author`、中身は `createdAt` の `createdBy`、版は `finalizedAt` の `finalizedBy`、下書きの破棄は `discardedAt` の `discardedBy`、取消は `cancelledAt` の `cancelledBy`） |
| 中身を書くのは指示の作成者だけ。下書きを破棄できるのは下書きの作成者だけ（`DiscardAsync` の `not-draft-author`。下書きの `author` は外部キーで指示の作成者）。版・取消の書き手は DB の CHECK で作成者だが、下書きの `discarded_by` を縛る制約は DB にない | 確かめる（`orders.writer_not_author`）：中身の `createdBy` と下書きの `discardedBy` が、指示の `author` と同じ（15.5 の (B) の処方の下書きの `discardedBy` と同じ） |
| 取り消した受付で指示を作れず、生きている指示のある受付は取り消せない（6.2 の3・6.5） | 確かめる（`orders.lab_order_on_cancelled_encounter`）：受付が取消なら、その受付の指示はすべて、取消があるか、版がなく下書きを破棄した指示 |
| 診察終了の後の受付に、開いた下書きはない（6.5。処方メモ 3.3 の不変条件） | 確かめる（`orders.open_draft_on_finished_encounter`。処方と同じ符号） |
| 版は下書きを確定して作る。版の中身は下書きの最後の中身 | 確かめる（`orders.version_without_draft`・`orders.version_differs_from_draft`。処方と同じ） |
| 行の名前は、選んだときのマスタの名前の写し | 確かめる（`orders.lab_test_name_mismatch`。`testName`）：取り込み先に読み込んだ同じ版の検査の行の名前と同じ |
| 確定した版の行の検査は、その版の中で使える | 時刻によらない部分だけを確かめる（`orders.finalized_line_unavailable`。`testCode`。処方と同じ理由で、選んだ時点に今の版だったかは確かめない） |
| 取消は今の確定版を指し、取消の後に版がない | 確かめる（`orders.cancellation_not_latest`。処方と同じ） |
| 時刻の前後：中身・版・取消は指示の後。版は中身の後。下書きの破棄は最後の保存の後 | 確かめる（`orders.time_out_of_order`。15.5 の (B) と同じ扱い）：破棄の `discardedAt` は下書きの `lastDraftedAt` 以後（破棄は保存と別のトランザクションの `now()` で、15.5 の (B) の処方と同じ規則） |
| 中身の `complete` は「行が1つ以上、`timing`・`destination` がある」 | 確かめる（`orders.content_complete_mismatch`。処方と同じ） |
| `scheduledOn` は指示の診療日より後（DB の CHECK）。`same_day`・`next_visit` の判定は照会で決まる | DB に任せる |
| 検査のセットを書くのは、その時点で `settings.update` を持つ職員（`LabOrdersEndpoints` の `SettingsUpdate` の口。検査会社と同じ口） | 時点の職種で確かめる（`role.not_held_at_time`。セットの `updatedAt` の `updatedBy`。(R) の検査会社の `updatedBy` と同じ扱い） |

**(R) 検査結果の取り込みの記録・報告・値**

| 確かめること | 規則の符号 |
| --- | --- |
| 報告・値の `sourceId`・`importId`・`reportId` が書き出しの中の行 | `reference.missing` |
| 報告の `sourceId` が、報告を最初に入れた取り込みの `sourceId` と同じ | `orders.lab_report_source_mismatch` |
| 版1の値の `importId` が、報告の `importId` と同じ（版1は報告と同じ取り込みで入る） | `orders.lab_result_import_mismatch` |
| 値の版は、同じ報告・同じ項目で1から欠けずに続く（今は DB の CHECK で版1だけ。#534 の後も書き直さずに済む形。20.2） | `orders.lab_result_version_sequence_broken` |
| 取り込みの件数が報告と合う：`newReportCount` ＝ その取り込みを `importId` に持つ報告の数、`linkedCount`・`unmatchedCount` ＝ そのうち `initialOutcome` が `linked`・`unmatched` の数（足し算の CHECK は DB にあるが、他の表を数えられない） | `orders.lab_result_import_count_mismatch` |
| 取り込みの職員は、`importedAt` の時点で `lab_result.import` の操作を持つ。検査会社の `updatedBy` は `updatedAt` の時点で `settings.update` を持つ。拒否の `rejectedBy` は `rejectedAt` の時点で `lab_result.import` を持つ | `role.not_held_at_time` |

**(L) 結び付けとその取消**（受入条件「検査結果が別の患者・別の指示に結び付かない」。HZ-308）

| 確かめること | 規則の符号 |
| --- | --- |
| 結び付けの `labOrderId` があれば、書き出しの中の指示で、指示の患者が結び付けの `patientId` と同じ（DB の複合の外部キーでも止まる） | `reference.missing`、`reference.patient_mismatch` |
| 結び付けの番号は報告ごとに1から欠けずに続き、番号の最も大きいもの以外の結び付けには、すべて取消がある（DB のトリガーでも止まる） | `orders.lab_result_link_sequence_broken` |
| 取消の `reportId`・`patientId` が、指す結び付けの報告・患者と同じ（DB の複合の外部キーでも止まる） | `reference.patient_mismatch`（`patientId`）、`orders.lab_result_link_sequence_broken`（`reportId`） |
| 報告の `initialOutcome = 'linked'` なら、番号1の結び付けが `method = 'auto'` で、`linkedBy` が取り込みの `importedBy`、`linkedAt` が `importedAt` と同じ。`unmatched` なら、番号1の結び付けがあっても `manual` | `orders.lab_result_initial_outcome_mismatch` |
| 自動の結び付けは、報告の照合の材料と、`lab-results-import.md` 6.2 の識別の照らし（`LabResultMatching` の、状態を見ない部分。20.3）で合う。比べるのは次の4つだけ：報告の `orderRefText` が空でなく `LabOrderId` の書式で、結び付けの `labOrderId` と同じ（6.2 の1・2・5）。`patientNumberText` が空でなく患者番号の書式・検査用の数字に通り、結び付けの患者の患者番号と同じ（3・4・6・7）。報告の生年月日・性別が、結び付けの `demographicsVersion` の版（今の版ではない）の生年月日と同じで、性別が 6.2 の性別の対応で同じ（10）。報告の `collectedOn` が、結び付けの指示の `serviceDate` 以後（11）。指示の識別子は、指示の ID のほかに依頼番号でも届き、同じ部品（`LabFileOrderRef.Read`）で指示に直す（#1629。37節）。**カナは、依頼番号で返った報告だけ比べる**（`specimen-collection.md` 4.4.2）。指示の ID で返った報告では比べない（6.2 は表記の揺れのため自動の照合にカナを使わず、自動の結び付けの「違いなし」はカナを比べた結果ではない）。6.2 の8・9（指示が確定していない・取り消された）は使わない（指示の状態で決まり、結び付けの後に変わる。下の「確かめないもの」の1つ目）。比べる値はどれも後から変わらない（報告・指示は追記だけの表、患者番号は書き換えない、基本情報は版の番号で指す） | `orders.lab_result_auto_link_mismatch` |
| 手の結び付けで、`lab-results-import.md` 6.3 の6 の違いの判定（`LabResultMatching.Differences`。患者番号・指示の識別子・生年月日・性別・カナ・採取日の6つの欄）を、結び付けの `demographicsVersion` の版と、結び付けの指示（あれば。その ID と `serviceDate`。なければ採取日は比べない）に対して計算し直すと違いがあるのに `identityDiffer = false` の行はない。**採取日（`collectedOn`）も含める**：6.3 の6 で採取日が指示の診療日より前なら違いに数え、理由がなければ 400 `link-reason-required` で止める規則で（画面の印だけではない）、外すと、指示より前に採った検体を理由なしで指示に結び付けた細工（HZ-525 の「本日の検査あり」が消える形）を通す。比べる値はどれも後から変わらない（上の行と同じ）。違いを隠して理由なしで別人・別の指示に結び付けた細工を止める。逆向き（違いがないのに `true`）は、理由が残るので拒まない（規則の細部を変えたときに正しい行を拒まないため） | `orders.lab_result_identity_differ_mismatch` |
| 指示のある結び付けの `reviewerStaffId` は、指示の作成者（`author`） | `orders.lab_result_reviewer_mismatch` |
| 指示のない結び付けの `reviewerStaffId` は、`linkedAt` の時点で `order.confirm`（医師）を持つ。手の結び付け・取消の職員は、その時点で `lab_result.import` を持つ | `role.not_held_at_time` |
| 取消した指示に、生きている結び付けがない（DB のトリガーでも止まる） | `orders.lab_order_cancelled_with_results` |

確かめないもの（理由）：

- 自動の照合の状態の照らし（6.2 の8・9。指示が確定していない・取り消された）：結び付けた時点の指示の状態で決まり、後から変わる。自動で結び付いた報告を手で取り消し（6.4）、その後に指示を取り消すのは正しい操作の順で、取り込み先の今の状態で計算し直すと規則9 `order-cancelled` に当たり、正しい書き出しを拒む。結び付けた時点で指示が確定していて取り消されていなかったことは、入れる順（指示の取消を最後に入れる。20.2）と DB のトリガー（取消した・確定していない指示に結び付けない）で守る。6.2 の10・11 は後から変わらない値どうしの比べなので、上の (L) で照らす。
- 自動の照合の「前に結び付けを取り消した検体の送り直し」（6.2 の12、`lab-results-import.md` 6.2.1。#1133）：取り消しは後から増える。送り直しの報告が先に自動で結び付き、その後に前の報告の結び付けを取り消すのは正しい操作の順で、取り込みで照らすと正しい書き出しを拒む。12を足す前に自動で結び付いた報告も同じ。`unmatchedReason` の許す値に `previously-unlinked` を足しただけで、形の版は上げていない（17.11 と同じ扱い）。
- 指示の ID で返った報告の、自動の結び付けのカナ：6.2 の自動の照合は、ID で返った報告にはカナを使わない（依頼番号で返った報告では使い、取り込みでも照らす。37節）。結果のファイルのカナが患者のカナと表記だけ違う（全角と半角、空白の有無など）報告が自動で結び付くのは正しい動きで、拒まない。
- 結び付け・その取消と、指示の確定・取消の時刻の前後：どれも別のトランザクションの開始の時刻（DB の `now()`）どうしで、正しく並んだ操作でも前後が逆に記録されうる（3.3節の (B)、16.5 の受付の状態の行と同じ理由）。順序は、番号の続き方（上の表）と DB のトリガー（取消した・確定していない指示に結び付けない、結果の付いた指示を取り消さない）で守る。
- 結び付けの基本情報の版の `recordedAt` と `linkedAt` の前後（(A) の結び付けの行）：同じく別のトランザクションの時刻どうしで、正しい操作でも逆に記録されうる。取り込み（6.1）は取り込みの勧告ロックを取った後に、患者の行をロックせずに今の版を読む（`LabResultsEndpoints.cs` の `LockImportsAsync` の後の `FindByNumbersAsync`）ので、取り込みが始まった後（ロックを待つ間など）に基本情報の直しがコミットされると、取り込みは新しい版を読み、`linkedAt`（取り込みのトランザクションの開始の時刻）が版の `recordedAt` より前になる。手の結び付けも同じ形。この前後を確かめると正しい書き出しを拒むので確かめず、版の実在と患者の一致（別の患者の版を指さない。HZ-308）だけを確かめる。比べた版の中身は上の (L) の照らし直しで確かめる。検査の指示の版の `orders.demographics_after_finalized`（(A) の2行目）は、処方・病名・記録の版と同じ符号・同じ規則のままにする（同じ形の時刻の比べが処方・病名・記録の版にもあり、扱いを1つに決めるのは別の変更。20.10 の4）。
- セットの項目の符号が、取り込み先の今の版にあること（13節。読むときの `availability` の印）。
- つじつまを合わせた書き換え：照合の材料（報告の指示の識別子・患者番号・生年月日・採取日）と結び付けの患者・指示・基本情報の版を、そろえて別の患者に書き換えた書き出しは、(L) の照らし直しを通る（照らし直しは書き出しの中の値どうしの食い違いしか見つけられない）。守れるのは署名（12節の4。本番前）。HZ-308 の検査の行の「まだ確かめていないこと」に載せた（PR #734 のセキュリティの推奨1）。
- 基準範囲の下限・上限（`referenceLow`・`referenceHigh`）が、届いた文字の値と同じこと：元の文字を保存していない（`lab-results-import.md` 5.3）ので、照らす相手がない。形（(V)）と下限 ≤ 上限（DB の CHECK）だけを確かめる。書き換えの守りは署名（12節の4。本番前）。値の数（`value_numeric`）は書き出さずに文字から作る（20.4）ので、この限界は基準範囲だけに残る。

**確かめる順**（同じ行が2つの規則に当たるとき、どちらの符号を出すかを決める）：(M) → (V)（行を読むとき） → (A)（ファイルの順：セット → 指示 → 中身 → 行 → 下書き → 版 → 取消 → 検査会社 → 取り込み → 報告 → 値 → 結び付け → 取消 → 拒否）→ 時点の職種（同じ順）→ (O) → (R) → (L)。職員の実在が時点の職種より先、受付と患者の組が取消の受付より先、結び付けの指示と患者の組（(L) の1行目）が照合の材料（(L) の5行目）より先になる。

### 20.6 形の版と目録

- 形の版を1つ上げて **14** にする（実装の時点の main の版が13のとき。先に別の変更が版を上げていれば、その次）。実装（#733 の PR）の時点で main は版15（#530 が14、#548 が15）だったので、**16** にした。以下の「版13以下」は「版15以下」と読む。読める版の一覧に足す。検査の15の項目の種類は、この版から（`PortableItemType.SinceFormatVersion`）。古い版を名乗りながら検査のファイルを持つ書き出しは、知らない項目の種類として拒む（何も書かない）。
- 目録：`scope.excluded` から `orders_lab` を外す。`scope.included`・`notExported` は変えない（`orders`・`order_masters` は版7から）。`externalReferences` は空のまま（検査の行を指す範囲の外の参照はない）。
- 5.4節の版の履歴に版14を足す。
- 古い版の書き出しの取り込み：版13以下は検査を0件として読み、知らせ `orders.lab_not_in_export`（「検査の指示・結果は書き出しにない」。件数なし）をいつも出す（古い目録からは元に検査があったかは分からない。`patients.insurance_not_in_export` と同じ考え方）。版6以下の `orders.not_in_export` の文は変えない。

### 20.7 取り込みの流れ（15.7 に足す）

- 手順1〜3：Orders の `ValidateAsync` が (M) の検査の行を確かめる（医療機関を作る前に止まる）。
- 手順4b：変えない（版7から、`kind = 'lab'` の版も読み込み、今の版を書き出しのとおりにしている）。
- 手順5：Orders の取り込みが、病名の後に検査を 20.2 の入れる順で入れ、20.5 の (V)(A)(O)(R)(L) を確かめる順で確かめる。

### 20.8 失敗したときの扱い（10節・15.8 に足す）

| 場面 | 扱い |
| --- | --- |
| 20.5 の (M) に反した | 何も書かずに失敗（医療機関も作らない）。出力はファイル・行の番号・項目・規則の符号（出典・版の文字は出さない） |
| 20.5 の (V)(A)(O)(R)(L) に反した | トランザクションを取り消して失敗。どのファイルの何行目の、どの項目が、どの規則に反したかまでを出し、値（患者・氏名・検査の値・ファイル名・受付番号・ID）を出さない。DB の外部キー・トリガーで止まる前に、アプリの確かめで止める（出力に DB の例外が出ない） |
| 古い版（版13以下）の書き出し | 拒まずに入れ、20.6 の知らせを出す |

### 20.9 どう確かめるか

受入テストは qa が先に書く（リスクA）。試験は `tests/Zero.Api.Tests/TenantExport/Issue733LabExportTests.cs`。

1. 往復：共通の場面（`TenantExportTestBase.SeedScenarioAsync`、7.3節）に、検査のセット、下書き・確定・破棄・取消の指示、自動で結び付いた報告、照合できなかった報告、手で結び付けて取り消して結び付け直した報告（番号2）、指示のない結び付け、拒んだ取り込みを足す（15の表がすべての列の比較と目録の網羅の試験に入る）。取り込み先で、7.1節の (1) の表の比較が一致し、受付の検査の指示の一覧・`labDueCount`・本日の検査・照合できなかった一覧と件数・指示の「結果あり」の API の本文が元と同じ。古い版の試験は、版13の書き出しから検査のファイルを除いてから版を下げる。
2. 検査マスタの版：`kind = 'lab'` の版の参照が書き出しにあり、取り込み先で読み込まれ、指示の行が同じ (出典, 版) の行を指す。取り込み先の目録にない版を書いた書き出しは、何も書かずに止まる（HZ-310）。
3. 取り込み先で続ける：取り込んだ下書きを書き手が確定できる。照合できなかった報告を手で結び付けると番号が続く。元で取り込んだファイルをもう一度取り込むと、同じファイルとして扱われる。
4. 細工（HZ-308 の検査の行）：20.5 の (M)(V)(A)(O)(R)(L) の表の**行ごとに少なくとも1つ**の細工を置き、目当ての符号で拒まれ、取り込み先に何も残らないことを確かめる（同じ符号の行が複数あれば、行ごとに置く）。符号の一覧：`reference.missing`（検査マスタの版、受付、基本情報の版、職員、行の検査の符号、報告・値・結び付けの参照）、`orders.master_release_unavailable`、`reference.patient_mismatch`（指示と受付、結び付けと指示、取消と結び付け）、`orders.lab_order_service_date_mismatch`、`orders.demographics_after_finalized`、`value.invalid`（(V) の表の行ごと。少なくとも、照合できなかった報告の `subjectName`・`subjectNameKana` に `U+202E` を混ぜたもの、値の `itemName` に `U+200B` を混ぜたもの、値の種類が `numeric` で `valueText` が数の書式に通らないもの（`7,40`、全角の数字）、`fileName` に制御文字を混ぜたもの、指示の取消・結び付け・結び付けの取消の `reason` に制御文字（改行・タブ・CR でないもの）を混ぜたもの、セット・検査会社の `name` を51・61文字にしたもの）、`role.not_held_at_time`（指示・中身・版・下書きの破棄・取消・セット・検査会社・取り込み・拒否・指示のない結び付けの確認する医師・手の結び付け・結び付けの取消）、`orders.writer_not_author`（中身の `createdBy`、下書きの `discardedBy` を同じ医療機関の別の医師にしたもの）、`orders.lab_order_on_cancelled_encounter`、`orders.open_draft_on_finished_encounter`、`orders.version_without_draft`、`orders.version_differs_from_draft`、`orders.lab_test_name_mismatch`、`orders.finalized_line_unavailable`、`orders.cancellation_not_latest`、`orders.time_out_of_order`（下書きの `discardedAt` を `lastDraftedAt` より前にしたものを含む）、`orders.content_complete_mismatch`、`orders.lab_report_source_mismatch`、`orders.lab_result_import_mismatch`、`orders.lab_result_version_sequence_broken`、`orders.lab_result_import_count_mismatch`、`orders.lab_result_link_sequence_broken`、`orders.lab_result_initial_outcome_mismatch`、`orders.lab_result_auto_link_mismatch`、`orders.lab_result_identity_differ_mismatch`、`orders.lab_result_reviewer_mismatch`、`orders.lab_order_cancelled_with_results`。受入条件5が名指しするものは必ず入れる：指示の子の行の `patientId` をそろえて別の患者に書き換え、結び付けの指示を別の患者の指示に（患者もそろえて）付け替えた自動の結び付け（`orders.lab_result_auto_link_mismatch`）、生年月日を書き換えた自動の結び付け（同じ符号。比べた版と違う）、採取日を指示の診療日より前に書き換えた自動の結び付け（同じ符号。6.2 の11）、違いを隠した手の結び付け（`orders.lab_result_identity_differ_mismatch`。患者番号が違うのに `identityDiffer = false`、と、採取日が指示の診療日より前なのに `identityDiffer = false` の2つ）、取消した指示への生きている結び付け、番号の欠け、別の医療機関の患者・受付・職員・指示の ID。
   - 値の数（20.4。HZ-529）：値の行に `valueNumeric` の項目を足した書き出し（`valueText = "7.40"` に `"74.000000"` など）は、知らない項目として何も書かずに拒む。往復の場面に末尾の0のある値（`7.40`）・負の値・小数点以下6桁の値・整数9桁の値を置き、取り込み先の `value_numeric` が元と同じ（7.1節の (1) の表の比較に入る）で、`value_text` が1字も変わらないことを確かめる。実装の PR の `hazards.md` の直し（受入条件8）で、HZ-529 の対策に「書き出しの取り込みも数を書き出しから入れず、同じ1か所の変換で作る」を、HZ-308 の検査の行に (V) の文字の検査を書く。
   - **拒まないこと**（正しい操作で作れる書き出しが通る。往復の場面に足すか、別の試験にする）：(i) 結果のファイルのカナが患者のカナと表記だけ違う（半角と全角、空白の有無）自動の結び付け、(ii) 自動で結び付いた報告を手で取り消し（6.4）、その後に指示を取り消したもの（6.2 の9 を当てない）、(iii) 採取日が指示の診療日より前で、`identityDiffer = true` と理由のある手の結び付け、(iv) 結び付けの基本情報の版の `recordedAt` が `linkedAt` より後の結び付け（取り込みの途中で基本情報が直された形。20.5 の「確かめないもの」の4つ目）、(v) 結び付けの後に基本情報を直し、今の版が結び付けの版と違う患者（比べるのは結び付けの版）。
5. DB の守りを壊して確かめる：アプリの確かめを外したとき、(L) の1・2・3行目と最後の行が DB の外部キー・トリガーで止まる（15.9 と同じ形）。
6. 分離：別の医療機関の検査の行が書き出しに入らず、取り込みが別の医療機関の行に触れない（HZ-302）。
7. 目録：`TenantExportTableCoverageTests` が通る（15の表を `TenantExportTableCatalog` で `Exported` に移し、`scope.excluded` に `orders_lab` がない）。

実装の後に動かして確かめること：開発の DB で架空の検査の指示と結果を作り、`Zero.Api --export-tenant` → 空の DB へ `Zero.Api --import-tenant` を流し（3.1節）、取り込み先の画面（受付一覧の「本日の検査あり」、照合できなかった一覧）が元と同じに見えることを、PR の「確かめたこと」に書く。

### 20.10 未決事項

1. 検査結果の版2以降と医師の確認（#534）：その PR で、版2以降の値の `importId` と版の前後、確認の行（結び付けと値の組を指す）の確かめを足し、形の版を上げる（20.2 の A）。PM は #534 の受入条件に入れる。
2. 栄養指導の依頼（#537）：`lab-orders-and-nutrition-requests.md` 13節のとおり、依頼の表は #537 の PR で範囲に入れる（20.2 の A）。#537 が範囲の外のまま先に取り込まれたときだけ、#733 で入れる。→ #537（PR #743）が範囲の外のまま先に取り込まれたので、#733 で入れた（20.11。PR #766 の PM の回答）。
3. 結び付けの `encounterId` に当たる列はなく、結果は受付を指さない。M3-06（O欄への引用）で記録が結果を指すようになったら、その PR が引用の確かめ（引用の結び付けが同じ患者の結び付け）を足す。
4. 確定の版の `demographics_after_finalized`（処方・病名・記録の版と、ここで足す検査の指示の版）：確定のときに今の基本情報の版を、患者の行をロックせずに読む（例：処方の確定の `GetCurrentDemographicsVersionAsync`）ので、確定とほぼ同時に基本情報を直すと、版の `recordedAt` が `finalizedAt` より後に記録され、正しい書き出しが取り込みで拒まれうる（データは壊れず、確かめを直せば取り込める）。#733 の PR #734 のコードの確かめで見つかった既存の問題で、扱い（結び付けと同じく前後を確かめない／確定のときに患者の行をロックして前後を保証する）を4つの版で1つに決めるのは別のチケットにする（PM に知らせた）。それまで検査の指示の版は、処方と同じ規則にそろえる（1つだけ違えると、直すときに見落とす）。
5. セット・検査会社の名前と、指示の取消・結び付け・結び付けの取消の理由は、今の API が制御文字（Cc）だけを拒み、見えない・向きを変える文字（Cf）・行と段落の区切りを拒まない（`LabOrdersEndpoints`・`LabResultsEndpoints` の `ReadSourceName`・`ReadReason`）。結び付けの履歴（`lab-results-import.md` 7.7）に理由が出るので、照合できなかった一覧の氏名と同じ心配がある。取り込みは入口より厳しくしない（20.5 の (V)）ので、API の側で Cf も拒むようにする（そのときは取り込みの (V) も同じ関数で一緒に変わる）かは別のチケットで決める（PR #734 の直しで見つけた。PM に知らせる）。

### 20.11 栄養指導の依頼の5表（#537 の表を #733 で入れる）

#537（PR #743）が、依頼の5表を目録の `scope.excluded` の `orders_lab` のまま #733 より先に main に入れた。20.2 の A に伴う決まり（「範囲の外のまま先に入っていたら、#733 で一緒に入れる」）と #733 の受入条件1のとおり、#733 で検査と同じ形の版16に入れる（PR #766 の【PMの回答】。`excluded` に新しい区分を作って逃がさない）。受入テストは `tests/Zero.Api.Tests/TenantExport/Issue733NutritionExportTests.cs`（PR #757。qa が実装より先に書き、そこで推測した NQ1〜NQ5 をこの節で決めた）。危険事象は HZ-308（依頼の行）、HZ-512（古い版）、HZ-302。

**項目の種類**（20.4 と同じ決め方：項目の種類は表の名前、ファイルは `orders/<表の名前から orders. を除いたもの>.ndjson`、項目の名前は列の名前の lowerCamelCase。書かない列・作り直す列はない。依頼にはマスタを指す列がないので、(M) の確かめもない）

| スキーマ.表 | 項目の種類 | 並べ方 |
| --- | --- | --- |
| `orders.nutrition_request` | `orders.nutrition_request` | `id` |
| `orders.nutrition_request_draft` | `orders.nutrition_request_draft` | `nutritionRequestId`・`versionNumber` |
| `orders.nutrition_request_version` | `orders.nutrition_request_version` | `nutritionRequestId`・`versionNumber` |
| `orders.nutrition_request_cancellation` | `orders.nutrition_request_cancellation` | `nutritionRequestId` |
| `orders.nutrition_request_acceptance` | `orders.nutrition_request_acceptance` | `nutritionRequestId` |

**入れる順**：依頼ごとに、依頼 → 版（番号の順）→ 下書き（最後の状態の行をそのまま INSERT する。確定した下書きは版を指すので版の後）→ 受け付け → 取消。依頼の表にトリガーは下書きの書き換えの守り（UPDATE だけ）しかないので、外部キーの向きだけで決まる。検査の後に入れる（受付・患者・職員は前の部分で入っている）。

**取り込みで確かめること**（確かめる順：(V)・ファイルの中の参照（行を読むとき。依頼 → 版 → 下書き → 取消 → 受け付け）→ (A)（依頼 → 下書き → 版 → 取消 → 受け付け）→ 時点の職種（同じ順）→ (O)。反したら取り込み全体を取り消す（10節）。出力は 20.8 のとおり）

| 区分 | 確かめること | 規則の符号 |
| --- | --- | --- |
| (V) | 目的・指導してほしいこと・注意点（下書き・版）は、入口（`lab-orders-and-nutrition-requests.md` 6.7）と同じ関数 `NutritionRequestsEndpoints.IsAcceptableText`（1000文字まで、改行・CR・タブのほかの制御文字なし、対になっていないサロゲートなし）。版の目的は空白だけでない（`HasPurpose`。確定の決まりと DB の CHECK）。下書きの目的は空でよい | `value.invalid` |
| (V) | 取消の理由（と、版2以降の訂正の理由）は、入口の取消と同じ判定（空白だけでない、500文字まで、同じ文字の決まり） | `value.invalid` |
| (V) | 版の `versionNumber` が1以上、版1なら `supersedesVersionId`・`correctionReason` がなく、版2以降ならある（DB の CHECK と同じ）。下書きは版1だけ（DB の CHECK）。`revision`・`finalizedFromRevision` は1以上。下書きの `discardedAt`・`discardedBy` はそろってあるかそろってなく、確定と破棄は両方ない | `value.invalid`・`value.out_of_range` |
| (V) | 同じ ID・同じ (依頼, 版の番号)・同じ依頼の2つ目の下書き・取消・受け付け | `value.duplicate` |
| ファイルの中の参照 | 子の行（下書き・版・取消・受け付け）の依頼が書き出しの中の依頼で、子の行の `patientId` が依頼の患者と同じ（DB の複合の外部キーでも止まる） | `reference.missing`、`reference.patient_mismatch` |
| ファイルの中の参照 | 下書きの `finalizedVersionId`、取消の `cancelledVersionId`、受け付けの `acceptedVersionId`、版の `supersedesVersionId` が、同じ依頼の版（受け付けが別の依頼の版を指すと、取り込み先で管理栄養士が見る「受け付けた版」が別の依頼のものになる。DB の外部キー (版, 依頼) でも止まる）。取り込み先にいる別の医療機関の依頼の ID を指す子の行も、書き出しの中にないのでここで止まる | `reference.missing` |
| (A) | 依頼の受付が実在し（別の医療機関の受付は見えない）、受付の患者が依頼の `patientId` と同じ | `reference.missing`、`reference.patient_mismatch` |
| (A) | 版の (`patientId`, `patientDemographicsVersion`) の基本情報の版が実在し、その版の `recordedAt` が `finalizedAt` 以前（20.5 の (A) と同じ口） | `reference.missing`、`orders.demographics_after_finalized` |
| (A) | 各行の職員（依頼の `author`、下書きの `author`・`discardedBy`、版の `author`・`finalizedBy`、取消の `author`・`cancelledBy`、受け付けの `acceptedBy`）が、取り込む医療機関の職員として実在する | `reference.missing` |
| 時点の職種 | 依頼の作成（`createdAt` の `author`）・下書きの破棄（`discardedAt` の `discardedBy`）・確定（`finalizedAt` の `finalizedBy`）・取消（`cancelledAt` の `cancelledBy`）は `order.nutrition_request.confirm`（医師だけ）。受け付け（`acceptedAt` の `acceptedBy`）は `record.nutrition.write`（管理栄養士だけ。医師・看護師は見るだけ） | `role.not_held_at_time` |
| (O) | 下書き・版・取消の書き手は依頼の作成者。下書きを破棄したのも依頼の作成者（DB は `discarded_by` を縛らない） | `orders.writer_not_author` |
| (O) | 取り消した受付に、生きている依頼（開いた下書き、または取消のない確定した版）がない（取り消した受付で依頼を作れず、生きている依頼のある受付は取り消せない。6.5） | `orders.nutrition_request_on_cancelled_encounter`（新） |
| (O) | 診察終了の後の受付に、開いた下書きはない（処方・検査の指示と同じ） | `orders.open_draft_on_finished_encounter` |
| (O) | 版ごとに、その版を指す下書き（`finalizedVersionId`）がちょうど1つ。下書きは依頼ごとに版1の1つだけなので、医師が確定していない版2（訂正の版の形。依頼には訂正の流れがない。3.5）と、下書きが開いたままの版はここで止まる。版の目的・指導してほしいこと・注意点・`finalizedFromRevision`・版の番号は、その下書きの値と同じ | `orders.version_without_draft`、`orders.version_differs_from_draft` |
| (O) | 取消は今の確定版（番号の最も大きい版）とその番号を指す | `orders.cancellation_not_latest` |
| (O) | 時刻の前後：版・取消・受け付けは依頼の作成の後。取消・受け付けは指す版の確定の後（版の ID は確定の応答でしか分からないので、正しい操作で逆になることはない）。下書きの破棄は最後の保存の後 | `orders.time_out_of_order` |

確かめないもの（理由）：受け付けと取消の時刻の前後（どちらも依頼の受付の行のロックで並ぶ（6.9）が、記録の時刻は別のトランザクションの開始の時刻どうしで、正しい操作でも前後が逆に記録されうる。20.5 の「確かめないもの」と同じ理由）。依頼の受付を、同じ患者の取り消していない別の受付に付け替えた細工（処方・検査の指示と同じ。守れるのは署名。12節の4）。

**古い版**（NQ5。PR #757 の臨床安全の申し送り）：版15以下の書き出しは依頼を0件として読み、**検査の知らせと別に**知らせ `orders.nutrition_request_not_in_export`（項目の種類 `orders.nutrition_request`。「栄養指導の依頼は書き出しにない」。件数なし）をいつも出す。検査の知らせ `orders.lab_not_in_export` の文は検査の指示・結果だけを指すので、依頼をそこに含めると、受け付けていない依頼が欠けることが運用者に伝わらない（古い書き出しから戻した医療機関で、受け付けていない依頼が知らせなく消え、栄養指導が行われない。HZ-512）。版15以下を名乗りながら依頼のファイルを持つ書き出しは、知らない項目の種類として拒む（20.6 と同じ）。

**試験**：`Issue733NutritionExportTests`。目録（5表が `Exported`、`scope.excluded` に `orders_lab` も依頼の区分もない）、往復（5表の全列、入口の境界の値、書き出し直しのバイト一致）、取り込み先の一覧（受付ごとの依頼の一覧・管理栄養士の一覧・依頼を開いた本文）が元と同じ、取り込み先で確定・受け付けが続く、上の表の規則ごとの細工（na1〜na8・nr1〜nr6・no1〜no12・nv1〜nv3・nt1〜nt3）、DB の外部キーの二重の守り、分離、古い版、乱数で操作の順を入れ替えた往復（種 7371・7372）。

### 20.12 検査結果の訂正・医師の確認・既読・拒んだ訂正（#534。形の版18）

`lab-results-review.md` 12節の決まり（20.2 の A の「#733 の後に検査の表・列を足す PR は、同じ PR で書き出しに足し、形の版を上げる」）を、実装の PR で入れた。

**項目の種類**（項目の名前は列の名前の lowerCamelCase。医療機関ID は書かない。作り直す表・書かない列はない）

| スキーマ.表 | 項目の種類（`orders/<名前>.ndjson`） | 並べ方 |
| --- | --- | --- |
| `orders.lab_report_correction` | `orders.lab_report_correction` | `reportId`・`revisionNo` |
| `orders.lab_result_review` | `orders.lab_result_review` | `id` |
| `orders.lab_result_review_item` | `orders.lab_result_review_item` | `reviewId`・`resultId` |
| `orders.lab_result_unlink_ack` | `orders.lab_result_unlink_ack` | `linkId`・`staffId` |
| `orders.lab_result_import_rejection_report` | `orders.lab_result_import_rejection_report` | `rejectionId`・`reportId` |
| `orders.lab_result_blocked_correction_ack` | `orders.lab_result_blocked_correction_ack` | `rejectionId`・`reportId`・`staffId` |

足した項目：`orders.lab_result` の `correctionId`（改訂1の値は null）と `itemNo`（報告の中の項目の順。`lab-results-review.md` 5.3。PR #874 の設計担当の判断 issuecomment-7799956304）、`orders.lab_result_import` の `correctedReportCount`。どれも版18から（`FieldsSinceFormatVersion`）。

**取り込みで確かめること**（20.5 の確かめる順の最後に、(C) を足す。値を読むときの形・ファイルの中の参照は (V) と同じ時点）

| 確かめること | 規則の符号 |
| --- | --- |
| 訂正の報告・取り込み、値の `correctionId`（同じ報告の訂正）、確認の結び付け、確認の項目の値（その確認の報告の値）、既読の取消・結び付け、拒んだ訂正の子の行の拒否・報告（書き出しの中の、同じ医療機関の報告）が書き出しの中の行 | `reference.missing` |
| 確認・既読の患者が、指す結び付け（取消）の患者と同じ | `reference.patient_mismatch` |
| 確認・取り込めていない訂正の既読の `reportId`・`linkId` が、結び付けの報告と同じ | `orders.lab_result_review_link_mismatch` |
| 訂正の `contentSha256` が32バイトで、報告の改訂1とも同じ報告のほかの改訂とも違う。拒んだ訂正の子の行の `contentSha256` が32バイト、`reason` が4つのどれか | `value.invalid`・`value.duplicate` |
| 改訂1の値の `importId` は報告の `importId`、訂正から来た値の `importId` は訂正の `importId`（20.5 の (R) を広げた） | `orders.lab_result_import_mismatch` |
| 訂正の番号は、報告ごとに2から欠けずに続く | `orders.lab_report_correction_sequence_broken` |
| 値の `itemNo` が1以上で、同じ報告の版1の中で重ならない（項目がない行は共通の `field.missing`） | `value.invalid`・`value.duplicate` |
| 版2以降の値の `itemNo` が、同じ報告・同じ項目の版1と同じ | `orders.lab_result_item_no_mismatch` |
| 値の版は、同じ報告・同じ項目で1から欠けずに続く（20.5 の (R) のまま）。版2以降は訂正から来る | `orders.lab_result_version_sequence_broken`、`value.required`（`correctionId`） |
| 訂正の `changedItemCount`・`addedItemCount` が、その訂正を指す値の行（版2以降・版1）の数と同じ | `orders.lab_report_correction_count_mismatch` |
| 取り込みの `correctedReportCount` ＝ その取り込みを `importId` に持つ訂正の数 | `orders.lab_result_import_count_mismatch` |
| 確認した職員は、確認の時刻に `lab_result.confirm` を持つ（時点の職種）。確認・既読の職員が実在する | `role.not_held_at_time`、`reference.missing` |
| (C) 確認の時刻が結び付けの時刻以後で、取り消した結び付けなら取消の時刻以前 | `orders.time_out_of_order` |
| (C) 確認の行の `itemCount` が、確認の項目の行の数と同じ | `orders.lab_result_review_item_count_mismatch` |
| (C) 確認の項目が、確認の時刻にその項目の今の版だった（その版を入れた取り込みの `importedAt` が確認の時刻以前の版のうち最大） | `orders.lab_result_review_item_not_current` |
| (C) 取消の知らせの既読の職員が、その結び付けで確認した職員（#949 で「対応の指示を出した職員」にも広げた。#1145 で、同じ検体かもしれない別の報告の側で確認・指示した職員にも、#1199 で、同じ報告の同じ患者への前の結び付けで確認・指示した職員にも広げる。26節）。取り込めていない訂正の既読の職員が、既読の結び付けの確認する医師か、その結び付けで確認した職員 | `orders.lab_result_ack_not_reviewer` |

確かめないもの（理由）：既読の時刻と取消・拒否の時刻の前後（別のトランザクションの開始の時刻どうしで、正しい操作の順でも逆に記録されうる。20.5 の「確かめないもの」と同じ理由）。確認の項目の版の確かめ（(C) の3つ目）も別のトランザクションの時刻どうしを比べる。確認は報告の勧告ロックの下で今の値を読み直す（`lab-results-review.md` 6.5 の1）が、確認のトランザクションの開始の時刻が、ロックを待つ間にコミットした訂正の取り込みの開始の時刻より前になる場合は、正しい書き出しを拒みうる（同じ報告への取り込みと確認が同時に走ったときだけ。実装の PR の「レビューで見てほしい点」に挙げた）。

**入れる順**（20.2 の入れる順に足す）：報告の後に訂正（報告ごとに番号の順）→ 値（版の番号の順。訂正から来た値は訂正の後）。結び付けごとに「結び付け → その結び付けの確認と確認の項目（確認の時刻の順）→ 取消 → 取消の知らせの既読」（取り消した結び付けに確認を足すとトリガーが拒む）。拒んだ取り込みの後に、拒んだ訂正の子の行 → 取り込めていない訂正の既読。#949 で、確認と取消の間に検査結果への対応を挟み、拒んだ取り込みと拒んだ訂正の子の行を結び付けより前に移した（26節）。

**古い版**：版17以下は6つを0件、`correctedReportCount` を0として読む（足すだけの変更。版17以下には版2以降の値も確認もないので、印・知らせは付かない）。`itemNo` は、報告ごとに項目の符号の順（序数の比べ）で1から振る（移行 `20261218010000_LabResultItemOrder` が既にある行を埋めた決まりと同じ）。版17を名乗りながら6つのファイルか足した項目を持つ書き出しは、知らない項目の種類・知らない項目として拒む。

**PR #766 の推奨**：検査会社の符号の重なりは `code` の `value.duplicate`、セットの名前の重なりは `name` の `value.duplicate`（DB の制約任せにしない）。拒んだ取り込みの記録の `code`・`fieldName`・`accessionNo` を細工した書き出しは拒まれ、出力に値が出ない。

**試験**：`Issue534LabReviewExportTests`。往復（6つの表と足した列の全列、書き出し直しのバイト一致、目録）、上の表の規則ごとの細工（c1〜c7・v1〜v8・k1〜k4・j1〜j3・項目の順の i1〜i4）、版17を名乗る書き出しの拒否、版17の書き出しの項目の順を符号の順で振ること、PR #766 の推奨の2つ。古い版を0件として読むことは `Issue733LabExportTests` の古い版の試験（`MakeVersion17` を通る）が確かめる。

## 21. 次回の目安と版を範囲に足す（#539。`next-visit-guide.md` 5.5）

`next-visit-guide.md` 5.5 が「範囲に入れる・形の版を1つ上げる」と決めた2表を、目安を作る PR（#887。作る順の NV-d）で範囲に入れた。設定 `orders.next_visit_guide.overdue_after_days` の置き場所（`orders.setting`・`orders.setting_change`）は、先に取り込まれた #534 が作って範囲に入れた表を共有する（4.2。変更の記録を書き出し、いまの値は作り直す。値はキーごとの定義で確かめる）。PR #887 のはじめの形では、この2表を #539 で作って範囲の外（`settings`）に置いていたが、main の取り込みで #534 の形に合わせた。

**項目の種類**（形の版19。項目の名前は列の名前の lowerCamelCase。`tenant_id` は書かない）：

| 項目の種類 | ファイル | 項目 | 並べ方 |
| --- | --- | --- | --- |
| `orders.next_visit_guide` | `orders/next_visit_guide.ndjson` | `id`・`encounterId`・`patientId`・`serviceDate`・`createdAt`・`createdBy` | `id` |
| `orders.next_visit_guide_version` | `orders/next_visit_guide_version.ndjson` | `id`・`guideId`・`patientId`・`baseDate`・`versionNumber`・`previousVersionNumber`・`previousKind`・`kind`・`basis`・`intervalCount`・`targetDate`・`memo`・`removalCause`・`removalReason`・`requestId`・`recordedAt`・`recordedBy` | `guideId`・`versionNumber` |

**取り込みで確かめること**（確かめる順。拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（患者・メモ・理由・ID）は出さない。20.8 と同じ）：

| 確かめること | 規則の符号 |
| --- | --- |
| 目安の ID・受付が重ならない（受付ごとに目安は1つ） | `value.duplicate` |
| 版の目安がファイルにある。版の患者・基準の日が目安の行と同じ（DB の複合の外部キーと同じ） | `reference.missing`・`reference.patient_mismatch`・`value.invalid` |
| 版の中身が DB の CHECK と入口の決まりに合う（記録は決め方・目安の日（基準の日より後、731日まで、期間なら計算と同じ日）・メモ（1〜500文字）、取り除きは理由の種類（`mixup`・`withdrawn`）と任意の理由の文（1〜200文字）で、記録の項目を持たない） | `value.invalid`・`value.out_of_range` |
| 版の ID・番号・二重送信の鍵（記録した職員ごと）が重ならない | `value.duplicate` |
| 版の番号が1から欠けずに続き、前の版の番号・種類が前の版のとおり（1件目は「記録」）。取り除きは「記録」の直後だけ。版のない目安はない | `orders.version_chain_broken`・`value.invalid`・`orders.next_visit_guide_without_version` |
| 目安の受付が実在する | `reference.missing` |
| 目安の患者・診療日が受付の患者・診療日と同じ（5.3 の1） | `orders.next_visit_guide_encounter_mismatch` |
| 目安を作った職員・版を記録した職員が実在し、その時点に指示を確定できる職種（`OrderConfirm`）だった | `reference.missing`・`role.not_held_at_time` |
| 取り消した受付に、今の版が「記録」の目安がない（5.3 の2。今の版が取り除きの目安は残ってよい） | `orders.next_visit_guide_on_cancelled_encounter` |

入れる順：目安 → 版（番号の順）。受付は Reception の取り込みで先に入っている。

確かめないもの（理由）：記録の時刻の前後（目安の行と版1は同じトランザクションの開始の時刻で、版どうしは別のトランザクションの開始の時刻なので、正しい操作でも前後が逆に記録されうる。20.5 の「確かめないもの」と同じ理由）。目安の受付を、同じ患者・同じ診療日の別の受付に付け替えた細工（処方・検査の指示と同じ。守れるのは署名。12節の4）。

**古い版**：版18以下の書き出しには目安のファイルがなく、0件として読む。目安は版19と同時に作ったので、古い版の医療機関に目安はなく、知らせは出さない。版18以下を名乗りながら目安のファイルを持つ書き出しは、知らない項目の種類として拒む。

**試験**：`Issue539NextVisitGuideExportTests`（NV-17。往復で2表が元と同じ・形の版が1つ上がる・2表の全列が書き出しにある、取り消した受付に「記録」の目安が残るファイル・受付と患者が違うファイル・受付と診療日が違うファイルを全体で拒む。拒む理由は Orders の規則の符号 `orders.next_visit_guide_on_cancelled_encounter`・`orders.next_visit_guide_encounter_mismatch` で照らす。場面には、取り込みが Access の確かめ `access.no_admin` で先に止まらないよう管理者を1人置く）。目録の振り分けは `TenantExportTableCoverageTests`、形の版は `Issue345FormatVersionTests` などの版の数の試験。

## 22. 医療機関の届け出た情報の版を範囲に足す（#910。`prescription-slips.md` 13節の Access の部分）

`prescription-slips.md` 13節が「項目の種類を足し、形の版を1つ上げる」と決めた表のうち、Access の `access.facility_profile_version`（処方箋・文書に刷る医療機関の名称・所在地・電話・都道府県番号・医療機関コードの版。追記だけ）を、M3-12a の実装の PR（#910）で範囲に入れた。Orders の発行・交付・始末・出さないの記録の4表は M3-12c で足す。

**項目の種類**（形の版20。項目の名前は列の名前の lowerCamelCase。`tenant_id` は書かない）：

| 項目の種類 | ファイル | 項目 | 並べ方 |
| --- | --- | --- | --- |
| `access.facility_profile_version` | `access/facility_profile_version.ndjson` | `id`・`version`・`prevVersion`・`name`・`address`・`phone`・`prefectureCode`・`institutionCode`・`recordedAt`・`recordedBy`・`requestId` | `version` |

**取り込みで確かめること**（Access の部分の中で、利用者・職員・職種の変更の履歴の後に確かめる。拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（名称・所在地・電話・コード）は出さない）：

| 確かめること | 規則の符号 |
| --- | --- |
| 版の ID・頼みの ID が重ならない | `value.duplicate` |
| 版の番号が1以上で、前の版の番号が版−1（版1は前の版なし） | `value.out_of_range`・`access.facility_profile_chain_broken` |
| 値が API の境界と同じ決まりに合う（`FacilityProfileRules`。名称・所在地は前後の空白を除いた保存の形で1〜100・1〜200文字、制御文字・書式の文字・対になっていないサロゲートなし。電話はハイフン区切りの形。都道府県番号は01〜47、医療機関コードは7桁の半角数字） | `value.invalid` |
| 記録した職員が書き出しの中にいて、記録した時点に `settings.update` を持つ職種（管理者）だった（職種の変更の履歴から決める時点の職種） | `reference.missing`・`role.not_held_at_time` |
| 版の番号が1から欠けずに続く（前の版が書き出しの中にある） | `access.facility_profile_chain_broken` |

入れる順：職種の変更の履歴の後に、版の番号の順。DB の CHECK・版のつながりの外部キー・一意（医療機関ごとの版の番号と頼みの ID）も取り込みで働く。Access の取り込みは他のモジュールより先なので、M3-12c の発行の行（使った版の ID を持つ）より先に入る。

**古い版**：版19以下の書き出しには医療機関の情報のファイルがなく、0件として読む（医療機関の情報なしとして取り込む。処方箋を刷る前に管理者が記録する）。版19以下を名乗りながらこのファイルを持つ書き出しは、知らない項目の種類として拒む。

**試験**：`Issue910FacilityProfileExportTests`（往復で行が変わらない・形の版が1つ上がる・全列が書き出される、版19として医療機関の情報なしで取り込める、版19を名乗って新しいファイルを持つと拒む、版のつながりが切れていると拒む、記録した職員が管理者でないと拒む、API が拒む値（都道府県番号・医療機関コード・電話・名称の制御文字と書式の文字・空の所在地）を取り込みでも拒む）。目録の振り分けは `TenantExportTableCoverageTests`、形の版は `Issue345FormatVersionTests`（`MakeVersion19`）などの版の数の試験。

## 23. 栄養指導の記録を範囲に足す（#538。`nutrition-records.md` 10節）

形の版22（はじめ版21で作ったが、#545 が先に版21を使ったので、その次）。範囲に足したもの：`records/clinical_record.ndjson` の `nutritionRequestId`・`nutritionRequestedBy`、`records/record_draft.ndjson`・`records/record_version.ndjson` の `guidanceMinutes`・`guidanceForm`、`records/nutrition_record_read.ndjson`（`recordId`・`versionId`・`versionNumber`・`patientId`・`readBy`・`readAt`・`readRequestId`）、`records/nutrition_record_void_ack.ndjson`（`recordId`・`patientId`・`ackedBy`・`ackedAt`・`ackRequestId`）、`orders/nutrition_request_cancellation_ack.ndjson`（`nutritionRequestId`・`patientId`・`ackedBy`・`ackedAt`・`ackRequestId`）。

取り込みで確かめること（規則の符号）：

| 確かめること | 確かめる側 | 規則の符号 |
| --- | --- | --- |
| 依頼の2列は栄養指導の記録だけで、そろって有るか無いか。時間は1〜600、形は `individual`・`group`。栄養指導でない下書き・版に時間・形がなく、栄養指導の版にはある | Records | `value.invalid`・`value.out_of_range`・`value.required` |
| 作成・保存・確定・取消・破棄の時点の職種は、栄養指導の記録なら `record.nutrition.write`（医師の記録は今のまま `record.physician.write`）。確定した版と下書きの時間・形が同じ | Records | `role.not_held_at_time`・`records.version_differs_from_draft` |
| 既読・取消の確かめの職員は記録の依頼した医師。既読は同じ記録・同じ患者の確定した版を指し、確定の後。取消の確かめは取消した記録で、その医師の既読があり、取消の後 | Records | `records.nutrition_read_not_requester`・`records.nutrition_void_ack_without_read`・`records.time_out_of_order`・`reference.missing`・`reference.patient_mismatch` |
| 記録の依頼が書き出しの中にあり、依頼の患者が記録の患者と同じ、依頼の作成者が依頼した医師と同じ、記録の作成の時点で受け付けてある（受け付けの `acceptedAt` が記録の `createdAt` 以前。別々のトランザクションの `now()` どうしの比べだが、記録の作成は、ロックの下で読み直した受け付けの時刻が自分の `now()` より後ならやり直すので（`nutrition-records.md` 6.1 の手順5。PR #926 のコード M1）、同時に送られた正しい操作でも逆にならない）、依頼の受付の診療日が記録の受付の診療日以前（Orders の取り込みが、Records の公開の読み `IPortableNutritionRecordLinks` で照らす） | Orders | `orders.nutrition_record_request_missing`・`orders.nutrition_record_request_patient_mismatch`・`orders.nutrition_record_requester_mismatch`・`orders.nutrition_record_before_acceptance`・`orders.nutrition_record_before_request` |
| 取消した依頼に生きている栄養指導の記録がない | Orders | `orders.nutrition_request_cancelled_with_live_record` |
| 取消の確かめは受け付けてから取消した依頼だけで、取消・受け付けの後。確かめた職員は時点で `record.nutrition.write` | Orders | `reference.missing`・`orders.time_out_of_order`・`role.not_held_at_time` |

入れる順：Records の中は、記録 → 版 → 既読 → 下書き・破棄 → 取消 → 取消の確かめ。Orders の中は、依頼 → 版 → 下書き → 受け付け → 取消 → 取消の確かめ。Records は Orders より前に入る（記録の結び付きは、Records の取り込みが入れた行を Orders の取り込みが読んで照らす）。記録のモジュールの外の値で拒む理由は、記録のファイル（`records/clinical_record.ndjson`）と規則の符号だけで示し、行の番号と値は出さない。

**古い版**：版21以下の書き出しには栄養指導の記録がない（種類がなかった）ので、知らせは出さない。版21以下を名乗りながら新しいファイルを持つ書き出しは、知らない項目の種類として拒む（20.6 と同じ）。

**試験**：往復の目録と項目（`TenantExportRoundTripTests`）、表の振り分け（`TenantExportTableCoverageTests`）。往復と、細工した書き出しを拒む試験（`nutrition-records.md` 11.1 の NG-14）は `Issue538NutritionRecordExportTests`（テスト担当が書いた。依頼の受付の診療日の規則 `orders.nutrition_record_before_request` は、受付を1つだけ前の日にずらした場面で `NG14_import_refuses_a_record_of_an_earlier_day_than_its_requests_encounter_and_accepts_the_opposite_order` が確かめる。#929）。記録の作成と受け付けが同時に送られても、作った記録がこの規則に反しないことは `Issue538NutritionReviewFixTests`。
## 24. 問診を範囲に足す（#546。`questionnaire-intake.md` 11節）

問診の取り込みと確認（M3-17）の Reception の13表のうち、`questionnaire_state` を除く12表を範囲に入れた。`questionnaire_state`（今の変更の番号）は書き出さず、取り込み先で問診ごとの変更の最大の番号から作り直す（`appointment_state` と同じ）。

**項目の種類**（形の版24。項目の名前は列の名前の lowerCamelCase。`tenant_id` は書かない。ハッシュ値は小文字の16進）：

| 項目の種類 | ファイル | 項目 |
| --- | --- | --- |
| `reception.questionnaire_item` | `reception/questionnaire_item.ndjson` | `id`・`code`・`kind`・`standardKind`・`name`・`displayOrder`・`active`・`revision` |
| `reception.questionnaire_item_change` | `reception/questionnaire_item_change.ndjson` | `id`・`itemId`・`kind`・`name`・`displayOrder`・`active`・`revision`・`changedBy`・`changedAt` |
| `reception.questionnaire` | `reception/questionnaire.ndjson` | `id`・`createdBy`・`createdAt`・`createRequestId` |
| `reception.questionnaire_change` | `reception/questionnaire_change.ndjson` | `questionnaireId`・`changeNumber`・`previousChangeNumber`・`kind`・`changedBy`・`changedAt` |
| `reception.questionnaire_link` | `reception/questionnaire_link.ndjson` | `id`・`questionnaireId`・`linkNumber`・`changeNumber`・`encounterId`・`patientId`・`linkedBy`・`linkedAt`・`requestId` |
| `reception.questionnaire_unlink` | `reception/questionnaire_unlink.ndjson` | `id`・`linkId`・`questionnaireId`・`encounterId`・`patientId`・`changeNumber`・`reason`・`disposition`・`unlinkedBy`・`unlinkedAt`・`requestId` |
| `reception.questionnaire_entry_version` | `reception/questionnaire_entry_version.ndjson` | `id`・`questionnaireId`・`versionNumber`・`previousVersionNumber`・`changeNumber`・`freeText`・`correctionReason`・`enteredBy`・`enteredAt`・`requestId` |
| `reception.questionnaire_answer` | `reception/questionnaire_answer.ndjson` | `id`・`entryVersionId`・`itemId`・`itemKind`・`itemName`・`presence`・`text` |
| `reception.questionnaire_image` | `reception/questionnaire_image.ndjson` | `id`・`questionnaireId`・`changeNumber`・`kind`・`mediaType`・`byteSize`・`width`・`height`・`orientation`・`sha256`・`originalSha256`・`transferredFromImageId`・`transferredFromReason`・`attachedBy`・`attachedAt`・`requestId` |
| `reception.questionnaire_image_removal` | `reception/questionnaire_image_removal.ndjson` | `id`・`imageId`・`questionnaireId`・`imageSha256`・`changeNumber`・`reasonKind`・`reason`・`disposition`・`removedBy`・`removedAt`・`requestId` |
| `reception.questionnaire_confirmation` | `reception/questionnaire_confirmation.ndjson` | `id`・`questionnaireId`・`linkId`・`encounterId`・`patientId`・`confirmedThroughChangeNumber`・`confirmedProfession`・`confirmedBy`・`confirmedAt`・`requestId` |
| `reception.questionnaire_image_content`（バイト列。5.2） | `reception/questionnaire_image_content/<画像ID>` | 画像のバイト列そのもの（位置情報などを落とした後のもの）。目録に1枚ごとに大きさと SHA-256。書き出しは1枚ずつ流す |

`correctionReason`（入力を直した理由。今の結び付けに確かめがある問診への入力では API が必須にする。確かめの前は任意）は、実装の PR で `questionnaire_entry_version` に足した列（`questionnaire-intake.md` 5.4・6.4 の5・16節の9の1）。取り込みでは書式（`value.invalid`）だけを確かめ、「確かめの後の版に理由がある」ことは確かめない（表をまたぐ API の規則。取り違え・記録の改ざんの経路でなく、理由が欠けた版を足す書き出しは、版の作成者・時刻とともにそのまま入る）。

**取り込みで確かめること**（`questionnaire-intake.md` 11節の表のとおり。どれかに反したら全体を取り消す。拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値は出さない）：

| 確かめること | 規則の符号 |
| --- | --- |
| 項目の名前・答えの文字・自由記述・直した理由・取消の理由・取り除きの理由の長さと制御文字（API の境界と同じ検査） | `value.invalid` |
| 変更の番号が問診ごとに1から飛びなく続き、中身の行（結び付け・取消・入力の版・画像・取り除き）がちょうど1つずつ、種類が合う | `reception.questionnaire_change_chain_broken` |
| 結び付けの受付が書き出しの中にあり、**結び付けの患者が受付の患者と同じ**（HZ-601・HZ-619 の取り違えの経路。DB の複合の外部キー `fk_questionnaire_link_encounter` でも止まるが、20節の決まりのとおり、何かを書く前に行の番号つきの規則の符号で拒む。最初の実装は外部キーに任せ、この行を置いていなかった。PR #933 のコードレビュー M1） | `reference.missing`・`reference.patient_mismatch` |
| 取消・確かめの `linkId` が同じ問診の結び付けを指し、`encounterId`・`patientId` が指す結び付けと同じ（DB の複合の外部キーでも止まる） | `reference.missing`・`reference.patient_mismatch` |
| 確かめが、取り消していない結び付けの後の番号を指し、問診の最後の変更の番号以下（問診の変更の範囲の中）にある | `reception.questionnaire_confirmation_invalid` |
| 画像の行ごとにファイルがあり、大きさが1〜5 MiB、行の `byteSize`・`sha256` と同じ。行のないファイルがない | `reception.questionnaire_image_mismatch` |
| ファイルに `Zero.ImageFiles` を当てて拒否にならず、出力が入力と同じで、形式・幅・高さ・向きが行と同じ | `reception.questionnaire_image_not_sanitized` |
| 移した画像が `wrong_patient` で取り除いた画像を指し、ハッシュ値・形式・画素・向き・バイト列が元と同じ | `reception.questionnaire_image_transfer_invalid` |
| 書いた職員が書き出しの中にいて、その時点で `questionnaire.import` を持つ（項目の変更は `settings.update`） | `reference.missing`・`role.not_held_at_time` |
| `confirmedProfession` が確かめた時点の職種から決まる値（看護師 → 医事職員 → 医師の順。時計の幅の間に持っていた、要る操作を許す組のどれかから決まればよい。3.3節の後の段落） | `reception.questionnaire_profession_mismatch` |
| 入れた後、1つの受付に生きている問診が2つない。取り消した受付に生きている問診がない | `reception.questionnaire_duplicate_live`・`reception.questionnaire_on_cancelled_encounter` |

入れる順：項目 → 項目の変更 → 問診 → 変更の番号 → 作り直す今の番号 → 問診ごとに変更の番号の順で中身の行（移した画像は元の画像の取り除きの後、確かめはその結び付けの取消の前）。DB のトリガー（結び付けの番号の続き方・取消の順・確かめの範囲）・外部キー・一意も取り込みで働く。

**古い版**：版23以下の書き出しには問診のファイルがなく、0件として読む。版23以下を名乗りながら問診のファイルを持つ書き出しは、知らない項目の種類として拒む。

**試験**：受入テストの QI-19（テスト担当。細工ごとに拒んだ規則の符号を照らす。結び付けの患者を同じ医療機関の別の患者に書き換えた q-c は `reference.patient_mismatch` だけを期待し、アプリの確かめを外すと外部キーの拒否になって落ちる。PR #933）と、実装者の往復の試験 `Issue546QuestionnaireExportImplementationTests`（画像・確かめ・直した理由・取り除きと移し・結び付けの取消を往復させ、12表の行と画像のバイト列が同じ。画像のファイルを1バイト変えると丸ごと拒む）。目録の振り分けは `TenantExportTableCoverageTests`（バイト列の種類は、親の画像の行が0件のときだけファイルがなくてよい）、形の版は `Issue345FormatVersionTests`（`MakeVersion23`）。

## 25. 会計連携の送った検査・栄養指導の明細を範囲に足す（#543。`billing-medical-data.md` 12.10）

形の版25（はじめ版23で作ったが、#911 が版23、#546 が版24を先に使ったので、その次）。範囲に足したもの：`billing_link/submission_lab_item.ndjson`・`billing_link/submission_nutrition_item.ndjson`（項目は表の列の lowerCamelCase）、`billing_link/submission.ndjson` の `labItemCount`・`nutritionItemCount`、`billing_link/manual_resolution.ndjson` の `labOrderVersions`・`nutritionRecordVersions`。#543 より前に送った中途データの行は、件数を NULL のまま書き出し、NULL のまま取り込む（件数の必須は NOT VALID の CHECK に入れないので、`billing_link.legacy_submission_present` に当たらない）。

取り込みで確かめること（規則の符号。確かめるのは BillingLink で、指示の版は Orders の口 `IPortableLabOrderCheck`、記録の版は Records の口 `IPortableRecordVersionCheck` で、いまの医療機関の中だけを引く）：

| 確かめること | 規則の符号 |
| --- | --- |
| 検査の明細の指示の版が見える（別の医療機関の版を含め、見えなければ） | `reference.missing` |
| 検査の明細の版の指示が `labOrderId`、指示の患者・受付が送信の `patientId`・`encounterId` と同じ、検査の日が「当日」、版の中身に `orderItemNo` の行があり、検査の符号・名前・行が指す検査マスタの版の請求用コード・外注か院内かが送った値と同じ。件数 NULL の送信を指す明細はない。件数が明細の行の数と同じ | `billing_link.lab_item_mismatch` |
| 栄養指導の明細の記録の版が見える | `reference.missing` |
| 栄養指導の明細の版の記録が `recordId`、種類が `nutrition_guidance`、記録の患者・受付が送信の患者・受付と同じ、版の番号・指導の日時・時間・形・依頼・書き手が版・記録の行と同じ。件数 NULL の送信を指す明細はない。件数が明細の行の数と同じ | `billing_link.nutrition_item_mismatch` |
| 「直した」の写し `labOrderVersions` の各版が見え、指示の患者・受付が行の患者・受付と同じで「当日」の指示の版 | `reference.missing`・`billing_link.lab_item_mismatch` |
| 「直した」の写し `nutritionRecordVersions` の各版が見え、種類が `nutrition_guidance`、記録の患者・受付が行の患者・受付と同じ | `reference.missing`・`billing_link.nutrition_item_mismatch` |
| 同じ送信の中の同じ指示の版・行、同じ記録、同じ `itemNo` の2行目。写しの中の同じ版の2つ目 | `value.duplicate` |

取り込みに時刻の前後の規則は足さない（送信の時刻と指示・記録の確定の時刻を比べない）。

**古い版**：版24以下の書き出しには明細のファイルも件数・写しの項目もなく、明細を0件、件数・写しを NULL（#543 より前の行）として読む。版24以下を名乗りながら新しいファイル・項目を持つ書き出しは拒む。

**試験**：往復と細工の18通り（`Issue543ExportTests`。テスト担当が書いた）、往復の目録と項目（`BillingLinkExportCatalog`）、版を下げる補助 `Issue345FormatVersionTests.MakeVersion24`。会計連携の全部の表に行がある場面での往復（`Issue433BillingLinkExportTests` の往復の試験。場面の受理した受付に当日の検査の指示と栄養指導の記録を置き、2つの明細と「直した」の写しの行を持たせる。版を下げる試験の場面には置かない）。

## 26. 検査結果への対応の7表を範囲に足す（#949。`lab-result-followups.md` 12節）

形の版26。照らすこと・照らさないことの理由と入れる順は `lab-result-followups.md` 12節に置き、ここには項目の種類・規則の符号・古い版の扱いを置く。

**項目の種類**（ファイルは `orders/<表の名前から orders. を除いたもの>.ndjson`、項目の名前は列の名前の lowerCamelCase。医療機関ID は書かない。作り直す表・書かない列はない）

| スキーマ.表 | 項目の種類 | 並べ方 |
| --- | --- | --- |
| `orders.lab_followup_kind` | `orders.lab_followup_kind` | `id` |
| `orders.lab_followup` | `orders.lab_followup` | `id` |
| `orders.lab_followup_action` | `orders.lab_followup_action` | `id` |
| `orders.lab_followup_withdrawal` | `orders.lab_followup_withdrawal` | `followupId` |
| `orders.lab_followup_correction_ack` | `orders.lab_followup_correction_ack` | `followupId`・`correctionId` |
| `orders.lab_followup_unlink_ack` | `orders.lab_followup_unlink_ack` | `followupId` |
| `orders.lab_followup_blocked_ack` | `orders.lab_followup_blocked_ack` | `followupId`・`rejectionId` |

**取り込みで確かめること**（どれも、何かを書く前。反したら取り込み全体を取り消す（10節）。出力は 20.8 のとおり、ファイル・行の番号・項目・規則の符号だけ）

| 確かめること | 規則の符号 |
| --- | --- |
| 種類の符号・名前・扱い・担当の職種（受診時に説明は医師だけ）、メモ・理由の文字（API の入口と同じ関数 `LabFollowUpRules`）、記録の種類ごとの列の組（DB の CHECK と同じ） | `value.invalid`・`value.required`・`value.out_of_range` |
| 指示の結び付け・確認・種類、子の行の指示、誤記の印の指す記録（同じ指示の行）、訂正の確かめの訂正（同じ報告）、取り込めていない訂正の確かめの拒否の子の行（同じ報告）、取消の確かめの取消が、書き出しの中の行 | `reference.missing` |
| 指示の患者が結び付けの患者、子の行の患者が指示の患者、受診時に説明の受付の患者が指示の患者と同じ | `reference.patient_mismatch` |
| 指示・確かめの報告・結び付けが、結び付け・指示のものと同じ | `orders.lab_followup_link_mismatch` |
| 根拠の確認が、指示の結び付けの確認 | `orders.lab_followup_review_link_mismatch` |
| 誤記の印が、誤記の印を指さない | `orders.lab_followup_retraction_of_retraction` |
| 同じ ID・符号、指示ごとの2つ目の取り下げ・取消の確かめ、同じ (指示, 訂正)・(指示, 拒否) の確かめ、同じ記録への2つ目の誤記の印、同じ職員の同じ二重送信の鍵 | `value.duplicate` |
| 職員が実在し、その時点で操作を持つ（種類は `settings.update`、指示・取り下げ・受診時に説明の完了とその印は `lab_result.confirm`、ほかの記録と確かめは `lab_result.respond`、訂正の確かめは加えて `record.history.read`）。確かめは担当の職種か医師（訂正の確かめは、担当が医事職員の種類でも看護師か医師） | `reference.missing`・`role.not_held_at_time` |
| 1つの行の中で、連絡・対応の日時が記録の時刻以前 | `orders.time_out_of_order` |
| 受診時に説明した日（日本の日付）が、受付の診療日 | `orders.lab_followup_not_on_visit_day` |
| 指示ごとに、取消の時点で生きている完了が多くて1つ。取り下げた指示にはない | `orders.lab_followup_multiple_live_completions`・`orders.lab_followup_withdrawn_with_live_completion` |
| 取消の後の誤記の印は、取り消した結び付けの指示だけ | `orders.lab_followup_after_unlink_mismatch` |
| 訂正・取り込めていない訂正の確かめが、次の結び付けより後に届いた訂正・拒否のものでない | `orders.lab_followup_ack_on_unlinked` |
| 同じ結び付け・同じ種類に、一度も閉じていない指示が多くて1つ | `orders.lab_followup_multiple_open` |

20.12 の (C) の「取消の知らせの既読の職員」は、その結び付けで確認した職員か、対応の指示を出した職員とする（`lab-result-followups.md` 6.7 が知らせの相手を広げたのに合わせた）。版25以下には指示の行がないので、確認した職員でなければ、既読の時点で `lab_result.confirm` を持っていたこと（`role.not_held_at_time`）だけを照らす。

**#1145 で広げた決まり**：上に加えて、同じ患者への**別の報告**の結び付けで、取り消した結び付けと同じ検体と見なせるもの（`lab-results-import.md` 6.4.1 の条件。`LabResultMatching.SameSpecimen` を使う）で確認したか、対応の指示を出した職員も通す。その結び付けが取り消し済みでも通し、時刻の前後も照らさない（既読の後に取り消した・結び付け直した書き出しも正しいため）。既読の口（確認メモ 7.6）が通す条件と同じ関数を使い、通った行が必ず取り込めるようにする。この照らしは、相手を広げる実装と**同じ PR** で変える（分けると、その間の正しい書き出しが拒まれる）。項目の種類・項目・決まった書き方は変わらないので、形の版は上げない（17.11 の、符号に値を足した前例と同じ扱い。広げる前の ZERO は、広げた相手の既読を含む書き出しを `orders.lab_result_ack_not_reviewer` で拒み、黙って落とすことはない）。版25以下の扱いは変えない。

**#1199 で広げた決まり**：さらに、取り消した結び付けと**同じ報告の、同じ患者への、番号が小さい結び付け**で確認したか、対応の指示を出した職員も通す（`lab-results-import.md` 6.4.1）。別の患者への結び付けと、番号が大きい結び付けだけに関わった職員は、今までどおり拒む。既読の口と同じ関数で決めること、形の版を上げないこと、広げる前の ZERO が拒むことは、#1145 と同じ。版25以下の扱いも変えない。

担当の職種の照らしのために、Access の公開の口 `IPortableStaffCheck` に、時点の職種の組を照らす口を足した（いまの医療機関の職員だけを、行単位のセキュリティの内側で引く。#1634 で、時計の幅の間に持っていた組を1つずつ照らす `AnyRoleSetAsync` に置き換えた。`tenant-import-retry.md` 7.2節）。

**古い版**：版25以下の書き出しは7つを0件として読む。版16〜25では知らせ `orders.lab_followup_not_in_export`（項目の種類 `orders.lab_followup`。件数なし）をいつも出す（20.11 の栄養指導の依頼と同じ形。HZ-574）。版15以下は検査がない知らせ `orders.lab_not_in_export` が出るので重ねない。版25以下を名乗りながら対応のファイルを持つ書き出しは、知らない項目の種類として拒む。

**確かめないもの**：同じ患者の中で、別の正しい値にそろえて書き換えた細工（指示を同じ患者の別の結び付けに、確認とそろえて付け替える、方法・結果を別の正しい値にするなど）。守れるのは署名だけ（12節の4。処方・検査と同じ限界）。

**試験**：受入テスト `Issue949FollowUpExportTests`（テスト担当。往復の全列、取り込み先の一覧・知らせ・詳細と API の拒否、開いた指示が2つになる並び、取り込み先の追記だけ・状態のトリガー、規則ごとの細工、分離、版25、乱数で操作の順を入れ替えた往復（種 9491〜9493））と、実装者の `Issue949FollowUpExportImplementationTests`（確かめた後に取り消した結び付け、指示だけを出した医師の既読、説明の後に取り消した受付、版25の知らせ、確認も指示もしていない医師の既読、説明の日付・担当の職種・開いた指示の重なり・二重送信の鍵の細工）。目録の振り分けは `TenantExportTableCoverageTests`、形の版は `Issue345FormatVersionTests` などの版の数の試験。

## 27. 処方箋の発行・交付・始末の記録を範囲に足す（#541。`prescription-slips.md` 13節）

形の版27。範囲に足したもの（どれも全部の列。項目の名前は列の lowerCamelCase で、医療機関の ID は書かない）：

| 表 | ファイル | 並べ方 |
| --- | --- | --- |
| `orders.prescription_slip` | `orders/prescription_slip.ndjson` | `prescriptionId`・`issueNumber` |
| `orders.prescription_slip_handover` | `orders/prescription_slip_handover.ndjson` | `slipId` |
| `orders.prescription_slip_settlement` | `orders/prescription_slip_settlement.ndjson` | `slipId` |
| `orders.prescription_slip_waiver` | `orders/prescription_slip_waiver.ndjson` | `versionId` |

- 刷った中身の写し `content` は、DB の文字列をそのまま JSON の文字列の値として書く。オブジェクトとして埋め込むと文字列が変わり、要約値 `contentSha256` と合わなくなる。写しには患者の氏名・生年月日・患者番号・保険の番号が入る。
- 設定 `orders.prescription_slip.signature_mode` は、既にある `orders.setting_change` に入る（4.2。値はキーごとの定義で確かめる）。
- 入れる順は、発行（処方ごとに番号の順）→ 交付 → 始末 → 「出さない」。交付のトリガー（SQLSTATE `ZR008`）が、始末の後の交付を拒むため。

取り込みで確かめること（規則の符号。値は出さない）：

| 確かめること | 規則の符号 |
| --- | --- |
| 処方・版・医療機関の情報の版（Access の口 `IPortableFacilityProfileCheck`）・患者の基本情報の版・職員が、いまの医療機関にある | `reference.missing` |
| 発行の患者・版の番号・医師が、処方とその版の行のとおり。交付・始末の患者が発行の患者と同じ | `orders.slip_mismatch` |
| 発行の番号が1から欠けずに続き、前の発行の番号・版・交付年月日が前の行のとおり。版は前の発行より戻らない | `orders.version_chain_broken` |
| 訂正の後の版の最初の紙は区分 `correction` で、交付年月日は前の紙より前でない。同じ版の再発行は `correction` でなく、交付年月日は前の紙と同じ。`other` には理由がある | `value.invalid`・`value.required` |
| 写しの要約値が文字列と合う | `orders.slip_content_digest_mismatch` |
| 写しの形（知らない項目・欠けた項目・型・長さ）・値・ページの数が決まりどおりで、制御文字・書式の文字がない | `orders.slip_content_invalid` |
| 写しの番号・交付年月日・様式の版・紙の番号・署名の設定・再発行の区分が行と同じ。患者番号がその患者のもの（要約値は作り直せるので、要約値だけでは別の患者の写しを止められない） | `orders.slip_content_mismatch` |
| 「出さない」の版が処方の版で、患者・版の番号が同じ。記録した職員がその時点で医師 | `orders.slip_waiver_mismatch` |
| 発行・交付・始末の職員が、その時点で処方箋を印刷できる職種 | `role.not_held_at_time` |
| 発行の ID・同じ職員の頼みの ID、発行ごとの交付・始末、版ごとの「出さない」の2行目 | `value.duplicate` |

訂正された版・取消した処方の発行、古い紙が残ったままの処方は、正しい行なので拒まない。時刻の前後は比べない（別々のトランザクションの `now()` は逆順になりうる）。写しの氏名・保険の番号が今の値と違うことも拒まない（刷った時点の値）。

**試験**：`Issue541PrescriptionSlipExportTests`（PS-45。往復、版26の書き出し、細工）。目録の振り分けは `TenantExportTableCoverageTests`、版を下げる補助は `Issue345FormatVersionTests.MakeVersion26`。

## 28. 記録のひな形を範囲に足す（#547。`record-templates.md` 9節）

形の版28。患者の情報を持たない医療機関の設定（自分のひな形を含む）で、Records の3表を全列書き出す（項目の名前は列の lowerCamelCase）。

| ファイル | 項目 |
| --- | --- |
| `records/record_template.ndjson` | `id`, `ownerStaffId`, `target`, `name`, `displayOrder`, `active`, `revision`, `createdAt`, `createdBy`, `updatedAt`, `updatedBy`, `createRequestId` |
| `records/record_template_item.ndjson` | `templateId`, `itemNo`, `target`, `section`, `kind`, `body`, `label`, `selection`, `unit`, `decimalPlaces` |
| `records/record_template_choice.ndjson` | `templateId`, `itemNo`, `choiceNo`, `kind`, `label` |

**取り込みの確かめ**（どれか1つでも外れれば全体を拒む）：

| 確かめること | 拒むコード |
| --- | --- |
| 形（名前・中身・項目の数・番号の連続・種類と列の組。作成の API と同じ関数） | `records.template_invalid` |
| 持ち主のあるひな形は、作成者と最後の変更者が持ち主 | `records.template_invalid` |
| ひな形の ID・使っている名前（持ち主と使う場所ごと）・`createRequestId`・項目の番号・選択肢の番号の重なり | `value.duplicate`（行の番号つき） |
| 項目の行が指すひな形、選択肢の行が指す項目、作成者・変更者の職員 | `reference.missing` |
| 作成者と変更者がその時点でひな形を作れる職種（医療機関のひな形は `settings.update`） | `role.not_held_at_time` |

ひな形の数の上限（医療機関200・職員ごと100）は作成の口だけで確かめ、取り込みでは拒まない（上限を超えたまま書き出した正しいデータを戻せるように）。時刻の前後の規則は足さない。

## 29. O欄への引用を範囲に足す（#535。`record-quotations.md` 9節）

形の版29。範囲に足したもの：`records/record_draft_quotation.ndjson`（並べ方 `recordId`・`versionNumber`・`attemptNumber`・`position`）、`records/record_version_quotation.ndjson`（並べ方 `versionId`・`position`）。どちらも表の全部の列を書き、ID を保つ。外した引用（`removedRevision` がある行）・破棄した試みの引用も書き出す。

取り込みの順：下書き（確定の印なし）→ 下書きの引用 → 破棄 → 版の引用 → 版 → 下書きの確定の印。確定・破棄した下書きに引用を足せない守りと、既にある版に引用を足せない守り（`record-quotations.md` 5.1 のトリガー）を外さずに、正しい書き出しを入れるため。

取り込みで確かめること（1つでも反すれば、何も書かずに全体を拒む）：

| 番号 | 確かめること | 確かめるモジュール | 規則の符号 |
| --- | --- | --- | --- |
| Q1 | 引用の患者が記録の患者 | Records | `reference.patient_mismatch` |
| Q2 | 予診の引用の測定値・版が実在し、測定値の患者が引用の患者 | Records | `reference.missing`・`reference.patient_mismatch` |
| Q3 | 予診の引用の写し（値・単位・測った日時・記録した職員・項目がこれまでに持った名前のどれか）が出所と同じ | Records | `records.quotation_snapshot_mismatch` |
| Q4 | 引用した職員が下書きの書き手、足した・外した `revision` が下書きの範囲の中 | Records | `records.quotation_quoted_by_not_author`・`records.quotation_revision_out_of_range` |
| Q5 | 版の引用の組が、その版を確定した下書きの外していない引用の組と同じ | Records | `records.quotation_version_mismatch` |
| Q6 | 外していない引用が下書きの試みごとに100件以下で、同じ出所が2回ない | Records | `records.quotation_too_many`・`value.duplicate` |
| Q7 | 書き直しの記録の引用が、写す元の記録の引用と重ならない（予診は出所、検査結果は出所と結び付けの両方が同じものを拒む。報告を別の患者へ結び付け直しても値の ID は変わらないので、値の ID だけが同じ正しい引用は通す） | Records | `records.quotation_copied_by_rewrite` |
| QL1 | 検査結果の引用の値の行が実在し、報告と版の番号が合う | Orders | `reference.missing`・`orders.quotation_source_mismatch` |
| QL2 | 結び付けが実在し（取り消した結び付けでもよい）、報告が同じで、患者が引用の患者 | Orders | `orders.quotation_link_mismatch` |
| QL4 | 検査結果の引用の写し（項目の名前・値・単位・採取日）が出所と同じ | Orders | `orders.quotation_snapshot_mismatch` |

- Orders は Records の表を読まず、公開の口 `IPortableRecordQuotationCheck.GetLabQuotationsAsync()` で取り込んだ引用の検査結果の側を受け取る。Orders の拒否には行の番号を出さない（口が行の番号を渡さないため）。
- 「引用の時刻にその値が今の値だったか」は確かめない。別々のトランザクションの `now()` の前後は、正しく作られた書き出しでも逆になる（`record-quotations.md` 9.3）。その代わり、出所を同じ患者の古い版の値に付け替えて写しもそろえた細工は入る。読むときの状態が「訂正されました」になる。
- 確かめている試験：`tests/Zero.Api.Tests/TenantExport/Issue535*` の `QT13_*`。

## 30. 患者の背景（アレルギー・既往歴・他院の処方薬）を範囲に足す（#609）

#609 の設計（実装済み。形の版31）。#597（PR #608）の網の試験が見つけた漏れで、`patients` の5表が、書き出しにも目録の `scope.excluded` にもなかった。土台は ADR-0028（形と範囲）、ADR-0032（件の版と区分の台帳の追記だけ）、`patient-background.md`（4節のデータモデル、5.2・6節の書き込み）。関わる危険事象は HZ-301〜304、HZ-401・HZ-402・HZ-404・HZ-407 と、30.9 の新しい候補。1〜29節の決まり（2.2 の ID を保つ、3.2 の書き方、3.3 の確かめ、5.4 の版の決まり、6.2 の1つのトランザクション、10節の失敗の扱い）をそのまま当て、患者の背景に固有のことだけを書く。新しい ADR は要らない（ADR-0028 の「範囲は版を上げて広げる」の中の判断）。

### 30.1 決定と理由

**(a) 5表を書き出し・取り込みの範囲に足す。** `scope.excluded` には載せない。

| 案 | 内容 | 評価 |
| --- | --- | --- |
| **(a) 範囲に足す（採る）** | 5表の全部の列を書き出し、取り込みで確かめて入れる。形の版を1つ上げる | 移った先で、アレルギー・既往歴・他院の処方薬がそのまま読める。書き込みの決まりは DB の制約と `patient-background.md` に揃っていて、待つものがない。同じモジュールの保険（19節）と同じ形で作れる |
| (b) 当面 `scope.excluded` に `patient_background` として載せる | 目録に「欠けている」と書くだけ | 黙って欠けることはなくなるが、欠けることは変わらない。目録を読むのは運用者で、診察する医師ではない。禁忌の薬を避ける根拠が、移っただけで失われる |
| (c) アレルギーだけを足す | 害が最も大きい区分だけを先に入れる | 件の表と区分の台帳は5区分で共通なので、行を区分で選り分けることになり、かえって込み入る。残りは (b) と同じ欠け方をする |

- **台帳も書き出す（作り直さない）。** 「なし（確認済み）」とその「変わりない」は件を持たず、台帳にしかない。件の版から台帳を作り直すと、確かめた「なし」が消えて「未確認」になり、確認日・出どころ・確かめた職員も失う。
- **作り直す列・書かない列はない**（`tenant_id` を除く）。前の版・前の行の写し（`prevVersion`・`activeEntriesBefore` など）も書き、取り込みで前の行と照らす。

### 30.2 モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Modules.Patients` | 5つの項目の種類の書き出し・確かめ・取り込み。`PatientsPortableSection` の新しい部分ファイル `PatientsPortability.Background.cs` に置く（保険の `PatientsPortability.Insurance.cs` と同じ形） |
| `Zero.Kernel` | `PortableFolderReader` の `CurrentVersion`・`ReadableVersions` と版の説明 |
| `Zero.Api` | 目録の `scope` は変えない（部分は既にある `patients`。`excluded` は今も `settings`・`auth_history` の2つ）。`DevelopmentSeed` の生成器の職員の職種を直す（30.7） |

- DB の移行は要らない。`zero_app` は5表に SELECT・INSERT を持つ（`patient-background.md` 4節）。関門の規則 `DatabasePrivilegeRules.cs` も変えない。
- 呼ぶ順（`SectionOrder`）は変えない。5表を指す表はほかのモジュールになく、公開の口も足さない（`patient-background.md` 12節の「他のモジュールに読みのメソッドを足さない」を保つ）。
- 書き出しは運用者の手順だけで、HTTP の口はない。食物アレルギーなど職種で見える範囲が違う区分も、全部書き出す。取り込み先では、同じ権限の表が読む口で範囲を分ける。

### 30.3 項目の種類

ファイルは `patients/<表の名前>.ndjson`。項目の名前は列の名前の lowerCamelCase で、表の全部の列を書く。5つとも `SinceFormatVersion` を新しい版にする。

| 項目の種類 | 項目 | 並べ方 |
| --- | --- | --- |
| `patients.background_entry` | `id`, `patientId`, `section`, `requestId`, `createdAt`, `createdBy` | `id` |
| `patients.allergy_entry_version` | 共通の項目, `cause`, `causeCodeSystem`, `causeCode`, `symptom` | `entryId`, `version` |
| `patients.medical_history_entry_version` | 共通の項目, `conditionName`, `period`, `note`, `codeSystem`, `code`, `source` | `entryId`, `version` |
| `patients.outside_medication_entry_version` | 共通の項目, `drugName`, `dosage`, `prescriberKind`, `prescriberName`, `codeSystem`, `code`, `source`, `endedPeriod` | `entryId`, `version` |
| `patients.background_section_event` | `id`, `patientId`, `section`, `stateVersion`, `eventKind`, `entryId`, `prevStateVersion`, `prevEventKind`, `activeEntriesBefore`, `activeEntriesAfter`, `source`, `recordedAt`, `recordedBy` | `patientId`, `section`, `stateVersion` |

- 版の3表の「共通の項目」：`id`, `patientId`, `entryId`, `section`, `version`, `changeKind`, `status`, `prevVersion`, `prevStatus`, `retractionReason`, `recordedAt`, `recordedBy`。
- `section` は文字の列なので、並べ方が DB の照合順序で変わらないよう `ORDER BY patient_id, section COLLATE "C", state_version` とする。

### 30.4 取り込みで確かめること

どれも、Patients の行を1つも入れる前に確かめる。反したら取り込み全体を取り消し（10節）、出力はファイル・行の番号・項目・規則の符号だけにする。原因・病名・薬名・理由などの値は出さない。DB の制約が止めるものも、先に符号で拒む。

**(A) 参照と患者の組**

| 確かめること | 符号 |
| --- | --- |
| 件の患者が書き出しの中の患者。版・台帳の行の `entryId` が書き出しの中の件。台帳の行の患者が書き出しの中の患者 | `reference.missing` |
| 版の患者、件を指す台帳の行の患者が、件の患者と同じ | `reference.patient_mismatch` |
| 版の区分、件を指す台帳の行の区分が、件の区分と同じ | `patients.background_section_mismatch` |
| 件の ID・`requestId`、版の ID（表ごと）、台帳の行の ID が重ならない | `value.duplicate` |

**(B) 件ごとの版の連なり**

| 確かめること | 符号 |
| --- | --- |
| どの件にも版がある（件と版1は同時に作る） | `patients.background_without_versions` |
| 版は1から欠けず・重ならずに続き、`prevVersion`・`prevStatus` が1つ前の版と同じ（版1は両方 null） | `patients.background_version_sequence_broken` |
| 種類・状態・前の状態の組が、その区分の決まった移り方（`patient-background.md` 4.2〜4.4 の一覧）。取り消した件の後に版はない | `patients.background_version_transition_invalid` |
| 「変わりない」・服用終了・取り消しの版の中身が、1つ前の版と同じ（中身は、理由・状態・版・`endedPeriod` を除く項目） | `patients.background_carried_content_changed` |
| `endedPeriod` が、服用終了の版を除いて1つ前の版と同じ（版1は null） | `patients.background_carried_content_changed` |

**(C) 区分の台帳**

| 確かめること | 符号 |
| --- | --- |
| 患者・区分ごとに、`stateVersion` が1から欠けず・重ならずに続き、`prevStateVersion`・`prevEventKind`・`activeEntriesBefore` が1つ前の行と同じ（最初の行は3つとも null） | `patients.background_state_sequence_broken` |
| 出来事の種類が区分に許され、件数の移り方、件を指すか、`source` の有無が `patient-background.md` 4.5 の表どおり（「なし」は件数0のときだけ、「変わりない」は「なし」の後だけ） | `patients.background_state_event_invalid` |

**(D) 件と台帳の対応**（DB の制約が守らないもの。`patient-background.md` 4.5 の最後）

次のどれに反しても `patients.background_ledger_mismatch`。

1. どの件にも `entry_created` がちょうど1つある。
2. 服用終了の版がある件には `entry_discontinued` がちょうど1つ、ない件には0。
3. 取り消しの版があり、その前の状態が `active` の件には `entry_retracted`、`discontinued` の件には `discontinued_entry_retracted` がちょうど1つ。取り消していない件にはどちらも0。
4. 同じ件の出来事の `stateVersion` は、作成 ＜ 服用終了 ＜ 取り消しの順。
5. 同じ操作で書いた行は、職員と日時が同じ。作成は件・版1・`entry_created` の3行、服用終了と取り消しは版と台帳の2行。

1〜3 と (C) の件数の移り方が成り立てば、台帳の先頭の件数は有効な件の数と一致する。これを確かめずに入れると、取り込み先でその患者のアレルギーがずっと 500 になる（同 7節）か、件があるのに「なし（確認済み）」と読める台帳が入る。

5 は、別々のトランザクションの `now()` の**前後**ではなく、1つのトランザクションの `now()` の**等しさ**を見る。通常の書き込みは、件・版・台帳を1つのトランザクションで入れ、日時を DB の既定値 `now()` に任せるので、必ず同じになる（件の作成は `CreateCoreAsync`、ほかは `EntryOperationOnceAsync`。やり直しのときも行を作り直す）。

**(E) 値の形**（通常の境界と同じ検査。どれも `value.invalid`）

| 項目 | 決まり |
| --- | --- |
| 必須の文字（`cause`・`conditionName`・`drugName` は200文字まで） | 保存の形：前後の半角・全角の空白がない1文字以上（ほかの種類の空白だけの値も、画面の入口と同じに「入力なし」とみなして拒む）で、制御文字（改行も）・書式の文字・対になっていないサロゲートを含まない。長さは Unicode のスカラー値で数える |
| 任意の文字（`symptom`・`note` は1000、`dosage` は500、`prescriberName` は200、`period`・`endedPeriod` は100文字まで） | null か、上と同じ保存の形 |
| `retractionReason` | 取り消しの版にだけあり、500文字まで。改行は許す。前後の空白と改行がない |
| 符号（`section`・`changeKind`・`status`・`eventKind`・`source`・`prescriberKind`） | DB の CHECK の一覧の値。版の `section` は、その表の区分。アレルギーの「なし」の `source` は `online_eligibility` を除く |
| `prescriberName` | 処方元が `institution` のときだけあり、そのときは必須。`endedPeriod` は服用終了・取り消しの版だけ |
| コードの4項目（`causeCodeSystem`・`causeCode`・`codeSystem`・`code`） | null。今のどの口も書かず、画面も出さない値なので、取り込みを別の入口にしない。コードを書き始めるチケットが、同じ PR でこの決まりを直す |

文字の検査は、`BackgroundInput`・`DemographicsInput` と同じ規則を使い、写しを作らない（保存の形かを見る関数は、保険の取り込みにあった `IsStoredText` を `DemographicsInput` に移して共通にした。このため、空白の文字だけの値を拒む決まりは保険の取り込みにも効く。保険の画面の入口も同じ値を保存しないので、正しい書き出しは拒まない）。

知らない符号（区分・種類・状態・出来事）と、区分に合わない版の表は、(A) で行を読むときに `value.invalid` で先に拒む（(B)・(C) の移り方の規則は、決まった符号どうしの並びだけを見る）。服用中の版に `endedPeriod` が付いた書き出しは、(E) より先に (B) の写しの照らしで止まる。

**(F) 職員**：件の `createdBy`、版と台帳の `recordedBy` が書き出しの職員として実在し（`reference.missing`）、その行の日時の時点の職種で、食物アレルギー（`allergy_food`）なら `allergy.record.food`、ほかの4区分なら `allergy.record` を持つ（`role.not_held_at_time`）。管理栄養士が書いた食物アレルギーは通り、薬のアレルギーは拒む。

**確かめないもの**（理由）

- 版どうし・台帳の行どうしの日時の前後。後から始まったトランザクションが先に番号を取ることがあり、`now()` は番号の順と逆になりうる。正しい書き出しを拒まないため（#926 と同じ）。順は `version`・`stateVersion` で見る。
- 中身の同じ訂正の版。通常は作られないが、あっても害がない。
- 同じ患者に同じ原因のアレルギーが2件あること。通常の書き込みでも許す。
- **件の最後の訂正の版だけを抜いた書き出し。** 訂正と「変わりない」は台帳に行を作らないので、最後の版だけがなくても連なりも件数も合い、訂正前の内容（直したはずの古い原因など）が今の内容として入る。守れるのは署名だけ（12節の4。M4・本番前）。取り消し・服用終了の版だけを抜いたものは、(D) の2・3で止まる。
- 値をそろえた細工。ある区分の行をまるごと別の患者に付け替えたもの、区分の最後の出来事を件・版とそろえて消したもの、原因の文字を別の正しい文字に変えたものは見つからない。守れるのは署名だけ（12節の4。M4・本番前）。

### 30.5 取り込みの流れ

`ImportAsync` で、今の患者の確かめの後に 30.4 の (A)〜(E) を行い、(F) は今の `staffUses` に足してまとめて確かめる。入れる順は、患者（今のまま）→ 件 → 版（件ごとに `version` の順）→ 台帳（患者・区分ごとに `stateVersion` の順）。前の行への外部キーがあるので、この順を守る。日時・職員は書き出しの値を入れ、`now()` に任せない。全患者の行を扱うので、件・患者での引き当ては辞書で行い、行ごとに一覧を探さない。

### 30.6 形の版と古い書き出し

- 形の版は **31**（実装の時点の main の版30（#562）の次）。5.4 に版の履歴の行がある。
- 古い版の書き出しは5つを0件として読み、知らせ `patients.background_not_in_export`（項目の種類 `patients.background_entry`。件数なし）を**いつも**出す。今までの書き出しは記録があっても黙って落としていて、古い目録からは元に記録があったかが分からないため（保険の 19.4 と同じ考え方）。
- 古い版から取り込んだ患者は、5区分とも台帳の行がないので「未確認」になる。「なし（確認済み）」には見えない。元の DB が残っていれば、版を上げて書き出し直す。残っていなければ、聞き直して記録する（手順書は `docs/operations/moving.md` 15節）。
- 古い版を名乗りながら5つのファイルを持つ書き出しは、知らない項目の種類として拒む（5.4）。

### 30.7 架空データの生成器の職員

生成器の職員 `dev-generator` は医事職員だけを持ち（`synthetic-patients.md` 3.2）、`allergy.record`・`allergy.record.food` を持たない。生成器はこの職員の名前でアレルギーも記録するので（同 8節の SD-2）、30.4 の (F) を足すと、**架空の患者を入れた開発用 DB の書き出しが `role.not_held_at_time` で取り込めなくなる**。

| 案 | 評価 |
| --- | --- |
| **`DevelopmentSeed.EnsureGeneratorAsync` が作る職種を、医事職員と看護師の2つにする（採る）** | 登録・保険は医事職員、アレルギーは看護師の操作で、どれも時点の職種の確かめを通る。職員は1人のままなので、同じ種でもう一度流しても「すでにあった」になる |
| (F) を緩める | 本番のデータの守りを、開発用の道具のために弱める |
| アレルギーだけ別の職員で記録する | 既にある開発用 DB でもう一度流すと、同じ `requestId` を別の職員が使ったことになり、入れられない |

- 既にある開発用 DB の `dev-generator` は直さない。後から職種を足しても、前の行の時点では医事職員だけなので通らない。書き出しを試すときは DB を作り直す。
- 実装の PR で、`synthetic-patients.md` 3.2 の職種の説明を直す。看護師の一覧や担当の候補にこの職員が出て困る場面がないかも見る。

### 30.8 どう確かめるか

**受入テスト**（qa が実装より先に書く。置き場は `tests/Zero.Api.Tests/TenantExport/Issue609PatientBackgroundExportTests.cs`）。形の版の数は固定せず、30.6 のとおり「5つのファイルがある版」として書く。

| 番号 | 確かめること |
| --- | --- |
| PB-1 | 5表の全部の列が往復で元と同じで、書き出し直しがバイト単位で一致する。場面は通常の API で作り、`changeKind`・`status`・`eventKind`・`source`・`prescriberKind` の値が1回以上出たことを先に確かめる。服用終了の後の訂正・取り消しも入れる |
| PB-2 | 取り込み先の API の本文が元と同じ：帯と欄のアレルギー、既往歴・他院の処方薬、履歴つきの読み、件の内容。3つの職種（医師・管理栄養士・医事職員）で読み、見える範囲も同じ |
| PB-3 | 「あり」「なし（確認済み）」「未確認（記録なし）」「未確認（取り消しで件数0）」「未確認（服用終了で件数0）」の患者が、取り込み先でも同じ状態・同じ確認日になる |
| PB-4 | 取り込み先で続きの操作ができる：訂正、取り消し、「なし」、「変わりない」。元で使った `requestId` の送り直しが2件にならない |
| PB-5 | 下の細工が、それぞれの符号と行の番号で拒まれ、どの表にも行が増えず、出力に原因・病名・薬名・理由が出ない |
| PB-6 | 医療機関の分離：A の書き出しに、B の5表の ID と目印の文字が出ない。別の医療機関の患者・件・職員を指す細工は `reference.missing`。取り込み先に既にある医療機関の行は変わらない |
| PB-7 | 1つ前の版の書き出しは0件で入り、知らせが出て、アレルギーの3分類が「未確認」になる。今の版では知らせが出ない。1つ前の版を名乗りながら5つのファイルを持つ書き出しは拒む |
| PB-8 | 正しい書き出しを拒まない：同じ区分に2つの作成が重なり、`stateVersion` の順と日時の順が逆になった並び。看護師が記録した後に職種を外れた。管理栄養士が食物アレルギーを記録した |
| PB-9 | 乱数で操作の順を入れ替えた往復（種を固定して3本。患者2人・医療機関2つ）で、PB-1・PB-2 と、台帳の件数と有効な件の数の一致が成り立つ |
| PB-10 | 生成器で架空の患者とアレルギーを入れた医療機関を書き出し、空の DB に取り込める（30.7） |

**PB-5 の細工**

| 細工 | 符号 |
| --- | --- |
| 件の患者だけ／版の患者だけ／件を指す台帳の行の患者だけを、同じ医療機関の別の患者にする | `reference.patient_mismatch` |
| 件の患者・版の件・台帳の件を、書き出しにない ID にする | `reference.missing` |
| アレルギーの版の区分を、薬から食物にする | `patients.background_section_mismatch` |
| 件の `requestId` を別の件と同じにする | `value.duplicate` |
| 件の版を全部消す | `patients.background_without_versions` |
| 途中の版を消す／`prevStatus` を偽る | `patients.background_version_sequence_broken` |
| 取り消した件の後に版を足す／服用終了から服用中に戻す | `patients.background_version_transition_invalid` |
| 「変わりない」の版の薬名を変える／取り消しの版の原因を変える／訂正の版で `endedPeriod` を変える | `patients.background_carried_content_changed` |
| 台帳の途中の行を消す／「なし」の行を別の患者に付け替える／前の件数を偽る | `patients.background_state_sequence_broken` |
| 件数1の後の「なし」／アレルギーの「変わりない」 | `patients.background_state_event_invalid` |
| **アレルギーの件と版を残したまま、その区分の台帳を「なし（確認済み）」の1行に替える** | `patients.background_ledger_mismatch` |
| 取り消しの台帳の行だけを消す（区分の最後の行）／台帳の行の件を、同じ区分の別の件にする／台帳の行の職員か日時だけを変える | `patients.background_ledger_mismatch` |
| 逆向き：台帳を残して、取り消しの版だけ・服用終了の版だけを抜く（服用終了の後の取り消しを抜いたものは、有効な件の数が変わらないので、この照らしでしか止まらない） | `patients.background_ledger_mismatch` |
| 原因を201文字・空・制御文字入り・前後に空白つきにする／ほかの種類の空白だけにする／コードの項目に値を入れる／知らない符号にする | `value.invalid` |
| 薬のアレルギーの記録者を管理栄養士に、既往歴の記録者を医事職員にする（件・版・台帳をそろえて） | `role.not_held_at_time` |

受入テストは `Issue609PatientBackgroundExportTests.cs`（PB-1〜4・6〜10）と `Issue609PatientBackgroundTamperTests.cs`（PB-5）。逆向きの細工・ほかの種類の空白・知らない符号と、止まらないこと（最後の訂正の版だけを抜いたもの）の固定は、実装の PR が足した `Issue609PatientBackgroundTamperImplementationTests.cs` にある。

**実装の PR で直す試験**

| 場所 | 直すこと |
| --- | --- |
| `TenantExportTableCatalog.cs` | 5表を `KnownGap` から `Same` に移す。`KnownGap` は使う表がなくなるので、種類・補助・説明の文ごと消す（新しい漏れを逃がす先を残さない）。網の試験 `TenantExportTableCoverageTests` は変えずに通る |
| `TenantExportTestBase.cs` | `InScope` に5表を足す（書き出さない列はなし）。共通の場面 `SeedScenarioAsync` に、5表のどれにも行ができる記録を医師で足す |
| `TenantExportRoundTripTests.cs` | `ExpectedKeys` に5つのファイル。`AssertReferencesClosed` に、5表の患者・件・職員の参照。形の版の数 |
| `Issue345FormatVersionTests.cs` | 5つのファイルと目録の行を除き、1つ前の版に下げる道具を足し、今の連なりの先頭（main では `MakeVersion28`）から先に呼ぶ。足さないと、古い版の試験がすべて「知らない項目の種類」で落ちる |
| 形の版の数を固定した試験 | `Issue434ExportTests`・`Issue345FormatVersionTests`・`Issue531PreinterviewExportTests`・`Issue534LabReviewExportTests`・`Issue538NutritionRecordExportTests`・`Issue556LegacyOtherWithoutNoteTests`・`TenantExportRoundTripTests` の7か所（着手の時点で `git grep` し直す） |
| `Issue554DiseaseExportTests.cs`・`Issue612InsuranceExportTests.cs`・`TenantExportRoundTripTests.cs` の `excluded` の期待値 | **変えない。** (a) を採るので、`auth_history`・`settings` の2つのまま。#609 の受入条件の3つ目が例に挙げた直しは要らない |

**壊して確かめる**（実装の PR。落ちた試験の名前を PR 本文に書く）：(1) (D) の対応を外す → PB-5 の「なし」に替える細工が入る。(2) 版の患者の照らしを外す → 符号が変わって PB-5 が落ちる（DB の外部キーでも止まる二重の守り）。(3) (F) の操作を区分によらず `allergy.record` にする → PB-8 の管理栄養士が落ちる。(4) 書き出しから台帳を落とす → PB-1・PB-3 が落ちる。

**実装の後に動かして確かめること**：架空の患者を入れて作り直した開発用 DB で、画面からアレルギーを記録し、1人を「なし（確認済み）」にする。書き出して空の DB に取り込み、管理者を戻して（6.3節）、帯・アレルギーの欄・既往歴の欄が元と同じに見えることを画面で確かめる。

### 30.9 実装の PR で直す文書

| 文書 | 直すこと |
| --- | --- |
| この文書 | 4.2 の5表の行を「書き出す（形の版N）」に。4.2 の末尾の漏れの段落を消す。5.4 に版の履歴の行。30.6 の版の番号 |
| `docs/operations/information-assets.md` | 3.5 の5表を「漏れ」から「書き出す」に。2.3 の「漏れ」の印の行を消す |
| `patient-background.md` | 2.1・12節の書き出しの行を、実装済みに |
| `synthetic-patients.md` | 3.2 の生成器の職員の職種（30.7） |
| `docs/requirements/hazards.md` | 下の候補を新しい番号で足す（2026-12-23 の main と #1076 では HZ-316 が空き。着手の時点で確かめる）。HZ-302・HZ-303・HZ-401・HZ-404 の「確かめている試験」に、PB の試験の名前を足す |

危険事象の候補：**移行・復元で、アレルギー・既往歴・他院の処方薬が欠ける、別の患者の記録として入る、または「なし（確認済み）」として入る**。

- 害：取り込み先で、禁忌の薬を避ける根拠がないまま処方する。記録があったことを知らないまま、確かめたつもりになる。
- 対策：30.1 の (a)、30.4 の (A)〜(D)、古い版の知らせと「未確認」（30.6）。
- 残る危険：値をそろえた細工（30.4 の最後）。古い版の書き出しだけが残った医療機関では、聞き直すまで記録が戻らない。知らせは運用者の出力にしか出ず、診察する職員の画面には出ない。

### 30.10 失敗したときの扱いと、未決事項

失敗したときは 10節のとおり。二重の取り込みは、医療機関の ID・コードで拒む（6.2節の3）。

1. **元の DB で台帳と件の数が既に食い違っている患者がいる医療機関**（`patient-background.md` 14節の、500 になる状態）：書き出しは成功するが、取り込みは `patients.background_ledger_mismatch` で全体を拒む。通常の操作では作られないので、黙って入れずに拒む。直す運用の手順は、同 14節の未決事項と一緒に本番前に決める。引っ越しの手順書（`docs/operations/moving.md` 6節）に、元を止める前に空の DB へ取り込んでみる予行を入れ、拒まれることに先に気づけるようにした。
2. **古い版から取り込んだことを、診察する職員にどう伝えるか**：**今は画面に出さず、運用者の出力と、版ごとに入らないものを全員に紙で知らせる手順で伝える**と決めた（#1633。理由・比べた案・見直す条件は `docs/operations/moving.md` 15節）。

## 31. 文書と様式を範囲に足す（#550）

`documents.md` 11節で決めた21の表（A・B の17と、C の印刷・交付・渡し方・設定の変更の記録。`documents.setting` は変更の記録から作り直すので書き出さない）を、すべての列（医療機関の ID を除く）で書き出す。部分は `documents` で、`orders` の後に取り込む（差し込みの出所の予診・検査結果・病名・処方が先に入っている必要がある）。列の一覧は `DocumentsPortability.cs` の `Tables` の1か所に置き、表の列とちょうど同じであることを試験が照らす。

**入れる順**：様式 → 欄・選択肢・検査の項目 → 様式の版（番号順）。文書の行 → 文書ごとに試みの順で、下書き（確定の印なし）→ 欄・選択・差し込み → 破棄 → 版の欄・選択・差し込み → 版 → 知らせの確かめ → 下書きの確定の印。渡し方 → 印刷 → 交付 → 取消。最後に設定の変更の記録と、そこから作り直す今の設定。封のトリガーは外さない。

**拒む規則**（出力はファイル・行・項目・規則の符号だけ。見つからない ID と、別の医療機関の ID は同じ規則）：

| 確かめ（`documents.md` 11節） | 規則の符号 |
| --- | --- |
| X1：受付・文書・下書き・版・子の行・印刷・交付の患者が同じ。交付の受付の患者も同じ | `documents.encounter_patient`・`documents.document_patient`・`documents.document_missing`・`documents.draft_missing`・`documents.version_missing` |
| X2：差し込みの出所がその患者の値で、写しの列が出所のとおり。文は作り方の版（`text_schema`）が今と同じときだけ照らし、知らない版は拒む | `documents.source_not_of_patient`・`documents.source_copy`・`documents.text_schema_unknown` |
| X3：血圧の上と下が、同じ予診の版の収縮期と拡張期 | `documents.blood_pressure_pair` |
| X4：欄が受ける出所・単位、欄と選択の行が様式と過不足ない、値の書き方、日付は手で入れた・直した値だけ、様式の決まり（API と同じ関数）。渡し方の決まりと、窓口で手渡しを使わないにしていないこと | `documents.source_field`・`documents.source_unit`・`documents.content_fields`・`documents.content_choices`・`documents.value_source`・`documents.manual_value`・`documents.value_date_not_allowed`・`template.*`・`documents.template_*`・`documents.handover_method`・`documents.handover_method_required`・`documents.handover_method_missing` |
| X5：版の中身と確定した下書きの中身が同じ、要約値が作り直した値と同じ、版の番号が1から続く | `documents.version_content`・`documents.content_sha256`・`documents.content_schema_unknown`・`documents.version_sequence`・`documents.version_draft`・`documents.base_version`・`documents.finalized_version` |
| X6：書いた・確定した・取消した・破棄した・確かめた・差し込んだ職員が、その時点で医師。印刷・交付の職員が、その時点で `document.print` を持つ職種。様式を書いた職員がこの医療機関の職員 | `documents.staff_not_physician`・`documents.staff_cannot_print`・`documents.staff_missing` |
| X7：写した元が同じ患者の療養計画書の、同じ符号の写せる欄で、輪にならない。確かめた知らせの相手がその文書のもの。取消は最新の版だけで、書きかけが残っていない | `documents.copied_from`・`documents.copied_from_cycle`・`documents.notice`・`documents.cancelled_version`・`documents.cancelled_with_draft` |
| X8：患者の基本情報・医療機関の情報の版がある。印刷・交付で確かめた基本情報の版は、この患者の版で、氏名が確定の時点と違い、生年月日が同じ。「刷ってあった」交付には、渡すための印刷の行がある。印刷の種類・目的・確かめの組。文書の入口で受けた文字の決まり（写しの列と、設定を変えた理由には、元の入口より厳しくしないよう、DB に入らない文字だけを拒む） | `documents.demographics_version`・`documents.facility_version`・`documents.text_characters`・`documents.acknowledged_demographics`・`documents.handover_not_printed`・`documents.print` |
| 同じキー（ID、番号の組）の行の重なり。設定の変更の記録が読めて、途切れない。小さい整数の列の範囲 | `value.duplicate`・`value.out_of_range`・`documents.setting_invalid`・`documents.setting_history_inconsistent` |

**残る危険**：下書きと版の、手で書いた文を同じように書き換え、要約値も作り直した細工は見分けられない（要約値は鍵のない SHA-256 で、書き出しの署名ではない。HZ-308 の残りと同じ）。写しと出所の照らしは、出所の側も同じように書き換えた細工には効かない。

**試験**：往復・細工・別の医療機関の ID は `Issue550ExportTests`、当たった規則の符号と、要約値も作り直した細工は `Issue550PortabilityRuleTests`、見えない文字の入った写しの往復は `Issue550ReviewFixTests`。C の表の往復・細工・別の医療機関の ID は `Issue550PrintExportTests`、当たった規則の符号は `Issue550OutputRuleTests`。

## 32. 職員の利用状態と変更の履歴を範囲に足す（#84）

`staff-administration.md` 14節のうち、実装A（利用状態と、今ある穴）の分。版36。

**書き出すもの**：利用者の行の4項目（`usageStatus`・`usageRevision`・`credentialRevision`・`lastLoginAt`）と、`access.user_usage_change` の全列（医療機関の ID を除く）。履歴は ID の順に並べる。

**入れる順**：利用者 → 職員 → 職種の変更の履歴 → 利用状態の変更の履歴 → 医療機関の届け出た情報の版。履歴の ID・版番号・時刻・理由は書き出しのまま入れる（版番号は利用者ごとなので、DB 全体の連番を動かさない）。`credential_revision` は、書き出しの値に1を足して入れる（取り込みは資格情報を捨てて再発行を待つ状態にするため。承認待ちの申請は、実装Bで、これによって承認できなくなる）。

**拒む規則**（出力はファイル・行・項目・規則の符号だけ。理由の文と氏名は出さない）：

| 確かめ | 規則の符号 |
| --- | --- |
| 管理者の職種を持ち、利用状態が有効な利用者が1人以上いる | `access.no_admin` |
| 利用状態が知られた値、版番号が0以上（履歴の版番号は1以上）、`credentialRevision` が上限（版38から 1,000,000,000。`staff-administration.md` 14節）以下、理由が空白だけでなく500文字以下 | `value.invalid`・`value.out_of_range`・`value.required` |
| 履歴の ID と、「利用者と版番号」の組が重ならない（行をまとめる前に見る） | `value.duplicate` |
| 履歴の対象・操作した利用者が、書き出しの中にいる | `reference.missing` |
| 行為者の種類と操作した利用者・承認の種類の組が正しい（管理者なら利用者があり、運用者なら利用者がなく、承認の種類も運用者） | `access.usage_actor_mismatch` |
| 移り変わりが決めた5つのどれかで、停止を経ない無効化と無効からの戻しは、承認つき（版38から）か運用者の行だけ | `access.usage_transition_not_allowed` |
| 承認の種類・申請の ID・承認者の組が正しい（承認の要らない行と運用者の行は、申請も承認者もない。版38から、承認つきの行を34節の規則で受け付ける） | `access.usage_approval_unknown` |
| 履歴が版番号1から飛ばず、最初の「前」が有効で、「後」と次の「前」がつながり、最後の「後」と版番号が利用者の行と同じ。履歴のない利用者は有効・版0 | `access.usage_history_inconsistent` |

**確かめないもの**：操作した利用者がその時点で管理者だったか（`staff-administration.md` 14節の表にない。職種の変更と利用状態の変更が同じ時刻に並ぶと、正しい書き出しを拒みうる）、履歴の時刻の前後（時計が戻った場合を拒まない）、`lastLoginAt` と登録日時の前後。

**試験**：受入 `Issue84UsageExportTests`（往復、利用状態を足す前の版の書き出し、`access.no_admin`、履歴の食い違い10件、取り込みの後の再発行と解除）、実装 `Issue84UsageImportRulesTests`（規則の符号と項目、運用者の行の往復）。表の範囲は `TenantExportTableCoverageTests`、形の版は版の数の試験。

## 33. 記録の版の印刷を範囲に足す（#550 の D）

`documents.md` 7.4.4 の2つの表（刷った事実と、刷ったときに生きていた検査結果の結び付け）を、すべての列（医療機関の ID を除く）で書き出す。欠けると、復元した後に結び付けが取り消されても、紙が外に出たことが刷った医師に知らされない。部分は `records` で、記録の版と引用の後に入れる。結び付けの照らしは、検査結果が入った後に `orders` の取り込みの中で行う（`IPortableRecordPrintCheck`）。

| 確かめ | 規則の符号 |
| --- | --- |
| 印刷の ID が重ならない。1つの印刷に、同じ報告の行が2つない | `value.duplicate` |
| 版がその記録のもの。結び付けの行の印刷がある | `reference.missing` |
| 印刷の患者が記録の患者、結び付けの行の患者が印刷の患者 | `reference.patient_mismatch` |
| 目的が知っている符号。様式の版と枚数が1以上 | `value.invalid`・`value.out_of_range` |
| 刷った職員が、**刷った時点で**医師（記録の種類によらない） | `role.not_held_at_time` |
| 結び付けの行の報告が、刷った版の引用にある | `records.print_link_not_quoted` |
| 結び付けが検査結果の中にある | `reference.missing` |
| 結び付けが、その報告・その患者のもの | `orders.record_print_link_mismatch` |
| 引用した検査結果の報告なのに結び付けの行がないなら、その報告の、その患者への結び付けの取消が1つ以上ある | `orders.record_print_link_missing` |

取消の知らせの既読の照らし（`orders.lab_result_ack_not_reviewer`。26節）では、その結び付けが生きているときに刷った医師も、知らせの相手に数える。

**拒まないもの**：後で取り消された結び付け、後で職種の変わった職員、取り消されている間に刷ったので結び付けの行がない印刷（後で結び付け直されていてもよい）。時刻の前後は比べない（別々のトランザクションの時刻は、正しい書き出しでも逆になりうる）。

**残る危険**：刷った後に取り消された報告では、結び付けの行だけを落とした細工を見分けられない（「取り消されている間に刷った」正しい形と同じになる）。結び付けの番号を、同じ報告・同じ患者の別の回のものに替えた細工も拒まない。印刷の行を、結び付けの行ごと落とした細工（刷ったことが消える）と、刷った職員を、その時点で医師だった別の医師に替えた細工（後の取消の知らせが、刷った医師でなくその医師に出る）も見分けられない（PR #1237 のセキュリティ R2）。書き出しの署名は 12節の4。

**試験**：往復・細工・別の医療機関は `Issue550RecordPrintExportTests`、当たった規則の符号と版36の読みは `Issue550RecordPrintRuleTests`。

## 34. 権限の変更の申請と承認を範囲に足す（#84 の実装B）

`staff-administration.md` 14節のうち、実装B（申請と承認）の分。版38。申請・決定は、すべての列（医療機関の ID を除く）を書き出す。欠けると、取り込んだ先で、誰が権限の変更を承認したかをたどれなくなる。

**入れる順**：利用者 → 職員 → 申請 → 決定 → 職種の変更の履歴 → 利用状態の変更の履歴。履歴が、申請と決定を外部キーで指すため。申請・決定の ID・時刻・理由は書き出しのまま入れる。承認待ちの申請は、取り込みで申請者の `credential_revision` が1つ進むので、初めから「申請した人が変わった」になり、承認できない（出し直す）。

| 確かめ | 規則の符号 |
| --- | --- |
| 申請の ID、決定の申請の ID が重ならない。1つの申請を指す履歴が2つない（どれも、行をまとめる前に見る） | `value.duplicate` |
| 種類・結果が知っている符号。求める職種が空でなく、前と違う。期限が申請の時刻より後。理由が空白だけでなく500文字以下で、保存できない文字がない | `value.invalid` |
| 種類ごとの項目の有無（`staff-administration.md` 5.3 の表） | `access.staff_change_fields_mismatch` |
| 対象の職員・申請した人・決めた人・申請が、書き出しの中にいる | `reference.missing` |
| 申請者の3つの版番号と、申請したときの対象の版番号が、今の版番号以下（先の番号を通すと、番号が追いついたときに承認待ちへ戻る） | `access.staff_change_revision_ahead` |
| 決定の申請者が申請と同じ。承認の種類・却下の理由・自分か別の人かの組が正しい | `access.staff_change_decision_mismatch` |
| 職種の変更の承認の種類・申請の ID・承認者の組が正しい | `access.role_change_approval_unknown` |
| 承認を持つ履歴が、承認された申請とその決定に合う（種類・対象・前後・申請者・承認者・承認の種類と、下の「申請の版番号」）。承認された職種・無効化・戻しの申請に、適用した履歴が1つある | `access.staff_change_history_mismatch` |
| 職種の変更を申請した人と承認した人が、その変更の直前に管理者だった（番号の順で見る） | `role.not_held_at_time` |
| 職員の `rolesRevision` が、職種の変更の履歴の行数と同じ | `access.roles_revision_mismatch` |

**申請の版番号**（申請に写した「前」の版番号と、履歴の行の番号）：承認の側が「前提が変わった」とする条件（`staff-administration.md` 4.3）と同じにする。食い違うと、正しい操作でできた書き出しを取り込めない。

- 職種の変更：申請の版番号の、ちょうど次の変更。
- 無効化・無効からの戻し：申請の版番号より後の変更で、間に「無効にした・無効から戻した」行がない。停止・解除は、間にいくつあってもよい（無効化を申請した後に、急いで停止してから承認するのは正しい操作）。

**確かめないもの**：兼務・権限の設定の承認済みの申請に対の履歴があるか（行き先の履歴が範囲外）、申請と決定の時刻の前後、決定が期限の前か、申請者が今も管理者か、無効化・戻しを承認した人のその時点の職種（32節と同じ理由）。

**試験**：受入 `Issue84ApprovalExportTests`（往復、足す前の版、食い違い19件、資格情報の版番号の上限）、実装 `Issue84ApprovalImportRulesTests`（規則の符号と項目、時計が戻った書き出し、申請と承認の間に停止・解除を挟んだ無効化の往復、間に無効・戻しを挟んだ細工）。

## 35. 職員を登録した人を範囲に足す（#84 の実装C）

`staff-administration.md` 14節のうち、実装C（登録）の分。版39。`access.staff` に `registeredBy`（API で登録した管理者の利用者ID）を足す。欠けると、取り込んだ先で、誰がその人を登録したかをたどれなくなる（NFR-010 の3）。

| 確かめ | 規則の符号 |
| --- | --- |
| 登録した人が、書き出しの中にいる | `reference.missing` |
| どの利用者にも、対応する職員がある（版によらず確かめる。利用者の行の `id` を指す） | `access.user_without_staff` |

**確かめないもの**：登録した人の、登録した時点や今の職種（正しい書き出しを、時計の戻りや古い版のために拒まない）。氏名・利用者IDの、登録の口だけの決まり（氏名の40文字・見えない文字・共有を思わせる利用者ID。前からいる人の書き出しを戻せなくなる）。

**書き出さないもの**：`register_request_id`（取り込んだ先では、前の送り直しは新しい登録として扱われ、利用者IDの重なりで断られる）、`access.second_factor_change`（2つ目の要素の登録・再登録・解除の記録。鍵は持たない。追記だけで残す記録なので、`auth_event` と同じく範囲の外（目録の `scope.excluded` の `auth_history`）とし、移った先で欠けることが目録で分かるようにする。範囲に足すかは M4 で決める。12節の1）、資格情報の状態（`not_issued` の人も、取り込むと `awaiting_reissue` になる）。

**試験**：受入 `Issue84RegistrationExportTests`（登録と承認の間に別の操作を挟んだ往復13とおり、どの状態の人も残る往復、指す人のいない細工、足す前の版、登録の口なら断る氏名・利用者IDの往復）、実装 `Issue84RegistrationImportRulesTests`（職員の行を1つ抜いた書き出し）。

## 36. 診療科の版と変更の記録を範囲に足す（#1635）

版40。欠けると、取り込んだ先で、誰がいつ診療科の名前や使う／使わないを変えたかをたどれなくなる。

| 確かめ | 規則の符号 |
| --- | --- |
| 変更の記録の診療科と、変えた人が、書き出しの中にいる | `reference.missing` |
| 版の番号は1以上。記録がない診療科は版1。記録は版ごとに1つで、版は診療科の版以下。追加の記録は版1だけ。最後の記録は今の版で、名前・並び順・使う／使わないが今の値と同じ | `reception.department_history_mismatch` |
| 変えた人は、変えた時点で設定を変える権限があった | 職員の権限の確かめ（3.3節の (B)） |

## 37. 検査の依頼番号と連番を範囲に足す（#1629 の1つ目）

`specimen-collection.md` 8節のうち、番号の分。版41。採取・無効・取り違えの3つの表は、#1629 の2つ目の実装が足す。

| スキーマ.表 | 項目の種類 | 項目 | 並べ方 |
| --- | --- | --- | --- |
| `orders.lab_order_number` | `orders/lab_order_number.ndjson` | `labOrderId`、`number`（検査用の数字を含む数。`K` は付けない）、`issuedAt` | `number` |
| `orders.lab_order_number_counter` | `orders/lab_order_number_counter.ndjson` | `lastBody`（連番の最後の本体。医療機関に0行か1行） | |

| 確かめ | 規則の符号 |
| --- | --- |
| 指示が書き出しの中にある | `reference.missing` |
| 指示に確定した版がある（下書きだけの指示に番号はない） | `orders.lab_order_number_not_finalized` |
| 1つの指示に番号は1つ。同じ番号が2つない。連番の行は1つまで（どれも、行をまとめる前に見る） | `value.duplicate` |
| 番号が範囲の中で、検査用の数字が合う | `value.invalid` |
| 確定した版のある指示に、必ず番号がある（取消した指示を含む） | `orders.lab_order_number_missing` |
| 番号の本体が、1から欠けずに続く | `orders.lab_order_number_sequence_broken` |
| 連番が、番号の本体の最大（＝番号の行の数）と同じ。番号が1つもなければ、連番の行もない | `orders.lab_order_number_counter_mismatch` |
| 自動の結び付けが、依頼番号で返った報告では、指す指示・患者番号・生年月日・性別・カナ・採取日のすべてで合う（20.5 の (L)。カナの分を足した） | `orders.lab_result_auto_link_mismatch` |

連番に上限を置く形は採らない。上限ちょうどを受けた後の確定が、次の取り込みで拒まれるため（#394・#1257 と同じ形）。欠けないことを求めれば、行の数より大きい連番は入らず、上限に届かない。

**確かめないもの**：番号を付けた時刻（`issuedAt`）と、番号の順・確定の時刻の前後。番号の順は連番の行のロックを取れた順で、時刻はトランザクションの開始なので、同時の確定では正しい書き出しでも逆になる。

**残る危険**：欠けないことの照らしは、復元や破棄で番号が欠けたときに、正しい書き出しを拒む。欠けを作る操作は今はない。作るときに緩め方を決める（`specimen-collection.md` 12節の7のセキュリティ R8。本番前）。

**試験**：受入 `Issue1629OrderNumberExportTests`（往復、版40、細工18種）、版の鎖 `Issue345FormatVersionTests.MakeVersion40`。
