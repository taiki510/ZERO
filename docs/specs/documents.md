# 文書の作成と出力：療養計画書・紹介状（構造・データ・API）

- チケット：#550（M3-20b、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- 版：v0.1（2026-12-24）
- ADR：ADR-0063（この設計メモで決めた、モジュールの置き方、様式の版、値の持ち方、印刷と交付）。従うもの：ADR-0002・0016（境界）、ADR-0024（下書きと版）、ADR-0037（取消・破棄）、ADR-0050（検査結果の確認）、ADR-0052（引用）、ADR-0056（印刷）、ADR-0023（ロックの順）、ADR-0014（設定）、ADR-0012（監査）、ADR-0028（書き出し）、ADR-0007（医療機器プログラム）
- 要求：`docs/requirements/clinical-record.md` の REQ-330〜333、REQ-324 の3・5、`common.md` の REQ-701 の表、`representative-cases.md` の CASE-01-v2（R14〜R16・S5・S6）、`m3-m5-remaining-scope.md` の M3-20 と3節の共通の受入条件
- 頼る設計：`record-quotations.md`（引用の形。以下「引用メモ」）、`prescription-slips.md`（印刷と交付。「処方箋メモ」）、`record-corrections.md`（版）、`lab-results-review.md`（確認。「確認メモ」）、`tenant-export.md`（「書き出し」）
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）が別の PR で足す（16節に頼むことだけを書く）
- 出てくる患者・職員・値は、すべて架空である

## 1. 目的と利用場面

CASE-01-v2：医師Aが P1 の再診の中（診察室の PC、患者の前、SOAP と同じ診察）で、前回（D-112）の療養計画書を見ながら今回の下書きを作る。前回の目標を写し、今日の予診の体重・血圧と、確認済みの HbA1c を差し込み、BMI を手で入れ、確定する。会計の窓口で、医事職員Aが処方箋と一緒に印刷して渡し、交付を記録する。同じ読みの別の患者 P1' の値・目標は、候補に出ず、送っても拒まれる。

ほかに、医師が紹介状を作って印刷する場面（REQ-330）と、開示の求めに応じて記録の版を印刷する場面（REQ-324 の3・5）がある。

作るもの：様式の管理、文書の下書き・確定・訂正・取消・破棄、差し込みと前回の写し、印刷、交付の記録、見直しの時期の目安、記録の版の印刷、書き出し・取り込み。

作らないもの：

- 値の計算（BMI など）、目標との比較の印、目標や指導の内容の提案（REQ-331 の7・9）。
- 代行入力の下書き（REQ-307 がまだない。記録・処方と同じく、作るときに足す。14節の1）。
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
| REQ-331 の12（出所の変化の印、結び付けの取消の知らせ） | 6.7 |
| REQ-332 の1〜7 | 5.6、6.9、6.10、9節 |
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

ただし次の2つは、値そのものが無効になったとは限らないので、**確かめの印**で通す（6.5 の手順6）：前回から写した文の写した元が訂正・取消された、差し込んだ検査結果の報告に取り込めていない訂正がある（`blockedCorrection`。確認メモ 6.10）。

### 3.2 検査結果が「確認済み」かの単位

報告の確認の状態（確認メモ 5.4 の `ReviewState`）が `reviewed` のときだけ、その報告の値を差し込める。値ごとに見る案は、同じ報告の別の項目が訂正されて未確認に戻っている間も差し込めてしまう。検査結果への対応を閉じる条件（ADR-0057 の決定4）と同じ単位にそろえた。

### 3.3 ページの割り方

| 案 | 採否 |
| --- | --- |
| A. サーバーが行に割り、ページに詰める。各ページは頭（患者の氏名・生年月日）と足（版・出力日時・N枚中M枚目）を持つ | **採る**。どのページにも患者の識別があることを、ブラウザなしの試験で確かめられる。処方箋メモ 6.7 と同じ考え |
| B. ブラウザに流し込み、表の見出しの繰り返しで頭を出す | 採らない。頭が繰り返されることがブラウザの動きに頼り、枚数を刷れるかも一次資料で確かめていない |

字の幅の数え方（`PrescriptionSlipComposer` の `HalfWidths`・`Rows`）は Kernel に移して両方で使う。1行の字の数・1ページの行の数は Documents の定数（A4。値は画面設計担当が撮って測る。16節）。

### 3.4 訂正中の印刷・交付

訂正の下書きがある文書の印刷・交付は 409 `correction-in-progress` で止める（処方箋メモ 3.8 と同じ）。医師が誤りに気づいて直している紙を渡さないため。破棄すれば元の版を刷れる。

## 4. モジュールと責任

| モジュール | 受け持つこと |
| --- | --- |
| **Documents（新）** | 5節の表、6節の規則、7.1〜7.3 の API、書き出しの部分 |
| Records | 予診の値の公開の読み `IQuotablePreinterviewValues` を足す。記録の版の印刷（7.4） |
| Orders | `QuotableLabValue` に検査会社の参照 `SourceId`（`LabSourceRef`）を足す。病名・処方の公開の読み `IQuotableOrders`、検査会社ごとの項目の一覧 `ILabItemCatalog` を足す。結び付けの取消の知らせに文書を添える（口 `ILabResultDocumentUses` を定める） |
| Reception | 受付の取消・残りの一覧の種類に `document` を足す |
| Access | 操作 `document.write`・`document.print` |
| Audit | 操作と対象の種類（9節） |
| 宿主 | モジュールの登録、`DatabaseRoleGuard` の追記だけの表の一覧、書き出しの順 |

足す公開の口：

| 口 | 定める → 実装する | 中身 |
| --- | --- | --- |
| `IQuotablePreinterviewValues` | Records → Records | 今の `PreinterviewReader` の2つの読み（その患者の今の値の一覧、ID ごとの今の状態）を公開の型で出す。測定値の ID・予診の版の ID・項目の ID・標準の種類・値の文字・単位・測った日時・記録した職員・受付。規則は書き写さず、同じ読みを通す |
| `IQuotableLabValues`（既にある） | Records → Orders | 一覧と状態。`SourceId` だけ足す |
| `IQuotableOrders` | Orders → Orders | `ListCurrentDiseasesAsync(患者)`・`ListCurrentPrescriptionsAsync(患者, 上限)`：確定していて取消していない、今の版だけ。`GetStatesAsync(患者, 版の ID の集まり)`：`current`・`superseded`（今の版の ID）・`cancelled`・`not-of-patient`。文にした写し（病名と転帰・日付、処方の行ごとの薬・量・用法・日数）は Orders が作る。量の書き方の規則を Documents に写さない |
| `ILabItemCatalog` | Orders → Orders | 様式を作る画面のための、検査会社・項目の符号・名前・届いたことのある単位の一覧。患者の情報を持たない |
| `ILabResultDocumentUses` | Orders → Documents | 結び付けの ID の集まりから、その値を差し込んでいる文書（文書の ID・種類・確定した医師・確定したか・交付したか）。値は返さない |

- どの口も、見つからない ID と別の医療機関の ID を `not-of-patient` にし、区別させない。権限の確かめは呼ぶ側。登録がなければ起動を止める。
- `AllowedReferences` に `Zero.Modules.Documents` を足す（Kernel・Audit・Tenancy・Access・Patients・Reception・Records・Orders）。循環はできない。

## 5. データモデル

共通：`tenant_id` と行単位のセキュリティ（FORCE）、一意制約・外部キーは `tenant_id` を先頭に、外部キーは NO ACTION、スキーマをまたぐ外部キーは張らない、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`、`request_id` は `UNIQUE (tenant_id, 職員, request_id)`。自由記述は `patients.md` 4.3 の文字の拒否を通す。CHECK は NULL の列を当てて拒まれることを試験で確かめる。

### 5.1 表と権限

| 表（`documents.`） | 性格 | `zero_app` |
| --- | --- | --- |
| `template` | その他 | SELECT、INSERT、UPDATE（`name`・`active`・`display_order`・`revision`・更新の列） |
| `template_version`・`template_field`・`template_choice`・`template_field_lab_item` | 確定版 | SELECT、INSERT |
| `document` | 保存期間あり | SELECT、INSERT |
| `document_draft`・`draft_field`・`draft_choice`・`draft_source` | 保存期間あり | SELECT、INSERT、UPDATE（中身の列。トリガーで守る） |
| `document_version`・`version_field`・`version_choice`・`version_source` | 確定版・保存期間あり | SELECT、INSERT |
| `draft_discard`・`document_cancellation` | 確定版・保存期間あり | SELECT、INSERT |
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

### 5.3 文書と下書き

`document`：`id`、`patient_id`、`encounter_id`（非NULL）、`kind`、`template_id`、`created_by`、`created_at`、`request_id`。`UNIQUE (tenant_id, id, patient_id)`・`(tenant_id, id, kind)`。書き換えない（患者・受付を付け替える道を作らない）。

`document_draft`：`document_id`、`version_number`、`attempt_number`、`patient_id`（`document` への複合の外部キー）、`template_version_id`、`author`、`base_version_id`（訂正の元。版1は NULL）、`correction_reason`、`revision`、`entry_date`、`plan_round_kind`（`initial`・`continuation`）・`plan_round_number`、`last_saved_at`、`finalized_version_id`。

- 確定も破棄もしていない下書きは文書に1つ（部分の一意の索引）。
- `CHECK ((version_number = 1) = (base_version_id IS NULL))`。訂正の理由は確定までに要る（`document_version` の CHECK でも守る）。
- 回：`initial` なら番号は NULL、`continuation` なら2以上。NULL を明示した CHECK にする。

`draft_field`：様式の版の欄ごとに1行を、下書きを作るときに**すべて**入れ、保存は UPDATE する（行を足し引きしない。医師が消しても行は残る）。列：`field_no`、`kind`（様式の欄への複合の外部キー `(template_version_id, field_no, kind)`）、`text`（文。1000字まで）、`value_text`、`value2_text`（血圧の下）、`checked`、`copied_from_version_id`・`copied_from_field_no`。

- 種類ごとの CHECK：`value2_text` を持てるのは `blood_pressure` だけで、血圧は2つともあるか2つともない。文・値・印は、その種類の列だけに入る。

`draft_choice`：選択肢ごとに1行。`selected`。`single_choice` で選んだものは1つまで（種類を行に持ち、部分の一意の索引）。

### 5.4 差し込みの行（`draft_source`・`version_source`。引用メモ 5.1 と同じ形）

`id`、`field_no`、`position`、`source_kind`（`preinterview`・`lab_result`・`disease`・`prescription`）、`source_id`、`source2_id`、出所をたどる ID、写しの列、`inserted_at`・`inserted_by`、下書きは `added_revision`・`removed_revision`。

| `source_kind` | 指すもの | 写し |
| --- | --- | --- |
| `preinterview` | 測定値の ID。血圧は上が `source_id`・下が `source2_id`。**予診の版の ID は1つの列** | 項目の名前、値（血圧は2つ）、単位、測った日時、記録した職員 |
| `lab_result` | 値の版の ID、報告・結び付けの ID、値の版の番号 | 検査会社の ID・名前、項目の符号・名前、値（届いた文字のまま）、単位、採取日 |
| `disease`・`prescription` | 確定した版の ID | 版の番号、確定した日時、文（Orders が作る。病名1つ・処方1つで1行） |

- 血圧の上と下が同じ1回の測定なのは、予診の版の ID が1つの列だからで、別の日の上と下を組む形を行が表せない。
- 値の欄の外していない行は欄に1つ（部分の一意の索引）。一覧の欄は50まで、同じ出所は1つ。
- 種類ごとの組の CHECK（`IS NOT NULL` を明示）。スキーマをまたぐので外部キーは張らず、患者の一致は 6.4・6.5・11節で照らす。
- 「差し込みのまま・手で直した・手で入れた」は列に持たない。外していない行があり、欄の値が写しと同じなら「差し込み」、違えば「手で直した」、行がなければ「手で入れた」。手で直した値には、出所の値を必ず並べて返す。
- 処方・病名の写しが文なのは、出した書面の記録だから（処方箋メモ 3.3 と同じ）。この写しを処方・会計に使う道は作らない。

### 5.5 版・取消・破棄

`document_version`：`id`、`document_id`・`patient_id`、`version_number`、`template_version_id`、`draft_attempt_number`、`finalized_by`、`finalized_at`、`correction_reason`、`entry_date`・回、`patient_demographics_version`、`facility_profile_version_id`、`physician_name`（確定の時点の表示名の写し）、`content_sha256`。

- 版は「文書・版の番号・試み・書き手」の組で下書きを指す複合の外部キーを持つ（`finalized_by` が下書きの `author` と違う版を作れない）。`CHECK (version_number = 1 OR correction_reason IS NOT NULL)`。
- `version_field`・`version_choice`・`version_source` は下書きの写し。**確定した版に後から行を足させない**（引用メモ 5.1 の封：子を先に、版の行を最後に書き、指す版の行が既にあれば拒む。子から版への外部キーは遅らせる）。
- `content_sha256` は、版の中身を1つの決まった順で直列化した UTF-8 の SHA-256（REQ-320 の4）。

`document_cancellation`：文書に1行。`cancelled_version_number`（今の版）、`reason`（1〜200字）、`request_id`。`draft_discard`：試みに1行。`reason`、`request_id`。

所有者のトリガー（文書の勧告ロックを取ってから読む）：確定・破棄した下書きの中身の変更、取消した文書への版・下書きの追加、確定していない文書の取消を拒む。取り込みの順（11節）で正しい書き出しを拒まない。

### 5.6 印刷と交付

`document_print`：`id`、`version_id`・`document_id`・`patient_id`（版への複合の外部キー）、`print_number`（文書ごとに1から）、`print_kind`（`handout`＝渡すため、`copy`＝開示などの写し）、`purpose`、`layout_version`、`page_count`、`composed_sha256`、`printed_at`・`printed_by`、`request_id`。

- `CHECK ((print_kind = 'copy') = (purpose IS NOT NULL))`、`purpose` は `OutputPurpose` の符号。

`document_handover`：`id`、`version_id`・`document_id`・`patient_id`（同じ外部キー）、`encounter_id`（その日の受付。NULL は「受付なし」）、`method_id`、`handed_at`・`handed_by`、`request_id`。1つの版を2回渡してもよい（紙をなくした、郵送し直した）。

`handover_method`：`code`・`label`・`active`・`display_order`。標準の3つ `in_person`（窓口で手渡し）・`mail`（郵送）・`other`（その他）は、最初の読みで入れ、消せない。

設定：`documents.care_plan.review_highlight_after_months`（区分は診療ルール。1〜24の整数。既定は値なし＝使わない）。

## 6. 規則と手順

書き込みは1つの作業の単位のトランザクション。ロックの順は「受付の行（`LockAsync`）→ 文書の勧告ロック → 自分の行 → 監査」。すべての書き込みの順は、操作の権限（403。何も読まない）→ 対象を読む（404）→ 患者・受付の照合（409 `document-context-mismatch`、拒否の記録）→ ロック → 冪等キー → 状態の確かめ。

冪等キー：同じ職員の同じ `requestId` で、対象と中身が同じなら 200 で同じ結果、違えば 409 `request-id-reused`。状態の確かめより先に見る（取消・破棄の後の送り直しを拒まないため）。

### 6.1 様式（管理者。`settings.update`）

作成と版の追加は、欄の全部を1つの本文で送る。`patient_identity` がない・2つある本文は 400 `template-patient-identity-required`。ほかに、種類と列の組、`field_key` の重なり、`lab` の欄の項目が空、`measurement_item_id` がその医療機関の項目でない、項目の単位と欄の単位が違う、`care_plan` でない様式に `plan_round` がある、を 400 で拒む。`expectedVersion` が違えば 409。

版を足しても、既にある下書き・確定した版は使った版のまま。訂正の下書きは元の版と同じ様式の版で作る。使わない様式（`active = false`）は新しい文書に選べないだけで、読める。

### 6.2 文書を作る（`document.write`）

受付をロックし、取消の受付なら 409 `encounter-cancelled`。ほかの状態（診察終了・会計済みを含む）では作れ、受付の状態は変えない。様式の今の版で下書きを作り、欄の行をすべて入れる。`care_plan` の回は空で始め、写す元の候補の数を画面に見せるだけにする（紙で渡した回を ZERO は知らない）。

同じ受付に、自分の書きかけの同じ種類の文書があれば 409 `open-draft-exists`（二度押しで2つ作らない。その文書の ID を返す）。書きかけの文書は、記録の確定・会計連携の送信を止めない（REQ-333 の3 と同じ考え）。

### 6.3 候補

- 候補の患者は、文書の行の患者。クエリの `patientId`・`encounterId` は照合にだけ使う。
- 欄ごとに返す。`value`・`blood_pressure` は、欄の対応（項目・検査会社と符号）に合う値を、日付の新しい順にすべて返す。1つを選んだ状態にしない。
- 候補の行：値・単位・測った日時か採取日・出所・`insertable`・理由（`unreviewed`＝未確認のため差し込めない、`unit-mismatch`＝単位が違う）。血圧は上と下がそろう予診の版だけ。
- 未確認の行には報告の ID を付け、確認の画面へ進めるようにする。
- 病名・処方は `IQuotableOrders` の今の版。検査結果を読めないときは 503 `document-source-unreadable`（「ない」と読ませない。引用メモ 6.6）。

### 6.4 保存（`PUT /api/documents/{id}/draft`。書き手だけ）

本文は `expectedRevision` と、欄の全部（文・選択・印・値・差し込み）。値の欄は `value`（`value2`）と `source`（種類と ID）を分けて送る。

1. 書き手でなければ 403、`revision` が違えば 409 `draft-revision-conflict`、確定・破棄済みなら 409。
2. 新しい差し込みの出所の状態を引く。
   - 1つでもその患者の値でなければ、409 `document-source-not-of-patient`。**拒否の記録を残す**（取り違えの未遂。S5）。
   - 今の値でない（訂正・取消・結び付けの取消）なら 409 `document-source-not-current`。
   - 検査結果の報告が確認済みでなければ 409 `lab-result-unreviewed`。
   - 欄の対応・単位が合わなければ 400 `source-field-mismatch`・`source-unit-mismatch`。換算しない。
   - どれも何も書かない（文の欄も変えない）。
3. 写しをサーバーが出所から作る。本文の `value` がなければ写しの値をそのまま欄に入れる（桁を変えない）。写しと違う `value` があれば、手で直した値として入れる。
4. **差し込みを外すと、その欄の値も空にする。** 外す保存で前の写しと同じ値が送られたら 400 `value-kept-after-source-removed`。別の患者の値だったと分かって外した欄に、数字だけが「手で入れた値」として残らないようにする。
5. 手で入れる値は、数字と小数点・先頭の `<` `>` だけ（10字まで）。日付・範囲の良し悪しは判断しない。
6. 下書きの `revision` を1つ上げる。既にある差し込みは照らし直さない（自動の保存を止めない。確定で照らす）。

**前回の写し**（`POST …/draft/copies`。`requestId`・`expectedRevision`・`sourceVersionId`・`fieldKeys`）：

- 写せる元は、同じ患者の、取消していない療養計画書の、今の確定版だけ（自分自身を除く）。別の患者・見つからない ID は 409 `copy-source-not-of-patient` と拒否の記録、古い版・取消した文書は 409 `copy-source-not-current`。
- 写すのは `goal`・`behavior_goal`・`guidance` の文と `focus_area` の選択だけ。同じ `field_key`（選択は `choice_key`）の欄へ、サーバーが写す。合う欄がなければ、写せなかった欄の名前を返す。
- 値・主病・達成の状況・回は写さない（今回確かめて入れるもの）。欄に既に文があれば、`overwrite` に挙げた欄だけ置き換える。
- 欄に写した元の版を残す。その後に直しても参照は残り、「写したまま・写した後に直した」は元の版と比べて返す。

### 6.5 確定（書き手の医師だけ。`document.write`）

1. 本文の `expectedRevision` が違えば 409（見ていない中身を確定しない）。
2. 書かれていない `required` の欄、訂正の理由、記入日（今日の日本の日付より後は不可）、回を確かめる。400 `document-incomplete`（欄の名前の一覧）。
3. 外していないすべての差し込みを照らし直す。今の値でなければ 409 `document-source-changed`（欄・状態・同じ項目の今の値の ID）。未確認に戻っていれば 409 `lab-result-unreviewed`。
4. 医療機関の情報（様式に `facility` の欄があるとき）がなければ 409 `facility-profile-missing`。
5. 印字の中身を組み立てる。ページが上限（10枚）を超えれば 409 `document-too-long`。確定した文書は必ず刷れるようにする。
6. 確かめが要る知らせの一覧を作る：写した元が訂正された・取消された、差し込んだ検査結果の報告に取り込めていない訂正がある。本文の `acknowledged` の一覧と**ちょうど同じ**でなければ 409 `document-notices-unacknowledged`（一覧を返す）。画面を開いた後に増えた知らせを、見ないまま通さない。
7. 版の子の行 → 版の行 → 下書きの確定の印。患者の基本情報の今の版、医療機関の情報の版、医師の表示名を固定する。

照らしとコミットの間に出所が変わる隙間は、引用メモ 3.3 と同じ理由でロックを取らず、読むときの印（6.7）で受ける。

### 6.6 訂正・取消・破棄（医師なら誰でも）

- 訂正：`baseVersionId` が今の版でなければ 409。取消した文書は 409。欄・差し込みを写した下書きを作り、書き手は訂正を始めた医師。確定で 6.5 を通る。訂正の版の紙には、その医師の氏名が載る。
- 取消：理由が必須。今の版を本文で照らす。訂正の下書きがあれば 409 `open-correction-exists`（先に破棄する）。取消は戻せない。正しい患者へ写す道は作らない（別の患者の値を運ばない。文書は新しく作る）。
- 破棄：理由が必須。書き手でない医師も破棄できるが、中身は見せない（書き手・日時・種類だけ）。

書き手に限らないのは、書き手が不在のときに、別の患者に作った文書が有効なまま残り、受付も取り消せないのを避けるため（HZ-124 の型）。【推測】

受付の取消：確定していない生きている下書き、または取消していない確定した文書があれば、`IEncounterRecordPresence`（種類 `document`）で止める。破棄・取消を医師の誰でもできるので、行き止まりにならない。

### 6.7 出所が変わった印

文書を返すすべての読み（下書き・今の版・古い版・患者の一覧）で、差し込みごとに出所の状態を引く。

| `sourceState` | 意味 | 印が言うこと |
| --- | --- | --- |
| `current` | 今の値 | なし |
| `superseded` | 訂正された | 訂正 |
| `withdrawn` | 予診・病名・処方が取消された | 取消 |
| `unlinked` | 検査結果の結び付けが取り消された | **別の患者の値だった** |
| `unknown` | 読めなかった | 確かめられない（今の値と読ませない） |

- `IQuotableLabValues` の `Withdrawn` は結び付けの取消だけなので `unlinked` にする。結び直した先の患者は返さない。
- 患者の一覧では、文書ごとに `sourceChanges`（状態ごとの欄の名前）を、交付の状態と並べて返す。
- 確定した後に患者の氏名・生年月日が変わっていれば `patientDemographicsChanged` を返す（紙は確定の時点の写しのまま）。
- **結び付けの取消の知らせ**（確認メモ 6.7 の `unlinkNotices`）に `documents[]`（文書の ID・種類・確定した医師・確定したか・交付したか）を足す。相手は今のまま（確認した医師・対応を指示した医師）。外した差し込み・破棄した下書きは数えない。

### 6.8 印刷（`document.print`）

`POST /api/documents/{id}/prints`（`requestId`・`patientId`・`encounterId`・`versionId`・`printKind`・`purpose`・`accessReason`）。

- `handout`：今の確定版だけ。古い版 409 `version-not-latest`、取消 409 `document-cancelled`、訂正中 409 `correction-in-progress`。
- `copy`：どの確定版も刷れる。目的が必須。紙のすべてのページの頭に「写し」と版の状態（最新・訂正済み（第N版に置き換え）・取消（日付））を刷る。版の履歴を読める医師だけ（8節）。患者に渡す紙と取り違えないため。
- 応答は、サーバーが組み立てた中身（ページごとの行）。画面は並べるだけで、応答の患者・文書が開いているものと違えば置かない。`Cache-Control: no-store`。刷る間だけ画面に置く（ADR-0056 の決定1）。
- **どのページにも**：患者の氏名・生年月日（確定の時点）、題、版の番号、出力日時、「N枚中M枚目」、文書の番号（ID の先頭8文字と印刷の番号）。
- 手で直した値・手で入れた値の印は、画面には出すが紙には出さない（患者・他の医療機関が読む紙で、院内の作業の印は意味を持たない）。測った日・採取日は紙に出す。【推測】
- 同じ `requestId` の送り直しは、6.8 の確かめをもう一度通ったときだけ同じ中身を返す（送り直しまでの間に訂正された版を刷らせない）。出力日時は最初の印刷の時刻。

### 6.9 交付の記録（`document.print`）

`POST /api/documents/{id}/handovers`（`requestId`・`patientId`・`encounterId`・`versionId`・`methodId`・`handoverEncounterId`・`notPrintedAcknowledged`）。

1. 印刷の `handout` と同じ状態の確かめ（今の確定版だけ）。
2. `handoverEncounterId`：その受付の患者が文書の患者でなければ 409 `document-context-mismatch` と拒否の記録。取消の受付・今日でない受付は 409 `handover-encounter-invalid`。ないとき、その患者に今日の（取消でない）受付があれば 409 `handover-encounter-required`（受付の ID を返す）。
3. **今の版を `handout` で刷った記録がなければ** 409 `version-not-printed`（最後に刷った版の番号を返す）。確かめたうえで `notPrintedAcknowledged` を付ければ記録できる。手元の紙が訂正の前の版のことがあるため（REQ-332 の4）。
4. 日時はサーバーの時刻。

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

見直しの時期：その患者の、取消していない療養計画書の交付のうち最も新しい日（日本の日付）と、今日までの経過（月と日）を返す。経過は「交付日に N か月を足した日が今日以前になる最大の N」と残りの日数（月末は暦の足し算の決まりに従う）を、日付を引数で受ける1つの関数で計算する。設定があり「交付日＋設定の月数 ≤ 今日」なら `highlight: true`。設定がない・読めないときは `highlight: false` で、読めないときは `settingUnreadable` を返す。交付の記録がなければ `null`（「交付の記録なし」）。取消した文書の交付は数えない（別の患者に作った文書の交付で、見直しが先に延びない）。検査値・病名は使わない。

## 7. API

本文の知らない項目は 400。409 は中身を返さない。患者の情報を返す読みは `IPatientAccessAudit.OpenAsync`（今日の受付は患者で決める。`accessReason`）を通し、`no-store` にする。

### 7.1 文書

| API | 権限 | 要点 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/documents` | `document.write` | 6.2。`requestId`・`patientId`・`templateId` |
| `GET /api/documents/{id}` | 下 | 今の版の中身、交付・印刷の記録、印。書き手には自分の下書き。ほかの医師には下書きがあること・書き手だけ |
| `GET /api/documents/{id}/source-candidates` | `document.write` | 6.3 |
| `PUT /api/documents/{id}/draft`、`POST …/draft/copies`、`…/draft/discard` | `document.write` | 6.4・6.6 |
| `GET /api/documents/{id}/copy-sources` | `document.write` | 写す元の候補と中身（並べて見る。REQ-331 の8） |
| `POST /api/documents/{id}/finalize`、`…/corrections`、`…/cancellation` | `document.write` | 6.5・6.6 |
| `GET /api/documents/{id}/versions`、`…/versions/{versionId}` | 一覧は `document.print.view`、古い版の中身は `document.write.view` | 状態・確定した医師・日時・訂正の理由（理由は医師だけ） |
| `POST /api/documents/{id}/prints`、`…/handovers` | `document.print` | 6.8・6.9 |
| `GET /api/patients/{patientId}/documents?kind=` | `document.print.view` | REQ-332 の6 の一覧（作った日・回・版・確定した医師・交付）、印、REQ-333 の経過。下書きは医師にだけ「書きかけあり」 |
| `GET /api/encounters/{encounterId}/documents` | `document.print.view` | 窓口で渡す紙を探す。今日の受付の患者の、未交付の版 |

患者の一覧・受付の一覧の先頭に、`patientId`・`encounterId`（サーバーが決めた値）を返す。

### 7.2 様式（`settings.read`・`settings.update`）

`GET /api/document-templates`（`document.write` の職員には使っている様式だけ）、`POST /api/document-templates`、`POST …/{id}/versions`、`PATCH …/{id}`、`GET /api/document-templates/lab-items`。

### 7.3 渡し方・設定（`settings.read`・`settings.update`）

`GET`・`POST`・`PATCH /api/document-handover-methods`（読みは `document.print` でも可）。設定の月数は今の設定の口（`ITenantSettingWriter`・`ITenantSettingListing`）に載せる。

### 7.4 記録の版の印刷（REQ-324 の3・5。Records）

`POST /api/records/{recordId}/versions/{versionId}/prints`（`patientId`・`encounterId`・`purpose`・`accessReason`）。権限 `record.history.read.view`（版を読める職員。REQ-701 の表に印刷の行がないので、読める範囲と同じにする【推測】）。

- 目的がない・知らない符号は 400。版が別の記録のものなら 404。
- 応答は組み立てた中身：患者の氏名・生年月日・患者番号（確定の時点の版）、診療日時、4欄、引用とその状態、確定した職員・日時、訂正の理由。すべてのページの頭に、患者の識別、版の番号、状態（最新・訂正済み・取消）、出力日時、「N枚中M枚目」。追記があれば「追記 N件あり」と刷る（読み落とし。HZ-148）。下書きは刷れない。
- 監査 `output.printed`（既にある操作。目的が必須）。印刷の表は作らない。要求は「操作の記録に残る」ことで、監査の行が目的の列を持つ。送り直しは監査が2件になるだけで害がないので、冪等キーを持たない。
- 「ファイルへの出力」は、ブラウザの「PDF に保存」でこの紙を保存する。
- REQ-324 の2の後半（2つの版の違いを並べる）は #550 の範囲にない（14節の6）。

## 8. 権限（REQ-701 の表のとおり）

| 操作 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 管理者 |
| --- | --- | --- | --- | --- | --- |
| `document.write`（下書き・確定・訂正・取消・破棄） | ○ | × | × | × | × |
| `document.write.view`（下書き・古い版の中身、写しの印刷） | ○ | × | × | × | × |
| `document.print`・`.view`（今の版の印刷・交付、一覧） | ○ | ○ | × | ○ | × |

- `document.write` は `PhysicianOnlyOperations` に入れる（REQ-701 の2。どの設定でも広げられない）。看護師・医事職員の代行入力の△は、REQ-307 を作るときに別の操作で足す。
- `copy` の印刷は `document.print` と `document.write.view` の両方。
- 候補の読み・差し込みは、出所の種類ごとの読みの操作（予診 `preinterview.record.view`、検査結果 `record.history.read.view`、病名 `disease.read.view`、処方 `order.confirm.view`）も確かめる。
- 看護師・医事職員が文書を開くと、紙に載る中身（病名・検査値・処方を含む）が見える。紙を刷って渡す職員なので、印刷の権限で見せる（処方箋メモ 8.1 と同じ判断）。医事職員には、出所をたどる ID と、出所の値の新しい中身を返さない。

## 9. 監査

| 符号（新） | 対象 | いつ |
| --- | --- | --- |
| `document.draft_created`・`draft_saved`・`draft_discarded` | 文書 | 6.2・6.4・6.6 |
| `document.previous_copied` | 写した元の版 | 6.4 |
| `document.finalized`・`correction_started`・`cancelled` | 版・文書 | 6.5・6.6 |
| `document.source_denied`（拒否） | 文書 | 別の患者の値・写した元、患者・受付の照合の違い |
| `document.printed` | 印刷の行 | 6.8 の `handout`。`copy` は `output.printed`（目的つき） |
| `document.handed_over` | 交付の行 | 6.9 |
| `document.template_saved`・`document.handover_method_saved` | 様式の版・渡し方 | 患者なし |

患者 ID は文書の行から取る。文書の中身・理由・出所の患者の ID を、監査・ログ・409 に入れない。対象の種類を `audit-integrity-chain.md` 12.3 に足す。

## 10. 失敗したとき・誤って使われたとき

| 場面 | 扱い |
| --- | --- |
| 別のタブで別の患者を開いたまま保存・確定・印刷・交付 | 409 `document-context-mismatch`、拒否の記録、何も書かない |
| P1' の値・療養計画書の ID を送る | 409 `…-not-of-patient`、拒否の記録、下書きは変わらない |
| 保存した後に予診が訂正された・結び付けが取り消された | 確定が 409。欄を示し、差し込み直すか外す |
| 確定・交付の後に、結び付けが取り消された | 版は変わらない。一覧と版に「別の患者の値だった」。確認した医師の知らせに文書が出る。医師が訂正か取消を決める |
| 二度押し・結果が分からない送信 | 同じ `requestId` で同じ結果。別の `requestId` の2つ目の確定は 409 |
| 2人の医師が同時に訂正を始める | 部分の一意の索引で片方が 409 |
| 刷った後・渡す前に医師が訂正を始めた・終えた | 交付が 409（訂正中・古い版） |
| 印刷の画面で取りやめた | 印刷の記録は残る（サーバーは紙を知らない）。もう一度刷れる。交付の記録は別なので、渡したことにはならない |
| 交付を誤って記録した | 今は直せない（14節の3） |
| 書き手の医師が不在 | 別の医師が破棄・訂正・取消できる |
| 検査結果・病名の側を読めない | 差し込みを足す保存と確定は 503。文だけの保存はできる。読みは `unknown` |
| 別の医療機関の ID | 404、出所の ID なら `not-of-patient` |

## 11. 書き出し・取り込み（`tenant-export.md` に節を足す）

5.1 のすべての表を、本体の書き出しの部分 `documents` として全部の列で書き出す（患者の診療の文書と交付の記録で、欠けると記録の欠けになる）。`setting` だけは `setting_change` から作り直す。形の版は実装の時点の main の次（2026-12-24 の時点の最新は32）。古い版の書き出しは文書0件として読み、古い版を名乗って文書のファイルを持つものは拒む。取り込みの順は orders の後。

入れる順：様式の欄など → 様式の版 → 文書 → 下書き（確定の印なし）→ 下書きの中身 → 破棄 → 版の中身 → 版 → 確定の印 → 印刷 → 交付 → 取消。封のトリガーを外さずに入る順にする。

取り込みで確かめること（1つでも反すれば全体を拒む）：

| 番号 | 確かめること |
| --- | --- |
| X1 | 文書の患者が受付の患者。下書き・版・差し込み・印刷・交付の患者が文書の患者。交付の受付の患者も同じ |
| X2 | 差し込みの出所が実在し、その患者の値で、写しが出所と同じ（予診は項目がこれまでに持った名前のどれか。検査結果は結び付けの患者。取り消した結び付けでもよい） |
| X3 | 血圧の上と下が同じ予診の版の、上（収縮期）と下（拡張期） |
| X4 | 差し込みの項目・単位が様式の欄の対応と合う。様式の欄の決まり（6.1 と同じ関数） |
| X5 | 版の中身が、確定した下書きの中身と同じ。版の番号が欠けない。`content_sha256` が作り直した値と同じ |
| X6 | 確定・訂正・取消・破棄の職員がその時点で医師。印刷・交付の職員が `document.print` を持つ職種 |
| X7 | 写した元が、同じ患者の療養計画書の版 |
| X8 | 患者の基本情報の版・医療機関の情報の版が実在する。文の文字の検査（API と同じ関数） |

- **拒まないもの**：古い版・取消した文書の印刷と交付、出所が訂正・取消された差し込み、取消した文書から写した欄、取消した受付を指す交付、上限を同時の作成で超えた件数。どれも正しい操作の後にできる。時刻の前後は比べない（別々のトランザクションの `now()` は逆順になりうる）。
- `composed_sha256` は照らさない（組み立てのコードは版で変わる）。
- 出所の確かめのため、Records・Orders に「取り込んだ差し込みを照らす」公開の口を足す（4節の読みの口と同じ規則。古い版・取り消した結び付けも引ける形）。

## 12. 医療機器プログラムの見通し

値の転記・前回の写し・交付日からの経過（事務的な条件）だけで、REQ-331 の医療機器プログラムの見通し（非該当側）のとおり。目標との比較、病名からの主病の自動選択、値からの指導の提案を持たない。候補の表示にも、基準範囲との比べ（`referenceComparison`・`labFlag`）を**出さない**（患者に渡す文書を作る場で、値の良し悪しを示す印を置かない。CASE-01-S6）。

## 13. どう確かめるか

### 13.1 実装の前に書く受入テスト（`qa`。実DB。リスクA）

受入テストの実装前の確かめは臨床安全の担当1人。太字は、抜けていれば必ず足してもらう重要な条件。

| 番号 | 確かめること |
| --- | --- |
| DOC-01 | 様式：欄の全種類で作れる。**`patient_identity` のない・2つの様式を API が拒み、`zero_app` の直接の INSERT も拒まれる**。版を足しても、前の版で確定した文書と書きかけの下書きが変わらない |
| DOC-02 | **患者の照合（書く側。S5）**：P1 の下書きに P1' の予診・検査結果・病名・処方の ID、別の医療機関の ID、見つからない ID を送ると、どれも同じ 409 で、欄・`revision` が変わらず、拒否の記録が残る。正しい欄の変更が混ざっていても何も書かない |
| DOC-03 | **患者の照合（読む側）**：候補・写す元の候補・患者の一覧・受付の一覧に P1' のものが出ない。`patientId` だけを P1' に替えた読みは 409 と拒否の記録 |
| DOC-04 | 候補は今の版だけ。訂正前の値・取消した予診・結び付けを取り消した報告・取消した病名と処方・下書きの処方が出ず、送っても拒む |
| DOC-05 | **未確認の検査結果**は候補に `unreviewed` で出て、送ると 409。確認した後に差し込める。確認の後に訂正が届いて未確認に戻った報告も差し込めない |
| DOC-06 | 血圧：1つの予診の版から上と下が組で入る。上だけの予診は候補に出ない。上の欄に収縮期、下に拡張期。`zero_app` で上だけの行を拒む |
| DOC-07 | 値：`7.45`・`152`・`7.40` が桁のまま入る。単位が違うと 400。身長の欄に体重、HbA1c の欄に別の項目・別の検査会社の同じ符号を送ると 400 |
| DOC-08 | 手で直した値：直すと `edited` になり、出所の値が並んで返る。元の値に戻すと差し込みに戻る。差し込みを外すと値が空になり、同じ値を残す保存は 400 |
| DOC-09 | 前回の写し：目標・重点・指導が写り、写した元が残る。値・主病・達成の状況は写らない。**P1' の療養計画書・古い版・取消した文書は拒む**。文のある欄は `overwrite` がなければ変わらない |
| DOC-10 | **確定（医師だけ）**：看護師・医事職員・管理栄養士・管理者、書き手でない医師は確定できず、設定でも許せない。確定した版の中身を `zero_app` で UPDATE・DELETE・行の追加ができない |
| DOC-11 | **確定の照らし直し**：差し込んだ後に、予診の訂正・取消、検査結果の訂正、結び付けの取消、病名・処方の訂正・取消のそれぞれで 409。差し込み直すと確定できる。手で直した値でも同じく止まる |
| DOC-12 | 確かめの知らせ：写した元の訂正・取消、取り込めていない訂正は、`acknowledged` が一覧とちょうど同じでなければ 409 |
| DOC-13 | 訂正：理由がないと確定できない（API と DB）。別の医師が訂正でき、`finalized_by`・紙の氏名が訂正した医師。同時の訂正は片方だけ |
| DOC-14 | 取消・破棄：理由が必須。取消した文書は印刷（`handout`）・交付・訂正・写しに使えない。別の医師が破棄できるが中身は返らない |
| DOC-15 | 受付：生きている文書がある受付は取り消せず、種類 `document` が返る。破棄・取消の後は取り消せる。文書の作成と受付の取消を同時に送っても、取消の受付に文書が残らない |
| DOC-16 | **出所の印**：確定・交付の後に、訂正・取消・結び付けの取消が起きると、版の中身は変わらず、文書・患者の一覧・古い版のすべての読みで欄と状態が出る。結び付けの取消は `unlinked`。検査結果を読めないと `unknown` |
| DOC-17 | 結び付けの取消の知らせに、その値を差し込んだ文書（確定・交付の有無）が出る。外した差し込み・破棄した下書きは出ない。別の医療機関の文書は出ない |
| DOC-18 | **印刷**：3枚になる文書で、すべてのページに氏名・生年月日（確定の時点）・版・出力日時・N枚中M枚目がある。確定の後に氏名を直しても紙は変わらず、`patientDemographicsChanged` が出る。古い版・取消・訂正中・下書きの `handout` は 409。送り直しまでの間に訂正されたら、同じ `requestId` でも中身を返さない |
| DOC-19 | 写しの印刷：目的がないと 400。すべてのページに「写し」と状態。監査に目的が残る。医師でない職員は 403 |
| DOC-20 | **交付**：確定した今の版だけ。別の患者の受付・取消の受付・別の日の受付を拒む。今日の受付があるのに省くと 409。日時はサーバー。印刷だけでは `not-handed`。刷っていない版は確かめなしに記録できない |
| DOC-21 | 交付の状態：交付 → 訂正で古い版が `corrected-after-handover`・新しい版が `not-handed`、取消で `cancelled-after-handover` |
| DOC-22 | 見直しの時期：既定で `highlight` が偽。設定4か月で、4か月の前日・当日・翌日、月末（10-31 → 2月末）、日本時間の 0〜9時。取消した文書の交付を数えない。交付のない患者は `null` で強調されない |
| DOC-23 | 二重送信（作成・写し・確定・訂正・取消・破棄・印刷・交付）：同じ `requestId` は同じ結果で1行、別の対象に使うと 409、状態が変わった後の送り直しも 200（印刷は DOC-18） |
| DOC-24 | CASE-01-v2 の R14〜R16（API の通し）：差し込みの参照先が D0 の予診・D-112 の予診・D-27 の検査結果、BMI が「手で入れた」、写した元が D-112 の今の版、交付が D0 の受付に結び付き、直前の交付日が D0 |
| DOC-25 | CASE-01-v2 の S5・S6：P1' の文書・交付が始めと終わりで同じ。候補・文書・紙の応答に、比較の印・目標の提案の項目がない |
| DOC-26 | 医療機関の分離：すべての口・公開の読み・表で、別の医療機関の文書・様式・渡し方に届かない |
| DOC-27 | 書き出し：往復して同じ。11節の「拒まないもの」をすべて含む書き出しが入る。X1〜X8 の細工（ハッシュ値を作り直したもの）を、何も書かずに拒む |
| DOC-28 | 記録の版の印刷（7.4）：目的が必須で監査に残る。訂正済み・取消の版で状態が全ページに出る。引用の出所の状態、追記の件数。下書き・別の記録の版は刷れない。医事職員は 403 |
| DOC-29 | 順番の試験（`design-and-verification.md` 3.5）：種を固定した乱数で、差し込み・写し・予診の訂正・結び付けの取消・確定・訂正・取消・印刷・交付・P1 と P1' の切り替えを並べ、各操作の後に「差し込みの出所の患者＝文書の患者」「確定した版の中身と要約値が変わらない」「交付が付くのは確定した版だけ」を確かめる |
| DOC-30 | ログ・監査・409 に、氏名・値・目標の文・取消の理由が出ない |

実装の PR でわざと壊す所：出所の患者の照らし（DOC-02）、確認済みの条件（DOC-05）、確定の照らし直し（DOC-11）、版の封のトリガー（DOC-10）、氏名の欄の外部キー（DOC-01）、`handout` の今の版の確かめ（DOC-18）、交付の受付の患者（DOC-20）、X1・X2（DOC-27）。落ちた試験の名前を PR 本文に書く。

### 13.2 実装の後に動かして確かめること

- `scripts/dev-app.sh` で CASE-01-v2 の 4a・5a・7・10a を通し、`psql` で行を見る。空の DB と、架空のデータの入った DB に移行を当てる。
- 印刷用の画面を Chromium で A4 の PDF にし、3枚の文書のどのページにも氏名・生年月日があり、文字が切れていないことを見る（通し試験にも残す）。実際のプリンターの差は確かめられない。
- 書き出して別の医療機関へ取り込む往復を1回行う。

## 14. 未決事項

1. 代行入力の下書き（REQ-307、REQ-331 の10 の後半）：記録・処方にもまだない。文書だけ先に作ると、代行入力の約束が2つになる。REQ-307 のチケットで、下書きに `entered_by`・指示した医師を足し、「書き手が確定する」を置き換える。**#550 では REQ-331 の10 の後半を満たさない**ので、PM は REQ-307 のチケットに申し送る。
2. 受付のない患者の文書（後日に頼まれた紹介状など）：過去の受付に付けて作れる。受付が1つもない患者には作れない。受付なしの記録と一緒に決める。
3. 交付の誤記録を直す道：今は作らない（処方箋メモ 15節の13 と同じ）。誤ると、見直しの時期がずれ、渡していない紙が「交付済み」に見える。実在の患者に使う前に、処方箋と一緒に決める（`before-production`）。
4. 差し込んだ値の結び付けが取り消されたことを、確認した医師と別の「文書を確定した医師」にも直接知らせるか：今は知らせに文書の医師の名前を載せ、伝えるのは確認した医師に任せる。架空の流れで届かない例が出たら相手を足す（取り込みの照らしも同時に広げる。`lab-result-followups.md` の前例）。
5. 文書を過去の記録の時系列（REQ-302）に出すか：時系列は管理栄養士も読むが、REQ-701 の表で文書は管理栄養士に「×」。今は出さず、患者の文書の一覧で見る。
6. REQ-324 の2の後半（2つの版の違いを並べる）は、#550 にも他のチケットにも入っていない。PM は扱いを決める。
7. 様式の版を変えた後の訂正を、新しい様式で作り直すか：今は元の様式のまま。改定の後に前の様式の訂正が要らないと分かったら見直す。
8. 令和8年度の療養計画書の様式の本文は確かめていない（REQ-331 の【要確認】）。欄の種類で足りるかは、実在の様式に当てるときに確かめる。開発用の種には架空の様式だけを入れる。

## 15. 危険事象の候補（`hazards.md` に実装の PR で足す。番号は実装の時点の空きを確かめる）

| 番号 | 危険事象 | 対策と試験 |
| --- | --- | --- |
| HZ-583 | 別の患者の値・病名・処方が文書に入り、患者や他の医療機関に渡る | 6.3〜6.5、DOC-02・03・29 |
| HZ-584 | 前回の写しで、別の患者の目標・指導が入る | 6.4、DOC-09 |
| HZ-585 | 医師が見ていない検査結果を患者に渡す | 3.2、DOC-05 |
| HZ-586 | 値の取り違え：別の項目の欄に入る、上と下が入れ替わる・別の日の組、単位・桁が変わる | 5.2・5.4・6.4、DOC-06・07 |
| HZ-587 | 手で直した値を、出所の値として読む | 5.4、DOC-08 |
| HZ-588 | 訂正・取消された値のまま確定する。確定の後に変わったことに気づかない。残る危険：確定した医師に直接は知らせない（14節の4） | 6.5・6.7、DOC-11・16・17 |
| HZ-589 | 別の患者の値だった文書が、交付済みのまま気づかれない | 6.7、DOC-16・17 |
| HZ-590 | 患者を見分ける情報のないページができ、窓口で別の患者に渡す | 5.2・6.8、DOC-01・18 |
| HZ-591 | 古い版・取消・訂正中の文書を刷る・渡す。残る危険：前に刷った紙、保存した PDF は止められない | 6.8・6.9、DOC-18・20 |
| HZ-592 | 渡していないのに「交付済み」、渡したのに記録がない。残る危険：誤記録を直せない（14節の3） | 6.9、DOC-20・21 |
| HZ-593 | 前回の目標・指導を、見直さずに今回の計画として確定する | 写す欄を選ばせ、写したままの欄を示す（画面）。達成の状況は写さない。止めることはできない |
| HZ-594 | ソフトが目標・指導を作る、達成の印を付ける | 12節、DOC-25 |
| HZ-595 | 見直しの時期が、取消した文書・別の患者の交付で先に延びる | 6.10、DOC-22 |
| HZ-596 | 写し・古い記録の版の紙を、最新として読む | 6.8・7.4、DOC-19・28 |

既にある項目への書き足し：HZ-001・006・007・008（文書の画面と口）、HZ-103（確定した版）、HZ-105（文書のある受付の取消）、HZ-124（書き手の不在）、HZ-528（結び付けの取消の後に残る値）、HZ-301〜304（取り込み）。

## 16. 画面の設計に頼むこと（`ux-designer`）

置き場は体験の設計のとおり（X.指示の「文書」、列の「文書」）。決めてほしいこと：

1. 差し込みの候補の見せ方（日付と出所。最新を選んだ状態にしない）、未確認の値から確認の画面への道、「差し込み・手で直した・手で入れた」と出所の値の並べ方。
2. 前回と今回を並べる面と、写す欄の選び方、写したままの欄の示し方（HZ-593）。
3. 出所の5つの状態の文言。`unlinked` は「別の患者の値だった」と分かる文にする。
4. 確定の窓（患者の識別、差し込みの日付、確かめの知らせ）と、409 で中身が替わったときの確かめ直し。
5. 窓口での印刷と交付（処方箋と続けて行う）。印刷と交付が別の操作で、最後に刷った版が見えること。
6. A4 の型と、1行の字の数・1ページの行の数（撮って測る）。記録の版の印刷の型。
7. 様式を作る画面。氏名・生年月日の欄を消す操作を置かない。
8. 「交付の記録なし」・経過を出す場所（診察画面と一覧だけ。当日の一覧には出さない。REQ-333 の4）。

API に項目を足す・変えるときは、7節・9節・13.1 も同じ PR で直す。

## 17. 実装の分け方（PM へ）

どれもこの設計メモを「設計」の欄に書けば足りる。書き出し（11節）は、表を作る PR と同じ PR で入れる。

| 案 | 中身 | 試験 | 先に要るもの | リスク | 触るもの |
| --- | --- | --- | --- | --- | --- |
| A 土台と様式 | モジュール、5.2 の表、6.1、7.2、操作の権限、書き出しの部分 | DOC-01、26・27 の該当分 | なし | A（医療機関の分離、認可） | Documents、Access、Audit、宿主 |
| B 文書の作成と確定 | 5.3〜5.5、6.2〜6.7、公開の口、受付の取消 | DOC-02〜17、23・26・27・29・30 の該当分 | A | A | Documents、Records、Orders、Reception、Audit |
| C 印刷・交付・見直しの時期 | 5.6、6.8〜6.10、7.3、字の幅の関数の移動 | DOC-18〜25、残り | B、A4 の型（16節の6） | A | Documents、Kernel、Orders（関数の移動だけ） |
| D 記録の版の印刷 | 7.4 | DOC-28 | C（組み立ての部品） | A | Records |
| E 画面 | 16節の画面 | 画面の試験、CASE-01-v2 の通し | 画面の設計、B・C・D | A | 画面 |

- 受入テストは A・B と C・D の2回に分けて、実装より先に書く。
- B は大きい。分けるなら、差し込みを後にせず、病名・処方・検査の一覧の欄（紹介状）を後にする。差し込みのない文書を先に出すと、値を手で写す道が先にでき、HZ-586 が残る。
- Orders に触る B は、ほかの Orders のチケットと同時に進めない。

## 18. ほかの文書の変える箇所

- この PR：ADR-0063、ADR の一覧。
- 実装の PR：`m2-modules.md` 3節（Documents の行）、`tenant-export.md`（4.2 と新しい節）、`hazards.md`、`audit-integrity-chain.md` 12.3、`information-assets.md`、`lab-results-review.md` 6.7（知らせの `documents[]`）、`record-quotations.md` 4.2（`SourceId`）・13節（文書は Documents に置いた）、`record-corrections.md`（版の印刷）、`reception-list-remaining.md`（残りの種類）、`clinical-record.md` の前提2（手で入れた値の欄を数えた結果）。
