# 会計連携 BL-4：診療行為・病名（中途データ）の送信と、警告つき受理

- チケット：#430（BL-4。リスクA）。この設計メモは #430 の受入条件の1つ目（着手前の設計）。実装は #430 で行う。12節は #543（M3-14。検査と栄養指導を中途データに入れる。ADR-0058）の着手前の設計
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
| 中途データの登録（`medicalmodv2` 01） | `00` | `Accepted`（`Medical_Uid` を識別子に）。**M4-10 の D で変える**：中の警告と結果も読み、警告があれば受理にしない（見本 m2 は `W02` つき。`orca-adapter.md` 8.3） | m1・m2・m4 |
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

`POST /api/encounters/{encounterId}/medical-data-submissions`。本文 `{patientId, idempotencyKey, expectedContentsVersion}`（削除の後などの新しい世代は `replacesSubmissionId` も。`billing-link-m3.md` 12.4）。`expectedContentsVersion` は窓で見た内容の印で、必須（6.1a）。権限は来院の送信と同じ `billing.operate`（新しい操作を足さない）。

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
  9a. 窓で見た内容の印（`expectedContentsVersion`）と、手順3〜9 で読んだ内容の印を比べ、違えば 409 `contents-changed`（6.1a）。止まる理由（手順3〜9 の 409）が先に返る。手順7a の一覧を読む前と、入り直しの後の両方で比べる。
  10. `submission`（`owner` は今の持ち主の設定ではなく `visit_link.owner` を写す）と明細の行と試行1を足す。受付が `examination_finished` なら `IEncounterProgress.BillingSubmittedAsync`（「会計待ち」へ。`receipt_system` の受付はここで初めて進む。`awaiting_billing` なら呼ばない）。監査 `billing_link.medical_data_submitted`（患者と送信の ID。監査の行は中身・件数の列を持たない。明細の件数は送信の行の列が持つ。#543 の設計で実装に合わせて直した）を積み、コミットする。
- トランザクションの外：`SubmitMedicalDataAsync`（時間の上限は来院の送信と同じ。部品が投げた例外は `unknown`）。
- トランザクション2：結果の行と監査を書いてコミットする。
- その後：6.6 の「会計待ち」の印。
- 応答：トランザクション2の後の中途データの状態。

`GET /api/encounters/{encounterId}/medical-data-preview`（下見。権限は `billing.operate.view`）：手順3〜9 と同じ確かめを読みだけで行い、`patientId`・`encounterId`、結び付けたレセコンの患者番号・診療日・診療科（誰の、どのレセコンの受付に送る明細かを同じ画面で確かめるため。画面は応答の `patientId` を開いている患者と照らし、違えば出さない。#224 の共通の仕組み）、送る明細（薬の名前・請求用コード・送る量・単位・基準・日数・当てた変換）と、止まる理由（符号と当たった行）を返す。部品を呼ばない（送る前の確かめは送るときだけ）。#543・#1039 で次を足した：

- `contentsVersion`：送る内容の印（6.1a）。止まる理由があれば `null`。
- `drugs` の `unitLabel`・`usageName`：単位と用法の表示名（指示が指すマスタの版の値）。符号は画面に出さない（`ui-writing.md` UW-1-2）。送る明細・印・台帳には入れない。
- `accessReason`（問い合わせの引数）と閲覧の記録：下見は患者の処方・病名・検査・栄養指導の事実を返すので、ほかの患者の読みと同じ共通の確かめ（`IPatientAccessAudit.OpenAsync`。対象は受付、「今日の受付があるか」は受付の診療日が今日で取消でないこと）を通す（REQ-702 の1〜3。#1039）。理由が要る医療機関で理由がなければ 403 `access-reason-required`、知らない理由は 400。書くのは閲覧の記録だけで、記録を書けなければ中身も返さない。画面は、患者を開いたときに選んだ理由をそのまま付ける。

### 6.1a 窓で見た内容の印（`contentsVersion`・`expectedContentsVersion`）

医事職員が窓で確かめた後に、医師が処方を取消す・患者番号の対応が付け替わるなどで送る内容が変わると、見ていない内容を送ることになる（UI-5-2、HZ-111・HZ-106）。見た内容と送る内容が同じことを、サーバーが比べる（設計担当の答え：PR #1020 のコメント）。

- 作り方：受付と患者、結び付けたレセコンの受付（結び付けの ID・患者番号・診療日・診療科）、送る明細（処方・病名・検査・栄養指導）の版の ID・行番号と値（量・単位・基準・当てた変換・請求用コード・日数・開始日・転帰・指導の日時など）を、版の ID と行番号で並べて SHA-256 にした、43文字の中身の読めない値。先頭に作り方の版を入れる（作り方を変えると前の印は合わず、見直してもらう側に倒れる）。DB に保存せず、ログに出さない。送らない検査・記録のない依頼の数・表示名は入れない（送る内容でない）。
- 下見と送信は、同じ1つの関数で印を作る。
- 職員の送信（最初の送信と新しい世代）では必須：ない・`null`・形が違えば 400。受付のロックの後に比べ、違えば 409 `contents-changed`（何も書かず、レセコンにも照会しない）。応答に新しい印や内容を入れない（見直さずに送り直す作りを作らせない）。
- **自動の送信（BL-8）は対象外**：人が下見を見ていないので、比べる印がない。職員か自動かは、サーバーの中の呼び出し元が渡す引数（`MedicalDataSender`）だけで決める。本文の値や、印がないことから推し量らない（推し量ると、印を省いた職員の要求が自動の送信として通る。PR #1020 のセキュリティ R2）。
- 同じ世代の送り直し（6.2）は前に送った明細をそのまま送り、今の内容と違えば `source-changed-since-submission` で止まるので、印を受けない。
- 残る限界：(1) 別の受付からの病名の取消は、この受付の行をロックしない。比べた直後に取消されると送られるが、「送った後に変わった」の印が付く。(2) #543 より前に作った送信の行（検査・栄養指導の件数が NULL）を同じ世代で送り直すと、検査・栄養指導の違いで止まらない（架空のデータにしかない）。

### 6.2 照会と送り直し

今の `POST /api/billing-submissions/{submissionId}/inquiries`・`/resends` を、送信の行の `kind` で分ける（パスは増やさない）。

- 照会を受ける状態、送り直しを受ける状態は来院の送信と同じ（照会：`unknown`・`conflict`。送り直し：`rejected` 系・`not_delivered`・`not_found`・`conflict`）。`partial` は照会も送り直しも 409 `partial-needs-manual-fix`（6.3）。`accepted_with_warning` は `accepted` と同じく 409 `inquiry-not-needed`・`already-accepted`。
- 確かめの順は今の `RetryAsync` のとおり：(1) 送信の行を読み、本文の `patientId`・`encounterId` が送信の行と違えば 409 `record-context-mismatch`（何も書かず、相手に照会しない）、(2) 結び付けの有無、(3) 受付のロック、同じ鍵の試行（同じ種類の操作なら今の状態）、今の状態で進めるか、(4) 送り直しのときだけ、送る前の確かめ（6.1 の手順7a と同じく、一覧を読むときはトランザクションを抜けて読み、`PreSendList` を持って入り直す）。
- 送り直しは、上の確かめを通してから、明細の行をそのまま送る。処方を読み直さない（読み直すのは BL-5 の送り直しの世代）。BL-5 で、送った後に中身が変わっていれば同じ世代の送り直しを 409 にする確かめと、削除・新しい世代を足した（`billing-link-m3.md` 12.4）。
- **送り直しの止まる理由（#1039）**：送り直しも、中身の比べ（409 `source-changed-since-submission`）の後に、最初の送信と同じ止まる理由（6.1 の手順3〜9 と 12.6。処方の訂正の下書き `open-prescription-correction`、下書き `open-order-drafts`、栄養指導の下書き、患者番号の対応の変更 `patient-link-changed`、対応表の欠けなど）を確かめ、取消の受付は 409 `encounter-cancelled` で止める。どれも何も書かず、相手に送らない。送る前の一覧を読んだ後の入り直しでも、もう一度確かめる。下書きは今の確定版を変えないので中身の比べでは止まらず、誤りと分かった訂正前の処方が届いていた（HZ-111）。照会は中身を送らないので止めない。自動の送り直し（BL-8）にも同じ確かめがかかる。
- レセコンの受付の取消の結果を待っている間・結果が分からない間の送り直しは、中身の比べの前に 409 `visit-cancellation-unsettled` で止める（`billing-link-m3.md` 12.4・12.13 の8）。前は「取消は記録がすべて取消された受付でだけ起き、中身の比べで先に止まる」として確かめを足していなかったが、取消が拒まれた後に記録を作り直した受付では、取消を照会すると中身が変わらないまま不明になり、送り直しが届いていた（#1382。HZ-107）。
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
- 受付一覧・画面B の `medicalData` は、削除の状態（`deletion`）と、削除が `deleted` のときだけ値を持つ `resendRequired`（送り直すものがあるか）も返す（#543。`BillingLinkStatusView.ResendRequired`）。一覧にないと、削除して送り直していない受付と、送り直すもののない受付を見分けられず、送り忘れが「受理」に隠れる（HZ-171）。判定は `EncounterLedger.NothingToResend` の1か所で、一覧と画面B の値は同じになる。一覧で読むのは、削除が `deleted` の受付だけ。職員に見せる情報は増えない（真偽だけ）。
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
- 残る見落とし（HZ-107。8節と11節の6）：試行が時間切れで「不明」になり、相手に届いていなかったのに、その窓（期限と余裕の2分）の中にレセコンの職員が同じ医師・診療科で同じ受付の中途データを手で入れると、`found` と読み、ZERO の処方の中身が届いていないのに「受理」と出る。来院の送信と違い、中途データは中身（薬）を比べていない。今は次で狭める：(1) 画面は「不明」の間、レセコンで手入力しないよう示す（文言は画面設計担当）。MD-07 の台本でこの案内が出ることを確かめる。(2) 7.2 で、`tmedicalgetv2` が明細（件数・請求用コード）を返すかを WebORCA で確かめ、返すなら M4 で明細の件数と請求用コードの組を比べる項目に足す（返せない相手では比べられない項目として数え、`found_different` にする）。**M4-10 の設計で決め直した**：`tmedicalgetv2` は明細を返さない。ほかが合えば `found_different` でなく「警告つき受理」にし、確かめていないことを示す（`orca-adapter.md` 8.3）。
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
| 窓で確かめた後に、送る内容が変わった | 409 `contents-changed`（6.1a）。何も書かない。画面は読み直した内容をもう一度確かめさせる（自動で送り直さない） |
| 確かめた内容の印がない・形が違う（職員の送信） | 400。何も書かない |
| 送り直すときに、下書き・患者番号の対応の変更などの止まる理由がある | 最初の送信と同じ 409（6.2）。何も書かない |
| 開く理由が要る患者の下見を、理由なしで読んだ | 403 `access-reason-required`。中身を返さない（6.1） |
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

検査・処置の指示は、指示のチケットの設計で、同じ形の明細の表を足すかを決める（送る範囲に入れる前に、この設計メモに節を足す）。→ 検査の指示と栄養指導は 12節（#543、ADR-0058）で足した。処置の指示はまだない。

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
| 3 | 全量（注射の本数、外用の g） | BL-4 では送らない。ORCA の部品（M4）の前に、処方箋（REQ-511）のチケットと一緒に量の型に全量を足し、注射・外用の行の送り方を 4.4 に足す。→ `docs/specs/orca-adapter.md` 8.2（外用は投与総量を送る。注射は表せない明細にする） |
| 4 | 用法のレセコン側の符号（ORCA の用法コード） | BL-4 は ZERO の用法の符号と1日の回数・日数を送る。ORCA の部品（M4）で、用法の対応（マスタの列か対応表か）を決める。→ `docs/specs/orca-adapter.md` 8.2（医療機関ごとの対応表） |
| 5 | 処方のない受付（診察だけ）の「会計待ち」の印 | 送るものがない（409 `medical-data-empty`）ので印も付かない。`receipt_system` で困るなら、明細なしで印だけ付ける操作を BL-5 か画面の設計で足す |
| 6 | 時計のずれの余裕（6.4 の2分）と、窓の中の手入力を受理と読む残る見落とし | 定数で始める。窓は届いたかもしれない試行だけにする（6.4）。WebORCA で `Medical_Time` の意味と `tmedicalgetv2` が明細を返すかを確かめた後（7.2）に、余裕を見直し、返すなら明細の比べを足す。それまでは「不明」の間に手入力しない案内で狭める |

## 12. 検査と栄養指導を中途データに入れる（M3-14。#543 で決めた）

#543 の着手前の設計。実装は #543 で行う（この設計メモの PR はチケットを閉じない）。

- 土台：この設計メモの 3〜7節（BL-4）、`billing-link-m3.md` 12節（BL-5。以下「BL-5」）、`lab-orders-and-nutrition-requests.md`（以下「指示メモ」）、`nutrition-records.md`（以下「栄養記録メモ」）、`billing-automation.md`（BL-8）、`tenant-export.md`
- ADR：**ADR-0058**（この節で決めた、検査・栄養指導の送るきっかけと、栄養指導の算定の項目を選ばないこと）。従うもの：ADR-0006、ADR-0023（決定3・6）、ADR-0035、ADR-0036・0042、ADR-0053
- 要求：REQ-501 の1・4・6・7、REQ-505 の1・2、M3-14 の受入条件、CASE-01 の場面9・R9
- 危険事象：HZ-111（主）、HZ-106、HZ-107。新しい危険事象の案は 12.14

### 12.1 目的と利用場面

| 誰が | いつ | 何をする | この節で特に守ること |
| --- | --- | --- | --- |
| 医事職員 | 医師が記録・処方・検査の指示を確定し、管理栄養士が栄養指導の記録を確定した後（CASE-01 の場面9。11:15） | 下見で、処方・病名に加えて、当日の検査と栄養指導（日時・時間・形）を確かめてから送る | 実施した検査・指導だけを送る。「次回の受診時」の検査を、指示を出した受付で送らない。栄養指導の算定の項目（初回・2回目など）をソフトが選ばない。栄養指導の記録の中身を医事職員に見せない（REQ-701 の ×） |
| 医事職員 | 前の受付で出た「次回の受診時」の検査を、今日の受付で採った | 下見の「送らない検査（前の受付の指示）」を見て、レセコンで入れる | 採ったかどうかの記録（REQ-411）がない間は、ZERO から送らない（ADR-0058 の決定1） |
| 医事職員 | 送った後に、医師が当日の検査の指示を取消した・管理栄養士が栄養指導の記録を確定・訂正・取消した | 受付一覧・画面B の「送った後に変わった」の印を見て、削除と新しい世代の送り直しをする（BL-5 12.4） | 印は、送った明細の版の集まりと今の版の集まりの比べで必ず出る。時計の前後に頼らない |
| 管理栄養士 | 指導の記録を書いている途中 | ― | 記録中（下書き）の受付は送らない（409）。書きかけの時間・形が会計に入らない |

### 12.2 受入条件との対応（#543）

| #543 の受入条件 | 満たす所 |
| --- | --- |
| 確定した検査の指示と栄養指導（依頼か記録か、どちらをきっかけにするかは設計で決める）を、処方・病名と同じ中途データに入れる（BL-4 の形） | 12.3 の1〜3（ADR-0058）、12.4（明細の表）、12.6（送信の手順） |
| 送った後に指示が訂正・取消されたら「送った後に変わった」印が出る | 12.7（印の部分 `lab_orders`・`nutrition`）、12.8（削除・送り直し） |
| CASE-01-R9（送った内容が確定した記録・指示と食い違わない） | 12.6 の手順8（今の確定版だけを読み、明細に版を写す）、12.7 の不変条件、12.13 の LN-01・LN-04・LN-13、12.13.2 の通し |
| 共通の受入条件（増えたデータを #274 の範囲に） | 12.10 |

### 12.3 比べた案と選んだもの（ADR-0058）

| 論点 | 採用 | 採らなかった案と理由 |
| --- | --- | --- |
| 1. 検査の送るきっかけ | **検査の日が「当日」（`same_day`）の、確定して取消していない指示の今の版だけを、指示を出した受付で送る**。「次回の受診時」（`next_visit`）・「日付」（`date`）の指示は送らない。当たる受付（指示メモ 3.2 の `labDue`）の下見に「送らない検査」として示す | 確定した指示をすべて、指示を出した受付で送る：CASE-01 の D0 に、D+28 に採る採血を請求する。当たる受付で送る：当たる受付は保存せずに読むときに決める規則（ADR-0042 の決定2）で、別の用件の受診（風邪）で採らなかった検査を請求し、ほかの受付を取り消すだけで送った明細の意味が変わる（看護師への知らせで、実施の事実ではない）。検体の採取の記録（REQ-411）ができるまで何も送らない：同じ受診で出して採る当日の検査まで二重入力になる |
| 2. 栄養指導の送るきっかけ | **確定して取消していない栄養指導の記録（今の版）を、記録の受付で送る**。依頼だけでは送らない。依頼のない記録も、依頼の有無を明細に持って送る | 依頼を、依頼の受付で送る：依頼は指導の前で、別の日に指導することがある（後日の予約。栄養記録メモ 3.6）。依頼と記録がそろったときだけ送る：依頼のない記録を送らないと、算定してよいかを ZERO が決めたのと同じになる（ADR-0006） |
| 3. 栄養指導の中身 | **実施の事実（指導の日時・時間（分）・形・依頼の有無・記録と版の ID・記録した職員）だけ**。算定の項目の符号を持たない。記録の4欄は送らず、明細にも持たない | 医療機関が形ごとに算定の項目の符号を設定する：初回・2回目以降の区別を選ぶ規則がなお要り、算定になる。ZERO が過去の記録を数えて符号を選ぶ：ADR-0006 に反する |
| 4. 検査の請求用コード | 検査マスタに `claim_code`（9桁）を足し、指示の行が指す版の行から読む（`orders.drug.claim_code` と同じ形。4.5。指示メモ 5.2 の予告どおり） | BillingLink に検査の対応表を置く：3節の3 と同じ理由（手で対応づけると別の検査の会計になる） |
| 5. 明細の持ち方 | 種類ごとの子の表 `submission_lab_item`・`submission_nutrition_item`（3節の2 と同じ） | 既存の薬の表に種類を足す：列の多くが種類ごとに NULL になり、CHECK が読みにくくなる |
| 6. 印の比べ方 | 処方・病名と同じく、送った明細の版の集まりと今の版の集まりを比べる（BL-5 12.2 の1）。前に送った中途データ（件数が NULL）は、この2つの部分を比べない | 記録の数（`record_change_count`）に栄養指導の記録を足す：`IEncounterRecordFacts` を医師の記録だけに保つ決め（栄養記録メモ 4.3）に反し、来院だけを送った受付の記録の印が栄養指導で付く |
| 7. 栄養指導の記録の下書き | 受付に確定前の栄養指導の記録（訂正の下書きを含む）があれば、409 `open-nutrition-record-drafts` で送らない | 無視して送る：書きかけの指導が抜けた中途データが受理され、確定の後に必ず削除と送り直しになる（処方の 409 `open-order-drafts`・`open-prescription-correction` と同じ向き） |
| 8. Records の読みの口 | 既存の `INutritionRecordFacts`（Records が定め Records が実装）に受付ごとの読みを足す | `IEncounterRecordFacts` に入れる：医師の記録の件数・時刻・変化の意味が変わり、`no-finalized-record`・記録の印・受付一覧の「記録はすべて取消」に栄養指導が混ざる（栄養記録メモ 4.3 の表、HZ-519） |
| 9. 栄養指導だけの受付（医師の記録がない） | 今のまま 409 `no-finalized-record`（送らない） | 栄養指導だけで送れるようにする：受付の進め方（REQ-107 の3「栄養指導中」）と一緒に決めることで、この節で先取りすると受付の状態の意味を変える（栄養記録メモ 14節の5。12.17 の2） |

ADR-0058 を書いた。外部へ送る中身の範囲と送るきっかけの意味は長く残る約束で、REQ-411（検体の採取）・M4（ORCA の部品）で見直す条件があるため。論点4〜9 は既存の決定（BL-4・BL-5・ADR-0023）の当てはめ。

### 12.4 データモデル

すべての表は `tenant_id` を持ち、ADR-0015 の行単位のセキュリティ（`FORCE`）と照会の共通フィルタの対象にする。CHECK は、NULL になれる列を NULL にした行を当てて拒まれることを試験で確かめる（lessons）。

**Orders：`orders.lab_test` に足す列**

- `claim_code text NULL`、`CHECK (claim_code IS NULL OR claim_code ~ '^[0-9]{9}$')`。マスタの版の行は書き換えない（`orders.master_row_immutable()`）ので、今の版（`zero-fictional-lab-master-2026.12.1`）の行は NULL のまま残る。架空の検査マスタの新しい版（`zero-fictional-lab-master-2026.12.2.json`）で値（架空の9桁）を入れる。一度埋め込んだ版のファイルは変えない・消さない（ADR-0039 の決定2）。
- 請求用コードは、確定版の行が指す版の行（`lab_order_item.test_release_id`・`test_code`）から読む。今の版で引き直さない（4.5 と同じ。医師が確定したときの検査の行と別の版の値で送らない）。古い版を指す指示（新しい版を入れる前に確定したもの）は 409 `lab-claim-code-missing` になる（12.12）。

**BillingLink：`billing_link.submission` に足す列**

| 列 | 型 | 制約 |
| --- | --- | --- |
| `lab_item_count` | `integer` | NULL 可。`CHECK ((kind = 'medical_data' OR lab_item_count IS NULL) AND (lab_item_count IS NULL OR lab_item_count >= 0))` |
| `nutrition_item_count` | `integer` | 同じ形 |

- 2列は、NULL か非NULL かをそろえる：`CHECK ((lab_item_count IS NULL) = (nutrition_item_count IS NULL))`（既存の行は両方 NULL なので、NOT VALID にせず検証して付ける）。
- NULL は「この節より前に送った中途データ」（検査・栄養指導を送る前）。**新しい中途データの行の必須は DB の CHECK にせず、アプリが必ず入れる**（`manual_resolution.disease_versions` と同じ形。C# の書く口は件数を null にできない `int` で受け、新しい行の件数が非NULL であることを LN-09 で確かめる）。NOT VALID の CHECK `ck_submission_new_visit_registration_required` には足さない。理由：書き出しの `BillingLinkPortability.CountLegacySubmissionsAsync` はこの CHECK の式をカタログから読み、式が偽の行が1件でもあれば書き出し全体を `billing_link.legacy_submission_present` で断る（`tenant-export.md` 14.2 の A）。足すと、#543 の前に中途データを送った医療機関の書き出しがすべて止まり、取り込みでも前の版の書き出しにある中途データの行（件数 NULL）が INSERT で拒まれる。件数 NULL の行は「比べない」に倒れる（12.7 の2）ので、アプリの誤りで新しい行に NULL が入ると印が出なくなる。この危険は、書く口の型（null にできない）と LN-09 の試験で塞ぐ（#543 のコードレビュー M1 の案 (a)）。
- `ck_submission_medical_data_items` を置き換える：`CHECK (kind <> 'medical_data' OR (drug_item_count IS NOT NULL AND disease_item_count IS NOT NULL AND drug_item_count + disease_item_count + COALESCE(lab_item_count, 0) + COALESCE(nutrition_item_count, 0) >= 1))`（検査か栄養指導だけの中途データを許す。`COALESCE` で NULL の素通りを作らない）。
- 件数と明細の行の数が合うことは、アプリが書くときに確かめ、試験で見る（4.1 と同じ）。

**`billing_link.submission_lab_item`**（送った検査の1行。当日の指示の確定版の1行から作る。確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`submission_id` | `uuid` | 非NULL。`submission_kind text NOT NULL CHECK (submission_kind = 'medical_data')`、`FOREIGN KEY (tenant_id, submission_id, submission_kind) REFERENCES billing_link.submission (tenant_id, id, kind)` |
| `item_no` | `smallint` | 主キー `(tenant_id, submission_id, item_no)`、`CHECK (item_no BETWEEN 1 AND 200)` |
| `lab_order_id`・`lab_order_version_id`・`order_item_no` | `uuid`・`uuid`・`smallint` | 非NULL（元の指示の確定版と行。スキーマをまたぐ外部キーは張らない）。`CHECK (order_item_no BETWEEN 1 AND 50)`、`UNIQUE (tenant_id, submission_id, lab_order_version_id, order_item_no)` |
| `send_trigger` | `text` | 非NULL、`CHECK (send_trigger = 'same_day_order')`（送るきっかけ。ADR-0058 の決定1。REQ-411 で `specimen_collected` を足すときに CHECK を広げる） |
| `test_code` | `text` | 非NULL、`CHECK (test_code ~ '^ZL[0-9]{4}$')`（`orders.lab_test.code` と同じ書式。本物のマスタで書式を見直すときは両方を同じ PR で直す） |
| `test_claim_code` | `text` | 非NULL、`CHECK (test_claim_code ~ '^[0-9]{9}$')` |
| `test_name` | `text` | 非NULL、`CHECK (char_length(test_name) BETWEEN 1 AND 100)`（指示の行の名前の写し。患者の情報ではない） |
| `destination` | `text` | 非NULL、`CHECK (destination IN ('outside','inside'))`（外注・院内。指示の確定版の値。ZERO は点数を変えない。レセコンが扱う） |

**`billing_link.submission_nutrition_item`**（送った栄養指導の1件。確定した栄養指導の記録の今の版から作る。確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`submission_id`・`submission_kind` | | 上と同じ外部キーと CHECK |
| `item_no` | `smallint` | 主キー `(tenant_id, submission_id, item_no)`、`CHECK (item_no BETWEEN 1 AND 20)` |
| `record_id`・`record_version_id`・`record_version_number` | `uuid`・`uuid`・`integer` | 非NULL（記録と送った版。スキーマをまたぐ外部キーは張らない）。`CHECK (record_version_number >= 1)`、`UNIQUE (tenant_id, submission_id, record_id)`（1つの記録は1行） |
| `guided_at` | `timestamptz` | 非NULL（版の `clinical_at` の写し。指導の日時） |
| `guidance_minutes` | `smallint` | 非NULL、`CHECK (guidance_minutes BETWEEN 1 AND 600)`（`records.record_version` と同じ範囲） |
| `guidance_form` | `text` | 非NULL、`CHECK (guidance_form IN ('individual','group'))`（栄養記録メモ 5.3。形の値を足すときは両方の CHECK を同じ PR で広げる） |
| `nutrition_request_id` | `uuid` | NULL 可（NULL は「依頼なし」。記録の行の写し。Orders を指すが外部キーは張らない） |
| `recorded_by` | `uuid` | 非NULL（記録の書き手＝確定した管理栄養士。`finalized_by = author` なので同じ値） |

- 記録の中身（`subjective`〜`plan`）の列を持たない（ADR-0058 の決定3）。算定の項目の符号の列を持たない。
- 明細の行は、送信の行と同じトランザクション1で書く。送り直し・照会はこの行をそのまま使う（6.1 の手順10・6.2 と同じ）。
- C# の型：`MedicalDataLabItem`（`LabOrderId`・`LabOrderVersionId`・行番号・`LabTestCode`・名前・`LabTestClaimCode`（9桁の値の型。新しく置く）・外注か院内か）、`MedicalDataNutritionItem`（`RecordId`・`RecordVersionId`・版の番号・指導の日時・時間・形・依頼の参照（NULL 可）・書き手）。素の `string`・`int` で受け渡さない。形は列挙（`GuidanceForm`）で持つ。

**`billing_link.manual_resolution` に足す列**（BL-5 12.5 の写し）

- `lab_order_versions uuid[] NULL`、`nutrition_record_versions uuid[] NULL`。`CHECK (kind = 'fixed_at_receipt' OR (lab_order_versions IS NULL AND nutrition_record_versions IS NULL))`、`CHECK (lab_order_versions IS NULL OR array_position(lab_order_versions, NULL) IS NULL)`（栄養指導も同じ）。
- 新しい `fixed_at_receipt` の行には、アプリが必ず入れる（`disease_versions` と同じく DB では必須にしない。NULL の行は「この節より前の記録」）。12.7 の3 で比べる。

**関門と一覧**：新しい2つの表は性格 `finalized` なので、関門のファイル（`DatabasePrivilegeRules.cs`）に載せる変更と `gate-change-approved` が要る（このPRでは触らない。実装の PR で載せる）。`BillingLinkModule.AppendOnlyTables`（`DatabaseRoleGuard` の7）と、医療機関で分ける表（`IsolatedTables`）に足す。

### 12.5 Orders・Records の公開の読み

どれも、作業の単位のトランザクションの中で、受付の行のロックの後に呼ぶ（6.1 の手順8）。行単位のセキュリティで今の医療機関の行だけを読む。中身（記録の4欄、依頼の自由記述）は返さない。

| 口 | 定める・実装する | 中身 |
| --- | --- | --- |
| `IEncounterLabOrdersForBilling`（新） | Orders・Orders | `ListAsync(EncounterId)` → `EncounterLabOrdersForBilling(SameDay, DueFromEarlier, NutritionRequestsAwaitingRecord)`。`SameDay`：その受付で出した、検査の日が「当日」で確定して取消していない指示の今の版（`FinalizedLabOrderForBilling(LabOrderId, LabOrderVersionId, PatientId, EncounterId, string Destination, Items)`、行は `(OrderItemNo, LabTestCode, TestName, string? ClaimCode)`。請求用コードは行が指す版の値、ない版は null）。`DueFromEarlier`：前の受付で出た「次回の受診時」「日付」の指示で、指示メモ 3.2 の規則でこの受付に当たり、結果のないもの（`LabOrderDueForBilling(LabOrderId, PatientId, EncounterId OrderEncounterId, 指示の日, 指示した医師, 検査の名前)`。7.4 の「本日の検査」と同じ照会で、**この受付の患者の指示だけ**を返す。前回の受診日も、この受付の患者の受付から決める）。`NutritionRequestsAwaitingRecord`：その受付で出した、確定して取消していない栄養指導の依頼のうち、生きている確定した記録が結び付いていないものの数（`INutritionRecordFacts.GetByRequestsAsync` で決める。依存の向き Records ← Orders のとおり） |
| 同上 | 同上 | `GetFactsManyAsync(IReadOnlyCollection<EncounterId>)` → 受付ごとに `EncounterLabOrderFacts(CurrentSameDayVersions, CancelledSameDayVersions, LastChangedAt?)`。「当日」の指示の今の確定版の ID の集まり（取消を除く）と、取消した「当日」の指示の**すべての**確定版の ID の集まり（最後の版だけでなく。今は訂正がなく版1だけ。12.7 の7）、最後の確定・取消の時刻（示すためだけ）。指示のない受付も空の集まりで返す |
| `INutritionRecordFacts`（既存に足す） | Records・Records | `ListForBillingAsync(EncounterId)` → `EncounterNutritionRecordsForBilling(Finalized, OpenDraftCount, OpenDraftAuthors)`。`Finalized`：その受付の、確定した版があり取消していない栄養指導の記録の今の版（`FinalizedNutritionRecordForBilling(RecordId, RecordVersionId, int VersionNumber, PatientId, EncounterId, DateTimeOffset ClinicalAt, int GuidanceMinutes, GuidanceForm Form, NutritionRequestRef? Request, StaffId Author)`）。`OpenDraftCount`：確定も破棄もしていない栄養指導の下書きの数（版1の下書きと訂正の下書きの両方）。`OpenDraftAuthors`：その書き手（409 の本文に使う） |
| 同上 | 同上 | `GetEncounterFactsManyAsync(IReadOnlyCollection<EncounterId>)` → 受付ごとに `EncounterNutritionRecordFacts(CurrentVersions, VoidedRecords, LastChangedAt?)`。生きている確定した記録の今の版の ID の集まり、取消した記録の ID の集まり、最後の確定・取消の時刻（示すためだけ） |

- 返った指示・記録の患者・受付が送る受付のものと違えば、送らずに 500（起きないはずの不整合。病名の 6.1 の手順8 と同じ）。`SameDay`・`Finalized` は患者と受付の両方を照らす。`DueFromEarlier` はもともと別の受付の指示なので、**患者だけ**を照らす（`PatientId` が送る受付の患者と違えば 500。下見でも同じ。`OrderEncounterId` が送る受付と同じなら、当日の扱いと食い違うので同じく 500）。まとめ読み（`…ManyAsync`）は、返った受付の ID ごとに組を作り、頼んでいない受付の ID が返れば 500（並びの順に頼らない）。
- 栄養記録メモ 4.3 の表の `IEncounterRecordFacts` の行は「数えない」のまま（12.3 の8）。新しい `INutritionRecordFacts.ListForBillingAsync`・`GetEncounterFactsManyAsync` は種類で分ける新しい読みなので、同じ表に「栄養指導だけを数える」行として足す（実装の PR。12.15。HZ-519 の「表にない場所が後から足されたとき」に当てる）。医師の記録が混ざらないことは LN-04 で確かめる。
- 口の名前：`IEncounterLabOrdersForBilling.ListAsync` が栄養指導の依頼の数も返すのは、どちらも Orders が持つ指示を1回の読みで返すため。名前から読みにくいので、実装の PR で `IEncounterOrdersForBilling` に広げるか依頼の数を別の口に分けるかを決める（コードレビューの R3。関連する次の変更で）。
- 依存の向き（`Kernel ← … ← Reception ← Records ← Orders ← BillingLink`）は変えない。Orders・Records が自分で定めて自分で実装する口なので、起動時の登録の確かめは足さない（`IEncounterPrescriptionContents` と同じ）。

### 12.6 送信の手順（6.1 に足すこと）

確かめの順は 6.1 のまま。足すのは次のとおり。

- 手順4（下書き）：処方・指示・依頼の下書きは今の `IEncounterOpenOrderDrafts` が数える（検査の指示・依頼の下書きも 409 `open-order-drafts`。指示メモ 4.2）。続けて `INutritionRecordFacts.ListForBillingAsync` の `OpenDraftCount` が1以上なら 409 `open-nutrition-record-drafts`（本文は件数と書き手の `staffId`・表示名だけ。中身・記録の ID は返さない）。
- 手順8（明細を読む）：処方・病名に加えて、
  - `IEncounterLabOrdersForBilling.ListAsync` の `SameDay` の行を、指示の確定の順・行番号の順に明細にする。請求用コードのない行が1つでもあれば 409 `lab-claim-code-missing`（すべての当たった行の、指示の ID・行番号・検査の名前を返す）。
  - `INutritionRecordFacts.ListForBillingAsync` の `Finalized` を、指導の日時の順に明細にする。
  - 明細の数の上限：検査 200 行・栄養指導 20 件を超えれば 409 `medical-data-too-large`（病名の50と同じ符号）。
  - 処方・病名・検査・栄養指導の明細は、同じトランザクションの中の読みから作る。どれかで止まれば何も書かない。確かめの順は処方（今の `drug-claim-code-missing`・`dose-not-convertible`）→ 病名 → 検査（`lab-claim-code-missing`）→ 栄養指導の上限で、先に当たった 409 を返す（それぞれ、その種類の当たった行をすべて返す）。
- 手順9（送るものがない）：処方・病名・検査・栄養指導のどれの明細もないとき 409 `medical-data-empty`。
- 手順10（書く）：送信の行に `lab_item_count`・`nutrition_item_count`（0 を含む。必ず入れる。12.4）を入れ、明細の行を同じトランザクションで足す。監査 `billing_link.medical_data_submitted` の行は変えない（患者と送信の ID だけ。件数は送信の行の列が持つ）。
- 送り直し（6.2）・同じ世代の送り直しの確かめ（BL-5 12.4）・新しい世代（BL-5 12.4。手順3〜10 を通り、指示と記録を読み直す）は、この節の部分も含めて行う。
- 自動の送信（BL-8）：手順の中心が同じなので、`open-nutrition-record-drafts`・`lab-claim-code-missing` は `billing-automation.md` 8.3 の「ほかの 409」（`blocked`）に入る。

**下見**（`GET /api/encounters/{encounterId}/medical-data-preview`）に足す：

- `labs`：送る検査（指示の ID・版の ID・行番号・検査の名前・請求用コード・外注か院内か）。止まる理由（`lab-claim-code-missing` と当たった行）。
- `nutrition`：送る栄養指導（指導の日時・時間（分）・形・依頼の有無・記録した職員の表示名・版の番号）。中身は返さない。下書きがあれば止まる理由（`open-nutrition-record-drafts` と件数・書き手）。
- `labsNotSent`：`DueFromEarlier`（前の受付で出た、この受付の患者の、この受付に当たる検査。指示の日・指示した医師・検査の名前）。「ZERO からは送らない。採ったならレセコンで入れる」と示すため（文言は画面設計担当）。患者の照らしは 12.5 のとおり。
- `nutritionRequestsAwaitingRecord`：この受付の依頼で、記録がまだないものの数（送った後に記録が確定すると印が付くことを、送る前に気づかせるため）。止めない。
- 閲覧の記録と開く理由は 6.1（#1039）。権限は今の下見のまま（`billing.operate.view`。`PermissionTable` で医師・看護師は閲、医事職員は○、管理栄養士・管理者は×）。下見で見せてよい範囲は、処方の薬の名前と同じく、送る検査（`labs`）・送らない前の受付の検査（`labsNotSent`。この受付の患者の指示だけ）の検査の名前・指示の日・指示した医師、栄養指導の実施の事実（`nutrition`。日時・時間・形・依頼の有無・書き手の表示名）、409 `open-nutrition-record-drafts` の件数と書き手の表示名とする。栄養指導の記録の中身は REQ-701 で医事職員が見ないので返さない。`labsNotSent` は、医事職員が検査の名前を見る新しい道（今まで受付一覧では件数だけ。指示メモ 6.6）で、照らす範囲が1つの受付から患者の受付全体に広がるので、患者の絞りを LN-15 と壊す確かめ (4) で確かめる。
- REQ-701 の表（`docs/requirements/common.md`）に、病名の行の「×（会計連携の下見で、送る病名だけを見る）」と同じ形で、医事職員の見る範囲を足す（実装の PR。12.15）：検査の指示を見る行（今は確定の行だけ）を足し、医事職員は「×（会計連携の下見で、送る当日の検査と、この受付に当たる前の受付の検査の名前だけを見る）」、栄養指導の記録の行は今の「×」に「（会計連携の下見で、実施の事実（日時・時間・形・依頼の有無・書き手）だけを見る。中身は見ない）」を添える。

### 12.7 送った後に変わった印（BL-5 12.3 に足す）

| 部分 | 今の値の読み方（公開の口） | 送った時点の値 | 当てる送信 |
| --- | --- | --- | --- |
| 検査（`lab_orders`） | `IEncounterLabOrdersForBilling.GetFactsManyAsync` の `CurrentSameDayVersions` | 送った明細 `submission_lab_item.lab_order_version_id` の重なりを除いた集まり | 中途データの送信（処方・病名の基準 M と同じ行） |
| 栄養指導（`nutrition`） | `INutritionRecordFacts.GetEncounterFactsManyAsync` の `CurrentVersions` | 送った明細 `submission_nutrition_item.record_version_id` の集まり | 同上 |

1. 基準 M・記録の基準 R・印を考える受付は BL-5 12.3 のまま。来院だけを送った受付では、この2つの部分を比べない（処方と同じ。レセコンに ZERO の中途データがないため）。
2. M の `lab_item_count` が NULL（この節より前に送った）なら検査の部分を、`nutrition_item_count` が NULL なら栄養指導の部分を比べない（BL-5 12.8 の「病名の明細がまだ送られないなら病名の部分を比べない」と同じ）。
3. 12.5 の「レセコンで直した」の記録（BL-5 12.5）があれば、その写し（`lab_order_versions`・`nutrition_record_versions`）と比べる。最後の記録の写しが NULL（この節より前の記録）なら、その部分は M の明細と比べる（2 に当たれば比べない）。**2 と 3 の順**：比べる相手は、(i) 最後の「直した」の写しが非NULL ならその写し、(ii) でなければ M の件数が非NULL なら M の明細、(iii) どちらでもなければ比べない、の順で決める。M の件数が NULL（古い）でも、その後の「直した」の記録が写しを持てば、その写しと比べる（写しは、その時点で医事職員がレセコンと合わせた集まりなので）。LN-08 で確かめる。
4. 集まりが違えば「変わった」。`changedAfterSubmission.parts` に `lab_orders`・`nutrition` を足す。`lastChangedAt` は今の部分の最後の時刻の大きい方（示すためだけ）。
5. **不変条件**（試験で確かめる）：送った検査の明細の版の集まり＝送った時点の `CurrentSameDayVersions`、送った栄養指導の明細の版の集まり＝送った時点の `CurrentVersions`。どちらも手順8 が今の集まりをすべて明細にし、明細にできない行が1つでもあれば送らないことで成り立つ。
6. 時計の前後に頼らない：比べるのは版の ID の集まりだけで、送信の `requested_at` と、指示の確定・取消や記録の `clinical_at`・確定・取消の時刻（どれも別々のトランザクションの `now()`）を比べない（`lessons.md`）。送信のトランザクション1は受付の行をロックして読み、版・取消の表は追記だけなので、ロックの前に始まり後にコミットした確定・取消も、後の読みで必ず集まりの違いとして見える。
7. 印になる操作：当日の指示の取消（指示メモ 6.4）、記録の確定（送った後の新しい記録）・訂正（新しい版）・取消（栄養記録メモ 6.4）、受付の状態の手での戻し（ADR-0055）の後に足した当日の指示。検査の指示の訂正（版2。指示メモ 3.5）は今はない（`ck_lab_order_draft_version_number`）。訂正を足すチケットで、当日でなくなった版（訂正で検査の日を「当日」から「次回の受診時」に変えた）と、訂正の後に取消した指示の古い版（送った版1）を、12.8 の「送り直すものなし」と `CancelledSameDayVersions` の扱いに足す（今の形のままだと、送った版1が取消の集まりにも今の集まりにも入らず、削除の後に `medical-data-empty` で送り直せない。12.17 の7）。印そのものは版の ID が変われば出る。「次回の受診時」「日付」の指示の確定・取消は、送らないので印にならない。
8. 印を出す口：受付一覧と画面B（BL-5 12.3 の4）。受付一覧は受付ごとに呼ばず、まとめて読む口（12.5 の `…ManyAsync`）を使う。

### 12.8 削除と送り直し（BL-5 12.4・12.5 に足す）

- 新しい世代は手順8 を通り直すので、取消した当日の指示・取消した栄養指導の記録は入らず、新しく確定した記録・訂正した版が入る。
- 「送り直すものなし」の判定（BL-5 12.4 の #540・#470 の変更の続き）を広げる：**今の処方も、受付の病名（取消を除く）も、当日の検査の指示の今の版も、生きている確定した栄養指導の記録もなく、送った明細が1件以上あり、送った処方の明細の版がすべて取消した処方の版で、送った病名の明細の版がすべて取消した病名の版で、送った検査の明細の版がすべて取消した当日の指示の版（`CancelledSameDayVersions`）で、送った栄養指導の明細の記録がすべて取消した記録（`VoidedRecords`）のとき真**。削除を受けるかの判定（BL-5 12.4）と 12.5 の `resend-required` が同じ判定を使う（今の1つの判定を広げ、写さない）。符号 `no-prescriptions-to-resend` は今のまま。
- **削除を受ける前提も広げる**：削除の確かめ（`CorrectionOperations.cs` の削除の口。今は「今の処方の版が0で、受付の病名も0で、『送り直すものなし』でなければ 409 `no-prescriptions-to-resend`」）の手前の前提を、「**今の処方も、受付の病名（取消を除く）も、当日の検査の指示の今の版も、生きている確定した栄養指導の記録もなく**、『送り直すものなし』でもなければ 409」に広げる（BL-5 12.4 の「受付に ZERO の処方（いまの版）が1つもなく、病名もなければ 409」の前提を、この節で検査・栄養指導まで広げたと読む）。広げないと、検査か栄養指導だけの中途データの中身が変わった受付や、処方を全部取消して栄養指導の記録が残る受付で、印が出るのに削除が 409 になり、ZERO の中にある正しい明細を送り直せない（#543 のコードレビュー M2）。409 の案内の文も「送り直す処方・病名・検査・栄養指導がない」に直す（画面の文言は画面設計担当）。
- 「送り直すものなし」の判定を呼ぶ3か所（削除の確かめ・下見と状態の `resendRequired`・「直した」の確かめ）が、同じ広げた判定と、同じ今の集まり（12.5 の `GetFactsManyAsync`・`GetEncounterFactsManyAsync` か受付ごとの読み）を使うことを、実装の PR で照らす。
- 「レセコンで直した」（`fixed_at_receipt`）を記録するときは、その時点の `CurrentSameDayVersions`・`CurrentVersions` を写しに入れる。

### 12.9 部品の口と模擬の相手（5節に足す）

```csharp
public sealed record ReceiptMedicalDataSubmission(
    /* 5節の項目に足す */
    IReadOnlyList<MedicalDataLabItem> Labs, IReadOnlyList<MedicalDataNutritionItem> Nutrition);
```

- 部品の約束：検査は請求用コード・外注か院内かをそのまま項目に入れ、点数・判断料・採血料を足さない（算定はレセコン）。栄養指導は実施の事実だけを相手の形に表し（ORCA ではコメントの項目などを M4 で決める）、**算定の項目を選ばない**。表せない明細は `Rejected(item-not-representable)` を返し、黙って落とす・別の項目にしない（5節の C15 と同じ）。部品は入力と応答の本文をログに出さない（今の決まり）。明細の ZERO の内部の ID（`lab_order_id`・`lab_order_version_id`・`record_id`・`record_version_id`・`recorded_by`・`nutrition_request_id`）は、台帳での照合と印のために持つもので、相手（レセコン）の項目に入れない。入れる要があると M4 の ORCA の部品の設計で分かったら、何のためかを書いて決める（セキュリティの R1）。
- `partial_registered` の値 `drugs` は「診療行為の部分（薬・検査・栄養指導）だけが残った」の意味で使う（ORCA の `21`。値の名前は変えない。画面の文言は画面設計担当）。
- 模擬の相手：記憶に検査・栄養指導の明細を型のまま持つ。C15 を「検査・栄養指導の明細も送った値のまま届く。栄養指導の明細に算定の項目がない」に広げる。C18「検査か栄養指導だけの中途データ（薬・病名なし）を受け付ける」を足す。M4 の ORCA の部品の受入条件に含める。

### 12.10 書き出し・取り込み（`tenant-export.md` に実装の PR で足す）

#609 の方針と `tenant-export.md` 20.2 の A に従い、**実装の PR で範囲に入れる**（形の版を、実装の時点の main の版の次に上げる）。

- 書き出す：`billing_link/submission_lab_item.ndjson`・`submission_nutrition_item.ndjson`（項目は表の列の lowerCamelCase）、`submission` の `labItemCount`・`nutritionItemCount`、`manual_resolution` の `labOrderVersions`・`nutritionRecordVersions`。前の版の書き出しは、件数・写しを NULL（この節より前の行）として読み、新しい明細を0件として読む。前の版を名乗りながらこれらを持つ書き出しは拒む。新しい版の書き出しでも、#543 の前に送った中途データの行は件数 NULL のまま書き出し、NULL のまま取り込む（件数の必須を NOT VALID の CHECK に入れないので、`billing_link.legacy_submission_present` にも取り込みの INSERT の拒否にも当たらない。12.4）。件数 NULL の行は、2列がそろって NULL で、その送信を指す検査・栄養指導の明細の行が0件であることを確かめる（違えば `billing_link.lab_item_mismatch`）。`tenant-export.md` 14.2 の「M2.5 の形の送信の行」の対象は変えない。
- 取り込みの確かめ（`tenant-export.md` 15.5 の (C) と同じ形。lessons の「書き出し・取り込みの範囲に表を足すときは元の入口の検査を照らす」）：
  - `submission_lab_item`：版が見え、版の指示が `labOrderId`、**指示の患者・受付が送信の `patientId`・`encounterId` と同じ**、指示の検査の日が「当日」、版の中身に `orderItemNo` の行があり、検査の符号・名前・外注か院内か・行が指す版の請求用コードが送った値と同じ（Orders の取り込みの確かめの口に足す）。見えない版は `reference.missing`、違えば `billing_link.lab_item_mismatch`。
  - `submission_nutrition_item`：記録が見え、種類が `nutrition_guidance`、**記録の患者・受付が送信の患者・受付と同じ**、版が記録の版で番号が同じ、`guidedAt`・時間・形・依頼・書き手が版・記録の行の事実と同じ（Records の取り込みの確かめの口に足す）。見えない記録・版（別の医療機関のものを含む）は `reference.missing`、違えば `billing_link.nutrition_item_mismatch`。
  - 件数と明細の行の数、`item_no` の範囲・重なり、一意（同じ版の行・同じ記録の2行目は `value.duplicate`）は、元の入口と同じに確かめる。
  - `manual_resolution` の `labOrderVersions`・`nutritionRecordVersions`（病名の `diseaseVersions` の確かめと同じ形。`tenant-export.md` 16.5 と、その試験の細工 (q5)・(p5)）：各版が見えること（見えない版は、別の医療機関の版を含めて `reference.missing`）。`labOrderVersions` の各版は、指示の患者・受付が「直した」の行の受付（とその患者）と同じで、検査の日が「当日」の指示の版であること。`nutritionRecordVersions` の各版は、種類が `nutrition_guidance` の記録の版で、記録の患者・受付が行の受付（とその患者）と同じであること。違えば `billing_link.lab_item_mismatch`・`billing_link.nutrition_item_mismatch`。写しの重なりは `value.duplicate`。写しは 12.7 の3 で今の集まりと比べるので、別の患者の版や今の集まりに合わせた細工が入ると、印が出続けるか、送った後の取消を見落とす（HZ-111）。
- 取り込みに「時刻の前後」の規則を足さない（送信の時刻と記録・指示の確定の時刻を比べない。lessons）。

### 12.11 監査とログ

- 監査の行は変えない（中身・件数の列を持たない。REQ-704 の2。`billing_link.medical_data_submitted` は今のとおり患者と送信の ID だけ）。検査・栄養指導の件数は送信の行の列（12.4）が持つ。
- ログに、検査の名前・請求用コード・栄養指導の時間・形・記録の ID を出さない（今の明細と同じ。MD-15 を広げる）。

### 12.12 失敗したとき

| 場面 | 扱い |
| --- | --- |
| 当日の検査の行が古い版（請求用コードなし）を指す | 409 `lab-claim-code-missing`（当たった行をすべて返す）。何も書かない。案内は、医事職員がこの受付の中途データをすべてレセコンで入れる道だけにする（ほかの止まる理由が片付いてから。`billing-link-m3-ui.md` 14.4）。**医師に指示の取消と出し直しを頼む案内はしない**：「診察終了」以後の受付には検査の指示を作れず（409 `encounter-examination-finished`）、来院を送った受付は「診察中」に戻せない（409 `revert-blocked-by-billing`）ので、取消だけができて出し直せず、検査の抜けた中途データが送れるようになる（HZ-168・HZ-171。PR #1020 の臨床安全 S1）。検体を外注へ出した後の取消は、検査会社が古い指示の ID で返す結果が結び付かず、宙に浮く害もある（`lab-results-import.md` 5.4） |
| 栄養指導の記録を書いている途中（下書き・訂正の下書き） | 409 `open-nutrition-record-drafts`（件数と書き手）。管理栄養士が確定か破棄をしてから送る |
| 書き手の管理栄養士が不在で、下書きが残る | 送れない（処方の訂正の下書きと同じ。HZ-531 の型）。12.17 の3 |
| 当たる受付で「次回の受診時」の検査を採った | 送らない。下見に `labsNotSent` で示し、医事職員がレセコンで入れる（ADR-0058 の決定1） |
| 当日の検査を採らずに患者が帰った | 送る（確定した当日の指示を実施と読む【推測】）。医師が指示を取消すと「送った後に変わった」の印が付き、削除と新しい世代で直す。ただし取消せるのは指示を書いた医師だけ（指示メモ 6.4 の3）で、採っていないと知るのは看護師・医事職員である。その医師が不在のときは、レセコンで直して「レセコンで直した」を記録する道しかなく、ZERO には結果の来ない当日の指示が「指示済み」のまま残る（残る危険。12.14 の (a)。採らずに帰った当日の指示を見つける抽出は M5-08 の範囲で、今はない） |
| 送った後に栄養指導の記録が確定・訂正・取消された | 印（`nutrition`）。削除と新しい世代で送り直す。会計確定の後は「レセコンで直した」を記録する（BL-5 12.5） |
| 依頼はあるが、記録の前に送る | 送れる（止めない）。下見に `nutritionRequestsAwaitingRecord` を示す。後で記録が確定すると印が付く |
| 医師の確定と同時に送る設定（BL-8）で、栄養指導の前に送られた | 指導の記録の確定で印が付き、削除と送り直しが要る。既定はこの設定を使わない（12.17 の4） |
| 栄養指導だけの受付（医師の記録がない） | 409 `no-finalized-record`（今のまま。12.3 の9） |
| 返った指示・記録の患者・受付が送る受付と違う | 500（送らず、何も書かない。起きないはずの不整合） |
| 部品が栄養指導・検査の明細を表せない | `Rejected(item-not-representable)`（拒否）。レセコンで直接入れるか、M4 で表し方を決める |

### 12.13 どう確かめるか

#### 12.13.1 受入テスト（qa が実装より先に書く元。実 DB。名前に `LN-xx` と受入条件を入れる）

**重要な受入条件**（実装前の確かめで、受入テストに入っているかを見てほしいもの）：LN-01（当日だけを送り、「次回の受診時」を送らない）、LN-04（確定した栄養指導の記録だけを送り、中身・算定の項目を持たない）、LN-06（送った後の取消・訂正・新しい確定で印が出る、時計に頼らない）、LN-07（送り直しが取消・訂正を反映する）、LN-13（順番を変えても成り立つ）、LN-15（別の患者・別の医療機関の指示・記録が混ざらない）。

完了の定義の失敗の場合との対応：権限なし → LN-10。別の患者・別の医療機関 → LN-15（取り込みの細工は LN-12）。二重送信・途中で止まる → LN-16（同じ鍵の送り直し・同時の2つの送信は既存の `Issue430SendTests` の `MD12_the_same_idempotency_key_returns_the_current_state_and_a_different_key_is_409_already_submitted`・`MD12_two_sends_at_the_same_time_with_different_keys_make_one_submission_and_one_received_and_the_other_is_409` の守りを使い、検査・栄養指導の明細が二重にならないことを足す）。入力の誤り → LN-03・LN-05・LN-09。通信の途絶 → 既存の BL-4 の「不明」と照会（MD-07 など）をそのまま使う（中身の比べは 6.1 の残る見落としのまま。該当なしとしない）。

| 番号 | 確かめること |
| --- | --- |
| LN-01 | 当日の確定した検査の指示が、行が指す版の請求用コード・名前・外注か院内かのまま明細になり、模擬の相手に同じ値で届く。**「次回の受診時」「日付」の指示は、指示を出した受付で送られない**（CASE-01 の D0 の形）。下書き・破棄・取消した指示は送られない。検査だけの受付（処方・病名なし）も送れる（`medical-data-empty` にならない）。送った明細の版の集まり＝送った時点の `CurrentSameDayVersions`（不変条件） |
| LN-02 | 前の受付で出た「次回の受診時」の指示が当たる受付では、その検査は送られず、下見の `labsNotSent` に出る。結果が結び付いた指示は出ない。当たる受付を取り消しても、送った明細は変わらない |
| LN-03 | 請求用コードのない版を指す当日の行を含む受付は 409 `lab-claim-code-missing` で、すべての当たった行が返り、台帳にも模擬の相手にも何も残らない。処方の `dose-not-convertible` と同時に当たると、先に処方の 409 が返り、やはり何も書かない（12.6 の確かめの順） |
| LN-04 | 確定して取消していない栄養指導の記録の今の版が、指導の日時・時間・形・依頼の有無・書き手のまま明細になり、模擬の相手に届く。**明細・下見・模擬の相手のどこにも記録の4欄と算定の項目がない**。依頼のない記録も `nutrition_request_id` NULL で送られる。依頼だけ（記録なし）の受付では栄養指導は送られず、下見に `nutritionRequestsAwaitingRecord` が出る。取消した記録・訂正前の版は送られない。同じ受付の医師の記録（確定した SOAP）は栄養指導の明細・下見・`CurrentVersions` に混ざらない（種類で分ける読み。HZ-519）。送った明細の版の集まり＝送った時点の `CurrentVersions`（不変条件） |
| LN-05 | 栄養指導の記録の下書き（版1）・訂正の下書きがある受付は 409 `open-nutrition-record-drafts`（件数と書き手。中身・記録の ID なし）で何も書かない。破棄・確定の後は送れる。検査の指示・依頼の下書きは 409 `open-order-drafts` |
| LN-06 | 印：送った後に、当日の指示の取消、栄養指導の記録の新しい確定・訂正・取消をそれぞれ行うと `parts` に `lab_orders`・`nutrition` が出る。「次回の受診時」の指示の確定・取消、栄養指導の依頼の確定・受け付けでは出ない。**時計の見落とし**：取消・確定のトランザクションを送信のトランザクション1より先に始め、送信のコミットの後にコミットしても印が出る（時刻で比べる変異で落ちる）。来院だけを送った受付では出ない。この節より前の中途データの行（件数 NULL）では、当日の指示・栄養指導があっても出ない |
| LN-07 | 送り直し：中身が変わった後の同じ世代の送り直しは 409 `source-changed-since-submission` で模擬に届かない。削除 → 新しい世代で、取消した指示・記録が入らず、訂正した版・新しい記録が入る。当日の指示をすべて取消し、栄養指導の記録をすべて取消し、ほかの明細もない受付は「送り直すものなし」で削除を受け、削除の後は送り直しが要らない（12.8。判定から検査・栄養指導を外す変異で落ちる）。**削除の前提**（12.8）：(1) 検査か栄養指導だけの中途データ（処方・病名なし）を送った後に栄養指導の記録を訂正した受付で、削除が受けられ（409 `no-prescriptions-to-resend` にならない）、新しい世代で訂正した版が送られる。(2) 処方と栄養指導を送った後に処方を全部取消した受付で、削除が受けられ、削除の後の `resendRequired` が真で、新しい世代に栄養指導だけが入る（前提を広げない変異で落ちる） |
| LN-08 | 「レセコンで直した」：記録すると検査・栄養指導の部分の印も消え、さらに変われば戻る。写しが NULL の古い記録は M の明細と比べる。M の件数が NULL（古い）で、その後の「直した」の記録が写しを持つときは、その写しと比べる（12.7 の3 の順。写しの後の当日の指示の取消で印が出る） |
| LN-09 | DB：明細の表の CHECK（NULL を当てた行を含む。`send_trigger`・形・時間の範囲・書式・`item_no` の範囲）、来院の送信を指す明細、`ck_submission_medical_data_items` の置き換え（検査だけ・栄養指導だけの行は通り、全部0の行は拒む）、件数の2列の片方だけが NULL の行は拒む（両方 NULL の行は DB では通る。12.4）、`manual_resolution` の写しの CHECK を所有者の接続で確かめる。`zero_app` は明細の表に UPDATE・DELETE できない。アプリが書いた新しい中途データの行（処方だけ・検査だけ・栄養指導だけ・来院の後の新しい世代）は、件数の2列がどれも非NULL（0 を含む） |
| LN-10 | 権限と見せる範囲：`billing.operate` のない職員は送信が 403、`billing.operate.view` のない職員は下見が 403。医事職員の下見に栄養指導の中身が出ない。ログ・監査に検査の名前・請求用コード・栄養指導の時間・形・記録の ID が出ない（ログの捕まえ） |
| LN-11 | 組C の C15（広げたもの）・C18 |
| LN-12 | 書き出し・取り込みの往復で明細・件数・写しが戻る。#543 の前の形の中途データの行（件数 NULL。試験の準備で所有者の接続から作る）がある医療機関も、書き出しが `billing_link.legacy_submission_present` にならず、往復で件数 NULL のまま戻り、その受付では検査・栄養指導の部分を比べない。細工（どれも何も書かずに拒む。病名の (q1)〜(q5)・(p4)・(p5) と同じ形）：明細と「直した」の写し（`labOrderVersions`・`nutritionRecordVersions`）のそれぞれで、同じ医療機関の別の患者の版にした・同じ患者の別の受付の版にした（`billing_link.lab_item_mismatch`・`billing_link.nutrition_item_mismatch`）、別の医療機関の版にした（`reference.missing`。その医療機関の台帳が変わらない）。明細の値（検査の符号・請求用コード・時間・形）だけを書き換えた・「次回の受診時」の指示の版にした（mismatch）。件数 NULL の行に明細の行を足した（mismatch）。確かめを外す変異と、行単位のセキュリティの外で引く変異で落ちる |
| LN-13 | 順番の試験（`design-and-verification.md` 3.5。種を固定）：当日の指示の確定・取消、「次回の受診時」の指示の確定、栄養指導の記録の確定・訂正・取消、送信、削除、新しい世代、「直した」を乱数で並べた列を流し、操作ごとに「印の `lab_orders`・`nutrition` が出る ⇔ 基準の写しと今の集まりが違う」「最大の世代の明細の版の集まり＝その世代を送った時点の集まり」「『次回の受診時』の指示が明細に入らない」を確かめる。落ちたら種と操作の列を出す |
| LN-14 | 栄養指導だけの受付（医師の記録なし）は今のまま 409 `no-finalized-record`。管理栄養士の確定で受付が進まない（栄養記録メモ NG-12 が通り続ける） |
| LN-15 | 別の患者・別の医療機関：同じ日に、同じ読み・同じ生年月日の別の患者 P2 の受付に、当日の検査の指示、前回の受付の「次回の受診時」の指示（P2 にも当たる受付がある）、確定した栄養指導の記録とその下書き、記録のない栄養指導の依頼を置く。P1 の送信の明細・下見（`labs`・`nutrition`・`labsNotSent`・`nutritionRequestsAwaitingRecord`）・409 `open-nutrition-record-drafts` の件数と書き手・模擬の相手に、P2 のものが1つも出ない。P2 の指示の取消・記録の訂正で、受付一覧のまとめ読み（`…ManyAsync`）で P1 の受付に印が出ず、P2 の受付だけに出る。別の医療機関の同じ形のデータも出ない。`DueFromEarlier` が別の患者の指示を返すように差し替えた口では、送信・下見が 500 で何も書かない（12.5 の照らし） |
| LN-16 | 二重送信・途中で止まる：同じ鍵の送り直しは今の状態を返し、検査・栄養指導の明細の行が増えない。違う鍵の同時の2つの送信は送信1件・明細1組。明細の書き込み（検査か栄養指導）を試験の差し込みで失敗させると、送信の行・処方・病名・検査・栄養指導の明細・監査・受付の遷移のどれも残らず、模擬の相手に届かない（LN-03 の形） |

壊して確かめる（3.5 の最後の項。主な防御を作るので行う）：(1) 手順8 で `SameDay` の絞りを外して確定した指示をすべて明細にする → LN-01 が落ちる、(2) 印の比べを送信の時刻と最後の変更の時刻の比べにする → LN-06 の時計の見落としが落ちる、(3) 明細に記録の4欄の写しを足す → LN-04 が落ちる、(4) `DueFromEarlier`・`SameDay`・栄養指導の読みの照会から患者（または受付）の絞りを外す → LN-15 が落ちる（LN-02 だけでは落ちない形を含める）、(5) 削除の前提（12.8）を処方・病名だけに戻す → LN-07 の削除の前提の2つが落ちる。壊した箇所と落ちた試験を実装の PR の「確かめたこと」に書く。

#### 12.13.2 実装の後に動かして確かめること

- `scripts/dev-app.sh` で CASE-01 を通す：処方・当日の検査の指示（HbA1c）・「次回の受診時」の検査の指示・栄養指導の依頼を確定 → 管理栄養士が依頼を受け付け、記録（30分・個別）を確定 → 下見で、送る検査が当日の1件だけ、「次回の受診時」の指示が出ないこと、栄養指導が時間・形だけで中身が出ないことを見る → 送信 → 受理。`scripts/dev-app.sh psql` で明細の行を見る（R9）。
- 送った後に、栄養指導の記録を訂正し、受付一覧と画面B に印（`nutrition`）が出ること、削除 → 新しい世代で訂正した版が送られ印が消えることを見る。当日の指示を取消して同じことを見る。
- D+28 に当たる受付を作り、下見の `labsNotSent` に D0 の「次回の受診時」の検査が出ることを見る。

### 12.14 危険事象の一覧への書き足し（#543 の実装の PR で analyst に頼む）

- HZ-111：検査・栄養指導の部分を、送った明細の版の集まりと今の集まりの比べで印にする（12.7）。試験 LN-06・LN-07・LN-13。「まだ確かめていないこと」に、「次回の受診時」の検査が当たる受付で送られないこと（REQ-411 まで）を足す。最初の「対策」に残る「送信の `requested_at` と最後の確定・訂正・取消の時刻を比べた印」の書きぶりは、#431 の対策（版の集まりの比べ、時計に頼らない）と食い違うので一緒に直す（main に前からある問題。臨床安全のレビュー）。
- HZ-106（別の患者の会計）：検査・栄養指導の部分の対策として、受付ごとの読みとまとめ読みで返った患者・受付を照らして違えば 500（12.5。`DueFromEarlier` は患者を照らす）と、試験 LN-15・取り込みの細工 LN-12 を足す。
- HZ-519：`INutritionRecordFacts` の新しい2つの読みを、栄養記録メモ 4.3 の種類で分ける場所の表の行として当てる（LN-04）。
- 新しい危険事象の案（番号は analyst が決める）：
  - (a) 実施していない検査を請求する：「次回の受診時」の指示を指示の受付で送る、当たる受付の読みで別の用件の受診に送る。対策：当日の指示だけを送る（ADR-0058 の決定1、LN-01・LN-02）。残る危険：当日の指示で採らずに帰った患者（印と医師の取消で直す）。取消せるのは指示を書いた医師だけで、採っていないと知る看護師・医事職員は取消せない。医師が不在ならレセコンで直して「直した」を記録するしかなく、ZERO には結果の来ない当日の指示が「指示済み」のまま残り、それを見つける抽出はない（M5-08 は「次回の受診時」だけが対象。12.12）。
  - (b) 採った検査が会計に届かない（送り漏れ）：「次回の受診時」の検査は ZERO から送らない。対策：下見の `labsNotSent`（LN-02）。REQ-411 で閉じる。
  - (c) ソフトが栄養指導の算定の項目を選ぶ、または記録の中身が医事職員・レセコン・ログに出る。対策：明細に算定の項目・中身の列を持たない（12.4、LN-04・LN-10）、部品は表せなければ拒む（12.9）。
  - (d) 指導の前に送り、指導の記録が会計に届かない。対策：下書きで止める（LN-05）、記録の確定で印（LN-06）、下見の `nutritionRequestsAwaitingRecord`。
  - (e) 古い検査マスタの版を指す指示の請求用コードが欠け、送れない。対策：409 で止め、別の版の値で送らない（12.4、LN-03）。

### 12.15 実装の PR で足す項目（PR 本文の受入条件との対応の表に1行ずつ並べる。lessons）

| 項目 | 置き場 |
| --- | --- |
| `orders.lab_test.claim_code` の移行と、架空の検査マスタの新しい版 `zero-fictional-lab-master-2026.12.2.json`（目録 `OrderMasterCatalog` に足す）。開発の種まき（`OrdersModule.DevelopmentLabMasterResource`）は 2026.12.2 を今の版にする（2026.12.1 のままだと、開発のアプリで出した当日の検査の指示がすべて請求用コードのない行を指し、12.13.2 の通しが 409 `lab-claim-code-missing` で止まる。PR #939 のコードレビュー M1） | Orders |
| `IEncounterLabOrdersForBilling`（`ListAsync`・`GetFactsManyAsync`） | Orders |
| `INutritionRecordFacts` の `ListForBillingAsync`・`GetEncounterFactsManyAsync` | Records |
| `submission` の2列と2列をそろえる CHECK、`ck_submission_medical_data_items` の作り直し（NOT VALID の CHECK には足さない。12.4）、`submission_lab_item`・`submission_nutrition_item`、`manual_resolution` の2列 | BillingLink の移行 |
| 関門のファイル（`DatabasePrivilegeRules.cs`）に2つの表の性格、`AppendOnlyTables`・`IsolatedTables` | 関門（`gate-change-approved`） |
| 手順8・9・10、下見の4項目、返った患者・受付の照らし（`DueFromEarlier` は患者）、印の2つの部分、「送り直すものなし」、削除を受ける前提の広げ（12.8）と 409 の案内の文、「直した」の写し | BillingLink |
| `IEncounterLabOrdersForBilling.DueFromEarlier` の患者の絞りと `PatientId`・`OrderEncounterId` | Orders |
| REQ-701 の表に、医事職員が下見で見る検査・栄養指導の範囲（12.6 の最後の項目） | `docs/requirements/common.md`（`PermissionTable` と照らす） |
| 栄養記録メモ 4.3 の種類で分ける場所の表に、`ListForBillingAsync`・`GetEncounterFactsManyAsync` の行 | `nutrition-records.md` |
| 情報資産の一覧に、新しい2つの表と `submission`・`manual_resolution` の列 | `docs/operations/information-assets.md` |
| `billing-link-m3.md` 12.4 の削除の前提の文（処方・病名 → 処方・病名・検査・栄養指導） | `billing-link-m3.md` |
| 部品の口の2つの明細、模擬の相手の記憶・C15 の広げ・C18 | BillingLink・`Zero.ReceiptSystem.Mock` |
| 書き出し・取り込み（形の版、2つのファイル、項目、確かめの口と規則の符号） | `tenant-export.md` の版の一覧と節、BillingLink・Orders・Records |
| 危険事象（12.14） | `hazards.md`（analyst） |
| 栄養記録メモ 4.3 の表の `IEncounterRecordFacts` の行と 13節の会計連携の行、指示メモ 12節の会計連携の行、`billing-link-m3.md` 12.3 は、この設計メモの PR でこの節を指す形に直した。実装で決め方を変えたら同じ PR で直す | 各設計メモ |
| 画面（12.16） | `billing-link-m3-ui.md`（ux-designer） |

### 12.16 画面

（#543 で書いた：`billing-link-m3-ui.md` 14節。API に足すことの頼みは同 14.10 で、1 は 6.1a、2 は 6.1 の `usageName`・`unitLabel` として入れた。3 は #1022。）

画面設計担当（`ux-designer`）が `billing-link-m3-ui.md` に節を足す：下見の検査・栄養指導の並べ方、「送らない検査（前の受付の指示）」と「記録がまだない栄養指導の依頼」の示し方（送信を止めない知らせとして）、`open-nutrition-record-drafts`・`lab-claim-code-missing` の 409 の示し方、印の部分 `lab_orders`・`nutrition` の文言、`partialRegistered` の `drugs` の文言（12.9）。約束に当たる点：下見の応答の `patientId`・`encounterId` を開いている受付と照らす（#224 の共通の仕組み。6.1 のまま）。栄養指導の記録の中身を医事職員の画面に出さない。

### 12.17 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 「次回の受診時」「日付」の検査の送り方 | 送らない（下見で示す）。REQ-411（検体の採取の記録）のチケットで、送るきっかけ `specimen_collected` を足し、採取した受付で送る。当日の指示も採取に揃えるかを、そのときに ADR-0058 を見直して決める。切り替えの時に、それまで `labsNotSent` を見て医事職員がレセコンに手で入れた検査を、ZERO からも送って二重にしない扱い（切り替えの前に採取した分は送らない、など）も決める |
| 2 | 栄養指導だけの受付（医師の記録がない） | 送らない（`no-finalized-record`）。REQ-107 の3（「栄養指導中」）のチケットで、受付の進め方と送る条件（`finalized_record_count` の CHECK を含む）を決める（栄養記録メモ 14節の5） |
| 3 | 栄養指導の記録の下書きが置き去りにされ、送れない | 書き手が確定か破棄をする（HZ-531 の型）。書き手以外に破棄を広げるかは、`record-corrections.md` 15節の3 の見直す条件に足す |
| 4 | 医師の確定と同時に送る設定（BL-8）と同じ日の栄養指導 | 指導の前に送られ、記録の確定で印が付く。困るなら、BL-8 の待つ条件（「この受付の依頼で記録のないものがある間は待つ」）を足すチケットにする |
| 5 | 栄養指導を ORCA でどう表すか（コメントの項目か、算定の項目が要るか）【要確認】 | M4 の ORCA の部品で WebORCA に当てて決める。算定の項目が要ると分かったら、医療機関の設定で持つ案を ADR-0006 に照らして決め直す（ADR-0058 の見直す条件）。→ 仮の形は `docs/specs/orca-adapter.md` 8.2 |
| 6 | 検査の外注・院内を ORCA でどう表すか【要確認】 | 明細に持って送る。M4 で表し方を決める（表せなければ `item-not-representable`）。→ `docs/specs/orca-adapter.md` 8.2（相手に項目がないので、伝わらないと下見に出す） |
| 7 | 検査の指示の訂正（版2）を足したときの「送り直すものなし」 | 今は訂正がない。訂正を足すチケットで、当日でなくなった版と、訂正の後に取消した指示の古い版を、`CancelledSameDayVersions`（すべての確定版）と 12.8 の判定に足す（12.7 の7。指示メモ 15節の未決に申し送る） |
