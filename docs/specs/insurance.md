# 保険の情報の記録（構造・データ・API）

- チケット：#90（T-18）。リスクA
- 書いた人：設計担当（architect）。画面と操作の流れは画面設計担当（ux-designer）が 13節に足す
- 関連する要求：REQ-207（1・3・4・5。2 は M3-01）、REQ-208 の5（保険の訂正の確かめ待ち）、REQ-701（保険の記録の行）、REQ-703、REQ-704、NFR-014、NFR-015 の1、NFR-027 の3。関わるもの：REQ-103 の3・REQ-104 の1・2（M3-01 #530）、REQ-501 の5（会計連携）、REQ-511 の2（処方箋。M3-12）
- 関連するADR：ADR-0002、ADR-0003、ADR-0006、ADR-0012、ADR-0013、ADR-0015、ADR-0016、ADR-0022（版の形）、ADR-0028（書き出し）、ADR-0032（件の同一性と件の版）
- 関連する設計メモ：`patients.md`（版の形、確かめ待ち 4.5・5.7節）、`patient-background.md`（件の同一性と版の表、患者の照らし 5.1節）、`m2-modules.md`（Patients の境界。9節の未決「保険を会計連携に移すか」にここで答える）、`visit-flow.md` 10.2節（保険の対応の置き場所の見込み）、`billing-link.md`・`billing-link-m3.md`（患者の対応の形、11節の未決2）、`tenant-export.md`、`docs/requirements/m3-m5-remaining-scope.md`（5節・M3-01）
- 出てくる患者・保険者番号・記号・番号は、すべて架空である（8.4節の決まりで作った値）。

用語：

- **保険**：この設計メモでは、医療保険（健康保険・国民健康保険・後期高齢者医療など。以下「主保険」）と公費負担医療（以下「公費」）の両方を指す。1件の保険は、資格確認書・保険証・受給者証の1枚に当たる。
- **保険の組合せ**：主保険と公費の組（例：主保険＋公費1つ）。組合せと負担の計算はレセコン（ORCA）が作る（REQ-207 の要求文、ADR-0006）。ORCA は組ごとに番号（保険組合せ番号 `Insurance_Combination_Number`）を振る（`docs/research/orca-weborca-api.md` 2.8節）。
- **件**：1件の保険の同一性（変えない）。**版**：件の内容を変えるたびに足す行（前の版は書き換えない）。

## 1. 目的と利用場面

| 誰が | いつ | 何をする | 要求 |
| --- | --- | --- | --- |
| 医事職員（受付の窓口。患者が目の前にいる） | 初めての患者、保険が変わった患者（就職・退職・転居、公費の受給者証が出た） | 保険・公費を1件ずつ記録する。有効期間（開始日・終了日）を入れる | REQ-207 の1 |
| 医事職員 | 窓口で資格確認書・受給者証を見た、電子資格確認をした | その保険を確かめた日と方法を記録する | REQ-207 の3 |
| 医事職員 | 記号・番号の打ち間違いに気づいた、資格を失った（終了日が分かった） | 件を直す。前の内容は版として残る | REQ-207 の5 |
| 医事職員 | 別の患者に保険を記録してしまった、同じ保険を二重に入れた | 件を取り消す（理由が要る）。跡は残る | REQ-207 の5 |
| 医事職員 | 保険を直した・取り消した後 | レセコンの保険と食い違いがないかを確かめ、確かめ終えたことを記録する（基本情報の訂正と同じ一覧） | REQ-208 の5 |
| 医師・看護師 | 患者の保険の種類を知りたい（公費の有無など） | 見るだけ（REQ-701：閲） | REQ-701 |
| 他のモジュール（M3-01 の受付、M3-12 の処方箋、会計連携） | 受付で使う保険の候補を出す、処方箋に保険を載せる、レセコンの組合せ番号と対応づける | 公開の読みの口で、患者を指定して保険を読む | REQ-103 の3、REQ-511 の2、REQ-207 の4 |

この設計は「保険を記録する」までで、受付で使う保険を選ぶこと・期間外の表示（REQ-207 の2）・受付ごとの資格確認の結果（REQ-104）は M3-01（#530）が作る（チケット #90 の受入条件の3つ目）。

## 2. 受入条件と、この設計で満たす場所

| 受入条件 | この設計での扱い | 節 |
| --- | --- | --- |
| REQ-207 の1 | 件の表 `patients.insurance`（患者に複数）と、版の表に有効期間の開始日・終了日（どちらも任意、開始 ≦ 終了を CHECK） | 4.1・4.2 |
| REQ-207 の2 | このチケットでは作らない。判定の材料（有効期間）と、日付で期間の内外を決める一つの関数 `InsuranceValidity.On` を公開の型に置き、M3-01 がそれを使う（判定を受付の側で別に書かない） | 7.1 |
| REQ-207 の3 | 確かめの記録の表 `patients.insurance_verification`（追記だけ。確かめた日・方法・記録した職員）。最後に確かめた日と方法は、その件の最も新しい行 | 4.3 |
| REQ-207 の4 | Patients は組合せ番号の列を持たない（ZERO が番号を作る経路がない）。レセコンの番号との対応は会計連携のモジュール（BillingLink）の表に持つ（3.4節）。表と口の形は 9節に書き、実装は別のチケット（INS-2。11節）に分けることを PM に勧める | 3.4・9・11 |
| REQ-207 の5 | 件の版を追記だけで持ち（#87・#89 と同じ形）、取り消しも版として残す。実行用の DB 利用者に UPDATE・DELETE を与えない | 3.2・4.2 |
| REQ-208 の5（保険） | 「直した」「取り消した」版は、確かめ終わりの表 `patients.insurance_review_acknowledgement` に行ができるまで、`patients.md` 5.7節の確かめ待ちの一覧に `kind: insurance` で出る | 4.4・5.6 |
| 公開の読みの口（M3-01 が使う） | `IPatientInsuranceDirectory`。どのメソッドも `PatientId` と組で受け、別の患者の保険は「ない」として返す | 7.1 |
| REQ-703・NFR-015 の1 | 4つの表とも `tenant_id` と行単位のセキュリティ。分離の試験に事例を足す | 4・10.4 |
| 書き出し・取り込み | 4つの表を範囲に足す（形の版を1つ上げる） | 8 |
| 危険事象 | HZ-013（別の患者に保険を記録する）、HZ-014（保険の訂正がレセコンに伝わらない）を足し、受付で別の患者の保険を選ぶ危険（M3-01）を HZ-1xx に足す | 6.2 |
| 患者の照合 | 書き込みの本文の `patientId` をパスの患者と照らし、違えば 409 `patient-mismatch` で何も書かない。件・版の ID がパスの患者のものでなければ 404 | 5.1 |
| NFR-014 の2 | 件は `InsuranceId`、版は `InsuranceVersionId` の専用の型。保険者番号・公費負担者番号なども専用の型（4.5節）。素の `string`・`Guid` で受け渡さない | 4.5・7.1 |

## 3. 比べた案と選んだもの

### 3.1 置き場所（`m2-modules.md` 9節の未決への答え）

- A. Patients（`m2-modules.md` 2節の今の割り当て） ← 選ぶ
- B. 会計連携（BillingLink）に移す
- C. 新しいモジュール（Insurance）

A を選ぶ。保険の内容は患者に属し（NFR-014 の1）、同じモジュールの中なら患者の実在と「件と版が同じ患者」を外部キーで縛れる。B にすると、受付（M3-01）と処方箋（M3-12）が保険を読むために会計連携に依存し、レセコンを使わない医療機関（ADR-0006：レセコンは連携先）でも会計連携のモジュールが保険の正本を持つことになる。C は表が4つで、依存の向き（受付・会計連携 → Patients）が変わらないので、分ける益がない。

ただし、レセコンの識別子（組合せ番号）は Patients に置かず、会計連携が持つ（3.4節）。ADR-0022 の「ORCA の番号の対応は会計連携のモジュールが対応表で持つ」、`visit-flow.md` 10.2節と同じ線で分ける。

### 3.2 前の内容の持ち方（#87 の版の形に合わせるか）

- A. 件の行を UPDATE し、前の値を履歴の表に写す
- B. 件の同一性の表（変えない）と、件の版の表（追記だけ）。#89 のアレルギーと同じ形 ← 選ぶ
- C. 患者ごとに保険の「束」を1つの版として持つ（基本情報の版と同じく、全部の保険を1行の版にまとめる）

B を選ぶ。#87 の版の形（ADR-0022 の決定2）と #89 の件の版（ADR-0032 の決定2・3）と同じで、新しい ADR は要らない。

- A は ADR-0022 の根拠（履歴の書き忘れで前の値が消える、UPDATE の権限で消せる）がそのまま当たる。
- C は、1件の保険を直すたびに他の保険も含めた版ができ、二人の職員が別々の保険を同時に直すと片方が版の衝突で拒まれる。保険は件ごとに独立して変わる（主保険は変えずに公費だけ足す）ので、件ごとの版が合う。
- 主保険か公費かの種類は件の同一性の表に置き、版の表は種類を含む複合の外部キーで件を指す（#89 の分類と同じ。訂正で主保険を公費に変える道を DB でなくす。種類を誤ったら取り消して入れ直す）。
- 版の照らし合わせも #87・#89 と同じ：画面が見ていた版を**版の行の ID**（`expectedVersionId`）で送り、版の番号では送らない（版の番号は件をまたいで重なる。`patients.md` 5節の共通の決まり、lessons「比べる版でも結ぶ」）。同時の書き込みは `UNIQUE (tenant_id, insurance_id, version)` で片方だけを通す。

### 3.3 確かめた日と方法の持ち方（REQ-207 の3）

- A. 版の表の列にする（確かめるたびに版を足す）
- B. 別の追記だけの表にする ← 選ぶ

B を選ぶ。確かめは受診のたび（月に1回以上）に起きる。A では、確かめのたびに内容が同じ版が増え、内容を直そうとしている別の職員の要求が版の衝突で拒まれる。確かめは内容を変えないので、版を進めない別の表にし、版の照らし合わせを求めない（要求の識別子で二重送信だけを止める）。

受付ごとの資格確認の結果（REQ-104 の1）は M3-01 が受付の側（Reception）に持つ。M3-01 で受付の資格確認を記録したときに、選んだ保険の確かめの記録（この表）も足すかは M3-01 の設計で決める。足すなら、Patients が公開する書き込みの口（7.1節の `IPatientInsuranceVerificationRecorder`。このチケットで作る）を、受付の書き込みと同じ作業の単位（トランザクション）で呼ぶ（ADR-0023 の同じトランザクションでの連動と同じ形）。依存の向きは受付 → Patients のまま。

### 3.4 レセコンの組合せ番号との対応（REQ-207 の4）

- A. Patients の保険の版に組合せ番号の列を足す
- B. Patients に「組合せ」の表（主保険と公費の組）を作り、そこに番号を持つ
- C. 会計連携に、組合せ番号と「Patients の保険の件と版の組」の対応の表を持つ ← 選ぶ

C を選ぶ。

- 組合せ番号はレセコンの識別子で、患者番号の対応（`billing_link.patient_link`）と同じく会計連携が持つ（ADR-0022、`visit-flow.md` 10.2節）。レセコンを使わない医療機関や、別のレセコンに替えたとき（ADR-0006：固定しない）に、Patients の表が影響を受けない。
- A・B は、ZERO の側に「組合せ」を作ることになる。REQ-207 は組合せをレセコンに任せる。ZERO が組を作って番号を当てると、レセコンが別の組に同じ番号を振っていたときに食い違いを ZERO の側で見つけられない。C は「レセコンが返した番号」と「そのとき ZERO で見ていた保険の版」の対応だけを持つ。
- 版を持つので、対応づけた後に保険を直すと、対応が古くなったことが分かる（9.3節。REQ-208 の5の確かめ待ちと同じ出来事から分かる）。

C は会計連携に表と口を足す（会計連携に「触る」。`m3-m5-remaining-scope.md` 6.1節）。#90 の触るモジュールは Patients だけとされ（同 6.2節）、最初の組で M3-13 が会計連携に触る。さらに、M3 の来院の送信は保険を送らず（`billing-link-m3.md` 11節の2）、組合せ番号を使うのは「送信に組合せ番号を載せる」ときから（`visit-flow.md` 10.2節）である。そのため、対応の実装を別のチケット INS-2（11節）に分けることを PM に勧める。この設計メモは、Patients の側の口が INS-2 の要るものを満たすこと（7.1節）と、INS-2 の表の形（9節）までを決める。

### 3.5 同じ保険の二重の記録の止め方

- A. 止めない（一覧で職員が気づく）
- B. 同じ患者・同じ種類・同じ番号（主保険は保険者番号・記号・番号・枝番、公費は公費負担者番号・受給者番号）の有効な件があれば 409。同じ患者の保険の書き込みを勧告ロック（advisory lock）で1件ずつにして確かめる ← 選ぶ
- C. DB の一意の索引で止める

B を選ぶ。ORCA も同じ保険の二重の追加をエラーにする（`orca-weborca-api.md` の「保険追加」）。二重に入った件は、組合せの対応と受付の選択で、どちらを選んだかの食い違いを生む。C は「今の版」と「取り消していない」に一意をかける必要があり、追記だけの版の表では部分索引で書けない。ロックは患者ごと（`pg_advisory_xact_lock(hashtextextended('patients.insurance:' || tenant || ':' || patient, 0))`。`StaffEndpoints` と同じ書き方）なので、別の患者の書き込みを待たせない。lessons「先に確かめてから更新する判定は、判定の前にロックで1件ずつにし、同時送信の試験を置く」に従う。鍵の医療機関と患者は SQL のパラメータで渡し、SQL の文字列を補間で組み立てない（CA2100。lessons「バックエンドとDB」）。実装の PR で確かめる。

## 4. データモデル（`patients` スキーマ）

`patients.md` 4節の決まりに従う：すべての表は医療機関で分け（`tenant_id uuid NOT NULL`、行単位のセキュリティ、`tenant-isolation.md` 4.2節）、一意制約と外部キーは `tenant_id` を先頭に含める。外部キーの動作は RESTRICT か NO ACTION。時刻は DB の `now()`。職員の列（`*_by`）は `StaffId` で、値は `ICurrentUser.StaffId` から取り、本文から取らない。

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `patients.insurance` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.insurance_version` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.insurance_verification` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.insurance_review_acknowledgement` | 確定版・保存期間あり | SELECT、INSERT |

性格を持つ表を足すので、関門のファイル `tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs` の変更と `gate-change-approved` が要る（`db-roles.md` 6.2節）。移行・権限の一覧と同じ PR で載せる（lessons「バックエンドとDB」）。

**共通の文字の決まり**：自由記述の項目（記号・番号・理由）は、前後の空白を除いて1文字以上。制御文字（Cc。理由の改行だけは許す）、書式の文字（Cf）、対になっていないサロゲートを拒む（`patients.md` 4.3節の「すべての文字の項目に共通の拒否」と同じ処理を使う）。

### 4.1 `patients.insurance`（件の同一性。1件1行、変えない）

| 列 | 型 | 制約 | アプリの型 |
| --- | --- | --- | --- |
| `id` | `uuid` | 主キー | `InsuranceId`（Patients の公開の型） |
| `tenant_id` | `uuid` | 非NULL | `TenantId` |
| `patient_id` | `uuid` | 非NULL。`(tenant_id, patient_id)` → `patients.patient (tenant_id, id)` | `PatientId` |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('medical','public_expense'))` | `InsuranceKind`（列挙） |
| `request_id` | `uuid` | 非NULL | `InsuranceRequestId`（モジュールの中の型。二重送信の識別子） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` | |
| `created_by` | `uuid` | 非NULL | `StaffId` |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, request_id)`（作成の二重送信。5.2節）、`UNIQUE (tenant_id, id, patient_id, kind)`（版の表の外部キーの先）、`UNIQUE (tenant_id, id, patient_id)`（確かめの記録の外部キーの先）。
- 索引：`(tenant_id, patient_id)`。
- 労災・自賠責・自費は入れない（REQ-207 の範囲は健康保険と公費。12節の1）。保険のない患者は件が0件で表す（「保険なし」の行は作らない）。

### 4.2 `patients.insurance_version`（件の版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`InsuranceVersionId`） |
| `tenant_id`・`patient_id` | `uuid` | 非NULL |
| `insurance_id` | `uuid` | 非NULL |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('medical','public_expense'))` |
| `version` | `integer` | 非NULL、`CHECK (version >= 1)` |
| `change_kind` | `text` | 非NULL、`CHECK (change_kind IN ('created','updated','retracted'))` |
| `status` | `text` | 非NULL、`CHECK (status IN ('active','retracted'))` |
| `prev_version` | `integer` | NULL可（版1だけ NULL） |
| `prev_status` | `text` | NULL可（版1だけ NULL） |
| `insurer_number` | `text` | 主保険の保険者番号。`CHECK (insurer_number ~ '^([0-9]{6}\|[0-9]{8})$')` |
| `insured_symbol` | `text` | 主保険の被保険者証の記号。NULL可（記号のない保険がある）、1〜40文字 |
| `insured_number` | `text` | 主保険の被保険者証の番号。1〜40文字 |
| `insured_branch` | `text` | 主保険の枝番。NULL可、`CHECK (insured_branch ~ '^[0-9]{2}$')` |
| `insured_relationship` | `text` | 主保険の本人・家族。`CHECK (insured_relationship IN ('insured','dependent'))` |
| `payer_number` | `text` | 公費負担者番号。`CHECK (payer_number ~ '^[0-9]{8}$')` |
| `recipient_number` | `text` | 公費受給者番号。NULL可（受給者番号のない公費がある）、`CHECK (recipient_number ~ '^[0-9]{7}$')` |
| `valid_from` | `date` | NULL可（有効期間の開始日） |
| `valid_to` | `date` | NULL可（有効期間の終了日。この日を含む） |
| `reason` | `text` | NULL可、1〜500文字 |
| `recorded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `recorded_by` | `uuid` | 非NULL（`StaffId`） |

- 外部キー：`(tenant_id, insurance_id, patient_id, kind)` → `patients.insurance (tenant_id, id, patient_id, kind)`。版の行の患者と種類は、件の同一性の行と必ず同じになる。
- 外部キー（前の版）：`(tenant_id, insurance_id, prev_version, prev_status)` → この表の `(tenant_id, insurance_id, version, status)`。
- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, insurance_id, version)`（同時の書き込みを止める）、`UNIQUE (tenant_id, insurance_id, version, status)`（上の外部キーの先）、`UNIQUE (tenant_id, id, patient_id, change_kind)`（4.4節の外部キーの先）。
- CHECK（前の版とのつながり。`patient-background.md` 4.2節と同じ）：`(version = 1) = (prev_version IS NULL)`、`(prev_version IS NULL) = (prev_status IS NULL)`、`(prev_version IS NULL OR prev_version = version - 1)`。
- CHECK（許す移り方）：`(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('updated','active','active'), ('retracted','retracted','active'))`。取り消した件の後には版を足せない。`coalesce` は、前の状態が NULL のときに `IN` が NULL になって CHECK を素通りするのを防ぐため（lessons「OR の片方の項が NULL」）。
- CHECK（種類ごとの列）。NULL を含む比べが素通りしないよう、`IS NULL`・`IS NOT NULL` だけで書く：
  - `kind <> 'medical' OR (insurer_number IS NOT NULL AND insured_number IS NOT NULL AND insured_relationship IS NOT NULL AND payer_number IS NULL AND recipient_number IS NULL)`
  - `kind <> 'public_expense' OR (payer_number IS NOT NULL AND insurer_number IS NULL AND insured_symbol IS NULL AND insured_number IS NULL AND insured_branch IS NULL AND insured_relationship IS NULL)`
- CHECK（期間）：`valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to`。
- CHECK（理由）：`(change_kind <> 'retracted' OR reason IS NOT NULL)`、`(change_kind <> 'created' OR reason IS NULL)`、`(reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500)`。直す（`updated`）ときの理由は任意（保険の変更は日常の手続きで、REQ-208 の2 のように理由を求める要求はない。打ち間違いの訂正は理由を書くよう画面が促す）。
- 取り消しの版も、内容を前の版から写して持つ（版の行だけで「何を取り消したか」が読める。#89 と同じ）。
- 今の版：件ごとに `version` の最も大きい行。「有効な件」は今の版の `status = 'active'` の件。
- 索引：`(tenant_id, patient_id)`。
- CHECK を書いたら、NULL になれる列を NULL にした行を一時表に当てて、拒まれることを確かめる（lessons。10.3節の DB の試験に入れる）。

**値の決まり（アプリが境界で確かめ、DB の CHECK は最後の守り）**：

| 項目 | 受け付けるもの | 保存の形 |
| --- | --- | --- |
| 保険者番号 | 全角数字を半角にし、空白・ハイフンを除いて6桁か8桁の数字 | 数字だけ |
| 記号・番号 | 前後の空白を除いて1〜40文字（記号は空なら NULL）。漢字・かな・英数字・記号を限らない（記号に漢字やかなを使う保険者がある）。共通の拒否（制御文字など）。NFKC の正規化はしない | 入力のまま（前後の空白を除く） |
| 枝番 | 全角数字を半角にして2桁の数字。空なら NULL | 2桁の数字 |
| 本人・家族 | `insured`・`dependent` のどれか | |
| 公費負担者番号 | 保険者番号と同じ整え方で8桁の数字 | 数字だけ |
| 公費受給者番号 | 同じ整え方で7桁の数字。空なら NULL | 数字だけ |
| 有効期間 | `YYYY-MM-DD`。暦にない日付は JSON の読み取りで拒む。開始 ≦ 終了。どちらも任意 | `date` |
| 理由 | 前後の空白を除いて1〜500文字。改行は許す | そのまま |

- 保険者番号・公費負担者番号の最後の1桁は検証番号とされる【推測】。検証番号の計算の規則は、実装の PR で公開資料（厚生労働省の通知など）を出典に確かめられたときだけ境界の検査に足す。確かめられなければ形（桁数）だけを確かめ、12節の2に残す（lessons「正しさが頼る外部の仕様は、出典と確認日を付ける」。誤った規則で実在の番号を拒むと記録できなくなる）。
- 有効期間の開始日・終了日に、今日との前後の制限は置かない（先の日付から使える受給者証、過去に切れた保険の記録があるため）。

### 4.3 `patients.insurance_verification`（確かめた日と方法。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`patient_id` | `uuid` | 非NULL |
| `insurance_id` | `uuid` | 非NULL。`(tenant_id, insurance_id, patient_id)` → `patients.insurance (tenant_id, id, patient_id)` |
| `verified_on` | `date` | 非NULL（確かめた日。医療機関の地域の日付） |
| `method` | `text` | 非NULL、`CHECK (method IN ('online_qualification','qualification_certificate','insurance_card','recipient_certificate','other'))` |
| `request_id` | `uuid` | 非NULL |
| `recorded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `recorded_by` | `uuid` | 非NULL（`StaffId`） |

- 方法の符号：`online_qualification`（電子資格確認。マイナ保険証などでオンライン資格確認の結果を見た）、`qualification_certificate`（資格確認書の提示）、`insurance_card`（被保険者証の提示）、`recipient_certificate`（公費の受給者証の提示）、`other`（その他）。REQ-207 の3 の「など」を、窓口で見る書類の種類で分けた【推測】。施設ごとに増やす設定にはしない（会計連携や監査で符号の意味が揃わなくなる）。
- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, request_id)`。
- 確かめた日が今日より後は拒む（境界。今日は `Asia/Tokyo`、`patients.md` 10節と同じ）。過去の日は許す（窓口で確かめ、記録を後でするため）。
- 取り消した件にも確かめを足せない（409 `insurance-retracted`）。取り消しの前に足した行は残る。
- 確かめの記録は訂正・取り消しを持たない（誤りなら正しい日で行を足す。最も新しい `verified_on` の行が「最後に確かめた日」。同じ日なら `recorded_at` の新しい行）。【推測】：確かめの記録は判断に使う内容でなく、誤りの害が小さい。取り消しを作ると版の表がもう1つ要る。
- 索引：`(tenant_id, insurance_id, verified_on DESC, recorded_at DESC)`。

### 4.4 `patients.insurance_review_acknowledgement`（保険の訂正の後の確かめ終わり。追記だけ）

`patients.correction_review_acknowledgement`（`patients.md` 4.5節）と同じ形を、保険の版に当てる。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`patient_id` | `uuid` | 非NULL |
| `insurance_version_id` | `uuid` | 非NULL |
| `change_kind` | `text` | 非NULL、`CHECK (change_kind IN ('updated','retracted'))` |
| `acknowledged_at` | `timestamptz` | 非NULL、既定 `now()` |
| `acknowledged_by` | `uuid` | 非NULL（`StaffId`） |

- 外部キー：`(tenant_id, insurance_version_id, patient_id, change_kind)` → `patients.insurance_version (tenant_id, id, patient_id, change_kind)`。直した・取り消した版にだけ付けられることを DB で守る。
- 一意：`UNIQUE (tenant_id, insurance_version_id)`（二重の確かめ終わりを止める）。
- 「確かめ待ち」：`change_kind IN ('updated','retracted')` の版のうち、この表に行のないもの。
- 新しく記録した件（`created`）は確かめ待ちに載せない。REQ-208 の5 は「保険を直したとき」で、新しい保険をレセコンにも入れたかは、組合せの対応（INS-2。対応のない有効な保険を一覧にする。9.3節）で分かる。【推測】：新規まで載せると、初診のたびに一覧が増え、本当に食い違いうる訂正が埋もれる。

### 4.5 専用の型（NFR-014 の2）

Patients の公開の型にする（M3-01・M3-12・INS-2 が使う）。どれも構築子と `TryParse` で 4.2節の値の決まりを確かめ、通らない値を作れない。JSON は文字列で読み書きする。

| 型 | 中身 |
| --- | --- |
| `InsuranceId`・`InsuranceVersionId` | `Guid`（空の GUID を拒む） |
| `InsuranceKind` | 列挙（`Medical`・`PublicExpense`） |
| `InsurerNumber` | 6桁か8桁の数字の文字列（数として扱わない。先頭の 0 を落とさない） |
| `PublicExpensePayerNumber` | 8桁の数字の文字列 |
| `PublicExpenseRecipientNumber` | 7桁の数字の文字列 |
| `InsuranceValidityPeriod` | 開始日・終了日（`DateOnly?` 2つ。開始 ≦ 終了を構築子で確かめる） |
| `InsuranceVerificationMethod` | 列挙（4.3節の5つ） |

保険者番号と公費負担者番号は、どちらも8桁になりうる数字で、取り違えて入れても形の検査では分からない。型を分けておけば、主保険の欄に公費負担者番号を渡す誤りがコンパイルで止まる。

## 5. API

`patients.md` 5節の共通の決まり（認証、判定の順、`PatientId` の形、見えない患者の 404 の固定の本文、ProblemDetails、知らない項目の 400、応答とログに入力の値を写さない、偽造リクエスト対策、患者情報を返す応答は監査のコミットの後だけ）をすべて当てる。

操作の権限（REQ-701 の「保険の記録」の行。`PermissionTable` に `insurance.record` として既にある）：書き込みは `insurance.record`（医事職員だけ）、読むのは `insurance.record.view`（医師・看護師・医事職員）。管理栄養士・管理者は読めない。

### 5.1 患者と対象の照らし（共通の【患者の照合】、NFR-027 の3）

`patient-background.md` 5.1節と同じ形にする。

- 書き込みの本文はすべて `patientId` を持つ（5.7節の確かめ終わりを除く。確かめ終わりは `patients.md` 5.7節と同じく本文なしで、パスの患者・件・版の組を照らして、合わなければ下の 404 にする。`patient-mismatch` にはならない）。パスの患者と違えば 409 `patient-mismatch`（何も書かない。拒んだことを、処方の `ContextMismatchAsync`（`PrescriptionsEndpoints.cs`）と同じ形で残す：業務の作業の単位を取り消し、拒否の記録（`IAuthorizationDenialLog`、符号 `insurance.patient_mismatch`）と、試みた操作の監査の種類（7.3節）を結果「拒否」（`AuditOutcome.Denied`）で書く。患者はパスの患者）。
- 件の ID を指す要求で、件がない、件がパスの患者のものでない：同じ 404（`NotFoundResults.NotFound()` の固定の本文）。版の ID（`expectedVersionId`、確かめ終わりの `versionId`）がその件の版でない：同じ 404。
- 判定の順：認証（401）→ 操作の権限（403）→ ID の形（400）→ 患者（404）→ 件・版（404）→ 入力（400）→ `patient-mismatch`（409）→ 二重送信の判定（200 か 409 `request-id-reused`）→ 版の照らし（409 `version-conflict`）→ 状態による可否（409）→ 二重の記録の確かめ（409 `insurance-duplicate`）→ 書き込み。

### 5.2 件の記録 `POST /api/patients/{patientId}/insurances`（`insurance.record`）

```json
{
  "patientId": "…",
  "requestId": "…（画面が入力を始めたときに作る uuid）",
  "kind": "medical",
  "insurerNumber": "06000003",
  "insuredSymbol": "カクウ１",
  "insuredNumber": "1234",
  "insuredBranch": "00",
  "insuredRelationship": "insured",
  "payerNumber": null,
  "recipientNumber": null,
  "validFrom": "2026-04-01",
  "validTo": null
}
```

1. 照らし（5.1節）と入力の検査。種類に合わない項目に値があれば 400（例：主保険の要求に `payerNumber`）。
2. 二重送信の判定（`patients.md` 5.1節の手順2、`patient-background.md` 6.1節と同じ決まり）：同じ `requestId` の件があれば、**同じ職員**（件の `created_by` が今の職員）・**同じ患者**・**同じ中身**のときだけ 200 と下の「書き込みの応答」（その件の今の版の ID・版の番号・状態）を返し、足さない（監査も足さない）。どれかが違えば 409 `request-id-reused`（本文に件の ID・番号を含めない）。
   - 「同じ中身」は、その件の種類と**版1（`created`）**の項目（保険者番号・記号・番号・枝番・本人家族の別・公費負担者番号・受給者番号・開始日・終了日）を、要求と一つずつ比べる。今の版とは比べない。`commit-outcome-unknown` の後に送り直すまでのあいだに別の職員がその件を直す・取り消すと、今の版と比べたのでは正しい送り直しが 409 になり、画面が `requestId` を作り直して同じ保険を2件にしてしまうため（#89 の PR #403 のレビュー R2 と同じ理由）。
   - 比べ方：NULL になれる項目（記号・枝番・本人家族の別・公費負担者番号・受給者番号・開始日・終了日）は、NULL どうしを同じ、NULL と値を違うとして比べる（SQL なら `IS NOT DISTINCT FROM`、C# なら専用の型の等価）。文字は、入力の検査で前後の空白を除いた後の値で比べる。
   - こうするのは、応答が届かなかった後に職員が番号の打ち間違いを直して同じ `requestId` で押し直したとき、直した値を黙って捨てて「記録できた」と見せないためである（書き込みの応答は番号を返さない（5.8節）ので、200 では食い違いに気づけない）。
3. 患者ごとの勧告ロックを取る（3.5節）。**ロックの下で、まず同じ `requestId` の件をもう一度探す**（同じ `requestId` の要求が同時に2つ届き、どちらも手順2を通った場合。先の要求がコミットしてロックを放した後なら、ここで見える）。あれば、トランザクションを取り消して手順2と同じ扱い（200 か 409 `request-id-reused`）にする。この確かめを二重の記録の確かめより先にするのは、後の要求が先の要求の件を「同じ番号の有効な件」と見て 409 `insurance-duplicate` を返さないためである（`patients.md` 5.1節の手順5と同じ形）。
4. 続けてロックの下で、同じ患者に、同じ種類で番号が同じ有効な件があれば 409 `insurance-duplicate`（本文は既存の件の `insuranceId` だけ。番号などは返さない）。比べる番号は、主保険なら（保険者番号・記号・番号・枝番）、公費なら（公費負担者番号・受給者番号）。NULL どうしは同じとして比べる（`IS NOT DISTINCT FROM`。`=` で比べると、記号のない保険や受給者番号のない公費を2回記録できてしまう）。記号の比べは前後の空白を除いた文字のまま（全角・半角は別の文字として比べる）【推測】。
5. 件と版1（`created`）を足し、監査ログに `patient.insurance_recorded`（対象は件）を積み、コミットして 201。
6. コミットで `UNIQUE (tenant_id, request_id)` の違反になったとき（手順3でも見えない時機の同時送信。勧告ロックは患者ごとなので、別の患者のパスで同じ `requestId` が同時に届いた場合など）は、500 `internal-error` にせず、新しいトランザクションで手順2と同じ扱いに読み替える（`patients.md` 5.1節の手順8、PR #380 で見つかった形）。

### 5.3 件を直す `POST /api/patients/{patientId}/insurances/{insuranceId}/versions`（`insurance.record`）

要求は直した後のすべての項目を送る（部分の更新にしない。`patients.md` 5.5節と同じ理由）。`kind` は送らない（変えられない）。

```json
{
  "patientId": "…",
  "expectedVersionId": "…（画面が読んだ今の版の versionId）",
  "insurerNumber": "06000003",
  "insuredSymbol": "カクウ１",
  "insuredNumber": "1235",
  "insuredBranch": "00",
  "insuredRelationship": "insured",
  "payerNumber": null,
  "recipientNumber": null,
  "validFrom": "2026-04-01",
  "validTo": "2026-11-30",
  "reason": "番号の打ち間違い"
}
```

1. 照らし（5.1節）と入力の検査。
2. 今の版を読む。取り消し済みなら 409 `insurance-retracted`。
3. 何も変わらない：`expectedVersionId` が今の版なら 200 と「書き込みの応答」（今の版）。版を足さない。
4. `expectedVersionId` が今の版でない：今の版が「`expectedVersionId` の次の版で、**同じ職員**が送られた中身と同じ中身で書いた `updated`」なら（二重送信。`patient-background.md` 6.2節と同じ決まり）200 と「書き込みの応答」（今の版）。それ以外は 409 `version-conflict`（本文は今の版の `versionId`・`version`・`changeKind`・`status`・`recordedAt`・`recordedBy` だけ）。
5. 番号を変えるときは、勧告ロックの下で 5.2節の手順3と同じ二重の確かめ（自分の件を除く）。
6. 今の版 + 1 の行（`updated`）を足す。一意制約の違反は 409 `version-conflict`。監査ログに `patient.insurance_updated`（対象は足した版）を積み、201。足した版は確かめ待ちに自動で載る。

### 5.4 件を取り消す `POST /api/patients/{patientId}/insurances/{insuranceId}/retraction`（`insurance.record`）

本文：`{ "patientId": "…", "expectedVersionId": "…", "reason": "別の患者に記録した" }`。

- 理由が空なら 400。取り消し済みで、**同じ職員が `expectedVersionId` の次の版として取り消していれば** 200 と「書き込みの応答」（その取り消しの版）を返す（二重送信。送り直しの要求が持つのは、取り消す前に画面が見ていた版なので、取り消しの版の ID とは比べない。`patient-background.md` 6.3節と同じ決まり）。それ以外の取り消し済みは 409 `insurance-retracted`。取り消し済みでなければ、版の照らしは 5.3節と同じ。
- 前の版の内容を写した版（`retracted`）を足し、監査ログに `patient.insurance_retracted` を積み、201。確かめ待ちに載る。
- 取り消しは「件を消す」ではない。件・版・確かめの記録はすべて残り、履歴（5.5節の `include=history`）で見られる。

### 5.5 確かめの記録 `POST /api/patients/{patientId}/insurances/{insuranceId}/verifications`（`insurance.record`）

本文：`{ "patientId": "…", "requestId": "…", "verifiedOn": "2026-12-10", "method": "online_qualification" }`。

- 照らし（5.1節）、入力（今日より後の日は 400）。
- 二重送信：同じ `requestId` の行があり、**同じ患者・同じ件・同じ確かめた日・同じ方法・同じ職員**（行の `recorded_by` が今の職員）なら 200（既存の行。足さない、監査も足さない）。どれかが違えば 409 `request-id-reused`（日や方法を直して押し直した値を黙って捨てないため。5.2節の手順2と同じ考え）。この判定は取り消し済みの判定より先にする（記録の後に別の職員が件を取り消しても、正しい送り直しは 200 にする）。
- 取り消し済みの件は 409 `insurance-retracted`。版の照らしはしない（3.3節）。
- 行を足し、監査ログに `patient.insurance_verified` を積み、201。コミットで `UNIQUE (tenant_id, request_id)` の違反になったとき（同じ `requestId` の同時送信）は、新しいトランザクションで上の二重送信の判定に読み替える。確かめの記録は二重の記録の確かめをしないので、勧告ロックは取らない。

### 5.6 読む `GET /api/patients/{patientId}/insurances?accessReason=<符号>&include=history`（`insurance.record.view`）

- 患者がいなければ 404。いれば、保険を読む前に `IPatientAccessAudit.OpenAsync(patientId, 受付があるか, accessReason, 対象 = patient_insurances)` を呼ぶ（`patient-background.md` 9節と同じ。理由が要る設定で理由がなければ 403 `access-reason-required`）。
- 応答 200：

```json
{
  "patientId": "…",
  "insurances": [
    {
      "insuranceId": "…",
      "kind": "medical",
      "currentVersion": {
        "versionId": "…", "version": 2, "changeKind": "updated", "status": "active",
        "insurerNumber": "06000003", "insuredSymbol": "カクウ１", "insuredNumber": "1235", "insuredBranch": "00",
        "insuredRelationship": "insured", "payerNumber": null, "recipientNumber": null,
        "validFrom": "2026-04-01", "validTo": "2026-11-30",
        "reason": "番号の打ち間違い",
        "recordedAt": "…", "recordedBy": { "staffId": "…", "displayName": "架空 事務一" },
        "reviewAcknowledgement": null
      },
      "lastVerification": { "verifiedOn": "2026-12-10", "method": "online_qualification", "recordedAt": "…", "recordedBy": { "staffId": "…", "displayName": "…" } },
      "history": null
    }
  ]
}
```

- `insurances` は、有効な件（今の版が `active`）を、主保険・公費の順、その中で記録した順に並べる。`include=history` のときは、取り消した件も含め、各件の `history` に版を新しい順（`changedFields` つき。版1は空）と確かめの記録をすべて返す。求めないときは `history: null` で、取り消した件は出さない。
- 期間の内外は返さない（どの日で判定するかは使う場面で決まる。受付の日での判定は M3-01 が `InsuranceValidity.On` で行う）。画面のこの一覧で「今日の時点で期間外」を見せたいときは、画面が医療機関の地域の今日で同じ規則（7.1節）を当てる。【推測】
- 件数は患者1人あたり多くないので、ページに分けない。

### 5.7 確かめ待ち（REQ-208 の5。`patients.md` 5.7節に足す）

- 一覧 `GET /api/patients/correction-reviews`：行の `kind` に `insurance` を足す。保険の行は、`insuranceId`、`versionId`、`version`、`changeKind`（`updated`・`retracted`）、`changedFields`、`recordedAt`、`recordedBy` と、患者の識別情報（今と同じ形）。保険の番号は返さない（見るときは 5.6節で開く。閲覧の記録が残る）。基本情報の行と合わせて古い順、合わせて最大200件で `truncated`。
- 件数 `GET /api/patients/correction-reviews/count`：保険の確かめ待ちの版も数える。
- 読む権限は今のまま `patient.register.view`。これを持つ職種（医師・医事職員、設定で看護師）は、REQ-701 の表で必ず `insurance.record.view` も持つので、保険の行を足しても、保険を見られない職員に出ることはない。この包含（`patient.register.view` を持ちうる職種 ⊆ `insurance.record.view` を持つ職種）を `PermissionTable` から確かめる試験を置き（10.1節）、表が変わってこの前提が崩れたら落ちるようにする。崩れたら、保険の行を `insurance.record.view` で絞る。
- 確かめ終わり `POST /api/patients/{patientId}/insurances/{insuranceId}/versions/{versionId}/review-acknowledgement`（`insurance.record`）：本文なし（`{}`）。
  - 患者・件・版がない、版がその件の版でない、件がパスの患者のものでない：404（同じ本文）。版が `created` なら 409 `review-not-required`。
  - すでに確かめ終わっている：200 と既存の記録。足したら監査ログに `patient.insurance_review_acknowledged` を積み、201。
  - 応答：`{ "versionId": "…", "acknowledgedAt": "…", "acknowledgedBy": { "staffId": "…", "displayName": "…" } }`。
- 医師は確かめ待ちを見られるが、確かめ終われない（`insurance.record` を持たない）。基本情報の確かめ終わりが `patient.register` を求めるのと同じく、書く権限で決める。

### 5.8 書き込みの応答と、患者情報を返す応答の一覧

- 書き込みの応答（200・201）：`{ "patientId": "…", "insuranceId": "…", "version": { "versionId": "…", "version": 2, "changeKind": "updated", "status": "active", "recordedAt": "…", "recordedBy": { … } } }`。確かめの記録は `{ "verificationId": "…", "recordedAt": "…" }`。保険の番号・期間は返さない（画面は 5.6節で読み直す）。
- 閲覧の記録（`OpenAsync`）を通らずに患者について分かることは、`version-conflict`（その件が変わったこと）、`insurance-duplicate`（同じ番号の有効な件があること。要求した職員が送った番号についてだけ）、`insurance-retracted`（その件が取り消されたこと）だけで、どれも書く権限（医事職員）のある職員に限る。lessons「ついでに今の状態を返す応答も数える」に当てて、この外に患者情報を返す書き込みの応答はない。

### 5.9 問題の種類（`type`）

| `type` | 状態 | どこで |
| --- | --- | --- |
| `urn:zero:problem:patient-mismatch`（既存） | 409 | 5.1 |
| `urn:zero:problem:version-conflict`（既存） | 409 | 5.3・5.4 |
| `urn:zero:problem:request-id-reused` | 409 | 5.2・5.5 |
| `urn:zero:problem:insurance-duplicate` | 409 | 5.2・5.3 |
| `urn:zero:problem:insurance-retracted` | 409 | 5.3・5.4・5.5 |
| `urn:zero:problem:review-not-required`（既存） | 409 | 5.7 |
| `urn:zero:problem:access-reason-required`（既存） | 403 | 5.6 |

## 6. 失敗したとき・誤って使われたときの扱い

### 6.1 一覧

| 場面 | 扱い |
| --- | --- |
| 権限がない（看護師が記録する、管理栄養士が読む） | 403。Access が拒否を記録する（REQ-701 の5） |
| 入力の誤り | 400。何も書かない |
| 別の患者の画面から書き込む（本文の患者とパスの患者が違う） | 409 `patient-mismatch`。何も書かず、拒んだことを監査に残す |
| パスの患者と件・版が食い違う（画面の誤りで別の患者のパスに件の ID を送る） | 404。別の患者の件は増えず、確かめ待ちも消えない |
| 別の医療機関の患者・件を指す | 404（存在しないときと同じ本文。REQ-703 の2） |
| 二人の職員が同じ件を同時に直す | 版の一意制約で後の要求が 409 `version-conflict`。前の版は消えない |
| 二人の職員が同じ患者に同じ保険を同時に記録する | 患者ごとの勧告ロックで1件ずつになり、後の要求が 409 `insurance-duplicate` |
| 記録の二度押し・送り直し | 同じ職員・同じ患者・同じ中身（版1と比べる）なら同じ `requestId` で 200。件は1つ。同時に届いても、ロックの下で `requestId` を確かめ直すので `insurance-duplicate` にならない（5.2節） |
| 応答が届かなかった後に、入力を直して同じ `requestId` で押し直す | 409 `request-id-reused`。直す前の値が残っていることを黙って 200 にしない（5.2・5.5節） |
| 取り消しの応答が届かず、同じ要求を送り直す | 同じ職員が `expectedVersionId` の次の版として取り消していれば 200（5.4節） |
| 監査ログに書けない | 業務の書き込みも残らない。503・500（ADR-0012） |
| ロックの待ちが長い | `lock_timeout`（5秒）で 503 `temporarily-unavailable`。`requestId` で二重にならない |

ログ：操作の種類・相関ID・問題の種類だけを出す。患者ID、保険者番号、記号・番号、受給者番号、理由を出さない（被保険者の記号・番号は、健康保険法の告知要求の制限の対象でもある【推測】）。

### 6.2 危険事象（`hazards.md` に足すもの。実装の PR で足す）

| ID（案） | 起こりうること | 害 | 対策 | 試験（実装で名前を確定する） |
| --- | --- | --- | --- | --- |
| HZ-013 | 別の患者を開いたまま（または2つのタブで）保険を記録・直す・取り消す | 別の人の保険で請求・処方箋が出る。他人の被保険者番号が別の患者の記録に入る（個人情報の漏れ） | 本文の `patientId` とパスの照らし（409）、件・版の ID とパスの照らし（404）、件と版の複合の外部キー、取り消しで跡を残す（5.1・4.2節）。画面は患者の切り替えの共通の仕組み（#224、HZ-006・007） | `Issue90_HZ013_別の患者の本文で保険を記録すると409で何も書かない` ほか 10.2節の (c) |
| HZ-014 | 保険を直した・取り消したのに、レセコンの保険を直し忘れる | 請求の誤り・返戻。資格のない保険で受診させる | 確かめ待ちの一覧（REQ-208 の5。5.7節）。対応づけた後の保険の変化を対応の側で「古い」と見せる（INS-2。9.3節） | `Issue90_REQ208_5_保険を直すと確かめ待ちに載り確かめ終えると消える` |
| HZ-1xx（M3-01 で番号を取る） | 受付で別の患者の保険を選ぶ | HZ-013 と同じ | `IPatientInsuranceDirectory` が患者と組でしか引けない（7.1節）。受付の患者と保険の患者の照らし（M3-01） | M3-01 で書く。#90 では「まだ確かめていないこと」に M3-01 と書く |

HZ-013・014 は患者の識別の領域（HZ-001〜099）の続きの番号にした。

書き出し・取り込みの既存の危険事象にも、保険の4つの表を結び付ける（実装の PR で `hazards.md` の各項の「確かめている試験」に 10.5節の試験の名前を書き入れる）：

- HZ-301（取り込みで別の患者に結び付く）：件・版・確かめ・確かめ終わりの患者の組は複合の外部キー（4節）で止まる。10.5節の往復の試験と、別の患者の件を指す版を細工した書き出しが拒まれる試験。
- HZ-302（他の医療機関が混ざる）：4つの表を医療機関の書き出しの範囲（8.1節）に足し、分離の試験（10.4節）と往復の試験に含める。
- HZ-303（時点で権限のない職員が記録者になる）：8.2節の (B) の `role.not_held_at_time`。時点の職種がない職員の版を細工した書き出しが拒まれる試験（10.5節）。

M3-01（#530）への申し送り（危険事象の候補。M3-01 で番号を取る）：

- 上の表の HZ-1xx（受付で別の患者の保険を選ぶ）。
- 期間外・期間が分からない保険を、期間内と見て受け付ける（REQ-207 の2）。害は、資格のない保険で受け付けて窓口の負担が誤り、請求が返戻になること。対策は `InsuranceValidity.On`（7.1節）の `NotYetValid`・`Expired` を受付の候補で見せ、`Unspecified` をどう見せるかを M3-01 で決めること。実装の時点でほかのチケットが番号を使っていたら、空いている次の番号にする。

## 7. モジュールの公開する型とメソッド

### 7.1 Patients が公開するもの（このチケットで作る）

`IPatientInsuranceDirectory`（読み取りだけ。行単位のセキュリティにより別の医療機関のものは「ない」。監査の記録を積まない。患者情報を画面に出すモジュールが、自分の操作として `IPatientAccessAudit` を呼ぶ。`patients.md` 7.1節と同じ決まり）：

- `Task<IReadOnlyList<PatientInsurance>> ListActiveAsync(PatientId patient, CancellationToken ct)`：有効な件の今の版と、最後の確かめ。M3-01 の候補。
- `Task<PatientInsurance?> GetAsync(PatientId patient, InsuranceId insurance, CancellationToken ct)`：件がその患者のものでなければ `null`（取り消した件も返し、状態で分かる）。
- `Task<PatientInsuranceVersion?> GetVersionAsync(PatientId patient, InsuranceVersionId version, CancellationToken ct)`：版の行の ID で引く。その患者の版でなければ `null`。M3-01 が受付に選んだ時点の版を持ち、M3-12 が処方箋に載せた版を読み、INS-2 が対応づけた版を照らすため。
- `Task<IReadOnlyDictionary<InsuranceVersionId, InsuranceVersionCheck>> CheckVersionsAsync(PatientId patient, IReadOnlyCollection<InsuranceVersionId> versions, CancellationToken ct)`：版ごとに「その患者の版か」「件の種類」「今の版か」「件が取り消し済みか」をまとめて返す。INS-2 の対応づけ・送信の前の確かめと、取り込みの (A) の確かめ（8節）に使う。

**件の ID だけ・版の ID だけで引くメソッドを作らない。** どのメソッドも `PatientId` と組で受け、組が合わなければ「ない」と同じに返す。呼ぶ側が受付の患者を渡せば、別の患者の保険の ID が送られても見つからず、共通の【患者の照合】が型の上で抜けにくくなる（HZ-1xx の対策。M3-01 が受付の患者を渡す試験を置く）。

`IPatientInsuranceVerificationRecorder`（書き込み。3.3節。M3-01 が使うかを決める）：

- `Task<InsuranceVerificationResult> RecordAsync(PatientId patient, InsuranceId insurance, DateOnly verifiedOn, InsuranceVerificationMethod method, Guid requestId, CancellationToken ct)`：5.5節と同じ確かめ（患者と件の組、取り消し済み、日付、二重送信）と同じ監査（`patient.insurance_verified`）。呼ぶ側の作業の単位（トランザクション）に乗る。**操作の権限を確かめない**。呼ぶ側のエンドポイントが確かめる（`patients.md` 7.1節の `IPatientRegistrar` と同じ決まり）。M3-01 で使うなら、受付のエンドポイントの権限（`appointment.manage`）に加えて `insurance.record` も求めることを既定とし、`insurance.record` を持たない職種（看護師）が受付の操作から確かめを書けないことを試験で確かめる。この申し送りは #530 のコメント（https://github.com/taiki510/ZERO/issues/530#issuecomment-7573578981）に書いた（12節の4）。

公開の型：`InsuranceId`・`InsuranceVersionId`・`InsuranceKind`・`InsurerNumber`・`PublicExpensePayerNumber`・`PublicExpenseRecipientNumber`・`InsuranceValidityPeriod`・`InsuranceVerificationMethod`（4.5節）、`PatientInsurance`（件の ID、患者、種類、今の版、最後の確かめ）、`PatientInsuranceVersion`（版の行のすべての項目。番号は専用の型）、`InsuranceVersionCheck`。

期間の内外の判定 `InsuranceValidity.On(InsuranceValidityPeriod period, DateOnly date)`：`Within`（期間内）、`NotYetValid`（開始日より前）、`Expired`（終了日より後）、`Unspecified`（開始日・終了日とも記録がない）を返す。開始日だけ・終了日だけのときは、ある方だけで判定する。M3-01 の「期間外」は `NotYetValid` と `Expired` で出す（`Unspecified` を期間外と見せるかは M3-01 で決める）。判定の規則を受付・処方箋・画面で別々に書かないために、規則をここに1つだけ置く。画面（TypeScript）には同じ規則を写し、同じ表の試験（境界の日：開始日ちょうど・終了日ちょうど・その前後）を両方に置く。

### 7.2 他のモジュールに足すもの

- Access：足さない（`insurance.record`・`insurance.record.view` と `PermissionTable` の行は既にある）。
- Audit：操作の種類（7.3節）と、対象の種類（`AuditTargetType`。今の型は `PatientDemographicsVersion`・`BackgroundEntry` などを1つずつ定義している）を4つ足す。`audit-integrity-chain.md` 12.3節の一覧も直す。
  - `PatientInsurances`（`patient_insurances`）：5.6節の閲覧の対象（患者の保険の一覧。ID は患者。`PatientMedicalBackground` と同じ形）
  - `Insurance`（`insurance`）：件
  - `InsuranceVersion`（`insurance_version`）：版
  - `InsuranceVerification`（`insurance_verification`）：確かめの記録

### 7.3 監査ログ（REQ-704、NFR-016）

足す操作の種類（`AuditAction`、すべて `audit` の連鎖。患者IDは必須で、書いた行・読んだ行の患者から取る。要求のパスの値をそのまま入れない）：

| 符号 | 対象 | いつ |
| --- | --- | --- |
| `patient.insurance_recorded` | `insurance`（足した件） | 5.2 |
| `patient.insurance_updated` | `insurance_version`（足した版） | 5.3 |
| `patient.insurance_retracted` | `insurance_version`（足した版） | 5.4 |
| `patient.insurance_verified` | `insurance_verification`（足した行） | 5.5、`IPatientInsuranceVerificationRecorder` |
| `patient.insurance_review_acknowledged` | `insurance_version` | 5.7 |
| 既存の `patient.viewed`・`patient.viewed_without_appointment` | 対象の種類 `patient_insurances` | 5.6（`include` の有無によらず1回の要求で1件） |

- 監査ログに入れるのは種類・患者ID・対象のIDだけ。保険者番号・記号・番号・受給者番号・理由は入れない（REQ-704 の2）。中身は Patients の表にあり、対象のIDから辿れる。
- `patient-mismatch` は、上の種類を結果「拒否」で1件書く（5.1節）。このときだけは、書いた行・読んだ行がないので、患者IDに**パスの患者**を入れる（上の「パスの値をそのまま入れない」の例外）。パスの患者は、判定の順（5.1節）で実在を確かめた後なので、ない患者のIDが監査に入ることはない。失敗（400）は記録しない。権限の拒否（403）は Access が記録する。

## 8. 書き出し・取り込み（`tenant-export.md`）

### 8.1 範囲

4つの表を範囲に足す（`excluded` に置かない）。保険は受付（M3-01）・処方箋・会計連携が読む業務のデータで、移った先で欠ければ受付で保険を選べず、記録し直しになる。

| 表 | 扱い |
| --- | --- |
| `patients.insurance` | 書き出す |
| `patients.insurance_version` | 書き出す。今の版は作り直さない（版の表だけが正本。今の版は照会で決まる） |
| `patients.insurance_verification` | 書き出す |
| `patients.insurance_review_acknowledgement` | 書き出す |

形の版を1つ上げる（今の `PortableFolderReader.CurrentVersion` は 7。実装の時点の値の次）。前の版の書き出しを取り込むときは、4つの表は0行として読む（`tenant-export.md` 5.4節の版の決まり）。`tenant-export.md` に 16節「保険を範囲に足す」を足し、4.2節の表に行を足す（実装の PR で書く）。

#612 で実装した：形の版13で、保険の4表と、それを指す組合せ番号の対応の3表（9.5節）を一緒に範囲に足した。項目の種類・取り込みの確かめの符号・古い版の知らせは `tenant-export.md` 19節（16節は病名に使われていたので19節にした）。

### 8.2 取り込みで確かめること

- (A) モジュールをまたぐ参照：なし（4つの表の患者・件・版の組は Patients の中の複合の外部キーで DB が確かめる）。職員の列（`created_by`・`recorded_by`・`acknowledged_by`）は Access で実在を確かめる（今と同じ）。
- (B) 通常の書き込みのアプリの判断で、DB の制約にないもの（`tenant-export.md` 3.3節の (B) の一覧に足す）：

| 判断 | 取り込みで |
| --- | --- |
| 件の記録・直す・取り消す・確かめ・確かめ終わりは、その時点で `insurance.record` を持つ職員 | 確かめる（`role.not_held_at_time`） |
| 版は件ごとに1から欠けずに続く | 確かめる（DB の前の版の外部キーと CHECK でも止まる。規則の符号 `patients.insurance_version_sequence_broken`） |
| 同じ患者に同じ番号の有効な件は1つ | 確かめない。ロックの下の判断で、元の DB にも同時の書き込みの残りはありえない。もしあれば値として比べる（`tenant-export.md` 7.1節の (1)） |
| 確かめた日は、記録した日時に時計のずれの幅（10分。#1634、`tenant-import-retry.md` 7.2節）を足した時刻の日（`Asia/Tokyo`）以前 | 確かめる（`patients.insurance_verified_on_after_recorded`） |
| 値の形（保険者番号など） | 専用の型に読むときに確かめる（`value.invalid`） |

### 8.3 比べる項目

`tenant-export.md` 7節の比べ方に、4つの表のすべての列を足す。元の DB の作り方（7.3節）に、主保険2件（1件は直した版と確かめ終わりつき）・公費1件・取り消した件1件・確かめの記録を持つ架空の患者を足す。

### 8.4 架空の値の作り方（受入条件「実在しない架空の値だけ」）

- 保険者番号・公費負担者番号は、都道府県に当たる3〜4桁目を `00` にする（都道府県の番号は 01〜47 で、`00` の番号は実在しない）【推測：番号の構成は 法別番号2桁・都道府県番号2桁・保険者別番号3桁・検証番号1桁。国保の6桁は都道府県番号から始まるので、先頭2桁を `00` にする】。例：`06000003`、`54000004`、`000001`。
- 記号は「カクウ」を含め、番号は4桁までにする。受給者番号は `0000001` からの連番。
- 検証番号の規則を実装したときは、例の最後の桁をその規則で合うように作る（試験の工場に作る関数を置き、手で書いた値を散らばらせない）。
- 開発の初期データと通しの試験も同じ工場を使う。

## 9. レセコンの組合せ番号との対応（INS-2 で作る。REQ-207 の4）

3.4節で会計連携に置くと決めた。ここでは表と口の形の骨組みまでを書き、細部（列の制約の全部、付け替えの規則、模擬の相手の口）は INS-2 の設計で決める。INS-2 の設計は、この節を `billing-link-m3.md` か新しい節に写して足す形でよい。

### 9.1 表（`billing_link` スキーマ）

`billing_link.insurance_combination_link`（対応の記録。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`patient_id` | `uuid` | 非NULL |
| `patient_link_id` | `uuid` | 非NULL。`(tenant_id, patient_link_id, patient_id)` → `billing_link.patient_link`（そのレセコンの患者番号の対応が、同じ患者のものであることを DB で守る） |
| `combination_number` | `text` | 非NULL、`CHECK (combination_number ~ '^[0-9]{4}$')`【推測：ORCA の保険組合せ番号は4桁の数字。INS-2 で模擬の相手と公開の仕様で確かめる】 |
| `verification` | `text` | `not_verified`（職員がレセコンの画面を見て入れた）・`matched`（レセコンから受け取った内容と照らした。M4） |
| `recorded_at`・`recorded_by` | | |

`billing_link.insurance_combination_member`（組の中身。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`link_id`・`patient_id` | `uuid` | `(tenant_id, link_id, patient_id)` → 上の表 |
| `position` | `smallint` | `CHECK (position BETWEEN 0 AND 4)`。0 が主保険、1〜4 が公費【推測：ORCA の組合せは主保険1つと公費4つまで】 |
| `insurance_id`・`insurance_version_id` | `uuid` | Patients の件と、対応づけたときに見ていた版。他のスキーマへの外部キーは張らない（ADR-0016 の職員の列と同じ）。書くときに `CheckVersionsAsync` で確かめる |

- 主キー `(tenant_id, link_id, position)`、`UNIQUE (tenant_id, link_id, insurance_id)`。主保険のない組（公費だけ）を許すかは INS-2 で決める。
- 対応を外す記録は別の表に追記する（`identity_link_removal` と同じ形）。同じ患者の同じ組合せ番号の有効な対応は1つ（勧告ロックの下で確かめる）。

### 9.2 書くときの確かめ（共通の【患者の照合】）

- 本文の `patientId` と、レセコンの患者番号の対応（`patient_link_current`）の患者が同じ。
- 組の各版について `IPatientInsuranceDirectory.CheckVersionsAsync(patientId, …)`：その患者の版である、今の版である、件が取り消されていない、位置0は主保険・位置1〜4は公費。どれかが違えば拒んで何も書かない。

### 9.3 古くなった対応

- 対応の後に、組の中の件に新しい版ができた（直した・取り消した）とき、その対応は「保険が変わった：レセコンと照らして対応づけ直す」と分かる状態として読む（対応の表は変えない。読むときに `CheckVersionsAsync` の「今の版か」で決める）。
- 来院の送信に組合せ番号を載せるとき（`billing-link-m3.md` 11節の2）は、古くなった対応・対応のない保険では送らずに職員に知らせる（REQ-501 の5）。
- 有効な保険のうち、どの対応にも入っていない件を一覧にできる（新しい保険をレセコンに入れたかの確かめ。4.4節の注）。

### 9.4 番号の受け取り方

- INS-2 では、職員がレセコンの画面で見た番号を入れる（`not_verified`）。患者番号の対応（`billing-link.md` 5.3節）と同じ始め方。
- レセコンから組合せの一覧を受け取る口（`IReceiptSystemAdapter` に足す。ORCA の患者の照会 `patientgetv2`・`patientlst6v2`。`orca-weborca-api.md` 2.3節）と、受け取った内容と ZERO の保険の照らし（`matched`）は、ORCA との実接続（M4）で作る。模擬の相手に足すかは INS-2 で決める。→ 設計した：`docs/specs/orca-adapter.md` 8.1（患者の照会の応答で受け取る。`patientlst6v2` は使わない）

### 9.5 INS-2（#611）で決めた細部

9.1〜9.4節の骨組みに、実装で次を足した。PR #616 の受入テストが推した API の形をそのまま採った。

- 表：9.1節の2表に加えて、`billing_link.insurance_combination_link` に `replaces_link_id`（付け替えた前の対応。同じ患者・同じ番号の行だけを指せる外部キー、`UNIQUE (tenant_id, replaces_link_id)` で1つの対応を付け替えるのは1回）を足した。外した記録は `billing_link.insurance_combination_link_removal`（`link_id` が主キー、理由 1〜200文字）。3表とも追記だけ（`zero_app` は SELECT・INSERT）、行単位のセキュリティ、外部キーは ON DELETE RESTRICT。患者番号の対応との外部キーのため、`billing_link.patient_link` に `UNIQUE (tenant_id, id, patient_id)` を足した。
- 有効な対応：付け替えられておらず、外されていない対応。同じ患者・同じ番号の有効な対応は1つ（患者ごとの勧告ロックの下で確かめる）。
- 口（権限は患者番号の対応と同じ。書くのは `billing.operate`、読むのは `billing.operate.view`）：
  - `GET /api/patients/{patientId}/insurance-combination-links`：有効な対応の一覧 `{items:[{linkId, combinationNumber, state, verification, replacesLinkId, recordedAt, recordedBy, members:[{position, insuranceId, insuranceVersionId, state}]}]}`。組の各件の `state` は `current`・`updated`・`retracted`、対応の `state` は全部が `current` なら `current`、そうでなければ `stale`（9.3節）。
  - `POST` 同じパス：本文 `{patientId, combinationNumber, members:[{position, insuranceId, insuranceVersionId}]}`。同じ番号の有効な対応があり中身が同じなら何も足さずに 200（二重送信）、違えば前の対応を指して付け替え 201。判定の順は 404（パスの患者）→ 400（入力）→ 409 `patient-mismatch`（監査に拒否を残す）→ ロック → 409 `patient-link-missing`（患者番号の対応がない）→ 404（その患者の件・版でない）・409 `insurance-retracted`・`insurance-version-stale`・`insurance-kind-position-mismatch` → 書き込み。
  - `POST …/{linkId}/removal`：本文 `{patientId, reason}`。外すと 201、既に外されていれば 200 で何も足さない。付け替えられた対応は 409 `combination-link-replaced`。
  - `GET /api/billing/insurance-link-reviews`：確かめ待ちの一覧 `{items:[{patientId, insuranceId, reason}], count}`。`reason` は `link-stale`（有効な対応の中の件が、対応づけた版より後に直された・取り消された）か `not-linked`（レセコンの患者番号の対応がある患者の、取り消されていない件が、どの有効な対応にも入っていない）。患者番号の対応のない患者の件は出さない（先に患者番号を対応づける。`billing-link.md` 6.5節）。番号・氏名は返さない。
- 組の中身：1〜5件。位置 0 は主保険、1〜4 は公費で、公費は 1 から詰める。主保険のない組（公費だけ。生活保護の単独など）は許す。位置・件・版の重なりは 400。組合せ番号は半角の数字4桁で、全角・空白・改行つきは整えずに 400。
- Patients の公開の口に `IPatientInsuranceDirectory.ListHeadsAsync(patients)` を足した（指定した患者の、取り消した件を含むすべての件の今の版の頭。番号などの中身は返さない。確かめ待ちの一覧のため）。
- 監査：`billing_link.insurance_combination_linked`・`_removed`（対象 `insurance_combination_link`）、`billing_link.insurance_combination_patient_mismatch`（結果「拒否」、患者はパスの患者）。組合せ番号・保険の番号・理由は入れない。
- 書き出し・取り込み：3表は、#611 の時点では範囲の外（指す先の保険の4表が範囲の外のため）に置き、#612 で保険の4表と一緒に範囲に足した（`tenant-export.md` 19節）。
- 来院の送信に組合せ番号を載せること（9.3節の2つ目、REQ-501 の5）と、レセコンから受け取る口（9.4節の2つ目）は、この PR では作らない。模擬の相手にも、組合せの一覧を返す口は足さない（受け取る口を作る M4 で、口と一緒に足す）。

## 10. どう確かめるか

試験の名前に `Issue90` と要求の番号（`REQ207_1` など）を入れ、どの受入条件を確かめるかが分かるようにする（`[Trait("Req", "REQ-207-1")]` も付ける）。

### 10.1 単体の試験（DBなし）

- 専用の型（4.5節）：桁数・全角の整え方・空白とハイフンの除き方・先頭の 0 を落とさない・改行つきの値を拒む（`\z`。lessons）。
- `InsuranceValidity.On`：開始日ちょうど・終了日ちょうど・その前後の日・開始日だけ・終了日だけ・どちらもない（REQ-207 の2 の材料。M3-01 でも使う）。
- 権限の包含（5.7節）：`PermissionTable` で `patient.register.view` を持ちうる職種（○・△・閲）が、すべて `insurance.record.view` を持つ。

### 10.2 API の試験（実DB、`tests/Zero.Api.Tests/Patients/Insurance/`）

- (a) 受入条件ごと：
  - REQ-207 の1：1人の患者に主保険2件・公費2件を記録でき、それぞれに有効期間（開始日・終了日、片方だけ、なし）を持てる。開始日 > 終了日は 400。
  - REQ-207 の3：確かめを2回記録すると、5.6節の `lastVerification` が新しい日と方法になる。今日より後の日は 400。取り消した件には 409。
  - REQ-207 の4：Patients の表・API・公開の型に組合せ番号の項目がない（モデルを読む試験。INS-2 が会計連携の側を確かめる）。
  - REQ-207 の5：直すと版が増え、前の版の内容・職員・日時が `include=history` で読める。取り消しも版として残り、取り消した件は有効な一覧から消え、履歴には残る。
  - REQ-208 の5：直した版・取り消した版は確かめ待ちの一覧と件数に `kind: insurance` で出て、確かめ終えると消える。新しく記録した件は出ない。医師は一覧を読めるが確かめ終われない（403）。
- (b) 版と二重送信：
  - `version-conflict`（古い `expectedVersionId`）、直すの二重送信の 200（同じ職員・同じ中身。別の職員なら 409）、同時に直す2つの要求で片方だけ 201。
  - 記録：同じ `requestId`・同じ中身を続けて2回送ると件が1つで2回目が 200。**中身（保険者番号など1項目）を変えて同じ `requestId` を送ると 409 `request-id-reused` で、件も版も増えない**。別の職員・別の患者で同じ `requestId` は 409。1回目の後に別の職員がその件を直してから、同じ `requestId`・同じ中身を送ると 200 で件が増えない（版1と比べる）。
  - **同じ `requestId`・同じ中身を同時に2つ送ると、両方が同じ件を受け取り（201 と 200）、`insurance-duplicate` にならない**（ロックの下の `requestId` の確かめ直しを外す変異で落ちることを PR で確かめる）。
  - 取り消し：**取り消しの要求（取り消す前の版を `expectedVersionId` に持つ）を2回送ると、2回目が 200 で取り消しの版が1つ**。別の職員が同じ版から取り消した後に送ると 409 `insurance-retracted`。
  - 確かめの記録：同じ `requestId`・同じ日・同じ方法を2回で行が1つ。**日か方法を変えて同じ `requestId` を送ると 409 `request-id-reused` で、確かめの行が増えない**。
- (c) 患者の照合（HZ-013）：本文の `patientId` がパスと違う記録・直す・取り消す・確かめで 409 で何も書かず（確かめ終わりは本文がないので 404 の場合だけ。5.1節）、監査に拒んだ記録が残る。別の患者の件の ID をパスの患者で直す・取り消す・確かめる・確かめ終わると 404 で、どちらの患者の版も増えない。別の件の版の ID を `expectedVersionId` に送ると 404。
- (d) 二重の記録：同じ番号の有効な件があると 409。記号のない主保険・受給者番号のない公費でも、同じ番号を2回記録すると 409（NULL どうしを同じとして比べる。5.2節の手順4）。取り消した件と同じ番号は記録できる。同じ患者に同じ保険を同時に2つ送ると片方だけ 201（勧告ロックの試験。ロックを外す変異で落ちることを PR で確かめる）。別の患者なら同じ番号でも記録できる（家族は別の患者で同じ記号・番号・別の枝番になりうる）。
- (e) 権限（REQ-701）：看護師・医師の書き込みは 403、管理栄養士・管理者の読みは 403。拒否が記録される。
- (f) 監査：書き込みごとに 7.3節の種類が1件。読むと `OpenAsync` の閲覧が1件（対象の種類 `patient_insurances`。7.3節）。監査ログに番号・理由が入らない。応答・失敗の本文・ログに番号を写さない。
- (g) 公開の読みの口：`GetAsync`・`GetVersionAsync`・`CheckVersionsAsync` に別の患者の件・版を渡すと「ない」。

### 10.3 DB の試験

- `zero_app` で4つの表に UPDATE・DELETE ができない（関門の規則）。
- CHECK：種類に合わない列の組（主保険に公費負担者番号、公費に記号）、NULL になれる列を NULL にした行（`prev_status` が NULL で `updated`、など）、取り消した版の後の版、版の番号の飛び、件と違う種類・患者の版、`created` の版への確かめ終わり、を拒む。
- 分離：別の医療機関の設定で行が見えない。

### 10.4 分離の試験（`tenant-isolation.md` 7.4節）

別の医療機関の利用者から、5節のすべての口（読む・記録・直す・取り消す・確かめ・確かめ終わり・確かめ待ちの一覧と件数）で、この医療機関の保険が「ない」と同じ応答になり、何も書かれない（REQ-703、NFR-015 の1）。公開の読みの口も同じ。

### 10.5 書き出し・取り込み

8.3節の元の DB で書き出し → 空の DB に取り込み → 4つの表の全列が一致。(B) の規則ごとに細工した書き出し（時点の職種がない職員の版、版の飛び、記録した日より後の確かめた日）が拒まれる。

### 10.6 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- 開発用の DB と画面で、架空の患者に主保険と公費を記録し、1件を直し、1件を取り消し、確かめを記録し、確かめ待ちの一覧に載って確かめ終えると消えるところまでを通す（画面が 13節で決まった後。画面のない段階では API を curl で）。
- 2つのタブで別の患者（P1・P2）を開き、P1 を表示している古いタブから保険を記録して、P1 にだけ入り、P2 の保険が1件も変わらないことを見る。開いている患者はタブごとに持ち（HZ-008）、パスと本文の患者はどちらもそのタブの患者から取るので、ここでは 409 にならない（409 `patient-mismatch` はパスと本文の患者がずれたときだけ。10.2節の (c) で確かめる）。
- アプリのログ・監査ログに保険者番号・記号・番号が出ていないことを grep で確かめる。
- 架空の2万人に1〜3件の保険を入れて、5.6節の読みと確かめ待ちの件数が目安（200ms）に収まるかを測る（`patients.md` 9.5節と同じ目安）。

## 11. チケットの分け方の案（PM へ）

| 案 | 目的 | 受入条件の要点 | 依存 | リスク | 触るモジュール |
| --- | --- | --- | --- | --- | --- |
| #90（今のチケット） | 保険の記録（4〜8・10節） | REQ-207 の1・3・5、REQ-208 の5（保険）、公開の読みの口（7.1節）、書き出しの範囲（8節）、HZ-013・014 と M3-01 の危険の行、【患者の照合】。REQ-207 の4 は「Patients が組合せ番号を作らない・持たない」まで | #87（済み） | A | Patients、Audit（種類を足す）、画面 |
| INS-2（新しく作る） | レセコンの保険の組合せ番号との対応（9節） | REQ-207 の4（対応づけて持つ）、REQ-501 の5 の保険の分（対応のない・古い保険では送らない。送信に組合せ番号を載せる時点で）、9.2節の照合、9.3節の古くなった対応の表示、書き出しの範囲（`billing_link` の範囲に2〜3表を足す） | #90、M3-13（会計連携に触る順） | A | BillingLink、画面 |

- #90 の受入条件の3つ目（「…レセコンの保険の組合せ番号との対応（REQ-207 の4）…まで」）を、上の表のとおり INS-2 に移すことを勧める。理由は 3.4節（会計連携に触る順、送信に組合せ番号を使うのは後）。PM が #90 に残すと決めた場合は、#90 の中で Patients の PR を先に、会計連携の PR を M3-13 の取り込みの後に出す。
- M3-01（#530）は、この設計の 7.1節の口を使い、受付の側に `encounter_insurance_selection`（`visit-flow.md` 10.2節）を足す。選んだ保険は件の ID と、そのとき見ていた版の ID（`InsuranceVersionId`）の両方を持つことを勧める（後で保険を直しても、受付のときにどの内容で受けたかが読める。REQ-208 の3 と同じ考え）。

## 12. 未決事項

1. 労災・自賠責・自費、高齢受給者証・限度額適用認定証（負担の区分に関わる証）を記録するか。REQ-207 の範囲の外で、負担の計算はレセコン（ADR-0006）。要るとわかったら、`kind` を足すか別の表にするかを決める（`kind` の CHECK を広げるだけで件・版の形は変わらない）。
2. 保険者番号・公費負担者番号の検証番号の規則（4.2節）。実装の PR で公開資料で確かめられなければ、`researcher` の調査に回す。
3. 被保険者の記号・番号を画面でどこまで出すか（伏せ字にするか）。告知要求の制限は、事業者が求めることを制限するもので、医療機関の窓口での確認と記録は対象の外と考える【推測】。画面の設計（13節）で決める。 → 13.3節で決めた：伏せ字にしない。番号を出すのは閲覧の記録が残る読み（5.6節）で開いたところだけにし、確かめ待ちの一覧・帯2・知らせ・ログには出さない。
4. M3-01 で受付の資格確認から確かめの記録（4.3節）を足すときの権限（3.3節・7.1節）。M3-01 が `appointment.manage` だけで記録できるようにするなら、8.2節の (B) の「確かめは、その時点で `insurance.record` を持つ職員」の規則も合わせて直す（直さないと、看護師が受付で残した確かめを含む書き出しが取り込みで `role.not_held_at_time` として拒まれる）。M3-01（#530）に申し送った（https://github.com/taiki510/ZERO/issues/530#issuecomment-7573578981）：既定は `appointment.manage` と `insurance.record` の両方を求め、`insurance.record` を持たない職種で確かめの行が増えない試験を置く。`appointment.manage` だけにするなら、REQ-701 の表と 8.2節の (B) を同時に直す判断になる。 → #530 で決めた（`docs/specs/reception-insurance.md` 3.5節）：受付の資格確認は `appointment.manage`（と `insurance.record.view`）で書け、この口は職員が `insurance.record` も持つときだけ呼ぶ。REQ-701 の表と 8.2節の (B) は変えない。
5. FHIR（JP-CLINS の R1012「被保険者の識別子」、Coverage の書き出し）は、この設計では作らない（`fhir-interchange.md` 2節で #90 が受け持つとされた項目）。版の表に要る項目（保険者番号・記号・番号・枝番、公費負担者番号・受給者番号）はそろっているので、FHIR の書き出しを作るチケットで変換だけを足す。`fhir-interchange.md` の受け持ちの行を、そのチケットに移すよう PM に知らせる。
6. 保険医療機関コードを医療機関の設定に持つか（`fhir-interchange.md` 3.4節）。この設計では持たない（患者の保険ではなく医療機関の情報で、処方箋の様式（M3-12）か FHIR の OID の形のときに要る）。→ #541 で決めた（`prescription-slips.md` 3.10・5.7、ADR-0056 の決定4）：Access の `access.facility_profile_version` に、名称・所在地・電話番号・都道府県番号・医療機関コード（7桁）を版で持つ。

## 13. 画面と操作の流れ

画面設計担当（ux-designer）が書いた。構造・データ・API は 4〜7節を正とし、この節は API の形を変えない（足りない口は 13.12 の「5節への要望」）。ここで決めるのは**約束を作る部分**：どの患者のどの件への操作かを決めて見せる仕組み、保険の名前の書き方、状態の見せ方、記録・訂正・取消・資格確認・確かめ終わりの操作と確かめの重さ、409 と結果が分からないときの流れ、確かめ待ちの一覧の保険の行。並びの細部・余白・欄の幅は開発担当の試作に任せ、画面の確認（実装の後）で直す（`design-and-verification.md` 2.1）。共通の決まりは `ui-guidelines.md`（UI-x-y）、`ui-writing.md`（UW-x-y）、`visual-design.md`（VD-x-y）。形は `patient-background.md` 13節（アレルギー・既往歴の件の版）にそろえ、違うところだけを理由つきで書く。

見本：`design/mocks/insurance.html`（画面Cの節）、`design/mocks/insurance-dialogs.html`（訂正・取消・食い違いの確かめのダイアログと、画面Gの保険の行）。値・氏名・番号はすべて架空（8.4節の作り方）。

### 13.1 利用場面と画面の大きさ

- 使う人：医事職員（受付の窓口。患者が目の前にいて、資格確認書・保険証・受給者証を手に持っている）。医師・看護師は見るだけ（公費の有無など。REQ-701：閲）。管理栄養士・管理者は読めない（5節）。
- 場面：初診・保険が変わった患者の受付（1日に数件）【推測】、月初めや受給者証の更新での資格確認（受付のたび）、打ち間違い・資格喪失に気づいたときの訂正（週に数件）【推測】、レセコンとの食い違いの確かめ（訂正のあと）。
- 端末：据え置きの PC、1366×768 を最小・1920×1080 を主（P-02・P-03）。窓口が混む時間に、カードを見ながら番号を打つ（P-07）。
- 受付ごとの保険の選択と資格確認（M3-01、`reception-insurance.md`）は、受付一覧（R1）から開く［保険と資格確認］の対話で行う。この節は**患者の保険そのもの**（記録・訂正・取消・その保険を確かめた日）を扱う。2つは同じ言葉（「資格確認」「主保険」「公費」）と同じ保険の名前の書き方（13.3）を使う。

### 13.2 置き場所と移り方（体験の設計のどこに当たるか）

`experience-design.md` 5.4 の画面C（患者の基本情報）の区画「C.保険・資格確認」に置く（F-医事-2、F-医事-1 の初診）。器の位置・幅（1366 では2列目の左、1920 では3列目）は変えない。新しい画面は作らない。

| 記号 | 置き場所 | 中身 | 使い手 |
| --- | --- | --- | --- |
| 節I | 画面Cの「C.保険・資格確認」 | 主保険・公費の件、期間と本日の内外、最後の資格確認、訂正あり、レセコンとの確かめ待ち、取り消した保険のうち確かめ待ちのもの、操作、履歴 | 医事職員（書く）、医師・看護師（見るだけ） |
| 入力の段 I1 | 節Iの中（押したボタンの位置に開く） | 記録・訂正の入力、資格確認の入力 | 医事職員 |
| K-I2〜I4 | 確かめのダイアログ | 訂正・取消・食い違いを確かめた記録 | 医事職員 |
| 画面Cの知らせ | 見出しの行の直下（あるときだけ。5.4 の「知らせ」） | 「保険の訂正・取消があります（N件）…」と［保険・資格確認の節に移る］ | `insurance.record.view` を持つ職種 |
| 画面Gの保険の行 | `patients-ui.md` 4.9 の一覧 | 13.9 | 医事職員・医師（設定で看護師） |

```
画面C ─ 節I ─［主保険を記録する］／［公費を記録する］─▶ 入力の段I1（種類は押したボタンで決まる）─［記録する］─▶ 節I（読み直し）
      │     ─［資格確認を記録する］─▶ 件の中の小さな入力（日・方法）─［記録する］─▶ 節I
      │     ─［直す］─▶ 件の中の入力の段I1 ─［訂正を確かめる］─▶ K-I2（前→後）─［訂正する］─▶ 節I
      │     ─［取り消す］─▶ K-I3（内容・理由）─［取り消す］─▶ 節I
      │     ─［食い違いを確かめたと記録する］─▶ K-I4 ─［記録する］─▶ 節I と行き先の列の件数を読み直す
      └ 知らせ ─［保険・資格確認の節に移る］（Enter）─▶ 節Iの見出しにフォーカス
画面G ─ 保険の行の患者ID ─▶ 画面C を開き、節Iの、その版の「レセコンとの確かめ待ち」の行にフォーカス
```

### 13.3 保険の名前の書き方（全画面で1つ）

同じ保険者番号の別の保険（家族・別の記号）や、同じ負担者番号の別の受給者証を見分けるため（NFR-027、HZ-013・HZ-145）、保険を指すところは、どこでも次の1つの書き方にする。今の受付の対話の `insuranceLabel`（`web/src/reception/insuranceApi.ts`）と同じ中身で、節I・ダイアログ・受付の対話が同じ関数を使う（画面ごとに書かない。UI-4-2・UW-1-3）。

- 主保険：「主保険　保険者番号 000001・記号 カクウ１・番号 1235・枝番 00・本人」。記号・枝番・本人家族の記録がない項目は書かない。
- 公費：「公費　負担者番号 54000004・受給者番号 0000001」。受給者番号の記録がなければ「受給者番号なし」と書く（書かないと、受給者番号のある別の受給者証と同じに見える）。
- 期間：「期間 2026/04/01〜2026/11/30」。片方だけなら「期間 2026/04/01〜（終了日の記録なし）」「期間 （開始日の記録なし）〜2026/11/30」、どちらもなければ「期間の記録なし」。
- 番号・日付は等幅の数字（VD-3-1。番号を資格確認書と1字ずつ見比べるため）。
- **伏せ字にしない**（12節の3への答え）。被保険者の記号・番号は、窓口で資格確認書と見比べ、レセコンに同じ値を入れるための情報で、伏せると見比べと書き写しを誤る。告知要求の制限は事業者が求めることの制限で、医療機関が窓口で確かめて記録することは対象の外と考える【推測】。そのかわり、番号を出すのは、閲覧の記録が残る5.6節の読みで開いた節I・ダイアログ・受付の対話だけにし、確かめ待ちの一覧・帯2・知らせ・ログには出さない（5.7節。一覧は番号を返さない）。
- 取り消した件・古い版を指すときも、種類と番号を出す（#736 の「取り消された保険の行に種類と番号」）。

### 13.4 節I（保険・資格確認）

見本 `design/mocks/insurance.html`。

```
保険・資格確認（10:02 時点）                                             [履歴を表示]
主保険（1件）                                                          [主保険を記録する]
 ┌ [主保険] 保険者番号 000001・記号 カクウ１・番号 1235・枝番 00・本人
 │ 期間 2026/04/01〜（終了日の記録なし）　本日：[期間内]
 │ 資格確認：2026/12/10 電子資格確認（架空 事務子）
 │ [訂正あり（第2版）] 2026/12/15 09:58 架空 事務子　理由：番号の打ち間違い
 │ ┃レセコンとの確かめ待ち：第2版の訂正（番号：1234 → 1235）  [食い違いを確かめたと記録する]
 └ [資格確認を記録する] [直す]                                            （間）[取り消す]
公費（1件）                                                            [公費を記録する]
 ┌ [公費] 負担者番号 54000004・受給者番号 0000001
 │ 期間 2026/04/01〜2026/11/30　本日：[期間外（終了日の後）]
 │ 資格確認：記録なし
 └ [資格確認を記録する] [直す]                                            （間）[取り消す]
取り消した保険（レセコンとの確かめ待ち 1件）      ← 確かめ待ちの版（訂正・取消）が残る取り消した件があるときだけ
 ┌ [取消] [主保険] 保険者番号 06000003・記号 カクウ２・番号 0042・家族
 │ 取消：2026/12/15 09:50 架空 事務子　理由：別の患者の保険を記録した
 └ ┃レセコンとの確かめ待ち：取消  [食い違いを確かめたと記録する]
```

- **読み方**：節Iは、画面Cを開いたとき・書いた後・［読み直す］のときに、5.6節を**いつも `include=history` で**1回読む（閲覧の記録は `include` によらず1回。7.3節）。取り消した件の確かめ待ちと、件ごとのまだ確かめていない訂正の版（今の版より前のものを含む）は、履歴がないと分からないため。患者・開く理由は、画面Cを開いた回（`PatientRef`）の値を使う（K1 と同じ。`patient-background.md` 13.6）。
- 見出しに「（HH:MM 時点）」を出す（UW-4-6）。画面Cの見出しに患者の氏名と患者IDがあるので、節の見出しには重ねない（入力の段とダイアログの見出しには出す。13.6）。
- **主保険・公費の小見出しを、件がなくても必ず出す**。件がないときは「主保険の記録はありません。」「公費の記録はありません。」（UW-3-3）。保険のない患者は件0件で表す（4.1節）ので、「なし（確認済み）」の状態は作らない。読み込めなかったときと同じ見た目にしない（UI-6-10）。
- **件の中身**（有効な件。今の版）：1行目に種類のラベルと保険の名前（13.3）、2行目に期間と「本日：」の判定、3行目に最後の資格確認、あれば4行目に「訂正あり（第N版）」と記録した職員・日時・理由、その下に「レセコンとの確かめ待ち」の行。
- **本日の判定**：医療機関の地域の今日（`Asia/Tokyo`）で、7.1節の規則を写した関数（今の `validityOn`）を当て、「期間内」「期間外（開始日の前）」「期間外（終了日の後）」「期間の記録なし」を文字で出す（受付の対話の `validityLabels` と同じ言葉）。期間外は注意の印（VD-5-4 の `caution`。赤にしない。安全の印ではないため）、ほかは枠だけの文字。並べ替え・記録・直すを止めない（期間外の保険の記録・期間の訂正は正当な操作）。これは事務の期間の比べで、診療上の判断ではない（ADR-0007 に当たらない）。
- **最後の資格確認**：「資格確認：2026/12/10 電子資格確認（架空 事務子）」。確かめた日は応答の `verifiedOn` をそのまま出す（端末の時間帯で作らない。UW-4-2）。記録がなければ「資格確認：記録なし」。古さで色や印を付けない（閾値を持たない。受付ごとの資格確認は M3-01 の受付の印が受け持つ）。
- **状態のラベル**（UI-4-1・4-2）：版が2以上で今の版が `updated` なら「訂正あり（第N版）」（`ui-guidelines.md` 4節の表。直すが資格喪失の終了日の記入でも、記録としては訂正なので同じラベルにする。K1 の［直す］→「訂正あり」と同じ）。取り消した件は「取消」と取り消した職員・日時・理由（4節の表。打ち消し線を使わない）。
- **レセコンとの確かめ待ち**（REQ-208 の5、HZ-014）：履歴の版のうち `changeKind` が `updated`・`retracted` で `reviewAcknowledgement` が `null` のものを、件の中に1版1行で出す。「レセコンとの確かめ待ち：第2版の訂正（番号：1234 → 1235）」、取消なら「レセコンとの確かめ待ち：取消」。変わった項目は `changedFields` を 13.8 の項目名にし、前の版の値 → その版の値で出す（#736 の「違う項目の出し方」と同じ形）。左に太い注意の線を付け、文字の見出し「レセコンとの確かめ待ち」で見分ける（色だけにしない）。1つの件に2版以上あれば古い順に並べ、それぞれに操作を置く（1版ずつ記録する。`patients-ui.md` 4.9 と同じ）。
- **取り消した保険**：確かめ待ちの版（訂正・取消のどちらでも）が1つ以上ある取り消した件だけを、小見出し「取り消した保険（レセコンとの確かめ待ち N件）」の下に出す（N は確かめ待ちの版の数。画面Cの知らせと同じ数え方。灰の地と「取消」のラベル。UI-4-5）。件の中には、その件の確かめ待ちの版を、有効な件と同じ形で古い順に1版1行で出す（取消の前の訂正の版が確かめ待ちなら、「第2版の訂正（…）」の行と「取消」の行が並ぶ）。どの順に確かめ終えてもよく、その件の確かめ待ちの版が全部なくなったら消え、［履歴を表示］の中にだけ残る。取消の版だけを先に確かめ終えても、前の訂正の版が残る間は出し続ける（出す条件を取消の版だけで決めると、前の訂正の版が確かめ待ちのまま節Iから消え、画面Gの行と画面Cの知らせだけが残って、どこからも確かめ終われなくなるため。サーバーは取り消した件の訂正の版の確かめ終わりも受け付ける。5.7節）。取り消した件を既定で全部出さないのは、有効な保険の一覧に無効な件が混ざり、受付で選ぶ保険と取り違えるため。
- **操作**（`insurance.record` があるときだけ。医師・看護師には出さない。許可はサーバー）：件ごとに［資格確認を記録する］［直す］と、間を空けて［取り消す］（UI-2-6。直すつもりで取り消さない）。小見出しの右に［主保険を記録する］［公費を記録する］。確かめ待ちの行に［食い違いを確かめたと記録する］。
- **画面Cの知らせ**：確かめ待ちの版が1つ以上あるとき、見出しの行の直下に注意の知らせ「保険の訂正・取消があります（N件）：レセコンの保険との食い違いを確かめてください。」と［保険・資格確認の節に移る］（基本情報の訂正の知らせ（`patients-ui.md` 4.5 の2）と並べる。1366 で節Iがスクロールの先にあるため）。医師にも出す（確かめ待ちの一覧を見られる職種なので。操作は出さない）。登録の照らし合わせの段の間は、確かめを記録できないので、「保険の訂正・取消があります（N件）。」だけにする（`patients-ui.md` 4.3。#1510）。
- **履歴**（REQ-207 の5）：［履歴を表示］で、件ごとに版を新しい順に出す（読み直さない。既に `include=history` で読んでいる）。版の行は「第2版　訂正（番号）　2026/12/15 09:58 架空 事務子　理由：…」、前の版に「訂正済み（第2版に置き換え）」、取消は「取消」、版1は「記録」。各版の中身は保険の名前（13.3）で全部出す。確かめ終わりは「レセコンとの確かめ：2026/12/15 10:10 架空 事務子」。資格確認の記録は件ごとに新しい順に「2026/12/10 電子資格確認（架空 事務子 2026/12/10 09:31 記録）」。取り消した件（確かめ終えたものも）は履歴の中で「取消」の件として出す。

### 13.5 記録する・資格確認を記録する（入力の段 I1）

見本 `design/mocks/insurance.html` の「公費を記録する」。

- ［主保険を記録する］［公費を記録する］で、その小見出しの下に入力の段を開く。見出しは「公費を記録する：架空 春子（患者ID 0000101）」（UI-3-7）。種類は押したボタンで決まり、段の中で選び直させない（種類は直せない（5.3節）ので、選び間違いの入口を作らない。K1 の分類と同じ）。開いている間は、同じ種類の記録のボタンを押せなくし「入力中」と添える（段を2つ開かない）。
- 欄（入れる前から形を欄の下に書く。UI-6-4）：

| 種類 | 欄 | 必須 | 欄の下の文 |
| --- | --- | --- | --- |
| 主保険 | 保険者番号 | 必須 | 6桁か8桁の数字 |
| 主保険 | 記号 | 任意 | 証に記号がなければ空 |
| 主保険 | 番号 | 必須 | ― |
| 主保険 | 枝番 | 任意 | 2桁の数字（証になければ空） |
| 主保険 | 本人・家族 | 必須 | 選ぶ欄（2つ）。**初めはどちらも選ばない**（既定で「本人」にすると、家族の証をそのまま本人で記録する） |
| 公費 | 公費負担者番号 | 必須 | 8桁の数字 |
| 公費 | 受給者番号 | 任意 | 7桁の数字（ないときは空） |
| 両方 | 開始日・終了日 | 任意 | 例：2026/12/01（UW-4-7。文字の欄。ブラウザの日付の部品を使わない） |

- 全角の数字・空白・ハイフンはサーバーが整える（4.2節）ので、画面で拒まない。画面で確かめるのは、空の必須の欄・桁数・日付の形・開始日 ≦ 終了日だけで、誤りは欄のすぐ下に「保険者番号は6桁か8桁の数字で入れてください（例：06000003）。」の型で出す（UW-3-2）。サーバーの 400 も同じ型にして欄の下に出す。
- **あわせて資格確認を記録する**：段の下に「あわせて資格確認を記録する」のチェック（**初めは外す**）と、確かめた日（今日を入れておく。変えられる）・方法（5つ。**初めはどれも選ばない**）。チェックを入れて方法を選ばないと［記録する］を押せず、「方法を選ぶと［記録する］を押せます。」と出す（UI-5-7）。カードを手にして記録する初診では、記録と資格確認がたいてい同じ場面なので、2つの操作に分けると手数が倍になる（P-07）。チェックを既定で入れないのは、カードを見ずに打ち直した記録を「確かめた」にしないため。
  - 送り方：5.2節の記録が 201・200 になった後に、返った `insuranceId` で 5.5節を送る（2つの要求。1つにまとめる口は作らない）。後の要求が失敗したら、記録はできているので「保険を記録しました（10:02）。資格確認は記録できませんでした。その保険の［資格確認を記録する］で記録してください。」と出し、記録の入力は閉じる（入力した日・方法は、その件の資格確認の入力に入れて開いておく）。
- ［記録する］は軽い操作とみなし、確かめのダイアログを出さない（13.7）。送ったら段の入力を変えられなくし、ボタンを「記録しています…」にする（UI-5-6）。201・200 で段を閉じ、節Iを読み直し、足した件に「記録しました（10:02）」を残す（UI-4-7。次の読み直しまで）。
- `requestId`：段を開くたびに作る。結果が分からないときの送り直し（13.10）では同じ値を使う。400・409 `insurance-duplicate` の後に入力を直して送り直すときも同じ値でよい（何も書かれていないため）。
- **資格確認を記録する**（件ごと）：件の中に小さな入力（確かめた日（今日を入れておく）・方法（初めはどれも選ばない）・［記録する］・［やめる］）を開く。軽い操作（追記だけ、内容を変えない。4.3節）で、確かめのダイアログを出さない。今日より後の日は欄の下に「確かめた日は今日より前の日で入れてください。」と出し、送らない。記録したら「資格確認：…」の行が新しくなり「記録しました（10:03）」を残す。`requestId` は入力を開くたびに作る。

### 13.6 どの患者のどの件への操作か（HZ-013、UI-3-7・3-8）

- 入力の段・ダイアログの見出しには、必ず対象の患者の氏名と患者IDを出す（ダイアログは UW-3-4 の「対象の患者」の枠）。
- 書き込みのパスの患者と本文の `patientId` は、節Iを読んだ回（画面Cを開いた回の `PatientRef`）から取り、送る時点の「今開いている患者」から取り直さない。件の ID・`expectedVersionId`・確かめ終わりの `versionId` は、ボタンを押した件・版の行が持つ値から取る（画面が別の件の ID を組み立てない）。
- 保存していない入力（入力の段・資格確認の小さな入力・ダイアログ）があるまま別の患者を開こうとしたら、UI-3-8 の知らせを出す。切り替えたら入力は捨て、新しい患者に引き継がない。
- 読みと書き込みの応答は、要求を出した回が今の回と同じときだけ当てる。違えば捨てる（遅れて届いた前の患者の保険を出さない。HZ-006・007）。読みの応答の `patientId` が要求の患者と違えば捨てて「保険を読み込めませんでした」にする。
- 409 `patient-mismatch`：「この画面は、開いている患者と合いません。記録していません。患者を開き直してください。」（エラー）。入力を読むだけにして残し（選んで写せる）、患者を推し量って送り直す操作は置かない。
- 404（件・版がない、その患者のものでない）：「対象の保険が見つかりませんでした。記録していません。最新の内容を読み直しました。」と出して節Iを読み直す。入力は残す。理由を推し量って書かない（5.1節）。
- **HZ-013 の残りの危険（2つのタブで別の患者を開いて古いタブから書く）**：開いている患者はタブごとに持ち（HZ-008。サーバーは「開いている患者」を持たず、タブどうしを合わせる仕組みもない）、パスと本文の患者はどちらもそのタブの `PatientRef` から取る。そのため、P1 を表示している古いタブから送ると、P1 に 201 で書かれ、409 にはならない。2つのタブで守ることは「書き込みが、そのタブに表示している患者にだけ入る」ことと「そのことが見出しで分かる」ことで、次の2つを分けて確かめる。
  1. **2つのタブ**：タブ1で P1、タブ2で P2 を開き、タブ1から記録・直す・取り消す・資格確認を送る。P1 にだけ書かれ、P2 の保険（件・版・確かめの行）が1件も変わらない。入力の段とダイアログの見出しに P1 の氏名と患者IDが出る（UI-3-7）。（10.6節の2を画面で通す）
  2. **409 `patient-mismatch` の文と入力が残ること**：2つのタブでは起きないので、画面の試験でパスと本文の患者をずらして送るか（応答を差し替えるのでなく、要求の本文の `patientId` を書き換えて実際のサーバーに送る）、通し試験で同じことをして、上の文が出て何も書かれず、入力が読むだけで残ることを確かめる。
  `hazards.md` の HZ-013 の「まだ確かめていないこと」は、この2つの試験の名前（例：`Issue90_HZ013_2つのタブで古いタブから書くと表示中の患者にだけ入り別の患者は変わらない`、`Issue90_HZ013_本文の患者がずれると409の文が出て入力が残る`）で閉じる。409 を出すために応答を差し替えた試験だけで閉じない（中身を確かめない試験への根拠のすり替えになる）。

### 13.7 確かめの重さ（ui-guidelines 5節の当てはめ）

| 操作 | 段 | 確かめ方 | 理由 |
| --- | --- | --- | --- |
| 件の記録 | 軽い（とみなす） | なし。入力の段の見出しに患者と種類、記録の後に件と「記録しました」を残す | 新しい件は確かめ待ちに載らない（4.4節）が、誤りは訂正・取消で直せて履歴が残り、組合せの対応（INS-2）で入れ忘れが分かる。初診で主保険と公費を続けて入れるので、毎回ダイアログを出すと重い確かめが読まれなくなる（P-07）。K1 の件の作成と同じ扱い |
| 資格確認の記録 | 軽い | なし | 追記だけで内容を変えない。誤りは正しい日で足し直せる（4.3節） |
| 件の訂正 | 重い | K-I2：患者、前 → 後の全項目（変わった項目に「変更」の文字）、理由。［訂正する］ | 請求と処方箋に使う番号が変わる。前と後を並べ、カードと見比べる場面を作る |
| 件の取消 | 重い | K-I3：患者、件の全体（13.3）、理由（必須）。［取り消す］ | 元に戻せない（5.4節）。取り違えた件を取り消すと、正しい保険が無くなる |
| 食い違いを確かめたと記録する | 重い（とみなす） | K-I4：患者、その版の訂正の前 → 後（取消なら取り消した件の全体）、版の内容の全体。［記録する］ | 一覧から消え、以後だれも気づけない（`patients-ui.md` 4.9 と同じ形・同じ言葉） |
| 履歴を表示 | 軽い | なし | 読むだけ |

- 確かめのダイアログの共通の約束は `patient-background.md` 13.8 と同じ：最初のフォーカスは［やめる］（UI-5-4）、実行のボタンは操作の名前（UW-2-2）、理由が空なら押せず「理由を入れると［取り消す］を押せます。」（UI-5-7・UW-3-4）、送信中は「訂正しています…」「取り消しています…」「記録しています…」（UW-2-6）、Esc で閉じて入力の段に戻る。同じ流れで確かめを2回重ねない（UI-5-8）。

### 13.8 直す・取り消す・食い違いを確かめる

見本 `design/mocks/insurance-dialogs.html` の1〜3。

- **直す**：［直す］で、その件の中に入力の段を開き、今の版の値を入れておく。見出しは「主保険を直す：架空 春子（患者ID 0000101）」。種類は文字で出すだけで変えられず、「種類は変えられません。種類を誤ったときは取り消して、正しい種類で記録し直してください。」を欄の近くに置く（5.3節。409 を画面で起こさない）。欄は 13.5 と同じに、**理由**（任意、複数行）を足し、欄の下に「番号の打ち間違いを直すときは、理由を書いてください。」（4.2節の「画面が促す」）。資格を失った（終了日が分かった）ときは、取消でなく終了日を入れて直す（欄の下の文の例にも書く）。
  - 何も変えていないと［訂正を確かめる］を押せず、「変えた項目がありません。」と出す（5.3節の手順3の 200 を画面で起こさない）。
  - ［訂正を確かめる］→ K-I2。表は項目・前（第N版）・後・「変更」の4列で、全項目を出す（変わらない項目も、前後を見比べるため）。変わった項目は後の値を太字にし「変更」の文字を付ける（色だけにしない）。文は「次の内容で主保険を訂正します。前の内容は履歴に残ります。訂正すると、レセコンとの確かめ待ちに載ります。」。表の「前（第N版）」と、本文の `expectedVersionId` は、**同じ1つの版**（入力の基にした版）にする。ふつうは段を開いたときの今の版で、409 `version-conflict` の後は読み直した新しい今の版に替える（13.10）。「何も変えていないと押せない」の比べも同じ版とする。
- **取り消す**：［取り消す］→ K-I3。件の全体（13.3）と、記録した職員・日時・版、最後の資格確認を出す。文は「次の保険を取り消します。取り消した保険は元に戻せません（履歴には残ります）。取り消すと、レセコンとの確かめ待ちに載ります。」。画面Cの「本日」に今日の受付があるときだけ、「本日の受付（10:00）があります。この保険を受付で選んでいるときは、取り消した後に受付の［保険と資格確認］で選び直してください。」を添える（受付の選択が取り消された件を指すと、受付の対話で選び直しが要る。HZ-145。選んでいるかどうかはこの画面で読まないので、受付があるときに一律に出す【推測：取り消しは日に数件で、文が読まれなくなるほど多くない】）。理由の欄の下に例「別の患者の保険を記録した／同じ保険を二重に記録した」と、「資格を失ったときは［直す］で終了日を入れます」を書く（取消と終了日の記入の取り違えを減らす）。
  - 【#90（PR #879）の実装は、この添え書きを作っていない（#882）】画面Cは、この患者の本日の受付を読んでいないため（今日の受付の一覧 `GET /api/encounters` は全患者の分で、患者で絞る口はなく、画面Cでは使っていない。添え書きに要るのは受付の有無と時刻だけで、どの保険を選んだかは要らない）。害と今の守り、いつ作るかは `hazards.md` の HZ-145。作る続きのチケットの受入条件の案（analyst。#879 の PR 本文の案を元にし、PR #883 の臨床安全レビューの推奨1・2を足した。設計の側で「作らない」を受け入れるかは architect・ux-designer の判断）：
    - 前提：画面Cが、この患者の本日の受付の有無と時刻を読める。今の一覧を使うか、患者で絞った受付の読みを足すかは、続きの設計で architect が決める（その日の全患者の受付を画面Cに読み込まない、という必要最小限の点を含めて）。権限は受付を読める職種に限る（今の権限の表では、保険を記録・取り消せる職種は受付も読めるので、取り消せる職員に添え書きが出ない場合は今は起きない）。
    - [ ] 本日の受付がある患者の K-I3 に、上の添え書きが、受付の時刻つきで出る。
    - [ ] 同じ患者に本日の受付が2件以上あるとき（同じ日の受付は確かめのうえで作れる）、受付の時刻をすべて出す（例：「本日の受付（09:10、14:30）があります。…」）。
    - [ ] 「本日」は医療機関の今日の日付で決め、サーバーの今日と同じにする。端末の時計に頼らない（HZ-144 と同じ考え）。
    - [ ] 受付の有無は、画面Cを開いたときでなく K-I3 を開くときに読む（画面Cを開いたままの間に作られた受付でも、添え書きが漏れない）。
    - [ ] 本日の受付がない患者には出ない。受付が取り消し済み・会計済みのときの扱いは、続きの設計で決める【推測：取り消した受付は請求・処方箋に使われないので出さず、会計済みの受付は、送った後の直しが要りうるので出す、が今は妥当と考える。決めるのは続きの設計】。
    - [ ] 受付の読みが失敗・読み込み中のときは、「本日の受付があるか確かめられませんでした」を添え、取消の操作は止めない（黙って添え書きなしにしない）。
    - [ ] 別の患者の受付を出さない（HZ-013）。患者を開き替えた回の古い応答は捨てる。
    - [ ] 画面の試験：受付あり（1件・2件）・なし・読みの失敗の場面で、K-I3 の文を確かめる。画面Cを開いた後に受付が作られた場面で、K-I3 を開くと添え書きが出ることも確かめる。
    - [ ] 作った試験の名前を `hazards.md` の HZ-145 の「確かめている試験」に結び付け、「まだ確かめていないこと（#882）」の項を閉じる。
- **食い違いを確かめたと記録する**：K-I4。見出し・ボタンは基本情報の確かめ（`patients-ui.md` 4.9、今の `AckDialog`）と同じ「食い違いを確かめたと記録する」「記録する」（UW-1-3）。文は「レセコンの保険が次の内容に合っていることを確かめた、と記録します。記録すると、確かめ待ちの一覧から消えます。」。訂正の版なら「主保険の訂正（第2版）　日時 職員　理由」と変わった項目の前 → 後、その版の内容の全体。取消の版なら「主保険の取消」と取り消した件の全体と理由。送るのはその版の `versionId`（版の番号では送らない）。応答 201 なら「確かめを記録しました（10:10）。」、200 なら `acknowledgedBy.staffId` を自分と比べ「この訂正は、架空 事務子が先に確かめを記録しています（2026/12/15 10:08）。」か「あなたが先に確かめを記録しています（…）。」（UI-6-7）。どちらも節Iと行き先の列の件数を読み直す。409 `review-not-required` は画面からは起きない（記録の版にボタンを置かない）。起きたら読み直す。

項目名（`changedFields` の符号と画面の言葉。表にない符号は「不明な項目（符号）」と出し、隠さない）：

| 符号 | 画面の言葉 | 符号 | 画面の言葉 |
| --- | --- | --- | --- |
| `insurerNumber` | 保険者番号 | `payerNumber` | 公費負担者番号 |
| `insuredSymbol` | 記号 | `recipientNumber` | 受給者番号 |
| `insuredNumber` | 番号 | `validFrom` | 開始日 |
| `insuredBranch` | 枝番 | `validTo` | 終了日 |
| `insuredRelationship` | 本人・家族 | | |

### 13.9 確かめ待ちの一覧（画面G）の保険の行（`kind: insurance`）

見本 `design/mocks/insurance-dialogs.html` の4。今の画面Gは基本情報の行だけを描く前提なので、次のように描き分ける。

- 見出しの件数・`truncated` の文・空の文・読み直しの時刻は今のまま（保険の行も含めた数。5.7節）。見出しは「訂正の確かめ待ち（N件）」のまま（取消も訂正の一種として数える。行き先の列の名前と同じ）。
- 列に「対象」を足す：基本情報の行は「基本情報」、保険の行は「保険（主保険）」「保険（公費）」（13.12 の要望1。`insuranceKind` が来るまでは「保険」）。列の並び：訂正した日時、患者ID、氏名、カナ、生年月日、**対象**、訂正した項目、訂正した職員。
- 「訂正した項目」：保険の `updated` は 13.8 の項目名を「・」でつなぐ。`retracted` は「取消」のラベル（UI-4-1。灰の地の状態のラベル）。表にない `kind` の行は、対象に「不明な種類（符号）」と出し、患者IDで開ける形のまま出す（行を落とさない。落とすと件数と行の数が合わず、確かめ待ちを見落とす）。
- **番号は出さない**（5.7節。一覧は番号を返さない）。表の注に「保険の番号は、患者を開くと見られます。」を足す。
- 氏名の列は、基本情報の行では「訂正後」の氏名だったが、保険の行では今の氏名。列の見出しを「氏名」にし、基本情報の行だけ氏名の後に「（訂正後）」を添える。
- 行の患者IDを選ぶと、その患者を開き（開く理由の段は今のまま）、画面Cの節Iの、行の `versionId` の「レセコンとの確かめ待ち」の行にフォーカスを移す（見つからなければ節Iの見出し。別の職員が先に確かめた・読み直しの間に変わったときに起きる）。一覧から直接記録する操作は置かない（`patients-ui.md` 4.9。番号を見ずに消すことを防ぐ）。
- 行の key は `versionId`（基本情報の版と保険の版は別の表で ID が重ならない）。
- 会計連携の確かめ待ち（INS-2 の `GET /api/billing/insurance-link-reviews`。組合せ番号の対応が古くなった `link-stale`）とは別の一覧のまま。こちらは「ZERO の記録を直した後にレセコンを直したか」、あちらは「組合せ番号の対応を今の版で付け直したか」で、確かめ終わりの操作が違う。保険を直すと両方に載ることを、K-I2・K-I3 の文の「レセコンとの確かめ待ちに載ります」で知らせる（あちらの名前まで書くと長くなるので書かない）。

### 13.10 409・失敗の流れ（UI-6-7）

共通の流れは `patient-background.md` 13.7 と同じ：**入力を残す → 知らせを出す → 節Iを読み直す → 変わった件に「変わりました（10:04 架空 事務一）」の文字を付ける → 職員が見直してもう一度押す**。自動で送り直さない。ダイアログから送って 409 を受けたら、ダイアログを閉じて入力の段に入力を残して戻し、フォーカスを知らせに置く。

| 応答 | 知らせ（UW-3-1 の型） | その後 |
| --- | --- | --- |
| `version-conflict`（`recordedBy` が他の職員） | 注意「別の職員（架空 事務一）が先にこの保険を変更しました（10:04）。あなたの入力はまだ記録していません。入力は残っています。最新の内容と見比べてから、もう一度［訂正を確かめる］を押してください。」 | 新しい今の版の `versionId` で送り直せる。K-I2・K-I3 の「前」も新しい今の版にする（表の下の決まり） |
| `version-conflict`（自分） | 注意「この保険は、別の画面であなたが先に変更しています（10:04）。この画面の入力はまだ記録していません。」 | 同上 |
| `insurance-retracted` | 注意「この保険は既に取り消されています。記録していません。」 | 読み直すと件は有効な一覧から消える（確かめ待ちなら「取り消した保険」に出る） |
| `insurance-duplicate` | 注意「同じ番号の主保険が既に記録されています（上の「保険者番号 …」）。記録していません。入力は残っています。新しい証で期間だけが変わったときは、［やめる］を押し、その保険の［直す］で期間を直してください。」 | 読み直し、応答の `insuranceId` の件に「同じ番号」の文字の印を付ける（件が見えないときは文の括弧を出さない）。新しい件を足させない |
| `request-id-reused` | エラー「この入力の画面から、既に保険が記録されています。入力とは違う内容かもしれません。一覧の保険を確かめ、違っていれば［直す］で直してください。」 | 入力を変えられないまま残し、［入力を捨てる］だけを置く。**新しい `requestId` で送り直す操作を置かない**（直す前の内容で1件できているので、送り直すと保険が2件になる。`patients-ui.md` 4.4 の 409 と同じ決め）。資格確認の 409 も同じ文の「保険」を「資格確認」にして同じ扱い |
| 503 `commit-outcome-unknown`・`temporarily-unavailable`・応答が届かない | エラー「記録できたかどうか確かめられませんでした。入力は残っています。［記録されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には記録されません）。」 | 入力を変えられないまま、同じ要求（同じ `requestId`・同じ `expectedVersionId`）を送り直す。訂正・取消の送り直しは 5.3・5.4節で 200 になる。離れるときは `patients-ui.md` 4.4 の3と同じ確かめ |
| `patient-mismatch`・404 | 13.6 | 13.6 |
| 400 | 欄の下に UW-3-2 の型 | 最初の誤りの欄にフォーカス（UI-6-5） |
| 403 | UI-6-6（セッションを問い直す） | 操作は職種で出し分けているので普通は起きない |
| 403 `access-reason-required`（読み） | 画面Cを開く理由の段と同じ扱い | 節Iを読まずに、開く理由を選ばせる |

**`version-conflict` の後に送り直すときの「前」の版**（他の職員の訂正を黙って戻さないため。HZ-144 に続く）：要求は全項目を送る（5.3節）ので、残った入力は、他の職員が変えた項目（例：終了日を入れた）も古い値（空）のまま持っている。これを段を開いたときの版と比べて出すと、その項目は「変わっていない」と見え、送り直しで他の職員の訂正が黙って元に戻る（資格を失った保険が、期間の記録のない有効な保険に戻る）。そこで次のようにする。

- 409 `version-conflict` を受けて節Iを読み直したら、その件の入力の基にする版を、読み直した新しい今の版に替える。残った入力そのものは書き換えない。
- その後に［訂正を確かめる］を押し直したら、K-I2 の「前（第N版）」と本文の `expectedVersionId` は、どちらも新しい今の版にする。残った入力と新しい今の版の違いは、他の職員が変えた項目を戻すものも含めて、すべて「変更」と出す（例：終了日「2026/12/31 → （空）」に「変更」）。「何も変えていないと押せない」の比べも新しい今の版とする（他の職員の訂正と同じ内容になっていれば押せない）。
- 取消（K-I3）も同じに、409 の後はダイアログを開き直したときに新しい今の版の内容（13.3 の書き方と、記録した職員・日時・版）を出し、その版の `versionId` を `expectedVersionId` にする。
- 入力の段で、**入力の基にしていた版（段を開いたときの版。前にも 409 を受けていたら、そのとき替えた版）と新しい今の版とで値が違う項目**（他の職員が変えた項目）の欄の下にだけ、「別の職員の訂正：2026/12/31（あなたの入力：空）」のように両方の値を文字で出す（色だけにしない。UI-4-1）。残った入力と新しい今の版を比べて出してはいけない。そうすると自分だけが直した項目（例：被保険者番号の打ち間違いを直した）にも「別の職員の訂正」と付き、他の職員が番号を直したと読んで、正しい直しを誤った番号に戻しかねない（HZ-013・HZ-144）。
  - 自分だけが変えた項目：文字を出さない（K-I2 で「変更」と出るだけ）。
  - 他の職員だけが変えた項目：文字を出す（「あなたの入力」は基にしていた版の値のまま）。
  - 両方が変えた項目：文字を出す（両方の値を並べる）。
  - 文字を出したあとに職員が欄を直しても、文字は消さない（どの項目を他の職員が変えたかを、K-I2 を押すまで見られるようにする）。もう一度 409 を受けたら、そのときの基の版と新しい今の版で出し直す。

  どちらを残すかは職員が欄を直して決め、画面が選ばない。

### 13.11 状態ごとの表示

| 状態 | 節I |
| --- | --- |
| 読み込み中（患者を開いた直後） | 「保険を読み込んでいます…」。前の患者の保険を出さない（UI-6-1） |
| 読み直し中 | 前の内容と「時点」のまま |
| 読み込めなかった | 節全体を「保険を読み込めませんでした（記録がないのではありません）。［読み直す］を押してください。」に替え、主保険・公費の小見出し・件・操作を出さない（「主保険の記録はありません」と同じ見た目にしない。UI-6-10）。画面Cの保険の知らせも出さない（件数が分からないため） |
| 記録がない | 「主保険の記録はありません。」「公費の記録はありません。」と、書ける職種には記録のボタン |
| 書ける職種でない（医師・看護師） | 件と状態は同じに出し、操作を出さない |
| 読めない職種（管理栄養士・管理者） | 節に「保険・資格確認：この職種では表示しない」とだけ出し、読む口を呼ばない（呼べば 403）。画面Cの保険の知らせも出さない |
| 同時に別の人が変えた | 13.10 |
| ロック・セッションの失効 | 患者の情報ごと消える（UI-6-8）。入力の段の入力は失われる（K1 と同じ。13.13 の2） |

### 13.12 5節への要望（architect へ）

1. **確かめ待ちの一覧の保険の行に `insuranceKind`（`medical`・`public_expense`）を足す**（5.7節）。画面Gで「保険（主保険）」「保険（公費）」と出し、同じ患者の主保険と公費の確かめ待ちを見分けるため。番号ではなく種類だけで、一覧を読める職種はみな保険を読める（5.7節の包含）ので、新しく漏れる情報はない。足すまでは「保険」と出す（13.9）。
2. それ以外は今の口で足りる：節Iは 5.6節の `include=history` の版ごとの `reviewAcknowledgement` と `changedFields` で確かめ待ちと前 → 後を出せ、確かめ待ちの一覧の行の `insuranceId`・`versionId` で節Iの行にフォーカスを移せる。記録と資格確認を1つの要求にまとめる口は求めない（13.5 の2つの要求で足り、失敗の文で分けられる）。

### 13.13 共通の決まりの当てはめ（外れるところ）と未決

1. **件の記録を軽い操作とみなす**（13.7）：`ui-guidelines.md` 5節の「記録の確定」から外す。代わりに、見出しに患者と種類、記録の結果を残る形で出す。画面の確認で、初診の続けての記録で番号の打ち間違いが目立てば、記録の後に番号を見比べる段（ダイアログでなく件の行の強調）を足すかを見直す【推測：P-07】。
2. **ロックで入力の段の入力が失われる**：下書きの口がない。入力は数項目で、カードが手元にあり入れ直せる（UI-6-3 から外れる。`patient-background.md` 13.11 と同じ）。
3. **節Iを読むたびに `include=history`**：閲覧の記録は1回で変わらない。応答が大きくなるが、患者1人の保険は数件（5.6節）。
4. 期間外の印を注意の見た目にすること（13.4）は、受付の対話（`reception-insurance.md` 13節。まだ書かれていない）と同じにする。受付の対話の13節を書くときに、この節の 13.3・13.4・13.8 の項目名・13.10 の文を使う。
5. **#736 のうち、この節で扱ったもの**：保険の名前の書き方（取り消された保険の行に種類と番号。13.3）、直された件の違う項目の出し方（13.4・13.8）、409 の後の知らせを UW-3-1 の型に（この節の口の分。13.10）。受付の対話だけのもの（外した保険の送る前の確かめ、対話を閉じた後の読み直し、対話の器、ボタン名、フォーカスの戻し先など）は `reception-insurance.md` 13節に残す。

### 13.14 主な流れと手数（キーボード）

| 流れ | 手数（Tab での移動を除く） |
| --- | --- |
| 初診：主保険を1件、資格確認とあわせて（医事職員） | ［主保険を記録する］→ 保険者番号・記号・番号・枝番（入力4）→ 本人・家族（1）→ あわせて資格確認（Space 1）→ 方法（1）→［記録する］。入力を除き5手 |
| 公費を足す | ［公費を記録する］→ 負担者番号・受給者番号・期間（入力）→［記録する］。2手と入力 |
| 月初めの資格確認（窓口で証を見た） | 件の［資格確認を記録する］→ 方法 →［記録する］。3手 |
| 番号の打ち間違いを直す | ［直す］→ 番号・理由（入力）→［訂正を確かめる］→［訂正する］。3手と入力 |
| レセコンを直した後の確かめ（画面Gから） | 行の患者IDで Enter → （節Iの確かめ待ちの行にフォーカス）［食い違いを確かめたと記録する］→［記録する］。3手 |

- Tab の順は見た目の順（節の見出し → 主保険の小見出しのボタン → 件ごとに 中身・確かめ待ちの行・操作 → 公費 → 取り消した保険）。
- 1行の欄で Enter は［記録する］（記録・資格確認。軽い操作。UI-7-5）。日本語の変換の Enter では送らない（UI-7-8）。［訂正を確かめる］は Enter で押してよい（ダイアログを開くところまで。UI-5-5）。理由の欄（複数行）では Enter は改行。
- 重い操作に近道のキーを付けない（UI-5-5）。

### 13.15 実装の後に何を見て確かめるか（画面の確認）

`scripts/dev-app.sh` で起動し、1366×768 と 1920×1080 で、架空の医事職員・医師・管理栄養士で見る。見本と並べて見比べる。

1. 節I：主保険2件（同じ保険者番号で記号・本人家族が違う）・公費（受給者番号あり・なし）が13.3 の書き方で見分けられる。期間の4つの判定が文字で出て、期間外が注意の見た目。白黒にした画像で「訂正あり」「取消」「レセコンとの確かめ待ち」「期間外」が文字で見分けられる（UI-4-1）。
2. 記録（あわせて資格確認あり・なし、資格確認だけが失敗）、直す（K-I2 の前 → 後と「変更」、何も変えないと押せない）、取り消す（理由が空で押せない、本日の受付があるときの文）、確かめ終わり（201 と 200 の文、行き先の列の件数が減る）を通す。
3. 2つのタブで別の患者（P1・P2）を開き、P1 のタブから記録・直す・取り消す・資格確認を送って、P1 にだけ書かれ、P2 の保険が1件も変わらない。入力の段とダイアログの見出しが P1 の氏名と患者ID（HZ-013、UI-3-7）。409 `patient-mismatch` の文と入力が残ることは、これとは別に、本文の `patientId` を書き換えて送って見る（13.6）。患者を開き替えた直後に前の患者の保険が1瞬も出ない（撮影を続けて見る）。
4. 2つの窓で同じ件を直して `version-conflict`（窓Bで終了日を入れて訂正した後、窓Aで番号だけを直した入力を送り直すと、K-I2 の「前」が窓Bの版になり、終了日が「変更」（日付 → 空）と出る。黙って消えない。入力の段の「別の職員の訂正」の文字は終了日の欄にだけ出て、窓Aで直した番号の欄には出ない。窓Aと窓Bで同じ項目（例：記号）を違う値に直したときは、その欄に両方の値が出る。取消でも K-I3 が窓Bの版の内容を出す。13.10）、同じ番号の記録で `insurance-duplicate` の文と印、応答を止めて［記録されたか確かめる］で二重にならない。
5. 画面Gに基本情報と保険（訂正・取消）の行が混ざり、対象・項目が出て番号が出ない。行から開くと節Iの確かめ待ちの行にフォーカスが来る。訂正（第2版）の後に取消（第3版）をした件で、取消の版だけを先に確かめ終えても、件が「取り消した保険」に残って第2版の行が出る。画面Gの第2版の行から開くとその行にフォーカスが来て記録でき、記録すると件が「取り消した保険」から消え、画面Cの知らせも消える（13.4）。
6. 医師で操作が出ず、管理栄養士で「この職種では表示しない」と読む口を呼んでいない（通信の記録で確かめる）。
7. キーボードだけで 13.14 の流れを最後まで操作でき、確かめのダイアログで Enter を続けて押しても実行されない（UI-5-4）。
