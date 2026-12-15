# 次回の目安と次の予約、「目安はあるが予約がない」（構造・データ・API）

- チケット：#539（M3-10、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：ADR-0051（この設計メモで決めた、目安の置き場所と持ち方（下書きを置かない）、「目安はあるが予約がない」の判定の規則、読みの口の向き、目安から予約を取るときの照合）。従うもの：ADR-0002・0016（モジュールの境界、スキーマをまたぐ外部キーを張らない）、ADR-0014（設定は定義を持つモジュールが宣言し、診療ルールの値の既定は使わない）、ADR-0023（状態の連動、ロックの順）、ADR-0031（予約の状態、「受診あり」の正本は取り消していない受付）、ADR-0036・0042（Orders、`IEncounterOrderStateSource`、`IEncounterRecordPresence`）、ADR-0027（診療支援層は FHIR の口からだけ読む）、ADR-0003（FHIR は境界で変換する）
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-10 と3節の共通の受入条件、REQ-512 の1〜4、REQ-605 の5、REQ-410 の5（「次回の受診時」）、REQ-101（予約）、CASE-01 の場面6・11（R11）、CASE-02 の始まり。危険事象 HZ-202（主）、HZ-201・HZ-204・HZ-216
- 土台の設計メモ：`docs/specs/appointments.md`（以下「予約メモ」）、`docs/specs/lab-orders-and-nutrition-requests.md`（以下「検査の指示メモ」）、`docs/specs/prescriptions.md`（以下「処方メモ」）、`docs/specs/care-followup.md`（以下「継続管理メモ」）、`docs/specs/experience-design.md`（以下「体験の設計」。F-医事-7・F-医師-4・K-06・K-09）。書いていない共通の決まり（`tenant_id` と行単位のセキュリティ、`tenant_id` を先頭にした一意制約と外部キー、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`、拒否の記録、problem+json、冪等キー `requestId`）は処方メモ 5節・6節のとおり
- この設計メモは約束（データの形、状態の意味、取り違えの防ぎ方、失敗したときの扱い）に絞る。実装の細部（クラスの分け方、照会の書き方）は実装者が決める
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）が 14節に足す。画面が読む API とデータの形は 7節に書く

## 1. 目的と利用場面

1. **次回の目安を記録する（場面6）**：医師が診察の中で、受付ごとに次回の受診の目安を「日付」か「何週間後」「何か月後」で決め、メモ（「次回 栄養指導」など）を添えて保存する。値は医師が決め、ソフトは候補・既定を出さない（REQ-512 の1）。
2. **会計のときに次の予約を取る（場面11）**：医事職員が受付一覧で会計待ちの行を選ぶと、その受付の目安（目安の日・メモの有無）、「次回の検査あり」（その受付で出た「次回の受診時」の検査の指示）、その患者の次の予約の有無が出る。そこから予約の画面を開き、目安の日を候補にして予約を取る（REQ-512 の2・3、体験の設計 K-09）。予約は既存の予約の登録（#376）で作り、目安の受付を添えて送ると、サーバーが予約の患者と目安の患者を照らす（共通の【患者の照合】）。
3. **取り漏れに気づく（REQ-512 の4、REQ-605 の5）**：医事職員が「目安はあるが予約がない」患者の一覧を開く。予約を取らずに帰った患者と、予約を取り消して取り直していない患者が、どちらかが分かる形で並ぶ。目安の日から何日過ぎたら「過ぎた」の印を付けるかは医療機関の設定で、既定は使わない（V-03 は例）。

- 誰が：医師（目安の記録・変更・取り除き）、医事職員・看護師・医師（目安を見る、予約を取る、一覧を見る）。管理栄養士は目安を見ない（REQ-701 の「予約・受付」の行で、管理栄養士は栄養指導の予約だけ）。
- 危ないこと：
  - 別の患者・別の受付の画面で目安を入れる（[S-154] の型）。
  - 目安から予約を取るとき、画面に残った別の患者で予約する（HZ-204 の (a) の型。目安の患者は予約がないまま残る）。
  - 予約を取り消して取り直していない患者が、「予約がある」側に数えられて一覧から漏れる（HZ-202）。
  - 本体の一覧と M5 の抽出（M5-07）が「目安はあるが予約がない」を別の意味で判定し、片方にだけ出る・片方で対応したのに他方に残る。
  - ソフトが目安の日を決める・勧める（REQ-512 の1。[R-SaMD] の非該当の条件。10節）。

範囲の外（作り直しなしに足せる形にする。13節）：目安を複数持つこと（`accounting.md` の前提3が外れたとき）、「何日以内」の幅を持つ目安、担当医・予約の種類の指定、M5 の抽出の条件（M5-07）、FHIR の読み（M5-07）、時系列への表示、代行入力（REQ-307）。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-512 の1（受付ごとに目安（日付か期間）とメモ。値は医師が決める） | 3.1・3.2、5.2 の `next_visit_guide`・`next_visit_guide_version`、6.2、7.1。既定・候補を持たない（4.4） |
| REQ-512 の2（会計待ちの受付ごとに目安が出て、そこから予約を取れる） | 6.5（受付一覧・受付の読みの `nextVisitGuide`・`nextAppointment`）、6.6（予約の作成に `sourceEncounterId`）、7.2・7.3 |
| REQ-512 の3（「次回の検査あり」） | 6.5 の `nextVisitLabCount`（検査の指示の「次回の受診時」。#532 は取り込み済みなので、このチケットで作る） |
| REQ-512 の4（目安の後に取り消していない予約（来院せずを含む）がない患者。取らなかった・取り消したを見分ける。来院せずは含めない） | 3.3、6.7 の判定の規則、6.8 の一覧、7.1 |
| REQ-605 の5（一覧の条件を見せる。何日過ぎたら載せるかは医療機関の設定。例 V-03） | 3.6、6.8 の `condition`・`overdue`、設定 `orders.next_visit_guide.overdue_after_days` |
| 共通の【患者の照合】（目安から予約を取るとき） | 3.5、6.1、6.6 |
| 共通：別の医療機関に届かない、認可、監査、書き出し、危険事象、CASE-01、ログ | 5.1（行単位のセキュリティ）、8節、5.5、9節・15節の4、12節 |
| CASE-01-R11、CASE-02 の始まり（D0 に次の予約を取った状態） | 12.1 の NV-15・NV-16 |

## 3. 比べた案と選んだもの

### 3.1 目安を置くモジュール（ADR-0051 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. Orders（スキーマ `orders`）に置く | 目安は医師が受付の中で出す指示で、処方・検査の指示・栄養指導の依頼と並ぶ（ADR-0036 の決定1が見込んだ「指示」の置き場所）。「次回の検査あり」（検査の指示の `next_visit`）を同じモジュールの中で数えられ、口が要らない。会計待ちの表示は既存の `IEncounterOrderStateSource`（Reception が定め Orders が実装）に項目を足すだけで出る。受付の取消との関係も既存の `IEncounterRecordPresence` に種類を足すだけ | 採る |
| B. Reception（予約と同じスキーマ）に置く | 目安と予約・受付が同じスキーマになり、「目安はあるが予約がない」を1つの照会で決められ、目安 → 受付の患者の一致を複合の外部キーで守れる。しかし医師の指示が受付・予約のモジュールに入り、「次回の検査あり」を Orders から読む口が要る。指示の種類ごとの置き場所がばらける | 採らない |
| C. Records（診療録）に置く（記録の P 欄の一部として） | 目安は自由記述の記録でなく、日付と期間の値を持ち、会計・一覧が読む。記録の確定（版）と結ぶと、記録の訂正のたびに目安の読みが変わり、記録の確定前は医事職員に見えない | 採らない |

B の利点（目安と受付の患者の一致を DB で守る）は、A では処方・検査の指示と同じく、作るときに受付を `IEncounterProgress.LockAsync` で読んで患者を照らし、目安の行に受付の患者と診療日を写して、版の行から複合の外部キーで縛る（5.2）ことで代える。受付の患者は変わらない（`reception.encounter` は追記だけ）ので、写した値が後で食い違うことはない。

### 3.2 下書きを置くか（ADR-0051 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 下書きを置かない。保存した値がそのまま確定した版になる（版は追記だけ）。変える・取り除くは新しい版を足す | 目安は日付・期間・メモの小さな値で、医師が保存した時点で医事職員が予約に使える。保存したのに確定していないために会計で見えない、という間の状態ができない。記録の確定を止める下書き（`IEncounterOpenOrderDrafts`）が増えない。版は追記だけで、誰が・いつ・何に変えたかが残る（予診（ADR-0043）と同じ「下書きなし、変えるときは版」の形） | 採る |
| B. 処方・検査の指示と同じく、下書き・確定・破棄を置く | 体験の設計の「X.確定の帯」に目安の下書きの件数を並べる形（同 277行・K-06）に合う。しかし下書きのまま診察が終わると、医事職員の画面に目安が出ず、予約の取り漏れの一覧にも載らない（目安がない患者になる）。下書きの表・破棄・確定の口・記録の確定との連動が増える | 採らない |

体験の設計との関係：X.確定の帯（同 277行）と K-06 は、目安にも下書きがある前提で書かれている。A では目安は面の中で保存した時点で確定し、確定の帯には「次回の目安：保存済み（4週後 2027-01-28）」のように今の値を出す（下書きの件数には数えない）。画面の節（14節）で ux-designer が体験の設計の該当行を合わせて直す。K-06 の操作の数は減る側に変わる。

### 3.3 「目安はあるが予約がない」の判定（ADR-0051 の決定2）

規則そのものは 6.7。比べた点：

| 論点 | 選んだもの | 採らなかったもの（理由） |
| --- | --- | --- |
| どの目安を基にするか | 患者ごとに、取り消していない受付の目安のうち、受付の診療日が最も新しいもの。その目安が「取り除き（`withdrawn`）」なら、その患者には基にする目安がない。「取り除き（`mixup`：取り違え）」の目安は、なかったものとして飛ばす | 目安ごとに判定する（`accounting.md` の前提3。目安は受付ごとに1つで、予約と1対1に結び付けない）。最も新しい「目安のある」受付だけを見て取り除きを区別しない（医師が「次回の目安を出さない」と決めた後も古い目安で載り続ける、または取り違えを取り除くと本来の目安まで消える） |
| 「後の予約」をどう決めるか | 予約の日が、基にする目安の受付の診療日**より後**の予約。予約を取った日時・予約の結び付けは見ない | 予約と目安の結び付け（3.5 の B）で決める（結び付けずに電話で取った予約・前から入っていた予約を「予約がない」と誤る）。予約を取った日時で決める（目安の前に取ってあった先の予約が数えられない） |
| 数える予約 | 状態が予約済み・来院・受診済み・来院せず（取り消し以外）。予約の種類は問わない | 来院せずを数えない（REQ-512 の4と逆。来院せずは M5 の C1 で拾う）。種類で絞る（15節の2） |
| 目安の後に予約のない受診がある | 判定には使わない（予約がなければ載る）。一覧に「目安の後の受診」の日を出す | 受診があれば外す（別の用件の受診で、予定していた定期受診の取り漏れが消える。HZ-216 の型。継続管理メモ 6.2 と同じ漏れを本体の一覧にも持ち込む） |

REQ-512 の4 の文言（「目安を記録した受付の後に、取り消していない予約…が1つもない」）をこの表で読み替えた点は2つ：「受付の後」を予約の日と受付の診療日の比べで読む（同じ日の予約は「後」にしない。同じ日の栄養指導の予約を次回の予約と数えないため）、「目安を記録した受付」を患者ごとに最も新しい1つにする（古い受付の目安は、新しい受付の目安で置き換わったとみなす）。どちらも漏れの側（載る側）か、医師が後で決めた目安を優先する側に倒した。

### 3.4 会計待ちの表示と一覧の読みの口（ADR-0051 の決定3）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 会計待ちの表示は受付一覧（Reception）に、Orders が実装する既存の `IEncounterOrderStateSource` で目安の要約を足す。「目安はあるが予約がない」の一覧の API は Orders に置き、予約と受付の事実を Reception の新しい公開の読み `INextVisitFacts` で読む | 依存の向き（Reception ← Orders）のとおり。会計待ちの行は今の受付一覧にそのまま出る（体験の設計 F-医事-7 の「R1 の選んだ行の帯」）。一覧は管理栄養士の一覧（ADR-0042 の決定3）と同じ形 | 採る |
| B. 一覧の API を Reception に置き、目安を Reception が定める新しい口（Orders が実装）で読む | 「予約がない」は予約の側の事実で Reception に近い。しかし目安の選び方（3.3 の1行目）が Orders の表の上の規則で、口の中に判定の半分が入る。Reception に Orders が実装する口と起動の確かめが1つ増える | 採らない |
| C. 画面が受付一覧・予約・目安の API を別々に読んで並べ、判定する | 判定の規則が画面に入り、M5-07 と照らす1か所がなくなる | 採らない |

判定の役割の分け方：**予約の状態の意味**（どの状態を「取り消していない予約」と数えるか、取り消した予約の最新はどれか）は予約を持つ Reception が `INextVisitFacts` の中で決め、**どの目安を基にするか**は目安を持つ Orders が決める。一覧は Orders がこの2つを組み合わせる。規則は 6.7 の1か所に書き、試験（12.1 の NV-6〜NV-12）は一覧の API を通して確かめる。

### 3.5 目安から予約を取るときの照合（ADR-0051 の決定4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 予約の作成（`POST /api/appointments`）に任意の `sourceEncounterId`（目安を記録した受付）を足し、Reception が自分の表の受付の患者と本文の `patientId` を照らす。違えば 409、何も書かず拒否の記録を残す。予約に結び付けは保存しない | 共通の【患者の照合】を、予約を作るモジュールの中で、口を足さずに満たす（受付は Reception の表）。判定（6.7）は日付で行うので、結び付けがなくても一覧の意味は変わらない | 採る |
| B. 予約に `source_encounter_id` を保存し、`(tenant_id, source_encounter_id, patient_id) → reception.encounter (tenant_id, id, patient_id)` の複合の外部キーで患者の一致を DB で守る | DB でも守れ、FHIR の `Appointment.basedOn` の材料になる。しかし判定に使わない結び付けが「どの目安の予約か」の2つ目の記録になり、日付の判定と食い違いうる（予約メモ 3.3 の B を採らなかった理由と同じ）。受付 → 予約（`appointment_id`）と予約 → 受付の外部キーが向き合い、書き出しの取り込みの順に輪の確かめが要る（処方の写した元と同じ扱い。`tenant-export.md` 15節）。`accounting.md` の前提3は1対1に結び付けなくてよいとしている | 採らない（見直す条件：「どの目安から取った予約か」を読む要りようが出たとき。ADR-0051） |
| C. 照合しない（画面が目安の患者で予約の画面を開くだけ） | 画面に残った別の患者で予約する誤りをサーバーで止められない（共通の受入条件に反する） | 採らない |

A で別の患者で予約しようとした誤りは、目安の患者の側では「予約がない」のまま残る（一覧に載る＝拾う側）。別の患者に予約ができてしまう害は、A の 409 で止める。

### 3.6 日数の設定と一覧の出し方（ADR-0051 の決定2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 一覧には、目安はあるが予約がない患者を**日数によらず全員**返す。設定 `orders.next_visit_guide.overdue_after_days`（値があれば、目安の日からその日数以上過ぎた行に `overdue = true`）で「過ぎた」の印を付け、画面は印のある行を先に、別のまとまりで出す。設定がなければ印は付けない（既定は使わない） | 何も隠さない（HZ-202。漏れの側に倒す）。検査結果の確認の `orders.lab_review.highlight_after_days`（`lab-results-review.md` 7節）と同じ形で、OQ-05 の(1)の「既定は目立たせない」に合う | 採る |
| B. 設定の日数を過ぎた患者だけを一覧に載せる。設定がなければ一覧は空 | 既定のまま使うと、誰も一覧に載らず、取り漏れに気づけない。条件の表示で「使っていない」と出しても、一覧の役割（会計の後の取り漏れに気づく）を既定で果たさない | 採らない |

REQ-605 の5 の「何日過ぎたら載せるかは医療機関が設定する」は、A の「過ぎた」のまとまりに載せる日数として満たす（印のない行も同じ一覧の別のまとまりに出る）。区分2 の解釈で、`open-questions.md` OQ-05 の (1) の仮置き（設定できる形だけ作り、既定は使わない）に従う。

## 4. モジュールと責任

### 4.1 Orders の責任（足すもの）

- 目安：受付ごとに1つの目安の同一性と、追記だけの版（記録・変更・取り除き）。目安の日の計算（期間 → 日付）。
- 「次回の検査あり」の数（その受付で確定して取消していない、`timing = next_visit` の検査の指示の数）。
- 「目安はあるが予約がない」の一覧（6.8）：基にする目安の選び方（6.7 の1）と、Reception の事実との組み合わせ。
- 設定の定義 `orders.next_visit_guide.overdue_after_days`（ADR-0014。区分 `ClinicalRule`、整数 1〜365、既定は値なし。設定の画面に出す例は V-03 の14日。【推測】、「医師の確認前」）。

### 4.2 Reception の責任（足すもの）

- 予約の作成で `sourceEncounterId` を受けて照らす（6.6）。
- `INextVisitFacts`（新。Reception が定め、Reception が実装する公開の読み）：患者と基準の日の組の集まりを受け、患者ごとに「基準の日より後の、取り消していない予約の数と最も早い日」「基準の日より後の、取り消した予約のうち最後に取り消したもの（予約の日・取り消した日時・理由の種類）」「基準の日より後の、取り消していない受付の最新の診療日」を返す。1回の照会で、患者ごとに往復しない。どの状態を「取り消していない」と数えるかはここだけで決める（6.7 の2）。
- 受付一覧・受付の読みに `nextAppointment`（その受付の診療日より後の、取り消していない予約で最も早いもの）を足す（6.5。Reception の中の照会）。

### 4.3 口の一覧

| 口 | 定める | 実装する | 変えること | 登録がないとき |
| --- | --- | --- | --- | --- |
| `IEncounterOrderStateSource`（既存） | Reception | Orders | 結果の `EncounterOrderState` に `NextVisitGuide?`（今の版が「記録」の目安の要約：目安の ID・版の番号・`Basis`・`IntervalCount`・`TargetDate`・`HasMemo`）と `NextVisitLabCount`（int）を足す。取消した受付には呼ぶ側が使わない（5.4 の不変条件で、取消した受付に「記録」の目安はない） | 起動を止める（今のまま） |
| `IEncounterRecordPresence`（既存） | Reception | Orders | 今の版が「記録」の目安があれば真（受付の取消を 409 `encounter-has-records` で拒む）。取り除いた目安は数えない | 起動を止める（今のまま） |
| `INextVisitFacts`（新） | Reception | Reception | 4.2 のとおり | ― |
| `IEncounterProgress.LockAsync`・`IEncounterDirectory.GetAsync`（既存） | Reception | Reception | 変えない。目安の記録・取り除きが受付をロックし、患者・診療日・状態を読む | ― |
| `IPatientDirectory.GetBannersAsync`（既存） | Patients | Patients | 変えない。一覧の行の識別情報 | ― |
| 設定の読み（ADR-0014。値は Tenancy の保存先） | Orders（定義） | Tenancy（保存） | 変えない。定義を Orders が宣言し、読み方は今の設定の読み（CareSupport の `CareSettings` の、値・使わない・読めないを分ける形）に合わせる | 一覧は `settingState = unreadable` で返す（6.8 の4） |

- Records・Reception は Orders を参照しない（依存の向きは ADR-0036 のまま）。`INextVisitFacts` は Reception の中の型で、Orders が参照する。
- `IEncounterOpenOrderDrafts`（記録の確定を止める下書き）は変えない（目安に下書きはない。3.2）。

### 4.4 持たないもの（REQ-512 の1、10節）

- 目安の既定値・候補（「糖尿病なら4週」など）、病名・処方日数・検査の結果から目安を決める・勧める処理。画面も既定の値を入れない（14節）。処方の日数との食い違いの警告も持たない（診療の判断に当たるため。15節の5）。
- 予約の日の自動の決定。目安の日は予約の画面の候補の初めの日として出すだけで、医事職員が日と時刻を選ぶ。
- 目安に担当医・予約の種類を持たない（REQ-512 の要求文の「担当医、次回の検査・栄養指導など」は、メモと「次回の検査あり」で受ける。13節）。

## 5. データモデル

### 5.1 表の一覧と権限

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `orders.next_visit_guide` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.next_visit_guide_version` | 確定版・保存期間あり | SELECT、INSERT |

- 性格 `finalized` の表を2つ足すので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。追記だけの表として `OrdersModule.AppendOnlyTables` に足し、医療機関で分ける表（`IsolatedTables`）に足す。
- 「今の版」は版の番号の最大の行で決める（列に持たない。検査の指示の「今の確定版」と同じ考え）。
- `reception` の表は変えない（3.5 の A。予約に列を足さない）。

### 5.2 列と制約

`orders.next_visit_guide`（目安の同一性。受付ごとに1行、変えない）

| 列 | 型 | 制約 | アプリの型 |
| --- | --- | --- | --- |
| `id` | `uuid` | 主キー | `NextVisitGuideId`（`IGuidIdentifier`） |
| `tenant_id` | `uuid` | 非NULL | `TenantId` |
| `encounter_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, encounter_id)`（受付ごとに1つ。`accounting.md` の前提3） | `EncounterId`（`LockAsync` で実在と状態を確かめる） |
| `patient_id` | `uuid` | 非NULL | `PatientId`（受付の患者を写す） |
| `service_date` | `date` | 非NULL | 受付の診療日を写す（目安の日の基準） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` | |
| `created_by` | `uuid` | 非NULL | `StaffId` |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, id, patient_id, service_date)`（版から患者と基準の日を縛る参照先）。
- 索引：`(tenant_id, patient_id, service_date)`（一覧で患者ごとの最新を引く）。

`orders.next_visit_guide_version`（目安の版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `guide_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL |
| `base_date` | `date` | 非NULL。`FOREIGN KEY (tenant_id, guide_id, patient_id, base_date) REFERENCES orders.next_visit_guide (tenant_id, id, patient_id, service_date)`（版の患者と基準の日が目安の行と同じ） |
| `version_number` | `integer` | 非NULL、`CHECK (version_number >= 1)`、`UNIQUE (tenant_id, guide_id, version_number)`（同時の書き込みはここで1つだけ通る） |
| `previous_version_number` | `integer` | 下の CHECK |
| `previous_kind` | `text` | `FOREIGN KEY (tenant_id, guide_id, previous_version_number, previous_kind) REFERENCES orders.next_visit_guide_version (tenant_id, guide_id, version_number, kind)`（参照先に `UNIQUE (tenant_id, guide_id, version_number, kind)`） |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('set','removed'))`（記録・取り除き） |
| `basis` | `text` | `CHECK (basis IN ('date','weeks','months'))` |
| `interval_count` | `smallint` | 期間の数（週・月） |
| `target_date` | `date` | 目安の日（期間のときもサーバーが計算して入れる） |
| `memo` | `text` | `CHECK (memo IS NULL OR char_length(memo) BETWEEN 1 AND 500)` |
| `removal_cause` | `text` | `CHECK (removal_cause IN ('mixup','withdrawn'))`（取り違え・医師が目安を出さないことにした） |
| `removal_reason` | `text` | `CHECK (removal_reason IS NULL OR char_length(removal_reason) BETWEEN 1 AND 200)`、`CHECK (removal_reason IS NULL OR kind = 'removed')` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, recorded_by, request_id)`（二重送信の鍵） |
| `recorded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `recorded_by` | `uuid` | 非NULL（`StaffId`。医師） |

行の CHECK（NULL になれる列で結果が NULL にならない形。予約メモ 5.2 の注と同じ書き方）：

```sql
-- 版のつながり。1件目は「記録」だけ
CHECK ((version_number = 1 AND previous_version_number IS NULL AND previous_kind IS NULL AND kind = 'set')
    OR (version_number > 1 AND previous_version_number IS NOT NULL AND previous_kind IS NOT NULL
        AND previous_version_number = version_number - 1)),
-- 取り除きの後に取り除きを重ねない
CHECK (kind = 'set' OR previous_kind = 'set'),
-- 中身
CHECK (
  (kind = 'set' AND removal_cause IS NULL AND basis IS NOT NULL AND target_date IS NOT NULL
    AND target_date > base_date AND target_date <= base_date + 731
    AND ((basis = 'date' AND interval_count IS NULL)
      OR (basis = 'weeks' AND interval_count IS NOT NULL AND interval_count BETWEEN 1 AND 104
          AND target_date = base_date + 7 * interval_count)
      OR (basis = 'months' AND interval_count IS NOT NULL AND interval_count BETWEEN 1 AND 24
          AND target_date = (base_date + make_interval(months => interval_count))::date)))
  OR (kind = 'removed' AND removal_cause IS NOT NULL
    AND basis IS NULL AND interval_count IS NULL AND target_date IS NULL AND memo IS NULL))
```

- 確かめ（2026-12-15、開発DB の PostgreSQL 17.12 の一時表）：上の CHECK と2本の外部キーを当て、`weeks` 4（1/31 → 2/28）、`months` 1（1/31 → 2/28）、取り除き、取り除きの後の記録（`date`）の4行が通り、次の15行が拒まれた：`weeks` で数が NULL、`weeks`・`months` で目安の日が計算と違う、`date` で数がある、目安の日が基準の日と同じ、`basis` が NULL の記録、2件目以降でつながりが NULL、1件目が取り除き、取り除きの後の取り除き、理由の種類のない取り除き、前の版の種類を偽った行（外部キー）、別の患者・別の基準の日の行（外部キー）、基準の日から731日を超える行、同じ番号の版（一意）。月の足し算は PostgreSQL では月末に丸め（`2027-01-31 + 1か月 = 2027-02-28`、`2028-01-31 + 1か月 = 2028-02-29`）、`date + interval` は `timestamp` になるので `::date` で戻す（同じ開発DB で確かめた）。アプリは .NET の `DateOnly.AddMonths`（月末に丸める）で計算し、DB の CHECK と同じ値になることを試験（NV-3）で確かめる。
- 期間の上限（104週・24か月・731日）は入力の誤り（桁の打ち間違い）を止めるためのもので、診療ルールではない。【推測】：糖尿病の定期受診は 4週〜3か月、長くても年1回の検査で、2年を超える目安は誤りとみなせる。
- 目安の日を `target_date` に持ち、期間も残す（画面が「4週後（1/28）」と出すため、FHIR で期間を表す形を選べるようにするため。11節）。
- `memo` は患者に関わる文なので、ログ・監査ログ・例外の文言に出さない（8.3）。

### 5.3 不変条件（DB とアプリで守ること）

1. 目安の患者・基準の日は、受付の患者・診療日と同じ（作るときに `LockAsync` で読んだ受付から写す。版は外部キーで目安の行と同じ）。
2. 取り消した受付に、今の版が「記録」の目安はない。受付の取消は `IEncounterRecordPresence` で拒まれ（6.4）、目安の記録は取り消した受付に 409 を返す（6.2）。どちらも受付の行のロックの下で確かめるので、同時に走っても破れない。書き出しの取り込みでも確かめる（5.5）。
3. 版は追記だけで、番号は1から欠けずに続き、取り除きは「記録」の直後にだけ来る（CHECK と外部キー）。
4. 目安の日は、期間の目安では基準の日と期間から決まる（CHECK）。

### 5.4 Reception の予約の表

変えない（3.5 の A）。`INextVisitFacts` は既存の `reception.appointment`・`appointment_state`・`appointment_event`・`encounter`・`encounter_state` を読む。索引は既存の `(tenant_id, patient_id, service_date)`（受付）で足りるかを実装で確かめ、予約の側に患者ごとの索引がなければ `reception.appointment (tenant_id, patient_id)` を足す。

### 5.5 書き出し・取り込み（`tenant-export.md` に実装の PR で足す）

- 範囲に入れる：`orders.next_visit_guide`・`next_visit_guide_version`。書き出しの形の版を1つ上げる。
- 取り込みで確かめること：目安の受付が実在し、患者と診療日が目安の行と同じ（`IEncounterDirectory` のまとめて読む口）。今の版が「記録」の目安の受付が取り消されていない（5.3 の2）。反するファイルは取り込み全体を拒む（`orders.next_visit_guide_encounter_mismatch`・`orders.next_visit_guide_on_cancelled_encounter`）。版の番号・つながりは DB の CHECK と外部キーでも止まる。
- 入れる順：目安 → 版（番号の順）。受付は Reception の取り込みで先に入っている。

## 6. 手順

### 6.1 照合（どの操作にも共通。共通の【患者の照合】）

- 目安の口は受付をパスに持ち、受付の患者を正とする。本文の `patientId` と違えば 409 `next-visit-guide-context-mismatch`。何も書かず、拒否の記録を残す（取り違えの未遂）。読み（7.1 の1つ目）も同じ照らしをする（メモを返すため）。
- 予約の作成で `sourceEncounterId` を送ったときは、その受付の患者と本文の `patientId` を照らす（6.6）。

### 6.2 目安の記録・変更（`PUT /api/encounters/{encounterId}/next-visit-guide`）

本文：`requestId`、`patientId`、`expectedVersionNumber`（目安がまだなければ `null`）、`basis`（`date`・`weeks`・`months`）、`targetDate`（`date` のときだけ。`YYYY-MM-DD`、Asia/Tokyo の日付）、`intervalCount`（`weeks`・`months` のときだけ）、`memo?`。

1. 権限 `order.confirm`（医師だけ）。入力の形（400 `next-visit-guide-invalid`：`basis` と `targetDate`・`intervalCount` の組が合わない、範囲の外、メモの長さ・制御文字（改行・タブを除く））。
2. `LockAsync(受付)`。見えなければ 404。照合（6.1）。
3. 冪等キー：同じ職員・同じ `requestId` の版があれば、その版の目安の受付・患者・中身（`basis`・`targetDate`・`intervalCount`・`memo`）を今回と比べ、同じなら 200 でその版を返し（今の版の番号も添える）、違えば 409 `request-id-reused`（何も書かない。前の中身は返さない）。
4. 受付が取消なら 409 `encounter-cancelled`。ほかの状態（受付済み〜会計待ち）は問わない（下書きがないので、診察終了・会計待ちの後でも医師が変えられる。3.2）。
5. `expectedVersionNumber` が今の版の番号（なければ `null`）と違えば 409 `next-visit-guide-changed`（今の版の番号と中身を返す。照合の後なので同じ患者の中身）。
6. 目安の日を決める：`date` は本文の日、`weeks` は基準の日＋7×数、`months` は基準の日の月を足した日（月末に丸める）。基準の日は受付の診療日。目安の日が基準の日より後でなければ 400 `next-visit-guide-not-after-visit`。
7. 今の版が「記録」で中身が同じなら、何も書かず 200（変化なし。`changed = false`）。
8. 目安がなければ目安の行を足す（受付の患者・診療日を写す）。版を `今の番号 + 1`、`kind = 'set'` で足す。版の番号の一意に当たったら（同時の保存）409 `next-visit-guide-changed`。
9. 監査 `next_visit_guide.recorded`（患者ID、対象は版）。応答 200：目安の ID、版（番号・中身・目安の日・記録した職員と時刻）、`changed`。

### 6.3 取り除き（`POST /api/encounters/{encounterId}/next-visit-guide/remove`）

本文：`requestId`、`patientId`、`expectedVersionNumber`、`cause`（`mixup`・`withdrawn`）、`reason?`。

1〜3. 6.2 の1〜3 と同じ（権限、受付のロック、照合、冪等キー（比べる中身は `cause`・`reason`））。
4. 6.2 の5 と同じ番号の比べ。
5. 今の版が「記録」でなければ 409 `next-visit-guide-not-set`（取消の受付は 5.3 の2 により「記録」の目安を持たないので、ここで 409 になる）。
6. 版を `kind = 'removed'` で足す（番号の一意に当たったら 409 `next-visit-guide-changed`）。監査 `next_visit_guide.removed`（患者ID、対象は版）。

- `mixup`：別の患者・別の受付に入れた目安を取り除く。判定（6.7）では、その目安はなかったものとして扱う（前の受付の目安が基にする目安に戻る）。
- `withdrawn`：医師がこの受付で次回の目安を出さないことにした。判定では、この受付の時点で「目安なし」とし、前の受付の目安にも戻らない。
- 取り除いた後に、同じ受付でもう一度記録できる（新しい版）。

### 6.4 受付の取消との関係

- 今の版が「記録」の目安がある受付の取消は、409 `encounter-has-records`（処方・検査の指示と同じ。`IEncounterRecordPresence`）。受付の取り違えで受付を取り消すときは、医師が先に目安を `mixup` で取り除く。
- 記録の確定・会計連携の送信は、目安に関わらない（目安は会計連携で送らない）。

### 6.5 会計待ちの受付の表示（受付一覧・受付の読み）

`GET /api/encounters`・`GET /api/encounters/{encounterId}` の行に足す（どちらも権限は今のまま `appointment.manage.view`）：

- `nextVisitGuide`：`IEncounterOrderStateSource` の `NextVisitGuide`（目安の ID、版の番号、`basis`、`intervalCount`、`targetDate`、`hasMemo`）。なければ `null`。メモの中身は返さない（予約の一覧の「メモの有無」と同じ。中身は 7.1 の目安の読みで、患者の照らしつきで読む）。取消した受付は `null`。
- `nextVisitLabCount`：その受付で確定して取消していない、`timing = next_visit` の検査の指示の数（「次回の検査あり」）。検査の名前は返さない（検査の指示メモ 6.6 と同じ。受付一覧は医事職員も見る）。取消した受付は 0。
- `nextAppointment`：その受付の患者の、受付の診療日より後の、取り消していない予約（予約済み・来院・受診済み・来院せず）のうち、予約の日・時刻が最も早いもの（予約 ID・日・時刻・種類・状態）。なければ `null`。取消した受付は `null`。Reception の中で1回の照会で決める。

画面は、会計待ちの行で `nextVisitGuide` があり `nextAppointment` が `null` のときに「目安あり・予約なし」と分かるように出す（14節）。この表示は受付ごとの目安と受付の診療日で決めるので、6.7 の一覧（患者ごとに最も新しい目安で決める）と、患者の最も新しい受付では同じ答えになる。

### 6.6 目安から予約を取る（`POST /api/appointments` に足すもの）

本文に任意の `sourceEncounterId` を足す。送られたときだけ、予約メモ 7.1 の確かめの順の「入力の形（400）」の後、管理栄養士の種類による 403 の後、冪等キーの照らしの前に、次を確かめる：

1. 受付が見えなければ 404 `source-encounter-not-found`（別の医療機関の受付も同じ本文。予約から受付を作るときの `appointment-not-found`（404）と同じ扱い）。
2. 受付の患者が本文の `patientId` と違えば 409 `appointment-source-patient-mismatch`。何も書かず、拒否の記録を残す。本文に受付・目安の中身・患者を入れない。
3. 受付が取消なら 409 `source-encounter-cancelled`。
4. 予約の日が受付の診療日より後でなければ 422 `appointment-not-after-source-encounter`（目安から取ったのに、6.7 で「後の予約」に数えられない予約を作らせない）。

- `sourceEncounterId` は保存しないので、冪等キーの「中身が同じか」の比べ（予約メモ 7.1）には入らない（比べる1回目の値がない）。その代わり、1〜4 は冪等キーの照らしより前に置き、送り直しでも今回の本文で確かめる（別の患者の受付を添えた送り直しは、200 でなく 2 の 409 になる）。
- 目安が受付にあるか・目安の日と予約の日が近いかは確かめない（Reception は目安を読まない。目安の日は候補で、医事職員が患者の都合で日を選ぶ。4.4）。
- 予約の種類は問わない（栄養指導だけの予約も取れる）。
- 監査は今の `reception.appointment_created` のまま（目安の受付は残らない。残りの危険ではない：判定は日付で行い、結び付けを使わないため）。

### 6.7 「目安はあるが予約がない」の判定の規則（ADR-0051 の決定2。リスクAの約束）

入力：今日（Asia/Tokyo の日付。サーバーの時計から1か所で決め、一覧の応答に `serverToday` で返す）、医療機関。患者ごとに次の順で決める。

1. **基にする目安**（Orders）：その患者の目安のうち、今の版が取り除き（`mixup`）のものを除き、受付の診療日が最も新しいもの（同じ日に2つあれば、今の版を記録した時刻が新しいもの）。その今の版が「記録」なら基にする目安とし、取り除き（`withdrawn`）なら**その患者には基にする目安がない**（載らない）。目安が1つもなければ載らない。取り消した受付の目安は 5.3 の2 により「記録」で残らないので、ここで受付の状態を読まない。
2. **後の予約の事実**（Reception、`INextVisitFacts`）：基準の日＝基にする目安の受付の診療日。予約の日が基準の日**より後**の、その患者の予約を見る（予約の種類を問わない）。
   - 状態が予約済み・来院・受診済み・来院せず（取り消し以外）の予約が1つでもあれば、**載らない**（予約あり）。
   - なければ、取り消した予約が1つ以上あれば、**載る・区分 `cancelled`**（予約を取り消した。最後に取り消した予約の、予約の日・取り消した日時・理由の種類を添える）。
   - どちらもなければ、**載る・区分 `not_booked`**（予約を取らなかった）。
3. **目安の日と「過ぎた」**：`daysPastTarget` ＝ 今日 − 目安の日（負もありうる）。設定 `orders.next_visit_guide.overdue_after_days` に値があり、`daysPastTarget` がその値**以上**なら `overdue = true`、それ以外は `false`。設定がなければ常に `false`。
4. **添える事実**（判定には使わない）：基準の日より後の、取り消していない受付の最新の診療日（`latestVisitAfterGuide`。予約なしで来た受診）。基にする目安の受付の「次回の検査あり」の数。

規則の帰結（試験 NV-6〜NV-12 で一つずつ確かめる）：

| 場合 | 結果 |
| --- | --- |
| 会計で予約を取らずに帰った | 載る・`not_booked` |
| 予約を取り、後で取り消し、取り直していない | 載る・`cancelled`（取り消した日・理由の種類） |
| 取り消した後に取り直した | 載らない |
| 予約日に来なかった（来院せず）だけ | 載らない（M5 の C1 で拾う。REQ-512 の4） |
| 予約は受付の取消で予約済みに戻った（予約メモ 6.4） | 載らない（予約が残っている） |
| 目安の受付と同じ日の予約（同じ日の栄養指導など）しかない | 載る（同じ日は「後」でない） |
| 目安の前から入っていた、目安の受付の日より後の予約がある | 載らない |
| 目安の後に予約なしで受診し、その受診で目安がない | 載る（`latestVisitAfterGuide` を添える） |
| 目安の後の受診で新しい目安を記録した | 新しい目安で判定する |
| 新しい受付の目安を `withdrawn` で取り除いた | 載らない（前の目安に戻らない） |
| 新しい受付の目安を `mixup` で取り除いた | 前の受付の目安で判定する |

### 6.8 一覧（`GET /api/next-visit-guides/unbooked`）

1. 権限 `appointment.manage.view`（医師・看護師・医事職員）。管理栄養士は 403。
2. Orders が 6.7 の1 を1回の照会で決め、基にする目安の患者と基準の日の組を `INextVisitFacts` に渡す（1回）。載る患者の識別情報を `GetBannersAsync` で読む（1回）。患者ごとに往復しない。
3. 行の並び：`overdue = true` の行を先に、その中と残りは目安の日の古い順、同じ日は患者番号の順。件数は `total`・`overdueCount` で返す。行数の上限は置かない（15節の6）。
4. 設定が読めないときは、行を返し（判定は 1・2 だけで決まる）、`condition.settingState = "unreadable"`、すべての行を `overdue = false` にする（読めない設定を「使っていない」と同じに見せない。継続管理メモ 7.1 と同じ考え）。
5. 監査 `next_visit_guide.unbooked_list_viewed`（患者IDなし）。識別情報を `OpenAsync` を呼ばずに返す一覧として `patients.md` 5節の表に行を足した（この PR）。

## 7. API

すべて同じオリジンの `/api`。problem+json の形、`requestId` の冪等、拒否の記録は処方メモと同じ。日付は Asia/Tokyo の `YYYY-MM-DD`。

### 7.1 Orders

| メソッドとパス | 権限 | 内容 |
| --- | --- | --- |
| `GET /api/encounters/{encounterId}/next-visit-guide?patientId=` | `appointment.manage.view` | その受付の目安。`patientId` は必須（ない・形が不正なら 400）で、受付の患者と違えば 409 `next-visit-guide-context-mismatch`（中身を返さない）。応答：`encounterId`、`baseDate`、`guide`（なければ `null`：目安の ID、今の版の番号・`kind`・`basis`・`intervalCount`・`targetDate`・`memo`・`recordedBy`（職員 ID・表示名）・`recordedAt`、取り除きなら `removalCause`・`removalReason`）、`versions`（版の一覧。同じ項目を番号の順に）、`nextVisitLabCount`。監査 `next_visit_guide.viewed`（患者ID。メモを返すため） |
| `PUT /api/encounters/{encounterId}/next-visit-guide` | `order.confirm` | 6.2 |
| `POST /api/encounters/{encounterId}/next-visit-guide/remove` | `order.confirm` | 6.3 |
| `GET /api/next-visit-guides/unbooked` | `appointment.manage.view` | 6.8。応答：`serverToday`、`condition`（`overdueAfterDays`：値か `null`、`settingState`：`set`・`unset`・`unreadable`、`rules`：判定の文の符号の並び `["latest_guide_per_patient","appointment_after_guide_visit_date","noshow_counts_as_booked","any_appointment_kind"]`。画面はこの符号を文にして条件を見せる（REQ-605 の5））、`total`、`overdueCount`、`rows`（患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無、`encounterId`・`baseDate`・`targetDate`・`basis`・`intervalCount`・`hasMemo`、`daysPastTarget`、`overdue`、`category`（`not_booked`・`cancelled`）、`latestCancellation`（`appointmentId`・`appointmentDate`・`cancelledAt`・`cancelReasonKind`。`cancelled` のときだけ）、`latestVisitAfterGuide`、`nextVisitLabCount`）。住所・電話番号・メモ・取り消しの理由の文は返さない（電話番号は患者を開いて見る） |

### 7.2 Reception（既存の API に足すもの）

- `GET /api/encounters`・`GET /api/encounters/{encounterId}`：行に `nextVisitGuide`・`nextVisitLabCount`・`nextAppointment`（6.5）。
- `POST /api/appointments`：本文に `sourceEncounterId?`。符号 `source-encounter-not-found`（404）、`appointment-source-patient-mismatch`・`source-encounter-cancelled`（409）、`appointment-not-after-source-encounter`（422）を足す（6.6）。

### 7.3 失敗の応答（足す符号）

`next-visit-guide-invalid`（400）、`next-visit-guide-not-after-visit`（400）、`next-visit-guide-context-mismatch`（409）、`next-visit-guide-changed`（409）、`next-visit-guide-not-set`（409）、`request-id-reused`（409。既存の符号）、`encounter-cancelled`（409。既存）、6.6 の4つ。

## 8. 権限・監査・ログ

### 8.1 権限（REQ-701 の表・`PermissionTable` は変えない）

| 操作 | 使う操作の識別子 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 理由 |
| --- | --- | --- | --- | --- | --- | --- |
| 目安の記録・変更・取り除き | `order.confirm` | ○ | × | × | × | 目安は医師の指示（REQ-512 の1 の「値は医師が決める」）。REQ-701 の「病名・処方・検査・処置の指示の確定」の行を当てる |
| 目安を読む、一覧、受付一覧の目安の要約 | `appointment.manage.view` | ○ | ○ | × | ○ | 目安は予約を取るための入力。REQ-701 の「予約・受付」の行を当てる。管理栄養士は栄養指導の予約だけなので、目安（診察の予約の入力）を見ない |
| 目安から予約を取る | 予約の作成の権限のまま | ○ | ○ | 栄養指導の予約のみ | ○ | 予約メモ 7.1 |

新しい操作の識別子を足さないので、`PermissionTable` と REQ-701 の表、試験の写し（`Req701Table`）は変えない。

### 8.2 監査（`AuditAction` に足す。`audit-integrity-chain.md` 12節の一覧も直す）

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `next_visit_guide.recorded` | 必須 | 版 | 記録・変更（変化なしの 200・送り直しの 200 では足さない） |
| `next_visit_guide.removed` | 必須 | 版 | 取り除き |
| `next_visit_guide.viewed` | 必須 | 目安（なければ受付） | 目安の読み（メモを返すため） |
| `next_visit_guide.unbooked_list_viewed` | なし | なし | 一覧（予約の一覧の `reception.appointment_list_viewed` と同じ扱い） |

- 拒否（403・照合の 409）は既存の拒否の記録に残す。
- 残りの危険（予約メモ 8.1 の overdue の一覧と同じ）：一覧は日をまたいで多くの患者の識別情報を返すが、監査は件数・患者を持たない。見られるのは予約の権限を持つ職種だけで、返すのは予約を取っていない患者に限られ、予約を取れば減る。

### 8.3 ログ

メモ・取り除きの理由・取り消しの理由の文、患者の識別情報をログに出さない。警告のログには目安の ID・受付の ID・符号だけを出す。

## 9. 失敗したとき・誤って使われたときの扱い

| 起こりうること | 扱い |
| --- | --- |
| 別の患者の画面から目安を入れる・読む | 6.1 の 409。何も書かず拒否の記録（NV-4） |
| 画面に残った別の患者で、目安から予約を取る | 6.6 の 409 `appointment-source-patient-mismatch`。何も書かない（NV-13）。`sourceEncounterId` を送らない画面の道（予約の画面を直接開く）では照らせないので、画面は目安から開いたときに必ず送る（14節。画面の試験） |
| 2人の医師が同時に目安を変える | 版の番号の一意で1つだけ通り、もう一方は 409 `next-visit-guide-changed`（今の中身を返す）（NV-5） |
| 医事職員が目安を読んだ後に医師が目安を変え、古い目安の日で予約を取る | 予約は取れる（Reception は目安を読まない）。判定は日付で行うので、予約が目安の受付の日より後なら「予約あり」になり一覧に載らない。残る危険：予約の日が新しい目安の日と大きく違っても気づく仕組みがない。画面は予約を取った後に目安を読み直して並べて見せる（14節）。15節の3 |
| 予約を取り消して取り直さない | 6.7 の2 で `cancelled` として載る（NV-7） |
| 受付の取り違えで受付を取り消したい | 目安が「記録」のままなら 409 `encounter-has-records`。医師が `mixup` で取り除いてから取り消す（NV-14） |
| 設定が読めない | 一覧は返し、`settingState = unreadable`、印は付けない（NV-11） |
| `IEncounterOrderStateSource` の登録がない | 起動を止める（今のまま） |
| 本体の一覧と M5-07 の抽出が違う規則で判定する | 11節の約束（M5-07 は 6.7 の帰結の表を同じ架空の場面で試験に写す） |

危険事象（`hazards.md` の HZ-5xx に実装の PR で足す。番号は同時に進むチケットと重ならないよう実装の PR で振る）：15節の4。

## 10. 医療機器プログラムの見通し

目安の値は医師が入れ、ソフトは期間から日付を計算するだけで、日付を決めない・勧めない。一覧の判定は予約の有無と日付だけ（事務的な条件）で、病名・検査値・処方を使わない。[R-SaMD] の F-23（条件を開示し施設側で設定する）の非該当の側の形に合う。目安の既定値・推奨を足す変更は、この節を見直す（ADR-0007 の分離の対象になりうる）。

## 11. M5（M5-07）と FHIR へのつなぎ

- **判定の意味の正本はこの設計メモの 6.7** とする。M5-07 の抽出は ADR-0027 により FHIR の口からだけ読むので、同じ規則を診療支援層の中でもう一度組むことになる。M5-07 は、6.7 の帰結の表（11行）を同じ架空の場面として抽出の試験に写し、本体の一覧と同じ答えになることを確かめる（M5-07 の受入条件に入れるよう PM に申し送る。15節の7）。
- FHIR での表し方は M5-07 で決める（継続管理メモ 10節）。この設計のデータは、どの候補でも作れる：目安の ID（業務上の識別子）、受付（`encounter`）、患者、記録した医師と時刻（`requester`・`authoredOn`）、目安の日と期間（`occurrence`）、メモ（`note`）、取り除きの区別（`mixup` → `entered-in-error`、`withdrawn` → `revoked`）、版（`meta.versionId`）。
- 候補の比べの申し送り：`proposed` の Appointment で表すと、取り除き（`withdrawn`）を Appointment の `cancelled` で出すことになり、継続管理メモ 6.2 の「数える予定」の判定と予約の取り消し（HZ-202 の S10）が同じ状態で混ざる。ServiceRequest（受診の指示）か CarePlan の activity で表し、Appointment とは別の資源にする方が、本体の「予約の状態」と「目安」を混ぜない。決めるのは M5-07。
- `INextVisitFacts` と一覧は本体の画面のためのもので、FhirApi は使わない（FhirApi は資源ごとの読みで、M5-07 で目安の読みを足すときは Orders に公開の読みを足す）。

## 12. どう確かめるか

### 12.1 自動の試験（実DB。名前に `NV-xx` と受入条件を入れる）

| 番号 | 確かめること |
| --- | --- |
| NV-1 | 医師が日付・週・月の目安とメモを記録でき、版1 が残る。看護師・医事職員・管理栄養士は 403 で拒否の記録が残り、何も書かれない（REQ-512 の1、REQ-701） |
| NV-2 | 変更は版2 になり、版1 が残る。同じ中身の保存は版を増やさない（200・`changed = false`）。同じ `requestId` の送り直しは 200、中身の違う送り直しは 409 `request-id-reused`、別の受付に同じ `requestId` を送ると 409（lessons の LO-10 の形） |
| NV-3 | 期間の目安の日が `DateOnly.AddMonths` と DB の CHECK で同じになる（1/31 + 1か月 = 2/28、閏年 2/29、4週 = 28日）。目安の日が基準の日以前・上限を超える・組が合わない本文は 400。DB の CHECK が、アプリを通さない挿入でも 5.2 の拒まれる行を拒む |
| NV-4 | 【患者の照合】別の患者の `patientId` で記録・取り除き・読みを送ると 409 `next-visit-guide-context-mismatch`、何も書かれず、拒否の記録が残る（[S-154] の型） |
| NV-5 | 同じ `expectedVersionNumber` での同時の保存は1つだけ通り、もう一方は 409 `next-visit-guide-changed` |
| NV-6 | 一覧：会計で予約を取らなかった患者が `not_booked` で載る（REQ-512 の4） |
| NV-7 | 一覧：予約を取り消して取り直していない患者が `cancelled` で、取り消した日時・理由の種類つきで載る。取り直すと載らない（HZ-202） |
| NV-8 | 一覧：来院せずの予約だけがある患者は載らない。受付の取消で予約済みに戻った予約がある患者は載らない（REQ-512 の4） |
| NV-9 | 一覧：目安の受付と同じ日の予約しかない患者は載る。目安の前から入っていた後の日の予約がある患者は載らない。予約の種類によらない |
| NV-10 | 一覧：新しい受付の目安が基になる。`withdrawn` で取り除くと載らず、`mixup` で取り除くと前の目安で判定する。目安の後に予約なしで受診した患者は載り、`latestVisitAfterGuide` が出る |
| NV-11 | 一覧：設定なしで全員が `overdue = false`・`settingState = unset`。設定 14日で、目安の日から14日の行は `true`、13日の行は `false`（境界）。設定が読めないと `unreadable`・すべて `false` で行は返る（REQ-605 の5、V-03） |
| NV-12 | 一覧・受付一覧・目安の読みが、別の医療機関の目安・予約を返さない（REQ-703）。管理栄養士は一覧・目安の読みで 403 |
| NV-13 | 【患者の照合】目安の受付を添えて別の患者の予約を作ると 409 `appointment-source-patient-mismatch`、予約は作られず、拒否の記録が残る。取消の受付は 409、受付の日以前の予約は 422。送り直しの 200 の前にも照らす |
| NV-14 | 目安が「記録」の受付の取消は 409 `encounter-has-records`。`mixup` で取り除けば取り消せる。取り消した受付には目安を記録できない（409 `encounter-cancelled`） |
| NV-15 | 受付一覧の会計待ちの行に `nextVisitGuide`（メモの中身なし）・`nextVisitLabCount`（「次回の受診時」の検査の指示の数。取消した指示・当日の指示は数えない）・`nextAppointment` が出る（REQ-512 の2・3）。CASE-01-R11 |
| NV-16 | CASE-02 の始まり：D0 の受付に「4週後」の目安を記録し、目安から D+28 の予約を取ると、一覧に載らず、予約を取り消すと `cancelled` で載る（通し試験 `web/e2e/case01.e2e.ts` か受入テスト） |
| NV-17 | 書き出しと取り込みで目安と版が戻る。取消した受付に「記録」の目安があるファイル・受付と患者の違うファイルは全体を拒む |

- 変異で確かめること（実装の PR の「確かめたこと」）：6.7 の2 で来院せずを数えない・取り消しを数える、に変えると NV-7・NV-8 が落ちる。6.6 の患者の照らしを外すと NV-13 が落ちる。6.7 の1 で `withdrawn` を `mixup` と同じに扱うと NV-10 が落ちる。

### 12.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- 架空の患者で CASE-01 の場面6・11 を画面で通し、会計待ちの行に目安と「次回の検査あり」が出て、目安から予約を取ると行が「予約あり」に変わること。目安を入れ直す回数が 0 であること（体験の設計 K-09）。
- 予約を取り消して一覧に `cancelled` で出ること、取り直して消えること。
- 開発用の医療機関で設定 `orders.next_visit_guide.overdue_after_days` を入れる前と後で、一覧の印と条件の表示が変わること。

## 13. 作り直しなしに足せること・作る順

| 後のもの | 受け方 |
| --- | --- |
| 目安を複数持つ（`accounting.md` の前提3が外れたとき） | 受付ごとの一意を外し、目安に種類（診察・検査だけ・栄養指導）を足して、判定を目安ごとにする。そのときは 3.5 の B（予約に目安を結び付ける）を比べ直す |
| 「何日〜何日」の幅の目安 | 版に `target_date_to` を足す（CHECK を広げる）。判定は始まりの日で行う |
| 担当医・予約の種類の指定 | 版に列を足す。予約の画面の候補に使う |
| M5-07（抽出の条件、FHIR の読み） | 11節 |
| 時系列・前回の目安の表示（体験の設計 X.参照） | `IPatientTimelineSource` に `next-visit-guide` の項目を足す |
| 代行入力（REQ-307） | 版に指示した医師の列を足す（処方と同じ） |
| 予約が目安の日から大きく外れたときの知らせ | 15節の3 で要ると分かったら、一覧の行に予約の日と目安の日の差を足す |

作る順（1つの PR でも分けてもよい）：NV-a 表・記録・変更・取り除き・読み・受付の取消の口（NV-1〜5・14）→ NV-b 受付一覧の要約と `nextAppointment`・予約の作成の照合（NV-13・15）→ NV-c `INextVisitFacts`・一覧・設定（NV-6〜12）→ NV-d 書き出し（NV-17）→ 画面（14節）→ 通し（NV-16）。

## 14. 画面と操作の流れ

（画面設計担当 `ux-designer` が足す。診察画面の X.指示「次回の目安」の面（日付・週・月の選び方、既定を置かない、目安の日の表示、保存・変更・取り除き（理由の種類））、体験の設計の X.確定の帯・K-06 の書き直し（目安は下書きを持たない。3.2）、受付一覧の会計待ちの行の「目安あり・予約なし」「次回の検査あり」、選んだ行の帯から C の「予約」を開いて目安の日を候補にする流れ（K-09）、「目安はあるが予約がない」の一覧（区分・過ぎたの印・条件の文）。）

画面の節に必ず入れること（API はこれらを区別できる形にしてある）：

- 目安から予約の画面を開いたときは、予約の作成に必ず `sourceEncounterId` を送る。予約の画面の患者と目安の患者が同じことを、画面にも出す（開いている患者の切り替えの共通の仕組み。#224）。画面の試験に入れる。
- 一覧の `not_booked` と `cancelled` を文字で見分けられるように出す。`overdue` の印のない行も同じ一覧に出し、隠さない（3.6）。条件の文（`condition.rules`）と、設定の状態（使っていない・読めない）を一覧の上に出す。
- 目安の値は医師が選ぶ。日付・週・月のどれにも既定の値を入れない（4.4）。
- 予約を取った後、目安を読み直して、予約の日と目安の日を並べて見せる（9節の3行目）。

## 15. 未決事項

1. `accounting.md` の前提3（目安は受付ごとに1つ）の確かめ：CASE-01 の場面6・11 を当てた結果（`case-measurements.md`）で、1回の受診から目安が複数出る形が要ると分かったら、13節の1行目で作り直す。
2. 数える予約の種類：今はどの種類の予約も「後の予約」に数える（3.3）。「次回は診察」の目安の後に栄養指導だけの予約があると、診察の予約の取り漏れが一覧に載らない。目安に予約の種類を持たせるか（13節）と一緒に、架空の流れで困るかを見て決める。残る危険として 4 の危険事象に書く。
3. 古い目安の日で予約を取った・目安と大きく外れた日で予約を取ったときの知らせ（9節）：今は画面で並べて見せるだけ。架空の流れで見落としが出たら、一覧の行に差を足す。
4. 危険事象（`hazards.md` に実装の PR で HZ-5xx として足す）：「別の患者の画面で目安を入れる」→ 6.1・NV-4、「目安から別の患者で予約を取る」→ 6.6・NV-13・画面の試験、「予約を取り消して取り直していない患者が一覧から漏れる」→ 6.7 の2・NV-7（HZ-202 にも結び付ける）、「予約なしで受診した別の用件の受診で、定期の受診の取り漏れが見えなくなる」→ 3.3・NV-10（判定に使わないことで防ぐ。HZ-216 と同じ型）、「別の種類の予約で、診察の予約の取り漏れが一覧に載らない」→ 15節の2（残る危険）、「本体の一覧と M5-07 の抽出が違う規則で判定する」→ 11節（M5-07 の受入条件で守る）、「設定のない既定のままで、過ぎた患者が目立たない」→ 3.6（一覧には全員出る。強調だけがない）。
5. 処方の日数と目安の食い違い（28日分の処方で8週後の目安など）の知らせ：診療の判断に当たりうるので作らない（4.4、10節）。要るなら臨床安全の担当と ADR-0007 に照らして別に決める。
6. 一覧の行数の上限・ページ分け：診療所の規模（数百〜数千人）では1回で返せると見込む【推測】。M4 の架空のデータの規模で応答の時間を測り、要れば足す。
7. 申し送り（PM へ）：M5-07（#561）の受入条件に「6.7 の帰結の表を抽出の試験に写し、本体の一覧と同じ答えになることを確かめる」「FHIR の表し方は 11節の比べを踏まえて決める」を入れる。体験の設計の X.確定の帯（277行）・K-06（387行）の「次回の目安の下書き」は、14節を書くときに ux-designer が直す。
