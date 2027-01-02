# 予診：測定値と聞き取りの記録（構造・データ・API）

- チケット：#531（M3-02、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- 追記（#1244、2026-12-26）：測定の項目の名前も、作った後に変えない（17節、ADR-0066）
- ADR：ADR-0043（この設計メモで決めた、予診の置き場所・測定の項目と単位の持ち方・範囲の外の確かめの残し方・受付の状態「予診済み」）。従うもの：ADR-0023（状態の連動は `IEncounterProgress`、ロックの順）、ADR-0014（行を持つ一覧は使うモジュールの表に）、ADR-0037（取消の持ち方）、ADR-0012（作業の単位・冪等キー）、ADR-0015（医療機関の分離）
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-02 と3節の共通の受入条件、REQ-106 の1〜7、REQ-105 の2（「予診済み」への自動の遷移）、REQ-302（時系列に予診を出す）、REQ-204 の4、REQ-701 の表の「予診の記録」の行、CASE-01 の場面3・4（CASE-01-R3）
- 関わる設計メモ：`visit-flow.md`（受付の状態と遷移）、`record-history.md`（時系列の口）、`record-corrections.md`（訂正・取消の形）、`tenant-settings.md` 7.3（範囲の置き場所。この設計メモで受付モジュールから Records に移す。12節）、`lab-orders-and-nutrition-requests.md`（#532。照合の形、受付の状態の読み方。13節）
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）がこの設計メモに節を足す（15節）。ここでは画面が使う API とデータの形だけを決める
- 出てくる患者・職員・値は、すべて架空である

## 1. 目的と利用場面

CASE-01 の場面3（10:00、看護師A）：看護師が受付一覧で予診待ちの患者を開き、血圧・脈拍・体重を測って、聞き取り（「低血糖の症状はなし。食事は間食が増えた」）を記録する。記録すると受付が「予診済み」になり、医師は場面4（10:05）で、診察画面と患者の時系列（#424 の画面H）で予診の値を見る。

この設計で作るもの：

1. 医療機関ごとの測定の項目（名前・単位・小数の桁・入力の確かめの範囲）と、その管理の API。
2. 予診の記録（受付に結び付く、測った日時・測定値・聞き取り）と、その訂正・取消。
3. 予診を記録すると受付が「予診済み」になる遷移（受付の状態の新しい値 `pre_examined`）。
4. 予診を、受付ごとの読み（診察画面）と患者の時系列（画面H）に出す読み。
5. M3-06（#535。O欄への引用）が使う予診の読み。

作らないもの：目標値との比較の印、BMI などの計算値（REQ-106 の6・7、[R-SaMD] F-14・F-15。10節）、問診（REQ-102。M3-17）、看護記録（REQ-305）、FHIR の Observation への変換（14節の将来）、差の一覧（NFR-013）への載せ方の実装（12節の2）。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-106 の1（項目と単位を医療機関ごとに設定） | 5.2 `records.measurement_item`、7.1 |
| REQ-106 の2（数値と単位を別に持ち、決めた単位以外は保存できない） | 4.3 の型、5.4 の複合の外部キー（項目・単位・桁）、6.2 の5 |
| REQ-106 の3（二段の確かめ。範囲は設定、既定は使わない、範囲の外は止めずに確かめて保存） | 5.2 の範囲の列（既定 NULL）、5.4 の CHECK、6.2 の6 |
| REQ-106 の4（記録した職員と、測った日時を記録の日時と別に） | 5.3 `measured_at`・`recorded_at`・`recorded_by` |
| REQ-106 の5・REQ-105 の2（予診済み） | 6.6、`visit-flow.md` 5.1・6.1 に足す行（6.6 の表） |
| REQ-106 の6・7（比較の印・計算値を出さない） | 10節、7節の応答に印・計算値の欄を持たない |
| REQ-302（時系列に出す） | 6.8、`record-history.md` 3節の形 |
| REQ-204 の4（保存のときに画面の患者・受付をサーバーで照らす） | 6.1（共通の【患者の照合】） |
| REQ-701「予診の記録」（医師○・看護師○・管理栄養士は身長・体重だけ○・医事職員×） | 8節 |
| CASE-01-R3 | 11.1 の PI-14（通し） |

## 3. 比べた案と選んだもの

### 3.1 予診を置くモジュール（ADR-0043 の決定1）

| 案 | 良いところ | 困るところ |
| --- | --- | --- |
| **A. Records に置く（選んだ）** | 予診は職員が書く診療の記録で、診療録の一部（REQ-302 が並べて読むもの）。時系列の口 `IPatientTimelineSource` は Records が定めた型で、同じモジュールの中で足せる。M3-06 の O欄への引用（Records）が、予診の患者と下書きの患者を同じモジュールの中で照らせ、モジュールをまたぐ口が要らない。受付の取消を止める口 `IEncounterRecordPresence` は Records が既に実装しており、予診の分の実装を足すだけで済む（受付一覧の印の口には数えない。6.7）。Records は既に `IEncounterProgress` で受付を進めている（記録の確定）。看護記録（REQ-305）・栄養指導の記録の身長・体重（REQ-306 の4。「REQ-106 と同じ形」）も Records に入る見込みで、測定の型を共有できる | Records の表が増える（6つ）。予診は下書きを持たないので、医師の記録の下書き・確定の表とは別の表になる |
| B. Reception に置く | 受付に結び付く。状態の遷移が同じモジュールの中で済む | 受付は来院の単位と進み具合を持つ事務のモジュールで、診療の値と職員の記録の真正性（訂正・取消）を持たせると責任が混ざる。Reception は Records の型を参照できない（向き：Reception ← Records）ので、時系列の口を実装できず、Records の側に受け渡しの部品が要る。M3-06 の引用は Records から Reception の公開の読みを呼ぶことになり、引用の照合がモジュールをまたぐ。Reception は M3-01・M3-13・#542 など同時期のチケットが多く触り、並行できない（`workflow.md`「同じモジュールに触るチケットは同時に進めない」） |
| C. 新しいモジュール（例：`Observations`）を作る | 責任が最も小さく分かれる | 依存の向きの置き場所が決まらない。Records の左に置くと時系列の口（Records が定める）を実装できず、右に置くと M3-06 の引用のために Records が口を定めて実装させることになる。どちらでも口が2つ増える。いま測定を持つのは予診だけで、分ける理由が見合わない（ADR-0002 の「必要になった時点で」） |

`Operation` の資源名が `reception.preinterview` になっている（#85 で REQ-701 の表を写したときの名前）が、資源名は監査と認可の語彙で、モジュールの境界ではない。名前を変えると監査の語彙と試験の写し（`AuthorizationTestSupport.cs` の `Req701Table`）が変わるので、変えない。

### 3.2 測定の項目と単位の持ち方（ADR-0043 の決定2）

| 案 | 良いところ | 困るところ |
| --- | --- | --- |
| **A. Records の表に項目を持ち、単位はコードで決めた閉じた一覧の値にする。標準の項目（血圧・脈拍・体温・身長・体重・SpO2）は種類の符号で単位が決まる。項目の単位と小数の桁は作った後に変えない（変えるなら新しい項目を作って古い項目を使わなくする）。測定値の行は (項目, 単位, 桁) の複合の外部キーで項目を指す（選んだ）** | 「項目に決めた単位以外は保存できない」を DB で守れる（単位が違えば外部キーが拒む）。項目の単位を後から変えて、前の測定値の意味が変わることがない。範囲は項目と同じ行に持つので、単位と範囲がずれない（`tenant-settings.md` 7.3 の注）。標準の項目の種類が決まっているので、管理栄養士の「身長・体重だけ」を医療機関の設定で広げられない（REQ-701 は表の欄で決まる。ADR-0014 の「権限を広げる設定は専用の型」に触れない）。将来 FHIR の Observation（JP Core のバイタルサイン）に変えるとき、標準の種類から LOINC の符号を決められる | 単位を直したいとき、項目を作り直す手間がある（めったに起きない） |
| B. 設定の保存先（ADR-0014 の共通の表）に置く | 変更の記録・差の一覧が既にある | ADR-0014 が「予診の測定の項目・単位・範囲のように行を持つ一覧は使うモジュールの表に」と決めている |
| C. 項目の単位を変えられるようにし、変えたら範囲を NULL に戻す（`tenant-settings.md` 7.3 の注の形） | 項目の識別子が変わらない | 単位を変える前の測定値が、同じ項目の行を指したまま別の単位に読まれる。前の値に単位を写して持てば読めるが、そのときは「項目の単位と同じ」を外部キーで守れなくなる |

単位は UCUM の符号を値にした列挙（`MeasurementUnit`）にする。足すのはコードの変更（列挙と DB の CHECK）だけで、医療機関は選ぶだけ。

### 3.3 範囲の外の値の確かめを、どう残すか（ADR-0043 の決定3）

| 案 | 良いところ | 困るところ |
| --- | --- | --- |
| **A. 測定値の行に、そのときの範囲の写しと「範囲の外を確かめた」を持ち、「確かめた ⇔ 値が写しの範囲の外」を CHECK で守る。読みの API はこの印を返さない（選んだ）** | 範囲を後で変えても、記録したときの確かめが残る。写しと印の食い違い（写しの範囲の外なのに印がない行）を DB でも止める（写しが記録したときの項目の範囲と同じことはアプリが守り、PI-04 で確かめる。DB では守らない）。印を画面に返さないので、範囲の外の値に「異常」のような印が付かない（`tenant-settings.md` 7.3 の注、[R-SaMD] F-14） | 列が3つ増える |
| B. 監査ログにだけ残す | 表が単純 | 値と確かめの組を DB で守れない。監査ログに中身（値）を入れない決まり（REQ-704 の2）と合わない |
| C. 範囲の外を確かめた行を読みの API で返し、画面で見せる | 後から見て「確かめて入れた値」と分かる | 範囲の外の値に印が付き、比較の印（REQ-106 の6）と区別が付かなくなる |

### 3.4 訂正・取消を、このチケットで作るか（ADR-0043 の決定4）

作る。予診は保存したときから正式の記録で（下書きを持たない。3.5）、看護師の打ち間違い（体温「365」を確かめずに保存した、など）と、別の患者の受付に記録したことに気づいたときに、直す手段がないと、誤った値が時系列と M3-06 の引用の候補に出続け、受付の取消も止まる（予診は記録として取消を止める。6.7）。M3-06 の受入条件が「訂正で置き換えられた値・取消した記録は候補に出ない」と書くのも、予診に訂正と取消があることを前提にしている。形は `record-corrections.md` の医師の記録と同じ（訂正は理由つきの新しい版、取消は理由つきの追記だけの行、書いた職員だけができる）にし、規則を2つにしない。

### 3.5 下書きを持たない

予診は測ったその場で数値を入れて保存する。下書きと確定を分けると、看護師が保存したつもりで確定していない予診が医師の画面に出ない、という別の取り違えが増える。REQ-106 も下書きを求めていない。保存＝記録とし、誤りは訂正で直す。

### 3.6 「予診済み」の遷移と、ほかの遷移との関係（ADR-0043 の決定5）

`visit-flow.md` 10.1 が見込んだとおり、`to_status` の CHECK・遷移の表・順位に足す。予診は診察の開始・記録の確定の前にも後にも起きうる（医師が先に診察を始め、後から測ることもある）ので、遷移は「受付済み → 予診済み」だけにし、それより先の状態では変えない（既に先にいる）。診察の開始・記録の確定・受付の取消は、今の「受付済み」から進めるところに「予診済み」を足す。送信・会計済みは今のまま（どちらも「診察終了」以降から）。6.6 に表を置く。

## 4. モジュールと責任

### 4.1 Records の責任（足すもの）

- 測定の項目の一覧（医療機関ごと）と、その変更の履歴。
- 予診の記録・版・測定値・取消。照合（6.1）、範囲の確かめ（6.2 の6）、受付の遷移の呼び出し（6.6）。
- 予診の読み（受付ごと・時系列・M3-06 の引用の候補）。
- `IEncounterRecordPresence`（受付の取消を止める口）の実装に予診を足す。`IEncounterRecordStateSource`（受付一覧の「記録はすべて取消」の印）には数えない（6.7）。

### 4.2 Reception に足すもの

- `EncounterStatus.PreExamined`（符号 `pre_examined`、名前「予診済み」）。
- `IEncounterProgress.PreinterviewRecordedAsync(LockedEncounter, PreinterviewVersionRef preinterviewVersion, CancellationToken)`（【実装で変えた】素の `Guid` の代わりに Reception の側の型 `PreinterviewVersionRef` で受ける。公開の口で識別子を素の Guid にしない既存の試験（`Issue244ReceptionDatabaseTests`）に合わせた）：`accepted` → `pre_examined`。既に先なら `AlreadyAhead`、取消なら `Cancelled`。主体は今の要求の職員（`changed_by_kind = 'staff'`）。`Guid` を素で受けるのは `RecordFinalizedAsync` と同じ例外（`visit-flow.md` 4.2。Reception は Records の型を参照できない。遷移の行の `source_id` に写すだけ）。
- 遷移の表（6.6）と、受付一覧の状態の絞り込みの符号に `pre_examined` を足す。
- `IEncounterRecordPresence` に種類の符号 `RecordKind` を足し、受付の取消の 409 `encounter-has-records` の本文に `remainingRecordKinds` を入れる（6.7）。

### 4.3 型（Records が公開するもの）

| 型 | 中身 | 守ること |
| --- | --- | --- |
| `PreinterviewId`・`PreinterviewVersionId`・`MeasurementItemId` | `IGuidIdentifier`。空の GUID を拒む | 素の `Guid` で受け渡さない |
| `MeasurementUnit` | 列挙：`MillimeterOfMercury`（`mm[Hg]`）、`PerMinute`（`/min`）、`DegreeCelsius`（`Cel`）、`Centimeter`（`cm`）、`Kilogram`（`kg`）、`Percent`（`%`）、`MilligramPerDeciliter`（`mg/dL`） | DB の文字は UCUM の符号。符号との変換は1か所。知らない符号は読めない（例外。黙って既定にしない） |
| `StandardMeasurementKind` | 列挙：`SystolicBloodPressure`・`DiastolicBloodPressure`・`PulseRate`・`BodyTemperature`・`BodyHeight`・`BodyWeight`・`OxygenSaturation` | 種類ごとに単位と桁が1つに決まる（5.2 の表）。管理栄養士が記録できるのは `BodyHeight`・`BodyWeight` だけ（コードの定数。8節） |
| `MeasurementValue` | `decimal`。0 以上、桁は項目の小数の桁以下、整数部は6桁まで（DB の `numeric(8,2)`） | 丸めない。桁が多ければ作れない（400） |

公開の口は、このチケットでは足さない。M3-06 は同じ Records の中なので `internal` の読み（6.9）を使う。ほかのモジュールが予診を読む必要が出たとき（FHIR の Observation、継続管理の抽出）に、そのチケットで公開の読みを足す（`IPatientTimelineSource` の行と同じ項目に、患者IDとの組でしか引けない形にする。`insurance.md` の形）。

## 5. データモデル

共通の決まりは `visit-flow.md` 5節のとおり（`tenant_id`・行単位のセキュリティ・一意制約と外部キーに `tenant_id`、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId`、スキーマをまたぐ外部キーを張らない）。CHECK は、NULL の行を当てて拒まれることを試験で確かめる（`billing-link-m3.md` 4節の冒頭の決まり）。

### 5.1 表の一覧と権限

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `records.measurement_item` | その他（医療機関の設定の一覧） | SELECT、INSERT、UPDATE |
| `records.measurement_item_change` | 監査ログ | SELECT、INSERT |
| `records.preinterview` | 確定版・保存期間あり | SELECT、INSERT |
| `records.preinterview_version` | 確定版・保存期間あり | SELECT、INSERT |
| `records.preinterview_measurement` | 確定版・保存期間あり | SELECT、INSERT |
| `records.preinterview_voiding` | 確定版・保存期間あり | SELECT、INSERT |

性格 `finalized` と監査ログの表を足すので、関門のファイル（`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。
- 実装（PR #593）で決めたこと：関門の規則の性格 `audit` は監査モジュールの表（`AuditModule.AppendOnlyTables` と同じ一覧）に限る決まりなので、`measurement_item_change` は、ほかのモジュールの設定の変更の記録（`care.setting_change`・`billing_link.setting_change`）と同じく `finalized` にした（追記だけであることは同じに守られる）。予診の4表と合わせて、起動時の確かめの一覧 `RecordsModule.AppendOnlyTables` にも載せた。

### 5.2 測定の項目 `records.measurement_item`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`MeasurementItemId`） |
| `tenant_id` | `uuid` | 非NULL |
| `code` | `text` | 非NULL、`CHECK (code ~ '^[a-z0-9_]{1,40}$')`、`UNIQUE (tenant_id, code)` |
| `standard_kind` | `text` | NULL か、`CHECK (standard_kind IN ('systolic_bp','diastolic_bp','pulse_rate','body_temperature','body_height','body_weight','spo2'))` |
| `name` | `text` | 非NULL、1〜40文字、制御文字なし |
| `unit` | `text` | 非NULL、`CHECK (unit IN ('mm[Hg]','/min','Cel','cm','kg','%','mg/dL'))` |
| `decimal_places` | `smallint` | 非NULL、`CHECK (decimal_places BETWEEN 0 AND 2)` |
| `range_low`・`range_high` | `numeric(8,2)` | どちらも NULL（既定。範囲を使わない）か、どちらも値があり `0 <= range_low <= range_high`。どちらも桁は `decimal_places` 以下（`range_low = round(range_low, decimal_places)`） |
| `display_order` | `integer` | 非NULL |
| `active` | `boolean` | 非NULL、既定 true |
| `revision` | `integer` | 非NULL、既定 1（管理の画面の同時の変更の確かめ） |

- 標準の種類の単位と桁（`CHECK` で組を縛る。種類があれば単位と桁はこの組だけ）：

| `standard_kind` | 既定の名前 | `unit` | `decimal_places` |
| --- | --- | --- | --- |
| `systolic_bp` | 血圧（上） | `mm[Hg]` | 0 |
| `diastolic_bp` | 血圧（下） | `mm[Hg]` | 0 |
| `pulse_rate` | 脈拍 | `/min` | 0 |
| `body_temperature` | 体温 | `Cel` | 1 |
| `body_height` | 身長 | `cm` | 1 |
| `body_weight` | 体重 | `kg` | 1 |
| `spo2` | SpO2 | `%` | 0 |

- 使っている（`active`）同じ標準の種類は1つ：`CREATE UNIQUE INDEX … ON records.measurement_item (tenant_id, standard_kind) WHERE active AND standard_kind IS NOT NULL`。
- `UNIQUE (tenant_id, id, unit, decimal_places)`（測定値の行の複合の外部キーの参照先）。
- 書き換えさせない列：`tenant_id`・`id`・`code`・`standard_kind`・`unit`・`decimal_places`と、#1244 から `name`（17節）。所有者が移行ファイルで作る `BEFORE UPDATE` のトリガーで拒む（`visit-flow.md` 5節の形）。書き換える列は `range_low`・`range_high`・`display_order`・`active`・`revision`。単位・名前を直すときは、新しい項目を作り、古い項目を `active = false` にする。行は消さない（`zero_app` に DELETE を与えない）。
- 架空の医療機関には `--seed-dev-data` が、7つの標準の項目を範囲なしで入れる。本物の医療機関では、管理者が 7.1 の「標準の項目を足す」で入れる（項目がない医療機関の予診の画面は「測定の項目が設定されていません。管理者に設定を頼んでください」と出し、聞き取りだけを記録できる）。
- 範囲の値は決めない。既定は NULL（使わない）。V-04（`open-questions.md` 4.1節）は例・候補で、医師の確認前（【推測】。区分2）。値の確定は実在の患者に使う前にオーナーが行う（区分3。Q-10）。

`records.measurement_item_change`（項目の変更の履歴。追記だけ）：`id`、`tenant_id`、`item_id`（`FOREIGN KEY (tenant_id, item_id) REFERENCES records.measurement_item (tenant_id, id)`）、`kind`（`CHECK (kind IN ('created','updated'))`）、変えた後の `name`・`range_low`・`range_high`・`display_order`・`active`・`revision` の写し、`changed_at`（`now()`）、`changed_by`。監査ログはこの行を対象として指す（`tenant-settings.md` 5.4 の「変更の記録は (B) を持つモジュールが自分の履歴の表と監査モジュールの公開メソッドで残す」）。

### 5.3 予診 `records.preinterview`・`records.preinterview_version`

`records.preinterview`（予診1件の同一性。1件1行、変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`PreinterviewId`） |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL（作るときに受付の患者を写す。6.2 の1） |
| `encounter_id` | `uuid` | 非NULL（作るときに `LockAsync` で実在を確かめる） |
| `created_by` | `uuid` | 非NULL（`StaffId`。訂正・取消ができる職員。6.4） |
| `created_at` | `timestamptz` | 非NULL、`now()` |
| `create_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, created_by, create_request_id)` |

- `UNIQUE (tenant_id, id, patient_id, encounter_id)`（版・取消の行から、予診と患者・受付の組で指すため）。
- 同じ受付に予診を何件でも作れる（測り直し。例：血圧を5分後に測り直す）。

`records.preinterview_version`（予診の版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`PreinterviewVersionId`） |
| `tenant_id` | `uuid` | 非NULL |
| `preinterview_id` | `uuid` | 非NULL |
| `patient_id`・`encounter_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, preinterview_id, patient_id, encounter_id) REFERENCES records.preinterview (tenant_id, id, patient_id, encounter_id)`（版の患者・受付が予診と同じことを DB で守る） |
| `version_number` | `integer` | 非NULL、`CHECK (version_number >= 1)`、`UNIQUE (tenant_id, preinterview_id, version_number)`（版の列は枝分かれしない） |
| `previous_version_number` | `integer` | `FOREIGN KEY (tenant_id, preinterview_id, previous_version_number) REFERENCES records.preinterview_version (tenant_id, preinterview_id, version_number)` |
| `measured_at` | `timestamptz` | 非NULL（測った日時。職員が入れる。6.2 の5） |
| `interview` | `text` | NULL か 1〜2000文字（聞き取り。改行は可、ほかの制御文字なし） |
| `correction_reason` | `text` | 下の CHECK |
| `recorded_at` | `timestamptz` | 非NULL、`now()`（記録した日時。測った日時と別。REQ-106 の4） |
| `recorded_by` | `uuid` | 非NULL（`StaffId`） |
| `recorded_profession` | `text` | 非NULL、`CHECK (recorded_profession IN ('physician','nurse','dietitian'))`（時系列の職種。6.8） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, recorded_by, request_id)` |

- 版の CHECK：`(version_number = 1 AND previous_version_number IS NULL AND correction_reason IS NULL) OR (version_number > 1 AND previous_version_number = version_number - 1 AND correction_reason は 1〜200文字で空白だけでない)`。
- `UNIQUE (tenant_id, id, patient_id)`（測定値の行から版と患者の組で指すため）。
- 今の版は「その予診の `version_number` が最大の版」。
- `recorded_profession` は、操作を許した職種で決める：職員が看護師の職種を持てば `nurse`、なければ医師なら `physician`、なければ `dietitian`（予診は看護師の業務として書かれている（REQ-106）ので、兼務のときは看護師を先にする。【推測】）。

### 5.4 測定値 `records.preinterview_measurement`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `version_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, version_id, patient_id) REFERENCES records.preinterview_version (tenant_id, id, patient_id)` |
| `item_id` | `uuid` | 非NULL |
| `unit` | `text` | 非NULL |
| `decimal_places` | `smallint` | 非NULL |
| `value` | `numeric(8,2)` | 非NULL、`CHECK (value >= 0)`、`CHECK (value = round(value, decimal_places))` |
| `range_low`・`range_high` | `numeric(8,2)` | 記録したときの項目の範囲の写し。どちらも NULL か、どちらも値があり `range_low <= range_high` |
| `out_of_range_confirmed` | `boolean` | 非NULL。`CHECK (out_of_range_confirmed = COALESCE(value < range_low OR value > range_high, false))` |

- `FOREIGN KEY (tenant_id, item_id, unit, decimal_places) REFERENCES records.measurement_item (tenant_id, id, unit, decimal_places)`：項目に決めた単位・桁でなければ DB が拒む（REQ-106 の2）。項目の単位と桁は書き換えられない（5.2）ので、記録の後に意味が変わらない。
- `UNIQUE (tenant_id, version_id, item_id)`：1つの版に同じ項目は1つ。
- 版に測定値も聞き取りもないことは、アプリが拒む（400 `preinterview-empty`）。表をまたぐので CHECK にできない。試験で確かめる（PI-03）。
- `out_of_range_confirmed` の CHECK で、範囲の外の値は「確かめた」の印なしに入らず、範囲の中の値に印が付かない。範囲の写しは記録の後に範囲を変えても変わらない。

### 5.5 取消 `records.preinterview_voiding`

`id`、`tenant_id`、`preinterview_id`・`patient_id`・`encounter_id`（`FOREIGN KEY … REFERENCES records.preinterview (tenant_id, id, patient_id, encounter_id)`）、`UNIQUE (tenant_id, preinterview_id)`（取消は1回）、`reason`（1〜200文字、空白だけでない）、`voided_at`（`now()`）、`voided_by`、`request_id`（`UNIQUE (tenant_id, voided_by, request_id)`）。取消の後は訂正できない（6.4）。取消を戻す操作は作らない（`record-corrections.md` と同じ）。

## 6. 手順

すべて1つの作業の単位のトランザクション。ロックの順は「受付の行（`IEncounterProgress.LockAsync`）→ 自分の行 → 監査の連鎖（コミットの直前）」（ADR-0023 の決定5）。冪等キーの確かめは受付のロックの後（`visit-flow.md` 6.0）。予診の書き込みはどれも受付の行をロックするので、同じ受付の予診の作成・訂正・取消と、受付の取消・記録の確定は1件ずつ進む。

### 6.1 照合（共通の【患者の照合】、REQ-204 の4）

- 受付をパスに持つ操作（作成・受付ごとの読み）は受付の患者を正とし、本文（読みはクエリ）の `patientId` と違えば 409 `preinterview-context-mismatch`。
- 予診をパスに持つ操作（訂正・取消・版の読み）は、本文（クエリ）の `patientId`・`encounterId` を予診の行の患者・受付と照らし、違えば同じ 409。
- 拒んだときは何も書かず、拒否の記録を残す（取り違えの未遂。`lab-orders-and-nutrition-requests.md` 6.1 と同じ）。読みの照合も同じ（`lessons.md`「照らし合わせは閲覧にも当てる」）。
- 照合は Records の中の既存の照合（`record-context-mismatch` の処理）と同じ部品を使う。Records が自分のモジュールの中で2つ目の対象に当てるだけで、ADR-0042 の見直す条件（モジュールの外の3つ目）には当たらない。

### 6.2 作成 `POST /api/encounters/{encounterId}/preinterviews`

1. `LockAsync(受付)`。見えなければ 404。照合（6.1）。
2. 冪等キー：同じ職員・同じ `requestId` の予診（`create_request_id`）があれば、受付・患者・中身（測った日時・聞き取り・測定値の組）が同じなら 200 で同じ予診を返し、違えば 409 `request-id-reused`（何も書かない）。同じ `requestId` の作成が別々の受付に同時に届くと、受付のロックが別なので両方がこの確かめを通り、後の方は一意制約 `(tenant_id, created_by, create_request_id)` で落ちる。この一意制約の違反は 500 にせず、409 `request-id-reused` に変える（PI-16）。
3. 取消の受付は 409 `encounter-cancelled`。
4. 権限の確かめ（8節）：本文の測定値の項目を、今の医療機関の項目の表から読む（`FOR SHARE`。同じトランザクションの間に範囲が変わらないようにする）。医療機関の項目にない ID があれば 400 `measurement-item-unknown`（中身の確かめに入る前に、項目の有無だけを見る）。測定値が身長・体重の標準の項目だけで聞き取りがなければ `preinterview.record.height_weight`、それ以外は `preinterview.record` が要る。足りなければ 403、拒否の記録。権限の確かめを入力の確かめ（手順5・6）より前に置くのは、権限のない試みが 400・422 で先に返って拒否の記録が残らないことと、権限のない職員に 422 で範囲を返すことを避けるため。
5. 入力の確かめ（a）の1：`measuredAt` が、今（DB の `now()`）より5分を超えて先なら 400 `measured-at-in-future`。`measuredAt` の日付（Asia/Tokyo）が受付の診療日と違えば 400 `measured-at-outside-service-date`。受付の状態が「診察終了」以降でも作れる（診察の後に測ることもある。状態は変えない。6.6）。
   入力の確かめ（a）の2（REQ-106 の3（a））：測定値ごとに、項目が `active` であること（違えば 400 `measurement-item-unknown`。訂正では例外がある。6.3 の4）、本文の `unit` が項目の単位と同じこと（違えば 400 `measurement-unit-mismatch`。換算しない）、値が JSON の数値で 0 以上、桁が項目の小数の桁以下、整数部が6桁以下であること（違えば 400 `measurement-value-invalid`。丸めない。桁は書かれた小数の桁で数え、終わりの0も数える。桁1の項目に `58.40` は 400）、同じ項目が2回ないこと（400 `measurement-item-duplicated`）。測定値も聞き取りもなければ 400 `preinterview-empty`。
6. 入力の確かめ（b）（REQ-106 の3（b））：項目に範囲があり、値が範囲の外で、本文の `confirmOutOfRange` が true でない測定値が1つでもあれば、422 `out-of-range-unconfirmed`（何も書かない）。応答に、当たった項目の ID・値・そのときの範囲を返す。画面は「範囲の外。値を確かめてから保存」と示し、職員が確かめたら `confirmOutOfRange = true` を付けて送り直す。範囲の中の値に `confirmOutOfRange = true` が付いていても拒まず、印は付けない（`out_of_range_confirmed` は値と範囲から決める）。範囲は手順4で読んだ項目の行の値を使う。
7. 予診・版1・測定値の行を足す。
8. `IEncounterProgress.PreinterviewRecordedAsync(ロック, 版1の ID)`（6.6）。
9. 監査 `preinterview.recorded`（と、遷移したら Reception が積む `reception.status_changed`）。コミット。応答は 201（予診 ID・版 ID・版の番号・受付の今の状態）。

### 6.3 訂正 `POST /api/preinterviews/{preinterviewId}/corrections`

1. 予診の行を読む（見えなければ 404）。照合（6.1）。
2. `LockAsync(予診の受付)`。冪等キー（版の `request_id`）：同じ職員・同じ `requestId` の版があり、同じ予診・同じ中身なら 200 で同じ版、違えば 409 `request-id-reused`。
3. 取消してあれば 409 `preinterview-voided`。書いた職員（`created_by`）でなければ 403 `not-preinterview-author`（拒否の記録）。今の版の番号が `expectedVersionNumber` と違えば 409 `version-not-latest`（今の版の番号だけを返す）。
4. 権限（6.2 の4の規則）を、今の版と新しい中身の両方に当てる（管理栄養士が、身長・体重だけの予診を血圧つきに訂正できない）。入力の確かめより前に当てる（6.2 の4と同じ理由）。続いて、理由が空・空白だけなら 400 `correction-reason-required`。6.2 の5・6 を新しい中身に当てる（取消の受付の予診も訂正できるので、6.2 の3は当てない）。ただし、今の版にある項目は、使わなくした（`active = false`）後も訂正で持ち越せる（`active` を求めるのは今の版にない項目だけ）。管理者が単位を直すために項目を作り直した後でも、看護師がその測定値を落とさずにほかの値の打ち間違いを直せるようにするため。
5. 版 `version_number + 1` と測定値を足す（前の版は書き換えない）。受付の状態は変えない。
6. 監査 `preinterview.corrected`。

### 6.4 取消 `POST /api/preinterviews/{preinterviewId}/void`

1〜3 は訂正と同じ（`expectedVersionNumber` を照らす。既に取消してあれば、同じ職員・同じ `requestId` なら 200、ほかは 409 `preinterview-voided`）。権限（6.2 の4の規則）は今の版に当て、理由の確かめより前に行う。
4. 取消の行を足す。受付の状態は変えない（`record-corrections.md` の「記録がすべて取消された受付の状態はそのまま」と同じ。「予診済み」のまま）。
5. 監査 `preinterview.voided`。

訂正・取消を書いた職員だけに限るのは `record-corrections.md`（医師の記録）と同じ規則にするため。書いた職員がいないときに直せない危険は、医師の記録と同じ未決（同 15節の3）として 16節に置く。

### 6.5 受付ごとの読み `GET /api/encounters/{encounterId}/preinterviews?patientId=`

照合（6.1）の後、その受付の予診を、測った日時の順に返す。各予診は今の版（測った日時・測定値・聞き取り・記録した職員と職種・記録した日時・版の番号）と、取消の有無（取消なら理由・取消した職員・日時）を持つ。訂正した予診は `versionNumber ≥ 2` で、前の版は 6.5.1 で読む。測定値は測定値の ID（`measurementId`。O欄への引用（#535）の候補の `sourceId` と照らす）・項目の ID・項目の名前・単位の符号・値（文字の10進数。項目の小数の桁にそろえる。`numeric(8,2)` のまま `138.00` と返さない）を持つ。`out_of_range_confirmed`・範囲の写しは返さない（3.3）。

6.5.1 `GET /api/preinterviews/{preinterviewId}/versions?patientId=&encounterId=`：版の一覧（すべての版の中身と訂正の理由）。照合（6.1）。

管理栄養士（`preinterview.record.view` を持たず `preinterview.record.height_weight.view` だけを持つ職員）には、6.5・6.5.1 も 6.8 と同じ絞り込みを掛ける（6.8 の「管理栄養士の絞り込み」）。

閲覧の記録は、受付ごとの記録の読み（`GET /api/encounters/{id}/records`）と同じ扱いにする。

### 6.6 受付の遷移（Reception。`visit-flow.md` 5.1・6.1 に足す）

状態の順位：`accepted`（1）→ **`pre_examined`（2）** → `in_examination`（3）→ `examination_finished`（4）→ `awaiting_billing`（5）→ `settled`（6。#542）。`cancelled` は終わり。

| 契機 | 呼ぶ所 | 今の状態 → 次 | 既に先にいるとき | 取消のとき |
| --- | --- | --- | --- | --- |
| **予診を記録（新）** | Records → `PreinterviewRecordedAsync` | `accepted` → `pre_examined` | `pre_examined` 以降：変えずに成功 | `Cancelled`（作成は手順3で先に 409） |
| 診察を始める（変える） | Reception | `accepted`・**`pre_examined`** → `in_examination` | 今のまま | 今のまま |
| 医師の記録を確定（変える） | Records → `RecordFinalizedAsync` | `accepted`・**`pre_examined`**・`in_examination` → `examination_finished` | 今のまま | 今のまま |
| 受付を取り消す（変える） | Reception | `accepted`・**`pre_examined`**・`in_examination` → `cancelled`（記録がないときだけ。6.7） | 今のまま | 今のまま |
| 送信の操作 | BillingLink | 今のまま（`examination_finished` から）。`pre_examined` からは `accepted` と同じく進めない（例外） | ― | ― |
| 会計済みにする（#542） | BillingLink | 今のまま | ― | ― |

DB：`encounter_status_change.to_status` の CHECK に `'pre_examined'`、`cause` の CHECK に `'preinterview_recorded'` を足す。`source_id` は `preinterview_recorded` では非NULL（版1の ID）とし、今の「`record_finalized`・`billing_submitted`（・`settlement_confirmed`）は非NULL、それ以外は NULL」の CHECK に入れる。`changed_by_kind` は `staff`。受付の取消で予約を「予約済み」に戻す処理（`ReturnAppointmentOnCancelAsync`）は変えない。予約が `arrived` なら受付の状態に関わらず戻し、受付の状態を見るのは予約が `fulfilled` のときだけで（`EncounterStore.cs` 245・246行）、予診済みの受付の予約は `arrived` のままだから。予診済みからの取消で予約が戻ることは PI-08 で確かめる。

状態の値を足すと、状態で分ける処理が漏れやすい。洗い出すのは、状態の符号の変換（switch）だけでなく、状態を値と比べて「診察を始める前か」「診察の後か」を決めている箇所も含む。実装の PR では、`'accepted'`・`'in_examination'`・`EncounterStatus.Accepted`・`EncounterStatus.InExamination`・`EncounterStatusCodes.Accepted`・`EncounterStatusCodes.InExamination` との比較（`==`・`!=`・`===`・`!==`・`is`・`IN (…)`）と、遷移の一覧を、`src/`・`web/src/` で grep し直してから直す（この設計の時点（main の 97255b6）で見つけたものを下に挙げる）。変換の漏れは PI-11、比較と遷移の一覧の漏れは PI-19・PI-17 と既存の画面の試験で確かめる（PI-11 は比較の漏れを見つけない）。

- 符号の変換（`RecordsEndpoints.cs`・`PrescriptionsEndpoints.cs`・`ReceiptVisitOperations.cs` の状態の符号の switch、`EncounterStore.cs`・`ReceptionDbContext.cs`）。符号の変換を Reception の1か所（公開の静的メソッド）にまとめ、他のモジュールの switch を消すのがよい。
- FHIR の Encounter の状態（`FhirConversion.cs`）：`pre_examined` → `arrived`（来院済み・診察前。`triaged` は重症度の評価を意味するので使わない。16節の4）。
- 画面の変換：`web/src/reception/api.ts`（型と符号の確かめ）、`web/src/records/api.ts`（40行の符号の確かめ）、`web/src/billing/receiptVisitsApi.ts`（104行の状態の一覧）。
- 比較（「診察を始める前」「診察の後」の判定。`pre_examined` は `accepted` と同じ「診察を始める前」の側に入れる）：
  - `web/src/records/ExamScreen.tsx` 743行 `const started = encounter.status !== 'accepted'` と 460行（`accepted` のときだけ［診察を始める］にフォーカス）。直さないと、予診済みの受付を医師が開いたとき「診察を始めた」と判断され、［診察を始める］が出ないまま4欄が書け、受付は「予診済み」のまま残る（ADR-0043 の根拠5が画面で崩れる）。
  - `src/Modules/Zero.Modules.Reception/ReceptionEndpoints.cs` 506行 `if (status == EncounterStatus.Accepted)`（診察の開始で `in_examination` へ進める条件）。`pre_examined` も進める。
  - `web/src/billing/format.ts` 73行（`late` の判定。直さないと `pre_examined` が「診察の後」に入る）・81行、`web/src/reception/format.ts` 106・109行（`=== 'accepted' || === 'in_examination'`）。
  - `web/src/prescriptions/PrescriptionPanel.tsx` 461行（`=== 'in_examination'` のときだけ始めた扱い。`pre_examined` は始める前のままで正しいが、試験で当てる）。
- 取り込みで許す遷移の一覧：`src/Modules/Zero.Modules.Reception/ReceptionPortability.cs` 213〜227行の `Transitions`。`(accepted → pre_examined, preinterview_recorded)`、`(pre_examined → in_examination, examination_started)`、`(pre_examined → examination_finished, record_finalized)`、`(pre_examined → cancelled, cancelled)` を足す。直さないと、「予診済み」を一度でも通った医療機関を書き出しても取り込めない。あわせて `tenant-export.md` 3.3 の (B) の Reception の行（決まった遷移の一覧と、遷移を行った職員）を直す（14節）。
- #542（会計済み）と同じ時期に Reception の状態に触る。後から入る方が、もう一方の値を表と試験に足す。

### 6.7 受付の取消・記録の有無との関係

- `IEncounterRecordPresence`（Records の実装）は、取消していない予診が1件でもあれば true を返す。予診のある受付は取り消せず（409 `encounter-has-records`）、予診を取消してから受付を取り消す。別の患者の受付に予診を記録した場合の後始末は「予診を取消 → 受付を取消」の順になる。
- `IEncounterRecordStateSource`（受付一覧の「記録はすべて取消」の印。`EncounterRecordState.AllVoided`）には、予診を数えない。印の「記録」は医師の記録のまま（`record-corrections.md` 3.1）。理由：印は、医師の記録をすべて取消した受付（来院していない患者の受付など）に医事職員が気づいて取り消すきっかけ（H1）である。生きている予診を `HasLiveRecord` に数えると、別の患者の受付 E に看護師が予診を記録し、医師が E の記録をすべて取消した場面で、E に印が出なくなる。E は `examination_finished` のまま普通の表示で残り、誰も気づかず、P1 の測定値が P1' の時系列と引用の候補に残り続ける。数えなければ印が出て、医事職員が受付を取り消そうとし、次の 409 で予診が残っていると分かる。
- 受付の取消の 409 `encounter-has-records` で、何が残っているかを示す。本文に `remainingRecordKinds`（`clinical_record`・`preinterview`・`prescription`・`disease` のうち、生きているものがある種類。#1126 の実装から、栄養指導の記録は `clinical_record` に含めず `nutrition_record`。`nutrition-records.md` 7.7）を入れる。形：`IEncounterRecordPresence` に種類の符号を返すプロパティ `RecordKind` を足し、Records は予診の分を医師の記録とは別の実装として登録する（Orders の処方・病名が既に別の実装なのと同じ）。Reception は、true を返した実装の種類を集めて本文に入れる。医事職員は予診を読めない（REQ-701）ので、画面は中身でなく「予診が残っています。予診を記録した職員に取消を頼んでください」と出す（文言は画面の節）。これは Reception の公開の型の変更で、実装の PR で Reception と Orders の実装も直す。BillingLink が受付の取消を呼んで返す 409（`CorrectionOperations.cs` の `encounter-has-records`）は、このチケットでは今の本文のままにする（送った後の受付の取消は、医師の記録の取消から始まる別の流れで、予診が残る場面は同じ 409 で止まるので安全側）。
- 記録の取消の応答の `encounterRecordsAllVoided`（`RecordCorrectionsEndpoints.cs` 124・376行。`record-corrections.md` では医師の記録についての値）も、予診を数えない。上の印と同じ部品（`RecordStore` の医師の記録の数え方）を使い、予診の実装を別にするので変わらない。
- 予診は会計連携に何も送らず、`IEncounterRecordFacts`（送った後に変わった印）にも数えない。

### 6.8 時系列（REQ-302。`record-history.md` 3節の形）

- 項目の種類 `preinterview`。Records の中の `IPatientTimelineSource` の実装として足す（`ItemTypes = { preinterview: nurse }`。実際の行の職種は `recorded_profession` で、職種の絞り込みは口の中で行の職種に当てる）。
- 行：`patientId`、`preinterviewId`、`versionId`、`versionNumber`、`encounterId`、`recordType = preinterview`、`profession`、`author`（記録した職員）、`clinicalAt` ＝ 今の版の `measured_at`、`recordedAt`、測定値（項目の名前・単位・値）、聞き取り、取消の有無。期間の絞り込みは `measured_at` で当てる。取消した予診は、既定では出さず、`includeVoided=true` のとき印つきで出す（`record-history.md` 4節の記録と同じ）。
- 読める職員：`preinterview.record.view` を持つ職員（医師・看護師）はすべて。管理栄養士は次の「管理栄養士の絞り込み」で読む（読みの権限を時系列の側で広げない）。
- 時系列の行の `withheld` と `omittedItemTypes`：管理栄養士の応答には、絞り込みに合うときいつも `omittedItemTypes` に `preinterview` を入れる（`record-history.md` 3節の形。中身・件数は返さない）。画面は「予診の一部（身長・体重のほか）は、あなたの職種ではこの一覧に出ません」と出し、「ない」と読ませない。今の集める側（`RecordHistoryEndpoint.cs` 241〜246行）は `CanReadAsync` が false の口の種類だけを `omittedItemTypes` に足すので、管理栄養士（`CanReadAsync` は true）では足されない。そこで `IPatientTimelineSource` に「一部を除いて返した種類」を返すメソッド（例：`PartiallyOmittedItemTypesAsync`。既定の実装は空を返し、既存の口は変えない）を足し、集める側がそれも `omittedItemTypes` に足す。職種の絞り込みは、`ItemTypes = { preinterview: nurse }` の宣言でなく、口の中で行の `recorded_profession` に当てる（管理栄養士が記録した予診を `profession=dietitian` で絞れるようにする）。どちらも Records の中の型の変更で、モジュールの境界は変わらない。

管理栄養士の絞り込み（`preinterview.record.view` を持たず `preinterview.record.height_weight.view` だけを持つ職員。予診を返すすべての読みに掛ける：受付ごとの読み（6.5）、版の一覧（6.5.1）、時系列（6.8）。今後予診を返す読みを足すときも同じ）：

- 返すのは、身長・体重の標準の項目（8節）の測定値と、予診・版の識別子・版の番号・測った日時・記録した日時・記録した職員と職種・取消の有無だけ。
- 返さない欄：聞き取り（`interview`）、身長・体重以外の測定値（独自の「体重」の項目を含む）、訂正の理由（`correctionReason`）、取消の理由（`voidReason`）。欄ごと応答から外し（空の値で返さない）、予診・版の行に `withheld = true` を付ける。
- 身長・体重の測定値を1つも持たない予診は出さない：受付ごとの読みと時系列では行を出さない（`withheld` の行も出さない）。版の一覧では、どの版にも身長・体重の測定値がない予診は 404（存在しないときと同じ本文）。版の一覧で、ある版に身長・体重がなければ、その版は番号・日時・職員と `withheld = true` だけで返す（前の版にだけあった血圧などを返さない）。【推測】管理栄養士に要るのは身長・体重の経過で、ほかの予診の有無まで知らせる必要は薄い。
- 試験は PI-12 で、3つの読みのそれぞれについて応答の欄を確かめる（PI-05 と同じ形）。

- 医事職員は時系列を読めない（今の `record.history.read` の行のまま）。

### 6.9 M3-06（O欄への引用）が使う読み（Records の中）

`internal` の読み `PreinterviewReader.ListQuotableAsync(PatientId, ct)`：その患者の、取消していない予診の今の版の測定値を、測定値の ID・版の ID・予診の ID・患者 ID・項目の名前・単位・値・測った日時・記録した職員とともに返す。訂正で置き換えられた版の測定値・取消した予診の測定値は返さない。M3-06 は、引用として送られた測定値の ID を、この読みと同じ条件（今の版・取消なし・**下書きの患者と同じ患者**）で照らし、外れれば拒む。引用は文に写さず、出所の参照と値の写しを持つ引用の行にした（#535。`record-quotations.md` 3.1、ADR-0052）（このメモは測定値の ID が版ごとに変わる（訂正で新しい行になる）ことだけを約束する）。

## 7. API

すべて `/api` の下。JSON の値の決まりは既存のとおり（識別子は GUID の文字、時刻は ISO 8601 のオフセットつき）。測定値の `value` は、要求では JSON の数値（`decimal` として読み、指数表記・文字は 400）、応答では文字の10進数（`"58.4"`。浮動小数の誤差を画面に持ち込まない）。

### 7.1 測定の項目

| 口 | 権限 | 中身 |
| --- | --- | --- |
| `GET /measurement-items?includeInactive=` | `preinterview.record.height_weight.view` か `settings.read` | 項目の一覧（ID・符号・標準の種類・名前・単位・桁・範囲・順・有効・`revision`。`settings.read` を持つ職員には、最後の変更 `lastChange` も返す。17.5）。既定は有効な項目だけ。範囲は入力の画面が先に注意を出すために返す（判定はサーバーの 6.2 の6） |
| `POST /admin/measurement-items` | `settings.update`（管理者） | 本文 `{requestId, code, name, standardKind?, unit, decimalPlaces, displayOrder, rangeLow?, rangeHigh?}`。標準の種類なら単位・桁・名前は 5.2 の表のとおりでなければ 400。同じに見える名前は 409 `measurement-item-name-exists`（17.4） |
| `POST /admin/measurement-items/standard` | `settings.update` | 有効な標準の項目がない種類だけを、範囲なしで足す（新しい医療機関の準備。何度呼んでも同じ） |
| `PUT /admin/measurement-items/{id}` | `settings.update` | 本文 `{name, displayOrder, active, rangeLow, rangeHigh, expectedRevision}`。単位・桁・符号・種類は受けない（送られたら 400 `measurement-item-immutable-field`）。`name` は今の名前と同じ文字だけを受け、違えば同じ 400（17.2）。使わない項目を「使う」に戻すときは、同じに見える名前なら 409 `measurement-item-name-exists`（17.4）。`revision` が違えば 409 `measurement-item-revision-conflict` |

項目の作成・変更は `measurement_item_change` の行と監査 `measurement_item.changed`（対象はその行）を同じトランザクションに積む。

### 7.2 予診

| 口 | 権限（入口） | 本文・応答 |
| --- | --- | --- |
| `POST /encounters/{encounterId}/preinterviews` | `preinterview.record` か `preinterview.record.height_weight`（手順4で要る方を確かめる） | `{requestId, patientId, measuredAt, interview?, measurements: [{itemId, unit, value, confirmOutOfRange}]}` → 201 `{preinterviewId, versionId, versionNumber, encounterStatus}`。422 `out-of-range-unconfirmed` は `{outOfRange: [{itemId, value, rangeLow, rangeHigh}]}` |
| `GET /encounters/{encounterId}/preinterviews?patientId=` | `preinterview.record.view` か `preinterview.record.height_weight.view` | 6.5。先頭に `patientId`・`encounterId` |
| `POST /preinterviews/{preinterviewId}/corrections` | `preinterview.record` か `preinterview.record.height_weight` | `{requestId, patientId, encounterId, expectedVersionNumber, reason, measuredAt, interview?, measurements}` |
| `POST /preinterviews/{preinterviewId}/void` | `preinterview.record` か `preinterview.record.height_weight` | `{requestId, patientId, encounterId, expectedVersionNumber, reason}` |
| `GET /preinterviews/{preinterviewId}/versions?patientId=&encounterId=` | `preinterview.record.view` か `preinterview.record.height_weight.view` | 6.5.1（管理栄養士の絞り込みは 6.8） |
| `GET /record-history/{patientId}`（既存） | 既存 | `recordType = preinterview` の行が `otherItems` に加わる（6.8） |

入口は `OperationAuthorization.RequireAnyOperation` で2つの操作のどちらか（書き込みは `preinterview.record` か `preinterview.record.height_weight`、読みはそれぞれの `.view`）にし、中身で要る方を確かめる（6.2 の4。読みは 6.8 の管理栄養士の絞り込み）。こうすると入口の正しさが「`preinterview.record` を持つ職種は必ず身長・体重も持つ」という `PermissionTable` の今の形に頼らない。拒否の記録は手順の中で残す。

受付一覧（`GET /encounters`）の状態の絞り込みに `pre_examined` が加わる（看護師の「予診待ち」は `status=accepted`）。

## 8. 権限と監査

- 操作は今の `PermissionTable` の2行（`preinterview.record`：医師○・看護師○・管理栄養士×・医事職員×、`preinterview.record.height_weight`：医師○・看護師○・管理栄養士○・医事職員×）をそのまま使う。新しい行は足さない。項目の管理は `settings.update`・`settings.read`（管理者だけ）。
- 「身長・体重」は、標準の種類 `body_height`・`body_weight` の項目だけ（コードの定数）。医療機関が足した独自の項目は、名前が「体重」でも含めない（設定で管理栄養士の範囲を広げられないようにする。ADR-0014）。
- 監査（`AuditAction` に足す。患者IDは書いた行の患者。値・聞き取り・理由は入れない（REQ-704 の2）。対象の ID から辿れる）：

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `preinterview.recorded` | 予診の患者 | `preinterview_version`（版1） | 6.2 |
| `preinterview.corrected` | 同 | `preinterview_version`（新しい版） | 6.3 |
| `preinterview.voided` | 同 | `preinterview` | 6.4 |
| `reception.status_changed`（既存） | 受付の患者 | 受付 | 6.6 で遷移したとき |
| `measurement_item.changed` | なし | `measurement_item_change` | 7.1 |
| 既存の `patient.viewed`・`patient.viewed_without_appointment` | 予診の患者 | 受付・予診 | 6.5 |

- ログに患者情報・値・聞き取りを出さない（`ReceptionLog`・`RecordsLog` の形のまま、識別子と符号だけ）。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別の患者・受付の画面のまま保存・訂正・取消・読み | 409 `preinterview-context-mismatch`。何も書かない。拒否の記録 |
| 項目の単位と違う単位で送った（例：体重の項目に `cm` を付けて送る。画面の不具合や古い画面） | 400 `measurement-unit-mismatch`。換算しない。DB の外部キーも拒む |
| 負の値・数値でない値・桁が多い値 | 400 `measurement-value-invalid`。丸めない。DB の CHECK も拒む |
| 範囲の外の値を確かめずに送った | 422 `out-of-range-unconfirmed`（当たった項目と範囲つき）。何も書かない |
| 範囲の外の値を確かめて送った | 保存する（止めない）。`out_of_range_confirmed = true`。読みでは印を返さない |
| 画面を開いている間に管理者が範囲を変えた | 保存のときの範囲で判定する。新しい範囲で外なら 422（画面は新しい範囲で確かめ直す） |
| 取消の受付に予診を作る | 409 `encounter-cancelled` |
| 二度押し・結果が分からない送り直し | 同じ `requestId` で 200（同じ予診）。中身が違えば 409 `request-id-reused` |
| 2つのタブで同じ予診を訂正 | 後の方は 409 `version-not-latest` |
| 書いた職員でない職員が訂正・取消 | 403 `not-preinterview-author`。拒否の記録 |
| 管理栄養士が血圧・聞き取りを送る | 403。拒否の記録 |
| 医事職員が予診を読む・書く | 403 |
| 予診のある受付を取り消す | 409 `encounter-has-records`（`remainingRecordKinds` に `preinterview`。予診を取消してから） |
| 医師の記録をすべて取消したが、予診が残っている受付（別の患者の受付だった） | 受付一覧に「記録はすべて取消」の印が出る（予診を数えない）。医事職員が取り消そうとすると 409 で予診が残っていると分かり、記録した職員が予診を取消してから受付を取り消す（6.7） |
| 別の医療機関の受付・予診・項目 | 404（存在しないと同じ本文） |
| 項目の単位・桁を変えようとした | 400 `measurement-item-immutable-field`。DB のトリガーも拒む |
| 項目の名前を変えようとした | 400 `measurement-item-immutable-field`。DB のトリガーも拒む。何も書かない（17節） |
| 使っている項目・標準の7つと同じに見える名前の項目を足す・「使う」に戻す | 409 `measurement-item-name-exists`。何も書かない（17.4） |
| 測定の項目がない医療機関 | 予診の画面は項目なしの旨を出し、聞き取りだけを記録できる |

## 10. 医療機器プログラムの見通し

- 測定値に目標値との比較の印を付けない（REQ-106 の6、[R-SaMD] F-14）。範囲の外の確かめは入力の誤りに気づくためのもので、文言は「入力の確かめ」「範囲の外。値を確かめてから保存」に限り、「異常」「高値」としない。範囲の外を確かめて保存した値に、記録・時系列で印を付けない（読みの API が印を返さない。3.3）。
- 計算した値（BMI など）を出さない（REQ-106 の7、Q-12）。応答に計算値の欄を持たない。
- 表示は記録の内容を変えない（REQ-302 の6）。

以上により、この機能は記録と表示にとどまり、医療機器プログラムに当たる部品を含まない（ADR-0007）。

## 11. どう確かめるか

### 11.1 自動の試験（実DB。名前に `PI-xx` と受入条件を入れる）

| 番号 | 確かめること |
| --- | --- |
| PI-01 | 看護師が受付に予診を記録でき、測定値（項目・値・単位）・聞き取り・測った日時・記録した日時・記録した職員が残る（REQ-106 の4。測った日時と記録した日時が別の値で残る） |
| PI-02 | 単位の取り違え：項目と違う単位は 400 で何も書かない。DB に直接、項目と違う単位・桁の行を入れると外部キーが拒む。項目の単位・桁・符号・種類の書き換えをトリガーが拒む（REQ-106 の2） |
| PI-03 | 確かめ（a）：負の値・文字・指数表記・桁の多い値（終わりの0を含む。桁1の項目に `58.40`）・整数部7桁は 400。読みの `value` は項目の桁にそろう（桁0の脈拍は `72`、桁1の体重は `58.4`）。測定値も聞き取りもない予診は 400。DB の CHECK が負の値・桁の多い値を拒む |
| PI-04 | 確かめ（b）：範囲がない（既定）項目は、どんな大きな値でも確かめなしに保存できる。範囲がある項目で外の値は、確かめなしで 422（何も書かない）、確かめつきで保存され `out_of_range_confirmed = true`・範囲の写しが残る。範囲の中の値に確かめを付けても印は付かない。DB に、範囲の外で印なし・範囲の中で印ありの行を入れると CHECK が拒む。保存の後に範囲を変えても写しは変わらない。API の経路で保存した行の範囲の写しが、そのときの項目の範囲と同じ（範囲のある項目で写しが NULL にならない。DB はこれを守らないので、ここで確かめる） |
| PI-05 | 読みの API（受付ごと・時系列・版）が、範囲の写しと確かめの印、計算値（BMI）を返さない（REQ-106 の6・7。応答の欄の一覧で確かめる） |
| PI-06 | 【患者の照合】：P1 の受付に P1' の `patientId` で作る・訂正・取消・読むと 409 で何も書かず、拒否の記録が残る（REQ-204 の4、HZ-113 の形）。受付ごとの読みと時系列に、別の患者の予診が出ない |
| PI-07 | 予診を記録すると受付が `pre_examined` になり、遷移の行（`cause = preinterview_recorded`、`source_id` = 版1）と監査が残る。2件目の予診・`in_examination` 以降の受付では状態が変わらない。取消の受付は 409 |
| PI-08 | 「予診済み」から診察の開始・記録の確定・受付の取消（記録なし）ができ、予診済みからの取消で予約が「予約済み」に戻る。予診済みから送信は進めない。既存の受付・記録・会計連携の試験がそのまま通る（ADR-0023 の連動を壊さない） |
| PI-09 | 訂正：書いた職員だけができ、理由が要り、前の版は変わらず、今の版が新しくなる。`expectedVersionNumber` の食い違いは 409。取消した予診は訂正できない。取消は理由が要り、二度目は 409（同じ `requestId` は 200） |
| PI-10 | 予診のある受付の取消は 409 `encounter-has-records` で、本文の `remainingRecordKinds` に `preinterview` が入る。予診を取消した後は取り消せる。予診を取消しても受付の状態は `pre_examined` のまま。医師の記録をすべて取消し、生きている予診が残った `examination_finished` の受付で、受付一覧に「記録はすべて取消」の印が出る（予診を印の数えに入れない。6.7）。その受付の取消は 409 で `remainingRecordKinds = [preinterview]`。記録の取消の応答の `encounterRecordsAllVoided` は、生きている予診があっても医師の記録がすべて取消なら true |
| PI-11 | `EncounterStatus` のすべての値について、符号の変換・FHIR の状態・画面の状態の名前が定義されている（値を足して変換を忘れると落ちる）。見つけるのは変換の漏れだけで、状態を値と比べる箇所の漏れは見つけない（PI-19・PI-17・既存の画面の試験で見る。6.6） |
| PI-12 | 権限：REQ-701 の表のとおり（医師・看護師は全項目、管理栄養士は身長・体重の標準の項目だけ（独自の「体重」の項目・聞き取り・血圧は 403）、医事職員は 403、管理者は項目の管理だけ）。管理栄養士の読み（6.8 の絞り込み）：受付ごとの読み・版の一覧・時系列のそれぞれで、応答に聞き取り・身長・体重以外の測定値・訂正の理由・取消の理由の欄が出ず、`withheld = true` が付く（応答の欄の一覧で確かめる。PI-05 と同じ形）。前の版にだけ血圧があった予診の版の一覧で、その版の血圧が出ない。身長・体重のない予診は、受付ごとの読みと時系列に出ず、版の一覧は 404。時系列の `omittedItemTypes` に `preinterview` が入る。入口を通っても中身で 403 になる試みに拒否の記録が残る（権限の確かめが入力の確かめより先：管理栄養士が範囲の外の血圧を送ると 422 でなく 403） |
| PI-13 | 時系列：予診が `recordType = preinterview` で、測った日時の順に、職種（記録した職種）・書いた職員・値とともに出る。職種・種類・期間の絞り込み。訂正した予診は今の版で `versionNumber` つき。取消は既定で出ない |
| PI-14 | 通し（`web/e2e/case01.e2e.ts` の場面3）：看護師Aが受付一覧の予診待ちから P1 を開き、血圧 138/82 mmHg・脈拍 72 /分・体重 58.4 kg・聞き取りを記録すると、受付一覧で「予診済み」になり、医師Aの診察画面と P1 の時系列に、値と単位・測った日時・記録した看護師が出る（CASE-01-R3）。P1' の画面には出ない |
| PI-15 | 医療機関の分離：別の医療機関の受付・予診・項目は 404、行単位のセキュリティで読めない（REQ-703、NFR-015 の1） |
| PI-16 | 冪等：同じ `requestId` の送り直しは1件だけ、中身違いは 409。同じ受付への同時の2件の作成は、受付のロックで1件ずつ進む。同じ職員・同じ `requestId` の作成を別々の受付に同時に送ると、片方は 201、もう片方は 409 `request-id-reused`（500 にならない） |
| PI-17 | 書き出し・取り込み（14節）：6つの表と、`pre_examined` を通った受付（予診済み → 診察中 → 診察終了、予診済み → 診察終了、予診済み → 取消（予診を取消した後））の遷移が往復し、元と比べて同じになる。細工した書き出しを、何も書かずに拒む（件数とハッシュ値を書き直して目録の確かめを通した上で試す）：(pi-a) `preinterview` の `patientId` を、同じ医療機関の別の患者にした（版・測定値・取消の `patientId` もそろえて書き換え、DB の外部キーを通す。受付は元の患者のまま）、(pi-b) 版の `measuredAt` を、受付の診療日と別の日にした、(pi-c) 予診の `createdBy`・版の `recordedBy`・取消の `voidedBy` を、書き出しにない職員にした、(pi-d) 版の `recordedBy` を、`recordedAt` の時点で予診を記録できる職種を持たない職員（受付の職種だけ）にした、(pi-e) 版の `recordedProfession` を、時点の職種と矛盾する値にした（看護師の職種を持つ職員の版を `dietitian` に）、(pi-f) 遷移 `preinterview_recorded` の `sourceId` を、書き出しにない UUID・別の受付の予診の版1・同じ予診の版2にした、(pi-g) 遷移 `preinterview_recorded` の `changedBy` を、版1の `recordedBy` と別の職員にした |
| PI-18 | 項目の管理：管理者だけが作る・変える。標準の種類の単位・桁の組が違えば 400。同じ標準の種類の有効な項目は1つ。変更の履歴と監査が残る。`revision` の食い違いは 409 |
| PI-19 | 状態の比較（6.6）：診察画面で `pre_examined` の受付を開くと［診察を始める］が出てフォーカスが置かれ、押すまで4欄は読むだけで、押すと受付が `in_examination` になる（`POST` の診察の開始が `pre_examined` から進める）。処方の面は始める前の扱い。会計の表示（`billing/format.ts`・`reception/format.ts`）で `pre_examined` が「診察の前」の側に入る（`late` にならない） |

PI-20〜PI-26（項目の名前。#1244）は 17.6。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空データでアプリを起動し、看護師で CASE-01 の場面3をなぞる。受付一覧の状態が「予診済み」に変わること、医師の診察画面と時系列に値が出ることを、ブラウザで見る（1366×768 と 1920×1080）。
- 管理者の API で体温に範囲（V-04 の例：34.0〜42.0）を入れ、「365」を送って 422 になり、確かめて送ると保存され、時系列に印が出ないことを見る。
- psql で `zero_app` として、項目と違う単位・範囲の外で印なしの行の INSERT と、項目の単位の UPDATE が拒まれることを見る。
- 予診のある受付の取消が止まり、予診を取消した後に取り消せることを API で見る。
- ログに値・聞き取り・氏名が出ていないことを、上の操作のログで見る。

## 12. ほかの文書との関係（この PR で直すもの・実装の PR で直すもの）

1. `tenant-settings.md` 7.3 の注（範囲を「受付モジュール」の項目の表に持つ、単位を変えたら範囲を NULL に戻す）は、この設計メモの 5.2（Records に置く、単位は変えず項目を作り直す）に置き換える。この PR で注に参照を足す。
2. 差の一覧（NFR-013、`tenant-settings.md` 5.4 の `ISecurityReviewContributor`）はまだ作られていない。作るチケットで、Records が範囲（区分 `ClinicalRule`）を項目の ID で載せる実装を足す。このチケットは、載せるのに要る変更の履歴（`measurement_item_change`）と監査だけを作る。
3. `visit-flow.md` 5.1 の状態の表・6.1 の遷移の表に、6.6 の行を実装の PR で足す（`billing-link-m3.md` 14.3 が `settled` を足したのと同じ形）。
4. `record-history.md` 3節に予診の行（6.8）を実装の PR で足す。
5. `hazards.md` に HZ-5xx（番号は実装の PR で振る。`lab-orders-and-nutrition-requests.md` 15節の7と重ならないようにする）：「別の患者の受付に予診を記録する」→ 6.1・PI-06・PI-14、「単位を取り違えて記録する（g と kg、℃ と ℉）」→ 5.4・PI-02、「桁を誤った値が確かめなしに記録され、医師が読む」→ 6.2 の6・PI-04（範囲は既定で使わないので、医療機関が範囲を設定するまで（b）は働かない。残る危険として書く）、「範囲の外を確かめた値に異常の印が付き、医療機器プログラムに近づく」→ 3.3・PI-05、「訂正・取消した値が時系列・引用の候補に出続ける」→ 6.8・6.9・PI-09・PI-13、「状態の値を足して、状態で分ける処理が漏れる」→ 6.6・PI-08・PI-11（変換）・PI-19（比較）・PI-17（取り込みの遷移の一覧）、「取り込みで、予診が別の患者・別の日・別の職員に結び付く」→ 14節・PI-17、「血圧の上と下を取り違えて記録する」→ 残る危険（16節の2。今は確かめを作らない）、「予診を引用して確定した医師の記録が、その後の予診の訂正・取消で古い値のまま残る」→ M3-06（#535）に申し送る。
6. `docs/requirements/case-measurements.md` の CASE-01-R3 の行を、実装の PR で「作った」にする。

## 13. 検査の指示（#532・ADR-0042）との整合

- 照合の符号と形（6.1）は `lab-orders-and-nutrition-requests.md` 6.1 と同じ（409、何も書かない、拒否の記録）。
- #532 は「`examination_finished`・`awaiting_billing` は 409 `encounter-examination-finished`」を状態の明示の一覧で判定する。`pre_examined` は「診察を終える前」なので、検査の指示を作れる側に入る（#532 の実装が `accepted`・`in_examination` だけを許す書き方なら、`pre_examined` を足す必要がある。後から入る方が直す）。
- 看護師の画面（`lab-orders-and-nutrition-requests.md` 7.4「本日の検査」）と予診の画面は、どちらも看護師が受付一覧から患者を開いて使う。画面の節（15節）で、同じ患者の面として並べるかを `ux-designer` が決める。API は別のまま（モジュールが別）。
- `IEncounterOrderStateSource`（前回の受診日）と「本日の検査あり」は、受付の状態を見ないので、`pre_examined` を足しても変わらない。

## 14. 書き出し・取り込み（`tenant-export.md` に実装の PR で足す）

実装（PR #593）：書き出しの形の版10で範囲に入れた。形と符号は `tenant-export.md` 18節。下の表の案の符号 `records.encounter_patient_mismatch` は、既存の記録と同じ `reference.patient_mismatch` にした。表にない確かめとして、版の書き手が予診の作成者と同じこと、版が空でないこと、取消の後に版がないこと、取り消した受付に生きている予診がないことも足した。

- 範囲に入れる：`measurement_item`・`measurement_item_change`・`preinterview`・`preinterview_version`・`preinterview_measurement`・`preinterview_voiding`（Records の節の項目の種類に足す）。受付の遷移の行は既存の `StatusChange` のまま（`pre_examined`・`preinterview_recorded` の値が入る）。書き出しの形の版を1つ上げる。
- 取り込みで確かめること（`tenant-export.md` 3.3 の (A)・(B) の形。実装の PR で同 3.3 の表に行を足す）。どれかに反したら、取り込み全体を取り消す。通常の書き込みではアプリが受付・職員から決めるので食い違わないが、取り込みではファイルに別々に書かれ、スキーマをまたぐ外部キーがないため：

| 確かめること | 確かめる所 | 拒む符号（案） |
| --- | --- | --- |
| `preinterview` の (`encounterId`, `patientId`) の受付が実在し、その受付の患者が `patientId` と同じ（`records.clinical_record` と同じ） | Records が `IPortableEncounterCheck` で | `records.encounter_patient_mismatch`（既存の記録の符号と同じ） |
| 版の `measuredAt` の日付（Asia/Tokyo）が、受付の診療日と同じ（6.2 の5） | Records が `IPortableEncounterCheck` の診療日で | `records.preinterview_measured_at_outside_service_date` |
| 予診の `createdBy`、版の `recordedBy`、取消の `voidedBy` が書き出しの職員として実在する | Records が `IPortableStaffCheck` で | 既存の職員の実在の符号 |
| 版の `recordedBy` が `recordedAt` の時点で、版の中身に要る操作（`preinterview.record`、身長・体重だけなら `preinterview.record.height_weight`）を持ち、`recordedProfession` が時点の職種から 5.3 の規則で決まる値と同じ（時計のずれの幅の間に持っていた職種の組を1つずつ見て、要る操作を許し、その値になる組があればよい。#1634、`tenant-import-retry.md` 7.2節）。取消の `voidedBy` が予診の `createdBy` と同じ（6.4） | Records が `IPortableStaffCheck` の時点の職種で | `role.not_held_at_time`、`records.preinterview_profession_mismatch`、`records.preinterview_voided_by_not_author` |
| 遷移 `preinterview_recorded` の `sourceId` が、同じ受付の予診の版1の ID で、`changedBy` がその版の `recordedBy` と同じ（`billing_submitted` の (w) と同じ形。Reception は職員の実在だけを確かめ、Records が確かめる） | Records が、Reception の足す口（`IPortableEncounterCheck` に `preinterview_recorded` の遷移を `(encounterId, sourceId, changedBy)` で返すもの。`GetBillingSubmittedSourcesAsync` と同じ形）で | `records.status_source_mismatch`、`records.status_changed_by_mismatch` |
| 遷移の並び：`accepted → pre_examined` と `pre_examined` からの遷移を、許す遷移の一覧に足す（6.6） | Reception（`ReceptionPortability.Transitions`） | 既存の `reception.transition_not_allowed` |

逆向き（予診はあるのに受付が `accepted` のまま）は確かめない。通常の書き込みで、予診の作成と遷移は同じトランザクションで書くが、`pre_examined` 以降の受付に後から記録した予診では遷移を作らない（6.6）ので、予診の有無から遷移の有無を決められないため。
- 将来：FHIR / JP Core への変換（JP Core のバイタルサインの Observation）は、標準の種類から LOINC の符号を決めて `fhir-interchange.md` に足すチケットで行う。独自の項目は LOINC を持たないので、ZERO の独自のコード体系で出す。

## 15. 画面と操作の流れ

（作ってある部分の範囲。受付一覧の「予診待ち」から患者を開く流れ（開いている患者の切り替えの共通の仕組み。#224、HZ-007）、予診の入力の面（項目ごとの数値の欄と、その横に固定で出す単位。単位は選ばせない）、測った日時（既定は今、直せる）、範囲の外の確かめ（422 の応答から「範囲の外。値を確かめてから保存」）、聞き取り、訂正・取消（理由）、診察画面の予診の面、時系列の予診の行、管理者の項目の画面。このうち訂正・取消と管理者の項目の画面は、15.1〜15.13 で設計した。）

画面の節に必ず入れること（API はこれらを区別できる形にしてある）：

- 範囲の外の確かめの文言は「入力の確かめ」に限り、「異常」「高値」と書かず、保存した後の表示に印を付けない（10節）。
- 単位は欄の横に文字で出し、選ばせない（項目ごとに1つ。7.1 の `unit`）。
- 管理栄養士の画面では身長・体重だけを出し、ほかを「ない」と読ませない（6.8 の `withheld`）。
- 測った日時と記録した日時を見分けられるように出す（REQ-106 の4）。
- 単位の表示名（`Cel` → ℃、`mm[Hg]` → mmHg、`/min` → 回/分 など）を1か所で決め、`MeasurementUnit` のすべての値に表示名があることを PI-11 と同じ形で試験する（生の UCUM の符号を出さない）。
- 予診の画面には、段L5「本日の検査」の下・予診の入力の上に、読むだけの病名の段D6 を置く（`diseases-ui.md` 14.1・14.6・14.7。#848。REQ-407 の6・8）。予診の画面の積み方・面を変えるときは、段D6 の置き場（14.1）と、6件の病名で予診の入力の最初の欄が 1366×660 で見えるか（DC-V6）も一緒に照らす。

この節の 15.1〜15.13 は、残っていた2つの画面（#531 の残り）の設計である。**予診の訂正・取消の画面**（書いた職員）と、**測定の項目の設定の画面**（管理者。記号 MS）。予診の入力の面・受付一覧からの入口・診察画面の予診の面は、上の「必ず入れること」に沿って既に作ってあり、15.1〜15.13 では変えない（管理栄養士が画面P に入る入口と、そのときの入力の面だけは、15.2 の最後で足した。入力の面の記録のボタン・知らせ・フォーカスは、#1362 で 15.14 の形に変えた）。API と規則（5〜9節）も変えない。画面から見て足りないものは 15.10 に書いた。

### 15.1 位置づけと見本

| 画面・窓 | 体験の設計での場所 | だれが | 頻度の見込み |
| --- | --- | --- | --- |
| 予診の訂正・取消・版の窓 | 画面P（F-看護-1 の続き）と、過去の記録 H | 予診を記録した看護師・医師・管理栄養士 | 1日に数回【推測】（打ち間違いに、記録した直後か、医師に言われて気づく） |
| 測定の項目の設定 MS | 業務の組の、設定の画面の最後（問診の項目の設定 QS の下）。F-管理-5 | 管理者 | 開業の準備のときと、年に数回【推測】 |

見本は `design/mocks/` の `pi-*.html`（値・氏名・範囲はすべて架空。1366×768 と 1920×1080 で撮って見た）。

| 見本 | 場面 |
| --- | --- |
| `pi-list.html` | 画面P：訂正した直後。取消した予診・自分の予診・別の職員の予診が並ぶ |
| `pi-correct.html` | 訂正の窓：体重の打ち間違い（584.0 → 58.4）を直しているところ |
| `pi-void.html` | 取消の窓：開いた直後（理由が空）。本日の受付 |
| `pi-void-past.html` | 取消の窓：過去の記録から、前の日の受付の予診を取消する |
| `pi-states.html` | 訂正・取消・版の窓の状態（15.5・15.6） |
| `pi-items.html` | MS：開いた直後 |
| `pi-items-range.html` | MS：標準の項目の範囲を変える |
| `pi-items-inactive.html` | MS：医療機関の項目の範囲を消し、「使わない」にする（知らせが最も長い） |
| `pi-items-states.html` | MS：標準の項目がない・読み込めない・注意・入力の誤り（15.9） |

### 15.2 入口：どこから訂正・取消するか

予診の札（画面P の並びの1件）を次の形にする。

- 1行目：「予診（測った日時 …）」、状態（「訂正あり（第N版）」「取消」）、右の端に［訂正する］と［取消にする］。［取消にする］は重い操作の形にし、［訂正する］との間を空ける（UI-2-6）。
- 値、聞き取り。
- 最後の行：記録した日時・記録した職員と、［古い版を見る］（第2版以降のときと、取消した予診のとき）。

**操作のための行を足さない**。並びの下に入力の欄があり、札が高くなると最初の欄が画面の外へ出る（段D6 と合わせた余りは `diseases-ui.md` 14節の DC-V6 で測る）。

| 場所 | ［古い版を見る］ | ［訂正する］［取消にする］ |
| --- | --- | --- |
| 画面P | 出す | 出す（下の条件） |
| 過去の記録 H の予診の行 | 出す | 出す（下の条件） |
| 診察画面 X の「本日と前回」 | 出す（最後の行） | **出さない** |
| 診察画面 X の［元の予診］の窓 | 出さない（この窓は、もとから全部の版を並べている） | **出さない** |

- 出す条件（表示の補助。許可はサーバー。ADR-0005）：記録した職員が自分（`recordedBy.staffId` とログイン中の職員）で、取消していなくて、予診を記録する権限がある。
- ほかの職員の予診には、最後の行に「訂正・取消は、記録した職員だけができます。」と出す（ボタンがない理由が分からないと、誰に頼めばよいか分からない）。記録する権限のない職種には出さない。
- X に置かない理由：X は SOAP を書く画面で、参照の面は狭い。予診の訂正は看護師の仕事で、医師が自分の記録した予診を直すときは、過去の記録か、受付一覧の［予診を開く］から直せる（一度画面P を開いた後は、列の「本日の受付」の［予診］からも移れる。診察画面を開いただけでは、列に［予診］は出ない）。
- H に置く理由：受付一覧は本日の受付だけを出すので、**前の日の予診は画面P を開く道がない**。追記が H から書ける先例（`record-corrections.md`）に合わせる。H では行の `patientId`・`encounterId`・`preinterviewId`・版の番号を窓に渡し、同じ部品の窓を使う。
- 狭くて1行目に入らないときは、［訂正する］と［取消にする］を組のまま次の行へ送る（片方だけを送らない。片方だけだと、訂正の場所に取消が来る。UI-2-6）。

#### 管理栄養士が画面P に入る入口（#531。画面の設計は 2026-12-26 の `ux-designer` の答え）

身長・体重の記録は管理栄養士に認めた操作（REQ-306 の4、8節）だが、受付一覧を開けないので、入口がなかった。

- **置き場**：左の列「開いている患者」の「本日の受付」の下。［予診］［問診］の順に並べる。問診の入口（`questionnaire-intake.md` の「管理栄養士が画面Q を開く入口」）と同じ仕組みで、受付IDは栄養指導の一覧（NW1）の行のもの。患者IDと開いた回の印を一緒に持ち、どちらかが今と違えば使わない。患者を開き直す・閉じると捨てる（前に選んだ行の受付に、別の患者の値を書かない。HZ-006・HZ-131）。
- **出す条件**（表示の補助。許可はサーバー）：予診を記録する権限（身長・体重だけでもよい）があり、NW1 の行から開いた患者に本日の受付があること。本日の受付がない行、患者を探す・予約一覧から開いたときは、見出しも［予診］も出さない。
- 開くまで予診を読まない（読むと閲覧の記録が残る）。受付の読みは管理栄養士には 403 なので呼ばず、受付の時刻を出さない。
- 受付一覧の［予診を開く］は変えない（身長・体重だけの職員には出さない）。医事職員と管理栄養士を兼ねる職員で、Enter の行き先が会計連携から予診に変わるのを避ける。

**身長・体重だけの職員が見る画面P**（全部を記録できる職種を兼ねていれば、今までの画面のまま）

| 場所 | 中身 |
| --- | --- |
| 入力の欄 | 標準の項目の身長・体重（標準の種類で選ぶ。名前が「体重」の医療機関の項目は含めない）と、測った日時だけ。聞き取り・テンプレートは出さない（送ると 403 になる） |
| 欄の下 | 「身長・体重のほかの値と聞き取りは、この画面では扱いません。」 |
| 予診が0件 | 「この受付に、身長・体重の記録はまだありません。」 |
| 身長・体重の項目がどちらも使えない | 「身長・体重の項目が設定されていません。管理者に設定を頼んでください。」。測った日時とボタンも出さない（押しても必ず断られる） |
| 何も入れずに記録した | 「身長か体重を入れてください。」 |
| 戻るボタン | 受付一覧の権限がなければ［栄養指導の一覧に戻る］。「開き直してください」の文も、同じ条件で「栄養指導の一覧から」にする |

測定の項目を読めなかったときは、どの職種でも「測定の項目を読み込めませんでした。」と［もう一度読み込む］を出す（前は、読めないときも「設定されていません」と出ていた。UI-6-10）。

### 15.3 訂正の窓「予診を訂正する」

中身は上から次の順。内容の区画だけがスクロールし、ほかは留める（`visual-design.md` VD-5-7）。

1. 見出し「予診を訂正する」、対象の患者（共通の `DialogPatient`）
2. 「2026/12/12 の受付の予診　第1版（記録：架空 看子 10:04）」
3. 「訂正後の内容を第2版として記録します。第1版は「訂正済み」として残ります。別の患者の予診だったときは、訂正でなく［取消にする］を使ってください。」。409 で今の版に替えた後（15.6）は、「別の患者の…」の文だけにする（知らせが3行になるので、高さ 660 で表の行を2行残すため。版の番号は、2 の行と表の見出しに出ている）
4. 表：項目／今の版（第N版）／訂正後（第N+1版）。行は、測った時刻、測定の項目（設定の並び順）、聞き取り
5. 「訂正の理由（200文字まで）」。その下に、取消の窓と同じ「取り違えた相手の患者の氏名・患者IDは書かないでください（この患者の記録に残ります）。」（訂正の理由も版の窓に出る。知らせが出ている間は、表の行を残すために省く）
6. 押せない理由か、押せるときは変えた行の一覧「変更 2件：脈拍、体重」。その下に［やめる］（左）と［訂正を記録する］（右。重い操作の形）

決まり：

- **確かめの窓を別に重ねない。** この窓に、対象の患者・今の版・記録される内容の全体・理由がそろっている（UI-5-1）。下書きを持たないので（3.5）、書く場所と確かめる場所を分けると同じ内容を2回読ませることになる（UI-5-8）。
- **並びの下の入力の欄（新しい予診）を使い回さない。** 同じ欄が訂正にも新規にも使われると、訂正のつもりで2件目の予診を記録する。
- 変えた行は、左の太い線と「変更あり」。値を空にした行は「値をなくす」。今の版に値がない項目は「記録なし」（淡い文字）。
- **変えた行の一覧を、ボタンのすぐ上の留めた所に出す**（「変更 2件：脈拍、SpO2（値をなくす）」。表の順）。高さ 660 では内容の区画に2行ほどしか見えず、触るつもりのない行を変えても、押すときに「変更あり」が見えないため。押せない理由と同じ場所に、どちらか一方だけを出す（窓を高くしない）。2行に入らないときは、入る分だけ名前を出し「ほか N件」とする（件数は全部の数）。
- 単位は欄の横に文字で出し、選ばせない。
- 測った時刻は**時刻だけ**を直す（24時間制）。日付は受付の日で変えられない（6.2。日付は2の行に出ている）。触らなければ元の `measuredAt` をそのまま送る（分までの表示から作り直すと、秒が消えて「変更あり」になる）。
- 聞き取りは改行を残して両側に出す。長いときは区画の中でスクロールさせ、欄の中で切らない。
- テンプレートは出さない（訂正は書いた文を直す操作で、入れ直す操作ではない）。
- 変えたところがないときは押せない。「訂正するところがありません。」と出す（中身の同じ版でも測定値のIDが変わり、引用した医師の確定が 409 で止まるため。6.3）。理由だけの訂正もできない。
- 値も聞き取りも全部なくなるときは押せない。「内容がすべてなくなります。予診をなくすときは、［やめる］で閉じて［取消にする］を使ってください。」
- 理由が空なら押せない。「訂正の理由を入れると［訂正を記録する］を押せます。」（UI-5-7）
- 使わない項目に値があれば行を出し、欄の下に「今は使わない項目です。空にして記録すると、入れ直せません。」（値を持ち越せるのは、今の版にある項目だけ。6.3）。値のない、使わない項目は出さない。
- 開いたときのフォーカスは見出し（UI-5-4）。欄の Enter では記録しない（UI-7-5）。

**範囲の外の値（入力の確かめ）**

- 項目に範囲があり、欄を離れたときに外なら、その行に「**入力の確かめ**　720 回/分は、範囲（30〜200 回/分）の外です。」とチェック「この値を確かめた」を出す。確かめるまで押せない（「脈拍の値を確かめていません。」）。
- 触っていない行の値が今の範囲の外でも、同じ確かめを出す（範囲が後から変わることがある。サーバーは全部の値を確かめる）。
- 値を変えたらチェックを外す。`confirmOutOfRange: true` は、チェックした項目だけに付ける。全項目にまとめて付けない。
- 422 `out-of-range-unconfirmed` が返ったら、**応答の範囲**で出し直し、その項目のチェックを外す。
- 「異常」「高値」「低値」「基準値」と書かない。保存した後の表示に印を付けない（10節）。

**管理栄養士**：身長と体重の行だけを出す。聞き取りの行は出さず、表の下に「身長・体重のほかの値と聞き取りは、この画面では扱いません。」と出す（ほかの値を「ない」と読ませない）。

### 15.4 取消の窓「予診を取消にする」

1. 見出し、対象の患者、受付と版の行
2. 「次の予診を取消にします。元に戻せません。予診は「取消」の印と理由を付けて残ります。受付の状態は変わりません。」
3. 今の版の全部（測った日時、値、聞き取り）。区画の中だけがスクロールする
4. 別の患者の予診だったときの案内。**受付の日が本日か前の日かで分ける**（下の表）
5. 「取消の理由（200文字まで）」と、「取り違えた相手の患者の氏名・患者IDは書かないでください（この患者の記録に残ります）。」
6. ［やめる］と［取消にする］。理由が空なら押せず、「理由を入れると［取消にする］を押せます。」

| 受付の日 | 4 の文 |
| --- | --- |
| 本日 | 「打ち間違いは［訂正する］で直せます。**別の患者の予診だったときは、取消の後、正しい患者の本日の受付を開いて、新しく記録してください**（値は写りません）。」 |
| 前の日 | 「打ち間違いは［訂正する］で直せます。**前の日の受付には、新しく記録できません。別の患者の予診だったときも、正しい患者の本日の受付に入れないでください**（今日の値として読まれます）。残す必要があれば、医師に伝えてください。」 |

- 管理栄養士（身長・体重だけの職員）は、画面P を栄養指導の一覧の行からしか開けず（15.2）、正しい患者がその一覧にいるとは限らないので、本日の文を「打ち間違いは［訂正する］で直せます。**別の患者の予診だったときは、取消の後、正しい患者の身長・体重の記録を、看護師か医師に頼んでください**（値は写りません）。」にする。前の日の文は同じ。
- 分ける理由：画面P は受付一覧（本日だけ）からしか開けず、正しい患者の前の日の受付には記録できない。本日と同じ文を出すと、前の日の値を**本日の受付**に入れさせる。サーバーが見るのは測った日時の日付が受付の日と同じかだけなので（6.2 の5）、本日の時刻を付ければ通り、医師が古い血圧・体重を今日の値として読む（HZ-181 と同じ害）。取消は元に戻せないので、完了の知らせだけでなく、押す前に読めるようにする。
- 分け方は、受付の日と、今日の日付（医療機関の地域。Asia/Tokyo）の比べ。開いた場所（P か H か）では分けない。H から本日の受付の予診を取消すこともあり、画面P を日付をまたいで開いていることもある。日付は窓を開くときと、完了の知らせを出すときに見る。
- 「医師に伝えてください」の先：正しい患者のその日の記録が確定していれば、医師が追記で残せる（`record-addenda.md` 3.2。追記は別の日に書け、書いた日時で残る）。取消した値は、取消した予診を開けば読める（15.5）。前の日の受付に予診を記録する道は作らない（後から書いた値を、その日に測って記録したものと見分ける仕組みが要る。困る場面が分かったら別に決める）。

**高さ 660 の余りは少ない。** 見本を高さ 660・氏名15字・カナ22字・結果が分からない状態で撮ると、はじめの案（文が3行と2行、理由の欄が2行）では［取消にする］が窓の下に切れた。文を縮め、理由の欄を1行にして収めた。結果が分からない間は、押せない理由の行、理由の欄の注意（欄は読むだけなので要らない）、4 の「打ち間違いは［訂正する］で直せます。」（取消が届いていれば訂正できない）、2 の「受付の状態は変わりません。」を出さない（前の日の文では、2 を1行にしないと内容の区画が2行ちょうどになる）。文を足すときは測り直す。前の日の文は本日の文より長いので、V-PI-2 はこの文で測る。

- 別の患者の予診を、訂正で正しい値に書き換えて片付けない：訂正の窓の3に、［取消にする］を使う案内を入れた。訂正すると、別の患者の値が古い版として残り、理由も取り違えと分からない（HZ-131）。
- 正しい患者の受付を開くボタンは置かない。相手の患者を画面が推し量れず、開いている患者が知らないうちに替わる（UI-3-6）。値を写す操作も置かない（引用と同じ。HZ-180）。

### 15.5 版の窓と、取消した予診の見せ方

- ［古い版を見る］で窓「予診の版」を開く（共通の `VersionsPanel` の形。読むだけ。［閉じる］）。新しい版から並べ、版ごとに帯「第2版　最新（訂正あり）」「第1版　訂正済み（第2版に置き換え）」、値、聞き取り、**訂正の理由**、測った日時、記録した日時、記録した職員。
- 訂正の理由は `correctionReason`（6.5.1）で返るが、今の画面は読んでいない。実装で読む。管理栄養士には理由と聞き取りが返らない（`withheld`）ので、「訂正の理由と、身長・体重のほかの内容は、この画面では出しません。」と出す。
- **取消した予診は、P・X・H のどこでも既定で畳む**（`record-corrections.md` RC-5 と同じ）。見出しに「取消」、下に取消した職員・日時・理由。［取消した内容を開く］で値を出し、上に帯「取消した予診です。有効な予診ではありません。」。開いた状態は覚えない。今は取消した予診の値がそのまま見えており、別の患者の値を今日の値と読みうる（HZ-133）。
- 取消した予診しかない受付では、並びの上に注意「この受付に、有効な予診はありません（取消 N件）。」を P と X に出し続ける。管理栄養士には「身長・体重の有効な記録はありません（取消 N件）。」とする（身長・体重を含まない予診は応答に入らず、除いたことも返らない（6.8）ので、予診の有無は言い切れない。血圧だけを測り直した有効な予診がありうる）。取消しても受付は「予診済み」のままなので（6.4・6.7）、医師が「予診は済んでいる」と読む。

- **診察画面（X）の参照の面だけの並び**（#821）：(1) 有効で測定値のある予診、(2) 有効で聞き取りだけの予診、(3) 取消した予診（測定値があってもなくても）の順。同じ組の中は、測った日時の新しい順、同じなら記録した日時の新しい順。取消した予診が上にあると、有効な血圧が下へ押されて見えなくなり（V-04）、取消した札を先に読む（HZ-131・HZ-133）ため。並びの読み上げの名前は「この受付の予診（測定値のあるものが先、取消は最後）」。画面P の並びと名前は変えない。訂正・取消で札が動いても、フォーカスは 15.6 のとおりで、body に落ちない。

### 15.6 訂正・取消の後と、状態ごとの表示

**終わったとき**：窓を閉じ、並びを読み直し、並びの上に知らせを残す（数秒で消さない。UI-4-7）。フォーカスは知らせへ移す（押したボタンは、取消の後はなくなる。UI-7-6）。

| 操作・場所 | 文 |
| --- | --- |
| 訂正・P と H | 完了「予診を訂正しました（10:12）。前の版は［古い版を見る］で読めます。医師には自動で知らせません。診察が始まっているときは、医師に伝えてください。」 |
| 取消・本日の受付（P） | 完了「予診を取消しました（10:20）。別の患者の予診だったときは、正しい患者の本日の受付を開いて、新しく記録してください。**この受付は「予診待ち」に戻りません。この患者の予診がまだなら、下の欄で記録してください。**医師には自動で知らせません。診察が始まっているときは、医師に伝えてください。」 |
| 取消・本日の受付（H） | 上の文の「下の欄で」を「受付一覧から予診を開いて」にし、最後に「取消した予診は、［取消を表示］に印を付けると見られます。」（H は既定で取消を出さないので、行が消える） |
| 取消・本日の受付（管理栄養士。P と H） | 完了「予診を取消しました（10:20）。別の患者の予診だったときは、正しい患者の身長・体重の記録を、看護師か医師に頼んでください。**この患者の身長・体重がまだなら、その記録も頼んでください。**医師には自動で知らせません。…」（「予診待ち」には触れない。受付一覧を開けない）。P では太字の文を「**この患者の身長・体重がまだなら、下の欄で記録してください。**」にする（自分で記録できるため） |
| 取消・前の日の受付 | 完了「予診を取消しました（10:20）。**別の患者の予診だったときも、値を正しい患者の本日の受付に入れないでください。残す必要があれば、医師に伝えてください。**医師には自動で知らせません。この予診を引用した記録があるときは、医師に伝えてください。取消した予診は、［取消を表示］に印を付けると見られます。」（最後の文は H のときだけ。画面P を日付をまたいで開いていたときは出さない。P に［取消を表示］はなく、取消した予診は並びに残る） |

- 前の日の受付の訂正では「診察が始まっているときは、」を「この予診を引用した記録があるときは、」にする。
- 「予診待ち」に戻らないと書く理由：別の患者 P1 の予診を P1' の受付から取消しても、P1' の受付は「予診済み」のままで（6.4）、看護師の「予診待ち」に出ない。知らせが正しい患者のほうへだけ送り出すと、P1' の予診が抜ける。受付の状態がまだ「受付済み」のとき（管理栄養士の身長・体重だけの予診。6.6）は「予診待ち」に残っているので、「この受付は「予診待ち」に戻りません。」を出さない。受付の状態を読めないときは、どちらとも言い切らず「この受付が「予診待ち」に残っているかは、受付一覧で確かめてください。」にする。
- 完了の知らせは、読み直した今の状態と照らしてから出す（送り直しの 200 は、前の要求と同じ答えを返すだけ）。訂正の後に取消されていれば、完了でなく注意「訂正は第2版として記録されていますが、この予診は取消されています。」、さらに新しい版があれば注意「訂正は第2版として記録されています。今は第3版です。」。読み直せないときは、完了の文の最後に「今の並びを読み込めませんでした。」と［もう一度読み込む］。
- 「医師には自動で知らせません」を書く理由：X は予診を自動で読み直さず、引用した医師への知らせもない（HZ-182）。知らせが届くと思うと、口で伝えない。
- 記録した医師が自分のときも同じ文でよい（職種で文を分けると、確かめる組が増える）。

**途中の状態**（最初の失敗と、「結果が分からない」後の送り直しの失敗を分ける。送り直しでは「していません」と言い切らない）

| 状態・応答 | 画面 |
| --- | --- |
| 送っている間 | 欄と両方のボタンを押せなくし「訂正を記録しています…」「取消しています…」。Esc でも閉じない |
| 応答がない・5xx・送り直しの判定より前の断り（符号のない 400 など） | 注意「訂正を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。二重には記録しません。」欄は読むだけ。ボタンは［やめる］と［もう一度送って確かめる］。**同じ本文・同じ `requestId`** を送る。取消は「取消にできたか、…」（取消の送り直しは、理由が違っても 200 になる。6.4。だから理由の欄も読むだけにする） |
| 上の状態で［やめる］（訂正） | 閉じて並びを読み直し、注意「前の訂正が記録されたかは、下の予診の版と内容で確かめてください。対象は、訂正の前に測った日時が 2026/12/12 10:03 の予診です。」を残す（並びに予診が複数あるとき、どれを確かめるかが分からないため） |
| 同（取消） | 閉じて並びを読み直し、注意「前の取消が記録されたかは、この予診に「取消」の印が付いているかで確かめてください。」を残す。H では「［取消を表示］に印を付けて、」を頭に足す（取消が届いていれば行が消えていて、版と内容では確かめられない）。最後に「対象は、測った日時が 2026/12/12 10:03 の予診です。」 |
| 409 `version-not-latest`（訂正） | 今の版を読み直す。触っていない欄は今の値に替え、触った欄は入力を残し、左の列を今の版にする（UI-6-7）。**替えた欄の「この値を確かめた」は外す**（残ると、確かめていない範囲の外の値に `confirmOutOfRange: true` が付く。HZ-132）。変更の一覧は、替えた後の今の版と比べ直す。注意「この予診は、別の画面であなたが先に訂正しています（今は第2版）。この訂正はまだ記録していません。入力は残っています。左の「今の版」と見比べて、もう一度［訂正を記録する］を押してください。」次に送るときは新しい `requestId` |
| 同。「結果が分からない」後の送り直しで返ったとき（訂正） | 上と同じに替え、文だけを「この予診は、今は第2版です。入力は残っています。左の「今の版」を確かめ、直っていなければ、もう一度［訂正を記録する］を押してください。」にする（「まだ記録していません」と言い切らない）。画面が、番号だけを替えて送り直すことはしない |
| 同。今の版が入力と同じ内容 | 「この予診は、今は第2版です。内容は、あなたの入力と同じです。」と［閉じる］だけにする（前の送信が届いていた場合を含む） |
| 同。触った欄は今の版と同じで、ほかの欄が変わっている | 「この予診は、今は第2版です。あなたが直したところは、今の版と同じです。ほかのところは、今の版で変わっています。」と［閉じる］だけ（「内容は同じ」と言わない） |
| 409 `version-not-latest`（取消） | 中身を今の版に替え、注意「この予診は、開いた後に訂正されています（今は第2版）。まだ取消していません。内容を確かめて、もう一度［取消にする］を押してください。」。「結果が分からない」後の送り直しで返ったときは、「まだ取消していません。」を「まだ有効な予診です。」にする |
| 409 `version-not-latest` の後、同じボタンが続けて押された（2度押しの2回目。訂正・取消） | 受けない。窓・入力・知らせをそのまま残す。間を置いた1回の押しは受ける（下の「409 の後の2度押し」） |
| 409 `version-not-latest` の後、記録せずに閉じた（今の版を読めない段も含む） | 並びを読み直し、札を今の版にする（古い値を残すと、看護師が読み、次の操作もまた 409 になる）。完了の知らせは出さず、フォーカスは押したボタンに残す。取消されていれば「この予診は、すでに取消されています。」。並びも読めなければ、注意「この予診は、別の画面で先に訂正されています。今の並びを読み込めませんでした。」と［もう一度読み込む］ |
| 409 `preinterview-voided` | 読むだけにし、注意「この予診は、すでに取消されています。」と［閉じる］。閉じたら並びを読み直す |
| 409 `preinterview-context-mismatch` | 読むだけにし、エラー「この画面は、開いている患者・受付と合いません。記録していません。受付一覧から開き直してください。」（RC-8 と同じ。受付一覧を開けない管理栄養士では「栄養指導の一覧から」。15.2）。送り直しの操作は置かない。「結果が分からない」後の送り直しでは「記録していません。」を出さず、確かめ方（上の［やめる］の注意と同じ文）を出す（照合は `requestId` の判定より前なので、前の要求が届いていたかは分からない。403 の2つも同じ） |
| 409 `request-id-reused` | 並びを読み直し、［やめる］のときの注意（訂正と取消で別の文）で終える |
| 403 `not-preinterview-author` | エラー「訂正・取消は、記録した職員だけができます。」 |
| 403（そのほか） | まずセッションを問い直す（UI-6-6）。ロックでなければ「この予診を訂正する権限がありません。」。管理栄養士が、身長・体重のほかの内容を含む予診を直そうとしたときもここに来る |
| 400 `measured-at-in-future`・`measured-at-outside-service-date` | 測った時刻の欄の下「今より後の時刻は入れられません。」「受付の日（2026/12/12）の時刻を入れてください。」 |
| 400 `measurement-*`（`itemId` つき） | その行の下に、新規の入力と同じ文。`itemId` の行がなければ窓の上に項目の名前つきで出す |
| 422 `out-of-range-unconfirmed` | 15.3 の入力の確かめ |
| 今の版・項目を読めない | 窓を開いたまま「予診を読み込めませんでした。」と［もう一度読み込む］。欄は出さない（古い値を直させない） |
| 403 `access-reason-required`（版の窓） | 既にある「開く理由」の流れに渡す |
| 入力があって［やめる］・Esc | 窓の中に、注意「記録していない訂正があります。入力を捨てて閉じますか。」［閉じずに戻る］［入力を捨てて閉じる］。最初のフォーカスは［閉じずに戻る］。［やめる］と同じ場所に［入力を捨てて閉じる］を置かない（2度押しで捨てる） |
| 入力があって患者を切り替える・画面を移る | 窓が開いている間は、後ろの画面を操作できない（F2 も効かない）。閉じてから移る |
| ロック・セッションの失効 | 窓ごと消え、入力は残らない（下書きを持たない。3.5）。理由は200文字までで、入れ直せる量とする |

知らせと押せない理由は、ボタンのすぐ上（留めた所）に出す。スクロールする区画の中に出さない。

**実装（#531）で決めたこと**

- 版の番号・取消・理由・項目・範囲で断られたとき（409 `version-not-latest`・`preinterview-voided`、符号つきの 400、422）は、サーバーの判定の順（6.3・6.4）で `requestId` の判定より後なので、送り直しでも、前の要求は記録されていない。だから窓を続けて使える。照合の 409 と 403 はその前なので、分からないとして閉じる。
- **409 の後の2度押し**：409 の読み直しが終わると、同じ場所のボタンがまた押せるようになる。2度押しの2回目がそれに当たると、見ていない版への訂正・取消が、新しい版の番号で通る（PR #1259 の臨床安全 S1・コード M1・画面 U1・動作確認 Q1）。窓の中身を今の版に替えた後は、続けて押した2回目以降（`click` の `detail` が2以上）と、替えてから1秒以内の押しを受けない。**受けなかった押しがあれば、そこから1秒を数え直す**（替えた時からだけ数えると、およそ0.6秒おきの3回目が通る。PR #1259 の動作確認 R3）。`detail` だけにしないのは、間が OS の2度押しの長さ（およそ0.5秒）を超えた2回目が、1回目の押しとして届くため。最初の送信・送り直し・［もう一度読み込む］のどこから戻っても、訂正と取消に共通の所（`preinterviewEditFlow.ts`）で止める（押しの数え方は `pressGuard.ts`。新規の予診の帯も同じものを使う。15.14）。ボタンの位置がずれることを守りに数えない（知らせで窓が伸びるかは、内容の長さで変わる）。キーボードの続けての押しは、409 の後にフォーカスが窓へ移るので届かない。だから、409 の後にフォーカスを実行のボタンへ戻さない。
- 今の版を読み直している間は、窓を閉じられる（読むだけなので、送っている間のようには止めない）。閉じた後に届いた版は捨てる（15.7 の4）。
- H で訂正した予診が、読み直した並びにないとき（ほかの画面で取消された）は、版の読みで取消されたかを確かめてから知らせを出す。
- 「584」と「584.0」、改行の書き方だけの違いは、変更に数えない。
- 今より後の時刻は端末の時計で判定せず、サーバーの 400 で出す（端末の時計が進んでいる・遅れていることがある）。
- 新規の予診（画面P の入力の欄）で、結果が分からないとき（#1362 の画面の設計 2.5。訂正の窓と同じ形）。**予診の作成は、`requestId` の判定（6.2 の2）より前に返る断りと、後に返る断りがある**ので、送り直しの文を分ける。
  - 最初の送信で応答がない・5xx・知らない符号や符号のない断り（欄の誤りの 400 `errors` を除く）：「記録できませんでした」と言い切らない。並びを読み直し、注意「予診を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。同じ内容を送るので、二重には記録しません。」を出す。欄（測定値・測った日時・聞き取り・テンプレート）は読むだけ、［予診を記録する］を同じ場所で［もう一度送って確かめる］に替え、確かめのボタンは出さない。値を直して送れる形にしない（直して新しい番号で送ると、同じ受付に予診が2件残る。HZ-104）。
  - ［もう一度送って確かめる］は、**最初に送った本文をそのまま**（`requestId`・測った日時・範囲の外の確かめを含む）送る。`requestId` は記録のボタンを押すたびに新しく作り、値を直しただけでは作り直さない。
  - 送り直しが 200・201：並びを読み直し、その `preinterviewId` の今の状態を見る。取消されていれば注意「予診は記録されていますが、取消されています。」、版が進んでいれば注意「予診は記録されています。今は第N版です。」、ほかは完了「予診を記録しました。受付の状態：○○」。どれも欄を空に戻す。並びを読み直せなければ、完了の文に「今の並びを読み込めませんでした。」と［もう一度読み込む］を足す。
  - 送り直しがまた応答なし・5xx：同じ注意のまま。
  - 送り直しが 403・404・409 `preinterview-context-mismatch`・知らない符号や符号のない断り（`requestId` の判定より前に返りうる）：並びを読み直してから、注意「前に送った予診が記録されたかは、確かめられませんでした。上の並びに、測った日時が 2026/12/28 16:05 の予診があるかを確かめてください。」。欄とボタンは「分からない」のまま。403 は先にセッションを問い直す（UI-6-6）。409 `request-id-reused`（同じ本文なら起きない見込み）も、並びを読み直してこの注意を出す。
  - 送り直しが符号つきの 400・422・409 `encounter-cancelled`（`requestId` の判定より後）：前の要求は記録されていないと分かるので、最初の送信と同じ文を出し、入力を残して欄を書けるようにする。欄の形の誤り（400 `errors` に聞き取り・測った日時・測定値がある）は判定より前に返るが、同じ本文なら1回目も同じ理由で断られているので、これも欄に戻す。
  - 並びに同じ値の予診が見えても、画面が「記録できた」と判断しない（別の職員の予診のことがある）。
- 新規の予診で、使えない文字などの欄の誤り（400 `errors`）は、サーバーの文を出して直せるようにする。
- H で開く理由を選び直しても、一覧を作り直さない（書きかけの追記が消える）。

### 15.7 どの患者・どの予診への操作か

1. 送る `patientId`・`encounterId` は、**窓を開いたときの予診の札（行）が持つ値**だけを使う。帯2・別のタブ・列から取り直さない（RC-1）。
2. `expectedVersionNumber` は、**左の列に出している版**の番号。画面が「最新」を推し量って入れ直さない（RC-2）。
3. 窓は、開いたときの予診のID・版・値を持ち続ける。後ろの並びの読み直しで中身を替えない。替えるのは、409 の後に画面がそう知らせるときだけ。
4. 遅れて届いた応答は、患者・受付・**予診のID**と、開いた回の印で照らして捨てる。同じ患者の別の予診の版を出さない。
5. 応答を待った後に続ける処理（読み直し、知らせ、フォーカス）は、画面が残っているかを確かめてから行う。ロックの後に別の職員がログインしていることがある。
6. 窓の見出しの下に、患者ID・氏名・カナ・生年月日と年齢・性別、受付の日、版の番号を出す（RC-4）。

### 15.8 測定の項目の設定（MS）

使うのは管理者だけ（`settings.read`・`settings.update`）。患者は開いていない。器と扱いは問診の項目の設定（QS。`questionnaire-intake.md` 17.19）に合わせ、違うところだけを書く。

**表**：「測定の項目　予診の画面に、この順で出ます。」標準の7つも医療機関が足した項目も、**1つの表に、予診の画面に出る順**で並べる（同じ並び順ならサーバーの返した順）。使わない項目も同じ表に出す。

| 列 | 中身 |
| --- | --- |
| 並び順 | 数 |
| 名前 | 名前と、標準の項目には「標準」。標準の項目の名前が標準と違うときは、2段目に「予診の画面での名前：体重（着衣）」 |
| 単位・小数の桁 | 「mmHg」・「整数」「小数1桁」。変えられない |
| 入力の確かめの範囲 | 「30〜200 回/分」（単位つき）か「使っていない」 |
| 状態 | 「使う」「使わない」（文字と形） |
| 操作 | ［変える］。まだない標準の種類は「まだ足していない」と［足す］ |

表の下：「範囲を入れた項目は、範囲の外の値を入れた職員に、値の確かめを求めます。保存は止めません。異常の判定や治療の目標ではありません。」

**［変える］**：行の下で開く。1度に1つ。ほかの［変える］は押せなくする。開いたら、［保存する］までが見える位置へ表を送る（下の行では 1366×768 で画面の外に出る）。

- 直せるもの：範囲の下限・上限、並び順、使う／使わない。**名前は、標準の項目も医療機関の項目も変えられない**（下）。
- 変えた中身を、保存の前に欄の下へ出す（確かめの窓は出さない。元に戻せる操作。UI-5-8）。

| 変えたもの | 知らせ |
| --- | --- |
| 範囲 | 「入力の確かめの範囲を「30〜200 回/分」から「40〜200 回/分」に変えます。」「保存した後に記録・訂正する予診から使います。記録した予診は変わりません。」 |
| 範囲を空にした | 「入力の確かめの範囲（30〜200 回/分）を使わないようにします。」「桁の打ち間違いがあっても、値の確かめを求めなくなります。」 |
| 使わない | 「これから記録する予診に、「腹囲」の欄が出なくなります。」「記録した値は消えません。「使う」に戻せます。」身長・体重では「管理栄養士も「体重」を記録できなくなります。」を足す |

- **名前を変える操作を置かない**（#1244 で、サーバーと DB も断ると決めた。17節、ADR-0066）。予診の版は項目の名前の写しを持たないので、名前を変えられると、確定した過去の予診が、古い版の表示も含めて新しい名前で出る。「腹囲」を「腹囲（立位）」に変えると、立って測ったか分からない過去の値が、立って測った値として読まれる。訂正の理由も旧版も残らず、画面から気づけない。言い方だけの直しか、測り方の違いかは、迷う例が多く、管理者のチェックでは止められない。
  - 名前の欄を出さず、名前の文字の下に次を出す。標準の項目「標準の項目の名前は変えられません」、医療機関の項目「名前は変えられません。直すときは、この項目を「使わない」にして、新しい名前の項目を足してください」。
  - 足し直すと、前の値は前の名前の項目に残り、経過は2つの項目に分かれる。過去の値の意味が変わるよりよい。
  - 標準の項目には、もう1つ理由がある。血圧の組・管理栄養士の範囲・継続管理は、名前でなく標準の種類で動くので、「体重」を「腹囲」と名付けると、別のものの値が体重として扱われる。
  - ［標準の名前に戻す］も置かない（戻すのも名前の変更で、過去の予診の名前が変わる）。標準と違う名前は、表の2段目に出すだけにする。
  - 変更の `PUT` には名前が要る（7.1）。**読んだ名前をそのまま送る**（前後の空白も削らない。サーバーは文字が1つでも違えば断る。17.2）。409 の後は、読み直した名前に替える。
- **範囲の数を画面が勧めない。** 欄に例の数を入れず、「一般的な範囲」も書かない。範囲の値は診療ルールに当たり、決めるのはオーナー（10節、16節の3、ADR-0007）。
- 範囲は両方入れるか、両方空。項目の桁まで、0以上、下限は上限以下（5.2）。

**足す**：名前（40文字まで。欄の下に「**足した後は変えられません**」）、単位（7つから選ぶ）、小数の桁（整数・小数1桁・…。5.2 の上限まで）、並び順（今の最も大きい数＋10 を入れておく）、［項目を足す］。

- 単位と桁の下にも「**足した後は変えられません**」。間違えたら、その項目を「使わない」にして足し直す。
- 範囲は足すときに出さない（足した後に［変える］で入れる。足す欄を増やさない）。
- 符号（`code`）は職員に入れさせず、画面が作る（`item_` と GUID のハイフンなし32字）。応答がないときに同じ符号で送り直せば、2つにならない。
- 同じ名前は、**使っている項目**と、標準の7つの名前だけを断る（サーバーも 409 `measurement-item-name-exists` で断る。17.4。画面は、足すときは 15.9 の「同じ名前の項目があります。…」、「使う」に戻すときは下の文を、同じ所に出す）。使わない項目と同じ名前は足せる（単位を間違えた項目の作り直しのため）。**使わない項目を「使う」に戻すときも照らす**：同じ名前の項目を使っていれば、状態の欄の下に「同じ名前の項目を使っています。先に、そちらを「使わない」にしてください。」と出して保存させない（同じ名前の欄が2つ並び、値が分かれる）。
- 足す欄の下：「足した項目は、管理栄養士の画面に出ません（管理栄養士が記録し、読めるのは、標準の身長と体重だけです）。」

**実装で決めたこと**（#531 の設定の画面の実装の PR）：

- **最後に変えた職員と日時**（17.5）は、［変える］の欄の操作の行に「最後の変更：2026/12/20 10:30　（氏名）」と出す。表の列には足さない（列が増えると 1366 の幅で行が折れ、V-MS-1 の「標準の7つの行が見える」が崩れる）。409 の後は、欄の値と一緒に、先に変えた職員の名前になる。変更の記録がない項目では出さない。
- **「使わない」にするときの知らせに、文書の様式のことを足す**：「この項目を使っている文書の様式は、欄の結び直しが要ります（結び直すまで、前の値だけが候補に出ます）。」（HZ-190。PR #1250 の臨床安全 R2）。
- **「使う」に戻せない理由は、画面が項目の名前で見分ける**（API の応答に項目を足さない）。409 の `itemId` は、標準の名前と重なっていても、相手の独自の項目を指すことがあり、それだけでは決められない（PR #1279 の臨床安全 R1）。
  - 標準の7つと同じに見える名前：「標準の項目「体重」と同じ名前なので、「使う」に戻せません。「体重」は、標準の項目を使ってください。」
  - 標準と違う名前になっている標準の項目とぶつかる：「標準の項目「体重」が、予診の画面で「（その名前）」という名前になっているので、「使う」に戻せません。先に、標準の項目「体重」を「使わない」にして、［足す］で正しい名前の「体重」を足してください。」
  - 医療機関の項目とぶつかる：上の「同じ名前の項目を使っています。…」
- **足した後の完了の文**：「「（名前）」を足しました（時刻）。入力の確かめの範囲は、まだありません。使うときは、［変える］で入れてください。」同じ名前か、同じ標準の種類の使わない項目があるときは「前の「（名前）」の範囲は引き継がれません。前の項目を使っている文書の様式は、欄の結び直しが要ります。」を足す（HZ-132・HZ-190）。
- 範囲の「.0」は省いて出す（「40〜200 cm」）。
- **読み直しと［変える］の欄**：開いている欄の `revision` は、欄の値と一緒にしか新しくしない。読み直しを待つ間、読み直しに失敗している間、足せたか分からない間は、ほかの行の［変える］と足す操作を押せない（古い欄の値を新しい `revision` で保存して、ほかの管理者が変えた範囲を戻さないため。HZ-132）。
- 409 の後など、欄の中身を今の内容に替えた直後の1秒は、マウスの［保存する］を受けない（2度押しの2回目が、見ていない内容を上書きしないため。15.6 の訂正の窓と同じ）。

### 15.9 設定の画面の状態ごとの表示

| 状態・応答 | 画面 |
| --- | --- |
| 標準の項目が1つもない | 表の代わりに「標準の項目がありません。足すまで、予診には測定値を入れられず、聞き取りだけを記録できます。」と［標準の7つの項目を足す］。医療機関の項目だけがあるときは、「足すまで、予診には血圧・体重などの欄が出ません。」とし、表も出す |
| 標準の一部がない | その種類の行に「まだ足していない」と［足す］ |
| 標準の種類が、使わない項目としてある | ［変える］から「使う」に戻す。［標準の7つの項目を足す］を案内しない（同じ種類を別の項目として作り、値が2つの項目に分かれる）。ただし、使わない項目が標準と違う名前のものだけのときは、その種類の行に「まだ足していない」と［足す］を出す（名前を直せないので、正しい名前の項目を足すほかに道がない） |
| 読み込めない | エラー「測定の項目を読み込めませんでした（項目がないのではありません）。」［もう一度読み込む］（UI-6-10） |
| 入力の誤り | 欄の下に出す。「範囲の下限は、上限（30）以下で入れてください。」「範囲は下限と上限の両方を入れてください。使わないときは、両方を空にしてください。」「小数1桁までで入れてください。」「同じ名前の項目があります。別の名前を入れてください。」 |
| 409 `measurement-item-revision-conflict` | 読み直し、触っていない欄は今の値にし、触った欄は入力を残して下に「今保存されている内容：35」。注意「この項目は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。」今の内容が入力と同じなら「今の内容は、あなたの入力と同じです。」で閉じる。名前は変わらない（17.2）ので、読んだ名前をそのまま送り直す |
| 409 標準の種類の重なり（足す・使うに戻す） | 読み直し、「この種類の標準の項目は、すでに使っています。」 |
| 409 符号の重なり（送り直し） | 前の送信が届いている。応答の `itemId` の行を読み直し、名前・単位・桁が送ったものと同じなら完了にする |
| 応答がない・5xx（変える） | 読み直して、今の内容が入力と同じなら完了、違えば「保存できたか、確かめられませんでした。…」と［もう一度保存する］。待つ間に欄を直せるなら、比べる相手は**送った内容と今の欄の両方** |
| 応答がない（足す） | 欄を読むだけにし［もう一度送って確かめる］（同じ符号） |
| 保存できた | 行の上に完了「「脈拍」を保存しました。」。フォーカスはその行の［変える］。足したときは、足した行の［変える］（続けて範囲を入れられる） |
| 書きかけで、画面を移る | QS と同じ確かめ（書きかけの項目の名前を出す）。足せたか分からない間は、まだ分かっていないことも出す |
| 権限がない | 「この画面を使う権限がありません。必要なら管理者に頼んでください。」列に出さない。サーバーも 403 |

予診の画面を開いたままの職員には、項目の変更がすぐには出ない。使わなくなった項目に値を入れて記録すると、サーバーが 400 で止める（6.2）。訂正の窓では、409 の後の読み直しで「使わない」になった項目の行がなくなるとき、入れていた値を黙って捨てず、項目の名前と値を出して「使わない項目に変わったので記録できません」と知らせる（PR #1259 の臨床安全 R2。HZ-133）。

### 15.10 読む API と、画面から見て足りないもの

| 画面 | 読む口 | 使う項目 |
| --- | --- | --- |
| 札・取消の窓 | 受付ごとの読み（6.5） | `preinterviewId`・版の番号・`measuredAt`・`recordedAt`・`recordedBy`・`measurements`・`interview`・`voiding` |
| H の行 | `record-history`（6.8） | 同じ。`patientId`・`encounterId` を含む |
| 訂正の窓 | 上の値と `GET /measurement-items?includeInactive=true` | 使わない項目の桁・範囲も要る。名前・単位・桁・`rangeLow`・`rangeHigh`・`displayOrder`・`active` |
| 版の窓 | 版の読み（6.5.1） | 版ごとの値・`correctionReason`・`voiding` |
| MS | `GET /measurement-items?includeInactive=true` と 7.1 の3つの書く口 | `standardKind`・`revision` を含む全部 |

訂正・取消と、範囲・並び順・使う／使わないの設定は、今の API で作れる。P-A〜P-D は 17節で決めた（2026-12-26、設計担当。P-A〜P-C は #1244 で実装した）。

| 頼み | 画面の設計のときの補い方と、残る危険 | 決めたこと |
| --- | --- | --- |
| P-A（**#1244**）：項目の名前の変更で、前に記録した予診の見え方が変わらないようにする（記録したときの名前で出すか、変更を断るか） | 今は、名前を変えると過去の予診もすべて新しい名前で出る。画面は名前の欄を出さない。残る危険：管理者の権限で API を直接呼べば変えられる | 変更を断る（17.1・17.2）。#1244 |
| P-B（**#1244**）：標準の項目の名前の変更を、サーバーで断る | 同上 | 断る。標準の種類の項目は、作るときも標準の名前だけ（17.2・17.3）。#1244 |
| P-C：使っている同じ名前の項目を、サーバーで断る | 画面が一覧で照らす。2人が同時に足すと並びうる | サーバーが断る（17.4）。#1244 |
| P-D：項目の一覧に、最後に変えた職員と日時を返す | F-管理-1 の「変えた人・日時」を出せない。変更の記録（`measurement_item_change`）はある | `lastChange` を返す（17.5。#531 の設定の画面の実装の PR で足した） |

共通の部品で足すもの：理由の欄（`ReasonField`）の上限を渡せるようにする（予診は200文字、医師の記録は500文字）。

### 15.11 危険事象の候補（実装の PR で `hazards.md` に書く）

設計の PR では足さず、画面の実装の PR（訂正・取消は #1259）で足す。**足した**：PI-H1〜H4・H6〜H8（訂正・取消の画面の分）と、下の表にない「新規の予診で応答がないとき、値を変えて送り直して2件になる」（HZ-104）。PI-H5 の行は、#1244 の実装の PR で HZ-188 として足した。PI-H4 の範囲を消す・広げる側と PI-H5 の画面の対策は、設定の画面の実装の PR（#531）で足した。確かめた範囲と残る危険は `hazards.md` の各行が正本。

| 候補 | 足す先 | 中身 |
| --- | --- | --- |
| PI-H1 | HZ-131 | 別の患者の予診を、取消でなく訂正で書き換えて片付ける。対策：窓の案内（15.3 の3。V-PI-1） |
| PI-H2 | HZ-133 | 取消した予診しかない受付を「予診済み」と読む・取消した値を今の値と読む。対策：畳む、有効な予診がない注意（15.5）。取り違えられた側の患者は「予診待ち」に戻らないので、その患者の予診が抜ける。対策：完了の知らせ（15.6）。残る危険：受付一覧では、有効な予診のない「予診済み」を見分けられない（診察画面の注意で医師が気づく）。「訂正・取消の画面はまだない」の記述を直す |
| PI-H3 | HZ-133・HZ-182 | 訂正・取消が、診察中の医師に届かない。対策：完了の知らせで口で伝えるよう促す。残る危険：伝え忘れ |
| PI-H4 | HZ-132 | 範囲の外の確かめを、範囲を消す・広げることで失う。訂正で範囲の外の値を確かめずに通す。対策：15.3・15.8 |
| PI-H5 | HZ-188 | 測定の項目の名前を変え、過去の値が別のものの値として読まれる。対策：画面に名前を変える操作を置かない（15.8）。API と DB も断る（17節）。行は #1244 の実装の PR が足した（17.8 の NM-H1）。画面の実装の PR は画面の対策だけを書き足す |
| PI-H6 | HZ-131・HZ-181 | 前の日の予診が別の患者のものだったと気づいて取消し、値を正しい患者の本日の受付に入れる。医師が古い値を今日の値として読む。対策：前の日の受付では、取消の窓と完了の知らせの文を分ける（15.4・15.6。V-PI-2・V-PI-5）。残る危険：文を読まずに入れることは止められない（本日の時刻を付ければサーバーは通す） |
| PI-H7 | HZ-104 | 訂正・取消の応答が届かず、もう一度送って版が2つできる。対策：同じ本文・同じ `requestId` の送り直しだけを出す（15.6。V-PI-11） |
| PI-H8 | HZ-131 の「まだ確かめていないこと」 | 遅れて届いた別の患者・別の予診の応答が、開いている画面に出る。対策：15.7 の4・5（V-PI-13）。確かめた範囲だけを外す |

### 15.12 決まりに拠らない判断と、根拠の種類

| 判断 | 根拠 |
| --- | --- |
| 訂正は、今の版と訂正後を同じ行に並べた1つの窓にする | `一般の原則`（比べる2つを近くに置く。離れていると覚えて見比べることになり、桁の違いを見落とす） |
| 前の日の予診は H から直す | `推測`【推測】前の日の誤りに気づくのは、後の受診で経過を見たとき。H の予診の行がその場面の画面で、入口を別に作るより短い |
| 診察画面には訂正・取消を置かない | `推測`【推測】予診を記録するのは多くが看護師で、医師が X で直す場面は少ない。移るのは1手 |
| 完了の知らせで、医師に口で伝えるよう促す | `推測`【推測】小さい診療所では声で伝えるのが早い。知らせの仕組みができたら（HZ-182）文を直す |
| 項目の名前を変える操作を置かない | `一般の原則`（取り返しのつかない誤りは、注意でなく操作をなくして防ぐ。確定した記録の見え方が、理由も旧版もなく変わる） |
| 標準の項目に、標準と違う名前を付けられない | `一般の原則`（仕組みが意味を決めているものに、違う名前を付けられないようにする） |
| 前の日の予診が別の患者のものだったとき、値を残すかは医師に任せる | `推測`【推測】前の日の測定値が要るのは、その日の診療の記録としてで、残すかを決めるのは診察した医師。追記という道が既にある |
| 標準と医療機関の項目を1つの表に、予診の順で並べる | `一般の原則`（設定の見え方を、使う画面の見え方に合わせる） |
| 範囲・使う／使わないの変更に、確かめの窓を出さない | `一般の原則`（戻せる操作は、確かめより、結果を見せて戻せるようにする。UI-5-8 と同じ考え） |

### 15.13 手数と、実装の後に何を見て確かめるか

手数（文と数の入力・欄の間の移動は数えない。目標。実装で数える）：画面P で訂正 2 ／ 0（［訂正する］→［訂正を記録する］）。取消 2 ／ 0。範囲を変える 2 ／ 0（［変える］→［保存する］）。体験の設計の K の表には足さない（1日に何度も通る流れではない）。

確かめる患者は、氏名14字・カナ22字・アレルギー「あり」・同じ読みの印あり。通し試験は項目ごとに確かめ、試験の名前は確かめた範囲だけを名乗る。

| ID | 主張 | 確かめる状態 | 確かめ方・担当 |
| --- | --- | --- | --- |
| V-PI-1（V-56） | 訂正の窓で、患者（氏名・患者ID・生年月日と年齢）、版の番号、別の患者だったときは［取消にする］を使う案内、理由の欄、押せない理由・変更の一覧・知らせのうち出ているものの全文、［やめる］と実行のボタンが見える。内容の区画に2行以上（開いた直後は3行以上）が見え、最後まで送れる | 1366×660 と 1366×768。標準7つ＋医療機関の項目5つ、聞き取り2000文字、理由200文字。開いた直後、2つ変えて押せるとき（変更の一覧が区画の外に出る）、全部の行を変えたとき（「ほか N件」）、区画を最後まで送った後、記録中、結果が分からない間、`version-not-latest` の後、［入力を捨てて閉じる］の確かめの間 | 通し試験（`qa`）。V-07 の項目分け |
| V-PI-2（V-56） | 取消の窓で、同じ項目と、別の患者だったときの案内が見える | 同じ大きさ・データ（内容の区画は2行以上が見え、最後まで送れる）。**前の日の受付（文が最も長い）**と本日の受付。開いた直後、取消している間、結果が分からない間 | 通し試験（`qa`）。V-07 の項目分け |
| V-PI-3 | 札の1行目で［訂正する］と［取消にする］が並び、間が空いている。病名6件で、予診の入力の最初の欄が見える（DC-V6） | 1366×660 と 1366×768。訂正あり（第2版）の自分の予診1件 | 通し試験（`qa`）。取消・ほかの職員の予診が混ざる並びは、画面の確認 |
| V-PI-4 | 訂正すると新しい版の値が P・X・H に出て、前の値は版の窓だけに出る。理由が読める | 体重を 584.0 → 58.4。画面P から | 通し試験（`qa`） |
| V-PI-5 | 前の日の予診を H から訂正・取消でき、送った `patientId`・`encounterId`・版の番号が、その行のもの。取消の窓と完了の知らせに、前の日の文が出て、「新しく記録してください」が出ない。H から本日の受付の予診を取消すと、本日の文が出る | 同じ患者 P1' に、受付が2つ（前の日と本日）、予診が3件（前の日の1件は、別の患者 P1 のつもりで記録したもの）。日付の境目（Asia/Tokyo の 0 時の前と後）も1つ | 画面の試験（実装者）で送る本文を、通し試験（`qa`）で1本 |
| V-PI-6 | 取消した予診の値が、既定で P・X・H のどこにも出ない。開くと帯が付く | 取消1件だけの受付（注意も出る）と、取消1件＋有効1件の受付（注意は出ない）。管理栄養士で、体重つきの取消1件＋血圧だけの有効1件（「有効な予診はありません」と言わず、「身長・体重の有効な記録はありません」と出る） | 画面の試験（実装者）。P と X は通し試験 |
| V-PI-7 | ボタンが出る・出ない組：自分／ほかの職員 × 有効／取消 × P／X／H × 看護師／医師／管理栄養士／医事職員 | 表の組を1つずつ | 画面の試験（実装者） |
| V-PI-8 | 管理栄養士の訂正の窓に、身長・体重のほかの行と聞き取りが出ない。断りの文が出る | 管理栄養士が身長・体重だけを記録した予診 | 画面の試験（実装者） |
| V-PI-9 | 範囲の外は確かめるまで押せない。値を変えるとチェックが外れる。確かめた項目だけに `confirmOutOfRange` が付く。422 の範囲で出し直す | 範囲のある項目が2つ、片方だけ外。触っていない行が今の範囲の外。開いた後に範囲が狭くなった | 画面の試験（実装者） |
| V-PI-10 | 変えていない・全部空・理由が空・200文字を超える、のときに押せず、理由が出る。時刻を触らなければ元の `measuredAt` が送られる | 秒つきの `measuredAt` | 画面の試験（実装者） |
| V-PI-11 | 200 でも、読み直した状態が取消・さらに新しい版なら、完了と出さない。［やめる］の後の注意が、訂正と取消で別の文になる。結果が分からない後は、同じ本文・同じ `requestId` で送り、二重に記録しない。送り直しが 403・409・5xx・符号のない 400 のとき「していません」と言い切らない | 訂正と取消のそれぞれ。訂正の応答が届かない間に、別のタブで取消・訂正した場合 | 画面の試験（実装者）。二重にならないことは通し試験 |
| V-PI-12 | 409 の後、触った欄が残り、触っていない欄が今の値になり、その欄の「この値を確かめた」が外れる。今の内容が入力と同じなら閉じるだけになる。**409 の後、続けて押した2回目では送られず、窓・入力・知らせが残る。間を置いて押せば、今の版の番号で送れる** | 2つのタブで続けて訂正。触っていない欄が範囲の外で、チェック済みの場合を含む。2度押しは、訂正と取消 × 最初の送信・送り直し・［もう一度読み込む］の後。取消は長い聞き取りで（短いと、知らせの分だけボタンが下がって2回目が外れ、守りがなくても通る）。0.6秒おきに続けて押したとき（3回目以降も送られない）は画面の試験だけ | 画面の試験（実装者）。2度押しは通し試験も（実装者。最初の送信と送り直し） |
| V-PI-13 | P1 の応答を遅らせ、P1' を開いた後に返しても、P1' の画面に値・知らせが出ない。画面が消えた後は、要求が0件。同じ患者の別の予診の版も出ない | 訂正・取消・版の読み・読み直しのそれぞれ | 画面の試験（実装者） |
| V-PI-14 | 操作の後のフォーカスが body でない | 訂正・取消の完了、やめる、H で行が消えたとき、版の窓を閉じたとき | 画面の試験（実装者） |
| V-PI-15 | 管理栄養士の［予診］が出る・出ない組と、送る `patientId`・`encounterId` が、選んだ行のもの（15.2） | 本日の受付がある行・ない行。NW1 の［患者を開いて依頼を見る］と［患者を開く］。続けて別の患者を開いた後。患者を探すから開いたとき（同じ患者・別の患者）。前の患者を開く応答が遅れて届いたとき | 画面の試験（実装者） |
| V-PI-16 | 欄が身長・体重と測った日時だけで、断りの文が出る。血圧・聞き取りを送らない。項目がない・読めないときの文 | 標準7つ＋医療機関の項目5つ（「体重」という名前の独自の項目を含む）。管理栄養士と、看護師を兼ねる職員（全部出る） | 画面の試験（実装者） |
| V-PI-17 | 管理栄養士が NW1 から身長・体重を記録でき、受付は「受付済み」のまま。続けて同じ読みの別の患者を開いても、それぞれの受付に書く | 受付済みの受付2つ。1366×660 で、欄とボタンが見える | 通し試験1本 |
| V-PI-18 | 医事職員と管理栄養士を兼ねる職員の受付一覧で、［予診を開く］が出ず、Enter が会計連携のまま | 受付済みの行 | 画面の試験（実装者） |
| V-MS-1（V-57） | 開いた直後に、見出し・列の見出し・標準の7つの行（名前・範囲・状態・［変える］）が見える | 1366×660 と 1366×768。標準7つ＋医療機関の項目5つ | 通し試験（`qa`）。項目ごと |
| V-MS-2（V-57） | ［変える］を押すと、欄・知らせの全文・［保存する］が見える | 同じ大きさ。最後の行の医療機関の項目で、範囲を消して「使わない」にしたところ（知らせが最も長い）。標準の「体重」でも同じ | 通し試験（`qa`）。項目ごと |
| V-MS-3 | 範囲を入れると、予診の入力と訂正で確かめが出る。消すと出ない。記録した予診は変わらない | 架空の範囲。管理者で変え、看護師で記録 | 通し試験（`qa`） |
| V-MS-4 | どの項目にも名前の欄が出ない。保存で送る名前が、読んだ名前と同じ（409 の後は、読み直した名前）。使わない項目を「使う」に戻すとき、同じ名前の項目を使っていれば止まる | 標準・医療機関の項目のそれぞれ。標準の名前が違う項目を含む | 画面の試験（実装者） |
| V-MS-5 | 管理者でない職種の列に出ない。3つの書く口を直接呼ぶと 403 | 医師・看護師・管理栄養士・医事職員 | 画面の試験（実装者）と、API の試験（なければ足す） |
| V-MS-6 | 409・応答なしの後の表示（15.9）。送り直しても項目が2つにならない | 変える・足すのそれぞれ。待つ間に欄を直した場合 | 画面の試験（実装者） |

画面の確認（`ux-designer`）で見ること：上の大きさでの折り返し、白黒で「変更あり」「取消」「使わない」が見分けられること、訂正の窓の「今の版」と「訂正後」が1つの視野に入ること、`pi-*.html` との違い。

### 15.14 記録の帯・Enter・フォーカス（#1362。画面の設計はチケットのコメント）

予診は下書きがなく、保存がそのまま「誰がいつ記録したか」になる（3.5）。だから、押していないのに記録される・記録できたか分からないまま2件にする・知らせが見えない、を画面で防ぐ。

- **置き場**：見出し（患者ID・氏名）と［受付一覧に戻る］は**見出しの行**に置き、区画の外に留める（visual-design.md の VD-6-3。#1601。面の中の見出し「予診」は、この画面では出さない）。本日の検査・予診の並びと入力の欄・今の病名は、1つの区画の中でスクロールする。知らせと記録のボタンは、区画の外の**帯**（本体の下）に留める（`PreinterviewScreen.tsx`）。帯の対象（患者ID・氏名）は省かず折り返す。［予診を記録する］は右の端に固定し、［値を確かめたので保存する］はその左に出す（続けて押した2回目が、確かめの保存に当たらない。HZ-132）。測った日時は、欄の見出し「予診を記録する」と同じ行の右に置く。診察画面（画面X）は読むだけなので帯はない。
- **Enter**：測定値・測った日時の Enter は何もしない。`form` の `onSubmit` は止めるだけで、記録を呼ばない（欄が1つの `form` は、送信のボタンがなくても Enter で送信が起きる）。記録は帯のボタンだけ。
- **開いた直後のフォーカス**：見出しに置く。予診の並び・測定の項目・本日の検査を読み終えたら（失敗も含む）1回だけ、最初の測定の欄が面を送らずに見えていて、フォーカスがまだ見出しか body にあるときに、その欄へ移す。見えていなければ見出しに残す（REQ-410 の5）。本日の検査も待つのは、後から届くと欄を押し下げるため。
- **記録している間**：ボタンは `aria-disabled` でフォーカスを残し、欄は読むだけ、テンプレートは押せない。
- **2度押し**：答えが返った後の1秒以内と `detail` が2以上の押しを受けず、受けなかった押しから1秒を数え直す（15.6 の訂正の窓と同じ `pressGuard.ts`）。送り直しの答えの後も同じ。
- **知らせとフォーカス**：知らせは帯の中のボタンのすぐ上だけに出す。直す欄が1つに決まる誤りはその欄（`aria-invalid`）、何も入れていないときは最初の測定の欄、範囲の外は範囲の外の最初の欄、ほかは知らせへ移す。移すのは、フォーカスが押したボタンか body に残っているときだけ。入力についての知らせは、測定値・測った日時・聞き取りのどれかを直したら消す。取り消された受付・権限・患者と受付の食い違いのように、入力を直しても変わらない断りは残す。記録できた知らせは、次に送るまで残す。その間に**測定値か聞き取りに入力があれば**（テンプレートで入れたときも）、同じ知らせの後ろに太字で「今入れている内容は、まだ記録していません。」を足し、入力がなくなれば外す。続けて入れた値まで記録できたと読んで席を離れると、下書きがないので値が失われるため（UI-4-7・HZ-110。PR #1410 の画面の確認 U1）。送り直しで分かった「…取消されています。」「…今は第N版です。」にも足す。測った日時だけを変えたとき、誤り・範囲の外・「確かめられませんでした」には足さない。知らせの種類は変えず、フォーカスも動かさない。
- **結果が分からないとき**：15.6 の「新規の予診」のとおり。「上の並びに…」の注意は、並びを読み直した後に出す（1回目が遅れて記録されていても、頼んだ時点で並びに出ている）。読み直せなければ「今の並びを読み込めませんでした。」と［もう一度読み込む］を足す。
- **離れるとき**：送っている間と結果が分からない間も「入力あり」を続ける。結果が分からない間は、離れる窓の文を、送り直せなくなることを伝える文に替える。

残る危険：結果が分からないまま画面を離れ、開き直して新しく書くと、2件になりうる（離れる窓の文と、並びで見つける。取消で直せる）。**自動・手動のロックやセッション切れでは、離れる窓が出ず、「分からない」ことの知らせと［もう一度送って確かめる］も欄の入力と一緒に消える**。このときの手がかりは並びだけになる（ロックで入力が消えること自体は #312）。

| 主張（画面の設計の3節の番号） | 試験 |
| --- | --- |
| 1 欄の Enter で記録されない | `preinterviewRecord.acceptance.test.tsx` の受入条件1、通し試験 `preinterview-record.e2e.ts` の受入条件1（実際の Enter） |
| 2・3 開いた直後にボタン・測った日時・最初の欄が見える。中身が多いときはボタンが見え、フォーカスは見出し | 通し試験の受入条件2・3（1366×660 と 1366×768） |
| 4 知らせの全文と名指しするボタンが同時に見える | 通し試験の受入条件2・UI-6-2（面の一番上と一番下） |
| 記録の後に続けて入れた値を、記録できたと読ませない（2.4 の直し。PR #1410 の U1） | `preinterviewRecord.impl.test.tsx`、通し試験 `preinterview-record.e2e.ts` の U1（1366×660 と 1366×768） |
| 5 フォーカスが body に落ちない | 受入テストの受入条件3。本日の検査が最後に届くときと、記録の後の読み直しの失敗は `preinterviewRecord.impl.test.tsx` |
| 6 送り直しても予診が1件 | 受入テストの受入条件4、通し試験の受入条件4（サーバーから読む） |
| 7 断りごとの文と、欄に戻れるか | 受入テストの受入条件4。並びを読み直してから頼むこと・読み直せないとき・欄の形の誤りは `preinterviewRecord.impl.test.tsx` |
| 8 2度押し | 受入テストの 2.3、通し試験（150ms と 600ms）。送り直しの 200 の直後は `preinterviewRecord.impl.test.tsx` |
| 9 待つ間の別の患者・ロック | 受入テストの3節の9 |
| 10 離れる窓の文 | 受入テストの 2.6 |
| 順番を変えても1件まで | 受入テストの乱数の列（種 1362・13620） |

## 16. 未決事項

1. 訂正・取消を書いた職員だけに限ると、書いた看護師が不在のとき誤った値を直せない。別の患者の受付に記録した予診も取消できず、その受付の取消も止まったままになる（6.7）。`record-corrections.md` 15節の3（医師の記録で同じ）と一緒に、本番の前に決める。
2. 血圧の上下の取り違え（上 < 下）や片方だけの入力に、確かめ（b）と同じ「確かめてから保存」を当てるか。REQ-106 の3は範囲だけを求めているので、今は作らない。架空の流れで困ったら M3-22（危険事象の一覧の見直し）で決める。
3. 予診の範囲（V-04）の値の確定は、実在の患者に使う前にオーナーが決める（区分3。Q-10。判断待ちには、実在の患者への使用が近づいたときに起こす）。
4. FHIR の Encounter の状態で、`pre_examined` を `arrived` にした（6.6）。継続管理（`care-followup.md`）が `triaged` を別に扱う場面が出たら見直す。
5. 【作った（#531 の設定の画面の実装の PR）】画面は 15.8・15.9 のとおり。危険は、範囲より名前の変更にある（過去の予診の表示が変わる）ので、名前を変える操作は画面に置かない（15.8。#1244）。以下は元の記述：測定の項目の管理の画面（管理者）は、このチケットに入れず、API だけを作る案を PM に出す（後のチケット案：「測定の項目の管理の画面」。目的：管理者が項目と範囲を画面で直せる。受入条件：7.1 の4つの口を使い、単位・桁を変えられないことと、範囲を設定していない項目が分かること。依存：#531。リスク区分：B（範囲は「確かめてから保存」で止めないため）。触るモジュール：画面だけ）。範囲の設定は既定で使わないので、画面がなくても CASE-01 は通る。
6. 他の職員が記録した予診の見え方は、確定した記録と同じで、誰の予診でも見える（下書きを持たないため。REQ-302 の4 の「他人の下書き」に当たるものがない）。
7. 【実装で決めた（#531 の実装の PR）】案のとおり、遷移させるのは中身に `preinterview.record` が要る予診（聞き取りか、身長・体重の標準の項目のほかの測定値を含む予診）を記録したときに限った（6.6 の表は `visit-flow.md` 6.1 に写した。試験は PI-12 の「身長・体重だけでは予診済みに進めない」）。以下は元の記述：管理栄養士や医師が身長・体重だけを記録した場合も、`accepted` の受付が「予診済み」に進む（6.6）。看護師の「予診待ち」（`status=accepted`）から患者が消え、血圧などを測らないまま診察に進みうる。REQ-106 の5 は看護師の予診を前提に書かれている。案：遷移させるのは `preinterview.record`（身長・体重だけの権限ではないもの）で記録したときに限る。実装の PR の着手前に決め、6.6 の表と PI-07 に書く（臨床安全のレビューの推奨4。業務の流れの漏れで、データの破損や取り違えではないため、実装の前に決めれば足りる）。
8. 【決めた（#1244、2026-12-26）】測定の項目の名前は、標準の項目も医療機関の項目も、作った後に変えない。版に名前の写しは持たせない（17節、ADR-0066）。名前の欄を出さない画面の設計（15.8）は、そのまま使う。

## 17. 測定の項目の名前を変えない（#1244）

書いた担当：設計担当（architect）。#531 の `【相談】architect`（2026-12-26）への答えと、PR #1243 のレビューの申し送り（コード R6、セキュリティ R5 の P-C・P-D）の行き先を決める。リスクA（確定した記録の表示の意味を守る）。

### 17.1 比べた案と、選んだもの

予診の版は項目の名前の写しを持たず、読むたびに今の名前を出す（`PreinterviewStore.MeasurementsAsync` の結合）。名前を変えると、確定した過去の版の名前もすべて変わる。

| 案 | 良いところ | 困るところ |
| --- | --- | --- |
| **A. 名前の変更を API と DB で断る（選んだ）** | 画面で見た名前と、記録の名前がいつも同じ。単位・桁と同じ決まり（3.2 の A）で、守りは DB の1か所。表も書き出しの形も変わらない | 打ち間違いも足し直しになり、経過が2つの項目に分かれる。文書の様式の結び直しが要る |
| B. 測定値の行に、記録したときの名前の写しを持つ | 名前を自由に直せ、過去の版は元の名前で出る | 同じ項目の ID に、意味の違う値が混ざる。文書の様式の欄は項目の ID で値を差し込むので、「腹囲」の欄に名前を変えた後の別のものが入る。看護師が古い名前の画面で入れた値が新しい名前で保存される。追記だけの表への列の追加と既存の行の埋め、書き出しの版上げ、名前を出す読みのすべての直しが要る |
| C. 今のまま、画面の注意だけで補う | 直しがない | 確定した記録の意味が、理由も履歴もなく変わる道が API に残る |

### 17.2 名前の変更を断る

`PUT /admin/measurement-items/{id}`：

- `name` は今と同じく必須。**保存してある名前と、文字がすべて同じとき（序数の比べ）だけ通す**。違えば 400 `measurement-item-immutable-field`（`field: "name"` を付ける）。何も書かない。標準の項目も医療機関の項目も同じ。
- **比べる前に、前後の空白を削らない。長さ・文字の検査もかけない。** 足すときの読み（`ReadNewItemName`）は削ってから検査するので、そのまま使うと、前後に空白や見えない文字のある名前（古い項目・取り込んだ項目）で「変えていない名前」を断り、範囲も「使わない」も変えられなくなる（コード R6）。標準と違う名前になっている標準の項目も、読んだ名前を送れば通る。標準の名前へ戻す変更は断る（過去の予診の名前が変わる）。
- 判定の順：項目がない（404）→ 変えられない欄（400。単位などと同じ所）→ 本文の形（400）→ `revision`（409）→ 標準の種類の重なり（409）→ 同じ名前（409。17.4）。`name` がない・文字でないものは、本文の形の誤り。
- 本文は、変えられない欄の確かめも含めて `RequestBody` を通して読む。名前や本文の項目の名前が UTF-8 として読めない（対になっていないサロゲート）ときは、500 でなく本文の形の誤り（400）にする（PR #1250 のコード R2・セキュリティ）。
- **受け取った名前を行に代入しない**（同じことを確かめるだけ。PR #1250 のセキュリティ R4）。

DB：新しい移行で、既にある関数 `records.measurement_item_keep_identity()` を `CREATE OR REPLACE` し、見る列に `name` を足す（`ZR001`。文は「符号・標準の種類・名前・単位・小数の桁は書き換えられません」）。表・列・権限は変えない。行も書き換えない。`Down` は元の関数に戻す。

### 17.3 作るときの名前

`POST /admin/measurement-items`：

- `standardKind` があれば、名前は 5.2 の表の既定の名前と同じでなければ 400（`name` の誤り）。今は「体重」の種類に「腹囲」と名付けて作れ、名前の変更を断っても同じ害が残るため。
- 制御文字に加え、見えない・向きを変える文字（Cf）、行と段落の区切り（Zl・Zp）、対になっていないサロゲートを 400 で断る（500 にしない）。足した後は直せないので、入口で止める。記録のひな形の名前の検査と同じ関数（`RecordText.IsForbidden`）を使い、決まりを2つ書かない。17.4 の比べる形にして何も残らない名前（ハングルの埋め草だけ、など）も、見た目が空なので 400。
- 前後の空白を削ってから保存するのは、今のまま。

### 17.4 同じに見える名前を断る（P-C）

版・時系列・引用に出るのは名前だけなので、同じ名前の項目が2つあると、どちらの値か読み分けられない。名前を後から直せなくなるので、作るときに止める。#1244 に含める（直す関数が 17.2・17.3 と同じ）。

- 比べる形：NFKC にそろえ、空白（全角を含む）と見えない文字（Cf と、分類は Cf でないが画面に出ない異体字セレクタ・結合の印・ハングルの埋め草・点字の空白。PR #1250 のコード R3）をすべて除き、大文字・小文字を区別しない。「血圧（上）」と「血圧(上)」、「SpO2」と「ＳＰＯ２」は同じ。比べるためだけに使い、保存する名前は変えない。
- 当てるのは**医療機関の項目**（`standardKind` なし）を、足すときと、使わない項目を「使う」に戻すとき。相手は、使っているほかの項目の名前と、標準の7つの名前（その標準の項目がなくても、使っていなくても断る）。同じなら 409 `measurement-item-name-exists`。相手が使っている項目なら `itemId` を付ける（標準の項目でも付ける）。標準の名前と重なり、その標準の項目を使っていないときは付けない。画面は、`itemId` がないか、その項目が標準の項目なら、「相手を使わなくすれば戻せる」と案内しない（標準の名前は、標準の項目を使っていなくても断るため。PR #1250 のコード R1）。
- **標準と違う名前の標準の項目**（#1244 の前に名前を変えたもの）も、「使う」に戻すときに同じように照らす（PR #1250 のセキュリティ R3）。「腹囲」と名付けた「体重」の種類の項目を、独自の「腹囲」を使っている間に戻すと、「腹囲」の欄が2つ並び、標準の側に入れた腹囲が体重として扱われるため。同じに見える名前がほかになければ戻せる（標準の名前でないことだけでは断らない。前からある項目を使えなくしないため）。
- 当てないもの：標準の名前のままの標準の項目（種類の重なりで守られている。古い同名の項目があっても標準を足せなくしない）、`active` を変えない変更（既に同じ名前が並んでいる項目の範囲を直せる）、使わない項目との同名（単位を間違えた項目の作り直し）。
- 足すときの順は、符号の重なり（409 `measurement-item-code-exists`）を先に確かめる。応答が届かず送り直したときに、自分が足した項目と名前が重なったと答えないため（15.9）。
- 同時に足す2人：`POST`・`PUT`・`/standard`（と開発用の種）は、行を読む前に、**医療機関ごとの勧告ロック**（`pg_advisory_xact_lock`。鍵は `records.measurement_item:<医療機関のID>`。`RecordStore.LockMeasurementItemsAsync`）を取ってから照らす。順はどれも「勧告ロック → 行」。表のロック（`SHARE ROW EXCLUSIVE`）にしないのは、ほかの医療機関の変更と取り込みを待たせないため（PR #1250 のセキュリティ R1。`AddStandardItemsAsync` の表のロックもこれに替えた）。予診の記録はこのロックを取らないので待たない。
- 一意の索引は置かない。同じ名前が既に並ぶ DB で移行が落ち、書き出しを取り込めなくなるため。

### 17.5 変えた職員と日時（P-D）

約束を変えない読みの追加なので #1244 に含めず、**#531 の設定の画面の実装の PR** で足した。形は次のとおり（API の試験は `Issue531MeasurementItemSettingsTests` の `LastChange_…`、画面の置き場は 15.8 の「実装で決めたこと」）。

- `GET /measurement-items` の各項目に `lastChange: {changedAt, changedBy: {staffId, displayName}}`。`measurement_item_change` のうち `revision` が最大の行から作る。行がない項目（開発用の種で入れたもの）は `null`。
- `settings.read` を持つ職員にだけ返す。ほかの職員の応答には欄ごと出さない（予診の入力には要らない）。

### 17.6 書き出し・取り込みと、確かめ方

名前は `records/measurement_item.ndjson` の `name` で往復し、版の表示はそこから出るので、列もファイルも足さず、形の版も上げない。取り込みに規則を2つ足す（`tenant-export.md` 18.2）：

- 項目の `revision` と同じ `revision` の変更の履歴の行の**すべて**と、`name` が同じこと（同じ `revision` の行を重ね、片方だけをそろえた細工も拒む。PR #1250 の臨床安全 R6・セキュリティ R2）。1つでも違えば `records.measurement_item_name_mismatch` で全体を拒む。通常の操作では、項目の変更と履歴を同じトランザクションで同じ値から書くので、いつも同じになる。項目の行だけを書き換えて過去の予診の名前を変える細工を止める（履歴もそろえて書き換えたものは止められない。取り込みのほかの照らしと同じ限界）。
- 変更の履歴が1行でもある項目には、項目と同じ `revision` の行があること。なければ `records.measurement_item_without_current_change` で全体を拒む。項目の `revision` をずらすか、同じ `revision` の履歴の行だけを消して、上の照らしをよける細工を止める。項目を足す・変える操作は必ず同じ `revision` の行を書くので、正しい書き出しは拒まない。
- この2つは書き出しのファイルの中だけで決まるので、医療機関の行を作る前の検証（`tenant-export.md` 6.2 の手順3まで。`ValidateAsync`）で確かめ、拒んだときは医療機関の行も残さない。
- **拒まないもの**：履歴の行が1行もない項目（開発用の種。履歴の行をすべて消した書き換えと見分けられない。残る危険）、名前を変えたことのある項目（履歴の古い行の名前が違う）、標準と違う名前の標準の項目、同じ名前の使っている項目、見えない文字の入った名前。どれも #1244 の前の正しい操作でできる。

受入テスト（実装より先に `qa` が書く。名前に番号と #1244 の受入条件を入れる）：

| 番号 | 確かめること | 受入条件 |
| --- | --- | --- |
| PI-20 | `PUT` で名前を変えると、標準の項目も医療機関の項目も 400 `measurement-item-immutable-field`（`field = name`）。前後に空白を足しただけでも同じ。名前・`revision`・変更の履歴・監査の件数が変わらない。名前を同じにして範囲・並び順・使う／使わないを変えると 200 | 1・2・3 |
| PI-21 | 「変えていない名前」を断らない：標準と違う名前の標準の項目、前後に空白のある名前、見えない文字の入った名前のそれぞれで、読んだ名前を送って範囲を変えられ、使わないにできる。標準の名前へ戻す変更は 400 | 2 |
| PI-22 | DB：`name` の UPDATE を、`zero_app` でも所有者でも `ZR001` で拒む。範囲だけの UPDATE は通る。移行の前の版に、名前を変えたことのある項目と予診を入れてから当てると、行が変わらず、その後の名前の UPDATE が拒まれる | 1・3 |
| PI-23 | 過去の版の表示：「腹囲」で第1版を記録し、訂正して第2版を作り、名前の変更を試みて断られ、「腹囲」を使わなくして「腹囲（立位）」を足す。受付ごとの読み・版の一覧の全部の版・時系列・引用の候補・文書の候補で、前の値は「腹囲」のまま。「腹囲」を持ち越した第3版も「腹囲」。新しい予診の値は「腹囲（立位）」。取消した予診も同じ | 1・3 |
| PI-24 | 作るとき：標準の種類に標準と違う名前は 400。見えない文字・行の区切り・対でないサロゲートの名前は 400（500 でない）。項目は増えない | 2 |
| PI-25 | 同じ名前（17.4）：同じ文字、全角と半角、空白の有無、大文字と小文字、標準の7つの名前（標準の項目がないときも）を 409。「使う」に戻すときも 409。同時に2人が足すと片方だけ入る。通るもの：使わない項目と同名、別の医療機関と同名、既に同じ名前が並ぶ項目の範囲の変更、標準の項目の追加。同じ符号の送り直しは `measurement-item-code-exists` | （P-C） |
| PI-26 | 書き出し・取り込み：PI-23 の場面を往復し、取り込み先の版の一覧・時系列の項目の名前が元と同じ。上の「拒まないもの」5つを含む書き出しが入る。項目の `name` だけを書き換えた書き出し（ハッシュ値は直す）を、`records.measurement_item_name_mismatch` で何も書かずに拒む | 4 |

- 実装で決めたこと（17.4 の標準と違う名前の項目・画面に出ない文字・`itemId`・医療機関ごとのロック、17.6 の2つ目の規則）は、開発担当が `Issue1244DecidedInImplementationTests`・`Issue1244CurrentChangeExportTests` で確かめる。
- 実装の PR で壊して確かめる：トリガーから `name` の条件を外すと PI-22 が、API の比べを外すと PI-20 が、取り込みの規則を外すと PI-26 が落ちる。
- 名前を変えた後の状態は API では作れない。試験では管理の接続（`AdminConnectionString`）で `session_replication_role = replica` を使ってトリガーを外し、項目の名前・`revision` と履歴の行をそろえて入れる（`Issue535QuotationExportTests` の (2) の逆向きと同じ作り方）。

### 17.7 触るものと、直す試験

- Records だけ：`PreinterviewEndpoints.cs`（17.2〜17.4）、移行1つ、`RecordsPortability.Preinterviews.cs`（17.6）。表の権限と関門の規則（`DatabasePrivilegeRules.cs`）は変わらない。Documents のコードは変えない。
- 残すもの：引用と文書の取り込みの照らしが使う「これまでに持った名前」（`GetNamesEverUsedAsync` と、引用の側の同じ照らし）。17.6 の「拒まないもの」に要る。コメントの「管理者が後から変えられる」は「#1244 の前は変えられた」に直した。
- 今の試験のうち、次の4件は場面を API で作れなくなる。**確かめる中身は変えず、場面の作り方だけを直す**（関門の変更として理由を PR に書く）：

| 試験 | 今の作り方 | 直し方 |
| --- | --- | --- |
| `Issue535QuotationExportTests.QT13_overlap_3_…` | `PUT` の名前の変更と引用の保存を重ねる | 引用を保存した後、管理の接続で、変更の時刻が引用より前の「名前を変えた」状態を作る。重なりそのものは、もう起きない |
| `Issue550ExportTests.DOC27_HZ308_corrections_…` の (d) | `PUT` で「体重（着衣）」に変える | 管理の接続で変える |
| `Issue550ReviewFixTests.DOC27_HZ315_copies_with_invisible_characters_…` | `PUT` で見えない文字を入れる | 同じ |
| `Issue531PreinterviewTests.PI12_…` | 独自の「体重」を `POST` で足す | 管理の接続で足す（「名前が体重でも身長・体重に含めない」を引き続き確かめる） |

### 17.8 危険事象の候補（#1244 の実装の PR で `hazards.md` に足した。正本は `hazards.md` の各行）

| 候補 | 足す先 | 中身 |
| --- | --- | --- |
| NM-H1（15.11 の PI-H5） | HZ-188 | 測定の項目の名前を変え、確定した過去の値が別のものの値として読まれる。対策：API とトリガーで断る（17.2）、標準の種類は標準の名前だけ（17.3）。試験：PI-20〜24。残る危険：#1244 の前に名前を変えた項目の過去の版は、今の名前のまま出る（架空のデータだけ） |
| NM-H2 | HZ-189 | 同じに見える名前の項目が2つ並び、値を別の欄に入れる・どちらの値か読み違える。対策：17.4。試験：PI-25。残る危険：「腹囲」と「おなか回り」のような言い換えは止められない。既に並んでいる同名の項目は、管理者が片方を使わなくするまで残る |
| NM-H3 | HZ-190（起こりうることも対策も NM-H1 と違うので分けた。PR #1250 の臨床安全 R3） | 足し直しで経過が2つの項目に分かれ、前の値を見落とす。文書の様式の欄が前の項目を指したままで、新しい値が候補に出ず、前の古い値だけが出る。対策：前の値は前の名前で読め、候補に日付が出る（`documents.md` 6節）。残る危険：管理者が様式の結び直しを忘れる |
| NM-H4 | HZ-135 | 取り込みで、項目の名前だけを書き換えた書き出しにより、過去の予診の名前がすべて変わる。対策：17.6 の規則。試験：PI-26。残る危険：履歴もそろえた書き換え、履歴の行をすべて消した書き換え |
