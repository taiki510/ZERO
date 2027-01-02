# 検査結果への対応の指示と記録（構造・データ・API）

- チケット：#536（M3-07、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：ADR-0057（この設計メモで決めた、対応の指示を確認の行に結び付けること、状態を列に持たず事実の行から決めること、完了を明示の記録にし誤記の印で戻せること、訂正の印・取り込めていない訂正・取消の知らせを確かめの行で閉じること（印は結び付けが生きている指示だけ、完了は医師が今の値を確認した後）、対応の種類を医療機関の一覧に持つこと）。PR #932 のレビュー（臨床安全 S1〜S4、コード M1）で、6.4 の6・7、6.6 の1・3、6.6a、6.7 の `contactedPatient`、5.3 の `after_unlink`、5.7、12節の入れる順を直した。従うもの：ADR-0045（検査結果を Orders に置く。決定4「対応は結び付けの行を指し、取消で外れる」）、ADR-0050（確認の行。決定1の確認の行を対応の根拠にする）、ADR-0016（スキーマをまたぐ外部キーを張らない）、ADR-0023（同じトランザクションで公開メソッドを呼ぶ、ロックの順。決定5）、ADR-0014（行を持つ一覧は使うモジュールの表に）、ADR-0012（監査は業務と同じトランザクション）、ADR-0007（医療機器プログラムに当たりうる機能を分ける）、ADR-0028（書き出しの形の版）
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
  - 訂正の前の値を伝える、訂正後の値を誰も確かめないまま閉じる、訂正後の値を医師が見ないまま伝えて閉じる（REQ-604 の6）
  - 取り込めていない訂正（検査会社が誤りとした値、識別の欄が違う訂正による検体の取り違えの疑い。確認メモ 6.10）のある結果を伝える・伝えて閉じた後に気づかない
  - 結び付けを取り消した結果の、その後の訂正や値が、前の患者の画面・一覧に出る（前の患者に別人の結果を伝える）
  - 指示された対応が誰の一覧にも出ない（担当の職種の取り違え、確認済みにしたが指示を出していない、来院しなかった。CASE-03-R6・v4）
  - 結び付けを取り消した結果に基づいて、誤った患者に連絡し続ける・連絡したことに誰も気づかない（REQ-602 の5）
  - ソフトが値から対応を決める、病状を告げる文面を作る（[R-SaMD] F-26。REQ-605 の1・6）

範囲の外：次回の目安と予約がない患者の一覧（REQ-605 の5。#539）、連絡の文面の作成（REQ-605 の6。作らない）、確認の取り下げ（確認メモ 14節の1。11節に後の約束を書く）、担当の個人への割当・引継ぎ（M5 の継続管理の形。11節）、FHIR への変換（11節）。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-605 の1（確かめた結果ごとに、医療機関の一覧の種類とメモ。値から決めない） | 5.1 の `lab_followup_kind`、5.2 の `lab_followup`（確認の行を指す）、6.2（確認済みの報告だけに指示できる）。値を読む規則を持たない（6.2 の注） |
| REQ-605 の2（担当の職種の対応待ちの一覧） | 5.1 の `assignee_role`、6.8 の一覧の `scope=role` |
| REQ-605 の3（対応した日時・方法・結果を追記） | 5.3 の `lab_followup_action`（`attempt`・`completion`）、6.3・6.4 |
| REQ-605 の4（連絡がつかなければ対応待ちに残り、回数が分かる） | 6.1 の状態「連絡がつかず残す」、`attemptCount`（7.1） |
| REQ-605 の6（文面をソフトが作らない） | 文面を作る機能を持たない。メモは医師の自由記述だけ（5.2） |
| REQ-602 の5（取消で対応が止まり「中止」と分かる。担当の職種と指示した医師に知らせる。完了した対応があれば知らせに含める） | 6.1 の状態の決め方（取消の行から読む）、6.7、5.6 の `lab_followup_unlink_ack`、確認メモ 6.7 の知らせを指示した医師に広げる |
| REQ-604 の6の後半（訂正された結果の対応に「結果が訂正された」の印） | 6.6、5.5 の `lab_followup_correction_ack`、6.4 の6（医師が訂正後の値を確認し直すまで閉じない）、6.6a・5.7 の `lab_followup_blocked_ack`（取り込めていない訂正） |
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
| A（採用） | 印・知らせは列に持たず、条件と「確かめた」行（既読の行）で決める。確かめるのは対応の担当（担当の職種か医師）が明示の操作で行い、訂正の印は訂正ごとに（新しい訂正でまた付く）。訂正の印と取り込めていない訂正の印は、結び付けが生きている指示にだけ付く。訂正の印がある間と、医師が訂正後の値を確認し直す（報告が確認済みに戻る）までは、対応済みにできない。取り込めていない訂正のうち識別の欄が違うもの（検体の取り違えの疑い）がある間は、対応済みにできない | 採る。確認メモの取消の知らせ・取り込めていない訂正の知らせ（5.5・5.7）と同じ形。訂正後の値を誰も確かめないまま閉じる道、医師が見ていない値を伝えて閉じる道を作らない（チケットの【推測】の趣旨。6.2 の5で指示の側に引いた線を完了の側にも当てる）。取り消した結び付けの指示に印を付けると、結び付け直した先の患者の値が前の患者の画面に出る（確認メモ 6.3・HZ-528） |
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
| `Zero.Modules.Access` | 変えない。操作 `lab_result.confirm`（医師）と `lab_result.respond`・その見る操作（医師・看護師・管理栄養士・医事職員）は既にある（REQ-701 の「結果への対応の記録」の行。表を変えない）。職員の表示の名前・職種は `IStaffDirectory`。**#950 で口を1つ足した**：`GetRolesAtAsync`（職員と時刻の組ごとに、その時点の職種を返す。役割の付け外しの履歴から求める。DB の移行はない） |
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
| `lab_followup_blocked_ack` | 確定版・保存期間あり | SELECT、INSERT |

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
| `after_unlink` | `boolean` | NULL 可。`retraction` の行だけ非NULL：誤記の印を付けた時点で、指示の結び付けに取消の行があったか（6.5・6.7。PR #932 の臨床安全レビューの S3）。アプリが入れ、トリガーが報告の勧告ロックの下で「取消の行があるか」と一致することを確かめる（違えば拒む）。時刻の比べでなく、書いた時点の事実として持つ |
| `recorded_by`・`recorded_at` | | 非NULL（記録した職員と日時。DB の `now()`） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, recorded_by, request_id)` |

- 種類ごとの列の組（CHECK。NULL になれる列を含むので、NULL を当てた行で拒まれることを試験で確かめる。lessons「バックエンドとDB」の CHECK と NULL）：
  - `attempt`：`occurred_at`・`method`・`result` が非NULL、`method <> 'explained_at_visit'`、`encounter_id`・`retracts_action_id`・`after_unlink` が NULL。`method = 'other' OR result = 'other'` なら `note` が非NULL
  - `completion`：`occurred_at`・`method` が非NULL、`result`・`retracts_action_id`・`after_unlink` が NULL、`(method = 'explained_at_visit') = (encounter_id IS NOT NULL)`。`method = 'other'` なら `note` が非NULL
  - `retraction`：`retracts_action_id`・`note`（誤記の理由）・`after_unlink` が非NULL、`occurred_at`・`method`・`result`・`encounter_id` が NULL
  - `CHECK (occurred_at IS NULL OR occurred_at <= recorded_at)`（未来の日時を拒む。同じ行の中の比べ）
- 方法・結果の符号は継続管理メモ 5.2 と同じ（`explained_at_visit` だけを足した。医師が受診の中で説明したこと）。画面の言葉は画面の設計が決める。
- BEFORE INSERT のトリガー（報告の勧告ロックの下）：
  - `attempt`・`completion`：指示に取り下げの行がない。指示の結び付けに取消の行がない。打ち消されていない `completion` がない（＝開いている）
  - `retraction`：指す行が `retraction` でない（誤記の印の誤記は、同じ内容を記録し直す。継続管理メモ 5.2 と同じ）。`after_unlink` が「指示の結び付けに取消の行がある」と一致する。取消・取り下げの後も付けられる（誤りを正しい記録のまま残さない）。取消の後の印（`after_unlink = true`）は状態（6.1）には効くが、取消の知らせ（6.7 の `contactedPatient` と知らせを出す条件）には効かない
- 訂正の印・確認の状態・取り込めていない訂正・同じ検体の疑いによる完了の止め（6.4 の5〜7a）は、トリガーに写さず、報告の勧告ロックの下のアプリの確かめで守る。どれも複数の表の集合の比べで、トリガーに写すと決め方が2か所になる（14.2 のコード R4 の申し送り）。LF-9・LF-19・LF-22 と 10.1 の壊す確かめで守りを確かめる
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

- BEFORE INSERT のトリガー（報告の勧告ロックの下）：指示の結び付けに取消の行がない（取り消した結び付けの指示には印が付かないので、確かめもない。6.6 の1）。

### 5.6 取消の知らせの確かめ `lab_followup_unlink_ack`（REQ-602 の5。担当の職種への知らせ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`followup_id` | `uuid` | 主キー `(tenant_id, followup_id)`（指示ごとに1回。担当の職種の誰か1人が確かめれば閉じる） |
| `link_id`・`patient_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, link_id, patient_id) REFERENCES orders.lab_result_unlink (tenant_id, link_id, patient_id)`**（取り消された結び付けに限る。確認メモ 5.5 の `ak_lab_result_unlink_patient`）、**`FOREIGN KEY (tenant_id, followup_id, link_id, patient_id) REFERENCES orders.lab_followup (tenant_id, id, link_id, patient_id)`** |
| `note` | `text` | NULL 可、1〜500文字（患者への訂正の連絡が要るかの判断など） |
| `acked_by`・`acked_at` | | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, acked_by, request_id)` |

- 指示した医師への知らせは、この表でなく、確認メモの `lab_result_unlink_ack`（職員ごと）で閉じる（6.7。確認メモ 11節の「表を変えずに相手の決まりを足す」）。

### 5.7 取り込めていない訂正の確かめ `lab_followup_blocked_ack`（PR #932 の臨床安全レビューの S4）

確認メモ 6.10 の取り込めていない訂正を、対応の担当が見たことを指示ごとに残す（確認メモ 5.7 の医師の既読 `lab_result_blocked_correction_ack` と同じ形。相手が対応の担当で、単位が指示）。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`followup_id`・`rejection_id` | `uuid` | 主キー `(tenant_id, followup_id, rejection_id)` |
| `report_id`・`patient_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, rejection_id, report_id) REFERENCES orders.lab_result_import_rejection_report (tenant_id, rejection_id, report_id)`**（その報告の拒んだ訂正だけ）、**`FOREIGN KEY (tenant_id, followup_id, report_id) REFERENCES orders.lab_followup (tenant_id, id, report_id)`**、**`FOREIGN KEY (tenant_id, followup_id, patient_id) REFERENCES orders.lab_followup (tenant_id, id, patient_id)`** |
| `acked_by`・`acked_at` | | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, acked_by, request_id)` |

- BEFORE INSERT のトリガー（報告の勧告ロックの下）：指示の結び付けに取消の行がない（5.5 と同じ）。
- 同じ報告に同じ中身（`content_sha256`）の拒否が繰り返し届いても、そのどれかをこの指示で確かめていれば、もう一度求めない（確認メモ 5.7 と同じ）。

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
7. `completeAtVisit` が真なら、受付の診療日が今日（DB の `now()` の日本の日付）であることを確かめる（違えば 409 `encounter-not-today`。【推測】：受診の中で説明したことを、別の日の受付に結び付けない）。報告に取り込めていない訂正の印（6.6a）があれば、6.4 の7と同じく 409 `lab-followup-identity-suspect`（識別の欄が違う拒否があるとき）か `lab-followup-blocked-correction-unacknowledged`（ほか。新しい指示にはまだ確かめの行がないため）にし、指示も完了も書かない。画面は「指示だけを出し、取り込めていない訂正を確かめてから 6.4 で閉じる」へ導く（まれな場面なので手数を許す）。同じ検体の疑いがあり、医師がまだ確かめていなければ（6.6b の1の `unconfirmed`）、同じく 409 `lab-followup-specimen-doubt` で何も書かない（#1169）。
8. 指示の行を足す。`completeAtVisit` が真なら、同じトランザクションで `completion` の行（`method = 'explained_at_visit'`、`encounter_id` = 本文の受付、`occurred_at`、`note`）を足す。監査 `lab_followup.instructed`（と `lab_followup.completed`）。応答は 201、指示の ID・状態・指示した医師・日時（あれば完了の行）。

- ソフトは値から種類を選ばない・勧めない（REQ-605 の1、[R-SaMD] F-26 と同じ線）。種類の一覧は `display_order` の順に出すだけで、報告の値・基準範囲との比べ・検査会社の印で並びや既定を変えない。画面にも既定の種類を置かない（13節）。
- 確認と指示は別の要求。画面は確かめの窓（確認メモ 13.5）の後に続けて指示を出せるようにする（13節）。確認を取り下げる操作はまだない（11節）。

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
6. **報告の確認の状態（確認メモ 5.4）が「確認済み」でなければ 409 `lab-report-not-reviewed`**（何も書かない。PR #932 の臨床安全レビューの S2）。訂正で「未確認（訂正あり）」に戻った報告は、医師が訂正後の値を確認し直すまで、誰も（医師を含む）対応済みにできない。担当が訂正の印を確かめていても止まる（確かめは「担当が訂正後の値を見た」ことで、医師の判断ではない）。6.2 の5で「医師が見ていない値に指示を出さない」とした線を、伝えて閉じる側にも当てる。
7. **取り込めていない訂正の印（6.6a）**：理由が `identity-changed`（識別の欄が違う。検体の取り違えの疑い）の当てはまる拒否があれば 409 `lab-followup-identity-suspect`（確かめていても止める）。ほかの理由の当てはまる拒否に、この指示の確かめの行（5.7）がなければ 409 `lab-followup-blocked-correction-unacknowledged`。何も書かない。
7a. **同じ検体の疑い（6.6b。#1169）**：指示に、医師がまだ確かめていない疑い（`unconfirmed`）があれば 409 `lab-followup-specimen-doubt`。何も書かない。医師（`explained_at_visit`）も同じ。
8. 行を足す。監査 `lab_followup.completed`。応答は 201。

- 連絡の試み（6.3）は、5〜7a の印や確認の状態で止めない。試みは「電話した」という起きた事実の記録で、止めると記録が事実と食い違う。伝える前に気づかせるのは画面の役目（一覧と詳細に印と「医師が訂正後の値をまだ確認していない」を文字で出す。13節）。
- 7 で `identity-changed` を止める理由：その報告の今の値は、検査会社が「別の患者の検体だった」として送り直そうとした値かもしれない（確認メモ 9節の(5)）。閉じると、別人の結果を伝えたまま「対応済み」で一覧から消える。止めている間は開いた指示として担当の一覧に残り、医師は理由をつけて取り下げられる（6.5）。印が消えるのは検査会社の受けられる訂正が入ったときだけ（確認メモ 6.10 の6）なので、入るまで閉じられないことを許す（見えたまま残るほうに倒す）。
- 対応済みは受付の状態・記録の確定・会計連携に関わらない（受付の状態を変えない。記録（SOAP）に「説明した」と書くのは医師の記録の中身で、対応の記録とは別。CASE-01 の場面5は両方を残す）。
- 予約・来院・記録の確定で自動に閉じない（CASE-03-v4：来院しなければ開いたまま）。

### 6.5 誤記の印・取り下げ

- 誤記の印（同じ口、`entryKind = retraction`。本文：`requestId`、`patientId`、`retractsActionId`、`note`（理由。必須））：権限 `lab_result.respond`。ただし打ち消す行が `completion` で `method = explained_at_visit` なら `lab_result.confirm`。冪等キー → 【患者の照合】（409 `lab-result-context-mismatch`）→ `retractsActionId` が同じ指示の行でなければ 404、`retraction` の行なら 422 `not-an-action`、既に印があれば 409 `already-retracted`。取消・取り下げの後も付けられる。行の `after_unlink` は、ロックの下で指示の結び付けに取消の行があるかで入れる。監査 `lab_followup.action_retracted`。完了を打ち消したら、応答の新しい状態で開いた状態に戻ったことを返す。
  - 取消の後の印（`after_unlink = true`）は、取消の知らせを弱めない（6.7）。「この結果はこの患者のものではなかったから、記録も誤り」と考えて、完了やつながった試みに印を付けても、その患者に別人の結果を伝えた事実は知らせに残る。取消の後の印は、知らせの中に「取消の後に誤記の印（理由・職員・日時）」として並べて出す。
- 取り下げ（`POST /api/lab-followups/{followUpId}/withdrawal`。本文：`requestId`、`patientId`、`reason`）：権限 `lab_result.confirm`。報告の勧告ロック → 冪等キー → 【患者の照合】→ 開いていなければ 409（6.3 の4の符号）。監査 `lab_followup.withdrawn`。指示した医師でなくても取り下げられる【推測】：指示した医師が不在でも誤った指示を直せるようにする（確認が医師なら誰でもできるのと同じ。ADR-0050 の決定3）。

### 6.6 「結果が訂正された」の印（REQ-604 の6の後半）

1. **印の条件**（`LabFollowUpCorrectionMark` の1か所で決める）：**指示の結び付けに取消の行がない**（結び付けが生きている。PR #932 の臨床安全レビューの S1・コードレビューの M1）。かつ、指示の報告の今の値（確認メモ 6.3 の今の値）のうち、指示の根拠の確認（`review_id`）の確認の項目にないものが1つ以上ある（訂正で値の版が増えた・項目が足された）。かつ、その報告の「値を変えた最新の訂正」（`lab_report_correction` のうち `changed_item_count + added_item_count > 0` で `revision_no` が最大のもの）について、この指示の確かめの行（5.5）がない。
2. 指示を出した後に訂正が入れば印が付く。指示の前に入った訂正は、確認し直さないと指示できない（6.2 の5）ので、根拠の確認がその値を含み、印は付かない。確かめた後にさらに訂正が入れば、最新の訂正が変わるので印がまた付く。
3. 印は、結び付けが生きている指示なら、どの状態にも付く（`completed` を含む。伝えた後に値が変わったなら、伝え直しが要るかを担当が判断する）。ただし `withdrawn` は一覧に出さない（印は詳細にだけ出す）。**結び付けが取り消された指示（`stopped_by_unlink`、`linkUnlinked` の付いた `completed`・`withdrawn`）には付かない。** 取消の後、その報告は別の患者に結び付け直されうる。そのとき報告の今の値と訂正は結び付け直した先の患者のもので、前の患者の指示に印を付けると、前の患者の一覧・詳細に別人の訂正後の値が出て、前の患者に電話して伝える導線になる（確認メモ 6.3 の「前の患者の側に結果を残さない」、HZ-528）。結び付け直した先の訂正は、その先の確認の状態（その結び付けにまだ確認がなければ「未確認」、確認の後なら「未確認（訂正あり）」に戻る。確認メモ 5.4）と、その先の指示の印が受け持つ。
4. **確かめ**（`POST /api/lab-followups/{followUpId}/correction-acks`。本文：`requestId`、`patientId`、`correctionId`（画面が出していた最新の訂正の ID）、`resultIds`（画面が出していた今の値の ID。詳細（7.4）の `correctionValues.currentResultIds`＝報告の今の値の ID の全部をそのまま送る。変わった項目の並べ `items` の ID だけではない。7.1））：権限 `lab_result.respond`。報告の勧告ロック → 冪等キー（同じなら 200、違えば 409 `request-id-reused`）→ 【患者の照合】（409 `lab-result-context-mismatch`）→ 指示の結び付けに取消の行があれば 409 `lab-followup-link-unlinked`（印はない。何も書かず、値を返さない）→ 職員が値を読める操作 `record.history.read`（医師・看護師・管理栄養士。検査結果の値を読む口と同じ。`lab-results-review.md` 7節の権限）を持たなければ 403 `cannot-read-values`（医事職員。拒否の記録を残し、何も書かない。8 を見る）→ 職員の職種が次のどれにも当たらなければ 403 `not-assignee`：医師／指示の種類の `assignee_role` が看護師で、職員が看護師／`assignee_role` が医事職員で、職員が看護師（医事職員の担当の指示の確かめを、値を読める看護師が受ける。8）→ `correctionId` が1の最新の訂正でない、または `resultIds` が今の値の集合でなければ 409 `lab-report-changed-since-view` → 既に確かめの行があれば 200（二重に書かない）→ 行を足す。監査 `lab_followup.correction_acked`。
5. 確かめは「訂正後の値を見た」ことだけを記録し、状態を変えない。開いた指示を対応済みにするには、加えて医師が訂正後の値を確認し直す（報告が「確認済み」に戻る）ことが要る（6.4 の6）。医師は確認し直すとき、確認の窓でその報告の指示（開いたもの・閉じたもの）を見て（13節）、今の指示のままでよいか、取り下げて指示し直すか、閉じた指示で伝え直しが要るなら新しく指示するか（6.2。前の指示は閉じているので `lab-followup-already-open` にならない）を決める。
6. 訂正で報告が「未確認（訂正あり）」に戻ることは確認メモ 6.6 のとおり（医師の一覧に出る）。対応の印はそれと別で、対応の担当の一覧に出る（同じ訂正を、確認する医師と対応の担当の両方が知る）。対応の一覧・詳細は、報告の今の確認の状態（7.1 の `reportReviewState`）も出し、「医師が訂正後の値をまだ確認していない」を担当に見せる（13節）。
7. 取り込めていない訂正（確認メモ 6.10）は 6.6a。
8. **医事職員と訂正の値**（PR #935 の臨床安全レビューの M1。14.1 の5を閉じた。区分1の決め）：
   - 医事職員は検査結果の値を読む口（`record.history.read`）を持たない（REQ-701 の REQ-302 の行。体験の設計 3.2 で LR を使わない）。対応の詳細（7.4）も、値を読めない職員には訂正の前後の値を返さない（7.1）。返すのは印の中身（最新の訂正の ID・取り込みの日時・訂正で変わった項目の名前）と「訂正された」事実だけ。画面の出し分けに頼らず、API が職種（操作）で絞る。
   - 「訂正後の値を見た」の記録（4）は、値を読める職種だけが付ける。医事職員は値を見ていないので、医事職員が付けると「訂正後の値を確かめた」という偽の記録になり、印が消えて訂正の前の値を伝える危険（HZ-573、REQ-604 の6）に戻る。そこで 4 は医事職員を 403 `cannot-read-values` で拒む。
   - 担当が医事職員の種類の指示に訂正の印が付いたら、医事職員は対応済みにできない（6.4 の5の 409 のまま）。進め方は2つ：(a) 看護師か医師に確かめを頼む（頼むのは電話・口頭。ソフトは頼む操作を持たない）。看護師か医師は、その患者を開いて「結果への対応」（LF2。13.2）から指示を開くか、対応の一覧の `scope=all` から開く（看護師の `scope=role` には医事職員の種類の指示は出ない）。詳細で訂正の前後の値を見て 4 を記録すると印が消え、医師が確認し直していれば（6.4 の6）医事職員が対応済みにできる。(b) 医師が指示を取り下げて（6.5）、指示し直す（担当の職種を変えてよい）。
   - 医事職員に、訂正の前の値・訂正後の値を伝える文面を作らない・読み上げさせない（13.14）。医事職員が伝える中身は、医師のメモの範囲に限る。
   - 取り込めていない訂正の確かめ（6.6a の5）は値を返さず、「値が検査会社の訂正を反映していないことを見た」ことだけを記録するので、医事職員も担当なら付けられる（今のとおり）。

### 6.6a 取り込めていない訂正（対応の側。PR #932 の臨床安全レビューの S4）

確認メモ 6.10 の知らせは、確認する医師と前に確認した医師にだけ出る。患者に結果を伝える担当にも、伝える前と伝えて閉じた後の両方で届くようにする。

1. **指示の印 `blockedCorrection`**（`LabFollowUpBlockedCorrection` の1か所で決める）：指示の結び付けに取消の行がなく（6.6 の1と同じ理由）、報告に確認メモ 6.10 の1で当てはまる拒否の子の行（`LabReportBlockedCorrections`）がある。中身は確認メモ 6.10 の1と同じ（最も新しい拒否の日時・理由・数）に、`identitySuspect`（当てはまる拒否に `identity-changed` があるか）と `acknowledged`（当てはまる拒否のすべてが、同じ報告・同じ `content_sha256` のどれかで、この指示の確かめの行（5.7）を持つか）を足す。値・氏名・届いた識別の欄の中身は出さない。
2. 印はどの状態の指示にも付く（`completed` を含む。伝えた後に分かったなら、伝え直しが要るかを担当と医師が判断する）。`withdrawn` は一覧に出さない（詳細にだけ出す）。
3. **一覧**：`acknowledged` が偽の印のある指示は、閉じた指示を含めて `include=open` の「確かめを待つもの」に入り、並びの先頭（「何かが変わった」もの）に置く（6.8）。`identitySuspect` が真の開いた指示は、確かめた後も、印が消えるか取り下げるまで開いたまま一覧に残る（6.4 の7で閉じられないため）。
4. **完了の止め**：6.4 の7。
5. **確かめ**（`POST /api/lab-followups/{followUpId}/blocked-correction-acks`。本文：`requestId`、`patientId`、`rejectionId`（画面が出していた当てはまる拒否のうち最も新しいもの））：権限 `lab_result.respond`。報告の勧告ロック → 冪等キー（同じなら 200、違えば 409 `request-id-reused`）→ 【患者の照合】（409 `lab-result-context-mismatch`）→ 指示の結び付けに取消の行があれば 409 `lab-followup-link-unlinked` → 職員の職種が `assignee_role` か医師でなければ 403 `not-assignee` → `rejectionId` が今当てはまる拒否の最も新しいものでなければ 409 `lab-report-changed-since-view` → 当てはまる拒否のうち、この指示の確かめの行（同じ中身を含む）のないものすべてに行を足す（既にすべてあれば 200 で書かない）。監査 `lab_followup.blocked_correction_acked`。
6. 確かめは「担当が、値が検査会社の訂正を反映していないこと（と取り違えの疑い）を見た」ことだけを記録し、状態を変えず、報告の印（確認メモ 6.10）も医師の知らせも消さない。

### 6.6b 同じ検体かもしれない別の報告の結び付けが取り消された（#1169。HZ-572）

**起きること**：架空の患者 P に、報告 A と、同じ検体の送り直し X が結び付いている。医師が X を確認し、「電話で受診を伝える」を指示する。その後、A が「この患者の検体ではない」と取り消される。X は P に残る（取り込みメモ 6.4.1）。X を読む職員と X を確認した医師には #1145 で伝わるが、対応の担当の一覧・詳細には何も出ない。医事職員は検査結果の画面を読めないので、疑いを知らないまま別人の結果で P に連絡しうる。

1. **条件**（`LabFollowUpSpecimenDoubt` の1か所で決める）。指示の結び付け（X）が生きているときだけ求める（6.6 の1と同じ理由）。
   - **当たる取消**：同じ患者への別の報告（A）の取り消した結び付けのうち、`LabResultMatching.SameSpecimen(X, A)`（#1145 と同じ関数。採取日が同じか、ファイルの指示が同じ）が当たるもの。似た条件を別に書かない。
   - **医師が確かめた取消**：当たる取消に、**X のこの結び付けを確認したか、X のこの結び付けに対応を指示した医師**の、取消の知らせの既読（`lab_result_unlink_ack`。確認メモ 5.5・6.7）が1つ以上ある。
   - 指示の疑いは、当たる取消を全部見て、上から順に決める：

   | 疑い | 条件 | 完了 |
   | --- | --- | --- |
   | `unconfirmed`（医師がまだ確かめていない） | 確かめた取消でない「当たる取消」が1つ以上ある。A が P に結び付け直されていても同じ | 止める（6.4 の7a） |
   | `confirmed`（医師が確かめたと記録した） | 当たる取消があり、全部を医師が確かめていて、そのうち A が今 P に結び付いていないものがある | 止めない。注意は残す |
   | なし（null） | 当たる取消がない。または、全部を医師が確かめていて、どの A も P に結び付け直されている | 止めない |

   - 結び付け直しだけで消さない理由：事情を知らない職員の結び付け直しは、疑いが解けたことを意味しない（取り込みメモ 6.4.1 の知らせと同じ。PR #1166 の臨床安全 S1）。
   - 医師が確かめたと記録した後は、結び付け直しで注意が消える（記録と結び付け直しのどちらが先でも同じ）：取り消しのほうが誤りだったときに、消す操作のない注意を正しい結果に残さないため（取り込みメモ 6.4.1 の「残る危険」の6 と同じ組）。事情を知らない職員の結び付け直しでも消え、そのことは担当にも、記録済みの医師にも知らせが出ない。完了の止めは医師の記録で既に外れていて、消えるのは注意だけなので許し、残る危険に書く（15節。PR #1190 の臨床安全 R1）。
   - 時刻の先後では絞らない（取り込みメモ 6.4.1 と同じ）。A の取消の後に理由つきで手で結び付けた X にも出る。採り直した正しい検体にも出ることを許し、医師の1回の記録で外せるようにする。

2. **返す情報**：7.1 の指示の中身に `specimenDoubt` を足す。疑いがなければ null、あれば `{ "confirmedByPhysician": 真偽 }` **だけ**。A の報告 ID・受付番号・採取日・検査会社、何が同じか、取消の日時・職員・理由、確かめた医師と日時、ほかの患者のことは返さない。値も増えない。
   - 真偽を1つ足す理由：対応済みにできるか（止まっているか）を、画面が押す前に理由つきで示すため（UI-5-7）。疑いがまだ開いているかどうかで、疑いの中身ではない。
   - どの職種にも同じものを返す（看護師・医師は、詳しい理由を検査結果の画面 LR の `previousUnlinks` で読める。取り込みメモ 6.4.1）。
   - 名前を X の印 `sameSpecimenUnlinked` と分けるのは、条件が違うため（あちらは A の結び付け直しで消え、医師の既読では変わらない）。

3. **どこに出すか**：患者ごとの読み（7.2）・一覧（7.3）・詳細（7.4）と、患者の結果の表の `reports[].followUps[]`（6.9。医師が［受診時に説明したと記録する］を押す前に、止まることが分かるように）。
   - 一覧：`unconfirmed` の指示は、**完了したものを含めて** `include=open` に入り、並びの先頭に置く（6.6a の3と同じ）。`confirmed` は、開いていれば普通の並びで注意つき、閉じていれば `include=closed` に注意つきで出る。取り下げた指示は、つながった試みがあっても `include=open` に出さない（5の「取り下げを代わりにしない」と、15節の残る危険）。
   - 完了した指示も出す理由：患者に伝えた後に疑いが出たとき、担当が伝え直しの要否を医師に確かめられるようにするため。外れるのは医師が確かめたとき。
   - 件数：7.3 に `specimenDoubtCount`（`unconfirmed` の数。上限で切る前）を足す。7.3a の `role`・`instructed`・`all` は一覧と同じ数え方で変わる（項目は足さない）。

4. **一覧・件数の求め方**：先に、当たりうる組（結び付けが生きている指示と、同じ患者への別の報告の取消）と医師の既読の有無を1つの SQL で引き、当たるかは C# の `SameSpecimen` で決めて、結び付け（報告と結び付けの番号）ごとの疑いの表を作る。`unconfirmed` の結び付けの並びを、一覧・件数の SQL（`FollowUpFlags`）に引数で渡す。初めの版は「指示 ID ごと」としていたが、疑いも医師の既読も結び付けで決まり、同じ結び付けの指示はいつも同じ疑いになるので、結び付けごとにした（指示ごとに持つと、同じ答えを指示の数だけ持つ。#1169 の実装で決めた）。`SameSpecimen` の条件を SQL に写さない。取消はまれなので、組の数は小さい。
   - 1回の一覧の読みでは、行の注意・並び・`specimenDoubtCount` を**同じ表**から出す（別々に求めると、間に取消が確定したとき、件数と行が食い違う）。
   - 指示の事実を読む所（`ReadFactsAsync`）が、いつも疑いを埋める。埋めていない事実を「疑いなし」と読める形にしない（型で分けるか、渡さなければコンパイルできない引数にする）。

5. **完了を止める理由**（受入条件3）

| 案 | 採否 |
| --- | --- |
| A（採用）：X に関わる医師が取消の知らせを確かめたと記録するまで止める | 採る。止めないと、担当が注意を見落として閉じた指示が `completed` として残り、担当の側で「伝えてよいか」を医師に確かめる機会がなくなる。`identity-changed` の止め（6.4 の7）とそろう。外す操作は、医師に今も出ている知らせの既読（確認メモ 7.6）なので、表も口も増えない |
| B：止めず、注意だけ出す | 採らない。上の理由。医師への知らせは残るが、担当の記録は「伝え終えた」になる |
| C：`identity-changed` と同じく、確かめても止める | 採らない。あちらは検査会社が値を誤りとした場合で、受けられる訂正が入れば消える。こちらは採り直した正しい検体にも当たり、疑いを消す事実が後から届かない。取り下げて指示し直しても同じ疑いが付くので、正しい結果を永久に閉じられない |
| D：担当が「見た」と記録すれば外れる（6.6a のほかの理由と同じ） | 採らない。担当、とくに医事職員は、X が誰の検体かを判断する材料を持たない。判断する人（医師）の記録で外す |
| E：医師が指示ごとに「伝えてよい」を記録する新しい表 | 採らない。医師が同じ疑いに知らせと指示の2回答えることになり、表・口・書き出しが増える。A で、知らせを読まずに記録する誤りが問題になったら比べ直す（14.1 の6） |

   - **止めは必ず外せる**：`unconfirmed` なら、その指示を出した医師は X に関わる医師で、当たる取消を既読にしていない。#1145 の知らせは、まさにその医師に、既読にするまで出る。別の医師が X に新しく対応を指示すれば（同じ種類が開いていれば、取り下げて指示し直す）、その医師にも知らせが出て、外せる。
   - **X が P の検体でないと分かったときの操作は、X の結び付けの取り消しだけ**（取り込みメモ 6.4。PR #1190 の臨床安全 S1）。取り消せば、X は P の結果から外れ、開いた指示は中止になり、P に伝えていた指示（取り下げたものを含む）は `contactedPatient` つきで担当の一覧に知らせが出る（6.7）。
     - **取り下げを代わりにしない**：取り下げ（6.5）は「この対応をやめる」操作で、X は「確認済み」のまま P に残り、別人の値が P の結果として読まれ続ける（HZ-528）。結び付けの取消がないので 6.7 の知らせも出ず、P に伝えた後でも、訂正の連絡の判断が誰にも求められない（HZ-572）。
     - **まだ判断できないときは、記録も取り下げもせず、開いたまま残す**（#1169 の画面の設計。初めの版は「取り下げて止める」）：`unconfirmed` の間は対応済みにできず、担当の一覧の先頭にも残るので、判断を待つだけなら取り下げは要らない。取り下げると、注意が担当の一覧から消える。
     - 取り下げを使うのは、連絡の試みも止めたいときと、別の医師が指示し直すとき（上）に限る。この患者の検体と分かったら、あらためて指示する。画面も、P の検体でないときの操作として取り下げを案内しない（13.8・13.17）。
   - **X に関わる医師の既読に限る理由**：A だけを確認した医師は、X が届く前に既読にしていることがあり、X の疑いを見たとは言えない。X に関わる医師は、X の結び付けが既読より前なら知らせの `remaining[]` で、後なら X の報告と確認の窓の `previousUnlinks` で、疑いを示されている（古い画面を開いたままの操作が重なった場合を除く）。そのため、既読と確認・指示の順番は比べない。
   - 医師自身の「受診時に説明」も止める：画面を開いた後に A が取り消された場合を、サーバーは見分けられないため。診察中に手が止まるのは、まれな場面として許す【推測】。
   - 連絡の試み・誤記の印・取り下げは止めない（6.4 の注と同じ。起きた事実の記録を止めない）。

6. **同時に動いたとき**：A の取消は A の報告のロックを、X の完了は X の報告のロックを取るので、互いに待たない。ロックは足さない。疑いはコミット済みの行から読むときに求めるので、次のどちらでも漏れない。
   - 取消が先に見えれば、完了は 409。
   - 完了が先なら、完了した指示に `unconfirmed` が付き、一覧の先頭に出る（3）。

7. **変えないもの**：表・移行・権限・監査の符号・書き出しの形の版。疑いは、既に書き出している行（結び付け・取消・確認・指示・既読）から求まるので、取り込み先でも同じになる。取り込みで「完了の時点に疑いがなかったか」は照らさない（完了の後に A を取り消すのは正しい操作で、照らすと正しい書き出しを拒む）。ADR も足さない：ADR-0057 の決定4（印は確かめの行で閉じる）の形のまま、確かめの行に既にある医師の既読を使うだけのため。ただし、**既読の働きが増える**（対応の完了の止めを外す）ので、確認メモ 6.7 と窓の文に書く（13.17）。

8. **医師の知らせに足す項目**（7.3 の `unlinkNotices[].remaining[]`。確認メモ 7節。PR #1190 の臨床安全 R4）。医師の窓が、止めを外す記録かどうかと、患者に伝えた後かどうかを正しく書くため。どちらも真偽だけで、必ず返す。
   - `concernsMe`：読んでいる医師が、X の今の結び付けを確認したか、X の今の結び付けに対応を指示した（1の「医師が確かめた取消」の相手と同じ条件）。`reviewedByMe` だけでは、指示だけを出した医師と、A だけを確認した医師を分けられない。
   - `toldPatient`：X の今の結び付けの指示（取り下げたものを含む）のどれかで、患者に伝えた記録がある（14.2 の臨床安全 R5 と同じ `LabFollowUpState.ToldPatient`。定義を増やさない）。偽は「伝えた記録がない」で、「伝えていない」ではない（指示を出さずに説明したことは、ここに出ない）。
   - 新しい閲覧の記録は要らない（その知らせの患者 P のことで、7.3 が知らせの患者ごとに `patient.viewed` を残している）。

9. **同じ実装の PR で入れるもの**：完了の止め（6.4 の7a）・既読で外す働き・8の項目・医師の窓の文（13.17）。サーバーだけを先に入れると、医師が今までの文のまま記録し、止めを外したことを知らない（PR #1190 の臨床安全 R6）。

### 6.7 結び付けの取消と対応（REQ-602 の5）

- 取消の手順（取り込みメモ 6.4）は変えない。取消の行ができると、その結び付けの指示は 6.1 で `stopped_by_unlink`（完了していたものは `completed` のまま `linkUnlinked`）と読まれる。取消と、対応の記録・指示は同じ報告の勧告ロックで並ぶ（取消はロックを取る。取り込みメモ 6.4 の1）ので、「取消の後に足された試み・完了・指示」はできない（5.2〜5.4 のトリガーが最後の守り）。
- **`contactedPatient`**：その指示に、**取消の時点で**打ち消されていなかった `completion` か、結果が `reached` の `attempt` がある。取消の時点で打ち消されていなかった、とは、その行に誤記の印がないか、印が `after_unlink = true`（取消の後に付けた印）であること。取消の後の誤記の印で偽にならない（PR #932 の臨床安全レビューの S3。取消の後に「この結果はこの患者のものではなかったから記録も誤り」と考えて印を付けると、この患者に別人の結果を伝えた事実の知らせが弱まる・消えるため）。時刻を比べず、印の行が書いた時点で持つ `after_unlink` で決める（5.3）。
- **担当の職種への知らせ**：取り消された結び付けの指示のうち、`stopped_by_unlink` のものと、`contactedPatient` が真のもの（`completed`・`withdrawn` を含む）で、確かめの行（5.6）がないものは、対応の一覧（7.3）の `unlinkNotices[]` に出て、`scope=role` の件数に数える。取消の後の誤記の印で状態が変わっても（例：`withdrawn` の指示のつながった試みに印を付けた）、`contactedPatient` が真なら出す。中身：前の患者（取り消された結び付けの患者）を見分ける組、報告 ID、採取日、項目の名前の並び、種類、指示した医師・日時、そのときの状態（中止か対応済みか）、取消の時点で打ち消されていなかった試みと完了の一覧（日時・方法・結果・記録した職員。取消の後に誤記の印が付いた行は、その印の理由・職員・日時を並べて出す）、取消の日時・職員・理由。結果の値は出さない（6.9）。`contactedPatient` が真の知らせは、患者に誤った結果を伝えた疑いがあるので、画面は目立たせ、訂正の連絡が要るかを判断するよう文で促す（13節）。
- **確かめ**（`POST /api/lab-followups/{followUpId}/unlink-acks`。本文：`requestId`、`patientId`（取り消された結び付けの患者）、`note`）：権限 `lab_result.respond`。報告の勧告ロック → 冪等キー → 取消の行がなければ 404 → 【患者の照合】（409 `lab-result-context-mismatch`）→ 職員の職種が `assignee_role` か医師でなければ 403 `not-assignee` → 既にあれば 200 → 行を足す。監査 `lab_followup.unlink_acked`。200・201 の応答は `followUpId` と `ackedBy`（残っている記録が誰のものか）：`this-request`（この `requestId` の記録。201 と、届いていた送信の送り直し）・`self-earlier`（同じ職員が別の操作で先に）・`other-staff`（別の職員が先に）。後の2つでは今回のメモは残っていないので、画面は「記録しました」と言わない（#950。PR #1047 のレビュー）。【推測】：担当の職種の誰か1人が確かめれば閉じる。担当は職種の単位（REQ-605 の2）で、個人の割当がないため。
- **指示した医師への知らせ**：確認メモ 6.7 の `unlinkNotices`（医師の未確認の一覧の応答）の「知らせる相手」に、「取り消した結び付けを指す指示を出した医師」を足す（確認した医師でなくても）。知らせの中身に `followUps[]`（その結び付けの指示ごとに、種類・状態・`contactedPatient`）を足す。既読（確認メモ 7.6）の 403 `not-reviewer` の条件を「その結び付けで確認した医師でも、その結び付けに指示を出した医師でもない」に広げる（`lab_result_unlink_ack` の表は変えない。確認メモ 11節の約束どおり）。#1145 で、同じ検体かもしれない別の報告に対応を指示した医師も、#1199 で、同じ報告の同じ患者への前の結び付けに対応を指示した医師も、この相手に足した（取り込みメモ 6.4.1）。担当の職種への知らせ（上）の相手は変えない。
- 取り消した報告を別の患者に結び付け直しても、前の指示は移らない（新しい結び付けには指示がない）。正しい患者への対応は、正しい患者の側で医師が確認し直してから指示する（REQ-602 の6）。

### 6.8 対応の一覧（REQ-605 の2・4。CASE-03-R6）

`GET /api/lab-followups?scope=role|instructed|all&include=open|attention|closed&limit=`

- `scope=role`：指示の種類の `assignee_role` が読む職員の職種のもの（医師は `physician` の種類）。`scope=instructed`：読む医師が指示したもの（医師だけ）。`scope=all`：医療機関のすべて。
- `include=open`（既定）：開いている指示（`pending`・`unreached`）と、確かめを待つもの（訂正の印のあるもの（6.6。閉じたものを含む。結び付けが生きている指示だけ）、確かめていない取り込めていない訂正の印のあるもの（6.6a。閉じたものを含む）、医師がまだ確かめていない同じ検体の疑いのあるもの（6.6b の `unconfirmed`。完了したものを含む）、担当の職種の確かめのない `unlinkNotices`（6.7））。`include=closed`：`completed`・`withdrawn`・確かめ済みの `stopped_by_unlink`（期間の絞り込み `from`・`before` は `instructed_at` の日本の日付）。
- 行の並び：訂正の印・確かめていない取り込めていない訂正の印・医師がまだ確かめていない同じ検体の疑い・取消の知らせのあるものを先に、その中で `instructed_at` の古い順。【推測】：「何かが変わった」ものを先に見せ、ほかは待たせた順にする。値・検査会社の印で並べない（6.2 の注と同じ。どの結果を急ぐかは医師が種類とメモで指示する）。
- 件数（`totalCount`。上限で切った後も全体の数）、`correctionMarkCount`、`blockedCorrectionCount`（確かめていない取り込めていない訂正の印の数）、`specimenDoubtCount`（医師がまだ確かめていない同じ検体の疑いの数。6.6b）、`unlinkNoticeCount` を先頭に出す。
- 一覧から消えるのは、閉じて（`completed`・`withdrawn`）印（訂正の印・確かめていない取り込めていない訂正の印・医師がまだ確かめていない同じ検体の疑い）も知らせもないものと、確かめた `stopped_by_unlink` だけ。来院しなかった・連絡がつかないものは開いたまま残る（CASE-03-v4、REQ-605 の4）。

### 6.9 患者ごとの読み（X.参照「検査結果」・検査結果の画面・対応の詳細）

- `GET /api/patients/{patientId}/lab-followups?include=` は、その患者のすべての指示（取り下げ・中止を含む。`include` で絞る）を、報告ごとにまとめて返す。患者の結果の表（確認メモ 7.1）の `reports[]` の各報告にも、その報告の生きている結び付けの指示の要約（ID・種類・状態・印）を足す（X.参照で、報告ごとに「対応：電話で連絡（連絡がつかず残す・2回）」のように出すため。確認済みで指示のない報告は `followUps: []` で、画面は「対応の指示なし」と出す。HZ-575）。
- 患者ごとの読みの先頭に、`patientId` に続けて `openCount`（その患者の開いている指示の数）と `openExplainAtVisitCount`（そのうち種類の扱いが `explain_at_visit` のもの）を出す。診察画面が、開いている「受診時に説明」の指示の数を出すため（13節。PR #932 の臨床安全レビューの R3：再診で医師が気づかないと、説明しないまま帰す）。
- 患者ごとの読みの要約は、結果の値を持たない（印は「結果が訂正された」の事実と訂正で変わった項目の名前だけ）。医事職員が読んでも値は出ない。値の並べは詳細（7.4）だけにあり、`record.history.read` を持つ職員にだけ返す（6.6 の8）。
- 取り消した結び付けの指示は、前の患者の患者ごとの読みに `stopped_by_unlink`（または `linkUnlinked` の付いた `completed`・`withdrawn`）として出る。**結果の値（指示のときの値・今の値）、訂正の印、取り込めていない訂正の印、報告の確認の状態は出さない**（報告 ID・採取日・項目の名前の並びだけ。取消の後、報告は別の患者に結び付け直されうるので、報告の今の中身は前の患者のものでない。前の患者の側に結果を残さない約束（確認メモ 6.3・HZ-528）を守りつつ、その患者に連絡した事実は残す。PR #932 の臨床安全レビューの S1・コードレビューの M1）。

## 7. API

### 7.0 権限

| 操作 | 権限（REQ-701 の行） |
| --- | --- |
| 指示・受診時に説明（`explained_at_visit` の完了とその誤記の印）・取り下げ | `lab_result.confirm`（医師。「検査結果の確認」の行。指示は確かめた結果に対して医師が決めること。REQ-605 の1） |
| 試み・ほかの方法の完了・誤記の印・訂正の印の確かめ・取り込めていない訂正の確かめ・取消の知らせの確かめ | `lab_result.respond`（医師・看護師・管理栄養士・医事職員。「結果への対応の記録」の行）。確かめは担当の職種か医師に限る（6.6a の5・6.7）。**訂正の印の確かめは、加えて `record.history.read`（値を読める職種）を要し、医事職員は 403 `cannot-read-values`。医事職員の担当の指示は看護師か医師が確かめる（6.6 の4・8）** |
| 一覧・件数・詳細・患者ごとの読み | `lab_result.respond` の見る操作。詳細の訂正の前後の値（7.1）は、加えて `record.history.read` を持つ職員にだけ返す（6.6 の8） |
| 種類の一覧（選ぶため） | `lab_result.confirm` |
| 種類の登録・変更 | `settings.read`・`settings.update`（管理者。`lab_result_source` と同じ） |

- REQ-701 の表・`PermissionTable` は変えない（`record.history.read`（`Operation.RecordHistoryRead`。`lab-results-review.md` 7節は `record_history.read` と書く同じ操作）は既にある操作で、医師・看護師・管理栄養士が持つ。値を読む線を、検査結果の画面 LR と同じ操作で引く）。管理栄養士は表のとおり記録できる（担当にはならない：`assignee_role` に管理栄養士がない）。
- 患者ごとの読み（7.2・7.4）は応答の先頭に `patientId` を置き、`IPatientAccessAudit.OpenAsync` を通す。書き込みの 409 は中身を返さない。

### 7.1 指示の中身（読みの応答に共通）

`followUpId`、`patientId`、`reportId`、`linkNo`、`reviewId`、種類（`kindId`・`code`・`name`・`handling`・`assigneeRole`）、`memo`、指示した医師（ID・表示の名前）・`instructedAt`、`state`（6.1 の符号）、`attemptCount`、`lastAttempt`（日時・方法・結果・記録した職員）、完了（日時・方法・受付 ID・記録した職員）、取り下げ（日時・職員・理由）、`linkUnlinked`（取消の日時・職員・理由。なければ null）、`correctionMark`（6.6。最新の訂正の ID・取り込みの日時・訂正で変わった項目の名前。なければ null）、`blockedCorrection`（6.6a の1。確認メモ 6.10 の中身に `identitySuspect`・`acknowledged`。なければ null）、`specimenDoubt`（6.6b の2。`{ confirmedByPhysician }` だけ。なければ null）、`reportReviewState`（報告の今の確認の状態。確認メモ 5.4 の符号。訂正の後に医師がまだ確認し直していないことを担当に見せる。6.6 の6）、`contactedPatient`（6.7。取消のない指示では null）、`unlinkAcked`（確かめた職員・日時）。詳細（7.4）だけに、対応の記録の全件（誤記の印の付いた行は印の理由・職員・日時と `after_unlink` つき）と、指示のときの値（根拠の確認の項目の版）と今の値の並べ（訂正の印があるとき）を足す。

- **値の並べは、読む職員が `record.history.read` を持つときだけ返す**（6.6 の8。PR #935 の臨床安全レビューの M1）。持たない職員（医事職員）には、並べの欄を返さず（値・値の ID・単位・基準範囲・検査会社の印のどれも本文に入れない）、`correctionValuesWithheld: true` を返す（画面が「値を出さない」ことを応答から読み、職種から推し量らないため）。`correctionMark` の中身（最新の訂正の ID・取り込みの日時・訂正で変わった項目の名前）は返す。訂正の印の確かめ（6.6 の4）は `resultIds` を要るが、医事職員はその口で 403 なので、値の ID を返さなくても困らない。
- **職員の参照の形**（#950 の実装の PR で決めた）：`{ staffId, displayName, roles }`。`roles` は、その職員が**その行を記録した時点**に持っていた職種（6.3 の「記録した人と職種」。後から職種が変わっても、記録したときの職種を出す）。表示だけに使い、認可には使わない。履歴から求められないときは空の並びで、画面は氏名だけを出す。
- **値の並べの形**（#536 の実装の PR #940 で決めた。コードレビュー M1・臨床安全 S1）：`correctionValues` は `{ items: [...], currentResultIds: [...] }`。`items` は根拠の確認にない今の値（訂正で変わった・足された項目）の並べ（項目・指示のときの値・今の値・単位など）。`currentResultIds` は報告の今の値の ID の全部（値は含めない）で、訂正の印の確かめ（6.6 の4）の `resultIds` は画面がこれをそのまま送る。`items` から ID を作ると、一部の項目だけが訂正された報告で 6.6 の4の照らし（今の値の集合）に合わず、必ず 409 になる。どちらも値の並べを返す職員（上）にだけ返す。

- **結び付けが取り消された指示**（`linkUnlinked` が null でないもの）では、`correctionMark`・`blockedCorrection`・`specimenDoubt`・`reportReviewState` を null にし、詳細（7.4）でも指示のときの値・今の値を返さない（6.6 の3・6.9。PR #932 の臨床安全レビューの S1・コードレビューの M1）。返すのは指示・対応の記録・取消の事実だけ。

### 7.2 一覧

| API | 内容 |
| --- | --- |
| 7.2 `GET /api/patients/{patientId}/lab-followups?include=` | 6.9 |
| 7.3 `GET /api/lab-followups?scope=&include=&limit=` | 6.8。行は 7.1 の要約（記録の全件は持たない）に、**患者を見分ける組**（確認メモ 7.3 と同じ名前・同じ形：`patientId`、`patientNumber`、`name`、`nameKana`、`birthDate`、`age`、`sex`、`hasSameKana`、`hasActiveIdentityLink`。行に平たく並べる）、報告の採取日・検査会社の名前・項目の名前の並びを足す。組み立ては確認メモ 7.3 の (1)〜(4) と同じ（患者 ID をまとめて `GetBannersAsync`、患者 ID を鍵に行の中でだけ組む、欠けたら応答全体を失敗、ログに出さない。HZ-010）。値そのものは出さない（行を開いて詳細で見る）。`unlinkNotices[]`（6.7）を付け、そこにも患者を見分ける組を置く |
| 7.3a `GET /api/lab-followups/count` | `{ role, instructed, all, correctionMarks, blockedCorrections, unlinkNotices }`（体験の設計の左の列の件数。読めないときは画面が「（件数を読み込めません）」） |
| 7.4 `GET /api/patients/{patientId}/lab-followups/{followUpId}` | 指示の詳細（7.1 の全部。結び付けが取り消された指示では値と印を返さない。`record.history.read` を持たない職員（医事職員）には訂正の前後の値を返さず `correctionValuesWithheld: true`。6.6 の8）。先頭に `patientId`。指示の患者がパスの患者でなければ 404（別の患者の指示を、開いている患者の画面に出さない） |

- 7.3・7.3a は、範囲・状態の絞り込み、並び、上限、件数を SQL で行う（#950。PR #940 のコードの推奨 R2・R3。指示をすべて読んでからメモリで絞らない）。条件は 6.1 の `LabFollowUpState` と同じ意味を SQL に写したもので、状態の決まりを変えるときは両方を直す。食い違いは `Issue950FollowUpListTests`（種 950）・`Issue950FollowUpListSqlTests`（種 951）が、一覧・件数・詳細の状態を照らして見つける。
- 7.3 は `OpenAsync` を呼ばずに識別情報を返すので、実装の PR で `patients.md` 5節の表に行を足す（返す範囲：対応の一覧に出る患者の組。呼ばない理由：複数の患者の一覧で、開いた時点で 7.4 が残す。監査：`lab_followups.viewed`（件数・scope・include）。`unlinkNotices` に出た前の患者ごとに `patient.viewed` を残す。lessons「設計メモ・調査」の一覧の識別の欄の教訓）。

### 7.5 書き込み

| API | 内容 |
| --- | --- |
| `POST /api/lab-reports/{reportId}/follow-ups` | 6.2 |
| `POST /api/lab-followups/{followUpId}/actions` | 6.3・6.4・6.5（`entryKind` で分ける） |
| `POST /api/lab-followups/{followUpId}/withdrawal` | 6.5 |
| `POST /api/lab-followups/{followUpId}/correction-acks` | 6.6 の4 |
| `POST /api/lab-followups/{followUpId}/unlink-acks` | 6.7 |
| `POST /api/lab-followups/{followUpId}/blocked-correction-acks` | 6.6a の5 |
| `GET /api/lab-followup-kinds` | 使っている種類（`active`）を `display_order` の順に（医師が選ぶ） |
| `GET/POST/PUT /api/admin/lab-followup-kinds` | 種類の一覧・登録・名前と `active` と `display_order` の変更（5.1） |

- `PUT` の本文には、変える前の値 `expected: { name, active, displayOrder }` が必須（ないか形が違えば 400）。行のロックの中で今の値と比べ、違えば何も変えずに 409 `lab-followup-kind-changed`（別の職員の変更を黙って上書きしない。#1670）。画面は「検査結果への対応の設定」（`experience-design.md` の F-管理-10）。

## 8. 監査

| 符号 | いつ | 中身（患者の情報の文字・メモ・理由は入れない） |
| --- | --- | --- |
| `lab_followup.instructed` | 6.2 | 指示 ID（対象）、患者 ID |
| `lab_followup.completed` | 6.2 の `completeAtVisit`、6.4 | 指示 ID、患者 ID（方法・受付は記録の行にある） |
| `lab_followup.action_recorded` | 6.3 | 指示 ID、患者 ID |
| `lab_followup.action_retracted` | 6.5 | 指示 ID、患者 ID |
| `lab_followup.withdrawn` | 6.5 | 指示 ID、患者 ID |
| `lab_followup.correction_acked`・`lab_followup.blocked_correction_acked`・`lab_followup.unlink_acked` | 6.6・6.6a・6.7 | 指示 ID、患者 ID |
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
| 訂正の後、医師が訂正後の値を確認し直す前に対応済みにする（担当が印を確かめていても） | 409 `lab-report-not-reviewed`。画面は「医師が訂正後の値をまだ確認していない」を出し、医師の確認を待たせる（6.4 の6） |
| 取り込めていない訂正のある結果を対応済みにする | 識別の欄が違う拒否があれば、確かめていても 409 `lab-followup-identity-suspect`（印が消えるか医師が取り下げるまで開いたまま一覧に残る）。ほかの理由で確かめていなければ 409 `lab-followup-blocked-correction-unacknowledged`（6.4 の7） |
| 取り込めていない訂正が、指示の後・閉じた後に届いた | 指示に `blockedCorrection` が付き、閉じた指示も担当の一覧の先頭に出て、確かめるまで残る（6.6a の3） |
| 同じ検体かもしれない別の報告の結び付けが取り消された結果を、対応済みにする（#1169） | X に関わる医師が取消の知らせを確かめたと記録するまで 409 `lab-followup-specimen-doubt`。何も書かず、指示は開いたまま一覧の先頭に残る（6.6b） |
| 上の取消が、詳細・窓を開いた後や、対応済みにした後に起きた（#1169） | 開いた後なら完了が 409 で、画面は読み直して注意を出す。対応済みにした後なら、完了した指示に注意が付いて一覧の先頭に出る。連絡の試みは記録できる |
| 医師が確かめた後に、同じ検体かもしれない別の報告がもう1つ取り消された（#1169） | 新しい取消は確かめていないので、`unconfirmed` に戻り、また止まる |
| 同じ検体の疑いを求める読みに失敗した・応答に `specimenDoubt` の項目がない（#1169） | 応答全体を失敗にする。画面は項目の欠けた応答を「読み込めませんでした」と扱い、「疑いなし」と出さない |
| 結び付けを取り消した後に、その報告が別の患者に結び付け直され、訂正が届いた | 前の患者の指示には訂正の印も取り込めていない訂正の印も付かず、前の患者の一覧・詳細に値が出ない（6.6 の3・6.9）。確かめの口は 409 `lab-followup-link-unlinked` |
| 取消の後に、完了・つながった試みへ誤記の印を付けた | 状態は変わりうるが、取消の知らせは `contactedPatient = true` のまま出る（6.7。印は知らせの中に並べて出す） |
| 医師でない職員が指示・受診時に説明・取り下げをする | 403。拒否の記録 |
| 担当の職種でも医師でもない職員が印・知らせを確かめる | 403 `not-assignee` |
| 二重送信（同じ `requestId`） | 200 で同じ結果。行は1つ |
| 同じ `requestId` で別の報告・別の指示・別の患者・別の中身 | 409 `request-id-reused`。何も書かない。前の操作の中身は返さない |
| 種類が1件も登録されていない・選んだ種類を外した | 指示は 400 `followup-kind-invalid`。画面は管理者に登録を頼む文を出す |
| 「受診時に説明」を、別の患者の受付・取消した受付・別の日の受付で記録する | 409 `lab-result-context-mismatch`・`encounter-cancelled`・`encounter-not-today` |
| 連絡がつかないまま日が過ぎる | `unreached` で一覧に残り、`attemptCount` が増える。日数で目立たせる設定は作らない（11節） |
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
| LF-3 | CASE-01-R4 の後半 | 医師が診察中の P1 の受付で「受診時に説明」を `completeAtVisit` で指示すると、指示と完了（`explained_at_visit`・受付・医師・日時）が1つのトランザクションでできて `completed`。扱いが `contact` の種類では 400、受付なしは 400、別の患者の受付は 409 `lab-result-context-mismatch`、取消した受付は 409、前の日の受付は 409 `encounter-not-today`。説明した日時の日本の日付が受付の診療日と違えば 400 `occurred-not-on-visit-day`、今より後は 400 `occurred-in-future`（指示の口と記録の口の両方。14.2 の臨床安全 R2。#536 の実装の PR で足した）。どの失敗でも指示も完了もできていない |
| LF-4 | REQ-605 の2 | 看護師の種類の指示は看護師の `scope=role` に出て医事職員の `scope=role` に出ない。医事職員の種類は逆。医師の種類は医師の `scope=role` に出る。`scope=instructed` に指示した医師の分だけが出る。件数（7.3a）が一覧と一致する |
| LF-5 | REQ-605 の3・4 | 看護師が不通の試みを2回記録すると `unreached`・`attemptCount = 2` で一覧に残る。つながった試みで `pending` に戻り、閉じない。完了で `completed` になり `include=open` から消える。記録した職員・日時・方法・結果が全件残る |
| LF-6 | 状態の移り変わり | 完了を誤記の印で打ち消すと開いた状態に戻り一覧に再び出る。試みの誤記の印は `attemptCount` から外れる。誤記の印の誤記は 422、二度の印は 409。取り下げで `withdrawn`、閉じた指示の取り下げは 409。DB の試験：閉じた指示・取り下げた指示・取り消された結び付けの指示に試み・完了の行を直接 INSERT するとトリガーが `ZR007`（次の空き）で拒み、完了が2つ生きる INSERT も拒む。`after_unlink` が取消の行の有無と違う誤記の印の INSERT（取消のない指示に `true`、取消のある指示に `false`）も拒み、`attempt`・`completion` に `after_unlink` を入れた行・`retraction` で NULL の行は CHECK が拒む。取消のある指示への訂正の確かめ・取り込めていない訂正の確かめの直接の INSERT もトリガーが拒む |
| LF-7 | REQ-602 の5 | 開いた指示（`pending`・`unreached`）がある結び付けを医事職員が取り消すと、指示は `stopped_by_unlink` になり（消えない）、担当の職種の一覧の `unlinkNotices` に前の患者の組つきで出て、確かめるまで残る。完了した指示は `completed` のまま `linkUnlinked` が付き、知らせに `contactedPatient = true` で出る。指示した医師（確認した医師と別の医師にする）の未確認の一覧の `unlinkNotices` に `followUps[]` つきで出て、既読にできる（確認も指示もしていない医師は 403）。取消の後の試み・完了・指示は 409。取り下げた後に取り消した指示は `withdrawn` のままで、取り下げの前のつながった試みがあれば知らせに出て、なければ出ない。**取消の後に、完了・つながった試みへ誤記の印を付けても、知らせは `contactedPatient = true` のまま出続ける**（`completed` の指示：完了に印を付けて状態が `stopped_by_unlink` に変わっても出る。`withdrawn` の指示：つながった試みに印を付けても出る。指示した医師の `followUps[]` の `contactedPatient` も真のまま）。取消の後の印は知らせの中に印の理由・職員・日時つきで出る。取消の前に付けた印は、今のとおり `contactedPatient` から外れる（PR #932 の臨床安全レビューの S3） |
| LF-8 | REQ-602 の6 | 取り消した報告を P2 に結び付け直すと、P2 の側に指示はなく、P1 の側に `stopped_by_unlink` が残る。P2 で確認し直して指示すると、新しい指示が P2 に結び付く。P1 の患者ごとの読みに結果の値が出ない。**P1 の側の指示（`stopped_by_unlink` のもの、`completed` で `linkUnlinked` のもの、`withdrawn` で `linkUnlinked` のもの）を残したまま P2 に結び付け直し、その後に値を変える訂正と識別の欄の違う拒まれる訂正を取り込んでも、P1 の指示に `correctionMark`・`blockedCorrection`・`reportReviewState` が付かず（null）、看護師の `include=open` の一覧・件数（7.3a の `correctionMarks`・`blockedCorrections`）に P1 の行が出ない。P1 の 7.2・7.4 の生の応答の本文に、P2 の値（訂正前・訂正後とも）・値の ID が含まれない。P1 の指示への訂正の確かめ・取り込めていない訂正の確かめは 409 `lab-followup-link-unlinked` で何も書かない**（PR #932 の臨床安全レビューの S1・コードレビューの M1）。P2 の側では、結び付け直した新しい結び付けに確認がないので、確認の状態は「未確認」で、訂正の事実は確認の状態と別の「訂正あり」の印（確認メモ 7.1 の `correctionState`）で出る（確認メモ 5.4。「未確認（訂正あり）」は、その結び付けに確認が1つ以上あるときだけ） |
| LF-9 | REQ-604 の6の後半 | 指示の後に1項目の訂正を取り込むと `correctionMark` が付き、一覧の先頭に出る。印のある開いた指示の完了は 409 `lab-followup-correction-unacknowledged`。担当の職種の職員が確かめると印が消え、完了できる。担当でない職種（看護師の種類を医事職員が）は 403。**医事職員と値（PR #935 の臨床安全レビューの M1。6.6 の8）**：担当が医事職員の種類の指示に訂正の印が付いたとき、(1) 医事職員が読む 7.4 の生の応答の本文に、訂正の前後の値・値の ID・単位・基準範囲・検査会社の印が含まれず、`correctionValuesWithheld = true`、`correctionMark` の項目の名前は含まれる。同じ指示を看護師・医師が読むと値の並べが返る。7.2・7.3 の応答にも医事職員の読みで値が入らない。(2) 医事職員の訂正の印の確かめは 403 `cannot-read-values` で何も書かず、拒否の記録が残り、印は消えない。医事職員の完了は 409 `lab-followup-correction-unacknowledged` のまま。(3) 看護師が確かめると印が消え、報告が確認済みなら医事職員が完了できる。医師が確かめても同じ。管理栄養士は 403 `not-assignee`。(4) 医師が取り下げて指示し直せる。もう一度訂正すると印がまた付く。完了した指示にも印が付く。値の変わらない再報告（確認メモ 6.4 の5）では印が付かない。指示の前に入った訂正では付かない。**医師の確認し直し（PR #932 の臨床安全レビューの S2）**：開いた指示の後に訂正を取り込み、看護師が印を確かめても、報告が「未確認（訂正あり）」の間は、看護師の完了も医師の完了（`explained_at_visit` を含む）も 409 `lab-report-not-reviewed` で何も書かず、一覧と詳細の `reportReviewState` が未確認（訂正あり）を示す。その間も連絡の試みは記録できる。医師が訂正後の値を確認し直す（確認済みに戻る）と、看護師が完了できる。確認し直した後に印を確かめていなければ、今のとおり `lab-followup-correction-unacknowledged` |
| LF-10 | 共通の【患者の照合】 | 指示・試み・完了・誤記の印・取り下げ・2つの確かめのそれぞれで、別の患者の `patientId` を送ると 409 `lab-result-context-mismatch`、何も書かれず拒否の記録が残る。DB の試験：結び付けと違う患者・違う報告の指示、別の結び付けの確認を根拠にした指示、指示と違う患者の記録・取り下げ・確かめ、別の報告の訂正を指す確かめ、取り消されていない結び付けを指す取消の確かめを直接 INSERT すると外部キーが拒む |
| LF-11 | CASE-03-S1 | 同じ読みの P3・P3' で、P3 の結果の指示と連絡の記録・完了が P3 だけに結び付き、P3' の一覧・患者ごとの読み・件数が変わらない。一覧の各行の患者 ID・患者番号・氏名・カナ・生年月日が同じ患者の組で、報告と患者の組が結び付けの組と同じ（HZ-010） |
| LF-12 | 冪等キー | 指示・記録・取り下げ・確かめのそれぞれで、二重送信（同時を含む）は 200 で行が1つ。同じ `requestId` で別の報告・別の指示・別の患者・別の中身は 409 `request-id-reused` で何も書かず、前の中身を返さない。取消の後の送り直しも 200（冪等キーを状態より先に見る） |
| LF-13 | 医療機関の分離 | 別の医療機関に同じ受付番号・同じ種類の符号の報告と指示を作っても、7.2〜7.4・件数に出ず、書き込みは 404（`TenantIsolation` の場合に足す） |
| LF-14 | 認可 | 7.0 の表を REQ-701 の表と `PermissionTable` に照らす。管理者は種類を登録でき、診療の操作は 403 |
| LF-15 | CASE-03-R5・R6・v4 | 確認 → 指示 → 不通 → つながった → 受診時に説明して完了、の各時点で、報告が「未確認」「対応待ち」「対応済み」のどれかとして一覧（確認メモ 7.3 か、この設計メモの 7.3。対応済みは `include=closed`）に出る。来院しなかった（予約が来院せず）場合は開いたまま一覧に残る |
| LF-16 | 種類の設定 | 符号・扱い・担当の職種を変える UPDATE はトリガーが拒む。名前を変えても出ている指示の担当の一覧は変わらない。`active` を外した種類は選べず（400）、出ている指示はそのまま一覧に残る |
| LF-17 | 順番を変えても成り立つ（`design-and-verification.md` 3.5。種を固定） | 指示、試み、完了、誤記の印、取り下げ、訂正の取り込み、識別の欄の違う訂正の取り込み（拒まれる）、医師の確認し直し、訂正の確かめ、取り込めていない訂正の確かめ、結び付けの取消、結び付け直し（別の患者へ）、結び付け直しの後の訂正、取消の後の誤記の印、別の患者を名乗る操作を乱数で並べ、操作ごとに「指示・記録の患者＝結び付けの患者」「生きている完了は指示ごとに多くて1つ」「取り消された結び付けの指示に、取消の後の試み・完了がない」「印のある開いた指示が完了していない」「状態は 6.1 の表と1つだけ一致する」に加えて、「**取り消された結び付けの指示に、訂正の印・取り込めていない訂正の印・値がない**（S1）」「**取消の時点で `contactedPatient` が真だった指示は、取消の後のどの操作の後も知らせの `contactedPatient` が真**（確かめるまで知らせに出る。S3）」「**完了の行を足した時点で、報告は確認済みで、`identity-changed` の当てはまる拒否がなかった**（S2・S4）」を確かめる。落ちたら種と操作の列を出す |
| LF-18 | 監査 | 8節の符号が残り、監査の行にメモ・理由・方法の文字が入らない |
| LF-19 | 取り込めていない訂正（PR #932 の臨床安全レビューの S4。確認メモ 6.10） | (1) 開いた指示の後に、識別の欄の違う訂正（`identity-changed`）が拒まれると、指示に `blockedCorrection`（`identitySuspect = true`）が付き、担当の職種の `include=open` の先頭に出て、件数 `blockedCorrections` に数える。担当が確かめても、看護師の完了・医師の完了は 409 `lab-followup-identity-suspect` で何も書かず、指示は開いたまま一覧に残る。医師は取り下げられる。検査会社の受けられる訂正が入って印が消えると（確認メモ 6.10 の6）、今のとおり訂正の印と確認し直しを経て完了できる。(2) 完了した指示の後に `identity-changed` が拒まれると、閉じた指示が `include=open` の先頭に出て、確かめるまで残る（確かめた後は `include=closed` だけ）。(3) ほかの理由（`item-missing` など）では、確かめるまで完了が 409 `lab-followup-blocked-correction-unacknowledged`、確かめた後は完了できる。(4) 同じ中身の拒否が繰り返し届いても、確かめた指示に印の求めは戻らない。中身の違う拒否では戻る。(5) 担当でない職種は 403 `not-assignee`、別の患者の `patientId` は 409。(6) `completeAtVisit` は印のある報告で 409（指示も完了も書かない）。(7) 結び付けが取り消された指示には付かない（LF-8） |
| LF-20 | 同じ検体の疑いの注意（#1169 の受入条件1。6.6b の1〜3） | P1 に A と X が結び付き、医師Bが X だけを確認して指示した後に A を取り消すと、X の指示の `specimenDoubt` が 7.2・7.3・7.4・患者の結果の表の `followUps[]` のすべてで `{ confirmedByPhysician: false }` になり、担当の `include=open` の先頭に出て、`specimenDoubtCount` が増える。担当が看護師の種類・医事職員の種類の両方。場面：採取日だけ同じ、ファイルの指示だけ同じ、A の取消の後に理由つきで手で結び付けた X |
| LF-21 | 当たらない対応は変わらない（同2） | 次のどれでも `specimenDoubt` は null、並び・件数は A の取消の前と同じ、完了は 201：採取日も指示も違う A の取消、A が別の患者 P1' への結び付けで取り消された、X 自身の前の結び付けの取消（結び付け直した後の指示）、別の医療機関の同じ採取日・同じ受付番号の取消、当たる A が生きたまま |
| LF-22 | 完了の止めと外し方（同3。6.6b の5） | `unconfirmed` の間、看護師・医事職員の完了、医師の `explained_at_visit` の完了、`completeAtVisit` の指示は 409 `lab-followup-specimen-doubt` で、指示・完了の行も監査の成功の行も増えない。連絡の試み・誤記の印・取り下げは通る。A だけを確認した医師Aが既読にしても止まったまま。医師B（X を確認）が既読にすると `confirmedByPhysician: true` になり、看護師が完了できる。X を確認せず指示だけを出した医師の既読でも外れる。当たる取消が2つなら、両方の既読が要る。医師Bが、X が届く前に A の取消を既読にしていて、後から X を確認した場合は、初めから `true` で完了できる |
| LF-23 | 結び付け直し（6.6b の1） | 医師が既読にする前に A を P1 に結び付け直しても、`unconfirmed` のままで完了は 409。既読にすると null になる。逆の順（既読で `true` になった後に A を P1 に結び付け直す）でも null になる（許した残る危険。15節）。A を別の患者 P1' に結び付け直した場合は、既読の後も `true` で注意が残る。既読の後に別の当たる報告が取り消されると `false` に戻り、また止まる |
| LF-24 | 伝えた後の疑いと、消える場合（6.6b の3・6） | 完了した指示の後に A を取り消すと、`include=open` の先頭に出て、医師の既読で `include=closed` だけになる（注意は残る）。取り下げた指示は `include=open` に出ない。X の結び付けを取り消すと、X の指示の `specimenDoubt` は null で、6.7 の知らせに替わる。つながった試みのある指示を取り下げただけでは担当に知らせが出ず、その後に X の結び付けを取り消すと、取り下げた指示が `contactedPatient = true` で `unlinkNotices[]` に出る（6.6b の5）。完了を誤記の印で打ち消すと、開いた状態で、疑いも止めも残る |
| LF-25 | 返す情報（同4。6.6b の2） | A に対応の指示がない状態で、看護師・医事職員・管理栄養士・医師が読む 7.2〜7.4 の**生の応答**に、A の報告 ID・結び付け ID・受付番号・採取日（X と違う日にする）、取消の理由・職員、A を結び付け直した先の患者 P1' の ID・氏名が含まれない。`specimenDoubt` の項目は `confirmedByPhysician` の1つだけ。医事職員の応答に値が増えない。閲覧の記録は P1 の分だけで、件数は今と同じ |
| LF-26 | 同時と順番（6.6b の4・6。種を固定） | A の取消と X の完了を同時に送り、どちらが先でも 500・行き詰まりにならず、終わった後に「完了していない」か「完了して `unconfirmed` が付き一覧に出ている」のどちらか。LF-17 の操作の列に、A の取り込み・取消・結び付け直し、X の取り込み・手の結び付け、医師の既読を足し、操作ごとに、試験の側の記録から求めた疑いが、7.2・7.3・7.4 の `specimenDoubt`・`specimenDoubtCount`・並びと一致する。「完了の行を足した時点で `unconfirmed` でなかった」「`unconfirmed` の指示には、その取消の知らせが未読で出ている医師が必ずいる」（止めを外せる）も確かめる |
| LF-27 | 書き出しと取り込みの往復（6.6b の7） | 完了の後に A を取り消した指示、`unconfirmed`・`confirmed` の指示を含む書き出しが拒まれずに入り、取り込み先で `specimenDoubt` と完了の止めが同じ |
| LF-28 | 医師の知らせの `remaining[]`（6.6b の8） | `concernsMe`：X を確認した医師と、確認せず X に指示だけを出した医師では真、A だけを確認した医師では偽。X を前の結び付けでだけ確認した医師（X は取り消した後に P1 に結び付け直されている）では偽。`concernsMe` が真の X の指示の止めは、その医師の既読で外れ、偽なら外れない（LF-22 と同じ状態で照らす）。`toldPatient`：つながった試み・完了で真、取り下げた後も真、不通だけ・指示なし・誤記の印で打ち消した後は偽。同じ患者の別の報告に伝えた記録では真にならない |

わざと壊して試験が落ちるかを見る（主な防御を作るので行う）：6.2 の4（患者の照らし）を外す、6.4 の5（訂正の印で完了を止める）を外す、5.3 の取消の後を拒むトリガーを外す、6.1 で `completed` と `stopped_by_unlink` の順を入れ替える、6.6 の1で「最新の訂正」を「最初の訂正」にする、冪等キーの中身の比べを外す、**6.6 の1・6.6a の1で「結び付けに取消の行がない」を外す、6.4 の6（確認の状態で完了を止める）を外す、6.7 の `contactedPatient` で `after_unlink` を見ずにすべての誤記の印を数える、6.4 の7で `identity-changed` の止めを外す**、**6.6 の4で `record.history.read` の止めを外す、7.1 で値の並べを職種で絞らずに返す**、の12で、それぞれ LF-10・LF-9・LF-6・LF-7・LF-9・LF-12・LF-8・LF-9・LF-7・LF-19・LF-9・LF-9 が落ちることを、実装の PR の「確かめたこと」に書く。

#1169 の実装の PR では、次を1つずつ壊して落ちることも確かめる：条件を「同じ患者の取消なら全部」にする → LF-21、「結び付けが生きている」を外す → LF-24、6.4 の7a を外す → LF-22、6.2 の7の止めを外す → LF-22、既読を「医師なら誰のものでも」にする → LF-22、当たる取消の「全部」を「どれか1つ」にする → LF-22・LF-23、結び付け直しだけで消す（`sameSpecimenUnlinked` をそのまま使う） → LF-23、完了した指示を `include=open` に入れない → LF-24、`specimenDoubt` に取消の理由を足す → LF-25、`concernsMe` を `reviewedByMe` と同じにする → LF-28、`toldPatient` で取り下げた指示を数えない → LF-28。

### 10.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- `scripts/dev-app.sh` で起動し、医事職員で架空のファイルを取り込み、医師Aで確認 → 指示（電話で連絡）を `curl` で通す。看護師で一覧 → 不通の試み → つながった試み → 完了を通し、状態と DB の行を見る。
- 医師Aで P1 の受付を開いた状態で「受診時に説明」を `completeAtVisit` で記録し、別の患者の受付を送って 409 になることを見る。
- 指示の後に訂正を取り込み、看護師の一覧に印が出て、完了が 409、確かめても医師が確認し直すまで 409 `lab-report-not-reviewed`、医師が確認し直した後に完了できることを見る。
- 医事職員の種類の指示の後に訂正を取り込み、医事職員で 7.4 を `curl` で読んで生の応答に値がないこと、訂正の印の確かめが 403 `cannot-read-values` になること、看護師が確かめた後（医師が確認し直した後）に医事職員が完了できることを見る（6.6 の8）。
- 指示の後に識別の欄の違う訂正を取り込んで拒ませ、看護師の一覧の先頭に出て、完了が 409 `lab-followup-identity-suspect` になることを見る。
- 結び付けを取り消して別の患者に結び付け直し、訂正を取り込んだ後、前の患者の詳細（7.4）と看護師の一覧の生の応答に、値・印が出ないことを `curl` で見る。
- 開いた指示のある結び付けを取り消し、看護師の一覧と医師Aの未確認の一覧に知らせが出て、確かめで消えることを見る。
- （#1169）同じ採取日の A と X を取り込み、X を確認して「電話で連絡」を指示し、A の結び付けを取り消す。医事職員と看護師の 7.3・7.4 の生の応答に `specimenDoubt` だけが増えたこと、完了が 409 になること、医師が未確認の一覧の知らせを確かめたと記録した後に完了できることを見る。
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

**#949 で実装した（形の版26）。** #536 の実装の PR #940 では行わず、PM の判断で続きのチケット #949 に分けていた（PR #940 のコードレビュー M7）。項目の種類・規則の符号・古い版の扱いの一覧は `tenant-export.md` 26節にある。この節は、対応の決まり（5節・6節）から決まる「何を照らし、何を照らさないか」と「入れる順」を持つ。

- 7つの表（`lab_followup_kind`・`lab_followup`・`lab_followup_action`・`lab_followup_withdrawal`・`lab_followup_correction_ack`・`lab_followup_unlink_ack`・`lab_followup_blocked_ack`）を、書き出しの 4.2 の表と項目の種類（`orders/lab_followup_kind.ndjson` など。項目の名前は列の名前の lowerCamelCase）に足し、形の版を1つ上げた。古い版の書き出しは7つを0件として読む（足すだけの変更）。種類の表は `lab_result_source` と同じく書き出しの行から作る。
- 取り込みで確かめること（値の決まりは、API の入口と同じ関数 `LabFollowUpRules` を呼ぶ）：
  - 種類：符号・名前・扱い・担当の職種の書式と CHECK（5.1）、`explain_at_visit` なら医師。名前は API と同じ文字の検査（制御文字・見えない文字）を通す（lessons「設計メモ・調査」の、書き出しが境界の守りを迂回する別の入口になる教訓）。変えた職員が、その時点で `settings.update` を持つ。
  - 指示：結び付け・確認・種類が書き出しの中にあり、結び付けの患者・報告と同じ。根拠の確認が同じ結び付けのもの。指示した職員が、指示の時点で `lab_result.confirm` を持つ（時点の職種）。メモの文字の検査。同じ結び付け・同じ種類に、一度も閉じていない（完了の行も取り下げの行もない）指示が2つ以上ない（下の「入れる順」の後の説明）。
  - 記録：指示が書き出しの中にあり、患者が指示の患者と同じ。種類ごとの列の組（5.3 の CHECK）。誤記の印が同じ指示の `retraction` でない行を指し、1つの行に多くて1つ。生きている完了が指示ごとに多くて1つ。記録した職員の時点の職種（`explained_at_visit` の完了とその誤記の印は `lab_result.confirm`、ほかは `lab_result.respond`）。`explained_at_visit` の受付が書き出しの中にあり、患者が指示の患者と同じ（Reception の公開の読みで照らす）。`occurred_at <= recorded_at`（1つの行の中の比べ）。
  - **受診時に説明の日付（HZ-578）は取り込みでも照らす**：説明した日時（`occurred_at`）の日本の日付が、受付の診療日と同じ（`orders.lab_followup_not_on_visit_day`）。API が2つの口で必ず守り（6.2 の7・6.4 の3）、受付の診療日は後から変わらないので、正しい書き出しは反しない。照らさないと、別の日の受付に付けた「説明した」が書き出しの経路だけで入る。**受付が取り消されているかは照らさない**：受付の取消を止める条件に対応の記録は入っておらず、説明を記録した後に受付を取り消すのは今の API で通る操作なので、拒むと正しい書き出しが戻せない。
  - 取り下げ：指示が書き出しの中にあり患者が同じ。職員の時点の職種が `lab_result.confirm`。取り下げのある指示に生きている完了がない。
  - 「生きている完了」は、取消の時点（取消がなければ今）で数える：`after_unlink = false` の印がない完了。取消の後の印（`true`）が付いた完了は、取消の時点では生きていたので数える（取消の後に別の完了は足せない）。
  - 誤記の印の `after_unlink`：`true` なら指示の結び付けに取消の行が書き出しの中にある（構造の照らし。時刻は比べない）。`false` の印は取消の前に、`true` の印は取消の後に入れる（下の入れる順。トリガーが一致を確かめる）。
  - 確かめ：訂正の確かめの訂正が同じ報告の訂正。取り込めていない訂正の確かめの拒否の子の行が同じ報告のもの。取消の確かめの結び付けに取消の行があり、指示の結び付けと同じ。
  - 確かめた職員の時点の職種（6.6節・6.6a・6.7 とそろえる。#949 の PM の判断2）：
    - 訂正の確かめ：`lab_result.respond` と `record.history.read` の両方（**値を読めない医事職員の行は拒む**。6.6 の8）。加えて、医師か、指示の種類の `assignee_role` が看護師・医事職員のときの看護師。
    - 取消の確かめ・取り込めていない訂正の確かめ：`lab_result.respond` に加えて、指示の種類の `assignee_role` の職種か医師。
    - **担当の職種（`assignee_role`）は取り込みでも照らす**：操作の権限だけだと、担当でない職種（管理栄養士など）の確かめが入り、担当の一覧から印・知らせが消える。種類の `assignee_role` は変えられない（5.1。トリガーが拒む）ので、いまの種類の行で過去の確かめを照らしても、正しい書き出しは反しない。
  - **確かめと取消**：「訂正の確かめ・取り込めていない訂正の確かめの指示の結び付けに、取消の行がない」とは確かめない（この節の前の版はそう書いていたが、誤り。確かめた後に結び付けを取り消すのは正しい操作で、その書き出しまで拒む）。代わりに、その結び付けの**次の結び付け**（同じ報告の番号が1つ後）の `linked_at` より後に届いた訂正（取り込みの `imported_at`）・拒否（`rejected_at`）を確かめた行だけを拒む（`orders.lab_followup_ack_on_unlinked`）。正しい操作では「届く → 画面で見て確かめる → 取り消す → 取消を見て結び付け直す」と、どの間にも前の操作の結果を読むことが挟まるので、この2つの時刻が逆になることはない（下の「時刻の前後は確かめない」の、同時に重なりうるトランザクションの比べに当たらない）。取り消したまま結び付け直していない報告では、この照らしは効かない（取消のある指示に訂正の印は出ず、入っても一覧に影響しない）。
  - **別々のトランザクションの `now()` どうしの前後は確かめない**（指示と記録、取消と記録、訂正と確かめの時刻。`occurred_at` の下限（5.3 の「指示の1日前」）も照らさない）。どれもアプリの勧告ロックとトリガーが書くときに守った順で、書き出しの中で時刻を比べると、同時に送られた正しい操作で逆順になりうる（lessons「全員」の #926 の教訓）。構造で決まること（生きている完了が1つ、取り下げと完了が両立しない）だけを確かめる。
- **入れる順**（5.2〜5.7 のトリガーが、取り消した結び付けへの指示・記録・訂正と取り込めていない訂正の確かめ、閉じた指示への記録、同じ種類の開いた指示の重なりを拒むので、元の操作の順にしか通らない）：
  1. 種類は検査の部分の始めに入れる。拒んだ取り込みと拒んだ訂正の子の行は、結び付けより前に入れる（取り込めていない訂正の確かめが指し、その確かめは取消の前にしか入らない）。
  2. 報告・訂正・値の後、結び付けの番号の順に「結び付け → 確認 → 対応（3・4） → 取消 → `after_unlink = true` の誤記の印 → 取消の確かめ → 取消の知らせの既読」。
  3. その結び付けの指示を、**一度でも閉じたもの（完了か取り下げの行があるもの。完了に誤記の印が付いて開き直したものを含む）を先に、一度も閉じていないものを後に**、1つずつ入れる。1つの指示の中は次の順：
     - 試み（それぞれ、`after_unlink = false` の誤記の印があれば直後に）
     - `after_unlink = false` の印で打ち消された完了と、その印を、1組ずつ
     - 取消の時点で生きていた完了（印がないか、印が `after_unlink = true`）
     - 取り下げ。**取り下げた指示に打ち消された完了があれば、完了とその誤記の印を先に、取り下げを後に入れる**（トリガーは、取り下げた後の完了と、生きている完了がある指示の取り下げを拒む）
     - 開いて残る指示（打ち消された完了だけがあり、生きている完了も取り下げもない）では、最後の組の誤記の印だけを、その結び付けの指示を全部入れた後に回す。それまで「閉じた形」のままなので、同じ種類の次の指示がトリガーに当たらない
  4. 訂正の確かめ → 取り込めていない訂正の確かめ。

  並べるのは行の種類と誤記の印のつながり（構造）で、`recorded_at` の時刻の順に頼らない（同時に送られた正しい操作で時刻が逆になりうる。lessons「全員」の #926 の教訓。時刻は同じ段の中の並びを決めるのにだけ使う）。
- **同じ種類の開いた指示が2つある書き出し**：完了した指示の後に同じ種類の指示を出し、前の完了に誤記の印を付けると、同じ種類の開いた指示が2つになる（トリガーと 6.2 の5は、指示を出すときだけを見る）。API が受ける正しい操作なので、取り込みも拒まない（#949 の PM の判断1。API の側で拒む設計にはしない）。3 の並べ方で入る。一度も閉じていない指示が同じ種類に2つある並びは、どの操作の順でもできないので、アプリの確かめで拒む（`orders.lab_followup_multiple_open`）。
- 並べた順でトリガーに当たる書き出しは、何かを書く前にアプリの確かめで止め、規則の符号を返す（`PostgresException` を運用者に見せない。書き出しの 20.8）。
- **古い版の知らせ**：版16〜25の書き出しを取り込むと、知らせ `orders.lab_followup_not_in_export`（項目の種類 `orders.lab_followup`。件数なし）をいつも出す。栄養指導の依頼（書き出しの 20.11 の「古い版」）と同じ形にした。版25は #536 の後の版で、元の医療機関に開いた指示があっても書き出しにはなく、取り込み先では誰の一覧にも出ない（HZ-574）。元に対応があったかは古い目録から分からないので、0件かもしれなくても出す。版15以下の書き出しは対応の機能より前のもので、検査そのものがない知らせ `orders.lab_not_in_export` が出るので、重ねて出さない。
- **取消の知らせの既読（確認メモ 5.5）の相手**：6.7 が知らせの相手を「確認した、または指示した医師」に広げたので、取り込みの照らし（書き出しの 20.12 の (C)。`orders.lab_result_ack_not_reviewer`）も同じに広げた。#536 の実装では取り込みを直しておらず、指示だけを出した医師の既読がある書き出しを拒んでいた。版25以下には指示の行がなく、指示だけを出した医師かどうかを照らせないので、確認した職員でなければ、既読の時点で `lab_result.confirm` を持っていたことだけを照らす。
- **同じ検体の疑い（6.6b。#1169）は書き出しに足さない**：表も列もなく、形の版も上げない。取り込みの照らしも足さない（6.6b の7）。

## 13. 画面と操作の流れ

（画面設計担当 `ux-designer` が書いた。重さは「新しい画面・面を足す」に当たる（対応の一覧と対応の詳細が新しい面、X.参照「検査結果」と確かめの窓に指示の操作が加わる）ので、見本（`design/mocks/lf-*.html`）つきで書き、設計メモの PR として確かめてから取り込む。`design-and-verification.md` 2.1。）

この節の読み方：13.0 は、構造の設計がこの節に求めた項目と、答えが書いてある小節の対応。13.1 以降が画面の設計の本体。決まり（`ui-guidelines.md`・`experience-design.md`・`visual-design.md`・`ui-writing.md`）の ID に拠らない設計の判断には、判断の後に根拠の種類（`公開資料`・`一般の原則`・`推測`）を書いた（`ux-design-quality.md` 6.2）。

### 13.0 求められた項目と、答えの場所

| 求められた項目 | 答え |
| --- | --- |
| 置き場 | 13.2 |
| 患者を見分ける組 | 13.3（一覧）・13.4（詳細）・13.8 |
| 種類の選び方 | 13.7 の1 |
| 医師がまだ確認し直していない場合 | 13.6 の1 |
| 取り込めていない訂正 | 13.6 の3 |
| 取り消された結び付け | 13.6 の4 |
| 確認の窓への指示の表示 | 13.7 の2・3 |
| 診察画面の「受診時に説明」の件数 | 13.7 の5 |
| 状態の言葉・訂正の印 | 13.5・13.6 の2 |
| 取消の知らせ | 13.6 の4・13.8 |
| 重い操作の確かめの窓 | 13.8 |
| 確認済みで指示のない報告 | 13.7 の4 |
| 医事職員と訂正の値（PR #935 の臨床安全レビューの M1） | 13.4 の6・13.6 の2・13.14（API は 6.6 の8・7.1） |
| 文面を作らない | 13.14 |
| 臨床安全 R5（「患者に伝えた」の出どころ） | 14.2 に申し送り |

構造の設計がこの節に求めること（原文）：

- **置き場**：体験の設計 3.2 の業務の組「対応待ちの一覧【M3-07】」（今は「看護師・医師」と書いてある。REQ-605 の2の担当の職種に医事職員がいるので、医事職員にも出す。体験の設計の表を直すかは `ux-designer` が決める）。左の列の件数は 7.3a。対応の詳細は「開いている患者」の組の中に置き、一覧から開くときは患者を開く口（`patients-ui.md` 2.2）を通す（確認メモ 13.2 の LP → LR と同じ。HZ-006・007）。指示は、確認の確かめの窓（確認メモ 13.5）の後と X.参照「検査結果」・検査結果の画面の報告から出す（体験の設計 F-医師-6 の「確認済みにし、対応を指示する【M3-07】」）。
- **患者を見分ける**：一覧の行・知らせ・詳細の見出しに患者を見分ける組（患者番号・氏名・カナ・生年月日と年齢・性別・同じ読みの印）を出す。電話をかける場面（F-看護-3）なので、連絡先は開いた患者の基本情報（既存の読み）から出し、一覧の行の組と詳細の患者を照らす。詳細の応答の先頭の `patientId` を開いている患者と照らし、違う応答・切り替える前の遅れて届いた応答は捨てる（確認メモ 13.8 と同じ。LS-1・LS-2 の形）。
- **種類の選び方**：既定の種類を置かない。値・印で並びを変えない（6.2 の注）。種類が1件もないときの文。
- **医師がまだ確認し直していない**（6.4 の6。PR #932 の臨床安全レビューの S2）：`reportReviewState` が未確認（訂正あり）の指示は、対応の一覧の行と詳細に「医師が訂正後の値をまだ確認していません」の趣旨を文字で出し、［対応済みにする］は押せない理由を文で出す（409 になる前に）。電話で伝える前に担当が気づく場所（行と詳細の見出しの近く）に置く。
- **取り込めていない訂正**（6.6a。S4）：`blockedCorrection` を一覧の行と詳細に文字で出す。`identitySuspect` が真なら「検体の取り違えの疑いがあります。この結果を伝えないでください。医師に確かめてください」の趣旨を目立たせ、［対応済みにする］は押せない理由を出す。閉じた指示に出たときは「伝えた後に分かった」ことが分かる言葉にする。確かめの操作を置く。
- **結び付けが取り消された指示**：値・訂正の印を出さない（API が返さない。6.9）。画面も前の患者の側で報告の値の表へ移る導線を置かない。
- **確認の窓（確認メモ 13.5）に、その報告の指示を出す**（S2 の続き）：訂正の後に医師が確認し直すとき、その報告の指示（開いたもの・閉じたもの、状態、`contactedPatient` に当たる「患者に伝えた」の有無）を並べ、指示のままでよいか、取り下げて指示し直すか、伝え直しの指示を出すかを決められるようにする（6.6 の5）。
- **診察画面に、開いている「受診時に説明」の数を出す**（臨床安全レビューの R3）：患者の診察画面（帯2の近く、または X.参照「検査結果」の見出し）に、その患者の開いている指示のうち `explain_at_visit` のものの数（6.9 の `openExplainAtVisitCount`）を文字で出す。CASE-03 で、医師が再診のときに開いている指示に気づかず、説明しないまま帰すのを防ぐ。0件なら出さない。読めないときは「（件数を読み込めません）」。
- **状態の言葉**：6.1 の5つを文字で出し（色だけにしない）、`unreached` は回数と最後の試みを並べる。`completed` の `linkUnlinked` は「対応済み（後で結び付けが取り消された）」のように中止と見分けられる言葉にする。
- **訂正の印**：一覧の行と詳細に文字で出し、詳細で指示のときの値と今の値を並べ、確かめの操作を置く。印のある間の［対応済みにする］は、押すと 409 になる前に確かめを促す形にする（押せない理由を文で出す）。
- **取消の知らせ**：`contactedPatient` の行は目立たせ、「この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください」の趣旨の文を出す（文言は `ux-designer`）。確かめはメモを入れられる確かめの窓で、最初のフォーカスは［やめる］。
- **重い操作**：対応済みにする・取り下げ・誤記の印は確かめの窓を通す（`ui-guidelines.md` 5節の当てはめは `ux-designer`）。「受診時に説明」の `completeAtVisit` は、診察画面の受付の患者と報告の患者が同じときだけ出す。
- **確認済みで指示のない報告**：X.参照・検査結果の画面で「対応の指示なし」と文字で出す（HZ-575）。
- **文面を作らない**：電話の台本・案内の文を画面に出さない（REQ-605 の6）。

### 13.1 体験の設計のどこに当たるか

| 場面 | 症例 | 画面 | 最優先で見るもの |
| --- | --- | --- | --- |
| F-看護-3 結果の連絡（体験の設計 2.2） | CASE-03 の3 | 対応待ちの一覧 LF1 → 対応の詳細 LF2 | 患者の識別（同じ読みの P3' と見分ける）、医師の指示とメモ、**確かめが要る印**、電話番号 |
| F-医事-9 結果の連絡（担当が医事職員の種類。**この PR で足す**） | CASE-03 の3 | LF1 → LF2（看護師と同じ画面） | 看護師と同じ画面。検査結果の値の画面は開かず、訂正の前後の値も出ない（API が返さない）。訂正の印が付いたら対応済みにできず、看護師か医師に確かめを頼む（13.4 の6・13.6 の2。6.6 の8） |
| F-医師-6 届いた結果を確かめる（続き） | CASE-03 の2 | 確認の確かめの窓の続きの段（`lab-confirm` の続き）。後からは X.参照・LR の「対応」の欄 | 今確認した結果と、指示のない報告を残さないこと |
| F-医師-2 経過を見る（続き） | CASE-01 の5、CASE-03 の5 | 診察画面 X の X.参照「検査結果」 | 開いている「受診時に説明」の件数と、その報告 |

体験の設計は、この PR で次を直す（実装の PR ではなく、設計の PR が文書を直す）：3.2 の「対応待ちの一覧【M3-07】」の使う職種を「看護師・医事職員・医師」にし、LF1 の記号と、LF2（開いている患者の組の「結果への対応」）の行を足す。2.1 に F-医事-9 を足す。6節に K-11〜K-13、7節に V-10〜V-13 を足す（13.12）。【REQ-605 の2に合わせる。医事職員の流れは看護師と同じ画面で足りるので、職種ごとの別の画面は作らない（体験の設計 2.6 の1と同じ考え方）。根拠：REQ-605 の2、`公開資料`ではなく要求の文】

### 13.2 置き場

| 画面 | 組 | 使う職種 | 開き方 |
| --- | --- | --- | --- |
| LF1 対応待ちの一覧 | 業務 | 看護師・医事職員・医師（管理栄養士は担当にならない（5.1）ので行き先を出さない。`Can` で出し分け。許可はサーバー） | 行き先の列「対応待ち（N件）」（7.3a の `role`。医師は医師の種類の件数）。「知らせ（N件）」を字下げして並べる（7.3a の `unlinkNotices`。未確認の結果と同じ形。`lab-results-review.md` 13.7）。読めないときは「（件数を読み込めません）」で、0件と見分ける（UI-6-10） |
| LF2 結果への対応（詳細） | 開いている患者 | 同上＋管理栄養士は読むだけ | 「開いている患者」の組の「結果への対応（開いている N件）」（6.9 の `openCount`）。一覧の行の［患者を開いて対応する］からは、患者を開く口（`patients-ui.md` 2.2）を通って開く（HZ-006・007） |
| X.参照「検査結果」の対応の欄 | 診察画面 X | 医師（読むだけの職種は文字だけ） | 開いた報告の見出しの後・値の前（13.7 の3）。タブの名前に件数 |
| LR（検査結果の画面）の対応の欄 | 開いている患者 | 同上 | 同じ部品 |
| 確認の窓の続きの段 | ダイアログ | 医師 | 確認済みにした直後、窓の中（13.7 の2）。LR・X.参照の［対応を指示する］からは、同じ段だけの窓 |

- 一覧の行から、確認済みにする・対応済みにする・連絡の記録をしない。内容と患者を表示した画面（LF2）からだけ操作する。【UI-5-9 の考え方を、対応済みにも当てる。一覧の行を取り違えて別の患者の指示を閉じない。`一般の原則`：行の位置による取り違えは、一覧の行が読み直しで入れ替わるときに起きる】
- 管理者は患者の情報を見ないので、どちらの画面も出さない。

### 13.3 LF1 対応待ちの一覧（見本 `lf-list.html`、`lf-notices.html`）

器は未確認の結果の一覧 LP・受付一覧 R1 と同じ一覧の型（`visual-design.md` 6節）。見出しの行・範囲の切り替え・知らせの1行・表・選んだ行の帯の順。

1. **見出しの行**：「対応待ち」、件数（`totalCount`）に続けて「結果が訂正された N件・取り込めていない訂正 N件」（`correctionMarkCount`・`blockedCorrectionCount`。0件の項目は出さない）、「（時刻）時点の内容」、［一覧を読み直す］。確かめが要る件数を、一覧に出る行の数え直しでなく API の件数から出す（上限で切った一覧では行から数えると足りない。6.8）。
2. **範囲の切り替え**（`seg`）：「（職種）の対応待ち（N件）」（`scope=role`・`include=open`）・「知らせ（N件）」（`unlinkNotices`）・「閉じたもの」（`include=closed`）。医師にだけ「自分が指示した（N件）」（`scope=instructed`）を足す。`scope=all` は画面に置かない（使う場面がない。【推測：担当の職種の一覧と自分の指示で、REQ-605 の2・CASE-03-R6 の場面は足りる】。`推測`）。
3. **知らせの1行**：知らせがあるときは、どの範囲を選んでいても一覧の上に1行（注意）。中身は［知らせを開く］で「知らせ」の範囲に移る（`lab-pending.html` と同じ）。件数は、どの範囲でも 7.3a の `unlinkNotices`（範囲の「知らせ（N件）」・開いた先と同じ知らせ）で、選んでいる範囲の応答の `unlinkNotices[]` では数えない（`scope=instructed` には自分が指示したほかの職種の担当の知らせが付くため。指示した医師には 6.7 の未確認の結果の側の知らせが届く）。件数を読めないときは、1行を消さずに「知らせの件数を読み込めませんでした。［知らせを開く］で確かめてください。」を出す（UI-6-10）。
4. **表の列**：選択・患者ID・氏名（カナ。同じ読みの印を2段目）・生年月日・性別・対応（種類。2段目にメモの先頭）・結果（採取日。2段目に「検査の名前 ほか N項目」）・指示（医師。2段目に日時）・状態（2段目に回数と最後の試み）・確かめ（印。なければ「印なし」と書き、空欄にしない）。値・検査会社の印・基準範囲との比べは出さない（6.2 の注。行を開いて LF2・LR で見る）。
5. **並び**：サーバーの並び（6.8：確かめが要るもの → 指示の古い順）のまま出す。画面は並べ替えを置かない（値・印・件数で並びを変えない）。
6. **選んだ行の帯**：本体の下に留める。識別（患者ID・氏名・カナ・生年月日と年齢・性別・同じ読みの印）と、種類・確かめの印の1つ。主な操作は［患者を開いて対応する］（Enter でも開く。主な操作は1つ）。読み直しで選んだ行の指示が一覧から消えたら、選択を外し、「選んだ行は、読み直しで一覧から消えました」と知らせる（帯が別の行の組を引き継がない）。
7. **確かめが要る行の見せ方**：行の「確かめ」列に印を文字で出す。取り違えの疑い（`identitySuspect`）は、強い注意の形（太い破線＋太字。赤にしない。UI-8-4）。印は「状態」の列の外に置く（状態の列が横に切れても印が見える。V-05 の注の考え方）。
8. **知らせの範囲**（`lf-notices.html`）：「患者に伝えていた（N件）」（`contactedPatient`）を先に、「中止になった（N件）」を後に、小見出しで分ける（種類の違う知らせを取り違えて記録しない。`lab-results-review.md` 13.7 と同じ）。前の患者の識別、対応（種類・指示した医師・日時）、取消（日時・職員・理由）、取消の時点の試み・完了。値は出さない（6.9）。［患者を開く］は、前の患者に連絡して訂正を伝えるための入口で、患者を開く口を通る。

**実装で決めたこと（LF1。#950）**。試験の置き場は、受入が `web/src/labFollowUps/lf1List.acceptance.test.tsx`、実装者が `web/src/labFollowUps/LabFollowUpListScreen.test.tsx`（下の「実装の試験」）。

- 上限で切れた一覧は、見出しの下に「上の N件を出しています（全部で M件）」を出す（実装の試験「上限で切れた一覧では…」）。
- 読み直しが通信で失敗したら前の行を残し、時点に「（読み直しに失敗）」を添える。403 では患者の行と帯も消す（実装の試験「読み直しが 403 になったら…」）。
- 知らせの1行は、どの範囲でも 7.3a の `unlinkNotices` で出す（実装の試験「一覧の上の知らせの1行は、どの範囲でも…」の各試験）。件数を読めないときは、範囲の名前も左の列と同じ「（件数を読み込めません）」にする。左の列には、一覧と一緒に読んだ件数をそのまま渡し、範囲の件数と食い違わせない（実装の試験「範囲を切り替えて読んだ件数を、左の列にも渡す…」）。
- 取消の知らせの確かめ：200 のときは応答の `ackedBy`（6.7）で言い分ける。この操作の記録なら「記録しました」。先に別の職員が記録していたら「先に別の職員が確かめたと記録していました：…今回のメモは残っていません。」、自分が先に記録していたら「あなたが先に確かめたと記録しています：…」。送り直しの 200 でも同じ（実装の試験「先に記録があったとき…」「最初の送信が失敗した後の送り直しが 200 のとき…」、API の試験 `Resending_an_unlink_ack_says_whose_record_remains_…`）。
- 送信中と、記録できたか分からない間（通信の途絶・5xx）は、窓のメモを変えられないようにする。送り直しは同じ `requestId`・同じ本文で、変えたメモは残らないため（実装の試験「記録できたか分からない間は…」「送信中と送り直しの間は…」）。
- 記録できたか分からないまま［やめる］で閉じ、読み直しで知らせが消えていたら、「この知らせは、確かめたと記録されています：…」と伝える（実装の試験「失敗の後に［やめる］で窓を閉じ…」の各試験）。
- 確かめの印は、13.6 の優先の順（検体の取り違えの疑いが最初）に並べる（実装の試験「検体の取り違えの疑いを、取り込めていない訂正より先に出す」）。
- 記録した知らせは、一覧の読み直しを待たずに画面から外す。
- フォーカス：［知らせを開く］は押すと消えるので、範囲の［知らせ］へ移す。記録の後は次の知らせの［確かめたと記録する］、なければ見出し。失敗の後に［やめる］で閉じ、その後の読み直しで知らせが消えたときも同じ（求めを読み直しが終わるまで残す。実装の試験「失敗の後に［やめる］で窓を閉じ…」）。LF1 から開いた後は「結果への対応」の枠（受入「FS-7・UI-7-6 …」、実装の試験「［知らせを開く］は…」）。
- LF1 で選んだ指示が、開いた患者の指示の並びにないときは、ほかの指示を代わりに開かず、そのことを知らせる（実装の試験「選んだ指示がこの患者の並びになければ…」）。

### 13.4 LF2 結果への対応の詳細（見本 `lf-detail.html`）

開いている患者の画面。1366×660 で、確かめの知らせと、電話に要るもの（電話番号・試みの記録・対応済みにする）が同時に見えるように、**2列**にする（左：知らせ・指示・値・記録。右：連絡先・記録する・対応済みにする）。左右の列は、残りの高さいっぱいの別々の区画の中で送る：左を送っても、右の電話番号とボタンは動かない（#1415。それまでは画面全体を送り、右の列を上に留めていた）。見出しの行・指示の並びの件数・記録の知らせは送らない。指示の並びは、4行を超えた分だけ、並びの中で送る。

1. **見出しの行**：「結果への対応　対象：患者ID 0000215　架空 夏男」（UI-3-7）、種類、状態（13.5）、［指示を取り下げる］（医師）、［対応待ちの一覧に戻る］。読み込み中・失敗・空・「一覧で選んだ対応は…」のときも、同じ見出しの行（画面の名前・患者ID・氏名と［対応待ちの一覧に戻る］）を出す。種類・状態・［指示を取り下げる］は、中身と同じ1つの応答から出し、読めていない間は出さない（前の指示の状態を残さない。#1415）。同じ患者の指示が2件以上あるときは、見出しの行の下に指示の並び（1行1指示：種類・状態・指示日時。開いたものを先に、閉じたものは［閉じたものを表示］の後）を出し、選んだ指示を詳細に出す。1件だけのときは出さない。
   - **見出しの行の高さ**は、どの指示を選んでも、読み込み中・失敗でも変えない（#1415。PR #1574 の画面 U1）。指示を選んで並びが上下に動くと、2度押しの2回目が別の指示に当たる（HZ-570）。氏名が長く1段に収まらない患者では、いつも2段にする：この患者の指示の種類のうちいちばん長いものと「連絡がつかず残す」、［指示を取り下げる］（医師）が入る場所を、見えない形で先に取る。
   - **並びの行**：一度並びに出した指示の行は、取り下げた・対応済みにした後に別の指示を選んでも、この画面を開いている間は消さない（#1415。PR #1574 のコード M1）。行が消えると、下まで送った並びが戻って残りの行がずれ、2度押しの2回目が別の指示に当たる（HZ-570）。［閉じたものを表示］は、まだ出していない閉じた指示があるときだけ出す。
   - **件数**：指示の並びの右の端に「開いている指示 5件」（対応待ちと連絡がつかず残すの数）を出す。並びは4行を超えると中で送り、5件目が見えないので、送っても動かない所に置く（HZ-574。同 U2）。
2. **左の列の順**：①確かめの知らせ（13.6。電話の前に目に入る一番上）→ ②指示（種類・メモ・指示した医師と日時・結果（採取日・検査会社・項目の名前の並び・確認の状態））→ ③訂正の前後の値（訂正の印があるときだけ）→ ④対応の記録（全件。日時・方法・結果・記録した人と職種・メモ・誤記の印。打ち消された行は印の理由・職員・日時を並べる）。
3. **右の列の順**：①連絡先（電話番号だけ。患者を開いたときの基本情報の読みから。なければ「電話番号：なし」と書く）→ ②連絡の試みを記録する書式 → ③伝え終えたとき（［対応済みにする］と押せない理由）→ ④結果への移り方（［この報告の結果を開く］）。［対応済みにする］は重い操作なので、記録する書式の隣に同じ形で並べず、別の枠に分ける（UI-2-6）。
4. **連絡の試みを記録する書式**（軽い操作。13.8）：連絡した日（既定は今日）・時刻（既定は今）・方法（既定は電話）・**結果（既定を置かない。「選んでください」）**・メモ（任意）。結果は「つながった」「つながらなかった」「留守電に残した」「番号が違った」「その他」。日と時刻は分け、形を欄の下に書く（UW-4-7）。方法が「その他」・結果が「その他」のときはメモを必須にし、欄の下に理由を書く（5.3）。結果に既定を置かない理由：既定が「つながった」だと、つながっていないのに記録する誤りを生み、既定が「つながらなかった」だと、つながったのに閉じない記録を生む。`一般の原則`：事実の記録欄に既定の答えを置かない。
5. **患者の取り違え**：見出しの行に氏名と患者ID（UI-3-7）。詳細の応答の先頭の `patientId` を開いている患者と照らし、違う応答、患者を切り替える前に頼んだ遅れて届いた応答は出さずに捨てる（`lab-results-review.md` 13.8 の LS-1・LS-2 と同じ。要求ごとに「開いた回」の印で決める。lessons「画面」）。記録・完了・取り下げの要求の `patientId` は帯2の患者（設計メモ 6.3）。書式に保存していない入力があるまま別の患者を開こうとしたら、UI-3-8 の知らせを出す。
6. **値の出し方**：値を出すのは、訂正の印があるときの「訂正の前後の値」の表だけ（7.4）と、［この報告の結果を開く］で移る LR。看護師は LR を読める。**医事職員は LR を読めない（体験の設計 3.2）ので、［この報告の結果を開く］を出さず、訂正の前後の値の表も出さない。API が医事職員には値を返さない（7.1 の `correctionValuesWithheld`。6.6 の8。PR #935 の臨床安全レビューの M1 で、画面の出し分けでなく API で絞ると決めた）。** 画面は表の場所に表も空の枠も置かず、13.6 の2の医事職員の形を出す。表を出すかを、画面は職種から推し量らず、応答の `correctionValuesWithheld` で決める（応答に値がなければ表は作れない）。
7. **結び付けが取り消された指示**：13.6 の4。

### 13.5 状態の言葉と印（`ui-guidelines.md` 4節に、この PR で足す）

状態（6.1）は文字で出し、色だけにしない。5つに、知らない値を足した形で、一覧・詳細・窓・X.参照の対応の欄のどこでも同じ言葉と形にする（UI-4-2）。

| 状態 | 文字 | 2段目（一覧の行・詳細の見出し） | 形（`visual-design.md` の状態の部品） |
| --- | --- | --- | --- |
| 対応待ち `pending` | 「対応待ち」 | なし | 枠つきの文字（本文の色） |
| 連絡がつかず残す `unreached` | 「連絡がつかず残す」 | 「N回・最後 12/17 16:20 つながらなかった」（結果の言葉は、書式の選び肢と同じ） | 同上 |
| 対応済み `completed` | 「対応済み」 | 「電話で伝えた 12/16 11:20」（方法・日時） | 実線の枠（確定と同じ形） |
| 対応済み（後で取消） | 「対応済み（後で結び付けが取り消された）」 | 取消の日時 | 同上＋13.6 の4の知らせ |
| 取り下げ `withdrawn` | 「取り下げ」 | 「理由：…」は詳細だけ | 灰系の地 |
| 中止 `stopped_by_unlink` | 「結び付けの取消により中止」 | 「連絡の記録なし」または記録の数 | 灰系の地 |
| 知らない値 | 「不明な状態（値）」 | ― | 色なし |

印（記録の状態とは別の軸。どれも文字で出し、赤系にしない。UI-8-4）：

| 印 | 文字 | 形 | 条件 |
| --- | --- | --- | --- |
| 訂正の印 | 「結果が訂正された」。詳細の表の中は「訂正あり（第N版）」（4節の既存の言葉） | 注意の形（2px の破線、茶の文字） | `correctionMark` が非 null |
| 医師の確認待ち | 「医師が訂正後の値をまだ確認していません」 | 同上 | `reportReviewState` が未確認（訂正あり） |
| 取り込めていない訂正 | 「取り込めていない訂正あり」（既存の言葉）。確かめ済み（`acknowledged`）は後ろに「（見たと記録済み）」 | 同上 | `blockedCorrection` が非 null |
| 検体の取り違えの疑い | 「検体の取り違えの疑い」 | 太い破線＋太字（強い注意） | `identitySuspect` が真 |
| 同じ検体かもしれない結果の取消：医師がまだ確かめていない（#1169） | 「検体の確かめ待ち（医師）」 | 注意の形（2px の破線、茶の文字） | `specimenDoubt.confirmedByPhysician` が偽 |
| 同：医師が取消の知らせを確かめた（#1169） | 「同じ検体かもしれない結果の取消あり」 | 同上 | `specimenDoubt.confirmedByPhysician` が真 |
| 患者に伝えていた（知らせ） | 「患者に伝えていた」（知らせのまとまりの小見出し） | 強い注意 | `contactedPatient` が真 |

同じ検体の2つの印（#1169）は、採り直した正しい検体にも出るので、「検体の取り違えの疑い」（伝えないでください）と形も言葉も分ける。並びは「検体の取り違えの疑い」の次。一覧 LF1 では、印の下に次にすることを1行出す（選んだ行の帯に出す印がこれのときも、続けて出す）。「検体の取り違えの疑い」も付く行では、この1行を出さない（「伝えない」と「伝えてよいか確かめる」を並べない）。

| 状態 | 下の1行（担当） | 下の1行（医師） |
| --- | --- | --- |
| 確かめ待ち・開いている | 連絡の前に医師に確かめる | 取消の知らせを確かめる |
| 確かめ待ち・対応済み | 伝え直しが要るか医師に確かめる | 取消の知らせを確かめる |
| 取消あり・開いている | 連絡の前に医師に確かめる | 伝える前に検体を確かめる |
| 取消あり・対応済み、取り下げ（どちらの印も） | なし | なし |

【言葉の根拠：`ui-writing.md` 6.1 の「未確認／確認済み」「取り込めていない訂正」と紛れない言葉にした。「保留」「エラー」「既読」は使わない。「完了」は完了の知らせの見出しと紛れるので、状態には「対応済み」を使う（6.1 の用語）。`一般の原則`：状態の語は動作の語と分ける】

### 13.6 確かめが要る場合の見せ方

詳細の一番上に、確かめの知らせ（注意の知らせ。`Notice`）を、**当てはまるものすべて**縦に並べる（優先の順：取り違えの疑い → 同じ検体の取消（5） → 取り込めていない訂正 → 結果が訂正された → 医師の確認待ち）。1つだけ出して、直した後に次が出る形にしない（手が止まる。`一般の原則`：ブロッカーは最初に全部見せる）。

**1. 医師がまだ確認し直していない**（`reportReviewState` が未確認（訂正あり）。S2）：知らせ「医師が訂正後の値をまだ確認していません」＋「確認し直すまで、対応済みにできません。連絡の試みは記録できます。」。一覧の行の「確かめ」列にも同じ印。［対応済みにする］は押せない形（`disabled`）にし、右の列のボタンのすぐ隣に理由を文字で出す（UI-5-7）。看護師は、医師に確認し直しを頼むのは電話や口頭で行い、ソフトは頼む操作を持たない（範囲外）。

**2. 結果が訂正された**（`correctionMark`。REQ-604 の6）：知らせ「結果が訂正されました（取り込み日時。変わった項目：…）。訂正の前の値を伝えていないか確かめてください。」と［訂正後の値を見たと記録する］。左の列に「訂正の前後の値」の表（項目・指示のときの値・今の値・単位・訂正の版）。変わった項目の今の値を太字にする。変わっていない項目は件数だけ（「ほかの N項目は、訂正で変わっていません」）。［訂正後の値を見たと記録する］は確かめの窓を出す（重い操作。13.8。記録するとこの印が消え、二度と出ないため）。

   **医事職員が開いたとき**（応答の `correctionValuesWithheld` が真。6.6 の8。見本 `lf-states.html` の H）：値の表と［訂正後の値を見たと記録する］を出さない（API も 403 にする）。知らせは「結果が訂正されました（取り込み日時。変わった項目：…）。訂正後の値は、医事職員の画面には出ません。看護師か医師に、訂正後の値を見たと記録するよう頼んでください。」。閉じた指示では見出しを「伝えた後に、結果が訂正されました。」にし、「この結果は（日時）に（方法）で伝えて対応済みにしています。伝え直しが要るかを、医師に確かめてください。」を添える（取り込めていない訂正の B と同じ形）。［対応済みにする］は押せず、理由「看護師か医師が訂正後の値を見たと記録するまで、対応済みにできません。」。医師が取り下げて指示し直すこともあるので、知らせの下に「医師が指示を取り下げて、指示し直すこともあります。」と書く（頼む先を職員が選べるように。頼む操作はソフトに置かない：電話・口頭で頼む）。訂正の前の値・訂正後の値を伝える文面・読み上げの台本は出さない（13.14）。【根拠：臨床安全レビュー M1 の見解3・4。`一般の原則`：記録の操作は、その事実を見られる職員にだけ置く（見ていない事実を記録させない）】

**3. 取り込めていない訂正**（`blockedCorrection`。S4）：
   - `identitySuspect` が真：知らせ「検体の取り違えの疑いがあります。この結果を伝えないでください。医師に確かめてください。」（太い破線の枠）。取り込めていない理由の言葉は確認メモ 13.4 と同じ。［対応済みにする］は押せず、理由「検体の取り違えの疑いが消えるまで、対応済みにできません。」。［見たと記録する］は置くが、押しても対応済みにはできないと文で書く。医師には詳細に［指示を取り下げる］（13.8）。
   - それ以外の理由：知らせ「検査会社の訂正が届きましたが、取り込めていません（理由）。表の値は訂正の前の値です。」と［見たと記録する］。見たと記録するまで［対応済みにする］は押せず、理由を文で出す。医事職員の画面は値の表を持たないので「表の値は訂正の前の値です。」を出さず、「医師のメモのほかに、値を伝えないでください。」に置き換える（6.6 の8）。
   - ［見たと記録する］は確かめの窓を出さない（確認メモ 13.7 の取り込めていない訂正の確かめと同じ。記録しても報告の印と医師への知らせは消えず、詳細に「見たと記録済み」が残る。軽い操作）。
   - **閉じた指示に出たとき**：知らせの見出しを「伝えた後に、取り込めていない訂正が分かりました。」にし、「この結果は（日時）に（方法）で伝えて対応済みにしています。伝え直しが要るかを、医師に確かめてください。」を添える（`lf-states.html` の B）。

**4. 結び付けが取り消された指示**（S1。HZ-528）：
   - 詳細に、値・訂正の印・取り込めていない訂正の印・報告の確認の状態・［この報告の結果を開く］を**出さない**（API も返さない。7.1）。表と導線ごと置かない（空の欄を残さない）。出すのは、指示・対応の記録・取消の事実（日時・職員・理由）だけ。「この結果は、この患者のものではありませんでした。対応は続けません。」（中止）。
   - `contactedPatient` が真（伝えていた）：知らせ「この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください。」（強い注意）。何を伝えたかは、取消の時点の試み・完了の一覧（日時・方法・結果・記録した職員）で出す。取消の後に誤記の印が付いた行には、印の理由・職員・日時を並べる（6.7）。
   - ［確かめたと記録する］は確かめの窓（メモの欄つき。13.8）。最初のフォーカスは［やめる］。
   - 状態は「結び付けの取消により中止」「対応済み（後で結び付けが取り消された）」「取り下げ」（13.5）。

**5. 同じ検体かもしれない別の結果が取り消された**（`specimenDoubt`。#1169。HZ-572。文の全部は `web/src/labFollowUps/DoubtNotice.tsx` と 13.13）：ふつうの注意（太い破線と赤を使わない）。取り消された別の結果の採取日・受付番号・理由・職員と、確かめた医師は、応答になく、書かない。
   - **担当（看護師・医事職員）と、読むだけの管理栄養士**：確かめ待ちでは「この結果がこの患者のものかを、医師がまだ確かめていません。」、医師が確かめた後は「同じ検体かもしれない別の結果が、この患者から取り消されています。医師が取消の知らせを確かめたと記録していますが、この患者のものと決まったわけではありません。」に、次の行動を1つだけ続ける。次の行動は上から最初に当たるもの：取り違えの疑いもある → 出さない（すぐ上の知らせが「伝えないでください」と言っているため）／伝えた記録がある（`toldPatient`。つながっただけで開いている指示を含む）→ いつ・どう伝えたかと、伝え直しが要るかを指示した医師に確かめること／取り下げ済み →「この指示は取り下げられています。連絡は続けません。」／ほか → 連絡の前に、伝えてよいかを指示した医師に確かめること。**医師が確かめた後も、まだ伝えていなければ、連絡の前に医師に確かめる**（「確かめた」を「伝えてよい」と読ませない）。
   - **頼む相手は「指示した医師（氏名）」と書く**：確かめ待ちの間は、その医師に必ず知らせが出ている（6.6b の5）。
   - **医師**：確かめ待ちでは、この患者のもの（取消の知らせを確かめたと記録する）・この患者のものでない（結び付けを取り消す）・まだ判断できない（記録も取り下げもせずに残す）の3つの道を並べる。閉じた「知らせが出ていないとき」を開くと、指示した医師に頼む道と、指示し直して自分に知らせを出す道が読める（関わっていない医師が行き止まりにならないように）。
   - **［読み直す］**（確かめ待ちだけ）：詳細には読み終えた後の読み直しがなく、頼んだ担当が、医師が記録したことを知る方法がないため。連絡の試みの書きかけは残す。フォーカスは 13.8。

### 13.7 医師の画面

**1. 種類の選び方**：種類は `display_order` の順に出す。既定の種類を置かない（「選んでください」）。報告の値・印で並びや既定を変えない（6.2 の注）。種類が1件もない・選んだ種類が外れたときは、「対応の種類が登録されていないため、対応を指示できません。管理者に登録を頼んでください。」と注意で出し、［指示する］を押せない形にする（`lf-states.html` の E）。メモは任意・500字まで・文字数を欄の下に出す。

**2. 確認の窓の続き（K-12。`lf-confirm.html`）**：確認済みにするの確かめの窓（`lab-confirm.html`）で［確認済みにする］を押して確認が済んだら、**同じ窓を閉じずに**、見出しを「検査結果を確認済みにしました」、完了の知らせ（「確認済みにしました（12/18 10:09 架空 一郎）。未確認の結果の一覧から消えました。」）、「続けて対応を指示する」の段（種類・メモ・［指示する］・［対応を指示せずに閉じる］）に変える。患者の表示は窓の上に残す。
   - ［対応を指示せずに閉じる］を、［指示する］と同じ窓に並べる：指示を出さずに閉じることを、操作で明示させる（HZ-575。後から LR・X.参照の［対応を指示する］で出せる）。閉じた後の報告には「対応：対応の指示なし」と出る（4）。
   - 種類に `explain_at_visit` を選び、かつこの窓が診察画面 X から開いた（受付が開いている）ときだけ、「この受付（本日 09:55）で、いま説明した」のチェックを出す。チェックを入れると、ボタンは［説明したと記録する］になり、指示と同時に対応済みになる。窓の中の文は、記録する中身（種類・受付・日時）を言い切る（重い操作の確かめを兼ねる。窓を重ねない。UI-5-8）。受付の患者と報告の患者が違うときは、チェックを出さない。この段には日時の欄がないので、説明した日時は画面から送らず（`occurredAt` は NULL）、サーバーの時刻に任せる（6.2。端末の時計が進んでいても断られない）。
   - 送信中は「指示しています…」。フォーカスは、成功で入れ替わるボタンの代わりに、窓の中の見出し「検査結果を確認済みにしました」（`tabindex="-1"`）に置き、窓の外へ落とさない（UI-7-6）。［指示する］が成功したら窓を閉じ、フォーカスを報告の「対応：…」の欄に戻す。
   - 指示の確かめ（患者・種類・メモ）は、この段の中身が兼ねる（取り下げで戻せるので、窓を重ねて確かめない）。【根拠：UI-5-8。取り下げができる（5.4）ので中くらいの操作として扱う。`一般の原則`：確かめの重ね押しを避ける】
   - 409 `lab-report-changed-since-view`（窓を開いた後に訂正が届いた）：窓の中で「結果が訂正されました。最新の内容で確かめ直してください」と出し、［読み直す］を出す（UI-5-2）。

**3. X.参照・LR の対応の欄**（`lf-exam.html`）：開いた報告の見出しの後・値の前（取り込めていない訂正の囲みがあれば、その後）に、「対応：（種類）　（状態）　指示 架空 一郎 12/16 15:05　メモ：…」を、報告の指示ごとに1行（3件まで。超えるときは「ほか N件」。並びは、この場で［受診時に説明したと記録する］を出せる指示 → ほかの開いている指示 → 閉じた指示）。確認済みの報告に指示がなければ「対応：対応の指示なし」と［対応を指示する］（医師だけ。ほかの職種は文字だけ）。未確認の報告には対応の欄を出さない（確認の後に出す）。取り消された結び付けの報告は、前の患者の側に出ない（確認メモ 6.3）。
   - 同じ検体の取消（13.6 の5）のある指示は、状態の後に 13.5 の印を出す（次にすることの1行は出さない。取消の説明は、同じ報告の中の「別の報告で結び付けの取消がある」囲みが受け持つ）。確認し直す窓の対応の表の状態の列にも、同じ印を出す。確かめ待ちの間は［受診時に説明したと記録する］を押せない形にし、ボタンの後・メモの前に理由と次の道を出す：「医師が取消の知らせを確かめたと記録するまで、説明したと記録できません。「未確認の結果」の［知らせ］で記録してください。出ていなければ、「結果への対応」でこの指示を開いてください。」（#1169）。
   - 対応の欄は、**上に留まる見出しの中に入れない**（値と一緒にスクロールする）。メモは500字まで入るので、留めると、値と取り込めていない訂正の囲みを覆って読めなくなる（PR #1090 の臨床安全 S1・画面 U3。初めの版は「見出しの行の中」としていた。確かめは V-12）。メモは省略しない。
   - ［受診時に説明したと記録する］は、**X から開いたとき**、次の全部がそろうときだけ出す：その指示の種類の扱いが `explain_at_visit`、状態が開いている、開いている受付の患者が報告の患者と同じ、受付が取消でなく診療日が今日（6.2 の7・6.4 の3）。そろわないとき（別の日・LR から開いたなど）は、ボタンを置かず、「受診時に説明したと記録するのは、診察画面の今日の受付からです。」と文で書く。窓は 13.8（`lf-dialogs.html` の2）。
   - 訂正の後に確認し直す窓（`lf-reconfirm.html`）：値の表の前の、スクロールしても隠れない所に「この報告への対応：N件（患者に伝えた M件）。値の表の下にあります。」の1行を出し、値の表の後に「この報告への対応（N件）」の表を足す（表は、項目が多い報告では窓の下に隠れ、あることも分からない。PR #1090 の画面 U1。確かめは V-13）。伝えたかを読めない指示があれば「、伝えたか読み込めない K件」を足す。対応を読めていないときは、1行を「この報告への対応を読み込めていません。患者に伝えた後かもしれません。［やめる］で閉じ、［読み直す］を押して確かめてください。」にする（対応がないように見せない。HZ-573）。対応がなければ出さない。列は対応（種類・メモ）・状態・**患者に伝えたか**（「伝えました（12/16 11:20 電話）」「伝えていません（つながった連絡なし）」）・指示・［取り下げる］。閉じた指示で伝え直しが要るときは、確認の後に新しく指示する（6.6 の5）と文で書く。「患者に伝えたか」の出どころは API にないので、14.2 の R5 に申し送る。

**4. 確認済みで指示のない報告**（HZ-575）：X.参照・LR の対応の欄に「対応の指示なし」と文字で出す（上の3）。一覧には出さない（14.1 の3）。

**5. 診察画面の件数**（臨床安全 R3。`lf-exam.html`）：X.参照のタブの名前に「検査結果（未確認 0・受診時に説明 1）」と出し（どの面を開いていても見える）、「検査結果」のタブの中の先頭の行に「受診時に説明する結果：1件」（注意の印）と、その報告の採取日を出す。採取日（［採取 12/16］）を押すと、その報告を開き、対応の欄の最初の行を見える位置へ送って、フォーカスを欄に移す（報告がもう開いていても同じ。読み込みの間に記録の欄などへ移っていたら、フォーカスは奪わない。訂正で未確認に戻った報告には対応の欄がないので、報告を開くだけ。PR #1090 の画面 U4・動作確認 M3）。0件なら出さない。読めないときは「（件数を読み込めません）」。件数は `openExplainAtVisitCount`（6.9）。**本体の見出しの行と帯2には置かない**：見出しの行は 1366 の幅で、件数の印を足すと［受付一覧に戻る］が2行目へ折り返して高さが増える（見本の撮影で確かめた）。帯2は診療上の情報を置かない（体験の設計 3.1）。件数は読んだ時点（「10:08 時点」。タブの中の既存の時点）を出し、［読み直す］と、タブを開く操作で読み直す。自動の読み直し（ADR-0032 の決定4）の口には載せない：件数が増えるのは医師が自分で指示した（画面が自分で更新する）ときで、減るのも医師自身の記録だけ【推測】。同じ件数が別の端末（看護師が先に説明の記録を済ませるなど）で減ることはない（`explain_at_visit` の完了は医師だけ。7.0）。【根拠：一般の原則（読んだ時点を出す）と推測（上の理由）】

### 13.8 重い操作の確かめ（`ui-guidelines.md` 5節の当てはめ）

| 操作 | 段 | 確かめ | 見本 | 理由 |
| --- | --- | --- | --- | --- |
| 連絡の試みを記録する | 軽い | 窓なし。押した後、書式の近くに「記録しました（13:15）」を残る形で出す（UI-4-7）。書式の欄を初期値に戻す | `lf-detail.html` | 誤記の印で打ち消せ、状態が変わっても閉じない（6.1）。確かめを足すと外来の合間の手数が増え、読まずに押す癖を生む（UI-5-8）。`一般の原則` |
| 指示する | 中くらい | 確認の窓の続きの段が兼ねる（13.7 の2） | `lf-confirm.html` | 取り下げで戻せる |
| 対応済みにする（看護師・医事職員・医師） | 重い | 確かめの窓。患者・指示（種類・メモ・指示者）・結果（採取日・項目名・確認の状態）・連絡の試みの数、伝えた方法（既定なし）・日時（既定は今）・メモ。「対応済みにします。伝え終えた記録として残り、対応待ちの一覧から消えます。間違えて記録したときは、誤記の印で戻せます。」 ボタン［やめる］［対応済みにする］。方法が未選択の間は実行を押せず、「伝えた方法を選んでください。」 | `lf-dialogs.html` の1 | 伝えていないのに閉じる誤りは一覧から消えて気づかれない（HZ-571）。方法に既定を置かないのは、記録が実際と違う方法になるのを避ける。`一般の原則` |
| 受診時に説明したと記録する | 重い | 確かめの窓。受付（日時・診療科）を表示し、患者の表示の隣に置く。診察の記録（SOAP）への書き込みは別と書く（6.4） | `lf-dialogs.html` の2 | 受付の患者と報告の患者が同じことを窓が見せる |
| 誤記の印を付ける | 重い | 確かめの窓。理由（必須）。空の間は実行を押せず「理由を入れてください。」。打ち消す行（日時・方法・結果・記録した人）を内容として出す。完了を打ち消すと開いた状態に戻ることを文で書く | `lf-dialogs.html` の4と同じ形 | UI-5-7 |
| 指示を取り下げる（医師） | 重い | 確かめの窓。理由（必須）。指示（種類・メモ・状態）と結果の印を出す。「取り下げます。対応待ちの一覧から消え、取り下げた指示は元に戻せません。続けるときは、あらためて指示します。」。同じ検体の取消（13.6 の5）のある指示では、内容の区画の先頭に注意を足す：取り下げてもこの結果はこの患者の結果のまま残ること、この患者のものでなければ結び付けを取り消すこと、取り下げるのは連絡の試みも止めたいときか別の医師が指示し直すときであること、この患者のものと分かったらあらためて指示すること。確かめ待ちなら「判断を待つだけなら、取り下げは要りません（対応済みにはできないままです）。」も（#1169） | `lf-dialogs.html` の4 | 5.4。取り下げで患者から外したと思う誤りを防ぐ（HZ-528・HZ-572） |
| 訂正後の値を見たと記録する（医師・看護師だけ。医事職員には出さない。6.6 の8） | 重い | 確かめの窓。前後の値の表を内容として出す。「記録すると、『結果が訂正された』の印が消えます。元に戻せません。」 | （`lf-reconfirm.html` の表と同じ形） | 記録すると印が消えて二度と出ない（lessons「画面」） |
| 見たと記録する（取り込めていない訂正） | 軽い | 窓なし（詳細に「見たと記録済み」が残る） | `lf-states.html` の A | 確認メモ 13.7 と同じ |
| 取消の知らせを確かめたと記録する | 重い | 確かめの窓。前の患者の識別・対応・取消・メモ（任意）。最初のフォーカスは［やめる］。訂正の連絡が要るかを判断してから記録するよう文で書く | `lf-dialogs.html` の3 | 判断の入口がこの知らせだけ（確認メモ 13.7） |

- どの窓も、最初のフォーカスは［やめる］（UI-5-4）、Esc でやめる、閉じたら開いた元へフォーカスを戻す（UI-7-6）。実行のボタンは操作の名前（UW-2-2）。送信中は「対応済みにしています…」「記録しています…」「取り下げています…」でボタンを押せなくし、フォーカスは窓の中に残す（UI-5-6）。
- **窓の後のフォーカス**（UI-7-6）：開いた元のボタンが操作の結果で消える・押せなくなるとき（［対応済みにする］、［訂正後の値を見たと記録する］、［受診時に説明したと記録する］、［確かめたと記録する］）は、(1) 同じ一覧の次の項目の最初の操作（「知らせ」の範囲の次の知らせの［確かめたと記録する］など）、(2) なければ完了の知らせ、なければ画面の見出しの順に置く。LF2 で対応済み・取り下げのあとは、完了の知らせ（`role="status"`）に続けて［対応待ちの一覧に戻る］に置く。画面の試験で「操作の後のフォーカスが body でない」ことを、これらの操作ごとに確かめる。
- **窓のない操作の後のフォーカス**（UI-7-6）：LF2 の［連絡の試みを記録する］と、取り込めていない訂正の［見たと記録する］は、成功・通信切れ・断られた（400・409 など）のどれでも、押したボタンが残っていればそこに置く（続けて Enter で送り直せる）。消えていれば［対応待ちの一覧に戻る］に置く（PR #1090 の画面 U2）。記録の後の読み直しが、次に押したボタンの送信より遅れて終わっても、前のボタンへは移さない。行き先は、いちばん後に押したボタンにする（同 U5）。同じ検体の取消の注意の［読み直す］（#1169）は、ボタンが残っていればそこ、注意ごと消えていれば画面の見出しに置く（変わった内容を上から読ませるため）。待つ間に別の場所へ移っていれば動かさない。読めなければ、注意の下に「最新の内容を読み込めませんでした。通信を確かめて、もう一度［読み直す］を押してください。」を出す。
- 窓を開いた後に内容が変わったとき（UI-5-2）：訂正が届いた・結び付けが取り消された・別の職員が先に閉じた（409）は、実行せずに窓の中で知らせ、読み直した内容で確かめ直させる。

### 13.9 状態ごとの表示

| 状態 | 一覧 LF1 | 詳細 LF2・窓 |
| --- | --- | --- |
| 空 | 「看護師の対応待ちはありません（絞り込み：開いているもの）。」（失敗と別の見た目。UW-3-4）。件数が0でも、確かめの知らせの1行は出す | 記録がないとき「対応の記録はありません。」 |
| 読み込み中 | 「対応待ちを読み込んでいます…」。前の一覧を残して新しいもののように見せない | 「結果への対応を読み込んでいます…」。前の患者の内容を残さない（UI-6-1） |
| 読み込めない | 「対応待ちを読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。」（エラーの知らせ。空と見分ける） | 同じ型（「結果への対応を読み込めませんでした。…」）。書式の入力は残す |
| 権限なし | 「この画面を使う権限がありません。必要なら管理者に頼んでください。」。403 は先にセッションを問い直す（UI-6-6） | 同上。操作が403のときは「この操作の権限がありません。必要なら管理者に頼んでください。」。訂正の印の確かめの 403 `cannot-read-values`（画面は医事職員に操作を出さないので、出るのは同時に職種が変わったときなど）は「訂正後の値を見たと記録できるのは、看護師か医師です。看護師か医師に頼んでください。」（管理者に頼む文にしない） |
| 同時に別の人が変えた | ― | 「架空 花子（医事職員）が先に対応済みにしました（13:20）。記録はしていません。」＋「入力した内容は残っています。」＋［最新の内容を読み直す］（UI-6-7）。自分が先に記録したとき（二重送信・別のタブ）は「この指示は、あなたが先に対応済みにしています（13:20）。」（「別の職員」と書かない） |
| 失敗（通信） | ― | 「記録できませんでした。入力は残っています。通信を確かめて、もう一度［連絡の試みを記録する］を押してください。」（UW-3-1。何を・入力・次） |
| 患者が違う（409 `lab-result-context-mismatch`） | ― | 「画面の患者と、この指示の患者が違います。記録していません。患者を開き直してください。」 |
| 結び付けが変わった（409 `lab-followup-stopped`・`lab-report-not-linked`・`lab-report-link-conflict`） | ― | 「この結果の結び付けが変わりました。記録していません。読み直してください。」。読み直すと詳細は 13.6 の4の形になる |
| 閉じた・止まった・取り下げた（409 `lab-followup-completed`・`-stopped`・`-withdrawn`） | ― | 「この指示は、すでに（対応済み／中止／取り下げ）になっています。」＋読み直し。同時の別の人のときは上の行の文 |
| 完了を止めた（409 `lab-followup-correction-unacknowledged`・`lab-report-not-reviewed`・`lab-followup-identity-suspect`・`lab-followup-blocked-correction-unacknowledged`） | ― | 13.6 の押せない理由と同じ文。画面は409になる前に止めているが、同時に届いたときは窓の中に同じ文を出す |
| 同じ検体の取消を医師がまだ確かめていない（409 `lab-followup-specimen-doubt`。#1169） | ― | 対応済みにする窓・説明の窓：13.6 の5・13.7 の3の押せない理由と同じ文を出し、読み直す。指示の段で「いま説明した」を選んだとき：「同じ検体かもしれない別の結果の取消を、医師がまだ確かめていないため、説明したとは記録できません。指示していません。「いま説明した」を外して指示だけを出し、「未確認の結果」の［知らせ］で確かめたと記録してから、説明を記録してください。」（種類とメモは残し、チェックを外せばそのまま指示できる） |
| 同じ検体の取消の項目がない・形が違う応答（#1169） | 「対応待ちを読み込めませんでした。…」。「印なし」と出さない | その画面の「読み込めませんでした」。疑いなしとして対応済みにさせない（FS-11） |
| 同じ種類の開いた指示（409 `lab-followup-already-open`） | ― | 「同じ種類の対応が、すでに指示されています。」＋その指示を開く操作 |
| 受付が使えない（409 `encounter-cancelled`・`encounter-not-today`） | ― | 「この受付では記録できません（取消された受付です／今日の受付ではありません）。」 |
| 二重送信 | ― | 送信の間ボタンを押せなくし、押しても二重に送らない（画面とサーバー。UI-5-6） |

### 13.10 手数とキーボード

| ID | 場面 | 始まり | 終わり | 目標（入力を除く操作／画面の移り変わり） |
| --- | --- | --- | --- | --- |
| K-11 | 看護師が連絡して対応済みにする（F-看護-3・F-医事-9） | 対応待ちの一覧を開いた状態 | 対応済みになった（完了の知らせ） | 5 ／ 1（行を選ぶ → ［患者を開いて対応する］→［対応済みにする］→ 方法を選ぶ → 窓の［対応済みにする］）。連絡がつかなかったときの試みの記録は 3 ／ 1（行を選ぶ → ［患者を開いて対応する］→ 結果を選ぶ → ［連絡の試みを記録する］。入力を除いて 3） |
| K-12 | 医師が確認済みにして、続けて指示する（F-医師-6） | 確認の窓が開いた状態（K-03 の2手目の後） | 指示が記録された | 追加 2 ／ 0（種類を選ぶ → ［指示する］。メモは入力） |
| K-13 | 医師が診察中に、出ていた指示を説明して閉じる（F-医師-2。CASE-03 の5） | 診察画面で X.参照「検査結果」を開いた状態 | 説明が記録された | 2 ／ 0（［受診時に説明したと記録する］→ 窓の［説明したと記録する］）。氏名が長い・報告が多い・取り込めていない訂正がある患者では、ボタンの前に［採取 …］の1手が足される（3 ／ 0。V-12 の (2)。PR #1090 の画面 U4） |

- K-11 は、方法を選ぶ操作を入力と数えれば 4 ／ 1。連絡先は同じ画面に出るので、基本情報の画面へ移らない（二重入力 0）。
- キーボード：一覧は行を ↑↓ で選び、Enter で［患者を開いて対応する］（受付一覧と同じ）。書式は Tab で日 → 時刻 → 方法 → 結果 → メモ → ［連絡の試みを記録する］の順（UI-7-2）。書式で Enter は［連絡の試みを記録する］（軽い操作。UI-7-5）。重い操作は Enter だけで実行しない（窓の最初のフォーカスは［やめる］）。1つのキーだけの近道は付けない（UI-5-5）。日本語の変換の Enter では送信しない（UI-7-8）。

### 13.11 画面ごとに、読む API と使う項目

| 画面 | 読む API | 使う項目（表示・並び替え・絞り込み） | API の応答にない項目 |
| --- | --- | --- | --- |
| LF1 一覧 | 7.3（`scope`・`include`）・7.3a | 行：7.1 の要約＋患者の組（`patientId`・`patientNumber`・`name`・`nameKana`・`birthDate`・`age`・`sex`・`hasSameKana`・`hasActiveIdentityLink`）＋報告の採取日・検査会社・項目の名前の並び。見出し：`totalCount`・`correctionMarkCount`・`blockedCorrectionCount`・`unlinkNoticeCount`。左の列：7.3a。並びはサーバー | なし（**見出しの「確かめが要る」の数を行から数えない**ため、上の3つの件数を使う） |
| LF1 知らせ | 7.3 の `unlinkNotices[]` | 6.7 の中身（前の患者の組・報告 ID・採取日・項目の名前・種類・指示した医師・日時・状態・試みと完了の一覧・取消の日時・職員・理由・`contactedPatient`） | なし |
| LF2 詳細 | 7.4・7.2（指示の並び）・患者の基本情報の読み（電話番号） | 7.1 の全項目、記録の全件（行ごとの［誤記の印を付ける］の対象。6.5）、値の並べ（訂正の印があるとき。表は `items`、［訂正後の値を見たと記録する］の窓が送る `resultIds` は `currentResultIds`。7.1・6.6 の4）、`correctionValuesWithheld`（真なら値の表と［訂正後の値を見たと記録する］を出さず、13.6 の2の医事職員の形）。取消された指示では値・印・確認の状態が null | なし（`correctionValuesWithheld` は 7.1 に足した。医事職員には値の並べを返さない。6.6 の8） |
| X.参照・LR の対応の欄 | 6.9 の `reports[].followUps[]` と先頭の `openCount`・`openExplainAtVisitCount` | 種類・状態・印・指示した医師・日時・メモ | **メモ・指示した医師・日時が要約にあるか**（6.9 は「ID・種類・状態・印」）。実装の PR で 6.9 に足す（14.2 の R6） |
| 確認し直しの窓 | 6.9 の同上 | 同上＋**患者に伝えたか（出どころなし。14.2 の R5）** | R5 |
| 窓（対応済みにする） | 7.4 | 種類・メモ・指示・結果の採取日・項目名・確認の状態・試みの数 | なし |

### 13.12 実装の後に何を見て確かめるか

「確かめる状態」は、項目が最も押し出されやすいデータで書く。通し試験は領域でなく項目ごとに確かめる（`ux-design-quality.md` 4.2）。V・K は体験の設計の 6・7節に同じ行を足す（この PR）。

| ID | 主張 | 確かめる状態 | 確かめ方 | 担当 |
| --- | --- | --- | --- | --- |
| V-10 | LF1：見出しの行（件数と、訂正・取り込めていない訂正の件数・時点）、範囲の切り替え、知らせの1行、一覧の行が 1366×768 で4行以上・1366×660 で3行以上（確かめの印が2つある行を含む日で数える）、選んだ行の帯（識別と［患者を開いて対応する］）が、スクロールせずに見える。**1366 の幅で、見えている行の状態の列と確かめの列の右端が、一覧の見える右端の内側にある** | 1366×660 と 1366×768。看護師。指示が10件以上、うち取り違えの疑い1・検体の確かめ待ち1（#1169。見出しの件数が3種類になる）・訂正の印と医師の確認待ち（印が2つ）1・同じ読みの印のある患者1・カナ12〜13字と氏名9〜10字の患者1（その行に同じ読みの印）。知らせが1件。1行を選んだ状態。縦のスクロールバーが出る日 | 通し試験。見出しの行・範囲の切り替え・知らせの1行・選んだ行の帯の識別（患者ID・氏名・生年月日と年齢を項目に分け、選んだ行の患者の値で）と［患者を開いて対応する］は項目ごと。行の数は入りきった行を数えて下限と比べる。状態と確かめの列は、ビューポートの中に入りきった行ごとに、状態の文字と印の1つずつの右端が見える右端の内側にあること。印の読みやすさは画面の確認 | 受入テスト（`qa`） |
| V-11 | LF2：帯2（V-01 の項目）、見出しの行（患者ID・氏名・種類・状態）、確かめの知らせの**すべて**の見出しの文、電話番号、［連絡の試みを記録する］、［対応済みにする］とその押せない理由が、スクロールせずに見える | 1366×660 と 1366×768。看護師と医師（医師は同じ検体の取消の注意が最も長い）。取り違えの疑い・同じ検体の取消（確かめ待ち。#1169）・結果が訂正された・医師の確認待ちが**4つとも当たる**指示（知らせが最も多く、左の列が最も押し出される。知らせの本文の続きはスクロールで読めればよい）、氏名とカナが長く同じ読みの印とアレルギーの印がある患者（帯2が最も高い）、メモが500字の指示、対応の記録が10件 | 通し試験。上の項目を項目ごとに（電話番号は準備した値で探す。**別の電話番号を持つ患者を先に開いてから切り替え、前の患者の電話番号が出ていないことも確かめる（FS-1・FS-2）**。知らせは各見出しの文を項目ごとに）。右の列の2つのボタンが、左の列が縦にあふれても見えること（`boundingBox()` で比べる）。押せない理由の文が4つとも出ていることを文で | 受入テスト（`qa`） |
| V-12 | X：X.参照のタブの名前（「検査結果（未確認 N・受診時に説明 N）」を含む4つのタブ）、タブの中の件数の行、対応の欄の［受診時に説明したと記録する］が見える（本体の見出しの行は、受付済みの受付では折り返さず1行のまま）。**診察中**でも、件数の行は開いた直後に見え、ボタンは、開いた直後か、［採取 …］を1回押した後に、種類・状態と一緒に全体が見える（どちらかは「確かめる状態」）。**長いメモのとき**：開いた報告の全項目の値と、取り込めていない訂正の囲みが、スクロールすれば全部読める（X と LR） | 1366×660 と 1366×768。長いメモのときは、8項目の報告に、メモ500字の指示3件と取り込めていない訂正があるものと、メモ50字ほどの指示2件があるもの。医師。X.参照は既定の「本日と前回」で始め、検査結果のタブを開く前にタブの名前が見えること。開いている「受診時に説明」が1件の患者。**受付の状態は、受付済みと、診察中（下書きなし・下書きあり）の両方**（診察中は見出しの行に［状態を戻す］が並び、下書きを保存する前は引用の案内が出る）。診察中は次の2つ：(1) 氏名が短く、緊急の印のある報告が1件（見出しの行は1行）→ 開いた直後にボタンが見える。(2) 氏名が長く（10字。見出しの行が2行になる）、報告が5件（未確認4件）、指示のある報告にメモ500字の指示3件と取り込めていない訂正 →［採取 …］を1回押した後にボタンが見える（別の報告が開いているときと、その報告がもう開いていて下へ送られているとき）。(1) と (2) のそれぞれに、同じ検体の取消の確かめ待ち（#1169）を足した状態では、［採取 …］を1回押した後に、押せないボタンと理由の文の全部と印が見える（取消の囲みのある報告が自動で開いたときは、囲みと先頭の値を先に見せるため（LI-V19・V20）、件数の行が上へ送られることがある。そのときも、件数はタブの名前で見える。どちらを先に見せるかは、画面の確認で確かめる） | 通し試験。タブの名前は各タブを項目ごとに（件数の文字を含む）。タブを開いた後、件数の行と対応の欄の見出しの行内の項目、見出しの行が1行（`boundingBox()` の高さ）であること。長いメモのときは、項目ごとにスクロールし、値の行と囲みの全体が、留まる見出しの下・区画の中に入ることを位置で測る。診察中は、件数の行とボタン（(2) は対応の種類・状態とフォーカスの行き先も）を項目ごとに | 受入テスト（`qa`。受付済み）。長いメモのときと診察中は実装の PR（`web/e2e/lab-followups-reading.e2e.ts`） |
| V-13 | 確かめの窓（対応済みにする・受診時に説明したと記録する・取消の知らせ・確認の続きの段）で、対象の患者の氏名・患者ID・生年月日と年齢と、実行のボタンと［やめる］が、窓の内容が最も長いときも見える。内容の区画だけがスクロールする。**確認し直す窓**では、対応の件数と患者に伝えた件数の1行も、開いた直後に見える（13.7 の3） | 1366×660 と 1366×768。メモ500字・試み10回の指示、確認の続きの段（種類の選び肢が最大）、伝えた後に訂正された8項目以上の報告の確認し直す窓。開いた直後、方法未選択、送信中（「対応済みにしています…」）、結果が分からない間（V-07 と同じ時点） | 通し試験（V-07 の「この表で確かめる窓」に足す）。患者の識別は準備した値で探して全体が入っていること（V-07 の項目分け）。実行のボタンと［やめる］を項目ごとに | 受入テスト（`qa`）。確認し直す窓は実装の PR（`web/e2e/lab-followups-reading.e2e.ts`） |
| FS-1〜FS-8 | 画面の約束：(FS-1) 詳細の応答と**電話番号の読み**（開いた患者の基本情報の読み。13.4 の3）の `patientId` が開いている患者と違えば出さない。(FS-2) 患者を切り替えた後・タブを開き直した後に届いた前の応答（詳細と電話番号の読みの両方）を捨てる。(FS-3) 記録・完了・取り下げの要求の `patientId` が帯2の患者。(FS-4) 一覧の行と知らせの患者の組を組み替えない。(FS-5) 取り消された指示の画面に、値・訂正の印・取り込めていない訂正の印・［この報告の結果を開く］が出ない。(FS-6) 押せない理由の文が、当てはまるものすべて出る。(FS-7) 操作の後のフォーカスが body でない（13.8 の4つの操作ごと）。(FS-8) 医事職員の画面に、訂正の前後の値の表・値・［訂正後の値を見たと記録する］が出ず、13.6 の2の医事職員の知らせと押せない理由が出る（`correctionValuesWithheld` が真の応答で。6.6 の8） | 看護師・医師・医事職員。患者を2人開き替える（**電話番号の違う2人。開き替えた後に出る電話番号が、後に開いた患者の値であることを値で確かめる。前の患者の電話番号の読みを遅らせて、切り替えの後に届かせる場合を含む**）、医事職員の種類の指示に訂正の印が付いた状態（開いたものと閉じたもの）、取り消された結び付けの指示を前の患者で開く（別の患者に結び付け直し、その後に訂正を取り込んだ状態を含む）、3つの押せない理由が重なる指示 | 画面の試験（FS ごと）と、通し試験（FS-5・FS-7・FS-8）。名前に FS の番号を入れる。LS-1〜LS-7（`lab-results-review.md` 13.8）と同じ形 | 受入テスト（`qa`）と実装者 |
| FS-9〜FS-14 | 同じ検体の取消（#1169）：(FS-9) 13.5 の1行と 13.6 の5の文が、状態と職種ごとに出る。医師が確かめた後の文に「確かめられた」「伝えてよい」と読めるものがない。(FS-10) 押せない理由がほかの理由と並んで全部出る。409 は対応済み・説明・「いま説明した」の3か所で決めた文になる。(FS-11) 項目のない応答を「疑いなし」と出さない。(FS-12) 医師の窓の文が、当てはまる報告の受付番号だけを名指しする（確認メモ 13.7）。(FS-13) 知らせが出ていない医師も、指示し直せば知らせが出て外せる。(FS-14) 取り下げの窓に 13.8 の注意が出る | 確かめ待ち・確かめた・疑いなしの指示を、開いている・伝えた後・対応済み・取り下げと、看護師・医事職員・医師で。取り違えの疑いと重なる1件 | 画面の試験と、通し試験1本（`web/e2e/lab-specimen-doubt.e2e.ts`） | 受入テスト（`qa`）。FS-14 は実装者（`specimenDoubt.test.tsx`） |
| K-11〜K-13 | 13.10 の手数に収まる | 13.10 の始まりと終わり | 通し試験（`caseMeter`） | 受入テスト（`qa`） |
| 見た目 | 状態・印・知らせの種類が、白黒にしても見分けられる（VD-1-3）。確かめの印が行の中で埋もれない（見本の撮影と見比べる）。取り違えの疑いの強い注意が、ほかの注意と見分けられる | 1366×768 と 1920×1080。LF1・LF2・知らせの範囲 | 画面の確認（目で見る）。試験にしない：配色・揃いは機械で数えにくい | 画面設計担当 |

### 13.13 主な文言

| 場所 | 文言 |
| --- | --- |
| ボタン | ［患者を開いて対応する］［連絡の試みを記録する］［対応済みにする］［説明したと記録する］（窓の見出しは「受診時に説明したと記録する」）［受診時に説明したと記録する］（開く元）［訂正後の値を見たと記録する］［見たと記録する］［確かめたと記録する］［誤記の印を付ける］［指示を取り下げる］［取り下げる］［対応を指示する］［指示する］［対応を指示せずに閉じる］［この報告の結果を開く］［対応待ちの一覧に戻る］［一覧を読み直す］［知らせを開く］［患者を開く］［やめる］ |
| 送信中 | 「記録しています…」「対応済みにしています…」「取り下げています…」「指示しています…」 |
| 完了 | 「記録しました（13:15）。」「対応済みにしました（13:16）。」「取り下げました（13:20）。」「指示しました（10:11）。」「説明したと記録しました（10:12）。」 |
| 押せない理由 | 「伝えた方法を選んでください。」「理由を入れてください。」「医師が訂正後の値を確認し直すまで、対応済みにできません。」「検体の取り違えの疑いが消えるまで、対応済みにできません。」「先に［訂正後の値を見たと記録する］を押してください。」「先に［見たと記録する］を押してください。」「看護師か医師が訂正後の値を見たと記録するまで、対応済みにできません。」（医事職員）「医師が取消の知らせを確かめたと記録するまで、対応済みにできません。」（#1169） |
| 同じ検体の取消（#1169） | 担当の次の行動：「連絡の前に、伝えてよいかを、指示した医師（架空 一郎）に確かめてください。」「この結果は、12/16 11:20 に電話で伝えています。伝え直しが要るかを、指示した医師（架空 一郎）に確かめてください。」「（同）伝え直しについて医師から聞いていなければ、指示した医師（架空 一郎）に確かめてください。」「この指示は取り下げられています。連絡は続けません。」。知らせの場所：「医師の「未確認の結果」の［知らせ］に、この取消が出ています。医師が記録したら、［読み直す］を押してください。」 |
| 医事職員の訂正の知らせ | 「結果が訂正されました（12/17 09:12。変わった項目：HbA1c）。訂正後の値は、医事職員の画面には出ません。看護師か医師に、訂正後の値を見たと記録するよう頼んでください。」「医師が指示を取り下げて、指示し直すこともあります。」 |
| 空の欄 | 「印なし」「（メモなし）」「電話番号：なし」「対応の記録はありません。」「対応の指示なし」 |
| 結果の言葉（書式の選び肢と一覧の2段目で同じ） | つながった／つながらなかった／留守電に残した／番号が違った／その他。方法：電話／手紙／来院時に直接／その他。受診時に説明は、窓の見出しと完了の知らせでだけ使う |

- 用語は `ui-writing.md` 6節に足す（実装の PR で）：「対応待ち／連絡がつかず残す／対応済み／取り下げ／結び付けの取消により中止」（意味：6.1 の状態。使わない言葉：保留・完了・キャンセル・中止済み）、「誤記の印」（継続管理メモ 5.2 と同じ言葉。「訂正」と紛れない）、「見たと記録する」（取り込めていない訂正・訂正の確かめ。「確認済みにする」（医師の確認）と紛れない。使わない言葉：確認する・既読にする）。

### 13.14 画面に足さないもの（REQ-605 の6、`[R-SaMD]` F-26、ADR-0007）

- 電話の台本・案内の文・患者に伝える文面を、画面に出さない・作らない。メモは医師の自由記述をそのまま出し、ソフトは要約・書き換えをしない。
- 値から種類や急ぎを決めない・勧めない。目標値との比べの色・印を付けない。一覧の並びを値・検査会社の印・基準範囲との比べで変えない。「急ぎ」「優先」の言葉を画面に足さない。
- 連絡がつかない日数で目立たせない（11節。設定は後）。
- 「訂正の連絡が要るかを判断してください」は、判断を職員に求める文で、ソフトは判断しない。
- 医事職員に、訂正の前の値・訂正後の値を伝える文面・読み上げの台本を出さない・作らない。医事職員の画面には値そのものを出さない（API が返さない。6.6 の8）。医事職員が伝える中身は医師のメモの範囲に限り、メモはそのまま出す（PR #935 の臨床安全レビューの M1 の見解4）。

### 13.15 見本

| ファイル | 画面 | 場面 |
| --- | --- | --- |
| `design/mocks/lf-list.html` | LF1 対応待ちの一覧 | 看護師、取り違えの疑い・訂正・医師の確認待ちの行がある |
| `design/mocks/lf-notices.html` | LF1 の「知らせ」の範囲 | 患者に伝えていた知らせと、中止の知らせ |
| `design/mocks/lf-detail.html` | LF2 詳細 | 連絡がつかず残す・訂正の印・医師の確認待ち（［対応済みにする］が押せない） |
| `design/mocks/lf-states.html` | LF2 の状態の見せ方 | 取り違えの疑い、伝えた後に分かった、後で取消、中止、種類なし、空・読み込めない・権限なし、同時に別の人、医事職員の担当の指示に訂正の印（H。値を出さない） |
| `design/mocks/lf-dialogs.html` | 確かめの窓 4つ | 対応済みにする・受診時に説明したと記録する・取消の知らせ・取り下げ |
| `design/mocks/lf-confirm.html` | 確認の窓の続き | 確認済みにした後、続けて対応を指示する段 |
| `design/mocks/lf-reconfirm.html` | 訂正の後に確認し直す窓 | 報告への対応（伝えたか）を並べる |
| `design/mocks/lf-exam.html` | 診察画面 X | 件数（タブの名前と先頭の行）と、報告の見出しの後・値の前の対応の欄 |

撮影は 1366×768 と 1920×1080（`scripts/dev-app.sh album --mocks-only`）で、自分で見て直した。実測（`lf-detail.html`、1366×768。帯1・帯2・見出しの行を引いた本体の上端が y=153）：知らせが2つの状態で、［対応済みにする］の下端が y=596、その押せない理由の文が y=628 で、1366×660 の下端（y=660）より上にある。知らせが3つに増えても右の列は左と独立なので動かない。1366×660 そのものの撮影と、長い氏名・カナ・メモ500字・記録10件の状態は、見本では撮っていない（実装の PR の撮影で測り、V-11 の確かめる状態で通し試験にする。13.12）。診察画面 X の見出しの行は 1366×768 で1行に収まることを `lf-exam.html` で確かめた（件数の印を見出しの行に足すと2行になったので、タブの名前と先頭の行にした）。

### 13.16 実装で決めたこと（#1026。患者を開いた側の画面）

設計に書いていなかった細部と、設計から変えたところ。試験は、特に書かなければ `web/src/labFollowUps/patientSide.acceptance.test.tsx`（受入テスト）。

| 決めたこと | 理由 | 試験 |
| --- | --- | --- |
| 記録できたか分からない間（通信が切れた・5xx）は、最初に送った中身と `requestId` を固定し、欄を変えられない形にして、理由を欄の下に書く。4xx で断られたら固定を外す。ただし、分からないままの送り直しが 403 になっただけでは外さない（最初の送信が残ったかは、まだ分からない） | 中身を変えた送り直しは 409 になるか、二重の記録になる | 「途中で通信が切れたら…」の各試験、`followUpParts.test.tsx`（403） |
| 分からないまま窓を閉じたら、呼んだ画面が報告・指示を読み直す。読み直せなければ「対応の指示なし」と言い切らず、読めていないと書く | HZ-575・HZ-577 | 「指示がサーバーに残ったのに応答が失われ…」の節、`followUpParts.test.tsx` |
| ［対応を指示する］は、確認済みの報告なら、指示が既にあっても出す（13.7 の3は「指示がなければ」） | 対応済みにした後の伝え直し（6.6 の5）と、別の種類の指示を足す道が要る。同じ種類の開いた指示は、サーバーが 409 で止める | 「確認の窓の続き」「対応の欄」の節 |
| 対応の欄の［受診時に説明したと記録する］は、指示のメモの前に置く。操作の結果の知らせは、上に留まる見出しの中（対応の欄や値より前）に出す | メモは500字まで入り、後に置くとボタンも知らせも画面の下に隠れる（V-12、UI-6-9） | V-12（通し）、`followUpParts.test.tsx`（ボタンだけ） |
| 対応の欄を、上に留まる見出しから外す。記録・指示の後は、対応の欄の最初の行が見える位置に送る（13.7 の3を直した。PR #1090 の臨床安全 S1・画面 U3） | 留めたままだと、長いメモが値と取り込めていない訂正の囲みを覆う。1366×660 では51字のメモ2件でも、8項目の値が1つも見えなかった（画面の確認の実測） | `web/e2e/lab-followups-reading.e2e.ts` の1本目、`followUpParts.test.tsx` の「報告の対応の欄の置き場」 |
| 引用の案内（［O欄に引用］は…使えます、候補を読み込み中・読み込めない など）を、報告の並びの上から、開いた報告の値の並びのすぐ前へ移す（PR #1090 の画面 U4） | 並びの上の2行（60px）が対応の欄を押し下げ、診察中・下書きなしの 1366×660 で［受診時に説明したと記録する］が見えなかった。案内を使うのは値の行なので、値の近くで読めれば足りる | `lab-followups-reading.e2e.ts` の「V-12・K-13（診察中・氏名が短い…」、`followUpParts.test.tsx` の「引用の案内の置き場と…」 |
| 件数の行の［採取 …］で、対応の欄まで送る。留まる見出しの高さは、その場で測って空ける（13.7 の5。PR #1090 の画面 U4・動作確認 M3） | 氏名が長い・報告が多い・取り込めていない訂正がある患者では、案内を移しても開いた直後には見えない。見出しの高さは印や知らせで変わり、決まった余白では、種類と状態の行が見出しに隠れた | 同じ通し試験の「V-12・K-13（診察中・氏名が長い…」、`followUpParts.test.tsx` の同じ節 |
| 対応の欄では、この場で説明を記録できる指示を先頭に置く（13.7 の3） | 先に出された指示のメモが長いとボタンがその下に隠れ、開いている指示が4件以上あると「ほか N件」に入って、ボタンが出ないことがある | 同じ通し試験、`followUpParts.test.tsx` の「この場で説明を記録できる…」 |
| 確認し直す窓の、値の表の前の1行と、対応を読めていないときの文（13.7 の3を直した。PR #1090 の画面 U1・コード R4） | 8項目の報告では、対応の表が窓の下に隠れ、伝えた後の訂正と気づかないまま確認し直せる | 同じ通し試験の1本目、`followUpParts.test.tsx` の「確認し直す窓の、隠れない1行」 |
| 「いま説明した」は、日時を NULL で送る（PR #1090 のコード M1） | 端末の時刻を送ると、サーバーより少し進んだ端末で 400 `occurred-in-future` になり、段に日時の欄がないので直せない | 同じ通し試験の1本目（端末の時計を90秒進める） |
| 窓のない操作が失敗した後は、押したボタンへフォーカスを戻す（13.8。PR #1090 の画面 U2）。前の記録の読み直しが遅れて終わっても、いちばん後に押したボタンに置く（同 U5） | 送信中に押せなくなったボタンからフォーカスが外れ、キーボードでは画面の先頭からやり直しになる。前のボタンへ移ると、続けた Enter が別の操作になる | `lab-followups-reading.e2e.ts` の2本目、`LabFollowUpDetail.test.tsx` の「操作の後のフォーカス」 |
| ［その指示を開く］は、応答を待つ間に画面が外れたら何もしない（PR #1090 のセキュリティ R1） | 後から開いた患者の画面が切り替わり、連絡の試みの書きかけが確かめなしに消える | `Workspace.labResults.test.tsx` の「HZ-577・HZ-570 ［その指示を開く］」 |
| LF2 の左右の列を同じ幅にする（見本は 58:42）。記録の書式は、欄を横に並べて詰める | 1366×660 で押せない理由が3つ重なると、右の列が狭いと2行ずつに折れて下に隠れる | V-11（通し） |
| 連絡した日時・伝えた日時・説明した日時は、13.4 のとおり日と時刻の2つの文字の欄（#777 で、ブラウザの日時の欄1つから変えた）。初期値は窓・書式を開いた時刻。空か読めなければ送らず、欄の下に理由を書く | ブラウザの日付・時刻の部品は端末の表示言語で形が変わる（VD-5-9）。書式の高さは、ラベルと欄の置き方で抑える（V-11） | 「日時の初期値は…」「日時が空の間は…」 |
| 連絡の試みの書きかけは、指示の ID ごとに画面が持つ。別の指示へ移っても残し、別の指示の書式には出さない。ほかの画面・別の患者・ログアウトの前には確かめる | UI-3-8、HZ-570 | 「UI-3-8 連絡の試みの書きかけ…」の節 |
| 先に対応済みにした人が今の職員かを言い分けない（13.9 の「あなたが先に」は出さない） | 7.4 の応答に、記録した人が今の職員かを見分ける項目がない | ― |
| 患者の基本情報の応答の `patientId` が頼んだ患者と違えば、患者を開かない（どの画面から開くときも） | FS-1。電話番号だけでなく、氏名も取り違えになる | `Workspace.labResults.test.tsx` の「HZ-570・FS-1（#1026）」 |
| 医師でない職員の、受診時に説明の完了と、その誤記の印の 403 は、拒否の記録と監査（`denied`）に残す | 8節 | `Issue1026FollowUpDenialAcceptanceTests` |

- 電話番号は、保存の形（区切りのない数字。`patients.md` の入力の決まり）のまま出す。患者の画面（基本情報）と同じ。

### 13.17 同じ検体の疑いの見せ方に、構造の設計が求めること（#1169）

配置と文言は `ux-designer` がチケット #1169 のコメント【画面の設計】で決め、13.5〜13.9・13.12・13.13 と確認メモ 13.7 に写した。次は構造の側の約束。

- **注意**：`specimenDoubt` があれば、一覧の行の「確かめ」の列と、詳細の一番上に文字で出す（13.6 の並びでは、`identitySuspect` の次）。`false` では「連絡の前に医師に確かめる」ことが分かる文にする。`true` では、医師が取消の知らせを確かめたと記録したことだけを書き、「この患者の検体と確かめられた」「伝えてよい」と読める文にしない（既読はそこまでを意味しない）。
- **言い切らない**：採り直した正しい検体にも出るので、`identity-changed` の「この結果を伝えないでください」と同じ文にしない。
- **伝えた後**：完了した指示・つながった試みのある指示では、伝え直しが要るかを医師に確かめる文を添える（13.6 の3の「閉じた指示に出たとき」と同じ形）。
- **押せない理由**：`false` の間は［対応済みにする］［受診時に説明したと記録する］を押せない形にし、ほかの理由と並べて理由を出す（13.8）。409 `lab-followup-specimen-doubt` も同じ文にし、読み直す。医師には、未確認の結果の一覧の知らせで確かめたと記録すれば外れることを書く。
- **見出しの件数**：`specimenDoubtCount` を、0件でなければ出す（13.3 の1）。
- **医師の窓**（確認メモ 13.7 の、取消の知らせを確かめたと記録する窓）：次を書く（項目は 6.6b の8。文は今の［結び付けを確かめる］から取り消す案内とそろえる）。
  - `concernsMe` が真の残っている報告があるとき：「記録すると、残っている報告への対応を、担当が対応済みにできるようになる」ことと、**この患者の検体でなければ、記録の前に、残っている報告の結び付けを取り消す**こと。指示の取り下げを、その代わりの操作として書かない（6.6b の5）。真の報告がなければ、対応済みにできるようになるとは書かない（その記録では外れない）。
  - `toldPatient` が真の残っている報告があるとき：その結果を患者に伝えた記録があることと、伝え直しが要るかを判断してから記録すること（記録すると、対応済みの指示は担当の一覧の先頭からも消える）。偽のとき「伝えていません」と書かない。
  - 項目がない応答は、偽として扱わず、読めないことを書く（FS-11 と同じ考え方）。
- **画面の試験**：(FS-9) 注意が一覧・詳細に出る、`false` と `true` の文が違う、(FS-10) 押せない理由がほかの理由と並んで全部出る、(FS-11) `specimenDoubt` の項目がない応答を「疑いなし」と出さない、(FS-12) 医師の窓：対応済みにできるようになる文が `concernsMe` が真の報告があるときだけ、伝えた記録の文が `toldPatient` が真の報告があるときだけ出る。この患者の検体でないときの操作として結び付けの取り消しを案内し、指示の取り下げを代わりの操作として出さない。`concernsMe`・`toldPatient` のない応答を偽として出さない。通し試験は、取消 → 担当の一覧の注意 → 医師の記録 → 対応済みの1本を置く。

## 14. 未決事項

### 14.1 決めていないこと

1. 「受診時に説明」の受付の日の決まり（6.2 の7・6.4 の3で「今日」に限った）：診察の後で記録を書く運用（夜にまとめて書く）で、前の日の受付に記録したい場面が出たら、受付の状態（診察終了まで）で縛る形と比べる。【推測】で今日に限った。
2. 担当の職種を指示ごとに選び直せる形（種類が決める担当と別に）：架空の流れで「同じ電話を看護師と医事職員のどちらでもよい」が多いと分かったら、`assignee_role` に「看護師か医事職員」を足すか、指示に担当の上書きの列を足す。今は種類を2つ作れば足りる。
3. 対応の一覧で「指示を出していない確認済みの報告」を拾うか（CASE-03-R6 の穴。HZ-575）：拾うと、正常で対応の要らない結果まで全部出る。確認の窓で指示を続けて出せる画面と「対応の指示なし」の表示で減らし、拾う一覧は作らない。架空の流れで指示の出し忘れが問題になったら、確認の窓に「対応なし」を明示で選ばせる形と比べる（確認の API を変えることになる）。実在の患者に使う前には必ず決める（14.2 の臨床安全 R4）。
4. `identity-changed` の取り込めていない訂正で完了を止めた指示（6.4 の7）は、検査会社の受けられる訂正が入るまで閉じられない。拒んだ訂正を職員が片付ける道（確認メモ 14節の3・11節の「拒んだ訂正の片付け」）を作るときに、片付けの行で止めを外す条件を同じチケットで決める。
5. **（決めた。PR #935 の臨床安全レビューの M1 で閉じた）訂正の前後の値を医事職員に見せてよいか**：見せない。API が `record.history.read` で値を絞り（7.1）、訂正の印の確かめは医事職員を 403 にし（6.6 の4）、医事職員の担当の指示は看護師か医師が確かめるか、医師が取り下げて指示し直す（6.6 の8・13.6 の2）。もとの問いは次のとおり（記録として残す）：7.4 は `lab_result.respond`（医事職員を含む）に、訂正の印があるとき指示のときの値と今の値を返す。体験の設計 3.2 は検査結果の画面 LR を医師・看護師・管理栄養士に限り、医事職員は結果の値を読まない前提で画面を組んだ。担当が医事職員の種類（5.1）の指示に訂正の印が付いたとき、画面が値の表を出すと、医事職員が REQ-701 より広く検査値を読む。画面の案：医事職員には値の表を出さず、「訂正された項目の名前」と「看護師か医師に確かめてください」だけを出す（項目名は 7.1 の `correctionMark` にある）。API が職種で値を絞るか、画面が出し分けるかを実装の PR の前に決める。【推測】で、画面で出し分ける案を置いた。
6. 同じ検体の疑いで完了を止め、医師の取消の知らせの既読で外す形（6.6b）：採り直した検体で止まることが架空の流れで多い、または医師が知らせを読まずに記録する誤りが問題になったら、指示ごとに「伝えてよい」を記録する形（6.6b の5の E）と比べ直す。
7. X に関わる医師が全員使っていない医師（退職・休み）のとき、完了した指示の `unconfirmed` は、別の医師が X に新しく対応を指示して知らせを受けるまで一覧に残る。確認の引継ぎ（REQ-604 の3。確認メモ 14節の4）で知らせを引き継ぐときに、一緒に片付ける。

### 14.2 実装の PR で拾うこと（PR #932 のレビューの推奨の申し送り）

実装の PR は、次の各行をPR本文の受入条件との対応の表に1行ずつ並べ、どう扱ったかを書く（lessons「全員」の「実装の PR で〜を足す」の教訓）。

| 出どころ | 拾うこと | 時期 |
| --- | --- | --- |
| コード R1 | 完了の誤記の印で、同じ結び付け・同じ種類の開いた指示が2つになる（指示A → 完了 → 同じ種類の指示B → Aの完了に誤記の印）。誤記の印を 409（例 `lab-followup-already-open`）で止めるか、許して2つを並べて出すかを決め、5.3 のトリガーと LF-6・LF-17 の不変条件に書く。HZ-577 の二重の電話に当たる | 実装の PR |
| コード R3 | 6.2 の `completeAtVisit` で同時に作る完了の行の `request_id` を決める（指示と同じ値にすると、6.3 の口に同じ `requestId` を送ったとき 200 で前の完了が返る。別の値を作るなら作り方を決める）。6.2 の2の冪等の比べに完了の行の `occurredAt`・`note` を入れる（同じ `requestId` で `note` だけ違う送り直しを 409 にする）。6.2 の2と LF-12 に書く | 実装の PR |
| コード R4 | 状態の決め方が、トリガーの SQL（「開いている」の判定）と照会 `LabFollowUpState` の2か所になる。DB の関数1つに状態を置いてトリガーと照会の両方が使うか、LF-17 で操作ごとに両者の一致（画面で開いている ⇔ トリガーが試みを通す）を確かめる。5.3 の末尾の「アプリの確かめで守るもの」（訂正の印・確認の状態・取り込めていない訂正）も同じ1か所の照会から決める | 実装の PR |
| コード R5 | 7つの表を足すので、`docs/operations/information-assets.md`（NFR-066）を同じ PR で更新する（5節の関門のファイルの変更と並べて確かめる） | 実装の PR |
| 臨床安全 R1 | `hazards.md` の HZ-541・HZ-542 の「まだ確かめていないこと」（「確認の取り下げ…M3-07 と合わせて」）を、このチケットでは確認の取り下げを作らなかったこと・11節の約束・ADR-0057 の見直す条件に書き換える。HZ-528 の「説明・指導した看護師には何も届かない」の行を、6.7 の担当の職種への知らせで置き換える | 実装の PR（15節と一緒に）。**PR #940 のレビューの直しで行った**（HZ-541・HZ-542・HZ-528） |
| 臨床安全 R2 | `explained_at_visit` の完了の `occurred_at` の日本の日付が、受付の診療日（今日）と同じであることを境界で確かめる（6.2 の7・6.4 の3。違えば 400 か 409 の符号を決め、LF-3 に足す）。「どの受診で説明したか」の記録が受付と食い違わないため | 実装の PR。**#536 の実装の PR #940 で決めた**：日本の日付が受付の診療日と違えば 400 `occurred-not-on-visit-day`、今より後は 400 `occurred-in-future`（DB の CHECK に当てて 500 にしない）。指示の口（`completeAtVisit` で日時を送ったとき。省けば DB の `now()`）と記録の口の両方。LF-3 に足した |
| 臨床安全 R4 | HZ-575（確認済みにして指示を出さなかった結果が、誰の一覧にも出ない）を片付ける。確認の窓で「対応なし」を明示で選ばせる形（ADR-0057 の見直す条件、14.1 の3）を決める | **本番前**（`before-production`。実在の患者に使う前に決める。架空の流れでは出し忘れが問題になるかを確かめにくいため）。画面の側：確認の窓の続きの段に［対応を指示せずに閉じる］を置いた（13.7 の2。選んだことは記録されない）。「対応なし」を記録する形に決めたら、このボタンの名前と挙動を置き換える |
| 臨床安全 R5（画面の設計が書く：必要な項目） | 確認し直しの窓（13.7 の3）に出す「患者に伝えたか」の出どころが未決。画面が要る項目：指示ごとに `toldPatient`（真偽。取り消されていない完了か、結果が `reached` で取り消されていない試みがあるか）と、その最も新しいものの日時・方法（`toldAt`・`toldMethod`）。結び付けが取り消された指示の `contactedPatient`（6.7）と同じ定義を、取消のない指示にも使う（取消の有無で定義を2つにしない）。出す場所：7.4 と 6.9 の `reports[].followUps[]`。画面は、この項目がなければ「伝えたか」の列を「（読み込めません）」と出し、「伝えていません」と出さない（記録がないことを「なし」と読ませない。UI-3-5 の考え方） | 実装の PR（API の頼みとして決める。確認の窓から指示を出す流れより前に決める）。**#536 の実装の PR で決めた**：7.4 と 6.9 の `reports[].followUps[]` に `toldPatient`（真偽）・`toldAt`・`toldMethod` を足した。定義は上のとおりで、`LabFollowUpState.ToldPatient` の1か所で決める。結び付けが取り消された指示は `contactedPatient` と同じく取消の時点の記録で決める（取消の後の誤記の印では弱めない） |
| 画面 R6 | 6.9 の `reports[].followUps[]` の要約に、メモ・指示した医師・日時を足す（13.7 の3の対応の欄が使う。6.9 は ID・種類・状態・印だけ）。X の診察画面の件数 `openExplainAtVisitCount` は人の口（患者ごとの読み。閲覧が記録される）から読み、自動の読み直しには載せない（13.7 の5。載せるなら読みの応答に入れる） | 実装の PR。**#536 の実装の PR で** `memo`・`instructedBy`・`instructedAt` を要約に足した。件数は 7.2 の応答にだけ置き、自動の読み直しの口には載せていない |

## 15. 危険事象（`hazards.md` に実装の PR で書く）

HZ-501〜599 の領域に、HZ-570〜579 として足す（HZ-516〜519・531 は PR #926、532〜539・557〜559 は空いているが、同時に進むチケットと重ならないよう 570 から振る。重なれば実装の PR で振り直す）。既存の HZ-528（取消の後に前の患者に結果が残る）に、対応の扱い（中止と知らせ）を対策として足す。加えて、HZ-528 の「起こりうること」に次の経路を、対策に次の守りを足す（PR #932 の臨床安全レビューの S1・コードレビューの M1）：

- 起こりうること：前の患者（P1）の結び付けを取り消して P2 に結び付け直した後に訂正が届き、P1 の側に残った対応の指示（中止・対応済み・取り下げ）に「結果が訂正された」の印が付いて、P1 の対応の一覧・詳細に P2 の訂正後の値が P1 の結果として出る。担当が P1 に電話して P2 の値を伝える。
- 対策：訂正の印・取り込めていない訂正の印は結び付けが生きている指示にだけ付く（6.6 の1・3、6.6a の1）。結び付けが取り消された指示の読みは値・印・確認の状態を返さない（6.9・7.1・7.4）。確かめの口は 409（6.6 の4・6.6a の5）、取消のある指示への確かめの行はトリガーが拒む（5.5・5.7）。試験：LF-8・LF-17、10.1 の壊す確かめ（6.6 の1の条件を外すと LF-8 が落ちる）。

| 番号（案） | 起こりうること | 対策の節 | 試験 |
| --- | --- | --- | --- |
| HZ-570 | 別の患者の対応の指示・連絡の記録・完了を、開いている患者のものとして書く（一覧の行の取り違え、遅れて届いた応答、同じ読みの患者） | 5.2〜5.6 の複合の外部キー、6.2〜6.7 の【患者の照合】、7.3 の患者の組、13節 | LF-10・LF-11・LF-17 |
| HZ-571 | 伝えていないのに対応済みになる（つながっただけで閉じる、二度押し、別の行を閉じる）。誤って閉じたまま戻せない | 3.3、6.1、6.4、6.5 の誤記の印、冪等キー | LF-5・LF-6・LF-12 |
| HZ-572 | 結び付けを取り消した結果に基づき、誤った患者に連絡し続ける・連絡したことに誰も気づかない。取消の後に、伝えた記録（完了・つながった試み）へ「この患者のものではなかったから誤り」と誤記の印を付け、患者に別人の結果を伝えた知らせが弱まる・消える（PR #932 の臨床安全レビューの S3） | 6.1 の `stopped_by_unlink`、6.7 の知らせと `contactedPatient`（取消の時点の事実で決め、取消の後の誤記の印 `after_unlink = true` では変えない）、5.3 のトリガー（`after_unlink` の一致） | LF-7・LF-8・LF-17 |
| HZ-573 | 訂正の前の値を伝える。訂正後の値を誰も確かめないまま閉じる。担当が訂正の印を確かめた後、医師が訂正後の値を見ないまま、訂正前の値に対する医師の指示のまま伝えて閉じる（PR #932 の臨床安全レビューの S2）。**値を見ていない職種（医事職員）が「訂正後の値を見た」と記録して印を消し、訂正の前の値を伝える。医事職員が API の応答から訂正の前後の値を読み、伝える（PR #935 の臨床安全レビューの M1）** | 6.6、6.4 の5・6（報告が確認済みでなければ誰も閉じられない）、7.1 の `reportReviewState` と 13節の表示、確認の窓に報告の指示を出す（13節）。**6.6 の4・8（訂正の印の確かめは `record.history.read` を持つ職種だけ。医事職員は 403 `cannot-read-values`。医事職員の担当の指示は看護師か医師が確かめる）、7.1（値の並べは `record.history.read` を持つ職員にだけ返す）、13.6 の2・13.14（医事職員に値・伝える文面を出さない）** | LF-9（医事職員と値の (1)〜(4)）・LF-17 |
| HZ-574 | 指示された対応が誰の一覧にも出ない（担当の職種の取り違え、来院しなかった、連絡がつかない） | 5.1 の変えない `assignee_role`、6.8、完了は明示だけ | LF-4・LF-15・LF-16 |
| HZ-575 | 確認済みにして指示を出さなかった結果が、誰の一覧にも出ない（CASE-03-R6 の穴） | 6.9 の「対応の指示なし」の表示、13節（確認の窓から続けて指示する） | LF-15（指示した場合）。指示しなかった場合を拾う一覧はない（14.1 の3。残る危険。本番前に決める：14.2 の臨床安全 R4） |
| HZ-576 | ソフトが値から対応を決める・勧める、病状を告げる文面を作る（医療機器プログラムの線） | 6.2 の注、13節 | LF-1 |
| HZ-577 | 指示の重なりで同じ患者に二重に電話する、誤った種類の指示が残る | 6.2 の5、6.5 の取り下げ | LF-2・LF-6 |
| HZ-578 | 「受診時に説明」を別の患者・別の日の受付に結び付ける | 6.2 の4・7、6.4 の3 | LF-3 |
| HZ-579 | 取り込めていない訂正（検査会社が誤りとした値、識別の欄が違う訂正による検体の取り違えの疑い）のある結果を、対応の担当が伝えて閉じる。伝えて閉じた後に拒まれた訂正が届いても、対応の担当に届かず、伝え直しの判断が漏れる（PR #932 の臨床安全レビューの S4。確認メモ 6.10 の知らせは医師だけ） | 6.6a（指示の印、閉じた指示も一覧の先頭に出す、担当の確かめ）、6.4 の7（`identity-changed` では確かめても閉じられない、ほかは確かめるまで閉じられない）、13節の表示 | LF-19・LF-17。残る危険：連絡の試みは止めないので、画面の印を見落として伝えることはありうる（画面の確認で見る）。`identity-changed` で止めた指示は、検査会社の受けられる訂正が入るまで閉じられない（14.1 の4） |

- HZ-573 の行の太字の部分（値を見ていない職種が「訂正後の値を見た」と記録する経路と、その対策・試験の項目）は、PR #935 の臨床安全レビューの M1 で足した。`hazards.md` には、この設計の PR では書かず、実装の PR で HZ-573 の「起こりうること」「対策」「確かめている試験」に書く（LF-9 の「医事職員と値」の (1)〜(4) の試験の名前を結び付ける）。HZ-570〜579 のほかの行と同じく、設計の PR は `hazards.md` を触らない。
- **#1169 の実装の PR で `hazards.md` に書くこと**（6.6b）：
  - HZ-572：「起こりうること」に、同じ検体かもしれない別の報告の取消を知らないまま担当が連絡する経路を足す。「残る危険（#1145）」の、対応の担当に疑いが出ないという文を外し、「対策」に 6.6b（注意、完了の止め、伝えた後の一覧への戻し）、「確かめている試験」に LF-20〜LF-28 と画面の試験の実際の名前を足す。
  - HZ-528：「残る危険（#1145）」の、対応の担当の一覧に印が出ないという文から、対応の担当を外す（記録への引用・文書は残す）。「対策」に、P の検体でないときは取り下げでなく結び付けの取り消しを案内すること（6.6b の5、13.17）を足す。
  - HZ-546（取消の知らせを誤って記録する。PR #1190 の臨床安全 R5）：「害」に、残っている報告への対応の完了の止めも外れ、対応済みの指示が担当の一覧の先頭から消えることを足す。「対策」に、窓の文（13.17）と、誤って記録したときの戻し方を足す。既読は元に戻せないので、残っている報告がこの患者の検体でなければその結び付けを取り消す。まだ判断できず、連絡も止めたいなら、開いている指示を取り下げ、この患者の検体と分かったら指示し直す（指示し直しても、既読は残っているので止まらない）。記録する前なら、記録も取り下げもせずに残せば、残っている報告に関わる医師の誰かが記録するまでは、対応済みにできないまま止まる（N1）。関わる医師が2人以上いるときは、ほかの1人が記録すると、自分が残していても止めは外れ、自分の知らせは残る（PR #1204 のコード M1・画面 U1）。対応済みの指示を担当の一覧に戻す方法はないことを、残る危険に書く（N2）。
  - 残る危険として書くこと：(1) 連絡の試みは止めないので、注意を見落として伝えることはありうる。(2) 医師が中身を確かめずに知らせを記録すると、止めが外れる（注意は残る）。(3) 採り直した正しい検体でも1度止まる。注意が見慣れて読まれなくなりうる。(4) 条件が #1145 と同じなので、採取日と指示の両方が変わった送り直しと、二重の登録には出ない。(5) A が P に結び付け直されていて、医師の既読もあると、担当には何も出なくなる。順番は問わない：既読の後に、事情を知らない職員が A を結び付け直したときも注意が消え、記録済みの医師にも伝わらない。(6) つながった試みのある指示を取り下げると、疑いが残っていても担当の一覧に出ない（詳細と患者ごとの読みには出る）。X の結び付けを取り消せば 6.7 の知らせが出る。(7) この仕組みを入れる前に付いた既読と、古い書き出しから取り込んだ既読も「医師が確かめた」と数える。その医師は、止めを外す記録だとは知らされていない。
