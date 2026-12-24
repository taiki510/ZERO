# 予診：測定値と聞き取りの記録（構造・データ・API）

- チケット：#531（M3-02、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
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
- 書き換えさせない列：`tenant_id`・`id`・`code`・`standard_kind`・`unit`・`decimal_places`。所有者が移行ファイルで作る `BEFORE UPDATE` のトリガーで拒む（`visit-flow.md` 5節の形）。書き換える列は `name`・`range_low`・`range_high`・`display_order`・`active`・`revision`。単位を直すときは、新しい項目を作り、古い項目を `active = false` にする。行は消さない（`zero_app` に DELETE を与えない）。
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
| `GET /measurement-items?includeInactive=` | `preinterview.record.height_weight.view` か `settings.read` | 項目の一覧（ID・符号・標準の種類・名前・単位・桁・範囲・順・有効・`revision`）。既定は有効な項目だけ。範囲は入力の画面が先に注意を出すために返す（判定はサーバーの 6.2 の6） |
| `POST /admin/measurement-items` | `settings.update`（管理者） | 本文 `{requestId, code, name, standardKind?, unit, decimalPlaces, displayOrder, rangeLow?, rangeHigh?}`。標準の種類なら単位・桁は 5.2 の表のとおりでなければ 400 |
| `POST /admin/measurement-items/standard` | `settings.update` | 有効な標準の項目がない種類だけを、範囲なしで足す（新しい医療機関の準備。何度呼んでも同じ） |
| `PUT /admin/measurement-items/{id}` | `settings.update` | 本文 `{name, displayOrder, active, rangeLow, rangeHigh, expectedRevision}`。単位・桁・符号・種類は受けない（送られたら 400 `measurement-item-immutable-field`）。`revision` が違えば 409 `measurement-item-revision-conflict` |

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
| 版の `recordedBy` が `recordedAt` の時点で、版の中身に要る操作（`preinterview.record`、身長・体重だけなら `preinterview.record.height_weight`）を持ち、`recordedProfession` が時点の職種から 5.3 の規則で決まる値と同じ。取消の `voidedBy` が予診の `createdBy` と同じ（6.4） | Records が `IPortableStaffCheck` の時点の職種で | `role.not_held_at_time`、`records.preinterview_profession_mismatch`、`records.preinterview_voided_by_not_author` |
| 遷移 `preinterview_recorded` の `sourceId` が、同じ受付の予診の版1の ID で、`changedBy` がその版の `recordedBy` と同じ（`billing_submitted` の (w) と同じ形。Reception は職員の実在だけを確かめ、Records が確かめる） | Records が、Reception の足す口（`IPortableEncounterCheck` に `preinterview_recorded` の遷移を `(encounterId, sourceId, changedBy)` で返すもの。`GetBillingSubmittedSourcesAsync` と同じ形）で | `records.status_source_mismatch`、`records.status_changed_by_mismatch` |
| 遷移の並び：`accepted → pre_examined` と `pre_examined` からの遷移を、許す遷移の一覧に足す（6.6） | Reception（`ReceptionPortability.Transitions`） | 既存の `reception.transition_not_allowed` |

逆向き（予診はあるのに受付が `accepted` のまま）は確かめない。通常の書き込みで、予診の作成と遷移は同じトランザクションで書くが、`pre_examined` 以降の受付に後から記録した予診では遷移を作らない（6.6）ので、予診の有無から遷移の有無を決められないため。
- 将来：FHIR / JP Core への変換（JP Core のバイタルサインの Observation）は、標準の種類から LOINC の符号を決めて `fhir-interchange.md` に足すチケットで行う。独自の項目は LOINC を持たないので、ZERO の独自のコード体系で出す。

## 15. 画面と操作の流れ

（画面設計担当 `ux-designer` が足す。受付一覧の「予診待ち」から患者を開く流れ（開いている患者の切り替えの共通の仕組み。#224、HZ-007）、予診の入力の面（項目ごとの数値の欄と、その横に固定で出す単位。単位は選ばせない）、測った日時（既定は今、直せる）、範囲の外の確かめ（422 の応答から「範囲の外。値を確かめてから保存」）、聞き取り、訂正・取消（理由）、診察画面の予診の面、時系列の予診の行、管理者の項目の画面（16節の5でチケットを分ける案）。）

画面の節に必ず入れること（API はこれらを区別できる形にしてある）：

- 範囲の外の確かめの文言は「入力の確かめ」に限り、「異常」「高値」と書かず、保存した後の表示に印を付けない（10節）。
- 単位は欄の横に文字で出し、選ばせない（項目ごとに1つ。7.1 の `unit`）。
- 管理栄養士の画面では身長・体重だけを出し、ほかを「ない」と読ませない（6.8 の `withheld`）。
- 測った日時と記録した日時を見分けられるように出す（REQ-106 の4）。
- 単位の表示名（`Cel` → ℃、`mm[Hg]` → mmHg、`/min` → 回/分 など）を1か所で決め、`MeasurementUnit` のすべての値に表示名があることを PI-11 と同じ形で試験する（生の UCUM の符号を出さない）。
- 予診の画面には、段L5「本日の検査」の下・予診の入力の上に、読むだけの病名の段D6 を置く（`diseases-ui.md` 14.1・14.6・14.7。#848。REQ-407 の6・8）。予診の画面の積み方・面を変えるときは、段D6 の置き場（14.1）と、6件の病名で予診の入力の最初の欄が 1366×660 で見えるか（DC-V6）も一緒に照らす。

## 16. 未決事項

1. 訂正・取消を書いた職員だけに限ると、書いた看護師が不在のとき誤った値を直せない。別の患者の受付に記録した予診も取消できず、その受付の取消も止まったままになる（6.7）。`record-corrections.md` 15節の3（医師の記録で同じ）と一緒に、本番の前に決める。
2. 血圧の上下の取り違え（上 < 下）や片方だけの入力に、確かめ（b）と同じ「確かめてから保存」を当てるか。REQ-106 の3は範囲だけを求めているので、今は作らない。架空の流れで困ったら M3-22（危険事象の一覧の見直し）で決める。
3. 予診の範囲（V-04）の値の確定は、実在の患者に使う前にオーナーが決める（区分3。Q-10。判断待ちには、実在の患者への使用が近づいたときに起こす）。
4. FHIR の Encounter の状態で、`pre_examined` を `arrived` にした（6.6）。継続管理（`care-followup.md`）が `triaged` を別に扱う場面が出たら見直す。
5. 測定の項目の管理の画面（管理者）は、このチケットに入れず、API だけを作る案を PM に出す（後のチケット案：「測定の項目の管理の画面」。目的：管理者が項目と範囲を画面で直せる。受入条件：7.1 の4つの口を使い、単位・桁を変えられないことと、範囲を設定していない項目が分かること。依存：#531。リスク区分：B（範囲は「確かめてから保存」で止めないため）。触るモジュール：画面だけ）。範囲の設定は既定で使わないので、画面がなくても CASE-01 は通る。
6. 他の職員が記録した予診の見え方は、確定した記録と同じで、誰の予診でも見える（下書きを持たないため。REQ-302 の4 の「他人の下書き」に当たるものがない）。
7. 【実装で決めた（#531 の実装の PR）】案のとおり、遷移させるのは中身に `preinterview.record` が要る予診（聞き取りか、身長・体重の標準の項目のほかの測定値を含む予診）を記録したときに限った（6.6 の表は `visit-flow.md` 6.1 に写した。試験は PI-12 の「身長・体重だけでは予診済みに進めない」）。以下は元の記述：管理栄養士や医師が身長・体重だけを記録した場合も、`accepted` の受付が「予診済み」に進む（6.6）。看護師の「予診待ち」（`status=accepted`）から患者が消え、血圧などを測らないまま診察に進みうる。REQ-106 の5 は看護師の予診を前提に書かれている。案：遷移させるのは `preinterview.record`（身長・体重だけの権限ではないもの）で記録したときに限る。実装の PR の着手前に決め、6.6 の表と PI-07 に書く（臨床安全のレビューの推奨4。業務の流れの漏れで、データの破損や取り違えではないため、実装の前に決めれば足りる）。
