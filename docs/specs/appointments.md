# 予約の記録：状態の持ち方と受付との結び付け（構造・データ・API）

- チケット：#306（この設計メモ。実装もこのチケットか、12節の分け方で PM が切るチケット）
- 版：v0.8（2026-12-06）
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
| #306 受入条件 8 | 予約の画面 | 13節（ux-designer が足す） |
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
- `IAppointmentDirectory`（読み取り。#308 の FHIR の変換が使う）：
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
    ('encounter_cancelled', 'arrived', 'booked')))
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
| `encounter_cancelled` | `arrived` → `booked` | 結び付いた受付を取り消した | 6.4（受付の取消の中） | ―（受付の取消の理由は受付の遷移に残る） |

- 終わりの状態：`fulfilled`・`cancelled` からは進まない。取り消した予約は戻さず、要るなら新しく作る（取り消しの事実を残し、M5 の「取り消して取り直していない」の判定を乱さない）。
- `noshow` から進めるのは戻し（`noshow_reverted`）だけ。来院せずの予約を別の日に取り直すときは、変更でなく新しい予約にする（来院せずの事実を、変更で上書きせずに残すため。HZ-201）。
- `arrived` の予約は変えられない（日時・担当医などを変えるのは `booked` のときだけ）。来院した後に予約の中身を変える業務上の理由がなく、結び付いた受付と予約の日がずれる道を作らないため。
- 受付の `cancelled`（受付の誤りの取消）は、予約の状態としては使わない。受付の取消は、予約を `encounter_cancelled` で `booked` に戻すだけ（REQ-101 の7・8）。
- M3 で受付の手での戻し（`visit-flow.md` 10.1 の `manual`）を足し、「診察終了」から前へ戻せるようにするときは、予約の `fulfilled` → `arrived`（`cause = 'encounter_reverted'`）を同じ CHECK に足す。表の形は変わらない。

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

`visit-flow.md` 6.4 の受付の取消の手順に、次を足す（同じトランザクション）：

1. 受付のいまの状態の行をロックし、記録の有無を確かめる（今のまま）。
2. 受付を `cancelled` にする遷移を足す（今のまま）。
3. 受付の `appointment_id` が NULL でなければ、その予約のいまの状態の行をロックする。状態が `arrived` で最後の出来事の `encounter_id` がこの受付なら、出来事 `encounter_cancelled` を足して `booked` に戻す。それ以外の状態（受付の取消は記録がないときだけなので、`fulfilled` は今の規則では起きない）は不具合の印として、**予約の行は変えずに残し**、受付の取消は通す。食い違いは監査 `reception.appointment_inconsistency_detected`（8.2）とログ（警告。予約と受付の ID だけ。8.3）で知らせる（v0.6。14節の8、344周の決定。誤った受付を取り消せない害のほうが、予約の食い違いより大きいため）。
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

権限：予約の種類が `consultation`・`test_only` の予約は `appointment.manage`（医師・看護師・医事職員）、`nutrition_guidance` の予約は `appointment.manage` か `appointment.manage.nutrition`（管理栄養士を含む。REQ-107）。見るのは同じく `.view`。予約の権限のうち `appointment.manage.nutrition` の側だけを持つ職員（管理栄養士）の扱いは口ごとに次のとおり（v0.2。PR #341 のコードのレビューの推奨3）：予約の一覧と患者ごとの予約は `nutrition_guidance` の行だけを返す（ほかの行は数えず、あることも知らせない）。1件の予約と、変更・来院せず・戻し・取消は、予約の種類が `nutrition_guidance` でなければ 403（拒否の記録を残す。中身を返さず、何も書かない）。作成は本文の `kind` が `nutrition_guidance` でなければ 403。予約から受付を作る口（7.2）は受付の権限で決まり、管理栄養士は受付の権限を持たないので 403。権限の表（`PermissionTable`）は変えない（既にある2つの操作を使う）。種類を変える変更は、変える前と後の両方の種類の権限が要る。

| メソッドとパス | 権限 | 内容 |
| --- | --- | --- |
| `GET /api/appointments?date=&physician=` | `.view` | その日（既定は今日）の予約の一覧。担当医で絞れる。行ごとに：予約ID、患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無（`GetBannersAsync`）、開始時刻・長さ、診療科（ID・名前）、担当医（`StaffId`・表示名、なければ NULL）、種類、状態、`overdue`（予約の日が今日より前で `booked`）、結び付いた受付ID（`arrived`・`fulfilled` のとき）、取消の理由の種類（`cancelled` のとき）、メモの有無（中身は返さない）、`lastSequence`。応答に `serverToday`。取り消し・来院せずの行も返す（一覧で見分ける。REQ-101 の4・7） |
| `GET /api/patients/{patientId}/appointments?from=&to=` | `.view` | その患者の予約（既定は今日から先と、過去90日）。項目は一覧と同じで、患者の識別情報は返さない（画面は開いている患者の帯で見る） |
| `GET /api/appointments/{appointmentId}?patientId=` | `.view` | 1件の予約と、出来事の一覧（番号・種類・前と次の状態・その時点の中身・理由・職員の表示名・時刻）。`patientId` は必須で、ないとき・形が不正なときは 400（v0.4。PR #341 のセキュリティのレビューの推奨1）。メモ・理由の文を返すので、`patientId` が予約の患者と違えば 409 `appointment-patient-mismatch`（開いている患者と違う予約の中身を返さない） |
| `POST /api/appointments` | 上の権限 | 本文：`requestId`、`patientId`、`serviceDate`、`startTime`（`HH:mm`）、`durationMinutes`、`departmentId`、`attendingPhysician?`、`kind`、`memo?`、`sameDayAcknowledged`、`identityLinkAcknowledged`。201 で `appointmentId`・状態・`lastSequence` と、予約した患者の識別情報（患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無。一覧の行と同じ項目で、`GetBannerAsync` から作る。v0.3。PR #341 の臨床安全のレビューの推奨1。HZ-205：電話で予約を作った直後に、選んだ患者と同じ読みの別の患者がいることを見せる。見せ方は13節。この識別情報を `OpenAsync` を呼ばずに返す扱いは 8.1）。同じ職員・同じ `requestId` の送り直しで中身が同じなら 200 で、1回目と同じ応答（識別情報を含む。識別情報はそのときの値で作り直す）を返し、何も書かない。409：`same-day-appointment-exists`（同じ患者・同じ日の取り消し・来院せずでない予約の ID・時刻・種類だけを返す。患者の識別情報は返さない。`sameDayAcknowledged = true` で送り直す）、`identity-link-acknowledgement-required`（受付と同じ）、`request-id-reused`（同じ職員の同じ `requestId` で中身が違うとき。先に作った予約の `appointmentId` だけを返し、状態・患者の識別情報は返さない。`create_request_id` の一意制約は職員ごとなので、別の職員の `requestId` に当たることはない）。「中身が同じか」は、予約の行の患者と、**1件目の出来事**（`sequence = 1`）の `serviceDate`・`startTime`・`durationMinutes`・`departmentId`・`attendingPhysician`・`kind`・`memo` と比べる（今の中身とは比べない。1回目の後に変更が入っていても送り直しは 200）。`sameDayAcknowledged`・`identityLinkAcknowledged` は確かめの印で中身に数えない。200 の状態・`lastSequence` は今の値を返す（v0.5。PR #341 のコードのレビューの推奨1）。422：`appointment-in-past`（予約の日時が今より前）、`physician-not-active`、`department-not-active` |
| `POST /api/appointments/{appointmentId}/change` | 上の権限 | 本文：`patientId`、`expectedSequence`、変える項目（作成と同じ項目のうち、送ったもの）、`reason?`。`booked` のときだけ。予約の日が今日より前（`overdue`）の予約は、どの項目も変えられず 409 `appointment-overdue`（来院せずにしてから新しい予約を作る。来なかった事実を変更で上書きしないため。HZ-201。6.1 の来院せずの取り直しと揃える）。`serviceDate`・`startTime` のどちらかを送ったときだけ、変えた後の日時が今より前なら 422 `appointment-in-past`（送らなければ判定しないので、今日の予約の時刻を過ぎてもメモ・担当医は直せる）。日付を変えたときも同じ日の確かめ（409 `same-day-appointment-exists`）をする（v0.2。PR #341 のコードのレビューの推奨4、臨床安全のレビューの推奨3） |
| `POST /api/appointments/{appointmentId}/no-show` | 上の権限 | 本文：`patientId`、`expectedSequence`。`booked` で予約の日が今日以前のときだけ（今日より後なら 422 `appointment-not-yet-due`） |
| `POST /api/appointments/{appointmentId}/revert-no-show` | 上の権限 | 本文：`patientId`、`expectedSequence`、`reason?`。`noshow` のときだけ |
| `POST /api/appointments/{appointmentId}/cancel` | 上の権限 | 本文：`patientId`、`expectedSequence`、`cancelReasonKind`、`reason?`（種類 `other` なら必須）。`booked` のときだけ（`arrived` なら 409 `appointment-arrived`：先に受付を取り消す） |

- 書き込みの口（変更・来院せず・戻し・取消）の確かめの順は、認証 → 操作の権限（403。管理栄養士が栄養指導でない予約に触れるときの 403 は、予約を読んで種類を見た後）→ 入力の形（400）→ 予約があるか（404）→ 患者の照らし（409 `appointment-patient-mismatch`）→ 6.1 の二度押しの判定と `expectedSequence` の比べ → 状態による可否、とする。`appointment-changed`（今の状態と番号を返す）が患者の照らしより先に返らないようにするため（v0.4。PR #341 のセキュリティのレビューの推奨2）。1件の予約の読み（`GET /api/appointments/{appointmentId}`）も、権限 → 400 → 404 → 種類による 403 → 患者の照らしの順。書き込みの口の管理栄養士の種類による 403 も、1件の読みと同じく 404 の後・患者の照らしの前に置く（予約の今の種類と、変更で送った `kind` のどちらかが `nutrition_guidance` でなければ 403）。作成は予約を読まないので、入力の形（400）の後・冪等キーの照らしの前に本文の `kind` で判定する（v0.5。PR #341 のコードのレビューの推奨2）。
- 書き込みの本文はすべて `patientId` を持ち、サーバーが予約の患者と照らす（違えば 409 `appointment-patient-mismatch`。何も書かない）。別のタブ・別の患者の画面からの操作を止める（`visit-flow.md` の `record-context-mismatch` と同じ考え）。
- `expectedSequence` が今の `last_sequence` と違えば 409 `appointment-changed`（今の状態と番号を返す。画面は読み直す）。二度押しの扱いは 6.1 の最後。
- 予約の日時は Asia/Tokyo の日付と時刻で受け渡す（`visit-flow.md` 13節の1と同じ固定）。FHIR の境界で `+09:00` を付ける（9.1）。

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
| 予約の作成の 201 と、同じ職員・同じ `requestId` の送り直しの 200 | 作った予約の患者1人の識別情報（一覧の行と同じ項目）。住所・電話番号は返さない。409（`same-day-appointment-exists`・`request-id-reused`・`identity-link-acknowledgement-required`）は識別情報を返さない | 電話の予約で、患者を選んだ直後に本人を確かめるため（HZ-205）。電話の予約は受付のない患者が多く、`OpenAsync` を呼ぶと閲覧の理由を求める 403 になって予約が取れない。返す項目は、作成の権限を持つ職種（医師・看護師・管理栄養士・医事職員）が `patient.basic.read` の検索で既に読める範囲を超えない | 201 は `reception.appointment_created`（患者ID必須。8.2）が閲覧を兼ねる。患者IDつきで残るので、検索の `patient.searched` より強い。送り直しの 200 は足さない（同じ職員・同じ中身に限り、1回目の記録がある。`patients.md` の登録の送り直しと同じ） |

作成の 201 は「作った」と「読んだ」を1つの記録で兼ねる。`patientId` を書き換えて作成を送れば、その患者の識別情報が返るが、そのとき予約の行と `reception.appointment_created`（患者ID つき）が必ず残り、予約一覧にも出る。応答は監査のコミットが成功した後にだけ返す（`patients.md` 5節の共通の決まり）。患者ごとの予約（`GET /api/patients/{patientId}/appointments`）と1件の予約は識別情報を返さないので、表に足さない。`patients.md` 5節の表には、この設計メモと同じ PR（v0.4）で2行を足した。その表を守る試験（`patients.md` 9.2節）には、#306 の実装でこの2つの口を足す。

### 8.2 監査（`AuditAction` に足す。すべて `audit` の連鎖。患者IDは予約の行から取る）

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `reception.appointment_created` | 必須 | `appointment` | 予約の作成。201 が患者の識別情報を返すので、閲覧の記録を兼ねる（8.1）。送り直しの 200 では足さない |
| `reception.appointment_changed` | 必須 | `appointment_event` | 中身の変更 |
| `reception.appointment_status_changed` | 必須 | `appointment_event` | 状態の変化のたび（作成・変更を除く。来院・受診済み・来院せず・戻し・取消・受付の取消による戻し） |
| `reception.appointment_list_viewed` | なし | なし | 予約の一覧（`reception.list_viewed` と同じ扱い） |
| `reception.appointment_viewed` | 必須 | `appointment` | 1件の予約（メモ・理由を返すため） |
| `reception.appointment_inconsistency_detected` | 必須 | `appointment` | 受付の取消・記録の確定のとき、予約が想定外の状態だった（6.4・6.5）。予約は変えない。中身には状態の名前だけ（メモ・理由は入れない）（v0.6） |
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

（ux-designer がこの節を足す。構造・データ・API との整合は architect が確かめる。）

画面の設計で扱ってほしいこと（この設計の API が前提にしていること）：

- 予約から受付を作るときは、先に予約の患者を開く（`visit-flow.md` 14.4 の「患者を開かずに受付を作る経路は置かない」を保つ）。開いている患者と予約の患者が違えば API は 409 `appointment-patient-mismatch` を返す
- 予約から受付を作る段で、開いた患者の識別情報（患者番号・生年月日・同じ読みの患者の有無）を見せ、来院した本人と照らせるようにする。API の照らしは「開いた患者 = 予約の患者」しか守らず、予約の患者そのものが誤っていれば、そのまま受付・診療録・会計に伝わる（10.2、HZ-205）
- 電話で予約を取るときに、患者を生年月日などで確かめられるようにする（患者を開く段の守り HZ-001・002 を、本人が窓口にいない電話の場面でどう使うか）。作成の応答の同じ読みの患者の有無・同一人物の疑いの印をどう見せるか
- 結び付ける予約の時刻・種類・担当医を、受付の段で見せるか（10.2、HZ-204 の限界）
- 「来院せず」と「取り消し」の違いを、操作の名前・確かめ・一覧の表示でどう見せるか（10.2、HZ-201 の限界）。取消の理由の種類（患者の都合・医療機関の都合・登録の誤り・その他）を選ばせる
- 来院せずの予約から受け付けるときの確かめ（`revertNoShow`）
- 受付を取り消したときに「予約を予約済みに戻しました」と知らせる（7.2 の応答）
- 予約日を過ぎて未処理（`overdue`）の予約の見せ方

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
