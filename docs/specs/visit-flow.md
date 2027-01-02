# 一本の流れ：受付・短い記録・模擬の会計連携（構造・データ・API）

- チケット：#243（この設計メモ）。実装は #244（受付と受付一覧）→ #245（短い記録）→ #246（模擬の会計連携）、通し試験は #247
- 範囲：`docs/status/ROADMAP.md` の「M2.5 の中身」の「一本の流れ」（2026-12-03 オーナー判断、#227）
- 関連するADR：ADR-0002（モジュールの境界）、ADR-0003（業務データモデルが正本）、ADR-0006（レセコンは連携）、ADR-0012（監査のトランザクション・冪等キー・結果が分からない場合）、ADR-0013（表の性格と権限）、ADR-0015（医療機関の分離）、ADR-0016（モジュールの一覧と共通部品）、ADR-0022（患者の識別子と版）。この設計で **ADR-0023**（業務モジュールの追加と、モジュールをまたぐ状態の連動）と **ADR-0024**（記録の下書きと確定した版の持ち方）を足す
- 対になる設計メモ：`docs/specs/m2-modules.md`（モジュールの一覧）、`docs/specs/patients.md`（患者の公開の口）、`docs/specs/audit-integrity-chain.md`（作業の単位・監査）、`docs/specs/authorization.md`（操作の権限）、`docs/specs/db-roles.md`（表の性格）
- この設計メモは、`docs/requirements/open-questions.md` 8節の T-04（記録の状態と版）と T-08（会計連携の台帳）のうち、流れに要る部分を先に決める。残り（訂正・追記・取消、照合など）は M3 で T-04・T-08 の続きとして、この設計メモに節を足すか、別の設計メモにする

## 1. 目的と利用場面

架空の医療機関で、医事職員と医師が「患者を選ぶ → 受付 → 短い記録（下書き → 確定）→ 模擬の会計連携」を一本通す。各段階は最小にするが、モジュールの分け方、状態の連動、確定した版の守り方、連携の部品の境目は、M3 で足す要求の全体を作り直しなしに受けられる形で決める（ROADMAP の「入れないもの」の段落）。

| 誰が | いつ・どんな状況で | 何をする |
| --- | --- | --- |
| 医事職員（受付の窓口。患者が目の前にいて、後ろに人が並んでいることが多い。ノートPC 1366×768 か 1920×1080、キーボード中心） | 予約のない患者が来院した | 患者を検索して選び、診療科・担当医・来院の種類を選んで受付を作る。同じ日・同じ診療科の受付があれば知らされ、理由を付けて作るか止める。同一人物の疑いの印があれば知らされ、どちらの患者で受け付けるかを選ぶ |
| 医事職員 | 受付を誤った（別の患者・別の診療科） | 記録がまだなければ、理由を付けて受付を取り消す |
| 医事職員・看護師・医師 | 1日を通して | 受付一覧で、その日の受付と状態（受付済み → 診察中 → 診察終了 → 会計待ち）と会計連携の状態を見る |
| 医師（診察室。患者の前で入力する。共用の端末のことがある） | 次の患者を呼ぶ | 受付一覧の行から診察画面を開く。受付が「診察中」になる。SOAP の4欄を書いて下書きを保存し、確かめて確定する。確定で受付が「診察終了」になる |
| 医事職員 | 診察が終わった患者の会計 | 受付の送信の操作をする。連携の部品が模擬の相手（レセコンの代わり）へ受付の情報を送る。受付は「会計待ち」になり、連携の状態（送信中・受理・拒否・不明）が一覧に出る。「不明」なら照会してから、届いていなければ送り直す |
| 医事職員 | その患者を初めて送る | レセコンの患者番号を、ZERO の患者に対応づける（患者の対応） |

## 2. 関連する要求と、この設計で満たす場所

| 要求 | 内容（要約） | 満たす場所 | 担当 |
| --- | --- | --- | --- |
| REQ-103 の2 | 予約なしで患者を検索して受付を作る | 7.1 `POST /api/encounters` | #244 |
| REQ-103 の3（保険を除く） | 受付時刻・診療科・担当医・来院の種類 | 5.1 `reception.encounter` | #244 |
| REQ-103 の4 | 同じ日・同じ診療科の受付を知らせ、理由で二つ目を作れる | 5.1 `reception.patient_day`、7.1 の 409 `same-day-encounter-exists` | #244 |
| REQ-103 の5 | 取消の職員・日時・理由。記録がある受付は取り消せない | 5.1 `reception.encounter_status_change`、6.4、`IEncounterRecordPresence` | #244（記録の確かめは #245 が実装を足す） |
| REQ-103 の6 | 受付ごとに医療機関の中で一意の受付ID | `EncounterId`（`uuid`） | #244 |
| REQ-103 の7 | 同一人物の疑いの印を示し、どちらで受け付けるかを選ばせる | 7.1 の 409 `identity-link-acknowledgement-required` | #244 |
| REQ-105 の1 | 一覧の項目 | 7.1 `GET /api/encounters` | #244 |
| REQ-105 の2（自動の遷移だけ） | 決まった操作で状態が進む | 6節（状態の連動）、ADR-0023 | #244・#245・#246 |
| REQ-105 の6 | 会計連携の失敗・不明が一覧で分かる | `IEncounterBillingStatusSource`（7.1 の一覧に載せる） | #246 |
| REQ-105 の7、REQ-301 の1 | 一覧から開いた診察画面は受付と患者に結び付く。食い違えば保存できない（サーバーで確かめる） | 7.2 のすべての書き込みが `patientId`・`encounterId` を本文に持ち、サーバーが照らす | #245 |
| REQ-301 の2 | 診察を始めると「診察中」、始めた医師と時刻が残る | 7.1 `POST /api/encounters/{id}/start-examination` | #244 |
| REQ-303 の1 | 4欄の自由記述。全部空は確定できない | 5.2 `records.record_version` の CHECK、7.2 | #245 |
| REQ-303 の2 | 下書きの保存。ブラウザを閉じても失われない | 5.2 `records.record_draft`（サーバーに保存） | #245 |
| REQ-303 の3 | 診療の日時と記録を書いた日時を別に持つ | 5.2 `clinical_at`・`last_drafted_at` | #245 |
| REQ-303 の5 | 別の受付・患者に切り替えても下書きは元に残る | 下書きは記録の行（患者・受付に結び付いた）にだけ保存され、画面の状態に頼らない | #245 |
| REQ-320 の1 | 確定できるのは書き手本人だけ | 6.2 の手順の作成者の確かめ | #245 |
| REQ-320 の2 | 確定の職員・日時（サーバーの時刻） | `finalized_by`・`finalized_at`（DB の `now()`） | #245 |
| REQ-320 の3 | 確定した版をアプリと DB の両方で書き換えられない | ADR-0024、5.2（別の表に入れ、`zero_app` に INSERT・SELECT だけ。起動時の確かめにも足す） | #245 |
| REQ-320 の5 | 確定は一度だけ。二度送っても二つできない | `UNIQUE (tenant_id, record_id, version_number)`、冪等キー | #245 |
| REQ-320 の6 | SOAP の確定で受付が「診察終了」 | 6.2、ADR-0023 | #245 |
| REQ-501 の1 | 確定したものだけを送る | 6.5 の手順（確定した記録が1件以上ないと送らない） | #246 |
| REQ-501 の3 | 「医療機関・受付・識別子」の組は一つだけ（DB の一意制約） | 5.3 `billing_link.submission` の一意制約 | #246 |
| REQ-501 の4 | 送った内容・日時・相手の識別子・結果を追記だけの台帳に残す | 5.3 の3つの表 | #246 |
| REQ-501 の5（患者の対応だけ） | 対応のない患者は送らずに知らせる | 5.3 `billing_link.patient_link`、7.3 の 409 `patient-link-missing` | #246 |
| REQ-501 の6 | 送る内容と応答の本文をログに出さない | 9.3 | #246 |
| REQ-501 の7 | 相手につながらなくても記録・一覧は動く | 外部への呼び出しは送信の API の中だけ。一覧は DB だけを読む（6.5） | #246 |
| REQ-502 の1・2 | 受付ごとの連携の状態。不明を成功と同じに見せない | 5.3 の状態の決め方 | #246 |
| REQ-503 の1・3・5・6 | 失敗の分類、「不明」は照会してから、二重に登録しない、試行ごとの記録 | 6.5・6.6、5.3 | #246 |
| NFR-012 の3 | 前の利用者の下書きに別の利用者が追記・確定できない | 6.1・6.2 の作成者の確かめ（サーバー） | #245 |
| REQ-701（医師の記録） | SOAP を書く・確定するのは医師だけ。設定で変えられない | 操作 `record.physician.write`（`PhysicianOnlyOperations` に既にある）を、記録を書くすべての API と診察の開始に付ける | #244・#245 |
| REQ-702・REQ-704、NFR-016 | 閲覧・書き込みの記録 | 8節 | 各チケット |
| REQ-703 | 医療機関の分離 | すべての表に `tenant_id` と行単位のセキュリティ（ADR-0015） | 各チケット |
| `IPatientVisitInfo`（patients.md 7.2） | 最終来院日・当日の受付の有無 | Reception が実装する | #244 |

入れないもの（M3 で足す。10節で、作り直しなしに足せることを示す）：予約・問診・予診、保険の選択、資格確認、状態の手での戻し・絞り込み・自動の反映・状態の名前の設定、受付なしの記録、訂正・追記・取消・版の閲覧・同時編集・テンプレート・値の引用・要約値（REQ-320 の4）、診療行為・病名の送信、警告つき受理、会計確定の通知、照合、送った後の訂正・取消、自動の再送、送信の起点の設定、ORCA との実接続、診療科・医師の対応表。

## 3. 比べた案と選んだもの

### 3.1 モジュールの分け方（ADR-0023）

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 受付（`Reception`）、診療録（`Records`）、会計連携（`BillingLink`）の3つを新しく作る | ADR-0002 の例（患者・診療録・処方・受付…）と同じ切り方。会計連携は外部連携で、ADR-0002 の「必要になった時点で別のプロセスに隔離」の対象なので、ほかの業務と同じモジュールに混ぜない。診療録は確定版の守りと改ざんの検出（T-25）を自分のスキーマで持つ |
| B | 受付と記録を1つ（来院のモジュール）にし、会計連携を別にする | 受付と記録の状態の連動が同じモジュールの中で書け、連動の方式を決めずに済む。しかし M3 で処方・検査・病名が記録の後に並び、それぞれが受付の状態と連動する。どこかで「モジュールをまたぐ連動」は必ず要るので、先送りになるだけで、来院のモジュールが大きくなる |
| C | 受付を Patients に入れる | Patients は患者の識別の責任で、受付の状態・診療科・担当医は性質が違う。Patients が受付一覧の照会を持つと、患者の表と受付の表が同じスキーマに並ぶだけで得るものがない |

名前：会計連携を `Billing` でなく `BillingLink` にしたのは、ZERO が会計の計算をしない（ADR-0006）ことを名前で示すため。

### 3.2 状態の連動の方式（ADR-0023）

記録の確定で受付が「診察終了」、送信で「会計待ち」にする。

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 同じトランザクションで、状態を持つモジュール（受付）の公開メソッドを呼ぶ。各モジュールは自分の表にだけ書く | ADR-0012 で、要求ごとの作業の単位（1つの接続・1つのトランザクション）に全モジュールの DbContext がつながる仕組みが既にある。確定と状態の変化が両方残るか両方残らないかのどちらかになり、「確定したのに受付が診察中のまま」が起きない。受付の側が遷移の規則を確かめるので、呼ぶ側が受付の表を直接変えない（ADR-0002 を崩さない） |
| B | 送信箱（アウトボックス）と後から届く通知 | 一覧の状態が遅れて変わり、通知を処理する部品の障害で状態が止まる。DBが1つ（ADR-0002）なので、ADR-0012 の論点1と同じく、Aより複雑で得るものがない |
| C | 受付の状態を持たず、記録・会計連携の事実から照会のたびに組み立てる | 連動の書き込みが要らない。しかし REQ-105 の2の「手で戻すときは理由が残る」と4の「状態を足す（予診済み、栄養指導中）」を、事実から組み立てた状態の上に重ねる仕組みが別に要る。受付の進み具合は受付の責任で持つ（記録の状態・会計連携の状態と軸を分ける。`workflow.md` 4節） |

ただし、Cの考えは「後から変わったことの印」に使う。M3 の「送った後に記録が訂正された」（REQ-505 の1）は、会計連携が自分の台帳の送信時刻と、記録の確定時刻を照会で比べて決め、記録の確定から会計連携へ書き込む連動を足さない（10.6）。

### 3.3 確定した版の守り方（ADR-0024、REQ-320 の3）

ADR-0013 の「確定版の守り方」の2つの選択肢から選ぶ。

| 案 | 内容 | 評価 |
| --- | --- | --- |
| (a)（採用） | 下書き（書き換えられる）と確定した版（書き換えない）を別の表にし、確定した版の表には `zero_app` に INSERT・SELECT だけを与える | 表の権限だけで守れ、既にある関門（`DatabasePrivilegeRules` の性格 `finalized`）と起動時の確かめ（`DatabaseRoleGuard` の7）の仕組みにそのまま載る。訂正（REQ-321）は新しい版の行を足すだけで、古い版に「訂正済み」を書き込まない（「訂正済み」は新しい版があることから決まる） |
| (b) | 下書きと確定版を同じ表に置き、所有者のトリガーで確定した行の更新を拒む | トリガーの条件の誤り（列を足したときの漏れなど）で守りが外れうる。守りが権限の一覧の試験だけで確かめられない |

### 3.4 会計連携の部品の境目と、模擬の相手の形

| 論点 | 採用 | 採らなかった案と理由 |
| --- | --- | --- |
| 境目 | `BillingLink` が台帳・状態・再送の規則を持ち、レセコンとのやりとりだけを `IReceiptSystemAdapter`（7.4）に分ける。部品の入出力は、医療機関ID以外に ZERO の内部の型（DbContext、作業の単位、`ITenantContext`）を持たない値だけにする | 部品に台帳まで持たせる：レセコンを替えるたびに冪等と再送の規則を書き直すことになる（ADR-0006 の「冪等性と照合」は ZERO 側の責任） |
| 外への呼び出しとトランザクション | 呼び出しの前に試行の行をコミットし、呼び出しはトランザクションの外で行い、結果を別のトランザクションで書く（6.5） | 呼び出しをトランザクションの中で待つ：DB の接続とロックを外部の応答時間だけ持ち続ける（ADR-0015 の影響「時間のかかる処理を待たない」）。応答の後に DB が落ちると、送ったのに台帳に何も残らない |
| 模擬の相手 | 同じプロセスの中の別のプロジェクト `src/Zero.ReceiptSystem.Mock`（モジュールでなく、表を持たない）。状態は記憶の中だけ。故障は、患者番号の決まった値で起こす（7.5） | 別のプロセスの HTTP サービス：通信の途絶を本物に近く試せるが、CI と `scripts/dev-app.sh` にサービスが1つ増える。M2.5 で確かめたいのは ZERO 側の台帳と照会の規則なので、記憶の中の相手で足りる。プロセスの隔離は実接続（M4）で、部品を別のプロセスに出すときに決める（ADR-0002）。故障を起こす制御用の API：攻撃の入口が増え、開発の構成だけで出す仕組みの試験が要る |
| 再送の重複の防ぎ方 | ORCA に要求ごとの重複防止キーが見当たらない（`docs/research/orca-weborca-api.md` 2.8節）ことに合わせ、模擬の相手もキーを受け取らない。ZERO は「結果が分からない」の後に必ず照会してから送り、相手は同じ患者・同じ日・同じ診療科の二重を「二重登録の疑い」として返す（ORCA のエラー16 に倣う） | 模擬の相手にだけ冪等キーを持たせる：模擬では通っても、実接続で同じ守りが効かない |

### 3.5 受付の状態の持ち方

状態の遷移を追記だけの表に残し、いまの状態を別の小さな表（書き換えられる）に持つ。いまの状態の行は、受付ごとの操作を1件ずつにするロックの対象も兼ねる（PostgreSQL の `SELECT … FOR UPDATE` には表の UPDATE の権限が要るので、INSERT・SELECT だけの表の行はロックできない）。いまの状態の行が遷移の記録と食い違わないよう、複合の外部キーで「いまの状態 = 最後の遷移の行き先」を DB で守る（5.1）。

## 4. モジュールと責任

### 4.1 一覧と依存の向き

| モジュール（プロジェクト） | スキーマ | 責任 | 依存してよい相手 |
| --- | --- | --- | --- |
| `Zero.Modules.Reception` | `reception` | 受付（来院の単位）、診療科の一覧、受付の状態と遷移の規則、受付一覧 | Kernel、Audit、Tenancy、Access、Patients |
| `Zero.Modules.Records` | `records` | 診療録の記録・下書き・確定した版（M2.5 は医師の SOAP だけ） | 上に加えて Reception |
| `Zero.Modules.BillingLink` | `billing_link` | レセコンとの連携：患者の対応、送信の台帳（操作・試行・結果）、連携の状態、`IReceiptSystemAdapter` | 上に加えて Records |
| `Zero.ReceiptSystem.Mock`（モジュールでない） | なし | 模擬の相手（`IReceiptSystemAdapter` の実装） | Kernel、BillingLink（公開の型だけ）。部品の入力が使う識別子の型（Reception の `EncounterId`）は BillingLink を通して見えるが、それ以外の Reception・Records の型は使わない |

```
Kernel ← Audit ← Tenancy ← Access ← Patients ← Reception ← Records ← BillingLink
                                                                     ↑
                                                       Zero.ReceiptSystem.Mock
```

ADR-0016 の「右のモジュールは左のどれを参照してもよいが、左から右は参照しない」をそのまま延ばす。依存の向きの自動テスト（#82 で置いたもの）に3つと模擬の相手を足す。模擬の相手を参照してよいのは `Zero.Api`（組み立て）と試験だけにする（試験で確かめる）。

左のモジュールが右のモジュールの事実を要るときは、左が口（インターフェース）を定め、右が実装して DI に登録する（`IPatientVisitInfo` と同じ形）。この流れの口は次の4つ：

| 口 | 定めるモジュール | 実装するモジュール | 使う場面 | 登録がないとき |
| --- | --- | --- | --- | --- |
| `IPatientVisitInfo`（既存） | Patients | Reception | 最終来院日、当日の受付の有無（閲覧の記録の「受付なし」の判定）。どちらも取消の受付を数えない（誤って作った受付で「来院あり」にしない） | Patients の既存の扱い（受付なし） |
| `IEncounterRecordPresence` | Reception | Records | 受付を取り消せるか（記録の有無） | 起動を止める |
| `IEncounterBillingStatusSource` | Reception | BillingLink | 受付一覧に連携の状態を出す | 起動を止める |
| `IReceiptSystemAdapter` | BillingLink | 模擬の相手（M4 で ORCA の部品） | レセコンとのやりとり | 起動を止める |
| `IEncounterRevertBlockers`（#545） | Reception | BillingLink | 受付の状態を手で戻してよいか（会計連携の側で何か始まっていれば止める。`reception-list-remaining.md` 5.2） | 起動を止める |

「起動を止める」口は、受付の取消と一覧の正しさがそれに頼るため（記録の有無が分からないまま取り消させない）。起動時の確かめは、各モジュールの `Add<名前>Module` の後に `Zero.Api` が DI の登録を確かめて行う。

### 4.2 公開する型とメソッド

ADR-0002・0016 の決まりのとおり、モジュールの中は `internal` にし、下だけを公開する。医療機関IDを引数に取る公開メソッドを作らない（`docs/specs/m2-modules.md` 4節。例外は `IReceiptSystemAdapter` の入力で、m2-modules.md 4節の例外の一覧に足す。7.4）。識別子は素の `Guid`・`string` で受け渡さない。

Reception：

- `readonly record struct EncounterId`、`DepartmentId`（`IGuidIdentifier`。Kernel の `GuidIdentifier` の変換をそのまま使う。Kernel には置かない：Audit・Patients から参照されないので循環がない）
- `enum EncounterStatus { Accepted, InExamination, ExaminationFinished, AwaitingBilling, Cancelled }`（DB では 5.1 の符号の文字列）
- `IEncounterDirectory`（読み取り）：`Task<EncounterSummary?> GetAsync(EncounterId, ct)`。`EncounterSummary` は受付ID・患者ID・診療日・受付時刻・診療科（ID・符号・名前）・担当医の `StaffId`・来院の種類・いまの状態。患者の識別情報（氏名など）は持たない
- `IEncounterProgress`（状態の連動の書き込み。6節）：
  - `Task<LockedEncounter?> LockAsync(EncounterId, ct)`：受付のいまの状態の行をロックして、いまの状態を返す。見えなければ `null`
  - `Task<EncounterTransitionResult> RecordFinalizedAsync(LockedEncounter, Guid recordVersionId, ct)`：記録の確定による遷移
  - `Task<EncounterTransitionResult> BillingSubmittedAsync(LockedEncounter, Guid submissionId, ct)`：送信による遷移
  - `LockedEncounter` は、取ったときのトランザクションの番号（`IUnitOfWork.TransactionNumber`）を持つ。違うトランザクションで渡されたら例外（前のトランザクションで取ったロックを、ロックの切れた後で使わせない）
  - 結果は「進めた」「既に先にいる（変えない）」「取り消された受付（拒む）」のどれか
  - `LockedEncounter` は Reception の外から作れないようにする（コンストラクターを `internal` にし、取った作業の単位を指せる情報を持たせる。手形を自分で組み立てる誤った呼び出しが通らないことを試験で確かめる。#244。PR #251 の security の推奨1）
  - `RecordFinalizedAsync` の `Guid recordVersionId`・`BillingSubmittedAsync` の `Guid submissionId`（Reception は Records・BillingLink の型を参照できない）と、7.4 の `ReceiptVisitSubmission` の素の値（`SubmissionId`・`DepartmentCode`・`VisitKind`）は、#244・#246 で型を作るときに、Reception の側に遷移の出どころの型を置くか、例外として理由を書くかを決める。`VisitKind` は算定に関わるので少なくとも列挙にする（PR #251 の code の推奨4）。#244 で決めた：Reception の `VisitKind` は列挙。`recordVersionId`・`submissionId` は例外として素の `Guid` のままにする（Reception が持つのは遷移の行の `source_id` に写すだけで、値で他の表を引かない。型を Reception に置くと Records・BillingLink が自分の識別子を Reception の型で表すことになり、所有の向きが逆になる）。この2つ以外の公開の識別子が素の `Guid`・`string` でないことは、受入試験 `LockedEncounter_cannot_be_constructed_outside_the_reception_module_and_public_ids_are_not_plain_strings_or_guids` が確かめる
- `IEncounterRecordPresence`（Records が実装）：`Task<bool> HasAnyRecordAsync(EncounterId, ct)`（下書きを含む）
- `IEncounterBillingStatusSource`（BillingLink が実装）：`Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(IReadOnlyCollection<EncounterId>, ct)`
- `BillingLinkStatusView`（受付一覧の1行の連携の状態。5.3 の「連携の状態」の表をそのまま型にしたもの）：
  - `Status`：`enum BillingLinkStatus { NotSubmitted, Sending, Accepted, Rejected, Unknown }`（5.3 の5つ）
  - `PreviousAttemptNotDelivered`：`bool`。`Status = NotSubmitted` で、送信があり最後の試行の結果が `not_delivered`・`not_found` のとき true（「前回は届かなかった」）。それ以外は false
  - `RejectionCategory`：`enum BillingRejectionCategory { BusinessError, AuthFailure, OtherTerminalInUse }?`。`Status = Rejected` のときだけ値を持ち（`rejected`・`auth_failure`・`other_terminal_in_use` の順に対応）、それ以外は `null`
  - `NeedsInquiry`：`bool`。`Status = Unknown` と同じ値（照会が要る。画面が送り直しを出さないための印）
  - 組み合わせの決まり（上の条件以外の組を作らない）は、型の生成をこの決まりを満たす静的メソッドだけにして守る（試験で全組を確かめる）
  - 送った内容・レセコンの符号・相手の識別子・送信の ID は持たない（受付一覧に要らない。画面B は 7.3 の `GET …/billing-submissions` で読む）
  - 5.3 の決め方を1か所にするため、BillingLink の中の一つの関数（最後の試行と DB の今の時刻から状態を決める）で作り、7.3 の応答の `state` もこの型の値から作る（受付一覧と画面B の表示が食い違わない）
  - #246 で、`GetStatusesAsync` の入力を `EncounterSummary` の集まりにし、`SameDayVisitSubmittedElsewhere`（同じ日・同じ診療科の2つ目の受付の印）を足した（`docs/specs/billing-link.md` 6.4・12節）

Records：

- `readonly record struct RecordId`、`RecordVersionId`
- `IEncounterRecordFacts`（読み取り。BillingLink が使う）：`Task<EncounterRecordFacts> GetAsync(EncounterId, ct)` → 確定した医師の記録の件数、最後に確定した時刻（M3 の「送った後に変わった」の判定に使う。10.6）

BillingLink：

- `IReceiptSystemAdapter` と入出力の型（7.4）
- `ExternalPatientNumber`（レセコンの患者番号。英数字1〜20文字に限る。値の型）

Access に足すもの：

- `IStaffDirectory.ListActivePhysiciansAsync(ct)`：担当医の候補（医師の職種を持ち、有効な職員の `StaffId` と表示名）
- `IStaffDirectory.IsActivePhysicianAsync(StaffId, ct)`：受付を作るときに担当医を確かめる

Patients に足すもの：

- `IPatientDirectory.GetBannersAsync(IReadOnlyCollection<PatientId>, ct)`：受付一覧が一度に識別情報を読む（`GetBannerAsync` と同じ項目。行ごとに呼ぶと一覧の件数だけ往復するため）

## 5. データモデル

共通：すべての表は医療機関で分ける（`tenant_id uuid NOT NULL`、`ENABLE`・`FORCE` の行単位のセキュリティ、ポリシー `tenant_isolation`。ADR-0015）。一意制約と外部キーは `tenant_id` を先頭に含める。外部キーの削除・更新の動作は `NO ACTION` か `RESTRICT`（ADR-0013）。スキーマをまたぐ外部キーは張らない（ADR-0016。患者・職員・受付・記録を他のスキーマから指す列は、公開メソッドで実在を確かめてから書く）。時刻は DB の `now()` で入れ、端末やアプリの時計を使わない（REQ-320 の2）。職員の列（`*_by`）は `StaffId` で、値は `ICurrentUser.StaffId` から取り、要求の本文から取らない。

表の性格（`docs/specs/db-roles.md` 2節）と `zero_app` の権限は各節の表のとおり。権限は表単位で与え、列単位の付与はしない（ADR-0013 の「列単位の付与がないことも調べる」、`db-roles.md` 6.2 の列単位の権限、起動時の確かめ6。列単位の付与があると起動が止まる）。

UPDATE を与える表のうち、行が誰の・どの記録のものかを決める列は、表の所有者（`zero_owner`）が移行ファイルで作る `BEFORE UPDATE` のトリガーで書き換えを拒む（`NEW.<列> IS DISTINCT FROM OLD.<列>` なら例外。PR #251 の security の必須1の案(a)。列単位の UPDATE の付与で守る案は、上の規則とぶつかるので採らない）。対象の列：

| 表 | 書き換えさせない列 | 書き換える列（参考） | チケット |
| --- | --- | --- | --- |
| `reception.encounter_state` | `tenant_id`、`encounter_id` | `status`・`last_sequence`・`updated_at` | #244 |
| `records.record_draft` | `tenant_id`、`record_id`、`version_number`、`patient_id`、`author` | 4欄・`clinical_at`・`revision`・`last_drafted_at`・`finalized_version_id` | #245 |

- `zero_app` は表の所有者でなく、TRIGGER の権限も持たない（起動時の確かめ6が止める）ので、トリガーを外せない（ADR-0013 の P6）。トリガーは所有者の接続にも効くが、移行ファイルはこれらの列を書き換えないので困らない。
- `reception.patient_day`・`reception.department` には、この守りのトリガーを置かない（#244 で決めた。#253 の申し送り）。`patient_day` の行は同じ患者・同じ日の受付の作成を1件ずつにするロックと回数だけで、受付の患者・日付の正本は `reception.encounter`（追記だけ）にある。行の鍵を書き換えても、ロックの順番が乱れるだけで、受付・記録の取り違えにはならない（同じ日・同じ診療科の確かめは `encounter` を読む）。`department` の `tenant_id` の書き換えは行単位のセキュリティの `WITH CHECK` が、`id` の書き換えは受付からの外部キー（`NO ACTION`）が止める。符号・名前・順番・有効は、M3 で医療機関が一覧を直すときに書き換える列なので守らない（符号を直すと、それ以後の送信の診療科の符号が変わる。M3 の一覧を直す画面で、レセコンの対応表と一緒に扱う。13節の2）。
- `patient_link_current` は M2.5 では付け替えないので UPDATE を与えない（表単位の話。M3 の付け替えで表単位の UPDATE を足すときに、`tenant_id`・`patient_id` を同じ形のトリガーで守る。5.3）。
- トリガーの関数は、そのモジュールのスキーマに所有者が置き（`SECURITY INVOKER` のまま）、`zero_app` に EXECUTE を与えない。トリガーから呼ばれる関数は、発火のときに UPDATE した利用者の EXECUTE を確かめない（確かめるのは `CREATE TRIGGER` のとき。2026-12-04 に PostgreSQL 17 で実験：関数の EXECUTE を持たない利用者の UPDATE で、書き換える列は通り、守る列は例外で止まり、`ALTER TABLE … DISABLE TRIGGER` は「所有者でない」で拒まれた）。CHECK 制約の関数（`patients.damm_is_valid`）とは違い、`DatabasePrivilegeManifest.FunctionExecute` に足すものはない。
- 試験は 11.1（#244・#245）。関門のファイル（`DatabasePrivilegeRules.cs`）・`DatabaseRoleGuard.cs`・`DatabasePrivilegeAudit.cs` の列単位の確かめは変えない。

性格 `finalized` の表を足すので、`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`（関門のファイル）の変更と `gate-change-approved` が要る（基盤担当が変えるか、実装のPRで変更をレビューに出す。`docs/process/workflow.md`「並行作業の決まり」）。

### 5.1 `reception` スキーマ（#244）

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `reception.department` | その他（診療科の一覧） | SELECT、INSERT、UPDATE |
| `reception.encounter` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.encounter_status_change` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.encounter_state` | 保存期間あり（いまの状態。ロックの対象） | SELECT、INSERT、UPDATE |
| `reception.patient_day` | その他（同じ日の受付の確かめのロック） | SELECT、INSERT、UPDATE |

`reception.department`（診療科。医療機関ごとの一覧）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`DepartmentId`） |
| `tenant_id` | `uuid` | 非NULL |
| `code` | `text` | 非NULL、`CHECK (code ~ '^[0-9A-Za-z]{1,10}$')`、`UNIQUE (tenant_id, code)` |
| `name` | `text` | 非NULL、1〜40文字 |
| `display_order` | `integer` | 非NULL |
| `active` | `boolean` | 非NULL、既定 true |

- M2.5 では `--seed-dev-data` が架空の診療科（「内科」「糖尿病内科」）を入れる（Reception が所有者の接続で入れる口を、Tenancy の `CreateTenantAsync` と同じ形で持つ）。医療機関が一覧を直す画面と運用者の手順は M3（13節）。
- `code` は医療機関が決める符号で、M2.5 ではレセコンの診療科コードと同じものとして送る（10.5）。

`reception.encounter`（受付。1件1行、変えない）

| 列 | 型 | 制約 | アプリの型 |
| --- | --- | --- | --- |
| `id` | `uuid` | 主キー | `EncounterId` |
| `tenant_id` | `uuid` | 非NULL | `TenantId` |
| `patient_id` | `uuid` | 非NULL | `PatientId` |
| `service_date` | `date` | 非NULL | `DateOnly`（受付時刻を `Asia/Tokyo` で日付にしたもの。サーバーで決める） |
| `accepted_at` | `timestamptz` | 非NULL、既定 `now()` | |
| `accepted_by` | `uuid` | 非NULL | `StaffId` |
| `department_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, department_id) REFERENCES reception.department (tenant_id, id)` | `DepartmentId` |
| `attending_physician` | `uuid` | 非NULL | `StaffId`（作るときに `IsActivePhysicianAsync` で確かめる） |
| `visit_kind` | `text` | 非NULL、`CHECK (visit_kind IN ('first','return'))` | 列挙（初診・再診。職員が選ぶ。算定の判断はレセコン） |
| `same_day_reason` | `text` | NULL か 1〜200文字 | 同じ日・同じ診療科の二つ目のときの理由 |
| `identity_link_acknowledged` | `boolean` | 非NULL | 同一人物の疑いの印を示されて、この患者で受け付けると選んだか（印がなければ false） |
| `create_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, accepted_by, create_request_id)` | 二重送信の鍵 |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, id, patient_id)`（他の表から受付と患者の組で指すため）。
- 保険は持たない。M3（#90 の後）で受付と保険の選択を結ぶ表を足す（10.2。#530 で `docs/specs/reception-insurance.md` に決めた）。

`reception.encounter_status_change`（状態の遷移。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `encounter_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, encounter_id) REFERENCES reception.encounter (tenant_id, id)` |
| `sequence` | `integer` | 非NULL、`CHECK (sequence >= 1)`、`UNIQUE (tenant_id, encounter_id, sequence)` |
| `from_status` | `text` | 1件目は NULL、2件目からは非NULL（`CHECK ((sequence = 1) = (from_status IS NULL))`） |
| `to_status` | `text` | 非NULL、`CHECK (to_status IN ('accepted','in_examination','examination_finished','awaiting_billing','cancelled'))` |
| `cause` | `text` | 非NULL、`CHECK (cause IN ('accepted','examination_started','record_finalized','billing_submitted','cancelled'))` |
| `reason` | `text` | `cause = 'cancelled'` なら非NULL で1〜200文字、それ以外は NULL（CHECK） |
| `source_id` | `uuid` | `record_finalized` は確定した版の ID、`billing_submitted` は送信の操作の ID、それ以外は NULL（CHECK） |
| `changed_at` | `timestamptz` | 非NULL、既定 `now()` |
| `changed_by` | `uuid` | 非NULL（`StaffId`） |

- `UNIQUE (tenant_id, encounter_id, sequence, to_status)`（下の複合の外部キーの参照先）。
- 遷移の向き（どこからどこへ進めるか）はアプリ（Reception の遷移の表、6.1）で決める。DB は「番号が連続して重ならない」「いまの状態が最後の遷移と一致する」を守る。

`reception.encounter_state`（いまの状態。受付ごとに1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 主キーの一部 |
| `encounter_id` | `uuid` | 主キーの一部、`FOREIGN KEY (tenant_id, encounter_id) REFERENCES reception.encounter (tenant_id, id)` |
| `status` | `text` | 非NULL |
| `last_sequence` | `integer` | 非NULL |
| `updated_at` | `timestamptz` | 非NULL |

- `FOREIGN KEY (tenant_id, encounter_id, last_sequence, status) REFERENCES reception.encounter_status_change (tenant_id, encounter_id, sequence, to_status)`：いまの状態が、必ず実在する遷移の行き先と一致する。遷移を書かずに状態だけを変えると DB が拒む。
- 遷移を足すときは、同じトランザクションで「遷移の行を足す → この行を `last_sequence + 1` に変える」。更新の条件に `last_sequence = <読んだ値>` を入れ、1行も変わらなければ不具合として例外にする（ロックを取っているので通常は起きない）。
- `zero_app` に DELETE を与えない。

`reception.patient_day`（同じ患者・同じ日の受付を1件ずつ作るためのロック）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 主キーの一部 |
| `patient_id` | `uuid` | 主キーの一部 |
| `service_date` | `date` | 主キーの一部 |
| `encounter_count` | `integer` | 非NULL |

- 受付を作るとき、`INSERT … ON CONFLICT DO UPDATE SET encounter_count = encounter_count + 1` でこの行をロックしてから、同じ日・同じ診療科の受付を探す（`patients.patient_number_counter` と同じ形）。2人の職員が同時に同じ患者を受け付けても、後の方は先の受付を見て 409 になる。

状態の符号と画面の名前（REQ-105 の4 の名前の設定は M3）：

| 符号 | 名前 | 順位 |
| --- | --- | --- |
| `accepted` | 受付済み | 1 |
| `pre_examined` | 予診済み | 1.5（#531。`accepted` と `in_examination` の間。「診察を始める前」の側。`preinterview.md` 6.6、ADR-0043） |
| `in_examination` | 診察中 | 2 |
| `examination_finished` | 診察終了 | 3 |
| `awaiting_billing` | 会計待ち | 4 |
| `cancelled` | 取消 | 終わり（ここから先へは進まない） |

- M3 で `settled`（会計済み。順位5）を足した（`billing-link-m3.md` 14.3。#542）。

### 5.2 `records` スキーマ（#245。ADR-0024）

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `records.clinical_record` | 確定版・保存期間あり | SELECT、INSERT |
| `records.record_draft` | 保存期間あり（下書き） | SELECT、INSERT、UPDATE |
| `records.record_version` | 確定版・保存期間あり | SELECT、INSERT |

`records.clinical_record`（記録。1件1行、変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`RecordId`） |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL（`PatientId`） |
| `record_context` | `text` | 非NULL、`CHECK (record_context IN ('encounter'))`（M3 で `'no_encounter'` を足す） |
| `encounter_id` | `uuid` | `CHECK ((record_context = 'encounter') = (encounter_id IS NOT NULL))` |
| `record_type` | `text` | 非NULL、`CHECK (record_type IN ('physician_soap'))`（M3 で看護・栄養指導を足す） |
| `author` | `uuid` | 非NULL（`StaffId`。書き手。下書きを作った職員） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` |
| `create_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, author, create_request_id)` |

- `UNIQUE (tenant_id, id, patient_id)`（版・下書きが記録と患者の組で指すため）。
- 受付と患者の組は、作るときに `IEncounterProgress.LockAsync` で読んだ受付の患者と、本文の `patientId` が一致することを確かめてから書く（6.1）。

`records.record_draft`（下書き。版ごとに1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 主キーの一部 |
| `record_id` | `uuid` | 主キーの一部 |
| `version_number` | `integer` | 主キーの一部、`CHECK (version_number >= 1)`（この下書きが確定するとなる版の番号） |
| `patient_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, record_id, patient_id) REFERENCES records.clinical_record (tenant_id, id, patient_id)` |
| `author` | `uuid` | 非NULL（`StaffId`。この下書きを書く職員。版1は記録の書き手と同じ。M3 の訂正では訂正する職員） |
| `subjective`・`objective`・`assessment`・`plan` | `text` | 非NULL（空の文字列は可）、各 20,000 文字以下、NUL を含まない（CHECK） |
| `clinical_at` | `timestamptz` | 非NULL（診療の日時。作るときに受付時刻を入れ、医師が直せる） |
| `revision` | `integer` | 非NULL、`CHECK (revision >= 1)`（保存のたびに1つ増やす。開いたときの値と比べる） |
| `last_drafted_at` | `timestamptz` | 非NULL（最後に保存した時刻。記録を書いた日時） |
| `finalized_version_id` | `uuid` | 確定したら確定した版の ID、それまで NULL。`FOREIGN KEY (tenant_id, finalized_version_id, record_id) REFERENCES records.record_version (tenant_id, id, record_id)`（同じ記録の版だけを指せる。別の記録の版を指す誤りを DB で止める） |

- 確定した下書きには、アプリが保存を受け付けない（409 `draft-already-finalized`）。下書きは確定した版の写しの元にすぎず、正式な内容は `record_version` だけにあるので、確定の後の下書きの行を DB で凍らせることはしない（守るのは 5.2 の `record_version` の権限）。
- `zero_app` に DELETE を与えない（下書きの破棄は M3 で、理由つきの操作として決める。13節）。

`records.record_version`（確定した版。追記だけ。REQ-320 の3を権限で守る）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`RecordVersionId`） |
| `tenant_id` | `uuid` | 非NULL |
| `record_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, record_id, patient_id) REFERENCES records.clinical_record (tenant_id, id, patient_id)` |
| `version_number` | `integer` | 非NULL、`CHECK (version_number >= 1)`、`UNIQUE (tenant_id, record_id, version_number)`（REQ-320 の5） |
| `supersedes_version_id` | `uuid` | `CHECK ((version_number = 1) = (supersedes_version_id IS NULL))`、`FOREIGN KEY (tenant_id, supersedes_version_id, record_id) REFERENCES records.record_version (tenant_id, id, record_id)`（同じ記録の版だけを指せる。M2.5 では常に NULL） |
| `correction_reason` | `text` | `CHECK ((version_number = 1 AND correction_reason IS NULL) OR (version_number > 1 AND length(btrim(correction_reason)) BETWEEN 1 AND 500))`（REQ-321 の3 を DB で守る口。M2.5 では常に NULL） |
| `subjective`・`objective`・`assessment`・`plan` | `text` | 非NULL、各 20,000 文字以下、NUL を含まない。`CHECK (length(btrim(subjective)) + length(btrim(objective)) + length(btrim(assessment)) + length(btrim(plan)) > 0)`（REQ-303 の1：全部空は確定できない） |
| `clinical_at` | `timestamptz` | 非NULL（診療の日時） |
| `last_drafted_at` | `timestamptz` | 非NULL（記録を書いた日時） |
| `author` | `uuid` | 非NULL（書き手） |
| `finalized_at` | `timestamptz` | 非NULL、既定 `now()` |
| `finalized_by` | `uuid` | 非NULL（`StaffId`） |
| `patient_demographics_version` | `integer` | 非NULL（確定時点の患者の基本情報の版。REQ-208 の3、ADR-0022） |
| `finalized_from_revision` | `integer` | 非NULL、`CHECK (finalized_from_revision >= 1)`（確定したときの下書きの `revision`。医師がどの保存の内容を見て確定したかを、書き換えられない表に残す。6.2 の手順3で比べる値。PR #251 の臨床安全の推奨6） |
| `finalize_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, finalized_by, finalize_request_id)` |

- `UNIQUE (tenant_id, id)`（M3 の追記・連鎖の表から指すため）、`UNIQUE (tenant_id, id, record_id)`（自分への外部キーと、下書きの `finalized_version_id` の外部キーの参照先）。
- `CHECK (finalized_by = author)`：M2.5 では書き手本人だけが確定する（REQ-320 の1）。代行入力（REQ-307、M3）で「指示した医師」が確定する形を足すときは、`instructing_physician` の列を足し、この CHECK を「`finalized_by` は書き手か指示した医師」に置き換える（10.4）。
- 「訂正済み」の状態は列に持たない。ある版を `supersedes_version_id` で指す新しい版があれば、その版は訂正済み（10.3）。
- #245 の実装で決めたこと：(1) 全部空の CHECK の `btrim` は、半角の空白だけでなく、タブ・改行・復帰・改ページ・垂直タブ・全角の空白も除く（`btrim(x, E' \t\n\r\f\x0B\u3000')`。受入試験が全角の空白・改行・タブだけの欄を空として扱うため）。アプリの判定（`string.IsNullOrWhiteSpace`）はこれより広いので、アプリが先に 400 で止める。(2) 訂正の理由の CHECK は `correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500` と書く（NULL の理由では `length` が NULL になり、CHECK が通ってしまうため。受入試験で見つかった）。(3) 4欄の NUL は PostgreSQL の text に入らないので CHECK を置かず、アプリが 400 で止める。(4) 守る列のトリガーの SQLSTATE は受付と同じ `ZR001`、関数は `records.record_draft_keep_identity()`。
- 起動時の確かめ（`DatabaseRoleGuard` の7）の追記だけの表の一覧に、`records.clinical_record` と `records.record_version` を足す。表の名前は Records のモジュールのコード（`RecordsModule.AppendOnlyTables`）から渡し、関門のファイルの性格の一覧と同じであることを既存の試験の形で確かめる（`docs/specs/db-roles.md` 7節の「T-04 で同じ形を足すかを決める」への答え：足す）。

### 5.3 `billing_link` スキーマ（#246）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `billing_link.patient_link` | 確定版・保存期間あり | SELECT、INSERT |
| `billing_link.patient_link_current` | 保存期間あり（いまの対応） | SELECT、INSERT（UPDATE は M3 の付け替えで足す） |
| `billing_link.submission` | 確定版・保存期間あり | SELECT、INSERT |
| `billing_link.submission_attempt` | 確定版・保存期間あり | SELECT、INSERT |
| `billing_link.submission_attempt_result` | 確定版・保存期間あり | SELECT、INSERT |

`billing_link.patient_link`（患者の対応の記録。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL |
| `external_patient_number` | `text` | 非NULL、`CHECK (external_patient_number ~ '^[0-9A-Za-z]{1,20}$')` |
| `linked_at` | `timestamptz` | 非NULL、既定 `now()` |
| `linked_by` | `uuid` | 非NULL（`StaffId`） |
| `verification` | `text` | 非NULL、`CHECK (verification IN ('not_verified','matched'))`（M2.5 は常に `not_verified`。M4 でレセコンの患者情報と照らした結果を入れる） |
| `replaces_link_id` | `uuid` | M2.5 は常に NULL（M3 の付け替えで前の対応を指す） |
| `reason` | `text` | `replaces_link_id` があれば非NULL（M3）。M2.5 は NULL |

- `UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, id, patient_id, external_patient_number)`（`patient_link_current` と `submission` の4列の外部キーの参照先。PR #251 の code の推奨2）。

`billing_link.patient_link_current`（いまの対応）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`patient_id` | `uuid` | 主キー |
| `link_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, link_id, patient_id, external_patient_number) REFERENCES billing_link.patient_link (tenant_id, id, patient_id, external_patient_number)` |
| `external_patient_number` | `text` | 非NULL、`UNIQUE (tenant_id, external_patient_number)` |

- 一つの ZERO の患者に一つのレセコンの番号、一つのレセコンの番号に一つの ZERO の患者。打ち間違いで既に使われている番号を入れると一意制約で 409 になる（別の患者の会計に付くことを防ぐ）。
- M2.5 は作るだけ（付け替えは 409 `patient-link-exists`）。M3 の付け替えは、`patient_link` に新しい行を足し、この行を UPDATE する（理由つき。そのとき `zero_app` に表単位の UPDATE を足し、`tenant_id`・`patient_id` を書き換えさせないトリガーを所有者が作る。5節の共通の決まり。列単位の UPDATE は与えない）。

`billing_link.submission`（送信の操作。冪等キーの単位。送った内容を型つきの列で持つ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `encounter_id` | `uuid` | 非NULL（`EncounterId`） |
| `patient_id` | `uuid` | 非NULL |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('visit_registration'))`（M3 で `'medical_data'`・`'medical_data_deletion'`・`'visit_cancellation'` を足す） |
| `generation` | `integer` | 非NULL、`CHECK (generation >= 1)`、`UNIQUE (tenant_id, encounter_id, kind, generation)`（M2.5 は常に1。同じ受付の同じ種類の送信は一つ） |
| `idempotency_key` | `uuid` | 非NULL、`UNIQUE (tenant_id, encounter_id, idempotency_key)`（REQ-501 の3）、`UNIQUE (tenant_id, requested_by, idempotency_key)`（ADR-0012） |
| `requested_at` | `timestamptz` | 非NULL、既定 `now()` |
| `requested_by` | `uuid` | 非NULL（`StaffId`） |
| `patient_link_id` | `uuid` | 非NULL（送ったときの対応の記録。`FOREIGN KEY (tenant_id, patient_link_id, patient_id, external_patient_number) REFERENCES billing_link.patient_link (tenant_id, id, patient_id, external_patient_number)`。送信の患者・患者番号と対応の記録の組を DB で結び、組み立ての誤りで別の患者の番号が入ることを止める。HZ-106） |
| `external_patient_number` | `text` | 非NULL（送った値） |
| `service_date` | `date` | 非NULL |
| `department_code` | `text` | 非NULL |
| `attending_physician` | `uuid` | 非NULL（`StaffId`） |
| `physician_code` | `text` | M2.5 は NULL（M3 で医師の対応表の値を入れる） |
| `visit_kind` | `text` | 非NULL |
| `finalized_record_count` | `integer` | 非NULL、`CHECK (finalized_record_count >= 1)`（確定した記録があることを送った事実） |

- 内容は送るときに一度だけ組み立て、送り直し・照会はこの行の値をそのまま使う（同じ内容しか送らない）。
- 来院の登録は、レセコンから見た来院の鍵（患者番号・診療日・診療科）ごとに一つだけにする：`CREATE UNIQUE INDEX … ON billing_link.submission (tenant_id, external_patient_number, service_date, department_code) WHERE kind = 'visit_registration' AND generation = 1`。照会（6.6）はこの鍵で探すので、鍵が同じ送信が2つあると、照会の `found` が別の受付で登録された来院を指し、届いていない受付が「受理」になる（PR #251 の臨床安全の必須1、HZ-107）。同じ日・同じ診療科の2つ目の受付（REQ-103 の4）の送信は 6.5 の手順5で 409 `same-day-visit-already-submitted` にし、同時に送られたときはこの一意の索引が後の方を止める。`generation` 2 以降（M3 の送り直しの世代）は同じ受付の続きなので索引から外す。2つ目の来院をレセコンでどう扱うかは M4（13節の10）。
- 内容の明細（M3 の診療行為・病名）は、種類ごとの子の表（`submission_item` など）を足して持つ（10.5）。

`billing_link.submission_attempt`（試行。外へ呼ぶ前にコミットする）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `submission_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, submission_id) REFERENCES billing_link.submission (tenant_id, id)` |
| `attempt_number` | `integer` | 非NULL、`UNIQUE (tenant_id, submission_id, attempt_number)` |
| `mode` | `text` | 非NULL、`CHECK (mode IN ('send','inquire'))` |
| `attempt_key` | `uuid` | 非NULL、`UNIQUE (tenant_id, submission_id, attempt_key)`（同じ操作の二度押しを1回にする） |
| `started_at` | `timestamptz` | 非NULL、既定 `now()` |
| `started_by` | `uuid` | 非NULL（`StaffId`） |

`billing_link.submission_attempt_result`（試行の結果。外から戻った後に別のトランザクションで書く）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `attempt_id` | `uuid` | 主キー（1つの試行に結果は一つ）、`FOREIGN KEY (tenant_id, attempt_id) REFERENCES billing_link.submission_attempt (tenant_id, id)` |
| `tenant_id` | `uuid` | 非NULL |
| `outcome` | `text` | 非NULL、`CHECK (outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown','found','not_found'))` |
| `external_visit_ref` | `text` | `accepted`・`found` なら非NULL（レセコンの受付の識別子）、それ以外は NULL。`CHECK (… ~ '^[0-9A-Za-z_-]{1,40}$')` |
| `error_code` | `text` | NULL か `^[0-9A-Za-z_-]{1,20}$`（レセコンが返した符号だけ。文言は入れない） |
| `finished_at` | `timestamptz` | 非NULL、既定 `now()` |

- 失敗の分類（REQ-503 の1）との対応：通信の失敗 → `not_delivered`（届いていないと言い切れるとき）か `unknown`、認証・証明書の失敗 → `auth_failure`、業務のエラー → `rejected`、他端末使用中 → `other_terminal_in_use`、時間切れ・二重登録の疑い・応答の形の誤り → `unknown`。照会の結果は `found`・`not_found`・`unknown`。
- レセコンの文言（`Api_Result_Message` など）は保存しない。患者の氏名を含みうるため（REQ-501 の6）。

連携の状態（REQ-502。受付ごとに、最大の `generation` の送信の最後の試行から決める。保存しない）：

| 状態 | 符号 | 条件 |
| --- | --- | --- |
| 未送信 | `not_submitted` | 送信がない。または最後の試行の結果が `not_delivered`・`not_found`（届いていないと分かっている。前回の失敗の印 `previousAttemptNotDelivered` を付ける。4.2） |
| 送信中 | `sending` | 最後の試行に結果がなく、始めてから「試行の期限」（9.2）を過ぎていない |
| 受理 | `accepted` | 最後の試行の結果が `accepted`・`found` |
| 拒否 | `rejected` | 最後の試行の結果が `rejected`・`auth_failure`・`other_terminal_in_use`（理由の分類 `rejectionCategory` を `business_error`・`auth_failure`・`other_terminal_in_use` で一緒に返す。4.2） |
| 不明 | `unknown` | 最後の試行の結果が `unknown`。または結果がないまま試行の期限を過ぎた |

`rejected` は「レセコンが受け取らなかった」ので送り直してよい。`unknown` は照会が済むまで送り直せない（REQ-503 の3）。

## 6. 状態の連動の手順（ADR-0023）

### 6.0 共通の決まり

- 連動は、状態を持つモジュールの公開メソッドを、呼ぶ側と同じ作業の単位のトランザクションの中で呼んで行う。呼ばれた側が遷移の規則を確かめ、自分の表にだけ書く。呼ぶ側は他のモジュールの表を読み書きしない。
- ロックの順番を一つに決める：**受付のいまの状態の行（`reception.encounter_state`）→ 自分のモジュールの行 → 監査の連鎖（コミットの直前。ADR-0012）**。受付に関わる操作で受付の行をロックするものは、自分の行をロックする前に `IEncounterProgress.LockAsync` を呼ぶ。受付の作成だけは、受付の行がまだないので `reception.patient_day` の行をロックする。これで、どの2つの操作の組でもロックの順が逆にならない。
- 外部への呼び出し（レセコン）はトランザクションの中で待たない（6.5）。
- どの書き込みも、監査の記録を同じトランザクションに積む（8節）。
- 冪等キー（`requestId`・`idempotencyKey`・`attemptKey`）で「既に処理したか」を確かめるのは、その操作のロック（受付の行、受付の作成では `patient_day` の行）を取った後にする。同じキーの要求が同時に2つ来ても、後の方はロックを待ってから1回目の結果を見つけ、1回目と同じ結果を返す（ロックの前に確かめると、両方が「まだ」と判断し、後の方が 409 や一意制約の違反になる）。それでも一意制約の違反が起きたとき（実装の誤り）は 500 にせず、トランザクションをやり直して同じキーの結果を読み直す。
- 例外：来院の登録の送信の、同じ患者番号・診療日・診療科の一意の索引（5.3）の違反は、実装の誤りではなく想定した経路（同じ日・同じ診療科の2つの受付を同時に送った。ロックする受付の行が別々なので両方が 6.5 の手順5を通る）。トランザクションをやり直し、6.5 の手順5で 409 `same-day-visit-already-submitted` を返す。誤りとしてのエラーのログには出さない（索引の名前で見分ける）。

### 6.1 受付の遷移の規則（Reception の中）

| 契機 | 呼ぶ所 | 今の状態 → 次 | 既に先にいるとき | 取消のとき |
| --- | --- | --- | --- | --- |
| 受付を作る | Reception（7.1） | なし → `accepted` | ― | ― |
| 予診を記録（#531） | Records → `PreinterviewRecordedAsync` | `accepted` → `pre_examined`（中身に `preinterview.record` が要る予診だけ。身長・体重だけの予診では進めない。`preinterview.md` 16節の7） | 変えずに成功 | 予診を作らない（409 `encounter-cancelled`） |
| 診察を始める | Reception（7.1） | `accepted`・`pre_examined` → `in_examination` | 変えずに成功（同じ応答） | 409 `encounter-cancelled` |
| 医師の記録を確定 | Records → `RecordFinalizedAsync` | `accepted`・`pre_examined`・`in_examination` → `examination_finished` | 変えずに成功（2件目の記録、会計待ちの後の確定。M3 の印は 10.6） | 確定させない（409）。ただし取消は記録があると行えないので、通常は起きない |
| 送信の操作 | BillingLink → `BillingSubmittedAsync` | `examination_finished` → `awaiting_billing` | 変えずに成功（送り直し・照会） | 409 `encounter-cancelled` |
| 受付を取り消す | Reception（7.1） | `accepted`・`pre_examined`・`in_examination` → `cancelled`（記録・予診・生きている問診がないときだけ。409 の本文 `remainingRecordKinds`。問診は `questionnaire`（#546、`questionnaire-intake.md` 6.8）、栄養指導の記録は `nutrition_record`（#1126 の実装から。`nutrition-records.md` 7.7）） | `examination_finished` 以降は 409 `encounter-has-records`（記録があるため） | 変えずに成功（同じ理由・同じ職員の二度押し）か 409 |

状態は後ろへは戻らない（手での戻しは M3、理由つき。10.1。#545 で `docs/specs/reception-list-remaining.md` 4節・ADR-0055 に決めた：`cause = 'manual_revert'` で、予診済み・診察中・診察終了から一つ前の段へだけ戻す）。 「会計済みにする」（`awaiting_billing`・`examination_finished` → `settled`）の行は `billing-link-m3.md` 14.3（#542）。

### 6.2 記録の確定（#245）

`POST /api/records/{recordId}/finalize`、1つのトランザクション：

1. 記録の行を読む（見えなければ 404）。本文の `patientId`・`encounterId` が記録の患者・受付と違えば 409 `record-context-mismatch`（REQ-301 の1、NFR-027 の3。別のタブ・別の患者の画面からの確定を止める）。
2. `IEncounterProgress.LockAsync(受付)` で受付の行をロックする。
3. 同じ `requestId` で既に確定した版があれば（同じ職員）：同じ記録で、本文の `versionNumber`・`attemptNumber` がその版を確定した下書きと同じ、版の `finalized_from_revision` が `expectedRevision` と同じなら、その版を 200 で返す（何も足さない）。1つでも違えば 409 `request-id-reused`（6.0 の「ロックの後に確かめる」）。
4. 本文の `versionNumber`・`attemptNumber` の下書きの行を `FOR UPDATE` で読む（なければ 409 `draft-not-found`）。**最新の下書きではなく、画面が見ていた下書きを読む**（#1183。`revision` は版・試みごとに1から数えるので、`revision` だけを比べると、別の画面で確定・破棄した後に始まった別の下書きと番号が偶然そろい、見ていない中身が確定する。HZ-104）。確かめる順は、下書きの書き手、確定・破棄の状態、`revision` とし、最新の下書きの番号や中身は返さない。下書きの `author` が今の職員でなければ 403 `not-draft-author`（NFR-012 の3、REQ-320 の1。拒否の記録を残す）。既に確定していれば 409 `draft-already-finalized`。`revision` が `expectedRevision` と違えば 409 `draft-revision-conflict`（医師が画面で見た内容と違う内容を確定させない。NFR-022）。4欄がすべて空なら 400。`clinical_at` の日付（`Asia/Tokyo`）が受付の診療日と違えば 400 `clinical-at-outside-service-date`（7.2）。
5. `IPatientDirectory.GetCurrentDemographicsVersionAsync(患者)` で患者の版の番号を読む。
6. `record_version` に版を足し（`finalized_from_revision` に下書きの `revision` を入れる）、下書きの `finalized_version_id` を入れる。
7. `IEncounterProgress.RecordFinalizedAsync(ロック, 版の ID)`（記録の種類が医師の SOAP のとき）。
8. 監査（`record.finalized`、受付の側は `reception.status_changed`）を積み、コミットする。

「結果が分からない」（503 `commit-outcome-unknown`）のときは、画面は同じ `requestId`・同じ `versionNumber`・`attemptNumber`・同じ `expectedRevision` で送り直す（ADR-0012）。1回目が保存されていれば手順3で同じ版が返る。

> #421（ADR-0036）で足す：手順4の後に、医師の SOAP なら同じ受付の確定も破棄もしていない処方の下書きを `IEncounterOpenOrderDrafts`（Records が定め、Orders が実装）で数え、1件でもあれば 409 `open-prescription-drafts`。あわせて、`examination_finished` 以降の受付には処方を作らせない（409 `encounter-examination-finished`。記録の確定の後に下書きができて漏れるのを防ぐ）。受付の取消（6.4）は処方があっても拒む（`IEncounterRecordPresence` を Records と Orders の複数の実装にする）。細部は `docs/specs/prescriptions.md` 3.3・6.5。

### 6.3 下書きの作成と保存（#245）

- 作成 `POST /api/encounters/{encounterId}/records`：確かめる順は次のとおり。
  1. `IEncounterProgress.LockAsync` で受付をロックし、受付の患者と本文の `patientId` を照らす（違えば 409 `record-context-mismatch`）。
  2. 同じ職員の同じ `requestId` の記録（`clinical_record.create_request_id`）が既にあれば：同じ受付・同じ患者・同じ種類なら、その記録の `recordId` と今の下書きの `revision` を 200 で返す（何も足さない）。違えば 409 `request-id-reused`（6.0 の「ロックの後に確かめる」）。この確かめを手順4より先に置くのは、結果が分からない失敗の送り直しが、1回目に自分が作った記録に当たって 409 `open-draft-exists` にならないようにするため（6.2 の手順3と同じ考え方）。
  3. 取消の受付なら 409 `encounter-cancelled`。
  4. 同じ職員の、同じ受付・同じ種類の確定していない記録があれば 409 `open-draft-exists`（その記録の ID を返す。二度押しや別のタブで記録が2つにならないように）。
  5. 記録の行と版1の下書きを足す。`clinical_at` には受付時刻を入れる。受付の状態は変えない（診察の開始は 7.1 の操作）。
- 保存 `PUT /api/records/{recordId}/draft`：受付のロックは取らない（受付の状態を変えないため）。記録の患者・受付と本文を照らし、本文の `versionNumber`・`attemptNumber` の下書きの行を `FOR UPDATE` で読み（最新の下書きではない。6.2 の手順4と同じ。#1183。なければ 409 `draft-not-found`）、作成者を確かめ（違えば 403 `not-draft-author`）、その下書きが確定済みなら 409 `draft-already-finalized`・破棄済みなら 409 `draft-discarded` で断り、`revision` を比べ（違えば 409 `draft-revision-conflict`。今の `revision` と保存した時刻だけを返す）、内容を書いて `revision` を1つ増やす。`clinicalAt` の日付が受付の診療日（`IEncounterDirectory.GetAsync`。受付の行は変わらないのでロックは要らない）と違っても、保存は受け付け、応答の `clinicalAtOutsideServiceDate` を true にする（止めるのは確定だけ。6.2 の手順4、7.2）。保存でも止めると、医師が日付を誤ったまま書き続けたとき、自動の保存（14.6）が本文ごと拒まれ、自動ロックの前の保存も失敗して入力を失うため（PR #251 の code の推奨1）。

### 6.4 受付の取消（#244）

`POST /api/encounters/{encounterId}/cancel`：受付の行をロックし、`IEncounterRecordPresence.HasAnyRecordAsync` が true なら 409 `encounter-has-records`。記録の作成（6.3）も同じ受付の行をロックするので、取消と記録の作成が同時に来ても、どちらかが先に終わってから後の方が確かめる（取り消した受付に記録ができない、記録のある受付が取り消されない）。

### 6.5 送信（#246）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

`POST /api/encounters/{encounterId}/billing-submissions`：

- トランザクション1：
  1. `IEncounterProgress.LockAsync` で受付をロックする。取消なら 409 `encounter-cancelled`。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`。
  2. 同じ受付の送信（`generation` 1）が既にあれば：同じ `idempotencyKey` なら今の状態を 200 で返す（何もしない）。違う `idempotencyKey` なら 409 `already-submitted`（今の状態を返す。送り直しは 7.3 の操作で行う）。同じ `idempotencyKey` が別の受付で使われていれば 409 `idempotency-key-reused`。
  3. `IEncounterRecordFacts.GetAsync` で確定した医師の記録が1件以上あるか確かめる。なければ 409 `no-finalized-record`（REQ-501 の1）。
  4. 患者の対応（`patient_link_current`）がなければ 409 `patient-link-missing`（REQ-501 の5。送らない）。
  5. 同じ患者番号・診療日・診療科（`EncounterSummary` の診療科の符号）の来院の登録の送信（`generation` 1）が、別の受付で既にあれば 409 `same-day-visit-already-submitted`。見つかった送信の `patient_id` が今の受付の患者と同じときだけ、その受付の `encounterId` を本文に入れる。違えば `encounterId` を入れない（M2.5 では番号を付け替えないので起きないが、M3 の付け替え（5.3）の後は、同じ番号の前の送信が別の患者のものでありうる。別の患者の受付IDを返して、それを開く入口にしないため。PR #251 の security の推奨1。13節の11）。何も足さず、部品も呼ばない。同じ日・同じ診療科の2つ目の受付（REQ-103 の4）を送ると、相手が二重登録の疑いで返し、照会が1つ目の受付の来院を見つけて「受理」になるため（5.3 の一意の索引の説明、HZ-107）。2つ目の受付の会計は、レセコンで直接扱う（M2.5。13節の10）。BillingLink の自分の表だけを見る確かめで、2つの受付を同時に送ったときは一意の索引が後の方を止め、6.0 の決まりでやり直して、この 409 を返す。
  6. 送る内容を組み立てて `submission` を足し、試行1（`send`）を足す。
  7. `IEncounterProgress.BillingSubmittedAsync`（「会計待ち」へ）。
  8. 監査を積み、コミットする。
- トランザクションの外：`IReceiptSystemAdapter.SubmitVisitAsync` を、試行の期限より短い時間の上限（9.2）で呼ぶ。部品が投げた例外はすべて `unknown` に読み替える（部品の不具合で「届いていない」と誤らない）。
- トランザクション2：結果の行と監査を書いてコミットする。ここで失敗しても（DB の障害など）、試行は結果のないまま残り、試行の期限を過ぎると「不明」になって照会に回る。送ったのに台帳に何も残らない、は起きない（試行の行はトランザクション1でコミット済み）。
- 応答：トランザクション2の後の状態。トランザクション1がコミットできなかったら送らない。

受付を「会計待ち」にするのは、送信の操作を台帳に残した時点（トランザクション1）で、結果を待たない。受付の進み具合（会計待ち）と連携の結果（受理・拒否・不明）は別の軸で、一覧には両方を出す（REQ-105 の6）。

### 6.6 照会と送り直し（#246）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

- 照会 `POST /api/billing-submissions/{submissionId}/inquiries`：最後の試行が「不明」のときだけ受け付ける（送信中なら 409 `submission-in-progress`、それ以外は 409 `inquiry-not-needed`）。受付のロック → 試行（`inquire`）を足してコミット → 外で `FindVisitAsync`（送った行の患者番号・診療日・診療科で探す）→ 結果を書く。`found` なら「受理」になり、送り直さない。`not_found` なら「未送信（前回は届かなかった）」になり、送り直せる。
  - `found` を「この送信が届いた」と読んでよいのは、同じ鍵（患者番号・診療日・診療科）の来院の登録の送信が ZERO の中に一つしかないから（5.3 の一意の索引、6.5 の手順5）。この前提を崩す変更（同じ日・同じ診療科の2つ目の来院の送信を許す、照会の鍵を変える）は、照会の `found` の読み方と一緒に変える。レセコンの側で職員が直接登録した来院を、ZERO の送信の `found` と読む場合は残る（M4。13節の10）。
- 送り直し `POST /api/billing-submissions/{submissionId}/resends`：最後の試行が `rejected`・`auth_failure`・`other_terminal_in_use`・`not_delivered`・`not_found` のときだけ受け付ける。「不明」「送信中」は 409（照会が先。REQ-503 の3）。内容は `submission` の行の値をそのまま使う。
- どちらも本文に `attemptKey` を持ち、同じ鍵の二度押しは同じ試行の今の結果を返す。
- 模擬の相手は、同じ患者番号・同じ日・同じ診療科の二つ目を「二重登録の疑い」で拒み、部品はそれを `unknown` として返す。照会で `found` になり、二重に登録されない（REQ-503 の5）。ZERO の中では同じ鍵の送信は一つなので、この「二つ目」は同じ送信の送り直し（届いていたのに `not_found` と読んだ、相手の側で遅れて処理された、など）のときだけ起きる。

## 7. API

共通の決まり（`docs/specs/patients.md` 5節と同じ）：

- すべて認証が要る。判定の順は、認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は存在しない ID と1バイトも違わない応答。REQ-703 の2）→ 入力の検査（400）→ 業務の判断（409）。
- 書き込みの POST・PUT は、`/api` の偽造リクエスト対策の対象に入る。
- 失敗の本文は ProblemDetails。409 は `type`（`urn:zero:problem:<符号>`）で見分ける。本文・ログに、要求の値（SOAP の文、理由、レセコンの患者番号）を写さない。
- 書き込みの本文は、操作の対象の患者 `patientId` を必ず持ち、サーバーは対象の行が属する患者と照らす（REQ-301 の1、NFR-027 の3、lessons の「操作の対象の患者は比べる版でも結ぶ」）。
- 食い違いの応答を 404 でなく 409 `record-context-mismatch` にする理由：`patients.md`（NFR-027 の3）はパスが患者を指し、別の患者の版・印を「その患者にはない」として 404 にした。この設計ではパスが受付・記録・送信を指し、その行は同じ医療機関の中に実在する。本文の患者・受付と食い違うのは「古い画面・別のタブから送った」ことで、画面がそれと分かって患者を開き直させる必要があるので、409 で区別する。別の医療機関の行は、照らす前の取得で 404 になる（7 の判定の順）。409 の本文には、対象の行が実際に属する患者・受付（ID・氏名）を入れない（画面は自分の持つ `patientId`・`encounterId` で開き直す）。
- 患者の識別情報・記録の中身を返す応答は、監査ログのコミットの後にだけ返す（ADR-0012）。

### 7.1 受付（Reception、#244）

| API | 操作の権限 | 内容 |
| --- | --- | --- |
| `GET /api/reception/options` | `appointment.manage` | 有効な診療科の一覧と、担当医の候補（`ListActivePhysiciansAsync`。職員のID・表示名・利用者ID。利用者ID は同じ氏名の医師を見分けるため。`staff-administration.md` 21.8）。患者情報を含まない |
| `POST /api/encounters` | `appointment.manage` | 受付を作る。本文：`requestId`、`patientId`、`departmentId`、`attendingPhysician`、`visitKind`、`sameDayReason?`、`identityLinkAcknowledged`。201 で `encounterId`・状態。409：`same-day-encounter-exists`（同じ日・同じ診療科の取消でない受付の受付ID・受付時刻を返す。理由を付けて送り直す）、`identity-link-acknowledgement-required`（有効な同一人物の疑いの印の相手の `patientId`・患者番号を返す。画面はこの患者のまま受け付けるか、相手の患者に切り替えるかを選ばせる）、`request-id-reused`。同じ `requestId` の送り直しで中身が同じなら 200（新しく作らない） |
| `GET /api/encounters?serviceDate=` | `appointment.manage.view` | その日（既定は今日。M2.5 は今日だけを受け付ける）の受付の一覧。行ごとに：受付ID、患者ID・患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無（`hasSameKana`）・同一人物の疑いの印の有無（すべて `GetBannersAsync` の `PatientBanner` から。UI-3-10、NFR-027 の5）、受付時刻、診療科（ID・名前）、担当医（`StaffId`・表示名）、来院の種類、状態、連携の状態（4.2 の `BillingLinkStatusView`：`status`・`previousAttemptNotDelivered`・`rejectionCategory`・`needsInquiry`）。応答に `serverNow`（待ち時間を端末の時計で計らないため）。取消の受付も状態「取消」で出す |
| `GET /api/encounters/{encounterId}` | `appointment.manage.view` | 1件の受付（診察画面・会計連携の画面が、開いた受付と患者の組を確かめ、見出しを出すため）。項目：受付ID、`patientId`、診療日、受付時刻、診療科（ID・符号・名前）、担当医（`StaffId`・表示名）、来院の種類、状態。患者の識別情報は返さない（画面は `GET /api/patients/{patientId}` で開く。閲覧の記録はそこで残る） |
| `GET /api/patients/{patientId}/encounters/today` | `appointment.manage.view` | 患者1人の今日の受付（取消を含む）。患者の基本情報の「本日」で、受付済みと分かるようにするため（#1302）。識別情報・理由・会計連携の状態は返さない。形・監査・失敗の扱いの正本は `patient-today-encounters.md` 4・5節 |
| `POST /api/encounters/{encounterId}/start-examination` | `record.physician.write` | 本文：`patientId`。診察を始める（6.1）。既に診察中以降なら変えずに 200。応答：受付の状態、`startedNow`（この要求で「診察中」にしたか）、診察を始めた医師（`StaffId`・表示名）と時刻（`cause = 'examination_started'` の遷移の行の `changed_by`・`changed_at`。受付済みから確定で直に「診察終了」に進んだ受付では、その行がないので `null`）。画面が、既に別の医師が始めていた受付だと知らせるため（13節の7） |
| `POST /api/encounters/{encounterId}/cancel` | `appointment.manage` | 本文：`patientId`、`reason`（1〜200文字）。6.4 |

- 職員の表示名は、Reception が `IStaffDirectory.GetDisplayNamesAsync`（既存。今は有効でない職員も名前を返す）で一度に引く。受付の行・遷移の行には `StaffId` だけを持ち、名前を写さない（名前は表示のための読み取りで、職員の名前を直しても過去の受付を書き換えない）。4.2 の `EncounterSummary` は他のモジュール向けの型なので、表示名を足さない（BillingLink が送るのは `StaffId`。7.4）。

`patient.basic.read` との関係：受付一覧は患者の識別情報の一覧を返すので、`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい一覧」の表に受付一覧の行を足した（住所・電話番号は返さない、監査は `reception.list_viewed`）。受付一覧を見られるのは `appointment.manage.view` を持つ職種（医師・看護師・医事職員）だけ。

### 7.2 記録（Records、#245）

| API | 操作の権限 | 内容 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/records` | `record.physician.write` | 本文：`requestId`、`patientId`、`recordType`（`physician_soap`）。201 で `recordId`・`revision`。同じ `requestId` の送り直しで中身が同じなら 200（新しく作らない）、違えば 409 `request-id-reused`。6.3 |
| `GET /api/encounters/{encounterId}/records` | `record.physician.write.view` | 受付の記録の一覧と中身：確定した版（全員分）と、自分の下書き（他人の下書きは「下書きあり（書き手）」だけを示し中身を返さない。REQ-302 の4）。項目は下の表。患者の情報を返すので、読む前に `IPatientAccessAudit.OpenAsync(患者, 受付が今日か, accessReason)` を呼ぶ |
| `PUT /api/records/{recordId}/draft` | `record.physician.write` | 本文：`patientId`、`encounterId`、`versionNumber`・`attemptNumber`（見ていた下書きの番号。必須で、ない・範囲の外なら 400。#1183）、`expectedRevision`、`subjective`、`objective`、`assessment`、`plan`、`clinicalAt`。200 で `revision`・`lastDraftedAt`・`clinicalAtOutsideServiceDate`（`clinicalAt` の日付が受付の診療日と違えば true。保存は受け付ける）。内容は返さない。6.3 |
| `POST /api/records/{recordId}/finalize` | `record.physician.write` | 本文：`requestId`、`patientId`、`encounterId`、`versionNumber`・`attemptNumber`（確かめの窓に出した下書きの番号。必須。#1183）、`expectedRevision`。200 で版の ID・版の番号・確定日時・受付の状態。6.2 |

`GET /api/encounters/{encounterId}/records` の応答の項目（`encounterId`・`patientId` と、次の3つの配列。並びはどれも記録の作成順）：

| 配列 | 1件の項目 | 含めるもの |
| --- | --- | --- |
| `finalizedVersions`（確定した版。全員分） | `recordId`、`versionId`、`versionNumber`、書き手（`StaffId`・表示名）、`finalizedAt`、確定した職員（`StaffId`・表示名）、`clinicalAt`、`lastDraftedAt`、4欄 | 各記録の最新の版だけ（M2.5 は版1だけ。訂正の後の古い版の閲覧は M3。10.3） |
| `myDrafts`（今の職員の、確定していない下書き） | `recordId`、`versionNumber`、`revision`、`clinicalAt`、`clinicalAtOutsideServiceDate`、`lastDraftedAt`、4欄 | 書き手が今の職員で `finalized_version_id` が NULL の下書き。6.3 の決まりで M2.5 は1受付に最大1件 |
| `otherDrafts`（他の職員の、確定していない下書き） | `recordId`、書き手（`StaffId`・表示名） | 中身・`revision`・時刻を返さない（REQ-302 の4、NFR-012 の3） |

- 職員の表示名は Records が `IStaffDirectory.GetDisplayNamesAsync` で一度に引く（7.1 と同じ。版の行には `StaffId` だけを持つ）。
- `draft-revision-conflict` の後に画面が取り込む「保存されている内容」（14.6.1）は、この応答の `myDrafts` を読み直して得る（409 の本文は中身を返さない。下の決まり）。
- 記録の状態（下書き・確定）は、どの配列に入っているかで表す。状態を文字の列で別に返さない。

- `clinicalAt` は ISO 8601（時差つき）で、サーバーの今より後は 400。日付（`Asia/Tokyo`）が受付の診療日（`service_date`）と違えば、確定は 400 `clinical-at-outside-service-date`（年や月の打ち間違いが確定して、M3 の過去の記録の並びで別の時期の記録として読まれることを防ぐ。PR #251 の臨床安全の推奨7）。保存は止めずに受け付け、応答と `myDrafts` の `clinicalAtOutsideServiceDate` を true にして画面に注意を出させる（保存でも止めると自動の保存が本文ごと拒まれ、入力を失いうるため。6.3、PR #251 の code の推奨1）。受付は診療所の診療時間の中で作るので、日をまたぐ診療は M2.5 では考えない。
- `record.physician.write` は `PhysicianOnlyOperations` に入っている（設定で他の職種に広げられない。REQ-701 の2）。診察の開始も同じ操作にする（医師が診察を始める操作のため）。
- 記録の中身（4欄）を返すのは `GET` だけ。書き込みの応答・409 は中身を返さない（`patients.md` の「ついでに今の状態を返す応答」の教訓）。
- #245 の実装で決めた項目名：作成の応答は `recordId`・`revision`。409 `open-draft-exists` の本文に既にある記録の `recordId`。保存・確定の 409 `draft-revision-conflict` の本文に `currentRevision`・`lastDraftedAt`。確定の応答は `recordId`・`versionId`・`versionNumber`・`finalizedAt`・`encounterStatus`（受付の状態の符号）。全部空の確定は 400 `all-fields-empty`。一覧の書き手・確定した職員は `author`・`finalizedBy`（`staffId`・`displayName`）。確定の本文に知らない項目（`finalizedAt`・`finalizedBy` など）があれば 400。作成者でない職員の保存・確定の拒否は、監査の `record.draft_saved`・`record.finalized` の `denied` として残す。

### 7.3 会計連携（BillingLink、#246）

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

| API | 操作の権限 | 内容 |
| --- | --- | --- |
| `GET /api/patients/{patientId}/receipt-system-link` | `billing.operate.view` | いまの対応（レセコンの患者番号・対応づけた職員（`staffId`・表示名。表示名は画面Bの「対応づけ：氏名 日時」のため #289 で足した）と日時・確かめの有無）。なければ `null` |
| `POST /api/patients/{patientId}/receipt-system-link` | `billing.operate` | 本文：`externalPatientNumber`、`confirmedPatientNumber`（画面が表示していた ZERO の患者番号。パスの患者の番号と違えば 409 `patient-number-mismatch`）。既にあれば 409 `patient-link-exists`、その番号が別の患者に使われていれば 409 `external-number-in-use`（相手の患者を示さない）。#1636 から、レセコンの患者と照らして足す：本文に `sexNotComparedConfirmed`（省けば偽）、返す 409・503 は `orca-adapter.md` 4.1 の表 |
| `POST /api/encounters/{encounterId}/billing-submissions` | `billing.operate` | 本文：`idempotencyKey`、`patientId`。6.5。応答：下の「連携の今の状態」。409 `same-day-visit-already-submitted`：同じ患者番号・診療日・診療科の来院を別の受付で既に送っている（その送信の患者が今の受付の患者と同じときだけ、その受付の `encounterId` を返す。違えば返さない。画面は「同じ日・同じ診療科の別の受付で既に送っています。この受付はレセコンで直接扱ってください」の趣旨を出す。6.5 の手順5） |
| `GET /api/encounters/{encounterId}/billing-submissions` | `billing.operate.view` | 応答：`state`（下の「連携の今の状態」）と `attempts`（台帳。試行の一覧：送信の ID・試行の番号・種類（`send`・`inquire`）・開始と終了の時刻・結果の分類（結果がなければ `null`）・レセコンの符号）。送った内容のうち患者番号は返さない。「レセコンで直した」の前に見た内容の印 `correctionContentsVersion`（#1327）は `billing-link-m3.md` 12.5 |
| `POST /api/billing-submissions/{submissionId}/inquiries` | `billing.operate` | 本文：`attemptKey`、`patientId`、`encounterId`。6.6。応答：下の「連携の今の状態」 |
| `POST /api/billing-submissions/{submissionId}/resends` | `billing.operate` | 本文：`attemptKey`、`patientId`、`encounterId`。6.6。応答：下の「連携の今の状態」 |

「連携の今の状態」（`state`。上の4つの応答と、`already-submitted` などの 409 で今の状態を返すときに同じ形で返す）：

| 項目 | 内容 |
| --- | --- |
| `status`・`previousAttemptNotDelivered`・`rejectionCategory`・`needsInquiry` | 4.2 の `BillingLinkStatusView` と同じ値（受付一覧の連携の列と同じ関数で作る。画面は試行から状態を組み立て直さない） |
| `submissionId` | 今の送信（最大の `generation`）の ID。送信がなければ `null`。照会・送り直しのパスに使う |
| `lastAttempt` | 最後の試行：種類、`startedAt`、`finishedAt`（結果がなければ `null`）、結果の分類（`outcome`。5.3 の符号。結果がなければ `null`）、レセコンの符号（`errorCode`）。送信がなければ `null`。画面が「10:50 に開始」「符号 E99」「つながらなかった／照会で見つからなかった」を出すため |
| `externalVisitRef` | `status = accepted` のとき、受理になった試行の相手の識別子。それ以外は `null` |
| `serverNow` | 応答を作ったときの DB の時刻（送信中の経過を端末の時計で計らないため） |

- 7.1 の受付一覧の連携の列と、この `state` は、同じ時刻に読めば同じ値になる（5.3 の決め方を一つの関数にする。4.2）。試験で、5.3 の表の各行の条件について両方の値を比べる。

### 7.4 差し替えられる部品の口（`IReceiptSystemAdapter`）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

```csharp
public interface IReceiptSystemAdapter
{
    Task<ReceiptSubmitOutcome> SubmitVisitAsync(ReceiptVisitSubmission submission, CancellationToken cancellationToken);
    Task<ReceiptInquiryOutcome> FindVisitAsync(ReceiptVisitQuery query, CancellationToken cancellationToken);
}

public sealed record ReceiptVisitSubmission(
    TenantId Tenant, Guid SubmissionId, int AttemptNumber, EncounterId Encounter, ExternalPatientNumber Patient,
    DateOnly ServiceDate, string DepartmentCode, StaffId AttendingPhysician, string? PhysicianCode,
    string VisitKind, int FinalizedRecordCount);
public sealed record ReceiptVisitQuery(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, string DepartmentCode);

// 結果：Accepted(ExternalVisitRef)、Rejected(ErrorCode)、AuthFailure、OtherTerminalInUse、NotDelivered、Unknown(UnknownCause)
// 照会：Found(ExternalVisitRef)、NotFound、Unknown(UnknownCause)
```

- 入力の項目は、ROADMAP の段階4の「その受付の識別子・患者の対応・診療日・診療科・担当医と、確定した記録があること」に合わせる。すべて `billing_link.submission` の行の値から作る（送り直しでも同じ値）。`AttendingPhysician`（ZERO の職員ID）は模擬の相手が受け取った担当医を記録するためのもので、ORCA の部品（M4）は使わず、医師の対応表の値 `PhysicianCode`（10.5）を送る。`Encounter` は ZERO の受付ID で、レセコンに受付の外部キーとして渡せるか（ORCA の項目）は M4 で決める。`SubmissionId`・`AttemptNumber` は部品のログ・相関に使うためのもので、相手に重複防止のキーとして送らない（3.4）。
- 部品は、決まった失敗を例外でなく結果の値で返す。`NotDelivered` は、届いていないと言い切れるとき（接続を拒まれた、名前を引けない）だけに使い、少しでも届いた可能性があれば `Unknown`。
- 医療機関IDを受け取るのは、この口だけの例外（部品は将来別のプロセスに出し、`ITenantContext` を持たないため。接続先と資格情報を医療機関ごとに選ぶのに使う。`docs/research/orca-weborca-api.md` 2.8節）。
- `Tenant` は、行単位のセキュリティの内側で読んだ `submission` の行から作り、`ITenantContext` の今の医療機関と一致することを BillingLink の中で確かめてから渡す。2つの医療機関で同じ患者番号を送り、模擬の相手の記憶が医療機関ごとに分かれていることを試験で確かめる（#246。PR #251 の security の推奨2）。
- 入力に患者の氏名・生年月日を入れない。部品は入力と応答の本文をログに出さない。
- 部品の登録は設定 `BillingLink:Adapter`（M2.5 は `mock` だけ）で選ぶ。`mock` は環境が Development・Testing・LocalCompose のときだけ許し、それ以外では起動を止める（実在の患者の会計が、どこにも届かないまま「受理」と出ることを防ぐ）。設定がなければ起動を止める。

### 7.5 模擬の相手（`Zero.ReceiptSystem.Mock`）

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

- 記憶の中に、医療機関ごとの「受け付けた来院」（ZERO の受付ID・患者番号・診療日・診療科・担当医・来院の種類・確定した記録の件数・相手の識別子）を持つ。API の受入テスト（#246・#247。同じプロセスでアプリを動かす形）が、送った値が受付のものと一致することを確かめるため、試験のコードからだけ読める照会（`MockReceiptSystem.Received`。HTTP の API にしない）を持つ。
- `FinalizedRecordCount` が 0 の送信は業務のエラー（`Rejected`、符号 `E01`）で拒む（ZERO が確定のない受付を送らないこと（REQ-501 の1）の守りが外れたときに、試験で気づくため）。アプリを起動し直すと消える（開発と試験の道具）。
- 同じ患者番号・診療日・診療科の二つ目は、二重登録の疑い（符号 `16`）として `Unknown(DuplicateSuspected)` を返す。
- 故障は、レセコンの患者番号の決まった値で起こす（制御用の API を作らない）。値は架空のデータにだけ使う：

| 患者番号 | 振る舞い |
| --- | --- |
| `99001` | 1回目の送信：受け付けて記憶に残してから、応答を返さない（`Unknown(Timeout)`）。照会すると見つかる |
| `99002` | 1回目の送信：記憶に残さずに `Unknown(Timeout)`。照会すると見つからない |
| `99003` | 送信はいつも業務のエラー（`Rejected`、符号 `E99`） |
| `99004` | 1回目の送信：`NotDelivered` |
| `99005` | 1回目の送信：`OtherTerminalInUse` |
| 上記以外 | 受け付ける（`Accepted`、相手の識別子を振る） |

「1回目」は、医療機関・患者番号ごとに記憶の中で数える。

## 8. 権限と監査

操作の権限（既存の `Operation` を使い、`PermissionTable` は変えない）：

| 操作 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 管理者 | 使う API |
| --- | --- | --- | --- | --- | --- | --- |
| `appointment.manage`（予約・受付） | ○ | ○ | × | ○ | × | 受付の作成・取消、選択肢 |
| `appointment.manage.view` | ○ | ○ | × | ○ | × | 受付一覧、受付1件 |
| `record.physician.write`（医師だけ。設定で変えられない） | ○ | × | × | × | × | 診察の開始、記録の作成・保存・確定 |
| `record.physician.write.view` | ○ | × | × | × | × | 記録の一覧と中身 |
| `billing.operate` | 閲 | 閲 | × | ○ | × | 患者の対応、送信、照会、送り直し |
| `billing.operate.view` | ○ | ○ | × | ○ | × | 対応・台帳を見る |

- 管理栄養士は M2.5 の流れに出てこない（栄養指導の予約だけの受付一覧は M3、REQ-107）。
- 看護師が医師の記録を見る操作（REQ-302）は #424 で決めた（13節の4、`record-history.md`）。

監査ログ（`AuditAction` に足す。すべて `audit` の連鎖。患者IDは、書いた行・読んだ行が属する患者の値から取り、パスの値を入れない）：

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `reception.encounter_created` | 必須 | `encounter` | 受付の作成 |
| `reception.encounter_cancelled` | 必須 | `encounter` | 取消 |
| `reception.status_changed` | 必須 | `encounter_status_change` | 遷移のたび（作成・取消を除く） |
| `reception.list_viewed` | なし | なし | 受付一覧（`patient.searched` と同じ扱い。一覧は今日の受付だけで、条件を変えて他の患者を順に引き出すことはできないので、lessons の「検索の監査」の危険は小さい。件数を残すかは `patient.searched` の形に合わせる） |
| `record.draft_created` | 必須 | `clinical_record` | 6.3 |
| `record.draft_saved` | 必須 | `clinical_record` | 6.3 |
| `record.finalized` | 必須 | `record_version` | 6.2 |
| 既存の `patient.viewed`・`patient.viewed_without_appointment` | 必須 | `patient` | 記録の一覧（`OpenAsync`） |
| 同上 | 必須 | `patient_today_encounters`（ID は患者ID。#1302 で足す） | 患者ごとの今日の受付（`OpenAsync`。`patient-today-encounters.md` 5節） |
| `billing_link.patient_linked` | 必須 | `patient_link` | 対応づけ |
| `billing_link.attempt_started` | 必須 | `submission_attempt` | 試行の行を足したとき（送信・照会・送り直し） |
| `billing_link.attempt_finished` | 必須 | `submission_attempt` | 結果を書いたとき |

- 本文・理由・レセコンの患者番号は監査ログに入れない（REQ-704 の2）。対象の ID から辿れる。
- 拒否（403。他の医師の下書き、権限のない職種）は、既存のとおり拒否の記録に残る。

## 9. 失敗したとき・誤って使われたときの扱い

### 9.1 一覧

| 場面 | 扱い |
| --- | --- |
| 権限のない職種（看護師・医事職員が記録を書く、管理栄養士が受付を作る） | 403。拒否の記録 |
| 別の医療機関の受付・記録・送信の ID | 404（存在しない ID と同じ本文） |
| 診察画面が別の患者・別の受付のまま保存・確定・送信 | 409 `record-context-mismatch`。何も書かない |
| 前の利用者の下書きに、ロックの後の別の医師が保存・確定 | 403 `not-draft-author`。拒否の記録。中身を返さない |
| 二度押し・送り直し（作成・確定・送信） | 冪等キーで1回分だけ。2回目は1回目の結果 |
| 同じキーで別の中身 | 409 `request-id-reused`・`idempotency-key-reused`。1回目の結果を返さない |
| 同じ記録を2つのタブで保存 | 後の方が 409 `draft-revision-conflict`。画面は読み直して、写し直すかを医師に選ばせる |
| 確定のコミットの結果が分からない | 503 `commit-outcome-unknown`。画面は同じキーで送り直す。内容を直した確定を出さない（ADR-0012） |
| 取消と記録の作成が同時 | 受付の行のロックで1件ずつ（6.4） |
| レセコンにつながらない・応答がない | 試行の結果が `not_delivered` か `unknown`。記録・受付一覧は影響を受けない（REQ-501 の7） |
| 送信の途中でアプリが落ちた | 試行は結果のないまま残り、試行の期限の後に「不明」。照会が要る |
| 「不明」のまま送り直そうとする | 409（照会が先） |
| 同じ日・同じ診療科の2つ目の受付を送る | 409 `same-day-visit-already-submitted`。部品を呼ばない。同時に送っても一意の索引で1つだけ（6.5 の手順5） |
| 患者の対応がない | 409 `patient-link-missing`。送らない |
| レセコンの患者番号の打ち間違いが、既に別の患者の番号 | 409 `external-number-in-use` |
| 確定した版を DB で直接 UPDATE・DELETE（実行用の利用者） | 権限がなく拒まれる（42501）。起動時の確かめも、権限が付いていれば起動を止める |
| 監査に書けない | 業務の書き込みも取り消し、503 か 500（ADR-0012） |

### 9.2 時間の上限

> #246 の細部（この節から変えるところを含む）は `docs/specs/billing-link.md`。変えたところは同 12節に一覧がある。

- 部品の呼び出しの上限：30秒（`BillingLink:AdapterTimeout`。システムの構成の値で、医療機関の設定ではない）。
- 試行の期限（結果のない試行を「不明」とみなすまで）：部品の上限 + 30秒。期限は DB の `now()` と `started_at` の差で決める。期限は部品の上限より長いので、期限を過ぎた試行の呼び出しは ZERO の側で必ず終わっている。ただし相手の側で遅れて処理される可能性は残るので、照会の後の送り直しでも相手の二重登録の確かめ（エラー16 に倣う）を頼りにする。
- `started_at` は DB の `now()`（トランザクション1の開始の時刻）で、部品の呼び出しはトランザクション1のコミットの後に始まる。ロックを長く待つと「期限を過ぎた試行の呼び出しは必ず終わっている」が崩れるので、#246 で、部品の呼び出しの上限を「`started_at` + 部品の上限」までの残り時間で切る（残りがなければ呼ばずに結果を `unknown` にする）などで主張どおりにする（PR #251 の code の推奨1）。

### 9.3 ログ

- アプリのログに出すのは、相関ID・操作の種類・送信と試行の ID・結果の分類だけ。SOAP の文、理由、レセコンの患者番号、送った内容、相手の応答の本文は出さない。部品（模擬の相手を含む）も同じ。
- 例外の文言にこれらの値を入れない（例外がログに出るため）。
- 部品が投げた例外を `unknown` に読み替えるとき、ログには例外の型の名前だけを出し、`Message`・`ToString()` は出さない。M4 の HTTP の部品では `IHttpClientFactory` の既定のログ（送る先の URI）を止めるか伏せる（#246。PR #251 の security の推奨3）。

### 9.4 臨床上の危険事象の一覧との対応

この設計で、`docs/requirements/hazards.md` に HZ-101〜111（受付・診療録・会計連携の流れ）を足した。対策の節は各行に書いた。実装のチケット（#244〜#247）は、作った試験の名前を各行の「確かめている試験」に書き入れ、「まだ確かめていないこと」を直す。既存の HZ-002・006・007・008・010（患者の識別）は、受付一覧の行（`GetBannersAsync`、患者ごとの今の版から組み立てる）と診察画面（#88 の開いている患者の表示）にも当たる。

HZ-107 には、同じ日・同じ診療科の2つ目の受付を送ると、照会が1つ目の受付の来院を見つけて、届いていない2つ目が「受理」になる場面が当たる（PR #251 の臨床安全の必須1）。この設計での対策は、来院の登録の送信を照会の鍵ごとに一つにする一意の索引（5.3）と、2つ目の送信の 409 `same-day-visit-already-submitted`（6.5 の手順5）、試験は 11.1 の #246。一覧の HZ-107 の行（起こりうること・対策・まだ確かめていないこと）に書き入れた。

## 10. M3 で足すものを、作り直しなしに受けられること

### 10.1 受付の残り（状態の手での戻し、予診済み・栄養指導中、名前の設定）

- 手での戻しは、`encounter_status_change` の `cause` に `'manual'` を足し、`reason` を必須にする CHECK を足す。表の形は変わらない。
  - #545 で `docs/specs/reception-list-remaining.md`（ADR-0055）に決めた：符号は `manual_revert`、二重送信の鍵 `request_id` の列を足す（表の形はこの列だけ変わる）。戻せる組・会計連携の事実で止める口（`IEncounterRevertBlockers`）・表示名の設定（`reception.status_labels`）・一覧の自動の反映は同メモを正とする。
- 状態を足す（`pre_examined` など）は、`to_status` の CHECK と Reception の遷移の表と順位に足す。いまの状態の行と複合の外部キーはそのまま。
- 名前の設定（REQ-105 の4）は、符号を変えずに表示名だけを設定（ADR-0014）で持つ。会計連携が使う符号は消せない、を Reception の遷移の表で守る。
- 予約からの受付（REQ-103 の1）は、`reception.appointment` を足し、受付に `appointment_id`（NULL 可）を足す。#306 で決めた（`docs/specs/appointments.md`、ADR-0031）：予約は `reception.appointment`・`appointment_event`・`appointment_state` の3つで持ち、受付の `appointment_id` は受付を作るときだけ入れ、外部キーに患者を含める。受付の取消（6.4）は結び付いた予約を「予約済み」に戻し、記録の確定（6.2）は予約を「受診済み」にする（どちらも Reception の中）。ロックの順は appointments.md 6.6。

### 10.2 保険の対応（REQ-207 の4）

- 受付と保険の選択：Reception に `reception.encounter_insurance_selection`（追記だけ。受付・Patients の保険の ID（#90 で決まる型）・選んだ職員と時刻）を足す。受付の表は変えない。受付のときに選ばなかった受付にも、後から選んだ記録を足せる。
  - #530（M3-01）で `docs/specs/reception-insurance.md` に決めた：選択（組）と中身（位置0が主保険、1〜4が公費。件と選んだときの版）の2表と、受付ごとの資格確認の表（REQ-104）。受付を作る要求は変えず、作った受付に選ぶ・記録する API を足す。細部は同メモを正とする。
- 保険の組合せ番号：ZERO は作らず、BillingLink に `billing_link.insurance_combination_link`（Patients の保険の組と、レセコンが返した組合せ番号の対応。追記だけ＋いまの対応、5.3 の患者の対応と同じ形）を足す。送信の行に `insurance_combination_number`（NULL 可。M2.5 の行は NULL で「保険の扱いより前」）を足す。
- 「対応が見つからない保険では送らない」（REQ-501 の5）は、6.5 の手順4に保険の確かめを足す。

### 10.3 記録の訂正・追記・取消・版の閲覧・同時編集（REQ-321〜326）

> #422（ADR-0037）で、訂正・取消・下書きの破棄・版の閲覧の細部を `docs/specs/record-corrections.md` に決めた。受付の取消の規則（6.1・6.4）、口（4.1・4.2）、表（5.2）を変えるところは同 14節に一覧がある。

- 訂正：確定した版から、`version_number + 1` の下書き（`record_draft` の新しい行。`author` は訂正する職員）を作り、確定で `supersedes_version_id` と `correction_reason` の入った `record_version` の行を足す。CHECK はすでに置いてある。古い版は書き換えない。「訂正済み」は新しい版の有無から決まる。
- 追記（REQ-322）：#548 で `docs/specs/record-addenda.md` に決め直した。追記は種類 `physician_addendum` の記録（それ自体が記録で、同じ下書き → 確定の流れを通る）で、`records.clinical_record` に元の記録と元の版を指す `addendum_of_record_id`・`addendum_of_version_id`・`addendum_of_version_number`（NULL 可。患者を含む複合の外部キー）を足す。細部は同メモを正とする。
- 取消（REQ-323）：`records.record_voiding`（追記だけ。記録・理由・職員・時刻。理由を CHECK で必須）を足す。版の表は変えない。取消された記録は会計連携の照会（10.6）で分かる。
- 同時編集（REQ-326）：`record_draft.revision` で既に止めている。訂正の下書きの競合は、`UNIQUE (tenant_id, record_id, version_number)` が後の確定を止める。
- 版の閲覧・出力：`record_version` をそのまま読む。

### 10.4 代行入力・看護記録・栄養指導の記録・受付なしの記録

> 栄養指導の記録は #538（ADR-0053）で `docs/specs/nutrition-records.md` に決めた（種類 `nutrition_guidance`、時間・形の列と版のトリガー、種類ごとの別の API と操作 `record.nutrition.write`）。細部は同メモを正とする。

- `record_type` と `record_context` の CHECK に値を足す。代行入力は `record_draft` と `record_version` に `entered_by`（入力者）と `instructing_physician`（指示した医師）を足し、5.2 の `finalized_by = author` の CHECK を置き換える（版の表の CHECK の置き換えは所有者の移行で行い、既存の行は条件を満たす）。

### 10.5 診療行為・病名の送信、医師・診療科の対応

> #423（ADR-0035）で直した。細部とチケットは `docs/specs/billing-link-m3.md`。

> 中途データの送信の明細の表・部品の口・エラー80・警告つき受理は `docs/specs/billing-medical-data.md`（#430）を正とする（明細は `submission_item` でなく種類ごとの表）。

- `submission.kind` に `'medical_data'` を足し、明細は `billing_link.submission_item`（送信ごとの診療行為・病名の行。量は量の型、REQ-501 の8）を足す。台帳の3つの表と状態の決め方はそのまま（billing-link-m3.md 9節の BL-4）。
- 中途データは、ZERO の受付とレセコンの受付の結び付け（`billing_link.visit_link`。billing-link-m3.md 4.1）がある受付についてだけ送る。結び付けは、レセコンの受付の持ち主が `zero` の医療機関では来院の送信の受理（または内容の合う照会）で、`receipt_system` の医療機関では医事職員の操作でできる（ADR-0035 決定1〜3）。
- 部品の口に `SubmitMedicalDataAsync`・`FindMedicalDataAsync`・`DeleteMedicalDataAsync` を足す。部分的な成功（REQ-503 の7）は結果に `partial` を足す。警告つきの成功（ORCA の `K1`〜`K3`）は `accepted_with_warning` にし、状態「警告つき受理」を足す（REQ-502 の2。BL-4）。
- 医師と診療科の対応：`billing_link.physician_link`・`department_link`（患者の対応と同じ形）を、**診療行為の送信ではなく来院の送信より前に要るもの**にする（ORCA の受付登録は医師コードを必須にし、ORCA にない診療科を拒む。#275 の報告 2.4 の #1・#2）。対応がなければ来院の送信は 409 `physician-link-missing`・`department-link-missing`。送信の `physician_code` に対応表の値を、`department_code` に対応表のレセコンの診療科コードを入れる（M2.5 の ZERO の診療科の符号を送る仮の扱いは BL-1 で終える）。来院の送信には受付時刻（`visit_time`）も足す（billing-link-m3.md 4.2・6.1。BL-1）。

### 10.6 送った後の訂正・取消（REQ-505）と照合（REQ-504）

> #423（ADR-0035）で直した。細部とチケットは `docs/specs/billing-link-m3.md`（BL-5・BL-6）。
> #431（BL-5）で、印の決め方（時刻でなく送った時点の写しとの比べ）・削除と新しい世代・受付の取消の順とロックの順を `billing-link-m3.md` 12節に決めた。食い違えば 12節を正とする。

- 「送った後に元の記録が変わった」の印は、BillingLink が照会のたびに、送信の `requested_at` と、`IEncounterRecordFacts` が返す最後の確定・訂正・取消の時刻を比べて決める。記録の確定から会計連携に書き込む連動は足さない（ADR-0023 の決定3）。
- 中途データの削除・送り直しは、`generation` を1つ増やした新しい送信として台帳に足す。
- 受付の取消でレセコンの受付も取り消す（REQ-505 の4）：Reception の取消の手順に「受付の結び付けがあればレセコンの側の取消が要る」の確かめを足す。持ち主が `zero` なら、取消の送信（`kind = 'visit_cancellation'`）を BillingLink の操作として行う（ORCA の受付の取消の後、同じ内容を送ると新しい受付ID で受け付けられ、取り消した受付ID は使い直されない。#275 の報告 2.4 の #8）。持ち主が `receipt_system` なら ZERO からは取り消さず、レセコンの側で取り消すよう職員に知らせる（受付を作った側が取り消す）。
- 照会は、送信の応答で受け取った相手の受付の識別子か、送った受付時刻で1件に絞り、見つかった受付の医師・診療科・受付時刻を送信と比べてから受理と読む。違えば「相違」（ADR-0035 決定5、billing-link-m3.md 6.2・6.3）。持ち主が `zero` なら、来院の送信の前に、その日のレセコンの受付を会計済みも含めて引き、ZERO が結び付けていない同じ患者・日・診療科の受付があれば送らない（ADR-0035 決定7、billing-link-m3.md 6.1。ORCA の16 は会計済み・保険組合せ違いの受付を見ないため）。
- 照合（REQ-504）：台帳と部品の一覧の照会（`ListVisitsAsync` を口に足す）を比べ、結果を `billing_link.reconciliation_run`・`reconciliation_item` に追記する。持ち主が `zero` の医療機関で「レセコンにだけある受付」が出たら、ORCA の受付画面でも受け付けた兆し（持ち主が2つ）として示す。

### 10.7 記録の要約値（REQ-320 の4、OQ-01、T-25）

- 版の表に列を足さない。T-25 で `records.record_version_chain`（ADR-0012 の連鎖の共通部品の形。連鎖の種類 `record_version`）を足し、版ごとに版の中身のハッシュ値を連鎖に入れる。
- M2.5 の間に確定した版（架空のデータ）は、T-25 の移行で、確定の順（`finalized_at`、同じ時刻は `id`）に連鎖へ入れる。版の表は書き換えない（INSERT・SELECT だけのまま）。
- 連鎖に入れる項目は、版の表のすべての列（`id`、`record_id`、`patient_id`、`version_number`、`supersedes_version_id`、`correction_reason`、4欄、`clinical_at`、`last_drafted_at`、`author`、`finalized_at`、`finalized_by`、`patient_demographics_version`、`finalized_from_revision`）を候補にし、T-25 で決める。

### 10.8 FHIR / JP Core（ADR-0003、実験 E1）

- 受付は FHIR の Encounter、確定した版は Composition（または DocumentReference）に変換できる項目（患者、日時、作成者、状態、版の来歴）を持つ。どれで書き出すかと失われる項目は、実験 E1（#248）の報告で決める。正本は 5節の表のまま。

## 11. どう確かめるか

### 11.1 自動の試験（実DB。`tests/Zero.Api.Tests/` の下にモジュールごとのフォルダ）

受入テスト（リスクA）は、テスト担当が実装より先に、この設計メモに沿って書く。少なくとも次を置く。試験の名前と `Trait("Req", …)` は要求の番号に合わせる。

#244（受付）：

- REQ-103 の2〜7 を条件ごとに：作成（4項目の保存、受付時刻がサーバーの時刻）、同じ日・同じ診療科の 409 と理由つきの2件目、同時に2人が同じ患者を受け付けても2件目が 409 になる（`patient_day` のロック）、取消（理由が残る、記録があれば 409）、同一人物の疑いの印の 409 と、相手の患者での受付。
- 6.1 の遷移の表を行ごとに（既に先にいる、取消）。`encounter_state` を遷移なしで UPDATE すると外部キーで拒まれる（所有者の接続で試す）。
- `IPatientVisitInfo` の実装（最終来院日、当日の受付の有無）と、それによる閲覧の記録の「受付あり・なし」。
- 受付一覧の項目（REQ-105 の1）。行に生年月日・`hasSameKana`・同一人物の疑いの印が、患者ごとの今の版の値で入る（同じ読みの患者の組で確かめる）。看護師・医師・医事職員は見られ、管理栄養士・管理者は 403。
- `GET /api/encounters/{id}` に担当医の表示名が入り、患者の識別情報（氏名など）が入らない。
- `start-examination`：1人目の医師で `startedNow = true`、2人目の医師で `startedNow = false` と1人目の医師の名前・時刻が返り、状態は変わらない。
- 医事職員と看護師は診察を始められない（403）。
- `LockedEncounter` を Reception の外で組み立てる呼び出しが、コンパイルできないか例外になる（4.2）。
- `zero_app` の接続（所有者の接続ではない）で `reception.encounter_state` の `tenant_id`・`encounter_id` を書き換える UPDATE がトリガーで拒まれ、行が変わらない。同じ接続で `status`・`last_sequence`・`updated_at` の UPDATE（遷移の行を足した後）は通る。`zero_app` の接続で `ALTER TABLE … DISABLE TRIGGER` が拒まれる。トリガーが有効（`pg_trigger.tgenabled = 'O'`）であることも確かめる（移行でトリガーを落とすと当たる）。UPDATE の権限は表単位で、列単位の付与がない（既存の `DatabasePrivilegeAudit` の列単位の確かめと起動時の確かめ6がそのまま通る。5節の共通の決まり）。

#245（記録）：

- REQ-303 の1〜3・5、REQ-320 の1〜3・5・6 を条件ごとに。
- 2人目の医師（試験の中で作る）が、1人目の下書きを保存・確定できない（403、拒否の記録が残る。NFR-012 の3）。看護師・医事職員・管理栄養士・管理者は、作成・保存・確定・閲覧ができない（403）。権限の設定をどう変えても医師以外は確定できない（既存の `PhysicianOnlyOperations` の試験の形）。
- 確定で受付が「診察終了」になり、受付の遷移と版の行が両方残る。受付の遷移の書き込みを失敗させると、版も残らない（同じトランザクション）。
- 同じ `requestId` の確定を同時に2つ送っても、版は1つで、両方が 200 で同じ版を返す（6.0 の「ロックの後に確かめる」）。違う `requestId` で同じ下書きを同時に確定しても、版は1つで、後の方は 409。
- `zero_app` の接続で `records.record_version` と `records.clinical_record` を UPDATE・DELETE・TRUNCATE すると拒まれる。`DatabasePrivilegeRules` の性格の一覧と起動時の確かめに2つの表が入っている。
- `zero_app` の接続（所有者の接続ではない）で `records.record_draft` の `author`・`patient_id`・`record_id`・`version_number`・`tenant_id` をそれぞれ書き換える UPDATE がトリガーで拒まれ、行が変わらない。同じ接続で4欄・`clinical_at`・`revision`・`last_drafted_at`・`finalized_version_id` の UPDATE は通る。トリガーが有効であること、UPDATE の権限が表単位で列単位の付与がないこと（5節の共通の決まり）。
- 別の患者・別の受付の `patientId`・`encounterId` を本文に入れた保存・確定が 409 で、何も書かない。
- 取消と記録の作成を同時に送っても、「記録のある取消の受付」ができない（どちらかが先に終わり、後の方が 409。HZ-105、6.4）。
- `clinicalAt` の日付が受付の診療日と違う保存は 200 で内容が残り、応答と `myDrafts` の `clinicalAtOutsideServiceDate` が true。その下書きの確定は 400 `clinical-at-outside-service-date` で、版を足さず受付の状態も変えない。日付を直して保存すると false に戻り、確定できる。
- 記録の作成を同じ `requestId` で送り直すと、1回目の記録が 200 で返り（409 `open-draft-exists` にならない）、記録は1つのまま。同じ `requestId` で別の受付に送ると 409 `request-id-reused`。違う `requestId` で同じ受付に2つ目を作ろうとすると 409 `open-draft-exists`。
- 確定した版の `finalized_from_revision` が、確定したときの下書きの `revision` と同じ。同じ `requestId` の送り直しで、`versionNumber`・`attemptNumber` が確定した下書きと違うか、`expectedRevision` が版の `finalized_from_revision` と違えば 409 `request-id-reused`。
- 全部空の確定が 400、空白だけの欄は空とみなす。DB の CHECK も、所有者の接続で全部空の行を入れて拒まれることで確かめる。
- `GET /api/encounters/{id}/records`：2人の医師が同じ受付に書いたとき、各医師の応答の `myDrafts` に自分の下書きの中身だけがあり、`otherDrafts` に相手の書き手の名前だけがある（相手の4欄の文字が応答の本文のどこにも出ない）。確定した版は両方の医師に `finalizedVersions` で返る。

#246（会計連携）：

- 模擬の相手の故障の値ごとに（7.5 の表）：`99001` は「不明」→ 照会で「受理」になり、模擬の相手に1件だけ。`99002` は「不明」→ 照会で「未送信」→ 送り直しで「受理」、模擬の相手に1件だけ。`99003` は「拒否」と符号。`99004` は「未送信（前回は届かなかった）」→ 送り直しで受理。`99005` は「拒否（他端末使用中）」→ 送り直しで受理。
- 「不明」のまま送り直すと 409。送信中に二度押しすると同じ結果。2人の医事職員が同時に送っても送信は1つ。
- 模擬の相手が受け取った値（受付ID・患者番号・診療日・診療科の符号・担当医・来院の種類・確定した記録の件数）が、その受付と患者の対応の値と一致する（別の受付・別の患者の値が混ざらない）。
- 患者の対応がないと 409 で、模擬の相手に何も届かない。既に別の患者に使われた番号の対応づけが 409。
- 確定した記録のない受付の送信が 409。
- 同じ患者・同じ日・同じ診療科の2つの受付（理由つきの2つ目）で、1つ目を送って「受理」になった後に2つ目を送ると 409 `same-day-visit-already-submitted` で、模擬の相手に何も届かず、2つ目の連携の状態は「未送信」のまま（「受理」にならない）。2つの受付を同時に送っても、送信は1つだけで、もう一方は 409。所有者の接続で、同じ鍵の来院の登録の送信を2行入れると一意の索引で拒まれる（HZ-107、PR #251 の臨床安全の必須1）。
- 1つ目の受付の送信が「不明」のまま2つ目を送っても 409 になり、1つ目の照会の `found` は1つ目の送信にだけ結び付く。
- 409 `same-day-visit-already-submitted` の本文の `encounterId` は、同じ患者の受付のときだけ入る。所有者の接続で `patient_link_current` を付け替えて（患者Aの番号を患者Bに）、患者Aの送信が残る状態を作り、患者Bの同じ日・同じ診療科の受付を送ると、409 の本文に `encounterId` も患者Aの情報も入らない（PR #251 の security の推奨1）。
- 同じ日・同じ診療科の2つの受付を同時に送ったとき、一意の索引の違反がエラーのログに出ず、後の方が 409 になる（6.0 の例外）。
- 患者の対応づけで、画面が表示していた患者番号（`confirmedPatientNumber`）がパスの患者と違うと 409 `patient-number-mismatch` で、対応が足されない（HZ-106）。
- 送信の行の患者・患者番号と対応の記録の組が食い違う行を所有者の接続で入れると、4列の外部キーで拒まれる（HZ-106）。
- 2つの医療機関で同じ患者番号を送り、模擬の相手の記憶が医療機関ごとに分かれている。部品に渡す医療機関が今の医療機関と違えば渡さない（7.4）。
- 模擬の相手が `NotDelivered` を返し続けても、記録の確定と受付一覧が動く（REQ-501 の7）。
- 結果を書くトランザクション2を失敗させると、試行が結果なしで残り、期限の後に「不明」になる（期限は試験で短くする）。
- ログに、レセコンの患者番号・SOAP の文・理由が出ない（ログを集めて照らす。日本語は生の文字列で確かめる。lessons の #218 の(1)）。
- 台帳の表を `zero_app` で UPDATE・DELETE すると拒まれる。
- 5.3 の連携の状態の表の各行（未送信・前回届かなかった（`not_delivered`・`not_found`）・送信中・受理・拒否の3分類・不明（結果あり・期限切れ））で、受付一覧の行の連携の列と `GET …/billing-submissions` の `state` が同じ値になる。`BillingLinkStatusView` の組み合わせの決まり（拒否のときだけ分類がある、など）を全組で確かめる。

共通：

- 分離の試験（`tenant-isolation.md` 7節）に、足したすべてのエンドポイントを足す（別の医療機関の ID で 404、本文が存在しない ID と同じ）。
- 依存の向きの試験に3つのモジュールと模擬の相手を足し、模擬の相手を参照するのが `Zero.Api` と試験だけであることを確かめる。
- 監査：操作ごとに符号・患者ID・対象が入り、患者IDが行の値から取られている（パスと違う患者の行に触れる経路がない）。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動し、`dev-clerk` で患者を登録して受付を作り、`dev-doctor` で受付一覧から開いて下書き → 確定し、`dev-clerk` で対応づけて送信する。一覧の状態が「受付済み → 診察中 → 診察終了 → 会計待ち」と「受理」になる（各チケットは自分の段階まで）。
- 1366×768 と 1920×1080 で受付一覧と診察画面を開く（画面の節の確かめ）。
- `scripts/dev-app.sh psql` で、確定した版の行への UPDATE が実行用の利用者で拒まれることを見る。
- 患者番号 `99001` の患者で送り、「不明」→ 照会 → 「受理」を画面で通す（#246）。

## 12. チケットへの割り振りと順序

| チケット | 作るもの | 触るモジュール |
| --- | --- | --- |
| #244 | Reception（5.1・6.1・6.4・7.1）、`IPatientVisitInfo` の実装、Access の `ListActivePhysiciansAsync`・`IsActivePhysicianAsync`、Patients の `GetBannersAsync`、`--seed-dev-data` の診療科、受付一覧の画面と受付の画面 | Reception（新）、Access、Patients、Zero.Api |
| #245 | Records（5.2・6.2・6.3・7.2）、`IEncounterRecordPresence` の実装、起動時の確かめと関門の性格の一覧、診察画面 | Records（新）、Reception（呼ぶだけ）、Zero.Api、関門のファイル |
| #246 | BillingLink（5.3・6.5・6.6・7.3・7.4）、`IEncounterBillingStatusSource` の実装、模擬の相手、送信の操作の画面 | BillingLink（新）、Zero.ReceiptSystem.Mock（新）、Zero.Api |

- #244 は Patients と Access に触るので、同じモジュールに触る #88・#185 と同時に進めない（`docs/process/workflow.md`「並行作業の決まり」）。#88・#185 が Patients・Access の C# に触らないなら並行してよい（PM が確かめる）。
- `IEncounterRecordPresence` と `IEncounterBillingStatusSource` は「起動を止める」口だが、#244 の時点では Records と BillingLink がまだない。#244 は `Zero.Api` の中に、記録の有無を「ない」と答える仮の実装と、連携の状態を「未送信」と答える仮の実装を登録する。記録のモジュールがない間は記録が一つもないので、「ない」は事実どおりで、取消を誤って通すことにならない。#245 が前者を、#246 が後者を消して本物を登録する。#246 の後、仮の実装が残っていないこと（2つの口の実装がそれぞれ Records・BillingLink の型であること）を試験で確かめる。

## 13. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 診療日の時間帯：医療機関ごとに設定にするか | M2.5 は `Asia/Tokyo` の固定。複数の時間帯の医療機関は想定にない（国内の診療所）。設定にするなら M3 で ADR-0014 の定義を足す |
| 2 | 診療科の一覧を直す画面・運用者の手順 | 診療科の追加、名前・並び順・使う／使わないの変更の画面を作った（#1635。`POST`・`PUT /api/admin/departments`）。レセコンの診療科コードとの対応表を画面で直す仕組みは残る（今は `POST /api/billing/department-links` だけ） |
| 3 | 下書きの破棄 | #422 で決めた（`record-corrections.md` 6.5・6.6、ADR-0037）。以下は M2.5 の時点の記述：M2.5 では作らない。誤った受付に医師が下書きを作ると、その受付は取り消せない（記録がある）。架空のデータの流れでは困らない。M3 の取消（REQ-323）と一緒に、書き手による理由つきの破棄を決める |
| 4 | 看護師が医師の記録を読むこと（REQ-302） | `record.physician.write.view` は医師だけ（今の `PermissionTable`）。**#424 で決めた**：`record.history.read.view` を足し、医師・看護師・管理栄養士に許す（医事職員・管理者は不可）。受付ごとの一覧は医師だけのまま（`docs/specs/record-history.md` 1節） |
| 5 | 患者の対応をレセコンの患者情報で確かめること | M2.5 は確かめない（`verification = not_verified`。画面で「未確認」と示す）。M4 の実接続で、部品の口に患者の照会を足し、氏名カナ・生年月日・性別を照らしてから対応づける。→ #1636 の設計で決めた：`docs/specs/orca-adapter.md` 4節（対応づけるときと、送る前に毎回照らす） |
| 6 | 自動の再送（他端末使用中、REQ-503 の2） | M2.5 は手での送り直しだけ。M3 で、回数と間隔を設定（ADR-0014）にして、背景の処理で送り直す。背景の処理の置き場所（同じプロセスの中か別か）はそのとき決める。→ #434 で決めた：同じプロセスの BillingLink の中の背景の処理、医療機関ごとに作業の単位を分け、職員の操作と同じ手順・ロックの順を通す（ADR-0038、`docs/specs/billing-automation.md`） |
| 7 | 担当医と記録の書き手が違うこと | 止めない（担当医以外の医師も診察できる）。気づく手がかりとして、`start-examination` の応答に診察を始めた医師と時刻を返す（7.1）。M3 で、一覧の「自分の担当だけ」（REQ-105 の3）と合わせて見直す |
| 8 | 部品を別のプロセスに出す時期 | ORCA の実接続（M4）の設計で決める（ADR-0002 の見直す条件、ADR-0023）。→ #1636 の設計で決めた：出さない。出す時点の条件は ADR-0070（`docs/specs/orca-adapter.md` 3.1） |
| 9 | 送った後に確定した記録（会計待ちの受付に医師が2件目の記録を確定する） | M2.5 は止めず、印も出さない。M2.5 の送信は来院の登録だけで記録の中身（診療行為・病名）を送らないので、送った後の記録がレセコンの内容と食い違うことはない。M3 で診療行為・病名を送るときに、10.6 の「送った後に変わった」の印と一緒に作る（送信の `requested_at` と `IEncounterRecordFacts` の最後の確定時刻を比べる） |
| 10 | 同じ日・同じ診療科の2つ目の来院をレセコンへどう送るか | #423（ADR-0035 決定4、`docs/specs/billing-link-m3.md` 6.3）で決めた：M3 は 409 と一意の索引のまま。M4 で「1つ目が会計確定済み」「一意の索引の鍵に受付時刻を足す」「照会を受付時刻か受付の識別子で絞る」をそろえて緩めてよい。レセコンの側で職員が直接登録した来院は、照会の内容の比べで「相違」になり、`found` と読まない。以下は M2.5 の時点の記述：M2.5 は 409 `same-day-visit-already-submitted` で止め、レセコンで直接扱う（6.5 の手順5）。M4 の実接続で、ORCA が同じ日・同じ診療科の2つ目の来院をどう受けるか（別の受付として登録できるか、1つ目にまとめるか）と、その鍵での照会の読み方を一緒に決める。レセコンの側で職員が直接登録した来院を、照会が ZERO の送信の `found` と読む場合も、そのときに扱う。M3 で診療行為・病名を送るとき（10.5）も、2つ目の受付で確定した記録の内容は、ZERO から来院の登録をしていないので送れない。M3 の診療行為・病名の送信の設計で、2つ目の受付の内容をどう扱うか（レセコンで直接入れるか、1つ目の来院に付けて送るか）を決める（PR #251 の臨床安全の推奨4）。2つ目の受付が受付一覧で普通の「未送信」と見分けられないこと（臨床安全の推奨2）は、#246 の画面で扱う（14節に一覧の表示を足すかは ux-designer が決める。API の印は `docs/specs/billing-link.md` 6.4 の `sameDayVisitSubmittedElsewhere`）。→ #1636 では緩めない（`docs/specs/orca-adapter.md` 6.5。M4-11 で会計の確定の後の見え方を確かめてから決める） |
| 11 | 誤った患者の対応を付け替えられないこと | M2.5 は付け替えの操作も、管理者の手順もない（画面B は「管理者に知らせて」と出すだけ。14.8）。模擬の相手だけの間は害がない。実接続（M4）の前、本番前に、M3 の付け替え（5.3）と、レセコンの患者情報との照らし合わせ（5）を作る（PR #251 の臨床安全の推奨8）。付け替えを作るときは、「同じ患者番号は同じ患者」という前提に立つ次の3つを一緒に見直す（PR #251 の臨床安全の推奨3、code の推奨4）：(a) 送信の一意の索引（5.3）。付け替えの前の患者の送信が残ると、正しい患者の送信が索引で止まる。(b) 6.5 の手順5の 409 と、`encounterId` を返す条件（同じ患者のときだけ。6.5）。(c) 照会の `found`（6.6）。付け替えの前の誤った送信の来院を、付け替えの後の患者の来院と読みうる |

## 14. 画面と操作の流れ

- 書く担当：画面設計担当（`ux-designer`）。確かめる担当：`architect`（7節の API・5節のデータとの整合）、`clinical-safety-reviewer`（患者・受付の取り違え、状態の見分け、確かめの重さ）
- 従う決まり：`docs/specs/ui-guidelines.md`（以下 `UI-x-y` はその番号）、`docs/specs/patients-ui.md`（患者を探す・開く、帯2、行き先の列、患者IDの7桁表示）、`docs/specs/web-shell.md`
- **API とデータの形の正本は 5〜7節**。この節は画面の側だけを決める。画面が要るのに 5〜7節で受けていないものは 14.10 に並べ、この節では 5〜7節を直さない（PR #251 にコメントで `architect` に頼む）
- 構造の側から決まっている前提（`architect` が先に書いたもの。この節はこれに従う）：
  - 診察画面は、開いた受付の `encounterId` と `patientId` をすべての書き込みに入れる。開いている患者の表示（#88）と、ロック・利用者の表示（#185）に従う。
  - 409 は `type` で出し分ける（7節）。`draft-revision-conflict` は、今の下書きを読み直して医師に選ばせる。`commit-outcome-unknown` は、同じ鍵で送り直す以外の操作（内容を直した確定）をさせない。
  - 連携の状態は5つ（5.3 の「連携の状態」の表）。「不明」と「受理」を同じ見た目にしない（REQ-502 の2）。「不明」の行には照会の操作だけを出し、送り直しを出さない。
  - 患者の対応の「未確認」を示す。
  - 待ち時間は、応答の `serverNow` と受付時刻の差で出す。

### 14.1 利用場面と画面の大きさ

1節の表の場面を、画面の側から次のように読む。

| 場面 | 誰が | 端末・状況 | 回数 | 根拠 |
| --- | --- | --- | --- | --- |
| 来院した患者の受付を作る | 医事職員（看護師も可） | 受付の据え置きPC。患者が窓口の前にいて、後ろに人が並ぶ。診察券の患者IDで探す | 1日に数十〜百件 | REQ-103。端末・回数は【推測：P-02、P-07】 |
| 誤った受付を取り消す | 医事職員 | 受付。気づいたのが患者の帰った後のこともある | まれ（1日に0〜数件） | REQ-103 の5。頻度は【推測】 |
| その日の受付と進み具合を見る | 医師・看護師・医事職員 | 各自の席。手の空いたときに一覧を開き直す | 1人が1日に数十回 | REQ-105。回数は【推測：P-01】 |
| 次の患者を呼んで診察し、SOAP を書いて確定する | 医師 | 診察室のPC。患者と話しながら打つ。共用の端末のこともある | 1日に数十件 | REQ-301・303・320。打ち方は【推測：P-04、P-05】 |
| 診察の終わった受付をレセコンへ送る。患者番号を対応づける。失敗・不明を片付ける | 医事職員 | 会計の席。レセコンの画面を隣に開いて見比べる | 送信は受付と同じ件数。対応づけは初めての患者だけ | REQ-501〜503。レセコンを隣に開くのは【推測：P-02】 |

- 画面の大きさ：1366×768 を最小、1920×1080 を主とする（P-03）。1366×768 で、帯1・帯2・左の行き先の列（`patients-ui.md` 2.3）を除いた本体（約 1160×570）に、受付一覧の列（14.3 の10列。診療科・担当医・来院は横に送って見てよい）と、診察画面の4欄を収める（14.3・14.6）。
- キーボードだけで、受付の作成・一覧から診察画面を開く・SOAP を書いて確定する・送信する、の流れを最後まで通せることを重く見る（P-04、UI-7-1）。

### 14.2 画面の一覧と移り方

| 記号 | 画面 | 種類 | 使い手（表示の補助。許可はサーバー） | 主な API |
| --- | --- | --- | --- | --- |
| 画面R1 | 受付一覧 | 業務画面（行き先の列から開く） | `appointment.manage.view`（医師・看護師・医事職員） | `GET /api/encounters` |
| 画面R2 | 受付を作る | 患者の基本情報（`patients-ui.md` 画面C）の中の入力の段 | `appointment.manage`（医師・看護師・医事職員） | `GET /api/reception/options`、`POST /api/encounters` |
| 画面R3 | 受付を取り消す | ダイアログ（画面R1 から） | `appointment.manage` | `POST /api/encounters/{id}/cancel` |
| 画面X | 診察画面（SOAP の下書き・確定） | 業務画面（受付に結び付く。患者を開いているときだけ） | `record.physician.write`（医師だけ） | `GET /api/encounters/{id}`、`POST …/start-examination`、`GET`・`POST /api/encounters/{id}/records`、`PUT /api/records/{id}/draft` |
| 画面X2 | 確定の確かめ | ダイアログ（画面X から） | 同上 | `POST /api/records/{id}/finalize` |
| 画面B | 会計連携（患者の対応・送信・照会・送り直し・台帳） | 業務画面（受付に結び付く。患者を開いているときだけ） | 見る：`billing.operate.view`（医師・看護師・医事職員）。操作：`billing.operate`（医事職員） | 7.3 の6つ |
| 画面B2 | 患者の対応の確かめ／送信の確かめ／送り直しの確かめ | ダイアログ（画面B から） | `billing.operate` | 同上 |

```
帯1・帯2（上に留める。UI-2-1）
左の列（行き先）：［受付一覧］（新しく先頭に足す）／患者を探す（F2）／新しい患者を登録する／…（patients-ui.md 2.3）

患者を探す（F2）──行を選んで Enter──▶ 患者を開く ──▶ 患者の基本情報（画面C）
                                                        └［受付する］──▶ 受付を作る（画面R2）──受付する──▶ 画面C（「受付しました」を残す）
                                                               ├ 409 同じ日・同じ診療科 ──▶ 画面R2 の中に理由の欄 ──理由を付けて受付する──▶ 画面C
                                                               └ 同一人物の疑い ──▶ 画面R2 の中で「この患者で受け付ける」か「相手の患者を開く」（患者を開く ──▶ 相手の画面C）
受付一覧（画面R1）──行を選ぶ──▶ 選んだ行の操作の帯（14.3）
   ├［診察画面を開く］（医師）──▶ 患者を開く ──▶ 診察画面（画面X）──［内容を確かめて確定する］──▶ 確定の確かめ（画面X2）──確定する──▶ 画面X（確定）
   ├［会計連携を開く］（医事職員・医師・看護師）──▶ 患者を開く ──▶ 会計連携（画面B）──▶ 確かめ（画面B2）──▶ 画面B
   └［受付を取り消す］（受付の権限）──▶ 取消のダイアログ（画面R3）──取消にする──▶ 画面R1（読み直す）
画面X・画面B ──［受付一覧に戻る］──▶ 画面R1（読み直す）
```

- **患者を開く**は、`patients-ui.md` 2.2 の口（帯2の切り替え、UI-3-6 の知らせ、保存していない入力があれば UI-3-8 の知らせ、前の患者の状態を捨てる）を、受付一覧の行から開くときもそのまま使う。経路ごとに別の作りにしない。受付一覧から開く患者は今日の受付があるので、開く理由を選ぶ段（`patients-ui.md` 2.2）は通常は出ない（`IPatientVisitInfo` が「当日の受付あり」と答える）。
- **画面X・画面B は受付に結び付く**。URL は受付ID（`uuid`）だけを持つ（例：`/encounters/<encounterId>/exam`、`/encounters/<encounterId>/billing`）。氏名などの患者情報を URL に入れない（`patients-ui.md` 2.2 と同じ理由）。再読み込み・「戻る」のときは、受付を読み直し（`GET /api/encounters/{id}`）、その受付の `patientId` で患者を開き直してから描く。読み込みの間は前の患者・前の受付の内容を出さない（UI-6-1）。
- **開いている患者と受付はタブごとに持つ**（`patients-ui.md` 2.2、P-06）。画面X・画面B は、そのタブが開いた受付の `encounterId` と、受付の `patientId` だけを要求に入れる。帯2の患者と画面X・画面B の受付の患者が違う状態を作らない：別の患者を開いたら（F2 から、帯2の「同一人物の疑い」から、など）、画面X・画面B を閉じる（UI-3-7）。
- 職種ごとの、ログインの直後の行き先は、この版では変えない（`patients-ui.md` 2.2 の「M3 で決める」のまま）。受付一覧は行き先の列の先頭に置き、1回の選択で開けるようにする。

### 14.3 画面R1：受付一覧

予約から作った受付（`appointmentId` がある）は、受付の列の時刻の横に「予約」と文字で添える（`appointments.md` 13.10。#376）。

```
+--------------------------------------------------------------------------------------------------------------+
| 受付一覧  2026/12/04（金）  受付 12件（うち取消 1件）  10:42 時点の内容  [一覧を読み直す]  [受付を作る（患者を探す）] |
| 会計連携の要対応：2件（拒否 1・不明 1）                                                                         |
+--------------------------------------------------------------------------------------------------------------+
| 受付・待ち | 患者ID  | 氏名      | カナ          | 生年月日・性別 | 会計連携                   | 診療科     | 担当医    | 来院 | 状態     |
| 09:02     | 0001234 | 架空 太郎 | ヤマダ タロウ  | 1980/01/01     | 受理                       | 内科       | 架空 一郎 | 再診 | 会計待ち |
| ―         |         |           |               | 満46歳・男     |                            |            |           |      |          |
| 09:10     | 0003456 | 架空 花子 | スズキ ハナコ  | 1975/05/05     | 要対応：不明（照会が要る） | 糖尿病内科 | 架空 二郎 | 再診 | 会計待ち |
| ―         |         |           |               | 満51歳・女     |                            |            |           |      |          |
| 09:31 予約 | 0000789 | 架空 次郎 | タナカ ジロウ  | 1990/02/02     | 未送信                     | 内科       | 架空 一郎 | 初診 | 診察終了 |
| 1時間11分 | 選択中  | 同じ読みの患者あり（印は、あるときだけ氏名の下に） | 満36歳・男 |      |            |           |      |          |
| 09:40     | 0002222 | 架空 三郎 | …             | …              | ―                          | 内科       | 架空 一郎 | 再診 | 取消     |
| ―         |         |           |               | …              |                            |            |           |      |          |
| 10:05     | 0004444 | 架空 四郎 | …             | …              | ―（診察の後）              | 内科       | 架空 一郎 | 再診 | 受付済み |
| 37分      |         |           |               | …              |                            |            |           |      |          |
+--------------------------------------------------------------------------------------------------------------+
| 選んだ行：患者ID 0000789 架空 次郎（タナカ ジロウ）09:31 内科                                                   |
|   [診察画面を開く]   [会計連携を開く]                       （間を空ける）              [受付を取り消す]        |
+--------------------------------------------------------------------------------------------------------------+
```

優先順位：見出しの行（日付・件数・いつの時点の内容か）→ 会計連携の要対応の件数 → 一覧の行（受付時刻 → 識別情報 → 診療科・担当医 → 状態・会計連携）→ 選んだ行の操作の帯。

- **列**（REQ-105 の1、UI-3-10）：受付・待ち、患者ID、氏名、カナ、生年月日・性別、会計連携、診療科、担当医、来院、状態の10列（この順。#1310 で12列から直した）。次の3つの列は2段で出す：**受付・待ち**（1段目に受付時刻と「予約」、2段目に待ち時間）、**患者ID**（選んだ行だけ、2段目に「選択中」。先頭の列は2段あるので、そこに置くと選んだ行だけ3段に伸びる。患者ID は左に留める列なので、横に送っても見える）、**生年月日・性別**（1段目に生年月日、2段目に「満74歳・女」。段の中では折り返さない）。REQ-105 の1 は「年齢」だけを挙げるが、受付一覧は患者を選んで開く一覧なので、UI-3-10 に合わせて生年月日も出す（同姓同名・同じ読みの患者を、年齢でなく生年月日で見分けるため）。生年月日と同じ読みの印は 7.1 の応答の `birthDate`・`hasSameKana`（14.10 の1）。氏名とカナは省略せず、全角12字で折り返す（`visual-design.md` VD-6-2）。会計連携の列は文字を折り返してよい。患者ID・生年月日は折り返さない（UI-8-6）。
  - **会計連携の列の置き場**（#1310）：生年月日・性別のすぐ右に置き、1366 の幅で横に送らずに読めるようにする。右の端に留める状態の列は、次の順で最初に入る形にする：(1) 今の形で、患者を見分ける列と会計連携の列を覆わない、(2) 状態の列を狭める形で同じ、(3) 今の形で、患者を見分ける列だけを覆わない、(4) 狭める形で同じ、(5) 留めない。(3)(4) で会計連携の列に掛かっているあいだは、見出しの2段目に淡い文字で「会計連携の列の一部が状態の列に隠れています（横に送ると見えます）」を出す（文が途中で切れて「受理」だけに読めることがあるため。HZ-107）。1366 の幅では (1) か (2) になる。
- **印**（UI-3-4、UI-3-10、NFR-027 の5）：「同じ読みの患者あり」「同一人物の疑い」を、印がある行だけ氏名の下に文字で出す。列にすると 1366 の幅に収まらないため、行の中の2段目にする。
- **並び**：受付時刻の早い順（待っている順）。取消の受付も同じ並びの位置に出し、状態の列に「取消」、待ち時間の段と会計連携の列は「―」、行の背景を灰系にする（ui-guidelines 4節の「取消」の形。打ち消し線は使わない）。取消を既定で隠すことは、絞り込み（REQ-105 の3）と一緒に M3 で決める（UI-4-5 は隠してよいとしているが、絞り込みのない版で隠すと、取り消した受付を探す手段がなくなるため）。
- **状態の列**：5.1 の名前（受付済み・診察中・診察終了・会計待ち・取消）をそのまま文字で出す（UI-4-1、UI-4-3）。色は付けない（状態は進み具合で、誤りではないため。UI-8-4）。
- **会計連携の列**（REQ-105 の6、REQ-502 の1・2）。5.3 の5つの状態を、次の文字で出す。受付の状態が「診察終了」より前の行は、送れないので「―（診察の後）」と出し、「未送信」と出さない（送るべき行と、まだ送れない行を見分けるため）。

| 連携の状態（5.3） | 列の文字 | 形 |
| --- | --- | --- |
| 未送信（送信がない） | 「未送信」 | 基本の見た目 |
| 未送信（前回は届かなかった。`not_delivered`・`not_found`） | 「要対応：未送信（前回は届かなかった）」 | 注意の枠 |
| 送信中 | 「送信中」 | 基本の見た目 |
| 受理 | 「受理」 | 基本の見た目（緑などの「成功」の色を付けない。「不明」と並べたときに、色でなく文字で読ませるため） |
| 拒否 | 「要対応：拒否（業務のエラー／認証の失敗／他端末使用中）」 | 注意の枠 |
| 不明 | 「要対応：不明（照会が要る）」 | 注意の枠 |

- 「要対応：」の文字と注意の枠（UI-6-9 の「注意」。赤は使わない。UI-8-4）を、拒否・不明・前回届かなかった未送信に共通で付ける。会計の席で、片付けるべき行を文字と形の両方で拾えるようにする。「不明」を「受理」と同じ見た目にしない（REQ-502 の2）。拒否の理由の分類と前回届かなかった印は、7.1 の応答の連携の状態（4.2 の `BillingLinkStatusView` の `rejectionCategory`・`previousAttemptNotDelivered`）から出す（14.10 の2）。
- **見出しの行の「会計連携の要対応：N件（内訳）」**：要対応の行の件数。内訳の言葉と数える順は `billing-link-m3-ui.md` 6.3。0件でも「会計連携の要対応：0件」と出す（読めなかったときと見分けるため。UI-6-10）。絞り込み（REQ-502 の4）は M3 なので、件数で気づかせ、行は列の文字で探す。
- **待ち時間**：一覧を読んだときの `serverNow` と受付時刻の差を、「37分」「1時間40分」の形で出す（端末の時計を使わない）。読んだ後に画面の中で時計を進めない。状態の列は読み直すまで古いままなので、待ち時間だけが進むと、一覧全体が今の内容だと読み違えるため。代わりに見出しに「10:42 時点の内容」と、読んだ時刻（`serverNow`）を出す。待ち時間で行に色を付けたり「長い」と印を付けたりしない（ZERO が閾値を決めて判断を促す表示にしないため。ui-guidelines 0.2）。取消の行と「会計待ち」の行の待ち時間は「―」にする（待っていないため）【推測】。
- **読み直し**：自動の反映（REQ-105 の5）は #244 に入れない。読み直すのは、［一覧を読み直す］を押したとき、画面R1 を開いたとき、画面X・画面B から［受付一覧に戻る］で戻ったとき、画面R3 で取り消した後。ブラウザの再読み込み（F5）が押されても、画面R1 を開いたときと同じく読み直すだけにする（失うと困る入力があるときに出る確かめは `web-shell.md` 2.2。再読み込みの後は、どの受付を開いていたかを画面に残さないので、行は選ばれていない。#1363）。
- **選んだ行の操作の帯**：行を選ぶ（↑↓、クリック）と、一覧の下に「選んだ行：患者ID・氏名・カナ・受付時刻・診療科」とその行の操作を出す。行ごとにボタンを並べない。押す前に、どの患者のどの受付かを大きな文字で読ませ、隣の行のボタンを押す誤りを防ぐため（UI-2-6、UI-3-7 と同じ考え）。画面の側から行を選ばない。選んでいない間は帯にボタンを出さない（`experience-design.md` 5.3。#1363）。

| 操作 | 出す条件（表示の補助） | 押せないとき |
| --- | --- | --- |
| ［診察画面を開く］ | `record.physician.write`（医師） | 状態が「取消」：出さない |
| ［会計連携を開く］ | `billing.operate.view` | 状態が「取消」：出さない |
| ［受付を取り消す］ | `appointment.manage` | 状態が「診察終了」「会計待ち」：押せなくし、「記録があるため取り消せません」と出す（6.1）。状態が「受付済み」「診察中」でも、下書きがあればサーバーが 409 `encounter-has-records` を返す（画面R3 で受ける）。「取消」：出さない |

- ［受付を取り消す］は、ほかの2つと間を空けて右に置き、形を変える（UI-2-6）。
- 行の上の Enter で働く既定の操作：医師は［診察画面を開く］、それ以外の職種は［会計連携を開く］（医事職員の主な仕事）。「取消」の行など既定の操作がないときは、Enter で何もしない。
- **［受付を作る（患者を探す）］**：画面A（患者を探す）を開く（F2 と同じ）。受付は患者を開いてから作る（14.4）。
- 一覧は今日の分だけ（7.1。M2.5 は `serviceDate` に今日だけを受け付ける）。日付を変える操作は置かない。

### 14.4 画面R2：受付を作る（患者の基本情報の中の段）

予約から受け付ける形（結び付ける予約の表示、予約の値を初めの値にする例外、印のある患者の生年月日の照らし、本日の予約がある患者でどの予約で受け付けるかを選ぶ、予約の 409 の出し分け）は `appointments.md` 13.6 にある（#376）。その形のときは実行のボタンを［受け付ける］（来院せずの予約では［来院せずを戻して受け付ける］）とし、予約に関わらない受付は［受付する］のまま。

患者を開いた後の画面C（`patients-ui.md` 4.5）の見出しの行に［受付する］を置き（`appointment.manage`）、押すと画面Cの上部に次の段を出す。患者を開かずに受付を作る経路は置かない（受付の対象の患者を帯2と同じ患者に限るため。UI-3-7）。取消でない今日の受付がある患者では、このボタンの名前は［受付をもう1つ作る］になり、段の中に今日の受付の知らせを出す。今日の受付を確かめ終わるまでと、知らせが出た直後の1秒は、実行のボタンも Enter も受けない（#1302。`patient-today-encounters.md` 9.4・9.5）。

取消でない今日の受付がある患者では、画面C のボタンの名前は［受付をもう1つ作る］になり、段の中（送信のボタンのすぐ上）に今日の受付を知らせる。読み終わるまで（最長10秒）は送れない（#1302。`patient-today-encounters.md` 7.3・9.4・9.5）。

```
+--------------------------------------------------------------------------+
| 受付を作る  対象：患者ID 0001234  架空 太郎（ヤマダ タロウ）1980/01/01（満46歳） |
| ［同一人物の疑い：患者ID 0005678］ この患者で受け付けますか（印があるときだけ）    |
| 診療科*    ( ) 内科   ( ) 糖尿病内科                                          |
| 担当医*    [選んでください        ▼]                                       |
| 来院の種類* ( ) 初診  ( ) 再診                                               |
|                                     [やめる]   （間を空ける）  [受付する]    |
+--------------------------------------------------------------------------+
```

- **欄**（REQ-103 の3。保険は M3）：診療科（`GET /api/reception/options` の有効な診療科を表示の順で。ラジオ）、担当医（同じ応答の医師の候補。選択の欄。同じ氏名の医師が2人以上いるときだけ利用者ID を添える。`staff-administration.md` 21.8）、来院の種類（初診・再診。ラジオ）。受付時刻は入れさせない（サーバーの時刻。5.1）。
- **既定の値を入れない**：3つとも、最初はどれも選んでいない。診療科が1つだけの医療機関でも自動で選ばない【推測】。来院の種類はレセコンの算定に効き（ZERO は判断しない。5.1）、担当医は記録と送信に載るので、前の患者の値や既定の値のまま、見ずに送られることを防ぐ。手数は3つの選択の分だけ増える（14.11）。観察で手数が重いと分かれば、「この患者の前回の受付の値を初めから入れる」を `architect` と決める（前回の値を返す API が要る。14.13 の U1）。
- 見出しに対象の患者（患者ID・氏名・カナ・生年月日）を出し（UI-3-7）、［受付する］の近くからも読めるようにする。
- **確かめの重さ**：受付の作成は「軽い」とし、確かめのダイアログを出さない。受付は1日に何十回も作り（P-07）、記録のない間は取り消せ（6.4）、対象の患者は段の見出しと帯2に出ているため。誤りに気づく手がかりは、送った後の「受付しました」の残る知らせ（下）に患者ID・氏名・診療科・担当医を書くことで補う。
- **同一人物の疑いの印がある患者**（REQ-103 の7）：帯2の印（`patients-ui.md` 3節）と同じ情報で、段を開いた時点から次の選択を出し、選ぶまで［受付する］を押せなくする（UI-5-7 と同じく、押せない理由を文字で出す）。409 `identity-link-acknowledgement-required` を待たずに選ばせ、往復を1回減らす。
  - 「( ) この患者（患者ID 0001234）で受け付ける」→ 本文の `identityLinkAcknowledged` を true にして送る。
  - 「［相手の患者（患者ID 0005678）を開く］」→ 患者を開く（14.2）。入力した診療科などは相手の患者に引き継がない（UI-3-8、REQ-204 の3。患者に結び付く入力は引き継がない、を例外なく守る）。
  - 帯2の印を読んだ後にサーバーで印が付いたとき（別の職員が付けた）は、409 `identity-link-acknowledgement-required` を受け、同じ選択を段の中に出す。応答の相手の患者IDで出す。
- **409 `same-day-encounter-exists`**（REQ-103 の4）：段の中、［受付する］の上に、次の知らせと理由の欄を出す。入力は消さない。
  ```
  | 注意：この患者には、本日すでに同じ診療科（内科）の受付があります（09:12 受付）。           |
  |   二つ目の受付を作るときは、理由を入れてください（200文字まで）  [________________]      |
  |                                [やめる]  （間を空ける）  [理由を付けて受付する]        |
  ```
  - 理由が空の間は［理由を付けて受付する］を押せない（UI-5-7）。最初のフォーカスは理由の欄。理由を付けた送信は新しい `requestId` で送る（中身が変わるため。7.1 の `request-id-reused` を避ける）。
  - ［やめる］で段を閉じる。既にある受付を見るには受付一覧を開く。
- **送信の後**：201 で、段を閉じ、画面Cの上に「受付しました：患者ID 0001234 架空 太郎　内科　担当 架空 一郎　再診　10:42」を残す（UI-4-7。数秒で消さない）。次の患者を開く（F2）まで残す。フォーカスはこの知らせ。
- **二度押し**：［受付する］は送信の間押せなくし（UI-5-6）、`requestId` は段を開くたびに作る。結果が分からない失敗（応答が届かない、503 `commit-outcome-unknown`）では、入力を変えられないまま「受付できたかどうか確かめられませんでした。［受付されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には受け付けません）」と出し、同じ `requestId`・同じ内容で送り直す（`patients-ui.md` 6節と同じ形。7.1 の「同じ `requestId` の送り直しで中身が同じなら 200」）。
- **Enter**：段の中の欄で Enter を押すと［受付する］が働く（軽い操作。UI-7-5）。選んでいない欄があれば送らずに、最初の空いた欄にフォーカスを移して「診療科を選んでください」のように欄の近くに出す（UI-6-4、UI-6-5）。

### 14.5 画面R3：受付を取り消す（ダイアログ）

予約から作った受付の取消では、取り消す前に「予約は予約済みに戻ります」を出し、取り消した後の知らせに予約が戻ったか（戻らなかったときは「要確認」）を足す（`appointments.md` 13.10。HZ-206。#376）。

```
+--------------------------------------------------------------------+
| 受付を取り消す                                                        |
| 患者ID 0002222  架空 三郎（タナカ サブロウ）1985/03/03（満41歳）  男      |
| 本日 09:40 受付　内科　担当 架空 一郎　再診　状態：受付済み               |
| 取り消す理由*（200文字まで）  [__________________________]            |
|  理由を入れると［取消にする］を押せます                                   |
| 取り消した受付は元に戻せません。受付一覧には「取消」として残ります。         |
|                            [やめる]   （間を空ける）   [取消にする]     |
+--------------------------------------------------------------------+
```

- 重い操作（ui-guidelines 5節の「取消」）。対象の患者（患者ID・氏名・カナ・生年月日・性別）と受付の中身を出す（UI-5-1）。値は一覧の行の値から出す（このダイアログのために患者を開かない。一覧で患者を開かずに識別情報を出してよいことは 7.1 と `patients.md` 5節で決まっている）。
- 理由が空の間は［取消にする］を押せず、押せない理由を欄の近くに出す（UI-5-7）。最初のフォーカスは理由の欄。理由の欄の Enter では送らない（UI-5-4。Enter 1回で実行されない）。Esc で閉じ、一覧の同じ行にフォーカスを戻す（UI-7-6）。
- 本文の `patientId` は一覧の行の値。
- 409 `encounter-has-records`：「この受付には記録（下書きを含む）があるため、取り消せません。記録を書いた医師に知らせてください」と出す（M2.5 では下書きを捨てる操作がない。13節の3）。ダイアログには［閉じる］だけを出す。
- 既に取り消された受付への取消（6.1：同じ職員・同じ理由の二度押しは変えずに成功、それ以外は 409）：成功のときは「受付を取り消しました」（自分の二度押しなので、ふだんの完了と同じ）、409 のときは「この受付は既に取り消されています」と出して一覧を読み直す。
- 取り消した後：一覧を読み直し、その行（「取消」）にフォーカスを戻し、見出しの下に「受付を取り消しました：患者ID・氏名・受付時刻」を残す。

### 14.6 画面X：診察画面

```
+-------------------------------------------------------------------------------------------------------+
| 診察  対象：患者ID 0001234  架空 太郎    本日 09:02 受付　内科　担当 架空 一郎　再診　受付の状態：診察中     |
| 記録：下書き（最後に保存 10:31）　診療の日時：2026/12/04 09:02 [直す]                [受付一覧に戻る]       |
+-------------------------------------------------------------------------------------------------------+
| S（患者の訴え）                                  | O（診察・検査で分かったこと）                        |
| [                                              ] | [                                                 ] |
| [                                              ] | [                                                 ] |
| A（評価）                                        | P（計画）                                           |
| [                                              ] | [                                                 ] |
+-------------------------------------------------------------------------------------------------------+
| [下書きを保存する]  保存しました（10:31）                  （間を空ける）       [内容を確かめて確定する]   |  ← 本体の下に留める
+-------------------------------------------------------------------------------------------------------+
```

優先順位：対象の患者と受付（見出し）→ 記録の状態と保存の状態 → 4欄 → 確定の操作。

- **見出し**（UI-3-7）：対象の患者の患者ID・氏名と、受付（日付・受付時刻・診療科・担当医・来院の種類・受付の状態）。帯2と同じ患者であることを、帯2と見出しの両方で読めるようにする。担当医の表示名は `GET /api/encounters/{id}` の応答の担当医の表示名（14.10 の3）。
- **診察を始める**（REQ-301 の2）：受付の状態が「受付済み」の受付を開いたら、4欄の上に次を出し、フォーカスを［診察を始める］に置く。4欄は、押すまで入力できない（読むだけ）。
  ```
  | まだ診察を始めていません（受付済み）。［診察を始める］を押すと記録を書けます。 [診察を始める] |
  ```
  - （ ）の中は、今の受付の状態の名前（「予診済み」など）。
  - 開いただけで「診察中」にしない。比べた案：開いたら自動で「診察中」にする（1手少ない）。受付一覧の行を選び間違えて開いた（隣の行）だけで、ほかの患者の受付が「診察中」になり、M2.5 には手で戻す操作がない（10.1）。受付一覧を見る看護師・医事職員が、その患者が診察室に入ったと読み違える。1手（Enter）の増加で防げるので、押させる。
  - 押した後：4欄を書けるようにし、S にフォーカスを移す。既に「診察中」以降の受付は、この段を出さない（`start-examination` は既に先にいれば変えずに 200。6.1）。
  - 押した結果が 409 `encounter-cancelled`：「この受付は取り消されています。受付一覧を読み直してください」と出し、4欄を出さない。
- **4欄**（REQ-303 の1）：S・O・A・P を、2列2段（S｜O／A｜P）に並べる。縦に4つ並べると、1366×768 の本体の高さ（約 570px）で各欄が3行ほどしか見えないため。各欄は入力に合わせて高さが伸び、本体がスクロールする。欄の名前は「S（患者の訴え）」のように記号と言葉の両方で出す（記号だけでは、慣れない職員に意味が伝わらないため。9節）。
  - Tab の順は S → O → A → P（左から右、上から下。UI-7-2）。欄の中の Tab は字下げを入れずに次の欄へ移る。欄の中の Enter は改行（書式の送信にしない。UI-7-5 の「主な操作」は欄の外のボタンに限る）。日本語の変換の Enter で何も送らない（UI-7-8）。
  - 字数の上限（各 20,000 文字。5.2）は、上限の9割を超えたら欄の下に「あと N 文字」と出す。上限を超えて入れられないようにする。
- **診療の日時**（REQ-303 の3）：見出しの2行目に出し、［直す］で日付と時刻の欄に変わる。既定は受付時刻（6.3）。今より後の日時は、送る前に欄の近くで止める（「今より後の日時は入れられません」。サーバーも 400。7.2）。記録を書いた日時（最後に保存した時刻）は「最後に保存 10:31」として別に出す。
  - 診療の日時の日付が受付の日と違うとき（保存の応答・`myDrafts` の `clinicalAtOutsideServiceDate` が true。7.2）：保存は止めず、診療の日時の欄のすぐ近くに注意の枠で「要対応：診療の日時（2026/11/04）が受付の日（2026/12/04）と違います。このままでは確定できません。日付を確かめてください」と出し、［直す］にフォーカスを移せるようにする。自動の保存は続ける（入力を失わないため。6.3）。直して保存し、false に戻ったら注意を消す。
- **記録の状態**（ui-guidelines 4節）：見出しに「記録：下書き」「記録：確定（確定：架空 一郎 2026/12/04 10:40）」を文字で出す。下書きの間は4欄を破線の枠・黄系の淡い背景にし、確定の後は実線の枠・基本の背景にして、欄を読むだけにする（UI-4-1、UI-4-2）。この受付に自分の記録がまだないときは「記録：まだありません（書き始めると下書きを保存します）」。
- **下書きの保存**（REQ-303 の2・5、UI-4-7、UI-6-3）：
  - **自動の保存**：最後の入力から3秒たったとき、欄を離れたとき、画面を離れるとき（患者を開く・受付一覧に戻る・行き先を選ぶ。UI-3-8 の知らせより先に保存を試みる）に、下書きを保存する。比べた案：［下書きを保存する］だけ。患者と話しながら打つ医師は保存を忘れやすく、自動ロック（10分）・共用の端末での「別の利用者でログインする」で入力を失う（UI-6-3、NFR-012 の4）。
  - ［下書きを保存する］も置く（自動の保存を待たずに今すぐ保存したいとき）。近道のキーは付けない（Ctrl+S はブラウザの「ページを保存」と重なる。UI-7-7）。
  - 保存の状態を、ボタンの横に文字で残す：「保存していない変更があります」「保存しています…」「保存しました（10:31）」「保存できませんでした（上の知らせを見てください）」「保存できたか不明（上の知らせを見てください）」。数秒で消える知らせにしない（UI-4-7）。
  - 保存できなかった理由は、記録の面の知らせに出す。429（要求が多すぎる）は「保存できませんでした。入力は残っています。少し待ってから、もう一度［下書きを保存する］を押してください。」（#1508）。
  - **保存の結果が分からない失敗**（応答が届かない、5xx、読めない 200。#1508・#1521）：サーバーでは保存が終わっていることがあるので言い切らない。知らせは「保存できたか確かめられませんでした。入力は残っています。もう一度［下書きを保存する］を押してください。」（応答が届かなかったときだけ「入力は残っています。」の後に「通信を確かめて、」）、帯は「保存できたか不明（上の知らせを見てください）」。分からない間は、欄が前に保存した内容と同じでも「保存していない変更がある」と扱い、［下書きを保存する］を押したら必ず送る（消したはずの文がサーバーに残りうるため）。保存できた、別の画面の保存と重なって内容を取り込んだ（14.6.1）、下書きが替わった、のどれかで終わる。
    - 前の保存が分からないまま、次の保存が断られても終わらない（前の保存は届いていたことがある）。帯は「保存できたか不明（上の知らせを見てください）」のまま、知らせは「保存できたか確かめられませんでした。入力は残っています。」の後を今度の答えに合わせる：429「少し待ってから、もう一度［下書きを保存する］を押してください。」、400 とほかの断り「入力を確かめて、もう一度［下書きを保存する］を押してください。」、403「この操作の権限がありません。必要なら管理者に頼んでください。」。帯の「保存できませんでした（上の知らせを見てください）」は、前に分からない保存がないときと、衝突など書けなくなったときだけ。知らせはどれも帯より上に出るので、「上の知らせ」と書く（#821）。
    - このまま離れる・ログアウトするときは、窓で「保存できなかった」と言わず、「確かめられないまま、入力が失われるか、下書きに残ります」と書き、右のボタンを［このまま移る］［このままログアウトする］にする（下書きに残ることがあるので、「入力を捨てて」と書かない。HZ-110）。［状態を戻す］は窓を開かず、戻していないことまで書いた1つの知らせに置き換える。文は `web/src/records/leaveExam.ts` にまとめた。保存できた後は、出したままの文から済んだことを外す（UI-4-7）。
  - 記録の面の失敗の知らせは、次の保存（手動・自動のどれでも）で画面の文がすべて保存できたら消し、「保存しました」と並べない（#1361、UI-4-7）。応答を待つ間に書いた続き（4欄・訂正の理由・診療の日時・引用）が残るうちは、送った分が保存できても消さない。破棄や確定を断られたなど、ほかの操作の知らせは残す（知らせの置き場は1つなので、その後に保存が失敗したら、保存の失敗の知らせに替わる。「処方を作れたかどうか分かっていません。処方のタブで、作れたかを確かめてください。」だけは、保存の失敗・保存できたか分からない知らせの後ろに残し、保存できても、作れたか分かるまで消さない。#821）。済んだことを外して文が短くなるときは、面を送らない。下書きが別のものに替わったときも消す（前の下書きの失敗を、替わった後の下書きのものに見せない）。
  - 保存できて［下書きを保存する］が押せなくなるとき、フォーカスがそのボタンか消える知らせにあれば、保存の状態の文（「保存しました（10:31）」）へ移す。別の画面での保存との衝突（409）などで欄が書けなくなり、フォーカスが失われるときは、その理由の知らせへ移す。書いている欄やほかの面にあるときは動かさない（#1361、UI-7-9）。
  - 診療の日時の欄は、保存できると閉じて［直す］に戻る。欄にフォーカスがあれば［直す］へ移す（#1361、UI-7-6）。
  - 保存を断られて書けなくなったとき（別の画面での保存との衝突、書き手でない、患者・受付の不一致、受付の取消）は、帯を「保存しています…」のまま残さず「保存できませんでした（上の知らせを見てください）」にする。衝突の後に内容を取り込んだら（14.6.1）、サーバーの内容と違うところがあれば「保存しています…」（すぐ保存し直す）、同じなら（前の保存が届いていて応答だけ失われたときなど）サーバーに保存した時刻で「保存しました（10:31）」と出す（#1361）。衝突の知らせは、続けて2回起きたときも毎回、見える位置まで送り、フォーカスが失われたか確定の帯の中にあれば知らせへ移す。頼んだ操作（破棄・［状態を戻す］）をしていない知らせが一緒に出るときは、上にあるその知らせから見せる（［状態を戻す］をしていない知らせは、衝突がないときも、押すたびにそこまで送る。#1521）。
  - ［状態を戻す］の前の保存に失敗して窓を開かないときは、フォーカスを［状態を戻す］に戻す（#1361、UI-7-9 の(4)）。
  - **最初の保存**：この受付に自分の記録がないときは、最初の保存で記録を作り（`POST /api/encounters/{id}/records`）、続けて下書きを保存する（`PUT /api/records/{id}/draft`）。画面を開いただけ・診察を始めただけでは記録を作らない（記録を作ると受付を取り消せなくなる。6.4、13節の3）。作成の `requestId` は画面を開くたびに作る。409 `open-draft-exists`（別のタブ・別の端末で、自分が同じ受付の記録を書き始めていた）なら、その記録を読み、下の `draft-revision-conflict` と同じ決め方（14.6.1）にする。
  - 保存の要求には、必ずこの画面の `patientId`・`encounterId` と、読んだ下書きの `versionNumber`・`attemptNumber`・`revision`（`expectedRevision`）を入れる（7.2。#1183）。画面が「最新の下書き」を推し量って番号を入れ直さない（record-corrections.md の RC-2）。
- **他の医師の下書きがあるとき**（REQ-302 の4、NFR-012 の3）：`GET /api/encounters/{id}/records` が「下書きあり（書き手）」を返したら、4欄の上に「この受付には、架空 二郎 医師の下書き（未確定）があります。中身は書いた医師だけが見られます。あなたが書くと、別の記録になります」と出す。自分の記録は書ける（6.3 は同じ職員の記録だけを1つに限る）。比べた案：他の医師の下書きがあれば書かせない。担当の交代で書く必要がある医師を止め、止める根拠の要求もないため採らない。代わりに、同じ受付に2人の記録ができることを書く前に知らせる。
- **確定した記録の表示**：この受付の確定した記録（全員分）を、4欄の下に確定の順に、「記録1　確定（確定：架空 一郎 2026/12/04 10:40）　診療の日時 09:02」と4欄の中身で出す（読むだけ）。自分の記録を確定した後、同じ受付にもう1件書く必要があるとき（書き忘れ）は、確定した記録の下の［この受付に新しい記録を書く］で、新しい記録の下書きを始める。M2.5 には訂正（REQ-321）がないので、確定した記録を直す操作は置かず、［この受付に新しい記録を書く］の近くに「確定した記録は直せません（訂正はまだ使えません）。書き足すことは新しい記録として残ります」と書く。新しい記録は訂正ではなく、元の記録に「訂正あり」と出さない（ui-guidelines 4節の訂正の形を使わない）。
- **409 `draft-revision-conflict`**（UI-6-7。書き手本人しか保存できないので、相手は常に「自分の別の画面」）：欄ごとに決める。この画面で触っていない欄は保存されている内容に替え、触った欄は残し、両方で変わった欄だけを並べて選ばせる。選ばなかった文も残す。決め方・見せ方・文言は 14.6.1（#1598 で、どちらかを丸ごと選ぶ形から直した）。読み直した下書きの版・試みが、この画面で書いていたものと違うときは、14.6.1 を使わず、次の「書いていた下書きが別の画面で終わっていたとき」と同じ扱いにする（別の下書きに、この画面の入力を混ぜない）。
- **書いていた下書きが別の画面で終わっていたとき**（409 `draft-already-finalized`・`draft-discarded`・`draft-not-found`。#1183、HZ-104）：書いていた下書きが確定・破棄された（見つからない）ことを知らせ、読み直した記録に切り替える。別の下書きが始まっていれば、続けて「今は訂正の下書き（第N版）を開いています。内容を確かめてください。」（初版なら「今は別の下書きを開いています。」。見ていた下書きと同じ版の訂正が作り直されていたら「今は別の訂正の下書き（第N版）を開いています。」。#1201）と書く。
  - 保存していなかった入力（この画面で変えた欄、足した引用、訂正の理由、診療の日時）は、別の下書きの欄に入れず、記録の面の知らせの下に「保存できなかった入力（下書きに書いたもの）です。どの下書きにも入っていません。要る文は写してください。」として読むだけで残す。変えていない欄は、確定・破棄された下書きに入っているので出さない。長いときはその区画の中だけがスクロールする。破棄された下書きに書いたものは「破棄された訂正の下書き（第2版）に書いたもの」と書き、同じ版の新しい下書きと見分ける。2件以上あるときは、新しく残したものを上に置く。
  - 下書きが替わったら、フォーカスがどこにあっても、記録の面を理由の知らせまで送る（残す入力がないときも同じ。下のほうの訂正の理由の欄を見ていると、知らせが面の外に隠れるため）。1366×768 で知らせと残した入力の両方が見える高さにする。
  - 入力を残したとき、記録の欄を書いている途中か、下の帯のボタン（［下書きを保存する］・［内容を確かめて確定する］など）を押したところなら、残した入力へフォーカスを移し、前の欄の選択も消す（続けて打った文が別の下書きに入らないように。押したボタンが押せなくなってフォーカスが失われないように）。ほかの面・窓・見出しの行のボタンにいるときは、フォーカスを動かさない。残す入力がないときは、書いていた欄や押したボタンが消えてフォーカスが失われた場合だけ、理由の知らせへ移す（#1138）。
  - ［訂正する］が断られた後の読み直しが遅れて届き、待つ間に書き始めた新しい記録の文がまだ保存できていないときも、同じように残してから替える（#1138）。待つ間に保存が始まった・先に終わったときは、読んだ結果が古いので読み直し、保存できた文を欄に残す（#1201）。
  - ［内容を確かめて確定する］を押して保存を待つ間に下書きが替わったら、確定の窓を開かない。2度押しの2回目の押下では、1回目の応答が返る前でも返った後でも窓を開かず、理由の知らせも消さない。押し始めてから離すまでの間に替わったとき（書いていた欄から直接押すと、押し始めたところで欄の自動の保存が走る）も同じ。［下書きを破棄する］も同じ決まりにする（#1201。破棄の窓に書くことは `record-corrections.md` 16.6）。
  - 知らせが出た後に、改めて（2度押しとしてでなく、またはキーボードで）押したときは、今開いている下書きの確定の窓を開く。残した入力がある間は、窓の内容の区画の、処方・検査の指示・依頼の3行の次に注意として（14.7。#821）「保存できなかった入力（訂正の下書き（第2版）に書いたもの）が残っています。写した文のほかは、この内容に入っていません。」と出す（残した入力は窓の後ろに隠れるため）。
  - 消すのは［保存できなかった入力を消す］と確かめの窓だけ。窓には、どの下書きのどの項目を消すかと、消す文の全部を出す（記録の面では中身の一部しか見えないことがあるため）。消した後のフォーカスは、残りの入力があればそこ、なければ S の欄（欄が出ていなければ確定した記録の見出し）へ移す。残っている間に患者を切り替える・受付一覧に戻るときは、離れる前の知らせ（UI-3-8）に「保存できなかった入力が、記録の面に残っています。」を出す。
- **409 `record-context-mismatch`**（REQ-301 の1、NFR-027 の3）：「この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください」と出し、4欄を読むだけにして入力を残す（写し取って使えるように、選択とコピーはできるようにする）。自動の保存を止める。画面の側で患者を推し量って保存し直す操作は置かない（7節：409 の本文は、行が属する患者を返さない）。
- **403 `not-draft-author`**：「この下書きは別の利用者のものなので、保存・確定できません」と出し、4欄を読むだけにする。それ以外の 403 は UI-6-6 のとおりセッションを問い直す（ロック中ならロック画面へ）。ロックでなければ、断られたことを記録の面に出す（確定の 403 は 14.7）。
- **自動ロック・ロック**：画面が作り直される前に入力を下書きとして保存する（UI-6-3）。自動の保存（入力が止まって3秒）があるので、失いうるのは最後の数秒の入力だけ。ロックの直前に保存できなかったとき（通信の失敗）は、ロックを解いた後に失ったことを知らせる手段がこの版ではない（14.13 の U4）。別の画面の保存と重なって欄を選んでいる間と、選ばなかった文が残っている間は、失うのが数秒分では済まないので、解いた後に知らせる（14.6.1 の5）。

#### 14.6.1 下書きの保存が、別の画面の保存と重なったとき（#1598）

409 `draft-revision-conflict`（保存・確定・破棄）と、最初の保存の 409 `open-draft-exists`（初版の下書き）で行う。書き手本人しか保存できないので、相手はいつも「自分の別の画面」。使う場面は、診察室と処置室のように2つの端末で、同じ受付の記録の続きを書く医師【推測：REQ-326 と同じ場面で、部屋を移る診療では起こる】。

**直す理由**：今までは、2つの内容を並べて［この画面の入力で保存する］か［保存されている内容に切り替える］のどちらかを丸ごと選ばせていた。前者を選ぶと、この画面で触っていない欄まで古い文に戻り、別の画面で書いた文がサーバーの下書きからも消えた（通し点検 #1597 の A-1）。UI-6-7（触っていない欄は最新に替え、触った欄に保存されている内容を添える）に合わせ、**欄ごと**に決める。この2つのボタンと、切り替えの確かめの窓はなくす。

**API は変えない**。読み直し（`GET /api/encounters/{id}/records` の `myDrafts`）と保存（`PUT /api/records/{id}/draft`。全部の欄と、読み直した `revision`）で足りる。

**ここでは防がないもの**：「記録を作る」の送り直しは 409 にならず、別の端末で書いた文を知らせなしに上書きしうる（HZ-110）。#1575 で直す。CF-V1 が通っても、この道の根拠にはならない。

**1. 欄ごとの決め方**。対象は S・O・A・P、診療の日時、訂正の理由（訂正の下書きだけ）。次の3つを比べる。

- 元：この画面が最後に読んだ、または保存できた内容（`open-draft-exists` では、4欄は空、日時は受付時刻）
- 保存：読み直した、保存されている内容
- 画面：この画面の欄の**今の**値（保存を送った時点の値でなく、読み直しが届いた時点の値。待つ間に書いた文を落とさない。日本語の変換の途中なら、変換が終わるのを待ってから比べる）

| 場合 | 決め方 | 見せ方 |
| --- | --- | --- |
| a. 保存と画面が同じ | そのまま | 出さない |
| b. 画面が元と同じ（触っていない） | 保存されている内容に替える | 知らせに欄の名前、欄の見出しに「別の画面の内容（10:35）」 |
| c. 保存が元と同じ（別の画面では変わっていない） | 画面の入力を残す | 知らせに「この画面で書いた P（計画）は残っています」 |
| d. 3つとも違う（両方で変わった） | 職員が欄ごとに選ぶ | 下の3 |

- 触ったかどうかは値で決める。打ってから元に戻した欄は、触っていないと数える（UI-6-7 の前例、`patients-ui.md` 4.6節と同じ）。テンプレートで入れた文は、触った欄になる。文を消した欄も同じ（空にしたのは職員の入力）。
- **改行・空行・行の前後の空白だけが違う欄**：d に当たっても選ばせない。下の3の区切りで文に分け、前後の空白と空の文を除いた並びが左右で同じなら、画面の入力を残す（c と同じ）。違う所を示せないまま選ばせないため。文の途中の空白の違いは、違う文と数える（数字の間の空白は読みが変わる）。
- **結果の分からない保存があるとき**（前の保存が届いていたかもしれない。#1521）：その保存で送った値も覚えておく。(1) 保存されている値が、送った値のどれかと同じなら、別の画面では変わっていないと数え、画面の値を残す（c）。自分が送った文を「別の画面の文」と見せて選ばせない。(2) 送った値が元と違う欄は、今の値が元と同じでも、触った欄と数える（消したはずの文を、b で戻さない）。
- 引用した値は、欄の文と別に、1件ずつ決めて選ばせない：保存されている引用に、この画面でまだ保存していない分の「足す」「外す」だけを当てる。別の画面で足した引用は残し、外した引用は戻さない。同じ出所を両方で足したら1件にする。この画面で外した引用が、別の画面で今の値に引用し直されていたら、新しい引用は残す（残った引用は O の欄に見えていて1手で外せる。黙って消すと気づけない）。このときは、知らせに「この画面で外した 体重 58.4 kg は、別の画面で引用し直されているので、残っています。」と書く（「足した」とだけ書くと、自分が外したものが戻ったと分からない）。ほかの違いがあれば知らせに「O の引用（足した 脈拍 72 回/分、外した 体重 58.4 kg）」と書く。サーバーに断られた引用の扱いは `record-quotations.md` 14.5 のまま。
- 読み直した下書きの版・試みが、書いていたものと違うときは、この決め方を使わない（14.6 の「書いていた下書きが別の画面で終わっていたとき」。別の下書きへ入力を混ぜない）。読み直しに失敗したときも、何も替えず、今の「開けなかった」知らせのまま入力を残す。
- **最初の保存の 409 `open-draft-exists` で、開いていた下書きが「取消した記録の書き直し」のとき**（`myDrafts` の `rewriteOf` が `null` でない）も、この決め方を使わない。版は1で初版と同じに見えるが、この画面で書き始めた新しい記録とは別の記録なので、混ぜない。この画面の入力は「保存できなかった入力」に残し（14.6）、知らせは「この受付には、別の画面で始めた、取消した記録の書き直しの下書きがあります。その下書きを開きました。この画面の入力は、入れていません。」とする。

**2. 両方で変わった欄がないとき（a〜c だけ）**：選ばせずに取り込み、続けて書ける。見本 `cf-merged.html`。

- 知らせ（注意）：「別の画面であなたが 10:35 に保存した内容を取り込みました：A（評価）。この画面で書いた P（計画）は残っています。」替えた欄がなければ前の文を、残した入力がなければ後の文を省く。替えた欄も引用の違いもなければ、知らせを出さない。時刻はサーバーの `lastDraftedAt`。
- 取り込んだ後、この画面の入力が残っていれば、読み直した `revision` ですぐ1回だけ保存し直す。それがまた重なったら、読み直して同じ決め方を当てるところまで行い、次の保存は職員の入力か［下書きを保存する］を待つ（自動の送り直しを繰り返さない）。
- フォーカスと打っている欄は動かさない。知らせは記録の面の知らせの場所に置き、知らせの分だけ打っている欄が画面の外へ出るなら、見える所まで送る。
- 知らせと欄の印は、自動の保存では消さない（読む前に消える）。知らせが出た**後に**、職員が改めて［下書きを保存する］を押して保存できたとき、確定の窓を開いたとき、下書きが替わったときに消す。重なりが分かるきっかけになった押しと、それに続く1回の保存し直しでは消さない。欄の印は、その欄を書き始めたときにも消す。
- **テンプレートの［入れる前に戻す］**：取り込みで4欄のどれかが替わったとき、または下の3の選ぶ表示に入ったときに、戻すための控えと「＋N行」を捨て、ボタンを消す（`record-templates.md` 14.5、`nutrition-records.md` 15.5）。控えは4欄の全部を持つので、残すと、別の画面の文が入れる前の古い文に戻り、次の保存でサーバーからも消える。読み直した `revision` で送るので、409 でも止まらない。フォーカスが消えるボタンにあったときは［テンプレート］へ移す（選ぶ表示に入ったときは知らせへ）。
- **離れる前の保存・ログアウトの前の保存で重なったとき**：取り込んで、上の1回の保存し直しまで行い、保存できたら離れる。保存できなければ今の「離れる前の確かめ」を出す。選ぶ欄があれば離れず、今の「保存できなかった入力」の確かめを出す。**ロックには当てない**（下の5）。
- **［内容を確かめて確定する］で分かったとき**（押した後の保存でも、窓の［確定する］の答えでも）：確定へ進まない。窓を閉じ、知らせの頭に「まだ確定へ進んでいません。」、終わりに「内容を確かめて、もう一度［内容を確かめて確定する］を押してください。」を足す。取り込んだ内容を見ないまま確定させない（UI-5-2）。
- **［下書きを破棄する］で分かったとき**：破棄しない。知らせの頭に「何も破棄していません。」、終わりに「内容を確かめて、もう一度［下書きを破棄する］を押してください。」を足す（`record-corrections.md` 16.6）。
- **［状態を戻す］の前の保存で分かったとき**：状態は戻さず、今の「戻していない」知らせの後に、上の知らせを続ける。
- 確定・破棄で、替えた欄も引用の違いもないとき（同じ内容で保存されていた）も、知らせは出す：「まだ確定へ進んでいません。この下書きは、あなたが 10:35 に保存しています。内容を確かめて、もう一度［内容を確かめて確定する］を押してください。」（破棄も同じ形）。

**3. 両方で変わった欄があるとき（d）**：4欄の代わりに、d の欄だけを並べて選ばせる。見本 `cf-choose.html`（選ぶ前）、`cf-chosen.html`（選んだところ）、`cf-states.html`。

```
| 下書き                        選んでいない欄：A（評価）  [選んだ内容で書き続ける] |  ← 見出しの行（動かない）
| 注意 この下書きは、別の画面であなたが 10:35 に保存しています。…               |
| A（評価）[両方で変わった]                                                     |  ← 欄の見出し（文を送る間も上に留まる）
|  別の画面の文（10:35）   [この文にする] | この画面の文            [この文にする] |
|  （同じ文 1つを略しています）           | （同じ文 1つを略しています）            |
|  ▌間食の増加で食後の血糖が上がっている。 | ▌血糖の上昇は感冒の影響も考える。       |
```

- 知らせ（注意）：「この下書きは、別の画面であなたが 10:35 に保存しています。この画面の入力は、まだ保存されていません。両方で変わった欄は、残す文を選んでください。選ばなかった文は、この画面に残ります（画面をロックすると消えます）。」b の欄があれば「S（患者の訴え）は、別の画面の内容を取り込みます。」を足す。結果の分からない保存があるときは、頭の文を「この下書きは、あなたが 10:35 に保存しています（結果を確かめられなかった、この画面の保存かもしれません）。」にする（#1521）。確定・破棄で分かったときは「まだ確定へ進んでいません。」「何も破棄していません。」を頭に足す。
- **訂正の下書き**で、この画面か別の画面の訂正の理由が残るとき（選ぶ欄がなく、取り込んだだけのときの知らせを含む）は、「訂正の理由が、直したところの全部に合っているか、確かめてください。」を足す。今までは内容と理由が組で選ばれたが、欄ごとに決めると、片方の直しだけを説明する理由で、両方の直しが確定されうる。
- 出すのは d の欄だけ。順は S・O・A・P、診療の日時、訂正の理由。欄の見出しに「両方で変わった」の札（文字。UI-4-1）。見出しは「別の画面の文（10:35）」「この画面の文」、ボタンは両方［この文にする］（読み上げの名前には、欄とどちらの文かを入れる：「A（評価）を、別の画面の文にする」）。日時は「日時」、理由は「理由」と言い換える。結果の分からない保存があるときは、「別の画面の文」を「保存されている文」とする。
- **違う所**：文を「。」か改行で区切り、前と後ろで同じ文を除いた残りを「違う文」とする。違う文は太字と左の線で示す（色だけにしない）。同じ文が続く所は「（同じ文 N つを略しています）」と畳み、［同じ文も出す］で開く。1文の中の一部だけが違っても、その文の全体を示す（数値の一部の桁だけを太字にすると読み誤る）。片方に違う文がなければ「（この画面では、ここの文を消しています）」、別の画面の側で消えていれば「（別の画面では、ここの文を消しています）」、片方で足しただけなら「（この文はありません）」。
- **まだ見ていない違いがあるまま選ばせない**（1366×660 を含む）：欄の［この文にする］は、その欄の左右の違う文が、最後の行まで一度は画面に出てから受ける。まだなら選ばず、見えていない最初の文まで送り、「まだ選んでいません。A（評価）の違うところに、まだ見ていない文があります。終わりまで見てから、もう一度押してください。」と出す。短い文は開いた時点で見えているので、手は増えない。最初から押せない形にはしない（理由が分からず手が止まる。UI-5-7）。
- 選んだほうのボタンは［選んだ文］になり、枠を太くする（`aria-pressed`）。もう一方を押せば替えられる。どちらも既定で選んでおかない。
- ［選んだ内容で書き続ける］（主の操作）は、記録の面の見出しの行に置く（文が長くても隠れない）。すべて選ぶまで押せず、左に「選んでいない欄：A（評価）」、2つか3つなら「選んでいない欄：S・A」、4つ以上なら「選んでいない欄：6つ」と出す。1つでも、名前の長い O（診察・検査で分かったこと）は「選んでいない欄：O」とする（見出しの行を1段に収める。どの欄かは、下に並ぶ欄の見出しで分かる）。
- 押すと4欄に戻り、選んだ文と b・c の結果を入れ、読み直した `revision` ですぐ保存する。フォーカスは、選んだ最初の欄（4欄になければ保存の状態の文）へ移す。続けての押しは1秒の間受けない（同じ場所に［テンプレート］が戻る。UI-5-6。`holdRepress`・`holdRepressKey`）。また重なったら、読み直した内容で1からやり直す（選んだ結果は「画面」の値として数える）。
- 選び終えるまで、自動の保存・［下書きを保存する］・［内容を確かめて確定する］・［下書きを破棄する］・［テンプレート］・［O欄に引用］・診療の日時の［直す］を止める。帯は「保存できませんでした（上の知らせを見てください）」（結果の分からない保存があれば「保存できたか不明…」）。
- 現れたときは、知らせの頭が見えるまで面を送る。フォーカスは、失われたか確定の帯の中にあるときだけ知らせへ移す（#1361 のまま）。Tab の順は、知らせ → ［選んだ内容で書き続ける］ → 各欄の左の［この文にする］ → 右の［この文にする］ → ［同じ文も出す］。画面の外のボタンにフォーカスが来たら、欄の見出しに隠れない位置まで送る。

**4. 選ばなかった文は残す**。見本 `cf-kept.html`。

- d で選ばなかったほうの内容は捨てず、「保存できなかった入力」（14.6）と同じ部品・同じ場所に、読むだけで残す。文は「選ばなかった文（別の画面で 10:35 に保存したもの）です。記録には入っていません。ロックで消えるので、要る文は先に写してください。」ボタンは文の終わりに続けて置く（列を分けると、1366×768 で文が3行になり、下の欄が隠れる）。この画面のものなら「選ばなかった文（この画面で書いたもの）です。…」。両方を組み合わせたいときは、片方を選び、残った文から写す（REQ-326 の2 の「写し直して」）。
- 残さないのは、写すものがないときだけ：空の文と、上の3と同じ区切りで分けた**文のすべて**が、選んだほうにも同じ文としてあるとき。文字の並びの途中の一致では決めない（「咳あり」は「咳ありません」に含まれるが、意味は逆）。文は、**続けて同じ順で**入っているときだけ「ある」と数える。並びが違う・間に別の文が入るときは残す（「右膝／腫脹あり／左膝／腫脹なし」と「右膝／腫脹なし／左膝／腫脹あり」は、文の集まりは同じでも所見が逆。PR #1605 の臨床安全 R3）。
- **重なるたびに足し、前に残したものを消さない**。2回目の重なりで選んだときも、下書きが別の画面で破棄されたときも、前の分は残す。今の「保存できなかった入力」は、同じ「開いた回」の前の1件を新しいもので置き換える（`ExamScreen.tsx` の `keepInput`）ので、そのまま使わず、1件ごとの番号で足す・消す。新しいものを上に置く。
- 消すのは［選ばなかった文を消す］と確かめの窓だけ。窓の中身・消した後のフォーカスは「保存できなかった入力を消す」と同じ。窓の題は「選ばなかった文を消す」。
- 残っている間、確定の窓には「選ばなかった文（別の画面で 10:35 に保存したもの）が残っています。写した文のほかは、この内容に入っていません。」、離れる前の知らせには「選ばなかった文が、記録の面に残っています。」を出す。確定は止めない。下書きが替わっても残す。
- ［状態を戻す］は、「保存できなかった入力」と同じに止める（戻すと、残した文が見えなくなりうる）。文は「選ばなかった文が、記録の面に残っています。状態は戻していません。要る文を写して［選ばなかった文を消す］を押してから、もう一度［状態を戻す］を押してください。」。「保存できなかった入力」も残っているときは、両方のボタンの名前を書く。
- 選んで保存すると、選ばなかった「別の画面の文」はサーバーにも残らず、ここに出ているものだけになる。画面の中だけに持ち、ブラウザの保存の場所には書かない。
- **消える時**：患者・受付が替わった（前の患者の文を次の患者に出さない。HZ-006）、ログアウト、再読み込み・タブを閉じる、ロック（手動・自動）、失効。ロックと失効のほかは、先に確かめが出る（離れる前の知らせ、ブラウザの確かめ。`web-shell.md` 2.2）。

**5. ロックしたとき**（手動・自動。診察の記録と栄養指導の記録）。

- ロックは、保存が重なっていても、選ぶ欄があっても、選ばなかった文が残っていても、**止めない・待たない・確かめを出さない**。すぐにロック画面に移る（`web-shell.md` 2.0、NFR-012）。確かめを出すと、離席した端末に患者の情報が見えたまま残り、次に座った人がその医師の名前で操作できる。
- ロックで画面が消えた後に、前に送った保存の 409 が届いても、読み直し・取り込み・保存し直しを続けない（UI-6-12）。
- **失うもの**：選ぶ欄があったときは、この画面で変えてまだ保存していない欄の全部（別の画面の文は、サーバーの下書きに残っている）。選ばなかった文が残っていたときは、その文（サーバーにもない）。
- **解いた後に知らせる**：同じ利用者が解いたとき、業務の枠の本体の先頭に、注意「ロックの前に開いていた患者の診察の記録に、まだ選んでいない欄か、選ばなかった文がありました。画面のロックで消えています。記録を開き直して、要る文が入っているか確かめてください。」を出す（栄養指導は「…患者の栄養指導の記録に、…」。`role="status"`。フォーカスは移さない）。解いた後に別の患者を開いても残るので、今開いている患者のことと読ませない言い方にする（PR #1605 の臨床安全 R1）。ロックをまたいで持つのは、どちらの記録かと受付の ID だけで、メモリの中にだけ置く。氏名・患者ID・文の中身は持たない。別の利用者がログインしたときは出さない（利用者と医療機関を比べる）。消えるのは、職員が［閉じる］を押したときと、**その受付**の記録を開いたとき（別の患者・別の受付を開いても残す）。読まないうちにもう一度ロックしても、次に引き継ぐ（同じ受付の分は1つにまとめる）。
- ロックの前に送った保存が、ロックの後に 409 で返ったとき（栄養指導の記録は、今もロックのときに保存を送り始める）も、同じ知らせを出す。
- 入力そのものを残す仕組み（ロックの前の保存、「保存できなかった入力」のロック）は #312 で作る。ここでは知らせまでにする。

**実装で決めたこと**（#1598 の実装の PR。試験の名前は PR 本文の表）：

- 選ぶ間は、見出しの行の状態の短い表示を「記録：下書き」「記録：下書き・書き直し」「記録：訂正の下書き」にし、保存の時刻と版（「第2版。元：第1版」）を省く（読み上げの文は省かない）。「選んでいない欄：A（評価）」「選んでいない欄：P・日時・理由」と［選んだ内容で書き続ける］を、1366 の幅でも3列の幅（1920×1080）でも1段に並べるため（CF-V4。初版は PR #1617 の画面の確認 U2 で直した）。O だけが残るときは、状態を短くしても 1920×1080 でボタンが切れたので、欄の名前も「O」にした（栄養指導も同じ）。選び終えたら元の表示に戻る。
- 選ぶ間は、指示の面（処方・検査など）を下限の高さにし、残りを記録の面に使う（戻した受付の知らせと同じ割り当て `.write.withNotice`。1600px 未満）。1366×660・最も長い氏名・3行の知らせでは、記録の面が約190px しかなく、短い文でも左右の1行目が欄の見出しの下に隠れて、［この文にする］が1回で受け付けられなかった（通し試験で見つけた）。
- ただし、指示の面を操作している間（フォーカスがある、または最後に押した所が指示の面）は、縮めるのも戻すのも待ち、記録の面など外へ移ってから替える（`useHeldWhileIn.ts`。PR #1617 の画面の確認 U3）。保存は欄を離れたときに始まるので、重なりが分かるのは処方の薬を選び始めた頃になる。そこで面が縮むと、候補の一覧が動いて、別の薬を選ばせる（HZ-901）。
- 「まだ選んでいません」と出すときに送る量は、欄の見出しが上に留まったときの位置から決める（今の位置から決めると、見出しも一緒に動くので、押すたびに約12pxしか進まない。同 U1）。この知らせは、留まる見出しの外（すぐ下）に置いて一緒に留める。面が低く、留めると文の行が2行入らないとき（ロックの後の知らせが残った 1366×660・長い氏名など）は、知らせを留めずに文のほうを見せる（動作確認 Q1。留めると、どう送っても文が全部見える位置がなく、選べなかった）。
- 受けなかった押しの後、同じ所（キーボードなら続けてのキー）の押しは1秒の間受けない。送った後に文が見えるので、2度押しの2回目が、読む前の文を選んでしまうため。別の所の押しや、マウスとキーボードを替えた押しは受ける。
- 確定・破棄・［状態を戻す］を止めた知らせへフォーカスを移すのは、止めたときの1回だけにする。知らせに頼まれた欄を直し始めて印が外れても、フォーカスは欄に残す（同じ PR のコード M1・臨床安全 M1）。
- 選んで書き続けるときは、先に「選ばなかった文」の見える所まで送ってから、選んだ欄へフォーカスを移す（同じ PR の画面の確認 R1）。面が低い 1366×660 では、知らせと欄の両方は入らないことがあり、そのときは欄を優先する。
- 栄養指導の記録：重なった後の保存し直しが断られ、書いた文を元に戻すなどして保存するものがなくなったら、「別の画面で保存した内容を確かめています」を終えて、確定へ進めるようにする（同じ PR のコード R2）。
- ロックの後の「消えています」を出す印は、画面が消えた後に届いた応答では付け直さない（同じ PR のセキュリティ R1）。
- 栄養指導の記録：「この受付の記録」のタブから書きかけのタブへ移って、1件だけの別の書きかけが開くときも、選ばなかった文が残っていれば先に確かめる（同じ PR の臨床安全 R1）。重なった知らせで打っている欄が面の外へ出るときは、見える所まで送る（同 画面の確認 U4）。
- 「画面に出た」は行の単位で数える。下の端で途中まで出ている行は、読めたと数えない。
- 前に取り込んだ欄をこの画面で書き直して、また重なったときは、「取り込みました」の文と欄の印からその欄を外す（「取り込みました」と「残っています」を同じ欄に並べない）。同じ時刻の分は1つの文にまとめる。
- Tab の順は、見出しの行が知らせの前にあるので、［選んだ内容で書き続ける］ → 知らせ → 各欄の順になる（すべて選ぶまでは押せないので、飛ばされる）。フォーカスを知らせへ移すので、選ぶ操作にはそのまま進める。
- 全部選んだら、見出しの行の「選んでいない欄」の文を出さない（「なし」とは書かない）。
- 選び終えた後も、取り込んだ欄の知らせと欄の印は出し続ける（選ぶ前に読む機会がなかったため）。欄を書き始めたらその欄の印を、もう一度［下書きを保存する］を押して保存できたら知らせを消す（2のとおり）。
- 保存を待つ間に破棄の窓を開いていて、その保存が重なったときも、破棄を送らない（窓を開いた時点から重なった回数が変わったかで決める）。
- 栄養指導の記録で同時に選ぶ欄は、多くて7つ。形（個別・集団）は値が2つで、訂正の元の版では必ず入っているので、3つとも違うことがない（CF-V4 の「8つ」は起こらない）。
- 栄養指導の記録：選ばなかった文は、確定・破棄の後も、消すか離れるまで残す。同じ画面で別の書きかけを開くときは、窓「別の書きかけを開く前に確かめてください」（［この記録に残る］［文を消して開く］）を1回だけ出す。選ぶ間の帯は「まだ保存していません」、確定できない理由は「残す文を選んでください」、時間は「45分」の形で見せる。

**比べた案**（根拠は、断りのないものは決まり UI-6-7・REQ-326 の2）：

- 両方で変わった欄も、2つの文を続けて1つの欄に入れる：選ぶ手が要らず文も消えないが、矛盾する評価が並んだまま確定されうる。採らない。
- 4欄の中に、その場で保存されている内容を添える：1366×768 の欄は4行で、2つの文が入らない（V-02）。一般の原則（比べるものは隣に並べる。記憶で照らさせない）にも合わない。採らない。
- 選んだ時点で捨て、確かめの窓を出す：窓を読まずに押すと戻せない。残しておけば窓は要らない（UI-5-8）。一般の原則（確かめより、元に戻せることを優先する。まれな操作で、残す場所は既にある）。
- 違う所を1文字ずつ示す：「1.5 mg」と「1.8 mg」で「5」「8」だけが太字になり、数を読み誤りうる。文の単位にする。【推測：記録の文は「。」か改行で区切られることが多い。区切りのない長い文は、全体が違う文になるだけで、見落とす向きには働かない】

**ほかの下書きを照らした結果**（2027-01-01、コードと設計メモで確かめた。操作はしていない）：

| 下書き | 今の形 | 触っていない欄の文が消えるか | 扱い |
| --- | --- | --- | --- |
| 診察の記録（初版・取消した記録の書き直し） | 丸ごとの2択（#1598 で直す前） | 消える | この節で直した |
| 診察の記録の訂正 | 同じ画面・同じ2択（理由の欄を含む。同） | 消える | この節で直した |
| 栄養指導の記録（初版・訂正） | ［この画面の入力で保存し直す］［この画面の入力を捨てて、先に保存した内容にする］ | **消える**（`web/src/nutritionRecords/useDraftEditor.ts` の `keepMine` が、画面の入力の全部で上書きする） | #1598 で同じ決め方に直した（`nutrition-records.md` 15.11） |
| 追記・追記の訂正 | 欄を読むだけにし、［入力を捨てて読み直す］だけ | 消えない（上書きの道がない） | 変えない。写し直せる |
| 処方 | ［保存されている内容に切り替える］だけ（設計の文は2択だったが、作られていない） | 消えない | 2択にしない（`prescriptions-ui.md` 6節を今の形に直した）。切り替えると、この画面の入力が確かめなしに消えることは、#1606 で直す |
| 検査の指示・栄養指導の依頼 | 処方と同じ | 消えない | 処方と同じ |
| 文書 | ［保存されている内容と見比べる］→［保存されている内容に替える］だけ | 消えない | 変えない |

記録のテンプレートの管理（`record-templates.md` 14.7節）にも、見比べた後の［この入力で保存する］がある。患者の記録ではないので、この節では変えない。

**確かめること**（実装の後。画面の大きさは、断りのないものは 1366×660・1366×768・1920×1080。患者は最も長い氏名、印のある患者）：

| 番号 | 主張 | 確かめる状態 | 確かめ方 | 担当 |
| --- | --- | --- | --- | --- |
| CF-V1 | 触っていない欄の、別の画面で書いた文が、この画面の保存で戻らず消えない | 医師が2つの画面で同じ受付の記録を開く。一方で A を直して保存、もう一方で P だけを書いて保存。S・O・A・P・診療の日時・訂正の理由のそれぞれを「別の画面で変えた欄」にした組。自動の保存、［下書きを保存する］、離れる前の保存の3つの道。［下書きを保存する］の道では、保存し直しの後も知らせと欄の印が残り、もう一度押して保存できたら消えることも照らす | 画面の試験（送る本文を欄ごとに照らす）と、通し試験1本（サーバーの下書きを読み直して照らす） | テスト担当、開発担当 |
| CF-V2 | 両方で変わった欄だけが並び、「両方で変わった」の文字が付き、選んだ文が入る。選ばなかった文が読める | A を両方で変え、S は別の画面だけ、P はこの画面だけで変えた状態。左を選ぶ場合と右を選ぶ場合。続けて2回重なり、2回とも選ぶ（1回目の選ばなかった文も残る）。その後に下書きが別の画面で破棄される。「咳あり」と「咳ありません」（残る）。改行だけが違う欄（選ばせない）。訂正の下書きで、理由を選ぶとき・取り込んだとき（理由を確かめる文が出る） | 画面の試験 | テスト担当 |
| CF-V3 | 違う文を終わりまで見るまで選べない。短い文は、2回までの押しで選べる。［選んだ内容で書き続ける］は、すべて選ぶまで押せない | (1) A の違う文が左右とも20行。開いた直後に押す、途中まで送って押す、終わりまで送って押す。マウスと Enter (2) 4欄がどれも1行で、いちばん下の P を、ボタンだけが見えている所から選ぶ：1回目で「まだ選んでいません」の知らせと左右の文が両方見える、150ms の2度押しの2回目が選ばない、間を置いた2回目で選べる（画面の確認 U1。1366×660・1366×768。栄養指導は 1366×660） (3) 患者1で選ぶ途中にロックし、解いた後の知らせを閉じないまま、最も長い氏名の患者2で A を選ぶ（動作確認 Q1。1366×660） | 通し試験（1366×660・1366×768。項目ごとに、行が見えることと選ばれたか、押した回数を照らす） | テスト担当（(1)）、開発担当（(2)(3)） |
| CF-V4 | ［選んだ内容で書き続ける］が、文を下まで送っても見えている | CF-V3 と同じ。診察の記録で選ぶ欄が6つ（4欄・日時・理由）、栄養指導の記録で8つ（4欄・時刻・時間・形・理由）。1つずつ選んでいく間も。「A（評価）」だけ・名前の最も長い「O（診察・検査で分かったこと）」だけが残るとき（画面の確認 U2。診察の記録の初版・書き直し・訂正。栄養指導の O は 1366×660 と 1920×1080） | 通し試験（ボタンの全体が画面の中、見出しの行が1段） | 開発担当 |
| CF-V5 | 結果の分からない保存の後、自分が送った文を選ばせず、消した文を戻さない | 1回目の保存に 5xx を返すがサーバーには入っている → 続きを書く／元の文に戻す → 2回目が 409 | 画面の試験 | テスト担当 |
| CF-V6 | 待つ間に書いた文が落ちない | 読み直しの応答を遅らせ、待つ間に同じ欄・別の欄に打つ。変換の途中を含む | 画面の試験。変換は通し試験か手で | テスト担当 |
| CF-V7 | 取り込んだ内容を見ないまま確定・破棄されない | P を書いて［内容を確かめて確定する］→ 保存が 409。書きかけなしで確定の窓を開いた後に、別の画面で保存 → ［確定する］が 409。［下書きを破棄する］が 409。押す間隔 150ms の2度押し | 画面の試験（窓が開かない、確定・破棄が送られない、知らせの文） | テスト担当 |
| CF-V8 | 引用が二重にならず、別の画面で足した・外した引用が元に戻らない | 別の画面で脈拍を足し体重を外す。この画面で血圧を足す（保存前）。続けて2回重なる。この画面で外した体重が、別の画面で引用し直されている（残り、「この画面で外した…」の文が出る） | 画面の試験 | テスト担当 |
| CF-V9 | 別の下書き・別の患者に混ざらない | 読み直した下書きの試みが違う。読み直しを待つ間に、同じ読みの別の患者を開く。選ばなかった文が残ったまま、同じ読みの別の患者・同じ患者の別の受付を開く（残した文が出ない） | 画面の試験 | テスト担当 |
| CF-V10 | 操作の後にフォーカスが body に落ちない。続けての押しが［テンプレート］に当たらない | ［選んだ内容で書き続ける］を Enter・2度押し（応答の前、画面に出た後）。［選ばなかった文を消す］の後 | 通し試験 | 開発担当 |
| CF-V11 | 栄養指導の記録でも CF-V1〜V3・V5・V7・V15・V16 が成り立つ（V13・V14 は、その行に両方を書いた） | 管理栄養士。S〜P、時刻、時間（分）、形、訂正の理由 | 画面の試験（欄ごとの決め方は、診察の記録と同じ関数の試験で兼ねてよい） | テスト担当、開発担当 |
| CF-V12 | 知らせが出ていても、打っている欄と替わった欄の印が見える。白黒でも違う文が分かる | CF-V1・V2 の画面と、選ばなかった文が残る画面。栄養指導の記録で P を打っている間に、別の画面の A を取り込む（1366×660・最も長い氏名。画面の確認 U4。通し試験で、P の欄の全体が見え、フォーカスが残ることを照らす） | 見本（`cf-*.html`）との撮影の見比べ、画面の確認 | 開発担当、画面の確認 |
| CF-V13 | テンプレートを入れた後に取り込んでも、［入れる前に戻す］で別の画面の文が消えない | P にテンプレートを入れた直後。(1) 別の画面で A を直して保存してあり、自動の保存が 409 → A が替わる（ボタンと「＋N行」が消え、A は別の画面の文のまま、次の保存で送る A も同じ） (2) P も両方で変わっていて、選んで書き続けた後 (3) 409 を待つ間に［入れる前に戻す］を押す。診察の記録と栄養指導の記録の両方 | 画面の試験（送る本文の4欄を照らす。控えを捨てる所を外すと落ちることを1回確かめる） | テスト担当、開発担当 |
| CF-V14 | 重なっていても、ロックはすぐ効き、患者の情報が残らず、続きの要求を送らない。解いた後に、消えたことが分かる | (1) 選ぶ欄があるまま、(2) 選ばなかった文が残ったまま、(3) 保存の応答を待つ間に、［ロック］・自動ロック。(3) はロックの後に 409 を返す。解くのが同じ利用者・別の利用者。診察の記録と栄養指導の記録の両方 | 画面の試験（確かめの窓が出ない、ロック画面に氏名と文がない、ロックの後の読み直し・`PUT` が0件、同じ利用者にだけ知らせが出て、氏名・文の中身を含まない） | テスト担当 |
| CF-V15 | 選ばなかった文が残っていることに、確定の前・離れる前・［状態を戻す］の前に気づける | 選ばなかった文だけ／「保存できなかった入力」と両方。確定の窓、受付一覧に戻る、ログアウト、［状態を戻す］。最も長い氏名で、処方・検査・依頼の3行がすべて注意 | 画面の試験（文とボタンの名前）と、通し試験（1366×660。確定の窓で、注意まで送って読め、［やめる］［確定する］の全体が画面の中。V-07 の時点ごと） | テスト担当、開発担当 |
| CF-V16 | 保存し直しは1回だけで、2つの画面が互いの保存をきっかけに送り続けない | 保存し直しもまた 409 になる。その後、何もしないで待つ／欄に打つ／［下書きを保存する］を押す | 画面の試験（読み直しは行い、職員の操作まで `PUT` を送らないことを、送った回数で照らす） | テスト担当 |
| CF-V17 | 新しい記録の入力が、取消した記録の書き直しの下書きに混ざらない | 別の画面で書き直しの下書きを始めた受付で、この画面の最初の保存が 409 `open-draft-exists`。書き直しの P が空で、この画面では P だけを書いた | 画面の試験（書き直しの下書きに `PUT` を送らず、入力が「保存できなかった入力」に残る） | テスト担当 |
| CF-V18 | 指示の面を操作している間は、重なっても指示の面の高さと候補の位置が変わらない（HZ-901） | 処方の薬の欄で「架空」と打っている間に、記録の保存が重なる。その後、記録の面へ移る・選び終える（画面の確認 U3） | 通し試験（1366×660・1366×768。面と先頭の候補の位置を前後で比べる）、画面の試験（`useHeldWhileIn`：フォーカス・押している間・窓の中） | 開発担当 |
| CF-V19 | 止めた操作の知らせの後に欄を直しても、打っている欄からフォーカスが動かない | 確定・破棄・［状態を戻す］を、取り込みで止めた後。取り込まれて印の付いた欄・訂正の理由を、続けて打つ。そのまま2回目の停止が起きたら、また知らせへ移る | 画面の試験（操作ごと）、通し試験（1366×660。本物のキー入力で、確定を止めた後の A） | 開発担当 |

試験にしないと決めたこと：「同じ文」の畳み方の細部（開けば全文が読めるので、見落としに働かない）。

残る場面（作らない）：結果の分からない保存が届いた後に、別の画面がその文を消して元の文に戻して保存すると、「別の画面では変わっていない」と数え、消した文が戻る。3つの操作が重なるまれな場面で、残した欄の名前は知らせに出る。

実装の PR で一緒に直したもの：

- `hazards.md` の HZ-110 の #1508 の行（(b)「［この画面の入力で保存する］では「この画面の入力」に出した値をそのまま保存する」と (c)）を、この節の決め方に書き換え、起こりうることに「触っていない欄の、別の画面で書いた文が消え、古い評価のまま確定される（#1598）」を足して、上の試験の名前を結ぶ。
- 同じ一覧で、なくなる「並べて見比べる」を対策・根拠にしているほかの行も直す：HZ-110 の対策の1行目（「並べて見せる」）、#1361 の「衝突の後に選んだ画面の入力が…」、#1521 の試験（「衝突の見比べの左右…」）、栄養指導の試験（「409（別のタブで先に保存した）では…」）、HZ-182 の #1521 の対策・試験と「まだ確かめていないこと」。
- 同じ一覧の HZ-110 に、この設計で新しく気をつける危険を足す：取り込まれた文に気づかずに確定する（CF-V7・V12）、選ばなかった文が2回目の重なりやロックで消える（CF-V2・V14。ロックで消えること自体は残る危険として #312 を指す）、［入れる前に戻す］で別の画面の文が消える（CF-V13）、訂正の理由が片方の直ししか説明しない（CF-V2）。
- 今の2択を確かめている試験（`examFailures.acceptance.test.tsx` の「#1508 受入条件7・8」、`examOutcomeUnknown`・`examSaveNotice`・`quotationsExam`、栄養指導の NG-U13 など、2つのボタンを押すもの）は、消さずに、この節の決め方に合わせて書き換える。理由を PR に書き、関門の確かめを受ける。守っていたこと（日時・理由・引用の違いに気づける、続けて2回の重なり、続けての押し）は、新しい形でも確かめる。

### 14.7 画面X2：確定の確かめ（ダイアログ）

```
+--------------------------------------------------------------------------------+
| 記録を確定する                                                                    |
| 患者ID 0001234  架空 太郎（ヤマダ タロウ）1980/01/01（満46歳）  男                  |  ← 留める
| 本日 09:02 受付　内科　担当 架空 一郎　　診療の日時 2026/12/04 09:02                 |  ← 留める
| 確定すると、この内容は書き換えられません。直すときは［訂正する］を使います。…           |  ← 留める
| 次回の目安の1行                                                                   |  ← 留める
| ---------------------------------------------------------------------------- |  ← ここから下の区画だけ送れる
| この受付の処方：…／この受付の検査の指示：…／この受付の栄養指導の依頼：…（1行ずつ）       |
| 保存できなかった入力の注意、選ばなかった文の注意、確かめられなかった引用の注意、              |
| 訂正の理由、書き直しの行                                                            |
| S（患者の訴え）  …（全文）                                                         |
| O（診察・検査で分かったこと）  …（全文）                                            |
| A（評価）  （空）                                                                  |
| P（計画）  …（全文）                                                               |
| ---------------------------------------------------------------------------- |
| 応答の知らせ（止まった理由・結果が分からない）、確定できない理由                         |  ← 留める
| [やめる]                       （間を空ける）                       [確定する]    |  ← ダイアログの下に留める
+--------------------------------------------------------------------------------+
```

- **窓の並び**（#821。共通の `DialogPatient`・`DialogContext`・`DialogBody`・`DialogCannot`・`DialogActions`）：
  - 処方・検査の指示・栄養指導の依頼の3行は、件数があっても「なし」でも、内容の区画の**先頭**に、この順で1行ずつ置く。開いた直後に送らずに見える。確定すると足せなくなるもの（HZ-115）を、4欄の全文より先に読ませるため。区画の外に全部を留める案は、1366×660 で最も長い氏名のとき区画が0になり、ボタンが窓の外に出るので採らない。
  - 窓を開いた後に3行のどれかが新しく注意（「確かめられませんでした」など）に変わったら、区画を先頭まで送る。フォーカスは動かさない。確定を送った後は送らない。
  - **次回の目安の1行だけは区画の外に留める。** 事実の知らせは区画の先頭に置く決まり（`visual-design.md` VD-5-17）の例外で、区画を最後まで送った後も、確定中と結果が分からない間も見えている約束（V-07、`next-visit.md`）を守るため。
  - 「保存できなかった入力」の注意は3行の次、「選ばなかった文」の注意（14.6.1 の4）はその次。どちらも内容の区画の中なので、両方出ても［やめる］［確定する］は動かない（CF-V15）。最も長い氏名で3行がすべて注意のときだけは、1366×660 でこの注意の終わりを送って読む。

- ［内容を確かめて確定する］は、［下書きを保存する］と間を空けて右端に置き、形を変える（UI-2-6）。近道のキーは付けない（UI-5-5）。
- 押したら：保存していない変更があれば先に下書きを保存し（自動の保存と同じ要求）、保存できた内容（その `revision`）でダイアログを開く。保存できなければダイアログを開かず、保存の失敗を出す。4欄は保存できても、一緒に送った引用（保存を待っていた引用を含む）がサーバーに断られた回は、ダイアログを開かず、引用が入っていない知らせ（`record-quotations.md` 14.5）と「確定へ進んでいません。…」（UI-5-11）を出す。もう一度押すと、引用のない内容で開く（#1508。引用が入ったつもりで確定させない）。ダイアログに出す内容と確定の `expectedRevision` は、同じ保存の結果に結び付ける（画面に出した内容と違う内容を確定させない。NFR-022 の1、UI-5-2）。
- **押してからダイアログが開くまでと、確定できた後に記録を読み直すまで**：4欄・訂正の理由・診療の日時・テンプレート・引用を書けなくする（#1138。待つ間に書き足した文は、ダイアログにも確定された版にも入らず、確定の後の読み直しで消えるため。追記の `record-addenda.md` の AD-11 と同じ形）。確定の帯には「保存しています…」を出す。押したボタンは、続けて押しても何もしないが、`disabled` にはせずフォーカスを残す。保存できない・確定が断られるなどで進めなかったときは、入力を残して、また書けるようにする。結果が分からない失敗の間だけは、下のとおり書けないままにする。
- 4欄がすべて空（空白だけを含む）のときは、［内容を確かめて確定する］を押せなくし、ボタンの近くに「4つの欄がすべて空のため、確定できません」と出す（REQ-303 の1、UI-5-7）。空の欄があっても確定は止めない。ダイアログでは空の欄を「（空）」と出す。O に書いた文がなく引用した値があるときは「（文はありません。引用した値だけです）」と出し、「（空）」は引用もないときだけにする（確定した記録・過去の記録・印刷の窓・衝突で選ぶ欄・追記の訂正の窓も同じ。#1508）。
- ダイアログには、対象の患者（患者ID・氏名・カナ・生年月日・性別）、受付、診療の日時、4欄の全文を出す（UI-5-1、NFR-022 の1）。4欄が長いときはダイアログの中身だけがスクロールし、患者と受付の行と［やめる］［確定する］は、1366×768 でも常に見える位置に留める。
- 最初のフォーカスは見出し（確かめる内容）。Enter 1回では確定しない（UI-5-4）。Tab で 4欄の区画（矢印・PageDown・End で最後まで送れる。UI-7-1）→［やめる］→［確定する］。Esc で閉じ（＝やめる）、［内容を確かめて確定する］にフォーカスを戻す（UI-7-6）。ダイアログを開いている間は、後ろの4欄を書き換えられない。
- 確定の要求：`requestId`（ダイアログを開くたびに作る）、`patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision`。版・試み・`revision` は、ダイアログを開いたときの対象に持たせた値で、送る時点の「今の下書き」から取り直さない（#1183）。送信の間は［確定する］を押せなくし、「確定しています…」と出す（UI-5-6）。
- **確定できたとき**：ダイアログを閉じ、見出しを「記録：確定（確定：架空 一郎 2026/12/04 10:40）」、受付の状態を応答の値（「診察終了」）に変え、4欄を読むだけにする。画面の上に「確定しました（10:40）。受付の状態：診察終了」を残し、フォーカスを［受付一覧に戻る］に置く（次の患者へ移る流れのため）。確定の後の記録の読み直しに失敗したときも、読み込めなかった知らせと一緒に、確定できたことを出す（#1201。出さないと、確定できていないと読んでもう一度書く）。
- **409 `draft-revision-conflict`**（ダイアログを開いた後に、別の画面で自分が保存した）：確定せずにダイアログを閉じ、14.6.1 の決め方で取り込む。知らせの頭に「まだ確定へ進んでいません。」と書き、取り込んだ内容を見てから、もう一度押してもらう（UI-5-2。#1598）。
- **409 `draft-already-finalized`**：「この記録は、既に確定されています（別の画面で確定した可能性があります）。確定した内容を下で確かめてください。」と出し（ダイアログで見た文と、別の画面で確定された文は違うことがある）、ダイアログを閉じ、記録を読み直して確定した版を出す。訂正の下書きが別の画面で始まっていれば、その下書きを開いたことも知らせに書く（14.6 の「書いていた下書きが別の画面で終わっていたとき」。409 `draft-discarded`・`draft-not-found` も同じ）。
- **結果が分からない失敗**（応答が届かない、5xx（出所を読めない 503 `quotation-source-unreadable` を除く）、読めない 200。6.2 の最後。#1521）：「確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）」と出す。ダイアログは閉じず、［確定されたか確かめる］と［やめる］だけを出し、後ろの4欄も書き換えられないままにする。［確定されたか確かめる］は同じ `requestId`・同じ `versionNumber`・`attemptNumber`・同じ `expectedRevision` で送り直す（ADR-0012）。内容を直して確定する経路を作らない。［やめる］で閉じたときも4欄は読むだけのままにし、4欄の上の1つの注意の中に「確定できたかどうか分かっていません。［確定されたか確かめる］を押してください」と同じ操作を並べ、見える位置まで送ってフォーカスをその操作に置く。離れる・［状態を戻す］・文書へ移るときも、分かっていないことを書く（［状態を戻す］と文書へは進まない）。
  - 確かめ直しの答えは、サーバーが同じ `requestId` を先に探すもの（`draft-revision-conflict`・`draft-discarded`・`draft-not-found`・`draft-already-finalized`・`record-voided`・`record-context-mismatch`、4欄が空などの 400、処方・検査・依頼の下書きが残っている 409、引用の3つ）だけを「確定していない」と決まったものとし、それぞれの扱いに進む。ほかの断り（401・403・404・429、知らない符号）は、分からないまま残す。
  - 確かめ直しが 200 なら、前の確定が終わっていたことの答えで、今の状態ではない（その後に別の画面で取消・訂正されていることがある）。「確定は終わっていました（10:41）。今の状態を読み込んでいます…」と出し、記録を読み直してから、確定したままなら完了の知らせ、取消・訂正されていればそのことを注意の形で書く。読み直せなければ「その後に取消・訂正されていないかは、確かめられていません。」と書き、受付を開き直すよう案内する。
- **403**（最初の送信。`not-draft-author` は 14.6）：セッションを問い直し（ロック中ならロック画面へ。UI-6-6）、ロックでなければダイアログを閉じて「記録は確定していません。この操作をする権限がありません。」を記録の面に出し、入力は残してまた書けるようにする（#1508）。結果が分からない失敗の後の［確定されたか確かめる］が 403 のときは、前の確定が終わっていることがあるので「確定していません」と書かず、確かめる操作を残す。
- **引用した検査結果を読めない（503 `quotation-source-unreadable`）**：確定していないと決まる失敗。ダイアログの中に `record-quotations.md` 14.6 の文（検査結果の引用を外せば確定できることを含む）を出し、［確定する］をもう一度押せる。
- **400（4欄がすべて空）**：画面で止めているので通常は起きない。起きたら「4つの欄がすべて空のため、確定できませんでした」。
- **診療の日時の日付が受付の日と違うとき**：［内容を確かめて確定する］を押せなくし、ボタンの近くに「診療の日時が受付の日と違うため、確定できません（上の注意を見てください）」と出す（14.6 の注意と同じ条件。UI-5-7）。
- **400 `clinical-at-outside-service-date`**（画面で止めているので通常は起きない。別の画面で日付を直した、など）：確定せずにダイアログを閉じ、14.6 の診療の日時の欄の近くに「診療の日時が受付の日と違うため、確定できませんでした。日付を直してから確定してください」と出し、フォーカスを［直す］に置く。4欄の入力はそのまま残す。

### 14.8 画面B：会計連携

```
+-------------------------------------------------------------------------------------------+
| 会計連携  対象：患者ID 0000789  架空 次郎    本日 09:31 受付　内科　担当 架空 一郎　初診　受付の状態：診察終了 |
|                                                                        [受付一覧に戻る]  |
+-------------------------------------------------------------------------------------------+
| 1. レセコンの患者番号                                                                       |
|    まだ対応づけていません。  レセコンの患者番号 [__________]（半角の英数字、20文字まで） [対応づける…] |
|    （対応づけた後）  12345（未確認：レセコンの患者情報とは照らしていません）  対応づけ：架空 医事 12/01 09:00 |
| 2. 会計連携の状態：未送信                                                                   |
|    [送信の内容を確かめる…]                                                                 |
|    （不明のとき）要対応：届いたかどうか分かりません。二重に登録しないよう、先に［照会する］を押してください |
|    [照会する]                                                                            |
| 3. 送信の記録                                                                             |
|    番号 | 種類   | 開始   | 終了   | 結果                | レセコンの符号                       |
|    1    | 送信   | 10:50  | 10:51  | 不明（時間切れなど）   | ―                                  |
|    2    | 照会   | 10:53  | 10:53  | 見つかった            | ―                                  |
+-------------------------------------------------------------------------------------------+
```

優先順位：対象の患者と受付 → 1（対応がないと送れない）→ 2（状態と次の操作）→ 3（台帳）。上から順にすればよい並びにする。

- 見出し（UI-3-7）は画面X と同じ形。患者を開いてから描く（14.2）。
- **1. レセコンの患者番号**（REQ-501 の5、13節の5）：（M4-10 の A で、対応づけるときにレセコンの患者と照らす。窓の文・止まったときの文・「未確認」の意味は `billing-link-m3-ui.md` 15.2 を正とする。#1636）
  - 対応がないとき：入力の欄と［対応づける…］。欄は半角の英数字1〜20文字（5.3）だけを受け付け、条件を欄の近くに先に書く（UI-6-4）。全角の英数字は半角に直して欄に見せる。番号は ID・数値の字体（0とO、1とl を見分けやすい。UI-8-5）で出す。
  - 対応があるとき：番号、`not_verified` のときだけ「未確認：…」（M2.5 は常に未確認だった。#1636 からは、対応づけるときにレセコンの患者と照らし、3項目が合えば `matched` で「未確認」を出さない。文は `billing-link-m3-ui.md` 15.2）、対応づけた職員と日時。付け替える操作は M2.5 にない（5.3。409 `patient-link-exists`）ので、誤りに気づいたときの文を添える：「番号の誤りに気づいたら、送信しないで管理者に知らせてください（付け替えは今の版ではできません）」【推測：付け替えの運用は M3】。
  - **対応づけは重い操作**とし、確かめのダイアログ（画面B2）を出す。M2.5 では付け替えられず、別の患者の会計に付く誤りが送信のたびに続くため（ui-guidelines 5節の表には無いが「記録に残り、元に戻せない」に当たる）。
    ```
    | レセコンの患者番号を対応づける                                                    |
    | ZERO の患者：患者ID 0000789  架空 次郎（タナカ ジロウ）1990/02/02（満36歳） 男       |
    | レセコンの患者番号：  12345（大きく、ID の字体で）                                  |
    | レセコンの画面で、この番号の患者の氏名・生年月日がこの患者と同じかを見比べてください。     |
    | 対応づけた後は、今の版では付け替えられません。                                       |
    |                              [やめる]  （間を空ける）  [対応づける]               |
    ```
    本文の `confirmedPatientNumber` は、このダイアログに出した ZERO の患者番号（帯2と同じ値）にする（7.3）。最初のフォーカスは見出し（UI-5-4）。
  - 409 `external-number-in-use`：「この番号は、既に別の患者に対応づけられています。番号を確かめてください」（相手の患者を出さない。7.3）。入力は残す。409 `patient-number-mismatch`：「開いている患者と合いません。患者を開き直してください」。409 `patient-link-exists`：「既に対応づけられています」と出して読み直す。
- （#543 で節の順と見出しを変えた：2 は「2. 来院：<状態>」、新しい「3. 中途データ」が入り、下の「3. 送信の記録」は「4. 来院の送信の記録」、会計の結果は5。正は `billing-link-m3-ui.md` 14.2）
- **2. 会計連携の状態と操作**：状態の文字は 14.3 の表と同じ（UI-4-2）。状態ごとに、出す文と操作を一つに決める（REQ-502 の2、REQ-503 の3）。

| 状態 | 文（状態の下に出す） | 操作 |
| --- | --- | --- |
| 受付の状態が「診察終了」より前 | 「診察が終わり、記録が確定してから送れます」 | ［送信の内容を確かめる…］を押せなくする（理由は左の文） |
| 未送信・対応がない | 「先にレセコンの患者番号を対応づけてください（上の1）」 | 同上 |
| 未送信（送れる） | ― | ［送信の内容を確かめる…］ |
| 送信中 | 「送信しています（10:50 に開始）。少し待ってから［状態を読み直す］を押してください」 | ［状態を読み直す］ |
| 受理 | 「レセコンが受け付けました（レセコンの受付：<相手の識別子>）。」（#543 で「レセコンで会計を進めてください」を外した。中途データが未送信のことがあり、すぐ下の節が「レセコンに入れないで」と言うこともあるため。`billing-link-m3-ui.md` 14.2） | なし |
| 不明 | 「要対応：届いたかどうか分かりません（時間切れなど）。二重に登録しないよう、送り直す前に［照会する］を押してください」 | ［照会する］だけ。送り直しの操作は出さない |
| 未送信（前回は届かなかった） | 「要対応：前回の送信はレセコンに届きませんでした（つながらなかった／照会で見つからなかった）。送り直せます」 | ［送り直しの内容を確かめる…］ |
| 拒否（業務のエラー） | 「要対応：レセコンが受け付けませんでした（符号 E99）。レセコンで患者・受付の内容を確かめてから、送り直してください」 | ［送り直しの内容を確かめる…］ |
| 拒否（認証の失敗） | 「要対応：レセコンへの接続の設定（認証）に問題があります。管理者に知らせてください。直ったら送り直せます」 | 同上 |
| 拒否（他端末使用中） | 「要対応：レセコンでこの患者を別の端末が開いています。閉じてもらってから送り直してください」 | 同上 |

- レセコンの符号は、文の中に「符号 E99」として出す（職員がレセコンの説明書・問い合わせで引けるように）。英語の状態名・HTTP の番号は出さない（UI-6-2）。
- **照会**は確かめの画面を出さない（軽い）。レセコンに何も登録しない問い合わせで、二度押しは `attemptKey` で1回になるため。照会の間は「照会しています…」と出し、押せなくする。結果で、上の表の「受理」か「未送信（前回は届かなかった）」か「不明」に変わる。照会の結果も「不明」のときの文は「照会でも分かりませんでした。少し待ってから、もう一度［照会する］を押してください。続くときは管理者に知らせてください」。
- **送信の確かめ（画面B2。重い。ui-guidelines 5節の「会計連携の送信」）**：
  ```
  | 会計連携に送信する                                                                 |
  | 患者ID 0000789  架空 次郎（タナカ ジロウ）1990/02/02（満36歳） 男                    |
  | 送る内容：レセコンの患者番号 12345（未確認）／診療日 2026/12/04／診療科 内科            |
  |           担当医 架空 一郎／来院の種類 初診／確定した記録：あり                         |
  |                             [やめる]  （間を空ける）  [送信する]                    |
  ```
  - 送る内容の全体（7.4 の入力のうち、職員が読めるもの）と対象の患者を出す（UI-5-1）。患者番号は「未確認」と並べて出す。最初のフォーカスは見出し（UI-5-4）。
  - 「確定した記録：あり」は、受付の状態（「診察終了」以降）から出す。医事職員は記録を読めない（`record.physician.write.view` は医師だけ。8節）ので、件数・中身は出さない。確定した記録がなければサーバーが 409 `no-finalized-record` を返す（下）。
  - 送り直しの確かめも同じ形で、見出しを「会計連携に送り直す」、ボタンを［送り直す］にし、「前回の結果：拒否（符号 E99）10:51」を足す。送る内容は前回と同じ（6.6）ことを「前回と同じ内容を送ります」と書く。
  - `idempotencyKey`（送信）・`attemptKey`（送り直し・照会）は確かめの画面を開くたびに作り、結果が分かるまで作り直さない。
  - 送信の間は「送信しています…（30秒ほどかかることがあります）」と出し、ダイアログの［送信する］と画面の操作を押せなくする（UI-5-6。9.2 の上限 30秒）。応答が届いたらダイアログを閉じ、2 の状態を応答の値に変える。
  - **応答が届かない**（通信の失敗）：「送信できたかどうか確かめられませんでした。［送信されたか確かめる］を押してください（同じ送信としてもう一度送ります。二重には送りません）」と出し、同じ `idempotencyKey`（送り直しは同じ `attemptKey`）で送り直す（6.5 の2・6.6）。新しい鍵で送り直す経路を作らない。
  - 409 `no-finalized-record`：「確定した記録がないため、送れません。医師に記録の確定を頼んでください」。409 `patient-link-missing`：「レセコンの患者番号が対応づけられていないため、送れません（上の1）」。409 `already-submitted`：「この受付は既に送信されています」と出して状態を読み直す。409 `encounter-cancelled`：「この受付は取り消されています」。409 `record-context-mismatch`：「開いている患者・受付と合いません。受付一覧から開き直してください」。不明・送信中の送り直しの 409：「先に照会が要ります」「送信中です」と出して状態を読み直す（画面で操作を出していないので通常は起きない）。409 `same-day-visit-already-submitted`（6.5 の手順5）：ダイアログを閉じ、2 の状態の下に注意の枠で「要対応：同じ日・同じ診療科の別の受付（09:02 受付）で、この患者の来院を既にレセコンへ送っています。この受付はレセコンで直接扱ってください（今の版では、同じ日・同じ診療科の2つ目の来院は送れません）」と出す。本文に `encounterId` があるときだけ、その受付を `GET /api/encounters/{id}` で読んで受付時刻を文に入れ、［その受付の会計連携を開く］を置く。`encounterId` がないときは受付時刻とこの操作を出さない（7.3。別の患者の受付を開く入口にしない）。連携の状態は「未送信」のままで、［送信の内容を確かめる…］を押し直しても同じ 409 になるので、この文を画面に残す。
- **3. 送信の記録**（REQ-501 の4、REQ-503 の6）：`GET /api/encounters/{id}/billing-submissions` の試行を、番号の順に表で出す。種類は「送信」「照会」、結果は分類の文字（「受理」「拒否（業務のエラー）」「拒否（認証の失敗）」「拒否（他端末使用中）」「届かなかった」「不明（時間切れなど）」「見つかった」「見つからなかった」「結果待ち」）。送った内容のうち患者番号は出さない（7.3）。記録がないときは「まだ送信していません」（UI-6-10）。
- 医師・看護師（`billing.operate` を持たない）は、1〜3 を見られるが、対応づけ・送信・照会・送り直しの操作を出さない（UI-6-6 の「ボタンを隠す」。許可はサーバー）。

### 14.9 状態ごとの表示

| 状態 | 画面R1（受付一覧） | 画面R2（受付を作る） | 画面X（診察） | 画面B（会計連携） |
| --- | --- | --- | --- | --- |
| 空 | 「本日（2026/12/04）の受付はまだありません」。読み込みの失敗と別の見た目（UI-6-10） | 診療科・医師の候補が空：「受付に使う診療科（または担当医の候補）が登録されていません。管理者に知らせてください」。［受付する］を押せなくする | 記録がない：「記録：まだありません（書き始めると下書きを保存します）」 | 台帳が空：「まだ送信していません」 |
| 読み込み中 | 「本日の受付を読み込んでいます…」。前に読んだ一覧は残してよいが、見出しの「10:42 時点の内容」を「読み込んでいます…」に変え、行の操作を押せなくする（読み直しのたびに一覧が消えると選んでいた行を見失い、古い内容のまま操作させないため押せなくする） | 「受付の選択肢を読み込んでいます…」 | 「受付と記録を読み込んでいます…」。前の患者・前の受付の内容を出さない（UI-6-1）。4欄は読み終わるまで出さない | 「会計連携の状態を読み込んでいます…」。同左 |
| 通信の失敗・障害 | 「受付一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください」。前の一覧を残すときは「10:42 時点の内容（読み直しに失敗）」と出し、新しい内容と読み違えさせない | 送信の失敗：「受付できませんでした。入力は残っています。…」。結果が分からない失敗は 14.4 | 保存の失敗：「保存できたか確かめられませんでした。入力は残っています。通信を確かめて、もう一度［下書きを保存する］を押してください」（断られたと決まるときの文は 14.6）。自動の保存は30秒ごとに試し直す。確定の結果が分からない失敗は 14.7 | 「会計連携の状態を読み込めませんでした。…」。送信・照会の結果が分からない失敗は 14.8 |
| 権限なし | 画面ごと「この画面を使う権限がありません。必要なら管理者に頼んでください」（UI-6-6。管理栄養士・管理者）。行き先の列にも出さない | ［受付する］を出さない | 医師以外：一覧の［診察画面を開く］を出さない。URL を直に開いたら画面ごと上の文 | 操作のボタンを出さない（見るだけ）。`billing.operate.view` がなければ画面ごと上の文 |
| 403 を受けた | まずセッションを問い直す（UI-6-6）。ロック中ならロック画面に移し、患者の情報を消す | 同左 | `not-draft-author` は 14.6。それ以外は同左 | 同左 |
| 同時に別の人が変えた | 古い一覧のまま操作したときは、各画面の 409 で受け、一覧を読み直す（例：取り消そうとした受付に記録ができていた） | 同じ日・同じ診療科の受付を別の職員が先に作った：409 `same-day-encounter-exists`（14.4） | 自分の別の画面での保存：14.6.1 の欄ごとの取り込み。受付が取り消された：409 `encounter-cancelled` で「この受付は取り消されています」 | 別の職員が先に送信した：409 `already-submitted` で状態を読み直す。別の職員が先に対応づけた：409 `patient-link-exists` で読み直す |
| 入力の誤り | ― | 選んでいない欄：欄の近くに「診療科を選んでください」など、最初の欄にフォーカス（UI-6-4、6-5）。理由の 400：サーバーの文を欄の近くに | 診療の日時が今より後：欄の近くに。診療の日時の日付が受付の日と違う：保存はして、欄の近くに注意（14.6）、確定は押せない（14.7）。字数の上限：欄の下に | レセコンの患者番号の形：「半角の英数字（20文字まで）で入れてください」 |

### 14.10 画面から要る API と、5〜7節での受け方

APIの形の正本は 5〜7節（突き合わせた版：このPRの `a550205`）。「受けた」は今の 5〜7節で足りるもの。`ux-designer` が「【直してほしい】」とした1〜5・7は、`architect` が 4.2・7.1〜7.3 に反映した（「受けた（architect が反映）」と書いた行。反映した所を各行に書いた）。

| 番号 | 画面が要るもの | 使う画面 | 5〜7節で受けた所 | 扱い |
| --- | --- | --- | --- | --- |
| 1 | 受付一覧の行に、生年月日と「同じ読みの患者あり」（UI-3-10、NFR-027 の5） | 画面R1、画面R3 | 7.1 の一覧は「年齢・性別・同一人物の疑いの印の有無」まで。`GetBannersAsync` の元の `PatientBanner` は `BirthDate`・`HasSameKana` を既に持つ | 受けた（architect が反映）：7.1 の一覧の行に `birthDate`・`hasSameKana`。読む元は同じ `PatientBanner` なので往復は増えない |
| 2 | 連携の状態の「前回届かなかった」印と、拒否の理由の分類（業務のエラー・認証の失敗・他端末使用中）を、受付一覧の行で | 画面R1 | 5.3 は「前回の失敗の印を付ける」「理由の分類を一緒に返す」と書くが、4.2 の `BillingLinkStatusView` は「状態の符号と照会が要るの印だけ」 | 受けた（architect が反映）：4.2 の `BillingLinkStatusView` に `previousAttemptNotDelivered`・`rejectionCategory`（`business_error`・`auth_failure`・`other_terminal_in_use`）を足し、7.1 の行で返す。5.3 の表も同じ名前で書いた。レセコンの符号は一覧に入れない（画面B の `state.lastAttempt` で見る） |
| 3 | 1件の受付の、担当医の表示名・来院の種類・いまの状態・診療科の名前 | 画面X・画面B の見出し、画面X2・画面B2 | 7.1 `GET /api/encounters/{id}`（4.2 の `EncounterSummary` は担当医を `StaffId` だけで持つ） | 受けた（architect が反映）：7.1 の `GET /api/encounters/{id}` に項目を明記し、担当医（`StaffId`・表示名）を足した。表示名は HTTP の応答だけに足し、他のモジュール向けの `EncounterSummary` には足さない |
| 4 | 記録の一覧の応答の項目：自分の下書きの `recordId`・`revision`・`clinicalAt`・`lastDraftedAt`・4欄、確定した版の版の番号・確定日時・確定した職員の表示名・診療の日時・4欄、他人の下書きの書き手の表示名 | 画面X | 7.2 `GET /api/encounters/{encounterId}/records`（「確定した版（全員分）と、自分の下書き…」） | 受けた（architect が反映）：7.2 に応答の表（`finalizedVersions`・`myDrafts`・`otherDrafts`）を足した。確定した版には書き手と確定した職員の両方の表示名がある。`draft-revision-conflict` の後の取り込み（14.6.1）は `myDrafts` を読み直す |
| 5 | 診察を始めたとき、既に別の医師が始めていたことを知る | 画面X | 7.1 `start-examination` は既に診察中以降なら変えずに 200 | 受けた（architect が反映）：7.1 の `start-examination` の応答に `startedNow` と、始めた医師（`StaffId`・表示名）・時刻を足した。`startedNow = false` で始めた医師が自分でないとき、画面X に「既に架空 二郎 医師が 09:40 に診察を始めています」と出せる（13節の7）。始めた医師が `null`（確定で直に診察終了へ進んだ受付）のときは出さない |
| 6 | 既に取り消された受付への取消の結果 | 画面R3 | 6.1「変えずに成功（同じ理由・同じ職員の二度押し）か 409」 | 受けた（14.5） |
| 7 | 画面B の今の状態（5つの符号と、前回届かなかった印・拒否の分類・照会が要る印）を、台帳と一緒に | 画面B | 7.3 `GET …/billing-submissions` は台帳（送信と試行）を返す | 受けた（architect が反映）：7.3 に「連携の今の状態」（`state`）を定め、`GET …/billing-submissions` と送信・照会・送り直しの応答で返す。`status` などの4項目は受付一覧と同じ関数で作り、`submissionId`・`lastAttempt`（開始・終了の時刻、結果の分類、レセコンの符号）・`externalVisitRef`（受理の相手の識別子）・`serverNow` を足した。14.8 の「10:50 に開始」「符号 E99」「レセコンの受付：<相手の識別子>」「前回の結果：拒否（符号 E99）10:51」は `state` から出す |
| 8 | 受付を作る：同じ日・同じ診療科の受付の受付時刻 | 画面R2 | 7.1 の 409 `same-day-encounter-exists`（受付ID・受付時刻） | 受けた |
| 9 | 受付を作る：同一人物の疑いの相手の患者ID | 画面R2 | 帯2（`GetBannerAsync` の `ActiveIdentityLinks`）と、7.1 の 409 `identity-link-acknowledgement-required` | 受けた |
| 10 | 確定の後の受付の状態 | 画面X | 7.2 `finalize` の応答（受付の状態） | 受けた |
| 11 | 送信の確かめに出す「確定した記録：あり」 | 画面B2 | 医事職員は記録を読めない（8節） | 受けた（画面の側で受付の状態から出す。最後はサーバーが 409 `no-finalized-record` で守る） |

### 14.11 主な流れと手数（キーボード）

近道のキーは、新しく足さない（UI-7-7。F2 は `patients-ui.md` 7.3 のまま）。

| 流れ | キーの操作（文字の入力を除く） | 回数 |
| --- | --- | --- |
| 受付を作る（診察券の患者IDで） | F2 → 患者IDを入れて Enter（探す）→ 行を見て Enter（開く。画面C、フォーカスは見出し）→ Tab で［受付する］→ Enter（段の診療科にフォーカス）→ ←→ で診療科 → Tab → ↓ で担当医 → Tab → ←→ で来院の種類 → Enter（受付する） | 約11 |
| 同じ日・同じ診療科の二つ目 | 上に続けて、理由の欄にフォーカス → 理由を入れる → Tab で［理由を付けて受付する］→ Enter | ＋2 |
| 医師が受付一覧から次の患者の診察を始める | 行き先の列で［受付一覧］→ Enter → Tab で一覧に入り ↓↑ で行を選ぶ（選んだ行の操作の帯で患者を確かめる）→ Enter（診察画面を開く）→ Enter（診察を始める。S にフォーカス） | 約5＋行の移動 |
| SOAP を書いて確定する | S を書く → Tab → O → Tab → A → Tab → P（自動で保存）→ Tab ×2 で［内容を確かめて確定する］→ Enter（ダイアログ。フォーカスは見出し）→ 内容を読む → Tab で［やめる］→ Tab で［確定する］→ Enter | 欄の移動3＋6 |
| 受付を取り消す | 一覧で行を選ぶ → Tab で操作の帯の［受付を取り消す］まで → Enter（理由の欄にフォーカス）→ 理由を入れる → Tab で［やめる］→ Tab で［取消にする］→ Enter | 約6 |
| 会計連携を送る（対応づけ済み） | 一覧で行を選ぶ → Enter（会計連携を開く。医事職員の既定）→ Tab で［送信の内容を確かめる…］→ Enter → 内容を読む → Tab で［やめる］→ Tab で［送信する］→ Enter | 約6 |
| 初めての患者で、対応づけてから送る | 上の［会計連携を開く］の後、患者番号の欄 → 番号を入れる → Tab で［対応づける…］→ Enter → 見比べる → Tab ×2 で［対応づける］→ Enter → 続けて上の送信 | ＋5 |
| 不明を片付ける | 会計連携を開く → Tab で［照会する］→ Enter →（「見つかった」なら受理で終わり。「見つからなかった」なら）Tab で［送り直しの内容を確かめる…］→ Enter → Tab ×2 → Enter | 2〜6 |

- 表（受付一覧・台帳）は、表全体に1回の Tab で入り、↑↓ で行を移る（`patients-ui.md` 7.2 と同じ）。行を移ると、選んだ行の操作の帯が変わる。帯の操作には、表から Tab で移る。
- 画面を開いたときのフォーカス（UI-7-4）：画面R1 は、開いていた受付の行。その受付が一覧にない・開いていた受付が分からない（ログインの直後、再読み込みの後など）ときは一覧の区画で、どの行も選ばない（↓ か Tab で先頭の行に入って初めて選ばれる。Enter では何も開かない。#1363。前は1行目を選んでいた）、画面R2 は診療科（同一人物の疑いの印があるときはその選択）、画面X は［診察を始める］か S（既に診察中なら）、確定した記録だけのときは見出し、画面B は「次にすること」の最初の操作（対応づけの欄、［送信の内容を確かめる…］、［照会する］など。無ければ見出し）。
- 重い操作のダイアログ（画面R3・X2・B2）の最初のフォーカスは、確かめる内容（見出し）か理由の欄。Enter 1回で実行しない（UI-5-4）。

### 14.12 共通の決まりの当てはめ（外れるところ）

- 2節（配置）：画面X の操作の行（保存・確定）を、本体の下に留める。UI-2-5 の「入力欄の後ろ」に当たるが、4欄が伸びたときにも 1366×768 で見えるように留める。
- 3節（患者の表示）：画面R2・R3・X・X2・B・B2 の見出しに、対象の患者を出した（UI-3-7）。受付一覧の行と操作の帯は UI-3-10 に合わせた（生年月日・同じ読みの印は 7.1。14.10 の1）。
- 4節（状態）：受付の状態（5つ）と会計連携の状態は、ui-guidelines 4節の表（記録・指示・結果の状態）とは別の軸（進み具合と連携の結果）なので、4節の表には足さず、この節の表（14.3）を正本にする（14.14）。記録の「下書き」「確定」は4節の表のとおり。
- 5節（確かめの重さ）：

| 操作 | 段 | 確かめ方 | 理由 |
| --- | --- | --- | --- |
| 受付を作る | 軽い（とみなす） | なし。段の見出しに患者、作った後に患者・診療科・担当医を残る形で出す | 14.4。1日に何十回、記録のない間は取り消せる。【推測：P-07】観察で受付の取り違えが多ければ見直す |
| 同じ日・同じ診療科の二つ目を作る | 軽い（理由が要る） | 409 の知らせと理由の欄そのもの | 理由を入れる手が確かめになる。もう1枚は重ねない（UI-5-8） |
| 受付を取り消す | 重い | 画面R3 | 5節の表の「取消」 |
| 診察を始める | 軽い | なし（押させるだけ） | 14.6。開くだけで状態を変えないことで、誤って開いた受付を守る |
| 下書きの保存（自動・手） | 軽い | なし | 5節の表 |
| 記録の確定 | 重い | 画面X2 | 5節の表 |
| 患者番号の対応づけ | 重い（とみなす） | 画面B2 | 14.8。M2.5 では付け替えられず、別の患者の会計に付く |
| 送信・送り直し | 重い | 画面B2 | 5節の表の「会計連携の送信」 |
| 照会 | 軽い | なし | 14.8。何も登録しない問い合わせ |

- 6節（失敗）：結果が分からない失敗（受付・確定・送信）は、どれも「入力を変えられないまま、同じ鍵で［〜されたか確かめる］」の一つの形にそろえた（`patients-ui.md` 6節と同じ）。
- 外れるところ：受付一覧の待ち時間を、読んだ時点の値のまま進めない（決まりにはないが、14.3 の理由で決めた）。

### 14.13 未決事項（画面）

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| U1 | 受付の欄に既定の値（前回の診療科・担当医）を入れるか | 入れない（14.4）。【推測：P-07】観察で手数が重いと分かれば、前回の値を返す API と一緒に決める |
| U2 | 受付一覧の自動の反映（REQ-105 の5） | #244 に入れない。M3 で入れるとき、選んでいる行が動かない・操作の帯の患者が変わらない形を決める（読み直しで行が並び替わり、別の患者の行を押す誤りを防ぐ） |
| U3 | 取消の受付を一覧から隠すか | 隠さない（14.3）。絞り込み（REQ-105 の3）と一緒に M3 で決める |
| U4 | 自動ロックの直前に下書きを保存できなかったときの知らせ | この版では知らせる手段がない（ロック中は患者の情報を消すため、入力を画面に残せない）。失いうるのは保存の失敗の間の入力だけ。M3 の記録の設計で、ロックを解いた後に「保存できなかった入力がありました」と知らせる形を決める |
| U5 | 職種ごとのログインの直後の行き先（医師・医事職員は受付一覧） | `patients-ui.md` 2.2 のとおり M3。この版は行き先の列の先頭に受付一覧を置く |
| U6 | 下書きを捨てる操作 | 13節の3（M3）。それまで、誤った受付に医師が書き始めると受付を取り消せない。画面R3 の 409 の文で「医師に知らせてください」と出す |
| U7 | 会計待ちの後に確定した記録の印 | 13節の9（M3）。M2.5 の画面には出さない |
| U8 | 医事職員が送信の前に「確定した記録の件数」を見たいか | 出さない（読む権限がない。14.10 の11）。【推測】観察で要ると分かれば、件数だけを返す口を `architect` と決める |
| U9 | 診察を始める操作を、開いたら自動にするか | 押させる（14.6）。【推測：P-07】観察で、誤って開くことが少なく1手が重いと分かれば見直す（そのときは手での戻し（10.1）が先に要る） |

### 14.14 ui-guidelines に足すこと

このPRでは足さない（ui-guidelines の変更は別のチケットにする。PM が起票する）。

- 4節に、「受付の状態」と「会計連携の状態」を、記録の状態と別の軸として載せるか。M3 で予診済み・栄養指導中・会計確定済み・警告つき受理が足され、ほかの画面（患者の画面、医事の画面）でも同じ文字で出すことになるので、そのときに 14.3 の表を ui-guidelines 4節に移す。
- 「選んだ行の操作の帯」（一覧の行ごとにボタンを並べず、選んだ行の患者を大きく出してから操作させる）を、患者に結び付く操作を持つ一覧の共通の形として、2節か3節に足す。
- 「結果が分からない失敗」の共通の文と操作（入力を変えさせず、同じ鍵で［〜されたか確かめる］）を、6節の決まりとして足す（`patients-ui.md` と、この節の3か所で同じ形にした）。
- 一覧の時刻・経過時間を、読んだ時点の値のまま進めず「HH:MM 時点の内容」と出す決まりを、6節か8節に足す。

### 14.15 実装の後に何を見て確かめるか

画面の確認（`ux-designer`）は、`scripts/dev-app.sh` で架空のデータ（患者を10人程度。同じ読みの組、同一人物の疑いの印の組、レセコンの患者番号を `99001`〜`99005` にする患者を含む）を入れ、1366×768 と 1920×1080 で次を見る。各チケットは自分の段階まで（#244：1〜4、#245：5〜9、#246：10〜14）。

1. 画面R1：1366×768 で、横に送る前に、患者を見分ける列・会計連携・状態の列が切れずに読める（UI-8-6。#1310）。印のある行に「同じ読みの患者あり」「同一人物の疑い」が文字で出る。取消の行が「取消」と灰系で、待ち時間・会計連携が「―」。見出しに「HH:MM 時点の内容」が出て、待ち時間が画面の中で進まない。空の日と読み込みの失敗（サーバーを止める）が別の見た目
2. 画面R1：キーボードだけで、表に1回の Tab で入り、↑↓ で行を選ぶと操作の帯の患者が変わる。医師は Enter で診察画面、医事職員は Enter で会計連携が開く。管理栄養士・管理者では行き先の列に受付一覧が出ず、URL を直に開くと「権限がありません」
3. 画面R2：3つの欄が最初は選ばれていない。選ばずに Enter で、最初の欄にフォーカスと文が出る。受付の後、「受付しました：患者ID・氏名・診療科・担当医…」が残る。同じ患者・同じ診療科で2回目を作ると理由の欄が出て、空の間は押せない。同一人物の疑いの印のある患者で、段を開いた時点から選択が出る。［相手の患者を開く］で入力が引き継がれない
4. 画面R3：対象の患者と受付が出て、最初のフォーカスが理由の欄。理由が空の間は押せない。Enter で取り消されない。下書きのある受付で 409 の文が出る
5. 画面X：受付済みの受付を開いても状態が変わらない（別のタブの受付一覧を読み直して確かめる）。［診察を始める］で「診察中」になり、S にフォーカス
6. 画面X：4欄が 1366×768 で2列2段に見え、操作の行が下に留まる。打って3秒で「保存しました（HH:MM）」が出る。ブラウザを閉じて開き直すと下書きが残る（REQ-303 の2）。別の患者を F2 で開いても、元の受付の下書きが残り、新しい患者の画面に入力が出ない（REQ-303 の5、REQ-204 の3）
7. 画面X：同じ受付を2つのタブで開き、片方で保存してからもう片方で保存すると、触っていない欄は別の画面の内容に替わり、両方で変わった欄だけを選ばせ、黙って上書きしない（UI-6-7。14.6.1 の CF-V1〜V12）
8. 画面X2：4欄が空だと［内容を確かめて確定する］が押せず理由が出る。ダイアログに患者・受付・4欄の全文が出て、最初のフォーカスが見出しで、Enter を続けて押しても確定しない。確定の後、4欄が読むだけになり「確定（確定：氏名 日時）」と「受付の状態：診察終了」が出る。応答を落とした（開発者ツールで通信を切る）後、［確定されたか確かめる］だけが出て、4欄を直せず、送り直しても版が1つ
9. 画面X：2人目の医師でログインし直したとき、1人目の下書きの中身が見えず「下書きあり（書き手）」の文が出る。看護師・医事職員では［診察画面を開く］が出ない
10. 画面B：対応がないと送信が押せず理由が出る。対応づけのダイアログに ZERO の患者と番号が大きく出る。対応づけの後「未確認」が出る。既に別の患者の番号で 409 の文
11. 画面B2：送る内容の全体と患者が出て、最初のフォーカスが見出し。送信の間は押せず「送信しています…」
12. 患者番号 `99001`：「要対応：不明」が一覧と画面B に文字と注意の枠で出て、「受理」と見た目が違う（白黒にした画像でも見分けられる）。画面B に送り直しが出ず［照会する］だけ。照会で「受理」になる
13. `99002`（照会で見つからない → 送り直し）、`99003`（拒否・符号 E99 の文）、`99004`（前回届かなかった）、`99005`（他端末使用中の文）を通し、各状態の文と操作が 14.8 の表のとおり。一覧の「会計連携の要対応：N件」が合う
14. 医師・看護師で画面B を開くと、見えるが操作のボタンが出ない

