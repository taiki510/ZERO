# WebORCA に当てた要求と応答の見本（#275）

手元の WebORCA オンプレ版（開発の仮想マシンの Docker の中。2026-12-05、ミドルウェア 20261122-1、日レセ 20261125-1）に、模擬の相手の台本（`docs/specs/billing-link.md` 10.3 の組C）と「診察後に来院を送る」流れを当てたときの、要求（`requests/`）と応答（`responses/`）。結果の読み方と、模擬とのずれは `docs/research/weborca-mock-comparison.md`。

- データはすべて架空。患者「試験 一郎」など3人、医師「架空 医師甲・乙」、医療機関は WebORCA の初期データ（「医療法人 オルカ医院」、医療機関コード `1234567`）のまま。医療機関ID の申請・商用版の契約はしていない。
- 患者登録に使った保険者番号 `138057` は、ORCA の患者登録API の説明（https://www.orca.med.or.jp/receipt/tec/api/patientmod.html 、2026-12-05 確認）の例の値。患者・職員の情報ではない。
- 作り方：`docs/research/weborca-probe/setup-weborca.sh` で WebORCA を立て、`docs/research/weborca-probe/probe.sh` を1回流す（ファイルはすべて書き直される）。応答の `Information_Date`・`Information_Time` と、時刻を送らなかった受付の時刻（x4）は流した時刻になる。
- 用途：M3・M4 で ORCA の部品（通信の形を読み書きする側）を作るときの、読み取りの試験の材料。模擬の相手（`Zero.ReceiptSystem.Mock`）は応答を読み解かないので、いまの模擬の試験はこの見本を読まない（報告の 3節）。
- 製品・CI では使わない。ファイルの追加だけで、試験の一覧は変わらない。

## 一覧

「組C」の列は `docs/specs/billing-link.md` 10.3 の番号。`Api_Result` が `K` で始まるものは警告つきの成功（処理は終わっている）。

| 名前 | API | 何をしたか | 組C | Api_Result | メッセージ |
| --- | --- | --- | --- | --- | --- |
| s00-user-doctor-a / -b | manageusersv2 02 | 医師2人を登録（10001・10002） | 準備 | 0000 | 処理終了 |
| s01-patient-1 / -2 / -3 | patientmodv2 01 | 患者3人を登録（00001 保険あり、00002 保険なし、00003 保険あり） | 準備 | 00 | 登録終了 |
| c1-send-new | acceptmodv2 01 | 00001・2026-12-05・内科（01）・医師10001・09:00 で受付 | C1 | 00 | 受付登録終了（受付ID 00001） |
| c2-inquire-by-key | acceptmodv2 00 | 患者・日・診療科で照会 | C2 | 00 | 照会終了（受付ID 00001） |
| c2-inquire-by-list | acceptlstv2 03 | 日・診療科で全受付の一覧 | C2 | 00 | 処理終了（1件） |
| c3-inquire-never-sent | acceptmodv2 00 | 送っていない患者で照会 | C3 | 60 | 更新対象の受付がありません。 |
| c3-inquire-list-empty-day | acceptlstv2 03 | 受付のない日の一覧 | C3 | 21 | 対象の受付はありませんでした。 |
| c4-resend-same-key | acceptmodv2 01 | c1 と同じ内容でもう一度 | C4 | 16 | 診療科・保険組合せで受付登録済みです。二重登録疑い |
| c4-resend-same-key-other-time | acceptmodv2 01 | 時刻だけ変えてもう一度 | C4 | 16 | 同上 |
| c4-list-after-resends | acceptlstv2 03 | 2回の送り直しの後の一覧 | C4 | 00 | 処理終了（1件のまま） |
| c5-same-day-other-department | acceptmodv2 01 | 同じ患者・同じ日・診療科 02・医師10002 | C5 | 00 | 受付登録終了（受付ID 00002） |
| c6-other-day | acceptmodv2 01 | 同じ患者・2026-12-04・内科 | C6 | 00 | 受付登録終了（その日の受付ID 00001） |
| c7-patient-not-in-orca | acceptmodv2 01 | ORCA にいない患者番号 99009 | C7 | 10 | 患者番号に該当する患者が存在しません |
| x1-no-physician | acceptmodv2 01 | 医師コードなし | （10.4） | 03 | ドクターが未設定です |
| x2-unknown-physician | acceptmodv2 01 | ORCA にない医師コード | （10.4） | 14 | ドクターが存在しません |
| x3-unknown-department | acceptmodv2 01 | ORCA にない診療科 03 | （10.4） | 13 | 診療科が存在しません |
| x4-no-acceptance-time | acceptmodv2 01 | 受付時刻なし | ― | K2 | 受付登録終了（受付時間を自動設定しました。送った時刻が入る） |
| x5-new-patient-without-registration | acceptmodv2 01 | 患者番号なし・氏名だけ（新患の受付） | ― | K3 | 受付登録終了（患者番号のない受付） |
| d1-second-visit-same-department-other-doctor | acceptmodv2 01 | 1つ目が受付中のまま、同じ日・同じ科に医師を変えて2つ目 | ― | 16 | 二重登録疑い |
| d2-list-paid-after-simulated-payment | acceptlstv2 02 | 1つ目を「会計済」にした後（DB を直接書き換えた）の会計済の一覧 | ― | 00 | 処理終了（受付ID 00001） |
| d3-second-visit-after-first-paid | acceptmodv2 01 | 1つ目が会計済の後、同じ日・同じ科で2つ目 | ― | 00 | 受付登録終了（受付ID 00005） |
| d4-inquire-by-key-two-visits | acceptmodv2 00 | 2つの受付がある鍵で照会 | ― | 00 | 照会終了（2つ目の 00005 を返す） |
| d5-inquire-by-key-with-first-time | acceptmodv2 00 | 同じ鍵に1つ目の受付時刻を足して照会 | ― | 61 | 該当の受付は会計済みです。（1つ目の 00001 を返す） |
| d6-list-all-two-visits | acceptlstv2 03 | 内科の全受付の一覧 | ― | 00 | 処理終了（4件。00001 の受付 00001・00005 の両方を含む） |
| o1-orca-reception-at-arrival | acceptmodv2 01 | 来院時に ORCA で受け付けた代わり（00003・08:50・医師10001） | ― | 00 | 受付登録終了（受付ID 00006） |
| o2-zero-sends-after-exam | acceptmodv2 01 | 診察後に ZERO が来院を送った（08:55・医師10002） | C4 相当 | 16 | 二重登録疑い |
| o3-zero-inquires-after-16 | acceptmodv2 00 | 16 の後に ZERO が照会 | C4 相当 | 00 | 照会終了（ORCA で作った 00006・医師10001 を返す） |
| o4-set-status-awaiting-payment | acceptmodv2 04 | ORCA の受付に送受信状態「03 会計待ち」を付ける | ― | 00 | 送信状態更新終了 |
| r1-cancel-other-day-visit | acceptmodv2 02 | c6 の受付を取消 | ― | K3 | 受付削除終了 |
| r2-resend-after-cancel | acceptmodv2 01 | 取消の後に同じ内容を送る | ― | 00 | 受付登録終了（新しい受付ID 00002。取消した 00001 は使い直さない） |
| m1-medical-after-acceptance | medicalmodv2 01 | 受付のある 00001・内科に中途データ（再診料1行） | ― | 00 | 登録処理終了（Medical_Uid が返る） |
| m2-medical-without-acceptance | medicalmodv2 01 | 受付のない 00002 に中途データ | ― | 00 | 登録処理終了（受付は作られない。m7） |
| m3-medical-resend-same-day | medicalmodv2 01 | m1 と同じ内容でもう一度 | ― | 80 | 既に同日の診療データが登録されています |
| m4-medical-same-day-other-department | medicalmodv2 01 | 同じ患者・同じ日・診療科 02 | ― | 00 | 登録処理終了 |
| m5-medical-patient-not-in-orca | medicalmodv2 01 | ORCA にいない患者番号 | ― | 10 | 患者番号に該当する患者が存在しません |
| m6-inquire-medical-drafts | tmedicalgetv2 | その日の中途データの一覧 | ― | 00 | 処理終了（m1・m2・m4 の3件） |
| m7-list-all-after-medical | acceptlstv2 03 | 中途データの後の全受付の一覧 | ― | 00 | 処理終了（受付は6件のまま） |
| j1-inquire-by-key-json | acceptmodv2 00 | JSON で照会 | ― | 00 | 照会終了（JSON で返る） |

DB を直接書き換えた場面は2つだけ：診療科 02 の追加（画面のシステム管理 1005 の代わり。c5・m4 が使う）と、1つ目の受付の会計時刻の書き込み（画面での会計の確定の代わり。d2〜d6 が使う）。後者は受付の表の1列だけを書いたもので、画面で会計を確定したときの状態とは同じでない（報告 `weborca-mock-comparison.md` の「確かめられなかったこと」）。
