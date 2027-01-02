# 検査の指示と架空の検査マスタ、栄養指導の依頼と管理栄養士の一覧（構造・データ・API）

- チケット：#532（M3-03、リスクA）、#537（M3-08、リスクA）。この設計メモは実装の前の設計で、どちらのチケットも閉じない
- ADR：ADR-0042（この設計メモで決めた、置き場所・「次回の受診時」の結び付け方・管理栄養士の一覧の置き場所と権限・検査のセットの持ち方）。従うもの：ADR-0036（Orders、マスタの版、記録の確定との関係）、ADR-0039（書き出しではマスタを参照だけ）、ADR-0041（取消の持ち方）、ADR-0014（行を持つ一覧は使うモジュールの表に）
- 形の元：`docs/specs/prescriptions.md`（以下「処方メモ」）。この設計メモは処方メモの形を検査の指示と栄養指導の依頼に当て、違うところだけを書く。書いていないこと（共通の表の決まり、ロックの順、冪等キー、`expectedRevision`、拒否の記録）は処方メモのとおり
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-03・M3-08 と3節の共通の受入条件、REQ-410 の1〜3・5・6、REQ-412 の1・2・4、REQ-107 の1・2、CASE-01 の場面6・7・8（R7）
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）がこの設計メモに節を足す（14節）。ここでは画面が使う API とデータの形だけを決める

## 1. 目的と利用場面

1. **検査の指示（#532）**：医師が診察の中で、検査マスタかセット（よく使う組み合わせ）から検査を選び、検査の日（当日・次回の受診時・日付）と、外注か院内かを付けて指示し、確定する（REQ-410 の1〜3）。CASE-01 の場面6では「次回の受診時に採血：HbA1c、空腹時血糖」を出し、R7（次回の検査の指示が確定している）を満たす。次回の受付では、受付一覧と看護師が見る画面に「本日の検査あり」と出る（REQ-410 の5）。検査結果（M3-04）は、この指示の ID と患者 ID の両方で指示に結び付く（REQ-601 の3）ので、指示が先に要る。
2. **栄養指導の依頼（#537）**：医師が受付の中で、目的・指導してほしいこと・注意点を自由記述で書いて、管理栄養士に依頼し、確定する（REQ-412 の1）。依頼は管理栄養士の一覧に、予約の種類「栄養指導」の予約と並んで出て、管理栄養士が受け付ける（REQ-412 の2、REQ-107 の1・2）。

- 誰が：医師（検査の指示・依頼の作成と確定）、看護師（本日の検査を見る）、管理栄養士（依頼の一覧・受け付け）、医事職員（受付一覧の印を見る）、管理者（検査のセットを設定する）。
- 危ないこと：
  - 別の患者・別の受付の画面で指示・依頼を入れる・確定する（H2。処方と同じ。[S-154]）
  - 指示・依頼が下書きのまま受付が「診察終了」になり、検査・栄養指導が漏れる（H1。処方と同じ）
  - 「次回の受診時」の検査が、次の受付で誰にも気づかれずに採血されない（REQ-410 の5）
  - 管理栄養士の一覧から別の患者の依頼を開いたまま、別の患者の画面で作業する（HZ-007 の形）
  - ソフトが依頼の中身に目標・指導の方針を入れる（[R-SaMD] F-30。REQ-412 の4）

範囲の外（作り直しなしに足せる形にする。12節）：検体の採取・提出とラベル（REQ-411）、検査結果（M3-04）、栄養指導の記録と確定の知らせ（M3-09、REQ-412 の3）、会計連携の中途データに入れること（M3-14）、次回の目安（M3-10）、代行入力（REQ-307）、検査の指示の**訂正**（版2。3.5、12節）、「栄養指導中」の受付の状態（REQ-107 の3）。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-410 の1（マスタから選ぶ、セットの中身は医療機関が設定） | 5.2 の検査マスタ（版の行を外部キーで指す）、5.3 の検査のセット（管理者が設定。ソフトはセットを決めない）、7.1 |
| REQ-410 の2（検査の日、外注・院内） | 5.4 の `lab_order_content` の `timing`・`scheduled_on`・`destination` と CHECK |
| REQ-410 の3（確定は医師だけ、確定・取消） | 6.3（`order.confirm`。医師だけの操作）、5.4 の版と取消の表。訂正は 3.5 |
| REQ-410 の4（状態） | 4.3 の `LabOrderProgress`（「指示済み」「結果あり」から。検体の状態は REQ-411 で足す） |
| REQ-410 の5（「本日の検査あり」） | 3.2、6.6、7.4 |
| REQ-410 の6（受付の患者と一致しなければ保存できない） | 6.1 の照合、5.4 の複合の外部キー |
| REQ-412 の1（依頼した医師・日時・内容、医師だけ） | 5.5、6.8（`order.nutrition_request.confirm`。医師だけの操作） |
| REQ-412 の2・REQ-107 の1・2（一覧、受け付けた管理栄養士・日時） | 3.3、5.5 の受け付けの表、6.8、7.6。依頼の内容を一覧に出すのは今日の受付がある患者に限り、ほかは依頼を開く読みで見る（6.8 の6。REQ-702 の2 の理由の設定を崩さないため） |
| REQ-412 の4（ソフトが目標・方針を入れない） | 4.4。中身は医師の入れた文字だけ。既定の文・候補・自動の挿入を作らない |
| 共通の【患者の照合】 | 6.1。管理栄養士の一覧から開く依頼の読みは先頭に `patientId` を置く（7.6） |
| 確定した指示が患者の時系列に出る | 4.2 の `IPatientTimelineSource` の実装 |

## 3. 比べた案と選んだもの

### 3.1 置き場所と表の分け方（ADR-0042 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. どちらも Orders（スキーマ `orders`）に、種類ごとの別の表で置く。マスタは既存の版の表に `kind = 'lab'` を足す | ADR-0036 の決定1が見込んだ形（「後に検査・処置の指示と栄養指導の依頼」）。記録の確定・受付の取消との口（`IEncounterOpenOrderDrafts`・`IEncounterRecordPresence`）を種類を足すだけで使える。マスタの版・不変のトリガー・要約値・目録（ADR-0039）をそのまま使える | 採る |
| B. 処方・検査・依頼を1つの「指示」の表（種類の列）にまとめる | 列の多くが種類ごとに NULL になり、処方の量の CHECK・外部キーの守りが種類の条件つきになる。今ある処方の表の移行が要る | 採らない |
| C. 栄養指導の依頼を Records（記録）に置く | 依頼は医師が出して確定する指示で、記録の確定と同じ受付で並ぶ。Records に置くと記録の確定の確かめ（下書きが残れば止める）を Records の中に二重に持つ | 採らない |

表は種類ごとに分け、共通の表を作らない（病名と同じ判断。`diseases.md` 3.1）。照合の処理（6.1）は Orders の中の1つの `internal` の部品（例 `OrderContextCheck`）にまとめ、処方・検査・依頼が使う。モジュールの外の共通の部品にはしない（ADR-0036 の決定4と見直す条件への答え：モジュールをまたいで使う側はまだなく、エラーの符号はモジュールごとに違う。同じモジュールの中なら符号を揃えて1つにできる）。処方の今のコードを書き換えるかは実装で決めてよい（書き換えるなら処方の H2 の試験がそのまま通ること）。

### 3.2 「次回の受診時」の指示を、どの受付の「本日の検査あり」にするか（ADR-0042 の決定2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 結び付けを保存せず、読むときに決める。「次回の受診時」の指示は、**指示を出した受付の診療日の次の診療日の、取消していない受付**に当たる。Reception が受付ごとに「その患者の前回の受診日（その受付より前の診療日で、取消していない受付の最新の日）」を決め、Orders は「指示を出した受付の診療日 ＝ 前回の受診日」の指示を当てる | 受付を取り消せば次の受付に自然に移る。結び付けの行の書き換え・受付の作成への割り込みが要らない。「前回の受診」の定義が Reception の1か所に置ける | 採る |
| B. 受付を作るとき（Reception）に、当たる指示を Orders に問い、結び付けの行を書く | 受付の作成に Orders への書き込みが入り、依存の向き（Reception ← Orders）に逆らう口が要る。受付の取消・診療日の訂正で結び付けを直す処理が要る | 採らない |
| C. 結果が来るまで、指示の後のすべての受付に出す | 次回に検査をしなかったとき（空腹で来なかった、など）にも残り続けて気づける。しかし REQ-410 の5の文言より広く、検査の漏れの抽出（[R-SaMD] F-24、M5-08）と役割が重なる。結果（M3-04）がまだないので、M3-03 の間は消えない | 採らない（12節の5。漏れの抽出は M5-08 で事務的な条件として作る） |

当たる受付（`labDue`）の規則（6.6 で試験に書く）。指示は確定していて取消していないものだけ：

| `timing` | 当たる受付 |
| --- | --- |
| `same_day`（当日） | 指示を出した受付そのもの |
| `next_visit`（次回の受診時） | 同じ患者の、指示を出した受付の診療日より後の最初の診療日の、取消していない受付（同じ日に複数あればすべて） |
| `date`（日付） | 同じ患者の、診療日が `scheduled_on` の取消していない受付 |

- 前回の受診日は日付で比べる。同じ日の2つ目の受付は「次回」にしない（同じ日に「次回の受診時」と書く場面はない）。
- 結果（M3-04）が来た指示（進み具合が `ResultAvailable`。今結び付いている結果があるもの）は、「本日の検査あり」に数えない（受付一覧の `labDueCount` も、看護師・医師の読み `lab-orders/due` も同じ）。結び付けを取り消せば、結果のない指示に戻って再び数える。理由：結果が既に来ている検査に印を出すと、同じ検査をもう一度採りうる。間の受診で採った結果が予定の受診の前に結び付いた場合も同じ（`lab-results-import.md` 6.5、#533 で変えた。HZ-501）。
- 「日付」の指示は、その日に受付がなければどこにも出ない（漏れの抽出は M5-08）。
- 間の受診：指示の後に別の用件の受診があると、「次回の受診時」の印はその受診に出て、予定していた定期の受診には出ない（たとえば D-28 の指示の後、D-14 に風邪で受診すると、印は D-14 に出る。D-14 で検査をしなければ、D0 の定期受診で看護師は検査を採らない）。案 A はこの場面で検査を漏らしうる。案 C なら気づけるが、上の理由で採らず、15節の2で M5-08 と一緒に決める。それまでは残る危険として 15節の7に載せ、印には指示の日と指示した医師を出して、看護師・医師が別の用件の受診だと分かる手がかりを残す（14節）。

### 3.3 管理栄養士の一覧を置く場所と権限（ADR-0042 の決定3）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 一覧の API を Orders に置く。依頼は Orders の表から、栄養指導の予約は Reception の公開の読み（新しい `IAppointmentSchedule`）から、その日の受付の状態は既存の `IEncounterDirectory.ListOfPatientsOnDateAsync` から読む | 依存の向き（Reception ← Orders）のとおりに読める。Reception に新しい「Orders が実装する口」を足さないので、登録の確かめが増えない。M3-09 の「記録あり」も Orders → Records の向きで読める | 採る |
| B. 一覧の API を Reception に置き、依頼を Reception が定める口（Orders が実装）で読む | REQ-107 が受付の要求なのには合うが、依頼の中身（自由記述）が Reception を通り、口と起動時の確かめが1つ増える。M3-09 で記録の印を足すとき、Reception が Records の口も要る | 採らない |
| C. 画面が予約の一覧（今の API）と依頼の一覧（Orders）を別々に読んで並べる | 2つの読みの時点がずれ、片方の失敗で片方だけが出る。受付の状態の結び付けを画面が持つ | 採らない |

権限（REQ-701 の表を変えない）：

| 操作 | 使う操作の識別子 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 理由 |
| --- | --- | --- | --- | --- | --- | --- |
| 依頼の作成・保存・確定・破棄・取消 | `order.nutrition_request.confirm` | ○ | × | × | × | REQ-701 の「栄養指導の依頼を出す・確定する」 |
| 受付の依頼の一覧（診察画面） | `order.nutrition_request.confirm.view` | ○ | × | × | × | 同上 |
| 管理栄養士の一覧、依頼を開く | `record.nutrition.write.view` | 閲 | 閲 | ○ | × | 依頼は栄養指導の記録（REQ-306）の入口。REQ-701 の「栄養指導の記録を書く・確定する」の行の見る範囲をそのまま使う。医事職員は依頼の中身を見ない |
| 依頼を受け付ける | `record.nutrition.write` | × | × | ○ | × | 受け付けは管理栄養士の仕事の始まり（REQ-412 の2）。医師・看護師は「閲」なので書けない |

- 予約の側（栄養指導の予約）は医事職員も今の予約の画面で見られる（`NutritionAppointmentManageView`）。一覧の API は依頼の中身を含むので、上の見る範囲に絞る。
- 新しい操作の識別子を足さないので、`PermissionTable` と REQ-701 の表、試験の写し（`Req701Table`）は変えない。

### 3.4 検査のセットの持ち方（ADR-0042 の決定4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. Orders の表（`orders.lab_set`・`lab_set_item`）に、検査の**符号**（版に依らない）で持つ。管理者が設定する。指示は展開した検査を1つずつ行として持ち、セットを指さない | ADR-0014 の「行を持つ一覧・マスタは使うモジュールの表に型と制約つきで」に合う。マスタの版が上がってもセットを直さずに済む。指示がセットを指さないので、セットを変えても確定した指示の読み方は変わらない | 採る |
| B. 設定の保存先（Tenancy、ADR-0014）に列挙の集合として持つ | 設定の値の型（真偽・量・列挙・集合）に検査の符号の一覧は合わず、符号がマスタにあるかを Tenancy が確かめられない（Orders は右にある） | 採らない |
| C. セットをマスタの版の中に持つ | セットの中身は医療機関が決める（REQ-410 の1）もので、マスタ（出典の版）とは別。版の行を書き換えない守りとも合わない | 採らない |

- セットは書き換えられる表（性格「その他」。`zero_app` に SELECT・INSERT・UPDATE・DELETE）。変更は監査に残す。確定した指示の真正性には関わらない（指示はセットを指さない）。
- 保存のとき、各符号が今の版の検査マスタにあり `available` であることを確かめる（なければ 400 `lab-test-unavailable`）。読むとき（7.1）は、今の版で検査を引き直し、ない・使えない符号は `availability` の印を付けて返す（画面はその検査を足さない）。

### 3.5 検査の指示の訂正（版2）を、このチケットで作らない

REQ-410 の3は「確定・訂正・取消は REQ-320〜323 と同じ扱い」とする。このチケットでは**確定・取消・下書きの破棄**を作り、**訂正（版2）は作らない**（版の表に処方と同じ `supersedes_version_id`・`correction_reason` の列と CHECK を置き、後から足せる形にする）。

- 理由：結果（M3-04）が指示の ID に結び付いた後に指示の中身が変わったとき、結び付いた結果をどう読むか（訂正前の検査の結果を残すか、訂正を止めるか）は M3-04 の設計で決まる。今作ると、その決め方を先取りする。結果がまだない間の訂正は「取消して新しく出す」で同じ結果になる（取消の理由が残り、取消した指示も時系列で印つきで辿れる。REQ-321 の「前の内容と理由が残る」は満たす）。
- 栄養指導の依頼も同じ（REQ-412 は訂正を求めていない）。取消は、別の患者に確定した依頼の後始末に要るので作る。
- 検査の指示の訂正は、M3-04 の後のチケットとして PM に起こしてもらう（15節の未決1）。

## 4. モジュールと責任

### 4.1 Orders の責任（足すもの）

- 検査マスタの版と読み、検査のセット（3.4）。
- 検査の指示：下書き・中身・確定した版・破棄・取消、「本日の検査あり」の判定（3.2）、受付・時系列の口の実装。
- 栄養指導の依頼：下書き・確定した版・破棄・取消・受け付け、管理栄養士の一覧（3.3）。

### 4.2 公開する型・口と、変える他のモジュール

Orders が公開するもの（ほかは `internal`）：`readonly record struct LabOrderId`・`LabOrderVersionId`・`NutritionRequestId`・`NutritionRequestVersionId`（`IGuidIdentifier`）、`LabTestCode`（`^ZL[0-9]{4}\z` の値の型。架空の符号。本物のマスタを入れるときに書式を見直す）、`LabOrderProgress`（4.3）。

| 口 | 定める | 実装する | 変えること | 登録がないとき |
| --- | --- | --- | --- | --- |
| `IEncounterOpenOrderDrafts`（既存） | Records | Orders | 確定も破棄もしていない検査の指示・依頼の下書きも返す。`OpenOrderDraft.Kind` に `lab_order`・`nutrition_request` を足す（`IsCorrection` は ADR-0041 のとおり。検査・依頼は版1だけなので常に偽）。Records の記録の確定は、処方の版1の下書きがあれば今の 409 `open-prescription-drafts`、処方はないがほかの種類の下書きがあれば 409 `open-order-drafts`（本文に種類と作成者。中身は返さない）。BillingLink は今までどおり全件を数える（ADR-0041 の決定2。3.3 の不変条件により、送信の時点で版1の下書きはない） | 起動を止める（今のまま） |
| `IEncounterRecordPresence`（既存） | Reception | Orders | 「生きている」検査の指示・依頼（確定も破棄もしていない下書きがある、または確定して取消していない）があれば受付の取消を拒む | 起動を止める（今のまま） |
| `IEncounterOrderStateSource`（ADR-0041 で決めた。#540 で作る） | Reception | Orders | 入力を受付の要約にし、Reception が受付ごとに前回の受診日を添える（`EncounterOrderStateQuery(EncounterId, PatientId, ServiceDate, PreviousServiceDate?)`）。結果の `EncounterOrderState` に `LabDueCount`（3.2 の当たる指示の数）を足す。#540 と #532 のどちらが先に入っても、後の方が足す | 起動を止める（印が出ないと検査が漏れるため） |
| `IEncounterDirectory`（既存） | Reception | Reception | `GetPreviousServiceDateAsync(EncounterId)` を足す（Orders の 7.4 の「本日の検査」の読みが使う。受付一覧の前回の受診日と同じ照会を使い、定義を1か所に置く） | ― |
| `IAppointmentSchedule`（新。#537 の実装で、#417 でなくした `IAppointmentDirectory` と別の名前にした） | Reception | Reception | `ListNutritionGuidanceOnDateAsync(DateOnly)`：その日の種類「栄養指導」の予約（予約 ID・患者・時刻・状態・結び付いた受付）。取り消した予約は除く。管理栄養士の一覧が使う | ― |
| `IPatientTimelineSource`（既存） | Records | Orders | 検査の指示（`lab-order`）と依頼（`nutrition-request`）の項目を足す。今の確定版だけ（取消は `IncludeVoided` のとき印つき。ADR-0041 の形）。読めるかは、検査は `order.confirm.view` か `specimen.collect.view`（医師・看護師）、依頼は `record.nutrition.write.view`（医師・看護師・管理栄養士）。依頼の行の取消には理由を入れない（7.7。検査の指示の行と違う） | 項目が出ないだけ（今のまま） |

- Records・Reception は Orders を参照しない（依存の向きは ADR-0036 のまま）。

### 4.3 検査の指示の進み具合

`LabOrderProgress`：`Ordered`（指示済み）、`ResultAvailable`（結果あり）。**列に持たず、読むときに決める**：確定して取消していない指示は `Ordered`。`ResultAvailable` は M3-04 が足す結果の事実から決める（M3-04 で、Orders が定め結果を持つモジュールが実装する読みの口か、Orders の中の表かを決める）。REQ-411 の検体の採取・提出は、追記だけの出来事の表（`lab_order_event`。採取した職員・日時など）を足し、その最新の出来事から `SpecimenCollected`・`Submitted` を決める（列挙の値は間に足す。今の表は変えない）。M3-03 の間は、すべての指示が `Ordered`。

### 4.4 持たないもの（[R-SaMD] F-30、REQ-412 の4、REQ-410 の1）

- 依頼の中身の既定の文・候補・自動の挿入（目標値・指導の方針・献立）。サーバーは本文の文字を検証（長さ・制御文字）して保存するだけ。画面も候補を出さない（14節で ux-designer が書く）。テンプレート（M3-18、#547）は依頼に使わない（`record-templates.md` 3.5）。
- 検査の選び方の推奨（「この病名ならこの検査」）、セットの自動の作成。セットは管理者が作る。
- 検査の日・外注か院内かの既定値。どちらも医師が選ぶ（既定を置くと、選ばずに確定した誤りが見えなくなる。ADR-0014 の「診療ルールの既定は使わない」と同じ向き）。

## 5. データモデル

共通は処方メモ 5節の冒頭・5.3 の冒頭のとおり（`tenant_id` と行単位のセキュリティ、`tenant_id` を先頭にした一意制約・外部キー、複合の外部キーの列は非NULL、時刻は DB の `now()`、職員は `ICurrentUser.StaffId` から）。

### 5.1 表の一覧と権限

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `orders.lab_test` | その他（マスタ） | SELECT |
| `orders.lab_set`・`orders.lab_set_item` | その他（設定） | SELECT、INSERT、UPDATE、DELETE |
| `orders.lab_order`・`lab_order_content`・`lab_order_item`・`lab_order_version`・`lab_order_cancellation` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.lab_order_draft` | 保存期間あり（下書き） | SELECT、INSERT、UPDATE |
| `orders.lab_order_number`（依頼番号。#1629、`specimen-collection.md` 3.1） | 確定版・保存期間あり | SELECT、INSERT |
| `orders.lab_order_number_counter`（依頼番号の連番） | その他（状態） | SELECT、INSERT、UPDATE |
| `orders.nutrition_request`・`nutrition_request_version`・`nutrition_request_cancellation`・`nutrition_request_acceptance` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.nutrition_request_draft` | 保存期間あり（下書き） | SELECT、INSERT、UPDATE |

- 性格 `finalized` の表を足すので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。追記だけの表は `OrdersModule.AppendOnlyTables` に足す（`DatabaseRoleGuard` の7）。すべて医療機関で分ける表（`IsolatedTables`）に足す。
- 下書きの表には処方と同じ、守る列のトリガー（同一性の列を変えない、`finalized_version_id`・`discarded_at`・`discarded_by` は NULL から一度だけ、破棄・確定した下書きの中身を変えない。処方メモ 15.5 の BEFORE UPDATE の行と同じ）を置く。SQLSTATE は Orders の次の空き（#540 の `ZR004` の次）を実装で振る。
- 追記だけの表では行のロックの句を使わない（処方メモ 6.4 の2）。取消・確定の競合は下の一意制約で止める（訂正がないので勧告ロックは要らない。訂正を足すときに処方メモ 15.5 と同じ勧告ロックとトリガーを足す）。

### 5.2 検査マスタ（`kind = 'lab'`）

- `orders.master_release.kind` と `master_current.kind` の CHECK に `'lab'` を足す（`diseases.md` 5.2 と同じ移行の形）。
- 架空のマスタ：`src/Modules/Zero.Modules.Orders/Masters/zero-fictional-lab-master-2026.12.1.json`（出典 `ZERO架空マスタ`、版 `2026.12.1`）。検査の名前は一般の名前（例：HbA1c、空腹時血糖、尿一般、AST、ALT、LDLコレステロール、eGFR を含む血清クレアチニン）でよいが、**符号（`ZL0001` など）は架空**にし、JLAC10 などの公開のコードを写さない（#64 の仮の方針。利用条件は researcher の調査を待つ。本物のマスタは M4 の前の OQ-09）。CASE-01 の場面6の検査（HbA1c、空腹時血糖）を入れる。
- 読み込みは処方のマスタと同じ流れ（種まき、要約値 `content_sha256`、`master-version-content-changed`、目録 `OrderMasterCatalog`。一度埋め込んだファイルは変えない・消さない。ADR-0039 の決定2）。外の検査のマスタは、運用者のコマンド `--load-master` で読み込み、`--use-master` で切り替える（#1668。`order-master-loading.md` 4〜6節）。切り替えで中身の変わる検査を、使っているセットが指しているときは、セットの名前を見せ、その数を打ち直してもらう。

`orders.lab_test`（検査。版ごと）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`release_id` | `uuid` | 主キーの一部。`release_kind text NOT NULL CHECK (release_kind = 'lab')`、`FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind)` |
| `code` | `text` | 主キーの一部。`CHECK (code ~ '^ZL[0-9]{4}$')`（値の型と同じ書式） |
| `name` | `text` | 非NULL、1〜100文字 |
| `name_kana` | `text` | 非NULL（検索用） |
| `specimen` | `text` | 非NULL、`CHECK (specimen IN ('blood','urine','other'))`（看護師が採るものの目安。REQ-411 のラベルで使う） |
| `available` | `boolean` | 非NULL |

- UPDATE・DELETE・TRUNCATE を拒むトリガー（`orders.master_row_immutable()`、処方メモ 13節の18）を置く。請求用のコードは M3-14 で足す（`drug.claim_code` と同じ形）。

### 5.3 検査のセット

`orders.lab_set`：`tenant_id`・`id`（主キー）、`name`（非NULL、1〜50文字、`UNIQUE (tenant_id, name)`）、`display_order`（`smallint` 非NULL）、`active`（`boolean` 非NULL。使わなくなったセットは消さずに外す）、`updated_at`・`updated_by`（非NULL）。

`orders.lab_set_item`：`tenant_id`・`set_id`（`FOREIGN KEY (tenant_id, set_id) REFERENCES orders.lab_set`）、`item_no`（`smallint`、`CHECK (item_no BETWEEN 1 AND 50)`、主キー `(tenant_id, set_id, item_no)`）、`test_code`（非NULL、書式の CHECK、`UNIQUE (tenant_id, set_id, test_code)`）。版を指さない（3.4）。セットの保存は、行を消して入れ直す（1つのトランザクション）。

### 5.4 検査の指示

処方の表の形（指示の行は変えない、中身は保存のたびに足す、下書きは今の中身を指す、版は揃った中身を指す）をそのまま当てる。

`orders.lab_order`（指示。1件1行、変えない）：`id`（主キー `LabOrderId`）、`tenant_id`、`patient_id`、`encounter_id`、`service_date`（`date` 非NULL。作成のときに `IEncounterDirectory` で読んだ受付の診療日の写し。3.2 の判定と「日付」の CHECK に使う）、`author`、`created_at`、`create_request_id`（`UNIQUE (tenant_id, author, create_request_id)`）。`UNIQUE (tenant_id, id, patient_id)`、`UNIQUE (tenant_id, id, patient_id, author)`、`UNIQUE (tenant_id, id, patient_id, service_date)`（中身の参照先）。

`orders.lab_order_content`（中身。保存のたびに1行。変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`lab_order_id`・`patient_id`・`order_service_date` | | すべて非NULL。`FOREIGN KEY (tenant_id, lab_order_id, patient_id, order_service_date) REFERENCES orders.lab_order (tenant_id, id, patient_id, service_date)` |
| `timing` | `text` | `CHECK (timing IN ('same_day','next_visit','date'))`。NULL は「まだ選んでいない」 |
| `scheduled_on` | `date` | `CHECK ((timing = 'date') = (scheduled_on IS NOT NULL))`（NULL の `timing` では `scheduled_on` も NULL）、`CHECK (scheduled_on IS NULL OR scheduled_on > order_service_date)`（指示の日より後だけ。当日は `same_day` を使う） |
| `destination` | `text` | `CHECK (destination IN ('outside','inside'))`（外注・院内）。NULL は「まだ選んでいない」 |
| `complete` | `boolean` | 非NULL。`CHECK (NOT complete OR (timing IS NOT NULL AND destination IS NOT NULL))`。行が1つ以上あることはアプリが決める |
| `created_at`・`created_by` | | 非NULL |

- `UNIQUE (tenant_id, id, lab_order_id, patient_id)`（下書きから）、`UNIQUE (tenant_id, id, lab_order_id, patient_id, complete)`（版から）、`UNIQUE (tenant_id, id, complete)`（行から）。

`orders.lab_order_item`（中身の1行＝1つの検査）：`tenant_id`・`content_id`・`content_complete`（非NULL、`FOREIGN KEY … REFERENCES orders.lab_order_content (tenant_id, id, complete)`）、`item_no`（`CHECK (item_no BETWEEN 1 AND 50)`、主キー `(tenant_id, content_id, item_no)`）、`test_release_id`・`test_code`（非NULL、`FOREIGN KEY (tenant_id, test_release_id, test_code) REFERENCES orders.lab_test`。行ごとの出典と版）、`test_name`（非NULL。選んだときの名前の写し）。`UNIQUE (tenant_id, content_id, test_code)`（同じ指示に同じ検査を二度入れない。入力の誤りを DB で止める形式の検査で、医学的な判定ではない）。

- 指されている中身に行を足させない封のトリガー（処方の `ZR003` と同じ形。AFTER INSERT、下書きか版が既に指していれば拒む）。

`orders.lab_order_draft`（下書き）：処方メモ 5.3 の `prescription_draft` と同じ列（`version_number`、`patient_id`、`author`、`content_id`（同じ指示・同じ患者の中身だけ）、`revision`、`last_drafted_at`、`finalized_version_id`、`discarded_at`・`discarded_by` と CHECK）。主キー `(tenant_id, lab_order_id, version_number)`、`CHECK (version_number = 1)`（3.5。訂正を足すときに処方メモ 15.5 の `attempt_number` などと一緒に外す）。書き手の外部キーは `(tenant_id, lab_order_id, patient_id, author) REFERENCES orders.lab_order`。

`orders.lab_order_version`（確定した版。追記だけ）：処方メモ 5.3 の `prescription_version` と同じ列（`version_number`、`supersedes_version_id`・`correction_reason` と CHECK、`content_id`・`content_complete` と `CHECK (content_complete)`、`author`・`finalized_by` と `CHECK (finalized_by = author)`、`finalized_at`、`finalized_from_revision`、`finalize_request_id`、`patient_demographics_version`）。`acknowledged_note_lines` は持たない。`UNIQUE (tenant_id, lab_order_id, version_number)`、`UNIQUE (tenant_id, id, lab_order_id, version_number)`、`UNIQUE (tenant_id, id, patient_id)`。

`orders.lab_order_cancellation`（取消。指示ごとに1行、追記だけ）：処方メモ 15.5 の `prescription_cancellation` と同じ列と制約（主キー `(tenant_id, lab_order_id)`、`patient_id`・`author` の書き手の外部キー、`cancelled_version_id`・`cancelled_version_number` の版への外部キー、`cause IN ('mixup','other')`、`reason`、`CHECK (cancelled_by = author)`、`cancelled_at`、`cancel_request_id`）。

**今の確定版**：取消の行がない指示の、`supersedes_version_id` で指されていない版。Orders の中の1つの照会（`CurrentLabOrderVersions`）にまとめ、一覧・「本日の検査あり」・時系列・受付の取消の確かめのすべてが使う。

### 5.5 栄養指導の依頼

中身は自由記述の3つだけで、マスタを指す行がない。記録（ADR-0024）と同じく、下書きは文字の列を書き換え、版に写す形にする（処方のような中身の表は、行の制約を DB で守るための形で、依頼には要らない）。

`orders.nutrition_request`（依頼。1件1行、変えない）：`id`（主キー `NutritionRequestId`）、`tenant_id`、`patient_id`、`encounter_id`、`author`、`created_at`、`create_request_id`（一意）。`UNIQUE (tenant_id, id, patient_id)`、`UNIQUE (tenant_id, id, patient_id, author)`。

`orders.nutrition_request_draft`：`tenant_id`・`nutrition_request_id`・`version_number`（主キー、`CHECK (version_number = 1)`）、`patient_id`・`author`（書き手の外部キー）、`purpose`・`requested_guidance`・`cautions`（`text` 非NULL、空可、それぞれ1000文字以下）、`revision`、`last_drafted_at`、`finalized_version_id`、`discarded_at`・`discarded_by`（処方の下書きと同じ CHECK とトリガー）。

`orders.nutrition_request_version`（確定した版。追記だけ）：`id`（主キー）、`tenant_id`・`nutrition_request_id`・`patient_id`（依頼への複合の外部キー）、`version_number`（`supersedes_version_id`・`correction_reason` と処方と同じ CHECK）、`purpose`・`requested_guidance`・`cautions`（`text` 非NULL、1000文字以下。`CHECK (length(btrim(purpose)) >= 1)`（目的のない依頼を確定させない。全角の空白の扱いは記録の理由の CHECK と同じ式））、`author`・`finalized_by`（`CHECK (finalized_by = author)`）、`finalized_at`、`finalized_from_revision`、`finalize_request_id`（一意）、`patient_demographics_version`。`UNIQUE (tenant_id, id, nutrition_request_id, version_number)`、`UNIQUE (tenant_id, id, patient_id)`。

- 「指導してほしいこと」「注意点」を空で確定できるかは医師に任せる（目的だけを必須にする。【推測】：依頼の目的が書かれていれば管理栄養士は指導を組み立てられる。空の欄はそのまま「記載なし」と出す）。

`orders.nutrition_request_cancellation`：検査の指示の取消と同じ形（`nutrition_request_id` を主キーに）。

`orders.nutrition_request_acceptance`（受け付け。依頼ごとに1行、追記だけ。REQ-412 の2）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`nutrition_request_id` | `uuid` | 主キー（受け付けは一度だけ） |
| `patient_id` | `uuid` | 非NULL |
| `accepted_version_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, accepted_version_id, patient_id) REFERENCES orders.nutrition_request_version (tenant_id, id, patient_id)`（**確定した版で、同じ患者のものだけを受け付けられる**） |
| `accepted_by` | `uuid` | 非NULL（管理栄養士。職種はアプリの認可で確かめる） |
| `accepted_at` | `timestamptz` | 非NULL、既定 `now()` |
| `accept_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, accepted_by, accept_request_id)` |

- `accepted_version_id` が `nutrition_request_id` の版であることは、`FOREIGN KEY (tenant_id, accepted_version_id, nutrition_request_id) …`（版の表に `UNIQUE (tenant_id, id, nutrition_request_id)` を置く）でも守る。
- 取消した依頼は受け付けない（アプリで 409。受け付けた後の取消は許し、一覧で「取消」と出す。6.9）。

## 6. 手順

すべて1つの作業の単位のトランザクション。ロックの順は「受付の行（`LockAsync`）→ 自分の行（下書きの `FOR UPDATE`）→ 監査」（処方メモ 6節）。

### 6.1 照合（どの操作にも共通。共通の【患者の照合】）

処方メモ 6.1 と同じ。受付をパスに持つ操作は受付の患者を正とし、本文の `patientId` と違えば 409。指示・依頼をパスに持つ操作は、本文の `patientId`・`encounterId` を行の患者・受付と照らす。符号は `lab-order-context-mismatch`・`nutrition-request-context-mismatch`。何も書かず、拒否の記録を残す（取り違えの未遂）。依頼の受け付け（6.9）は本文の `patientId` を依頼の患者と照らす（受付をまたぐ一覧から開くため、`encounterId` は求めない）。

### 6.2 検査の指示の作成

`POST /api/encounters/{encounterId}/lab-orders`（本文：`requestId`、`patientId`）

1. `LockAsync(受付)`。見えなければ 404。照合（6.1）。
2. 冪等キー（処方メモ 6.2 の2と同じ形）：同じ職員・同じ `requestId` の指示（`create_request_id`）があれば、その指示の受付・患者を、パスの受付・本文の `patientId` と比べる。どちらも同じなら 200 で同じ指示を返し、違えば 409 `request-id-reused`（何も書かない。前の指示の中身は返さない）。写す操作はないので、写した元は比べない。
3. 取消の受付は 409 `encounter-cancelled`、`examination_finished`・`awaiting_billing` は 409 `encounter-examination-finished`（ADR-0036 の決定3と同じ。3.3 の不変条件を検査の指示にも当てる）。
4. 受付の診療日を `IEncounterDirectory.GetAsync` で読み、指示（`service_date`）・空の中身（`complete = false`、`timing`・`destination` は NULL）・版1の下書きを足す。
5. 監査 `lab_order.draft_created`。

### 6.3 保存と確定

- 保存 `PUT /api/lab-orders/{labOrderId}/draft`：処方メモ 6.7 と同じ（照合、下書きの `FOR UPDATE`、作成者、破棄・確定済み、`revision`）。行の検査は本文の符号と、画面が検索した版（`testReleaseId`）で受け、版が今の版でなければ 409 `master-release-changed`。同じ検査の二度入れは 400 `duplicate-lab-test`。`scheduled_on` が指示の診療日以前なら 400 `scheduled-on-not-after-order-date`。`complete` は「行が1つ以上、`timing`・`destination` がある」でアプリが決める。
- 確定 `POST /api/lab-orders/{labOrderId}/finalize`：処方メモ 6.3 の手順1〜5・7〜9 と同じ（`order.confirm`、医師だけ）。揃っていなければ 400 `lab-order-incomplete`。行の検査が今の版にない・使えなければ 409 `master-entry-unavailable`。受付の状態は変えない。**同じトランザクションで依頼番号を1つ付ける**（#1629。`specimen-collection.md` 3.1。取消しても番号は消さず、使い回さない）。監査 `lab_order.finalized`。
- 破棄 `POST /api/lab-orders/{labOrderId}/discard`：処方メモ 6.6 と同じ。監査 `lab_order.draft_discarded`。

### 6.4 取消

`POST /api/lab-orders/{labOrderId}/cancel`（本文：`requestId`、`patientId`、`encounterId`、`expectedVersionId`、`cause`、`reason`）

1. 指示を読む（見えなければ 404）。照合（6.1）。`LockAsync(指示の受付)`。**以下の確かめはすべてロックの下で読み直して行う**（6.9 の2と同じ）。
2. 冪等キー（6.9 の3と同じ形）：同じ職員・同じ `requestId` の取消の行（`UNIQUE (tenant_id, cancelled_by, cancel_request_id)` で1つに決まる）があれば、その行の指示（`lab_order_id`）・患者（`patient_id`）・取消した版（`cancelled_version_id`）を、今回の指示（パス）・本文の `patientId`・`expectedVersionId` と比べる。3つとも同じなら 200 で同じ結果を返し、1つでも違えば 409 `request-id-reused`（何も書かない。前の取消の指示・患者・日時は応答に入れない）にする。別の指示に同じ `requestId` が送られたとき、前の指示（別の患者かもしれない）の取消の結果を 200 で返すと、医師は今回の指示を取消したと思い、指示が残って次の受付で「本日の検査あり」と出るため。この確かめは3以降より先に行う（二度押しが同時に届いたとき、2つ目はロックを待ち、1つ目の後にここで同じ結果になる。取消の後に受付が取り消されても、送り直しは 200 になる。処方メモ 15.6.3 の3が4aより先なのと同じ順）。処方メモ 15.6.3 の3は、その処方の取消の行しか見ず、別の処方に同じ `requestId` が送られたときを決めていないので、ここの根拠にしない（処方側の穴は別のチケットで直す）。
3. 取消の受付なら 409 `encounter-cancelled`。作成者でなければ 403 `not-order-author`（処方の取消と同じく書き手だけ。ADR-0041）。
4. この指示に取消の行があれば 409 `already-cancelled`（2で返らなかったので、別の操作（別の `requestId`・別の職員）による取消）。
5. 今の確定版が `expectedVersionId` でなければ 409 `lab-order-version-conflict`。確定していなければ 409 `lab-order-not-finalized`（下書きは破棄する）。
6. 結果が結び付いた指示の取消：`lab-results-import.md` 5.4 の「指示の取消との関係」のとおり（生きている結び付けがある指示は取り消せず 409 `lab-order-has-results`。DB の `lab_order_cancellation` のトリガーも拒む。M3-04 で決めた）。
7. 取消の行を足す。受付の状態は変えない（`examination_finished` の後でも取消せる。取消は下書きを作らないので 3.3 の不変条件を崩さない）。監査 `lab_order.cancelled`。
8. 万一、取消の主キー・`(tenant_id, cancelled_by, cancel_request_id)` の一意の違反になったとき（ロックを通らない書き込みの道ができたときの守り）は、トランザクションを戻して新しいトランザクションで1から一度だけやり直す（2で同じ結果の 200 か 409 `request-id-reused`、4で 409 `already-cancelled` になる。6.9 の7と同じ）。一意の違反をそのまま 500 や 409 にしない。

### 6.5 記録の確定・受付の取消との関係

- 記録の確定：4.2 の `IEncounterOpenOrderDrafts` のとおり。処方メモ 3.3 の不変条件（`examination_finished`・`awaiting_billing` の受付に版1の下書きはない）は、検査の指示・依頼にも成り立つ（作成も記録の確定も同じ受付の行をロックする）。
- 受付の取消：生きている検査の指示・依頼があれば 409 `encounter-has-records`。

### 6.6 「本日の検査あり」（受付一覧・受付の読み）

- 受付一覧（`GET /api/encounters`）：Reception が、一覧の受付ごとに前回の受診日を1つの照会で決め（`encounter_status` の取消でない受付のうち、同じ患者・より前の診療日の最大）、`IEncounterOrderStateSource` に渡す。Orders は 3.2 の表の規則で、今の確定版の指示を数える（1回の照会。受付ごとに往復しない）。行に `labDueCount` を足す。
- 受付の読み（`GET /api/encounters/{encounterId}`）にも同じ値を足す（看護師の画面・予診の画面（M3-02）が使う）。
- 数だけを返し、検査の名前は返さない（受付一覧は医事職員も見る。中身は 7.4 を権限つきで読む）。

### 6.7 依頼の作成・保存・確定・破棄・取消

検査の指示（6.2〜6.4）と同じ手順で（作成の冪等キーは 6.2 の2、確定は処方メモ 6.3 の3、取消は 6.4 の1〜8。取消の冪等キーは、取消の行の依頼（`nutrition_request_id`）・患者・取消した版を、今回の依頼・本文の `patientId`・`expectedVersionId` と比べ、違えば 409 `request-id-reused`。何も書かない）、権限は `order.nutrition_request.confirm`、監査は `nutrition_request.*`。保存は文字の列を書き換え `revision` を1つ増やす（中身の表はない）。確定は下書きの文字を版に写す（`purpose` が空なら 400 `nutrition-request-incomplete`）。文字は境界で検証する（長さ、制御文字は改行・タブを除き拒む）。

**「空」の判定（#752）**：確定の `purpose`、取消の `reason`、下書きの保存の応答の `complete` は、見える文字が1つもない文字列（Unicode の空白・制御文字・書式文字だけ。ノーブレークスペース、ゼロ幅の空白など）を空とみなす。確定は 400 `nutrition-request-incomplete`、取消は今と同じ `errors.reason` の 400 で返す（新しい型を作らない）。**この厳しい判定は、この入口だけに当てる。**取り込み（`OrdersPortability.Nutrition.cs`）は今の判定（DB の CHECK と同じ。半角と全角の空白・タブ・改行だけを空とみなす）のままにし、別の関数に分ける。今までに確定できていた版・取消の理由（ノーブレークスペースだけの目的など）が1件でもある医療機関で、書き出しの取り込みが `value.invalid` で止まり、復元できなくなるのを避けるため。DB の CHECK も変えない。

### 6.8 管理栄養士の一覧

`GET /api/nutrition-worklist?date=`（既定は今日。`record.nutrition.write.view`）

1. その日の栄養指導の予約（`IAppointmentSchedule`）。
2. （#538 で置き換える：`nutrition-records.md` 6.8 の (a)〜(e) を正とする。ADR-0053 の決定5。受け付けた依頼は生きている確定した栄養指導の記録が結び付くまで、受け付けた後に取消した依頼は取消を確かめるまで、日付によらず出す。実装の PR でこの項を書き換える。）依頼：今の確定版があり取消していない依頼のうち、(a) 受け付けていないもの（日付によらない。前の日の依頼も残る）、(b) その日に受け付けたもの。加えて、その日に受け付けた依頼で取消の行があるものを「取消」の印つきで出す（受け付けた管理栄養士が知るため）。受け付けと取消の時刻の前後では決めない（6.9 のロックで「取消の後の受け付け」は起きないが、時刻の比べで行が一覧から消える読み方を作らないため）。
3. 1・2の患者の、その日の受付（取消を除く）を `IEncounterDirectory.ListOfPatientsOnDateAsync` で読み、受付の状態を付ける（ない患者は「本日の受付なし」）。あわせて、2の患者の**今日の**受付（取消を除く）を同じ口で今日の日付で読む（`?date=` が今日なら同じ読みを使う）。「今日」は既存の閲覧の監査と同じ、DB の時刻を Asia/Tokyo で表した日付（`IPatientVisitInfo.HasVisitTodayAsync` と同じ定め）で、`?date=` によらない。予約は数えない（`HasVisitTodayAsync` が受付だけを見るのと揃える）。6の中身を出すかどうかと閲覧の記録は、この今日の受付で決める。
4. 患者の患者番号・氏名・年齢（その日の時点）を `IPatientDirectory` で読む。
5. 予約と依頼は別の行のまま返す（同じ患者の予約と依頼を1行にまとめない。まとめの誤りで依頼が隠れないため。並べ方は画面の節で決める）。
6. 依頼の中身と監査：依頼の中身（`purpose`・`requestedGuidance`・`cautions`。医師の自由記述）は、**今日の受付（3）がある患者の行にだけ入れる**。今日の受付がない患者の行は、中身の3つの欄を `null` にし `contentWithheld = true` を付けて返す（患者・依頼した医師・確定の日時・受け付け・取消の印・受付の状態は出す）。中身は依頼を開く読み（7.6 の `GET /api/nutrition-requests/{id}`）で見る。
   - 中身を入れた行の患者ごとに、`IPatientAccessAudit.OpenAsync(patient, hasAppointmentToday: true, accessReason: null, target: nutrition_worklist（ID は患者ID）)` を1回呼ぶ（2で「取消」の印つきで出した依頼の患者も含む。同じ患者の依頼が複数あっても1回）。今日の受付がある患者なので、記録は `patient.viewed` になり、理由の設定に当たらず止まらない。対象の種類 `nutrition_worklist` は `audit-integrity-chain.md` の対象の種類の一覧に実装の PR で足す。応答の前の1つのトランザクションで呼び（`OpenAsync` が開いた作業の単位で）、コミットできなければ一覧を返さない。`IAuditRecorder` を Orders から直接使わない。
   - 中身を除いた行（今日の受付がない患者）には閲覧の記録を積まない。中身を返さない一覧の読みとして、`prescriptions.md` の `open-corrections`（患者の表示名を返し、中身を返さないので `OpenAsync` を呼ばない）と同じ扱いにする。中身を開くのは 7.6 の読みで、そこで `OpenAsync`（今日の受付の有無・理由）が効く。
   - 理由：REQ-702 の2（受付のない患者を開く理由を選ばせるかは医療機関が設定する）と、`prescriptions.md`（閲覧の監査を省く例外を作らない）・`fhir-read-api.md`（理由なしに読める道を作らない）の決めを崩さないため。一覧全体で理由を求める形（受付のない患者が1人いれば一覧が「理由が要る」で止まる）にすると、理由を選ばせる設定の医療機関で受け箱が日常的に止まり、REQ-412 の2（依頼が見える）を損なう。中身を除いた行でも「依頼がある」ことは見えるので、REQ-412 の2 は満たす。REQ-107 の2の「依頼の内容が一覧に出る」は、今日の受付がある患者に限る（多くの依頼は今日の診察で出て、その日のうちに栄養指導をするので、その場面では中身が一覧に出る【推測】）。前の日の依頼・予約だけで今日はまだ受付のない患者は、7.6 で開く（理由の設定がある医療機関では理由を選ぶ）。
   - 予約だけの行（依頼のない患者）は、氏名・年齢・予約の時刻と受付の状態だけで、予約一覧（`appointments.md`）と同じ扱いにする（閲覧の記録は積まない）。
   - （#956 で足した）この口は `patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい口」の表に載る。患者ごとの記録は上のとおりで、加えて、一覧を読んだことを患者IDを持たない一覧の単位の記録で1件残す（`nutrition_request.worklist_viewed`。予約一覧の `reception.appointment_list_viewed` と同じ形。空の一覧でも残し、記録できなければ一覧を返さない。8節の表。#960 の分を #752 で実装した）。
   - 依頼を開く（7.6 の `GET /api/nutrition-requests/{id}?accessReason=`）ときは、ほかの記録の読みと同じく `IPatientAccessAudit.OpenAsync`（今日の受付の有無は `IPatientVisitInfo.HasVisitTodayAsync`、対象は依頼）。理由を選ばせる設定で今日の受付がなく理由がなければ 403 `urn:zero:problem:access-reason-required`（`patients.md` 5.4節と同じ）。

### 6.9 依頼の受け付け

`POST /api/nutrition-requests/{nutritionRequestId}/accept`（本文：`requestId`、`patientId`、`expectedVersionId`。`record.nutrition.write`）

ロックの順は、依頼の取消（6.7。6.4 と同じ手順）と同じ「依頼の受付の行（`LockAsync`）→ 監査」（処方メモ 6節・visit-flow.md 6.0 の「受付の行 → 自分の行 → 監査」。受け付けの表は追記だけなので「自分の行」の行のロックは取らない（5.1 の追記だけの表の扱い））。取消と受け付けが同じ受付の行で順に並ぶので、取消の確かめを DB の制約に頼らずアプリで行っても、両方が「相手の行がない」を見て両方とも書くことはない。

1. 依頼を読む（見えなければ 404）。本文の `patientId` と照らす（6.1）。
2. `LockAsync(依頼の受付)`（依頼を作った受付。受付は依頼があるので取り消せない（6.5）ため、取消の受付は来ない）。**以下の確かめはすべてロックの下で読み直して行う**（1で読んだ値を使わない）。
3. 冪等キー：同じ職員・同じ `requestId` の受け付けの行があれば、その行の依頼（`nutrition_request_id`）・患者（`patient_id`）・版（`accepted_version_id`）を、今回の依頼（パス）・本文の `patientId`・`expectedVersionId` と比べる。3つとも同じなら 200 で同じ結果を返し、1つでも違えば 409 `request-id-reused`（何も書かない。前の受け付けの依頼・患者・職員・日時は応答に入れない）にする（処方メモ 6.2 の2・6.3 の3・15.6.1 の3と同じ。別の依頼に同じ `requestId` が送られたとき、前の依頼（別の患者かもしれない）の受け付けの結果を 200 で返して、今回の依頼を受け付けたと思わせないため）。この確かめは4・5より先に行う（二度押しが同時に届いたとき、2つ目はロックを待ち、1つ目の確定の後にここで同じ結果になる。lessons「同時に届いたときはロックの下で requestId を先に確かめ直す」、#566）。
4. 取消の行がある、または今の確定版が `expectedVersionId` でなければ 409 `nutrition-request-not-current`。
5. 既に受け付けていれば 409 `nutrition-request-already-accepted`（受け付けた職員と日時を返す）。
6. 受け付けの行を足す。監査 `nutrition_request.accepted`。
7. 万一、受け付けの主キー・`(tenant_id, accepted_by, accept_request_id)` の一意の違反になったとき（ロックを通らない書き込みの道ができたときの守り）は、トランザクションを戻して新しいトランザクションで2から一度だけやり直す（3で同じ結果の 200、5で 409 になる）。一意の違反をそのまま 500 や 409 にしない。

取消（6.7）の側も、受け付けの有無に関わらず同じ受付の行をロックしてから取消の行を足す（6.4 の1のとおり）。受け付けた後の取消は許す（5.5・15節の5）。

## 7. API

権限：検査の指示の書く操作は `order.confirm`、診察画面の読みは `order.confirm.view`（処方と同じ）。依頼は 3.3 の表。患者の情報を返す読みは `IPatientAccessAudit.OpenAsync` を呼ぶ。本文の知らない項目は 400。書き込みの 409 は中身を返さない。読みの応答の先頭に、受付から決めた `encounterId`・`patientId` を置く（処方メモ 7.3。画面が開いている受付・患者と照らすため）。

### 7.1 検査マスタとセット

| API | 権限 | 内容 |
| --- | --- | --- |
| `GET /api/order-masters/lab-tests?q=&limit=` | `order.confirm.view` | 今の版の使える検査の検索（名前・かな・符号の前方一致、上限50）。`releaseId`・`source`・`version`・`code`・`name`・`specimen` |
| `GET /api/lab-sets` | `order.confirm.view` | 使っているセット（`active`）を表示の順に。各項目を今の版で引き直し、`releaseId`・`code`・`name`・`availability`（`ok`・`not-in-release`・`unavailable`） |
| `GET /api/admin/lab-sets`、`POST /api/admin/lab-sets`、`PUT /api/admin/lab-sets/{setId}` | `settings.read` / `settings.update`（管理者） | 外したセットも含む読み、作成、名前・並び・`active`・項目（符号の並び）の置き換え。監査 `lab_set.created`・`lab_set.updated` |

### 7.2 検査の指示

| API | 本文 | 応答 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/lab-orders` | `requestId`、`patientId` | 201：`labOrderId`、`revision` |
| `PUT /api/lab-orders/{labOrderId}/draft` | `patientId`、`encounterId`、`expectedRevision`、`timing`（省略可）、`scheduledOn`（`timing = date` のときだけ）、`destination`（省略可）、`items`（`itemNo`・`testReleaseId`・`testCode`） | 200：`revision`、`lastDraftedAt`、`complete`、`availability`（行ごと） |
| `POST /api/lab-orders/{labOrderId}/finalize` | `requestId`、`patientId`、`encounterId`、`expectedRevision` | 200：`labOrderId`、`versionId`、`finalizedAt` |
| `POST /api/lab-orders/{labOrderId}/discard` | `patientId`、`encounterId`、`expectedRevision` | 200 |
| `POST /api/lab-orders/{labOrderId}/cancel` | `requestId`、`patientId`、`encounterId`、`expectedVersionId`、`cause`、`reason` | 200：`cancelledAt` |

- セットから選ぶときは、画面が 7.1 の展開を `items` に足して保存する（指示はセットを指さない。3.4）。

### 7.3 受付の検査の指示の一覧

`GET /api/encounters/{encounterId}/lab-orders`（`order.confirm.view`）：先頭に `encounterId`・`patientId`。`finalized`（今の確定版：`labOrderId`・`versionId`・`author`・`finalizedAt`・`timing`・`scheduledOn`・`destination`・`items`（`code`・`name`・`source`・`version`）・`progress`）、`cancelled`（この受付で取消した指示：要約と `cause`・`cancelledAt`）、`myDrafts`、`otherDrafts`（作成者だけ）、`due`（この受付に当たる、ほかの受付で出した指示。7.4 と同じ形）。

### 7.4 本日の検査（看護師の画面）

`GET /api/encounters/{encounterId}/lab-orders/due`（`specimen.collect.view`：医師・看護師）：先頭に `encounterId`・`patientId`。この受付に当たる指示（3.2。当日の指示を含む）を、指示した医師・指示の日・`timing`・`destination`・`items`（`name`・`specimen`）・`progress` で返す。前回の受診日は `IEncounterDirectory.GetPreviousServiceDateAsync` から（受付一覧と同じ定義）。

### 7.5 栄養指導の依頼（医師）

`POST /api/encounters/{encounterId}/nutrition-requests`、`PUT /api/nutrition-requests/{id}/draft`（`purpose`・`requestedGuidance`・`cautions`）、`POST …/finalize`・`…/discard`・`…/cancel`：検査の指示と同じ本文の形。`GET /api/encounters/{encounterId}/nutrition-requests`（`order.nutrition_request.confirm.view`）：`finalized`（受け付けの有無・受け付けた職員・日時を含む。`records` は `nutrition-records.md` 7.5）、`cancelled`（#1126 の実装から、行に `records` を足す。同 7.5）、`myDrafts`、`otherDrafts`、`earlierOpen`・`earlierOpenTruncated`、`serverNow`（この読みの DB の時刻。医師の面の時点の表示に使う。#752）。

`earlierOpen`（#752。この患者の、ほかの受付で出した、記録がまだの依頼。前の受付で出した誤った依頼を取消すために要る。14.6）：

- 条件（すべて満たすもの）：パスの受付と同じ患者（患者の条件は SQL に入れ、ほかの患者の依頼を読まない。HZ-010）、パスの受付とは別の受付、今の確定版がある、取消の行がない、生きている確定した栄養指導の記録がない（下書きだけなら出す）。最後の条件は `INutritionRecordFacts.GetByRequestsAsync(…, viewer: 今の職員)` で決め、Records の表を直に読まない。
- 行：`nutritionRequestId`・`versionId`・`encounterId`（依頼を出した受付）・`serviceDate`（その受付の診療日）・`requestedBy`（`staffId`・`displayName`）・`finalizedAt`・`purpose`・`requestedGuidance`・`cautions`・`acceptance`・`authoredByMe`・`records`（`readStateForViewer` を含む）。`acceptance` と `records` は `finalized` の行と同じ形で、合成した「状態」の値は作らない。
- 並びと上限：`finalizedAt` の新しい順（同じなら `versionId` の順）に50件まで。記録の有無で除いた**後に**50件を数える（先に50件で切ると、記録の済んだ依頼に押し出されて、残っている依頼が黙って消える）。50件を超えたら `earlierOpenTruncated` を真にする。
- 患者の情報の範囲：開いている患者の依頼だけなので、閲覧の記録は今の `OpenAsync` の1件のまま。書き込みの 409 は `earlierOpen` を返さない。

### 7.6 管理栄養士の一覧と依頼を開く

- `GET /api/nutrition-worklist?date=`：`date`、`appointments`（`appointmentId`・`patient`・`startsAt`・`appointmentStatus`・`encounter`）、`requests`（`nutritionRequestId`・`versionId`・`patient`・`requestedBy`（`staffId`・`displayName`）・`finalizedAt`・`contentWithheld`（真偽）・`purpose`・`requestedGuidance`・`cautions`（`contentWithheld` が真なら3つとも `null`。6.8 の6）・`acceptance`（`acceptedBy`・`acceptedAt` か `null`）・`cancelled`（真偽）・`encounter`）。`patient` は `patientId`・`patientNumber`・`name`・`age`。`encounter` はその日の受付（`encounterId`・`status`）か `null`。`record` と `cancellationAcknowledgement` は `nutrition-records.md` 6.8。
  - #752 で足した項目：予約と依頼の行の `patient` に `nameKana`・`birthDate`（`yyyy-MM-dd`）・`sex`・`hasSameKana`・`hasActiveIdentityLink`（名前と値はほかの一覧（`NextVisitGuidesEndpoints.cs`）と同じ。元は `PatientBanner`）、依頼の行に `cancellation`（`cancelledAt`・`cancelledBy`（`staffId`・`displayName`）・`cause`（`mixup`・`other`）。取消していなければ `null`）、応答の先頭に `serverNow`（この読みの DB の時刻。端末の時計を使わずに時点を出すため）。取消の理由（`reason`）は返さない（別の患者のことが書かれうる。14.5）。`cancelled` はそのまま残す。取消した依頼の行は、今日の受付があっても `purpose`・`requestedGuidance`・`cautions` を `null` にする（一覧から中身だけを読んで指導しないため。14.3。中身は依頼を開いて畳みを開くと読める）。閲覧の記録（6.8 の6）は、取消した依頼の患者の分も今までどおり残す。
- `GET /api/nutrition-requests/{nutritionRequestId}?accessReason=`（`record.nutrition.write.view`）：理由の設定の医療機関で今日の受付がなく理由がなければ 403 `access-reason-required`（6.8 の6）。決まりにない `accessReason` の値は、理由が要る場面（設定があり、今日の受付がない）では理由がないのと同じ 403 `access-reason-required`、理由が要らない場面では不正な入力として 400（#752 で明記。画面は決まった選択肢だけを送る）。先頭に `patientId`・`encounterId`。今の確定版の中身・依頼した医師・受け付け・取消。画面は、開いている患者の切り替えの共通の仕組み（#224）を通して開き、応答の `patientId` を開いている患者と照らす（M3-08 の受入条件）。`serverNow` と `cancellation`（一覧と同じ形。理由は返さない）も返す（#752）。
- `POST /api/nutrition-requests/{nutritionRequestId}/accept`：6.9。
- `POST /api/nutrition-requests/{nutritionRequestId}/cancellation-acknowledgements`：`nutrition-records.md` 6.8。応答の 200 に `ackedBy`（`staffId`・`displayName`）を含む（#752。別の職員が先に確かめていても 200 なので、確かめた人を画面が決めつけないため）。

### 7.7 患者の時系列の依頼の行（#752。`IPatientTimelineSource`、項目の種類 `nutrition-request`）

- 読める職員：`record.nutrition.write.view`（医師・看護師・管理栄養士。4.2）。ほかの職種には空を返す。
- 行：`patientId`・`nutritionRequestId`・`versionId`・`versionNumber`・`encounterId`・`recordType`・`profession`（`physician`）・`status`（`finalized`・`cancelled`）・`author`・`clinicalAt`・`finalizedAt`・`finalizedBy`・`orderedOn`・`purpose`・`requestedGuidance`・`cautions`・`cancellation`・`serviceDate`・`acceptedAt`・`department`。
- 日付（#1397。検査の指示の行も同じ）：並び・期間・件数の切り方は受付の診療日で決める（`record-history.md` 3節の「受付で出した指示の日付」）。`serviceDate`・`acceptedAt`・`department` は依頼を出した受付の値、`clinicalAt` は並べ合わせるための受付の時刻、`finalizedAt` は確定の日時。`orderedOn` は `serviceDate` と同じ日。
- 取消した依頼は `IncludeVoided` のときだけ出す。`cancellation` は `cause`・`cancelledAt`・`cancelledBy` だけで、**`reason` を入れない**。検査の指示の行（`LabOrderTimeline.cs`）は `reason` を返すので、そのまま写さない。検査の行を読めるのは医師・看護師だけだが、依頼の行は管理栄養士も読み、理由には取り違えた別の患者のことが書かれうるため（14.5）。職種で返す項目を変えず、医師・看護師にも返さない（医師は 7.5 の `cancelled` で読める）。

## 8. 監査

| 符号 | 対象 | いつ |
| --- | --- | --- |
| `lab_order.draft_created`・`draft_saved`・`finalized`・`draft_discarded`・`cancelled` | 指示・版 | 6.2〜6.4 |
| `lab_set.created`・`lab_set.updated` | セット | 7.1（患者IDなし） |
| `nutrition_request.draft_created`・`draft_saved`・`finalized`・`draft_discarded`・`cancelled`・`accepted` | 依頼・版 | 6.7・6.9 |
| `nutrition_request.worklist_viewed`（#752・#960） | 患者IDなし（一覧の単位） | 7.6 の一覧を読むたびに1件。空の一覧でも残す。403・400 では残さない |
| 既存の `patient.viewed`（今日の受付のない患者は `patient.viewed_without_appointment`） | 患者 | 7.3〜7.6 の読み（`OpenAsync` を通す）。管理栄養士の一覧（7.6）は、中身を入れた行の患者（今日の受付がある患者）ごとに1件 `patient.viewed`、対象 `nutrition_worklist`。中身を除いた行には積まない（6.8 の6） |

- 検査の名前・依頼の文字は監査ログとアプリのログに出さない（ID から辿れる）。照合の 409 は拒否の記録に残す。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別のタブ・別の患者の画面から保存・確定・取消・受け付け | 409 `lab-order-context-mismatch`・`nutrition-request-context-mismatch`。何も書かない |
| 医師以外が指示・依頼を確定 | 403（医師だけの操作。設定で変えられない） |
| 管理栄養士以外が依頼を受け付ける | 403 |
| 医事職員が管理栄養士の一覧・依頼を読む | 403 |
| 下書きを残して記録を確定 | 409 `open-prescription-drafts`（処方の下書きがあるとき）・`open-order-drafts`（ほかの種類だけのとき） |
| 「診察終了」の後の受付に作る | 409 `encounter-examination-finished` |
| 指示・依頼のある受付を取り消す | 409 `encounter-has-records` |
| 保存の間にマスタの版が変わった | 409 `master-release-changed` |
| 使えなくなった検査で確定 | 409 `master-entry-unavailable` |
| 「日付」に指示の日以前の日付 | 400。DB の CHECK も拒む |
| 「次回の受診時」の次の受付を取り消した | 印は次の受付へ移る（3.2。保存した結び付けがないため） |
| `IEncounterOrderStateSource` の登録がない | 起動を止める |
| 二度押し | `requestId` で同じ結果。同じ `requestId` が別の対象（別の依頼・別の患者・別の版、別の指示）に送られたら 409 `request-id-reused`（6.2 の2・6.4 の2・6.7・6.9 の3。取消・受け付けは、前の行の対象・患者・版を比べる） |
| 理由を選ばせる設定の医療機関で、今日の受付のない患者の依頼がある一覧を読む | 一覧は 200 で返り、その行は中身を除いて `contentWithheld`（6.8 の6）。中身は依頼を開く読みで理由を選んで見る（403 `access-reason-required` → 理由つきで送り直す） |
| 過去・未来の日付（`?date=`）で一覧を読む | 中身を出すか・閲覧の記録は今日の受付で決める（6.8 の3・6）。その日に受付があっても今日の受付がなければ中身は除く |
| 取消した依頼を受け付ける | 409 `nutrition-request-not-current` |
| 同じ依頼を2人の管理栄養士が同時に受け付ける | 依頼の受付の行のロックで順に並び、1人だけ。後の人は 409 `nutrition-request-already-accepted`（受け付けた人を返す）。主キーは最後の守り（6.9 の7） |
| 医師の取消と管理栄養士の受け付けが同時に届く | 同じ受付の行のロックで順に並ぶ。取消が先なら受け付けは 409 `nutrition-request-not-current`、受け付けが先なら取消は通り、一覧に「取消」の印で出る（6.8 の2） |
| 受け付けの二度押しが同時に届く | 2つ目はロックを待ち、ロックの下で `requestId` を先に確かめて 200 で同じ結果（6.9 の3） |
| 検査マスタを読み込んでいない医療機関 | 検索は空、保存は 409 `master-not-loaded` |

## 10. 医療機器プログラムの見通し

検査の指示は、医師が選んだ検査と日付を記録し、決まった規則（日付・前回の受診日）で当たる受付に印を出すだけで、[R-SaMD] の記録・表示の範囲（非該当）。検査の推奨・漏れの判定は作らない（漏れの抽出は M5-08 で事務的な条件として別に決める）。栄養指導の依頼は医師の自由記述の受け渡しで、目標・方針を作らない（F-30 の非該当側。4.4）。

## 11. どう確かめるか

### 11.1 自動の試験（名前に `LO-xx`（検査）・`NR-xx`（依頼）と受入条件を入れる）

DB（実DB、`tests/Zero.Api.Tests/Orders/`）：

- LO-1：別の患者の中身を指す下書き・版、揃っていない中身を指す版、`scheduled_on` が指示の日以前の中身、`timing = date` で日付なし、同じ検査の二度入れが、実行用の接続で拒まれる。複合の外部キーの列を1つずつ NULL にした INSERT が拒まれる（処方メモ 11.1 と同じ形）。
- LO-2：版・中身・行・取消に実行用の接続で UPDATE・DELETE が拒まれる。指されている中身への行の INSERT が封のトリガーで拒まれる。検査マスタの行は所有者でも UPDATE・DELETE・TRUNCATE が拒まれる。同じ版で中身を変えた検査マスタの読み込みが止まる。
- NR-1：別の患者の版を指す受け付け、目的が空の版が拒まれる。受け付けの二度目の INSERT が主キーで拒まれる。
- 医療機関の分離（既存の共通の形に表を足す）。

API：

- LO-3（H2、REQ-410 の6）：本文の患者・受付が違う保存・確定・破棄・取消が 409 で何も書かれない。
- LO-4（REQ-410 の3）：看護師・管理栄養士・医事職員・管理者の確定が 403。二度送りで版が1つ。
- LO-10（6.4 の2・4・8、REQ-410 の3）：医師が P1 の指示 A を `requestId = R` で取消した後、同じ医師が P2 の指示 B（次回の受診時）に同じ R で取消を送ると 409 `request-id-reused` で、B に取消の行が増えず、B は P2 の次の受付で `labDueCount = 1`・`lab-orders/due` に残り、応答に A・P1 の取消の中身が入らない。同じ指示 A に同じ R で `expectedVersionId` だけを変えて送っても 409 `request-id-reused`。同じ指示 A に同じ R・同じ本文で送り直すと 200 で同じ結果、取消の行は1つ（取消の二度押しを同時に送っても同じ）。指示 A に別の R で取消を送ると 409 `already-cancelled`。作成でも、P1 の受付で R で作った後、同じ医師が P2 の受付に同じ R で作成を送ると 409 `request-id-reused` で P2 に指示が増えない。
- LO-5（H1）：検査の指示の下書きがあると記録の確定が 409 `open-order-drafts`、処方の下書きと両方あれば `open-prescription-drafts`。確定・破棄の後は `examination_finished`。「診察終了」の後の作成が 409。指示のある受付の取消が 409。
- LO-6（REQ-410 の5、3.2 の表）：P1 の D-28 の受付で「次回の受診時」の指示を確定し、D-14 に P1 の受付を作って取り消し、D0 に受付を作ると、D0 の受付一覧の行と `GET /api/encounters/{id}` に `labDueCount = 1`、D-14 の取消した受付と、同じ日の P1' の受付は0。D0 の後の受付は0。指示を出した D-28 の受付と**同じ日**の、P1 の2つ目の受付は0（3.2 の「同じ日の2つ目の受付は次回にしない」。前回の受診日の比べを「以前」にした・自分の受付を除く条件を外した取り違えを捕まえる）。「当日」「日付」も同じ形で。取消した指示は0。下書きは0。同じ場面で、`GET /api/lab-orders/due`（7.4）を D0 の受付で読むと当たる検査（HbA1c・空腹時血糖）が `items` に出て、件数が `labDueCount` と合う。取消した D-14 の受付・P1' の受付・D-28 と同じ日の2つ目の受付では `items` が空（7.4 は `GetPreviousServiceDateAsync` を使う別の読みなので、受付一覧と同じ規則になっていることを中身でも確かめる）。間の受診の場面（D-28 の指示の後、取消していない D-14 の受付があり、D0 にも受付がある）では、印が D-14 に出て D0 に出ないことを、今の規則（3.2 の案 A）の振る舞いとして確かめる（15節の2で規則を変えたとき、この試験が変わることで気づくため）。
- LO-7：`lab-orders/due` が医師・看護師で読め、医事職員・管理栄養士で 403。受付一覧（医事職員）には数だけが出て検査の名前が出ない。
- LO-8：セットの作成・保存が管理者だけ。マスタにない符号のセットの保存が 400。マスタの版を上げて使えなくなった符号が `availability` の印つきで返る。
- LO-9：確定した指示が時系列に出て、取消は `IncludeVoided` のときだけ印つきで出る。医事職員・管理栄養士には出ない。
- NR-2（REQ-412 の1）：依頼の作成・確定が医師だけ。依頼した医師・日時が版に残る。
- NR-3（REQ-412 の2、REQ-107 の1・2）：一覧に、その日の栄養指導の予約と、受け付けていない依頼（前の日のものを含む）が並び、患者番号・氏名・年齢・依頼した医師・中身・受付の状態が出る。受け付けると受け付けた職員・日時が残り、次の日の一覧から外れる。医事職員は 403。一覧を読むと、今日の受付がある患者の行に中身が入り、その患者ごとに閲覧の記録（`patient.viewed`、対象 `nutrition_worklist`、患者ID）が1件ずつ残る。今日の受付がない患者の行は `contentWithheld = true` で3つの欄が `null`、閲覧の記録は残らない。予約だけの患者にも残らない（6.8 の6）。
- NR-7（REQ-702 の2、6.8 の3・6）：理由を選ばせる設定の医療機関で、今日の受付のある患者 P1 と、今日の受付のない患者 P2（前の日の依頼）の依頼があるとき、理由なしの一覧が 200 で、P1 の行は中身つき、P2 の行は中身なしで出る（一覧が 403 にならない）。P2 の依頼を開く読みは理由なしで 403 `access-reason-required` と拒否の記録、理由つきで 200 と `patient.viewed_without_appointment`（理由つき）。`?date=` を前の日（P2 の受付があった日）にしても、P2 の行は中身なしで `patient.viewed` は残らない。未来の日付（P2 の予約の日）でも同じ。
- NR-6（6.9、REQ-412 の2）：同じ依頼に、医師の取消と管理栄養士の受け付けを同時に送る（試験の中で片方のトランザクションに受付の行のロックを持たせて止め、もう片方を送ってから放す。ミリ秒の待ちで判定しない）。結果は「取消だけ（受け付けは 409 `nutrition-request-not-current`）」か「受け付けの後に取消（一覧で「取消」の印つき）」のどちらかで、取消の行があり受け付けの行もあるのに一覧に出ない状態にならない。受け付けの二度押し（同じ `requestId`）を同時に送ると、どちらも 200 で受け付けの行は1つ。P1 の依頼 A を `requestId = R` で受け付けた後、同じ職員が P2 の依頼 B に同じ R で受け付けを送ると 409 `request-id-reused` で、B に受け付けの行が増えず、応答に A・P1 の受け付けの中身が入らない。同じ依頼 A に同じ R で `expectedVersionId` だけを変えて送っても 409 `request-id-reused`。2人の管理栄養士が同時に送ると1人だけが通り、もう1人は 409 `nutrition-request-already-accepted`。
- NR-8（6.7・6.4 の2、REQ-412 の1）：医師が P1 の依頼 A を `requestId = R` で取消した後、同じ医師が P2 の依頼 B に同じ R で取消を送ると 409 `request-id-reused` で、B に取消の行が増えず、B は管理栄養士の一覧（6.8）に受け付けていない依頼として残り、応答に A・P1 の取消の中身が入らない。同じ依頼 A に同じ R で `expectedVersionId` だけを変えて送っても 409 `request-id-reused`。同じ依頼 A に同じ R・同じ本文で送り直すと 200 で同じ結果、取消の行は1つ。
- NR-4（共通の【患者の照合】）：受け付けの本文の患者が違うと 409 で何も書かれない。依頼を開く読みの先頭に `patientId`。
- NR-5（REQ-412 の4）：依頼の作成の応答と下書きの読みで、3つの文字の欄が空のまま返る（サーバーが何も入れない）。
- NR-9（#752、7.5 の `earlierOpen`）：P1 の別の受付で確定した依頼が、確定の新しい順に、`encounterId`・`serviceDate`・`versionId`・`acceptance`・`records` つきで出る。次のものは出ない：パスの受付の依頼（`finalized` に出る）、同じ医療機関の P1'（同じ読み）の依頼、別の医療機関の依頼、下書きだけの依頼、取消した依頼、確定した記録のある依頼。記録が下書きだけの依頼と、記録を取消した依頼は出る。依頼を51件と、それより新しい記録の済んだ依頼を1件置くと、50件と `earlierOpenTruncated = true` になる（記録の済んだ依頼は50件に数えない）。応答の `encounterId`・`versionId` で取消が通る。書き込みの 409 の本文に `earlierOpen` がない。
- NR-10（#752、7.7）：医師の理由つきの取消のある依頼を、管理栄養士・看護師・医師が `includeVoided` で時系列に読むと、`cancellation` に `cause`・`cancelledAt`・`cancelledBy` があり、`reason` という項目も理由の文字も応答のどこにもない。管理栄養士の一覧と依頼を開く読みでも同じ。`includeVoided` なしでは行が出ない。医事職員には出ない。
- NR-11（#752、7.6）：管理栄養士 A が引き受けて取消された依頼を B が確かめた後、A が別の `requestId` で確かめると、200 で `ackedBy` が B・`ackedAt` が B の時刻、確かめの行は1つのまま。同じ `requestId` の送り直しでも `ackedBy` が返る。
- NR-12（#752、6.7 の「空」の判定）：ノーブレークスペースだけ・ゼロ幅の空白だけの目的の確定が 400 `nutrition-request-incomplete`、同じ文字だけの理由の取消が `errors.reason` の 400。下書きの保存では `complete` が偽。一方、前から DB にある、ノーブレークスペースだけの目的の版と理由の取消（試験では DB に直に入れる）を含む医療機関を書き出し、空の環境に取り込むと、拒まれずに元のまま戻る。
- NR-13（#752、7.6）：一覧の `patient` の足した項目が、その患者の `PatientBanner` の値と同じ。2月29日生まれの患者の年齢が、平年の 2/28・3/1 の一覧と帯で同じ。`cancellation` は取消した行だけにある。
- 順番を変える試験（`design-and-verification.md` 3.5）：処方メモ 11.1 の試験の操作の列に、検査の指示・依頼の作成・保存・確定・破棄・取消と、相手の受付の ID で送る操作を足し、「P1' に行が増えない」「下書きのある受付が `examination_finished` でない」を確かめる。
- わざと壊す確かめ：6.1 の照合を外す、`IEncounterOpenOrderDrafts` で検査を返さない、3.2 の前回の受診日の比べ方を「以前」にする、受け付けの外部キーから `patient_id` を外す、6.9 の受付の行のロックを外す、一覧の閲覧の記録を外す、一覧の中身を出す判定を `?date=` の日の受付にする、6.9 の3の依頼・患者・版の比較を外す、6.4 の2の指示・患者・版の比較を外す（検査の指示の取消と依頼の取消のそれぞれで。LO-10・NR-8 が落ちる）、の9つで試験が落ちることを実装の PR に書く。#752 の実装の PR では、`earlierOpen` の患者の条件を外す（NR-9 が落ちる）、時系列の `cancellation` に `reason` を足す（NR-10 が落ちる）、の2つを足す。

画面の試験は 14節で ux-designer が並べる。そこに、理由を選ばせる設定の医療機関で、今日の受付のない患者の依頼がある一覧が開け（中身を除いた行が出る）、その行から依頼を開くと理由を選ぶ段が出て、選ぶと中身が出ることを必ず入れる（6.8 の6。理由の設定で受け箱が止まらないことを画面で確かめる）。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空のマスタを種まきしたアプリで、CASE-01 の場面6・7（次回の受診時に HbA1c・空腹時血糖、栄養指導の依頼）を API と画面で通し、R7 の合否を `case-measurements.md` に書く。翌月の受付を作り、受付一覧・看護師の画面に「本日の検査あり」が出ることを見る。
- 場面8：管理栄養士で一覧を開き、依頼が予約と並んで出て、受け付けられることを見る（R8 の依頼の部分。記録は M3-09）。
- curl で、別の患者の ID での保存・確定・受け付け、医師以外の確定、医事職員の一覧の読みを送り、応答と DB の行を見る。ログに検査の名前・依頼の文字が出ていないことを見る。
- 空の DB と架空のデータの入った DB に移行を当てる。患者500人・受付3000件で受付一覧の応答の時間を、印の照会の前後で比べる。

## 12. 作り直しなしに足せること・チケットの順

| 後のもの | 受け方 |
| --- | --- |
| 検査結果（M3-04） | 結果は `lab_order_id` と `patient_id` で指示を指す（`UNIQUE (tenant_id, id, patient_id)` を参照先に）。`progress` の `ResultAvailable` を結果の事実から決める（4.3） |
| 検体の採取・提出（REQ-411） | 追記だけの出来事の表を足し、`progress` に値を足す（4.3）。ラベルは `lab_test.specimen` と指示の ID を使う。→ #1629 で決めた：事実ごとの表に分け、ラベルには指示の ID でなく短い依頼番号を刷る。提出は後に回す（`specimen-collection.md`、ADR-0068） |
| 検査の指示の訂正 | 処方メモ 15.5 の形（下書きの試みの番号、生きている下書きの一意、勧告ロックとトリガー）を足し、`CHECK (version_number = 1)` を外す。結果との関係は M3-04 の設計に従う |
| 栄養指導の記録（M3-09） | 記録が依頼を `(nutrition_request_id, patient_id)` で指す（記録の患者と依頼の患者の照合）。一覧に「記録あり」を Orders → Records の読みで足す。（#538 で決めた：記録の行に依頼の ID と依頼した医師の写しを持ち、Records が定め Orders が実装する口で、2つの受付の行のロックの下で患者・状態を照らす。スキーマをまたぐ外部キーは張らない。`nutrition-records.md` 3.2・6.1、ADR-0053） |
| 会計連携（M3-14） | `lab_test` に請求用のコードを足し、確定した指示を Orders の公開の読みで BillingLink に渡す。→ #543 で決めた：送るのは検査の日が「当日」の指示だけ。「次回の受診時」「日付」は送らない（REQ-411 の採取の記録で足す）。栄養指導の依頼は送らず、記録を送る（`billing-medical-data.md` 12節、ADR-0058） |
| 次回の目安（M3-10） | 「次回の検査あり」は `IEncounterOrderStateSource` の値を使う |
| 漏れの抽出（M5-08） | 「次回の受診時」の指示で、当たる受付があり結果がないもの、を事務的な条件として FHIR の ServiceRequest の読みで出す |
| 代行入力（REQ-307） | 版に指示した医師の列を足す（処方と同じ） |
| FHIR | 検査の指示は ServiceRequest、依頼は ServiceRequest（category で区別）に境界で変換する |

作る順（チケットごと。1つの PR でも分けてもよい）：

- #532：LO-a マスタ（`kind = 'lab'`）・目録・種まき → LO-b 指示の表・作成・保存・確定・破棄・取消・一覧 → LO-c 記録の確定・受付の取消の口 → LO-d `IEncounterOrderStateSource`・受付一覧と受付の読みの `labDueCount`・`lab-orders/due` → LO-e セット → LO-f 時系列・書き出し → 画面
- #537（#540 と #532 の後）：NR-a 依頼の表・作成・保存・確定・破棄・取消 → NR-b 一覧・依頼を開く・受け付け（`IAppointmentSchedule`）→ NR-c 時系列・書き出し → 画面

## 13. 書き出し・取り込み（`tenant-export.md` に実装の PR で足す）

- 範囲に入れる：検査の指示の全部の表（指示・中身・行・下書き・版・取消）、検査のセット、依頼の全部の表（依頼・下書き・版・取消・受け付け）。書き出しの形の版を1つ上げる。
- 検査マスタは書き出さず、版の参照（`orders.master_reference` に `kind = 'lab'`）と行ごとの出典・版の文字だけを書く（ADR-0039）。取り込み先の目録に同じ版がなければ取り込みを止める。
- セットの項目は符号だけなので、取り込み先の版に符号がなくても取り込める（読むときに `availability` の印が付く）。
- #532 の実装では、検査の指示とセットの8表を範囲の外（目録の `scope.excluded` の `orders_lab`）に置いた。範囲に入れるのは #733（M3-25。#728 で見つけた食い違いから作った）で、設計は `tenant-export.md` 20節（形の版を上げる、検査マスタは版の参照だけ、取り込みの確かめ、#534 との順序）。
- 栄養指導の依頼の表は #537 の実装の PR で範囲に入れる（`tenant-export.md` 20.2 の A：#733 の後に検査・依頼の表を作る PR は、同じ PR で書き出しに足し、形の版を上げる）。#537（PR #743）が範囲の外のまま #733 より先に入ったので、#733 で検査と同じ形の版16に入れた（`tenant-export.md` 20.11）。

## 14. 画面と操作の流れ

（画面設計担当 `ux-designer` が足す。診察画面の「検査」「栄養指導の依頼」の面、セットからの選び方、検査の日と外注・院内の選び方（既定を置かない。4.4）、受付一覧と看護師の画面の「本日の検査あり」、管理栄養士の一覧と依頼を開く流れ（開いている患者の切り替えの共通の仕組み）、管理者のセットの画面。）

- 検査の指示（#532）の分は `docs/specs/lab-orders-ui.md` に書いた（診察画面の「検査」の面、セットからの選び方、検査の日と外注・院内（既定なし）、確定・破棄・取消の確かめ、受付一覧の「本日の検査あり」、看護師の予診の画面の「本日の検査」の段、時系列の行、管理者のセットの画面）。下の3項目のうち2つ目・3つ目はそこで受けた（同メモ 4.3・9節）。栄養指導の依頼と管理栄養士の一覧（#537）の画面は、#752 の設計で足した（14.1〜14.14）。

画面の節に必ず入れること（臨床安全の確認、PR #573。API はこれらを区別できる形にしてある）：

- 一覧の中身を除いた行（6.8 の6。`contentWithheld = true` で3つの欄が `null`）を「記載なし」と出さない。開いて見る必要があることを出し、空の文字（医師が書かなかった欄。5.5 の「記載なし」）と見分けられるようにする。画面の試験に入れる。
- セットを展開したとき、`availability` の印で足さなかった検査を、名前つきで医師に見せる（黙って抜かない。3.4・7.1）。画面の試験に入れる。
- 「本日の検査あり」の印から看護師の画面（7.4）で中身を見るとき、指示の日と指示した医師が分かるようにする（3.2 の間の受診の場面で、別の用件の受診だと気づく手がかり）。

ここから下（14.1〜14.14）は、栄養指導の依頼と管理栄養士の一覧の画面（#752。M3-08b）の設計。

### 14.1 どこに当たるか・何を作るか

| 画面・面 | 使う人・場面 | 体験の設計のどこか | 見本 |
| --- | --- | --- | --- |
| 診察画面の指示の面のタブ「依頼」 | 医師。診察中（患者の前）に、CASE-01 の場面6で1件出す | F-医師-4、5.2 の「X.指示「依頼」」 | `nr-exam.html`、`nr-confirm.html`、`nr-cancel.html`、`nr-states.html` の A・B |
| 栄養指導の一覧（NW1。新しい画面。一覧の型） | 管理栄養士。朝と、指導の合間に開く。1日に数回〜十数回【推測】 | F-栄養-1、3.2 の表 | `nr-list.html`、`nr-states.html` の C・E |
| 栄養指導の依頼（NQ1。新しい画面。詳細の型。開いている患者の組） | 管理栄養士。指導の直前に依頼を読み、引き受ける | F-栄養-1・2 | `nr-detail.html`、`nr-void.html`、`nr-ack.html`、`nr-states.html` の D |

見本は `design/mocks/` にある（共通の CSS は `nr.css`）。架空のデータだけで書き、1366×768 と 1920×1080 で撮って見た。

端末は管理栄養士・医師とも 1366×768 のノートPCを主に想定する【推測：P-03】。栄養指導の記録（M3-09 の N）は、NQ1 の下に足す（`nutrition-records.md` 15節）。

### 14.2 言葉

| 画面の言葉 | 意味 | 使わない言葉 |
| --- | --- | --- |
| 引き受け待ち／引き受け済み／［依頼を引き受ける］ | 6.9 の受け付け（`accept`）の前・後・操作 | 受け付け待ち、受付済み |
| 記録なし／記録中／記録あり（N件） | 依頼に結び付く栄養指導の記録の状態（`record.state` の `none`・`drafting`・`finalized`） | 未完了、完了 |
| 取消（確かめ待ち）／取消（確かめ済み） | 引き受けた後に取消された依頼を、管理栄養士が確かめたと記録する前・後 | 未読、既読 |

要求（REQ-107・REQ-412）と API の言葉は「受け付け」だが、画面では「引き受け」と書く。一覧の同じ行に受付の状態「受付済み」が並び、「受け付け済み」と1文字違いになって、患者が来院したのか依頼を引き受けたのかを読み違えるため（UW-1-3、UI-4-2）。要求の意味は変えない。

### 14.3 栄養指導の一覧（NW1）

**置き場**：左の行き先の列に「栄養指導の一覧」を、`record.nutrition.write` を持つ職種（管理栄養士）にだけ出し、予約一覧の上に置く。医師・看護師は API では読めるが（3.3）出さない。一覧を読むだけで患者ごとに閲覧の記録が残り（6.8 の6）、使う場面もないため。

**ログインの直後**：管理栄養士の最初の画面を、予約一覧からこの一覧に変える。予約のない患者の依頼はこの一覧にしか出ず、気づかなければ指導が漏れる（HZ-512）。根拠の種類：一般の原則（見落とすと困るものを、探さなくても最初に見える所に置く。この一覧は本日の予約も含むので、今までの入口の役目を失わない）。`Workspace.issue819.landing.test.tsx` の期待値が変わるので、実装のPRで理由を書く。

**配置**（上から）

1. 見出しの行：「栄養指導の一覧」、今日の日付（曜日つき）、「引き受け待ち N件・記録がまだ N件・取消の確かめ待ち N件・予約 N件」、「10:25 時点の内容」、［一覧を読み直す］。件数は絞り込みによらず全体の数。
   - 引き受け待ち＝取消でなく `acceptance` がない。記録がまだ＝取消でなく引き受け済みで `record.state` が `none` か `drafting`。取消の確かめ待ち＝`cancelled` で `cancellationAcknowledgement` がない。
2. 絞り込み：［すべて］［依頼（N件）］［予約（N件）］。横に「依頼は、日を限らずに出ます。予約は本日の分です。」
3. 表：「依頼」の組、続けて「本日の栄養指導の予約」の組。予約と依頼は同じ患者でも1行にまとめない（6.8 の5）。
4. 選んだ行の帯（下に留める）：種類・患者ID・氏名（カナ）・生年月日（満年齢）・性別・依頼の日時と医師。依頼の行は［患者を開いて依頼を見る］、予約の行は［患者を開く］。

**並び**：取消（確かめ待ち）→ 引き受け待ち → 引き受け済み（記録がまだ）→ 記録あり → 取消（確かめ済み）。同じ組の中は、本日の受付がある患者を先に、次に依頼の確定の古い順。予約は時刻の順。並びは事務的な事実だけで決め、依頼の中身や検査値では並べない（ADR-0007）。根拠の種類：一般の原則（間違うと害の大きいもの（取り消された依頼での指導）と、今いる患者を先に見せる）。

**列**（左から）

| 列 | 出すもの | 使う項目 |
| --- | --- | --- |
| 種類 | 「依頼」、または「予約 10:40」。選んだ行は「選択中」 | `startsAt` |
| 患者ID | 患者番号 | `patient.patientNumber` |
| 氏名（カナ） | 氏名、カナ、「同じ読みの患者あり」「同一人物の疑い」の印（共通の `RowIdentityMarks`。ほかの一覧と同じ2つ） | `patient.name`、足す項目（14.10 の1） |
| 生年月日 | `YYYY/MM/DD`（満○歳） | 足す項目、`patient.age` |
| 性別 | 男・女など | 足す項目 |
| 受付の状態 | 受付の状態の札。なければ「本日の受付なし」 | `encounter` |
| 依頼の状態 | 14.7 の札。2段目に、引き受けた人・日時か、最後の確定の日時 | `acceptance`・`record`・`cancelled`・`cancellationAcknowledgement` |
| 依頼した医師 | 氏名と確定の日時。取消した依頼も同じ | `requestedBy`・`finalizedAt` |
| 依頼の内容 | 「目的：」「指導：」「注意：」を1行ずつ。長ければ1行で切り「…」 | `purpose`・`requestedGuidance`・`cautions`・`contentWithheld`。取消した依頼は `cancellation.cancelledAt` |

依頼の内容の見分け（取り違えると医師の注意点を見ずに指導する）：

| 場合 | 出す文 |
| --- | --- |
| `contentWithheld = true` | 「内容は、依頼を開いて見てください（本日の受付がないため、ここには出しません）」 |
| 医師が書かなかった欄（空、または見える文字がない） | 「記載なし」（淡い文字） |
| 書いてあるが1行に収まらない | 行末に「…」。全文は開いて読む |
| 取消した依頼 | 内容を出さず「12/11 16:20 に取消。この依頼で指導しないでください」 |

- 予約の行の「依頼の状態」の列には、同じ患者（`patientId`）の依頼を、有効な依頼と取消した依頼に分けて出す。取消した依頼しかない患者に「依頼 1件」と出すと、有効な依頼があると読み、覚えていた中身（別の患者のための目的・注意点）で指導するため（HZ-516）。

  | 依頼の状態（14.7） | 1段目「この一覧に依頼 N件」の N | 2段目「取消した依頼 K件」の K |
  | --- | --- | --- |
  | 引き受け待ち、引き受け済み（記録なし）、引き受け済み（記録中）、不明な状態 | 数える | ― |
  | 記録あり | 数え、「（うち記録あり M件）」を添える（済んだ依頼だけの患者を、まだ指導していないと読まない） | ― |
  | 取消（確かめ待ち）、取消（確かめ済み） | 数えない | 数える。0件なら段を出さない |

  - N が0なら1段目は「この一覧に依頼なし」。「依頼なし」とだけ書かない（引き受けて記録も済んだ依頼は一覧に出ないので、依頼が一度もなかったとは言えないため）。取消した依頼だけの患者は「この一覧に依頼なし」と「取消した依頼 1件」の2段になる。
  - 2段目は注意の見た目（2px の破線、茶の文字）。確かめ済みだけでも同じ形で出す。
  - 数は一覧の応答の全体から数え、絞り込みで変えない（［予約］で絞って取消の行が見えないときにも、この2段で分かる）。
  - 絞り込みのボタン「依頼（N件）」と、表の組の見出し「依頼（N件）」は、取消を含む**行の数**。予約の行の N とは数え方が違う。
- **一覧に引き受ける操作・取消を確かめる操作を置かない。**患者を開き、中身を見た画面（NQ1）からだけ行う（UI-5-9 と同じ考え方。受入条件の「患者の照合が画面でも働く」）。
- 選んだ行は依頼ID・予約IDで持つ。読み直しで行の順が変わっても選びは同じ依頼に付いたままにし、その行が消えたら選びを外して「選んでいた行は、一覧からなくなりました」と知らせる。行の番号で持たない（HZ-010）。
- キーボードは予約一覧と同じ：↑↓で行を選び、Enter で帯の操作。
- 1366 の幅で足りないときは、一覧の区画の中を横に送る（UW-6-6）。文字は小さくしない。

**読み直し**：画面を開いたとき、ほかの画面から戻ったとき、［一覧を読み直す］を押したとき、隠れていたブラウザのタブがまた見えるようになったとき（`visibilitychange`。職員がタブを切り替えた操作なので、無操作の時刻が進んでも離席中のロックを妨げない）。ロック中は読まない。

- 一定の時間ごとの自動の読み直しは置かない。この口は読むたびに患者ごとの閲覧の記録を残し、無操作の時刻も進めるので、離席中も自動ロックが働かなくなる（NFR-012）。代わりに時点を出す。
- 無操作の時刻を進めない別の口（患者の情報を返さず、件数だけを返す）で「一覧が変わりました」と知らせる案は、今回は採らない。新しい口と監査の扱いを決める必要があり、今は時点の表示と上の読み直しで補えると考えるため【推測：一覧と患者の画面を行き来する間に読み直しが起きる】。作るときは `/nutrition-worklist` に無操作の時刻を進めない印を付けず、別の口にする（ADR-0032 の決定4）。
- 残る危険：タブを見える状態で開いたまま席に戻ると、その間に出た依頼・取消が一覧に出ない。本日の受付がある患者の行は目的・注意点まで一覧で読めるので、NQ1 を開かずに、取消された依頼の中身で指導を始めうる（14.14）。もう1つ、タブがまた見えたときの読み直しは無操作の時刻を進めるので、職員が操作しないままタブが見えたり隠れたりすると（別の窓に覆われて戻るなど）、自動ロックまでの時間が延びうる（前の読みから15秒の下限は、読む回数を減らすだけで、これは止めない）。引き受けと記録の結び付けは、取消した依頼ではサーバーが止める。#752 の実装で、取消した依頼の行の中身は一覧の応答から除いた（7.6）ので、読み直した後の一覧では、取消した依頼の中身は読めない。

**日付**：切り替えを置かず、常に今日で読む（`date` を送らない）。別の日の予約は予約一覧で見る。依頼は日を限らず出る。

### 14.4 一覧から依頼を開く（患者の照合）

1. ［患者を開いて依頼を見る］は、開いている患者の切り替えの共通の仕組み（#224）を通す。保存していない入力があれば UI-3-8 の確かめ、理由の設定があり本日の受付がなければ理由の選択（`patients.md` 5.4節）が出る。
2. 患者を開けたときだけ、`GET /api/nutrition-requests/{id}` を読む。1で選んだ理由があれば `accessReason` にそのまま渡し、理由を2度選ばせない。
3. 応答の `patientId` を開いている患者と、`nutritionRequestId` を開いた依頼と照らす。どちらかが違えば中身を出さず「この依頼は、開いている患者のものではないため表示していません。栄養指導の一覧に戻り、開き直してください。」（依頼だけが違うときは「開いた依頼と違う依頼が届いたため、表示していません。…」）と出す。
4. **「開いた回」の印は、患者ごとでなく、依頼を開くたびに新しくする**（同じ患者の別の依頼でも、同じ依頼の開き直しでも）。読み・引き受け・取消の確かめの要求は、頼んだときの回を持ち、応答が届いたときに今の回と違えば、成功でも失敗でも捨てる。画面の中身・札・ボタン・知らせ・フォーカスのどれも変えない。
   - 防ぐ誤り：P1 の引き受けの応答が、P2 の依頼を開いた後に届き、P2 に「依頼を引き受けました」と出る。P2 の依頼は誰も引き受けておらず、指導が漏れる（HZ-007・HZ-510）。同じ患者の依頼 A の中身が、B を開いた画面に出る（`patientId` は合うので3の患者の照合だけでは止まらない）。
   - 捨てた書き込みの結果は、一覧に戻ったときの読み直しで、その依頼の行の札に出る（14.3 の「読み直し」）。
5. 同じ回の中では、引き受け・取消の確かめを送った後に、それより前に頼んだ読みの応答が届いても使わない（引き受けた後の札が「引き受け待ち」に戻らない）。
6. 患者を替える・閉じると、依頼の画面も閉じ、開いていた依頼IDを捨てる。一覧に戻ったときも、開いた回を終える。

左の列の「開いている患者」の組の「栄養指導の依頼」は、その患者で依頼を開いた後だけ出す（患者の依頼を並べる口が管理栄養士にはまだなく、押しても中身を決められないため。M3-09 で N の入口に置き換える）。検査結果の「開けたときだけ報告IDを当て、開くたびに番号 `n` を増やして画面を作り直す」形（`Workspace.tsx` の `labResultsOpen`）をそのまま使う。4の「開いた回」はこの `n` に当たる。

### 14.5 栄養指導の依頼（NQ1）

- 見出しの行：「栄養指導の依頼　対象：患者ID ○○ 氏名」（UI-3-7）、時点、［読み直す］、［栄養指導の一覧に戻る］。
- 依頼の箱：状態の札、依頼した医師、確定の日時、引き受けた管理栄養士と日時（なければ「まだいません」）、依頼の目的・指導してほしいこと・注意点の全文（改行を保つ）。書かれていない欄は「記載なし」。
- 操作の行（下に留める）：［依頼を引き受ける］。左に「引き受けは取り消せません。引き受けた後も、記録するまで一覧に残ります。」

**引き受ける**：確かめの窓を出さず、1回で送る。

- 理由：対象の患者（帯2と見出し）と依頼の全文が、押すボタンと同じ画面に見えており、窓は同じ内容の繰り返しになる（UI-5-8）。誤って引き受けても、依頼は記録が確定するまで一覧に残り、別の管理栄養士も記録できる（`nutrition-records.md` 3.2 の5）。
- 取り消せない操作なので、次の3つで補う：開いた直後のフォーカスは見出しに置く（前の画面の Enter の続きで押さない。UI-5-4）、操作の行に取り消せないことを書く、送信中は押せなくする（UI-5-6）。
- 根拠の種類：一般の原則（確かめの重さを、誤ったときの害に見合わせる）。**臨床安全の確かめで特に見てほしい点。**
- 送る値：`patientId` は開いている患者、`expectedVersionId` は表示した応答の `versionId`。

| 結果 | 出すもの |
| --- | --- |
| 成功 | 完了「依頼を引き受けました（10:32）。」札を「引き受け済み（記録なし）」に変え、引き受けた人と日時を出す。ボタンは消し、フォーカスは完了の知らせへ（UI-7-6） |
| 409 `…-already-accepted`（別の職員） | 注意「別の職員（○○）が先に引き受けました（10:31）。」読み直して出す |
| 同（自分） | お知らせ「この依頼は、あなたが先に引き受けています（10:31）。」 |
| 409 `…-not-current` | 注意「この依頼は、表示した後に変わりました。最新の内容を確かめてください。」読み直し、取消なら下の「取消した依頼」の形にする（札は14.7） |
| 409 `…-context-mismatch` | エラー。中身を消し、14.4 の3の文 |
| 開いた回が違う（別の依頼・別の患者を開いた後に届いた） | 何も出さず、何も変えない（14.4 の4） |
| 通信の失敗 | エラー「引き受けたか確かめられませんでした。［読み直す］を押して、状態を見てください。」 |

**取消した依頼**：

- 画面の先頭に注意「この依頼は取り消されています。この依頼の内容で指導しないでください。」取消した医師・日時・区分（取り違え／その他）を出す。内容は畳み、［取り消された内容を見る］で開く。医師の書いた取消の理由は出さない（別の患者のことが書かれうるため）。理由を知るには医師に聞く。
- ［依頼を引き受ける］は出さない。
- 引き受ける前に取消された依頼（開いている間に取消され、409 の後に読み直したとき）は、札を「取消」だけにし、［取消を確かめたと記録する］も出さない（確かめる人がいないので、「確かめ待ち」と出すとできない操作を待つ表示になる）。
- 引き受けた後に取消された依頼（確かめ待ち）には［取消を確かめたと記録する］を出す。押すと確かめの窓（`nr-ack.html`）を出す。記録すると一覧に出なくなり（前の日までに引き受けた依頼はその場で消え、今日引き受けた依頼は今日のあいだだけ「取消（確かめ済み）」で残る。`nutrition-records.md` 6.8 の (c)・(d)）、元に戻せないため（lessons「画面」の PR #835 の教訓）。窓には患者、依頼した医師と日時、引き受けた人、取消の医師・日時・区分を出す。
- 引き受けたのが別の職員なら、窓に注意「この依頼を引き受けたのは、別の職員（○○）です。その職員の一覧からも出なくなります。取消をその職員に伝えてから記録してください。」を足す（HZ-516）。
- 200 が返ったら、札を「取消（確かめ済み）」に変え、応答の `ackedBy`・`ackedAt`（7.6 で足す）を、確かめた人と日時として出す。画面が今の職員の名前を当てない：別の管理栄養士が先に確かめていても 200 が返るため。ボタンは消し、フォーカスは知らせへ（UI-7-6）。
  - `ackedBy` が今の職員：完了「取消を確かめたと記録しました（10:28）。」
  - `ackedBy` が別の職員：お知らせ「この取消は、別の職員（○○）が先に確かめたと記録しています（10:20）。」（UI-6-7）
- 開いた回が違うときは、引き受けと同じく何も変えない（14.4 の4）。
- 通信の失敗は「記録できたか確かめられませんでした。［読み直す］を押して、状態を見てください。」、409 `…-context-mismatch` は引き受けと同じ扱い。
- 確かめ済みの行には、確かめた人と日時も出す（`nutrition-records.md` 15節の「画面の節で決めること」の2つ目への答え：出す。別の職員が確かめたと分かるため）。

### 14.6 医師の面（診察画面の指示の面の「依頼」）

**置き場**：タブは 処方 → 検査 → 病名 → 依頼 → 次回の目安。名前は「依頼（下書き N・確定 N）」。1366 の幅ではタブが2段になるが、次回の目安で既に2段なので増えない。1920 では3段になる。

**入力**：3つの欄「依頼の目的（必須）」「指導してほしいこと」「注意点」。

- 開いた直後は空。候補・例文・前の依頼からの写しを出さない（REQ-412 の4、HZ-513）。検査値・病名から文を作らない。
- 1366 の幅では横に3つ、1920 では縦に3つ。操作の行［下書きを保存する］［下書きを破棄する］［内容を確かめて確定する］は面の下に留め、欄が長くても隠れない。ただし、目的が空・文字数の超過のあいだは留めない（確定できない理由の文で2段になり、これから書く・直す欄を覆うため）。面が低く、目的の欄の2行と操作の行が一緒に入らないあいだも留めない（「診察終了」から戻した受付など、戻した受付の知らせが出ている「診察中」では、1366 の幅の指示の面は下限の高さで、中身は2行分の 48px になる（`reception-list-remaining.md` 14.8）。留めると、どこまで送っても書いている文が見えない）。このときは、欄も操作の行も面を送って見る。低い画面（1366×660）では、保存の状態（「保存しました（06:03）」など）を1行に収める。
- 自動の保存（最後の入力から3秒、欄を離れたとき、画面を離れるとき）、保存の状態、破棄の確かめ、409 の扱い、送信中は、検査の指示の面（`lab-orders-ui.md` の LU-1〜6）と同じ形にする。
- 保存に失敗したら「保存できませんでした。入力は残っています。…」と出し、その後に保存できたら（自動でも）、または下書きを破棄したら、この文を消す。ほかの操作の知らせ（取消できなかった理由など）は残す（UI-4-7）。
- 各欄は1000文字まで。超えたら欄の近くに「1000文字までで書いてください（今 1024文字）」と出し、切り捨てない。
- 目的に見える文字がなければ、確定のボタンを押せなくし、横に「依頼の目的を書いてください」と出す。空白・全角の空白・改行・見えない書式の文字だけも空とみなす（14.10 の6）。

**確定の窓**（`nr-confirm.html`）：患者、受付、3つの欄の全文（書かれていない欄は「記載なし」）、「次の内容を確定します。確定すると管理栄養士の一覧に出ます。書き換えはできません（誤りは取消して、新しく出します）。」、「この患者のほかの依頼：この受付で確定 N件・ほかの受付で出して記録がまだ N件」（`earlierOpenTruncated` なら「50件以上」）。重なっているかの判定はせず、件数だけを出す。

**確定した依頼**：箱ごとに、状態の札、確定した医師・日時、引き受けた管理栄養士・日時、3つの欄、［取消にする］。引き受けは管理栄養士の操作で変わるので、面を開いたとき読み、［読み直す］と時点を置く（受入条件の「受け付けた管理栄養士・日時が画面に出る」）。

**ほかの受付で出した、記録がまだの依頼**（7.5 の `earlierOpen`）：同じ面の下に別の組として出す（出した受付の日・医師・確定の日時・状態の札・目的）。別の日に取り違えに気づいても、今の画面には前の受付の依頼を取消す道がないため。検査の指示の `due`（7.3）と同じ考え方。取消の API には、応答の行の `encounterId`（依頼を出した受付。今開いている受付のものではない）と `versionId` を送る。

- 「前の受付」でなく「ほかの受付」と書き、行ごとに受付の日を必ず出す（同じ日の2つ目の受付や、過ぎた受付を開いたときの後の受付も入るため）。
- `earlierOpenTruncated` なら、組の末尾に「ほかにもあります。確定の新しい順に50件だけ出しています。」と出す（黙って切らない）。

**応答の照合**：LU-1・LU-3 と同じ。一覧の応答は、先頭の `encounterId`・`patientId` を開いた受付・患者と照らし、違えば表示に使わない（`earlierOpen` の行も）。頼んだときの開いた回と違う応答は、保存・確定・取消も含めて捨てる。照らさなかった応答の `encounterId`・`versionId` を取消に使わない。

**取消**（`nr-cancel.html`）：出せるのは依頼した医師本人だけ。ほかの医師には「取消できるのは依頼した医師（○○）です」と出す。記録がある依頼は「栄養指導の記録があるため、取消できません」と出し、押せない。「記録がある」には、管理栄養士の下書きだけの場合（「引き受け済み（記録中）」）も入る（サーバーは下書きでも 409 `nutrition-request-has-records` にする）。

- 窓に、患者・依頼の全文・引き受けの状態・区分（取り違え／その他）・理由（必須、500文字まで）を出す。理由の欄の近くに「取り違えた相手の患者の氏名・患者IDを書かないでください。500文字まで。」と書く。
- 引き受け済みなら注意「この依頼は、○○（管理栄養士）が引き受けています（10:32）。管理栄養士の画面は、読み直すまで前の内容のままです。取消したことを、直接伝えてください。」取消した後も、同じ文を面の上の知らせに［閉じる］まで残す（UI-4-7。`lab-orders-ui.md` 6節と同じ形）。知らせの1行目には、することを先に書く：「依頼を取消しました（10:41）。○○に、直接伝えてください。」（低い画面では続きが面の外に出るため。V-34）。
- 区分が取り違えなら、窓と取消の後の知らせの両方に、正しい患者で出し直すことを案内する（`lab-orders-ui.md` 6節の「出し直しの文」と同じ形）。正しい患者に今日の受付がない・記録の確定の後（「診察終了」の後。409 `encounter-examination-finished`）では ZERO の中で出し直せず、外で控えることも書く。

残る危険：依頼した医師が不在のとき、または患者に本日の受付がなく診察画面を開けないときは取消せない。検査の指示と同じ（15節の7の最後の項）。

**記録の確定との関係**：依頼の下書きがあると記録を確定できない（409 `open-order-drafts`。6.5）。

- 確定の帯：「今回確定するもの」に「依頼 N件（下書き）」を足す。止まる理由は種類ごとに文を並べず1文にまとめる：「先に、処方 1・検査 2・依頼 1 の下書きを確定か破棄してください」（0の種類は書かない）。面を開くボタンは1つにし、処方 → 検査 → 依頼の順で最初に下書きのある面を開く。1366 の幅で2行に収めるため。
- 記録の確定の窓（X2）と、記録の取消の窓に、依頼の件数の行を足す。
- `ExamScreen.tsx` の `open-order-drafts` の文は今「検査の指示を…」と固定で、依頼の下書きが原因のとき誤った案内になる。文の種類は、409 の本文の `kinds`（`prescription`・`lab_order`・`nutrition_request`。`open-prescription-drafts` にも入っている）で決める。面の読み直しは、件数と下書きの行を出すために使う。`kinds` に知らない値があれば「ほかの指示の下書き」と書く。
- ほかの医師の下書きで止まるときは、処方・検査と同じ形で、誰の下書きかを出す。

**保存できていない入力がある確定**（HZ-511。PR #1089 のレビューの必須）：依頼は欄が最初から出ていて、最初の保存が終わるまでサーバーに下書きがない（処方・検査は、カードを足した時点で下書きができる）。そのあいだは件数にもサーバーの 409 にも出ないので、画面が止める。

- 止めるのは、受付が「診察中」で、まだ下書きのない入力（見える文字）があるとき。入力の直後、作成の失敗の後、文字数の超過のどれも同じ。サーバーに下書きができた後は、件数の文で止まる。
- タブの名前は「依頼（保存していない入力あり）」。確定の帯は「先に、依頼の保存していない入力を保存か破棄してください」。処方・検査の下書きもあれば「先に、処方 1・検査 2 の下書きと、依頼の保存していない入力を確定か破棄してください」の1文。［内容を確かめて確定する］を押せなくし、面を開くボタンは今までの順（処方 → 検査 → 依頼）で1つ。帯の高さは変えない。
- 記録の確定を押した後、記録の保存を待つあいだに依頼を書き始めたときも、確定の窓を開かない。
- 照合の 409 で依頼の面を止めたときは、件数も「なし」も当てにできない。タブを「依頼（止まっています）」、帯を「依頼の面が止まっているため、確定できません。受付一覧から開き直してください」とし、記録を確定させない。
- 書いているあいだに別の画面で記録が確定されたときは、保存できなかった入力を読むだけの形で残し、［下書きを破棄する］で消せるようにする（消すまで［状態を戻す］も止まるので、行き止まりにしない）。

#### 実装で決めたこと（医師の面。#752）

設計で決めていなかった細部を、次のとおり仮に決めて作った。後から直せる。

- 確定・取消・破棄の 5xx と通信の失敗は「結果が分からない」として扱う（書き込みが終わっている場合があるため）。窓の［もう一度送る］は同じ `requestId` で送る。窓を閉じたら面を読み直し、終わっていたと分かればそのことを知らせる。ほかの受付で出した依頼が組から消えていたときは、取消されたのか記録が付いたのかを医師の一覧では見分けられないので、取消されたと言い切らない。
- 窓を開いている間に引き受けられていた依頼を取消したときは、取消の後の読み直しで分かった引き受けた人へ伝える文を足す。この受付の依頼だけで分かる（ほかの受付の依頼は、取消すと組から消える）。
- 空白だけの入力では下書きを作らない（下書きがあると記録を確定できないため）。自動の保存は最後の入力から3秒で1回と、欄を離れたとき（操作の行のボタンへ移るときは、そのボタンに任せる）。自動の保存の失敗ではフォーカスを動かさない。
- 下書きの作成の答えだけが届かなかった入力を破棄したら、一覧を読み直す。サーバーに空の下書きが残っていれば、件数と欄に出る（後で記録の確定が、覚えのない下書きで止まらないように）。
- 自分の下書きが2件以上あるときは1件ずつ出し、件数を知らせる。
- 自分が書いた依頼かは、応答の `authoredByMe` で決める。引き受けた直後の NQ1 の表示は、読み直しが届くまで、今の職員の名前と応答の日時を当てる。

### 14.7 依頼の状態の札

`ui-guidelines.md` 4節に足した表のとおり。一覧・NQ1・医師の面で同じ言葉と形を使い、赤系は使わない。

札の決め方（上から順に、最初に当たるもの）：

| 札 | 一覧（NW1） | NQ1・医師の面（`records` を持つ応答） |
| --- | --- | --- |
| 取消（確かめ済み） | `cancelled` で `cancellationAcknowledgement` がある | 同じ（NQ1 だけ。医師の面では、どの取消も「取消」） |
| 取消（確かめ待ち） | `cancelled` で `acceptance` があり、確かめがない | 同じ（NQ1 だけ） |
| 取消 | `cancelled` で `acceptance` がない（一覧には出ない） | 同じ（NQ1）。医師の面は `cancelled` の行すべて |
| 記録あり（N件） | `record.state` が `finalized`（N は `finalizedCount`） | `records.finalized` が1件以上（N はその件数） |
| 引き受け済み（記録中） | `record.state` が `drafting` | `records.finalized` が0件で、`openDraftCount` が1以上 |
| 引き受け待ち | `acceptance` がない | 同じ |
| 引き受け済み（記録なし） | `record.state` が `none` | どちらも0 |

知らない `record.state` は「不明な状態（値）」と出し、「記録なし」に落とさない。

### 14.8 状態ごとの表示

| 場面 | 一覧（NW1） | 依頼（NQ1） | 医師の面 |
| --- | --- | --- | --- |
| 読み込み中 | 「栄養指導の一覧を読み込んでいます…」 | 「依頼を読み込んでいます…」。前の患者の依頼を残さない | 「依頼を読み込んでいます…」 |
| 空 | 「引き受け待ち・記録がまだの依頼はありません。本日の栄養指導の予約もありません（10:25 時点）。」片方だけ空なら、その組に1文 | ― | 空の欄だけを出す |
| 読めない | エラー「栄養指導の一覧を読み込めませんでした（依頼がないという意味ではありません）。通信を確かめて、［一覧を読み直す］を押してください。」件数は「―」 | エラーと［読み直す］ | 件数を「依頼（読めません）」とし、0件と出さない。記録の確定はサーバーが止める |
| 読み直しの失敗 | 前の一覧を消さず、時点と「読み直せませんでした。10:25 時点の内容です。」 | 前の内容を残すが、［依頼を引き受ける］は押せなくする | 前の内容と時点 |
| 権限なし | 行き先を出さない。直に開いたら UI-6-6 の文 | 同左 | タブを出さない |
| 見つからない（404） | ― | 「この依頼は見つかりませんでした。一覧を読み直してください。」 | ― |
| ロック・失効 | UI-6-8 のとおり消す。開いていた依頼IDも捨てる | 同左 | 下書きは保存済みの分が残る |

### 14.9 手数

体験の設計6節の K の表と `web/e2e/support/kTargets.ts` は一致を試験で守っているので、ここには目標だけを書き、#752 で K-18（引き受ける）・K-19（依頼を出す）として両方に足した（K-17 は記録のテンプレートの #547 が先に使ったので、その次。K の表の「／」の後ろは画面の移り変わりの数なので、K-18 は一覧から依頼の画面への1回を数えて 3 ／ 1 とした）。

| 場面 | 始まり | 終わり | 目標（クリック／打鍵の区切り） |
| --- | --- | --- | --- |
| 管理栄養士が依頼を引き受ける | ログインの直後の一覧 | 「依頼を引き受けました」 | 3 ／ 0（行を選ぶ →［患者を開いて依頼を見る］→［依頼を引き受ける］。理由の選択と保存していない入力の確かめを除く） |
| 医師が依頼を1件出す | 診察画面で処方の面が出ている | 札が「引き受け待ち」 | 4 ／ 0（タブ → 目的の欄 →［内容を確かめて確定する］→［確定する］。文の入力を除く） |

キーボードだけでも両方の流れを終えられること（UI-7-1）。

### 14.10 API への頼み（この設計で要る変更。#752 の実装のPRで行う）

形の正本は 6.7・7.5〜7.7 と `nutrition-records.md` 6.8、試験の正本は 11.1 の NR-9〜13。ここには、何がなぜ要るかだけを書く。

1. 一覧の `patient` に `nameKana`・`birthDate`・`sex`・`hasSameKana`・`hasActiveIdentityLink` を足す（7.6）。UI-3-10 の「氏名・カナ・生年月日・性別・患者ID」を満たすため。どれも `PatientBanner` が既に持っている（`NextVisitGuidesEndpoints.cs` が手本）。「同姓同名の患者あり」の印は足さない：元になる値も部品も今はなく、足すならすべての一覧に同時に当てる別のチケットになるため。漢字が同じで読みの違う患者には印が出ないので、カナ・生年月日・患者IDの列で見分ける（14.14）。識別の情報が増えるので、`patients.md` 5節の表の行も直し、セキュリティの確かめを受ける。
2. 年齢を1つの関数に揃える。今は `AgeOn` と `DemographicsInput.Age` で、2月29日生まれの平年の年齢が1歳ずれ、一覧と帯2で違う年齢が出る（取り違えを疑わせる、または見逃させる）。患者モジュールに、日付を渡せる公開の関数を1つ置き（中身は今の `DemographicsInput.Age`。平年は3月1日に上がる）、帯の年齢と一覧の年齢の両方をそれで数える。消すのは `NutritionRequestsEndpoints.cs` の `AgeOn`。一覧の年齢は `?date=` の日の時点なので、今日で数えた `PatientBanner.Age` には置き換えない。`PrescriptionSlipComposer.AgeOn` は同じ結果になるので、今回は触らない。`CareDb.Age`（継続管理。2月28日に上がり、帯とずれる）は、患者モジュールを参照していない別のモジュールなので #752 に入れず、別の改善候補にする。2/28・3/1 の試験を足す（NR-13）。
3. 一覧と NQ1 の応答に `serverNow`（時点の表示）と `cancellation` を足す（7.6）。理由は返さない。取消の確かめの応答に `ackedBy` を足す（14.5）。
4. 医師の一覧に `earlierOpen`・`earlierOpenTruncated` を足す（7.5。照らす範囲を受付1つから患者全体に広げる新しい読みなので、患者の条件の試験 NR-9 が要る）。
5. 患者の時系列に依頼を足す（7.7）。検査の指示の行と似た形だが、取消の理由は入れない。画面は取消した依頼の3つの欄を畳む（14.5 と同じ）。時系列に新しい種類を足すと、画面が知らない種類で読めなくなる型があった（PR #874 の M1）ので、画面の読み取りも同じPRで足す。
6. 目的・取消の理由に、見える文字があることを確定と取消の入口でも確かめる（6.7 の「空」の判定）。取り込みと DB の CHECK は今のまま。画面の「記載なし」の判定は、入口と同じ厳しい定義にする（前に確定した、見えない文字だけの目的も「記載なし」と出る）。
7. 7.6 に、決まりにない開く理由の 403／400 の分かれを書いた（実装は今のまま）。
8. 一覧を読んだことを、患者IDを持たない一覧の単位で監査に残す（#960。`nutrition_request.worklist_viewed`、8節）。同じ口の応答を変えるので、#752 の実装で一緒に入れた。

### 14.11 実装の後に何を見て確かめるか

V-15〜17 は検査の結果がない指示の画面の設計（#562、PR #1025）が使うので V-18 から。見え方に当たる5つ（V-18・22・26〜28）は `experience-design.md` 7節に NR-V18 のように「NR-」を付けて足した（同じ節の V-18 は処方の取消の窓が先に使っているため。#752）。大きさは、書いていなければ 1366×660 と 1366×768。「長い患者」は、氏名・カナが長く、「同じ読みの患者あり」「同一人物の疑い」が両方付く架空の患者。

| 番号 | 主張 | 確かめる状態 | 確かめ方・担当 |
| --- | --- | --- | --- |
| V-18 | 一覧で、行を選んだ後も、見出しの件数・患者ID・氏名・依頼の状態・［患者を開いて依頼を見る］が横にも縦にも送らずに見える | 管理栄養士。依頼5件（先頭が確かめ待ちの取消、2件目が長い患者）・予約3件。2件目を選んだ | 通し試験（`qa`）。項目ごとに準備した値で探し、全体が画面に入ること |
| V-19 | 中身を除いた行と「記載なし」を見分けられる | 本日の受付がない患者の依頼と、目的だけ書いた依頼が並ぶ | 画面の試験（開発担当）。除いた行に「記載なし」の文字がないことも |
| V-20 | 理由を選ばせる設定でも一覧が開き、行から理由を選んで中身が出る（11.1） | 本日の受付のない患者の依頼がある。設定あり | 通し試験（`qa`）。理由の段が1回だけ出ること |
| V-21 | 別の患者・別の依頼の中身と結果が、開いている依頼の画面に出ない | (a) 応答の `patientId` が違う、(b) P1 の依頼の応答が遅れ、その間に P2 を開いた、(c) 依頼を開いたまま F2 で P2 を開いた、(d) P1 の引き受けの応答（成功と失敗の両方）が遅れ、その間に P2 の依頼を開いた、(e) 取消の確かめの応答で (d) と同じこと（窓が開いている間は F2 が効かないので、部品の試験で開いた回を進めて起こす）、(f) 同じ患者の依頼 A の応答が、B を開いた後に届いた、(g) 応答の `nutritionRequestId` が違う | 画面の試験（開発担当）。7つとも別の試験にする。(d)(e) は、今の依頼の札・ボタン・知らせ・フォーカスが変わらないことまで |
| V-22 | NQ1 で、患者・依頼した医師・目的・指導・注意点・［依頼を引き受ける］が送らずに見える | 長い患者。各欄60字 | 通し試験（`qa`）。項目ごと |
| V-23 | 引き受けると、引き受けた人と日時が、NQ1・一覧・医師の面に出る | CASE-01 の依頼を医師が出し、管理栄養士が引き受け、医師が［読み直す］ | 通し試験（`qa`。受入条件の1本） |
| V-24 | 引き受けた後・取消を確かめた後のフォーカスが body でない。開いた直後に Enter を押しても引き受けない | 一覧から Enter で開き、続けて Enter | 画面の試験（開発担当） |
| V-25 | 取消した依頼に［依頼を引き受ける］が出ず、内容が畳まれている | 引き受け後に取消された依頼。引き受けたのが自分／別の職員 | 画面の試験（開発担当）。別の職員のときだけ注意が出ること |
| V-26 | 医師の面で、目的の欄2行・操作の行3つが送らずに見える。(d)(e) では、面を送れば目的の欄の2行のどちらも覆われずに読め、操作の行3つに届く | (a) 依頼の下書き1件・処方の確定2件。S・O・A・P に各3行。(b) 空の欄を開いた直後（目的の欄だけ）、(c) 画面で書いている途中と、自動で保存された後（「保存しました（06:03）」）、(d)「診察終了」から戻した受付で、空の欄と書いている途中、(e) 同じ受付で、自動で保存された後（戻した受付の知らせで指示の面が低い。PR #1089 の動作確認の必須）。(d)(e) は氏名の短い患者と、氏名13字の患者（見出しの行が2段。#1106） | 通し試験（(a) は `qa`、(b)〜(e) は開発担当 `nutrition-request-states.e2e.ts`）。1366×660 では目的の欄の先頭2行が見えること。(d)(e) は 1366×660 と 1366×768 で、1行ずつ見る |
| V-27 | 確定の窓・取消の窓の［やめる］と実行のボタンが画面の中にある | 3つの欄が各1000文字、長い患者、取消は引き受け済みの注意つき | 通し試験（`qa`） |
| V-28 | 確定の帯の文が2行に収まり、帯の高さが変わらない | 処方1・検査2・依頼1の下書き、次回の目安が入力中 | 撮影の見比べ（開発担当） |
| V-29 | 選びが行の番号でなく依頼に付く | 2件目を選び、別の依頼が先頭に増えた一覧に読み直す。［一覧を読み直す］と、タブがまた見えたときの両方 | 画面の試験（開発担当） |
| V-30 | 予約の行で、取消した依頼を有効な依頼に数えない | 本日の予約があり、依頼が (a) 取消（確かめ待ち）だけ、(b) 取消（確かめ済み）だけ、(c) 有効1件と取消1件、(d) 記録ありだけ、(e) なし、の5人。［すべて］と、［予約］で絞った状態の両方 | 画面の試験（開発担当）。1段目と2段目の文を全文で。(a)(b) の行に「依頼 1件」だけの文が出ないこと |
| V-31 | 医師の面で、別の患者の依頼が出ず、取消が正しい受付に送られる | (a) P1 の一覧の応答が、P1'（同じ読み）を開いた後に届く、(b) 応答の先頭の `patientId`・`encounterId` のどちらかが違う、(c) ほかの受付で出した依頼を取消す、(d) P1 の取消の応答が P1' を開いた後に届く | 画面の試験（開発担当）。4つとも別の試験にする。(b) は `earlierOpen` の行も出ないこと。(c) は送る `encounterId`・`versionId` が応答の行の値で、開いている受付のものでないこと |
| V-32 | 別の職員が先に取消を確かめていたとき、確かめた人を取り違えない | 200 の `ackedBy` が別の職員／今の職員 | 画面の試験（開発担当）。出る氏名・時刻が応答の値であること |
| V-33 | 引き受ける前に取消された依頼に「確かめ待ち」と出ない | 引き受けの 409 `…-not-current` の後の読み直しで、取消・引き受けなし | 画面の試験（開発担当）。札が「取消」、操作のボタンがどちらも出ないこと |
| V-34 | 引き受け済みの依頼を取消した後、「○○に、直接伝えてください」が送らずに読める | 引き受け済みの依頼を、区分「取り違え」で取消した直後。欄は空 | 通し試験（開発担当 `nutrition-request-states.e2e.ts`）。文の最初から最後までが覆われていないこと |
| V-35 | 保存できていない依頼の入力があるうちは、記録を確定できず、別のタブからも分かる | (a) 入力の直後、(b) 作成の失敗の後、(c) 1001文字、(d) 照合の 409 の後、(e) 記録の保存を待つあいだに書き始めた | 画面の試験（開発担当 `nutritionUnsaved.exam.test.tsx`）。確定の要求が送られず、入力が残り、理由が出ること。(b) は通し試験でも、帯の高さが変わらないことまで |

画面の確認（`ux-designer`）で見る：白黒にしたときの札の見分け、読み込み・失敗・空の文、キーボードだけで2つの流れを終えられること、1920×1080 の揃い。試験にしないと決めたこと：並びの順が使いやすいか（通し点検で見る）。

### 14.12 安全の決まりとの照らし

| 決まり | どう当てたか |
| --- | --- |
| UI-3-7・3-8 | 引き受け・取消の確かめは、患者を開いた画面からだけ。送る患者は開いている患者。照合はサーバーでも行う（6.9 の1） |
| UI-3-10 | 一覧に5つの見分けの項目と、ほかの一覧と同じ2つの印（14.10 の1） |
| UI-4-2 | 札を `ui-guidelines.md` 4節に足した |
| UI-5-1 | 依頼の確定・取消、取消の確かめは窓に患者と全体を出す。引き受けは窓を出さない（14.5 に理由） |
| UI-5-9 | 一覧からまとめて引き受ける・確かめる操作を置かない |
| ADR-0007 | 目標値との比べ・推奨・方針の候補を、どの画面にも出さない |

### 14.13 #752 に申し送られたことの行き先

| 申し送り | 行き先 |
| --- | --- |
| 行の見分けの材料 | 14.3・14.10 の1。危険事象は `hazards.md` に書いた（14.14） |
| 患者の時系列に依頼が出ない | #752 の実装のPR（14.10 の5） |
| 年齢の数え方 | #752 の実装のPR（14.10 の2） |
| 決まりにない開く理由 | 7.6 に書いた |
| 見えない文字だけの目的 | #752 の実装のPR（14.10 の6） |
| 同じ患者に依頼が2つあるとき | 結び付ける画面は M3-09。見せる項目（依頼した医師・目的・確定の日・依頼を出した受付の日）を `nutrition-records.md` 15節に書いた |
| 照合の 409 の拒否の記録の範囲 | 変えない。`nutrition-records.md` 6.0 と今の実装のままでよい（PR #1044 の architect の答え） |
| 記録の作成の照合の 409 の `target_type` | #752 の実装のPRで実装を直す。`NutritionRecordsEndpoints.cs` は受付の ID を `AuditTargetType.ClinicalRecord` で残しているので、`AuditTargetType.Encounter` にする（同じ答え） |
| NG-9(e)・取消後(b)・`nameKana` の試験 | #752 の実装のPRで API を触るときに足す |
| `patients.md` 5節の `open-corrections` の行 | 済み（#836）。一覧の行（`GET /api/nutrition-worklist`）は、足す識別の項目に合わせて #752 の実装のPRで直す |
| HZ-515・517・518 の記述 | 済み（`hazards.md`。PR #1044） |

### 14.14 危険事象（`hazards.md` に書いた番号）

正本は `docs/requirements/hazards.md`（PR #1044 で書いた）。ここには要点だけを残す。V- は `experience-design.md` 7節、NR-9〜13 は `Issue752NutritionScreenApiTests.cs` にある。

| 番号 | 起こりうること | 害 | 対策 | 残る危険 |
| --- | --- | --- | --- | --- |
| HZ-001（行の組み立ては HZ-010） | 一覧で、同姓同名・同じ読みの別の患者の行を開いて引き受け、指導する | 別の患者の目的・注意点で指導する | 14.3 の列と印、帯、14.4 の照合、V-18・V-21 | 印を見ずに開き、帯2も見ない。漢字が同じで読みの違う患者には印が出ない（14.10 の1） |
| HZ-532 | 同じ患者の別の依頼に記録を結び付ける | 古い目的で指導した記録になる。新しい依頼が記録済みになり一覧から消える | 選ぶ画面に医師・目的・確定の日・受付の日を出す（`nutrition-records.md` 15節） | 目的の文が似ているとき |
| HZ-533 | 前の受付で出した誤った依頼を取消せず、一覧に残る | 別の患者に出した依頼で指導する | 14.6 の「ほかの受付で出した」組、NR-9・V-31 | 依頼した医師の不在、本日の受付がないとき |
| HZ-516 | 開いたままの一覧・依頼を最新と読む | 取消された依頼で指導する | 時点の表示、開くたびの読み、409 `…-not-current` | 引き受けた後に開いたままの NQ1 で、取消に気づかない。M3-09 の記録の作成で止まる。本日の受付がある患者は一覧の行で中身まで読めるので、NQ1 を開かずに指導を始める |
| HZ-512 | 開いたままの一覧に、その後に出た依頼が出ない | 待っている患者が指導を受けずに帰る | 時点の表示、開くたび・タブがまた見えたときの読み直し（14.3） | タブを見える状態で開いたまま席に戻ったとき |
| HZ-007・HZ-510 | 遅れて届いた引き受け・取消の確かめの応答が、後で開いた別の依頼に当たる。同じ患者の別の依頼の中身が出る | 引き受けたと思い込み、指導が漏れる。別の依頼の目的・注意点で指導する | 14.4 の3〜5、V-21 の (d)〜(g) | 捨てた応答の結果には、一覧に戻るまで気づかない |
| HZ-516 | 予約の行の「依頼 N件」に取消した依頼が入り、有効な依頼があると読む | 取消された依頼の中身（別の患者のための目的）で指導する | 有効と取消を分けて数える（14.3）、V-30 | 2段目を読まない |
| HZ-516 | 別の管理栄養士が取消を確かめ、引き受けた本人の一覧から知らせなしに消える | 本人が、覚えていた中身で指導する | 窓の注意（伝えてから記録する）、確かめた人と日時の表示（14.5）、V-32 | 伝えないまま記録されると、前の日までに引き受けた本人の一覧から消え、気づく手がかりがない。「依頼なし」の記録なら止まらない |
| HZ-534 | 取り違えで取消した後、正しい患者の受付が「診察終了」か、今日の受付がなく、依頼を出し直せない（HZ-509 と同じ型） | 正しい患者の栄養指導が漏れる | 出し直しの文を、窓と取消の後の知らせの両方に出す（14.6） | ZERO の中で次の受診に向けて出す道がない。外の控えをなくす |
| HZ-535 | 管理栄養士に取消の理由が見える | 取り違えた相手の患者のことが、関わりのない画面に出る | どの読みでも理由を返さない（7.6・7.7）、理由の欄の添え書き（14.6）、NR-10 | 医師の一覧（7.5）には出る |
| HZ-536 | 中身を除いた行（`contentWithheld`）を「記載なし」と読む | 医師の注意点を見ずに指導する | 除いた行の文と「記載なし」を分ける（14.3）、V-19・V-20 | 「…」の先を開かずに、一覧で読めた分だけで指導する |

危険事象の対策のうち、14.11・11.1 に割り当てた試験がなかったもの（#752 で試験を足した）：

- 取消の窓と取消の後の知らせに、引き受けた管理栄養士へ直接伝える文が出る（14.6。HZ-516） → `nutritionPanel.acceptance.test.tsx`・`nutritionPanel.test.tsx` の「取消（14.6…）」の組
- 出し直しの文が「取り違え」のときだけ、窓と取消の後の知らせの両方に出る（14.6。HZ-534） → 同じ組
- 依頼の欄が開いた直後は空で、候補・例文・写しが出ない（14.6。HZ-513） → `nutritionPanel.acceptance.test.tsx`「HZ-513 欄は空で始まり…」
- 同じ回の中で、書き込みを送る前に頼んだ読みの応答を使わない（14.4 の5。HZ-007） → `nutritionDetail.acceptance.test.tsx`「14.4 の5：引き受けを送る前に頼んだ読みの応答が…」、`nutritionPanel.test.tsx`「HZ-007 取消を送る前に頼んだ読みの応答が…」
- 409 `open-order-drafts` の `kinds` で文を分ける（14.6。HZ-511） → `nutritionPanel.acceptance.test.tsx`「REQ-412-2・HZ-511・HZ-512 記録の確定との関係と、読めないとき」の組
- 一覧を読めないときに0件と出さない（14.8。HZ-512） → `nutritionList.acceptance.test.tsx`「REQ-412-2・HZ-512・UI-6-10 空・読めない・読み直しの失敗」の組、医師の面は `nutritionPanel.acceptance.test.tsx`「依頼の一覧を読めないときは…」

## 15. 未決事項

1. 検査の指示の訂正（3.5）：M3-04 の設計の後のチケットとして PM に起こしてもらう。REQ-410 の3の「訂正」はそれまで「取消して新しく出す」で代える。#532 を閉じても REQ-410 の3の「訂正」は満たされていない。PM は #532 の受入条件にその旨を書き、後のチケットを受入条件つきで起こす（lessons「先送りするときは後のチケットの受入条件にも書く」、PR #111）。
2. 「次回の受診時」の検査を、次の受診でしなかったときに後の受付へ持ち越すか（3.2 の案 C）：M5-08（漏れの抽出）と一緒に、架空の流れで困るかを見て決める。間の受診（3.2 の最後の項。別の用件の受診に印が移り、予定した受診で漏れる）と、「日付」の指示の日に受付がないときの漏れも、同じときに決める。（#562 の設計で決めた：持ち越さない。3.2 の規則は変えず、検査の日から設定の日数がたっても結果がない指示を、継続管理の作業として拾う。台帳にいない患者と、設定を使わない医療機関では、この漏れに気づく仕組みはまだない。`missed-lab-follow-up.md` 2.2・11節の2）
3. 他の医師の検査の指示・依頼の下書きで記録が確定できないとき（処方メモ 13節の3と同じ）：処方と一緒に見直す。
4. 栄養指導の依頼の「受け付け」を取り消せるか（受け付けた管理栄養士の取り違え）：今は戻せない。M3-09 で記録を依頼に結び付ける形と一緒に決める。（#538 で決めた：受け付けた管理栄養士でなくても記録を結び付けられるので、受け付けの取消は作らない。`nutrition-records.md` 3.2 の5）
5. 栄養指導の依頼の取消を、受け付けた後にも許すか：今は許し、一覧で「取消」と出す（6.8 の2）。M3-09 で記録が結び付いた依頼の取消をどうするかは、そのチケットで決める。今の一覧（6.8 の2）は受け付けた依頼を受け付けた日だけ出すので、後日の予約で指導するとき、受け付けたが記録のない依頼を誰も追えず、受け付けた日の後に医師が取消した依頼（`cause = mixup` など）が一覧に「取消」と出ない。M3-09 の受入条件（`m3-m5-remaining-scope.md`）に「記録のない受け付け済みの依頼を一覧に残す」「取消した依頼に記録を結び付けさせない。指導の前（記録を書き始めるとき）に取消が見える」を入れた（この PR）。（#538 で決めた：生きている栄養指導の記録が結び付いた依頼は取消せない（409 `nutrition-request-has-records`）。`nutrition-records.md` 3.4・3.6・6.5・6.8、ADR-0053 の決定3・5）
6. 検査の名前に一般の名前を使う架空のマスタの扱い（実在の製品名ではないので、架空の符号だけで足りると考えた）：JLAC10 などの利用条件の調査（researcher）の結果で、本物のマスタの入れ方（M4 の前）を決める。
7. HZ-5xx の危険事象（`hazards.md` に実装の PR で書く。番号は同時に進む M3-02 などと重ならないよう実装の PR で振る）：「次回の受診時の検査が次の受付で見落とされる」→ 3.2・LO-6、「別の患者の画面で検査の指示・依頼を入れる」→ 6.1・6.4 の2・LO-3・LO-10・NR-4・NR-8（取消の `requestId` の使い回しで、別の患者の指示・依頼を取消したと思わせない）、「下書きの指示・依頼が診察終了のまま漏れる」→ 6.5・LO-5、「管理栄養士が別の患者の依頼を開いたまま作業する」→ 7.6・画面の試験、「ソフトが依頼に方針を入れる」→ 4.4・NR-5。臨床安全の確認（PR #573）で、次の5項（最初の項は2つの危険事象をまとめたもの）を足す。あわせて、最後の段落の申し送りを実装の PR で行う。
   - 「間の受診に印が移り、予定した受診で検査が漏れる」「『日付』の指示の日に受付がなく、どこにも出ない」→ 3.2・LO-6。まだ確かめていないこと（残る危険）として、M5-08 と 15節の2で決めるまで漏れを見つける仕組みがないことを書く。
   - 「中身を除いた一覧の行（`contentWithheld = true`）を『記載なし』と読み、医師の注意点を見ずに指導を組む」→ 6.8 の6・NR-3・画面の試験（14節）。
   - 「受け付けた後の依頼が一覧から消え、記録のない依頼が追えない。受け付けた後に取消した依頼（別の患者に出したもの）の中身で指導する」→ 6.8 の2・15節の5・M3-09 の受入条件。
   - 「セットを展開したとき、使えなくなった検査が黙って抜けた指示が確定する」→ 3.4・7.1・LO-8・画面の試験（14節）。
   - 「書き手が不在で、別の患者に出した検査の指示を取消せず、その患者の次の受付で『本日の検査あり』と出て採血しうる」→ 6.4・HZ-124 と同じ残る危険。本番の前に、医療機関が許した医師に取消を広げるかを `record-corrections.md` 15節の3と一緒に決める。

   申し送り：「管理栄養士が別の患者の依頼を開いたまま作業する」の画面の試験は、14節で名前が付いた後、実装の PR で名前のある試験に結び付ける。
8. REQ-107 の要求文は「**自分の担当の**栄養指導の予約」だが、今の予約に担当の管理栄養士の項目がないので、一覧（6.8）はその日の栄養指導の予約を全件出す。小さな診療所では管理栄養士は1人が多いので今は困らない【推測】。管理栄養士が複数になる医療機関では、予約に担当の項目を足すとき（Reception）に、一覧の絞り込みを足す。
9. 管理栄養士の一覧の閲覧の記録（6.8 の6）は、見た日付（`?date=`）を記録に残さない。中身を出すかと記録の符号は `?date=` によらず今日の受付で決める（6.8 の3）ので、日付を変えても今日受付のない患者の中身は理由なしに読めず、記録の取り違えも起きない。日付ごとに一覧を見たことを追う要りようが出たら、BillingLink の `receipt_visit_list_view`（`billing-link-m3.md` 6.4）と同じく見た日付の行を置く形にする。
