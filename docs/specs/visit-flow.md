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
- `IEncounterRecordPresence`（Records が実装）：`Task<bool> HasAnyRecordAsync(EncounterId, ct)`（下書きを含む）
- `IEncounterBillingStatusSource`（BillingLink が実装）：`Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(IReadOnlyCollection<EncounterId>, ct)`
- `BillingLinkStatusView`：状態の符号（7.3 の5つ）と「照会が要る」の印だけ。送った内容は持たない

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

表の性格（`docs/specs/db-roles.md` 2節）と `zero_app` の権限は各節の表のとおり。性格 `finalized` の表を足すので、`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`（関門のファイル）の変更と `gate-change-approved` が要る（基盤担当が変えるか、実装のPRで変更をレビューに出す。`docs/process/workflow.md`「並行作業の決まり」）。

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
- 保険は持たない。M3（#90 の後）で受付と保険の選択を結ぶ表を足す（10.2）。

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
| `in_examination` | 診察中 | 2 |
| `examination_finished` | 診察終了 | 3 |
| `awaiting_billing` | 会計待ち | 4 |
| `cancelled` | 取消 | 終わり（ここから先へは進まない） |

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
| `finalize_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, finalized_by, finalize_request_id)` |

- `UNIQUE (tenant_id, id)`（M3 の追記・連鎖の表から指すため）、`UNIQUE (tenant_id, id, record_id)`（自分への外部キーと、下書きの `finalized_version_id` の外部キーの参照先）。
- `CHECK (finalized_by = author)`：M2.5 では書き手本人だけが確定する（REQ-320 の1）。代行入力（REQ-307、M3）で「指示した医師」が確定する形を足すときは、`instructing_physician` の列を足し、この CHECK を「`finalized_by` は書き手か指示した医師」に置き換える（10.4）。
- 「訂正済み」の状態は列に持たない。ある版を `supersedes_version_id` で指す新しい版があれば、その版は訂正済み（10.3）。
- 起動時の確かめ（`DatabaseRoleGuard` の7）の追記だけの表の一覧に、`records.clinical_record` と `records.record_version` を足す。表の名前は Records のモジュールのコード（`RecordsModule.AppendOnlyTables`）から渡し、関門のファイルの性格の一覧と同じであることを既存の試験の形で確かめる（`docs/specs/db-roles.md` 7節の「T-04 で同じ形を足すかを決める」への答え：足す）。

### 5.3 `billing_link` スキーマ（#246）

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `billing_link.patient_link` | 確定版・保存期間あり | SELECT、INSERT |
| `billing_link.patient_link_current` | 保存期間あり（いまの対応） | SELECT、INSERT、UPDATE |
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

`billing_link.patient_link_current`（いまの対応）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`patient_id` | `uuid` | 主キー |
| `link_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, link_id, patient_id, external_patient_number) REFERENCES billing_link.patient_link (tenant_id, id, patient_id, external_patient_number)` |
| `external_patient_number` | `text` | 非NULL、`UNIQUE (tenant_id, external_patient_number)` |

- 一つの ZERO の患者に一つのレセコンの番号、一つのレセコンの番号に一つの ZERO の患者。打ち間違いで既に使われている番号を入れると一意制約で 409 になる（別の患者の会計に付くことを防ぐ）。
- M2.5 は作るだけ（付け替えは 409 `patient-link-exists`）。M3 の付け替えは、`patient_link` に新しい行を足し、この行を UPDATE する（理由つき）。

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
| `patient_link_id` | `uuid` | 非NULL（送ったときの対応の記録。`FOREIGN KEY (tenant_id, patient_link_id) REFERENCES billing_link.patient_link (tenant_id, id)`） |
| `external_patient_number` | `text` | 非NULL（送った値） |
| `service_date` | `date` | 非NULL |
| `department_code` | `text` | 非NULL |
| `attending_physician` | `uuid` | 非NULL（`StaffId`） |
| `physician_code` | `text` | M2.5 は NULL（M3 で医師の対応表の値を入れる） |
| `visit_kind` | `text` | 非NULL |
| `finalized_record_count` | `integer` | 非NULL、`CHECK (finalized_record_count >= 1)`（確定した記録があることを送った事実） |

- 内容は送るときに一度だけ組み立て、送り直し・照会はこの行の値をそのまま使う（同じ内容しか送らない）。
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
| 未送信 | `not_submitted` | 送信がない。または最後の試行の結果が `not_delivered`・`not_found`（届いていないと分かっている。前回の失敗の印を付ける） |
| 送信中 | `sending` | 最後の試行に結果がなく、始めてから「試行の期限」（9.2）を過ぎていない |
| 受理 | `accepted` | 最後の試行の結果が `accepted`・`found` |
| 拒否 | `rejected` | 最後の試行の結果が `rejected`・`auth_failure`・`other_terminal_in_use`（理由の分類を一緒に返す） |
| 不明 | `unknown` | 最後の試行の結果が `unknown`。または結果がないまま試行の期限を過ぎた |

`rejected` は「レセコンが受け取らなかった」ので送り直してよい。`unknown` は照会が済むまで送り直せない（REQ-503 の3）。

## 6. 状態の連動の手順（ADR-0023）

### 6.0 共通の決まり

- 連動は、状態を持つモジュールの公開メソッドを、呼ぶ側と同じ作業の単位のトランザクションの中で呼んで行う。呼ばれた側が遷移の規則を確かめ、自分の表にだけ書く。呼ぶ側は他のモジュールの表を読み書きしない。
- ロックの順番を一つに決める：**受付のいまの状態の行（`reception.encounter_state`）→ 自分のモジュールの行 → 監査の連鎖（コミットの直前。ADR-0012）**。受付に関わる操作で受付の行をロックするものは、自分の行をロックする前に `IEncounterProgress.LockAsync` を呼ぶ。受付の作成だけは、受付の行がまだないので `reception.patient_day` の行をロックする。これで、どの2つの操作の組でもロックの順が逆にならない。
- 外部への呼び出し（レセコン）はトランザクションの中で待たない（6.5）。
- どの書き込みも、監査の記録を同じトランザクションに積む（8節）。
- 冪等キー（`requestId`・`idempotencyKey`・`attemptKey`）で「既に処理したか」を確かめるのは、その操作のロック（受付の行、受付の作成では `patient_day` の行）を取った後にする。同じキーの要求が同時に2つ来ても、後の方はロックを待ってから1回目の結果を見つけ、1回目と同じ結果を返す（ロックの前に確かめると、両方が「まだ」と判断し、後の方が 409 や一意制約の違反になる）。それでも一意制約の違反が起きたとき（実装の誤り）は 500 にせず、トランザクションをやり直して同じキーの結果を読み直す。

### 6.1 受付の遷移の規則（Reception の中）

| 契機 | 呼ぶ所 | 今の状態 → 次 | 既に先にいるとき | 取消のとき |
| --- | --- | --- | --- | --- |
| 受付を作る | Reception（7.1） | なし → `accepted` | ― | ― |
| 診察を始める | Reception（7.1） | `accepted` → `in_examination` | 変えずに成功（同じ応答） | 409 `encounter-cancelled` |
| 医師の記録を確定 | Records → `RecordFinalizedAsync` | `accepted`・`in_examination` → `examination_finished` | 変えずに成功（2件目の記録、会計待ちの後の確定。M3 の印は 10.6） | 確定させない（409）。ただし取消は記録があると行えないので、通常は起きない |
| 送信の操作 | BillingLink → `BillingSubmittedAsync` | `examination_finished` → `awaiting_billing` | 変えずに成功（送り直し・照会） | 409 `encounter-cancelled` |
| 受付を取り消す | Reception（7.1） | `accepted`・`in_examination` → `cancelled`（記録がないときだけ） | `examination_finished` 以降は 409 `encounter-has-records`（記録があるため） | 変えずに成功（同じ理由・同じ職員の二度押し）か 409 |

状態は後ろへは戻らない（手での戻しは M3、理由つき。10.1）。

### 6.2 記録の確定（#245）

`POST /api/records/{recordId}/finalize`、1つのトランザクション：

1. 記録の行を読む（見えなければ 404）。本文の `patientId`・`encounterId` が記録の患者・受付と違えば 409 `record-context-mismatch`（REQ-301 の1、NFR-027 の3。別のタブ・別の患者の画面からの確定を止める）。
2. `IEncounterProgress.LockAsync(受付)` で受付の行をロックする。
3. 同じ `requestId` で既に確定した版があれば（同じ職員）：同じ記録・同じ `expectedRevision` なら、その版を 200 で返す（何も足さない）。違えば 409 `request-id-reused`（6.0 の「ロックの後に確かめる」）。
4. 下書きの行を `FOR UPDATE` で読む。下書きの `author` が今の職員でなければ 403 `not-draft-author`（NFR-012 の3、REQ-320 の1。拒否の記録を残す）。既に確定していれば 409 `draft-already-finalized`。`revision` が `expectedRevision` と違えば 409 `draft-revision-conflict`（医師が画面で見た内容と違う内容を確定させない。NFR-022）。4欄がすべて空なら 400。
5. `IPatientDirectory.GetCurrentDemographicsVersionAsync(患者)` で患者の版の番号を読む。
6. `record_version` に版を足し、下書きの `finalized_version_id` を入れる。
7. `IEncounterProgress.RecordFinalizedAsync(ロック, 版の ID)`（記録の種類が医師の SOAP のとき）。
8. 監査（`record.finalized`、受付の側は `reception.status_changed`）を積み、コミットする。

「結果が分からない」（503 `commit-outcome-unknown`）のときは、画面は同じ `requestId`・同じ `expectedRevision` で送り直す（ADR-0012）。1回目が保存されていれば手順2で同じ版が返る。

### 6.3 下書きの作成と保存（#245）

- 作成 `POST /api/encounters/{encounterId}/records`：`IEncounterProgress.LockAsync` で受付をロックし、受付の患者と本文の `patientId` を照らす（違えば 409 `record-context-mismatch`）。取消の受付なら 409 `encounter-cancelled`。同じ職員の、同じ受付・同じ種類の確定していない記録があれば 409 `open-draft-exists`（その記録の ID を返す。二度押しや別のタブで記録が2つにならないように）。記録の行と版1の下書きを足す。`clinical_at` には受付時刻を入れる。受付の状態は変えない（診察の開始は 7.1 の操作）。
- 保存 `PUT /api/records/{recordId}/draft`：受付のロックは取らない（受付の状態を変えないため）。下書きの行を `FOR UPDATE` で読み、記録の患者・受付と本文を照らし、作成者を確かめ（違えば 403 `not-draft-author`）、`revision` を比べ（違えば 409 `draft-revision-conflict`。今の `revision` と保存した時刻だけを返す）、内容を書いて `revision` を1つ増やす。

### 6.4 受付の取消（#244）

`POST /api/encounters/{encounterId}/cancel`：受付の行をロックし、`IEncounterRecordPresence.HasAnyRecordAsync` が true なら 409 `encounter-has-records`。記録の作成（6.3）も同じ受付の行をロックするので、取消と記録の作成が同時に来ても、どちらかが先に終わってから後の方が確かめる（取り消した受付に記録ができない、記録のある受付が取り消されない）。

### 6.5 送信（#246）

`POST /api/encounters/{encounterId}/billing-submissions`：

- トランザクション1：
  1. `IEncounterProgress.LockAsync` で受付をロックする。取消なら 409 `encounter-cancelled`。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`。
  2. 同じ受付の送信（`generation` 1）が既にあれば：同じ `idempotencyKey` なら今の状態を 200 で返す（何もしない）。違う `idempotencyKey` なら 409 `already-submitted`（今の状態を返す。送り直しは 7.3 の操作で行う）。同じ `idempotencyKey` が別の受付で使われていれば 409 `idempotency-key-reused`。
  3. `IEncounterRecordFacts.GetAsync` で確定した医師の記録が1件以上あるか確かめる。なければ 409 `no-finalized-record`（REQ-501 の1）。
  4. 患者の対応（`patient_link_current`）がなければ 409 `patient-link-missing`（REQ-501 の5。送らない）。
  5. 送る内容を組み立てて `submission` を足し、試行1（`send`）を足す。
  6. `IEncounterProgress.BillingSubmittedAsync`（「会計待ち」へ）。
  7. 監査を積み、コミットする。
- トランザクションの外：`IReceiptSystemAdapter.SubmitVisitAsync` を、試行の期限より短い時間の上限（9.2）で呼ぶ。部品が投げた例外はすべて `unknown` に読み替える（部品の不具合で「届いていない」と誤らない）。
- トランザクション2：結果の行と監査を書いてコミットする。ここで失敗しても（DB の障害など）、試行は結果のないまま残り、試行の期限を過ぎると「不明」になって照会に回る。送ったのに台帳に何も残らない、は起きない（試行の行はトランザクション1でコミット済み）。
- 応答：トランザクション2の後の状態。トランザクション1がコミットできなかったら送らない。

受付を「会計待ち」にするのは、送信の操作を台帳に残した時点（トランザクション1）で、結果を待たない。受付の進み具合（会計待ち）と連携の結果（受理・拒否・不明）は別の軸で、一覧には両方を出す（REQ-105 の6）。

### 6.6 照会と送り直し（#246）

- 照会 `POST /api/billing-submissions/{submissionId}/inquiries`：最後の試行が「不明」のときだけ受け付ける（送信中なら 409 `submission-in-progress`、それ以外は 409 `inquiry-not-needed`）。受付のロック → 試行（`inquire`）を足してコミット → 外で `FindVisitAsync`（送った行の患者番号・診療日・診療科で探す）→ 結果を書く。`found` なら「受理」になり、送り直さない。`not_found` なら「未送信（前回は届かなかった）」になり、送り直せる。
- 送り直し `POST /api/billing-submissions/{submissionId}/resends`：最後の試行が `rejected`・`auth_failure`・`other_terminal_in_use`・`not_delivered`・`not_found` のときだけ受け付ける。「不明」「送信中」は 409（照会が先。REQ-503 の3）。内容は `submission` の行の値をそのまま使う。
- どちらも本文に `attemptKey` を持ち、同じ鍵の二度押しは同じ試行の今の結果を返す。
- 模擬の相手は、同じ患者番号・同じ日・同じ診療科の二つ目を「二重登録の疑い」で拒み、部品はそれを `unknown` として返す。照会で `found` になり、二重に登録されない（REQ-503 の5）。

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
| `GET /api/reception/options` | `appointment.manage` | 有効な診療科の一覧と、担当医の候補（`ListActivePhysiciansAsync`）。患者情報を含まない |
| `POST /api/encounters` | `appointment.manage` | 受付を作る。本文：`requestId`、`patientId`、`departmentId`、`attendingPhysician`、`visitKind`、`sameDayReason?`、`identityLinkAcknowledged`。201 で `encounterId`・状態。409：`same-day-encounter-exists`（同じ日・同じ診療科の取消でない受付の受付ID・受付時刻を返す。理由を付けて送り直す）、`identity-link-acknowledgement-required`（有効な同一人物の疑いの印の相手の `patientId`・患者番号を返す。画面はこの患者のまま受け付けるか、相手の患者に切り替えるかを選ばせる）、`request-id-reused`。同じ `requestId` の送り直しで中身が同じなら 200（新しく作らない） |
| `GET /api/encounters?serviceDate=` | `appointment.manage.view` | その日（既定は今日。M2.5 は今日だけを受け付ける）の受付の一覧。行ごとに：受付ID、患者ID・患者番号・氏名・カナ・年齢・性別・同一人物の疑いの印の有無（`GetBannersAsync`）、受付時刻、診療科、担当医の表示名、来院の種類、状態、連携の状態。応答に `serverNow`（待ち時間を端末の時計で計らないため）。取消の受付も状態「取消」で出す |
| `GET /api/encounters/{encounterId}` | `appointment.manage.view` | 1件の受付（診察画面が、開いた受付と患者の組を確かめるため）。患者の識別情報は返さない（画面は `GET /api/patients/{patientId}` で開く。閲覧の記録はそこで残る） |
| `POST /api/encounters/{encounterId}/start-examination` | `record.physician.write` | 本文：`patientId`。診察を始める（6.1）。既に診察中以降なら変えずに 200 |
| `POST /api/encounters/{encounterId}/cancel` | `appointment.manage` | 本文：`patientId`、`reason`（1〜200文字）。6.4 |

`patient.basic.read` との関係：受付一覧は患者の識別情報の一覧を返すので、`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい一覧」の表に受付一覧の行を足した（住所・電話番号は返さない、監査は `reception.list_viewed`）。受付一覧を見られるのは `appointment.manage.view` を持つ職種（医師・看護師・医事職員）だけ。

### 7.2 記録（Records、#245）

| API | 操作の権限 | 内容 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/records` | `record.physician.write` | 本文：`requestId`、`patientId`、`recordType`（`physician_soap`）。201 で `recordId`・`revision`。6.3 |
| `GET /api/encounters/{encounterId}/records` | `record.physician.write.view` | 受付の記録の一覧と中身：確定した版（全員分）と、自分の下書き（他人の下書きは「下書きあり（書き手）」だけを示し中身を返さない。REQ-302 の4）。患者の情報を返すので、読む前に `IPatientAccessAudit.OpenAsync(患者, 受付が今日か, accessReason)` を呼ぶ |
| `PUT /api/records/{recordId}/draft` | `record.physician.write` | 本文：`patientId`、`encounterId`、`expectedRevision`、`subjective`、`objective`、`assessment`、`plan`、`clinicalAt`。200 で `revision`・`lastDraftedAt`。内容は返さない。6.3 |
| `POST /api/records/{recordId}/finalize` | `record.physician.write` | 本文：`requestId`、`patientId`、`encounterId`、`expectedRevision`。200 で版の ID・版の番号・確定日時・受付の状態。6.2 |

- `clinicalAt` は ISO 8601（時差つき）で、サーバーの今より後は 400。
- `record.physician.write` は `PhysicianOnlyOperations` に入っている（設定で他の職種に広げられない。REQ-701 の2）。診察の開始も同じ操作にする（医師が診察を始める操作のため）。
- 記録の中身（4欄）を返すのは `GET` だけ。書き込みの応答・409 は中身を返さない（`patients.md` の「ついでに今の状態を返す応答」の教訓）。

### 7.3 会計連携（BillingLink、#246）

| API | 操作の権限 | 内容 |
| --- | --- | --- |
| `GET /api/patients/{patientId}/receipt-system-link` | `billing.operate.view` | いまの対応（レセコンの患者番号・対応づけた職員と日時・確かめの有無）。なければ `null` |
| `POST /api/patients/{patientId}/receipt-system-link` | `billing.operate` | 本文：`externalPatientNumber`、`confirmedPatientNumber`（画面が表示していた ZERO の患者番号。パスの患者の番号と違えば 409 `patient-number-mismatch`）。既にあれば 409 `patient-link-exists`、その番号が別の患者に使われていれば 409 `external-number-in-use`（相手の患者を示さない） |
| `POST /api/encounters/{encounterId}/billing-submissions` | `billing.operate` | 本文：`idempotencyKey`、`patientId`。6.5。応答：送信の ID、状態、最後の試行の結果の分類 |
| `GET /api/encounters/{encounterId}/billing-submissions` | `billing.operate.view` | 台帳（送信と試行の一覧：番号・種類・開始と終了の時刻・結果の分類・レセコンの符号）。送った内容のうち患者番号は返さない |
| `POST /api/billing-submissions/{submissionId}/inquiries` | `billing.operate` | 本文：`attemptKey`、`patientId`、`encounterId`。6.6 |
| `POST /api/billing-submissions/{submissionId}/resends` | `billing.operate` | 本文：`attemptKey`、`patientId`、`encounterId`。6.6 |

### 7.4 差し替えられる部品の口（`IReceiptSystemAdapter`）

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
- 入力に患者の氏名・生年月日を入れない。部品は入力と応答の本文をログに出さない。
- 部品の登録は設定 `BillingLink:Adapter`（M2.5 は `mock` だけ）で選ぶ。`mock` は環境が Development・Testing・LocalCompose のときだけ許し、それ以外では起動を止める（実在の患者の会計が、どこにも届かないまま「受理」と出ることを防ぐ）。設定がなければ起動を止める。

### 7.5 模擬の相手（`Zero.ReceiptSystem.Mock`）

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
- 看護師が医師の記録を見る操作（REQ-302）は M3 で REQ-701 の表と合わせて決める（13節）。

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
| 患者の対応がない | 409 `patient-link-missing`。送らない |
| レセコンの患者番号の打ち間違いが、既に別の患者の番号 | 409 `external-number-in-use` |
| 確定した版を DB で直接 UPDATE・DELETE（実行用の利用者） | 権限がなく拒まれる（42501）。起動時の確かめも、権限が付いていれば起動を止める |
| 監査に書けない | 業務の書き込みも取り消し、503 か 500（ADR-0012） |

### 9.2 時間の上限

- 部品の呼び出しの上限：30秒（`BillingLink:AdapterTimeout`。システムの構成の値で、医療機関の設定ではない）。
- 試行の期限（結果のない試行を「不明」とみなすまで）：部品の上限 + 30秒。期限は DB の `now()` と `started_at` の差で決める。期限は部品の上限より長いので、期限を過ぎた試行の呼び出しは ZERO の側で必ず終わっている。ただし相手の側で遅れて処理される可能性は残るので、照会の後の送り直しでも相手の二重登録の確かめ（エラー16 に倣う）を頼りにする。

### 9.3 ログ

- アプリのログに出すのは、相関ID・操作の種類・送信と試行の ID・結果の分類だけ。SOAP の文、理由、レセコンの患者番号、送った内容、相手の応答の本文は出さない。部品（模擬の相手を含む）も同じ。
- 例外の文言にこれらの値を入れない（例外がログに出るため）。

### 9.4 臨床上の危険事象の一覧との対応

この設計で、`docs/requirements/hazards.md` に HZ-101〜107（受付・診療録・会計連携の流れ）を足した。対策の節は各行に書いた。実装のチケット（#244〜#247）は、作った試験の名前を各行の「確かめている試験」に書き入れ、「まだ確かめていないこと」を直す。既存の HZ-002・006・007・008・010（患者の識別）は、受付一覧の行（`GetBannersAsync`、患者ごとの今の版から組み立てる）と診察画面（#88 の開いている患者の表示）にも当たる。

## 10. M3 で足すものを、作り直しなしに受けられること

### 10.1 受付の残り（状態の手での戻し、予診済み・栄養指導中、名前の設定）

- 手での戻しは、`encounter_status_change` の `cause` に `'manual'` を足し、`reason` を必須にする CHECK を足す。表の形は変わらない。
- 状態を足す（`pre_examined` など）は、`to_status` の CHECK と Reception の遷移の表と順位に足す。いまの状態の行と複合の外部キーはそのまま。
- 名前の設定（REQ-105 の4）は、符号を変えずに表示名だけを設定（ADR-0014）で持つ。会計連携が使う符号は消せない、を Reception の遷移の表で守る。
- 予約からの受付（REQ-103 の1）は、`reception.appointment` を足し、受付に `appointment_id`（NULL 可）を足す。

### 10.2 保険の対応（REQ-207 の4）

- 受付と保険の選択：Reception に `reception.encounter_insurance_selection`（追記だけ。受付・Patients の保険の ID（#90 で決まる型）・選んだ職員と時刻）を足す。受付の表は変えない。受付のときに選ばなかった受付にも、後から選んだ記録を足せる。
- 保険の組合せ番号：ZERO は作らず、BillingLink に `billing_link.insurance_combination_link`（Patients の保険の組と、レセコンが返した組合せ番号の対応。追記だけ＋いまの対応、5.3 の患者の対応と同じ形）を足す。送信の行に `insurance_combination_number`（NULL 可。M2.5 の行は NULL で「保険の扱いより前」）を足す。
- 「対応が見つからない保険では送らない」（REQ-501 の5）は、6.5 の手順4に保険の確かめを足す。

### 10.3 記録の訂正・追記・取消・版の閲覧・同時編集（REQ-321〜326）

- 訂正：確定した版から、`version_number + 1` の下書き（`record_draft` の新しい行。`author` は訂正する職員）を作り、確定で `supersedes_version_id` と `correction_reason` の入った `record_version` の行を足す。CHECK はすでに置いてある。古い版は書き換えない。「訂正済み」は新しい版の有無から決まる。
- 追記（REQ-322）：`records.clinical_record` に `addendum_of_record_id`（NULL 可）を足す。追記はそれ自体が記録で、同じ下書き → 確定の流れを通る。
- 取消（REQ-323）：`records.record_voiding`（追記だけ。記録・理由・職員・時刻。理由を CHECK で必須）を足す。版の表は変えない。取消された記録は会計連携の照会（10.6）で分かる。
- 同時編集（REQ-326）：`record_draft.revision` で既に止めている。訂正の下書きの競合は、`UNIQUE (tenant_id, record_id, version_number)` が後の確定を止める。
- 版の閲覧・出力：`record_version` をそのまま読む。

### 10.4 代行入力・看護記録・栄養指導の記録・受付なしの記録

- `record_type` と `record_context` の CHECK に値を足す。代行入力は `record_draft` と `record_version` に `entered_by`（入力者）と `instructing_physician`（指示した医師）を足し、5.2 の `finalized_by = author` の CHECK を置き換える（版の表の CHECK の置き換えは所有者の移行で行い、既存の行は条件を満たす）。

### 10.5 診療行為・病名の送信、医師・診療科の対応

- `submission.kind` に `'medical_data'` を足し、明細は `billing_link.submission_item`（送信ごとの診療行為・病名の行。量は量の型、REQ-501 の8）を足す。台帳の3つの表と状態の決め方はそのまま。
- 部品の口に `SubmitMedicalDataAsync`・`FindMedicalDataAsync`・`DeleteMedicalDataAsync` を足す。部分的な成功（REQ-503 の7）は結果に `partial` を足す。
- 医師と診療科の対応：`billing_link.physician_link`・`department_link`（患者の対応と同じ形）を足し、`physician_code` に値を入れる。M2.5 で `department_code` に ZERO の診療科の符号を送っているのは、対応表がないことによる仮の扱いで、対応表を足したら対応表の値を送る。

### 10.6 送った後の訂正・取消（REQ-505）と照合（REQ-504）

- 「送った後に元の記録が変わった」の印は、BillingLink が照会のたびに、送信の `requested_at` と、`IEncounterRecordFacts` が返す最後の確定・訂正・取消の時刻を比べて決める。記録の確定から会計連携に書き込む連動は足さない（ADR-0023 の決定3）。
- 中途データの削除・送り直しは、`generation` を1つ増やした新しい送信として台帳に足す。
- 受付の取消でレセコンの受付も取り消す（REQ-505 の4）：Reception の取消の手順に「送信があれば取消の送信が要る」の確かめを足し、取消の送信（`kind = 'visit_cancellation'`）は BillingLink の操作として行う。
- 照合（REQ-504）：台帳と部品の一覧の照会（`ListVisitsAsync` を口に足す）を比べ、結果を `billing_link.reconciliation_run`・`reconciliation_item` に追記する。

### 10.7 記録の要約値（REQ-320 の4、OQ-01、T-25）

- 版の表に列を足さない。T-25 で `records.record_version_chain`（ADR-0012 の連鎖の共通部品の形。連鎖の種類 `record_version`）を足し、版ごとに版の中身のハッシュ値を連鎖に入れる。
- M2.5 の間に確定した版（架空のデータ）は、T-25 の移行で、確定の順（`finalized_at`、同じ時刻は `id`）に連鎖へ入れる。版の表は書き換えない（INSERT・SELECT だけのまま）。
- 連鎖に入れる項目は、版の表のすべての列（`id`、`record_id`、`patient_id`、`version_number`、`supersedes_version_id`、`correction_reason`、4欄、`clinical_at`、`last_drafted_at`、`author`、`finalized_at`、`finalized_by`、`patient_demographics_version`）を候補にし、T-25 で決める。

### 10.8 FHIR / JP Core（ADR-0003、実験 E1）

- 受付は FHIR の Encounter、確定した版は Composition（または DocumentReference）に変換できる項目（患者、日時、作成者、状態、版の来歴）を持つ。どれで書き出すかと失われる項目は、実験 E1（#248）の報告で決める。正本は 5節の表のまま。

## 11. どう確かめるか

### 11.1 自動の試験（実DB。`tests/Zero.Api.Tests/` の下にモジュールごとのフォルダ）

受入テスト（リスクA）は、テスト担当が実装より先に、この設計メモに沿って書く。少なくとも次を置く。試験の名前と `Trait("Req", …)` は要求の番号に合わせる。

#244（受付）：

- REQ-103 の2〜7 を条件ごとに：作成（4項目の保存、受付時刻がサーバーの時刻）、同じ日・同じ診療科の 409 と理由つきの2件目、同時に2人が同じ患者を受け付けても2件目が 409 になる（`patient_day` のロック）、取消（理由が残る、記録があれば 409）、同一人物の疑いの印の 409 と、相手の患者での受付。
- 6.1 の遷移の表を行ごとに（既に先にいる、取消）。`encounter_state` を遷移なしで UPDATE すると外部キーで拒まれる（所有者の接続で試す）。
- `IPatientVisitInfo` の実装（最終来院日、当日の受付の有無）と、それによる閲覧の記録の「受付あり・なし」。
- 受付一覧の項目（REQ-105 の1）。看護師・医師・医事職員は見られ、管理栄養士・管理者は 403。
- 医事職員と看護師は診察を始められない（403）。

#245（記録）：

- REQ-303 の1〜3・5、REQ-320 の1〜3・5・6 を条件ごとに。
- 2人目の医師（試験の中で作る）が、1人目の下書きを保存・確定できない（403、拒否の記録が残る。NFR-012 の3）。看護師・医事職員・管理栄養士・管理者は、作成・保存・確定・閲覧ができない（403）。権限の設定をどう変えても医師以外は確定できない（既存の `PhysicianOnlyOperations` の試験の形）。
- 確定で受付が「診察終了」になり、受付の遷移と版の行が両方残る。受付の遷移の書き込みを失敗させると、版も残らない（同じトランザクション）。
- 同じ `requestId` の確定を同時に2つ送っても、版は1つで、両方が 200 で同じ版を返す（6.0 の「ロックの後に確かめる」）。違う `requestId` で同じ下書きを同時に確定しても、版は1つで、後の方は 409。
- `zero_app` の接続で `records.record_version` と `records.clinical_record` を UPDATE・DELETE・TRUNCATE すると拒まれる。`DatabasePrivilegeRules` の性格の一覧と起動時の確かめに2つの表が入っている。
- 別の患者・別の受付の `patientId`・`encounterId` を本文に入れた保存・確定が 409 で、何も書かない。
- 全部空の確定が 400、空白だけの欄は空とみなす。DB の CHECK も、所有者の接続で全部空の行を入れて拒まれることで確かめる。

#246（会計連携）：

- 模擬の相手の故障の値ごとに（7.5 の表）：`99001` は「不明」→ 照会で「受理」になり、模擬の相手に1件だけ。`99002` は「不明」→ 照会で「未送信」→ 送り直しで「受理」、模擬の相手に1件だけ。`99003` は「拒否」と符号。`99004` は「未送信（前回は届かなかった）」→ 送り直しで受理。`99005` は「拒否（他端末使用中）」→ 送り直しで受理。
- 「不明」のまま送り直すと 409。送信中に二度押しすると同じ結果。2人の医事職員が同時に送っても送信は1つ。
- 模擬の相手が受け取った値（受付ID・患者番号・診療日・診療科の符号・担当医・来院の種類・確定した記録の件数）が、その受付と患者の対応の値と一致する（別の受付・別の患者の値が混ざらない）。
- 患者の対応がないと 409 で、模擬の相手に何も届かない。既に別の患者に使われた番号の対応づけが 409。
- 確定した記録のない受付の送信が 409。
- 模擬の相手が `NotDelivered` を返し続けても、記録の確定と受付一覧が動く（REQ-501 の7）。
- 結果を書くトランザクション2を失敗させると、試行が結果なしで残り、期限の後に「不明」になる（期限は試験で短くする）。
- ログに、レセコンの患者番号・SOAP の文・理由が出ない（ログを集めて照らす。日本語は生の文字列で確かめる。lessons の #218 の(1)）。
- 台帳の表を `zero_app` で UPDATE・DELETE すると拒まれる。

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
| 2 | 診療科の一覧を直す画面・運用者の手順 | M2.5 は `--seed-dev-data` だけ。M3 の受付の残りで、管理者の画面か運用者の手順を足す（レセコンの診療科コードとの対応表と一緒に） |
| 3 | 下書きの破棄 | M2.5 では作らない。誤った受付に医師が下書きを作ると、その受付は取り消せない（記録がある）。架空のデータの流れでは困らない。M3 の取消（REQ-323）と一緒に、書き手による理由つきの破棄を決める |
| 4 | 看護師が医師の記録を読むこと（REQ-302） | `record.physician.write.view` は医師だけ（今の `PermissionTable`）。M3 の過去の記録の閲覧で、REQ-701 の表と合わせて analyst と決める |
| 5 | 患者の対応をレセコンの患者情報で確かめること | M2.5 は確かめない（`verification = not_verified`。画面で「未確認」と示す）。M4 の実接続で、部品の口に患者の照会を足し、氏名カナ・生年月日・性別を照らしてから対応づける |
| 6 | 自動の再送（他端末使用中、REQ-503 の2） | M2.5 は手での送り直しだけ。M3 で、回数と間隔を設定（ADR-0014）にして、背景の処理で送り直す。背景の処理の置き場所（同じプロセスの中か別か）はそのとき決める |
| 7 | 担当医と記録の書き手が違うこと | 止めない（担当医以外の医師も診察できる）。M3 で、一覧の「自分の担当だけ」（REQ-105 の3）と合わせて見直す |
| 8 | 部品を別のプロセスに出す時期 | ORCA の実接続（M4）の設計で決める（ADR-0002 の見直す条件、ADR-0023） |
| 9 | 送った後に確定した記録（会計待ちの受付に医師が2件目の記録を確定する） | M2.5 は止めず、印も出さない。M2.5 の送信は来院の登録だけで記録の中身（診療行為・病名）を送らないので、送った後の記録がレセコンの内容と食い違うことはない。M3 で診療行為・病名を送るときに、10.6 の「送った後に変わった」の印と一緒に作る（送信の `requested_at` と `IEncounterRecordFacts` の最後の確定時刻を比べる） |

## 14. 画面と操作の流れ

（この節は画面設計担当（`ux-designer`）が書く。受付一覧、受付の作成、診察画面（下書き・確定）、送信の操作（患者の対応・送信・照会・送り直し）。下の API とデータの形に合わせる。）

画面設計の前提として、構造の側から決まっていること：

- 診察画面は、開いた受付の `encounterId` と `patientId` をすべての書き込みに入れる。開いている患者の表示（#88）と、ロック・利用者の表示（#185）に従う。
- 409 は `type` で出し分ける（7節）。`draft-revision-conflict` は、今の下書きを読み直して医師に選ばせる。`commit-outcome-unknown` は、同じ鍵で送り直す以外の操作（内容を直した確定）をさせない。
- 連携の状態は5つ（5.3 の「連携の状態」の表）。「不明」と「受理」を同じ見た目にしない（REQ-502 の2）。「不明」の行には照会の操作だけを出し、送り直しを出さない。
- 患者の対応の「未確認」を示す。
- 待ち時間は、応答の `serverNow` と受付時刻の差で出す。
