# 会計連携 BL-8：「他端末使用中」の自動の送り直し、医師の確定と同時の送信、照合の定時実行（背景の処理）

- チケット：#434（リスクA）。この設計メモは受入条件の1つ目（着手前の設計：背景の処理の置き場所、医療機関の分離、同時に動く処理と医事職員の操作の順序）にあたる
- 決定と理由の正本：ADR-0038（背景の処理の置き場所・医療機関の分離・職員の操作との順序・自動の操作の主体）。このメモは、その決定を BL-8 で実装できる細かさにする
- 土台の設計メモ：`docs/specs/visit-flow.md`（6.0 ロックの順、9.2 試行の期限、13節の6）、`docs/specs/billing-link.md`（6.0〜6.4、13節の1）、`docs/specs/billing-link-m3.md`（4.3 設定、6.1〜6.4、9節 BL-8、12節 BL-5、13節 BL-6 の照合。とくに 13.7）、`docs/specs/billing-medical-data.md`（BL-4 の中途データの送信）、`docs/specs/login-source-cleanup.md`（最初の背景の処理）
- 関連するADR：ADR-0038（この設計の決定）、ADR-0012、ADR-0014、ADR-0015、ADR-0021、ADR-0023（決定5・6）、ADR-0035（決定2・7）
- 要求：REQ-503 の2・3、REQ-501 の2・7、REQ-504 の3・4、REQ-502 の1・4
- 危険事象：HZ-107（主）、HZ-106、HZ-111、HZ-123

## 1. 目的と利用場面

M2.5 と BL-1〜BL-6 は、会計連携の送信・送り直し・照合をすべて医事職員の操作で行う。BL-8 では、次の3つを背景の処理（職員の要求なしにアプリが自分で動かす処理）で行えるようにする。

| 誰が・どんな状況で | 背景の処理がすること | この設計で特に守ること |
| --- | --- | --- |
| 医事職員が送った来院・中途データが「他端末使用中」（ORCA で誰かがその患者を開いている）で戻った | 設定した間隔を置いて、設定した回数まで、同じ内容を自動で送り直す。回数を使い切ったら、受付一覧と会計連携の画面に「自動の送り直しを使い切った」と出す | 「不明」は送り直さない（REQ-503 の3）。職員がその間に操作したら、職員の操作が勝つ。送り直しは職員の送り直しと同じ確かめをすべて通る |
| 医療機関が「医師の確定と同時に送る」を選んでいて、医師が記録を確定した | 受付が「診察終了」になったことを見つけ、その受付の来院（持ち主が `zero` のとき）と中途データを、職員の送信と同じ手順で送る。前提（結び付けなど）がそろうまで、その日のうちは待つ | 確定のトランザクションの中で外を呼ばない（ADR-0023 決定6）。確定の操作そのものは何も変えない（REQ-501 の7）。止まったら理由を示す |
| 医療機関が照合の時刻を決めている | 決めた時刻を過ぎたら、その日の照合を自動で1回実行し、結果を照合の表に残す | 照合は読むだけ（BL-6 のまま）。実行した主体を「定時」として残す |

医事職員の操作の形（ボタンと API）は変えない。職員の中途データの送信が必須で受ける「窓で見た内容の印」（`billing-medical-data.md` 6.1a。#543）は、自動の送信では受けず・比べない（人が下見を見ていない）。見分けはサーバーの中の呼び出し元の引数だけで行い、本文の値や印の有無では決めない。自動の送り直しには、職員の送り直しと同じ止まる理由の確かめ（同 6.2。#1039）がかかる。「医師の確定と同時に送る」を選んだ医療機関では、中途データ（処方の明細と、量の変換の結果を含む）は医事職員の下見（billing-medical-data.md の利用場面）を通らずに送られる。HZ-106・HZ-111 の「人が見る」という対策の1段が、この設定のときは外れる（量は決まった規則でしか変換せず、変換できなければ 409 で止まる。レセコンで会計を確定する前に医事職員が中途データを開く。14節）。自動の処理を止めたい医療機関は、設定で止められる（既定は、確定と同時の送信と照合の定時実行は使わない、他端末使用中の自動の送り直しは使う。4節）。

## 2. 受入条件との対応（#434）

| #434 の受入条件 | この設計 |
| --- | --- |
| 1 着手前に、置き場所・医療機関の分離・同時に動く処理と医事職員の操作の順序を設計メモに書き、architect の確認を受ける。長く残る判断なら ADR | 3節（置き場所）、5節（医療機関の分離）、6節（順序）、ADR-0038 |
| 2 「他端末使用中」は間を置いて自動で送り直し、回数を超えたら知らせる。回数と間隔は医療機関の設定 | 4節（設定）、7節、9節（知らせ方） |
| 3 「医師の確定と同時に送る」を設定で選べる（既定は職員の操作）。確定のトランザクションの中で外を呼ばない | 4節、8節 |
| 4 照合を決まった時刻に自動で実行できる（設定） | 4節、10節 |
| 5 自動の処理も「不明」は照会が済むまで送り直さない | 7.1（対象は「他端末使用中」だけ）、8.4、6.3 |
| 6 原因 `encounter_already_linked` の「不明」は、自動の再送・照会の試し直しの対象にしない | 7.1、8.4（BL-8 は自動の照会をしない。11節の1） |
| #432 からの申し送り：照合の実行の主体の列、中途データの照会を順に呼ぶ作りの所要時間 | 10.2、10.3 |

## 3. 置き場所（比べた案と選んだもの）

ADR-0038 の決定1。ここでは BL-8 の当てはめだけを書く。

| 案 | 判断 |
| --- | --- |
| A. BillingLink の中の `BackgroundService`（`internal`）。同じプロセス | **採る**。ADR-0021 の片付け（`LoginSourceStateCleanup`）と同じ形。作業の単位・行単位のセキュリティ・監査の仕組みをそのまま使える |
| B. 別のプロセス（`--worker`） | 採らない（ADR-0038 の根拠）。M4 で部品を別のプロセスに出すときに見直す |
| C. 外の時刻の仕組みから運用者のコマンド | 採らない。仕組みを入れ忘れると黙って動かない |
| D. 共通の土台を Platform か Kernel に置く | 採らない。Platform は医療機関に属さない情報だけを持ち（ADR-0016）、Kernel は医療機関の一覧（Tenancy）を参照できない。医療機関ごとに回す背景の処理を持つモジュールは、Access（`LoginSourceStateCleanup`・`FamiliarSourcesLoader`）と BillingLink の2つなので、モジュールをまたぐ土台は3つ目のモジュールで考える（ADR-0038 決定1 の数え方と見直す条件）。BillingLink の2つの背景の処理は、医療機関の回し方をモジュールの中の `internal` の部品で共有する。#434 の「影響するモジュール」の Platform は変えない |

BillingLink に2つの背景の処理を置く（同じ一回りに入れると、照合の長い実行が送り直しを待たせるため、別々に回す）。

| 名前（仮） | 一回りの間隔 | すること |
| --- | --- | --- |
| `BillingAutomationWorker` | 構成 `BillingLink:Automation:Tick`（既定30秒、10〜300秒の外は起動を止める） | 7節の自動の送り直しと、8節の確定と同時の送信 |
| `ScheduledReconciliationWorker` | 構成 `BillingLink:Automation:ReconciliationTick`（既定5分、1〜60分） | 10節の照合の定時実行 |

- 間隔は、一回りが終わってから次を始めるまでの待ち（一回りが長引いても重ならない）。待ちは実時間で計る（DI の `TimeProvider` は試験で止まる。ADR-0021 の実装と同じ）。いつ動くかの判断は DB の時刻で行う（6.4）。
- 構成 `BillingLink:Automation:Enabled`（既定 true）。試験のホストだけが false にする。false のときは起動時に警告のログを出す（ADR-0038 決定5）。試験は、医療機関ごとの一回り（`RunTenantOnceAsync(tenant, dbNow)` の形。`dbNow` は試験が渡す）を直接呼ぶ。
- 例外は背景の処理の外に出さない（ホストを止めない）。止める合図（アプリの停止）は、一回りの間の待ちと、医療機関の間でだけ見る。外への呼び出しの途中では見ない（6.3 の4）。

## 4. 医療機関の設定（ADR-0014）

`billing_link.setting_change`（設定のモジュールができるまでの仮の置き場所。billing-link-m3.md 4.3）にキーを足す。表の `key` の CHECK は形だけなので移行は要らず、アプリの「知っているキー」（`BillingLinkSettingKeys.IsKnown`）と値の検証を足す。

| キー | 型 | 既定 | 範囲 | 読めないときの値 | 区分 |
| --- | --- | --- | --- | --- | --- |
| `billing_link.send_trigger` | 列挙 `staff_operation`・`on_physician_finalize` | `staff_operation` | ― | `staff_operation` | 安全設定 |
| `billing_link.terminal_busy_resend_max` | 量（回） | 3 | 0〜10（0 は自動で送り直さない） | 既定と最後に有効だった値の小さい方（なければ既定） | 安全設定 |
| `billing_link.terminal_busy_resend_interval` | 量（秒） | 120 | 30〜3600 | 既定と最後に有効だった値の大きい方（なければ既定） | 安全設定 |
| `billing_link.reconciliation_schedule` | 真偽（定時に実行するか） | false | ― | 最後に有効だった値（なければ既定） | 一般 |
| `billing_link.reconciliation_time` | 量（分。`Asia/Tokyo` の0時からの分） | 1140（19:00） | 0〜1439 | 最後に有効だった値（なければ既定） | 一般 |

- 安全設定の「読めないときの値」は、ADR-0014 の「既定と最後に有効だった値のうち厳しい方」。厳しい側は、自動で外へ送ることが少ない側（送信のきっかけは職員の操作、回数は少ない、間隔は長い）とする。
- 既定の回数・間隔は【推測】：ORCA の「他端末使用中」は、ほかの端末がその患者を開いている間に起きる（`docs/research/orca-weborca-api.md` 2.2）。医事職員が開いた画面を閉じるまでの数分を、120秒×3回（約6分）で覆う見立て。医学的な判断ではなく、医療機関が変えられる。
- 変えられるのは `settings.update` を持つ職員（今は管理者。billing-link-m3.md 4.3 と同じ口）。変更は追記だけの記録と監査に残り、安全設定は差の一覧に出る。
- `send_trigger` を `on_physician_finalize` に変えた時刻（設定の変更の行の DB の時刻）より前に診察終了になった受付は、自動の送信の対象にしない（8.1。設定を変えた途端に過去の受付がまとめて送られない）。
- 設定は医療機関ごとに、一回りのはじめにその医療機関のトランザクションの中で読む。一回りの途中で設定が変わっても、その一回りは読んだ値で進め、次の一回りから効く。ただし「他端末使用中」の送り直しの回数・間隔は、ロックの後の確かめ直し（7.2）で読み直す必要はない（回数を減らした直後に1回多く送り直すことはあるが、送り直しそのものは職員の送り直しと同じ確かめを通るので、害は「1回多い」だけ）。

## 5. 医療機関の分離（ADR-0038 決定2 の当てはめ）

1. 一回りのはじめに、新しい DI の範囲で `ITenantDirectory.ListActiveAsync` を読む（`tenancy.tenant` は医療機関で分けない表。いまの医療機関が未設定のまま読める）。読めなければ、その一回りを飛ばして警告のログを出す。
2. 医療機関ごとに新しい DI の範囲を作り、`ITenantContext.SetAsync(tenant)` を1回だけ呼ぶ。その範囲の作業の単位が、トランザクションごとに `set_config('zero.tenant_id', …, true)` を設定する（ADR-0015）。1つの範囲で2つの医療機関を扱わない。
3. 「やること」の照会（「他端末使用中」の送信、診察終了の受付、照合の実行の有無）は、すべてその医療機関のトランザクションの中で、行単位のセキュリティの内側で行う。全医療機関をまとめて読む照会を作らない。所有者・`BYPASSRLS` の接続を使わない。
4. 1つの医療機関の一回りで、外を呼ぶ手順の中心を呼ぶ件数に上限を置く（構成 `BillingLink:Automation:MaxItemsPerTenant`、既定20）。ある医療機関の相手が遅くても、ほかの医療機関が長く待たされないため（医療機関は順に回す。見直す条件は ADR-0038）。
   - 数えるのは、手順の中心を呼んだ件数だけ（7節の送り直し、8.3 の3 の b・c）。見つける段（8.3 の2。仕事の行を作るだけで外を呼ばない）と、待つだけの仕事（8.3 の3 の d）、前提の確かめ直しで手を引いたものは数えない。見つける読み（8.1）と「やること」の読みそのものにも件数の上限を置かない。
   - 上限を超えた分は次の一回りに回す。同じ候補が上限の枠を占め続けないよう、候補は順に回す：背景の処理は、医療機関ごと・処理の種類ごとに、前の一回りで最後に呼んだ候補の位置（仕事は `(detected_at, id)`、送り直しは `(最後の試行の finished_at, 送信の ID)`）をメモリに持ち、次の一回りはその次の候補から始め、終わりまで行ったら先頭に戻る。503 などで終わらない候補が上限より多くあっても、ほかの候補は数回の一回りのうちに必ず呼ばれる。位置はメモリだけでよい（再起動で先頭から始めても、順が変わるだけで抜けは起きない）。
5. 部品に渡す医療機関は、今までどおり、行単位のセキュリティの内側で足した行の `tenant_id` で、`ITenantContext` と同じことを確かめてから渡す（billing-link.md 6.1）。背景の処理の入口で医療機関を引数として部品に渡す新しい経路は作らない。
6. ある医療機関で例外が起きたら、その医療機関の分だけ取り消して次の医療機関に進む。ログには医療機関ID・件数・例外の型の名前・処理の種類だけを出す。患者ID・受付ID・患者番号・相手の受付の識別子は出さない（REQ-501 の6。受付・患者は台帳と監査で辿る）。
7. 医療機関が途中で無効になった場合：一覧は一回りごとに読み直すので、次の一回りから対象にならない。一回りの途中の分は、その医療機関の行単位のセキュリティの内側でしか動かないので、ほかの医療機関に影響しない。

## 6. 同時に動く処理と医事職員の操作の順序（ADR-0038 決定3 の当てはめ）

### 6.1 手順の中心を共有する

送信（来院・中途データ）、送り直し、照合の手順の中心を、HTTP の入口から切り離す。中心は次を引数で受ける。

| 引数 | 職員の要求 | 背景の処理 |
| --- | --- | --- |
| 主体 | `Staff(StaffId)` | `Automatic(種類)`。種類は `auto_on_finalize`・`auto_terminal_busy_resend`・`scheduled` |
| 冪等キー・試行の鍵 | 要求の本文 | 仕事の行から決めた値（6.2） |
| 確かめ直す前提 | なし | 7.2・8.3 の「前提」 |
| 本文の `patientId`（照らし合わせ） | 要求の本文 | 見つけたときに残した値。確定と同時の送信は仕事の行の `patient_id`（8.2）、自動の送り直しは台帳の送信の行の `patient_id`。受付の要約から取り直さない（仕事を作った後に受付と患者の組が変わっていれば、照らし合わせが一致せず 409 で止まる。HZ-106） |

- 権限の確かめ（`billing.operate`）は HTTP の入口に残す。背景の処理は権限の表を通らないが、することは設定で選んだ3つに限られ、どれも職員の操作と同じ手順の中心を通る。
- 手順の中の 409・503 にあたる確かめ（受付の持ち主、結び付け、送る前の確かめ、対応表、送った後の中身の変化、量の変換など）は、背景の処理でも1つも飛ばさない。背景の処理は、これらの結果を「止まった」「待つ」「次の一回りで試す」に読み替えるだけ（7.3・8.4）。

### 6.2 冪等キーと試行の鍵

- 確定と同時の送信：仕事の行（`auto_send_request`、8.2）を作るときに、来院の送信の冪等キーと中途データの送信の冪等キーを1つずつ作って行に持つ。中心は今の「同じ受付・同じ鍵の送信があれば今の状態を返す」で入り直しを受ける。コミットの結果が分からないまま止まっても、次の一回りで同じ鍵で入り直し、送信を二つ作らない。
- 自動の送り直し：試行の鍵を「送信の ID と、次の試行の番号」から決まる値（UUID の版5。名前空間は BillingLink の定数）にする。同じ送り直しを二度試みると、今の「同じ鍵の同じ種類の試行があれば今の状態を返す」（billing-link.md 6.3）に当たり、試行を二つ作らない。

### 6.3 ロックの順と、職員の操作が勝つこと

1. ロックの順は ADR-0023 の決定5 のまま：受付のいまの状態の行（`IEncounterProgress.LockAsync`）→ BillingLink の行 → 監査の連鎖（コミットの直前）。背景の処理のための別のロック（勧告的ロックなど）は足さない。
2. 背景の処理は、ロックの前に「やること」を読み（ロックなしの読み）、ロックを取った後に、自分を動かした前提を確かめ直す。前提が変わっていれば、何も書かずに手を引く（409 の符号も返さない。ログにも出さない。次の一回りで改めて読む）。
3. 前提の確かめ直しは、職員の操作が先に済んだ場合をすべて「手を引く」側に倒す。

| 背景の処理と同時に職員が | 受付のロックで後になった側 | 結果 |
| --- | --- | --- |
| 同じ送信を手で送り直した | 背景の処理 | 前提（最後の試行の番号が n で、結果が「他端末使用中」）が変わっているので手を引く |
| 背景の処理が先に送り直した | 職員 | 職員の送り直しは、今の手順のとおり今の状態を見て判断する（送信中なら 409 `submission-in-progress`、受理なら 409 `already-accepted`） |
| 同じ受付の来院・中途データを手で送った | 背景の処理 | 世代1の送信が別の鍵で既にあるので、確定と同時の送信は「職員が送った」（`superseded`）で終える（8.4） |
| 背景の処理が先に送った | 職員 | 今の手順のとおり 409 `already-submitted`（画面は台帳を読み直す） |
| 受付を取り消した | どちらでも | 取消が先なら、背景の処理は 409 `encounter-cancelled` で止まる（確定と同時の送信は `blocked`）。送信が先なら、取消は BL-5 の取消の確かめ（`IEncounterReceiptCancellationCheck`）のとおり |
| 照会した（「不明」から） | どちらでも | 背景の処理は「不明」に手を出さないので、競わない |

4. 外への呼び出しの取り消しの合図は、アプリの停止の合図とつながない（ADR-0038 決定3）。部品の時間の上限だけで切る。アプリの停止の待ち時間（ホストの既定）より部品の上限が長いと、停止で呼び出しの途中のまま止まることがある。そのときの試行は結果のないまま残り、試行の期限（visit-flow.md 9.2）の後に「不明」として照会に回る（今までと同じ安全な側）。背景の処理は「不明」を送り直さない（7.1）。

### 6.4 時刻

- 「間隔が過ぎたか」「決めた時刻を過ぎたか」「今日か」は、医療機関の一回りのはじめのトランザクションで読んだ DB の時刻（`now()`）で決める。台帳の `started_at`・`finished_at` と同じ時計なので、アプリの時計とのずれが効かない。
- 「今日」は `Asia/Tokyo` の日付（visit-flow.md 13節の1 と同じ固定）。

## 7. 「他端末使用中」の自動の送り直し（REQ-503 の2）

### 7.1 対象

次のすべてに当たる送信だけ。

- 来院の送信（`visit_registration`）か中途データの送信（`medical_data`）で、その受付のその種類の最大の世代の送信。
- 最後の試行の結果が `other_terminal_in_use`（billing-link.md 6.4 の `rejected` の分類の1つ）。
- 最後の試行の結果を書いた時刻（`finished_at`）が、DB の今の時刻の24時間より前でない（背景の処理が長く止まっていた後に、古い送信をまとめて送り直さない）。
- 設定の回数が1以上で、使った回数（7.2）が回数より少ない。
- 最後の試行の後に、自動の送り直しの「止まった」記録（7.3）がない。

対象にしないもの（受入条件5・6）：

- 結果が `unknown` の送信（どの原因でも。`encounter_already_linked`・`duplicate_suspected`・`timeout` を含む）、結果のない試行（送信中・期限切れの「不明」）、`conflict`・`partial`・`not_delivered`・`not_found`・ほかの `rejected` の分類（`rejected`・`auth_failure`）。
- 対象の条件を「最後の試行の結果がちょうど `other_terminal_in_use`」の1つの等式で書き、ほかの結果を並べた除外の式にしない（結果の値が増えても、自動の送り直しの対象が黙って広がらない）。
- 自動の照会（「不明」から照会して確かめる処理）は BL-8 では作らない（11節の1）。

### 7.2 回数・間隔と、確かめ直す前提

- 使った回数：その送信の、最後の「`auto_terminal_busy_resend` でない試行」（職員の送信・送り直し、または確定と同時の送信の試行1）より後にある、主体が `auto_terminal_busy_resend` の試行の数。職員が手で送り直すと、数え直しになる（職員が送り直してまた「他端末使用中」なら、もう一度、設定の回数まで自動で送り直す）。
- 送り直す時機：最後の試行の `finished_at` + 設定の間隔 ≦ DB の今の時刻。
- 送り直しは、職員の送り直し（billing-link.md 6.3、billing-medical-data.md 6.2、billing-link-m3.md 6.1・12.4）の手順の中心を、主体 `auto_terminal_busy_resend`、試行の鍵 6.2 で呼ぶ。受付の行をロックした後に、次を確かめ直す（前提）：
  - 最大の世代の送信が、読んだときと同じ送信である。
  - その送信の最後の試行の番号が、読んだときと同じ n で、その結果が `other_terminal_in_use`。
  - 外れていれば何も書かずに手を引く（6.3 の2）。
- その後の確かめ（結び付け、送る前の確かめ、送った後の中身の変化（BL-5）など）は、職員の送り直しと同じ。

### 7.3 送り直しが止まったとき

| 手順の結果 | 背景の処理の扱い |
| --- | --- |
| 部品を呼び、結果を書いた | 次の一回りで、結果に応じて 7.1 を読み直す（また `other_terminal_in_use` なら、回数が残っていれば次の時機に送り直す） |
| 409（前提の確かめ直し以外。例：`receipt-visit-exists-elsewhere`、送った後の中身の変化、`visit-registration-not-used`、`encounter-cancelled`） | `auto_resend_stop` に1行足す（送信、止まった試行の番号 n、409 の符号）。この送信の自動の送り直しは、職員が次の試行をするまで止まる |
| 503（`receipt-visit-list-unavailable` など、相手の一覧が読めない）、`commit-outcome-unknown`、`attempt-result-not-recorded`、DB の失敗 | 何も書かない。次の一回りで改めて試す（回数を使わない。部品を呼んでいないか、呼んだ試行は台帳に残っているので数えられる） |

- 止まった記録は「止まった理由を医事職員に見せ、同じ 409 を一回りごとに繰り返さない」ためのもので、送信の状態（billing-link.md 6.4 の決め方）は変えない。

## 8. 医師の確定と同時の送信（REQ-501 の2）

### 8.1 見つけ方：確定のトランザクションに何も足さない

| 案 | 判断 |
| --- | --- |
| A. 記録の確定のトランザクションの中で、BillingLink が実装する口を呼び、仕事の行を足す | 採らない。確定の操作が BillingLink の不具合・設定の読みに依存し、REQ-501 の7（レセコンにつながらなくても確定できる）の守りが「BillingLink の DB の書き込みが成功すること」に広がる。Records → BillingLink の向きの口がまた1つ増える |
| B. 背景の処理が、受付の状態の変化（Reception の追記だけの `encounter_status_change`。原因 `record_finalized`）を公開の読みの口で読んで見つける | **採る**。ADR-0023 の決定3（後から変わったことは事実を比べて決める）と同じ考え。確定の操作は何も変わらない。遅れは一回りの間隔（既定30秒）まで |

Reception の `IEncounterDirectory` に公開の読みを1つ足す。

```csharp
/// いまの状態が「診察終了」で、診療日が serviceDate、原因 record_finalized の「診察終了」への変化の時刻が since 以後の受付（取消を除く）。
/// 件数の上限を置かず、当たる受付をすべて返す（並びは変化の時刻・受付IDの順）。
Task<IReadOnlyList<EncounterSummary>> ListRecordFinalizedSinceAsync(DateOnly serviceDate, DateTimeOffset since, CancellationToken cancellationToken);
```

- `since` は「設定を `on_physician_finalize` に変えた時刻」と「今日の0時（`Asia/Tokyo`）」の遅い方。毎回の一回りで、この範囲を最後まで読み切る。
- BillingLink は、返った受付のうち、`auto_send_request` がまだない受付についてだけ仕事の行を作る（8.2。今日の仕事の受付IDを BillingLink の表から1回で読み、引き算する）。

読みの形で比べた案：

| 案 | 判断 |
| --- | --- |
| a. `limit` 件まで、変化の時刻の古い順（最初の案） | 採らない。仕事ができても受付は「診察終了」のまま残る（結び付けを待つ、`blocked`・`expired` で職員がまだ送っていない、など）。こうした受付が `limit` 件たまると、毎回同じ受付が返り、その日の後から確定した受付が見つからない。仕事がないので `automaticSend` は `null` のままで、「自動の対象外」と区別がつかず、送信が黙って抜ける（HZ-107） |
| b. 続きから読める位置（`(変化の時刻, 受付ID)` より後）を引数で渡す | 採らない。変化の時刻は確定のトランザクションの DB の `now()`（トランザクションの始まりの時刻）なので、確定のトランザクションが遅れてコミットすると、位置より前の時刻の行が後から現れ、読み飛ばす |
| c. 件数の上限を外し、今日の分を毎回読み切る | **採る**。対象は1つの医療機関の1日の受付だけで小さい（診療所では多くて数百件）。要約の行は軽い。件数の上限は外を呼ぶ段にだけ置く（5節の4） |

- 実装では、この読みが受付の今の状態の索引（`tenant_id`・診療日）で引けることを確かめる（足りなければ Reception の移行で索引を足す）。

### 8.2 表

`billing_link.auto_send_request`（確定と同時の送信の仕事。確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 非NULL |
| `id` | `uuid` | 主キー `(tenant_id, id)`。監査の対象 |
| `encounter_id` | `uuid` | 非NULL。`UNIQUE (tenant_id, encounter_id)`（1つの受付に仕事は1つ。同時に2つの一回りが見つけても1つだけ） |
| `patient_id` | `uuid` | 非NULL |
| `service_date` | `date` | 非NULL |
| `owner` | `text` | 非NULL、`zero`・`receipt_system`。仕事を作ったときの持ち主の設定の記録（後から辿るためだけ。進め方の分かれ目には使わない。8.3 の3） |
| `visit_idempotency_key` | `uuid` | 非NULL（持ち主を問わず作る。見つけた後に設定が `zero` に変わっても、来院を同じ鍵で送れる） |
| `medical_data_idempotency_key` | `uuid` | 非NULL |
| `detected_at` | `timestamptz` | 非NULL、DB の `now()` |

`billing_link.auto_send_outcome`（仕事の終わり。確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`request_id` | `uuid` | 主キー `(tenant_id, request_id)`（仕事ごとに終わりは1つ）。`auto_send_request` への外部キー（`ON DELETE RESTRICT`） |
| `outcome` | `text` | 非NULL、`submitted`・`superseded`・`blocked`・`expired`・`withdrawn`（設定を職員の操作に戻したので、自動では送らない）・`imported`（取り込んだ医療機関なので、自動では送らない。取り込みだけが書く。15.3） |
| `blocked_code` | `text` | `blocked` のときだけ非NULL（CHECK）。409 の符号（`^[a-z0-9-]{1,64}$`） |
| `blocked_kind` | `text` | `blocked` のときだけ非NULL、`visit_registration`・`medical_data` |
| `decided_at` | `timestamptz` | 非NULL、DB の `now()` |

`billing_link.auto_resend_stop`（自動の送り直しが止まった記録。確定版・保存期間あり・追記だけ。`zero_app` は SELECT・INSERT）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`submission_id`・`after_attempt_number` | | 主キー `(tenant_id, submission_id, after_attempt_number)`。送信への外部キー |
| `stop_code` | `text` | 非NULL、409 の符号か、取り込みが書く `tenant-imported`（15.3）（`^[a-z0-9-]{1,64}$`） |
| `stopped_at` | `timestamptz` | 非NULL、DB の `now()` |

既存の表に足す列（ADR-0038 決定4）：

| 表 | 足す・変える | 制約 |
| --- | --- | --- |
| `submission` | `requested_by_kind text NOT NULL`（既存の行は `staff`）、`requested_by` を NULL 可に | `requested_by_kind IN ('staff','auto_on_finalize')`、`(requested_by_kind = 'staff') = (requested_by IS NOT NULL)` |
| `submission_attempt` | `started_by_kind text NOT NULL`（既存の行は `staff`）、`started_by` を NULL 可に | `started_by_kind IN ('staff','auto_on_finalize','auto_terminal_busy_resend')`、`(started_by_kind = 'staff') = (started_by IS NOT NULL)`。`auto_terminal_busy_resend` は `mode = 'send'` かつ `attempt_number >= 2` のときだけ（CHECK） |
| `reconciliation_run` | `initiator text NOT NULL`（既存の行は `staff`）、`reconciled_by` を NULL 可に | `initiator IN ('staff','scheduled')`、`(initiator = 'staff') = (reconciled_by IS NOT NULL)` |
| `reception.encounter_status_change`（Reception の表。Reception の移行で足す） | `changed_by_kind text NOT NULL`（既存の行は `staff`）、`changed_by` を NULL 可に | `changed_by_kind IN ('staff','system')`、`(changed_by_kind = 'staff') = (changed_by IS NOT NULL)`、`changed_by_kind = 'staff' OR cause = 'billing_submitted'`（`system` は会計連携の送信が受付を「会計待ち」に進めた行だけ） |

**受付の遷移の主体（ADR-0038 決定4 の最後の項目）**：自動の送信（確定と同時の送信の来院、`receipt_system` の医療機関での最初の中途データ）は、職員の送信と同じ手順の中心の中で `IEncounterProgress.BillingSubmittedAsync` を呼び、Reception に遷移 `billing_submitted` を書かせる。今の Reception は遷移の書き手を `EncounterStore.CurrentStaff`（職員がいないと `InvalidOperationException`）から入れ、`changed_by` は NOT NULL なので、このままでは背景の処理が例外で止まる。次のとおりにする。

- Reception の公開の口を、主体を引数で受ける形に変える：`BillingSubmittedAsync(LockedEncounter encounter, Guid submissionId, EncounterTransitionActor actor, CancellationToken cancellationToken)`。`EncounterTransitionActor` は Reception の公開の型で、`Staff(StaffId)` と `System` の2つだけ（BillingLink の自動の種類を Reception に持ち込まない。どの自動の種類かは、遷移の `source_id` が指す送信の `requested_by_kind` で辿る）。
- 手順の中心は、送信の行に書いた主体と同じものを渡す（`staff` なら同じ職員、自動の種類なら `System`）。送り直し（`auto_terminal_busy_resend`）は送信を作らず遷移を書かないので、ここに関わらない。
- Reception は口の中で確かめる：`Staff(x)` は今の利用者の職員が x と同じとき、`System` は今の範囲に職員がいないとき（背景の処理の範囲）だけ受け、ほかは `InvalidOperationException`（不具合。職員の要求の中で `system` と書く道、背景の処理が職員として書く道を作らない。A3 を口の形で防ぐ）。
- ほかの遷移（受付・診察の開始・記録の確定・取消）は今までどおり `CurrentStaff` で書き、`changed_by_kind = 'staff'`。`RecordFinalizedAsync` は変えない。
- 監査 `reception.status_changed` の操作した者は `system`（背景の処理の範囲には利用者がいないので、今の記録の仕組みのまま `system` になる。実装で確かめる）。
- 遷移の `changed_by` を読んで職員を示す今の箇所（`ReceptionEndpoints` の診察の開始・取消の行の読み）は、原因が `examination_started`・`cancelled` の行だけを読むので `system` の行に当たらない。型は `StaffId?` に変わるので、コンパイラが当たる箇所をすべて示す。受付の履歴などで遷移の書き手を示す画面を後で作るときは、`system` を「自動（会計連携）」として示す。

- 確定版の表の列を足すので、移行は列の既定値で既存の行を埋めてから既定値を外す（既存の行の書き換えではなく列の追加。ADR-0015 の「データを書き換える移行」の手順は要らない）。`zero_app` は今のまま UPDATE を持たない。
- 送信の一意の索引 `(tenant_id, requested_by, idempotency_key)` は、`requested_by` が NULL の行を縛らない（PostgreSQL の一意の索引は NULL を別の値と見る）。自動の送信は `(tenant_id, encounter_id, idempotency_key)` の一意の索引と `(tenant_id, encounter_id, kind, generation)` の一意の索引で縛られる（どちらも今ある）ので、新しい索引は足さない。
- 関門の規則（`DatabasePrivilegeRules.cs`）に3つの表の性格（finalized・retention）を足す必要がある。実装の PR では関門のファイルに触れず、PM に依頼する（#432 と同じ）。
- 書き出し（BL-7、`tenant-export.md`）の範囲に3つの表と足した列を入れる（取り込み先で確定と同時の送信をもう一度しない・止まった送り直しをまた始めない）。BL-7 と BL-8 のどちらが先に入っても、後の側が足す。

### 8.3 進め方

一回りごと、医療機関ごとに：

1. 設定を読む。`send_trigger` が `staff_operation` なら、8.3 の2〜3 を飛ばし、終わりのない仕事をすべて、その一回りで `withdrawn` で終える（日の終わりまで `pending` で残さない。`pending` は「そのうち自動で送られる」と読めるので、職員が手で送らず会計が遅れうる）。設定を `on_physician_finalize` に戻しても、`withdrawn` の仕事は進めない（受付ごとに仕事は1つ。8.2 の一意制約）。医事職員が手で送る。
2. 見つける：8.1 の読みで受付を得て、仕事のない受付ごとに1つのトランザクションで：受付の行をロック → いまの状態が「診察終了」で取消でないことを確かめ直す → 仕事の行を足す（一意制約に当たったら、ほかの一回りが先に作ったので何もしない）→ 監査 `billing_link.auto_send_requested`（受付・患者）→ コミット。
3. 進める：終わり（`auto_send_outcome`）のない、今日の仕事ごとに：
   - 上から順に当てはめ、最初に当たったものだけをする。読み（今日の終わりのない仕事）には件数の上限を置かない。手順の中心を呼ぶ b・c だけを 5節の4 の上限で数え（d は待つだけで数えない）、順に回す。
   - a. 中途データの送信（世代1）がその受付に既にある：仕事の鍵のものなら `submitted`、別の鍵（職員の送信）なら `superseded` で終える。
   - b. 結び付け（`visit_link`）がある：中途データの送信の中心を、主体 `auto_on_finalize`・冪等キー `medical_data_idempotency_key` で呼ぶ（持ち主を問わない。結び付けがあるのに来院を送りに行かない）。
   - c. 結び付けがなく、今の設定の持ち主（その一回りのはじめに読んだ値）が `zero` で、来院の送信（世代1）がない：来院の送信の中心を、主体 `auto_on_finalize`・冪等キー `visit_idempotency_key` で呼ぶ。
   - d. それ以外（結び付けがない）：待つ（何も書かない）。`zero` では来院の送信が受理になれば結び付けができる。「他端末使用中」なら 7節の自動の送り直しが受理まで進めうる。`receipt_system` では医事職員がレセコンの受付を結び付けるのを待つ。
   - e. 手順の結果を 8.4 の表で読む。
   - 持ち主で分けるときの正は、今の設定（ADR-0035 決定2「送信のない受付は、設定を変えた後は新しい形」）。仕事の行の `owner` は分かれ目に使わない。一回りのはじめに読んだ後に設定が変わった場合は、手順の中心がロックの後に今の設定で確かめ、409 `visit-registration-not-used` などを返す。8.4 のとおり `blocked` になる（止まる側）。
4. 期限切れ：仕事の `service_date` が今日より前で、終わりのない仕事を `expired` で終える（前提がその日のうちにそろわなかった。医事職員が手で送る）。

確かめ直す前提（ロックの後。手順の中心の今の確かめがそのまま当たる）：来院・中途データのどちらも「世代1の送信がまだない」ことは、手順の中心の手順2（同じ鍵なら今の状態、別の鍵なら 409 `already-submitted`）が受付のロックの後に確かめる。仕事の行は受付ごとに1つなので、ほかに確かめ直す前提はない。8.3 の3 の b・c・d の分かれ目（結び付けの有無・持ち主）はロックの前の読みで決めるが、手順の中心がロックの後に同じことを確かめ直す（`visit-link-missing`、`visit-registration-not-used`、`already-submitted`）。

### 8.4 手順の結果の読み方

| 手順の結果 | 仕事 |
| --- | --- |
| 中途データの送信を作り、部品を呼んだ（結果がどれでも） | `submitted` で終える。結果が「他端末使用中」なら 7節が引き継ぐ。「不明」なら医事職員の照会を待つ（背景の処理は照会もしない・送り直しもしない） |
| 来院の送信を作り、部品を呼んだ（結果がどれでも） | 終えない。次の一回りで 3 を読み直す（受理なら結び付けができて b で中途データへ進む。「不明」「相違」「拒否」なら結び付けができないので、職員が照会・送り直しで受理にするまで d で待ち、日の終わりに `expired`） |
| 409 `already-submitted`（中途データ） | `superseded`（職員が先に送った） |
| 409 `already-submitted`（来院） | 終えない（職員が先に来院を送った。結び付けを待って中途データへ進む） |
| 409 `visit-link-missing`（中途データ） | 終えない（d と同じ。ロックの前と後の間に結び付けの状態が変わった） |
| ほかの 409（例：`physician-link-missing`、`receipt-visit-exists-elsewhere`、`visit-registration-not-used`、`dose-not-convertible`、`medical-data-empty`、`encounter-cancelled`、`patient-link-changed`、`receipt-medical-data-exists`） | `blocked`（符号と、どちらの送信で止まったか）。医事職員が原因を直して手で送る。背景の処理はこの受付をもう送らない |
| 503（一覧が読めない）、`commit-outcome-unknown`、`attempt-result-not-recorded`、DB の失敗 | 終えない。次の一回りで同じ鍵で入り直す |

- 「不明」（どの原因でも）は、背景の処理が照会・送り直しのどちらもしない（受入条件5・6）。来院の送信が「不明」のままなら仕事は d で待ち、日の終わりに `expired` になる。中途データの送信が「不明」なら `submitted` で終わっている（送り直すのは職員の照会の後だけ）。
- 確定と同時の送信は、世代1の送信（初めての送信）しか作らない。送った後に記録が変わったとき（BL-5 の印）の削除・新しい世代は、医事職員の判断のまま（自動にしない）。
- 1つの受付に医師の記録が2つあり、1つ目の確定で送った後に2つ目が確定した場合も同じ（BL-5 の「送った後に変わった」の印が付く）。確定の後に少し待ってから送る形（待ち時間の設定）は 11節の2。

## 9. 医事職員への知らせ方（REQ-503 の2「知らせる」、REQ-502 の1・4）

ZERO には利用者に届ける通知の仕組み（プッシュ・メール）がない。BL-8 では、受付一覧と会計連携の画面（画面B）の状態に出す。どちらも台帳から決め、部品を呼ばない（billing-link.md 8節）。

Reception の公開の型 `BillingLinkStatusView`（来院・中途データのそれぞれの状態）に足す。

| 項目 | 値 | 決め方 |
| --- | --- | --- |
| `automaticResend` | `null`（対象外）か `{state, used, max, nextAt, stopCode}` | 最後の試行が `other_terminal_in_use` のときだけ値を持つ。`state`：`waiting`（回数が残り、次の時機 `nextAt` を待つ）、`exhausted`（使い切った）、`stopped`（7.3 の止まった記録がある。`stopCode`）、`off`（設定の回数が0） |
| `automaticSend`（受付ごと。外側（来院）の層にだけ置き、`MedicalData` の中では常に `null`。`ChangedAfterSubmission` と同じ置き方） | `null`（仕事がない）か `{state, blockedCode, blockedKind}` | `pending`（終わりのない仕事。前提を待っている）、`submitted`、`superseded`、`blocked`（符号と種類）、`expired`、`withdrawn`（設定を職員の操作に戻した。医事職員が手で送る）、`imported`（取り込みで自動の送信を止めた。医事職員が手で送る。15.3） |

- REQ-502 の4 の絞り込み（「拒否」「不明」…）に、「自動の送り直しを使い切った・止まった」「自動の送信が止まった・期限切れ・設定を戻したので送らない」を足す。`rejected`（`other_terminal_in_use`）で `waiting` のものは、職員がすぐ手を出さなくてよいことが分かるように出す。
- 文言・見た目・並べ方は画面設計担当（`billing-link-m3-ui.md` に節を足す）。API と状態の形はこの節を正とする。
- `automaticResend` は来院・中途データのそれぞれの層に置く（送信ごとに決まる）。`automaticSend` は受付ごとに1つなので外側の層だけに置く。
- `exhausted`・`stopped`・`blocked`・`expired`・`withdrawn`・`imported` は、受理・「他端末使用中で待っている」と同じ見た目にしない（成功と失敗を一つにまとめない。REQ-502）。

## 10. 照合の定時実行（REQ-504 の4）

### 10.1 進め方

医療機関ごと、`ScheduledReconciliationWorker` の一回りごとに：

1. 設定を読む。`reconciliation_schedule` が false なら何もしない。
2. DB の今の時刻を `Asia/Tokyo` で表した時刻が `reconciliation_time` 以後で、今日の日付の照合の実行のうち `initiator = 'scheduled'` のものが次のどれでもないときに、今日の日付で照合を実行する：
   - `outcome = 'completed'` のものがある（今日はもう済んだ）。
   - 3件以上ある（読めない日が続くときに試し続けない）。
   - 最後のものの `reconciled_at` が1時間以内（`could_not_reconcile` の後、すぐには試し直さない）。
3. 照合の手順の中心（billing-link-m3.md 13.6）を、主体 `scheduled` で呼ぶ。手順は手での照合と同じ（読むだけ。台帳にも相手にも書かない）。結果は `reconciliation_run`（`initiator = 'scheduled'`、`reconciled_by` は NULL）と `reconciliation_item` に残し、監査 `billing_link.reconciled` の操作した者は `system`。

- 対象の日は「今日」だけ。アプリが止まっていて決めた時刻から日付が変わるまで動けなかった日は、定時の照合が抜ける（警告のログを出す）。医事職員は手で照合できる（BL-6 のまま）。過去の日を後から自動で埋めることはしない（11節の4）。
- 照合の結果を医事職員に届ける仕組みはない（9節）。画面の照合の一覧（BL-6 の画面のチケット）に、今日の定時の照合の結果（件数と `could_not_reconcile`）が出るようにする（画面設計担当）。
- 複数のプロセスが同時に動いた場合、同じ日に定時の照合が2回記録されうる。照合は読むだけで、それぞれが全部の行を持つ（billing-link-m3.md 13.6）ので害はない（ADR-0038 の影響）。一意の索引で止めることはしない（止めると、2つ目が結果を全部捨てる作りになる）。

### 10.2 実行した主体の列（#432 の申し送り）

`reconciliation_run.reconciled_by` は職員を必須にしていた。`initiator`（`staff`・`scheduled`）を足し、`reconciled_by` は `staff` のときだけ非NULL にする（8.2 の表）。API の応答（billing-link-m3.md 13.5）に `initiator` を足し、`reconciledBy` は `scheduled` のとき `null` にする。画面は「定時（自動）」と示す（画面設計担当）。

### 10.3 中途データの照会を順に呼ぶ作りの所要時間（PR #482 のコードの推奨3）

- 定時の照合は背景で動くので、所要時間が長くても職員の要求を待たせない。手での照合（`POST /api/billing/reconciliations`）は今のまま要求の中で待つ。
- 照合の手順の中心は、外への呼び出しの間 DB の接続を持たない（billing-link-m3.md 13.6 の手順2・4 はトランザクションの外）ので、所要時間が長くても接続のプールを使い切らない。
- 中途データの照会を並べて呼ぶこと（同時の呼び出し）は BL-8 では作らない。相手（ORCA）が同時の要求をどこまで受けるかが分かっていない（M4 の実接続で測る。billing-link-m3.md 11節の5）。受付が多い医療機関では、定時の照合の時刻を医事職員の作業の終わりより前に置かないよう、設定の画面と手引きに書く。
- 1件でも読めなければ実行全体を `could_not_reconcile` にする作りは変えない（「食い違いなし」と取り違えないため。BL-6 の受入条件6）。定時の実行は、10.1 の2 のとおり1時間後に試し直す。

## 11. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 自動の照会（「不明」を照会して確かめる処理） | BL-8 では作らない。REQ-503 の3 は「不明」で送り直さないことを求めるが、照会を自動にすることは求めていない。時間切れ直後の照会は、実際の相手では照会の後に登録されうる（billing-link.md 13節の9）ので、M4 の `inquiry-too-early` と一緒に決める。作るときも、原因 `encounter_already_linked` は対象にしない（billing-link-m3.md 6.2） |
| 2 | 確定の後に少し待ってから送る（医師が確定の直後に誤りに気づく場合） | 置かない（REQ-501 の2 は「確定と同時」）。送った後に記録が変わった場合は BL-5 の印と削除・新しい世代で扱える。運用で困ると分かったら、待ち時間を医療機関の設定（量・秒）として足す |
| 3 | 「他端末使用中」の自動の送り直しを、医事職員が1件ずつ止める操作 | 置かない。回数の上限で止まり、職員はいつでも手で送り直せる（数え直しになる）。止める操作が要ると分かったら、`auto_resend_stop` に職員の止めた記録（符号 `stopped-by-staff`）を足す形で作れる |
| 4 | 定時の照合が抜けた日の後からの実行 | 作らない（10.1）。抜けたことはログと照合の一覧（今日の定時の結果がない）で分かる |
| 5 | 医療機関の数が多いときの一回りの時間 | 医療機関を順に回し、件数の上限で区切る（5節の4）。一回りが間隔を超えるようになったら、医療機関ごとに並べて動かす（ADR-0038 の見直す条件） |
| 6 | 確定と同時の送信の `receipt_system` で、医事職員がレセコンの受付を結び付けるのが日をまたいだ場合 | 仕事は日の終わりに `expired`（8.3 の4）。過去の日の受付を結び付けた後は、医事職員が手で送る |
| 7 | `on_physician_finalize` の医療機関で、診察終了なのに仕事のない受付（背景の処理が止まっている・設定が読めない）を「まだ見つけていない」と分けて見せる | BL-8 では作らない。`automaticSend = null` のままなので区別がつかない。診察終了から一回りの間隔の数倍を過ぎても仕事がない受付を絞り込める形を、14節の新しい危険事象の対策として analyst と画面設計担当に渡す |
| 8 | 書き出した後も移行元が動いていると、移行元の自動の処理が送った分は書き出しにない（取り込み先では「未送信」に見える） | 取り込み先の側は、取り込みで自動の処理を止めるので二重に動かない（15.3）。移行元の側は、HZ-306 の「書き出しの後に元の環境で送った分」と同じ形で、職員の手を経ずに起きる点だけが違う。会計連携を使う医療機関の引っ越しでは「書き出しの前に、移行元で自動の処理を止める（`send_trigger` を `staff_operation`、`terminal_busy_resend_max` を 0、`reconciliation_schedule` を false）か、医療機関を無効にする」を手順に書くよう、`tenant-export.md` の運用の節の直しを PM に渡す（その直しでチケットを起こす）。14節で analyst に HZ-306 への書き足しを頼む |
| 9 | 見つける段（8.3 の2）の1件ごとのトランザクションが、同じ受付で毎回例外になる場合 | BL-8 では扱いを決めない。その段は受付をロックして状態を確かめ、仕事の行を1行足すだけで外を呼ばず、受付の中身に左右される確かめがないので、1件だけが毎回失敗する形は今のところ見当たらない。起きると、その医療機関の一回りが毎回その段で取り消される（14節の「自動の処理が知らせなく止まる」の一つ）。実装で見つける段も順に回す形にできるなら、そうしてよい |

## 12. どう確かめるか

### 12.1 自動の試験（名前に BL8 と番号を入れる）

| 番号 | 確かめること | 受入条件 |
| --- | --- | --- |
| BL8-01 | 「他端末使用中」の送信を、間隔の後に自動で送り直す（来院・中途データの両方）。間隔の前には送り直さない（`dbNow` を渡して確かめる） | 2 |
| BL8-02 | 設定の回数を使い切ったら送り直さず、状態の `automaticResend.state = exhausted`。回数0なら `off` で送り直さない | 2 |
| BL8-03 | 職員が手で送り直すと使った回数が数え直しになる。職員が送り直した後（最後の試行が変わった後）、背景の処理は前提の確かめ直しで手を引き、何も書かない | 2、順序 |
| BL8-04 | 結果が `unknown` の送信（原因 `timeout`・`duplicate_suspected`・`encounter_already_linked` のそれぞれ）、結果のない試行、`conflict`・`partial` の送信を、背景の処理が送り直さない・照会しない | 5・6 |
| BL8-05 | 自動の送り直しが 409（例：送る前の確かめで `receipt-visit-exists-elsewhere`、送った後の中身の変化）で止まると `auto_resend_stop` が1行でき、次の一回りで繰り返さない。503 では何も書かず次の一回りで試す | 2 |
| BL8-06 | `send_trigger = on_physician_finalize` で、医師の確定の後の一回りで、`zero` は来院 → 受理 → 中途データの順に送る。`receipt_system` は結び付けがあれば中途データを送り、なければ待ち、結び付けの後の一回りで送る | 3 |
| BL8-07 | 既定（`staff_operation`）では確定しても何も送らない。設定を変える前に診察終了になった受付は対象にしない | 3 |
| BL8-08 | 記録の確定の操作は、BillingLink の部品が応答しない・BillingLink の表が書けないときも成功する（確定のトランザクションに BillingLink の処理がない） | 3、REQ-501 の7 |
| BL8-09 | 確定と同時の送信と職員の送信が同時に来ても、送信は1つだけ（試験で2つの作業を並べ、受付のロックで順になることを確かめる）。職員が先なら `superseded`、背景の処理が先なら職員は 409 `already-submitted` | 順序 |
| BL8-10 | 確定と同時の送信が 409（対応表がない・量の変換ができないなど）で `blocked` になり、符号と種類が状態に出る。日をまたいだ仕事は `expired` | 3 |
| BL8-11 | コミットの結果が分からないまま止まった（試験で注入）後の一回りで、同じ冪等キー・試行の鍵で入り直し、送信・試行を二つ作らない | 順序 |
| BL8-12 | 医療機関の分離：2つの医療機関の一回りで、片方の送信・受付・設定がもう片方の処理に現れない。片方の医療機関の例外がもう片方の処理を止めない。部品に渡る医療機関が行の `tenant_id` と同じ | 1 |
| BL8-13 | 定時の照合：時刻の前は動かず、後に1回動き（`initiator = scheduled`、`reconciled_by` NULL、監査の操作した者 `system`）、同じ日にもう動かない。`could_not_reconcile` の後は1時間後に試し直し、3回で止める。設定が false なら動かない | 4 |
| BL8-14 | DB の CHECK：主体の種類と職員の列の組（`staff` で職員が NULL、自動で職員がある行を拒む）、`auto_terminal_busy_resend` は試行1にならない、`auto_send_outcome` の `blocked` と符号の組、`outcome` の値の範囲（`withdrawn` を含む）。NULL にできる列を NULL にした行を当てて拒まれることを確かめる | 主体 |
| BL8-15 | 設定の検証（範囲の外・型違いを拒む）と、読めないときの値（安全設定は厳しい方） | 2・3・4 |
| BL8-16 | ログに患者ID・受付ID・患者番号・相手の識別子が出ない（背景の処理のログを集めて照らす。billing-link.md 9節と同じ形） | REQ-501 の6 |
| BL8-17 | 件数の上限で送信が抜けない：`MaxItemsPerTenant` を2にする。(5) 手順の中心が毎回例外を投げる候補（故障を差し込む）が1件あっても、同じ医療機関のほかの候補が数回の一回りのうちに進む（15.1 の (1) の続き：順に回す位置は呼ぶ前に進める）。(1) `receipt_system` で結び付けを待つ「診察終了」の受付を3件残したまま、後から別の受付を確定すると、次の一回りでその受付に仕事ができ、結び付けの後に送られる。(2) `zero` で3件を確定すると、数回の一回りで3件すべてに仕事ができ、すべて送られる。(3) 503 を返し続ける仕事が3件あるとき、どの仕事も2回の一回りのうちに一度は手順の中心を呼ばれる（順に回す）。(4) 変化の時刻が、すでに仕事のある受付より前の受付（遅れてコミットした確定を模す）にも仕事ができる | 3、HZ-107 |
| BL8-18 | 設定を `staff_operation` に戻すと、その一回りで終わりのない仕事がすべて `withdrawn` になり、状態に `withdrawn` が出る。`on_physician_finalize` に戻しても進めない | 3 |
| BL8-19 | 確定と同時の送信の照らし合わせは仕事の行の `patient_id`、自動の送り直しは送信の行の `patient_id` を使う：仕事を作った後に受付の患者の組を変えると、409 で `blocked` になり送られない（受付の要約から取り直していない） | 3、HZ-106 |
| BL8-20 | 見つけた後に持ち主の設定を `receipt_system` から `zero` に変えると、結び付けのない仕事は来院を `visit_idempotency_key` で送る。結び付けがある仕事は、持ち主を問わず来院を送らずに中途データを送る | 3、ADR-0035 決定2 |
| BL8-21 | 書き出し・取り込み：自動の処理の行（仕事・終わり・止まった記録・主体の種類・定時の照合・受付の遷移の主体・新しい設定のキー）が往復で同じになり（取り込みが足す行を除く）、版4の行は `staff` として読み、取り込みで自動の処理が止まり、組の合わない行・範囲の外の設定の値を拒む。細目は 15.3 の最後 | 2・3・4、HZ-306・HZ-307 |
| BL8-22 | 受付の遷移の主体：確定と同時の送信（`zero` の来院、`receipt_system` の最初の中途データ）で受付が「会計待ち」になり、その遷移は `changed_by_kind = 'system'`・`changed_by` NULL、監査 `reception.status_changed` の操作した者は `system`。職員の送信の遷移は `staff` で送信の `requested_by` と同じ職員。DB の CHECK が、`system` で職員のある行、`staff` で職員のない行、原因 `billing_submitted` 以外の `system` の行を拒む。口の確かめ：職員の要求の範囲で `System` を、職員のいない範囲で `Staff` を渡すと例外になる（8.2 の「受付の遷移の主体」） | 3、主体 |

- 試験のホストは背景の処理を止め（3節）、医療機関ごとの一回りを直接呼ぶ。時機の判断は `dbNow` を渡して確かめ、実時間を待たない。
- 関門を弱めない：既存の試験の期待値を変えるのは、台帳の列が増えて応答に `initiator` などが足される分だけ（緩めではない。PR に理由を書く）。

### 12.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

1. 開発の初期データの医療機関で、模擬の相手に「他端末使用中」を2回返させ、受付一覧の状態が「待っている」→ 3回目で受理、になるまでを画面で見る。回数を1にして「使い切った」が出ることを見る。
2. `send_trigger` を `on_physician_finalize` に変え、医師で記録を確定し、医事職員の操作なしに受付一覧で「会計待ち」と受理が出るまでを見る（`zero` と `receipt_system` の両方。`receipt_system` は結び付けの前は待ち、結び付けた後に送られる）。
3. 照合の時刻を数分後にして、時刻の後に照合の一覧に定時の実行が1つ出ることを見る。
4. 背景の処理のログを読み、患者の情報が出ていないことを見る。
5. アプリを止めて起動し直し、待っていた送り直し・仕事が続きから進むことを見る。

## 13. 他の設計メモから変えるところ

| 箇所 | 変えること |
| --- | --- |
| visit-flow.md 13節の6 | 決めた：この設計メモと ADR-0038 |
| billing-link.md 3.1・13節の1 | 送信は要求の中で待つまま（職員の操作）。背景の処理は同じ手順の中心を使う（6.1）。送信を背景に移すことはしない |
| billing-link-m3.md 9節 BL-8、13.7 | 照合の主体の列（10.2）、所要時間（10.3） |
| billing-link-m3.md 13.2・13.5 | `reconciliation_run` に `initiator`、`reconciled_by` を NULL 可（10.2） |
| visit-flow.md 5.3・billing-link.md 5.1 の送信・試行の表 | 主体の種類の列（8.2） |
| visit-flow.md 5.1 `reception.encounter_status_change`、4.2 の `IEncounterProgress` | 遷移の主体の種類 `changed_by_kind`、`BillingSubmittedAsync` が主体を引数で受ける（8.2 の「受付の遷移の主体」） |
| tenant-export.md 5.4・14節・3.3節の表（Reception の遷移の書き手） | 形の版5（15.3。BL-7 が先に入ったので BL-8 が足す）。`status_changed_by_mismatch` の版5の規則、取り込みで自動の処理を止める行 |
| tenant-export.md 4.2節の表（表ごとの割り当て） | `reception.encounter_status_change` は `changed_by_kind` を足して書き出す（版5）。`billing_link` の3つの表（`auto_send_request`・`auto_send_outcome`・`auto_resend_stop`）は書き出す。取り込みが足す行（終わりのない仕事・仕事のない診察終了の受付への `imported`、「他端末使用中」の送信への `tenant-imported` の止まった記録）は、4.2節の「作り直す行」と同じ扱い（取り込みの同じトランザクションで、決まった規則で足す。15.3）。#434 の PM の記録の推奨3 |

## 14. 危険事象の一覧への書き足し（BL-8 の実装の PR で analyst に頼む）

- HZ-107（二重の登録・取り違えた受理、届いていない会計に気づかない）：対策に「背景の処理は職員の操作と同じ手順の中心を通り、前提をロックの後に確かめ直す（6.1・6.3）」「『不明』を自動で送り直さない・照会しない（7.1・8.4）」「見つける読みに件数の上限を置かず、外を呼ぶ件数の上限は順に回す（8.1、5節の4）」を足す。置く予定の試験として BL8-03・04・09・11・12・17 を書く。まだ確かめていないこと：アプリの停止で呼び出しの途中で止まった試行（6.3 の4）が、実際の相手で届いていた場合の扱いは、今までの「不明 → 照会」に頼る。
- HZ-111（訂正前の内容の会計）：確定と同時の送信は世代1だけを作り、送った後の変化は BL-5 の印と職員の判断に残す（8.4）。
- HZ-106・HZ-111：「医師の確定と同時に送る」では、医事職員の下見（送る前に中途データを見る）を通らない。人が見る対策の1段が設定しだいで外れることを書く（1節）。照らし合わせの値は見つけたときに残した値（6.1、BL8-19）。
- 新しい形として「自動の処理が知らせなく止まる」（背景の処理が止まっている・設定が読めない）：状態の `automaticResend`・`automaticSend` に出ない限り職員は気づけない。背景の処理を止めたときの警告のログ（3節）と、照合の一覧の「今日の定時の結果がない」で気づく。必須の直しの前の設計（8.1 の案 a）では、背景の処理が正常に動いたまま件数の上限で送信が抜ける形もあった（直した。BL8-17）。危険事象として足すかを analyst に判断してもらう。対策の候補として、11節の7（診察終了なのに仕事のない受付を分けて見せる）を渡す。
- HZ-306（取り込み先での二重の送信・送り漏れ）：対策に「取り込みで、終わりのない仕事を `imported` で終え、『他端末使用中』の送り直しを止める（15.3）」を足す。「まだ確かめていないこと」の「書き出しの後に元の環境で送った分」に、移行元の自動の処理が職員の手を経ずに送る形（11節の8）と、運用の手順の直しのチケットを結び付ける。置く予定の試験として BL8-21 を書く。
- HZ-307（取り込めない）：自動で送った受付（遷移の主体が `system`）と、新しい設定のキーを既定でない値にした医療機関の書き出しが取り込めること（15.3、BL8-21）を、置く予定の試験として書く。
- 新しい形として「設定を戻した後の仕事」：`withdrawn` で終えて状態に出す（8.3 の1、BL8-18）。足すかを analyst に判断してもらう。

## 15. 受入テスト（PR #486）との照合と、実装の前に決めた細部

PR #486（実装前の受入テスト。`tests/Zero.Api.Tests/BillingLink/Issue434*.cs`）は、この設計メモが決めていなかった細部を推測して書いている（`Issue434Base.cs` の冒頭と PR 本文の「推測した点」）。実装者が迷わないよう、ここで決める。15.1・15.2 は名前・形・範囲を決めるだけで、1〜14節の決定を変えない。15.3 を決める中で、自動の送信が書かせる受付の遷移の書き手が決まっていない（PR #484 からの漏れ）と分かったので、8.2 に「受付の遷移の主体」を足し、ADR-0038 決定4 に同じ形を足した（覆すのではなく、主体の種類を残す行の範囲を広げる）。

### 15.1 推測した点への答え

| PR #486 の推測 | 決めたこと | 受入テストとの関係 |
| --- | --- | --- |
| (1) 背景の処理の入口 | 名前は3節の仮の名前のまま確定する：`BillingAutomationWorker`（送り直しと確定と同時の送信）、`ScheduledReconciliationWorker`（照合の定時実行）。どちらも `internal sealed`、`BackgroundService` を継ぎ、`AddHostedService` で登録する（`LoginSourceStateCleanup` と同じ。構成 `Enabled = false` でも DI に実体はある）。入口は `internal Task RunTenantOnceAsync(TenantId tenant, DateTimeOffset? dbNow, CancellationToken cancellationToken)` と `internal Task RunOnceAsync(DateTimeOffset? dbNow, CancellationToken cancellationToken)`。`dbNow` が null なら、その医療機関の一回りのはじめのトランザクションで DB の `now()` を読む（6.4）。null でない値を渡すのは試験だけ。`RunOnceAsync` は5節の1 の一覧を読み、医療機関ごとに `RunTenantOnceAsync` を呼ぶ。順に回す位置（5節の4）は実体のフィールドに持つ | 推測どおり。`InternalsVisibleTo` は `Zero.Api.Tests` にあるので、実装の PR で反射をやめて直接呼ぶ形に直せる（PM の申し送りの「入口を反射で探す箇所を直す」） |
| (1) の続き：例外の出し方（`Issue434Base.InvokeAsync` の `tolerateErrors` のコメント「決めていない」） | `RunTenantOnceAsync` が、その医療機関の分の例外を受け止める：やりかけのトランザクションを取り消し、5節の6 の形でログ（Error）を出し、例外を外に出さずに戻る。外に出すのは、アプリの停止の合図による `OperationCanceledException` だけ。したがって `RunOnceAsync` も医療機関の失敗では例外を出さない（5節の6・3節の「例外は背景の処理の外に出さない」）。**ただし失敗を黙らせない**：`RunTenantOnceAsync` は `Task<BillingAutomationTenantRun>`（`internal`。受け止めた例外の型の名前を持つ。なければ null）を返し、`RunOnceAsync` は医療機関ごとの結果の一覧を返す。背景の処理の本体は戻り値を使わない（ログだけ）。試験は戻り値で失敗を見る。**順に回す位置**（5節の4）は、手順の中心を呼ぶ前に、その候補まで進める。1件の候補が毎回例外を投げても、次の一回りはその次の候補から始まるので、同じ医療機関のほかの候補が止まり続けない（いわゆる毒の1件。BL8-17 の (5)）。見つける段（8.3 の2）の1件ごとのトランザクションが毎回失敗する場合は、まだ扱いを決めていない（11節の9） | `tolerateErrors: true` の試験はそのまま通る。**`tolerateErrors: false` は、例外が外に出なくなるので今のままでは意味を失う**。実装の PR で `Issue434Base` を、`tolerateErrors: false` の一回りの後に戻り値の失敗が null であること（あわせて、背景の処理のカテゴリーで Error のログが出ていないこと。土台の `LevelLog`）を確かめる形に直す（受入テストの基盤の直し。期待値を強める側で、緩めではない）。BL8-16 の「例外の経路のログも見る」は、`RunTenantOnceAsync` が出すログを照らすことになる（意図どおり）。BL8-12 の「片方の失敗が他方を止めない」は `RunOnceAsync` で確かめられる |
| (2) 設定の値の JSON の形 | 推測どおり：`send_trigger` は文字列、`terminal_busy_resend_max`（回）・`terminal_busy_resend_interval`（秒）・`reconciliation_time`（分）は JSON の整数（小数・文字列の数は型違いで 400）、`reconciliation_schedule` は真偽。口は今の仮の置き場所 `PUT /api/settings/{key}`（billing-link-m3.md 4.3）。範囲の外・型違いは 400 で、記録を足さない | 推測どおり |
| (3) 状態の置き場所 | 9節のとおり。`automaticResend` は来院の層（GET …/billing-submissions の `state`、受付一覧の行の `billing`）と中途データの層（`medicalData`）のそれぞれ。`automaticSend` は外側だけ（中途データの層では常に null） | 推測どおり |
| (4) 構成の値の形 | `Tick`・`ReconciliationTick` は TimeSpan（`"00:00:30"` の形）、`Enabled` は真偽、`MaxItemsPerTenant` は整数で範囲 1〜200（既定20。設計メモが範囲を決めていなかった）。範囲の外は起動を止め、エラーの文に構成のキーの名前（`BillingLink:Automation:Tick` など）を入れる（値そのものは入れてよい。患者の情報ではない） | 推測どおり。`MaxItemsPerTenant` の範囲の外の起動の試験は、実装の PR で足す（`AutomationStartupTests` に 0 と 201） |
| (5) 照合の実行の応答の項目名 | `initiator`（`"staff"`・`"scheduled"`）と `reconciledBy`（`scheduled` なら `null`）。一覧と1件の応答の両方に置く | 推測どおり |
| (6) 監査 | 確定と同時の送信の仕事：action `billing_link.auto_send_requested`、actor_kind `system`（操作した者の列は NULL。`ck_audit_entry_actor_user` の `system` の組）、`patient_id` はその患者、対象は仕事の行（`auto_send_request` の `id`）。定時の照合：action `billing_link.reconciled`（手での照合と同じ）、actor_kind `system`、`target_id` は実行の ID。自動の送信・送り直しの試行そのものの監査は、職員の送信・送り直しと同じ action で、actor_kind を `system` にする | 推測どおり |
| (7) 読めないときの値の作り方 | 試験の作り方なので設計は関わらない。4節の「読めないときの値」は、最新の revision の値が読めないとき（JSON でない・型違い・範囲の外）に当てる | ― |
| (8) BL8-19 の作り方 | ZERO に受付の患者を付け替える口がないので、管理用の接続で仕事の行・送信の行の患者を変えて模すのは妥当（照らし合わせの値をどこから取るかだけを確かめる試験）。6.1 の表のとおり | ― |
| (9) 自動の送り直しが 409 で止まったときの BL8-19 | 推測どおり：送り直しの側の照らし合わせの不一致（409 `patient-link-changed` など）は 7.3 の「409（前提の確かめ直し以外）」で、`auto_resend_stop` に1行 | 推測どおり |
| (10) BL8-16 で照らすログの範囲 | 推測どおり（背景の処理の一回りの間のログ） | ― |

### 15.2 BL8-09 の来院の側の期待値（順序）

PR #486 の `BL8_09_an_automatic_and_a_staff_visit_send_racing_on_the_encounter_lock_make_one_visit_registration` は、職員の送信が 200 と 409 のどちらでもよい形にしている（PM の申し送り：「順序が決まったら絞る」）。

- この設計が約束するのは、受付のロックで後になった側の扱い（6.3 の表）と、「来院の送信は1つ、中途データの送信は1つ」まで。どちらがロックを先に取るかは約束しない（PostgreSQL の行のロックを待つ順に頼らない。ADR-0038 決定3 は別のロックを足さず、受付の行のロックに並ぶだけ）。
- したがって、期待値は「どちらが先か」で固定せず、組で絞る：
  - 職員が 200 なら、来院の送信の `requested_by_kind` は `staff`。途中の経路によらず（背景の処理が来院の手順で 409 `already-submitted` を受けて終えずに待つ場合も、検出の段で後になり来院を呼ばずに b へ進む場合もある）、最後には中途データが `auto_on_finalize` で送られ、仕事は `submitted`。試験は途中の 409 を当てにせず、最後の状態だけを確かめる。
  - 職員が 409 `already-submitted` なら、来院の送信の `requested_by_kind` は `auto_on_finalize`、中途データも `auto_on_finalize`、仕事は `submitted`。受付の遷移 `billing_submitted` の主体は、来院の送信と同じ（200 なら `staff` でその職員、409 なら `system`。8.2 の「受付の遷移の主体」）。
  - どちらでも、職員の要求は 200 か 409 `already-submitted` のどちらかだけ（ほかの 409・500 にならない）。
- 実装の PR で、この組の形に絞る（試験の期待値を強めるだけで、緩めではない）。

### 15.3 書き出し・取り込み（BL-7 が先に入った）

8.2 の最後の項目「BL-7 と BL-8 のどちらが先に入っても、後の側が足す」のとおり、BL-7（#433）が先に main に入った（`tenant-export.md` 14節、形の版4）ので、BL-8 の実装の PR が足す。PR #486 はこの部分の試験を持たない（PR 本文「BL-7 の書き出しの表・型には触れていません」）ので、実装の PR で試験を足す（下の BL8-21）。

- 形の版を5に上げる（`tenant-export.md` 5.4「足すだけの変更も上げる」）。読める版は `[1, 2, 3, 4, 5]`。
- 足す項目（`PortableItemType.FieldsSinceFormatVersion` = 5）：
  - `billing_link.submission` に `requestedByKind`。`requestedBy` は `requestedByKind = staff` のときだけ値を持ち、ほかは null。
  - `billing_link.submission_attempt` に `startedByKind`。`startedBy` は同じく `staff` のときだけ。
  - `billing_link.reconciliation_run` に `initiator`。`reconciledBy` は `staff` のときだけ。
  - 版1〜4の行にはこれらがないので、取り込みでは `staff` として読む（版4までの行はすべて職員の操作）。版4以下を名乗りながらこれらの項目を持つ書き出しは、知らない項目として拒む。
- 足す項目の種類（`SinceFormatVersion` = 5。ファイルは `billing_link/<表の名前>.ndjson`。版1〜4では0件として読む）：

| 項目の種類 | 項目 | 並べ方 |
| --- | --- | --- |
| `billing_link.auto_send_request` | `id`, `encounterId`, `patientId`, `serviceDate`, `owner`, `visitIdempotencyKey`, `medicalDataIdempotencyKey`, `detectedAt` | `id` |
| `billing_link.auto_send_outcome` | `requestId`, `outcome`, `blockedCode`, `blockedKind`, `decidedAt` | `requestId` |
| `billing_link.auto_resend_stop` | `submissionId`, `afterAttemptNumber`, `stopCode`, `stoppedAt` | `submissionId`, `afterAttemptNumber` |

- Reception の項目を1つ足す（`FieldsSinceFormatVersion` = 5）：`reception.encounter_status_change` に `changedByKind`（`staff`・`system`）。`changedBy` は `staff` のときだけ値を持ち、ほかは null。版1〜4の行にはないので `staff` として読む。版4以下を名乗りながらこの項目を持つ書き出しは、知らない項目として拒む。Reception の取り込みは、値の範囲と 8.2 の CHECK の組（`system` は原因 `billing_submitted` の行だけ、`system` なら `changedBy` が null）を確かめ、`staff` の行だけ職員の実在を確かめる（`tenant-export.md` 3.3節の表の Reception の行）。`PortableBillingSubmittedTransition` は `ChangedBy` を `StaffId?` にし、`ChangedByKind` を足す。
- 取り込みで確かめること（`tenant-export.md` 14.5 に足す）：
  - 主体の種類が `staff` の行だけ、今までどおり職員の実在と時点の `billing.operate` を確かめる。自動の種類の行は、職員の列が null であること（DB の CHECK も止めるが、取り込みの確かめで規則の符号を付けて先に拒む）。値の範囲は 8.2 の CHECK と同じ。
  - **受付の遷移の書き手（`billing_link.status_changed_by_mismatch` の版5の規則）**：遷移 `billing_submitted` の主体の種類と、`sourceId` の送信の主体の種類が対応すること：送信が `staff` なら遷移も `staff` で `changedBy` が送信の `requestedBy` と同じ（今の規則）。送信が自動の種類（`auto_on_finalize`）なら遷移は `system`（`changedBy` は null）。どちらかが食い違えば `billing_link.status_changed_by_mismatch` で拒む。今のコードの `Id<StaffId>("requestedBy")` は null を読めないので、送信の主体の種類で先に分ける（緩めではない。自動の送信の遷移を「職員なし同士」で黙って通すのでなく、種類の対応を確かめる）。
  - `auto_send_request`：受付が書き出しにあり、`patientId` がその受付の患者と同じ、`serviceDate` がその受付の診療日と同じ（送信・結び付けの行と同じ組み合わせの確かめ。`tenant-export.md` 3.3節の (A)、14節の (s2) と同じ形。食い違った日付の仕事は期限切れにならずに残りうるため）。1つの受付に2行以上あれば拒む。受付の状態（診察終了以後か）は確かめない：仕事は取り込みで必ず終わりを持ち（下の「取り込み先で自動の処理が二重に動かないこと」）、取り込み先で進むことがないので、状態の確かめで防ぐ害がない（14.5 (B) の「害のない判断は確かめない」）。
  - `auto_send_outcome`：`requestId` が書き出しの仕事を指す。`blocked` と符号・種類の組は 8.2 の CHECK と同じ。**終わりと送信の組**：`submitted` なら、その受付に、仕事の `medicalDataIdempotencyKey` を冪等キーとする中途データの送信（世代1）が書き出しにある。`superseded` なら、その受付に、別の鍵の中途データの送信（世代1）がある。合わなければ `billing_link.auto_send_outcome_mismatch` で拒む（組の合わない行が入ると、送っていない受付が画面で「自動で送った」と出て、職員が手で送らない。HZ-306・HZ-107 の漏れの側。`tenant-export.md` 14節の `visit_link_missing` と同じ考え）。`imported` の行も書き出しにあれば受け付ける（取り込んだ医療機関をまた書き出したとき）。
  - `auto_resend_stop`：`submissionId` が書き出しの送信を指し、`afterAttemptNumber` がその送信の試行の番号のどれか。
  - **設定の変更の記録（`setting_change`）**：新しい5つのキーを `BillingLinkSettingKeys.IsKnown` に足すだけでは通らない。今の `ValidateSettingsAsync` は、キーを問わず `value`・`oldValue` を持ち主の設定の読み（`TryParseOwner`）で確かめているので、`send_trigger` などの値は `value.invalid` で拒まれる（HZ-307）。版5では、値を**キーごとに、PUT の口（`PUT /api/settings/{key}`）と同じ検証**（4節の型と範囲、15.1 の (2) の JSON の形）で確かめる。検証は PUT の口と取り込みで1つの部品を共有し、二重に書かない。範囲の外・型違いは `value.invalid` で拒む（PUT の口が受けない値は、正しい書き出しには現れないので）。
- 実装で足したこと（#434 の実装の PR）：自動の送信の受理で `visit_link`（`zero` の結び付け）と `awaiting_billing_mark`（「会計待ち」の印の試み）の行もできるので、8.2 の4つの表と同じ形で、主体の種類の列 `linked_by_kind`・`tried_by_kind` を足し、`linked_by`・`tried_by` を NULL 可にした（`staff` のときだけ職員）。書き出しでは `linkedByKind`・`triedByKind`（`FieldsSinceFormatVersion` = 5）。種類の列は既定値 `staff` を残す（職員の行を書く既存の口は書かなくてよく、自動の行は CHECK が種類と職員なしの組を求める）。取り込みでは、確定と同時の送信（`auto_on_finalize`）の送信に、同じ受付の仕事があり、その種類の冪等キーが仕事の鍵と同じことも確かめる（`billing_link.auto_submission_without_request`。#434 の PM の記録の推奨2）。主体の種類の範囲・組の食い違いは `billing_link.actor_kind_invalid`、Reception の遷移は `reception.changed_by_kind_invalid` で拒む。
- 取り込みが足す行（`tenant-export.md` 4.2節の「作り直す行」と同じ扱い。取り込みの同じトランザクションの中で、BillingLink の取り込みの口が書く。監査は取り込みの記録（6.2節の6）に含め、行ごとには書かない）：
  - 書き出しの中で終わり（`auto_send_outcome`）のない仕事すべてに、`outcome = 'imported'` の終わりを足す（`decided_at` は取り込みの DB の時刻）。
  - 書き出しの設定で `send_trigger` が `on_physician_finalize` のとき（取り込む設定の最新の値）、今の状態が「診察終了」（取消でない）で仕事のない受付すべてに、仕事の行（冪等キーは新しく作る。`owner` は取り込む設定の持ち主、`detected_at` は取り込みの DB の時刻）と `imported` の終わりを足す。書き出しの直前に確定し、まだ仕事のできていなかった受付を、取り込み先の見つける段（8.1。`since` は設定を変えた時刻と今日の0時の遅い方で、取り込みの時刻を知らない）が拾って送らないため。受付の今の状態は、Reception の取り込みの口から読む（遷移を読む口 `PortableBillingSubmittedTransition` と同じ形で足す）。
  - 書き出しの中の送信のうち、7.1 の対象になりうるもの（その受付のその種類の最大の世代で、最後の試行の結果が `other_terminal_in_use`、最後の試行の後に止まった記録がない）すべてに、`auto_resend_stop`（`after_attempt_number` は最後の試行の番号、`stop_code = 'tenant-imported'`）を足す。24時間の条件は見ない（日時によらず決まる形にする）。
- 取り込み先で自動の処理が二重に動かないこと：取り込みは、コミットできたら医療機関を有効にして終わる（`tenant-export.md` 6.2節の手順7）。運用者が改めて有効にする操作はなく、取り込みの次の一回りから、取り込んだ医療機関は5節の1 の一覧に入る。取り込んだ利用者は再発行を待つ状態でログインできない（6.3節）ので、取り込みの直後は職員が誰も画面を見られない。この間に、書き出した日のうちに取り込んだ医療機関の今日の仕事や、24時間以内の「他端末使用中」が取り込み先から自動で送られると、職員の知らないうちに外へ送られ、移行元がまだ動いていれば同じ受付を両方から送る（HZ-107・HZ-306）。そこで、上の「取り込みが足す行」で、取り込んだ時点で終わっていない自動の送信と送り直しをすべて止める。
  - 比べた案：(i) 取り込みで止める（**採る**。取り込みの同じトランザクションで決まり、日時・移行元の状態・運用の手順に頼らない。止めた理由が台帳と画面（`imported`・`stopped` の `tenant-imported`）に残り、医事職員は手で送れる）。(ii) 最初の職員がログインするまで自動の処理を動かさない（採らない。BillingLink が Access のログインの事実を読む新しい口が要り、ログインした職員が会計連携の画面を見る前に送られうるのは変わらない）。(iii) 手引きだけ（採らない。取り込みの後に有効にする操作がないので、運用者が守る機会がない）。
  - 取り込み先でも、取り込んだ後に新しく診察終了になった受付と、新しく「他端末使用中」になった送信は、取り込み先の設定のとおり自動で進む（取り込み先の通常の動き）。定時の照合は読むだけなので止めない。
  - 移行元の側（書き出しの後に移行元が自動で送った分）は、この仕組みでは防げない。11節の8。
- 試験 BL8-21（12.1 の表。受入条件2・3・4、HZ-306・HZ-307）：
  1. 往復：確定と同時の送信（`submitted`・`blocked`・`superseded`）、自動の送り直しの試行、止まった記録、定時の照合の実行を作り、新しい5つの設定のキーを既定でない値に変えて書き出し、空の DB に取り込む。取り込みが足す行を除いて行が同じであること。自動で送った受付（`zero` の来院、`receipt_system` の中途データ）の遷移 `billing_submitted` が `system` のまま往復すること。
  2. 取り込みで止まること：終わりのない今日の仕事と、仕事のまだない「診察終了」の受付（`on_physician_finalize`）と、24時間以内の「他端末使用中」の送信を持つ書き出しを取り込み、取り込み先の一回り（`RunTenantOnceAsync`）を回しても部品が呼ばれないこと。仕事の状態は `imported`、送り直しの状態は `stopped`（`tenant-imported`）。
  3. 古い版：版4の書き出し（BL-7 の試験の書き出し）を取り込むと、送信・試行・照合の実行・受付の遷移の主体の種類が `staff` になること。
  4. 拒むこと（何も書かずに）：自動の種類の行で職員の列に値を入れた、存在しない仕事を指す終わりの行、遷移が `staff` で送信が `auto_on_finalize`（とその逆）、`system` の遷移の原因が `billing_submitted` でない、仕事の `serviceDate` が受付の診療日と違う、`submitted` の終わりに仕事の鍵の中途データの送信がない、新しいキーの値が範囲の外（例：`terminal_busy_resend_max` が 11）・型違い。

### 15.4 画面に関わるところ

9節（状態の項目）と 10.2（照合の実行の主体）は API とデータの形だけを決めている。文言・見た目・並べ方（自動の送り直しを使い切った・止まったこと（取り込みで止めた `tenant-imported` を含む）の知らせ、確定と同時の送信が止まった・期限切れ・設定を戻した・取り込みで止めた（`imported`）ことの示し方、定時の照合の結果の示し方、設定の画面の説明）は、画面設計担当（ux-designer）が `billing-link-m3-ui.md` に節を足して書く。その節は、ここで決めた形（9節・10.2・15.1 の (3)・(5)）に合わせる。

### 15.5 既存の背景の処理の先例

医療機関ごとに回す背景の処理の先例は Access の `LoginSourceStateCleanup`（ADR-0021）で、3節の形はそれに合わせた。患者の背景の台帳（`patient-background.md`、ADR-0032）は職員の操作で書く台帳で、背景の処理（アプリが自分で動かす処理）を持たないので、この設計の先例にはならない。
