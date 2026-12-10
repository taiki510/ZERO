# 会計連携 BL-4：診療行為・病名（中途データ）の送信と、警告つき受理

- チケット：#430（BL-4。リスクA）。この設計メモは #430 の受入条件の1つ目（着手前の設計）。実装は #430 で行う
- 土台：`docs/specs/billing-link-m3.md`（以下「m3」。4.1 の `visit_link`、4.2、5節の部品の口、6.1〜6.3、9節の BL-4）、`docs/specs/visit-flow.md` 5.3・6.5・6.6・10.5、`docs/specs/billing-link.md`、`docs/specs/prescriptions.md`（量の型 4.3、`DoseRules` 4.4、13節の2）
- 関連するADR：ADR-0035（決定1〜3・5・7）、ADR-0006、ADR-0023（決定4・6）、ADR-0036（決定1・3）
- 関連する調査：`docs/research/weborca-mock-comparison.md` 2.4 の #7・#9（以下「報告」）、`docs/research/orca-weborca-api.md` 2.8節、見本 `tests/fixtures/weborca/`（m1〜m7、x4・x5・r1）
- 要求：REQ-501 の1・4・5・8、REQ-502 の2・4、REQ-503 の4・7
- 危険事象：HZ-106、HZ-107、HZ-111

## 1. 目的と利用場面

ADR-0035 で、診療行為・病名（中途データ）は、ZERO の受付とレセコンの受付の結び付け（`billing_link.visit_link`）がある受付についてだけ、医事職員の操作で送ると決めた。この設計メモは、その送信の台帳（明細の表）、部品の口、ORCA のエラー80（同じ日・同じ診療科の2回目）の読み方、警告つきの成功（`K1`〜`K3`）の扱いを決める。

| 誰が | いつ | 何をする | この設計で特に守ること |
| --- | --- | --- | --- |
| 医事職員 | 医師が記録と処方を確定した後（`zero` では来院の送信が受理された後、`receipt_system` ではレセコンの受付を結び付けた後） | 送る内容の下見を見てから、中途データを送る | 確定したものだけを送る。量は量の基準つきのまま送り、決まった規則でしか変換しない。変換できない行があれば送らない |
| 医事職員 | 送信が「不明」になったとき | 照会する | レセコンに同じ日の診療データが見つかっても、それが ZERO の送信のものだと確かめられなければ受理と読まない |
| 医事職員 | 受理の後 | レセコンの画面で中途データを開き、会計を確定する | `receipt_system` では、受理と同時にレセコンの受付に「会計待ち」の印が付く |
| 医事職員 | 一覧で | 「警告つき受理」「一部だけ登録」「相違」を絞り込む | 成功と同じ見た目にしない |

ZERO は診療報酬を計算しない（ADR-0006）。初診料・再診料・処方箋料などの算定の項目は送らない。医事職員がレセコンで中途データを開いて足す（`orca-weborca-api.md` 2.4節の方式A）。

## 2. 受入条件との対応（#430）

| #430 の受入条件 | 満たす所 |
| --- | --- |
| 1. 設計メモ（`kind = 'medical_data'` と明細の表、部品の口、エラー80） | この設計メモ（4・5・6節） |
| 2. 確定済みの処方・指示・病名だけ。結び付けがなければ 409 | 3節の1、6.1 の手順 |
| 3. 対応がなければ送らない。変換できない量は送らずに知らせる | 3節の3、4.4、6.1 |
| 4. 部分的な成功を成功にしない。「既に同日の診療データがある」は照会で確かめる | 6.3（`partial`）、6.4（エラー80） |
| 5. 警告つき受理を来院の送信にも当て、絞り込みに入れる。見本の読み方を部品の試験に | 6.5、7.1 の MD-09・MD-10 |
| 6. `receipt_system` で「会計待ち」の印 | 6.6 |
| 7. 模擬の相手と台本 | 5.4 |
| 8. HZ-111 の行を直す | 8節 |

## 3. 比べた案と選んだもの

| 論点 | 採用 | 採らなかった案と理由 |
| --- | --- | --- |
| 1. 送る範囲 | 確定した処方（#421）と、確定した病名（病名のチケットの後。BL-4b）。検査・処置の指示は、指示のチケットができたときに同じ形で足す。**1つの受付の中途データは、1回の送信にまとめる**（処方と病名を別々に送らない） | 処方と病名を別の送信にする：ORCA は同じ患者・日・診療科の2回目をエラー80 で拒む（報告 #9）。病名を別の口（`diseasev3`）で送る形は M4 の部品の中で選べるよう、部品の口は「1つの受付の中途データ」を1つの値で受ける（5節） |
| 2. 明細の持ち方 | 種類ごとの子の表（`submission_drug_item`・`submission_drug_item_timing`、BL-4b で `submission_disease_item`）。送った値を型つきの列で持つ | 明細を JSON の列で持つ：量・単位・基準の組を DB の制約で縛れない（REQ-501 の8、HZ-111）。1つの表に種類の列：種類ごとに必須の列が違い、CHECK が読みにくくなる |
| 3. 薬のレセコン側のコード | 医薬品マスタ（Orders）の薬に、レセプト電算処理用のコード（以下「請求用コード」。全国共通の9桁）の列を足す。BillingLink の対応表にしない | BillingLink に薬の対応表を置く：数千の薬を医療機関ごとに手で対応づけることになり、打ち間違いが別の薬の会計になる。請求用コードはレセコンによらない全国の識別子で、本物のマスタ（OQ-09）がもともと持つ |
| 4. 送る量の基準 | 「レセコンが求める基準」を BillingLink の1つの規則（4.4）で決め、Orders の `DoseRules` でだけ変換する。変換できない行が1つでもあれば受付ごと送らない（REQ-501 の8） | 部品が変換する：部品ごとに規則が変わり、`DoseRules` の外で計算することになる（prescriptions.md 4.4 の「自分で計算しない」）。時点ごとの量を足して1日量にする：時点ごとに違う量は1日量の欄に入れない決まり（REQ-402 の14）と食い違う。時点ごとの量はそのまま送る |
| 5. 相手の中途データの識別子の置き場 | 結果の表に `external_data_ref` を足し、試行と結果に送信の種類 `submission_kind` を持たせて、来院の識別子と中途データの識別子を DB で取り違えない | 今の `external_visit_ref` に入れる：ORCA の `Medical_Uid` も形は通るので、来院の識別子として結び付けや照会に紛れても DB が止めない |
| 6. エラー80 の読み方 | 失敗でなく `unknown`（原因 `duplicate_suspected`）にし、照会で「ZERO の送信のものか」を確かめる（6.4。ADR-0035 決定5 を中途データに当てる） | `rejected` にする：届いていた送信を「拒否」と見せ、送り直しが続く。`accepted` と読む：レセコンの職員が手で入れた中途データを、ZERO の送信の受理と読む（HZ-107） |
| 7. 送る前の確かめ | `zero`・`receipt_system` のどちらでも、送る前に相手のその日の中途データを引き、ZERO の送信にない同じ患者・日・診療科の中途データがあれば送らない（ADR-0035 決定7 を中途データに当てる） | 確かめない：エラー80 は相手が会計まで済ませた診療データを見ないかもしれない（確かめていない。7.2）。見ないなら同じ診療が二重に会計される |
| 8. 部分的な成功 | 結果 `partial`・状態「一部だけ登録」（新しい値）。送り直しは受けず、レセコンで直す（M3）。削除して送り直すのは BL-5 | `rejected` に含める：送り直すとエラー80 で止まり、残ったものが職員に見えない。`accepted` に含める：REQ-503 の7 に反する |
| 9. 警告つきの成功 | 部品の結果に `AcceptedWithWarning(Ref, Code)` を足し、結果 `accepted_with_warning`・状態「警告つき受理」。来院の送信にも当てる。受理と同じく結び付けを作り、次へ進める | `Accepted` に印を付ける：呼ぶ側が印を見落としても型の検査で気づけない |
| 10. ORCA の見本の読み方の置き場 | ORCA の部品の最初の一部として、応答の結果コードを部品の結果に分ける純粋な関数だけを `src/Zero.ReceiptSystem.Orca/` に置き、見本を読む試験を付ける。通信・登録はしない（`BillingLink:Adapter` は今のまま `mock` だけ） | 模擬の相手に ORCA の結果コードを読ませる：模擬は応答を読み解かない決まり（報告 3節）。BillingLink に置く：ORCA の知識が部品の境目の内側に入る（ADR-0023 決定6） |

ADR は書かない。ADR-0035 決定5・7（照会で見つけたものは比べてから受理と読む、送る前に相手にあるものを確かめる）を中途データに当てたもので、新しい方針を足さないため。3節の3（マスタに請求用コードの列を足す）は Orders の表の変更なので、prescriptions.md 5.2 に1行を足した（10節）。

## 4. データモデル

すべての表は `tenant_id` を持ち、ADR-0015 の行単位のセキュリティ（`FORCE`）と照会の共通フィルタの対象にする。表の性格は `DatabasePrivilegeRules` と起動時の確かめに同じPRで載せる。CHECK は、NULL になれる列を NULL にした行を当てて拒まれることを試験で確かめる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。

### 4.1 `billing_link.submission` に足すもの

| 列 | 型 | 制約 |
| --- | --- | --- |
| `kind` | | CHECK を `kind IN ('visit_registration','medical_data')` に広げる（`medical_data_deletion`・`visit_cancellation` は BL-5 で足す） |
| `visit_link_id` | `uuid` | NULL 可。`CHECK ((kind = 'medical_data') = (visit_link_id IS NOT NULL))`。`FOREIGN KEY (tenant_id, visit_link_id, encounter_id, patient_id, external_patient_number, service_date, department_code) REFERENCES billing_link.visit_link (tenant_id, id, encounter_id, patient_id, external_patient_number, service_date, receipt_department_code)`（参照先に同じ列の `UNIQUE` を足す） |
| `drug_item_count` | `integer` | NULL 可。`CHECK ((kind = 'medical_data') = (drug_item_count IS NOT NULL))`、`CHECK (drug_item_count IS NULL OR drug_item_count >= 0)` |
| `disease_item_count` | `integer` | 同上（BL-4 では常に 0。BL-4b で病名を入れる） |

- 中途データの明細が1つ以上あること：`CHECK (kind <> 'medical_data' OR (drug_item_count IS NOT NULL AND disease_item_count IS NOT NULL AND drug_item_count + disease_item_count >= 1))`。件数と明細の行の数が合うことはアプリが書くときに確かめ、試験で見る（DB の CHECK は他の表を数えられない）。
- 外部キーで、中途データの送信の受付・患者・患者番号・診療日・診療科が、結び付けたレセコンの受付のものと同じになる（HZ-106・HZ-107）。患者の対応を結び付けの後に付け替えると、送信の手順で 409 `patient-link-changed` になる（6.1 の手順6）。
- 中途データの行の `physician_code`・`physician_link_id` は、来院の送信と同じく担当医の対応表の値を入れる（`receipt_system` でも中途データは医師コードを送る。見本 m1）。`department_link_id`・`department_id` は、結び付けの診療科コード（`visit_link.receipt_department_code`）を今の対応表で引いた行を入れる。対応がなければ 409 `department-link-missing`。
- 既存の NOT NULL の列（`visit_kind`・`finalized_record_count`）は中途データでも受付の値を入れる（`finalized_record_count >= 1` は中途データでも成り立たせる。確定した医師の記録のない受付は送らない）。`visit_time` は中途データでは NULL（来院の必須の CHECK は `kind <> 'visit_registration'` の行に当たらない）。
- 中途データの行は持ち主を必ず持つ：`CHECK (kind <> 'medical_data' OR owner IS NOT NULL)`（今の `ck_submission_owner` は NULL を通すため。6.2・6.6 は `owner` で分ける）。
- 同じ受付の中途データは1つ：今の `UNIQUE (tenant_id, encounter_id, kind, generation)` で守られる。
- レセコンから見た中途データの鍵（患者番号・診療日・診療科。エラー80 の鍵）ごとに1つ：`CREATE UNIQUE INDEX ux_submission_medical_data_key ON billing_link.submission (tenant_id, external_patient_number, service_date, department_code) WHERE kind = 'medical_data' AND generation = 1`。`receipt_system` で同じ日・同じ診療科の2つのレセコンの受付を2つの ZERO の受付に結び付けた場合、2つ目の中途データは 409 `same-day-medical-data-submitted` で止める（M3。来院の送信の 6.3 の扱いと同じ。2つ目はレセコンで直接入れる）。この索引があるので、照会（6.4）で見つけた中途データを「同じ鍵の別の ZERO の送信のもの」と取り違えない。

### 4.2 試行と結果に足すもの

`billing_link.submission_attempt`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `submission_kind` | `text` | 非NULL、既定 `'visit_registration'`（既存の行はすべて来院の送信なので、既定で埋めてよい。既定は移行の後に外し、新しい行ではアプリが入れる）。`CHECK (submission_kind IN ('visit_registration','medical_data'))`。`FOREIGN KEY (tenant_id, submission_id, submission_kind) REFERENCES billing_link.submission (tenant_id, id, kind)`（参照先に `UNIQUE (tenant_id, id, kind)` を足す）。`UNIQUE (tenant_id, id, submission_kind)` |

`billing_link.submission_attempt_result`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `submission_kind` | `text` | 試行と同じ足し方。`FOREIGN KEY (tenant_id, attempt_id, submission_kind) REFERENCES billing_link.submission_attempt (tenant_id, id, submission_kind)` |
| `outcome` | | CHECK に `'accepted_with_warning'`・`'partial'` を足す。試行の種類との組：`mode = 'send'` のときだけ（照会の結果にはならない） |
| `external_data_ref` | `text` | NULL 可。`CHECK (external_data_ref IS NULL OR external_data_ref ~ '^[0-9A-Za-z_-]{1,64}$')`（ORCA の `Medical_Uid` は36文字の uuid の形） |
| `partial_registered` | `text[]` | `CHECK ((outcome = 'partial') = (partial_registered IS NOT NULL))`、`CHECK (partial_registered IS NULL OR (cardinality(partial_registered) = 1 AND partial_registered <@ ARRAY['drugs','diseases']::text[]))`（相手に残ったもの。REQ-503 の7） |

識別子と種類の組（取り違えを DB で止める）：

- `CHECK (submission_kind <> 'medical_data' OR external_visit_ref IS NULL)`、`CHECK (submission_kind <> 'visit_registration' OR external_data_ref IS NULL)`。
- 識別子が要る結果：`CHECK ((outcome IN ('accepted','accepted_with_warning','found','found_different','partial')) = (external_visit_ref IS NOT NULL OR external_data_ref IS NOT NULL))`（今の `external_visit_ref` だけの CHECK を置き換える。`partial` は来院の送信には起きないので、`CHECK (outcome <> 'partial' OR submission_kind = 'medical_data')` も置く）。
- 警告の符号：`CHECK (outcome <> 'accepted_with_warning' OR error_code IS NOT NULL)`（相手の警告の符号を `error_code` に入れる。警告の文言は保存しない。患者の情報を含みうるため。REQ-501 の6）。
- `different_items` の許す値に `'registered_at'` を足す（中途データの照会だけで使う。来院の照会の値は今のまま）。
- `unknown_cause` の `'duplicate_suspected'`（来院の16 で使っているもの）を、エラー80 にも使う（6.4）。許す値に `'unrecognized_warning'`（意味を確かめていない `K` の値。5.1）を足す（来院・中途データの両方）。
- 結び付けの元（`visit_link.source_attempt_id`）は来院の送信の試行だけを指すこと：`visit_link` に `source_attempt_kind text` を足し `CHECK ((owner = 'zero') = (source_attempt_kind IS NOT DISTINCT FROM 'visit_registration'))`、外部キーを `(tenant_id, source_attempt_id, source_attempt_kind)` で結果の表に結ぶ（中途データの受理で結び付けを作らない）。参照先の結果の表に `UNIQUE (tenant_id, attempt_id, submission_kind)` を足す。移行では、既存の `owner = 'zero'` の行に `source_attempt_kind = 'visit_registration'` を埋めてから CHECK と外部キーを付ける（`receipt_system` の行は NULL のまま）。

### 4.3 明細の表

| 表 | 性格 | `zero_app` の権限 | チケット |
| --- | --- | --- | --- |
| `billing_link.submission_drug_item` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-4 |
| `billing_link.submission_drug_item_timing` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-4 |
| `billing_link.submission_disease_item` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-4b |
| `billing_link.awaiting_billing_mark` | 確定版・保存期間あり（追記だけ） | SELECT、INSERT | BL-4 |

`submission_drug_item`（送った薬の1行。処方の確定版の1行から作る）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`submission_id` | `uuid` | 非NULL。`submission_kind text NOT NULL CHECK (submission_kind = 'medical_data')`、`FOREIGN KEY (tenant_id, submission_id, submission_kind) REFERENCES billing_link.submission (tenant_id, id, kind)` |
| `item_no` | `smallint` | 主キー `(tenant_id, submission_id, item_no)`、`CHECK (item_no BETWEEN 1 AND 200)` |
| `prescription_id`・`prescription_version_id`・`line_no` | `uuid`・`uuid`・`smallint` | 非NULL（元の処方の確定版と行。スキーマをまたぐ外部キーは張らない。BL-5 の「送った後に変わった」の比べに使う）。`UNIQUE (tenant_id, submission_id, prescription_version_id, line_no)` |
| `drug_code` | `text` | 非NULL（ZERO の薬の符号。`DrugCode` の形） |
| `drug_claim_code` | `text` | 非NULL、`CHECK (drug_claim_code ~ '^[0-9]{9}$')`（送った請求用コード） |
| `drug_name` | `text` | 非NULL（版の行の名前の写し。「何が残ったか」を示すため。患者の情報ではない） |
| `dispensing` | `text` | 非NULL、`CHECK (dispensing IN ('outside','inside'))` |
| `route` | `text` | 非NULL、`CHECK (route IN ('oral','injection','external'))` |
| `dose_mode` | `text` | 非NULL、`CHECK (dose_mode IN ('uniform','per_timing'))` |
| `dose_amount` | `numeric(14,4)` | `uniform` なら非NULL、`per_timing` なら NULL。`CHECK (dose_amount IS NULL OR dose_amount > 0)` |
| `dose_unit` | `text` | 非NULL（`DoseUnitCode`） |
| `dose_substance` | `text` | 非NULL、`CHECK (dose_substance = 'product')`（送るのは製剤量だけ。4.4） |
| `dose_per` | `text` | 非NULL、`CHECK (dose_per IN ('once','daily'))` |
| `usage_code`・`times_per_day` | `text`・`smallint` | `usage_code` は非NULL。`times_per_day` は NULL 可（頓用） |
| `duration_kind`・`duration_value` | `text`・`integer` | 非NULL。`CHECK (duration_kind IN ('days','times'))`、`CHECK (duration_value BETWEEN 1 AND 999)` |
| `conversions` | `text[]` | 非NULL、既定 `'{}'`。`CHECK (conversions <@ ARRAY['daily_from_once','product_from_ingredient']::text[])`（元の量から送った量へ当てた `DoseRules` の規則。何もしなければ空） |

量の組の CHECK（4.4 の「送る基準」を DB でも縛る。右の項は NULL にならない形で書く）：

- `CHECK (dose_mode <> 'uniform' OR (dose_amount IS NOT NULL AND dose_per = CASE duration_kind WHEN 'days' THEN 'daily' ELSE 'once' END))`
- `CHECK (dose_mode <> 'per_timing' OR (dose_amount IS NULL AND dose_per = 'once' AND duration_kind = 'days'))`
- `UNIQUE (tenant_id, submission_id, item_no, dose_mode)`（時点ごとの量の参照先）

`submission_drug_item_timing`（時点ごとの量。`per_timing` の行だけ）：`tenant_id`・`submission_id`・`item_no`、`item_dose_mode text NOT NULL CHECK (item_dose_mode = 'per_timing')`、`FOREIGN KEY (tenant_id, submission_id, item_no, item_dose_mode) REFERENCES billing_link.submission_drug_item (tenant_id, submission_id, item_no, dose_mode)`、`timing`（`morning`・`noon`・`evening`・`bedtime`。主キー `(tenant_id, submission_id, item_no, timing)`）、`amount numeric(14,4) NOT NULL CHECK (amount > 0)`。`per_timing` の行に時点が1つ以上あることはアプリが確かめ、試験で見る。

- 明細の行は、送信の行と同じトランザクション1で書く。送り直し・照会はこの行をそのまま使う（同じ内容しか送らない。visit-flow.md 5.3）。
- C# の型：明細は `MedicalDataDrugItem`（`DrugClaimCode`（9桁の値の型。`ToString()` は値をそのまま出してよい。患者の情報でない）、量は Orders の `LineDose`（`UniformDose`／`TimedDoses`））で持ち、素の `decimal`・`string` で受け渡さない。DB との読み書きは `PrescriptionStore` と同じく量の型の生成の関数を通す。

`submission_disease_item`（BL-4b。#467 で作った。移行 `20261213090000_MedicalDataDiseases`。主病の列は SQL の予約語を避けて `is_primary`、`disease_name` は1〜200文字、`modifier_codes` は20個まで・NULL の要素なし、`outcome_on >= started_on`。病名の ID・版の ID はスキーマをまたぐので外部キーを張らない。同じ版を2行に書かないことはアプリが守る）：`submission_id`・`submission_kind`（上と同じ外部キー）、`item_no`（1〜50）、`disease_id`・`disease_version_id`、`disease_claim_code`（`^[0-9]{7}$`。未コード化の病名の符号を含む）、`disease_name`（未コード化のときだけ非NULL）、`modifier_codes text[]`（各要素 `^[0-9]{4}$`）、`started_on date` 非NULL、`suspected boolean` 非NULL、`primary boolean` 非NULL、`outcome`（`none`・`cured`・`died`・`discontinued`・`transferred`）と `outcome_on`（`CHECK ((outcome = 'none') = (outcome_on IS NULL))`）。

`awaiting_billing_mark`（「会計待ち」の印を付けた試み。6.6）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`submission_id` | `uuid` | 非NULL。`submission_kind = 'medical_data'` の外部キー（上と同じ形） |
| `visit_link_id` | `uuid` | 非NULL（印を付けたレセコンの受付）。`FOREIGN KEY (tenant_id, submission_id, visit_link_id) REFERENCES billing_link.submission (tenant_id, id, visit_link_id)`（参照先に同じ列の `UNIQUE` を足す。送信の行の結び付けと違う受付を記録の行が指すことを DB で止める） |
| `outcome` | `text` | 非NULL、`CHECK (outcome IN ('marked','rejected','not_delivered','unknown'))` |
| `error_code` | `text` | NULL か `^[0-9A-Za-z_-]{1,20}$` |
| `tried_at`・`tried_by` | | 非NULL |

### 4.4 送る量の基準と変換（REQ-501 の8）

送る基準は次の表で決める（BillingLink の `MedicalDataDoseBasis` の1か所。部品ごとに変えない）。レセコンの請求用の数量は製剤の単位で数える（`orca-weborca-api.md` の中途データの数量。M4 の部品で確かめる。11節の2）ので、製剤量にそろえる。

| 処方の行 | 送る量 | 当てる規則（`DoseRules`） | 変換できないとき |
| --- | --- | --- | --- |
| `UniformDose`、用法が日数（`days`） | 1日量・製剤量 | 1回量なら `DailyFromOnce`、成分量なら `ProductFromIngredient`。両方なら `DailyFromOnce` の後に `ProductFromIngredient` を当てる（順を1つに決める。どちらかが `NotConvertible` なら送らない） | 409 `dose-not-convertible` |
| `UniformDose`、用法が回数（`times`。頓用） | 1回量・製剤量 | 1日量なら変換しない（`NotConvertible`：頓用の1日量は1回量に割れない）。成分量なら `ProductFromIngredient` | 同上 |
| `TimedDoses`（時点ごとの量） | 時点ごとの1回量・製剤量のまま（足して1日量にしない） | 成分量なら時点ごとに `ProductFromIngredient` | 同上 |

- 変換は `DoseRules` だけで行い、BillingLink は計算しない（prescriptions.md 4.4）。変換した値の桁は変換の先の単位の桁に収まるときだけ出す（丸めない）。
- 変換できない行が1つでもあれば、その受付は送らない（何も書かない）。409 の本文に、処方と行の番号・薬の名前・理由の符号（`DoseConversion.NotConvertible` の理由）を返す。医事職員は、医師に処方の書き方を直してもらう（訂正。REQ-405）か、レセコンで直接入れる。
- 全量（外用の g、注射の本数。prescriptions.md 13節の2）は BL-4 では送らない。今の架空のマスタの薬（内服の錠・カプセルと、日数で出すインスリン製剤）は上の表で表せる。M4 の ORCA の部品が注射に全量を要すると分かったら、全量の項目を足すチケット（処方箋の REQ-511 と同じ時期）の後で、注射の行を送るようにする（11節の3）。
- 薬に請求用コードがない（マスタの列が NULL）行があれば 409 `drug-claim-code-missing`（行の番号と薬の名前を返す）。

### 4.5 Orders のマスタと公開の口に足すもの

- `orders.drug` に `claim_code text NULL`、`CHECK (claim_code IS NULL OR claim_code ~ '^[0-9]{9}$')` を足す。マスタの版の行は書き換えない（3.2 のトリガー）ので、今の版の行は NULL のまま残り、架空のマスタの新しい版（`zero-fictional-master-2026.12.2` など）で値を入れる。値は架空の9桁（架空のマスタの薬と組で使うだけ。実在の医薬品を指すかどうかは問わない）。
- 請求用コードは、確定版の行が指しているマスタの版の行の `claim_code` を読む（今の版で薬の符号を引き直さない。医師が確定したときの薬の行と別の版の値で送らないため）。prescriptions.md 6.4 の手順3（処方を写すときに、同じ内容なら今の版を指す）の比べには `claim_code` を含めない（含めると、請求用コードを入れた新しい版を入れたときに既存の下書きがすべて古い版を指したままになり、確定できなくなる）。含めないので、写した行は今の版を指し、確定したときに指している版の `claim_code` が送られる。下見（6.1）は送る請求用コードを示す。
- 公開の読みの口 `IEncounterPrescriptionContents`（Orders が定めて実装する。BillingLink が使う）：`Task<IReadOnlyList<FinalizedPrescriptionForBilling>> ListCurrentFinalizedAsync(EncounterId, CancellationToken)`。今の確定版（prescriptions.md 5.3 の `CurrentFinalizedVersions` と同じ照会）ごとに、版の ID・処方の ID・院内／院外と、行ごとの行番号・薬の符号・名前・請求用コード（行が指す版の値。NULL 可）・投与経路・`LineDose`・含量（`DrugStrength?`）・製剤の単位とその単位の桁（`orders.drug_unit` の値。`DoseRules.ProductFromIngredient` と `DailyFromOnce` に渡す。BillingLink は Orders の表を読めないので、桁を決め打ちしない）・用法の符号・1日の回数・日数の種類と値を返す。下書き・破棄・取消は返さない（REQ-501 の1）。作業の単位のトランザクションの中で呼ぶ（6.1 の手順の受付のロックの後）。
- `IEncounterPrescriptionFacts`（既存）は BL-5 の「送った後に変わった」の比べに使う。BL-4 では使わない。

## 5. 部品の口（`IReceiptSystemAdapter`）に足すもの

```csharp
// 送信（BL-4）
Task<ReceiptMedicalDataOutcome> SubmitMedicalDataAsync(ReceiptMedicalDataSubmission submission, CancellationToken ct);
// 照会：鍵（患者番号・診療日・診療科）の中途データを、会計まで済んだものも含めてすべて返す（BL-4）
Task<ReceiptMedicalDataListOutcome> FindMedicalDataAsync(ReceiptMedicalDataQuery query, CancellationToken ct);
// 削除（口と模擬の実装は BL-4。使うのは BL-5）
Task<ReceiptMedicalDataDeleteOutcome> DeleteMedicalDataAsync(ReceiptMedicalDataDeletion deletion, CancellationToken ct);

public sealed record ReceiptMedicalDataSubmission(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, EncounterId Encounter,
    ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    ReceiptPhysicianCode Physician, ExternalVisitRef Visit,               // 結び付けたレセコンの受付
    IReadOnlyList<MedicalDataDrugItem> Drugs, IReadOnlyList<MedicalDataDiseaseItem> Diseases);
public sealed record ReceiptMedicalDataQuery(
    TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department);
public sealed record ReceiptMedicalDataDeletion(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber,
    ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department, ExternalMedicalDataRef Reference);

// 送信の結果：Accepted(ExternalMedicalDataRef)、AcceptedWithWarning(ExternalMedicalDataRef, ReceiptErrorCode Warning)、
//   Partial(ExternalMedicalDataRef, MedicalDataPart Registered)、Rejected(Code)、AuthFailure、OtherTerminalInUse、NotDelivered、Unknown(Cause, Code?)
// 照会の結果：Listed(IReadOnlyList<ReceiptMedicalDataEntry>)、Unknown(Cause, Code?)
public sealed record ReceiptMedicalDataEntry(
    ExternalMedicalDataRef Reference, ReceiptPhysicianCode? Physician, ReceiptDepartmentCode Department,
    DateTimeOffset? RegisteredAt, bool BillingFinalized);
// 削除の結果：Deleted、NotFound、Rejected(Code)（相手で開かれている・会計済み）、AuthFailure、OtherTerminalInUse、NotDelivered、Unknown(Cause, Code?)

// 来院の送信の結果にも足す（BL-4）
// ReceiptSubmitOutcome.AcceptedWithWarning(ExternalVisitRef Reference, ReceiptErrorCode Warning)

// 「会計待ち」の印（m3 5節で予告した口。BL-4 で形を決める）
Task<ReceiptMarkOutcome> MarkAwaitingBillingAsync(ReceiptVisitMark mark, CancellationToken ct);
public sealed record ReceiptVisitMark(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ExternalVisitRef Visit);
// ReceiptMarkOutcome：Marked、Rejected(Code)、NotDelivered、Unknown(Cause, Code?)
```

- `ExternalMedicalDataRef`：`^[0-9A-Za-z_-]{1,64}\z`、`ToString()` は値を伏せる（ほかの相手の識別子と同じ決まり）。`ExternalVisitRef` とは別の型にし、互いに変換する関数を置かない。
- 部品の約束（`FindMedicalDataAsync`）：鍵の中途データを、相手で開かれた（展開された）もの・会計まで済んだものも含めてすべて返す。一部だけを返すことはせず、読み切れなければ `Unknown` を返す（6.1 の送る前の確かめと 6.4 の照会は「一覧にない」を「相手にない」と読むため。`ListVisitsAsync` と同じ約束）。会計まで済んだものを返せない相手なら、部品はいつも `Unknown` を返す（ORCA の部品で `tmedicalgetv2` だけでは足りないなら受診履歴の照会と合わせる。7.2 で確かめる）。`RegisteredAt` は相手が登録した時刻で、相手が返さなければ `null`（そのときは比べられない項目として扱う。6.4）。
- 部品の約束（`SubmitMedicalDataAsync`）：明細を相手の形に直すときに量を計算しない（4.4 で決めた基準のまま項目に入れる）。相手の形で表せない明細（例：時点ごとの量を受けない相手）は `Rejected`（部品の符号 `item-not-representable`）を返し、黙って足したり落としたりしない。病名と薬を別の呼び出しで送る相手（M4 で選ぶなら）は、2つ目が失敗したら `Partial` を返す。
- 同じ日・同じ診療科の2回目（エラー80）は `Unknown(DuplicateSuspected)` で返す（6.4）。警告つきの成功は `AcceptedWithWarning`。部品は、警告の符号だけを返し、文言を返さない。
- 部品は入力と応答の本文をログに出さない（今の決まり）。

### 5.1 ORCA の結果コードの分け方（`src/Zero.ReceiptSystem.Orca/`）

BL-4 では、ORCA の部品のうち、応答の `Api_Result` を部品の結果の種類に分ける純粋な関数（`OrcaResultClassifier`）だけを作り、見本を読む試験を付ける（3節の10）。通信・XML の組み立て・登録は M4。プロジェクトの参照は `Zero.Modules.BillingLink`（部品の型）だけで、`ModuleStructureTests` の許可の一覧に1行足す（依存の向きどおりで、関門を広げる変更ではない）。

| API・要求 | `Api_Result` | 分け方 | 根拠 |
| --- | --- | --- | --- |
| 受付の登録（`acceptmodv2` 01） | `00` | `Accepted` | c1 |
| 同上 | `K2`（受付時刻を自動で設定した） | `AcceptedWithWarning`（符号をそのまま） | x4 |
| 同上 | `K3`（患者番号のない受付） | `Rejected`（符号 `K3`。結び付けを作らない） | x5 |
| 同上 | 上にない `K` で始まる値（`K1` など） | `Unknown`（原因 `unrecognized_warning`。照会に回す） | 見本なし |
| 同上 | `16` | `Unknown(DuplicateSuspected)` | c4・o2 |
| 受付の取消（`acceptmodv2` 02。BL-5 で使う） | `00`・`K` で始まる | 取り消せた（`K` は警告つき） | r1（`K3`「受付削除終了」） |
| 中途データの登録（`medicalmodv2` 01） | `00` | `Accepted`（`Medical_Uid` を識別子に） | m1・m2・m4 |
| 同上 | `K` で始まる | `Unknown`（原因 `unrecognized_warning`。照会に回す） | 仕様（[S5]）。見本がなく、どの `K` が登録済みを意味するか確かめていない |
| 同上 | `80` | `Unknown(DuplicateSuspected)` | m3 |
| 同上 | `20`・`21` | `Partial`（`20`：病名だけ残った、`21`：診療行為だけ残った） | 仕様（`orca-weborca-api.md` 2.8節）。見本なし。M4 で確かめる |
| どれも | `10`・`13`・`14` など、上にないもの | `Rejected`（符号をそのまま） | c7・x2・x3・m5 |

- 同じ `K3` でも API と要求で意味が違う（x5 は患者番号のない受付、r1 は取消の終了）。関数は「API・要求の種類」と `Api_Result` の組で分け、`Api_Result` だけで分けない。
- `K` の値は、意味を見本で確かめた組だけを許す一覧で分ける（今は `acceptmodv2` 01 の `K2` だけが警告つき受理）。`K` で始まることだけで受理と読まない。`K3` は、レセコンの受付が患者に結び付いていない（ZERO は必ず患者番号を送るので、起きるのは部品の不具合で患者番号が欠けたとき）ので、受理と読むと患者番号のない受付に ZERO の結び付け（`visit_link`）を作ってしまう（HZ-106）。一覧にない `K` は、登録されたかどうかが分からないので `Unknown` にし、照会（来院は m3 の照会、中途データは 6.4）で医師・診療科・時刻を比べてから受理と読む。M4 で見本が増えたら、意味を確かめた組を一覧に足す（このとき分け方の試験 MD-10 に見本を足す）。
- 原因 `unrecognized_warning` は `unknown_cause` の許す値に足す（4.2）。
- この部品のプロジェクトを `ModuleStructureTests` の許可の一覧に足す変更が `scripts/gate-guard.sh` の対象になるかを実装の PR で確かめ、対象なら `gate-change-approved` の独立レビューにかける（依存の向きどおりでも手続きは省かない）。
- 見本の `Api_Result_Message`・`Api_Warning_Message` は読まない（分け方に使わず、残さない）。

### 5.2 模擬の相手（`Zero.ReceiptSystem.Mock`）に足すもの

- 記憶の中に、医療機関ごとの「受け付けた中途データ」（送信の ID・試行の番号・患者番号・診療日・診療科・医師コード・結び付けた受付・明細（量の型のまま）・相手の識別子・登録した時刻・削除済みか）を持つ。試験のコードからだけ読める照会（`MockReceiptSystem.ReceivedMedicalData`）を持つ。
- 同じ患者番号・診療日・診療科の中途データ（削除済みを除く）があれば `Unknown(DuplicateSuspected)` を返す（エラー80 を模す）。明細が空の送信は `Rejected`（`E02`。ZERO が空の中途データを送らないことの守りが外れたら試験で気づく）。
- `FindMedicalDataAsync` は鍵の中途データを医療機関ごとに分けてすべて返す。`DeleteMedicalDataAsync` は削除済みの印を付ける（会計済みの印のあるものは `Rejected`）。`MarkAwaitingBillingAsync` は記録するだけ（`MockReceiptSystem.AwaitingBillingMarks`）。
- 故障は患者番号の決まった値で起こす（制御用の HTTP の口は作らない。今の決まり）。番号は今の模擬の値と重ならないものを実装のときに選び、`docs/specs/billing-link.md` の模擬の表に足す。振る舞い：(a) 中途データを受け付けて記憶に残してから `Unknown(Timeout)`（照会すると見つかり、登録の時刻は試行の中）、(b) 記憶に残さず `Unknown(Timeout)`、(c) `AcceptedWithWarning`（中途データ）、(d) `Partial`（病名だけ残る。BL-4 では病名を送らないので、薬だけ残る `21` の形も置く）、(e) 来院の送信の `AcceptedWithWarning`（`K2` の形）、(f) `MarkAwaitingBillingAsync` が `Unknown` を返す。
- 試験の工場からだけ使う手段（`MockReceiptSystemControl`）：レセコンの職員が手で入れた中途データを置く（`PlaceMedicalData`。医師・登録の時刻を指定できる）、中途データに会計済みの印を付ける、`FindMedicalDataAsync` を `Unknown` にする（`FailMedicalDataList`・`RestoreMedicalDataList`）。BL-2 の決まりのとおり、製品のコードからは使わない（`Issue428ControlUsageTests` の許可の一覧は変えない）。
- 組C（billing-link.md 10.3）に中途データの台本を足す：C12「同じ鍵の2回目は `DuplicateSuspected`」、C13「照会は鍵の中途データをすべて返し、別の医療機関のものを返さない」、C14「削除の後は同じ鍵で送れる」、C15「明細の量の型が送ったまま届く（基準・単位を変えない）。相手の形で表せない明細（時点ごとの量、インスリン製剤の時点ごとの単位数を本数の欄に入れるしかない相手など）は `Rejected(item-not-representable)` で拒み、黙って別の欄・別の基準に入れない」。M4 の ORCA の部品の受入条件に C15 を含める。

## 6. 手順と API

### 6.1 送信

`POST /api/encounters/{encounterId}/medical-data-submissions`。本文 `{patientId, idempotencyKey}`。権限は来院の送信と同じ `billing.operate`（新しい操作を足さない）。

確かめの順は、来院の送信の今のコード（`BillingOperations.SubmitCoreAsync`）と同じにする。患者の照らし合わせ・取消・二重送信の確かめを、相手への照会より前に置く（患者を取り違えた要求や、自分の送信の押し直しで、相手に照会したり `receipt-medical-data-exists` を返したりしない。#224 と同じ形の取り違えで、医事職員をレセコンでの削除へ誘わないため）。

- トランザクションの前（素早く断るため。ロックなしの読み）：受付に `visit_link` がなければ 409 `visit-link-missing`（ADR-0035 決定1。何も書かず、部品も呼ばない）。相手には照会しない。
- トランザクション1（`preList` は、手順7a で読んだ相手の一覧。初めの入りでは持たない）：
  1. `IEncounterProgress.LockAsync`。取消なら 409 `encounter-cancelled`。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`。
  2. 同じ受付の中途データの送信（`generation` 1）があれば、来院の送信の手順2と同じ（同じ鍵なら今の状態を 200、違えば 409 `already-submitted`、別の受付で使った鍵なら 409 `idempotency-key-reused`）。結果が `unknown` のままの送信を同じ鍵で送り直した場合も、ここで今の状態を返す（相手に ZERO 自身の中途データが残っていても `receipt-medical-data-exists` にしない）。
  3. `visit_link` を読み直す（ロックの後の2回目の確かめ）。なければ 409 `visit-link-missing`。
  4. 確定した医師の記録が1件以上（`IEncounterRecordFacts`）。なければ 409 `no-finalized-record`。処方の下書き（`IEncounterOpenOrderDrafts`）が残っていれば 409 `open-order-drafts`（下書きを送らない。REQ-501 の1。記録の確定で止まるはずだが、BillingLink でも確かめる）。（#540 で変更：処方の訂正の下書き（版2以降。記録の確定は止めない）が残っていれば 409 `open-prescription-correction`。`prescriptions.md` 15.8 の0 を正とする。）
  5. 受付の状態が `examination_finished` か `awaiting_billing` でなければ 409 `encounter-not-finished`。
  6. 患者の対応（`patient_link_current`）の番号が `visit_link` の番号と違えば 409 `patient-link-changed`（結び付けの後に付け替えた。HZ-106。職員は結び付けを確かめ直す）。担当医の対応がなければ 409 `physician-link-missing`、結び付けの診療科コードが今の診療科の対応表にない・別の診療科を指せば 409 `department-link-missing`。
  7. 同じ鍵（患者番号・診療日・診療科）の中途データの送信（`generation` 1）が別の受付にあれば 409 `same-day-medical-data-submitted`（同じ患者のときだけ `encounterId` を返す。来院の送信の手順5と同じ）。
  7a. 送る前の確かめ（3節の7。来院の送信の手順5a と同じ形）：`preList` を持っていなければ、トランザクションを取り消して抜け、トランザクションの外で `FindMedicalDataAsync`（結び付けの患者番号・診療日・診療科）を呼ぶ。`Unknown` なら 503 `receipt-medical-data-list-unavailable`。読めたら `PreSendList` を持ってトランザクション1をはじめから入り直す（手順1〜7をもう一度通す。抜けている間に取消・送信・結び付けの付け替えが起きても、入り直しで止まる）。`preList` を持っていれば、返った中途データのうち、この医療機関の中途データの送信の結果（`external_data_ref`）に載っていないものが1つでもあれば 409 `receipt-medical-data-exists`（件数だけを返す。相手の識別子・患者の情報は返さない）。どれも何も書かない。
  8. `IEncounterPrescriptionContents.ListCurrentFinalizedAsync` で確定した処方を読み、4.4 で行ごとに送る量を決める。請求用コードのない行は 409 `drug-claim-code-missing`、変換できない行は 409 `dose-not-convertible`（どちらもすべての当たった行をまとめて返す）。BL-4b の後は病名も読む（11節）：`IEncounterDiseasesForBilling.ListAsync` が返す版（その受付で確定した、病名ごとの最新の版）をすべて明細にする。返った版の患者が受付の患者と違えば送らずに 500（diseases.md 4.3）。`IsCurrent` では選ばない（diseases.md 12節の未決3。#467 で決めた）。病名が50を超えれば 409 `medical-data-too-large`。手順9の「送るものがない」は、処方の明細も病名もないとき。下見の応答は `drugs` と並べて `diseases`（各行に `versionId`・`claimCode`・`coded`・`name`・修飾語・開始日・疑い・主病・転帰と、版の変わり方 `changeKind`）を返す。
  9. 明細が1つもなければ 409 `medical-data-empty`（送るものがない。医事職員はレセコンで直接入れる）。
  10. `submission`（`owner` は今の持ち主の設定ではなく `visit_link.owner` を写す）と明細の行と試行1を足す。受付が `examination_finished` なら `IEncounterProgress.BillingSubmittedAsync`（「会計待ち」へ。`receipt_system` の受付はここで初めて進む。`awaiting_billing` なら呼ばない）。監査 `billing_link.medical_data_submitted`（受付・患者・明細の件数）を積み、コミットする。
- トランザクションの外：`SubmitMedicalDataAsync`（時間の上限は来院の送信と同じ。部品が投げた例外は `unknown`）。
- トランザクション2：結果の行と監査を書いてコミットする。
- その後：6.6 の「会計待ち」の印。
- 応答：トランザクション2の後の中途データの状態。

`GET /api/encounters/{encounterId}/medical-data-preview`（下見。権限は `billing.operate.view`）：手順3〜9 と同じ確かめを読みだけで行い、`patientId`・`encounterId`、結び付けたレセコンの患者番号・診療日・診療科（誰の、どのレセコンの受付に送る明細かを同じ画面で確かめるため。画面は応答の `patientId` を開いている患者と照らし、違えば出さない。#224 の共通の仕組み）、送る明細（薬の名前・請求用コード・送る量・単位・基準・日数・当てた変換）と、止まる理由（符号と当たった行）を返す。何も書かない。部品を呼ばない（送る前の確かめは送るときだけ）。閲覧の監査は受付の会計連携の画面と同じ扱い。

### 6.2 照会と送り直し

今の `POST /api/billing-submissions/{submissionId}/inquiries`・`/resends` を、送信の行の `kind` で分ける（パスは増やさない）。

- 照会を受ける状態、送り直しを受ける状態は来院の送信と同じ（照会：`unknown`・`conflict`。送り直し：`rejected` 系・`not_delivered`・`not_found`・`conflict`）。`partial` は照会も送り直しも 409 `partial-needs-manual-fix`（6.3）。`accepted_with_warning` は `accepted` と同じく 409 `inquiry-not-needed`・`already-accepted`。
- 確かめの順は今の `RetryAsync` のとおり：(1) 送信の行を読み、本文の `patientId`・`encounterId` が送信の行と違えば 409 `record-context-mismatch`（何も書かず、相手に照会しない）、(2) 結び付けの有無、(3) 受付のロック、同じ鍵の試行（同じ種類の操作なら今の状態）、今の状態で進めるか、(4) 送り直しのときだけ、送る前の確かめ（6.1 の手順7a と同じく、一覧を読むときはトランザクションを抜けて読み、`PreSendList` を持って入り直す）。
- 送り直しは、上の確かめを通してから、明細の行をそのまま送る。処方を読み直さない（読み直すのは BL-5 の送り直しの世代）。BL-5 で、送った後に中身が変わっていれば同じ世代の送り直しを 409 にする確かめと、削除・新しい世代を足した（`billing-link-m3.md` 12.4）。
- 送り直し・照会の持ち主は送信の行に写した `owner` で決める（m3 6.1 と同じ）。

### 6.3 状態（visit-flow.md 5.3 の表、m3 6.3 に足す）

中途データの状態は、来院の送信と同じ決め方（受付ごとに、その種類の最大の `generation` の送信の最後の試行）で、種類ごとに別に決める。

| 最後の試行 | 結果 | 状態 |
| --- | --- | --- |
| `send` | `accepted_with_warning` | `accepted_with_warning`（「警告つき受理」。警告の符号 `warningCode` を一緒に返す） |
| `send` | `partial` | `partial`（「一部だけ登録」。`partialRegistered`（`drugs`・`diseases`）を一緒に返す） |
| `inquire` | `found` | `accepted` |
| `inquire` | `found_different` | `conflict`（`differentItems` に `physician`・`department`・`registered_at`） |

- `BillingLinkStatus`（Reception）に `AcceptedWithWarning`・`Partial` を足し、`BillingLinkStatusView` に `WarningCode`・`PartialRegistered` を足す。来院の送信にも `accepted_with_warning` が出る（6.5）。
- 受付一覧・画面B の口は、来院の送信の状態に加えて、中途データの状態を別の項目（`medicalData`。送信がなければ `not_submitted`）で返す。2つを1つにまとめない（どちらの送信が残っているかが見えなくなるため）。REQ-502 の4 の絞り込み（`拒否`・`不明`・`警告つき受理`・`一部だけ登録`・`相違`）は、どちらかの状態が当たる受付を出す。文言と並べ方は画面設計担当（`billing-link-m3-ui.md` に節を足す）。
- 「一部だけ登録」は、相手に一部が残っているので送り直さない（送り直すとエラー80 で止まり、残りが見えない）。M3 では、レセコンで残りを入れるよう示す。BL-5 で、削除（`DeleteMedicalDataAsync`）してから送り直す流れを足す。

### 6.4 エラー80 と照会（REQ-503 の4）

- 送信でエラー80（部品の `Unknown(DuplicateSuspected)`）が返れば `unknown`（原因 `duplicate_suspected`）を書き、照会に回す（すぐ失敗とせず、送り直さない）。
- 照会：`FindMedicalDataAsync`（送信の行の患者番号・診療日・診療科）を呼び、BillingLink が次の順で読む。
  1. `Unknown` → `unknown`。
  2. 返ったもののうち、この医療機関のほかの中途データの送信の結果（`external_data_ref`）に載っているものを除く。残りが0件 → `not_found`（送り直せる）。
  3. 残りが2件以上 → `unknown`（`ambiguous_match`）。どれが ZERO の送信のものか言い切れない。
  4. 残りが1件：医師コード・診療科が送信の行と同じで、登録の時刻が「この送信の、届いたかもしれない試行のどれかを始めた時刻から、試行の期限（visit-flow.md 9.2）に時計のずれの余裕（2分）を足した時刻まで」の中にあれば `found`（相手の識別子を残す）。どれかが違う・相手が返さない（`null`）なら `found_different`（`different_items`。比べられない項目も違いとして数える。m3 5節と同じ）。
- 「届いたかもしれない試行」は、`mode = 'send'` の試行のうち、結果の行がない（書く前に止まった）か、結果が `unknown` で原因が `timeout`・`transport`・`adapter_fault`・`unrecognized_warning` のものだけ。相手がはっきり登録していないと返した試行（エラー80 の `duplicate_suspected`、`rejected` 系、`not_delivered`）は窓に入れない（その試行では相手に何も残っていない。m3）。届いたかもしれない試行が1つもなければ、見つかったものは `found_different`（`registered_at`）。
- 照会の `found` を「この送信が届いた」と読んでよいのは、同じ鍵の ZERO の中途データの送信が1つしかなく（4.1 の索引）、登録の時刻が ZERO の試行の時間の中にあるときだけ（レセコンの職員が手で入れたものを、時刻が合わないかぎり ZERO の受理と読まない。HZ-107）。
- 残る見落とし（HZ-107。8節と11節の6）：試行が時間切れで「不明」になり、相手に届いていなかったのに、その窓（期限と余裕の2分）の中にレセコンの職員が同じ医師・診療科で同じ受付の中途データを手で入れると、`found` と読み、ZERO の処方の中身が届いていないのに「受理」と出る。来院の送信と違い、中途データは中身（薬）を比べていない。今は次で狭める：(1) 画面は「不明」の間、レセコンで手入力しないよう示す（文言は画面設計担当）。MD-07 の台本でこの案内が出ることを確かめる。(2) 7.2 で、`tmedicalgetv2` が明細（件数・請求用コード）を返すかを WebORCA で確かめ、返すなら M4 で明細の件数と請求用コードの組を比べる項目に足す（返せない相手では比べられない項目として数え、`found_different` にする）。
- 「相違」になったら、医事職員はレセコンの側を確かめる。相手のものが ZERO の送信と別のもの（職員が手で入れた）なら、レセコンの側でどちらを残すか決める。ZERO から送り直すのは、レセコンの側で削除した後だけ（送る前の確かめで、残っていれば 409）。

### 6.5 警告つき受理（REQ-502 の2）

- 来院の送信・中途データの送信のどちらでも、部品が `AcceptedWithWarning` を返したら `accepted_with_warning` と警告の符号を書く。来院の送信では、受理と同じく同じトランザクションで `visit_link` を足す（m3 4.1 の「受理」に `accepted_with_warning` を含める。`visit_link.source_attempt_id` の外部キーは結果の表の行を指すだけなので形は変わらない）。
- 部品が `AcceptedWithWarning` を返すのは、意味を確かめた警告の値だけ（ORCA では今は `acceptmodv2` 01 の `K2` だけ。5.1）。中途データの警告つき受理は、口と状態と模擬の (c) で用意し、ORCA で値を確かめたら分け方の一覧に足す。
- `accepted_with_warning` は、照会・送り直しの対象にしない（受理と同じ）。中途データの送信の前提（結び付けがある）としては受理と同じに数える。
- 画面は受理と同じ見た目にせず、警告の符号を示し、レセコンで内容を確かめるよう示す（文言は画面設計担当）。

### 6.6 「会計待ち」の印（`receipt_system`）

- 中途データの送信の結果が `accepted`・`accepted_with_warning`（照会の `found` も含む）になり、送信の行の `owner` が `receipt_system` なら、トランザクション2のコミットの後に `MarkAwaitingBillingAsync`（結び付けたレセコンの受付）を呼び、結果を `awaiting_billing_mark` に1行足す（別のトランザクション）。
- 印が付かなくても中途データの状態は変えない（受理のまま）。状態の応答に `awaitingBillingMark`（`marked`・`failed`・`not_tried`）を足し、`failed` なら画面に「レセコンの受付に会計待ちが付いていない」と出す。`POST /api/billing-submissions/{submissionId}/awaiting-billing-marks` で付け直せる（相手の印は同じ値を何度付けても同じなので、照会を挟まずに付け直してよい）。
- 付け直しの口：本文 `{patientId, encounterId}`。権限は `billing.operate`。照会・送り直しと同じく、本文の `patientId`・`encounterId` が送信の行と違えば 409 `record-context-mismatch`（部品を呼ばない）。受けるのは、送信の行が `kind = 'medical_data'`・`owner = 'receipt_system'` で、状態が `accepted`・`accepted_with_warning` のときだけ（それ以外は 409 `awaiting-billing-mark-not-applicable`）。印を付ける先は送信の行の `visit_link_id` だけ。試みごとに `awaiting_billing_mark` に1行足し、監査 `billing_link.awaiting_billing_mark_tried`（受付・患者・結果）を積む。
- `owner` が `zero` の受付には付けない（ADR-0035 決定3。`zero` の来院は ZERO が送ったもので、ORCA の受付画面を使わない運用のため）。

### 6.7 失敗したとき

| 場面 | 扱い |
| --- | --- |
| 結び付けがない | 409 `visit-link-missing`。`zero` なら来院の送信を受理まで進める、`receipt_system` ならレセコンの受付を結び付ける |
| 確定していない処方がある・医師の記録が確定していない | 409 `open-order-drafts`・`no-finalized-record`（#540 で変更：処方の訂正の下書きなら 409 `open-prescription-correction`。`prescriptions.md` 15.8 の0） |
| 変換できない量・請求用コードのない薬 | 409 `dose-not-convertible`・`drug-claim-code-missing`（当たった行をすべて返す）。何も書かない |
| 送るものがない | 409 `medical-data-empty` |
| 患者の対応を結び付けの後に付け替えた | 409 `patient-link-changed` |
| 相手に ZERO の送信にない同じ鍵の中途データがある | 409 `receipt-medical-data-exists`。レセコンで確かめ、要らなければ削除してから送る |
| 相手の中途データの一覧が読めない | 503 `receipt-medical-data-list-unavailable`。送らない。記録・処方・受付一覧は止まらない（REQ-501 の7） |
| エラー80 | `unknown` → 照会（6.4） |
| 一部だけ登録 | `partial`。送り直さず、レセコンで残りを入れる（BL-5 で削除して送り直す） |
| 「会計待ち」の印が付かない | 中途データは受理のまま。印の失敗を示し、付け直せる |
| 同じ日・同じ診療科の2つ目の受付の中途データ | 409 `same-day-medical-data-submitted`。レセコンで直接入れる（M3） |
| 来院の送信が `K3`（患者番号のない受付）で拒否された | `rejected`（結び付けを作らない。5.1）。レセコンに患者番号のない受付が残るので、画面B は「レセコンに残った受付を削除し、患者番号の対応を確かめてから送り直す」と示す（#430 の実装で足した。PR #465 のレビューの推奨） |
| 照会・送り直し・送信の入り直しの後に、結び付けの鍵が送信の行・読んだ一覧の鍵と違う | 409 `visit-link-changed`（相手に照会しない・送らない。受付一覧から開き直して結び付けを確かめる。#430 の実装で足した。PR #465 の security の推奨） |

## 7. どう確かめるか

### 7.1 自動の試験（名前は要求・この表の番号が分かるように）

| 番号 | 確かめること |
| --- | --- |
| MD-01 | 結び付けのない受付は 409 `visit-link-missing` で、台帳にも模擬の相手にも何も残らない（`zero`・`receipt_system` の両方）。トランザクション1の読み直しを外す変異で、結び付けの前に読んだ要求が通らないこと。相手に手で入れた中途データ（`PlaceMedicalData`）があり、本文の `patientId` が受付の患者と違う要求は 409 `record-context-mismatch` になり、`FindMedicalDataAsync` は呼ばれない（照会・送り直しでも同じ。照らし合わせを照会の後に移す変異で落ちる）。取り消した受付も同じく照会の前に 409 `encounter-cancelled` |
| MD-02 | 下書きの処方・破棄した処方・確定していない医師の記録は送られない（REQ-501 の1）。模擬の相手が受け取った明細が、今の確定版の行と一致する |
| MD-03 | 量：1回量の処方は1日量・製剤量で、成分量の処方は製剤量で、時点ごとの量は時点ごとのまま届く（`conversions` に当てた規則）。変換できない行（頓用の1日量、含量のない薬の成分量、割り切れない量）を1つ含む受付は 409 `dose-not-convertible` で何も書かない。請求用コードのない薬は 409 `drug-claim-code-missing` |
| MD-04 | 明細の表の CHECK：成分量の行、`uniform` で量が NULL、`per_timing` で量あり、日数の用法で1回量、頓用で1日量、`submission_kind` が `visit_registration` の送信を指す明細、をそれぞれ拒む（NULL を当てた行も） |
| MD-05 | 送信の外部キー：中途データの送信の患者番号・診療日・診療科・患者が結び付けと違う行を所有者の接続で入れると拒まれる。患者の対応を付け替えた後の送信は 409 `patient-link-changed` |
| MD-06 | 識別子の取り違え：中途データの結果に `external_visit_ref`、来院の結果に `external_data_ref` を入れると拒まれる。中途データの受理で `visit_link` ができない |
| MD-07 | エラー80：模擬の (a) で、送信 → `unknown` → 照会 → `found`（受理）。(b) で照会 → `not_found` → 送り直して受理。レセコンの職員が手で入れた中途データ（`PlaceMedicalData`。登録の時刻が試行の外）があると、送る前の確かめで 409 `receipt-medical-data-exists`。確かめの後に置いたもの（送信は80）では、照会が `found_different`（`registered_at`）で受理にならない。医師が違えば `physician`。同じ鍵に2件なら `ambiguous_match`。結果が `unknown` の送信（(a)・(b) のどちらも）を同じ `idempotencyKey` で送り直すと、409 `receipt-medical-data-exists` でなく今の状態が 200 で返り、`FindMedicalDataAsync` は呼ばれない（二重送信の確かめを照会の後に移す変異で落ちる）。エラー80 を返した試行だけの送信では、手で入れた中途データの登録の時刻がその試行の窓の中でも `found_different`（窓を試行で絞らない変異で落ちる）。「不明」の間の画面の案内が出る。登録の時刻を比べない変異、送る前の確かめを外す変異で落ちる |
| MD-08 | 部分的な成功：`partial` で状態「一部だけ登録」、`partialRegistered` が出て、照会・送り直しが 409 `partial-needs-manual-fix` |
| MD-09 | 警告つき受理：中途データ・来院の送信のどちらも `accepted_with_warning`・状態 `AcceptedWithWarning` で、受理と別の値で返る。来院の警告つき受理で `visit_link` ができ、中途データを送れる。受付一覧の絞り込みに出る（どちらの送信の状態でも） |
| MD-10 | `OrcaResultClassifier`：見本 c1・x4・x5・c4・r1・m1・m3・m5・c7 の応答を読み、5.1 の表のとおりに分ける。x4（`K2`）だけが警告つき受理、x5（`K3`）は `Rejected` で受理にならない、r1 の `K3` は取消の終了（API ごとに分ける）。一覧にない `K`（`acceptmodv2` 01 の `K1`、`medicalmodv2` 01 の `K` で始まる値。見本の `Api_Result` を差し替えて作る）は `Unknown` で受理にならない。「`K` で始まれば受理」に戻す変異で落ちる。`Api_Result_Message` を読まない |
| MD-11 | 「会計待ち」の印：`receipt_system` で受理すると模擬の相手に印が1つ残り、`zero` では残らない。(f) で印が失敗しても状態は受理で、`awaitingBillingMark = failed`、付け直しで `marked` |
| MD-12 | 同じ日・同じ診療科の2つ目の受付の中途データは 409 `same-day-medical-data-submitted`。同時に2つ送っても一意の索引が後の方を止め、409 になる（索引を外す変異で落ちる） |
| MD-13 | 組C の C12〜C15（模擬の相手と、M4 の ORCA の部品が通す台本） |
| MD-14 | 権限：`billing.operate` のない職員は送信・照会・送り直し・印の付け直しが 403、`billing.operate.view` のない職員は下見が 403。拒否の記録が残り、部品が呼ばれない |
| MD-15 | ログ・監査に明細の中身（薬の名前・量）と相手の識別子が出ない（ログの捕まえ） |

### 7.2 実装の後に動かして確かめること

- `scripts/dev-app.sh` で、`zero` の医療機関で処方を確定 → 来院の送信 → 下見 → 中途データの送信 → 受理、を画面で通す。`scripts/dev-app.sh psql` で明細の行の量・単位・基準・`conversions` を見る。成分量の処方と時点ごとの量の処方を1つずつ入れて確かめる。
- 設定を `receipt_system` に変え、`RS0001` の受付を結び付けて中途データを送り、模擬の相手の印の記録（試験の照会）と受付一覧の状態を見る。
- 手元の WebORCA（`docs/research/weborca-probe/`）で、調査担当に次を頼んでよい（製品の連携先は切り替えない）：中途データを会計まで確定した後に、同じ鍵でもう一度送るとエラー80 になるか、`tmedicalgetv2` に出るか（5節の `FindMedicalDataAsync` の約束と 3節の7 の前提）。`tmedicalgetv2` の `Medical_Time` が登録の時刻か（6.4 の比べ）。`tmedicalgetv2` が明細（件数・請求用コード）を返すか（6.4 の残る見落としを閉じられるか）。内服の `Medication_Number` が1日量・製剤の単位か（4.4）。結果 `20`・`21`・`K` の出し方。

## 8. 危険事象の一覧への書き足し（#430 の実装の PR で、analyst に頼む）

- HZ-106：中途データの送信の患者番号・診療日・診療科を、結び付けへの複合の外部キーで縛る（4.1）。付け替えの後は 409（6.1）。MD-05。
- HZ-107：エラー80 を受理と読まず、照会で医師・診療科・登録の時刻を比べる（6.4）。送る前に相手の中途データを確かめる（6.1）。同じ鍵の中途データの送信は1つ（4.1）。MD-07・MD-12。
- HZ-106 に足す：患者番号のない受付（`K3`）を警告つき受理と読まず、結び付けを作らない（5.1。MD-10）。照会・送り直し・印の付け直し・送信で、本文の患者を相手への照会より前に照らす（6.1・6.2・6.6。MD-01）。
- HZ-107 の「まだ確かめていないこと」に足す：試行が時間切れになった後の窓（期限と余裕の2分）の中に職員がレセコンで手入力した中途データを、ZERO の送信の受理と読みうる（6.4 の残る見落とし。画面の案内と、M4 で明細を比べる項目を足すまで残る）。
- 送るときの中身の誤り（新しい行にするか HZ-111 を広げるかは analyst が決める）：中途データの中身が、確定した処方と違う形でレセコンに入る危険（請求用コードの誤り・マスタの版の取り違え、量の基準の変換の誤り、時点ごとの量の扱い）。対策は、請求用コードを行が指す版から読む（4.5）、変換は `DoseRules` の決まった規則だけ（4.4）、表せない明細を部品が `item-not-representable` で拒む（5節）。確かめは MD-03・MD-04・C15。
- HZ-111：送った内容を明細の表に量の型のまま残し、元の処方の版と行を指す（4.3。BL-5 の「送った後に変わった」の比べの土台）。下書きを送らない（MD-02）。変換できない量を送らない（MD-03）。行の「まだ確かめていないこと」から、中途データの送信で確かめたものを外す。

## 9. チケットの切り方

| ID | 題 | 中身 | 依存 |
| --- | --- | --- | --- |
| BL-4（#430） | 処方の中途データの送信、エラー80、警告つき受理、「会計待ち」の印 | この設計メモの 4.1〜4.5（病名の表を除く）、5節、6節、MD-01〜15。Orders のマスタの列・新しい版と `IEncounterPrescriptionContents`。画面は ux-designer が `billing-link-m3-ui.md` に節を足す | #429・#421（済み） |
| BL-4b（新） | 病名を中途データに入れる | `submission_disease_item`、病名のモジュールの公開の読み、6.1 の手順8 に病名を足す。病名を含む下見と、病名だけの受付の送信 | 病名の確定のチケット（11節の1 の約束を満たすもの）、BL-4 |

検査・処置の指示は、指示のチケットの設計で、同じ形の明細の表を足すかを決める（送る範囲に入れる前に、この設計メモに節を足す）。

## 10. 他の設計メモから変えるところ

| 箇所 | 変えること |
| --- | --- |
| `billing-link-m3.md` 4.2 の `kind = 'medical_data'` の行、6.3 の最後の項、9節の BL-4 の行 | この設計メモを指す（列・明細・エラー80 の扱いを決めた） |
| `visit-flow.md` 10.5 | 明細の表の名前（`submission_item` → 4.3 の種類ごとの表）、部品の口（5節）、`partial`・`accepted_with_warning` の状態はこの設計メモを正とする |
| `prescriptions.md` 5.2・13節の2 | `orders.drug.claim_code`（4.5）。全量は BL-4 では足さない（4.4） |

## 11. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 病名の確定の最小の約束（BL-4b の前提） | 病名のチケットで次を満たす：(1) 病名は患者に属し、医師の確定で版ができる（下書き・代行入力の未確定を区別できる。REQ-307）。(2) 版は、どの受付で確定したかを持つ（`encounter_id`。受付なしの確定は送らない）。(3) 公開の読み `IEncounterDiseasesForBilling.ListAsync(EncounterId)` が、**その受付で確定した病名の版（新しく付けた・転帰を付けた・直した）** だけを返す（前の受付で送った病名を毎回送らない）。(4) 各版が、傷病名コード（7桁。病名のマスタ。未コード化の病名は決まった符号と名前）、修飾語コード、開始日、疑いの印、主病の印、転帰と転帰日を、型つきで持つ（4.3 の `submission_disease_item` の列）。(5) 版は書き換えない（訂正は新しい版）。マスタは prescriptions.md 3.2 の版の表に `kind = 'disease'` を足す形でよい（同 13節の1）。**#466 で満たした（`docs/specs/diseases.md`）** |
| 2 | レセコンの求める量の基準（内服の数量が1日量・製剤の単位か） | 4.4 は ORCA の中途データの公開の仕様と CLAIM の慣行による推定。7.2 で WebORCA に当てて確かめる。違えば 4.4 の表だけを直す（変換は `DoseRules` のまま） |
| 3 | 全量（注射の本数、外用の g） | BL-4 では送らない。ORCA の部品（M4）の前に、処方箋（REQ-511）のチケットと一緒に量の型に全量を足し、注射・外用の行の送り方を 4.4 に足す |
| 4 | 用法のレセコン側の符号（ORCA の用法コード） | BL-4 は ZERO の用法の符号と1日の回数・日数を送る。ORCA の部品（M4）で、用法の対応（マスタの列か対応表か）を決める |
| 5 | 処方のない受付（診察だけ）の「会計待ち」の印 | 送るものがない（409 `medical-data-empty`）ので印も付かない。`receipt_system` で困るなら、明細なしで印だけ付ける操作を BL-5 か画面の設計で足す |
| 6 | 時計のずれの余裕（6.4 の2分）と、窓の中の手入力を受理と読む残る見落とし | 定数で始める。窓は届いたかもしれない試行だけにする（6.4）。WebORCA で `Medical_Time` の意味と `tmedicalgetv2` が明細を返すかを確かめた後（7.2）に、余裕を見直し、返すなら明細の比べを足す。それまでは「不明」の間に手入力しない案内で狭める |
