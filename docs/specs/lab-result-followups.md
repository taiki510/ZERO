# 検査結果への対応の指示と記録（構造・データ・API）

- チケット：#536（M3-07、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：ADR-0057（この設計メモで決めた、対応の指示を確認の行に結び付けること、状態を列に持たず事実の行から決めること、完了を明示の記録にし誤記の印で戻せること、訂正の印と取消の知らせを既読の行で閉じること、対応の種類を医療機関の一覧に持つこと）。従うもの：ADR-0045（検査結果を Orders に置く。決定4「対応は結び付けの行を指し、取消で外れる」）、ADR-0050（確認の行。決定1の確認の行を対応の根拠にする）、ADR-0016（スキーマをまたぐ外部キーを張らない）、ADR-0023（同じトランザクションで公開メソッドを呼ぶ、ロックの順。決定5）、ADR-0014（行を持つ一覧は使うモジュールの表に）、ADR-0012（監査は業務と同じトランザクション）、ADR-0007（医療機器プログラムに当たりうる機能を分ける）、ADR-0028（書き出しの形の版）
- 土台の設計メモ：`docs/specs/lab-results-import.md`（以下「取り込みメモ」。5.4 の結び付けと取消、6.4 の取消の手順、11節の M3-07 との約束）、`docs/specs/lab-results-review.md`（以下「確認メモ」。5.4 の確認の行、6.7 の取消の知らせ、6.10 の取り込めていない訂正の印、11節の M3-07 との約束）、`docs/specs/care-followup.md`（以下「継続管理メモ」。5.2 の連絡の試みと誤記の印。REQ の `care.md` が「連絡の試みの記録の形をそろえる」としている）、`docs/specs/tenant-export.md`（以下「書き出し」。20.2 の A）、`docs/specs/experience-design.md`（以下「体験の設計」。F-看護-3、F-医師-6、3.2 の業務の組「対応待ちの一覧【M3-07】」、5.2 の X.参照「検査結果」）
- 書いていない共通の決まり（`tenant_id` と行単位のセキュリティ、`tenant_id` を先頭にした一意制約と外部キー、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`、拒否の記録、409 は中身を返さない、冪等キー `requestId`、本文の知らない項目は 400）は取り込みメモ・確認メモ・処方メモ（`docs/specs/prescriptions.md`）5節・6節のとおり
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-07 と3節の共通の受入条件、REQ-605 の1〜4・6（5は #539）、REQ-602 の5、REQ-604 の6の後半、CASE-01-R4 の後半、CASE-03-R3・R5・R6・S1・v4
- この設計メモは約束（データの形、状態、取り違えの防ぎ方、失敗したときの扱い）に絞る。実装の細部（クラスの分け方、照会の書き方）は実装者が決める
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）がこの設計メモに節を足す（13節。画面が読む API とデータの形は 7節）

## 1. 目的と利用場面

医師が確かめた検査結果（報告）ごとに、患者にどう伝えるか（対応）を指示する。看護師・医事職員は、自分の職種の「対応待ち」の一覧から患者に連絡し、連絡の試み（日時・方法・結果）を追記する。伝え終えたら「対応済み」にする。医師が再診の中で説明したときは、その場で「受診時に説明」を対応済みとして記録する。

| 誰が | いつ | 何をする |
| --- | --- | --- |
| 医師 | 結果を確認したとき（CASE-03 の場面2。未確認の一覧 → 結果を開く → 確認済みにする、の続き） | 対応の種類（医療機関が設定する一覧）とメモを指示する |
| 医師 | 再診の診察の中で結果を説明したとき（CASE-01 の場面5、CASE-03 の場面5） | 「受診時に説明」を、その受付で説明したとして対応済みにする。新しく指示してその場で閉じる（CASE-01）か、出ていた指示を閉じる（CASE-03） |
| 看護師・医事職員 | 外来の合間に、対応待ちの一覧から（CASE-03 の場面3） | 電話する。連絡の試みを追記する。つながらなければ対応待ちに残り、何回試したかが分かる |
| 看護師・医事職員・医師 | 伝え終えたとき | 対応済みにする（どう伝えたか・いつ） |
| 医事職員（取り込みの担当） | 結び付けの取消（取り込みメモ 6.4）をしたとき | 何もしない。取消で、その結び付けの対応は「結び付けの取消により中止」になり、担当の職種と指示した医師に知らせが出る |

- 端末：診察室・受付・処置室の PC（1366×768 以上）。看護師は電話の受話器を持ちながら、キーボードとマウスで記録する。患者の前ではない。急ぎは中くらい（その日のうちに連絡する）。
- 危ないこと：
  - 別の患者に電話する、別の患者の結果を伝える（同じ読みの患者、一覧の行の組み替え、結び付けを取り消した結果。CASE-03-S1、HZ-001・HZ-010・HZ-528）
  - 伝えていないのに「対応済み」になる（別の患者の行を閉じる、二度押し、つながっただけで閉じる）
  - 訂正の前の値を伝える、訂正後の値を誰も確かめないまま閉じる（REQ-604 の6）
  - 指示された対応が誰の一覧にも出ない（担当の職種の取り違え、確認済みにしたが指示を出していない、来院しなかった。CASE-03-R6・v4）
  - 結び付けを取り消した結果に基づいて、誤った患者に連絡し続ける・連絡したことに誰も気づかない（REQ-602 の5）
  - ソフトが値から対応を決める、病状を告げる文面を作る（[R-SaMD] F-26。REQ-605 の1・6）

範囲の外：次回の目安と予約がない患者の一覧（REQ-605 の5。#539）、連絡の文面の作成（REQ-605 の6。作らない）、確認の取り下げ（確認メモ 14節の1。15節の3で扱いを書く）、担当の個人への割当・引継ぎ（M5 の継続管理の形。15節の4）、FHIR への変換（11節）。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-605 の1（確かめた結果ごとに、医療機関の一覧の種類とメモ。値から決めない） | 5.1 の `lab_followup_kind`、5.2 の `lab_followup`（確認の行を指す）、6.2（確認済みの報告だけに指示できる）。値を読む規則を持たない（6.2 の注） |
| REQ-605 の2（担当の職種の対応待ちの一覧） | 5.1 の `assignee_role`、6.8 の一覧の `scope=role` |
| REQ-605 の3（対応した日時・方法・結果を追記） | 5.3 の `lab_followup_action`（`attempt`・`completion`）、6.3・6.4 |
| REQ-605 の4（連絡がつかなければ対応待ちに残り、回数が分かる） | 6.1 の状態「連絡がつかず残す」、`attemptCount`（7.1） |
| REQ-605 の6（文面をソフトが作らない） | 文面を作る機能を持たない。メモは医師の自由記述だけ（5.2） |
| REQ-602 の5（取消で対応が止まり「中止」と分かる。担当の職種と指示した医師に知らせる。完了した対応があれば知らせに含める） | 6.1 の状態の決め方（取消の行から読む）、6.7、5.6 の `lab_followup_unlink_ack`、確認メモ 6.7 の知らせを指示した医師に広げる |
| REQ-604 の6の後半（訂正された結果の対応に「結果が訂正された」の印） | 6.6、5.5 の `lab_followup_correction_ack` |
| CASE-01-R4 の後半（「受診時に説明」が、した医師・日時とともに残る） | 6.2 の `completeAtVisit`、6.4 の `explained_at_visit` |
| CASE-03-R3（指示（種類・メモ・日時）と連絡の記録が同じ結果に結び付く） | 5.2・5.3 の外部キー（結び付け・確認・対応の患者が同じ） |
| CASE-03-R5・v4（説明して完了。来なければ対応待ちに残る） | 完了は明示の記録だけ（6.1。予約・来院で自動に閉じない） |
| CASE-03-R6（どの時点でも誰かの一覧に出ている） | 6.8 の一覧の条件。確認済みにして指示を出さなかった報告は、15節の HZ-575 に残る危険として書く |
| CASE-03-S1（連絡の記録は P3 と P3 の結果に結び付き、P3' に移らない） | 5.2・5.3 の複合の外部キー、6.3 の【患者の照合】 |
| 共通の【患者の照合】 | 6.2〜6.7（本文の `patientId`・`encounterId` を、結び付け・対応・受付の患者と照らす）、7節（読みの応答の先頭に患者） |
| 共通：医療機関の分離・認可・監査・書き出し・危険事象 | 5節（行単位のセキュリティ）、7.0 の権限、8節、12節、15節 |

## 3. 比べた案と選んだもの

### 3.1 対応の指示を何に結び付けるか（ADR-0057 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 指示の行は、結び付けを `(tenant_id, link_id, patient_id)` と `(tenant_id, link_id, report_id)` で、根拠の確認を `(tenant_id, review_id, link_id, patient_id)` で指す（取り込みメモ 11節・確認メモ 11節の約束どおり） | 採る。指示の患者は結び付けの患者と DB が同じにし、取消で外れ（6.1）、結び付け直しで引き継がない（REQ-602 の6）。根拠の確認が見た値の版を持つので、訂正の印を時刻の比べでなく版の比べで決められる（6.6） |
| B | 報告だけを指す | 採らない。結び付けを取り消して別の患者に結び付け直すと、前の患者の指示が新しい患者の報告の指示に見える |
| C | 値（版）ごとに指す | 採らない。医師は報告の単位で確かめる（確認メモ 3.1）。項目ごとの指示は画面の手数を増やすだけで、要求にない |

### 3.2 状態をどう持つか（ADR-0057 の決定2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 状態の列を持たない。指示・対応の記録・取り下げ・結び付けの取消の行（すべて追記だけ）から、Orders の中の1つの照会 `LabFollowUpState` で決める | 採る。「結び付けの取消により中止」を、取消の操作（取り込みメモ 6.4。M3-04 の手順）に何も足さずに読める（取り込みメモ 11節の「取消した結び付けの対応を中止と読む」）。確認の状態（確認メモ 5.4）と同じ作り方で、状態と事実が食い違わない。表はすべて追記だけにでき、表の権限で守れる |
| B | 指示の行に `status` の列を持ち UPDATE で移す | 採らない。取消の手順が対応の行を書き換えることになり、取消と対応の記録の同時の操作で食い違いうる。`zero_app` に UPDATE が要り、確定版の表として守れない |
| C | 状態の移り変わりを出来事の行（`status_event`）に持つ | 採らない。中止は取消の行そのものなので、出来事の行を足すと同じ事実を2か所に持つ |

### 3.3 完了の持ち方（ADR-0057 の決定3）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 完了は、対応の記録の種類 `completion` の明示の行。連絡の試み（`attempt`）は結果が「つながった」でも閉じない。誤った完了・誤った試みは、理由つきの誤記の印（`retraction`）で打ち消し、完了を打ち消せば対応は開いた状態に戻る | 採る。CASE-03 は「電話がつながった」の後、受診で説明して完了する（場面3・5）。つながっただけで閉じると、来院しなかったとき（v4）に誰の一覧にも出ない。誤記の印は継続管理メモ 5.2 と同じ形（REQ の `care.md` の「形をそろえる」）。別の患者の行を誤って閉じたとき、戻せないと、その患者の結果が伝わらないまま「対応済み」として残る |
| B | 連絡の試みの結果が「つながった」なら自動で閉じる | 採らない（上の v4） |
| C | 完了を打ち消せない（誤りは医師が指示し直す） | 採らない。誤って閉じた行は「対応済み」のまま残り、指示し直さない限り誰の一覧にも出ない |

### 3.4 訂正の印と取消の知らせを、いつ消すか（ADR-0057 の決定4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 印・知らせは列に持たず、条件と「確かめた」行（既読の行）で決める。確かめるのは対応の担当（担当の職種か医師）が明示の操作で行い、訂正の印は訂正ごとに（新しい訂正でまた付く）。訂正の印がある間は、対応済みにできない | 採る。確認メモの取消の知らせ・取り込めていない訂正の知らせ（5.5・5.7）と同じ形。訂正後の値を誰も確かめないまま閉じる道を作らない（チケットの【推測】の趣旨） |
| B | 対応の詳細を開いた（GET）ら消す | 採らない。読みの口が書き込みを持つことになり、一覧の先読み・別のタブ・自動の読み直しで、人が見ていないのに消える |
| C | 消さない（ずっと出す） | 採らない。印が常に出ると、新しい訂正の印と見分けられなくなる |

### 3.5 対応の種類の一覧の置き場（ADR-0057 の決定5）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | Orders の表 `lab_followup_kind`（検査会社の表 `lab_result_source` と同じ形。管理者が `settings.read`・`settings.update` で登録）。行ごとに符号・名前・扱い（連絡する／受診時に説明）・担当の職種を持ち、符号・扱い・担当の職種は変えない | 採る。ADR-0014 の「行を持つ一覧は使うモジュールの表に」。指示の行から外部キーで指せる。扱いと担当の職種を変えないので、出ている指示が別の職種の一覧へ移らない |
| B | 種類を符号の閉じた集合（CHECK）にし、名前だけを設定に持つ | 採らない。REQ-605 の1は医療機関が一覧を設定する |
| C | 設定（`orders.setting` の JSON）に一覧を持つ | 採らない。指示の行から外部キーで指せず、一覧の項目を消すと指示の意味が分からなくなる |

## 4. モジュールと責任

| モジュール | 責任 |
| --- | --- |
| `Zero.Modules.Orders` | 対応の種類・指示・対応の記録・取り下げ・既読の表と規則（5節・6節）、状態の照会 `LabFollowUpState`（6.1）、一覧と患者ごとの読み（7節）、確認メモ 6.7 の取消の知らせを指示した医師に広げる（6.7）、書き出し（12節） |
| `Zero.Modules.Reception` | 変えない。`IEncounterProgress.LockAsync`（受付の行のロックと患者・状態）を使う。受付の診療日を引く公開の読みが今の口になければ、`LockedEncounter` に診療日を足す（実装者が決める。Reception の公開の型の変更として PR に書く） |
| `Zero.Modules.Patients` | 変えない。一覧の患者を見分ける組は `IPatientDirectory.GetBannersAsync`（確認メモ 7.3 と同じ）。`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい口」の表に、実装の PR で 7.3 の行を足す |
| `Zero.Modules.Access` | 変えない。操作 `lab_result.confirm`（医師）と `lab_result.respond`・その見る操作（医師・看護師・管理栄養士・医事職員）は既にある（REQ-701 の「結果への対応の記録」の行。表を変えない）。職員の表示の名前・職種は `IStaffDirectory` |
| `Zero.Modules.Audit` | 監査の操作の種類を足す（8節） |
| web | 画面（13節。`ux-designer` が足す） |

- Records・BillingLink・CareSupport は変えない。対応の記録は記録（SOAP）ではなく、記録の確定・会計連携・受付の状態に関わらない（受付の状態を変えない。6.4 の注）。

## 5. データモデル

すべて `orders` スキーマ。医療機関で分ける表（`IsolatedTables`）に足す。追記だけの表は `OrdersModule.AppendOnlyTables` に足し、書き換え・削除・TRUNCATE をトリガーで拒む。性格 `finalized` の表を足すので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る（lessons「バックエンドとDB」の #259）。移行ファイルは、実装の時点の Orders の最後の移行の後の名前にする（今の main は `20261219010000_NextVisitGuides`、PR #926 が `20261220010000_NutritionRequestCancellationAck` を足す見込み。例：`2026122x010000_LabResultFollowUps`）。

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `lab_followup_kind` | その他（設定） | SELECT、INSERT、UPDATE |
| `lab_followup` | 確定版・保存期間あり | SELECT、INSERT |
| `lab_followup_action` | 確定版・保存期間あり | SELECT、INSERT |
| `lab_followup_withdrawal` | 確定版・保存期間あり | SELECT、INSERT |
| `lab_followup_correction_ack` | 確定版・保存期間あり | SELECT、INSERT |
| `lab_followup_unlink_ack` | 確定版・保存期間あり | SELECT、INSERT |

- トリガーが拒むときの SQLSTATE は Orders の次の空き（今の main では `ZR007`。`OrdersModule.LabFollowUpGuardSqlState` として定数にする）。
- 5.2〜5.6 の BEFORE INSERT のトリガーは、確かめる前に、その報告の勧告ロック（取り込みメモ 6.3 の鍵 `orders.lab-report:<tenant>:<report>`。`LabResultStore` の式と同じ。トリガーとアプリが同じ定数から式を組む）を取る。アプリが先に取っていれば同じトランザクションの中なので待たない。アプリの確かめを通らない道（将来の別の口、試験の直接の INSERT）でも、同時の2つの INSERT が両方通らないようにする（処方の勧告ロック `PrescriptionLockPrefix` の前例）。

### 5.1 対応の種類 `lab_followup_kind`（REQ-605 の1・2）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー |
| `code` | `text` | 非NULL、`CHECK (code ~ '^[a-z][a-z0-9_]{1,31}$')`、`UNIQUE (tenant_id, code)`。変えない |
| `name` | `text` | 非NULL、1〜30文字、空白だけを拒む。制御文字・見えない文字・向きを変える文字（取り込みメモ 4.1 と同じ集合）は境界で拒む。変えてよい |
| `handling` | `text` | 非NULL、`CHECK (handling IN ('contact','explain_at_visit'))`。変えない。`contact`＝担当の職種が連絡する。`explain_at_visit`＝医師が受診の中で説明する（指示してその場で閉じられる。6.2） |
| `assignee_role` | `text` | 非NULL、`CHECK (assignee_role IN ('nurse','clerk','physician'))`。変えない。`CHECK (handling <> 'explain_at_visit' OR assignee_role = 'physician')` |
| `active` | `boolean` | 非NULL。使わなくなった種類は消さずに外す（出ている指示はそのまま） |
| `display_order` | `smallint` | 非NULL、1以上（選ぶ一覧の並び） |
| `updated_at`・`updated_by` | | 非NULL |

- `code`・`handling`・`assignee_role` を変える UPDATE はトリガーで拒む（出ている指示の扱いと担当の一覧を後から変えない。`lab_result_source` の `code`・`format` と同じ）。DELETE は権限で与えない。
- 開発の種まき（`SeedDevelopment…`）で架空の3つを入れる：`explain_at_visit`「受診時に説明」（`explain_at_visit`・`physician`）、`phone`「電話で連絡」（`contact`・`nurse`）、`visit_guidance`「受診の案内」（`contact`・`nurse`）。【推測】：CASE-01・CASE-03 と REQ-605 の要求文に出る3つ。本番の医療機関の一覧は管理者が作る（既定の行をコードに持たない。1件もなければ指示できず、画面は管理者に登録を頼む文を出す。9節）。
- 「次回の受診で説明」は、`explain_at_visit` の種類を、その場で閉じずに指示する形で表す（6.2。種類を分けない）。

### 5.2 対応の指示 `lab_followup`（REQ-605 の1）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー |
| `report_id`・`link_id`・`patient_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, link_id, patient_id) REFERENCES orders.lab_result_link (tenant_id, id, patient_id)`** と **`FOREIGN KEY (tenant_id, link_id, report_id) REFERENCES orders.lab_result_link (tenant_id, id, report_id)`** |
| `review_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, review_id, link_id, patient_id) REFERENCES orders.lab_result_review (tenant_id, id, link_id, patient_id)`**（確認メモ 5.4 の `ak_lab_result_review_link_patient`。根拠の確認は同じ結び付け・同じ患者のものに限る） |
| `kind_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, kind_id) REFERENCES orders.lab_followup_kind` |
| `memo` | `text` | NULL 可、1〜500文字、空白だけを拒む（医師の自由記述。境界で制御文字・見えない文字を拒む） |
| `instructed_by`・`instructed_at` | | 非NULL（指示した医師と日時） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, instructed_by, request_id)` |

- `UNIQUE (tenant_id, id, patient_id)`、`UNIQUE (tenant_id, id, report_id)`、`UNIQUE (tenant_id, id, link_id, patient_id)`（子の行が指示と患者・報告・結び付けを組で指すため）。
- BEFORE INSERT のトリガー（報告の勧告ロックの下）：`link_id` の結び付けに取消の行がないこと。同じ結び付け・同じ種類の開いた指示（6.1 の状態が `pending`・`unreached`）がないこと（6.2 の5の最後の守り）。
- 指示した医師は、根拠の確認をした医師と同じでなくてよい（確認メモ ADR-0050 の決定3：確認は医師なら誰でもできる。別の医師の確認を見て指示する場面がある）。

### 5.3 対応の記録 `lab_followup_action`（REQ-605 の3・4。継続管理メモ 5.2 の `care.contact_attempt` と同じ形）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー |
| `followup_id`・`patient_id` | `uuid` | 非NULL、**`FOREIGN KEY (tenant_id, followup_id, patient_id) REFERENCES orders.lab_followup (tenant_id, id, patient_id)`**。`UNIQUE (tenant_id, followup_id, id)`（誤記の印が同じ指示の行だけを指すため） |
| `entry_kind` | `text` | 非NULL、`CHECK (entry_kind IN ('attempt','completion','retraction'))` |
| `occurred_at` | `timestamptz` | NULL 可（職員が入れる、連絡した・説明した日時） |
| `method` | `text` | NULL 可、`CHECK (method IN ('phone','letter','in_person','explained_at_visit','other'))` |
| `result` | `text` | NULL 可、`CHECK (result IN ('reached','not_reached','message_left','wrong_number','other'))` |
| `encounter_id` | `uuid` | NULL 可（受診時に説明した受付。Reception の行。スキーマをまたぐ外部キーは張らず、書くときに受付の行をロックして照らす。6.4） |
| `note` | `text` | NULL 可、1〜500文字、空白だけを拒む |
| `retracts_action_id` | `uuid` | NULL 可。**`FOREIGN KEY (tenant_id, followup_id, retracts_action_id) REFERENCES orders.lab_followup_action (tenant_id, followup_id, id)`**（同じ指示の行しか指せない）。`CHECK (retracts_action_id IS NULL OR retracts_action_id <> id)`、部分の一意の索引 `(tenant_id, retracts_action_id) WHERE retracts_action_id IS NOT NULL`（同じ行に2度印を付けない） |
| `recorded_by`・`recorded_at` | | 非NULL（記録した職員と日時。DB の `now()`） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, recorded_by, request_id)` |

- 種類ごとの列の組（CHECK。NULL になれる列を含むので、NULL を当てた行で拒まれることを試験で確かめる。lessons「バックエンドとDB」の CHECK と NULL）：
  - `attempt`：`occurred_at`・`method`・`result` が非NULL、`method <> 'explained_at_visit'`、`encounter_id` と `retracts_action_id` が NULL。`method = 'other' OR result = 'other'` なら `note` が非NULL
  - `completion`：`occurred_at`・`method` が非NULL、`result` と `retracts_action_id` が NULL、`(method = 'explained_at_visit') = (encounter_id IS NOT NULL)`。`method = 'other'` なら `note` が非NULL
  - `retraction`：`retracts_action_id`・`note`（誤記の理由）が非NULL、`occurred_at`・`method`・`result`・`encounter_id` が NULL
  - `CHECK (occurred_at IS NULL OR occurred_at <= recorded_at)`（未来の日時を拒む。同じ行の中の比べ）
- 方法・結果の符号は継続管理メモ 5.2 と同じ（`explained_at_visit` だけを足した。医師が受診の中で説明したこと）。画面の言葉は画面の設計が決める。
- BEFORE INSERT のトリガー（報告の勧告ロックの下）：
  - `attempt`・`completion`：指示に取り下げの行がない。指示の結び付けに取消の行がない。打ち消されていない `completion` がない（＝開いている）
  - `retraction`：指す行が `retraction` でない（誤記の印の誤記は、同じ内容を記録し直す。継続管理メモ 5.2 と同じ）。取消・取り下げの後も付けられる（誤りを正しい記録のまま残さない）
- 職員が入れる `occurred_at` の下限：アプリで、指示の `instructed_at` から1日前より前を 400（`occurred-before-instruction`）にする。【推測】：手で入れる時刻は分の単位の誤差があり、指示の時刻ちょうどで切ると正しい記録を拒む。DB の CHECK・書き出しの取り込みの確かめにはしない（別々のトランザクションの時刻の比べにしない。lessons「全員」の #926 の教訓）。

### 5.4 指示の取り下げ `lab_followup_withdrawal`（医師が誤った指示を取り下げる）

`tenant_id`、`followup_id`（主キー `(tenant_id, followup_id)`）、`patient_id`（**`FOREIGN KEY (tenant_id, followup_id, patient_id) REFERENCES orders.lab_followup (tenant_id, id, patient_id)`**）、`reason`（非NULL、1〜500文字、空白だけを拒む）、`withdrawn_by`・`withdrawn_at`、`request_id`（非NULL、`UNIQUE (tenant_id, withdrawn_by, request_id)`）。

- BEFORE INSERT のトリガー（報告の勧告ロックの下）：打ち消されていない `completion` がない、結び付けに取消の行がない（閉じた・止まった指示は取り下げない。状態を1つに決めるため）。
- 取り下げは、種類・メモの誤り、指示の重なりを直すためのもの。直すときは取り下げてから指示し直す（指示の行を書き換えない）。

### 5.5 訂正の印の確かめ `lab_followup_correction_ack`（REQ-604 の6の後半）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`followup_id`・`correction_id` | `uuid` | 主キー `(tenant_id, followup_id, correction_id)` |
| `report_id`・`patient_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, followup_id, report_id) REFERENCES orders.lab_followup (tenant_id, id, report_id)`**、**`FOREIGN KEY (tenant_id, correction_id, report_id) REFERENCES orders.lab_report_correction (tenant_id, id, report_id)`**（確認メモ 5.2 の `ak_lab_report_correction_report`。その報告の訂正だけ）、**`FOREIGN KEY (tenant_id, followup_id, patient_id) REFERENCES orders.lab_followup (tenant_id, id, patient_id)`** |
| `acked_by`・`acked_at` | | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, acked_by, request_id)` |

### 5.6 取消の知らせの確かめ `lab_followup_unlink_ack`（REQ-602 の5。担当の職種への知らせ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`followup_id` | `uuid` | 主キー `(tenant_id, followup_id)`（指示ごとに1回。担当の職種の誰か1人が確かめれば閉じる） |
| `link_id`・`patient_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, link_id, patient_id) REFERENCES orders.lab_result_unlink (tenant_id, link_id, patient_id)`**（取り消された結び付けに限る。確認メモ 5.5 の `ak_lab_result_unlink_patient`）、**`FOREIGN KEY (tenant_id, followup_id, link_id, patient_id) REFERENCES orders.lab_followup (tenant_id, id, link_id, patient_id)`** |
| `note` | `text` | NULL 可、1〜500文字（患者への訂正の連絡が要るかの判断など） |
| `acked_by`・`acked_at` | | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, acked_by, request_id)` |

- 指示した医師への知らせは、この表でなく、確認メモの `lab_result_unlink_ack`（職員ごと）で閉じる（6.7。確認メモ 11節の「表を変えずに相手の決まりを足す」）。

## 6. 規則と手順

### 6.1 状態（列に持たず、`LabFollowUpState` で決める）

上から順に当てはめ、最初に当たったものを状態とする。

| 状態（符号） | 画面の意味 | 条件 |
| --- | --- | --- |
| 対応済み `completed` | 伝え終えた | 打ち消されていない `completion` がある |
| 取り下げ `withdrawn` | 医師が取り下げた | 取り下げの行がある |
| 結び付けの取消により中止 `stopped_by_unlink` | 結果がこの患者のものでなかった。対応を続けない | 指示の結び付けに取消の行がある |
| 連絡がつかず残す `unreached` | 開いている。最後の連絡がつかなかった | 打ち消されていない `attempt` が1つ以上あり、そのうち `occurred_at`（同じなら `recorded_at`）が最も新しいものの `result` が `not_reached`・`message_left`・`wrong_number` |
| 対応待ち `pending` | 開いている | 上のどれにも当たらない（試みがない、最後の試みが `reached`・`other`） |

- 「開いている」は `pending` と `unreached`。新しい試み・完了・取り下げを足せるのは開いているときだけ（5.3・5.4 のトリガー）。
- `completed` を `stopped_by_unlink` より先に置く：トリガーが取消の後の完了を拒むので、完了がある指示は、完了の後に結び付けが取り消されたものだけ。それは「対応済み（後で結び付けが取り消された）」と読み、7.1 の `linkUnlinked` の印で出す（REQ-602 の5の「既に完了した対応があれば、その旨が知らせに含まれ」）。完了を打ち消すと、取消があれば `stopped_by_unlink` に、なければ開いた状態に戻る。
- `withdrawn` を `stopped_by_unlink` より先に置く：取り下げの後に結び付けが取り消されても、医師が既に対応をやめた指示なので、状態は取り下げのままにする（`linkUnlinked` の印は付く）。取り下げの前に患者に連絡していた（つながった試みがある）なら、取消の知らせには出す（6.7 の知らせの条件は状態でなく「取消があり、中止か、患者に連絡した事実がある」で決める）。
- 状態の移り変わり（矢印は、その行を足す操作）：

```
（指示）→ pending ─試み（不通）→ unreached ─試み（つながった）→ pending
   │  └──────────── 完了 ──────────────┐
   │  pending・unreached ── 完了 ──→ completed ──完了の誤記の印──→ pending / unreached / stopped_by_unlink
   │  pending・unreached ── 取り下げ → withdrawn（終わり）
   └  どの状態でも ── 結び付けの取消（取り込みメモ 6.4）→ completed・withdrawn はそのまま（印つき）、開いた状態は stopped_by_unlink（終わり）
```

- `attemptCount`：打ち消されていない `attempt` の数（REQ-605 の4）。`lastAttempt`：その中で最も新しいものの日時・方法・結果。
- 結び付け直した報告（新しい結び付け）には指示がない。前の結び付けの指示は前の患者の側に `stopped_by_unlink` として残る（REQ-602 の6、HZ-528）。

### 6.2 指示する（`POST /api/lab-reports/{reportId}/follow-ups`。REQ-605 の1。共通の【患者の照合】）

本文：`requestId`、`patientId`（画面に出ている患者）、`linkNo`、`reviewId`（画面が出していた、根拠の確認）、`resultIds`（画面が出していた今の値の ID の一覧）、`kindId`、`memo`（NULL 可）、`encounterId`（NULL 可。診察画面から指示するときの開いている受付）、`completeAtVisit`（真偽。真のとき `occurredAt`（NULL なら DB の `now()`）と `note` を足してよい）。

1. 権限 `lab_result.confirm`（医師）。報告を読む（見えなければ 404）。`encounterId` があれば `LockAsync(受付)`（見えなければ 404）。報告の勧告ロック。**以下はロックの下で読み直して確かめる。**
2. 冪等キー：同じ職員・同じ `requestId` の指示があれば、その行の報告・患者・結び付け・確認・種類・メモ・`completeAtVisit` の有無（あれば完了の行の受付）を今回のパス・本文と比べ、すべて同じなら 200 で同じ結果、1つでも違えば 409 `request-id-reused`（何も書かない。前の指示の中身は返さない）。状態の確かめ（3以降）より先に見る（取消の後の送り直しでも 200 を返すため。lessons「設計メモ・調査」の冪等キーの順）。
3. 生きている結び付けがなければ 409 `lab-report-not-linked`。`linkNo` が生きている結び付けの番号でなければ 409 `lab-report-link-conflict`。
4. 本文の `patientId` が生きている結び付けの患者でなければ **409 `lab-result-context-mismatch`**（拒否の記録と監査 denied。何も書かない）。`encounterId` があり、その受付の患者が結び付けの患者でなければ同じく 409 `lab-result-context-mismatch`。受付が取消されていれば 409 `encounter-cancelled`。
5. 確認の状態（確認メモ 5.4）が「確認済み」でなければ 409 `lab-report-not-reviewed`（未確認・訂正で未確認に戻った報告には指示できない。「確かめた結果ごとに」）。`resultIds` の集合が今の値の集合と違えば 409 `lab-report-changed-since-view`。`reviewId` が、その結び付けの確認で、かつ今の値をすべて含む確認でなければ 409 `lab-report-changed-since-view`（画面が出していた確認が今の値の根拠でない）。同じ結び付け・同じ種類の開いた指示があれば 409 `lab-followup-already-open`（二重の指示を止める。種類が違えば並べて出せる）。
6. 種類が見えない・`active` でなければ 400 `followup-kind-invalid`。`completeAtVisit` が真で、種類の `handling` が `explain_at_visit` でなければ 400 `complete-at-visit-not-allowed`。`completeAtVisit` が真で `encounterId` がなければ 400 `encounter-required`。
7. `completeAtVisit` が真なら、受付の診療日が今日（DB の `now()` の日本の日付）であることを確かめる（違えば 409 `encounter-not-today`。【推測】：受診の中で説明したことを、別の日の受付に結び付けない）。
8. 指示の行を足す。`completeAtVisit` が真なら、同じトランザクションで `completion` の行（`method = 'explained_at_visit'`、`encounter_id` = 本文の受付、`occurred_at`、`note`）を足す。監査 `lab_followup.instructed`（と `lab_followup.completed`）。応答は 201、指示の ID・状態・指示した医師・日時（あれば完了の行）。

- ソフトは値から種類を選ばない・勧めない（REQ-605 の1、[R-SaMD] F-26 と同じ線）。種類の一覧は `display_order` の順に出すだけで、報告の値・基準範囲との比べ・検査会社の印で並びや既定を変えない。画面にも既定の種類を置かない（13節）。
- 確認と指示は別の要求。画面は確かめの窓（確認メモ 13.5）の後に続けて指示を出せるようにする（13節）。確認を取り下げる操作はまだない（15節の3）。

### 6.3 連絡の試みを記録する（`POST /api/lab-followups/{followUpId}/actions`、`entryKind = attempt`。REQ-605 の3・4）

本文：`requestId`、`patientId`、`entryKind`、`occurredAt`、`method`、`result`、`note`。

1. 権限 `lab_result.respond`。指示を読む（見えなければ 404）。報告の勧告ロック。以下はロックの下で確かめる。
2. 冪等キー：同じ職員・同じ `requestId` の記録があれば、その行の指示・患者・種類・中身（`occurredAt`・`method`・`result`・`note`・`encounterId`・`retractsActionId`）を比べ、同じなら 200 で同じ結果、違えば 409 `request-id-reused`。状態の確かめより先。
3. 本文の `patientId` が指示の患者でなければ **409 `lab-result-context-mismatch`**（拒否の記録。何も書かない）。
4. 状態が開いていなければ 409 `lab-followup-not-open`（応答の符号で `completed`・`stopped_by_unlink`・`withdrawn` を分ける：`lab-followup-completed`・`lab-followup-stopped`・`lab-followup-withdrawn`。画面は読み直す）。
5. 中身の検証（5.3 の CHECK と同じ規則を境界で。`occurredAt` が今より後・指示の1日前より前は 400）。
6. 行を足す。監査 `lab_followup.action_recorded`。応答は 201、記録の ID・新しい状態・`attemptCount`。

- 誰が試みてもよい（担当の職種に限らない。REQ-605 の3の「対応した職員」）。記録した職員の職種は応答と一覧に出す。

### 6.4 対応済みにする（同じ口、`entryKind = completion`）

本文：`requestId`、`patientId`、`entryKind`、`occurredAt`、`method`、`note`、`encounterId`（`method = explained_at_visit` のときだけ）。

1. 権限：`method = explained_at_visit` なら `lab_result.confirm`（医師。受診の中で説明できるのは医師）。ほかは `lab_result.respond`。`explained_at_visit` なら `LockAsync(受付)`。報告の勧告ロック。
2. 冪等キー（6.3 の2と同じ）。
3. 【患者の照合】：本文の `patientId` が指示の患者でなければ 409 `lab-result-context-mismatch`。`explained_at_visit` のとき受付の患者が指示の患者でなければ同じく 409。受付が取消されていれば 409 `encounter-cancelled`、診療日が今日でなければ 409 `encounter-not-today`。
4. 状態が開いていなければ 409（6.3 の4と同じ符号）。
5. **訂正の印（6.6）があれば 409 `lab-followup-correction-unacknowledged`**（訂正後の値を確かめてから閉じる。何も書かない）。
6. 行を足す。監査 `lab_followup.completed`。応答は 201。

- 対応済みは受付の状態・記録の確定・会計連携に関わらない（受付の状態を変えない。記録（SOAP）に「説明した」と書くのは医師の記録の中身で、対応の記録とは別。CASE-01 の場面5は両方を残す）。
- 予約・来院・記録の確定で自動に閉じない（CASE-03-v4：来院しなければ開いたまま）。

### 6.5 誤記の印・取り下げ

- 誤記の印（同じ口、`entryKind = retraction`。本文：`requestId`、`patientId`、`retractsActionId`、`note`（理由。必須））：権限 `lab_result.respond`。ただし打ち消す行が `completion` で `method = explained_at_visit` なら `lab_result.confirm`。冪等キー → 【患者の照合】（409 `lab-result-context-mismatch`）→ `retractsActionId` が同じ指示の行でなければ 404、`retraction` の行なら 422 `not-an-action`、既に印があれば 409 `already-retracted`。取消・取り下げの後も付けられる。監査 `lab_followup.action_retracted`。完了を打ち消したら、応答の新しい状態で開いた状態に戻ったことを返す。
- 取り下げ（`POST /api/lab-followups/{followUpId}/withdrawal`。本文：`requestId`、`patientId`、`reason`）：権限 `lab_result.confirm`。報告の勧告ロック → 冪等キー → 【患者の照合】→ 開いていなければ 409（6.3 の4の符号）。監査 `lab_followup.withdrawn`。指示した医師でなくても取り下げられる【推測】：指示した医師が不在でも誤った指示を直せるようにする（確認が医師なら誰でもできるのと同じ。ADR-0050 の決定3）。

### 6.6 「結果が訂正された」の印（REQ-604 の6の後半）

1. **印の条件**（`LabFollowUpCorrectionMark` の1か所で決める）：指示の報告の今の値（確認メモ 6.3 の今の値）のうち、指示の根拠の確認（`review_id`）の確認の項目にないものが1つ以上ある（訂正で値の版が増えた・項目が足された）。かつ、その報告の「値を変えた最新の訂正」（`lab_report_correction` のうち `changed_item_count + added_item_count > 0` で `revision_no` が最大のもの）について、この指示の確かめの行（5.5）がない。
2. 指示を出した後に訂正が入れば印が付く。指示の前に入った訂正は、確認し直さないと指示できない（6.2 の5）ので、根拠の確認がその値を含み、印は付かない。確かめた後にさらに訂正が入れば、最新の訂正が変わるので印がまた付く。
3. 印はどの状態の指示にも付く（`completed` を含む。伝えた後に値が変わったなら、伝え直しが要るかを担当が判断する）。ただし `withdrawn` は一覧に出さない（印は詳細にだけ出す）。
4. **確かめ**（`POST /api/lab-followups/{followUpId}/correction-acks`。本文：`requestId`、`patientId`、`correctionId`（画面が出していた最新の訂正の ID）、`resultIds`（画面が出していた今の値の ID））：権限 `lab_result.respond`。報告の勧告ロック → 冪等キー（同じなら 200、違えば 409 `request-id-reused`）→ 【患者の照合】（409 `lab-result-context-mismatch`）→ 職員の職種が指示の種類の `assignee_role` か医師でなければ 403 `not-assignee` → `correctionId` が1の最新の訂正でない、または `resultIds` が今の値の集合でなければ 409 `lab-report-changed-since-view` → 既に確かめの行があれば 200（二重に書かない）→ 行を足す。監査 `lab_followup.correction_acked`。
5. 確かめは「訂正後の値を見た」ことだけを記録し、状態を変えない。開いた指示はそのまま対応を続け、閉じた指示で伝え直しが要るなら、医師が新しく指示する（6.2。前の指示は閉じているので `lab-followup-already-open` にならない）。
6. 訂正で報告が「未確認（訂正あり）」に戻ることは確認メモ 6.6 のとおり（医師の一覧に出る）。対応の印はそれと別で、対応の担当の一覧に出る（同じ訂正を、確認する医師と対応の担当の両方が知る）。
7. 取り込めていない訂正の印（確認メモ 6.10 の `blockedCorrection`）は、対応の一覧・詳細にも同じ照会から出す（読むだけ。確かめ・完了を止めない。値は前の改訂のまま、という意味を担当にも見せる）。

### 6.7 結び付けの取消と対応（REQ-602 の5）

- 取消の手順（取り込みメモ 6.4）は変えない。取消の行ができると、その結び付けの指示は 6.1 で `stopped_by_unlink`（完了していたものは `completed` のまま `linkUnlinked`）と読まれる。取消と、対応の記録・指示は同じ報告の勧告ロックで並ぶ（取消はロックを取る。取り込みメモ 6.4 の1）ので、「取消の後に足された試み・完了・指示」はできない（5.2〜5.4 のトリガーが最後の守り）。
- **`contactedPatient`**：その指示に、打ち消されていない `completion` か、結果が `reached` の打ち消されていない `attempt` がある。
- **担当の職種への知らせ**：取り消された結び付けの指示のうち、`stopped_by_unlink` のものと、`contactedPatient` が真のもの（`completed`・`withdrawn` を含む）で、確かめの行（5.6）がないものは、対応の一覧（7.3）の `unlinkNotices[]` に出て、`scope=role` の件数に数える。中身：前の患者（取り消された結び付けの患者）を見分ける組、報告 ID、採取日、項目の名前の並び、種類、指示した医師・日時、そのときの状態（中止か対応済みか）、打ち消されていない試みと完了の一覧（日時・方法・結果・記録した職員）、取消の日時・職員・理由。`contactedPatient` が真の知らせは、患者に誤った結果を伝えた疑いがあるので、画面は目立たせ、訂正の連絡が要るかを判断するよう文で促す（13節）。
- **確かめ**（`POST /api/lab-followups/{followUpId}/unlink-acks`。本文：`requestId`、`patientId`（取り消された結び付けの患者）、`note`）：権限 `lab_result.respond`。報告の勧告ロック → 冪等キー → 取消の行がなければ 404 → 【患者の照合】（409 `lab-result-context-mismatch`）→ 職員の職種が `assignee_role` か医師でなければ 403 `not-assignee` → 既にあれば 200 → 行を足す。監査 `lab_followup.unlink_acked`。【推測】：担当の職種の誰か1人が確かめれば閉じる。担当は職種の単位（REQ-605 の2）で、個人の割当がないため。
- **指示した医師への知らせ**：確認メモ 6.7 の `unlinkNotices`（医師の未確認の一覧の応答）の「知らせる相手」に、「取り消した結び付けを指す指示を出した医師」を足す（確認した医師でなくても）。知らせの中身に `followUps[]`（その結び付けの指示ごとに、種類・状態・`contactedPatient`）を足す。既読（確認メモ 7.6）の 403 `not-reviewer` の条件を「その結び付けで確認した医師でも、その結び付けに指示を出した医師でもない」に広げる（`lab_result_unlink_ack` の表は変えない。確認メモ 11節の約束どおり）。
- 取り消した報告を別の患者に結び付け直しても、前の指示は移らない（新しい結び付けには指示がない）。正しい患者への対応は、正しい患者の側で医師が確認し直してから指示する（REQ-602 の6）。

### 6.8 対応の一覧（REQ-605 の2・4。CASE-03-R6）

`GET /api/lab-followups?scope=role|instructed|all&include=open|attention|closed&limit=`

- `scope=role`：指示の種類の `assignee_role` が読む職員の職種のもの（医師は `physician` の種類）。`scope=instructed`：読む医師が指示したもの（医師だけ）。`scope=all`：医療機関のすべて。
- `include=open`（既定）：開いている指示（`pending`・`unreached`）と、確かめを待つもの（訂正の印のあるもの（6.6。閉じたものを含む）、担当の職種の確かめのない `unlinkNotices`（6.7））。`include=closed`：`completed`・`withdrawn`・確かめ済みの `stopped_by_unlink`（期間の絞り込み `from`・`before` は `instructed_at` の日本の日付）。
- 行の並び：訂正の印・取消の知らせのあるものを先に、その中で `instructed_at` の古い順。【推測】：「何かが変わった」ものを先に見せ、ほかは待たせた順にする。値・検査会社の印で並べない（6.2 の注と同じ。どの結果を急ぐかは医師が種類とメモで指示する）。
- 件数（`totalCount`。上限で切った後も全体の数）、`correctionMarkCount`、`unlinkNoticeCount` を先頭に出す。
- 一覧から消えるのは、閉じて（`completed`・`withdrawn`）印も知らせもないものと、確かめた `stopped_by_unlink` だけ。来院しなかった・連絡がつかないものは開いたまま残る（CASE-03-v4、REQ-605 の4）。

### 6.9 患者ごとの読み（X.参照「検査結果」・検査結果の画面・対応の詳細）

- `GET /api/patients/{patientId}/lab-followups?include=` は、その患者のすべての指示（取り下げ・中止を含む。`include` で絞る）を、報告ごとにまとめて返す。患者の結果の表（確認メモ 7.1）の `reports[]` の各報告にも、その報告の生きている結び付けの指示の要約（ID・種類・状態・印）を足す（X.参照で、報告ごとに「対応：電話で連絡（連絡がつかず残す・2回）」のように出すため。確認済みで指示のない報告は `followUps: []` で、画面は「対応の指示なし」と出す。HZ-575）。
- 取り消した結び付けの指示は、前の患者の患者ごとの読みに `stopped_by_unlink` として出る（結果の値は出さない。報告 ID・採取日・項目の名前の並びだけ。前の患者の側に結果を残さない約束（確認メモ 6.3・HZ-528）を守りつつ、その患者に連絡した事実は残す）。

## 7. API

### 7.0 権限

| 操作 | 権限（REQ-701 の行） |
| --- | --- |
| 指示・受診時に説明（`explained_at_visit` の完了とその誤記の印）・取り下げ | `lab_result.confirm`（医師。「検査結果の確認」の行。指示は確かめた結果に対して医師が決めること。REQ-605 の1） |
| 試み・ほかの方法の完了・誤記の印・訂正の印の確かめ・取消の知らせの確かめ | `lab_result.respond`（医師・看護師・管理栄養士・医事職員。「結果への対応の記録」の行）。確かめは担当の職種か医師に限る（6.6 の4・6.7） |
| 一覧・件数・詳細・患者ごとの読み | `lab_result.respond` の見る操作 |
| 種類の一覧（選ぶため） | `lab_result.confirm` |
| 種類の登録・変更 | `settings.read`・`settings.update`（管理者。`lab_result_source` と同じ） |

- REQ-701 の表・`PermissionTable` は変えない。管理栄養士は表のとおり記録できる（担当にはならない：`assignee_role` に管理栄養士がない）。
- 患者ごとの読み（7.2・7.4）は応答の先頭に `patientId` を置き、`IPatientAccessAudit.OpenAsync` を通す。書き込みの 409 は中身を返さない。

### 7.1 指示の中身（読みの応答に共通）

`followUpId`、`patientId`、`reportId`、`linkNo`、`reviewId`、種類（`kindId`・`code`・`name`・`handling`・`assigneeRole`）、`memo`、指示した医師（ID・表示の名前）・`instructedAt`、`state`（6.1 の符号）、`attemptCount`、`lastAttempt`（日時・方法・結果・記録した職員）、完了（日時・方法・受付 ID・記録した職員）、取り下げ（日時・職員・理由）、`linkUnlinked`（取消の日時・職員・理由。なければ null）、`correctionMark`（6.6。最新の訂正の ID・取り込みの日時・訂正で変わった項目の名前。なければ null）、`blockedCorrection`（確認メモ 6.10）、`unlinkAcked`（確かめた職員・日時）。詳細（7.4）だけに、対応の記録の全件（誤記の印の付いた行は印の理由・職員・日時つき）と、指示のときの値（根拠の確認の項目の版）と今の値の並べ（訂正の印があるとき）を足す。

### 7.2 一覧

| API | 内容 |
| --- | --- |
| 7.2 `GET /api/patients/{patientId}/lab-followups?include=` | 6.9 |
| 7.3 `GET /api/lab-followups?scope=&include=&limit=` | 6.8。行は 7.1 の要約（記録の全件は持たない）に、**患者を見分ける組**（確認メモ 7.3 と同じ名前・同じ形：`patientId`、`patientNumber`、`name`、`nameKana`、`birthDate`、`age`、`sex`、`hasSameKana`、`hasActiveIdentityLink`。行に平たく並べる）、報告の採取日・検査会社の名前・項目の名前の並びを足す。組み立ては確認メモ 7.3 の (1)〜(4) と同じ（患者 ID をまとめて `GetBannersAsync`、患者 ID を鍵に行の中でだけ組む、欠けたら応答全体を失敗、ログに出さない。HZ-010）。値そのものは出さない（行を開いて詳細で見る）。`unlinkNotices[]`（6.7）を付け、そこにも患者を見分ける組を置く |
| 7.3a `GET /api/lab-followups/count` | `{ role, instructed, all, correctionMarks, unlinkNotices }`（体験の設計の左の列の件数。読めないときは画面が「（件数を読み込めません）」） |
| 7.4 `GET /api/patients/{patientId}/lab-followups/{followUpId}` | 指示の詳細（7.1 の全部）。先頭に `patientId`。指示の患者がパスの患者でなければ 404（別の患者の指示を、開いている患者の画面に出さない） |

- 7.3 は `OpenAsync` を呼ばずに識別情報を返すので、実装の PR で `patients.md` 5節の表に行を足す（返す範囲：対応の一覧に出る患者の組。呼ばない理由：複数の患者の一覧で、開いた時点で 7.4 が残す。監査：`lab_followups.viewed`（件数・scope・include）。`unlinkNotices` に出た前の患者ごとに `patient.viewed` を残す。lessons「設計メモ・調査」の一覧の識別の欄の教訓）。

### 7.5 書き込み

| API | 内容 |
| --- | --- |
| `POST /api/lab-reports/{reportId}/follow-ups` | 6.2 |
| `POST /api/lab-followups/{followUpId}/actions` | 6.3・6.4・6.5（`entryKind` で分ける） |
| `POST /api/lab-followups/{followUpId}/withdrawal` | 6.5 |
| `POST /api/lab-followups/{followUpId}/correction-acks` | 6.6 の4 |
| `POST /api/lab-followups/{followUpId}/unlink-acks` | 6.7 |
| `GET /api/lab-followup-kinds` | 使っている種類（`active`）を `display_order` の順に（医師が選ぶ） |
| `GET/POST/PUT /api/admin/lab-followup-kinds` | 種類の一覧・登録・名前と `active` と `display_order` の変更（5.1） |

## 8. 監査

| 符号 | いつ | 中身（患者の情報の文字・メモ・理由は入れない） |
| --- | --- | --- |
| `lab_followup.instructed` | 6.2 | 指示 ID（対象）、患者 ID |
| `lab_followup.completed` | 6.2 の `completeAtVisit`、6.4 | 指示 ID、患者 ID（方法・受付は記録の行にある） |
| `lab_followup.action_recorded` | 6.3 | 指示 ID、患者 ID |
| `lab_followup.action_retracted` | 6.5 | 指示 ID、患者 ID |
| `lab_followup.withdrawn` | 6.5 | 指示 ID、患者 ID |
| `lab_followup.correction_acked`・`lab_followup.unlink_acked` | 6.6・6.7 | 指示 ID、患者 ID |
| `lab_followups.viewed` | 7.3 | 件数、scope、include |
| 既存の `patient.viewed` | 7.2・7.4、7.3 の `unlinkNotices` に出た前の患者 | 患者 ID |
| 拒否の記録（denied） | 6.2〜6.7 の `lab-result-context-mismatch`、403 | 操作、職員、対象の ID |
| `lab_followup_kind.created`・`updated` | 7.5 の管理 | 種類 ID |

- 監査の行は中身の列を持たない（REQ-704 の2）。方法・結果・メモ・理由は 5節の追記だけの表に残る（lessons「設計メモ・調査」の「操作の記録に残る」の教訓）。監査の操作の種類を `AuditAction` と `docs/specs/audit-integrity-chain.md` 12節の一覧に足す。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 画面の患者と指示・結び付け・受付の患者が違う（患者の切り替えの遅れ、一覧の行の取り違え、古い画面） | 409 `lab-result-context-mismatch`。何も書かない。拒否の記録 |
| 未確認・訂正で未確認に戻った報告に指示する | 409 `lab-report-not-reviewed`。画面は確認を促す |
| 画面を出した後に訂正が届いた（指示・訂正の確かめ） | 409 `lab-report-changed-since-view`。画面は読み直す |
| 画面を出した後に結び付けが取り消された・結び直された | 指示は 409 `lab-report-not-linked`・`lab-report-link-conflict`。記録は 409 `lab-followup-stopped` |
| 同じ結び付け・同じ種類の開いた指示がある | 409 `lab-followup-already-open` |
| 閉じた・止まった・取り下げた指示に試み・完了を足す | 409 `lab-followup-completed`・`lab-followup-stopped`・`lab-followup-withdrawn` |
| 訂正の印を確かめずに対応済みにする | 409 `lab-followup-correction-unacknowledged`。画面は詳細で訂正後の値を見せて確かめさせる |
| 医師でない職員が指示・受診時に説明・取り下げをする | 403。拒否の記録 |
| 担当の職種でも医師でもない職員が印・知らせを確かめる | 403 `not-assignee` |
| 二重送信（同じ `requestId`） | 200 で同じ結果。行は1つ |
| 同じ `requestId` で別の報告・別の指示・別の患者・別の中身 | 409 `request-id-reused`。何も書かない。前の操作の中身は返さない |
| 種類が1件も登録されていない・選んだ種類を外した | 指示は 400 `followup-kind-invalid`。画面は管理者に登録を頼む文を出す |
| 「受診時に説明」を、別の患者の受付・取消した受付・別の日の受付で記録する | 409 `lab-result-context-mismatch`・`encounter-cancelled`・`encounter-not-today` |
| 連絡がつかないまま日が過ぎる | `unreached` で一覧に残り、`attemptCount` が増える。日数で目立たせる設定は作らない（15節の5） |
| 来院しなかった（CASE-03-v4） | 指示は開いたまま一覧に残る（完了は明示の記録だけ） |
| 指示した医師・確認した医師が退職した | 指示は担当の職種の一覧に残り、取り下げは医師なら誰でもできる（6.5）。指示した医師への取消の知らせは読まれないことがある（確認メモ 14節の4 と同じ残る危険） |
| 結び付けの取消と対応の記録が同時に届く | 報告の勧告ロックで並ぶ。取消が先なら記録が 409 `lab-followup-stopped`、記録が先なら記録は残り、取消の知らせにその記録が入る |
| 訂正と対応済みが同時に届く | 訂正の取り込みは報告の勧告ロックを取る（確認メモ 6.4 の4）。訂正が先なら完了は 409 `lab-followup-correction-unacknowledged`、完了が先なら完了の後に印が付き、一覧に出る |
| 別の医療機関の指示・報告の ID | 404（行単位のセキュリティ） |

## 10. どう確かめるか

### 10.1 受入テストの観点（qa が実装より先に書く土台。名前に `LF-xx` と受入条件を入れる）

重要な受入条件（患者の識別、状態の移り変わり、失敗したときの扱い）ごとに置く。

| 番号 | 受入条件 | 確かめること |
| --- | --- | --- |
| LF-1 | REQ-605 の1 | 医師が確認済みの報告に、種類とメモを指示できる。指示した医師・日時・種類・メモ・根拠の確認が残る。看護師・管理栄養士・医事職員は 403。応答・種類の一覧の並びが、報告の値・基準範囲との比べ・検査会社の印で変わらない（同じ種類の一覧を、値の違う2つの報告で読み比べる）。既定の種類を返さない |
| LF-2 | REQ-605 の1 | 未確認の報告・訂正で未確認（訂正あり）に戻った報告への指示は 409 `lab-report-not-reviewed`。`resultIds`・`reviewId` が今の値と合わないと 409 `lab-report-changed-since-view`。同じ種類の開いた指示があると 409 `lab-followup-already-open`、違う種類は通る |
| LF-3 | CASE-01-R4 の後半 | 医師が診察中の P1 の受付で「受診時に説明」を `completeAtVisit` で指示すると、指示と完了（`explained_at_visit`・受付・医師・日時）が1つのトランザクションでできて `completed`。扱いが `contact` の種類では 400、受付なしは 400、別の患者の受付は 409 `lab-result-context-mismatch`、取消した受付は 409、前の日の受付は 409 `encounter-not-today`。どの失敗でも指示も完了もできていない |
| LF-4 | REQ-605 の2 | 看護師の種類の指示は看護師の `scope=role` に出て医事職員の `scope=role` に出ない。医事職員の種類は逆。医師の種類は医師の `scope=role` に出る。`scope=instructed` に指示した医師の分だけが出る。件数（7.3a）が一覧と一致する |
| LF-5 | REQ-605 の3・4 | 看護師が不通の試みを2回記録すると `unreached`・`attemptCount = 2` で一覧に残る。つながった試みで `pending` に戻り、閉じない。完了で `completed` になり `include=open` から消える。記録した職員・日時・方法・結果が全件残る |
| LF-6 | 状態の移り変わり | 完了を誤記の印で打ち消すと開いた状態に戻り一覧に再び出る。試みの誤記の印は `attemptCount` から外れる。誤記の印の誤記は 422、二度の印は 409。取り下げで `withdrawn`、閉じた指示の取り下げは 409。DB の試験：閉じた指示・取り下げた指示・取り消された結び付けの指示に試み・完了の行を直接 INSERT するとトリガーが `ZR007`（次の空き）で拒み、完了が2つ生きる INSERT も拒む |
| LF-7 | REQ-602 の5 | 開いた指示（`pending`・`unreached`）がある結び付けを医事職員が取り消すと、指示は `stopped_by_unlink` になり（消えない）、担当の職種の一覧の `unlinkNotices` に前の患者の組つきで出て、確かめるまで残る。完了した指示は `completed` のまま `linkUnlinked` が付き、知らせに `contactedPatient = true` で出る。指示した医師（確認した医師と別の医師にする）の未確認の一覧の `unlinkNotices` に `followUps[]` つきで出て、既読にできる（確認も指示もしていない医師は 403）。取消の後の試み・完了・指示は 409。取り下げた後に取り消した指示は `withdrawn` のままで、取り下げの前のつながった試みがあれば知らせに出て、なければ出ない |
| LF-8 | REQ-602 の6 | 取り消した報告を P2 に結び付け直すと、P2 の側に指示はなく、P1 の側に `stopped_by_unlink` が残る。P2 で確認し直して指示すると、新しい指示が P2 に結び付く。P1 の患者ごとの読みに結果の値が出ない |
| LF-9 | REQ-604 の6の後半 | 指示の後に1項目の訂正を取り込むと `correctionMark` が付き、一覧の先頭に出る。印のある開いた指示の完了は 409 `lab-followup-correction-unacknowledged`。担当の職種の職員が確かめると印が消え、完了できる。担当でない職種（看護師の種類を医事職員が）は 403。もう一度訂正すると印がまた付く。完了した指示にも印が付く。値の変わらない再報告（確認メモ 6.4 の5）では印が付かない。指示の前に入った訂正では付かない |
| LF-10 | 共通の【患者の照合】 | 指示・試み・完了・誤記の印・取り下げ・2つの確かめのそれぞれで、別の患者の `patientId` を送ると 409 `lab-result-context-mismatch`、何も書かれず拒否の記録が残る。DB の試験：結び付けと違う患者・違う報告の指示、別の結び付けの確認を根拠にした指示、指示と違う患者の記録・取り下げ・確かめ、別の報告の訂正を指す確かめ、取り消されていない結び付けを指す取消の確かめを直接 INSERT すると外部キーが拒む |
| LF-11 | CASE-03-S1 | 同じ読みの P3・P3' で、P3 の結果の指示と連絡の記録・完了が P3 だけに結び付き、P3' の一覧・患者ごとの読み・件数が変わらない。一覧の各行の患者 ID・患者番号・氏名・カナ・生年月日が同じ患者の組で、報告と患者の組が結び付けの組と同じ（HZ-010） |
| LF-12 | 冪等キー | 指示・記録・取り下げ・確かめのそれぞれで、二重送信（同時を含む）は 200 で行が1つ。同じ `requestId` で別の報告・別の指示・別の患者・別の中身は 409 `request-id-reused` で何も書かず、前の中身を返さない。取消の後の送り直しも 200（冪等キーを状態より先に見る） |
| LF-13 | 医療機関の分離 | 別の医療機関に同じ受付番号・同じ種類の符号の報告と指示を作っても、7.2〜7.4・件数に出ず、書き込みは 404（`TenantIsolation` の場合に足す） |
| LF-14 | 認可 | 7.0 の表を REQ-701 の表と `PermissionTable` に照らす。管理者は種類を登録でき、診療の操作は 403 |
| LF-15 | CASE-03-R5・R6・v4 | 確認 → 指示 → 不通 → つながった → 受診時に説明して完了、の各時点で、報告が「未確認」「対応待ち」「対応済み」のどれかとして一覧（確認メモ 7.3 か、この設計メモの 7.3。対応済みは `include=closed`）に出る。来院しなかった（予約が来院せず）場合は開いたまま一覧に残る |
| LF-16 | 種類の設定 | 符号・扱い・担当の職種を変える UPDATE はトリガーが拒む。名前を変えても出ている指示の担当の一覧は変わらない。`active` を外した種類は選べず（400）、出ている指示はそのまま一覧に残る |
| LF-17 | 順番を変えても成り立つ（`design-and-verification.md` 3.5。種を固定） | 指示、試み、完了、誤記の印、取り下げ、訂正の取り込み、訂正の確かめ、結び付けの取消、結び付け直し、別の患者を名乗る操作を乱数で並べ、操作ごとに「指示・記録の患者＝結び付けの患者」「生きている完了は指示ごとに多くて1つ」「取り消された結び付けの指示に、取消の後の試み・完了がない」「印のある開いた指示が完了していない」「状態は 6.1 の表と1つだけ一致する」を確かめる。落ちたら種と操作の列を出す |
| LF-18 | 監査 | 8節の符号が残り、監査の行にメモ・理由・方法の文字が入らない |

わざと壊して試験が落ちるかを見る（主な防御を作るので行う）：6.2 の4（患者の照らし）を外す、6.4 の5（訂正の印で完了を止める）を外す、5.3 の取消の後を拒むトリガーを外す、6.1 で `completed` と `stopped_by_unlink` の順を入れ替える、6.6 の1で「最新の訂正」を「最初の訂正」にする、冪等キーの中身の比べを外す、の6つで、それぞれ LF-10・LF-9・LF-6・LF-7・LF-9・LF-12 が落ちることを、実装の PR の「確かめたこと」に書く。

### 10.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- `scripts/dev-app.sh` で起動し、医事職員で架空のファイルを取り込み、医師Aで確認 → 指示（電話で連絡）を `curl` で通す。看護師で一覧 → 不通の試み → つながった試み → 完了を通し、状態と DB の行を見る。
- 医師Aで P1 の受付を開いた状態で「受診時に説明」を `completeAtVisit` で記録し、別の患者の受付を送って 409 になることを見る。
- 指示の後に訂正を取り込み、看護師の一覧に印が出て、完了が 409、確かめた後に完了できることを見る。
- 開いた指示のある結び付けを取り消し、看護師の一覧と医師Aの未確認の一覧に知らせが出て、確かめで消えることを見る。
- 画面ができた後（13節）は、ブラウザで F-看護-3 と K-03 の続き（確認 → 指示）を通す。

## 11. 後のチケットとの約束（作り直しなしに足せること）

| 後のもの | この設計メモが約束する形 |
| --- | --- |
| 確認の取り下げ（確認メモ 14節の1。本番前） | 確認を取り下げる行（確認の行を指す追記の表）を足すときは、取り下げた確認を根拠にした開いた指示を「根拠の確認が取り下げられた」として扱う規則（止めるか印か）を同じチケットで決める。指示は `review_id` を持つので、表を変えずに照会へ条件を足せる |
| 確認の引継ぎ（REQ-604 の3） | 対応の指示は確認する医師を持たないので変えない |
| 個人への割当・引継ぎ（M5 の継続管理の形） | 指示を `(tenant_id, id, patient_id)` で指す割当の追記の表（継続管理メモの `care.task_assignment` の形）を足し、一覧に `scope=mine` を足す。今の `scope=role` は変えない |
| 日数で目立たせる | 設定（`orders.setting` の鍵、ADR-0014。既定は値なし）を足し、一覧の行に `overdue` を足す。今の行の形は変えない |
| FHIR | 指示は `Task`（`basedOn` に結果の `DiagnosticReport`）、連絡の試みは `Communication` に境界で変換する（ADR-0003）。ZERO の行の形は変えない |
| 継続管理（M5）との連絡の記録の共通化 | 方法・結果の符号を継続管理メモ 5.2 と同じにした。共通の型を Kernel に出すかは、両方が同じ画面の部品を使うときに決める |
| 書き出し | 12節 |

## 12. 書き出し（書き出しの 20.2 の A）

このチケットの実装の PR は、同じ PR で次を行う（#733 は取り込み済み。書き出しの 20.2 の「#733 の後に検査の表・列を足す PR」の決まり）。書き出しの設計メモに節を足す（実装の時点の次の節。PR #926 が 23節を足す見込み）。

- 6つの表（`lab_followup_kind`・`lab_followup`・`lab_followup_action`・`lab_followup_withdrawal`・`lab_followup_correction_ack`・`lab_followup_unlink_ack`）を、書き出しの 4.2 の表と項目の種類（`orders/lab_followup_kind.ndjson` など。項目の名前は列の名前の lowerCamelCase）に足し、形の版を1つ上げる（実装の時点の main の次。PR #926 が版21を使う見込み）。古い版の書き出しは6つを0件として読む（足すだけの変更）。種類の表は `lab_result_source` と同じく書き出しの行から作る。
- 取り込みで確かめること（規則の符号は実装の PR で決める）：
  - 種類：符号・名前・扱い・担当の職種の書式と CHECK（5.1）、`explain_at_visit` なら医師。名前は API と同じ文字の検査（制御文字・見えない文字）を通す（lessons「設計メモ・調査」の、書き出しが境界の守りを迂回する別の入口になる教訓）。
  - 指示：結び付け・確認・種類が書き出しの中にあり、結び付けの患者・報告と同じ。根拠の確認が同じ結び付けのもの。指示した職員が、指示の時点で `lab_result.confirm` を持つ（時点の職種）。メモの文字の検査。
  - 記録：指示が書き出しの中にあり、患者が指示の患者と同じ。種類ごとの列の組（5.3 の CHECK）。誤記の印が同じ指示の `retraction` でない行を指し、1つの行に多くて1つ。生きている完了が指示ごとに多くて1つ。記録した職員の時点の職種（`explained_at_visit` の完了とその誤記の印は `lab_result.confirm`、ほかは `lab_result.respond`）。`explained_at_visit` の受付が書き出しの中にあり、患者が指示の患者と同じ（Reception の公開の読みで照らす）。`occurred_at <= recorded_at`。
  - 取り下げ：指示が書き出しの中にあり患者が同じ。職員の時点の職種が `lab_result.confirm`。取り下げのある指示に生きている完了がない。
  - 確かめ：訂正の確かめの訂正が同じ報告の訂正。取消の確かめの結び付けに取消の行があり、指示の結び付けと同じ。確かめた職員の時点の職種が `lab_result.respond`。
  - **別々のトランザクションの `now()` どうしの前後は確かめない**（指示と記録、取消と記録、訂正と確かめの時刻）。どれもアプリの勧告ロックとトリガーが書くときに守った順で、書き出しの中で時刻を比べると、同時に送られた正しい操作で逆順になりうる（lessons「全員」の #926 の教訓）。構造で決まること（生きている完了が1つ、取り下げと完了が両立しない）だけを確かめる。
- 入れる順：Orders の中で、結び付け・取消・確認・訂正の後に、種類 → 指示 → 記録 → 取り下げ → 2つの確かめ。

## 13. 画面と操作の流れ

（画面設計担当 `ux-designer` が足す。重さは「新しい画面・面を足す」に当たる（対応の一覧と対応の詳細が新しい面、X.参照「検査結果」と確かめの窓に指示の操作が加わる）ので、この設計メモの節として見本（`design/mocks/`）つきで書き、設計メモの PR として確かめてから取り込む。`design-and-verification.md` 2.1。）

構造の設計がこの節に求めること：

- **置き場**：体験の設計 3.2 の業務の組「対応待ちの一覧【M3-07】」（今は「看護師・医師」と書いてある。REQ-605 の2の担当の職種に医事職員がいるので、医事職員にも出す。体験の設計の表を直すかは `ux-designer` が決める）。左の列の件数は 7.3a。対応の詳細は「開いている患者」の組の中に置き、一覧から開くときは患者を開く口（`patients-ui.md` 2.2）を通す（確認メモ 13.2 の LP → LR と同じ。HZ-006・007）。指示は、確認の確かめの窓（確認メモ 13.5）の後と X.参照「検査結果」・検査結果の画面の報告から出す（体験の設計 F-医師-6 の「確認済みにし、対応を指示する【M3-07】」）。
- **患者を見分ける**：一覧の行・知らせ・詳細の見出しに患者を見分ける組（患者番号・氏名・カナ・生年月日と年齢・性別・同じ読みの印）を出す。電話をかける場面（F-看護-3）なので、連絡先は開いた患者の基本情報（既存の読み）から出し、一覧の行の組と詳細の患者を照らす。詳細の応答の先頭の `patientId` を開いている患者と照らし、違う応答・切り替える前の遅れて届いた応答は捨てる（確認メモ 13.8 と同じ。LS-1・LS-2 の形）。
- **種類の選び方**：既定の種類を置かない。値・印で並びを変えない（6.2 の注）。種類が1件もないときの文。
- **状態の言葉**：6.1 の5つを文字で出し（色だけにしない）、`unreached` は回数と最後の試みを並べる。`completed` の `linkUnlinked` は「対応済み（後で結び付けが取り消された）」のように中止と見分けられる言葉にする。
- **訂正の印**：一覧の行と詳細に文字で出し、詳細で指示のときの値と今の値を並べ、確かめの操作を置く。印のある間の［対応済みにする］は、押すと 409 になる前に確かめを促す形にする（押せない理由を文で出す）。
- **取消の知らせ**：`contactedPatient` の行は目立たせ、「この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください」の趣旨の文を出す（文言は `ux-designer`）。確かめはメモを入れられる確かめの窓で、最初のフォーカスは［やめる］。
- **重い操作**：対応済みにする・取り下げ・誤記の印は確かめの窓を通す（`ui-guidelines.md` 5節の当てはめは `ux-designer`）。「受診時に説明」の `completeAtVisit` は、診察画面の受付の患者と報告の患者が同じときだけ出す。
- **確認済みで指示のない報告**：X.参照・検査結果の画面で「対応の指示なし」と文字で出す（HZ-575）。
- **文面を作らない**：電話の台本・案内の文を画面に出さない（REQ-605 の6）。

## 14. 未決事項

1. 「受診時に説明」の受付の日の決まり（6.2 の7・6.4 の3で「今日」に限った）：診察の後で記録を書く運用（夜にまとめて書く）で、前の日の受付に記録したい場面が出たら、受付の状態（診察終了まで）で縛る形と比べる。【推測】で今日に限った。
2. 担当の職種を指示ごとに選び直せる形（種類が決める担当と別に）：架空の流れで「同じ電話を看護師と医事職員のどちらでもよい」が多いと分かったら、`assignee_role` に「看護師か医事職員」を足すか、指示に担当の上書きの列を足す。今は種類を2つ作れば足りる。
3. 対応の一覧で「指示を出していない確認済みの報告」を拾うか（CASE-03-R6 の穴。HZ-575）：拾うと、正常で対応の要らない結果まで全部出る。確認の窓で指示を続けて出せる画面と「対応の指示なし」の表示で減らし、拾う一覧は作らない。架空の流れで指示の出し忘れが問題になったら、確認の窓に「対応なし」を明示で選ばせる形と比べる（確認の API を変えることになる）。

## 15. 危険事象（`hazards.md` に実装の PR で書く）

HZ-501〜599 の領域に、HZ-570〜578 として足す（HZ-516〜519・531 は PR #926、532〜539・557〜559 は空いているが、同時に進むチケットと重ならないよう 570 から振る。重なれば実装の PR で振り直す）。既存の HZ-528（取消の後に前の患者に結果が残る）に、対応の扱い（中止と知らせ）を対策として足す。

| 番号（案） | 起こりうること | 対策の節 | 試験 |
| --- | --- | --- | --- |
| HZ-570 | 別の患者の対応の指示・連絡の記録・完了を、開いている患者のものとして書く（一覧の行の取り違え、遅れて届いた応答、同じ読みの患者） | 5.2〜5.6 の複合の外部キー、6.2〜6.7 の【患者の照合】、7.3 の患者の組、13節 | LF-10・LF-11・LF-17 |
| HZ-571 | 伝えていないのに対応済みになる（つながっただけで閉じる、二度押し、別の行を閉じる）。誤って閉じたまま戻せない | 3.3、6.1、6.4、6.5 の誤記の印、冪等キー | LF-5・LF-6・LF-12 |
| HZ-572 | 結び付けを取り消した結果に基づき、誤った患者に連絡し続ける・連絡したことに誰も気づかない | 6.1 の `stopped_by_unlink`、6.7 の知らせと `contactedPatient`、5.3 のトリガー | LF-7・LF-8 |
| HZ-573 | 訂正の前の値を伝える。訂正後の値を誰も確かめないまま閉じる | 6.6、6.4 の5 | LF-9 |
| HZ-574 | 指示された対応が誰の一覧にも出ない（担当の職種の取り違え、来院しなかった、連絡がつかない） | 5.1 の変えない `assignee_role`、6.8、完了は明示だけ | LF-4・LF-15・LF-16 |
| HZ-575 | 確認済みにして指示を出さなかった結果が、誰の一覧にも出ない（CASE-03-R6 の穴） | 6.9 の「対応の指示なし」の表示、13節（確認の窓から続けて指示する） | LF-15（指示した場合）。指示しなかった場合を拾う一覧はない（14節の3。残る危険） |
| HZ-576 | ソフトが値から対応を決める・勧める、病状を告げる文面を作る（医療機器プログラムの線） | 6.2 の注、13節 | LF-1 |
| HZ-577 | 指示の重なりで同じ患者に二重に電話する、誤った種類の指示が残る | 6.2 の5、6.5 の取り下げ | LF-2・LF-6 |
| HZ-578 | 「受診時に説明」を別の患者・別の日の受付に結び付ける | 6.2 の4・7、6.4 の3 | LF-3 |
