# M3 の会計連携の残り：レセコンの受付の持ち主、受付の結び付け、送信と照会の形、チケットの切り方

- チケット：#423（リスクA。ADR-0035 の設計メモ。この設計メモそのものは実装しない。実装は 9節のチケット）。#429（BL-3）の着手前の設計として 6.2.1・6.4.1〜6.4.3・6.6 を足した
- #431（BL-5）の着手前の設計として 12節を足した
- #542（M3-13 会計の結果と「会計済み」）の着手前の設計として 14節を足した
- 土台の設計メモ：`docs/specs/visit-flow.md`（5.3・6.5・6.6・7.3〜7.5・10.5・10.6・13節）、`docs/specs/billing-link.md`（#246 の細部）。**この設計メモは、ADR-0035 の決定を当てて両方の設計メモから変えるところと、M3 の会計連携の残りの形を決める。** 食い違ったときは、10節に挙げたものだけがこちらを正とする
- 画面：`docs/specs/billing-link-m3-ui.md`（BL-3 の画面。6.3・6.4 の「画面設計担当」とした文言・案内の表し方と、画面から要るものの要望（その 10節））
- 関連するADR：ADR-0035（この設計メモの決定）、ADR-0006、ADR-0014、ADR-0023
- 関連する調査：`docs/research/weborca-mock-comparison.md`（#275。以下「報告」）、`docs/research/orca-weborca-api.md`、見本 `tests/fixtures/weborca/`
- 要求：REQ-501〜505、REQ-103 の4、REQ-104
- 危険事象：HZ-106、HZ-107、HZ-108、HZ-111、HZ-306

## 1. 目的と利用場面

#275 で、M2.5 の会計連携の前提（ZERO が受付を持ち、診察後に来院を送る）は、ORCA の受付画面を使わない運用でだけ成り立つと分かった。ADR-0035 は、レセコンの受付の持ち主を医療機関ごとの設定で1つに決め（`zero`・`receipt_system`）、ZERO の受付とレセコンの受付を「受付の結び付け」で対応させ、照会で見つけた受付は内容を比べてから受理と読むと決めた。この設計メモは、それを表・API・部品の口に落とし、M3 の会計連携の残り（REQ-501〜505）を受入条件の書けるチケットに切る。

| 誰が | いつ・どんな状況で | 何をする | この設計で特に守ること |
| --- | --- | --- | --- |
| 管理者 | 医療機関の使い始め | レセコンの受付の持ち主を選び、医師・診療科の対応表を作る | 持ち主は1つ。対応のない医師・診療科の受付は送らない |
| 医事職員（`zero` の医療機関） | 診察が終わった受付 | 今のとおり来院を送る（受付時刻・医師コードつき） | ORCA の受付画面でも受け付けてしまったら、送る前の確かめ（6.1）か照会の比べ（「相違」）で止まり、受理にならない。会計済み・保険組合せ違いの受付でも止まる |
| 医事職員（`receipt_system` の医療機関） | 患者がレセコンの受付画面で受け付けられた後 | レセコンの受付を ZERO の受付に結び付ける（または、レセコンの受付から ZERO の受付を作る） | レセコンの受付の患者（氏名カナ・生年月日）と ZERO の患者を並べて確かめてから作る・結び付ける。合わなければ止める。ZERO から来院を送らない |
| 医事職員 | 記録・指示の確定の後 | 診療行為・病名（中途データ）を送る | 結び付けのない受付は送らない。送った後に記録が変わったら印が付く |

## 2. 受入条件との対応（#423）

| #423 の受入条件 | 満たす所 |
| --- | --- |
| (a)(b)(c) を並べ、選んだものと理由、持ち主が2つになる形を止める方法 | ADR-0035 の選択肢・決定2・6・根拠 |
| 受付時刻を足し照会を1件に絞る／医師・診療科の対応表を前に出す／2つ目の受付の照会の絞り方 | ADR-0035 の決定4、この設計メモの 4・5・6節 |
| 「別の内容の受付がすでにある」ときに比べるか | ADR-0035 の決定5（比べる）、この設計メモの 5.3・6.2 |
| visit-flow.md 10.5・10.6、billing-link.md の該当の節を直す。コード・DB の変更は別のチケット | 10節（両方の設計メモに直しを入れた）、9節のチケット |
| 模擬の相手の直しを別のチケットに | 9節の BL-2 |
| REQ-501〜505 をチケットに切る | 9節 |
| Notion 03 との関係 | ADR-0035 の「Notion 03 との関係」 |
| HZ-106・107・111・306 の対策に置き場を書き足す | `docs/requirements/hazards.md` の各行（8節に要約）。PR #435 の臨床安全のレビューで HZ-108 にも新しい入口を足した |

## 3. 比べた案と選んだもの

ADR-0035 の選択肢と根拠のとおり。設計メモで決めた細部：

| 論点 | 採用 | 採らなかった案と理由 |
| --- | --- | --- |
| 受付の結び付けの置き場 | BillingLink の表 `billing_link.visit_link`（4.1）。`zero` では来院の送信の受理・照会の一致で、`receipt_system` では職員の操作で行を足す | Reception の受付の表に相手の受付IDの列を足す：Reception がレセコンの識別子を知ることになり、連携の部品の境目（ADR-0023 決定6）が崩れる。`zero` だけなら送信の結果の行から決まるが、2つの形で中途データの送信の前提を1つの表で確かめたい |
| 内容を比べる場所 | BillingLink（部品は相手の値を返すだけ） | 部品の中で比べる：レセコンを替えるたびに比べる規則を書き直すことになり、模擬の相手と ORCA の部品で規則がずれうる |
| 「相違」を状態の新しい値にするか | 新しい値 `conflict` | `unknown` に含める：照会し直しても解けず、レセコンの側の作業が要ることが画面で分からない。`rejected` に含める：送り直すと16で「不明」に戻る遠回りになる（送り直しは、レセコンの受付を取り消した後だけ意味がある） |
| 医師・診療科の対応の多対一 | 1対1（対応の今の表に両向きの一意制約） | ZERO の2つの診療科を ORCA の1つの診療科に寄せる：ZERO で別の診療科の2つの受付が ORCA で同じ鍵になり、2つ目が16で止まる。要るとなったら、同じ日の2つ目の受付の扱い（6.3）と一緒に見直す |
| 新しい必須の列を既存の行にどう当てるか | 列は NULL を許して足し、「来院の送信の新しい行では非NULL」を `NOT VALID` の CHECK で縛る（既存の M2.5 の架空の行は検査しない。新しい行と UPDATE には効く。表は INSERT・SELECT だけなので UPDATE はない） | 所有者の移行で既存の行を埋める：受付時刻は Reception の表にあり、BillingLink の移行が他のモジュールの表を読むことになる（ADR-0002）。列を NOT NULL にして既存の行を消す：確定版の表を消すことになる |

## 4. データモデル（visit-flow.md 5.3、billing-link.md 5節への足し算）

すべての表は `tenant_id` を持ち、ADR-0015 の行単位のセキュリティ（`FORCE`）と照会の共通フィルタの対象にする。表の性格は `DatabasePrivilegeRules` と起動時の確かめに同じPRで載せる（lessons の #259）。CHECK は、NULL になれる列を NULL にした行を当てて拒まれることを試験で確かめる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。

### 4.1 足す表

| 表 | 性格 | `zero_app` の権限 | チケット |
| --- | --- | --- | --- |
| `billing_link.physician_link` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-1 |
| `billing_link.physician_link_current` | 保存期間あり（いまの対応） | SELECT、INSERT、UPDATE（付け替え。`tenant_id`・`staff_id` を書き換えさせないトリガーを所有者が作る） | BL-1 |
| `billing_link.department_link` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-1 |
| `billing_link.department_link_current` | 保存期間あり（いまの対応） | SELECT、INSERT、UPDATE（同上、`department_id`） | BL-1 |
| `billing_link.visit_link` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-3 |
| `billing_link.receipt_visit_list_view` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-3 |

`physician_link`（医師の対応の記録。`patient_link` と同じ形）：`id`、`tenant_id`、`staff_id`（`StaffId`。非NULL）、`receipt_physician_code`（非NULL、`^[0-9A-Za-z]{1,20}$`）、`linked_at`・`linked_by`、`replaces_link_id`（付け替えなら前の行。NULL 可）、`reason`（`replaces_link_id` があれば非NULL：`CHECK ((replaces_link_id IS NULL) = (reason IS NULL))`）。`UNIQUE (tenant_id, id, staff_id, receipt_physician_code)`（送信の4列の外部キーの参照先）。

`physician_link_current`：主キー `(tenant_id, staff_id)`、`link_id`（4列の外部キーで `physician_link` に結ぶ）、`receipt_physician_code`（`UNIQUE (tenant_id, receipt_physician_code)`。1つの医師コードに1人）。

`department_link`・`department_link_current`：同じ形で、`department_id`（Reception の `DepartmentId`）と `receipt_department_code`（`^[0-9A-Za-z]{1,10}$`、`UNIQUE (tenant_id, receipt_department_code)`）。

- 対応づけるとき、ZERO の職員が医師の職種を持つこと（`IStaffDirectory.HasPhysicianRoleAsync`。利用停止・無効の医師も通す：止める前に診た受付をレセコンへ送るには符号が要り、その人が今ログインできるかとは関係がない。#84、`staff-administration.md` 15節）、診療科が実在すること（Reception の公開の読み）を確かめる。
- 付け替えは理由つきで、送信の行は送ったときの対応の記録（`physician_link_id`・`department_link_id`）を指したまま残る。

`visit_link`（受付の結び付け。ZERO の受付とレセコンの受付の対応。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `encounter_id` | `uuid` | 非NULL。`UNIQUE (tenant_id, encounter_id)`（1つの ZERO の受付に1つ） |
| `patient_id` | `uuid` | 非NULL |
| `patient_link_id`・`external_patient_number` | | 非NULL。`submission` と同じ4列の外部キーで `patient_link` に結ぶ（HZ-106） |
| `service_date` | `date` | 非NULL |
| `receipt_department_code` | `text` | 非NULL |
| `external_visit_ref` | `text` | 非NULL、`^[0-9A-Za-z_-]{1,40}$`。`UNIQUE (tenant_id, service_date, external_visit_ref)`（1つのレセコンの受付に1つ。ORCA の受付ID は日ごとの通し番号なので日と組にする） |
| `owner` | `text` | 非NULL、`CHECK (owner IN ('zero','receipt_system'))`（結び付けたときの持ち主の設定の値。ADR-0035 決定2） |
| `source_attempt_id` | `uuid` | `owner = 'zero'` なら非NULL（受理か一致した照会の試行。`FOREIGN KEY (tenant_id, source_attempt_id) REFERENCES billing_link.submission_attempt_result (tenant_id, attempt_id)`。参照先に `UNIQUE (tenant_id, attempt_id)` を足す）。`receipt_system` なら NULL：`CHECK ((owner = 'zero') = (source_attempt_id IS NOT NULL))` |
| `linked_at`・`linked_by` | | 非NULL（`zero` では結果を書いたトランザクションの時刻と、送信を始めた職員） |

- M3 では結び付けを外す・付け替える操作を作らない（両向きの一意制約で足りる）。レセコンの側で受付が取り消された・変えられたことは照合（REQ-504。BL-6）で見つける。外す操作が要るとなったら、`visit_link_current` を足して患者の対応と同じ形にする。
- `zero` の結び付けは、結果の行（`accepted`、または比べて一致した `found`）を書くトランザクション2で同時に足す（BillingLink の中だけ）。

`receipt_visit_list_view`（レセコンの受付の一覧を見た記録。6.4 の閲覧の記録の中身。追記だけ。#429 の【設計判断】）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー `(tenant_id, id)`。監査の記録の `target_id` になる |
| `tenant_id` | `uuid` | 非NULL |
| `service_date` | `date` | 非NULL。一覧の要求の `date`（見た日付）。見た時刻（監査の `occurred_at`）とは別 |
| `patient_filter_id` | `uuid` | NULL 可。患者の絞り込み（`?patientId=`）で引いたときのその患者ID |
| `shown_patient_count` | `integer` | 非NULL、`CHECK (shown_patient_count >= 0)`。示した ZERO の患者の人数（重なりを除く） |
| `unmatched_row_count` | `integer` | 非NULL、`CHECK (unmatched_row_count >= 0)`。示した行のうち、患者の対応のない行の件数（患者の絞り込みのときは、示した行がその患者の行だけなので 0） |
| `viewed_at` | `timestamptz` | 非NULL。既定 `now()`（DB の時計。行はアプリが SQL で足し、時刻を入れない） |
| `viewed_by` | `uuid`（`StaffId`） | 非NULL。一覧を返した職員 |

- 氏名カナ・生年月日・患者番号・レセコンの受付の識別子は持たない（誰を見たかは監査の記録の `patient_id` でたどる。監査に中身を写さない決まりと同じ）。
- `patient_filter_id` は患者IDの専用の型（`PatientId`）で受け渡す（素の Guid にしない）。
- 監査の記録の対象の種類は `receipt_visit_list_view`（`target_type`）。6.4 の閲覧の記録のとおり、この行と監査の記録を同じトランザクションで書く。

### 4.2 既存の表に足す列と制約

`billing_link.submission`（BL-1・BL-3）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `visit_time` | `time(0)` | NULL 可（M2.5 の行）。ZERO の受付の `accepted_at` を `Asia/Tokyo` で表した時刻（visit-flow.md 13節の1 の時間帯）。秒を0にした分の単位（6.2.1。BL-1 の行は秒まで入っている） |
| `physician_link_id` | `uuid` | NULL 可（M2.5 の行）。`FOREIGN KEY (tenant_id, physician_link_id, attending_physician, physician_code) REFERENCES billing_link.physician_link (tenant_id, id, staff_id, receipt_physician_code)` |
| `department_link_id` | `uuid` | NULL 可（M2.5 の行）。`department_id` 列を足し、`FOREIGN KEY (tenant_id, department_link_id, department_id, department_code) REFERENCES billing_link.department_link (tenant_id, id, department_id, receipt_department_code)` |
| `department_id` | `uuid` | NULL 可（M2.5 の行） |
| `owner` | `text` | NULL 可（M2.5 の行）。`CHECK (owner IS NULL OR owner IN ('zero','receipt_system'))` |

- 既存の `CHECK (physician_code IS NULL)` を外し、`CHECK (physician_code IS NULL OR physician_code ~ '^[0-9A-Za-z]{1,20}$')` に置き換える。
- 新しい行の必須を縛る：`CHECK (kind <> 'visit_registration' OR (visit_time IS NOT NULL AND physician_code IS NOT NULL AND physician_link_id IS NOT NULL AND department_link_id IS NOT NULL AND department_id IS NOT NULL AND owner IS NOT DISTINCT FROM 'zero')) NOT VALID`。`kind` は非NULL なので左の項は NULL にならない。右の項は `IS NOT NULL` と `IS NOT DISTINCT FROM` だけで組み、NULL にならない（`owner = 'zero'` と書くと `owner` が NULL の行で CHECK が素通りする。lessons）。`NOT VALID` は既存の行を検証しない（M2.5 の架空の行が残る）が、新しい行には効く。`VALIDATE CONSTRAINT` は流さない（移行のコメントと試験にこの意図を書く）。
- `department_code` は、新しい行では対応表の値（レセコンの診療科コード）、M2.5 の行では ZERO の診療科の符号（visit-flow.md 10.5 の仮の扱い）。`department_link_id IS NULL` の行が M2.5 の行。
- 来院の送信の一意の索引（`(tenant_id, external_patient_number, service_date, department_code) WHERE kind = 'visit_registration' AND generation = 1`）は変えない（6.3）。visit-flow.md 6.5 の手順5（同じ日・同じ診療科の 409）の照らし合わせも、送る診療科コード（対応表の値）で行う。
- 中途データの送信（`kind = 'medical_data'`。BL-4）は、`visit_link_id`（非NULL。`visit_link` への外部キー）を持つ。中途データの列と明細の表は BL-4 の設計で決める（visit-flow.md 10.5）。→ 決めた：`docs/specs/billing-medical-data.md` 4節（#430）。

`billing_link.submission_attempt_result`（BL-3）

- `outcome` に `'found_different'` を足す。試行の種類との組：`mode = 'inquire' AND outcome IN ('found','found_different','not_found','unknown')`。
- `CHECK ((outcome IN ('accepted','found','found_different')) = (external_visit_ref IS NOT NULL))`（見つかった別の受付の識別子も、職員がレセコンで探せるよう残す。結び付けには使わない）。
- `different_items text[]`：`CHECK ((outcome = 'found_different') = (different_items IS NOT NULL))`、`CHECK (different_items IS NULL OR (cardinality(different_items) >= 1 AND different_items <@ ARRAY['physician','department','visit_time']::text[]))`。相手の値そのもの（医師コード・時刻）は残さない（何が違うかが分かれば、職員はレセコンの画面で確かめられる）。

### 4.3 設定（ADR-0014）

| キー | 型 | 既定 | 読めないときの値 | 区分 |
| --- | --- | --- | --- | --- |
| `billing_link.receipt_visit_owner` | 列挙 `zero`・`receipt_system` | `zero` | 最後に有効だった値、なければ既定 | 安全設定（変更の記録・差の一覧） |

- 定義は BillingLink の中（`internal`）。ほかのモジュールは読まない。
- 変えられるのは、設定の変更の操作 `settings.update`（今の REQ-701 の表では管理者だけ）を持つ職員だけにする（ほかの設定と同じ口。この設定のための操作は足さない）。変えると送信の流れの守り（6.1 の送る前の確かめ、`receipt_system` の 409）の向きが変わるので、医療機関が権限の設定で管理者以外に `settings.update` を与えるときも、変更は ADR-0014 の安全設定として記録され、差の一覧に出る（PR #435 のセキュリティのレビューの推奨4）。
- 設定の変更の画面と運用の手引きに、`zero` のときは ORCA の受付画面で受付を作らない運用にすることを書く（ADR-0035 決定2）。

## 5. 部品の口（`IReceiptSystemAdapter`）の変更

```csharp
public sealed record ReceiptVisitSubmission(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, EncounterId Encounter,
    ExternalPatientNumber Patient, DateOnly ServiceDate, TimeOnly VisitTime,          // 足した（BL-1。#427）
    ReceiptDepartmentCode Department, StaffId AttendingPhysician,
    ReceiptPhysicianCode Physician,                                                    // string? から型に（BL-1）
    ReceiptVisitKind VisitKind, int FinalizedRecordCount);

public sealed record ReceiptVisitQuery(
    TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    TimeOnly VisitTime, ExternalVisitRef? KnownRef);                                   // 足す（BL-2。#428）

// 照会の結果：Found(ExternalVisitRef Ref, ReceiptVisitFacts Facts)、NotFound、Unknown(...)
public sealed record ReceiptVisitFacts(ReceiptPhysicianCode? Physician, ReceiptDepartmentCode Department, TimeOnly? VisitTime);

// BL-2（#428。模擬の相手と組C）で口に足し、BL-3（receipt_system の形、zero の送る前の確かめ、照合）で使う
Task<ReceiptVisitListOutcome> ListVisitsAsync(ReceiptVisitListQuery query, CancellationToken ct); // 日ごとのレセコンの受付の一覧（会計済みも含む全受付）
// ReceiptVisitListOutcome：Listed(IReadOnlyList<ReceiptVisitListItem> Items)、Unknown(...)
public sealed record ReceiptVisitListItem(
    ExternalVisitRef Ref, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    ReceiptVisitFacts Facts,
    ReceiptPatientIdentity? PatientIdentity);   // 相手が返す患者の識別情報（氏名カナ・生年月日。6.4）
public sealed record ReceiptPatientIdentity(string? NameKana, DateOnly? BirthDate, ReceiptSex? Sex); // ToString() は値を伏せる。性別は #1636 で足した
public sealed record ReceiptVisitListQuery(TenantId Tenant, DateOnly ServiceDate);   // TenantId は必ず持つ
Task<ReceiptMarkOutcome> MarkAwaitingBillingAsync(ReceiptVisitMark mark, CancellationToken ct);  // 「会計待ち」の印（BL-4 で使う）
// 患者の照会 FindPatientAsync と、部品が省ける照会の申告 DescribeTraits は #1636 で足した（orca-adapter.md 4.1）
```

- `ReceiptPhysicianCode`：`^[0-9A-Za-z]{1,20}\z`、`ToString()` は値を伏せる（billing-link.md 4.2 の値の型と同じ決まり）。
- 部品は、`KnownRef` があればそれで探し（照会の鍵と合う受付だけ。6.6）、なければ鍵と `VisitTime`（分の単位。6.2.1）で探す。鍵に複数の受付があって `VisitTime` で1件に絞れないときは、どれかを選んで `Found` にせず、`Unknown(AmbiguousMatch)` を返す（どの受付が ZERO の送信のものか言い切れない）。`UnknownCause` に `AmbiguousMatch` を、結果の表の `unknown_cause` の CHECK に `'ambiguous_match'` を足す。
- `Found` の `Facts` の項目が相手の応答にないときは `null` で返し、BillingLink は「比べられない項目」を違いとして扱う（`different_items` に入れる）。合っていると推して受理にしない。
- `ListVisitsAsync` の約束：会計済みの受付も含め、その日の受付をすべて返す（ORCA の部品は受付一覧の class=03。報告 2.4 の d3）。一部だけを返すことはせず、読み切れなければ `Unknown` を返す（6.1 の送る前の確かめは「一覧にない」を「相手に受付がない」と読むので、欠けた一覧を `Listed` にしない）。
- `ListVisitsAsync` は `ReceiptVisitListQuery.Tenant` の医療機関の受付だけを返す。模擬の相手も医療機関ごとに分けて返し、組C に「別の医療機関の受付を一覧に返さない」台本を置く（BL-2。分けずに返すと、6.1 の送る前の確かめが別の医療機関の受付で 409 になり、6.4 の一覧に別の医療機関の患者の氏名カナ・生年月日が出る。PR #435 のセキュリティのレビューの推奨1）。
- 取り消された受付は一覧に返さない（ORCA の部品は、受付一覧に取消済みが出るなら除いて返す。7.2 で確かめる）。6.1 の送る前の確かめは、取り消された受付を数えない（数えると、レセコンの側で取り消した後も送り直しが止まり続ける。PR #435 のコードのレビューの推奨2）。
- 部品は、相手が返す患者の識別情報を境目で検証する。`NameKana` は長さと使える文字を Patients の氏名カナの検証と同じ規則で確かめる。外れた行は落とさず、その行の `NameKana` だけを `null` にして返す（行の受付の識別子・患者番号・診療日・診療科が検証を通っていれば、6.1 の送る前の確かめはその行を数え、6.4 では `not_comparable` で止まるので、安全側は保てる）。外れた値は分類だけをログに出す（値は出さない）。1人のカナが ZERO の規則に合わない（半角カナ・記号など。ORCA と ZERO で使える文字が違えば毎日起きうる）だけで一覧全体を `Unknown` にすると、その日の `zero` の送信がすべて 503 で止まり、職員が ORCA で手入力をしやすくなる（持ち主が2つになる運用を誘う）ため。受付の識別子・患者番号・診療日・診療科のどれかが検証を通らない行が1つでもあれば、今のとおり一覧全体を `Unknown(MalformedResponse)` にする（その行を数えられず、欠けた一覧を `Listed` にしないため）。値がないだけのときも `null` で返す（`not_comparable` になる）（PR #435 のセキュリティのレビューの推奨2、臨床安全の再レビューの推奨2）。検証の規則は、Patients の氏名カナの検証を公開の口として出して使う（写すと規則がずれる。PR #435 のセキュリティの再レビューの推奨2）。口の形と、検証を部品の戻り値を受け取る BillingLink の境目で行うことは 6.4.3 で決めた。
- 口の形を変えるので、模擬の相手と契約の試験（組C）を同じチケット（BL-1・BL-3）で直す。

## 6. 手順と API

### 6.1 対応表（BL-1）

- `GET/POST /api/billing/physician-links`、`GET/POST /api/billing/department-links`（作る・理由つきで付け替える）。権限は新しい操作 `billing.mapping.manage`（既定は管理者。REQ-701 の表に行を足す。閲覧は `billing.operate.view` を持つ職種）。監査 `billing_link.physician_linked`・`department_linked`。
- 来院の送信（visit-flow.md 6.5）のトランザクション1の手順4の後に足す：担当医の対応がなければ 409 `physician-link-missing`、診療科の対応がなければ 409 `department-link-missing`（何も書かず、部品も呼ばない。REQ-501 の5）。手順5（同じ日・同じ診療科）は対応表の診療科コードと ZERO の診療科の両方で照らす（6.6 の最後の行。PR #456 の申し送り）。手順6で `visit_time`・`physician_code`・各対応の記録の ID・`owner = 'zero'` を写す。
- どの持ち主の値で分けるか（ADR-0035 決定2・7）：初めての送信は医療機関の今の設定の値で、送り直し（「拒否」「相違」から）と照会（「不明」「相違」から）は送信の行に写した `owner` の値で分ける。送り直しと照会は今の設定を見ない。
- 初めての送信で、今の設定が `receipt_system` なら、手順1の後に 409 `visit-registration-not-used`（BL-3）。今の設定が `zero` でも、受付に結び付けがあれば同じ 409（結び付けの形のまま進める。決定2。止める条件は次の項の式と同じ）。
- 送り直し（「拒否」「相違」から）と照会（「不明」「相違」から）も、受付に結び付けがあれば 409 `visit-registration-not-used` で止め、送る前の確かめも部品も呼ばない（何も書かない）。行に写した `owner` が `zero` でも止める。1つの受付に送信と結び付けを並べないため（ADR-0035 決定2。PR #435 の臨床安全の再レビューの必須1）。止める条件は **「その受付（`encounter_id`）に `visit_link` の行が1つでもあれば止める」** で、`owner` で絞らない。ADR-0035 決定2・7 の同じ条件はこの式を指す。「拒否」「相違」「不明」の送信には自分の受理で足した結び付けがない（結び付けは受理か一致した照会で足す）ので、この単純な式で自分を止めることはない。
- 結び付けの確かめは、初めての送信・送り直し・照会のどれも、外への呼び出しの前（素早く断るため。ロックなしの読み）と、トランザクション1で受付の行をロックした後（`IEncounterProgress.LockAsync`。billing-link.md 6.0 のロックの順）の2回行う。6.4 の結び付けも同じ受付の行をロックしてから送信の行の有無を見るので、送信と結び付けが同時に進んでも、どちらか一方だけが通る。
- 送る前の確かめ（ADR-0035 決定7。BL-3）：初めての送信（今の設定が `zero`）と、「拒否」「相違」からの送り直し（行に写した `owner` が `zero`。今の設定が `receipt_system` に変わっていても通る）では、トランザクション1の前（外への呼び出しはトランザクションの外。ADR-0023 決定6）に `ListVisitsAsync`（その日）を呼ぶ。同じ患者番号（患者の対応の今の値）・同じ診療日・同じレセコンの診療科コード（対応表の値）の受付のうち、この医療機関の `visit_link` のうち `owner = 'zero'` の行（ZERO の送信の受理か一致した照会で足した行）に `(service_date, external_visit_ref)` で載っていないもの（取り消された受付は一覧に出ない。5節）が1つでもあれば、409 `receipt-visit-exists-elsewhere`（本文に見つかった件数と、相手の受付の識別子。患者の情報は返さない）で止め、台帳にも相手にも何も書かない。会計済みか、保険組合せが何かは見ない（ORCA の16 はそれらの受付を見ないので、ここで止める）。
  - 数えないのは `owner = 'zero'` の結び付けに載った受付（ZERO 自身が送って相手に作った受付）だけにする。`owner = 'receipt_system'`（6.4 で職員の操作で足した行）に載った受付は数える。こうしないと、設定を `receipt_system` に変えた後に、「拒否」の送信のある受付 E と同じ来院のレセコンの受付 R1 から 6.4 の「作る」操作で別の ZERO の受付 E2 を作ると（E2 に R1 の結び付けができる。E そのものへの結び付けではないので 6.4 の手順3 では止まらない）、E の送り直しが R1 を数えず、R1 が会計済みか保険組合せ違いなら ORCA は16 を返さず2つ目の受付を作る（ADR-0035 決定7。PR #435 の臨床安全の再レビュー（776c0ed）の必須1）。正しい流れは失わない：職員が結び付けたレセコンの受付と同じ患者・日・診療科で ZERO から送るのは、M3 では同じ日・同じ診療科の2つ目の来院で、送らない形だから（6.3 の2つ目の受付）。
  - 一覧が `Unknown` なら 503 `receipt-visit-list-unavailable`（何も書かない）。確かめられないまま送らない。
  - 「不明」からの送り直しは照会が先（今のとおり）なので、この確かめを通らない。
  - 確かめと送信の間（数秒）に ORCA で受け付けられた場合：同じ保険組合せ・会計前なら16 →「不明」→ 照会 →「相違」で止まる。保険組合せ違い・会計済みなら止まらず、照合（BL-6）で見つける（ADR-0035 決定6）。
  - 監査には、止めたことと件数だけを残す（相手の受付の識別子はログに出さない）。

#### 6.1.1 対応表の API の細部（#427 の実装で決めた）

- `POST /api/billing/physician-links` の本文は `{staffId, receiptPhysicianCode, reason}`、`POST /api/billing/department-links` は `{departmentId, receiptDepartmentCode, reason}`。成功は 201 で、いまの対応の1行を返す。`GET` は `{items: [...]}`（医師は `staffId`・`displayName`・`userId`（利用者ID）・`usageStatus`（利用状態）・`receiptPhysicianCode`・`linkedAt`・`linkedBy`、診療科は `departmentId`・`departmentCode`・`departmentName`・`receiptDepartmentCode`・`linkedAt`・`linkedBy`）。
- 400：符号の形、ID の形、有効な医師でない職員（医師の職種がない・いまの医療機関にいない・存在しない）、実在しない診療科（いまの医療機関にない）、付け替えの理由がない・空白だけ・200文字を超える・制御文字（改行・NUL・タブなど）を含む。最初の対応づけの `reason` は使わない（記録の CHECK が「付け替えでなければ理由は NULL」）。
- 409：`receipt-physician-code-in-use`・`receipt-department-code-in-use`（符号がいまほかの職員・診療科の対応にある）、`physician-link-unchanged`・`department-link-unchanged`（同じ符号への付け替え）。同時の要求で一意制約に当たったら、1回だけやり直して 400・409 にする（5xx にしない）。
- 付け替えは、いまの対応の行をロックしてから、前の記録を指す記録（理由つき）を足し、いまの対応の `link_id` と符号を書き換える。いまの対応の `tenant_id`・職員・診療科の書き換えはトリガーが SQLSTATE `ZB001` で拒む。
- 監査 `billing_link.physician_linked`・`department_linked` は患者を持たず、対象は足した対応の記録（対象の職員・診療科・符号・付け替えの理由は記録の行から辿る）。操作した利用者は監査の行の利用者。
- 対応づける画面（#1641。会計連携の設定）：2つの `POST` の本文に `expectedReceiptCode`（画面で見ていた今のコード。対応なしは null。**省いたときも null**）があり、いまの対応と違えば 409 `physician-link-changed`・`department-link-changed`（何も書かない）。別の管理者が先に変えた対応を黙って上書きしない。この確かめは、理由の確かめ・同じ符号の 409 より先に行う。画面の一覧は `GET /api/billing/mappings`（`billing.mapping.manage`。管理者は `billing.operate.view` を持たないので別の口にする）：`{departments: [{departmentId, name, active, link}], physicians: [{staffId, displayName, userId, usageStatus, isPhysician, link}]}`。診療科は使わないものも含む全部（表示の順）、医師は医師の職種を持つ職員の全部（利用停止・無効も含む）と、対応があるが職種を外れた職員（表示名、利用者ID の順）。`link` は `receiptDepartmentCode`・`receiptPhysicianCode` と `linkedAt`・`linkedBy`（なければ null）。対応を外す口はない。
- 開発の初期データ（`--seed-dev-data`）は、医師の利用者すべてに `D0001` からの医師コードを、有効な診療科すべてに ZERO と同じ符号を対応づける（架空の値）。

### 6.2 照会と内容の比べ（BL-3）

- 照会（billing-link.md 6.2）の手順6で、送信の行の患者番号・診療日・診療科・受付時刻（と、前の試行で分かった相手の受付の識別子があればそれ）で `FindVisitAsync` を呼ぶ。
- 手順7で `Found` なら、送信の行の `physician_code`・`department_code`・`visit_time` と `Facts` を比べる。全部合えば `found` を書き、同じトランザクションで `visit_link` を足す。1つでも違えば `found_different` と `different_items` を書く。合っているのに相手の受付がすでに別の ZERO の受付に結び付いている（`visit_link` の一意制約の違反。ZERO の中では鍵ごとに送信は一つなので起きないはずの組）ときは、結び付けを足さず `unknown`（原因 `ambiguous_match`）を書き、分類だけをログに出す。
- ZERO の受付の側が重なる場合（受理（`accepted`）か一致した `found` を書くトランザクション2で、その受付にすでに `visit_link` の行がある。6.1・6.4 の確かめで起きないはずの組）：トランザクション2は受付の行をロックした後、`visit_link` を足す前にその受付の結び付けの有無を読む。あれば `visit_link` を足さず、結果を `unknown`（原因 `encounter_already_linked`。`UnknownCause` と結果の表の `unknown_cause` の CHECK に足す）で書き、受理と読まない。分類だけをログに出し（相手の受付の識別子は出さない）、監査に `billing_link.visit_link_conflict`（受付・患者ID）を残す。一意制約（`UNIQUE (tenant_id, encounter_id)`）は最後の守りで、先の読みをすり抜けて違反になったときも、トランザクションをやり直して同じ扱いにする（例外のまま 500 にして結果を書かずに残すと、期限の後に「不明」として照会に回り、照会は 6.1 の確かめで 409 になるので、職員に原因が見えない）。このとき相手には受付ができている（受理なら新しい受付）ので、照合（BL-6）の「レセコンにだけある受付」に出る。職員はレセコンの側でその受付を取り消す。この「不明」は、照会・送り直しが 6.1 の結び付けの確かめで 409 になるので、それ以上進まない（画面は原因を示す。文言は画面設計担当）。照合（BL-6）の一覧には、この受付に `encounter_already_linked` の「不明」があることを示す印を出す（相手にできた受付の取消を促すため。PR #435 の臨床安全の再レビューの推奨2）。BL-8 の自動の再送・照会の試し直しは、原因が `encounter_already_linked` の「不明」を対象にしない（試しても 409 で進まず、回数を使い切って誤った知らせを出すため。PR #435 のコードのレビューの推奨）。
- M2.5 の行（`physician_link_id` が NULL。架空のデータだけ）は、照会・送り直しを 409 `legacy-submission` で受けない（部品の口が医師コード・受付時刻を必須にするため。比べずに受理と読む経路を残さない）。連携の状態は今のまま台帳から決めて出す。
- 照会を受ける条件（billing-link.md 6.2 の手順4）を「今の状態が `unknown` か `conflict`」に広げる。送り直し（同 6.3）の表に「`conflict`：できる」を足す（レセコンの受付を取り消した後に送る場合）。取り消していなければ、送り直しは送る前の確かめ（6.1）で 409 `receipt-visit-exists-elsewhere` になり、部品を呼ばない（16 までは届かない）。照会と送り直しが `zero` の形で進むかは、送信の行に写した `owner` で決める（6.1）。

#### 6.2.1 受付時刻を比べる細かさ（11節の6。#429 で決めた）

**決定：送る受付時刻も、比べる受付時刻も、分の単位にそろえる。** 送信（`ReceiptVisitSubmission.VisitTime`）と送信の行の `visit_time` は、受付の `accepted_at` を `Asia/Tokyo` で表した時刻の秒を0にした値（例 `08:55:17` → `08:55:00`）にする。照会の比べ（6.2 の手順7）と、照会を1件に絞るとき（5節の部品の約束）は、両方の側の時刻の秒を0にしてから比べる。

| 案 | 正しい送信が「相違」になる場合 | 別の受付を同じと読む場合 | 根拠のある経路か |
| --- | --- | --- | --- |
| 秒まで送り、秒まで比べる（BL-1 の今） | ORCA が送った秒を落とす・丸めると、毎回「相違」になる（職員が「相違」を見慣れる。PR #435 の臨床安全の推奨2） | ない | 確かめていない（秒つきで送った見本がない） |
| 秒まで送り、分で比べる | ORCA が秒を丸める（切り捨てでなく）と、秒が30以上の送信で「相違」になる | 同じ患者・日・診療科・医師で、同じ1分の中の2つの受付（実際にはない） | 一部（ORCA が自分で付けた受付時刻は秒を持つ。見本 m7 の `17:53:15`。送った秒を保つかは確かめていない） |
| **分で送り、分で比べる（採用）** | ない（秒を0にして送った時刻はそのまま返る） | 同上 | ある（見本 o2・o3：送った `08:55:00` がそのまま返る） |

- 失うもの：ORCA の側の受付時刻が ZERO の受付時刻より最大59秒早く見える。会計と請求に受付の秒は使わないので害はない。ZERO の受付の時刻（`accepted_at`）そのものは秒より細かいまま残る。
- 同じ1分の中に同じ鍵の受付が2つあれば、照会は1件に絞れず `unknown`（`ambiguous_match`）になる（安全側）。
- 部品の約束（5節）に足す：部品は `VisitTime` を分の単位で照らす。ORCA の部品（M4）も、相手が返す時刻の秒を落としてから照らす。模擬の相手も同じにする。
- BL-1 の今の作り（`BillingOperations.VisitTimeOf` が秒まで）と試験 M3B-02 の期待値（秒まで）を、BL-3 でこの決定に合わせて変える。期待値を変えるのは設計の変更によるもので、緩めではない。PR に理由（この節）を書き、試験の変更として独立のレビューを受ける（CLAUDE.md の3）。既存の行（開発の架空のデータ）に秒のある `visit_time` が残っても、比べるときに両方の秒を0にするので扱いは変わらない。CHECK は足さない。
- 見直す条件：7.2 の WebORCA の確かめで、ORCA が送った秒を保つと分かっても、この決定は変えなくてよい（分の細かさで足りる）。ORCA が分の単位でも時刻を変える（例：5分刻みに丸める）と分かったら見直す。

### 6.3 連携の状態（billing-link.md 6.4 の表に足す）

| 最後の試行 | 結果 | 状態 |
| --- | --- | --- |
| `inquire` | `found_different` | `conflict`（「相違：レセコンに内容の違う受付がある」。`differentItems` を一緒に返す） |

- `BillingLinkStatus` に `Conflict` を、`BillingLinkStatusView` に `DifferentItems`（`Conflict` のときだけ値を持つ）を足す。受付一覧・画面B・REQ-502 の4 の絞り込みに出し、受理・不明と同じ見た目にしない（画面の文言は画面設計担当）。
- 同じ日・同じ診療科の2つ目の受付（ADR-0035 決定4）：M3 は今の 409 と印（`sameDayVisitSubmittedElsewhere`）のまま。M4 で緩めるときの条件は「1つ目の受付が会計確定済み（REQ-502 の3）」「一意の索引の鍵に `visit_time` を足す」「照会は受付時刻か受付の識別子で絞る」の3つをそろえること。`receipt_system` では2つ目のレセコンの受付を2つ目の ZERO の受付に結び付ける（6.4）。中途データの同じ日・同じ診療科の2回目（ORCA のエラー80。報告 2.4 の #9）の扱いは BL-4 の設計で決める。→ 決めた：`docs/specs/billing-medical-data.md` 4.1・6.4（#430）。
- 会計の結果の照会（14節）は、収納情報が受付の識別子も受付時刻も持たないので「照会は受付時刻か受付の識別子で絞る」を満たせない。代わりに、同じ鍵の来院がレセコンの側にも ZERO の側にも1つだけのときだけ伝票を受付のものと読む（14.4 の表の10・11）。M4 で2つ目の来院を緩めるときも、この照らしは外さない（#542、PR #570 のコードのレビューの必須1）。

### 6.4 `receipt_system` の受付の受け取りと結び付け（BL-3）

- 権限（REQ-701。`PermissionTable` の今の行で、`billing.operate` は医事職員、`billing.operate.view` は医師・看護師・医事職員、`appointment.manage` は受付の窓口の職種）：

| 口 | 要る操作 | 確かめる場所 |
| --- | --- | --- |
| レセコンの受付の一覧 `GET /api/billing/receipt-visits` | `billing.operate` | 終点の `RequireOperation`。結び付けの作業のための一覧で、その日の全患者の識別情報（レセコンの側と ZERO の側）を患者を1人に絞らずに返すので、見る操作（`billing.operate.view`）には広げない |
| 既存の ZERO の受付への結び付け `POST /api/encounters/{encounterId}/receipt-visit-link` | `billing.operate` | 終点の `RequireOperation` |
| レセコンの受付から ZERO の受付を作る | `billing.operate` と `appointment.manage` の両方 | `billing.operate` は終点の `RequireOperation`。`appointment.manage` は、Reception に足す受付を作る公開の口（6.4.1 の `IEncounterCreation.AuthorizeAsync`。作る `CreateAsync` はこの確かめで得た印がないと呼べない）の中で、呼び出した職員（引数で受け取る `StaffId`）について `IStaffDirectory.CanStaffPerformAsync` で確かめる。この `StaffId` は、BillingLink の終点が認証済みの職員から取って渡すもので、要求の本文から取らない（本文から取ると、`billing.operate` だけを持つ職員が別の職員の ID を入れて確かめを越えられる。PR #435 のセキュリティの再レビューの推奨1）。ほかのモジュールから呼ばれても受付の窓口（`POST /api/encounters`）と同じ認可を通すため。持たなければ 403 で、拒否の記録（`IAuthorizationDenialLog`）を残し、何も書かない（トランザクションを始める前に確かめる） |

- どの口も、403 のときは拒否の記録を残し、中身を返さず、部品も呼ばない（今の BillingLink の口と同じ）。
- 一覧の閲覧の記録：一覧を返すたびに、行に示した ZERO の患者（患者の対応があった行）ごとに患者IDを閲覧の記録に残す（「一覧を見た」だけにしない。lessons の「検索や一覧の監査」）。対応のない行（レセコンの側の識別情報だけを示した行）は件数を残す。どの記録にも、見た日付（本文の `date`）を残す（一覧は過去の日も引けるので（6.4.2）、日付を変えながら過去の受付の識別情報を集めたことを、後から日付ごとに追えるようにする。PR #459 のセキュリティのレビューの推奨2）。
  - 置き場所（#429 の【設計判断】）：見た日付と件数は監査の表（`audit.audit_entry`）に列を足さず、BillingLink の追記だけの表 `billing_link.receipt_visit_list_view`（4.1）に1回の一覧につき1行置く。監査には、その行を対象（`target_type` = `receipt_visit_list_view`、`target_id` = 行のID）にした `billing_link.receipt_visits_listed` を、示した ZERO の患者ごとに1件（`patient_id` = その患者）と、患者なしの1件（対応のない行の件数と、0件の一覧を見たことの記録。件数は表の行にある）積む。患者なしの1件は条件をつけず**毎回**積む（示した患者がいて対応のない行がない一覧でも、表の行と患者なしの記録を残す。表から監査へも、監査から表へも、1回の一覧が必ずたどれるようにするため。PR #463 のレビューの推奨1）。表の行と監査の記録は、一覧の応答を返す前の1つのトランザクションで書く（ADR-0012 の1・2。書けなければ一覧を返さない）。
  - 理由：監査の記録には出来事と対象のIDだけを置き、中身は各モジュールの履歴の表に置く決まり（`audit-integrity-chain.md` 3.1・12.2）と、`care.source_patient_lookup`（`fhir-read-api.md` 9節）の前例に合わせる。監査の表に列を足すと、ハッシュ値を計算する並べ方の版（`format_version`）を上げ、連鎖の共通部品・検証・すべてのモジュールの記録に手が入るが、ここで要るのは1つの操作の付帯の値だけなので見合わない。
  - 調べ方：「誰がどの日付の一覧を見たか」は、表を `service_date` で引き、行のIDで監査の記録を照らす。「この患者がどの日付の一覧で示されたか」は、監査の記録を `patient_id` と操作の種類で引き、`target_id` で表の行の `service_date` を読む。

- 画面が要る項目（`billing-link-m3-ui.md` 10節。#429 の実装PRで足した）：一覧の各行に、患者の対応がある行だけ、その患者のその日の取消でない ZERO の受付（`zeroEncounters`：受付ID・受付時刻・診療科・担当医・来院の種類・状態・結び付けの有無 `linked`・来院の送信の有無 `submitted`・レセコンの受付と同じ診療科か `sameDepartment`）を付ける（10節の1。過去の日も返す。見せる範囲は行の ZERO の患者と同じで、閲覧の記録はその患者ごとの記録が覆う）。レセコンの診療科コード・医師コードは、対応から引いた ZERO の診療科（ID・名前）・医師（職員ID・表示名）を添える（`receiptDepartment`・`receiptPhysician`）。受付一覧の会計連携（`BillingLinkStatusView`）と画面B の台帳の応答に、会計連携の形 `mode`（`submission`・`receipt_visit_link`）と結び付けの有無 `linked`、不明の原因 `unknownCause` を足し、画面B には結び付けの中身 `visitLink`（識別子・持ち主・結び付けた日時と職員）を足す（10節の2・5）。形は、送信の行があれば送信の形、なければ結び付けの持ち主、どちらもなければ今の設定で決める（6.1 の順）。持ち主の設定の今の値は `GET /api/billing/settings`（`billing.operate.view` か `settings.read`）で読む（10節の6。表示の補助だけで、守りはサーバーの 409）。
- `GET /api/billing/receipt-visits?date=YYYY-MM-DD`：部品の `ListVisitsAsync` を呼び、その日のレセコンの受付を返す。各行に、相手が返した患者の識別情報（`receiptIdentity`：氏名カナ・生年月日・性別。性別 `sex` は #1636 で足した。`male`・`female` だけで、相手が返さない・読めない値は `null`。相手の生の文字を写さない。権限と閲覧の記録は変わらない）、患者番号から引いた ZERO の患者（患者の対応があるときだけ。患者ID・患者番号・氏名・カナ・生年月日・同じ読みの患者の有無・同一人物の疑いの印の有無。閲覧の記録は上の項のとおり）、2つの識別情報が合うか（`identityMatch`：`match`・`mismatch`・`not_comparable`）、結び付いた ZERO の受付の有無を付ける。保存はしない（一覧は毎回相手から読む。相手が止まっていれば 503 で「取得できなかった」と出し、空の一覧と区別する。REQ-510 の3 と同じ考え）。
- 患者の識別情報の照らし合わせ（HZ-108。作る・結び付けるの両方に当てる）：
  - **性別も比べる**（#1636 で足す。`orca-adapter.md` 4.1）：両方が男か女で、違えば `mismatch`。どちらかにない・ZERO が「その他」「不明」なら比べず、下の2項目だけで決める（`not_comparable` にしない）。
  - 比べるのは生年月日と、カナの読みの鍵（Patients の重複の候補と同じ正規化。REQ-202 の3。Patients の公開の読みに、患者の今の版の読みの鍵と生年月日を返す口を足す）。どちらかが違うときは `mismatch`、比べられないとき（レセコンの側のカナ・生年月日が欠ける、ZERO の患者の側のカナ・生年月日が欠ける、どちらかの側でカナの読みの鍵が作れない）は `not_comparable` とし、どちらも作る・結び付けるを 409 `receipt-patient-identity-mismatch` で止める（何も書かない。職員の確かめでは越えられない。患者の対応の誤りを疑い、対応を直してから行う。付け替えの口は M3 の 5.3）。 #1636 から性別も比べる：両方が男か女で、違えば `mismatch`。どちらかに性別がない・ZERO が「その他」「不明」なら、性別は結果に使わない（`orca-adapter.md` 4.1、OR-29）。
  - 合っていても、画面は2つの識別情報を並べて示し、職員が確かめた印 `identityConfirmed: true` を本文に入れて送る。ないときは 400（画面を通らない呼び出しで確かめを省かせない。画面での並べ方は画面設計担当）。
  - サーバーは、トランザクションの外で部品から相手の受付を読み直し（`ListVisitsAsync` の該当の行）、その値で比べる（画面が送った値は使わない）。
- `POST /api/encounters/{encounterId}/receipt-visit-link`（既存の ZERO の受付に結び付ける。本文：`patientId`、`serviceDate`、`externalVisitRef`、`identityConfirmed`。冪等は中身で決める。6.4.2）：
  1. 本文の `patientId` と受付の患者が違えば 409 `record-context-mismatch`（送信・照会と同じ守り。画面が別の患者を開いたまま残っている場合。何も書かない）。
  2. トランザクションの外で相手の受付を読み直し、上の識別情報の照らし合わせを行う。
  3. トランザクションで受付をロックし（`IEncounterProgress.LockAsync`）、その受付に来院の送信の行（`kind = 'visit_registration'`。どの状態でも、`owner` が何でも、M2.5 の行も）が1つでもあれば 409 `visit-registration-exists` で止める（何も書かない。ADR-0035 決定2。1つの受付に送信と結び付けを並べない。PR #435 の臨床安全の再レビューの必須1）。ロックなしの読みで同じ確かめを手順1の前にも行い、素早く断る。続けて、患者番号（患者の対応の今の値）・診療日・診療科（対応表の値）が合うことを確かめて `visit_link` を足す。合わなければ 409 `receipt-visit-mismatch`（何も書かない）。医師の違いは止めず、応答に印を返す。応答には結び付けた ZERO の受付の患者（患者番号・氏名）を返し、画面は完了の知らせに出す（HZ-108 の受付の窓口と同じ）。
- レセコンの受付から ZERO の受付を作る操作（二重入力を減らす）：BillingLink が Reception の公開メソッド（受付を作る口。Reception に足す）を同じトランザクションで呼び、`visit_link` を足す。患者は患者の対応から決め、対応がなければ作らない（先に対応づけを求める）。本文に画面が開いていた ZERO の患者の `patientId` を入れ、対応から引いた患者と違えば 409 `record-context-mismatch`。上の識別情報の照らし合わせを通す。同一人物の疑いの印のある患者では、受付の窓口と同じく `identityLinkAcknowledged` がなければ 409 `identity-link-acknowledgement-required`（REQ-103 の7。Reception の受付を作る規則を同じ口で通す）。応答と完了の知らせに患者を出す。予約との結び付け（ADR-0031）は Reception の受付を作る規則のまま。口の形・予約との結び付け・ロックの順は 6.4.1。作った受付の結び付けは `owner = 'receipt_system'` なので、同じ患者・日・診療科のほかの受付の `zero` の送信・送り直しは、6.1 の送る前の確かめでこのレセコンの受付を数えて 409 `receipt-visit-exists-elsewhere` になる（送信のある受付と同じ来院から別の受付を作っても、二重の受付にならない。ADR-0035 決定7）。
- 監査：結び付け・作成のたびに `billing_link.receipt_visit_linked`（患者ID、照らし合わせの結果）を残す。止めた 409 `receipt-patient-identity-mismatch` も患者IDつきで残す（誤った対応を管理者が見つける手がかり）。
- 通知（ORCA の PushAPI）での受け取りは M4 の ORCA の部品で足す。M3 は職員が一覧を開いたときの照会だけ。

#### 6.4.1 レセコンの受付から ZERO の受付を作る口（#429 で決めた）

ZERO の受付を作るのは Reception で、受付の作成の規則（同じ日・同じ診療科、同一人物の疑いの印、予約からの受付、冪等キー）はすべて Reception の中にある。BillingLink はレセコンの受付を読み、患者・診療科を決め、Reception の公開メソッドを同じトランザクションで呼び、`visit_link` を足す。Reception の受付の窓口（`POST /api/encounters`）と同じ規則を、同じコードで通す。

**比べた案**

| 案 | 採るか | 理由 |
| --- | --- | --- |
| A. Reception の受付の窓口の HTTP の口を、画面が2回呼ぶ（受付を作る → 結び付ける） | 採らない | 2つの要求の間で止まると、結び付けのない受付が残る。識別情報の照らし合わせと受付の作成が別のトランザクションになり、照らし合わせの後に患者の対応が変わっても気づけない |
| B. BillingLink が Reception の表に直接書く | 採らない | 他のモジュールの表を触る（ADR-0002）。受付の作成の規則を写すことになり、ずれる |
| **C. Reception が受付を作る公開メソッドを出し、BillingLink が同じトランザクションで呼ぶ（採用）** | 採る | 受付の作成の規則は Reception の1か所に残る。受付と結び付けが1つのトランザクションで、どちらか一方だけが残ることがない（ADR-0023 決定4・5 の連動の形） |

**Reception に足す公開の口**（`Zero.Modules.Reception` の公開の型。中の作りは `internal`）

```csharp
public interface IEncounterCreation
{
    // 1. 呼び出した職員が受付を作れるか（appointment.manage）を確かめる。呼ぶ側がまだ何も書いていない段で呼ぶ。
    //    持たなければ、拒否の記録（IAuthorizationDenialLog）を積んでコミットまで行い、null を返す（今の口の 403 と同じ扱い）。
    Task<EncounterCreationGrant?> AuthorizeAsync(StaffId caller, CancellationToken ct);

    // 2. 受付を作る。呼ぶ側が始めたトランザクションの中で呼ぶ。コミットしない（呼ぶ側がコミットか取り消しをする）。
    Task<EncounterCreationOutcome> CreateAsync(EncounterCreationGrant grant, EncounterCreationRequest request, CancellationToken ct);

    // 3. 印の職員が同じ requestId で作った受付を引く（ロックなしの読み。冪等の確かめを業務の 409 より先に行うため）。なければ null。
    Task<CreatedEncounter?> FindCreatedAsync(EncounterCreationGrant grant, Guid requestId, CancellationToken ct);
}

public sealed record CreatedEncounter(EncounterId Encounter, PatientId Patient, AppointmentId? Appointment);

// Reception の中でだけ作れる印（コンストラクタは internal）。確かめを省いて CreateAsync を呼べないようにする。
public sealed class EncounterCreationGrant { /* StaffId を持つ。ToString() は値を出さない */ }

public sealed record EncounterCreationRequest(
    Guid RequestId, PatientId Patient, DepartmentId Department, StaffId AttendingPhysician, VisitKind VisitKind,
    string? SameDayReason, bool IdentityLinkAcknowledged, AppointmentId? Appointment, bool RevertNoShow);

// 結果：Created(EncounterId, DateTimeOffset AcceptedAt)、SameRequest(EncounterId)（同じ requestId・同じ中身。何も足していない）、RetryRequired（requestId の一意制約に当たった。中で取り消さない）、
//       Rejected(EncounterCreationRejection Reason, IReadOnlyDictionary<string, object?>? Extra)
// Rejection：RequestIdReused、DepartmentUnavailable、PhysicianUnavailable、IdentityLinkAcknowledgementRequired、SameDayEncounterExists、
//            AppointmentNotFound、AppointmentPatientMismatch、AppointmentNotToday、AppointmentNoShow、AppointmentAlreadyArrived、AppointmentCancelled
```

- `AuthorizeAsync` の `caller` は、BillingLink の終点が認証済みの職員（`ICurrentUser.StaffId`）から取って渡す（本文から取らない。6.4 の権限の表）。Reception は `caller` が今の要求の職員と同じことも確かめ、違えば例外にする（取り違えの守りを二重にする）。`CreateAsync` も、印の職員が今の要求の職員と同じことを確かめる。
- 確かめを2つの段に分けるのは、403 のときに部品を呼ばないため（6.4 の「どの口も、403 のときは…部品も呼ばない」）。部品の読み直しはトランザクションの外で、受付の作成はトランザクションの中なので、作成の中だけで確かめると、権限のない職員の要求でも部品を呼んでしまう。印（`EncounterCreationGrant`）を Reception の外で作れなくして、確かめを省いた呼び出しを型で防ぐ。
- 受付の窓口（`POST /api/encounters`）の今の作りは、HTTP の口の確かめ（`RequireOperation`）の後に、同じ中の処理を呼ぶ形に直す（中の処理を1つにする。窓口は `CreateAsync` の結果を今の応答に読み替える）。窓口の応答・符号・判定の順は変えない（今の試験がそのまま通ること）。
- `CreateAsync` の中の順（今の窓口と同じ）：`patient_day` のロック → 冪等キー（`requestId`。同じ職員）の確かめ → 予約があれば予約のいまの状態の行のロックと確かめ（appointments.md 6.3 の2〜5）→ 同一人物の疑いの印 → 同じ日・同じ診療科 → 受付を足す（予約があれば出来事「来院」を足す）→ 監査 `reception.encounter_created`（と予約の出来事の監査）を積む。診療科（有効か）と担当医（有効な医師か）も中で確かめる。
- 診療日は今日（`Asia/Tokyo`）だけ（今の受付の作成と同じ）。

**予約との結び付け**：本文に `appointmentId?`・`revertNoShow?` を入れられ、Reception の予約からの受付の規則（appointments.md 6.3、ADR-0031）をそのまま通す。`receipt_system` の医療機関でも、予約のある患者がレセコンの受付画面で受け付けられたら、ZERO の受付を予約から作らないと、予約が「予約済み」のまま残り、後で「来院せず」になる（「受診あり」の正本が崩れる。ADR-0031）。画面は、その患者の今日の予約を初めから選んでおく（画面設計担当）。予約の患者と本文の患者が違えば 409 `appointment-patient-mismatch`（Reception の規則のまま）。

**BillingLink の口** `POST /api/billing/receipt-visits/encounters`

本文：`requestId`（受付の冪等キー）、`serviceDate`、`externalVisitRef`、`patientId`（画面が開いていた ZERO の患者）、`attendingPhysician`、`visitKind`、`appointmentId?`、`revertNoShow?`、`identityConfirmed`、`identityLinkAcknowledged?`。

判定の順（BillingLink の今の口と同じ：認証 → 操作の権限 403 → 対象 404 → 入力 400 → 冪等の確かめ → 業務 409。冪等の確かめを業務の 409 より先に置くのは、visit-flow.md 6.5 の手順2・6.2 の手順3と同じ考え：1回目が成功した後の送り直しが、1回目に自分が作った結び付けに当たって 409 にならないようにする）：

1. `billing.operate`（終点の `RequireOperation`）。持たなければ 403（拒否の記録。今のまま）。
2. `IEncounterCreation.AuthorizeAsync(認証済みの職員)`。`null` なら 403（拒否の記録は Reception が積んだ）。部品も呼ばず、何も書かない。
3. 本文の `patientId` の患者が見えなければ 404。本文の形の誤りは 400（`identityConfirmed` が `true` でない、日付・ID の形、など）。
4. 冪等の確かめ（ロックなしの読み）：`IEncounterCreation.FindCreatedAsync(grant, requestId)`（Reception に足す読みの口。印の職員が同じ `requestId` で作った受付があれば、その `EncounterId`・患者・予約の ID を返す。`create_request_id` の一意制約 `(tenant_id, accepted_by, create_request_id)` の鍵で引く）で、すでに作った受付 E があれば：
   - E の患者が本文の `patientId` と同じで、E の `visit_link` が同じレセコンの受付（`serviceDate`・`externalVisitRef`）なら、200 で1回目と同じ形の応答を返す（何も足さない、部品も呼ばない。手順5の設定・日付の確かめにも進まない。1回目の後に設定を変えた・日付が変わった後の送り直しでも、1回目の結果を返す）。応答の `physicianDiffers` は `null`（送り直しでは相手を読まないので分からない。画面は「医師の違いは確かめていない」と扱う。表し方は画面設計担当）。
   - それ以外（患者が違う、E に `visit_link` がない＝受付の窓口で同じ `requestId` を使った、別のレセコンの受付に結び付いている）は 409 `request-id-reused`（何も書かない）。
   - なければ次へ。
5. ロックなしの読み（素早く断る）：今の設定 `billing_link.receipt_visit_owner` が `receipt_system` でなければ 409 `receipt-visit-link-not-used`（6.4.2）。`serviceDate` が今日でなければ 409 `receipt-visit-not-today`（別の日のレセコンの受付は、既にある ZERO の受付に結び付ける。11節の3）。そのレセコンの受付（`serviceDate`・`externalVisitRef`）がすでに `visit_link` にあれば 409 `receipt-visit-already-linked`（結び付いた受付の患者が本文の患者と同じときだけ、その `encounterId` を返す。visit-flow.md 6.5 の手順5と同じ考え）。手順4を先に通るので、ここで当たるのは、別の要求（別の `requestId`・別の職員・6.4 の結び付けの口）が結び付けたときだけ。
6. トランザクションの外で `ListVisitsAsync(serviceDate)` を呼び、該当の行を取る。`Unknown` なら 503 `receipt-visit-list-unavailable`。行がなければ（取り消された・ない）409 `receipt-visit-not-found`。
7. 行の患者番号から患者の対応（今の値）を引き、患者を決める。対応がなければ 409 `patient-link-missing`（先に対応づけを求める）。決めた患者が本文の `patientId` と違えば 409 `record-context-mismatch`。
8. 患者の識別情報の照らし合わせ（6.4）。`mismatch`・`not_comparable` なら 409 `receipt-patient-identity-mismatch`（監査は患者IDつきで、別の短いトランザクションでコミットする）。
9. 行の診療科コードから診療科の対応（今の値。`department_link_current` を符号で引く）を引く。なければ 409 `department-link-missing`。行の医師コードから医師の対応を引き、本文の `attendingPhysician` と違う（対応がない、行に医師コードがないを含む）ときは止めず、応答に `physicianDiffers: true` を返す（6.4 の結び付けと同じく、医師の違いは止めずに示す）。
10. トランザクション：`IEncounterCreation.CreateAsync`（患者は手順7で決めたもの、診療科は手順9で決めたもの。どちらも本文から取らない）。
    - `Rejected` なら取り消して、今の受付の窓口と同じ符号・状態で返す（`identity-link-acknowledgement-required`、`same-day-encounter-exists`、予約の 404・409、`request-id-reused`。担当医が使えないものは窓口と同じく 400。診療科が使えない（無効にした）ものは、診療科を本文でなく対応から決めたので 409 `department-unavailable`）。`same-day-encounter-exists` の扱いは下の「同じ日・同じ診療科の受付があるとき」。
    - `SameRequest(E)`（同じ `requestId` の要求を同時に送り、手順4ではまだ見えず、`patient_day` のロックを待った後に1回目のコミットが見えた場合）なら、E の `visit_link` を読み、同じレセコンの受付なら手順4と同じ 200 を返す（何も足さない）。違う・ないなら 409 `request-id-reused`。
    - `RetryRequired`（`CreateAsync` の中で `requestId` の一意制約に当たった。下の「`CreateAsync` の中のやり直し」）なら、取り消して手順4からやり直す（1回だけ）。
    - `Created(E)` なら、そのレセコンの受付がまだ `visit_link` にないことを読み直して確かめ（あれば取り消して 409 `receipt-visit-already-linked`）、`visit_link` を足し、監査 `billing_link.receipt_visit_linked`（患者ID、照らし合わせの結果、`created`）を積んでコミットする。`visit_link` の列：`encounter_id` は E、`patient_id` は手順7で決めた患者（＝E の患者）、`patient_link_id`・`external_patient_number` は**手順7で決めた患者の**患者の対応の今の行（`patient_link_current` を患者で引く。レセコンの受付の患者番号から引き直さない。下の「トランザクションの間に変わったら」）、`owner = 'receipt_system'`、`source_attempt_id` NULL、行の診療日・診療科コード・受付の識別子。
    - `visit_link` の一意制約に当たったら（同じレセコンの受付を同時に結び付けた）、取り消して1回だけやり直し、手順4・5の読みで返す（別の要求が結び付けたなら手順5の 409 `receipt-visit-already-linked`。エラーのログに出さない。索引の名前で見分ける。visit-flow.md 6.0）。
11. 応答 201：`encounterId`、患者（`patientId`・患者番号・氏名。完了の知らせに出す。HZ-108）、`physicianDiffers`、`appointmentId`（予約から作ったとき）。

**順を当てて確かめた場合**（同じ職員・同じ `requestId`・同じ中身）：
- 1回目が成功してコミットされ、応答が届かずに送り直した：手順4で E と同じレセコンの受付の `visit_link` が見つかり 200。手順5の `receipt-visit-already-linked` には届かない。
- 1回目が手順10の途中で取り消された（`Rejected`・`receipt-visit-mismatch` など）後に送り直した：手順4で何も見つからず、1回目と同じ判定をやり直す（何も残っていないので二重にならない）。
- 1回目と2回目を同時に送った：両方が手順4・5を通り、後の方は `patient_day` のロックを待ってから `SameRequest(E)` で 200。後の方の手順4と手順5の間に1回目がコミットされたときだけは、手順5で 409 `receipt-visit-already-linked`（同じ患者なので `encounterId` つき）になりうる。画面はその受付を開くので、受付も結び付けも1つのままで害はない。
- 1回目が成功した後、同じ `requestId` で別の患者・別のレセコンの受付を送った：手順4で 409 `request-id-reused`。
- 1回目が成功した後、別の `requestId` で同じレセコンの受付を送った（画面を開き直した）：手順4で何も見つからず、手順5で 409 `receipt-visit-already-linked`（同じ患者なので `encounterId` つき。画面はその受付を開く）。

**同じ日・同じ診療科の受付があるとき**（PR #459 の臨床安全のレビューの推奨2）：作る口は `sameDayReason` を受けない（本文から外す）。`receipt_system` の医療機関では、職員が先に ZERO の窓口で受付 E1 を作り（11節の3）、後で同じ来院について「レセコンの受付から作る」を押すことがある。ここで理由を入れて2つ目の受付 E2 を作れると、医師は結び付けのない E1 に記録を書き、会計は結び付けのある E2 から進み、中途データ（BL-4）が漏れるか、空の受付が会計に回る。そこで `Rejected(SameDayEncounterExists)` は、常に 409 `same-day-encounter-exists` で返し、既にある受付の `encounterId`（同じ患者なので返してよい）と、その受付に結び付けがあるか（`existingEncounterLinked`）を付ける。結び付けがなければ、画面は「既にある受付に結び付ける」（6.4 の結び付けの口）へ案内する。結び付けがある（レセコンの側に同じ日・同じ診療科の2つ目の来院がある、本当の2回目の来院）ときは、受付の窓口で理由を入れて受付を作り、結び付けの口で結び付ける（2つの操作に分けて、2つ目の受付を作ることを職員が意識して選ぶ形にする）。案内の表し方は画面設計担当。

**`CreateAsync` の中のやり直し**（PR #459 のコードのレビューの推奨1）：今の受付の窓口（`CreateLockedAsync`）は、`requestId` の一意制約に当たると、自分で `RollbackAsync`・`BeginAsync` をしてやり直している。`CreateAsync` は呼ぶ側のトランザクションの中で呼ぶので、中で取り消すと呼ぶ側が先に書いたものが黙って消える。なので `CreateAsync` は中で取り消さず、結果 `RetryRequired` を返す（PostgreSQL では制約の違反でトランザクションが使えなくなるので、呼ぶ側が取り消す）。呼ぶ側（受付の窓口と BillingLink）が取り消して、1回だけやり直す。窓口の応答は変わらない。あわせて、受付の窓口は今のとおり、診療科・担当医の確かめをロックの前に行い、他の項目の誤りとまとめて 400 で返す形を残す（「窓口の判定の順は変えない」）。`CreateAsync` の中の診療科・担当医の確かめは、窓口から呼んだときは前の確かめを通った後の念のためのもの（その間に無効にされたとき）で、BillingLink から呼んだときの主な確かめになる。

**ロックの順**：`reception.patient_day` →（予約があれば）`reception.appointment_state` → `billing_link.visit_link` への INSERT → 監査の連鎖。

- appointments.md 6.6 の順（`patient_day` → `encounter_state` → 呼ぶ側のモジュールの行 → `appointment_state` → 監査の連鎖）と比べると、BillingLink の書き込みが `appointment_state` の後に来る。`visit_link` への INSERT は、外部キーの参照先（`patient_link`）の行に KEY SHARE のロックをかけるほかは行のロックを取らず、待つのは一意の索引の同じ鍵の未コミットの INSERT だけで、`visit_link` に INSERT する操作（この口、6.4 の結び付け、6.2 のトランザクション2）はどれも、INSERT の後に `patient_day`・`encounter_state`・`appointment_state` を待たない。なので逆順の待ちはできない。
- この順を保つため、この口では Reception を呼んだ後に BillingLink の行を `FOR UPDATE` でロックしない（患者の対応・診療科の対応はロックなしで読む）。後で BillingLink の行のロックが要るとなったら、`CreateAsync` を呼ぶ前に取る。
- 外部キーの KEY SHARE のロックで待ちが起きないのは、参照先の `patient_link` が追記だけの表（UPDATE・DELETE をしない。4.1）だから。これも守る条件にする：`visit_link` の外部キーの参照先（`patient_link`、`owner = 'zero'` のときの `submission_attempt_result`）を UPDATE・DELETE するように変えるときは、このロックの順の理由づけを見直す（PR #459 のコードのレビューの推奨2）。
- 受付のいまの状態の行（`encounter_state`）は新しく作るので待たない（appointments.md 6.6 の予約から受付を作るときと同じ）。

**手順5〜9の読みと、トランザクションの間に変わったら**：患者の対応・診療科の対応が手順7〜9とトランザクションの間に付け替えられても、受付は手順7で決めた患者 P1 で作られる。`visit_link` には、**P1 の**患者の対応の今の行を入れる（患者で引く。レセコンの受付の患者番号から引き直さない）。その行の番号がレセコンの受付の患者番号と違えば、取り消して 409 `receipt-visit-mismatch` にする（トランザクションの中で読み直して照らす。受付も `visit_link` も残らない）。番号から引き直すと、手順7の後に番号が別の患者 P2 へ付け替えられたとき、受付は P1、結び付けは P2 の対応の行になり、BL-4 で P1 の受付の中途データが P2 の会計に付きうる（HZ-106・HZ-108。PR #459 の臨床安全のレビューの推奨1）。`visit_link.patient_id` と作った受付の患者が同じであることは、モジュールをまたぐので外部キーでは守れず、アプリだけが守る（M3B-14 で確かめる）。識別情報の照らし合わせは手順8の値のまま（数秒の間の付け替えは、付け替えの監査で追える）。

#### 6.4.2 結び付けの口と一覧の口の細部（#429 で決めた）

- 持ち主の設定：一覧・結び付け・作るの3つの口は、今の設定が `receipt_system` のときだけ受ける。`zero` なら 409 `receipt-visit-link-not-used`（部品を呼ばない、何も書かない）。`zero` の医療機関で結び付けを作ると、その受付は来院を送れなくなり（6.1）、職員の誤りで `zero` の流れから外れるため。設定を `zero` に戻した後も、前に作った結び付けはそのまま残り、結び付けの形のまま進む（6.1、M3B-08）。
- 既存の受付への結び付け（6.4 の `POST /api/encounters/{encounterId}/receipt-visit-link`）：
  - 冪等は中身で決める。ロックの後に、その受付に同じレセコンの受付（`serviceDate`・`externalVisitRef`）の `visit_link` があれば 200 で同じ応答を返す（何も足さない）。別のレセコンの受付の `visit_link` があれば 409 `encounter-already-linked`。本文の `idempotencyKey` は使わない（6.4 の本文から外す。結び付けは同じ中身なら何度送っても同じ結果になり、鍵を残す列を `visit_link` に足すほどの値がない）。
  - 取り消された受付は 409 `encounter-cancelled`。結び付けの対象の診療日は、受付の診療日（今日に限らない。11節の3 の、先に作った ZERO の受付に後から結び付ける場合のため）。
  - ロックの順：`encounter_state`（`IEncounterProgress.LockAsync`）→ `billing_link.visit_link` への INSERT → 監査の連鎖。
  - レセコンの受付がすでに別の受付に結び付いていれば 409 `receipt-visit-already-linked`（一意制約の違反のやり直しも同じ）。
- 一覧（`GET /api/billing/receipt-visits?date=`）の日付は、今日と過去の日（`receipt_system` の医療機関で、レセコンが止まっていた日の受付を後から結び付けるため）。未来の日は 400。

#### 6.4.3 患者の識別情報の公開の口（Patients。#429 で決めた）

- 5節のカナの検証（部品の境目）と 6.4 の読みの鍵の比べを、Patients の1つの公開の関数にする：`PatientReading.TryCreateKey(string? nameKana, out PatientReadingKey key)`（Patients の氏名カナの検証を通る値だけ鍵を作る。正規化は重複の候補と同じ。REQ-202 の3）。部品の境目の検証はこの関数が鍵を作れるかで決め、6.4 の比べはこの関数で作った鍵どうしを比べる。規則を BillingLink や部品に写さない。
- 患者の側は `IPatientDirectory` に `GetIdentityKeyAsync(PatientId, ct)`（今の版の読みの鍵と生年月日。どちらも欠けうる。値の `ToString()` は伏せる）を足す。複数の患者を一度に引く形（一覧のため）も同じ口に置く（`GetIdentityKeysAsync`）。
- 部品（模擬の相手・ORCA の部品）は Patients を参照できない（部品は BillingLink の口だけを知る）ので、境目の検証は BillingLink が部品の戻り値を受け取った所（`AdapterInvoker`）で行い、外れた `NameKana` を `null` にする（5節の「部品は…検証する」を、「部品の戻り値を BillingLink の境目で検証する」と読み替える。部品ごとに検証を書かないので、規則がずれない）。

### 6.5 失敗したとき

| 場面 | 扱い |
| --- | --- |
| 対応表がない | 送らず 409（`physician-link-missing`・`department-link-missing`）。画面は管理者に対応づけを頼むよう出す |
| 持ち主の設定が読めない | ADR-0014 の読めないときの値で進む。誤った形で送っても、`zero` なら送る前の確かめ（6.1。レセコンの側にすでにある受付は、会計済み・保険組合せ違いも含めて止める）か照会の比べで「相違」、`receipt_system` なら送信の 409 で止まる（ADR-0035 決定6） |
| `zero` の送る前の確かめで、相手の一覧が読めない | 503 `receipt-visit-list-unavailable`。送らない（何も書かない）。相手が戻ってから送る |
| `zero` の送る前の確かめで、ZERO の送信の結び付け（`owner = 'zero'`）にないレセコンの受付がある（職員の操作で別の受付に結び付けた受付も含む） | 409 `receipt-visit-exists-elsewhere`。医事職員がレセコンの側で受付を取り消すか、レセコンの受付画面を使う運用なら持ち主の設定を見直す |
| `receipt_system` で、レセコンの受付の患者と ZERO の患者の識別情報が合わない・比べられない | 409 `receipt-patient-identity-mismatch`。作らない・結び付けない。患者の対応の誤りを疑い、対応を直してから行う |
| 照会で複数の受付に当たり絞れない | `unknown`（`ambiguous_match`）。照会し直しても同じなら、職員がレセコンで確かめる（照合の一覧にも出る） |
| `receipt_system` で相手の一覧が読めない | 503。結び付けはできない。中途データは送れない（結び付けがない）。記録の確定と受付一覧は止まらない（REQ-501 の7） |
| 送信（「拒否」など）のある受付に、レセコンの受付を結び付けようとした | 409 `visit-registration-exists`。結び付けない。その受付は `zero` の形のまま進める（レセコンの側の受付を取り消して送り直す）。`receipt_system` の運用はそれ以後の受付から当てる（ADR-0035 決定2・7） |
| 結び付けのある受付で、送り直し・照会をしようとした | 409 `visit-registration-not-used`。送る前の確かめも部品も呼ばない（6.1） |
| 受理を書くときに、その ZERO の受付にすでに結び付けがある | 結び付けを足さず `unknown`（`encounter_already_linked`）。相手にできた受付は照合（BL-6）で見つけ（一覧にこの受付の印が出る）、レセコンの側で取り消す。自動の試し直し（BL-8）の対象にしない（6.2） |
| 持ち主が `zero` の医療機関で、一覧・結び付け・作るを呼んだ | 409 `receipt-visit-link-not-used`。部品を呼ばず、何も書かない（6.4.2） |
| レセコンの受付から作ろうとしたが、その受付が今日のものでない・もう結び付いている・一覧にない（取り消された） | 409 `receipt-visit-not-today`・`receipt-visit-already-linked`・`receipt-visit-not-found`。今日でない受付は、既にある ZERO の受付に結び付ける（6.4.1） |
| 作る口で、受付の作成の規則に当たった（同一人物の疑いの印、同じ日・同じ診療科、予約） | 受付の窓口と同じ符号で止め、受付も `visit_link` も残さない（1つのトランザクション。6.4.1） |
| 結び付けの後に、レセコンの側で受付が取り消された | M3 は照合（BL-6）で「食い違い」に出す。中途データの送信は相手のエラーで「拒否」になる |

### 6.6 BL-2 から持ち越した申し送り（#429 で決めた）

| 申し送り | 決めた扱い |
| --- | --- |
| 開発の初期データからレセコンの側の受付を作れること（#428 の受入条件6の後半） | 模擬の相手は記憶の中だけで、初期データの命令（`--seed-dev-data`）は別のプロセスで走るので、初期データの命令から模擬に受付を足すことはできない。医師・診療科の符号と同じ形（`KnowForEveryTenant`。開発の環境の組み立てが、初期データと同じ値を模擬に入れる）にする：開発の環境（Development・LocalCompose。Testing では置かない）では、模擬の相手が、どの医療機関でも、ある日に初めて触れられたときに、決まったレセコンの側の受付を置く（`MockReceiptSystemControl.PlaceForEveryTenant`。HTTP の口は通らない）。値は `DevelopmentSeed` の定数に置き、開発の手引き（`scripts/dev-app.sh` の説明と `.claude/skills/dev-app/SKILL.md`）に書く：(1) 患者番号 `RS0001`、識別情報（架空の氏名カナ・生年月日）が手引きに書いた患者と合う受付、(2) 患者番号 `RS0002`、識別情報が手引きの患者と合わない受付（7.2 の「識別情報が合わない」を見るため）。どちらも診療科は初期データの対応の `01`、医師コードは `D0001`、受付時刻は秒が0。受付の識別子は日付と番号から決まる値（`dev-RS0001-yyyyMMdd` の形）にし、アプリを起動し直しても、DB に残った `visit_link` が同じ受付を指す。初期データは患者を入れない（#91 の生成器の後）ので、開発者は手引きの氏名カナ・生年月日で患者を画面から登録し、患者番号を対応づける。`zero` のままの医療機関で、この患者番号を対応づけた患者を送ると、送る前の確かめ（6.1）で 409 になる（そのことも手引きに書く）。予約された番号の範囲（`RS` で始まる番号）は、ほかの初期データ・試験で使わない。`PlaceForEveryTenant` を足すと、製品のコードが `MockReceiptSystemControl` を使ってよい所を `KnowForEveryTenant` だけに絞った守りの試験（`Issue428ControlUsageTests` の AC8）が落ちる。直すときは許可の一覧に `PlaceForEveryTenant` を1つだけ足し、禁止の一覧（`forbidden`。`CreateReceiptSideVisit` など）は緩めない。製品のコードから受付を偽って作る道を開かないため（BL-2 の 9節の理由）、この試験の変更は理由を書いて独立のレビューを受ける（関門の試験の変更。PR #459 のセキュリティのレビューの推奨1） |
| 一覧を `Unknown` にする故障 | #428 では作っていない（PM の申し送り）。BL-3 で模擬に足す：`MockReceiptSystemControl.FailVisitList(TenantId, DateOnly, UnknownCause)` と `RestoreVisitList(TenantId, DateOnly)`。その医療機関・その日の `ListVisitsAsync` だけが `Unknown` を返し、送信・照会は変わらない。試験の工場からだけ使う（BL-2 の決まり）。M3B-11（送る前の確かめの 503）と 6.4 の3つの口の 503 の試験に使う |
| 照会に `KnownRef` を渡し始める | 照会（6.2 の手順6）で、同じ送信の前の試行の結果に相手の受付の識別子があれば（`found_different` の結果）、その日付と組で `KnownRef` に入れる。部品の約束（5節）に足す：`KnownRef` の受付が、照会の患者番号・診療日・診療科と合うときだけそれを返し、合わない・ない（取り消された）ときは `KnownRef` がないときと同じく鍵と受付時刻で探す。模擬の相手の今の `KnownRef` の探し方（診療科を比べない）はこの約束に合わせて直す。BillingLink の内容の比べ（`Facts.Department`）でも止まるので、守りは二重になる。試験：別の診療科の受付の識別子を `KnownRef` に入れた照会が `found` にならないこと（模擬を直す前の作りでも、内容の比べで `found_different` になることを、変異で確かめる）。**M4-10 の B で変える**：`KnownRef` の受付が一覧に残っていて診療科だけが違うとき、鍵で探して0件なら `NotFound` でなく `Unknown(AmbiguousMatch)` にする（取消の照会が「取消済み」と読むため。`orca-adapter.md` 6.2） |
| 結果の表の CHECK に `ambiguous_match` を足す | BL-3 の移行で、`submission_attempt_result.unknown_cause` の CHECK に `'ambiguous_match'` と `'encounter_already_linked'`（6.2）を足す。`AdapterInvoker.Recordable` の読み替えを外し、部品の `Unknown(AmbiguousMatch)` がそのまま台帳に残ること、CHECK が知らない値を拒むことを直接の試験で確かめる |
| 同じ日に診療科の対応を付け替えると、同じ日・同じ診療科の 409 が効かない（PR #456 のレビューの推奨2） | 来院の送信の手順5（visit-flow.md 6.5、6.1）と、受付一覧の「同じ日・同じ診療科の2つ目」の印（`sameDayVisitSubmittedElsewhere`）を、1つの述語にそろえる：同じ患者番号・同じ診療日で、**送る診療科コード（レセコンの鍵）が同じか、ZERO の診療科（`department_id`）が同じ**来院の登録の送信（`generation` 1）が別の受付にあれば当たる。前者はレセコンの二重登録の鍵（相手が16 を返す）、後者は ZERO の「同じ日・同じ診療科の2つ目」（REQ-103 の4）で、付け替えの日にどちらか一方だけが当たる形をなくす。M2.5 の行（`department_id` が NULL）は前者だけで当たる。一意の守りも両方に置く：今の `ux_submission_visit_key`（診療科コード）に加え、`(tenant_id, external_patient_number, service_date, department_id) WHERE kind = 'visit_registration' AND generation = 1 AND department_id IS NOT NULL` の一意の索引を足し、違反は今と同じく、やり直して手順5の 409 にする（索引の名前で見分ける）。この索引を足す移行は、PR #456 の不具合（付け替えの日に2つ目が通る）が既に起きた行があると作れない。移行は索引を作る前に条件に反する組を数え、あれば件数と「手で直す」旨だけを出して止める（患者番号などの値は出さない）。送信の行は確定版なので、移行で行を消したり書き換えたりしない。今あるのは開発・試験の架空のデータだけなので、開発の DB は作り直すか手で直す（PR #459 のコードのレビューの推奨3）。試験：付け替えの日に、同じ ZERO の診療科の2つ目の受付の送信が 409 になり、一覧の印と一致すること。外したコードを別の診療科に付けた日の、その診療科の受付の送信も 409 で、一覧の印も出ること |

## 7. どう確かめるか

### 7.1 自動の試験（チケットごと。名前は要求・この節の番号が分かるように）

| 番号 | 確かめること | チケット |
| --- | --- | --- |
| M3B-01 | 担当医・診療科の対応がない受付の送信が 409 `physician-link-missing`・`department-link-missing` で、台帳にも模擬の相手にも何も残らない | BL-1 |
| M3B-02 | 送信の行と模擬の相手が受け取った値に、受付時刻（受付の `accepted_at` の東京の時刻）・医師コード・レセコンの診療科コードが入る | BL-1・BL-3 |
| M3B-03 | 所有者の接続で、新しい来院の送信の行から受付時刻・医師コード・対応の ID のどれかを NULL にすると拒まれ（`owner` を NULL にした行も拒まれる）、M2.5 の形の既存の行は残る（`NOT VALID`） | BL-1 |
| M3B-04 | 「相手に別の内容の受付がすでにある」故障の値（一覧の後・送信の前にできた受付を模す：送る前の確かめの一覧には出さず、送信は16、照会は別の内容の受付を返す）で送ると、16 →「不明」→ 照会 →「相違」（`differentItems` に医師・時刻）。受理にならず、`visit_link` もできない。「相違」からの送り直しは、取り消していなければ送る前の確かめで 409 `receipt-visit-exists-elsewhere`（その受付は以後の一覧に出る）。レセコンの側を直した（模擬の試験用の操作）後の照会で受理、取り消した後の送り直しで受理 | BL-3 |
| M3B-05 | 照会の `Found` の項目が欠けている（模擬の故障の値）と「相違」になり、受理にならない | BL-3 |
| M3B-06 | 同じ鍵に受付時刻の違う2つの受付があるとき、照会は受付時刻で1件に絞る。絞れないと `unknown`（`ambiguous_match`） | BL-3 |
| M3B-07 | 持ち主が `receipt_system` の医療機関では、来院の送信が 409 `visit-registration-not-used`。レセコンの受付の結び付けは、患者番号・診療日・診療科が違えば 409 `receipt-visit-mismatch`。同じレセコンの受付を2つの ZERO の受付に、同じ ZERO の受付に2つのレセコンの受付を結び付けられない（同時の要求でも）。来院の送信の行（`owner = 'zero'` の「拒否」を含む）のある受付への結び付けは 409 `visit-registration-exists` で、`visit_link` ができない。同じ受付への送り直しと結び付けを同時に要求しても、どちらか一方だけが通る（受付のロックを外す変異で落ちる）。トランザクション2で ZERO の受付の側にすでに `visit_link` がある組（試験だけで所有者の接続から行を入れて作る）では、受理は `unknown`（`encounter_already_linked`）になり、2つ目の `visit_link` ができない（先の読みを外す変異でも、一意制約の違反をやり直して同じ結果になる） | BL-3 |
| M3B-08 | 設定を `zero` から `receipt_system` に変えても、送信のある受付は送信の形のまま照会・送り直しでき、結び付けのある受付は結び付けの形のまま進む。設定を `receipt_system` に変えた後に、`zero` で送って「拒否」になった送信を送り直すと、送る前の確かめが行に写した `owner` で走り、模擬の相手に結び付けのない同じ患者・日・診療科の受付（会計済み）があれば 409 `receipt-visit-exists-elsewhere` で、模擬の相手に送信が届かず台帳に何も残らない（今の設定で分ける変異で落ちることを確かめる）。設定を `receipt_system` から `zero` に変えても、結び付けのある受付の来院の送信は 409 `visit-registration-not-used`。送信と結び付けを1つの受付に並べる手順（`zero` で送って「拒否」→ 設定を `receipt_system` に変える → 模擬の相手にレセコンの側で受付を作る → その受付を結び付ける → 送り直す）では、結び付けが 409 `visit-registration-exists` で止まる。結び付けの確かめを外して結び付けを作った状態（試験だけで所有者の接続から `visit_link` を入れる）で、行の `owner` が `zero` の送信を送り直す・照会すると 409 `visit-registration-not-used` で、模擬の相手に送信も照会も届かず台帳に何も残らない（送り直し・照会の結び付けの確かめを外す変異で落ちることを確かめる）。別の入口の手順（`zero` で受付 E を送って「拒否」→ 設定を `receipt_system` に変える → 模擬の相手に同じ患者・日・診療科のレセコンの受付 R1（会計済み）を作る → E への結び付けが 409 `visit-registration-exists` → R1 から 6.4 の「作る」で別の受付 E2 を作る（`visit_link` は `owner = 'receipt_system'`）→ E を送り直す）では、送り直しが 409 `receipt-visit-exists-elsewhere` で、模擬の相手に送信が届かず台帳に何も残らない（送る前の確かめで数えない行を `owner` で絞らない変異で落ちることを確かめる） | BL-3 |
| M3B-09 | 結果の表の CHECK：`found_different` で `different_items` が NULL・空・知らない値、`found` で `different_items` あり、`send` に `found_different`、をそれぞれ拒む | BL-3 |
| M3B-11 | 持ち主が `zero` で、模擬の相手に「同じ患者・日・診療科の会計済みの受付がある」「保険組合せの違う受付がある」（どちらも送信は16 にならず受理される）の故障の値を入れて送ると、409 `receipt-visit-exists-elsewhere` で止まり、模擬の相手に送信が届かず台帳に何も残らない。ZERO が結び付けた受付だけのときは止まらない。一覧が `Unknown` なら 503 で何も書かない。確かめを外す変異で落ちることを出す前に確かめる | BL-3 |
| M3B-12 | 誤った患者の対応（別人のレセコンの患者番号）を入れた患者で、レセコンの受付から作る・結び付けるを行うと 409 `receipt-patient-identity-mismatch` で何も書かない。相手の識別情報が欠けるとき、ZERO の患者の側のカナか生年月日が欠けるときも同じ（`not_comparable`）。相手のカナが ZERO の規則に外れる行（模擬の故障の値）は一覧から落ちず `not_comparable` で出て、その日の `zero` の送る前の確かめはその行を数える（一覧全体は 503 にならない）。一覧の行に `identityMatch` が出る。`identityConfirmed` がないと 400。結び付けの本文の `patientId` が受付の患者と違うと 409 `record-context-mismatch`。同一人物の疑いの印のある患者で作るときは `identityLinkAcknowledged` がないと 409 | BL-3 |
| M3B-13 | 権限：`billing.operate` を持たない職員（医師・看護師など）が、レセコンの受付の一覧・結び付け・作る、の3つの口で 403 になり、拒否の記録が残り、部品が呼ばれず何も書かない。作る口は、`billing.operate` だけを持ち `appointment.manage` を持たない職員（権限の設定で医療機関が与えた形）で 403、拒否の記録が残り、受付も `visit_link` もできない（billing-link.md の B-02 と同じ形）。一覧の閲覧の記録に、示した ZERO の患者ごとの患者IDと見た日付が残る（対応のない行の件数の記録にも日付が残る）。日付と件数は、監査の記録の `target_id` が指す `billing_link.receipt_visit_list_view` の行で確かめる（監査の表そのものに日付は入れない。6.4）。患者ごとの記録と患者なしの記録が同じ行を指し、その行の `service_date` が要求の日付、`unmatched_row_count` が対応のない行の件数であること | BL-3 |
| M3B-14 | レセコンの受付から作る口（6.4.1）：受付と `visit_link` が1つのトランザクションでできる（`Rejected` のときはどちらも残らない）。予約を指すと予約が「来院」になり、予約の患者が違うと 409 `appointment-patient-mismatch`。冪等（6.4.1 の「順を当てて確かめた場合」）：1回目が成功してコミットされた後の同じ `requestId`・同じ中身の送り直しは 200 で同じ受付を返し（部品を呼ばない。`physicianDiffers` は `null`）、2つ目の受付も `visit_link` もできない。設定を `zero` に戻した後・日付が変わった後の送り直しも 200。同じ `requestId` で別の患者・別のレセコンの受付は 409 `request-id-reused`。受付の窓口で使った `requestId` を作る口で使うと 409 `request-id-reused`。1回目が取り消された後の送り直しは1回目と同じ判定になる。別の `requestId` で同じレセコンの受付は 409 `receipt-visit-already-linked`（`encounterId` つき）。`CreateAsync` の中の一意制約の違反は `RetryRequired` で返り、呼ぶ側が取り消してやり直す（窓口の応答は変わらない）。患者の付け替え：手順7の後・トランザクションの前に、レセコンの受付の患者番号を別の患者 P2 へ付け替えると 409 `receipt-visit-mismatch` で受付も `visit_link` も残らない。`visit_link` の `patient_id`・`patient_link_id` が作った受付の患者（P1）のものであること（番号から引き直す変異で落ちる）。同じ日・同じ診療科の受付があれば、結び付けの有無にかかわらず 409 `same-day-encounter-exists`（`existingEncounter.encounterId` と `existingEncounterLinked` つき。本文に `sameDayReason` を入れても2つ目はできない）。同じレセコンの受付から同時に2回作っても、受付と `visit_link` は1つずつ（`patient_day` のロックか一意制約のやり直し。守りを外す変異で落ちる）。診療科は対応から決まり、本文で変えられない。医師が違うと `physicianDiffers`。`receipt-visit-not-today`・`receipt-visit-already-linked`・`receipt-visit-not-found`・`receipt-visit-link-not-used`、一覧が `Unknown` なら 503。受付の窓口（`POST /api/encounters`）の今の試験がすべてそのまま通る（中の処理を1つにした後も） | BL-3 |
| M3B-15 | 受付時刻（6.2.1）：送信の行と模擬の相手が受け取る受付時刻は秒が0。秒のある `visit_time` の既存の行（所有者の接続で入れる）を照会しても、秒の違いだけでは「相違」にならない。分が違えば「相違」 | BL-3 |
| M3B-16 | 申し送り（6.6）：`KnownRef` が照会に渡り、別の診療科の受付の識別子では `found` にならない。`ambiguous_match`・`encounter_already_linked` が台帳にそのまま残り、CHECK が知らない原因を拒む。付け替えの日の同じ日・同じ診療科の 409 と一覧の印が一致する（2つの向き）。開発の環境の模擬の相手が `RS0001`・`RS0002` の受付を置き、Testing・製品の環境では置かない。`MockReceiptSystemControl` の守りの試験は、許可の一覧に `PlaceForEveryTenant` だけを足し、禁止の一覧は変えない（試験の変更として独立のレビュー。6.6） | BL-3 |
| M3B-10 | 組C（billing-link.md 10.3）を新しい口で通し、C10「鍵が同じで受付時刻の違う2つの受付の照会」と C11「医師コードのない送信・知らない診療科の送信は受理にならない」を足す | BL-2 |

並行と一意の守り（M3B-07）は、守りを外す変異で落ちることを出す前に確かめる（lessons #153・#188）。

### 7.2 実装の後に動かして確かめること

- BL-1：`scripts/dev-app.sh` で、管理者で医師・診療科を対応づけ、医事職員で送る。`scripts/dev-app.sh psql` で送信の行の受付時刻・医師コードを見る。対応を外した医療機関（初期データの別の医療機関）で 409 の画面を見る。
- BL-3：設定を `receipt_system` に変え、開発の手引きの患者を登録して `RS0001`・`RS0002` を対応づけ（模擬の相手が置く受付。6.6）、一覧から結び付けて、受付一覧と画面B の表示を見る。故障の値で「相違」を出し、画面で受理・不明と見分けられることを見る。
- 手元の WebORCA（`docs/research/weborca-probe/`）に新しい台本の C10・C11 を当て、見本と比べる（調査担当に頼んでよい。製品の連携先は切り替えない）。あわせて、受付一覧 class=03 が会計済みの受付を返すことと、取り消した受付が出るか（出るなら部品で除く。5節）（どちらも 6.1 の送る前の確かめの前提）と、受付時刻を秒つき（例 `08:55:17`）で送ったときに照会の応答が秒を保つか（11節の6）と、受付一覧が返す氏名カナの文字の範囲（半角カナ・記号・長音などが出るか。5節の `NameKana` の検証で外れる行がどれだけ出るか）を見る。
- BL-3：誤った患者の対応を作った架空の患者で、レセコンの受付の一覧に「識別情報が合わない」が出て、作る・結び付けるができないことを画面で見る。

## 8. 危険事象の一覧への書き足し（要約）

`docs/requirements/hazards.md` の各行の「対策」に、この設計での置き場を書き足した。

- HZ-106：医師・診療科の対応表（4.1）と送信の行の4列の外部キー。`receipt_system` の結び付けは、レセコンの受付の患者番号と ZERO の患者の対応を照らす（6.4）。
- HZ-107：持ち主を設定の1つの値にする（ADR-0035 決定2）、`zero` の送る前に会計済みも含めて相手の受付を確かめる（6.1、決定7）、照会の `found` を内容で比べて「相違」にする（6.2・6.3）、受付時刻と受付の識別子で照会を1件に絞る（5節）、結び付けの両向きの一意制約（4.1）、1つの受付に送信と結び付けを並べない（送信のある受付への結び付けと、結び付けのある受付からの送り直し・照会を、受付のロックの後に 409 で止める。受理のときに受付の側の結び付けが重なれば `unknown`。6.1・6.2・6.4、ADR-0035 決定2）、送る前の確かめが数えないのは `owner = 'zero'` の結び付けに載った受付だけにする（同じ来院のレセコンの受付から別の ZERO の受付を作った入口を止める。6.1、決定7）。確かめと送信の間に保険組合せ違い・会計済みの受付ができた場合は止まらず、照合（BL-6）で見つける。
- HZ-108：レセコンの受付から ZERO の受付を作る・結び付ける経路を新しい入口として足した。相手の患者の識別情報と ZERO の患者を並べて確かめ、合わなければ止める。印のある患者は選ばせる（REQ-103 の7）。完了の知らせに患者を出す（6.4）。
- BL-3 の実装の PR で書き足す見込み（PR #459 の臨床安全のレビューの推奨3・4。一覧は analyst の担当）：
  - HZ-108：作る経路の対策に、6.4.1（受付と結び付けを1つのトランザクションで作る、`record-context-mismatch`、予約の患者の照らし、`visit_link` の患者の対応を手順7で決めた患者から引く、同じ日・同じ診療科の受付があれば既にある受付への結び付けへ案内する）と M3B-14 を結び付ける。「まだ確かめていないこと」の、画面を通らない呼び出しの `identityLinkAcknowledged=true` をサーバーで見分けられない行（#257 の推奨7）の対象に、作る口も入れる。
  - HZ-107：「相違」を見慣れる危険の対策に 6.2.1（受付時刻を分の単位にそろえる）と M3B-15 を、`ambiguous_match` を受理と読まないことに M3B-16 を結び付ける。
  - HZ-205：予約から受付を作る新しい入口（作る口の `appointmentId`）を足す。この入口では、予約の患者を、患者の対応から決めた患者と照らす（6.4.1 の「予約との結び付け」）。
- HZ-111：送った後に変わった印と中途データの削除・送り直しは BL-5（12節。書き足しの案は 12.11）。中途データは結び付けのある受付だけ送る（4.2）。
- HZ-306：書き出しの範囲に台帳を足すとき（M3）、受付の結び付け・対応表・持ち主の設定も入れる（BL-7）。

## 9. チケットの切り方（M3 の会計連携の残り）

起こしたチケット：BL-1 #427、BL-2 #428、BL-3 #429、BL-4 #430、BL-5 #431、BL-6 #432、BL-7 #433、BL-8 #434。

依存の順：BL-1 → BL-2 → BL-3 →（#421 処方・病名のチケット）→ BL-4 → BL-5・BL-6・BL-7・BL-8。BL-2 は BL-1 と同じPRにしてもよい（模擬の相手が医師コードのない送信を拒むと、BL-1 の前の流れが通らなくなるため、BL-1 より先に入れない）。

| ID | 題 | 目的・受入条件の要点 | 要求 | リスク | 影響するモジュール | 設計 |
| --- | --- | --- | --- | --- | --- | --- |
| BL-1 | 医師・診療科の対応表と、来院の送信に受付時刻・医師コードを足す | 4.1 の対応表4つ、4.2 の `submission` の列と `NOT VALID` の CHECK、6.1 の API と 409、部品の口の `VisitTime`・`ReceiptPhysicianCode`、M2.5 の行の 409 `legacy-submission`（6.2）。M3B-01〜03 | REQ-501 の1・5 | A | BillingLink、Access（操作の追加）、Reception（診療科の公開の読み）、模擬の相手 | この設計メモで足りる |
| BL-2 | 模擬の相手を #275 の結果に合わせる | 医師コードのない送信・知らない診療科（医療機関ごとに模擬が知る診療科・医師の一覧。試験の工場と開発の初期データで入れる）の送信を拒む。「相手に別の内容の受付がすでにある」故障の値（一覧の後・送信の前にできた受付を模す：送る前の確かめの一覧には出さず、送信は16、照会はいつも別の医師・時刻の受付を返す）、`Found` の項目が欠ける故障の値、同じ鍵に時刻の違う2つの受付を作る試験用の手段。「同じ患者・日・診療科の会計済みの受付がある」「保険組合せの違う受付がある」故障の値（どちらも送信は16 にせず受理し、`ListVisitsAsync` に出す。M3B-11 で使う）。レセコンの受付に患者の識別情報（氏名カナ・生年月日）を持たせ、欠けさせる故障の値と、ZERO の規則に外れるカナ（半角カナなど）を返す故障の値（M3B-12）。一覧は医療機関ごとに分けて返し、取り消した受付は返さない（組C に「別の医療機関の受付を返さない」台本）。組C に C10・C11。M3B-10。故障の値・試験用の手段（2つの受付を作る、レセコンの側を直す、レセコンの側で受付を作る）は、試験の工場と開発の初期データからだけ使い、製品の HTTP の口にしない（billing-link.md 10.2 の「制御用の API は作らない」と同じ。製品に入ると、認証済みの者がレセコンの受付を偽って作り、結び付けを誘える） | REQ-503 の5、HZ-107 | A | 模擬の相手、契約の試験 | この設計メモで足りる |
| BL-3 | レセコンの受付の持ち主の設定、受付の結び付け、照会の内容の比べ（「相違」） | 4.3 の設定、4.1 の `visit_link`、4.2 の結果の列、5節の照会の口と `ListVisitsAsync`、6.1 の `zero` の送る前の確かめ、6.2〜6.4、状態 `conflict`。6.4 の作る・結び付けるの前に、レセコンの受付の患者の識別情報と ZERO の患者の識別情報を並べて示し職員の確かめを経る・合わなければ止める・作る操作は REQ-103 の7 の印の扱いに従う・本文の患者と受付の患者の照らし合わせ（HZ-108）。6.4 の3つの口の権限（作る口は Reception の公開メソッドの中で `appointment.manage` を確かめる）と一覧の閲覧の記録（患者ID）。M3B-04〜09・11〜13（M3B-08 の「作る」を通る入口を含む）。画面（受付一覧・画面B の「相違」、レセコンの受付の一覧と結び付け）は ux-designer が設計 | REQ-501 の5、REQ-502 の1・2・4、REQ-503 の3・4、REQ-103 の4・7 | A | BillingLink、Reception（受付を作る公開の口）、Patients（読みの鍵と生年月日の公開の読み）、Tenancy（設定）、模擬の相手、画面 | 要：6.4 の「レセコンの受付から ZERO の受付を作る」口と画面の流れを、着手前に設計メモ（この設計メモへの節の追加）にし、architect の確認を受ける。口・ロックの順・受付時刻の細かさ・申し送りは 6.2.1・6.4.1〜6.4.3・6.6 で決めた（#429）。画面は ux-designer |
| BL-4 | 診療行為・病名（中途データ）の送信と警告つき受理 | `kind = 'medical_data'` と明細の表（量の型。REQ-501 の8）、結び付けのある受付だけ送る、部分的な成功（REQ-503 の7）、警告つき受理（ORCA の `K1`〜`K3`。結果 `accepted_with_warning` と状態「警告つき受理」、REQ-502 の2・4）を来院の送信にも当てる、`receipt_system` の「会計待ち」の印、同じ日・同じ診療科の2回目（エラー80）の扱い | REQ-501 の1・4・5・8、REQ-502 の2・4、REQ-503 の4・7 | A | BillingLink、Records（確定した指示の読み）、処方・病名のモジュール、模擬の相手 | 要（設計メモ。量の型の受け渡しと明細の表）→ `docs/specs/billing-medical-data.md`（#430。病名は BL-4b に分けた。同 9節） |
| BL-5 | 送った後に変わった印、中途データの削除と送り直し、受付の取消でレセコンの受付も取り消す | visit-flow.md 10.6 の1〜3。会計確定後は ZERO から取り消さず、レセコンで直すことを示し、済んだことを記録できる（REQ-505 の3）。受付の取消（REQ-505 の4）は、`zero` では取消の送信、`receipt_system` ではレセコンの受付を取り消さず職員に知らせる（持ち主の側で取り消す）。HZ-111 の試験 | REQ-505 | A | BillingLink、Reception（取消の手順）、Records、Orders（読みの口）、模擬の相手、画面 | 要（設計メモへの節の追加）→ 12節（#431）。画面は ux-designer |
| BL-6 | 照合 | 日付を指定し、台帳と `ListVisitsAsync`（と中途データの一覧）を比べ、「一致」「食い違い」「ZERO にだけある」「レセコンにだけある」に分けて `reconciliation_run`・`reconciliation_item` に残す。`zero` の医療機関で「レセコンにだけある受付」が出ることを確かめる（持ち主が2つになった兆し）。原因 `encounter_already_linked` の「不明」の受付には、その印を一覧に出す（6.2）。自動の実行（REQ-504 の4）は BL-8 の背景の処理に載せる | REQ-504 | A | BillingLink、模擬の相手 | この設計メモと visit-flow.md 10.6 で足りる（表の列は着手前の計画で → 13節に決めた。#432） |
| BL-7 | 会計連携の台帳を書き出し・取り込みの範囲に足す | HZ-306。台帳・受付の結び付け・対応表・持ち主の設定を `tenant-export.md` の形式に足し、取り込み先で同じ受付を二重に送らない・結び付け直さないことの試験。M2.5 の形の送信の行（`physician_link_id` が NULL。4.2 の `NOT VALID` の CHECK を満たさず、取り込み先の INSERT で拒まれる）の扱い（範囲から外すか、取り込みでの扱い）を決める | REQ-501 の4、HZ-306 | A | BillingLink、書き出し | 要（`tenant-export.md` に節を足す）→ `tenant-export.md` 14節（#433。M2.5 の形の行は書き出しで拒む。14.2） |
| BL-8 | 自動の再送（他端末使用中）と、確定と同時の送信の設定 | 背景の処理の置き場所（visit-flow.md 13節の6、billing-link.md 13節の1）、回数・間隔の設定（ADR-0014）、超えたら知らせる。REQ-501 の2 の「医師の確定と同時に送る」を医療機関の設定で選べる（既定は医事職員の操作）。原因 `encounter_already_linked` の「不明」は自動の再送・照会の試し直しの対象にしない（6.2） | REQ-503 の2、REQ-501 の2、REQ-504 の4 | A | BillingLink、Platform（背景の処理） | 要（背景の処理の置き場所。ADR が要るかもしれない）→ `docs/specs/billing-automation.md`、ADR-0038（#434） |

- REQ-502 の3（会計確定済み）と REQ-510（会計の結果）は、ROADMAP の M3「会計の結果・処方箋・次回予約」のチケットで、照合の口（BL-6）を使って作る。 → 決めた：14節（#542。照合と同じ鍵と守りを使い、受付ごとの照会の口を足す。14.2 の1・2）。
- 処方・病名の確定（#421 と、まだない病名のチケット）が BL-4 の前に要る。

## 10. visit-flow.md・billing-link.md から変えるところ

両方の設計メモの該当の節に、この設計メモを指す1行を足した。

| 箇所 | 変えること |
| --- | --- |
| visit-flow.md 5.3 `submission`、billing-link.md 5.1 | 4.2 の列と CHECK（`physician_code IS NULL` の置き換え、`NOT VALID` の必須） |
| visit-flow.md 5.3 連携の状態、billing-link.md 6.4 | 状態 `conflict` と結果 `found_different`（6.3） |
| visit-flow.md 6.5 | 対応表の 409、診療科は対応表の値、持ち主が `receipt_system` なら 409（6.1） |
| visit-flow.md 6.6、billing-link.md 6.2・6.3 | 照会は受付時刻・受付の識別子で絞り、`found` は比べてから。照会・送り直しを `conflict` でも受ける（6.2） |
| visit-flow.md 7.4、billing-link.md 4.2 | 部品の口（5節） |
| visit-flow.md 10.5 | 医師・診療科の対応表は来院の送信の前に要る（BL-1）。中途データは受付の結び付けが前提（BL-4） |
| visit-flow.md 10.6 | 受付の取消のレセコンの側は持ち主で分ける（BL-5）。照合は `ListVisitsAsync`（BL-6） |
| visit-flow.md 5.1 の状態の表・6.1 の遷移の表 | 状態 `settled`（会計済み）と契機 `settlement_confirmed` を足す。既存の遷移は `settled` を「既に先にいる」に数える（14.3） |
| visit-flow.md 10.6 の「印」の項、record-corrections.md 4.2 の「`requested_at < LastChangedAt`」 | 印は送った時点の写し（記録の数・版の集まり）との比べで決める。時刻は示すためだけ（12.2 の1、12.3） |
| visit-flow.md 6.4、record-corrections.md 6.6 | 受付の取消の `awaiting_billing` の 409 を、`IEncounterReceiptCancellationCheck` に置き換える（12.6） |
| `billing-medical-data.md` 6.2・6.3、4.1 の `kind` | 同じ世代の送り直しに中身の変化の確かめ、「一部だけ登録」の削除と新しい世代、`kind` と結果の値の追加（12.4・12.8） |
| visit-flow.md 13節の10、billing-link.md 10.4 | 2つ目の受付と照会の読み方を 6.3 で決めた。10.4 の候補は報告で確かめ済み |

## 11. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 既定の持ち主を `zero` のままにするか | 開発と試験の動きを変えないため `zero`。実際の診療所の運用が分かったら見直す（ADR-0035 の見直す条件） |
| 2 | 保険組合せが二重登録の鍵に入ること（報告 2.4 の #4） | 保険の対応（visit-flow.md 10.2）を作るチケットで、送信と一意の索引に組合せ番号を足すかを決める。M3 の送信は保険を送らない。保険組合せの違う受付がレセコンにすでにあっても、`zero` の送る前の確かめ（6.1）が組合せを見ずに止める |
| 3 | `receipt_system` で ZERO の受付をレセコンの受付より先に作った場合（レセコンが止まっていた） | 後から結び付ける（6.4。過去の日の受付にも結び付けられる。6.4.2）。結び付けるまで中途データは送れない。受付一覧に「未結び付け」を出す方向で BL-3 の画面の設計で決める（出さないと会計の送り漏れに気づけない。PR #435 の臨床安全の推奨3） |
| 4 | オンライン資格確認の結果を ZERO に取り込むか（REQ-104 の3・4） | どちらの形でも M3 では取り込まない（REQ-104 の補足のとおり）。`receipt_system` では ORCA の受付画面の資格確認の結果を、M4 の部品で受付の通知と一緒に受け取れるかを調べる |
| 5 | 部品の上限30秒（billing-link.md 13節の2）、患者番号の正規の形（同 13節の10） | 報告で測っていない。M4 のまま |
| 6 | 受付時刻を比べる細かさ（秒か分か） | 決めた（#429）：送る時刻も比べも分の単位にそろえる（6.2.1）。見本 o2・o3（送った `08:55:00` がそのまま返る）だけに頼る形で、ORCA が秒を保つかに左右されない。ORCA が分の単位でも時刻を変えると分かったら見直す |
| 7 | 送信（「拒否」など）のある受付を、`receipt_system` の結び付けへ移す操作 | M3 では置かない（ADR-0035 決定2。送信のある受付への結び付けは 409）。その受付はレセコンの側の受付を取り消して送り直す。運用で困ると分かったら、送信を理由つきで「取り下げ」る記録（追記だけ）を足し、取り下げた送信の受付だけを結び付けの対象にする形を、HZ-107 の確かめ（取り下げた後の送り直しを止める）と一緒に設計する |
| 8 | レセコンの受付を取り消した後も ZERO の受付が残った（12.6）とき、同じ受付で来院を送り直す | M3 では置かない（結び付けを外す操作がない。4.1）。新しい受付を作る。困ると分かったら `visit_link_current` を足して外す操作と一緒に設計する |
| 9 | ORCA が中途データのある受付の取消・会計済みの中途データの削除をどう返すか | 【要確認】。模擬は `Rejected` にする（12.7）。7.2・12.10 の WebORCA の確かめで分かったら部品の分け方に足す。どの拒否でも「レセコンで直す」と示すので、ZERO の側の形は変わらない |

## 12. 送った後に変わった印、中途データの削除と送り直し、受付の取消（BL-5。#431 で決めた）

#431 の受入条件の1つ目（着手前の設計）。土台は visit-flow.md 10.6、ADR-0035（決定1〜3・7）、ADR-0023（決定3・6）、ADR-0037（決定3）、`billing-medical-data.md`（BL-4。以下「BL-4 メモ」）、`diseases.md`（#466）、`record-corrections.md`（#422）。危険事象は HZ-111（主）、HZ-107・HZ-105。

### 12.1 目的と利用場面

| 誰が | いつ | 何をする | 守ること |
| --- | --- | --- | --- |
| 医事職員 | 中途データを送った後に、医師が記録・処方を訂正・取消した（REQ-321・323・405） | 受付一覧・画面B で「送った後に変わった」の印を見る | 印は、送った時点の中身と今の中身が違えば必ず出る。時計の前後に頼らない（12.3） |
| 医事職員 | 印を見た、または「一部だけ登録」になった、会計の前 | 送った中途データをレセコンから削除し、今の確定した中身で送り直す（REQ-505 の2） | 削除と送り直しはそれぞれ台帳に残る。削除が済むまで送り直さない（二重の会計にしない） |
| 医事職員 | 削除がレセコンに拒まれた（会計済みなど） | レセコンの画面で訂正し、済んだことを ZERO に記録する（REQ-505 の3） | ZERO から取り消さない。記録した後に、さらに変われば印が戻る |
| 受付の職員・医事職員 | 来院を送った後に、受付を取り消す（REQ-505 の4。別の患者で受け付けた、記録をすべて取消した） | `zero`：レセコンの受付を ZERO から取り消し、取り消せたら ZERO の受付も取消にする。`receipt_system`：ZERO の受付を取り消し、レセコンの側で取り消すよう示される | レセコンの受付が生きたまま ZERO の受付だけが取消になる形を、`zero` では作らない。取り消せなかったら知らせる |

### 12.2 比べた案と選んだもの

| 論点 | 採用 | 採らなかった案と理由 |
| --- | --- | --- |
| 1. 印の決め方 | **送った時点の中身の写し（スナップショット）と今の中身を比べる**。記録は「確定した版と取消の行の数」（12.3）を受付で1つの基準の送信 R（最後に記録の数を写した送信）とだけ比べ、処方・病名は「今の確定版の ID の集まり」。送信の行に記録の数を写し、処方・病名の集まりは送った明細（BL-4 メモ 4.3）から引く。最後に変わった時刻（`IEncounterRecordFacts.LastChangedAt`）は画面に示すためだけに使う | 送信の `requested_at` と `LastChangedAt` の前後で決める（visit-flow.md 10.6・record-corrections.md 4.2 の当初の案）：どちらの時刻も DB の `now()`（トランザクションの始まりの時刻）なので、訂正のトランザクションが送信より先に始まり、受付のロックを送信の後に取って版を足すと、版の時刻が `requested_at` より前になり、印が出ない（HZ-111 の見落とし）。受付のロックを最初の文で取る作りなら起きないが、その前提を全部の書き手に課すのは脆い。数と集まりは、送信のトランザクション1が受付をロックしたうえで読むので、ロックの後に足された行は必ず後から数えられる（版・取消の表は追記だけで、数は減らない） |
| 2. 印をどこに持つか | 持たない。BillingLink が状態を読むたびに決める（visit-flow.md 10.6、ADR-0023 決定3） | 記録の確定・訂正の手順から BillingLink に書き込む：Records が BillingLink を知ることになり、ADR-0023 決定3 に反する |
| 3. 削除と送り直しの台帳 | 削除は新しい送信 `kind = 'medical_data_deletion'`（消す中途データと同じ `generation`）。送り直しは `kind = 'medical_data'` の `generation` を1つ増やした新しい送信（中身を読み直し、明細を新しく作る） | 中途データの行に「削除済み」の列を足して書き換える：台帳は追記だけ（ADR-0012 の考え。表に UPDATE を与えていない）。同じ `generation` のまま明細を差し替える：送った中身と台帳が食い違う |
| 4. 受付の取消（`zero`）の順 | **レセコンの受付を先に取り消し、取り消せたと分かったトランザクション（結果を書くトランザクション2）で ZERO の受付を取消にする**。操作は BillingLink の口が受け持ち、ZERO の受付の取消は Reception の公開メソッドを呼ぶ（6.4.1 の「作る口」と同じ形） | ZERO の受付を先に取り消し、後でレセコンへ取消を送る：送れなかったとき、ZERO では取消なのにレセコンでは受付が生きていて、会計が進みうる（HZ-111・HZ-106 の害）。取消の受付は一覧で目立たないので、失敗の知らせを見落としやすい。Reception の取消の手順の中で外へ送る：外への呼び出しをトランザクションの外に置く決まり（ADR-0023 決定6）と、外への呼び出しの共通の決まり（billing-link.md 6.0）を Reception に持ち込むことになる |
| 5. 会計確定の後 | 削除がレセコンに拒まれたら（理由を問わず）「レセコンで訂正が要る」と示し、職員が「レセコンで直した」を記録する（追記だけの表）。会計確定かどうかを ZERO は推し量らない | 拒否の符号で「会計済み」を見分けて分ける：ORCA の削除の拒否の符号の意味を確かめていない【要確認】。どの拒否でも ZERO からは消せないので、示すことは同じ |

ADR は書かない。印を持たずに読むたびに決めること（ADR-0023 決定3）、外への呼び出しをトランザクションの外に置き結果のトランザクションで他のモジュールの公開メソッドを呼ぶこと（ADR-0023 決定6、6.4.1 の前例）、取消を持ち主で分けること（ADR-0035 決定2・visit-flow.md 10.6）は、どれも既存の決定の当てはめで、新しい方針を足さない。12.2 の1は visit-flow.md 10.6 の書き方（時刻の比べ）を細かくしたもので、10節の表に足した（こちらを正とする）。

### 12.3 送った後に変わった印

**比べる中身（送った時点の写し）**

| 部分 | 今の値の読み方（公開の口） | 送った時点の値 | 当てる送信 |
| --- | --- | --- | --- |
| 記録（`records`） | `IEncounterRecordFacts` に足す `ChangeCount`：その受付の記録の、確定した版の行の数と取消の行の数の和（下書きの保存・破棄は数えない。`LastChangedAt` と同じ範囲） | 送信の行に足す `record_change_count`（送信のトランザクション1で、受付のロックの後に読んだ値） | 受付で1つだけ：記録の基準の送信 R（下の「印の付け方」の2） |
| 処方（`prescriptions`） | `IEncounterPrescriptionFacts.CurrentVersions`（今の確定版の ID。REQ-405 の取消を足したら取消した版を除く。prescriptions.md 5節の `CurrentFinalizedVersions`） | 送った明細 `submission_drug_item.prescription_version_id` の重なりを除いた集まり | 中途データの送信 |
| 病名（`diseases`） | `IEncounterDiseasesForBilling.ListAsync` が返す版の ID の集まり（`IsCurrent` は比べない。12.8） | 送った明細 `submission_disease_item` の版の ID（BL-4b で足す） | 中途データの送信（BL-4b の後） |

- 処方の集まりを明細から引けるのは、BL-4 メモ 6.1 の手順8 が今の確定版の処方をすべて明細にし、明細にできない行が1つでもあれば送らないため（「送った明細の版の集まり＝送った時点の `CurrentVersions`」）。この不変条件を試験で確かめる（M3B-17）。病名も BL-4b で同じ不変条件を置く（BL-4b の受入条件に足す。12.8）。
- `record_change_count`：`integer`、NULL 可（BL-5 より前の行）。`CHECK (record_change_count IS NULL OR record_change_count >= 1)`。新しい行の必須は `CHECK (kind NOT IN ('visit_registration','medical_data') OR record_change_count IS NOT NULL) NOT VALID`（4.2 の `NOT VALID` と同じ扱い。既存の架空の行は検査しない）。NULL の古い行は、記録の部分だけ当初の案（`requested_at < LastChangedAt`）で比べる（架空のデータだけなので、時計の見落としは問わない）。
- `IEncounterRecordFacts`・`IEncounterPrescriptionFacts` は、受付一覧のために複数の受付をまとめて読むメソッドを足す（受付ごとに呼ばない）。Records・Orders が実装し、BillingLink は表を読まない（ADR-0002）。

**印の付け方**

1. 印を考える送信は、受付ごとに次の2つ。どちらも、来院の送信 V（`generation` 1）がレセコンに中身がある・ありうる状態（`accepted`・`accepted_with_warning`・`unknown`、送信中（結果のない試行）を含む）で、`zero` の取消の送信（12.6）が `cancelled` でないときだけ考える。V がそうでなければ、受付に印を出さない（レセコンに来院がないので、ZERO の中身が会計に入る道がない）。
   - 処方・病名の基準 M：中途データの送信の最大の `generation` の行で、レセコンに中身がある・ありうる（`accepted`・`accepted_with_warning`・`partial`・`unknown`・送信中）もの、かつ削除（12.4）が `deleted` でないもの。なければ処方・病名の部分は比べない（`rejected` 系・`not_delivered`・`not_found`・`conflict` はレセコンに ZERO の中途データがない。その送り直しは 12.4 の(b) の確かめで止まる。削除済みは中途データの状態「削除済み・送り直しが要る」で示す）。
2. 記録の基準 R は、受付で1つだけ決める：**中途データの送信があれば、その最大の `generation` の行（状態を問わない）、なければ V**。中途データは来院の受理の後にしか送れない（BL-4 メモ 6.1 の手順3）ので、R は受付で最後に記録の数を写した送信である。記録の部分は R の写しとだけ比べ、V の写しは R が V のときだけ使う。
   - 来院だけを送った受付：記録を訂正すると印が出る（V の写しと比べる）。消す道は、中途データを送る（R が新しい中途データになり、今の数を写す）か、12.5 の記録。
   - 来院の後に訂正し、その後に中途データを送った受付：R は中途データなので、今の中身に合っていれば印は出ない（来院の送信の中身（患者・日・診療科・医師・受付時刻）は記録の訂正で変わらないので、V の古い数と比べる理由がない）。
   - 削除して新しい世代で送り直した受付：R は新しい世代に移るので、受理されれば印が消える。削除の後・新しい世代の前は、R は削除した世代のまま（状態を問わない）で、その写しの後に変わっていれば記録の印も出る（送り直しが今の中身を読むので、送り直せば消える）。
   - 記録がすべて取消された受付（#422 の「記録はすべて取消」の印）：取消の行が R の写しより増えるので、R がどれでも印が付く（HZ-123 の入口。職員は 12.6 の受付の取消へ進む）。
3. 部分ごとに、基準の写しと今の値を比べる。記録は数が違えば、処方・病名は集まりが違えば「変わった」。ただし、受付に 12.5 の `fixed_at_receipt` の記録があり、その `submission_id` が今の R（中途データがなければ V）であれば、その記録のうち最後のもの（`seq` が最大。12.5）の写しと比べる（記録の後にさらに変われば印が戻る。R が新しい世代に移れば、古い R への記録は使わない）。
4. 1つでも「変わった」部分があれば、`BillingLinkStatusView` の `changedAfterSubmission` に `{parts: ['records'|'prescriptions'|'diseases', ...], lastChangedAt}` を入れる（なければ `null`）。`lastChangedAt` は記録・処方の最後の時刻の大きい方で、示すためだけに使う。受付一覧・画面B・REQ-502 の4 の絞り込みに出す（文言・並べ方は画面設計担当が `billing-link-m3-ui.md` に節を足す）。
5. 取消の受付では印を出さない（受付の取消の状態（12.6）を出す）。

- 印は送信を止めない。止めるのは 12.4 の送り直しの確かめだけ。
- （#543 で足した：比べる部分に検査（`lab_orders`。当日の指示の版の集まり）と栄養指導（`nutrition`。確定した記録の版の集まり）を足し、12.4 の「送り直すものなし」の判定にも足した。`billing-medical-data.md` 12.7・12.8 を正とする。ADR-0058。）

### 12.4 中途データの削除と送り直し（REQ-505 の2）

**削除**：`POST /api/billing-submissions/{submissionId}/deletions`。本文 `{patientId, encounterId, idempotencyKey}`。権限 `billing.operate`。

- 確かめの順は BL-4 メモ 6.2 と同じ（送信の行を読んで本文の患者・受付と照らす → 受付のロック → 二重送信の確かめ → 状態）。
- 受けるのは、`submissionId` が中途データの送信で、その受付の中途データの最大の `generation` であり、状態が `accepted`・`accepted_with_warning`・`partial`（レセコンに ZERO の中途データがある）のときだけ。`unknown` は 409 `inquiry-required`（先に照会）、`conflict`・`rejected` 系・`not_delivered`・`not_found` は 409 `nothing-to-delete`。受付に ZERO の処方（いまの版）が1つもなく、病名（その受付で確定した版。BL-4b、#467 で足した）もなければ 409 `no-prescriptions-to-resend`（符号は今のまま。削除の後に送り直せず、レセコンの中途データだけが消えるため。レセコンで直接直して「レセコンで直した」を記録する。tenant-export.md 14.2、#433）。同じ `generation` の削除の送信がすでにあれば、同じ鍵なら今の状態、違えば 409 `already-deleting`。（#540 で変更：処方をすべて取消した受付は、送った病名の明細がなく、送った処方の明細の版がすべて取消した処方の版なら削除を受け、削除の後は「送り直すものなし」になる。`no-prescriptions-to-resend` は処方の見えない取り込み先などに絞られる。`prescriptions.md` 15.8 を正とする。）（#470 で変更：病名の取消を足し、「送り直すものなし」は、今の処方も受付の病名（取消を除く）もなく、送った明細が1件以上あり、送った処方の明細の版がすべて取消した処方の版で、送った病名の明細の版がすべて取消した病名の版のとき真になる。病名だけを送った世代も、送った病名をすべて取消せば削除を受ける。12.3 の病名の部分の今の値（`ListAsync`）は取消した病名の版を含まない。12.5 の `resend-required` も同じ判定を使う。中途データの状態に `cancelledDiseaseCount` を足した。`diseases.md` 15.7 を正とする。）（#543 で変更：検査・栄養指導を中途データに入れ、削除を受ける前提を「今の処方も、受付の病名（取消を除く）も、当日の検査の指示の今の版も、生きている確定した栄養指導の記録もなく、『送り直すものなし』でもなければ 409」に広げた。「送り直すものなし」も、送った検査の明細の版がすべて取消した当日の指示の版で、送った栄養指導の明細の記録がすべて取消した記録のときまで広げた。409 の案内の文は「送り直す処方・病名・検査・栄養指導がない」。`billing-medical-data.md` 12.8 を正とする。）
- 受付が取消なら 409 `encounter-cancelled`。持ち主は送信の行の `owner`（どちらの持ち主でも、ZERO が送った中途データは ZERO が消す。12.6 と同じ「作った側が消す」）。
- トランザクション1で削除の送信（`kind = 'medical_data_deletion'`）と試行1を足し、監査 `billing_link.medical_data_deletion_requested` を積む。トランザクションの外で `DeleteMedicalDataAsync`（相手の中途データの識別子 `external_data_ref`。結果の行から）。トランザクション2は billing-link.md 6.0 のとおり。

削除の結果（`submission_attempt_result.outcome`。`submission_kind = 'medical_data_deletion'` のときだけ許す値を CHECK で縛る）：

| 部品の結果 | 結果 | 削除の状態 | 中途データの状態の見せ方 |
| --- | --- | --- | --- |
| `Deleted` | `deleted` | 削除済み | 「削除済み・送り直しが要る」 |
| `NotFound`（相手にその識別子の中途データがない） | `deleted` | 削除済み（すでにない） | 同上（相手で先に消されていても、送り直しの送る前の確かめが残りを数える） |
| `Rejected(Code)` | `rejected` | 削除できず | 「レセコンで訂正が要る」。12.5 の記録ができる。レセコンの側で拒否の理由を除いた（会計を戻したなど）後は、同じ削除の送信を送り直せる（`/resends`。試行を増やす。削除の送信は送る中身を持たないので、ZERO の側で直すものがない）。照会もできる（`deleted` なら削除済み） |
| `AuthFailure`・`OtherTerminalInUse`・`NotDelivered` | 今の分類のまま | 送り直せる | 今のまま |
| `Unknown`・例外・時間切れ | `unknown` | 不明 → 照会 | 「削除の結果が不明」 |

- 削除の照会（`/inquiries` を `kind` で分ける）：`FindMedicalDataAsync`（送信の鍵）を呼び、消す中途データの `external_data_ref` が返った中にあれば `still_present`（削除できていない。削除を送り直せる）、なければ `deleted`、`Unknown` なら `unknown`。照会の結果の値は「見つかった＝受理」の来院・中途データの照会と意味が逆になるので、`found`・`not_found` を使い回さず、別の値（`deleted`・`still_present`）にする（読み違いを型と CHECK で止める）。
- 削除の送信の行：消す中途データの行を指す `target_submission_id`。`FOREIGN KEY (tenant_id, target_submission_id, encounter_id, target_kind, generation) REFERENCES billing_link.submission (tenant_id, id, encounter_id, kind, generation)`（参照先に同じ列の `UNIQUE` を足す）。外部キーは既定の MATCH SIMPLE で、列の1つでも NULL なら何も確かめないので、外部キーに入る列はどれも削除の行で NULL にならないよう縛る：`tenant_id`・`encounter_id`・`generation` は今のまま NOT NULL、`target_submission_id`・`target_kind` は `CHECK ((kind = 'medical_data_deletion' AND target_submission_id IS NOT NULL AND target_kind IS NOT DISTINCT FROM 'medical_data') OR (kind <> 'medical_data_deletion' AND target_submission_id IS NULL AND target_kind IS NULL))`（`kind` は NOT NULL なので、どちらの項も NULL にならない。lessons の「DBの CHECK は OR の片方の項が NULL になると素通りする」）。`previous_generation_id` の外部キー（下）も同じで、`generation` が 2 以上の行では `CHECK ((generation = 1) = (previous_generation_id IS NULL))` が非NULL を強いる。受付・患者・鍵の列は消す中途データの行と同じ値を写す（外部キーの `encounter_id` で受付を縛る。鍵の列は `visit_link_id` の外部キーで BL-4 メモ 4.1 と同じく縛る）。明細の表は持たない。
- 1つの中途データの `generation` に削除の送信は1つ：今の `UNIQUE (tenant_id, encounter_id, kind, generation)` で守られる（試し直しは試行で増やす）。

**送り直し（新しい世代）**：今の送信の口 `POST /api/encounters/{encounterId}/medical-data-submissions` の本文に `replacesSubmissionId`（NULL 可）を足す。新しい世代でも、窓で見た内容の印 `expectedContentsVersion` が必須（違えば 409 `contents-changed`。`billing-medical-data.md` 6.1a。#543）。

- `replacesSubmissionId` があれば、トランザクション1の手順2（BL-4 メモ 6.1）を次に置き換える：指した送信がその受付の中途データの最大の `generation` n でなければ 409 `not-latest-generation`。次のどちらかのときだけ `generation` n+1 を作る。(a) n の削除が `deleted`。(b) n の状態が `rejected` 系・`not_delivered`・`not_found`・`conflict`（レセコンに ZERO の中身がない）で、n の写し（記録の数・処方と病名の集まり）と今の値を 12.3 の3 と同じく比べて、n の後に中身が変わっている。どちらでもなければ 409 `replace-not-allowed`（`accepted` 系・`partial` で削除していない、`unknown`、削除が `deleted` でない）。
- 新しい世代は、手順3〜10 をそのまま通る（処方を読み直し、明細を新しく作る。`record_change_count` も読み直す）。送る前の確かめ（手順7a）は、相手の中途データのうち、**削除済みでない** ZERO の中途データの送信の結果に載ったものだけを除く。削除済みの世代の識別子が相手の一覧に残っていれば数えて 409 `receipt-medical-data-exists`（削除を受理と読んだのに相手に残っている形で、二重に送らない）。照会（BL-4 メモ 6.4 の手順2）も同じく、削除済みの世代の識別子を除かない。
- 世代の行の結び付け：`previous_generation_id uuid`。`CHECK ((generation = 1) = (previous_generation_id IS NULL))`、`previous_generation integer GENERATED ALWAYS AS (generation - 1) STORED`、`FOREIGN KEY (tenant_id, previous_generation_id, encounter_id, kind, previous_generation) REFERENCES billing_link.submission (tenant_id, id, encounter_id, kind, generation)`。同じ受付・同じ種類のすぐ前の世代だけを指せる。
- 鍵ごとの一意の索引（`ux_submission_medical_data_key`、`generation = 1`）は変えない（同じ受付の2つ目の世代は同じ鍵で当たらないように `generation = 1` に絞ってある。別の受付は手順7 が `generation` 1 の行で止める）。
- `replacesSubmissionId` がなく、すでに中途データの送信があれば今のまま（手順2）。

**同じ世代の送り直し（BL-4 メモ 6.2）に足す確かめ**：送り直しは明細をそのまま送るので、トランザクション1の受付のロックの後に 12.3 の比べを行い、送信の後に中身が変わっていれば 409 `source-changed-since-submission`（何も書かない。画面は新しい世代の送り直しへ案内する）。変わった中身の古い明細を送らないため（HZ-111）。照会は止めない（相手にあるかを確かめるだけで、中身を送らない）。続けて、最初の送信と同じ止まる理由（訂正の下書き、患者番号の対応の変更など）も確かめる（`billing-medical-data.md` 6.2。#1039）。
- **レセコンの受付の取消の結果待ち・不明**（#1382。HZ-107）：同じ世代の送り直しも、最初の送信・新しい世代と同じく 409 `visit-cancellation-unsettled` で止める（12.13 の8。何も書かず、相手に送らない）。中身の比べより先に答える（`source-changed-since-submission` の案内する新しい世代も、取消の結果が分かるまでは断られるため）。

**状態**：中途データの状態（BL-4 メモ 6.3）は最大の `generation` の中途データの送信で決め、その世代に削除の送信があれば削除の状態を重ねて返す（`medicalData.deletion`：`deleting`・`deleted`・`rejected`・`unknown`・`still_present`・`not_delivered` 系）。「一部だけ登録」（`partial`）からの道は、削除 → 新しい世代（BL-4 メモ 6.3 の最後の項をこれで満たす）。

### 12.5 レセコンで直したことの記録（REQ-505 の3）

`POST /api/encounters/{encounterId}/billing-manual-resolutions`。本文 `{patientId, kind, submissionId, expectedCorrectionContentsVersion, note?, idempotencyKey}`。権限 `billing.operate`。（`expectedCorrectionContentsVersion` は #1327 で足した。下の「職員が見た内容との照らし」）

| `kind` | 受ける条件（受付のロックの後に確かめる） | 意味 |
| --- | --- | --- |
| `fixed_at_receipt` | `submissionId` が受付の今の記録の基準 R（12.3 の2。中途データの最大の `generation`、なければ来院の送信）で、受付に 12.3 の印が出ているか、R の削除が `rejected`。R でなければ 409 `not-latest-submission`。R の削除が `deleted`（削除の後・新しい世代の前）なら 409 `resend-required`（12.13 の1。#540 で変更：送り直すものがない（`resendRequired = false`）ときは受ける。`prescriptions.md` 15.8 の5）。職員が見た内容の印が今の内容と違えば 409 `contents-changed`（#1327） | レセコンの画面で訂正した。受付の印を、この記録の時点の中身まで消す |
| `receipt_visit_cancelled_at_receipt` | 受付が取消で、`receipt_system` の結び付けがある（12.6）。`submissionId` は NULL | レセコンの側で受付を取り消した |

表 `billing_link.manual_resolution`（確定版・保存期間あり。追記だけ。`zero_app` は SELECT・INSERT）：`id`、`seq`（`bigint GENERATED ALWAYS AS IDENTITY`。同じ R の記録の順を決める。上の最後の項）、`tenant_id`、`encounter_id`、`patient_id`、`kind`（CHECK）、`submission_id`（`fixed_at_receipt` では非NULL。`FOREIGN KEY (tenant_id, submission_id, encounter_id) REFERENCES billing_link.submission (tenant_id, id, encounter_id)`。`CHECK ((kind = 'fixed_at_receipt') = (submission_id IS NOT NULL))`）、`visit_link_id`（`receipt_visit_cancelled_at_receipt` では非NULL。`visit_link` への受付つきの外部キー。同じ形の CHECK）、写し `record_change_count`・`prescription_versions uuid[]`・`disease_versions uuid[]`（`fixed_at_receipt` では前の2つを非NULL、病名は BL-4b の後に非NULL。12.3 の3 で比べる）、`note`（NULL 可。200文字まで、制御文字なし。患者の情報を書かない旨を画面に出す。ログに出さない）、`resolved_at`（DB の `now()`）・`resolved_by`。監査 `billing_link.manual_resolution_recorded`（受付・患者・種類）。

- 「直した」を記録しても、台帳の送信の状態は変えない（受理のまま・削除できずのまま）。印と「訂正が要る」の示しだけが消える。
- 「直した」は「レセコンの中途データを今の中身に合わせた」の意味で、中途データはレセコンに残っている。このため、削除が `rejected` の中途データに `fixed_at_receipt` を記録しても、受付の取消の確かめ（12.6 の `MedicalDataLive`）からは外れない（意図した止め方。受付を取り消すなら、レセコンの側で拒否の理由を除いてから削除を送り直すか照会し、`deleted` にする）。
- 1回の記録で、その時点の受付の印（記録・処方・病名のすべての部分）を消す。部分ごとには記録しない（写しを全部の部分について持つので、記録の後に変わった部分だけが印に戻る）。
- 同じ R に `fixed_at_receipt` が2つ以上あれば、`seq` が最大の記録（最後の記録）の写しと比べる。`resolved_at` は DB の `now()`（トランザクションの始まり）で、受付のロックを取った順と前後が逆になりうるので、順の決めには使わない（12.2 の1 と同じ理由）。`seq` は受付のロックの下で INSERT するときに振られるので、ロックの順と一致する。
- 照合（BL-6）は、この記録を「職員が直したと言っている」として扱い、一致とは数えない（レセコンの中身を ZERO は確かめていない）。

**職員が見た内容との照らし**（#1327。HZ-111）。今までの口は、要求が届いた時点の内容を「直した」と記録していた。職員が画面の表を見てレセコンを直した後、記録が届くまでの間に医師が訂正を確定すると、見ていない訂正まで「直した」になり、「送った後に変わった」が消えてレセコンに古い内容が残る。中途データの送信の印（`billing-medical-data.md` 6.1a）と同じ考えで、見た内容の印を送らせて照らす。

印の材料は、「直した」の行が写すもの全部とする。どの受付の、どの患者の、どの送信（基準 R）か、診察の記録の変更の数（`ChangeCount`）、処方・病名・検査・栄養指導の今の版の ID の集まり（並びの違いで印を変えない）。

- R があれば、いつも全部を入れる。「送った後に変わった」が比べない部分（来院だけを送った受付の処方・病名・検査・栄養指導、件数が NULL の古い送信の検査・栄養指導）も省かない。
- 送信・削除の状態、前の「直した」の記録、結び付け、名前、時刻は入れない。状態の食い違いは、ほかの 409 が止める。
- 下見の `contentsVersion` とは別の印で、互いに通らない（下見の印には診察の記録の変更が入らず、止まる理由があると `null` になる）。
- DB に保存せず、ログ・監査・例外の文に出さない。中身と長さは約束にしない。

読み：`GET /api/encounters/{encounterId}/billing-submissions` の応答の**一番外側**に `correctionContentsVersion`（文字列か `null`）を足す。R がなければ `null`、あれば「送った後に変わった」の有無によらず値を入れる。`state`・`medicalData` の中、受付一覧、書き込みの応答には入れない（画面は書き込みの応答で `state` だけを差し替えるので、印だけが表より新しくなりうる）。「送った後に変わった」を決めたのと同じ読みの値から作り、もう一度読んで作らない。

書き：`expectedCorrectionContentsVersion` に、職員が見たときの `correctionContentsVersion` をそのまま入れる。

| 場合 | 結果 |
| --- | --- |
| `fixed_at_receipt` で、ない・`null`・空・文字列でない・形が違う | 400。何も書かない |
| 形は合うが今の印と違う（下見の印、別の受付の印を含む） | 409 `contents-changed`。何も書かない。応答に新しい印や内容を入れない |
| `receipt_visit_cancelled_at_receipt` で、ない | 受ける |
| `receipt_visit_cancelled_at_receipt` で、付いている | 400（この種類に `submissionId` を付けたときと同じ） |

`fixed_at_receipt` の確かめの順：

1. 受付が見えない → 404
2. 本文の誤り（印がないことを含む）→ 400
3. 受付のロックの後、患者が違う → 409 `record-context-mismatch`
4. 同じ鍵の記録がある → 200、今の状態。**印は比べない**（最初の操作が済んだ後の確かめ直しを断らない。二重に記録しない）
5. R でない → 409 `not-latest-submission`
6. 削除済みで、送り直しが要る → 409 `resend-required`
7. 印が違う → 409 `contents-changed`
8. 変わったところも、拒まれた削除もない → 409 `nothing-to-resolve`
9. 記録する

- 7 を 8 の前に置くのは、見た後に内容が送ったときのものへ戻ることがあるため。例：中途データを送る → 栄養指導の記録が確定（印が付く）→ 職員が表を見てレセコンに足す → その記録が取消される → 職員が［レセコンで直した］を押す。版の集まりが送ったときと同じになり「変わった」も消えるので、8 が先だと「直すものがない」と返り、レセコンに余分な内容が残ったことに気づけない。
- 照らしに使った値を、そのまま行に書く（間で読み直さない）。別の受付からの病名の取消はこの受付をロックしないので、照らしの直後に取消されうるが、古い集まりが写るので「送った後に変わった」が付く。
- 409 `contents-changed` では何も書かないので、見た後の変更で付いた「変わった」は残る。
- 止められないもの：レセコンを直した後に画面を読み直すと、表と印が両方新しくなり、照らしを通る。画面の窓の文で確かめさせる（`diseases-ui.md` 14.16）。

### 12.6 受付の取消（REQ-505 の4）と、ロックの順

**Reception の取消の手順の変更**（visit-flow.md 6.4、record-corrections.md 6.6）

- 今の「`awaiting_billing` なら 409 `encounter-billing-submitted`」（#422 の仮の止め）を外し、Reception が定め BillingLink が実装する口 `IEncounterReceiptCancellationCheck.CheckAsync(EncounterId)` に置き換える（`IEncounterRecordPresence` と同じ「起動を止める」口。登録がなければ起動しない。なければ「レセコンに何もない」と読んで取り消させてしまうため）。受付の行のロックの後、記録の有無の確かめの前に呼ぶ。BillingLink は表を読むだけで、ロックを取らない（BillingLink の書き込みはどれも同じ受付の行を先にロックするので、ロックの下で読めば食い違わない）。
- 口の答えと Reception の扱い：

| 答え | 条件（BillingLink の台帳で） | Reception の取消 |
| --- | --- | --- |
| `None` | 結び付けがなく、来院の送信がない・レセコンに何もない（`rejected` 系・`not_delivered`・`not_found`）。または `zero` の取消の送信が `cancelled` | 今のとおり取り消す |
| `ReceiptVisitConflict` | 結び付けがなく、`zero` の来院の送信が `conflict`（レセコンに同じ鍵の内容の違う受付がある。12.13 の2） | 409 `receipt-visit-conflict`（黙って取り消さない。レセコンの側を確かめ、照会し直す） |
| `ReceiptSystemOwned` | `owner = 'receipt_system'` の結び付けがあり、中途データがレセコンにない | 取り消す。応答に `receiptVisitCancellation: "at_receipt_required"` を入れ、画面は「レセコンの側で受付を取り消してください」と示す（ADR-0035 決定2、visit-flow.md 10.6）。受付一覧の取消の行には、12.5 の記録があるまで「レセコンで受付の取消が要る」を出す |
| `ZeroOwnedLive` | `owner = 'zero'` の結び付けがあり（来院が受理された）、取消の送信が `cancelled` でない | 409 `receipt-visit-cancellation-required`。画面は下の BillingLink の口へ進む |
| `MedicalDataLive` | 中途データの最大の世代がレセコンにある・ありうる（`accepted` 系・`partial`・`unknown`・送信中で、削除が `deleted` でない） | 409 `medical-data-deletion-required`（先に 12.4 で削除する。どちらの持ち主でも） |
| `Unsettled` | 来院の送信か取消の送信の最後の試行が `unknown`、または結果のない試行がある（送信中） | 409 `billing-state-unsettled`（先に照会する。送信のトランザクション1と2の間に取り消して、受理の結果を取消の受付に書く形を作らない） |

- 当てはまる答えが2つ以上あれば、`Unsettled` → `MedicalDataLive` → `ZeroOwnedLive` → `ReceiptVisitConflict` → `ReceiptSystemOwned` → `None` の順に先のものを返す（照会・削除が済むまで、ほかの判断をしない）。
- 記録・処方のある受付は今のとおり 409 `encounter-has-records`（HZ-105。記録をすべて取消してから）。口の確かめと記録の確かめは同じトランザクションで受付のロックの下に行う。
- 会計済み（`settled`。14.3）の受付は、記録をすべて取り消していても 409 `encounter-settled`（#542 で足した。この表の答えを聞く前に断る）。

**`zero` のレセコンの受付の取消**：`POST /api/encounters/{encounterId}/receipt-visit-cancellations`。本文 `{patientId, reason, idempotencyKey}`。権限は `billing.operate` と、ZERO の受付の取消の権限 `appointment.manage` の両方（下の「取消の権限の印」）。

**取消の権限の印**（6.4.1 の作る口と同じ形）：ZERO の受付を取り消しうる入口は、この取消の口だけでなく、`visit_cancellation` の送信への照会（`/inquiries`）と送り直し（`/resends`）もある（どちらも結果が `cancelled` ならトランザクション2で ZERO の受付を取消にする）。権限の確かめを口ごとの書き忘れに頼らないよう、型で強いる。

- Reception に `IEncounterCancellation.AuthorizeAsync(StaffId caller, ct)` を置く。`caller` は認証済みの職員から取った値だけを渡す（本文から取らない）。`appointment.manage` を確かめ、持たなければ拒否の記録（Reception の取消の口の 403 と同じ監査）を**それだけのトランザクションでコミット**して `null` を返す。持てば `EncounterCancellationGrant`（Reception の中でしか作れない封じた型。職員を持つ）を返す。
- `CanCancelLockedAsync(grant, …)`・`CancelLockedAsync(grant, …)` は印を引数に取る。印がなければ呼べないので、BillingLink のどの入口も権限の確かめを飛ばせない。取消の職員として記録するのは印の職員。
- 印を取る場所：取消の口、`visit_cancellation` の照会、`visit_cancellation` の送り直しの3つとも、**トランザクション1の前**（照会・送り直しは送信の行を読んで種類が `visit_cancellation` と分かった直後、受付のロックの前）。`null` なら 403 `forbidden` で、部品を呼ばず、台帳に何も書かない（拒否の記録だけが残る）。`/inquiries`・`/resends` の終点の権限 `billing.operate` はそのまま（来院・中途データ・削除の照会・送り直しは今のとおり `billing.operate` だけ）。
- `billing.operate` だけを持つ職員は、`visit_cancellation` の送信の状態を見ることはできるが、照会・送り直しはできない。画面はそのボタンを出さない（権限は応答の `allowedActions` で返す。画面の節で扱う）。

- トランザクションの前（ロックなし）：結び付けが `owner = 'zero'` でなければ 409 `receipt-visit-cancellation-not-used`（`receipt_system` は Reception の取消を使う）。
- トランザクション1：
  1. `IEncounterProgress.LockAsync`。取消なら 409 `encounter-cancelled`。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`。会計済み（`settled`）なら 409 `encounter-settled`（#542 で足した。14.3）。
  2. 同じ受付の取消の送信（`kind = 'visit_cancellation'`、`generation` 1）があれば、同じ鍵なら今の状態、違えば 409 `already-cancelling`。
  3. 結び付けを読み直す（`owner = 'zero'` でなければ 409）。中途データが `MedicalDataLive`・`Unsettled` なら上の表と同じ 409。
  4. Reception の公開メソッド `IEncounterCancellation.CanCancelLockedAsync(grant, …)`（記録・処方の有無。書き込まない。権限はトランザクションの前に印で確かめ済み）が否なら、その理由の 409（`encounter-has-records` など）。外へ送る前に ZERO の側で取り消せることを確かめる（レセコンだけ取り消して ZERO が残る形を減らす）。
  5. 取消の送信（`visit_link_id` を持つ。受付・患者・鍵の列は結び付けの値を写し、BL-4 メモ 4.1 の `visit_link` への外部キーで縛る。`cancellation_reason`（非NULL、Reception の理由と同じ検査）を持つ）と試行1を足す。監査 `billing_link.visit_cancellation_requested`。コミット。
- トランザクションの外：部品に足す `CancelVisitAsync(ReceiptVisitCancellation)`（結び付けの `external_visit_ref`。ORCA では `acceptmodv2` の取消。報告 2.4 の #8、見本 r1）。
- トランザクション2（billing-link.md 6.0 の5）：
  1. `IEncounterProgress.LockAsync`（受付の行）。
  2. 結果の行と監査を書く。
  3. 結果が `cancelled`（レセコンの受付を取り消せた）なら、同じトランザクションで `IEncounterCancellation.CancelLockedAsync(grant, encounter, patient, reason)` を呼ぶ（Reception の取消の手順の中身。予約を予約済みに戻すことを含む）。Reception は記録・処方の有無を確かめ直し、取消にする。
  4. コミット。
- 応答：取消の送信の状態と、ZERO の受付の状態。

**ロックの順**（visit-flow.md 6.0、billing-link.md 6.0 の「受付のいまの状態の行 → 自分の行 → 予約の行 → 監査」をそのまま守る）

| 手順 | 取る順 |
| --- | --- |
| Reception の取消（今の口） | 受付の行 → （BillingLink の表を読むだけ。ロックなし）→ 記録・処方を読むだけ → 受付の状態の行の書き込み → 予約の行 → 監査 |
| 取消の送信のトランザクション1 | 受付の行 → BillingLink の行（送信・試行の INSERT）→ 監査 |
| 取消の送信のトランザクション2 | 受付の行 → BillingLink の行（結果の INSERT）→ Reception の取消（受付の状態の行は手順1でロック済み。予約の行）→ 監査 |
| 削除・送り直し・照会 | 今の送信と同じ（受付の行 → BillingLink の行 → 監査） |

- `CancelLockedAsync`・`CanCancelLockedAsync` は、呼ぶ側が同じトランザクションで受付の行をロックしていることを前提にし、受付の行を取り直さない（取り直しても同じトランザクションなので待たないが、前提を口の説明に書く）。Reception の取消の口とこのメソッドは、中の処理を1つにする（6.4.1 の作る口と同じ。試験が両方の入口を通す）。
- 外への呼び出しはどれもトランザクションの外（ADR-0023 決定6）。どのトランザクションも受付の行を最初に取るので、取消・送信・削除・記録の確定・結び付けは受付ごとに1件ずつになる。

**取消の結果**（`submission_kind = 'visit_cancellation'` のときだけ許す値）

| 部品の結果 | 結果 | ZERO の受付 | 示すこと |
| --- | --- | --- | --- |
| `Cancelled` | `cancelled` | 取消にする（3） | ― |
| `NotFound`（相手にその受付がない。取消済み） | `cancelled` | 取消にする | ― |
| `Rejected(Code)`（中途データがある・会計済みなど） | `rejected` | 取り消さない | 「レセコンの受付を取り消せませんでした」（REQ-505 の4）。レセコンの側を確かめる。拒否の理由をレセコンの側で除いた後は、同じ取消の送信を送り直せる（`/resends`。印が要る）。職員がレセコンの側で手で受付を取り消したときは、照会（`NotFound` → `cancelled`）で ZERO の受付も取消になる |
| `AuthFailure`・`OtherTerminalInUse`・`NotDelivered` | 今の分類 | 取り消さない | 取消を送り直せる（印が要る） |
| `Unknown` | `unknown` | 取り消さない | 照会する |

- 取消の照会：`FindVisitAsync`（`KnownRef` に結び付けの受付の識別子）が `NotFound` なら `cancelled`（照会のトランザクション2で上の3と同じく ZERO の受付を取消にする。理由は送信の行の `cancellation_reason`、取消の職員は照会した職員で、照会の前に取った印の職員）。`Found` なら `still_present`（取消を送り直せる）。取消の送信の状態は、最後の試行の結果で書き分ける：`rejected`（拒まれた。理由を除いて送り直す・照会する）、`still_present`（照会でまだあった。送り直す）、`not_delivered` 系（届かなかった。送り直す）、`unknown`（照会する）。削除の送信（12.4）も同じく、`rejected`・`still_present`・`not_delivered` 系・`unknown` を書き分け、どれからも送り直し・照会で `deleted` へ進める。`KnownRef` の受付が取り消されて鍵と時刻の探し方に落ち、別の受付を見つけた場合も `still_present`（取り消せたと言い切れないので安全側）。
- トランザクション2の 3 で Reception が取消を拒んだ（トランザクション1の後に記録の下書きができた）とき：結果 `cancelled` は書き、ZERO の受付は取消にしない（結果を書かずに捨てると、レセコンで取り消した事実が台帳から消える）。応答は 409 `encounter-has-records`（`receiptVisitCancelled: true`）。受付は「レセコンの受付は取消済み」の状態で残り、来院の送り直し・中途データの送信・送り直しは 409 `receipt-visit-cancelled`（取り消したレセコンの受付に送らない。結び付けは残るので、ほかの確かめより先に止める）。職員は下書きを破棄・記録を取消してから Reception の取消を行う（口の答えが `None` になる）。同じ受付で診療を続けることはできない（結び付けは外さない。4.1。続けるなら新しい受付を作る）。まれな形として、外す操作は作らない（11節の8）。

### 12.7 部品の口と模擬の相手に足すもの

```csharp
Task<ReceiptVisitCancelOutcome> CancelVisitAsync(ReceiptVisitCancellation cancellation, CancellationToken ct);
public sealed record ReceiptVisitCancellation(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, ExternalPatientNumber Patient,
    DateOnly ServiceDate, ReceiptDepartmentCode Department, ExternalVisitRef Ref);
// 結果：Cancelled、NotFound、Rejected(Code)、AuthFailure、OtherTerminalInUse、NotDelivered、Unknown(Cause, Code?)
```

- `DeleteMedicalDataAsync` は BL-4 で口と模擬を作った（使うのは BL-5）。
- 模擬の相手：受付の取消（取り消した受付は一覧・照会に出ない。5節の約束）。その受付に削除していない中途データがあれば `Rejected`（ORCA の振る舞いは【要確認】。7.2）。会計済みの印のある受付・中途データは `Rejected`。故障の値に「取消・削除の応答が届かない（`Unknown`。相手では済んでいる／済んでいない、の2つ）」を足す。
- 組C に C16「取り消した受付は一覧・照会に出ず、同じ内容を送ると新しい識別子で受け付けられる（報告 2.4 の #8）」、C17「削除した中途データは照会に出ず、同じ鍵で送れる（C14 と同じ）。会計済みは `Rejected`」を足す。M4 の ORCA の部品の受入条件に含める。

### 12.8 #430（BL-4）・#466（病名）・#422 との関係

| 相手 | 関係 |
| --- | --- |
| #430（BL-4、取り込み済み） | 明細が元の処方の版を指すこと（BL-4 メモ 4.3）を 12.3 の処方の写しにそのまま使う（新しい列を足さない）。BL-4 メモ 6.2 の「送り直しは明細をそのまま送る」に、中身が変わっていたら 409 の確かめを足す（12.4）。「一部だけ登録」の削除と送り直し（BL-4 メモ 6.3 の最後の項）を 12.4 で満たす。送る前の確かめと照会で、削除済みの世代の識別子を除かない（12.4）。`kind` の CHECK に `'medical_data_deletion'`・`'visit_cancellation'`、試行・結果の `submission_kind` の CHECK に同じ値を足す。結果の `outcome` に `deleted`・`still_present`・`cancelled` を足し、`submission_kind` との組を CHECK で縛る（来院・中途データの送信に `deleted`・`cancelled` を書けない。削除・取消に `accepted`・`found` を書けない）。BL-4 の移行（`20261209020000_MedicalDataSubmission.cs`）のうち、書き換える制約は次のとおり（緩めすぎないよう、種類ごとの条件に分けて書く）：`ck_submission_kind`（2つの種類を足す）、`ck_submission_visit_link`（今は `(kind = 'medical_data') = (visit_link_id IS NOT NULL)`。削除・取消の行も `visit_link_id` を持つので `(kind IN ('medical_data','medical_data_deletion','visit_cancellation')) = (visit_link_id IS NOT NULL)` にする）、`ck_submission_attempt_kind`、`ck_attempt_result_outcome`、`ck_attempt_result_mode_outcome`（照会に `deleted`・`still_present`・`cancelled`、送信に `deleted`・`cancelled` を、`submission_kind` との組で足す）、`ck_attempt_result_ref`（削除・取消の結果は相手の識別子を持たない）。`ck_submission_drug_item_count`・`ck_submission_disease_item_count`・`ck_submission_medical_data_items`・`ck_submission_medical_data_owner` は `kind = 'medical_data'` だけを縛る形なので変えない（削除・取消の行は件数が NULL で通る）。足す制約は 12.3（`record_change_count`）・12.4（`target_*`・`previous_generation_id`）・12.6（`cancellation_reason`） |
| #466（病名。diseases.md 12節の未決2） | 病名の印は「その受付で確定した版の ID の集まり」（4.3 の `ListAsync`）で比べ、`IsCurrent` を比べない。diseases.md 4.4 の不変条件（「診察終了」の後に集まりが変わらない）が成り立つ間は、病名で印は付かない。後の受付で病名を変えても、前の受付の印にはならない（後の受付の中途データで送る。`IsCurrent` で送るかは diseases.md 12節の未決3、BL-4b）。不変条件が崩れる2つの将来の変更は、この比べで自動的に印になる：(1) 受付の状態の手での戻し（visit-flow.md 10.1）の後に増えた版は、その受付の集まりに入るので印が付く（未決2 の「BL-5 の『送った後に変わった』と一緒に扱う」をこれで満たす。戻しのチケットに「送った受付を戻して版を足すと印が付く」試験を受入条件として足す）。(2) 病名の取消（#470。12節の表の「病名の取消」）は `ListAsync` が取消した病名を返さなくなるので集まりが変わり、印が付く。病名の写しは BL-4b（#467）が `submission_disease_item` に版の ID を持つことで揃う。BL-5 が BL-4b より先に入るときは、病名の部分を比べない（病名の明細がまだ送られないため）。BL-4b の受入条件に「送った病名の版の集まり＝送った時点の `ListAsync` の集まり」と「病名の部分を 12.3 の比べに足す」を足す（PM に知らせる） |
| #422（記録の訂正・取消） | `IEncounterRecordFacts` に `ChangeCount` とまとめて読むメソッドを足す（Records の公開の型の変更。12.3）。#422 の仮の止め（`awaiting_billing` の取消を 409 `encounter-billing-submitted`）を 12.6 の口に置き換える。試験 `HZ111_H1_after_sending_a_voided_encounter_cannot_be_cancelled_and_stays_marked` は、設計の変更（送った受付も、レセコンの受付を取り消してから取り消せる）で期待が変わる。緩めではなく置き換えなので、PR に理由（この節）を書き、試験の変更として独立のレビューを受ける（CLAUDE.md の3）。新しい試験は「レセコンの受付を取り消さないと 409、取り消した後は取消になる」を確かめる。`RecordsTypes.cs` の `LastChangedAt` の説明（「送信の時刻と比べて『送った後に変わった』を決める」）は、実装の PR で「示すためだけに使う」に直す。record-corrections.md 4.2・6.6 には、この節を指す1行を足した |
| REQ-405（処方の訂正・取消。チケットはまだない） | 処方の訂正は新しい版、取消は追記だけの表（prescriptions.md 5節）で、`CurrentVersions` が変わるので 12.3 の印が付く。BL-5 の試験は、処方の版を所有者の接続で足して作る（prescriptions.md 11.1 の H2 と同じ作り方）。処方のある受付は今は取り消せない（`IEncounterRecordPresence`）ので、中途データのある受付の取消（12.6 の `MedicalDataLive`）は、REQ-405 の後に通しで確かめる |

### 12.9 失敗したとき

| 場面 | 扱い |
| --- | --- |
| 中身が変わった中途データを同じ世代で送り直そうとした | 409 `source-changed-since-submission`。新しい世代で送り直す（受理済みなら先に削除） |
| 削除していない受理済みの中途データがあるのに新しい世代を送ろうとした | 409 `replace-not-allowed`。先に削除する |
| 削除がレセコンに拒まれた | 「レセコンで訂正が要る」。レセコンで直して 12.5 を記録する |
| 削除の結果が不明 | 照会する。`still_present` なら削除を送り直す |
| 削除を受理と読んだのに、相手に残っていた | 新しい世代の送る前の確かめで 409 `receipt-medical-data-exists`（12.4）。レセコンで確かめる |
| `zero` で受付を取り消そうとしたが、レセコンの受付が生きている | Reception の取消は 409 `receipt-visit-cancellation-required`。レセコンの受付の取消の口から行う |
| レセコンの受付を取り消せなかった | ZERO の受付は取り消さない。「レセコンの受付を取り消せませんでした」と示す（REQ-505 の4）。レセコンの側で理由を除いて送り直すか、手で取り消して照会する（12.6） |
| 削除がレセコンに拒まれ、その後に受付を取り消したい | `fixed_at_receipt` では `MedicalDataLive` から外れない（中途データはレセコンに残る）。レセコンの側で理由を除いて削除を送り直すか照会し、`deleted` にしてから取り消す（12.5） |
| `appointment.manage` のない職員が、取消の送信を照会・送り直そうとした | 403。部品を呼ばず、台帳に書かず、拒否の記録だけ残す（12.6 の取消の権限の印） |
| レセコンの受付は取り消せたが、ZERO の受付を取り消せなかった（その間に記録ができた） | 結果は `cancelled` で残し、受付は「レセコンの受付は取消済み」。以後の送信は 409 `receipt-visit-cancelled`。記録を片付けてから Reception の取消を行う |
| `receipt_system` で受付を取り消した | ZERO の受付は取消。レセコンの側で取り消すよう示し、12.5 の記録まで一覧に出す。取り残しは照合（BL-6）でも見つかる |
| 中途データがレセコンにある受付を取り消そうとした | 409 `medical-data-deletion-required`（先に削除） |
| 送信中・結果不明の受付を取り消そうとした | 409 `billing-state-unsettled`（先に照会） |

### 12.10 どう確かめるか

自動の試験（7.1 に続ける。名前に番号と HZ-111 を入れる）：

| 番号 | 確かめること |
| --- | --- |
| M3B-17 | 印：中途データを送った後に、記録の訂正・取消・2件目の記録の確定、処方の版の追加（所有者の接続で入れる）をそれぞれ行うと `changedAfterSubmission` の `parts` に出る。下書きの保存・破棄では出ない。送った明細の版の集まりが送った時点の `CurrentVersions` と一致する（不変条件）。**時計の見落とし**：訂正のトランザクションを送信のトランザクション1より先に始め（`now()` が早い）、送信のコミットの後に版を足しても印が出る（`requested_at` と時刻で比べる変異で落ちる）。来院の送信だけの受付では、処方の変化で印が出ず、記録の訂正で印が出て、12.5 で消える。**記録の基準 R**：来院の後に訂正し、その後に中途データを送ると印が出ない（来院の送信の古い数と比べる変異で落ちる）。削除 → 新しい世代の受理で印が消える。記録をすべて取消すと、R が来院でも中途データでも印が出る。来院の送信が `rejected` の受付には印が出ない |
| M3B-18 | 12.5：「レセコンで直した」を記録すると受付の印（記録・処方の両方）が消え、その後にさらに訂正すると、変わった部分だけ印が戻る。同じ R に2回記録すると、2回目の写しと比べる（最初の記録と比べる変異で落ちる）。R でない送信（来院の送信、前の世代）への記録は 409 `not-latest-submission`。印がない・削除が `rejected` でない送信への記録は 409。削除が `rejected` で記録した受付は、受付の取消で 409 `medical-data-deletion-required` のまま。`note` の検査 |
| M3B-19 | 削除：受理・警告つき受理・一部だけ登録の中途データを削除すると、削除の送信が台帳に増え、模擬の相手から消える。`unknown`・`conflict` などは 409。削除の照会（`deleted`・`still_present`）。同じ世代に2つ目の削除はできない（同時でも）。削除が `rejected` の後に、模擬の相手で拒否の理由を除くと、削除の送り直しで `deleted` になる。所有者の接続で、削除の送信が別の受付・別の世代・来院の送信を指す行、削除に `accepted` を書く行、中途データに `deleted` を書く行が拒まれる。NULL を当てた行も：`target_kind` を NULL にした削除の行（別の受付の来院の送信を指す）、`target_submission_id` を NULL にした削除の行、来院・中途データの行に `target_*` を入れた行 |
| M3B-20 | 新しい世代：削除の後に `replacesSubmissionId` で送ると、処方を読み直した明細で `generation` 2 が受理される。削除の前・`unknown` のときは 409 `replace-not-allowed`。`rejected` で中身が変わったときは新しい世代を作れ、中身が変わっていなければ 409。同じ世代の送り直しは中身が変われば 409 `source-changed-since-submission` で、模擬に届かない（確かめを外す変異で落ちる）。削除を受理と読んだが相手に残っている（模擬の故障の値）と、新しい世代の送る前の確かめが 409 `receipt-medical-data-exists`（削除済みの世代を除く変異で落ちる）。`previous_generation_id` の外部キーが、別の受付・2つ前の世代を指す行を拒む |
| M3B-21 | 受付の取消（`zero`）：来院が受理された受付の Reception の取消は 409 `receipt-visit-cancellation-required` で何も書かない。取消の口で、模擬の相手の受付が取り消され、同じトランザクションで ZERO の受付が取消になり、予約が予約済みに戻る。相手が拒むと ZERO の受付は残り、取り消せなかったことが示される。`unknown` → 照会 → `NotFound` で ZERO の受付が取消になる。相手が拒んだ後に、模擬の相手で理由を除いて送り直すと取消になる。トランザクション1と2の間に下書きを作ると、結果は `cancelled`・受付は残り、以後の送信・中途データは 409 `receipt-visit-cancelled`。中途データがあれば 409 `medical-data-deletion-required`、送信中・不明なら 409 `billing-state-unsettled`（送信のトランザクション1の後、2の前に取り消しを試す順番の試験。口を外す変異で、受理の結果が取消の受付に書かれることを確かめる）。`appointment.manage` のない職員は 403 で部品が呼ばれない。**取消の権限の印**：`billing.operate` だけを持つ職員が、`unknown` の取消の送信を照会しても、`not_delivered` の取消の送信を送り直しても 403 で、部品が呼ばれず、ZERO の受付は取消にならず、拒否の記録が残る（照会・送り直しの入口で印を取らない変異で落ちる） |
| M3B-22 | 受付の取消（`receipt_system`）：結び付けのある受付を Reception の取消で取り消せ、応答に `at_receipt_required` が出て、模擬の相手には何も届かない。12.5 の記録まで一覧に「レセコンで受付の取消が要る」が出る |
| M3B-23 | `IEncounterReceiptCancellationCheck` の登録がなければ起動が止まる。Reception の取消の口と `CancelLockedAsync` が同じ試験を通る |
| M3B-24 | 組C の C16・C17 |
| M3B-25 | 権限・照らし合わせ：削除・新しい世代・直した記録・取消の口が、本文の患者・受付の違いで 409 `record-context-mismatch`（部品を呼ばない）、`billing.operate` のない職員で 403。ログ・監査に理由・`note`・相手の識別子が出ない |

並行の守り（M3B-19 の同じ世代の2つ目の削除、M3B-21 の送信と取消の順番）は、守りを外す変異で落ちることを出す前に確かめる（lessons #153・#188）。

実装の後に動かして確かめること：

- `scripts/dev-app.sh` で、`zero` の医療機関で処方を確定 → 来院・中途データを送る → 医師で記録を訂正 → 受付一覧と画面B に印が出る → 削除 → 新しい世代で送り直す → 印が消える、を画面で通す。`scripts/dev-app.sh psql` で世代と削除の送信の行を見る。
- 記録をすべて取消した受付を、レセコンの受付の取消から取り消し、受付一覧の状態と予約の戻りを見る。`receipt_system` の医療機関で `RS0001` を結び付けた受付を取り消し、示しと 12.5 の記録を見る。
- 手元の WebORCA で（調査担当に頼んでよい。製品の連携先は切り替えない）：中途データのある受付の取消が拒まれるか、会計済みの中途データの削除の応答、削除の後に `tmedicalgetv2` に出ないか、取り消した受付が受付一覧（class=03）に出るか。

### 12.11 危険事象の一覧への書き足し（BL-5 の実装の PR で analyst に頼む）

- HZ-111：送った時点の写し（記録の数・処方と病名の版の集まり）と今の中身の比べで印を付ける（時計の前後に頼らない。12.3）。中身が変わった中途データを同じ世代で送り直さない（12.4）。削除してから新しい世代で送る。削除できないときは「レセコンで訂正が要る」と示し、直したことを記録できる（12.5）。試験 M3B-17〜20。「まだ確かめていないこと」から、送った後の訂正・取消の送り直し（BL-5）を外し、REQ-405 の後の通しの確かめ（12.8）と、病名の部分（BL-4b）を残す。
- HZ-107：削除を受理と読んだのに相手に残っていても、新しい世代の送る前の確かめで止める（12.4。M3B-20）。
- HZ-106・HZ-105：`zero` では、レセコンの受付を取り消せたトランザクションで ZERO の受付を取り消し、レセコンの受付が生きたまま ZERO の受付だけが取消になる形を作らない（12.6。M3B-21）。`receipt_system` の取り残しは示しと照合で見つける。
- HZ-123（送った後に取消した受付で、レセコンに来院が残る）：12.6 の取消の口で閉じる（`zero`）。`receipt_system` は示しと 12.5 の記録、照合（BL-6）。対策の「送った後の受付は取り消せない」（409 `encounter-billing-submitted`）を「レセコンの受付を取り消してから取り消す」に差し替え、試験 `HZ111_H1_after_sending_a_voided_encounter_cannot_be_cancelled_and_stays_marked` を M3B-21 の試験に差し替える（12.8）。
- HZ-105：「対策（#422）」の 409 `encounter-billing-submitted` を、`IEncounterReceiptCancellationCheck`（12.6）に置き換える。
- 新しい危険事象の案：(a) 印が消えない・誤って付くことで印を見慣れる（12.3 の記録の基準 R で、普段の流れで消える形にした。M3B-17）。(b) `zero` の取消・削除が拒まれた後に受付を閉じられない（12.4・12.6 の送り直し・照会の道。M3B-19・21）。(c) ZERO の受付が「レセコンの受付は取消済み」のまま残り、記録を確定しても会計に届かない（12.6 の最後の形。画面の節で、受付一覧・診察画面に示すかを決める）。

### 12.12 画面

画面設計担当（`ux-designer`）が `billing-link-m3-ui.md` に節を足す：印（どの部分が変わったか・最後に変わった時刻）、削除と新しい世代の送り直しの流れ（削除の前に「レセコンから中途データを消す」ことを確かめさせる）、「レセコンで訂正が要る」と直した記録、受付の取消のダイアログ（画面R3）の `zero`・`receipt_system` の分かれと 409 の示し。「レセコンで直した」の記録の履歴（職員・日時・どの送信か）を画面B に消さずに出す（セキュリティの推奨）。「レセコンの受付は取消済み」で残った受付（12.6 の最後の形）を、受付一覧に加えて診察画面・記録の確定の場面にも示すか。`visit_cancellation` の照会・送り直しは `appointment.manage` のない職員には出さない（12.6）。約束に当たる点：削除・取消の確かめの画面に、患者・受付・レセコンの受付（診療日・診療科）を出し、応答の `patientId`・`encounterId` を開いている受付と照らす（#224 の共通の仕組み）。

### 12.13 実装で決めたこと（#431 の実装の PR）

1. **削除済みの世代への「レセコンで直した」**：R の削除が `deleted` のとき（削除の後・新しい世代の前）、`fixed_at_receipt` は 409 `resend-required` で何も書かない。記録すると印が消えて新しい世代の送り忘れ（HZ-111）か、レセコンの手入力と新しい世代の二重（HZ-107）になりうるため（#431 のPMの記録、PR #476 の臨床安全の必須1）。12.5 の表に反映した。
2. **`zero` の `conflict` の受付の取消**：12.6 の表の当初の `None`（示しなしで取り消す）を、答え `ReceiptVisitConflict`（409 `receipt-visit-conflict`）に替えた。レセコンに同じ鍵の受付があり内容が違う形で、黙って取り消すと ZERO は取消なのにレセコンの来院が残りうる（#431 の臨床安全の推奨3）。職員はレセコンの側を確かめて照会し直す（`not_found` になれば `None`）。
3. **`previous_generation`**：12.4 の「`generation - 1` の生成列」は、行を写して入れ直す DB の試験（`INSERT … SELECT *`）と両立しない（生成列に値を入れると PostgreSQL が拒む）ので、普通の列にし、挿入・更新の前のトリガー `billing_link.submission_previous_generation` で `generation - 1`（前の世代がなければ NULL）を入れる。結果は生成列と同じ。同じ理由で `manual_resolution.seq` は `GENERATED BY DEFAULT AS IDENTITY`（アプリは値を渡さない）。
4. **削除の送信の `previous_generation_id`**（PR #476 の推測できなかった点の2）：`CHECK ((generation = 1) = (previous_generation_id IS NULL))` は `kind = 'medical_data'` だけに当て、削除・取消の行は `previous_generation_id IS NULL` に縛る。削除の行は `target_*` の外部キー（同じ受付・同じ世代）で中途データを指すので、世代の結び付けは要らない。2つ目以降の世代も削除できる。
5. **`record_change_count` の必須**：`kind <> 'medical_data' OR record_change_count IS NOT NULL` を、来院の送信の必須の NOT VALID の CHECK（`ck_submission_new_visit_registration_required`。NOT VALID の CHECK は1つにまとめる #427 の決まり）に足して作り直し、来院の送信の行は DB では必須にしない（来院の送信の行を列を知らずに写す既存の DB の試験（#246・#427）があるため）。アプリは来院の送信にも必ず入れる。NULL の行は記録の部分を当初の案の時刻で比べる。削除・取消の行は NULL に縛る。
6. **`cancellation_reason`**：取消の行だけが持つ（`(kind = 'visit_cancellation') = (cancellation_reason IS NOT NULL)`。PR #476 のセキュリティの推奨）。200文字まで、空白だけを拒む。取消の行は `generation = 1` に縛る。
7. **照会・送り直しの状態**：削除・取消の送信は、`rejected`・`still_present`・`not_delivered` 系から送り直せ、`unknown` を含むそれらから照会できる。`deleted`・`cancelled` の後は 409 `already-completed`。取消の送り直しは、外へ送る前に 12.6 の手順3・4（中途データ・送信中・記録の有無）を確かめ直す。中途データの照会は、相手にない・届かなかった（`not_submitted`）後も受ける（同じ世代の送り直しが 409 `source-changed-since-submission` のときに、相手にあるかを確かめる道を残す）。最大の世代でない中途データの送信の照会・送り直しは 409 `not-latest-generation`。
8. **取消の送信中の中途データの送信**：取消の送信が送信中・不明の間は 409 `visit-cancellation-unsettled`、取消の結果が `cancelled` になった受付は 409 `receipt-visit-cancelled`（来院の送信・照会・送り直しも同じ）。
   - `visit-cancellation-unsettled` は、最初の送信・新しい世代・同じ世代の送り直し（自動の送り直しを含む）のどれでも返す。中途データの照会は、中身を送らないので止めない（#1382）。
   - 取消の**送信**は記録の残る受付では断られるが、取消の**照会**は記録の有無を見ない。取消が拒まれた後に記録を作り直して中途データを送った受付では、中身が変わらないまま取消が不明になる。中身の比べ（12.4）では止まらないので、この確かめが要る。
   - 送り直しでの順番：患者・受付の照らし合わせ、同じ鍵の試行、最大の世代か、中途データの状態（`already-accepted`・`inquiry-required` など）の後、中身の比べ（`source-changed-since-submission`）の前。中途データの状態を先に答えるのは、ほかの職員が送った分がある受付で、画面が「1つも送っていません」と書かないため（`billing-link-m3-ui.md` 14.5。HZ-107）。一覧を読んだ後の入り直しでも、もう一度確かめる。
   - 自動の送り直しがこれで止まったら、取消の結果が分かっても自動では再開しない（`billing-automation.md` 7.3。職員が送り直す）。
   - 来院の送信の送り直しには足さない：取消を送れるのは来院が受理された受付だけで、受理された来院の送り直しは 409 `already-accepted` で止まる。
9. **予約の戻し**：レセコンの受付を取り消した後の「会計待ち」の受付の取消でも、予約を予約済みに戻す（`ReturnAppointmentOnCancelAsync` の戻せる状態に会計待ちを足した。#422 の「診察終了」と同じ扱い）。
10. **取消・削除の送信の読み出し**（PR #478 の臨床安全の必須1）：12.6 の「`billing.operate` だけを持つ職員は `visit_cancellation` の送信の状態を見ることはできる」を、画面Bの台帳の応答（`GET /api/encounters/{id}/billing-submissions`。権限は今のまま）で満たす。応答に `visitCancellation`（取消の送信）と `medicalDataDeletion`（中途データの最大の世代の削除の送信）を足し、どちらも `{submissionId, targetSubmissionId, status, needsInquiry, lastAttempt}`（なければ `null`。`status` は 12.4・12.6 の状態、`needsInquiry` は `unknown` のとき。理由・相手の識別子は入れない）。受付一覧の行の `billing` と画面Bの `state` にも取消の送信の状態 `visitCancellation`（なければ `null`）を足す。`receiptVisitCancellation` に値 `cancelled_at_receipt`（取消の送信が `cancelled` なのに ZERO の受付が取消でない。12.6 の最後の形）を足す。画面を開き直した後も、照会・送り直しに要る送信の ID を API から読めるようにするため（送った直後の応答の鍵だけに頼ると、取消・削除が閉じない）。照会・送り直しのボタンの出し分け（`allowedActions`）は画面の節（12.12）で決める。
11. **取消の照会・送り直しで印を取る位置**（PR #478 のコードレビューの推奨1）：12.6 は「種類が `visit_cancellation` と分かった直後」に印を取るとしたが、実装は、本文の患者・受付と送信の行の照らし合わせ（409 `record-context-mismatch`。何も書かず部品も呼ばない）の後に印を取る。照らし合わせで止まるものは台帳にも外にも何も残さないので、印の前に行っても権限の確かめの漏れにはならない。

## 13. 台帳とレセコンの照合（BL-6。#432 で決めた）

#432 の受入条件1（着手前の計画）。土台は visit-flow.md 10.6、ADR-0035（決定2・6・7）、ADR-0006（差分の照合）、この設計メモの 5節（`ListVisitsAsync` の約束）・6.2（`encounter_already_linked`）・12.5（「直した」は一致と数えない）・12.9（取り残しは照合で見つける）。危険事象は HZ-107（主）、HZ-123、HZ-111。受入テストの PR #481 のレビュー（コード・セキュリティ・臨床安全）の必須を、この節の決め方に入れた。

### 13.1 目的と利用場面

医事職員が日付を指定して照合を手で実行し（自動の実行は BL-8）、ZERO の台帳とレセコンの受付・中途データの食い違いを一覧で見る。照合は読むだけで、台帳・試行・結果・結び付けにも、相手の送信・取消にも書かない。見つけた食い違いをどうするか（照会・送り直し・レセコンの側の取消・「直した」の記録）は職員が決める。結果と、照合した職員・日時は追記だけの表に残る（REQ-504 の3）。

### 13.2 表（どちらも確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

`billing_link.reconciliation_run`（照合の実行。1回の照合に1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー `(tenant_id, id)`。監査の対象のID |
| `tenant_id` | `uuid` | 非NULL |
| `service_date` | `date` | 非NULL。照合の対象の日 |
| `owner` | `text` | 非NULL、`zero`・`receipt_system`。照合したときの持ち主の設定（兆しの印を決めた値） |
| `outcome` | `text` | 非NULL、`completed`・`could_not_reconcile` |
| `unknown_cause` | `text` | `could_not_reconcile` のときだけ非NULL（受付の一覧の不明の原因の符号か `medical_data_list_unavailable`） |
| `item_count` | `integer` | 非NULL、0以上。`could_not_reconcile` なら 0 |
| `reconciled_at` | `timestamptz` | 非NULL、DB の `now()`（アプリは時刻を入れない） |
| `reconciled_by` | `uuid` | 非NULL。照合した職員（`StaffId`） |

`billing_link.reconciliation_item`（照合の行。実行ごとに `seq` が1から）

| 列 | 中身 |
| --- | --- |
| `run_id`・`seq` | 実行への外部キー（`ON DELETE RESTRICT`）、`UNIQUE (tenant_id, run_id, seq)` |
| `kind` | `match`・`mismatch`・`zero_only`・`receipt_only` |
| `encounter_id`・`patient_id` | ZERO の受付と患者。`receipt_only` だけが受付を持たない。`receipt_only` の `patient_id` は、患者番号のいまの対応があれば入る |
| `submission_id` | 来院の送信（`(tenant_id, submission_id, encounter_id)` で送信に外部キー）。receipt_system の結び付けだけの受付は NULL |
| `visit_link_id` | 受付の結び付け（`(tenant_id, visit_link_id, encounter_id)` で外部キー） |
| `external_visit_ref` | レセコンの受付の識別子（結び付けの値か、一覧の値）。`zero_only` だけが NULL |
| `zero_visit_state` | 来院の送信の最後の試行の状態（`unknown`・`rejected` など。送信中は `sending`、試行なしは `none`）。receipt_system の結び付けだけの受付は `linked`。`receipt_only` は NULL |
| `zero_encounter_cancelled` | ZERO の受付が取消か |
| `reasons` | 食い違いの理由（`text[]`、非NULL）。`mismatch` だけが1つ以上持つ。値は 13.3・13.4 の表の符号だけ |
| `owner_split_sign` | 持ち主が `zero` の医療機関の `receipt_only` の行（ORCA の受付画面でも受け付けた兆し）。`receipt_only` 以外は false |
| `encounter_already_linked_unknown` | 来院の送信の最後の結果が原因 `encounter_already_linked` の「不明」（6.2）。受付のある行だけ |
| `receipt_patient_number`・`receipt_department_code`・`receipt_physician_code`・`receipt_visit_time` | 一覧で見たレセコンの受付の中身。一覧に受付がなかった行と `zero_only` は NULL。`receipt_only` は患者番号・診療科を必ず持つ。氏名カナ・生年月日は持たない |
| `related_encounter_id` | `receipt_only` の行だけ：同じ患者番号・診療科で、送信が受理にならなかった（結び付けがないか `encounter_already_linked` の）ZERO の受付がちょうど1つあれば、その受付（13.3 の最後の項） |

CHECK は列の組（受付の有無と種類、識別子の有無と種類、レセコンの中身のそろい方、印と種類、理由と種類、実行の結果と原因・件数）を縛り、NULL になれる列を NULL にした行も当てて拒まれることを試験で確かめた（`Issue432DatabaseTests`）。関門の規則（`DatabasePrivilegeRules.cs`）に2つの表の性格（finalized・retention）を足す（このPRでは関門のファイルに触れず、PMに依頼する）。

### 13.3 分け方（受付）

ZERO の側は「その日の来院の送信（どの状態でも）か受付の結び付け（どの持ち主でも）がある受付」。まだ送っていない・結び付けていない受付は、台帳にないので照合の対象にしない（受付一覧の連携の状態で見る）。レセコンの側は `ListVisitsAsync`（その日、取消を除く全受付。5節）。結び付けとレセコンの受付は、その医療機関・その日の識別子だけで突き合わせる。

| ZERO の側 | レセコンの一覧 | 種類 | 理由 |
| --- | --- | --- | --- |
| 結び付けなし（送信が受理になっていない） | — | `zero_only` | （`zero_visit_state` で不明・拒否などを示す） |
| 結び付けあり・受付は生きている | 結び付けた受付がない | `mismatch` | `receipt_visit_missing`（レセコンで取り消された・消えた。6.5 の表） |
| 結び付けあり・受付は取消 | 結び付けた受付がない | `match` | 両方で取り消してある。受付の状態が取消（`Cancelled`）と読めたときだけ取消とする。読めなかった受付は取消にせず、生きている受付として扱う（取消の側に倒すと `receipt_visit_missing` が黙って一致に変わるため。PR #482 の臨床安全の推奨3） |
| 結び付けあり・受付は取消 | 結び付けた受付がある | `mismatch` | `zero_encounter_cancelled`（取り残し。HZ-123。「レセコンで取り消した」の記録があっても、一覧にあれば食い違い） |
| 結び付けあり | 結び付けた受付がある | 中身が合えば `match`、違えば `mismatch` | `patient_number`・`department`（結び付けの値と）、`physician`・`visit_time`（持ち主 `zero` の結び付けで、ZERO が送った値と。分の単位。相手が値を返さなければ違い） |
| — | 結び付けのない受付 | `receipt_only` | 持ち主が `zero` なら `owner_split_sign` |

- 中途データの理由（13.4）は、結び付けのある受付の理由に足す。理由が1つでもあれば `mismatch`。
- 応答だけが途切れた送信（相手に受付ができたが ZERO は「不明」）は、`zero_only`（`zero_visit_state = unknown`）と `receipt_only`（`related_encounter_id` がその受付）の2行に出る。職員は `related_encounter_id` を手がかりに照会する（レセコンの受付を取り消す前に）。`encounter_already_linked` の「不明」で相手にできた受付も、同じく `related_encounter_id` で示す（取り消す相手を別の患者の受付と取り違えないため。PR #481 の臨床安全の推奨2・3）。同じ患者番号・診療科の候補が2つ以上なら決めない。

### 13.4 中途データ

結び付けのある受付で、中途データの送信があるものだけ、最大の世代 R について `FindMedicalDataAsync`（患者番号・診療日・診療科は R の行の値）を呼んで比べる。

| R の状態 | ZERO が考えるレセコンの形 |
| --- | --- |
| R の削除が `deleted` | ない |
| R の削除が送信中・不明 | 決められない |
| R の削除が `rejected`・`still_present`・`not_delivered`・`auth_failure`・`other_terminal_in_use`（削除を送ったが消えていない） | ない（ZERO は消したい）。R の状態（受理）で「ある」とは考えない |
| R が `accepted`・`accepted_with_warning`・`found`（相手の識別子あり） | R の識別子の1件がある |
| R が `rejected`・`not_delivered`・`auth_failure`・`other_terminal_in_use`・`not_found`、試行なし | ない |
| それ以外（送信中・不明・一部だけ・相違） | 決められない |

理由：あるはずの識別子が一覧にない `medical_data_missing`、ほかの識別子がある `medical_data_extra`、ないはずなのにある `medical_data_left`、削除を送ったが消えておらず一覧に残っている `medical_data_deletion_not_done`、決められない `medical_data_unsettled`。削除が済んでいない R がレセコンに残っていれば、職員が手当てをしていない（訂正前の処方が会計に残る。HZ-111）ので、「直した」の記録がなくても一致にしない（記録したものだけを食い違いにすると、手当てをしていない受付のほうが一致になり逆になる。PR #482 の臨床安全の必須1）。一覧から消えていれば（職員がレセコンで消した）理由は付けない。R に「レセコンで直した」の記録（`fixed_at_receipt`）があれば `medical_data_fixed_at_receipt` を足す（12.5 の最後の項：職員が直したと言っているだけで、一致とは数えない）。中途データの一覧が1件でも読めなければ、実行全体を `could_not_reconcile`（`medical_data_list_unavailable`）にし、行を残さない（「食い違いなし」と取り違えない。受入条件6）。

比べるのは相手の識別子があるかだけで、明細（薬・量）は比べない（部品の `ReceiptMedicalDataEntry` に明細がないため）。同じ識別子のまま ORCA の側で明細が直された場合は「一致」に出る。訂正前の明細が残っていることは、受付一覧の「送った後に記録が変わった」の印（12.3）で見る。照合の行にその印を並べるかは、画面の節で決める（PR #482 のコードの推奨1、臨床安全の推奨5）。

### 13.5 API・権限・監査

- `POST /api/billing/reconciliations`、本文 `{serviceDate}`（`YYYY-MM-DD`、2000-01-01 から明日まで。明日を受けるのは日付の境目で ZERO と相手の時計がずれる場合のため）。成功は 201 で、実行と行を返す。受付の一覧が読めなければ、実行の行（`could_not_reconcile`、原因の符号）を残して 201 で返す（照合を試みたことも記録に残す）。400：日付がない・形が違う・範囲の外（何も書かず、相手も呼ばない）。
- `GET /api/billing/reconciliations/{runId}`：実行と行。存在しない・別の医療機関・ID の形でないものは 404。
- 応答：`{runId, serviceDate, owner, outcome, unknownCause, reconciledAt, reconciledBy, counts:{match, mismatch, zeroOnly, receiptOnly}, items:[{seq, kind, encounterId, patientId, submissionId, externalVisitRef, zeroVisitState, zeroEncounterCancelled, reasons, ownerSplitSign, encounterAlreadyLinkedUnknown, receipt:{patientNumber, departmentCode, physicianCode, visitTime}|null, relatedEncounterId}]}`。行から、送信の台帳（`GET /api/encounters/{id}/billing-submissions`）・送る処方（`GET /api/encounters/{id}/medical-data-preview`）・記録（`GET /api/encounters/{id}/records`。記録を見られる職種）を開ける（REQ-504 の2）。
- 権限：どちらも `billing.operate`（来院の送信と同じ）。結果はその日の全受付の患者に結び付くので、`billing.operate.view`（医師・看護師も持つ）には広げない（PR #481 のセキュリティの推奨6。画面で医師に見せる要求が出たら見直す）。
- 監査：`billing_link.reconciled`（実行）・`billing_link.reconciliation_viewed`（開いた）。対象は `reconciliation_run`。行に出た ZERO の患者ごとに1行と、患者なしの1行（6.4 の一覧と同じ形）。レセコンの患者番号・受付の識別子は監査にもログにも出さない。

### 13.6 手順と、照合の間に台帳が動いたとき

1. 入力を確かめる → 持ち主の設定を読む → トランザクションを閉じる。
2. `ListVisitsAsync`（トランザクションの外）。読めなければ `could_not_reconcile` を書いて終える。
3. ZERO の側（台帳・結び付け・受付の取消・中途データの最大の世代）を読む（一覧の後に読む）。
4. 中途データの照会（トランザクションの外）。
5. 分けて、実行・行・監査を1つのトランザクションで書く。

一覧と台帳の読みの間（数秒）に受理された送信は、`mismatch`（`receipt_visit_missing`）に出ることがある。照合し直せば消える（照合は何も書き換えないので、繰り返してよい）。同時に2回実行しても、それぞれが別の実行の行として全部の行を持つ（ロックを取らない）。

### 13.7 残したこと

- 画面（照合の一覧、取消を促す文言、行から開く先）：画面設計担当が `billing-link-m3-ui.md` に節を足し、画面のチケットで作る。
- 自動の実行（REQ-504 の4）：BL-8（#434）。`reconciled_by` は職員を必須にしているので、背景の処理で実行するときに列の扱い（実行した主体の種類）を BL-8 で決める。→ 決めた：`initiator`（`staff`・`scheduled`）を足し、`reconciled_by` は `staff` のときだけ非NULL（`docs/specs/billing-automation.md` 10.2）。
- 過去の実行の一覧の口（日付ごと）：画面と同じチケットで足す。
- 照合の範囲の外：結び付けた受付でも、ZERO から中途データを送っていない受付は、レセコンの中途データを照会しない。レセコンで職員が手で入れた中途データや、2つ目の受付の扱いは照合に出ない（HZ-107・HZ-111 の「まだ確かめていないこと」。PR #482 の臨床安全の推奨4）。
- 中途データの照会は、受付ごとに1回ずつ順に呼び、1件でも読めなければ実行全体を `could_not_reconcile` にする。受付が多く相手が遅い医療機関での所要時間は、自動の実行（#434）で背景に回すときにまとめて考える（PR #482 のコードの推奨3）。→ 考えた：`docs/specs/billing-automation.md` 10.3（並べて呼ぶことは M4 まで作らない）。
- 画面で取消を促すのは、`receipt_only` の行の `related_encounter_id` が `zero_visit_state = unknown` か `encounterAlreadyLinkedUnknown` の受付を指すときに限る。それ以外は「関連がありそうな受付」と示すにとどめる（正しい受付を取り消さないため。PR #482 の臨床安全の推奨2。画面の節で決める）。
- レセコンの受付の取消に気づいた後、ZERO の受付の側の結び付けを外す操作は M3 では作らない（4.1）。

## 14. 会計の結果と「会計済み」（M3-13。#542 で決めた）

#542 の着手前の設計（9節の最後の申し送り「REQ-502 の3 と REQ-510 は、照合の口（BL-6）を使って作る」）。土台は ADR-0006（レセコンは請求・会計の責任システム。ZERO は計算しない）、ADR-0023（状態は持つモジュールの公開メソッドで連動させる。決定3・6）、ADR-0014（設定の既定は使わない）、ADR-0035（決定2）、visit-flow.md 5.1・6.0・6.1・10.1、この設計メモの 4.1（`visit_link`）・5節（部品の口）・6.4.3（患者の識別情報の比べ）・12.5（`seq` で順を決める）・13節（照合）。要求は REQ-510 の1〜4、REQ-502 の3、CASE-01-R12。危険事象は HZ-106（主）と、この節で足す2件（14.10）。

### 14.1 目的と利用場面

| 誰が | いつ・どんな状況で | 何をする | この設計で特に守ること |
| --- | --- | --- | --- |
| 医事職員 | レセコンの画面で会計を確定した後（会計の窓口。患者が目の前にいる） | ZERO の受付から会計の結果を照会し、伝票番号・請求額・入金額・未収を見て、受付を「会計済み」にする | 表示する伝票が、この受付・この患者のものであること（違えば出さず、「会計済み」にもできない）。照会できないときに0円と出さない |
| 医事職員 | 日の終わり | 受付一覧で「会計待ち」「診察終了」のまま残った受付がないか見る（R12） | 「会計済み」は受付の状態の軸、「会計確定済み」は会計連携の軸で、混ぜない |
| 医師 | 患者に費用を聞かれたとき | 受付の会計の結果を見る（読むだけ） | 照会した日時を一緒に出す（古い結果を今の結果と読ませない） |

M3 は模擬の相手だけで作る。ORCA では収納情報の照会（`incomeinfv2`。`docs/research/orca-weborca-api.md` の 3節 [S14]）に当たる。

### 14.2 比べた案と選んだもの

| 論点 | 採用 | 採らなかった案と理由 |
| --- | --- | --- |
| 1. 会計の結果をどう知るか | **受付ごとの照会**（職員の操作。部品に `FindSettlementsAsync` を足す） | (a) 照合（13節）の実行に収納情報を足す：照合は日ごとの全受付で、窓口で1人の会計を確かめたい場面に合わない。照合は「読むだけ・何も書き換えない」（13.1）ので、状態の遷移を載せると約束が変わる。(b) PushAPI の会計の通知（`patient_account`）：模擬の相手に常時の接続を作ることになり、取りこぼし（`pusheventgetv2` はクラウド版だけ）の扱いも要る。M4 の ORCA の部品で、照会のきっかけとして足す（14.13 の1） |
| 2. 9節の「照合の口（BL-6）を使う」の読み方 | 照合と同じ**鍵と守り**を使う：ZERO の受付とレセコンの側は `visit_link`（患者番号・診療日・診療科）だけで突き合わせる、外への呼び出しはトランザクションの外で結果を1つのトランザクションで書く（13.6）、読めなければ「読めなかった」を行として残し「なし」と取り違えない（13.4 の `could_not_reconcile`） | `ListVisitsAsync` をそのまま使う：受付の一覧は伝票・金額を返さない（5節）。ORCA の収納情報は受付ID を持たない（[S14]。伝票と受付を直接結ぶ項目がない）ので、受付の識別子では突き合わせられない |
| 3. 照会の結果を残すか | **残す**（追記だけの表。照会ごとに1行と、見つけた伝票の行）。画面は受付の最新の照会を、照会日時と一緒に出す | 残さずに毎回照会して出す：REQ-510 の1 の「照会した日時」が要らなくなる代わりに、「会計済み」にしたときにどの伝票を見て決めたかが残らない。REQ-502 の3 の「伝票番号が受付に結び付く」も満たせない |
| 4. 「会計確定済み」（REQ-502 の3）と「会計済み」（REQ-510 の4・REQ-105）の関係（`docs/requirements/workflow.md` の「状態の軸を混ぜない」の問い） | **別の軸のまま、片方を他方の前提にする**。「会計確定済み」は会計連携の軸で、最新の照会が伝票を見つけた（14.4 の `found`）こと。BillingLink が読むたびに決め、状態として持たない（ADR-0023 決定3、12.2 の2 と同じ）。「会計済み」は受付の状態（Reception）で、職員の操作（または設定した自動）で進める。進めるには「会計確定済み」が要る | 「会計確定済み」を `BillingLinkStatus` の値にして、受理・警告つき受理を上書きする：送った後に変わった印（12.3）・中途データの状態・REQ-502 の4 の絞り込みが、会計確定の後に見えなくなる。「会計済み」を BillingLink の状態にする：受付の状態は Reception が持つ（ADR-0023 決定1）。受付一覧の状態の列（REQ-105）から外れる |
| 5. 1つの受付に伝票が複数あるとき | 同じまとめ伝票番号（`Group_Invoice_Number`）で結ばれた伝票の組が**1つ**なら、その組を「この受付の伝票」とし、伝票ごとに金額を並べる（足し合わせない）。組が2つ以上なら決めない（`ambiguous`） | 合計を出す：ZERO が金額を計算することになる（REQ-510 の2、ADR-0006）。組が複数でも最新の1つを選ぶ：同じ日・同じ診療科の別の受付（6.3 の2つ目の受付。`receipt_system` では結び付けうる）の伝票を取り違える（HZ-106 の形） |
| 5の2. 同じ患者・同じ日・同じ診療科の来院が2つあるとき（片方だけ会計済みを含む） | **受付と伝票を1対1に言い切れるときだけ `found`**。収納情報は受付の識別子を持たない（[S14]）ので、伝票の組が1つでも、同じ鍵（患者番号・診療日・レセコンの診療科）の来院が2つ以上あれば決めない。数えるのは、(a) レセコンの受付の一覧（`ListVisitsAsync`。取消を除き会計済みを含む。5節）で同じ鍵の受付、(b) ZERO の側で同じ鍵の別の受付（自分の `visit_link` と、Reception の公開の口 `IEncounterDirectory.ListOfPatientsOnDateAsync` で読む取消でない受付のうち、診療科の対応表で同じレセコンの診療科になるもの）。どちらかが2以上なら `ambiguous`。加えて、伝票番号が同じ医療機関の別の受付の会計済みに既に使われていれば `found` にしない・会計済みにさせない（DB の一意の制約でも止める。14.5） | 組が1つなら `found`（9959837 の案）：片方の受付だけ会計が済むと組は1つになり、もう一方の受付の照会がその伝票を `found` と読み、会計の済んでいない受付を会計済みにする（PR #570 のコードのレビューの必須1）。受付時刻で伝票を絞る：収納情報の伝票は受付時刻を持たない（[S14]。持つのは診療日だけ）。ZERO の受付だけを数える：`zero` の医療機関で2つ目の来院をレセコンに直接登録した（visit-flow.md 6.5 の手順5）とき、ZERO の側には結び付けのない受付しかなく、数え漏れる。レセコンの一覧だけを数える：一覧の取り込みの漏れ（7.2 で確かめる ORCA の受付一覧の範囲）に1つの照らしで頼ることになる。両方を数え、どちらかで止める |
| 6. 自動の「会計済み」 | 設定（既定は使わない）。使うときは、照会が `found` になったトランザクションで同じ手順で進める。M3 の照会は職員の操作だけなので、自動でも遷移の主体は照会した職員 | 背景の処理で定期に照会して進める：照会の回数が増え、相手を止めたときの扱い（BL-8 の再送と同じ論点）が要る。M4 で PushAPI と一緒に考える（14.13 の1） |

ADR は書かない。状態を持つモジュールの公開メソッドで連動させること（ADR-0023 決定1・3・6）、計算しないこと（ADR-0006）、設定の既定（ADR-0014）、受付の状態の足し方（visit-flow.md 10.1 で予告した形）は、どれも既存の決定の当てはめで、新しい方針を足さない。

### 14.3 受付の状態「会計済み」（Reception。visit-flow.md 5.1・6.1 への足し算）

visit-flow.md 10.1 の「状態を足す」の形のとおりに足す。表の形は変えない。

| 符号 | 名前 | 順位 |
| --- | --- | --- |
| `settled` | 会計済み | 5（`awaiting_billing` の次） |

- `encounter_status_change.to_status` の CHECK に `'settled'`、`cause` の CHECK に `'settlement_confirmed'` を足す。`source_id` は `settlement_confirmed` では非NULL（14.5 の `settlement_confirmation.id`）とし、今の「`record_finalized`・`billing_submitted` は非NULL、それ以外は NULL」の CHECK に入れる。`changed_by_kind` は今の CHECK（`staff` か、`billing_submitted` だけ `system`）のまま（M3 の会計済みは自動でも照会した職員が主体。14.2 の6）。CHECK は NULL の行を当てて拒まれることを試験で確かめる（4節の冒頭の決まり）。
- 遷移の表（visit-flow.md 6.1）に足す行：

| 契機 | 呼ぶ所 | 今の状態 → 次 | 既に先にいるとき | 取消のとき |
| --- | --- | --- | --- | --- |
| 会計済みにする | BillingLink → `IEncounterProgress.SettlementConfirmedAsync`（14.6） | `examination_finished`・`awaiting_billing` → `settled` | `settled`：変えずに成功（BillingLink の二重送信の確かめで 200 か 409 にする。14.6） | 409 `encounter-cancelled` |

  - `examination_finished` からも進めるのは、`receipt_system` の医療機関で中途データを送らずにレセコンで会計した受付（会計待ちを通らない）を止めないため。`accepted`・`in_examination`（記録が確定していない）からは `EncounterTransitionNotAllowedException`（BillingLink が先に確かめて 409 `encounter-not-finished` にするので、通常は起きない）。
- 既存の遷移で、`settled` を「既に先にいる」に数える：記録の確定（`RecordFinalizedAsync`）と送信の操作（`BillingSubmittedAsync`）は、`settled` でも変えずに成功する（記録の訂正・取消、中途データの削除・送り直しは会計済みの後も止めない。会計確定の後に変わったことは 12.3 の印と 12.5 の記録で扱う）。受付の取消は、`settled` では、記録・処方の有無にかかわらず 409 `encounter-settled`（下の「会計済みの受付の取消」）。
- 会計済みの受付の取消（PR #592 のレビューの必須1で直した。当初は「`settled` では記録があるので 409 `encounter-has-records`」としていたが、記録の取消は会計済みの後も止めないので、記録をすべて取り消すと取消の口を通ってしまった）：
  - 受付の取消の口（`POST /api/encounters/{id}/cancel`。持ち主が `receipt_system`・`zero` のどちらでも）と、`zero` のレセコンの受付の取消の口（12.6。トランザクション1で、本文の患者の照らしの後、中途データ・送信中・記録の確かめより先）は、`settled` の受付を 409 `encounter-settled`（「会計済みの受付は取り消せません」）にし、何も書かず、部品を呼ばない。Reception の公開メソッド `IEncounterCancellation.CanCancelLockedAsync` も `settled` を `Settled` の理由で断る（12.6 のトランザクション2で、トランザクション1の後に会計済みになった受付を取消にしない。そのときの応答は 409 `encounter-settled`（`receiptVisitCancelled: true`）で、取消の送信の結果は捨てずに書く）。
  - 理由：書き出し・取り込み（`ReceptionPortability.Transitions`）に `settled` → `cancelled` の遷移はなく、取り消すとその医療機関の書き出しを取り込めなくなる。予約の戻し（`ReturnAppointmentOnCancelAsync`）も `settled` を戻す状態に含まない。会計済みの記録（`settlement_confirmation`）と使った伝票は残るので、受付だけが「取消」になると、日の終わりの見直し（R12）で支払いのあった来院が取消に見える。画面（`canCancelEncounter`）も会計済みを取り消せないとしている。
  - 誤って会計済みにした受付・別の患者に書いて記録を取り消した受付を取り消したいときは、M3-16 の手での戻し（14.13 の3）で `settled` から戻してから取り消す。それまでは、レセコンの側の取消・返金はレセコンで行い、ZERO の受付は「会計済み」のまま残る。
  - 模擬の相手が、会計を確定した（伝票を置いた）受付の取消を `Rejected` にすること（12.7 の「会計済みの印のある受付は `Rejected`」）は、まだ入れていない。受入テスト `Issue542ConfirmTests.AC3_when_the_receipt_visit_was_cancelled_after_the_found_inquiry_confirming_is_refused` が、レセコンで会計を確定した受付を模擬の相手で取り消す準備を使っているため（受入テストの準備を直してから入れる。PR #592 の申し送り）。ZERO の側は上の 409 で、会計済みの受付について部品の取消を呼ばない。
- 状態を `switch` で読む所（`EncounterStatusCodes`、Orders の `FinishedStatuses`、Records・処方の終点の符号の写し、Reception の書き出し・取り込み、受付一覧の並びと絞り込み）に `settled` を足す。足し漏れは 14.11 の M3B-27 で、各モジュールの「診察終了の後」の判定に会計済みの受付を当てて確かめる。
- 戻す操作（誤って会計済みにした）は、この節では作らない。M3-16（状態の手での戻し。理由つき。visit-flow.md 10.1 の `cause = 'manual'`）で `settled` → `awaiting_billing`（か `examination_finished`）を足す。M3-16 の設計に申し送る（14.13 の3）。→ #545 で、`settled` からは戻さないと決めた（14.13 の3 の注、`reception-list-remaining.md` 15.3）。上の箇条の「M3-16 の手での戻しで `settled` から戻してから取り消す」の道もない。

### 14.4 照会（BillingLink）

`POST /api/encounters/{encounterId}/settlement-inquiries`。本文 `{patientId}`。権限 `billing.operate`。

照会は読むだけの操作なので二重送信の鍵を持たない（照合の `POST /api/billing/reconciliations` と同じ。二度押しは照会の行が2つ残るだけで、害がない）。

手順：

1. 入力（ID の形、本文）を確かめる（400）。
2. トランザクションの外の読み（ロックなし。素早く断るため）：受付がない・別の医療機関なら 404。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`（拒否の記録を残す。共通の【患者の照合】）。受付が取消なら 409 `encounter-cancelled`。受付に `visit_link` がなければ 409 `receipt-visit-not-linked`（来院の送信が受理されていない・結び付けていない受付は、レセコンの伝票を受付と結ぶ鍵がない）。結び付けの来院の取消の送信が `cancelled`（12.6）なら 409 `receipt-visit-cancelled`。
3. 患者の対応の今の値（`patient_link_current`）を読み、`visit_link.external_patient_number` と違えば 409 `patient-link-changed`（結び付けの後に患者の対応を付け替えた。どちらの番号で照会しても、受付の患者のものと言い切れない。照会しない）。
4. トランザクションの外で `FindSettlementsAsync(Tenant, visit_link の患者番号, 受付の診療日)` を呼ぶ（14.7）。順5の表の 8 を通った（伝票の組が1つに絞れた）ときだけ、続けて `ListVisitsAsync(Tenant, 受付の診療日)`（5節）を呼ぶ（部品の呼び出しを増やすのは `found` になりうる照会だけにする）。
5. 部品の答えを、次の順に照らして結果を決める（照らすのは BillingLink。部品は相手の値をそのまま型に入れて返すだけ）。

| 順 | 照らすこと | 外れたときの結果 |
| --- | --- | --- |
| 1 | 部品が `Unknown`・`NotDelivered`・`AuthFailure` を返した | `unavailable`（原因の符号） |
| 2 | 部品が `PatientNotFound`（相手にその患者番号がない） | `patient_mismatch`（`patient_not_found`） |
| 3 | 応答の患者番号が、照会した患者番号と同じ | `patient_mismatch`（`patient_number_differs`） |
| 4 | 応答の患者の識別情報（氏名カナの読みの鍵・生年月日）が、ZERO の患者の今の版と合う（6.4.3 の `PatientReading.TryCreateKey` と `IPatientDirectory.GetIdentityKeyAsync`。比べ方は 6.4 と同じで、#1636 から性別も比べる） | 合わない：`patient_mismatch`（`identity_differs`）。どちらかが欠けて比べられない：`patient_mismatch`（`identity_not_comparable`） |
| 5 | 伝票のうち、診療日が受付の `service_date`・外来・診療科が `visit_link.receipt_department_code` のものを候補にする。候補をまとめ伝票番号で組に分ける（まとめ伝票番号がない伝票は1つで1組） | ― |
| 6 | 候補が0件で、相手の伝票の一覧が途切れている（`IncomeTruncated`） | `unavailable`（`income_list_truncated`。「伝票はない」と言い切れない） |
| 7 | 候補が0件 | `not_found`（会計がまだ確定していない、または伝票がない） |
| 8 | 組が2つ以上 | `ambiguous`（`multiple_invoice_groups`。組の数だけ残す） |
| 9 | レセコンの受付の一覧（`ListVisitsAsync`）が読めた（`Listed`） | `unavailable`（`visit_list_unavailable`。読めないまま「この受付の伝票」と言い切らない） |
| 10 | 一覧のうち、患者番号・診療日・診療科が照会の鍵（`visit_link` の `external_patient_number`・`service_date`・`receipt_department_code`）と同じ受付が**ちょうど1つ**（14.2 の5の2の (a)） | `ambiguous`（`receipt_visits_not_one`。数だけ残す。0 は結び付けたレセコンの受付が一覧にない（レセコンの側で取り消した、など）で、伝票がどの来院のものか言い切れない） |
| 11 | ZERO の側で、この受付のほかに同じ鍵の受付がない（14.2 の5の2の (b)）。数えるのは、同じ医療機関の `visit_link` のうち `encounter_id` がこの受付でなく、`external_patient_number`・`service_date`・`receipt_department_code` が同じ行と、`IEncounterDirectory.ListOfPatientsOnDateAsync([受付の患者], service_date)`（取消を除く）のうちこの受付でなく、ZERO の診療科を診療科の対応表（6.1 の今の値）で引くと `receipt_department_code` になる受付（対応がない診療科の受付は、言い切れないので数える）。同じ受付を二重に数えない（受付IDで重ねる） | `ambiguous`（`multiple_zero_encounters`。この受付を含めた数を残す） |
| 12 | 組の伝票番号のどれも、同じ医療機関の別の受付の会計済み（`settlement_confirmed_invoice`。14.5）に使われていない | `ambiguous`（`invoice_settled_elsewhere`。数は残さない） |
| 13 | ここまでをすべて通った | `found` |

- 4 の比べは、窓口の取り違え（HZ-001）に加えて、患者の対応の誤り（HZ-106）を照会のたびに見つけるためにある。6.4 と同じく、職員の確かめでは越えられない。
- 6〜8 は、未取得と該当なしを分ける（REQ-510 の3）。0円とは出さない。
- 9〜12 は、収納情報が受付の識別子を持たない（[S14]）ことの埋め合わせで、伝票の組が1つでも、それが**この受付の**来院のものと言い切れるときだけ `found` にする（14.2 の5の2、HZ-129）。同じ患者・同じ日・同じ診療科の2つの来院（6.3 の2つ目の受付、visit-flow.md 6.5 の手順5 の「レセコンで直接扱う」来院）では、片方だけ会計が済んでいても両方の受付の照会が `ambiguous` になり、どちらも照会からは会計済みにできない。職員はレセコンで確かめ、受付は「会計待ち」に残る（日の終わりに見つかる。R12）。この場面の会計済みの手当ては 14.13 の2（M3 では作らない）。6.3 の M4 の条件（「照会は受付時刻か受付の識別子で絞る」）を収納情報の照会で満たす手段が見つかるまで、この止め方を緩めない。
- 10 と 11 は同じ事柄を両側から数える。片側だけでは、`zero` の医療機関で2つ目の来院をレセコンに直接登録した場合（ZERO の側に結び付けがない）や、レセコンの受付一覧の範囲の漏れ（7.2）で数え漏れる。
- 12 は、ほかの受付の会計済みに使った伝票を二度使わないための照らしで、照会のときの読み（ロックなし）。同時の会計済みは 14.6 の手順5 の一意の制約で止める。
6. トランザクション：
   1. `IEncounterProgress.LockAsync`（受付の行。visit-flow.md 6.0 のロックの順）。取消なら 409 `encounter-cancelled`（照会の行は書かない）。
   2. 2・3 を読み直す（外の読みの後に結び付け・患者の対応・取消の送信が変わった場合）。変わっていれば同じ 409 で、照会の行は書かない。結果が `found` なら、順5の表の 11・12（ZERO の側の読みだけ）も読み直し、外れたらその `ambiguous` にして書く（外の読みの後に同じ鍵の受付を作った・別の受付を会計済みにした場合）。
   3. 照会の行（14.5）を書く。`found` なら伝票の行も書く。`patient_mismatch`・`ambiguous` は伝票の行を書かない（別の患者のものかもしれない金額を残さない）。
   4. `found` で、設定 `billing_link.settle_on_invoice_found`（14.8）が「使う」なら、同じトランザクションで 14.6 の手順4〜6 を行う（主体は照会した職員、`mode = 'automatic'`）。受付がまだ `accepted`・`in_examination` なら進めず、照会だけを書く（応答の `autoSettleSkipped` に理由）。既に `settled` なら何もしない。
   5. 監査 `billing_link.settlement_inquired`（受付・患者・結果の分類）。`patient_mismatch` は加えて `billing_link.settlement_patient_mismatch`（受付・患者・原因の符号。共通の【患者の照合】の「拒んだことを残す」）。レセコンの患者番号・伝票番号・金額は監査にもログにも出さない。
   6. コミット。
7. 応答（201）：14.9 の `settlement` の形（今書いた照会）。`patient_mismatch` も 201 で返し（照会したことは記録に残る）、伝票・金額を含めない。

### 14.5 データモデル（BillingLink。どれも確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

すべて `tenant_id` を持ち、ADR-0015 の行単位のセキュリティ（`FORCE`）と照会の共通フィルタの対象にする。表の性格は `DatabasePrivilegeRules` と起動時の確かめに同じPRで載せる（関門のファイルなので `gate-change-approved` が要る。PMに依頼する）。

`billing_link.settlement_inquiry`（照会。1回に1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー `(tenant_id, id)`。監査の対象のID |
| `seq` | `bigint` | `GENERATED ALWAYS AS IDENTITY`。同じ受付の照会の順（受付のロックの下で振られる。12.5 と同じ理由で時刻を順に使わない） |
| `tenant_id` | `uuid` | 非NULL |
| `encounter_id`・`patient_id` | `uuid` | 非NULL |
| `visit_link_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, visit_link_id, encounter_id, patient_id) REFERENCES billing_link.visit_link (tenant_id, id, encounter_id, patient_id)`（参照先に `UNIQUE (tenant_id, id, encounter_id, patient_id)` を足す）。照会した受付・患者が結び付けのものと DB でも一致する |
| `external_patient_number` | `text` | 非NULL。照会した患者番号（結び付けの値の写し） |
| `service_date` | `date` | 非NULL |
| `receipt_department_code` | `text` | 非NULL |
| `outcome` | `text` | 非NULL、`CHECK (outcome IN ('found','not_found','ambiguous','patient_mismatch','unavailable'))` |
| `cause` | `text` | `patient_mismatch`・`unavailable`・`ambiguous` のときだけ非NULL。値は結果ごとに決まった一覧だけ（下の CHECK） |
| `candidate_count` | `integer` | 原因が数を残すもののときだけ非NULL（下の CHECK） |
| `inquired_at` | `timestamptz` | 非NULL、DB の `now()` |
| `inquired_by` | `uuid` | 非NULL（`StaffId`） |

- `cause` と `candidate_count` の CHECK（どの列も NULL で素通りしない形にする。4節の冒頭の決まり）：

```sql
CHECK (
  (outcome IN ('found','not_found') AND cause IS NULL AND candidate_count IS NULL)
  OR (outcome = 'patient_mismatch' AND candidate_count IS NULL AND cause IS NOT NULL
      AND cause IN ('patient_not_found','patient_number_differs','identity_differs','identity_not_comparable'))
  OR (outcome = 'unavailable' AND candidate_count IS NULL AND cause IS NOT NULL
      AND cause IN ('timeout','transport','adapter_fault','malformed_response','not_delivered','auth_failure',
                    'income_list_truncated','visit_list_unavailable'))
  OR (outcome = 'ambiguous' AND cause IS NOT NULL AND (
         (cause IN ('multiple_invoice_groups','multiple_zero_encounters') AND candidate_count IS NOT NULL AND candidate_count >= 2)
      OR (cause = 'receipt_visits_not_one' AND candidate_count IS NOT NULL AND candidate_count >= 0 AND candidate_count <> 1)
      OR (cause = 'invoice_settled_elsewhere' AND candidate_count IS NULL)))
)
```

  `unavailable` の原因は、部品の不明の原因（`UnknownCause` の `Timeout`・`Transport`・`AdapterFault`・`MalformedResponse`。照会の口は二重登録の疑い・警告を返さない）と、`NotDelivered`・`AuthFailure` と、BillingLink が付ける2つ（14.4 の表の6・9）。符号を足すときはこの CHECK も変える（移行ファイル）。
- `UNIQUE (tenant_id, id, encounter_id, patient_id)`（下の表の外部キーの先）。
- 受付の最新の照会は `seq` が最大の行。

`billing_link.settlement_invoice`（`found` の照会で見つけた伝票。照会ごとに `seq` が1から）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`inquiry_id`・`seq` | | 主キー `(tenant_id, inquiry_id, seq)`。`inquiry_id` は `settlement_inquiry` への外部キー |
| `invoice_number` | `text` | 非NULL、`^[0-9A-Za-z_-]{1,20}$`（`ReceiptInvoiceNumber`。`ToString()` は値を伏せる）。`UNIQUE (tenant_id, inquiry_id, invoice_number)` |
| `group_invoice_number` | `text` | NULL 可。同じ照会の伝票の行は、すべて同じ値か、1行だけで NULL（アプリで守る。組は1つ） |
| `billed_amount` | `bigint` | NULL 可（相手が返さなかった）。`CHECK (billed_amount IS NULL OR billed_amount >= 0)` |
| `paid_amount` | `bigint` | NULL 可。`CHECK (paid_amount IS NULL OR paid_amount >= 0)` |
| `unpaid_amount` | `bigint` | NULL 可（決められなかった。14.7）。負は過払い（ORCA の未収金は過入金を負で返す） |

- 金額の型は `YenAmount`（円の整数。`long`。四則演算を持たない値の型。表示のためだけで、足し合わせる口を作らない）。NULL は「取得できなかった」で、0 とは別。素の `decimal`・`long` で受け渡さない。
- `found` の照会に伝票の行が1行以上あることは、照会の行と伝票の行を同じトランザクションで書くことで守る（DB の CHECK では表をまたげない）。試験で確かめる。

`billing_link.settlement_confirmation`（会計済みにした記録。受付ごとに1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー `(tenant_id, id)`。受付の遷移の `source_id` |
| `tenant_id`・`encounter_id`・`patient_id` | `uuid` | 非NULL。`UNIQUE (tenant_id, encounter_id)`（会計済みは1回。戻す操作は M3-16 で Reception の側に足すので、この表の行は残る） |
| `inquiry_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, inquiry_id, encounter_id, patient_id) REFERENCES billing_link.settlement_inquiry (tenant_id, id, encounter_id, patient_id)`（別の受付・別の患者の照会を指せない） |
| `mode` | `text` | 非NULL、`CHECK (mode IN ('manual','automatic'))` |
| `idempotency_key` | `uuid` | `manual` では非NULL、`automatic` では NULL（`CHECK ((mode = 'manual') = (idempotency_key IS NOT NULL))`） |
| `confirmed_at` | `timestamptz` | 非NULL、DB の `now()` |
| `confirmed_by` | `uuid` | 非NULL（`StaffId`。`automatic` では照会した職員） |

- `CREATE UNIQUE INDEX … ON billing_link.settlement_confirmation (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL`。14.6 の3 の「別の受付の記録にある同じ鍵」の判定は受付ごとのロックの下なので、2つの受付に同時に同じ鍵が届くと両方が判定を通る。後の方をこの索引で止め、違反は 409 `idempotency-key-reused` に読み替える（索引の名前で見分け、誤りのログに出さない。visit-flow.md 6.0 の一意の索引の例外と同じ扱い）。
- 照会が `found` であることは、14.6 の手順で受付のロックの下に確かめる（参照先の行の値を見る CHECK は DB では書けない）。

`billing_link.settlement_confirmed_invoice`（会計済みに使った伝票。会計済みの行ごとに、その照会の伝票の行を写す）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`confirmation_id` | `uuid` | 非NULL。`confirmation_id` は `settlement_confirmation (tenant_id, id)` への外部キー |
| `invoice_number` | `text` | 非NULL、`ReceiptInvoiceNumber` の形。主キー `(tenant_id, confirmation_id, invoice_number)`。**`UNIQUE (tenant_id, invoice_number)`**（1つの伝票を2つの受付の会計済みに使わない） |

- 14.6 の手順5 で、確認の行と同じトランザクションで、照会の伝票の行（`settlement_invoice`）の伝票番号をすべて写す。一意の制約の違反は、別の受付が同じ伝票で先に会計済みになった（14.4 の表の12 の読みの後に同時に進んだ）ことで、トランザクションを捨てて 409 `invoice-settled-elsewhere`（何も残さない。拒否の記録を残す）にする（索引の名前で見分ける）。
- 14.4 の表の12 は、この表を伝票番号で引く（一意の制約の索引を使う）。
- M3-16 で会計済みを戻すときは、この表の行の扱い（戻した会計済みの伝票を数えないか）も一緒に決める（14.13 の3）。

### 14.6 「会計済み」にする（BillingLink → Reception）

`POST /api/encounters/{encounterId}/settlement-confirmations`。本文 `{patientId, inquiryId, idempotencyKey}`。権限 `billing.operate`。

判定の順は `patient-background.md` 6節（#89）と同じ並びにする：認証（401）→ 操作の権限（403）→ ID の形（400）→ 受付（404）→ 照会（404：ない・別の医療機関・別の受付の照会）→ 入力（400）→ `record-context-mismatch`（409）→ 二重送信の判定（200 か 409）→ 状態による可否（409）→ 書き込み。

1. トランザクションの外の読み：受付・照会が見えなければ 404。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`（拒否の記録を残す）。
2. トランザクション：`IEncounterProgress.LockAsync`。
3. 二重送信の判定（visit-flow.md 6.0 のとおりロックの後）：この受付に `settlement_confirmation` があれば、
   - 同じ `idempotencyKey`・同じ職員・同じ照会：200 と今の状態（足さない。監査も足さない。#87・#89 の「同じ職員・同じ患者・同じ中身なら 200」と同じ）。
   - 同じ `idempotencyKey` で中身が違う：409 `idempotency-key-reused`。
   - 違う鍵（別の職員か別の画面が先に済ませた・自動で済んだ）：409 `encounter-already-settled`（本文に済ませた職員・日時・`mode`。画面は「既に会計済みです」と出し、読み直す）。
   - この受付になく、同じ `idempotencyKey` が同じ医療機関の別の受付の記録にある：409 `idempotency-key-reused`（同時に届いたときは 14.5 の部分一意索引が後の方を止め、同じ 409 にする）。
4. 状態による可否（どれも何も書かない）：
   - 受付が取消：409 `encounter-cancelled`。`accepted`・`in_examination`：409 `encounter-not-finished`。
   - `inquiryId` が受付の**最新の**照会（`seq` が最大）でない：409 `settlement-inquiry-stale`（画面が開いた後に別の照会が入った。最新の照会が `patient_mismatch` に変わっていても、古い `found` で会計済みにさせない）。
   - 最新の照会が `found` でない：409 `settlement-not-found`（`not_found`・`ambiguous`・`unavailable`）か 409 `settlement-patient-mismatch`（`patient_mismatch`。拒否の記録を残す）。
   - 患者の対応の今の値が照会の `external_patient_number` と違う：409 `patient-link-changed`（照会し直す）。
   - 照会の後に、結び付けの来院の取消の送信が `cancelled`（12.6）になった：409 `receipt-visit-cancelled`。照会の `visit_link_id` の結び付けがもうない（6.4 の外し）：409 `receipt-visit-not-linked`。どちらも照会の手順2 と同じ確かめを、受付のロックの下で行い直す（古い `found` の後にレセコンの受付を取り消した場合に、会計済みにしない）。
   - 照会の後に、同じ鍵の別の受付ができた（14.4 の表の11 を今の値で読み直して外れる）：409 `settlement-inquiry-stale`（照会し直すと `ambiguous` になる）。
   - 時間の上限は設けない（照会した日時は画面に出る。伝票は会計の後に消えないので、古い `found` でも受付と伝票の対応は変わらない。入金額・未収は変わりうるが、会計済みの判断には使わない）。
5. `settlement_confirmation` を書き、照会の伝票番号を `settlement_confirmed_invoice` に写す（14.5。一意の制約の違反は 409 `invoice-settled-elsewhere`）。
6. `IEncounterProgress.SettlementConfirmedAsync(locked, confirmationId, EncounterTransitionActor.Staff(職員), ct)` を呼ぶ（Reception が遷移の規則を確かめ、自分の表にだけ書く。ADR-0023 決定3・6、visit-flow.md 6.0）。`Cancelled` が返ったら（手順4の後には起きない）トランザクションを捨てて 409。
7. 監査 `billing_link.settlement_confirmed`（受付・患者・`mode`）。Reception の遷移の記録は今の遷移と同じく受付の状態の表に残る。コミット。
8. 応答（200）：受付の状態と `confirmation`（`confirmedAt`・`confirmedBy`・`mode`）だけ。伝票・金額は返さない（画面は 14.9 の読みの口で読み直す。金額を出す読みは閲覧の記録の残る読みの口だけにする）。

この口の応答のうち、患者情報・金額に触れるものは次のとおり（`patient-background.md` 6節の形。「ついでに今の状態を返す応答」も数える）：

| 応答 | 返すもの | 金額・伝票番号 | 監査 |
| --- | --- | --- | --- |
| 200（会計済みにした） | 受付の状態、`confirmation` | 返さない | `billing_link.settlement_confirmed` |
| 200（同じ鍵の送り直し） | 受付の今の状態、`confirmation` | 返さない | 足さない（読み直しで中身が増えないので閲覧の記録は要らない） |
| 409 `encounter-already-settled` | 済ませた職員・日時・`mode` | 返さない | 拒否の記録 |
| 409 `idempotency-key-reused`・`invoice-settled-elsewhere`・`settlement-*`・`receipt-visit-*`・`patient-link-changed`・`encounter-*` | 符号だけ（`invoice-settled-elsewhere` も別の受付のIDを返さない） | 返さない | 拒否の記録 |
| 照会の 201（14.4 の7） | `settlement`（今書いた照会） | `found` のときだけ返す | `billing_link.settlement_inquired`（照会そのものが金額を出す読みで、この監査が閲覧の記録を兼ねる） |
| 読みの口（14.9） | `settlement` | `found` のときだけ返す | `billing_link.settlement_viewed` |

- ロックの順：受付の行 → BillingLink の行（確認の INSERT）→ 受付の状態の行の書き込み（手順2でロック済み）→ 監査。12.6 の表の「削除・送り直し・照会」と同じで、ほかの手順と逆にならない。
- `IEncounterProgress` に足す `SettlementConfirmedAsync` は、`BillingSubmittedAsync` と同じく `LockedEncounter` を受け取り、呼ぶ側が同じトランザクションで受付の行をロックしていることを前提にする。`confirmationId` は素の `Guid`（Reception は BillingLink の型を参照できない。visit-flow.md 4.2 の例外と同じ）。

### 14.7 部品の口と模擬の相手に足すもの

```csharp
Task<ReceiptSettlementOutcome> FindSettlementsAsync(ReceiptSettlementQuery query, CancellationToken ct);
public sealed record ReceiptSettlementQuery(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate);
// 結果：Listed(ReceiptSettlementList)、PatientNotFound、AuthFailure、NotDelivered、Unknown(Cause, Code?)
public sealed record ReceiptSettlementList(
    ExternalPatientNumber Patient,                 // 相手が返した患者番号（照会の値を写さない）
    ReceiptPatientIdentity? PatientIdentity,       // 5節の型。境目の検証は 6.4.3 のとおり BillingLink の AdapterInvoker
    IReadOnlyList<ReceiptInvoice> Invoices,
    bool IncomeTruncated);                         // 相手の伝票の一覧が途切れている（ORCA の Income_Information_Overflow）
public sealed record ReceiptInvoice(
    ReceiptInvoiceNumber Number, ReceiptInvoiceNumber? Group, DateOnly PerformDate, bool Outpatient,
    ReceiptDepartmentCode Department,
    YenAmount? Billed, YenAmount? Paid, YenAmount? Unpaid);   // null は「取得できなかった」。0 で埋めない
```

- 部品の約束：相手の応答にない金額は `null` で返し、0 で埋めない。未収は、相手が「未収のない伝票を一覧に出さない」形（ORCA の `Unpaid_Money_Information`）なら、一覧が途切れていない（`Unpaid_Money_Information_Overflow` が立っていない）ときだけ 0 と読み、途切れていれば `null` にする（ORCA の部品の受入条件。M4）。患者番号は相手の応答の値を入れ、照会の値を写さない（14.4 の3 の照らしを意味のあるものにする）。伝票番号・まとめ伝票番号・診療科の形が外れた伝票が1つでもあれば `Unknown(MalformedResponse)`（その伝票を落とすと、0件を「伝票なし」と読みうる。5節の `ListVisitsAsync` と同じ考え）。
- 模擬の相手：医療機関ごとに伝票を持つ。来院の受付（模擬の受付）を会計済みにする試験用の手段 `MockReceiptSystemControl.SettleVisit`（伝票番号・まとめ伝票番号・金額を指定。製品の HTTP の口にしない。9節の BL-2 と同じ）と、入金を記録する `RecordPayment`。12.7 の「会計済みの印」は、この手段で付けた伝票のある受付・中途データに付く（12.7 の `Rejected` の振る舞いと同じ印を使う）。受付の取消で伝票を置いた受付を `Rejected` にすることは、受入テストの準備を直すまで入れていない（14.3）。
- 故障の値：照会が届かない・不明、患者番号の違う応答、患者の識別情報の違う・欠けた応答、まとめ伝票番号の違う2組の伝票、伝票の一覧の途切れ、未収の一覧の途切れ、金額の項目の欠け、形の外れた伝票番号。
- 模擬の相手の患者の台帳（#542 の実装で決めた）：ZERO の来院の送信は患者の識別情報を送らないので、模擬の相手は患者番号ごとの識別情報（レセコンの患者登録に当たる）を台帳に持ち、照会はその値を返す。台帳には、レセコンの側で作った・置いた受付の識別情報が最初の値で入り、ZERO が持ち主の医療機関の患者は試験用の手段 `MockReceiptSystemControl.RegisterPatient`（医療機関・患者番号・識別情報）で置く。台帳にない患者番号の照会は `PatientNotFound`。
- 開発の環境・通し試験での動かし方（#570 のセキュリティの申し送り1）：試験用の手段の HTTP の口は作らない（認証のない口も、認証済みの口も）。開発の環境（`Development`）では、既存の故障の値・知る符号と同じく起動の組み立て（`ReceiptSystemAdapterRegistration`）で模擬の相手の設定 `SettleOnInquiryForEveryTenant` を入れ、照会のときに、その患者・その日の会計の済んでいない受付がちょうど1つなら、その受付の会計を確定した伝票（架空の値。請求額と入金額が同じ）を置いてから答える。患者の識別情報は台帳の値で、開発の環境では、置いた受付の患者（6.6 の RS0001・RS0002）と、起動の組み立てで台帳に置く架空の患者（`MockReceiptSystemControl.RegisterPatientsForEveryTenant`。通し試験 CASE-01 の P1 のレセコンの患者番号 `ZQC01P1`。#542 の画面の PR で足した）だけが台帳に載る。開発の環境で found を見るときは、持ち主を `receipt_system` にして、開発の手引きの患者（RS0001 に対応づけた患者）の受付を RS0001 の受付に結び付ける（`zero` の持ち主で RS0001 へ送ると、置いた受付と合わせて同じ鍵の受付が2つになり `ambiguous`。ほかの患者番号の照会は識別情報を比べられず `patient_mismatch`）。`zero` の持ち主の found の流れは、試験で `RegisterPatient` を使って確かめ、通し試験では CASE-01 の P1（台帳に置いた `ZQC01P1`）で照会・会計済みまで通す。製品の構成（模擬の相手を使わない）には入らない。
- 部品が返した値の境目の検証（#570 のセキュリティの申し送り2）：`AdapterInvoker` は、伝票番号・まとめ伝票番号・診療科の形の外れに加えて、請求額・入金額が負の伝票が1つでもあれば `Unknown(MalformedResponse)` として扱い、照会は `unavailable`（`malformed_response`）の行になる（DB の CHECK の違反の 500 にしない）。未収は負を許す（過入金）。
- 外部キー（#570 のセキュリティの申し送り3）：14.5 の4つの表の外部キーは、どれも `ON DELETE RESTRICT`（親の行は追記だけで消えないが、消す経路を作らない）。
- 組C（契約の試験）に C18「伝票は患者番号・診療日で引け、受付の識別子を持たない。金額の欠けは `null`、未収の一覧の途切れは未収を `null` にする。別の医療機関の伝票を返さない」を足す。M4 の ORCA の部品の受入条件に含める。

### 14.8 設定（ADR-0014）

| キー | 型 | 既定 | 読めないときの値 | 区分 |
| --- | --- | --- | --- | --- |
| `billing_link.settle_on_invoice_found` | 真偽 | 使わない（false） | 使わない | 安全設定（変更の記録・差の一覧） |

- 定義は BillingLink の中（`internal`）。変えられるのは `settings.update` を持つ職員（4.3 と同じ）。読めないときに「使わない」に倒すのは、自動で進めない側が安全側だから（手で会計済みにできる）。

### 14.9 読みの口と画面への値

- 受付ごとの会計の結果：`GET /api/encounters/{encounterId}/settlement`。権限 `billing.operate.view`（医師・看護師も持つ。REQ-510 の「医師が患者に費用を聞かれたとき」）。監査 `billing_link.settlement_viewed`（受付・患者。金額を出す読みなので、記録の閲覧と同じく残す）。患者ごとに読み出す画面は、開いている患者の切り替えの共通の仕組みを通す（#224、HZ-007）。
- 応答の `settlement`：

```json
{
  "state": "none | found | not_found | ambiguous | patient_mismatch | unavailable",
  "inquiryId": "…", "inquiredAt": "…", "inquiredBy": {"staffId": "…", "displayName": "…"},
  "cause": "…",
  "invoices": [
    {"invoiceNumber": "…", "groupInvoiceNumber": "… | null",
     "billed": {"obtained": true, "yen": 3210}, "paid": {"obtained": true, "yen": 3210}, "unpaid": {"obtained": false, "yen": null}}
  ],
  "candidateCount": 2,
  "confirmation": {"confirmedAt": "…", "confirmedBy": {…}, "mode": "manual | automatic"} ,
  "allowedActions": ["inquire", "confirm"]
}
```

  - `none` は照会がまだない。`invoices` は `found` のときだけ値を持ち、ほかは空。`patient_mismatch` では伝票・金額・相手の患者の情報を返さない（原因の符号だけ）。金額は「取得できた・できなかった」を値と別の項目で返し、画面が `null` を0円と読む余地を作らない。合計の項目は作らない。
  - `allowedActions`：`inquire` は `billing.operate` を持ち、受付が取消でなく結び付けがあるとき。`confirm` は加えて最新の照会が `found` で、受付が `examination_finished`・`awaiting_billing` のとき。
- 受付一覧と画面B の会計連携の状態（`BillingLinkStatusView`。Reception が定め BillingLink が答える）に `settlement`（`state`・`inquiredAt` だけ。金額は出さない。一覧は全患者の行を出すので、金額は受付を開いたときだけにする）を足す。REQ-502 の3 の「会計確定済み」は、この `state = found` を画面が会計連携の列に出す（受理・警告つき受理・送った後に変わった印の表示は消さない。14.2 の4）。
- 画面（照会のボタン、結果の出し方、「取得できなかった」「伝票はまだありません」「伝票が複数あり決められません」「患者が一致しないため表示しません」の文言、会計済みの確かめ）は画面設計担当が `billing-link-m3-ui.md` に節を足す。この節の API と値の形に合わせる（文言は画面の節で決めてよいが、0円と出さない・合計を出さない・`patient_mismatch` で何も出さないは変えない）。

### 14.10 失敗したとき・誤って使われたとき

| 場面 | 扱い |
| --- | --- |
| 権限がない（医師・看護師が照会・会計済み） | 403（拒否の記録）。読みの口は `billing.operate.view` で読める |
| 別の医療機関の受付・照会 | 404（存在を明かさない） |
| 画面が別の患者のまま（本文の患者と受付の患者が違う） | 409 `record-context-mismatch`。部品を呼ばない・何も書かない・拒否の記録を残す |
| 照会が別の患者の伝票を返した（患者番号・識別情報の違い） | `patient_mismatch` で、金額を出さず、残さず、会計済みにできない（14.4・14.6）。監査に残す |
| レセコンが止まっている・応答が途切れた | `unavailable`。「取得できなかった」と出し、0円・「伝票なし」と出さない。照会し直せる |
| 同じ患者・同じ日・同じ診療科の来院が2つ（片方だけ会計済みを含む。`receipt_system` の2つ目の受付の結び付け、`zero` の2つ目の来院のレセコンへの直接の登録） | 伝票の組が1つでも、レセコンの側か ZERO の側で同じ鍵の来院が2つ以上なら `ambiguous`（14.4 の表の10・11）。伝票・金額を出さず、どちらの受付も照会からは会計済みにできない。受付は「会計待ち」に残る（R12 で見つかる） |
| 伝票が既に別の受付の会計済みに使われている | `ambiguous`（`invoice_settled_elsewhere`）。同時に会計済みにしたときは一意の制約で後の方を 409 `invoice-settled-elsewhere`（14.5） |
| 照会で `found` になった後に、レセコンの受付を取り消した・結び付けを外した | 会計済みは 409 `receipt-visit-cancelled`・`receipt-visit-not-linked`（14.6 の4） |
| 2つの受付に同時に同じ二重送信の鍵 | 部分一意索引で後の方を 409 `idempotency-key-reused`（14.5） |
| 同じ受付に伝票の組が複数 | `ambiguous`。金額を出さず、会計済みにできない。職員はレセコンで確かめる。受付が「会計待ち」に残るので、日の終わりに見つかる（R12 の見落としにはならない）。戻し・進めの手当ては M3-16（14.13 の3） |
| 結び付けの後に患者の対応を付け替えた | 409 `patient-link-changed`。照会しない・会計済みにしない |
| 二度押し・応答が届かず押し直し | 照会は行が2つ残るだけ。会計済みは同じ鍵なら 200（14.6 の3） |
| 2人が同時に会計済みにする | 受付の行のロックで1件ずつ。後の方は 409 `encounter-already-settled` |
| 照会と会計済みが同時 | 受付の行のロックで1件ずつ。会計済みが後なら、`inquiryId` が最新でなく 409 `settlement-inquiry-stale`（画面が読み直す） |
| 自動の設定で、照会のときに受付がまだ診察中 | 照会だけ書き、進めない（応答に `autoSettleSkipped`） |
| 会計済みにした後に記録をすべて取り消し、受付の取消・レセコンの受付の取消をする | どちらの口も 409 `encounter-settled`。何も書かず部品を呼ばない。戻すのは M3-16 の手での戻し（14.3） |

危険事象（`hazards.md`。実装の PR で analyst に頼む。番号は取り込みの順で振り直してよい）：

- HZ-106 に足す：会計の結果の照会で、相手が返す伝票の患者（患者番号・氏名カナの読み・生年月日）を受付の患者と照らし、違えば出さず・残さず・会計済みにさせない（14.4）。試験は M3B-28・M3B-29。
- 新しく HZ-129「別の受付・別の患者の会計の結果を見せる、または誤って会計済みにする」：同じ日・同じ診療科の別の受付の伝票を取り違える、古い照会で会計済みにする。同じ日・同じ診療科の2つの来院で、片方だけ会計が済んだときに、もう一方の受付の照会がその伝票を読む場面を含む（PR #570 のコードのレビューの必須1）。対策は組が1つで、かつ同じ鍵の来院がレセコンの側にも ZERO の側にも1つだけのときだけ `found`（14.2 の5・5の2、14.4 の表の8〜11）、別の受付の会計済みに使った伝票を使わない（14.4 の表の12、14.5 の `settlement_confirmed_invoice` の一意の制約）、最新の照会だけを使う（14.6 の4）、外部キー（14.5）。試験は M3B-29・M3B-31・M3B-36。
- 新しく HZ-130「会計の結果が取得できないのに0円・未収なしと見せる」：未収の見落とし。対策は `null` と0を分ける型と応答（14.5・14.9）、一覧の途切れを `unavailable` にする（14.4 の6）。試験は M3B-30。

### 14.11 どう確かめるか

自動の試験（実DB。`tests/Zero.Api.Tests/BillingLink/` と Reception の試験。名前は要求とこの節の番号が分かるように）

| ID | 確かめること | 受入条件 |
| --- | --- | --- |
| M3B-26 | 模擬の相手で会計を確定させてから照会すると、伝票番号・請求額・入金額・未収と照会日時が返り、照会の行・伝票の行が残る。受け取った値と表示の値が同じで、ZERO の側で足し合わせ・変更をしない（まとめ伝票の2伝票は2行のまま、合計の項目がない） | REQ-510 の1・2 |
| M3B-27 | 会計済みにすると受付が `settled` になり、遷移の行（`cause = settlement_confirmed`、`source_id` が確認の行）が残る。`examination_finished` からも進む。`accepted`・`in_examination`・取消からは 409 で何も書かない。会計済みの受付に、記録の確定・中途データの送信・送り直し・記録の訂正をしても受付の状態は変わらず成功し、Orders・Records・書き出しの「診察終了の後」の判定が会計済みの受付でも同じ答えになる | REQ-510 の4、REQ-105 |
| M3B-28 | 共通の【患者の照合】：別の患者を本文に入れた照会・会計済みは 409 `record-context-mismatch` で、部品を呼ばず何も書かず拒否の記録が残る | HZ-106、[S-154] |
| M3B-29 | 模擬の故障で、患者番号の違う応答・識別情報の違う／欠けた応答・伝票の組が2つの応答では、照会は `patient_mismatch`／`ambiguous` になり、伝票の行がなく、応答に金額がなく、会計済みが 409 になる。同じ日・別の診療科の伝票は候補にならない（同じ日・同じ診療科の2つの来院は M3B-36） | HZ-106、HZ-129 |
| M3B-30 | 照会が届かない・不明・伝票の一覧の途切れでは `unavailable` で、応答に 0 がない。金額の欠けは `obtained: false`、未収の一覧の途切れは未収だけ `obtained: false`。候補0件（途切れなし）は `not_found` | REQ-510 の3、HZ-130 |
| M3B-31 | 古い照会の ID で会計済みにすると 409 `settlement-inquiry-stale`。最新が `patient_mismatch` なら古い `found` でも会計済みにできない。結び付けの後に患者の対応を付け替えると照会・会計済みとも 409 `patient-link-changed` | HZ-129、HZ-106 |
| M3B-32 | 二重送信：同じ鍵・同じ職員・同じ照会は 200 で行も監査も増えず、応答に伝票・金額がない。同じ鍵で別の照会は 409 `idempotency-key-reused`。違う鍵は 409 `encounter-already-settled`（金額がない）。同じ受付への同時の2件は1件だけが通る。2つの受付に同時に同じ鍵を送ると、1件だけが通り、もう一方は 409 `idempotency-key-reused`（部分一意索引）。照会で `found` の後にレセコンの受付を取り消す（取消の送信が `cancelled`）と、会計済みは 409 `receipt-visit-cancelled` | 14.6 の3・4・8 |
| M3B-37 | 会計済みにした後に記録をすべて取り消しても、受付の取消の口（`zero`・`receipt_system` の両方）とレセコンの受付の取消の口は 409 `encounter-settled` で、受付の状態・遷移の行・送信の行・予約の状態が変わらず、部品を呼ばない。（PR #592 のレビューの必須1） | 14.3 |
| M3B-33 | 設定：既定では照会しても会計済みにならない。「使う」にすると `found` の照会で会計済みになり（`mode = automatic`、主体は照会した職員）、`not_found`・`ambiguous`・`patient_mismatch`・`unavailable` では進まない。診察中なら照会だけ書く。設定が読めないときは使わない | REQ-510 の4、ADR-0014 |
| M3B-34 | 権限と分離：医師・看護師は照会・会計済みが 403（拒否の記録）、読みの口は読める（閲覧の記録が残る）。別の医療機関の受付・照会は 404。4つの表に別の医療機関の利用者から読み書きとも届かない | REQ-701、REQ-703 |
| M3B-35 | DB の制約：`settlement_inquiry` の `cause`・`candidate_count` の CHECK（14.5 の式。結果と原因の組み合わせの外れ、一覧にない原因、`receipt_visits_not_one` の 1、`multiple_*` の 1 以下、`invoice_settled_elsewhere` の数）、`settlement_confirmed_invoice` の `UNIQUE (tenant_id, invoice_number)`、`settlement_confirmation` の `idempotency_key` の部分一意索引、`settlement_confirmation` の `idempotency_key` の CHECK、金額の負の拒否（未収は負を受ける）を、NULL の列を NULL にした行も当てて確かめる。別の受付・別の患者の照会を指す確認の行、別の患者の結び付けを指す照会の行を外部キーが拒む。`to_status = 'settled'` で `source_id` が NULL の遷移を拒む | 4節の冒頭の決まり |
| M3B-36 | 同じ患者・同じ日・同じ診療科の2つの受付 E1・E2 で、片方だけ伝票がある：(1) `receipt_system` で E1・E2 をレセコンの2つの受付に結び付け、E1 の来院だけを会計確定し、E2 で照会すると `ambiguous`（`receipt_visits_not_one`）で伝票・金額が出ず、E2 を会計済みにできない（E1 の照会も同じく `ambiguous`）。(2) `zero` で E1 を送り、2つ目の来院を模擬の相手に直接登録して会計確定し、E1 で照会すると `ambiguous`。(3) レセコンの一覧が読めないときは `unavailable`（`visit_list_unavailable`）。(4) ZERO の側だけに同じ鍵の別の受付がある（レセコンの一覧は1件）と `ambiguous`（`multiple_zero_encounters`）。(5) 伝票が別の受付の会計済みに使われていると `ambiguous`（`invoice_settled_elsewhere`）、同時に2つの受付で同じ伝票を会計済みにすると1件だけ通る | HZ-129、14.2 の5の2 |
| C18 | 組C の契約の試験（14.7） | ― |

- 書き出し・取り込み（`tenant-export.md`）：4つの表を範囲に足す（照会と伝票・会計済みに使った伝票は「会計済み」の根拠で、受付の遷移の `source_id` が指す。取り込み先で会計済みの受付の根拠が消えないようにする）。Reception の書き出しは `settled` と `settlement_confirmed` を受ける。取り込み先で同じ受付を二重に会計済みにしない（`UNIQUE (tenant_id, encounter_id)`）ことを試験で確かめる。書き出しの形の版を上げる。
- 通し試験（`web/e2e/case01.e2e.ts`）：場面9の後に、模擬の相手で P1 の受付を会計済みにし（試験用の手段）、医事職員Aが照会して金額と照会日時を見て、会計済みにする。症例の終わりに、その日の受付がすべて「会計済み」か「取消」で、途中の状態の受付がない（CASE-01-R12）。P1' の会計の結果が P1 の画面に出ない（CASE-01-S1）。

実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動し、`dev-clerk` で受付 → 送信 → 模擬の相手で会計確定（開発の初期データの手段）→ 照会 → 会計済み、を通し、受付一覧の状態が「会計済み」、会計連携の列が「会計確定済み」になること。
- 模擬の相手を止めた状態で照会し、画面に「取得できなかった」が出て「0円」が出ないこと（画面の写し）。
- 別の患者の受付を開いたまま患者を切り替え、前の患者の会計の結果が出ないこと。
- `dev-doctor` で会計の結果を読めて、照会・会計済みのボタンがないこと。

### 14.12 チケットの切り方

#542 の1件で作る（リスクA。BillingLink・Reception・模擬の相手・画面）。分けるなら、(1) 状態 `settled` と照会・会計済みの API・模擬の相手・試験、(2) 画面、の2つ（同じモジュールを触るので、順に進める）。受入テストを先に置く（区分Aの形）。

### 14.13 未決事項

1. PushAPI の会計の通知（`patient_account`）を照会のきっかけにすること、背景の処理で定期に照会すること：M4 の ORCA の部品のときに、BL-8 の背景の処理（ADR-0038）に載せるかと一緒に決める。そのときは遷移の主体 `system` を Reception の CHECK に足す。
2. 伝票の組が複数のとき（労災と健保を同じ日に受けた、など）と、同じ患者・同じ日・同じ診療科の来院が2つのとき（14.4 の表の10・11）に、職員が伝票を選んで会計済みにする操作：M3 では作らない（どちらの受付も照会からは会計済みにならず、「会計待ち」に残る）。架空の流れで繰り返し要るとなったら、組を選ぶ口と、選んだ組を受付に結ぶ根拠（何で照らすか）を足す。
3. 誤って会計済みにしたときの戻し：M3-16（状態の手での戻し）の設計で、`settled` から戻す行を足す。戻しても `settlement_confirmation` の行は残し、再び会計済みにする形（行を足すか、`settlement_confirmation_current` を足すか）は M3-16 で決める（今の `UNIQUE (tenant_id, encounter_id)` を変えることになる）。
   - **#545（M3-16）で決めた：`settled`・`awaiting_billing` からは戻さない**（`reception-list-remaining.md` 4.2・15.3、ADR-0055 の決定1。会計待ち・会計済みは台帳の事実と一致させる）。`settlement_confirmation` の一意制約は変えない。誤って会計済みにした受付・会計済みの後に記録をすべて取消した受付は「会計済み」のまま残り、レセコンの側の取消・返金はレセコンで行う（14.3 の「M3-16 の手での戻しで `settled` から戻してから取り消す」は作らない）。`ambiguous` の受付を進める手当てもない。流れは別のチケットで決める（同 16節の6）。「診察終了」からの戻しは、会計連携の側に何も始まっていないときだけ（BillingLink が `IEncounterRevertBlockers` を実装する。同 5.2）。
4. 会計確定の後に送った後に変わった印（12.3）が出た受付を、画面でどう目立たせるか：画面の節。12.5 の記録の要否の判断（会計確定かどうかを推し量らない。12.2 の5）は変えない。
