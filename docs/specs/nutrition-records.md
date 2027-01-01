# 栄養指導の記録（構造・データ・API）

- チケット：#538（M3-09、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：**ADR-0053**（この設計メモで決めた、記録の種類の足し方・依頼への結び付け方・依頼の取消との関係・未読の持ち方・管理栄養士の一覧の閉じ方）。従うもの：ADR-0023（ロックの順）、ADR-0024（記録・下書き・確定した版の表）、ADR-0037（取消・破棄の追記だけの表）、ADR-0042（依頼は Orders、管理栄養士の一覧は Orders が読む、権限は REQ-701 の表を変えない）、ADR-0052（口の識別子は Records の側の専用の型）
- 形の元：`docs/specs/visit-flow.md`（5.2・6.2・6.3。以下「VF メモ」）、`docs/specs/record-corrections.md`（以下「RC メモ」。#422 の訂正・取消・破棄・版）、`docs/specs/record-addenda.md`（以下「追記メモ」。種類を足して同じ表を通す前例）、`docs/specs/lab-orders-and-nutrition-requests.md`（以下「依頼メモ」。#537）、`docs/specs/lab-results-review.md`（以下「確認メモ」。版を指す既読・取消の知らせの前例）。書いていないこと（共通の表の決まり、冪等キー、`expectedRevision`、拒否の記録）はこれらのとおり
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-09 と3節の共通の受入条件、REQ-306 の1〜5、REQ-412 の3、REQ-701（栄養指導の記録の行、医師の記録の行）、CASE-01 の場面8・CASE-01-R8・CASE-01-S4
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）がこの設計メモに節を足す（15節）。ここでは画面が使う API とデータの形と、画面の節に必ず入れることを決める

## 1. 目的と利用場面

管理栄養士が、医師の依頼（#537）を受けて行った栄養指導を、依頼に結び付けて記録し、確定する。確定すると、依頼した医師に「栄養指導の記録あり（未読）」と分かる。CASE-01 の場面8（10:40、管理栄養士A、個別 30分）と R8 を満たす。

| 誰が | いつ・どんな状況で | 何をする |
| --- | --- | --- |
| 管理栄養士（栄養指導室か診察室の隣。ノートPC 1366×768。患者の前で話を聞きながら、または指導の後にまとめて書く。キーボード中心） | 一覧（依頼メモ 6.8）から患者を選び、受け付けた依頼を見て指導した | 依頼を選んで（または「依頼なし」で）記録を作り、指導の日時・時間（分）・形・内容を書いて確定する。誤りに気づいたら理由つきで訂正する。別の患者に書いたら理由つきで取消す |
| 管理栄養士 | 指導の前に、前回の栄養指導の記録・体重の経過・HbA1c を見る | 時系列（REQ-302）で栄養指導の記録を職種「管理栄養士」で読む。体重・身長は予診（REQ-106）の形で記録し、時系列で読む（REQ-306 の4。3.7） |
| 医師（依頼した医師。診察の合間、次の診察の前） | 自分が出した依頼の記録が確定した | 未読の一覧と、依頼の一覧で「栄養指導の記録あり（未読）」に気づき、記録を開いて読み、「読んだ」にする。訂正されたら「訂正あり（未読）」でもう一度気づく。読んだ記録が取消されたら知らせで気づく |
| 医師・看護師（依頼していない職員） | 患者の経過を見る | 時系列で栄養指導の記録を読む（REQ-701 の「閲」） |
| 医事職員 | ― | 記録の中身は見ない（REQ-701 の ×）。会計連携に入れるのは M3-14 |

危ないこと（12節で危険事象の案にする）：

- 別の患者の依頼に記録を結び付ける、別の患者の受付に記録を書く（共通の【患者の照合】、HZ-006・007 の形）
- 取消した依頼（別の患者に出したもの）の中身で指導・記録する（依頼メモ 15節の5）
- 受け付けた依頼が、記録のないまま管理栄養士の一覧から消え、指導が漏れる（HZ-512 の「まだ確かめていないこと」）
- 依頼した医師が記録の確定・訂正・取消に気づかない
- 管理栄養士が医師の SOAP を書く・確定する、医師が栄養指導の記録を書く（職種と記録の種類の取り違え）
- 栄養指導の記録が医師の SOAP として扱われる（受付が「診察終了」に進む、会計連携の「確定した記録」に数えられる、医師の受付の記録の一覧に SOAP として出る）
- ソフトが献立・指導の方針を作る（[R-SaMD] F-30。CASE-01-S4）

範囲の外（作り直しなしに足せる形にする。13節）：栄養指導を会計連携の中途データに入れる（M3-14）、受付の状態「栄養指導中」（REQ-107 の3）、栄養指導だけの受診の受付の進め方（14節の5）、テンプレート（M3-18。#1126 で画面から呼び出せるようにした。15.5）、受付なしの栄養指導の記録、代行入力（REQ-307）、栄養指導の記録への追記・書き直し、O欄への引用を栄養指導の記録で使うこと（ADR-0052 は医師の SOAP だけ）、FHIR への変換。

## 2. 関連する要求と、満たす場所

| 要求・受入条件 | 満たす場所 |
| --- | --- |
| REQ-306 の1（依頼に結び付く。依頼のない記録も書けて「依頼なし」と出る） | 5.2 の `nutrition_request_id`（NULL 可）、6.1、7.1・7.4 の `nutritionRequest`（NULL なら画面は「依頼なし」） |
| REQ-306 の2（指導の日時・時間（分）・形・内容） | 5.3（日時は既存の `clinical_at`、時間・形は新しい列、内容は4欄）、6.3 |
| REQ-306 の3（管理栄養士が確定。依頼した医師の画面で「記録あり（未読）」） | 3.3（別の口と権限）、6.3、3.5・5.4・6.6・7.3 |
| REQ-306 の4（体重・身長は REQ-106 と同じ形で記録し、時系列で使う） | 3.7（予診の身長・体重の範囲をそのまま使う。新しい表を作らない） |
| REQ-306 の5・CASE-01-S4（献立・推奨をソフトが作らない） | 4.4、6.1 の手順7（空の下書き。時間・形にも既定を置かない） |
| REQ-412 の3（記録が確定すると依頼した医師に分かる） | 3.5、6.6、7.3 |
| REQ-701（管理栄養士は医師の SOAP を書けず確定できない。医師は栄養指導の記録を読める） | 3.3、8節。看護師も読める（「閲」） |
| M3-09：共通の【患者の照合】（記録を依頼に結び付けるときに、記録の患者と依頼の患者を照らす） | 6.0・6.1 の手順5。画面の側は 15節 |
| M3-09：訂正・取消・版は医師の記録と同じ（#422 の形） | 3.1（同じ表・同じ DB の守り）、6.4 |
| M3-09：受け付けた依頼のうち記録のないものは、受け付けた日の後も一覧に残る | 3.6、6.8 の (b) |
| M3-09：取消した依頼には記録を結び付けられない（409）。受け付けた後に取消した依頼は、記録を書き始める前に一覧と依頼の画面で「取消」と分かる | 6.1 の手順5（409 `nutrition-request-cancelled`）、3.4（記録のある依頼は取消せない）、6.8 の (d)、7.6 |
| CASE-01-R8（依頼と、それに結び付いた確定した記録（日時・時間・形・内容・記録した管理栄養士）が残り、医師Aの画面で記録があると分かる） | 5.2〜5.4、6.6、7.3。11.2 で通す |
| 共通の受入条件：M3 で増えたデータを #274 の範囲に | 10節 |

## 3. 比べた案と選んだもの

### 3.1 記録の種類の足し方（ADR-0053 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. ADR-0024 の記録・下書き・確定した版の表（`records.clinical_record`・`record_draft`・`record_version`）に、種類 `nutrition_guidance` を足す。内容は既存の4欄、指導の日時は既存の `clinical_at`、時間（分）と形は下書きと版に NULL 可の列を足し、「栄養指導の記録の版には必ずあり、ほかの種類の版には必ずない」を版の追加のトリガーで守る | VF メモ 10.4 と ADR-0024 が見込んだ形。#422 の守り（版の表の権限、書き手への複合の外部キー、取消・破棄の追記だけの表、勧告ロック、理由の CHECK）がそのまま当たり、訂正・取消・版の閲覧・書き出しを作り直さない。追記（#548）が同じ形で種類を足した前例があり、種類で分ける既存の照会は新しい種類を拾わない（4.3） | 採る |
| B. 栄養指導の記録だけの表（記録・下書き・版・取消・破棄）を Records に作る | 訂正・取消・破棄・版の閲覧・書き出しの手順と DB の守りを複製する。#422 の守りの直しが2か所に要る | 採らない |
| C. 時間・形を、版と1対1の別の表に持つ | 「栄養指導の版には必ず1行ある」を外部キーで書けず（版の行の後に入れる行の有無）、遅延のトリガーが要る。下書きの側にも別の表が要る | 採らない |
| D. 版の表に種類の写しの列を足し、時間・形の有無を CHECK で守る | 既存の版の行（医師の SOAP と追記）に種類を書き込む移行が要り、確定した版を書き換えない約束（ADR-0024）に反する | 採らない |

内容の欄：栄養指導の記録も SOAP の4欄（`subjective`・`objective`・`assessment`・`plan`）に書く。全部が空の確定を拒む既存の CHECK（`ck_record_version_not_all_blank`）をそのまま当てる。【推測】栄養指導の記録は SOAP の形で書くことが多い（栄養管理の記録の一般的な書き方）。1つの自由記述で足りると分かったら、画面だけで1欄に見せる（DB は変えない。追記メモ 3.1 と同じ逃げ道）。P 欄に書くのは管理栄養士で、ソフトは何も入れない（4.4）。

### 3.2 依頼への結び付け方と【患者の照合】（ADR-0053 の決定2）

Records は Orders を参照できない（依存の向き `Reception ← Records ← Orders`。ADR-0036）。依頼の行は Orders の表にある。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 記録の行（`clinical_record`。変えない行）に依頼の ID と依頼した医師の写しを持つ。結び付けは記録を作るときだけ決め、後から変えない。依頼の患者・状態は、Records が定め Orders が実装する口 `INutritionRequestLinks` で、ロックの下で読んで照らす（6.1）。DB では Records の中の守り（列の組の CHECK、既読の行の外部キー）だけを置き、モジュールをまたぐ照らしは取り込みでも Orders が確かめる（10節） | 依存の向きのとおり。依頼した医師は依頼の行で変わらない値（依頼メモ 5.5）なので、写しが食い違うことはない。写しがあるので、医師ごとの未読の一覧が Records の1つの照会で引ける（3.5）。結び付けを変える操作がないので、誤った結び付けは取消して書き直すだけで、版をまたいで結び付け先が変わる読み違いが起きない | 採る |
| B. `records` から `orders.nutrition_request` へ DB の外部キー `(tenant_id, nutrition_request_id, patient_id)` を張る | 患者の一致を DB で守れる。しかし Records のスキーマが Orders のスキーマに依存し、移行の順と依存の向きが逆になる（ADR-0002 の「他のモジュールの表を直接触らない」） | 採らない |
| C. 結び付けを Orders の表（依頼ごとの「記録の結び付け」）に持つ | 記録の作成（Records）から Orders に書く口が要り、依存の向きに逆らう（ADR-0042 の決定2 が B を採らなかった理由と同じ） | 採らない |
| D. 結び付けを下書き・版の列にし、訂正で変えられるようにする | 版ごとに結び付け先が違いうる。「医師Aの依頼の記録」が訂正で医師Bの依頼に移ると、未読・一覧の意味が変わる。誤りは取消して書き直せば足りる | 採らない |

照らすこと（6.1 の手順5。どれもロックの下で読み直す）：

1. 依頼が見える（別の医療機関の依頼は存在しないのと同じ 404）。
2. **依頼の患者が、記録の受付の患者と同じ**（違えば 409 `nutrition-request-patient-mismatch`。何も書かず、拒否の記録。取り違えの未遂）。
3. 依頼に今の確定版がある（下書きだけの依頼は 409 `nutrition-request-not-finalized`）。
4. 依頼に取消の行がない（409 `nutrition-request-cancelled`。M3-09 の受入条件）。
5. 依頼を受け付けてある（409 `nutrition-request-not-accepted`）。受け付けた管理栄養士でなくても結び付けられる（受け付けた人が休みでも指導できる。依頼メモ 15節の4 の「受け付けの取消」はこれで要らないと考え、作らない）。
6. 依頼の受付の診療日が、記録の受付の診療日以前（409 `nutrition-request-after-guidance`。指導より後に出た依頼に結び付けない）。

1つの依頼に、記録を複数結び付けてよい。【推測】外来栄養食事指導は初回の月に2回まで算定でき（`representative-cases.md` の [P-栄養指導]【要確認】）、1つの依頼で2回指導することがありうる。依頼ごとに1つに限ると、2回目は「依頼なし」になり、医師に分からない。

**ロック**：記録の作成は、記録の受付と依頼の受付の2つの受付の行をロックする。ADR-0023 の決定5（受付の行 → 自分の行 → 監査）に、「受付の行を2つ取るときは `EncounterId` の小さい順」を足す（ADR-0053 の決定2）。依頼の取消・受け付け（依頼メモ 6.7・6.9）は依頼の受付の行をロックするので、結び付けと取消・受け付けは同じ行で1件ずつになる。

### 3.3 管理栄養士の確定の認可（ADR-0053 の決定1の一部）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 栄養指導の記録の書く操作を別の API（`/api/nutrition-records/…`、`/api/encounters/{id}/nutrition-records`）にし、入口を `record.nutrition.write` にする。医師の記録の API（`/api/records/…`）は今のまま `record.physician.write`。中の手順は同じ部品を種類を渡して使い、どちらの API も記録の種類が自分の種類でなければ 404（別の医療機関と同じ本文）にする | 入口の操作で職種が決まり、「データを読んでから権限を決める」入口を作らない。管理栄養士が医師の API を呼ぶと、記録を読む前に 403 になり拒否の記録が残る（REQ-701 の5）。医師が栄養指導の API を呼んでも同じ | 採る |
| B. 今の `/api/records/…` を共通にし、入口は2つの操作のどちらかにして、記録の種類を読んでから要る操作を確かめる | 種類の確かめを1か所でも書き漏らすと、管理栄養士が医師の記録を確定できる（書き手の確かめが最後の守りになるだけ） | 採らない |

- 新しい操作の識別子は足さない。`PermissionTable` の既存の行 `record.nutrition.write`（医師・看護師は閲、管理栄養士○、医事職員・管理者×）をそのまま使う（REQ-701 の表、`Req701Table` の写しは変えない）。
- 書き手だけが下書きを保存・確定でき、訂正・取消・破棄も書き手だけ（RC メモの決まりのまま。管理栄養士どうしでも他人の記録は直せない）。DB の守り（書き手への複合の外部キー、`CHECK (finalized_by = author)`、`CHECK (voided_by = author)`）がそのまま当たる。
- 職種そのものは DB では確かめない（今の医師の記録と同じ）。取り込みは時点の職種で確かめる（10節）。

### 3.4 依頼の取消と、結び付いた記録（ADR-0053 の決定3。依頼メモ 15節の5）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 生きている栄養指導の記録（RC メモ 4.2 の「生きている」：破棄していない確定前の下書きがあるか、確定した版があり取消していない）が結び付いた依頼は、取消を 409 `nutrition-request-has-records` で止める。管理栄養士が先に記録を破棄・取消してから、医師が依頼を取消す | 取消の行は依頼ごとに1つのまま。「取消した依頼に生きた記録が結び付いている」形ができないので、記録の側は依頼の取消を見ずに済む（記録を作るときだけ照らす）。追記メモ 3.3 の V1 と同じ形 | 採る |
| B. 取消を許し、記録に「依頼は取消」と出す | 記録が正しいか（指導は本当にその患者に行われたか）を誰も判断しないまま残る。時系列・未読・会計連携（M3-14）のすべてで依頼の取消を読む必要がある | 採らない |
| C. 依頼の取消で、結び付いた記録も取消す | 記録の取消は書き手だけ（ADR-0037）に反する | 採らない |

残る危険：記録の書き手（管理栄養士）が不在だと、依頼を取消せない。指導が済んだ後の依頼の取消は害が小さい（管理栄養士の一覧からは消えている）と考え（ただし同じ不在で、別の患者に書いた記録も取消せない。HZ-124 の型。12節の (h)）、RC メモ 15節の3 の見直す条件（書き手以外に取消を広げる）に足す。

### 3.5 「栄養指導の記録あり（未読）」の持ち方（ADR-0053 の決定4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. Records に、依頼した医師が読んだ版を指す追記だけの行（`records.nutrition_record_read`）を持つ。未読は列に持たず、「今の確定版に、依頼した医師の既読の行がない」で読むときに決める。訂正で新しい版ができると、また未読になる（前の版を読んでいれば「訂正あり（未読）」）。読んだ記録が取消されたら、取消の知らせの既読（`records.nutrition_record_void_ack`）を持つまで知らせを出す | 確認メモ 5.4・5.5（版を指す確認、取消の知らせの既読）と同じ形。既読の行の外部キーで「依頼した医師だけ」「同じ記録の確定した版だけ」を DB で守れる。記録を開いただけでは既読にしない（明示の操作） | 採る |
| B. 依頼の側（Orders）に「記録を見た」を持つ | 読むのは記録の版で、版は Records にある。版を指す外部キーが張れない | 採らない |
| C. 記録を開いた閲覧の記録（監査）から未読を決める | 監査の連鎖を状態の照会に使うことになり、閲覧の記録の形（REQ-704 の2：中身の列を持たない）と合わない | 採らない |
| D. 1つの記録に1つの既読（版を指さない） | 訂正の後に未読へ戻す規則が、時刻の前後の比べになる（確認メモ 3.1 の C を採らなかった理由と同じ） | 採らない |

- 未読を出すのは**依頼した医師だけ**（REQ-306 の3・REQ-412 の3）。依頼のない記録は誰の未読にもならない。ほかの医師も記録は読めるが、既読の操作はできない（403。DB の外部キーも拒む）。
- 未読は何も止めない（診療・会計の操作を妨げない）。
- 状態（医師ごと）：`unread`（未読）、`unread_corrected`（訂正あり（未読）。前の版を読んでいる）、`read`（既読）、`voided_unacknowledged`（取消（未確かめ）。どれかの版を読んだ後に取消された）、`voided`（読む前に取消された。知らせを出さない）。確定前の下書きだけの記録は対象外（医師には「記録中」とだけ出す。7.6）。

### 3.6 管理栄養士の一覧の閉じ方（ADR-0053 の決定5。依頼メモ 6.8 の2 を置き換える）

依頼メモ 6.8 の2 は、受け付けた依頼を受け付けた日だけ出す。M3-09 の受入条件は、記録のない受け付け済みの依頼を後の日も出すこと、受け付けた後に取消した依頼を記録の前に「取消」と分かるようにすることを求める。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 受け付けた依頼は、生きている確定した栄養指導の記録が結び付くまで、日付によらず出す（記録中の下書きがあれば「記録中」）。受け付けた後に取消した依頼は、管理栄養士が「取消を確かめた」と記録する（`orders.nutrition_request_cancellation_ack`）まで、日付によらず「取消」の印で出す | 指導が終わるまで依頼が見え続け、取消は確かめた人と時刻が残る。閉じる条件が事実（記録の版・確かめの行）だけで決まる | 採る |
| B. 受け付けた後に取消した依頼は、取消した日だけ出す | 後日の予約の日に、受け付けた管理栄養士が覚えていた依頼の中身で指導しうる（依頼メモ 15節の7 の3つ目の危険） | 採らない |
| C. 一定の日数だけ出す | 日数の既定は根拠がなく、過ぎると黙って消える | 採らない |

取消の確かめは、確かめた後も依頼を開けば「取消」と読める（依頼の取消の行は残る）ので、軽い操作（確かめの窓なし）でよい（`lessons.md` の「確かめたと記録する操作の重さ」）。画面の節で決める。→ #752 の設計で、**確かめの窓を出す**と決めた（依頼メモ 14.5）：記録すると一覧から出なくなり、引き受けた別の職員の一覧からも消え、元に戻せないため。

### 3.7 体重・身長（REQ-306 の4）

予診（`preinterview.md`。ADR-0043）の管理栄養士の範囲（身長・体重の標準の項目だけ、`preinterview.record.height_weight`）を、そのまま使う。栄養指導の記録に測定値の欄を作らない。理由：同じ患者・同じ日の体重を2か所に持つと二重の正本になり（ADR-0003 の「二重の正本を持たない」と同じ考え）、時系列・引用（M3-06）・療養計画書（M3-20b）が2か所を読むことになる。予診は受付に結び付くので、栄養指導の記録と同じ受付に記録できる。画面の節で、栄養指導の記録の画面から予診の身長・体重を記録できる入口を置くかを決める（15節）。

## 4. モジュールと責任

### 4.1 変えるモジュール

| モジュール | 変えること |
| --- | --- |
| Records | 記録の表の列・CHECK・トリガー（5.2・5.3）、新しい2つの表（5.4）、栄養指導の記録の API（7.1〜7.3）、時系列・版の閲覧に栄養指導の項目（7.4）、口 `INutritionRequestLinks` の定義と起動時の確かめ、公開の読み `INutritionRecordFacts`（4.2）、種類で分ける既存の照会の確かめ（4.3）、書き出し・取り込み（10節） |
| Orders | `INutritionRequestLinks` の実装、依頼の取消の手順（6.5）、管理栄養士の一覧の規則（6.8）、依頼の読みに記録の要約（7.5・7.6）、結び付けられる依頼の読み（7.6）、取消の確かめの表（5.5）と API、取り込みの確かめ（10節） |
| Reception・BillingLink | 変えない（4.3）。#1126 で、Reception の `IEncounterDirectory` に患者の期間の受付の読みを1つ足す（7.7） |
| 画面 | 15節（ux-designer） |

依存の向き（`Kernel ← … ← Reception ← Records ← Orders ← BillingLink`）は変えない。

### 4.2 公開する型・口

| 口・型 | 定める | 実装する | 中身 | 登録がないとき |
| --- | --- | --- | --- | --- |
| `NutritionRequestRef`（`readonly record struct`、`IGuidIdentifier`） | Records | ― | Records の側の依頼の識別子（ADR-0052 の「口の識別子は Records の側の専用の型」）。Orders は自分の `NutritionRequestId` と口の境界で相互に変える | ― |
| `INutritionRequestLinks` | Records | Orders | `Task<NutritionRequestLinkInfo?> GetAsync(NutritionRequestRef, CancellationToken)`。`NutritionRequestLinkInfo(PatientId Patient, EncounterId Encounter, DateOnly ServiceDate, StaffId RequestedBy, bool HasCurrentVersion, bool Cancelled, bool Accepted)`。見えなければ null。中身（目的など）は返さない。作業の単位のトランザクションの中で呼ぶ（ロックは呼ぶ側が先に取る。6.1）。#1126 で、表示のための読み `GetFinalizedAtAsync`（依頼の確定の日時。まとめて）を足す（7.7） | 起動を止める（なければ照合なしに結び付けてしまうため） |
| `INutritionRecordFacts` | Records | Records | Orders（と後の BillingLink）が使う読み。`GetByRequestsAsync(IReadOnlyCollection<NutritionRequestRef>, StaffId? viewer, ct)` → 依頼ごとに `NutritionRequestRecordSummary(bool HasLiveRecord, bool HasLiveFinalizedRecord, int OpenDraftCount, IReadOnlyList<NutritionRecordSummaryItem> Finalized)`、`NutritionRecordSummaryItem(RecordId, int VersionNumber, StaffId Author, DateTimeOffset FinalizedAt, DateTimeOffset ClinicalAt, NutritionRecordReadState? ReadStateForViewer)`（`viewer` が依頼した医師のときだけ値。ほかは null）。`ListRequestsFinalizedOnAsync(DateOnly, ct)`（その日（Asia/Tokyo）に確定した生きている記録の依頼）。中身（4欄）は返さない。#1126 で `viewer` を2つの役に分け、要約に取消した記録と下書きの内訳を、口に患者ごとの自分の下書きの読みを足す（形は 7.7） | ― |
| `NutritionRecordReadState` | Records | ― | 3.5 の5つの状態の列挙 | ― |

- Orders の `NutritionRequestsEndpoints` などは `INutritionRecordFacts` を Records の公開の型として使う（依存の向きのとおり）。
- `INutritionRequestLinks` の起動時の確かめは、既存の `IEncounterOpenOrderDrafts` と同じ置き場所（宿主か Records の側）に置く。

### 4.3 種類で分ける既存の場所（新しい種類を拾う・拾わないを1つずつ決める）

`lessons.md` の「状態の値を足して、状態で分ける処理が漏れる」（予診の PI-08 と同じ形）。実装の PR は `record_type`・`RecordCodes`・`RecordKinds` を grep して、下の表にない場所があれば足す。試験 NG-12 は、種類の一覧（`RecordCodes` の全部）と下の表を照らす。

| 場所 | 栄養指導の記録の扱い |
| --- | --- |
| `IEncounterProgress.RecordFinalizedAsync`（VF メモ 6.2 の手順7） | 呼ばない（管理栄養士の確定で受付を「診察終了」に進めない） |
| 記録の確定の `IEncounterOpenOrderDrafts`（処方・指示の下書きで止める） | 確かめない（医師の下書きで管理栄養士の確定を止めない） |
| `IEncounterRecordPresence`（`LiveRecords`。受付の取消を止める） | 数える（生きている栄養指導の記録のある受付は取り消せない）。#1126 で、種類の符号を `nutrition_record` に分ける（A5、7.7。止める条件の全体は変えない） |
| `IEncounterRecordFacts`（会計連携の確定した記録の件数・時刻・変化） | 数えない（`physician_soap` だけの今のまま。M3-14 で栄養指導の送信を決める。→ #543 で決めた：数えないまま、送信は `INutritionRecordFacts` の別の読みで行う。`billing-medical-data.md` 12.3 の8） |
| `IEncounterRecordStateSource`（受付一覧の「記録はすべて取消」） | 数えない（今のまま） |
| `GET /api/encounters/{id}/records`（医師の受付ごとの記録の一覧。医師だけ） | 出さない（医師の種類だけに絞る。今の照会が種類で絞っていなければ絞りを足す） |
| 時系列（`RecordKinds.ProfessionByType`） | `nutrition_guidance` → `dietitian` を足す（7.4） |
| 版の一覧と中身（RC メモ 7.3） | 出す（栄養指導の項目を足す。7.4） |
| 書き直しの写す元（RC メモ 6.4） | 写す元にしない（候補を `physician_soap` に絞る。写す元の種類が違えば今の 400） |
| 追記の元（追記メモ 5.3 のトリガー） | 元にしない（既存のトリガーが `physician_soap` 以外を拒む） |
| 引用（ADR-0052） | 使わない（栄養指導の下書きの保存は引用を受けない） |
| `IFhirInterchangeRecordReads`（FHIR の往復変換） | 返さない（照会を種類で絞る。知らない種類で例外にしない） |
| 記録の作成の `open-draft-exists`（同じ職員・同じ受付・同じ種類） | 今のまま（種類が違えば医師の下書きと別） |
| 確定の `clinical-at-outside-service-date` | 当てる（指導の日時は受付の診療日の中） |
| `INutritionRecordFacts.ListForBillingAsync`（会計連携の送る栄養指導の明細と下書きの数。#543、`billing-medical-data.md` 12.5） | `nutrition_guidance` だけを読む（医師の記録・追記は拾わない。HZ-519。試験 LN-04 で、同じ受付の医師の確定した SOAP が明細・下見に混ざらないことを確かめる） |
| `INutritionRecordFacts.GetEncounterFactsManyAsync`（会計連携の印の今の版の集まり・取消した記録。#543、12.7） | `nutrition_guidance` だけを読む（医師の記録の確定・訂正・取消で栄養指導の部分の印を出さない） |

### 4.4 持たないもの（[R-SaMD] F-30、REQ-306 の5、CASE-01-S4）

- 記録の欄の既定の文・候補・自動の挿入（献立・エネルギー量・指導の方針）。作成した直後の下書きは4欄とも空。サーバーは文字を検証（長さ・制御文字）して保存するだけ。
- 指導の時間・形の既定値。どちらも管理栄養士が選ぶ（作成の時点では NULL。既定を置くと、選ばずに確定した誤りが見えなくなる。依頼メモ 4.4 と同じ向き）。
- 依頼の中身を記録の欄に写すこと（依頼の目的・注意点は画面で並べて見せるだけ）。写すと、医師の書いた方針が管理栄養士の記録として確定する。
- テンプレート（M3-18、#547）は栄養指導の記録に使える（医療機関か本人が作った文を、本人が選んで入れるだけ。作成した直後の下書きが空であることは変えない。`record-templates.md` 3.5）。

## 5. データモデル

`records` スキーマと `orders` スキーマ。共通の決まりは VF メモ 5節・RC メモ 5節（`tenant_id` を先頭にした一意・外部キー、行単位のセキュリティ（FORCE）、`NO ACTION`、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`）。既存の表の変更は所有者の移行ファイルで行い、既存の行（医師の SOAP と追記）は新しい列の NULL で新しい CHECK を満たす。確定した版・記録・取消・破棄の行を書き換えない（列の追加は既定値なしの `ALTER TABLE … ADD COLUMN`）。

### 5.1 表の一覧と権限

| 表 | 性格 | `zero_app` の権限 | 変更 |
| --- | --- | --- | --- |
| `records.clinical_record` | 確定版・保存期間あり | SELECT、INSERT | 列と CHECK を足す（5.2） |
| `records.record_draft` | 保存期間あり（下書き） | SELECT、INSERT、UPDATE | 列を足す（5.3） |
| `records.record_version` | 確定版・保存期間あり | SELECT、INSERT | 列を足し、トリガーに分岐を足す（5.3） |
| `records.record_voiding` | 確定版・保存期間あり | SELECT、INSERT | 一意を足す（5.4 の参照先） |
| `records.nutrition_record_read` | 確定版・保存期間あり | SELECT、INSERT | 新しい（5.4） |
| `records.nutrition_record_void_ack` | 確定版・保存期間あり | SELECT、INSERT | 新しい（5.4） |
| `orders.nutrition_request_cancellation`・`orders.nutrition_request_acceptance` | 確定版・保存期間あり | SELECT、INSERT | 一意を足す（5.5 の参照先） |
| `orders.nutrition_request_cancellation_ack` | 確定版・保存期間あり | SELECT、INSERT | 新しい（5.5） |

- 性格 `finalized` の表が3つ増えるので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。追記だけの表の一覧（`RecordsModule.AppendOnlyTables`・`OrdersModule.AppendOnlyTables`。`DatabaseRoleGuard` の7）と、医療機関で分ける表（`IsolatedTables`）に足す。

### 5.2 `records.clinical_record`

| 変更 | 内容 |
| --- | --- |
| `ck_clinical_record_type` の置き換え | `record_type IN ('physician_soap', 'physician_addendum', 'nutrition_guidance')` |
| `nutrition_request_id`（新しい列、`uuid`） | NULL 可（NULL は「依頼なし」）。`CHECK (nutrition_request_id IS NULL OR record_type = 'nutrition_guidance')` |
| `nutrition_requested_by`（新しい列、`uuid`） | NULL 可。依頼した医師の写し（依頼の `author`。依頼の行は変わらないので食い違わない）。`CHECK ((nutrition_request_id IS NULL) = (nutrition_requested_by IS NULL))` |
| 一意（新しい） | `UNIQUE (tenant_id, id, patient_id, nutrition_requested_by)`（既読・取消の確かめの外部キーの参照先。`nutrition_requested_by` が NULL の行は参照されない） |
| 索引（新しい） | `(tenant_id, nutrition_request_id)`（依頼から記録を引く。4.2）、`(tenant_id, nutrition_requested_by)`（医師ごとの未読。7.3） |

- 依頼の患者が記録の患者と同じこと・依頼が受け付け済みで取消していないことは、モジュールをまたぐので DB では守らない（3.2 の B を採らない）。6.1 のロックの下の照らしと、取り込みの Orders の確かめ（10節）で守る。
- `lessons.md` の「CHECK は OR の片方が NULL で素通りする」：上の2つの CHECK は、`record_type` が非NULL・`nutrition_request_id` の NULL を明示して比べる形なので、NULL の行で素通りしない。試験 NG-1 で NULL の組を一時表に当てて確かめる。

### 5.3 `records.record_draft`・`records.record_version`

| 列（両方の表に足す） | 型 | 制約 |
| --- | --- | --- |
| `guidance_minutes` | `smallint` | NULL 可。`CHECK (guidance_minutes IS NULL OR guidance_minutes BETWEEN 1 AND 600)`（入力の形式の検査で、指導の時間の目安ではない） |
| `guidance_form` | `text` | NULL 可。`CHECK (guidance_form IS NULL OR guidance_form IN ('individual','group'))`（個別・集団） |

- 指導の日時は既存の `clinical_at`（診療の日時）を使う（REQ-306 の2）。作成のときは作成の時刻（DB の `now()`）を入れ、管理栄養士が直す（6.1 の手順7）。確定のときは受付の診療日の中であることを今の確かめで見る。
- 形の値は REQ-306 の2 の「個別・集団など」の2つから始める。電話・情報通信機器などの形は、栄養食事指導の算定要件の調査（R-06）と M3-14 の会計連携で要ると分かったら、CHECK に値を足す移行で足す（今の行は変えない）。
- **版の追加のトリガー**（RC メモ 5.4 の `record_version` の BEFORE INSERT の関数に分岐を足す。SQLSTATE `ZR002`）：記録の `record_type` を読み、`nutrition_guidance` なら `guidance_minutes`・`guidance_form` がどちらも非NULL、それ以外なら両方 NULL でなければ拒む。アプリは確定の手順で先に 400 `nutrition-record-incomplete` を返す（6.3）。
- 下書きの列はトリガーで縛らない（書きかけで NULL を許す）。医師の種類の下書きに値が入る道はない（医師の API の本文に項目がない。7.1）ので、版のトリガーが最後の守りになる。
- 守る列のトリガー（`records.record_draft_keep_identity()`）は変えない（時間・形は保存で変わる中身）。
- 版の表の新しい列は、確定のときに下書きの値を写す（VF メモ 6.2 の手順6。訂正の版も同じ）。

### 5.4 既読と取消の確かめ（Records、追記だけ）

`records.nutrition_record_read`（依頼した医師が版を読んだ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`version_id`・`read_by` | `uuid` | 主キー `(tenant_id, version_id, read_by)`（同じ版の既読は1つ） |
| `record_id`・`version_number` | `uuid`・`integer` | 非NULL。`FOREIGN KEY (tenant_id, version_id, record_id, version_number) REFERENCES records.record_version (tenant_id, id, record_id, version_number)`（**同じ記録の確定した版だけ**） |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, record_id, patient_id, read_by) REFERENCES records.clinical_record (tenant_id, id, patient_id, nutrition_requested_by)`（**既読にできるのは依頼した医師だけで、依頼のある栄養指導の記録だけ**） |
| `read_at` | `timestamptz` | 非NULL、既定 `now()` |
| `read_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, read_by, read_request_id)` |

`records.nutrition_record_void_ack`（読んだ記録の取消の知らせを、依頼した医師が確かめた）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`record_id`・`acked_by` | `uuid` | 主キー |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, record_id, patient_id) REFERENCES records.record_voiding (tenant_id, record_id, patient_id)`（**取消した記録だけ**。取消の表に `UNIQUE (tenant_id, record_id, patient_id)` を足す）、`FOREIGN KEY (tenant_id, record_id, patient_id, acked_by) REFERENCES records.clinical_record (tenant_id, id, patient_id, nutrition_requested_by)`（**依頼した医師だけ**） |
| `acked_at` | `timestamptz` | 非NULL、既定 `now()` |
| `ack_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, acked_by, ack_request_id)` |

**既読の状態**（列に持たず、Records の中の1つの照会 `NutritionRecordReadStates` で決める。未読の一覧・依頼の読みの要約・版の読みが同じ照会を通る）：記録ごと・依頼した医師ごとに

| 状態 | 条件 |
| --- | --- |
| `voided_unacknowledged` | 取消の行があり、その医師の既読の行がどれかの版にあり、取消の確かめの行がない |
| `voided` | 取消の行があり、上でない |
| `read` | 取消の行がなく、今の確定版（版の番号の最大）にその医師の既読の行がある |
| `unread_corrected` | 取消の行がなく、今の確定版に既読の行がなく、前の版に既読の行がある |
| `unread` | 取消の行がなく、確定した版があり、どの版にも既読の行がない |

- 確定した版がない記録（下書きだけ・版1を破棄した記録）は状態を持たない。
- 取消の後の既読・取消の前の取消の確かめは、アプリが 409 で止める（6.6）。既読の行を取消の後に入れても状態は `voided_unacknowledged` のまま変わらない（害はない）ので、DB では止めない。

### 5.5 取消の確かめ（Orders、追記だけ。3.6）

`orders.nutrition_request_cancellation_ack`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`nutrition_request_id` | `uuid` | 主キー（確かめは依頼ごとに1つ。どの管理栄養士が確かめても一覧から外れる） |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, nutrition_request_id, patient_id) REFERENCES orders.nutrition_request_cancellation (tenant_id, nutrition_request_id, patient_id)` と `FOREIGN KEY (tenant_id, nutrition_request_id, patient_id) REFERENCES orders.nutrition_request_acceptance (tenant_id, nutrition_request_id, patient_id)`（**受け付けてから取消した依頼だけ**。取消・受け付けの表にそれぞれ `UNIQUE (tenant_id, nutrition_request_id, patient_id)` を足す） |
| `acked_by` | `uuid` | 非NULL（管理栄養士。職種はアプリの認可で確かめる） |
| `acked_at` | `timestamptz` | 非NULL、既定 `now()` |
| `ack_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, acked_by, ack_request_id)` |

## 6. 手順

すべて1つの作業の単位のトランザクション。ロックの順は RC メモ 6節（受付の行 → 記録ごとの勧告ロック → 自分の行 → 監査）。受付の行を2つ取るのは記録の作成（6.1）だけで、`EncounterId` の小さい順に取る（3.2）。冪等キーの確かめは受付のロックの後。

### 6.0 照合（すべての操作に共通。共通の【患者の照合】）

- 受付をパスに持つ作成（6.1）は、受付の患者を正とし、本文の `patientId` と違えば 409 `record-context-mismatch`（VF メモ 6.3 と同じ）。
- 記録をパスに持つ操作（保存・確定・訂正の作成・取消・破棄）は、本文の `patientId`・`encounterId` を記録の患者・受付と照らす（RC メモ 6.0 と同じ。409 `record-context-mismatch`）。既読・取消の確かめ（6.6）は本文の `patientId` を記録の患者と照らす（受付をまたぐ一覧から開くため、`encounterId` は求めない）。
- 結び付け（6.1 の手順5）は、依頼の患者を記録の受付の患者と照らす（409 `nutrition-request-patient-mismatch`）。
- どれも何も書かない。作成（6.1 の手順3・5）と既読・取消の確かめ（6.6）の照合の 409 は、拒否の記録を残す（取り違えの未遂）。保存・確定・訂正の作成・取消・破棄の照合は、医師の記録と共有の手順（`RecordsEndpoints`・`RecordCorrectionsEndpoints`）のまま RC メモ 6.0 のとおりで、拒否の記録を残さない（医師の記録の口も残していない。両方の種類をそろえて足すのは、医師の記録の口を直す後続の変更で行う。PR #926 のコード R1・セキュリティ R1）。
- 記録の種類が API の種類と違えば 404（`/api/nutrition-records/…` に医師の記録の ID、`/api/records/…` に栄養指導の記録の ID。存在しない ID と同じ本文。3.3）。

### 6.1 記録の作成（REQ-306 の1、M3-09 の照合）

`POST /api/encounters/{encounterId}/nutrition-records`（本文：`requestId`、`patientId`、`nutritionRequestId`（NULL なら依頼なし）。`record.nutrition.write`）

1. `nutritionRequestId` があれば、`INutritionRequestLinks.GetAsync` で依頼の受付を読む（ロックなし。ロックの順を決めるためだけ）。null なら 404 `nutrition-request-not-found`（別の医療機関の依頼も同じ本文）。
2. パスの受付と依頼の受付を、`EncounterId` の小さい順に `IEncounterProgress.LockAsync`（同じ受付なら1回）。パスの受付が見えなければ 404。依頼の受付が見えなければ（起きないはずの不整合）404 `nutrition-request-not-found`。依頼の受付が取消されていても止めない（取消した依頼の受付は取り消せる。依頼の状態は手順5で見る）。
3. パスの受付の患者と本文の `patientId` を照らす（6.0）。
4. 冪等キー（VF メモ 6.3 の手順2）：同じ職員・同じ `requestId` の記録があれば、受付・患者・種類・`nutrition_request_id` がすべて同じなら 200 で同じ記録と下書きの `revision`、1つでも違えば 409 `request-id-reused`（前の記録の中身・依頼は返さない）。取消の受付なら 409 `encounter-cancelled`。
5. `nutritionRequestId` があれば、ロックの下で `INutritionRequestLinks.GetAsync` を読み直し、3.2 の「照らすこと」の2〜6 を順に確かめる。1で読んだ値は使わない。続けて、読み直した受け付けの時刻（`acceptedAt`。受け付けのトランザクションの `now()`）が、このトランザクションの `now()`（記録の `created_at` になる）より後なら、何も書かずに取り消し、新しいトランザクションで1から一度だけやり直す。作成を送った後に同じ依頼の受け付けが送られ、受け付けが先に依頼の受付のロックを取ったときに起きる。そのまま作ると `created_at` が `accepted_at` より前になり、取り込みの (A) の「記録の作成の時点で受け付けてある」（10節）が正しいデータを拒んで書き出しが戻せなくなる。やり直しは受け付けのコミットの後に始まるので、やり直した側では起きない（PR #926 のコード M1。既にある「冪等キーの一意の違反でやり直す」と同じ形）。
6. 同じ職員・同じ受付・同じ種類の確定していない記録があれば 409 `open-draft-exists`（VF メモ 6.3 の手順4）。
7. 記録の行（`record_type = 'nutrition_guidance'`、`nutrition_request_id`、`nutrition_requested_by` に5で読んだ依頼した医師）と版1の下書き（4欄は空、`guidance_minutes`・`guidance_form` は NULL、`clinical_at` は DB の `now()`、`revision = 1`）を足す。受付の状態は変えない。
8. 監査 `record.draft_created`（対象は記録。依頼は記録の行から辿れる）。

### 6.2 保存

`PUT /api/nutrition-records/{recordId}/draft`（本文：`patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision`、`clinicalAt`、`guidanceMinutes`（NULL 可）、`guidanceForm`（NULL 可）、`subjective`・`objective`・`assessment`・`plan`、`correctionReason`（版2以降だけ））

VF メモ 6.3 の保存と RC メモ 6.2 のとおり（受付のロックは取らない、下書きの `FOR UPDATE`、照合、作成者、本文の `versionNumber`・`attemptNumber` の下書きだけを読むこと（最新の下書きではない。#1183）、破棄・確定済み、`revision`、`clinicalAtOutsideServiceDate` を返すが止めない）。`guidanceMinutes` は 1〜600 の整数（範囲の外は 400 `guidance-minutes-out-of-range`）、`guidanceForm` は `individual`・`group`（ほかは 400）。本文に知らない項目（引用など）があれば 400。監査 `record.draft_saved`。

### 6.3 確定

`POST /api/nutrition-records/{recordId}/finalize`（本文：`requestId`、`patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision`）

VF メモ 6.2 の手順1〜6・8 と RC メモ 6.2 の足したもののとおり。違うところ：

- 手順4の後：`guidance_minutes`・`guidance_form` のどちらかが NULL なら 400 `nutrition-record-incomplete`（どちらが欠けたかを返す）。`IEncounterOpenOrderDrafts` は呼ばない（4.3）。
- 手順7（`RecordFinalizedAsync`）は呼ばない（4.3）。
- 版の行に `guidance_minutes`・`guidance_form` を写す。
- 依頼の取消を確かめ直さない（生きている記録が結び付いた依頼は取消せない（3.4）ので、下書きが生きている間に依頼が取消されることはない）。
- 応答：`recordId`、`versionId`、`versionNumber`、`finalizedAt`（`encounterStatus` は返さない。変えないため）。

### 6.4 訂正・取消・破棄（#422 の形）

RC メモ 6.1〜6.3・6.5 と同じ手順で、パスを `/api/nutrition-records/{recordId}/corrections`・`…/void`・`…/discard` にし、権限を `record.nutrition.write` にする。訂正の下書きは最新の版の4欄・`clinical_at`・`guidance_minutes`・`guidance_form` を写す。訂正で依頼の結び付けは変えない（3.2 の D）。取消の応答の `encounterRecordsAllVoided` は返さない（医師の記録だけの値のため）。

- 取消・破棄で記録が生きていなくなると、その依頼は取消せるようになる（3.4）。
- 書き直し（RC メモ 6.4）は栄養指導の記録では作らない（4.3。別の患者に書いた記録は取消し、正しい患者の受付で新しく書く。14節の3）。
- 追記（#548）は栄養指導の記録を元にしない（4.3）。

### 6.5 依頼の取消の変更（Orders。依頼メモ 6.7・6.4）

依頼メモ 6.4 の手順（6.7 が依頼に当てたもの）の5の後に足す：`INutritionRecordFacts.GetByRequestsAsync([この依頼])` の `HasLiveRecord` が真なら 409 `nutrition-request-has-records`（本文は生きている記録の件数と、記録ごとの書き手（`staffId`・表示名）・状態（`draft`・`finalized`）だけ。中身を返さない）。依頼の受付の行のロックの下で読むので、記録の作成（6.1。同じ受付の行をロックする）と1件ずつになる。

### 6.6 既読と取消の確かめ（REQ-306 の3、REQ-412 の3）

`POST /api/nutrition-records/{recordId}/reads`（本文：`requestId`、`patientId`、`versionId`。入口 `record.nutrition.write.view`）

1. 記録を読む（見えなければ 404。種類が栄養指導でなければ 404）。本文の `patientId` と照らす（6.0）。
2. 冪等キー：同じ職員・同じ `requestId` の既読の行があれば、記録・患者・版が同じなら 200 で同じ結果、違えば 409 `request-id-reused`。
3. 今の職員が記録の `nutrition_requested_by` でなければ 403 `not-requesting-physician`（拒否の記録。依頼のない記録も同じ）。
4. 取消の行があれば 409 `record-voided`（取消の確かめを使う）。
5. `versionId` が今の確定版でなければ 409 `version-not-latest`（今の版の ID だけを返す。医師が古い版を読んで「読んだ」にしない）。
6. 同じ版の既読があれば 200（前の結果。行を足さない）。なければ既読の行を足す。監査 `record.nutrition_read_marked`。
7. 主キー・`read_request_id` の一意の違反は、新しいトランザクションで2から一度だけやり直す（依頼メモ 6.9 の7と同じ）。

受付のロック・記録の勧告ロックは取らない。訂正の確定と同時に走って古い版に既読が付いても、新しい版は未読のままで、害はない（状態は今の版で決まる）。

`POST /api/nutrition-records/{recordId}/void-acknowledgements`（本文：`requestId`、`patientId`）：上の1〜3と同じ。取消の行がなければ 409 `record-not-voided`。今の職員の既読の行がどの版にもなければ 409 `nothing-to-acknowledge`（読む前に取消された記録には知らせを出さないため）。既にあれば 200。監査 `record.nutrition_void_acknowledged`。

### 6.7 未読の一覧

`GET /api/nutrition-records/unread`（入口 `record.nutrition.write.view`）：今の職員が `nutrition_requested_by` の記録のうち、状態が `unread`・`unread_corrected`・`voided_unacknowledged` のもの（上限100件、`truncated`）。依頼した医師でない職員（看護師・管理栄養士など）は空。

- 行：`recordId`、`patient`（`patientId`・`patientNumber`・氏名・カナ・生年月日・性別。今の基本情報の版。#1126 で `age`（今日（DB の時刻の Asia/Tokyo の日付）の時点。`PatientAge.On`）と `hasSameKana` を足す。どちらも同じ `GetBannersAsync` の値から作る）、`nutritionRequestId`、`state`、`versionId`・`versionNumber`（今の確定版）、`author`（管理栄養士の `staffId`・表示名）、`finalizedAt`、`clinicalAt`、`guidanceMinutes`・`guidanceForm`、取消なら `voidedAt`。4欄・取消の理由は返さない。
- 中身を返さないので `OpenAsync` を呼ばない（処方メモの `open-corrections` と同じ扱い）。範囲は自分の依頼に結び付いた記録だけ。患者の識別の欄を返すので、`patients.md` 5節の「OpenAsync なしで識別情報を返してよい口」の表に行を足した（PR #926。`lessons.md`、PR #835 の前例）。
- 監査：一覧を読んだ記録 `record.nutrition_unread_viewed` を1件残す（患者IDなし。ほかの日をまたぐ一覧 `lab_reviews.pending_viewed` などと同じ）。行ごとの患者は記録しない（残りの危険は `patients.md` 5節の表の行）。記録をコミットできなければ一覧を返さない。
- 中身は版の読み（RC メモ 7.3 の `GET /api/records/{recordId}/versions/{versionId}`。`OpenAsync` を通す）で見る。
- **件数だけの読み**（#1126 の A4。左の列の件数）：`GET /api/nutrition-records/unread/count`（入口は一覧と同じ `record.nutrition.write.view`）。200：`{ "count": 3 }` だけ。
  - 数えるのは一覧と同じ集まり（`NutritionRecordStore.UnreadForAsync` を一覧と共に使う。条件を2か所に書かない）で、一覧の上限100件では切らない。依頼した医師でない職員は 0。
  - 自動の読み直しから呼ぶ口なので `DoesNotExtendSessionMetadata` を付け、閲覧の監査を積まない（患者の情報を返さないため）。登録の手本は `GET /api/prescription-slips/attention/count`。`GET /api/lab-reviews/pending/count` は無操作の時刻を進めるので手本にしない（PR #1128 のセキュリティ R1）。
  - `unread`（一覧）には `DoesNotExtendSessionMetadata` を付けない。人が開く口で、患者の識別を返し、`record.nutrition_unread_viewed` を積む（`lessons.md` の #913）。

### 6.8 管理栄養士の一覧の変更（Orders。依頼メモ 6.8 の2 を置き換える）

依頼メモ 6.8 の2 を次に置き換える。今の確定版がある依頼のうち、次のどれかに当たるものを出す（重ねて当たっても1行）。

| | 条件 | 日付 |
| --- | --- | --- |
| (a) | 受け付けていない、取消していない | 日付によらない（今のまま） |
| (b) | 受け付けた、取消していない、生きている確定した栄養指導の記録が結び付いていない（下書きだけなら「記録中」） | 日付によらない（新しい。M3-09 の受入条件） |
| (c) | `?date=` の日に受け付けた（取消・記録の有無によらない） | その日（今のまま） |
| (d) | 受け付けた後に取消した、取消の確かめがない | 日付によらない（新しい。「取消」の印） |
| (e) | `?date=` の日に確定した生きている栄養指導の記録が結び付いている（`INutritionRecordFacts.ListRequestsFinalizedOnAsync`） | その日（新しい。その日の仕事の振り返り） |

- 記録の有無は `INutritionRecordFacts.GetByRequestsAsync` を1回呼んで決める（依頼ごとに往復しない）。(b) を決めるために、受け付けて取消していない依頼をすべて渡す。【推測】診療所の規模（依頼は週に十件ほど）なら数千件でも1回の照会で足りる。5000件の架空の依頼で測ると0.1秒ほどだった（11.2、#929）。
- 行に `record`（`state`：`none`・`drafting`・`finalized`、`finalizedCount`、`lastFinalizedAt`）、`cancellationAcknowledgement`（`ackedBy`・`ackedAt` か null）を足す。記録の中身は返さない。
- 中身を出すかと閲覧の記録は依頼メモ 6.8 の6 のまま（今日の受付で決める）。

取消の確かめ：`POST /api/nutrition-requests/{nutritionRequestId}/cancellation-acknowledgements`（本文：`requestId`、`patientId`。`record.nutrition.write`）。依頼を読み（404）、本文の `patientId` と照らし（409 `nutrition-request-context-mismatch`）、冪等キー（同じ職員・同じ `requestId` の行の依頼・患者が同じなら 200、違えば 409 `request-id-reused`）、受け付けていない・取消していなければ 409 `nutrition-request-not-cancelled-after-acceptance`、既にあれば 200（前の結果）、なければ行を足す。200 の本文は `nutritionRequestId`・`ackedAt`と `ackedBy`（#752 で足した。`staffId`・`displayName`。実際に確かめた職員。別の管理栄養士が先に確かめていれば、その職員。どの 200 の道でも返す）。監査 `nutrition_request.cancellation_acknowledged`。ロックは取らない（取消・受け付けの行は追記だけで戻らないので、確かめた後に条件が崩れない）。

## 7. API

本文の知らない項目は 400。書き込みの応答と 409 は記録の中身を返さない（VF メモ 7.2）。読みの応答の先頭に、受付・記録から決めた `encounterId`・`patientId` を置く（画面が開いている患者と照らすため）。

### 7.1 栄養指導の記録を書く（入口 `record.nutrition.write`。管理栄養士）

| API | 本文 | 応答 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/nutrition-records` | `requestId`、`patientId`、`nutritionRequestId`（null 可） | 201：`recordId`、`revision`。6.1 |
| `PUT /api/nutrition-records/{recordId}/draft` | 6.2 | 200：`revision`、`lastDraftedAt`、`clinicalAtOutsideServiceDate` |
| `POST /api/nutrition-records/{recordId}/finalize` | `requestId`、`patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision` | 200：6.3 |
| `POST /api/nutrition-records/{recordId}/corrections` | `requestId`、`patientId`、`encounterId`、`baseVersionId` | 201：`recordId`、`versionNumber`、`revision` |
| `POST /api/nutrition-records/{recordId}/void` | `requestId`、`patientId`、`encounterId`、`versionId`、`reason` | 200：`recordId`、`voidedAt` |
| `POST /api/nutrition-records/{recordId}/discard` | `patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision`、`reason` | 200：`recordId`、`versionNumber`、`discardedAt` |

医師の記録の API（`/api/records/…`、`POST /api/encounters/{id}/records`）の本文には栄養指導の項目（`guidanceMinutes` など）を足さない（知らない項目で 400）。

### 7.2 受付ごとの栄養指導の記録（入口 `record.nutrition.write.view`。医師・看護師・管理栄養士）

`GET /api/encounters/{encounterId}/nutrition-records`：先頭に `encounterId`・`patientId`。RC メモ 7.2 と同じ3つの配列（`finalizedVersions`・`myDrafts`・`otherDrafts`）を栄養指導の種類だけで返す。`finalizedVersions` と `myDrafts` の行に `guidanceMinutes`・`guidanceForm`・`nutritionRequest`（`nutritionRequestId`・`requestedBy`（`staffId`・表示名）か null）を足す。取消した記録の4欄は画面が既定で畳む（RC メモ 7.2 の注と同じ）。患者の情報を返すので `OpenAsync` を呼ぶ（今日の受付の有無・理由。対象は受付の記録）。`myDrafts` は書き手が今の職員の下書きだけ（医師・看護師には空）。

#1126 で足す項目：`finalizedVersions` の行に `authoredByMe`（書き手が今の職員か。画面が［訂正する］［取消にする］を出すかの補助。表示名で見分けると、同じ氏名の職員の記録に出し、氏名の表記が変わると自分の記録に出ない。許可は書き込みの口の 403 で決める。依頼の `authoredByMe` と同じ形。実装の PR で足した）。（A1）：先頭に `encounter`（7.7 の形）と `serverNow`（この読みの DB の時刻）、`myDrafts` の行に `draftStartedAt`（7.7。訂正の下書きでは null）、`finalizedVersions`・`myDrafts` の `nutritionRequest` に `finalizedAt`（依頼の確定の日時）。`otherDrafts` は `recordId` と書き手だけのまま変えない（REQ-302 の4）。取消の受付でも `encounter` を返す（`status` が `cancelled`。画面は書く操作を出さない。15.7）。

### 7.3 未読と既読（入口 `record.nutrition.write.view`）

| API | 内容 |
| --- | --- |
| `GET /api/nutrition-records/unread` | 6.7 |
| `GET /api/nutrition-records/unread/count`（#1126） | 6.7 の最後。200：`count` だけ |
| `POST /api/nutrition-records/{recordId}/reads` | 6.6。200：`recordId`、`versionId`、`readAt`、`state`（`read`） |
| `POST /api/nutrition-records/{recordId}/void-acknowledgements` | 6.6。200：`recordId`、`ackedAt` |

### 7.4 時系列・版の閲覧（入口 `record.history.read.view`。今のまま）

- 時系列（`record-history.md` 2節）：栄養指導の記録の行を、種類 `nutrition_guidance`・職種 `dietitian` で足す（`profession=dietitian`・`recordType=nutrition_guidance` で絞れる）。行に `guidanceMinutes`・`guidanceForm`・`nutritionRequest`（`nutritionRequestId`・`requestedBy` か null）を足す。取消は `includeVoided` のときだけ印つき、版2以降は「訂正あり（第N版）」（RC メモ 7.4 のまま）。
- 版の一覧と中身（RC メモ 7.3）：栄養指導の記録でも同じ API で読み、記録の項目に `nutritionRequest`、版の中身に `guidanceMinutes`・`guidanceForm` を足す。読んだ職員が依頼した医師なら `readStateForViewer`（3.5 の状態）と、その職員が既読にした版の ID の一覧を足す（画面が「読んだ」を出すか決める）。
- #1126 で足す項目（A6）：
  - 時系列の栄養指導の行に `readStateForViewer`（版の一覧と同じ値）。読んだ職員が依頼した医師なら 3.5 の状態、違えば null。`status = "draft"` の行は null。取消した記録の行（`includeVoided` のときだけ出る）には `voided_unacknowledged`・`voided` が入る。行の記録をまとめて `ReadStatesAsync` を1回呼ぶ（行ごとに往復しない）。医師の SOAP の行には項目を足さない。
  - 時系列の行・版の一覧・版の中身の `nutritionRequest` に `finalizedAt`。

### 7.5 医師の依頼の一覧（Orders。依頼メモ 7.5 の変更）

`GET /api/encounters/{encounterId}/nutrition-requests` の `finalized` の各行に `records` を足す：`openDraftCount`（記録中の下書きの数）、`finalized`（`recordId`・`versionNumber`・`author`・`finalizedAt`・`clinicalAt`・`readStateForViewer`）。`INutritionRecordFacts.GetByRequestsAsync(…, viewer: 今の職員)` を1回呼ぶ。中身（4欄）は返さない（読むのは 7.4）。`cancelled` の行には**生きている**記録がない（3.4。取消した記録は残りうる。下の A7）。#752 で足した `earlierOpen`（ほかの受付で出した、記録がまだの依頼）の行にも、同じ形の `records` を入れる（依頼メモ 7.5）。

#1126 で足す項目：

- A7：`records` に `voided`（確定した後に取消した記録。取消の新しい順）：`recordId`・`versionNumber`（取消したときの版）・`author`・`voidedAt`・`readStateForViewer`（`voided_unacknowledged`・`voided`。今の職員が依頼した医師でなければ null）。4欄・取消の理由・取消した人は返さない（15.9 で記録を開いて読む）。`finalized`・`openDraftCount` の意味は変えない（取消した記録は今のとおり `finalized` に入れない）。
- A7：`cancelled`（取消した依頼）の行にも `records` を足す。生きている記録は 3.4 で残らないので、`finalized`・`myDrafts`・`otherDraftAuthors` は空、`openDraftCount` は 0 で、`voided` だけに値が入りうる。今のコードは今の確定版のある依頼（`current`）の分しか要約を読まないので、取消した依頼の ID も同じ1回の呼び出しに渡す。
- A8：`records` に `myDrafts`・`otherDraftAuthors`（7.7 の形）。
- 残る範囲：前の受付で出した依頼は、`earlierOpen` に出るもの（取消しておらず、確定した記録がない）だけが札になる。前の受付で出して取消した依頼と、ほかに確定した記録がある依頼の「取消（未確かめ）」は札に出ず、未読の一覧（6.7）と X.参照のタブ（A6）で気づく。

### 7.6 管理栄養士の読み（Orders）

- `GET /api/nutrition-worklist?date=`：6.8。
- `GET /api/nutrition-requests/{nutritionRequestId}`（依頼メモ 7.6）に `records`（7.5 と同じ形。`readStateForViewer` は null。#1126 で `myDrafts`・`otherDraftAuthors` を足す（A8）。`voided` は返さない）と `cancellationAcknowledgement` を足す。取消した依頼は応答の `cancelled` が真で、画面は記録を書き始める入口を出さない（M3-09 の受入条件。15節）。
- 新しい `GET /api/patients/{patientId}/nutrition-requests/linkable`（`record.nutrition.write`）：その患者の、結び付けられる依頼（今の確定版がある、取消していない、受け付けてある）を確定の新しい順に（上限50）。先頭に `patientId`。行：`nutritionRequestId`・`versionId`・`requestedBy`・`finalizedAt`・依頼の受付の診療日・`purpose`・`requestedGuidance`・`cautions`・`acceptance`・`records`（7.5 の形）。依頼の中身を返すので `OpenAsync` を呼ぶ（依頼メモ 6.8 の6 と同じ。理由の設定で今日の受付がなく理由がなければ 403 `access-reason-required`）。記録の作成の画面は、この一覧から依頼を選ぶか「依頼なし」を選ぶ（一覧の行から始めるときは、その依頼を選んだ状態で開く）。
- #1126 で `linkable` の応答の先頭に足す項目（行の `records` には、上と同じく `myDrafts`・`otherDraftAuthors` を足す）。どれも同じ `OpenAsync`（閲覧の記録1件）の後に読み、拒んだときは件数も返さない。**患者の条件はどの照会でも SQL に入れる**（HZ-010）：

  | 項目 | 頼み | 中身 |
  | --- | --- | --- |
  | `serverNow` | ― | この読みの DB の時刻。「今日」はこの時刻の Asia/Tokyo の日付 |
  | `encounters` | A2 | この患者の、診療日が今日の14日前から今日まで（両端を含む）の、取消でない受付。7.7 の `encounter` の形。診療日の新しい順、同じ日は受付時刻の新しい順。上限なし（15日分の1人の受付） |
  | `otherRequests.notAcceptedCount` | A3 | この患者の、確定した版があり、取消の行も受け付けの行もない依頼の数。医師の下書きだけの依頼は数えない |
  | `otherRequests.cancelledCount` | A3 | この患者の取消した依頼のうち、次のどちらかに当たるものの数（両方に当たっても1）：受け付けの行があり取消の確かめの行がない（日付によらない。6.8 の (d) と同じ条件）／取消の日付（Asia/Tokyo）が今日の14日前以後 |
  | `myOpenDrafts` | A8 | この患者の、今の職員が書き手の、確定も破棄もしていない栄養指導の下書きすべて（受付の日・依頼の有無・版によらない）。行：`recordId`・`encounter`（7.7 の形）・`versionNumber`・`draftStartedAt`・`lastDraftedAt`・`nutritionRequest`（`finalizedAt` つき。依頼なしは null）。`lastDraftedAt` の古い順（置き去りのものが先）。4欄は返さない |

  - 14日は `encounters` と `cancelledCount` で同じ1つの定数にする。
  - `myOpenDrafts` に上限を置かない。版1の下書きは受付ごとに1つ（6.1 の手順6）、訂正の下書きは記録ごとに1つで、1人の患者では少ない。切ると「書きかけがない」と読ませ、二重に書かせる（15.4 の0）。
  - 受付の `encounter` は、14日より前の受付の下書きでも入る（`encounters` に載っているとは限らない）。
- `POST /api/nutrition-requests/{nutritionRequestId}/cancellation-acknowledgements`：6.8。

### 7.7 画面のために足す項目の形（#1126。15.13 の頼み A1〜A8 への答え）

どの頼みも受ける。**DB の形・移行・書き出しは変えない**。操作の識別子・監査の種類も足さない。ADR-0053 の決定の範囲の中なので、ADR も足さない。今ある項目は変えずに足すだけにする。値が変わるのは A5 の符号だけで、今の画面はこの項目を読んでいない。

| 頼み | 答え | 正本の節 |
| --- | --- | --- |
| A1 | 受ける。`createdAt` と `draftStartedAt` は1つにまとめ、`draftStartedAt`（版1だけ。訂正の下書きは null）にする（下） | 7.2 |
| A2・A3 | 受ける。`linkable` の `encounters`・`otherRequests` | 7.6 |
| A4 | 受ける。件数は別の口 | 6.7 |
| A5 | 受ける。`nutrition_record`（下） | 4.3 |
| A6 | 受ける | 7.4 |
| A7 | 受ける。7.5 だけ（7.6 には足さない） | 7.5 |
| A8 | 受ける。(a) `linkable` の `myOpenDrafts`、(b) `records` の `myDrafts`・`otherDraftAuthors`。読む職員は2つの役に分ける（下） | 7.5・7.6 |

**何度も出る形**（どの応答でも同じ名前・同じ項目。ここにない項目を足さない）：

- `encounter`：`encounterId`・`serviceDate`（`yyyy-MM-dd`）・`acceptedAt`・`departmentName`・`attendingPhysician`（`staffId`・`displayName`）・`status`（`EncounterStatusCodeNames.Of`）。どれも `EncounterSummary` から作る。来院の種類・予約・保険・会計連携の状態は入れない（管理栄養士は受付の一覧の権限を持たない。8節）。
- `nutritionRequest`：`nutritionRequestId`・`requestedBy`・`finalizedAt`、依頼のない記録は null。`finalizedAt` は、取消の有無によらない依頼の最新の確定版の確定の日時（`linkable`・`GET /api/nutrition-requests/{id}` の `finalizedAt` と同じ値）。
- `records.myDrafts`（A8）：今の職員が書き手の、その依頼の下書き（版1・訂正）。`recordId`・`encounterId`・`serviceDate`（その受付の診療日）・`versionNumber`。`lastDraftedAt` の古い順。
- `records.otherDraftAuthors`（A8）：ほかの職員の下書きの書き手（`staffId`・`displayName`）。同じ人は1つにまとめ、`staffId` の順に並べる。件数・受付・日時・`recordId` は返さない（REQ-302 の4。並びも書いた順にしない）。
- `openDraftCount` は今のまま、全員の下書きの数（訂正を含む）。

**書き始めた日時と、最後に保存した日時**（臨床安全の R12）：訂正の下書きを書き始めた日時は DB にない。`record_draft.last_drafted_at` は保存のたびに変わり、監査の `record.correction_started` は状態の照会に使わない（3.5 の C）。

| 案 | 採否 |
| --- | --- |
| A. 版1の下書きだけ `draftStartedAt` を返す（記録の `created_at`。版1の下書きは記録と同じトランザクションでできるので同じ時刻）。訂正の下書きでは null にし、画面は `lastDraftedAt` を「最後に保存した日時」と名前を付けて出す | 採る。画面に要るのは「置き去りのものに気づく」ことで、最後に触った日時で足りる。並びも `lastDraftedAt` の古い順にそろう |
| B. `record_draft` に「作った日時」の列を足す | 採らない。前からある行は NULL のままになり、移行と書き出しの形の版上げも要る。表示の1項目に見合わない。訂正の経過を数える用が出たら足す |
| C. 訂正の下書きにも `lastDraftedAt` の値を `draftStartedAt` として返す | 採らない。書き始めた日時と読まれ、古い訂正が新しく見える |
| D. 訂正の下書きに、元の記録の `createdAt` を添えて返す | 採らない。訂正を書き始めた日時と読まれる |

確定の窓の「書き始めた時刻のまま」（15.6）は版1だけの判定なので、`draftStartedAt` で足りる。`createdAt` は別に返さない。

**公開の口の変更**：

```csharp
// Records。読む職員の2つの役。引数の順の取り違えを防ぐため、StaffId? を2つ並べず、名前で入れる型にする。
public sealed record NutritionSummaryViewer
{
    public static readonly NutritionSummaryViewer None = new();
    public StaffId? ReadStatesOf { get; init; } // 既読の状態を返す職員（依頼した医師のときだけ値が入る）
    public StaffId? DraftsOf { get; init; }     // 自分の下書きを分ける職員。null なら、全員の下書きを OtherDraftAuthors の側に入れる
}

// INutritionRecordFacts
Task<IReadOnlyDictionary<NutritionRequestRef, NutritionRequestRecordSummary>> GetByRequestsAsync(
    IReadOnlyCollection<NutritionRequestRef> requests, NutritionSummaryViewer viewer, CancellationToken ct);
//   NutritionRequestRecordSummary に足す：
//     IReadOnlyList<NutritionVoidedRecordItem> Voided   (RecordId, int VersionNumber, StaffId Author, DateTimeOffset VoidedAt, NutritionRecordReadState? ReadStateForViewer)
//     IReadOnlyList<NutritionMyDraftItem> MyDrafts      (RecordId, EncounterId, int VersionNumber)
//     IReadOnlyList<StaffId> OtherDraftAuthors
Task<IReadOnlyList<NutritionOpenDraft>> ListOpenDraftsOfPatientAsync(PatientId patient, StaffId author, CancellationToken ct);
//   NutritionOpenDraft(RecordId, PatientId, EncounterId, int VersionNumber, DateTimeOffset? DraftStartedAt, DateTimeOffset LastDraftedAt,
//                      NutritionRequestRef? Request, StaffId? RequestedBy)

// INutritionRequestLinks（Records が定め、Orders が実装）。取消の有無によらない最新の確定版の確定の日時。見えない依頼は結果に入れない。
Task<IReadOnlyDictionary<NutritionRequestRef, DateTimeOffset>> GetFinalizedAtAsync(IReadOnlyCollection<NutritionRequestRef> requests, CancellationToken ct);

// Reception の IEncounterDirectory。取消を除く。両端を含む。診療日・受付時刻の新しい順。
Task<IReadOnlyList<EncounterSummary>> ListOfPatientAsync(PatientId patient, DateOnly firstDate, DateOnly lastDate, CancellationToken ct);
```

| `GetByRequestsAsync` を呼ぶ所 | `ReadStatesOf` | `DraftsOf` |
| --- | --- | --- |
| 医師の依頼の一覧と `earlierOpen`（7.5） | 今の職員 | 今の職員 |
| 依頼を開く・`linkable`（7.6） | 渡さない（`readStateForViewer` は null のまま） | 今の職員 |
| 依頼の取消（6.5）、管理栄養士の一覧（6.8）、会計連携（`LabOrdersForBilling.cs`） | 渡さない | 渡さない |

- `DraftsOf` が渡らないときに自分の下書きも書き手の名前だけの側へ倒すのは、渡し忘れても、同僚の下書きの `recordId`・受付が応答に出ない向きにするため（セキュリティ R3）。
- `ListOpenDraftsOfPatientAsync` は、患者・書き手・種類（`nutrition_guidance`）の3つを SQL の条件に入れる。「依頼なし」の下書きは依頼から辿れず、患者から引く新しい読みになるので、混ざりやすい（セキュリティ R2）。Orders は、返った行の `PatientId` がパスの患者と違えば例外で止める（今の `linkable` の依頼の行と同じ守り）。
- `GetFinalizedAtAsync` は表示のためだけに使う。日時が引けない依頼は `finalizedAt` を null にし、例外にしない（日時1つのために、患者の過去の記録の全体を読めなくしない）。記録の口（`RecordsEndpoints`）から、応答の記録の分をまとめて1回呼ぶ。`NutritionRecordStore` には注入しない（Orders の部品が Records の読みを使うので、部品の生成が循環しうる）。
- 記録・受付の患者の情報を返す口は、どれも今の `OpenAsync` を通る口に足すだけで、監査を通らない読みは増えない。件数の口だけが新しい（6.7）。

**A5 の分け方**：受付の取消を止める条件の全体は変えず、符号だけを分ける。

- `RecordStore`（`clinical_record`）は「`nutrition_guidance` **でない**生きている記録」を数え、`NutritionRecordStore` が `IEncounterRecordPresence` をもう1つ実装して（`nutrition_record`）`nutrition_guidance` の生きている記録を数える。`clinical_record` を「`physician_soap` だけ」と書かない。追記や、後で足す種類がどちらにも数えられず、記録のある受付を取り消せてしまう。
- `remainingRecordKinds` は、両方あれば両方が入る（符号の順）。レセコンの受付の取消から返る 409（`CorrectionOperations.cs`）には種類がないままで変えない（`preinterview.md` 6.7）。手での戻しの `openWork` も変えない（`reception-list-remaining.md` 4.4）。

**X.参照のタブの件数**（PR #1128 のコードの再確認の R1）：患者ごとの件数だけの口は足さない。`GET /api/record-history/{patientId}?recordType=nutrition_guidance&includeVoided=true` の `readStateForViewer`（A6）で数えられ、［検査結果］のタブも中身の読みから件数を出している。タブを開く前に件数を出すには、診察画面を開いたときに1回読む（定期の自動の読み直しはしない。閲覧の記録が残る読みのため）。読む前・失敗したときの名前は、タブを作る実装の PR で画面の設計と合わせて決める。

## 8. 権限と監査

| 操作 | 操作の識別子 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 管理者 |
| --- | --- | --- | --- | --- | --- | --- |
| 栄養指導の記録の作成・保存・確定・訂正・取消・破棄（7.1） | `record.nutrition.write` | × | × | ○（書き手だけ） | × | × |
| 受付ごとの栄養指導の記録（7.2）、未読の一覧と既読・取消の確かめ（7.3） | `record.nutrition.write.view` | 閲（既読は依頼した医師だけ） | 閲 | ○ | × | × |
| 時系列・版の閲覧（7.4） | `record.history.read.view` | ○ | ○ | ○ | × | × |
| 医師の記録（SOAP）の書く操作 | `record.physician.write` | ○ | × | × | × | × |
| 結び付けられる依頼・取消の確かめ（7.6） | `record.nutrition.write` | × | × | ○ | × | × |

- 新しい操作の識別子は足さない（3.3）。
- #1126 の A1・A2・A8 で、管理栄養士は受付の一覧の権限（`appointment.manage.view`）なしに、**開いた患者の**受付（`linkable` は14日前から今日までと、自分の書きかけのある受付。7.2 はパスの受付）の日時・診療科・担当・状態を読めるようになる。返すのは 7.7 の `encounter` の項目に限り、来院の種類・来院の理由・予約・保険は足さない。どれも `OpenAsync` を通り、閲覧の記録が患者ごとに残る。A1 は医師・看護師も読むが、どちらも受付の一覧で同じ項目を読める。
- 上の例外とは別に、過去の記録（`GET /api/record-history/{patientId}`）の**栄養指導の依頼の行**で、管理栄養士は、依頼を出した受付の `serviceDate`・`acceptedAt`（受付の時刻）・`department`（診療科）を**全期間**で読める（#1397・PR #1421。依頼を、確定した日でなく受診の日で並べて見せるため。`record-history.md` 3節）。確定した依頼のある受付に限り（取消した依頼は `includeVoided` のとき）、担当医・状態・来院の種類・来院の理由・予約・保険は出ない。`OpenAsync` を通り、閲覧の記録が残る。受付の全部を並べる口（`previous-visits`。`record-history.md` 7.2）は医師だけに限り、管理栄養士には開かない。
- 件数の口（6.7 の `unread/count`）は、入口は未読の一覧と同じで、患者の情報を返さないので監査を積まない。権限のない職種の 403 は、ほかの口と同じく拒否の記録に残る。
- 監査（`AuditAction` に足すのは太字。すべて `audit` の連鎖。患者IDは書いた行・読んだ行の患者。中身・理由は入れない（REQ-704 の2））：

| 符号 | 対象 | いつ |
| --- | --- | --- |
| `record.draft_created`・`draft_saved`・`finalized`・`correction_started`・`voided`・`draft_discarded`（既存） | 記録・版 | 6.1〜6.4（種類は対象の記録から辿れる） |
| **`record.nutrition_read_marked`** | 版 | 6.6 |
| **`record.nutrition_void_acknowledged`** | 記録 | 6.6 |
| **`nutrition_request.cancellation_acknowledged`** | 依頼 | 6.8 |
| **`record.nutrition_unread_viewed`**（患者IDなし） | なし | 6.7 の一覧の読み（PR #926 で足した） |
| 既存の `patient.viewed`・`patient.viewed_without_appointment` | 受付の記録・版・依頼 | 7.2・7.4・7.6 の読み |

- 照合の 409（作成・既読・取消の確かめ。保存・確定・訂正・取消・破棄は 6.0 のとおり残さない）、職種の 403、依頼した医師でない既読の 403 は拒否の記録に残す（`denied`）。
- 記録の文字・依頼の文字は監査ログとアプリのログに出さない。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 管理栄養士が医師の記録の API（作成・保存・確定・訂正・取消・破棄）を呼ぶ | 403（入口の操作）。拒否の記録。何も書かない |
| 医師・看護師・医事職員が栄養指導の記録の書く API を呼ぶ | 403。拒否の記録 |
| `/api/nutrition-records/…` に医師の記録の ID、`/api/records/…` に栄養指導の記録の ID | 404（存在しない ID と同じ本文） |
| 別の患者の受付・別のタブから作成・保存・確定・訂正・取消・破棄 | 409 `record-context-mismatch`。何も書かない |
| 別の患者の依頼を選んで作成 | 409 `nutrition-request-patient-mismatch`。何も書かない。拒否の記録 |
| 取消した依頼・受け付けていない依頼・下書きだけの依頼・指導の後に出た依頼に結び付ける | 409 `nutrition-request-cancelled`・`nutrition-request-not-accepted`・`nutrition-request-not-finalized`・`nutrition-request-after-guidance` |
| 別の医療機関の依頼の ID | 404 `nutrition-request-not-found`（存在しない ID と同じ） |
| 記録の作成と依頼の取消が同時に届く | 依頼の受付の行のロックで順に並ぶ。作成が先なら取消は 409 `nutrition-request-has-records`、取消が先なら作成は 409 `nutrition-request-cancelled`。「取消した依頼に生きた記録」は残らない |
| 2つの受付の行を逆の順で待ち合う | 起きない（`EncounterId` の小さい順。3.2） |
| 時間・形のない確定 | 400 `nutrition-record-incomplete`。DB のトリガーも拒む |
| 4欄がすべて空の確定 | 400 `all-fields-empty`（今のまま）。DB の CHECK も拒む |
| 指導の日時が受付の診療日の外 | 確定で 400 `clinical-at-outside-service-date`（保存は受け付ける） |
| 生きている記録が結び付いた依頼を医師が取消す | 409 `nutrition-request-has-records`（件数・書き手・状態だけ） |
| 依頼した医師でない医師が「読んだ」にする | 403 `not-requesting-physician`。DB の外部キーも拒む |
| 古い版を「読んだ」にする（別の画面で訂正された） | 409 `version-not-latest` |
| 取消した記録を「読んだ」にする | 409 `record-voided`（取消の確かめを使う） |
| 読む前に取消された記録の取消を確かめる | 409 `nothing-to-acknowledge` |
| 受け付けていない・取消していない依頼の取消を確かめる | 409 `nutrition-request-not-cancelled-after-acceptance`。DB の外部キーも拒む |
| 二度押し・結果が分からない（503 `commit-outcome-unknown`） | `requestId` で同じ結果。同じ `requestId` が別の対象（別の受付・別の患者・別の依頼・別の記録・別の版）に送られたら 409 `request-id-reused`（6.1 の4・6.6 の2・6.8） |
| `INutritionRequestLinks` の登録がない | 起動を止める |
| 栄養指導の記録だけがある受付を取り消す | 409 `encounter-has-records`（記録を破棄・取消してから） |

## 10. 書き出し・取り込み（`tenant-export.md` に実装の PR で足す。#609 の方針）

#609 の方針（患者のデータは範囲に入れることを先に考え、範囲の外にするなら `scope.excluded` に理由つきで載せる）と `tenant-export.md` 20.2 の A（表・列を足す PR は、同じ PR で書き出しに入れ、形の版を上げる）に従い、**この チケットの実装の PR で範囲に入れる**。範囲の外に置く理由はない（記録の中身・既読・取消の確かめは、移った先で欠けると、未読が出直す・取消した依頼が一覧に戻る）。

- 範囲に足す：`records.clinical_record` の2列（`nutritionRequestId`・`nutritionRequestedBy`）、`records.record_draft`・`records.record_version` の2列（`guidanceMinutes`・`guidanceForm`）、`records.nutrition_record_read`、`records.nutrition_record_void_ack`、`orders.nutrition_request_cancellation_ack`。形の版を1つ上げる。7.1 の (2) 目録の網羅に新しい列と表を割り当てる。
- 入れる順：Records の中は、版 → 既読、取消 → 取消の確かめ（外部キーの向き）。Orders の中は、取消・受け付け → 取消の確かめ。Records は Orders より前に入る（6.2 の手順5）。
- 取り込みで確かめること：

| 区分 | 確かめること | 確かめる側 | 規則の符号（案） |
| --- | --- | --- | --- |
| (V) | 時間は1〜600、形は決まった値。種類が栄養指導でない下書き・版に時間・形がない、栄養指導の版にはある（DB のトリガーと同じ） | Records | `value.invalid`・`value.out_of_range` |
| 時点の職種（3.3 の (B)） | 栄養指導の記録の作成・下書きの保存・確定・訂正の作成・取消・破棄は、その時点で `record.nutrition.write`。医師の種類は今のまま `record.physician.write`（種類ごとに分ける） | Records | `role.not_held_at_time` |
| (O) | 既読の `readBy` と取消の確かめの `ackedBy` は記録の `nutritionRequestedBy`（DB の外部キーでも止まる）。取消の確かめは、その医師の既読がどれかの版にある記録だけ（6.6）。既読・確かめは指す版の確定・取消の後 | Records | `records.nutrition_read_not_requester`・`records.nutrition_void_ack_without_read`・`records.time_out_of_order` |
| (A) モジュールをまたぐ（Orders の取り込みが、同じトランザクションで Records の公開の読みを通して確かめる。BillingLink が Reception の遷移を確かめる前例と同じ） | 記録の `nutritionRequestId` の依頼が書き出しの中にあり、**依頼の患者が記録の患者と同じ**、依頼の作成者が `nutritionRequestedBy` と同じ、記録の作成の時点で依頼を受け付けてある（受け付けの `acceptedAt` が記録の `createdAt` 以前。2つは別々のトランザクションの `now()` だが、作成が 6.1 の手順5で、受け付けが自分の `now()` より後ならやり直すので、同時に送られた正しい操作でも逆にならない。PR #926 のコード M1）、依頼の受付の診療日が記録の受付の診療日以前 | Orders | `orders.nutrition_record_request_missing`・`orders.nutrition_record_request_patient_mismatch`・`orders.nutrition_record_requester_mismatch`・`orders.nutrition_record_before_acceptance`・`orders.nutrition_record_before_request` |
| (O) | 取消した依頼に生きている栄養指導の記録が結び付いていない（3.4） | Orders | `orders.nutrition_request_cancelled_with_live_record` |
| 時点の職種 | 取消の確かめの `ackedBy` は時点で `record.nutrition.write` | Orders | `role.not_held_at_time` |

- 古い版：形の版を上げる前の書き出しには栄養指導の記録がない（種類がなかった）ので、知らせは要らない。既読・取消の確かめのファイルを持つ古い版の書き出しは、知らない項目の種類として拒む（20.6 と同じ）。
- 細工の試験（11.1 の NG-14）：記録の `patientId` だけを同じ医療機関の別の患者に書き換え（版・下書き・既読もそろえて DB の外部キーを通す）、依頼は元の患者のまま → `orders.nutrition_record_request_patient_mismatch` で拒む。既読の `readBy` を別の医師にする → DB とアプリで拒む。取消した依頼に生きた記録を結び付ける → 拒む。

## 11. どう確かめるか

### 11.1 受入テストの一覧（qa が実装より先に書く元。実 DB。`tests/Zero.Api.Tests/Records/`・`Orders/`。名前に `NG-xx` と受入条件を入れる）

| 番号 | 受入条件・要求 | 確かめること |
| --- | --- | --- |
| NG-1 | DB の守り（5節） | 実行用の接続で：`record_type` が決まった値でない行、依頼の列が栄養指導でない種類にある行、`nutrition_request_id` と `nutrition_requested_by` の片方だけの行（NULL の組を一時表に当てる。`lessons.md` の CHECK と NULL）が拒まれる。栄養指導の版で時間・形のどちらかが NULL、医師の SOAP・追記の版に時間・形がある INSERT をトリガーが拒む（`ZR002`）。時間 0・601、形 `phone` を CHECK が拒む。既読の行：依頼した医師でない `read_by`、依頼のない記録、別の記録の版、別の患者を指す行を外部キーが拒む。取消の確かめ：取消していない記録、依頼した医師でない職員を拒む。依頼の取消の確かめ：受け付けていない・取消していない依頼を拒む。新しい3つの表が `finalized` で UPDATE・DELETE・TRUNCATE が拒まれ、起動時の確かめと行単位のセキュリティ（FORCE）に載る |
| NG-2 | REQ-306 の1〜3、CASE-01-R8 | 管理栄養士が、受け付けた依頼に結び付けて記録を作り、指導の日時・時間 30・形 `individual`・内容を保存して確定する。版に時間・形・日時・4欄・書き手（管理栄養士）・確定した職員が残る。受付の状態が変わらない（`accepted` のままの受付、`examination_finished` の受付の両方で）。時系列・版の読みで依頼（依頼した医師）が出る |
| NG-3 | REQ-306 の1（依頼なし） | `nutritionRequestId = null` で作って確定できる。時系列・受付ごとの読み・版の読みで `nutritionRequest` が null。誰の未読の一覧にも出ない。既読の API が 403 `not-requesting-physician` |
| NG-4 | REQ-701（管理栄養士は医師の SOAP を書けない。医師は読める） | 管理栄養士が医師の記録の作成・保存・確定・訂正・取消・破棄の API を呼ぶと 403 で何も書かれず、拒否の記録が残る。医師・看護師・医事職員・管理者が栄養指導の記録の書く API を呼ぶと 403。`/api/nutrition-records/…` に医師の記録の ID、`/api/records/…` に栄養指導の記録の ID を送ると 404（存在しない ID と同じ本文）。医師・看護師は受付ごとの読み・時系列・版で栄養指導の記録を読め、医事職員は 403。権限の設定をどう変えても医師以外は医師の記録を確定できない（既存の形に栄養指導の API を足す） |
| NG-5 | 共通の【患者の照合】 | P1 の受付で、P1' の依頼（受け付け済み）を選んで作ると 409 `nutrition-request-patient-mismatch`、記録が増えず、拒否の記録が残る。本文の `patientId` が受付の患者と違うと 409 `record-context-mismatch`。保存・確定・訂正・取消・破棄・既読・取消の確かめに別の患者・別の受付を入れて 409。別の医療機関の依頼の ID は 404（存在しない ID と同じ本文）。結び付けられる依頼（7.6 の `linkable`。HZ-010、`lessons.md` の PR #860 の項）：P1・P1'（同じ読みの組を含む、同じ医療機関）の両方に受け付けた依頼を作り、P1 で呼ぶと P1 の依頼だけが返り（P1' の依頼の ID・目的・注意点が応答のどこにもない）、応答の先頭の `patientId` が P1 |
| NG-6 | M3-09（取消した依頼に結び付けない） | 取消した依頼 409 `nutrition-request-cancelled`、受け付けていない依頼 409 `nutrition-request-not-accepted`、下書きだけの依頼 409 `nutrition-request-not-finalized`、記録の受付より後の診療日の受付で出た依頼 409 `nutrition-request-after-guidance`。どれも何も書かれない。受け付けた管理栄養士と別の管理栄養士でも結び付けられる。1つの依頼に2つ目の記録を結び付けられる |
| NG-7 | 3.4（記録のある依頼の取消） | 下書きだけの記録・確定した記録が結び付いた依頼の医師の取消が 409 `nutrition-request-has-records`（本文に4欄がない）。記録を破棄・取消した後は取消せる。記録の作成と依頼の取消を同時に送る（試験の中で片方のトランザクションに依頼の受付の行のロックを持たせて止め、もう片方を送ってから放す。ミリ秒の待ちで判定しない）と、結果は「作成だけ（取消は 409）」か「取消だけ（作成は 409）」で、取消の行と生きた記録が両方ある状態にならない。記録の受付と依頼の受付が違う2つの作成を、ロックの順が逆になる組で同時に送ってもデッドロックしない |
| NG-8 | REQ-306 の3・REQ-412 の3（未読） | 確定すると、依頼した医師の未読の一覧に `unread` で出て、ほかの医師・看護師の一覧には出ない。医師の依頼の一覧（7.5）の行に記録と `readStateForViewer = unread`。「読んだ」で一覧から消え `read`。訂正（版2）の確定で `unread_corrected` で戻り、版2を読むと消える。版1の ID で「読んだ」を送ると 409 `version-not-latest`。読んだ後に取消されると `voided_unacknowledged` で出て、取消の確かめで消える。読む前に取消されたものは出ず、取消の確かめは 409 `nothing-to-acknowledge`。依頼した医師でない医師の「読んだ」は 403 で行が増えない。下書きだけの記録は一覧に出ない。未読の一覧の患者の識別（HZ-010、`lessons.md`「受入テスト」の(8)。管理栄養士の一覧の `NR3_HZ010_…` と同じ形）：患者番号・氏名・生年月日・性別の4項目がすべて違う P1・P1'（同じ読みの組も入れる）の両方に、医師Aの依頼に結び付いた確定した記録を作り、片方の氏名・生年月日を訂正して患者の版をずらした後に、未読の一覧の各行の患者番号・氏名・生年月日・性別が、その行の `recordId` の記録の患者の今の版のものである |
| NG-9 | M3-09（一覧の閉じ方。6.8） | 受け付けて記録のない依頼が、受け付けた日の次の日・1週間後の一覧に出る（(b)）。記録を下書きで作ると「記録中」、確定すると次の日から出ず、確定した日の一覧には「記録あり」で出る（(e)）。受け付けた後に取消した依頼は、次の日以降も「取消」で出て、管理栄養士が取消を確かめると出なくなる（(d)）。医師の取消の確かめは 403。受け付けていない・取消していない依頼の取消の確かめは 409。中身を出すかと閲覧の記録は依頼メモの NR-3・NR-7 のまま |
| NG-10 | 訂正・取消・版（#422 の形） | RC メモ 12.1 の REQ-321・REQ-323・破棄・版の閲覧の試験の形を栄養指導の記録に当てる：書き手だけ（ほかの管理栄養士は 403）、理由の空・全角の空白で 400 と CHECK、取消の後の訂正の 409、破棄の後の保存・確定の 409、版の一覧の状態（`current`・`superseded`・`voided`）と、どの版も確定した時点の時間・形・4欄。訂正で依頼の結び付けが変わらない |
| NG-11 | REQ-306 の5・CASE-01-S4 | 作成の応答と下書きの読みで4欄が空、時間・形が null（サーバーが何も入れない）。依頼の中身が記録のどの欄にも写っていない。知らない項目（引用、目標値など）は 400。時間・形のない確定は 400 `nutrition-record-incomplete` |
| NG-12 | 4.3（種類で分ける場所） | 管理栄養士の確定で受付が「診察終了」に進まない。`IEncounterRecordFacts` の件数・時刻・変化に栄養指導の記録が入らない（医師の記録を取消し、栄養指導の記録だけが生きている「診察終了」の受付で、送信が `no-finalized-record` で止まる）。医師の受付ごとの記録の一覧に出ない。受付一覧の「記録はすべて取消」に影響しない。書き直しの候補・追記の元にならない。FHIR の往復変換の読みに出ない。生きている栄養指導の記録がある受付は取り消せない（409 `encounter-has-records`）が、破棄・取消の後は取り消せる。印と受付の取消の食い違いを今の振る舞いとして固定する：医師の SOAP をすべて取消し、栄養指導の記録だけが生きている受付では、受付一覧に「記録はすべて取消」の印が出て、受付の取消は 409 `encounter-has-records` になる（止まる向き。409 の文に栄養指導の記録があることを出すかは 15節か M3-14 で決める）。あわせて、`RecordCodes` の種類の一覧と 4.3 の表の行を照らし、表にない種類があれば落ちる試験を置く |
| NG-13 | REQ-302、場面8 | 時系列に栄養指導の記録が職種 `dietitian`・種類 `nutrition_guidance` で出て、`profession=dietitian` で絞れる。管理栄養士が前回の栄養指導の記録を読める。取消は `includeVoided` のときだけ印つき |
| NG-14 | 10節（書き出し） | 往復：栄養指導の記録（依頼あり・依頼なし・訂正・取消・破棄）、既読（版1・版2）、取消の確かめ、依頼の取消の確かめを含む共通の場面で、行の比較・目録の網羅・書き出し直しのバイト一致。取り込み先で未読の一覧・管理栄養士の一覧・依頼の一覧の本文が元と同じ。細工（10節の表の規則ごと）を何も書かずに拒む |
| NG-15 | 主な防御の順番の試験（`design-and-verification.md` 3.5） | P1・P1'（同じ読み）に依頼を出し、操作（依頼の受け付け・取消、記録の作成（依頼あり・なし、相手の患者の依頼で）・保存・確定・訂正・取消・破棄、既読、取消の確かめ、相手の受付・記録の ID で送る）を `System.Random(538)` で並べた列を流し、毎回「記録の患者と結び付いた依頼の患者が同じ」「取消した依頼に生きた記録が結び付いていない」「確定した版の行が変わらない」「依頼した医師の状態が、今の版の既読の有無と取消の行から決まる値と同じ」を確かめる。落ちたら種と操作の列を出す |
| NG-16 | 冪等キー（`lessons.md` の「規則だけ書いて試験の計画を忘れる」） | 作成：P1 の受付で `requestId = R` で作った後、同じ管理栄養士が P2 の受付・同じ受付の別の依頼に同じ R を送ると 409 `request-id-reused` で記録が増えない。同じ本文の送り直しは 200 で記録は1つ。既読・取消の確かめ・依頼の取消の確かめ：A に R で送った後、別の記録・別の依頼に同じ R で 409、同じ本文で 200 |
| NG-17 | #1126 A1（7.2） | `encounter` の項目が 7.7 の6つだけ（生の本文のキーで照らす）で、値がパスの受付のもの（同じ患者の別の受付でない）。版1の下書きの `draftStartedAt` が記録の作成の時刻で、保存しても変わらない。訂正の下書きでは null で、`lastDraftedAt` だけが保存で進む。同じ医師の依頼が2つある患者で、記録ごとの `nutritionRequest.finalizedAt` が結び付いた依頼のもの。取消の受付で `status` が `cancelled`。管理栄養士で 200（受付の一覧の権限なし） |
| NG-18 | #1126 A2・A3（7.6 の `linkable`） | `encounters`：今日・14日前の受付が入り、15日前・取消の受付が入らない。同じ日の2つの受付が両方、新しい順に出る。同じ読みの P1' の受付が応答のどこにもない（HZ-010）。`otherRequests`：引き受けていない依頼、18日前に取消して確かめていない依頼、確かめた後14日以内・15日より前の依頼、引き受ける前に取消した依頼（14日以内・より前）、医師の下書きだけの依頼、P1' の依頼を並べ、件数がそれぞれの条件どおり。中身・依頼の ID が出ない。理由が要る設定で理由がなければ 403 で、件数・受付も出ない |
| NG-19 | #1126 A4（6.7） | 未読・訂正あり（未読）・取消（未確かめ）を1件ずつ持つ医師で `count` が 3、本文のキーが `count` だけ。101件で 101（一覧は100件と `truncated`）。依頼した医師でない医師・看護師・管理栄養士は 0、医事職員・管理者は 403。別の医療機関の記録を数えない（分離の目録に口を足す）。件数の口を繰り返し呼んでも、無操作の時刻が進まず、監査の行が増えない。同じ試験で `unread` を呼ぶと、無操作の時刻が進み、`record.nutrition_unread_viewed` が1件増える。一覧の行の `age`・`hasSameKana` が、その行の患者のもの（同じ読みの組と、読みの違う患者） |
| NG-20 | #1126 A5（受付の取消の 409） | `remainingRecordKinds`：栄養指導の記録だけ（下書き・確定のそれぞれ）→ `[nutrition_record]`、医師の SOAP だけ → `[clinical_record]`、両方 → 両方。栄養指導の記録を取消・破棄した後は `nutrition_record` が消える。`RecordCodes` の種類の全部が、どちらか1つに数えられる（種類を足したときに、どちらにも数えられなければ落ちる） |
| NG-21 | #1126 A6（7.4） | 時系列の栄養指導の行の `readStateForViewer` が、依頼した医師には5つの状態のとおり（`includeVoided` のときの取消を含む）、別の医師・看護師・管理栄養士と「依頼なし」の行では null。版の一覧の値と同じ。自分の下書きの行は null。医師の SOAP の行に項目が足されていない。時系列・版の一覧・版の中身の `nutritionRequest.finalizedAt` が結び付いた依頼のもの |
| NG-22 | #1126 A7（7.5） | 医師が読んだ記録を取消すと、`finalized` は空のまま `voided` に出て `voided_unacknowledged`。確かめると `voided`。続けて依頼も取消すと、`cancelled` の行の `records.voided` に出る。読む前の取消は `voided`。ほかに確定した記録がある依頼では `finalized` と `voided` の両方に正しく分かれる。別の医師・看護師には `readStateForViewer` が null。4欄・取消の理由の文字が応答の生の本文にない。7.6 の `records` に `voided` がない |
| NG-23 | #1126 A8 の (a)（`myOpenDrafts`） | 同じ管理栄養士の、P1 の下書き（別の受付の依頼あり・依頼なし・訂正・14日より前の受付）がすべて、`lastDraftedAt` の古い順に出る。確定・破棄した下書きは出ない。同じ職員が P1'（同じ読み）に持つ下書きと、同僚が P1 に持つ下書きが、応答の生の本文のどこにも `recordId`・受付で現れない |
| NG-24 | #1126 A8 の (b)（`records` の下書き） | 1つの依頼に、管理栄養士A の下書き2つ（版1と、別の記録の訂正）と B の下書き2つ：A で読むと `myDrafts` が2行、`otherDraftAuthors` が B の1人、`openDraftCount` が 4。B の `recordId`・受付の ID が生の本文にない。医師・看護師で読むと（7.5・依頼を開く読み）`myDrafts` が空で、書き手が2人。依頼を開く読み・`linkable` の `readStateForViewer` は、依頼した医師が読んでも null のまま |

わざと壊す確かめ（実装の PR の「確かめたこと」に書く）：6.1 の手順5の患者の照らしを外す（NG-5・NG-15 が落ちる）、依頼の取消の `nutrition-request-has-records` を外す（NG-7）、記録の作成で依頼の受付の行のロックを外す（NG-7 の同時の試験）、版のトリガーの種類の分岐を外す（NG-1）、既読の外部キーから `nutrition_requested_by` を外す（NG-1・NG-8）、確定で `RecordFinalizedAsync` を種類で分けずに呼ぶ（NG-12）、一覧の (b) を外す（NG-9）、状態の照会で版の番号の最大でなく既読の有無だけを見る（NG-8 の `unread_corrected`）、`linkable` の患者の絞りを外す（NG-5 の `linkable` の試験が落ちる）、未読の一覧で行の患者を記録の患者でなく依頼の受付の患者から引く（NG-8 の患者の識別の試験が落ちる）。#1126 の分：`ListOpenDraftsOfPatientAsync` から患者の条件・書き手の条件を1つずつ外す（NG-23）、`DraftsOf` を見ずに全員の下書きを `myDrafts` に入れる（NG-24）、`ListOfPatientAsync` の患者の条件を外す（NG-18）、`clinical_record` の数えを `physician_soap` だけにする（NG-20 の種類の照らし）、件数の口から `DoesNotExtendSessionMetadata` を外す（NG-19）。

わざと壊した結果（#929。2026-12-30、main の `cffcf55ed` に #929 の試験を足した版で、クラスの名前に `Nutrition` を含む249件を流した。壊さない状態では全件が通る）。#538 の PR で当てていなかった7つは、どれも試験が落ちた：

| 壊したところ | 落ちた試験（主なもの） |
| --- | --- |
| 記録の作成で依頼の受付の行のロックを外す | NG-7 `NG7_a_record_creation_and_a_request_cancellation_sent_together_…`（3件） |
| 版のトリガーの種類の分岐を外す（栄養指導の側・ほかの種類の側を1つずつ） | どちらも NG-1 `NG1_the_version_trigger_…` |
| 既読の外部キー（`nutrition_requested_by` を結ぶもの）を外す | NG-1 `NG1_a_read_row_…`。NG-8 は、API が先に 403 で止めるので落ちない（DB の守りを見ているのは NG-1 だけ） |
| 確定で `RecordFinalizedAsync` を種類で分けずに呼ぶ | NG-12 `NG12_nutrition_records_are_not_in_the_physicians_encounter_records_list_and_do_not_move_the_encounter`、NG-2、LN-14 など50件 |
| 一覧の (b) を外す | NG-9 `NG9_an_accepted_request_without_a_finalized_record_…`、NR-3 など4件 |
| 状態の照会で既読の有無だけを見る | NG-8 `NG8_a_finalized_record_is_unread_…`、NG-19・NG-21・順番の試験の4件 |
| `linkable` の患者の絞りを外す | NG-5 `NG5_HZ010_linkable_…` など4件。呼ぶ側の患者の照らし（例外で止める）も一緒に外した形でも、NG-5 など3件が落ちる |

#929 で足した試験の対象も壊して確かめた：一覧の (e) を外すと NG-9 の3件（#752 の `Handover_NG9e_…` を含む）、FHIR の読みの種類の絞りを外すと NG-12 の `Issue929NutritionNotInterchangedTests`、取り込みの `orders.nutrition_record_before_request` の日付の比べを外すと NG-14 の `NG14_import_refuses_a_record_of_an_earlier_day_…` が、それぞれ落ちる。

画面の試験は 15節で ux-designer が並べる。15節の「必ず入れること」の1〜9は画面の試験にする。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空のデータで CASE-01 の場面6・8 を API と画面で通す：医師Aが依頼を出し、管理栄養士Aが一覧で受け付け、同じ受付に記録（10:40、個別、30分）を書いて確定し、医師Aの画面に「栄養指導の記録あり（未読）」が出て、開いて「読んだ」にする。R8 の合否を `case-measurements.md` に書く。
- curl で、管理栄養士の医師の記録の API、別の患者の依頼での作成、取消した依頼での作成、依頼した医師でない医師の「読んだ」、記録のある依頼の取消を送り、応答と DB の行を見る。ログに記録の文字・依頼の文字が出ていないことを見る。
- 空の DB と架空のデータの入った DB に移行を当て、既存の記録・下書き・版の行が変わらないこと（移行の前後で比べる）を見る。
- 管理栄養士の一覧の応答の時間を、受け付けた依頼5000件（架空）で、6.8 の変更の前後で比べる。
  - 結果（#929。2026-12-30、開発用の仮想マシンの試験用のアプリと DB。患者1000人に依頼を5件ずつ、受け付けを過去約1000日に散らし、1つの状態を10回ずつ測った。変更の前の作りは main に残っていないので、測ったのは後だけ）：

    | 状態 | 返った依頼 | 応答の時間（中央値、最大） |
    | --- | --- | --- |
    | 依頼1件だけ | 1行 | 20ms、33ms |
    | 5000件すべてに、生きている確定した記録がある | 0行 | 113ms、573ms |
    | 同じ（30日前の日を指定） | 14行 | 115ms、122ms |
    | 約1%に記録がない | 38行 | 112ms、115ms |
    | 5000件すべてに記録がない（極端な場合） | 5001行（約4.3MB） | 63ms、66ms |

  - 5000件（週に十件ほどなら約10年分）でも0.1秒ほどで、作りを変える必要はない。記録のある依頼が増えるほど遅くなる（日によらず、取消していない依頼をすべて候補に読むため）。同じ場面で過去60日の一覧の行数は、DB で数えた数とすべて一致した。時間の合否を付ける試験は、混んだ CI で落ちるので置かない。
- #1126：未読の件数の口（自動で繰り返し呼ばれる）の応答の時間を、1人の医師の記録5000件（架空。ほとんどが既読）で測る。遅ければ、状態を決める前の候補を SQL で絞る（取消がなく今の版が既読の記録を除く）。状態の決め方は 5.4 の1つの照会のままにする。

## 12. 危険事象（`hazards.md` への書き入れの案）

実装の PR が書き入れる。新しい項目（(c) を HZ-512 の直しに当てても7件）の番号は、HZ-501〜599 の空きのうち HZ-515〜519 と HZ-530 以降を、実装の PR の時点でほかの PR が使った番号を避けて振る（HZ-520〜529 は検査結果（#533・#534）が使っている）。HZ-512 は「対策」「まだ確かめていないこと」を直す。

| 案 | 起こりうること | 害 | 対策（この設計） | 確かめる試験 | 残る危険 |
| --- | --- | --- | --- | --- | --- |
| (a) 別の患者の依頼に記録を結び付ける・別の患者の受付に書く | 管理栄養士が P1 の画面を開いたまま、一覧から P1' の依頼を選ぶ。P1' の受付に P1 の指導を書く | 別人の記録として残り、依頼した医師が別の患者の指導を読む | 6.0・6.1 の照合（受付の患者と本文、依頼の患者と受付の患者。ロックの下で読み直す）。結び付けを後から変えない。取り込みの (A) | NG-5・NG-15・NG-14 | DB では患者の一致を守らない（モジュールをまたぐため。3.2 の B）。アプリの照合を外す誤りは、取り込みの確かめと順番の試験でしか見つからない。まだ確かめていないこと：画面の側の照合（HZ-006・007・008：患者の切り替え、遅れて届いた応答、別のタブ）を栄養指導の面で確かめるのは 15節の後 |
| (b) 取消した依頼の中身で指導・記録する | 受け付けた後に医師が依頼を取消した（別の患者に出した）のに、管理栄養士が覚えていた中身で後日指導する | 別の患者のための指導が行われる | 取消した依頼には結び付けられない（409）。受け付けた後の取消は、確かめるまで一覧に「取消」で残る（6.8 の (d)）。生きた記録のある依頼は取消せない（3.4） | NG-6・NG-7・NG-9 | 管理栄養士が依頼を開かず、記録を「依頼なし」で書けば止まらない（画面で「依頼なし」を選ぶときに、この患者の取消した依頼を出すかは 15節で決める）。取消の確かめはどの管理栄養士がしても一覧から消える（5.5 の主キー）ため、受け付けた管理栄養士Aが後日指導するつもりの間に別の管理栄養士Bが確かめると、Aの一覧から「取消」が消え、Aが覚えていた中身で「依頼なし」で指導しうる（今の規模、管理栄養士1〜2人では今の形とする。確かめた人を一覧の行に出すかは 15節で決める） |
| (c) 受け付けた依頼が記録のないまま一覧から消える | 後日の予約で指導するとき、受け付けた日の次の日に一覧から消える | 栄養指導が漏れる | 受け付けた依頼は、生きている確定した記録が結び付くまで日付によらず出す（6.8 の (b)） | NG-9 | 記録を確定せず下書きのまま放置すると「記録中」で残り続ける（漏れの向きではない） |
| (d) 依頼した医師が記録の確定・訂正・取消に気づかない | 確定しても医師の画面に出ない。訂正された版を読まない。読んだ記録が取消されたのに、その内容で次の方針を決める | 指導の結果が診療に反映されない。誤った記録に基づく判断 | 版を指す既読（3.5）。訂正で「訂正あり（未読）」、読んだ記録の取消は確かめるまで知らせ。未読の一覧と依頼の一覧の両方に出す | NG-8 | 依頼した医師が不在（退職・長期の休み）だと誰の未読にもならない（14節の2）。読む前に取消された記録（`voided`）は知らせを出さないため、依頼した医師が時系列・版の閲覧で中身を読み、「読んだ」を押さないままその内容で方針を決めた後に記録が取消されても、知らせが出ない。依頼していない医師・看護師が読んだ記録の取消も、誰にも知らされない（明示の既読は変えない。版の閲覧で読んだときに「読んだ」を促すかは 15節で決める） |
| (e) 職種と記録の種類の取り違え | 管理栄養士が医師の SOAP を書く・確定する。医師が栄養指導の記録を書く | 誰が書いた記録か（REQ-320 の真正性）が崩れる | 種類ごとの API と入口の操作（3.3）、種類が違えば 404、書き手への外部キー。取り込みの時点の職種 | NG-4・NG-14 | 1人が医師と管理栄養士の職種を両方持つと両方書ける（REQ-701 の4 のとおり） |
| (f) 栄養指導の記録が医師の SOAP として扱われる | 管理栄養士の確定で受付が「診察終了」に進む。会計連携の「確定した記録」に数えられ、医師の記録がないまま送れる。医師の受付の記録の一覧に SOAP として出る | 診察前に受付が進み、医師の記録が漏れる。会計が医師の診察なしに送られる | 種類で分ける場所の表（4.3）と、表と種類の一覧を照らす試験 | NG-12 | 表にない場所が後から足されたとき（新しい読みの口）。実装の PR で grep する |
| (g) ソフトが記録の中身を作る | 作成の時点で欄に方針・献立の文が入る、時間・形に既定が入る | 管理栄養士が決めていない内容が確定する（F-30 の該当側） | 空の下書き、既定なし、依頼の中身を写さない（4.4） | NG-11 | 記録のひな形（M3-18、#547）は、本人が選んで入れた文だけが入る（`record-templates.md` 3.5・10節） |
| (h) 依頼を取消せない | 生きた記録のある依頼は取消せず、書き手の管理栄養士が不在だと閉じない | 誤った依頼が依頼の一覧に残る（指導は済んでいる）。同じ不在で、別の患者（P1'）の受付に書いた栄養指導の記録も取消せず、P1' の時系列に有効な栄養指導の記録として残り、管理栄養士・医師が次回にそれを読む。P1' の受付も取り消せない（`encounter-has-records`）（HZ-124 の栄養指導の記録の版） | ― | ― | RC メモ 15節の3 の見直す条件に足す（3.4）。書き手以外に取消を広げる対策は、HZ-124 と一緒に本番の前に決める |

## 13. 作り直しなしに足せること・チケットの順

| 後のもの | 受け方 |
| --- | --- |
| 会計連携（M3-14） | BillingLink が `INutritionRecordFacts` に受付ごとの読み（確定した栄養指導の記録・時間・形）を足して使う。`IEncounterRecordFacts` に入れるかはそのチケットで決める。→ #543 で決めた：`IEncounterRecordFacts` には入れず、`INutritionRecordFacts` に受付ごとの読みを足す。送るのは確定した記録の実施の事実だけ（中身・算定の項目は送らない。`billing-medical-data.md` 12節、ADR-0058） |
| 受付の状態「栄養指導中」（REQ-107 の3） | 栄養指導の記録の作成か確定を契機に `IEncounterProgress` の遷移を足すかを、そのチケットで決める（今は受付の状態を変えない） |
| テンプレート（M3-18） | 下書きの保存の本文は変えず、画面が4欄に入れる。F-30 に照らして使えると決めた（`record-templates.md` 3.5） |
| 看護記録（REQ-305） | 同じ形（種類を足し、別の API と操作 `record.nursing.write`、種類で分ける場所の表に行） |
| 依頼した医師の付け替え・不在 | 既読の外部キーは `nutrition_requested_by` を見る。付け替えるなら、付け替えの追記だけの表と、既読の外部キーの参照先の置き換えが要る（14節の2） |
| FHIR | 栄養指導の記録の版を DocumentReference（category で区別）に境界で変換する（往復変換のチケット） |
| 形の値（電話・情報通信機器など） | CHECK に値を足す移行（5.3） |

作る順（1つの PR でも分けてもよい。同時に進む #534（PR #874）・#539（PR #887）が Orders に移行を足しているので、**Orders の移行（N9-d の取消の確かめの表）は、その2つが main に入った後**にする。Records だけの段は並べて進めてよい）：

- N9-a（Records）：表と列（5.2・5.3）、記録の作成・保存・確定・訂正・取消・破棄（6.1〜6.4）、受付ごとの読み・時系列・版（7.2・7.4）、種類で分ける場所（4.3）、口 `INutritionRequestLinks` の定義と、Orders の実装（Orders は移行なしのコードだけ）
- N9-b（Records）：既読と取消の確かめ（5.4・6.6・6.7）、`INutritionRecordFacts`
- N9-c（Orders、移行なし）：依頼の取消の変更（6.5）、依頼の読みの要約（7.5・7.6）、結び付けられる依頼（7.6）
- N9-d（Orders、移行あり）：取消の確かめの表（5.5）、一覧の規則（6.8）
- N9-e：書き出し・取り込み（10節）。N9-a〜d と同じ PR に入れるか、最後の段で入れる（形の版は1回だけ上げる）
- 画面（15節の後。#752 の管理栄養士の一覧の画面の後）

## 14. 未決事項

1. 栄養指導の記録の内容を SOAP の4欄にしたこと（3.1）：架空の流れで1つの自由記述で足りると分かったら、画面だけで1欄に見せる。
2. 依頼した医師が不在のとき（3.5）：今は依頼した医師だけの未読で、誰も読まなければ残り続ける（何も止めない）。確認メモ 3.3 のように「使っていない医師の分」の一覧を置くか、依頼した医師を付け替えるかは、本番の前の検討で決める（13節）。
3. 別の患者に書いた栄養指導の記録の書き直し：今は取消して新しく書く（写す道を作らない。6.4）。同じ内容を写したい場面が架空の流れで繰り返し出たら、RC メモ 6.4 の形（取消の行で縛る）を栄養指導に広げる。
4. 「依頼なし」で書くときに、その患者の取消した依頼・受け付けていない依頼を画面で知らせるか（12節の (b) の残り）：15.4 で決めた。件数を知らせ、止めない（API への頼み A3 が要る）。
5. 栄養指導だけの受診（医師の診察がない受付）：受付は `accepted` のまま、会計連携の送信は `no-finalized-record` で止まる（医師の記録がないため）。REQ-107 の3（栄養指導中）と M3-14 で、受付の進め方と送信の条件を決める。CASE-01 は医師の診察と同じ受付なので、M3-09 の範囲では困らない。
6. 指導の形の値（5.3）：R-06（栄養食事指導の算定要件の原文）の調査の結果で足す。
7. 1つの依頼に結び付ける記録の数（3.2）：今は制限しない。架空の流れで、1回の依頼に1回の指導が普通と分かり、2つ目の結び付けが誤りの兆しになるなら、2つ目に確かめを置く。
8. `linkable` の上限50件（7.6）：記録の済んだ依頼も数えて確定の新しい順に切るので、同じ患者の引き受けた依頼が50件を超えると、記録のない古い依頼が選べなくなる。今の規模（毎月でも4年分）では起きないと考え、変えない。本番の前に、記録のない依頼を先に並べるか、切れたことを返すかを決める。

## 15. 画面と操作の流れ

（15.1 から画面の設計（#1126）。この前書きは、画面の設計の前に決めた約束と宿題。画面設計担当 `ux-designer` が足す。**要る。重さは「新しい画面・面を足す」**（`design-and-verification.md` 2.1 の表の1行目。設計メモの節に、見本（`design/mocks/`）つきで書き、確かめてから取り込む）。確かめる担当は `clinical-safety-reviewer`（診療と取り違えに関わる）。API とデータの形との整合は architect が見る。管理栄養士の一覧の画面（#752、依頼メモ 14節）の上に足すので、#752 の画面の設計の後に書く。）

画面ごとに読む API と使う項目（表示・並び替え・絞り込みに使う値）を対応づけ、応答にない項目は API への頼みに載せる（`lessons.md`、PR #835）。新しい面：

- 管理栄養士の「栄養指導の記録」の面（記録の作成・保存・確定・訂正・取消・破棄。依頼を選ぶか「依頼なし」を選ぶ。依頼の目的・注意点を並べて読む。予診の身長・体重を記録する入口を置くか（3.7））
- 管理栄養士の一覧（#752）の変更（6.8 の (a)〜(e) の見分け、「記録中」「記録あり」「取消」の印、取消の確かめ）
- 医師の「栄養指導の記録あり（未読）」の出し方（未読の一覧の置き場、依頼の一覧の行の状態、記録を開いて「読んだ」にする流れ、「訂正あり（未読）」「取消（未確かめ）」の知らせ）
- 時系列の栄養指導の記録の行（職種「管理栄養士」、依頼の有無、時間・形）

画面の節に必ず入れること（この設計の約束。画面の試験にする）：

1. 記録の作成・保存・確定・既読・取消の確かめは、開いている患者の切り替えの共通の仕組み（#224）を通した画面からだけ送り、送る `patientId` は画面の患者。応答の `patientId`・`encounterId` が開いている患者・受付と違えば出さない。一覧・未読の一覧から開くときも同じ（共通の【患者の照合】の画面の側）。
2. 依頼を選ぶ一覧（7.6 の `linkable`）は、開いている患者の依頼だけを出す。選んだ依頼の依頼した医師・確定の日時・目的を、確定の確かめの窓にも出す。同じ患者に依頼が2つ以上あるときに別の依頼へ結び付けないよう、選ぶ一覧の行には依頼した医師・目的・確定の日時・依頼を出した受付の日を並べる（#752 の申し送り）。
3. 取消した依頼は、一覧と依頼の画面で「取消」と分かり、記録を書き始める入口を出さない（M3-09 の受入条件）。
4. 「依頼なし」の記録は、時系列・受付ごとの読み・版で「依頼なし」と文字で出す（REQ-306 の1）。`nutritionRequest` が null の行を空欄にしない。
5. 作成した直後の下書きは4欄が空で、時間・形は選ばれていない（既定を出さない。4.4）。依頼の中身を記録の欄に写す操作を置かない。
6. 医師の画面で、未読・訂正あり（未読）・取消（未確かめ）を文字で見分けられる（色だけにしない）。「読んだ」は記録の今の版を開いた表示からだけ押せ、送る `versionId` は表示した版。409 `version-not-latest` のときは新しい版を読み直す。
7. 取消した記録の4欄は既定で畳む（RC メモ 7.2 の注と同じ）。
8. 管理栄養士の画面に、医師の SOAP を書く・確定する入口を出さない。医師の画面に栄養指導の記録を書く入口を出さない（権限のない操作の表示は ui-guidelines のとおり）。
9. 指導の日時（`clinicalAt`）は作成の時刻が既定で入る（6.1 の手順7）ので、指導の後にまとめて書いたときに作成の時刻のまま確定されないようにする。確定の確かめの窓に指導の日時を出して見直させるか、作成のときに日時を選ばせるかを、画面の節で決めて書く（REQ-306 の2）。

画面の節で決めること（12節の残る危険から。決めた結果を画面の節に書く）：

- 依頼した医師が版の閲覧・時系列で記録を読んだときに、「読んだ」を促すか（12節の (d)。読んで既読を押さないと、後の取消が知らされない）。→ 15.10 で決めた：促す。
- 管理栄養士の一覧の「取消」の行に、取消を確かめた人（`cancellationAcknowledgement.ackedBy`）を出すか（12節の (b)）。→ #752 の設計で決めた：確かめた人と日時を出す（依頼メモ 14.5）。
- 受付の取消が栄養指導の記録で 409 `encounter-has-records` になるときに、文に栄養指導の記録があることを出すか（NG-12。M3-14 で決めてもよい）。→ 15.11 で決めた：出す。

### 15.1 置き場と見本（#1126）

体験の設計（`experience-design.md`）の F-栄養-1〜3（管理栄養士）と、CASE-01-R8（依頼した医師が記録に気づいて読む）に当たる。

| 画面 | 記号 | 型 | 使う職種 | 開き方 |
| --- | --- | --- | --- | --- |
| 栄養指導 | N | 作業の型 | 管理栄養士 | NQ1 の［栄養指導の記録を書く］、左の列「開いている患者」の［栄養指導］、H の自分の記録の行の［栄養指導の画面で開く］ |
| 栄養指導の記録・未読 | NU1 | 一覧の型 | 医師 | 左の列「業務」。名前に件数を出す（「栄養指導の記録・未読（3件）」。0件でも項目を消さない） |
| 栄養指導の記録（読む） | NV | 作業の型（読むだけ） | 医師 | NU1 の選んだ行の［患者を開いて記録を読む］、H の行の［開いて読む］（診察画面の中では X.参照「栄養指導」のタブで読む。15.10） |

変える画面：NQ1（下の帯に入口を足す）、診察画面 X（指示の面「依頼」の札に印と［記録を読む］、参照の面に「栄養指導」のタブ）、過去の記録 H（栄養指導の記録の行）、左の列、受付一覧（受付の取消が止まったときの文）。NW1 は変えない。

- 左の列：管理栄養士の「開いている患者」に［栄養指導］を**いつも**出し、今の［栄養指導の依頼］（依頼を開いた後だけ出る項目）を置き換える（依頼メモ 14.4 の予定のとおり）。医師の「開いている患者」には、NV を開いた後だけ［栄養指導の記録］を出す。
- 予診の身長・体重を記録する入口は N に置かない（3.7 への答え）。CASE-01 では看護師が予診で測り終えていて、N は読むだけで足りる。N に入力の入口を足すと、栄養指導の下書きと別の記録を1つの画面で書くことになる。根拠の種類：【推測】（看護師の予診を通らない栄養指導だけの受診が架空の流れで要ると分かったら、P を開く入口を足す）。その入口は、N ではなく左の列の「本日の受付」に足した（［予診］。`preinterview.md` 15.2。#531）。

見本（`design/mocks/`。値・氏名はすべて架空。1366×768 と 1920×1080 で撮って見た）：

| ファイル | 場面 |
| --- | --- |
| `ng-request.html` | NQ1 で引き受けた直後（15.3） |
| `ng-start.html` | N：書き始める前。依頼が2件ある患者（15.4） |
| `ng-resume.html` | N：開いたときに、ほかの受付に自分の書きかけがある（15.4 の0） |
| `ng-both-draft.html` | N：書き始めた直後の下書きと、この受付の確定した記録の両方がある。［書きかけ］のタブ（15.2・15.5） |
| `ng-both-record.html` | 同じ受付で［確定した記録］のタブを開いた。保存していない入力がある（15.2・15.7） |
| `ng-draft.html` | N：下書き。見出しの行のボタンが最も多い状態（15.5） |
| `ng-correction.html` | N：訂正の下書き。見出しの行と下の帯の文・ボタンが最も長い状態（15.7） |
| `ng-confirm.html` | N：確定の窓。時刻を直していない場合（15.6） |
| `ng-record.html` | N：確定した記録。自分の記録（ボタンが最も多い）と、別の管理栄養士の「依頼なし」の記録（15.7） |
| `ng-void.html` | N：取消の窓（15.7） |
| `ng-unread.html` | NU1（15.8） |
| `ng-read.html` | NV：「訂正あり（未読）」を開いた直後（15.9） |
| `ng-exam.html` | X：依頼の札と、参照の面の「栄養指導」のタブ（15.10） |
| `ng-states.html` | 状態ごとの表示の台紙（15.11） |
| `ng.css` | 上の見本で足す見た目 |

**1段に入ること**：1366 の幅で、記録の面の見出しの行・記録の札の行・下の帯のボタンは、最も多い状態（`ng-draft`・`ng-correction`・`ng-record`）でも1段に入る。操作の結果で出入りする［入れる前に戻す］は［テンプレート］の**左**に置き、出入りしてもほかのボタンの位置を動かさない（PR #1082・#1088 の押し間違いの形）。

### 15.2 N の配置と優先順位

見出しの行：「栄養指導　対象：患者ID ○○　氏名」、受付（日・時刻・診療科・担当）、受付の状態、［栄養指導の一覧に戻る］。左に参照の面、右に記録の面、下に操作の帯。面ごとにスクロールし、見出しの行と帯は動かない。

左の参照の面は、上から次の順に積む（F-栄養-3 の最優先の順。タブに分けない。依頼・値・前回を見比べながら書くため）。

1. **依頼**：依頼の状態の札（NQ1・NW1 と同じ言葉）、依頼した医師と確定の日時、目的・指導してほしいこと・注意点の**全文**（切らない。HZ-536）。空の欄は「記載なし」。「依頼なし」の記録では「依頼なし」と出す。書き始める前は、選んでいる依頼を出し、まだ選んでいなければ「依頼を選ぶと、ここに出ます」。
   - 「依頼なし」と出すのは、出している記録がどれも「依頼なし」のときだけにする（HZ-532）。取消していない記録がなく、取消した記録だけのときは、その記録の依頼を出す（書き直すときに選ぶ依頼が分かる）。取消した記録がどれも「依頼なし」なら「取消していない記録がないため、依頼を出していません。」、記録を読み込む間は「記録を読み込むと、ここに出ます。」と出す（#1126 の PR #1160）。
2. **身長・体重と検査の値**：項目ごとに新しい順に3回。値のすぐ下に日付（本日なら「本日 12/12」。今年でなければ年も）を出す。身長・体重（予診）を先に、検査は API の並びのまま5項目まで出し、残りは［検査結果をすべて見る（ほか N項目）］。
   - 検査の値には、値を読むその場所に「未確認」「訂正あり（第N版）」「取り込めていない訂正あり」を出す（`ui-guidelines.md` 4節の検査結果の印）。
   - 値は届いた文字のまま出す（`valueText`。数に直さない。HZ-529）。
   - 検査会社の印（H・HH など）と基準範囲との比べは、この表には出さない。印がないことを「範囲内」と読ませないよう、段の見出しの下に「基準範囲・検査会社の印は、この表に出していません。」といつも出す（印は［検査結果をすべて見る］の先で見る）。印も出す形にするかは、値の表を作る実装の PR で、表の幅を測って決める（15.15 の未決4）。
   - 目標値との比べ、上がった・下がったの印、文の評価は出さない（ADR-0007、REQ-603 の3）。
   - 項目ごとに3回とするのは、同じ日付の列で並べると、体重だけを測った日が続いたときに HbA1c が表から消えるため。根拠の種類：一般の原則（近い位置に置いたものをまとまりとして読む。値と日付を離すと、別の日の値を今日のものと読む）。
3. **前回の栄養指導**：この患者の、今の受付より前の、取消していない確定した記録のうち最も新しいもの1件。日付、状態、書いた人、時間・形、依頼、4欄。［過去の栄養指導をすべて見る］は H を種類「栄養指導の記録」で絞って開く。前回の文を今の欄へ写す操作は置かない（4.4 と同じ理由）。

右の記録の面は、「書き始める前」（15.4）、「書きかけ」（15.5）、「確定した記録」（15.7）のどれかを出す。**どの記録にも、訂正・取消・破棄のできる札まで、書きかけを確定・破棄せずに着けること**を、次の決まりで守る（コードのレビュー M1）。

**タブ**（`ng-both-draft.html`・`ng-both-record.html`）：この受付に、自分の書きかけ（訂正の下書きを含む）と、確定した記録か取消した記録（書いた人によらない）の両方があるとき、記録の面の上に1段のタブ［書きかけ（1件）］［確定した記録（2件・取消 1件）］を出す（取消がなければ「・取消 0件」は書かない）。片方しかなければタブを出さず、その面だけを出す。件数が増えても段は増えない（記録ごとのタブにすると、件数で折れて4欄が縮む）。根拠の種類：一般の原則（今ある物を隠すときは、あることと行き方を見える所に残す）。

- ［書きかけ］：1件ならその下書き（15.5）。2件以上なら、見出し「この受付の書きかけ」と、15.4 の0 と同じ行の並び（この受付の分だけ）を出し、［開く］で1件を開く。開いた後は、タブの段の右の端に［書きかけの並びに戻る］。
- ［確定した記録］：15.7 の札を、自分の記録、別の管理栄養士の記録の順に並べる（それぞれ指導を始めた時刻の新しい順。直す操作のある札が先に見える）。下の帯も 15.7 のものに替わる。左の「依頼」の段は、並べた札の依頼をすべて出す（1つなら今までと同じ。「依頼なし」の札だけなら「依頼なし」）。
- **保存していない入力**：タブを切り替えるとき、画面を離れるときと同じ保存を送る。**保存できなくても切り替えは止めない**（止めると、時刻の誤りや通信の失敗の間、取消に着けない）。入力は画面に持ち続け、［書きかけ］に戻ると元のまま出す。残っている間は、タブの名前を［書きかけ（1件・保存していない入力あり）］にする。［確定した記録］で取消・読み直しをしても、書きかけの入力を消さない。
- **別の書きかけを開くとき**（並びの［開く］、札の［訂正する］［書きかけの訂正を開く］）は、今の書きかけを保存できてから開く（入力の欄を持つ書きかけは、いつも1つ）。保存できなければ開かず、「今の書きかけを保存できていないため、開いていません。［書きかけ］のタブで直してください。」と出す。取消はこの条件にかからない。保存できたら、今の書きかけの欄をその時点で閉じ、開く記録の応答が届くまで「栄養指導の記録を読み込んでいます…」だけを出す（帯の保存・確定・破棄も出さない）。前の欄を出したままにすると、応答が遅い間に、開いたつもりの記録の文を前の書きかけに書ける（HZ-110。#1126 の PR #1160）。読めなかったときも前の欄に戻さず、失敗の文と［読み直す］を出す。
- 画面を離れる・別の患者を開く・ロックの前の保存と知らせ（UI-3-8）は、どちらのタブを開いていても、書きかけの入力に対して同じに働く。

**開いたときに出す面**（上から先に当たるもの）：

| 入口 | 状態 | 出す面 |
| --- | --- | --- |
| H の自分の記録の行の［栄養指導の画面で開く］ | 確定・訂正あり・取消の行 | その記録の受付の［確定した記録］。**選んだ記録の札**までスクロールし、見出しにフォーカス（取消の札は［取消した記録を見る］を開いた形）。書きかけがあっても、書きかけを先に出さない。15.4 の0 の並びも出さない |
| 同上 | 自分の下書きの行 | その下書き |
| NQ1 の［書きかけの記録を開く］ | その依頼の自分の書きかけが1件（2件以上は 15.4 の0） | その下書き |
| NQ1 の［栄養指導の記録を書く］ | 自分の書きかけがどこかにある（その依頼のものではない） | 15.4 の0 の並び（自動で開かない） |
| 同上 | 自分の書きかけがない | 15.4 の1・2（その依頼を選んだ状態） |
| 左の列の［栄養指導］ | 自分の書きかけが全部で1件で、今日のただ1つの受付のもの | その下書き（タブで確定した記録に移れる） |
| 同上 | 自分の書きかけがほかの受付にある、2件以上ある | 15.4 の0 の並び |
| 同上 | 自分の書きかけがなく、今日の受付が1つで、確定か取消した記録がある | ［確定した記録］ |
| 同上 | それ以外 | 15.4 の1 |

**組み合わせごとの行き先**（1つの受付の中。どの行でも、自分の確定した記録の［訂正する］［取消にする］に着ける）：

| この受付にあるもの | 出るもの | 自分の確定した記録の訂正・取消 |
| --- | --- | --- |
| 自分の下書きだけ | 下書き（タブなし） | ない（破棄は下書きの帯） |
| 自分の確定した記録だけ | 札（タブなし） | 札の［訂正する］［取消にする］ |
| 自分の下書き＋自分の確定した記録 | タブ2つ | ［確定した記録］の札。下書きは残る |
| 自分の下書き＋別の管理栄養士の確定した記録 | タブ2つ | ない（同僚の札は読むだけ。15.7） |
| 自分の下書き＋自分の確定した記録＋別の管理栄養士の確定した記録 | タブ2つ。札は2枚 | 自分の札だけ |
| 自分の確定した記録＋その記録の訂正の下書き | タブ2つ。札は今の版 | 札は［訂正する］［取消にする］の代わりに［書きかけの訂正を開く］と「取消にするには、先に訂正をやめてください。」。［訂正をやめる（下書きを破棄）］の後に取消できる（サーバーが 409 `open-draft-exists` で断るのと同じ条件） |
| 上＋自分の新しい下書き、または別の記録の訂正の下書き | タブ2つ。［書きかけ］は並び | 記録ごとに上の行のとおり |
| 自分の下書き＋取消した記録だけ | タブ2つ（「確定した記録（0件・取消 1件）」） | ない（取消は戻せない。中身は畳んで読める） |
| 別の管理栄養士の下書き（＋上のどれか） | ［確定した記録］と書き始める前の面に「下書きあり（架空 菜々）」。タブの件数に数えない | 変わらない |

別の受付（前の日、今日のもう1つの受付）にある確定した記録へは、H の行から着く。N で受付が決まっていれば、書き始める前の面からも着ける（15.4 の1）。

操作の後に出す面：確定・訂正の確定・取消の後は［確定した記録］。破棄の後は、この受付に確定した記録があれば［確定した記録］、なければ残る書きかけ、それもなければ 15.4。フォーカスは完了の知らせ（15.12）。

1920 では左を 34% に広げるだけで、面は増やさない。

### 15.3 依頼の画面 NQ1 に足す入口

- 引き受けた依頼（取消していない）では、下の帯に［栄養指導の記録を書く］（`primary`）を出す。引き受けの後に消える［依頼を引き受ける］と同じ場所になる。**同じ場所に別の操作が来るので**、［依頼を引き受ける］の応答の後、完了の知らせが出てから 600ms の間は新しいボタンを押せない形にし、2回押しで次の画面へ進まないようにする。進んでも下書きは作られない（15.4 で1手ある）。フォーカスは完了の知らせに置く（UI-7-6。今の NQ1 と同じ）。
- この依頼に**自分の**書きかけ（`records.myDrafts`。15.13 の頼み A8）があれば、名前を［書きかけの記録を開く］にし、帯の文に受付の日を出す（「2026/12/10 の受付に、あなたの書きかけがあります。」）。押すと、その書きかけの受付の N を開く（今日の受付を開かない）。この依頼の書きかけが2つ以上なら 15.4 の0 の並びを開く。
- **別の管理栄養士の**書きかけだけがあるときは、ボタンは［栄養指導の記録を書く］のままにし、帯の文に「別の管理栄養士（架空 菜々）の書きかけがあります。二重に書かないよう、書いている職員に確かめてください。」と出す（`records.otherDraftAuthors`。A8）。`openDraftCount` だけで「書きかけ」と出さない（別の職員の下書きも数えるため）。
- 取消した依頼・引き受けていない依頼には、このボタンを出さない（前書きの3。押せない形でも出さない）。
- 押すと、N をその依頼を選んだ状態で開く。ただし、この患者に自分の**別の**書きかけ（別の依頼・「依頼なし」）があれば、自動で開かず、15.4 の0 の並びを先に出す。NQ1 の「開いた回」の印（依頼メモ 14.4）を N に引き継ぎ、依頼の患者が開いている患者と違えば開かない。

### 15.4 N：書き始める前

15.2 の「開いたときに出す面」で当たったとき、または［別の栄養指導の記録を書く］を押したとき。`ng-start.html`・`ng-resume.html`。

0. **自分の書きかけ**（受付を決める前。`ng-resume.html`）：`linkable` の `myOpenDrafts`（A8）で、この患者の自分の書きかけを、受付の日・「依頼なし」・訂正の下書きによらずすべて読む。
   - 1つもなければ、何も出さずに1へ進む。
   - 書きかけが全部で1つで、それが今日のただ1つの受付のもので、**左の列から来たとき**だけ、その下書きを自動で開く（15.5）。H から来たときは、選んだ記録を開く（15.2）。
   - NQ1 で依頼を選んで来て、その依頼の書きかけでないものだけがあるときは、1つでも自動で開かず、並びを出す。並びの上の文を「選んだ依頼（架空 二郎 11/14 11:02 確定）とは別の書きかけがあります。選んだ依頼の指導を、この書きかけに書かないでください。」（注意の見た目）に替え、行に「別の依頼の書きかけ」か「依頼なしの書きかけ」を足す。［開く］を押したら、選んだ依頼は引き継がない（下書きの依頼は変えられない）。理由：自動で開くと、選んだ依頼の指導を別の依頼の記録に書いて確定し、選んだ依頼の医師には知らせが出ない（HZ-532。臨床安全の R9）。
   - それ以外（ほかの受付にある、2つ以上ある）は、受付を自動で決めず、右の面に「この患者には、あなたの書きかけの記録があります。同じ指導の続きなら、書きかけを開いてください。」と並びを出す。行は、受付の日（曜日）・時刻・診療科、「下書き」か「訂正の下書き（第N版）」、「依頼：依頼した医師（確定の日時）」か「依頼なし」、書き始めた日時、［開く］。並びは API のまま（最後に保存した日時の古い順。置き去りのものが先）。訂正の下書きでは、書き始めた日時の代わりに「最後に保存 12/11 09:35」と、**最後に保存した日時**と分かる名前を付けて出す（A8 の `lastDraftedAt`。訂正を書き始めた日時は DB になく、`draftStartedAt` は null で返る。7.7）。
   - 並びの下に［別の指導の記録を新しく書く］（普通のボタン）。押すと1へ進む（NQ1 で選んだ依頼は選んだまま）。止めない（1つの依頼で、日を分けて2回指導することがある）。書きかけのある受付では新しい記録を作れない（1）ので、今日の受付にあるときは「本日 09:55 の受付では、この書きかけを確定するか破棄するまで、新しい記録を書き始められません。」と並びの下に出す。
   - `linkable` を読めない間・読めなかったときは、「書きかけの記録があるか確かめられませんでした。［読み直す］」と出し、書き始めるボタンを出さない。
   - 理由：同じ指導を2つの受付に書いて確定すると、別の日の指導として残り、会計連携にもその日付で渡る。`open-draft-exists` は同じ受付しか見ない（6.1 の手順6）ので、サーバーでは止まらない。根拠の種類：一般の原則（やりかけの仕事は、新しい仕事を始める前に見せる）。
1. **指導した受付**：今日の取消でない受付が1つなら、それを文字で出し、選ばせない。2つ以上なら、どれも選んでいない状態でラジオを並べる（受付の日・時刻・診療科・担当・状態）。［別の日の受付を選ぶ］で、14日前までの受付を同じ形で足す（指導の後にまとめて書く場面。15.13 の頼み A2）。NW1 の行の受付を黙って使わない（依頼の受付でも先頭の受付でもありうるため）。
   - **自分の書きかけがある受付**は、押せない形にして「あなたの書きかけがあります。確定するか破棄するまで、この受付では書き始められません。」と［書きかけの記録を開く］を出す（409 `open-draft-exists` を先に知らせる）。今日の受付が1つでこれに当たるときは、自動で決めず、［別の日の受付を選ぶ］を出す。
   - 受付が決まったら、その受付の記録（7.2）を読み、確定か取消した記録があれば「この受付には、確定した記録が N件あります。」と［確定した記録を見る］を出す（15.2 の［確定した記録］へ移る）。書き始めは止めない。
   - 14日の根拠の種類：【推測】（まとめて書くのは当日か翌営業日で、連休を挟んでも足りる）。
2. **どの依頼の指導ですか（書き始めた後は変えられません）**：`linkable` の行と「依頼なし」のラジオ。行に、目的（全文）、依頼した医師、確定の日時、依頼を出した受付の日を並べる（前書きの2）。既に確定した記録があれば「確定した記録が N件あります」、自分の書きかけがあれば「あなたの書きかけがあります（2026/12/10 の受付）」、別の管理栄養士の書きかけがあれば「別の管理栄養士（架空 菜々）の書きかけがあります」（A8）。
   - 自分の書きかけがある依頼を選んだときは、行の下に「この依頼には、2026/12/10 の受付にあなたの書きかけがあります。同じ指導なら、新しく書かずに書きかけを開いてください。」と［書きかけの記録を開く］を出す（止めない）。
   - NQ1 から来たときは、その依頼を選んだ状態で開く。左の列から来たときは、依頼が1件でも**何も選ばない**（1件だからと選んでおくと、依頼のない指導を結び付ける。HZ-532）。
   - 選んだ受付の診療日より後に出された依頼は、押せない形にして「この受付の後に出された依頼です」と出す（409 `nutrition-request-after-guidance` を先に知らせる）。
   - 「依頼なし」を選んだときだけ、行の下に知らせる（14節の4・12節の (b) への答え：**知らせる。止めない**）。
     - 結び付けられる依頼がある：「この患者には、引き受けた依頼が N件あります。その依頼の指導なら、依頼を選んでください。」
     - 引き受けていない依頼がある：「この患者には、まだ引き受けていない依頼が N件あります。その依頼の指導なら、先に依頼を引き受けてください。」と［栄養指導の一覧を開く］
     - 取消した依頼がある：「この患者の依頼が N件、取消されています。取消された依頼の内容で指導していないか確かめてください。」（中身は出さない）。数えるのは、引き受けた後に取消され、まだ取消を確かめていない依頼（**日付によらない**。NW1 に「取消」で残っているものと同じ）と、14日以内に取消したほかの依頼。
     - 3つとも「注意」の知らせの形で出す（見本 `ng-start.html`）。
     - 選んだら、知らせが見える所まで面を送る。フォーカスは「依頼なし」のラジオに残す。依頼の目的は1000字まで入り、送らないと知らせが画面の下に隠れて、気づかずに書き始める（PR #1160 の画面の確認 U9）。
     - 止めない理由：依頼のない指導は REQ-306 の1 で認めている。確かめの窓を足すと、毎回の書き始めの手数が増える。
3. 下の帯：選んだ依頼の要約と［栄養指導の記録を書き始める］（`primary`）。選び終えるまで押せない形で、「受付を選んでください」「依頼か「依頼なし」を選んでください」と出す。要約（「依頼：依頼した医師　目的」か「依頼なし」）は1行で、「依頼なし」には、2 の知らせに出す件数を続ける（「依頼なし（引き受けた依頼 1件・まだ引き受けていない依頼 1件・取消された依頼 1件）」。0件のものは書かず、どれも0件なら「依頼なし」だけ。面を送って知らせが見えなくなっても、押すボタンの横で気づけるようにする）。入らない分は「…」で切る（全文は 2 の行と左の「依頼」の段にある）。帯はいつも1段で、ボタンは右端から動かない（目的は1000字まで入るので、折り返すと帯が面を押しつぶす）。
4. 押すと作成（6.1）を送る。下書きが開いたら、フォーカスを S の欄に置く。

依頼の結び付けは後から変えられない（ADR-0053）ので、NQ1 からの1手で作成まで済ませず、受付・依頼・患者を1つの画面に並べてから書き始める。根拠の種類：一般の原則（戻せない選びは、選んだ内容が見える所で行わせる）。

### 15.5 N：下書き

`ng-draft.html`。この受付に確定した記録もあるとき、自分の下書きが2つ以上あるときの行き来は 15.2 のタブ（`ng-both-draft.html`）。

- 見出しの行：「下書き」、「依頼：架空 一郎（12/12 10:21 確定）」か「依頼なし」、［入れる前に戻す］、［テンプレート］。
- 2行目：
  - **指導を始めた時刻**：日付は受付の診療日を文字で固定し、時刻だけを文字の欄（`HH:MM`）で入れる。日付は受付の診療日の中しか確定できない（6.3）ので、選ばせない。作成した時刻が入った状態で始まり、欄の下に「書き始めた時刻が入っています」と、直すまで出す。`clinicalAtOutsideServiceDate` が true のとき（別の日の受付にまとめて書いたとき）は、欄を**空**にし、「指導した時刻を入れてください」と出す。直していない間は、読んだ `clinicalAt` をそのまま送る。
  - **時間**：分の欄（1〜600 の整数）と「分」。**形**：個別・集団のラジオ。どちらも選ばれていない・空で始まる（前書きの5）。既定・よく使う値の候補は出さない。
- 4欄：S（患者の訴え）、O（食事・体重・検査で分かったこと）、A（評価）、P（計画）。空で始まる。頭文字と S・A・P の名前は診察画面と同じにする（同じ欄を別の名前にしない。UI-4-2 の考え方）。O だけは、診察を行わないので言い換える。
- 依頼・前回・値を欄に写す操作は置かない（前書きの5）。O欄への引用（#535）も栄養指導では作らない（4.4）。
- **テンプレート**：`record-templates.md` 14節の窓と約束をそのまま使う（`target=nutrition_guidance`）。［記録に入れる］は欄の後ろに足すだけで、時刻・時間・形には触れず、窓を閉じただけでは保存も確定もしない。知らせは「テンプレートの文を S・P に足しました。まだ確定していません。」。足した欄に「＋N行」。［入れる前に戻す］は、欄を手で直すか［下書きを保存する］を押すと消える（自動の保存では消えない。同 14.5。3秒で消えると戻せないため）。別の画面の保存と重なって4欄のどれかが別の画面の文に替わったとき・欄を選ぶ表示に入ったときも消える（自動の保存で分かったときも。`visit-flow.md` 14.6.1 の2、CF-V13。#1598）。書きかけのタブや並びから離れたときも消える。押せないのは、保存の衝突を解いている間・もう保存できない下書き・確かめの窓を開いている間・受付が取消のとき。押した後のフォーカスは 15.12 のとおり［テンプレート］（同 14.5 の「足した最初の欄」と違う）。管理栄養士が自分のテンプレートを作る画面 TP は #1126 で出した（同 14.6・14.9。テンプレートがないときの文が、左の列の［記録のテンプレート］へ案内するため）。
- 下の帯：［下書きを保存する］（`primary`）、保存の状態（「保存しました（10:58）」「保存していない入力があります」）、［下書きを破棄する］、確定できない理由、［内容を確かめて確定する］（`heavy`）。
- 自動の保存・画面を離れるときの保存・ロックの前の保存は、診察画面の記録と同じ仕組みと間隔を使う。自動の保存は `clinicalAt` を直さない。
- 確定できない理由（帯に1つ、上から先に当たるもの）：「指導を始めた時刻を入れてください」「時間（分）を入れてください」「形を選んでください」「S・O・A・P のどれかを書いてください」「保存できていない入力があります」。押せない形にし、理由の文の隣に、その欄へ移るボタンは置かない（帯が2段になる。欄は同じ画面に見えている）。
- 管理栄養士の画面に、医師の SOAP を書く・確定する入口は出さない（前書きの8）。

### 15.6 N：確定の窓（前書きの2・9）

`ng-confirm.html`。VD-5-7 の並び。最初のフォーカスは見出し。

1. 「栄養指導の記録を確定する」、患者の枠、受付の行。
2. 「次の内容を確定します。確定した後に直すときは、理由を書いて訂正します。」
3. **指導を始めた時刻・時間・形**を太い枠で、内容の区画の**外**に出す（スクロールで隠れない）。時刻を直していなければ、同じ枠に「書き始めた時刻のままです。違うときは［やめる］で戻って直してください」（注意の見た目）。
   - 前書きの9の答え：**作成のときに選ばせず、確定の窓で見直させる**。作成のときに選ばせると、指導しながら書く場面（CASE-01 の場面8）で終わっていない指導の時刻を先に尋ねることになり、既定のまま進む癖がつく。直していないことを確定の直前に文字で出すほうが、まとめて書いた誤りに気づける。根拠の種類：一般の原則（誤りの知らせは、取り消せない操作の直前に、直す値の隣に出す）。
   - 「直していない」の決め方：版1の下書きで、`clinicalAt` と作成の時刻（15.13 の頼み A1 の `draftStartedAt`）が分まで同じ（直して同じ分に戻したときも出る。直した操作を覚えず、値だけで決める）。訂正の窓では出さない。
4. 内容の区画（ここだけスクロール）：依頼（依頼した医師・確定の日時・目的の全文）か「依頼なし」、S・O・A・P（空の欄は「記載なし」）。
5. ［やめる］…［確定する］。

確定の後：記録の面を 15.7 の札に替え、「栄養指導の記録を確定しました（11:02）。」を札の上に出し、フォーカスを知らせに置く。依頼のある記録では「依頼した医師の画面に「未読」と出ます。」を続ける。

### 15.7 N：確定した記録、訂正・取消・破棄

`ng-record.html`・`ng-correction.html`・`ng-void.html`。`record-corrections.md` 16節の形・言葉と、今の画面の部品（取消した内容・版の段・理由の欄・患者の行）を使う。違うところだけを書く。

- 札：状態（「確定」「訂正あり（第N版）」「取消」）、書いた人と日時、［版を見る］、自分の記録には［訂正する］［取消にする］。時刻・時間・形・書いた人、依頼か「依頼なし」、4欄。
- 自分の別の書きかけがこの受付にあっても、［訂正する］［取消にする］を出す（サーバーが断るのは、**その記録の**訂正の下書きがあるときだけ）。その記録の訂正の下書きがあるときの札は 15.2 の表。
- 別の管理栄養士の記録には［訂正する］［取消にする］を出さず、「訂正・取消は、書いた管理栄養士だけができます。」と出す。
- 取消した記録の4欄・時刻・時間・形・依頼は既定で畳み、［取消した内容を見る］で開く（前書きの7）。札には取消した人・日時・理由を出す。帯に「取消 N件」と［取消した記録を見る］。
- ［別の栄養指導の記録を書く］は帯に置く（1つの受付に2つ目は少ないので `primary` にしない）。この受付に自分の下書き（訂正の下書きを含む）がある間は出さない（作成が 409 `open-draft-exists` で断られるため）。代わりに帯に「新しい記録は、書きかけを確定するか破棄した後に書き始められます。」と出す。
- **訂正の下書き**：見出しの行に「訂正の下書き（第3版。元：第2版）」と「今の記録は第2版のままです」。2行目の前に「訂正の理由（必須）」。依頼は左の面に出し、見出しの行に重ねない（重ねると［テンプレート］が2段目に落ちた。見本で確かめて直した）。破棄のボタンは［訂正をやめる（下書きを破棄）］、確定は［内容を確かめて訂正を確定する］。窓には、今の版と訂正の後の違いを `record-corrections.md` 16.4 のとおり出し、時刻・時間・形の違いも同じ形で並べる。
- 訂正の確定の後：「訂正を確定しました（11:20）。依頼した医師の画面に、未読の記録として出ます。」（依頼なしなら後ろの文を出さない）。「訂正あり（未読）」と言い切らない（医師が前の版を読んでいなければ「未読」と出る。管理栄養士の画面では、読んだかどうかが分からない）。
- **取消の窓**の文：「次の記録を取消にします。取消は元に戻せません。記録は「取消」の印を付けて残ります。」。依頼のある記録では、続けて「依頼した医師がこの記録を読んでいたときは、医師の画面に「取消」と出ます。」（読む前の取消は知らせが出ない。3.5）。最後に「別の患者に書いていたときは、取消の後、正しい患者を開いて新しく書いてください。」。写す操作は置かない（6.4）。
- 取消の理由の欄に「取り違えた相手の患者の氏名・患者IDを書かないでください（理由は、この患者の記録を読める職員に見えます）。」と添える（理由は医師の NV・H にも出る。依頼の取消の窓（依頼メモ 14.6、HZ-535）と同じ形）。
- 取消の後の完了の知らせは、依頼の記録を読み直してから、残りに合わせて足す。
  - この依頼に、ほかに生きている記録がない：「依頼は記録なしに戻りました。指導をやり直すときは、新しく書いてください。」（NW1 に残る）
  - ほかに確定した記録がある：「この依頼には、ほかに確定した記録が N件あります。依頼は「記録なし」に戻りません。書き直すときは、忘れないよう続けて書いてください。」（NW1 に「記録なし」で出てこないので、後に回すと漏れる）
  - ほかに書きかけだけがある：「この依頼には、書きかけの記録が残っています。」
  - この受付に自分の別の書きかけがあるときは、上の「新しく書いてください」「続けて書いてください」の代わりに「書き直すときは、この受付の書きかけを確定するか破棄した後に、新しく書いてください。」と出す（書き始めるボタンが出ていないため）。
  - 読み直せなかったとき・依頼なしのときは、依頼の文を出さない。
- **破棄の窓**：`record-corrections.md` 16.6 のとおり理由つき。依頼のある版1の破棄で、その依頼にほかの生きている記録がないときだけ「依頼は「引き受け済み（記録なし）」に戻ります。」を足す。破棄の後の知らせは、取消の後と同じ分け方にする。
- 前の日の受付の自分の記録は、H の行の［栄養指導の画面で開く］から、その受付の N でその記録の札を開いて訂正・取消する（15.2）。見出しの行の受付は「2026/12/10 14:30 受付」のように日付で書き、「本日」と書かない。
- 受付が取消されている受付では、書く操作をどれも出さない。

### 15.8 医師：未読の一覧 NU1

`ng-unread.html`。自分が依頼した記録だけ（6.7）。

- 見出し：「栄養指導の記録・未読」、状態ごとの件数、読んだ時刻、［一覧を読み直す］。説明の1文「あなたが出した依頼の記録だけが出ます。開いて［読んだ］を押すと一覧から外れます。」
- 列：状態、患者ID、氏名（カナ・同じ読みの印）、生年月日（年齢）、性別、指導した日（曜日）・時刻・時間・形、書いた管理栄養士・確定か取消の日時。
- 状態の文字：「未読」（`unread`）、「訂正あり（未読）」（`unread_corrected`）、「取消（未確かめ）」（`voided_unacknowledged`）。知らない値は「不明な状態（値）」。
- 並び：API の並びのまま。取消（未確かめ）だけを先頭に集める（読んだ内容で判断しているおそれがあり、気づくのが遅れると困るため。根拠の種類：一般の原則。急ぐものを先に置く）。
- 行を選ぶと下の帯に患者の識別と［患者を開いて記録を読む］。患者を開く共通の仕組み（#224）を通し、今日の受付がない患者では今の「開く理由」の窓が先に出る。一覧に［読んだ］を置かない（前書きの6、UI-5-9 と同じ考え方）。
- 100件で切れたら「新しい 100件だけを出しています。読むと、続きが出ます。古い記録の取消（未確かめ）が、まだ出ていないことがあります。」（API は確定の新しい順に切ってから返すので、画面で先頭に集める前に古い取消が落ちうる。切る前に取消を先に並べる直しは、本番前に行う。15.15 の未決5）。
- 0件：「読んでいない栄養指導の記録はありません。」。読み込みの失敗と分ける。
- 左の列の件数は、自動の読み直しの口（15.13 の頼み A4）で更新し、一覧は自動で読み直さない。

### 15.9 医師：記録を読む NV

`ng-read.html`。

- 左：あなたの依頼（目的・指導してほしいこと・注意点の全文）と、版の並び（版・確定の日時・「読んだ」か「未読」か・［第N版を見る］）、訂正の理由。
- 右：**今の版**の札。状態（15.8 と同じ文字。読み終えていれば「読んだ（12/12 11:31）」。日時は、いま［読んだ］を押したときだけ応答の `readAt` で出し、開き直したときは「読んだ」だけ）、時刻・時間・形、書いた人、4欄。
- 前の版を表示している間の札は「訂正済み（第N版に置き換え）」とし、札の地を灰系にする（過去の記録 H の版の段と同じ。UI-4-2）。「訂正あり」と出すのは今の版だけ（#1126 の PR #1160）。版の番号（「第1版（前の版。今の版ではありません）」）は、中身を待つ間も見出しに出す（版を切り替えるとフォーカスが見出しに移り、どの版に替わったかを読み上げで伝えるため。15.12）。
- 版の並びの「未読」は、依頼した医師がまだ読んでいない版に出す。取消した記録では出さない（取消した記録は読むよう促さず、確かめる操作を別に置くため。取消の前に読んだ版の「読んだ」は出す）。
- 下の帯：「［読んだ］は、いま表示している第2版に付きます。」と［読んだ］（`primary`）。
- ［読んだ］は、今の版を全部読み込めて、依頼した医師で、`readStateForViewer` が `unread`・`unread_corrected` のときだけ出す。前の版を表示している間は出さず、［今の版に戻る］を出す。送る `versionId` は**表示した版**。
- ［読んだ］に確かめの窓は置かない（軽い操作。消えるのは一覧の行だけで、記録と版は残る）。押した後は、札の状態が「読んだ」に変わり、「読んだと記録しました（11:32）。」を帯に出してフォーカスを置く。画面は自動で移らない。帯のボタンは［未読の一覧に戻る］だけになる（［読んだ］と同じ場所には置かず、見出しの行の右端のまま）。
- **取消（未確かめ）**：4欄は畳む。「前に読んだ記録が取消されました。前に読んだ内容で判断していないか確かめてください。」、取消した人・日時・理由、［取消した内容を見る］、帯に［取消を確かめたと記録する］。NQ1 の同じ操作と同じ言葉にする。
- 依頼した医師でない医師：同じ画面で読めるが［読んだ］を出さず、「［読んだ］は、依頼した医師（架空 一郎）だけが付けられます。」。
- 読む前に取消された記録（`voided`）：「取消」と出し、4欄は畳む。操作は出さない。
- 医師の画面に、栄養指導の記録を書く・訂正する・取消す入口は出さない（前書きの8）。

### 15.10 医師：診察画面と過去の記録

- **診察画面 X の指示の面「依頼」**（`ng-exam.html`、取消は `ng-states.html`）：確定した依頼の札に、今の「記録あり（N件）」に続けて「栄養指導の記録あり（未読）」「訂正あり（未読）」を、取消した記録があれば「引き受け済み（記録なし）」などの状態に続けて「取消（未確かめ）」を出す。取消は `records.finalized` に**入らない**（`NutritionRecordStore.GetByRequestsAsync` が除く）ので、頼み A7 の `records.voided` で出す。医師が依頼も取消した後の札（`cancelled` の行）でも、未確かめの間は出す。A7 が入るまでは、札だけに頼らない（NU1 とタブの件数（A6）には出る）。［記録を読む］は、画面を移らずに X.参照の「栄養指導」のタブを開き、その記録を開いた状態にする（書きかけの SOAP を離れない）。記録が2件以上なら、確定（取消なら取消）の日時と書いた人を付けて1件ずつ並べる。
- **依頼の取消ができない理由の文**：生きている記録がある依頼の札と、409 `nutrition-request-has-records` の文を「栄養指導の記録があるため、取消できません。指導が正しく行われているなら、依頼は取消さずに残してください。別の患者に出したなど、依頼が誤っていたときは、書いた管理栄養士（架空 栄子）に直接伝えて、書きかけの破棄か、記録の取消をしてもらってください。その後で取消できます。」にする（書き手は 409 の `records[].author`、札では `finalized[].author` と A8 の `otherDraftAuthors`）。条件を先に書くのは、「もう要らない」だけの取消のために、正しく行った指導の記録まで取消させないため（臨床安全の R10）。札では、この文が［依頼を取消にする］の代わりに出る（ボタンは出さない）。今の文は、次にすることを書いていない。理由は 15.11 の「書く間に、医師が依頼を取消そうとした」。
- **X.参照「栄養指導」のタブ**（体験の設計 5.2 で予定していた置き場）：この患者の栄養指導の記録を、「本日」「前回から」の組（同 5.2 の参照の面の決まり）で新しい順に並べる。開いているのは1件だけで、はじめは、札の［記録を読む］で選んだもの、なければ取消（未確かめ）の最も新しいもの、未読・訂正あり（未読）の最も新しいもの、どれもなければ最も新しいもの、の順で決める（NU1 と同じく取消を先にする）。ほかは日付・状態・書いた人の1行と［開く］。
  - 開いた1件には NV の右の札と同じもの（状態、版、時刻・時間・形、依頼か「依頼なし」、4欄）を出し、**最後に**［読んだ］を置く。出す条件・送る版・409 の扱いは 15.9 と同じ。X の `primary` は［下書きを保存する］なので、ここの［読んだ］は普通のボタンにする。
  - 取消（未確かめ）は 15.9 と同じ文と［取消を確かめたと記録する］。
  - タブの名前は「栄養指導」。未読・未確かめがあるときだけ「栄養指導（未読 1）」（取消の未確かめも数える。UI-4-4）。置き場は［検査結果］の前（実装で決めた。#1126 の PR #1160）。見本 `ng-exam.html` と体験の設計 5.2 の図は最後に置くが、検査のタブの名前が「検査結果（未確認 0・受診時に説明 1）」のように長くなったため、最後に置くと 1366 の幅で3段に折れ、面の中身が1段分隠れる（V-12 の［受診時に説明したと記録する］が切れた）。前に置くと2段に収まり、ほかの4つのタブの段は変わらない。検査のない患者では、前は1段だったタブが2段になるので、低い画面（高さ700px以下）では「予診」の見出しの上下の余白を詰め、血圧の値が見えるようにする（V-04）。
  - **読む時点**：依頼の札とタブは、それぞれのタブを開いたとき（［記録を読む］で開いたときも）、［読み直す］を押したとき、［読んだ］・取消の確かめの後に読む（後の2つは、札とタブの件数を両方読み直す）。参照のタブの並びは、タブの名前に件数を出すため、診察画面を開いたときにも1回読む（7.7）。並びを読む前と、読めなかったときのタブの名前は「栄養指導」だけにし、0件とは書かない（読めなかったことは、タブの中に文で出す）。記録の中身（4欄）は、タブを開くまで読まない。「本日」の組は、参照の面のほかのタブと同じく、開いている受付の診療日で決める（端末の時計で決めない）。どちらも閲覧の記録が残る読みなので、自動では読まない。左の列の件数（A4）だけが先に変わることがあるので、札の面とタブに読んだ時刻（「11:30 時点」）と［読み直す］を出す。左の列の件数は全部の患者の合計で、この患者の分とは限らないため、変わってもタブに印を付けない。
  - S・O・A・P へ写す操作は置かない。看護師など、依頼した医師でない職員が X を開いたときは［読んだ］を出さない。
- **過去の記録 H の行**：見出し「診療の日時 2026/12/12 10:40　栄養指導の記録」、状態、書いた管理栄養士、時間・形、「依頼：架空 一郎」か「**依頼なし**」（空欄にしない。前書きの4）、4欄。版を見る段も同じ。絞り込みの「記録の種類」に「栄養指導の記録」を足す。
- 12節の (d) への答え：**促す**。依頼した医師には、H の行と版の段に「未読」「訂正あり（未読）」を出し、［開いて読む］で NV へ移る。H では［読んだ］を押せない（H の行はほかの記録と並んで一部だけが見え、読み終えたかを画面で決められない）。［開いて読む］の行でも4欄は隠さない。

### 15.11 状態ごとの表示

`ng-states.html`。型（読み込み中・失敗・権限なし・空）は今の画面と同じで、違うところと主な文だけを書く。

| 場面 | 表示 |
| --- | --- |
| N：読み込み中 | 「栄養指導の記録を読み込んでいます…」。前の患者・前の受付の内容を残さない。左の3つの段は別々に読み、1つの失敗でほかを消さない（「依頼を読み込めませんでした。［読み直す］」）。**記録が読めない間は、書き始めるボタンを出さない**（既にある下書きに気づかず2つ目を作るため） |
| N：受付がない | 「この患者には、本日と14日前までの受付がないため、記録を書き始められません。受付をした後に［読み直す］を押してください。15日以上前の指導は、この方法では書けません（今日の受付に書くと、今日の指導として残ります）。」 |
| N：この受付に、別の管理栄養士の下書きがある | 「下書きあり（架空 菜々）」。中身・時刻は出さない。自分が書き始めることは止めない |
| N：ほかの受付に自分の書きかけがある・同僚の書きかけだけがある | 15.4 の0・2。同僚の分を「あなたの書きかけ」と出さず、開くボタンも出さない |
| 書く間に、医師が依頼を取消そうとした | **N には何も出ず、確定も止まらない**。下書きが生きている間、医師の取消は 409 `nutrition-request-has-records` で断られ（3.4・6.5）、確定は依頼の取消を確かめない（6.3）ので、「書く間に依頼が取消された」状態はできない。正しい流れは、医師が管理栄養士に直接伝える → 管理栄養士が下書きを破棄（確定した後なら取消）する → 医師が依頼を取消す。画面でできるのは、医師の側に次にすることを書くこと（15.10）だけ。残る危険は 15.15 |
| 保存の失敗（通信・5xx） | 「保存できませんでした。入力は残っています。通信を確かめて、もう一度［下書きを保存する］を押してください。」 |
| 保存の 400（時刻・分） | 通信の文にしない。今より後の時刻（`clinicalAt`）は時刻の欄の下に「今より後の時刻は入れられません。指導を始めた時刻を入れてください（例：10:40）。」、分の範囲の外（`guidance-minutes-out-of-range`）は分の欄の下に「1〜600 の整数で入れてください。」。帯は「保存できていない入力があります」。フォーカスは手で保存したときだけその欄に移す（自動の保存では動かさない） |
| 書き始めたか分からない（応答がない・5xx） | 「書き始められたか確かめられませんでした。もう一度［栄養指導の記録を書き始める］を押してください。」同じ `requestId` で送るので2つにならない。受付・依頼を変えたら `requestId` を作り直す |
| 確定・訂正の確定・取消・破棄の結果が分からない | 「確定できたか確かめられませんでした。［読み直す］を押して、「確定」になっているかを見てください。」窓の実行のボタンは［確定されたか確かめる］に替える。確かめ直しで 400・403・404・409 が返っても「確定していません」と言い切らず、記録を読み直して状態で決める |
| 確定・訂正の確定・取消・破棄が通った | 「確定しました」「取消にしました」「破棄しました」「訂正をやめました」は、**自分の要求に 200 が返ったときだけ**書く（`role="status"`。完了の知らせの形）。ほかは下の行のとおり、断りの符号と読み直した状態の組で決め、注意の形で出す。下書きが消えたことだけで決めない（別の画面で確定しても破棄しても消える。HZ-104）。文は `web/src/nutritionRecords/conclusion.ts` の1か所で作る |
| 確定が 409 `draft-already-finalized`（別のタブで先に確定した） | 「この下書き（訂正）は、別の画面で先に確定されています（11:15）。確定の窓で確かめた内容と違うことがあります。確定した内容を確かめてください。」確定されている内容の札を出す。結果が分からないまま確定されていたときは「…は確定されています（11:15）。別の画面で確定したこともあるので、確定した内容を確かめてください。」 |
| 破棄が 409 `draft-already-finalized` | 「この下書き（訂正）は、別の画面で先に確定されているため、破棄できません（11:15）。確定した内容を確かめてください。」初版では「残さない記録なら、［取消にする］を押してください。」、訂正では「今の記録は第2版です。」を足す。「前の版のまま」と書くのは、読み直した今の版が前の版のときだけ（200 の後も同じ） |
| 確定が 409 `draft-discarded` | 「この下書きは、別の画面で破棄されています。確定した記録にはなっていません。」訂正では「この訂正の下書きは、別の画面で破棄されています。今の記録は第1版のままです。」 |
| 409 `record-already-voided`（取消）・`record-voided`（確定・破棄） | 「この記録は、別の画面で先に取消されています（11:30）。取消の理由を確かめてください。」（確定・破棄では「先に」を付けない）と、付いている理由の札 |
| 保存・破棄を押して、下書きがもう確定・破棄されていると分かった | 「この下書きは、別の画面で確定または破棄されています。」と、写せるように残した入力。保存・破棄・確定は押せない形にし、窓を出さず、フォーカスをこの知らせに置く |
| ［読んだ］・取消の確かめの結果が分からない | 「読んだと記録できたか確かめられませんでした。もう一度押してください。」（送り直しは2回にならない） |
| 409 `version-not-latest`（読む間に訂正） | 今の版を読み込み直し、「この記録は、読んでいる間に訂正されました。第2版を読み込みました。読んでから、もう一度［読んだ］を押してください。」自動で送り直さない |
| ［読んだ］を押す間に取消 | 記録を読み直し、「この記録は取消されました。」と札を取消の形にする |
| 409（下書きの版が古い：別のタブで保存した） | 診察の記録と同じ決め方（`visit-flow.md` 14.6.1。#1598 で、丸ごと選ぶ形から直した）。対象の欄は S・O・A・P、指導を始めた時刻、時間（分）、形、訂正の理由。この画面で触っていない欄は先に保存した内容に替え、両方で変わった欄だけを並べて選ばせる。知らせ・ボタン・選ばなかった文の文言も同じ。置き場は下の「別の画面の保存と重なったとき」。時刻・分が読めない入力のときは、打った文字のまま「この画面の時刻」に出し、選んだら欄に残して今の誤りの文を出す。読み直せなかったときは今のまま（入力を残し、［読み直す］）。手で保存して分かり、選ぶ欄があるときは、フォーカスをこの知らせに置く（自動の保存では動かさない）。知らせの中の操作の後は 15.12 |
| 409 `open-draft-exists` | 訂正・取消のとき：「訂正の下書きが既にあります。」と［書きかけの訂正を開く］。書き始めのとき：「この受付には、あなたの書きかけの記録があります。新しい記録は作っていません。」と［書きかけの記録を開く］（応答の `recordId`。別のタブで書き始めた、訂正の途中だった） |
| 409 `nutrition-request-cancelled`（書き始めだけ。確定では起きない） | 「この依頼は取消されました。この依頼では書き始められません。」と一覧を読み直す |
| 409 `nutrition-request-not-accepted`・`-not-finalized` | 「この依頼は、まだ引き受けていないか、確定していません。依頼の画面で確かめてください。」 |
| 409 `nutrition-request-patient-mismatch`・`record-context-mismatch` | 「開いている患者と違う依頼（記録）です。何も記録していません。患者を開き直してください。」（どの患者かは出さない） |
| 409 `encounter-cancelled` | 「この受付は取消されています。記録を書けません。」入力は残し、写せるようにする |
| 権限なし（医師が N を開いた、など） | 入口を出さない。直に開いたときは今の「この画面を使う権限がありません」。403 ではまずセッションを問い直す（UI-6-6） |
| 403 `access-reason-required` | 今の「開く理由」の窓。N の左の3つの段・記録・`linkable`・NV の版と依頼の読み・X.参照のタブの**すべて**で、選んだ理由を付けて読む |
| 受付の取消が 409 `encounter-has-records` | `remainingRecordKinds` の種類を**すべて**並べ、栄養指導の記録が入っていれば、頼む相手とすることを書く：「この受付には、栄養指導の記録・処方が残っているため、取り消せません。栄養指導の記録は、書いた管理栄養士に頼んでください（確定した記録は取消、書きかけは破棄）。」（15節の「決めること」への答え：**出す**）。問診も残っているとき（`questionnaire`。`questionnaire-intake.md` 6.8）は、問診を自分で外すことを先に書き、栄養指導の記録は同じ文で管理栄養士に頼ませる（医師にまとめない）。文は `web/src/reception/remainingRecords.ts` の1か所で作る。ほかの種類の頼む相手は今の文のまま「診察した医師」。知らない種類は「ほかの記録」と出す。15.13 の頼み A5 が要る。今の画面は `remainingRecordKinds` を読まず、「記録か処方…が残っているため…診察した医師に確かめてもらってください」と出すので、A5 の前は「診察した医師か、栄養指導をした管理栄養士に」に直す |

**別の画面の保存と重なったとき**（#1598。決め方・文・ロックしたときは `visit-flow.md` 14.6.1。ここには、診察画面と違う置き場だけを書く。見本 `cf-nutrition-choose.html`・`cf-nutrition-kept.html`）：

- **選ぶ欄があるとき**：見出しの行の下の全部（訂正の理由・時刻・時間・形の段と4欄）を、知らせと選ぶ欄の並びに替える。見出しの行の［入れる前に戻す］［テンプレート］の所に、「選んでいない欄：8つ」と［選んだ内容で書き続ける］を置く。この間だけ、見出しの行の「今の記録は第N版のままです」と依頼の文は出さない（1366 の幅で2段に折れるため。依頼は左の面にある）。順は S・O・A・P、指導を始めた時刻、時間、形、訂正の理由。左の参照の面は、そのまま見られる。
- 選ぶ間は、欄に書けない（今は衝突の間も書けるが、選ぶ文が途中で変わるので止める）。［下書きを保存する］・［下書きを破棄する］・［内容を確かめて確定する］・［テンプレート］も止める。タブで確定した記録へ移ることはでき、戻ると続きから選べる。読み直しに失敗して選ぶ欄を出せない間は、今のまま欄に書ける。
- **選ばなかった文**：見出しの行と、時刻・時間・形の段の間に置く（訂正の下書きでは訂正の理由の上）。栄養指導には「保存できなかった入力」がないので、診察画面の部品（`KeptInputs`）を、題とボタンの名前を替えて使えるようにする。中身が長いときは、その区画の中だけがスクロールする。消した後のフォーカスは、残りの文があればそこ、なければ S の欄。
- 確定の窓（15.6）では、内容の区画の先頭に「選ばなかった文（別の画面で 11:01 に保存したもの）が残っています。写した文のほかは、この内容に入っていません。」を出す。時刻・時間・形の枠とボタンは区画の外のまま動かない。
- 画面を離れる・ログアウトする・同じ画面で別の書きかけを開くときは、「保存していない入力があります」の確かめに「選ばなかった文が、記録の面に残っています。」を足す（`web-shell.md` 2.2 の判定にも数える）。離れたら消す。別の書きかけには出さない。タブで確定した記録へ移って戻る間は残す。
- **ロック**：今もロックのときに保存を送り始める（結果は待たない）。その答えが 409 でも続きをせず、解いた後に知らせる。

### 15.12 安全の約束（前書きの1〜9の当て方）

| 前書き | 当て方 |
| --- | --- |
| 1 | N・NV・X.参照のタブは「開いた回」の印（患者を開くたび・依頼を開くたび・未読の行を開くたびに新しくする）を持ち、頼んだときの印と違う応答を捨てる。同じ患者の別の記録・別の受付の応答も捨てる。`patientId`・`encounterId`・`recordId` が画面の対象と違えば出さず、「開いている患者と違う内容が届きました。表示していません。」と出す。応答を待つ間に画面が外れたら、画面を移す処理も止める |
| 2 | 15.4 の行、15.6 の窓 |
| 3 | 15.3（入口を出さない）、15.4（`linkable` に出ない） |
| 4 | 15.5・15.6・15.7・15.10 で「依頼なし」 |
| 5 | 15.5（4欄は空、時間・形は未選択、写す操作なし） |
| 6 | 15.8・15.9・15.10 |
| 7 | 15.7・15.9 |
| 8 | 15.5・15.9 |
| 9 | 15.5 の欄の文と 15.6 の窓 |

フォーカスの行き先（UI-7-6）：書き始めた後は S の欄、保存は動かさない、確定・訂正・取消・破棄・［読んだ］の後は完了の知らせ。窓を［やめる］で閉じたら開いたボタン。［入れる前に戻す］を押すとボタンが消えるので［テンプレート］へ置く。タブを切り替えたら、そのタブに残す（矢印キーで移り、Tab で中身へ入る。今のタブの部品と同じ）。［訂正する］の後は「訂正の理由」、［書きかけの並びに戻る］の後は並びの見出し「この受付の書きかけ」、H から来たときは選んだ札の見出し。押すと知らせごと消えるボタンの後も body に落とさない：［選んだ内容で書き続ける］の後は、選んだ最初の欄（保存し直しが断られたら、その知らせ。#1598）、［入力を捨てて読み直す］の後は患者を書いた画面の見出し（読み直しを待つ間も）、［別の日の受付を選ぶ］の後は「指導した受付」の見出し。右の面の失敗の知らせの［読み直す］は、読めたら画面の見出し（衝突の知らせの中の［読み直す］は、その知らせ）へ移すが、待つ間に別の欄へ移っていたら動かさない。保存の応答を待つ間も同じ：断られたときに知らせ・誤りのある欄へ移すのは、フォーカスが押した所（［選んだ内容で書き続ける］では、移した先の欄）か body に残っているときだけで、別の欄・タブへ移っていた、移した先の欄を書き足していたときは動かさない（知らせと誤りの文は出る）。窓が開いている間は、どの知らせでも後ろの画面へフォーカスを移さない。記録を読む画面 NV の［第N版を見る］［今の版に戻る］と札の［内容を読み直す］の後は、中身を待たずに札の見出し。［記録を読み直す］（診察画面のタブの札も同じ）は、読めたら札の見出し、別の患者の内容が届いたらその知らせ。左の面の［依頼を読み直す］と、N の左の各段の［読み直す］は、読めたらその段の見出し。読み直しを待つ間に別の所へ移っていたら動かさず、また読めなければ押したボタンに残す（PR #1160 の画面の確認 U8）（NG-U13 の画面の試験は `web/src/nutritionRecords/nutritionFocus.test.tsx`）。

読み上げ：状態の知らせは `role="status"`、失敗は `role="alert"`。

手数の目標（体験の設計 6節の表と `web/e2e/support/kTargets.ts` には、実装の PR で両方に足す。前例は依頼メモ 14.9。番号は、K-20〜24 がほかの場面で埋まったので、実装の PR で K-25〜27 に振り直した。6節の表の「／」の右は画面の移り変わりなので、そちらでは 2／1・4／0・4／2 と書く）：

| 番号 | 場面 | 始まり → 終わり | クリック／キー入力の目標（文の入力を除く） |
| --- | --- | --- | --- |
| K-25 | 栄養指導の記録を書き始める（CASE-01 の8） | NQ1 で依頼を引き受けた直後 → S の欄にフォーカスがある | 2 ／ 0（［栄養指導の記録を書く］→［栄養指導の記録を書き始める］） |
| K-26 | 書き終えた記録を確定する | 4欄を書き終えた → 「確定しました」 | 4 ／ 0（時間の欄 → 形 →［内容を確かめて確定する］→［確定する］） |
| K-27 | 依頼した医師が未読の記録を読む | 左の列が見えている → 一覧から外れる | 4 ／ 0（［栄養指導の記録・未読］→ 行 →［患者を開いて記録を読む］→［読んだ］。開く理由を除く） |

### 15.13 画面ごとに読む API と使う項目、API への頼み

| 画面 | API | 使う項目 |
| --- | --- | --- |
| N 見出し・記録の面 | `GET /api/encounters/{id}/nutrition-records` | `encounterId`・`patientId`（照合）、`finalizedVersions`・`myDrafts`・`otherDrafts` の全項目、**A1** |
| N 書き始める前（自分の書きかけの並びを含む） | `GET /api/patients/{id}/nutrition-requests/linkable` | `patientId`（照合）、`requestedBy`・`finalizedAt`・`serviceDate`・`purpose`・`requestedGuidance`・`cautions`・`records.finalized` の件数、**A2・A3・A8** |
| N 左「依頼」、NQ1 | `GET /api/nutrition-requests/{id}`（今の NQ1） | 目的・指導してほしいこと・注意点、`acceptance`、`cancelled`・`cancellation`、`records`（`finalized` の件数・`openDraftCount`）、**A8**（NQ1 のボタンの名前と開く受付） |
| N 左「身長・体重」 | `GET /api/record-history/{patientId}?recordType=preinterview` | `otherItems` の予診の行：`clinicalAt`、測定値（名前・単位・値）、取消の有無。管理栄養士には身長・体重だけが返る（`preinterview.md` 6.8） |
| N 左「検査」 | `GET /api/patients/{id}/lab-results` | `series` の並び・`itemName`・`unit`・`sourceName`・`points`（採取日、値の文字 `valueText`、`reportId`、訂正 `correctionState`、取り込めていない訂正 `blockedCorrection`）、`reports[]` の `reviewState`（「未確認」。`points` にはないので `reportId` で引く） |
| N 左「前回の栄養指導」、H | `GET /api/record-history/{patientId}`（`recordType=nutrition_guidance` か全部） | `records` の行の全項目と `guidanceMinutes`・`guidanceForm`・`nutritionRequest`、**A6** |
| 版の段 | `GET /api/records/{id}/versions`・`…/versions/{versionId}` | 版の全項目、`nutritionRequest`・`guidanceMinutes`・`guidanceForm`・`readStateForViewer`・`readVersionIds` |
| NU1 | `GET /api/nutrition-records/unread` | 6.7 の全項目、`truncated`、**A4** |
| NV | 版の段の2つ（まず一覧で今の版の ID を得て、その版の中身を読む）、`GET /api/nutrition-requests/{id}` | 上と同じ。`patientId`・`recordId`・`versionId` を照らす |
| X の依頼の札 | `GET /api/encounters/{id}/nutrition-requests` | `records.finalized[]` の `recordId`・`versionNumber`・`author`・`finalizedAt`・`readStateForViewer`（取消した記録は入らない）、**A7**（取消（未確かめ））、**A8**（取消できない理由の書き手） |
| X.参照「栄養指導」のタブ | 並び：`GET /api/record-history/{patientId}?recordType=nutrition_guidance&includeVoided=true`。開いた1件：版の段の2つ | H と同じ項目、**A6**（並びの状態とタブの未読の数）。開いた1件の［読んだ］は版の読みの `readStateForViewer` で決める |

**API への頼み**（今の応答にない項目。DB の形は変えない）。architect が確かめ、すべて受けた（7.7）。**応答の形・条件の正本は 6.7・7.2・7.4〜7.7** で、この表は頼んだ理由を残す：

| 番号 | 頼み | 要る理由・なければどうなるか |
| --- | --- | --- |
| A1 | 7.2 の応答に `encounter`（`serviceDate`・`acceptedAt`・`departmentName`・`attendingPhysician`・`status`）、`serverNow`、`myDrafts` の行に `draftStartedAt`（版1の下書きを書き始めた日時＝記録の作成の時刻。訂正の下書きでは null）、`finalizedVersions`・`myDrafts` の `nutritionRequest` に `finalizedAt`（依頼の確定の日時） | 管理栄養士は `GET /api/encounters/{id}` を読めない（`appointment.manage.view` がない）ので、見出しの行と確かめの窓（UI-5-1）に受付を出せない。`draftStartedAt` は 15.6 の「書き始めた時刻のまま」の判定。依頼の `finalizedAt` がないと、同じ医師の依頼が2つある患者で、札の依頼を見分けられない（今は `nutritionRequestId` と `requestedBy` だけ） |
| A2 | `linkable` の応答に `encounters`：この患者の、今日から14日前までの取消でない受付（`encounterId`・`serviceDate`・`acceptedAt`・`departmentName`・`attendingPhysician`・`status`。新しい順） | 記録を書く受付を管理栄養士の画面で決められない。NW1 の行の `encounter` は1つだけで、受付が2つある日に別の受付へ書く |
| A3 | `linkable` の応答に `otherRequests`：引き受けていない依頼の件数と、取消した依頼の件数（引き受けた後に取消され、取消の確かめがないものは日付によらず、ほかは14日以内に取消したもの。中身は返さない） | 「依頼なし」を選んだときの知らせ（15.4）。12節の (b) の残り |
| A4 | `unread` の行の患者に `age`・`hasSameKana`（NW1 の行と同じ項目）、件数だけの読み `GET /api/nutrition-records/unread/count`（手本は `GET /api/prescription-slips/attention/count`。`DoesNotExtendSessionMetadata` を付け、件数だけを返し、閲覧の監査を積まない。`unread` そのものには付けない。`GET /api/lab-reviews/pending/count` は無操作の時刻を進めるので手本にしない） | UI-3-2・3-10。左の列の件数を `unread` で数えると、自動の読み直しのたびに一覧を読んだ記録が残り、無操作のロックも延びる |
| A5 | 受付の取消の 409 の `remainingRecordKinds` で、栄養指導の記録を `clinical_record` と分けて `nutrition_record` と返す | 今は `clinical_record` に含まれて見分けられない。今の画面は種類を読まず「診察した医師に」とだけ出すので、医事職員が医師に頼み、話が止まる |
| A6 | 時系列の栄養指導の行に `readStateForViewer`（版の一覧と同じ値）、時系列と版の読みの `nutritionRequest` に `finalizedAt` | 15.10 の H の「未読」と、X.参照のタブの未読の数。なければ、開いた記録と、この受付の依頼の札でしか未読が分からず、前の受診の依頼の未読を診察中に見落とす。`finalizedAt` は N の「前回の栄養指導」、NV、X.参照のタブの「依頼：架空 一郎（12/12 10:21 確定）」に使う |
| A7 | 7.5 の `records` に `voided`：確定した後に取消した記録の `recordId`・`versionNumber`・`author`・`voidedAt`・`readStateForViewer`（4欄・取消の理由は返さない）。`finalized` には今のとおり入れない。取消した依頼（`cancelled`）の行にも返す | `finalized` は取消した記録を除いて作るので、札が「引き受け済み（記録なし）」に戻るだけになり、読んだ記録が取消されたことに医師が診察中に気づけない（HZ-517）。`finalized` に混ぜると、「記録あり（N件）」や依頼の取消の可否が変わるので、分けて返す |
| A8 | (a) 7.6 の `linkable` の応答の先頭に `myOpenDrafts`：この患者の、今の職員の確定していない栄養指導の下書きすべて（受付の日・依頼の有無・版によらない。上限なし）。行は `recordId`・`encounter`（A2 と同じ項目）・`versionNumber`・`draftStartedAt`（A1 と同じ。訂正の下書きでは null）・`lastDraftedAt`・`nutritionRequest`（`nutritionRequestId`・`requestedBy`・確定の日時。なければ null）。(b) 7.5・7.6 の `records` に `myDrafts`（`recordId`・`encounterId`・受付の診療日・`versionNumber`）と `otherDraftAuthors`（書き手だけ。受付・時刻・中身は返さない。REQ-302 の4）。今の 7.6 は職員を渡さずに読み（`viewer: null`）、`readStateForViewer` を null にする約束なので、既読の状態のための職員と、下書きを分けるための職員を**別の引数**にする。後の職員が渡らないときは `myDrafts` を空にし、自分の分も書き手の名前だけの側へ倒す | `openDraftCount` は件数だけで、別の管理栄養士の下書きと訂正の下書きも数える。自分の書きかけがどの受付にあるか分からず、同じ指導を別の受付に二重に書く。時系列の `status = "draft"` の行にも自分の下書きは出るが、200件で切れ、受付の日・時刻・診療科がないので使わない |

**実装の最初に直すこと（前からある問題。動かしては確かめていない）**：`web/src/records/api.ts` の `historyRecordType` は `physician_soap` のほかの値で例外を投げる。サーバーの時系列は既に `nutrition_guidance` の行を返すので、栄養指導の記録が1件でもできると、その患者の過去の記録 H が**全部**読めなくなる見込み。N で記録を作れるようにする前か同じ PR で、種類・`omittedItemTypes`・絞り込み・`recordTypeLabels` に `nutrition_guidance` を足す。知らない種類の行は、全部を止めず「この画面では出せない記録が N件あります」と件数を出す形を勧める。

### 15.14 実装の後の確かめ

大きさは、断りがなければ 1366×660 と 1366×768。患者は、氏名とカナが長く（カナ12〜13字）、同じ読みの患者・アレルギーあり。通し試験は領域でなく項目ごとに確かめる。番号は体験の設計 7節の空き（V-40〜）で、V-40〜45 は実装の PR で 7節の表にも1行ずつ足す。

| 番号 | 主張 | 確かめる状態 | 確かめ方・担当 |
| --- | --- | --- | --- |
| V-40 | N の下書きで、帯2の識別、受付、「下書き」、依頼した医師、依頼の目的・指導してほしいこと・注意点、体重の最新の値と日付、検査の先頭の項目の値と日付、時刻・時間・形、4欄の名前、下の帯のボタンがスクロールせずに見える。各欄は4行以上（1366×660 は3行以上）。1366×768 では「前回の栄養指導」の見出しと日付も見える | 依頼の3つの欄が各60字ほど、身長・体重と検査6項目以上（1つは未確認）、前回の栄養指導がある患者。書き始めた直後（「書き始めた時刻が入っています」の行がある）と、テンプレートを入れた直後。それぞれ、タブなしと、確定した記録もあってタブがあるとき（各欄は1行少なくてよい。「前回の栄養指導」は問わない） | 通し試験（`qa`）。項目ごと。欄の行数は実装者が撮って数え、画面の確認でも見る |
| V-41 | N の見出しの行・札の行・下の帯のボタンが1段に入り、［入れる前に戻す］が出入りしても、ほかのボタンの位置が変わらない | 1366 の幅。訂正の下書き（第3版）で理由が空、テンプレートを入れた直後。自分の「訂正あり（第2版）」の札。書き手の氏名が全角10字。タブの段は「書きかけ（2件・保存していない入力あり）」「確定した記録（12件・取消 2件）」と［書きかけの並びに戻る］が並ぶとき | 通し試験（`qa`）。ボタンの上端がそろうこと、前後の座標が同じことを比べる |
| V-42 | 確定・訂正・取消の窓で、患者（患者ID・氏名・生年月日と年齢）、受付、時刻・時間・形、［やめる］と実行のボタンが見える | 4欄が各2000字、依頼の目的が1000字。開いた直後、内容を最後まで送った後、「確定しています…」の間、結果が分からない間 | 通し試験（`qa`）。V-07 の項目分け |
| V-43 | NU1 で、見出しの件数、行が4行以上（1366×660 は3行以上）、選んだ行の識別、［患者を開いて記録を読む］が見える。日時・氏名が隣の列に重ならない | 10件。3つの状態を含む。氏名・管理栄養士の氏名が全角10字、日付と曜日・「確定（第2版）」の入った行 | 通し試験（`qa`）。行の数と、列の右端の比べ |
| V-44 | NV で、状態、版、時刻・時間・形、書いた人、S の先頭、［読んだ］が見える。長い記録は面を送れば最後まで読める | 4欄が各2000字、「訂正あり（未読）」 | 通し試験（`qa`）。項目ごと |
| V-45 | X.参照「栄養指導」のタブで、タブの名前（未読の数）、組の見出し、状態、書いた人、S の先頭がスクロールせずに見え、［読んだ］まで面を送れる。SOAP の4欄の行数（V-02）が変わらない | 受付済み・診察中（下書きなし・あり）・「診察終了」から戻した受付。4欄が各500字の未読の記録と、前回の記録1件。「診察終了」から戻した受付の4欄の行数は、［この受付に新しい記録を書く］を押し、S の欄にフォーカスが移ってから測る（押した直後の面は下へ送られたままで、移ると先頭に戻る） | 通し試験（`qa`）。項目ごと |
| NG-U1 | 前の患者・前の依頼・前の受付・前の記録の応答が遅れて届いても出さない。待つ間に別の患者を開いたら、画面を移さない | N：作成・保存・確定・取消・`linkable`・記録の読み。NV と X.参照のタブ：版の読み・［読んだ］（タブで別の記録を開いた直後に、前の記録の応答が届く）。NU1 の行を続けて2つ開く | 画面の試験（開発担当）。要求の種類ごと |
| NG-U2 | 送る `patientId`・`encounterId`・`nutritionRequestId`・`versionId` が、画面に出している患者・受付・選んだ依頼・表示した版と同じ | 依頼2件（同じ患者・違う医師）と「依頼なし」。受付が2つの日。前の版を見て今の版に戻った後 | 画面の試験（送った本文を見る）と、通し試験1本（`qa`） |
| NG-U3 | 書き始めた直後は4欄が空、時間・形が未選択で、確定できない。依頼・前回を写す操作がない | 依頼あり・依頼なし | 画面の試験 |
| NG-U4 | テンプレートを入れても、保存・確定の要求を送らず、時刻・時間・形が変わらない | S と P に文のあるテンプレート。欄に書きかけがある | 画面の試験（`record-templates.md` 14節の約束ごと） |
| NG-U5 | 「書き始めた時刻のままです」が、直していないときだけ確定の窓に出る。別の日の受付では欄が空で、入れるまで確定できない | 直していない（出る）／直した（出ない）／直して同じ分に戻した（**出る**。15.6 の決め方のとおり）／昨日の受付（欄が空） | 画面の試験。通し試験は端末の時計を1時間進めて、既定の時刻がサーバーの時刻であること |
| NG-U6 | 取消した依頼の NQ1・N に書き始める入口が出ない。書き始める前の画面を開いている間に取消されたら、書き始めが 409 で止まり、文が出て、記録ができない。下書きがある間は医師が依頼を取消せず、書いた管理栄養士に伝える文が出る。破棄の後は取消せる | 引き受けた後の取消（確かめ待ち・確かめ済み）、N の書き始める前を開いた後の取消、下書きがある間の医師の取消 → 破棄 → 取消 | 画面の試験。通し試験1本（医師と管理栄養士の2つの画面。偽の応答で「書く間に取消された確定の 409」を作らない。サーバーが返さないため） |
| NG-U7 | 「依頼なし」が、下書き・確定の窓・札・版・H で文字で出る | `nutritionRequest` が null の記録 | 画面の試験（場所ごと） |
| NG-U8 | 「依頼なし」を選んだときだけ、引き受けた・引き受けていない・取消した依頼の件数の文が出て、書き始めは止まらない | 3つの組み合わせ（0件を含む）。18日前に取消され、まだ確かめていない依頼。目的が1000字の依頼があるときに「依頼なし」を選んだ直後（1366×660・1366×768・1920×1080）は、3つの知らせと［栄養指導の一覧を開く］の全部が画面の中に見え、帯の件数が切れない | 画面の試験。件数の数え方はサーバーの試験（A3）。見えることは通し試験（開発担当。`nutrition-records-narrow.e2e.ts`） |
| NG-U9 | 3つの状態が、NU1・NV・X の札・X.参照のタブ・H（取消は「取消を表示」のとき）で同じ文字で出る。X の札の「取消（未確かめ）」は、本物の API の応答（A7）で確かめる。［読んだ］は NV と X.参照のタブの、今の版を開いた表示でだけ出る。409 `version-not-latest` では送り直さず今の版を読む。依頼していない医師・看護師には出ない | 状態ごと。訂正の後に前の版を見ている間。読んだ後に取消された記録（依頼が生きている・依頼も取消された）。知らない値 | 画面の試験（画面ごと）。札の取消は通し試験（NG-U15 の中）でも見る |
| NG-U10 | 取消した記録の中身が、開くまで画面にも読み上げにもない | N・NV・H・X.参照のタブ | 画面の試験 |
| NG-U11 | 管理栄養士の画面に医師の SOAP の入口が、医師の画面に栄養指導の記録を書く入口がない | 管理栄養士・医師・看護師の権限の組 | 画面の試験 |
| NG-U12 | 結果が分からない後に、「していない」と言い切らず、2つ目の記録・2回目の確定を作らない | 応答がない、500、符号のない 400、送り直しで 409・200 | 画面の試験（要求の種類ごと） |
| NG-U13 | 操作の後のフォーカスが 15.12 のとおりで、body に落ちない。NQ1 の引き受けの2回押しで N に移らない | 100〜200ms の間の2回押しを含む。押すと消える・押せなくなるボタン（衝突の知らせ、もう保存できない下書き、並びに戻る、失敗の後の読み直し、NV の版の切り替え）は、押す前にボタンへフォーカスを置いて確かめる。保存の応答を待つ間に、破棄の窓を開いた・別の欄やタブへ移った場合も含む | 通し試験（`qa`）。押すと消えるボタンは画面の試験（開発担当。`nutritionFocus.test.tsx`） |
| NG-U14 | 栄養指導の記録がある患者の H が開き、行が出る。知らない種類の行で全体が止まらない | 栄養指導の記録・医師の記録・依頼が混ざった患者。医師・看護師・管理栄養士 | 画面の試験と通し試験（`qa`） |
| NG-U15 | CASE-01 の場面6（依頼）→ 場面8（引き受け・書く・確定）→ 医師の未読 → 読んだ → 訂正 → 訂正あり（未読）→ 読んだ → 取消 → 取消（未確かめ）が NU1 と診察画面の札の両方に出る → 確かめる、が1本で通る。K-25〜27 の手数に収まる | 架空 春子、`dev-doctor`・管理栄養士の開発用の職員 | 通し試験（`qa`） |
| NG-U16 | ほかの受付に自分の書きかけがあるとき、受付を自動で決めず、書きかけの並び（受付の日・依頼か「依頼なし」・［開く］）が先に出る。［開く］でその受付の下書きが開き、新しい下書きはできない。書きかけを読めないときは書き始められない | 12/10 の受付に自分の下書き、12/12 に受付が1つ。(1) 同じ依頼 (2) 「依頼なし」の下書き (3) 訂正の下書き (4) 2つ以上 (5) 読みの失敗。入口は NQ1 と左の列の両方。1366×660 で並びと［開く］が見える | 画面の試験（場面ごと）と、(1) の通し試験1本（`qa`。12/12 に下書きが増えていないことを API で見る） |
| NG-U17 | 別の管理栄養士の書きかけだけがあるとき、「あなたの書きかけ」と出さず、開くボタンを出さず、書き手の名前が出る。書き始めは止まらない | 同じ依頼に同僚の下書き1つ。自分と同僚の両方 | 画面の試験（NQ1・15.4）。応答は API の実際の形から写す |
| NG-U18 | 完了の知らせが、残っている記録に合う | 1つの依頼に確定した記録が2件あり1件を取消／1件だけを取消／ほかに書きかけだけ／読み直しの失敗。医師が第1版を読んでいない訂正 | 画面の試験 |
| NG-U19 | 自分の書きかけがある受付でも、書きかけを確定・破棄せずに、自分の確定した記録の訂正・取消まで進める。H から来たときは、書きかけでなく選んだ記録の札が開く。取消・訂正の後も、書きかけの中身が残る | 15.2 の「組み合わせごとの行き先」の行ごと。中心は、自分の下書き1つ＋自分の確定した記録1つ＋別の管理栄養士の確定した記録1つ。入口は左の列と H の両方。書きかけに保存していない入力がある・保存が 400／通信の失敗で通らないまま切り替えて取消す。訂正の下書きが先にある | 画面の試験（行ごと）と、通し試験1本（`qa`。左の列と H の両方から取消を最後まで送り、書きかけが API に残ることを見る）。1366×660 でタブ・札の状態・［訂正する］［取消にする］が見える |
| NG-U20 | NQ1 で選んだ依頼と違う書きかけは、自動で開かない。注意の文と並びが出て、選んだ依頼は［別の指導の記録を新しく書く］の先で選ばれたまま。書きかけのある受付は選べない | 今日の受付が1つで、そこに別の依頼の書きかけ1つ／「依頼なし」の書きかけ1つ。ほかの日の受付があるとき・ないとき。左の列から来たとき（自動で開く） | 画面の試験（場面ごと） |
| NG-U21 | N の値の表に「未確認」「訂正あり（第N版）」「取り込めていない訂正あり」が、その値のますに出る | 3つの印がそれぞれ別の値に付いた患者と、1つの値に2つ重なる患者。応答は API の実際の形から写す | 画面の試験（印ごと） |
| NG-U22 | 頼み A1〜A8 の応答が、返してはいけないものを返さない | A8：管理栄養士2人の下書きで、同僚の `recordId`・受付・版が入らず、書き手だけ。医師・看護師には `myDrafts` が空。A8・A2：同じ職員が別の患者に持つ下書き、別の患者の受付が混ざらない（患者の条件は SQL。HZ-010）。A4：依頼した医師でない職員は 0、権限のない職種は 403、医療機関の分離の目録に入る。自動の読み直しだけでは無操作の時刻が進まず、監査の行も増えない。A6・A7：依頼した医師でない職員には `readStateForViewer` が null | サーバーの試験（`qa`。応答の生の本文で照らす）。頼みごとの試験は 11.1 の NG-17〜24 |
| （試験にしない） | 白黒で状態が見分けられる、文が決まりの型に沿う、値の並びが読みやすい | 見本と同じ場面、1920×1080 も | 画面の確認（`ux-designer`） |

### 15.15 決まりの文書に足したこと・危険事象の案・残ること

- 状態の文字（「未読」「訂正あり（未読）」「取消（未確かめ）」「読んだ」）を `ui-guidelines.md` 4節と `ui-writing.md` 6.4 に足した。検査結果の「未確認／確認済み」とは分ける：検査は医師が責任を持って確かめた記録で、こちらは依頼した医師が読んだ印だけで、内容の承認ではない。
- 危険事象の案（番号は実装の PR で `hazards.md` の空きから振る。今の行にも試験の名前を足す：HZ-001（NU1 の行）・006・007・008・010・512・515・516・517・518（NG-U11）・519・529（値の表）・530・531・532・535（記録の取消の理由の添え書き）・536）：
  - HZ-516・531 に書き足す残る危険：**書きかけがある間は、医師が依頼の取り違えに気づいても取消せず、管理栄養士の画面にも何も出ない**。直接伝えなければ、別の患者向けの目的・注意点のまま指導を続けて確定できる（サーバーは止めない）。対策は医師の画面の文（15.10）だけ。書き手が不在なら閉じない（HZ-531）。
  - HZ-517 の対策の「取消（未確かめ）は未読の一覧だけに出す」を、A7 を入れた実装の PR で、札・X.参照のタブにも出す、に直す。
  - HZ-532 に書き足す場面：依頼が2件ある患者で、一方の依頼を選んで来たのに、もう一方の依頼の書きかけを開いて書く。対策は 15.4 の0（自動で開かず、別の依頼の書きかけと出す）と NG-U20。残る危険：注意を読まずに［開く］を押す。
- `patients.md` 5節の `unread` の行と、この文書の 7・8節（管理栄養士が、受付の一覧の権限なしに、開いた患者の受付を A1・A2・A8 の項目に限って読める）は、API の形を決めた PR で直した。実装の PR は、応答がそこに書いた項目だけであることを照らす。

| 案 | 危険 | 対策 | 残る危険 |
| --- | --- | --- | --- |
| (i) | 受付が2つある日・別の日の受付に、別の受付の指導として書く | 受付が1つのときだけ文字で決め、2つ以上は選ばせる（15.4）。見出しの行と窓に受付（A1・A2） | 選び誤りはサーバーでは止まらない（同じ患者の受付のため） |
| (j) | まとめて書いた記録の時刻が、書き始めた時刻のまま確定する | 欄の文、確定の窓の枠と注意、別の日の受付では空（15.5・15.6） | 注意を読まずに確定する |
| (k) | 依頼した医師が、開いただけで読まずに［読んだ］を押す・押し忘れる | 開いただけでは既読にしない。NV と X.参照のタブの、中身を開いた表示でだけ押せる。未読は件数で残る | 長い記録の途中までで押せる。画面は最後まで送ったかを数えない（1つの記録を1画面に出し、隠れた画像などがないため） |
| (l) | 値の表に出ない検査（6項目目から）を、測っていないと読む | 「ほか N項目」と入口（15.2） | HbA1c が先頭の5項目に入らない検査会社がある（下の未決） |
| (m) | 過去の記録が、種類の追加で丸ごと読めなくなる | 15.13 の直し、NG-U14 | ― |
| (n) | 自分の書きかけに気づかず、同じ指導を別の受付に二重に書く。別の日の指導として残り、会計連携にも渡る | 受付を決める前に、ほかの受付の自分の書きかけを出す（15.4 の0、A8）。NQ1 のボタンは書きかけの受付を開く。NG-U16・17 | 並びを見ても新しく書ける。別の管理栄養士との二重は、名前を出すだけで止めない。「依頼なし」の書きかけは、左の列の［記録の下書き］の件数と一覧（患者をまたぐ。REQ-325、#1599、`unfinalized-records.md`）に出るが、書き始める前に一覧を見ることは求めない |
| (o) | 値の表に検査会社の印・基準範囲との比べが出ないことを、範囲内と読む | 表の見出しの下の文（15.2） | 文を読まない。緊急の印のある値も、この表では見分けられない |
| (p) | 誤って確定した記録に、書きかけがあるため着けず、訂正・取消が遅れる。依頼した医師の「未読」と会計連携に残り続ける | 15.2 のタブと「組み合わせごとの行き先」、H から選んだ記録を開く。NG-U19 | タブの件数を見落とす。書き手が不在なら直せない（HZ-531 と同じ） |

- 未決事項：
  1. 値の表で HbA1c をいつも先頭に出すには、検査会社の項目の符号と検査の種類の対応が要る（今はない。`lab-results-review.md` 3.4）。項目名の文字で探すと、似た名前の別の項目を HbA1c として出しうるので行わない。
  2. 14日（15.4・A2・A3）の長さ。
  3. 依頼した医師が不在の未読（14節の2）は、今のまま。
  4. 値の表に、検査会社の印（特に緊急の印）と検査会社の基準範囲との比べを出すか。目標値との比べではないので REQ-603 の3 には触れない。値の表を作る実装の PR までに、1366 の幅で3回分の列に入るかを測って決める。
  5. 本番前：`unread` を100件で切る前に、取消（未確かめ）を先に並べる（15.8）。
