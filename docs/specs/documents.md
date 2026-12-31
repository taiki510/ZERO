# 文書の作成と出力：療養計画書・紹介状（構造・データ・API）

- チケット：#550（M3-20b、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- 版：v0.8（2026-12-26。E1（記録の版の印刷の窓と、結び付けの取消の知らせの画面）で決めたことを足した。一覧は25節）。前の版は v0.7（2026-12-26。D（記録の版の印刷）の実装で決めたこと。24節）、v0.6（2026-12-26。D の受入テストの前に決めたこと。23節）、v0.5（2026-12-25。C の受入テストの前に決めたこと。22節）、v0.4（2026-12-24。v0.4 は画面の節（20節）を足し、その前提になる約束を 1〜18節に入れた。v0.2 は PR #1151 の臨床安全・コード・セキュリティのレビューの直し、v0.3 は `hazards.md` を書いて見つかった抜けの直し。変えた所は19節）
- ADR：ADR-0063（この設計メモで決めた、モジュールの置き方、様式の版、値の持ち方、印刷と交付）。従うもの：ADR-0002・0016（境界）、ADR-0024（下書きと版）、ADR-0037（取消・破棄）、ADR-0050（検査結果の確認）、ADR-0052（引用）、ADR-0056（印刷）、ADR-0023（ロックの順）、ADR-0014（設定）、ADR-0012（監査）、ADR-0028（書き出し）、ADR-0007（医療機器プログラム）
- 要求：`docs/requirements/clinical-record.md` の REQ-330〜333、REQ-324 の3・5、`common.md` の REQ-701 の表、`representative-cases.md` の CASE-01-v2（R14〜R16・S5・S6）、`m3-m5-remaining-scope.md` の M3-20 と3節の共通の受入条件
- 頼る設計：`record-quotations.md`（引用の形。以下「引用メモ」）、`prescription-slips.md`（印刷と交付。「処方箋メモ」）、`record-corrections.md`（版）、`lab-results-review.md`（確認。「確認メモ」）、`tenant-export.md`（「書き出し」）
- 画面と操作の流れは20節（画面設計担当 `ux-designer`）。画面のために変えた約束は 20.15 の表から、直した節へたどれる
- 出てくる患者・職員・値は、すべて架空である

## 1. 目的と利用場面

CASE-01-v2：医師Aが P1 の再診の中（診察室の PC、患者の前、SOAP と同じ診察）で、前回（D-112）の療養計画書を見ながら今回の下書きを作る。前回の目標を写し、今日の予診の体重・血圧と、確認済みの HbA1c を差し込み、BMI を手で入れ、確定する。会計の窓口で、医事職員Aが処方箋と一緒に印刷して渡し、交付を記録する。同じ読みの別の患者 P1' の値・目標は、候補に出ず、送っても拒まれる。

ほかに、医師が紹介状を作って印刷する場面（REQ-330）と、開示の求めに応じて記録の版を印刷する場面（REQ-324 の3・5）がある。

作るもの：様式の管理、文書の下書き・確定・訂正・取消・破棄、差し込みと前回の写し、印刷、交付の記録、見直しの時期の目安、記録の版の印刷、書き出し・取り込み。

作らないもの：

- 値の計算（BMI など）、目標との比較の印、目標や指導の内容の提案（REQ-331 の7・9）。
- 代行入力の下書き（REQ-307 のチケットで足す。14節の1）。
- 受付のない文書（受付なしの記録 REQ-301 の3 がまだない。14節の2）。
- PDF のファイルをサーバーで作ること、電子署名、電子カルテ情報共有サービスでの送受信。
- 交付の記録を会計連携に入れること（REQ-332 の8）。

## 2. 要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-330 の1（様式は医療機関ごと） | 5.2、6.1 |
| REQ-330 の2（最新の確定版だけを引用。サーバーでも拒む） | 6.3、6.4、6.5 |
| REQ-330 の3（下書き → 確定、医師だけ、訂正は新しい版） | 5.3・5.5、6.5・6.6、8節 |
| REQ-330 の4（版番号・出力日時・印刷した職員） | 5.6、6.8 |
| REQ-330 の5（引用した時点の値が残る。訂正・取消の印。確かめないと確定できない） | 5.4、6.5、6.7 |
| REQ-331 の2・11（欄の種類、氏名・生年月日は外せない） | 5.2、6.1、6.8 |
| REQ-331 の3〜6（候補、未確認は差し込めない、患者の照合、単位・桁・手で直した） | 6.3・6.4 |
| REQ-331 の7・9 | 欄・応答に、計算値・比較・提案の項目を持たない（12節） |
| REQ-331 の8（前回の写し） | 6.4 の写し |
| REQ-331 の10（確定は医師だけ） | 8節。代行入力は14節の1 |
| REQ-331 の12（出所の変化の印、結び付けの取消の知らせ） | 6.7。渡す直前の確かめは 6.8 |
| REQ-332 の1〜7 | 5.6、6.9、6.10、9節（7 の「文書の識別子」は、監査の対象を文書にして満たす） |
| REQ-333 の1〜4 | 6.10 |
| REQ-324 の3・5（記録の版の印刷） | 7.4 |
| CASE-01-R14〜R16・S5・S6 | 13.1 の DOC-24・DOC-25 |

## 3. 比べた案

置き場所・様式・値・印刷と交付の4つは ADR-0063 に書いた。ここには残りを書く。

### 3.1 出所が変わった差し込みがある下書きの確定

| 案 | 採否 |
| --- | --- |
| A. 差し込み直すか外すまで、確定を 409 で止める | **採る**。REQ-330 の5「印を確かめないと確定できない」より強い。引用メモ 6.3 と同じ動きで、医師が覚えることが増えない |
| B. 「確かめた」の印を付ければ古い値のまま確定できる | 採らない。訂正・取消された値を患者に渡す理由がない。結び付けの取消は別の患者の値だったことを意味する |

ただし次の2つは、値そのものが無効になったとは限らないので、**医師の確かめの印**で通す（6.5 の手順6、5.7）：前回から写した文の写した元が訂正・取消された、差し込んだ検査結果の報告に取り込めていない訂正がある（`blockedCorrection`。確認メモ 6.10）。この2つを「知らせ」と呼ぶ。

### 3.2 検査結果が「確認済み」かの単位

報告の確認の状態（確認メモ 5.4 の `ReviewState`）が `reviewed` のときだけ、その報告の値を差し込める。値ごとに見る案は、同じ報告の別の項目が訂正されて未確認に戻っている間も差し込めてしまう。検査結果への対応を閉じる条件（ADR-0057 の決定4）と同じ単位にそろえた。

### 3.3 ページの割り方

| 案 | 採否 |
| --- | --- |
| A. サーバーが行に割り、ページに詰める。各ページは頭（患者の氏名・生年月日）と足（版・出力日時・N枚中M枚目）を持つ | **採る**。どのページにも患者の識別があることを、ブラウザなしの試験で確かめられる。処方箋メモ 6.7 と同じ考え |
| B. ブラウザに流し込み、表の見出しの繰り返しで頭を出す | 採らない。頭が繰り返されることがブラウザの動きに頼り、枚数を刷れるかも一次資料で確かめていない |

字の幅の数え方（`PrescriptionSlipComposer` の `HalfWidths`・`Rows`）は Kernel に移して両方で使う。半角の字の幅は紙ごとに渡す（処方箋は今の 0.5 のまま。文書は折り返さずに刷るので、実際の幅より広く数える。20.11）。1行の字の数・1ページの行の数は Documents の定数（A4。値は画面設計担当が撮って測る。16節）。

### 3.4 訂正中の印刷・交付

訂正の下書きがある文書の印刷・交付は 409 `correction-in-progress` で止める（処方箋メモ 3.8 と同じ）。医師が誤りに気づいて直している紙を渡さないため。破棄すれば元の版を刷れる。

### 3.5 確定した後に出所が変わった文書を渡すとき

| 案 | 採否 |
| --- | --- |
| A. 出所が訂正・取消・結び付けの取消なら、渡すための印刷と交付を 409 で止め、医師の訂正か取消に回す。知らせ（3.1）は、医師が確かめた印があれば通す | **採る**。確定で通さない値を、渡す直前に通す理由がない。窓口の職員は値の良し悪しを判断できない |
| B. 結び付けの取消だけを止め、訂正・取消は窓口の確かめで通す | 採らない。予診・病名の取消にも、別の患者の値だった場合がある |
| C. 印を出すだけで止めない | 採らない。別の患者の値だと分かっている紙が渡る |

代償：病名の転帰・主病の更新（誤りの直しではない）でも `superseded` になり、確定した紹介状を後から刷り直すには訂正の版が要る。前に渡した中身の控えが要るだけなら、医師が写し（`copy`）を刷る。【推測】

### 3.6 訂正の下書きのやり直し

記録（ADR-0037 の決定2）と同じく、破棄を追記だけの別の表に置き、次の試みが前の試みの**破棄の行**を外部キーで指す。処方のように下書きの行に破棄の列を持って部分の一意の索引で守る案は、破棄の理由と職員が UPDATE のある表に残るので採らない。

## 4. モジュールと責任

| モジュール | 受け持つこと |
| --- | --- |
| **Documents（新）** | 5節の表、6節の規則、7.1〜7.3 の API、書き出しの部分 |
| Records | 予診の値の公開の読み `IQuotablePreinterviewValues` と、測定の項目の公開の読み `IMeasurementItemCatalog` を足す。記録の版の印刷（7.4） |
| Orders | `QuotableLabValue` に検査会社の参照 `SourceId`（`LabSourceRef`）を、値の状態に取り込めていない訂正の ID を足す。病名・処方の公開の読み `IQuotableOrders`、検査会社ごとの項目の一覧 `ILabItemCatalog` を足す。結び付けの取消の知らせに文書を添える（口 `ILabResultDocumentUses` を定める） |
| Reception | 受付の取消・残りの一覧の種類に `document` を足す。受付の ID の集まりから要約をまとめて読む口を `IEncounterDirectory` に足す（患者の一覧で、文書ごとの受付を1件ずつ読まないため。今日の受付は、既にある `ListOfPatientsOnDateAsync` で読める） |
| Patients | 基本情報の版の行の ID から、患者・版の番号・氏名・生年月日を引く読みを `IPatientIdentityMatching` に足す（6.8 の氏名と生年月日の確かめ。今は患者番号・患者 ID・版の番号からしか引けない） |
| Access | 操作 `document.write`・`document.print`・`record.version.print` |
| Audit | 操作と対象の種類（9節） |
| Kernel | 字の幅の数え方と、行をページに詰めて頭と足を付ける部品（3.3。文書と記録の版の印刷の両方が使う。業務の型を持たない） |
| 宿主 | モジュールの登録、`DatabaseRoleGuard` の追記だけの表の一覧、書き出しの順 |

足す公開の口：

| 口 | 定める → 実装する | 中身 |
| --- | --- | --- |
| `IQuotablePreinterviewValues` | Records → Records | 今の `PreinterviewReader` の2つの読み（その患者の今の値の一覧、ID ごとの今の状態）を公開の型で出す。測定値の ID・予診の版の ID・項目の ID・名前・標準の種類・値の文字・単位・測った日時・記録した職員・受付。一覧は、上限で切ったか（`Truncated`）を返す。規則は書き写さず、同じ読みを通す |
| `IMeasurementItemCatalog` | Records → Records | その医療機関の測定の項目（ID・名前・標準の種類・単位・桁・使っているか）。様式の欄の対応を照らす（6.1）。患者の情報を持たない |
| `IRecordVersionLabUses`（D で足す） | Records → Records | Orders が、結び付けの取消の知らせのために読む（7.4.4）。(1) 報告と患者を渡すと、その値を引用した**記録の版**と、その版を刷った目的・日を返す（取り消した報告と、同じ患者に残っている報告の両方で使う）。(2) ある職員が記録の版を刷ったときに生きていた結び付けと、その患者。値は返さない。Orders は Records を参照できるので、Documents のように実装を逆向きに置かなくてよい |
| `IQuotableLabValues`（既にある） | Records → Orders | 一覧（`Truncated` は既にある）と状態。`SourceId` と、取り込めていない訂正の ID（`BlockedRejectionId`。5.7 の決め方。確かめた後に届いた別の訂正を見分けるため）を足す。C で、結び付けが生きている値の状態（`Current`・`Superseded`）に「今の結び付けで確認した医師がいるか」（真偽。決め方は 6.8 の表の7の下）を足す。型は Records（`QuotedLabValueState`）、答えは Orders が確認の行（確認メモ 5.4）から決め、Documents は確認の表を知らない。D で、同じ所に「同じ検体かもしれない別の報告の取消があるか」（真偽 `SameSpecimenUnlinkExists`。7.4.2）を足す |
| `IQuotableOrders` | Orders → Orders | `ListCurrentDiseasesAsync(患者)`・`ListCurrentPrescriptionsAsync(患者, 上限)`：確定していて取消していない、今の版だけ。`GetStatesAsync(患者, 版の ID の集まり)`：`current`・`superseded`（今の版の ID と版の番号。病名は、指した版より後に**訂正**（`change_kind` が `corrected`）の版があるか `correctedSince` も。6.10 で、転帰などの更新と誤りの直しを分ける）・`cancelled`・`not-of-patient`。一覧は `Truncated` を返す。文にした写しは Orders が作る（下の「病名・処方の文」）。量の書き方の規則を Documents に写さない |
| `ILabItemCatalog` | Orders → Orders | 様式を作る画面のための、検査会社・項目の符号・名前・届いたことのある単位の一覧。患者の情報を持たない |
| `ILabResultDocumentUses` | Orders → Documents | 取り消した結び付け（ID・報告・患者・取消の時刻）の集まりから、その値を差し込んでいる**文書の版**と書きかけの下書き（6.7）。値は返さない。D で、同じ患者に残っている報告も渡せるようにする（取消の時刻なし。7.4.4） |

- どの口も、見つからない ID と別の医療機関の ID を `not-of-patient` にし、区別させない。権限の確かめは呼ぶ側。登録がなければ起動を止める。
- `AllowedReferences` に `Zero.Modules.Documents` を足す（Kernel・Audit・Tenancy・Access・Patients・Reception・Records・Orders）。循環はできない。

**病名・処方の文**（`IQuotableOrders` が作る。落とすと紹介先が誤って読むので、必ず入れるものを決める）：

| 種類 | 必ず入れるもの |
| --- | --- |
| 病名 | 表示名（修飾語つき）、**疑いなら「の疑い」**、開始日、転帰があれば転帰と転帰日 |
| 処方（1つの処方） | 処方の日（受付の診療日）、行ごとに 薬の名前、**量の名前（1日分量・1回分量・投与総量）と基準（製剤量・成分量）をつけた量**、1回量と用法、日数か回数、行の補足 |

- 処方の行は、処方箋の量の書き方（処方箋メモ 6.1・6.2）と同じ1つの関数を通す（`PrescriptionSlipComposer` の行の組み立てを Orders の中で共有する）。
- 処方箋なら刷るのを止める行（1回量が求まらない、投与総量がないなど）も、文から**落とさない**。医師が入れた形の量を、その名前と基準をつけて出し、求まらない量は「1回量：計算できない」「投与総量：記載なし」と出す。値は作らない。
- 文の材料は、確定した版の行と、その版が指すマスタの版だけにする（後から変えられる値を材料にしない）。文の作り方の版 `text_schema` を返す（5.4）。

## 5. データモデル

共通：`tenant_id` と行単位のセキュリティ（FORCE）、一意制約・外部キーは `tenant_id` を先頭に、外部キーは NO ACTION、スキーマをまたぐ外部キーは張らない、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`、`request_id` は `UNIQUE (tenant_id, 職員, request_id)`。自由記述は `patients.md` 4.3 の文字の拒否を通す。CHECK は NULL の列を当てて拒まれることを試験で確かめる。

### 5.1 表と権限

| 表（`documents.`） | 性格 | `zero_app` |
| --- | --- | --- |
| `template` | その他 | SELECT、INSERT、UPDATE（`name`・`active`・`display_order`・`revision`・更新の列） |
| `template_version`・`template_field`・`template_choice`・`template_field_lab_item` | 確定版 | SELECT、INSERT |
| `document` | 保存期間あり | SELECT、INSERT |
| `document_draft`・`draft_field`・`draft_choice`・`draft_source` | 保存期間あり | SELECT、INSERT、UPDATE（中身の列と確定の印。トリガーで守る） |
| `document_version`・`version_field`・`version_choice`・`version_source` | 確定版・保存期間あり | SELECT、INSERT |
| `draft_discard`・`document_cancellation`・`document_notice_ack` | 確定版・保存期間あり | SELECT、INSERT |
| `document_print`・`document_handover` | 確定版・保存期間あり | SELECT、INSERT |
| `handover_method` | その他 | SELECT、INSERT、UPDATE（`label`・`active`・`display_order`） |
| `setting`・`setting_change` | `orders.setting` と同じ | 同じ |

関門のファイル（`DatabasePrivilegeRules.cs`）、`DocumentsModule.AppendOnlyTables`、`information-assets.md`、`TenantExportTableCatalog.cs` の振り分けを、移行と同じ PR で足す（`gate-change-approved` が要る）。

### 5.2 様式

`template`：`id`、`kind`（`care_plan`＝療養計画書、`referral`＝紹介状・診療情報提供書、`other`。後から変えられない）、`name`（1〜60字）、`active`、`display_order`、`revision`。使っている名前は医療機関と種類の中で一意。

`template_version`：`id`、`template_id`、`version_number`（1から。前の版への外部キーで欠番を作らない）、`title`（紙の題）、`identity_field_no`・`identity_kind`、`created_at`・`created_by`、`request_id`。

- **患者の氏名・生年月日の欄を外せない**：`identity_kind` は `CHECK (identity_kind = 'patient_identity')` の非NULL の列で、`(id, identity_field_no, identity_kind)` から `template_field (version_id, field_no, kind)` へ外部キーを張る（欄を先に書くので、版を書く時点で照らせる）。`template_field` には「`patient_identity` は版に1つ」の部分の一意の索引を置く。
- 版が指されている間に欄を後から足させない：欄・選択肢・検査の項目の INSERT は、版と同じトランザクションの中だけ通す（引用メモ 5.1 の封と同じ考え。子を先に、版を後に書き、版の行が既にあれば拒む。子から版への外部キーは遅らせる）。

`template_field`：`version_id`、`field_no`（1〜80。並び）、`field_key`（様式の中で変わらない符号。版をまたいで同じ欄を指す。小文字・数字・`_`、1〜40字、版の中で一意）、`kind`、`label`（1〜60字）、`role`、`required`、値の欄の列。

| `kind` | 中身 | 要求 |
| --- | --- | --- |
| `patient_identity` | 氏名・生年月日（必ず1つ） | (a) |
| `patient_sex`・`patient_age`・`patient_number`・`patient_address` | 確定の時点の版から自動 | (a) |
| `entry_date` | 記入日 | (b) |
| `plan_round` | 初回か継続か、継続なら何回目か（`care_plan` だけ） | (b) |
| `single_choice`・`multi_choice` | 選択肢。`role = 'primary_disease'`（主病。確定した病名を横に見せる）・`'focus_area'`（重点）・`'general'` | (c)(e) |
| `value` | 1つの値 | (d) |
| `blood_pressure` | 上と下の組 | (d) |
| `text` | 文。`role`：`goal`・`behavior_goal`・`guidance`・`achievement`（達成の状況）・`general` | (e)(f) |
| `disease_list`・`prescription_list`・`lab_list`・`measurement_list` | 引用の一覧 | REQ-330 の2 |
| `physician`・`facility` | 確定した医師の氏名、医療機関の名称・所在地・電話（自動） | (g) |
| `patient_signature`・`understood_check` | 署名欄、「患者が理解したことを医師が確かめた」の印 | (h) |

- 値の欄（`value`・`blood_pressure`）の列：`unit_text`（非NULL。差し込みの単位と文字のまま比べる。予診は UCUM の符号（`mm[Hg]`）、検査は届いた文字、単位なしは空文字。紙に刷る表示は、予診の符号だけサーバーの1つの表で直し（`mmHg`）、ほかはこの文字のまま。管理者が別の表示名を付ける列は持たない。`cm` の欄を `kg` と刷らせないため）、`value_origin`（`preinterview`・`lab`・`manual`）、`measurement_item_id`（`preinterview` の `value` だけ。Records の項目）。`blood_pressure` は `value_origin` が `preinterview` か `manual`。
- `template_field_lab_item`：`lab` の欄が受ける（検査会社の ID・項目の符号）の組。1つ以上（作成の API と取り込みで確かめる）。**身長の欄に体重を、HbA1c の欄に血糖を差し込めない**のは、この対応をサーバーが照らすため。項目の符号の意味は検査会社ごとなので、符号だけでは受けない。
- `template_choice`：`field_no`、`choice_no`、`choice_key`（版をまたいで同じ選択肢を指す）、`label`。
- 目標値・範囲・計算式・既定の答え・既定の選択の列を持たない。
- 数の上限（API で止める。取り込みでは見ない）：1つの欄の選択肢は30、`lab` の欄の対応は20。

### 5.3 文書と下書き

`document`：`id`、`patient_id`、`encounter_id`（非NULL）、`kind`、`template_id`、`created_by`、`created_at`、`request_id`。`UNIQUE (tenant_id, id, patient_id)`・`(tenant_id, id, kind)`。書き換えない（患者・受付を付け替える道を作らない）。

`document_draft`：主キー `(tenant_id, document_id, version_number, attempt_number)`。ほかに `previous_attempt_number`、`patient_id`（`document` への複合の外部キー）、`template_version_id`、`author`、`base_version_id`・`base_version_number`（訂正の元。版1は NULL）、`correction_reason`、`correction_request_id`（訂正の開始の要求。版1は NULL）、`revision`、`entry_date`、`plan_round_kind`（`initial`・`continuation`）・`plan_round_number`、`created_at`、`last_saved_at`、`finalized_version_id`。

- **生きている下書き（確定も破棄もしていない下書き）は文書に1つ**（3.6。部分の一意の索引は使わない）。次の組で守る。
  - 試み2以降は、`(tenant_id, document_id, version_number, previous_attempt_number)` で前の試みの `draft_discard` の行を指す。`CHECK ((attempt_number = 1) = (previous_attempt_number IS NULL))`、`CHECK (previous_attempt_number IS NULL OR previous_attempt_number = attempt_number - 1)`。破棄していない下書きの次の試みは作れない。
  - 訂正の下書きは、`(tenant_id, base_version_id, document_id, base_version_number)` で一つ前の版を指す。`CHECK ((version_number = 1) = (base_version_id IS NULL))`、`CHECK ((base_version_id IS NULL) = (base_version_number IS NULL))`、`CHECK (base_version_number IS NULL OR base_version_number = version_number - 1)`。前の版が確定していなければ次の版の下書きを作れない。
  - 同時に始めた訂正は、同じ試みの番号になるので主キーで片方が落ちる（409）。
- 版1の下書きを破棄した文書は作り直さない（`CHECK (version_number > 1 OR attempt_number = 1)`）。要るなら新しい文書を作る（記録と同じ）。訂正の下書きは、破棄した後に何度でも始め直せる。
- 訂正の理由は確定までに要る（`document_version` の CHECK でも守る）。
- 回：`initial` なら番号は NULL、`continuation` なら2以上。NULL を明示した CHECK にする。

`draft_field`：様式の版の欄ごとに1行を、下書きを作るときに**すべて**入れ、保存は UPDATE する（行を足し引きしない。医師が消しても行は残る）。列：下書きのキー、`patient_id`、`field_no`、`kind`（様式の欄への複合の外部キー `(template_version_id, field_no, kind)`）、`text`（文。1000字まで）、`value_text`、`value2_text`（血圧の下）、`value_date`（医師が入れた値の日付）、`checked`、`copied_from_version_id`・`copied_from_field_no`。

- 種類ごとの CHECK：`value2_text` を持てるのは `blood_pressure` だけで、血圧は2つともあるか2つともない。文・値・印は、その種類の列だけに入る。`value_date` を持てるのは、値のある値の欄だけ（血圧は組で1つ）。
- **値の日付**（REQ-331 の2の (d)）：差し込みのままの値の日付は出所の日付で、`value_date` は NULL。手で入れた値と手で直した値の日付は `value_date` だけで、出所の日付を引き継がない。医師が入れなければ NULL で、画面にも紙にも「日付なし」と出す（6.8）。
- 写した元の外部キーは `(tenant_id, copied_from_version_id, copied_from_field_no, patient_id)` → `version_field`。**別の患者の版から写した行を DB が作らせない。** 写しは文書をまたぎ、互いに写し合えるので、照らしはコミットまで遅らせる（`DEFERRABLE INITIALLY DEFERRED`。11節）。

`draft_choice`：選択肢ごとに1行。`selected`。`single_choice` で選んだものは1つまで（種類を行に持ち、部分の一意の索引）。

保存の順：部分の一意の索引は行ごとにすぐ照らされるので、選択は「外す → 選ぶ」、差し込み（5.4）は「外す → 入れる」の順に書く。

### 5.4 差し込みの行（`draft_source`・`version_source`。引用メモ 5.1 と同じ形）

`id`、`field_no`、`position`、`source_kind`（`preinterview`・`lab_result`・`disease`・`prescription`）、`source_id`、`source2_id`、出所をたどる ID、写しの列、`inserted_at`・`inserted_by`、下書きは `added_revision`・`removed_revision`。

| `source_kind` | 指すもの | 写し |
| --- | --- | --- |
| `preinterview` | 測定値の ID。血圧は上が `source_id`・下が `source2_id`。**予診の版の ID は1つの列** | 項目の名前、値（血圧は2つ）、単位、測った日時、記録した職員 |
| `lab_result` | 値の版の ID、報告・結び付けの ID、値の版の番号 | 検査会社の ID、項目の符号・名前、値（届いた文字のまま）、単位、採取日 |
| `disease`・`prescription` | 確定した版の ID | 版の番号、確定した日時、文（Orders が作る。4節。病名1つ・処方1つで1行）、文の作り方の版 `text_schema` |

- 血圧の上と下が同じ1回の測定なのは、予診の版の ID が1つの列だからで、別の日の上と下を組む形を行が表せない。
- **測定の一覧（`measurement_list`）の血圧も、上と下の組で1行にする**（C で足す。`source2_id`・`value2_text` を持つ）。今の CHECK（`ck_draft_source_pair`・`ck_version_source_pair`）は一覧の行に2つ目を許さないので、C の移行で「`measurement_list` は `source2_id` と `value2_text` が両方あるか両方ないか」に緩める（両方あるときの `source2_id <> source_id` は残す。ほかの種類の欄の条件は変えない）。`content_schema` は上げない（2つ目の列は、今の直列化に既に入っている）。
- 検査会社の名前は写しに持たない。管理者が後から変えられ、前の名前がどこにも残らないため。画面には読むときに引いて出し、紙には刷らない（引用メモと同じ）。
- 値の欄の外していない行は欄に1つ（部分の一意の索引）。一覧の欄は50まで、同じ出所は1つ。1つの下書きの行は、外したものを含めて300まで（超えたら 409 `too-many-sources`。破棄して作り直す。取り込みでは見ない）。
- `patient_id` を持ち、下書き・版への複合の外部キーに入れる。
- 種類ごとの組の CHECK（`IS NOT NULL` を明示）。スキーマをまたぐので外部キーは張らず、患者の一致は 6.4・6.5・11節で照らす。
- 「差し込みのまま・手で直した・手で入れた」は列に持たない。外していない行があり、欄の値が写しと同じなら「差し込み」、違えば「手で直した」、行がなければ「手で入れた」。手で直した値には、出所の値と日付を必ず並べて、医師に返す（医師でない職員には返さない。8.1）。
- 処方・病名の写しが文なのは、出した書面の記録だから（処方箋メモ 3.3 と同じ）。この写しを処方・会計に使う道は作らない。

### 5.5 版・取消・破棄

`document_version`：`id`、`document_id`・`patient_id`、`version_number`、`template_version_id`、`draft_attempt_number`、`finalized_by`、`finalized_at`、`finalized_from_revision`、`finalize_request_id`、`correction_reason`、`entry_date`・回、`patient_demographics_version`、`facility_profile_version_id`、`physician_name`（確定の時点の表示名の写し）、`content_schema`、`content_sha256`。`UNIQUE (tenant_id, document_id, version_number)`。

- 版は「文書・版の番号・試み・書き手」の組で下書きを指す複合の外部キーを持つ（`finalized_by` が下書きの `author` と違う版を作れない）。`CHECK (version_number = 1 OR correction_reason IS NOT NULL)`。
- `version_field`・`version_choice`・`version_source` は下書きの写しで、どれも `patient_id` を持つ（写した元の外部キー（5.3）が、版の欄と患者を組で指すため）。**確定した版に後から行を足させない**（引用メモ 5.1 の封：子を先に、版の行を最後に書き、指す版の行が既にあれば拒む。子から版への外部キーは遅らせる）。
- `content_sha256` は、版の中身を1つの決まった順で直列化した UTF-8 の SHA-256（REQ-320 の4）。直列化の形の版を `content_schema` に持ち、欄の種類を足して形が変わっても、前の版は前の形で照らせるようにする。

`document_cancellation`：文書に1行。`cancelled_version_id`・`cancelled_version_number`（今の版）、`reason`（1〜200字）、`cancelled_by`・`cancelled_at`、`request_id`。`draft_discard`：試みに1行（主キーは下書きと同じ4列で、下書きを指す）。`reason`、`discarded_by`・`discarded_at`、`request_id`。

所有者のトリガー（文書の勧告ロックを取ってから読む）：確定・破棄した下書きの中身の変更、確定した下書きの破棄、確定の印の書き換え、取消した文書への版・下書きの追加、確定していない文書の取消、生きている下書きのある文書の取消を拒む。取り込みの順（11節）で正しい書き出しを拒まない。

### 5.6 印刷と交付

`document_print`：`id`、`version_id`・`document_id`・`patient_id`（版への複合の外部キー）、`print_number`（文書ごとに1から）、`print_kind`（`handout`＝渡すため、`copy`＝開示などの写し）、`purpose`、`layout_version`、`page_count`、`composed_sha256`、`printed_at`・`printed_by`、`request_id`。

- `CHECK ((print_kind = 'copy') = (purpose IS NOT NULL))`、`purpose` は `OutputPurpose` の符号。
- 職員が確かめて通した事実を、同じ行に持つ（追記だけの表なので、後から足した列は前の行を埋められない。誰が確かめたかは `printed_by`・`handed_by`）。応答には返さない。

| 表 | 列 | 決まり |
| --- | --- | --- |
| `document_print` | `acknowledged_demographics_version`（整数、NULL 可） | 氏名の確かめ（6.8）が**要って通ったときだけ**、受けた ID の版の番号。要らなければ、ID が送られてきても NULL。`CHECK (print_kind = 'handout' OR acknowledged_demographics_version IS NULL)` |
| `document_print` | `unlinked_sources_acknowledged`（真偽、非NULL） | 写しで、別の患者の値が載ることの確かめ（6.8）が要って通ったときだけ真。`CHECK (print_kind = 'copy' OR NOT unlinked_sources_acknowledged)` |
| `document_handover` | `acknowledged_demographics_version`（整数、NULL 可） | 氏名の確かめが要って通ったときだけ、受けた ID の版の番号 |
| `document_handover` | `not_printed_acknowledged`（真偽、非NULL） | 今の版を `handout` で刷った記録がなく、確かめて通した（6.9 の3）ときだけ真 |

`document_handover`：`id`、`version_id`・`document_id`・`patient_id`（同じ外部キー）、`encounter_id`（その日の受付。NULL は「受付なし」）、`method_id`、`handed_at`・`handed_by`、`request_id`。1つの版を2回渡してもよい（紙をなくした、郵送し直した）。

`handover_method`：`code`・`label`・`active`・`display_order`。標準の3つ `in_person`（窓口で手渡し）・`mail`（郵送）・`other`（その他）は、最初の読みで入れ、消せない。`in_person` は使わないにできない（7.3）ことを、表を作る移行で `CHECK (code <> 'in_person' OR active)` としても守る。

設定：`documents.care_plan.review_highlight_after_months`（区分は診療ルール。1〜24の整数。既定は値なし＝使わない）。

### 5.7 知らせを医師が確かめた記録

`document_notice_ack`（追記だけ）：`id`、`version_id`・`document_id`・`patient_id`（版への複合の外部キー）、`field_no`、`kind`、`observed_id`、`acknowledged_by`・`acknowledged_at`、`request_id`。知らせ1つに1行で、`(tenant_id, version_id, field_no, kind, observed_id)` を一意にする。1回の確かめで何行も書くので、`request_id` の一意は `(tenant_id, acknowledged_by, request_id, field_no, kind, observed_id)` とする（5節の冒頭の例外）。確定のときの行は、確定の `requestId` を持つ。

| `kind` | 何が起きたか | `observed_id` |
| --- | --- | --- |
| `copied_superseded` | 写した元の文書が訂正された | 確かめた時点の、その文書の今の版 |
| `copied_cancelled` | 写した元の文書が取消された | 取消された版 |
| `lab_blocked_correction` | 差し込んだ検査結果の報告に、取り込めていない訂正がある | 最も新しい「取り込めなかった訂正」と**同じ中身**のもののうち、いちばん古いものの ID（同じ中身が何度届いても変わらず、別の中身が届くと変わる） |

確かめた後に別の訂正が起きると `observed_id` が変わるので、確かめていない知らせに戻る。確定のとき（6.5 の手順7）と、確定の後（6.7）に書く。

## 6. 規則と手順

書き込みは1つの作業の単位のトランザクション。この設計メモで「生きている文書」は、生きている下書きがあるか、取消していない確定した版がある文書をいう。

**患者・受付の照合**：文書を指すすべての口（読みも書き込みも）は、`patientId`（画面が開いている患者）と `encounterId`（文書の受付。文書を開いた応答が返した値）を**必ず**受ける。書き込みは本文、読みはクエリで受け、ないと 400。どちらかが文書の行と違えば 409 `document-context-mismatch` で、何も書かず、何も返さず、拒否の記録を残す。受けた値は照合にだけ使い、出所や写す元を探す患者は文書の行から取る。

ロックの順は「受付の行（`LockAsync`）→ 文書の勧告ロック → 自分の行 → 監査」。すべての書き込みの順は、操作の権限（403。何も読まない）→ 対象を読む（404）→ 患者・受付の照合（409 `document-context-mismatch`、拒否の記録）→ ロック → 冪等キー → 状態の確かめ。

冪等キー：同じ職員の同じ `requestId` で、対象と中身が同じなら 200 で同じ結果、違えば 409 `request-id-reused`。状態の確かめより先に見る（取消・破棄の後の送り直しを拒まないため。印刷だけは 6.8 の確かめも通す）。

| 操作 | `requestId` を残す列 | 「中身が同じ」の比べ |
| --- | --- | --- |
| 文書の作成 | `document.request_id` | 受付・患者・様式 |
| 確定 | `document_version.finalize_request_id` | 文書、`versionNumber`・`attemptNumber` ＝ 確定した下書きの版と試み、`expectedRevision` ＝ `finalized_from_revision`（#1306） |
| 訂正の開始 | `document_draft.correction_request_id` | 文書、`baseVersionId` |
| 破棄・取消 | それぞれの `request_id` | 試み・版と理由 |
| 確定の後の確かめ | `document_notice_ack.request_id` | 版、知らせの一覧 |
| 印刷 | `document_print.request_id` | 版・種類・目的 |
| 交付 | `document_handover.request_id` | 版・渡し方・受付 |
| 様式の作成 | `template_version.request_id` | 種類・題・欄の中身と、様式の名前（E2c で足した。作った後に名前などを変えた様式〔`revision` が2以上〕では、名前は比べず 200。29節の2） |
| 様式の版の追加 | `template_version.request_id` | 様式・題・欄の中身 |

印刷・交付の確かめの印（`acknowledgedDemographicsVersionId`・`notPrintedAcknowledged`・`acknowledgedUnlinkedSourceIds`。6.8・6.9）は、比べに入れない（行ができなかった 409 の後に、同じ `requestId` に印を付けて送れる）。ただし**印刷の行ができた後**に氏名が変わったときは、行を書き換えられないので、同じ `requestId` に新しい印を付けても通らない。画面は、確かめ直した後の印刷をいつも新しい `requestId` で送る（6.8。印刷の行が2つになっても害はない）。

保存と前回の写しは `requestId` を受けず、下書きの番号（6.4）と `expectedRevision` で守る。同じ保存・写しを2回送っても中身は増えず、2回目は 409 `draft-revision-conflict` になる。画面は下書きを読み直し、保存した中身や写した元が入っているかを見せる。

### 6.1 様式（管理者。`settings.update`）

作成と版の追加は、欄の全部を1つの本文で送る。`patient_identity` がない・2つある本文は 400 `template-patient-identity-required`。ほかに、種類と列の組、`field_key` の重なり、`lab` の欄の項目が空、`measurement_item_id` がその医療機関の項目でない、項目の単位と欄の単位が違う（どちらも `IMeasurementItemCatalog` で照らす）、`care_plan` でない様式に `plan_round` がある、を 400 で拒む。`expectedVersion` が違えば 409。

版を足しても、既にある下書き・確定した版は使った版のまま。訂正の下書きは元の版と同じ様式の版で作る。使わない様式（`active = false`）は新しい文書に選べないだけで、読める。

### 6.2 文書を作る（`document.write`）

受付をロックし、取消の受付なら 409 `encounter-cancelled`。ほかの状態（診察終了・会計済みを含む）では作れ、受付の状態は変えない。様式の今の版で下書きを作り、欄の行をすべて入れる。`care_plan` の回は空で始め、写す元の候補の数を画面に見せるだけにする（紙で渡した回を ZERO は知らない）。

同じ受付に、自分の書きかけの同じ種類の文書があれば 409 `open-draft-exists`（二度押しで2つ作らない。その文書の ID を返す）。書きかけの文書は、記録の確定・会計連携の送信を止めない（REQ-333 の3 と同じ考え）。

### 6.3 候補

- 候補の患者は、文書の行の患者。
- 欄ごとに返す。`value`・`blood_pressure` は、欄の対応（項目・検査会社と符号）に合う値を、日付の新しい順にすべて返す。1つを選んだ状態にしない。
- 候補の行：**出所の項目の名前**（検査は項目の符号も）・値・単位・測った日時か採取日・出所・`insertable`・理由（`unreviewed`＝未確認のため差し込めない、`unit-mismatch`＝単位が違う）。血圧は上と下がそろう予診の版だけ。様式の欄と検査の項目の対応を管理者が誤ると（LDL の欄に HDL の符号。単位は同じ）、単位の照らしでは止まらないので、出所の項目の名前を医師に見せる。
- 測定の一覧の血圧は、`blood_pressure` の欄と同じく、上と下がそろう予診の版だけを組の1行（`value`・`value2`）で出す。上だけ・下だけの行は出さない。別々に選べると、紹介状に上だけが載る、別の日の上と下が並ぶ（ADR-0063 の決定3「別々に差し込めない」を一覧にも当てる）。
- 欄ごとに `truncated` を返す（読みの口が上限で切ったとき）。「ほかにない」と読ませない。続きは `before`（日付。その日を含まない）で読む。
- **続きへ必ず進めるようにする**（C で直す）：読みの口が件数（5000件）で切ったら、**欄に当たる行でなく、口が返したすべての行のうち最も古い日 D** を境にする。D の行は途中までかもしれないので欄に出さず、`nextBefore` を D の翌日にする。欄に当たる行が1件もなくても、`truncated` が真なら `nextBefore` を返す。欄の件数（200件）で切ったときは今のまま（出した最も古い日）。**口が返した行が全部1日のもの**なら、続きを日付で読めない：その日の行は欄に出し、`truncated` は真、`nextBefore` は **null に変える**（今の実装は D を返すので、続きを読むとその日の残りが黙って抜ける。1日に5000件は扱わない）。
- 未確認の行には報告の ID を付け、確認の画面へ進めるようにする。
- 病名・処方は `IQuotableOrders` の今の版。検査結果を読めないときは 503 `document-source-unreadable`（「ない」と読ませない。引用メモ 6.6）。

### 6.4 保存（`PUT /api/documents/{id}/draft`。書き手だけ）

本文は `patientId`・`encounterId`・`versionNumber`・`attemptNumber`・`expectedRevision`、記入日 `entryDate`、回 `planRound`（種類と番号）、訂正の理由 `correctionReason` と、欄の全部（文・選択・印・値・差し込み）。`correctionReason` は第2版からだけ受け（第1版に付けたら 400）、空のまま保存できる（確定までに要る。6.5 の2）。値の欄は `value`（`value2`）・`valueDate` と `source`（種類と ID）を分けて送る。応答は `revision` と、差し込んだ行の ID だけを返す（値は下書きを読み直して見る。9.1）。

1. 本文の形（400）と患者・受付の照合の後、**下書きの番号 → 書き手 → `revision`** の順に確かめる。断るときは何も書かない（#1306。E2a で実装した）。
   - 番号（`versionNumber`・`attemptNumber`）は、画面が見ている下書きのもの（下書きの読みの `draft` にある）。必須で、`versionNumber` は1以上の整数、`attemptNumber` は1〜32767。ない・形が違えば 400（`errors` にその名前だけ）。小さい型へ桁を落として受けない（65537 が試み1に化ける）。
   - 今書ける下書きが名指しのものでなければ（確定・破棄済み、別の版や試みの下書きが始まった）、409 `no-open-draft`。破棄（6.6）と同じ符号。応答に、今の下書きの中身を入れない。
   - 書き手でなければ 403 `not-draft-author`。番号を先に見るのは、訂正を始めたのが別の医師でも、断る理由を「見ていた下書きはもうない」にそろえるため。医師には、下書きがあることと書き手を、もともと返している（8.1）。
   - `revision` が違えば 409 `draft-revision-conflict`。
   - 番号が要る理由：`revision` は下書きごとに1から数えるので、第1版の確定の後に始めた訂正の `revision` が、開いたままの第1版の窓と一致しうる。`revision` だけでは、見ていない訂正の下書きを上書き・確定する（HZ-104。直す前のサーバーで、保存・写し・確定の3つとも 200 になることを確かめた。記録の #1183 と同じ穴）。
2. 新しい差し込みの出所の状態を引く。
   - 1つでもその患者の値でなければ、409 `document-source-not-of-patient`。**拒否の記録を残す**（取り違えの未遂。S5）。
   - 今の値でない（訂正・取消・結び付けの取消）なら 409 `document-source-not-current`。
   - 検査結果の報告が確認済みでなければ 409 `lab-result-unreviewed`。
   - 欄の対応・単位が合わなければ 400 `source-field-mismatch`・`source-unit-mismatch`。換算しない。測定の一覧に、血圧の上だけ・下だけ・組でない2つを送ったときも `source-field-mismatch`。
   - どれも何も書かない（文の欄も変えない）。
3. **差し込みを入れる・外す・入れ替える欄には、`value`・`value2`・`valueDate` を受けない。** 保存してある差し込みと `source` が違う欄にどれかがあれば、値が何であっても 400 `value-with-source-change` で、何も書かない。入れる・入れ替えるときはサーバーが出所から写しを作り、その値をそのまま欄に入れる（桁を変えない）。外すときは値も日付も空にする。前の差し込みの値や、それを手で直した値（別の患者の値かもしれない）が、新しい出所つきの値や「手で入れた値」として残らないようにする。直すのは次の保存で行う。
4. `source` が保存してあるものと同じ欄は、`value` が写しと違えば手で直した値になる。同じに戻せば差し込みに戻る。
5. 手で入れる・直す値は、数字と小数点・先頭の `<` `>` だけ（10字まで）。範囲の良し悪しは判断しない。`valueDate` は、手で入れた値・手で直した値だけが持て、今日（日本の日付）より後は 400 `value-date-in-future`。差し込みのままの欄に付けたら 400 `value-date-not-allowed`。手で直した値の `valueDate` に出所の日付を自動で入れない。
6. 下書きの `revision` を1つ上げる。既にある差し込みは照らし直さない（自動の保存を止めない。確定で照らす）。

**前回の写し**（`POST …/draft/copies`。`patientId`・`encounterId`・`versionNumber`・`attemptNumber`・`expectedRevision`・`sourceVersionId`・`fieldKeys`・`overwrite`）：

- 番号・書き手・`revision` は、保存の1と同じに確かめる。
- 写せる元は、同じ患者の、取消していない療養計画書の、今の確定版だけ（自分自身を除く）。別の患者・見つからない ID は 409 `copy-source-not-of-patient` と拒否の記録、古い版・取消した文書は 409 `copy-source-not-current`。
- 写すのは `goal`・`behavior_goal`・`guidance` の文と `focus_area` の選択だけ。同じ `field_key` で、種類・役割・欄の名前も同じ欄へ、サーバーが写す。選択は、前回選んだものが全部、同じ `choice_key` と同じ言葉で今回の様式にあるときだけ写す。管理者が名前・役割・言葉を直した欄は、意味が変わったかもしれないので写さない（HZ-584）。写せなかった欄の符号を `notCopied` で返す。写した文は応答に入れない（9.1）。
- 値・主病・達成の状況・回は写さない（今回確かめて入れるもの）。欄に既に文があれば、`overwrite` に挙げた欄だけ置き換える。
- 欄に写した元の版を残す。その後に直しても参照は残り、「写したまま・写した後に直した」は元の版と比べて返す。

### 6.5 確定（書き手の医師だけ。`document.write`）

1. 本文は `requestId`・`patientId`・`encounterId`・`versionNumber`・`attemptNumber`・`expectedRevision`・`acknowledged`。番号・書き手・`revision` は 6.4 の1と同じ順と符号で確かめる（見ていない中身を確定しない。破棄で `revision` は変わらないので、確定・破棄済みは番号の段で断る）。
   - 送り直しは、患者・受付の照合の後、番号の前に見る。同じ職員の同じ `requestId` で、文書・版・試み・`revision` が確定したときと同じなら、その後に訂正が始まっていても 200 で1回目の結果を返し、訂正の下書きには触れない。どれかが違えば 409 `request-id-reused`。
2. 書かれていない `required` の欄、訂正の理由を確かめる。様式に `entry_date` の欄があるときだけ記入日（今日の日本の日付より後は不可）を、`plan_round` の欄があるときだけ回を確かめる。400 `document-incomplete`（欄の符号の一覧）。
3. 外していないすべての差し込みを照らし直す。その患者の値でなければ 409 `document-source-not-of-patient` と**拒否の記録**（保存で止めているので、ここで見つかるのは保存の照らしの抜けか行の書き換え）。今の値でなければ 409 `document-source-changed`（欄・状態・同じ項目の今の値の ID）。未確認に戻っていれば 409 `lab-result-unreviewed`。
4. 医療機関の情報（様式に `facility` の欄があるとき）がなければ 409 `facility-profile-missing`。
5. 印字の中身を組み立てる。ページが上限（10枚）を超えれば 409 `document-too-long`。確定した文書は必ず刷れるようにする。
6. 知らせ（5.7 の3つ。決め方は 6.7）の一覧を作る。本文の `acknowledged` の一覧（欄・種類・`observedId`）と**ちょうど同じ**でなければ 409 `document-notices-unacknowledged`（一覧を返す。409 が知らせの中身を返すのは、書き手の医師だけが送るこの確定だけ。印刷・交付の同じ符号の 409 は一覧を返さない。6.8）。画面を開いた後に増えた知らせを、見ないまま通さない。
7. 版の子の行 → 版の行 → 確かめた知らせの行（5.7）→ 下書きの確定の印。患者の基本情報の今の版、医療機関の情報の版、医師の表示名を固定する。

年齢は、記入日の時点で数える（訂正の版も、その版の記入日）。記入日の欄がない様式では、第1版を確定した日（日本の日付）の時点。

照らしとコミットの間に出所が変わる隙間は、引用メモ 3.3 と同じ理由でロックを取らず、読むときの印（6.7）で受ける。

### 6.6 訂正・取消・破棄（医師なら誰でも）

- 本文は、どれも `requestId`・`patientId`・`encounterId` を持つ。応答は ID・版の番号・`revision` だけで、中身を返さない（9.1）。
- 訂正：開始の口は理由を受けない（記録の訂正と同じ。理由は下書きの保存で入れる。6.4）。`baseVersionId` が今の版でなければ 409。取消した文書は 409。欄・差し込みを写した下書きを作り、書き手は訂正を始めた医師。確定で 6.5 を通る。訂正の版の紙には、その医師の氏名が載る。
- 取消：理由が必須。今の版を本文で照らす。訂正の下書きがあれば 409 `open-correction-exists`（先に破棄する）。取消は戻せない。正しい患者へ写す道は作らない（別の患者の値を運ばない。文書は新しく作る）。
- 破棄：理由が必須。書き手でない医師も破棄できるが、中身は見せない（書き手・日時・種類だけ）。

書き手に限らないのは、書き手が不在のときに、別の患者に作った文書が有効なまま残り、受付も取り消せないのを避けるため（HZ-124 の型）。【推測】

受付の取消：確定していない生きている下書き、または取消していない確定した文書があれば、`IEncounterRecordPresence`（種類 `document`）で止める。破棄・取消を医師の誰でもできるので、行き止まりにならない。

### 6.7 出所が変わった印

文書を返すすべての読み（下書き・今の版・古い版・患者の一覧）で、差し込みごとに出所の状態を、欄ごとに知らせ（5.7）を引く。返す細かさは職種で違う（8.1）。

| `sourceState` | 意味 | 印が言うこと |
| --- | --- | --- |
| `current` | 今の値 | なし |
| `superseded` | 訂正された | 訂正 |
| `withdrawn` | 予診・病名・処方が取消された | 取消 |
| `unlinked` | 検査結果の結び付けが取り消された | **別の患者の値だった** |
| `unknown` | 読めなかった | 確かめられない（今の値と読ませない） |

- `IQuotableLabValues` の `Withdrawn` は結び付けの取消だけなので `unlinked` にする。結び直した先の患者は返さない。
- `blockedCorrection`（取り込めていない訂正がある）を、出所の状態と別に返す。値は `current` のままなので、状態だけでは「印なし」に見えるため。
- **写した元の変化**：前回から写した欄は、写した元の版が、その文書の今の版か、取消されていないかを `copiedSourceState`（`current`・`superseded`・`cancelled`）で返す。訂正と取消を分けて言う。
  - 写しは回ごとに続くので、写した元がさらに写した版まで順にたどり、途中のどこかで変化があれば知らせにする（2つ前の計画に別の患者の目標が書かれていて、1つ前を通って今回に入った場合）。
  - 医師が同じ知らせ（種類と `observedId`）を確かめた版より先は、その知らせについてはたどらない（同じ変化を毎回確かめさせない）。
  - たどった先が自分の文書の古い版なら、知らせに数えず、その先はたどる（写し合った文書の訂正が、確定した直後から「写した元が訂正された」にならないように）。
- **結び付け直した後の未確認**：差し込んだ検査結果の結び付けが生きていて（`current`・`superseded`）、**今の結び付けで**確認した医師がいなければ、差し込みごとに `linkReviewMissing: true` を、`sourceState` と別に返す（決め方は 6.8 の表の7の下）。`unlinked`・`unknown` では偽。医師にだけ返す（8.1）。
- **医師に返す補い**（書き直すかを決める材料。医師でない職員には返さない。8.1）：出所の今の値と日付、病名・処方の今の版の番号、結び付けの取消の日時、写した元と知らせになった文書の 記入日（なければ確定した日）・版の番号・今の版の番号、知らせを確かめた職員と日時。結び直した先の患者は返さない。
- **数える単位は版**。患者の一覧は、文書の中に版を並べ、版ごとに出所の変化・知らせ・交付の状態を並べて返す。**渡した（交付がある）版と、渡すために刷った版は、古い版でも、取消した文書でも出す。** 第2版で外した差し込みも、第1版では外していない差し込みのままである。「外した差し込みは数えない」のは、下書きの中で外した行だけ。
- **氏名・生年月日の変化**：確定した後に患者の氏名・生年月日が変わっていれば、版ごとに `patientDemographicsChanged`（変わった項目の符号 `name`・`birth_date` の並び。値は入れない）と、今の基本情報の版の ID `currentDemographicsVersionId` を返す。紙は確定の時点の写しのまま。**医師でない職員にも返す**（8.1。古い氏名の紙を患者に渡すのは窓口の職員だから）。渡すときの扱いは2つで違う：氏名は職員の確かめで通し、生年月日は医師の訂正に回す（6.8）。
- **結び付けの取消の知らせ**（確認メモ 6.7 の `unlinkNotices`）に `documentVersions[]` を足す：文書の ID・種類・版の番号・確定した医師・今の版か・取消したかと、**紙が外に出たか**（下の表）。上と同じく版の単位で、渡した古い版・取消した文書を含む。書きかけの下書きは `draft: true` で出す（下書きの中で外した行と、破棄した下書きは数えない）。相手は、確認した医師・対応を指示した医師。D からは、記録の版を刷った医師も加わる（7.4.4）。知らせは取消1つに1件なので、記録を刷っただけの医師にも文書の版が見えるが、相手は医師だけで、文書の版の一覧は医師なら誰でも読める（7.1）ので、分けない。
  - 文書は、**その患者の文書に、その報告の値が、その取消より前に差し込まれたもの**で探す。出所の状態は報告と患者で決まるので、差し込んだときの結び付けの ID だけで探さない。確定 → 結び付けの取消 → 同じ患者へ結び付け直し → 確認（文書は「今の値」に戻り、渡せる）→ もう一度取消、のとき、2回目の知らせにもその文書を出す。取消より後に差し込んだ値は、後の結び付けの値なので、前の取消の知らせには出さない（PR #1187 の臨床安全 S1）。
  - **紙が外に出たか**は、版ごとに次の4つで返す（C で足す。下書きの行では偽・null・空の並び）。渡すための印刷と写しを、1つの「刷ったか」にまとめない。写しは交付に数えない（20.10）ので、写しを返さなければ「紙は外に出ていない」と、まとめれば「患者向けに刷っただけ」と読み、紹介先・開示先への連絡が漏れる（PR #1198 の臨床安全 S2）。

    | 項目 | 中身 |
    | --- | --- |
    | `handoutPrinted` | `handout` で刷った行があるか |
    | `handedOver` | 交付の行があるか |
    | `lastHandedOverOn` | 最後に交付した日（日本の日付。なければ null） |
    | `copies[]` | 写しの、**目的ごとに1行**：`purpose`（`OutputPurpose` の符号）と `lastPrintedOn`（その目的で最後に刷った日。日本の日付）。刷っていなければ空の並び。最後の1回だけを返すと、紹介で刷った後に別の目的で刷ったときに、紹介のことが消える |
  - 足すのは、**医師だけが読む `GET /api/lab-reviews/pending` の `unlinkNotices` だけ**（写しの印刷と目的は医師だけに返す決まり（8.1）とも合う）。同じ名前の項目を返す結果への対応の一覧（`lab-result-followups.md` 7.3）は管理栄養士・医事職員も読むので、足さない。
- **確定の後の確かめ**（`POST /api/documents/{id}/acknowledgements`。`document.write`。`requestId`・`patientId`・`encounterId`・`versionId`・`acknowledged`）：確定の後に出た知らせを医師が確かめ、このまま渡してよいと記録する。医師なら誰でも。今の確定版だけで、一覧は今の知らせのうちまだ確かめていないものと**ちょうど同じ**でなければ 409 `document-notices-changed`。出所の訂正・取消・結び付けの取消は、これでは通せない（3.5）。

### 6.8 印刷（`document.print`）

`POST /api/documents/{id}/prints`（`requestId`・`patientId`・`encounterId`・`versionId`・`printKind`・`purpose`・`acknowledgedDemographicsVersionId`・`acknowledgedUnlinkedSourceIds`・`accessReason`）。

**渡せる状態の確かめ**（`handout` の印刷・その送り直し・交付と、一覧の `handoutBlock`（7.1）の4つで、同じ1つの関数を通す。`copy` は、同じ関数の答えのうち5と7だけを見る）：

| 順 | 条件 | 応答 |
| --- | --- | --- |
| 1 | 文書が取消されている | 409 `document-cancelled` |
| 2 | 今の確定版でない | 409 `version-not-latest` |
| 3 | 訂正の下書きがある | 409 `correction-in-progress` |
| 4 | 今の生年月日が、確定の時点と違う | 409 `patient-birth-date-changed`。医師の訂正に回す |
| 5 | 差し込みの出所を読めない | 503 `document-source-unreadable`（渡してよいか分からないので止める） |
| 6 | 差し込みの出所が `unlinked`・`withdrawn`・`superseded` | 409 `document-source-changed`。医師の訂正か取消に回す |
| 7 | 差し込んだ検査結果の値を、**今の結び付けで**確認した医師がいない（結び付けを取り消して、同じ患者へ結び付け直した後、確認の前） | 409 `lab-result-unreviewed`。医師の検査結果の確認（確認メモ 6.5。医師なら誰でも）に回す。**`copy` も止める**（下の「印刷の決まり」） |
| 8 | 医師が確かめていない知らせがある | 409 `document-notices-unacknowledged`。医師の確かめ（6.7）か訂正に回す |

- **関数は、当たった条件を途中でやめずに全部返す**。応答の符号と `handoutBlock` は、そのうち表の順で最初の1つ。`needsAttention`（6.10）は全部を見る（最初の1つだけで決めると、後ろの条件が隠れる）。
- **生年月日を、職員の確かめで通さない理由**：生年月日が変わるのは登録の誤りを直したときで、紙の生年月日も年齢も誤りになり、渡す相手を見分ける2つ目の手がかりにもならない。改姓のような正しい変化とは違う。比べるのは値で、版の番号ではない（直した後に元の値へ戻れば通る）。出所の前に置くのは、訂正の版を作れば出所も知らせも照らし直されるため。
- **印刷・交付の 409・503 は、職種によらず符号だけを返す**（医師が押したときも同じ）。欄・状態の種類・`observedId`・ID を入れない（窓口の職員の応答に、欄の名前や別の患者の値だったことが漏れない）。例外は 6.9 の `version-not-printed` の「最後に刷った版の番号」だけ。医師は、文書を読み直して中身を見る。
- 手で直した値でも、外していない出所が変われば止める。報告の**別の**項目が訂正されて報告が未確認に戻っただけなら、差し込んだ値は今の値で、医師が今の結び付けで一度確かめたものなので止めない。
- **表の7（結び付け直した結果の確認の前）を止める理由**：
  - 確認は結び付けごとのもので、結び付け直した結果には確認がない（確認メモ 5.4、REQ-602 の6）。確認の前に渡すと、「医師が確認していない検査結果は文書に載せない」（3.2）が、渡すところで破れる。結び付けの取消は「別の患者の値かもしれない」と誰かが疑った事実で、結び付け直しだけでは疑いが解けたことにならない（`lab-results-import.md` 6.4.1）。
  - この間に渡してもう一度取り消したときに、知らせが要る医師に届かなくなるのを防ぐ。この表の7を決めた時点では、知らせの相手が、取り消した結び付けで確認・指示した医師だけで、どの医師にも出なかった。#1199 で、同じ患者への前の結び付けで確認・指示した医師にも出すようにした（14節の4）が、前の医師が休み・退職のときは読まれないので、止める理由は変わらない。止めれば、結び付け直した後に刷った紙には、**渡すための紙にも写しにも**必ず、その結び付けを確認した医師が1人はいて、次の取消の知らせが届く。写しだけを通すと、紹介先・開示先に出た紙でこれが崩れ、止められた `handout` の代わりに写しを刷る回り道にもなる（PR #1198 の臨床安全 S1）。
  - **採らなかった案**：止めずに、文書を確定した医師にも知らせる。紙が渡った後に知らせる形で、渡ること自体は防げない。知らせの相手・既読の条件・取り込みの照らしも、Orders と Documents をまたいで広げることになる（14節の4に残す）。
- 表の7の「今の結び付けで確認した医師がいるか」は、差し込みごとに次で決める。1つでもいない差し込みがあれば、表の7に当たる。
  - 今の値（`current`）：**その値の版**が、今の結び付けの確認の項目にある。
  - 訂正された値（`superseded`）：今の結び付けに**確認が1つでもある**。訂正の前の版は、結び付け直した後の確認の項目に入らないので、値の版で見ると、写しを二度と刷れなくなる。取消の知らせは結び付けを確認した医師に届くので、これで足りる。`handout`・交付は表の6で先に止まるので、効くのは写しだけ。
  - 結び付けが取り消された値（`unlinked`）：表の7では見ない（`handout`・交付は表の6で、写しは行ごとの確かめで受ける）。
- 今の値を、報告の確認の状態（`reviewed`）でなく**値の版ごと**に見る理由：報告の状態で見ると、上の「別の項目の訂正」でも止まる。差し込みには確認済みの報告が要る（6.4・6.5）ので、結び付けが変わっていなければ、いつも満たされる。差し込んだときの結び付けの ID とは比べない。
- 符号は確定（6.5 の3）と同じ `lab-result-unreviewed` だが、確定は報告の全部の今の値が確認済みでなければ止まり、渡すときは差し込んだ値だけを見る。結び付けの取消があったことは、窓口への符号に入れない（8.1）。
- **判定の関数は、今の基本情報を引数で1つだけ受け、自分では読まない。** 印刷・その送り直し・交付は、今の基本情報の版を**1回の依頼で1回だけ**読み、表の4、氏名の確かめ、行に残す版の番号、写しの「登録の変化」に、同じ値を使う。別々に読むと、間に生年月日の誤った訂正が入ったときに、表の4は古い値で通り、氏名の確かめは誤った版を通し、X8 に反する行が残る（その医療機関の書き出しの全体を取り込めなくなる）。
- 照らしとコミットの間・刷った後に変わる隙間は残る（6.5 と同じ。刷った後は、交付の確かめで受ける）。

**氏名の確かめ**（印刷・その送り直し・交付の3つで、上の表を通った後に見る）：今の氏名が確定の時点と違えば、409 `patient-demographics-changed` で止める。渡す職員が、紙の氏名が前のものであることと、渡す相手がこの患者であることを確かめ、`acknowledgedDemographicsVersionId`（画面が見た今の基本情報の版の ID）を付ければ通す。その ID がこの患者の版でない、またはその版の**氏名か生年月日**が今と違えば、もう一度 409 `patient-demographics-changed`（画面を開いた後の別の訂正を、見ないまま通さない）。生年月日も照らすのは、氏名が今と同じで生年月日が誤っていた途中の版を、今の登録を確かめた印として残さないためと、取り込みの検査 X8（11節）と同じ条件にするため（食い違う行が1つでもできると、行は直せないので、その医療機関の書き出しの全体が取り込めなくなる）。この印は、生年月日の違い（表の4）には効かない。住所などほかの項目だけの変更では止めない。通したら、確かめた版の番号を行に残す（5.6）。

- 医師に回さないのは、改姓でも起き、医師が確かめた中身は変わらず、相手と紙の氏名を照らすのは窓口の職員の仕事だから。新しい氏名の紙が要るなら、医師が訂正の版を作る（確定で今の基本情報の版を固定する。6.5 の手順7）。【推測】
- 氏名の違いは渡せる状態の表に入れないので、医師でない職員が文書を開いても中身を返す（8.1）。生年月日が違う版は表の4に当たるので、中身を返さない。`copy` は、どちらの変化でも止めない（医師だけが刷り、読みの印で分かる）。

印刷の決まり：

- `handout`：上の2つの確かめを通った今の確定版だけ。`acknowledgedUnlinkedSourceIds` を付けたら 400。**枚数では止めない**（10枚の上限は確定のときだけ。6.5 の5。確定した文書が刷れない行き止まりを作らない）。
- `copy`：どの確定版も刷れる（古い版・取消した文書も）。出所の確かめは下の3つだけで、読めない（503）→ 結び付け直した後の未確認 → 別の患者の値、の順に見る。目的が必須。紙のすべてのページの頭に「写し」と版の状態（最新・訂正済み（第N版に置き換え）・取消（日付））を刷る。版の履歴を読める医師だけ（8節）。患者に渡す紙と取り違えないため。
  - **欄の状態を刷る**：写しだけを読む人には、画面の印が届かない。値の下（一覧の欄は1件ごと）に、刷る時点の状態を1段で刷る。文字は `ui-guidelines.md` 4節の表と同じにする：「※出所が訂正された」「※新しい版に変わった」「※出所が取消された」「※別の患者の値だった」「※取り込めていない訂正あり」「※写した元が訂正された」「※写した元が取消された」。今の値・結び直した先は刷らない。元の値は伏せない（その版に何が載っていたかの写しのため。院外に出す写しで伏せるかは14節の10）。`handout` には刷らない（変わっていれば刷れない）。
  - **登録の変化を刷る**：刷る時点の氏名・生年月日が確定の時点と違えば、すべてのページの頭の氏名・生年月日の下に「※確定の後に、氏名の登録が変わった」「※確定の後に、生年月日の登録が変わった」（両方なら「氏名と生年月日の」）を1段で刷る。今の値は刷らない。受け取った医療機関が、前の生年月日・年齢で患者を照合するため。
  - **別の患者の値が載る版**：出所が `unlinked` の行がある版は、本文の `acknowledgedUnlinkedSourceIds`（`version_source.id` の一覧。医師に返す版の中身にある）が、今 `unlinked` の行と**ちょうど同じ**でなければ 409 `copy-unlinked-unacknowledged`（符号だけ）。真偽の印でなく見た行の一覧で受けるのは、確かめた後に別の行も `unlinked` になったものを、見ないまま通さないため。
  - 出所を読めなければ 503 `document-source-unreadable`。別の患者の値があるか分からないまま刷らない（「確かめられない」は紙に出ない）。
  - 状態の段でページが増えても止めない（10枚の上限は、確定のときに `handout` の組み立てで数えるだけ）。
  - **結び付け直した後の未確認**：刷る版の差し込みに表の7に当たるものがあれば、409 `lab-result-unreviewed` で止め、印刷の行も `output.printed` も残さない。写しを刷れるのは医師だけで、その医師が結果を確認すれば刷れるので、行き止まりにならない（結び付けが生きていれば、確認できる。確認メモ 6.5）。確認の後の紙に、このことの状態の段は出さない（値が変わった・誤りだったという事実ではないため）。
- 応答は、サーバーが組み立てた中身（ページごとの行）。画面は並べるだけで、応答の患者・文書が開いているものと違えば置かない。`Cache-Control: no-store`。刷る間だけ画面に置く（ADR-0056 の決定1）。項目は下の「紙の応答の形」。
- 測定の一覧の血圧は「血圧 138/82 mmHg（2026/12/17 測定）」と1行で刷る（項目の名前は上と下で違うので、組の行の名前は「血圧」に固定する）。
- **どのページにも**：患者の氏名・生年月日（確定の時点）、題、版の番号、出力日時、「N枚中M枚目」、文書の番号（ID の先頭8文字・末尾4文字・印刷の番号。`7C21A0D4-5E0B-1`）。先頭だけにしない：ID の先頭は作った時刻から始まるので、約65秒の間に続けて作った別の患者の文書と同じになり、窓口が番号で紙を見分けられない（PR #1226 の動作確認 R1）。第2版からは「訂正版。この文書の前の版（第N−1版まで）は使用しないでください」も刷る（紹介先に2つの版が届くことがある）。
- **値の日付**：値のそばに、差し込みのままの値は測った日か採取日を、手で直した値・手で入れた値は医師が入れた日付（`value_date`）を刷る。日付がなければ「日付なし」と刷る。**手で直した値を、出所の日付とともに刷らない**（検査会社がその日に報告した値と読まれるため）。
- 手で直した・手で入れたという印は、画面には出すが紙には出さない（患者・他の医療機関が読む紙で、院内の作業の印は意味を持たない）。【推測】
- 同じ `requestId` の送り直しは、`handout` なら上の2つの確かめをもう一度通ったときだけ同じ中身を返す（送り直しまでの間に訂正された版や、別の患者の値だったと分かった版を刷らせない）。氏名の確かめが今要るなら、行に残した版（5.6）の氏名と生年月日が、どちらも今と同じときだけ通し（上と同じ1つの関数）、違えば本文の印によらず 409 `patient-demographics-changed`（行を書き換えられず、確かめた事実が残らないため。画面は新しい `requestId` で送る）。
- `copy` の送り直しは、上の出所の3つの確かめを通してからもう一度組み立て、`composed_sha256` が行と違えば 409 `print-content-changed` で中身を返さない（最初の印刷の後に、結び付けの取消や訂正があった）。出力日時は、どちらも最初の印刷の時刻。

**紙の応答の形**（印刷の 201 と送り直しの 200 は `{ printId, printNumber, printedAt, paper }`。`GET /api/documents/{id}` の `paper` も、記録の版の印刷（7.4）の `paper` も同じ形）：

| 所 | 項目 |
| --- | --- |
| `paper` | `layoutVersion`（紙の型の番号。1から。20.11 の数を変えたら上げる）、`pageCount`、`pages[]` |
| `pages[]` の頭 | `title`、`versionText`（「第2版」）、`patientNameLines[]`、`birthDateText`、`copyText`（「写し　訂正済み（第3版に置き換え）」。`handout` は null）、`registrationChangeText`（登録の変化の文。なければ null。`handout` はいつも null）、`correctionText`（前の版を使わない文。第1版は null） |
| `pages[]` の本文 | `lines[]`：1段に1つ。`label`（欄の名前。ないときは空文字）・`text`・`isState`（写しの欄の状態の段なら真） |
| `pages[]` の足 | `referenceText`（文書の番号。7.4 は患者番号）、`versionText`（頭と同じもの）、`issuedText`（出力日時）、`pageText`（「3枚中1枚目」）。`GET` の `paper` では `referenceText`・`issuedText` が null |

文字は刷るとおりの文で、画面は足したり直したりしない。段の割り方と段の数は 20.11。

`GET …/versions/{versionId}` の `copyPaper` も同じ形で、写しの印刷と同じ関数で組み立てる。`referenceText`・`issuedText` は null。`paper` の項目を増やすと `composed_sha256` が変わるので、画面のための項目は `paper` の外に置く。

### 6.9 交付の記録（`document.print`）

`POST /api/documents/{id}/handovers`（`requestId`・`patientId`・`encounterId`・`versionId`・`methodId`・`handoverEncounterId`・`notPrintedAcknowledged`・`acknowledgedDemographicsVersionId`）。

1. 6.8 の渡せる状態の確かめと、氏名の確かめ。刷った後に、出所が変わった・結び付け直されてまだ確認されていない・訂正が始まった・氏名や生年月日が直された紙も、ここで止まる。印刷で確かめた印は引き継がず、交付でもう一度受ける（渡す相手と照らすのは交付のとき）。
2. `handoverEncounterId`：その受付の患者が文書の患者でなければ 409 `document-context-mismatch` と拒否の記録。取消の受付・今日でない受付は 409 `handover-encounter-invalid`。ないとき、その患者に今日の（取消でない）受付があれば 409 `handover-encounter-required`（符号だけ。画面は一覧の `todayEncounters` を読み直す。7.1）。`encounterId` は**文書の**受付（照合用。6節の冒頭）、`handoverEncounterId` は**今日の**受付で、別の値である。
3. **今の版を `handout` で刷った記録がなければ** 409 `version-not-printed`（最後に刷った版の番号を返す）。確かめたうえで `notPrintedAcknowledged` を付ければ記録でき、そのことを行に残す（5.6）。手元の紙が訂正の前の版のことがあるため（REQ-332 の4）。
4. `methodId` が見つからない・別の医療機関のもの・使わないにした渡し方なら、どれも同じ 409 `handover-method-unavailable`。日時はサーバーの時刻。
5. 同じ `requestId` の送り直しは、行があれば 200 を返し、渡せる状態を確かめ直さない（記録できた事実を答える）。**200 は「今も渡してよい」という意味ではない**ので、画面は文書を読み直してから、渡してよいかを出す（20.9）。

確かめで止まるのは「これから渡す」記録である。紙を渡した後に記録しようとして、その間に出所が変わっていれば、渡した事実を記録できない（14節の3。#1153 で決める）。画面は、渡す前に記録する流れにする（16節の5）。

交付の記録がある受付も取り消せる（交付は取り消せないので、止めると行き止まりになる）。交付の記録は取消した受付を指したまま残る。

### 6.10 交付の状態と見直しの時期

版ごとの状態は事実の行から決める：

| 状態 | 条件 |
| --- | --- |
| `not-handed` | 交付の行がない |
| `handed` | 交付があり、今の版で、取消していない |
| `corrected-after-handover` | 交付があり、より新しい版がある |
| `cancelled-after-handover` | 交付があり、文書が取消された |

訂正の版は、交付の行がないので「未交付」になる（REQ-332 の5）。

**渡し忘れの件数**（患者の単位。7.1 の `counts`。サーバーの1つの関数で数える）：1つの文書は、次のどちらか一方に1回だけ数える。

| 件数 | 数えるもの |
| --- | --- |
| `undelivered`（未交付） | 取消していない文書で、**今の確定版**に交付の行がないもの。渡せない版（訂正中・出所が変わったなど）も数える |
| `undeliveredPreviousEncounters` | 未交付のうち、文書の受付が今日でないもの（7.1 の `isToday` が偽） |
| `inProgress`（書いている途中） | 未交付に数えない文書で、生きている下書きがあるもの。第1版の下書きと、**渡した版を訂正している途中の下書き**を含む（後者を落とすと、訂正中のまま忘れられる。HZ-599） |
| `needsAttention`（対応が要る。医師にだけ返す） | 文書ごとの `needsAttention`（下）が真のもの。null の文書（出所を読めない）が1件でもあれば、数でなく **null**（分からない） |

- **受付ごとの下書き** `draftsByEncounter`（医師にだけ。26.2。#550 の E2a）：生きている下書き（新しい文書・訂正の下書き。書き手を問わない）の数を受付ごとに。`inProgress` と違い、未交付に数えた版の訂正中も含む。診察画面が「この受付の書きかけ」を出すためのもので、渡し忘れの件数には足さない。
- `not-handed` の行をそのまま数えない。置き換えられた古い版・取消した文書の版まで入り、件数が膨らむため。
- `needsAttention` は未交付と重ねて数えてよい（別の軸。訂正を始めれば消える）。渡した古い版・取消した文書に付いた印は、画面の操作で消せないので件数に入れず、一覧の行（6.7）と結び付けの取消の知らせで見せる。

**文書ごとの `needsAttention`**（真・偽・null。医師にだけ）：今の確定版について、6.8 の関数が返した**当たった条件の全部**から、上から順に決める。`handoutBlock`（最初の1つ）からは決めない。

| 順 | 条件 | 値 |
| --- | --- | --- |
| 1 | 確定した版がない、文書が取消されている、訂正の下書きがある | 偽（出所は見ない） |
| 2 | 出所を読めない差し込みがある（6.8 の表の5） | **null**。別の患者の値だったかを、確かめられない |
| 3 | 未交付の版で、生年月日の変化・出所の変化・結び付け直した結果の未確認（6.8 の表の7）・確かめていない知らせのどれかがある | 真 |
| 4 | 交付済みの版で、下の2つ**のほかに**、出所の変化・結び付け直した結果の未確認・確かめていない知らせのどれかがある | 真 |
| 5 | どれにも当たらない | 偽 |

- 交付済みの版で数えないのは、次の2つだけ（両方が重なったときも数えない）。どちらも、渡し終えた過去の文書がまとめて「対応が要る」になり、本当に対応の要る「別の患者の値だった」が埋もれるため。印は一覧の行に出る（6.7）。
  - **病名の `superseded` で、誤りの訂正を含まないもの**（`correctedSince` が偽。転帰・疑い・主病の更新）。訂正を含めば数える（渡した紙の病名が誤りだった）。処方の `superseded` は訂正だけなので、いつも数える。
  - **生年月日の変化**。直すのは登録の誤りで、その患者に渡した文書のすべてに当たる。未交付の版は数える（渡せず、訂正が要る）。
- 上の2つと、ほかの出所の変化（別の患者の値・訂正・取消）や確かめていない知らせが重なれば、数える。
- null を 0 や偽に読み替えない。読めない間に「対応が要る文書はない」と見せると、別の患者の値を渡した文書に気づかない（HZ-589）。`undelivered`・`undeliveredPreviousEncounters`・`inProgress` は出所に頼らないので、読めないときも数を返す。

**見直しの時期**：その患者の、取消していない療養計画書ごとに**最初に**交付した日（どの版でも。日本の日付）を取り、そのうち最も新しい日と、今日までの経過（月と日）を返す。同じ計画を渡し直した日や、誤字を直した版を渡した日では数え直さない（見直していないのに時期が先に延びるため）。経過は「交付日に N か月を足した日が今日以前になる最大の N」と残りの日数（月末は暦の足し算の決まりに従う）を、日付を引数で受ける1つの関数で計算する。設定があり「交付日＋設定の月数 ≤ 今日」なら `highlight: true`。設定がない・読めないときは `highlight: false` で、読めないときは `settingUnreadable` を返す。交付の記録がなければ `null`（「交付の記録なし」）。取消した文書の交付は数えない（別の患者に作った文書の交付で、見直しが先に延びない）。検査値・病名は使わない。

## 7. API

本文の知らない項目は 400。409 は中身を返さない（例外は2つで、どちらも値・氏名を含まない：6.9 の `version-not-printed` の版の番号と、7.4.1 の順6の `quotationIds`）。文書を指す口は、読み（クエリ）も書き込み（本文）も `patientId`・`encounterId` を必ず受けて照らす（6節の冒頭）。患者の情報を返す応答は 9.1 に並べ、すべて `IPatientAccessAudit.OpenAsync`（今日の受付は患者で決める。`accessReason`）を通し、`no-store` にする。並べていない口は、ID・番号・状態の符号だけを返す。

### 7.1 文書

| API | 権限 | 要点 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/documents` | `document.write` | 6.2。`requestId`・`patientId`・`templateId` |
| `GET /api/documents/{id}` | `document.print.view` | 返す項目は 8.1。医師：今の版の中身、交付・印刷の記録、印と補い（6.7）。書き手には自分の下書き（`revision` と中身と知らせを1つの応答で。書き込みと同じ文書のロックの下で読み、`revision` と中身はいつも同じ保存のものにする。ずれると、見ていない中身を確定できる。6.5）。ほかの医師には下書きがあること・書き手・最後の保存の日時 `lastSavedAt` だけ。`handoutBlock` が null なら、**医師にもほかの職員にも** `paper`（`handout` と同じ部品で組み立てた行と枚数。文書の番号と出力日時は null）を返す。画面は、渡す紙の中身と枚数を自分で組み立てない |
| `GET /api/documents/{id}/source-candidates` | `document.write` | 6.3。`before`（続き） |
| `PUT /api/documents/{id}/draft`、`POST …/draft/copies`、`…/draft/discard` | `document.write` | 6.4・6.6 |
| `GET /api/documents/{id}/copy-sources` | `document.write` | 写す元の候補と中身（並べて見る。REQ-331 の8） |
| `POST /api/documents/{id}/finalize`、`…/corrections`、`…/cancellation`、`…/acknowledgements` | `document.write` | 6.5〜6.7 |
| `GET /api/documents/{id}/versions`、`…/versions/{versionId}` | 一覧は `document.print.view`、古い版の中身は `document.write.view` | 状態・確定した医師・日時。訂正の理由は医師だけ（8.1）。別の文書の版は 404。古い版の中身の応答には、`documentId`・`patientId` と `copyPaper`（この版をいま写しとして刷ったときの紙。`fields` と同じ1回の読みから作る）を足す。未確認の結果がある版・元を読めない版でも返す。`GET /api/documents/{id}`・`…/versions`・一覧には入れない |
| `POST /api/documents/{id}/prints`、`…/handovers` | `document.print` | 6.8・6.9 |
| `GET /api/patients/{patientId}/documents?kind=` | `document.print.view` | REQ-332 の6 の一覧（作った日・回・版・確定した医師・交付）、版ごとの印（6.7）、REQ-333 の経過、中身なしの下書き・訂正中。窓口で渡す紙を探すのも、この一覧。`kind` で行を絞っても、`counts` は患者の全部の文書で数える（絞った数を返すと、`document-counts` と食い違う）。項目は下の表と 8.1 |
| `GET /api/patients/{patientId}/document-counts` | `document.print.view` | 件数だけ（6.10 の `counts`）と `patientId`。医師には `carePlanReview`（一覧の同じ名前の項目と同じ値。診察画面の「直前の交付」。26.2）も。文書を見ていない画面（左の列・会計連携・処方箋）が、渡し忘れを知らせるために読む。一覧と同じ関数で数える。閲覧の記録は、対象の種類を分けて残す（9.1） |

患者の一覧の応答：

| 所 | 項目 |
| --- | --- |
| 先頭 | `patientId`（サーバーが決めた値） |
| 先頭 | `todayEncounters[]`：この患者の今日（日本の日付）の、取消でない受付。受付の時刻の順。`encounterId`・`acceptedAt`・`departmentName`（交付の窓で、渡す受付を選ぶ） |
| 先頭 | `counts`（6.10。`needsAttention` は数か null で、医師にだけ。`draftsByEncounter` も医師にだけ） |
| 文書ごと | `encounter`：`encounterId`・`acceptedAt`・`serviceDate`・`isToday`・`departmentName`。`isToday` はサーバーが診療日と日本の日付で決める |
| 文書ごと | `draft`（なければ null）：`kind`（`new`・`correction`）・`authorName`・`lastSavedAt`・`isMine`。全職種に返す（中身は返さない。「今書いている」と「前から忘れられている」を見分け、誰に聞くかが分かるように） |
| 文書ごと | `needsAttention`（真・偽・null。6.10 の定義。医師にだけ） |
| 確定した版ごと | `handoutBlock`（文字か null）：6.8 の表の符号のうち、表の順で最初に当たる1つ。**6.8 の関数をそのまま呼び、一覧のための判定を別に書かない。** `document-source-unreadable` でも一覧は 200 で返し、行を落とさない |

受付ごとの文書の一覧の口は作らない。画面が使わず、前の受付の未交付が落ちる一覧を残すと、次の画面がそちらから数えうる（PR #1151 の臨床安全 R3）。1つの受付の文書は、この一覧を `encounter.encounterId` で絞って出す。

### 7.2 様式（`settings.read`・`settings.update`）

`GET /api/document-templates`（`document.write` の職員には使っている様式だけ）、`POST /api/document-templates`、`POST …/{id}/versions`、`PATCH …/{id}`、`GET /api/document-templates/lab-items`。一覧の様式には、今の版を作った時刻 `versionCreatedAt` を付ける（E2c で足した。作った人は返さない）。

### 7.3 渡し方・設定（`settings.read`・`settings.update`）

`GET`・`POST`・`PATCH /api/document-handover-methods`（読みは `document.print` でも可）。設定の月数は今の設定の口（`ITenantSettingWriter`・`ITenantSettingListing`）に載せる。

- `settings.read` には全部を、`document.print` だけの職員には使っている渡し方だけを返す（様式の一覧と同じ）。
- 標準の `in_person`（窓口で手渡し）は使わないにできない（409 `handover-method-required`）。使える渡し方が1つもなくなり、渡したことを記録できなくなるのを防ぐ。ほかの渡し方は使わないにでき、過去の交付の記録には名前が出続ける。

### 7.4 記録の版の印刷（REQ-324 の3・5。Records）

`POST /api/records/{recordId}/versions/{versionId}/prints`（`patientId`・`encounterId`・`purpose`・`acknowledgedUnlinkedQuotationIds`・`accessReason`）。権限は新しい操作 `record.version.print` と `record.history.read.view` の両方。**医師だけ**とする【推測】：画面で読める職員でも、全部の版を院外へ出せる形にする操作は別で、文書の写し（`copy`）も医師だけだから。REQ-701 の表に行を足した（PR #1151）。

- どの種類の記録（医師の記録・追記・栄養指導の記録）の、どの確定した版も刷れる（古い版・取消した記録も）。下書きは版の ID を持たないので刷れない。枚数では止めない。
- 成功は 201 `{ printId, printedAt, paper }`。`Cache-Control: no-store`。冪等キーは持たない：送り直すと印刷の行と監査が2件になるだけで、害がない。
- 「ファイルへの出力」は、ブラウザの「PDF に保存」でこの紙を保存する。REQ-324 の2の後半（2つの版の違いを並べる）は #1152 で作る。

#### 7.4.1 確かめる順

| 順 | 確かめること | 応答 |
| --- | --- | --- |
| 1 | 操作の権限 | 403。何も読まない |
| 1の2 | 本文の形：目的がある・知っている符号、`patientId`・`encounterId` がある、ID の書式、知らない項目がない | 400。拒否の記録も残さない |
| 2 | 記録があり、版がその記録のもの | 404（別の記録・別の医療機関・見つからない版を分けない） |
| 3 | 本文の `patientId`・`encounterId` が、記録の患者・受付と同じ | 409 `record-context-mismatch`（記録のほかの口と同じ符号。文書の `document-context-mismatch` ではない）。拒否の記録（`output.printed` の「拒否」。対象は記録） |
| 4 | 開く理由（`OpenAsync`。対象は記録の版） | 403 `access-reason-required` |
| 5 | 検査結果の引用に、出所を読めないもの（`unknown`）がない | 503 `quotation-source-unreadable`（記録の側に既にある符号）。止めるのは印刷だけで、引用を返す読みは今までどおり `unknown` で 200 |
| 6 | 検査結果の引用に、**取消で疑いが出た後に、まだ確認されていないもの**がない（結び付け直した報告と、同じ検体かもしれない別の報告が取り消された報告。7.4.2） | 409 `lab-result-unreviewed` |
| 7 | 別の患者の値だった検査結果の引用を、医師が1つずつ確かめた（7.4.2） | 409 `copy-unlinked-unacknowledged` |

- 目的を順3より前に見るのは、順3の拒否の記録（`output.printed`）が目的を必ず持つため。後に見ると、目的のない本文が患者・受付も違うときに、409 でなく 500 になり、拒否の記録も残らない。
- 2〜7 で止まれば、印刷の行も、成功の `output.printed` も残さず、紙の中身を返さない。5・7 の応答は符号だけにする（文書の 6.8 と同じ。画面は版を読み直して示す）。6 は、当たる引用の `quotationIds` も返す（ID だけ）。版を読み直しても `current` で印がなく、どの結果を確認すればよいか分からないため。
- 今の基本情報は1回だけ読む（6.8 と同じ）。

#### 7.4.2 検査結果の引用の確かめ

引用1つごとに、`QuotedLabValueState`（引用メモ 4.2）から次で決める。記録の版の引用は、確定のときに患者の今の値だったものだけなので、`current` は「今も同じ値」を表す。

| 引用の今の状態 | 扱い | 紙に刷る状態の段 |
| --- | --- | --- |
| `current`・`superseded` で、**疑いの取消があり**（下の (a) か (b)）、`ReviewedOnLiveLink` が偽 | **止める**（順6）。医師の誰かが検査結果を確認すれば刷れる | 刷れないので出ない |
| `current`・`superseded` で、疑いの取消がない（確認が1つもなくてもよい） | 止めない。確かめも求めない | `current` はなし。`superseded` は「※出所が訂正された」 |
| `current`・`superseded` で、疑いの取消があるが `ReviewedOnLiveLink` が真 | 止めない。(b) のときは、刷る前の窓で医師に知らせる（下） | 上と同じ |
| `withdrawn`（結び付けが取り消されたまま） | `acknowledgedUnlinkedQuotationIds`（`quotationId` の一覧。引用メモ 7.3）が、当たる引用と**ちょうど同じ**でなければ止める（順7） | 「※別の患者の値だった」 |

**疑いの取消**は、次のどちらか。

- (a) **その報告**の、この患者への結び付けを、一度でも取り消している（`LastUnlinkedAt` がある）。
- (b) **同じ検体かもしれない別の報告**の、この患者への結び付けを、一度でも取り消している（`SameSpecimenUnlinkExists`。`lab-results-import.md` 6.4.1 の「A を取り消した後も残る X」）。別の報告が、この患者に結び付け直されていても真のまま。

(b) は D で `QuotedLabValueState.OfPatient` に足す真偽で、当たるかは `LabResultMatching.SameSpecimen` だけで決める。`GetStatesAsync` が既に読んでいる患者の取消の一覧から決まるので、照会は増えない。画面の印 `sameSpecimenUnlinked`（`LiveReportSummary`）をそのまま使わない：あちらは、別の報告が結び付け直されると偽になる。結び付け直しだけでは疑いは解けない（(a) と同じ理由）。

- **(b) で止まったときも、結果を確認すれば刷れる**。確認の窓 LC には、別の報告の取消の理由・職員・日時が出る（`previousUnlinks`。結び付け直されたものも、そのことを添えて出る）ので、確認した医師は疑いを見ている。採り直した正しい検体でも、未確認なら止まる。
- **(b) で、もう確認されているとき**は止めない。その確認が取消の前か後かは、時刻では決められず（`linked_at`・`unlinked_at` は確定の順と逆になりうる）、確認済みの値は確認し直せない（409 `already-reviewed`）ので、止めると行き止まりになる。代わりに、次の2つで刷る医師に知らせる。
  - **刷る前**：1つの版の読み（`GET /api/records/{recordId}/versions/{versionId}`）の検査結果の引用に、真偽 `sameSpecimenUnlinkExists` を足す。`record.version.print` を持つ職員（医師）にだけ返し、ほかの職員の応答には項目ごと入れない。画面は印刷の窓で使う（20.18 の7）。`withdrawn`・`unknown` では偽。
  - **刷った後**：7.4.4 の取消の知らせが、刷った医師にも出る（窓を開いた後に取り消されたときも）。出ないのは、その取消を既に既読にしている医師だけ。
- `current`・`superseded` で取り込めていない訂正があれば、「※取り込めていない訂正あり」も刷る（止めない）。
- `ReviewedOnLiveLink` の決め方は 6.8 の表の7と同じ（今の値はその値の版、訂正された値は結び付けで見る）。(a) に要る項目は C までに揃っている。
- **予診の引用は、どれでも止めない**。`withdrawn` は、その患者の予診の取消で、別の患者の値ではない。紙には「※出所が取消された」と出る。`acknowledgedUnlinkedQuotationIds` に入れると 409（余分）。
- 記録の引用の状態に `unlinked` はなく、検査結果の `withdrawn` が結び付けの取消に当たる（引用メモ 6.5。`unlinked` は Documents が読み替えた名前。6.7）。
- 「確認がまだない」こと、(b) の取消があったことは、紙に刷らない（値が変わった・誤りだったという事実ではない。6.8）。(b) は採り直した正しい検体にも当たり、消す操作がないので、刷ると正しい値の紙にずっと付く。

#### 7.4.3 紙の中身

応答の形は 6.8 の「紙の応答の形」、段の割り方と1ページの段の数は 20.11（文書と同じ部品）。

| 所 | 中身 |
| --- | --- |
| `title` | 種類と書いた職種：「診察の記録（医師）」「診察の記録の追記（医師）」「栄養指導の記録（管理栄養士）」。職種は記録の種類で決める（書いた職員の今の職種を引かない。後で変わりうる） |
| `versionText`・`patientNameLines`・`birthDateText` | 版の番号と、確定の時点の氏名・生年月日 |
| `copyText` | 状態。文書の写しと同じ文：「写し　最新」「写し　訂正済み（第3版に置き換え）」「写し　取消（2026/12/20）」、取消した記録の古い版は「写し　取消（2026/12/20。この版は第3版に置き換え）」。いつも入る |
| `registrationChangeText` | 氏名・生年月日の登録が確定の時点と違えば、文書の写しと同じ文 |
| `correctionText` | いつも null（前の版を使わない文は、渡す文書のためのもの。記録は、版の番号と状態で示す） |
| `lines[]` | 下の順。空の欄は空のまま刷る（「なし」と書かない） |
| 足 | `referenceText` は「患者番号 0000101」、`issuedText`・`pageText` は文書と同じ |

`lines[]` の順：診療日時 → 確定した職員と日時 → 第2版からは「訂正の理由あり（この紙には入っていません）」→ 追記なら、元の記録の日付と版 → 栄養指導なら、時間と形（版の中身。`nutrition-records.md` 5節）→ 元の記録なら「追記 2件あり（この紙には入っていません）」（取消していない、確定した追記の数。0件なら段ごと出さない。HZ-148）→ S → O → 引用（1件ごとに、項目・値・単位・測定か採取の日付と、状態の段）→ A → P。

- **訂正の理由・取消の理由の文は、どの目的でも刷らない**。どちらも自由な文で、ほかの患者のことを書きうる（8.1）。訂正の理由は、あることだけを刷る（取消は `copyText` に出る）。理由は23.1。
- 追記の本文・栄養指導の依頼も刷らない（この版の中身でない）。
- 職員の氏名は今の表示名（版は氏名の写しを持たない）。
- 文書の紙の割り方（ページ・頭の高さ・「（続き）」・見えない文字の扱い）は、C では Documents の `DocumentPaper` にある。D で Kernel へ移し、両方が同じものを使う（4節）。文書の紙の中身と `layoutVersion` は変えない。

#### 7.4.4 刷った事実と、結び付けの取消の知らせ

監査は `output.printed`（既にある操作。目的が必須。対象は記録の版）。加えて、**刷った事実を Records の表に残す**。監査だけでは、業務の画面から引けず、結び付けが取り消されたときに「紙が外に出ている」と知らせられない。刷ったときに残さないと、後から埋められない。

| 表（`records.`。どちらも確定版・保存期間あり。`zero_app` は SELECT、INSERT） | 列 |
| --- | --- |
| `record_version_print` | `id`、`version_id`・`record_id`（`record_version` への複合の外部キー）、`patient_id`（`clinical_record` への複合の外部キー）、`purpose`（`OutputPurpose` の符号の CHECK）、`layout_version`、`page_count`（1以上）、`printed_at`（`now()`）、`printed_by` |
| `record_version_print_lab_link` | `print_id`・`patient_id`（上の表への複合の外部キー）、`lab_report_id`、`lab_link_id`。主キーは**印刷と報告**（1つの印刷に同じ報告の行が2つ入らないことを DB で守る。生きている結び付けは報告に1つだけ）。その版が引用した検査結果の報告ごとに、**刷ったときに生きていた結び付け**を1行。刷ったときに取り消されていた報告は、行がない |

- どちらの表にも、5節の「共通」の決まりを当てる：`tenant_id` を持ち、行単位のセキュリティ（FORCE）をかけ、主キー・一意制約・外部キーは `tenant_id` を先頭にする。
- 生きていた結び付けは、`current`・`superseded` の `LinkNumbers` のうち番号が最も大きいもの（取り消さないと次の結び付けを作れないため）。
- 別の患者の値を確かめて刷ったことの列は持たない（確かめなしでは刷れず、その報告の行がないことから分かる）。

**取消の知らせに足すもの**（確認メモ 6.7・7.3 の `unlinkNotices`。相手と条件の正本は `lab-results-import.md` 6.4.1）

- **相手**：「その結び付けで確認した・対応を指示した医師」に、「**その結び付けが生きているときに、その報告を引用した記録の版を刷った医師**」を足す。同じ報告の、同じ患者への前の結び付けも数えること（#1199）、残っている送り直しの側にも当てること（#1145）は、確認した医師と同じにする。以下、A＝取り消した報告、X＝同じ検体かもしれないのに、同じ患者に残っている報告。
  - **直す所は2つ**（どちらも `IRecordVersionLabUses` の (2) から受け取った、刷ったときの結び付けを足す）。(1) `LinksInvolvingMeAsync` が返す結び付け。知らせの相手の判定と、既読の口（7.6）が使う。(2) `UnlinkNoticesForMeAsync` が、それより前に取消の候補を絞る SQL（`WITH mine`）。今は確認か指示をした患者だけに絞るので、(1) だけ直すと、刷っただけの医師には知らせが0件で、既読の口だけが通る。件数は一覧と同じ読みから数える。
  - 時刻では絞らない。刷ったときに見た結び付けの ID で決まるので、印刷と取消が重なっても漏れない。取り消されたまま、確かめて刷った紙では、相手にならない（紙に「※別の患者の値だった」と出ている）。
  - `reviewedAt` は null、`reviewedByMe`・`concernsMe` は偽のまま（刷ったことを、確認・指示と読ませない）。対応の「対応済み」の止めを外せる医師も広げない。
  - **なぜ自分に出ているか**を、知らせごとに `myInvolvement[]` で返す：`reviewed-or-instructed`（A か X の、今か前の結び付けで確認・指示した）と `record-printed`（A か X を引用した記録の版を刷った）の、当たるものを全部。ないと、画面は `reviewedAt` が null の医師を「前の結び付けで確認か指示をした」と書いていて（#1199）、刷っただけの医師にも同じ誤った文が出る。`basis` は、2つを合わせて今までどおり決める。
- **中身**：記録の版の並び `recordVersions[]` を、**知らせ（A の側）と、`remaining[]` の行（X の側）の両方**に置く。A の側だけだと、X を引用した紙を刷った医師に知らせは出るのに、その紙のことがどこにも出ない。

    | 置く所 | 出す版（その患者の、確定した版。古い版・取消した記録・刷っていない版も出す） | `copies[]` に数える印刷 |
    | --- | --- | --- |
    | 知らせの `recordVersions[]`（A） | A の値を引用していて、引用の結び付けがその結び付けか、引用がその取消より前のもの（文書の 6.7 と同じ条件）。または、その結び付けまでの番号を生きたものとして刷ったもの | A について、その結び付けか番号の小さい結び付けを生きたものとして刷った印刷（取り消した後に確かめて刷った紙を、連絡の要る紙に混ぜない） |
    | `remaining[]` の行の `recordVersions[]`（X） | X の値を引用しているもの全部。時刻でも結び付けの番号でも絞らない（X は今も結び付いていて、同じ報告の値は、どの結び付けのときに引用しても同じ検体の値） | X について、この患者への結び付けを生きたものとして刷った印刷の全部。A の取消の後に刷ったものも入る（X も違うと分かれば、同じく連絡が要る） |

  - 項目（両方同じ）：`recordId`・`versionId`・`versionNumber`・`recordType`・`serviceDate`・`finalizedBy`・`isCurrent`・`voided`・`copies[]`。`copies[]` は目的ごとに1行で、`purpose`・`lastPrintedOn`（誰かが最後に刷った日。日本の日付）・`myLastPrintedOn`（**読んでいる医師が**最後に刷った日。刷っていなければ null）。真偽にすると、ほかの医師の新しい日と並び、自分がその日に刷ったと読める。
  - 1つの版が A と X の両方を引用していれば、両方に出る。`myInvolvement[]` に `record-printed` があれば、知らせのどこかに `myLastPrintedOn` の入った行が必ずある。
  - **文書も同じ形にする**：`remaining[]` の行に `documentVersions[]`（項目は 6.7 と同じ）も置く。医師が X を確認して文書に差し込み、渡した後に A が取り消されると、今は知らせに、その文書を渡したことが出ない（PR #1237 のコードの「既存の問題」）。出す版の決め方は、上の X の行と同じ。**書きかけの下書きも出す**（24節の4）：X は今も結び付いているので、X を差し込んだ下書きは出所の印がないまま確定でき、書いている医師が気づく所がほかにない。
  - A と X の患者は同じなので、どの行も、知らせが既に閲覧の記録を残す患者のもの。別の患者・別の医療機関の版は出ない。
  - 値・4欄・理由は返さない。足すのは医師だけが読む `GET /api/lab-reviews/pending` だけで、対応の一覧（管理栄養士・医事職員も読む）には足さない（6.7 と同じ）。
  - 書きかけの下書きは出さない（確定が 409 で止まり、書き手に印が出る。引用メモ 6.3）。
- **引用した記録の書き手への知らせは、これで代えない**（引用メモ 15節の1。本番前）。

**書き出し**：2つの表を Records の部分に全部の列で足し、形の版を1つ上げる。古い版の書き出しは0件として読み、古い版を名乗ってファイルを持つものは拒む。取り込みで確かめること：版・患者が合う、刷った職員が**その時点で**医師、目的の符号、`lab_link_id` が実在し、その報告・その患者の結び付けで、報告がその版の引用にある（Orders の取り込みで見る）。**引用した検査結果の報告なのに、結び付けの行がない印刷は、その報告の、その患者への結び付けの取消が1つ以上あるときだけ通す**（引用は結び付きが生きているときに確定し、取消の行は消えないので、正しい書き出しは必ず当たる。細工や欠けで行が落ちると、後の取消が刷った医師に出なくなる）。同じ印刷に同じ報告の行が2つあれば拒む。取消の知らせの既読の照らし（`orders.lab_result_ack_not_reviewer`）に、同じ PR で刷った医師を足す（分けると、正しい書き出しを拒む）。拒まないもの：後で取り消された結び付け、後で職種の変わった職員、上の条件に当たる結び付けの行のない印刷（刷ったときに取り消されていた。後で結び付け直されていてもよい）。時刻の前後は比べない。

## 8. 権限（REQ-701 の表のとおり）

| 操作 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 管理者 |
| --- | --- | --- | --- | --- | --- |
| `document.write`（下書き・確定・訂正・取消・破棄） | ○ | × | × | × | × |
| `document.write.view`（下書き・古い版の中身、写しの印刷） | ○ | × | × | × | × |
| `document.print`・`.view`（今の版の印刷・交付、一覧） | ○ | ○ | × | ○ | × |
| `record.version.print`（記録の版の印刷。7.4） | ○ | × | × | × | × |

- `document.write`・`record.version.print` は `PhysicianOnlyOperations` に入れる（REQ-701 の2。どの設定でも広げられない）。看護師・医事職員の代行入力の△は、REQ-307 を作るときに別の操作で足す。
- `copy` の印刷は `document.print` と `document.write.view` の両方なので、医師だけ。`document.print` だけを持つ看護師・医事職員は、口の権限を通った後に処理の中で断る（403）。口の認可の仕組みの外なので、拒否の記録と監査 `authorization.denied` を処理の側で1件ずつ残す（9.2。REQ-701 の5）。REQ-701 の表では「確定した文書の印刷」と別の行「文書の写しの印刷」に分けた（古い版・取消した版の中身を含む紙で、窓口で渡す紙ではないため）。
- 候補の読み・差し込みは、出所の種類ごとの読みの操作（予診 `preinterview.record.view`、検査結果 `record.history.read.view`、病名 `disease.read.view`、処方 `order.confirm.view`）も確かめる。

### 8.1 医師でない職員に返す項目

看護師・医事職員に文書の中身を見せる理由は「紙を刷って渡す職員だから」なので（処方箋メモ 8.1 と同じ判断）、見せるのは**渡せる紙に載る中身だけ**にする。看護師は記録や病名を別の口で読めるが、文書の口では医事職員と同じにする（職種ごとの項目を2通りにしない）。下の決まりは「`document.write.view` を持たない職員」に当てる。

| 返すもの | 項目 |
| --- | --- |
| 一覧・版の一覧 | 文書と版の ID、種類、題、作った日、回、版の番号、状態（書きかけあり・確定・訂正中・取消）、下書きの書き手の氏名と最後の保存の日時（文書の中身ではない。誰に聞くかが分かるように）、受付（7.1 の `encounter`・`todayEncounters`）、確定した医師・日時、`handout` の印刷と交付（日時・職員・渡し方）、渡せない理由の**符号だけ**（`handoutBlock`）、氏名・生年月日が変わった印と今の基本情報の版の ID（6.7。どちらも患者の口で既に読める範囲）、件数（`needsAttention` を除く）、REQ-333 の経過 |
| 文書を開いたとき | 上の項目と、**渡せる状態の確かめ（6.8）を通る今の版だけ**、`handout` と同じ部品で組み立てた紙の中身。通らなければ中身は返さず、`handoutBlock` の符号だけ |
| 取消した文書 | 一覧の項目と、取消したこと・日時・職員だけ（中身と理由は返さない） |

**返さないもの**（医師だけ）：下書き・古い版・取消した版の中身、訂正・取消・破棄の理由（自由記述で、別の患者のことを書きうる）、写し（手で直す前の値）と「差し込み・手で直した・手で入れた」の区別、出所をたどる ID、出所の状態（`sourceState`・`copiedSourceState`・`blockedCorrection`・`linkReviewMissing`）と新しい値、写した元、知らせとその確かめ、`needsAttention`、受付ごとの下書きの数 `draftsByEncounter`、件数の口の `carePlanReview`（一覧の REQ-333 の経過は返す）、検査結果の差し込みの報告の ID `reportId`、写しの印刷と目的、写しの紙 `copyPaper`。項目を隠すのでなく、応答に入れない。「別の患者の値だった」ことも、窓口には `document-source-changed` に含めて返す（渡さないことと医師に頼むことは伝わり、別の患者のことを窓口に知らせない）。

## 9. 監査

### 9.1 患者の情報を返す応答

書き込みの応答と送り直しの 200 も数える。ここに並べた口は、すべて `OpenAsync` を通し、`accessReason`（任意。読みはクエリ、書き込みは本文）を受けて渡す。理由が要るのになければ 403 `access-reason-required` で、文書・下書き・印刷の行も残らない（`OpenAsync` は、その行と同じ作業の単位で呼ぶ）。

| 口 | 返す患者の情報 |
| --- | --- |
| `GET /api/documents/{id}`、`…/versions`、`…/versions/{versionId}` | 文書の中身・状態。版の読みは写しの紙 `copyPaper` も（印刷の記録は残さない） |
| `GET /api/documents/{id}/source-candidates`、`…/copy-sources` | 予診・検査結果・病名・処方の候補、前の文書の中身 |
| `GET /api/patients/{patientId}/documents` | 文書の一覧と交付 |
| `GET /api/patients/{patientId}/document-counts` | 文書の件数。医師には直前の交付日と、受付ごとの下書きの数も。閲覧の記録の対象の種類を `patient_document_counts` に分ける |
| `POST /api/documents/{id}/prints` の 201 と、送り直しの 200 | 紙の中身 |
| `POST /api/records/{recordId}/versions/{versionId}/prints`（7.4） | 記録の版の中身 |

**件数だけの読みを分ける理由**：左の列・会計連携・処方箋は、患者を開くたびに件数を読む。文書の一覧と同じ種類で残すと、文書を見ていない職員の記録が大量に混ざり、のぞき見を後から調べるときに、本当に開いた記録が埋もれる（自動の読み直しを分けた `patient_allergies_refresh` と同じ考え）。記録そのものは残す。

- **種類を分けても、除いてよい理由にはしない**：監査の検索・出力・抽出（時間外の閲覧・大量の閲覧など）では、`patient_document_counts` も人の閲覧と同じに数え、除く条件を作らない（`patient-background.md` の `*_refresh` と同じ決まり）。除くと、この口を直に呼んで多くの患者を順に調べても、抽出に出ない。
- **画面は、患者を開いたときの理由を付けて読む**（20.6 の5）。理由が要るのに付けずに読むと、中身を返さなくても拒否の記録が1件残り、患者を開くたびに積もって、本物の拒否が埋もれる。

ほかの書き込み（作成・保存・前回の写し・破棄・確定・訂正の開始・取消・確かめ・交付）の応答は、ID・`revision`・版の番号・時刻・欄の符号だけで、患者の情報を返さない。中身は `GET /api/documents/{id}` で読み直す（そこで理由と閲覧の記録がかかる）。返す項目を足すときは、この表に入れてからにする。

### 9.2 操作の記録

| 符号（新） | 対象 | いつ |
| --- | --- | --- |
| `document.draft_created`・`draft_saved`・`draft_discarded` | 文書 | 6.2・6.4・6.6 |
| `document.previous_copied` | 写した元の版 | 6.4 |
| `document.finalized`・`correction_started`・`cancelled` | 版・文書 | 6.5・6.6 |
| `document.notices_acknowledged` | 版 | 6.7 の確定の後の確かめ（確定のときの確かめは `document.finalized` に含む） |
| `document.source_denied`（拒否） | 文書 | 別の患者の値（保存・確定）・写した元、患者・受付の照合の違い（読みと書き込み） |
| `authorization.denied`（拒否。既にある） | なし（文書を読む前なので、要求の患者・文書の ID も入れない） | 看護師・医事職員の写しの印刷（8節）。`access.authorization_denial` にも、操作 `document.write.view` で1行残す。口で断る職員と同じ2つの記録で、要求の取り消しとは切り離して書く |
| `document.printed` | 印刷の行 | 6.8 の `handout`。`copy` は `output.printed`（目的つき） |
| `output.printed`（既にある） | 記録の版 | 7.4。患者・受付の照合の違いは、同じ符号の「拒否」（対象は記録、目的つき） |
| `document.handed_over` | 文書（REQ-332 の7。どの版かは交付の行からたどる） | 6.9 |
| `document.template_saved`・`document.handover_method_saved` | 様式の版・渡し方 | 患者なし |

患者 ID は文書の行から取る。文書の中身・理由・出所の患者の ID を、監査・ログ・409 に入れない。`content_sha256`・`composed_sha256` は患者の値から作るので、応答・ログ・409 に出さない（処方箋の `previewDigest` と同じ扱い）。対象の種類（9.1 の `patient_document_counts` を含む）を `audit-integrity-chain.md` 12.3 に足す。

## 10. 失敗したとき・誤って使われたとき

| 場面 | 扱い |
| --- | --- |
| 別のタブで別の患者を開いたまま保存・確定・印刷・交付 | 409 `document-context-mismatch`、拒否の記録、何も書かない |
| P1' の値・療養計画書の ID を送る | 409 `…-not-of-patient`、拒否の記録、下書きは変わらない |
| 保存した後に予診が訂正された・結び付けが取り消された | 確定が 409。欄を示し、差し込み直すか外す |
| 確定・交付の後に、結び付けが取り消された | 版は変わらない。一覧と版に「別の患者の値だった」。確認した医師の知らせに文書の版が出る。**印刷（送り直しを含む）と交付は 409**。医師が訂正か取消を決める |
| 結び付けの取消の後、同じ患者へ結び付け直された | 医師が結び付け直した結果を確認するまで、印刷（**写しも**。送り直しを含む）と交付は 409 `lab-result-unreviewed`。確認の前にもう一度取り消されれば `document-source-changed`（6.8） |
| 検査結果を引用した記録の版を刷った後に、その結び付けが取り消された | 刷った医師・確認した医師の知らせに、版と、写しの目的・日が出る（7.4.4）。結び付け直した後は、医師が確認するまで、その版を刷れない（7.4.2） |
| 記録に引用した検査結果 X と、同じ検体かもしれない別の報告 A の結び付けが取り消された | 刷った後なら、刷った医師の知らせの、残っている報告 X の行に、版と写しの目的・日が出る（7.4.4）。刷る前なら、X が未確認の間は 409 `lab-result-unreviewed`、確認済みなら印刷の窓で知らせて刷れる（7.4.2） |
| 写した元の計画が、後で取消された（別の患者の目標だった） | その計画から写した文書に、確定の後も知らせが出る。医師が確かめるか訂正するまで、印刷と交付は 409 |
| 二度押し・結果が分からない送信 | 同じ `requestId` で同じ結果。別の `requestId` の2つ目の確定は 409 |
| 2人の医師が同時に訂正を始める | 同じ試みの番号になり、主キーで片方が 409 |
| 訂正の下書きを破棄した後に、もう一度訂正する | 次の試みとして始められる |
| 確定の窓や書く画面を開いたまま、別の画面でその下書きが確定・破棄され、訂正の下書きが始まった | 保存・写し・確定は、`revision` が偶然同じでも 409 `no-open-draft`。訂正の下書きは変わらない（6.4 の1。#1306）。画面は 26.7 |
| 確定の応答が届かず、同じ `requestId` で送り直す | 200 で同じ版（「確定済み」の 409 にしない） |
| 刷った後・渡す前に医師が訂正を始めた・終えた | 交付が 409（訂正中・古い版） |
| 確定した後・刷った後に、患者の氏名が変わった | 印刷（送り直しを含む）と交付が 409 `patient-demographics-changed`。渡す職員が確かめれば通る。紙は確定の時点の氏名のまま（6.8） |
| 確定した後・刷った後に、患者の生年月日が直された | 印刷（送り直しを含む）と交付が 409 `patient-birth-date-changed`。職員の確かめでは通らない。医師が訂正の版を作る（6.8） |
| 交付の応答が届かず、送り直すまでの間に出所が変わった | 送り直しは 200（記録はできている）。画面は文書を読み直し、渡せないなら「渡さないでください」と出す（6.9 の5、20.9） |
| 印刷の画面で取りやめた | 印刷の記録は残る（サーバーは紙を知らない）。もう一度刷れる。交付の記録は別なので、渡したことにはならない |
| 交付を誤って記録した | 今は直せない（14節の3） |
| 書き手の医師が不在 | 別の医師が破棄・訂正・取消できる |
| 検査結果・病名の側を読めない | 差し込みを足す保存・確定・渡すための印刷・交付は 503。文だけの保存はできる。読みは `unknown`。一覧と件数の `needsAttention` は null（0件に見せない。6.10） |
| 別の医療機関の ID | 404、出所の ID なら `not-of-patient` |

## 11. 書き出し・取り込み（`tenant-export.md` に節を足す）

5.1 のすべての表を、本体の書き出しの部分 `documents` として全部の列で書き出す（患者の診療の文書と交付の記録で、欠けると記録の欠けになる）。`setting` だけは `setting_change` から作り直す。形の版は実装の時点の main の次（2026-12-24 の時点の最新は32）。古い版の書き出しは文書0件として読み、古い版を名乗って文書のファイルを持つものは拒む。取り込みの順は orders の後。

入れる順（封のトリガーを外さずに入る順）：

1. 様式の欄など → 様式の版。渡し方、設定。
2. **文書ごとに**：文書 → 版の番号・試みの順に「下書き（確定の印なし）→ 下書きの中身 → 破棄 → 版の中身 → 版 → 確かめた知らせ → 確定の印」→ 印刷 → 交付 → 取消。

段ごとに全件を入れない。訂正の下書きは一つ前の版を、次の試みは前の試みの破棄を指すので、文書の中を順に進めないと正しい書き出しが入らない（記録の `RecordsPortability` の `InsertRecordAsync` と同じ）。文書どうしの順は問わない：文書をまたぐ参照は前回の写しの外部キーだけで、互いに写し合えるので順では解けず、照らしをコミットまで遅らせてある（5.3）。

書き出しは、その医療機関の行だけを出す。取り込みで照らす相手（受付・患者・出所・写した元・様式の版・基本情報の版など）は、どれも取り込み先の医療機関の行の中だけで探す。別の医療機関の行を指すものは、見つからない ID と同じに拒み、見分けられる理由を返さない。

取り込みで確かめること（1つでも反すれば全体を拒む）：

| 番号 | 確かめること |
| --- | --- |
| X1 | 文書の患者が受付の患者。下書き・版・差し込み・印刷・交付の患者が文書の患者。交付の受付の患者も同じ。印刷・交付の `acknowledged_demographics_version` は、文書の患者の版 |
| X2 | 差し込みの出所が実在し、その患者の値で、写しが下の表のとおり出所と同じ |
| X3 | 血圧の上と下が同じ予診の版の、上（収縮期）と下（拡張期）。測定の一覧の組の行も同じ。一覧の、血圧の上だけ・下だけの行は拒まない（C より前に**差し込んだもの**にありうる。C より前の下書きは、その行を残したまま C の後に確定できる：保存（6.4 の2）は新しい差し込みだけを、確定（6.5 の3）は出所の状態だけを照らすため。紙には項目の名前つきの1行で出る） |
| X4 | 差し込みの項目・単位が様式の欄の対応と合う。様式の欄の決まり（6.1 と同じ関数）。渡し方に `in_person` の行があれば、使っている（7.3。標準の行は最初の読みで入るので、行がないことは拒まない）。`value_date` があるのは手で入れた値・手で直した値だけ |
| X5 | 版の中身が、確定した下書きの中身と同じ。版の番号が欠けない。`content_sha256` が、その行の `content_schema` の形で作り直した値と同じ。知らない `content_schema` は拒む |
| X6 | 確定・訂正・取消・破棄の職員がその時点で医師。知らせを確かめた職員も、確かめた時点で医師。印刷・交付の職員が、**刷った・渡した時点で** `document.print` を持つ職種（今の職種で照らすと、後で管理者に変わった職員の交付があるだけで、書き出しの全体を拒む） |
| X7 | 写した元が、同じ患者（外部キー）の療養計画書の版で、同じ `field_key` の、写せる種類の欄。写した元をたどって輪にならない。確かめた知らせの版・欄・種類が合い、`observed_id` が、同じ患者の療養計画書の版か、差し込んだ報告の取り込めなかった訂正 |
| X8 | 患者の基本情報の版・医療機関の情報の版が実在する。`acknowledged_demographics_version` の版は、氏名が確定の時点と違い、生年月日が同じ。`not_printed_acknowledged` が偽の交付には、同じ版の `handout` の印刷の行がある（時刻は比べない）。**文書の入口で受けた文字の値**（文、理由、様式の題・欄の名前・選択肢・単位）に、API と同じ文字の検査。**写しの列**（差し込みの項目の符号・名前・値・単位・文、欄の値、`physician_name`）には、この検査をかけない：元の入口（処方の補足、測定の項目の名前、職員の氏名）は、見えない文字や行の区切りも受け付けるので、正しい書き出しの全体を戻せなくなる（PR #1187 のコード M1）。差し込みは X2、欄の値は X4（手で入れた値の形か、差し込みと同じ）と X5 で守り、DB に入らない文字（NUL、対でないサロゲート）だけを拒む。**設定を変えた理由**（`setting_change.reason`）も同じ扱いにする：入口は職員の設定の共通の口で、長さ（前後の空白を除いて1〜500字）だけを見るので、タブ・CRLF・ゼロ幅の文字の入った理由が正しい操作で残り、追記だけの行なので後から直せない（PR #1226 のコード M1）。長さは取り込みでも見る |

X2 で照らす項目：

| 出所 | 照らす | 照らさない（細工しても見つけられない） |
| --- | --- | --- |
| 予診 | 患者、予診の版、値（項目の桁で書いた文字）、単位、測った日時、記録した職員。項目の名前は、その項目がこれまでに持った名前のどれか | 差し込んだ時に今の版だったか |
| 検査結果 | 報告、結び付けの患者（取り消した結び付けでもよい）、値の版の番号、検査会社の ID、項目の符号と名前、値、単位、採取日 | 差し込んだ時に今の値・確認済みだったか。検査会社の名前（写しに持たない） |
| 病名・処方 | 版の患者、版の番号、確定した日時。文は、`text_schema` が今の作り方の版と同じときだけ | 前の作り方の版で作った文の文字。知らない `text_schema` は拒む |

- **拒まないもの**：古い版・取消した文書の印刷と交付、出所が訂正・取消・結び付けの取消になった差し込み（交付済みでも）、結び付け直した後にまだ確認されていない検査結果の差し込みと、その版の印刷・交付、後で職種の変わった職員の印刷・交付、使わないにした渡し方の交付、確かめていない知らせのある版の印刷と交付、確定の後に氏名・生年月日が変わった患者の文書の印刷と交付、取消した文書・古い版から写した欄、日付のない手入力の値、差し込んだ後に名前の変わった検査会社・測定の項目、見えない文字の入った処方の補足・測定の項目の名前・職員の氏名の写し、取消した受付を指す交付、上限を同時の作成で超えた件数。どれも正しい操作の後にできる。時刻の前後は比べない（別々のトランザクションの `now()` は逆順になりうる）。
- `composed_sha256` は照らさない（組み立てのコードは版で変わる）。`physician_name` は、確定した職員の今の名前と違っていても拒まない（後から変わりうる）。細工された名前は見つけられない（残る危険）。`unlinked_sources_acknowledged` が真でも、今 `unlinked` の行がないことは拒まない（同じ患者へ結び付け直すと、正しい操作でそうなる）。
- 出所の確かめのため、Records・Orders に「取り込んだ差し込みを照らす」公開の口を足す（4節の読みの口と同じ規則。古い版・取り消した結び付けも引ける形）。

## 12. 医療機器プログラムの見通し

値の転記・前回の写し・交付日からの経過（事務的な条件）だけで、REQ-331 の医療機器プログラムの見通し（非該当側）のとおり。目標との比較、病名からの主病の自動選択、値からの指導の提案を持たない。候補の表示にも、基準範囲との比べ（`referenceComparison`・`labFlag`）を**出さない**（患者に渡す文書を作る場で、値の良し悪しを示す印を置かない。CASE-01-S6）。

## 13. どう確かめるか

### 13.1 実装の前に書く受入テスト（`qa`。実DB。リスクA）

受入テストの実装前の確かめは臨床安全の担当1人。太字は、抜けていれば必ず足してもらう重要な条件。

| 番号 | 確かめること |
| --- | --- |
| DOC-01 | 様式：欄の全種類で作れる。**`patient_identity` のない・2つの様式を API が拒み、`zero_app` の直接の INSERT も拒まれる**。版を足しても、前の版で確定した文書と書きかけの下書きが変わらない。使わない様式では新しい文書を作れない。渡し方の標準の3つは消せない |
| DOC-02 | **患者の照合（書く側。S5）**：P1 の下書きに P1' の予診・検査結果・病名・処方の ID、別の医療機関の ID、見つからない ID を送ると、どれも同じ 409 で、欄・`revision` が変わらず、拒否の記録が残る。正しい欄の変更が混ざっていても何も書かない。**P1 の下書きの欄の写した元を P1' の版にする行を、`zero_app` が直接書いても、コミットで DB が拒む** |
| DOC-03 | **患者の照合（読む側）**：候補・写す元の候補・患者の一覧（`encounter`・`todayEncounters` を含む）・件数に P1' のものが出ない。`patientId` だけを P1' に替えた読みは、**`patientId` を受けるすべての読みの口**（文書・候補・写す元・版の一覧・版）で 409 と拒否の記録。`patientId`・`encounterId` のない読みは 400 |
| DOC-04 | 候補は今の版だけ。訂正前の値・取消した予診・結び付けを取り消した報告・取消した病名と処方・下書きの処方が出ず、送っても拒む |
| DOC-05 | **未確認の検査結果**は候補に `unreviewed` で出て、送ると 409。確認した後に差し込める。確認の後に訂正が届いて未確認に戻った報告も差し込めない |
| DOC-06 | 血圧：1つの予診の版から上と下が組で入る。上だけの予診は候補に出ない。上の欄に収縮期、下に拡張期。`zero_app` で上だけの行を拒む。**測定の一覧（C）**：血圧は上と下が組の1行で候補に出て、上だけ・下だけ・別の予診の版の上と下を送ると 400 `source-field-mismatch` で何も書かない。組で差し込むと、紙に「血圧 138/82 mmHg（日付 測定）」が1行で出る。血圧でない項目は今までどおり1つで差し込める |
| DOC-07 | 値：`7.45`・`152`・`7.40` が桁のまま入る。単位が違うと 400。身長の欄に体重、HbA1c の欄に別の項目・別の検査会社の同じ符号を送ると 400。**候補の行に出所の項目の名前（検査は符号も）が出る**：LDL という名前の欄に HDL の符号を対応させた様式（単位は同じ）で、候補の行と、差し込んだ後に医師が読む出所の写しに、欄の名前でなく HDL の名前と符号が返る |
| DOC-08 | 手で直した値：直すと `edited` になり、出所の値が並んで返る。元の値に戻すと差し込みに戻る。**差し込みの入れ替えと残る値**：(a) 外す、(b) 別の値へ入れ替える、(c) 手で直した後に外す、(d) 手で直した後に入れ替える、のどれでも、`value`・`value2`・`valueDate` を付けた保存は 400 で何も変わらず（写しと同じ値でも違う値でも）、付けない保存の後に前の値がどの列にも残らない。血圧の下だけを付けた場合も 400。**日付**：手で直した値・手で入れた値は、日付を入れなければ「日付なし」で返り、出所の日付が付かない。差し込みのままの値に `valueDate` を付けると 400。今日より後の日付は 400 |
| DOC-09 | 前回の写し：目標・重点・指導が写り、写した元が残る。値・主病・達成の状況は写らない。**P1' の療養計画書・古い版・取消した文書は拒む**。文のある欄は `overwrite` がなければ変わらない |
| DOC-10 | **確定（医師だけ）**：看護師・医事職員・管理栄養士・管理者、書き手でない医師は確定できず、設定でも許せない。確定した版の中身を `zero_app` で UPDATE・DELETE・行の追加ができない |
| DOC-11 | **確定の照らし直し**：差し込んだ後に、予診の訂正・取消、検査結果の訂正、結び付けの取消、病名・処方の訂正・取消のそれぞれで 409。差し込み直すと確定できる。手で直した値でも同じく止まる。**差し込んだ後に、同じ報告の別の項目だけが訂正されて報告が未確認に戻ると、差し込んだ値は今の値のままでも、確定は 409 `lab-result-unreviewed` で版ができない。医師が確認し直すと、差し込み直さずに確定できる。** **下書きの差し込みの行を DB で直接 P1' の値に替えてから確定すると、409 `document-source-not-of-patient` と拒否の記録になり、版ができない**（保存の照らしとは別に確かめる）。検査結果の側を読めないと、差し込みを足す保存と確定は 503、文だけの保存は通る。読みと保存が重なっても、応答の `revision` と中身は同じ保存のもの |
| DOC-12 | 確かめの知らせ：写した元の訂正・取消、取り込めていない訂正は、`acknowledged` が一覧とちょうど同じでなければ 409。確定した後の版に、確かめた知らせの行が残る。ページの上限を超える文書は 409 `document-too-long`、医療機関の情報がなければ 409 `facility-profile-missing`、記入日の欄のない様式は記入日なしで確定できる |
| DOC-13 | 訂正：理由は保存（`correctionReason`）で入り、空のまま保存でき、理由がないと確定できない（API と DB）。第1版の保存に付けると 400。記入日と回も保存で入り、読み直すと残る。別の医師が訂正でき、`finalized_by`・紙の氏名が訂正した医師。同時の訂正は片方だけ。**訂正の下書きを破棄 → もう一度訂正 → 確定できる**。生きている下書きがある間は、試みを足す行も次の版の下書きも `zero_app` の直接の INSERT で拒まれる。年齢は記入日の時点 |
| DOC-14 | 取消・破棄：理由が必須。取消した文書は印刷（`handout`）・交付・訂正・写しに使えない。別の医師が破棄できるが中身は返らない。版1の下書きを破棄した文書は、下書きを作り直せない |
| DOC-15 | 受付：生きている文書がある受付は取り消せず、種類 `document` が返る。破棄・取消の後は取り消せる。文書の作成と受付の取消を同時に送っても、取消の受付に文書が残らない。同じ受付に自分の書きかけの同じ種類の文書があれば 409 `open-draft-exists` |
| DOC-16 | **出所の印**：確定・交付の後に、訂正・取消・結び付けの取消が起きると、版の中身は変わらず、文書・患者の一覧・古い版のすべての読みで欄と状態が出る。結び付けの取消は `unlinked`。検査結果を読めないと `unknown`。**写した元の変化**：確定・交付の後に、写した元の療養計画書を取消す・訂正すると、文書・患者の一覧・古い版の読みに `copiedSourceState` が出る。2つ前の計画の取消も、1つ前を通って写した文書に出る。医師が確かめた後は出ず、その版から写した次の文書でも同じ知らせは出ないが、別の変化は出る。**取り込めていない訂正**：確定の後に検査会社の訂正が拒まれると、`sourceState` は `current` のまま `blockedCorrection` が出る。**渡した古い版**：第1版を交付し、第2版で差し込みを外した後に結び付けが取り消されると、患者の一覧の第1版の行に `unlinked` が出る。文書を取消した後でも出る |
| DOC-17 | 結び付けの取消の知らせに、その値を差し込んだ文書（確定・交付の有無）が出る。**第2版で外しても、交付した（刷った）第1版と、取消した文書の版は出る。** **紙が外に出たか（C）**：渡すための印刷・写し（目的ごと）・交付が、別の項目で出る（22.3 の K8）。 **確定 → 取消 → 同じ患者へ結び付け直し → 確認 → 取消のとき、2回目の知らせにも出る。** 下書きの中で外した差し込み・破棄した下書きは出ない。別の医療機関の文書は出ない。結果への対応の一覧（`GET /api/lab-followups`）の応答には文書の項目がない |
| DOC-18 | **印刷**：3枚になる文書で、すべてのページに氏名・生年月日（確定の時点）・版・出力日時・N枚中M枚目がある。**氏名の訂正**：確定の後に氏名を直すと、`patientDemographicsChanged` が医師にも看護師・医事職員にも（文書・患者の一覧）出て、医事職員の `handout` は 409 `patient-demographics-changed`。今の版の ID を付けると刷れ、紙の氏名は確定の時点のまま。その後にもう一度氏名を直すと、前の ID では 409、送り直しも 409。別の患者の版の ID でも 409。**途中の版**：確定が「氏名 A・生年月日 X」、第2版が「氏名 B・生年月日 Y」、第3版が「氏名 B・生年月日 X」のとき、第2版の ID は 409 `patient-demographics-changed` で印刷の行ができず、第3版の ID なら通る。住所だけの訂正では止まらない。訂正の版を確定すると新しい氏名になり、印が消える。氏名の確かめで通した印刷の行に版の番号が残り、確かめが要らなかった行は、ID を送っても NULL。最初の印刷の後に氏名が変わると、同じ `requestId` は今の ID を付けても 409、新しい `requestId` なら通る。**生年月日の訂正**：確定の後に生年月日を直すと、`handout` もその送り直しも 409 `patient-birth-date-changed` で、**今の版の ID を付けても通らない**。氏名と両方変わっても同じ。医師でない職員に紙の中身が返らない。元の値に戻すと通る。訂正の版を確定すると通り、紙の生年月日と年齢が新しい。古い版・取消・訂正中・下書きの `handout` は 409。送り直しまでの間に訂正されたら、同じ `requestId` でも中身を返さない。**渡す直前の確かめ**：確定 → 結び付けの取消 → 印刷は 409 `document-source-changed`、確定 → 印刷 → 結び付けの取消 → 同じ `requestId` の送り直しも 409 で紙の中身を返さない。出所の訂正・取消でも同じ。出所を読めないと 503。取り込めていない訂正・写した元の取消は、医師が確かめるまで 409 `document-notices-unacknowledged` で、確かめると刷れ、その後に別の訂正が拒まれるとまた 409。同じ中身の訂正がもう一度拒まれても、刷れるまま。同じ報告の別の項目だけが訂正されたときは刷れる。医師でない職員は確かめを記録できない（403）。**結び付け直した後の未確認**：22.2 の J1〜J5・J8。**枚数**：B で確定した、紙では10枚を超える文書も全ページ刷れる（22.4）。**基本情報の読み**：22.3 の K1。**値の日付**：手で直した値が、出所の採取日とともに紙に出ない。日付のない値は「日付なし」。第2版には前の版を使わない旨の文がある |
| DOC-19 | 写しの印刷：目的がないと 400。すべてのページに「写し」と状態。監査に目的が残る。**`handout` を刷れる看護師・医事職員も、`printKind` を `copy` にすると、今の版でも 403**（REQ-701 の「文書の写しの印刷」の行）。管理栄養士・管理者も 403。**欄の状態**：出所の訂正・取消・結び付けの取消・取り込めていない訂正・写した元の変化のそれぞれで、`copy` のその欄に状態の文が出る（変わっていない欄には出ない。`handout` には出ない）。確定の後に氏名・生年月日が変わると、すべてのページの頭に登録の変化の文が出て、今の値は出ない。**別の患者の値**：`unlinked` のある版は、`acknowledgedUnlinkedSourceIds` がない・足りない・余分のどれも 409 で印刷の行ができず、ちょうど同じなら通って列が真になる。`handout` に付けると 400。出所を読めないと 503。刷った後に結び付けが取り消されると、同じ `requestId` の送り直しは 409 で、一覧をそろえても `print-content-changed` で中身を返さない。**結び付け直した後の未確認**：医師が確認するまで 409 `lab-result-unreviewed` で、印刷の行も `output.printed` も残らず、送り直しも同じ。古い版・取消した文書・訂正された値でも同じに止まり、確認すると刷れる（22.2 の J6〜J8） |
| DOC-20 | **交付**：確定した今の版だけ。別の患者の受付・取消の受付・別の日の受付を拒む。今日の受付があるのに省くと 409。日時はサーバー。印刷だけでは `not-handed`。刷っていない版は確かめなしに記録できない。**印刷 → 結び付けの取消 → 交付は 409 で、交付の行ができない**（確定 → 取消 → 交付も）。**印刷 → 医師が訂正を始める → 交付は 409 `correction-in-progress`、訂正の版を確定した後の第1版の交付は 409 `version-not-latest` で、どちらも交付の行ができない。** 訂正の下書きを破棄すると交付できる。印刷 → 氏名の訂正 → 交付は、確かめるまで 409 `patient-demographics-changed`。改姓の後に氏名を確かめて印刷しても、交付は、確かめの ID を付けなければ 409。DOC-18 の「途中の版」と同じ3つの版で、第2版の ID は 409 で交付の行ができず、第3版の ID なら通る。**印刷 → 生年月日の訂正 → 交付は、ID を付けても 409 `patient-birth-date-changed` で行ができない。** 確かめて通した交付の行に、氏名の版の番号と「刷っていない版」の印が残る。今日の受付が2つあるとき、省くと 409（受付の ID を返さない）、どちらかを選ぶと通る。交付の後に出所が変わっても、同じ `requestId` の送り直しは 200 で1行のまま、`GET /api/documents/{id}` の `handoutBlock` は `document-source-changed`。DOC-18 の知らせの確かめも同じに効く。**印刷 → 結び付けの取消 → 同じ患者へ結び付け直し → 交付は 409 `lab-result-unreviewed` で行ができず、医師が確認すると交付できる**（22.2 の J2）。使わないにした・見つからない・別の医療機関の渡し方は、どれも 409 `handover-method-unavailable` で行ができない。`in_person` を使わないにすると 409 `handover-method-required` で、`zero_app` の直接の UPDATE も拒まれる。使わないにした渡し方の過去の交付は、一覧に名前が出る |
| DOC-21 | 交付の状態：交付 → 訂正で古い版が `corrected-after-handover`・新しい版が `not-handed`、取消で `cancelled-after-handover` |
| DOC-22 | 見直しの時期：既定で `highlight` が偽。設定4か月で、4か月の前日・当日・翌日、月末（10-31 → 2月末）、日本時間の 0〜9時。取消した文書の交付を数えない。交付のない患者は `null` で強調されない。同じ版を渡し直しても、訂正の版を渡しても、経過が0日に戻らない（文書の最初の交付から数える） |
| DOC-23 | 二重送信（作成・確定・訂正の開始・取消・破棄・確かめ・印刷・交付）：同じ `requestId` は同じ結果で1行、別の対象に使うと 409、状態が変わった後の送り直しも 200（印刷は DOC-18）。中身を変えて同じ `requestId` を送ると 409。保存・写しの2回目は 409 `draft-revision-conflict` で、中身が増えない |
| DOC-24 | CASE-01-v2 の R14〜R16（API の通し）：差し込みの参照先が D0 の予診・D-112 の予診・D-27 の検査結果、BMI が「手で入れた」、写した元が D-112 の今の版、交付が D0 の受付に結び付き、直前の交付日が D0 |
| DOC-25 | CASE-01-v2 の S5・S6：P1' の文書・交付が始めと終わりで同じ。候補・文書・紙の応答に、比較の印・目標の提案の項目がない |
| DOC-26 | 医療機関の分離：すべての口・公開の読み・表で、別の医療機関の文書・様式・渡し方に届かない。7.4 の口に、別の医療機関に実在する記録・版の ID を、正しい形の本文で送ると 404 で、印刷の行も監査もできない |
| DOC-27 | 書き出し：往復して同じ。11節の「拒まないもの」をすべて含む書き出しが入る。**次の形も往復する**：(a) 訂正の版（第1版と第2版、第2版と訂正の途中の下書き）、(b) 破棄した試みの後の訂正、(c) 互いに写し合った2つの文書（A の第1版 → B → A の第2版）、(d) 差し込んで確定した後に検査会社・測定の項目の名前を変えたもの（項目の名前の変更は #1244 で断るようになったので、その前にできた行を管理用の接続で作る）、(e) 前の `text_schema` の病名・処方の文、(f) 結び付けを正しい患者へ直した後に、両方の患者の文書に同じ値の ID があるもの、(g) 選択を選び直した下書き、(h) DOC-18 の「途中の版」の3つの版があり、第3版の ID で氏名を確かめて通した印刷・交付の行（API で作った行をそのまま書き出す）、(i) 見えない文字の入った処方の補足・測定の項目の名前・職員の氏名の写し、(j) 印刷・交付をした看護師・医事職員が、後で管理者の職種だけに変わったもの、(k) 結び付け直した後、まだ確認されていない検査結果を差し込んだ版と、その前に刷った・渡した行、(l) 測定の一覧の血圧の組の行と、上だけの行（C より前の形。API では作れないので、書き出したファイルを直し、`content_sha256` を作り直して用意する）、(m) 使わないにした渡し方の交付。X1〜X8 の細工（ハッシュ値を作り直したもの。`acknowledged_demographics_version` を別の患者の版・氏名の同じ版・生年月日の違う版に替えたもの、刷った行のない交付の `not_printed_acknowledged` を偽にしたもの、`in_person` を使わないにしたものを含む）を、何も書かずに拒む。**医療機関の分離**：2つの医療機関に文書・様式・印刷・交付がある DB で、片方の書き出しのどのファイルにも、もう片方の行と目印の文字がない。受付・患者・出所（予診・検査結果・病名・処方のそれぞれ）・写した元・様式の版・基本情報の版を、同じ DB に実在する別の医療機関の ID に替えた書き出しは、見つからない ID と同じ理由で拒む |
| DOC-28 | **記録の版の印刷（7.4）**：目的が必須（ない・知らない符号は 400）で、監査に残る。目的がなく、患者・受付も違う本文は 400 で、拒否の記録も残らない。医師だけ（看護師・管理栄養士・医事職員・管理者は 403）。別の記録の版・見つからない版は 404。**紙**：3枚になる記録で、すべてのページに題（種類と職種）・氏名・生年月日（確定の時点）・版・状態・患者番号・出力日時・N枚中M枚目が出る。医師の記録・追記・栄養指導の記録（時間と形が出る）の3種類。最新・訂正済み・取消・取消した記録の古い版の4つの状態。第2版には「訂正の理由あり（この紙には入っていません）」が出て、**訂正の理由・取消の理由に入れた目印の文字は、3種類の記録・3つの目的のどれでも、201 の生の本文に現れない**。取消していない追記の件数（取消した追記・下書きの追記を数えない）。確定の後に氏名・生年月日が変わると、すべてのページの頭に登録の変化の文が出て、今の値は出ない。**引用の状態**：訂正・予診の取消・取り込めていない訂正の段が、当たる引用の下だけに出る。**別の患者の値**：検査結果の `withdrawn` の引用がある版は、`acknowledgedUnlinkedQuotationIds` がない・足りない・余分のどれも 409 で、印刷の行も成功の監査も残らず、ちょうど同じなら通る。**予診が取消された引用だけの版は、確かめなしに刷れ**、その引用の ID を足すと 409。**疑いの取消の後の未確認**：23.2 の R1・R3〜R7・R10・R14〜R16・R18。出所を読めないと 503 `quotation-source-unreadable` で、同じ版の読みは `unknown` で 200。検査結果の引用のない版は、検査結果の側を読めなくても刷れる |
| DOC-29 | 順番の試験（`design-and-verification.md` 3.5）：種を固定した乱数で、差し込み・写し・予診の訂正・結び付けの取消・**同じ患者への結び付け直し・検査結果の確認・知らせの確かめ**・確定・訂正・取消・印刷・**写しの印刷**・交付・氏名の訂正・生年月日の訂正・P1 と P1' の切り替えを並べ、各操作の後に「差し込みの出所の患者＝文書の患者」「確定した版の中身と要約値が変わらない」「交付が付くのは確定した版だけ」「`handout`・交付が通った時点で、生年月日が確定の時点と同じで、氏名が違うなら確かめが行に残り、その版の氏名と生年月日が通った時点の登録と同じ」**「`handout`・交付が通った時点で、その版が今の確定版で、文書が取消でなく、訂正の下書きがなく、すべての差し込みの出所が今の値で、差し込んだ検査結果の値を今の結び付けで確認した医師がいて、確かめていない知らせがない」「写しの印刷が通った時点で、刷った版の差し込みのうち、結び付けが生きている検査結果のすべてに、今の結び付けで確認した医師がいる」**を確かめる。後の3つは、サーバーの判定（`handoutBlock`）に頼らず、試験が操作の記録と DB の行から自分で求めて比べる |
| DOC-30 | ログ・監査・409 に、氏名・値・目標の文・取消の理由・要約値（`content_sha256`・`composed_sha256`）が出ない。7.4 も同じで、4欄・訂正の理由も出ない。順6の 409 の生の本文は、符号と `quotationIds` だけ（引用の項目の名前・値・氏名・報告の ID がない） |
| DOC-31 | **書き込みの患者の照合**：文書を指すすべての書き込みの口（保存・写し・破棄・確定・訂正・取消・確かめ・印刷・交付）と 7.4 の印刷で、本文の `patientId` を P1' に、または `encounterId` を別の受付に替えて送ると、`expectedRevision`・`versionId` が合っていても 409 `document-context-mismatch`（7.4 は `record-context-mismatch`）、どの表も変わらず、拒否の記録が残る。どちらかがない本文は 400。作成（`POST /api/encounters/{encounterId}/documents`）は、パスの受付と本文の患者で同じ |
| DOC-32 | **職種ごとの口と項目**：7節のすべての口を、医師・看護師・管理栄養士・医事職員・管理者で呼び、8節の表のとおり通る・403。医事職員・看護師の応答の**生の本文**に、取消した文書の中身、訂正・取消・破棄の理由、手で直す前の値、出所の ID、欄の名前つきの出所の変化、下書き・古い版の中身が現れない（それぞれに決まった目印の文字を入れて探す）。渡せない版では紙の中身が返らない。**医師でない職員の一覧・文書と、印刷・交付の 409 の生の本文**に、`unlinked`・`superseded`・`withdrawn`・`needsAttention`・欄の番号と名前・`observedId` が現れない。下書きの書き手の氏名と保存の日時は返る。医師が受けた印刷・交付の 409 も符号だけ（7.4 の `lab-result-unreviewed` の `quotationIds` と、6.9 の版の番号を除く）。1つの版の読みの `sameSpecimenUnlinkExists` は、医師の応答にだけあり、看護師・管理栄養士の生の本文に現れない。口の一覧と試験の表を照らし、試験にない口があれば落ちる |
| DOC-33 | **閲覧の記録と理由**：9.1 の表のすべての口で、理由を求める設定の医療機関の、今日の受付がない患者について、理由なしは 403 `access-reason-required` で印刷の行も閲覧の記録も残らず、理由つきは通って `patient.viewed` 系の記録が1件残る。件数だけの読みは、対象の種類 `patient_document_counts` で残り、文書の一覧の記録と分かれ、監査の抽出で文書の一覧の閲覧と同じに数えられる。9.1 にない書き込みの応答の生の本文に、氏名・値・文が現れない |
| DOC-34 | **操作の記録**：9.2 の符号ごとに、成功した操作で1件残り、患者 ID・対象・職員が合う（交付は文書の ID。REQ-332 の7）。写しの印刷と 7.4 は目的が残る |
| DOC-35 | **病名・処方の文と候補の切れ**：疑いの病名は「の疑い」が、処方は 1日量・1回量・成分量・時点ごと・投与総量のそれぞれで、量の名前と基準が文に出る。処方箋なら刷れない行も文から落ちず、「計算できない」「記載なし」と出る。同じ処方の処方箋の量の書き方と一致する。候補が上限を超えると `truncated` が真になり、続きを読める。**読みの口の件数で切れたとき（C）**：欄に当たる値が、切れた後の古い日にだけある患者で、最初の応答は0件でも `truncated: true` と `nextBefore` があり、`nextBefore` をたどると、その値に着く。切れ目の日に欄に当たる値が2件あれば、たどり終えたときに2件とも1回ずつ出る |
| DOC-36 | **渡し忘れの印が出る**：医事職員が読む患者の一覧で、書きかけだけの文書は「書きかけあり」（書き手がどの医師でも）、確定すると「未交付」の今の版、訂正を始めると「訂正中」と渡せない理由 `correction-in-progress`、訂正の版を確定するとその版が「未交付」、交付すると「未交付」から消える。下書きの破棄・文書の取消の後は、書きかけ・未交付に残らない。渡せない版は、「未交付」から落とさずに理由の種類つきで出る。同じ受付の療養計画書と紹介状は別々に出る。検査結果の側を読めないときも行は消えず、理由 `document-source-unreadable` で出る。**件数**（一覧と `document-counts` で同じ）：前の受付の未交付が `undeliveredPreviousEncounters` に入る。渡した第1版の訂正を始めると `inProgress` が1増え、破棄すると戻る。未交付の版の訂正中は `undelivered` だけに数える。置き換えられた古い版・取消した文書は数えない。`?kind=` で絞っても `counts` は同じ。**`needsAttention`**：医師にだけ返り、出所の変化で増え、訂正を始めると減る。交付済みの版では、病名の転帰の更新だけ・生年月日の変化だけ・その2つの重なりでは増えず、病名の**訂正**（`corrected`。訂正の後に転帰が更新されたものも）では増える。未交付の版は、そのどれでも増える。**重なり**：交付済みの紹介状で、病名の転帰の更新と確かめていない知らせが重なったもの、病名の転帰の更新と検査結果の結び付けの取消が重なったもの、生年月日の変化と結び付けの取消が重なったものは、どれも数える。**読めないとき**：検査結果の側を読めないと、検査結果を差し込んだ文書と `counts` の `needsAttention` が null になり、ほかの3つの件数と、検査結果のない文書の `needsAttention` は今までどおり返る。読めるようになると数に戻る。**結び付け直した後の未確認**：未交付の版でも交付済みの版でも `needsAttention` が真になり、医師が確認すると偽に戻る。**`handoutBlock`** が、同じ状態で印刷を送ったときの 409・503 の符号と一致する（6.8 の表の全部の行） |
| DOC-37 | **記録の版を刷った医師への知らせ（7.4.4）**：23.2 の R2・R8・R9・R11〜R20。別の医療機関・別の患者の記録の版が、A の側にも X の側にも出ない。対応の一覧（`GET /api/lab-followups`）の応答に `recordVersions` がない。**順番の試験**（`design-and-verification.md` 3.5）：種を固定した乱数で、確認・結び付けの取消・同じ患者への結び付け直し・別の患者への結び付け・引用した項目の訂正・記録の訂正と取消・印刷（2人の医師）・知らせの既読を、**同じ採取日の2つの報告（A と送り直し X）と、違う検体の1つの報告**に対して並べ、各操作の後に「印刷が通った時点で、疑いの取消（7.4.2 の (a)・(b)）がある、結び付けの生きている検査結果の引用に、今の結び付けで確認した医師がいる」「刷った医師に、その結び付け（かより後の、同じ患者への結び付け）の取消の知らせと、刷った報告が残っている間は、同じ検体かもしれない別の報告の取消の知らせが、既読にするまで出る」「`myInvolvement` に `record-printed` がある知らせには、`myLastPrintedOn` の入った行がある」を、操作の記録と DB の行から自分で求めて比べる |
| DOC-38 | **記録の印刷の行と書き出し（7.4.4）**：`zero_app` は印刷の2つの表を UPDATE・DELETE できず、患者・記録の違う行と、1つの印刷への同じ報告の2つ目の行を DB が拒む。`tenant_id` を替えた行は、行単位のセキュリティで拒む。書き出しが往復する：3種類の記録の印刷、取り消されたまま確かめて刷った印刷（結び付けの行がない）、刷った後に結び付けが取り消されたもの、**確認も指示もせず刷っただけの医師の既読**（A を刷った医師と、残っている X だけを刷った医師の2通り。後の1人は、既読の後に X も取り消された形も）、刷った後に管理者だけに変わった医師。細工を何も書かずに拒む：結び付けを別の患者のもの・その版が引用していない報告のもの・別の医療機関のものに替える、刷った職員をその時点で医師でない職員に替える、既読の職員を関わりのない医師に替える、取り消したことのない報告の結び付けの行を落とす、同じ報告の行を2つにする |

実装の PR でわざと壊す所：出所の患者の照らし（DOC-02）、保存の確認済みの条件（DOC-05）、確定の「その患者の値か」「今の値か」「確認済みか」の照らし直し（DOC-11。保存の照らしと別々に壊す）、版の封のトリガー（DOC-10）、氏名の欄の外部キー（DOC-01）、`handout` の今の版の確かめ（DOC-18）、渡せる状態の出所の確かめ（DOC-18・20）、結び付け直した後の未確認の確かめ（外す／報告の状態 `reviewed` で見る／差し込みのどれか1つに確認があれば通す、の3通り。DOC-18・20）、写しの同じ確かめ（外す／訂正された値も値の版で見る、の2通り。DOC-19）、取消の知らせで写しと渡すための印刷を分ける所（DOC-17）、交付の訂正中の確かめ（DOC-20）、氏名の確かめ（DOC-18・20）、確かめで受けた版の生年月日の照らし（DOC-18・20）、生年月日の行（DOC-18・20）、`needsAttention` の null と、最初の1つの符号だけで決めない所（DOC-36）、7.4 の引用の種類の絞り・疑いの取消の後の未確認の確かめ（外す／疑いの取消がないものまで止める／別の報告の取消 (b) を見ない／(b) に画面の印 `sameSpecimenUnlinked` をそのまま使う、の4通り。DOC-28）、7.4 で訂正の理由の文を刷る（DOC-28）、刷った医師を知らせの相手にする所（外す／前の結び付けを数えない／候補を絞る SQL に足さない／残っている報告の側を外す、の4通り。DOC-37）、`remaining[]` の行の `recordVersions[]` を空にする（DOC-37）、`myInvolvement` をいつも `reviewed-or-instructed` にする（DOC-37）、写しの `unlinked` の確かめ（DOC-19）、交付の受付の患者（DOC-20）、書き込みの口の患者の照合（DOC-31）、医師でない職員に返す項目と 409 の本文の絞り（DOC-32）、X1・X2（DOC-27）。落ちた試験の名前を PR 本文に書く。

### 13.2 実装の後に動かして確かめること

- `scripts/dev-app.sh` で CASE-01-v2 の 4a・5a・7・10a を通し、`psql` で行を見る。空の DB と、架空のデータの入った DB に移行を当てる。
- 印刷用の画面を Chromium で A4 の PDF にし、3枚の文書のどのページにも氏名・生年月日があり、文字が切れていないことを見る（通し試験にも残す）。実際のプリンターの差は確かめられない。
- 書き出して別の医療機関へ取り込む往復を1回行う。

## 14. 未決事項

**11 は決めた**（2026-12-26。決まりは 7.4、理由は23節）。下の11の文は、決める前の材料として残す。

1. 代行入力の下書き（REQ-307、REQ-331 の10 の後半）：記録・処方にもまだない。文書だけ先に作ると、代行入力の約束が2つになる。REQ-307 のチケットで、下書きに `entered_by`・指示した医師を足し、「書き手が確定する」を置き換える。**#550 では REQ-331 の10 の後半を満たさない**ので、REQ-307 のチケットで扱う（PM の判断。チケットはまだない。起こす時期は `m3-m5-remaining-scope.md` 8節の7）。
2. 受付のない患者の文書（後日に頼まれた紹介状など）：過去の受付に付けて作れる。受付が1つもない患者には作れない。受付なしの記録と一緒に決める。
3. 交付の誤記録を直す道：今は作らない（処方箋メモ 15節の13 と同じ）。誤ると、見直しの時期がずれ、渡していない紙が「交付済み」に見える。逆に、紙を渡した後・記録する前に出所が変わると、渡した事実を記録できない（6.9）。どちらも #1153（`before-production`）で、処方箋と一緒に決める。
4. 差し込んだ値の結び付けが取り消されたことを、確認した医師と別の「文書を確定した医師」にも直接知らせるか：今は知らせに文書の医師の名前を載せ、伝えるのは確認した医師に任せる。架空の流れで届かない例が出たら相手を足す（取り込みの照らしも同時に広げる。`lab-result-followups.md` の前例）。
   - **届かなかった例を1つ直した**（#1199）：結び付け1のときに渡した → 取消 → 医師が知らせを既読 → 同じ患者へ結び付け直し → **誰も確認しないうちに**もう一度取消。直す前は、2回目の知らせがどの医師にも出なかった。6.8 の表の7は、結び付け直した**後**に刷る・渡すことを止めるもので、前に渡した紙・前に刷った写しには効かない。**1回目の知らせで伝わっていることを、安全の根拠にしない**：知らせには `nowLinkedToThisPatient`（今は同じ患者に結び付け直されている）が付くので、結び付け直した後に読んだ医師は「解決した」と読んで、紙を回収せずに既読にしうる。2回目の取消も、その医師に届ける必要がある。文書は `needsAttention` が真になるが、患者を開かないと見えない。
   - 直し方：知らせの相手に「**同じ報告の、同じ患者への前の結び付け**で確認・指示した医師」を足した。差し込みには確認が要るので、値を載せた文書があれば、相手が必ず1人はいる。文書を確定した医師を足すより小さい（Orders の中だけで決まり、Documents を引かずに済む）。既読の条件と取り込みの照らし（`orders.lab_result_ack_not_reviewer`）も同じに広げた。決まりと、何を「前の」と数えるかは `lab-results-import.md` 6.4.1 の「知らせの相手を広げる決まり」。
   - 残ること：相手の医師が休み・退職で知らせを読まなければ、届かない（確認メモ 14節の4）。文書を確定した別の医師には、今も直接は出ない（知らせに氏名は出る）。渡した（交付した）版が2回目の知らせに出ることは、交付の口（C）が入ってから確かめる（#550 のコメント）。
5. 文書を過去の記録の時系列（REQ-302）に出すか：時系列は管理栄養士も読むが、REQ-701 の表で文書は管理栄養士に「×」。今は出さず、患者の文書の一覧で見る。
6. REQ-324 の2の後半（2つの版の違いを並べる）は #1152 で作る。
7. 様式の版を変えた後の訂正を、新しい様式で作り直すか：今は元の様式のまま。改定の後に前の様式の訂正が要らないと分かったら見直す。
8. 令和8年度の療養計画書の様式の本文は確かめていない（REQ-331 の【要確認】）。欄の種類で足りるかは、実在の様式に当てるときに確かめる。開発用の種には架空の様式だけを入れる。
9. 紹介状に、アレルギー・他院の処方薬の欄の種類がない（REQ-330 は求めていない）。処方の一覧だけを見た紹介先が「ほかに薬はない」「アレルギーはない」と読みうる。実在の患者に使う前に、欄の種類（Patients の読み）を足すか、「記載していない」と紙に刷るかを決める（`before-production`）。それまでは、医師が文の欄に書く。
10. 院外に出す写し（6.8 の `copy`、7.4）で、別の患者の値だった欄の値を伏せるか（`before-production`。PR #1157 のセキュリティ R5）：今は値を残して「※別の患者の値だった」と刷るので、受け取った人に、ほかの患者の検査値を渡すことになる（氏名は出ず、医師の確かめと記録は残る）。伏せる・目的で分ける・開示の手順に任せる、のどれかを、実在の患者に使う前に決める。組み立ての変更だけで後から足せる。
11. （決めた。2026-12-26）記録の版の印刷（7.4）で、引用した検査結果が、結び付け直した後にまだ確認されていないとき：止める。取消による疑いのない未確認では止めず、刷った医師に取消を知らせる（7.4.2・7.4.4。理由は23節。D で実装した）。
    - **確認まで止めるだけでは足りない**（PR #1198 の臨床安全の再確認 R2）：文書では、止めれば次の取消の知らせが確認した医師に届き、そこに版と印刷の有無（6.7 の `documentVersions[]`）が出る。記録では、結び付けの取消の知らせに、引用した記録の版も、その版を印刷したかも出ない。確認の後に刷ってからもう一度取り消されると、医師は知らせを受けても、紙が外に出たことを知れない。D では、止める条件と一緒に、記録の版と印刷の有無を知らせに足すかを決める（印刷の表を作らない（7.4）ので、足すなら監査のほかに印刷の事実の置き場が要る）。
    - この穴は `hazards.md` の HZ-528 の「まだ確かめていないこと」に書いた。

## 15. 危険事象（`hazards.md` の HZ-583〜600）

`hazards.md` に足した（PR #1151）。害・残る危険・まだ確かめていないことの正本は `hazards.md` で、ここには設計の節と試験の対応だけを置く。受入テストと実装の PR で、`hazards.md` の「確かめる予定」（DOC-xx）を試験の名前に置き換える。

| 番号 | 危険事象 | 対策と試験 |
| --- | --- | --- |
| HZ-583 | 別の患者の値・病名・処方が文書に入り、患者や他の医療機関に渡る | 6.3〜6.5、DOC-02・03・08・11・29・31 |
| HZ-584 | 前回の写しで、別の患者の目標・指導が入る。写した後に、写した元が取消されたことに気づかない | 5.3 の外部キー・6.4・6.7、DOC-09・16・18 |
| HZ-585 | 医師が見ていない検査結果を患者に渡す（結び付け直した後、確認の前に渡すことを含む。22.2） | 3.2・6.4・6.5・6.8、DOC-05・11・18・20 |
| HZ-586 | 値の取り違え：別の項目の欄に入る、上と下が入れ替わる・別の日の組、単位・桁が変わる。残る危険：様式の対応を管理者が誤ると、同じ単位の別の項目は止まらない（出所の項目の名前を見せて受ける） | 5.2・5.4・6.4、DOC-06・07 |
| HZ-587 | 手で直した値を、出所の値として読む | 5.4・6.4・6.8、DOC-08・18 |
| HZ-588 | 訂正・取消された値のまま確定する。確定の後に変わったことに気づかない。残る危険：確定した医師に直接は知らせない（14節の4）。渡した文書の病名の転帰などの更新は、件数に出ない（6.10） | 6.5・6.7・6.8・6.10、DOC-11・16・17・18・36 |
| HZ-589 | 別の患者の値だった文書を、分かった後に刷って渡す。交付済みのまま（古い版・取消した文書を含む）気づかれない。`hazards.md` に足す文は 22.2 | 6.7・6.8・6.9・6.10、DOC-16・17・18・19・20・29・36 |
| HZ-590 | 患者を見分ける情報のないページができ、窓口で別の患者に渡す。古い氏名・誤った生年月日の紙を、気づかずに渡す。残る危険：生年月日を直しても、渡し終えた文書は件数に出ない（6.10） | 5.2・6.7・6.8・6.9、DOC-01・18・19・20・28 |
| HZ-591 | 古い版・取消・訂正中の文書を刷る・渡す。残る危険：前に刷った紙、保存した PDF は止められない | 6.8・6.9、DOC-18・20 |
| HZ-592 | 渡していないのに「交付済み」、渡したのに記録がない。残る危険：誤記録を直せない、渡した後に出所が変わると記録できない（14節の3） | 6.9、DOC-20・21 |
| HZ-593 | 前回の目標・指導を、見直さずに今回の計画として確定する | 写す欄を選ばせ、写したままの欄を示す（画面）。達成の状況は写さない。止めることはできない |
| HZ-594 | ソフトが目標・指導を作る、達成の印を付ける | 12節、DOC-25 |
| HZ-595 | 見直しの時期が、取消した文書・別の患者の交付や、同じ計画の渡し直しで先に延びる | 6.10、DOC-22 |
| HZ-596 | 写し・古い記録の版の紙を、最新として読む | 6.8・7.4、DOC-18・19・28 |
| HZ-597 | いつの値かを誤って読む：手で直した値が出所の採取日のまま渡る、日付のない値を記入日の値と読む | 5.3・6.4・6.8、DOC-08・18 |
| HZ-598 | 紹介状で、病名の「疑い」や、処方の量の名前（1日量・1回量）・基準（製剤量・成分量）が落ちる。候補が途中で切れているのに「ほかにない」と読む | 4節・6.3、DOC-35 |
| HZ-599 | 書きかけ・訂正中のまま忘れられ、患者が紙なしで帰る | 6.10 の件数と 7.1 の患者の一覧、20.6、DOC-36（印が出る）・DOC-32（中身は出ない） |
| HZ-600 | 紙を渡すだけの職員に、取消した文書の中身・理由・直す前の値が見える | 8.1、DOC-32 |

既にある項目への書き足し：HZ-001・006・007・008（文書の画面と口）、HZ-103（確定した版）、HZ-105（文書のある受付の取消）、HZ-114・563（量の書き方。4節の文）、HZ-124（書き手の不在）、HZ-140（写した後の、写した元の取消）、HZ-141（訂正中の印刷・交付）、HZ-519（記録の種類を紙に刷る。7.4）、HZ-528（結び付けの取消の後に残る値）、HZ-540（取り込めていない訂正）、HZ-301〜304（取り込み）。

## 16. 画面の設計に頼むこと（`ux-designer`）

答えは20節。

置き場は体験の設計のとおり（X.指示の「文書」、列の「文書」）。決めてほしいこと：

1. 差し込みの候補の見せ方（日付と出所。最新を選んだ状態にしない）、未確認の値から確認の画面への道、「差し込み・手で直した・手で入れた」と出所の値の並べ方。出所の項目の名前と、候補が途中で切れていること（`truncated`）も見せる。手で入れた・直した値の日付の入れ方（ないときは「日付なし」と見える）。差し込みを外す・入れ替える保存では `value`・`value2`・`valueDate` を送らず、欄の表示も空にしてから読み直す。
2. 前回と今回を並べる面と、写す欄の選び方、写したままの欄の示し方（HZ-593）。
3. 出所の5つの状態の文言。`unlinked` は「別の患者の値だった」と分かる文にする。取り込めていない訂正、写した元の訂正・取消（2つを分けて言う）の文言と、確定した後に医師が確かめる操作（6.7）の置き場。
4. 確定の窓（患者の識別、差し込みの項目の名前と日付、「日付なし」の値、確かめの知らせ）と、409 で中身が替わったときの確かめ直し。
5. 窓口での印刷と交付（処方箋と続けて行う）。印刷と交付が別の操作で、最後に刷った版が見えること。交付は紙を渡す前に記録する流れにする（6.9）。渡せない理由（6.8）と、次に誰が何をするか（医師に訂正・確かめを頼む）の文言。書きかけ・訂正中の文書があることを、患者を帰す前に見えるようにする。紙の氏名が前のもののとき（409 `patient-demographics-changed`）に、今の氏名と並べて、渡す相手を確かめさせる窓（生年月日の変化は確かめでは通さず、渡せない理由として出す。6.8）。
6. A4 の型と、1行の字の数・1ページの行の数（撮って測る）。記録の版の印刷の型。
7. 様式を作る画面。氏名・生年月日の欄を消す操作を置かない。
8. 「交付の記録なし」・経過を出す場所（診察画面と一覧だけ。当日の一覧には出さない。REQ-333 の4）。
9. 印字の行は文字としてだけ描く（HTML として解釈しない）。医師の画面と、ほかの職員の画面で返る項目が違うこと（8.1）。
10. 画面の試験の計画：候補・文書・一覧・印刷の応答が、別の患者を開いた後に届いたら捨てること（HZ-006・007。13.1 は API と DB の試験で、これを含まない）。

API に項目を足す・変えるときは、7節・8.1・9.1・13.1 も同じ PR で直す。

## 17. 実装の分け方（PM へ）

どれもこの設計メモを「設計」の欄に書けば足りる。書き出し（11節）は、表を作る PR と同じ PR で入れる。

| 案 | 中身 | 試験 | 先に要るもの | リスク | 触るもの |
| --- | --- | --- | --- | --- | --- |
| A 土台と様式 | モジュール、5.2 の表、6.1、7.2、操作の権限、書き出しの部分 | DOC-01、26・27・32・34 の該当分 | なし | A（医療機関の分離、認可） | Documents、Access、Audit、宿主、Records（`IMeasurementItemCatalog`）、Orders（`ILabItemCatalog`） |
| B 文書の作成と確定 | 5.3〜5.5・5.7、6.2〜6.7、6.8 の「渡せる状態の確かめ」の関数と一覧の `handoutBlock`、公開の口、受付の取消 | DOC-02〜17・35、23・26・27・29〜34・36 の該当分 | A | A | Documents、Records、Orders、Reception、Patients、Audit |
| C 印刷・交付・見直しの時期 | 5.6、6.8〜6.10 の残り（`paper`、件数と `document-counts`、`needsAttention` を含む）、7.3、紙の組み立ての部品（Kernel）、22節で決めたこと（測定の一覧の血圧の組、候補の続き） | DOC-18〜25、残り | B。A4 の型（16節の6）は 20.11 で決まった（22.4） | A | Documents、Kernel、Orders（字の幅の関数の移動、確認の有無の答え（4節）、取消の知らせに添える文書の項目（6.7））、**Records**（`QuotedLabValueState` に確認の有無の真偽を足す）、**Audit**（`document.printed`・`document.handed_over`・`document.handover_method_saved` と対象の種類）、宿主（追記だけの表の一覧） |
| D 記録の版の印刷 | 7.4（印刷の口と紙、印刷の2つの表、取消の知らせの相手と `recordVersions[]`・`myInvolvement[]`、残っている報告の側の `recordVersions[]`・`documentVersions[]`、書き出し）、1つの版の読みの2項目（7.4.2 の `sameSpecimenUnlinkExists`、20.18 の6）、23節 | DOC-28・37・38、26・30〜34 の該当分 | C（紙の部品、`ReviewedOnLiveLink`） | A | **Records**（口・表・移行・公開の読み・書き出し）、**Orders**（値の状態の `SameSpecimenUnlinkExists`、知らせの相手・候補の絞り・中身、既読、取り込みの照らし）、Access（操作）、Kernel と Documents（紙の割り方の移動）、**Documents**（残っている報告を差し込んだ文書の版の読み）、宿主（追記だけの表の一覧）、関門のファイル（`DatabasePrivilegeRules.cs`） |
| E1 記録の版の印刷の窓と取消の知らせ（取り込み済み） | 20.11 の「記録の版の印刷」、20.10 の「結び付けの取消の知らせ」（25節） | DOC-V21・V25〜V29 | 画面の設計、D、#1199（14節の4） | A | 画面 |
| E2a 文書を書く画面 | X.指示「文書」と X のほかの所（20.3）、DW（20.4・20.5）、**新しい文書の第1版**の確定の窓（20.7）、読みの応答の項目3つ（26.2）、E1 の残り2つ（26.5） | DOC-22・32・36 に足す分、DOC-V2〜V5・V7・V12・V13・V16・V18・V23 のうち書く側 | E1 | A | 画面、**Documents**（件数の口と差し込みの応答） |
| E2b 渡す画面 | DO（20.6）と左の列・B・PS の件数、印刷・交付・写しの窓（20.8・20.9）、訂正・取消・ほかの医師の破棄・確定の後の確かめ（20.10）、訂正の版の確定の窓 | DOC-V6・V8〜V12・V14・V15・V18〜V20・V24 と、V13・V16 の残り | E2a | A | 画面 |
| E2c 管理者の設定 | 様式・渡し方・見直しの月数（20.12） | DOC-V22 | なし（E2b と並べてよい） | A | 画面 |

- 受入テストは A・B と C・D の2回に分けて、実装より先に書く。
- 件数と `needsAttention` は交付の行（5.6）で決まるので C に置く。DOC-36 のうち、書きかけ・訂正中・`handoutBlock` は B、件数は C の受入テストに入れる。
- B は大きい。分けるなら、差し込みを後にせず、病名・処方・検査の一覧の欄（紹介状）を後にする。差し込みのない文書を先に出すと、値を手で写す道が先にでき、HZ-586 が残る。
- D の印刷の口と、取消の知らせは同じ PR で入れる。先に刷れるようにすると、その間に刷った紙が、取り消しても誰にも知らされない。
- Orders に触る A・B・C・D は、ほかの Orders のチケットと同時に進めない。C は Records・Audit にも触るので、同じ所を直すチケットとも重ねない。

## 18. ほかの文書の変える箇所

- PR #1151：ADR-0063、ADR の一覧、`hazards.md`（15節）、`common.md` の REQ-701 の表の2行（「確定した記録の版の印刷・出力」7.4 と「文書の写しの印刷」8節。どちらも医師だけ。【推測】）。
- PR #1157：ADR-0063 の決定4（生年月日の扱い）、`hazards.md`（HZ-006・007・008・110・141・519・583・587〜593・596〜599）、`ui-guidelines.md`・`ui-writing.md`・`experience-design.md`。
- 受入テストと実装の PR：`hazards.md` の「確かめる予定」を試験の名前に置き換える。
- D の実装の PR：`hazards.md`（23.3）、`tenant-export.md`（Records の表2つ、既読の照らし）、`information-assets.md`、`lab-results-review.md` 6.7・7.3（相手と `recordVersions[]`・`myInvolvement[]`・`remaining[]` の行に足すもの）、`record-quotations.md` 4.2（`ReviewedOnLiveLink` を記録の版の印刷も使う。`SameSpecimenUnlinkExists` を足す）・7.3（1つの版の読みの `sameSpecimenUnlinkExists`）・15節の1、`record-corrections.md`（版の印刷）、この設計メモの14節の11（決めたことに短くする）。
- 実装の PR：`m2-modules.md` 3節（Documents の行）、`tenant-export.md`（4.2 と新しい節）、`audit-integrity-chain.md` 12.3、`information-assets.md`、`lab-results-review.md` 6.7（知らせの `documentVersions[]`）、`record-quotations.md` 4.2（`SourceId` と、C で足す「今の結び付けで確認した医師がいるか」）・13節（文書は Documents に置いた）、`record-corrections.md`（版の印刷）、`reception-list-remaining.md`（残りの種類）、`clinical-record.md` の前提2（手で入れた値の欄を数えた結果）、`prescription-slips.md` 17.8（印刷用の CSS を文書と分ける。20.8）。

## 19. レビューの後に変えたこと（PR #1151）

### 19.1 v0.2（臨床安全・コード・セキュリティのレビュー）

| 指摘 | 変えたこと | 場所 |
| --- | --- | --- |
| 臨床安全 S1 | 渡すための印刷・送り直し・交付の前に、出所と知らせを確かめて止める | 3.5・6.8・6.9 |
| 臨床安全 S2 | 写した元の変化・取り込めていない訂正を確定の後も返す。一覧と知らせを版の単位で数える。医師の確かめを行で残す | 5.7・6.7 |
| 臨床安全 S3 | 差し込みを入れる・外す・入れ替える欄に、値を受けない | 6.4 |
| 臨床安全 S4 | 手で入れた・直した値の日付を持ち、出所の日付のまま刷らない | 5.3・6.4・6.8 |
| 臨床安全 S5（とセキュリティの書き足し） | すべての口で患者・受付を必ず受けて照らす | 6節の冒頭・7節 |
| 臨床安全 S6 | 病名・処方の文に必ず入れるもの、候補の `truncated` | 4節・6.3 |
| コード M1 | 訂正の下書きのやり直しを、試みの番号と破棄の行への外部キーで守る | 3.6・5.3 |
| コード M2 | 取り込みを文書ごとに版の順で進め、写した元の外部キーを遅らせる | 5.3・11節 |
| コード M3 | 写しから検査会社の名前を外し、照らす項目を出所ごとに決めた | 5.4・11節 |
| コード M4 | `requestId` を残す列の表。写しは `revision` だけで守る | 5.3・5.5・6節の冒頭 |
| セキュリティ M1 | 医師でない職員に返す項目 | 8.1 |
| セキュリティ M2 | 患者の情報を返す応答の一覧と、理由・閲覧の記録 | 9.1 |

### 19.2 v0.3（`hazards.md` を書いて見つかった抜け）

| 見つかったこと | 変えたこと | 場所 |
| --- | --- | --- |
| 氏名・生年月日が変わった印が、窓口の職員に返るか決まっていない | 医師でない職員にも返す。渡すための印刷・送り直し・交付は、渡す職員が確かめるまで 409 で止める | 6.7・6.8・6.9・7.1・8.1、DOC-18・20 |
| 写しの印刷が医師だけであることが REQ-701 の表にない | 表に行を足した | 8節、DOC-19 |
| 確定の前に報告が未確認へ戻った場合の試験がない | 足した | DOC-11 |
| 訂正中の文書の交付の試験がない | 足した | DOC-20 |
| 「書きかけあり」「訂正中」「未交付」が出ることの試験がない | 足した | DOC-36 |
| 候補に出所の項目の名前が出ることの試験がない | 足した | DOC-07 |
| 書き出しと取り込みの医療機関の分離の試験がない | 照らす相手を探す範囲を書き、試験を足した | 11節、DOC-27 |
| `hazards.md`・REQ-701 を「これから足す」と書いたまま | 足した後の記述に直した | 7.4・15・17・18節 |

### 19.3 v0.4（画面の設計と、PR #1157 のレビュー）

20節を足した。画面が前提にする約束は、設計担当の決定（20.15 の A1〜A9）のとおり 1〜18節に入れた。ほかに変えたこと：

| 指摘 | 変えたこと | 場所 |
| --- | --- | --- |
| 設計 M2 | 受付ごとの文書の一覧の口をやめ、患者の一覧だけにした | 7.1・9.1、DOC-03・18・36 |
| 設計 M10・M11 | 知らせの確かめは全部そろえて1回で送る。訂正の理由は下書きの保存で入れる | 6.4・6.6・20.10 |
| 設計 M12 | 20節が使う項目（`paper`、写した元の日付と版、確かめた職員、結び付けの取消の日時など）を応答に足した | 6.7・7.1 |
| 臨床安全 S1 | 遅れて届いた書き込みの応答も、照らして当てない | 20.13・DOC-V13 |
| 臨床安全 S2・設計 M9 | 交付の窓でも、氏名と生年月日の変化を確かめる | 6.9・20.9 |
| コード M1 | 保存・差し込み・写しを1つの送り口で順に送る | 20.5 |
| コード M2 | 今日の受付が2つある患者の組 | 20.6 |
| 臨床安全 R1 | 交付の送り直しの 200 を「渡してよい」と読ませない | 6.9 の5・20.9 |
| セキュリティ R3 | 件数だけの読みの口を分け、閲覧の記録で見分ける | 7.1・9.1・20.6 |
| セキュリティ R4 | 記録の版の印刷にも、別の患者の値の確かめを求める | 7.4・20.11 |
| セキュリティ R5 | 院外に出す写しで値を伏せるかを、本番前の未決に足した | 14節の10 |

2回目のレビュー（`4981142` への結果）で変えたこと：

| 指摘 | 変えたこと | 場所 |
| --- | --- | --- |
| セキュリティ M1（設計 R1・コード R1） | 氏名の確かめで受ける版は、氏名と生年月日の両方が今と同じものだけ（取り込みの X8 と同じ条件） | 6.8、DOC-18・20・27・29 |
| 設計 N1（コード R2・セキュリティ R2・臨床安全 R4） | `needsAttention` を、当たった条件の全部から決める。出所を読めなければ null | 6.8・6.10・7.1・20.6、DOC-36・V8 |
| 臨床安全 R2・R3 | 渡した版の件数から、生年月日の変化を外し、病名の訂正は入れる | 4節・6.10、DOC-36 |
| 設計 N2 | 記録の版の印刷で確かめを求める引用を、検査結果の `withdrawn` と決めた。503 は記録の側の符号 | 7.4・20.11、DOC-28・V21 |
| 設計 R2・R3・セキュリティ R1 | 絞った一覧でも件数は患者の全部。件数の閲覧の記録を抽出から除かない。開いたときの理由を付けて読む | 7.1・9.1・20.6 |
| 臨床安全 R1 | 写しの紙と記録の版の紙の頭に、登録の変化を刷る | 6.8・7.4・20.11、DOC-19・28・V15 |
| 設計 R4・コード R3・臨床安全 R6 | 本日の受付の文書が上の組に移ったときの文と、取消した今日の受付の文書の置き場 | 20.6、DOC-V8 |
| 臨床安全 R5 | 文書の作成の遅れた応答、自動の保存の失敗の知らせ、画面を離れる前の保存 | 20.4・20.13、DOC-V13 |
| 設計 R5・R6・コード R4 | 体裁、実装の分け方、16節の5の古い文 | 6.10・16・17節 |

## 20. 画面と操作の流れ（v0.4。`ux-designer`）

16節の問いへの答えと、画面の置き場・文言・操作・確かめ方を決める。画面のために変えた約束は 1〜18節に入れてあり、20.15 の表から直した節へたどれる。決まり（UI-・VD-・UW-・V-）に拠らない判断には、末尾に根拠の種類を書く（`ux-design-quality.md` 6.2）。

### 20.1 体験の設計での位置と、画面の一覧

置き場は `experience-design.md` 3.2・5.2（X.指示「文書」、列の「文書」）。使うのは、診察中の医師（F-医師-5 の後、患者の前）、会計の窓口の医事職員・看護師（患者が目の前で待っている）、様式を作る管理者。

| 画面 | 記号 | 職種 | 開き方 | 見本（`design/mocks/`） |
| --- | --- | --- | --- | --- |
| 診察画面の面「文書」 | X.指示 | 医師 | X のタブ | `do-exam.html` |
| 文書を書く | DW | 医師 | X.指示「文書」、DO の［続きを書く］［訂正を始める］ | `do-write.html`・`do-values.html` |
| 確定の窓 | ― | 医師 | DW の［内容を確かめて確定する］ | `do-confirm.html` |
| 文書 | DO | 医師・看護師・医事職員 | 列の「文書」、B・PS の知らせの［文書を開く］ | `do-counter.html`（窓口）・`do-view.html`（医師） |
| 印刷の窓・交付の窓 | ― | 同上 | DO の帯 | `do-print.html`・`do-handover.html` |
| 状態と止まる理由・ほかの窓 | ― | ― | ― | `do-states.html`（並べて見る台紙） |
| 紙の型 | ― | ― | ― | `do-paper.html` |
| 文書の様式（設定の中） | ― | 管理者 | 設定 | `do-template.html` |

**書く場所に比べた案**

| 案 | 結論 | 理由 |
| --- | --- | --- |
| X.指示の面の中で書く | 採らない | 1366×768 で面の高さは数行分しかなく、約20欄と前回の計画を並べられない（REQ-331 の8） |
| X の右側（SOAP と指示）を文書に入れ替える | 採らない | SOAP の4欄が消え、V-02 に反する。前の受付の文書と訂正には X がなく、同じ画面を2つ作ることになる |
| **独立した画面 DW に移る** | 採る | 左に前回と候補、右に欄を並べられる。新規・前の受付・訂正が同じ画面で済む。代わりに SOAP が見えなくなるので、移る前に SOAP を保存し、1手で戻れるようにする（一般の原則：書きかけを失わせない。体験の設計 3.4 の「診察画面の中で完結させるもの」に文書は入っていない） |

### 20.2 職種ごとに見えるもの（8.1 のとおり）

| 見えるもの | 医師 | 看護師・医事職員 |
| --- | --- | --- |
| 一覧の行（種類・版・状態・確定・印刷・交付） | ○ | ○ |
| 下書きの行 | 書き手は［続きを書く］。ほかの医師は書き手と日時、［下書きを破棄する］ | 「下書き」と、書き手と最後の保存の日時だけ。「架空 一郎（医師）が書いています（保存 10:08）。帰る前に渡すかを医師に確かめてください。」 |
| 中身 | 今の版・古い版・取消した版。出所と「手で直した」などの別 | 渡せる今の版の、紙と同じ中身だけ |
| 渡せない理由 | 欄の名前・今の値まで | `handoutBlock` の符号から作る文と、次に誰が何をするかだけ（20.10） |
| 操作 | 訂正・取消・写し・印刷・交付 | 印刷・交付だけ |

項目は画面で隠すのでなく、応答にないものを出さない。管理栄養士の列には「文書」を出さない（REQ-701）。管理者は様式・渡し方・見直しの月数の設定だけ。

### 20.3 診察画面（X）

読む口と時機、足す項目、読めないときの文は、26節（E2a）で決めた。食い違うときは26節に従う。

- **X.指示のタブ**「文書（下書き N）」：上に［療養計画書を作る］［ほかの文書を作る］（使っている様式から選ぶ。様式が2つ以上ある種類は選ばせ、1つなら選んだ状態）、次に「療養計画書の直前の交付 2026/08/27（3か月と20日前）」、その下にこの受付の文書の行（種類・状態・保存か確定の時刻・［続きを書く］か［文書を開く］）。行は、患者の一覧（7.1）を `encounter.encounterId` で絞って作る。
- 作ろうとして 409 `open-draft-exists`（6.2）のとき：「この受付には、書いている途中の療養計画書があります。」と、返った文書の［続きを書く］。2つ目を作る操作は置かない。
- 直前の交付は、**文書ごとに最初に渡した日のうち、最も新しい日**（6.10）。渡し直した日や、訂正した版を渡した日ではない。画面の側で、交付の行から最後の日を計算しない（見直しの時期が先に延びる。HZ-595）。記録がなければ「療養計画書の交付の記録なし」。読めなければ「直前の交付を読み込めませんでした。」で、「なし」と出さない（UI-6-10）。設定の月数を過ぎた（`highlight`）ときだけ注意の形にし、「設定の月数（N か月）を過ぎています」と事実だけを書く。「見直してください」とは書かない（12節、ADR-0007）。`settingUnreadable` なら「見直しの月数の設定を読み込めませんでした。」。
- **X.参照「本日と前回」**の「前回から」の組に、同じ1行を足す。受付一覧・予約一覧には経過を出さない（REQ-333 の4）。
- **DW へ移るとき**：先に SOAP などの書きかけを保存する。保存できなければ移らず、「診察の下書きを保存できませんでした。入力は残っています。」と出す（保存できたか・確定できたか分からないときは、そう書き、「文書を書く画面へは移っていません。」と次にすることを添える。分かったら消す。`visit-flow.md` 14.6・14.7。#1521）。［診察に戻る］は X の同じ受付・X.指示「文書」のタブに戻る。
- **確定の帯**：「文書：下書き 1（文書の画面で確定します）」と出す。「今回確定するもの」の件数に入れず、記録の確定を止めない（文書は別の記録で、確定も別。根拠：推測。1つの窓にまとめると、知らせの確かめが SOAP の確かめに埋もれるため）。記録の確定の完了の知らせに「書いている途中の文書が1件あります。」［文書を開く］を足す（HZ-599）。

### 20.4 文書を書く画面（DW）の配置

```
+ 療養計画書を書く　架空 春子（患者ID 0000101）　本日 09:55 受付 …        [診察に戻る] +
| [前回の計画（08/27）][差し込む値][病名・処方] | 下書き 第1版 保存しました（10:14） [下書きを破棄する] |
| 参照（約42%。読むだけ。別にスクロール）       | 欄（様式の順。別にスクロール）                       |
+ [下書きを保存する] 保存しました（10:14）　　確定できない理由：…　　[内容を確かめて確定する] +
```

- 優先順位：対象の患者と受付 → 右の欄 → 確定できない理由 → 左の参照。訂正のときは見出しを「療養計画書を訂正する（第2版。元：第1版）」、欄の上に「今の文書は第1版のままです」と訂正の理由の欄を置く。
- 前の受付の文書を書くときは、見出しの受付を「2026/11/19（木）10:10 の受付（本日の受付ではありません）」とする（HZ-006 の型）。
- 欄の名前の下に「必須」「手で入れる欄」。氏名・生年月日は「確定した時点の氏名・生年月日を載せます」と読むだけで出す。
- 画面を離れる前（別の患者を開く、［診察に戻る］、DO や別の文書へ移る）に、書きかけを保存する。保存できなければ移らず、入力を残したまま確かめを出す（X と同じ。別の患者を開くときは UI-3-8 の形）。
- 自動の保存は最後の入力から3秒（X と同じ）。保存の状態は右の面の見出しと帯に出し、失敗は残す（UI-4-7）。
- ［内容を確かめて確定する］は、先に保存し、下書きを読み直してから窓を開く（20.7 の「窓の中身の出どころ」）。
- 主な操作（塗りのボタン）は［下書きを保存する］だけ。確定は重い操作の形にする（VD-5-1、UI-2-6）。
- 最初のフォーカス：新しい下書きは記入日の次の空いた欄、続きは最初の空いた必須の欄。なければ見出し。

### 20.5 差し込み・手で直す・前回の写し

**差し込む値**（`do-values.html`）

- 値の欄ごとに、候補を新しい順に全部並べる。どれも選んだ状態にせず、「最新」の印も付けない（REQ-331 の3）。先頭に「この患者の値だけを、新しい順に並べています（10:15 時点）。」。
- 行：値と単位、測った日時か採取日、出所の項目の名前（検査は〔符号〕と検査会社も。HZ-586）、［差し込む］。今日の値には「本日」と日付を両方書く。基準範囲・検査会社の印・目標との比べは出さない（12節）。
- 差し込めない行も消さない。未確認：「未確認のため差し込めない」と［結果を開いて確かめる］（下書きを保存して検査結果 LR のその報告へ。戻ったら候補を読み直す）。単位違い：「単位が違うため差し込めない（mmol/L）」。
- `truncated`：「ほかに前の値があります」［この欄の前の値も見る］。候補が0件：「この患者の体重の記録はありません。」。503：「検査結果を読み込めませんでした。ないとは限りません。」［読み直す］。
- 欄に値があるときは、欄ごとの見出しに「今の値：58.0 kg（手で直した）。差し込むと入れ替わります」。確かめの窓は出さない（下書きで、直前に見えている。UI-5-8）。
- 差し込む・外す・入れ替える保存は `value`・`value2`・`valueDate` を送らず（6.4 の3）、**欄の表示も空にして入力を止め、読み直した値で埋める**。サーバーが断ったとき（書いていないと分かる 400・403・409）だけ、前の表示に戻して「差し込めませんでした。」と理由を出す。応答が届かない・保存の後の読み直しだけが失敗したときは、サーバーでは入っていることがあるので、欄を空のまま止め、「差し込めたか分かりません。」［読み直す］とする（前の値、とくに別の患者の値だったものを、今の値に見せない）。
- 病名・処方の欄も同じ形。`quantityText` をそのまま出し、名前や基準を省かない（HZ-598）。

**欄の下の1行**：「差し込み：検査結果 HbA1c（NGSP）　採取 2026/11/20」／「手で直した　直す前の値：58.4 kg（予診 体重 本日 10:03 測定）」／「手で入れた」。文字で区別し、色を付けない。

**値の日付**：手で直した・入れた値にだけ日付の欄を出す。空なら「日付なし」の札と「空なら紙に『日付なし』と刷ります」。出所の日付も今日も自動で入れない（HZ-597）。今日より後は「今日より後の日付は入れられません（例：2026/12/17）」。今日は日本の日付。

**前回の写し**（`do-write.html`）

- 左に前回の計画の全部の欄を出す。写せる欄にはチェック、値・主病・達成の状況は「写せない欄（今回確かめて入れる）」の組に、日付つきで読むだけで出す。様式の名前・役割・選んだ選択肢の言葉が変わって写せない欄は、元の場所にチェックなしで残し、前回の文の下に「写せません。」と理由を出す（29節の14）。
- チェックは空から始め、「すべて選ぶ」を置かない（HZ-593。根拠：一般の原則。既定の選択は見直さず通されやすい）。［選んだ欄を写す（2）］。
- 今回の欄に文がある欄を選んだら、「次の欄の今の文は消えます：行動の目標」と［やめる］［置き換えて写す］の短い確かめ（UI-5 の「中くらい」）。
- 写した欄の下に「前回から写したまま」か「写した後に直した」の札と、写した元の日付・版（サーバーが比べられなかったときの札は 27節の9）。注意の形にしない（写すこと自体は正しい操作で、注意にすると直させる方向に働く。根拠：推測）。確定の窓でもう一度、欄の名前を並べる。
- 写す元が2つ以上あれば、左の上で日付・版を選ぶ。写せる元がなければ「写せる療養計画書はありません。」。訂正・取消された版は候補に出ない。

**保存の順**（自動の保存・［下書きを保存する］・差し込み・外す・写し・確定の前の保存のすべて。`record-quotations.md` 14.3 と同じ考え）

1. DW に送り口は1つだけ置き、**1つずつ順に送る**。前の応答を受けてから次を送り、`expectedRevision` はいつも前の応答の `revision` を使う。`versionNumber`・`attemptNumber` は、開いている下書きのもの（6.4 の1）。同時に2つ送ると、自分の操作なのに「別の画面で先に保存されています」が出る。
2. 差し込み・外すの保存は、その時点の全部の欄の入力を一緒に送る（6.4 の本文は欄の全部）。直前に別の欄に打った文は、ここで保存される。
3. 写しの口は欄の文を受けないので、**まだ保存していない入力を先に保存し、保存できてから写す**。保存できなければ写さず、「入力を保存できなかったため、写していません。入力は残っています。」と出す。
4. 読み直した値を当てるのは、差し込んだ・外した・写した欄と、**送った後に触っていない欄**だけ。待つ間に打った文を、下書き全体の当て直しで消さない。
5. 並んで待っている操作は、前の操作が断られたら送らない（古い画面のまま続けない）。

**重なり**：409 `draft-revision-conflict` は「この下書きは、別の画面で先に保存されています。入力は残っています。」と、［保存されている内容と見比べる］。今の下書きを左に出し、自分の入力を捨てる操作（［保存されている内容に替える］）は、直前に押した［下書きを保存する］の場所に置かない。保存の応答がないときは「保存されたか分かりません。入力は残っています。通信を確かめて、もう一度［下書きを保存する］を押してください。」とし、「保存していない」と言い切らない。

### 20.6 文書の一覧（DO）と窓口

- 左36%に一覧、右64%に選んだ文書、下に操作の帯。右の紙の中身（7.1 の `paper`）は縮めずに出し、面の中でスクロールする。見出しに「未交付 2・下書き 1」と読んだ時刻、［読み直す］。
- 一覧の組。上から：
  1. **対応が要る文書**（医師だけ。`needsAttention` が真の文書。0件なら組を出さない）。**`counts.needsAttention` が null なら、真の文書がなくても組を出し**、先頭に「対応が要るかを確かめられない文書があります。差し込んだ値の元を読み込めませんでした。」［読み直す］と出す。確かめられない文書（null）は 2〜4 の組に残し、行に「確かめられない」の印（20.10）を必ず出す（印刷する紙の場所が動かず、印のない行にもならない）
  2. **本日の受付**：今日の受付（`todayEncounters`）ごとに「本日 09:55 糖尿病内科」「本日 14:00 内科」と小見出しを付け、受付の時刻の順に**全部並べる**。その受付の文書を、渡した後・取消の後も同じ所に出す（渡した直後に行が動かない）。文書がなければ「この受付の文書はありません。」。ただし、その受付の文書が 1 の組にだけあるときは「この受付の文書は、上の「対応が要る文書」にあります。」（ないと読んで、もう1つ作らせない）。今日の受付がなければ、小見出しの代わりに「本日の受付はありません。」。**`isToday` が真で `todayEncounters` にない受付**（今日、取消した受付。残る文書は取消したものだけ。6.6）の文書は、この組の最後に「本日 09:55 糖尿病内科（取消した受付）」と小見出しを付けて出す（取消した直後に、渡した紙のことが一覧から消えない）。「この受付」とは書かない（会計連携から開いたか列から開いたかで、どの受付か決まらない）
  3. **前の受付（本日の受付ではありません）**：未交付・下書き・訂正中
  4. **前の受付の、渡した文書・取消した文書**

  同じ文書を2つの組に出さない（1 に出したものは 2〜4 に出さない）。今日かどうかは、サーバーの `isToday` だけで分ける。
- **一覧の先頭の1行（直前の交付。#1550。REQ-333 の1・2）**：左の区画の最初（組の見出しより上）に、診察画面（20.3）と同じ文・同じ形（設定の月数を過ぎたら続く文だけを注意の形）で出す。3職種とも同じ。記録がなければ「療養計画書の交付の記録なし」（文書が1件もなくても出す）。値は一覧の応答の `carePlanReview` だけから取り、行の交付日から計算しない（HZ-595）。一覧の応答に項目がなければ、どの職種でも一覧を読めなかった扱いにする（件数の口には医師以外に入らない。26.2）。読み込み中・失敗のときは、この行を出さない（「なし」と出さない）。行の日付と食い違って見えるとき（一覧の療養計画書（取消を含む）に直前の交付より後の日の交付がある、または記録がないのに交付がある）だけ、下に淡い文字で「文書ごとに最初に渡した日で数え、取消した文書は数えません。」を足す。この比べは、1文を出すかにだけ使う。
- 行：種類、版、状態の札、受付の日付（曜日つき）、回、確定した医師、印刷、交付。中の版（渡した古い版など）は1行ずつ出す（6.7 の「数える単位は版」）。**「未交付」の札は、取消していない文書の今の確定版だけ**に付ける。渡していない古い版・取消した文書には付けない（件数と札の数が合い、することのない札を増やさない）。
  - **交付（#1550。REQ-332 の6）**：渡した版の行の中に「渡した記録：2026/12/18 11:22 架空 事務子（窓口で手渡し）」を、右の面の「渡した記録」と同じ書き方で足す（渡し方がなければ（　）ごと省く。氏名を読めなければ「（氏名を読めません）」。2回以上なら全部を応答の順に「、」でつなぐ。折り返し、切らない）。札は状態ごとに1つ：「交付済み」「交付後に訂正」「交付後に取消」（日時と渡し方は札に書かない）。右の面には前の版の記録を足さない（左の行で3職種とも読める）。
- 最初に選ぶのは、**本日の受付の全部を合わせて未交付が1つのときだけ**。2つ以上・前の受付だけのときは選ばず、「左の一覧から文書を選んでください。」（別の文書を刷らせない。根拠：一般の原則）。
- **患者を帰す前に気づかせる**（HZ-599、申し送りの臨床安全 R3）：
  1. 左の列の項目を「文書（未交付 2・下書き 1）」とする。医師には「文書（対応が要る 1・未交付 2・下書き 1）」。0件のものは省き、すべて0件なら「文書」、読めなければ「文書（件数を読み込めません）」。`counts.needsAttention` が null のときは省かず、「文書（対応が要る：確かめられません・未交付 2・下書き 1）」とする（0件に見せない。6.10）。DO の見出しも同じ。
  2. 会計連携 B と処方箋 PS（印刷の後の窓も）に1行の知らせ：「この患者に、渡していない文書が2件あります（うち前の受付 1件）。書いている途中の文書が1件あります。」［文書を開く］。0件は淡い文字で「渡す文書：ありません（11:20 時点）」。失敗は「渡す文書：読み込めませんでした。ないとは限りません。」［読み直す］。
  3. 数は、サーバーの `counts`（6.10。患者の単位）だけを使い、**画面で行を数えない**。DO では一覧の応答の `counts`、ほかの画面では `GET /api/patients/{patientId}/document-counts`（7.1）から取る。受付ごとに数えると、前の受付の未交付が落ちる。訂正中の文書は、今の版が未交付なら未交付に、渡した版なら「下書き」（書いている途中）に数え、行には「渡せない：訂正中」か「訂正中」と出す。
  4. 文書の権限のない職員（管理栄養士・管理者）では、項目を出さないだけでなく**件数の口も呼ばない**。呼ぶと、患者を開くたびに権限の拒否の記録が積もり、本物の拒否が埋もれる。
  5. 件数は、**患者を開いたときに選んだ理由を付けて読む**（ほかの読みと同じ、開いた回の `accessReason`）。それでも 403 `access-reason-required` になったら（開いている間に日付が変わったなど）、理由の窓を出さず「件数を読み込めません」とし（患者を開いただけで窓が重なって出ないように）、**その開いた回では自動で読み直さない**（呼ぶたびに拒否の記録が残る。9.1）。理由は、文書を開いたときに聞く。
  - 受付一覧の行の印・選んだ行の帯のボタンは足さない。一覧の API に文書の口がなく、2段目の印が増えると V-05 の行の高さが、ボタンが増えると帯の1段が崩れるため。窓口の職員は、B か PS を必ず開くと考える【推測】。院内処方で会計連携も使わない医療機関が出たら見直す（20.18）。
- 帯（右の端の2つは職種によらず同じ場所）：医師［訂正を始める］［取消にする］［写しを印刷する］　…　［交付を記録する］［内容を確かめて印刷する］。渡せないときは2つとも押せない形にし、左隣に理由を出す（UI-5-7 の型）。渡せない版の窓は開かない。

### 20.7 確定の窓

V-07 の形（患者とボタンは留め、内容だけがスクロールする）。上から、患者（氏名・カナ・患者ID・生年月日と年齢・性別）、受付・文書・版・様式、「次の内容を確定します。確定した後は、訂正でだけ直せます。」、（訂正の版なら）訂正の理由と渡した事実、知らせ、写したままの欄と日付なしの値の一覧、内容の全体。

- **窓の中身の出どころ**：保存の応答の `revision` を覚え、下書きを読み直し（`GET /api/documents/{id}`）、**同じ `revision` の1つの応答**から、内容・差し込みの値・知らせを全部作る。画面の欄の値から作らない（サーバーが入れる差し込みの値と知らせが含まれないため）。`revision` が違えば窓を開かない（409 の「重なり」の形）。待つ間に書き足されていたら、窓を開かずもう一度保存する。確定で送る `versionNumber`・`attemptNumber`・`expectedRevision` も、その応答の値（窓を開いた後に読み直した別の下書きの番号に替えない。26.7）。
- **待つ間と窓の後**（`ui-guidelines.md` UI-5-10・UI-5-11・UI-7-9。#1148）：［内容を確かめて確定する］を押してから確定の結果が分かり読み直すまで、DW の欄と理由の欄は読むだけにし、差し込み・写し・破棄を止める。押したボタンは `aria-disabled`。確定できたか分からないまま窓を閉じたら（20.13 の6）、欄は読むだけのままにし、確かめる操作を画面に残す。応答を待つ間に離れる前の確かめなどの窓が開いた・画面を離れたら、確定の窓は開かない。窓を閉じたら押したボタンへ戻す。
- **訂正の版の確定**：「訂正の理由：…」と、渡した版があれば「第1版は 2026/12/17 に渡しています。渡した紙は戻りません。第2版は未交付になります。」を、注意の形で出す。渡した紙のことが取消の窓にだけ出ると、別の患者の値を訂正で外す医師に伝わらない（HZ-589）。連絡が要るかは書かない（医師が決める）。
- 知らせは1件ずつチェックする。まとめてチェックする操作は置かない。文は 20.10。チェックがそろうまで［確定する］は押せず、「確定できない理由：HbA1c の知らせを確かめていません」と出す。
- 409 `document-notices-unacknowledged`・`document-source-changed`・`lab-result-unreviewed` は、**窓の内容と知らせを読み直した1つの応答から差し替え、チェックをすべて外し**、「確かめている間に内容が変わりました。もう一度確かめてください。」を窓の上に出してフォーカスを移す。出所が変わったときは窓では通せないので［閉じて直す］。
- 409 `document-too-long`：「紙が10枚を超えるため確定できません。長い欄を短くしてください。」。`facility-profile-missing`：「医療機関の情報が登録されていません。管理者に頼んでください。」。400 `document-incomplete` は窓を閉じ、最初の空いた欄へフォーカスを移す。
- 応答がないとき：「確定できたか分かりません。」と［確定されたか確かめる］（同じ `requestId`）。確かめ直しの失敗では、403・404・400 でも「確定していません」と言い切らない。
- 完了：DO のこの文書へ移り、「療養計画書 第1版を確定しました（10:20）。窓口で印刷して渡せます。」。フォーカスは知らせ。［診察に戻る］を隣に置く。

### 20.8 印刷の窓

重い操作（紙が外に出る）。患者、文書と版、確定した医師、「次の文書を印刷します。印刷は記録に残ります。渡したことは、印刷の後に別に記録します。」、刷る内容の全体と枚数（7.1 の `paper` のまま。画面で組み立てない・数えない）。窓を開くときに文書と患者の詳細を読み直す。最初のフォーカスは［やめる］。確定した版は書き換わらないので、内容の照らしの値は要らない。印刷の設定の文は `prescription-slips.md` 17節と同じにする（用紙は「A4」）。

- **氏名が変わった**（`do-print.html`）：「この紙の氏名は前のものです。確定した後に、患者の氏名が変わりました。」と、紙と今の登録を並べた表、チェック「紙の氏名が前のものであることと、渡す相手がこの患者であることを確かめた」、「新しい氏名の紙が要るときは、医師に訂正を頼んでください。」。今の氏名と `acknowledgedDemographicsVersionId` は、**窓を開いたときに読み直した患者の詳細の、同じ応答から取る**。帯2の値と文書の一覧の ID を組み合わせると、見せた氏名と違う版の ID を送りうる。両者の ID が違えば読み直す。409 `patient-demographics-changed` では、読み直した表に替えてチェックを外し、**新しい `requestId`** で送る（6.8）。
- **生年月日が変わった**：DO では**渡せない理由**（`handoutBlock`）として出し、ボタンを押せなくする（20.6 の型）。窓は開かない。文は 20.10。紙と今の登録を並べた表は、医師の DO にだけ出す（医師でない職員には、紙の生年月日が返らない。8.1）。窓を開いた後に変わったとき（409 `patient-birth-date-changed`）だけ、窓の中身を同じ文と［閉じる］に替える。氏名と両方変わったときもこちら。
- **印刷用の中身**：応答は、頼んだときの印（20.13 の「遅れて届いた応答」）がすべて同じときだけ印刷用の要素に置く。**「開いた回」は窓を開くたびに変える**：窓を閉じた後・ロックの後に届いた応答は、患者・文書・版が同じでも置かない（席を離れた端末で印刷の画面を開かせない。`prescription-slips.md` 17.3 の2と同じ）。印刷が終わった・ロック・ログアウト・失効・患者の切り替え・画面を離れたときに捨てる（同 17.8 と同じ）。行は文字としてだけ描く（HTML として解釈しない）。
- **印刷の CSS を処方箋と分ける**（今の `web/src/prescriptions/slipPrint.css` は、どの画面でも A5 を指定し、印刷用の要素が空なら断りの文を刷る）：
  - 印刷用の要素は、処方箋用と文書用を別に置き、**同時に1種類だけが中身を持つ**。片方に置く前に、もう片方を空にする。
  - 用紙は種類ごとに分ける（名前つきの `@page` を紙の要素に当てる。処方箋は A5、文書は A4）。
  - `#root` はどの画面でも刷らない。DO は紙と同じ中身を画面に出しているので、ここを緩めると、Ctrl+P で印刷の記録も確かめもない紙ができる。
  - 断りの文は、どちらの要素も空のときだけ刷る。文書にも当てはまる「この画面は、渡すための紙ではありません。処方箋と文書は、それぞれの画面の［内容を確かめて印刷する］から印刷してください。」に替える（`prescription-slips.md` 17.8 も、実装の PR で直す）。
- 応答がないとき：「印刷の記録ができたか分かりません。紙は出ていません。」［もう一度試す］（同じ `requestId`）。
- **応答の紙が、窓で確かめた紙でないとき**（患者・文書・版のどれかが違う。すべてのページを照らす。201 でも送り直しの 200 でも同じ）：紙を置かず、印刷の画面も開かない。窓の中身を知らせ（誤りの形）「印刷用に届いた内容が、この窓の患者・文書・版と合わなかったため、紙は出ていません。印刷の記録は残っていることがあります。［閉じる］を押し、患者と文書を確かめてから、もう一度印刷してください。また同じ知らせが出たら、印刷をやめて管理者に知らせてください。」に替え、押せるのは［閉じる］だけにする（同じ `requestId` で送り直しても、同じ紙が返るだけなので［もう一度試す］を置かない）。フォーカスは知らせ。閉じると一覧と文書を読み直し、フォーカスは［内容を確かめて印刷する］（押せなければ文書の見出し）。開き直した窓は、新しい `requestId`・空のチェックで始める。写しの窓も同じ形で、「違う紙」と「印だけが変わった紙」を 20.10 の表で分ける。文は「…［閉じる］を押し、患者・文書・版を確かめてから、もう一度写しを印刷してください。…」。

### 20.9 交付の窓

印刷の後、同じ窓の中身が交付の記録に替わる（窓を重ねない）。DO の帯の［交付を記録する］からも同じ窓を開く。どちらでも、窓の中身を作る前に文書と患者の詳細を読み直す。

- 「第1版を印刷の画面に送りました（11:21。文書の番号 7C21A0D4-5E0B-1。A4 で1枚）。紙の氏名と文書の番号を確かめてください。」。紙が出たかは画面には分からないので「印刷しました」と言い切らない。
- 「紙を渡す前に記録してください。記録した後は直せません。」。先に記録するのは、出所が変わっていればそこで止まり、渡さずに済むため（6.9）。処方箋の［渡したと記録する］とは順が逆なので、ボタンの名前も分けて［交付を記録する］とする。
- **氏名が変わっている**（6.9 の1）：20.8 と同じ表とチェックを出し、`acknowledgedDemographicsVersionId` を送る。印刷の窓で確かめた直後でも**省かず、チェックは空から**始める。印刷で見たのは紙の氏名、交付で確かめるのは目の前の相手だから。DO の一覧にある版の ID を、見せずに付けて送らない。
- **生年月日が変わっている**：DO のボタンが押せないので、窓は開かない。印刷の後に変わっていたら、窓の中身を渡せない理由の文（「紙が手元にあれば、渡さないでください。」を含む）と［閉じる］だけにする。
- **受付**：`encounterId` には**文書の**受付（一覧の `encounter`）を、`handoverEncounterId` には**今日の**受付（`todayEncounters`）を送る。今日の受付が1つなら「本日 09:55 の受付で渡します」、2つ以上なら時刻と診療科を並べて選ばせ（選んだ状態にしない）、なければ「受付なしで記録します」。今日の受付は、窓を開く前に読み直した一覧から取る。読めなければ「ない」と書かず、帯からなら「本日の受付を読み込めませんでした。窓は開いていません。もう一度押してください。」、印刷の後なら窓を進めずに［もう一度試す］を出す。
- その版をもう渡した記録があれば、渡した日時・職員・渡し方と「もう一度記録すると、交付の記録が1件増えます。」を注意の形で出す（止めない。渡し直しがあるため）。
- 渡し方は選んだ状態にしない（見本 `do-handover.html` は選んだ後）。直せない記録のため（14節の3）。
- 最後に刷った版と時刻・職員を出す。今の版を刷っていなければ注意と、チェック「手元の紙に『第2版』と刷られていることを確かめた」（`notPrintedAcknowledged`）。
- 操作の列は［まだ渡さない（閉じる）］　［交付を記録する］。印刷から続けて開いたときだけ、その上の行に［紙が出なかった（もう一度印刷する）］を小さく置く（3つを1行に並べると、氏名の長い患者の 1366×660 で操作の列が切れる）。「後で記録する」とは書かない（先に渡して後で記録してよいと読める）。閉じると未交付のまま残り、列の件数で分かる。
- 完了（201）：「交付を記録しました（11:22）。紙を患者に渡してください。」。窓を閉じて DO の知らせに出し、フォーカスは知らせ。次の未交付があれば、その行を知らせの下に示すだけで選ばない（未実装。28節の「作っていないもの」）。

**断られたとき**（どれも窓の先頭に「まだ記録していません。」と理由を出し、フォーカスを移す）

| 応答 | 文と動き |
| --- | --- |
| 409 `patient-demographics-changed` | 「窓を開いた後に、患者の氏名が変わりました。もう一度確かめてください。」。読み直した表に替え、チェックを外す |
| 409 `patient-birth-date-changed`・`document-source-changed`・`document-notices-unacknowledged`・`correction-in-progress`・`document-cancelled`・`version-not-latest` | 「**この紙は渡さないでください。**」と 20.10 の理由と次にすること。［閉じる］だけにし、DO を読み直す |
| 503 `document-source-unreadable` | 「渡してよいか確かめられません。確かめられるまで、この紙は渡さないでください。」［もう一度試す］ |
| 409 `version-not-printed` | 「最後に刷ったのは第1版です。」と、上のチェックを出す |
| 409 `handover-encounter-required`・`handover-encounter-invalid` | 「本日の受付が変わりました。渡す受付を選んでください。」。一覧を読み直して選び直す |

**応答がないとき**：「記録できたか分かりません。確かめるまで紙を渡さないでください。」［記録されたか確かめる］（同じ `requestId`）。確かめ直しの 200 は「記録はできている」だけで、今も渡してよいとは限らない（6.9 の5）。**200 の後に文書を読み直し**、

- 読み直しを待つ間：「療養計画書（2026/12/12 の受付）第1版の交付は記録されています（11:22）。今も渡してよいかを確かめています。**確かめるまで紙を渡さないでください。**」。知らせは、どの文も文書の名前・受付の日・版から始める。待つ間と、読み直せなかった後に、別の文書・別の窓・別の画面・別の患者へ移ったら、遅れて届いた結果は当てず、枠の知らせ（20.13 の5）に「確かめるまで、紙を渡さないでください。」と残す。
- **記録した版が、今の版でなくなっていた**（訂正の版が確定された）なら、今の版が渡せても、「交付は記録されていますが、**紙を渡さないでください。**新しい版（第2版）があります。一覧から選び直してください。」とし、選んだ状態を外す（手元の紙は古い版。`handoutBlock` は今の版についての答えなので、それだけで決めない）。
- 記録した版が今の版のままで、`handoutBlock` が null で、氏名も確かめたときのまま（今の基本情報の版の ID が、窓を開いたときに読んだものと同じか、変わったのが氏名でない）なら、「交付は記録されています（11:22）。紙を患者に渡してください。」
- 渡せない・氏名が変わったなら、「交付は記録されていますが、**紙を渡さないでください。**」と理由。
- 読み直せなければ、「交付は記録されています。渡してよいかを確かめられませんでした。確かめるまで紙を渡さないでください。」［読み直す］。

### 20.10 出所の状態・知らせ・訂正・取消・写し

**医師への文**（印の文字は `ui-guidelines.md` 4節の表が正本）

| 応答 | 印 | 続く文の例 |
| --- | --- | --- |
| `superseded`（予診・検査） | 出所が訂正された | 体重の予診が訂正されました。今の値：58.9 kg（本日 10:03 測定）。 |
| `superseded`（病名・処方） | 新しい版に変わった | 病名「…」が第2版になりました（訂正か、転帰などの変更）。 |
| `withdrawn` | 出所が取消された | 血圧の予診が取消されました。 |
| `unlinked` | **別の患者の値だった**（太い破線・太字） | HbA1c は別の患者の検査結果でした（結び付けが取り消されました）。 |
| `unknown` | 確かめられない | 検査結果を読めませんでした。今の値とは限りません。 |
| `blockedCorrection` | 取り込めていない訂正あり | この検査結果に、検査会社の訂正が届いていますが、取り込めていません。 |
| `copiedSourceState` `superseded` | 写した元が訂正された | 2026/08/27 の療養計画書は第2版になりました。 |
| `copiedSourceState` `cancelled` | 写した元が取消された | 2026/08/27 の療養計画書は取消されました。別の患者の内容が含まれていないか、写した文を読み直してください。 |

印は、その値を読む所すべてに出す：DW の欄、確定の窓、DO の中身と一覧の行、版の一覧、写しの窓、写しの紙（6.8 の `copy`。「確かめられない」だけは、刷る前に止まるので紙に出ない）。医師が確かめた知らせには「確かめ済み（10:20 架空 一郎）」を添えて残す。

**渡せない理由の文**（`handoutBlock` の符号ごと。医師でない職員には、この文だけを出す。欄の名前・値は返らない）

| 符号 | 文 |
| --- | --- |
| `document-source-changed` | 渡せない理由：差し込んだ値の元が変わりました。医師（架空 一郎）に、訂正か取消を頼んでください。 |
| `correction-in-progress` | 渡せない理由：医師が訂正中です。訂正を確定するか破棄するよう、医師（架空 一郎）に頼んでください。 |
| `document-notices-unacknowledged` | 渡せない理由：医師がまだ確かめていない知らせがあります。［文書］の画面で確かめるよう、医師に頼んでください。 |
| `patient-birth-date-changed` | 渡せない理由：確定した後に、患者の生年月日の登録が直されました。紙の生年月日と年齢が今の登録と違います。医師（架空 一郎）に、訂正を頼んでください。 |
| `document-source-unreadable` | 差し込んだ値の元を読めませんでした。渡してよいか分からないので、印刷できません。少し待って［読み直す］を押してください。 |
| `document-cancelled`・`version-not-latest` | この文書は取消されています。／新しい版（第2版）があります。 |

どの文にも「紙が手元にあれば、渡さないでください。」を続ける。訂正中の医師は下書きの書き手、ほかは確定した医師の氏名を出す。別の患者の値だったことは、窓口の応答に入っていない（8.1）。医師には、同じ理由に、どの欄で何が起きたか（上の表）を足して出す。

- **確定の後の確かめ**：DO の右の面の知らせに、1件ずつのチェックを置く。**全部にチェックがそろうまで［このまま渡してよいと記録する］は押せず、送るのは全部の一覧を1回**（6.7 は、まだ確かめていない知らせの全部とちょうど同じ一覧でなければ断る）。409 `document-notices-changed` は読み直してチェックを外す。出所の訂正・取消・結び付けの取消にはこの操作を出さない。
- **結び付けの取消の知らせ**（LP の知らせと、確かめたと記録する窓。画面の設計は #550 のコメント、作ったのは E1）：その結果を載せた文書・記録の版を、見出し「この結果を載せた文書・記録（N件）」の下に、**1版1行**で並べる。N は畳んだ版も数える。
  - 行の形：「療養計画書 第1版（最新）　確定 架空 一郎　患者に渡した（最後 2026/12/17）。写しを刷った（紹介・情報提供　最後 2026/12/18）」「診察の記録 2026/12/10 第1版（最新）　確定 架空 一郎　写しを刷った（紹介・情報提供　最後 2026/12/18、あなたは 2026/12/18）」。渡した・渡すために刷った・写しを刷ったは別に出し、写しだけを刷った版を「渡していない」だけで終わらせない。「患者に渡した（…）」「写しを刷った（…）」は、紙が外に出た事実なので**太字**にする（両方なら2つとも）。「渡すために刷った」「渡した記録はありません」は太字にしない。
  - 順：患者に渡した → 写しを刷った → 渡すために刷った（「渡した記録はありません」）→ 下書き（「下書き（確定していません）」）→ 渡した・刷った記録がない版（畳む）。
  - 畳む行の名前は、**数えた範囲だけを言う**。取り消した報告の版は「取り消した結び付けでの印刷の記録がない版 N件（取り消した後の印刷は数えていません）」、残っている報告の版は「印刷の記録がない版 N件」。取り消した報告の側は、取り消した後に確かめて刷った写しと、結び付け直した後に刷った紙を数えない（6.7）。「印刷の記録がない」とだけ書くと、紙が外に出ていないと読まれる（HZ-589。PR #1282 の臨床安全 R1）。残っている報告の側は全部の印刷を数える。
  - 状態は**取消を先に見る**：取り消した版は「第N版」のすぐ後に取消の札を出し、「最新」と出さない（取り消した最後の版は、応答の `isCurrent` が真のまま）。古い版は「（訂正済み）」を並べる。`isCurrent` か取消の真偽が応答になければ「（状態を確かめられません）」。
  - 取り消した版に、渡した・刷った記録があれば、並びの最後に1回「取消の前に刷った紙には、「取消」と出ていません。」。取消の前に刷った紙と後に刷った紙は、応答では分けられない。
  - 残っている報告（`remaining[]`）を載せた版は、その報告の行の中に出す。
  - 並びが応答にない・形が違うときは、「この結果を載せた文書・記録を読み込めませんでした。ないとは限りません。」。畳む行に入れない。空の並びなら何も出さない。
  - ［患者を開いて過去の記録を見る］（記録の版が1つでもあるとき、知らせに1つ）：知らせの患者を開き、過去の記録を出す。取り消した記録が載っていれば、取り消した記録も出した一覧で開く。押したボタンは消えるので、フォーカスは「過去の記録：…」の見出しに移す（待つ間に別の所へ移っていたら奪わない。UI-7-6）。文書の版の［患者を開いて文書を見る］は、文書の画面（E2）と一緒に置く。
- **交付の状態**：未交付／交付済み／交付後に訂正／交付後に取消。古い版の札は「訂正済み（第2版に置き換え）」と並べる。
- **訂正**：［訂正を始める］は、対象の患者・文書・版と、「訂正を始めると、確定するか破棄するまで、今の版（第1版）を印刷・交付できません。」を確かめる短い窓から DW へ。理由は DW の欄で入れる（開始の口は理由を受けない。6.6）。訂正の下書きがある間、DO とほかの医師には「訂正中」。
- **取消の窓**：患者と内容の全体、理由（1〜200字）。渡していれば「この文書は 2026/12/17 に渡しています。取消にしても、渡した紙は戻りません。」、別の患者の値があれば「渡した相手への連絡が要るかを決めてください。」。渡した事実の知らせは、内容の区画の先頭に置く（交付の窓と同じ形。区画の外に並べると、応答の知らせと重なったときに 1366×660 でボタンが画面の外に出る）。留めるのは、患者・文書の行・応答の知らせ・理由の欄・ボタンだけにする。
- **破棄の窓**（書き手でない医師）：「中身は表示できません。書き手：…、最後の保存：…」と理由。
- 理由の欄の下に「ほかの患者の氏名や患者IDは書かないでください。」（申し送り。理由は文書に残り、消せない）。
- **記録の訂正の理由の欄**（診察の記録・追記・栄養指導の記録。E1）：欄の名前の行に、1行で「ほかの患者の氏名・患者IDは書かないでください」。欄の下に行を足すと4欄が狭くなるので、名前の行に置く。取消の窓の文は変えない。
- **写し**（医師だけ。#550 の「写しの窓の追補」と `copyPaper` の答え。作ったのは 30節）：
  - **入口**：今の版は下の帯の［写しを印刷する］（取消した文書なら最後の版）。古い版は、右の面の「前の版」の行のボタン［第1版の写しを印刷する］。版を選ぶ欄は置かない（選んだままに気づかず、別の版を刷る）。「前の版」は医師だけ・前の版があるときだけ、1版1行で新しい順。**置き場は右の面の一番下**（今の版の知らせ・確かめの欄・確かめ済み・紙の中身の後）。中身より上に置くと、版が増えるほど今の版の知らせと中身が下がり、1366×660 では見えなくなる（PR #1488 の画面 U1。#550 の追補の1の「「刷った記録」「渡した記録」のすぐ下」は取り下げた）。一覧を読めないときは「前の版を読み込めませんでした。ないとは限りません。」。医師には「写しを刷った記録：（日時・医師・目的）」も版ごとに出す。
  - **窓に出すもの**：版の読み（`GET …/versions/{versionId}`）1回の応答だけを使う。留める所に、患者・受付・文書・版・版の状態（`copyText` から「写し」を除いた文）・知らせ。送る所に、上から、断り（患者に渡す文書としては使えない・記録に残る・「写しは、患者に渡す文書の交付には数えません。」）→ 目的（開示の求め／紹介・情報提供／その他。選んだ状態にしない）→ 欄ごとの印（上の表の全部。氏名・生年月日が変わったことも）と、別の患者の値ごとのチェック → **紙の中身の全体**（`copyPaper` のまま。画面で組み立てない・数えない）→ 印刷の設定の文。受け取った人がその紙で診療しうるため、印だけで済ませない（UI-5-1）。**写した元のさらに元の変化**（6.7）は、直接の写し元の印があっても別に出す：直接の印と重なるので外すのは、種類も相手の文書も同じ知らせだけ。
  - **別の患者の値が載る版**は、値ごとのチェック「別の患者の値が載ることを確かめ、写しが要ると判断した」がそろうまで押せず、チェックした行の ID を送る（6.8）。元を読めない版・未確認の結果がある版は、紙の中身は出し、ボタンは押せない。
  - **届いた紙の照らし**：201 と送り直しの 200 の両方で、**印刷の画面に渡す前に**、窓の `copyPaper` と全ページを上から順に比べる。サーバーは「窓で何を見たか」を受け取らず、窓を開いた後に付いた「※」や登録の変化では止めないため（6.8）。

    | 順 | 比べるもの | 違えば |
    | --- | --- | --- |
    | 1 | 題、版、氏名の行、生年月日、訂正版の文、`copyText` があること、`isState` が偽の段の文（空の段を除き、ページをまたいで順につなぐ）、文書の番号（`referenceOf(documentId, printNumber)`） | 「違う紙」（20.8）。紙を置かない |
    | 2 | `copyText`・`referenceText`・`issuedText` を除いた紙の全体がちょうど同じか | 「印が変わった」。紙を置かない |
    | 3 | `copyText`（版の状態） | 刷って、版の状態が変わったことを知らせる（26.5） |

  - **印が変わったとき**：「刷る間に、紙に出る印が変わったため、紙は出していません。印刷の記録は残っています。**変わった印：体重に「※出所が訂正された」が付きました。**もう一度確かめて、写しが要るなら印刷してください。」を、窓の留める所に出し、フォーカスを移す。3件からは先頭の2件と「ほか N件」。版と患者を読み直して中身を替え、チェックを全部外し、新しい `requestId` にする。**目的は残す**（なぜ要るかは、値の元が変わっても変わらない）。変わった印の文は説明だけに使い、刷るかの判断に使わない。
  - 409 `copy-unlinked-unacknowledged`・`print-content-changed` は「刷る内容が変わりました。もう一度確かめてください。」、503 は「差し込んだ値の元を読めないため、写しを印刷できません。」とし、どちらも同じく読み直す。読み直しに失敗したら、前の中身を出さず刷らせない（UI-6-11）。読み直しが終わった直後の、続けての押しは受けない（UI-5-6・UI-5-12）。
  - **刷った後**：印刷の画面が閉じたら窓も閉じ、完了の知らせを文書の画面に出して、そこへフォーカスを移す。交付の窓には進まない。
  - 印が変わって紙を出さなかった印刷も、サーバーには1件の記録が残り、結び付けの取消の知らせには「写しを刷った」と出る。実際より多く知らせる側なので受け入れる（少なく知らせると、外に出た紙に気づけない。HZ-589）。

### 20.11 紙の型（A4）と記録の版の印刷

`do-paper.html` と、字の幅を測る一時の見本を撮り、最も長い架空の値で字と段を数えた（Chromium、Noto Sans CJK。実際のプリンターとほかの字体では確かめていない）。

| 項目 | 値 |
| --- | --- |
| 紙・余白 | A4 縦、上下 12mm・左右 15mm（中身の幅 180mm） |
| 文字・段 | 本文 10.5pt、1段 5.5mm |
| 頭・足 | 頭 32mm（題 8.25mm、版、氏名・生年月日 1行 8.25mm、写しの枠 約6.3mm、訂正版の文 5.5mm）、足 6mm（文書の番号、版、出力日時、N枚中M枚目） |
| 本文 | **1ページ40段**（220mm。残りは約235mm で、余りを見込んだ） |
| 欄の名前の列 | 47mm（右の余白 2mm を引いて 45mm。太字の全角12字は 44.45mm）、**1行12字**で割る |
| 値の列 | 133mm、**1行34字**で割る（全角34字は 125.9mm。約1.9字の余り） |

- **字の数え方**：全角は1。半角は、`M`・`W`・`m`・`w`・`@`・`%` を1、ほかを 0.7 と数える（34字の行に、数字なら48字まで）。測った幅は、数字 0.60、`H`・`N` 0.66、`%` 0.70、`M`・`W` 0.82（全角を1として）で、処方箋の紙の 0.5 で数えると、数字だけの行が列の幅を超える。処方箋の紙は折り返して受けるが、この紙は折り返さない（`white-space: pre`）ので、右の端の字が黙って切れる。字の幅の関数は、半角の幅を紙ごとに受ける（3.3）。割るのはサーバー。
- **数値の途中で行を割らない**（HZ-586・HZ-598。PR #1226 の臨床安全 M1）：字の幅だけで割ると、「1回0.」と「5錠」、「1」と「30/80 mmHg」のように分かれ、紙は院外に出るので、次の行だけを読んだ人が10倍の量や別の目標と読む。次の1つながりは、まとまりごと次の行へ送る。
  - 数：全角・漢数字・上付き・分数の字を含む数字と、その間の小数点・桁の区切り・`/`・`:`・`-`・`〜`・`×`・`^`（`/`・`-`・`〜`・`×` は前後の空白1つも）。英字の付いた数（`HbA1c`・`B12`）も1つと見る。
  - 頭の `<` `>` `≦` `≧` `-` `±` など、後ろの単位（空白1つまで空けた英字・`%`・`℃` の単位と、錠・単位・カプセル・包・mg/日 などの決まった語）。決まった語にない単位は次の行に離れうるが、数は割れない。
  - まとまりが1行（34字、欄の名前は12字）より長いときだけ、単位、数の順に割る。はみ出させず、字も落とさない。
  - 行の終わりが空くので、段が増えることがある。確定の10枚の上限は同じ関数で数えるので、そろう。処方箋の紙の数え方（字の幅の合計だけを使う）は変わらない。
- 長い欄は段で割り、次のページは欄の名前に「（続き）」を付ける。欄の最初の段だけがページの最後に残ってもよい（ページ数を変えないため）。
- 値の行は「7.4 %（2026/11/20 採取）」「58.0 kg（日付なし）」。測った値は「測定」。
- 撮って測った結果：40段・39段とも本文の枠に収まり、欄の名前60字は5段、数字48字・大文字48字・`M` と `W` の34字の行も列からはみ出さない。
- **すべてのページ**に頭と足を刷る。写しは題の下に枠で「写し　訂正済み（第2版に置き換え）」。
- 写しの欄の状態（6.8）は、値の下に1段で「※別の患者の値だった」のように刷り、段に数える。
- 頭の高さは、題・氏名の行数・写しの枠・訂正版の文を足して決め、**32mm を超えた分を段に切り上げて本文の段から引く**（切らない。字も縮めない）。氏名が1行なら写しと訂正版の文が両方出ても 28.0mm で収まる。氏名が2行で両方出ると、撮って測ると 36.3mm なので、頭を1段（5.5mm）高くし、本文は39段になる（`do-paper.html` の（6））。氏名の行数は 13pt の字の幅で数える。
- 登録の変化の文（6.8）は頭に1段（5.5mm）を足す。上の決まりで計算すると、写しと訂正版の文も両方出る紙で、氏名1行なら 33.5mm で本文39段、2行なら 41.8mm で本文38段になる。通し試験（`documents-copy` 3本目）で2行の紙を測ると、頭は 42.0mm、本文は38段で、枠（224.9mm）に収まり、どの字も切れない（1行の紙は測っていない。頭が短く、余りはこれより大きい）。
- 1つの行に大きさの違う字（氏名と「様　生年月日」）を並べると、行が決めた高さより伸びる（直す前は 0.8mm 高く、（6）の頭があふれた）。小さい字の行の高さを0にして防ぐ（`do.css`）。
- **記録の版の印刷**（7.4）：同じ型。**すべてのページの頭の題**を「栄養指導の記録（管理栄養士）」のように種類と書いた職種にし（本文の1行目だけだと、2枚目が医師の記録に見える。HZ-519）、版と状態を並べる。足は「患者番号」（文書の番号はない）。入口は過去の記録 H の、版を開いた表示の［この版を印刷する］（医師だけ）。窓で目的を選び、患者・記録の日付・版・状態と内容の全体を出す。訂正の理由の文は出さず、紙と同じ「訂正の理由あり（この紙には入っていません）」を出す（窓で読んだ文が紙に載ると思わせない）。「追記が2件あります。この紙には入りません。」。結び付けの取り消された検査結果の引用（`sourceKind` が `lab_result` で `sourceState` が `withdrawn`）があれば、文書の写しと同じチェックを求め、`quotationId` を送る。予診の取消の引用には、印だけを出してチェックを求めない（7.4）。503 `quotation-source-unreadable` は「引用した検査結果の元を読めないため、この版を印刷できません。」。遅れて届いた応答を置かないこと・中身を捨てる場面も、文書の印刷と同じ（20.8・20.13）。E1 で作った窓の細部：
  - **版の状態**は、紙の写しの枠から「写し」を除いた文と同じにする（取消を先に見る）：「最新」「訂正済み（第3版に置き換え）」（すぐ次の版でなく、一番新しい版）「取消（2026/12/20）」「取消（2026/12/20。この版は第2版に置き換え）」。
  - **4欄のほかに紙に刷られる中身**（7.4.3）も、「刷る内容」の区画の中、S の前に1行で出す：栄養指導の記録は「時間 30分　個別」（版の表示と同じ言葉。紙は「指導の時間 30分」「指導の形 個別」）、追記は「追記した元の記録　第1版」（紙にはその日付も載る）。刷る医師は書き手でないことがあるので、窓で見ていない中身を院外に出させない。この項目が応答になければ、版を読み込めなかったとして止める。
  - **開くときに、版と版の一覧を読み直す**。後ろの版の表示を開いた後に付いた取消の印を、押す前に出すため。読めるまで［印刷する］を出さず、読めなければ「この版を読み込めませんでした。」と［読み直す］。
  - **刷る前に読む知らせ**（7.4.2 の (b)）：引用の下に「同じ検体かもしれない別の報告で、この患者との結び付けが取り消されたことがあります。取消の理由は、結果を開くと読めます。」と［閉じて結果を開く］。引用は本文の後ろにあって開いた直後に見えないことがあるので、スクロールしない所に**注意の形**（破線の枠と淡い地）で1行「印刷の前に読む知らせが2件あります（HbA1c　採取 2026/12/01 ほか 1件）。」も出す。チェックは求めない。
  - **登録の変化**：「確定の後に、氏名（生年月日）の登録が変わりました。紙には、確定したときの氏名（生年月日）が載ります。」。変わった項目だけを出し、値は出さない。
  - **409 `copy-unlinked-unacknowledged`**：版を読み直し、「刷る内容が変わりました。もう一度確かめてください。」を出してチェックを外す。選んだ目的は残す。409 が返すのは符号だけなので、足りない引用は読み直した版から出す。
  - **409 `lab-result-unreviewed`**：「紙は出ていません。次の検査結果を、医師がまだ確認していません。この結果か、同じ検体かもしれない別の結果で、この患者との結び付けが取り消されたことがあるため、確認するまで印刷できません。」と、止めた引用（`quotationIds`）ごとに項目・値・採取日と［閉じて結果を開く］、「確認すると、この結果は、確認する医師の「未確認の結果」から消えます。」（HZ-541）。窓の版にない ID なら、版の読み直しを案内する。
  - **409 `record-context-mismatch`**・患者番号か版の違う紙：紙を出さず、窓を閉じて患者を開き直すよう案内する。送り直す操作は置かない。
  - **結果が分からないとき**：「印刷の記録ができたか分かりません。紙は出ていません。」と［もう一度試す］（同じ本文）。記録の版の印刷は `requestId` を持たない（7.4）ので、最初の記録ができていれば、送り直しで印刷の記録は2件になる。その後に断られても「最初に送った印刷の記録ができたかは、分かりません。」を残す。
  - **刷った後**：印刷の画面が閉じたら窓も閉じ、版の表示に「第2版の印刷を記録し（目的：紹介・情報提供）、印刷の画面を開きました（10:20）。紙が出たか、氏名と患者番号を確かめてください。紙を出さなかったときも、印刷の記録は残ります。」を出してフォーカスを移す。**応答の `copyText` が、窓に出していた版の状態から作る文と違う**とき（窓を開いている間に、別の医師が訂正・取消した。サーバーは 409 にせず、新しい状態の紙を返す）は、同じ知らせに「刷る間に、版の状態が変わりました。紙には「写し　訂正済み（第2版に置き換え）」と出ています。この版を渡してよいか確かめてください。」を注意の形で足す（かぎの中は応答の `copyText` のまま。PR #1282 の臨床安全 R2）。印刷の画面で取りやめたことは画面には分からないので、「印刷しました」と言い切らない。
  - 窓は広い形。最も長い氏名とカナ、4欄の長い版で、上の知らせが出ても、1366×660 で患者と2つのボタンが窓の中に残る。

### 20.12 様式・渡し方・見直しの月数（管理者）

- **一覧**：設定の中の「文書の様式」に、名前・種類・今の版と日付・「使っている／使わない」を並べ、［直す］［使わない様式にする］（使わないものには［また使う］）。［新しい様式を作る］。0件なら「文書の様式がありません。作るまで、医師は文書を書けません。」。
- **新しく作る**：種類（後から変えられない。選んだ状態にしない）・名前・紙の題を入れると、氏名・生年月日の欄が1つ入った表から始まる（消せない）。帯のボタンは［第1版として保存する］。目標値・例文を入れた見本の様式は出さない（12節）。
- **使わない様式にする**：「新しい文書に選べなくなります。書いている途中の文書と確定した文書は変わりません。」の短い確かめ。
- **欄を足す・直す窓**：種類（紙に出る言葉で。「文」「値」「血圧（上と下）」「選択肢」「引用の一覧」など 5.2 の表）→ 種類に要るものだけを出す：欄の名前（60字まで）、必須、文なら役割（達成の目標・行動の目標・指導の内容・達成の状況・その他。前回から写せる役割にはその旨）、選択肢なら言葉を1行に1つ（30まで）、値なら何を載せるか（予診の項目・検査結果・医師が手で入れる）と単位。検査結果は、検査会社を選び、届いたことのある項目を名前・〔符号〕・単位で並べて選ぶ（20まで）。項目を選ぶまで単位は出さず、単位の違う項目は一緒に選べない。
- 様式を直す画面：欄の表（順・欄の名前・種類・単位・何を載せるか・必須）に［上へ］［下へ］［直す］［外す］。**氏名・生年月日の行に［外す］を出さず**「外せません（すべての紙に載せます）」。
- 検査の欄は、項目の名前・〔符号〕・検査会社を欄の名前と同じ行に並べ、保存の前に目で照らせるようにする（HZ-586 の残る危険）。同じ単位の別の項目は機械では止まらないので、欄を足す窓に「欄の名前と検査の項目が合っているか確かめてください。」。
- ［第2版として保存する］。隣に「書いている途中の文書と確定した文書は、第1版のまま変わりません。」。確かめの窓は置かない（前の版に戻して保存し直せる）。
- 渡し方は名前の一覧と［使わない］。見直しの月数は今の設定の画面に1行足す：「療養計画書の見直しの目安（月）。空なら強調しません。」。既定の数を画面から示さない（12節）。

### 20.13 状態ごとの表示

| 状態 | DO | DW |
| --- | --- | --- |
| 空 | 「この患者の文書はありません。」 | 候補・写す元の空は 20.5 |
| 読み込み中 | 「文書を読み込んでいます…」。前の患者・前の文書の中身を残さない | 同じ。欄は読めるまで入力させない |
| 失敗 | 「文書を読み込めませんでした。ないとは限りません。」［読み直す］ | 「下書きを読み込めませんでした。」 |
| 権限なし | 列に項目を出さない。直に開いたら UI-6-6 の文 | 同じ |
| 403 `access-reason-required` | 既にある理由の窓（一覧・中身・候補・写す元・印刷の応答のそれぞれ）。件数だけの読みでは窓を出さない（20.6） | 同じ |
| ロック・失効 | 中身を捨てる。印刷用の要素も | 前もって保存してあるもの以外は残らない（UI-6-3） |
| 同時に変わった | 押した操作の 409 の理由と読み直し | 20.5 の「重なり」 |

**遅れて届いた応答**（DO・DW・X.指示「文書」・記録の版の印刷の、**読みと書き込みのすべて**。成功・失敗・送り直しの 200 のどれも。HZ-006・007）

1. 要求を送るときに、患者を開いた回・患者・受付・文書・版と、窓から送ったなら窓を開いた回を覚える。
2. 応答が届いたとき、**どれか1つでも今と違えば、成功も失敗も当てない**：窓を開かない、画面を移らない、`revision` を当てない、欄に値を入れない、知らせを今の患者・今の文書のものとして出さない、フォーカスを動かさない。画面が外れた後は、今の患者を外れた画面の古い値と照らして通さない。
3. 患者が同じでも、別の文書（療養計画書と紹介状）なら同じに扱う。患者の照合だけでは止まらない。
4. 応答の患者・文書の ID がある口（読み・印刷）は、それとも照らす。記録の版の印刷の応答には患者と記録の ID がないので、1 の印に加えて、**紙の全ページの患者番号と版**を窓の患者・版と照らし、違えば刷らない（25節の1）。文書の写しの窓は、版の読みの `documentId`・`patientId`・`versionId` を照らす。写しの印刷の応答には ID がないので、紙の全体を窓の `copyPaper` と照らす（20.10）。
5. 書き込みの結果を捨てたら、黙って消さずに知らせる（**自動の保存が成功した**ときだけは除く。自動の保存の**失敗**は知らせる：「前に開いていた文書の、最後の入力を保存できませんでした。その文書を開いて、足りない所を確かめてください。」。黙ると、書いた文が消えたことに気づかない。HZ-110）：
   - 患者が替わった：枠の知らせ「別の患者を開いたため、前の患者の文書の操作（交付の記録）の結果を画面に出しませんでした。前の患者の「文書」を開いて確かめてください。確かめるまで、紙を渡さないでください。」。前の患者の氏名は出さない（今の患者の画面に、別の患者の名前を置かない）。
   - 同じ患者の別の文書・一覧に移った：「療養計画書（2026/12/17 の受付）の確定の結果を、画面に出しませんでした。文書を開いて確かめてください。」。
   - ロック・ログアウト・失効：何も出さない。
   - 記録の版の印刷の枠の知らせは、過去の記録の画面では本体の区画の上に留める（押したボタンは面を下へ送った先にあり、区画の頭に置くだけでは同じ患者のまま届いたときに見えない）。フォーカスは奪わない。閉じても面は動かさない（知らせが頼む［この版を印刷する］が画面の外に出ないように）。ほかの画面では区画の頭に置くだけで留めない（継続管理の「この作業の患者」や検査結果の報告の見出しも同じ所に留まるので、隠してしまう。HZ-006）。
6. 確定・印刷・交付・取消などの窓は、送信中も［閉じる］と Esc で閉じられる（応答が来ないときに閉じ込めない。`prescription-slips.md` 17.3 と同じ）。「閉じても、記録は進んでいることがあります。閉じた後は、文書の一覧で確かめてください。」と出す。閉じた後に届いた応答は当てず、DO を読み直して 5 の知らせを出す。写しの印刷の結果を捨てた知らせは、操作の名前を「写しの印刷」（患者が同じなら「第1版の写しの印刷」）とし、最後を「写しの紙は出ていません。」にする（渡すための「印刷」と読ませない。捨てた応答の紙は置かないので、紙のことは言い切れる。HZ-592・HZ-596）。

**患者の取り違えの 409**（`document-context-mismatch`・`document-source-not-of-patient`・`copy-source-not-of-patient`。HZ-008・HZ-101）：「開いている患者と、この文書（差し込む値・写す元）の患者か受付が合いません。何も保存していません。」。確定が断られたときは、終わりの文を「確定していません。」に替える（確定の前の保存は済んでいるので、「何も保存していません」は事実と違う）。DW の入力は読むだけにして残し、自動の保存を止め、窓は閉じる。［患者を開き直す］だけを置き、画面が患者・受付を推し量って送り直す操作を置かない。

時刻の自動の読み直しはしない（中身を返す読みは閲覧の記録が残る）。DO・B・PS の件数は、画面を開いたとき・自分の操作の後・［読み直す］で読み直し、読んだ時刻を必ず添える。

### 20.14 手数・キーボード・フォーカス

| 案 | 場面 | 始まり → 終わり | 目標（操作／画面の移り） |
| --- | --- | --- | --- |
| K-32 | 医師が継続の療養計画書を作る | X を開いた状態 → 「確定しました」 | 17 ／ 2（X → DW → DO）：文書のタブ、作る、写す欄を選ぶ×4、写す、差し込む値のタブ、値の差し込み×4（身長・体重・血圧・HbA1c）、継続、主病×2、内容を確かめて確定する、確定する。文字の入力と、知らせがあるときのチェックは数えない |
| K-33 | 医事職員が文書を刷って交付を記録する | B か PS の知らせ → 「交付を記録しました」 | 6 ／ 1：文書を開く、内容を確かめて印刷する、印刷する、印刷の画面の［印刷］、渡し方、交付を記録する |

K-25・26 は栄養指導の記録（#1126）が先に使ったので、振り直した。K-32 は E2a で `experience-design.md` 6節の表と `web/e2e/support/kTargets.ts` に足し、通し試験 `document-write` で数えた。K-33 は E2b で両方に足し、通し試験 `documents-counter` で数えた。K-33 は減らさない：印刷と交付を1つにすれば減るが、刷っただけの紙が「交付済み」になる（HZ-592）。

- Tab の順は見た目の順。DW は 見出し → 左のタブと行 → 右の欄 → 帯。右の［候補を見る］は左の該当の欄の見出しへ、［差し込む］の後は右のその欄へフォーカスを移す。
- 操作で消えるボタンの後：［差し込みを外す］→ その欄。写しの後 → 写した最初の欄。［下書きを破棄する］→ DO の知らせ。［このまま渡してよいと記録する］→ DO の知らせ。どこでも body に落とさない（UI-7-6）。E2a のほかの行き先は 27節の14。
- 待つ間に職員が別の欄へ移っていたら、フォーカスを奪わない。近道のキーは足さない。

### 20.15 画面のために決めた約束（設計担当の決定。PR #1157）

画面の設計が頼んだことと、設計担当（`architect`）の決定。**約束の正本は、右の節**。

| 番号 | 決めたこと | 頼みからの違いと理由 | 場所 |
| --- | --- | --- | --- |
| A1 | 患者の一覧に、文書ごとの受付（`encounter`）、今日の受付の並び（`todayEncounters`）、件数（`counts`）を返す | 文書の受付だけでは、交付の窓で渡す受付を選べない。件数の数え方もサーバーで1つにする | 6.10・7.1、4節 |
| A2 | 確定した版ごとに、渡せない理由の符号 `handoutBlock` を返す。受付ごとの文書の一覧の口は作らない | 6.8 と同じ関数の答え。受付の一覧は使う画面がなく、残すと前の受付の未交付が落ちる | 6.8・7.1 |
| A3 | 下書きの書き手の氏名と最後の保存の日時を、全職種に返す | 頼みのとおり | 7.1・8.1 |
| A4 | 生年月日の変化は、職員の確かめで通さず、409 `patient-birth-date-changed` で医師の訂正に回す | 頼みのとおり。画面だけで止めても守りにならない | 6.8・6.9、ADR-0063 の決定4 |
| A5 | 写しの紙に欄ごとの状態を刷る。別の患者の値が載る版は、見た行の一覧がちょうど同じでなければ 409、出所を読めなければ 503 | 確かめを真偽でなく行の一覧で受ける（確かめた後に増えた行を通さない）。記録の版の印刷も同じ守りにした（セキュリティ R4） | 6.8・7.4 |
| A6 | 印刷・交付の 409 は、職種によらず符号だけ。一覧でも、医師でない職員に状態の種類を返さない | 409 だけでなく一覧も絞る。画面の言い換えだけでは、応答に残る | 6.8・8.1 |
| A7 | 確かめた氏名の版・刷っていない版・別の患者の値の確かめを、印刷・交付の行に残す | 追記だけの表なので、後から足せない | 5.6・11節 |
| A8 | 件数だけの読みの口を分け、閲覧の記録の対象の種類を分ける | レビューで足した（セキュリティ R3）。文書を見ていない職員の記録に、本当に開いた記録が埋もれない | 7.1・9.1 |
| A9 | 「対応が要る」は、当たった条件の全部から決め、出所を読めなければ null を返す。渡した版では、病名の更新と生年月日の変化だけなら数えない | 2回目のレビューで決めた（設計 N1、臨床安全 R2・R3）。読めないことを0件に見せず、渡し終えた文書で件数を埋めない | 6.10・7.1 |

### 20.16 申し送りへの答え（#550 のコメント）

| 申し送り | 答え |
| --- | --- |
| 生年月日・年齢の誤り（臨床安全 R1） | 6.8・20.8（A4） |
| 確かめた事実（R2）・目的 | 5.6（A7）・20.10 |
| 前の受付の書きかけ・未交付（R3） | 6.10 の件数、20.6 の組と3つの気づかせ方 |
| 一覧の受付（R4） | 7.1（A1） |
| 写しと別の患者の値（セキュリティ R1） | 6.8・20.10（A5） |
| 409 の中身（同 R2） | 6.8・8.1（A6） |
| 理由の欄に別の患者のことを書く | 20.10 の案内の文 |

`hazards.md` には、画面の対策と確かめる予定（DOC-V の番号）を、この PR で足した（HZ-006・007・008・110・141・519・583・587〜593・596〜599）。試験の名前は、実装の PR で足す。

### 20.17 実装の後に何を見て確かめるか

「最も長い」＝氏名21字・カナ30字の患者、80欄の様式、文の欄1000字。大きさの指定がなければ 1366×768 と 1366×660。通し試験は領域でなく項目ごとに確かめる。

| 番号 | 主張 | 確かめる状態 | 確かめ方・担当 |
| --- | --- | --- | --- |
| DOC-V1 | DW で、対象の患者・受付、保存の状態、確定できない理由、2つのボタンが見える | 医師。最も長い。最後の欄まで送った後。保存の失敗が出た状態も | 通し試験（`qa`） |
| DOC-V2 | 候補はこの患者の値だけで、どれも選ばれておらず、日付・項目の名前・符号・検査会社が出る | P1・P1'（同じ読み）の両方に体重と HbA1c。未確認・単位違い・`truncated` を1件ずつ | 通し試験 |
| DOC-V3 | 差し込み・入れ替え・外しの保存に `value`・`value2`・`valueDate` がなく、読み直すまで前の値が見えない。別の欄に打った文が残り、誤った「別の画面で先に保存されています」が出ない | 手で直した値のある欄を入れ替える。応答を遅らせる。別の欄に打った直後（3秒より前）に差し込む。自動の保存の応答を遅らせて差し込む。差し込みの読み直しを待つ間に別の欄に打つ。応答を捨てる・読み直しだけ失敗させる（前の値に戻らない） | 画面の試験（送った本文と順、`expectedRevision` を見る） |
| DOC-V4 | 写す欄は空から始まり、写した欄に札が出て、文のある欄は確かめなしに消えない。別の欄に打った直後に写しても、その文が残る | 文のある欄とない欄を1つずつ選ぶ。「達成の状況」に打って3秒より前に［選んだ欄を写す］。先の保存が失敗したら写さない | 通し試験と、画面の試験（保存の失敗） |
| DOC-V5 | 窓に出た文・差し込みの値・知らせと、確定される版が同じ | 保存の応答を遅らせ、その間に欄に打つ（**欄は読むだけで、打った字は入らない**。20.7。結果が分かって窓を閉じれば、また書ける）。保存の後、読み直しの前に、別の画面が下書きを保存する（窓が開かない）。確定の結果が分からないまま窓を閉じる（欄は読むだけのまま、［確定されたか確かめる］が画面に残る）。待つ間に、離れる前の確かめの窓が開く（確定の窓は開かない）。窓を開いた後に、別の画面がその下書きを保存・確定・破棄する、確定して訂正を書きかける（26.7）。渡した第1版の訂正を確定する（理由と渡した日が出る。E2b） | 画面の試験 |
| DOC-V6 | 確定・印刷・交付・取消・写しの窓で、患者と［やめる］・実行のボタンが見える（V-07 の項目） | 最も長い。確定は知らせ3件。開いた直後・最後まで送った後・送信中・失敗・結果が分からない間 | 通し試験 |
| DOC-V7 | 409 で窓の内容と知らせが替わり、チェックがすべて外れ、フォーカスが知らせに移る | チェックを1つ入れた後、別の接続で出所を変える | 画面の試験と、通し試験1本 |
| DOC-V8 | 窓口の列・B・PS に、前の受付の未交付と下書きの件数が出る | 医事職員。今日の未交付1・下書き1、前の受付の未交付1。**今日の受付が2つ（09:55 と 14:00）で、未交付が 09:55 にだけある患者を、14:00 の会計連携から開く**（「本日 09:55」の下に出て選ばれる。両方に1つずつなら選ばれない）。渡した版の訂正中。0件・503・403 `access-reason-required`（理由の窓が出ず、同じ開いた回で呼び直さない）。理由を選んで開いた患者（理由が付いて送られ、数が出る）。管理栄養士（口を呼ばない）。**医師**：検査結果を読めない（列と見出しに「対応が要る：確かめられません」、組1に読み直し、行に「確かめられない」が出て、ほかの件数は残る）。本日の文書が組1に移った（「上の「対応が要る文書」にあります」）。本日の文書と受付を取消した（組2の最後に出る） | 通し試験。件数の文の全体を照らす |
| DOC-V9 | 医事職員・看護師の DO に、下書き・渡せない版の中身、欄の名前、理由の自由記述が出ない | 下書き、訂正中、出所の訂正、`unlinked`、取消、生年月日の変化の6件 | 画面の試験。偽の応答は 8.1 の実物から写す |
| DOC-V10 | 改姓は、印刷でも交付でも表とチェックで通り、見せた氏名の版の ID を送る。生年月日の変化は、どちらも通らない | (a) 改姓 → 印刷 → 続けて交付（交付でもチェックが空から始まる）、(b) 印刷 → 閉じる → 氏名の訂正 → DO から交付、(c) 印刷 → 生年月日の訂正 → 交付、(d) 生年月日だけ・両方（ボタンが押せず理由が出る。窓を開いた後に変わったら［閉じる］だけ）、(e) 窓を開いた後にもう一度改姓（表が替わりチェックが外れ、`requestId` が新しい） | 画面の試験と通し試験 |
| DOC-V11 | 交付は渡し方を選ぶまで押せず、409・503 で「渡さないでください」が出る。文書の受付と渡す受付を取り違えずに送る | 刷った後、記録の前に、出所を取消す・医師が訂正を始める・知らせが出る。刷っていない第2版。前の受付の文書を、今日の受付が2つある日に渡す | 通し試験（理由ごとの文は画面の試験） |
| DOC-V12 | 応答がない間と確かめ直しの失敗で「できていない」と言い切らない。交付の確かめ直しの 200 を「渡してよい」と読ませない | 保存・確定・印刷・交付のそれぞれで、応答を捨てる。確かめ直しに 400・403・404・409・500。確定が届かないうちに、別の画面が確定・破棄・保存・訂正をした後の確かめ直し（26.7）。**交付の応答を捨て、その間に結び付けを取り消し、確かめ直す（200）**：「渡さないでください」が出る。読み直しだけ失敗させる | 画面の試験 |
| DOC-V13 | 遅れて届いた応答を、読みも書き込みも当てない（HZ-006・007。20.13） | 読み：一覧・件数・文書・候補・写す元。書き込み：**文書の作成**（P1 で［療養計画書を作る］を押し、P1' を開いた後に届いても、P1 の DW へ移らない）、自動の保存（失敗なら知らせが出る）、確定の窓を開く前の保存、差し込みの保存とその後の読み直し、写し、確定、訂正の開始、取消、破棄、知らせの確かめ、印刷（201 と 200）、交付。それぞれで (a) 同じ読みの別の患者を開いた後、(b) 同じ患者の別の文書を開いた後、(c) 画面が外れた後、(d) 窓を閉じた後（窓のあるもの）に、成功と失敗を届ける。見るもの：窓が開かない、画面が移らない、`revision` と欄が変わらない、「記録しました」が出ない、捨てた結果の知らせが出る（前の患者の氏名を含まない）。取り違えの 409 で、入力が残り、自動の保存が止まり、送り直しの操作がない | 画面の試験。(a) の保存→確定の窓と、交付は通し試験も1本ずつ。X の、作成・一覧・件数も同じに見る（E2a） |
| DOC-V14 | 印刷用の中身が残らず、応答なしに文書の紙ができない。印字の行の `<b>` が文字のまま出る | 印刷の応答の直後に、自動ロック・手でのロック・ログアウト・失効（401）・患者の切り替え・画面を離れる（PS-V15 と同じ場面）。**ロック・窓を閉じた後に応答が届く**。DO を開いて、印刷の応答なしに印刷の表示にする（断りの文だけで、文書の中身が出ない）。処方箋と文書を続けて刷る（片方だけが中身を持ち、用紙が A5 と A4） | 画面の試験と、印刷の表示は通し試験（`emulateMedia`・PDF の用紙の大きさ） |
| DOC-V15 | 紙の全ページに氏名・生年月日・版・枚数があり、字が切れず、折り返しで段が増えない | 3枚の文書、最も長い氏名（頭で2行）、長い欄、欄の名前60字、**半角の数字だけ・大文字だけの行**、写しかつ訂正版かつ氏名2行（本文39段）、それに登録の変化の文が加わったもの（計算では本文38段。頭の高さを測る）、写しで状態の付いた欄。各要素の下と右の端が紙の中か | 通し試験（PDF）と撮影の見比べ |
| DOC-V16 | 操作の後のフォーカスが body でない | 20.14 に挙げた操作のすべて | 画面の試験 |
| DOC-V17 | X で、文書のタブを足しても SOAP の4欄（V-02）とアレルギーの印（V-03）が見え、帯が1段に収まる | 医師。診察中・下書きあり。処方・検査・依頼・文書の下書きがすべてある。X のタブが3段になる日 | 通し試験 |
| DOC-V18 | 管理栄養士に「文書」が出ず、看護師・医事職員に訂正・取消・写しが出ない | 5職種 | 画面の試験 |
| DOC-V19 | 一覧の組の見分け（本日・前の受付）、札、知らせの強さが、白黒でも読める | `do-counter`・`do-view` と同じ状態 | 画面の確認（目で見る） |
| DOC-V20 | 写しの窓に欄ごとの状態が出て、別の患者の値ごとに確かめるまで刷れない。知らせの確かめは、全部そろえて1回だけ送る | `unlinked` 2件・訂正1件の版。1件だけチェック、409 の後。知らせ2件の版 | 画面の試験 |
| DOC-V21 | 記録の版の印刷：医師だけに［この版を印刷する］が出て、すべてのページの頭に記録の種類と職種が出る。4欄のほかに紙に刷られる中身（指導の時間・形、追記した元の記録）も窓に出る。遅れて届いた応答を置かず、中身を捨て、捨てた結果の知らせが、面を下へ送った所からも見える | 栄養指導の記録2枚。5職種。DOC-V13・V14 と同じ場面。結び付けの取り消された検査結果の引用がある版（チェックがそろうまで押せず、`quotationId` を送る）、予診の取消の引用だけの版（チェックなしで押せる）、503 | 画面の試験と、紙は通し試験（PDF）。取り消した記録の古い版の状態（「取消」が先）も、画面の試験で見る |
| DOC-V22 | 様式を新しく作れ、使わない様式にでき、氏名・生年月日の欄を外せない。検査の項目の名前・符号・検査会社が欄の名前と並ぶ | 管理者。様式0件から | 通し試験 |
| DOC-V25 | 409 `lab-result-unreviewed` で、確認すれば刷れること・どの引用か・結果を開く道・確認すると未確認の結果から消えることが出る。「結び付け直した」と言い切らない | 引用3つのうち1つが止まる。窓の版にない ID。**記録の版の窓だけ**（写しの窓と渡せない理由は E2） | 画面の試験 |
| DOC-V26 | 印刷の窓を開いた直後に、刷る前の知らせの1行（注意の形）・患者・［やめる］・［印刷する］が、送らずに見える | 4欄が長く、知らせのある引用が O 欄の最後にあり、氏名とカナが長い患者。1366×768 と 1366×660。409 の知らせが出た窓は、撮影で見る | 通し試験 |
| DOC-V27 | 取消の知らせと、確かめたと記録する窓に、渡した・刷った版が1版1行で出る。窓では、患者・「元に戻せません」・渡した紙と写しの文・2つのボタンが見える | 版6件、理由500字、残っている報告2件。開いた直後と送信に失敗した後。取り消した版が**4か所**（取り消した報告と残っている報告の、文書と記録）のそれぞれにある。並びが応答にない | 画面の試験と、窓は通し試験（応答は差し替え） |
| DOC-V28 | なぜ自分に出ているかの文が、していないことを「した」と書かない | 刷っただけ、確認・指示だけ、両方、残っている報告の記録だけを刷った、ほかの医師も刷った、知らない符号 | 画面の試験 |
| DOC-V29 | 記録の訂正の理由の欄の名前の行に、注意が1行で見え、4欄が注意を足す前と同じだけ見える | 診察の記録・栄養指導の記録（1366×768 と 1366×660）。追記は注意の文だけ | 通し試験 |

| DOC-V23 | X を開いただけでは、患者の文書の一覧を読まない。件数は1回だけ読み、「文書（下書き N）」・確定の帯・直前の交付を、サーバーの数だけから作る。読めないときに0件・「なし」に見せない | 医師。X を開く → ほかのタブ → 「文書」のタブ → ほかのタブ → 戻る。**前の受付にだけ下書き**（タブは0件の形）。未交付の版の訂正中（`inProgress` は0、この受付は1）。件数の 503・403 `access-reason-required`、項目がない。遅れて届いた件数・一覧（同じ読みの別の患者を開いた後） | 画面の試験。通し試験で、X を開いて記録を確定するまで、監査の `patient_documents` が0件 |
| DOC-V24 | 結び付け直した結果を医師が確認する前の印「結び付け直した後、未確認」が、その値を読む所のすべて（DW の欄・確定の窓・DO・版の一覧・写しの窓）に出て、窓口には結び付けの取消があったことが出ない | `linkReviewMissing` が真の差し込みがある文書。医師・看護師・医事職員 | 画面の試験（DW と確定の窓は E2a、ほかは E2b） |
| DOC-V30 | 一覧の先頭に、直前の交付と経過か「交付の記録なし」が出る。読めないときに「なし」と出さない（#1550） | 医師・看護師・医事職員のそれぞれで：交付あり、記録なし（文書あり・0件）、`highlight` の真偽、`settingUnreadable`、503、項目がない。食い違いの1文は、訂正の版を後日渡した・渡した文書を取消した（出る）、1回だけ渡した（出ない） | 画面の試験（`documentsListHandover`） |
| DOC-V31 | 版ごとに、いつ・誰が・どう渡したかがその版の行に出る。札は状態ごとに1つ（#1550） | 3職種：渡した今の版、第1版を渡した後に第2版を確定、別の職員が渡した2版、同じ版を2回、渡した後に取消、氏名・渡し方が null。見え方は医事職員で 1366×768 と 1366×660（長い氏名と渡し方、先頭の行が最も長い形で、本日の未交付の題と札が送らずに見える） | 画面の試験（版の行ごとに照らす）と、撮影の見比べ、画面の確認 |

- DOC-V6 の状態に、「氏名が変わった」の表とチェックが出た交付の窓と、訂正の版の確定（理由と渡した事実）を含める。DOC-V1・V9 は、帯のボタンが最も多い医師の DO（5つと理由）が 1366 の幅で切れないことも見る。

試験にしないもの：窓口で紙を正しい人に手渡すこと、医師が写した文を読み直すこと、実際のプリンターの出方。

### 20.18 画面の未決

1. 院内処方で会計連携も使わない医療機関では、20.6 の2の知らせを見る画面がない（左の列の件数だけ。HZ-599 の残る危険）。出たら受付一覧の印を検討する。
2. 前の受付の未交付を「もう渡さない」と片付ける操作がない。医師が取消にするまで件数に残る。残り続けて件数が読み飛ばされるなら、#1153 と一緒に決める。
3. 交付の誤記録を直す道（14節の3、#1153）ができたら、渡し方の既定と「記録した後は直せません」を見直す。
4. 印刷の窓と交付の窓を続ける形が、紙を渡した後の記録を招かないかは、動かして見る（通し点検）。
5. （決めた。26.1。E2a で作った）診察画面 X は、文書の一覧を「文書」のタブを選んだときに読み、件数と直前の交付は件数の口から取る（PR #1157 のセキュリティ R3）。
6. （決めた。2026-12-26）記録の版の印刷の窓（7.4）に、登録の変化を刷る前にも出す。1つの版の読み（`GET /api/records/{recordId}/versions/{versionId}`）に `patientDemographicsChanged`（6.7 と同じ、変わった項目の符号の並び。値は入れない）を D で足す。
7. （文と置き場は、#550 の画面の設計のコメントで決めた。このうち**記録の版の印刷の窓・刷る前の知らせ・取消の知らせ・なぜ自分に出ているか**は E1 で作った。20.10・20.11・25節。書く画面の欄と確定の窓の印・409 は E2a で作った。写しの窓・渡せない理由・渡し方の 409 は E2b で作る）結び付け直した検査結果を医師が確認する前の表示（22.2 で足した `handoutBlock` の `lab-result-unreviewed` と、医師への `linkReviewMissing`）の文と置き場。画面の実装（17節の E）の前に画面設計担当が決める。約束は2つ：窓口の文に、結び付けの取消があったことを書かない（仮の文：「渡せない理由：差し込んだ検査結果を、医師がまだ確認していません。医師に、結果の確認を頼んでください。」）。医師には、その報告の確認の画面への道を付ける。20.9 の 409 の表と 20.10 の2つの表にも行を足す。次の3つの文も、同じときに決める（PR #1198 のレビュー）：
   - **写しの窓**（20.10）の 409 `lab-result-unreviewed`：結果を確認すれば刷れることと、確認の画面への道。
   - **取消の知らせ**（20.10 の「結び付けの取消の知らせ」）の写しの行：`copies[]`（6.7）を目的ごとに「写しを刷った（紹介・情報提供　2026/12/18）」のように、渡した・渡すために刷ったとは別に出す。写しだけを刷った文書を「渡していない」だけで終わらせない。
   - **記録の版の印刷の窓**（20.11 の最後）の 409 `lab-result-unreviewed`：写しの窓と同じ文にし、応答の `quotationIds` で当たる引用を示して、確認の画面へ進めるようにする。同じ検体かもしれない別の報告の取消で止まることもあるので、「結び付け直した」と言い切らない。
   - **記録の版の印刷の窓の、刷る前の知らせ**（7.4.2 の (b)）：引用の `sameSpecimenUnlinkExists` が真なら、その引用に「同じ検体かもしれない別の報告で、この患者との結び付けが取り消されたことがあります。」と、その報告を開く道を出す。チェックは求めない。
   - **取消の知らせ**の記録の版（7.4.4 の `recordVersions[]`）：文書の版と並べて、写しの目的と日を出す。残っている報告の側（`remaining[]` の行）の記録・文書の版は、その報告の行の中に出す（取り消した報告の紙と混ぜない）。
   - **なぜ自分に出ているか**の文：`myInvolvement` に `record-printed` があれば「この結果を引用した記録を印刷しました（紹介・情報提供　2026/12/18）」（日は `myLastPrintedOn`）を足す。確認・指示の文に**代えず、並べる**（両方に当たる医師がいる）。`reviewed-or-instructed` がなければ、確認・指示の文は出さない。今の画面の文は `reviewedAt` が null なら「前の結び付けで…」と書くので、記録の印刷の窓を出す PR と**同じ PR**で直す。
   - **20.9 の表の 409 `handover-method-unavailable`**：窓を開いた後に渡し方が使われなくなったときに、渡し方の一覧を読み直して選び直させる。
8. （決めた。E1 で3種類の記録の欄に足した。20.10）記録の**訂正の理由**の欄に、ほかの患者の氏名・患者ID を書かないよう促す文がない（取消の理由・文書の理由の欄にはある。PR #1237 のセキュリティの「既存の問題」）。E で記録の画面に触るときに足す（仮の文：「取り違えた相手の患者の氏名・患者IDを書かないでください。」）。紙には理由を刷らない（7.4.3）が、院内の版の一覧には残る。

## 21. 実装で決めたこと（A・B。#550 の実装の PR）

| 決めたこと | 理由 | 確かめる試験 |
| --- | --- | --- |
| 様式・下書きの UPDATE は表の単位で与え、変えられる列はトリガーで絞る（列の単位の付与は使わない） | 起動時の守り（ADR-0013、`db-roles.md`）が列の単位の付与を見つけると起動を止めるため | `Issue550DatabaseTests.DOC26_HZ583_the_app_can_change_only_the_columns_…` |
| 文書のロックは勧告ロックで、アプリとトリガーが同じ鍵を使う | 実行用の利用者に関数の実行権限を足さずに済む | `Issue550OrderIndependenceTests` |
| 今日の日付（記入日・先の日付の確かめ）は DB の `now()` を日本時間にしたもの | 受付・検査の日付と同じ時計で決める | `Issue550FinalizeTests` |
| 候補は出所の種類ごとに200件までで、日の途中では切らず日の境目で切る。続きは `nextBefore` | 同じ日の値の片方だけが見えないと、「ない」と読む（HZ-598） | `Issue550ImplementationTests` |
| 応答の写した元の状態（`copiedSourceState`）は、直接の元だけを示す。知らせ（6.7）は写した元を順にたどり、間の医師が確かめた知らせの先は数えない | 画面の札は「どの文書から写したか」を言い、知らせは元の元の訂正・取消を見落とさないため | `Issue550SourceMarkTests` |
| 確かめていない知らせは、訂正の下書きで改めて確かめる | 訂正で中身を見直すのに合わせる | `Issue550CorrectionTests` |
| 同じ差し込みを値なしで送り直した保存は、差し込みのままとする。空の文字は 400 | 写しと値を別々に送らせない（6.4） | `Issue550SourceTests` |
| 使わない様式での作成は 409 `template-inactive`（書きかけは続けられる）、想定しない一意の違反は 409 `document-conflict` | 500 にしない | `Issue550ImplementationTests`（前者。後者は起こせる操作がなく、試験はない） |
| 取り込めていない訂正の知らせの ID は、最新の拒否と同じ中身の、いちばん古い拒否 | 同じ訂正が何度届いても、確かめた記録が効く | `Issue550SourceMarkTests` |
| （C で替えた）医師でない職員に中身（`paper`）を返さないことと、枚数の見積もり | 紙の部品ができたので、渡せる状態の今の版の `paper` を全職種に返し、確定の10枚の上限も同じ部品で組み立てて数える（下の「C で決めたこと」） | `Issue550PrintTests`・`Issue550PaperUnitTests` |
| 病名の転帰は文書の文に「治癒」と書く（画面の病名の表示は「治ゆ」） | 受入テストの文に合わせた。表記の統一は別に決める | `Issue550SourceTests` |
| （C で替えた）患者の一覧の `needsAttention` の、版ごとの仮の値 | 6.10 の定義（文書ごと。読めなければ null）に替え、版ごとの項目はなくした。渡せない理由の関数は、当たった条件を全部返す | `Issue550CountsAndReviewTests` |
| 取り込みで、同じキーの行の重なりは `value.duplicate`、小さい整数の列（欄の番号・試みの番号など）の範囲の外は `value.out_of_range` で拒む | DB の一意や例外に当たると、規則の符号が出ず、例外の文に ID が入る（31節の「出力は符号だけ」） | `Issue550PortabilityRuleTests` |

### C（印刷・交付・見直しの時期）で決めたこと

| 決めたこと | 理由 | 確かめる試験 |
| --- | --- | --- |
| 渡した後に訂正され、さらに文書が取消された古い版の `handoverState` は `cancelled-after-handover`（6.10 の表の2行に当たるとき、取消を先に見る） | 「前の版は使わない」より「この文書は使わない」のほうが強い事実で、どの版の紙も回収の対象になるため | `Issue550OutputRuleTests.DOC21_HZ592_HZ596_…` |
| 取消した文書の古い版の写しの頭は「写し　取消（YYYY/MM/DD。この版は第N版に置き換え）」 | 取消だけだと、受け取った人が「最後の版だった」と読む | 同上 |
| 文書の版でない版 ID（別の文書・別の医療機関・見つからない・確定していない）は、印刷・交付のどちらも同じ 404 | 版の読み（7.1）と同じ | `Issue550PrintTests` |
| 交付の順は、送り直し → 版 → 渡せる状態 → 氏名 → 受付 → 刷ったか → 渡し方。患者・受付の照合の違いだけ拒否の記録を残す | 渡せない理由を先に伝える | `Issue550HandoverTests` |
| 写しに `acknowledgedDemographicsVersionId` を付けると 400 | 写しは登録の変化で止めず、行にも残さない（5.6 の CHECK）。黙って捨てると、確かめた印が残ったと読まれる | `Issue550CopyPrintTests` ほか（行に残らないこと） |
| 一覧・版の応答に `handoverState`・`handoutPrints[]`・`handovers[]`（日時・職員・渡し方の名前）を全職種に、`copies[]`（目的つき）を医師だけに足した。差し込みに `sourceRowId`（写しの確かめで送る ID）と `linkReviewMissing` | 8.1 の表 | `Issue550PrintRoleAuditTests` |
| 見直しの時期 `carePlanReview` は `handedOverOn`・`months`・`days`・`highlight`・`highlightAfterMonths`（読めないときだけ `settingUnreadable`） | 6.10 | `Issue550CountsAndReviewTests`・`Issue550PaperUnitTests` |
| 紙で、欄の名前が2段以上になる欄は、名前の途中でページを分けず次のページから始める。値の段だけが続くときは「（続き）」を付け、長い名前は「…」で縮めて1段（12字）に収める | 名前の後ろ半分だけが次のページに出ると、何の欄か分からない | `Issue550PaperUnitTests` |
| 氏名の1行は全角27字で割る（13pt の39字から、後ろの「様　生年月日 …」の幅を引いた） | 20.11 の「13pt の字の幅で数える」の数を決めた。**撮って測っていない**（E の実装で測る） | `Issue550PaperUnitTests` |
| 半角カナは1字と数える（20.11 は英数字の幅だけを測っている） | 幅を測っていないので多めに数え、右の端で切れないようにする | `Issue550PaperUnitTests` |
| ほかの所から写した値の制御文字・行の区切りは空白にし、書式の文字（並びを逆にする印など）は刷らない | 字の幅を数えられず、行からはみ出すか、別の順に読まれる。出所の入口は受け付けるので、確定や印刷では止めない | `Issue550PaperUnitTests` |
| 予診の単位の符号は、紙では `mm[Hg]` → mmHg、`Cel` → ℃、`/min` → 回/分。検査会社の単位は届いたまま | 患者が読む紙のため | `Issue550PrintTests` |
| 紙の行は、数値と単位の途中で割らない（20.11） | 次の行の頭の数字だけが、量・目標値に読める | `Issue550PaperUnitTests.DOC18_HZ586_HZ598_an_amount_or_a_target_…`・`DOC18_HZ586_a_number_longer_than_a_row_…` |
| 文書の番号に、ID の末尾4文字を足した（6.8） | 続けて作った別の患者の文書と、番号が同じになるため | `Issue550PaperUnitTests.DOC18_HZ590_documents_made_within_the_same_minute_…` |
| 看護師・医事職員の写しの 403 で、拒否の記録と監査を処理の側で残す（9.2） | 口の認可の仕組みの外で断るので、書かないと何も残らない | `Issue550OutputRuleTests.DOC19_REQ701_5_…` |
| 設定を変えた理由の取り込みに、文書の入口の文字の決まりを当てない（11節の X8） | 入口が受け付ける文字を取り込みが拒むと、書き出しの全体を戻せない | `Issue550OutputRuleTests.DOC27_X8_…` |
| 空の欄（値・一覧）は空のまま刷り、「なし」と書かない。署名欄は2段の空き | 「なし」は、確かめてなかったという別の事実になる | なし（見た目。E で見る） |
| 渡し方に医療機関が足したものの符号は、サーバーが付ける（画面に出さない）。標準の3つは、渡し方の最初の読みで入る | 医療機関を作る口に、このモジュールの行を足さないため | `Issue550HandoverTests`・`Issue550OutputRuleTests` |
| 交付は、渡し方の行を共有ロックで押さえてから書く | 使わないに変える操作と同時に、使わない渡し方の交付ができないようにする | なし（同時の場面の試験は置いていない） |
| 測定の一覧に血圧の上だけ・下だけを新しく差し込むと 400 `source-field-mismatch`。C より前の下書きに残っている片方だけの行は、確定と印刷で止めない | 22.3 の K5、11節の X3 | `Issue550NoticeAndCandidateTests`・`Issue550PrintExportTests` |

## 22. C の受入テストの前に決めたこと（2026-12-25。`architect`）

PR #1187・#1151・#1157 のレビューから #550 に残した事柄のうち、C（印刷・交付・見直しの時期）の受入テストを書く前に要る決定。約束の正本は「場所」の節で、ここには理由の要点と、確かめる形を置く。

### 22.1 一覧

| 番号 | 決めたこと | 出どころ | 場所 |
| --- | --- | --- | --- |
| J | 結び付け直した検査結果を医師が確認するまで、渡すための印刷・**写しの印刷**・それぞれの送り直し・交付を止める | PR #1187 の臨床安全 R4・動作確認の推奨1、PR #1198 の臨床安全 S1（写し） | 6.7・6.8・6.10、8.1、10節 |
| K1 | 今の基本情報は1回の依頼で1回だけ読み、判定の関数には引数で渡す | PR #1157 のセキュリティ R4 | 6.8 |
| K2 | 順番の試験に、渡すときの不変条件（出所・確認・知らせ・訂正中・取消）を足す | PR #1151 の臨床安全 R5 | DOC-29 |
| K3 | 印刷・交付・知らせの確かめの職員の職種は、その時点で照らす | PR #1151 のコード R5 | 11節の X6 |
| K4 | 取り込めていない訂正の知らせは中身で見分ける（B で実装済み。古い文を実装に合わせた） | PR #1151 のコード R2 | 4節・5.7 |
| K5 | 測定の一覧の血圧も、上と下の組でだけ差し込む | PR #1187 の動作確認の推奨3（最初の結果） | 5.4・6.3・6.4・6.8、X3 |
| K6 | 候補が読みの口の件数で切れても、続きへ必ず進める | PR #1187 のコード R3 | 6.3 |
| K7 | 渡し方：使わないもの・見つからないものは 409。窓口で手渡しは使わないにできない（DB の CHECK と取り込みでも守る） | 7.3 を読んで見つけた抜け、PR #1198 のコード R5 | 5.6・6.9・7.3、X4 |
| K8 | 取消の知らせの `documentVersions[]` に、渡すために刷ったか・交付したか・最後に交付した日と、**写しを刷った目的と日**を、別の項目で足す。B では表がなく入っていない | 今のコードとの照らし、PR #1198 の臨床安全 S2・コード R6 | 6.7 |
| L | 紙の応答の形と、受入テストで使う紙の数 | 16節の6 | 6.8・22.4 |

DB の形の変更は、5.6 の表（K7 の CHECK を含む）のほかに、K5 の CHECK を緩めることだけ。ADR は足さない：J と K5 は ADR-0063 の決定3・4（医師が確認した今の値だけを載せて渡す、血圧は別々に差し込めない）を、まだ当てていなかった場面に当てたもの。

### 22.2 J：結び付け直した結果の確認の前（HZ-585・HZ-589）

**決定：止める。** 理由と、採らなかった案（文書を確定した医師にも知らせる）は 6.8。文書を直す必要はなく、医師の誰かが検査結果を確認すれば、同じ版をそのまま渡せる。

**写し（`copy`）も止める**（PR #1198 の臨床安全 S1）。写しの目的は開示・紹介で、院外に出る紙である。写しは通して、行ごとの確かめと紙の状態の段で受ける案は採らない：もう一度取り消されたときの知らせは、前の結び付けでも誰も確認・指示していなければ届く相手がなく、前の医師に出ても（#1199）休み・退職なら読まれない（6.8・14節の4）。止めても、刷る医師が結果を確認すれば刷れる。

**受入テストの形**（結び付け1は医師Aが確認し、文書は確定済み。「結び付け直す」は、取り消した後に同じ P1 へ）

| 番号 | 操作 | 起きること |
| --- | --- | --- |
| J1 | 取消 → A が知らせを既読 → 結び付け直す | 一覧の `handoutBlock` が `lab-result-unreviewed`。`handout`・交付は 409 で同じ符号、行ができない。医師の読みは `sourceState: current`・`linkReviewMissing: true`。医事職員・看護師の生の本文に `linkReviewMissing` がなく、紙の中身も返らない。医師B（文書の書き手でない）が結果を確認すると、`handoutBlock` は null になり、刷れて渡せる |
| J2 | 印刷 → 取消 → 結び付け直す | 同じ `requestId` の送り直しは 409 で紙を返さず、交付も 409 で行ができない。医師が確認すると、送り直しは 200、交付は通る |
| J3 | J1 で渡した後に、もう一度取消 | 結び付け2を確認した医師B の知らせに、その文書の版が「刷った・交付した」と交付日つきで出る。結び付け1を確認した医師A にも、2回目の取消の知らせとして同じに出る（#1199）。`handoutBlock` は `document-source-changed`、`needsAttention` は真 |
| J4 | 結び付け直した後の訂正 | (a) 確認の前に**別の**項目が訂正される：`lab-result-unreviewed` のままで、確認すると渡せる。(b) 確認の後に別の項目が訂正される：報告は未確認に戻るが、渡せるまま。(c) **差し込んだ**項目が訂正される：`document-source-changed` が先に立ち、結果を確認しても渡せない |
| J5 | 結び付け直す → 確認の前に、もう一度取消 | `document-source-changed`。結び付け直してから取り消すまでの間に、印刷・交付の行が1つもできていない |
| J6 | 取消 → A が知らせを既読 → 結び付け直す → 医師B が `copy`（目的 `referral`）を刷る | 409 `lab-result-unreviewed`。印刷の行も `output.printed` も残らず、紙の中身を返さない。B が結果を確認すると刷れ、紙に状態の段は出ない。その後にもう一度取り消すと、B の知らせにその版が出て、`copies[]` に `referral` と日があり、`handoutPrinted`・`handedOver` は偽。1回目の取消の前に刷った `copy` の送り直しも、結び付け直してから確認するまでは同じ 409 |
| J7 | 写しが行き止まりにならないこと。結び付け直した後、確認の前に、(a) **差し込んだ**項目が訂正された文書、(b) 第2版で差し込みを外した文書の第1版、(c) 取消した文書、のそれぞれで `copy` を刷る | どれも 409 `lab-result-unreviewed`。医師が確認すると刷れる（(a) の紙には「※出所が訂正された」が出る。(a) の `handout` は `document-source-changed` のまま）。(b) の第2版の `copy` は、確認の前でも刷れる（その版に検査結果がないため） |
| J8 | **2つの報告**の値を1つずつ差し込んだ文書で、両方を取り消して結び付け直し、片方の報告だけを確認する | `handout`・交付・`copy` のどれも 409 `lab-result-unreviewed` のまま。`linkReviewMissing` は、確認していないほうの差し込みだけが真。もう片方も確認すると、どれも通る（「どれか1つに確認があれば通す」誤りを落とす） |

**`hazards.md` に足すこと**（C の受入テストか実装の PR で足す。この PR では一覧を変えない）

- HZ-589 の「起こりうること」：結び付けを取り消した後に、同じ患者へ結び付け直すと、医師が確認する前でも文書が渡せる状態に戻る。窓口が紙を渡した後に（または、医師が写しを紹介先・開示先に出した後に）、やはり別の患者の結果だったと分かって、もう一度取り消す。結び付け直した後の値を確かめた医師が1人もいないまま、紙が外に出ている（PR #1187 の臨床安全 R4、PR #1198 の臨床安全 S1。知らせは、#1199 の後は、前の結び付けで確認・指示した医師に出る）。または、写しだけを院外に出した文書が、取消の知らせに「渡していない」とだけ出て、医師が、紙は外に出ていないと読む（同 S2）。
- HZ-589 の「対策」：差し込んだ検査結果の値を、今の結び付けで確認した医師がいなければ、渡すための印刷・写しの印刷・それぞれの送り直し・交付を 409 で止める（6.8 の表の7）。結び付け直した後に刷った・渡した紙には、写しも含めて、その結び付けを確認した医師が必ずいるので、次の取消の知らせが届く。確認を待っている文書は「対応が要る」に数える（6.10）。取消の知らせは、渡すために刷ったか、渡したか（最後の日）、写しを刷った目的と日を、別の項目で返す（6.7）。
- HZ-589 の「確かめる予定」：DOC-18・DOC-19・DOC-20（22.2 の J1〜J8）、DOC-17（22.3 の K8）、DOC-29（渡すとき・写しを刷るときの不変条件）、DOC-36（確認の前の `needsAttention`）。画面の文は 20.18 の7。
- HZ-589 の「まだ確かめていないこと」：結び付け直す**前に**渡していた紙・刷っていた写しは、この対策では止まらない。医師が1回目の知らせを既読にした後に、誰も確認しないうちにもう一度取り消されても、2回目の知らせは、前の結び付けで確認・指示した医師に出る（14節の4。#1199）。その医師が休み・退職なら読まれない。1回目の知らせを結び付け直しの後に読むと、「今は同じ患者に結び付け直されている」の印が付いているので、解決したと読んで、紙を回収しないことがある。患者を開けば「対応が要る」に出るが、開かなければ気づかない。
- HZ-585 の「対策」と「確かめる予定」：渡すときと写しを刷るときにも、値を今の結び付けで確認した医師がいることを確かめる（6.8 の表の7、DOC-18・DOC-19・DOC-20）。
- HZ-596 の「起こりうること」：渡すための印刷が「結果が未確認」で止まったときに、代わりに写しを刷って紹介先に出す。「対策」：写しも同じ条件で止める（6.8）。「確かめる予定」：DOC-19（J6〜J8）。
- HZ-528 の「対策」（文書）：文書に差し込んだ値は、同じ患者へ結び付け直すと「今の値」に戻るが、前の結び付けの確認は引き継がない。今の結び付けで医師が確認するまで、渡すための印刷・写し・交付を止める（6.8 の表の7、DOC-18〜20）。

K に関わる項目に足す文は 22.3。C の PR 本文の対応の表に、ここと 22.3 の項目を1行ずつ並べ、足したかを書く（漏れを見えるようにするため）。

### 22.3 K：ほかに決めたことの、確かめる形

| 番号 | 操作 | 起きること |
| --- | --- | --- |
| K1 | 検査結果の表を別の接続でロックして印刷（交付）の依頼を途中で待たせ、その間に生年月日を誤った値に訂正してから、ロックを外す。氏名が変わっていて確かめの ID を付けた依頼と、付けない依頼の両方 | 通って行ができるか、409 で行ができないか、**503 `document-source-unreadable` で行ができないか**のどれか。**どれになるかは決めない**（読みが訂正の前なら通るのが正しい。待つ時間が作業の単位の上限（`lock_timeout` の5秒）を超えると、出所を読めないので 503 になる）。訂正が済んだらすぐロックを外し、503 なら場面を初めからやり直す。行ができたなら、残った版は氏名が確定の時点と違い、生年月日が同じ（X8）で、その書き出しが取り込める。加えて、判定の関数が今の基本情報を引数で1つだけ受けることを、コードレビューで見る。2つの読みの隙間で誤った版の ID が通る場面は、その ID を外から前もって知れないので、API の試験では作れない |
| K2 | DOC-29 の操作に、結び付け直し・結果の確認・知らせの確かめを足して流す | 渡せた時点の不変条件がすべて成り立つ。止まるべき状態と、渡せた状態の両方が、流した列の中に1回以上出ている（空振りでないこと） |
| K3 | 看護師が刷り、医事職員が渡した後、2人の職種を管理者だけに変えて書き出し、取り込む | 入る。印刷・交付の職員を、その時点で管理栄養士だった職員に替えた書き出しは拒む |
| K4 | 確定 → 検査会社の訂正が拒まれる → 医師が知らせを確かめる → 同じ中身がもう一度拒まれる → 違う中身が拒まれる | 確かめた後は渡せ、同じ中身では止まらず、違う中身で `document-notices-unacknowledged` に戻る |
| K5 | 紹介状の測定の一覧に、組・上だけ・下だけ・別の予診の版の上と下を差し込む | 組だけが通り、紙に1行で出る。ほかは 400 で何も書かない。同じ測定値を上と下の両方に入れた行は、`zero_app` の直接の INSERT も拒まれる |
| K6 | 5000件を超える値のある患者で、欄に当たる値が、切れた後の古い日にだけある候補を読む | 最初の応答が0件でも `nextBefore` があり、たどると着く。切れ目の日の値が落ちず、二重にも出ない。全部が1日の値なら、その日の行が出て `truncated: true`・`nextBefore: null`（この場面は、切る関数に行を渡す試験でよい） |
| K7 | 使わないにした・見つからない・別の医療機関の渡し方で交付する。`in_person` を使わないにする | 409 `handover-method-unavailable`（3つとも同じ応答）で行ができない。409 `handover-method-required`。`zero_app` の直接の UPDATE も、`in_person` を使わないにした書き出しの取り込みも拒まれる。渡し方をまだ一度も読んでいない（標準の行がない）医療機関の書き出しは入る |
| K8 | (a) 確定だけ、(b) `handout` で刷っただけ、(c) **写しだけを刷った**（`referral`）、(d) 写しを `referral` で刷った後に `other` で刷った、(e) 刷って渡した、の5つの文書のある結び付けを取り消す | 知らせの版ごとに、6.7 の4つの項目が事実と合う：(a) はどれも偽・null・空。(b) は `handoutPrinted` だけが真。(c) は `handoutPrinted`・`handedOver` が偽で、`copies` に `referral` と日。(d) は `copies` が2行で、`referral` が消えない。(e) は `lastHandedOverOn` が入る。結果への対応の一覧には出ない |

**`hazards.md` に足すこと**（22.2 と同じく、C の受入テストか実装の PR で足す）

| 番号 | 項目 | 足す文 |
| --- | --- | --- |
| K1 | HZ-590 | 対策：印刷・交付の判定と、行に残す版の番号に、1回だけ読んだ同じ基本情報を使う。確かめる予定：DOC-18（K1） |
| K2 | HZ-585・589・591 | 確かめる予定：DOC-29（渡すときの不変条件） |
| K3 | なし | 正しい書き出しを拒まないための決まり（11節の X6、DOC-27） |
| K4 | HZ-540 | 対策：医師が確かめた知らせは、同じ中身の訂正がもう一度拒まれても戻らず、違う中身なら戻って、渡すための印刷・交付をまた止める。確かめる予定：DOC-18（K4） |
| K5 | HZ-586 | 起こりうること：紹介状の測定の一覧に、血圧の上だけを差し込む、別の日の上と下を並べる。対策：一覧でも上と下の組でだけ差し込む（6.3・6.4）。確かめる予定：DOC-06（K5）。まだ確かめていないこと：C より前に上だけを差し込んだものは、そのまま残る（11節の X3） |
| K6 | HZ-598 | 起こりうること：候補が読みの口の件数で切れ、欄に当たる値が1件も出ず、続きへ進む道もないので「ほかにない」と読む。対策：切れたら、欄に当たる行がなくても続きの日付を返す（6.3）。確かめる予定：DOC-35（K6） |
| K7 | HZ-592 | 対策：使える渡し方がなくなって、渡したことを記録できなくなるのを、API・DB・取り込みで防ぐ（7.3）。確かめる予定：DOC-20・DOC-27（K7） |
| K8 | HZ-589 | 22.2 の文に含めた。確かめる予定：DOC-17（K8） |

分離の事例（PR #1187 のセキュリティ R2）は設計の決定が要らない。受入テストで、口ごとに正しい形の本文とクエリを送って 404 になること（400 で止まる事例は、分離を確かめたことにならない）と、別の医療機関の受付で文書を作る口を足す（DOC-26）。

### 22.4 L：A4 の型（16節の6）は、C の受入テストの前に要るか

**要る。そして、もう決まっている。** DOC-18（3枚になる文書のすべてのページ）と DOC-12（10枚の上限）は、1ページの段の数と1行の字の数がないと、場面を作れない。その数は、画面設計担当が撮って測り、20.11 に書いた（PR #1157）。**画面設計担当に、先に頼むことはない。** 足りなかったのは応答の項目の名前だけで、6.8 の「紙の応答の形」に決めた。

受入テストで使ってよい数（20.11）：

- 値の列は1行34字、欄の名前の列は1行12字。全角は1、半角は 0.7、`M`・`W`・`m`・`w`・`@`・`%` は1。
- 渡すための紙（`handout`）の本文は、氏名が2行までなら、訂正版の文があっても1ページ40段（頭は最も高くて 8.25＋16.5＋5.5＝30.25mm で、32mm に収まる）。
- 続きの欄は、次のページで欄の名前に「（続き）」が付く。

受入テストで決めないこと：

- **登録の変化の文が入った写しの段の数**（20.11 の計算では39段と38段）。氏名2行の紙は、写しの窓の実装で測った（20.11）。受入テストは「すべてのページの頭に文がある」「段が落ちない（全ページの本文をつなぐと、元の文が欠けずに並ぶ）」だけを見る。測るのは、紙を画面に描く E の実装者（DOC-V15）。計算と違えば数と `layoutVersion` を直す。
- 上の数は、試験の1か所の定数に置く（実際のプリンターで見て直すときに、場面の作り方だけを変えれば済むように）。

B の枚数の見積もり（21節）は、C で実際のページの割り方に替え、確定の上限（DOC-12）も同じ関数で数える。見積もりはおおむね多めだが、**いつも多いとは限らない**（PR #1198 のコード R3）。少なく数える例：

- 検査結果の一覧で、項目の名前が全角21字・値 `7.4`・単位 `%` の行。見積もりは日付を `0000-00-00` として数えるので1段、紙は「（2026/11/20 採取）」が付いて2段になる。
- 値の欄。見積もりはいつも2段だが、届いた検査の値は200字まで入る。

だから、**B で確定した版が C の数え方で10枚を超えても、印刷・写しは止めず、全ページを刷る**（6.8。上限は確定のときだけ）。C の実装の PR で、上限ちょうどの文書と、上の例の行を並べて10枚を超える版（B の数え方でだけ通るもの。DB に直接用意する）の両方で確かめる。

### 22.5 決めなくてよいと確かめたもの

- **設計メモに反映済み**：生年月日の扱い（6.8 の表の4）、確かめた事実の列（5.6）、写しの紙の欄の状態、409 の中身、前の受付の未交付、`needsAttention` の重なりと `superseded`、20.6 の組の隙間、16節の5の「生年月日」、写した元の2列の CHECK。当たった条件を全部返すこと（PR #1187 のコード R2）と `needsAttention` の定義（同 R1）は 6.8・6.10 のとおりで、C の最初に実装を直す（21節）。
- **B で実装済みで、設計メモの文だけが抜けていた**（この版で足した）：破棄した下書きの確定の 409（6.5）、写した元をたどるときに自分の古い版を数えないこと（6.7）。
- **E（画面）の前でよい**：画面を離れる前の保存の失敗の試験、20.6 の組1の文、転帰の表記、受付の取消の窓の文、先の記入日の断り方、`copiedUnchanged`（E2a で決めた。27節の9）、写す欄を符号だけで照らすこと、20.18 の5・7。
- **D の前でよい**：20.18 の6。

## 23. D の受入テストの前に決めたこと（2026-12-26。`architect`）

決まりの正本は 7.4。ここには理由と、確かめる形、`hazards.md` に足す文を置く。

### 23.1 決めたことと理由

| 番号 | 決めたこと |
| --- | --- |
| 1 | 引用した検査結果が、**この患者への結び付けを一度取り消して、結び付け直した後に未確認**なら、記録の版の印刷を 409 で止める |
| 1の2 | 引用した検査結果 X と**同じ検体かもしれない別の報告 A の結び付けが取り消されていて、X が未確認**のときも、同じ 409 で止める。X が確認済みなら止めず、印刷の窓で知らせる |
| 2 | **疑いの取消（1・1の2）がない未確認**の結果の引用では、止めず、確かめも求めない |
| 3 | 刷った事実を Records の表に残し、結び付けの取消の知らせを、**刷った医師**にも、記録の版と写しの目的・日つきで出す。残っている X を引用した版も、X の行に出す |
| 4 | 訂正の理由の文は、どの目的でも紙に刷らず、「訂正の理由あり（この紙には入っていません）」とだけ刷る |

**1 を止める理由**：取消は「この患者の検体ではないかもしれない」と誰かが疑った事実で、結び付け直しだけでは疑いは解けない（`lab-results-import.md` 6.4.1）。ところが引用は `current` に戻り、画面にも紙にも印が出ないので、刷る医師は疑いがあったことに気づけない。文書の写しと同じ条件にしたので、写しが止まったときに、代わりに記録を刷る回り道もできない。確認は医師なら誰でもでき、行き止まりにならない。

**1の2 を止める理由**（PR #1237 の臨床安全 S1・コード M1）：A の取消は「この検体は、この患者のものではないかもしれない」という疑いで、同じ検体の送り直しなら X にもそのまま当たる。なのに X の引用は `current` のままで、記録にも紙にも印が出ない。刷る医師が気づけない点は 1 と同じなので、同じに扱う。比べた3つ：

| 案 | 採否 |
| --- | --- |
| 未確認なら止める（1 と同じ符号・同じ外し方） | **採る**。確認の窓に A の取消の理由が出るので、確認した医師は疑いを見ている。未確認なら必ず確認でき、行き止まりにならない |
| 確認済みでも止める（取消の知らせを、X に関わる医師が既読にするまで。対応の止め `lab-result-followups.md` 6.6b と同じ条件） | 採らない。確認した医師が休み・退職だと、ほかの医師は確認し直せず（409 `already-reviewed`）、刷るために要らない対応を指示することになる。確認済みの X では、確認した医師と、刷った医師に知らせが出る。刷る前にも窓で知らせる |
| 止めず、残る危険とする | 採らない。A を取り消した後に刷るのは、疑いが既に分かっている場面で、知らせより前に紙が出るのを防げる |

**4 の理由**（PR #1237 のセキュリティ M1）：訂正の理由は自由な文で、「架空の別の患者の所見を誤って書いたため」のように、別の患者の氏名や受診の事実が入りうる。確定した理由は直せず、紙に出る前に止める所もない。取消の理由を刷らないと決めたことともそろう。REQ-324 の3が紙に求めるのは版の番号・状態・出力日時で、理由は版の一覧（同1）で見せる。開示の求めのときだけ刷る案は、開示の紙こそ院外に出るので採らない。開示で理由が要るときは、医療機関が、版の一覧で読んで確かめてから、別に伝える。訂正の理由が「ある」ことは刷るので、受け取った人が、訂正された記録だと気づかないことはない。

**2 を止めない理由**：

- 引用したこと自体が、医師がその値を見て記録に書いた事実で、値を疑う材料がない（1の2 の場面には疑う材料があるので、2 に入れない）。記録の引用には確認の条件がなく（引用メモ 6.2・6.3）、確定した記録を印刷だけで拒むと、開示の求めに応じられない版ができる。
- 止めると、刷るために確認が付く。確認は、誰か1人がすれば確認する医師の一覧から消え、指示した医師には知らせない（確認メモ 14節の2）。開示のために多くの版を刷る医師が、診ていない患者の結果をまとめて確認すると、診ている医師が異常な値を見落とす。印刷のために足した守りが、もっと大きい害を作る。

**3 が要る理由**：2 で止めないので、確認した医師が1人もいない紙が外に出うる。知らせの相手が確認・指示した医師だけだと、その後に結び付けが取り消されても、どの医師にも出ない。1 で止まる場合も、確認した医師に知らせは出るが、紙が外に出たことは出ない（PR #1198 の臨床安全の再確認 R2）。刷ったのはいつも医師なので、本人に知らせれば、確認の有無によらず、紙の行き先を知る人に届く。

**比べた案**：

| 案 | 採否 |
| --- | --- |
| A. 未確認ならすべて止める（文書と同じ条件をそのまま当てる） | 採らない。上の「2 を止めない理由」 |
| B. 止めずに、医師の確かめの印（引用の ID の一覧）で通す | 採らない。1 では、疑いが残る値を、検査結果を見ずに通せる。2 では、疑う材料がないのに毎回求め、読まずに押す確かめになる |
| C. 知らせの相手は変えず、中身に記録の版だけを足す | 採らない。未確認のまま刷った紙が、誰にも知らされない |
| D. 印刷の事実を監査ログから引く | 採らない。監査は後から調べるための記録で、業務の判断に使うと、保存や権限の決まりが業務に縛られる。刷ったときに生きていた結び付けも分からない |
| **E. 1・1の2 だけ止め、刷った事実を残し、刷った医師に知らせる** | **採る**。代償は、D が Orders と書き出しにも触ること |

**文書を**刷った医師は、知らせの相手に足さない。文書は、確認済みの結果しか差し込めず、確認した医師に必ず届くため（14節の4）。記録を刷って相手になった医師には、同じ知らせの中の文書の版も見える（6.7）。ADR は足さない：確認の意味（ADR-0050）も、知らせを「取消の行＋相手の決まり＋既読の行」で決める形（ADR-0057）も変えない。

**残る危険**：

- 1・1の2 で止まったときに、刷りたい医師が確認すると、その結果は、診ている医師の未確認の一覧から消える。2 を止めない理由に挙げた害と同じもので、疑いの取消があった報告に限られるので数は少ないが、残る。
- 刷った後に検査会社の訂正が届いて値が変わっても、刷った医師には知らせが出ない（知らせるのは結び付けの取消だけ）。2 で未確認の値も刷れるので、誤った値の紙が紹介先に残りうる。刷り直した紙には「※出所が訂正された」が出る。
- X が確認済みのとき、印刷の窓の知らせを読み飛ばせば、疑いのある値が印のない紙で出る。刷った後の知らせで気づく。
- 同じ検体と見分けられない送り直し（採取日と指示の両方が変わったものなど。`lab-results-import.md` 6.2.1 の「残る危険」）には、1の2 も X の側の知らせも効かない。
- 文書は、X を確認した後に A が取り消されても、渡すのも写しも止めない（6.8 は変えない）。確認した医師への知らせに、渡した事実が出る（7.4.4）。
- 刷った医師が休み・退職なら読まれない（確認した医師と同じ）。紙を刷らずに画面を見せた・書き写した場合は残らない。引用した記録の書き手には、今も直接は出ない（引用メモ 15節の1）。D より前に刷った紙はない（印刷の口がない）。

### 23.2 受入テストの形

P1 の報告 A を、医師A が O欄に引用して確定した記録の版がある。医師C は、A にも、**P1 のほかのどの報告にも**、確認も対応の指示もしていない（1つでもしていると、取消の候補の絞りに C が入り、7.4.4 の (2) の抜けを見逃す）。「結び付け直す」は、取り消した後に同じ P1 へ。R13〜R20 では、A と同じ採取日の送り直し X（別の受付番号）も、A の取消の前に P1 に自動で結び付いていて、**X の値を**引用した版を使う。止まったときは、どれも印刷の行・成功の `output.printed` ができず、紙を返さない。

| 番号 | 操作 | 起きること |
| --- | --- | --- |
| R1 | 誰も確認していない（取消もない） → C が目的 `referral` で刷る | 201。確かめを求めず、紙に状態の段がない。印刷の行に、A の結び付け1が残る |
| R2 | R1 → A の結び付けを取り消す | C の知らせに出る。`recordVersions[]` にその版があり、`copies` は `referral`・`lastPrintedOn`・`myLastPrintedOn` とも刷った日。`reviewedAt` は null、`reviewedByMe` は偽、`myInvolvement` は `record-printed` だけ。C は既読にでき、件数も減る。関わりのない医師D には出ず、D の既読は 403 `not-reviewer` |
| R3 | 医師A が確認 → 取消 → 結び付け直す → C が刷る | 409 `lab-result-unreviewed`（`quotationIds` はその引用）。`acknowledgedUnlinkedQuotationIds` にその引用を入れても同じ。版の読みでは引用は `current`。医師B が確認すると、刷れて、紙に状態の段がない |
| R4 | 誰も確認しないうちに取消 → 結び付け直す → C が刷る | R3 と同じに止まる（前の結び付けの確認の有無で変わらない） |
| R5 | A を先に P1' に結び付けて取り消し、P1 に結び付ける → P1 の記録に引用して確定 → 確認の前に C が刷る | 201。P1 への結び付けは一度も取り消していない |
| R6 | 結び付け直す → B が確認 → 引用した項目が訂正される（報告は未確認に戻る） | 訂正の前の値を引用した版は刷れて「※出所が訂正された」が出る。訂正の後の値を引用した別の記録の版は 409 で、B がもう一度確認すると刷れる |
| R7 | 結び付け直す → 確認の前に、引用した項目が訂正される → C が刷る | 409。B が確認すると刷れ、「※出所が訂正された」が出る |
| R8 | 取消のまま、C が引用の ID を確かめて刷る → 結び付け直す → B が確認 → もう一度取消 | 紙に「※別の患者の値だった」。印刷の行に A の結び付けの行がない。どの取消の知らせも C には出ない。B への知らせの `copies` に、この印刷は入らない |
| R9 | R1 → 取消（C は既読にしない）→ 結び付け直す → 誰も確認しないうちに、もう一度取消 | C に2つの知らせが出て、どちらの `recordVersions[]` にも写しが出る。片方を既読にしても、もう片方は残る |
| R10 | 2つの報告を1つずつ引用した版で、両方を取り消して結び付け直し、片方だけを確認する | 409 のままで、`quotationIds` は残りの1つだけ。もう片方も確認すると刷れる |
| R11 | C の印刷が結び付けを読んだ後、行を書く前に、結び付けの取消が確定する（印刷の表を別の接続でロックして待たせる。待つ時間は `lock_timeout` より短く） | 印刷は 201 で、行に結び付け1が残り、C に知らせが出る（時刻の前後によらない） |
| R12 | 第1版で引用し、第2版で外した記録と、取消した記録を刷り、結び付けを取り消す | 第1版は `isCurrent: false`、取消した記録は `voided: true` で出て、引用のない第2版は出ない。刷っていない版は `copies` が空で出る |
| R13 | X は未確認。C が X を引用した版を `referral` で刷る → **A を**取り消す | 印刷は 201。C に A の取消の知らせが出て、`basis` は `remaining-report`、A の側の `recordVersions[]` は空、`remaining[]` の X の行の `recordVersions[]` にその版と、`referral`・日・`myLastPrintedOn`。X の行の `reviewedByMe`・`concernsMe` は偽。C は既読にでき、医師D の既読は 403。A を P1 へ結び付け直しても、既読にするまで知らせは残る |
| R14 | **A を**取り消す → C が X を引用した版を刷る | 409 `lab-result-unreviewed`（`quotationIds` は X の引用）。C の版の読みでは、引用は `current` で `sameSpecimenUnlinkExists: true`。A を P1 へ結び付け直しても 409 のまま。医師B が X を確認すると刷れ、紙に状態の段がない。刷った後、C に A の取消の知らせが出て、X の行に写しが出る |
| R15 | 医師B が X を確認 → A を取り消す → C が刷る | 201。刷る前の版の読みで `sameSpecimenUnlinkExists: true`。B と C の両方に知らせが出て、X の行に写し。B の `myInvolvement` は `reviewed-or-instructed` だけで `myLastPrintedOn` は null、C は `record-printed` だけ |
| R16 | A と X を1つずつ引用した版で、A を取り消す → C が刷る | X が未確認の間は 409 `lab-result-unreviewed`（`quotationIds` は X だけ）。確認の後は 409 `copy-unlinked-unacknowledged` で、A の引用の ID を確かめると刷れ、A の引用の下だけに「※別の患者の値だった」。印刷の行には X の結び付けの行だけがある |
| R17 | R13 の後に、X も取り消す | A の取消の知らせは C から消え、X の取消の知らせが出て、その `recordVersions[]` に写し。X を P1 に結び付け直すと、A の知らせも戻る（`remaining[]` に X） |
| R18 | 採取日も指示も違う別の報告 Y を引用した版を、A の取消の後に C が刷る | 201。`sameSpecimenUnlinkExists` は偽で、A の取消の知らせは C に出ない |
| R19 | C と医師E が、X を引用した同じ版を、同じ目的で別の日に刷る（C が先） → A を取り消す | C の知らせは `lastPrintedOn` が E の日、`myLastPrintedOn` が C の日。C がさらに A を確認していた形では、`myInvolvement` が2つとも並ぶ |
| R20 | 医師B が X を確認して文書に差し込み、確定・交付した後に、A を取り消す | B の知らせの X の行の `documentVersions[]` に、その文書が `handedOver` と交付日つきで出る。A の側の `documentVersions[]` は空 |

### 23.3 `hazards.md` に足すこと

D の受入テストか実装の PR で足す（この PR では一覧を変えない。PR #1226 が同じ項目を直しているため）。PR 本文の対応の表に、ここの行を1つずつ並べる。

| 項目 | 足す文 |
| --- | --- |
| HZ-528 | 「記録の版の印刷」の「まだ確かめていないこと」を、次に置き換える。**起こりうること**：検査結果を引用した記録の版を紹介先・開示先に渡した後に、結び付けが取り消され、紙が外に出たことに医師が気づかない。結び付け直しただけで疑いの解けていない値を、印のないまま刷って渡す。取り消した報告と同じ検体の、送り直しの報告を引用した記録を刷り、取消の知らせが来ても、自分が渡した紙のことだと分からない。**対策**：結び付け直した後と、同じ検体かもしれない別の報告が取り消された後は、医師が確認するまで刷れない。確認済みの送り直しは、印刷の窓で知らせる（7.4.2）。刷った事実と、そのとき生きていた結び付けを残し、取り消されたら、刷った医師・確認した医師・指示した医師に、版と写しの目的・日を知らせる。残っている送り直しを引用した版も、その報告の行に出す（7.4.4）。**確かめる予定**：DOC-28・DOC-37・DOC-38（23.2 の R1〜R20）。**残る危険**：刷った医師が休み・退職なら読まれない。引用した記録の書き手には直接は出ない。確認済みの送り直しでは、印刷の窓の知らせを読み飛ばせる。同じ検体と見分けられない送り直しには効かない |
| HZ-596 | **起こりうること**：文書の写しが「結果が未確認」で止まったときに、代わりに同じ値を引用した記録の版を刷って出す。**対策**：記録の版の印刷も、結び付け直した後の未確認で止める（同じ検体かもしれない別の報告が取り消された後の未確認でも止める）。**確かめる予定**：DOC-28（R3・R4・R7・R10・R14） |
| HZ-541 | **対策**：記録の版の印刷は、取消による疑いのない未確認の結果では止めない。刷るために確認が付き、診ている医師の一覧から消えるのを避けるため（23.1）。**確かめる予定**：DOC-28（R1）。**残る危険**：取消で疑いが出た結果で止まったときは、刷りたい医師が確認すれば刷れ、診ている医師の一覧から消える |
| HZ-522 | **残る危険**：未確認の結果を引用した記録の版を紹介先に渡した後に、検査会社の訂正で値が変わっても、刷った医師には知らせが出ない。刷り直した紙には「※出所が訂正された」が出る |
| HZ-589 | **対策**：文書に差し込んだ結果と同じ検体かもしれない別の報告が取り消されたとき、確認した医師への知らせに、その文書を渡したか・写しを刷ったかを出す（7.4.4）。**確かめる予定**：DOC-37（R20）。**残る危険**：その文書を渡すこと・写しを刷ることは止めない |
| HZ-148・HZ-519 | **確かめる予定**：DOC-28（追記の件数、全ページの題に種類と職種） |
| HZ-301〜304 | **確かめる予定**：DOC-38（印刷の行と、刷った医師の既読の往復と細工） |

## 24. D の実装で決めたこと（2026-12-26。開発担当）

決まりの正本は 7.4。ここには、書かれていなかったことと、決めと違う形にしたことを置く。試験の略号は `tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`。

| 番号 | 決めたこと | 理由 | 確かめる試験 |
| --- | --- | --- | --- |
| 1 | 紙の部品（段の割り方・ページ・「写し」と状態の文・番号の書き方）を `src/Zero.Kernel/Printing/` に移し、文書と記録の両方が使う。`layoutVersion` は 1 のまま | 4節・7.4.3。応答の JSON の形・段の割り方・要約値は変えていない | 文書の印刷の試験の全部（変えずに通る）／PaperUnit |
| 2 | 印刷の権限は、7.4・8節のとおり `record.version.print` と `record.history.read.view` の両方で決める。D では前者を足さず `record.physician.write` で代えていたが、#84 の後に足した（2026-12-31）。一緒に決めたこと：(1) 口は `record.version.print` を先に求める。(2) 見る操作 `record.version.print.view` も組で定義するが、求める口はない。(3) 画面の［この版を印刷する］、版の読みに足す2項目、書き出しの取り込みで照らす「刷った職員が、刷った時点で医師」も、同じ `record.version.print` で決める | 断ったときの拒否の記録に、しようとした操作の名前を残すため（REQ-701 の5）。(1) 両方とも足りない職種（医事職員・管理者）では、先に求めた方の名前が残る。(2) `authorization.md` 3.1（表の行ごとに書く操作と見る操作を定義する）。(3) 今の表では `record.physician.write` で決めても結果は同じだが、後で片方の行だけを変えたときに、画面・口・取り込みが食い違わないようにする | RecordPrintRoleAudit `DOC32_REQ701_only_a_physician_prints_a_version_of_any_kind_of_record_and_nothing_is_read_for_the_others`／RecordPrintOperation の全部／`Authorization/Issue550RecordVersionPrintPolicyTests.cs` の全部／画面は `web/src/records/recordPrint.test.tsx` の「サーバーが刷れるかを決める操作 record.version.print で出し分ける」 |
| 3 | 1つの版の読みの `patientDemographicsChanged`（20.18 の6）は、`sameSpecimenUnlinkExists` と同じく、刷れる職員（医師）にだけ返す | 印刷の窓のための項目で、刷れない職員には使い道がない。文書（6.7）で全職種に返すのは、窓口の職員が古い氏名の紙を渡すから | RecordPrint `DOC28_HZ590_…`（医師に返る）／RecordPrintRule `DOC32_REQ701_only_a_physician_reads_that_the_registration_changed`（ほかの職員に返らない） |
| 4 | `remaining[]` の `documentVersions[]` は、書きかけの下書きも出す。`recordVersions[]` は、7.4.4 のとおり出さない | 文書の理由は 7.4.4。記録の書きかけにも同じことが当たる（X の引用は `current` のまま確定できる）ので、7.4.4 の理由「確定が 409 で止まる」は X の側には当てはまらない。設計の決まりは変えずに残した。**見直しが要る** | RecordPrintRule `HZ589_a_draft_document_with_the_resend_is_listed_at_the_side_of_the_resend` |
| 5 | 刷った医師の知らせに要る事実は、Records の公開の口 `IRecordVersionLabUses` で渡す（Orders が使う） | Orders は Records を参照できるが、表は直接読まない（ADR-0016） | RecordPrintNotice の全部、RecordPrintOrder |
| 6 | 結び付けの行の `lab_link_id` に外部キーを張らず、取り込みの照らしだけで守る | スキーマをまたぐため（引用と同じ） | RecordPrintRule `DOC38_HZ301_each_tampering_of_a_print_is_refused_by_its_own_rule` |
| 7 | 書き出しの形の版は 37（はじめ 36 で作ったが、#84 が先に使ったので、その次）。規則の符号は `tenant-export.md` 33節 | | RecordPrintExport・RecordPrintRule |
| 8 | 疑いの取消の (b) は、採取日が違っても、ファイルの指示の識別子が同じなら当たる | `LabResultMatching.SameSpecimen` をそのまま使うため（7.4.2） | RecordPrintRule `R14_HZ528_a_removed_report_of_the_same_order_but_another_collection_day_also_stops_the_print` |
| 9 | 紙の足の患者番号は、画面と同じ7桁（先頭に 0）にそろえる | `patients-ui.md` 4.1（UI-3-9）。診察券と見比べるため | RecordPrintRule `DOC28_HZ001_the_patient_number_on_the_paper_has_seven_digits_as_on_the_screens` |

**受入テストの場面を直した1件**：RecordPrintNotice の `DOC37_HZ600_the_added_items_are_only_in_the_notice_of_the_doctor_and_in_no_other_answer`。対応の一覧に X が出ていることを医師 C で確かめていたが、対応の担当は看護師で、一覧は指定がなければ自分の職種の分だけを出す（`lab-result-followups.md` 6.8）ので、正しい実装でも落ちた。テスト担当が、読む職種ごとに範囲を指定する形に直し、取り消した A の対応の知らせも一覧に出る場面にした。一覧の範囲ごとの確かめは、RecordPrintRule `HZ600_the_added_items_are_in_no_scope_of_the_follow_up_list` にもある。

## 25. E1 の実装で決めたこと（2026-12-26。開発担当）

E1 は、記録の版の印刷の窓（20.11）と、結び付けの取消の知らせに載せる版・理由の文（20.10）。文書の画面（E2）は含まない。画面の約束の正本は 20.10・20.11・20.13。ここには、設計に書かれていなかったことと、その理由を置く。

| 番号 | 決めたこと | 理由 |
| --- | --- | --- |
| 1 | 印刷の応答に患者・記録の ID がないことは、API の形を変えずに補う：窓を開いた回・患者を開いた回が今と同じで、紙の全ページの患者番号と版が窓のものと同じときだけ刷る | 7.4.3 の応答の形は、紙に刷る文字だけを返す約束。印は要求を送った画面の側にあるので、遅れた応答は ID がなくても見分けられる。紙の照らしは、サーバーが別の患者の紙を返した場合の2つ目の守り（紙に載らない食い違い、例えば同じ患者の別の記録の同じ番号の版は、見分けられない） |
| 2 | 印刷の要素 `#record-print` を、処方箋の `#slip-print` と別に置く。用紙は、中身のある方で決める（A4・A5） | 処方箋の印刷の決まりを変えない。両方が空のとき（Ctrl+P など）は、断りの文だけを刷る。断りの文には、記録の写しの刷り方を足した（20.8 の文への差し替えは E2） |
| 3 | 窓を開くときに、版の一覧と版を読み直す | 版の表示を開いたままの間に付いた取消を、押す前に出す。サーバーも刷る直前に 409 で止める |
| 4 | 遅れて届いて捨てた印刷の結果は、枠の知らせで伝える。201 なら「印刷の記録は残っています。」、分からないなら「印刷の記録は残っていることがあります。」。前の患者の氏名は出さない | 20.13 の5。紙のない印刷の記録が残り、取消の知らせがその医師に出るため。知らせは、過去の記録の画面でだけ本体の区画の上に留める（20.13 の5。PR #1282 の画面の確認 U3・動作確認 R1） |
| 5 | 「なぜ自分に」の `myInvolvement` が応答にないときは、確認・指示の今までの文を出す。空・知らない値だけなら「この結果に関わる医師として、あなたに出しています。」 | していないことを「した」と書かない |
| 6 | 刷った医師で、`basis` が `this-report`・`reviewedAt` が null・残っている報告があるときは、「この結果か、受付番号 … を、確認したか、対応を指示しました」と幅を持たせる | 刷ったことで `basis` が `this-report` になり、確認・指示が残っている報告の側だけのことがある。応答では分けられない |

E1 で**作っていない**もの：文書の画面の全部と、文書の写しの窓・渡せない理由の `lab-result-unreviewed`・渡し方の 409（E2）。`record.version.print` の権限は、E1 の後に足した（24節の2）。

## 26. E2 の受入テストの前に決めたこと（2026-12-27。`qa` が、`architect` と `ux-designer` の #550 のコメントをまとめた）

20.3〜20.7・20.13 と食い違う所は、この節が正本。根拠は #550 の2つのコメント（issuecomment-8090127258・issuecomment-8090271575）。

### 26.0 分け方

E2 は、書く側（DW）と渡す側（DO と4つの窓）で、守る約束も使う職種も違い、1つの PR にすると DOC-V の行の大半が一度に載る。17節のとおり E2a → E2b → E2c に分ける。

- E2a だけを取り込んだ間は、確定した文書を刷る画面がない。試作で実在の患者に使わないので、間が空いてよい。**確定の完了の知らせに「窓口で印刷して渡せます」と書くのは E2b**（E2a では、できないことを頼まない）。
- E2a の確定・破棄の完了の後は、DO の代わりに X の同じ受付の指示「文書」の面に戻り、知らせ「療養計画書 第1版を確定しました（10:20）。」を出してフォーカスを移す。文書の行は種類・状態・時刻だけで、［文書を開く］は E2b で足す（E2a で行き先のないボタンを置かない）。
- 書き手でない医師には、下書きの行に「書き手：架空 次郎」を出し、［続きを書く］を出さない（保存は 403 `not-draft-author`）。

### 26.1 X が読む口と時機（20.18 の5）

| 口 | いつ | 使う所 |
| --- | --- | --- |
| `GET /api/patients/{patientId}/document-counts` | 患者を開いたとき1回（左の列と X で1つの結果を分け合う）、文書の作成・確定・破棄の後、［読み直す］。開いた回の `accessReason` を付ける | タブの「下書き N」、確定の帯、記録の確定の完了の知らせ、「本日と前回」の直前の交付、左の列（E2b） |
| `GET /api/patients/{patientId}/documents` | X.指示「文書」のタブを**選んだとき**（面が作られた時でなく。`Tabs` は `keepMounted`）。ほかのタブへ移って戻っても読み直さない。DW から戻ったときは、選んだものとして読む | X.指示「文書」の中 |

- 「下書き N」は**この受付の**生きている下書き（`counts.draftsByEncounter`）。`inProgress` は患者の単位で、未交付の版の訂正中を含まない（6.10）ので使わない。
- 一覧を読んだら、その `counts`・`carePlanReview` で、X と左の列の値も置き換える。画面で行を数えない・日付を計算しない。
- 403 `access-reason-required` の後は、その開いた回では自動で読み直さず、理由の窓も出さない。理由は、タブを選んで一覧を読むときに聞く。
- 管理栄養士は口を呼ばない（20.6 の4）。

### 26.2 応答に足す3つの項目（医師にだけ。看護師・医事職員の応答には項目ごと入れない）

| 口 | 項目 | 形 |
| --- | --- | --- |
| 件数 | `carePlanReview` | 一覧の同じ名前の項目と同じ値。交付の記録がなければ null |
| 件数・一覧の `counts` | `draftsByEncounter` | `[{ "encounterId", "drafts" }]`。生きている下書き（新しい文書・訂正の下書き。書き手を問わない）の数を受付ごとに。0件の受付は入れない。1件もなければ空の並び |
| 下書き・版・候補の、検査結果の差し込みの `source` | `reportId` | 報告の ID。［閉じて結果を開く］の行き先。検査結果でなければ項目を入れない。読めない（`unknown`）ときは null でよい |

9.1 の監査の種類は変えない（件数の口は `patient_document_counts`）。7.1・8.1 の表には、実装の PR で同じ項目を足す。

### 26.3 文（20.3・20.7・20.10 に足す・替える）

| 場所 | 文 |
| --- | --- |
| タブ | 「文書（下書き 1）」／0件「文書」／読み込み中「文書（読み込み中）」／読めない・項目がない「文書（読めません）」 |
| 確定の帯 | 「文書の下書き：1件（この確定には入りません）」。0件なら出さない。読めなければ「文書の下書き：読めません」 |
| 記録の確定の完了の知らせの後 | 「この受付に、書いている途中の文書が1件あります。」［文書の面を開く］。0件なら出さない。読めなければ「書いている途中の文書があるかを読み込めませんでした。文書の面で確かめてください。」［文書の面を開く］。フォーカスは動かさない |
| 直前の交付 | 「療養計画書の直前の交付 2026/08/27（3か月と20日前）」。0か月は「20日前」、0日は「3か月前」、両方0は「今日」。null は「療養計画書の交付の記録なし」 |
| 直前の交付（読めない・項目がない） | 「療養計画書の直前の交付：読み込めませんでした。」［読み直す］。403 `access-reason-required` は「療養計画書の直前の交付：読み込めませんでした。文書の面を開くと、理由を選んで読めます。」で、［読み直す］を出さない |
| 印（`linkReviewMissing`） | 「結び付け直した後、未確認」。DW の欄・確定の窓にも |
| 結果を開くボタン | DW・候補「HbA1c（採取 2026/11/20）の結果を開く」（先に保存し、保存できなければ移らない）、窓の中「閉じて結果を開く」 |
| 確定の 409 `lab-result-unreviewed` | 「確定していません。次の検査結果を、医師がまだ確認していません。」と、止めた値ごとに項目・値・採取日・［閉じて結果を開く］。「結び付け直した」と書かない（応答では分からない） |
| 確定の結果が分からない後の送り直しが断られた | 読み直した状態で答える（26.7 の表）。下書きのままなら、頭を「確定できたか確かめられませんでした。」に替える。「確定していません」とも「確定しました」とも言い切らない |
| 「確定できない理由」 | 下書きの読みで `linkReviewMissing` が真の値があれば「HbA1c の検査結果が未確認です」 |

### 26.4 確定の窓と結果が分からない間（20.7 に足す）

- 送り直しは同じ `requestId`・同じ本文。結果が分からないまま窓を閉じると、DW の欄は読むだけのまま、［確定されたか確かめる］が DW に残る。
- **「第N版を確定しました」と書くのは、自分の要求に 200 が返ったときだけ。** 送り直しが断られた後に読み直して確定済みでも、完了の知らせを出さない。自分の確定が届いていれば送り直しは 200 なので、409 `no-open-draft` は、別の画面が、確定の窓で見た内容と違うものを確定した・破棄したことを表しうる（HZ-104）。
- 送り直しが断られたら、文書を読み直し、その状態で文を決める（26.7）。確定済みなら確定されている内容を見せて確かめさせ、破棄済みなら破棄されたことを知らせる。下書きのままなら、もう一度確かめるところから始めさせる。どの場合も「確定していません」とは書かない（下書きのままでも、最初の送信が後から届きうる）。読み直しも失敗したら、分からないまま（欄は読むだけ、［確定されたか確かめる］を残す）にする。
- 例外は患者の取り違えの 409（20.13）で、「確定していません。」と書く。患者・受付の食い違い（`document-context-mismatch`）は `requestId` の照らしより先に返るが、送り直しは最初と同じ本文なので、最初の送信も同じ理由で断られている。`document-source-not-of-patient` は `requestId` の照らしの後に返るので、確定できていれば 200 になる。

### 26.5 E1 の残り（E2a に入れる）

- 取消の知らせの畳む行の名前（20.10）。
- 記録の版の印刷で、窓の状態と違う紙が返ったときの文（20.11）。文書の写しの窓（E2b）にも同じ文を置く。

### 26.6 受入テスト

- API：`tests/Zero.Api.Tests/Documents/Issue550ScreenReadsTests.cs`（26.2 の項目と、医師でない職員に出ないこと）。`Issue1306DraftNumbersTests.cs`（下書きの番号。6.4 の1・6.5 の1）。
- **実装の PR で、`tests/Zero.Api.Tests/Documents/DocumentDraftNumbers.cs` の `InBodies` を `true` にする。** 文書の既にある試験と、医療機関の分離の試験（`TenantIsolation/DocumentCases.cs`）の、保存・写し・確定の本文に番号が入る。今のサーバーは知らない項目を 400 で断るので、それまでは入れていない。入れずに番号を必須にすると、分離の試験が 400 で落ちる。
- 画面：`web/src/documents/*.acceptance.test.tsx`（X・DW・確定の窓・遅れて届いた応答・権限）、`web/src/labResults/unlinkNoticeVersions.acceptance.test.tsx` と `web/src/records/recordPrintState.acceptance.test.tsx`（26.5）。
- **実装の PR で開発担当が書く**：通し試験（DOC-V1、V2 の実物の応答、V4 の写し、V6 の確定の窓、V7・V13 の1本、V17、V23 の監査が0件）。画面の大きさと実物のサーバーが要るもので、画面がないと書いても確かめられない。K-32（20.14）と `kTargets.ts` も同じ PR。

### 26.7 書いている下書きが、別の画面で保存・確定・破棄されたとき（#1306。`qa` が決め、臨床安全が受入テストで確かめた）

書く画面（DW）と確定の窓を開いている間に、同じ文書が別の画面（別のタブ・別の医師）で変わった場合。HZ-104・HZ-110。

**送る番号**：保存・差し込み・写し・確定は、DW が見ている下書きの `versionNumber`・`attemptNumber` を送る（確定は、窓を開いたときの応答のもの）。断られた後に読み直しても、読み直した別の下書きの番号や新しい `revision` で自動で送り直さない。

**確定されたか・破棄されたかの見分け**：文書の `status` でなく、**DW が見ていた下書きの `versionNumber` の版が、読み直した文書にあるか**で決める。あれば確定済み、なくて、その番号・試みの下書きもなければ破棄済み。訂正の下書き（第2版）を破棄されたとき、`status` は `finalized`（第1版が確定済み）のままなので、`status` で決めると、破棄を「先に確定されています」と知らせる。

**文**：時刻は、その版が確定した時刻。

| 起きたこと | 文 |
| --- | --- |
| 確定（確かめ直しを含む）が 409 `no-open-draft`。読み直すと、見ていた番号の版が確定済み（次の訂正の下書きが始まっていても同じ） | 「この文書は、別の画面で先に確定されています（10:18）。確定の窓で確かめた内容と違うことがあります。確定した内容を確かめてください。」 |
| 保存・差し込み・写しが 409 `no-open-draft`。同上 | 「この文書は、別の画面で先に確定されています（10:18）。入力は残っていますが、保存できません。確定した内容を確かめてください。」 |
| どの操作でも 409 `no-open-draft`。読み直すと破棄済み | 「この下書きは、別の画面で破棄されています。入力は残っていますが、保存できません。」 |
| 確定の確かめ直しが、ほかの理由（400・403・404・500 など）で断られ、読み直すと、見ていた番号の版が確定済み | 「この文書は確定されています（10:20）。別の画面で確定したこともあるので、確定した内容を確かめてください。」（自分の確定が届いていた場合も、これになる） |
| 同じく断られ、読み直すと下書きのまま、または読み直しも失敗 | 「確定できたか確かめられませんでした。」（26.4） |
| 確定が 409 `draft-revision-conflict`（確かめ直しを含む） | 窓を閉じ、20.5 の重なりの文「この下書きは、別の画面で先に保存されています。入力は残っています。」。欄はまた書ける |

**もう書けない下書きの画面**（確定・破棄されていた2つの場合）：

- 確定の窓を閉じる。確定されていれば、**確定されている内容**を同じ画面に出す（［確定した内容を確かめてください］と頼む文だけにしない。E2a では［文書を開く］がまだない）。
- 欄は読むだけにして、打った入力を残す。［下書きを保存する］［内容を確かめて確定する］［下書きを破棄する］は押せず、自動の保存を止める。
- 訂正の下書きが始まっていても、その中身・番号を DW の欄に入れない。訂正は「文書」の面の［続きを書く］から開く。
- 保存できなかった入力があるまま離れるときは、20.4 の確かめの窓を出す。保存は送り直さない。
- フォーカスは知らせに移す（body に落とさない）。

**番号を照らすほかの書き込み**（#1306 の洗い出し）：文書の破棄は、前から番号を照らしている。記録・追記・栄養指導の記録は #1183 で照らした。検査の指示と栄養指導の依頼は、訂正の下書きがなく版が1つなので当たらない。処方は、番号を2つとも省いた本文を今も受ける（HZ-136 に書いてある既知の残り）。

## 27. E2a の実装で決めたこと（2026-12-27。開発担当）

E2a は、診察画面の「文書」のタブと帯、文書を書く画面 DW、新しい文書の確定の窓、#1306、E1 の残り（26.5）。約束の正本は 20.3〜20.7・20.13・26節。ここには、設計に書かれていなかったことと、その理由を置く。

| 番号 | 決めたこと | 理由 | 確かめている試験 |
| --- | --- | --- | --- |
| 1 | 保存・差し込み・写し・確定の前の保存を、1つの列に並べて順に送る。前の書き込みの結果が分からなければ、読み直して、届いていたか（中身と `revision`）を決めてから次を送る | 送る順が入れ替わると、自分の保存どうしが重なりの 409 になる（DOC-V3） | `documentsWrite`「自動の保存の応答を待つ間に差し込んでも、順に送り…」「前の保存が断られたら、待っている差し込みを送らない」 |
| 2 | 訂正の下書きの行には［続きを書く］を出さず、「訂正の続きを書く画面は、まだありません。」と書く（**E2b で置き換えた**。28節の1）。26.7 の「訂正は［続きを書く］から開く」は、E2b で訂正の開始・確定と一緒に作る | 訂正の版の確定の窓（理由と渡した事実。20.7）が E2b なので、開けても確定できない。今は画面から訂正を始められず、この行は API で始めた訂正にだけ出る | 試験なし（E2b で置き換える） |
| 3 | 「第N版を確定しました」の知らせが、確定の後の「書いている途中の文書があります」と並ぶのは、記録の確定の知らせが出ている間だけ | 次の操作の後に、前の件数の知らせを残さない | `documentsExam`「HZ-599 記録を確定した後に…」の組 |
| 4 | 確定の窓を［やめる］で閉じたら、［内容を確かめて確定する］へフォーカスを移す求めを画面の側から出す | 共通の窓は、開く前にフォーカスのあった所へ戻す。保存を待つ間にフォーカスが動いていると、押したボタンに戻らない（UI-7-6） | `documentsFinalize`「［やめる］：…フォーカスは押したボタンに戻る」 |
| 5 | 使っている療養計画書の様式が2つ以上なら、作る前に様式を選ばせる（1つなら選ばせずに作る） | 20.3。2つの様式のどちらで作ったかは、作った後に変えられない | 通し `document-write` |
| 6 | 受付の取消と状態を戻す窓で、残った文書を「文書」（片付ける所は「診察画面の文書の面」）と書く。確定した文書は、取消のある左の列の「文書」と書く（E2b で直した） | 「その他（document）」「ほかの記録」では、何が残っているか分からない | `web/src/reception/documentKind.issue550.test.ts` |
| 7 | 記録の版の印刷の、版の状態の比べは、紙の写しの枠の文（`copyText`）と窓の状態の文で行う | 応答に状態の符号はなく、紙に出た言葉そのものが、渡す相手の読むもの | `recordPrintState.acceptance.test.tsx` |
| 8 | 書く画面の見出しと確定の窓に、様式の版（見本の「様式 第1版」）と受付の担当を出さない。差し込む値の候補の行に、測った職員の氏名を出さない | 下書きの読み（7.1）と候補（6.3）の応答に、この3つがない（様式は ID だけ）。API の形を足すほどの要るものではないと考えた。様式の版が食い違っても、窓には確定される欄の全部が出る | 試験なし |
| 9 | `copiedUnchanged` は、文の欄は文字のまま、選択の欄は選んだ符号の集まり（並びは見ない）で、写した元の版と比べて返す。比べられなければ null で、画面は「前回から写した（直したか確かめられない）」の札と、確定の窓の「前回から写した欄のうち、直したか確かめられない欄：…」で出す | null を「直した」と読むと、見直していない前回の重点を、見直したものとして確定する（HZ-593。PR #1318 のレビュー） | `Issue550WriteScreenFixTests.DOC09_HZ593_…`、`documentsReviewFix.test.tsx`「HZ-593…」の組、通し `document-write` |
| 10 | 値の欄は、差し込んだ値と文字のまま同じなら、届いた文字のまま比べて送る。全角を半角に直すのは、手で打った値だけ。血圧は上と下の組で比べる | サーバーは出所の文字のまま比べる（6.4）。画面が直して送ると、触っていない値が「手で直した・日付なし」になるか、下書き全体が 400 で断られる（HZ-587・597・110。同じレビュー） | `Issue550WriteScreenFixTests.DOC08_HZ587_…`、`documentsReviewFix.test.tsx`「HZ-587・HZ-597・HZ-110…」の組 |
| 11 | 文書のどの読み・書き込みが 403 を受けても、枠にセッションを問い直させる。開く理由の求め（`access-reason-required`）と、画面が消えた後に届いた応答では問い直さない | 別のタブでロックされた後に、患者の情報を残さない（UI-6-6。同じレビュー） | `documentsReviewFix.test.tsx`「UI-6-6…」の組、通し `document-write` |
| 12 | 破棄した下書き（`status` が `discarded`）は、診察画面の「文書」の面の行にしない。ほかに文書がなければ「この受付の文書はありません。」と出す | 行には種類・状態・時刻（保存か確定）を出す（20.3・26.0）が、破棄した文書の応答には下書きも版もなく、時刻も開けるものもない。状態のない「療養計画書」の行は、書いている途中のものに見える。20.6 の一覧にも破棄の組はない。破棄したことと理由は、文書と監査の記録に残る。別の医師が破棄したことを書き手に後から伝えるかは、ほかの医師の破棄を作る E2b で決める | `documentsScreenFix.test.tsx`「Q1…」の組、通し `document-write` 4本目 |
| 13 | 書く画面の知らせ（保存の失敗、重なり、確定の結果が分からない、確定の前の読み直しの失敗、終わっていた）と、その中の操作は、面の見出しと欄の間に置き、欄と一緒に送らない。長い知らせは、面の高さの55%までで、その中で送る | 下の欄を書いている間も見える（UI-6-9・UI-4-7。PR #1318 の画面 U1） | 同「U1…」の組、通し `document-write` 2本目（1366×768・1366×660 で最後の欄まで送る） |
| 14 | フォーカスの行き先（20.14 に足す分）：様式が2つ以上のとき、作るボタン → 様式を選ぶ欄、そこの［やめる］→ 開いたボタン。［選んだ欄を写す］→ 確かめの［やめる］、その［やめる］→［選んだ欄を写す］。写せなかった → その知らせ。［下書きを保存する］が重なりの 409 → 知らせ。［保存されている内容と見比べる］と左の面の［読み直す］→ 左のタブ。欄の［読み直す］→ その欄。［結果を開いて確かめる］→ 検査結果の画面の見出し（画面が置いた所なので、そこで確認・指示の窓を閉じた後は、`lab-result-followups.md` 13.7 のとおり対応の欄へ移す）。結果が分からないまま確定・破棄の窓を閉じた → 知らせ（押したボタンは、分かるまで押せないので、20.7 の「押したボタンへ戻す」に当てない）。どれも、待つ間に職員が別の所へ移っていれば奪わない | 押したボタンが消えるか押せなくなる（UI-7-6・UI-7-9。同 U3） | 同「U3…」の組、`U4` の組、通し `document-write` 1・2・4本目、`patientSide.acceptance.test.tsx`「LR（検査結果の画面）：［指示する］は…」 |
| 15 | 確定・破棄の窓を閉じた後に済んだと分かったときも、診察画面の「文書」の面（E2b からは文書の一覧。28節の1）へ戻って知らせる。ほかの窓が開いていて戻れないとき、別の画面で確定・破棄されていたときは、面の札を「確定」「破棄」（確かめられなければ「確定か破棄（確かめられません）」）にし、下書きの形（破線の枠と地）を外す | 「確定しました」と「下書き 第1版」を並べない（UI-4-1・UI-4-2。同 U4） | 同「U4…」の組、通し `document-write` 4本目 |
| 16 | 候補の「差し込み済み」は、差し込んだ値のままのときだけ出す。手で直した後は［差し込む］を出し、押すと同じ出所の値と日付に戻る。見出しには今の値の由来を書き、入れ替わることは、差し込んだままでないときだけ書く | 直した値を元へ戻す道がなかった（20.5、見本 `do-values.html`。同 U5、動作確認 R2） | 同「U5…」の組、通し `document-write` 1本目 |
| 17 | 様式が2つ以上なら「選んでください」から始め、選ぶまで作れない。「継続」を選んで「何回目」が空の間は、誤りの形にせず、確定できない理由に出す | 先頭の様式のまま作ると、後から変えられない。入れる前から誤りに見せない（UI-6-4。同 R1・R3） | 同「画面 R1…」「画面 R3…」 |
| 18 | 書き込みの列が空いたとき、送れる入力が残っていて、保存の失敗の知らせも出ていなければ、自動の保存の時計を入れ直す（［読み直す］の後、前の操作が断られて送らなかった差し込みの後、破棄が断られた後）。失敗の知らせが出ている間は、今までどおり繰り返さない | 列に並べるときに時計を止める。［読み直す］は失敗の知らせを消すので、入れ直さないと、書いた文が保存されないまま、気づく手がかりも小さい文だけになり、ロックで失われる（HZ-110。PR #1318 の動作確認 Q2） | 同「HZ-110 Q2…」の組、通し `document-write` 1本目 |
| 19 | 知らせが出て欄の区画が低くなったら、フォーカスのある欄の、新しく隠れた分だけ区画を送る | 1366×660 で下の端の欄を書いていると、知らせの高さ（67px）だけ下がって隠れる（UI-6-2。同 動作確認 R3・画面 R5） | 通し `document-write` 2本目 |

E2a で**作っていない**もの：文書の一覧 DO と左の列、印刷・交付・写しの窓、訂正・取消・ほかの医師の破棄・確定の後の確かめ、訂正の版の確定（E2b）、様式と渡し方の設定の画面（E2c）。病名の転帰の「治ゆ」へのそろえ（`text_schema` を上げる）、紹介状の測定の一覧に血圧の上だけを差し込めることは、紙の文を触る E2b で扱う。

確定した文書の値の出所（予診）が後から訂正・取消されても、予診の画面の知らせは引用した記録だけを挙げ、文書に触れない（HZ-588 の残る危険。PR #1259 の臨床安全 R3）。文書の一覧の「対応が要る」（E2b）で気づく形にする。

## 28. E2b の実装で決めたこと（2026-12-28。開発担当）

E2b は、文書の一覧 DO と左の列、件数、印刷・交付の窓、訂正・取消・ほかの医師の破棄、確定の後の知らせの確かめ、訂正の版の確定、E1・E2a の推奨の残り。約束の正本は 20.2・20.6〜20.10・20.13・6.8〜6.10。

| 番号 | 決めたこと | 理由 | 確かめている試験 |
| --- | --- | --- | --- |
| 1 | 確定・破棄の後は、どこから書き始めても文書の一覧へ移り、その文書を選んで知らせる（知らせに［診察に戻る］）。一覧から開いた書く画面の戻るボタンは「文書の一覧に戻る」 | 20.6。確定した次にすることは、印刷と交付 | `documentsAmend`、`documentsScreenFix`「U4…」の組、通し `document-write` 1・4本目 |
| 2 | 件数は、患者を開いた回ごとの1つの保管役が持ち、始めた順の番号で当てる。後から始めた読みの数を、遅れて届いた前の数で戻さない。最後に始めた読みが失敗したら「確かめられません」にし、その後に前の読みの成功が届いても戻さない。件数を読み直すのは、診察画面・会計連携・処方箋の画面・患者の画面を開いたときと、文書の書き込みの後 | 画面ごとに別の数を持つと、左の列と会計連携で数が食い違う（HZ-599） | `documentsCounterFix`「HZ-599…」の組、`documentsList`「REQ-332・HZ-599 DOC-V8…」の組、処方箋の印刷の後の窓は `prescriptions/slips.impl.test.tsx`「REQ-332 HZ-599…」の組 |
| 3 | 応答の紙と窓の紙の照らしは、全ページの題・版・氏名・生年月日・写しと訂正の印・行・ページの文と、文書の番号で行う | 応答に患者と文書の ID がない（6.8）。中身の同じ別の文書は、番号で分かる | `documentsHandout`・`documentsCounterFix`「…紙と違う」の組 |
| 4 | 断られて窓を閉じたとき、文書の今の版が替わっていれば、選んだ状態を外し「…は、新しい版（第N版）に置き換わりました。一覧から選び直してください。」と出す | 選んだままにすると、手元の古い紙のまま、新しい版の交付を記録できる（HZ-590） | `documentsCounterFix`「HZ-590 刷った後に…」の組、`documentsVerifyFix`「HZ-590・HZ-592 氏名の変更で断られた後…」の組（窓の中身を、確かめていない新しい版に差し替えない） |
| 5 | 交付の 201 だけを「交付を記録しました」と書き、送り直しの 200 では、文書と患者を読み直し、記録した版が今も渡せる・渡せない（訂正の版に替わった、を含む）・確かめられない、で書き分ける。待つ間も「渡さないで」を出し、済まないうちに移ったら枠の知らせに残す。届いた結果は、フォーカスを奪わない | 200 は前と同じ答えで、今渡してよいかは言わない（DOC-V12）。今の版が渡せることは、手元の紙の版が渡せることではない | `documentsHandout`「HZ-589・HZ-592 DOC-V12…」の組、`documentsVerifyFix`「HZ-589・HZ-590・HZ-592 交付の確かめ直しが 200 でも…」「HZ-006・HZ-007・HZ-592 …読み直しを待つ間…」の組、通し `documents-counter` 4本目 |
| 6 | 一覧の「病名・処方の新しい版に変わった」は「出所が訂正された」と出す。種類の別は、選んだ文書の側に出す | 一覧の応答に、出所の種類がない（7.1） | `documentsList`「REQ-332 札と…」 |
| 7 | 訂正の理由は、訂正の下書きの先頭の欄にし、ほかの欄と一緒に自動で保存する。空なら確定できない理由に出す | 20.10。確定の窓にも出す（20.7） | `documentsAmend`「HZ-589・HZ-104 DOC-V5…」の組、通し `documents-counter` 3本目 |
| 8 | ロックの前に書きかけを送り、画面は結果を待たずにロックする。失われたと分かったら（ロックを解いた後でも）、同じ利用者に「文書に、保存していない入力がありました」とだけ知らせる | 待つと、通信が切れているときにロックできない。中身と氏名は、ロックをまたいで残さない（HZ-110、UI-6-6） | `documentsCarryOver`「…持ち越し4・9…」の組、`documentsCounterFix`「HZ-110…」の組 |
| 9 | 確定できない・渡せないときの下の帯のボタンは `aria-disabled` にし、理由と結び付ける。開く前の読み直しの間も同じ | 押したボタンが消えるか無効になると、フォーカスが body に落ちる（UI-7-6） | `documentsHandout`「DOC-V16・UI-7-6…」の組 |
| 10 | 印刷・交付・訂正・取消・破棄の窓は、開く前の読み直しを待つ間に離れる操作が始まったか、ほかの窓が出ていれば開かない（共通の `useWindowGate`）。［紙が出なかった（もう一度印刷する）］から開き直す印刷の窓も同じ。開いてよいかの印は、窓を開く関数の必須の引数にし、渡し忘れを型検査で止める | UI-5-11 | `documentsCounterFix`「UI-5-11…」、`documentsVerifyFix`「UI-5-11…」の組 |
| 11 | 交付の窓の「本日の受付」は、窓を開く前に読み直した一覧から取り、読めなければ窓を進めない（20.9）。取消の窓で一覧を読めなければ、窓は開くが「前の版を渡したかを確かめられません」と書く。この知らせと「この文書は…に渡しています」は、内容の区画の先頭に置く（20.10） | 読めないことを「受付がない」「渡していない」と読ませない。取消は、一覧を読めないことを理由に止めない（誤った文書を渡せなくする操作のため） | `documentsVerifyFix`「REQ-332 交付の窓の「本日の受付」…」「HZ-589 取消の窓…」の組、通し `documents-counter` 5本目（知らせの3つの組を、開いた直後・取消にしている間・結果が分からない間に、1366×768 と 1366×660 で測る） |
| 12 | 一覧の印は、2px の実線の枠を「未交付」だけにし、「渡せない」「訂正中」「確かめられない」は注意の形（破線）、「交付後に訂正」「交付後に取消」は「交付済み」と同じ細い枠にする。選んだ行には「選択中」、右の題には版と「未交付」を出す | することのある印を見つけやすくする（UI-4-2、`visual-design.md` 5.5節、見本 `do-counter.html`） | `documentsVerifyFix`「UI-4-2・VD-1-3…」の組、通し `documents-counter` 2本目（枠の太さと形） |
| 13 | 読み直した結果、渡せない・訂正や取消ができないと分かって窓を開かなかったときは、左の一覧と件数も読み直す。見出しの［読み直す］は、待つ間も `disabled` にしない | 右の面と左の一覧が食い違う。押したボタンが無効になるとフォーカスが body に落ちる（UI-7-6） | `documentsVerifyFix`「HZ-591・HZ-599…」「UI-7-6 DOC-V16…」の組、通し `documents-counter` 2本目 |
| 14 | 再読み込み・閉じる・「戻る」の前のブラウザの確かめ（#1363。`web-shell.md` 2.2）は、書く画面だけに出す（一覧から開いたときも、訂正の理由だけを書いたときも）。取消・破棄の理由や渡し方を入れた窓には出さない | ブラウザの確かめは、画面の中で捨てる前に確かめる入力と同じ条件にする決まり。この窓は［やめる］で確かめずに閉じる。結果が分からない間に再読み込みしても、開き直せば一覧がサーバーの今の状態を示す | `documentsLeaveSite` の全部 |

E2b で**作っていない**もの：

- 写しの窓（30節で作った）。様式と渡し方の設定の画面は E2c（29節で作った）。
- 生年月日が変わったときの、紙と今の登録を並べた表（20.8。医師だけ）。渡せない版では応答の `paper` が null で、紙の生年月日が画面に届かない。理由の文と印は出し、ボタンは押せない。表には応答の項目を足す必要がある。
- 検査結果の画面から、書いている文書へ戻るボタン（E2a の画面 R2）。置き場所の画面の設計がない。
- 訂正の版の確定の窓に出す「渡した日」は、直前の版の交付だけ。それより前の版の交付は、文書の一覧の版の行に出る（HZ-589 の残る危険。PR #1374 のコード R5・臨床安全 R3）。
- 交付を記録した後に、次の未交付の行を知らせの下に示すこと（20.9。PR #1374 のコード R6）。左の一覧の「未交付」の札と件数で見つける。

## 29. E2c の実装で決めたこと（2026-12-29。開発担当）

E2c は、管理者の「文書の設定」（様式・渡し方・見直しの月数）の画面。約束の正本は 5.2・6.1・7.2・7.3・20.12。受入テストは `web/src/documents/documentSettingsTemplates.acceptance.test.tsx`（以下 Templates）・`documentSettingsHandover.acceptance.test.tsx`（Handover）、実装者の試験は `documentSettingsScreen.test.tsx`（Screen）、通しは `web/e2e/document-settings.e2e.ts`、サーバーは `Issue550TemplateSettingsApiTests`。

| 番号 | 決めたこと | 理由 | 確かめている試験 |
| --- | --- | --- | --- |
| 1 | 左の列の設定の最後に「文書の設定」を1つ足し、様式の一覧・渡し方・見直しの目安を1つの面に並べる。様式を作る・直すときだけ面を替え、一覧は隠して残す | 行き先を3つに増やさない。様式を見に行っても、渡し方・月数の書きかけが消えない | Templates「一覧（20.12）」、Screen「様式を直す画面を開いて戻っても…」 |
| 2 | サーバーは、様式を作る送り直し（同じ `requestId`）で名前が違えば 409 `request-id-reused` にする。作った後に名前・使う状態を変えた様式では比べない | 前は 200 で前の名前のまま残り、画面が「保存した」と出せた。変えた後まで比べると、作った自分の送り直しが断られる | サーバー `DOC23_reusing_the_request_of_a_new_template_with_another_name_is_a_409_and_the_first_name_stays`・`DOC23_the_resent_request_of_a_new_template_still_answers_200_after_the_name_was_changed` |
| 3 | 応答が届かない・5xx は「確かめられませんでした」とし、［もう一度送って確かめる］で同じ `requestId`・同じ中身を送る。結果が分かるまで、欄は直せない | 言い切ると、様式が2つできるか、保存したつもりの様式がない | Templates「応答が届かない…」の組、通し1本目 |
| 4 | 名前の変更（`PATCH`）には `requestId` がない。応答が届かない・409 のときは一覧を読み直し、今の名前が入れた名前と同じなら済んだものとして、続けて版を保存する。「先に変えられた」と書かない | 自分の変更を、別の人の変更と読ませない | Screen「様式の名前の変更の応答が届かない…」の3件 |
| 5 | 名前と欄の両方を直したときは、名前 → 版の順に送る。名前が断られたら版を送らない | 断られやすい方（同じ名前）を先に確かめる | Templates「名前と欄の両方を直し…」の2件 |
| 6 | 409 の後は、入力を残したまま、面の先頭の「先に変わった所」に、開いたときの版と今の版の違いを1行ずつ「変わった欄「X」：今の中身（前は…）」で出し、そこへ送る。触っていない名前は今の名前に合わせる。今の版を読めなければ［今の版を読み直す］だけを出し、保存させない | 相手が直した検査の対応を、見ないまま前の対応で上書きしない（HZ-586） | Templates「別の管理者が先に版を足した…」、Screen「先に変えられていた（409）」「別の管理者が検査の項目を直した後の 409…」、通し2本目（面を下へ送ってから断られる） |
| 7 | 検査の欄は、1つの項目を1行で「検査結果の「名前」〔符号〕検査会社」と書く。欄の窓でも、選んだ項目を同じ形で一覧にし、1つずつ［外す］。検査会社を選び替えても消えない | 同じ符号でも、会社ごとに違う検査でありうる（HZ-586） | Templates「DOC-V22・HZ-586…」、Screen「HZ-586：別々の検査会社の項目が2つある欄で…」、通し1・2本目 |
| 8 | 欄の窓では、残す欄の `field_key` と、同じ言葉の選択肢の `choice_key` を変えない。言葉を変えた選択肢は新しい符号にし、窓にそう書く。欄の種類は足した後に変えられない | 変えると、前回からの写しが、違う意味の欄・選択肢に入る | Templates「並べ替える・外す…」「選択肢を並べ替え…」「乱数の種550…」 |
| 9 | 保存した後は、直す画面に留まって「第N版を保存しました」と出す | 続けて直すことが多く、一覧へ戻すと何が保存されたかを見比べられない | 通し1本目 |
| 10 | 見直しの月数は、409・応答なしの後に今の値を読み直し、入力と同じなら「今の設定は、入力と同じ「4か月」になっています。もう一度保存しなくてかまいません。」と書く。「保存しました」とも「保存していません」とも書かない | 遅れて届いた自分の変更か、別の人の変更かは分からない | Screen「見直しの月数：応答が届かなかった自分の変更が、後からサーバーに届いた」、Handover「療養計画書の見直しの月数」の組 |
| 11 | 渡し方は、使わないものと同じ名前も足させない（［また使う］を案内する）。名前は NFKC と前後の空白を除いて比べる | 同じ名前が2つあると、過去の交付の記録と見分けられない | Handover「足す：名前が正しくない…」（使っている名前との重なり）。使わない名前との重なりは Screen「使わない渡し方と同じ名前…」 |
| 12 | 必須の印は、記入日・初回継続・氏名では選ばせず、「必ず入れる」「必ず載る」と書く | サーバーがいつも求める。外せるように見せない | 試験なし（撮影で見た） |
| 13 | 保存・使わない・渡し方の操作の続けての押し（1秒以内）は受けない。様式と見直しの月数の［保存する］は、受けなかったときにフォーカスを知らせへ戻す。［外す］も、上がってきた次の欄まで外さない | 2度押しで、見ていない版を上書きする（ボタンに残ったフォーカスで続けて Enter を押す場合を含む）・別の欄を外す | Templates・Handover の「2度押し」の各件、Screen「［外す］を続けて押しても…」「［使わない］に変わった直後の…」、Screen「［保存する］を続けて押した2回目は受けず…」 |
| 14 | 様式の欄の名前・役割・前回選んだ選択肢の言葉が変わった欄は、サーバーが写さず `notCopied` で返す（6.4）。写す面では、その欄を選ばせずに、前回の文の下に理由を出す。選んだ後にサーバーが写さなかった欄は、名前と理由を知らせ、1つも写らなければフォーカスを知らせへ移す | 8 で符号を残すので、名前だけを「食事」から「運動」に直した欄に、前の意味の文が写る（HZ-584）。写しを断ってから知らせるより、選ぶ前に分かる方が手戻りがない | サーバー `DOC09_HZ584_a_field_whose_name_role_or_chosen_wording_was_changed_by_the_administrator_is_not_copied_and_is_told`・`DOC09_a_new_template_version_with_the_same_names_roles_and_chosen_wording_still_takes_the_previous_plan`、`documentsTemplateChanged.test.tsx`、通し4本目 |
| 15 | 渡し方・様式の操作の結果と、種類に合わない欄の誤りは、成功・失敗・応答なしのどれでも、知らせへフォーカスを移す。欄の表を送る区画に、留めた見出しの分の余白（`scroll-padding`）を置く | 面を下まで送って押すと、知らせが画面の外に出て、結果が分からない（UI-6-9）。Shift+Tab で戻ったボタンが見出しに隠れる（UI-7-3） | Screen「結果の知らせは、押した行が下にあっても…」の組・「「初回・継続」を入れてから…」、通し3本目 |
| 16 | 検査会社を選ばずに［欄を足す］を押したら、検査会社の欄を誤りの形にし、そこへフォーカスを移す。部品の外に出す誤りの文も、誤りの色にする | 本文と同じ色では、誤りと読めない | Screen「検査会社を選ばずに…」、通し3本目 |

E2c で**作っていない**もの：

- 今の版を作った人の名前（見本 `do-template.html` の見出しの「架空 管理子」）。一覧の応答に職員の名前がなく、7.2 にも決めていない。日付だけを出す。
- 様式の前の版の一覧と、前の版へ戻す操作。戻すときは、前の内容に直して新しい版として保存する（20.12）。
- 渡し方の名前の変更と並べ替え（7.3 に口がない）。
- 予診の項目を「使わない」にしたときに、その項目を指している様式を挙げること（HZ-190 の残る危険）。様式の欄の表・窓には「（使わない項目）」と出る。
- 写しの窓（30節で作った）。

## 30. 写しの窓の実装で決めたこと（2026-12-30。開発担当）

写しの窓は、文書の一覧 DO の［写しを印刷する］と「前の版」の行、写しの窓、版の読みの `copyPaper`。約束の正本は 6.8・7.1・20.8・20.10・20.13。受入テストは `web/src/documents/documentsCopy.acceptance.test.tsx`（以下 Copy）・`documentsCopyMarks.acceptance.test.tsx`（Marks）・`documentsCopyLate.acceptance.test.tsx`（Late）と、サーバーの `Issue550CopyPaperTests`・`Issue550RoleAuditTests`。実装者の試験は `documentsCopyDialog.test.tsx`（Dialog）・`copyPaper.test.ts`（Paper）、通しは `web/e2e/documents-copy.e2e.ts`。

| 番号 | 決めたこと | 理由 | 確かめている試験 |
| --- | --- | --- | --- |
| 1 | 刷ってよいかは、`comparePaper` の1つの関数だけで決める（20.10 の表）。変わった印の文は別の関数で作り、言い当てられなければ「紙に出る印が変わりました。下の内容で確かめてください。」とだけ書く | 文を作れないことを「変わっていない」と読まない | Paper、Marks「窓を開いた後に…」の組、通し1本目 |
| 2 | 結果が分からない後の確かめ直しが 409・503 で断られたら、断られた理由に「前に送った印刷の記録が残っていることがあります。」を足す | 1回目が届いていることがあり、この後の答えからは分からない。黙ると、刷っていないと読む（HZ-592） | Dialog「結果が分からない後に断られた…」の組 |
| 3 | 患者か受付の取り違えの 409（`document-context-mismatch`）では「何も保存していません」と書かず、「…合いません。紙は出ていません。」とする | 写しの窓は何も保存しない。前に送った印刷の記録は残っていることがある | Copy「HZ-008 409…」、Dialog「患者か受付が合わない…」 |
| 4 | 別の患者の値なのに、確かめた印を送る行の ID（`sourceRowId`）が応答になければ、窓を開かない | 「確かめた」と送れないまま刷る道を作らない | Dialog「HZ-006 別の患者の値なのに…」 |
| 5 | 409・503 は、符号によらず版を読み直してから窓の形を決める。読み直した版が刷れなければ、その理由だけを出す | 符号は開いた後の1つの変化しか言わず、ほかの変化も重なりうる | Copy「窓を開いた後に結び付け直された…」「503…」 |
| 6 | 「取り込めていない訂正」を確かめ終えた履歴は、訂正がまだ残っている（紙に「※」がある）ときだけ「確かめ済み」を添えて出す | 履歴から紙の印を作らない（`copyPaper` だけで決める） | Copy「確かめた履歴（acknowledgements）から…」 |
| 7 | 送っている間は、フォーカスを進み具合の文へ、断られた後と読み直しの間は知らせへ移す | 押したボタンが押せなくなると、フォーカスが body に落ちる（UI-7-6） | Dialog「UI-7-6…」 |
| 8 | 一覧で自動に選ぶのは、画面を開いてから1度も文書を選んでいないときだけ | 確かめ直しで外した選択が、後から届いた一覧で新しい版に戻ると、手元の古い紙のまま進める（HZ-590。PR #1374 のコードの再確認 R1） | `documentsCarriedFix`「確かめ直しで外した選択が…」 |
| 9 | 印刷・交付の結果が分からないまま窓を閉じ、読み直すと版が替わっていたら、選択を外し「…は、新しい版（第N版）に置き換わりました。紙が手元にあれば、渡さないでください。一覧から選び直してください。」と出す | 断られて閉じたとき（28節の4）とそろえる（PR #1374 の動作確認 R2） | 同「結果が分からないまま窓を閉じた」の組 |
| 10 | 枠の知らせのうち、交付の「確かめるまで、紙を渡さないでください。」と、最後の入力を保存できなかった知らせは、職員が閉じるまで、次の知らせと並べて残す。ほかは最後の1つだけ | 次の知らせで上書きされて消えると、確かめていない紙を渡しうる（HZ-592・HZ-110。PR #1374 の臨床安全 R1） | 同「枠の知らせ…」1件目 |
| 11 | 枠の知らせを「別の患者」と書くかは、開いた回でなく患者で決める | 同じ患者を開き直しただけで「別の患者を開いたため」と書くと、手元の紙をほかの患者の話と読む（PR #1374 の動作確認 R1） | 同2件目 |
| 12 | 印刷の窓の、氏名が変わった表とチェックは、刷る内容と同じ送る所に置く | 1366×660 で、刷る内容の高さがなくなる（PR #1374 の画面 R6） | 通し `documents-counter` 2本目 |
| 13 | 欄の知らせ（`notices`）のうち、直接の写し元の印と重ねて出さないのは、種類と相手の文書（`document.id` と `copiedFrom.id`）が同じものだけ。どちらかの ID が応答になければ、同じとは読まず、両方出す | 欄に直接の印があるだけで全部外すと、1つ前の計画の訂正と、2つ前の計画の取消が重なったときに、「別の患者の内容が含まれていないか、写した文を読み直してください。」が落ちる（PR #1488 のコード M1・動作確認 Q1。HZ-588） | Dialog「HZ-588 DOC-V20 写した元（2026/08/27）と、そのさらに元…」の組、通し4本目 |
| 14 | 「前の版」は右の面の一番下に置く。版の読みを待つ間に別の文書を選んだら、ボタンの「読み直しています…」を元の名前へ戻す | 今の版の知らせと中身を押し下げない（20.10）。どの版かがボタンの名前から消えない（HZ-596） | Dialog「HZ-596 右の面の「前の版」」の組、通し2本目（前の版が3つ・出所の訂正1件で、知らせと中身の1行目が 1366×768 と 1366×660 で送らずに見える） |

紙の大きさ（DOC-V15 の写しの分）は通し3本目。写し・訂正版・登録の変化の文が全部出て氏名が2行の紙で、頭 42.0mm・本文38段が収まる（20.11）。画面の大きさ（DOC-V6）は、最も長い氏名・10枚の紙・別の患者の値2件で、開いた直後・最後まで送った後・送っている間・結果が分からない間・印が4件変わった後を、1366×768 と 1366×660 で測った（通し2本目）。

8〜12 は、写しの窓ではなく、E2b のレビューの推奨のうち、写しの窓のときに一緒に直すとされたもの（#550 の PM の申し送り）。

**確かめていないこと**：実際のプリンターと、ほかの字体（Noto Sans CJK のほか）。
