# アレルギー・既往歴・他院の処方薬の記録（構造・データ・API）

- チケット：#89（T-17）。リスクA
- 書いた人：設計担当（architect）。13節（画面と操作の流れ）は画面設計担当（ux-designer）
- 関連する要求：REQ-205、REQ-206、REQ-204 の5（帯のアレルギーの印）、REQ-209 の3・4。関わるもの：REQ-701〜704、NFR-014、NFR-015、NFR-016、NFR-027
- 関連する危険事象：HZ-401〜408、HZ-004（`docs/requirements/hazards.md`）
- 関連するADR：ADR-0002、ADR-0003、ADR-0007、ADR-0012、ADR-0013、ADR-0015、ADR-0016、ADR-0022、ADR-0032（この設計で足す。件の版と区分の状態の台帳、開いたままの画面の読み直し）
- 関連する設計メモ：`docs/specs/patients.md`（同じ Patients のモジュール。API の共通の決まり、版を行の ID で指す形）、`docs/specs/m2-modules.md`（Patients の責任）、`docs/specs/authorization.md`（`allergy.record`・`allergy.record.food`）、`docs/specs/audit-integrity-chain.md`（閲覧の記録 `IPatientAccessAudit`）、`docs/specs/tenant-isolation.md`、`docs/specs/db-roles.md`、`docs/specs/tenant-export.md`、`docs/specs/patients-ui.md` 3節（帯2の印の並び）

用語：

- **区分**：状態を「あり」「なし（確認済み）」「未確認」で持つ単位。アレルギーの3分類（薬・食物・その他）と、既往歴、他院の処方薬の5つ。符号は `allergy_drug`・`allergy_food`・`allergy_other`・`medical_history`・`outside_medication`。
- **件**：区分の中の1つの記録（アレルギーの1件、既往の1件、他院の薬の1件）。
- **件の版**：件を作る・直す・確かめる・服用終了にする・取り消すたびに足す行。前の版は消さず、書き換えない。
- **区分の台帳**：区分の状態を変える出来事（件の作成・取り消し・服用終了、「なし（確認済み）」とその「変わりない」）を、区分ごとに1つずつ番号を振って追記する表。番号を**状態の版**と呼ぶ。
- **有効な件**：取り消していない件。他院の処方薬では、取り消していない**服用中**の件（服用終了の件は数えない。REQ-206 の5）。
- **見える範囲**：職員の職種で見られる区分（REQ-205 の13、REQ-206 の11）。

## 1. 目的と利用場面

| 誰が | いつ | 何をする | 要求 |
| --- | --- | --- | --- |
| 医師・看護師 | 初診の問診の確認・予診・診察、再診で「変わりないか」を聞いたとき | アレルギーを分類ごとに記録する・直す・取り消す、分類ごとに「なし（確認済み）」を記録する | REQ-205 |
| 管理栄養士 | 栄養指導 | 食物アレルギーだけを記録する・直す・取り消す・「なし（確認済み）」にする。薬・その他は見えない | REQ-205 の6・13 |
| 医事職員 | 受付・会計 | 薬・その他のアレルギー、既往歴、他院の処方薬を見るだけ。食物アレルギーは見えない | REQ-205 の6・13、REQ-206 の11 |
| 医師・看護師 | 初診の問診、再診で他院の処方が変わったと聞いたとき | 既往歴と他院の処方薬を記録する・直す・取り消す、他院の薬を服用終了にする、「変わりない」を記録する、「なし（確認済み）」を記録する | REQ-206 |
| 全職種（見える範囲で） | 患者を開いている間ずっと | 帯（REQ-204）でアレルギーの状態を見る。同一人物の疑いの相手のアレルギー「あり」の印を見る | REQ-204 の5、REQ-205 の5・7 |
| 医師 | 診察のたび | 診察画面から既往歴・他院の処方薬の一覧を見る | REQ-206 の4 |

処方とアレルギー・他院の処方薬との自動の照合、相互作用などの確認は作らない（#59（OQ-04）の仮の方針、REQ-206 の補足）。医師が帯と一覧を目で見て判断する前提に立つ（HZ-405 の対策の限界）。照合を作らないので、この機能は医療機器プログラムに当たる判断を含まない（ADR-0007。記録と表示だけ）。

## 2. 受入条件と、この設計で満たす場所

| 受入条件 | この設計での扱い | 節 |
| --- | --- | --- |
| REQ-205 の1 | 台帳に行のない区分は「未確認」。まとめは 5.3節の規則で、未確認の分類があれば「なし（確認済み）」にしない | 4.5・5.3 |
| REQ-205 の2 | 「なし（確認済み）」は台帳の `none_confirmed` の行で、出どころ（必須）・職員・日時を持つ。有効な件がある区分では、アプリが 409 で拒み、DB も台帳の件数の CHECK で拒む | 4.5・6.4 |
| REQ-205 の3 | 件は分類と原因を必須に、症状は任意。コードの欄は DB に空で持ち、API ではまだ受け取らない。件を足すと台帳に `entry_created` が入り、前の「なし」は台帳の先頭でなくなって効力を失う | 4.2・4.5・6.1 |
| REQ-205 の4 | 件の版の表と台帳は追記だけ（`zero_app` に UPDATE・DELETE を与えない）。取り消しは理由が必須の版。最後の有効な件の取り消しで件数が0になり「未確認」に戻る。分類は件の同一性の表に持ち、版の表は分類を含む複合の外部キーで件を指すので、訂正で分類は変わらない（API でも 409） | 4.1〜4.2・4.5・6.2〜6.3 |
| REQ-205 の5 | 帯の口（7.1節）がまとめを返し、画面が帯に常に出す。HZ-408 の読み直しの契機と「いつ読んだか」は 8節 | 7.1・8 |
| REQ-205 の6 | 書き込みは、作成では本文の分類で、訂正・取り消しでは件に記録された分類で、職種の範囲を確かめる | 5.4・6 |
| REQ-205 の7 | 帯の口が、有効な同一性の疑いの印の相手ごとに「見える範囲にアレルギーの件があるか」だけを返し、相手の患者IDで監査ログに残す | 7.1・9 |
| REQ-205 の8 | 書き込みの本文に `patientId`。件はパスの患者のものでなければ 404。版は行の ID（件の版の `versionId`、区分の台帳の `stateEventId`）で照らす。版を進める操作の一覧は 5.2節 | 5.1・5.2・6 |
| REQ-205 の9 | まとめの規則はサーバーの1か所（`AllergySummaryRule`）。27通りを試験で確かめる | 5.3・10.1 |
| REQ-205 の10 | 読めないときに空や「未確認」を返さない（監査に書けなければ 503・500）。台帳の件数と件の数が食い違えば 500（「読み込めなかった」として出す）。画面の表示は 13節 | 7.1・11 |
| REQ-205 の11 | 閲覧は `IPatientAccessAudit.OpenAsync` に読んだものの種類（対象）を渡して1件。書き込みは操作ごとの種類。患者IDは返した・書いた行から | 9 |
| REQ-205 の12 | 表はすべて医療機関で分け、行単位のセキュリティと共通フィルタ。分離の試験に事例を足す | 4・10.4 |
| REQ-205 の13 | 読む口は見える範囲の区分だけを返し、範囲の外の区分は件の有無・件数も含めない。範囲の外の件の ID を指す要求は存在しない件と同じ 404 | 5.4・7 |
| REQ-206 の1・2 | 既往の件、他院の薬の件の版の表。出どころは必須 | 4.3・4.4 |
| REQ-206 の3 | REQ-205 の4と同じ守り。件の種類（区分）は件の同一性の表にあり、訂正で変わらない | 4.1・6.2 |
| REQ-206 の4 | 読む口 7.2節を、患者の画面と診察画面の両方が使う（画面は 13節） | 7.2・13 |
| REQ-206 の5 | 台帳の件数は「有効な件」（他院の薬では服用中の件）だけを数える。服用終了で件数が減る。服用終了の件だけのときは「未確認」と服用終了の一覧 | 4.5・5.3 |
| REQ-206 の6 | 件の版の状態 `active`・`discontinued`・`retracted` と、許す移り方を DB の CHECK と自己参照の外部キーで限る（服用終了から服用中に戻せない） | 4.4 |
| REQ-206 の7 | 件の「変わりない」は件の版（`reconfirmed`）、「なし（確認済み）」の「変わりない」は台帳の行（`none_reconfirmed`）。服用終了・取り消した件、効力を失った「なし」への記録は DB でも拒む | 4.3〜4.5・6.5 |
| REQ-206 の8 | REQ-205 の8と同じ形。作成以外の操作はすべて版を照らす | 5.2・6 |
| REQ-206 の9 | REQ-205 の10と同じ | 7.2・11 |
| REQ-206 の10 | REQ-205 の11・12と同じ | 9・10.4 |
| REQ-206 の11 | 読む口・書く口とも `allergy.record`（見る操作は `.view`）。管理栄養士は 403 | 5.4 |
| REQ-204 の5 | 帯の口 7.1節。見える範囲の外の分類は `hiddenCategories` で返し、画面が「この職種では表示しない」と出す | 7.1・13 |
| REQ-209 の3 | 件・版・台帳の表は患者IDだけで患者を指し、同一人物の疑いの印を読まない（相手の印を出すための読み取りだけ） | 4・7.1 |
| REQ-209 の4 | REQ-205 の7と同じ | 7.1 |

### 2.1 このチケットで決めきらないもの

| 条件 | ここで作る範囲 | 残り | 移す先 |
| --- | --- | --- | --- |
| REQ-205 の5・7「処方の入力画面にも出す」 | 帯の口（7.1節）。処方の画面はこの口をそのまま使える | 処方の画面に出すこと、処方の確定の前に読み直して変わっていれば知らせること（HZ-408） | M3 の処方のチケット（T-29）の設計メモ |
| REQ-205 の3・REQ-206 の1「医薬品マスタからの選択」 | DB にコード体系・コードの列を空で持つ | API で受け取り、マスタで確かめる | M3 の処方のチケット |
| 医療機関単位の書き出し（ADR-0028） | `tenant-export.md` 4.2節に「v1 の範囲外」として表を載せる | 書き出しの範囲に足す | #609 で足した（形の版31。`tenant-export.md` 30節） |

## 3. 比べた案と選んだもの

### 3.1 置き場所

`m2-modules.md` 2節が、アレルギー・既往・服薬歴を `Zero.Modules.Patients`（スキーマ `patients`）に置くと決めている。この設計はそれに従う。別のモジュールに分ける案（たとえば `ClinicalBackground`）は採らない。患者の表への複合の外部キーを張れなくなり（ADR-0016 はスキーマをまたぐ外部キーを禁じる）、同一人物の疑いの印（Patients の表）を読むために公開メソッドが増えるため。モジュールの中では `Background/` の名前空間に分け、基本情報の処理と混ぜない。

### 3.2 状態の持ち方（ADR-0032）

| 案 | 内容 | 判断 |
| --- | --- | --- |
| A. 区分ごとに「いまの状態」の行を1つ持ち、UPDATE する | 状態と確認日の列を書き換える。履歴は別の表 | 採らない。`zero_app` に UPDATE が要り、前の「なし（確認済み）」を消せる（REQ-205 の4）。書き換えと履歴の書き忘れが起きうる |
| B. 状態を持たず、読むたびに件と「なし」の記録から計算する | 有効な件があれば「あり」、なければ最後の「なし」が件より新しいかで決める | 採らない。「なし」の記録と件の作成が同時に起きたとき、両方が通って「件があるのに『なし』が最後」を DB が止められない（HZ-403 の残り）。時刻の比べ方が同じトランザクションの時刻（`now()`）で並ぶので、順序が決まらない |
| **C. 区分ごとの台帳に追記だけ。状態の版の一意制約で区分の書き込みを1件ずつにし、行に有効な件の数を持たせて、前の行との整合を DB が確かめる** | 件の作成・取り消し・服用終了と「なし」の記録が、同じ区分では必ず順に並ぶ。「なし」は件数0のときだけ書ける（CHECK と外部キー） | **採る**。同時の書き込みは一意制約の違反で片方だけ通る（#87 の基本情報の版と同じ形）。いまの状態は台帳の先頭の1行で決まる |

### 3.3 件の持ち方

| 案 | 判断 |
| --- | --- |
| A. 件の1行を UPDATE し、履歴を写す | 採らない（3.2 の A と同じ理由） |
| **B. 件の同一性の表（変えない）と、件の版の表（追記だけ）。版の行は前の版の番号と状態を持ち、自分自身への複合の外部キーで前の版とつなぐ** | **採る**。許す移り方（服用中→服用終了→取り消し など）を DB の CHECK に書ける。分類（区分）は同一性の表にだけ持ち、版の表は区分を含む複合の外部キーで件を指すので、版を足しても区分は変わらない（REQ-205 の4、HZ-407） |

件の版の表を区分の種類ごとに3つ（アレルギー・既往・他院の薬）に分けるのは、項目が違い、1つの表にすると「この区分ではこの列が必須」の CHECK が込み入るため。件の同一性の表と台帳は5区分で共通にする。

### 3.4 版の照らし合わせの形

#87 の基本情報の訂正（`patients.md` 5.5節）と同じ形にする：要求は画面が見ていた版を**行の ID**で送り、版の番号では送らない（版の番号は患者をまたいで重なり、パスの患者を誤ったときに通ってしまう。`patients.md` 5節の共通の決まり、lessons の「比べる版でも結ぶ」）。同時の書き込みは版の番号の一意制約で止め、違反は 409 `version-conflict` にする。2つの版を使い分ける（5.2節）。

- 件を指す操作は**件の版**（`expectedVersionId`）。
- 区分を指す操作（「なし（確認済み）」とその「変わりない」）は**状態の版**（`expectedStateEventId`。台帳の先頭の行の ID。台帳に行がまだないときは `null`）。

## 4. データモデル（`patients` スキーマ）

`patients.md` 4節の決まりに従う：すべての表は医療機関で分け（`tenant_id uuid NOT NULL`、行単位のセキュリティ）、一意制約と外部キーは `tenant_id` を先頭に含める。外部キーの動作は RESTRICT か NO ACTION。時刻は DB の `now()`。職員の列は `StaffId` で、値は `ICurrentUser.StaffId` から取り、本文から取らない。

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `patients.background_entry` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.allergy_entry_version` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.medical_history_entry_version` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.outside_medication_entry_version` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.background_section_event` | 確定版・保存期間あり | SELECT、INSERT |

性格を持つ表を足すので、関門のファイル `tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs` の変更と `gate-change-approved` が要る（`db-roles.md` 6.2節）。移行・権限の一覧と同じ PR で載せる（lessons の「バックエンドとDB」）。

**共通の文字の決まり**：自由記述の項目は、前後の空白を除いて1文字以上。制御文字（Cc。改行だけは許す）、書式の文字（Cf）、対になっていないサロゲートを拒む（`patients.md` 4.3節の「すべての文字の項目に共通の拒否」と同じ処理を使う）。長さの上限は下の表。

### 4.1 `patients.background_entry`（件の同一性。1件1行、変えない）

| 列 | 型 | 制約 | アプリの型 |
| --- | --- | --- | --- |
| `id` | `uuid` | 主キー | `BackgroundEntryId`（モジュールの中の型） |
| `tenant_id` | `uuid` | 非NULL | `TenantId` |
| `patient_id` | `uuid` | 非NULL。`(tenant_id, patient_id)` → `patients.patient` | `PatientId` |
| `section` | `text` | 非NULL、`CHECK (section IN ('allergy_drug','allergy_food','allergy_other','medical_history','outside_medication'))` | `BackgroundSection`（列挙） |
| `request_id` | `uuid` | 非NULL | `BackgroundRequestId`（二重送信の識別子） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` | |
| `created_by` | `uuid` | 非NULL | `StaffId` |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, request_id)`（作成の二重送信。6.1節）、`UNIQUE (tenant_id, id, patient_id, section)`（版の表と台帳の外部キーの先）。
- 索引：`(tenant_id, patient_id, section)`。

### 4.2 `patients.allergy_entry_version`（アレルギーの件の版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`patient_id` | `uuid` | 非NULL |
| `entry_id` | `uuid` | 非NULL |
| `section` | `text` | 非NULL、`CHECK (section IN ('allergy_drug','allergy_food','allergy_other'))` |
| `version` | `integer` | 非NULL、`CHECK (version >= 1)` |
| `change_kind` | `text` | 非NULL（`created`・`corrected`・`retracted`） |
| `status` | `text` | 非NULL、`CHECK (status IN ('active','retracted'))` |
| `prev_version` | `integer` | NULL可（版1だけ NULL） |
| `prev_status` | `text` | NULL可（版1だけ NULL） |
| `cause` | `text` | 非NULL、1〜200文字 |
| `cause_code_system`・`cause_code` | `text` | NULL可。`CHECK ((cause_code_system IS NULL) = (cause_code IS NULL))`。M3 まで常に NULL |
| `symptom` | `text` | NULL可、1〜1000文字 |
| `retraction_reason` | `text` | NULL可、1〜500文字 |
| `recorded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `recorded_by` | `uuid` | 非NULL（`StaffId`） |

- 外部キー：`(tenant_id, entry_id, patient_id, section)` → `patients.background_entry (tenant_id, id, patient_id, section)`。版の行の区分と患者は、件の同一性の行と必ず同じになる（分類を変える版は DB が拒む）。
- 外部キー（前の版）：`(tenant_id, entry_id, prev_version, prev_status)` → この表の `(tenant_id, entry_id, version, status)`。前の版の状態を偽った行は書けない。
- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, entry_id, version)`（同時の書き込みを止める）、`UNIQUE (tenant_id, entry_id, version, status)`（上の外部キーの先）。
- CHECK（前の版とのつながり）：`(version = 1) = (prev_version IS NULL)`、`(prev_version IS NULL) = (prev_status IS NULL)`、`(prev_version IS NULL OR prev_version = version - 1)`。
- CHECK（許す移り方）：`(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('corrected','active','active'), ('retracted','retracted','active'))`。取り消した件の後には版を足せない。`coalesce` は、前の状態が NULL のときに `IN` が NULL になって CHECK を素通りするのを防ぐため（lessons の「OR の片方の項が NULL」と同じ穴。`appointments.md` 5.2 の注）。
- CHECK：`(status = 'retracted') = (retraction_reason IS NOT NULL)`。
- 取り消しの版も、原因・症状を前の版から写して持つ（版の行だけで「何を取り消したか」が読める）。
- 索引：`(tenant_id, patient_id)`。

### 4.3 `patients.medical_history_entry_version`（既往の件の版。追記だけ）

4.2節と同じ列のつくり（`id`・`tenant_id`・`patient_id`・`entry_id`・`section`・`version`・`change_kind`・`status`・`prev_version`・`prev_status`・`retraction_reason`・`recorded_at`・`recorded_by`、同じ外部キー・一意・つながりの CHECK）に、次を持つ。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `section` | `text` | `CHECK (section = 'medical_history')` |
| `condition_name` | `text` | 非NULL、1〜200文字（病名の自由記述） |
| `period` | `text` | NULL可、1〜100文字（「2015年頃」「小児期」） |
| `note` | `text` | NULL可、1〜1000文字（補足） |
| `code_system`・`code` | `text` | NULL可、対で NULL（M3 まで常に NULL） |
| `source` | `text` | 非NULL、`CHECK (source IN ('self_report','family_report','medication_notebook','referral_letter','online_eligibility','other'))`（REQ-206 の2） |

- 許す移り方：`(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('corrected','active','active'), ('reconfirmed','active','active'), ('retracted','retracted','active'))`。
- `reconfirmed`（変わりない）の版は、内容を前の版から写す（アプリが写し、試験で確かめる）。

### 4.4 `patients.outside_medication_entry_version`（他院の処方薬の件の版。追記だけ）

4.3節と同じつくり（`source` を含む）に、次を持つ。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `section` | `text` | `CHECK (section = 'outside_medication')` |
| `status` | `text` | `CHECK (status IN ('active','discontinued','retracted'))` |
| `drug_name` | `text` | 非NULL、1〜200文字 |
| `dosage` | `text` | NULL可、1〜500文字（用法・用量） |
| `prescriber_kind` | `text` | 非NULL、`CHECK (prescriber_kind IN ('institution','otc_supplement'))` |
| `prescriber_name` | `text` | NULL可、1〜200文字。`CHECK ((prescriber_kind = 'institution') = (prescriber_name IS NOT NULL))` |
| `code_system`・`code` | `text` | NULL可、対で NULL |
| `ended_period` | `text` | NULL可、1〜100文字（服用終了の時期。空でもよい）。`CHECK (ended_period IS NULL OR status IN ('discontinued','retracted'))` |

- 許す移り方：`(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('corrected','active','active'), ('reconfirmed','active','active'), ('discontinued','discontinued','active'), ('corrected','discontinued','discontinued'), ('retracted','retracted','active'), ('retracted','retracted','discontinued'))`。
  - 服用終了から服用中に戻る行はない（REQ-206 の6）。服用終了の件への「変わりない」もない（REQ-206 の7、HZ-406）。服用終了の件の訂正（薬名の誤記の直しなど）は許し、状態は服用終了のまま。
  - 誤って服用終了にしたときは取り消し（理由「服用終了の誤り」など）、服用中の件として記録し直す。

### 4.5 `patients.background_section_event`（区分の台帳。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー。API の `stateEventId` |
| `tenant_id`・`patient_id` | `uuid` | 非NULL。`(tenant_id, patient_id)` → `patients.patient` |
| `section` | `text` | 非NULL、5区分の CHECK |
| `state_version` | `integer` | 非NULL、`CHECK (state_version >= 1)`。区分ごとの状態の版 |
| `event_kind` | `text` | 非NULL、`CHECK (event_kind IN ('entry_created','entry_retracted','entry_discontinued','discontinued_entry_retracted','none_confirmed','none_reconfirmed'))` |
| `entry_id` | `uuid` | NULL可。`(tenant_id, entry_id, patient_id, section)` → `patients.background_entry`（同じ患者・同じ区分の件だけを指せる） |
| `prev_state_version` | `integer` | NULL可（版1だけ NULL） |
| `prev_event_kind` | `text` | NULL可（版1だけ NULL） |
| `active_entries_before` | `integer` | NULL可（版1だけ NULL） |
| `active_entries_after` | `integer` | 非NULL、`CHECK (active_entries_after >= 0)`。この出来事の後の有効な件の数 |
| `source` | `text` | NULL可。出どころ（`none_confirmed` だけ必須。値の一覧は 4.3節と同じ。アレルギーの区分では `online_eligibility` を除く） |
| `recorded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `recorded_by` | `uuid` | 非NULL（`StaffId`） |

- 一意：`UNIQUE (tenant_id, patient_id, section, state_version)`（**区分の書き込みを1件ずつにする**。同時の書き込みは片方が違反になる）、`UNIQUE (tenant_id, patient_id, section, state_version, event_kind, active_entries_after)`（下の外部キーの先）、`UNIQUE (tenant_id, id)`。
- 外部キー（前の行）：`(tenant_id, patient_id, section, prev_state_version, prev_event_kind, active_entries_before)` → この表の `(tenant_id, patient_id, section, state_version, event_kind, active_entries_after)`。前の行の件数・種類を偽った行は書けない。
- CHECK（つながり）：`(state_version = 1) = (prev_state_version IS NULL)`、`(prev_state_version IS NULL) = (prev_event_kind IS NULL)`、`(prev_state_version IS NULL) = (active_entries_before IS NULL)`、`(prev_state_version IS NULL OR prev_state_version = state_version - 1)`。
- CHECK（件を指すか）：`(entry_id IS NULL) = (event_kind IN ('none_confirmed','none_reconfirmed'))`、`(source IS NOT NULL) = (event_kind = 'none_confirmed')`。
- CHECK（区分ごとの出来事）：`event_kind NOT IN ('entry_discontinued','discontinued_entry_retracted','none_reconfirmed') OR section IN ('medical_history','outside_medication')`、`event_kind NOT IN ('entry_discontinued','discontinued_entry_retracted') OR section = 'outside_medication'`（アレルギーには「変わりない」も服用終了もない）、`source IS NULL OR source <> 'online_eligibility' OR section IN ('medical_history','outside_medication')`。
- CHECK（件数の移り方。`b` は `coalesce(active_entries_before, 0)`）：

| 出来事 | 件数 | ほかの条件 |
| --- | --- | --- |
| `entry_created` | 後 ＝ b ＋ 1 | |
| `entry_retracted`（有効な件の取り消し） | 後 ＝ b − 1 | |
| `entry_discontinued`（服用中の件の服用終了） | 後 ＝ b − 1 | 他院の薬だけ |
| `discontinued_entry_retracted`（服用終了の件の取り消し） | 後 ＝ b | 他院の薬だけ |
| `none_confirmed` | b ＝ 0 かつ 後 ＝ 0 | **有効な件があるときは書けない**（REQ-205 の2、REQ-206 の5） |
| `none_reconfirmed` | 後 ＝ 0 | 前の行が `none_confirmed` か `none_reconfirmed`（`coalesce(prev_event_kind, 'none') IN (…)`。効力を失った「なし」への「変わりない」は書けない。REQ-206 の7） |

  `CASE event_kind WHEN … THEN … ELSE false END` の1つの CHECK に書く。
- 部分の一意：`UNIQUE (tenant_id, entry_id) WHERE event_kind = 'entry_created'`、`UNIQUE (tenant_id, entry_id) WHERE event_kind IN ('entry_retracted','discontinued_entry_retracted')`、`UNIQUE (tenant_id, entry_id) WHERE event_kind = 'entry_discontinued'`（同じ件の出来事は一度だけ）。
- 索引：`(tenant_id, patient_id, section, state_version DESC)`（先頭の行を引く）。

**いまの状態の決め方**（区分ごと。台帳の先頭の行 ＝ `state_version` の最も大きい行）：

| 先頭の行 | 状態 |
| --- | --- |
| ない | 未確認 |
| `active_entries_after > 0` | あり（他院の薬では「服用中あり」） |
| `none_confirmed`・`none_reconfirmed` | なし（確認済み）。確認日は、さかのぼって最も近い `none_confirmed` の日。最後に確かめた日は先頭の行の日 |
| それ以外（件数0） | 未確認（取り消し・服用終了で件がなくなった。自動で「なし」にしない） |

台帳の件数は、件の版の表から数えた有効な件の数と必ず一致する。読む口は両方を読み、食い違えば 500 にする（7節。黙って誤った状態を出さず、画面に「読み込めなかった」を出させる）。DB の守りは「台帳が自分自身と整合していること」までで、件の版の表との一致はアプリと試験で守る（10.3節）。

**prototype で確かめたこと**：4.4節と 4.5節の表を開発用 DB（PostgreSQL 17）の一時のスキーマに作り、次が拒まれ、正しい行は通ることを確かめた（2026-12-07）。最初の行が `none_reconfirmed`、件数1の後の `none_confirmed`（前の件数を0と偽ると外部キー、正直に1と書くと CHECK）、`entry_created` の後の `none_reconfirmed`、別の患者の件を指す出来事（外部キー）、同じ状態の版の2行目（一意）、アレルギーの区分の `none_reconfirmed`、服用終了の件の `reconfirmed`、服用終了から服用中への訂正、取り消した件の後の版、版1が `discontinued`。

### 4.6 照会と書き込みの順

- 書き込みは、1つのトランザクションで `background_entry` → 件の版 → 台帳 の順に INSERT する。どの操作もこの順なので、一意の索引の待ちが逆順にならない（`lock_timeout` 5秒は作業の単位の既定）。
- 台帳の先頭は `ORDER BY state_version DESC LIMIT 1` で読む。読んだ先頭の次の番号で INSERT し、その間に別の書き込みが入れば一意制約の違反になる（6節）。
- 読む口（7.1・7.2）は、区分ごとの台帳の先頭と有効な件の今の版を**1つの SQL 文**（CTE でつないだ1つの照会）で読む。作業の単位の既定は READ COMMITTED で、文ごとに見える時点が変わるので、2つの文に分けると、間にコミットされた別の端末の作成・取り消しで台帳と件の数が食い違って見え、正しいデータで 500 になる（PR #403 のコードのレビュー R1）。1つの文は1つの時点を見るので、この食い違いは起きない。相手の印（7.1 の `linkedPatients`）の読み取りも、相手ごとに同じ形の1つの文で読む。

## 5. API の共通の決まり

`patients.md` 5節の共通の決まり（認証、判定の順、`PatientId` の形、見えない患者の 404 の固定の本文、ProblemDetails、知らない項目の 400、応答とログに入力の値を写さない、偽造リクエスト対策、監査のコミットの後にだけ返す）をすべて当てる。加えて次を決める。

### 5.1 患者と対象の照らし（REQ-205 の8、REQ-206 の8、NFR-027 の3）

- 書き込みの本文はすべて `patientId` を持つ。パスの患者と違えば 409 `patient-mismatch`（何も書かない。CareSupport の `patient-mismatch` と同じ符号）。
- 件の ID を指す要求（読む・書く）で、件がない、件がパスの患者のものでない、件が見える範囲の外の区分（5.4節）、件の区分がパスの種類（`allergies` か `medical-background`）と合わない：どれも**同じ 404**（`NotFoundResults.NotFound()` の固定の本文）。中身を返さず、パスの患者の閲覧として監査ログに残さない。
- `expectedVersionId` がその件の版の行でない、`expectedStateEventId` がパスの患者・その区分の台帳の行でない：同じ 404。
- 判定の順：認証（401）→ 操作の権限（403。5.4節）→ ID の形（400）→ 患者（404）→ 件・版・台帳の行（404）→ 入力（400。作成・「なし」の本文の分類が値の一覧にないときもここ）→ 作成・「なし」の本文の分類が職種の範囲の外（403。5.4節。入力がすべて正しいときだけここに来る）→ `patient-mismatch`（409）→ 二重送信の判定（200）→ 版の照らし（409 `version-conflict`）→ 状態による可否（409）→ 書き込み。

### 5.2 版を進める操作と、照らす版（決める事項1）

| 操作 | 照らす版（要求に含める） | 進める版 | 台帳の出来事 |
| --- | --- | --- | --- |
| 件の作成（アレルギー・既往・他院の薬） | なし（`requestId` で二重送信を止める） | 区分の状態の版 | `entry_created` |
| 件の訂正 | 件の版 | 件の版 | なし |
| 件の取り消し（服用中・有効な件） | 件の版 | 件の版と区分の状態の版 | `entry_retracted` |
| 服用終了の件の取り消し（他院の薬） | 件の版 | 件の版と区分の状態の版 | `discontinued_entry_retracted` |
| 服用終了（他院の薬） | 件の版 | 件の版と区分の状態の版 | `entry_discontinued` |
| 件の「変わりない」（既往・他院の薬） | 件の版 | 件の版 | なし |
| 「なし（確認済み）」の記録 | 区分の状態の版 | 区分の状態の版 | `none_confirmed` |
| 「なし（確認済み）」への「変わりない」（既往・他院の薬） | 区分の状態の版 | 区分の状態の版 | `none_reconfirmed` |

- 件の訂正と件の「変わりない」は区分の状態の版を進めない（区分の状態も、有効な件の集まりも変えないため）。
- 件の「変わりない」が件の版を進めるのは、古い画面からの訂正・服用終了を止めるため（「変わりない」の後に、それを見ていない画面から内容を変えさせない）と、「変わりない」と訂正が同時に起きたときに片方だけを通すため。
- 取り消し・服用終了は件の版で照らす。区分の状態の版は照らさない（ほかの件の作成で区分の版が進んでいても、対象の件の内容を見て判断したことに変わりはないため）。台帳の番号の衝突はサーバーが読み直してやり直す（6節の共通の手順）。
- 「なし（確認済み）」が区分の状態の版で照らすので、看護師が件を足した後に医師が古い画面から「なし」を記録すると、版が進んでいて 409 になる（HZ-403）。版が今のままでも有効な件があれば 409 `background-entries-exist`（REQ-205 の2）。同時に届けば台帳の一意制約で片方だけが通る（DB での守り）。

### 5.3 まとめの規則（REQ-205 の9・13）

サーバーの1か所（`AllergySummaryRule`。純粋な関数）で、**見える範囲の分類だけ**から決める。

| 条件（見える分類の状態） | `overall` | 添えるもの |
| --- | --- | --- |
| どれかが「あり」 | `present` | `presentCategories`。未確認の分類があれば `unconfirmedCategories` |
| 「あり」がなく、どれかが「未確認」 | `unconfirmed` | `unconfirmedCategories` |
| すべて「なし（確認済み）」で、見えない分類がない | `none_confirmed` | `oldestConfirmedOn`（3分類の確認日の最も古い日） |
| すべて「なし（確認済み）」で、見えない分類がある | `none_confirmed_in_visible_scope` | `oldestConfirmedOn`、`hiddenCategories`。画面は患者全体の「なし（確認済み）」と表示しない（REQ-205 の13） |

- 分類の並びは常に 薬・食物・その他 の順。確認日は医療機関の地域の日付（M2 は `Asia/Tokyo`。`patients.md` 10節）。
- 既往歴・他院の処方薬はまとめない（帯に出さない。REQ-206 の9）。区分ごとの状態だけを返す。

### 5.4 操作の権限（REQ-205 の6・13、REQ-206 の11）

`PermissionTable` の行は変えない（`allergy.record`：医師○・看護師○・管理栄養士×・医事職員閲・管理者×、`allergy.record.food`：医師○・看護師○・管理栄養士○・医事職員×・管理者×）。

| 口 | エンドポイントの権限 | 中での確かめ |
| --- | --- | --- |
| アレルギーを読む（7.1・7.3） | `allergy.record.view` か `allergy.record.food.view` の**どちらか** | 見える範囲：`allergy.record.view` を持てば薬・その他、`allergy.record.food.view` を持てば食物 |
| アレルギーを書く（6.1〜6.4） | `allergy.record` か `allergy.record.food` のどちらか | 作成・「なし」は本文・パスの分類で、訂正・取り消しは件に記録された分類で：薬・その他は `allergy.record`、食物は `allergy.record.food`。作成・「なし」で範囲の外なら 403（拒否を記録する）。件を指す操作で範囲の外なら 404（5.1節。拒否も記録する） |
| 既往歴・他院の処方薬を読む（7.2・7.3） | `allergy.record.view` | なし（管理栄養士はここで 403） |
| 既往歴・他院の処方薬を書く（6.1〜6.6） | `allergy.record` | なし（医事職員・管理栄養士はここで 403） |

- 「どちらか」の権限は、Access に `RequireAnyOperation(params Operation[])`（`RequireOperation` と同じく、拒んだことを記録する）を足して当てる。表の行は足さない。見える範囲は `IStaffDirectory.CanStaffPerformAsync(いまの職員, 操作)` で求める（`care-followup.md` 6.8節で足した口。「△」の欄の設定も読む）。
- 件を指す操作で範囲の外のときに 403 でなく 404 にするのは、範囲の外の件があることを応答から推し量らせないため（REQ-205 の13、PR #402 のセキュリティのレビュー。決める事項2）。拒否は監査ログ（`authorization.denied`、対象は件。患者IDは入れない＝返した・書いたデータがない）に残す。応答は存在しない件と1バイトも違わない。
- 作成と「なし」の記録で範囲の外を 403 にするのは、要求の分類は要求した職員が自分で書いたもので、件や状態の有無を明かさないため（`appointments.md` の管理栄養士の 403 と同じ考え）。

## 6. 書き込みの API

パスは `/api/patients/{patientId}/…`。すべて POST。成功の応答（201・200）は**件・版の ID、版の番号、種類、状態、時刻、職員（ID と表示名）だけ**で、原因・症状・病名・薬名・理由・出どころを返さない（`patients.md` 5節の決まり。書いた職員は内容を知っており、今の内容は画面が読む口で読み直す。読み直しは閲覧として記録される）。409 の本文も同じ範囲（下の「409 の本文」）。

**共通の手順**（1つの作業の単位）：5.1節の判定 → 書き込み（4.6節の順）→ 監査（9節）を積む → コミット → 応答。

- 台帳の一意制約の違反で、要求が状態の版を照らさない操作（作成、取り消し、服用終了）のときは、トランザクションを取り消し（EF Core の変更の追跡も捨てる。lessons）、新しいトランザクションで最初から2回までやり直す。3回とも違反なら 503 `temporarily-unavailable`。
- 件の版の一意制約の違反は、やり直さず 409 `version-conflict`（同じ件を同時に変えた。読み直した今の版で返す）。
- 状態の版を照らす操作（「なし」とその「変わりない」）の台帳の違反は、やり直さず 409 `version-conflict`。

**409 の本文**：`version-conflict` は、件なら今の版の `versionId`・`version`・`changeKind`・`status`・`recordedAt`・`recordedBy`、区分なら台帳の先頭の `stateEventId`・`stateVersion`・`eventKind`・`recordedAt`・`recordedBy`。内容・状態の文字（あり・なし）は返さない。閲覧の記録（`OpenAsync`）を通らずに患者について分かることは、`version-conflict`（その件・区分が変わったこと）と `background-entries-exist`（その分類に有効な件があること）と `background-entry-retracted`・`background-entry-discontinued`（その件の状態）だけで、どれも要求した職員が書ける（＝見られる）区分のことに限る（範囲の外は 5.4節で 403・404 が先）。lessons の「ついでに今の状態を返す応答も数える」に当てて、この一覧の外に患者情報を返す書き込みの応答はない。画面は `recordedBy.staffId` を自分と比べて「ほかの職員が先に記録しました」と「別の画面で先に記録しています」を出し分け、入力を残したまま読む口で読み直す（REQ-205 の8）。

### 6.1 件の作成

- アレルギー `POST /api/patients/{patientId}/allergies/entries`

```json
{ "requestId": "…（入力の画面を開くたびに作る uuid）", "patientId": "…", "category": "drug", "cause": "架空薬A", "symptom": "全身の発疹" }
```

- 既往 `POST /api/patients/{patientId}/medical-background/medical-history/entries`：`{ requestId, patientId, conditionName, period?, note?, source }`
- 他院の薬 `POST /api/patients/{patientId}/medical-background/outside-medications/entries`：`{ requestId, patientId, drugName, dosage?, prescriber: { "kind": "institution", "name": "架空医院" } | { "kind": "otc_supplement" }, source }`
- `category` は `drug`・`food`・`other`（DB の区分 `allergy_drug` などに写す）。コードの欄（`causeCode`・`code`）は M3 まで本文に置かない（置けば知らない項目で 400）。
- 二重送信（決める事項：HZ-403 の残りの「件の作成の二重送信」）：同じ `requestId` の件があり、同じ職員・同じ患者・同じ中身なら 200 で既存の件を返す（足さない、監査も足さない）。「同じ中身」は、その件の**版1（作成の版）**と比べる。今の版とは比べない（`commit-outcome-unknown` の後に送り直すまでの間に別の職員がその件を訂正・取り消しても、正しい送り直しを 409 にして画面に `requestId` を作り直させ、同じ件を2件にしないため。PR #403 のコードのレビュー R2）。200 の応答は版1の項目ではなく、今の版の ID・版の番号・状態を返す（画面は R3 で読み直す）。違えば 409 `request-id-reused`（本文は件の ID を含めない。`patients.md` 5.1節と同じ考え）。同じ `requestId` が同時に2つ届いたときは、`background_entry` の一意制約の違反を読み替えて、先の件を 200 で返す。
- 応答 201：`{ entryId, versionId, version: 1, changeKind: "created", status: "active", recordedAt, recordedBy, stateEventId, stateVersion }`。

### 6.2 件の訂正

`POST /api/patients/{patientId}/allergies/entries/{entryId}/versions`、`POST /api/patients/{patientId}/medical-background/entries/{entryId}/versions`

- 本文は訂正の後の**すべての項目**（`patients.md` 5.5節と同じく部分の更新にしない）と、`patientId`、`expectedVersionId`、区分（アレルギーは `category`、既往・他院の薬は `section`：`medical_history`・`outside_medication`）。
- 区分が件の区分と違えば 409 `background-section-immutable`（何も書かない。REQ-205 の4・REQ-206 の3。画面は「分類は変えられません。取り消して正しい分類で記録し直してください」）。範囲の確かめは件の区分で行う（5.4節）ので、管理栄養士が食物の件に `category: "drug"` を送っても、範囲は通って区分の違いで拒まれる。
- 取り消した件は 409 `background-entry-retracted`。服用終了の件の訂正は許す（状態は服用終了のまま）。
- 何も変わらない：`expectedVersionId` が今の版なら 200 で今の版を返し、版を足さない。
- 二重送信：`expectedVersionId` が今の版でなく、今の版が「`expectedVersionId` の次の版で、同じ職員が同じ中身で書いた `corrected`」なら 200 で今の版を返す。それ以外は 409 `version-conflict`。

### 6.3 件の取り消し

`POST …/allergies/entries/{entryId}/retraction`、`POST …/medical-background/entries/{entryId}/retraction`：`{ patientId, expectedVersionId, reason }`

- 理由は必須（1〜500文字。改行を許す）。
- 取り消しの版（内容は前の版から写す）と、台帳の行（有効な件なら `entry_retracted`、服用終了の件なら `discontinued_entry_retracted`）を足す。
- 既に取り消した件：同じ職員が `expectedVersionId` の次の版として取り消していれば 200（二重送信）、それ以外は 409 `background-entry-retracted`。

### 6.4 「なし（確認済み）」の記録

`POST …/allergies/categories/{category}/none-confirmations`、`POST …/medical-background/sections/{section}/none-confirmations`（`section` は `medical-history`・`outside-medications`）：`{ patientId, expectedStateEventId, source }`

- `expectedStateEventId` は、画面が読んだ区分の `stateEventId`（台帳に行がなければ `null`）。今の先頭と違えば 409 `version-conflict`。
- 有効な件があれば 409 `background-entries-exist`（REQ-205 の2。画面は「この分類にはアレルギーの記録があるので『なし』にできません」）。他院の薬では服用中の件だけを数える。服用終了の件があっても記録できる（REQ-206 の5）。
- 二重送信：先頭が「`expectedStateEventId` の次の行で、同じ職員が同じ出どころで書いた `none_confirmed`」なら 200。
- 既に効力のある「なし」があっても（先頭が `none_confirmed`・`none_reconfirmed` で、`expectedStateEventId` が先頭）、新しい `none_confirmed` を記録できる（出どころを改めて確かめた。確認日が新しくなる）。

### 6.5 「変わりない」の記録（既往・他院の薬だけ。REQ-206 の7）

- 件 `POST …/medical-background/entries/{entryId}/reconfirmation`：`{ patientId, expectedVersionId }`。`reconfirmed` の版（内容を写す）を足す。取り消した件は 409 `background-entry-retracted`、服用終了の件は 409 `background-entry-discontinued`（何も書かない。HZ-406）。
- 「なし（確認済み）」 `POST …/medical-background/sections/{section}/none-reconfirmations`：`{ patientId, expectedStateEventId }`。先頭が `none_confirmed`・`none_reconfirmed` でなければ（効力を失った・まだない）409 `none-confirmation-not-effective`。先頭と違えば 409 `version-conflict`（判定の順は版が先。5.1節）。
- アレルギーには「変わりない」の口を作らない（REQ-205 の8）。
- 二重送信：6.2・6.4 と同じ形で 200。

### 6.6 服用終了（他院の薬だけ。REQ-206 の6）

`POST …/medical-background/entries/{entryId}/discontinuation`：`{ patientId, expectedVersionId, endedPeriod? }`

- 服用中の件だけ。服用終了の件は 409 `background-entry-discontinued`、取り消した件は 409 `background-entry-retracted`、既往の件は 404（パスの種類は合うが、区分にこの操作がない。5.1節の「区分がパスの種類と合わない」と同じ扱い）。
- `discontinued` の版と台帳の `entry_discontinued` を足す。最後の服用中の件なら件数が0になり、区分は「未確認」に戻る（REQ-206 の5。自動で「なし」にしない）。
- 二重送信：6.3と同じ形。

### 6.7 問題の種類（`type`）

| `type` | 状態 | 場面 |
| --- | --- | --- |
| `urn:zero:problem:version-conflict`（既存） | 409 | 5.2節の照らしで版が古い。同時の書き込み |
| `urn:zero:problem:request-id-reused`（既存） | 409 | 6.1 |
| `urn:zero:problem:patient-mismatch`（既存の符号） | 409 | 5.1 |
| `urn:zero:problem:background-section-immutable` | 409 | 6.2 |
| `urn:zero:problem:background-entry-retracted` | 409 | 6.2・6.3・6.5・6.6 |
| `urn:zero:problem:background-entry-discontinued` | 409 | 6.5・6.6 |
| `urn:zero:problem:background-entries-exist` | 409 | 6.4 |
| `urn:zero:problem:none-confirmation-not-effective` | 409 | 6.5 |
| `urn:zero:problem:access-reason-required`（既存） | 403 | 7節の読む口の `OpenAsync` |
| 既存（`temporarily-unavailable`・`commit-outcome-unknown`・`internal-error`） | 503・500 | `audit-integrity-chain.md` 12.5節 |

`commit-outcome-unknown` を受けた画面は、同じ要求をそのまま送り直してよい（どの操作も上の二重送信の判定で 200 になる）。

## 7. 読む API

読む口はすべて、患者情報を読む前に `IPatientAccessAudit.OpenAsync(患者, 受付が今日あるか, accessReason, 対象)` を呼ぶ（`patients.md` 5.4節と同じ。受付の有無は `IPatientVisitInfo`）。`accessReason` は、画面が患者を開いたときに選んだ理由をそのまま渡す（`Workspace` の読み直しと同じ）。理由が要る設定で理由がなければ 403 `access-reason-required` で何も返さない。

### 7.1 アレルギー（帯と欄） `GET /api/patients/{patientId}/allergies?accessReason=&include=history`

自動の読み直し用に、同じ応答の `GET /api/patients/{patientId}/allergies/refresh?accessReason=` を置く（8節。セッションの無操作の時刻を進めない `DoesNotExtendSessionMetadata` を付ける。`include` は受け取らない）。

**読み直しの口は、人が開いた患者についてだけ受け付ける**（PR #403 のセキュリティのレビューの必須1。選んだのは (a)）：

- 人の口（7.1・7.2 の `refresh` でない方）の応答に `openToken` を入れる。中身は「医療機関・セッション・職員・患者・口の種類（`allergies` か `medical-background`）・発行の時刻」で、ASP.NET Core の Data Protection（目的の文字列 `Zero.Patients.BackgroundOpenToken.v1`）で暗号化と改ざん検知をした不透明な文字列。患者情報（氏名など）は入れない。DB に何も足さない。
- `refresh` の口は、要求の見出し `X-Zero-Open-Token` にこの値を求める（URL に入れない。アクセスのログや履歴に残さないため）。サーバーは、復号できること、医療機関・セッション・職員が今のものと同じこと、患者がパスの患者と同じこと、口の種類が同じことをすべて確かめる。どれかが違う・見出しがない・発行からセッションの最長の寿命（ADR-0005 の値。印に別の長さを持たせない）を超えた、のときは 403 `refresh-not-opened` で中身を返さず、`OpenAsync` を呼ばず（閲覧として残さない）、拒否を `authorization.denied`（理由の符号 `refresh_without_open`）に記録する。パスの患者の値は `Target`（`patient`、パスの値）にだけ入れ、`AuditEvent.Patient` は空にする（判定は患者の照らしの前なので、存在しない患者の値もありうる。9節の「患者IDは読んだ行から取る」と5.4節の「拒否に患者IDは入れない」に合わせ、既存の `AppointmentEndpoints.DenyAsync` にならう）。判定は操作の権限（5.4節）の後、患者の照らしの前に置く（患者があるかどうかを答え分けない）。
- 印はセッションに結ぶので、ログアウト・失効の後の新しいセッションでは使えない。ロックを解いた後は R1 として人の口で開き直すので、新しい印を受け取る。
- 結果として、`*_refresh` の閲覧の記録は、必ず「同じセッションで同じ職員が人の口でその患者を開いた（その記録が `patient_allergies`・`patient_medical_background` で残っている）」後にだけ残る。画面の外から開いていない患者を `refresh` で読む道はない。
- `refresh` の応答には `openToken` を入れない（`null`）。印を延ばす道を作らないため（開き直せば新しい印を受け取る）。

セッションの ID は、Kernel の `ICurrentUser` に読み取りだけの `SessionId` を足して受け取る（Access が実装する。12節）。

```json
{
  "patientId": "…",
  "readAt": "2026-12-07T01:00:00Z",
  "visibleCategories": ["drug", "food", "other"],
  "hiddenCategories": [],
  "summary": {
    "overall": "present",
    "presentCategories": ["drug"],
    "unconfirmedCategories": ["food", "other"],
    "noneConfirmedCategories": [],
    "oldestConfirmedOn": null
  },
  "categories": [
    {
      "category": "drug",
      "status": "present",
      "stateEventId": "…",
      "stateVersion": 2,
      "noneConfirmation": null,
      "entries": [
        { "entryId": "…", "versionId": "…", "version": 1, "cause": "架空薬A", "symptom": "全身の発疹",
          "createdAt": "…", "createdBy": { "staffId": "…", "displayName": "架空 看護一" },
          "recordedAt": "…", "recordedBy": { "staffId": "…", "displayName": "架空 看護一" } }
      ]
    },
    { "category": "food", "status": "unconfirmed", "stateEventId": null, "stateVersion": 0, "noneConfirmation": null, "entries": [] },
    { "category": "other", "status": "unconfirmed", "stateEventId": null, "stateVersion": 0, "noneConfirmation": null, "entries": [] }
  ],
  "linkedPatients": [
    { "patientId": "…", "patientNumber": "5671", "allergyInVisibleScope": "present" }
  ],
  "history": null,
  "openToken": "…（人の口の応答だけ。refresh では null）"
}
```

- `categories` は見える分類だけ。見えない分類は `hiddenCategories` に名前だけを出し、状態・件・件数・版を含めない（REQ-205 の13）。`hiddenCategories` は職種だけで決まり、データでは変わらない。
- `noneConfirmation`（「なし（確認済み）」が効力を持つとき）：`{ stateEventId, confirmedAt, confirmedOn, confirmedBy, source }`。
- `entries` は有効な件の今の版。古い順（作成の順）。
- `linkedPatients`（REQ-205 の7、REQ-209 の4）：有効な同一人物の疑いの印の相手ごとに1つ。`allergyInVisibleScope` は3つの値のどれか：`present`（相手の**見える範囲の分類**のどれかに有効な件がある）、`not_present`（見える範囲に有効な件がない。相手の「未確認」と「なし」を区別しない）、`unreadable`（相手の台帳と件の数が食い違い、相手の状態を決められない）。真偽にしないのは、「読めなかった」を `false`（＝出さない）と取り違えさせないため。相手の「未確認」「なし」、件の中身、件数は返さない。相手ごとに監査ログに残す（9節。`unreadable` でも相手の行を読んだので残す）。
- **相手の印の読み取りの失敗**（13.12 の問い3への答え）：相手の台帳と件の数の食い違いは、その相手の要素だけを `unreadable` にして、自分の状態と他の相手は返す（応答全体を失敗させない）。相手のデータの食い違いで、こちらの患者の帯がずっと「読み込めなかった」になり、帯を当てにされなくなることを避けるため。食い違いはログに相関IDと操作の種類だけで残す（自分の食い違いの 500 と同じ扱い）。DB の誤り・監査に書けないなど、相手を読む途中で要求そのものが続けられない失敗は、自分の分も含めて応答全体が失敗する（1つのトランザクションのため。503・500）。このとき画面は自分の表示を「読み込めなかった」にし、患者の詳細（`patients.md` 5.4節）の `identityLinks` の相手ごとに「相手（患者ID ○○）のアレルギーを読み込めなかった」と出す（REQ-205 の7。13.3）。
- `include=history`：見える分類の、件の版（取り消しを含む全版、内容と理由つき）と台帳の行（効力を失った「なし」を含む）を新しい順に並べた `history` 配列。各要素は `kind`（`entry_version`・`state_event`）と、その行の項目。履歴の行数は患者1人あたり多くないので区切らない（200行を超えたら見直す）。
- 自分の（パスの患者の）台帳の件数と、件の版の表から数えた有効な件の数が食い違えば、500 `internal-error`（ログには操作の種類と相関IDだけ）。読み方は 4.6節（1つの文で読むので、同時の書き込みでは食い違わない）。
- **日付**：画面が日付だけで出す値（確認日）は、サーバーが医療機関の地域の日付（M2 は `Asia/Tokyo`。5.3節）にした `…On` で返す（`confirmedOn`）。画面は `…At` を端末の時間帯で日付にしない。日時で出す値（「記録 2026/12/01 10:05」など）は、画面が `…At` を `Asia/Tokyo` で書式にする（端末の時間帯の設定を使わない。`patients.md` 10節の M2 の決まり）。

### 7.2 既往歴・他院の処方薬 `GET /api/patients/{patientId}/medical-background?accessReason=&include=history`

自動の読み直し用に `GET /api/patients/{patientId}/medical-background/refresh?accessReason=` を置く（7.1と同じ扱い。`openToken` も 7.1 と同じで、口の種類は `medical-background`。アレルギーの印ではこの口を読めない）。

```json
{
  "patientId": "…",
  "readAt": "…",
  "medicalHistory": {
    "status": "present",
    "stateEventId": "…", "stateVersion": 3,
    "noneConfirmation": null,
    "entries": [
      { "entryId": "…", "versionId": "…", "version": 2, "conditionName": "架空病A", "period": "2015年頃", "note": null,
        "source": "self_report", "createdAt": "…", "createdBy": { … }, "recordedAt": "…", "recordedBy": { … }, "lastCheckedAt": "…", "lastCheckedOn": "2026-12-01" }
    ]
  },
  "outsideMedications": {
    "status": "unconfirmed",
    "stateEventId": "…", "stateVersion": 2,
    "noneConfirmation": null,
    "activeEntries": [],
    "discontinuedEntries": [
      { "entryId": "…", "versionId": "…", "version": 2, "drugName": "架空薬B", "dosage": "1日1回", "prescriber": { "kind": "institution", "name": "架空医院" },
        "source": "medication_notebook", "endedPeriod": "2026年11月", "discontinuedAt": "…", "discontinuedOn": "2026-12-01", "discontinuedBy": { … }, "recordedAt": "…", "recordedBy": { … } }
    ]
  },
  "history": null,
  "openToken": "…（人の口の応答だけ。refresh では null）"
}
```

- `status`：既往は `present`・`none_confirmed`・`unconfirmed`、他院の薬は `active_present`・`none_confirmed`・`unconfirmed`。服用終了の件だけのときは `unconfirmed` で、`discontinuedEntries` に件が並ぶ（REQ-206 の5。画面は服用中の欄を空で出さない）。
- `lastCheckedAt`（件ごと。REQ-206 の7）：`created`・`corrected`・`reconfirmed` の版の最も新しい時刻。服用終了の件には出さない。`lastCheckedOn` はその医療機関の地域の日付。
- `noneConfirmation`：`{ stateEventId, confirmedAt, confirmedOn, confirmedBy, source, lastCheckedAt, lastCheckedOn }`（`lastCheckedAt` は台帳の先頭の時刻）。
- **日付**（13.12 の問い1への答え）：7.1 と同じ決まり。「確認日」「最終確認」「服用終了の記録日」は `confirmedOn`・`lastCheckedOn`・`discontinuedOn`（サーバーが医療機関の地域の日付にしたもの）で出し、画面は `…At` から日付を作らない。00:30（日本時間）に記録した確認が、端末の時間帯の設定によって前の日に見え、古い記録を新しく（または新しい記録を古く）見せることを防ぐ（HZ-406）。
- `include=history`：7.1と同じ形。

### 7.3 件の内容と履歴 `GET /api/patients/{patientId}/allergies/entries/{entryId}?accessReason=`、`GET /api/patients/{patientId}/medical-background/entries/{entryId}?accessReason=`

- 件の区分、作成の職員・日時、今の版、全版（新しい順。内容・理由・職員・時刻）。
- 5.1節のとおり、件がパスの患者のものでない・見える範囲の外・パスの種類と合わないときは 404（決める事項2）。`OpenAsync` は件を確かめた**後**に、件の患者で呼ぶ（パスの患者の閲覧として残さないため。範囲の外・他の患者の件のときは呼ばない）。

## 8. 開いたままの画面の読み直し（HZ-408。決める事項3）

### 8.1 契機

| 契機 | 使う口 | 理由 |
| --- | --- | --- |
| R1 患者を開いたとき（ロックを解いた後の開き直しを含む） | 7.1（と、既往・他院の薬の欄を出す画面なら 7.2） | 開いた時点の状態を出す |
| R2 開いている患者の中で画面を切り替えたとき（基本情報・アレルギーの欄・診察画面など） | 同上 | 処方・診察の画面に移った時点で最新にする。M3 の処方の画面も帯を読み直す |
| R3 自分のアレルギー・既往・他院の薬の書き込みの応答（2xx・409）を受けたとき | 同上 | 書いた結果と、409 で他の職員の書き込みを見せる（REQ-205 の8） |
| R4 画面が見えている間、60秒ごと | 7.1 の `refresh`（既往・他院の薬の欄が見えていれば 7.2 の `refresh`） | 別の端末での書き込みを、見ている間に拾う |
| R5 ブラウザのタブが見えるようになった・窓が前面に戻ったとき（前の読みから15秒以上たっていれば） | 同上 `refresh` | 隠れている間はタイマーが止まる・間引かれるため、戻った時点で読み直す |

- R4・R5 は、タブが隠れている間・セッションがロック中の間は送らない（ロック中は業務の口が拒むので、送っても読めない）。R4・R5 の口はセッションの無操作の時刻を進めない（自動ロックを読み直しで止めない）。
- R4・R5 は、その患者の開いた回で最後に受けた人の口（R1・R2・R3）の応答の `openToken` を見出しに付ける（7.1節）。403 `refresh-not-opened` を受けたら、R2 と同じく人の口で読み直す（画面の誤りか、セッションが替わったため）。
- **要求の時間切れ**（13.12 の問い2、PR #403 の臨床安全のレビューの必須1）：R1〜R5 の読む要求は、送ってから **20秒**で応答がなければ画面が取り消し（`AbortController`）、失敗の応答と同じに扱う。読み直しの間隔（60秒）より短くし、同じ口の要求を重ねて送らない（前の要求が終わる・時間切れになるまで次の R4 を送らない）。20秒は仮の値で、`Workspace` の定数に置く。
- 読み直しが失敗したら（4xx・5xx・通信の失敗・時間切れ）、前の内容を出し続けず「読み込めなかった（記録がないのではない）」に替える（REQ-205 の10。前の内容が正しいかは分からないため）。
- 読み直した結果が前と違えば（まとめ・区分の版・件の版のどれかが変わった）、帯の近くに「アレルギーの記録が変わりました（HH:MM）」を一定の間出す（UI-3-6 と同じ考え。見た目は 13節）。
- **いつ読んだか**：帯のアレルギーの表示に、最後に読めた時刻（画面が応答を受けた時刻。サーバーと端末の時計のずれで誤らないよう、端末の時計で測る）を「HH:MM 時点」で添える。最後に読めてから3分を超えたとき（時間切れがあるので、要求が返らないまま3分になることはない。残るのは、端末の休止・タイマーの間引きで要求そのものが送られなかった場合）は、**前の内容（まとめの文）を出さず**、失敗と同じ誤りの見た目で「読み直せていません（最後に読めたのは HH:MM）」と［読み直す］を出し、同時に読み直しを送る。節K1・K2（画面C・診察画面。畳んだ1行を含む）も同じで、分類の行・件・「なし（確認済み）」・操作を出さず、節全体を「読み直せていません（最後に読めたのは HH:MM）」と［読み直す］に替える（13.9。帯と同じ応答を読むので、最後に読めた時刻は口ごとに1つ）（13.12 の問い2への答え。3分の後も古い「なし（確認済み）」を注意の見た目つきで出し続けると、別の端末で足された件に気づかないため。失敗のときと規則を1つにする）。3分を超えたかは、R4 のタイマーだけでなく、タブが見えるようになったとき・窓が前面に戻ったとき・端末の休止から戻ったときにも端末の時計で確かめる（タイマーが止まっていた間の分を見落とさない）。
- 処方の確定の前の読み直しと、変わっていたときの知らせは、M3 の処方の設計メモで決める（HZ-408 の「まだ確かめていないこと」のとおり）。

### 8.2 間隔と監査ログの量

- 読み直しも閲覧なので、1回ごとに監査ログに1件（と相手の印の数）残る（9節）。60秒ごとだと、患者を開いた1つのタブで1時間に60件。端末10台が9時間開き続けても1日5,400件ほどで、監査の連鎖の書き込み（1件の間だけのロック）の負荷として小さい。
- 自動の読み直しは監査ログの対象の種類（9節の `patient_allergies_refresh` など）で、人が開いた閲覧と見分けられる。ただし、監査の検索・出力・抽出（`after_hours`・`bulk_view`・患者ごとの閲覧）では、`*_refresh` も**人の閲覧と同じに数え、除く条件を作らない**。読み直しの口は人が開いた患者についてだけ受け付ける（7.1節の `openToken`）ので、`*_refresh` は必ず同じセッションの人の閲覧の後に続く。見やすくするために、同じセッション・同じ患者の人の閲覧に続く読み直しを1行に畳んで見せるのはよい（畳む形は監査の画面の設計で決める。`after_hours` の抽出の見せ方とあわせ、セキュリティのレビューの推奨3）。`bulk_view` の抽出は別々の患者の数で数えるので、同じ患者の読み直しで増えない。
- 60秒は仮の値で、`Workspace` の定数に置く。医療機関の設定にはしない（短くする理由が出たら、監査の量と合わせて見直す）。残りの危険：間隔の間（最大60秒と、R5 の15秒）は古い表示が残る（対策の限界）。

## 9. 監査ログ（REQ-205 の11、REQ-206 の10、NFR-016）

**閲覧**：`IPatientAccessAudit.OpenAsync` に、読んだものの種類を表す対象（`AuditTarget`）を渡せる引数を足す（Audit の公開の口の変更。既存の呼び出しは対象なしのまま）。記録は既存の `patient.viewed`・`patient.viewed_without_appointment` の1件で、対象の種類で何を読んだかが分かる。

| 対象の種類（`AuditTargetType`。足す） | 対象のID | いつ |
| --- | --- | --- |
| `patient_allergies` | 患者ID | 7.1 |
| `patient_allergies_refresh` | 患者ID | 7.1 の `refresh` |
| `patient_medical_background` | 患者ID | 7.2 |
| `patient_medical_background_refresh` | 患者ID | 7.2 の `refresh` |
| `background_entry` | 件のID | 7.3 |

**書き込みと相手の印**（`AuditAction` に足す。すべて `audit` の連鎖、患者IDは必須）：

| 符号 | 対象 | いつ |
| --- | --- | --- |
| `patient.background_entry_created` | `background_entry` | 6.1 |
| `patient.background_entry_corrected` | `background_entry` | 6.2 |
| `patient.background_entry_retracted` | `background_entry` | 6.3 |
| `patient.background_entry_reconfirmed` | `background_entry` | 6.5（件） |
| `patient.background_entry_discontinued` | `background_entry` | 6.6 |
| `patient.background_none_confirmed` | `background_section_event`（足す） | 6.4 |
| `patient.background_none_reconfirmed` | `background_section_event` | 6.5（なし） |
| `patient.linked_allergy_checked` | `patient`（相手） | 7.1 の `linkedPatients` の相手ごと（患者IDは相手） |

- 患者IDは、書いた行・読んだ行の `patient_id` から取る。パスや本文の値を写さない（`audit-integrity-chain.md` 12.4節の申し送り）。
- 監査ログには種類・患者ID・対象のIDだけ。原因・症状・病名・薬名・理由・出どころ・区分は入れない（REQ-704 の2。区分は対象の行から辿れる）。
- 相手の印のための読み取りは、相手について `OpenAsync` を呼ばない（理由を選ばせない）。返すのは「見える範囲にアレルギーの件があるか」の1つの値（`present`・`not_present`・`unreadable`）だけで、相手の患者番号は既に詳細（`patients.md` 5.4節）の印に出ているため。
- 失敗（400）、二重送信の 200、409 は記録しない。拒否（403、範囲の外の件の 404、`refresh` の印の拒否 403 `refresh-not-opened`）は `authorization.denied`。`refresh-not-opened` の拒否では、パスの患者を `Target` にだけ入れ、`AuditEvent.Patient` は空にする（7.1節。パスの値を患者IDとして写さない）。

## 10. どう確かめるか

試験の名前と `[Trait("Req", …)]` で、要求のどの条件か・どの危険事象の対策かが分かるようにする。架空の医療機関・患者・職員・薬名（「架空薬A」など）だけを使う。リスクAなので、qa が実装の前に受入テストを書く（`workflow.md`）。下の名前は qa がそのまま使えるように、組み合わせが一意に決まる粒度で決める（決める事項4）。`[Theory]` の試験は、名前と引数の組で1件が決まる。

### 10.1 単体の試験（DBなし）

- `REQ205_9_summary_follows_rule(drug, food, other)`：引数は `present`・`none`・`unconfirmed` の 3×3×3 の27通りすべて（`[Theory]` の27行）。期待値は 5.3節の表から、試験の中に別に書いた表で引く（規則の実装を写さない）。確認日の「最も古い日」も確かめる。
- `REQ205_13_summary_with_hidden_categories_never_reports_whole_none(visible)`：見える分類が食物だけ・薬とその他だけのそれぞれで、見える分類がすべて「なし」なら `none_confirmed_in_visible_scope`。
- 区分の状態の決め方（4.5節の表）：先頭の行の種類と件数の組ごと。
- 帯のまとめ（画面の単体の試験。10.5節の1つ目と同じもの）で、`linkedPatients` に `unreadable` の相手があるとき、自分のまとめの文は出したまま、その相手に「読み込めなかった」が出て、`not_present` の相手には何も出ない。
- `openToken` の確かめ：別の医療機関・別のセッション・別の職員・別の患者・別の口の種類・改ざん・寿命の切れた印で、それぞれ拒むこと（`[Theory]`。API の試験の HZ408_refresh_… と同じ組を、DB なしで速く当てる）。
- 入力の検査：原因・病名・薬名が空・空白だけで 400、使えない文字（U+202E・U+200B・U+FEFF・対になっていないサロゲート・タブ）で 400、理由の改行は通る、上限の長さ＋1で 400、コードの欄を送ると 400、`prescriber.kind = institution` で名前なしは 400。

### 10.2 API の試験（実DB、`tests/Zero.Api.Tests/Patients/Background/`）

**REQ-205・REQ-206 の受入条件ごと**（主なもの。名前の頭は `REQ205_<番号>_`・`REQ206_<番号>_`）：

- 1：記録のない患者で3分類とも `unconfirmed`、`overall` が `unconfirmed`。
- 2：「なし」に出どころ・職員・日時が残る／有効な件がある分類で 409 `background-entries-exist`、何も書かれない。
- 3：分類・原因が空で 400／件を足すと前の「なし」が `history` に残り、状態は `present`。
- 4：訂正・取り消しで版が足され `include=history` に前の内容と理由が出る／理由なしの取り消しは 400／最後の件の取り消しで `unconfirmed` に戻る（`none_confirmed` にならない）／`REQ205_4_correction_changing_category_is_rejected_and_writes_nothing`（409 `background-section-immutable`、版・台帳の行数が変わらない）。
- 6：`REQ205_6_staff_kind_scope_is_enforced(role, operation, category)`（`[Theory]`：職種4 × 操作4（作成・訂正・取り消し・なし）× 分類3 の48行。期待は 5.4節の表から：許す・403・404）。医事職員は書く口すべてで 403。
- 7：相手に薬の件がある医師の応答で `allergyInVisibleScope: "present"`／相手が「未確認」「なし」で `"not_present"`／相手が2人で2つ／管理栄養士は相手の薬の件では `"not_present"`、食物の件で `"present"`／相手ごとに `patient.linked_allergy_checked` が相手の患者IDで1件／`REQ205_7_linked_patient_inconsistency_marks_only_that_partner_unreadable`：相手の台帳の件数を DB で直接ずらすと、その相手だけ `"unreadable"`、自分の `summary`・`categories` と他の相手は正しく返り、応答は 200。
- 8：下の HZ-402・HZ-403 の試験。
- 10：監査に書けないとき 503 で本文に件の中身がない（既存の監査の故障の注入を使う）／台帳の件数を DB で直接ずらした（試験の補助で所有者の権限から）とき 500。
- 11：各書き込みの監査の患者IDが書いた行の患者と一致／閲覧の対象の種類が 9節の表のとおり／監査ログとアプリのログに架空の原因・症状・薬名の文字列が現れない。
- 13：`REQ205_13_dietitian_response_is_unchanged_by_drug_and_other(drug, other)`（`[Theory]` の9行：薬・その他を `present`・`none`・`unconfirmed` にして、管理栄養士の 7.1 の応答が `readAt` を除いて1バイトも変わらない）、`REQ205_13_clerk_response_is_unchanged_by_food(food)`（3行）／範囲の外の件の ID の 7.3 が 404 で、存在しない ID の 404 と本文が同じ／`REQ205_13_out_of_scope_categories_do_not_change_other_reads(role, read)`：既定の 7.1 のほかに、`include=history`・`/refresh`・相手の印（相手の範囲の外の分類を変える）でも、範囲の外の分類を変えて応答が `readAt`・`openToken` を除いて1バイトも変わらない（`read` は3つ。セキュリティのレビューの推奨1）。
- REQ-206 の5〜7：下の HZ-406 の試験。11：管理栄養士の 7.2・7.3・書く口がすべて 403。
- 日付：`REQ205_2_confirmed_on_is_facility_local_date_near_midnight`・`REQ206_7_checked_and_discontinued_dates_are_facility_local_near_midnight`：日本時間 00:30（UTC の前の日 15:30）に記録した「なし」・件の「変わりない」・服用終了で、`confirmedOn`・`lastCheckedOn`・`discontinuedOn` が日本時間の日付になる（試験の時計を固定する）。

**HZ-402（別の患者）**：

- `HZ402_write_with_body_patient_differing_from_path_is_rejected_and_writes_nothing(operation)`：409 `patient-mismatch`。`operation` は 5.2節の表の8操作。
- `HZ402_write_to_other_patients_entry_is_not_found_and_writes_nothing(operation)`：本文の患者とパスが一致（患者A）し、件だけが患者Bのもの。404 で、A・B とも版・台帳の行数が変わらない。`operation` は件を指す5操作（訂正・取り消し・服用終了・件の変わりない、と服用終了の件の取り消し）。
- `HZ402_state_event_id_of_other_patient_is_not_found(operation)`：「なし」とその「変わりない」に患者Bの `stateEventId` を入れて患者Aのパスに送ると 404。
- `HZ402_reading_other_patients_entry_is_not_found_and_not_audited_as_path_patient(kind)`：7.3 にパスA・件Bで 404、中身が返らず、Aの閲覧の監査が増えない（`kind` はアレルギー・既往・他院の薬）。

**HZ-403（版の照らし合わせ。5.2節の表をそのまま組み合わせにする）**：

- `HZ403_stale_version_is_rejected_and_writes_nothing(section, operation, staleBy)`（`[Theory]`）：画面が版を読む → 別の職員が `staleBy` を行う → 読んだ版で `operation` を送る → 409 `version-conflict`、件の版・台帳の行数が `staleBy` の後のまま。組み合わせは「`operation` が照らす版を、`staleBy` が進める」ものすべて：

| `section` | `operation`（照らす版） | `staleBy`（その版を進める操作） | 行数 |
| --- | --- | --- | --- |
| `allergy_drug` | 訂正・取り消し（件の版） | 訂正・取り消し | 4 |
| `allergy_drug` | なし（状態の版） | 作成・取り消し・なし | 3 |
| `medical_history` | 訂正・取り消し・変わりない（件の版） | 訂正・変わりない・取り消し | 9 |
| `medical_history` | なし・なしの変わりない（状態の版） | 作成・取り消し・なし・なしの変わりない | 8 |
| `outside_medication` | 訂正・取り消し・服用終了・変わりない（件の版） | 訂正・変わりない・服用終了・取り消し | 16 |
| `outside_medication` | なし・なしの変わりない（状態の版） | 作成・取り消し・服用終了・服用終了の件の取り消し・なし・なしの変わりない | 12 |

  （計52行。`staleBy` の後では `operation` がそもそも許されない組（取り消した件の訂正など）も、版の照らしが先なので `version-conflict` を期待する。5.1節の判定の順。）
- `HZ403_operation_does_not_advance_state_version(section, operation)`：訂正と件の変わりない（既往・他院の薬）の後で、区分の `stateEventId` が変わらない。
- `HZ403_concurrent_writes_with_same_version_let_only_one_succeed(scenario)`：同じ版を読んだ2つの要求を同時に送り、片方が 2xx、片方が 409 で、DB に片方だけが残る（同時に20回くり返す）。`scenario` は「なし と 件の作成（同じ分類）」「訂正 と 訂正」「服用終了 と 変わりない」「なし と なし（別の職員）」。台帳・件の版の一意制約を外す変異で落ちることを確かめる。
- `HZ403_duplicate_create_with_same_request_id_creates_one_entry`：同じ `requestId` を続けて2回、同時に2回送り、件が1件で、2回目が 200。中身を変えると 409 `request-id-reused`。`HZ403_duplicate_create_after_other_staff_corrected_returns_existing_entry`：1回目の後に別の職員がその件を訂正（・取り消し）してから、同じ `requestId`・同じ中身を送ると 200 で件が増えない（版1と比べる。6.1節）。

**HZ-406（他院の処方薬。clinical-safety の推奨の3つを含む）**：

| 試験の名前 | 確かめること |
| --- | --- |
| `REQ206_7_reconfirm_on_discontinued_entry_is_rejected_and_writes_nothing` | 服用終了の件への「変わりない」が 409 `background-entry-discontinued`、版が増えない（推奨の1つ目） |
| `REQ206_5_discontinuing_last_active_entry_returns_status_to_unconfirmed` | 最後の服用中の件の服用終了で `status` が `unconfirmed`、`none_confirmed` にならない（推奨の2つ目） |
| `REQ206_5_none_confirmation_can_be_recorded_while_discontinued_entries_exist` | 服用終了の件だけのとき「なし」を記録でき、`status` が `none_confirmed`、服用終了の件は `discontinuedEntries` に残る（推奨の3つ目） |
| `REQ206_5_only_discontinued_entries_show_unconfirmed_with_discontinued_list` | 服用終了の件だけのとき `status` が `unconfirmed` で `activeEntries` が空、`discontinuedEntries` に件 |
| `REQ206_6_discontinued_entry_is_listed_apart_with_end_period` | 服用終了の時期が残り、服用中と分かれて返る |
| `REQ206_6_discontinued_entry_cannot_be_discontinued_again` | 409 `background-entry-discontinued` |
| `REQ206_6_discontinued_entry_can_be_retracted_and_rerecorded_as_active` | 誤った服用終了を取り消し（台帳は `discontinued_entry_retracted`、件数は変わらない）、新しい件として記録できる |
| `REQ206_7_reconfirm_on_retracted_entry_is_rejected_and_writes_nothing` | 409 `background-entry-retracted` |
| `REQ206_7_reconfirm_on_lost_effect_none_confirmation_is_rejected_and_writes_nothing` | 「なし」の後に件を足したとき、今の `stateEventId` での「なしの変わりない」が 409 `none-confirmation-not-effective` |
| `REQ206_7_last_checked_date_is_shown_for_each_entry_and_none_confirmation` | 変わりないの後に `lastCheckedAt` が進み、内容は変わらない |
| `REQ206_2_entry_without_source_is_rejected` | 出どころなしの作成が 400 |
| `HZ403_stale_version_is_rejected_and_writes_nothing(outside_medication, …)` | 上の表の28行（古い画面からの服用終了・変わりないの拒み） |

HZ-406 の「確かめている試験」には、上の表の名前を実装の PR で書き入れる（PR #402 の申し送り）。

**自動の読み直しの口（HZ-408 と、監査の抜け道。7.1節の `openToken`）**：

- `HZ408_refresh_without_open_token_is_forbidden_and_recorded(kind)`：人の口で開かずに `refresh` を呼ぶと 403 `refresh-not-opened`、本文に中身がなく、`*_refresh` の閲覧が増えず、`authorization.denied` が1件増え、その記録の `Target` がパスの患者で `Patient` が空である（`kind` は `allergies`・`medical-background`）。
- `HZ408_refresh_with_mismatched_open_token_is_forbidden_and_recorded(kind, mismatch)`：`mismatch` は「別の患者の印」「別の口の種類の印」「同じ職員の別のセッション（ログインし直し）の印」「別の職員の印」「改ざんした印」「寿命の切れた印（時計を進める）」。どれも上と同じ結果。
- `HZ408_refresh_after_open_in_same_session_is_recorded_as_refresh(kind)`：人の口で開いた後の `refresh` が 200 で、閲覧が `*_refresh` の対象の種類で1件。応答に `openToken` がない。
- `HZ408_refresh_does_not_extend_session_idle_time`：`refresh` を無操作の時間より長く呼び続けても、セッションが無操作の時間で失効・ロックする（`DoesNotExtendSessionMetadata` の付け忘れで落ちる。セキュリティのレビューの推奨2）。

**HZ-401・HZ-404・HZ-407 の名前**：HZ-401 は `REQ205_9_summary_follows_rule`・`REQ205_1_…`・`REQ205_13_summary_with_hidden_categories_never_reports_whole_none`・上の REQ-206 の5の3つ、HZ-404 は `REQ205_4_…` と 10.3 の DB の試験、HZ-407 は `REQ205_6_staff_kind_scope_is_enforced`・`REQ205_4_correction_changing_category_is_rejected_and_writes_nothing`・`REQ205_13_…`。

### 10.3 DB の試験

- 目録の試験（`tenant-isolation.md` 7.2節）が新しい表で通る。権限の一覧（`DatabasePrivilegeManifest`）と性格の表（`DatabasePrivilegeRules`、関門のファイル）に 4節の5表を足す。
- `zero_app` で5表の UPDATE・DELETE が権限の誤りになる（HZ-404）。
- 4.2〜4.5節の CHECK・外部キーを、`zero_app` からの直接の INSERT で当てる：4.5節の「prototype で確かめたこと」の各行と、NULL になれる列（`prev_status`・`prev_event_kind`・`active_entries_before`・`source`・`entry_id`）を NULL にした行（lessons の「CHECK と NULL」）。
- NFR-014 の1：5表とも、患者を指す非NULLの列を持ち、同じスキーマの複合の外部キーで `patients.patient` に届く（`patients.md` 9.3節の試験に5表を足す。版の表は `background_entry` を経て届く）。
- 台帳と件の整合：API の試験の終わりに毎回、患者・区分ごとに台帳の先頭の件数と件の版の表の有効な件の数が一致することを確かめる補助を呼ぶ。

### 10.4 分離の試験（`tenant-isolation.md` 7.4節）

`PatientsCases.cs` に、6・7節のすべての口の事例を足す。医療機関Bの患者と件（目印の原因「カクウビーヤク」）を作り、Aの職員から B の患者ID・件のID・`stateEventId` を指すと、存在しないものと同じ 404 で、目印が本文に出ない。相手の印に B の患者は出ない（印は同じ医療機関の中だけ）。

### 10.5 画面の試験と通しの試験

- 帯のまとめの文（`overall` の4つ、`hiddenCategories` あり・なし、読み込めなかった、相手の印あり・相手を読み込めなかった（`unreadable` の相手だけ／応答全体の失敗で `identityLinks` の相手すべて）、読み直せていません）の単体の試験。
- 日付の書式：`HZ406_dates_are_rendered_from_server_local_date_fields`：端末の時間帯を `UTC` にした試験の環境で、`confirmedOn`・`lastCheckedOn`・`discontinuedOn` をそのまま出し、`…At` から日付を作らない（日本時間 00:30 の記録が前の日に見えない）。
- **HZ-408 の通しの試験**（ブラウザの2つの文脈）：`HZ408_banner_updates_on_trigger(trigger)`（`R1`〜`R5` の5行）。文脈1で患者を開き、文脈2で同じ患者に薬の件を足す／取り消す。文脈1の帯が、決めた契機で変わること、変わるまでは「HH:MM 時点」が出ていること。`R4` は時計を進める（Playwright の時計の操作）。
- `HZ408_banner_shows_stale_warning_when_refresh_fails`：自動の読み直しを失敗させると「読み込めなかった」に替わり、前の状態を出さない。
- `HZ408_refresh_that_does_not_return_within_timeout_shows_unreadable`：読み直しの応答を止めた（試験のサーバーが返さない）まま20秒を過ぎると、要求が取り消され「読み込めなかった」に替わり、前のまとめの文を出さない。次の R4 は前の要求が終わるまで送られない。
- `HZ408_banner_hides_summary_when_not_read_for_three_minutes`：要求が送られない（タイマーを止めて時計だけを3分進める・休止から戻ったときを模す）と、まとめの文を出さず「読み直せていません（最後に読めたのは HH:MM）」に替わり、すぐ読み直しが送られる。タブが見えるようになったときにも同じ確かめが走る。
- `HZ408_sections_hide_content_when_not_read_for_three_minutes(section)`：上と同じ条件で、節K1・K2 も分類の行・件・「なし（確認済み）」・操作を出さず「読み直せていません（最後に読めたのは HH:MM）」と［読み直す］に替わり、読み直しが送られる（`section` は `k1_screen_c`・`k2_screen_c`・`k2_visit_screen_expanded`・`k2_visit_screen_collapsed` の4行。13.9）。
- `HZ408_refresh_forbidden_rereads_with_human_endpoint`：`refresh` が 403 `refresh-not-opened` を返したら、人の口で読み直し、新しい `openToken` で次の R4 を送る。

**遅れて届いた応答を捨てる守り**（HZ-006・HZ-007。13.3・13.6 の約束。lessons の「開いた回」のとおり、止める要求の種類ごとに試験でなぞる。PR #403 の臨床安全のレビューの必須2）。どれも、患者A（架空。薬のアレルギー「なし（確認済み）」）を開いて要求を出し、応答を試験の側で止めたまま患者B（架空。薬のアレルギー「あり」）を開き、Bの応答が出てから Aの応答を届ける。Bの帯2・節K1（K2）に A の内容が1瞬も出ず、Bの内容と「HH:MM 時点」が変わらないことを確かめる（撮影を続けて見る試験の補助を使う）。

| 試験の名前 | 遅れて届く応答 |
| --- | --- |
| `HZ007_late_allergy_open_response_of_previous_patient_is_discarded` | Aの R1（7.1）の応答 |
| `HZ007_late_refresh_response_of_previous_patient_is_discarded(trigger, outcome)` | 切り替えの前に出た Aの R4・R5 の `refresh`（7.1・7.2）の応答。`trigger` は `R4`・`R5`、`outcome` は成功・失敗（失敗が届いても Bの表示を「読み込めなかった」にしない） |
| `HZ007_late_reread_after_write_or_conflict_of_previous_patient_is_discarded(cause)` | Aの書き込みの後の R3 と、409 の後の読み直し（`cause` は `write`・`conflict`） |
| `HZ006_response_with_other_patient_id_in_same_open_session_shows_unreadable(read)` | 開いた回は同じ（Bのまま）で、応答の `patientId` が A（試験のサーバーが差し替える）。表示に使わず「読み込めなかった」になる（`read` は 7.1・7.1 の `refresh`・7.2・7.2 の `refresh`） |
| `HZ007_late_response_is_discarded_in_visit_screen_section_k2(case)` | 診察画面の節K2 で、上の4つと同じ（`case` は `open`・`refresh`・`reread_after_write`・`other_patient_id`） |
- HZ-402 の通し（2つのタブで別の患者）は、#309 の形で1本（REQ-205 の8の画面の側：拒まれたときに入力が残り、最新を読み直す）。

### 10.6 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動し、架空の医師・看護師・管理栄養士・医事職員でログインして `curl` で：作成 → 読む → 訂正（分類を変えて 409）→ 取り消し（理由なしで 400）→ 未確認に戻る → なし → 件を足してなしが効力を失う → 古い `stateEventId` のなしが 409。他院の薬で 服用中 → 服用終了 → 未確認 → なし。管理栄養士で薬の件の ID を指して 404、医事職員の書き込みが 403。
- ブラウザで2つの窓から同じ患者を開き、片方で件を足して、もう片方の帯が60秒以内に変わること、タブを切り替えて戻ると変わること。読み直しで自動ロックの時刻が延びないこと（無操作のまま自動ロックが掛かる）。
- 監査ログの検索で、閲覧が対象の種類つきで残り、自動の読み直しが `*_refresh` で見分けられること。`curl` で、開いていない患者の `refresh` を印なし・別の患者の印つきで呼ぶと 403 `refresh-not-opened` で中身がなく、`authorization.denied` が残り、`*_refresh` の閲覧が増えないこと。
- 開発者ツールで回線を止め（オフライン・遅い回線の模擬）、20秒で帯が「読み込めなかった」に替わること。
- アプリのログに、使った架空の原因・症状・病名・薬名が現れないこと。

## 11. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 監査ログに書けない | 書き込みも残らない。読む口は 503・500 で中身を返さない。画面は「読み込めなかった（記録がないのではない）」を出し、患者の画面全体で目立たせる（REQ-205 の10、ADR-0012） |
| 台帳と件の数が食い違う | 読む口が 500。黙って誤った状態を出さない。ログには相関IDと操作の種類だけ |
| 台帳の番号の衝突（同時の書き込み） | 6節の共通の手順（やり直し、または 409） |
| 権限がない | 403（拒否を記録）。範囲の外の件を指したときは 404（拒否を記録） |
| 古い画面からの書き込み | 409 `version-conflict`。画面は入力を残し、読み直して最新を出す |
| 結果が分からない | 503 `commit-outcome-unknown`。同じ要求の送り直しで結果が分かる |
| 相手の印のための読み取りで、相手の台帳と件の数が食い違う | その相手の要素だけ `allergyInVisibleScope: "unreadable"`。自分の状態と他の相手は返す。画面は自分の状態を出し、その相手に「相手（患者ID ○○）のアレルギーを読み込めなかった」を出す（7.1節） |
| 相手の印のための読み取りで、DB の誤り・監査に書けないなど要求が続けられない | 応答全体が失敗する（1つのトランザクション。503・500）。画面は自分も「読み込めなかった」にし、`identityLinks` の相手ごとに「読み込めなかった」を出す（13.3） |
| 読む要求が20秒で返らない | 画面が取り消し、失敗と同じに「読み込めなかった」にする（8.1節） |
| 最後に読めてから3分を超えた（要求が送られなかった） | 帯・節K1・K2 とも前の内容を出さず「読み直せていません（最後に読めたのは HH:MM）」にして、すぐ読み直す（8.1節、13.9） |
| `refresh` に `openToken` がない・合わない | 403 `refresh-not-opened`。中身を返さず、閲覧として残さず、拒否を記録する。画面は人の口で読み直す（7.1節） |

ログ：操作の種類・相関ID・問題の種類だけ。患者ID、件の中身、理由、出どころを出さない。

## 12. モジュールの公開する型と、他のモジュールに足すもの

- Patients：この設計の口はすべて HTTP。**他のモジュールに公開する読みのメソッドは足さない**（書き込みの口 `IPatientAllergyRecorder.CreateAsync` を、架空患者データの生成器のためだけに足した。#91 の SD-2、`synthetic-patients.md` 8節。参照してよい製品のアセンブリは Patients と `Zero.SyntheticData` だけで、構造の試験が確かめる。結果は ID・版の番号・種類だけで、原因・症状を返さない）。`IPatientDirectory.GetBannerAsync` など職種を照らさずに患者の情報を返す公開メソッドに、アレルギーの状態を足さない（REQ-205 の13の最後）。M3 の処方の画面は 7.1 の口を画面から呼ぶ。サーバーの中で他のモジュールがアレルギーを読む必要が出たら、そのとき職種の範囲を引数でなく `ICurrentUser` から決める口を設計する。
- Access：`RequireAnyOperation(params Operation[])`（5.4節）。`authorization.md` 3.1節に一文を足す。
- Kernel：`ICurrentUser` に読み取りだけの `SessionId`（今のセッションの ID。認証されていなければ null）を足し、Access の `CurrentUser` がセッションのクッキーの値から返す（7.1節の `openToken` をセッションに結ぶため）。Patients は Access のクッキーの中の項目の名前を直接読まない。Data Protection は ASP.NET Core の標準の部品（セッションのクッキーで既に使っている鍵の置き場）で、依存部品は増えない。
- Audit：`IPatientAccessAudit.OpenAsync` に対象の引数（9節）、`AuditAction` と `AuditTargetType` の追加。`audit-integrity-chain.md` 12.3節の一覧も直す。
- 書き出し（ADR-0028）：#609 で5表を範囲に足した（形の版31。`tenant-export.md` 30節に、項目の種類、取り込みで確かめること、試験）。4節の列・符号・移り方や、件と台帳の書き方を変えるときは、同 30.4 も同じ PR で直す。

## 13. 画面と操作の流れ

画面設計担当（ux-designer）が書いた。構造・データ・API は 5〜9節を正とし、この節は API の形を変えない（変えたくなった点は 13.12 の「architect への問い」）。ここで決めるのは**約束を作る部分**だけにする：状態の見せ方、確定・訂正・取り消し・「なし（確認済み）」・「変わりない」・服用終了の操作と確かめの重さ、どの患者の記録かを示す仕組み、409 と読み直しの流れ。並びの細部・余白・色の濃さ・欄の幅は開発担当の試作に任せ、画面の確認（実装の後）で直す（`design-and-verification.md` 2.1、#228）。共通の決まりは `ui-guidelines.md`（以下 UI-x-y）。

### 13.1 利用場面と画面の大きさ

- 端末は据え置きの PC とキーボード・マウス。1366×768 を最小、1920×1080 を主にする（P-02・P-03）。患者の前で操作する（診察室・処置室・受付）。
- 帯2のアレルギーの表示は、患者を開いている間、すべての業務画面で見る（全職種。1日に何十回）。
- 書くのは、初診の予診・診察で看護師・医師が問診票を見ながら（1人に数件）、再診で「変わりないか」を聞いたとき（数か月に1回）、栄養指導で管理栄養士が食物の分類だけ（1節の表）。【推測】初診の看護師は、問診票の「アレルギーなし」「服用中の薬なし」を続けて記録する（`patient.md` の「外れていたら困る前提」の1の確かめ方の CASE-04 の場面4）。
- 医師は診察画面（`visit-flow.md` 14.6節）で既往歴・他院の処方薬を見て、その場で直す（REQ-206 の4）。

### 13.2 画面の一覧と移り方

| 記号 | 置き場所 | 中身 | 使い手 |
| --- | --- | --- | --- |
| 帯2のアレルギーの表示 | 帯2の印の行（`patients-ui.md` 3節）。全業務画面 | まとめの文、「HH:MM 時点」、相手の印 | 全職種（見える範囲で） |
| 節K1 アレルギー | 画面C（患者の基本情報）の中の節 | 分類ごとの状態・件・「なし」、操作、履歴 | 医師・看護師（3分類）、管理栄養士（食物だけ書く）、医事職員（薬・その他を見るだけ） |
| 節K2 既往歴・他院の処方薬 | 画面Cの中の節と、診察画面の中の節（同じ部品） | 既往歴と他院の薬の状態・件、操作、履歴 | 医師・看護師（書く）、医事職員（見るだけ）。管理栄養士は「この職種では表示しない」 |
| 画面K3 確かめのダイアログ | K1・K2 から開く | 訂正・取り消し・「なし（確認済み）」・服用終了の確かめ | 書ける職種 |

```
帯2「アレルギー：…」（押せる）──Enter──▶ 画面C の節K1 にフォーカスを移す（別の画面にいれば画面C を開く。診察画面からなら visit-flow 14.6 の「画面を離れるときの保存」を先に行う）
画面C ─ 節K1 ─［記録する］────▶ 分類の行の中の入力の段 ─［記録する］─▶ 節K1（読み直し）
      │       ─［直す］──────▶ 入力の段 ─［訂正を確かめる］─▶ K3（前→後）─［訂正する］─▶ 節K1
      │       ─［取り消す］────▶ K3（内容と理由）─［取り消す］─▶ 節K1
      │       ─［なし（確認済み）を記録する］─▶ K3（分類・出どころ）─▶ 節K1
      └ 節K2 ─ 上と同じ形に、［変わりない］（確かめなし）・［服用終了にする］（K3）が加わる
診察画面 ─ 節K2（同じ部品。畳める。畳んでも状態の1行は残る）
```

- 画面Cの節の並び（基本情報の前か後か）は試作で決めてよい。約束は2つ：帯2のアレルギーの表示から1手（Enter）で節K1 に届くこと、1366×768 で節K1 の見出しと状態の行が、スクロールしても帯2と同時に見えること（帯2は上に留まる。UI-2-1）。
- 節K1 を診察画面に置かないのは、帯2が常に同じものを出し、1手で画面Cに届くため（1366×768 の診察画面は4欄で高さが足りない。`visit-flow.md` 14.6）。処方の画面（M3）は帯の口（7.1）を使う（2.1節）。

### 13.3 帯2のアレルギーの表示

帯2の印の行の決まった位置（同姓同名の印の後。`patients-ui.md` 3節の順）に、**患者を開いている間は常に**出す。ほかの印と違い「ないときは出さない」にしない（REQ-205 の5、UI-3-4・3-5）。

**まとめの文**（5.3節の `overall` と、7.1節の `hiddenCategories` から。分類の名前は常に 薬・食物・その他 の順）：

| 場合 | 帯の文（例） | 見た目の補助 |
| --- | --- | --- |
| `present` | 「アレルギー：あり（薬）／未確認（食物・その他）」。未確認がなければ「アレルギー：あり（薬・食物）」 | 赤系の印（UI-8-4 が許す「アレルギーの印」）。太字 |
| `unconfirmed` | 「アレルギー：未確認（食物）」。なし（確認済み）の分類は帯に並べない（節K1 で見る） | 注意の見た目（枠）。赤系にしない |
| `none_confirmed` | 「アレルギー：なし（確認済み。最も古い確認日 2026/11/02）」 | 基本の見た目 |
| `none_confirmed_in_visible_scope`（管理栄養士） | 「食物アレルギー：なし（確認済み 2026/11/02）／薬・その他：この職種では表示しない」 | 基本の見た目。「この職種では表示しない」は灰系の文字 |
| `none_confirmed_in_visible_scope`（医事職員） | 「薬・その他のアレルギー：なし（確認済み。最も古い確認日 2026/11/02）／食物：この職種では表示しない」 | 同上 |
| `present`・`unconfirmed` で `hiddenCategories` がある | 上の文の後に「／食物：この職種では表示しない」 | 上の文の見た目のまま |
| 開いた直後の読み込み中（R1） | 「アレルギー：読み込んでいます…」 | 基本の見た目 |
| 読み込めなかった | 「アレルギー：読み込めなかった（記録がないのではない）」と［読み直す］ | 誤りの見た目（赤系の枠と「読み込めなかった」の文字）。「あり」の印と枠の形を変える |

- **約束**：
  - 「なし（確認済み）」と読める文を出すのは `none_confirmed` のときだけ。`none_confirmed_in_visible_scope` では「アレルギー：なし」という頭を付けず、見えた分類の名前を頭に置く（REQ-205 の13、HZ-401）。
  - 「この職種では表示しない」は、「読み込めなかった」「未確認」と文字も見た目も変える（REQ-205 の13。いつも警告に見えると警告が信用されなくなる）。
  - 読み込み中・読み込めなかったときに、前の内容・「未確認」・空を出さない（REQ-205 の10、UI-6-1）。患者を切り替えたら、識別情報が新しい患者に替わるのと同時に、アレルギーの表示は「読み込んでいます…」にする。前の患者の表示を1瞬も残さない。
  - 応答の `patientId` が、その要求を出したときに開いていた患者（`PatientRef` の開いた回。lessons の「開いた回」）と違う・開いた回が変わった後に届いた応答は、表示に使わずに捨てる。開いた回が同じで `patientId` だけが違うときは「読み込めなかった」にする（サーバーの誤りを黙って出さない）。
  - 文が長いとき（1366 で「あり」「未確認」「この職種では表示しない」が並ぶ）は折り返す。省略（…）で切らない（UI-8-6）。読み込めなかったときは帯2が高くなってよい（UI-2-7 の目安より、安全の印を優先する）。
  - 帯の文は1つのボタン（Tab で届き、Enter で節K1 へ）にする。読み上げの名前は文そのもの。

**いつ読んだか（HZ-408。8.1節）**：

- まとめの文の後ろに、小さめの文字（14px 以上。UI-8-1）で「（10:42 時点）」を添える。時刻は端末の時計で、応答を受けた時刻。
- 自動の読み直し（R4・R5）の間は、前の文と「時点」を出したまま読む（60秒ごとに「読み込んでいます…」で点滅させない）。R1（患者を開いた）だけは前の内容を出さない（上の約束）。R2（画面の切り替え）は同じ患者なので出したまま読む。
- 読み直しの要求が失敗の応答（4xx・5xx・通信の失敗）を返したら、すぐ「読み込めなかった」に替える（8.1節）。
- 読む要求は20秒で時間切れにし、失敗の応答と同じに扱う（8.1節）。
- 最後に読めてから3分を超えた（端末の休止などで要求が送られなかった）ときは、まとめの文を出さず、「読み込めなかった」と同じ誤りの見た目で「アレルギー：読み直せていません（最後に読めたのは 10:42）」と［読み直す］を出し、すぐ読み直す（13.12 の問い2への答え。前の版のこの節は「まとめの文を出したまま注意を添える」だったが、古い「なし（確認済み）」が出続ける道を残すので、失敗のときと同じ規則にそろえた）。節K1・K2 も同じに内容を出さない（13.9）。
- ロック中は読み直さない（8.1節）。ロックを解いて患者を開き直したら R1 として読む。

**変わったときの知らせ（8.1節）**：

- R4・R5・R2 の読み直しで、前の読みからまとめ・分類の `stateEventId`・件の `versionId` のどれかが変わったら、帯2の知らせの行（`role="status"`。UI-3-6 と同じ場所）に「アレルギーの記録が変わりました（10:43）」を出す。
- 知らせは、節K1 を開く（帯の文を押す）か、知らせの［閉じる］を押すか、患者を切り替えるまで残す。数秒で消さない（医師が患者の方を見ている間に消えると、変わったことに気づかない。UI-4-7 と同じ考え）。
- 自分の書き込みの後の読み直し（R3）の差では知らせを出さない（自分のした操作で毎回出ると、知らせを読まなくなる）。R3 の応答で、自分の書き込みのほかにも変わっていたかは見分けない（409 の流れ 13.7 で他の職員の書き込みを知らせる）。
- 患者の切り替えの知らせ（UI-3-6）と重なったときは、切り替えの知らせを優先する（切り替えた直後は R1 なので、そもそも「変わりました」は出ない）。

**相手の印（REQ-205 の7、REQ-209 の4）**：

- 7.1節の `linkedPatients` で `allergyInVisibleScope: "present"` の相手ごとに、同一人物の疑いの印の後に「相手（患者ID 0005678）にアレルギーの記録あり」。見える範囲が一部の職種では、範囲を文に入れる：管理栄養士「相手（患者ID 0005678）に食物アレルギーの記録あり」、医事職員「相手（患者ID 0005678）に薬・その他のアレルギーの記録あり」（範囲の外を「ない」と読ませないため）。
- `"not_present"` の相手には何も出さない（「相手はなし」と出さない。REQ-205 の7）。
- `"unreadable"` の相手：自分のまとめの文は出したまま、その相手に「相手（患者ID 0005678）のアレルギーを読み込めなかった」を誤りの見た目で出す（13.12 の問い3への答え。7.1節）。
- 7.1 の応答全体が読めないとき：自分の表示を「読み込めなかった」にし、詳細（`patients.md` 5.4節）の `identityLinks` の相手ごとに「相手（患者ID 0005678）のアレルギーを読み込めなかった」を出す（7.1節。同一人物の疑いの印はあるのに相手の印の場所が黙ることを防ぐ）。
- 相手の氏名は出さない（`patients-ui.md` 3節）。「患者ID 0005678」を押すと相手の患者を開く（既存の動き）。相手が3人以上なら、同一人物の疑いの印と同じく2人まで出し、「ほか N 人（アレルギーの記録あり M 人）」とする。

### 13.4 節K1：アレルギー

```
アレルギー：架空 太郎（患者ID 0001234）　（10:42 時点）                                   [履歴を表示]
| 分類 | 状態                     | 内容                                                         | 操作                         |
| 薬   | あり                     | 架空薬A　症状：全身の発疹　記録：架空 看護一 2026/12/01 10:05 | [直す] [取り消す]              |
|      |                          | [＋薬のアレルギーを記録する]                                   |                              |
| 食物 | 未確認（記録がありません） |                                                              | [＋記録する]  （間）  [なし（確認済み）を記録する] |
| その他| なし（確認済み）          | 確認日 2026/11/02　出どころ：本人の申告　確認：架空 一郎        | [＋記録する]  （間）  [なし（確認済み）を記録し直す] |
```

- 見出しに対象の患者の氏名と患者IDを出す（UI-3-7）。
- **分類ごとに1行**を、見える分類について必ず出す（件がなくても行を出す。「未確認」を空の一覧で表さない。REQ-205 の1）。見えない分類も行を出し、「この職種では表示しない」とだけ書いて操作を置かない（範囲が一部であることが分かるように。REQ-205 の13）。
- 状態は文字のラベル（「あり」「なし（確認済み）」「未確認」）で出す（UI-4-1）。「未確認」には「（記録がありません）」を添え、職員が「なし」と読み替えないようにする。
- 件：原因、症状（空なら「症状：記録なし」）、記録した職員・日時。訂正した件は「訂正あり（第N版）」と履歴を開く操作を添える（ui-guidelines 4節の表）。
- 「なし（確認済み）」：確認日・出どころ・確認した職員を出す（REQ-205 の2）。古い確認日に色や「要確認」を付けない（閾値を持たない。HZ-401 の「まだ確かめていないこと」）。
- 操作の出し分け（表示の補助。許可はサーバー）：書ける分類だけに［記録する］・［直す］・［取り消す］・［なし（確認済み）…］を出す。医事職員には操作を出さない。管理栄養士は食物の行だけ。
- ［なし（確認済み）を記録する］は、その分類に有効な件がないときだけ出す。件があるときは出さず、代わりの文も足さない（「なしにできない」の文は 409 のときだけ出す。毎回出すと読まなくなる）。
- ［なし（確認済み）を記録する］と［記録する］は離して置き、文字で区別する（UI-2-6。「あり」にするつもりで「なし」を押す誤りを防ぐ）。
- 件ごとの［取り消す］は、重い操作の形（太い枠）で右端に置き、同じ札のほかのボタンから上下左右とも 24px 以上離す（UI-2-6・VD-4-2・VD-5-1。幅が足りずに折れたときも同じ。節K2 と、診察画面の中の節K2 も同じ。#820）。
- **作成の入力の段**：分類の行の下に開く。見出しは「薬のアレルギーを記録する：架空 太郎（患者ID 0001234）」。分類は押した行で決まり、段の中で選び直させない（分類の選び間違いを減らし、訂正で分類を変えられないこと（REQ-205 の4）と形をそろえる）。欄は原因（必須）・症状（任意）。原因が空なら［記録する］を押せず、理由を欄の近くに出す（UI-5-7 と同じ形）。`requestId` は段を開くたびに作り、送り直しでも同じ値を使い、記録できたら捨てる（6.1節）。
- **訂正の入力の段**：件の行の中で欄が開く。分類は文字で出すだけで変えられない。欄の近くに「分類は変えられません。分類を誤ったときは取り消して、正しい分類で記録し直してください」と書いておく（UI-6-4。409 `background-section-immutable` を画面で起こさない）。
- **履歴**（REQ-205 の4）：［履歴を表示］で `include=history` を読み、分類ごとに新しい順に出す。件の版は ui-guidelines 4節の形（「取消」と職員・日時・理由、「訂正済み（第N版に置き換え）」）。効力を失った「なし（確認済み）」は「なし（確認済み）・効力なし（後に記録あり）」と出す（13.11）。打ち消し線を使わない。

### 13.5 節K2：既往歴・他院の処方薬

```
既往歴・他院の処方薬：架空 太郎（患者ID 0001234）　（10:42 時点）                         [履歴を表示]
既往歴　状態：あり（2件）
  架空病A　2015年頃　補足：…　出どころ：本人の申告　最終確認 2026/12/01        [変わりない] [直す] [取り消す]
  [＋既往を記録する]
他院の処方薬　状態：服用中あり（1件）
  服用中
    架空薬B　1日1回　処方元：架空医院　出どころ：お薬手帳　最終確認 2026/12/01   [変わりない] [直す] [服用終了にする] [取り消す]
  服用終了（1件）
    架空薬C　処方元：市販薬・サプリメント　終了の時期：2026年11月（記録 2026/12/01 架空 一郎）   [直す] [取り消す]
  [＋他院の薬を記録する]
```

- 既往歴と他院の処方薬のそれぞれに、状態の行を必ず出す。状態のラベルは既往歴が「あり」「なし（確認済み）」「未確認」、他院の処方薬が「服用中あり」「なし（確認済み）」「未確認」（REQ-206 の5）。
- **服用中と服用終了を分ける**（REQ-206 の6）：「服用中」と「服用終了」の小見出しで分け、服用終了の件には「服用終了」のラベルと終了の時期（空なら「終了の時期：記録なし」）を出す。服用終了の件に［変わりない］・［服用終了にする］を出さない（REQ-206 の7、HZ-406）。
- **服用終了の件だけのとき**（REQ-206 の5）：状態の行を「状態：未確認（服用中の薬の記録はありません。服用終了の薬だけがあります）」とし、「服用中」の小見出しを出さない（空の「服用中」の欄を「他院の薬はない」と読ませない。HZ-401）。続けて「服用終了」の一覧を出す。
- **最後に確かめた日**（REQ-206 の7）：既往の件と服用中の件に「最終確認 YYYY/MM/DD」、効力のある「なし（確認済み）」に「確認日 …・最終確認 …」。日付は応答の `lastCheckedOn`・`confirmedOn`・`discontinuedOn` をそのまま出し、`…At` から端末の時間帯で作らない（7.2節）。古さで色や印を付けない（HZ-406 の「まだ確かめていないこと」。目標・閾値との比較を画面に足さない。ADR-0007）。
- **出どころ**は件ごとに文字で出す（REQ-206 の2）。作成の段の出どころは、最初はどれも選んでいない（既定値を押し付けると、確かめずに「本人の申告」のまま残る）。
- 処方元：「医療機関」と「市販薬・サプリメント」を選び、「医療機関」のときだけ名前の欄を出す（6.1節の `prescriber`）。
- 管理栄養士：節の場所に「既往歴・他院の処方薬：この職種では表示しない」とだけ出し、読む口を呼ばない（呼べば 403。REQ-206 の11）。「読み込めなかった」「未確認」と別の見た目にする。
- 医事職員：見るだけ（操作を出さない）。
- **診察画面の中の節K2**：同じ部品を、受付の見出しの下・4欄の上に置き、畳めるようにする。畳んだときも1行「既往歴：あり（2件）　他院の処方薬：服用中あり（1件）・服用終了1件　（10:42 時点）［開く］」を残す（状態を隠さない。UI-4-4 と同じ考え）。開いた・畳んだの状態は職員ごとに覚えてよい（試作で決める）。書く操作は画面Cと同じに出す（患者の前で聞いたその場で直せるように）。診察画面の対象の患者と帯2の患者は既に同じであることが保証されている（`visit-flow.md` 14.6）。

### 13.6 どの患者の記録か（REQ-205 の8、REQ-206 の8、HZ-402、UI-3-7・3-8）

- 入力の段・確かめのダイアログの見出しには、必ず対象の患者の氏名と患者IDを出す（UI-3-7、UI-5-1）。
- 書き込みの本文の `patientId` とパスの患者は、入力の段を開いたときの開いた回（`PatientRef`）から取る。送る時点の「今開いている患者」から取り直さない（lessons の「開いた回」）。
- 保存していない入力（作成・訂正の段、確かめのダイアログ）があるまま別の患者を開こうとしたら、UI-3-8 の知らせを出す。患者を切り替えたら入力の段は捨て、新しい患者に引き継がない。
- 段に記録していない入力がある間は、画面の中の移動・ログアウト・再読み込みの前にも確かめる（`web-shell.md` 2.2。#1386）。段は節ごとに作成と訂正が1つずつなので、入力がある間に［＋記録する］や別の件の［直す］を押しても置き換えず、「…途中の入力が残っているので、開いていません。記録するか［やめる］を押してから、もう一度押してください。」と出す。この知らせは、名指しした段が片付いたら（記録した・［やめる］・入力を消した）捨て、次の段に書き始めても出さない。別の件を取り消しても、直している途中の段は閉じない。
- 診察画面では、節K2 に入力がある間、［状態を戻す］（画面を開き直す）と文書を作る操作へ進まず、書きかけの場所（参照の［病名・既往歴］のタブ）と理由を出す（#1386、HZ-110）。［状態を戻す］は離れる前の確かめの窓を通らず、記録の下書きの保存では節K2 の入力を残せないため。文書を書く画面への移動は確かめの窓を通るが、文書を作ってしまった後に確かめが出るのを避けるため、作る前に止める。［状態を戻す］の知らせは、書きかけがなくなったら消す。記録できたか分からない入力と、件がなくなった知らせ（13.7）が残っている間も同じに止め、文はそれぞれの次の操作（同じ操作をもう一度する／［この知らせを閉じる］）に変える（#1492）。
- 離れる前の確かめの文は、どの節の入力が失われるかを名指しする（「○○さんの既往歴・他院の処方薬に、記録していない入力があります（自動では記録されません）。離れると、入れた内容は失われます。」）。診察の記録は自動で保存されるので、「保存していない入力があります」だけでは保存済みと読んで捨てうる。送っている間と、送った結果が分からない間（通信の失敗・5xx。確かめの窓から送って閉じた後も）は「記録できたか分かっていません」と書き、先にもう一度同じ操作をして確かめるよう案内する。件がなくなった知らせ（13.7）を閉じていない間も確かめ、「○○さんの既往歴・他院の処方薬に、書いていた内容の知らせが残っています（今の記録には入っていないことがあります）。離れると、その内容は読めなくなります。」と書く（戻っても記録できないので、「記録していない入力」とは書かない。#1492）。
- 応答・読み直しの結果は、要求を出したときの開いた回が今の開いた回と同じときだけ当てる。違えば捨てる（13.3 の約束と同じ）。
- 409 `patient-mismatch`：「この画面は、開いている患者と合いません。記録していません。患者を開き直してください」と出し、入力を読むだけにして残す（選んで写せるように）。画面が患者を推し量って送り直す操作は置かない。
- 件・版・状態の版を指して 404 が返ったとき：「対象の記録が見つかりませんでした。記録していません。最新の内容を読み直しました」と出し、R3 として読み直す。入力は残す。理由（取り消された・別の患者のもの）を推し量って書かない（応答はそれを区別しない。5.1節）。

### 13.7 409・失敗の流れ（REQ-205 の8、UI-6-7）

共通の流れ：**入力を残す → 知らせを出す → R3 として読み直して最新を出す → 変わった所に文字の印を付ける → 職員が見直してもう一度押す**。自動で送り直さない。

- 確かめのダイアログから送って 409 を受けたら、ダイアログを閉じ、入力の段（取り消しの理由・服用終了の時期・「なし」の出どころを含む）に入力を残したまま戻す。読み直した最新の内容の上に知らせを出す。フォーカスは知らせに置く（UI-7-6 の「元の要素が無くなったとき」）。
- 結果の知らせ（完了も失敗も）は、見える所に出す（UI-6-9・UI-4-7。#820）。押したボタンが消えて・押せなくなってフォーカスが body に落ちたら、知らせへ移して見える所まで送る。押したボタン（窓から送ったときは、窓を開いたボタン）に残っていれば、フォーカスは動かさずに送る。待つ間に職員がほかの欄・段・窓へ移っていたら、どちらもしない。読み直しで行が消えることがあるので、読み直しの後にも見る。
- 結果が届いた後の続けての押しは受けない（UI-5-6・HZ-406。#820）。知らせを見せるために画面を送る・段や窓が閉じることで、押した場所に別の件のボタンが来るため。結果が届いた直後と、送った・読み直した直後から1秒は、節K1・K2 の2枚の札のボタンへのマウスの押しと、ダブルクリックの2回目以降を受けず、フォーカスを知らせへ移す（受けなかった押しから数え直す。`web/src/patients/pressGuard.ts`）。確かめの窓の中のボタンと、キーボードの押しは対象にしない。診察画面の節K2 も同じ。
- 「変わりない」の完了の知らせには、対象の件の名前を入れる（「「架空薬A錠」の「変わりない」を記録しました。」）。違う件に記録したときに気づけるようにする。
- 読み直しで前に見ていたときから変わった件・状態の行に「変わりました（10:44 架空 看護一）」の文字の印を付け、次の読み直しまで残す（色だけにしない。UI-4-1）。
- 応答を待つ間は、送った段・確かめの窓の入力を書き換えられず、［やめる］・Esc でも閉じない（UI-5-10 の(3)、HZ-110。#1492）。記録された後に段が閉じるので、待つ間に書いたものが知らせなしに消えないようにするため。隣の段は書ける。
- 記録できたか分からない間（表の 503・応答が届かない）は、段と確かめの窓（取り消し・服用終了・「なし」）の入力を止めたまま、同じボタン（［記録する］・［訂正を確かめる］・［取り消す］など）で同じ要求を送り直す。止めているわけと押すボタンを、段・窓の中に書く。送り直しが 403 や、中身を見る前の断り（偽造リクエスト対策の 400）でも、前の分の結果は分からないままなので止めておく。409・入力の誤りの 400 で断られたら書けるように戻す。窓は［やめる］で閉じられるが、開き直しても、分かるまでは前に送った版・理由のまま送り直す。取り消し・服用終了は、サーバーが同じ職員の2回目に理由・時期を比べずに 200 を返す（6.3・6.6節）ので、書き直して送れると、書き直した分が「取り消しました」と一緒に黙って消えるため（二重には記録されないことは、書き直した内容が記録されることを意味しない。PR #1543 のレビュー）。
- 409 で閉じた窓の入力は、件・分類ごとに残し、同じ窓を開き直すと戻る。ほかの件の操作では消さない。
- 直している件・残した入力の対象の件が、読み直した内容からなくなったら（ほかの職員が取り消した、など）、書いていた中身を注意の知らせに出し、職員が閉じるまで残す（HZ-110。#1492）。知らせは節の中に出るので、診察画面で別のタブを見ていると見えない。閉じるまでは、離れる前と［状態を戻す］の前に確かめる（13.6）。窓から送って分からないまま件がなくなったときは、自分の操作が記録されたのか、ほかの職員が先に記録したのかを言い切らず、送った内容と、履歴で確かめることを書く。この知らせが出ている間は、409 の文に「入力は残してあります」と書かない。基本情報の読み直しに失敗して患者を閉じるときは、失われた入力を、患者（氏名・患者ID）と節の名前で知らせる。
- 知らせは、どの入力についての答えかを持ち、職員がその段の入力を変えたら「最新を読み直しました」の部分だけ残して答えの文を消す（lessons の #259）。

| 応答 | 知らせの文（例） | その後 |
| --- | --- | --- |
| `version-conflict`（`recordedBy` が他の職員） | 「架空 看護一さんが 10:44 に先に記録しました。あなたの入力はまだ記録していません。最新の内容を確かめて、もう一度押してください」 | 上の共通の流れ。新しい版で送り直せる |
| `version-conflict`（`recordedBy` が自分） | 「この記録は、別の画面であなたが 10:44 に先に記録しています。この画面の入力はまだ記録していません」 | 同上（UI-6-7 の自分の場合） |
| `background-entries-exist` | 「この分類にはアレルギーの記録があるので『なし（確認済み）』にできません」（他院の薬は「服用中の薬の記録があるので…」） | 読み直すと［なし（確認済み）を記録する］は消え、足された件に「変わりました」が付く（HZ-403） |
| `background-section-immutable` | 「分類は変えられません。取り消して、正しい分類で記録し直してください」 | 画面からは起きない形にしてある（13.4）。起きたら入力を残す |
| `background-entry-retracted` | 「この記録は既に取り消されています」 | 読み直すと件は一覧から消え、履歴に「取消」で出る |
| `background-entry-discontinued` | 「この薬は既に服用終了になっています」 | 読み直すと「服用終了」の一覧に移る |
| `none-confirmation-not-effective` | 「『なし（確認済み）』の後に記録が足されたので、『変わりない』を記録できません」 | 状態の行が「あり」などに替わる |
| `request-id-reused` | 「記録できませんでした。入力は残っています。もう一度［記録する］を押してください」 | `requestId` を作り直す（画面の誤りなので、職員に原因を書かない） |
| 503 `commit-outcome-unknown`・応答が届かない | 「記録できたかどうか分かりません。時間をおいて（通信を確かめて）、もう一度同じ操作をしてください（二重には記録されません）」 | 入力を変えられないまま、同じ要求（同じ `requestId`・同じ版・同じ理由）を送り直す（6.7節）。段も確かめの窓も同じ |
| 400 の入力の誤り | 欄の近くに、その欄の文（UI-6-4） | 最初の誤りの欄にフォーカス |
| 403 | UI-6-6 のとおりセッションを問い直す（ロック中ならロック画面へ） | 職種の範囲の外の操作は画面に出さないので、普通は起きない |

### 13.8 確かめの重さ（ui-guidelines 5節の当てはめ）

| 操作 | 段 | 確かめ方 | 理由 |
| --- | --- | --- | --- |
| 件の作成（アレルギー・既往・他院の薬） | 軽い（とみなす。13.11） | なし。入力の段の見出しに患者と分類。記録した後、件が一覧に出て「記録しました（10:45）」を残す（UI-4-7） | 誤りの向きが「あり」を足す側で、取り消しで戻せ、履歴が残る。初診で数件続けて入れるので、毎回ダイアログを出すと他の重い確かめが読まれなくなる（P-07） |
| 件の訂正 | 重い | K3：患者、分類、前 → 後（変わった項目に「変更」の文字）。［訂正する］ | ui-guidelines 5節の「訂正」。原因の書き換えは処方の判断に効く |
| 件の取り消し | 重い | K3：患者、件の内容、理由（必須）。その分類の最後の有効な件なら「取り消すと、薬のアレルギーは『未確認』に戻ります（『なし』にはなりません）」を出す。［取り消す］ | REQ-205 の4。未確認に戻ることを知らずに取り消して、「なし」になったと思う誤りを防ぐ |
| 「なし（確認済み）」の記録 | 重い | K3：患者、分類、出どころ（必須・既定なし）、「薬のアレルギーが『ない』ことを、選んだ出どころで確かめたと記録します」。［なし（確認済み）と記録する］ | ui-guidelines 5節の表にある操作。HZ-401 |
| 服用終了 | 重い | K3：患者、薬の内容、終了の時期（任意）。最後の服用中の件なら「服用中の薬がほかにないので、他院の処方薬は『未確認』に戻ります」。［服用終了にする］ | 服用中に戻せない（REQ-206 の6）。未確認に戻ることを知らせる（REQ-206 の5） |
| 件・「なし」の「変わりない」 | 軽い | なし。押した行に「最終確認 2026/12/07（あなた）」と「記録しました」を残す | 再診で何件も押す。誤って押しても内容は変わらない。古い画面からの押し下げは版で拒まれる（HZ-406） |
| 履歴を表示 | 軽い | なし | 読むだけ |

- 確かめのダイアログの共通の約束：最初のフォーカスは確かめる内容か［やめる］（UI-5-4。Enter の続きで実行しない）、実行のボタンは操作の名前（UI-5-3）、理由・出どころが空なら押せず理由を文字で出す（UI-5-7）、送信中は押せず「記録しています…」（UI-5-6）、Esc で閉じて入力の段に戻る（UI-7-6）。同じ流れで確かめを2回重ねない（UI-5-8）。
- **「なし（確認済み）」を3分類まとめて記録する**：初診の問診票で3分類とも「なし」のとき、K3 を3回開かせると読まずに押す癖がつく（P-07）。K3 に、見える分類のうち件がない分類を並べ、押した行の分類だけに初めから印を付け、他の分類は職員が印を付けたときだけ記録する形にする（既定で全部に印を付けない。聞いていない分類まで「なし」にしないため）。出どころは1つ選び、印を付けた分類ごとに 6.4節の要求を1つずつ送る（各分類の `expectedStateEventId` を使う。API は変えない）。結果は分類ごとに「薬：記録しました／食物：記録できませんでした（理由）」と出し、一部だけ失敗しても成功した分類を取り消さない。他院の処方薬・既往歴の「なし」は別の節なので、まとめない。
- 「変わりない」をまとめて押す操作（全件を一度に）は置かない。1件ずつ内容を見て押させる（UI-5-9 と同じ考え。件数は多くない【推測】。13.11 の未決）。

### 13.9 状態ごとの表示

| 状態 | 帯2 | 節K1 | 節K2（画面C・診察画面） |
| --- | --- | --- | --- |
| 読み込み中（患者を開いた直後） | 「アレルギー：読み込んでいます…」 | 「アレルギーを読み込んでいます…」。前の患者の内容を出さない | 「既往歴・他院の処方薬を読み込んでいます…」 |
| 読み直し中（R2・R4・R5） | 前の内容と「時点」のまま | 同左 | 同左 |
| 読み込めなかった | 13.3 | 節全体を「アレルギーを読み込めなかった（記録がないのではない）」と［読み直す］に替え、分類の行・操作を出さない（REQ-205 の10） | 「既往歴・他院の処方薬を読み込めなかった（記録がないのではない）」と［読み直す］（REQ-206 の9）。診察画面の畳んだ1行も同じ文 |
| 3分読めていない | 「アレルギー：読み直せていません（最後に読めたのは 10:42）」と［読み直す］。まとめの文を出さない（13.3） | 節全体を「アレルギーを読み直せていません（最後に読めたのは 10:42）」と［読み直す］に替え、分類の行・件・「なし（確認済み）」・操作を出さない（読み込めなかったときと同じ見た目） | 「既往歴・他院の処方薬を読み直せていません（最後に読めたのは 10:42）」と［読み直す］に替え、件・「なし（確認済み）」・操作を出さない。診察画面の畳んだ1行も同じ文 |
| 記録がない | 「アレルギー：未確認（薬・食物・その他）」 | 3分類とも「未確認（記録がありません）」の行 | 既往歴・他院の処方薬とも「状態：未確認（記録がありません）」 |
| 見える範囲が一部 | 13.3 | 範囲の外の行に「この職種では表示しない」 | 管理栄養士は節に「この職種では表示しない」 |
| 書ける職種でない | ― | 操作を出さない | 同左 |
| 同時に別の人が変えた | 13.3 の「変わりました」 | 13.7 | 13.7 |
| ロック・セッションの失効 | 患者の情報ごと消える（UI-6-8）。ロックの間は読み直さない | 入力の段の入力は失われる（13.11） | 同左 |

### 13.10 主な流れと手数（キーボード）

| 流れ | 手数（Tab での移動を除く） |
| --- | --- |
| 初診：問診票で3分類とも「なし」（看護師） | 帯の文で Enter（節K1 へ）→ 薬の行の［なし（確認済み）を記録する］→ K3 で食物・その他に印（Space 2回）→ 出どころを選ぶ → ［なし（確認済み）と記録する］。約6手 |
| 初診：薬のアレルギーを1件 | ［＋記録する］→ 原因 → 症状 → ［記録する］。4手と入力 |
| 再診：他院の薬が1つ終わり、ほかは変わりない（医師、診察画面） | 終わった薬の［服用終了にする］→ 時期（任意）→ ［服用終了にする］、残りの件ごとに［変わりない］。3手＋件数 |
| 再診：他院の薬をすべてやめた | 各件の服用終了（各3手）→ 最後の件の後の知らせの［なし（確認済み）を記録する］→ 出どころ → 実行 |

- Tab の順は見た目の順（見出し → 分類の行ごとに 状態・件・操作）。帯の文は帯2の印の並びの順で Tab が届く（UI-7-2）。
- 入力の段の欄で Enter：1行の欄（原因・病名・薬名・時期）では［記録する］を押したのと同じ（軽い操作。UI-7-5）。日本語の変換の Enter では送らない（UI-7-8）。複数行の欄（症状・補足・理由）では改行。
- 重い操作に近道のキーを付けない（UI-5-5）。この節では近道のキーを足さない。
- 最後の服用中の件を服用終了にした後の知らせ「他院の処方薬は『未確認』に戻りました。すべてやめたと確かめたなら［なし（確認済み）を記録する］」に、K3 を開くボタンを置く（REQ-206 の5 の「すべてやめたときは服用終了にしたうえで『なし』」の流れを1手でつなぐ）。

### 13.11 共通の決まりの当てはめ（外れるところ）と未決

- **件の作成を軽い操作とみなす**：ui-guidelines 5節の表は「記録・指示の確定」を重い段に置くが、件の作成は確かめのダイアログを出さない（13.8の理由）。外す代わりに、入力の段の見出しに患者と分類を出し、記録の結果を残る形で出す（UI-3-7・UI-4-7）。画面の確認で、続けて入れる場面で誤りが目立てば見直す【推測：P-07】。
- **ロックで入力の段の入力が失われる**：作成・訂正の段の入力は下書きとしてサーバーに残さない（API に下書きの口がない）。UI-6-3 の「失いうる入力は下書きとして保存する」から外れるが、入力は数十文字で、入れ直しの手間が小さい。診察の記録（`visit-flow.md`）と違い、離席して戻るまでに長く書いている場面は少ない【推測】。
- 「変わりない」のまとめての操作を置かないこと（13.8）、帯の「変わりました」を残す長さ（13.3）は、試作と画面の確認で見直す。
- 帯の文の色の濃さ・帯2の高さが 1366×768 で UI-2-7（4分の1以下）に収まるかは、試作で確かめる。収まらないときは、まとめの文を優先し、他の印（同姓同名など）を折り返す。
- **ui-guidelines に足すこと**（画面設計担当が ui-guidelines を次に直すときに足す。この PR では ui-guidelines を変えない）：4節の状態の表に「なし（確認済み）」「なし（確認済み）・効力なし」「服用中」「服用終了」「この職種では表示しない」「読み込めなかった（記録がないのではない）」、9節の用語に「なし（確認済み）」「変わりない」「最終確認」「服用終了」（ボタンは「取り消す」、状態は「取消」）。常に出す安全の表示を自動で読み直すときに「HH:MM 時点」を添え、読み直せないときに替える形（13.3）を、帯2の決まり（3節）に足す。

### 13.12 architect への問い（答えは各項の後。PR #403 の3者のレビューを受けて決めた）

1. **既往歴・他院の薬の日付**：7.2節は `confirmedAt`・`lastCheckedAt`・`discontinuedAt` を時刻で返し、7.1節の `confirmedOn` のような医療機関の地域の日付を返さない。画面は「確認日」「最終確認」を日付で出すので、端末の時間帯で日付にすると、5.3節の「医療機関の地域の日付」と食い違いうる（端末の時間帯の設定が違うとき）。7.2節にも `confirmedOn`・`lastCheckedOn` を足すか、画面が `Asia/Tokyo` で日付にする決まりにするか（`patients.md` 10節の扱いにそろえる）を決めてほしい。
2. **「読み直せていません」の間の内容**：8.1節は、失敗の応答では前の内容を出さず、3分読めないときは「読み直せていません（HH:MM 時点）」に替えるとある。13.3 では、3分読めない（失敗の応答はない）ときはまとめの文を出したまま警告を添える形に読んだ。前の内容も消すべき（「読み込めなかった」と同じにする）という意図なら知らせてほしい。
3. **相手の印の読み取りの失敗**：11節の表は「画面は自分の状態と、相手ごとの『読み込めなかった』を出す」とあるが、同じ行で「応答全体が失敗する」ともあり、応答全体が失敗すると画面は自分の状態を出せない。13.3 は「自分も相手も読み込めなかった」と出す形にした。自分の状態を出したいなら、相手ごとの失敗を応答の中で返す形（`linkedPatients` の要素に読めなかった印）が要る。どちらにするかを決めてほしい（API を変えるなら 7.1節と 10節の試験）。

**答え**：

1. サーバーが医療機関の地域の日付で返す。7.2節に `confirmedOn`・`lastCheckedOn`・`discontinuedOn` を足した（7.1節の `confirmedOn` と同じ）。画面は日付を応答の `…On` からだけ出し、`…At` から端末の時間帯で作らない。日時で出すものは `Asia/Tokyo` で書式にする（7.1節の「日付」）。試験は 10.2・10.5 の日付の行。
2. 前の内容も消す。読む要求に20秒の時間切れを置き（失敗と同じ扱い）、要求が返らないまま古い帯が出続ける道をなくした。それでも3分読めない（要求が送られなかった）ときは、帯はまとめの文を、節K1・K2 は分類の行・件を出さず「読み直せていません（最後に読めたのは HH:MM）」にしてすぐ読み直す（8.1節、13.3、13.9）。試験は 10.5 の `HZ408_refresh_that_does_not_return_within_timeout_shows_unreadable`・`HZ408_banner_hides_summary_when_not_read_for_three_minutes`・`HZ408_sections_hide_content_when_not_read_for_three_minutes`。
3. 自分の状態を出す。相手の台帳と件の食い違いは、その相手の要素を `allergyInVisibleScope: "unreadable"` にして返す（真偽をやめ3つの値にした）。要求そのものが続けられない失敗（DB・監査）だけは応答全体が失敗し、画面は自分も相手も「読み込めなかった」にする（7.1・11節、13.3）。試験は 10.1、10.2 の 7 の `REQ205_7_linked_patient_inconsistency_marks_only_that_partner_unreadable`、10.5 の帯のまとめ。

### 13.13 実装の後に何を見て確かめるか（画面の確認）

`scripts/dev-app.sh` で起動し、1366×768 と 1920×1080 で、架空の医師・看護師・管理栄養士・医事職員で見る。

1. 帯2：`overall` の4つと `hiddenCategories`（管理栄養士・医事職員）の文、読み込めなかった（サーバーを止める）、「時点」、3分の「読み直せていません」（時計を進める。まとめの文が消える）、相手の印（あり・範囲つき・読み込めなかった）。1366 で文が省略されず折り返す。白黒にした画像で「あり」「未確認」「読み込めなかった」「この職種では表示しない」が文字で見分けられる（UI-4-1）。
2. 患者を2人開き替えて、前の患者のアレルギーの表示が1瞬も残らない（撮影を続けて見る。UI-6-1）。
3. 2つの窓で同じ患者を開き、片方で件を足す → もう片方の帯が60秒以内・タブを戻したときに変わり、「変わりました」が残る。古い窓から「なし（確認済み）」を押すと 409 の知らせが出て、入力（出どころ）が残り、足された件に「変わりました」が付く（HZ-403・HZ-408）。
4. 節K1・K2：3分の「読み直せていません」（時計を進める。分類の行・件・「なし（確認済み）」が消える。診察画面の畳んだ1行も）、3分類の行、服用終了の件だけのときに「服用中」の空の見出しが出ない、最後の件の取り消し・服用終了で「未確認」に戻る文、「変わりない」で最終確認が進む。
5. K3：患者と内容の全体、Enter を続けて押しても実行されない、理由・出どころが空で押せない、3分類まとめての「なし」で一部だけ失敗させたときの分類ごとの結果。
6. キーボードだけで 13.10 の流れを最後まで操作でき、フォーカスの印が見える。
7. 管理栄養士で節K2 が「この職種では表示しない」で、読む口を呼んでいない（ブラウザの通信の記録で確かめる）。

## 14. 未決事項

- **analyst への申し送り**（`docs/requirements/hazards.md` の直しは analyst の担当。実装の PR までに）：
  - HZ-006（別の患者の記録を出す）・HZ-007（遅れて届いた応答）の「対策」と「確かめている試験」に、アレルギーの帯・節K1・K2 の口（7.1・7.2 とその `refresh`、R3・409 の後の読み直し）と、10.5節の「遅れて届いた応答を捨てる守り」の試験の名前（`HZ007_late_…`・`HZ006_response_with_other_patient_id_…`）を足す（PR #403 の臨床安全のレビューの必須2）。
  - HZ-408 の「対策」に、8節・13.3 の契機（R1〜R5）、「HH:MM 時点」、20秒の時間切れ、3分の「読み直せていません」、失敗のときに前の内容を出さないことを結び付け、残りの危険（60秒の間、R5 の15秒）を「まだ確かめていないこと」に書く（同レビューの推奨1。試験が入る実装の PR で一緒に）。
  - 13.8 の「3分類まとめての『なし』」を、HZ-401 の起こりうることか新しい危険事象として載せる（同レビューの推奨2）。
- **自分の台帳と件の数の食い違い（7.1 の 500）を直す運用の手順**：その患者のアレルギーがずっと「読み込めなかった」になる（危ない側には倒れない）。誰がどう直し何を記録するかは、本番の前に運用の手順として書く（同レビューの推奨4）。

- **自動の読み直しの間隔**（60秒）：仮の値。監査ログの量を M4 の性能の確認で見て見直す（8.2節）。
- **アレルギーの件の出どころ**：REQ-205 は件の出どころを求めていない（「なし」だけ）。既往・他院の薬と同じく件にも持つかは、REQ-205 に次に触るときに analyst が決める（足すなら版の表に NULL 可の列を足す移行）。
- **重症度・反応の種類**：持たない（`patient.md` の「外れていたら困る前提」の2）。
- **FHIR への写し**（ADR-0003）：分類は AllergyIntolerance の category（drug → medication、food → food、other → environment か biologic。前提の1）、「なし（確認済み）」は「既知の薬のアレルギーなし」などのコード、他院の薬は MedicationStatement（服用終了は `completed`・`stopped` のどちらか）。M4 の往復変換（#307）で決める。
- **REQ-205 の4の【推測】の位置**：PR #402 の申し送りのとおり、REQ-205 に次に触るときに整える（この設計は変えない）。
- **管理栄養士が既往歴・他院の処方薬を見られないこと**：権限の表の判断で、広げるなら区分3（PR #402 の申し送り）。この設計は今の表に従う。
