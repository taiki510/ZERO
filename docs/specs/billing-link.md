# 模擬の会計連携（#246）：送信の台帳・状態・照会と、差し替えられる部品・模擬の相手

- チケット：#246（流れの段階4。リスクA）。設計メモのチケットも #246（実装の前の設計。PR は `Refs #246`）
- 範囲：`docs/status/ROADMAP.md` の「M2.5 の中身」の段階4（2026-12-03 オーナー判断、#227）
- 土台の設計メモ：`docs/specs/visit-flow.md`（#243）。会計連携の構造（モジュール、表、手順、API、部品の口、模擬の相手、権限と監査、試験の方針、画面B）はそこで決まっている。**この設計メモは、visit-flow.md の 5.3・6.5・6.6・7.3〜7.5・8・9・11 を正本としたまま、#246 の実装に要る細部と、visit-flow.md が #246 に任せた点を決める。** 食い違ったときは、この設計メモの「visit-flow.md から変えるところ」（12節）に挙げたものだけがこちらを正とし、それ以外は visit-flow.md を正とする
- 関連するADR：ADR-0002（モジュール）、ADR-0006（レセコンは連携。冪等と照合）、ADR-0012（作業の単位・監査・結果が分からない場合）、ADR-0015（医療機関の分離）、ADR-0016（共通部品・依存の向き）、ADR-0023（業務モジュールと状態の連動。決定6：外への呼び出しはトランザクションの外）
- 関連する調査：`docs/research/orca-weborca-api.md`（2.8節：重複防止キーがない、エラー16、他端末使用中）。後に続くチケット：#247（通し試験）、#275（模擬の相手を第三者の実装に一度当てる）
- 新しいADRは足さない（ADR-0023 の決定の範囲の細部のため）

## 1. 目的と利用場面

診察が終わった受付を、医事職員がレセコン（ここでは模擬の相手）に送る。送ったことと結果を台帳に残し、受付一覧と会計連携の画面（画面B）に状態を出す。届いたか分からないときは、照会してから送り直し、レセコンに二重に登録しない。

| 誰が | いつ・どんな状況で | 何をする | この設計で特に守ること |
| --- | --- | --- | --- |
| 医事職員（会計の窓口。患者が待っている。ノートPC、キーボード中心） | 受付が「診察終了」になった | 患者の対応（レセコンの患者番号）を確かめ、送信の内容を確かめて送る | 送るのは職員の操作だけ（自動で送らない）。送った内容は台帳に固定され、送り直しでも同じ内容 |
| 医事職員 | レセコンが応答しない・遅い | 画面は最大でおよそ30秒「送信しています」を出し、その後「不明」なら照会する | 照会の前に送り直させない。待っている間も、他の職員の受付・記録の操作は止まらない |
| 医師・看護師 | 同じ時間帯に | 受付一覧を見る、記録を確定する | レセコンの障害・遅れが、一覧と記録の確定に一切影響しない（REQ-501 の7） |
| 運用する人・次に作業する担当 | 障害の調べ | アプリのログを見る | ログに送った内容・応答の本文・患者番号が出ない。相関ID・送信と試行のID・結果の分類で追える |
| 調査担当（#275） | M3 の前 | 模擬の相手と、手元の第三者の実装（WebORCA オンプレ版など）に同じ台本を当て、ずれを一覧にする | 模擬の相手の振る舞いが「台本」として書かれていて、第三者の実装にも同じ台本を当てられる |

## 2. 受入条件との対応

| #246 の受入条件 | 要求 | 満たす所 |
| --- | --- | --- |
| 送る中身は受付の識別子・患者の対応ID・診療日・診療科・担当医と、確定した記録があること | REQ-501 の1 | visit-flow.md 5.3 の `submission`、7.4 の `ReceiptVisitSubmission`（型は 4.2 で決め直す）。確定した記録は `IEncounterRecordFacts`（visit-flow.md 6.5 の手順3） |
| 冪等キー、「医療機関・受付・識別子」の組は一つ | REQ-501 の3 | `submission` の一意制約（visit-flow.md 5.3） |
| 送った内容・日時・相手の識別子・結果を追記だけの台帳に | REQ-501 の4 | `submission`・`submission_attempt`・`submission_attempt_result`（5節。INSERT・SELECT だけ） |
| 患者の対応がなければ送らない | REQ-501 の5（患者だけ） | `patient_link`・`patient_link_current`、visit-flow.md 6.5 の手順4 |
| 送る内容と応答の本文をログに出さない | REQ-501 の6 | 9節 |
| 模擬の相手につながらなくても、記録の確定と受付一覧は動く | REQ-501 の7 | 8節 |
| 送信は医事職員の操作 | REQ-501 の2（M2.5 は手動だけ） | `billing.operate`（医事職員だけが既定で持つ。7節）。自動の送信の仕組みを作らない |
| 状態：未送信・送信中・受理・拒否・不明 | REQ-502 の1・2 | 状態を決める関数（6.4）、`IEncounterBillingStatusSource` の実装 |
| 失敗を分類して記録する | REQ-503 の1 | 結果の分類と不明の原因（5節） |
| 不明なら照会してから。届いていれば送り直さない | REQ-503 の3 | 6.2 |
| 同じ受付の同じ内容を何度送っても二つ登録されない（模擬の相手で確かめる） | REQ-503 の5 | 6.2・6.3、模擬の相手の二重登録の疑い（10節）、試験（11.1） |
| 試行ごとに番号・日時・結果を残す | REQ-503 の6 | `submission_attempt`・`submission_attempt_result` |

## 3. 比べた案と選んだもの

visit-flow.md 3.4 で決めたもの（台帳は BillingLink、やりとりは部品、呼ぶ前に試行をコミット、模擬の相手は同じプロセスの中、重複防止キーを相手に送らない）は繰り返さない。#246 で新しく決めるものを並べる。

### 3.1 外への呼び出しを、要求の中で待つか、背景の処理にするか

| 案 | 長所 | 短所 |
| --- | --- | --- |
| A. 要求の中で、時間の上限つきで待つ（visit-flow.md 6.5 のまま） | 応答で結果が分かる。背景の処理の仕組み（起動・停止・医療機関の文脈・失敗の監視）が要らない | 医事職員の要求が最大で上限の時間かかる |
| B. 試行をコミットしたら 202 を返し、背景の処理が呼んで結果を書く | 要求が速い | 背景の処理の置き場所・医療機関の文脈の作り方・アプリの停止のときの扱いを先に決めることになる（visit-flow.md 13節の6・8 で M3・M4 に回したもの） |

**A を採る。** 要求の中で待っても、DB の接続とロックは持たない（3.3）ので、他の操作は待たされない。アプリが呼び出しの途中で止まっても、試行は結果のないまま残り、期限の後に「不明」として照会に回る（visit-flow.md 6.5）ので、B の利点（途中で止まっても続きを処理できる）は M2.5 では要らない。自動の再送（M3。visit-flow.md 13節の6）で背景の処理を作るときに、送信も背景に移すかを決め直す。

### 3.2 模擬の相手の形（#275 で第三者の実装に当てる前提）

| 案 | 長所 | 短所 |
| --- | --- | --- |
| A. 部品の口（`IReceiptSystemAdapter`）の高さの、記憶の中の模擬（visit-flow.md 7.5）だけ | 小さい。ZERO 側の台帳と照会の規則を確かめるには足りる | 模擬の振る舞いが模擬のコードの中にしか書かれていない。第三者の実装と比べるとき、何を比べればよいかを調査担当が読み解くことになる |
| B. ORCA の通信の形（xml2・JSON、HTTP 200 の業務エラー、`Api_Result`）を話す HTTP の模擬 | 実接続との差が小さい（`orca-weborca-api.md` 3章の M3 の推奨） | M2.5 では ORCA の部品（通信の形を変換する側）がまだなく、模擬だけ ORCA の形にしても試す相手がいない。別のプロセスが1つ増える（visit-flow.md 3.4 で採らなかった理由） |
| C. A に加えて、部品の口の高さの**振る舞いの台本**（契約の試験）を置く。台本を「どの相手にも成り立つはずのもの」と「模擬だけが起こせる故障」に分け、どの `IReceiptSystemAdapter` の実装にも当てられる形にする | 模擬の振る舞いが台本として読める。#275 は第三者の実装の前に小さな部品（研究用。製品には入れない）を置けば、同じ台本を当てて、台本ごとの結果の違いをそのまま「ずれの一覧」にできる。M4 の ORCA の部品も、同じ台本を通ることを受入の一部にできる | 台本を書く手間（10程度） |

**C を採る。** B の通信の形の再現は、ORCA の部品を作る M3・M4 の作業に置く（`orca-weborca-api.md` 3章）。そのときも C の台本は同じまま使え、ORCA の部品の試験は「通信の形 → 台本」の二段になる。台本の中身と、#275 で確かめたいずれの候補は 10.3・10.4。

### 3.3 呼び出しの間、DB の接続を持たないこと

作業の単位（`IUnitOfWork`）は、接続をトランザクションの間だけ持ち、コミット・取り消しでプールに返す（`src/Zero.Kernel/Data/UnitOfWork.cs`、#147）。送信の要求は、トランザクション1をコミットしてから部品を呼び、呼び終わってからトランザクション2を始める（6.1）。呼び出しの間は接続を持たないので、レセコンが応答しない間に送信が重なっても、接続のプールは使い切られず、記録の確定と受付一覧は動く（REQ-501 の7）。これを試験で確かめる（11.1 の B-17）。

採らなかった案：送信の要求ごとに専用の接続を開いて持ち続ける——プールを使い切る経路を作る。

### 3.4 時間の上限の測り方

visit-flow.md 9.2 は「期限を過ぎた試行の呼び出しは、ZERO の側で必ず終わっている」を主張し、その守り方を #246 に任せた。

| 案 | 内容 | 判断 |
| --- | --- | --- |
| A. `started_at` を DB の `now()`（トランザクションの開始の時刻）にし、呼び出しの上限を固定の30秒にする | `now()` はトランザクションの開始の時刻なので、その後の受付の行のロックの待ちと、確かめの照会の時間が、上限の勘定から漏れる。ロックを長く待つと主張が崩れる（visit-flow.md 9.2 の注） | 採らない |
| B. `started_at` を試行の行を足す文の実行の時刻（`clock_timestamp()`）にし、アプリはその文を送る直前から経過を測り（単調な時計）、呼び出しの上限を「部品の上限 − 経過」に切る。残りがなければ呼ばずに `unknown`（`timeout`） | 経過は `started_at` からの本当の経過以上になるので、呼び出しは必ず `started_at` + 部品の上限より前に終わる。DB とアプリの時計の差は、両方とも差（経過）しか使わないので効かない | **採る** |

期限（「送信中」を「不明」とみなすまで）は visit-flow.md 9.2 のまま「部品の上限 + 30秒」。部品の上限は設定 `BillingLink:AdapterTimeout`（既定30秒、1〜120秒の外は起動を止める）、期限との差は `BillingLink:AttemptDeadlineMargin`（既定30秒、1〜300秒）。応答のなかった送信を照会できるまでの待ちは `BillingLink:InquiryHold`（既定は期限（部品の上限 + 差）と同じ。模擬でない部品では、期限より短いと起動を止める。#1636、`orca-adapter.md` 5節）。どれもシステムの構成の値で、医療機関の設定（ADR-0014）ではない。試験の構成では短くする。

### 3.5 ログに本文を出さない守り方

| 案 | 判断 |
| --- | --- |
| A. 書き方の決まりとレビューだけ | 採らない。C# の `record` は `ToString()` が全項目を書き出すので、`logger.LogInformation("{Submission}", submission)` の1行で患者番号が出る。レビューで見落とす形 |
| B. 患者番号と部品の入出力の型が、`ToString()` で中身を出さない（伏せた文字列を返す）ようにし、加えて試験でログを集めて照らす | **採る**（9節） |

### 3.6 試行の種類と結果の分類の組を DB で守るか

visit-flow.md 5.3 は、結果の分類（`outcome`）を1つの CHECK で8つに限るが、送信（`send`）の試行に照会の結果（`found`）が入る、照会（`inquire`）の試行に `accepted` が入る、を DB では止めていない。状態を決める関数は `found` を「受理」と読むので、組の誤りは「受理」の誤表示（HZ-107）になる。**結果の表に試行の種類を写し、試行の表と複合の外部キーで結んで、組を CHECK で守る**（5.2）。記録の状態に当たる値を型と制約で守る、という決まり（CLAUDE.md）の当てはめ。

## 4. モジュールと責任・公開する型

### 4.1 プロジェクトとファイル

| 置き場所 | 中身 |
| --- | --- |
| `src/Modules/Zero.Modules.BillingLink/` | `BillingLinkModule`（登録と移行）、`BillingLinkDbContext`、`BillingLinkEndpoints`、台帳の読み書き（`SubmissionLedger`）、状態を決める関数（`BillingStatusRules`）、`IEncounterBillingStatusSource` の実装、公開の型（4.2）、`Migrations/` |
| `src/Zero.ReceiptSystem.Mock/` | `MockReceiptSystem`（`IReceiptSystemAdapter` の実装。シングルトン） |
| `tests/Zero.Api.Tests/BillingLink/` | 受入テスト・DB の試験 |
| `tests/Zero.Api.Tests/BillingLink/ReceiptSystemContract/` | 振る舞いの台本（10.3）。抽象の試験の型 `ReceiptSystemAdapterContract` と、模擬の相手に当てる派生の型 |
| `src/Zero.Api/` | 登録の組み立て（`BillingLink:Adapter` で部品を選ぶ）、移行の呼び出し（`DatabaseMigrator`）、仮の実装 `NothingSubmittedYet`（`ReceptionPlaceholders.cs`）と `Program.cs` のその登録を**消す** |

依存の向きは visit-flow.md 4.1 のまま（`… ← Records ← BillingLink`、模擬の相手は Kernel と BillingLink の公開の型だけ）。Records は BillingLink を知らない（記録の確定は会計連携を呼ばない）。

### 4.2 公開する型（visit-flow.md 4.2・7.4 の素の値をここで型にする）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

visit-flow.md 4.2 は、`ReceiptVisitSubmission` の素の値（`SubmissionId`・`DepartmentCode`・`VisitKind`）を、#246 で型にするか例外とするかを決めるとした。次のとおり型にする。

```csharp
// BillingLink の識別子（IGuidIdentifier。空の GUID を拒む。Kernel には置かない）
public readonly record struct BillingSubmissionId : IGuidIdentifier<BillingSubmissionId> { … }
public readonly record struct SubmissionAttemptId : IGuidIdentifier<SubmissionAttemptId> { … }

// レセコンの患者番号。^[0-9A-Za-z]{1,20}$ だけを受ける。ToString() は "ExternalPatientNumber(***)" を返し、値は Value でだけ読む（9節）
public readonly record struct ExternalPatientNumber { public string Value { get; } public static bool TryParse(string? text, out ExternalPatientNumber value); … }

// レセコンへ送る診療科の符号。^[0-9A-Za-z]{1,10}$（reception.department の code と同じ制約）。M3 で対応表の値に替わる（visit-flow.md 10.5）
public readonly record struct ReceiptDepartmentCode { public string Value { get; } … }

// 来院の種類。部品の口に Reception の VisitKind を出さない（模擬の相手が Reception の型を使わないため。visit-flow.md 4.1）
public enum ReceiptVisitKind { First, Return }

// 相手の受付の識別子。^[0-9A-Za-z_-]{1,40}$。ToString() は "ExternalVisitRef(***)" を返し、値は Value でだけ読む（9節）
public readonly record struct ExternalVisitRef { public string Value { get; } … }

// レセコンが返した符号。^[0-9A-Za-z_-]{1,20}$。文言は持たない
public readonly record struct ReceiptErrorCode { public string Value { get; } … }

public sealed record ReceiptVisitSubmission(
    TenantId Tenant, BillingSubmissionId SubmissionId, int AttemptNumber, EncounterId Encounter,
    ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    StaffId AttendingPhysician, string? PhysicianCode, ReceiptVisitKind VisitKind, int FinalizedRecordCount);

public sealed record ReceiptVisitQuery(TenantId Tenant, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department);

// 結果（抽象の record と派生。決まった失敗は例外にしない。visit-flow.md 7.4）
//   ReceiptSubmitOutcome：Accepted(ExternalVisitRef)、Rejected(ReceiptErrorCode)、AuthFailure(ReceiptErrorCode?)、
//                         OtherTerminalInUse(ReceiptErrorCode?)、NotDelivered、Unknown(UnknownCause, ReceiptErrorCode?)
//   ReceiptInquiryOutcome：Found(ExternalVisitRef)、NotFound、Unknown(UnknownCause, ReceiptErrorCode?)
public enum UnknownCause { Timeout, DuplicateSuspected, AdapterFault, MalformedResponse, Transport }
```

- 値の型の正規表現は、アプリの側では末尾を `$` ではなく `\z` で書く（.NET の `$` は末尾の改行の前でも一致し、`"ZQ7731X\n"` が値の型を通って DB の CHECK で落ちる。DB の側は PostgreSQL の `$` が改行の前で一致しないので 5.1 の `^…$` のまま）。前後の空白・改行を `Trim()` で直さない（6.5 の「直さずに拒む」）。末尾に改行がある値で、対応づけが 400、部品の `Accepted` が `malformed_response` になることを試験で確かめる（11.1 の B-15）。PR #282 の security の推奨1。
- `PhysicianCode` は M2.5 では常に `null`（visit-flow.md 5.3 の `physician_code`）。素の `string?` のままにし、M3 で医師の対応表（visit-flow.md 10.5）を足すときに型にする（今は値が入らないので、型の制約を決める材料がない）。
- `ReceiptVisitSubmission`・`ReceiptVisitQuery` と結果の型は、`PrintMembers` を上書きして、`ToString()` に `SubmissionId`・`AttemptNumber` と結果の分類だけを出す（9節）。結果の型は抽象の record と派生なので、**派生の型（`Accepted`・`Rejected`・`AuthFailure`・`OtherTerminalInUse`・`NotDelivered`・`Unknown`・`Found`・`NotFound`）のそれぞれで** `PrintMembers` を上書きする（C# は派生の record ごとに `PrintMembers` を作り直すので、抽象の側だけの上書きでは派生の項目が出る）。あわせて `ExternalVisitRef` の `ToString()` も伏せるので、上書きを忘れた派生があっても相手の識別子は出ない（二重の守り）。`ReceiptErrorCode` は相手の符号だけで患者の情報を含まないので伏せない（9節で出してよい値にはしない。ログには結果の分類だけを出す）。PR #282 の security の推奨2。
- 相手の応答が読めない・形に合わない（値の型を作れない）ときは、**部品が** `Unknown(MalformedResponse, …)` を返す。部品の中で値の型の生成の例外を外へ漏らさない（漏らすと 6.0 の4 の「それ以外の例外」で `adapter_fault` になる）。BillingLink が `malformed_response` にするのは、部品の戻り値が検証を経ずに来たもの（`null`、`default` の値の型＝`Value` が `null`、知らない派生の型）だけ（6.0 の4）。PR #282 の code の推奨2。
- 部品の実装は `UnknownCause.Transport` を「通信が途中で切れた（届いた可能性がある）」に使う。`NotDelivered` は届いていないと言い切れるときだけ（visit-flow.md 7.4）。`Timeout` と `AdapterFault` は BillingLink が付ける（6.1 の手順の「外」）。部品が `Timeout` を自分で返してもよい（模擬の相手の `99007`）。

## 5. データモデル（visit-flow.md 5.3 への足し算）

表・列・制約は visit-flow.md 5.3 のとおり。#246 で次を足す・はっきりさせる。すべての表は `tenant_id` を持ち、ADR-0015 の行単位のセキュリティ（`FORCE`）と照会の共通フィルタの対象にする（既存のモジュールと同じ移行の補助を使う）。表の性格は visit-flow.md 5.3 の表のとおりで、`DatabasePrivilegeRules`（関門の規則）と起動時の確かめに同じPRで載せる（lessons の #259）。

### 5.1 列の制約（visit-flow.md 5.3 で値の形を書いていなかったもの）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

| 表・列 | 足す制約 |
| --- | --- |
| `submission.external_patient_number` | `CHECK (external_patient_number ~ '^[0-9A-Za-z]{1,20}$')`（`patient_link` と同じ） |
| `submission.department_code` | `CHECK (department_code ~ '^[0-9A-Za-z]{1,10}$')` |
| `submission.visit_kind` | `CHECK (visit_kind IN ('first','return'))`（Reception の符号と同じ） |
| `submission.physician_code` | `CHECK (physician_code IS NULL)`（M2.5。M3 で値の形の CHECK に置き換える） |
| `submission` | 索引 `(tenant_id, encounter_id, generation DESC)`（一覧の状態を受付の集まりでまとめて引くため） |
| `submission_attempt.started_at` | 既定を `clock_timestamp()` にする（3.4。visit-flow.md 9.2 の「`now()`」から変える。12節） |
| `submission_attempt` | `CHECK (attempt_number >= 1)`。`UNIQUE (tenant_id, id, mode)`（5.2 の複合の外部キーの参照先）。索引 `(tenant_id, submission_id, attempt_number DESC)` |

### 5.2 結果の表：試行の種類と結果の組、不明の原因

`billing_link.submission_attempt_result` に次の列と制約を足す。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `mode` | `text` | 非NULL。`FOREIGN KEY (tenant_id, attempt_id, mode) REFERENCES billing_link.submission_attempt (tenant_id, id, mode)`（試行の種類を写す。違う値は外部キーで拒まれる） |
| `unknown_cause` | `text` | `outcome = 'unknown'` のときだけ非NULL。`CHECK (unknown_cause IN ('timeout','duplicate_suspected','adapter_fault','malformed_response','transport'))` |

```sql
CHECK (
  (mode = 'send'    AND outcome IN ('accepted','rejected','auth_failure','other_terminal_in_use','not_delivered','unknown'))
  OR
  (mode = 'inquire' AND outcome IN ('found','not_found','unknown'))
),
CHECK ((outcome IN ('accepted','found')) = (external_visit_ref IS NOT NULL)),
CHECK ((outcome = 'unknown') = (unknown_cause IS NOT NULL)),
CHECK (error_code IS NULL OR outcome IN ('rejected','auth_failure','other_terminal_in_use','unknown'))
```

- `unknown_cause` は、画面の「不明（時間切れなど）」の文を変えるためではなく、台帳を読んで何が起きたかを追うため（運用する人、#275 の比べ）に持つ。API の `lastAttempt`・`attempts` に `unknownCause` として返す（7節）。
- 結果の行はアプリが一度だけ足す（主キー `attempt_id`）。期限を過ぎてから書かれた結果も足す（事実として残す）。状態は「最大の `attempt_number` の試行」から決めるので、後から来た古い試行の結果は、新しい試行の後なら状態を変えない（6.4）。

### 5.3 移行と権限

- スキーマ `billing_link` の移行を `DatabaseMigrator` に足す（Records の後）。
- `zero_app` には5つの表の SELECT・INSERT だけを与える（visit-flow.md 5.3）。UPDATE・DELETE・TRUNCATE は与えない。`patient_link_current` も M2.5 は INSERT・SELECT だけ（付け替えは M3）。
- 送信中の行をロックする必要はない。同じ受付の操作は受付の行のロック（`IEncounterProgress.LockAsync`）で1件ずつにする（6.0）。

## 6. 手順

visit-flow.md 6.0 の共通の決まり（ロックの順：受付の行 → 自分の行 → 監査の連鎖。冪等キーの確かめはロックの後）に従う。

### 6.0 外への呼び出しの共通の決まり

1. 部品を呼ぶのは、試行の行を足したトランザクションのコミットが**成功したと分かった後**だけ。コミットの結果が分からない（`CommitOutcomeUnknownException`）ときは呼ばず、503 `commit-outcome-unknown` を返す。画面は同じ鍵で送り直す（visit-flow.md 14.8）。1回目のコミットが済んでいれば、送り直しは「既にある試行」を見つけて今の状態を返す。その試行は呼ばれていないので、期限の後に「不明」になり照会に回る（安全な側。11.1 の B-12）。
2. 部品の呼び出しの取り消しの合図は、**要求の中断（`RequestAborted`）とつながない**。上限の時間だけで切る（`CancellationTokenSource` を新しく作る）。画面を閉じても呼び出しと結果の書き込みは最後まで行う（途中で切ると、届いたのに結果のない試行が増える。lessons「監査・拒否の記録の書き込みに `RequestAborted` を渡さない」と同じ考え方）。
3. 上限は 3.4 の B：試行の行を足す文を送る直前に単調な時計を始め、呼ぶ直前に「部品の上限 − 経過」を残りとする。残りが 0 以下なら呼ばずに `unknown`（`timeout`）とする。残りがあれば、取り消しの合図を残りの時間で切り、**加えて BillingLink の側でも部品の `Task` を `WaitAsync(残り)` で待つ**。合図に従わない部品でも、BillingLink の待ちは残りの時間で終わり、`unknown`（`timeout`）を書く。このとき部品の `Task` は後ろで残りうるので、警告のログ（相関ID・試行のID・「部品が取り消しの合図に従わなかった」の分類だけ）を出し、その `Task` の後の例外は観測して捨てる（未観測の例外にしない）。後ろで残った呼び出しが相手に届くと、照会が `not_found` を返した後に登録されうる（HZ-107）。このため「部品は取り消しの合図に従う」をどの部品にも求め（10.3 の C9）、M4 の部品の受入条件にする（13節の8）。PR #282 の code の推奨5・臨床安全の推奨2。
4. 部品の戻り値・例外の読み替え：

| 起きたこと | 結果 |
| --- | --- |
| 上限で取り消された（自分で作った合図による `OperationCanceledException`） | `unknown`（`timeout`） |
| それ以外の例外 | `unknown`（`adapter_fault`）。ログには例外の型の名前だけ（9節） |
| 戻り値が検証を経ていない（`null`、`default` の値の型（`Accepted(default)` など、`Value` が `null`）、4.2 に挙げていない派生の型） | `unknown`（`malformed_response`）。BillingLink が戻り値を書く前に確かめる |
| 部品が相手の応答を読めなかった・形に合わなかった | 部品が `Unknown(MalformedResponse)` を返す（4.2）。BillingLink はそのまま書く |
| 決まった結果 | そのまま（4.2 の対応） |

5. 結果を書くトランザクション2は、**受付の行をロックしてから**書く（`IEncounterProgress.LockAsync`）。照会・送り直しの判断（6.2・6.3）と結果の書き込みが同時に起きず、「判断に使った最後の試行の結果」と「書いた後の状態」が食い違わない。トランザクション2の取り消しの合図も `RequestAborted` とつながない（上限は DB の既定のまま）。
6. トランザクション2が失敗した（DB の障害、監査に書けない、など）ときは、試行は結果のないまま残る。応答は 503 `attempt-result-not-recorded`（今の状態は返さない。DB が読めない場合があるため）。画面は「結果を記録できませんでした。しばらくしてから状態を読み直してください」の趣旨を出す（visit-flow.md 14.8 の「応答が届かない」と同じ扱いでよい）。期限の後に「不明」になり、照会で確かめる。ログには相関ID・試行のID・結果の分類だけを出す（部品から戻った分類はログに残す。照会の前に人が分かるように）。

### 6.1 送信（`POST /api/encounters/{encounterId}/billing-submissions`）

visit-flow.md 6.5 の手順1〜8（トランザクション1）のとおり。#246 で足すこと：

- 手順6で `submission` と試行1を足す直前に、3.4 の時計を始める。
- 試行1の `attempt_key` には、要求の `idempotencyKey` を入れる（同じ鍵の送信の送り直しは、`submission` の冪等キーで既にある送信を見つけるので、試行1を二つ作ることはない。台帳を読む人が試行1と要求を結び付けられる）。このため、同じ送信の照会・送り直しに `idempotencyKey` と同じ値を `attemptKey` として送ると、6.2・6.3 の手順3で「同じ鍵の別の種類の試行」に当たり、照会なら 409 `attempt-key-reused`、送り直しも 409 `attempt-key-reused`（試行1は送り直しではなく、同じ鍵で別の操作を頼んだことになるため。今の状態を返して何もしない形にはしない）。画面は操作のたびに新しい鍵を作るので（visit-flow.md 14.8）、通常は起きない。PR #282 の code の推奨6。
- 手順6の内容は、`EncounterSummary`（受付ID・患者・診療日・診療科の符号・担当医・来院の種類）、`patient_link_current`（対応の記録のID と患者番号）、`IEncounterRecordFacts`（確定した記録の件数）からだけ組み立てる。要求の本文から取るのは `idempotencyKey` と照らすための `patientId` だけ。
- 手順7の `BillingSubmittedAsync` が `Cancelled` を返したら（手順1で確かめているので通常は起きない）、トランザクションを取り消して 409 `encounter-cancelled`。
- トランザクションの外の呼び出しとトランザクション2は 6.0 のとおり。部品に渡す `Tenant` は、トランザクション1で行単位のセキュリティの内側で足した行の `tenant_id` で、`ITenantContext` と同じであることを確かめてから渡す（visit-flow.md 7.4。違えば呼ばず `unknown`（`adapter_fault`）にし、エラーのログに相関IDだけを出す。起きないはずの経路）。
- 応答は、トランザクション2の中で 6.4 の関数で読んだ「連携の今の状態」（visit-flow.md 7.3）を、コミットの後に返す。201 ではなく 200 で返す（同じ鍵の送り直しと同じ形にするため。作った送信は `state.submissionId` で分かる）。

### 6.2 照会（`POST /api/billing-submissions/{submissionId}/inquiries`）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

1. 送信の行を読む（行単位のセキュリティの内側。見えなければ 404）。本文の `patientId`・`encounterId` が送信の行と違えば 409 `record-context-mismatch`（何も書かない）。
2. `IEncounterProgress.LockAsync(送信の受付)` で受付の行をロックする。
3. 同じ送信に同じ `attemptKey` の試行があれば：その試行が照会なら今の状態を 200 で返す（何もしない）。送信の試行（試行1を含む。6.1）なら 409 `attempt-key-reused`。
4. 6.4 の関数で今の状態を決める。`unknown` でなければ：`sending` なら 409 `submission-in-progress`、それ以外は 409 `inquiry-not-needed`（どちらも今の状態を本文に入れる）。
5. 照会の試行（`mode = 'inquire'`、`attempt_number` は最大 + 1）を足し、監査 `billing_link.attempt_started` を積んでコミットする（時計は 6.1 と同じ）。
6. トランザクションの外で `FindVisitAsync`（送信の行の患者番号・診療日・診療科）を呼ぶ。6.0 のとおり。
7. トランザクション2：結果（`found`・`not_found`・`unknown`）を書く。

`found` の読み方は visit-flow.md 6.6 のとおり（同じ鍵の来院の登録の送信は ZERO の中に一つしかない）。`found` の相手の識別子は結果の行の `external_visit_ref` に入り、状態は「受理」になる。

### 6.3 送り直し（`POST /api/billing-submissions/{submissionId}/resends`）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

6.2 の手順1〜3と同じ（手順3の種類の比べは逆。同じ鍵の試行が試行1（送信の要求で作ったもの）なら、種類は `send` でも送り直しではないので 409 `attempt-key-reused`。試行2以降の `send` なら今の状態を 200 で返す）。手順4は、今の状態が次のどれかのときだけ進む。

| 今の状態 | 送り直し |
| --- | --- |
| `rejected`（3つの分類どれも） | できる |
| `not_submitted` で `previousAttemptNotDelivered = true`（最後の試行が `not_delivered`・`not_found`） | できる |
| `unknown` | 409 `inquiry-required`（照会が先。REQ-503 の3） |
| `sending` | 409 `submission-in-progress` |
| `accepted` | 409 `already-accepted` |

送り直しの試行は `mode = 'send'`、内容は送信の行の値をそのまま使う（新しく組み立てない。visit-flow.md 6.6）。受付の状態は既に「会計待ち」なので、`BillingSubmittedAsync` は呼ばない（呼んでも「既に先にいる」だが、呼ばないほうが監査の出来事が増えない）。

> visit-flow.md 6.6 は送り直しの拒否を「409」とだけ書いている。画面が出し分けられるよう、上の3つの符号に分ける（12節）。

### 6.4 連携の状態を決める関数（REQ-502）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

visit-flow.md 5.3 の「連携の状態」の表を、BillingLink の中の一つの関数 `BillingStatusRules.Decide(最後の試行, その結果?, DB の今の時刻, 期限)` にする。受付一覧（`IEncounterBillingStatusSource.GetStatusesAsync`）と、API の `state`（visit-flow.md 7.3）の両方がこれを使う。

- 入力は DB から1回の照会で読む：受付の集まりについて、最大の `generation` の送信と、その最大の `attempt_number` の試行と結果（`LEFT JOIN`）、それに `now()`。受付の数だけ往復しない。
- **同じ日・同じ診療科の2つ目の受付の印**（visit-flow.md 13節の10 のうち #246 で扱う部分。PR #282 の臨床安全の推奨1）：送信のない受付について、同じ `patient_id`・`service_date`・`department_code` の来院の登録の送信（`generation` 1）が**別の受付で**あれば、`BillingLinkStatusView` の新しい項目 `SameDayVisitSubmittedElsewhere = true` にする（状態は `not_submitted` のまま。送れないのは 6.5（visit-flow.md）の手順5の 409 のとおり）。医事職員が、送り忘れた本当の未送信と、レセコンで直接扱う2つ目の受付の行を見分けられるようにする。
  - 照らすための値（患者・診療日・診療科の符号）は BillingLink が受付の表を読まずに得るため、`IEncounterBillingStatusSource.GetStatusesAsync` の入力を `IReadOnlyCollection<EncounterId>` から `IReadOnlyCollection<EncounterSummary>`（Reception の公開の型。受付一覧は既に持っている）に変える（12節）。同じ1回の照会の中で `EXISTS` で調べる。
  - 照らすのは `patient_id` で、別の患者の送信は見ない（別の患者の受付があることを印で漏らさない。visit-flow.md 6.5 の手順5 の security の推奨1 と同じ考え方）。印は真偽だけで、相手の受付の ID は持たない（その受付を開く入口は画面Bの 409 の本文に限る）。
  - 組み合わせの決まり：`Status = NotSubmitted` かつ `PreviousAttemptNotDelivered = false`（この受付の送信がない）のときだけ true になりうる。`state`（visit-flow.md 7.3）にも同じ項目 `sameDayVisitSubmittedElsewhere` を返す。
  - 一覧と画面Bの文言・見た目は画面設計担当が visit-flow.md 14節に足す（visit-flow.md 13節の10 の「14節に一覧の表示を足すかは ux-designer が決める」のとおり）。#246 は API とこの印までを作る。
- 「送信中」と「不明」の境は `now() < started_at + 期限` で決める（DB の時刻どうし）。
- 受付一覧は部品を呼ばない。状態はいつも台帳から決める（相手の障害で一覧が遅れたり失敗したりしない。8節）。
- 決め方の表（visit-flow.md 5.3 のまま）：

| 最後の試行 | 結果 | 期限 | 状態 |
| --- | --- | --- | --- |
| 送信がない | ― | ― | `not_submitted`（前回の印なし） |
| どれでも | `not_delivered`・`not_found` | ― | `not_submitted`（`previousAttemptNotDelivered = true`） |
| どれでも | なし | 過ぎていない | `sending` |
| どれでも | なし | 過ぎた | `unknown` |
| `send` | `accepted` | ― | `accepted` |
| `inquire` | `found` | ― | `accepted` |
| `send` | `rejected`・`auth_failure`・`other_terminal_in_use` | ― | `rejected`（分類つき） |
| どれでも | `unknown` | ― | `unknown` |

### 6.5 患者の対応づけ（`POST /api/patients/{patientId}/receipt-system-link`）

visit-flow.md 7.3 のとおり。1つのトランザクションで：患者の実在を `IPatientDirectory` で確かめ（見えなければ 404）、`confirmedPatientNumber` を今の患者番号と照らし（違えば 409 `patient-number-mismatch`）、既に対応があれば 409 `patient-link-exists`、番号が別の患者に使われていれば 409 `external-number-in-use`。同じ患者の対応づけが同時に来たときは主キー、同じ番号を2人に同時に付けようとしたときは `UNIQUE (tenant_id, external_patient_number)` の違反が後の方を止める。違反は 6.0（visit-flow.md）の決まりでやり直し、409 `patient-link-exists`・`external-number-in-use` にする（エラーのログに出さない。索引の名前で見分ける）。

- `externalPatientNumber` が形に合わなければ 400（値を本文に写さない）。全角を半角に直すのは画面だけで、サーバーは直さずに拒む（境界で検証する。直す規則を2か所に持たない）。
- 監査 `billing_link.patient_linked`（患者IDは対応の行の値）。

## 7. API（visit-flow.md 7.3 への足し算）

経路・権限・本文は visit-flow.md 7.3 のとおり。#246 で次を決める。

| 経路 | 足すこと |
| --- | --- |
| 送信 | 成功は 200（6.1）。503 `commit-outcome-unknown`（6.0 の1）、503 `attempt-result-not-recorded`（6.0 の6） |
| 照会 | 409 `attempt-key-reused`・`submission-in-progress`・`inquiry-not-needed`（6.2）。503 は送信と同じ |
| 送り直し | 409 `attempt-key-reused`・`inquiry-required`・`submission-in-progress`・`already-accepted`（6.3）。503 は送信と同じ |
| `GET …/billing-submissions` | `attempts` の各行と `state.lastAttempt` に `unknownCause`（`timeout`・`duplicate_suspected`・`adapter_fault`・`malformed_response`・`transport`、それ以外は `null`）を足す |

- 409 の本文で「今の状態」を返すものは、visit-flow.md 7.3 の `state` と同じ形。患者番号・送った内容・相手の応答の文言は、どの応答にも入れない（`externalVisitRef` と `errorCode` だけは画面が出すために返す）。
- `GET /api/patients/{patientId}/receipt-system-link` は患者番号を返す。患者の識別情報（氏名など）は返さないので閲覧の記録（`OpenAsync`）は通らない（画面Bは先に `GET /api/patients/{patientId}` で開き、そこで閲覧が記録される。visit-flow.md 14.8）。
- 権限は visit-flow.md 8節のとおり。`billing.operate` は既定で医事職員だけ（医師・看護師は `billing.operate.view` だけ）。「送信は医事職員の操作」は、この既定と、自動で送る仕組みを作らないことで満たす。医療機関が権限の設定（REQ-701）で他の職種に `billing.operate` を与えることは止めない（`PhysicianOnlyOperations` のような固定の扱いは要求にない）。
- 分離：別の医療機関の受付・送信・患者の ID は 404 で、存在しない ID と同じ本文（visit-flow.md 7）。

## 8. 相手の障害に、記録の確定と受付一覧が依存しないこと（REQ-501 の7）

依存しないことを、構造で次のように守る。

| 経路 | 守り |
| --- | --- |
| 記録の確定・下書き | Records は BillingLink を参照しない（依存の向き）。確定は部品を呼ばず、BillingLink の表にも触れない |
| 受付一覧・受付1件 | `IEncounterBillingStatusSource` は台帳を読むだけで部品を呼ばない（6.4）。台帳の読み取りは一覧と同じトランザクションの1回の照会 |
| 送信・照会・送り直しの最中 | 呼び出しの間は DB の接続もロックも持たない（3.3、6.0）。受付の行のロックはトランザクション1・2の短い間だけ |
| 接続のプール | 呼び出しが重なっても接続を使い切らない（3.3）。11.1 の B-17 で、プールの上限より多い送信を相手で止めた状態で、確定と一覧が通ることを確かめる |
| 起動 | 起動時に相手へつながない（相手が止まっていても起動する）。部品の登録がないことだけは起動を止める（visit-flow.md 7.4） |
| 部品の不具合 | 例外は `unknown` に読み替え、要求の外へ漏らさない（6.0 の4）。送信の要求は 200 か 409 か 503 で終わる |

## 9. ログに本文を出さないこと（REQ-501 の6）

visit-flow.md 9.3 のとおり（出すのは相関ID・操作の種類・送信と試行のID・結果の分類と不明の原因だけ）。#246 での守り方：

1. **型で伏せる**：`ExternalPatientNumber` の `ToString()` は値を出さない（`ExternalPatientNumber(***)`）。`ReceiptVisitSubmission`・`ReceiptVisitQuery`・結果の型は `PrintMembers` を上書きし、`SubmissionId`・`AttemptNumber`・結果の分類だけを出す。うっかり `{Object}` でログに渡しても値が出ない。
2. **書き方**：ログは `LoggerMessage`（ソース生成）で、引数を ID と分類の型に限る。`{@…}`（構造ごとの書き出し）を使わない。例外は型の名前だけを出し、`Message`・`ToString()`・`InnerException` を出さない（部品の例外の文言に相手の応答が入りうる）。
3. **例外の文言**：BillingLink と模擬の相手が投げる例外の文言に、患者番号・送った値を入れない。
4. **DB と HTTP の部品**：EF Core の `EnableSensitiveDataLogging` を使わない（既に使っていない。パラメーターの値はログに出ない）。M4 の HTTP の部品では `IHttpClientFactory` の既定のログ（送る先の URI に患者番号が入りうる）を止めるか伏せる（visit-flow.md 9.3）。M2.5 は HTTP の部品がないので、この点は M4 の受入条件に送る（13節の3）。
5. **問題の応答**：ProblemDetails に要求の値を写さない（visit-flow.md 7）。
6. **監査**：監査の出来事は患者ID・対象のIDだけ（`AuditEvent` は本文を入れる項目を持たない）。

試験：ログを全カテゴリ・`Trace` まで集める試験用のロガーを入れたアプリで、送信・照会・送り直し・対応づけの全経路（故障の値を含む）を通し、集めたログの生の文字列に、使った患者番号（単語の境で照らす。`\b99001\b` など。GUID の区切りの中に偶然現れても単語にならない。故障の値でない経路は `ZQ7731X` のような見分けやすい英数字を使う）と相手の識別子が出ないことを確かめる。型の `ToString()` が値を出さないことも別に確かめる（11.1 の B-14・B-15）。

## 10. 模擬の相手（`Zero.ReceiptSystem.Mock`）と振る舞いの台本

### 10.1 相手としての振る舞い（visit-flow.md 7.5 に足すもの）

- 記憶は医療機関ごとに分ける。キーは「患者番号・診療日・診療科」で、値は受け付けた来院（ZERO の受付ID・担当医・来院の種類・確定した記録の件数・相手の識別子）。医療機関ごとに錠を持ち、同時の呼び出しでも記憶が壊れない。
- 相手の識別子は `yyyyMMdd-NNNNN`（診療日と、医療機関・診療日ごとの通し番号5桁）。ORCA の「受付日 + 受付ID」（`orca-weborca-api.md` 2.8節）に形を寄せる。
- 同じキーの二つ目の送信は、二重登録の疑いとして `Unknown(DuplicateSuspected, "16")` を返す（ORCA のエラー16 に倣う）。
- `FinalizedRecordCount` が 0 の送信は `Rejected("E01")`（visit-flow.md 7.5）。
- 照会は、記憶にキーがあれば `Found(相手の識別子)`、なければ `NotFound`。
  - M3（#428、BL-2。billing-link-m3.md 5節）：`Found` は相手の受付の医師・診療科・受付時刻（`ReceiptVisitFacts`）を持つ。照会に相手の識別子（`KnownRef`）があれば、問い合わせた医療機関の取り消されていない受付の中だけでそれを探し（なければ `NotFound`）、その受付が別の患者・診療日のものなら `Unknown(AmbiguousMatch)` を返す。識別子がなければ鍵で探し、1件ならそれ、複数なら受付時刻で1件に絞り、絞れなければ `Unknown(AmbiguousMatch)`。
  - M3（#428）：医師コード・診療科は、医療機関ごとに知るものだけを受け付ける。医師コードのない送信は `Rejected("03")`、知らない診療科は `Rejected("13")`、知らない医師コードは `Rejected("14")`（ORCA のエラーに倣う。#275 の報告 3節、ADR-0035）。10.2 の故障の値はこの確かめより先に起きる。知る符号は、試験の工場が医療機関ごとに入れ、開発の環境（Development・LocalCompose）の組み立てが、開発の初期データ（`--seed-dev-data`）の対応表と同じ符号を、どの医療機関でも知るものとして入れる（初期データの命令は別のプロセスでアプリの起動の後に走るため）。試験の環境（Testing）の組み立ては何も入れない。
  - M3（#428）：二重登録の確かめ（16）は、同じ鍵の、取り消されていない・会計前・同じ保険組合せの受付だけを数える（ORCA に倣う。#275 の報告 2.4 の #4・d3）。`ListVisitsAsync` は、問い合わせた医療機関のその日の取り消されていない受付（ZERO の送信・レセコンの側で作った受付・会計済みの受付を含む）を、識別子の順に返す。
- 試験のコードからだけ使える次のものを持つ（HTTP の API にしない）：
  - `Received(TenantId)`：その医療機関で、ZERO の送信として受け付けた来院の一覧の写し（診療日・通し番号の順）。レセコンの側で作った受付と、故障で置いた受付は含めない（「模擬の相手に送信が届いたか」を数えるため）。レセコンの側で取り消した受付は、届いた記録として残す
  - `PendingCalls(TenantId)`：その医療機関で、今、取り消しの合図を待って止まっている呼び出しの数（B-17 が「止めている呼び出しがプールの上限を超えた」ことを試験の中で確かめるため）
  - `Reset(TenantId)`：その医療機関の記憶（受付・届いた来院・故障の場面）と「1回目」の数だけを空にする（知る符号は残す。#428）。全体を空にする `Reset()` は作らない（試験の工場を複数の試験の型で共有すると、並行に走るほかの試験の記憶と数を消し、「模擬の相手に1件だけ」がたまたま通る・故障の経路を通らずに通る、が起きるため）。試験は試験ごとに新しい医療機関を作って使い、同じ医療機関を並行の試験で共有しない。PR #282 の code の推奨7・臨床安全の推奨3。
- 呼び出しの取り消しの合図に従う（待つ振る舞いは `Task.Delay(…, cancellationToken)` で行い、合図で `OperationCanceledException` を投げる）。

### 10.2 故障の起こし方（visit-flow.md 7.5 の表を置き換える）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

故障は、レセコンの患者番号の決まった値で起こす（制御用の API は作らない。visit-flow.md 3.4）。「1回目」は**医療機関・患者番号・操作の種類（送信か照会か）ごと**に記憶の中で数え、2回目からは故障のない振る舞いになる（送信と照会を1つの数にすると、`99007` の照会が2回目の呼び出しになってすぐ見つかり、B-05 の「照会も不明」を通らない。PR #282 の code の推奨1）。「いつも」の値は数えない。値は架空のデータにだけ使う。

レセコンの患者番号は医療機関の中で一人にしか付けられず（`UNIQUE (tenant_id, external_patient_number)`）、同じ患者の同じ日・同じ診療科の2つ目の送信も止まる（visit-flow.md 6.5 の手順5）。このため1つの番号の故障は、1つの医療機関で1件の送信にしか使えない。何件も同時に止める・何度でも失敗させる試験（B-17・B-18）と手で動かす確かめ（11.2 の「相手が落ちている間」）のために、**範囲で決めた「いつも」の値**を置く（`99010`〜`99019`、`99020`〜`99029`。範囲の中の番号を患者ごとに変えれば、同じ医療機関で何件でも作れる）。PR #282 の code・臨床安全の必須1。

| 患者番号 | 送信の振る舞い | 照会の振る舞い | 確かめたいこと |
| --- | --- | --- | --- |
| `99001` | 1回目：記憶に残してから、取り消しの合図まで応答しない（BillingLink の上限で `timeout`） | ふつう（見つかる） | 届いたのに応答がない → 不明 → 照会で受理。二重に登録しない |
| `99002` | 1回目：記憶に残さず、取り消しの合図まで応答しない | ふつう（見つからない） | 届いていない → 不明 → 照会で未送信 → 送り直しで受理 |
| `99003` | いつも `Rejected("E99")` | ふつう | 拒否と符号 |
| `99004` | 1回目：`NotDelivered` | ふつう | 未送信（前回届かなかった）→ 送り直しで受理 |
| `99005` | 1回目：`OtherTerminalInUse("90")` | ふつう | 拒否（他端末使用中）→ 送り直しで受理 |
| `99006` | 1回目：記憶に残さず、例外を投げる（文言に値を入れない） | ふつう | 部品の不具合 → 不明（`adapter_fault`）。ログに例外の文言が出ない |
| `99007` | 1回目：記憶に残してから、すぐ `Unknown(Timeout)` を返す | 1回目：`Unknown(Timeout)`。2回目から見つかる | 照会も不明 → もう一度照会して受理。不明の間は送り直せない |
| `99008` | 1回目：`AuthFailure` | ふつう | 拒否（認証の失敗）→ 送り直しで受理 |
| `99009` | いつも `Rejected("E10")`（相手にその患者番号の患者がいない） | いつも `NotFound` | 相手に患者がいない番号（ORCA では患者の登録が先に要る。#275 で確かめる） |
| `99010`〜`99019` | いつも：記憶に残さず、取り消しの合図まで応答しない（止まっている間は `PendingCalls` に数える） | いつも：取り消しの合図まで応答しない | 相手が落ちている（応答しない）間も、確定と一覧が動く。止まる呼び出しを何件でも作れる（B-17・B-18、11.2） |
| `99020`〜`99029` | いつも：`NotDelivered`（記憶に残さない） | いつも `NotFound` | 相手につながらない状態が続く間も、確定と一覧が動く。送り直しても未送信のまま（B-18） |
| 上記以外 | 受け付ける（`Accepted`） | ふつう | ― |

**M3 で足した故障（#428、BL-2。billing-link-m3.md 9節・7.1）**：患者番号の決まった値でなく、模擬の相手の試験用の手段 `MockReceiptSystemControl`（`src/Zero.ReceiptSystem.Mock/`。DI に登録しない型で、製品の HTTP の口にしない）の `Arrange(医療機関, 故障, 診療日, 診療科)` が、医療機関ごとに患者番号（`M` で始まる英数字。上の値と重ならない）を割り当てて起こす。会計済みの受付のように「送る前の一覧に前からある受付」が要る場面は、患者番号の値だけでは起こせない（一覧は日で引く）ため。

| 故障（`MockReceiptFault`） | 送信の振る舞い | 照会・一覧の振る舞い | 確かめたいこと |
| --- | --- | --- | --- |
| `DifferentVisitAlreadyThere`（相手に別の内容の受付がすでにある） | いつも `Unknown(DuplicateSuspected, "16")`（受け付けない） | 照会はいつも、別の医師（`Z9428`）・別の受付時刻（07:07。送信・照会の受付時刻が 07:07 の分なら 07:08。#1094）の受付を返す（送る前でも）。一覧には、最初の送信（16）の前は出さず、最初の送信から以後は出す（一覧の後・送信の前にできた受付を模す） | M3B-04：16 →「不明」→ 照会 →「相違」。送り直しは送る前の確かめで 409 |
| `FoundFactsMissing`（`Found` の項目が欠ける） | ふつう（受理） | 照会・一覧で、医師・受付時刻を `null` で返す | M3B-05：比べられない項目は「相違」 |
| `BilledVisitAlreadyThere`（同じ患者・日・診療科の会計済みの受付がある） | 受理（16 にしない） | 一覧に相手の受付として出る（送る前から） | M3B-11：送る前の確かめで 409 |
| `OtherInsuranceCombinationVisitAlreadyThere`（保険組合せの違う受付がある） | 受理（16 にしない） | 同上 | M3B-11 |
| `PatientIdentityMissing`（レセコンの受付の患者の識別情報が欠ける） | （その鍵に受付があるので16） | 一覧の行の識別情報が `null` | M3B-12：`not_comparable` |
| `PatientKanaOutsideZeroRules`（氏名カナが ZERO の規則に外れる） | （同上） | 一覧の行の氏名カナが半角カナ（模擬はそのまま返す。境目の検証は BL-3 で置く）。生年月日はある。一覧全体は `Listed` のまま | M3B-12：その行は落ちず `not_comparable` |
| `MedicalDataStoredThenTimeout`（#430。billing-medical-data.md 5.2 の (a)） | 中途データの1回目：記憶に残してから `Unknown(Timeout)` | `FindMedicalDataAsync` で見つかる（登録の時刻は試行の中） | MD-07：不明 → 照会 → 受理 |
| `MedicalDataLostTimeout`（(b)） | 中途データの1回目：記憶に残さず `Unknown(Timeout)`。2回目から受理 | 見つからない | MD-07：不明 → 照会で見つからない → 送り直して受理 |
| `MedicalDataAcceptedWithWarning`（(c)） | 中途データを `AcceptedWithWarning`（符号 `W01`） | ふつう | MD-09・MD-11 |
| `MedicalDataPartialDrugsOnly`（(d)） | 中途データを記憶に残して `Partial(Drugs)`（ORCA の結果 21 の形） | ふつう | MD-08 |
| `MedicalDataPartialDiseasesOnly`（(d)。#467、BL-4b） | 中途データを記憶に残して `Partial(Diseases)`（病名だけ残る。ORCA の結果 20 の形） | ふつう | #467 の `BL4b_AC4_…partial…`：状態 `partial`・`partialRegistered = ["diseases"]` で送り直さない |
| `VisitAcceptedWithWarning`（(e)） | 来院の送信を記憶に残して `AcceptedWithWarning`（符号 `K2`。ORCA の acceptmodv2 01 の形） | ふつう | MD-09：警告つき受理でも結び付けができ、中途データを送れる |
| `AwaitingBillingMarkUnknown`（(f)） | ふつう | ― （`MarkAwaitingBillingAsync` の1回目が `Unknown(Timeout)`。2回目から付く） | MD-11：印が付かなくても受理のまま、付け直せる |

同じ手段の型に、知る符号を入れる（`Know`・`KnowForEveryTenant`）、同じ鍵に受付時刻の違う2つの受付を作る（`AddTwoVisitsOnSameKey`。M3B-06）、レセコンの側で受付を作る（`CreateReceiptSideVisit`。持ち主が `receipt_system` の試験用。BL-3）、レセコンの側を直す（`FixReceiptSide`。M3B-04）、レセコンの側で受付を取り消す（`CancelReceiptSide`）を置く。製品のコードでこの型を使ってよいのは、開発の環境の組み立て（`KnowForEveryTenant` だけ）で、試験 `Issue428ControlUsageTests` がソースで見る。警告つきの成功（`K1`〜`K3`）は模擬に足さない（#275 の報告 3節。BL-4 で ORCA の見本を読んで確かめる）。#430（BL-4）で、中途データの試験の手段（`PlaceMedicalData`・`MarkMedicalDataBilled`・`FailMedicalDataList`・`RestoreMedicalDataList`）を同じ型に足し、上の表の (a)〜(f) を `Arrange` の故障に足した（billing-medical-data.md 5.2）。中途データの模擬の振る舞い（エラー80 を `Unknown(DuplicateSuspected, "80")`、明細が空の送信を `Rejected("E02")`、会計済みの削除を `Rejected("E31")`）は `MockMedicalData.cs` にある。

visit-flow.md 7.5 からの変更：`99001`・`99002` を「すぐ `Unknown(Timeout)` を返す」から「本当に応答しない」に変える（BillingLink の上限と読み替えの経路を通すため。すぐ返す形は `99007` に残す）。`99006`〜`99009` と、範囲の `99010`〜`99029` を足す。

### 10.3 振る舞いの台本（契約の試験）

> ADR-0035（#423。レセコンの受付の持ち主、受付の結び付け、照会の内容の比べ）で M3 に変えるところは `docs/specs/billing-link-m3.md`（変えたところの一覧は同 10節）。

`tests/Zero.Api.Tests/BillingLink/ReceiptSystemContract/` に、`IReceiptSystemAdapter` を作る工場を抽象にした試験の型 `ReceiptSystemAdapterContract` を置く。台本は部品の口の高さで書き、DB も ZERO のアプリも使わない。模擬の相手の派生の型が全部を通す。

台本は2つの組に分ける。

**組C（どの相手にも成り立つはずのもの。第三者の実装に当てる）**

| 番号 | 台本 | 期待（模擬の相手） |
| --- | --- | --- |
| C1 | 新しい患者番号・診療日・診療科で送る | `Accepted`、相手の識別子が形に合う |
| C2 | C1 の後に同じキーで照会する | `Found`、C1 と同じ相手の識別子 |
| C3 | 送っていないキーで照会する | `NotFound` |
| C4 | C1 と同じキーでもう一度送る | 受理にならない（模擬は `Unknown(DuplicateSuspected, "16")`）。その後の照会は C1 と同じ1件だけを指す |
| C5 | 同じ患者・同じ日の別の診療科で送る | `Accepted`、C1 と別の相手の識別子 |
| C6 | 同じ患者・別の日・同じ診療科で送る | `Accepted` |
| C7 | 相手にいない患者番号で送る | 受理にならない（模擬は `99009` で `Rejected("E10")`） |
| C8 | 確定した記録の件数 0 で送る | 模擬は `Rejected("E01")`。第三者の実装はこの項目を持たないことがある（10.4） |
| C9 | 送信・照会の呼び出しの途中で取り消しの合図を出す | 合図から短い猶予（台本の設定。模擬は1秒）のうちに、`OperationCanceledException` か決まった結果で戻る。合図の後に相手へ新しく送り始めない（部品の側の作り：合図を確かめてから送る、送る呼び出しに合図を渡す）。M4 の部品と #275 の研究用の部品にも当てる。合図に従わない部品は 6.0 の3 の守りがあっても後ろで送り続けうるため（HZ-107）。止まる相手を作れない第三者の実装では、送る前に合図を出した場合（「合図の後に送り始めない」）だけを当てる。PR #282 の code の推奨5・臨床安全の推奨2 |
| C10 | 同じ鍵に受付時刻の違う2つの受付があるとき、受付時刻で照会する・相手の識別子で照会する・どちらの時刻にも合わない時刻で照会する（M3。#428） | 受付時刻・識別子の受付を指す。合わなければどちらかを `Found` にしない（模擬は `Unknown(AmbiguousMatch)`） |
| C11 | 医師コードのない送信・相手が知らない医師コード・知らない診療科の送信（M3。#428） | 受理にならず、相手に何も残らない（模擬は `Rejected("03")`・`("14")`・`("13")`）。知る符号の送信は受理され、照会が医師・診療科・受付時刻を返す |
| C12 | 一覧（`ListVisitsAsync`）と識別子の照会は、問い合わせた医療機関の受付だけを見る（M3。#428。billing-link-m3.md 5節） | 別の医療機関の受付を一覧に返さず、別の医療機関にだけある識別子の照会は `Found` にならない。別の日の一覧に出ない |

**組F（模擬の相手だけが起こせる故障）**：10.2 の `99001`〜`99029` の各行を、部品の口の高さで確かめる（1回目だけの故障を送信と照会で別に数えること、「いつも」の値が何度でも同じ故障になること、`PendingCalls` の数、`Reset(TenantId)` がほかの医療機関の記憶と数を消さないこと、医療機関ごとの記憶の分離）。止まる値での取り消しの合図は C9 で確かめる。

台本の期待は「受理になる・ならない」「照会が同じ1件を指す」のように、相手ごとに違ってよい細部（符号、識別子の形）を縛らない書き方にし、模擬の相手の細部は派生の型の側で確かめる。こうすると、#275 が第三者の実装に組C を当てたとき、落ちた台本がそのまま「模擬とのずれ」になる。

### 10.4 #275 で確かめたいずれの候補

> #275 で確かめ済み（`docs/research/weborca-mock-comparison.md` 2.4節）。結果を当てた直しは `docs/specs/billing-link-m3.md`（ADR-0035）：二重登録の鍵と2つ目の受付は 6.3、医師コード・診療科は 4.1・6.1（BL-1）、照会の方法は 5節・6.2（受付時刻と受付の識別子で絞る）、相手にいない患者は ORCA でもエラー10（模擬の `99009` の考え方のまま）、確定した記録の件数は ORCA にない（ZERO 側の 409 だけが守る）、応答の時間は未測定（billing-link-m3.md 11節の5）。下の表は #275 の前の記述として残す。

模擬の相手は、ORCA の調査（`orca-weborca-api.md`）から推した振る舞いで、次の点は第三者の実装に当てるまで分からない。#275 が WebORCA オンプレ版を選んだときに、組C の結果と一緒に確かめる（FHIR サーバーを選んだときは会計連携の比べは次の機会になる。そのときはこの表を M3 の会計連携の設計の未決事項に送る）。

| 候補 | 模擬の今の振る舞い | ORCA の資料から分かっていること |
| --- | --- | --- |
| 二重登録の鍵 | 患者番号・診療日・診療科 | 受付登録のエラー16は「同じ診療科・保険組合せ」（2.8節）。保険を送らない M2.5 の送信を ORCA がどう扱うかは不明 |
| 受付に要る項目 | 患者番号・診療日・診療科・来院の種類があれば受け付ける | `acceptmodv2` は医師コード（`Physician_Code`）・保険組合せを求めうる。`physician_code` が NULL の送信が受け付けられるか |
| 照会の方法 | キーで1件を引く | `acceptlstv2` は受付日・区分での一覧で、患者・診療科で絞るのは ZERO の部品の側になる |
| 相手にいない患者 | `99009` だけ拒む | ORCA は患者の登録が先に要る。どの符号で返るか |
| 確定した記録の件数 | 0 なら拒む | ORCA の受付にこの項目はない。M4 の部品は送らない（REQ-501 の1 の守りは ZERO 側の 409 `no-finalized-record` だけになる） |
| 応答の時間 | 故障の値のほかは即時 | 上限30秒が妥当か |

送った要求と応答の見本（架空のデータ）は #275 が残す（置き場所は #275 で決める。製品の試験から使い回すのは M4 の ORCA の部品の試験）。模擬を直す必要が分かったら、#275 の報告から別のチケットにする（#275 の受入条件のとおり、製品の連携先は切り替えない）。

### 10.5 登録と環境

- `BillingLink:Adapter` が `mock` のときだけ模擬の相手を登録する（visit-flow.md 7.4。Development・Testing・LocalCompose だけ。それ以外の環境では起動を止める。設定がなければ起動を止める）。
- 値は `appsettings.Development.json`、`deploy/compose.yaml` の app の環境変数（`BillingLink__Adapter: mock`）、試験の工場（`ZeroApiFactory`）で入れる。`appsettings.json`（全環境の既定）には入れない。
- 「起動を止める」分岐（設定がない、mock を許さない環境、上限の値が範囲の外）は分岐ごとに試験を置く（lessons #171）。

## 11. どう確かめるか

### 11.1 自動の試験

visit-flow.md 11.1 の「#246（会計連携）」と「共通」の項目はすべて置く。加えて、この設計メモで足したものを置く。番号は受入テストの名前と `Trait` の手がかり（名前は要求の番号に合わせる）。

| 番号 | 確かめること | 受入条件 |
| --- | --- | --- |
| B-01 | 送信の行の内容（受付ID・患者・患者番号・診療日・診療科の符号・担当医・来院の種類・確定した記録の件数）と、模擬の相手が受け取った値が、受付と対応の値と一致する。要求の本文に余計な項目（`serviceDate` など）を入れても使われない | REQ-501 の1 |
| B-02 | 医師・看護師は送信・照会・送り直し・対応づけが 403（拒否の記録が残る）。医事職員はできる。`billing.operate.view` で台帳を読める | 送信は医事職員の操作 |
| B-03 | 確定した記録のない受付（受付済み・診察中）の送信が 409 `no-finalized-record` で、台帳にも模擬の相手にも何も残らない | REQ-501 の1 |
| B-04 | 6.4 の表の各行（`send`/`inquire` × 結果 × 期限の前後）で、受付一覧の行と `state` が同じ値 | REQ-502 の1・2 |
| B-04b | 同じ患者・同じ日・同じ診療科の2つの受付で、1つ目を送った後、2つ目の行は `not_submitted` で `sameDayVisitSubmittedElsewhere = true`（一覧と `state` の両方）。1つ目の送信がない間、別の患者の同じ日・同じ診療科の送信があるとき、別の診療科の送信があるときは false。true のとき `previousAttemptNotDelivered` は false | REQ-502 の1、HZ-107（visit-flow.md 13節の10） |
| B-05 | `99007`：送信が不明 → 照会も不明 → 不明の間の送り直しは 409 `inquiry-required` → もう一度の照会で受理。模擬の相手に1件だけ | REQ-503 の3・5 |
| B-06 | `99001`：送信は上限の時間で終わり、結果は `unknown`（`timeout`）。照会で受理、模擬の相手に1件 | REQ-503 の3・5 |
| B-07 | `99002`：不明 → 照会で未送信（前回届かなかった）→ 送り直しで受理、模擬の相手に1件 | REQ-503 の3・5 |
| B-08 | `99006`：結果は `unknown`（`adapter_fault`）。例外の文言がログにも応答にも出ない | REQ-503 の1、REQ-501 の6 |
| B-09 | `99008`：拒否（認証の失敗）→ 送り直しで受理 | REQ-503 の1 |
| B-10 | 送り直しの拒否の符号（6.3 の表の各行）と、照会の拒否の符号（6.2 の手順4）。拒否で試行が増えない | REQ-503 の3 |
| B-11 | 同じ `attemptKey` の照会を同時に2つ送ると試行は1つで、両方が同じ状態を返す。同じ鍵で照会と送り直しを混ぜると 409 `attempt-key-reused` | REQ-503 の5 |
| B-12 | トランザクション1のコミットの結果が分からない（試験で作業の単位に失敗を差し込む）と、部品は呼ばれず 503。同じ鍵の送り直しは試行を足さずに状態を返し、期限の後に不明 → 照会 → 未送信 → 送り直しで受理 | REQ-503 の3、ADR-0012 |
| B-13 | トランザクション2を失敗させると 503 `attempt-result-not-recorded`。試行は結果なしで残り、期限の後に不明（visit-flow.md 11.1 の項目を、応答の符号まで確かめる） | REQ-503 の6 |
| B-14 | 9節のログの試験（全経路・全カテゴリ・`Trace`。患者番号は単語の境で照らす）。経路には拒む経路を含める：形に合わない患者番号（`ZQ7731X!`、末尾に改行のある `ZQ7731X\n`）で対応づけると 400 になり、応答の本文と集めたログのどちらにも `ZQ7731X` が出ない（JSON の読み取りの失敗・引数の読み取りの失敗のログに入力が混ざらないこと。PR #282 の security の推奨3） | REQ-501 の6 |
| B-15 | `ToString()` に値が出ない：`ExternalPatientNumber`・`ExternalVisitRef`・`ReceiptVisitSubmission`・`ReceiptVisitQuery` と、結果の派生の型を一つずつ（`Accepted`・`Rejected`・`AuthFailure`・`OtherTerminalInUse`・`NotDelivered`・`Unknown`・`Found`・`NotFound`）。患者番号・診療科の符号・相手の識別子が出ない（派生の型の一覧は、`ReceiptSubmitOutcome`・`ReceiptInquiryOutcome` を継ぐ型をリフレクションで集め、試験の一覧と一致することも確かめる。派生を足したのに試験に足し忘れると落ちる）。あわせて値の型の境：末尾に改行のある値（`"ZQ7731X\n"`、`"20261204-00001\n"`）を値の型が拒み、`POST …/receipt-system-link` が 400、部品の戻り値の検証で `malformed_response` になる（4.2。PR #282 の security の推奨1・2） | REQ-501 の6 |
| B-16 | 要求を途中で切っても（試験のクライアントが中断する）、呼び出しは最後まで行われ、結果が台帳に残る（6.0 の2） | REQ-503 の6 |
| B-17 | 接続のプールの上限を小さくした構成（`Maximum Pool Size=4`。既存の `AuthTenantAndPoolTests` と同じ形）と、部品の上限を試験の待ちより十分長くした構成（`BillingLink:AdapterTimeout` を例えば10秒）で、1つの医療機関に患者を上限＋1人（5人）作り、それぞれに `99010`〜`99014` を対応づけ、受付を作って記録を確定し、5件の送信を同時に始める。`MockReceiptSystem.PendingCalls(その医療機関)` が 5 になるまで待ち（上限つき。来なければ試験を落とす）、その間に、別の受付の記録の確定と受付一覧の読み取りが成功することを確かめる。判定は「確定と一覧が終わった後にも `PendingCalls` が 5 のまま（止めている送信がまだ終わっていない）」で行い、ミリ秒の閾値にしない（lessons #204）。止めている呼び出しがプールの上限を超えたことを試験の中で確かめるので、止まる呼び出しが1件のまま通ることはない。最後に送信は部品の上限で `unknown`（`timeout`）になって終わる | REQ-501 の7 |
| B-18 | 相手が続けて失敗する間も動く：(1) `99020` の患者で送信 → 未送信（前回届かなかった）→ 送り直し → また未送信、を2回くり返す間に、別の受付の記録の確定と受付一覧の読み取りが成功し、模擬の相手の `Received` は0件。(2) `99010` の患者の送信が止まっている間（`PendingCalls` が1）、受付一覧はその受付を `sending` と返し、別の受付の確定が成功する。止まった送信が `unknown` になった後の照会も止まり、`unknown` のまま（照会も相手が落ちている間は分からない）で、その間も確定と一覧が成功する。(2) は部品の上限を数秒（例：5秒）にした構成で行い、判定は B-17 と同じく「確定と一覧が終わった後にも `PendingCalls` が1のまま」で行う（visit-flow.md 11.1 の項目に、応答しない形を足す） | REQ-501 の7 |
| B-19 | 所有者の接続で、結果の表に試行の種類と合わない組（`send` に `found`、`inquire` に `accepted`）、`mode` を試行と違う値にした行、`accepted` で相手の識別子なし、`unknown` で原因なし、を入れるとそれぞれ拒まれる（SQLSTATE は制約の順を確かめてから。lessons 2026-12-04） | REQ-502 の2、HZ-107 |
| B-20 | `zero_app` の接続で5つの表の UPDATE・DELETE・TRUNCATE が拒まれる。`DatabasePrivilegeRules` と起動時の確かめに5つの表が入っている | REQ-501 の4 |
| B-21 | `IEncounterBillingStatusSource` の登録が BillingLink の型で、`NothingSubmittedYet` が残っていない（visit-flow.md 12節） | REQ-502 の1 |
| B-22 | 時間の上限：`started_at` から上限までの残りで切ること。試行の行を足してからコミットまでの間に上限を超える待ちを入れた送信（別の接続で監査の連鎖の末尾のロックを持ち、コミットの直前の監査の書き込みを待たせる。ADR-0012）は、部品を呼ばずに `unknown`（`timeout`）になる（模擬の相手の受け取りが0件）。呼んだ送信の結果の時刻が `started_at` + 部品の上限を超えない。**時間の組み立て**：「部品の上限 < 待ち < 作業の単位のロックの待ちの上限（`UnitOfWork.LockTimeout` = 5秒）」に収める。例：部品の上限を1秒、ロックを持つ時間を2.5秒にする。待ちがロックの待ちの上限を超えると、送信の側が 55P03 で止まって 503 になり、上限の切り方の試験として成り立たない（PR #282 の code の推奨3）。`LockTimeout` を変えたときにこの試験が意味を失わないよう、試験は待ちの時間を `LockTimeout` から計算し、組み立ての不等式を試験の始めに確かめる | REQ-503 の3 |
| B-25 | 部品が取り消しの合図に従わない場合（試験だけの部品で、合図を無視して上限より長く待つ）も、送信の要求は部品の上限＋短い猶予のうちに `unknown`（`timeout`）で終わり、警告のログ（分類だけ）が1件出る（6.0 の3 の `WaitAsync`） | REQ-503 の3、REQ-501 の7 |
| B-23 | 起動を止める分岐（`BillingLink:Adapter` がない、Production で `mock`、上限が範囲の外）をそれぞれ | 7.4（visit-flow.md） |
| B-24 | 振る舞いの台本の組C・組F を模擬の相手で通す（10.3） | REQ-503 の5、#275 の準備 |

並行の試験（B-11、visit-flow.md 11.1 の「2人の医事職員が同時に送っても送信は1つ」など）は、守りを外す変異（受付のロックを外す、一意制約を外す）で落ちることを、出す前に確かめる（lessons #153・#188）。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動し、`dev-clerk` で患者を登録して受付を作り、`dev-doctor` で記録を確定し、`dev-clerk` で画面Bを開いて患者番号を対応づけ、送信する。受付一覧の連携の列が「受理」になる。
- 患者番号 `99001` の患者で送り、画面が約30秒「送信しています」を出した後「不明」になり、［照会する］で「受理」になる。
- 「相手が落ちている間」：患者番号 `99010`〜`99012` の3人の患者で続けて送り（3件が止まる）、その間に別のタブで `dev-doctor` が別の受付の記録を確定でき、受付一覧が読めることを見る。止まった送信は約30秒後に「不明」になり、照会しても「不明」のまま（相手が落ちている）。
- 同じ患者・同じ日・同じ診療科の2つ目の受付を作り、1つ目を送った後、受付一覧で2つ目の行が印（画面の文言は画面設計担当の節のとおり）付きで出ることを見る。
- `99002`（照会で未送信 → 送り直し）、`99003`（拒否と符号）、`99007`（照会も不明）を画面で通す。
- 通した後に `scripts/dev-app.sh` のアプリのログを読み、患者番号・診療科の符号が出ていないことを見る。
- `scripts/dev-app.sh psql` で台帳の3つの表を見て、試行の番号・時刻・結果・不明の原因が残っていること、台帳の行を `zero_app` で UPDATE できないことを見る。
- 1366×768 と 1920×1080 で画面Bを開く（visit-flow.md 14.15）。

## 12. visit-flow.md から変えるところ

この設計メモで visit-flow.md を変える点は次だけ。visit-flow.md の該当の節に、この設計メモを指す1行を足した。

| visit-flow.md の箇所 | 変えること | 理由 |
| --- | --- | --- |
| 5.3 `submission_attempt.started_at`、9.2 | 既定を `now()` から `clock_timestamp()` に。上限の切り方を 3.4 の B に | 9.2 が #246 に任せた主張（期限を過ぎた試行の呼び出しは必ず終わっている）を守るため |
| 5.3 `submission_attempt_result` | `mode`・`unknown_cause` の列と組の CHECK を足す（5.2） | 3.6 |
| 6.6 送り直しの拒否 | 「409」を `inquiry-required`・`submission-in-progress`・`already-accepted` に分ける | 画面が出し分けるため |
| 7.3 | 503 `attempt-result-not-recorded`、409 `attempt-key-reused`、`unknownCause` を足す。送信の成功は 200 | 6.0・6.1 |
| 7.4 | 入力の素の値を型に（4.2） | visit-flow.md 4.2 が #246 に任せた |
| 7.5 | 故障の表を 10.2 に置き換える。相手の識別子の形を決める。`Reset()` を `Reset(TenantId)` に、`PendingCalls(TenantId)` を足す | 10.1・10.2 |
| 4.2 `IEncounterBillingStatusSource`・`BillingLinkStatusView`、7.1・7.3 | `GetStatusesAsync` の入力を `IReadOnlyCollection<EncounterSummary>` に。`BillingLinkStatusView` に `SameDayVisitSubmittedElsewhere` を、受付一覧の行と `state` に `sameDayVisitSubmittedElsewhere` を足す | 6.4。visit-flow.md 13節の10 のうち一覧で見分けられない点を #246 で扱うため |

## 13. 未決事項

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 送信を背景の処理に移すか | M2.5 は要求の中で待つ（3.1）。M3 の自動の再送（visit-flow.md 13節の6）で背景の処理を作るときに決め直す。→ #434 で決めた：職員の送信は要求の中で待つまま。背景の処理（自動の送り直し・確定と同時の送信）は同じ手順の中心を使う（ADR-0038、`docs/specs/billing-automation.md` 6.1） |
| 2 | 部品の上限30秒は妥当か | 仮の値。#275 では応答の時間を測っていない。M4 の実接続で見直す（`docs/specs/billing-link-m3.md` 11節の5） |
| 3 | HTTP の部品の既定のログを伏せること | M2.5 は HTTP の部品がない。M4 の ORCA の部品の受入条件に入れる（9節の4）。→ `docs/specs/orca-adapter.md` 3.3・7.1 |
| 4 | 振る舞いの台本を第三者の実装に当てる走らせ方 | #275 で決める。CI の試験に「環境変数がなければ飛ばす」形を足さない（関門を弱めない。lessons 2026-12-04）。研究用の部品と走らせ方は製品・CI の外に置く |
| 5 | 期限を過ぎてから書かれた古い試行の結果の扱い | 結果は残し、状態は最後の試行で決める（5.2）。古い試行が `accepted` で、新しい照会が `unknown` のときは「不明」のままで、もう一度の照会で受理になる。害は「照会が一回多い」だけなので、M2.5 ではこれ以上の扱いを作らない |
| 6 | `GET …/receipt-system-link` の閲覧の記録 | 患者番号は返すが識別情報は返さないので、閲覧の記録を通さない（7節）。M3 で患者の対応の閲覧が画面Bの外にも出るなら、そのときに見直す |
| 7 | visit-flow.md 13節の5・6・8・9・10・11 | visit-flow.md のまま（M3・M4）。ただし 13節の10 のうち「2つ目の受付が一覧で普通の未送信と見分けられない」点は #246 で扱う（6.4 の印。画面の文言は画面設計担当） |
| 8 | **本番前（M4 の実接続の部品の受入条件）**：部品が取り消しの合図に従うこと | どの部品も 10.3 の C9 を通すことを、M4 の部品の受入条件にする。BillingLink の側の `WaitAsync` と警告のログ（6.0 の3、B-25）は、従わない部品でも要求を止めないための守りで、後ろで送り続ける呼び出しを止めるものではない（HZ-107。PR #282 の code の推奨5・臨床安全の推奨2）。→ `docs/specs/orca-adapter.md` 7.1 |
| 9 | **本番前（M4）**：時間切れ・通信の途絶の「不明」の直後の照会 | 上限で取り消すとトランザクション2がすぐ `unknown` を書くので、試行の期限（上限＋30秒）を待たずに照会できる。模擬の相手（同じプロセス）では取り消した要求が後で処理されることはないが、実際の相手では取り消した要求が相手の側でまだ処理中のことがあり、照会が `not_found` を返した後に登録されると、二重の登録を止めるのは相手のエラー16だけになる（visit-flow.md 9.2 の注）。M4 の受入条件の候補：原因が `timeout`・`transport` の `unknown` は、`started_at` + 期限までは照会を 409（例：`inquiry-too-early`、今の状態と照会できる時刻を返す）にする。M2.5 では作らない（模擬の相手では起きず、作ると試験が期限まで待つことになる）。PR #282 の code の推奨4。→ 設計した：`docs/specs/orca-adapter.md` 5節 |
| 10 | **本番前（M4）**：レセコンの患者番号の同じさ | `^[0-9A-Za-z]{1,20}$` は、先頭のゼロの有無（`123` と `0000123`）と大文字・小文字の違いを別の番号として扱う。実際のレセコンで同じ患者を指すなら、ZERO の2人の患者が相手の1人に対応づき、一意の制約をすり抜ける（HZ-106）。#275 で WebORCA オンプレ版を選んだときに 10.4 の候補として確かめ、M4 の部品の受入条件で、番号を相手の正規の形に直して持つか（対応づけの時点で）を決める。PR #282 の臨床安全の推奨4。→ 設計した：`docs/specs/orca-adapter.md` 4.3（相手が照会で返した番号を持つ） |
| 11 | 呼ばずに `unknown` にした試行の原因 | 残りの時間がなく部品を呼ばなかった試行（3.4・6.0 の3）も原因は `timeout` で、呼んで時間切れになったものと台帳で見分けられない。医事職員の操作（照会してから）は変わらず、患者への害はないので見送る（PR #282 の臨床安全の推奨5。見送ってよいと付いたもの）。台帳を読む運用で要るとなったら、原因に `not_called` を足す（CHECK の値を足す移行） |
