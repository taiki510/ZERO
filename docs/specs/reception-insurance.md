# 受付で使う保険の選択と、受付ごとの資格確認の記録（構造・データ・API）

- チケット：#530（M3-01。CASE-01 の場面2）。リスクA
- 書いた人：設計担当（architect）。画面と操作の流れは画面設計担当（ux-designer）が 13節に足す
- 関連する要求：REQ-103 の3（使う保険）、REQ-104 の1・2（受付ごとの資格確認の結果）、REQ-207 の2（受付で選ぶときの「期間外」）・3（保険を最後に確かめた日と方法）、REQ-701（予約・受付と保険の記録の行）、REQ-703、REQ-704。共通の受入条件（`docs/requirements/m3-m5-remaining-scope.md` 3節）。CASE-01-R2（`docs/requirements/representative-cases.md`）
- 関連するADR：ADR-0002、ADR-0003、ADR-0012（作業の単位と監査）、ADR-0013（表の性格と権限）、ADR-0015、ADR-0016（スキーマをまたぐ外部キーを張らない）、ADR-0023（モジュールをまたぐ連動を同じトランザクションで行う）、ADR-0028（書き出し）、ADR-0031（予約と受付）
- 関連する設計メモ：`visit-flow.md`（受付の表・API・ロック。10.2節で「受付と保険の選択」の置き場所の見込みを書いた）、`insurance.md`（保険の表と公開の口。3.3・6.2・7.1・8.2・12節の4 が M3-01 への申し送り）、`appointments.md`（予約からの受付とロックの順 6.6）、`billing-link-m3.md` 6.4.1（レセコンの受付から作る受付）、`tenant-export.md`
- 出てくる患者・保険の値は、すべて架空である。

この設計で、`visit-flow.md` 10.2節の見込み（受付と保険の選択を結ぶ表を Reception に足し、受付の表は変えない）を具体にする。新しい ADR は要らない（4節の終わり）。

## 1. 目的と利用場面

| 誰が | いつ | 何をする | 要求 |
| --- | --- | --- | --- |
| 医事職員（受付の窓口。患者が目の前にいる） | 受付を作った直後（CASE-01 の場面1→2、9:55→9:56） | その患者の保険から、この受付で使う保険（主保険1つまでと公費4つまで）を選ぶ。受付の日が有効期間の外の保険は「期間外」と出るが、選べる | REQ-103 の3、REQ-207 の2 |
| 医事職員 | 資格確認書・受給者証を見た、電子資格確認をした、確かめられなかった | 受付ごとに、資格確認の結果（確認した方法・確かめられなかった）を記録する。日時と職員はサーバーが入れる | REQ-104 の1・2 |
| 医事職員 | 選んだ保険を誤った、保険を直した（#90）後で受付の選択が古い版を指している | 受付の保険を選び直す。前の選択は残る | REQ-103 の3 |
| 医事職員・看護師・医師 | 1日を通して | 受付一覧で、資格確認が「確認できなかった」「未記録」の受付を見分ける。保険が選ばれていない受付も見分ける | REQ-104 の2 |
| 看護師（受付を手伝う。`appointment.manage` を持つが保険の記録は「閲」） | 窓口が混んでいる | 保険を選び、資格確認の結果を受付に記録できる。ただし患者の保険の「最後に確かめた日」（Patients の記録）は更新されない | REQ-701 |

入れないもの：オンライン資格確認との接続（REQ-104 の3・4。`m3-m5-remaining-scope.md` 8節の5）。保険をレセコンへ送ること（組合せ番号を送信に載せる。`insurance.md` 3.4節・9節、`visit-flow.md` 10.2節。M3 の来院の送信は保険を送らない：`billing-link-m3.md` 11節の2）。

## 2. 受入条件と、この設計で満たす場所

| 受入条件（チケット #530） | この設計での扱い | 節 |
| --- | --- | --- |
| 受付を作る・直すときに、その患者の保険から使う保険を選べる | 受付の保険の選択を、受付とは別の追記だけの表に持ち、作った後の受付に選ぶ・選び直す API を置く。画面は受付を作る操作の続きで選ばせる（受付の作成の要求には入れない。3.1節） | 3.1・5.1・6.1 |
| 候補は受付の患者の保険だけで、別の患者の保険の識別子を送るとサーバーが拒み、受付は変わらない | 保険は、受付の行から読んだ患者（本文の値でない）と組で `IPatientInsuranceDirectory` に引く。見つからなければ 409 `insurance-not-available` で何も書かず、拒否を記録する | 6.1・7 |
| 受付の日が有効期間の外の保険は「期間外」と出る。選ぶことは止めない（理由は求めない） | `InsuranceValidity.On(版の期間, 受付の診療日)` を応答に入れる（`not_yet_valid`・`expired` が期間外。`unspecified` は「期間の記録なし」として別に出す）。止めない | 3.4・6.1 |
| 受付ごとに、資格確認の方法（電子資格確認・資格確認書の提示・確認できなかった）・日時・確かめた職員を記録できる | 受付の資格確認の表（追記だけ）。日時は DB の `now()`、職員は認証済みの職員 | 3.2・5.1・6.2 |
| 「確認できなかった」でも受付は作れ、受付一覧でその旨が分かる | 資格確認は受付の作成と別の操作で、受付の作成を止めない。受付一覧の行に資格確認のまとめ（`none`・`verified`・`not_verified`・`incomplete`。今の選択があれば選んだ保険について決める）を足す | 3.3・6.3 |
| CASE-01-R2（資格確認の結果（照会した職員・日時）が P1 の受付に残っている） | 受付の資格確認の行（`checked_by`・`checked_at`）。通し試験 `web/e2e/case01.e2e.ts` の場面2で確かめる（#667 で足した） | 11.1 |
| 共通：分離・認可・監査・書き出し・危険事象・【患者の照合】 | 3つの表に `tenant_id` と行単位のセキュリティ。操作の権限は 7節。監査は 7.2節。書き出しは 8節。危険事象は 9.3節 | 5・7・8・9 |
| `insurance.md` 12節の4（#530 のコメントの申し送り 1〜3） | 受付の資格確認から Patients の確かめの記録を書くのは、職員が `insurance.record` も持つときだけ。持たなければ書かず（口を呼ばず）、要求は通す。看護師で1行も増えない試験と、医事職員で1行増える試験を対に置く。口に渡す患者は受付の患者 | 3.5・6.2・11.1 |

## 3. 比べた案と選んだもの

### 3.1 選択を受付の作成の要求に入れるか

- A. `POST /api/encounters` の本文に保険（と資格確認）を足し、受付と同じトランザクションで書く
- B. 受付を作る要求は変えず、作った受付に対する別の API（選択・資格確認）にする ← 選ぶ

B を選ぶ。

- 受付を作る口は3つある：受付の窓口（`POST /api/encounters`）、予約からの受付（同じ口に `appointmentId`）、レセコンの受付から作る口（`IEncounterCreation`。`billing-link-m3.md` 6.4.1）。A は保険の確かめを受付の作成の規則（`EncounterCreation`。同じ日・同じ診療科、同一人物の疑いの印、予約、冪等キーの中身の比べ）に混ぜ、3つ目の口では保険を渡せないので結局「後から選ぶ」口も要る。B は1つの道で3つの口すべての受付に効く。
- CASE-01 でも、受付（場面1）と資格確認（場面2）は別の場面で、資格確認は受付の後に起きる。選び直し（保険を直した後など）も同じ API で受けられる。
- A の利点は「受付と保険が必ず一緒に残る」ことだが、保険のない受付は正しい状態としてありうる（保険をまだ記録していない初診、受給者証を後で持ってくる）。B では、選ばれていない受付を受付一覧で見分けられるようにして補う（6.3節）。画面は、受付を作った直後に同じ画面の続きで保険を選ばせる（13節。ux-designer に回す）。
- 冪等キーも操作ごとに分かれ、受付の作成の二重送信の比べ（`EncounterCreation` の中身の比べ）を変えずに済む。

### 3.2 資格確認の結果をどこに持つか

- A. Patients の確かめの記録（`patients.insurance_verification`）だけに持つ
- B. 受付の側（Reception）に受付ごとの表を持ち、確かめられたときは Patients の確かめの記録も同じトランザクションで足す ← 選ぶ

B を選ぶ（`insurance.md` 3.3節が見込んだ形）。

- REQ-104 の1 は「受付ごと」で、「確認できなかった」も記録する。Patients の確かめの記録は「保険を確かめた日と方法」（REQ-207 の3）で、件（保険）ごと・日ごとであり、確かめられなかったことや、どの受付での確かめかを持たない。
- Patients の表に受付の ID を足すと、Patients が Reception の識別子を知ることになり、依存の向き（Reception → Patients。`visit-flow.md` 4.1節）が逆になる。
- 同じトランザクションで Patients の口（`IPatientInsuranceVerificationRecorder`）を呼ぶのは、ADR-0023 の連動と同じ形（右のモジュールが左の公開の口を呼ぶ）。

### 3.3 資格確認の記録の単位

- A. 受付に1行（受付ごとの結果を1つ。直すときは書き換える）
- B. 追記だけで、1行に「結果・方法・確かめた保険（任意）」を持ち、受付の今の結果は行の並びから決める ← 選ぶ

B を選ぶ。主保険はオンライン資格確認で確かめ、公費は受給者証で確かめるように、1つの受付で保険ごとに方法が違う。誤って記録したときも、前の行を消さずに足し直せる（`insurance.md` 4.3節の確かめの記録と同じ考え）。受付一覧のまとめの決め方は 6.3節に1つだけ置く。

### 3.4 「期間外」の判定と見せ方

- 判定は Patients の `InsuranceValidity.On`（`insurance.md` 7.1節）だけを使い、受付の側で規則を書かない。基準の日は受付の診療日（`reception.encounter.service_date`）。今日ではない（前の日の受付を後から直すときに、その日の資格で見せるため）。
- `Unspecified`（開始日・終了日とも記録がない）は「期間外」と出さず、「期間の記録なし」と別に出す（`insurance.md` 6.2節の申し送り）。【推測】：保険証の有効期限の記載がない保険は多く、期間外と見せると毎回の警告になって「期間外」が読まれなくなる。期間内とも見せない（記録がないことは分かるようにする）。
- 判定の結果は表に持たない。版も診療日も変わらないので、いつ計算しても同じ値になる（持つと、規則を直したときに古い値が残る）。
- 期間外でも選ぶことを止めず、理由も求めない（チケットの受入条件。【推測】：窓口では期限切れの保険証で来院し、資格確認で新しい保険が分かることがある。止めると受付が進まない）。

### 3.5 `insurance.record` を持たない職員の資格確認（`insurance.md` 12節の4）

- A. 要求全体を 403 にする（受付の資格確認も書けない）
- B. 受付の資格確認（Reception）は書き、Patients の確かめの記録は書かない（口を呼ばない）。応答で書かなかったことを返す ← 選ぶ
- C. `appointment.manage` だけで Patients の確かめの記録も書く

B を選ぶ。

- REQ-701 で看護師は「予約・受付」が ○ で、REQ-104 の受付ごとの資格確認は受付の仕事に入る。A は、看護師が窓口を手伝うときに「確認できなかった」すら記録できなくなる。
- C は `insurance.md` 12節の4のとおり、REQ-701 の「保険の記録：閲」と、取り込みの規則（`insurance.md` 8.2節の (B)：確かめは、その時点で `insurance.record` を持つ職員）を同時に変える判断になる。B ならどちらも変えない（権限の約束を変えないので ADR も要らない）。
- B の代償：看護師が確かめた保険は、Patients の「最後に確かめた日」が進まない。応答の `insuranceVerificationRecorded: false` で画面が知らせ（13節）、医事職員が保険の画面で確かめを記録できる。受付の資格確認の行は残るので、REQ-104 の記録は欠けない。

### 3.6 選択の持ち方

- 受付の保険の選択は「組」（主保険0〜1件、公費0〜4件）を1回の操作で書き、操作ごとに追記する（前の組を書き換えない）。今の選択は受付ごとに番号の最も大きい組。
- 組の中の位置は、会計連携の組合せの中身（`billing_link.insurance_combination_member`。位置0が主保険、1〜4が公費。`insurance.md` 9.1節）と同じ番号にする。後で「受付の選択 → 組合せ番号」を引くときに並べ替えが要らない。主保険のない組（公費だけ）も許す。
- 件（`insurance_id`）と、選んだときに画面が見ていた版（`insurance_version_id`）の両方を持つ（`insurance.md` 7.1節の `GetVersionAsync` の説明のとおり）。版を持つので、選んだ後に保険を直すと、受付の選択が古い版を指していることが分かる（6.4節）。
- 空の組（何も選ばない）も1回の選択として書ける。誤って選んだ保険を外すため。

## 4. モジュールと責任

| モジュール | この設計での責任 | 使う口 |
| --- | --- | --- |
| Reception | 受付の保険の選択と受付の資格確認の表、API、受付一覧のまとめ、受付1件の応答への追加 | Patients の `IPatientInsuranceDirectory`（`GetVersionAsync`・`CheckVersionsAsync`・`GetAsync`）と `IPatientInsuranceVerificationRecorder`、Access の `IStaffDirectory.CanStaffPerformAsync` |
| Patients | 変えない（#90 で作った口をそのまま使う） | — |
| Access | 変えない（`appointment.manage`・`insurance.record.view`・`insurance.record` は既にある） | — |
| Audit | 操作の種類2つと対象の種類2つを足す（7.2節） | — |
| BillingLink | 変えない。受付の選択を送信に使うのは、組合せ番号を送るチケット（INS-2 の後。10節） | — |

- 依存の向きは今のまま（Reception → Patients）。Patients は受付を知らない。
- スキーマをまたぐ外部キーは張らない（ADR-0016）。保険の件・版の列は、書くときに公開の口で、受付の患者のものかを確かめる。
- Reception の公開の型は足さない。保険の識別子は Patients の公開の型（`InsuranceId`・`InsuranceVersionId`・`InsuranceKind`・`InsuranceVerificationMethod`）を使い、素の `Guid`・`string` で受け渡さない（NFR-014 の2）。

ADR を書かない理由：モジュールの境界（Reception に置く）は `visit-flow.md` 10.2節と `insurance.md` 3.3節の見込みのとおり、連動の方式は ADR-0023 の同じトランザクションの連動、権限は REQ-701 の表を変えない（3.5節の B）。覆す決定・新しい方式がない。

## 5. データモデル（`reception` スキーマ）

`visit-flow.md` 5節の共通の決まりに従う（`tenant_id` と行単位のセキュリティ、一意制約と外部キーは `tenant_id` を先頭に、外部キーの動作は NO ACTION か RESTRICT、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId` から取る）。

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `reception.encounter_insurance_selection` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.encounter_insurance_selection_member` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.encounter_eligibility_check` | 確定版・保存期間あり | SELECT、INSERT |

性格を持つ表を足すので、関門のファイル `tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs` の変更と `gate-change-approved` が要る（移行・権限の一覧と同じ PR で載せる。lessons「バックエンドとDB」）。UPDATE を与えないので、`visit-flow.md` 5節の書き換えを拒むトリガーは要らない。

### 5.1 `reception.encounter_insurance_selection`（受付の保険の選択。1回の選択で1行、追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `encounter_id`・`patient_id` | `uuid` | 非NULL。`(tenant_id, encounter_id, patient_id)` → `reception.encounter (tenant_id, id, patient_id)`（既存の一意。選択の患者は受付の患者と必ず同じ） |
| `sequence` | `integer` | 非NULL、`CHECK (sequence >= 1)` |
| `prev_sequence` | `integer` | NULL可（1件目だけ NULL） |
| `request_id` | `uuid` | 非NULL |
| `selected_at` | `timestamptz` | 非NULL、既定 `now()` |
| `selected_by` | `uuid` | 非NULL（`StaffId`） |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, encounter_id, sequence)`（同時の選択を片方だけ通す。6.1節）、`UNIQUE (tenant_id, id, patient_id)`（中身の表の外部キーの先）、`UNIQUE (tenant_id, request_id)`（二重送信）。
- 外部キー（前の選択）：`(tenant_id, encounter_id, prev_sequence)` → この表の `(tenant_id, encounter_id, sequence)`。
- CHECK：`(sequence = 1) = (prev_sequence IS NULL)`、`(prev_sequence IS NULL OR prev_sequence = sequence - 1)`（`insurance.md` 4.2節の版のつながりと同じ）。
- 今の選択：受付ごとに `sequence` の最も大きい行。

### 5.2 `reception.encounter_insurance_selection_member`（選択の中身。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 非NULL |
| `selection_id`・`patient_id` | `uuid` | 非NULL。`(tenant_id, selection_id, patient_id)` → `reception.encounter_insurance_selection (tenant_id, id, patient_id)` |
| `position` | `smallint` | 非NULL、`CHECK (position BETWEEN 0 AND 4)` |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('medical','public_expense'))` |
| `insurance_id` | `uuid` | 非NULL（Patients の件。外部キーは張らない） |
| `insurance_version_id` | `uuid` | 非NULL（選んだときの版。外部キーは張らない） |

- 主キー `(tenant_id, selection_id, position)`、`UNIQUE (tenant_id, selection_id, insurance_id)`（同じ保険を2つの位置に入れない）。
- CHECK：`(position = 0) = (kind = 'medical')`（位置0は主保険だけ、1〜4は公費だけ。どちらの列も非NULLなので NULL で素通りしない）。
- 公費の位置は1から欠けずに続ける（アプリで確かめ、取り込みの (B) でも確かめる。8節）。
- 「件と版が受付の患者のもので、版の件が `insurance_id`、版の種類が `kind`」は DB で守れない（スキーマをまたぐ）。書くときに `CheckVersionsAsync(受付の患者, 版)` で確かめ（6.1節）、取り込みでも確かめる（8節の (A)）。

### 5.3 `reception.encounter_eligibility_check`（受付の資格確認。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `encounter_id`・`patient_id` | `uuid` | 非NULL。`(tenant_id, encounter_id, patient_id)` → `reception.encounter (tenant_id, id, patient_id)` |
| `sequence` | `integer` | 非NULL、`CHECK (sequence >= 1)`、`UNIQUE (tenant_id, encounter_id, sequence)`（受付の中の順。6.3節のまとめが時刻の重なりに頼らないため） |
| `outcome` | `text` | 非NULL、`CHECK (outcome IN ('verified','not_verified'))` |
| `method` | `text` | NULL可、`CHECK (method IN ('online_qualification','qualification_certificate','insurance_card','recipient_certificate','other'))` |
| `insurance_id` | `uuid` | NULL可（確かめた保険。Patients の件。外部キーは張らない） |
| `target_kind` | `text` | 非NULL、`CHECK (target_kind IN ('medical','public_expense'))`（何についての確認か。`insurance_id` があるときは、サーバーが Patients の件の種類を写す。ないときは職員が選ぶ。6.3節のまとめで、保険を指さない行を、同じ種類の後の行でだけ解くため） |
| `patient_verification_id` | `uuid` | NULL可（このとき Patients に足した確かめの記録の行。3.5節で書かなかったときは NULL） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, request_id)` |
| `checked_at` | `timestamptz` | 非NULL、既定 `now()` |
| `checked_by` | `uuid` | 非NULL（`StaffId`） |

- CHECK：`outcome = 'not_verified' OR (method IS NOT NULL AND insurance_id IS NOT NULL)`（確認できたなら、方法と保険が要る。`outcome` は非NULLなので、`method`・`insurance_id` が NULL の行は右の項が false になり拒まれる）。
- CHECK：`outcome = 'verified' OR patient_verification_id IS NULL`（確認できなかった行から Patients の記録を指さない）。
- 「確認できなかった」の `method` は任意（試みた方法。例：オンライン資格確認で照会したが資格が見つからなかった）、`insurance_id` も任意（保険を持ってこなかった、公費がまだ #90 に記録されていないときは NULL）。`target_kind` はどの行でも非NULL なので、保険を指さない行も「主保険についての確認か、公費についての確認か」を必ず持つ（列が非NULL の制約で守り、CHECK の OR に頼らない。lessons「OR の片方の項が NULL」）。
- `target_kind` が件の種類と一致すること（`insurance_id` のある行）は DB で守れない（スキーマをまたぐ）。書くときにサーバーが `GetAsync` の `Kind` から入れ（要求では受け取らない。6.2節）、取り込みで確かめる（8節の (A)）。
- 方法の符号は Patients の `InsuranceVerificationMethod`（`insurance.md` 4.3節）と同じ5つ。REQ-104 の1 の「確認できなかった」は方法でなく `outcome` で表す。符号の集合が Patients と食い違わないことを単体の試験で確かめる（11.1節）。
- 日時：`checked_at` は記録した時刻（サーバー）。窓口で確かめた時刻を職員が入れる欄は置かない【推測】：確かめと記録は窓口で続けて行い、時刻を入れさせると手数と入力誤りが増える。Patients に渡す「確かめた日」は、Patients が未来の日を拒むのに使うのと同じアプリの時計（`TimeProvider`。`InsuranceEndpoints.Today(clock)` と同じ Asia/Tokyo の今日）で決める（6.2節の7。PR #650 のコードレビューの R1）。DB の `now()` で決めると、試験で時計を固定したときや日付の変わり目に、正しい要求が `FutureDate`（500）になる。このため `checked_at`（DB の時刻）の日付と「確かめた日」は、日付の変わり目で1日ずれうる。取り込みでは日付を比べない（8節の (A)）。
- 索引：`(tenant_id, encounter_id, sequence DESC)`。
- 訂正・取り消しの表は持たない。誤りは同じ受付に行を足して直す（6.3節のまとめで、同じ保険・同じ種類の後の行が勝つ）。`insurance.md` 4.3節と同じ考え。

### 5.4 専用の型（Reception の中。公開しない）

| 型 | 中身 |
| --- | --- |
| `EncounterInsuranceSelectionId`・`EncounterEligibilityCheckId` | `Guid`（空を拒む） |
| `EligibilityOutcome` | 列挙（`Verified`・`NotVerified`） |
| `EncounterEligibilitySummary` | 列挙（`None`・`Verified`・`NotVerified`・`Incomplete`。6.3節） |
| `InsuranceSelectionPosition` | 0〜4 の値の型（構築子で範囲を確かめる） |

#530 の実装（PR #657）では、`EncounterInsuranceSelectionId`・`EncounterEligibilityCheckId`・`InsuranceSelectionPosition` を作らず、モジュールの中で `Guid`・`int` のまま使った（外に出る型はない）。#668 で3つの型を作り、選択の中身の件と版の ID は Patients の `InsuranceId`・`InsuranceVersionId` にした。資格確認の行の `insurance_id`（NULL 可）と、まとめの規則の入力は `Guid` のままにしている。

## 6. 手順

すべての書き込みは、受付のいまの状態の行（`reception.encounter_state`）を `SELECT … FOR UPDATE` で取ってから行う（受付の取消・状態の遷移と1件ずつにする。`visit-flow.md` 3.5節）。ロックの順：`encounter_state` → （Patients の確かめの記録。勧告ロックを取らない：`insurance.md` 5.5節）→ 監査の連鎖。`appointments.md` 6.6節の順（`patient_day` → `appointment_state` → 監査）とぶつからない（受付の保険・資格確認は `patient_day`・`appointment_state` を取らない）。

### 6.1 選ぶ・選び直す（`POST /api/encounters/{encounterId}/insurance-selections`）

本文：`{ "patientId": "…", "requestId": "…", "expectedSelectionId": "…" | null, "medical": "<InsuranceVersionId>" | null, "publicExpenses": ["<InsuranceVersionId>", …] }`

1. 認証（401）→ 操作の権限 `appointment.manage`（403。エンドポイントの要求）→ 加えて `insurance.record.view`（403。ハンドラーで `CanStaffPerformAsync` を確かめ、拒否の記録を積む。候補の保険を見られない職員に選ばせない。既定の職種では `appointment.manage` を持つ者はみな持つ）。
2. ID の形・本文の形（400。知らない項目、`publicExpenses` が5件以上、同じ版の ID が2回）。
3. 受付を読む（別の医療機関・ない受付は 404）。
4. `patientId` が受付の患者と違えば 409 `record-context-mismatch`（受付の取消と同じ扱い。何も書かない）。
5. 二重送信：同じ `requestId` の選択があり、**同じ受付・同じ職員・同じ中身（位置ごとの版）**なら 200（既存の選択。足さない、監査も足さない）。どれかが違えば 409 `request-id-reused`。
6. `encounter_state` をロックする。ロックの下で5の判定をもう一度行う（同じ `requestId` が同時に届いたとき、先の要求の行を見て 200 にする。lessons「#87・#89 と同じ形」）。取消の受付は 409 `encounter-cancelled`。
7. 今の選択の ID が `expectedSelectionId` と違えば 409 `insurance-selection-conflict`（別の端末で先に選ばれた。画面は読み直す）。ロックの後に読むので、同じ受付への同時の選択は片方だけが通る（`UNIQUE (tenant_id, encounter_id, sequence)` は最後の守り）。
8. 版の確かめ：受付の行から読んだ患者で `CheckVersionsAsync(受付の患者, 版の集まり)` を呼ぶ（本文の `patientId` は使わない）。
   - 辞書にない版（ない・別の患者の・別の医療機関の）が1つでもあれば 409 `insurance-not-available`。何も書かない。拒否の記録（`IAuthorizationDenialLog`、符号 `reception.insurance_not_available`）と、監査 `reception.insurance_selected` を結果「拒否」で書く（患者は受付の患者）。ない版と別の患者の版を区別しない（応答も記録も同じ）。
   - 件が取り消されていれば 409 `insurance-retracted`。今の版でなければ 409 `insurance-version-stale`（画面は保険を読み直して選び直す。古い内容を見て選んだことを通さない）。
   - `medical` の版の種類が `public_expense`、`publicExpenses` の版の種類が `medical` なら 409 `insurance-kind-mismatch`。
   - 2つの版が同じ件を指していれば 400（2で止まらない形。同じ件の別の版）。
9. 期間の判定：各版を `GetVersionAsync(受付の患者, 版)` で読み、`InsuranceValidity.On(期間, 受付の診療日)` を計算する（応答に使うだけ。止めない）。
10. 選択の行（`sequence = 今の番号 + 1`）と中身の行を足し、監査 `reception.insurance_selected` を積み、コミットして 201。
11. コミットで `UNIQUE (tenant_id, request_id)` に当たったら、新しいトランザクションで5の判定に読み替える（同じ `requestId` の同時送信）。

応答 201・200：`{ "encounterId", "selectionId", "sequence", "selectedAt", "selectedBy": { "staffId", "displayName" }, "members": [ { "position", "kind", "insuranceId", "insuranceVersionId", "validity": "within" | "not_yet_valid" | "expired" | "unspecified" } ], "eligibility": "<6.3節のまとめ>" }`（選び直しで資格確認のまとめが変わるので、選択の応答にも入れる）。保険者番号・記号・番号などの中身は返さない（画面は #90 の `GET /api/patients/{patientId}/insurances` で読んで並べる。そこで閲覧の記録が残る）。

### 6.2 資格確認を記録する（`POST /api/encounters/{encounterId}/eligibility-checks`）

本文：`{ "patientId": "…", "requestId": "…", "outcome": "verified" | "not_verified", "method": "<符号>" | null, "insuranceId": "…" | null, "targetKind": "medical" | "public_expense" | null }`

1. 認証 → `appointment.manage`（403）→ `insurance.record.view`（403。6.1節の1と同じ）。
2. 形（400。`verified` で `method`・`insuranceId` がない、知らない符号、`insuranceId` がないのに `targetKind` がない、`insuranceId` と `targetKind` の両方がある）。`targetKind` は保険を指さない `not_verified` のときだけ受け取る（保険を指すときは件の種類をサーバーが写す。種類を2か所から受けて食い違わせない）。
3. 受付（404）→ `patientId` の照らし（409 `record-context-mismatch`）。
4. 二重送信：同じ `requestId` の行があり、同じ受付・同じ職員・同じ `outcome`・`method`・`insuranceId`・`targetKind`（本文の値）なら 200（既存の行。Patients の口も呼ばない）。違えば 409 `request-id-reused`。
5. `encounter_state` をロックする。ロックの下で4の判定をもう一度行う（6.1節の6と同じ）。取消の受付は 409 `encounter-cancelled`。状態がほかのどれでも記録できる（診察の後に記録を足す場合がある）。
6. `insuranceId` があれば `GetAsync(受付の患者, 件)`：`null` なら 409 `insurance-not-available`（6.1節の8と同じ拒否の記録と監査「拒否」）。取り消された件で `verified` なら 409 `insurance-retracted`（`not_verified` は取り消された件を指してもよい：取り消す前に確かめられなかったことを残す）。返った件の `Kind` を行の `target_kind` に入れ、件の今の版の期間で `InsuranceValidity.On(期間, 受付の診療日)` を計算する（応答の `insuranceValidity`。止めない。PR #650 の臨床安全レビューの推奨4：期限切れの件を「確認済み」と記録したことに気づけるようにする）。
7. 行の ID を先に決める。`outcome = verified` で、職員が `insurance.record` を持つ（`CanStaffPerformAsync` で確かめる）ときだけ、`IPatientInsuranceVerificationRecorder.RecordAsync(受付の患者, 件, 今日（Asia/Tokyo。アプリの `TimeProvider` で、Patients の `FutureDate` の判定と同じ時計。5.3節）, 方法, requestId = 決めた行の ID, ct)` を呼ぶ。
   - `Recorded`・`AlreadyRecorded`：返った確かめの記録の ID を、8 で足す行の `patient_verification_id` に入れる（行を UPDATE しない）。
   - `InsuranceRetracted`：6 の `GetAsync` はロックを取らないので、6 と 7 の間に別の端末で件が取り消されてコミットされると起きる（`InsuranceVerificationWriter` は書く直前に今の版を読み直す）。作業の単位を取り消して 409 `insurance-retracted`（6 で取り消しを見つけたときと同じ応答。PR #650 のコードレビューの R2）。何も書かない。
   - `NotFound`：件は消えない（取り消しも版として残る）ので起きない。起きたら作業の単位を取り消して 500（不具合）。`FutureDate` も同じ（同じ時計の今日を渡すので起きない）。`RequestIdReused` も同じ（行の ID は今作った値なので重ならない）。
   - 持たないときは呼ばず、`patient_verification_id` は NULL。
8. 行（決めた ID、`sequence = 受付の最大 + 1`）を足す。
9. 監査 `reception.eligibility_checked` を積み（Patients の口が `patient.insurance_verified` を同じトランザクションで積む）、コミットして 201。
10. `request_id` の一意の違反は 6.1節の11と同じ。

応答 201・200：`{ "encounterId", "checkId", "sequence", "outcome", "method", "insuranceId", "targetKind", "checkedAt", "checkedBy": { "staffId", "displayName" }, "insuranceValidity": "within" | "not_yet_valid" | "expired" | "unspecified" | null, "insuranceVerificationRecorded": true | false, "eligibility": "<6.3節のまとめ>" }`。`insuranceValidity` は保険を指さない行で `null`。二重送信の 200 では、そのときの件の今の版で計算し直す（行には持たない。3.4節と同じ）。

### 6.3 受付の資格確認のまとめ（受付一覧・受付1件）

受付の資格確認の行（`sequence` の順）と、受付の今の選択の中身（件と種類）を読み、次の一つの関数（Reception の中に1か所）で決める。どちらも Reception の表にあるので、受付一覧でも行ごとに Patients を呼ばない。

PR #650 のレビュー（コードの必須 M1、臨床安全の必須1）で、前の規則（鍵ごとの後の行を残し、保険を指さない行は後に保険を指す行があれば種類を見ずに捨て、選択と結び付けない）が、次の3つで実態と違うまとめを出すと分かったので、この形に直した：保険を指さない公費の「確認できなかった」が主保険の「確認済み」で消える（筋書き4）、期限切れの保険証（件A）を「確認できなかった」とした後に新しい保険（件B）を確かめて選んでも「確認できなかった」が消えない（筋書き6）、選んだ主保険を一度も確かめていないのに公費や選んでいない件の「確認済み」で「確認済み」になる（筋書き7・8）。

1. 今の選択に中身が1件以上あれば「選択あり」、選択がない・空の組なら「選択なし」とする。
2. 保険を指す行は、件ごとに最も後の行だけを残す（誤って記録したときは同じ件に行を足して直す）。
3. 保険を指さない行（必ず `not_verified`。5.3節の CHECK）は、`target_kind` ごとに最も後の行だけを残す。それより後（`sequence` が大きい）に、**同じ種類の、数える件を指す行**があれば、解けたとして捨てる。数える件は、選択ありなら選んだ件、選択なしならどの件でもよい。
4. 選択あり：数えるのは、選んだ件について2で残った行と、3で残った保険を指さない行。選んでいない件の行は数えない（受付1件の応答に並べるだけ。6.4節）。
   - 数える行に `not_verified` が1つでもあれば `not_verified`（確認できなかった）。
   - そうでなく、選んだ件のすべてに `verified` の行があれば `verified`（確認済み）。
   - そうでなく、数える行が1つもなければ `none`（未記録）。
   - それ以外（選んだ件の一部だけ確かめ、残りの件に行がない）は `incomplete`（確認が済んでいない保険がある）。
5. 選択なし：数えるのは2・3で残ったすべての行。`not_verified` が1つでもあれば `not_verified`、なく `verified` があれば `verified`、行がなければ `none`。選択なしの受付は、受付一覧の `insuranceSelected = false` で別に分かる（6.4節）ので、「確認済み」だけを頼りに会計まで進むことはない。

規則の表（11.1節の単体の試験はこの表をそのまま置く。M は主保険、P は公費、A・B は主保険の別の件。「無印・主」「無印・公」は保険を指さない行と、その `target_kind`）：

| # | 資格確認の行（`sequence` の順） | 今の選択 | まとめ | 確かめること |
| --- | --- | --- | --- | --- |
| 1 | なし | なし | `none` | 行がなければ未記録 |
| 2 | M `verified` → P `not_verified` | M・P | `not_verified` | 公費の確かめられなかったことが一覧に出る |
| 3 | 2 の後に P `verified` | M・P | `verified` | 同じ件の後の行が勝つ |
| 4 | 無印・公 `not_verified` → M `verified` | M | `not_verified` | 種類の違う後の行では、保険を指さない行を解かない（コードの必須 M1） |
| 5 | 4 の後に、P を #90 で記録して選び、P `verified` | M・P | `verified` | 同じ種類の、選んだ件の後の行で解ける |
| 6 | 無印・主 `not_verified` → M `verified` | M | `verified` | 保険証を忘れて後で持ってきた、を確認済みにする（前の規則の2の目的は保つ） |
| 6' | 6 と同じ | なし | `verified` | 選択なしでも、同じ種類のどの件の後の行でも解ける |
| 7 | A `not_verified`（期限切れの保険証）→ B を #90 で記録、B `verified` | B | `verified` | 選んでいない件の「確認できなかった」は数えない（臨床安全の必須1の (a)） |
| 7' | 7 と同じ | なし | `not_verified` | 選ぶまでは A の「確認できなかった」が出る。選べば 7 になる |
| 8 | 無印・主 `not_verified` → P `verified` | M・P | `not_verified` | 公費の「確認済み」で主保険の「確認できなかった」を消さない（臨床安全の必須1の (b)） |
| 9 | 無印・公 `not_verified` → P `verified` | M・P | `incomplete` | 選んだ M を一度も確かめていないので「確認済み」にしない（臨床安全の必須1の (b)） |
| 10 | A `verified`（選んでいない古い件） | M | `none` | 選んでいない件の「確認済み」で、選んだ件を確認済みにしない（臨床安全の必須1の (b)） |
| 11 | M `verified` | M・P | `incomplete` | 選んだ件の一部だけ確かめた |
| 12 | M `verified` → M `not_verified` | M | `not_verified` | 同じ件の後の行が勝つ（後で確かめられなかったと分かった） |
| 13 | M `verified` → 無印・主 `not_verified` | M | `not_verified` | 保険を指さない行は、それより前の行では解けない |
| 14 | M `verified` の後に選び直して M2 だけを選ぶ | M2 | `none` | 選び直しでまとめが変わる。受付1件で M の行は並ぶ |

- 選び直し（14）でまとめが「確認済み」から「未記録」に変わるのは、選んだ保険を確かめていないことをそのまま出すため。前の版では「職員に見えない変化」として避けたが、変わるのは受付一覧の印で、職員はそこで「確かめていない」と読める。確かめていない保険で「確認済み」と出るほうが害が大きい（臨床安全の必須1）。
- 選んだ件が取り消された・古い版になったことは、このまとめに入れない（件の ID で数える。受付一覧で Patients を呼ばない）。受付1件の応答の `insuranceRetracted`・`isCurrentVersion` で出す（6.4節、9.3節の HZ-145）。
- `incomplete` は受入条件の「確認できなかった」とは別の状態だが、画面では「確認済み」と見分けがつく出し方にする（13節への申し送り）。

### 6.4 受付1件・受付一覧に足すもの

`GET /api/encounters/{encounterId}`（`appointment.manage.view`）に足す：

- `insuranceSelection`：今の選択（なければ `null`）。6.1節の応答と同じ項目に、各版の `isCurrentVersion`・`insuranceRetracted`（`CheckVersionsAsync(受付の患者, …)`）と `validity` を足す。選んだ後に保険が直された・取り消されたことを画面が出す（9.3節の HZ-145）。
- `eligibilityChecks`：受付の資格確認の行すべて（`sequence` 順。職員の表示名つき）。
- `eligibility`：6.3節のまとめ。
- 職員が `insurance.record.view` を持たない（設定で外した）ときは、`insuranceSelection` と `eligibilityChecks` を `null` にし、`eligibility` だけを返す（PR #650 のコードレビューの R3）。6.1・6.2節で選ぶ・記録することを拒む職員に、選んだ件・版の ID や確かめた件を見せない。まとめの符号は保険を特定しないので、受付一覧と同じく返す。既定の職種では `appointment.manage.view` を持つ者はみな `insurance.record.view` を持つので、ふだんは起きない。

`GET /api/encounters?serviceDate=`（受付一覧）の行に足す：

- `eligibility`：6.3節のまとめ（`none`・`verified`・`not_verified`・`incomplete`）。
- `insuranceSelected`：今の選択に中身が1件以上あるか（真偽）。

受付一覧は Reception の表だけで決める（行ごとに Patients を呼ばない）。選んだ版が古いかは一覧に出さない（行ごとに Patients を呼ぶことになる。受付1件で出す）。

### 6.5 受付の取消・予約・会計連携との関係

- 受付を取り消しても、選択と資格確認の行は残る（追記だけ）。取消の後は 6.1・6.2 とも 409 `encounter-cancelled`。
- 予約から作った受付も、レセコンの受付から作った受付（`billing-link-m3.md` 6.4.1）も、作った後に同じ API で選ぶ。予約に保険は持たない。
- 「会計待ち」「会計済み」の受付でも選び直せる。M3 の来院の送信は保険を送らないので、送った後の選び直しは会計連携に影響しない。組合せ番号を送るチケットで、送った後の選び直しの扱い（送り直しの印など）を決める（10節・12節の2）。

## 7. API・権限・監査

### 7.1 API

| API | 操作の権限 | 内容 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/insurance-selections` | `appointment.manage` と `insurance.record.view` | 6.1節 |
| `POST /api/encounters/{encounterId}/eligibility-checks` | `appointment.manage` と `insurance.record.view`（Patients の確かめの記録は `insurance.record` も持つときだけ） | 6.2節 |
| `GET /api/encounters/{encounterId}`（既存） | `appointment.manage.view` | 6.4節の項目を足す |
| `GET /api/encounters?serviceDate=`（既存） | `appointment.manage.view` | 6.4節の項目を足す |

候補の保険の一覧は、#90 の `GET /api/patients/{patientId}/insurances`（`insurance.record.view`。閲覧の記録を残す）を画面がそのまま使う。期間の判定は画面にも同じ規則が写してある（`insurance.md` 7.1節）。受付の側に候補の読みの口を作らない（保険の中身を返す口を増やさず、閲覧の記録の場所を1つにする）。

共通の決まりは `visit-flow.md` 7節のとおり（判定の順、ProblemDetails、本文・ログに値を写さない、偽造リクエスト対策、患者情報を返す応答は監査のコミットの後）。

職種ごとの結果（既定の `PermissionTable`。REQ-701 の表は変えない）：

| 職種 | 選ぶ・資格確認を記録する | Patients の確かめの記録 |
| --- | --- | --- |
| 医事職員 | できる | 足す |
| 看護師 | できる | 足さない（`insurance.record` を持たない。3.5節） |
| 医師 | できる（`appointment.manage` ○、保険 閲） | 足さない |
| 管理栄養士・管理者 | 403 | — |

### 7.2 監査

| 符号 | 患者ID | 対象（`AuditTargetType` に足す） | いつ |
| --- | --- | --- | --- |
| `reception.insurance_selected` | 受付の患者 | `encounter_insurance_selection`（足した選択） | 6.1節。`insurance-not-available` のときは結果「拒否」、対象は受付（`encounter`） |
| `reception.eligibility_checked` | 受付の患者 | `encounter_eligibility_check`（足した行） | 6.2節。拒否は同上 |
| 既存の `patient.insurance_verified` | 受付の患者 | `insurance_verification` | 6.2節の8（Patients の口が積む） |

- 監査に保険者番号・記号・番号、保険の ID の並びを入れない（REQ-704 の2）。中身は対象の行から辿れる。
- 二重送信の 200 は監査を足さない。

### 7.3 患者情報を返す応答（lessons「閲覧の記録を前提にする設計」）

| 応答 | 返す患者情報 | 閲覧の記録 |
| --- | --- | --- |
| 6.1・6.2 の 201・200 | 保険の件・版の ID、種類、期間の判定（中身の番号・氏名は返さない） | 書き込みの監査が患者IDを持つ。二重送信の 200 は新しく足さない（1回目の監査がある） |
| 6.1・6.2 の 409 | 符号だけ。今の選択・実際の患者を入れない | — |
| `GET /api/encounters/{id}` の足した項目 | 同上と、資格確認の行（職員・日時・方法） | 受付1件の既存の扱い（患者の識別情報を返さない）のまま。保険の中身は返さない |
| 受付一覧の足した項目 | まとめの符号と真偽だけ | 既存の `reception.list_viewed` |

## 8. 書き出し・取り込み（`tenant-export.md`）

- 3つの表を書き出す（全部の列）。形の版を1つ上げる（実装の時点の次の版）。前の版の書き出しは、3つのファイルを0件として読む（受付の保険の選択がない状態は正しい状態なので、知らせは出さない）。
- 目録の `externalReferences` には足さない。`externalReferences` は範囲の外の参照を挙げるもの（`tenant-export.md`）で、保険の4表は形の版13から範囲の中にあるため、`insurance_id`・`insurance_version_id`・`patient_verification_id` は範囲の中の参照として下の (A) で確かめる（PR #657 で実装に合わせて直した。元は足すと書いていた）。
- (A) モジュールをまたぐ参照（取り込みで確かめる）：
  - 選択の中身の各版：`CheckVersionsAsync(受付の患者, 版)` で辞書にあり、件が `insurance_id`、種類が `kind` と一致する（今の版である必要はない）。違えば拒む（`reception.insurance_selection_reference_invalid`）。
  - 資格確認の `insurance_id`：`GetAsync(受付の患者, 件)` が `null` でなく、件の種類が行の `target_kind` と一致する（`reception.eligibility_check_reference_invalid`）。
  - `patient_verification_id`：Patients の確かめの記録の行で、患者・件が同じで、記録した職員・方法が資格確認の行と一致する。確かめた日は比べない（5.3節：「確かめた日」はアプリの時計、`checked_at` は DB の時計で、日付の変わり目で1日ずれうる。PR #650 のコードレビューの R1）（`reception.eligibility_check_verification_mismatch`）。Patients に読みの口がなければ、実装で `IPatientInsuranceDirectory` に患者と組で引く読み（`GetVerificationAsync(PatientId, Guid)`）を足す（件の ID だけで引く口を作らない、`insurance.md` 7.1節の決まりのまま）。
- (B) 通常の書き込みのアプリの判断で、DB の制約にないもの：

| 判断 | 取り込みで |
| --- | --- |
| 選択・資格確認は、その時点で `appointment.manage` と `insurance.record.view` を持つ職員 | `appointment.manage` だけを確かめる（`role.not_held_at_time`）。取り込みの時点の職種の照合（`StaffRoleTimeline`）は閲覧の操作を扱わないため（PR #657）。今の権限の表（`PermissionTable`）では `appointment.manage` を持つ職種（医師・看護師・医事）はみな `insurance.record.view` を持ち、`appointment.manage` に「△」（設定で広げられる）もないので、同じ結果になる。この前提が崩れる変更（表を変える、`StaffRoleTimeline` が閲覧の操作を扱えるようにする）のときに見直す |
| `patient_verification_id` のある行の職員は、その時点で `insurance.record` を持つ | 確かめる（同上。Patients の側の 8.2節の (B) と同じ規則を両側で） |
| 公費の位置は1から欠けずに続く | 確かめる（`reception.insurance_selection_position_gap`） |
| 取消の後の受付に選択・資格確認を足さない | 確かめない。この判断は `encounter_state` のロックで決まる順で、行の時刻（`selected_at`・`checked_at`）と取消の遷移の `changed_at` はトランザクションの始まりの `now()` なので、ロックの順と逆になりうる（同じ時刻にもなりうる）。比べると、取消より前に正しく通った選択を拒み、正しい書き出しの取り込みが止まる。`tenant-export.md` 3.3節の (B)（受付の2件目の理由）・19節（保険の確かめの時点）で時刻の比べを確かめないとしたのと同じ考え方（PR #650 の臨床安全レビューの必須2）。時刻をロックの順にそろえる手当て（care の `ClosedAtAsync` の形）は、取消の側（Reception の既存の遷移）を直すことになり、それで守れるのは「取消の後に足された」行の細工だけで、選択・資格確認は受付の患者に縛られている（複合の外部キー）ので取り違えの経路でもないため、入れない。値は 7.1節の (1) で比べる |
| 選ぶときは今の版・取り消されていない件 | 確かめない（その時点の判断で、後から版が進むのは正しい） |

## 9. 失敗したとき・誤って使われたときの扱い

### 9.1 一覧

| 場面 | 扱い |
| --- | --- |
| 別の患者の保険の版・件を送る（細工・古いタブ） | 409 `insurance-not-available`。何も書かない。拒否の記録と監査「拒否」 |
| 別の患者の画面から受付に送る（本文の `patientId` が受付と違う） | 409 `record-context-mismatch`。何も書かない |
| 保険を直した後の古い版で選ぶ | 409 `insurance-version-stale` |
| 取り消された保険を選ぶ・確かめる | 409 `insurance-retracted`（確かめられなかったの記録は通す）。確かめの途中（6.2節の6と7の間）に別の端末で取り消されたときも同じ 409 で、何も書かない |
| 2つの端末で同じ受付を同時に選ぶ | ロックの後に `expectedSelectionId` で比べ、後の方は 409 `insurance-selection-conflict` |
| 二度押し | 同じ `requestId` で1回分だけ。中身・職員が違えば 409 `request-id-reused` |
| 取消の受付 | 409 `encounter-cancelled` |
| 看護師が確かめを記録 | 受付の行は残り、Patients の確かめの記録は足さない（`insuranceVerificationRecorded: false`） |
| Patients の口が思わない結果（`NotFound`・`FutureDate`・`RequestIdReused`） | 作業の単位を取り消して 500。受付の行も残らない |
| 期限切れの保険を「確認済み」と記録する | 止めない。応答の `insuranceValidity` で期間外と返し、画面が知らせる（13節） |
| 受付の患者でない `patientId`（`record-context-mismatch`） | 何も書かず、拒否の記録も残さない。受付の既存の口（取消など）と同じ扱い。#90 の `patient-mismatch` は拒否の記録と監査「拒否」を残すので扱いはそろっていないが、何も書かないことは守られている（PR #650 の臨床安全レビューの推奨6。見送り） |
| 監査に書けない | 業務の書き込みも取り消す（ADR-0012） |

### 9.2 ログ

アプリのログに出すのは、相関ID・操作の種類・受付と選択・資格確認の行の ID・結果の分類だけ。保険の ID の並び、番号、患者の情報は出さない。

### 9.3 危険事象（`hazards.md` に足すもの。実装の PR で足す）

`m3-m5-remaining-scope.md` 3節は資格確認の危険事象を HZ-501〜 に入れるとしたが、その範囲は検査の指示・栄養指導の依頼の領域として使われ始めた（`hazards.md` の領域の表）。受付の保険の選択と資格確認は受付の流れなので、HZ-101〜199 に入れる（`insurance.md` 6.2節の HZ-1xx の見込みとも合う）。このPRで `hazards.md` に HZ-143〜146 として足した（一覧の使い方：新しい危険事象に気づいたPRで行を足す。PR #650 の臨床安全レビューの推奨1）。試験の名前は受入テストの PR で確定し、`hazards.md` の「確かめている試験」に書き入れる。

| HZ | 起こりうること | 害 | 対策 | 試験（実装で名前を確定する） |
| --- | --- | --- | --- | --- |
| HZ-143（`insurance.md` の HZ-1xx） | 受付で別の患者の保険を選ぶ | 別の人の保険で請求・処方箋が出る | 受付の行の患者と組でしか保険を引かない（6.1節の8）。409 で何も書かない | `Issue530_HZ_別の患者の保険の版を選ぶと409で選択が増えない`、`…_別の患者の保険を確かめると409で行が増えない` |
| HZ-144（`insurance.md` 6.2節の申し送り） | 期間外・期間の記録のない保険を、期間内と見て受け付ける。期限切れの件を「確認済み」と記録して気づかない | 資格のない保険で受け付け、窓口の負担が誤る・返戻 | 期間の判定を Patients の関数1つで出し、`unspecified` を「期間の記録なし」と別に出す（3.4節）。資格確認の応答にも確かめた件の `insuranceValidity` を返す（6.2節）。画面に写した規則と同じ表の試験 | `Issue530_REQ207_2_受付の診療日で期間外が出る`（境界の日の表）、`Issue530_REQ207_2_期限切れの件を確認済みと記録すると期間外と返る` |
| HZ-145 | 選んだ後に保険が直された・取り消されたのに、受付が古い版のまま使われる | 古い番号で請求・処方箋 | 受付1件の応答の `isCurrentVersion`・`insuranceRetracted`（6.4節）。#90 の確かめ待ち（HZ-014）とあわせて、組合せ番号を送るチケットと処方箋（M3-12）で、使う前に今の版かを確かめる（10節） | `Issue530_保険を直すと受付の選択が古い版と分かる` |
| HZ-146 | 受付の資格確認のまとめが実態と違う。3つの型がある：(i)「確認できなかった」が、別の保険・別の種類の「確認済み」で隠れる（6.3節の表の4・8）、(ii) 選んだ保険を確かめていないのに「確認済み」と出る（表の9・10）、(iii) 解決した受付（期限切れの保険証の後に新しい保険を確かめて選んだ）が「確認できなかった」に固まる（表の7） | (i)(ii)：資格のない受診のまま診察・会計が進む。(iii)：印が毎日出て読まれなくなり、本当の「確認できなかった」を見落とす。偽りの「確認済み」を書かせる圧力になり記録の真正性を損なう | 6.3節のまとめの規則（保険を指さない行は `target_kind` が同じで、数える件を指す後の行でだけ解く。選択があれば選んだ件だけで決め、確かめていない件があれば `incomplete`）と受付一覧の `eligibility`・`insuranceSelected` | `Issue530_REQ104_2_確認できなかった受付が一覧で分かる`、6.3節の規則の表（単体。表の番号ごと） |

## 10. 後で足すものを、作り直しなしに受けられること

- 組合せ番号を送信に載せる（INS-2 の対応と `visit-flow.md` 10.2節）：送信の前に、受付の今の選択の版の組（位置0〜4）で `billing_link.insurance_combination_member` を引き、対応のない組・古い版の組では送らない（REQ-501 の5）。受付の選択は Reception の公開の読み（`IEncounterInsuranceSelectionReader`：受付の ID で今の選択の位置・件・版を返す。患者の識別情報を持たない）を足して BillingLink に渡す。このチケットでは作らない（使う側がまだない）。
- オンライン資格確認の取り込み（REQ-104 の3・4）：資格確認の行に `source`（`manual`・`online_qualification_import`）と取り込みの要求の識別子を足す。`outcome`・`method` の形は変わらない。
- 処方箋（M3-12）が載せる保険：受付の今の選択の版を使う（同じ読みの口）。会計連携と同じく、選んだ版が今の版でない、件が取り消された、選択がない、のどれかのときは、黙って古い番号や空の保険で印刷しない（止めるか、知らせて選び直させるかは M3-12 の設計で決める。PR #650 の臨床安全レビューの推奨3、HZ-145）。→ #541 で決めた（`prescription-slips.md` 3.9、ADR-0056 の決定5）：選択がない・古い版・取り消した件・別の患者の版なら刷らない。保険なしを選んだなら保険の欄を空で刷る。読みの口 `IEncounterInsuranceSelectionReader` は M3-12 で作る。

## 11. どう確かめるか

### 11.1 自動の試験

受入テスト（リスクA）は、テスト担当が実装より先に、この設計メモに沿って書く（`tests/Zero.Api.Tests/Reception/Insurance/`）。名前は `Issue530_<要求>_<条件>` の形。少なくとも：

- REQ-103 の3：主保険1つ・公費2つを選ぶと、位置0・1・2で残る。選び直すと前の選択が残り、今の選択が新しい組になる。空の組で外せる。
- 【患者の照合】：別の患者の保険の版（同じ医療機関）を `medical`・`publicExpenses` に入れると 409 `insurance-not-available`、選択の行が増えず、拒否の記録と監査「拒否」が1件ずつ残る。ない版の ID でも同じ応答（本文が1バイトも違わない）。別の医療機関の版も同じ。本文の `patientId` が受付と違うと 409 `record-context-mismatch`。資格確認でも同じ組を置く。
- REQ-207 の2：診療日が開始日の前日・開始日・終了日・終了日の翌日の版で `validity` が `not_yet_valid`・`within`・`within`・`expired`。期間の記録のない版で `unspecified`。どれも 201（止めない）。
- 古い版で 409 `insurance-version-stale`、取り消した件で 409 `insurance-retracted`、種類の取り違えで 409 `insurance-kind-mismatch`、公費5件で 400。
- 同時：同じ受付に2つの端末が同じ `expectedSelectionId` で選ぶと、片方だけ 201、もう片方 409 `insurance-selection-conflict`。同じ `requestId` の同時送信で選択は1つ、両方が同じ選択を返す。
- REQ-104 の1：`verified`（方法・保険つき）と `not_verified`（保険なし。`targetKind` つき）を記録でき、`checked_by` が記録した職員、`checked_at` がサーバーの時刻。保険を指す行の `target_kind` は件の種類（本文で送れない：`insuranceId` と `targetKind` の両方で 400）。保険を指さない `not_verified` で `targetKind` がないと 400。
- 確かめた件が期限切れ（受付の診療日で）なら、`verified` も 201 で、応答の `insuranceValidity = expired`。
- `TimeProvider` を過去の日に固定しても、医事職員の `verified` が 201 になり、Patients の確かめの記録の日が固定した日（5.3節。`FutureDate` で 500 にならない）。
- 6.2節の6と7の間で件が取り消された場合（試験の差し込み口で、`GetAsync` の後に別の接続で取り消してコミットする）に 409 `insurance-retracted` で、受付の行も Patients の行も増えない。
- REQ-104 の2：`not_verified` の受付が受付一覧で `eligibility = not_verified`。資格確認のない受付は `none`。受付の作成は資格確認なしで通る。API を通した筋書きとして、6.3節の表の4（保険を指さない公費の「確認できなかった」の後に主保険を確かめても一覧が `not_verified`）、7（期限切れの件Aの「確認できなかった」の後に件Bを記録・確かめ・選ぶと一覧が `verified`）、9（選んだ主保険を確かめず公費だけ確かめると `incomplete`）を置く。
- 6.3節のまとめの規則の表（単体）：表の1〜14 をそのまま事例にする（`Issue530_REQ104_2_まとめの規則_<表の番号>_<内容>`）。とくに、コードレビューの必須 M1 の筋書き（表の4）と、臨床安全レビューの必須1の筋書き (a)（表の7）・(b)（表の8・9・10）を落とさない。
- 受付1件で、設定で `insurance.record.view` を外した職員には `insuranceSelection`・`eligibilityChecks` が `null` で、`eligibility` は返る。
- `insurance.md` 12節の4（申し送りの2）：看護師（既定）と、設定で `insurance.record` を外した医事職員で、`verified` を記録すると受付の行は1行増え、`patients.insurance_verification` は1行も増えず、`patient.insurance_verified` の監査も増えない（`insuranceVerificationRecorded = false`）。医事職員（既定）では両方1行ずつ増え、`patient_verification_id` がその行を指す。設定で `insurance.record.view` を外した看護師は 403。
- 管理栄養士・管理者は 403（拒否の記録）。
- 取消の受付に選ぶ・記録すると 409 `encounter-cancelled`。
- 二重送信：同じ `requestId`・同じ中身で 200 と同じ ID、Patients の確かめの記録も1行のまま。中身を変えると 409。
- `zero_app` の接続で3つの表を UPDATE・DELETE・TRUNCATE すると拒まれる。`DatabasePrivilegeRules` の性格の一覧と起動時の確かめに3つの表が入っている。
- DB の CHECK：`verified` で `method`・`insurance_id` が NULL の行、`target_kind` が NULL・知らない値の行、位置0の公費・位置1の主保険、`not_verified` で `patient_verification_id` のある行を所有者の接続で入れると拒まれる（lessons「OR の片方の項が NULL」）。
- 単体：Reception の資格確認の方法の符号の集合が、Patients の `InsuranceVerificationMethod` の符号の集合と一致する。
- 分離の試験（`tenant-isolation.md` 7.4節）に3つの表の事例を足す。
- 書き出し・取り込みの往復の試験に、選択・中身・資格確認を含める。別の患者の版を指す中身を細工した書き出し、資格確認の `target_kind` を件の種類と違えた書き出しが (A) で拒まれ、`insurance.record` を持たない職員の資格確認で `patient_verification_id` のある行を細工した書き出しが (B) で拒まれる。
- 書き出しの往復：受付の取消と同じ時刻（または取消より後の時刻）の選択・資格確認の行を含む書き出しも取り込める（8節の (B) で時刻を比べない。臨床安全レビューの必須2）。
- CASE-01-R2：通し試験 `web/e2e/case01.e2e.ts` の場面2で、P1 の受付に資格確認の行（職員・日時）が残る。（#667 で足した）

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

`scripts/dev-app.sh` で架空の医療機関・架空の患者（主保険1つ（有効期間あり）、期限切れの主保険1つ、公費1つ（期間の記録なし））を使い：

1. 医事職員で受付を作り、続けて保険を選ぶ。期限切れの保険が「期間外」、公費が「期間の記録なし」と出て、選べる。
2. 資格確認を「確認できなかった」（主保険について、保険を指さない）で記録し、受付一覧でその旨が出る。続けて主保険を電子資格確認で記録し、一覧が「確認済み」になり、患者の保険の画面の「最後に確かめた日」が今日になる。公費を選んでいれば、公費を確かめるまで「確認が済んでいない保険がある」と出る。
2'. 別の受付で、公費について保険を指さない「確認できなかった」を記録し、主保険を確かめても一覧が「確認できなかった」のままであることを見る（6.3節の表の4）。
3. 看護師で別の受付に資格確認を記録し、受付の行は残るが、保険の「最後に確かめた日」は変わらず、画面がその旨を知らせる。
4. 患者の保険を直し（#90）、受付1件の画面で選択が古い版と分かる。
5. ブラウザの開発者ツールで、別の患者の版の ID に差し替えて送ると 409 になり、選択が変わらない。

## 12. 未決事項

1. 受付の資格確認で、窓口で確かめた時刻を職員が入れる欄（5.3節）。今は記録した時刻だけ。後から記録することが多いとわかったら、`verified_at`（職員が入れる、今より後は拒む）を足す（表の形は列を1つ足すだけ）。
2. 送った後（会計待ち・会計済み）の選び直しの扱い（6.5節）。組合せ番号を送るチケットで決める。
3. 受付一覧に「選んだ保険が期間外」を出すか（6.4節）。一覧の行ごとに Patients を呼ばずに出すには、選択の行に判定を写す必要がある（3.4節で持たないと決めた理由とぶつかる）。画面の設計（13節）で要ると分かったら、Patients に患者の集まりでまとめて版の期間を読む口を足す案と比べて決める。
4. 公費の上限4件は ORCA の組合せに合わせた【推測】（`insurance.md` 9.1節と同じ）。INS-2 で公開の仕様と照らして直すときは、両方の CHECK を一緒に直す。

## 13. 画面と操作の流れ

仮の画面（PR #657）の申し送り：受付1件を読み込んだとき、今の選択の版のうち候補（#90 の一覧の、有効な件の今の版）にないもの（取り消された件・直されて古くなった版）は、選ぶ欄の初めの値に入れず、外したことを件数で知らせる。古い版を同じ件の今の版に黙って置き換えない（職員が見ていない内容を選んだことになるため）。入れると、外すチェックがないまま送られ、409 を繰り返す（HZ-145。PR #657 のコードレビューの必須 M1・臨床安全レビューの必須1）。

仮の画面（PR #657）の画面の確認（`ux-designer`）の必須 M1〜M5 を受けた申し送り：

- 対話の見出しの下に、受付の行の患者の患者ID・氏名（カナ）・生年月日（満年齢）・性別と「同じ読みの患者あり」の印を出す（UI-3-7。取消の対話と同じ形）。
- 保険の名前に、主保険は保険者番号・記号・番号・枝番・本人／家族、公費は負担者番号・受給者番号と、期間（`YYYY/MM/DD〜YYYY/MM/DD`。期間の記録なしはそう書く）を入れる。同じ保険者番号の別の保険を見分けるため（NFR-027）。
- 候補の一覧は `include=history` で読み、今の選択の行は選んだときの版の番号で出す。直された件は今の版の内容を並べて見比べられるようにし、取り消された件も種類と番号を出す（HZ-145）。選ぶ欄の候補は、これまでどおり有効な件の今の版だけ。閲覧の記録は `include` の有無によらず1回（`insurance.md` 5.6節）。
- 主保険も公費も選んでいないときは［この保険で受け付ける］を押せない。今の選択を外す（空の組を送る。6.1節）のは、別の操作［保険の選択を外す］にし、知らせも「保険の選択を外しました」にする。→ #996 で「保険の選択を外しました。この受付は「保険なし」になります。」に変える（`prescription-slips.md` 17.6。外した後は、保険の欄が空の処方箋が刷れるため）。
- 通信の失敗・サーバーの障害（5xx）では、書けたかどうか分からないと書き、`requestId` を作り直さない（送り直しても二重にならない）。

（画面設計担当 `ux-designer` が足す。受付を作る画面（`visit-flow.md` 14.4節の R2）の続きでの保険の選択（候補は #90 の `GET /api/patients/{patientId}/insurances`、期間外・期間の記録なしの見せ方）、資格確認の記録（方法・確認できなかった、看護師のとき `insuranceVerificationRecorded = false` の知らせ）、受付一覧（R1）の `eligibility`・`insuranceSelected` の見せ方、受付1件での古い版の知らせ。6節の API と応答の形に合わせ、足りない口があれば 6・7節への要望として書く。）

画面の設計への申し送り（設計担当から。PR #650 のレビューを受けて）：

1. 資格確認のまとめは4つ（`none`・`verified`・`not_verified`・`incomplete`）。`incomplete`（選んだ保険のうち、まだ確かめていないものがある）を「確認済み」と見分けがつく出し方にする。`insuranceSelected = false` の受付も見分ける。
2. 保険を持ってこなかった・まだ記録されていない保険について「確認できなかった」を記録するときは、主保険についてか公費についてか（`targetKind`）を必ず選ばせる。既定値で埋めない（誤った種類だと、6.3節のまとめで別の種類の後の行では解けず、同じ種類の行で誤って解ける）。
3. 資格確認の応答の `insuranceValidity` が `expired`・`not_yet_valid` なら、確かめた保険が受付の診療日に期間外であることを知らせる（止めない）。
4. 患者の識別の共通の型（HZ-006・007、#224）：候補の一覧 `GET /api/patients/{patientId}/insurances` は、受付の応答の患者IDで読む（画面が開いている患者の値でなく）。応答の `patientId` が受付の患者と違う応答や、患者を切り替える前に頼んだ遅い応答は捨てる。受付を作った直後に続けて別の患者の受付を作るとき、前の患者の候補を出さない（臨床安全レビューの推奨5。サーバーの 409 が書き込みは止めるが、別の患者の保険が画面に並ぶと職員を惑わせる）。
