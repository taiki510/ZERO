# 受付一覧の残り：状態の手での戻し、表示名の設定、絞り込み、自動の反映（構造・データ・API）

- 状態：設計（実装の前。#545、M3-16）
- 書いた担当：architect（構造・データ・API）。画面と操作の流れは 14節に `ux-designer` が書き足す
- 関連：ADR-0055（この設計で決めたこと）、ADR-0023（受付・記録・会計連携の連動とロックの順）、ADR-0037（記録がすべて取消された受付。「見直す条件」の手での戻しに 4.5 で答える）、ADR-0031（予約の状態）、ADR-0014（医療機関ごとの設定）、ADR-0036・ADR-0041・ADR-0048（処方の下書きと「診察終了」、処方・病名の取消）、ADR-0035・ADR-0038（会計連携の持ち主と背景の処理）、ADR-0032（開いたままの画面の読み直し）
- 元の設計：`docs/specs/visit-flow.md`（5.1・6.1・7.1・8・10.1節）、`docs/specs/appointments.md`（6.1・6.4節）、`docs/specs/billing-link-m3.md`（14.3・14.13節）、`docs/specs/billing-automation.md`（8.2・8.3節）、`docs/specs/record-corrections.md`（6.6節）、`docs/specs/prescriptions.md`（15.14節）、`docs/specs/diseases.md`（12節）、`docs/specs/preinterview.md`（6.6節）、`docs/specs/tenant-settings.md`
- 改訂：2026-12-17、PR #901 のコード・臨床安全のレビュー（要修正）を受けて、確定と同時の送信の仕事で止める（5.2）、今日の受付だけを戻す（4.2）、受付に残るものを示す口（4.4・5.2）、ADR-0037 の見直し（4.5）、戻した後の取消での予約（4.3）、前の設計の申し送りへの答え（15.3）、危険事象の番号（11節）、受入テストの観点（12.1）を足した
- 改訂：2026-12-17、`ux-designer` が 14節（画面の設計。見本 `design/mocks/rl-*.html`）を書いた。あわせて `experience-design.md` 5.3・13節の Q6 と `ui-writing.md` 6.4・6.5 を直した

## 1. 目的と利用場面

受付一覧（REQ-105）の残りの4つを作る。どれも、その日の受付を全職種が同じ一覧で見て、それぞれがどこまで進んだかを取り違えずに把握するためのもの。

| 場面 | 誰が | いつ・どんな状況で | この設計で扱うこと |
| --- | --- | --- | --- |
| 状態を手で戻す | 医事職員・看護師・医師 | 「診察中」にしたが患者が検査やトイレで席を外した、別の患者の受付で［診察を始める］を押した、記録を確定したが医師が同じ日にもう一度診ることにした（会計に送る前） | 戻せる遷移の表、理由・戻した人・時刻の履歴、会計連携が使う状態の意味を壊さない決まり（4節） |
| 状態の表示名を変える | 管理者 | 開設のときや運用を見直すとき。「予診済み」を「測定済み」と呼ぶ、など | 符号を変えずに表示名だけを医療機関ごとの設定で持つ（6.3） |
| 担当医・状態で絞る | 医師・看護師・医事職員 | 医師が自分の担当の患者だけを見る、医事職員が「診察終了」の行だけを出して会計に送る | 絞り込みの置き場所と、絞り込みに要る項目（3.4、7.1） |
| 他の職員の変更が反映される | 全職種 | 受付一覧を開いたまま、別の端末で診察が始まった・確定された・会計に送られた | 開き直さずに数十秒以内に一覧へ出す方式と、古い画面からの操作の防ぎ方（3.5・3.6） |

- 端末：診療所の受付・診察室・処置室の Windows のノートPC（1366×768）と据え置きの画面（1920×1080）。受付一覧は朝から夕方まで開いたままにする使い方が主（`docs/specs/experience-design.md`）。
- 急いでいるか：受付の窓口と診察室は急ぐ。状態を戻すのはまれな操作で、急ぐ場面でも誤って押されないことを優先する。

## 2. 関連する要求と、この設計で満たす場所

| 要求 | 中身 | 満たす場所 |
| --- | --- | --- |
| REQ-105 の2（後半） | 職員が手で状態を戻すときは、理由が残る | 4節の戻しの表、6.1 の遷移の行（`manual_revert`・理由・`request_id`）、7.2・7.3 |
| REQ-105 の3 | 担当医・状態で絞り込める。医師は自分の担当の患者だけを表示できる | 3.4、7.1 の `viewerStaffId`・行の担当医と状態（絞り込みは画面の中で行う） |
| REQ-105 の4 | 状態の名前を医療機関ごとに変えられる。会計連携が使う状態は消せない | 6.3 の設定 `reception.status_labels`。状態の**種類を足す**ことはこの設計の範囲の外（15節の1） |
| REQ-105 の5 | 他の職員が状態を変えたら、開き直さなくても数十秒以内に一覧に反映される | 3.5、7.1 の `listVersion` と 7.4 の読み直しの口 |
| REQ-105 の6・7 | 会計連携の印、一覧から診察画面へ | 既存（#244・#246・#819）。変えない |
| REQ-301 の1、NFR-027 の3 | 操作の対象の患者を本文で照らす | 7.2 の `patientId` と `expectedSequence` |
| REQ-704 の2 | 監査は中身を持たない | 8.2（理由は遷移の行にだけ残す） |
| NFR-012 の2 | 無操作の自動ロック | 7.4 の読み直しの口は無操作の時刻を進めない |

チケット #545 の受入条件との対応：

| #545 の受入条件 | この設計 |
| --- | --- |
| 職員が理由を付けて状態を戻せる。戻せる遷移は表で決め、会計連携が使う状態の意味を壊さない（ADR-0023） | 4節（表と不変条件）、5.2（会計連携の事実で止める口）、7.2 |
| 担当医・状態で絞り込める | 3.4、7.1 |
| 状態の表示名を設定で変えられる。符号は変えず、会計連携が使う状態は消せない | 6.3。表示名だけを持ち、状態を消す・隠す設定を作らない |
| 他の職員が変えた状態が、開き直さずに数十秒以内に反映される | 3.5、7.4（15秒ごと） |

## 3. 比べた案と選んだもの

### 3.1 戻せる遷移の決め方

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A（採用） | 戻せる組（今の状態 → 戻す先）を表で決め、戻す先はサーバーが決める（一つ前の段へ戻すだけ）。会計連携・処方が状態に結び付けている意味（4.1）を壊す組は表に入れない。「診察終了」から戻すのは、会計連携の側に何も始まっていないときだけ | 状態の意味（4.1 の不変条件）を表の外へ漏らさない。戻す先を利用者に選ばせないので、「受付済み」まで一気に戻して予診の事実と食い違う、のような組み合わせが起きない |
| B | どの状態からも、それより前のどの状態へも戻せる | 「会計待ち」「会計済み」を戻すと、台帳に送信・会計の確定があるのに状態がその前を指す（ADR-0023 の決定3が頼る事実と状態が食い違う）。会計連携と処方の確かめ（Orders は「診察終了」以後に指示を作らせない）が、戻した後の状態で素通りする |
| C | 戻す操作を作らず、取消と作り直しだけにする | REQ-105 の2 を満たさない。記録のある受付は取り消せない（visit-flow.md 6.4） |

### 3.2 会計連携の事実で戻しを止める方法

「診察終了」から戻してよいかは、会計連携の台帳（BillingLink の表）の事実で決まる。Reception は BillingLink を参照できない（ADR-0023 の決定1の依存の向き）。

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A（採用） | Reception が口 `IEncounterRevertBlockers` を定め、BillingLink が実装して DI に登録する（ADR-0023 の決定4の形。`IEncounterRecordPresence` と同じく複数の実装を許す）。登録がなければ起動を止める | 依存の向きを崩さない。同じ関数を一覧の表示（戻せるか）と操作の確かめの両方で使い、表示と確かめが食い違わない |
| B | Reception の遷移の履歴だけで決める（「会計待ちに一度も進んでいない」） | 会計の結果の照会や、確定と同時の送信の仕事（送信の行ができる前）は、受付を「会計待ち」にせずに台帳に行を残すので、履歴だけでは「会計の側で何かが始まった」を見落とす。なお中途データの送信（`billing-medical-data.md` 6節の送信の手順10）は受付を「会計待ち」に進めるので、送った後は 4.2 の表で戻せない（2026-12-17 に実装と受入テストの RL-10 で確かめて直した。前の版は「中途データの送信は会計待ちにしない」と書いていた） |
| C | 既存の `IEncounterBillingStatusSource` の答え（`BillingLinkStatusView`）から推し量る | 一覧の表示のための型で、項目が増え続けている。止める条件が表示の型の組み合わせに散り、BillingLink が自分の台帳の規則を持つ（ADR-0023 の決定6）形から外れる |

### 3.3 状態の表示名の持ち方

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A（採用） | 符号（`accepted` など）は変えず、医療機関ごとの設定 `reception.status_labels`（符号 → 表示名の組）で表示名だけを上書きする。値は Reception の設定の変更の記録（`reception.setting_change`、追記だけ）に持ち、既存の設定の口（`PUT /api/settings/{key}`、`ITenantSettingWriter`）で変える | visit-flow.md 10.1 の見込みどおり。会計連携・FHIR・書き出しは符号だけを使うので、表示名を変えても他のモジュールに何も波及しない。ADR-0014 の「定義は持つモジュール、値は預かる所」の仮の形（BillingLink・Orders と同じ）に合う |
| B | 状態の表（符号・名前・順・使うか）を医療機関ごとに持ち、状態を足す・隠すまでできるようにする | REQ-105 の4 の「足す」まで満たすが、足した状態へ誰がいつ進めるか（REQ-107 の3 の「栄養指導中」など）が決まっていない。会計連携・処方が頼る状態を隠せると、意味が壊れる。この版では作らない（15節の1） |

### 3.4 絞り込みの置き場所

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A（採用） | 一覧の API はその日の受付をすべて返し（今のまま）、担当医・状態の絞り込みは画面の中で行う。「自分の担当」のために、応答に見ている職員の `viewerStaffId` を足す | 一覧はその日の受付だけで件数が小さい（診療所で1日数十〜百数十件）。絞っても監査の単位（`reception.list_viewed`）と自動の反映の版（3.5）が変わらない。見出しの行の件数（会計連携の要対応など。#872）を、絞り込みと関係なく一日分で数えられる（絞り込みで要対応の行が隠れても、件数で気づける） |
| B | API に `attendingPhysician`・`status` の条件を足し、サーバーで絞る | 絞り込みを変えるたびに往復と監査が増える。版を条件ごとに持つことになる。見出しの件数のために、絞らない数を別に返す必要がある |

「医師は自分の担当だけを表示できる」は表示の選び方で、認可ではない（医師は他の医師の担当の受付も見てよい。visit-flow.md 8節の `appointment.manage.view`）。

### 3.5 自動の反映の方式

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A（採用） | 画面が見えている間、15秒ごとに読み直しの口（7.4）を呼ぶ。サーバーは一覧と同じ組み立てから版（`listVersion`。中身の要約値）を作り、画面の持つ版と同じなら中身を返さず（監査なし）、違えば一覧の全体を返す（監査あり）。読み直しの口はセッションの無操作の時刻を進めない | 一覧に出る項目（状態、会計連携、記録・処方・検査の印、資格確認、患者の識別情報の訂正）は5つのモジュールから集まる。版を一覧と同じ組み立てから作るので、何が変わったら知らせるかを並べる必要がない（並べる作りは抜けやすい。lessons）。変わらない間は患者情報を返さないので、監査の行が15秒ごとに積まれない。患者の背景の読み直し（ADR-0032、`patient-background.md` 8節）と同じく、無操作の時刻を進めない口に分ける |
| B | 15秒ごとに一覧の全体を読み直す | 端末ごとに1日約2,000件の `reception.list_viewed` が積まれ、監査の連鎖のロックを15秒ごとに取る。監査で「誰が見たか」を読む意味が薄れる |
| C | サーバーからの押し出し（Server-Sent Events、WebSocket）と PostgreSQL の LISTEN/NOTIFY | 反映は速いが、変わったことを知らせる箇所を5つのモジュールの書き込みのすべてに足す必要があり、抜けると黙って古い一覧が残る。中継機の設定（接続の保持）と接続の数の上限が新しく要る。「数十秒以内」の要求には A で足りる |
| D | 変わったことの印を Reception の表（いまの状態の `updated_at` の最大など）だけで作る | 会計連携の結果・患者の氏名の訂正・検査の印など、Reception の表の外の変化を拾えない |

間隔の15秒はシステムの構成の値で、医療機関の設定にしない（要求は「数十秒以内」で、医療機関ごとに変える理由がない）。

### 3.6 古い画面からの操作の防ぎ方

自動の反映で一覧の行が入れ替わる・状態が変わる間に、利用者が古い表示を見て操作する危険がある（別の患者の行を押す、既に他の職員が進めた受付を戻す）。

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A（採用） | 状態を変える操作の本文に、画面が見た患者（`patientId`）に加えて、見た状態（`fromStatus`）と状態の番号（`expectedSequence`。`encounter_state.last_sequence`）を入れ、サーバーがロックの下で照らす。違えば 409 で何も変えない | 「画面で見た状態から戻す」ことを DB の行で結ぶ（lessons の「操作の対象は比べる版でも結ぶ」）。予約（`appointments.md` の `lastSequence`）と同じ形 |
| B | 患者の照らし（`patientId`）だけ | 同じ患者の同じ受付で、別の職員が先に進めた・戻した後の状態を、古い画面から戻してしまう |

一覧の行を受付ID で組み、並び順や位置で組まない（HZ-010・HZ-108 の既存の対策）。開いているダイアログの対象は、開いたときの受付ID・患者ID・状態の番号で固定し、自動の反映で差し替えない（13節の画面に要る事実）。

## 4. 状態の意味と、手で戻せる遷移

### 4.1 状態の意味（ほかのモジュールが頼っているもの）

状態は受付の進み具合で、記録・会計連携の結果とは別の軸（visit-flow.md 6.5）。ただし、次の意味にほかのモジュールが頼っている（2026-12-17 にコードで確かめた）。手での戻しは、この意味を壊さない組だけにする。

| 状態 | 意味 | 頼っているもの |
| --- | --- | --- |
| `accepted` 受付済み | 受付があり、予診・診察はまだ | Orders（病名・処方・検査・栄養指導の依頼を受ける）、受付の取消 |
| `pre_examined` 予診済み | 予診（`preinterview.record` の中身）を記録した | 同上（ADR-0043） |
| `in_examination` 診察中 | 医師が診察を始めた | 同上。会計連携の会計の確定は受けない（`SettlementOperations`） |
| `examination_finished` 診察終了 | 医師の記録（SOAP）を確定し、確定していない処方の下書きがない（ADR-0036 の決定3） | 会計連携：送ってよい（来院の登録・中途データ・医師の確定と同時の送信・会計の確定）。確定と同時の送信は、背景の処理が記録の確定で「診察終了」になった受付（見つけたときに「会計待ち」「会計済み」に進んでいてもよい。#1061）に仕事（`billing_link.auto_send_request`。`UNIQUE (tenant_id, encounter_id)` で受付ごとに1つ。仕事のある受付はもう見つけない。`billing-automation.md` 8.2・8.3）を作り、仕事の進みで送信が 409 になると `blocked` で終える。Orders：新しい指示を作らない（`PrescriptionsEndpoints`・`LabOrdersEndpoints`・`NutritionRequestsEndpoints`・`DiseasesEndpoints`）。予約：受診済み |
| `awaiting_billing` 会計待ち | 会計連携に送信の操作を台帳に残した | 会計連携（送り直し・照会・訂正の送信）、受付一覧の印 |
| `settled` 会計済み | 会計の確定を記録した | 会計連携の訂正（会計済みの受付には訂正を送らない）、受付の取消（拒む） |
| `cancelled` 取消 | 終わり。ここから先へも前へも動かない | 全モジュール |

Reception 自身も、次の箇所で状態に頼っている（2026-12-17 にコードで確かめた。PR #901 のコードレビューの M2・臨床安全の S4 で漏れを指摘された）。

| 箇所 | 頼っている状態 | 手での戻しで変えること |
| --- | --- | --- |
| 一覧の印 `recordsAllVoided`（記録はすべて取消。`ReceptionEndpoints` の一覧の行） | `examination_finished`・`awaiting_billing`・`settled` のときだけ真 | 4.5。戻した「診察中」にも出す |
| 一覧の印 `prescriptionsAllCancelled`（処方はすべて取消） | `examination_finished`・`awaiting_billing` のときだけ真 | 4.5。戻した「診察中」にも出す |
| 受付の取消での予約の戻し（`EncounterStore.ReturnAppointmentOnCancelAsync`） | 予約が「受診済み」なら、取消の前の状態が `examination_finished`・`awaiting_billing` のときだけ「予約済み」へ戻す | 4.3。戻した「診察中」からの取消でも戻す |
| 受付の取消（`record-corrections.md` 6.6） | `accepted`・`pre_examined`・`in_examination`・`examination_finished` で、生きている記録・処方がなければ取り消せる | 変えない（4.5） |

### 4.2 戻せる遷移の表

どの戻しも、**今日の受付だけ**に限る（受付の診療日が、医療機関の地域の日付（Asia/Tokyo）の今日と同じ）。過去の日の受付は戻せない（409 `revert-not-today`。7.2 の手順5）。

- 理由（PR #901 の臨床安全の S2）：受付一覧とその読み直しの口は今日の受付だけを返し（7.4）、医師の確定と同時の送信も今日の受付だけを送る（過去の日の受付は、送らずに `expired` を残す。`billing-automation.md` 8.3 の4。#1061）。過去の日の受付を「診察中」に戻すと、確定し直すのを忘れたとき、どの職員の一覧にも出ず、会計連携の送信は「診察終了でない」で止まり、日の終わりの見直し（CASE-01-R12。本日の受付がすべて「会計済み」か「取消」か）も今日の受付しか見ないので、足した処方が会計に届かないまま誰も気づかない。今日の受付に限れば、戻したまま残った受付は今日の一覧に「診察中」で出続け、R12 で見つかる。
- 過去の日の受付で処方・病名を出し直す場面（取り違えに別の日に気づいた。`prescriptions.md` 15.14 の2 の (a)）は、この設計では扱わない（15.3）。

| 今の状態 | 戻す先（サーバーが決める） | 戻せる条件（今日の受付であることに加えて） | 要る操作の権限 | 例 |
| --- | --- | --- | --- | --- |
| `pre_examined` | `accepted` | なし | `appointment.manage`（医師・看護師・医事職員） | 予診の記録が別の受付のものだった（予診そのものの取消は `preinterview.md` 6.4 の操作。状態は自動では戻らない。戻しても予診は残る。4.4） |
| `in_examination` | 診察を始める直前の状態（最も新しい `examination_started` の遷移の `from_status`。`accepted` か `pre_examined`） | 受付が一度も `examination_finished` に進んでいない（同じ受付の遷移の履歴に `to_status = 'examination_finished'` の行がない）。医師の記録の確定は必ず受付を「診察終了」に進めるので、これは「この受付に確定した医師の記録がない」と同じ（visit-flow.md 6.1。2件目からの確定は「既に先にいる」） | `appointment.manage` | 別の患者の受付で［診察を始める］を押した。患者が検査で席を外した |
| `examination_finished` | `in_examination` | 会計連携の側に、この受付について何も始まっていない（5.2 の `IEncounterRevertBlockers` が止めない。送信・照会・確定の行と、終わりのない確定と同時の送信の仕事のどれもない） | `record.physician.write`（医師だけ） | 確定した後、会計に送る前に、医師がもう一度診ることにした |
| `accepted`・`awaiting_billing`・`settled`・`cancelled` | 戻せない | ― | ― | 会計待ち・会計済みの後の直しは、記録・処方の訂正と会計連携の訂正の送信（REQ-505、`billing-link-m3.md`）で行う。新しい処方・病名を足す道はこの設計にない（15.3） |

- 戻す先を利用者に選ばせない。本文の `toStatus` は「画面が示した戻す先」で、サーバーが決めた戻す先と違えば 409（7.2）。
- 「診察終了」から戻すのを医師だけにするのは、戻すと処方・検査の指示を新しく作れるようになり、再び「診察終了」に進む道が医師の記録の確定だけだから（下の不変条件3）。医事職員が「医師に戻す」ときは、医師に頼む。
- 戻した受付は、通常の操作で前へ進む（診察を始める、予診を記録する、記録を確定する）。手で前へ進める操作は作らない。
- 「診察終了」から戻した受付を再び「診察終了」へ進めるのは、医師の記録の確定だけ（4.3 の3）。戻した受付の医師の SOAP は既に確定しているので、実際には、確定した記録の訂正（版2。理由が必須。`record-corrections.md`）か、新しい記録の確定になる。処方を足して確定しただけ（処方の確定）では受付は「診察中」に残る（PR #901 の臨床安全の R6）。画面はこのことを示す（13節）。
- 確定と同時の送信（ADR-0038）を有効にした医療機関では、確定から背景の処理の一回りの間隔（`BillingLink:Automation:Tick`。既定30秒）のうちに仕事ができるので、「診察終了」からの戻しは、確定の直後か、仕事が `blocked` などで終わった受付でないと止まる（5.2）。この設計の後も、送った・送る途中の受付で処方・病名を出し直す流れは ZERO の外に残る（15.3）。

### 4.3 戻しても保つ不変条件

1. `awaiting_billing` ⇔ 会計連携の台帳にこの受付の送信の操作がある。`settled` ⇔ 会計の確定がある。手での戻しは、この2つの状態に入らず、ここから出ない。
2. 会計連携の台帳にこの受付の送信・会計の照会・会計の確定の行があるなら、状態は `examination_finished` 以後にある。手での戻しは、この行があるとき「診察終了」から出ない（5.2）。
3. `examination_finished` に入る道は、医師の記録の確定（`record_finalized`）だけで、そのとき処方の下書きが残っていない（ADR-0036 の決定3）。手での戻しは `examination_finished` に入らない。戻した後に作った処方の下書きは、次の確定で確かめられる。
4. `accepted`・`pre_examined` の受付には、確定した医師の記録がない。`in_examination` から戻せるのは、一度も「診察終了」に進んでいない受付だけ（4.2）。
5. 遷移の行は追記だけで、いまの状態は最後の遷移の行き先と DB の複合の外部キーで一致する（visit-flow.md 5.1。変えない）。戻しも遷移の行を1つ足す。

- 予約の「受診済み」（`appointments.md` 6.5）は、「診察終了」から戻しても変えない。「受診済み」は「医師が診て記録を確定した」の意味で、戻しても確定した記録は残るため。再び確定して「診察終了」に進んだときは、既に「受診済み」なので変えない（同 6.5 の「既に `fulfilled` なら変えない」）。`appointments.md` 6.1 が見込んでいた `encounter_reverted` の出来事は足さない（15節の4で同メモを直す）。
- **戻した後に受付を取り消したときの予約**（PR #901 の臨床安全の S4）：戻した後に記録を取消す（`record-corrections.md`）と、生きている記録のない「診察中」の受付は取り消せる（同 6.6）。今の `ReturnAppointmentOnCancelAsync` は、「受診済み」の予約を「予約済み」に戻すのを、取消の前の状態が `examination_finished`・`awaiting_billing` のときだけにしているので、このままでは予約が「受診済み」のまま残り、`appointments.md` 6.2 の不変条件（受診済みは取り消していない受付が結び付いているときだけ）を破る。そこで、**予約が `fulfilled` で、最後の出来事がこの受付なら、取消の前の状態が `in_examination` でも `booked` に戻す**（出来事 `encounter_cancelled`。今の `examination_finished`・`awaiting_billing` と同じ扱い）。`fulfilled` の予約に結び付いた「診察中」の受付は、「診察終了」から戻した受付だけなので、戻しのない受付の扱いは変わらない。`accepted`・`pre_examined` からの取消は今のまま（「診察終了」から戻した受付は「診察中」より前へは戻らない。4.2）。変更は Reception の中だけ（5.3）。
- 医師の確定と同時の送信（ADR-0038、`billing-automation.md`）：背景の処理は、受付ごとに仕事（`auto_send_request`）を1つだけ作り（`UNIQUE (tenant_id, encounter_id)`）、仕事のある受付はもう見つけない（`EncountersWithJobsAsync`）。仕事が送信の前に 409（`encounter-not-finished` など）に当たると `blocked` で終わり、背景の処理はその受付をもう送らない（`billing-automation.md` 8.4）。そこで（PR #901 のコードレビューの M1）：
  - **終わりのない仕事**（`auto_send_request` があり `auto_send_outcome` がない）のある受付は、BillingLink の実装が `BillingActivity` として戻しを止める（5.2）。送信の行がまだなくても止める。これで「戻した後に仕事が 409 で `blocked` に終わり、確定し直しても自動では送られない」は起きない。
  - **仕事がまだない**受付（確定の直後で背景の処理がまだ見つけていない、設定が職員の操作、設定を変える前の確定）を戻し、再び確定すると、新しい `record_finalized` の遷移の時刻で拾われる（`ListRecordFinalizedSinceAsync` は最も新しい時刻を使う。設定を変えた時刻より後の確定に限る）。戻した間は「診察中」なので、背景の処理はロックの後の確かめで仕事を作らない（`DetectAsync`）。
  - **仕事が終わった**受付（`blocked`・`withdrawn`。`expired` は過去の日の仕事で、今日の受付だけを戻すので当たらない。`submitted`・`superseded` は送信の行があるので止まる）を戻して確定し直しても、新しい仕事はできず、自動では送られない（受付ごとに仕事は1つ。今の決まりを変えない）。一覧の会計連携の列は、終わった仕事の結果（自動では送れなかった・自動で送らない）を出したままなので、医事職員は今までどおり手で送る。画面は、戻した受付ではこの仕事の結果が戻す前のものであることを示せる（13節）。
- 「診察を始めた医師と時刻」（visit-flow.md 7.1 の `start-examination` の応答）は、最も新しい `examination_started` の遷移から取る（戻した後にもう一度始めると、行が2つになる）。実装のときに、遷移の行をきっかけ（`cause`）で1つだけ読む箇所を洗い、最も新しい行を読むことを確かめる（12.1 の RL-17）。

### 4.4 戻しが変えないもの（受付に残るもの）

戻しが変えるのは受付の状態だけで、その受付に書いたものは残る（PR #901 の臨床安全の S3）。1節の利用場面（別の患者の受付で診察を始めた、予診の記録が別の受付のものだった）では、戻しは取り違えの後始末の一部にすぎない。

- 残るもの：医師の SOAP の下書き（同じ職員の下書きは受付ごとに1つ。visit-flow.md 6.3）と確定した記録、処方・検査の指示・病名・栄養指導の依頼の下書きと確定したもの、予診の確定版。
- 戻しはこれらを破棄・取消しない。自動で破棄・取消すと、正しい患者の受付で書いた途中のものまで消しうるうえ、記録・処方・病名の取消は書き手と理由が要る操作（ADR-0037・ADR-0041・ADR-0048）で、戻した職員（看護師・医事職員もありうる）が代わりに行えない。
- 代わりに、戻す前と戻した後に、その受付に残るものの種類と件数を示す（`IEncounterOpenWork`。5.2、7.1・7.2）。画面は、残るものがあれば、片付けは別の操作（下書きの破棄・記録の取消・処方の取消・病名の取消・予診の取消）であることと、その道を示す（13節）。看護師・医事職員が医師の書いている最中の「診察中」を戻す場面も、同じ件数で気づける。
- 危険事象：HZ-158（11節）。

### 4.5 記録がすべて取消された受付の戻し（ADR-0037 の「見直す条件」への答え）

ADR-0037 は「見直す条件」に「受付の手での戻しを作るとき（記録がすべて取消された受付を戻す流れと、取消の規則を合わせて見直す）」を挙げている。見直した結果は次のとおり（ADR-0055 の決定6）。

1. 記録がすべて取消された「診察終了」の受付も、4.2 の条件（今日の受付、会計連携が止めない、医師）を満たせば「診察中」へ戻せる。止めない理由：別の患者の記録を取消した後、この受付の患者が実際に来ていて処方・病名が要る場面（`prescriptions.md` 15.14 の2）は、戻さないと出し直せないため。ADR-0037 の決定3（状態は記録の取消で自動では変えない。受付の取消は生きている記録・処方がなければ許す）は変えない。手での戻しは、職員が理由を付けて行う別の操作である。
2. 戻した「診察中」の受付でも、一覧の印 `recordsAllVoided`・`prescriptionsAllCancelled` を出す。条件を「状態が `examination_finished`・`awaiting_billing`（・`settled`）」から「同じ状態、**または**状態が `in_examination` で、この受付が一度 `examination_finished` に進んだことがある（遷移の履歴に `to_status = 'examination_finished'` の行がある）」に広げる。戻したことのない「診察中」の受付の印は今のまま出ない（診察の途中で処方を取消した受付に「処方はすべて取消」を出して、診察の途中の画面を騒がせない）。印が戻しで消えると、記録のない普通の「診察中」に見え、取り違えの後始末の途中であることが分からなくなるため（PR #901 のコードレビューの M2）。
3. 受付の取消の規則（`record-corrections.md` 6.6）は変えない。戻した「診察中」の受付も、生きている記録・処方がなければ取り消せ、あれば 409 `encounter-has-records`。「診察終了」のときと同じ答えになる。予約は 4.3 のとおり「予約済み」へ戻す。
4. 書き直し（ADR-0037 の決定4。正しい患者の受付で、取消した記録を写して作る）の規則は変えない。

## 5. モジュールと責任

### 5.1 置き場所

すべて Reception（スキーマ `reception`）に置く。依存の向き（ADR-0023 の決定1）は変えない。

| 責任 | 置き場所 |
| --- | --- |
| 戻しの表（4.2）・不変条件の確かめ・遷移の行・監査 | Reception |
| 会計連携の事実で戻しを止める | Reception が口 `IEncounterRevertBlockers` を定め、BillingLink が実装する |
| 受付に残るもの（下書き・確定したもの・予診）の種類と件数を示す | Reception が口 `IEncounterOpenWork` を定め、Records と Orders が実装する（4.4） |
| 戻した受付の印の条件（4.5）、戻した後の取消での予約の戻し（4.3） | Reception（一覧の組み立てと `EncounterStore.ReturnAppointmentOnCancelAsync`） |
| 状態の表示名の設定の定義・検証・変更の記録 | Reception（`reception.setting_change`。`ITenantSettingWriter`。#874 が取り込まれていれば `ITenantSettingListing` も） |
| 設定を変える口（`PUT /api/settings/{key}`） | Access の仮の置き場所（既存。変えない） |
| 一覧の版・読み直しの口 | Reception |
| 画面の絞り込み・15秒ごとの読み直し | 画面（`web/src/reception`） |

### 5.2 公開する型と口（Reception）

```csharp
/// 手での戻しを止める理由（Reception が定め、右のモジュールが実装する。ADR-0023 の決定4）。
public enum EncounterRevertBlocker
{
    /// 会計連携の側で、この受付の送信・会計の照会・会計の確定のどれかが始まっている、または終わりのない確定と同時の送信の仕事がある。
    BillingActivity,
}

/// 受付を手で戻してよいかを、右のモジュールが自分の事実で答える口。複数の実装を許す（すべての答えを合わせる）。
/// 一覧の表示（戻せるか）と、戻す操作のロックの下の確かめの両方で同じ実装を呼ぶ。
public interface IEncounterRevertBlockers
{
    /// 止める受付だけを返す（止めない受付は辞書に入れない）。作業の単位のトランザクションの中で呼ぶ。ロックは取らない。
    Task<IReadOnlyDictionary<EncounterId, EncounterRevertBlocker>> GetAsync(
        IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken);
}
```

- BillingLink の実装の規則：受付について、送信（来院の登録・中途データ。世代と結果を問わない）の行、会計の結果の照会・確定の行、**終わり（`auto_send_outcome`）のない確定と同時の送信の仕事（`auto_send_request`）**のどれかが1件でもあれば `BillingActivity`。終わった仕事（`blocked`・`withdrawn`・`expired`）だけでは止めない（4.3。送られた仕事 `submitted`・`superseded` は送信の行で止まる）。患者の対応（患者ごと）と受付の結び付け（`visit_link`）だけでは止めない（結び付けは対応づけで、会計の側の進みではない）。「未送信（同じ日・同じ診療科は別の受付で送信済み）」の受付は、この受付の行がないので止めない。
  - 中途データの送信の行で止める分かれは、守りとして残すが、今の API では通らない：中途データを送ると受付は「会計待ち」に進み（`billing-medical-data.md` 6節の送信の手順10）、「会計待ち」は 4.2 の表で戻せない（400 `revert-not-defined`。古い画面からは 409 `encounter-status-changed`）ので、「診察終了」のまま中途データの行がある受付は作れない。そのため、この分かれを通す試験はない（RL-10 は、送った後が「会計待ち」で戻せないことを確かめる）。中途データの送信が受付を進めない形に変わるときは、この分かれの試験を足す。
- 仕事の行を足す背景の処理（`DetectAsync`）も、受付の行をロックしてから状態が「診察終了」かを確かめて足す（2026-12-17 にコードで確かめた）。そのため、戻しの確かめの後・遷移を書く前に仕事ができることはなく、先に仕事ができていれば戻しが止まる（RL-12）。
- 受付の結び付けだけでは止めないことの残りの危険（レセコンが受付の持ち主の形 `receipt_system` で、医事職員がレセコンの側で入力を始めていても ZERO からは見えない）は HZ-160（11節）。
- 止める条件は、状態によらず同じ（「診察中」以前の受付には上の行が今の規則ではできない）。Reception は、どの戻しでもこの口を呼ぶ。
- 起動時の確かめ：`IEncounterRevertBlockers` の実装が1つもなければ起動を止める（visit-flow.md 4.1 の「起動を止める」口に足す）。BillingLink の実装が登録されていることを試験で確かめる。
- ロックとの関係：戻す操作は、受付の行をロックした後にこの口を呼ぶ。会計連携の行を足す操作（送信・中途データ・照会・確定・背景の処理）は、どれも行を足す前に受付の行をロックする（ADR-0023 の決定5。2026-12-17 に `BillingOperations`・`MedicalDataOperations`・`SettlementOperations`・`CorrectionOperations`・`ReceiptVisitOperations`・`BillingAutomationWorker` で、行を足す前に `IEncounterProgress.LockAsync` を呼んでいることを grep で確かめた）。そのため、確かめた後・遷移を書く前に会計連携の行が足されることはない。この前提を同時の試験で確かめる（RL-12）。
- `IEncounterProgress` には足さない（戻しは状態を持つ Reception の中の操作で、他のモジュールが呼ぶ連動ではない）。

`EncounterSummary` は変えない。

受付に残るものを示す口（4.4）：

```csharp
/// 受付に残る記録・指示の状態（下書きか、確定して取消していないものか）。
public enum EncounterOpenWorkState { Draft, Finalized }

/// 受付に残るものの種類ごとの件数。中身・患者の値は持たない。
/// Kind は実装が数える種類の符号（例：clinical_record・preinterview・prescription・lab_order・disease・nutrition_request）。
public sealed record EncounterOpenWorkItem(string Kind, EncounterOpenWorkState State, int Count);

/// 受付に残るもの（破棄していない下書き、確定して取消していないもの、取消していない予診）を、右のモジュールが自分の事実で答える口。
/// Reception が定め、Records と Orders が実装する（ADR-0023 の決定4の形。複数の実装を許し、すべての答えを合わせる）。
public interface IEncounterOpenWork
{
    /// 件数が1以上の項目だけを返す。作業の単位のトランザクションの中で呼ぶ。ロックは取らない。
    Task<IReadOnlyList<EncounterOpenWorkItem>> GetAsync(EncounterId encounter, CancellationToken cancellationToken);
}
```

- Records の実装：医師の記録（破棄していない確定前の下書き＝版1と訂正の下書き、取消していない確定した記録）と予診（取消していない確定版）。Orders の実装：Orders が持つ指示の種類ごと（処方・検査の指示・病名・栄養指導の依頼。下書きを持つ種類は下書きと、確定して取消していないもの）。種類の一覧は実装のときに各モジュールの表で洗い、受入テストで種類ごとに1件ずつ当てる（RL-25）。
- 既存の `IEncounterRecordPresence`（生きている記録の有無と種類。受付の取消が使う）は変えない。こちらは件数と下書きか確定かを分けて返す、表示のための口で、取消の判定には使わない（判定を2つの口に分けない）。
- 呼ぶのは1件の受付の応答（7.1）と戻しの応答（7.2）だけで、一覧の行ごとには呼ばない（一覧の組み立てを重くしない）。
- 起動時の確かめ：Records と Orders の実装が登録されていることを試験で確かめる（RL-21）。実装が1つもなければ起動を止める。

### 5.3 Reception の中の変更（他のモジュールに見えないもの）

- 一覧の印 `recordsAllVoided`・`prescriptionsAllCancelled` の状態の条件を広げる（4.5 の2）。「一度 `examination_finished` に進んだことがある」は Reception の遷移の行で決める（他のモジュールを呼ばない）。
- `EncounterStore.ReturnAppointmentOnCancelAsync` の、「受診済み」の予約を戻す条件に `in_examination` を足す（4.3）。`appointments.md` 6.4 の手順3 と `record-corrections.md` 6.6 の予約の箇条に注を足す（15.2）。

## 6. データモデル

共通の決まり（医療機関の分離、`tenant_id` を先頭にした一意制約、外部キーの動作、DB の `now()`、職員の列は `ICurrentUser` から）は visit-flow.md 5節のとおり。

### 6.1 `reception.encounter_status_change` に足すもの（移行 1本）

| 変更 | 中身 |
| --- | --- |
| `cause` の CHECK | `'manual_revert'` を足す |
| 列 `request_id uuid NULL` | 手での戻しの二重送信の鍵。`CHECK ((cause = 'manual_revert') = (request_id IS NOT NULL))` |
| 一意の索引 | `UNIQUE (tenant_id, changed_by, request_id) WHERE request_id IS NOT NULL`（名前 `ux_encounter_status_change_manual_request`） |
| 理由の CHECK（`ck_encounter_status_change_reason`）を置き換える | `(cause IN ('cancelled','manual_revert') AND reason IS NOT NULL AND char_length(btrim(reason)) BETWEEN 1 AND 200) OR (cause NOT IN ('cancelled','manual_revert') AND reason IS NULL)`。`cause` は非NULL なので左右の項が NULL にならない |
| 戻しの組の CHECK（新しく `ck_encounter_status_change_manual_revert`） | `cause <> 'manual_revert' OR (from_status IS NOT NULL AND (from_status, to_status) IN (('pre_examined','accepted'), ('in_examination','accepted'), ('in_examination','pre_examined'), ('examination_finished','in_examination')))`。`from_status IS NOT NULL` を明示する（NULL の行で `IN` が NULL になり CHECK を素通りするため。lessons） |
| 戻しの主体の CHECK | 既存の `ck_encounter_status_change_system_cause`（`changed_by_kind = 'staff' OR cause = 'billing_submitted'`）で、戻しは職員だけになる。変えない |
| 出どころの CHECK（`ck_encounter_status_change_source`） | 変えない（`manual_revert` は `source_id` が NULL） |

- 4.2 の「戻せる条件」（一度も「診察終了」に進んでいない、会計連携の事実がない）と「戻す先は最も新しい `examination_started` の `from_status`」はアプリ（Reception）で確かめる。DB は組の形だけを守る。
- `zero_app` の権限は変えない（SELECT・INSERT）。表の性格（確定版・保存期間あり）も変えない。
- 既存の行は `cause` が `manual_revert` でないので、足す CHECK をすべて満たす。移行の後に `VALIDATE` 済みの制約として足してよい（空の DB と架空データの入った DB の両方に当てる。12.2）。

### 6.2 いまの状態（`reception.encounter_state`）

変えない。戻しも「遷移の行を足す → `last_sequence + 1` と `status` を更新」の同じ手順（visit-flow.md 5.1）。`last_sequence` を一覧と1件の受付の応答で `statusSequence` として返す（7.1）。

### 6.3 状態の表示名の設定

設定のキー：`reception.status_labels`

| 項目 | 値 |
| --- | --- |
| 区分 | `Operation`（運用の選択。安全設定の差の一覧には載せない） |
| 値の型 | 符号 → 表示名の組（JSON のオブジェクト）。上書きする符号だけを持つ。例：`{"pre_examined":"測定済み"}` |
| 既定値 | `{}`（すべて既定の名前。visit-flow.md 5.1 の表の「名前」と会計済み） |
| 読めないときの値 | 既定値（`{}`）。表示名は安全に関わる判断に使わないので、最後に有効だった値は使わない。出どころ `failSafe` を一覧の応答に返す（7.1 の `statusLabelsSource`） |
| 変えられる人 | `settings.update`（今の REQ-701 の表では管理者だけ。ほかの設定と同じ口） |

検証（保存のときにすべて確かめ、1つでも外れたら 400。値は変わらない）：

1. キーは状態の符号（`accepted`・`pre_examined`・`in_examination`・`examination_finished`・`awaiting_billing`・`settled`・`cancelled`）のどれか。知らない符号・重複したキーは拒む。
2. 表示名は文字列で、前後の空白を除いて1〜10文字（`char_length`）。改行・制御文字（Unicode の Cc・Cf）を含まない。NFC に正規化して保存する。
3. 上書きした後の7つの表示名（有効な名前）がすべて違う。
4. どの表示名も、**ほかの状態**の既定の名前と同じでない（例：「受付済み」を「診察中」と呼ぶ、は拒む。医療機関を移った職員や手引きが既定の名前で読むときの取り違えを防ぐ）。
5. JSON の厳格な変換（未知の形・数・入れ子を拒む。`tenant-settings.md` 4.2）。
6. どの表示名も、ほかの状態の既定の名前・有効な名前を含まない・それらに含まれない（14.9。画面の止めは補助で、API を直接呼ぶ経路でも止めるため。14.14 の頼み1）。
7. どの表示名も、絞り込みの組の名前「予診待ち」「診察待ち」と同じでない（14.3。14.14 の頼み1）。

- 状態を消す・隠す・足す設定は作らない。会計連携が使う状態（受付済み・診察終了・会計待ち・会計済み）は、この設計では名前を変えられるだけで、消す道がない（REQ-105 の4 の「消せない」）。
- 表示名は画面だけが使う。符号は API・DB・書き出し・FHIR（`FhirConversion`）・監査で今のまま使い、表示名を写さない。
- `tenant-settings.md` 4.2 の値の型の一覧に「文字列」はない。表示名は取り違えると危ない値ではないので、短い文字列の組として持つ（同 4.2 の「小さな組」の中の値に、上の検証つきの文字列を許す）。ADR-0055 の決定4に書く。

表 `reception.setting_change`（設定の変更の記録。追記だけで、キーごとに最も新しい `revision` がいまの値。`billing_link.setting_change` と同じ形）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `key` | `text` | 非NULL、`CHECK (key ~ '^reception\.[a-z0-9_.]{1,100}$')` |
| `revision` | `bigint` | 非NULL、`CHECK (revision >= 1)`、`UNIQUE (tenant_id, key, revision)` |
| `old_value` | `jsonb` | 前の値（既定値からなら NULL） |
| `value` | `jsonb` | 新しい値（既定値に戻したなら NULL） |
| `reason` | `text` | 非NULL、`CHECK (char_length(btrim(reason)) BETWEEN 1 AND 500)` |
| `changed_by` | `uuid` | 非NULL（`UserId`） |
| `changed_at` | `timestamptz` | 非NULL、既定 `now()` |

- 性格：確定版（`billing_link.setting_change`・`care.setting_change` と同じ）。`zero_app` は SELECT・INSERT だけ。関門のファイル（`DatabasePrivilegeRules.cs`）と権限の一覧（`DatabasePrivilegeManifest.cs`）に足すので、実装の PR に `gate-change-approved` と独立レビューが要る。
- 書き込みは同時の2人の保存を `UNIQUE (tenant_id, key, revision)` で1件にし、負けた方は 409（`expectedRevision` の食い違いと同じ。`tenant-settings.md` 9節）。
- 監査：`settings.changed`（既存の符号。対象は `reception.setting_change` の `id`。中身・理由は監査に入れない）。

## 7. API

共通の決まり（判定の順、ProblemDetails、偽造リクエスト対策、本文の `patientId` の照らし、別の医療機関は 404）は visit-flow.md 7節のとおり。

### 7.1 受付一覧と1件の受付に足す項目

`GET /api/encounters?serviceDate=`（既存）の応答に足す：

| 項目 | 中身 |
| --- | --- |
| `listVersion` | 一覧の版（7.4）。文字列 |
| `statusLabels` | 7つの符号すべての有効な表示名（`{"accepted":"受付済み", …}`）。設定で上書きしたものと既定を合わせたもの |
| `statusLabelsSource` | `stored`・`default`・`failSafe`（`tenant-settings.md` 4.4） |
| `viewerStaffId` | 一覧を読んだ職員の `StaffId`（「自分の担当」の絞り込み用。`ICurrentUser.StaffId`） |
| 行の `statusSequence` | `encounter_state.last_sequence` |
| 行の `revert` | 戻せるときの中身、戻せないとき `null`：`{ "to": "<戻す先の符号>", "operation": "appointment.manage" か "record.physician.write", "blockedBy": null か "billingActivity" }`。表（4.2）で戻せない状態・条件（今日の受付、一度も「診察終了」に進んでいない）を満たさないときは `null`。会計連携が止めるときは `blockedBy` に値を入れて返す（画面が「会計の側で始まっているので戻せない」と示せるように）。`operation` は見ている職員が持つかどうかに関係なく、その戻しに要る権限を返す（画面は自分の権限で押せるかを決める。守りはサーバーの 403） |
| 行の `lastManualRevert` | 最後の遷移が手での戻しのとき：`{ "at": <時刻>, "by": { "staffId", "displayName" }, "from": "<戻す前の符号>" }`。それ以外は `null`。理由は返さない（7.3 の履歴で読む） |
| 行の `manualRevertCount` | この受付の手での戻しの数（`cause = 'manual_revert'` の遷移の行の数）。確定し直して `lastManualRevert` が `null` に戻った後も残る。医事職員が、「診察終了」から戻されて処方などが足された受付を、確定し直した後も一覧で見分けるため（PR #901 の臨床安全の R5。HZ-160） |
| 行の `recordsAllVoided`・`prescriptionsAllCancelled`（既存） | 条件を広げる（4.5 の2）：戻した「診察中」の受付にも出す |

`GET /api/encounters/{encounterId}`（既存。日付を問わない）の応答に、`statusSequence`、`revert`（上と同じ形。今日の受付でなければ `null`）、`manualRevertCount`、`everExaminationFinished`、`statusLabels`・`statusLabelsSource`（上と同じ。RL-15 が1件の応答にも求める）と、次の `openWork` を足す。診察画面の見出しから戻すとき・一覧から戻すダイアログを開くときに使う。

| 項目 | 中身 |
| --- | --- |
| `statusSequence`・`revert`・`manualRevertCount` | 一覧の行と同じ（上の表）。`revert` は今日の受付でなければ `null` |
| `statusLabels`・`statusLabelsSource` | 一覧の応答と同じ値・同じ作り方（7.5 の口とも同じ関数。RL-15 が一覧・1件・履歴（7.3）のすべてに求める） |
| `everExaminationFinished` | 真偽。この受付が一度「診察終了」に進んだことがある（遷移の履歴に `to_status = 'examination_finished'` の行がある）とき真。4.5 の2 の一覧の印の条件と同じ定義で、Reception の遷移の行だけで決める（他のモジュールを呼ばない。5.3）。`revert` が `null` でも（今日でない受付・戻せない状態でも）返す。患者情報ではない。画面が戻した受付の知らせ（14.8）の条件 A を、記録が生きているかに頼らずに決めるために使う（PR #903 の臨床安全の S2） |
| `openWork` | `revert` が `null` でないときだけ、受付に残るもの（4.4）：`[{ "kind": "prescription", "state": "draft", "count": 1 }, …]`（件数が1以上の項目だけ。`IEncounterOpenWork` のすべての実装の答えを合わせたもの）。`revert` が `null` のときは `null`（戻せない受付のために他のモジュールを呼ばない）。種類と件数だけで、中身・患者の値・書き手を返さない（予診の中身を読めない医事職員にも、種類と件数だけなら示してよい。受付の取消の 409 の `remainingRecordKinds` と同じ考え） |

- 一覧の行には `openWork` を足さない（行ごとに他のモジュールを呼ばない。5.2）。戻すダイアログは、開くときに1件の受付の応答を読んで示す（13節）。

- 足した項目に患者の識別情報はない。`patients.md` 5節の「`OpenAsync` なしで識別情報を返してよい口」の表は変えない（受付一覧の行は既にある。lessons）。
- `revert` の `blockedBy` は一覧を組み立てたときの事実で、ロックを取っていない。操作の確かめはロックの下でやり直す（7.2 の手順7・8）。

### 7.2 状態を手で戻す

`POST /api/encounters/{encounterId}/status-reverts`

- 操作の権限（端点）：`appointment.manage` か `record.physician.write` のどちらか（`RequireAnyOperation`）。どちらも持たなければ 403。
- 本文：

```json
{
  "requestId": "uuid",
  "patientId": "uuid",
  "fromStatus": "examination_finished",
  "toStatus": "in_examination",
  "expectedSequence": 4,
  "reason": "1〜200文字"
}
```

- 手順（1つのトランザクション）：
  1. 入力の検査（400）：知らない項目がない、`requestId`・`patientId` が UUID、`fromStatus`・`toStatus` が状態の符号、`expectedSequence` が1以上の整数、`reason` が前後の空白（全角の空白を含む）を除いて1〜200文字で制御文字を含まない（取消の理由と同じ部品 `EncounterCancellationReasons` の規則）。400 では何も書かない（拒否の記録も積まない。受付を読む前の入力の誤り）。`fromStatus` が 4.2 の表で戻せる状態でない、または `toStatus` がその状態の戻す先になりうる値でない（`in_examination` の戻す先は `accepted`・`pre_examined` のどちらか）なら 400 `revert-not-defined`。
  2. 表で `fromStatus` の戻しに要る権限（4.2）を職員が持つかを確かめる。持たなければ 403 `revert-not-permitted`。拒否の記録（`authorization.denied`）を残す。患者IDは記録に入れない（受付を読む前の判定。既存の拒否の記録の扱い）。
  3. `IEncounterProgress.LockAsync` で受付の行をロックする。見えなければ 404（別の医療機関も同じ本文）。
  4. 受付の患者と `patientId` が違えば 409 `record-context-mismatch`（何も書かない）。
  5. 同じ職員の同じ `requestId` の遷移の行があれば：同じ受付・同じ `fromStatus`・`toStatus`・同じ理由（正規化した後）なら、その行といまの状態を 200 で返す（何も足さない）。違えば 409 `request-id-reused`。ロックの後に確かめる（visit-flow.md 6.0）。送り直しは日付の確かめ（下の 5a）より先に照らす（日をまたいだ送り直しでも、1回目が保存されていれば同じ結果を返す）。
  5a. 受付の診療日が医療機関の地域の日付（Asia/Tokyo。DB の時刻から決める）の今日でなければ 409 `revert-not-today`（4.2）。
  6. いまの状態が `fromStatus` と違う、または `last_sequence` が `expectedSequence` と違えば 409 `encounter-status-changed`（本文にいまの状態の符号と `statusSequence` だけを入れる。患者の識別情報を入れない）。
  7. サーバーが戻す先を決める（4.2）。`in_examination` から戻すとき、遷移の履歴に `to_status = 'examination_finished'` の行があれば 409 `revert-not-allowed`。決めた戻す先が `toStatus` と違えば 409 `revert-target-changed`（画面が示した戻す先と違う。いまの戻す先を本文に入れる）。取消の受付は、手順1（`cancelled` は戻せない状態で 400）と手順6（いまの状態が `fromStatus` と違う）で止まる。
  8. `IEncounterRevertBlockers` のすべての実装を呼び、どれかが止めれば 409 `revert-blocked-by-billing`（`blockedBy` を本文に入れる）。
  9. 遷移の行（`cause = 'manual_revert'`、理由、`request_id`、`changed_by` は今の職員）を足し、いまの状態の行を更新する。
  10. 監査 `reception.status_reverted`（8.2）を積み、コミットする。監査が書けなければ、遷移の行もいまの状態の更新も残さない（ADR-0012。9節の最後の行。RL-26）。
- 応答 200：`{ "encounterId", "status", "statusSequence", "revertedAt", "revertedBy": { "staffId", "displayName" }, "openWork": [...] }`。`openWork` は 7.1 と同じ形で、戻した後に受付に残るもの（コミットの前に同じトランザクションで読む。送り直しの 200 でも読み直して返す）。患者の識別情報は返さない。
- 結果が分からない（503 `commit-outcome-unknown`）ときは、画面は同じ `requestId` と同じ本文で送り直す。1回目が保存されていれば手順5で 200 になる。
- 同じ `requestId` を別の受付に送ると 409 `request-id-reused`（手順5。鍵は職員ごとで、受付ごとではない）。

### 7.3 状態の履歴を読む

`GET /api/encounters/{encounterId}/status-history`

- 操作の権限：`appointment.manage.view`。
- 応答：受付ID、`patientId`、遷移の行の並び（番号の順）：`sequence`、`fromStatus`、`toStatus`、`cause`、`changedAt`、`changedBy`（職員なら `{ staffId, displayName }`、自動なら `{ kind: "system" }`）、`reason`（`cancelled`・`manual_revert` のときだけ。それ以外は `null`）。応答に `statusLabels`・`statusLabelsSource`（7.1 と同じ。RL-15）。
- 患者の識別情報は返さない（画面は開いている患者の帯で示す）。理由は自由記述なので、監査 `reception.status_history_viewed`（患者ID必須）を積んでコミットした後に返す。
- 別の医療機関・存在しない受付は 404（同じ本文）。

### 7.4 一覧の版と、自動の読み直しの口

一覧の版 `listVersion`：一覧の応答の中身（`serviceDate`・`statusLabels`・`statusLabelsSource`・`viewerStaffId`・`items`。`serverNow` と `listVersion` 自身は除く）を、一覧の応答と同じ直列化で JSON にし、SHA-256 の要約値を base64url（パディングなし）にした文字列。一覧の組み立て（`ListAsync` の中身）を1つの関数に分け、一覧の口と読み直しの口の両方がそれを使う。版のための別の組み立てを作らない（項目を足したときに版が漏れないため）。

`GET /api/encounters/refresh?serviceDate=&knownVersion=`

- 操作の権限：`appointment.manage.view`（一覧と同じ）。
- セッションの無操作の時刻を進めない（`DoesNotExtendSessionMetadata`。`patient-background.md` 8節の読み直しの口と同じ）。ロック中のセッションは、ほかの業務の口と同じく拒まれる。
- `serviceDate` は一覧と同じ規則（今日だけ）。`knownVersion` は任意（なければ必ず中身を返す）。
- 中身が `knownVersion` と同じ：`{ "changed": false, "listVersion", "serverNow" }`。患者情報を返さないので監査を積まない。
- 違う：一覧と同じ応答に `"changed": true` を足して返す。監査 `reception.list_refreshed`（`reception.list_viewed` と同じ扱い。患者IDなし）を積んでコミットした後に返す。
- 読み直しの口は、人が開く一覧の口と同じ範囲の中身を同じ権限で返すだけなので、患者の背景の読み直しのような「人の口で開いた印」（`openToken`）は求めない（一覧には「開いた患者」の前提がない）。
- 画面の使い方（13節に事実として書き、14節で `ux-designer` が決める）：一覧が見えている間（`document.visibilityState === 'visible'`、セッションがロックしていない）、前の読みから15秒ごとに呼ぶ。タブが見えるようになったとき、前の読みから15秒以上たっていればすぐ呼ぶ。自分が状態を変える操作をした後は、人の口（`GET /api/encounters`）で読み直す。

性能：版を作るために、変わらない間も一覧を組み立てる（受付・患者の帯・職員・会計連携・記録・処方・検査・資格確認の読み）。1日百数十件・端末10台・15秒ごとで、1秒に1回弱の組み立てになる。架空のデータで測る（12.2 の4）。重ければ、見直す条件（ADR-0055）に従って、版を Reception の表だけで先に絞る形などを検討する。

### 7.5 状態の表示名を読む口

`GET /api/reception/status-labels`（14.9、14.14 の頼み2）

- 操作の権限：認証だけ（`appointment.manage.view` を問わない。管理栄養士の画面・診察画面・会計連携の画面など、受付一覧を開かない経路も同じ名前で読むため）。ロック中のセッションは、ほかの業務の口と同じく拒まれる。
- 応答：`{ "statusLabels": {7つの符号すべての有効な名前}, "statusLabelsSource": "stored" | "default" | "failSafe" }`。7.1 の一覧の応答の同名の項目と同じ値・同じ作り方（組み立ては1つの関数にして、一覧の口とこの口の両方が使う）。
- 呼んだ職員の医療機関の設定だけから作る。別の医療機関の名前を返さない。患者の識別情報を返さないので、監査を積まない。
- 画面は、ログインの直後とロックを解いた後に1回読み、一覧の応答の `statusLabels` が届いたらその値で差し替える（14.9）。

## 8. 権限・監査・ログ

### 8.1 権限

既存の操作だけを使い、`PermissionTable` は変えない。

| 操作 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 管理者 | 使う API |
| --- | --- | --- | --- | --- | --- | --- |
| `appointment.manage` | ○ | ○ | × | ○ | × | 予診済み・診察中からの戻し |
| `record.physician.write`（医師だけ） | ○ | × | × | × | × | 診察終了からの戻し |
| `appointment.manage.view` | ○ | ○ | × | ○ | × | 一覧、読み直し、1件、履歴 |
| 認証だけ（操作の権限を問わない） | ○ | ○ | ○ | ○ | ○ | 状態の表示名の読み（7.5。患者情報なし） |
| `settings.update` | × | × | × | × | ○ | 表示名の設定 |

### 8.2 監査（`AuditAction` に足す）

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `reception.status_reverted` | 必須（受付の行から） | `encounter_status_change` | 手での戻し（7.2） |
| `reception.status_history_viewed` | 必須（受付の行から） | `encounter` | 履歴の読み（7.3） |
| `reception.list_refreshed` | なし | なし | 読み直しの口が中身を返したとき（7.4）。変わらないときは積まない |

- 戻しを既存の `reception.status_changed` にせず別の符号にするのは、監査を読む人が手での戻しだけを拾えるようにするため。理由は監査に入れない（REQ-704 の2）。遷移の行の `reason` に残る。
- 設定の変更は既存の `settings.changed`。

### 8.3 ログ

- アプリのログに出すのは、相関ID・操作の種類・受付ID・結果の符号だけ。理由・表示名・患者の値を出さない。例外の文言にも入れない（visit-flow.md 9.3）。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 権限のない職種が戻す（看護師・医事職員が「診察終了」から戻す、管理栄養士が戻す） | 403。拒否の記録 |
| 入力の誤り（理由が空・空白だけ（全角の空白を含む）・201文字・制御文字、`requestId`・`patientId` が UUID でない、`expectedSequence` が0以下、知らない項目、状態の符号でない値） | 400。何も書かない（拒否の記録も積まない。7.2 の手順1。RL-27） |
| 別の医療機関の受付ID | 404（存在しない ID と同じ本文） |
| 過去の日の受付を戻す（診察画面の見出しから、日をまたいで開いたままの一覧から） | 409 `revert-not-today`。何も書かない。1件の受付の応答と一覧の `revert` は `null`（4.2、7.2 の手順5a。HZ-159。RL-22）。同じ `requestId` の送り直しは、1回目が保存されていれば日をまたいでも 200 |
| 古い画面から別の患者の受付を戻す | 409 `record-context-mismatch`。何も書かない |
| 他の職員が先に進めた・戻した受付を、古い画面から戻す | 409 `encounter-status-changed`。画面は一覧を読み直す |
| 二度押し・結果が分からない後の送り直し | 同じ `requestId` で1回分だけ。2回目は 200 で同じ結果 |
| 同じ `requestId` を別の受付・別の中身に使う | 409 `request-id-reused` |
| 確定した記録のある「診察中」を「受付済み」に戻す | 409 `revert-not-allowed` |
| 会計に送った・会計の照会を始めた受付を「診察終了」から戻す | 409 `revert-blocked-by-billing`。画面は記録・処方の訂正と会計連携の訂正の道を示す |
| 確定と同時の送信の仕事があり、まだ送信の行がない受付（持ち主 `receipt_system` で結び付けを待つ、一回りの前）を「診察終了」から戻す | 409 `revert-blocked-by-billing`（終わりのない仕事は止める。4.3、5.2。HZ-157。RL-10）。戻せば仕事が 409 で `blocked` に終わり、確定し直しても自動で送られなくなるため |
| 仕事が終わった（`blocked`・`withdrawn`）受付を戻して確定し直す | 戻せる。新しい仕事はできず、自動では送られない（今の決まり。受付ごとに仕事は1つ）。一覧の会計連携の列は終わった仕事の結果を出したままで、医事職員が手で送る（4.3。RL-17） |
| 受付に下書き・確定した記録・予診・指示が残ったまま戻す（別の患者の受付で診察を始めた、など） | 戻しは通す。何も破棄・取消しない。戻しの応答と1件の受付の応答の `openWork` に種類と件数を返し、画面が片付けの道（下書きの破棄、記録・処方・病名・予診の取消）を示す（4.4、13節。HZ-158。RL-25） |
| 記録がすべて取消された・処方がすべて取消された「診察終了」の受付を戻す | 戻せる（4.2 の条件を満たせば）。戻した「診察中」にも一覧の印 `recordsAllVoided`・`prescriptionsAllCancelled` を出す。受付の取消は生きている記録・処方がなければ通る（4.5。RL-23） |
| 戻した後に記録を取消し、受付を取り消す（予約から作った受付） | 予約は `encounter_cancelled` で「予約済み」へ戻る（4.3。HZ-161。RL-24）。食い違いの監査は積まれない |
| 「診察終了」から戻した後、記録を確定し直さずに置く（処方だけ確定した、など） | 受付は今日の一覧に「診察中」で残り、行の `lastManualRevert` で戻したことが分かる。会計連携の送信は「診察終了でない」で止まる。日の終わりの見直し（CASE-01-R12）で見つかる（4.2 の注。HZ-159） |
| 戻すのと同時に会計に送る（職員の送信・医師の確定と同時の送信）、背景の処理が仕事を作る | 受付の行のロックで1件ずつ。先に戻せば送信は「診察終了でない」で止まり（既存の 409 `encounter-not-finished` など）、背景の処理はロックの後の確かめで仕事を作らない。先に送れば戻しは `encounter-status-changed`（会計待ちに進んでいる）か `revert-blocked-by-billing`。先に仕事ができれば戻しは `revert-blocked-by-billing`（RL-12） |
| 戻すのと同時に医師が記録を確定する | 受付の行のロックで1件ずつ。先に確定すれば戻しは `encounter-status-changed` |
| 戻した後、処方の下書きを残したまま記録を確定する | 既存の 409 `open-prescription-drafts`（ADR-0036）。戻しで処方の守りは弱まらない |
| 表示名の設定が規則に外れる（重複、ほかの状態の既定の名前、長すぎる、改行） | 400。値は変わらない |
| 表示名の保存値が読めない（DB を直接書き換えた、規則が狭まった） | 既定の名前で表示し、`statusLabelsSource: failSafe`。ログにキーと医療機関IDだけ |
| 読み直しの口が失敗する（通信の途絶、503） | 画面は前の一覧を出したまま、最後に読めた時刻を示す（13節）。次の間隔でまた呼ぶ |
| 読み直しの口だけを呼び続ける | 無操作の時刻が進まないので、自動ロックと失効は人の操作がないかぎり来る |
| 監査に書けない | 業務の書き込みも取り消す（ADR-0012）。戻しなら遷移の行もいまの状態の更新も残らず、表示名の設定なら `reception.setting_change` の行が残らない（RL-26） |

## 10. 書き出し・取り込み（ADR-0028）

- 書き出しの形の版を1つ上げる（今は 17。#874・#887 も上げるので、取り込みの順で番号を決める。15.1）。実装では、先に取り込まれた #539（版19）・#910（版20）の次の**版21**にした（`tenant-export.md` 5.3 の版の履歴）。
- `reception.encounter_status_change` の行に `requestId`（`manual_revert` だけ）を足す。古い版のファイルは `requestId` なしで読む（`manual_revert` の行を持たない）。
- 取り込みの確かめ（`ReceptionPortability`）：
  - 遷移の組の一覧（`Transitions`）に、4.2 の4つの戻しの組（`cause = manual_revert`）と、戻した後に通常の操作で進む組（既にある組で足りることを確かめる：`accepted → in_examination`、`pre_examined → in_examination`、`in_examination → examination_finished` など）を足す。
  - `manual_revert` の行の理由・`requestId` がある、`requestId` が職員ごとに重ならない（DB の索引でも止まる）。
  - 業務の道と同じ確かめ（lessons の「書き出しが元の境界の守りを迂回しない」。7.2 の手順5a・7・8 を1つずつ写す）：
    - 日付（手順5a）：`manual_revert` の行の `changed_at` の日（Asia/Tokyo）が、その受付の診療日と同じ。
    - 戻せる条件（手順7）：`in_examination` からの戻しの前に `examination_finished` の行がない、`in_examination` からの戻す先がその前の最も新しい `examination_started` の `from_status` と同じ。
    - 会計連携（手順8）：`examination_finished` からの戻しは、BillingLink の取り込みで、(1) 戻しの時刻より前にその受付の送信・照会・確定の行がない、(2) 戻しの時刻より前に見つけた（`detectedAt`）確定と同時の送信の仕事が、戻しの時刻の時点で終わっていない（終わり `auto_send_outcome` がない、または `decidedAt` が戻しの時刻より後）ことがない。BillingLink の取り込みの確かめに足す（BillingLink は Reception の取り込みの後に入る。戻しの時刻は、`IPortableEncounterCheck` に「診察終了から戻した遷移（`cause = manual_revert` で `from_status = examination_finished`）のすべて」を読むメソッドを足して受け取る。`GetBillingSubmittedTransitionsAsync` と同じ形）。外れたら、どちらもファイル全体を拒む。
  - 戻しの職員の時点の権限（`PortableStaffUse`）：`pre_examined`・`in_examination` からは `appointment.manage`、`examination_finished` からは `record.physician.write`。
- `reception.setting_change` を書き出しの項目に足す（`billing_link.setting_change` と同じ扱い。取り込みでは 6.3 の検証を値に当て、通らない行はファイル全体を拒む）。
- 往復の試験を1本置く（戻しの行・設定の行を含む医療機関を書き出して取り込み、同じになる）。

## 11. 臨床上の危険事象

`docs/requirements/hazards.md` の HZ-101〜199（受付・診療録・会計連携の流れ）に、HZ-157〜166 として足した（この PR。最初の版の仮の名前 H-1〜H-6 と、PR #901 のレビューで見つかった新しいもの。2026-12-17 に並行の PR のブランチを `git grep` し、HZ-157 以降を使っていないことを確かめた）。「確かめている試験」は受入テストの PR で、試験の名前が決まってから `qa` か `analyst` が書き入れる。

| ID | 最初の版の仮 | 起こりうること | 害 | この設計の対策 |
| --- | --- | --- | --- | --- |
| HZ-157 | H-1 | 会計連携の側で何かが始まった後（送信・照会・確定、確定と同時の送信の仕事）に「診察終了」から戻し、医師が処方を足したが、会計には前の内容のまま。または仕事が戻しで `blocked` に終わり、確定し直しても自動で送られない | 会計の漏れ、患者に渡す薬と会計の食い違い | 会計連携の行と終わりのない仕事があれば戻さない（5.2、4.3 の2。RL-10・RL-12）。直しは訂正の道（REQ-505） |
| HZ-158 | （S3） | 状態を戻せば取り違えが片付いたと思い、別の患者のつもりで書いた下書き（SOAP・処方・検査・病名）・予診・指示が受付に残る。後でこの受付の患者を診るときに、そのまま確定する・読む。戻すと一覧の印（記録・処方はすべて取消）が消え、後始末の途中と分からない | 別の人の薬・病名・測定値がこの患者のものになる（HZ-131 の型） | 戻しは何も破棄・取消しないことを決め、戻す前と後に残るものの種類と件数を示し、片付けの道を示す（4.4、5.2 の `IEncounterOpenWork`、13節。RL-25）。印は戻した「診察中」にも出す（4.5 の2。RL-23） |
| HZ-159 | （S2・R6） | 過去の日の受付を戻し、確定し直すのを忘れて、どの一覧にも出ない「診察中」のまま残る。今日の受付でも、処方だけ確定して記録を確定し直さず「診察中」に残る | 足した処方・病名が会計に届かず、誰も気づかない | 戻せるのは今日の受付だけ（4.2、7.2 の手順5a。RL-22）。今日の受付は一覧に「診察中」と戻しの印で残り、日の終わりの見直し（R12）で見つかる。「診察終了」へは記録の確定（訂正の版2か新しい記録）だけで進むことを画面で示す（4.2 の注、13節） |
| HZ-160 | （R5） | レセコンが受付の持ち主の形（`receipt_system`）で、医事職員がレセコンの側で入力を始めた受付を、結び付けだけでは止めないので医師が戻し、処方を足す。確定し直すと `lastManualRevert` が消え、医事職員は戻されて足されたことに気づかない | レセコンの入力と ZERO の処方の食い違い、会計の漏れ | 行の `manualRevertCount` を確定し直した後も返す（7.1）。画面で戻したことがある受付を見分けさせる（14節）。残り：レセコンの側の入力は ZERO から見えない（対策の限界） |
| HZ-161 | （S4） | 戻した後に記録を取消して受付を取り消し、予約が「受診済み」のまま残る | 来ていない予約が受診済みに見え、取り直し・来院せずの判断を誤る（M5 の抽出は受付で判定するので安全な側） | 戻した「診察中」からの取消でも、予約が `fulfilled` で最後の出来事がこの受付なら「予約済み」へ戻す（4.3、5.3。RL-24・RL-13） |
| HZ-162 | H-2 | 古い一覧から、別の患者の行を戻す・先に進んだ受付を戻す | 別の患者の受付の状態が変わり、診察の順番・会計の判断を誤る | `patientId`・`fromStatus`・`expectedSequence` をロックの下で照らす（3.6、7.2。RL-07・RL-08） |
| HZ-163 | H-3 | 確定した記録のある受付が「受付済み」に戻り、まだ診ていないと読まれる | 同じ患者を二度診る、記録があるのに取り消そうとする | 一度も「診察終了」に進んでいない受付だけを戻す（4.2、4.3 の4。RL-04） |
| HZ-164 | H-4（R1） | 表示名を変えて、ある状態を別の状態の名前か、それに近い名前（「会計待ち」を「会計済」と呼ぶ）で呼ぶ | 「会計待ち」と「会計済み」・「診察終了」の取り違え、送る・送らないの誤り、未収の見落とし | 有効な名前の重複と、ほかの状態の既定の名前を拒む（6.3 の3・4。RL-15）。近い名前は、設定の画面で7つの名前を並べて確かめさせる（14節で決める） |
| HZ-165 | H-5（R3） | 自動の反映が止まっているのに気づかず、古い状態を見て動く。読み直しと操作の後の読み直しが重なり、古い応答が新しい一覧を上書きする | 診察・会計の順番の誤り、「戻したのに戻っていない」と読んで二度目の操作 | 最後に読めた時刻を示し、頼んだ順の番号で古い応答を捨てる（13節）。操作はサーバーで照らすので、古い表示からの書き込みは 409 |
| HZ-166 | H-6（R4） | 絞り込みで要対応の行（会計連携の失敗・不明、記録の取消）や患者が隠れる。共用の端末で前の職員の絞り込みが引き継がれ、絞られていることに気づかない | 対応の漏れ、待っている患者の見落とし（HZ-112 の型） | 見出しの件数は絞り込みと関係なく一日分で数える（3.4。#872 の見出しの件数を保つ）。利用者が替わったとき・ロックを解いたときに絞り込みを既定に戻すか、絞り込み中であることの見せ方を 14節で決める（13節） |

既存の行で、この設計が答えを出すもの（`hazards.md` をこの PR で直した。15.3 の表）：HZ-109（手での戻しの対策）、HZ-115（戻した後の処方の確かめ）、HZ-127（戻した後に増えた病名の版）、HZ-129（会計済みからは戻さない）、HZ-142・HZ-152・HZ-153（出し直し・付け直しのうち、この設計で満たす分と満たさない分）。

## 12. どう確かめるか

### 12.1 受入テストの観点（実装より先にテスト担当が書く。`tests/Zero.Api.Tests/Reception/` の下、`Issue545…`）

| ID | 確かめること | 受入条件 |
| --- | --- | --- |
| RL-01 | 表の4つの戻し（予診済み→受付済み、診察中→受付済み、診察中→予診済み、診察終了→診察中）がそれぞれ通り、遷移の行に `manual_revert`・理由・戻した職員・DB の時刻・`request_id` が残り、いまの状態と `statusSequence` が変わる。一覧の行の `lastManualRevert` に戻した時刻・職員・戻す前の状態が出て、`manualRevertCount` が増える。「診察終了」から戻して確定し直すと `lastManualRevert` は `null` に戻り、`manualRevertCount` は残る | REQ-105 の2。HZ-160 |
| RL-02 | 会計待ち・会計済み・取消・受付済みからの戻しは 400 `revert-not-defined`。表にない組（診察終了→受付済み など）は 400 | 表 |
| RL-03 | 診察中の戻す先が、診察を始める直前の状態になる（受付済みから始めた受付は受付済み、予診済みから始めた受付は予診済み）。違う `toStatus` は 409 `revert-target-changed` | 4.2 |
| RL-04 | 一度「診察終了」に進んだ後に戻した「診察中」は、さらに受付済み・予診済みへは戻せない（409 `revert-not-allowed`） | 4.3 の4 |
| RL-05 | 権限：看護師・医事職員は予診済み・診察中から戻せる。診察終了からは医師だけ（看護師・医事職員は 403 `revert-not-permitted`、拒否の記録が残る）。管理栄養士・管理者は 403 | 8.1 |
| RL-06 | 別の医療機関の受付ID は 404 で、存在しない ID と本文が1バイトも違わない | 分離 |
| RL-07 | `patientId` が受付の患者と違うと 409 `record-context-mismatch`、何も書かれない（同じ医療機関の別の患者で試す） | 取り違え |
| RL-08 | `fromStatus` か `expectedSequence` がいまと違うと 409 `encounter-status-changed`、何も書かれない。本文に患者の識別情報がない | 古い画面 |
| RL-09 | 同じ `requestId` の送り直しは 200 で同じ結果、遷移の行は1つ。同じ `requestId` を別の受付・別の理由で送ると 409 `request-id-reused`。同じ `requestId` を2つ同時に送っても行は1つで、両方が同じ結果 | 冪等 |
| RL-10 | 会計連携に送信（来院の登録）・会計の照会・会計の確定のどれかがある受付は「診察終了」から戻せない（409 `revert-blocked-by-billing`、何も書かれない）。**確定と同時の送信の仕事があって送信の行がまだない受付**（持ち主 `receipt_system` で結び付けを待つ形と、仕事を作った直後の形の両方）も戻せない。中途データを送った受付は「会計待ち」に進む（`billing-medical-data.md` 6節の送信の手順10）ので、表にない組の 400 `revert-not-defined` と、古い画面が「診察終了」と思って送った戻しの 409 `encounter-status-changed` で止まり、何も書かれない（5.2 の中途データの分かれは今の API では通らない）。仕事が終わった受付（`blocked`・`withdrawn`）、「未送信（同じ日・同じ診療科は別の受付で送信済み）」、受付の結び付けだけの受付は戻せる。それぞれの場面で一覧の `revert.blockedBy` が操作の答えと同じ | 4.3 の2、5.2。HZ-157 |
| RL-11 | 戻した後：処方・検査の指示を作れる。処方の下書きを残したまま記録を確定すると 409 `open-prescription-drafts`。下書きを確定してから記録を確定すると「診察終了」に進み、予約は「受診済み」のまま変わらない | 4.3 の3、予約 |
| RL-12 | 同時：戻しと会計連携の送信（職員の送信と、医師の確定と同時の送信の背景の処理の仕事の作成・送信）を同時に流し、どちらの順でも「会計の行か終わりのない仕事があるのに状態が診察中」にならず、仕事が戻しのせいで `blocked` に終わらない。戻しと記録の確定を同時に流しても、状態と遷移の行が食い違わない | 5.2 のロック。HZ-157 |
| RL-13 | 主な防御を順番を変えて確かめる（`design-and-verification.md` 3.5）：乱数（種を固定して試験に書く）で、予約からの受付・予約なしの受付・予診・診察開始・確定・戻し・送信・背景の処理の一回り・会計の確定・処方の下書きの作成と確定・記録の取消・処方の取消・受付の取消・別の医療機関の職員の読みを並べ、操作ごとに「4.3 の不変条件1〜4」「いまの状態 = 最後の遷移の行き先」「終わりのない仕事のある受付は診察終了以後」「予約の `fulfilled`・`arrived` には取り消していない受付が結び付く（`appointments.md` 6.2 の1(c)）」「別の医療機関の行が見えない」を確かめる。落ちたら種と操作の列（種類と順番だけ）を出す | 不変条件。HZ-157・HZ-161・HZ-163 |
| RL-14 | DB：実行用の利用者で、`manual_revert` の行を理由なし・`request_id` なし・表にない組・`from_status` が NULL・職員でない主体で直接足すと CHECK で拒まれる。UPDATE・DELETE は権限で拒まれる。`reception.setting_change` も UPDATE・DELETE が拒まれる | DB の守り |
| RL-15 | 表示名：上書きが一覧・1件・履歴の `statusLabels` に出る。符号は変わらない（一覧の `status`、FHIR の状態、書き出しの符号）。知らない符号、0文字・11文字、改行、制御文字、重複、ほかの状態の既定の名前、を 400 で拒み、値が変わらない。管理者以外は 403。`expectedRevision` の食い違いは 409。保存値が壊れていると既定の名前と `failSafe`。ほかの状態の既定の名前・有効な名前を含む・含まれる名前（6.3 の6）と、絞り込みの組の名前「予診待ち」「診察待ち」（6.3 の7）も 400 | REQ-105 の4 |
| RL-16 | 版と読み直し：状態の変化・会計連携の結果・患者の氏名の訂正・処方の印・表示名の変更のそれぞれで `listVersion` が変わる。変わらないとき読み直しの口は `changed: false` で患者情報を返さず監査を積まない。変わったときは一覧と同じ中身と `reception.list_refreshed` を積む。読み直しの口はセッションの無操作の時刻を進めない（呼び続けても、無操作の期限で失効する）。ロック中は拒まれる。今日でない `serviceDate` は 400。管理栄養士・管理者は 403（読み直しの口は新しい口なので、口ごとに置く）。戻し・`manualRevertCount` の変化・印 `recordsAllVoided` の変化でも版が変わる | REQ-105 の5。HZ-165 |
| RL-17 | 戻した後にもう一度診察を始めたとき、`start-examination` の応答の医師と時刻が最も新しい開始の行のものになる。確定と同時の送信の仕事が**まだない**受付を戻して再び確定すると、背景の処理が新しい確定の時刻で拾って仕事を作る（戻した間の一回りでは作らない）。仕事が**終わった**（`blocked`）受付を戻して再び確定しても、新しい仕事はできず、一覧の会計連携の列は終わった仕事の結果のまま（手で送れる） | 4.3 |
| RL-18 | 履歴：番号の順に遷移が並び、取消と戻しの理由が出る。別の医療機関の受付は 404。管理栄養士・管理者は 403。`reception.status_history_viewed` が患者ID つきで残る。応答に患者の識別情報がない | 7.3 |
| RL-19 | 一覧の行の `revert` が、操作の確かめ（7.2）と同じ答えになる（戻せる・戻せない・会計連携で止まる、の各場面で、`revert` が示す戻す先で送ると通り、`null` の行で送ると 409 か 400） | 表示と確かめの一致 |
| RL-20 | 書き出し：戻しの行と設定の行を含む医療機関の往復。表の外の組、「診察終了」の後の「診察中」からの戻し、理由のない戻し、診療日と違う日の戻し、送信の行か終わりのない仕事がある時点の「診察終了」からの戻し、規則に外れた表示名を入れたファイルは取り込み全体を拒む | 10節 |
| RL-21 | 起動：`IEncounterRevertBlockers`・`IEncounterOpenWork` の実装がないと起動しない。`IEncounterRevertBlockers` は BillingLink の実装、`IEncounterOpenWork` は Records・Orders・Documents（#550。種類 `document`。下書きと、取消していない確定した文書を数える）の実装が登録されている | 5.2 |
| RL-22 | 今日の受付だけ：前の日の受付（予診済み・診察中・診察終了のそれぞれ）を戻すと 409 `revert-not-today`、何も書かれない。1件の受付の応答の `revert` が `null`。前の日に保存された戻しを同じ `requestId`・同じ本文で今日送り直すと 200 で同じ結果（手順5が5aより先）。日付は DB の時刻の Asia/Tokyo で決まる（UTC の日付と違う 0〜9時の時刻で確かめる） | 4.2。HZ-159 |
| RL-23 | 記録がすべて取消された「診察終了」の受付、処方がすべて取消された「診察終了」の受付を戻せ、戻した「診察中」の一覧の行に `recordsAllVoided`・`prescriptionsAllCancelled` が出る。戻したことのない「診察中」の受付で処方をすべて取消しても `prescriptionsAllCancelled` は出ない。1件の受付の応答の `everExaminationFinished` は、「診察終了」から戻した「診察中」（記録をすべて取消した後も）で真、戻したことのない「診察中」・診察の前や途中で戻した受付で偽（`revert` が `null` の受付でも返る。他のモジュールの状態に頼らない）。戻した後、生きている記録・処方がなければ受付を取り消せ、あれば 409 `encounter-has-records` | 4.5（ADR-0037 の見直し）。HZ-158 |
| RL-24 | 予約：予約から作った受付で記録を確定（予約は受診済み）→ 戻し → 記録の取消 → 受付の取消、で予約が `encounter_cancelled` の出来事で「予約済み」に戻り、`reception.appointment_inconsistency_detected` が積まれない。戻しのない「受付済み」「診察中」の受付の取消での予約の扱いは今のまま（`arrived` から戻す） | 4.3、5.3。HZ-161 |
| RL-25 | 受付に残るもの：種類ごと（医師の記録の下書き・確定した記録・予診・処方の下書きと確定・検査の指示・病名・栄養指導の依頼。実装で洗った種類のすべて）に1件ずつ置き、1件の受付の応答と戻しの応答の `openWork` に種類・下書きか確定か・件数が出る。破棄・取消したもの、同じ患者の別の受付のもの、同じ医療機関の別の患者のものは数えない。戻しの前後で下書き・記録・指示・予診の行が1つも変わらない（破棄・取消されない）。`openWork` に中身・患者の値・書き手がない。`revert` が `null` のとき `openWork` も `null` | 4.4。HZ-158 |
| RL-26 | 途中で止まった：監査（`reception.status_reverted`）を書けないようにすると、戻しは失敗し、遷移の行もいまの状態の更新も残らない（`statusSequence` が変わらない）。同じ `requestId` で送り直すと（監査が書けるようにした後）1回だけ戻る。表示名の設定で監査（`settings.changed`）を書けないと、`reception.setting_change` の行が残らない | 7.2 の手順10、ADR-0012 |
| RL-27 | 入力が不正：理由が空・空白だけ（全角の空白を含む）・201文字・制御文字を含む、`requestId`・`patientId` が UUID でない、`expectedSequence` が0・負、知らない項目、`fromStatus`・`toStatus` が状態の符号でない、のそれぞれが 400 で、遷移の行・拒否の記録・監査のどれも書かれない | 7.2 の手順1 |
| RL-28 | 監査の中身：戻し1回につき `reception.status_reverted` が1件、患者ID は受付の行の患者、対象は足した遷移の行の ID。監査の行とアプリのログ（試験で捕まえた出力）に理由の文字列が入らない。送り直しの 200 は遷移の行を足さない | 8.2・8.3、REQ-704 の2 |
| RL-29 | 表示名を読む口（7.5）：認証していないと 401、ロック中は拒まれる。管理栄養士・管理者を含む、操作の権限が違う職員のどれでも 200 で7つの名前と `statusLabelsSource` を返す。別の医療機関の設定を上書きしても、この医療機関の応答にその名前が混ざらない（2つの医療機関で別の名前を設定して確かめる）。保存値が壊れていると既定の名前と `failSafe`。応答に患者の識別情報がなく、監査を積まない。一覧の応答の `statusLabels`・`statusLabelsSource` と同じ値を返す | 7.5、8.1。分離 |

失敗の場合（`definition-of-done.md` の5項目）と RL の対応：

| 失敗の場合 | RL |
| --- | --- |
| 権限がない | RL-05（戻し）、RL-15（表示名）、RL-16（読み直し）、RL-18（履歴）、RL-29（表示名の読み。未認証・ロック中） |
| 入力が不正 | RL-02（戻せない組）、RL-27（戻しの本文）、RL-15（表示名）、RL-16（今日でない `serviceDate`） |
| 他の患者のデータを指定した | RL-07（同じ医療機関の別の患者）、RL-06（別の医療機関）、RL-29（別の医療機関の名前が混ざらない）、RL-25（別の受付・別の患者のものを数えない） |
| 二重に送った | RL-09（送り直し・同時の2つ）、RL-22（日をまたいだ送り直し）、RL-15（`expectedRevision` の食い違い） |
| 途中で止まった | RL-26（監査が書けない）、RL-12（同時の操作で状態と行が食い違わない） |

画面の試験（`web/src`・`web/e2e`）の観点は、14節の画面の設計が決まってから `qa` が足す。少なくとも次を入れる：自動の反映で行が増えても選んだ行（受付ID）が変わらない、戻すダイアログを開いたまま読み直しが入っても対象が変わらない、409 `encounter-status-changed` を受けたら一覧を読み直して知らせる、読み直しが続けて失敗すると最後に読めた時刻が出る、絞り込んでも見出しの要対応の件数が一日分のまま、15秒ごとの読み直しと操作の後の読み直しが逆の順に届いても新しい一覧が古い応答で上書きされない（HZ-165）、戻すダイアログが `openWork` の種類と件数と片付けの道を出す（HZ-158）、利用者が替わった後の絞り込みの扱い（14節で決めたとおり。HZ-166）、10字の表示名を7つとも入れても患者を見分ける列が覆われない（14節。PR #901 の臨床安全の R2）。

### 12.2 実装の後に動かして確かめること（実装の PR の「確かめたこと」に書く）

1. 架空データでアプリを起動し、2つのブラウザ（医師と医事職員）で受付一覧を開いたまま、片方で診察を始める・確定する・戻す。もう片方が15秒前後で開き直さずに変わることを見る。
2. 戻すダイアログを開いたまま、もう片方で同じ受付を進め、戻すと 409 になり一覧が読み直されることを見る。
3. 移行を、空の DB と架空データの入った DB（M3 の受付・遷移が入ったもの）の両方に当てる。
4. 架空の受付 150件・端末10台を模して読み直しの口を15秒ごとに呼び、応答時間と DB の負荷を測る（7.4 の性能）。
5. 読み直しの口だけを呼び続けたセッションが、無操作の期限で失効することを確かめる。

## 13. 画面に要る事実（画面の設計は書かない。14節で `ux-designer` が書く）

- 一覧の行は `encounterId` で組む。自動の反映は行を足す・状態を変える・並びを変えることがある（受付時刻の順は変わらないが、行が足される）。
- 戻せるかは行の `revert`（7.1）。`blockedBy` があるときは押せないことと理由を示せる。要る権限は `revert.operation`。自分の権限はセッションの `permissions`。
- 戻す操作に要る入力：理由（1〜200文字、必須）。本文の `fromStatus`・`toStatus`・`expectedSequence`・`patientId` はダイアログを開いたときの行の値で固定する。
- 409 の種類と画面に要る扱い：`encounter-status-changed`・`revert-target-changed`（一覧を読み直して、変わったことを知らせる）、`revert-not-allowed`・`revert-blocked-by-billing`（戻せない理由と、訂正の道）、`revert-not-today`（過去の日の受付は戻せないこと。診察画面の見出しから開いたときに起きうる）、`record-context-mismatch`（患者を開き直す）。
- 戻せるのは今日の受付だけ（4.2。PR #901 の臨床安全の S2）。過去の日の受付は、1件の受付の応答の `revert` が `null` になる。過去の日の受付の処方・病名の出し直しは ZERO の外での対応のまま（15.3）。
- 戻しは受付に書いたものを変えない（4.4。S3）。戻すダイアログを開くときに1件の受付の応答の `openWork` を読み、残るもの（種類・下書きか確定か・件数）を示せる。戻した後も、戻しの応答の `openWork` で示せる。残るものがあれば、片付けは別の操作（下書きの破棄、記録・処方・病名・予診の取消。`record-corrections.md`・`prescriptions.md` 15節・`diseases.md` 15節・`preinterview.md` 6.4）で、戻しでは片付かないことと、その道を示せる。理由に取り違えを書いた戻しで特に要る。
- 記録がすべて取消された・処方がすべて取消された受付は、戻した「診察中」でも一覧の印が出る（4.5。M2）。戻しで印が消えて、後始末の途中であることが見えなくならない。
- 「診察終了」から戻した受付を「診察終了」に進めるのは、医師の記録の確定（訂正の版2か新しい記録）だけで、処方の確定では進まない（4.2 の注。R6）。戻した受付の診察画面で、記録を確定し直すまで会計に送れないことを示せる。
- 確定と同時の送信の仕事が終わった（`blocked`・`withdrawn`）受付を戻して確定し直すと、一覧の会計連携の列は戻す前の仕事の結果のまま出る（4.3）。医事職員が手で送ることを示せる。
- 戻した受付の印：行の `lastManualRevert`（戻した時刻・職員・戻す前の状態）。理由は履歴（7.3）で読む。確定し直して `lastManualRevert` が `null` になった後も、`manualRevertCount` が1以上なら戻したことがある受付と分かる（R5。HZ-160）。
- 一覧の応答の順（R3。HZ-165）：15秒ごとの読み直しと、操作の後の人の口の読み直しが重なると、古い応答が後から届きうる。画面は頼んだ順の番号を持ち、後に頼んだ応答を受け取った後は、先に頼んだ応答を捨てる（応答の `serverNow` や `listVersion` の大小では順を決めない。版は要約値で順を持たない）。
- 状態の表示名は `statusLabels` から引く。表示名をコードに書かない（`web/src/reception/format.ts` の `statusLabels` は既定の名前の写しになる。一覧の応答の値を優先する）。ほかの画面（診察画面の見出し、会計連携の画面、管理栄養士の一覧）も同じ値を使う。どこで読むか（一覧の応答か、別の口を足すか）は 14節の画面の設計で決め、別の口が要るなら構造の側に相談する（16節の3）。
- 絞り込み：担当医（行の `attendingPhysician.staffId`）、自分の担当（`viewerStaffId`）、状態（`status`）。絞り込みは画面の中だけで、API は一日分を返す。見出しの件数は絞り込みと関係なく数えられる。
- 自動の反映：7.4 の画面の使い方。最後に読めた時刻の基準は応答の `serverNow`。
- PM の申し送り（#545 のコメント）：体験の設計の Q6（医事職員が「送る行」を出す手段。会計連携の列で「未送信（同じ日・同じ診療科は別の受付で送信済み）」（`billing.sameDayVisitSubmittedElsewhere`）・「前回は届かなかった」（`billing.previousAttemptNotDelivered`）を見分けられること）と、PR #872 の推奨の1〜7（状態の列の幅、印の区切り、行の段数、性別の置き場所、留める列の通し試験、読み直しの後のフォーカス、HZ-010 の記載）は、14節の画面の設計で扱う。データの側で足すものはない（必要なら 16節の3 と同じく相談する）。

## 14. 画面

書いた担当：`ux-designer`（2026-12-17。ADR-0047 の画面の設計）。14.1〜14.14 が画面の設計。下の「決めてほしいこと」の1〜4 への答えは 14.13 にまとめた。

画面の設計で決めてほしいこと（PR #901 の臨床安全のレビューの推奨。構造の側の申し送り）：

1. 表示名の近い名前（R1。HZ-164）：API は完全一致（重複・ほかの状態の既定の名前）しか拒まない（6.3 の3・4）。「会計待ち」を「会計済」と呼ぶような1字違いの名前は通る。設定の画面で、変える前後の名前と、ほかの6つの状態の有効な名前を並べて確かめさせる。ほかの状態の既定の名前を含む・含まれる名前も拒むべきと判断したら、6.3 の検証に足すので構造の側に相談する（API の 400 の規則の変更になる）。
2. 長い表示名で患者を見分ける列が覆われないか（R2）：表示名は最長10字で、既定の名前（4字前後）より長くなりうる。状態の列は右の端に留めて、患者を見分ける列を覆わないかを測っている（HZ-010 の S2・M1、HZ-146）が、その測りは既定の名前で行っている。10字の名前を7つとも入れた場合（最も押し出すデータ）の置き方を決め、画面の試験で測る（12.1 の画面の試験の観点）。
3. 共用の端末での絞り込み（R4。HZ-166）：絞り込み（担当医・自分の担当・状態）を利用者が替わったとき・ロックを解いたときに既定に戻すか、絞り込み中であることを一覧の見出しに出すかを決める。見出しの件数（会計連携の要対応、#872）は絞り込みと関係なく一日分で数える（3.4）が、隠れた患者の行そのものは数えない。
4. 13節の事実（戻すダイアログの `openWork` と片付けの道、`revert-not-today`、`manualRevertCount` の見せ方、記録の確定し直しの示し、古い応答を捨てる順の番号）の見せ方。

### 14.1 体験の設計のどこに当たるか

| 足すもの | 体験の設計（`experience-design.md`） | 重さ |
| --- | --- | --- |
| 状態・担当医の絞り込み | 5.3 の絞り込みの行（「後から足すものの置き場」の1行目）。13節の Q6 に答える | 器の置き場のとおり |
| 自動の反映 | 5.3 の見出しの行の「何時時点の内容」の横（置き場の2行目） | 器の置き場のとおり |
| 状態を戻す | 5.3 の選んだ行の帯（置き場は帯の右上。14.6）と、5.2 の診察画面の見出しの行 | 器の中の置き場を足す |
| 戻した受付の印 | 5.3 の状態の列の2段目（列は足さない） | 器の置き場のとおり |
| 状態の名前の設定 | 3.2 の「設定（管理者）」の画面。読み物の型（4節）。設定の画面は今ないので、この節で最初の面を決める | 新しい面 |
| 状態の履歴 | 選んだ行の帯から開く読むだけの窓 | 新しい窓 |

見本（`design/mocks/`。架空のデータだけ、外部から何も読まない。値は `visual/tokens.css`）：

| ファイル | 場面 | 確かめた大きさ |
| --- | --- | --- |
| `rl-reception.html` | 医事職員、11:40。状態の［診察終了］で絞り、会計連携の列で送る行を見分ける（Q6）。選んだ行は「診察終了」から戻して確定し直した受付 | 1366×768、1920×1080 |
| `rl-revert.html` | 医師、10:42。担当医「自分の担当」で絞った一覧から、「診察終了」の受付を「診察中」に戻す窓（理由を入れている途中） | 1366×768、1920×1080 |
| `rl-exam.html` | 別の医師（架空 三郎）、11:20。`rl-revert.html` の受付を「診察終了」から戻し、確定した記録を取消した後の「診察中」を診察画面で開いた状態。X.記録の上の戻した受付の知らせ（14.8 の条件 A） | 1366×768、1920×1080 |
| `rl-settings.html` | 管理者。受付の状態の名前の設定（近い名前の誤りを出した状態） | 1366×768、1920×1080 |
| `rl.css` | 3つの見本が足す見た目（`visual/components.css` を読む） | ― |

- 見本の一覧の表は、状態の列を右の端に留めていない（見本は静的な HTML で、留める仕組み（`stickyEnd`）は今の画面の `Table` にある）。留め方は今の画面のまま変えない。

### 14.2 要素の優先順位（受付一覧。上が先）

1. 選んだ行の帯の患者の識別（患者ID・氏名・カナ・生年月日と年齢・性別）と、行の状態のラベル（押す前に誰の、どの状態の受付かを読む。HZ-010）。
2. 見出しの行の件数（会計連携の要対応・本日の検査あり・**状態の列の注意**）と「何時時点の内容」。絞り込んでも一日分で数える（HZ-166）。
3. 絞り込みの行と、絞り込み中であることの文。
4. 一覧の行（状態の列の2段目の印を含む）。
5. 選んだ行の帯の操作。［状態を戻す］は、ふだんの操作（開く）と離して右に置く（UI-2-6）。

### 14.3 絞り込みの行（REQ-105 の3。Q6）

```
| 状態 [すべて][予診待ち][診察待ち][診察終了][会計待ち]  担当医 [すべて ▼]  会計連携で絞る [すべて ▼]   ‖絞り込み中 5件／全 12件 [絞り込みを外す]‖ |
```

- **状態のボタン**（1つだけ押せる。押している形は地と下線と太字で、色だけにしない。`aria-pressed`）：

| ボタン | 出す受付の状態 | 主に使う人 | 根拠の種類 |
| --- | --- | --- | --- |
| すべて（既定） | 取消を含むすべて | 全職種 | ― |
| 予診待ち | 受付済み | 看護師 | 5.3 の対応表 |
| 診察待ち | 受付済み・予診済み | 医師 | 5.3。予診を取らない受診を見落とさない【推測：予診を取らない受診が混ざる運用を前提にした。予診済みだけにすると、受付済みのまま呼ばれる患者が医師の一覧から消える】 |
| 診察終了 | 診察終了だけ | 医事職員（会計連携に送る行を探す。Q6） | 5.3 の「状態の名前と同じ言葉のボタンは、その状態だけを出す」 |
| 会計待ち | 会計待ちだけ | 医事職員 | 同上 |

  - 「診察中」「会計済み」「取消」のボタンは置かない（行が少なく、［すべて］で足りる。ボタンを増やすと 1366 の幅で行が2段になる）【推測：1日数十件の受付で、これらの状態だけを出す場面は少ない】。
  - **Q6 の答え**：［診察終了］を足す（器の第一の案）。`billing-link-m3-ui.md` 6.3 の会計連携の絞り込みに「未送信」は足さない（6.3 の目的「片付けが要るもの」と混ざるため）。［診察終了］で出る行のうち、送る行は会計連携の列の文字で見分ける：「未送信」だけが送る行。「未送信（同じ日・同じ診療科は別の受付で送信済み）」（HZ-107）、「要対応：未送信（前回は届かなかった）」（注意の形）、「送れない（確定した記録がない）」、「未結び付け」は文字が違い、「未送信」と同じ言葉で始まる2つは括弧の中で何が違うかを書いている（今の `billingCell`。変えない）。2段に分けた「送る行だけ」のボタンは作らない（送ってよいかの判断を、絞り込みの数え方に持たせないため。会計連携の画面 B の送る前の確かめが最後の守り。HZ-107）。
  - **ボタンの言葉と状態の名前の設定**（Q6 の後半）：［診察終了］［会計待ち］は状態の名前そのものなので、**一覧の応答の `statusLabels` の有効な名前を使う**（名前を変えたら、ボタンも同じ名前になる。同じ言葉が状態の列と絞り込みで違う範囲を指す形を作らない）。［予診待ち］［診察待ち］は状態の組の名前で、設定で変わらない。組の名前と同じ名前を状態に付けると、同じ言葉が違う範囲を指すので、設定の検証で止める（14.9 と 14.14 の頼み1）。
- **担当医**（選ぶ欄。`select`）：選択肢は上から「すべて」（既定）、「自分の担当（氏名）（N件）」（`record.physician.write` を持つ職員だけに出す。行の `attendingPhysician.staffId` が `viewerStaffId` と同じ受付）、その日の一覧に出てくる担当医の氏名（N件）を名前の順。件数は取消を除いた数【一般の原則：選ぶ前に結果の多さが分かると、0件の選択で「患者がいない」と読み違えにくい（情報の手がかり）】。
- **会計連携で絞る**：今の欄（`billing-link-m3-ui.md` 6.3）をこの行に置いたまま変えない。
- 3つの絞り込みは「かつ」で重ねる。
- **絞り込み中の文**：どれか1つでも既定でないとき、絞り込みの行の右の端に、枠つきの文「絞り込み中　5件／全 12件」と［絞り込みを外す］を出す（`role="status"`）。何で絞っているかは、押しているボタンと欄の値で読む。行を足さない（帯の高さを増やすと V-05 の行の数が減る）。
- **0件のとき**（UI-6-10、UW-3-4）：「絞り込みに当たる受付はありません（絞り込み中。全 12件）。」受付が1件もない日の文（「本日（2026/12/12（土））の受付はまだありません。」）と見分ける。
- **持ち方**（HZ-166）：絞り込みはタブの中に持ち、［一覧を読み直す］・自動の反映・自分の操作の後の読み直しでは保つ。受付一覧を開き直したとき（行き先の列から開く・再読み込み・ログインの直後）は、3つとも既定に戻す（今の会計連携の絞り込みと同じ。6.3）。ロックを解いたときは保つ（ロックは同じ職員だけが解ける。利用者が替わるのはログアウトとログインで、そのときは画面を作り直して既定に戻る）【一般の原則：自分で選んだ表示を、自分の離席で失わせない。替わりに絞り込み中の文を常に出し、見出しの件数を一日分で数えて、隠れた行に気づけるようにする】。
- **選んだ行**：絞り込み（自動の反映で状態が変わり、絞り込みから外れたときを含む）で選んだ行が隠れたら、選びを外し、帯を「選んだ受付は一覧にありません（絞り込みから外れました）。一覧の行を選んでください。」にする（5.3）。別の行を自動で選ばない（目線の行と帯の患者がずれたまま Enter で別の患者を開くのを防ぐ。HZ-010）。
- **フォーカス**（PR #872 の申し送り6）：［絞り込みを外す］を押したら、状態の［すべて］へ移す（押したボタンが消えるため）。状態のボタンを押した後は、押したボタンに残す。

### 14.4 状態の列（戻した受付の印、PR #872 の申し送り2・3）

- 受付の状態のラベルは `statusLabels` の有効な名前で出す（`web/src/reception/format.ts` の名前は、応答がないときの既定の写しとしてだけ使う）。名前を省かない・縮めない（UW-1-4）。
- **戻した受付の印**（2段目。文字の印。HZ-160）：

| 条件（一覧の行の項目） | 印の文字（一覧の行の中） | 形 | 選んだ行の帯の下の行（長い言葉） |
| --- | --- | --- | --- |
| `lastManualRevert` がある（最後の遷移が手での戻し） | 「状態を戻した（10:42）」 | ふつうの印（1px の枠） | 「状態を戻しました：10:42 架空 一郎（「診察終了」から）［状態の履歴を見る］」 |
| `lastManualRevert` がなく、`manualRevertCount` ≥ 1、状態が「診察終了」「会計待ち」「会計済み」 | 「状態を戻したことあり」 | 注意の形（2px の破線） | 「この受付は状態を戻したことがあります（N回）［状態の履歴を見る］」 |
| 同上で、状態がそれより前 | 「状態を戻したことあり」 | ふつうの印 | 同上 |

  - 「診察終了」以後だけ注意の形にするのは、医事職員がその受付を会計連携に送る・送った後で、レセコンの側の入力と ZERO の処方・病名を見比べ直す操作を促すため（HZ-160。印の強さは、その印が促す操作の効き方から決める。lessons の「画面」）。「要対応：」を付けないのは、片付ける操作が ZERO の中にないため（見比べるだけ）。
  - 並びは：要対応：記録はすべて取消 → 状態を戻した（…）／状態を戻したことあり → 本日の検査あり → 次回の目安（#539 が足す） → 資格確認・保険。注意の形の印を先に置く（今の決まり）。
  - 「処方はすべて取消」（`prescriptionsAllCancelled`）は今の画面に印がない。この設計では足さない（14.14 の未決1）。
- **ラベルと印の区切り**（PR #872 の推奨2）：状態のラベルと2段目の印の間を刻み3（12px）空ける。印の並びの中は今のまま刻み1。
- **段の数**（PR #872 の推奨3）：戻した印が増えるので、行が3段になる日が増えうる。印の文字を短くして段を減らす形は、この設計ではとらない（文字を縮めると安全の印を読み違える。UW-5-5）。V-05 の行の数は、14.12 の V-RL-05 のデータで実装の撮影で数え、下回ったら画面の確認の推奨にする。
- **長い状態の名前**（決めてほしいことの2。R2）：状態の名前は最長10字で、今の2段目の最長の印（「資格確認：確認できなかった」13字、「要対応：記録はすべて取消」12字）より短い。状態の列の幅は印の幅で決まっているので、10字の名前でも列は広がらない日が多いが、印の少ない日には広がる。名前を縮めたり折り返したりしない。V-05 の「状態の列が最も押し出されやすい日」に、10字の名前を7つとも設定した場合を足して確かめる（14.12 の V-RL-03）。
- **性別の列**（PR #872 の申し送り4）：状態の列を右の端に留めると性別の列が隠れることがあるので、選んだ行の帯の識別の文に性別を足す（「1983/05/05（満43歳）　女」。見本のとおり）。

### 14.5 見出しの行と自動の反映（REQ-105 の5。HZ-165）

```
| 受付一覧 2026/12/12（土） 受付 12件（うち取消 1件） 会計連携の要対応：1件（前回届かなかった 1） 本日の検査あり：3件 |
| 11:40 時点の内容 [一覧を読み直す] 状態の列の注意：3件                                  [受付を作る（患者を探す）] |
```

- 2行目の「状態の列の注意：N件」（PR #872 の申し送り1。HZ-146）：状態の列の注意の形の印（「要対応：記録はすべて取消」「資格確認：確認できなかった」「状態を戻したことあり」（注意の形のとき））のある**受付の数**。0件でも出す。絞り込みと関係なく一日分で数える。内訳は出さない（1366 の幅で2行に収めるため。内訳は行の印で読む）。1366 より狭い幅・110% 以上の拡大で状態の列が留まらなくなっても、この数で横に送る前に気づける。次回の目安の「予約なし」（#539 の注意の形）は数えない（会計の後の予約の操作を促す印で、この数の目的の「見落とすと害のある行」と別。#539 の側で数えるかを決める）。
- **自動の反映**：13節・7.4 のとおり、一覧が見えている間（`visibilityState` が `visible` でロックしていない）、前の読みから15秒ごとに読み直しの口を呼ぶ。見えるようになったとき15秒以上たっていればすぐ呼ぶ。
  - 変わったときは、行をその場で差し替える。選んだ行（受付ID）とフォーカスのある行（受付ID）を保つ。帯の患者は変わらない（5.3）。行の並びが変わったことを知らせる文は出さない（15秒ごとに知らせが出ると、大事な知らせが埋もれる。UW-5-1）。
  - 「（時刻） 時点の内容」は、応答の `serverNow` の時刻にする（変わらない応答でも進める。止まっていないことが時刻で分かる）。
  - **止まったとき**：読み直しが続けて2回失敗した（最後に読めてから30秒以上）ら、時刻を注意の形にして「11:40 時点の内容（自動の読み直しが止まっています）」と出し、［一覧を読み直す］を押すよう促す（文は `role="status"`）。次の間隔でまた呼び、読めたら元の形に戻す。1回の失敗では出さない（通信の一瞬の揺れで注意を出し続けない）【推測：要求の「数十秒以内」に合わせ、30秒で知らせる】。
  - 応答の順は頼んだ順の番号で決め、後に頼んだ応答を受け取った後は先の応答を捨てる（13節。HZ-165）。
- **［一覧を読み直す］**（PR #872 の申し送り6）：読み込み中もボタンを押せない形（`disabled`）にせず、`aria-disabled` で押しても何もしない形にして、フォーカスをボタンに残す（`disabled` にするとフォーカスが body へ落ちる）。

### 14.6 選んだ行の帯（［状態を戻す］の置き場）

```
| 選んだ行：患者ID 0000101 架空 春子（カクウ ハルコ）1958/03/14（満68歳） 女 09:55 受付 糖尿病内科      [状態を戻す] |
| 次回の目安：…  次回の検査あり：…  次の予約：…                                                              |
| [診察画面を開く][予診を開く][会計連携を開く][問診を開く][患者を開く][保険と資格確認][処方箋を印刷する][次の予約を取る]   （空き）  [受付を取り消す] |
| 状態を戻しました：10:42 架空 一郎（「診察終了」から）[状態の履歴を見る]                 記録があるため取り消せません |
```

- 置き場（PR #1082 の画面の確認の M3 で直した。#996）：**［状態を戻す］は帯の右上**（識別の行と「次回の目安」の行の右）に置き、ボタンの並びには入れない。並びは、左に開くボタン（5.3 の決まりの並び）、右の端に［受付を取り消す］（重い形）だけにし、間を刻み5（24px）以上空ける（VD-4-2）。［状態を戻す］は窓を開くだけなので、ふつうのボタンの形にする（実行は窓の中の重い形のボタン。UI-2-6、VD-5-1）。
  - 直した理由：元の設計は［受付を取り消す］の左に並べていた。［処方箋を印刷する］が増えると、医師の「診察中」の行だけ 1366 の幅で並びが2段に折れ、［受付を取り消す］が、ほかの行で［診察画面を開く］がある場所に来た（位置で覚えて押すと取消の窓が開く）。
  - 守ること：［状態を戻す］の出る・出ないで、開くボタンと［受付を取り消す］の位置も、帯の高さも変わらない（識別の文が1行に収まる行どうし）。開くボタンが2段に折れるほど増えても、［受付を取り消す］は右の端のまま。
  - **医師では、1366 の幅で開くボタンが2段になる**（［処方箋を印刷する］（#996）と［問診を開く］（#546）が両方入ったため。2026-12-25 の実測：8つのボタンと間で約 1087px、入る幅は約 985px）。帯は 106px から 146px になり、一覧が 40px 低くなる。「受付済み」と「診察中」で位置と高さが変わらないことは保つが、「取消」の行では［問診を開く］だけなので 106px に戻る。1段に入れる決まり（`experience-design.md` 5.3）と行の数の下限（同 7節の V-05）を医師で満たす形は未決（PR #1125 の画面の確認で決める）。看護師と医事職員は1段に入る。
  - 識別の文は［状態を戻す］の左の残りの幅で折り返し、ボタンと重ねない。氏名とカナの長い患者では識別の文が2行になり、帯が上へ1行分（約 24px）高くなるが、下のボタンの位置は変わらない。1366 の幅では、［状態を戻す］の出る行で、氏名とカナの合わせて17字ほど（例：「試験　潤一郎（シケン　ジュンイチロウ）」、糖尿病内科）から2行になる。
- 出し分け（表示の補助。許可はサーバー）：

| 行の `revert` | 自分の権限（`revert.operation`） | ［状態を戻す］ | 下の行の右の文 |
| --- | --- | --- | --- |
| `null` | ― | 出さない | 今のまま（取消の理由） |
| ある・`blockedBy` なし | 持つ | 押せる | 今のまま |
| ある・`blockedBy: billingActivity` | 持つ | 押せない形（破線） | 「会計連携で送信などが始まったため、状態を戻せません」を、取消の理由の前に「／」で並べる |
| ある | 持たない（医事職員・看護師の「診察終了」） | 出さない | 今のまま |

  - 持たない職員に押せない形で出さないのは、医事職員が送る行（診察終了）を選ぶたびに押せないボタンと文が出て、取消の理由の文を埋めるため。医事職員が医師に戻してほしいときは医師に頼む（4.2）。
- 下の行（今の「取り消せない理由」の行）の**左**に、戻した受付の長い言葉（14.4 の表）と［状態の履歴を見る］（控えめのボタン）を出す。右の取消の理由は今のまま。行の高さは、［状態の履歴を見る］のない行でも同じに取る（行を移っても帯の高さとボタンの位置を変えない。今の決まり）。
- Enter の既定の操作（職種ごとの先頭）は変えない。［状態を戻す］に近道のキーは付けない（UI-5-5）。

### 14.7 状態を戻す窓（重い操作の確かめ。UI-5-1〜5-7）

見本 `rl-revert.html`。並びは VD-5-7（見出し → 対象の患者 → 受付の行 → 内容（スクロールする）→ 操作）。

| 部分 | 中身・文言 |
| --- | --- |
| 見出し | 「受付の状態を戻す」 |
| 対象の患者 | 「対象の患者：架空 春子（カクウ ハルコ）　患者ID 0000101　1958/03/14（満68歳）　女」（UW の 3.4 の型） |
| 受付の行 | 「本日 09:55 受付　糖尿病内科　担当 架空 一郎　再診」 |
| 何が起きるか | 「受付の状態を「診察終了」から「診察中」に戻します。」（2つの状態はラベルの形で大きく。名前は `statusLabels`）＋「戻したことは、戻した職員・時刻・理由とともに残ります。」 |
| この受付に残るもの | 見出し「この受付に残るもの（戻しても消えません）」。表：種類｜状態（下書き／確定）｜件数｜片付けるときの画面。下に「別の患者のものなら、状態を戻した後に、それぞれの画面で取消・破棄してください。」。残るものが0件なら「この受付に残る記録・指示・予診はありません。」だけ（HZ-158） |
| 「診察終了」から戻すときだけ | お知らせ：「戻すと、処方・検査の指示を足せます。もう一度「診察終了」にするのは、記録の確定（訂正か新しい記録）だけです。処方の確定だけでは「診察中」のままで、会計連携に送れません。」（4.2 の注。HZ-159。R6） |
| 理由 | ラベル「戻す理由*（200文字まで）」。欄の下に入れる前から「例：別の患者の受付で［診察を始める］を押した」、入れた後は「16／200文字」 |
| 押せない理由 | 理由が空：「理由を入れると［状態を戻す］を押せます」（UI-5-7）。残るものを読み込めていない：「この受付に残るものを読み込めていないため、まだ戻せません」 |
| 操作 | 左に［やめる］、右に［状態を戻す］（重い形）。送信中は「戻しています…」で押せない（UI-5-6） |

- 種類の言葉（`openWork` の `kind`）：`clinical_record` → 医師の記録、`preinterview` → 予診、`prescription` → 処方、`lab_order` → 検査の指示、`disease` → 病名、`nutrition_request` → 栄養指導の依頼。片付けるときの画面：記録・処方・検査の指示・病名・依頼は「診察画面の（面の名前）」、予診は「予診の面」。括弧に片付ける操作（下書きは「破棄」、確定は「取消」、医師の記録の確定は「取消・訂正」）。知らない `kind` は「その他（符号）」と出して隠さない（UI-6-2 の例外。数を隠さないことを優先する。今の `remainingRecordKinds` の出し方と同じ考え）。
- **開いたとき**：窓の対象（受付ID・患者ID・`fromStatus`・`toStatus`・`expectedSequence`）は、押したときの行の値で固定し、自動の反映で差し替えない（3.6）。開くと1件の受付の口（`GET /api/encounters/{id}`）を読み、`openWork` を出す。読み込み中は「この受付に残るものを読み込んでいます…」。読めた `statusSequence` か `revert.to` が行の値と違えば、窓の中に注意「別の職員が先にこの受付の状態を変えました（今は「診察中」）。戻していません。」を出し、［状態を戻す］を出さず［閉じる］だけにして、閉じたら一覧を読み直す。読めなかったら「この受付に残るものを読み込めませんでした（残っていないのではありません）。［読み直す］を押してください。」と［読み直す］を出し、［状態を戻す］は押せない（残るものを示さずに戻させない。HZ-158）。
- **読んだ応答をどの窓に当てるか**（PR #903 の臨床安全の S1。HZ-158・HZ-162、HZ-007 の型）：窓を開くたび（［読み直す］を押したときも）に、開いた回の印を新しく作り、1件の受付の読みをその印と結び付けて頼む。応答が届いたら、次の3つがすべて合うときだけ窓に当てる。合わない応答は、成功でも失敗でも捨てる（窓の表示も［状態を戻す］の押せる・押せないも変えない）。
  1. 頼んだときの開いた回の印が、今開いている窓の印と同じ（閉じた窓・前の回の窓に頼んだ応答を、後で開いた窓に当てない）。
  2. 応答の受付IDが、窓の対象の受付ID（押したときの行の値）と同じ。
  3. 応答の患者IDが、窓の対象の患者ID（押したときの行の値）と同じ。
  - 1・2 が合い、3 だけが違う（同じ受付なのに患者が違う）ときは、捨てて読み直すのでなく、`openWork` を出さず、窓の中に誤り「この受付の内容を正しく読めませんでした。戻していません。一覧を読み直してから、もう一度選んでください。」を出し、［状態を戻す］を出さず［閉じる］だけにする（閉じたら一覧を読み直す）。`history.test.tsx` の HZ-006 と同じ扱い。受付の患者が変わる経路は今はないが、あれば取り違えの後なので、黙って読み直して進めない。
  - 理由：窓を［やめる］で閉じ、別の患者の行で窓を開き直した後に、前の患者の応答が遅れて届くと、別の受付の `openWork`（「残るものはありません」を含む）と `statusSequence`・`revert.to` で照らしてしまい、残っている別の患者の処方の下書き・予診を見落としたまま戻す（HZ-158 の対策が効かなくなる）。lessons「画面」の「非同期の応答を正しい患者に当てるかは、頼んだときの『開いた回』の印で決める」。
  - 確かめ：14.15 の V-RL-10。
- **最初のフォーカス**：理由の欄（UI-5-4。Enter では送らない。日本語入力の確定の Enter も送らない。UI-7-8）。Esc で閉じ、開く前の［状態を戻す］にフォーカスを戻す（UI-7-6）。
- **結果ごとの扱い**（UI-6-2・6-7、UW-3-1。HTTP の番号・符号は出さない）：

| 結果 | 窓 | 一覧 |
| --- | --- | --- |
| 200 | 閉じる | 人の口で読み直し、同じ受付を選んでフォーカスを行に置く。知らせ（完了）「受付の状態を戻しました（10:42）：患者ID 0000101 架空 春子 「診察終了」→「診察中」。」。応答の `openWork` が1件以上なら、続けて注意「この受付に残っているもの：医師の記録（確定）1件・処方（確定）1件。別の患者のものなら、診察画面で取消・破棄してください。」。知らせは次の操作まで残す（UI-4-7） |
| 409 `encounter-status-changed`・`revert-target-changed` | 窓の中に注意「別の職員が先にこの受付の状態を変えました（今は「（状態）」）。戻していません。」。［閉じる］だけ（理由の欄は消さず読めるまま） | 閉じたら読み直す |
| 409 `revert-not-allowed` | 誤り「この受付は一度「診察終了」になったため、「診察中」より前には戻せません。」［閉じる］ | 閉じたら読み直す |
| 409 `revert-blocked-by-billing` | 誤り「会計連携で送信などが始まったため、戻せません。直すときは、記録・処方の訂正と、会計連携の訂正の送信で行います。」［閉じる］ | 閉じたら読み直す |
| 409 `revert-not-today` | 誤り「前の日の受付は戻せません（戻せるのは今日の受付だけです）。」［閉じる］ | 閉じたら読み直す |
| 409 `record-context-mismatch` | 誤り「一覧の内容が古くなっています。戻していません。一覧を読み直してから、もう一度選んでください。」［閉じる］ | 閉じたら読み直す |
| 403 | 誤り「この操作の権限がありません。「診察終了」から戻すのは医師だけです。」（`revert-not-permitted`。ほかの 403 は UI-6-6 のとおり先にセッションを問い直す） | ― |
| 400（理由） | 理由の欄の下に、サーバーの文を 3.2 の型にして出す | ― |
| 503・通信の失敗 | 誤り「戻せたかどうか確かめられませんでした。理由は残っています。通信を確かめて、もう一度［状態を戻す］を押してください（同じ内容で送り直しても、二重にはなりません）。」送り直しは同じ `requestId` と同じ本文 | ― |

  - 確定の窓（重い操作）で「閉じる」を使うのは、送れないと決まった後に何もせず閉じるだけだから（今の受付の取消の窓 R3 と同じ形）。送る前の［やめる］とは別の場面。

### 14.8 診察画面（X）の見出しの行と、戻した受付の知らせ

- 見出しの行の「受付の状態：診察終了」の右に、［状態を戻す］（ふつうの形）を出す。出し分けは 14.6 の表と同じ（1件の受付の応答の `revert` と自分の権限）。押すと 14.7 の同じ窓を開く。戻した後は診察画面を開き直したのと同じに読み直す（記録・指示の面を空にしてから読む。UI-6-1）。
  - X に置く理由：「確定した後、会計に送る前に、もう一度診る」（4.2 の例）の場面で、医師は X にいる。受付一覧に戻って探す1手と、戻った先で別の行を選ぶ取り違えの機会を減らす。手数は 2（［状態を戻す］→ 理由 →［状態を戻す］。入力を除く）。
- **戻した受付の知らせ**（PM の申し送りの臨床安全 P2、13節。PR #903 の臨床安全の S2 で条件と文を直した）：戻した職員と、後でその受付を診る医師は別の人になりうる。戻す窓の後の知らせ（14.7 の 200 の行）は戻した職員にしか出ないので、後で診る医師にはこの知らせで、残るものと確定し直しを示す。見本 `rl-exam.html`。
  - 判定に使う値（1件の受付の応答）：状態、`manualRevertCount`、`everExaminationFinished`（この受付が一度「診察終了」に進んだことがある。4.5 の2 と同じ定義で、遷移の履歴に `to_status = 'examination_finished'` の行がある。14.14 の頼み3）。記録が生きているか・取消したかは条件に使わない（記録をすべて取消して戻した受付でも出すため）。

| 条件 | 置き場 | 文（お知らせの形） |
| --- | --- | --- |
| A：状態が「診察中」、`manualRevertCount` ≥ 1、`everExaminationFinished` が真（＝「診察終了」から戻した受付。記録をすべて取消した後も含む） | X.記録の上 | 「この受付は「診察終了」から戻されています。前に確定した記録・処方・検査の指示・病名と、参照の「本日」の予診を確かめ、別の患者のものなら取消してください。記録を確定し直すと「診察終了」になります（処方の確定だけでは会計連携に送れません）。」 |
| B：状態が「受付済み」「予診済み」「診察中」、`manualRevertCount` ≥ 1、`everExaminationFinished` が偽（＝診察を始める前・始めた後に戻した受付） | 「受付済み」「予診済み」：［診察を始める］の上の今の文の後ろ。「診察中」（戻した後にもう一度始めた）：X.記録の上 | 「この受付は状態を戻したことがあります。前に書いた下書きと、参照の「本日」の予診を確かめ、別の患者のものなら破棄・取消してください（予診は予診の面で取消します）。」 |

  - 条件 A を「確定した医師の記録がある」にしない理由：見本 `rl-revert.html` の場面（別の患者の受付で記録を確定した → 「診察終了」から戻す → 記録を取消す）の後、受付は「診察中」で生きている確定記録がない。それでも別の患者の確定した処方・検査の指示は残りうるし、記録を確定し直さないと「診察終了」に進まない（HZ-158・HZ-159）。
  - 条件 B に予診を入れる理由：看護師が「予診の記録が別の受付のものだった」（4.2 の例）で「予診済み」から「受付済み」に戻しても、予診の確定版は受付に残る（4.4）。戻した後の「受付済み」は `revert` が `null` で `openWork` が返らない（7.1）ので、X で残るものの数を示せない。予診は X.参照の「本日」に出るので、そこを見るよう文で示す。示さないと、医師が別の患者の血圧・血糖をこの患者の予診として読む（HZ-158）。
  - 「診察中」で B を出し続ける理由：戻した後にもう一度［診察を始める］を押すと、［診察を始める］の上の文は消える。押した医師と後で書き足す医師が違うことがあるため、「診察終了」になるまで X.記録の上に残す。
  - 「X.記録の上」に置くときの置き場と高さ（「診察中」の知らせ A・B。#1106。「受付済み」「予診済み」の B は［診察を始める］の上のまま）：
    - 1600px 未満（記録の面と指示の面が縦に並ぶ）：知らせは見出しの行のすぐ下に、参照の面と記録の面の2列にまたがせて横いっぱいに置く（2行になる）。上下の余白は `--zero-space-half`、下の面との間は `--zero-space-1`。文字の大きさ・行の高さと、共通の `Notice` の形は変えない。指示の面は下限の高さ（タブの列の実際の高さ＋面の上下の余白＋中身 48px＝2行分＋枠の線）にし、タブが何段に折れても 48px を保つ。記録の面は残りの高さをすべて使う。高さが足りないときは指示の面の下限を先に守り、記録の面の中を送る。根拠：処方しながらアレルギーの文が見える（体験の設計の V-03・P-14、HZ-408）。知らせは記録・処方と、参照の「本日」の予診の両方を確かめるよう頼む文なので、両方の面に接する所に置く。
    - 残る限界：1366×660 でタブが3段になると、SOAP の A・P の欄は開いた直後に約1.9行で、記録の面を送れば全部見える。
    - 残る限界：戻した受付で、引用した予診が訂正されて O の見出しの行が2段に折れると、1366×660 で A・P の欄は開いた直後に約2.2行（V-02 は3行）になる。直さず、記録の面を送って読む（#1242 の画面の確認 U1。#821）。
    - 1600px 以上：記録の列の上に置く。指示の面は十分に高いので、割り当ては変えない。
    - 知らせを短くする・畳むことはしない（別の患者の記録が残っていないかを確かめる文が読まれなくなる。HZ-158・HZ-159）。
  - 知らせは「診察終了」以後（確定し直した後）は出さない。そこからは一覧の「状態を戻したことあり」（14.4）と状態の履歴で読む。
  - P2 の `openWork` を X でも示すかへの答え：示さない。X は、その受付の記録・処方・検査の指示・病名・依頼を面ごとに出し、予診は X.参照の「本日」に出すので、残るものはその場で読める。1件の受付の口の `openWork` は `revert` が `null` のときに返らない（7.1）ので、戻した後の「診察中」「受付済み」では示せない。代わりに上の文で、読む場所（各面と参照の「本日」）を名指しする。
  - 確かめ：14.15 の V-RL-11。

### 14.9 受付の状態の名前の設定（管理者。REQ-105 の4。HZ-164）

見本 `rl-settings.html`。読み物の型。行き先の列の「設定」（管理者だけ）から開く。設定の画面は今ないので、この面を最初の1つとして置く（会計連携の設定などは後で同じ画面に面として足す）。

```
| 設定：受付の状態の名前   今の値：2026/12/10 17:02 に 架空 管理子 が変更（第2版） |
| 画面に出す名前だけを変えます。状態の意味と、会計連携に送る内容は変わりません。 |
| 新しい名前は1〜10文字。ほかの状態の名前と同じ・含む・含まれる名前は使えません。 |
| 既定の名前 | 今の名前 | 新しい名前 [      ] | （誤り・「変更する」） |   × 7行（状態の順） |
| 変える理由*（500文字まで） [                    ] |
| [既定の名前に戻す]                       保存できない理由：…  [内容を確かめて保存する] |
```

- 7つの状態をいつも並べる（1つだけを変える形にしない）。既定の名前・今の名前・新しい名前を同じ行に並べ、変えた行は「変更する」と文字で示す。
- **入れたときの確かめ（画面）**：API の検証（6.3 の1〜5）に加え、**新しい名前が、ほかの6つの状態の既定の名前・新しい名前のどれかと同じ・含む・含まれる**とき、その欄の下に誤り「「会計済み」（ほかの状態の名前）に含まれるため使えません。別の名前を入れてください。」を出し、保存を押せなくする。組の名前「予診待ち」「診察待ち」と同じ名前も止める（14.3。誤りの文「「診察待ち」は絞り込みの名前なので使えません。」）。画面の止めは補助で、同じ規則をサーバーにも足すよう頼む（14.14 の頼み1）。
- **［内容を確かめて保存する］**（重い形）→ 確かめの窓「受付の状態の名前を保存する」：7つの状態の「今の名前 → 新しい名前」を表で全部出す（変えた行は太字と「変更する」）、理由、「保存すると、すべての職員の画面の名前が変わります（開いている受付一覧は15秒ほどで変わります）。」、［やめる］［保存する］（重い形）。最初のフォーカスは［やめる］（UI-5-4）。
  - 確かめの窓を置く理由：全職員の画面の言葉が変わり、取り違えの元になる名前（HZ-164）を、7つ並べて見比べさせるため。記録の操作ではないが、決まりの「重い」に準じる【一般の原則：影響が全員に及ぶ設定の変更は、変更の前後を並べて確かめる（差分の提示）】。
- **既定の名前に戻す**：7つの新しい名前の欄を既定の名前にするだけ（保存はしない）。
- 同時に別の管理者が変えた（409）：注意「別の職員（氏名）が先に変更しました（日時）。あなたの入力は残っています。今の名前と見比べてから、もう一度保存してください。」とともに、今の名前の列を読み直す（UI-6-7）。
- 保存した後：完了「受付の状態の名前を保存しました（18:12）。」。今の値の行（変更した職員・日時・版）を更新する。
- 読めないとき（`statusLabelsSource: failSafe`）：この画面の上に注意「保存した名前を読めなかったため、既定の名前で表示しています。名前を確かめて、保存し直してください。」。受付一覧などほかの画面には出さない（名前は既定に戻るだけで、意味は変わらないため）。
- 権限：管理者以外には行き先の列に出さない。直接開いたら「この画面を使う権限がありません。必要なら管理者に頼んでください。」（UI-6-6）。

**状態の名前をほかの画面がどこから読むか**（16節の3 への答え）：`GET /api/reception/status-labels`（認証だけ。患者情報なし。7つの有効な名前と `statusLabelsSource`）を足し、枠がログインの直後とロックを解いた後に1回読んで、画面の中で共有する。受付一覧の応答の `statusLabels` が届いたら、その値で共有の値を差し替える（15秒ごとに新しくなる）。診察画面・会計連携の画面・管理栄養士の一覧・確かめの窓は、共有の値から引く。読めないときは既定の名前（`format.ts`）。理由：受付一覧を開かずに診察画面・会計連携の画面を開く経路（患者を探す画面から）があり、そこで既定の名前と設定の名前が混ざると、同じ状態を画面ごとに別の言葉で読む（UW-1-3、UI-4-2）。口の形は 7.5（14.14 の頼み2）。

### 14.10 状態の履歴の窓（7.3）

- 選んだ行の帯の下の行の［状態の履歴を見る］（戻したことのある受付だけ）から開く、読むだけの窓。見出し「受付の状態の履歴」、対象の患者の行（患者ID・氏名・カナ・生年月日と年齢・性別）、受付の行、表：時刻｜変わる前 → 変わった後（`statusLabels` の名前）｜きっかけ｜職員｜理由（取消と手での戻しだけ）。番号の順。
- きっかけの言葉：手での戻しは「状態を戻した」、取消は「取消」。ほかの `cause` は `visit-flow.md` 5.1 の遷移の名前から実装で決め、6.1 の用語集に足す。自動（`system`）は「自動（会計連携）」。
- 閉じるボタンは［閉じる］（読むだけで、やめる操作がない。UW-2-9 と同じ考え）。Esc でも閉じ、［状態の履歴を見る］にフォーカスを戻す。
- 読み込み中「状態の履歴を読み込んでいます…」、失敗「状態の履歴を読み込めませんでした。［読み直す］を押してください。」。

### 14.11 状態ごとの表示（まとめ）

| 状態 | 受付一覧 | 戻す窓 | 設定 |
| --- | --- | --- | --- |
| 空 | 「本日（日付）の受付はまだありません。」／絞り込みで0件は 14.3 の文 | 残るもの0件の文（14.7） | ― |
| 読み込み中 | 初め：「本日の受付を読み込んでいます…」。読み直しの間は前の一覧を出したまま、時刻の文を「読み込んでいます…」 | 「この受付に残るものを読み込んでいます…」 | 「受付の状態の名前を読み込んでいます…」 |
| 失敗 | 初め：今の文。自動の読み直しの失敗は 14.5 | 14.7 | 「受付の状態の名前を読み込めませんでした。［読み直す］を押してください。」 |
| 権限なし | 今のまま（UI-6-6） | 403 の行（14.7） | 14.9 |
| 同時に別の人が変えた | 自動の反映で行が変わる（知らせは出さない）。選んだ行が絞り込みから外れたら 14.3 | 14.7 の 409 | 14.9 の 409 |
| ロック | 自動の読み直しを止める。解いた後、15秒以上たっていればすぐ読む | 今の窓と同じ（ロックで閉じ、患者の情報を消す） | ― |

### 14.12 主な流れと手数（キーボードを含む）

| 場面 | 手数（入力を除く操作／画面の移り変わり） |
| --- | --- |
| 医事職員が送る行を出す（Q6） | 1／0（［診察終了］）。そこから会計連携に送るのは K-08 と同じ（行を選ぶ → Enter → …） |
| 医師が自分の担当だけを出す | 2／0（担当医の欄 → 「自分の担当」） |
| 一覧から状態を戻す | 3／0（行を選ぶ →［状態を戻す］→ 理由 →［状態を戻す］） |
| 診察画面から状態を戻す | 2／0（［状態を戻す］→ 理由 →［状態を戻す］） |
| 状態の名前を変える | 3／0（新しい名前・理由 →［内容を確かめて保存する］→［保存する］） |

- キーボード：絞り込みの行は Tab の順に状態のボタン5つ → 担当医 → 会計連携 → 絞り込みを外す（UI-7-2）。帯は見た目の順に［状態を戻す］（右上。14.6）→ 開くボタン →［受付を取り消す］→［状態の履歴を見る］（既定の操作は、一覧の行の上の Enter で働く）。近道のキーは足さない（UI-7-7）。

### 14.13 決めてほしいこと（1〜4）と PM の申し送りへの答え

| 問い | 答え | 場所 |
| --- | --- | --- |
| 1 近い名前（R1。HZ-164） | 設定の画面で7つを並べ、ほかの状態の名前と同じ・含む・含まれる名前と、組の名前を止める。同じ規則をサーバーの検証にも足すよう頼む | 14.9、14.14 の頼み1 |
| 2 長い名前で患者を見分ける列が覆われないか（R2） | 名前を縮めない・折り返さない。V-05 の押し出しのデータに10字の名前7つを足して確かめる | 14.4、14.15 の V-RL-03 |
| 3 共用の端末での絞り込み（R4。HZ-166） | 開き直し・ログインで既定に戻す。ロックの解除では保つ。絞り込み中の文と一日分の件数を常に出す | 14.3 |
| 4 13節の事実の見せ方 | `openWork` は 14.7、`revert-not-today` は 14.7 の表、`manualRevertCount` は 14.4、確定し直しは 14.7・14.8、古い応答は 14.5 | ― |
| Q6（体験の設計 13節） | 状態の［診察終了］を足す。会計連携の列の文字で送る行を見分ける。ボタンの名前は状態の名前に付いていく | 14.3 |
| 臨床安全の推奨2（PR #732） | ［診察終了］で出る行の会計連携の列の文字は、送る行（「未送信」）と、送らない行（「未送信（同じ日・同じ診療科は別の受付で送信済み）」「要対応：未送信（前回は届かなかった）」「送れない（確定した記録がない）」）で違う。見本 `rl-reception.html` で並べた | 14.3、14.15 の V-RL-04 |
| 臨床安全 P2（PR #901） | X の知らせを出す。`openWork` は X では示さない。条件は「一度『診察終了』に進んだか」で分け、残った予診を文に入れる（PR #903 の臨床安全の S2） | 14.8、14.14 の頼み3 |
| 戻す窓の遅れて届いた応答（PR #903 の臨床安全の S1） | 開いた回の印・受付ID・患者IDで照らし、合わない応答は捨てる。患者IDだけ違えば戻させない | 14.7 |
| PR #872 の申し送り1〜7 | 1：見出しの行に「状態の列の注意：N件」。2：ラベルと印の間を刻み3。3：段は減らさず V-05 で数える。4：帯に性別。5：14.15 の V-RL-06。6：14.3・14.5。7：HZ-010 の記載は実装の PR で `analyst` が直す | 14.3〜14.6、14.15 |

### 14.14 構造の側への頼みと未決事項

頼み（実装の PR で足す。どれも患者情報を返さない、後から直せる規則・口）：

1. 6.3 の検証に足す：(6) どの表示名も、ほかの状態の既定の名前・有効な名前を含まない・それらに含まれない。(7) 表示名が絞り込みの組の名前「予診待ち」「診察待ち」でない。理由：画面だけの止めは、API を直接呼ぶ経路で抜ける（lessons の「画面で止めるのは補助」）。RL-15 に足す。
2. `GET /api/reception/status-labels`（7.5・8.1・RL-29 に書いた。認証だけ、`appointment.manage.view` を問わない。管理栄養士の画面も読むため）。
3. `GET /api/encounters/{encounterId}`（7.1）の応答に `everExaminationFinished`（真偽）を足す（7.1 の表と RL-23 に書いた）：この受付が一度「診察終了」に進んだことがある（遷移の履歴に `to_status = 'examination_finished'` の行がある）。4.5 の2 の一覧の印の条件と同じ定義で、Reception の遷移の行だけで決める（他のモジュールを呼ばない。5.3）。患者情報ではない。理由：14.8 の知らせの条件 A を、記録が生きているかに頼らずに決めるため（記録をすべて取消して戻した受付でも出す。PR #903 の臨床安全の S2）。今の応答の `manualRevertCount` と状態だけでは、「診察終了」から戻したのか、診察の前・途中で戻したのかを見分けられない。RL-23 に「戻した『診察中』の1件の受付の応答で真、戻したことのない『診察中』で偽」を足す。

未決事項：

1. （決着：#1071。`prescriptions-ui.md` 14.11。「処方はすべて取消」を、「要対応」を付けず枠だけの印で出し、注意の件数に数えない）「処方はすべて取消」（`prescriptionsAllCancelled`）を状態の列の印として出すか。今の画面は出していない（4.5 の2 は印が出ている前提で書かれている）。出すなら言葉は「要対応：処方はすべて取消」で、「記録はすべて取消」と同じ形。戻した「診察中」で印が消えないこと（HZ-158）はこの印にも当てはまるので、実装の PR で臨床安全の担当と決める。
2. 状態のボタンの組（予診待ち・診察待ち）の中身は【推測】。通し点検で、看護師・医師の流れで足りないと分かれば直す。

### 14.15 実装の後に何を見て確かめるか

| ID | 主張 | 確かめる状態 | 確かめ方 | 担当 |
| --- | --- | --- | --- | --- |
| V-RL-01 | 自動の反映で行が足され・状態が変わっても、選んだ行の帯の患者（患者ID・氏名・生年月日と年齢）とフォーカスのある行が変わらない | 1366×768。医事職員。受付10件、3行目を選んで行にフォーカスがある状態で、別の職員の操作（その前の受付の取消、別の受付の診察を始める、新しい受付）を API で入れ、15秒の読み直しを待つ | 通し試験。帯の識別を項目ごとに、選んだ受付の患者の値で。フォーカスのある行の受付ID | `qa` |
| V-RL-02 | 戻す窓を開いたまま自動の反映が入っても、窓の対象の患者と「から → に」の状態が変わらない。別の職員が先に状態を変えると、窓に注意が出て戻さない | 1366×768。医師。「診察終了」の受付で窓を開き、理由を入れた後、別のセッションで同じ受付を進める（会計連携に送る） | 通し試験。窓の患者の識別を項目ごとに。409 の後の注意の文と、遷移の行が増えていないこと | `qa` |
| V-RL-03 | 状態の名前を10字にした7つを設定しても、1366 の幅で、状態の列の受付の状態のラベルと2段目の印が横に送る前に見え、患者を見分ける列（患者ID・氏名・カナ・生年月日と年齢）を覆わない | 1366×768・1366×660。V-05 の「状態の列が最も押し出されやすい日」に、10字の名前7つを設定し、行に「資格確認：確認できなかった」と「状態を戻したことあり」がある日 | 通し試験。V-05 の状態の列の確かめ方（行ごと・項目ごと）。加えて、患者を見分ける4列の右端が状態の列の左端より左にあること | `qa` |
| V-RL-04 | ［診察終了］で、送る行と送らない行が会計連携の列の文字で見分けられる | 1366×768。医事職員。診察終了の受付に、未送信・同じ日の別の受付で送信済み・前回は届かなかった・送れない（記録をすべて取消）・未結び付け（結び付けの形の医療機関なら）の5通りがある日 | 通し試験。［診察終了］を押した後、行ごとに会計連携の列の文字を準備した値と比べる（「未送信」で始まる2つを含む）。行の数が「絞り込み中　N件」と同じ | `qa` |
| V-RL-05 | 絞り込んでも、見出しの行の件数（会計連携の要対応・状態の列の注意）が一日分のまま。絞り込み中の文が出る。開き直すと既定に戻る | 1366×768。医事職員。要対応1件・記録はすべて取消1件の日。［診察待ち］で絞り、両方の行が隠れた状態 | 通し試験。件数の文を項目ごとに、絞る前と同じ値。絞り込み中の文。行き先の列から開き直した後の［すべて］の押している状態 | `qa` |
| V-RL-06 | 留めている状態から、開いた後で幅が狭まって留めない形に変わっても、状態の列が患者を見分ける列を覆わない（PR #872 の申し送り5） | 1366×768 で開いた後に 1280×768 へ狭める | 通し試験。患者を見分ける4列の右端と状態の列の左端の位置 | `qa` |
| V-RL-07 | 自動の読み直しが2回続けて失敗すると、時刻の文が注意の形と「自動の読み直しが止まっています」になり、読めたら戻る | 1366×768。読み直しの口を失敗させる | 通し試験（応答を差し替える）。時刻の文 | `qa` |
| V-RL-08 | 戻す窓が、`openWork` の種類・状態・件数と片付けの画面、「診察終了」からのお知らせを出し、読めないときは戻せない | 1366×660 と 1366×768。医師。処方の下書き・確定した記録・予診・検査の指示が残る受付。窓を開いた直後と、理由を入れた後と、「戻しています…」の間 | 通し試験。対象の患者を項目ごとに（V-07 の「患者の識別の項目」）。表の行ごとの文字。［状態を戻す］と［やめる］が見えること | `qa` |
| V-RL-10 | 戻す窓は、今開いている窓の回・対象の受付ID・患者IDと合う応答だけを出す。前に開いた窓への応答が後から届いても、今の窓の `openWork`・照らし・［状態を戻す］の押せる状態が変わらない。応答の患者IDだけが違えば、`openWork` を出さず戻させない（HZ-158・HZ-162） | 1366×768。医師。患者 A（`openWork` 0件）と患者 B（処方の下書き1件・予診の確定1件）の「診察中」の受付。A の行で窓を開き、A の読みの応答を止めたまま［やめる］→ B の行で窓を開き、B の応答が出た後に A の応答を届かせる。逆の順（B の応答を遅らせ、A の応答を先に届かせる）も。別に、B の窓で応答の患者IDだけを別の値に差し替える | 通し試験（読みの応答を遅らせる・差し替える）。A の応答が届いた後も、窓の対象の患者を項目ごとに B の値、表の行ごとの文字が B の `openWork`、「この受付に残る記録・指示・予診はありません。」が出ていないこと。差し替えでは誤りの文、［状態を戻す］がないこと、遷移の行が増えていないこと | `qa` |
| V-RL-11 | 診察画面（X）で、戻した受付の知らせが条件 A・B（14.8）のとおりに出る。A は記録をすべて取消した後も出て、B は残った予診に触れる（HZ-158・HZ-159） | 1366×768。医師（戻した職員と別の医師）。場面1：見本 `rl-revert.html` の受付を「診察終了」から戻し、記録を取消した「診察中」（処方・検査の指示の確定と予診が残る）。場面2：看護師が「予診済み」から「受付済み」に戻した受付（予診の確定版が残る）。場面3：場面2 の後に［診察を始める］を押した「診察中」。比べに、戻したことのない「診察中」の受付 | 通し試験。場面ごとに知らせの文を全文で比べ、置き場（X.記録の上か、［診察を始める］の上）を確かめる。場面1 で「記録を確定し直す」の文、場面2・3 で「予診」の文があること。比べの受付で知らせがないこと。場面1・3 の 1366×768 で、V-02 の欄の行数（知らせが出ていても各欄の入力の範囲が4行以上） | `qa` |
| V-RL-12 | 知らせ（14.8）が出ている診察画面で、指示の面の中身に2行分以上の高さがある（#1106） | 1366×660 と 1366×768。医師。氏名13字（見出しの行が2段）・カナ13字・同じ読みの患者あり・薬のアレルギー「あり」。「診察終了」から戻した「診察中」。処方の下書き1件（2行）。6つのタブ（処方・検査・病名・依頼・次回の目安・文書。「文書」は #550 の E2a で足した）を順に開く。タブが2段と3段のとき。比べに、氏名の短い患者でタブが3段 | 通し試験 `exam-reverted-notice.e2e.ts`。面の内側の高さ（上下の余白を除く）が 48px 以上 | 開発担当 |
| V-RL-13 | 処方の面を開いた時点で、アレルギーの文が全部読める（#1106、HZ-408） | V-RL-12 と同じ。面を送らない | 同上。帯2と同じ文で、上下の端が面の中にあり、覆われていない | 開発担当 |
| V-RL-14 | 知らせがあっても、SOAP の4欄が体験の設計の V-02 の行数（660 で3行、768 で4行以上）だけ見える。1366×660 でタブが3段の組は除き、そのときは記録の面を送れば4欄に届く（#1106） | 記録の訂正を始めて4欄が出た状態。記録を取消して［この受付に新しい記録を書く］を押した状態（取消の完了の知らせの分は面を送る）。知らせ A と B。氏名13字 | 同上。知らせの全文が画面の中にあり、参照の面と記録の面の上にあること | 開発担当 |
| V-RL-09 | 見た目（ラベルと印の区切り、注意の形、絞り込み中の文、帯の高さが行を移っても変わらない） | 1366×768・1920×1080。見本と同じ場面 | 撮影の見比べ（見本 `rl-*.html`）と画面の確認 | 実装者・`ux-designer` |

- 試験にしない主張：帯の［状態を戻す］の出し分け（14.6 の表）は画面の単体の試験（`web/src`）で表の行ごとに確かめ、通し試験にしない（表示の補助で、守りはサーバーの 403・409）。
- V-05 の行の数（すべての行が2段の日に 1366×768 で8行以上）は、戻した印が足された日も含めて、実装者が撮影で数えて PR に書く（今の決まりのまま）。

## 15. 他のチケットとの順番と、他の設計メモへの影響

### 15.1 他のチケットとの順番（衝突しうるファイル）

同じ Reception と共通のファイルを、並行の PR が触っている（2026-12-17 時点）。

| 衝突しうるもの | 並行の PR | 扱い |
| --- | --- | --- |
| Reception の移行ファイル（`src/Modules/Zero.Modules.Reception/Migrations/`）とモデルの写し（`ReceptionDbContextModelSnapshot.cs`） | #546（PR #900、問診。設計だけ。実装で Reception に表を足す見込み）、#539（PR #887。`ReceptionEndpoints.cs`・`ReceptionTypes.cs`・`ReceptionModule.cs` を触る） | 後に取り込む方が main を取り込み、移行を作り直す（`dotnet ef migrations add` をやり直し、写しの衝突を手で解かない）。移行の時刻の名前は取り込みの順に並べる |
| 書き出しの形の版（`src/Zero.Kernel/Portability/PortableFiles.cs` の `CurrentVersion`）と、書き出しの試験の一覧（`TenantExportTableCatalog.cs`・`Issue345FormatVersionTests.cs`・`TenantExportRoundTripTests.cs`） | #534（PR #874）、#539（PR #887）、#546 の実装 | 後に取り込む方が版を1つ上げ直す。`tenant-export.md` の版の一覧の行も同じ |
| 権限の関門の規則（`DatabasePrivilegeRules.cs`）と権限の一覧（`DatabasePrivilegeManifest.cs`） | PR #874、PR #887、#546 の実装 | 関門のファイルの変更なので `gate-change-approved` が要る。後に取り込む方が行を足し直す |
| 監査の種類（`src/Modules/Zero.Modules.Audit/AuditTypes.cs`） | PR #874、PR #887、#546 の実装 | 後に取り込む方が足し直す。符号は重ならない（`reception.status_reverted`・`reception.status_history_viewed`・`reception.list_refreshed`） |
| 設定の一覧の口（`src/Zero.Kernel/Settings/ITenantSettingListing.cs`） | PR #874 が足す | #874 が先に入れば Reception も実装する。後なら、#874 の側が Reception の設定を一覧に足す |
| `ReceptionEndpoints.cs` の一覧の組み立て（7.4 で1つの関数に分ける） | PR #887（一覧に次回の目安の項目を足す見込み） | 後に取り込む方が、一覧の新しい項目が版の組み立ての中に入っていることを確かめる（RL-16） |
| 危険事象の一覧（`hazards.md`） | PR #887、#546 の設計・実装 | この PR で HZ-157〜166 を足した（11節）。後に取り込む方が、番号の重なりと末尾の変更の記録の衝突を確かめる（先に別の PR が HZ-157 以降を使えば、取り込みの前に付け直す） |
| ADR の番号（ADR-0055） | PR #900 が ADR-0054 | 先に別の PR が 0055 を取れば、取り込みの前に番号を付け直す |

順番の提案：#545 の実装は #539（PR #887）の後に着手すると、`ReceptionEndpoints.cs` の一覧の組み立てを分ける作業が1回で済む。#546 の実装とは同じ周に並べない（どちらも Reception の移行と書き出しの版を足す）。

### 15.2 他の設計メモへの影響（この PR で直したもの）

1. `docs/specs/visit-flow.md` 6.1 の「手での戻しは M3」と 10.1 の `'manual'`：この設計メモを指す（符号は `manual_revert`）。
2. `docs/specs/visit-flow.md` 4.1 の「起動を止める」口：`IEncounterRevertBlockers` を足す（この設計メモの 5.2 を指す）。
3. `docs/specs/appointments.md` 6.1 の「`encounter_reverted` を足す」見込み：足さないことにした（4.3）。同メモに注を足した。
4. 状態の**種類を足す**（REQ-105 の4 の前半、REQ-107 の3 の「栄養指導中」）は、この設計の範囲の外。足すときは、誰が・どの操作で進めるか、会計連携・処方が頼る意味（4.1）とどう並ぶかを決める設計が要る（16節の1）。
5. 前の設計の申し送り（15.3）に、この設計メモを指す注を足した：`prescriptions.md` 15.14 の2、`diseases.md` 12節の未決2・15.14 の3、`billing-link-m3.md` 14.3（会計済みの受付の取消と戻す操作）・14.13 の3、`appointments.md` 6.4 の手順3（戻した「診察中」からの取消での予約。4.3）、`record-corrections.md` 6.6 の予約の箇条（同じ）。
6. `docs/requirements/hazards.md`：HZ-157〜166 を足し（11節）、HZ-109・HZ-115・HZ-127・HZ-129・HZ-142・HZ-152・HZ-153 の「M3-16 で」「M3 で」の記述をこの設計に合わせた（15.3 の表）。「確かめている試験」は受入テストの PR で書き入れる。
7. 実装の PR で直すもの（この PR では直さない）：情報資産の一覧（`docs/operations/information-assets.md`）の Reception の節に `reception.setting_change`（状態の表示名の設定の変更の記録。患者情報なし（理由に患者名を書かない運用）、追記・期間未定、書き出す）を足す（PR #901 のコードレビューの推奨3。完了の定義の情報資産の項目）。`tenant-export.md` の版の一覧の行。HZ-109 が根拠に挙げる試験 `REQ105_2_status_moves_only_by_the_defined_operations_and_there_is_no_way_to_set_it_by_hand` は、手での戻しを作ると名前が中身より広くなるので、名前か中身を直す（試験の変更なので `gate-change-approved`。PR #901 の臨床安全の R7）。

### 15.3 前の設計の申し送りへの答え（PR #901 の臨床安全の S1）

前の設計メモと危険事象の一覧が「M3-16 で決める」と申し送った項目ごとに、この設計で満たすことと満たさないことを書く。満たさない分は ZERO の外での対応が続き、16節の6 の新しいチケットに回す（PM に作ってもらう。最終報告に書く）。

確定と同時の送信（ADR-0038）を有効にした医療機関では、確定から背景の処理の一回り（既定30秒）のうちに仕事ができ、「診察終了」からの戻しは止まる（4.2 の注）。そのため、下の「満たす」は、多くの場面で「確定の直後に気づいたとき」と「確定と同時の送信を使わない医療機関」に限られる。手引きや次の設計で「M3-16 で戻せる」と読まないよう、この限定を各文書の注にも書いた。

| 申し送り | この設計で満たすこと | 満たさないこと（ZERO の外での対応が続く） |
| --- | --- | --- |
| `prescriptions.md` 15.14 の2 (a)：取り違えに別の日に気づいた・正しい患者の当日の受付が既に診察終了（HZ-142） | 正しい患者の**今日の**受付が「診察終了」で、会計連携の側に何も始まっていなければ（送信・照会・確定・終わりのない仕事がない）、医師が「診察中」に戻し、処方を作って確定し、記録を確定し直せる（4.2） | 過去の日の受付（戻せない。4.2）、「会計待ち」・「会計済み」の受付、送信・照会・確定か終わりのない仕事がある「診察終了」の受付。レセコンでの入力・手書きの処方箋で対応し、次の受付で ZERO に記録する |
| `prescriptions.md` 15.14 の2 (b)：誤って取消した処方を、診察終了の受付で出し直す（HZ-142） | (a) と同じ条件で、戻して版1の新しい処方を作れる | (a) と同じ |
| `diseases.md` 12節の未決2：戻した後に増えた病名の版（HZ-127） | 会計連携の行があれば戻せないので、「送った後に」病名の版が増えることはこの設計では起きない（戻した受付には送信の行がない）。戻した後の版は、次の送信（初めての送信）に載る。4.4 の不変条件（診察終了以後の受付の版の集合は変わらない）は、「一度戻した受付は、戻している間に版が増え、再び確定した時点の集合から変わらない」に読み替える | 会計連携の行がある受付で病名を足す道はない（訂正の送信 REQ-505 と次の受付で扱う） |
| `diseases.md` 15.14 の3：誤って取消した病名・診察終了の後の付け直し（HZ-152・HZ-153） | 処方と同じ条件で、戻して付け直せる | 処方と同じ。HZ-153 の「P1 の受付が既に診察終了」も同じ条件の範囲だけ |
| `billing-link-m3.md` 14.3・14.13 の3：誤って会計済みにした受付を `settled` から戻す、`settlement_confirmation` の `UNIQUE (tenant_id, encounter_id)` の扱い（HZ-129） | 戻さないと決めた（4.2。会計済み・会計待ちは台帳の事実と一致させる。ADR-0055 の決定1）。そのため `settlement_confirmation` の一意制約は変えない | 誤って会計済みにした受付・会計済みの後に記録をすべて取消した受付は「会計済み」のまま残り、レセコンの側の取消・返金はレセコンで行う。`ambiguous` の受付を進める手当てもない（「会計待ち」に残り R12 で見つかる） |
| HZ-109「状態の手での戻し（理由つき）は M3」 | 作った（4節、7.2）。理由・職員・時刻を遷移の行に残す | ― |
| HZ-115「まだ確かめていないこと」の1つ目（戻すときに処方の確かめを通すこと） | 「診察終了」へ入る道は記録の確定だけで、処方の下書きの確かめを通る（4.3 の3。RL-11） | ― |
| ADR-0037 の「見直す条件」（手での戻し） | 4.5（ADR-0055 の決定6） | ― |

ADR-0041・ADR-0048 の影響の節（「M3-16 まで ZERO の外での対応」）は、ADR を書き換えず、この表と ADR-0055 の決定6・影響で答える。

## 16. 未決事項

1. 状態の種類を医療機関ごとに足す（REQ-105 の4 の「足したり」、REQ-107 の3）。今の版では作らない。足すときは、足した状態を 4.1 の表のどこに置くか、Orders・会計連携が状態を値と比べる箇所（4.1 の「頼っているもの」）をどう扱うかを先に決める。PM にチケットを作ってもらう（最終報告に書く）。
2. 受付の取消（visit-flow.md 6.4）にも `expectedSequence` を足すか。取消は記録があれば拒むので、古い画面からの取消の害は戻しより小さい。自動の反映を入れた後の画面の確認で、古い表示からの取消が起きやすいと分かれば足す（改善候補）。
3. 表示名を一覧以外の画面がどこから読むか（13節）。14.9 で決めた：`GET /api/reception/status-labels`（認証だけ。患者情報なし）を足す（7.5、8.1、RL-29）。受付一覧を開かずに診察画面・会計連携の画面を開く経路があり、一覧の応答の値の共有だけでは足りないため。
4. 読み直しの間隔（15秒）は、架空データの負荷の測定（12.2 の4）で重ければ延ばす（「数十秒以内」の範囲で30秒まで）。
5. 読み直しで中身を返したときの監査を `reception.list_refreshed` として残すが、件数（行の数）や患者IDを残すかは `reception.list_viewed` に合わせる（今は残さない。今日の一覧だけで、条件を変えて他の患者を順に引き出せないため。visit-flow.md 8節）。
6. 「会計待ち」・「会計済み」・会計連携の行のある「診察終了」・過去の日の受付で、処方・病名を出し直す・付け直す流れ（15.3 の「満たさないこと」）。この設計では、状態を戻すことでは扱わない（会計連携の台帳の事実と状態を食い違わせない。過去の日の受付をどの一覧にも出ない「診察中」にしない）。候補は、(a) 正しい患者の今日の新しい受付（または追加の受付）で処方・病名を出し、会計連携の訂正の送信（REQ-505）と組み合わせる、(b) 受付に結び付かない処方・病名の追加（`diseases.md` 12節の未決1 と同じ論点）、(c) 戻しを会計待ちにも広げ、BillingLink に戻しの出来事を足す（ADR-0055 の見直す条件）。業務の流れの設計（誰がどの画面で、レセコンの側の直しとどう並べるか）が要るので、PM に新しいチケットを作ってもらう（最終報告に書く）。それまでは ZERO の外での対応（レセコンでの入力・手書きの処方箋、次の受付での記録）が続く。HZ-142・HZ-152・HZ-153 の「まだ確かめていないこと」にこのことを書いた。
7. HZ-109 の根拠の試験の名前（`REQ105_2_status_moves_only_by_the_defined_operations_and_there_is_no_way_to_set_it_by_hand`）を、手での戻しの実装の PR で直す（15.2 の7）。
