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
| REQ-512 の4（目安の後に取り消していない予約（来院せずを含む）がない患者。取らなかった・取り消したを見分ける。来院せずは含めない） | 3.3（文言の読み替え4つ）、6.7 の判定の規則、6.8 の一覧、7.1 |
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
| どの目安を基にするか | 患者ごとに、取り消していない受付の目安のうち、受付の診療日が最も新しいもの。その目安が「取り除き（`withdrawn`）」なら、その患者には基にする目安がない。「取り除き（`mixup`：取り違え）」の目安は、なかったものとして飛ばす。同じ診療日に目安が2つ以上あれば、「記録」の目安を `withdrawn` より先に選び（同じ日の別の受付の `withdrawn` が「記録」を打ち消さない）、「記録」が2つ以上なら目安の日の早いものを選ぶ | 目安ごとに判定する（`accounting.md` の前提3。目安は受付ごとに1つで、予約と1対1に結び付けない）。最も新しい「目安のある」受付だけを見て取り除きを区別しない（医師が「次回の目安を出さない」と決めた後も古い目安で載り続ける、または取り違えを取り除くと本来の目安まで消える） |
| 「後の予約」をどう決めるか | 予約の日が、基にする目安の受付の診療日**より後**の予約。予約を取った日時・予約の結び付けは見ない | 予約と目安の結び付け（3.5 の B）で決める（結び付けずに電話で取った予約・前から入っていた予約を「予約がない」と誤る）。予約を取った日時で決める（目安の前に取ってあった先の予約が数えられない） |
| 数える予約 | 状態が予約済み・来院せず。来院・受診済みの予約は、受診（受付）があったものとして判定に使わない（予約なしの受診と同じく `latestVisitAfterGuide` に添えるだけ）。予約の種類は問わない | 来院せずを数えない（REQ-512 の4と逆。来院せずは M5 の C1 で拾う）。来院・受診済みも数える（目安の日より前に済んだ別の用件の予約（栄養指導・採血だけの来院など）で「予約あり」になり、その後の予定の受診に予約がなくても、その患者がずっと一覧に載らない。予約なしの受診を判定に使わない次の行と同じ型の漏れを、予約を経た受診で持ち込む）。種類で絞る（15節の2） |
| 目安の後に予約のない受診がある | 判定には使わない（予約がなければ載る）。一覧に「目安の後の受診」の日を出す | 受診があれば外す（別の用件の受診で、予定していた定期受診の取り漏れが消える。HZ-216 の型。継続管理メモ 6.2 と同じ漏れを本体の一覧にも持ち込む） |

REQ-512 の4 の文言（「目安を記録した受付の後に、取り消していない予約…が1つもない」）をこの表で読み替えた点は4つ：「受付の後」を予約の日と受付の診療日の比べで読む（同じ日の予約は「後」にしない。同じ日の栄養指導の予約を次回の予約と数えないため）、「目安を記録した受付」を患者ごとに最も新しい1つにする（古い受付の目安は、新しい受付の目安で置き換わったとみなす）、「取り消していない予約」を「まだ来ていない予約（予約済み）と来院せず」と読む（来院・受診済みの予約は、その来院が受診として済んだので、次の受診の予約ではない。要求の文の「来院せずを含む」の意図（来なかった予約は C1 で拾う）は変えない）、同じ診療日の目安は「記録」を先に選ぶ。いずれも漏れの側（載る側）か、医師が後で決めた目安を優先する側に倒した。

予約どおり来て、その受診で医師が新しい目安を記録しなかった患者は、3つ目の読み替えにより `latestVisitAfterGuide` つきで載る（予約なしの受診と同じ扱い）。その受診で医師が次回を出さないと決めたなら、その受付に目安を記録して `withdrawn` で取り除くか、新しい目安を記録する（14節で、受診のたびに目安を記録する流れにする）。予約を経た受診で目安が自動で「果たされた」とみなさないのは、その受診が目安の用件（定期の診察）か別の用件か、ソフトには分からないため（HZ-216 の型）。

### 3.4 会計待ちの表示と一覧の読みの口（ADR-0051 の決定3）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 会計待ちの表示は受付一覧（Reception）に、Orders が実装する既存の `IEncounterOrderStateSource` で目安の要約を足す。「目安はあるが予約がない」の一覧の API は Orders に置き、予約と受付の事実を Reception の新しい公開の読み `INextVisitFacts` で読む | 依存の向き（Reception ← Orders）のとおり。会計待ちの行は今の受付一覧にそのまま出る（体験の設計 F-医事-7 の「R1 の選んだ行の帯」）。一覧は管理栄養士の一覧（ADR-0042 の決定3）と同じ形 | 採る |
| B. 一覧の API を Reception に置き、目安を Reception が定める新しい口（Orders が実装）で読む | 「予約がない」は予約の側の事実で Reception に近い。しかし目安の選び方（3.3 の1行目）が Orders の表の上の規則で、口の中に判定の半分が入る。Reception に Orders が実装する口と起動の確かめが1つ増える | 採らない |
| C. 画面が受付一覧・予約・目安の API を別々に読んで並べ、判定する | 判定の規則が画面に入り、M5-07 と照らす1か所がなくなる | 採らない |

判定の役割の分け方：**予約の状態の意味**（どの状態を「数える予約」とするか、取り消した予約の最新はどれか）は予約を持つ Reception が `INextVisitFacts` の中で決め、**どの目安を基にするか**は目安を持つ Orders が決める。一覧は Orders がこの2つを組み合わせる。規則は 6.7 の1か所に書き、試験（12.1 の NV-6〜NV-12・NV-18）は一覧の API を通して確かめる。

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
- 目安の読みの「前の目安」（7.1 の `priorGuide`・`laterGuideBaseDate`）：6.7 の1 の同じ実装を、この受付を除き日を限って当てる（#539 の画面の設計で足した）。
- 設定の定義 `orders.next_visit_guide.overdue_after_days`（ADR-0014。区分 `ClinicalRule`、整数 1〜365、既定は値なし。設定の画面に出す例は V-03 の14日。【推測】、「医師の確認前」）。

### 4.2 Reception の責任（足すもの）

- 予約の作成で `sourceEncounterId` を受けて照らす（6.6）。
- `INextVisitFacts`（新。Reception が定め、Reception が実装する公開の読み）：患者と基準の日の組の集まりを受け、患者ごとに「基準の日より後の、数える予約（予約済み・来院せず）の数と最も早い日」「基準の日より後の、取り消した予約のうち最後に取り消したもの（予約の日・取り消した日時・理由の種類）」「基準の日より後の、取り消していない受付の最新の診療日」を返す。1回の照会で、患者ごとに往復しない。どの状態を「数える予約」とするか（来院・受診済みは受診として受付の側で数え、予約としては数えない）はここだけで決める（6.7 の2）。
- 受付一覧・受付の読みに `nextAppointment`（その受付の診療日より後の、数える予約（予約済み・来院せず）で最も早いもの）を足す（6.5。Reception の中の照会。数える状態は `INextVisitFacts` と同じ定義を使う）。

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
5. `expectedVersionNumber` が今の版の番号（なければ `null`）と違えば 409 `next-visit-guide-changed`（今の版の番号と中身を返す。照合の後なので同じ患者の中身。メモは中身でなく `hasMemo` だけを返し、画面はメモを 7.1 の読み（閲覧の監査を残す）で読み直す）。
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
- `nextAppointment`：その受付の患者の、受付の診療日より後の、数える予約（予約済み・来院せず。6.7 の2）のうち、予約の日・時刻が最も早いもの（予約 ID・日・時刻・種類・状態）。なければ `null`。取消した受付は `null`。Reception の中で1回の照会で、行ごとにその行の受付の患者ID で引く（行と患者の組は NV-19 で確かめる）。来院・受診済みの予約は、過ぎた日の受付一覧を開いたときも「次の予約」に出さない（一覧の判定と同じく、済んだ受診を次の予約と見せない）。

画面は、会計待ちの行で `nextVisitGuide` があり `nextAppointment` が `null` のときに「目安あり・予約なし」と分かるように出す（14節）。この表示は受付ごとの目安と受付の診療日で決めるので、6.7 の一覧（患者ごとに最も新しい目安で決める）と、患者の最も新しい受付では同じ答えになる（同じ日に目安のある受付が2つあるときは、行ごとの表示は受付ごと、一覧は 6.7 の1 の選び方になる）。

`nextAppointment` が目安の日よりずっと前の別の用件の予約（栄養指導・採血だけ）でも、行は「予約あり」になる（15節の2）。画面は会計待ちの行と帯に、`nextAppointment` の日・種類を目安の日と並べて出す（14節）。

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

1. **基にする目安**（Orders）：その患者の目安のうち、今の版が取り除き（`mixup`）のものを除き、受付の診療日が最も新しい日の目安を見る。
   - その日の目安に、今の版が「記録」のものが1つでもあれば、その中から基にする目安を選ぶ（同じ日の別の受付の `withdrawn` は、「記録」の目安を打ち消さない）。「記録」が2つ以上なら、目安の日が早いもの（同じなら今の版を記録した時刻が新しいもの、それも同じなら目安の ID の順）。基準の日が同じなので予約の判定は変わらず、`targetDate`・`overdue`・行の `encounterId` だけが選び方で変わる。早い方を選ぶのは、「過ぎた」の印が早く付く（漏れにくい）側だから。
   - その日の目安がすべて取り除き（`withdrawn`）なら、**その患者には基にする目安がない**（載らない。それより前の日の目安にも戻らない）。
   - 目安が1つもなければ載らない。取り消した受付の目安は 5.3 の2 により「記録」で残らないので、ここで受付の状態を読まない。
2. **後の予約の事実**（Reception、`INextVisitFacts`）：基準の日＝基にする目安の受付の診療日。予約の日が基準の日**より後**の、その患者の予約を見る（予約の種類を問わない）。
   - 状態が予約済み・来院せずの予約（**数える予約**）が1つでもあれば、**載らない**（予約あり）。
   - 状態が来院・受診済みの予約は、数えない。その来院は受付（受診）として 4 の `latestVisitAfterGuide` に表れ、予約なしの受診と同じく判定に使わない（3.3。目安の日より前に済んだ別の用件の予約で、その後ずっと一覧から外れることを防ぐ）。
   - 数える予約がなければ、取り消した予約が1つ以上あれば、**載る・区分 `cancelled`**（予約を取り消した。最後に取り消した予約の、予約の日・取り消した日時・理由の種類を添える）。
   - どちらもなければ、**載る・区分 `not_booked`**（予約を取らなかった。来院・受診済みの予約だけがある場合も、ここに入る）。
3. **目安の日と「過ぎた」**：`daysPastTarget` ＝ 今日 − 目安の日（負もありうる）。設定 `orders.next_visit_guide.overdue_after_days` に値があり、`daysPastTarget` がその値**以上**なら `overdue = true`、それ以外は `false`。設定がなければ常に `false`。
4. **添える事実**（判定には使わない）：基準の日より後の、取り消していない受付の最新の診療日（`latestVisitAfterGuide`。予約なしで来た受診も、予約から作った受診も）。基にする目安の受付の「次回の検査あり」の数。予約どおり来た日は、その受診で医師が新しい目安を記録するまで、前の目安で一覧に載る（`latestVisitAfterGuide` が今日になる）。載る側の一時の状態として受け入れる。

規則の帰結（試験 NV-6〜NV-12 で一つずつ確かめる）：

| 場合 | 結果 |
| --- | --- |
| 会計で予約を取らずに帰った | 載る・`not_booked` |
| 予約を取り、後で取り消し、取り直していない | 載る・`cancelled`（取り消した日・理由の種類） |
| 取り消した後に取り直した | 載らない |
| 予約日に来なかった（来院せず）だけ | 載らない（M5 の C1 で拾う。REQ-512 の4） |
| 予約は受付の取消で予約済みに戻った（予約メモ 6.4） | 載らない（予約が残っている） |
| 目安の受付と同じ日の予約（同じ日の栄養指導など）しかない | 載る（同じ日は「後」でない） |
| 目安の前から入っていた、目安の受付の日より後の予約が、まだ予約済み | 載らない（その予約の日に来て受診済みになると、下の行になる） |
| 目安の前から入っていた後の日の予約に、目安の日より前に来て（来院・受診済み）、その受診で目安がなく、ほかに数える予約がない | 載る・`not_booked`（`latestVisitAfterGuide` を添える） |
| 目安から取った予約どおりに来て（来院・受診済み）、その受診で新しい目安を記録しなかった | 載る（`latestVisitAfterGuide` を添える。医師が次回を出さないなら、その受付で `withdrawn` にする） |
| 目安の後に予約なしで受診し、その受診で目安がない | 載る（`latestVisitAfterGuide` を添える） |
| 目安の後の受診で新しい目安を記録した | 新しい目安で判定する |
| 新しい受付の目安を `withdrawn` で取り除いた | 載らない（前の目安に戻らない） |
| 新しい受付の目安を `mixup` で取り除いた | 前の受付の目安で判定する |
| 同じ日の2つの受付で、一方が「記録」、他方が `withdrawn` | 「記録」の目安で判定する（予約がなければ載る） |
| 同じ日の2つの受付で、どちらも「記録」 | 目安の日の早い方で判定する（予約の有無の答えはどちらでも同じ） |
| 同じ日の目安がすべて `withdrawn` | 載らない（前の日の目安に戻らない） |

### 6.8 一覧（`GET /api/next-visit-guides/unbooked`）

1. 権限 `appointment.manage.view`（医師・看護師・医事職員）。管理栄養士は 403。
2. Orders が 6.7 の1 を1回の照会で決め、基にする目安の患者と基準の日の組を `INextVisitFacts` に渡す（1回）。載る患者の識別情報を `GetBannersAsync` で読む（1回）。患者ごとに往復しない。3つの読みの結果は、並びの位置でなく患者ID を鍵にして組み合わせる（行の識別情報・区分・取り消し・目安が、その行の患者ID の患者のものであることを NV-18 で確かめる。HZ-010）。
3. 行の並び：`overdue = true` の行を先に、その中と残りは目安の日の古い順、同じ日は患者番号の順。件数は `total`・`overdueCount` で返す。行数の上限は置かない（15節の6）。
4. 設定が読めないときは、行を返し（判定は 1・2 だけで決まる）、`condition.settingState = "unreadable"`、すべての行を `overdue = false` にする（読めない設定を「使っていない」と同じに見せない。継続管理メモ 7.1 と同じ考え）。
5. 監査 `next_visit_guide.unbooked_list_viewed`（患者IDなし）。識別情報を `OpenAsync` を呼ばずに返す一覧として `patients.md` 5節の表に行を足した（この PR）。

## 7. API

すべて同じオリジンの `/api`。problem+json の形、`requestId` の冪等、拒否の記録は処方メモと同じ。日付は Asia/Tokyo の `YYYY-MM-DD`。

### 7.1 Orders

| メソッドとパス | 権限 | 内容 |
| --- | --- | --- |
| `GET /api/encounters/{encounterId}/next-visit-guide?patientId=` | `appointment.manage.view` | その受付の目安。`patientId` は必須（ない・形が不正なら 400）で、受付の患者と違えば 409 `next-visit-guide-context-mismatch`（中身を返さない）。応答：`encounterId`、`baseDate`、`guide`（なければ `null`：目安の ID、今の版の番号・`kind`・`basis`・`intervalCount`・`targetDate`・`memo`・`recordedBy`（職員 ID・表示名）・`recordedAt`、取り除きなら `removalCause`・`removalReason`）、`versions`（版の一覧。同じ項目を番号の順に）、`nextVisitLabCount`、`priorGuide`・`laterGuideBaseDate`（表の下の「前の目安の読み」）。監査 `next_visit_guide.viewed`（患者ID。メモを返すため。8.2） |
| `PUT /api/encounters/{encounterId}/next-visit-guide` | `order.confirm` | 6.2 |
| `POST /api/encounters/{encounterId}/next-visit-guide/remove` | `order.confirm` | 6.3 |
| `GET /api/next-visit-guides/unbooked` | `appointment.manage.view` | 6.8。応答：`serverToday`、`condition`（`overdueAfterDays`：値か `null`、`settingState`：`set`・`unset`・`unreadable`、`rules`：判定の文の符号の並び `["latest_guide_per_patient","same_day_set_over_withdrawn","appointment_after_guide_visit_date","noshow_counts_as_booked","visited_appointment_not_counted","any_appointment_kind"]`。画面はこの符号を文にして条件を見せる（REQ-605 の5））、`total`、`overdueCount`、`rows`（患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無、`encounterId`・`baseDate`・`targetDate`・`basis`・`intervalCount`・`hasMemo`、`daysPastTarget`、`overdue`、`category`（`not_booked`・`cancelled`）、`latestCancellation`（`appointmentId`・`appointmentDate`・`cancelledAt`・`cancelReasonKind`。`cancelled` のときだけ）、`latestVisitAfterGuide`、`nextVisitLabCount`）。住所・電話番号・メモ・取り消しの理由の文は返さない（電話番号は患者を開いて見る） |

**前の目安の読み（目安の読みの `priorGuide`・`laterGuideBaseDate`）**。画面が、この受付の目安を記録する・出さない・何も入れないの効き方を、医師が選ぶ前に見せるための項目（14.2・14.3）。判定の規則（6.7）と書き込みは変えない。

- **絞り**：読むのは、6.1 で照らした後の、パスの受付の患者の目安だけ。問い合わせの `patientId` をそのまま絞りに使わず、読みの中で受付から読んだ患者（照らしで `patientId` と同じと確かめたもの。目安の行には 5.3 の1 で同じ患者ID が写してある）で、目安の行の患者ID を絞る。別の医療機関の目安は行単位のセキュリティで見えない（NV-12）。受付が見えない 404・照らしの 409・`patientId` の 400・権限の 403 では、目安の読みの応答の本文がないので、この2つも返さない（NV-21）。
- **`priorGuide`**：その患者の目安のうち、**この受付の目安を除き、基準の日（受付の診療日）がこの受付の診療日以前のもの**（同じ日の別の受付を含む）に、6.7 の1 を当てた結果。つまり「この受付に目安がなかったら、どの目安が基にする目安になるか」。選び方は一覧の 6.7 の1 と**同じ実装**（同じ照会・同じ関数に、除く受付と日の上限を渡す）で決め、別に組み直さない（3.4 の C を採らなかった理由と同じ。規則が2か所になると M5-07 と照らす1か所もなくなる）。
  - `kind = "set"`：`encounterId`、`baseDate`、`acceptedAt`（その受付の受付の時刻。同じ日の別の受付を見分ける）、`departmentName`（その受付の診療科の名前）、`recordedBy`（今の版を記録した職員の ID・表示名）、`basis`、`intervalCount`、`targetDate`、`hasMemo`。メモの中身・取り除きの理由の文・版の一覧は返さない。
  - `kind = "withdrawn"`：選んだ日の目安がすべて取り除き（`withdrawn`）だった。`baseDate` と `encounterId`（その日の取り除きのうち、取り除きの版を記録した時刻が最も新しいもの）だけ。6.7 の1 のとおり前の日に戻らないので、効き方は「前の目安なし」と同じ。
  - `kind = "none"`：対象の目安がない（すべて `mixup`、または1つもない）。
  - `acceptedAt`・`departmentName` は Reception の公開の読み `IEncounterDirectory.GetAsync`（既存。新しい口を足さない）で読む。読んだ受付の患者が絞りの患者と違うとき（5.3 の1 により起きないはず）は返さず 500 にし、警告のログに目安の ID・受付の ID だけを出す（8.3）。
- **`laterGuideBaseDate`**：その患者の目安のうち、基準の日がこの受付の診療日**より後**で、今の版が `mixup` でないもの（「記録」と `withdrawn`。6.7 の1 で基にする日を決めるもの）の、最も新しい基準の日。なければ `null`。同じ日の別の受付は数えない（それは `priorGuide` の側）。古い受付の目安を直しても一覧はこの日の目安で決まることを、画面が見せる（14.2）。
- **時点**：`guide`・`priorGuide`・`laterGuideBaseDate` は1つの読みの中（同じスナップショット）で決める。読んだ後に別の受付で目安が変わることはありうる（読み直しで変わる。6.2 の 409 と同じく、効き方の文は読んだ時点のもの）。
- **権限・監査**：今の目安の読みのまま（`appointment.manage.view`、照合 6.1、監査 `next_visit_guide.viewed` を1件）。`priorGuide` の目安は監査の対象に含めない（8.2）。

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
| `next_visit_guide.viewed` | 必須 | 目安（なければ受付） | 目安の読み（メモを返すため）。対象はパスの受付の目安だけで、`priorGuide` で返す前の受付の目安は対象に含めない（7.1 の「前の目安の読み」。メモを返さず、日付・診療科・記録した医師・メモの有無だけで、受付一覧の `nextVisitGuide` と同じ扱い）。読み1回に1件 |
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
| 一覧の行・受付一覧の `nextAppointment` を別の患者の事実と組み合わせる（実装の誤り） | 患者ID を鍵に組み合わせ（6.5・6.8）、4項目がすべて違う患者と同じ読みの患者で行ごとに確かめる（NV-18・NV-19。HZ-010） |

危険事象（`hazards.md` の HZ-5xx に実装の PR で足す。番号は同時に進むチケットと重ならないよう実装の PR で振る）：15節の4。

## 10. 医療機器プログラムの見通し

目安の値は医師が入れ、ソフトは期間から日付を計算するだけで、日付を決めない・勧めない。一覧の判定は予約の有無と日付だけ（事務的な条件）で、病名・検査値・処方を使わない。[R-SaMD] の F-23（条件を開示し施設側で設定する）の非該当の側の形に合う。目安の既定値・推奨を足す変更は、この節を見直す（ADR-0007 の分離の対象になりうる）。

## 11. M5（M5-07）と FHIR へのつなぎ

- **判定の意味の正本はこの設計メモの 6.7** とする。M5-07 の抽出は ADR-0027 により FHIR の口からだけ読むので、同じ規則を診療支援層の中でもう一度組むことになる。M5-07 は、6.7 の帰結の表（16行）を同じ架空の場面として抽出の試験に写し、本体の一覧と同じ答えになることを確かめる（M5-07 の受入条件に入れるよう PM に申し送る。15節の7）。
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
| NV-8 | 一覧：来院せずの予約だけがある患者は載らない。受付の取消で予約済みに戻った予約がある患者は載らない。来院・受診済みの予約だけがある患者は載り（`not_booked`）、`latestVisitAfterGuide` にその受診の日が出る（REQ-512 の4、3.3 の読み替え） |
| NV-9 | 一覧：目安の受付と同じ日の予約しかない患者は載る。目安の前から入っていた後の日の予約が予約済みのうちは載らず、その予約が目安の日より前に受診済みになり（その受診で目安なし）、ほかに数える予約がなければ載る（`not_booked`・`latestVisitAfterGuide`）。予約の種類によらない |
| NV-10 | 一覧：新しい受付の目安が基になる。`withdrawn` で取り除くと載らず、`mixup` で取り除くと前の目安で判定する。目安の後に予約なしで受診した患者は載り、`latestVisitAfterGuide` が出る。同じ日の2つの受付で、「記録」と `withdrawn` があれば「記録」で判定して載り（`withdrawn` を後に記録した場合も）、「記録」が2つなら目安の日の早い方の `targetDate`・`encounterId` が出て、どちらも `withdrawn` なら載らない |
| NV-11 | 一覧：設定なしで全員が `overdue = false`・`settingState = unset`。設定 14日で、目安の日から14日の行は `true`、13日の行は `false`（境界）。設定が読めないと `unreadable`・すべて `false` で行は返る（REQ-605 の5、V-03） |
| NV-12 | 一覧・受付一覧・目安の読み（`priorGuide`・`laterGuideBaseDate` を含む）が、別の医療機関の目安・予約を返さない（REQ-703）。管理栄養士は一覧・目安の読みで 403 |
| NV-13 | 【患者の照合】目安の受付を添えて別の患者の予約を作ると 409 `appointment-source-patient-mismatch`、予約は作られず、拒否の記録が残る。取消の受付は 409、受付の日以前の予約は 422。送り直しの 200 の前にも照らす |
| NV-14 | 目安が「記録」の受付の取消は 409 `encounter-has-records`。`mixup` で取り除けば取り消せる。取り消した受付には目安を記録できない（409 `encounter-cancelled`） |
| NV-15 | 受付一覧の会計待ちの行に `nextVisitGuide`（メモの中身なし）・`nextVisitLabCount`（「次回の受診時」の検査の指示の数。取消した指示・当日の指示は数えない）・`nextAppointment` が出る（REQ-512 の2・3）。CASE-01-R11 |
| NV-16 | CASE-02 の始まり：D0 の受付に「4週後」の目安を記録し、目安から D+28 の予約を取ると、一覧に載らず、予約を取り消すと `cancelled` で載る（通し試験 `web/e2e/case01.e2e.ts` か受入テスト） |
| NV-17 | 書き出しと取り込みで目安と版が戻る。取消した受付に「記録」の目安があるファイル・受付と患者の違うファイルは全体を拒む |
| NV-18 | 【HZ-010】一覧の行と患者の組：4項目（患者番号・氏名・カナ・生年月日）がすべて違う2人と、そのどちらかと同じ読みの1人を、区分・目安の日・取り消しの違う形で載せる（`not_booked` と `cancelled` を混ぜる）。片方の氏名・生年月日を訂正して版をずらした後に、各行の患者番号・氏名・カナ・生年月日・同じ読みの印・`category`・`latestCancellation`・`targetDate`・`encounterId` が、その行の患者ID の患者の今の版と、その患者の目安・予約のものであること（`lessons.md` の受入テストの(8)。管理栄養士の一覧の `NR3_HZ010_…` と同じ形） |
| NV-19 | 【HZ-010】受付一覧の `nextAppointment` と患者の組：同じ日に会計待ちの2人（同じ読み）がいて、片方にだけ後の予約があるとき、その行の `nextAppointment` はその患者の予約で、もう片方の行は `null`。予約の日・種類が、その行の患者の予約のものであること |
| NV-20 | 目安の読みの `priorGuide`・`laterGuideBaseDate` の選び方が 6.7 の1 と同じになる（NV-10 と同じ形の場面を、読みを開く受付を変えて当てる）：(a) 前の日の目安が「記録」なら `set` で、その受付・目安の日・診療科・受付の時刻・記録した医師・`hasMemo` が出て、メモの中身は出ない。(b) 直前の日の目安が `mixup` なら、その前の日の目安が `set` で出る。(c) 前の日の目安がすべて `withdrawn` なら `withdrawn`（それより前の日の「記録」に戻らない）。(d) 同じ日の別の受付に「記録」と `withdrawn` があれば「記録」が `set` で出る（`withdrawn` を後に記録した場合も）。同じ日の別の受付に「記録」が2つあれば目安の日の早い方。(e) この受付の目安自身は、記録でも取り除きでも `priorGuide` に入らない。(f) 対象がなければ `none`。(g) `laterGuideBaseDate` は、後の日の「記録」・`withdrawn` の目安の最も新しい日で、`mixup` の目安と同じ日の別の受付は数えない。後の日の目安がない場面では、どの場合も、この受付の目安を `mixup` で取り除いた後に一覧（6.8）を開いたときの基にする目安（載らないなら載らないこと）が、`priorGuide` と一致する |
| NV-21 | 【患者の照合・HZ-010】目安の読みの `priorGuide`・`laterGuideBaseDate` が、その受付の患者の目安だけから決まる：同じ医療機関の別の患者（4項目がすべて違う人と、同じ読みの人）に、より新しい日の「記録」・`withdrawn` の目安があっても、`priorGuide`・`laterGuideBaseDate` に出ない・効かない。別の医療機関の同じ形の目安も出ない（NV-12 に足す）。別の患者の `patientId` を送った照らしの 409（NV-4）・404・403 の応答に、この2つの項目も前の目安の日・診療科・医師も入らない |

- 変異で確かめること（実装の PR の「確かめたこと」）：6.7 の2 で来院せずを数えない・取り消しを数える、に変えると NV-7・NV-8 が落ちる。6.6 の患者の照らしを外すと NV-13 が落ちる。6.7 の1 で `withdrawn` を `mixup` と同じに扱うと NV-10 が落ちる。6.7 の1 の同じ日の選び方を「記録した時刻が新しいもの」に戻すと NV-10 が落ちる。6.7 の2 で来院・受診済みを数える予約に戻すと NV-8・NV-9 が落ちる。一覧の組み合わせを並びの位置で行う・`nextAppointment` を別の行の患者で引くと NV-18・NV-19 が落ちる。`priorGuide` の選び方を一覧の 6.7 の1 と別に書き直す（たとえば同じ日を「記録した時刻が新しいもの」で選ぶ、`withdrawn` で前の日に戻る）と NV-20 が落ちる。`priorGuide`・`laterGuideBaseDate` の患者の絞りを外すと NV-21 が落ちる。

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

作る順（1つの PR でも分けてもよい）：NV-a 表・記録・変更・取り除き・読み・受付の取消の口（NV-1〜5・14）→ NV-b 受付一覧の要約と `nextAppointment`・予約の作成の照合（NV-13・15・19）→ NV-c `INextVisitFacts`・一覧・設定と、目安の読みの `priorGuide`・`laterGuideBaseDate`（6.7 の1 の実装を一覧と分け合うため。NV-6〜12・18・20・21）→ NV-d 書き出し（NV-17）→ 画面（14節）→ 通し（NV-16）。

## 14. 画面と操作の流れ

画面設計担当（`ux-designer`）が書いた（#539 の画面の設計。PR は `design/539-next-visit-guide-screen`）。体験の設計（`experience-design.md`）の器・型に、新しい面（X.指示「次回の目安」）と新しい画面（NV1：次回の目安があり、予約がない患者）を足し、受付一覧（R1）と予約を作る段（AP3）に項目を足す。見本は `design/mocks/next-visit-exam.html`（X の面）・`next-visit-states.html`（面と確定の帯の状態、取り除きの窓、同時の変更）・`next-visit-reception.html`（R1）・`next-visit-booking.html`（AP3）・`next-visit-unbooked.html`（NV1）。値・氏名はすべて架空。

下の「画面の節に必ず入れること」（設計メモの約束）は、14.2〜14.6 で次のとおり満たす：`sourceEncounterId` と患者の表示は 14.5、一覧の区分・条件・設定の状態は 14.6、既定を置かないは 14.2、予約の後の読み直しは 14.5、行と帯の `nextAppointment` は 14.4（行は日付だけを目安の日と並べ、種類は選んだ行の帯と AP3 に出す。理由は 14.4）、医師の保存の後の `nextAppointment` は 14.2、取り除きの理由の種類と効き方は 14.2、確定の帯は 14.3、患者の切り替えは 14.8。

画面の節に必ず入れること（API はこれらを区別できる形にしてある）：

- 目安から予約の画面を開いたときは、予約の作成に必ず `sourceEncounterId` を送る。予約の画面の患者と目安の患者が同じことを、画面にも出す（開いている患者の切り替えの共通の仕組み。#224）。画面の試験に入れる。
- 一覧の `not_booked` と `cancelled` を文字で見分けられるように出す。`overdue` の印のない行も同じ一覧に出し、隠さない（3.6）。条件の文（`condition.rules`）と、設定の状態（使っていない・読めない）を一覧の上に出す。
- 目安の値は医師が選ぶ。日付・週・月のどれにも既定の値を入れない（4.4）。
- 予約を取った後、目安を読み直して、予約の日と目安の日を並べて見せる（9節の3行目）。
- 会計待ちの行と選んだ行の帯に、`nextAppointment` の日と種類を、目安の日と並べて出す（「予約あり」だけにしない。目安の日よりずっと前の別の用件の予約を「次回の予約あり」と読み違えないため。15節の2・4）。
- 医師が目安を保存・変更した後、その受付の `nextAppointment`（受付の読み `GET /api/encounters/{encounterId}` にある。医師は `appointment.manage.view` を持つ）の日・種類を、目安の日と並べて見せる（予約を取った後に目安を早めた・遅らせたときに、医師が予約とのずれに気づけるようにする。15節の4）。
- 取り除きの理由の種類（`mixup`・`withdrawn`）は既定なしで選ばせ、選ぶところで、それぞれが一覧にどう効くかを一文で見せる（`mixup`：「この目安はなかったものになり、前の受診の目安で予約の有無を見ます」、`withdrawn`：「この患者は、前の受診の目安を含めて、予約がない一覧に載らなくなります」）。
- 体験の設計の X.確定の帯には、目安の「保存済み（今の値）」に加えて、「次回の目安：未記録」と「次回の目安：入力中（保存していない）」も出す（下書きを置かないので、入力したが保存していない目安は記録を確定しても残らない。3.2）。予約から来た受診でも、目安を記録するか `withdrawn` にするまで「未記録」と出す（6.7 で、その受診で目安がなければ前の目安で載るため）。
- 目安の面は、開いている患者の切り替えの共通の仕組み（#224。HZ-006〜008）に乗せ、患者を切り替えたら入力中の値を捨てる。API の照合（6.1）は、パスの受付と本文の患者のずれしか止めず、画面ごと別の患者を開いて入れる誤り（[S-154] の型）は止めないため。画面の試験に入れる。

### 14.1 体験の設計のどこに当たるか、画面が読むもの、API への頼み

| 場面（体験の設計） | 画面・区画 | 読む API と使う項目 |
| --- | --- | --- |
| F-医師-4（指示を出す）。CASE-01 の場面6 | X.指示「次回の目安」（14.2） | `GET /api/encounters/{encounterId}/next-visit-guide?patientId=`：`baseDate`・`guide`（版の番号・`kind`・`basis`・`intervalCount`・`targetDate`・`memo`・`recordedBy`・`recordedAt`・`removalCause`）・`nextVisitLabCount`・**`priorGuide`（下の頼み）**。`GET /api/encounters/{encounterId}`：`nextAppointment`（日・時刻・種類・状態） |
| F-医師-5（確かめて確定する） | X.確定の帯・確定の確かめの窓（14.3） | 上と同じ読み（面と帯は同じ読みの値から作る。別に読まない） |
| F-医事-7（次の予約）。CASE-01 の場面11 | R1 の行の2段目と選んだ行の帯（14.4） | `GET /api/encounters`：行ごとの `nextVisitGuide`（`basis`・`intervalCount`・`targetDate`・`hasMemo`）・`nextVisitLabCount`・`nextAppointment`・受付の状態 |
| 同上（K-09） | C の「予約」の節、AP3「予約を作る」（14.5） | R1 から開いたときは上の行の値（どの受付から開いたか、受付の時刻・診療科・担当医）。NV1 から開いたときは、NV1 の行（7.1）が受付の時刻・診療科・担当医を返さないので、`GET /api/encounters/{encounterId}`（行の `encounterId`。`appointment.manage.view`）でそれらを読む（読めないときは枠に「受付の内容を読み込めませんでした。［読み直す］」と出し、診療科・担当医を初めから選ばない（空で始める））。`GET /api/encounters/{encounterId}/next-visit-guide?patientId=`（メモ・目安の日。閲覧の監査が残る）、`POST /api/appointments`（`sourceEncounterId`） |
| 取り漏れに気づく（REQ-512 の4、REQ-605 の5） | NV1（14.6。業務の組） | `GET /api/next-visit-guides/unbooked`：`serverToday`・`condition`・`total`・`overdueCount`・`rows` の全項目。並びは応答の順のまま（画面で並べ替えない） |

**API への頼み（7.1 の「前の目安の読み」に書いた。正本は 7.1、試験は 12.1 の NV-20・NV-21。読みの項目を足すだけで、判定の規則・書き込みは変えない）**：目安の読み（`GET /api/encounters/{encounterId}/next-visit-guide`）の応答に `priorGuide` と `laterGuideBaseDate` を足す。

- `priorGuide`：その患者の目安のうち、この受付の目安を除き、診療日がこの受付の診療日以前の受付の目安に 6.7 の1 を当てた結果（この受付に目安がなかったら、どの目安が「基にする目安」になるか）。`kind` は `set`（受付・日・受付の時刻・診療科・記録した医師・目安の日・メモの有無）、`withdrawn`（その日の目安がすべて「出さない」。前の目安「なし」と同じ効き方）、`none`。
- `laterGuideBaseDate`：この受付より後の診療日に、取り除き（`mixup`）でない目安があれば、その最も新しい診療日（なければ `null`）。古い受付の目安を直すとき、一覧はその後の目安で決まることを見せる（14.2）。
- 理由：確定の帯と面で「まだ生きている前の目安」と、記録・出さないの効き方を見せる（臨床安全の推奨。PR #837。下の 14.2・14.3）。今の API では、画面は別の受付の目安を読めない（`nextVisitGuide` は受付ごと、一覧は予約のある患者を返さない）。画面で 6.7 の1 を組み直すと規則が2か所になる（3.4 の C を採らなかった理由と同じ）ので、選び方は Orders の中の 6.7 の1 と同じ実装で決める。
- 権限・監査は今の読みのまま（`appointment.manage.view`、照合 6.1、`next_visit_guide.viewed` を1件。前の受付の目安は監査の対象に含めない。8.2）。読む目安は、照らした後の受付の患者のものだけ。照らしの 409 では返さない（7.1）。

### 14.2 X.指示「次回の目安」の面（医師）

置き場：診察画面（X）の指示の面のタブ。並びは 処方 → 検査の指示 → 病名 → （依頼【M3-08】）→ **次回の目安** → （文書【M3-20】）。医師だけに出す（今の指示の面と同じ。看護師・医事職員の X では指示の面を出さない）。見本 `next-visit-exam.html`・`next-visit-states.html`。

```
［処方（下書き 2）］［検査の指示（1）］［病名］［次回の目安（入力中）］
次回の目安（本日 09:55 の受付）                         「入力中（保存していない）」
┌ 前の目安：前回（11/14 糖尿病内科 架空 一郎）4週後 → 2026/12/12（土）            ┐
└ 保存すると、前の目安に代わって、この目安で予約の有無を見ます。                    ┘
┌（入力中は破線の枠と淡い背景）─────────────────────────────┐
│ 決め方*  ( ) 日付  (•) 何週間後  ( ) 何か月後                                     │
│ [ 4 ] 週後 → 2027/01/09（土）   1〜104                                            │
│ メモ [次回 HbA1c、栄養指導の後に診察                         ]                    │
│ [入力をやめる]  次回の検査あり：1件                         [目安を保存する]    │
└──────────────────────────────────────────┘
```

- **要素の優先順位**：(1) この受付の目安の状態（タブの名前と見出しの行に文字で）、(2) 前の目安と、保存・出さないの効き方、(3) 入力欄、(4) 保存の操作、(5) 次回の検査あり・次の予約（読むだけ）。
- **タブの名前**に状態を出す：「次回の目安（未記録）」「（入力中）」「（保存済み）」「（出さない）」。ほかのタブ（処方（下書き 2））と同じく、開かなくても状態が読める。
- **決め方**：［日付］［何週間後］［何か月後］のラジオ。**初めはどれも選ばない**（4.4。前の受付の値・前の患者の値も持ち越さない）。選ぶと、その欄だけを出す：日付は8桁の数字か `YYYY/MM/DD`（予約の日の欄 `appointments.md` 13.5 と同じ読み方）、週・月は数（範囲 1〜104・1〜24 を欄の近くに先に書く。UI-6-4）。読み取った目安の日を曜日つきで欄の右に出す（「→ 2027/01/09（土）」。UI-8-7）。目安の日の計算は受付の診療日を基準にし、月は月末に丸める（6.2 の6。画面の計算は表示のためで、保存した後はサーバーの `targetDate` を出す）。決め方を変えたら、前の決め方の欄の値は捨てる（隠れた値を送らない）。
- **メモ**：1行の欄、500文字まで（5.2）。患者に関わる文なので、画面の読み上げ・知らせの文に中身を繰り返さない。
- **保存**：［目安を保存する］（形は「主」。確定の重さではない。下書きがなく、保存した値がそのまま医事職員に見える（3.2）ので、ボタンの名前を「保存する」でなく何を保存するかが分かる名前にする）。欄で Enter を押すと保存（軽い操作。UI-7-5。日本語の変換の Enter では送らない）。足りない・範囲の外は送らずに欄の近くに出す（UI-6-4・6-5）。送信の間は押せない（UI-5-6）。確かめの窓は出さない（変えられ、取り除け、版が残る。保存した値と次の予約を並べて見せることで確かめる）。
- **保存の後**（見本の A）：「完了 次回の目安を保存しました（10:21）。」を面の中に残し（UI-4-7。患者・受付を変えるまで）、**目安と次の予約を2行の表で並べる**：「次回の目安 4週後 → 2027/01/09（土） メモ：…」「次の予約 2026/12/26（土）10:00 栄養指導（予約済み）」（`GET /api/encounters/{encounterId}` の `nextAppointment` を保存の後に読み直す。なければ「次の予約：なし」）。差の計算・「早い／遅い」の言葉は出さない（並べるだけ。13節・15節の3。判断を足さない）。［目安を変える］で同じ欄に今の値を入れて開き直す（今の記録の値であり、既定ではない）。
- **前の目安の行**（`priorGuide`。面の先頭、入力欄の上。読むだけの淡い背景）：
  - `set`：「前の目安：前回（11/14 糖尿病内科 架空 一郎）4週後 → 2026/12/12（土）」。同じ日の別の受付なら「前回」でなく「本日 先の受付（09:10）」と出す（X.参照の決まりの1と同じ言い方。`priorGuide.acceptedAt` がこの受付より後なら「本日 後の受付（14:00）」）。その下に、状態ごとに1文：未記録「この受付で保存しなければ、前の目安で予約の有無を見ます。」、入力中「保存すると、前の目安に代わって、この目安で予約の有無を見ます。」。
  - `baseDate` がこの受付と同じ日のとき（同じ日の別の受付の「記録」）は、6.7 の1 で同じ日の「記録」から目安の日の早い方を選び、同じ日の「記録」は「出さない」に打ち消されないので、文を変える：入力中「保存すると、同じ日の別の受付の目安（2027/01/09）と、目安の日の早い方で予約の有無を見ます。」。出さないにした後の文と、取り除きの窓で「出さない」を選んだときの知らせ「同じ日の別の受付の目安（09:10・2027/01/09）で、予約の有無を見ます。」（帯は 14.3、見本は `next-visit-states.html` の D の下の注記）。
  - `withdrawn`：「前の目安：なし（11/14 の受診で、次回の目安を出さないことにしました）」。`none`：「前の目安：なし」。
  - `laterGuideBaseDate` があるとき：見出しの行の下に「この受付より後の受診（01/05）の目安で、予約の有無を見ています。」（古い受付の目安を直しても一覧は変わらないことを見せる）。
  - 前の目安を出すのは、別の日・別の用件の受診（かぜの内科など）で目安を保存する・出さないにすると、前の日の糖尿病内科の目安が一覧の元でなくなるため（6.7 の1、15節の4。HZ-202・HZ-216 の型）。医師が「何も入れない」「入れる」「出さない」の効き方を選ぶ前に読めるようにする。
- **取り除き**（保存済みのときだけ［目安を取り除く］。重さ「中」の確かめの窓。見本の C）：
  - 窓の見出し「次回の目安を取り除く」、対象の患者（UI-5-1 の形）、受付、この受付の目安（目安の日・メモの有無・記録した人と時刻）。
  - 理由の種類のラジオ、**既定なし**：「別の患者・別の受付に入れた（取り違え）」「この受診では次回の目安を出さない」。選ぶと、その下に効き方の知らせ（注意の形）を出す（`priorGuide` から日付を入れる）：
    - 取り違え：「この目安はなかったものになり、前の目安（12/12 糖尿病内科・2027/01/09）で予約の有無を見ます。」（前の目安がなければ「前の目安はありません。この患者は一覧に載らなくなります。」）
    - 出さない：「前の目安（12/12 糖尿病内科・2027/01/09）も含めて、この患者は「次回の目安・予約なし」の一覧に載らなくなります。」（前の目安がなければ「この患者は一覧に載らなくなります。」、`priorGuide` が同じ日の別の受付の「記録」なら「同じ日の別の受付の目安（09:10・2027/01/09）で、予約の有無を見ます。」）
  - 理由の文（任意、200文字）。実行のボタンの名前は選んだ種類で変える：［取り違えとして取り除く］／［次回の目安を出さない］（UW-2-2。選ぶまで押せず、近くに「取り除く理由を選んでください」。UI-5-7）。
  - 取り除いた後：タブと見出しの行は、取り違えなら「未記録」、出さないなら「出さない」と、「この受診では次回の目安を出さないことにしました。前の目安（12/12・2027/01/09）も、予約の有無を見る元になりません。」。どちらも［目安を記録する］で記録し直せる（6.3）。
  - 「出さない」は、今の API では一度記録した目安を取り除くことでしか記録できない（版の1件目は「記録」だけ。5.2）。未記録の受付で「出さない」を選ぶ近道は置かない（14.10 の未決1）。
- **同時に別の医師が変えた（409 `next-visit-guide-changed`）**：入れた値を消さず（UI-6-7）、「保存できませんでした。ほかの職員がこの目安を変えました。今の目安：6週後 → 2027/01/23（土）（10:22 架空 三郎）。入れた値は残してあります。置き換えるときは、もう一度［目安を保存する］を押してください。」と出し、目安を読み直して（メモも）、次の［目安を保存する］は読み直した版の番号で送る。
- **そのほかの失敗**：400（形・範囲）は欄の近く。409 `encounter-cancelled`「この受付は取り消されています。目安は保存していません。」。409 `next-visit-guide-context-mismatch`（起きないはずの形）「開いている患者と受付の患者が違うため、保存していません。患者を開き直してください。」を誤りの形で出し、入力を変えられないようにする。結果が分からない失敗（応答が届かない）は、同じ `requestId` で［保存されたか確かめる］（予約の作成と同じ形）。読み込み中「次回の目安を読み込んでいます…」、読めない「次回の目安を読み込めませんでした。［読み直す］」（未記録と見分ける。UI-6-10）。読めないあいだは入力を出さない（`expectedVersionNumber` が分からないため）。

### 14.3 X.確定の帯と確定の確かめの窓（K-06 の書き直し）

- 目安は下書きを持たない（3.2）ので、確定の帯の「今回確定するもの」の下書きの件数には数えず、**今の状態を別の印で並べる**（見本の帯）。面（14.2）と同じ読みの値から作る。
  - 保存済み：「次回の目安：保存済み（4週後 2027/01/09）」（ふつうの印）
  - 未記録・前の目安あり：「次回の目安：未記録（前の目安 2027/01/09 で予約を見ます）」（ふつうの印）
  - 未記録・前の目安なし：「次回の目安：未記録」（ふつうの印）
  - 入力中：「次回の目安：入力中（保存していない）」（注意の形。破線の枠）
  - 出さない：「次回の目安：出さない（前の目安 2027/01/09 も見ません）」（前の目安がなければ「次回の目安：出さない」。`priorGuide` が同じ日の別の受付の「記録」なら、打ち消されないので「次回の目安：出さない（同じ日の別の受付の目安 2027/01/09 で予約を見ます）」）
- 「未記録」は注意の形にしない（臨床安全の推奨。PR #837）。別の日・別の用件の受診では、未記録のまま確定するのが正しいことが多く（前の目安が生きる）、注意の形で埋めるよう促すと、医師がかぜの受診の目安を入れて、または「出さない」にして、前の日の目安を一覧の元から外す方向に働くため。代わりに、前の目安があることと、記録しなければそれで予約を見ることを、同じ印の中で文字で出す。
- 「入力中」だけを注意の形にする：入れた値は記録を確定しても残らない（下書きがない）ため。確定の確かめの窓にも、同じ文の行を注意の形で出す（「次回の目安を入力していますが、保存していません。確定しても目安は残りません。」）。確定は止めない（目安は確定の後でも保存できる。6.2 の4）。
- 確定の確かめの窓（X2 など）には、項目の一覧の最後に「次回の目安」の行を出す（上の帯の文と同じ）。窓の［確定する］は目安を送らない。
- **K-06**：目安は確定の対象でなくなるので、始まりを「SOAP・処方・検査の指示・依頼の下書きがあり、次回の目安を保存した」に直す（`experience-design.md` 6節。この PR で直した）。目安の保存は K-06 の前の X.指示の操作（決め方を選ぶ → 数を入れる →［目安を保存する］。入力を除いて 2）。

### 14.4 受付一覧（R1）の行と選んだ行の帯（医事職員・看護師・医師）

見本 `next-visit-reception.html`。列は足さない（`experience-design.md` 5.3 の置き場の表）。

- **行**：受付の状態が「診察終了」「会計待ち」「会計済み」の行だけ、状態の列の2段目に短い言葉で出す（`ui-writing.md` 6.5 の表に足した）：
  - 目安なし：「次回の目安：未記録」
  - 目安あり・`nextAppointment` なし：「次回の目安：01/09・予約なし」（**注意の形**の印。会計の前に予約を取るきっかけ）
  - 目安あり・`nextAppointment` あり：「次回の目安：01/09・予約 12/26」（ふつうの文字。予約の日を目安の日と並べ、「予約あり」だけにしない。15節の2）
  - `nextVisitLabCount` が1以上：「次回の検査あり」（今の「本日の検査あり」と同じ形）
  - 日付は月/日。目安の日・予約の日が受付の診療日から1年を超えるときだけ年を付ける（`2028/01/09`）。
  - 予約の種類は行に出さない（状態の列の2段目に短い言葉で収めるため）。種類は選んだ行の帯と予約を作る段に出す。行で読み違えうるのは「目安の日より前の別の用件の予約」で、目安の日と予約の日が並んでいるので、予約が目安の日より前と読める。
  - 医師が次回の目安を出さないことにした受付（`withdrawn`）も、行・帯では「次回の目安：未記録」と出る（受付の要約 `nextVisitGuide`（6.5）は「記録」の目安しか返さず、未記録と見分けられない。`ui-writing.md` 6.4 に書き添えた）。予約を取るかの判断は帯の「次の予約」と医師の指示で行い、見分けが要ると分かったら 6.5 に取り除きの種類を足す（読みの項目を足すだけで足せる）。
  - ほかの状態（受付済み〜診察中）の行には出さない（医師が保存しても、会計の前に目に入る必要がない。行の高さを増やさない）。
- **選んだ行の帯**：患者の行の下に、2行目として長い言葉で並べる：「次回の目安：4週後 → 2027/01/09（土） メモあり」（未記録なら「次回の目安：未記録」）、「次回の検査あり：1件」（0なら「なし」）、「次の予約：2026/12/26（土）10:00 栄養指導（予約済み）」（なければ「次の予約：なし」）。帯の2行目は、行の状態によらず出す（帯は選んだときだけで、幅がある）。
- **［次の予約を取る］**：帯のボタンの並びの［保険と資格確認］の後に置く（`experience-design.md` 5.3 の並び。どの職種でも、見える先頭は職種の既定の操作のまま）。出すのは予約の作成の権限を持つ職種（医師・看護師・医事職員）で、取消の受付の行では出さない。目安がない受付でも出す（帯に「未記録」と出ている。予約の作成には受付を添え、患者を照らす）。押すと 14.5。

### 14.5 目安から予約を作る（画面 C の「予約」の節、AP3 の段）。K-09

見本 `next-visit-booking.html`。今の AP3（`appointments.md` 13.5）に、「次回の目安から」の枠と［目安の日を入れる］を足す。ほかは今の段のまま（本人の確かめ、同じ日の予約の知らせ、送った後の知らせ、二度押し・結果が分からない失敗）。

- **開き方**：R1・NV1 の［次の予約を取る］は、患者を開く共通の口（`patients-ui.md` 2.2、#224）で行の患者を開き、画面 C の「予約」の節に AP3 の段を開いた状態で出す（`experience-design.md` 3.4 の移り方）。開いていた別の患者に入力があれば、共通の口の確かめ（UI-3-8）が先に出る。同じ患者で作りかけの予約の段があれば、「作りかけの予約があります。捨てて、次回の目安から作り直しますか」の確かめを出す。段は開くたびに作り直す（前の値を持ち越さない）。
- **どの受付から開いたか**は、押した行の受付 ID と患者 ID の組で持ち、段を閉じるまで変えない。予約の作成に**必ず** `sourceEncounterId` を送る（9節の2行目）。目安の読み・予約の作成の応答は、頼んだときの「開いた回」の印で受け、回が変わっていたら捨てる（`lessons.md` の画面の節、PR #224）。
- **「次回の目安から」の枠**（段の見出しの直下。読むだけ）：「次回の目安から：12/12 09:55 の受付（糖尿病内科 担当 架空 一郎） 目安の患者：患者ID 0000101 架空 春子」「4週後 → 2027/01/09（土） メモ：… 次回の検査あり：1件」「次の予約：2026/12/26（土）10:00 栄養指導（予約済み）」。目安の患者は押した行の値で、段の見出し（対象の患者）・帯2と並べて読める（共通の【患者の照合】の画面の側。照らすのはサーバー）。メモは目安の読み（7.1。閲覧の監査が残る）で読む。目安が未記録なら「次回の目安：未記録」とだけ出し、［目安の日を入れる］を出さない。
- **予約の日**：欄は空で始め、隣に［2027/01/09（土）を入れる］（目安の日の候補。押すと欄に入る。曜日つき）。目安の日を最初から入れておかない（目安は候補で、患者の都合で日を選ぶ。4.4。予約の日は必須の欄に既定を入れない決まり（13.5）のまま）。
- **診療科・担当医**：もとの受付の診療科・担当医を初めから選んでおき、欄の近くに「診療科と担当医は、もとの受付から」と出す（`appointments.md` の 13.6（予約から受付を作る段の診療科・担当医）の例外と同じ理由。`appointments.md` 13.5 と 13.14 の「外れるところ」にもこの例外を書き添えた：前の患者の値でなく、この患者のもとの受付の値で、見て変えられる）。**種類は選ばない**（メモに「次回 栄養指導」とあっても、診察か栄養指導かは職員が選ぶ。既定を入れると読まずに送られる）。開始・長さも空。
- **送った後**：今の「予約しました」の知らせに、**目安を読み直して**2行の表を足す：「次回の目安（11:42 時点）4週後 → 2027/01/09（土） 12/12 09:55 の受付」「この予約 2027/01/09（土）10:00 診察」（9節の3行目。読み直す間に医師が変えたら、新しい目安の日が出る）。差の計算はしない。
- **失敗**：
  - 409 `appointment-source-patient-mismatch`：「予約していません。次回の目安の受付の患者と、予約の患者が違います。受付一覧から選び直してください。」（誤りの形。入力を変えられないようにし、［予約する］を押せなくする）。
  - 404 `source-encounter-not-found`・409 `source-encounter-cancelled`：「予約していません。次回の目安の受付が見つからないか、取り消されています。受付一覧を読み直してください。」
  - 422 `appointment-not-after-source-encounter`：予約の日の欄の近くに「目安の受付の日（2026/12/12）より後の日にしてください。」
  - 目安が読めない：枠に「次回の目安を読み込めませんでした。［読み直す］」。予約は作れる（`sourceEncounterId` は送る）。
- **K-09（手数）**：行を選ぶ →［次の予約を取る］→［2027/01/09（土）を入れる］→ 種類を選ぶ →［予約する］（または欄で Enter）。入力を除いて 5、画面の移り変わり 1。開始・長さの入力（2）と、印のある患者の本人の確かめ（1）は入力として数えない。目標（5 ／ 1）に収まる。目安の日・診療科・担当医を入れ直す回数は 0。

### 14.6 「次回の目安があり、予約がない患者」の一覧（画面 NV1）

見本 `next-visit-unbooked.html`。業務の組の画面（一覧の型。見出しの行・条件・一覧・選んだ行の帯）。左の行き先の列の名前は「次回の目安・予約なし」（予約一覧の下）。出すのは医師・看護師・医事職員（管理栄養士には列にも出さない。403 を画面で起こさない）。件数は列に出さない（列を出すたびに一覧を読むことになり、監査と負荷が増える）。

- **見出しの行**：「次回の目安があり、予約がない患者　5人（うち目安の日から14日以上過ぎた 2人）　2027/01/30（土）09:10 時点の内容［一覧を読み直す］」。日付は応答の `serverToday`。
- **条件の行**（一覧の上。REQ-605 の5）：1文の要約「条件：患者ごとに、いちばん新しい受診の次回の目安を見て、その受診の日より後に予約（予約済み・来院せず）がない患者を出します。」と、設定の状態の1行、［条件をすべて見る］（開くと `condition.rules` の符号ごとの文。下の表）。
  - 設定あり：「「過ぎた」の印：目安の日から14日以上（医療機関の設定）」
  - 設定なし（`unset`）：「「過ぎた」の印：使っていません（医療機関の設定がありません）」。まとまりを分けず、1つの並びで出す。
  - 読めない（`unreadable`）：注意の知らせ「「過ぎた」の日数の設定を読めませんでした。印を付けずに、全員を出しています。管理者に知らせてください。」（使っていないと同じに見せない）
  - 画面が知らない符号が `rules` にある：誤りの知らせ「画面が知らない条件があります（符号）。管理者に知らせてください。」（条件の文を欠けたまま出さない）

| 符号 | 文 |
| --- | --- |
| `latest_guide_per_patient` | 患者ごとに、いちばん新しい受診の次回の目安を見ます。取り違えで取り除いた目安は除きます。いちばん新しい受診で次回の目安を出さないことにした患者は載りません。 |
| `same_day_set_over_withdrawn` | 同じ日に受診が2つあれば、次回の目安を記録した方を見ます。 |
| `appointment_after_guide_visit_date` | 目安を記録した受診の日より後の予約だけを数えます（同じ日の予約は数えません）。 |
| `noshow_counts_as_booked` | 予約に来なかった（来院せず）予約も、予約があるものとして数えます。 |
| `visited_appointment_not_counted` | 来院した・受診済みの予約は数えません。 |
| `any_appointment_kind` | 予約の種類（診察・検査のみ・栄養指導）は問いません。 |

- **一覧**：設定ありのとき、「目安の日から14日以上過ぎた（2人）」のまとまりを先に、「そのほか（3人）」を後に、同じ表の中のまとまりの見出しの行で分ける（印のない行も隠さない。3.6）。行の順は応答の順。列：区分｜患者ID｜氏名（同じ読みの患者あり・同一人物の疑いの印を2段目に）｜カナ｜生年月日（年齢）｜性別｜次回の目安の日（「21日前」「今日」「あと7日」。`daysPastTarget` から）｜目安を記録した受診（`baseDate`）｜目安の後の受診（`latestVisitAfterGuide`。なければ「―」）｜取り消した予約（「予約 01/09」と2段目に「01/06 取消（患者の都合）」。`cancelled` のときだけ）。
  - 区分は文字で出す：「予約を取らなかった」（`not_booked`）／「予約を取り消した」（`cancelled`）。色だけにしない（UI-4-1）。「過ぎた」の印は区分の上に注意の形で「14日以上過ぎた」（短い言葉。`ui-writing.md` 6.5）。
- **選んだ行の帯**：患者（患者ID・氏名・カナ・生年月日・性別）、2行目に「次回の目安：2026/12/12 の受診 4週後 → 2027/01/09（土） メモあり／なし」「区分：予約を取らなかった」（取り消しなら「区分：予約を取り消した（01/09 の予約を 01/06 に取消。患者の都合）」）「目安の後の受診：2027/01/05」「次回の検査あり：1件／なし」。ボタンは［患者を開く］（既定。Enter）と［次の予約を取る］（14.5。`sourceEncounterId` は行の `encounterId`）。選んだ行は患者ID で持ち、読み直しで行が消えたら選びを外す（`experience-design.md` 5.3 と同じ）。
- **空**：「次回の目安があり、予約がない患者はいません（2027/01/30 09:10 時点）。」（読み込みの失敗と別の見た目。UI-6-10）。**読み込み中**「一覧を読み込んでいます…」。**失敗**「一覧を読み込めませんでした。［一覧を読み直す］」（前の一覧を残すときは、何時時点のものかを出す）。**権限なし**（403）：「この一覧を見る権限がありません。」。
- 行の数の上限は置かない（15節の6）。区画の中でスクロールし、見出しの行・条件の行・選んだ行の帯は留める。

### 14.7 状態ごとの表示（まとめ）

| 状態 | X.指示「次回の目安」 | 確定の帯 | R1 の行（診察終了以降） | AP3 の枠 |
| --- | --- | --- | --- | --- |
| 未記録 | タブ「（未記録）」、前の目安の行、決め方（選ばない） | 未記録（前の目安 … で予約を見ます）／未記録 | 次回の目安：未記録 | 次回の目安：未記録 |
| 入力中 | タブ「（入力中）」、破線の枠 | 注意：入力中（保存していない） | （保存していないので出ない） | ― |
| 保存済み | タブ「（保存済み）」、目安と次の予約の表 | 保存済み（4週後 2027/01/09） | 次回の目安：01/09・予約なし／予約 12/26 | 目安と［目安の日を入れる］ |
| 出さない（`withdrawn`） | タブ「（出さない）」、効き方の文、［目安を記録する］ | 出さない（前の目安 … も見ません）／同じ日の別の受付の「記録」があれば（… で予約を見ます） | 次回の目安：未記録（受付の要約が見分けない。14.4） | 次回の目安：未記録（同じ理由） |
| 取り違えで取り除いた（`mixup`） | 未記録と同じ | 未記録と同じ | 次回の目安：未記録 | 次回の目安：未記録 |
| 読み込み中・読めない | 「読み込んでいます…」／「読み込めませんでした。［読み直す］」 | 「次回の目安：読み込めません」 | 受付一覧の読みの失敗のまま | 枠に「読み込めませんでした」 |
| 同時に別の人が変えた | 14.2 の 409 の文、入力を残す | 読み直した値 | 読み直しで変わる | ― |
| 権限なし | 医師以外には面を出さない | ― | ― | 予約の作成の権限がない職種にはボタンを出さない |

### 14.8 安全の約束に関わる部分（画面の試験に入れる）

- **どの患者・どの受付への操作か**：目安の面は診察画面の見出しの行（対象の患者・受付）の下にあり、面の見出しに受付（本日 09:55 の受付）を出す。患者を切り替えたら、面の入力・保存の後の知らせ・前の目安を捨て、遅れて届いた応答（保存・読み）は開いた回の印で捨てる（#224。HZ-006〜008）。試験：入力中に別の患者を開く → 入力が残らない、送っていた保存の応答が新しい患者の面に出ない。
- **目安から予約**：14.5 の `sourceEncounterId` を必ず送る（試験：R1・NV1 の両方から開いた作成の本文に、押した行の受付 ID が入っている）。409 `appointment-source-patient-mismatch` で何も作られず、入力を変えられない。
- **状態の見せ方**：目安の状態は、タブの名前・面の見出し・確定の帯・R1 の行と帯のすべてで文字で出す（UI-4-1）。「予約なし」と「予約 12/26」、「予約を取らなかった」と「予約を取り消した」は文字が違う。
- **取り除き**：理由の種類に既定を置かず、効き方を前の目安の日付つきで見せ、ボタンの名前を種類で変える（15節の4 の `withdrawn` の選び誤り）。
- **判断を足さない**（10節、ADR-0007）：目安の既定・候補（前回と同じ間隔、処方の日数からの計算など）を出さない。目安の日と予約の日は並べるだけで、差・「早い／遅い」・処方の日数との比べを出さない。一覧の「過ぎた」は医療機関が設定した日数との比べ（事務的な条件）だけ。

### 14.9 実装の後に見て確かめること（画面の確認）

- 1366×768 と 1920×1080 で、見本と並べて撮る：X の面（未記録・入力中・保存済み・出さない）、確定の帯の5つの文、取り除きの窓（2つの種類を選んだ状態）、R1（会計待ちの行の3つの形と帯）、AP3（目安から開いた状態と送った後）、NV1（設定あり・なし・読めない、空）。
- 1366×660 で、X の面の［目安を保存する］が、決め方・数・メモの欄と一緒に、面の区画をスクロールせずに見えるか（見本の 1366×768 では面の下端に近い。収まらなければ、前の目安の行を1行にする・メモの欄を保存のボタンと同じ行にする、で詰める）。
- K-09 を `caseMeter` で数え、5 ／ 1 以下か。CASE-01 の場面6・11 を通して、目安を入れ直す回数が 0 か（12.2）。
- 別の日・別の用件の受診（2つ目の受付）を作り、確定の帯に前の目安の日が出ること、保存・出さないの文に前の目安の日が出ることを確かめる（PR #837 の臨床安全の推奨）。

### 14.10 未決（画面）

1. 「出さない」を、目安を記録していない受付で直接選べるようにするか。今は版の1件目が「記録」だけ（5.2）なので、医師は一度目安を保存してから［目安を取り除く］で「出さない」を選ぶ（2手多く、仮の日付を入れることになる）。予約どおりに来て次回を出さないと決めた受診（3.3 の帰結の表の9行目）で起きる。架空の流れ（CASE-02 の続き）で頻度を見て、要れば版の1件目に `removed`（`withdrawn`）を許す変更を設計担当に頼む（データの形の変更なので ADR-0051 の見直し）。
2. C.予約（`experience-design.md` 5.4）に、目安から開いていないとき（電話で予約を取るとき）にも、その患者の今の目安を出すか。出すには患者ごとの読み（14.1 の `priorGuide` と同じ選び方）が要る。CASE-02 の電話の場面で要るかを見て決める。
3. 一覧 NV1 から電話をかけた結果（つながらない・折り返し待ち）を残す欄は置かない（継続管理 K1・K2 の役割）。NV1 と K1 の行き来は M5-07 で決める。

## 15. 未決事項

1. `accounting.md` の前提3（目安は受付ごとに1つ）の確かめ：CASE-01 の場面6・11 を当てた結果（`case-measurements.md`）で、1回の受診から目安が複数出る形が要ると分かったら、13節の1行目で作り直す。
2. 数える予約の種類：今はどの種類の予約も「後の予約」に数える（3.3）。「次回は診察」の目安の後に栄養指導だけの予約があると、その予約が予約済みのあいだは、診察の予約の取り漏れが一覧に載らない。その予約に来れば（来院・受診済み）数えなくなるので、その受診で新しい目安がなければ一覧に載る（6.7 の2）。載らない期間は「その別の予約の日まで」に限られるが、別の予約が目安の日より後なら、目安の日を過ぎても載らない。目安に予約の種類を持たせるか（13節）と一緒に、架空の流れで困るかを見て決める。残る危険として 4 の危険事象に書く。
3. 古い目安の日で予約を取った・目安と大きく外れた日で予約を取ったときの知らせ（9節）：今は画面で並べて見せるだけ。架空の流れで見落としが出たら、一覧の行に差を足す。
4. 危険事象（`hazards.md` に実装の PR で HZ-5xx として足す）：
   - 「別の患者の画面で目安を入れる」→ 6.1・NV-4（パスの受付と本文の患者のずれ）と、14節の開いている患者の切り替えの仕組み（HZ-006〜008、#224）と画面の試験。限界：画面ごと別の患者を開いて入れた目安は API では止まらず、気づいた後に `mixup` で取り除くしかない。取り除くときに `withdrawn` を選び誤ると、その患者の前の受付の目安に戻らず一覧から外れる（14節で理由の種類を既定なしで選ばせ、効き方を見せる）。
   - 「目安から別の患者で予約を取る」→ 6.6・NV-13・画面の試験（HZ-204）。
   - 「一覧の行・受付一覧の `nextAppointment` が別の患者の事実と組み合わさり、別の患者に電話する・予約があると見誤って帰す」→ 6.5・6.8 の患者ID を鍵にした組み合わせ、NV-18・NV-19（HZ-010 に結び付ける）。
   - 「予約を取り消して取り直していない患者が一覧から漏れる」→ 6.7 の2・NV-7（HZ-202 にも結び付ける）。
   - 「予約なしで受診した別の用件の受診で、定期の受診の取り漏れが見えなくなる」→ 3.3・NV-10（判定に使わないことで防ぐ。HZ-216 と同じ型）。
   - 「目安の日より前に済んだ別の用件の予約（来院・受診済み）で『予約あり』になり、その後の予定の受診の取り漏れがずっと一覧に載らない」→ 6.7 の2（来院・受診済みを数えない）・NV-8・NV-9（HZ-202・HZ-216）。
   - 「同じ日の別の受付の `withdrawn` が、別の医師の『記録』の目安を打ち消す」→ 6.7 の1（同じ日は「記録」を先に選ぶ）・NV-10。残る危険：**別の日**の受付で別の医師が自分の目安を `withdrawn` にすると、前の日の別の医師の目安にも戻らず一覧から外れる（`withdrawn` は患者ごとの「次回なし」の意味のため）。14節の一文で効き方を見せることで防ぐ。架空の流れで繰り返し起きると分かったら、`withdrawn` の効く範囲（受付の診療科など）を比べ直す（ADR-0051 の見直す条件）。
   - 「別の種類の予約で、診察の予約の取り漏れが一覧に載らない」→ 15節の2（残る危険。その予約が予約済みのあいだ）と、14節の `nextAppointment` の日・種類の表示。
   - 「予約を取った後に医師が目安を早めても、予約は前の日のまま『予約あり』で一覧に載らず、誰も気づかない」→ 残る危険。14節で、医師が目安を保存した後に `nextAppointment` の日・種類を並べて見せる。予約を取る側では 9節の3行目（予約の後の読み直し）。
   - 「目安の後の予約に来なかった（来院せず）だけの患者が、本体のどこにも出ない」→ 残る危険（REQ-512 の4 の決定どおり）。拾い手の C1（`care-followup.md` 6.3）は既定では使わず M5 もまだない。予約日を過ぎて未処理の一覧は予約済みだけを出す。設定で C1 を使うか、M5 ができるまで、ここは拾われない（HZ-201・HZ-202 に結び付ける）。
   - 「目安を入力したが保存せずに記録を確定し、目安なしのまま進む（一覧にも載らない）」→ 14節の確定の帯の「入力中（保存していない）」「未記録」。
   - 「別の日・別の用件の受診（かぜの内科など）で、確定の帯の『未記録』を埋めようとして目安を保存する・『出さない』にし、前の日の糖尿病内科の目安が一覧の元でなくなる（取り漏れが一覧から消える）」→ 14.2・14.3（「未記録」を注意の形にせず、前の目安の日と「記録しなければ前の目安で予約を見ます」を帯と面に出す。保存・出さないの文に、打ち消される前の目安の日を出す。読みは 14.1 の `priorGuide`）。HZ-202・HZ-216 の型（PR #837 の臨床安全の推奨）。
   - 「本体の一覧と M5-07 の抽出が違う規則で判定する」→ 11節（M5-07 の受入条件で守る）。
   - 「設定のない既定のままで、過ぎた患者が目立たない」→ 3.6（一覧には全員出る。強調だけがない）。
5. 処方の日数と目安の食い違い（28日分の処方で8週後の目安など）の知らせ：診療の判断に当たりうるので作らない（4.4、10節）。要るなら臨床安全の担当と ADR-0007 に照らして別に決める。
6. 一覧の行数の上限・ページ分け：診療所の規模（数百〜数千人）では1回で返せると見込む【推測】。M4 の架空のデータの規模で応答の時間を測り、要れば足す。
7. 申し送り（PM へ）：REQ-512 の4 の「取り消していない予約（来院せずを含む）」に、来院・受診済みの予約は受診として扱い数えないこと（3.3 の読み替え）を書き足す（要求の書き足し。区分2）。M5-07（#561）の受入条件に「6.7 の帰結の表を抽出の試験に写し、本体の一覧と同じ答えになることを確かめる」「FHIR の表し方は 11節の比べを踏まえて決める」を入れる。体験の設計の X.確定の帯（277行）・K-06（387行）の「次回の目安の下書き」は、14節を書くときに ux-designer が直す（#539 の画面の設計で直した。14.3）。
