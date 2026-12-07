# アレルギー・既往歴・他院の処方薬の記録（構造・データ・API）

- チケット：#89（T-17）。リスクA
- 書いた人：設計担当（architect）。画面と操作の流れは画面設計担当（ux-designer）が 13節に足す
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
| 医療機関単位の書き出し（ADR-0028） | `tenant-export.md` 4.2節に「v1 の範囲外」として表を載せる | 書き出しの範囲に足す | M2 の区切り（`tenant-export.md` 9節。PM がチケットにする） |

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

## 5. API の共通の決まり

`patients.md` 5節の共通の決まり（認証、判定の順、`PatientId` の形、見えない患者の 404 の固定の本文、ProblemDetails、知らない項目の 400、応答とログに入力の値を写さない、偽造リクエスト対策、監査のコミットの後にだけ返す）をすべて当てる。加えて次を決める。

### 5.1 患者と対象の照らし（REQ-205 の8、REQ-206 の8、NFR-027 の3）

- 書き込みの本文はすべて `patientId` を持つ。パスの患者と違えば 409 `patient-mismatch`（何も書かない。CareSupport の `patient-mismatch` と同じ符号）。
- 件の ID を指す要求（読む・書く）で、件がない、件がパスの患者のものでない、件が見える範囲の外の区分（5.4節）、件の区分がパスの種類（`allergies` か `medical-background`）と合わない：どれも**同じ 404**（`NotFoundResults.NotFound()` の固定の本文）。中身を返さず、パスの患者の閲覧として監査ログに残さない。
- `expectedVersionId` がその件の版の行でない、`expectedStateEventId` がパスの患者・その区分の台帳の行でない：同じ 404。
- 判定の順：認証（401）→ 操作の権限（403。5.4節）→ ID の形（400）→ 患者（404）→ 件・版・台帳の行（404）→ 入力（400）→ `patient-mismatch`（409）→ 二重送信の判定（200）→ 版の照らし（409 `version-conflict`）→ 状態による可否（409）→ 書き込み。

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
- 二重送信（決める事項：HZ-403 の残りの「件の作成の二重送信」）：同じ `requestId` の件があり、同じ職員・同じ患者・同じ中身なら 200 で既存の件を返す（足さない、監査も足さない）。違えば 409 `request-id-reused`（本文は件の ID を含めない。`patients.md` 5.1節と同じ考え）。同じ `requestId` が同時に2つ届いたときは、`background_entry` の一意制約の違反を読み替えて、先の件を 200 で返す。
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
    { "patientId": "…", "patientNumber": "5671", "allergyPresentInVisibleScope": true }
  ],
  "history": null
}
```

- `categories` は見える分類だけ。見えない分類は `hiddenCategories` に名前だけを出し、状態・件・件数・版を含めない（REQ-205 の13）。`hiddenCategories` は職種だけで決まり、データでは変わらない。
- `noneConfirmation`（「なし（確認済み）」が効力を持つとき）：`{ stateEventId, confirmedAt, confirmedOn, confirmedBy, source }`。
- `entries` は有効な件の今の版。古い順（作成の順）。
- `linkedPatients`（REQ-205 の7、REQ-209 の4）：有効な同一人物の疑いの印の相手ごとに1つ。`allergyPresentInVisibleScope` は、相手の**見える範囲の分類**のどれかに有効な件があるか。相手の「未確認」「なし」、件の中身、件数は返さない。相手ごとに監査ログに残す（9節）。この応答が読めないとき、画面は患者の詳細（`patients.md` 5.4節）の `identityLinks` の相手ごとに「相手（患者ID ○○）のアレルギーを読み込めなかった」と出す（REQ-205 の7。13節）。
- `include=history`：見える分類の、件の版（取り消しを含む全版、内容と理由つき）と台帳の行（効力を失った「なし」を含む）を新しい順に並べた `history` 配列。各要素は `kind`（`entry_version`・`state_event`）と、その行の項目。履歴の行数は患者1人あたり多くないので区切らない（200行を超えたら見直す）。
- 台帳の件数と、件の版の表から数えた有効な件の数が食い違えば、500 `internal-error`（ログには操作の種類と相関IDだけ）。

### 7.2 既往歴・他院の処方薬 `GET /api/patients/{patientId}/medical-background?accessReason=&include=history`

自動の読み直し用に `GET /api/patients/{patientId}/medical-background/refresh?accessReason=` を置く（7.1と同じ扱い）。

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
        "source": "self_report", "createdAt": "…", "createdBy": { … }, "recordedAt": "…", "recordedBy": { … }, "lastCheckedAt": "…" }
    ]
  },
  "outsideMedications": {
    "status": "unconfirmed",
    "stateEventId": "…", "stateVersion": 2,
    "noneConfirmation": null,
    "activeEntries": [],
    "discontinuedEntries": [
      { "entryId": "…", "versionId": "…", "version": 2, "drugName": "架空薬B", "dosage": "1日1回", "prescriber": { "kind": "institution", "name": "架空医院" },
        "source": "medication_notebook", "endedPeriod": "2026年11月", "discontinuedAt": "…", "discontinuedBy": { … }, "recordedAt": "…", "recordedBy": { … } }
    ]
  },
  "history": null
}
```

- `status`：既往は `present`・`none_confirmed`・`unconfirmed`、他院の薬は `active_present`・`none_confirmed`・`unconfirmed`。服用終了の件だけのときは `unconfirmed` で、`discontinuedEntries` に件が並ぶ（REQ-206 の5。画面は服用中の欄を空で出さない）。
- `lastCheckedAt`（件ごと。REQ-206 の7）：`created`・`corrected`・`reconfirmed` の版の最も新しい時刻。服用終了の件には出さない。
- `noneConfirmation`：`{ stateEventId, confirmedAt, confirmedBy, source, lastCheckedAt }`（`lastCheckedAt` は台帳の先頭の時刻）。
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
- 読み直しが失敗したら、前の内容を出し続けず「読み込めなかった（記録がないのではない）」に替える（REQ-205 の10。前の内容が正しいかは分からないため）。
- 読み直した結果が前と違えば（まとめ・区分の版・件の版のどれかが変わった）、帯の近くに「アレルギーの記録が変わりました（HH:MM）」を一定の間出す（UI-3-6 と同じ考え。見た目は 13節）。
- **いつ読んだか**：帯のアレルギーの表示に、最後に読めた時刻（画面が応答を受けた時刻。サーバーと端末の時計のずれで誤らないよう、端末の時計で測る）を「HH:MM 時点」で添える。最後に読めてから3分を超えた（R4 が2回続けて届かなかった）ときは、警告の見た目で「読み直せていません（HH:MM 時点）」に替える。
- 処方の確定の前の読み直しと、変わっていたときの知らせは、M3 の処方の設計メモで決める（HZ-408 の「まだ確かめていないこと」のとおり）。

### 8.2 間隔と監査ログの量

- 読み直しも閲覧なので、1回ごとに監査ログに1件（と相手の印の数）残る（9節）。60秒ごとだと、患者を開いた1つのタブで1時間に60件。端末10台が9時間開き続けても1日5,400件ほどで、監査の連鎖の書き込み（1件の間だけのロック）の負荷として小さい。
- 自動の読み直しは監査ログの対象の種類（9節の `patient_allergies_refresh` など）で、人が開いた閲覧と見分けられる。`bulk_view` の抽出は別々の患者の数で数えるので、同じ患者の読み直しで増えない。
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
- 相手の印のための読み取りは、相手について `OpenAsync` を呼ばない（理由を選ばせない）。返すのは「見える範囲にアレルギーの件があるか」の1つの真偽だけで、相手の患者番号は既に詳細（`patients.md` 5.4節）の印に出ているため。
- 失敗（400）、二重送信の 200、409 は記録しない。拒否（403、範囲の外の件の 404）は `authorization.denied`。

## 10. どう確かめるか

試験の名前と `[Trait("Req", …)]` で、要求のどの条件か・どの危険事象の対策かが分かるようにする。架空の医療機関・患者・職員・薬名（「架空薬A」など）だけを使う。リスクAなので、qa が実装の前に受入テストを書く（`workflow.md`）。下の名前は qa がそのまま使えるように、組み合わせが一意に決まる粒度で決める（決める事項4）。`[Theory]` の試験は、名前と引数の組で1件が決まる。

### 10.1 単体の試験（DBなし）

- `REQ205_9_summary_follows_rule(drug, food, other)`：引数は `present`・`none`・`unconfirmed` の 3×3×3 の27通りすべて（`[Theory]` の27行）。期待値は 5.3節の表から、試験の中に別に書いた表で引く（規則の実装を写さない）。確認日の「最も古い日」も確かめる。
- `REQ205_13_summary_with_hidden_categories_never_reports_whole_none(visible)`：見える分類が食物だけ・薬とその他だけのそれぞれで、見える分類がすべて「なし」なら `none_confirmed_in_visible_scope`。
- 区分の状態の決め方（4.5節の表）：先頭の行の種類と件数の組ごと。
- 入力の検査：原因・病名・薬名が空・空白だけで 400、使えない文字（U+202E・U+200B・U+FEFF・対になっていないサロゲート・タブ）で 400、理由の改行は通る、上限の長さ＋1で 400、コードの欄を送ると 400、`prescriber.kind = institution` で名前なしは 400。

### 10.2 API の試験（実DB、`tests/Zero.Api.Tests/Patients/Background/`）

**REQ-205・REQ-206 の受入条件ごと**（主なもの。名前の頭は `REQ205_<番号>_`・`REQ206_<番号>_`）：

- 1：記録のない患者で3分類とも `unconfirmed`、`overall` が `unconfirmed`。
- 2：「なし」に出どころ・職員・日時が残る／有効な件がある分類で 409 `background-entries-exist`、何も書かれない。
- 3：分類・原因が空で 400／件を足すと前の「なし」が `history` に残り、状態は `present`。
- 4：訂正・取り消しで版が足され `include=history` に前の内容と理由が出る／理由なしの取り消しは 400／最後の件の取り消しで `unconfirmed` に戻る（`none_confirmed` にならない）／`REQ205_4_correction_changing_category_is_rejected_and_writes_nothing`（409 `background-section-immutable`、版・台帳の行数が変わらない）。
- 6：`REQ205_6_staff_kind_scope_is_enforced(role, operation, category)`（`[Theory]`：職種4 × 操作4（作成・訂正・取り消し・なし）× 分類3 の48行。期待は 5.4節の表から：許す・403・404）。医事職員は書く口すべてで 403。
- 7：相手に薬の件がある医師の応答で `allergyPresentInVisibleScope: true`／相手が「未確認」「なし」で `false`／相手が2人で2つ／管理栄養士は相手の薬の件では `false`、食物の件で `true`／相手ごとに `patient.linked_allergy_checked` が相手の患者IDで1件。
- 8：下の HZ-402・HZ-403 の試験。
- 10：監査に書けないとき 503 で本文に件の中身がない（既存の監査の故障の注入を使う）／台帳の件数を DB で直接ずらした（試験の補助で所有者の権限から）とき 500。
- 11：各書き込みの監査の患者IDが書いた行の患者と一致／閲覧の対象の種類が 9節の表のとおり／監査ログとアプリのログに架空の原因・症状・薬名の文字列が現れない。
- 13：`REQ205_13_dietitian_response_is_unchanged_by_drug_and_other(drug, other)`（`[Theory]` の9行：薬・その他を `present`・`none`・`unconfirmed` にして、管理栄養士の 7.1 の応答が `readAt` を除いて1バイトも変わらない）、`REQ205_13_clerk_response_is_unchanged_by_food(food)`（3行）／範囲の外の件の ID の 7.3 が 404 で、存在しない ID の 404 と本文が同じ。
- REQ-206 の5〜7：下の HZ-406 の試験。11：管理栄養士の 7.2・7.3・書く口がすべて 403。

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
| `outside_medication` | なし・なしの変わりない（状態の版） | 作成・取り消し・服用終了・なし・なしの変わりない | 10 |

  （計50行。`staleBy` の後では `operation` がそもそも許されない組（取り消した件の訂正など）も、版の照らしが先なので `version-conflict` を期待する。5.1節の判定の順。）
- `HZ403_operation_does_not_advance_state_version(section, operation)`：訂正と件の変わりない（既往・他院の薬）の後で、区分の `stateEventId` が変わらない。
- `HZ403_concurrent_writes_with_same_version_let_only_one_succeed(scenario)`：同じ版を読んだ2つの要求を同時に送り、片方が 2xx、片方が 409 で、DB に片方だけが残る（同時に20回くり返す）。`scenario` は「なし と 件の作成（同じ分類）」「訂正 と 訂正」「服用終了 と 変わりない」「なし と なし（別の職員）」。台帳・件の版の一意制約を外す変異で落ちることを確かめる。
- `HZ403_duplicate_create_with_same_request_id_creates_one_entry`：同じ `requestId` を続けて2回、同時に2回送り、件が1件で、2回目が 200。中身を変えると 409 `request-id-reused`。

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
| `HZ403_stale_version_is_rejected_and_writes_nothing(outside_medication, …)` | 上の表の26行（古い画面からの服用終了・変わりないの拒み） |

HZ-406 の「確かめている試験」には、上の表の名前を実装の PR で書き入れる（PR #402 の申し送り）。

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

- 帯のまとめの文（`overall` の4つ、`hiddenCategories` あり・なし、読み込めなかった、相手の印あり・相手を読み込めなかった）の単体の試験。
- **HZ-408 の通しの試験**（ブラウザの2つの文脈）：`HZ408_banner_updates_on_trigger(trigger)`（`R1`〜`R5` の5行）。文脈1で患者を開き、文脈2で同じ患者に薬の件を足す／取り消す。文脈1の帯が、決めた契機で変わること、変わるまでは「HH:MM 時点」が出ていること。`R4` は時計を進める（Playwright の時計の操作）。
- `HZ408_banner_shows_stale_warning_when_refresh_fails`：自動の読み直しを失敗させると「読み込めなかった」に替わり、前の状態を出さない。
- HZ-402 の通し（2つのタブで別の患者）は、#309 の形で1本（REQ-205 の8の画面の側：拒まれたときに入力が残り、最新を読み直す）。

### 10.6 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動し、架空の医師・看護師・管理栄養士・医事職員でログインして `curl` で：作成 → 読む → 訂正（分類を変えて 409）→ 取り消し（理由なしで 400）→ 未確認に戻る → なし → 件を足してなしが効力を失う → 古い `stateEventId` のなしが 409。他院の薬で 服用中 → 服用終了 → 未確認 → なし。管理栄養士で薬の件の ID を指して 404、医事職員の書き込みが 403。
- ブラウザで2つの窓から同じ患者を開き、片方で件を足して、もう片方の帯が60秒以内に変わること、タブを切り替えて戻ると変わること。読み直しで自動ロックの時刻が延びないこと（無操作のまま自動ロックが掛かる）。
- 監査ログの検索で、閲覧が対象の種類つきで残り、自動の読み直しが `*_refresh` で見分けられること。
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
| 相手の印のための読み取りが失敗 | 応答全体が失敗する（1つのトランザクション）。画面は自分の状態と、相手ごとの「読み込めなかった」を出す |

ログ：操作の種類・相関ID・問題の種類だけ。患者ID、件の中身、理由、出どころを出さない。

## 12. モジュールの公開する型と、他のモジュールに足すもの

- Patients：この設計の口はすべて HTTP。**他のモジュールに公開するメソッドは足さない**。`IPatientDirectory.GetBannerAsync` など職種を照らさずに患者の情報を返す公開メソッドに、アレルギーの状態を足さない（REQ-205 の13の最後）。M3 の処方の画面は 7.1 の口を画面から呼ぶ。サーバーの中で他のモジュールがアレルギーを読む必要が出たら、そのとき職種の範囲を引数でなく `ICurrentUser` から決める口を設計する。
- Access：`RequireAnyOperation(params Operation[])`（5.4節）。`authorization.md` 3.1節に一文を足す。
- Audit：`IPatientAccessAudit.OpenAsync` に対象の引数（9節）、`AuditAction` と `AuditTargetType` の追加。`audit-integrity-chain.md` 12.3節の一覧も直す。
- 書き出し（ADR-0028）：`tenant-export.md` 4.2節に5表を「v1 の範囲外（#89。M2 の区切りで範囲に足す）」として載せる。

## 13. 画面と操作の流れ

**画面設計担当（ux-designer）に回す**。この節に、次を足してもらう（構造・データ・APIはこの設計メモの 5〜9節を正とし、画面の節を足したら architect が整合を確かめる）。

1. 帯（REQ-204 の5）のアレルギーの表示：`summary` の4つの `overall` と `hiddenCategories`、「読み込めなかった」、「HH:MM 時点」と「読み直せていません」、変わったときの知らせ。`patients-ui.md` 3節の帯2の印の並び（同姓同名、アレルギー、同一人物の疑い、相手のアレルギー）との関係と、相手の印（あり・読み込めなかった）の文。
2. 患者の画面のアレルギーの欄：分類ごとの状態・件・「なし」の確認日と出どころ、作成・訂正・取り消し・なしの操作、職種で範囲の外の分類の表示、履歴。
3. 既往歴・他院の処方薬の欄（患者の画面と診察画面の両方。REQ-206 の4）：服用中と服用終了の分け方、服用終了の件だけのとき服用中の欄を空で出さないこと、最後に確かめた日、「変わりない」・服用終了・なしの操作、管理栄養士の「この職種では表示しない」。
4. 409（`version-conflict`・`background-entries-exist`・`background-section-immutable` など）を受けたときの文と、入力を残したまま読み直す流れ（REQ-205 の8）。
5. 取り消し・服用終了の確かめの重さ（ui-guidelines 5節）。

## 14. 未決事項

- **自動の読み直しの間隔**（60秒）：仮の値。監査ログの量を M4 の性能の確認で見て見直す（8.2節）。
- **アレルギーの件の出どころ**：REQ-205 は件の出どころを求めていない（「なし」だけ）。既往・他院の薬と同じく件にも持つかは、REQ-205 に次に触るときに analyst が決める（足すなら版の表に NULL 可の列を足す移行）。
- **重症度・反応の種類**：持たない（`patient.md` の「外れていたら困る前提」の2）。
- **FHIR への写し**（ADR-0003）：分類は AllergyIntolerance の category（drug → medication、food → food、other → environment か biologic。前提の1）、「なし（確認済み）」は「既知の薬のアレルギーなし」などのコード、他院の薬は MedicationStatement（服用終了は `completed`・`stopped` のどちらか）。M4 の往復変換（#307）で決める。
- **REQ-205 の4の【推測】の位置**：PR #402 の申し送りのとおり、REQ-205 に次に触るときに整える（この設計は変えない）。
- **管理栄養士が既往歴・他院の処方薬を見られないこと**：権限の表の判断で、広げるなら区分3（PR #402 の申し送り）。この設計は今の表に従う。
