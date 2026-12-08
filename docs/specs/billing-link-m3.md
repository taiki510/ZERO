# M3 の会計連携の残り：レセコンの受付の持ち主、受付の結び付け、送信と照会の形、チケットの切り方

- チケット：#423（リスクA。ADR-0035 の設計メモ。この設計メモそのものは実装しない。実装は 9節のチケット）
- 土台の設計メモ：`docs/specs/visit-flow.md`（5.3・6.5・6.6・7.3〜7.5・10.5・10.6・13節）、`docs/specs/billing-link.md`（#246 の細部）。**この設計メモは、ADR-0035 の決定を当てて両方の設計メモから変えるところと、M3 の会計連携の残りの形を決める。** 食い違ったときは、10節に挙げたものだけがこちらを正とする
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

`physician_link`（医師の対応の記録。`patient_link` と同じ形）：`id`、`tenant_id`、`staff_id`（`StaffId`。非NULL）、`receipt_physician_code`（非NULL、`^[0-9A-Za-z]{1,20}$`）、`linked_at`・`linked_by`、`replaces_link_id`（付け替えなら前の行。NULL 可）、`reason`（`replaces_link_id` があれば非NULL：`CHECK ((replaces_link_id IS NULL) = (reason IS NULL))`）。`UNIQUE (tenant_id, id, staff_id, receipt_physician_code)`（送信の4列の外部キーの参照先）。

`physician_link_current`：主キー `(tenant_id, staff_id)`、`link_id`（4列の外部キーで `physician_link` に結ぶ）、`receipt_physician_code`（`UNIQUE (tenant_id, receipt_physician_code)`。1つの医師コードに1人）。

`department_link`・`department_link_current`：同じ形で、`department_id`（Reception の `DepartmentId`）と `receipt_department_code`（`^[0-9A-Za-z]{1,10}$`、`UNIQUE (tenant_id, receipt_department_code)`）。

- 対応づけるとき、ZERO の職員が有効な医師であること（`IStaffDirectory.IsActivePhysicianAsync`）、診療科が実在すること（Reception の公開の読み）を確かめる。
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

### 4.2 既存の表に足す列と制約

`billing_link.submission`（BL-1・BL-3）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `visit_time` | `time(0)` | NULL 可（M2.5 の行）。ZERO の受付の `accepted_at` を `Asia/Tokyo` で表した時刻（秒まで。visit-flow.md 13節の1 の時間帯） |
| `physician_link_id` | `uuid` | NULL 可（M2.5 の行）。`FOREIGN KEY (tenant_id, physician_link_id, attending_physician, physician_code) REFERENCES billing_link.physician_link (tenant_id, id, staff_id, receipt_physician_code)` |
| `department_link_id` | `uuid` | NULL 可（M2.5 の行）。`department_id` 列を足し、`FOREIGN KEY (tenant_id, department_link_id, department_id, department_code) REFERENCES billing_link.department_link (tenant_id, id, department_id, receipt_department_code)` |
| `department_id` | `uuid` | NULL 可（M2.5 の行） |
| `owner` | `text` | NULL 可（M2.5 の行）。`CHECK (owner IS NULL OR owner IN ('zero','receipt_system'))` |

- 既存の `CHECK (physician_code IS NULL)` を外し、`CHECK (physician_code IS NULL OR physician_code ~ '^[0-9A-Za-z]{1,20}$')` に置き換える。
- 新しい行の必須を縛る：`CHECK (kind <> 'visit_registration' OR (visit_time IS NOT NULL AND physician_code IS NOT NULL AND physician_link_id IS NOT NULL AND department_link_id IS NOT NULL AND department_id IS NOT NULL AND owner IS NOT DISTINCT FROM 'zero')) NOT VALID`。`kind` は非NULL なので左の項は NULL にならない。右の項は `IS NOT NULL` と `IS NOT DISTINCT FROM` だけで組み、NULL にならない（`owner = 'zero'` と書くと `owner` が NULL の行で CHECK が素通りする。lessons）。`NOT VALID` は既存の行を検証しない（M2.5 の架空の行が残る）が、新しい行には効く。`VALIDATE CONSTRAINT` は流さない（移行のコメントと試験にこの意図を書く）。
- `department_code` は、新しい行では対応表の値（レセコンの診療科コード）、M2.5 の行では ZERO の診療科の符号（visit-flow.md 10.5 の仮の扱い）。`department_link_id IS NULL` の行が M2.5 の行。
- 来院の送信の一意の索引（`(tenant_id, external_patient_number, service_date, department_code) WHERE kind = 'visit_registration' AND generation = 1`）は変えない（6.3）。visit-flow.md 6.5 の手順5（同じ日・同じ診療科の 409）の照らし合わせも、送る診療科コード（対応表の値）で行う。
- 中途データの送信（`kind = 'medical_data'`。BL-4）は、`visit_link_id`（非NULL。`visit_link` への外部キー）を持つ。中途データの列と明細の表は BL-4 の設計で決める（visit-flow.md 10.5）。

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
public sealed record ReceiptPatientIdentity(string? NameKana, DateOnly? BirthDate); // ToString() は値を伏せる
public sealed record ReceiptVisitListQuery(TenantId Tenant, DateOnly ServiceDate);   // TenantId は必ず持つ
Task<ReceiptMarkOutcome> MarkAwaitingBillingAsync(ReceiptVisitMark mark, CancellationToken ct);  // 「会計待ち」の印（BL-4 で使う）
```

- `ReceiptPhysicianCode`：`^[0-9A-Za-z]{1,20}\z`、`ToString()` は値を伏せる（billing-link.md 4.2 の値の型と同じ決まり）。
- 部品は、`KnownRef` があればそれで探し、なければ鍵と `VisitTime` で探す。鍵に複数の受付があって `VisitTime` で1件に絞れないときは、どれかを選んで `Found` にせず、`Unknown(AmbiguousMatch)` を返す（どの受付が ZERO の送信のものか言い切れない）。`UnknownCause` に `AmbiguousMatch` を、結果の表の `unknown_cause` の CHECK に `'ambiguous_match'` を足す。
- `Found` の `Facts` の項目が相手の応答にないときは `null` で返し、BillingLink は「比べられない項目」を違いとして扱う（`different_items` に入れる）。合っていると推して受理にしない。
- `ListVisitsAsync` の約束：会計済みの受付も含め、その日の受付をすべて返す（ORCA の部品は受付一覧の class=03。報告 2.4 の d3）。一部だけを返すことはせず、読み切れなければ `Unknown` を返す（6.1 の送る前の確かめは「一覧にない」を「相手に受付がない」と読むので、欠けた一覧を `Listed` にしない）。
- `ListVisitsAsync` は `ReceiptVisitListQuery.Tenant` の医療機関の受付だけを返す。模擬の相手も医療機関ごとに分けて返し、組C に「別の医療機関の受付を一覧に返さない」台本を置く（BL-2。分けずに返すと、6.1 の送る前の確かめが別の医療機関の受付で 409 になり、6.4 の一覧に別の医療機関の患者の氏名カナ・生年月日が出る。PR #435 のセキュリティのレビューの推奨1）。
- 取り消された受付は一覧に返さない（ORCA の部品は、受付一覧に取消済みが出るなら除いて返す。7.2 で確かめる）。6.1 の送る前の確かめは、取り消された受付を数えない（数えると、レセコンの側で取り消した後も送り直しが止まり続ける。PR #435 のコードのレビューの推奨2）。
- 部品は、相手が返す患者の識別情報を境目で検証する。`NameKana` は長さと使える文字を Patients の氏名カナの検証と同じ規則で確かめる。外れた行は落とさず、その行の `NameKana` だけを `null` にして返す（行の受付の識別子・患者番号・診療日・診療科が検証を通っていれば、6.1 の送る前の確かめはその行を数え、6.4 では `not_comparable` で止まるので、安全側は保てる）。外れた値は分類だけをログに出す（値は出さない）。1人のカナが ZERO の規則に合わない（半角カナ・記号など。ORCA と ZERO で使える文字が違えば毎日起きうる）だけで一覧全体を `Unknown` にすると、その日の `zero` の送信がすべて 503 で止まり、職員が ORCA で手入力をしやすくなる（持ち主が2つになる運用を誘う）ため。受付の識別子・患者番号・診療日・診療科のどれかが検証を通らない行が1つでもあれば、今のとおり一覧全体を `Unknown(MalformedResponse)` にする（その行を数えられず、欠けた一覧を `Listed` にしないため）。値がないだけのときも `null` で返す（`not_comparable` になる）（PR #435 のセキュリティのレビューの推奨2、臨床安全の再レビューの推奨2）。検証の規則は、Patients の氏名カナの検証を公開の口として出して使う（写すと規則がずれる。口の形は #429 の計画で決める。PR #435 のセキュリティの再レビューの推奨2）。
- 口の形を変えるので、模擬の相手と契約の試験（組C）を同じチケット（BL-1・BL-3）で直す。

## 6. 手順と API

### 6.1 対応表（BL-1）

- `GET/POST /api/billing/physician-links`、`GET/POST /api/billing/department-links`（作る・理由つきで付け替える）。権限は新しい操作 `billing.mapping.manage`（既定は管理者。REQ-701 の表に行を足す。閲覧は `billing.operate.view` を持つ職種）。監査 `billing_link.physician_linked`・`department_linked`。
- 来院の送信（visit-flow.md 6.5）のトランザクション1の手順4の後に足す：担当医の対応がなければ 409 `physician-link-missing`、診療科の対応がなければ 409 `department-link-missing`（何も書かず、部品も呼ばない。REQ-501 の5）。手順5（同じ日・同じ診療科）は対応表の診療科コードで照らす。手順6で `visit_time`・`physician_code`・各対応の記録の ID・`owner = 'zero'` を写す。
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

- `POST /api/billing/physician-links` の本文は `{staffId, receiptPhysicianCode, reason}`、`POST /api/billing/department-links` は `{departmentId, receiptDepartmentCode, reason}`。成功は 201 で、いまの対応の1行を返す。`GET` は `{items: [...]}`（医師は `staffId`・`displayName`・`receiptPhysicianCode`・`linkedAt`・`linkedBy`、診療科は `departmentId`・`departmentCode`・`departmentName`・`receiptDepartmentCode`・`linkedAt`・`linkedBy`）。
- 400：符号の形、ID の形、有効な医師でない職員（医師の職種がない・いまの医療機関にいない・存在しない）、実在しない診療科（いまの医療機関にない）、付け替えの理由がない・空白だけ・200文字を超える・制御文字（改行・NUL・タブなど）を含む。最初の対応づけの `reason` は使わない（記録の CHECK が「付け替えでなければ理由は NULL」）。
- 409：`receipt-physician-code-in-use`・`receipt-department-code-in-use`（符号がいまほかの職員・診療科の対応にある）、`physician-link-unchanged`・`department-link-unchanged`（同じ符号への付け替え）。同時の要求で一意制約に当たったら、1回だけやり直して 400・409 にする（5xx にしない）。
- 付け替えは、いまの対応の行をロックしてから、前の記録を指す記録（理由つき）を足し、いまの対応の `link_id` と符号を書き換える。いまの対応の `tenant_id`・職員・診療科の書き換えはトリガーが SQLSTATE `ZB001` で拒む。
- 監査 `billing_link.physician_linked`・`department_linked` は患者を持たず、対象は足した対応の記録（対象の職員・診療科・符号・付け替えの理由は記録の行から辿る）。操作した利用者は監査の行の利用者。
- 開発の初期データ（`--seed-dev-data`）は、医師の利用者すべてに `D0001` からの医師コードを、有効な診療科すべてに ZERO と同じ符号を対応づける（架空の値）。

### 6.2 照会と内容の比べ（BL-3）

- 照会（billing-link.md 6.2）の手順6で、送信の行の患者番号・診療日・診療科・受付時刻（と、前の試行で分かった相手の受付の識別子があればそれ）で `FindVisitAsync` を呼ぶ。
- 手順7で `Found` なら、送信の行の `physician_code`・`department_code`・`visit_time` と `Facts` を比べる。全部合えば `found` を書き、同じトランザクションで `visit_link` を足す。1つでも違えば `found_different` と `different_items` を書く。合っているのに相手の受付がすでに別の ZERO の受付に結び付いている（`visit_link` の一意制約の違反。ZERO の中では鍵ごとに送信は一つなので起きないはずの組）ときは、結び付けを足さず `unknown`（原因 `ambiguous_match`）を書き、分類だけをログに出す。
- ZERO の受付の側が重なる場合（受理（`accepted`）か一致した `found` を書くトランザクション2で、その受付にすでに `visit_link` の行がある。6.1・6.4 の確かめで起きないはずの組）：トランザクション2は受付の行をロックした後、`visit_link` を足す前にその受付の結び付けの有無を読む。あれば `visit_link` を足さず、結果を `unknown`（原因 `encounter_already_linked`。`UnknownCause` と結果の表の `unknown_cause` の CHECK に足す）で書き、受理と読まない。分類だけをログに出し（相手の受付の識別子は出さない）、監査に `billing_link.visit_link_conflict`（受付・患者ID）を残す。一意制約（`UNIQUE (tenant_id, encounter_id)`）は最後の守りで、先の読みをすり抜けて違反になったときも、トランザクションをやり直して同じ扱いにする（例外のまま 500 にして結果を書かずに残すと、期限の後に「不明」として照会に回り、照会は 6.1 の確かめで 409 になるので、職員に原因が見えない）。このとき相手には受付ができている（受理なら新しい受付）ので、照合（BL-6）の「レセコンにだけある受付」に出る。職員はレセコンの側でその受付を取り消す。この「不明」は、照会・送り直しが 6.1 の結び付けの確かめで 409 になるので、それ以上進まない（画面は原因を示す。文言は画面設計担当）。照合（BL-6）の一覧には、この受付に `encounter_already_linked` の「不明」があることを示す印を出す（相手にできた受付の取消を促すため。PR #435 の臨床安全の再レビューの推奨2）。BL-8 の自動の再送・照会の試し直しは、原因が `encounter_already_linked` の「不明」を対象にしない（試しても 409 で進まず、回数を使い切って誤った知らせを出すため。PR #435 のコードのレビューの推奨）。
- M2.5 の行（`physician_link_id` が NULL。架空のデータだけ）は、照会・送り直しを 409 `legacy-submission` で受けない（部品の口が医師コード・受付時刻を必須にするため。比べずに受理と読む経路を残さない）。連携の状態は今のまま台帳から決めて出す。
- 照会を受ける条件（billing-link.md 6.2 の手順4）を「今の状態が `unknown` か `conflict`」に広げる。送り直し（同 6.3）の表に「`conflict`：できる」を足す（レセコンの受付を取り消した後に送る場合）。取り消していなければ、送り直しは送る前の確かめ（6.1）で 409 `receipt-visit-exists-elsewhere` になり、部品を呼ばない（16 までは届かない）。照会と送り直しが `zero` の形で進むかは、送信の行に写した `owner` で決める（6.1）。

### 6.3 連携の状態（billing-link.md 6.4 の表に足す）

| 最後の試行 | 結果 | 状態 |
| --- | --- | --- |
| `inquire` | `found_different` | `conflict`（「相違：レセコンに内容の違う受付がある」。`differentItems` を一緒に返す） |

- `BillingLinkStatus` に `Conflict` を、`BillingLinkStatusView` に `DifferentItems`（`Conflict` のときだけ値を持つ）を足す。受付一覧・画面B・REQ-502 の4 の絞り込みに出し、受理・不明と同じ見た目にしない（画面の文言は画面設計担当）。
- 同じ日・同じ診療科の2つ目の受付（ADR-0035 決定4）：M3 は今の 409 と印（`sameDayVisitSubmittedElsewhere`）のまま。M4 で緩めるときの条件は「1つ目の受付が会計確定済み（REQ-502 の3）」「一意の索引の鍵に `visit_time` を足す」「照会は受付時刻か受付の識別子で絞る」の3つをそろえること。`receipt_system` では2つ目のレセコンの受付を2つ目の ZERO の受付に結び付ける（6.4）。中途データの同じ日・同じ診療科の2回目（ORCA のエラー80。報告 2.4 の #9）の扱いは BL-4 の設計で決める。

### 6.4 `receipt_system` の受付の受け取りと結び付け（BL-3）

- 権限（REQ-701。`PermissionTable` の今の行で、`billing.operate` は医事職員、`billing.operate.view` は医師・看護師・医事職員、`appointment.manage` は受付の窓口の職種）：

| 口 | 要る操作 | 確かめる場所 |
| --- | --- | --- |
| レセコンの受付の一覧 `GET /api/billing/receipt-visits` | `billing.operate` | 終点の `RequireOperation`。結び付けの作業のための一覧で、その日の全患者の識別情報（レセコンの側と ZERO の側）を患者を1人に絞らずに返すので、見る操作（`billing.operate.view`）には広げない |
| 既存の ZERO の受付への結び付け `POST /api/encounters/{encounterId}/receipt-visit-link` | `billing.operate` | 終点の `RequireOperation` |
| レセコンの受付から ZERO の受付を作る | `billing.operate` と `appointment.manage` の両方 | `billing.operate` は終点の `RequireOperation`。`appointment.manage` は、Reception に足す受付を作る公開メソッドの中で、呼び出した職員（引数で受け取る `StaffId`）について `IStaffDirectory.CanStaffPerformAsync` で確かめる。この `StaffId` は、BillingLink の終点が認証済みの職員から取って渡すもので、要求の本文から取らない（本文から取ると、`billing.operate` だけを持つ職員が別の職員の ID を入れて確かめを越えられる。PR #435 のセキュリティの再レビューの推奨1）。ほかのモジュールから呼ばれても受付の窓口（`POST /api/encounters`）と同じ認可を通すため。持たなければ 403 で、拒否の記録（`IAuthorizationDenialLog`）を残し、何も書かない（トランザクションを始める前に確かめる） |

- どの口も、403 のときは拒否の記録を残し、中身を返さず、部品も呼ばない（今の BillingLink の口と同じ）。
- 一覧の閲覧の記録：一覧を返すたびに、行に示した ZERO の患者（患者の対応があった行）ごとに患者IDを閲覧の記録に残す（「一覧を見た」だけにしない。lessons の「検索や一覧の監査」）。対応のない行（レセコンの側の識別情報だけを示した行）は件数を残す。

- `GET /api/billing/receipt-visits?date=YYYY-MM-DD`：部品の `ListVisitsAsync` を呼び、その日のレセコンの受付を返す。各行に、相手が返した患者の識別情報（氏名カナ・生年月日）、患者番号から引いた ZERO の患者（患者の対応があるときだけ。患者ID・患者番号・氏名・カナ・生年月日・同じ読みの患者の有無・同一人物の疑いの印の有無。閲覧の記録は上の項のとおり）、2つの識別情報が合うか（`identityMatch`：`match`・`mismatch`・`not_comparable`）、結び付いた ZERO の受付の有無を付ける。保存はしない（一覧は毎回相手から読む。相手が止まっていれば 503 で「取得できなかった」と出し、空の一覧と区別する。REQ-510 の3 と同じ考え）。
- 患者の識別情報の照らし合わせ（HZ-108。作る・結び付けるの両方に当てる）：
  - 比べるのは生年月日と、カナの読みの鍵（Patients の重複の候補と同じ正規化。REQ-202 の3。Patients の公開の読みに、患者の今の版の読みの鍵と生年月日を返す口を足す）。どちらかが違うときは `mismatch`、比べられないとき（レセコンの側のカナ・生年月日が欠ける、ZERO の患者の側のカナ・生年月日が欠ける、どちらかの側でカナの読みの鍵が作れない）は `not_comparable` とし、どちらも作る・結び付けるを 409 `receipt-patient-identity-mismatch` で止める（何も書かない。職員の確かめでは越えられない。患者の対応の誤りを疑い、対応を直してから行う。付け替えの口は M3 の 5.3）。
  - 合っていても、画面は2つの識別情報を並べて示し、職員が確かめた印 `identityConfirmed: true` を本文に入れて送る。ないときは 400（画面を通らない呼び出しで確かめを省かせない。画面での並べ方は画面設計担当）。
  - サーバーは、トランザクションの外で部品から相手の受付を読み直し（`ListVisitsAsync` の該当の行）、その値で比べる（画面が送った値は使わない）。
- `POST /api/encounters/{encounterId}/receipt-visit-link`（既存の ZERO の受付に結び付ける。本文：`patientId`、`serviceDate`、`externalVisitRef`、`identityConfirmed`、`idempotencyKey`）：
  1. 本文の `patientId` と受付の患者が違えば 409 `record-context-mismatch`（送信・照会と同じ守り。画面が別の患者を開いたまま残っている場合。何も書かない）。
  2. トランザクションの外で相手の受付を読み直し、上の識別情報の照らし合わせを行う。
  3. トランザクションで受付をロックし（`IEncounterProgress.LockAsync`）、その受付に来院の送信の行（`kind = 'visit_registration'`。どの状態でも、`owner` が何でも、M2.5 の行も）が1つでもあれば 409 `visit-registration-exists` で止める（何も書かない。ADR-0035 決定2。1つの受付に送信と結び付けを並べない。PR #435 の臨床安全の再レビューの必須1）。ロックなしの読みで同じ確かめを手順1の前にも行い、素早く断る。続けて、患者番号（患者の対応の今の値）・診療日・診療科（対応表の値）が合うことを確かめて `visit_link` を足す。合わなければ 409 `receipt-visit-mismatch`（何も書かない）。医師の違いは止めず、応答に印を返す。応答には結び付けた ZERO の受付の患者（患者番号・氏名）を返し、画面は完了の知らせに出す（HZ-108 の受付の窓口と同じ）。
- レセコンの受付から ZERO の受付を作る操作（二重入力を減らす）：BillingLink が Reception の公開メソッド（受付を作る口。Reception に足す）を同じトランザクションで呼び、`visit_link` を足す。患者は患者の対応から決め、対応がなければ作らない（先に対応づけを求める）。本文に画面が開いていた ZERO の患者の `patientId` を入れ、対応から引いた患者と違えば 409 `record-context-mismatch`。上の識別情報の照らし合わせを通す。同一人物の疑いの印のある患者では、受付の窓口と同じく `identityLinkAcknowledged` がなければ 409 `identity-link-acknowledgement-required`（REQ-103 の7。Reception の受付を作る規則を同じ口で通す）。応答と完了の知らせに患者を出す。予約との結び付け（ADR-0031）は Reception の受付を作る規則のまま。BL-3 の設計で口の形を決める。作った受付の結び付けは `owner = 'receipt_system'` なので、同じ患者・日・診療科のほかの受付の `zero` の送信・送り直しは、6.1 の送る前の確かめでこのレセコンの受付を数えて 409 `receipt-visit-exists-elsewhere` になる（送信のある受付と同じ来院から別の受付を作っても、二重の受付にならない。ADR-0035 決定7）。
- 監査：結び付け・作成のたびに `billing_link.receipt_visit_linked`（患者ID、照らし合わせの結果）を残す。止めた 409 `receipt-patient-identity-mismatch` も患者IDつきで残す（誤った対応を管理者が見つける手がかり）。
- 通知（ORCA の PushAPI）での受け取りは M4 の ORCA の部品で足す。M3 は職員が一覧を開いたときの照会だけ。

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
| 結び付けの後に、レセコンの側で受付が取り消された | M3 は照合（BL-6）で「食い違い」に出す。中途データの送信は相手のエラーで「拒否」になる |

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
| M3B-13 | 権限：`billing.operate` を持たない職員（医師・看護師など）が、レセコンの受付の一覧・結び付け・作る、の3つの口で 403 になり、拒否の記録が残り、部品が呼ばれず何も書かない。作る口は、`billing.operate` だけを持ち `appointment.manage` を持たない職員（権限の設定で医療機関が与えた形）で 403、拒否の記録が残り、受付も `visit_link` もできない（billing-link.md の B-02 と同じ形）。一覧の閲覧の記録に、示した ZERO の患者ごとの患者IDが残る | BL-3 |
| M3B-10 | 組C（billing-link.md 10.3）を新しい口で通し、C10「鍵が同じで受付時刻の違う2つの受付の照会」と C11「医師コードのない送信・知らない診療科の送信は受理にならない」を足す | BL-2 |

並行と一意の守り（M3B-07）は、守りを外す変異で落ちることを出す前に確かめる（lessons #153・#188）。

### 7.2 実装の後に動かして確かめること

- BL-1：`scripts/dev-app.sh` で、管理者で医師・診療科を対応づけ、医事職員で送る。`scripts/dev-app.sh psql` で送信の行の受付時刻・医師コードを見る。対応を外した医療機関（初期データの別の医療機関）で 409 の画面を見る。
- BL-3：設定を `receipt_system` に変え、模擬の相手に試験用の手段でレセコンの受付を作り（開発の初期データに1件入れる）、一覧から結び付けて、受付一覧と画面B の表示を見る。故障の値で「相違」を出し、画面で受理・不明と見分けられることを見る。
- 手元の WebORCA（`docs/research/weborca-probe/`）に新しい台本の C10・C11 を当て、見本と比べる（調査担当に頼んでよい。製品の連携先は切り替えない）。あわせて、受付一覧 class=03 が会計済みの受付を返すことと、取り消した受付が出るか（出るなら部品で除く。5節）（どちらも 6.1 の送る前の確かめの前提）と、受付時刻を秒つき（例 `08:55:17`）で送ったときに照会の応答が秒を保つか（11節の6）と、受付一覧が返す氏名カナの文字の範囲（半角カナ・記号・長音などが出るか。5節の `NameKana` の検証で外れる行がどれだけ出るか）を見る。
- BL-3：誤った患者の対応を作った架空の患者で、レセコンの受付の一覧に「識別情報が合わない」が出て、作る・結び付けるができないことを画面で見る。

## 8. 危険事象の一覧への書き足し（要約）

`docs/requirements/hazards.md` の各行の「対策」に、この設計での置き場を書き足した。

- HZ-106：医師・診療科の対応表（4.1）と送信の行の4列の外部キー。`receipt_system` の結び付けは、レセコンの受付の患者番号と ZERO の患者の対応を照らす（6.4）。
- HZ-107：持ち主を設定の1つの値にする（ADR-0035 決定2）、`zero` の送る前に会計済みも含めて相手の受付を確かめる（6.1、決定7）、照会の `found` を内容で比べて「相違」にする（6.2・6.3）、受付時刻と受付の識別子で照会を1件に絞る（5節）、結び付けの両向きの一意制約（4.1）、1つの受付に送信と結び付けを並べない（送信のある受付への結び付けと、結び付けのある受付からの送り直し・照会を、受付のロックの後に 409 で止める。受理のときに受付の側の結び付けが重なれば `unknown`。6.1・6.2・6.4、ADR-0035 決定2）、送る前の確かめが数えないのは `owner = 'zero'` の結び付けに載った受付だけにする（同じ来院のレセコンの受付から別の ZERO の受付を作った入口を止める。6.1、決定7）。確かめと送信の間に保険組合せ違い・会計済みの受付ができた場合は止まらず、照合（BL-6）で見つける。
- HZ-108：レセコンの受付から ZERO の受付を作る・結び付ける経路を新しい入口として足した。相手の患者の識別情報と ZERO の患者を並べて確かめ、合わなければ止める。印のある患者は選ばせる（REQ-103 の7）。完了の知らせに患者を出す（6.4）。
- HZ-111：送った後に変わった印と中途データの削除・送り直しは BL-5。中途データは結び付けのある受付だけ送る（4.2）。
- HZ-306：書き出しの範囲に台帳を足すとき（M3）、受付の結び付け・対応表・持ち主の設定も入れる（BL-7）。

## 9. チケットの切り方（M3 の会計連携の残り）

起こしたチケット：BL-1 #427、BL-2 #428、BL-3 #429、BL-4 #430、BL-5 #431、BL-6 #432、BL-7 #433、BL-8 #434。

依存の順：BL-1 → BL-2 → BL-3 →（#421 処方・病名のチケット）→ BL-4 → BL-5・BL-6・BL-7・BL-8。BL-2 は BL-1 と同じPRにしてもよい（模擬の相手が医師コードのない送信を拒むと、BL-1 の前の流れが通らなくなるため、BL-1 より先に入れない）。

| ID | 題 | 目的・受入条件の要点 | 要求 | リスク | 影響するモジュール | 設計 |
| --- | --- | --- | --- | --- | --- | --- |
| BL-1 | 医師・診療科の対応表と、来院の送信に受付時刻・医師コードを足す | 4.1 の対応表4つ、4.2 の `submission` の列と `NOT VALID` の CHECK、6.1 の API と 409、部品の口の `VisitTime`・`ReceiptPhysicianCode`、M2.5 の行の 409 `legacy-submission`（6.2）。M3B-01〜03 | REQ-501 の1・5 | A | BillingLink、Access（操作の追加）、Reception（診療科の公開の読み）、模擬の相手 | この設計メモで足りる |
| BL-2 | 模擬の相手を #275 の結果に合わせる | 医師コードのない送信・知らない診療科（医療機関ごとに模擬が知る診療科・医師の一覧。試験の工場と開発の初期データで入れる）の送信を拒む。「相手に別の内容の受付がすでにある」故障の値（一覧の後・送信の前にできた受付を模す：送る前の確かめの一覧には出さず、送信は16、照会はいつも別の医師・時刻の受付を返す）、`Found` の項目が欠ける故障の値、同じ鍵に時刻の違う2つの受付を作る試験用の手段。「同じ患者・日・診療科の会計済みの受付がある」「保険組合せの違う受付がある」故障の値（どちらも送信は16 にせず受理し、`ListVisitsAsync` に出す。M3B-11 で使う）。レセコンの受付に患者の識別情報（氏名カナ・生年月日）を持たせ、欠けさせる故障の値と、ZERO の規則に外れるカナ（半角カナなど）を返す故障の値（M3B-12）。一覧は医療機関ごとに分けて返し、取り消した受付は返さない（組C に「別の医療機関の受付を返さない」台本）。組C に C10・C11。M3B-10。故障の値・試験用の手段（2つの受付を作る、レセコンの側を直す、レセコンの側で受付を作る）は、試験の工場と開発の初期データからだけ使い、製品の HTTP の口にしない（billing-link.md 10.2 の「制御用の API は作らない」と同じ。製品に入ると、認証済みの者がレセコンの受付を偽って作り、結び付けを誘える） | REQ-503 の5、HZ-107 | A | 模擬の相手、契約の試験 | この設計メモで足りる |
| BL-3 | レセコンの受付の持ち主の設定、受付の結び付け、照会の内容の比べ（「相違」） | 4.3 の設定、4.1 の `visit_link`、4.2 の結果の列、5節の照会の口と `ListVisitsAsync`、6.1 の `zero` の送る前の確かめ、6.2〜6.4、状態 `conflict`。6.4 の作る・結び付けるの前に、レセコンの受付の患者の識別情報と ZERO の患者の識別情報を並べて示し職員の確かめを経る・合わなければ止める・作る操作は REQ-103 の7 の印の扱いに従う・本文の患者と受付の患者の照らし合わせ（HZ-108）。6.4 の3つの口の権限（作る口は Reception の公開メソッドの中で `appointment.manage` を確かめる）と一覧の閲覧の記録（患者ID）。M3B-04〜09・11〜13（M3B-08 の「作る」を通る入口を含む）。画面（受付一覧・画面B の「相違」、レセコンの受付の一覧と結び付け）は ux-designer が設計 | REQ-501 の5、REQ-502 の1・2・4、REQ-503 の3・4、REQ-103 の4・7 | A | BillingLink、Reception（受付を作る公開の口）、Patients（読みの鍵と生年月日の公開の読み）、Tenancy（設定）、模擬の相手、画面 | 要：6.4 の「レセコンの受付から ZERO の受付を作る」口と画面の流れを、着手前に設計メモ（この設計メモへの節の追加）にし、architect の確認を受ける |
| BL-4 | 診療行為・病名（中途データ）の送信と警告つき受理 | `kind = 'medical_data'` と明細の表（量の型。REQ-501 の8）、結び付けのある受付だけ送る、部分的な成功（REQ-503 の7）、警告つき受理（ORCA の `K1`〜`K3`。結果 `accepted_with_warning` と状態「警告つき受理」、REQ-502 の2・4）を来院の送信にも当てる、`receipt_system` の「会計待ち」の印、同じ日・同じ診療科の2回目（エラー80）の扱い | REQ-501 の1・4・5・8、REQ-502 の2・4、REQ-503 の4・7 | A | BillingLink、Records（確定した指示の読み）、処方・病名のモジュール、模擬の相手 | 要（設計メモ。量の型の受け渡しと明細の表） |
| BL-5 | 送った後に変わった印、中途データの削除と送り直し、受付の取消でレセコンの受付も取り消す | visit-flow.md 10.6 の1〜3。会計確定後は ZERO から取り消さず、レセコンで直すことを示し、済んだことを記録できる（REQ-505 の3）。受付の取消（REQ-505 の4）は、`zero` では取消の送信、`receipt_system` ではレセコンの受付を取り消さず職員に知らせる（持ち主の側で取り消す）。HZ-111 の試験 | REQ-505 | A | BillingLink、Reception（取消の手順）、Records | 要（設計メモへの節の追加） |
| BL-6 | 照合 | 日付を指定し、台帳と `ListVisitsAsync`（と中途データの一覧）を比べ、「一致」「食い違い」「ZERO にだけある」「レセコンにだけある」に分けて `reconciliation_run`・`reconciliation_item` に残す。`zero` の医療機関で「レセコンにだけある受付」が出ることを確かめる（持ち主が2つになった兆し）。原因 `encounter_already_linked` の「不明」の受付には、その印を一覧に出す（6.2）。自動の実行（REQ-504 の4）は BL-8 の背景の処理に載せる | REQ-504 | A | BillingLink、模擬の相手 | この設計メモと visit-flow.md 10.6 で足りる（表の列は着手前の計画で） |
| BL-7 | 会計連携の台帳を書き出し・取り込みの範囲に足す | HZ-306。台帳・受付の結び付け・対応表・持ち主の設定を `tenant-export.md` の形式に足し、取り込み先で同じ受付を二重に送らない・結び付け直さないことの試験。M2.5 の形の送信の行（`physician_link_id` が NULL。4.2 の `NOT VALID` の CHECK を満たさず、取り込み先の INSERT で拒まれる）の扱い（範囲から外すか、取り込みでの扱い）を決める | REQ-501 の4、HZ-306 | A | BillingLink、書き出し | 要（`tenant-export.md` に節を足す） |
| BL-8 | 自動の再送（他端末使用中）と、確定と同時の送信の設定 | 背景の処理の置き場所（visit-flow.md 13節の6、billing-link.md 13節の1）、回数・間隔の設定（ADR-0014）、超えたら知らせる。REQ-501 の2 の「医師の確定と同時に送る」を医療機関の設定で選べる（既定は医事職員の操作）。原因 `encounter_already_linked` の「不明」は自動の再送・照会の試し直しの対象にしない（6.2） | REQ-503 の2、REQ-501 の2、REQ-504 の4 | A | BillingLink、Platform（背景の処理） | 要（背景の処理の置き場所。ADR が要るかもしれない） |

- REQ-502 の3（会計確定済み）と REQ-510（会計の結果）は、ROADMAP の M3「会計の結果・処方箋・次回予約」のチケットで、照合の口（BL-6）を使って作る。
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
| visit-flow.md 13節の10、billing-link.md 10.4 | 2つ目の受付と照会の読み方を 6.3 で決めた。10.4 の候補は報告で確かめ済み |

## 11. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 既定の持ち主を `zero` のままにするか | 開発と試験の動きを変えないため `zero`。実際の診療所の運用が分かったら見直す（ADR-0035 の見直す条件） |
| 2 | 保険組合せが二重登録の鍵に入ること（報告 2.4 の #4） | 保険の対応（visit-flow.md 10.2）を作るチケットで、送信と一意の索引に組合せ番号を足すかを決める。M3 の送信は保険を送らない。保険組合せの違う受付がレセコンにすでにあっても、`zero` の送る前の確かめ（6.1）が組合せを見ずに止める |
| 3 | `receipt_system` で ZERO の受付をレセコンの受付より先に作った場合（レセコンが止まっていた） | 後から結び付ける（6.4）。結び付けるまで中途データは送れない。受付一覧に「未結び付け」を出す方向で BL-3 の画面の設計で決める（出さないと会計の送り漏れに気づけない。PR #435 の臨床安全の推奨3） |
| 4 | オンライン資格確認の結果を ZERO に取り込むか（REQ-104 の3・4） | どちらの形でも M3 では取り込まない（REQ-104 の補足のとおり）。`receipt_system` では ORCA の受付画面の資格確認の結果を、M4 の部品で受付の通知と一緒に受け取れるかを調べる |
| 5 | 部品の上限30秒（billing-link.md 13節の2）、患者番号の正規の形（同 13節の10） | 報告で測っていない。M4 のまま |
| 6 | 受付時刻を比べる細かさ（秒か分か） | 見本 o2・o3 は送った `08:55:00` をそのまま返す（秒を0にして送ったものしかない）。秒つきの時刻を ORCA が秒まで保つかは確かめていない。保たないと正しい送信まで毎回「相違」になり、職員が「相違」を見慣れる。BL-2 の C10 と 7.2 の WebORCA の確かめで見て、保たなければ送る時刻も比べも分の単位にそろえる（BL-3 の着手前に決める。PR #435 の臨床安全の推奨2） |
| 7 | 送信（「拒否」など）のある受付を、`receipt_system` の結び付けへ移す操作 | M3 では置かない（ADR-0035 決定2。送信のある受付への結び付けは 409）。その受付はレセコンの側の受付を取り消して送り直す。運用で困ると分かったら、送信を理由つきで「取り下げ」る記録（追記だけ）を足し、取り下げた送信の受付だけを結び付けの対象にする形を、HZ-107 の確かめ（取り下げた後の送り直しを止める）と一緒に設計する |
