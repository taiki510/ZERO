# 過去の記録の閲覧（設計メモ）

#424（REQ-302 の1・2・4・6）。受付をまたいだ患者の記録の時系列を読む口と画面H。リスクA（認可の行 `record.history.read` と監査の対象の種類 `patient_record_history` を新しく作るため。PR #437 のレビューで B から見直した）。DBの形は新しく作らず、Records の読みの口と認可の行を1つ足す。

## 1. 口と認可

- `GET /api/record-history/{patientId}?accessReason=&profession=&recordType=&from=&to=`。操作は `record.history.read.view`（書く側の操作はない読むだけの行 `record.history.read`）。
- REQ-701 の表に行を足した：医師 ○・看護師 ○・管理栄養士 ○・医事職員 ×・管理者 ×。【推測】REQ-302 は看護師・管理栄養士が業務の前に経過を見る場面を挙げ、医事職員の仕事（会計連携・処方箋）は確定した指示を別の画面で見れば足りると考えた。`visit-flow.md` 13節の4（看護師が医師の記録を読むこと）は、この行で閉じる。受付ごとの `GET /api/encounters/{id}/records`（`record.physician.write.view`、医師だけ）は変えない。
- 判定の順：認証 → 操作の権限（403）→ 患者の取得（404。別の医療機関の患者は存在しない患者と同じ本文）→ 絞り込みの検査（400）→ 閲覧の記録と理由の確かめ（`IPatientAccessAudit.OpenAsync`。理由が要るのに無ければ 403 `access-reason-required`）→ 読む。
- 閲覧の記録：`patient.viewed`（その日の受付があれば）または `patient.viewed_without_appointment`。対象は `patient_record_history`（IDは患者ID）。記録の中身・氏名をログと記録に入れない。閲覧は記録・受付・予約を何も変えない。

## 2. 応答

- 先頭に `patientId`。`records`（診療の日時の新しい順、同じ時刻は記録IDの順）、`truncated`（200件を超えたとき）、`otherDrafts`。
- 行（`records`）：`patientId`、`recordId`、`versionId`（下書きは null）、`versionNumber`、`encounterId`、`recordType`（`physician_soap`）、`profession`（`physician`）、`status`（`finalized`／`draft`）、`author`、`clinicalAt`、`finalizedAt`、`finalizedBy`、`subjective`・`objective`・`assessment`・`plan`。行が患者ID・記録ID・版IDを持つのは、後で作る「写す・引用する」操作が、開いている患者の記録だけを候補にし、別の患者の記録の ID をサーバーが拒む（REQ-403 の4）ための手がかり。この一覧からの写す・引用する操作はこのチケットでは作らない。
- 引用（#535。`record-quotations.md` 6.5）：行に `quotationCount`（今の版の、外していない引用の件数。同じ予診の版の血圧の上と下は1件）と `quotationSourceChanged`（引用の出所に、今の値でない・確かめられないものがあれば true）を足す。引用の値は返さない（行から版の中身へ移って見る）。
- 自分の下書きは `status = draft` の行として中身つきで出す。他の職員の下書きは `otherDrafts`（`patientId`・`recordId`・`encounterId`・種類・職種・書き手）だけで、中身・時刻を返さない（REQ-302 の4、M2.5 の `otherDrafts` と同じ）。時刻がないので期間では絞らず、職種・種類では絞る。
- 追記（#548。`record-addenda.md` 7.3）：追記を独立の行として返さない（`recordType=physician_addendum` の絞り込みは 400）。医師の SOAP の行に `addenda`（確定した追記。`includeVoided=false` では取消した追記を入れず、件数を `voidedAddendumCount` に出す。今の職員の追記の下書きは `status = draft` で中身つき）を付ける。他の職員の追記の下書きは `otherDrafts` に `addendumOfRecordId` を足して出す（中身・時刻なし）。期間・職種の絞り込みは元の行に当てる。下書きの行の `addenda` は空、`voidedAddendumCount` は 0。
- 職種は書いた職員の職種で、記録の種類から決まる（医師の SOAP＝医師。医師の記録は医師だけが書ける。REQ-701）。看護記録・栄養指導の記録を作るときに `RecordKinds` に行を足す。
- 期間は診療の日時の Asia/Tokyo の日付（`from`・`to`、両端を含む）。表示は内容を変えず、目標値との比較・判断・推奨を足さない（REQ-302 の6）。
- 画面は、一覧の上に、いま一覧に当てている条件を文字で出す（「一覧の絞り込み：職種 看護師、診療の日 2026/01/01〜2026/01/31」、なければ「なし（すべての記録）」）。該当なしの文にも条件を書く。欄の値が当てている条件と違う（［絞り込む］の押し忘れ・期間が逆で当てなかった）ときは、一覧が前の条件のものだと注意で出す（UI-6-10。欄の条件で探して無かったと読み、ある記録を見落とさないため）。

## 3. 他のモジュールの記録を足す形

今の読みは Records の中の表（`records.clinical_record`・`record_version`・`record_draft`）だけを読む。予診（Reception）・処方・検査の指示・検査結果を同じ時系列に足すときは、**各モジュールが読む口を公開し、時系列は呼び出す側が集めて並べる**形にする。他のモジュールの表は直接読まない（CLAUDE.md）。

- 各モジュールは「患者の時系列の項目」を返す読みの口（`IPatientTimelineSource`。患者ID・種類・職種・期間を受け、項目＝患者ID・種類・職種・書いた職員・診療の日時・状態・本文の要約または項目の中身・自分の下書きか他人の下書きかを返す。別の医療機関の患者は空）を公開する。Records の今の読みは、同じ形の自分の分として切り出せる。
- 集める側（最初は Records の `HistoryAsync`。項目が増えて Records が他のモジュールを多く知りすぎるときは、集める専用の小さな口に移す）が、口を全部呼んで、診療の日時で並べ、`truncated` を決める。種類・職種の符号の一覧は、各口が持つ。
- 並べる・絞る・200件の切りは集める側で行い、口は期間と種類で絞って上限つきで返す。他人の下書きの扱い（中身を返さない）は口の側で守る（中身を口の外に出さない）。
- 口の型は #448（処方）で決めた（`Zero.Modules.Records/PatientTimeline.cs`）：`IPatientTimelineSource`（`ItemTypes`＝項目の種類→職種、`ListAsync(PatientTimelineQuery)`）。要求は患者・職種・種類・期間（診療の日時 `From` 以上 `Before` 未満）・上限、項目は患者ID・項目ID・診療の日時・返す行（JSON にする値の組）。集める側は行の中身を読まず、診療の日時の新しい順（同じ時刻は項目IDの順）に並べ、200件で切る。応答では、他のモジュールの項目を `records` と別の配列 `otherItems` で返す（画面が診療の日時で並べ合わせる）。絞り込みの `recordType` には口の `ItemTypes` の種類も使える。
- 処方（`recordType = prescription`、職種は医師）：その患者の今の確定版だけを、確定の日時を診療の日時として出す。下書きは出さない。訂正した版は `versionNumber ≥ 2`（画面は「訂正あり（第N版）」）。取消の印は、取消の表（REQ-405）を足すとき、今の確定版の照会が除く／印を付ける形を決める（今は取消がない）。**読みの権限は広げない**：処方の口が、呼んだ職員が `order.confirm.view`（今は医師だけ）を持つときだけ返し、看護師・管理栄養士には空を返す。看護師・管理栄養士に処方を見せるかは、REQ-511 と処方メモ 13節の15で決める。 読めない職員には、口の `CanReadAsync` が偽を返し、応答の `omittedItemTypes` に除いた種類の名前だけを返す（絞り込みに合う種類だけ。中身・件数は返さない）。画面は「処方は、あなたの職種ではこの一覧に出ません（処方がないという意味ではありません）。」と注意を出し、「合う記録はありません」とは出さない（PR #515 のレビュー。UI-6-10）。
- 栄養指導の依頼（`recordType = nutrition-request`、職種は医師。#752）：確定した依頼を、確定の日時を診療の日時として出す。下書きは出さない。取消した依頼は `includeVoided` のときだけ、取消の日時・医師・区分つきで出し、取消の理由は返さない（管理栄養士も読むため。HZ-535）。読めるのは `record.nutrition.write.view`（医師・看護師・管理栄養士）で、ほかの職種には `omittedItemTypes` で除いたことを返す。画面は取消した依頼の中身を畳む。詳細は `lab-orders-and-nutrition-requests.md` 7.7。
- 予診（`recordType = preinterview`、職種は看護師。#531、`preinterview.md` 6.5）：取り消されていない予診の今の版を、測った日時（聞き取りだけなら記録の日時）を診療の日時として出す。取り消した予診は `includeVoided` を付けたときだけ。管理栄養士には身長・体重の値だけを返し、行に `withheld = true` を付け、応答の `omittedItemTypes` に `preinterview` を入れる（画面は「予診の一部（身長・体重のほか）」が出ないと注意する）。基準の範囲と範囲外の確認の印は返さない。
- 栄養指導の記録（`recordType = nutrition_guidance`、職種は管理栄養士。#538）：Records の中の記録なので口を通さず `records` に出す。#1126 の実装から、行に、読んだ職員が依頼した医師のときの読みの状態 `readStateForViewer` と、依頼の確定の日時を足す（`nutrition-records.md` 7.4）。

## 4. 後続

- #422（記録の訂正・取消。REQ-321・323）：「訂正あり（第N版）」「取消」の印と、古い版を開く操作（REQ-302 の3）を、この一覧の行に足す。API は #422 の実装の PR で、条件 `includeVoided`（既定 `false`。`true` 以外の値は 400）と、行の `voiding`・`rewriteOf` を足し、破棄した下書きを返さなくした（`record-corrections.md` 7.4）。行は `versionId`・`versionNumber` を持つので、古い版は版を指して開ける。
- #448：前回の処方の一覧（REQ-302 の5）を、この一覧に足した（3節）。

## 5. 確かめ

- API（`tests/Zero.Api.Tests/Records/Issue424RecordHistoryTests.cs`）：今日の受付のない患者は、理由が要る設定で理由なし 403（中身なし・拒否の記録）、不正な理由 400、理由つき 200（`patient.viewed_without_appointment`・理由・対象が残る）。P1・P1'（同じ読みの別の患者）の一覧が自分の患者の記録だけ（HZ-006・010）、並び、絞り込み・誤りの絞り込みが 400、他人の下書きは中身なし、職種ごとの 200／403、閲覧の記録・中身がログに出ない・記録を変えない、別の医療機関の患者の 404。
- 画面（`web/src/records/history.test.tsx`）：行の中身と ID、絞り込みの要求、当てている条件の表示と押し忘れの注意（UI-6-10）、遅れて届いた前の患者の応答で入れ替わらない（HZ-007）、応答の患者が違えば何も出さない、権限のない職種に出ない。
- 処方の項目（`tests/Zero.Api.Tests/Orders/Issue448PrescriptionTimelineTests.cs`、`web/src/records/history.test.tsx`）：患者の今の確定版だけが受付をまたいで新しい順に出る（別の患者・下書きは出ない）、絞り込み、看護師には処方が出ない（権限を広げない）、画面の並べ合わせ・訂正の印・患者の照合。
- 通し（`web/e2e/record-history.e2e.ts`）：2つのタブで P1・P1' の過去の記録を開き、それぞれに自分の患者の記録だけが出て、閲覧は記録・受付を変えない。
