# 予約の記録：状態の持ち方と受付との結び付け（構造・データ・API）

- チケット：#306（この設計メモ。実装もこのチケットか、12節の分け方で PM が切るチケット）
- 版：v0.15（2026-12-27）
- 関連する要求：REQ-101（予約の登録と一覧。とくに4・7・8）、REQ-103 の1（予約から受付を作る）、REQ-107（栄養指導の予約。権限の決まりだけ）
- 関連する危険事象：HZ-201・HZ-204（この設計で対策を作る）、HZ-202・HZ-203（M5 の側。この設計は入力の形だけ）、HZ-108（受付の取り違え）、HZ-205（予約の患者の誤りが予約からの受付で伝わる。v0.2 で足した）
- 関連するADR：ADR-0002（モジュールの境界）、ADR-0003（業務データモデルが正本）、ADR-0012（監査・冪等キー）、ADR-0013（表の性格と権限）、ADR-0015（医療機関の分離）、ADR-0023（状態の連動とロックの順）、ADR-0027（診療支援層は FHIR の口からだけ読む）、ADR-0028（書き出しの範囲の表に列を足すとき）、ADR-0029（氏名の持ち方）。この設計で **ADR-0031**（予約の状態の持ち方、受付との結び付け、「受診あり」の正本）を足す
- 根拠の報告：`docs/research/e2-population-management-fhir.md` 2.4節・5節の3と6
- 対になる設計メモ：`docs/specs/visit-flow.md`（受付。とくに 5.1・6.1・6.4・10.1）、`docs/specs/care-followup.md`（M5。とくに 6.2・11.2）、`docs/specs/tenant-export.md`（書き出しの範囲）
- #305（氏名の持ち方）は閉じている。予約は患者の氏名を持たず、表示は `IPatientDirectory.GetBannersAsync`（ADR-0029 の後も同じ口）から作るので、氏名の持ち方の変更の影響を受けない

## 1. 目的と利用場面

予約（REQ-101）を、受診中断の抽出（M5、#273）から患者が漏れない形で作る。実験 E2 で、「来院せず」と「取り消し」を1つの状態にすると、予定日に来なかった患者（S09）を拾えないと分かった（報告 2.4節）。予約の型は業務データモデルを正本にしたまま（ADR-0003）、境界で FHIR R4 の Appointment に、項目を落とさず変換できる形にする。

この設計の中心は次の2つ。

1. 予約の状態の持ち方：予約ごとに「予約済み・来院・受診済み・来院せず・取り消し」を分けて持ち、変更・取消・来院せず・戻しのたびに前の状態と中身、操作した職員、日時を残す
2. 受付との結び付け：受付に `appointment_id` を足し、予約と受付の患者が同じことを DB で守る。受付を取り消したら、予約を来院の前に戻す

| 誰が | いつ・どんな状況で | 何をする |
| --- | --- | --- |
| 医事職員（窓口か電話。患者が目の前にいるか電話の向こう。ノートPC 1366×768 か 1920×1080、キーボード中心） | 診察の後に次の予約を取る、電話で予約を受ける | 患者を開き、日付・時刻・長さ・診療科・担当医・予約の種類・メモを入れて予約する。同じ日に別の予約があれば知らされ、確かめて入れるか止める |
| 医事職員 | 患者から変更・取消の電話 | 予約を開き、日時などを変える、または理由（患者の都合など）を選んで取り消す |
| 医事職員 | 予約の患者が来院した | 予約一覧の行から患者を開き、予約から受付を作る。予約が「来院」になる |
| 医事職員 | 予約の日（の後）に、来なかった予約を片付ける | 「来院せず」にする。取り消しとは別の操作で、一覧でも見分けられる |
| 医事職員 | 「来院せず」にした患者が遅れて来た | 「来院せず」を戻して受け付ける（1つの操作）。戻したことが残る |
| 医事職員 | 予約から作った受付が誤りだった（別の患者の受付を作ったなど） | 受付を取り消す（`visit-flow.md` 6.4）。結び付いた予約は自動で「予約済み」に戻る |
| 医師 | 予約から作った受付の記録を確定する | 受付が「診察終了」になり、予約は「受診済み」になる（医師は予約を意識しない） |
| 診療支援層（M5） | 抽出のとき | 本体の FHIR の口（#308）で Appointment と Encounter を読む。この設計は変換の形（9節）だけを決める |

## 2. 関連する要求と、この設計で満たす場所

| 要求・受入条件 | 内容（要約） | 満たす場所 |
| --- | --- | --- |
| REQ-101 の1 | 日時・担当医・種類・メモで予約を登録 | 5.2 `appointment`・`appointment_event`、7.1 `POST /api/appointments` |
| REQ-101 の2 | 未登録の患者の仮の予約 | **この設計では作らない**。形だけ決める（11節の1） |
| REQ-101 の3 | 日ごと・担当医ごとの予約一覧（時刻・患者ID・氏名・種類・来院済みか） | 7.1 `GET /api/appointments` |
| REQ-101 の4 | 変更・取消・来院せず・戻し・受付の取消による戻しで、前の内容（状態を含む）と職員・日時が残る。どの状態からどこへ移れるか | 5.2 `appointment_event`（中身の全写しを追記）、6.1 の遷移の表（DB の CHECK でも守る） |
| REQ-101 の5 | 同じ患者・同じ日の予約を知らせる（止めない） | 7.1 の 409 `same-day-appointment-exists` と `sameDayAcknowledged` |
| REQ-101 の6 | 枠の長さ・人数を医療機関ごとに設定 | **この設計では作らない**。予約は長さ（分）を1件ごとに持つので、枠の設定は後から既定値として足せる（11節の2） |
| REQ-101 の7 | 5つの状態を分けて持つ。来院せずを取り消し・受付の取消にしない | 5.2 の `to_status`、6.1。受付の `cancelled` は使わない（6.1 の「受付の取消のとき」） |
| REQ-101 の8 | 同じ患者のときだけ結び付ける（保存のときに確かめる）。受付の取消で来院の前に戻す | 5.2 の複合の外部キー（受付 → 予約、予約の出来事 → 受付）、6.3・6.4 |
| REQ-103 の1 | 予約から受付を作ると、担当医・診療科を引き継ぎ、予約が来院になる | 6.3、7.2（`POST /api/encounters` に `appointmentId` を足す） |
| #306 受入条件 4 | Appointment への対応表 | 9節 |
| #306 受入条件 6 | 「受診あり」をどちらで判定するか | 3.6（取り消していない受付。ADR-0031 の決定4） |
| #306 受入条件 7 | HZ-201〜204 の対策と試験 | 10.3（対策の場所）。試験の名前は実装のときに書き入れる |
| #306 受入条件 8 | 予約の画面 | 13節（ux-designer。#376） |
| #306 の PM の回答（#212 の閉じる確かめ2） | 開発用の初期データに医師の2人目を足し、CASE-01 を数え直す（T-02） | 12節の T-4 |

## 3. 比べた案と選んだもの

### 3.1 予約をどのモジュールに置くか

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | Reception に置く（スキーマ `reception`） | 受付と予約の連動（予約から受付、受付の取消で戻す、確定で受診済み）が、すべて Reception の中で閉じる。ADR-0023 のモジュールをまたぐ口を足さずに済み、受付の取消の手順に「別のモジュールを呼ぶ」が増えない。患者の同一性を同じスキーマの複合の外部キーで DB に守らせられる（ADR-0016 はスキーマをまたぐ外部キーを禁じているので、別のモジュールではこれができない）。`visit-flow.md` 10.1 が既に `reception.appointment` を見込んでいる。権限も既存の `appointment.manage`（予約・受付）で、資源の名前も `reception.appointment` |
| B | 予約のモジュール（`Scheduling`）を新しく作る | 予約の枠・資源（診察室・機器）まで広がるなら分ける意味がある。しかし受付と同じ患者かを DB で守れず（スキーマをまたぐ外部キーがない）、アプリの確かめだけになる。受付の取消から予約を戻すには、Reception が口を定め Scheduling が実装する形（ADR-0023 の決定4）になり、ロックの順の約束も増える。今の要求（REQ-101）に枠・資源の管理はない |
| C | 予約を受付の一段目の状態として持つ（受付を予約の時点で作り、状態 `booked` を足す） | 受付の表（追記だけ、患者・日付を書き換えない）では日時の変更を表せない。「来院せず」「取り消し」を受付の状態に足すと、受付の `cancelled`（受付の誤りの取消）と意味が混ざり、まさに REQ-101 の7 が禁じる形になる。#306 の受入条件「M2.5 の受付の表のほかの列は変えない」にも反する |

見直す条件：予約の枠・資源（部屋・機器・職員の勤務）の管理が要求になったとき、枠と資源を別のモジュールに出すかを考える（予約そのものは Reception に残せる）。

### 3.2 予約の状態と中身の持ち方

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 追記だけの出来事の表（`appointment_event`）に、出来事ごとに**状態と中身（日時・担当医・種類・メモ）の全写し**を1行で残し、いまの状態は小さな書き換えられる表（`appointment_state`）に持つ。いまの状態は複合の外部キーで最後の出来事と一致させる | 受付（`visit-flow.md` 3.5）と同じ形で、ロックの対象の行もある。「前の内容（状態を含む）」は1つ前の行を読むだけで分かる（REQ-101 の4）。出来事の種類（`cause`）ごとに「前の状態」「次の状態」が1つに決まるので、遷移の表をそのまま DB の CHECK に書ける（6.1）。前の行とのつながりも外部キーで守れる（5.2） |
| B | 中身の版の表と、状態の遷移の表を分ける | 「ある時点の予約の中身と状態」を知るのに2つの表の時刻を突き合わせることになり、同じ時刻の順が曖昧になる。番号の列が2つになり、いまの状態の行の外部キーも2本になる |
| C | 予約を書き換えられる1行にし、変えるたびにトリガーで履歴の表へ写す | 履歴の正しさがトリガーに頼る（列を足したときの写し漏れ）。ADR-0024 が確定した版で (b) を採らなかった理由と同じ |

出来事の中身は、状態だけを変える出来事（来院せず、取消など）でも前の行から写す。行が少し大きくなるが、予約1件あたりの出来事は数件で、読みが単純になる。

### 3.3 受付との結び付け

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 受付に `appointment_id`（NULL 可）を足し、**受付を作るときだけ**入れる（受付の表は追記だけなので、後から変えない）。外部キー `(tenant_id, appointment_id, patient_id) → appointment (tenant_id, id, patient_id)` で、予約と受付の患者が同じことを DB が守る。予約の側は、来院・受診済みの出来事に結び付いた受付（`encounter_id`）を持ち、外部キー `(tenant_id, encounter_id, appointment_id) → encounter (tenant_id, id, appointment_id)` で「その予約から作った受付」しか指せない | #306 の受入条件と `visit-flow.md` 10.1 のとおり。患者の同一性が2本の外部キーで閉じる：予約の出来事 → 受付（その予約から作ったもの）→ 予約（同じ患者）。受付の取消は受付の表を変えない（状態の表に遷移を足すだけ）ので、取り消した受付の `appointment_id` は残り、「この受付はこの予約から作られ、取り消された」が記録として残る |
| B | 結び付けの表（結び付け・外しを追記）を別に持つ | 後から結び付ける・付け替えるができる。しかし受付の `appointment_id` と並んで「どの予約か」の記録が2か所になり、食い違いうる。#306 の受入条件（受付に `appointment_id`）とも合わない |
| C | 予約の側だけが受付を指す | 受付の表を変えずに済むが、受付から予約を引くのに予約の出来事を探すことになる。FHIR の `Encounter.appointment`（care-followup.md 11.2 で要る）を受付の行から作れない |

A の制約：**予約なしで作った受付に、後から予約を結び付けることはできない**。予約のある患者を予約なしで受け付けてしまったときは、記録がなければ受付を取り消して予約から作り直す。記録があれば予約は「予約済み」のまま残る（予定日を過ぎたら職員が判断して「来院せず」にするか、そのままにする）。M5 は、予約の状態でなく、予約の日以後の取り消していない受付があるかで「果たした」を判定する（care-followup.md 6.2）ので、この予約が「来院」になっていなくても、来た患者を受診中断として拾うことはない（逆に、来ていないのに「受診あり」に見える側には倒れない）。後から結び付ける操作は 11節の3。

### 3.4 「受診済み」に進める契機

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 結び付いた受付が「診察終了」になったとき（医師の記録の確定。`visit-flow.md` 6.1 の `record_finalized`）に、予約を「受診済み」にする | 「受診済み」が「医師が診て記録を確定した」と同じ意味になる。受付の取消は「診察終了」より前にしかできない（6.4）ので、「受診済み」の予約の受付が取り消されることは今の規則では起きない（取消で戻すのは「来院」からだけでよい）。Reception の中の遷移（`RecordFinalizedAsync`）に足すだけで、Records は何も知らない |
| B | 送信（会計待ち）のとき | 会計連携を使わない医療機関や、送信を後回しにした日に「受診済み」にならない。予約の意味が会計の手順に引きずられる |
| C | 受付のときにすぐ「受診済み」にし、「来院」を持たない | REQ-101 の7 の5つの状態を満たさない。来院したが診察の前に帰った・受付を取り消した場面を表せない |

栄養指導・検査のみの予約で、医師の記録を確定しない受付は「来院」のままになる。これらの「受診済み」の契機は、栄養指導の記録・検査の流れ（M3 の後半、REQ-107）を作るときに足す（11節の4）。M5 は予約の状態でなく受付で判定する（3.6）ので、「来院」のままでも抽出から漏れない。

### 3.5 「来院せず」にする方法

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 職員の操作で付ける。予約の日（Asia/Tokyo の日付）が今日以前の「予約済み」の予約にだけ付けられる | 「来なかった」の判断を人が行い、操作した職員が残る（REQ-101 の4）。未来の予約を「来院せず」にする誤りを止める（それは取り消し） |
| B | 日の終わりに自動で付ける | 遅れて来た・別の受付で来た患者を機械が「来院せず」にしてしまい、戻しの操作が増える。背景の処理の置き場所も決まっていない（`visit-flow.md` 13節の6） |

予約の日を過ぎても「予約済み」のままの予約は、一覧で「予約日を過ぎて未処理」と分かるようにする（API の項目 `overdue`。7.1）。M5 は「予約済み」のまま過ぎた予約も「数える予定」として扱い、受付で果たしたかを見る（care-followup.md 6.2）ので、未処理のままでも抽出から漏れない。

### 3.6 「受診あり」をどの記録で判定するか（HZ-204、REQ-101 の8）

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | **取り消していない受付**を正本にする。FHIR の境界では、受付は Encounter（`appointment` の参照つき）になり、取り消した受付は数えない状態（`entered-in-error`）で出す（9.2） | care-followup.md 6.2 が既に「数える受診（Encounter）」で判定すると決めている。受付は記録の確定・会計連携とも連動する来院の正本で、予約から作ったものも予約なしのものも同じに数えられる。予約の状態が誤っていても（3.3 の未結び付け、3.5 の未処理）、来院の判定は受付で決まる |
| B | 予約の状態（来院・受診済み）を正本にする | 予約なしの来院を数えられない。予約の状態を誤って進めると、来ていない患者が「受診あり」になる（HZ-204 の害そのもの） |

予約の状態は「予定」の事実（いつ予定され、来なかったか・取り消したか）として使い、来院の有無は受付で決める。2つの記録が食い違わないよう、予約の「来院」「受診済み」は、取り消していない受付が結び付いているときだけになるようにする（6.2 の不変条件。DB の外部キーと、Reception の中の同じトランザクションでの遷移で守る。ただし予約が既に想定外の状態のときの受付の取消は、14節の8により予約を変えずに通すので、食い違いが残りうる。監査で知らせ、取り込みでも拒まない）。M5 は、予約が `fulfilled` でも果たした受付がなければ果たしていないとする（care-followup.md 6.2、E2 の S21）ので、仮に食い違っても安全な側（拾う側）に倒れる。

## 4. モジュールと責任

### 4.1 置き場所

`Zero.Modules.Reception`（スキーマ `reception`）に予約を足す。依存の向き（`visit-flow.md` 4.1）は変えない。Reception が使う他のモジュールの口は、既にある `IPatientDirectory`（患者の実在、表示、同一人物の疑いの印）と `IStaffDirectory`（担当医の確かめ）だけ。

### 4.2 公開する型とメソッド

ADR-0002・0016 のとおり、中は `internal` にし、次だけを公開する。

- `readonly record struct AppointmentId`（`IGuidIdentifier`。`EncounterId` と同じ形）
- `enum AppointmentStatus { Booked, Arrived, Fulfilled, NoShow, Cancelled }`（DB では 5.2 の符号の文字列）
- `enum AppointmentKind { Consultation, TestOnly, NutritionGuidance }`（予約の種類。5.2）
- `enum AppointmentCancelReasonKind { PatientRequest, Clinic, EnteredInError, Other }`
- `EncounterSummary` に `AppointmentId?` を足す（`IEncounterDirectory.GetAsync` の結果。受付の表の `appointment_id` を返すだけ）
- `IAppointmentDirectory`（読み取り。#308 の FHIR の変換が使う）：（#417 で `IStandardApiAppointmentReads` に置き換えた。FhirApi だけが参照してよい型で、患者ごとの読み `ListForPatientAsync` と複数の患者の読み `ListForPatientsAsync` を持つ。`fhir-read-batch.md` 4.2）
  - `Task<AppointmentSnapshot?> GetAsync(AppointmentId, ct)`
  - `Task<IReadOnlyList<AppointmentSnapshot>> ListForPatientAsync(PatientId, DateOnly from, DateOnly? to, ct)`
  - `AppointmentSnapshot` は、9.1 の対応表の左側の項目をそのまま持つ（予約ID・患者ID・いまの状態・診療日・開始時刻・長さ・診療科（ID・符号）・担当医の `StaffId`・種類・取消の理由の種類と文・メモ・作った時刻・最後の出来事の番号と時刻・結び付いた受付）
  - この口は操作の権限も患者ごとの閲覧の記録も確かめない（医療機関の分離だけが効く）。呼ぶ側（#308 の FHIR の口）が、操作の権限・患者単位の認可・閲覧の記録を受け持つ（v0.4。PR #341 のセキュリティのレビューの推奨3）
- 予約を書き込む公開の口は作らない。予約の操作は Reception の API（7節）だけから行い、他のモジュールから予約の状態を変える道を置かない（受付の取消・確定による連動は Reception の中で閉じる。3.1）

## 5. データモデル

共通の決まりは `visit-flow.md` 5節のまま（医療機関の分離、`tenant_id` を先頭に含む一意制約と外部キー、`NO ACTION`・`RESTRICT`、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId` から）。

### 5.1 表と権限

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `reception.appointment` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.appointment_event` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.appointment_state` | 保存期間あり（いまの状態。ロックの対象） | SELECT、INSERT、UPDATE |
| `reception.encounter`（既存） | 確定版・保存期間あり（変えない） | SELECT、INSERT（変えない） |

性格 `finalized` の表を2つ足すので、関門のファイル（`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る（`visit-flow.md` 5節と同じ扱い）。

`appointment_state` は UPDATE を与えるので、`tenant_id`・`appointment_id` の書き換えを所有者のトリガーで拒む（`visit-flow.md` 5節の表に行を足す。`encounter_state` と同じ形）。

### 5.2 列と制約

`reception.appointment`（予約の同一性。1件1行、変えない）

| 列 | 型 | 制約 | アプリの型 |
| --- | --- | --- | --- |
| `id` | `uuid` | 主キー | `AppointmentId` |
| `tenant_id` | `uuid` | 非NULL | `TenantId` |
| `patient_id` | `uuid` | 非NULL | `PatientId`（作るときに `IPatientDirectory` で実在を確かめる） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` | |
| `created_by` | `uuid` | 非NULL | `StaffId` |
| `identity_link_acknowledged` | `boolean` | 非NULL | 同一人物の疑いの印を示されて、この患者で予約すると選んだか（受付の同じ列と同じ意味） |
| `create_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, created_by, create_request_id)` | 二重送信の鍵 |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, id, patient_id)`（受付から予約と患者の組で指すため）。
- 患者は予約の同一性の一部で、変えない。患者を誤った予約は取り消して（理由 `entered_in_error`）、正しい患者で作り直す。患者を変える操作を置かないのは、変更の出来事で別の患者に付け替わる道を作らないため（HZ-204 の (a) の別の形）。

`reception.appointment_event`（予約の出来事。追記だけ。出来事ごとに状態と中身の全写し）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `appointment_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, appointment_id) REFERENCES reception.appointment (tenant_id, id)` |
| `sequence` | `integer` | 非NULL、`CHECK (sequence >= 1)`、`UNIQUE (tenant_id, appointment_id, sequence)` |
| `previous_sequence` | `integer` | `CHECK ((sequence = 1 AND previous_sequence IS NULL) OR (sequence > 1 AND previous_sequence IS NOT NULL AND previous_sequence = sequence - 1))`（2つ目の項の `IS NOT NULL` を省かない。表の下の注） |
| `from_status` | `text` | `CHECK ((previous_sequence IS NULL) = (from_status IS NULL))` |
| `to_status` | `text` | 非NULL、`CHECK (to_status IN ('booked','arrived','fulfilled','noshow','cancelled'))` |
| `cause` | `text` | 非NULL。`(cause, from_status, to_status)` の組を 6.1 の表の8つに限る CHECK。書き方は表の下の注のとおり（`from_status` が NULL の1件目を別の項にする） |
| `service_date` | `date` | 非NULL（予約の日。Asia/Tokyo の日付） |
| `start_time` | `time` | 非NULL、`CHECK (date_part('second', start_time) = 0)` |
| `duration_minutes` | `integer` | 非NULL、`CHECK (duration_minutes BETWEEN 5 AND 480)` |
| `department_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, department_id) REFERENCES reception.department (tenant_id, id)` |
| `attending_physician` | `uuid` | NULL 可（`StaffId`。入れるときは `IsActivePhysicianAsync` で確かめる） |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('consultation','test_only','nutrition_guidance'))` |
| `memo` | `text` | `CHECK (memo IS NULL OR char_length(memo) BETWEEN 1 AND 500)` |
| `encounter_id` | `uuid` | `FOREIGN KEY (tenant_id, encounter_id, appointment_id) REFERENCES reception.encounter (tenant_id, id, appointment_id)`。`CHECK ((to_status IN ('arrived','fulfilled')) = (encounter_id IS NOT NULL))` |
| `cancel_reason_kind` | `text` | `CHECK (cancel_reason_kind IN ('patient_request','clinic','entered_in_error','other'))`。`CHECK ((cause = 'cancelled') = (cancel_reason_kind IS NOT NULL))` |
| `reason` | `text` | `CHECK (reason IS NULL OR char_length(reason) BETWEEN 1 AND 200)`。`CHECK (reason IS NULL OR cause IN ('cancelled','noshow_reverted','changed'))`。`CHECK (cancel_reason_kind IS DISTINCT FROM 'other' OR reason IS NOT NULL)`（種類 `other` なら非NULL） |
| `changed_at` | `timestamptz` | 非NULL、既定 `now()` |
| `changed_by` | `uuid` | 非NULL（`StaffId`） |

`previous_sequence` の CHECK の書き方（v0.3。PR #341 のコードのレビュー（2回目）の必須1）：v0.2 までの `(sequence = 1 AND previous_sequence IS NULL) OR previous_sequence = sequence - 1` は、`sequence >= 2` で `previous_sequence` が NULL の行で「偽 OR NULL」が NULL になり、CHECK は NULL を通す。そうすると `from_status` も NULL にでき（`from_status` の CHECK を満たす）、`cause` の CHECK の1つ目の項（`created`・`booked`）を満たし、つながりの外部キーも `MATCH SIMPLE` で照らされない。来院せずの予約に `sequence = 3`・`previous_sequence = NULL`・`created`・`booked` を足すと、理由つきの戻し（`noshow_reverted`）を通らずに予約済みに戻る（HZ-201 の対策が、アプリの前の番号の入れ忘れで破れる）。2つ目の項に `sequence > 1 AND previous_sequence IS NOT NULL` を入れると、どの項も NULL にならない（`sequence` は非NULL）。この形で、「2件目以降の行は必ず `previous_sequence` と `from_status` を持ち、つながりの外部キーで照らされる」と「1件目の行だけが `from_status` を NULL にでき、`cause` の CHECK の1つ目の項に当たる」が成り立つ。

ほかの CHECK も、NULL になれる列を NULL にした行で結果が NULL にならないか（なっても意図どおりか）を見直した（v0.3）：`from_status`・`encounter_id`・`cancel_reason_kind` の「両方の有無を揃える」CHECK は `IS NULL`・`IS NOT NULL` と非NULLの列の比べだけで NULL にならない。`cancel_reason_kind IN (…)`、`memo`・`reason` の長さは、NULL のとき素通りするのが意図（入れないことを許す）で、入れないことを許さない場面は別の CHECK（`cause = 'cancelled'` との対応、`IS DISTINCT FROM 'other'`）で止める。`reason` の「種類 `other` なら非NULL」は `cancel_reason_kind <> 'other' OR …` と書くと種類が NULL の行で NULL になる（取消でない行なので通ってよいが、意図が読み取りにくい）ので、`IS DISTINCT FROM` で書く。

確かめ（v0.3）：5.2 の `appointment_event` の CHECK（`tenant_id`・時刻・診療科などを除き、上の CHECK とつながりの外部キーをそのまま写したもの）を開発DB（PostgreSQL 17.12）の一時表に当て、次を確かめた。拒まれた：レビューの例（`created`・`marked_noshow` の後の `sequence = 3`・`previous_sequence = NULL`・`created`・`booked`）、`(sequence, previous_sequence)` が `(1, 0)`・`(3, 1)` の行、2件目以降で `from_status` が NULL の行、1件目で `from_status` が入った行、`arrived` で受付が NULL の行、取消で理由の種類が NULL の行、取消でない行の理由の種類、種類 `other` で理由が NULL の行、`created` に理由がある行、空のメモ。通った：`created` → `marked_noshow` → `noshow_reverted`、`created` → `cancelled`（種類 `other` と理由つき、種類 `clinic` で理由なし）。

`cause` の CHECK の書き方（v0.2。PR #341 のコードのレビューの必須1）：行の比べ `(cause, from_status, to_status) IN ((…), …)` に `from_status` が NULL の組（`('created', NULL, 'booked')`）を入れて書かない。`from_status` が NULL の行では比べの結果が NULL になり、CHECK は NULL を通すので、1件目の出来事が `cause` と `to_status` に関係なく素通りする（PostgreSQL 17 の一時表で、`sequence = 1`・`from_status = NULL`・`cause = 'cancelled'`・`to_status = 'cancelled'` が通ることをレビューが確かめた）。1件目を別の項に分けて、次の形で書く：

```sql
CHECK (
  (from_status IS NULL AND cause = 'created' AND to_status = 'booked')
  OR (from_status IS NOT NULL AND (cause, from_status, to_status) IN (
    ('changed', 'booked', 'booked'),
    ('arrived', 'booked', 'arrived'),
    ('fulfilled', 'arrived', 'fulfilled'),
    ('marked_noshow', 'booked', 'noshow'),
    ('noshow_reverted', 'noshow', 'booked'),
    ('cancelled', 'booked', 'cancelled'),
    ('encounter_cancelled', 'arrived', 'booked'),
    ('encounter_cancelled', 'fulfilled', 'booked')))  -- #422 で足した（record-corrections.md 6.6）
)
```

2つ目の項の `IN` の中には NULL を含む組がないので、2つ目の項が NULL になるのは `from_status` が NULL のときだけで、そのときは `from_status IS NOT NULL` が偽なので項全体が偽になる。`cause`・`to_status` は非NULL。この形を開発DB（PostgreSQL 17.12）の一時表に当て、1件目の `('cancelled', NULL, 'cancelled')`・`('marked_noshow', NULL, 'noshow')`・`('created', NULL, 'arrived')` が拒まれ、2件目の `('created', 'booked', 'booked')`・`('marked_noshow', 'booked', 'cancelled')` も拒まれ、`created` → `marked_noshow` → `noshow_reverted` の並びが通ることを確かめた（v0.2）。`sequence = 1` と `from_status IS NULL` の対応は、`previous_sequence` の CHECK（v0.3 の形）と `from_status` の CHECK の2つから従う（前の注）。M3 で組を足すとき（6.1 の最後の `encounter_reverted`）も、2つ目の項の `IN` に足す。


- `FOREIGN KEY (tenant_id, appointment_id, previous_sequence, from_status) REFERENCES reception.appointment_event (tenant_id, appointment_id, sequence, to_status)`：前の出来事の「次の状態」が、この出来事の「前の状態」と一致する。1件目は `previous_sequence` が NULL なので照らされない（`MATCH SIMPLE`）。参照先に `UNIQUE (tenant_id, appointment_id, sequence, to_status)` を置く。
- `UNIQUE (tenant_id, appointment_id, sequence, to_status, service_date)`（いまの状態の行からの外部キーの参照先）。
- 中身の写し（状態だけを変える出来事で、日時などを前の行と同じにすること）は、アプリが前の行から写す。DB では守らない（守る CHECK は行をまたげない）。代わりに 11.1 の試験と、6.2 の不変条件の試験で確かめる。
- `memo` と `reason` は患者に関わる文なので、ログ・監査ログ・例外の文言に出さない（8.3）。

`reception.appointment_state`（いまの状態。予約ごとに1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 主キーの一部 |
| `appointment_id` | `uuid` | 主キーの一部、`FOREIGN KEY (tenant_id, appointment_id) REFERENCES reception.appointment (tenant_id, id)` |
| `status` | `text` | 非NULL |
| `service_date` | `date` | 非NULL（一覧を日付で引くため） |
| `last_sequence` | `integer` | 非NULL |
| `updated_at` | `timestamptz` | 非NULL |

- `FOREIGN KEY (tenant_id, appointment_id, last_sequence, status, service_date) REFERENCES reception.appointment_event (tenant_id, appointment_id, sequence, to_status, service_date)`：いまの状態と予約の日が、最後の出来事と一致する。
- 索引：`(tenant_id, service_date)`（日ごとの一覧）。
- 出来事を足すときは、同じトランザクションで「出来事の行を足す → この行を `last_sequence + 1` に変える」。更新の条件に `last_sequence = <読んだ値>` を入れ、1行も変わらなければ不具合として例外（`encounter_state` と同じ）。
- `zero_app` に DELETE を与えない。

`reception.encounter` に足す列（ほかの列は変えない。#306 の受入条件）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `appointment_id` | `uuid` | NULL 可。`FOREIGN KEY (tenant_id, appointment_id, patient_id) REFERENCES reception.appointment (tenant_id, id, patient_id)` |

- 一意：`UNIQUE (tenant_id, id, appointment_id)` を足す（予約の出来事からの外部キーの参照先）。
- 外部キーは `MATCH SIMPLE`（既定）なので、`appointment_id` が NULL の受付（M2.5 の既存の行、予約なしの受付）は照らされない。既存の行はすべて NULL で、移行で値を入れない。
- 移行は所有者が `ALTER TABLE … ADD COLUMN` で行う。`zero_app` の権限（SELECT、INSERT）は変えない。

挿入の順は「予約 → 受付（予約を指す）→ 予約の出来事（受付を指す）」で、外部キーを遅らせる（`DEFERRABLE`）必要はない。

### 5.3 書き出しの範囲（ADR-0028）

`reception` は書き出しの v1 の範囲にあるので、`reception.encounter` に列を足すときはその列の扱いを決める（ADR-0028 の影響、`tenant-export.md` 7.1 の (2)）。決定：

- `reception.appointment`・`reception.appointment_event` は**書き出す**、`reception.appointment_state` は**作り直す**（最大の番号の出来事から。`encounter_state` と同じ）。`reception.encounter` の `appointmentId` は**書き出す**。書き出しの形の版を上げる（`tenant-export.md` 5.4）。
- 取り込みで確かめること（`tenant-export.md` 3.3 に足す）：予約の患者が実在する、出来事の番号が1から欠けずに続き `(cause, from_status, to_status)` が 6.1 の8つのどれか（DB の CHECK と外部キーでも止まる）、受付の `appointmentId` の予約の患者が受付の患者と同じ（外部キーでも止まる）、来院・受診済みの出来事の受付がその予約から作った受付である（外部キー）。これらに反するファイルは取り込み全体を拒む。
- 取り込みで**拒まずに入れ、知らせる**こと（v0.7。352周の決定、14節の8）：いまの状態が「来院」「受診済み」で、最後の出来事の受付が取り消されている予約（6.2 の 1(c) に反するもの）。14節の8の決定で、予約が想定外の状態のときの受付の取消は予約を変えずに通すので、この形は業務の道でも残りうる。取り込みは予約・受付をファイルのとおりに入れ（直さない）、標準出力に、予約のIDと規則の符号 `reception.appointment_encounter_cancelled` だけを出す（値・患者情報・取消の理由は出さない。`tenant-export.md` の出力の決まり）。理由：復元・移行は障害のときに最後に頼る道で、正本でない予約1件のために医療機関の全記録を戻せなくするのは14節の8の趣旨と逆になるため（PR #370 の臨床安全のレビューの必須1）。細工への守りは、上の外部キー（予約と受付の患者が同じこと、来院・受診済みの出来事の受付がその予約から作った受付であること）で残る。M5 は受診の有無を取り消していない受付で決める（3.6）ので、この予約は安全な側（拾う側）に倒れる。
- 取り込みの順：予約 → 受付 → 予約の出来事 → 受付の遷移 → いまの状態の作り直し。

予約の書き出しは予約の表を作るチケット（12節の T-1）、受付の列の書き出しは結び付けのチケット（T-2）で、それぞれ足す。

## 6. 状態と遷移

### 6.1 遷移の表

状態の符号と画面の名前：

| 符号 | 名前 | FHIR（9.1） |
| --- | --- | --- |
| `booked` | 予約済み | `booked` |
| `arrived` | 来院 | `arrived` |
| `fulfilled` | 受診済み | `fulfilled` |
| `noshow` | 来院せず | `noshow` |
| `cancelled` | 取り消し | `cancelled` |

出来事の種類と、前・次の状態（この8つの組だけを DB の CHECK で許す）：

| `cause` | 前 → 次 | 契機 | 呼ぶ所 | 理由 |
| --- | --- | --- | --- | --- |
| `created` | なし → `booked` | 予約を作る | 7.1 | ― |
| `changed` | `booked` → `booked` | 日時・長さ・診療科・担当医・種類・メモを変える | 7.1 | 任意 |
| `arrived` | `booked` → `arrived` | 予約から受付を作る | 6.3（`POST /api/encounters`） | ― |
| `fulfilled` | `arrived` → `fulfilled` | 結び付いた受付の医師の記録を確定（受付が「診察終了」に進んだとき） | 6.5（`RecordFinalizedAsync` の中） | ― |
| `marked_noshow` | `booked` → `noshow` | 来院せずにする（予約の日が今日以前のときだけ） | 7.1 | ― |
| `noshow_reverted` | `noshow` → `booked` | 来院せずを戻す（遅れて来たなど） | 7.1、または 6.3 の `revertNoShow` | 任意 |
| `cancelled` | `booked` → `cancelled` | 予約を取り消す | 7.1 | 種類は必須、文は種類 `other` のとき必須 |
| `encounter_cancelled` | `arrived` → `booked`、`fulfilled` → `booked`（#422） | 結び付いた受付を取り消した（`fulfilled` からは、記録がすべて取消された「診察終了」の受付の取消。`record-corrections.md` 6.6） | 6.4（受付の取消の中） | ―（受付の取消の理由は受付の遷移に残る） |

- 終わりの状態：`fulfilled`・`cancelled` からは進まない（#422 で、`fulfilled` は記録がすべて取消された受付の取消のときだけ `encounter_cancelled` で `booked` に戻る。出来事の `encounter_id` は、`arrived` からと同じく持たない）。取り消した予約は戻さず、要るなら新しく作る（取り消しの事実を残し、M5 の「取り消して取り直していない」の判定を乱さない）。
- `noshow` から進めるのは戻し（`noshow_reverted`）だけ。来院せずの予約を別の日に取り直すときは、変更でなく新しい予約にする（来院せずの事実を、変更で上書きせずに残すため。HZ-201）。
- `arrived` の予約は変えられない（日時・担当医などを変えるのは `booked` のときだけ）。来院した後に予約の中身を変える業務上の理由がなく、結び付いた受付と予約の日がずれる道を作らないため。
- 受付の `cancelled`（受付の誤りの取消）は、予約の状態としては使わない。受付の取消は、予約を `encounter_cancelled` で `booked` に戻すだけ（REQ-101 の7・8）。
- M3 で受付の手での戻し（`visit-flow.md` 10.1 の `manual`）を足し、「診察終了」から前へ戻せるようにするときは、予約の `fulfilled` → `arrived`（`cause = 'encounter_reverted'`）を同じ CHECK に足す。表の形は変わらない。
  - #545 で足さないことにした（`reception-list-remaining.md` 4.3、ADR-0055）。「診察終了」から「診察中」に戻しても確定した医師の記録は残るので、「受診済み」（医師が診て記録を確定した）の意味は崩れない。再び確定したときは 6.5 の「既に `fulfilled` なら変えない」に当たる。

既にその状態にあるとき（二度押し）：来院せず・戻し・取消で、いまの状態が既に行き先で、最後の出来事が同じ種類・同じ職員で、かつ `last_sequence = expectedSequence + 1`（送った番号のすぐ次の出来事がその操作）なら、変えずに 200 で同じ応答を返す。それ以外は 409 `appointment-changed`（7.3）。判定の順は、(1) この二度押しの判定、(2) `expectedSequence` と `last_sequence` の比べ（違えば 409 `appointment-changed`）、(3) 状態による可否、とする。番号でも結ぶので、ずっと前の同じ職員の同じ操作に当たって 200 になる道はない（v0.2。PR #341 のコードのレビューの推奨2）。

### 6.2 不変条件（DB とアプリで守ること）

1. 予約の状態が `arrived`・`fulfilled` なら、最後の出来事の `encounter_id` が指す受付は、(a) その予約から作った受付で（外部キー）、(b) 予約と同じ患者で（外部キー）、(c) 取り消されていない（アプリ。受付の取消と予約の戻しを同じトランザクションで行う。6.4）。ただし (c) は、予約が既に想定外の状態（不具合・移行のずれ）だったときの受付の取消では保たない：14節の8により取消を通し、予約を変えないので、(c) に反する予約が残りうる。この食い違いは監査 `reception.appointment_inconsistency_detected` とログで知らせ、書き出し・取り込みでもそのまま運ぶ（5.3。拒まない）（v0.7）。
2. 取り消されていない受付のうち、同じ予約を指すものは多くても1つ（アプリ。予約から受付を作るのは `booked` のときだけで、予約の行をロックしてから行う。6.3）。
3. 予約の状態が `booked`・`noshow`・`cancelled` なら、その予約を指す取り消されていない受付はない（アプリ。1・2 と 6.3・6.4 の手順から従う）。
4. 予約の出来事の並びは、番号が1から欠けずに続き、前の「次」が後の「前」と一致し、組が 6.1 の8つのどれか（DB）。

1(c)・2・3 は DB の制約で書けない（受付の取消は受付の状態の表にあり、予約の表から照らせない）。11.1 の順番を変える試験（`design-and-verification.md` 3.5）で、業務の道の操作（想定外の状態を作らない操作）のどの並びでも成り立つことを確かめる。

### 6.3 予約から受付を作る（REQ-103 の1、REQ-101 の8）

`POST /api/encounters`（`visit-flow.md` 7.1）の本文に `appointmentId?` と `revertNoShow?`（既定 false）を足す。`appointmentId` があるとき、1つのトランザクションで：

1. `visit-flow.md` の受付の作成のとおり、`reception.patient_day` の行をロックし、冪等キー（`requestId`）を確かめる。同じキーの送り直しなら1回目の結果を返して終わる。
2. 予約のいまの状態の行（`appointment_state`）をロックする。見えなければ 404 `appointment-not-found`。
3. 予約の患者が本文の `patientId` と違えば 409 `appointment-patient-mismatch`（何も書かない）。画面は、開いている患者と予約の患者が違うことを知らせ、患者を開き直させる。DB の外部キーでも止まるが、ここで先に止めて理由の分かる応答を返す。
4. 予約の日が今日（Asia/Tokyo）でなければ 409 `appointment-not-today`。別の日の予約に結び付けない（翌日に来た患者は、予約を来院せずにし、予約なしで受け付ける）。
5. 状態が `booked` でなければ：`noshow` で `revertNoShow = true` なら、出来事 `noshow_reverted` を足して `booked` にしてから続ける。`noshow` で `revertNoShow` がなければ 409 `appointment-noshow`（画面は「来院せずを戻して受け付けますか」と確かめて送り直す）。`arrived`・`fulfilled` なら 409 `appointment-already-arrived`（結び付いた受付ID を返す。同じ予約から2つ目の受付を作らない）。`cancelled` なら 409 `appointment-cancelled`。
6. 受付を作る（`appointment_id` を入れる）。本文の診療科・担当医を使う（画面が予約の値を初めから入れておく。予約に担当医がなければ職員が選ぶ）。同じ日・同じ診療科の確かめ、同一人物の疑いの印の確かめは今のまま。
7. 予約に出来事 `arrived`（`encounter_id` = 作った受付）を足し、いまの状態を `arrived` にする。
8. 監査：`reception.encounter_created` と `reception.appointment_status_changed`（戻しがあればそれも）。

ロックの順は 6.6。

### 6.4 受付の取消による戻し（REQ-101 の8、HZ-204 の (b)）

> #422（ADR-0037）で、記録がすべて取消された「診察終了」の受付も取り消せるようにし、そのとき予約の `fulfilled` を `encounter_cancelled` で `booked` に戻す（`docs/specs/record-corrections.md` 6.6）。手順3と出来事の CHECK は #422 の実装の PR で直した（手順3：状態が `arrived` か `fulfilled` で、最後の出来事の受付がこの受付なら戻す）。

`visit-flow.md` 6.4 の受付の取消の手順に、次を足す（同じトランザクション）：

1. 受付のいまの状態の行をロックし、記録の有無を確かめる（今のまま）。
2. 受付を `cancelled` にする遷移を足す（今のまま）。
3. 受付の `appointment_id` が NULL でなければ、その予約のいまの状態の行をロックする。状態が `arrived` で最後の出来事の `encounter_id` がこの受付なら、出来事 `encounter_cancelled` を足して `booked` に戻す。それ以外の状態（受付の取消は記録がないときだけなので、`fulfilled` は今の規則では起きない）は不具合の印として、**予約の行は変えずに残し**、受付の取消は通す。食い違いは監査 `reception.appointment_inconsistency_detected`（8.2）とログ（警告。予約と受付の ID だけ。8.3）で知らせる（v0.6。14節の8、344周の決定。誤った受付を取り消せない害のほうが、予約の食い違いより大きいため）。
   - #545（M3-16）で、`fulfilled` を戻す条件に「取消の前の状態が `in_examination`」を足す（`reception-list-remaining.md` 4.3・5.3、ADR-0055 の決定6）。「診察終了」から手で戻した「診察中」の受付は、記録をすべて取消すと取り消せ（`record-corrections.md` 6.6）、そのとき予約が「受診済み」のまま残ると 6.2 の不変条件1(c) を破るため。`fulfilled` の予約に結び付いた「診察中」の受付は、手で戻した受付だけなので、戻しのない受付の扱いは変わらない。今のコード（`EncounterStore.ReturnAppointmentOnCancelAsync`）は `examination_finished`・`awaiting_billing` のときだけ `fulfilled` を戻す。
4. 監査：`reception.encounter_cancelled` と `reception.appointment_status_changed`。

既に取り消した受付の取消の送り直し（二度押し、`commit-outcome-unknown` の後の送り直し）は、今のコードのとおり手順1の手前で 200 を返し、手順3を通さない（予約に触れない）。その間に同じ予約から別の受付が作られて予約が `arrived` になっていても、送り直しは予約を変えず、例外にもならない。応答の「戻した予約の ID」（7.2）は、予約のいまの状態からでなく、この受付を指す `encounter_cancelled` の出来事から引く（なければ返さない）（v0.2。PR #341 のコードのレビューの推奨1）。

戻した予約は `booked` で、予約の日が今日なら、正しい患者の受付をもう一度予約から作れる。

予約の患者が誤っていた場合（電話で同じ読みの別の患者を選んで予約を作った、など）は、予約から作った受付も同じ誤った患者になり、3の照らしも外部キーも通る（2本の外部キーが守るのは「予約と受付の患者が同じこと」で、「予約の患者が来院した本人であること」ではない）。この誤りを止めるのは、予約を作る段と予約から受付を作る段での本人の確かめ（13節、10.2、hazards.md の HZ-205）で、誤りに気づいたら、この取消で受付を取り消し、予約を取り消して（理由の種類は登録の誤り）正しい患者で受け付け直す。

### 6.5 記録の確定による「受診済み」

`IEncounterProgress.RecordFinalizedAsync`（Records が、受付の行をロックした後に呼ぶ。`visit-flow.md` 6.2）の中で、受付を `examination_finished` に進めたとき（「既に先にいる」ときは何もしない）、受付の `appointment_id` が NULL でなければ、予約のいまの状態の行をロックし、`arrived` で最後の出来事の `encounter_id` がこの受付なら、出来事 `fulfilled` を足す。既に `fulfilled` なら変えない。それ以外は不具合の印として、**予約の行は変えずに残し**、確定は通す。食い違いは `reception.appointment_inconsistency_detected` の監査とログ（警告。予約と受付の ID だけ）で知らせる（v0.6。14節の8、344周の決定。医師が記録を確定できない害のほうが大きい。別の予約を「受診済み」にもしない）。Records の側は何も変えない（呼ぶメソッドも引数も同じ）。

### 6.6 ロックの順

ADR-0023 の決定5（受付のいまの状態の行 → 自分のモジュールの行 → 監査の連鎖）を保ち、Reception の中の行の順を次に決める。

**`reception.patient_day` → `reception.encounter_state` → （呼ぶ側のモジュールの行）→ `reception.appointment_state` → 監査の連鎖**

- 予約のいまの状態の行は、業務の行の中で必ず最後に取る。予約だけの操作（作成・変更・来院せず・戻し・取消）は、この行だけを取る。
- 予約から受付を作る：`patient_day` → `appointment_state`（受付のいまの状態の行は新しく作るので待たない）。
- 受付の取消：`encounter_state` → `appointment_state`。
- 記録の確定：`encounter_state` → Records の行 → `appointment_state`。
- どの2つの操作の組でも、`appointment_state` を取った後に別の行を待つ操作がないので、逆順の待ちは起きない。

予約の作成はロックする行がない（予約はまだない）。冪等キーは一意制約の違反でやり直して読み直す（`visit-flow.md` 6.0 の最後の決まり）。作成の冪等キーの照らし（同じ職員の `create_request_id` を読む）は、入力の形（400）と種類による 403 の後、患者の実在（404）・担当医と診療科（422）・日時（422 `appointment-in-past`）・同一人物の疑いの印（409）・同じ日の予約（409）の確かめより先に行う。結果が分からない失敗の送り直しが、1回目に自分が作った予約に当たって 409 `same-day-appointment-exists` や、時刻を過ぎた後の 422 にならないようにするため（受付の作成の 6.0 と同じ考え。v0.5。PR #341 のコードのレビューの推奨1）。同じ患者・同じ日の予約の確かめ（REQ-101 の5）はロックせずに読む。同時に2件入ると知らせが出ないことがあるが、REQ-101 の5は「入れること自体は止めない」知らせなので、ロックを足さない（11節の5）。

## 7. API

### 7.1 予約（Reception）

権限：予約の種類が `consultation`・`test_only` の予約は `appointment.manage`（医師・看護師・医事職員）、`nutrition_guidance` の予約は `appointment.manage` か `appointment.manage.nutrition`（管理栄養士を含む。REQ-107）。見るのは同じく `.view`。予約の権限のうち `appointment.manage.nutrition` の側だけを持つ職員（管理栄養士）の扱いは口ごとに次のとおり（v0.2。PR #341 のコードのレビューの推奨3）：予約の一覧と患者ごとの予約は `nutrition_guidance` の行だけを返す（ほかの行は数えず、あることも知らせない）。作成と変更（日付を変えるとき）の 409 `same-day-appointment-exists` も同じく、`nutrition_guidance` の予約だけを数えて `existingAppointments` に入れる（ほかの種類の予約は数えず、409 にもならない。v0.14。#385）。絞るかどうかは、作る・変える予約の種類ではなく、職員が `appointment.manage` を持つかで決める（持つ職員には種類で絞らずに返す）。1件の予約と、変更・来院せず・戻し・取消は、予約の種類が `nutrition_guidance` でなければ 403（拒否の記録を残す。中身を返さず、何も書かない）。作成は本文の `kind` が `nutrition_guidance` でなければ 403。予約から受付を作る口（7.2）は受付の権限で決まり、管理栄養士は受付の権限を持たないので 403。権限の表（`PermissionTable`）は変えない（既にある2つの操作を使う）。種類を変える変更は、変える前と後の両方の種類の権限が要る。

| メソッドとパス | 権限 | 内容 |
| --- | --- | --- |
| `GET /api/appointments?date=&physician=&view=` | `.view` | その日（既定は今日）の予約の一覧。担当医で絞れる。行ごとに：予約ID、患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無（`GetBannersAsync`）、開始時刻・長さ、診療科（ID・名前）、担当医（`StaffId`・表示名、なければ NULL）、種類、状態、`overdue`（予約の日が今日より前で `booked`）、結び付いた受付ID（`arrived`・`fulfilled` のとき）、取消の理由の種類（`cancelled` のとき）、メモの有無（中身は返さない）、`lastSequence`。応答に `serverToday`。取り消し・来院せずの行も返す（一覧で見分ける。REQ-101 の4・7）。**T-3 で足した（13.11 の1〜3、#376）**：応答に `serverNow`（一覧を読んだサーバーの時刻）・`overdueCount`（予約日を過ぎて未処理＝予約の日が今日より前で予約済みの件数）・`mismatchCount`（予約と受付の食い違いの件数。13.11 の2）。どちらの件数も期間で切らず、担当医では絞らず、管理栄養士には栄養指導の行だけで数える。行に `encounterMismatch`（真偽）と `mismatchEncounterId`（13.11 の2 の (b) の、最後の出来事の受付と違う取り消していない受付。なければ null）。`view=overdue` で、予約日を過ぎて未処理の予約を日をまたいで返す（予約の日の古い順。行の項目は同じ。`date` と一緒には送れない＝400。`physician` は効かない。`view` が `overdue` 以外なら 400）。応答の `view` は `daily` か `overdue`、`date` は overdue では null |
| `GET /api/patients/{patientId}/appointments?from=&to=` | `.view` | その患者の予約（既定は今日から先と、過去90日）。項目は一覧と同じ（`encounterMismatch`・`mismatchEncounterId` を含む。T-3）で、患者の識別情報は返さない（画面は開いている患者の帯で見る） |
| `GET /api/appointments/{appointmentId}?patientId=` | `.view` | 1件の予約と、出来事の一覧（番号・種類・前と次の状態・その時点の中身・理由・職員の表示名・時刻）。`patientId` は必須で、ないとき・形が不正なときは 400（v0.4。PR #341 のセキュリティのレビューの推奨1）。メモ・理由の文を返すので、`patientId` が予約の患者と違えば 409 `appointment-patient-mismatch`（開いている患者と違う予約の中身を返さない） |
| `POST /api/appointments` | 上の権限 | 本文：`requestId`、`patientId`、`serviceDate`、`startTime`（`HH:mm`）、`durationMinutes`、`departmentId`、`attendingPhysician?`、`kind`、`memo?`、`sameDayAcknowledged`、`identityLinkAcknowledged`。201 で `appointmentId`・状態・`lastSequence` と、予約した患者の識別情報（患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無。一覧の行と同じ項目で、`GetBannerAsync` から作る。v0.3。PR #341 の臨床安全のレビューの推奨1。HZ-205：電話で予約を作った直後に、選んだ患者と同じ読みの別の患者がいることを見せる。見せ方は13節。この識別情報を `OpenAsync` を呼ばずに返す扱いは 8.1）。同じ職員・同じ `requestId` の送り直しで中身が同じなら 200 で、1回目と同じ応答（識別情報を含む。識別情報はそのときの値で作り直す）を返し、何も書かない。409：`same-day-appointment-exists`（同じ患者・同じ日の取り消し・来院せずでない予約の ID・時刻・種類だけを返す。`appointment.manage` を持たない職員には、そのうち `nutrition_guidance` の予約だけを数えて返す（上の管理栄養士の扱い。v0.14）。患者の識別情報は返さない。`sameDayAcknowledged = true` で送り直す）、`identity-link-acknowledgement-required`（受付と同じ）、`request-id-reused`（同じ職員の同じ `requestId` で中身が違うとき。先に作った予約の `appointmentId` だけを返し、状態・患者の識別情報は返さない。`create_request_id` の一意制約は職員ごとなので、別の職員の `requestId` に当たることはない）。「中身が同じか」は、予約の行の患者と、**1件目の出来事**（`sequence = 1`）の `serviceDate`・`startTime`・`durationMinutes`・`departmentId`・`attendingPhysician`・`kind`・`memo` と比べる（今の中身とは比べない。1回目の後に変更が入っていても送り直しは 200）。`sameDayAcknowledged`・`identityLinkAcknowledged` は確かめの印で中身に数えない。200 の状態・`lastSequence` は今の値を返す（v0.5。PR #341 のコードのレビューの推奨1）。422：`appointment-in-past`（予約の日時が今より前）、`physician-not-active`、`department-not-active` |
| `POST /api/appointments/{appointmentId}/change` | 上の権限 | 本文：`patientId`、`expectedSequence`、変える項目（作成と同じ項目のうち、送ったもの）、`reason?`。`booked` のときだけ。予約の日が今日より前（`overdue`）の予約は、どの項目も変えられず 409 `appointment-overdue`（来院せずにしてから新しい予約を作る。来なかった事実を変更で上書きしないため。HZ-201。6.1 の来院せずの取り直しと揃える）。`serviceDate`・`startTime` のどちらかを送ったときだけ、変えた後の日時が今より前なら 422 `appointment-in-past`（送らなければ判定しないので、今日の予約の時刻を過ぎてもメモ・担当医は直せる）。日付を変えたときも同じ日の確かめ（409 `same-day-appointment-exists`。数える予約は作成と同じで、`appointment.manage` を持たない職員には `nutrition_guidance` の予約だけ）をする（v0.2。PR #341 のコードのレビューの推奨4、臨床安全のレビューの推奨3） |
| `POST /api/appointments/{appointmentId}/no-show` | 上の権限 | 本文：`patientId`、`expectedSequence`。`booked` で予約の日が今日以前のときだけ（今日より後なら 422 `appointment-not-yet-due`） |
| `POST /api/appointments/{appointmentId}/revert-no-show` | 上の権限 | 本文：`patientId`、`expectedSequence`、`reason?`。`noshow` のときだけ |
| `POST /api/appointments/{appointmentId}/cancel` | 上の権限 | 本文：`patientId`、`expectedSequence`、`cancelReasonKind`、`reason?`（種類 `other` なら必須）。`booked` のときだけ（`arrived` なら 409 `appointment-arrived`：先に受付を取り消す） |

- 書き込みの口（変更・来院せず・戻し・取消）の確かめの順は、認証 → 操作の権限（403。管理栄養士が栄養指導でない予約に触れるときの 403 は、予約を読んで種類を見た後）→ 入力の形（400）→ 予約があるか（404）→ 患者の照らし（409 `appointment-patient-mismatch`）→ 6.1 の二度押しの判定と `expectedSequence` の比べ → 状態による可否、とする。`appointment-changed`（今の状態と番号を返す）が患者の照らしより先に返らないようにするため（v0.4。PR #341 のセキュリティのレビューの推奨2）。1件の予約の読み（`GET /api/appointments/{appointmentId}`）も、権限 → 400 → 404 → 種類による 403 → 患者の照らしの順。書き込みの口の管理栄養士の種類による 403 も、1件の読みと同じく 404 の後・患者の照らしの前に置く（予約の今の種類と、変更で送った `kind` のどちらかが `nutrition_guidance` でなければ 403）。作成は予約を読まないので、入力の形（400）の後・冪等キーの照らしの前に本文の `kind` で判定する（v0.5。PR #341 のコードのレビューの推奨2）。
- 書き込みの本文はすべて `patientId` を持ち、サーバーが予約の患者と照らす（違えば 409 `appointment-patient-mismatch`。何も書かない）。別のタブ・別の患者の画面からの操作を止める（`visit-flow.md` の `record-context-mismatch` と同じ考え）。
- `expectedSequence` が今の `last_sequence` と違えば 409 `appointment-changed`（今の状態と番号を返す。画面は読み直す）。二度押しの扱いは 6.1 の最後。
- 予約の日時は Asia/Tokyo の日付と時刻で受け渡す（`visit-flow.md` 13節の1と同じ固定）。FHIR の境界で `+09:00` を付ける（9.1）。
- `GET /api/reception/options`（受付の選択肢。`visit-flow.md` 7.1）の権限を「`appointment.manage` か `appointment.manage.nutrition` のどちらか」にした（T-3。13.11 の11）。管理栄養士が栄養指導の予約を作る段で診療科の候補を読むため。返すのは有効な診療科と、医師の表示名・利用者ID だけ（利用者ID は同じ氏名の医師を見分けるために #1451 で足した。理由は `staff-administration.md` 21.8）。予約の権限を持たない職種（管理者）は 403 のまま。

### 7.2 受付（Reception。既存の API に足すもの）

- `POST /api/encounters`：本文に `appointmentId?`、`revertNoShow?`。409 に `appointment-not-found`（404）、`appointment-patient-mismatch`、`appointment-not-today`、`appointment-noshow`、`appointment-already-arrived`、`appointment-cancelled` を足す（6.3）。`appointment-already-arrived` は結び付いた受付の ID を項目 `encounterId` で返す。ほかの予約の符号は本文に予約の ID・状態・受付を入れない（`appointment-not-found` は、存在しない予約と別の医療機関の予約で同じ本文）。同じ `requestId` の送り直しの「中身が同じか」の比べに `appointmentId` を含める（`revertNoShow` は確かめの印で中身に数えない）。
- `GET /api/encounters`・`GET /api/encounters/{encounterId}`：項目に `appointmentId`（NULL 可）を足す。
- `POST /api/encounters/{encounterId}/cancel`：本文は変えない。応答に、戻した予約の ID を項目 `restoredAppointmentId` で足す（なければ null。画面が「予約を予約済みに戻しました」と知らせるため）。

### 7.3 失敗の応答

`visit-flow.md` 7節と同じ problem+json の形。この設計で足す符号：`appointment-not-found`（404。別の医療機関の予約 ID も同じ）、`appointment-patient-mismatch`、`appointment-changed`、`appointment-not-today`、`appointment-noshow`、`appointment-already-arrived`、`appointment-arrived`、`appointment-cancelled`、`same-day-appointment-exists`（409）、`appointment-overdue`（409。予約日を過ぎた予約の変更）、`appointment-in-past`、`appointment-not-yet-due`、`appointment-transition-not-allowed`（今の状態でできない操作。409）。

## 8. 権限・監査・ログ

### 8.1 権限

7.1 のとおり。`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい一覧」の表に、次の2行を足す（v0.4 で作成の行を足し、`patients.md` にも書き入れた。PR #341 のセキュリティのレビューの必須1）。

| API | 返すもの | `OpenAsync` を呼ばない理由 | 監査の記録 |
| --- | --- | --- | --- |
| 予約の一覧（`GET /api/appointments`） | 行ごとの識別情報（番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無）。住所・電話番号・メモ・理由は返さない | 受付一覧と同じ。その日の患者を選ぶための一覧で、患者を開く前の段 | `reception.appointment_list_viewed` |
| 予約日を過ぎて未処理の一覧（`GET /api/appointments?view=overdue`。T-3、13.11 の1） | 日ごとの一覧の行と同じ項目。予約の日が今日より前で予約済みの予約を、日をまたいで（期間の下限なし）返す | 日ごとの一覧と同じ（片付けるべき予約を選ぶための一覧。患者を開く前の段）。口・権限・管理栄養士の絞り込み・識別情報の組み立ては日ごとの一覧と同じ経路 | `reception.appointment_list_viewed`（日ごとの一覧と同じ記録。下の残りの危険） |
| 予約の作成の 201 と、同じ職員・同じ `requestId` の送り直しの 200 | 作った予約の患者1人の識別情報（一覧の行と同じ項目）。住所・電話番号は返さない。409（`same-day-appointment-exists`・`request-id-reused`・`identity-link-acknowledgement-required`）は識別情報を返さない | 電話の予約で、患者を選んだ直後に本人を確かめるため（HZ-205）。電話の予約は受付のない患者が多く、`OpenAsync` を呼ぶと閲覧の理由を求める 403 になって予約が取れない。返す項目は、作成の権限を持つ職種（医師・看護師・管理栄養士・医事職員）が `patient.basic.read` の検索で既に読める範囲を超えない | 201 は `reception.appointment_created`（患者ID必須。8.2）が閲覧を兼ねる。患者IDつきで残るので、検索の `patient.searched` より強い。送り直しの 200 は足さない（同じ職員・同じ中身に限り、1回目の記録がある。`patients.md` の登録の送り直しと同じ） |

日をまたいだ一覧の監査（T-3 で決めた。PR #377 のセキュリティのレビューの推奨R1）：`reception.appointment_list_viewed` は一覧の種類（日ごと・overdue）・日付・件数を持たない（`AuditEvent` に自由な欄がなく、足すと監査の形の変更になる）。残りの危険：overdue の一覧は1回で複数の日の患者の識別情報を返すが、監査からは日ごとの一覧と見分けられない。見られるのは予約の権限を持つ職種だけで、返す行は片付けていない予約（予約済みのまま日が過ぎたもの）に限られ、片付ければ減る。監査の項目を足すかは、監査の形を見直すときに決める。

作成の 201 は「作った」と「読んだ」を1つの記録で兼ねる。`patientId` を書き換えて作成を送れば、その患者の識別情報が返るが、そのとき予約の行と `reception.appointment_created`（患者ID つき）が必ず残り、予約一覧にも出る。応答は監査のコミットが成功した後にだけ返す（`patients.md` 5節の共通の決まり）。患者ごとの予約（`GET /api/patients/{patientId}/appointments`）と1件の予約は識別情報を返さないので、表に足さない。`patients.md` 5節の表には、この設計メモと同じ PR（v0.4）で2行を足した。その表を守る試験（`patients.md` 9.2節）には、#306 の実装でこの2つの口を足す。

### 8.2 監査（`AuditAction` に足す。すべて `audit` の連鎖。患者IDは予約の行から取る）

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `reception.appointment_created` | 必須 | `appointment` | 予約の作成。201 が患者の識別情報を返すので、閲覧の記録を兼ねる（8.1）。送り直しの 200 では足さない |
| `reception.appointment_changed` | 必須 | `appointment_event` | 中身の変更 |
| `reception.appointment_status_changed` | 必須 | `appointment_event` | 状態の変化のたび（作成・変更を除く。来院・受診済み・来院せず・戻し・取消・受付の取消による戻し） |
| `reception.appointment_list_viewed` | なし | なし | 予約の一覧（`reception.list_viewed` と同じ扱い） |
| `reception.appointment_viewed` | 必須 | `appointment` | 1件の予約（メモ・理由を返すため） |
| `reception.appointment_inconsistency_detected` | 必須 | `appointment` | 受付の取消・記録の確定のとき、予約が想定外の状態だった（6.4・6.5）。予約は変えない。監査に残るのは行為・患者ID・対象（予約）だけで、予約の状態の符号は持たない（`AuditEvent` に中身の欄がないため）。状態の符号・操作の種類・受付の ID は警告のログ（`ReceptionLog`。8.3）にだけ出る。メモ・理由はどちらにも入れない（v0.6。v0.12 で実装に合わせて直した。PR #375 のコードのレビューの推奨1） |
| `reception.patient_appointments_viewed` | 必須 | なし | 患者ごとの予約（`GET /api/patients/{patientId}/appointments`）。識別情報は返さないが、患者を指定してその受診予定を読む操作なので記録する（v0.2。PR #341 の臨床安全のレビューの推奨4） |

`docs/specs/audit-integrity-chain.md` 12節の一覧も直す。

### 8.3 ログ

アプリのログに出すのは、相関ID・操作の種類・予約と受付の ID・応答の符号だけ。メモ・理由の文・患者の氏名は出さない。例外の文言にも入れない。

## 9. FHIR R4 Appointment への対応（ADR-0003。#308 の変換が使う）

`memo` → `comment`、`reason` → `cancelationReason.text` のように患者に関わる自由な文を境界の外に出すかは、#308 で、診療支援層（AI を含む）へ渡る範囲として ADR-0027 の隔離の考えで決める（PR #341 のセキュリティのレビューの推奨4）。下の表は対応の候補で、出すことを決めたものではない。

内部の型は 5節の表のままにし、FHIR の形を内部の型にしない。変換は境界（#308 の標準 API の読み）で行う。ここで決めるのは対応で、変換の実装と出す項目の最終の範囲は #308 で決める。

### 9.1 予約 → Appointment

| ZERO の項目 | Appointment の項目 | 変換 |
| --- | --- | --- |
| `appointment.id` | `id`、`identifier`（`system` は ZERO の予約の名前空間、`value` は予約ID） | 名前空間の正規URL は #308 で決める（care-followup.md 7.3 と同じく、今は決めない）。care-followup.md 11.2 が `identifier` を必ず出すことを求めている |
| いまの状態 `booked`・`arrived`・`fulfilled`・`noshow`・`cancelled` | `status` | 同じ名前の値に1対1で写す。`proposed`・`pending`・`checked-in`・`waitlist`・`entered-in-error` は出さない（ZERO の状態にない） |
| `cancel_reason_kind`・`reason`（`cancelled` のとき） | `cancelationReason` | 種類を `http://terminology.hl7.org/CodeSystem/appointment-cancellation-reason` に写す：`patient_request` → `pat`、`clinic` → `prov`、`entered_in_error` → `oth-err`、`other` → `other`。文は `text`。FHIR の不変条件（取消の理由は `cancelled`・`noshow` のときだけ）を満たす。値の集合は example の束縛 |
| `service_date`・`start_time`・`duration_minutes` | `start`・`end`・`minutesDuration` | `start` = 日付＋時刻＋`+09:00`、`end` = `start` + 長さ。`booked` などの状態は開始と終了の両方が要る（FHIR の不変条件）が、ZERO の予約は必ず両方を持つ |
| `patient_id` | `participant[]`（`actor` = `Patient/<id>`、`required` = `required`、`status` = `accepted`） | 患者の論理ID は #308 の Patient と同じものにする |
| `attending_physician`（あれば） | `participant[]`（`actor` = `Practitioner/<StaffId>` と `display` = 表示名、`status` = `accepted`） | Practitioner を出すかは #308 で決める（care-followup.md 11.2 は `display` で足りるとしている）。担当医のない予約は患者の参加者だけ（参加者は1つ以上で足りる） |
| `kind` | `appointmentType` | ZERO の予約の種類のコード体系（名前空間は #308 で決める）。FHIR の推奨の値の集合（v2-0276：CHECKUP・FOLLOWUP・ROUTINE・WALKIN・EMERGENCY）は診察・検査のみ・栄養指導を表せないので、独自のコードにする |
| `department_id`（の `code`・`name`） | `serviceType` | 診療科の符号を医療機関の診療科のコード体系で写す。Encounter の `serviceType` と同じ写し方にする（care-followup.md 6.2 の絞り込みを後で足すとき、予約と受付が同じコードになるように） |
| `memo` | `comment` | 出すかは #308 で決める（M5 は使わない。最小の項目にするなら出さない） |
| `appointment.created_at` | `created` | 日付 |
| `appointment_state.last_sequence`・最後の出来事の `changed_at` | `meta.versionId`・`meta.lastUpdated` | |
| 出来事の一覧（前の状態・中身・職員・時刻） | Appointment には載らない | FHIR の版の読み（`_history`）か Provenance で出せるが、M5 は使わない。出すかは #308（落とす項目として明記する） |
| `created_by`・`create_request_id`・`identity_link_acknowledged` | 載せない | 内部の操作の記録で、境界の外に出す意味がない |

対応表のとおり、#306 の受入条件の「状態・日時・患者・担当医・予約の種類」は、すべて Appointment の項目に落とさず写る。「来院せず」と「取り消し」は `noshow` と `cancelled` に分かれる（HZ-201）。

### 9.2 受付 → Encounter の、予約に関わる部分

`visit-flow.md` 10.8 の Encounter の変換に、次を足す（#307・#308 で使う）。

| ZERO の項目 | Encounter の項目 | 変換 |
| --- | --- | --- |
| `encounter.appointment_id` | `appointment`（`Appointment/<予約ID>`） | 予約から作った受付だけ。取り消した受付でも参照は残す |
| 受付の状態 `cancelled` | `status` = `entered-in-error` | 受付の取消は「受付の誤り」（`visit-flow.md` 6.4）なので、FHIR の `cancelled`（始まる前に終わった来院）でなく `entered-in-error` にする。M5 はどちらも数えない（care-followup.md 6.2）。care-followup.md 11.1 の申し送り（受付を取り消したら数えない状態にする）への答え |

## 10. 失敗したとき・誤って使われたときの扱い

### 10.1 一覧

| 場面 | 扱い |
| --- | --- |
| 権限のない職種（管理栄養士が診察の予約を作る、管理者が予約を見る） | 403。拒否の記録 |
| 別の医療機関の予約 ID・受付 ID | 404（存在しない ID と同じ本文） |
| 別の患者の画面から予約を変える・取り消す・来院せずにする | 409 `appointment-patient-mismatch`。何も書かない |
| 別の患者の受付に予約を結び付ける（同姓同名の別の患者を開いたまま予約から受付を作る） | 409 `appointment-patient-mismatch`。アプリの確かめを外しても DB の外部キーが拒む（23503） |
| 同じ予約から2つ目の受付 | 409 `appointment-already-arrived`。予約の行のロックで、同時の2件も1件だけ通る |
| 別の日の予約から受付 | 409 `appointment-not-today` |
| 予約を2つのタブで変える | 後の方が 409 `appointment-changed` |
| 二度押し（作成） | `requestId` で1回分。中身が違えば 409 `request-id-reused` |
| 二度押し（来院せず・戻し・取消） | 6.1 の最後のとおり、同じ職員・同じ操作なら 200 で同じ応答 |
| 未来の予約を来院せずにする | 422 `appointment-not-yet-due` |
| 予約日を過ぎた予約（`overdue`）を変える | 409 `appointment-overdue`。来院せずにしてから新しい予約を作る |
| 電話の予約で、同じ読みの別の患者を選んで予約を作る | 作成の応答・一覧に同じ読みの患者の有無と同一人物の疑いの印を出す（7.1）。予約から受付を作るときは、その予約の患者で受付ができ、照らしも外部キーも通る（6.4 の最後）。止めるのは画面での本人の確かめ（13節）。気づいたら受付を取り消し、予約を登録の誤りで取り消す（HZ-205） |
| 来院した予約を取り消す | 409 `appointment-arrived`。先に受付を取り消す（予約は予約済みに戻る） |
| 受付の取消・記録の確定のときに予約が想定外の状態 | 取消・確定は通す。予約の行は変えず、`reception.appointment_inconsistency_detected` の監査とログで知らせる（食い違いを黙って残さず、医師・職員の操作も止めない。v0.6） |
| 監査に書けない | 業務の書き込みも取り消し、503 か 500（ADR-0012） |
| コミットの結果が分からない | 503 `commit-outcome-unknown`（既存）。画面は同じ `requestId` か同じ `expectedSequence` で送り直す（後者は、通っていれば 200 の二度押しか 409 `appointment-changed` になり、読み直せば分かる） |

### 10.2 対策の限界（危険事象の一覧の「まだ確かめていないこと」に書く）

- 来院しなかった予約を、職員が誤って「取り消し」にする操作の誤りは、型を分けても防げない（HZ-201）。API は取消に理由の種類を必須にし、来院せずを別の操作にする。画面で2つの違いをどう見せるかは 13節（ux-designer）。
- 同じ患者の別の予約（別の種類・同じ日の別の時刻）に受付を結び付ける誤りは、患者が同じなので制約で防げない（HZ-204）。予約の日が今日でない予約は 409 で止める（6.3 の4）。画面で結び付ける予約の時刻・種類を見せるかは 13節。
- 予約なしで受け付けた来院は、予約に結び付かない（3.3）。抽出は受付で判定するので漏れないが、予約一覧では「予約済み」のまま残る。
- 予約の患者そのものの誤り（電話で、保険証も診察券もない状態で同じ読みの別の患者を選ぶ）は、DB の制約でも API の照らしでも防げない。予約から受付を作ると、その誤りが受付・診療録・会計連携に伝わる（HZ-205、HZ-108 と同じ害）。患者を誤る時点が、窓口で本人を前にする受付から、本人を確かめられない電話の予約に前倒しになる。対策は、予約を作る段で生年月日などで患者を確かめられること、予約から受付を作る段で開いた患者の識別情報（患者番号・生年月日・同じ読みの患者の有無）を見せて来院した本人と照らせることで、どちらも画面で決まる（13節）。

### 10.3 危険事象の一覧（`docs/requirements/hazards.md`）との対応

| 危険事象 | この設計の対策 | 試験を置く所 |
| --- | --- | --- |
| HZ-201 | 5つの状態を分けて持ち、`(cause, from_status, to_status)` を DB の CHECK で限る（5.2・6.1）。受付の `cancelled` を予約に使わない（6.1）。境界で `noshow`・`cancelled` に分ける（9.1） | T-1（DB・API）、#308（変換） |
| HZ-202 | この設計は入力の形だけ（取消は終わりの状態で、取り直しは新しい予約。M5 の C2 が拾う） | #273 |
| HZ-203 | 対象外（M5 の作業の鍵） | #273 |
| HZ-204 (a) | 受付 → 予約の外部キーに患者を含める、予約の出来事 → 受付の外部キーに予約を含める（5.2）。API で `patientId` を照らす（6.3 の3、7.1） | T-2 |
| HZ-205 | 予約の作成の応答と一覧に、同じ読みの患者の有無と同一人物の疑いの印を出す（7.1）。予約から受付を作る段と電話の予約の段での本人の確かめ（13節） | T-3（画面） |
| HZ-204 (b) | 受付の取消と予約の戻しを同じトランザクションで行う（6.4）。「受診あり」の正本を取り消していない受付にする（3.6、9.2） | T-2、#308 |
| HZ-206 | 予約が想定外の状態でも、受付の取消・記録の確定は通し、予約は変えず、食い違いを監査 `reception.appointment_inconsistency_detected` とログで知らせる（6.4・6.5・8.2、14節の8） | T-2（画面で気づく手段と直す手順は T-3） |
| HZ-307 | 取り込みは 6.2 の 1(c) に反する予約を拒まずに入れ、出力に予約の ID と規則の符号だけを出す。外部キーに当たる細工は拒むまま（5.3） | T-2 |

一覧の HZ-201・HZ-204 の「対策」に、この設計メモの節を書き入れ、HZ-205（予約の患者の誤りが予約から受付で伝わる）を足した（v0.2）。「確かめている試験」は実装のチケットで書き入れる。

## 11. どう確かめるか

### 11.1 自動の試験（実DB。`tests/Zero.Api.Tests/Reception/` の下）

受入テスト（リスクA）は、テスト担当が実装より先に、この設計メモに沿って書く。試験の名前と `Trait("Req", …)`・`Trait("Hazard", …)` は要求と危険事象の番号に合わせる。少なくとも：

T-1（予約の表と API）：

- 5つの状態のそれぞれに、6.1 の操作で到達できる。来院せずと取り消しが別の状態として一覧に出る（REQ-101 の7、HZ-201）
- 6.1 の表にない組の出来事を、所有者でない実行用の利用者で直接 INSERT すると DB が拒む（CHECK・外部キー。番号の飛び、前の「次」と違う「前」も）
- 1件目の出来事（`sequence = 1`、`from_status` が NULL）で、`cause` が `created` 以外（`cancelled`・`marked_noshow` など）、または `to_status` が `booked` 以外（`cancelled`・`noshow`・`arrived`）の行を直接 INSERT すると、CHECK が拒む（5.2 の注。`IN` に NULL を入れた書き方では素通りする所）。2件目以降で `cause = 'created'` の行も拒む。`sequence >= 2` で `previous_sequence` が NULL の行（`from_status` も NULL、`cause = 'created'`、`to_status = 'booked'`）を直接 INSERT すると拒む（5.2 の `previous_sequence` の注。来院せずの後にこの行で予約済みに戻せないこと）
- 予約の作成の応答に、予約した患者の同じ読みの患者の有無と同一人物の疑いの印の有無が入る（同じ読みの2人の患者で、片方を予約する。7.1、HZ-205）
- 作成の応答の識別情報が本文の `patientId` の患者のもので（同じ読みの2人の片方を予約し、患者ID・患者番号・生年月日がその患者と一致し、もう片方のものでない）、住所・電話番号が入らない。`reception.appointment_created` がその患者IDで1件残り、`patient.viewed` は残らない（`OpenAsync` を呼ばない。受付のない患者で 403 `access-reason-required` にならない）（8.1）
- 同じ職員・同じ `requestId`・同じ中身の送り直しは 200 で1回目と同じ識別情報を返し、予約・監査の記録が増えない。中身が違えば 409 `request-id-reused` で、本文は `appointmentId` だけ（氏名・生年月日などの項目がない）。409 `same-day-appointment-exists` の本文にも識別情報の項目がない（8.1）
- `GET /api/appointments/{appointmentId}` で `patientId` を省くと 400、別の患者なら 409 で、メモ・理由を返さない。書き込みの口で、`patientId` が違い、かつ `expectedSequence` も古いときは 409 `appointment-patient-mismatch`（`appointment-changed` でない。7.1 の順）
- 予約日を過ぎた予約の変更は 409 `appointment-overdue`。日時を送らない変更は、今日の予約の時刻を過ぎていても通り、日時を送って今より前になる変更は 422
- 二度押し：同じ職員の同じ操作を同じ `expectedSequence` で2回送ると2回目は 200 で出来事は1つ。`expectedSequence` が古い（2つ以上前）なら、同じ職員の同じ操作が最後でも 409
- 変更・来院せず・戻し・取消のたびに、出来事の行に前の状態・その時点の中身・職員・時刻が残り、1件の予約の API で読める（REQ-101 の4）
- 状態だけの出来事で、中身が前の行と同じ
- 未来の予約の来院せずは 422。取り消し・受診済みからはどこへも進めない。来院した予約は変えられない・取り消せない
- `patientId` が違う書き込みは 409 で何も書かない。別の医療機関の予約は 404
- 同じ日の予約の 409 と、`sameDayAcknowledged` での作成
- 管理栄養士は栄養指導の予約だけを作り・見られる。口ごとに置く（7.1）：一覧と患者ごとの予約に栄養指導でない行が出ない、1件の予約・変更・来院せず・戻し・取消・作成で栄養指導でない予約は 403 で何も書かない、予約から受付は 403。管理者は見られない
- 患者ごとの予約を読むと `reception.patient_appointments_viewed` が残る
- 監査の記録と、ログにメモ・理由が出ないこと
- 書き出しと取り込み：予約の表が書き出され、取り込みで元と同じになる。出来事の並びが壊れたファイルを拒む（5.3）

T-2（受付との結び付け）：

- 予約から受付を作ると、受付の `appointment_id` が入り、予約が「来院」になり、出来事の `encounter_id` がその受付（REQ-103 の1）
- 別の患者の予約から受付を作ろうとすると 409 で何も書かない。アプリの確かめを通らない形（実行用の利用者で直接 INSERT）でも、受付 → 予約の外部キーが拒む（REQ-101 の8、HZ-204 (a)）
- 予約の出来事が、その予約から作っていない受付を指すと DB が拒む
- 同じ予約から同時に2つの受付を作ると、1つだけ通る
- 結び付いた受付を取り消すと、同じトランザクションで予約が「予約済み」に戻り、出来事 `encounter_cancelled` が残る。戻した予約から正しい患者の受付を作り直せる（HZ-204 (b)）
- 予約が想定外の状態（管理用の接続で作る）のとき、受付の取消・記録の確定は通り、予約の行は変わらず、`reception.appointment_inconsistency_detected` が残り、ログに予約のIDは出て氏名・メモ・理由・記録の中身は出ない（14節の8）
- 受付Aを取り消す → 同じ予約から受付Bを作る → Aの取消を送り直す、の並びで、送り直しは 200 で予約は `arrived`（Bを指す）のまま、出来事は増えない（6.4）
- 記録を確定すると予約が「受診済み」になる。2件目の確定では変わらない
- 来院せずの予約は `revertNoShow` なしでは 409、ありなら出来事が2つ（戻し・来院）残る
- 予約なしの受付、M2.5 の既存の受付（`appointment_id` が NULL）の流れが変わらない（既存の受付・記録・会計連携の試験がそのまま通る）
- **順番を変えても成り立つ試験**（`design-and-verification.md` 3.5。主な防御：患者の取り違えと、予約と受付の食い違い）：患者2人（同じ読み）・予約数件・受付について、操作（予約の作成・変更・来院せず・戻し・取消、予約から受付、予約なしの受付、受付の取消、診察の開始、記録の確定）を `System.Random(<固定の種>)` で並べて流し、操作ごとに 6.2 の不変条件1〜4と「受付の患者 = 予約の患者」を確かめる。落ちたら種と操作の列（種類と順番だけ）を出す
- 書き出しと取り込み：受付の `appointmentId` が書き出され、取り込みで外部キーの確かめが働く（患者の不一致・存在しない予約・予約から作っていない受付を指すファイルは拒み、何も入らない）。6.2 の 1(c) に反する予約は拒まずに入れ、出力に予約のIDと規則の符号だけが出る（5.3。v0.7）。通し：管理用の接続で予約を想定外の状態にする → 受付を取り消す → 書き出す → 取り込むと、取り込みは成功し、元と同じ行が入り、出力に予約のIDと規則の符号が出て患者情報は出ない

T-3（画面と、画面が要る API の足し分。#376）：

- 一覧の応答に `serverNow`・`overdueCount`・`mismatchCount` が0件でも入る。`view=overdue` は予約の日が今日より前で予約済みの予約だけを古い順に返し、件数と一致する。行の識別情報は患者IDで組み合わせる。不正な `date`・`view` は 400
- 管理栄養士は overdue の一覧も、`overdueCount`・`mismatchCount` も栄養指導の行だけ。予約の権限のない職種は 403。別の医療機関の予約を数えない
- 食い違いの組（13.11 の2 の (a)、(b) の予約済み）で行の `encounterMismatch` と件数が立ち、(b) の `mismatchEncounterId` が食い違った受付を指す。食い違いのない来院には立たない
- 管理栄養士が `GET /api/reception/options` を読めて栄養指導の予約を作れ、受付は 403。管理者は options も 403
- 画面（`web/src/appointments/appointments.test.tsx`）：13.17 の 1〜11・13 のうち、偽の API で確かめられるもの

壊して確かめること（主な防御を作るので行う。`design-and-verification.md` 3.5）：受付 → 予約の外部キーから `patient_id` を外す、受付の取消から予約の戻しを外す、予約から受付で `patientId` の照らしを外す、の3つで、それぞれ上の試験が落ちることを PR に書く。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動し、`dev-clerk` で患者を開いて今日の予約を作り、予約一覧から患者を開いて予約から受付を作る。`dev-doctor` で記録を確定し、予約一覧で「受診済み」になるのを見る。
- 別の予約で、受付を作ってから取り消し、予約一覧で「予約済み」に戻るのを見る。もう1件を「来院せず」、もう1件を「取り消し」にし、一覧で見分けられることを見る。
- 同じ読みの2人の患者で、片方を開いたまま、もう片方の予約から受付を作ろうとして止まることを API で見る。
- `scripts/dev-app.sh psql` で、出来事の表への直接の UPDATE が拒まれ、6.1 にない組の INSERT が CHECK で拒まれることを見る。
- 書き出しと取り込みを通し、予約の状態と出来事が元と同じことを見る。

## 12. チケットへの割り振り（PM への提案）

#306 を1つの実装のチケットで進めるか、下のように分けるかは PM が決める。分けるときの案：

| 案 | 目的 | 受入条件（要約） | 依存 | リスク | 触るモジュール |
| --- | --- | --- | --- | --- | --- |
| T-1 予約の表と API | 予約を作り、変え、来院せず・戻し・取消にし、一覧で見分ける | 5.1・5.2 の予約の3つの表、6.1 の遷移（DB の CHECK を含む）、7.1 の API、8節の権限と監査、5.3 の予約の表の書き出し、11.1 の T-1 の試験 | なし | A（記録の状態を作る） | Reception、Zero.Api、関門のファイル（性格 `finalized`）、Audit（`AuditAction`） |
| T-2 受付との結び付け | 予約から受付を作り、受付の取消で戻し、確定で受診済みにする | 受付の `appointment_id` と外部キー、6.3〜6.6、7.2、5.3 の受付の列の書き出し、11.1 の T-2 の試験（順番を変える試験を含む）。HZ-201・204 の「確かめている試験」を書き入れる | T-1 | A（患者の同一性の新しい約束） | Reception、Zero.Api |
| T-3 予約の画面 | 予約一覧・予約の作成と変更・来院せず・取消・予約から受付 | 13節（ux-designer が書く）のとおり。画面の確認を受ける | T-1（一覧・作成）、T-2（予約から受付） | A（状態の見せ方と、どの患者への操作かを決める画面。`workflow.md` のリスク区分） | web、（API の足りない項目があれば Reception） |
| T-4 医師の2人目と CASE-01 の数え直し | #212 の閉じる確かめ2（T-02） | `--seed-dev-data` に架空の医師Bを足し、CASE-01 を同じ手順で数え直し、医師Aと医師Bを分けて S1 を判定する。取り込みまでに、PR #316 の申し送り(1)（`case-comparison.md` 2節の初回の遅れの扱い）を決めておく | T-3 | B | Access（初期データ）、docs |

#308（標準 API の Appointment の読み）は T-1・T-2 の後に、9節の対応表で作る。

## 13. 画面と操作の流れ

- 書く担当：画面設計担当（`ux-designer`、#376）。確かめる担当：`architect`（7節の API・5節のデータとの整合。13.11 の【直してほしい】）、`clinical-safety-reviewer`（患者の取り違え、来院せずと取り消しの見分け、確かめの重さ）
- 従う決まり：`docs/specs/ui-guidelines.md`（以下 `UI-x-y` はその番号）、`docs/specs/patients-ui.md`（患者を探す・開く、帯2、行き先の列、患者IDの7桁表示、開く理由を選ぶ段）、`docs/specs/visit-flow.md` 14節（受付一覧 画面R1、受付を作る 画面R2、受付を取り消す 画面R3、選んだ行の操作の帯、結果が分からない失敗の形）
- **API とデータの形の正本は 5〜7節**。この節は画面の側だけを決める。画面が要るのに 5〜7節で受けていないものは 13.11 に並べ、この節では 5〜7節を直さない

### 13.0 「画面の設計で扱ってほしいこと」への答え（要約）

| 扱ってほしいこと | 答え | 詳しく |
| --- | --- | --- |
| 予約から受付を作る前に予約の患者を開く。違えば 409 `appointment-patient-mismatch` | 予約一覧の行の［患者を開いて受け付ける］は、`patients-ui.md` 2.2 の「患者を開く」の口を通ってから、患者の基本情報（画面C）の中で受付の段（画面R2 の「予約から」の形）を開く。患者を開かずに予約から受付を作る経路は置かない。409 を受けたら段を閉じ、別の患者を自動では開かない | 13.2、13.6 |
| 受付の段で、開いた患者の識別情報（患者番号・生年月日・同じ読みの有無）を見せ、来院した本人と照らせる | 段の見出しに対象の患者（患者ID・氏名・カナ・生年月日と年齢・性別）と「本人の確かめ」の一文を出す。同じ読みの患者がいる・同一人物の疑いの印がある患者では、来院した方の生年月日を入れさせ、帯2の患者と合うまで受け付けられない | 13.6 |
| 電話で予約を取るときに、生年月日などで患者を確かめる。作成の応答の印の見せ方 | 予約の段（画面C の中）で、同じ読みの患者がいる・印がある患者には、電話の相手に言ってもらった生年月日を入れさせ、合うまで予約できない。作成の後の残る知らせに、201 の応答の識別情報（同じ読みの患者の有無・同一人物の疑いを含む）をそのまま出す | 13.5 |
| 結び付ける予約の時刻・種類・担当医を受付の段で見せるか | 見せる。段に「結び付ける予約：本日 10:00〜10:15 内科 担当 ○○ 診察」を出し、同じ患者に本日ほかの予約があれば並べて知らせる。予約なしの［受付する］から段を開いたときも、本日の予約があれば、どの予約で受け付けるか（予約なしを含む）を選ばせる | 13.6 |
| 「来院せず」と「取り消し」の違い（操作の名前・確かめ・一覧の表示）。取消の理由の種類を選ばせる | 名前：［来院せずにする］／［予約を取り消す］。確かめ：別々のダイアログで、それぞれに「どんなときに使うか」を1文で書き、予約の日が今日以前の予約を取り消そうとしたら、取り消しのダイアログの中で「来院しなかったのなら来院せず」と知らせて切り替えられる。理由の種類（患者の都合・医療機関の都合・登録の誤り・その他）は既定なしで選ばせる。一覧：状態の列の文字が違い、取り消しは理由の種類を添えて灰系の背景（ui-guidelines 4節の「取消」の形）、来院せずは灰にしない | 13.4、13.7、13.8 |
| 来院せずの予約から受け付けるときの確かめ（`revertNoShow`） | 受付の段の中に「この予約は来院せずになっています。受け付けると来院せずを戻してから受け付けます（履歴に残ります）」と出し、実行のボタンを［来院せずを戻して受け付ける］にする。ダイアログを重ねない（UI-5-8） | 13.6 |
| 受付を取り消したときに「予約を予約済みに戻しました」と知らせる | 画面R3 に、予約から作った受付なら取り消す前に「予約は予約済みに戻ります（予約は取り消されません）」と書き、取り消した後の残る知らせに、`restoredAppointmentId` があれば「結び付いていた予約を予約済みに戻しました」を足す。予約から作った受付なのに `restoredAppointmentId` がないときは「要確認」を出す（HZ-206） | 13.10 |
| 予約日を過ぎて未処理（`overdue`）の予約の見せ方 | 状態の列を「要対応：予約日を過ぎて未処理（予約済み）」にし、注意の枠を付ける。予約一覧の見出しに過去の未処理の件数を出し、［表示する］で日をまたいだ一覧にする（13.11 の1。architect が受けた。API は T-3 で足す）。行の操作の先頭を［来院せずにする］にし、予約から受付は出さない | 13.3、13.4 |
| （チケットの受入条件）HZ-205・HZ-206 の対策を画面で | HZ-205：上の電話の予約と受付の段の確かめ。HZ-206：予約一覧の状態の列に「要確認：受付と食い違い」を出し（13.11 の2。architect が受けた。API は T-3 で足す）、受付の取消で予約が戻らなかったときにその場で知らせる。直す手順は画面では作らない（13.13 の U3） | 13.3、13.10、13.12 |

### 13.1 利用場面と画面の大きさ

1節の表の場面を、画面の側から読む。

| 場面 | 誰が | 端末・状況 | 回数 | 根拠 |
| --- | --- | --- | --- | --- |
| 診察の後に次の予約を取る | 医事職員（会計の窓口）、医師・看護師が取ることもある | 窓口の据え置きPC。患者が目の前にいて診察券がある | 1日に数十件 | REQ-101 の1。回数・端末は【推測：P-02、P-07】 |
| 電話で予約を受ける・変える・取り消す | 医事職員 | 受付の席。電話を肩に挟み、片手か両手でキーボード。保険証も診察券もない | 1日に数件〜十数件 | 1節の表、HZ-205。回数は【推測】 |
| 予約の患者が来院して受け付ける | 医事職員 | 受付の窓口。後ろに人が並ぶ。診察券を受け取る | 予約の患者の数だけ（1日に数十件） | REQ-103 の1。【推測：P-07】 |
| その日の予約の進み具合を見る | 医師・看護師・医事職員・管理栄養士（栄養指導だけ） | 各自の席。朝と手の空いたとき | 1人が1日に数回〜十数回 | REQ-101 の3。回数は【推測：P-01】 |
| 来なかった予約を片付ける | 医事職員 | 診療の終わりか翌朝。患者はいない | 1日に数件 | 1節の表、3.5。時刻は【推測】 |

- 画面の大きさ：1366×768 を最小、1920×1080 を主とする（P-03）。予約一覧は、1366×768 の本体（約 1160×570。帯1・帯2・左の行き先の列を除く）に 11 列を収める（受付一覧 14.3 の12列と同じ考え）。
- キーボードだけで、予約を作る・予約一覧から受け付ける・来院せずにする・取り消す、の流れを最後まで通せることを重く見る（P-04、UI-7-1）。

### 13.2 画面の一覧と移り方

| 記号 | 画面 | 種類 | 使い手（表示の補助。許可はサーバー） | 主な API |
| --- | --- | --- | --- | --- |
| 画面AP1 | 予約一覧（日ごと／予約日を過ぎて未処理） | 業務画面（行き先の列から開く） | `appointment.manage.view` か `appointment.manage.nutrition.view`（管理栄養士は栄養指導の行だけ） | `GET /api/appointments`、13.11 の1 |
| 画面AP2 | 患者の予約（画面C の中の節） | 患者の基本情報（`patients-ui.md` 画面C）の節。患者を開いているときだけ | 同上 | `GET /api/patients/{patientId}/appointments`、`GET /api/appointments/{id}?patientId=` |
| 画面AP3 | 予約を作る／予約を変える | 画面C の中の入力の段 | `appointment.manage`（管理栄養士は `.nutrition` で栄養指導だけ） | `GET /api/reception/options`、`POST /api/appointments`、`POST …/change` |
| 画面AP4 | 来院せずにする | ダイアログ（AP1・AP2 から） | 同上 | `POST …/no-show` |
| 画面AP5 | 予約を取り消す | ダイアログ（AP1・AP2 から） | 同上 | `POST …/cancel` |
| 画面AP6 | 来院せずを戻す | ダイアログ（AP1・AP2 から） | 同上 | `POST …/revert-no-show` |
| 画面R2（足す） | 受付を作る：予約から | 画面C の中の段（`visit-flow.md` 14.4 に「予約から」の形を足す） | `appointment.manage`（受付の権限。管理栄養士は持たない） | `POST /api/encounters`（`appointmentId`・`revertNoShow`） |
| 画面R1・R3（足す） | 受付一覧の「予約」の印、受付の取消の後の知らせ | `visit-flow.md` 14.3・14.5 | 変えない | `GET /api/encounters`、`POST /api/encounters/{id}/cancel`（`restoredAppointmentId`） |

```
帯1・帯2（上に留める。UI-2-1）
左の列（行き先）：受付一覧／［予約一覧］（今の順は experience-design.md 3.3.1）／患者を探す（F2）／新しい患者を登録する／…

予約一覧（画面AP1）──行を選ぶ──▶ 選んだ行の操作の帯（13.4）
   ├［患者を開いて受け付ける］（本日・予約済み／来院せず）──▶ 患者を開く ──▶ 画面C ＋ 受付の段「予約から」（画面R2）
   │        └［受け付ける］／［来院せずを戻して受け付ける］──▶ 画面C（「受付しました（予約 10:00 から）」を残す）
   ├［来院せずにする］（予約の日が今日以前・予約済み）──▶ 画面AP4 ──来院せずにする──▶ 画面AP1（読み直す）
   ├［来院せずを戻す］（来院せず）──▶ 画面AP6 ──▶ 画面AP1
   ├［患者を開く］──▶ 患者を開く ──▶ 画面C の予約の節（画面AP2。その予約の行を選んだ状態）
   └［予約を取り消す］（予約済み）──▶ 画面AP5 ──取り消す──▶ 画面AP1
           └（予約の日が今日以前なら）［来院せずにするに切り替える］──▶ 画面AP4

患者を探す（F2）──▶ 患者を開く ──▶ 画面C
   ├ 予約の節（画面AP2）──［予約を作る］──▶ 画面AP3 ──予約する──▶ 画面AP2（「予約しました」を残す）
   │      └ 行を選ぶ ──［予約を変える］──▶ 画面AP3（変更）／［来院せずにする］［来院せずを戻す］［予約を取り消す］──▶ AP4〜AP6
   │                  ──［履歴を見る］──▶ 行の下に出来事の一覧（13.9）
   └［受付する］──（本日の予約があれば、どの予約で受け付けるかを選ぶ。13.6）──▶ 画面R2
受付一覧（画面R1）──［受付を取り消す］──▶ 画面R3（予約から作った受付なら「予約は予約済みに戻ります」）──▶ 画面R1（知らせ）
```

- **患者を開く**は、`patients-ui.md` 2.2 の口をそのまま使う（帯2の切り替え、UI-3-6 の知らせ、保存していない入力があれば UI-3-8 の知らせ、開く理由を選ぶ段）。予約一覧から開く患者は本日の受付がまだないので、医療機関が理由を選ばせる設定なら、開く理由を選ぶ段が出る（「来院の準備」を選ぶ）。経路ごとに別の作りにしない（13.13 の U4）。
- **どの操作が患者を開くか**：予約の中身（メモ・理由・履歴）を読む・予約を作る・変える・予約から受け付けるは、患者を開いてから画面C の中で行う（UI-3-7。帯2の患者と操作の対象を同じにする。1件の予約の API が `patientId` を必須にしているのもこの形に合う）。来院せずにする・戻す・取り消すは、予約一覧から患者を開かずにダイアログで行ってよい（受付の取消 画面R3 と同じ扱い。一覧の行の識別情報をダイアログに出し、本文の `patientId` は一覧の行の値。片付けで何件も続けるときに、1件ごとに患者を開き直させないため）。画面C を開いているときに AP2 から同じ操作をするときは、本文の `patientId` は開いている患者。
- 画面C の予約の節と段は、開いている患者に結び付く。別の患者を開いたら、入力中の予約の段は閉じ（保存していない入力があれば UI-3-8 の知らせ）、入力を新しい患者に引き継がない（REQ-204 の3）。
- **遅れて届いた応答の当て先**（v0.11。PR #377 のセキュリティのレビューの必須M1）：AP2 の患者ごとの予約の読み出しと、R2 の「本日のほかの予約」「どの予約で受け付けるか」の読み出しは、`Workspace`（`web/src/shell/Workspace.tsx`）の開いた回の印（`generation`・`openedToken`）で、頼んだときの回の応答だけを当てる（または、開いた回ごとに作り直す部品にする。既にある診察・会計の段の `key={…:${opened.token}}` と同じ形）。画面ごとに独自の当て方を書かない。患者Aの予約の応答が、患者Bを開いた後に届いても、Bの帯2の下にAの予約や選択肢を出さない（`docs/process/workflow.md` のリスク区分の例、lessons の「画面」）。
- URL に患者情報を入れない（`patients-ui.md` 2.2）。予約一覧の URL は日付だけを持ってよい（例：`/appointments?date=2026-12-06`）。

### 13.3 画面AP1：予約一覧

```
+---------------------------------------------------------------------------------------------------------------------+
| 予約一覧  [前の日] [2026/12/06（日）] [次の日] [今日]   担当医 [すべて ▼]   10:42 時点の内容  [一覧を読み直す]                |
| 予約 14件（予約済み 6・来院 3・受診済み 2・来院せず 1・取り消し 2）                                                       |
| 要対応：予約日を過ぎて未処理の予約 3件（過去90日） [表示する]      要確認：受付と食い違いのある予約 0件                       |
+---------------------------------------------------------------------------------------------------------------------+
| 時刻          | 患者ID  | 氏名      | カナ          | 生年月日（年齢）     | 性別 | 診療科    | 担当医    | 種類     | 状態                    | メモ |
| 09:00〜09:15  | 0001234 | 架空 太郎 | ヤマダ タロウ  | 1980/01/01（満46歳） | 男   | 内科      | 架空 一郎 | 診察     | 受診済み                |      |
| 09:30〜09:45  | 0003456 | 架空 花子 | スズキ ハナコ  | 1975/05/05（満51歳） | 女   | 糖尿病内科 | 架空 二郎 | 診察     | 来院                    | あり |
|                 同じ読みの患者あり（印の行。印があるときだけ、氏名の下に文字で）                                                   |
| 10:00〜10:30  | 0000789 | 架空 次郎 | タナカ ジロウ  | 1990/02/02（満36歳） | 男   | 糖尿病内科 | ―        | 栄養指導 | 予約済み                |      |
| 10:30〜10:45  | 0002222 | 架空 三郎 | タナカ サブロウ | 1985/03/03（満41歳） | 男   | 内科      | 架空 一郎 | 診察     | 取り消し（患者の都合）   |      |  ← 灰系の背景
| 11:00〜11:15  | 0004444 | 架空 四郎 | サトウ シロウ  | 1970/04/04（満56歳） | 男   | 内科      | 架空 一郎 | 検査のみ | 来院せず                |      |
+---------------------------------------------------------------------------------------------------------------------+
| 選んだ行：患者ID 0000789  架空 次郎（タナカ ジロウ）1990/02/02（満36歳）  本日 10:00〜10:30 糖尿病内科 栄養指導 予約済み      |
|   [患者を開いて受け付ける]   [患者を開く]   [来院せずにする]               （間を空ける）              [予約を取り消す]        |
+---------------------------------------------------------------------------------------------------------------------+
```

優先順位：見出し（日付と曜日・いつの時点の内容か）→ 件数と要対応・要確認の件数 → 一覧の行（時刻 → 識別情報 → 診療科・担当医・種類 → 状態）→ 選んだ行の操作の帯。

- **日付**：既定は今日（応答の `serverToday`。端末の時計を使わない）。日付の欄は `YYYY/MM/DD` と8桁の数字のどちらでも入れられ、曜日を添えて出す（UI-8-7）。今日でない日を見ているときは、日付の横に「（本日ではありません）」を文字で出す（翌日の一覧を今日のものと読んで受け付けようとする誤りを防ぐ。予約から受付は本日の予約だけなので、ほかの日の行には受付の操作を出さない）。
- **担当医で絞る**：選択の欄（「すべて」と、`GET /api/reception/options` の医師）。絞っているときは件数の行に「担当 架空 一郎 だけを表示」と出す（絞ったまま「予約が少ない」と読み違えないため。UI-6-10）。
- **列**（REQ-101 の3、UI-3-10）：時刻（開始〜終了。終了は開始＋長さを画面で足す）、患者ID、氏名、カナ、生年月日（年齢）、性別、診療科、担当医（なければ「―」）、種類（診察・検査のみ・栄養指導）、状態、メモ（`hasMemo` のとき「あり」。中身は出さない。7.1）。患者ID・氏名・生年月日は折り返さない（UI-8-6）。
- **印**（UI-3-4、UI-3-10）：「同じ読みの患者あり」「同一人物の疑い」を、印がある行だけ氏名の下の2段目に文字で出す（受付一覧 14.3 と同じ形）。
- **並び**：開始時刻の順。取り消し・来院せずの行も同じ並びの位置に出し、隠さない（REQ-101 の4・7。隠す絞り込みは置かない。受付一覧 14.13 の U3 と同じ）。
- **状態の列**（UI-4-1、UI-4-3）：次の文字と形で出す。

| 予約の状態（6.1）と条件 | 列の文字 | 形 | 理由 |
| --- | --- | --- | --- |
| `booked` | 「予約済み」 | 基本の見た目 | ― |
| `booked` で `overdue` | 「要対応：予約日を過ぎて未処理（予約済み）」 | 注意の枠（UI-6-9 の「注意」。赤は使わない。UI-8-4） | 片付けるべき行を、文字と形の両方で拾えるようにする（3.5） |
| `arrived` | 「来院」 | 基本の見た目 | ― |
| `fulfilled` | 「受診済み」 | 基本の見た目 | ― |
| `noshow` | 「来院せず」 | 基本の見た目。**灰にしない** | 来院せずは受診が途切れた手がかりで、有効な事実（HZ-201）。取り消しと同じ灰にすると「済んだ・関係ない行」と読まれ、2つが見分けにくくなる |
| `cancelled` | 「取り消し（患者の都合）」のように理由の種類を添える | 灰系の背景（ui-guidelines 4節の「取消」の形。打ち消し線は使わない） | 取り消しは予約として無効。理由の種類を添えると「登録の誤り」の取り消しが一覧で分かる |
| 受付と食い違い（13.11 の2） | 「要確認：受付と食い違い（予約は来院）」のように、今の状態を括弧で添える | 注意の枠 | HZ-206 の (b)。13.12 |

  色は「要対応」「要確認」の注意の枠のほかに付けない（状態は進み具合で、誤りではないため。UI-8-4）。状態の文字は 6.1 の名前と同じにする（「取消」でなく「取り消し」。6.1 の名前に合わせ、受付の「取消」と別の言葉にして、受付の取消と予約の取り消しを混ぜない）。
- **件数の行**：状態ごとの件数。0件の状態も「0」と出す。管理栄養士には「栄養指導の予約だけを表示しています」を添える（ほかの予約がないと読み違えないため。7.1）。
- **要対応・要確認の件数**：「予約日を過ぎて未処理の予約 N件（過去90日）」と「受付と食い違いのある予約 N件」。0件でも出す（読めなかったときは「件数を読み込めません」と出し、0件と同じ見た目にしない。UI-6-10）。［表示する］で、日をまたいだ一覧（下）に切り替える。どちらも 13.11 の1・2 の API が要る。
- **予約日を過ぎて未処理の一覧**：同じ画面の表示の切り替え（見出しを「予約一覧：予約日を過ぎて未処理（過去90日）」にし、［日ごとの一覧に戻る］を置く）。列の先頭に「予約の日（曜日）」を足し、予約の日の古い順に並べる。行の操作は［来院せずにする］・［患者を開く］・［予約を取り消す］（13.4）。
- **待ち時間・遅れ**：予約の時刻を過ぎても来ていない行に「遅れ」などの印を付けない（どれだけ過ぎたら印を付けるかを ZERO が決めることになり、職員の判断を置き換えるため。受付一覧 14.3 の待ち時間と同じ考え）。
- **読み直し**：自動の反映はしない。読み直すのは、［一覧を読み直す］、画面を開いたとき、日付・担当医を変えたとき、AP4〜AP6 の操作の後、画面C から戻ったとき。見出しに「10:42 時点の内容」（応答を受けた時刻。13.11 の3）を出す。
- **選んだ行の操作の帯**：受付一覧 14.3 と同じ形（行ごとにボタンを並べず、選んだ行の患者と予約を大きく出してから操作させる。UI-2-6、UI-3-7）。

**器への載せ替え（#823。チケットの画面の設計）**：上から、見出しの行・日付と担当医の行・知らせ・一覧・選んだ行の帯を置き、一覧だけがスクロールする（受付一覧 #819 と同じ型）。表は共通部品 `Table` で、患者ID・氏名・カナを左に、状態の列を右の端に留める（患者を見分ける列を覆う幅では留めず、「状態の列は右にあります（横に送ると見えます）」を出す）。状態の見せ方は、予約済み・来院・受診済み・来院せずが同じ形のラベル、取り消しだけが灰系、要対応と要確認だけが注意の印。

実装で決めたこと（#823）：

- 日付・担当医・一覧の種類を変えて読み込みに失敗したときは、前に読んだ一覧を残し、見出し・列・日付の欄・担当医も残した一覧のものにする。知らせは「予約一覧を読み込めませんでした。通信を確かめて、もう一度選んでください。出ているのは、前に読んだ一覧（2026/12/06（日））です。」。選び直した日の見出しの下に前の日の患者が並ぶと、別の日の予約を操作しうるため。
- 一覧から行が消えて、フォーカスの行き先がなくなるときは、画面の見出しに移す（別の行を自動では選ばない）。
- 日付と担当医の行は、一覧を1回読めてから出す。
- 行の高さは2段分で一定にする（選んで「選択中」の印が付いても、下の行がずれない）。

### 13.4 選んだ行の操作（予約の状態ごと）

予約一覧（AP1）と患者の予約（AP2）の両方で同じ。出す条件は表示の補助で、許可はサーバー（7.1）。

| 予約の状態と条件 | 出す操作（左から。右端だけ間を空ける） | Enter の既定 | 出さない理由・押せない理由の文 |
| --- | --- | --- | --- |
| 予約済み・本日 | ［患者を開いて受け付ける］［患者を開く］［来院せずにする］ … ［予約を取り消す］ | ［患者を開いて受け付ける］（受付の権限があるとき。ないときは［患者を開く］） | ― |
| 予約済み・明日以降 | ［患者を開く］ … ［予約を取り消す］ | ［患者を開く］ | 来院せず・受付は出さない（7.1 の 422 `appointment-not-yet-due`、6.3 の4）。帯に「予約の日の前は、来院せず・受付はできません」と出す |
| 予約済み・予約日を過ぎて未処理 | ［来院せずにする］［患者を開く］ … ［予約を取り消す］ | ［来院せずにする］ | 受付は出さない。帯に「予約の日が過ぎているため、この予約からは受け付けられません。来院したときは、来院せずにしてから予約なしで受け付けます」と出す（6.3 の4）。変更も出さない（409 `appointment-overdue`） |
| 来院せず・本日 | ［来院せずを戻して受け付ける］［患者を開く］［来院せずを戻す］ | ［来院せずを戻して受け付ける］ | ― |
| 来院せず・本日でない | ［患者を開く］［来院せずを戻す］ | ［患者を開く］ | 受付は出さない（本日でない） |
| 来院 | ［患者を開く］［受付一覧で見る］ | ［患者を開く］ | 取り消し・来院せずは出さない。帯に「来院した予約は取り消せません。受付が誤りなら、受付一覧で受付を取り消すと予約は予約済みに戻ります」と出す（409 `appointment-arrived`） |
| 受診済み・取り消し | ［患者を開く］ | ［患者を開く］ | 終わりの状態（6.1）。取り直しは新しい予約 |
| 要確認：受付と食い違い | ［患者を開く］［受付一覧で見る］（本日のとき。移る先は (b) では `mismatchEncounterId`、(a) では `encounterId`。13.11 の2） | ［患者を開く］ | 予約の操作は出さない。帯に 13.12 の文を出す |

- ［予約を変える］は AP2 の帯だけに出す（予約済み・予約日を過ぎていないとき）。予約一覧からは［患者を開く］で AP2 に移る（中身を変えるのは患者を開いてから。13.2）。
- ［予約を取り消す］はほかの操作と間を空けて右に置き、形を変える（UI-2-6）。［来院せずにする］は左の並びに置き、取り消しと離す（押し間違いで別の状態にする誤りを、位置でも防ぐ）。
- ［受付一覧で見る］は受付一覧（画面R1）を開き、結び付いた受付（`encounterId`）の行を選んだ状態にする。本日でない予約には出さない（受付一覧は本日だけ。`visit-flow.md` 14.3）。

### 13.5 画面AP2・AP3：患者の予約と、予約を作る・変える（画面C の中）

```
画面C（患者の基本情報）の節「予約」
+---------------------------------------------------------------------------------------------------+
| 予約   [予約を作る]                                                                                  |
| これからの予約                                                                                       |
| 2026/12/06（日） 10:00〜10:30 | 糖尿病内科 | ―         | 栄養指導 | 予約済み               | メモあり     |
| 2027/01/08（金） 09:30〜09:45 | 内科       | 架空 一郎 | 診察     | 予約済み               |              |
| 過去の予約（90日）                                                                                   |
| 2026/11/02（月） 09:00〜09:15 | 内科       | 架空 一郎 | 診察     | 来院せず               |              |
| 選んだ行：2027/01/08（金）09:30〜09:45 内科 診察 予約済み                                             |
|   [予約を変える] [履歴を見る] …（13.4 の操作）                              [予約を取り消す]          |
+---------------------------------------------------------------------------------------------------+
```

- **#820 で変えた形**（上の図は載せ替えの前のもの）：画面Cの半分の幅の札に入れ、列は「日時（日と時刻の2段）」「診療科・担当医（2段）」「種類」「状態（メモありを添える）」の4つにする。**受け付けるボタンはこの札に置かず、画面Cの「本日」の札だけに置く**（`patients-ui.md` 4.5。取り消しなどの重い操作から離し、入口を1つにする）。選んだ予約の操作は、［来院せずにする］［来院せずを戻す］を通常の形、［予約を取り消す］を右端の重い操作の形にする。「本日」の札も、同じ1回の読み出しの、サーバーの今日の分から描く。
- 患者の予約（`GET /api/patients/{patientId}/appointments`。既定の範囲は今日から先と過去90日）を「これからの予約」（日時の早い順）と「過去の予約」（新しい順）に分けて出す。患者の識別情報は帯2と画面C の見出しで見る（この API は識別情報を返さない）。
- 空：「これからの予約はありません」「過去90日の予約はありません」を分けて出す（UI-6-10）。
- メモの中身は、行を選んで［履歴を見る］を押したときに 1件の予約の API で読み、出来事の一覧と一緒に出す（13.9。読むたびに `reception.appointment_viewed` が残るので、行を選ぶだけでは読まない）。

画面AP3：予約を作る（［予約を作る］で節の上に段を出す）

```
+------------------------------------------------------------------------------------------------+
| 予約を作る  対象：患者ID 0001234  架空 太郎（ヤマダ タロウ）1980/01/01（満46歳） 男                  |
| ┌注意：同じ読みの患者がいます（同一人物の疑いの印があるときも同じ形）─────────────────────┐       |
| │ 電話のときは、相手に生年月日を言ってもらい、入れてください。                            │       |
| │ 聞いた生年月日* [__________]  → 1980/01/01（満46歳）この患者と合っています              │       |
| └──────────────────────────────────────────────────────────┘       |
| 予約の日*  [__________] → 2026/12/11（金）                                                       |
| 開始*      [__:__]        長さ*（分） [__] （5〜480）                                             |
| 診療科*    ( ) 内科  ( ) 糖尿病内科                                                              |
| 担当医     [指定なし ▼]（初めは「指定なし」。予約の担当医は任意）                                  |
| 種類*      ( ) 診察  ( ) 検査のみ  ( ) 栄養指導                                                  |
| メモ       [______________________________]（500文字まで。患者に関わることを書く欄。ログには出ません） |
|                                               [やめる]    （間を空ける）    [予約する]          |
+------------------------------------------------------------------------------------------------+
```

- **対象の患者**を段の見出しに出す（UI-3-7）。予約は患者を開いてからだけ作る（予約一覧から患者を選ばずに作る経路は置かない）。電話で患者を探す画面A（`patients-ui.md` 4.1）は変えない（全場面で共通のため）。代わりに、この段で生年月日を照らす。
- **本人の確かめ（HZ-205）**：開いている患者に「同じ読みの患者あり」か「同一人物の疑い」の印があるとき（帯2と同じ情報）、段の先頭に注意の枠を出し、「聞いた生年月日」を必須にする。入れた日付が開いている患者の生年月日と合えば「この患者と合っています」、合わなければ欄の近くに「開いている患者の生年月日（1980/01/01）と合いません。別の患者かもしれません。［患者を探し直す］」と出し、［予約する］を押せない（UI-5-7 と同じく理由を文字で出す）。［患者を探し直す］は画面A を開く（F2 と同じ。入力は引き継がない）。
  - 印のない患者では、この欄を出さない。比べた案：(a) 全員に生年月日を入れさせる。窓口で診察券を見て予約を取る場面（最も多い）でも毎回1欄増え、P-07 の「読まずに入れる」癖がつく。取り違えの起きやすい条件（同じ読みの患者がいる）に絞る。(b)「確かめた」のチェックだけ。読まずに付けられ、照らしたことにならない。(c) 確かめを置かず、作った後の知らせだけ。電話を切った後に気づいても、相手に確かめ直せない。
  - 窓口で本人が目の前にいるときも、印のある患者では同じく入れる（診察券・保険証の生年月日を見て入れてよい）。場面で分けない（電話か窓口かを画面が知る手段がなく、職員に選ばせると選び間違いで確かめが抜けるため）【推測：P-07】。
  - この照らしは画面だけのもので、サーバーには送らない（7.1 の本文に欄がない）。最後の守りではなく、職員が気づくための手段（10.2 の対策の限界のとおり）。
- **欄**：予約の日・開始・長さ・診療科・種類は必須。担当医は任意で、初めの値は「指定なし」とする（v0.13 で実装に合わせた。#387 の画面のレビューの推奨 R1）。予約の担当医は受付に引き継ぐ予定の値にすぎず、受け付けるときに受付の段（14.4）で担当医を選び直すため、選び忘れが記録の取り違えにつながらない。前の患者の値は持ち越さない（段は開くたびに作り直す。13.2）。ほかの必須の欄には既定の値を入れない（受付の段 14.4 と同じ。前の患者の値のまま見ずに送られることを防ぐ）【推測：P-07】。例外：次回の目安から段を開いたときは、診療科・担当医にもとの受付の値を初めから入れる（`next-visit-guide.md` 14.5。13.6 と同じ理由）。長さは数字の欄で、欄の近くに「5〜480（分）」と先に書く（UI-6-4）。
  - 予約の日：8桁の数字か `YYYY/MM/DD`。読み取った日付を曜日つきで欄の右に出す（UI-8-7。曜日は予約で判断に効く）。今日より前の日付は送る前に欄の近くで止める（「今日より前の日には予約できません」。サーバーも 422 `appointment-in-past`）。今日で時刻が過ぎているときも同じ。
  - 管理栄養士（`appointment.manage.nutrition` だけ）：種類は「栄養指導」だけを出し、選んだ状態にする（選べる値が1つなので、ここだけ既定を入れる。7.1 の 403 を画面で起こさないため）。
  - 診療科・医師の候補が空：「予約に使う診療科（または担当医の候補）が登録されていません。管理者に知らせてください」。［予約する］を押せなくする。
- **確かめの重さ**：予約の作成は「軽い」とし、ダイアログを出さない。予約は取り消せ、対象の患者は段の見出しと帯2に出ており、印のある患者は上の本人の確かめがあるため（13.8）。
- **409 `same-day-appointment-exists`**（REQ-101 の5）：段の中、［予約する］の上に「注意：この患者には、2026/12/11（金）にすでに予約があります：10:00 診察。もう1件入れるときは［それでも予約する］を押してください」と出す（止めない知らせ。理由の欄は置かない。API が理由を受けないため）。［それでも予約する］は `sameDayAcknowledged = true` で送る（同じ `requestId`。中身が同じなので 200 か 201）。入力は消さない。
  - 知らせを読む前に2件目が入らないようにする（#1273）：［予約する］が［それでも予約する］に替わってから1秒の間のマウスの押しと、ダブルクリックの2回目以降は受けない。フォーカスは、替わるのと同時に知らせへ移すので、Enter を続けて押しても送らない。キーボードでボタンまで進んで押したときは、待たせずに送る。受けなかったら、フォーカスを知らせへ戻す（ボタンに残すと、続く Enter・Space で2件目が入る。#820）。
  - 知らせは「どの日のものか」を持つ。断られた後に予約の日を変えたら（次回の目安の［○○を入れる］で変わったときも）、知らせを消して［予約する］に戻し、確かめ済みの印なしで送る（#820。前の日の知らせを見ただけで、別の日の2件目が知らせなしに入らないように）。時刻・種類を変えただけでは消さない。
  - 知らせを出すとき、知らせの上端から操作の列までが見える位置へ送る（#820）。
- **409 `identity-link-acknowledgement-required`**：受付の段（14.4）と同じ選択（「この患者（患者ID ○○）で予約する」／「［相手の患者（患者ID ○○）を開く］」）を、段を開いた時点から出す（印のある患者では、本人の確かめの枠の下に並べる）。
- **送った後**：201 で段を閉じ、予約の節の上に次を残す（UI-4-7。次の患者を開くまで消さない。フォーカスはこの知らせ）：
  ```
  | 予約しました：2026/12/11（金）10:00〜10:15 内科 担当 架空 一郎 診察                               |
  |   予約した患者：患者ID 0001234 架空 太郎（ヤマダ タロウ）1980/01/01（満46歳）男  ［同じ読みの患者あり］ |
  ```
  患者の識別情報と印は 201 の応答の値で出す（7.1。画面が持っていた値でなく、サーバーが予約した患者の値で、電話を切る前に読み上げて確かめられるようにする。HZ-205）。応答の患者IDが開いている患者と違えば（起きないはずの食い違い）、「予約した患者が、開いている患者と違います。予約を確かめてください」を誤りの形で出す。
- **二度押し・結果が分からない失敗**：［予約する］は送信の間押せない（UI-5-6）。`requestId` は段を開くたびに作る。応答が届かない・503 `commit-outcome-unknown` では、入力を変えられないまま「予約できたかどうか確かめられませんでした。［予約されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には予約しません）」と出し、同じ `requestId` で送り直す（14.4 と同じ形）。409 `request-id-reused`（起きないはずの形）では「この入力は既に別の内容で送られています。予約の一覧を読み直しました」と出して節を読み直す。
- **Enter**：段の欄で Enter を押すと［予約する］（軽い操作。UI-7-5）。足りない欄があれば送らず、最初の空いた欄にフォーカスを移す（UI-6-5）。メモの欄の Enter は改行にせず（1行の欄）、日本語の変換の Enter では送らない（UI-7-8）。

画面AP3：予約を変える（AP2 の［予約を変える］）

- 同じ段を「予約を変える」の見出しで出し、欄に今の値（1件の予約の API の値）を入れて出す。変えた欄は、欄の横に「元：10:00」と前の値を出す（何を変えたかを送る前に見比べるため）。
- 変更の理由の欄（任意、200文字まで）を足す。
- 本人の確かめの枠は出さない（予約の患者は変わらない。5.2）。
- 送るのは変えた欄だけ（7.1）。`expectedSequence` は段を開いたときの `lastSequence`。
- 409 `appointment-changed`：「この予約は、開いた後に変更されています。最新の内容を読み直しました。あなたの入力は残っています」と出し、欄の横の「元：」を最新の値に替える（UI-6-7。API は誰が変えたかを返さないので「別の職員」とは書かない）。最新の状態が予約済みでなければ（来院した・取り消した）、段を閉じて「この予約は今『来院』です。変更できません」と出す。
- 409 `appointment-overdue`・422 `appointment-in-past`・409 `same-day-appointment-exists`：作るときと同じ所に同じ形で出す。
- 確かめの重さ：「軽い」（前の内容は履歴に残る。6.1）。

### 13.6 画面R2 に足す：予約から受付を作る

予約一覧の［患者を開いて受け付ける］・［来院せずを戻して受け付ける］、または画面C の［受付する］から、`visit-flow.md` 14.4 の段を「予約から」の形で開く。

```
+------------------------------------------------------------------------------------------------+
| 受付を作る（予約から）  対象：患者ID 0001234  架空 太郎（ヤマダ タロウ）1980/01/01（満46歳） 男        |
| 本人の確かめ：来院した方の診察券の患者ID、または氏名と生年月日を、上の対象の患者と照らしてください         |
| ┌注意：同じ読みの患者がいます（同一人物の疑いの印があるときも同じ形）─────────────────────┐       |
| │ 来院した方の生年月日* [__________]（言ってもらうか、保険証で）→ この患者と合っています        │       |
| └──────────────────────────────────────────────────────────┘       |
| 結び付ける予約：本日 10:00〜10:15  内科  担当 架空 一郎  診察（予約のメモあり）                       |
|   この患者の本日のほかの予約：14:00〜14:30 栄養指導（予約済み）                                     |
| ┌（来院せずのときだけ）この予約は「来院せず」になっています。受け付けると、来院せずを戻してから ┐       |
| │ 受け付けます（戻したことは予約の履歴に残ります）                                       │       |
| └──────────────────────────────────────────────────────────┘       |
| 診療科*    (●) 内科（予約の値）  ( ) 糖尿病内科                                                   |
| 担当医*    [架空 一郎（予約の値） ▼]                                                              |
| 来院の種類* ( ) 初診  ( ) 再診                                                                    |
|                                 [やめる]    （間を空ける）    [受け付ける]／[来院せずを戻して受け付ける] |
+------------------------------------------------------------------------------------------------+
```

- **患者を先に開く**（6.3、`visit-flow.md` 14.4）：予約一覧から来たときは、患者を開いた後に、この段を開いた状態の画面C を出す。段の本文の `patientId` は開いている患者、`appointmentId` は選んだ予約。段を開いた後に別の患者を開いたら段を閉じる（13.2）。
- **本人の確かめ（HZ-205）**：段の見出しの次に「本人の確かめ」の一文を必ず出す。開いている患者に「同じ読みの患者あり」か「同一人物の疑い」の印があるときは、予約の段（13.5）と同じ注意の枠と「来院した方の生年月日」の必須の欄を出し、合うまで実行のボタンを押せない。合わないときの文は「対象の患者の生年月日（1980/01/01）と合いません。予約の患者が来院した方と違うかもしれません。受け付けずに、予約の患者を確かめてください」。予約の患者そのものが誤っていた（電話の予約の取り違え）ときに、受付・診療録・会計へ伝わる前にここで止めるため（10.2）。そのときの直し方（予約を「登録の誤り」で取り消し、正しい患者を開いて予約なしで受け付ける）を、文の下に1行で出す。
  - 印のない患者では欄を出さず、一文だけにする（13.5 と同じ理由。毎回の入力で照らす癖が薄れるのを避ける）【推測：P-07】。
- **結び付ける予約**（HZ-204 の限界）：予約の日・時刻・診療科・担当医・種類と、メモの有無を出す（中身は出さない）。この患者の本日のほかの予約（取り消し・受診済みを除く）があれば、その下に並べて出す（同じ患者の別の予約に結び付ける誤りに気づくため）。値は患者の予約の API（今日の分）から出す。
- **画面C の［受付する］から開いたとき**：この患者に本日の予約（予約済み・来院せず）があれば、段の最初に次の選択を出す。最初はどれも選んでいない。選ぶまで実行のボタンを押せない。
  ```
  | この患者には本日の予約があります。どれで受け付けますか*                        |
  |  ( ) 10:00〜10:15 内科 担当 架空 一郎 診察 の予約で受け付ける                  |
  |  ( ) 14:00〜14:30 栄養指導 の予約で受け付ける                                 |
  |  ( ) 予約なしで受け付ける                                                  |
  ```
  理由：予約なしで作った受付には後から予約を結び付けられない（3.3 の制約）。予約のある患者を気づかずに予約なしで受け付けると、予約が予約済みのまま残り、後で誤って来院せずにされうる（10.2）。本日の予約がない患者では、この選択を出さず 14.4 のまま。
- **診療科・担当医の初めの値**：予約の値を入れて出し、「（予約の値）」と添える（6.3 の6）。14.4 の「既定の値を入れない」の例外で、理由は、予約の値はこの患者のために職員が決めた値で、前の患者の値や医療機関の既定と違うため。予約に担当医がなければ「選んでください」のまま。**来院の種類は入れない**（予約は来院の種類を持たない。14.4 のとおり選ばせる）。
- **来院せずの予約**（`revertNoShow`）：状態が来院せずのとき、上の枠の文を出し、実行のボタンの文字を［来院せずを戻して受け付ける］にして、`revertNoShow = true` で送る。別のダイアログは出さない（段の中の文とボタンの文字が確かめになる。UI-5-3、UI-5-8）。段を開いた後に別の職員が来院せずにしたとき（409 `appointment-noshow`）は、同じ枠を出してボタンを切り替え、もう一度押させる（自動では送り直さない）。
- **409 の出し分け**（段の中、実行のボタンの上に。入力は消さない）：

| 応答 | 出す文 | 次の操作 |
| --- | --- | --- |
| `appointment-patient-mismatch` | 「開いている患者と、予約の患者が違います。受け付けていません。予約一覧から、予約の患者を開き直してください」 | 段を閉じる。予約の患者を自動では開かない（別の患者に黙って切り替えないため。UI-3-6） |
| `appointment-not-today` | 「この予約は本日の予約ではありません。受け付けていません。来院した場合は予約なしで受け付けます」 | ［予約なしで受け付ける］（段を予約なしの形に替える。入力は残す） |
| `appointment-noshow` | 上の来院せずの枠 | ［来院せずを戻して受け付ける］ |
| `appointment-already-arrived` | 「この予約は、既に受け付けられています」 | ［受付一覧で見る］（応答の `encounterId` の行を選んで受付一覧を開く） |
| `appointment-cancelled` | 「この予約は取り消されています。受け付けていません」 | ［予約なしで受け付ける］ |
| `appointment-not-found` | 「この予約が見つかりません。予約一覧を読み直してください」 | 段を閉じる |
| `same-day-encounter-exists`・`identity-link-acknowledgement-required` | 14.4 のとおり | 14.4 のとおり |

- **送った後**：14.4 の「受付しました：…」に「（予約 10:00 から）」を足す。来院せずを戻したときは「（予約 10:00 から。来院せずを戻しました）」。
- 二度押し・結果が分からない失敗・Enter は 14.4 のとおり（同じ `requestId` の比べに `appointmentId` が入る。7.2）。生年月日の欄で Enter を押しても、合っていなければ送らない。
- 確かめの重さ：14.4 と同じ「軽い」（記録のない間は取り消せ、取り消すと予約は予約済みに戻る。6.4）。

### 13.7 画面AP4：来院せずにする（ダイアログ）

```
+--------------------------------------------------------------------------------+
| 来院せずにする                                                                    |
| 患者ID 0004444  架空 四郎（サトウ シロウ）1970/04/04（満56歳） 男                    |
| 予約：2026/12/06（日）11:00〜11:15 内科 担当 架空 一郎 検査のみ  状態：予約済み          |
| 予約の日に来院しなかったことを記録します。                                           |
| ・患者から連絡があって予約をやめるときは、これでなく［予約を取り消す］を使います。       |
| ・後で来院したときは「来院せずを戻す」で戻せます（どちらも履歴に残ります）。             |
|                               [やめる]    （間を空ける）    [来院せずにする]           |
+--------------------------------------------------------------------------------+
```

- 段は「中くらい」（戻せるが記録に残り、受診中断の抽出の材料になる）。ダイアログに対象の患者（患者ID・氏名・カナ・生年月日・性別）と予約の中身を出す（UI-5-1 に準じる）。値は一覧（または AP2）の行の値。
- 取り消しとの違いを、ダイアログの本文の1文目（何を記録するか）と、使い分けの1文で書く（HZ-201 の限界）。実行のボタンの文字は［来院せずにする］（UI-5-3）。
- 最初のフォーカスは見出し（確かめる内容）。Enter 1回で実行しない（UI-5-4）。Esc で閉じ、一覧の同じ行にフォーカスを戻す（UI-7-6）。
- まとめて来院せずにする操作は置かない（1件ずつ、患者と予約を見てから。来院した患者を予約なしで受け付けていた場合などに、行ごとに気づく機会を残すため。UI-5-9 と同じ考え）。1日の件数は数件と見込む【推測】。
- 応答：200 で閉じ、一覧を読み直し、その行にフォーカスを戻し、見出しの下に「来院せずにしました：患者ID・氏名・予約の日時」を残す。409 `appointment-changed`：「この予約は、一覧を読んだ後に変更されています（今の状態：来院）。一覧を読み直しました」。422 `appointment-not-yet-due`：「予約の日の前は、来院せずにできません」（画面では出さない操作なので、一覧が古いときだけ）。409 `appointment-patient-mismatch`：「予約の患者が一覧と違います。一覧を読み直しました」。結果が分からない失敗：同じ `expectedSequence` で［来院せずにしたか確かめる］（10.1）。

AP4・AP5・AP6 は、#823 で共通の窓の部品（患者の枠・対象の予約・本文・押せない理由・操作の列）に載せ替えた。409・404・422 で断られた後は、実行のボタンをなくし、［閉じる］を左（［やめる］の場所）に出す。実行のボタンがあった場所には何も置かない（続けて押したときに、別の操作に当たらないようにするため）。403 では、［やめる］と実行のボタンを残し、理由を窓の中に出す。

送信中でも Esc で窓を閉じられる。閉じた後に「できた」と届いたら、知らせ（対象の患者の患者ID・氏名つき）を出して一覧を読み直す。409・404・422 で断られたと届いたら、一覧だけを読み直す。

403 と、結果が分からない失敗は、送った予約の患者と予約を入れて知らせる（#820。HZ-201）。予約一覧では知らせの場所、画面Cでは「予約」の札の先頭に出し、次の操作まで消さない。予約が多いと、押したボタン（表の下）から札の先頭が見えないので、画面Cでは知らせが見える所まで中身を送る（フォーカスは動かさない。UI-6-9）。窓が開いている間は閉じるまで待つ。職員がほかの札か入力の欄へ移っていたら送らない（書いている所・読んでいる所を動かさない）。

- 403（誤り）：「予約を取り消せませんでした：患者ID 0000101 架空 春子　2026/12/12（土）10:00〜10:15 内科 診察。」の後に、権限の文。ほかの2つの窓は「来院せずにできませんでした」「来院せずを戻せませんでした」
- 結果が分からない（注意。一覧も読み直す）：「予約を取り消せたかどうか確かめられませんでした：（患者と予約）。予約の今の状態を見て、変わっていなければ、もう一度操作してください。」。ほかの2つの窓は「来院せずにできたかどうか」「来院せずを戻せたかどうか」。窓の中で「分からない」と出た後に、Esc・［やめる］で閉じたときも同じ
- 別の患者を開いた後、ロック・ログアウトの後は出さない（UI-6-12）
- 閉じた後・読み直した後にフォーカスが body に落ちていたら、予約一覧では選んでいる行（なければ見出し）、画面Cでは「予約」の札の見出しへ移す（UI-7-6）

どの場合も、次は変えない（HZ-010・HZ-201）。

- いま選んでいる予約（送ったときの予約に戻さない）。
- 別の予約で開いている窓（閉じない）。
- 一覧の行と body 以外にあるフォーカス（窓の中・日付の欄など）。
- 読み込み中の、選び直した日付・担当医・一覧の種類（同じものをもう一度読む）。

### 13.8 画面AP5：予約を取り消す（ダイアログ）

```
+--------------------------------------------------------------------------------------+
| 予約を取り消す                                                                          |
| 患者ID 0002222  架空 三郎（タナカ サブロウ）1985/03/03（満41歳） 男                         |
| 予約：2026/12/11（金）10:30〜10:45 内科 担当 架空 一郎 診察  状態：予約済み                    |
| ┌（予約の日が今日以前のときだけ）注意：この予約は予約の日を過ぎています（本日のときは「本日の予約です」）┐ |
| │ 予約の日に来院しなかったのなら、取り消しでなく「来院せず」にします。                          │ |
| │ 取り消した予約は、受診が途切れた患者の確認の対象から外れます。                              │ |
| │ ［来院せずにするに切り替える］                                                           │ |
| └──────────────────────────────────────────────────────────────┘ |
| 取り消す理由の種類*  ( ) 患者の都合  ( ) 医療機関の都合  ( ) 登録の誤り  ( ) その他             |
| 理由（「その他」のときは必須。200文字まで） [______________________________]                 |
|  理由の種類を選ぶと［取り消す］を押せます                                                    |
| 取り消した予約は元に戻せません。必要なら新しく予約を作ります。予約一覧には「取り消し」として残ります。 |
|                                [やめる]    （間を空ける）    [取り消す]                    |
+--------------------------------------------------------------------------------------+
```

- 重い操作（終わりの状態。6.1）。対象の患者と予約の中身を出す（UI-5-1）。
- **理由の種類**（7.1 の `cancelReasonKind`）：4つのラジオ。最初はどれも選んでいない。選ぶまで［取り消す］を押せず、押せない理由を欄の近くに出す（UI-5-7）。「その他」のときは理由の文が空の間も押せない。「登録の誤り」を選んだら、欄の下に「別の患者で予約していたときは、正しい患者を開いて予約を作り直してください」と出す（HZ-205 の直し方）。
- **来院せずとの取り違え（HZ-201 の限界）**：予約の日が今日以前の予約では、注意の枠を理由の種類の上に出す。［来院せずにするに切り替える］で、このダイアログを閉じて AP4 を同じ予約で開く（入力した理由は捨てる）。予約の日が明日以降の予約では枠を出さない（来院せずにできない日なので、取り消しが正しい）。枠には、取り消すと何が起きるか（受診が途切れた患者の確認の対象から外れる。`care-followup.md` 6.2 は来院せずを数え、取り消しを数えない）を1文で書く。比べた案：予約の日が過ぎた予約の取り消しを止める。予約の日の後でも取り消しが正しい場面（登録の誤り：別の患者や別の日で作っていた。医療機関の都合：休診にしたのに記録が遅れた）があるので止めず、知らせにとどめる。なお、予約の日の後に「行けなかった」と連絡があった予約は、事実は来院しなかったので来院せずにする（取り消しにしない。HZ-201）。予約の日が過ぎた予約で選べる理由の種類を絞るかは、T-3 の実装の後に臨床安全の担当と決める（API の変更になる）。
- 最初のフォーカスは見出し。理由の欄の Enter では送らない（UI-5-4）。Esc で閉じ、元の行にフォーカスを戻す（UI-7-6）。
- 断られた後（409・404・422）は、［来院せずにするに切り替える］の注意の枠ごと出さない（来院済みなのに「来院しなかったのなら」と読ませない）。結果が分からない間は、切り替えのボタンを押せない（#820）。「その他」を選んだら、理由の欄が見える所まで窓の中を送る（フォーカスは動かさない）。
- 応答：200 で閉じ、読み直し、残る知らせ「予約を取り消しました（登録の誤り）：患者ID・氏名・予約の日時」。409 `appointment-arrived`：「この予約は来院済みのため取り消せません。受付が誤りなら、受付一覧で受付を取り消してください（予約は予約済みに戻ります）」と［受付一覧で見る］。409 `appointment-changed`・`appointment-patient-mismatch`・結果が分からない失敗：13.7 と同じ。

### 13.9 画面AP6：来院せずを戻す（ダイアログ）と、予約の履歴

- 来院せずを戻す：「中くらい」。AP4 と同じ形で、本文は「来院せずを取り消し、予約済みに戻します（戻したことは履歴に残ります）。来院した患者を受け付けるときは、［来院せずを戻して受け付ける］を使うと1回で済みます」。理由の欄（任意、200文字まで）。実行のボタンは［来院せずを戻す］。戻した予約の日が過ぎていれば、一覧では「要対応：予約日を過ぎて未処理」に戻ることを、本文の最後に1文で書く。
- 予約の履歴（AP2 の［履歴を見る］）：選んだ行の下に、1件の予約の API の出来事を古い順に出す。列は、日時・職員・操作・内容（その時点の日時・診療科・担当医・種類）・理由。前の出来事から変わった項目には「（変更）」を文字で添える（色だけにしない）。メモはこの表示の先頭に出す。操作の名前：

| `cause` | 画面の名前 |
| --- | --- |
| `created` | 予約を作った |
| `changed` | 予約を変えた |
| `arrived` | 来院（受付を作った） |
| `fulfilled` | 受診済み（記録の確定） |
| `marked_noshow` | 来院せずにした |
| `noshow_reverted` | 来院せずを戻した |
| `cancelled` | 取り消した（理由の種類） |
| `encounter_cancelled` | 受付の取消で予約済みに戻った |

### 13.10 画面R1・R3 に足す：受付一覧と受付の取消

- **受付一覧（画面R1）**：予約から作った受付（`appointmentId` がある）は、受付の列の時刻の横に「予約」と文字で添える（受付が予約に結び付いたかを、受付の側からも見えるようにする。予約なしで受け付けてしまったことに、その日のうちに気づく手がかり。3.3）。
- **受付の取消（画面R3）**：取り消す受付が予約から作ったものなら、ダイアログの「取り消した受付は元に戻せません」の上に「この受付は予約から作りました。取り消すと、予約は『予約済み』に戻ります（予約は取り消されません）。予約の患者が誤っていたときは、予約一覧で予約を『登録の誤り』で取り消してください」を出す（HZ-205 の直し方）。
- 取り消した後の残る知らせ（14.5）に次を足す：
  - `restoredAppointmentId` があるとき：「結び付いていた予約を予約済みに戻しました。正しい患者で受け付け直すときは、予約一覧から開いてください」。
  - 予約から作った受付なのに `restoredAppointmentId` が null のとき（6.4 の手順3で予約が想定外の状態だった。HZ-206）：注意の枠で「要確認：受付は取り消しましたが、結び付いていた予約を予約済みに戻せませんでした（予約の状態が受付と食い違っています）。予約一覧で確かめ、管理者に知らせてください」。受付の取消そのものは成功として出す（14節の8）。
  - 自分の二度押しの送り直し（6.4 の最後。予約に触れず、`encounter_cancelled` の出来事から引くので、戻したときは同じ ID が返る）は、上と同じ出し分けでよい。

### 13.11 画面から要る API と、5〜7節での受け方

API の形の正本は 5〜7節（突き合わせた版：main の `b20fe49`、確かめは `c34b4ea`）。1〜3・11 は architect が受けた（PR #377 の設計のレビュー）。13節は 5〜7節を直さない決まりなので、T-3 の実装の PR で 7.1・8.1 を直し、同じ PR で 11.1 に試験を足す（overdue の一覧での管理栄養士の絞り込み、`overdueCount`・`mismatchCount` も管理栄養士には栄養指導の行だけで数えること、食い違いの3つの組、管理栄養士の options の 403 が消えることと、どちらの予約の権限も持たない職種（管理者）では options が 403 のままであること。v0.11。セキュリティのレビューの推奨R2）。ADR は要らない（既存の決まりの範囲で口に項目を足すだけ）。

| 番号 | 画面が要るもの | 使う画面 | 5〜7節で受けた所 | 扱い |
| --- | --- | --- | --- | --- |
| 1 | 予約日を過ぎて未処理の予約の件数と、日をまたいだ一覧（行の項目は一覧と同じ。予約の日は既にある `serviceDate` を使う） | AP1 | 7.1 の一覧は日ごと。`overdue` は行の印だけ | **受けた**（architect。7.1・8.1 は T-3 で直す）：一覧は既存の口に絞り込みを足し `GET /api/appointments?view=overdue` とする（権限、管理栄養士の絞り込み、識別情報の組み立て、監査 `reception.appointment_list_viewed` を1つの経路のままにする）。件数は件数だけの口を作らず、日ごとの一覧の応答に `overdueCount` として足す（`patients-ui.md` 2.3 のような監査に積まない件数の口を増やさない）。日をまたいだ一覧は複数の日の識別情報を返すので、T-3 で 8.1 の「`OpenAsync` を呼ばずに識別情報を返してよい一覧」の表と `patients.md` 5節の「予約の一覧」の行に、この範囲を書き足す。数える期間（過去90日で切るか、下限なしか、「90日より前にも N件」と分けるか）は T-3 で決める（architect の推奨 R4 は、黙って件数から消えないよう下限なしか分けて出す）。どれにしても、件数を期間で黙って切らない（v0.11。臨床安全のレビューの推奨5）。`view=overdue` は1回で複数の日の識別情報を返すので、監査に一覧の種類（日ごと・overdue）と日付か件数を残すか、残さない理由を 8.1 の残りの危険に書くかを、T-3 で 8.1 を直すときに決める（v0.11。セキュリティのレビューの推奨R1） |
| 2 | 予約と受付の食い違い（HZ-206）を行ごとに。食い違いの定義は 6.2 の不変条件に合わせる：(a) 予約が来院・受診済みで、最後の出来事の受付が取り消されている（6.2 の1(c)）、(b) 取り消していない受付がこの予約を指し、その受付が予約の最後の出来事の受付と違う（6.2 の2）、または予約が予約済み・来院せず・取り消し（6.2 の3）。件数も。(b) の受付は行の `encounterId`（最後の出来事の受付）に入らないので、受付一覧に移る先として、食い違った受付の ID も要る | AP1、AP2 | 7.1 の行は状態と `encounterId` だけで、受付の状態を持たない（受付一覧は本日だけ） | **受けた**（architect。7.1 は T-3 で直す）：一覧・患者ごとの予約の行に `encounterMismatch`（真偽）と、(b) のときの食い違った受付の ID `mismatchEncounterId` を足す。件数は日ごとの一覧の応答に `mismatchCount` として足す。どれも Reception のスキーマの中（受付のいまの状態、受付の `appointment_id`、予約の出来事）の突き合わせで、モジュールをまたがない。期間は1と同じく T-3 で決める（不具合で生じる組なので、期間で切らないほうが安全：R4） |
| 3 | 一覧を読んだ時刻（「10:42 時点の内容」） | AP1 | 7.1 は `serverToday` だけ | **受けた**（architect。7.1 は T-3 で直す）：応答に `serverNow` を足す（受付一覧の応答と同じ形。サーバーは既に今の時刻を読んでいる） |
| 4 | 予約の作成の 201 の識別情報と印 | AP3 の残る知らせ | 7.1 | 受けた |
| 5 | 予約の作成の 409 `same-day-appointment-exists` の既存の予約の時刻・種類 | AP3 | 7.1（ID・時刻・種類） | 受けた |
| 6 | 予約から受付を作るときの、この患者の本日のほかの予約 | R2 | 7.1 `GET /api/patients/{patientId}/appointments?from=&to=`（今日だけ） | 受けた（閲覧の記録 `reception.patient_appointments_viewed` が残る。画面C を開いたときに予約の節で読む分と同じ要求にする） |
| 7 | 変更の段の初めの値・メモ・履歴 | AP3、AP2 | 7.1 `GET /api/appointments/{id}?patientId=` | 受けた |
| 8 | 受付の取消で予約が戻ったか | R3 | 7.2 `restoredAppointmentId`、受付の行の `appointmentId` | 受けた |
| 9 | 409 `appointment-changed` の今の状態 | AP3〜AP6 | 7.1（今の状態と番号） | 受けた。誰が変えたかは返らないので、UI-6-7 の「別の職員（○○）」は出さない（13.5） |
| 10 | 409 `appointment-already-arrived` の受付 | R2 | 7.2 `encounterId` | 受けた |
| 11 | 管理栄養士が、予約を作る段の診療科の候補（作成の `departmentId` は必須。7.1）と、予約一覧の担当医の候補を読む | AP3、AP1 | 7.1 にない。今の `GET /api/reception/options` は `appointment.manage`（`AppointmentManage`）で守られ、管理栄養士は 403 になる（栄養指導の予約を作れない。REQ-107） | **受けた**（architect。T-3 で直す）：`GET /api/reception/options` の権限を「`AppointmentManage` か `NutritionAppointmentManage` のどちらか」にする（返すのは有効な診療科と医師の表示名だけで、患者の情報を含まない）。採らなかった代わりの形：管理栄養士の AP3 を予約を作れないものとして［予約を作る］を出さない（REQ-107 を満たさなくなる） |

- T-3 で決めた数える期間（13.11 の1・2）：`overdueCount` と `view=overdue`、`mismatchCount` は、どれも期間の下限を置かない（architect の推奨 R4。片付けていない予約・不具合で生じた組が、日がたつだけで件数から黙って消えないようにする）。画面の文からは「（過去90日）」を外した（13.3 の見出しの例は当初の案）。行が増えすぎたときの扱い（ページ分け・上限）は、架空のデータで問題になったら決める。

### 13.12 HZ-206：予約と受付の食い違いに画面で気づく手段

- **食い違いの定義**：13.11 の2 の (a)(b)。6.2 の不変条件1(c)・2・3 のどれかに反する組（6.2 の2 の組は、6.4 の手順3の「それ以外」で起きうる）。
- **予約一覧・患者の予約**：13.11 の2 の印がある行は、状態の列を「要確認：受付と食い違い（予約は来院）」にし、注意の枠を付ける。見出しに件数（0件でも出す）。行を選ぶと操作の帯に次を出す：「この予約の状態は、受付と食い違っています。受診したかどうかは受付（受付一覧）で確かめてください。この予約は画面からは直せません。管理者に知らせてください」。予約の日が本日でない行では、受付一覧（本日だけ）で確かめられないので、2文目を「受診したかどうかは、この患者の受付と記録で確かめてください（受付一覧は本日の分だけです）」に替える（v0.11。臨床安全のレビューの推奨3）。予約の操作（来院せず・取り消し・変更・受付）は出さない（食い違った予約をさらに動かして、直すときの手がかりを失わないため）。
- **その場で気づく**：受付の取消で予約が戻らなかったときは、取り消した職員にその場で知らせる（13.10）。記録の確定の側（6.5）は、医師に知らせない（医師は予約を意識しない。1節。確定の画面に予約の文を足すと、確定の確かめに関係のない文が増える）。食い違いは予約一覧の印で医事職員が気づく。
- **直す手順**：画面では作らない。直す操作（予約の状態を手で直す）は、6.1 の遷移の表にない出来事を足すことになり、構造の設計（architect）と臨床安全の判断が要る（13.13 の U3）。
- hazards.md の HZ-206「まだ確かめていないこと」の「画面で気づく手段」は、この節を対策として書き、確かめている試験を実装（T-3）の PR で書き入れる。

### 13.13 未決事項（画面）

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| U1 | 本人の確かめ（生年月日を入れる）を、印のない患者にも広げるか | 広げない（13.5・13.6）。【推測：P-07】観察で、印のない患者でも電話の予約の取り違えがあると分かれば見直す。本番前の見直しの候補：受付の段では、生年月日でなく診察券の患者ID（入力か読み取り）で照らす形（v0.11。臨床安全のレビューの推奨1） |
| U2 | 予約日を過ぎて未処理の件数・一覧の API、食い違いの印の API | **受けた**（architect。13.11 の1〜3）。7.1・8.1 は T-3 で直す。数える期間だけ T-3 で決める |
| U3 | 予約と受付の食い違いを直す手順（誰が、どの操作で） | 画面では作らない。HZ-206・HZ-307 の「本番前に必ず決める」に当たる。本番前に決めるチケットにする（番号は PM が付ける。管理者の操作か、管理用の手順書か）。T-3 の実装の PR で hazards.md の HZ-206・HZ-307 の行き先をそのチケットに付け替える |
| U4 | 予約の患者を開くとき、本日の予約を「受付あり」と同じに扱い、開く理由を選ぶ段を省くか | 省かない（今の `IPatientVisitInfo` は本日の受付だけを見る）。理由を選ばせる設定の医療機関では、予約から受け付けるたびに「来院の準備」を選ぶ1手が増える。本日の予約がある患者を受付ありと同じに扱うかは、閲覧の記録の方針に関わるので architect とセキュリティの担当が決める。判断の材料：予約の作成は `OpenAsync` を呼ばない（8.1）ので、省く形にすると、どの患者にも本日の予約を作るだけで開く理由の段を省けるようになる（v0.11。セキュリティのレビューの推奨R3） |
| U5 | 予約一覧の自動の反映 | しない（受付一覧 14.13 の U2 と同じ）。読み直したときに選んでいる行が動かない形は、受付一覧と一緒に決める |
| U6 | 予約の時刻を過ぎても来ていない行の印 | 付けない（13.3）。【推測】観察で要ると分かれば、職員が設定する値で、判断を促さない形を考える（ui-guidelines 0.2） |
| U7 | 予約の枠・空き時間の表示（REQ-101 の6） | この版では作らない（11節の2）。予約の段で、その日の担当医の予約の数を見せるかも、枠と一緒に決める |
| U8 | 来院の種類（初診・再診）を予約に持つか | 持たない（5.2）。受付の段で選ばせる |

### 13.14 共通の決まりの当てはめ（外れるところ）

- 3節（患者の表示）：AP3・AP4・AP5・AP6・R2 の見出しに対象の患者を出した（UI-3-7）。予約一覧の行と操作の帯は UI-3-10 に合わせた。来院せず・戻す・取り消すは、受付の取消（画面R3）と同じく、一覧から患者を開かずにダイアログで行う（13.2。UI-3-7 の「帯2の患者と画面の対象が違う状態」を作るが、ダイアログに対象の患者を大きく出し、サーバーが `patientId` を照らすので、R3 と同じ扱いにした）。ただし、一覧で隣の行を選んで別の予約を取り消す・来院せずにする誤りは、サーバーの照らし（一覧の行の患者）では守れない。T-3 の実装の PR で、hazards.md の HZ-201 の「起こりうること」にこの誤りを含める（v0.11。臨床安全のレビューの推奨4）。
- 4節（状態）：予約の5つの状態と「要対応」「要確認」は、記録・指示・結果の状態とは別の軸（予定の進み具合）なので、ui-guidelines 4節の表には足さず、この節の表（13.3）を正本にする。「取り消し」の行は4節の「取消」の形（灰系の背景、打ち消し線なし）を使う。
- 5節（確かめの重さ）：

| 操作 | 段 | 確かめ方 | 理由 |
| --- | --- | --- | --- |
| 予約を作る・変える | 軽い | なし。印のある患者は段の中の本人の確かめ。作った後に予約した患者を残る形で出す | 取り消せる。前の内容は履歴に残る |
| 同じ日にもう1件作る | 軽い | 409 の知らせと［それでも予約する］ | 止めない知らせ（REQ-101 の5）。ダイアログを重ねない |
| 予約から受付する | 軽い | なし。段の中の本人の確かめと結び付ける予約の表示 | 14.4 と同じ。取り消すと予約は戻る |
| 来院せずを戻して受け付ける | 軽い | 段の中の文とボタンの文字 | 戻しも受付も履歴に残り、受付は取り消せる |
| 来院せずにする | 中くらい | AP4 | 戻せるが、受診中断の抽出の材料になる |
| 来院せずを戻す | 中くらい | AP6 | 同上 |
| 予約を取り消す | 重い | AP5 | 終わりの状態（戻せない） |

- 6節（失敗）：結果が分からない失敗は、14.4・`patients-ui.md` 6節と同じ「入力を変えられないまま、同じ鍵で［〜されたか確かめる］」にそろえた。
- 外れるところ：受付の段の診療科・担当医に予約の値を初めから入れる（14.4 の「既定の値を入れない」の例外。13.6 に理由）。管理栄養士の予約の種類に「栄養指導」を初めから入れる（選べる値が1つのため。13.5）。次回の目安から予約を作る段の診療科・担当医に、もとの受付の値を初めから入れる（`next-visit-guide.md` 14.5。13.6 と同じ理由）。

### 13.15 主な流れと手数（キーボード）

近道のキーは新しく足さない（UI-7-7）。

| 流れ | キーの操作（文字の入力を除く） | 回数 |
| --- | --- | --- |
| 予約の患者が来院して受け付ける（印なし・予約済み） | 行き先の列で［予約一覧］→ Enter → Tab で一覧に入り ↓↑ で行を選ぶ（操作の帯で患者と予約を確かめる）→ Enter（患者を開いて受け付ける。画面C の段、フォーカスは来院の種類）→ ←→ で来院の種類 → Enter（受け付ける） | 約4＋行の移動（開く理由を選ぶ段が出る設定では＋2） |
| 同じ読みの患者がいるとき | 上に、生年月日の欄（フォーカスはこの欄から）→ 生年月日を入れる → Tab で来院の種類 | ＋1 |
| 電話で次の予約を取る（印なし） | F2 → カナ・生年月日を入れて Enter → 行を見て Enter（開く）→ Tab で予約の節の［予約を作る］→ Enter → 日付 → Tab → 開始 → Tab → 長さ → Tab → ←→ で診療科 → Tab → ↓ で担当医 → Tab → ←→ で種類 → Enter（予約する） | 約12 |
| 来なかった予約を片付ける（1件） | 予約一覧で行を選ぶ → Tab で操作の帯の［来院せずにする］→ Enter（ダイアログ。フォーカスは見出し）→ Tab で［やめる］→ Tab で［来院せずにする］→ Enter | 約5（予約日を過ぎた行では Enter が既定なので約4） |
| 予約を取り消す（電話） | 患者を開く → 予約の節で行を選ぶ → Tab で［予約を取り消す］→ Enter → ←→ で理由の種類 → Tab ×2 で［やめる］→ Tab で［取り消す］→ Enter | 約7 |
| 来院せずの予約の患者が遅れて来た | 予約一覧で行を選ぶ → Enter（来院せずを戻して受け付ける）→ 来院の種類 → Enter | 約3＋行の移動 |

- 表は1回の Tab で入り、↑↓ で行を移る（受付一覧と同じ）。
- 画面を開いたときのフォーカス（UI-7-4）：AP1 は、窓を閉じたときは選んでいた予約の行、開いたとき（一覧から開いた画面から戻ったときも同じ。選んでいた予約は覚えていない）・日付や担当医や表示（日ごと・予約日を過ぎて未処理）を選び直したときは一覧の区画（待つ間に日付の欄を打ち直していたら移さない。欄の日付は、届いた一覧の日付に戻す。#1476）、AP3 は本人の確かめの欄（あるとき）か予約の日、R2（予約から）は本人の確かめの欄（あるとき）か、どの予約で受け付けるかの選択（あるとき）か、来院の種類。
- **AP1 は画面の側から行を選ばない**（#1409。HZ-015・HZ-001。`experience-design.md` 5.3）。選ばれるのは職員が選んだ予約だけで、読み直しても同じ予約を選び直し、消えていれば選びを外す。どの行も選んでいない間は、帯に「予約を選んでいません。一覧の行を選んでください。」だけを出し、ボタンは出さない。一覧の区画での Enter では何も開かず、↓ か Tab で先頭の行に入って初めて選ばれる。前は、開いたときに今の時刻に一番近い予約の行を選んでいた。便利だが、近い時刻に同じ読みの患者が並ぶと、続けて押した Enter で選んでいない患者の受付に進むので、やめた。手数は、行を選ぶ分だけ増える（上の表は「行を選ぶ」から数えている）。
- ダイアログ（AP4・AP5・AP6）の最初のフォーカスは見出し。Enter 1回で実行しない（UI-5-4）。

### 13.16 状態ごとの表示

| 状態 | AP1（予約一覧） | AP2・AP3（画面C の予約） | R2（予約から受付） |
| --- | --- | --- | --- |
| 空 | 「2026/12/06（日）の予約はありません」（絞っているときは条件も）。読み込みの失敗と別の見た目（UI-6-10） | 13.5 の空の文 | ― |
| 読み込み中 | 「予約を読み込んでいます…」。前の一覧を残すときは見出しの時刻を「読み込んでいます…」に替え、行の操作を押せなくする（受付一覧 14.9 と同じ） | 「この患者の予約を読み込んでいます…」。前の患者の予約を出さない（UI-6-1。遅れて届いた応答の当て先は 13.2） | 「予約を読み込んでいます…」の間は実行のボタンを押せない |
| 通信の失敗・障害 | 「予約一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください」。前の一覧を残すときは「10:42 時点の内容（読み直しに失敗）」 | 「この患者の予約を読み込めませんでした。…」。送信の失敗は「予約できませんでした。入力は残っています。…」 | 14.9 のとおり |
| 権限なし | 予約を見る権限がない職種（管理者）：行き先の列に出さず、URL を直に開いたら画面ごと「この画面を使う権限がありません。…」（UI-6-6） | 予約の節を出さない。作る権限がなければ［予約を作る］を出さない。管理栄養士は診療科の候補を `GET /api/reception/options` から読む（13.11 の11）。候補を読めない（403・失敗）ときは、段に「予約を作るための診療科の一覧を読めません。管理者に知らせてください」と出し、［予約する］を押せなくする | 受付の権限がなければ［患者を開いて受け付ける］を出さない（管理栄養士） |
| 403 を受けた | まずセッションを問い直す（UI-6-6） | 同左 | 同左 |
| 同時に別の人が変えた | 古い一覧のまま操作したときは、各ダイアログの 409 で受け、一覧を読み直す（13.7） | 13.5 の 409 `appointment-changed` | 13.6 の 409 の表 |
| 入力の誤り | 日付の欄：「日付は 2026/12/06 か 20261206 の形で入れてください」 | 欄の近くに（UI-6-4）。最初の誤りの欄にフォーカス（UI-6-5） | 生年月日が合わない：13.6 の文 |

### 13.17 実装の後に何を見て確かめるか

画面の確認（`ux-designer`）は、`scripts/dev-app.sh` で架空のデータを入れ、1366×768 と 1920×1080 で次を見る。初期データには、同じ読みの患者の組（片方に本日の予約）、同一人物の疑いの印の組、本日の予約（予約済み・来院・受診済み・来院せず・取り消し）、前日以前の予約済みの予約（予約日を過ぎて未処理）、同じ患者の本日の2件の予約を含める。

1. 予約一覧の 11 列が 1366×768 で切れずに読め、状態の列の文字で5つの状態と「要対応」が見分けられる。白黒にして（撮った画像で）来院せずと取り消しが見分けられる（UI-4-1）
2. 予約一覧の行から［患者を開いて受け付ける］で、帯2が予約の患者に切り替わり（UI-3-6）、段に対象の患者・本人の確かめの文・結び付ける予約（時刻・診療科・担当医・種類）が出る。同じ読みの患者では、生年月日を入れるまで受け付けられず、違う生年月日では押せない
3. 別のタブで別の患者を開いたまま、古いタブから予約から受付を送り、409 の文が出て、別の患者に黙って切り替わらない
4. 来院せずの予約から受け付けると、ボタンの文字が［来院せずを戻して受け付ける］で、受け付けた後に予約が「来院」、履歴に戻しと来院の2つが出る
5. 本日の予約がある患者を画面C の［受付する］から受け付けるとき、どの予約で受け付けるかの選択が出て、選ぶまで押せない
6. 来院せずにする・予約を取り消すのダイアログの文と実行のボタンの文字が違い、予約の日が今日以前の予約の取り消しで注意の枠と［来院せずにするに切り替える］が出る。理由の種類を選ぶまで［取り消す］を押せず、「その他」は理由の文が要る。Enter を続けて押しても実行されない（UI-5-4）
7. 電話の予約（印のある患者）で、生年月日の照らし、作った後の残る知らせに 201 の識別情報と印が出る
8. 予約から作った受付を受付一覧で取り消し、ダイアログに「予約は予約済みに戻ります」、取り消した後に「予約を予約済みに戻しました」が出て、予約一覧で「予約済み」に戻る
9. 予約日を過ぎて未処理の行の文字・枠・操作（受付が出ない、来院せずが既定）。見出しの件数（`overdueCount`）と［表示する］での日をまたいだ一覧（`view=overdue`）
10. 管理用の接続で予約と受付を食い違わせ（11.1 の T-2 の試験と同じ作り方）、予約一覧に「要確認：受付と食い違い」が出て予約の操作が出ないこと、受付の取消で予約が戻らなかったときに「要確認」の知らせが出ること。食い違いの3つの組（13.11 の2 の (a)、(b) の別の受付、(b) の予約済み）のそれぞれで印と件数（`mismatchCount`）が出て、(b) の［受付一覧で見る］が食い違った受付に移ること
11. 管理栄養士で、予約一覧に栄養指導の行だけと「栄養指導の予約だけを表示しています」が出て、受付の操作が出ない。管理栄養士で、AP3 の診療科の候補と AP1 の担当医の候補が出て、栄養指導の予約を作れる（13.11 の11）。管理者で予約一覧が行き先の列に出ない
12. キーボードだけで 13.15 の流れを最後まで通せ、フォーカスの印が見える（UI-7-1〜7-3）。通信を止めて、予約・受付の送信の失敗で入力が残る（UI-6-2、UI-6-3）
13. 応答を遅らせて（ブラウザの開発者ツールの通信の絞りなど）、患者Aを開いて予約の節の読み込み中に患者Bを開き替え、Bの帯2の下にAの予約が出ない。受付の段（R2）の「本日のほかの予約」「どの予約で受け付けるか」でも同じく、Aの予約が選択肢に出ない（13.2。v0.11）

### 13.18 ui-guidelines に足すこと

このPRでは足さない（ui-guidelines の変更は別のチケットにする。PM が起票する）。

- 4節の「取消」の形と別に、「有効だが進まなかった事実」（予約の来院せず）を灰にしない、という決まり。取り消しと来院せずのように、どちらも「進まなかった」状態を並べるとき、無効なもの（取り消し）だけを灰にする。
- 「取り違えの起きやすい条件（同じ読みの患者・同一人物の疑い）のときだけ、生年月日を入れて照らさせる」形を、患者を選んで記録・予定を作る段の共通の形として3節に足すか（予約・受付の2か所で同じ形にした）。
- `visit-flow.md` 14.14 の「選んだ行の操作の帯」「結果が分からない失敗」「HH:MM 時点の内容」を、この節でも同じ形で使った（3か所目）。


## 14. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 仮の予約（REQ-101 の2。未登録の患者を氏名カナ・電話番号だけで） | この設計では作らない。作るときは、予約の表の `patient_id` を NULL 可にせず、別の表（`reception.provisional_appointment`：カナ・電話番号・日時など）に持ち、来院のときに患者を登録・選んでから、そこから本当の予約（患者つき）を作り、仮の予約を「本予約にした」で閉じる形を推す。患者の同一性の外部キー（5.2）をそのまま保てるため。仮の予約の患者情報は Patients の外に患者の識別情報を持つことになるので、そのときに ADR-0022 との関係を決める |
| 2 | 予約の枠の長さ・人数（REQ-101 の6） | この設計では作らない。予約は1件ごとに長さを持つので、枠の設定（ADR-0014）は画面の既定値と、枠ごとの人数の知らせとして後から足せる |
| 3 | 予約なしで作った受付に、後から予約を結び付ける | 作らない（3.3 の A の制約）。要るとわかったら、受付の表を変えずに足す方法（受付の取消と作り直しの手順を画面で助ける、など）を先に考える。結び付けの表を足す案（3.3 の B）は、記録が2か所になるので採らない |
| 4 | 栄養指導・検査のみの予約の「受診済み」の契機 | 今は医師の記録の確定だけ（3.4）。栄養指導の記録（REQ-107）・検査の流れを作るときに、`cause` を足す |
| 5 | 同じ患者・同じ日の予約の知らせの同時の抜け | ロックしない（6.6）。止めない知らせなので害は小さい。架空のデータの試しで問題になれば、`patient_day` と別のロックの行を足す |
| 6 | 「来院せず」を自動で付けるか | 付けない（3.5）。M5 の抽出には影響しない。職員の負担が問題になれば、背景の処理の置き場所（`visit-flow.md` 13節の6）と一緒に決める |
| 8 | 予約の状態が想定外のときに、記録の確定（6.5）と受付の取消（6.4）をまるごと失敗させるか | **決めた（v0.6。344周）**：確定も取消も通し、予約の行は変えずに残し、食い違いを監査 `reception.appointment_inconsistency_detected` とログ（患者情報は出さない）で知らせる。理由は、正本でない予約の食い違いのために医師が記録を確定できない・誤った受付を取り消せない害のほうが大きいため（PR #341 の臨床安全のレビューの推奨1）。一覧の印は作らない（作るなら後で）。hazards.md に「予約の不具合で記録の確定・受付の取消ができない（または食い違いが残る）」を足す（analyst に頼む）。**取り込みも揃える（v0.7。352周）**：この取消で残った 6.2 の 1(c) に反する予約は、取り込みで拒まずに入れ、出力に予約のIDと規則の符号を出す（5.3）。拒むままにして書き出しの前に見つけて直す案は、見つける手段と直す手順が T-3 まで決まらないので採らない。書き出し・取り込みの道の危険事象は analyst が hazards.md に足す |
| 9 | 受付したが診察を受けずに帰った来院を「受診あり」に数えるか | 次の変更で決める（#308 の Encounter の変換、または #273 の数える状態）。PR #341 の臨床安全のレビューの推奨2。今の 3.6 の正本（取り消していない受付）では数える。hazards.md への新しい危険事象の追加は analyst に頼む |
| 7 | FHIR の名前空間（予約の識別子、予約の種類のコード体系、診療科のコード体系）の正規URL | #308 で決める（care-followup.md 7.3 と同じ） |

## 改訂の記録

- 2026-12-06：v0.1（#306）。
- 2026-12-06：v0.2。PR #341 のレビューを受けて直した。コードの必須1：`cause` の CHECK で1件目（`from_status` が NULL）が素通りしない書き方を 5.2 に明記し、開発DBの一時表で確かめ、11.1 の T-1 に1件目の試験を足した。臨床安全の必須1：予約の患者の誤りが予約から受付で受付・診療録・会計に伝わる経路を 6.4・10.1・10.2・10.3・13節に書き、hazards.md に HZ-205 を足した。推奨のうち、受付の取消の送り直し（6.4）、二度押しと `expectedSequence` の判定の順（6.1）、管理栄養士の口ごとの扱い（7.1）、変更の `appointment-overdue`・`appointment-in-past`（7.1）、患者ごとの予約の監査（8.2）を決めた。予約の想定外の状態で確定・取消を失敗させるか、受付だけで帰った来院の数え方は14節の8・9に残した。
- 2026-12-06：v0.3。PR #341 のレビュー（2回目）を受けて直した。コードの必須1：`previous_sequence` の CHECK で2件目以降の行が `previous_sequence = NULL` で素通りしない形に直し（5.2）、ほかの CHECK を NULL の行で見直して `memo`・`reason` の CHECK を式で書き、開発DBの一時表で確かめ、11.1 の T-1 に試験を足した。臨床安全の推奨1：予約の作成の応答に患者の識別情報（同じ読みの患者の有無・同一人物の疑いの印の有無を含む）を足した（7.1。HZ-205・10.1・10.3 の書き方と揃う）。推奨2：5.2 の `appointment_event` の表の途中にあった `cause` の注を表の後ろに動かした。
- 2026-12-06：v0.4。PR #341 のセキュリティのレビューを受けて直した。必須1：予約の作成の 201 が返す患者の識別情報を、`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい」表の行として扱うと決めた（案 (a)。8.1）。理由は、電話の予約で患者を選んだ直後の確かめ（HZ-205）を保つためと、受付のない患者で `OpenAsync` を呼ぶと予約が取れなくなるため。監査は `reception.appointment_created` が閲覧を兼ねる。送り直しの 200 は同じ応答で記録を足さず、409 は識別情報を返さないと決め、11.1 に試験を足した。推奨1〜3：1件の予約の `patientId` を必須に（7.1）、書き込みの口の確かめの順（7.1）、`IAppointmentDirectory` が権限を確かめないこと（4.2）を書いた。推奨4（FHIR で自由な文を出すか）は #308 に回すと9節に書いた。
- 2026-12-06：v0.5（#345 の受入テストを書く前。qa）。PR #341 のコードのレビューの推奨2件を決めた：作成の冪等キーの照らしを業務の確かめより先にし、「中身が同じか」を1件目の出来事と比べ、200 の状態・番号は今の値にする（6.6・7.1）。書き込みの口の管理栄養士の種類による 403 を 404 の後・患者の照らしの前に置き、作成では 400 の後・冪等キーの照らしの前にする（7.1）。
- 2026-12-06：v0.6（#368 の受入テストの直し。qa）。14節の8を決めた（344周）：想定外の予約の状態でも確定・受付の取消は通し、予約は変えず、監査 `reception.appointment_inconsistency_detected`（8.2）とログで知らせる。6.4・6.5・8.2・10.1・11.1・14節の8を合わせた。
- 2026-12-06：v0.7（#368 の受入テストの直し。qa）。PR #370 の臨床安全のレビューの必須1を受け、352周の決定（案 (a)）に合わせた：v0.6 の14節の8で受付の取消が残しうる「来院・受診済みのまま、最後の出来事の受付が取り消し済み」の予約（6.2 の 1(c) に反するもの）を、取り込みでは拒まずに入れ、出力に予約のIDと規則の符号 `reception.appointment_encounter_cancelled` だけを出す（5.3）。外部キーによる守り（患者の一致、予約から作った受付であること、存在しない予約）は拒むまま。決まりを緩める変更ではなく、14節の8の決定と取り込みの規則の食い違いを直すもの。3.6・5.3・6.2・11.1・14節の8を合わせた。
- 2026-12-06：v0.8（#368 の実装。developer）。7.2 に、実装で決めた項目名（受付の取消の応答の `restoredAppointmentId`、409 `appointment-already-arrived` の `encounterId`）と、予約の 404・409 の本文に予約の状態・受付を入れないことを書いた。10.3 に HZ-206・HZ-307 を足した（PMの申し送り）。受付の `appointmentId` の書き出しは形の版3にした（`tenant-export.md` 5.4）。
- 2026-12-06：v0.9（#376、T-3 の画面の設計。ux-designer）。13節「画面と操作の流れ」を書いた。予約一覧・患者の予約・予約を作る／変える・来院せずにする／戻す・取り消す・予約から受付の画面と、HZ-205（同じ読みの患者で生年月日を照らす）・HZ-201（来院せずと取り消しの見分け）・HZ-204（結び付ける予約の表示）・HZ-206（食い違いの印と、受付の取消で戻らなかったときの知らせ）の画面の対策を決めた。画面から要る API のうち、予約日を過ぎた予約の日をまたいだ一覧と件数、食い違いの印、一覧の `serverNow` を 13.11 で architect に頼んだ。
- 2026-12-06：v0.10（#376。architect）。PR #377 のレビューを受けて直した。設計の必須M1：管理栄養士が `GET /api/reception/options` を読めない件を 13.11 の11 に足し、権限を `AppointmentManage` か `NutritionAppointmentManage` にすると決めた（13.16・13.17 の11 も合わせた）。臨床安全の必須1：13.8 の取り消しを止めない理由の例を「登録の誤り」「医療機関の都合」に替え、注意の枠に「取り消すと確認の対象から外れる」を足した。architect の答え（13.11 の1〜3）を書き入れた：日をまたいだ一覧は `view=overdue`、件数は `overdueCount`・`mismatchCount`、`serverNow`。食い違いの定義に 6.2 の2 の組を足し（R1）、食い違った受付の ID `mismatchEncounterId` を足し（R2）、予約の日を足す記述を消して U2 を「受けた」にした（R3）。7.1・8.1・`patients.md` 5節と 11.1 は T-3 の実装の PR で直す。U3 は本番前に決めるチケット（番号は PM が付ける）とした。
- 2026-12-06：v0.11（#376。architect）。PR #377 のセキュリティのレビュー（対象 f698a81）を受けて直した。必須M1：AP2・R2 の予約の読み出しは、遅れて届いた応答を `Workspace` の開いた回の印で頼んだときの回に当てる、と 13.2 に足し、13.17 の13 に確かめを足した。推奨R1（overdue の監査を T-3 で決める）・R2（件数の絞り込みと管理者の 403 の試験）・R3（U4 の判断の材料）と、臨床安全の推奨1（U1 の候補）・3（13.12 の本日でない行の文）・4（HZ-201 に隣の行の誤り）・5（件数を期間で黙って切らない）を1〜2行で足した。
- 2026-12-06：v0.12（#376、T-3 の実装。developer）。13.11 の1〜3・11 を 7.1・8.1 に書き入れた（一覧の `serverNow`・`overdueCount`・`mismatchCount`、行の `encounterMismatch`・`mismatchEncounterId`、`view=overdue`、`GET /api/reception/options` の権限）。数える期間は下限なしと決めた（13.11 の後ろ）。overdue の一覧の監査は日ごとの一覧と同じ記録とし、残りの危険を 8.1 に書いた（R1）。8.2 の `reception.appointment_inconsistency_detected` の行を実装に合わせた（PR #375 の推奨1）。11.1 に T-3 の試験を足した。
- 2026-12-07：v0.13（#376、PR #387 の画面のレビューの直し。developer）。13.5 の担当医の欄を実装に合わせ、初めの値を「指定なし」とし、理由を書いた（推奨 R1）。
- 2026-12-07：v0.14（#385。developer）。7.1 の管理栄養士の扱いと、作成・変更の 409 `same-day-appointment-exists` の書き方が食い違っていた（一覧では栄養指導の行だけを返すのに、409 は種類で絞らずに返すと書いていた）のを、一覧に合わせて直した。`appointment.manage` を持たない職員には、409 でも `nutrition_guidance` の予約だけを数えて返す（PM の決定。区分2）。
- 2026-12-27：v0.15（#823・#1273。developer）。予約一覧と予約の3つの窓を器と共通部品に載せ替え、13.3・13.7 に配置と、実装で決めたこと（一覧の切り替えに失敗したときの見出しと文、行が消えたときのフォーカス、断られた後の窓のボタン、送信中に窓を閉じた後に応答が届いたときの扱い）を書いた。13.5 に、同じ日の予約の知らせが出た後の続けての押しを受けないことを書いた。API と操作の決まりは変えていない。
