# 抽出の読みをまとめる batch の口（本体の標準 API の読みの束。構造・データ・API）

- チケット：#417（この設計メモは実装のための設計。チケットは閉じない）
- 状態：v0.2（2026-12-08）
- リスク区分：A（同じプロセスの読みの口 `IFhirReadPort` と連携元の口 `IClinicalSource` の形、読みの監査の書き方を変えるため）
- 関連するADR：ADR-0002（モジュールの境界）、ADR-0003（FHIR は境界で変換）、ADR-0012（監査とトランザクション、連鎖のロック）、ADR-0015（医療機関の分離）、ADR-0027（診療支援層は本体を FHIR の口からだけ読む）、ADR-0033（標準 API の読みの置き場所・呼び方・認可）。この設計で **ADR-0034**（読みの束を「患者ごとの読みの並び」として足し、監査の単位を変えない）を足す
- 出発点：`docs/specs/fhir-read-api.md`（#308）の 8.1（監査の量）・12.2（測定）・13節（「抽出の読みをまとめる」）、取り込み済みの PR #414 の本文の測定と、そのセキュリティのレビューの推奨1・2（#415・#416）

## 1. 目的と利用場面

連携元を `zero`（本体）にした医療機関で、受診中断の抽出（`care-followup.md` 6.1）は、台帳の患者1人につき本体の口を3回（患者・予定・受診）呼ぶ。1回ごとに、新しいサービスのスコープ、トランザクション、職員の操作の確かめ、監査の連鎖のロックとコミットが付く（`fhir-read-api.md` 4.3）。PR #414 の測定（台帳 300人、架空）では1人あたり約13〜17ms で、抽出全体の読みの上限 10秒（`ExtractionService.SourceTimeout`）に対し、

- ふだんの負荷でも台帳が約600〜750人を超えると上限に届く。
- 機械が混んでいると 300人でも超える（3回中2回が 503・`source_failed`）。

超えると抽出全体が「連携元が読めない」になる。黙って漏れはしないが、作業の一覧が出ない状態が続くと、職員が連携元の設定を外す・手で回すなどの抜け道に流れる（#416）。

この設計は、抽出の読みを**患者ごとの読みの束**にまとめて、1回の口の呼び出しで多くの患者を読めるようにする。目標は、糖尿病内科の無床診療所の台帳の規模（**3000人**を設計の目安にする。下の注）で、ふだんの負荷なら抽出の読みが上限の3分の1に収まること。

注：目安の 3000人は、糖尿病の外来の継続管理の対象が数百〜2千人台の診療所が多いという一般的な規模感から、余裕を見て置いた【推測】。台帳の実際の規模は観察で変わりうるが、5.4 の上限と 12節の測定で、規模が違っても失敗が分かる形にしてある。

| 誰・何が | いつ | 変わること |
| --- | --- | --- |
| 抽出（看護師・医事職員が一覧を開くと動く。`care-followup.md` 3.4） | 一覧を開くたび | 本体の口の呼び出しが、台帳 N 人で 3N 回から、おおよそ 2×⌈N/100⌉ 回になる |
| 作業の詳細、登録の前の確かめ、「対応済み（予約あり）」で閉じる | 1人の患者を読むとき | 変わらない（今の1件の読みのまま） |

## 2. 関連する要求と、この設計で満たす場所

| 出どころ | 内容（要約） | 満たす場所 |
| --- | --- | --- |
| #417 要点1 | 件数が多くても 503 にならない | 3節（選んだ案）、5.4（上限）、8.3（時間の上限）、12節の AC1・AC2 |
| #417 要点2 | 監査の単位が患者単位のまま残る | 7節、AC3 |
| #417 要点3 | 時間切れで黙って漏らさない | 8.2・8.3・10節・11節、AC4・AC5 |
| #416 | 一覧が出ない状態が続き、職員が抜け道に流れる | 1節の目標、12節の AC2（測定） |
| #415（PR #414 のセキュリティの推奨1） | 予約・受付・患者番号の公開の読みの口に認可・閲覧の記録がなく、Records・BillingLink から呼べる | 4.2（呼んでよい部品を構造の試験で FhirApi だけに限る）、AC7。この設計で一緒に片付ける |
| `fhir-read-api.md` 5.1・7.3、ADR-0033 | 集団をまとめて読む口は基本形に入れない（患者ごとの監査が成り立たないため） | 3節。束は「患者ごとの読みの並び」で、集団の検索ではない（ADR-0034） |
| `care-followup.md` 6.1 の4 | 連携元そのものが読めなければ、途中まで読めた結果も使わない | 8.2 |
| ADR-0012 決定2 | 監査の記録が確定してから患者情報を返す。書けなければ返さない | 6.3・7節 |

## 3. 比べた案と選んだ理由

### 3.1 遅さをどう解くか

| 案 | 判断 |
| --- | --- |
| A. 時間の上限を延ばすだけ（10秒 → 台帳の人数に比例） | 呼び出しの回数と、1回ごとのスコープ・トランザクション・監査のコミットの重さは変わらない。3000人では 40〜50秒かかり、一覧を開くたびに待つ。混んだときの伸びもそのまま。**単独では採らない**（上限の見直しは 8.3 で、選んだ案と組にする） |
| B. 患者ごとの読みを並行に投げる | 監査の連鎖は医療機関ごとに1本で、コミットのたびにロックを取る（ADR-0012 決定3）。並行にしても連鎖のロックで一列に並び、DB の接続を多く使う。同じ医療機関の職員のカルテを開く操作の監査も同じロックを待つ。採らない |
| C. 複数の患者をまとめた検索（`Appointment?patient=a,b,c` のような「どれか」の検索） | 1つの検索の結果が複数の患者にまたがる。`fhir-read-api.md` 5.1 の「1回の要求は1人の患者」と、それに頼る認可（7.1 の4）・拒否の記録の患者の欄・件数の上限（500件で 422）の意味が変わる。上限を超えたときにどの患者が重いのか分からない。外の FHIR サーバーでは URL の長さの限りにも当たる。採らない |
| **D. FHIR の `batch`（患者ごとの読みを並べた束）を、1回の呼び出し・1つのトランザクションで処理する（選ぶ）** | 束の1つ1つの読み（entry）は、今の基本形の読み（`fhir-read-api.md` 5.1）そのもので、患者は1人に限られる。認可・監査・上限は entry ごとに今と同じに効く。重いのは「回数ごとの固定の費用」（スコープ・トランザクション・職員の確かめ・連鎖のロックとコミット）と「1人ずつの問い合わせ」なので、それを束ごとに1回にし、本体の側では束の中の同じ種類の読みをまとめた問い合わせで読む（6.2）。FHIR R4 の標準の対話（`batch`）なので、外の FHIR サーバーを連携元にするときも同じ形で読める |
| E. Bulk Data の `$export`、`patient` のない検索 | 非同期の書き出しで、抽出の同期の読みに合わない。患者ごとの監査が成り立たない（ADR-0033 で基本形から外した）。M6 の別の範囲。採らない |
| F. 診療支援層が本体のモジュールを直接まとめて読む | ADR-0027（本体の診療の情報は FHIR の口からだけ読む）に反する。採らない |

D の要は、**束は「1件の読みを N 回呼んだもの」と同じ結果・同じ監査になる**こと（6.1 の同値の約束）。束は速さだけを変え、読める範囲・記録の残り方を変えない。だから ADR-0033 の「集団をまとめて読む口は入れない」に当たらない（ADR-0034）。

### 3.2 監査の単位

| 案 | 判断 |
| --- | --- |
| **a. entry ごとに今と同じ記録（`fhir.patient_read`・`fhir.appointments_searched`・`fhir.encounters_searched`・`fhir.patient_searched`）を1件ずつ、束の1つのトランザクションでまとめて書く（選ぶ）** | 監査の単位は今と同じ「1回の読み×1人の患者」。監査を引く側（患者ごとの閲覧の一覧、`audit-integrity-chain.md` 12.3）を変えずに済む。行の数は変わらない（台帳 300人で 900件）が、連鎖のロックとコミットは束ごとに1回になる |
| b. 束の中の患者1人につき1件にまとめる（新しい種類 `fhir.patient_history_read` など） | 行は3分の1になるが、記録の意味が変わり、何を読んだか（予定か受診か）が記録から分からなくなる。種類を足すと監査の一覧・書き出しの扱いも増える。量は今の段階では困っていない（PR #414 で 900件の書き込みは 1件 1.1ms のコミットが主で、行の数ではない）。採らない |
| c. 束ごとに1件（患者の欄なし） | 患者単位の監査が失われる（#417 の要点2に反する）。採らない |

## 4. モジュールと責任

### 4.1 変える部品と参照の向き

参照の向き（`fhir-read-api.md` 4.1）は変えない。新しい部品も足さない。

| プロジェクト | 足すもの |
| --- | --- |
| `src/Zero.Contracts.FhirRead` | `IFhirReadPort.ReadBatchAsync`（5.1） |
| `src/Modules/Zero.Modules.FhirApi` | 束の解釈・認可・まとめた読み・監査（6節）。内蔵のクライアントに結び付いた口の実装に `ReadBatchAsync` を足す。`metadata` に `batch` の対話を宣言する |
| `src/Modules/Zero.Modules.Patients` | 標準 API のための読みの口 `IStandardApiPatientReads`（4.2）。今の `IPatientDirectory.FindByNumberAsync` をここへ移す |
| `src/Modules/Zero.Modules.Reception` | `IStandardApiAppointmentReads`・`IStandardApiEncounterReads`（4.2）。今の `IEncounterDirectory.ListForPatientAsync` をここへ移し、`IAppointmentDirectory`（口は `ListForPatientAsync` だけで、使うのは FhirApi だけ）は `IStandardApiAppointmentReads` に置き換える |
| `src/CareSupport/Zero.CareSupport.Fhir` | `IClinicalSource` に束の読み2つ（5.2）。`FhirRestClinicalSource` は `ReadBatchAsync` で、`FixtureClinicalSource` は1件の読みを繰り返して実装する |
| `src/Modules/Zero.Modules.CareSupport` | 抽出（`ExtractionService`）が束の読みを使う。時間の上限を改める（8.3） |

### 4.2 標準 API のための読みの口と、呼んでよい部品（#415）

束の読みのために、Patients・Reception に「複数の患者をまとめて読む」公開の口が要る（6.2）。今ある1人ずつの口（`FindByNumberAsync`・`ListForPatientAsync`×2）と同じく、これらは操作の権限も閲覧の記録も確かめない（呼ぶ側の FhirApi が受け持つ。ADR-0033 の影響）。まとめて読める分、FhirApi の外から呼ばれたときの害は1人ずつの口より大きい。

そこで、**標準 API のための読みを、FhirApi だけが使ってよい別の公開の型に分ける**：

| 型（public。業務の判断を持たない） | 置き場所 | メソッド |
| --- | --- | --- |
| `IStandardApiPatientReads` | Patients | `FindByNumberAsync(PatientNumber)`（移す）、`FindIdentitiesByNumbersAsync(IReadOnlyCollection<PatientNumber>)`、`GetIdentitiesAsync(IReadOnlyCollection<PatientId>)`、`ExistingAsync(IReadOnlyCollection<PatientId>)` |
| `IStandardApiAppointmentReads` | Reception | `ListForPatientAsync(…)`（移す）、`ListForPatientsAsync(IReadOnlyCollection<PatientId>, DateOnly? from, DateOnly? to, int limitPerPatient)` |
| `IStandardApiEncounterReads` | Reception | `ListForPatientAsync(…)`（移す）、`ListForPatientsAsync(同上)` |

- `FindIdentitiesByNumbersAsync`・`GetIdentitiesAsync` は、FHIR の Patient に要る項目（患者ID・患者番号・今の版の氏名とその分け目・カナ・生年月日・性別・今の版の番号）だけを持つ `PatientStandardIdentity` を返す。今の1件の読みが使う `GetBannerAsync` は、同じ読みの患者がいるかの印のために同じカナの患者を数える（PR #414 の測定で、同じカナが多いと1件 約16ms）。Patient の応答はその印を出さない（`fhir-read-api.md` 6.1 の「出さないもの」）ので、まとめた読みでは数えない。1件の読みも同じ口に替えてよい（実装で決める）。
- `ListForPatientsAsync` は患者ごとに `limitPerPatient` 件まで返す（患者ごとの件数で上限を判定するため。`MaxResults + 1` を渡し、超えた患者だけを 422 にする。6.2）。返す型は今の `AppointmentSnapshot`・`EncounterSummary` のまま（職員が書いた文を持たない。`fhir-read-api.md` 16節）。
- 結果は患者ID（・患者番号）を鍵にした辞書で返し、並びに頼らない。いまの医療機関にいない患者は辞書に入らない（行単位のセキュリティの下で読むので、別の医療機関の行は見えない。ADR-0015）。
- **呼んでよい部品の確かめ**：構造の試験（`ModuleStructureTests` に足す。12.1 の T-S3）で、試験の部品を除くすべての `Zero.*` のアセンブリのメタデータの型の参照（TypeReference）を調べ、この3つの型を参照するアセンブリの集合が、ちょうど {`Zero.Modules.FhirApi`} であることを確かめる（定義する Patients・Reception は型の定義で、参照ではないので集合に入らない）。Records・BillingLink・`Zero.Api`・AI の部品が、どんな名前であってもこの型を使うと落ちる。調べ方は T-S1（`fhir-read-api.md` 12.1）と同じく名前で絞らず、`System.Reflection.Metadata`（標準ライブラリ）で読む。依存部品は足さない。
- 既知の限界は ADR-0033 と同じ（`IServiceProvider` から型の名前で引いて反射で呼ぶ道は残る）。

### 4.3 1回の束の流れ（同じプロセス）

1. 診療支援層の `FhirRestClinicalSource` が、患者100人分を1つの束にして `IFhirReadPort.ReadBatchAsync` を呼ぶ（8.1）。
2. FhirApi が束の形を確かめ（5.4）、新しいサービスのスコープを1つ作り、呼んだ側の医療機関と職員を引き継ぐ（`fhir-read-api.md` 4.3 の2と同じ）。
3. 職員の操作の確かめを1回、クライアントの範囲の確かめを entry ごとに行い、拒んだ entry の拒否の記録を先に別のトランザクションでコミットする（6.3）。
4. 1つのトランザクションで、許した entry を種類ごとにまとめて読み（6.2）、entry ごとの応答を作り、entry ごとの監査を積んでコミットする（7節）。
5. `batch-response` の Bundle の JSON を返す。診療支援層は entry を位置で対応させ、厳しく読み直す（8.2）。

## 5. API（口の形）

### 5.1 `IFhirReadPort.ReadBatchAsync`

```
namespace Zero.Contracts.FhirRead;

public interface IFhirReadPort
{
    Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken);

    // 読みの束（FHIR R4 の batch のうち、GET の entry だけ）。entries の並びの i 番目の結果が、応答の Bundle の entry の i 番目に入る。
    Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken);
}
```

- 要求は今の `FhirReadRequest` の並びで、FHIR の JSON にしない。今の口が要求を型で、応答を JSON で受け渡すのと同じ形（`fhir-read-api.md` 4.2）。HTTP の運び方（M6、または HTTP の連携元）では、この並びを `Bundle.type = batch`、`entry.request.method = GET`、`entry.request.url = <種類>?<引数>` の Bundle にして `POST [base]` に送る。その組み立てと URL の符号化は HTTP の実装の中だけで行う（`fhir-read-api.md` 10.1 の決まりのまま）。
- 医療機関・職員・クライアントを要求の値で渡さないのは今のまま（T-Z5 を `ReadBatchAsync` にも広げる）。
- 口は**読むだけ**。`transaction`（書き込みを含む束）は持たない。
- 応答：
  - 束を処理できたら **200** と `Bundle.type = batch-response`。`entry[i].response.status` は、i 番目の要求を1件の読み（`ReadAsync`）で呼んだときの状態コード（`"200 OK"`・`"400 Bad Request"`・`"403 Forbidden"`・`"404 Not Found"`・`"405 Method Not Allowed"`・`"422 Unprocessable Entity"`）。200 のときは `entry[i].resource` に、1件の読みと同じリソース（Patient、または searchset の Bundle）。200 でないときは `entry[i].response.outcome` に OperationOutcome。
  - 束そのものを処理できないときは、束全体の状態コードと OperationOutcome（5.4・10節）。entry ごとの結果は返さない。

### 5.2 `IClinicalSource` に足す束の読み

```
// keys と同じ長さ・同じ並びで返す。各結果は、答えた鍵（Key）を持つ。
Task<IReadOnlyList<SourcePatientKeyedLookup>> FindPatientsAsync(IReadOnlyList<SourcePatientKey> keys, CancellationToken cancellationToken);

// patients と同じ長さ・同じ並びで返す。各結果は、答えた患者（Patient）を持つ。1人の記録の形の崩れは、その人の結果を Malformed にし、例外にしない。
Task<IReadOnlyList<SourcePatientHistory>> ReadHistoriesAsync(IReadOnlyList<SourcePatientHandle> patients, DateOnly since, CancellationToken cancellationToken);

// 束の結果は、どの要求に答えたかを持つ（位置だけで対応させない。8.4）。
public sealed record SourcePatientKeyedLookup(SourcePatientKey Key, SourcePatientLookup Lookup);

public abstract record SourcePatientHistory(SourcePatientHandle Patient)
{
    public sealed record Read(SourcePatientHandle Patient, IReadOnlyList<AppointmentFact> Appointments, IReadOnlyList<EncounterFact> Encounters) : SourcePatientHistory(Patient);
    public sealed record Malformed(SourcePatientHandle Patient) : SourcePatientHistory(Patient);
}
```

- 結果に「答えた鍵・患者」を持たせるのは、束の結果を台帳の登録へ戻すとき（8.4）に、位置の数え直しのずれを確かめで捕まえるため（11節の H10）。今の1件の口の型（`SourcePatientLookup`）は変えない（1件の読みには並べ替えがない）。型の名前は実装で変えてよいが、束の結果が答えた相手を持つことは変えない。

- 今の1人ずつの読み（`FindPatientAsync`・`ReadAppointmentsAsync`・`ReadEncountersAsync`）は残す。作業の詳細・登録の前の確かめ・閉じるときの予定の確かめは1人の患者だけを読むので、そのまま使う。
- 連携元そのものが読めないときは、今と同じく `ClinicalSourceUnavailableException`（読めた分も返さない）。
- 束に分ける大きさ（100人）は連携元の実装の中の定数（8.1）。呼ぶ側（抽出）は台帳の全員を1回で渡す。
- `FixtureClinicalSource` は1件の読みを並びの順に繰り返して実装する（手元の Bundle を読むだけで、速さは要らない）。1件の読みと結果が同じであることを、`zero` と `fixture` の両方で試験にする（T-BB2）。

### 5.3 束に入れてよい entry

`fhir-read-api.md` 5.1 の表のうち、`Patient?identifier=`、`Patient/<id>`、`Appointment?patient=`、`Encounter?patient=` の4つ（#562 で `ServiceRequest?patient=&category=`・`DiagnosticReport?patient=&category=` を足して6つ。`missed-lab-follow-up.md` 4.2）。種類の混ざった束を許す（予定と受診を同じ束にする）。`metadata` は束に入れない（entry は 400）。entry の引数の決まり（知らない引数は 400、`patient` は1つ、件数の上限 500 など）は1件の読みとまったく同じ。

### 5.4 束の大きさの上限と、束全体の失敗

| 状況 | 束全体の応答 |
| --- | --- |
| entry が 0 個 | 400（`invalid`） |
| entry が **200 個**を超える（`FhirReadService.MaxBatchEntries`） | 422（`too-costly`）。**切り詰めない**。一部だけを処理して返さない |
| 医療機関・職員がない | 401 相当（`login`）。何も読まない（1件の読みと同じ） |
| 時間切れ（1回の呼び出しで 10秒。`fhir-read-api.md` 4.3 の5と同じ値）・DB の失敗・監査が書けない | 503（`transient`）。entry ごとの結果は返さない |

- 200 にしたのは、診療支援層が1つの束に入れる最大（患者100人×予定と受診の2つ）と同じ値にし、監査の連鎖のロックを持つ間（200件の監査の行の書き込み）を短く保つため（ADR-0012 決定1：監査は最後にまとめて書き、連鎖のロックはコミットまで持つ。12.2 で測る）。
- `metadata`（CapabilityStatement）の `rest.interaction` に `batch` を宣言し、説明に上限の 200 を書く。`transaction` は宣言しない。

## 6. FhirApi の処理

### 6.1 同値の約束

**束の i 番目の entry の応答（状態コードと本文）と、積まれる監査・拒否の記録は、同じ要求を1件の読みで呼んだときと同じ**にする（searchset の Bundle の `id`・`meta.lastUpdated` のような、応答ごとに変わる値を除く）。違ってよいのは次の3つだけ：

1. 速さ（スコープ・トランザクション・職員の確かめが束で1回）。
2. 束の entry はすべて同じトランザクションで読む。分離レベルは今と同じ READ COMMITTED（`UnitOfWork.BeginAsync`）なので、見える時点は問い合わせ（文）ごとに変わり、**束の全 entry が同じ時点を読むことは約束しない**。この設計の安全の判断は、同じ時点を読むことに頼らない（1件の読みを続けて呼ぶときと同じく、読みの途中で入った受付が一部の entry にだけ見えることがある）。
3. 束全体の失敗（5.4）では、どの entry の結果も返らず、成功の監査も残らない（読んでいないので）。

この約束を試験（T-BA1）で確かめ、実装は「1件の読みの判断（引数の解釈・認可・変換・監査の種類と患者の欄の決め方）を、そのまま関数として共有する」形にする。束のために判断を書き直さない。

### 6.2 まとめた読み

許した entry を種類ごとに集め、4.2 の口で、種類ごとに1回ずつ読む。

| entry の種類 | 読み | 結果の分け方 |
| --- | --- | --- |
| `Patient?identifier=` | `FindIdentitiesByNumbersAsync`（検査用の数字が合わない番号は渡さず 0件） | 番号ごと |
| `Patient/<id>` | `GetIdentitiesAsync` | 患者IDごと。ない・別の医療機関は 404（記録しない） |
| `Appointment?patient=` | `ExistingAsync` で患者のいる・いないを決め、いる患者を `ListForPatientsAsync`（`limitPerPatient = 501`） | 患者IDごと。いない患者は 0件（記録しない）。501件目がある患者の entry は 422（監査 `failed`） |
| `Encounter?patient=` | 同上 | 同上 |
| `ServiceRequest?patient=`・`DiagnosticReport?patient=`（#562） | 同上（`IStandardApiLabReads`）。指示は `authored`・`occurrence` のどちらの期間かでも分けて読む | 同上 |

- `date` の範囲が entry ごとに違うときは、**範囲（`from`・`to` の組）ごとに分けて読む**。同じ範囲の entry の患者だけを集めて `ListForPatientsAsync(患者の集合, from, to, 501)` を1回ずつ呼び、その結果をその範囲の entry にだけ使う。最も広い範囲でまとめて読んで entry ごとに絞る形は**採らない**：患者ごとに 501 件で切った広い範囲の読みからは、狭い範囲の中の件数が分からず、狭い範囲の行が黙って欠ける（古い順に 501 件で切ると新しい側の行が落ちる）か、狭い範囲では 500 件以下なのに 422 になる（同値の約束が破れる）。`date` の範囲が同じ entry の中で `status` だけが違うときは、同じ読みの結果を entry ごとに使い、上限の判定の後に `status` で絞る（`fhir-read-api.md` 16節のまま。上限の判定は `status` で絞る前の件数で行う1件の読みと同じ）。診療支援層の束は全員が同じ `date=ge<基準日−400日>` なので、ふつうは種類ごとに1回で済む。範囲の数だけ問い合わせが増えるが、束の entry は 200 個までなので、最悪でも 200 回で1件の読みより多くはならない。
- 同じ患者の entry が束の中に2つあっても、それぞれに応答と監査を作る（同値の約束）。
- 並びは entry ごとに今と同じ（`start` の古い順、同じなら ID の順）。

### 6.3 認可と拒否の記録の順

`fhir-read-api.md` 7.1・16節の「認可の確かめの順」を、束では次の順にする。

1. 医療機関と職員（束全体。なければ 401）。
2. 束の形（5.4。0個・201個以上）。
3. entry ごとに種類を振り分ける（404・405。記録しない。1件の読みと同じ）。
4. 職員の操作の確かめを**束で1回**（`CanStaffPerformAsync`。同じ職員・同じクライアントなので、entry ごとに変わらない）。持たなければ、振り分けを通ったすべての entry が 403。
5. entry ごとにクライアントの範囲（7.1 の2）。
6. 4・5で拒んだ entry があれば、その entry ごとに、拒否の記録（`access.authorization_denial`）と監査の `denied`（患者の欄は1件の読みと同じ決め方。`ExistingAsync` でまとめて確かめる）を、**読みより先に、別のトランザクションで、時間の上限だけの取り消しで**コミットする（呼んだ側の取り消しや、後の読みの失敗で拒否の記録が消えないように。`fhir-read-api.md` 7.1 の3、lessons「バックエンドとDB」#85）。拒否の記録が書けなくても、拒んだ entry は 403 のまま（今の扱い）。
7. entry ごとに引数の確かめ（400。記録しない）。
8. 残った entry を 6.2 で読む（呼んだ側の取り消しに従う）。

### 6.4 ログ

束1回につき1行（相関ID、entry の数、種類ごとの数、状態コードごとの数、かかった時間）。entry ごとの行は出さない（今の1件の読みは1行ずつ出すので、抽出1回の Information の行は 900行から数行になる）。患者番号・患者ID・氏名は出さない（`fhir-read-api.md` 6.6 のまま）。

## 7. 監査

- entry ごとに、1件の読みと同じ種類・成否・患者の欄で1件ずつ積む（3.2 の a、6.1）。`fhir.*` の種類は足さない。`audit-integrity-chain.md` 12.3 の一覧も変えない。
- 成功の監査は、束の読みのトランザクションの中で、読んだ後・コミットの直前に、entry の並びの順でまとめて積む（ADR-0012 決定1。連鎖のロックはその後に1回取る）。監査が書けなければ束全体を 503 にし、何も返さない（ADR-0012 決定2）。
- 束でまとめた読みであることを示す列は足さない（監査の形式の版を上げない）。同じ束の記録は、同じトランザクション・同じ相関IDで連続して並ぶので、必要なら後から分かる。クライアントの列は今のまま M6（`fhir-read-api.md` 13節）。
- 量：台帳 300人の抽出1回で 900件のまま（3.2）。コミットは束ごとに1回（300人なら 6回）。

## 8. 診療支援層の側

### 8.1 `FhirRestClinicalSource` の束の読み

- `FindPatientsAsync`：鍵の system が構成と違うものは束に入れずに `KeySystemMismatch`。残りを **100人ずつ**（`MaxPatientsPerBatch`）の束にして `Patient?identifier=` を並べる。
- `ReadHistoriesAsync`：100人ずつの束にし、1人につき `Appointment?patient=` と `Encounter?patient=` の2つの entry を並べる（束あたり最大 200）。
- `ReadLabHistoriesAsync`（#562）：100人ずつの束を2段に分ける。先に指示を1人2件（`authored`・`occurrence`）、後に結果を、生きている指示のある患者だけ1人1件（`missed-lab-follow-up.md` 4.4）。検査漏れの条件を使っていないときは呼ばない。
- 束は順に1つずつ呼ぶ（並行にしない。3.1 の B と同じ理由）。
- 応答を `keys`・`patients` の並びに戻すとき（system の合わない鍵を抜いた位置と、100人ずつの束の境目を数え直す）、戻した直後に、各結果の `Key`・`Patient` が、その位置の要求の鍵・handle と一致することを確かめる（8.4）。

### 8.2 応答の厳しい読み直し（取り違え・取りこぼしを防ぐ）

束の応答は、1件の読みの読み直し（`fhir-read-api.md` 10.1）に加えて、次をすべて確かめる。**1つでも合わなければ `ClinicalSourceUnavailableException`**（読めた分も使わない。`care-followup.md` 6.1 の4）。

1. 束全体の状態コードが 200、Bundle の `type` が `batch-response`。
2. `entry` の数が、送った entry の数とちょうど同じ（多くても少なくても読めない）。entry は**位置で**対応させる（FHIR の batch-response は要求と同じ順。`fullUrl` や中身から推測して並べ替えない）。
3. すべての entry の `response.status` が `200` で始まる。1つでも 200 でない（422 の件数の上限、400、403、404、5xx）なら読めない（1件の読みで 200 でないときと同じ。`fhir-read-api.md` 10.1）。
4. 各 entry の `resource` が searchset の Bundle で、続きのページ（`next`）がない（10.1 と同じ）。
5. **各 entry の中のリソースが、その entry で求めた患者のものであること**：`Patient?identifier=` の結果の Patient はすべてその鍵の識別子を持つ。`Appointment?patient=` の結果はすべて `participant.actor` にその患者の参照を持つ。`Encounter?patient=` の結果はすべて `subject` がその患者。違うものが1つでもあれば、黙って捨てずに**読めない**にする。

5 は、束の応答の並びがずれたとき（本体の不具合、外の FHIR サーバーの不具合）に、別の患者の受診を数えて「受診あり」と誤る道（11節の H1）を塞ぐ。今の1件の読みは、求めた患者でないリソースを黙って除いている（`FhirRestClinicalSource` の `Where`）。同じ考えで1件の読みも「読めない」に改める（AC6。並びのずれが起きない1件の読みでは害は小さいが、外の連携元が誤って別の患者を返すのを黙って隠さないため）。

1人のリソースの形の崩れ（`ClinicalSourceRecordMalformedException` に当たるもの）は、その人の結果を `Malformed`（`SourcePatientLookup` の `Malformed`、`SourcePatientHistory.Malformed`）にし、ほかの人は続ける（今の 6.1 の3の扱いのまま）。

### 8.3 抽出（`ExtractionService`）と時間の上限

- 読みの流れ：台帳の active の登録 → `FindPatientsAsync`（全員）→ **Patient が返った患者（状態が `Readable`・`Inactive`・`Deceased`。今のコードと同じ）**の `ReadHistoriesAsync`（全員）→ 登録ごとの読みの結果。`Readable` だけに絞らない：`ExtractionRules` は対象外の患者（`Inactive`・`Deceased`）でも予定・受診から指紋（fingerprint）を計算し、閉じた後の拾い直しの判定に使うため、読む範囲を変えると束にする前と判定が食い違う。
- **件数の不変条件**：書き込みに進む前に、読みの結果が台帳の登録の数とちょうど同じで、登録ごとに1つずつあることを確かめる。合わなければ連携元が読めないとして `source_failed`（黙って一部の登録を落として書かない）。
- **時間の上限**を2段にする（`care-followup.md` 4.2 の「読みに時間の上限（既定 10 秒）」を改める）：
  - 1回の口の呼び出し：10秒（FhirApi の側。今のまま）。
  - 抽出の読み全体：**30秒**（`ExtractionService.SourceReadDeadline`。設定ではなく宿主の構成。今は全体で10秒）。
  - 理由：束にすると、ふだんの負荷の 3000人で数秒の見込み（12.2 で測る）。全体の上限を延ばすのは、混んだときの伸び（PR #414 の測定で約2.5倍）を吸うため。一覧を開いた職員が待つ時間なので、これ以上は延ばさない。超えたら今と同じく `source_failed` で、画面は「読めない」と出す（黙って漏らさない）。
- 時間切れ・束の失敗・件数の不変条件の違反・対応付けの確かめ（8.4）の違反のどれでも、途中まで読めた結果は使わず、登録の状態・作業の印を更新しない（今の 6.1 の4のまま）。

### 8.4 束の結果を台帳の登録へ戻す対応付け

束にすると、結果の並べ替えが2か所で新しく生まれる。どちらも応答を読んだ**後**なので、8.2 の確かめでは捕まらず、件数の不変条件（8.3）も数しか見ないので、ずれても数は合う。

1. `FhirRestClinicalSource.FindPatientsAsync`・`ReadHistoriesAsync`：system の合わない鍵を抜いた位置と、100人ずつの束の境目を数え直して、元の並びに戻す。
2. `ExtractionService`：`ReadHistoriesAsync` には Patient が返った患者（台帳の一部）だけを渡すので、返った履歴を登録へ戻すときに、もう一度位置を数え直す。

どちらかが1つずれると、患者Aの登録に患者Bの予定・受診が付く（11節の H10）。そこで：

- 束の結果は、答えた相手（`SourcePatientKeyedLookup.Key`、`SourcePatientHistory.Patient`）を持つ（5.2）。`FhirRestClinicalSource` では、`Key` は束の entry の要求から、`Patient` は束に入れた handle から付ける（応答の中身から推測しない。応答の中身が求めた患者のものかは 8.2 の5で確かめ済み）。
- **2か所で照らす**：(1) `FhirRestClinicalSource` が並びを戻した直後に、i 番目の結果の `Key`・`Patient` が、i 番目の要求の鍵・handle と等しい。(2) `ExtractionService` が登録へ戻した直後に、登録ごとに、結果の `Key` がその登録の鍵と、履歴の `Patient` がその登録の Patient の handle と等しい。1つでも違えば `ClinicalSourceUnavailableException`（抽出は `source_failed`。書き込まない）。
- 照らしは、並べ替えを行った関数とは別の箇所（戻した結果を受け取る側）で書く。並べ替えの誤りと同じ誤りを照らしが繰り返さないように、照らしは位置の数え直しをせず、要求と結果を同じ添字で読むだけにする。

## 9. データモデル

表・列・制約の追加はない。FhirApi は表を持たないまま。監査の形式の版も変えない（7節）。

## 10. 失敗したとき・誤って使われたときの扱い

| 状況 | 本体の口の応答 | 診療支援層の扱い |
| --- | --- | --- |
| 束が空・201個以上 | 束全体 400・422（切り詰めない） | 読めない（組み立ての誤り。診療支援層は100人ずつにするので起きない） |
| entry に `metadata`・基本形にない種類・読み方 | その entry だけ 400・404・405 | 読めない（8.2 の3） |
| entry の引数の誤り | その entry だけ 400（記録しない） | 読めない |
| 職員が診療支援層の操作を持たない | 振り分けを通った全 entry が 403、entry ごとに拒否の記録 | 読めない |
| entry の患者が別の医療機関・いない | 読みは 404、検索は 0件（記録しない。1件の読みと同じ） | `NotFound` など今と同じ |
| 1人の予定・受診が 500件を超える | その entry だけ 422、監査 `failed` | 読めない（抽出全体を止める。今と同じ） |
| 時間切れ（1回 10秒）・DB の失敗・監査が書けない | 束全体 503。成功の監査は残らない。拒否の記録は先にコミット済みなので残る | 読めない |
| 呼んだ側が途中で取り消す | 何も返さない。拒否の記録は残る | ― |
| 抽出の読み全体が 30秒を超える | ― | `source_failed`（途中の結果を使わない） |
| 応答の entry の数・並び・患者が要求と合わない | （本体では起きない） | 読めない（8.2） |
| 読みの結果の数が台帳の登録の数と合わない | ― | `source_failed`（8.3 の不変条件） |
| FhirApi 以外の部品が 4.2 の読みの口を使う | ― | 構造の試験で落ちる（T-S3） |

## 11. 危険事象と対策

受診中断の抽出から患者が漏れる害（HZ-201〜203 と同じ「受診が途切れた患者に誰も連絡しない」）と、記録のない閲覧の害について、束にすることで新しく生まれる道を挙げる。

| 番号 | 起こりうること | 害 | 対策 | 確かめる試験 |
| --- | --- | --- | --- | --- |
| H1 | 束の応答の entry の並びがずれ、患者Aの entry に患者Bの受診が入る | Aを「受診あり」と数え、受診の途切れた A を拾わない | 位置で対応させ、entry の数の一致と、各リソースが求めた患者のものかを確かめ、合わなければ全体を読めない（8.2 の2・5） | T-BB3 |
| H2 | 100人ずつの束のどれかが失敗・時間切れになり、読めた束の分だけで判定する | 読めなかった束の患者が「先の予定なし・受診なし」や「対象外」に誤って数えられる、または作業の印が更新されない | 全部か無しか（8.3）。束の失敗は抽出全体の失敗。書き込みの前に件数の不変条件 | T-BB4・T-BB5 |
| H3 | 本体が上限を超えた束を切り詰めて返す | 切り詰められた患者が漏れる | 本体は切り詰めず束全体を 422（5.4）。診療支援層は entry の数の一致を確かめる（8.2 の2） | T-BA4・T-BB3 |
| H4 | entry の一部が 422（件数の上限）・400 なのに、ほかの entry だけで進む | その患者の予定・受診を「ない」と誤る | entry が1つでも 200 でなければ読めない（8.2 の3） | T-BB3 |
| H5 | 束にしても混んだときに上限を超え、一覧が出ない状態が続く | 職員が連携元の設定を外す・手で回す抜け道に流れる（#416） | 回数を 3N から約 2N/100 に減らし、全体の上限を 30秒にする（8.3）。3000人で測る（AC2） | 12.2 の測定 |
| H6 | 束の監査がまとめて書けないのに、読めた分を返す | 記録のない閲覧 | 束の読みと監査は1つのトランザクション。監査が書けなければ束全体を 503（7節） | T-BA5 |
| H7 | 束の監査を1件にまとめて、患者ごとの閲覧の跡が消える | 患者ごとの閲覧の一覧から抽出の読みが消える | entry ごとに1件（3.2・7節） | T-BA1・T-BA2 |
| H8 | まとめて読める公開の口を、FhirApi 以外（Records・BillingLink・AI の部品）が使い、認可と監査なしに多くの患者の予約・受付を読む | 記録のない閲覧が大量にできる | 4.2 の口を別の型にし、参照してよい部品を FhirApi だけに構造の試験で限る | T-S3 |
| H9 | 200件の監査の書き込みのあいだ連鎖のロックを持ち、同じ医療機関の職員のカルテを開く操作の監査が待たされる | 閲覧が遅れる・時間切れになる（ADR-0012 決定2で閲覧が止まる） | 束の上限を 200 にし、監査は最後にまとめて書く（5.4・7節）。ロックを持つ時間と、抽出の最中にカルテを開く操作の待ちを測り、線を超えたら上限を見直す（AC2） | AC2 の測定 |
| H10 | 束の結果を台帳の登録へ戻すとき（system の合わない鍵の間引き、束の境目、Patient が返った患者だけの履歴）に位置の数え直しが1つずれ、患者Aの登録に患者Bの結果が付く | 受診の途切れた A を「受診あり」と数えて拾わない（HZ-201〜203 と同じ害）、または来ている B を拾う。件数は合うので職員は気づけない | 結果が答えた鍵・handle を持ち、戻した直後の2か所で登録の鍵・handle と照らし、違えば全体を読めない（8.4） | T-BB7・T-BB8 |
| H11 | 範囲の違う entry を最も広い範囲でまとめて読み、患者ごとの件数の上限で切る | 狭い範囲の予定・受診が黙って欠ける、または誤って 422 | 範囲ごとに分けて読む（6.2） | T-BA6 |

H1〜H5・H9・H10 は、analyst に hazards.md への追記を頼む（15節）。`docs/requirements/hazards.md` に、H1〜H4 を HZ-207、H10 を HZ-208、H5 を HZ-209、H9 を HZ-210、H11 を HZ-211 として足した。

## 12. 受入条件の案（実装のチケットにそのまま写す）

- **AC1（503 にならない）**：連携元 `zero` で、台帳 205人（100人ずつの束の境目をまたぐ数。架空）の抽出が `completed` になり、本体の口の呼び出しが `ReadBatchAsync` だけで、回数が 2×⌈205/100⌉ = 6回である（1件の読み `ReadAsync` を呼ばない）。
- **AC2（規模の測定）**：台帳 3000人（架空）で、ふだんの負荷で抽出1回の時間を3回測り、全体の上限 30秒の3分の1（10秒）以内に収まることを PR の「確かめたこと」に書く。あわせて台帳 300人を機械が混んだ状態（PR #414 と同じく load average 10 以上）で3回測り、`completed` になることと、束1回で監査の連鎖のロックを持つ時間を書く。さらに、(1) 同じ医療機関で2人が同時に一覧を開く（抽出が2本重なる）場面の抽出の時間とロックの待ち、(2) 3000人の抽出の最中に、同じ医療機関の別の職員が患者のカルテを開く操作（閲覧の監査を書く）の応答の時間を測って書く。線：(2) の待ちによる遅れが **1秒** を超えた、または (1) で抽出が 30秒を超えたなら、束の上限 200 を下げるか、読みの前に医療機関ごとの抽出のロックを試す形（取れなければ読まずに `InProgress`）を検討するため PM に報告する。収まらなければ、上限を延ばさず PM に報告する（設計を見直す）。
- **AC3（監査は患者単位）**：束の読みで積まれる `fhir.*` の監査の集合（種類・成否・患者）が、同じ要求を1件ずつ読んだときの集合と同じ。成功の記録は `fhir.patient_searched` の0件を除き、すべて患者IDを持つ。
- **AC4（黙って漏らさない：束の失敗）**：100人ずつの束のうち1つが 503・時間切れ・entry の 422 になると、抽出全体が `source_failed` になり、登録の状態・作業・作業の印が何も変わらない。
- **AC5（黙って漏らさない：応答のずれ）**：応答の entry の数が違う、並びが入れ替わっている、entry の中に別の患者のリソースがある、のどれでも、抽出全体が `source_failed` になる。
- **AC6（1件の読みの読み直し）**：1件の読みでも、求めた患者でないリソースが結果にあれば「読めない」になる（黙って除かない）。
- **AC7（#415：呼んでよい部品）**：`IStandardApiPatientReads`・`IStandardApiAppointmentReads`・`IStandardApiEncounterReads` を参照するアセンブリの集合が、ちょうど {`Zero.Modules.FhirApi`}。`IPatientDirectory` の患者番号で引く口と `IEncounterDirectory` の患者の受付の一覧の口がなくなり、`IAppointmentDirectory` がなくなっている（4.1）。#415 をこの実装の PR で閉じる。
- **AC8（同値の約束と認可）**：12.1 の T-BA の試験が通る。とくに、束の中の別の医療機関の患者は1件の読みと同じ 404・0件、職員が操作を持たないと全 entry が 403 で entry ごとに拒否の記録が残り、呼んだ側の取り消しでも拒否の記録が残る。別の医療機関の患者は、**予約と受付（確定した診察）を持つ患者**と、**今の医療機関の患者と同じ患者番号の患者**の両方で確かめる（`fhir-read-api.md` 12.1 の T-Z1 と同じ場面。T-BA1a）。応答の生の本文・今の医療機関の監査・拒否の記録の患者の欄・別の医療機関の監査のどれにも、別の医療機関の患者が出ない。
- **AC9（結果と登録の対応付け）**：束の境目（99・100・101番目とその前後）に読めない患者（`NotFound`・`KeySystemMismatch`・`Ambiguous`・`Malformed`・`Inactive`・`Deceased`）を混ぜ、隣り合う患者の「受診あり／なし」が交互になる台帳で、束の抽出の登録ごとの結果（`last_source_state`、作業の有無と理由）が、同じ台帳を1人ずつ読んだ結果とすべて一致する。種を固定した乱数で台帳の状態の並びを作る形も数本置く（`design-and-verification.md` 3.5）。結果の鍵・handle が登録と合わなければ `source_failed`（8.4）。実装の PR の「確かめたこと」に、戻す位置を1つずらす変異で T-BB7 が落ちること（照らし（8.4）を外した場合も含む）を書く。

## 13. どう確かめるか

### 13.1 自動の試験（実DB。`tests/Zero.Api.Tests/FhirApi/`・`tests/Zero.Api.Tests/CareSupport/`）

受入テストは qa が実装より先に書く（リスクA）。試験の名前に `Issue417`・AC の番号か下の符号を含める。

本体の束（FhirApi）：

- T-BA1（同値）：Patient の番号の検索（ある・ない・検査用の数字の誤り）、`Patient/<id>`（ある・別の医療機関）、予定・受診の検索（0件・数件・`status` つき・`date` の範囲が entry で違う）を混ぜた束の各 entry の状態コードと本文が、同じ要求の1件の読みと同じ（応答ごとに変わる値を除く）。積まれる監査の集合も同じ（AC3）。
- T-BA1a（AC8。別の医療機関。#308 の T-Z1 と同じ場面）：医療機関 B に、予約と受付（確定した診察）を持つ患者 pb を作る。医療機関 A に、pb と同じ患者番号の患者 pa を作る（番号は医療機関ごとの連番。ADR-0022）。A の職員の束に `Patient?identifier=<共通の番号>`、`Patient/<pb>`、`Appointment?patient=<pb>`、`Encounter?patient=<pb>`、`Appointment?patient=<pa>` を混ぜる。番号の entry は pa だけを返す。pb の entry は 404・0件で、本文は「いない患者」と同じ（`BodiesEqualIgnoringTraceId`）。応答の生の本文に pb の ID・氏名が出ない。A の監査に pb の患者IDがない。B の `fhir.*` の監査は0件。範囲の足りない試験用のクライアントで pb の entry を拒んだときも、拒否の記録・監査の `denied` の患者の欄に pb が入らない（`ExistingAsync` の束の版）。実装の PR の「確かめたこと」に、束の新しい問い合わせからアプリ側の医療機関の条件を外す変異でこの試験が落ちること（RLS だけに頼る作りなら、その旨）を書く（lessons「バックエンドとDB」#188）。
- T-BA2：束の成功の監査が entry の並びの順に連続して並び、`fhir.patient_searched` の0件を除いてすべて患者IDを持つ。
- T-BA3：職員が操作を持たないと全 entry が 403、拒否の記録が entry ごと。範囲を減らした試験用のクライアント（`system/Patient.rs` だけ）では、同じ束の Patient の entry は 200、予定・受診の entry は 403。呼んだ側の `CancellationToken` を取り消しても拒否の記録が残る。
- T-BA4：entry 0個は 400、201個は 422 で、どの entry も読まれず監査も残らない。200個はちょうど通る。
- T-BA5：監査の書き込みを失敗させると束全体が 503 で、成功の監査も応答の entry もない。
- T-BA6：501件の予約を持つ患者の entry だけが 422（監査 `failed`）で、同じ束のほかの entry は 200。あわせて範囲の境目（6.2・H11）：同じ患者 P の `Appointment?patient=P&date=ge<広い>` と `Appointment?patient=P&date=ge<狭い>` を同じ束に入れ、P は広い範囲に 600件、そのうち新しい側の狭い範囲に 300件の予約を持つ。広い entry は 422、狭い entry は 300件すべての 200 で、どちらも1件の読みと同じ。別の患者 Q で、広い範囲で 501件を超え狭い範囲で 500件以下の entry だけを持つ場合も、狭い entry が 200（誤って 422 にならない）。受診（`Encounter?patient=`）でも1組置く。
- T-BA7：`metadata` が `batch` を宣言し、`transaction` を宣言しない。`metadata` を entry に入れると、その entry が 400。
- T-BA8：`IFhirReadPort.ReadBatchAsync` の引数に医療機関・クライアントの項目がない（T-Z5 を広げる）。

診療支援層（CareSupport）：

- T-BB1（AC1）：台帳 205人の抽出が `completed`。口の呼び出しを記録する試験用の口の包みで、`ReadBatchAsync` が6回、`ReadAsync` が0回。
- T-BB2：同じデータで、束の読み（`FindPatientsAsync`・`ReadHistoriesAsync`）の結果が1人ずつの読みの結果と同じ。`zero` と `fixture` の両方で。
- T-BB3（AC5・AC6）：試験用の口の実装で、(1) entry が1つ少ない、(2) 1つ多い、(3) 2つの entry の並びを入れ替えた、(4) entry の中に別の患者の受診を1件混ぜた、(5) entry の1つが 422、(6) 束全体が 503、の応答を返すと、それぞれ `ClinicalSourceUnavailableException`。1件の読みで別の患者のリソースを混ぜても読めない。
- T-BB4（AC4）：3つの束の2つ目だけを 503 にすると、抽出が `source_failed` で、登録の `last_source_state`・作業・作業の印が抽出の前と同じ。
- T-BB5：抽出の読み全体の時間の上限を試験で短くし（時計か上限の差し替え）、2つ目の束で超えさせると `source_failed` で、途中の結果を書かない。
- T-BB6：1人の予約の形が崩れていると、その登録だけ `malformed` で、同じ束のほかの登録は判定される（今の 6.1 の3）。
- T-BB7（AC9。H10）：台帳 205人で、読めない患者（`NotFound`・`KeySystemMismatch`・`Ambiguous`・`Malformed`・`Inactive`・`Deceased`）を 99・100・101番目とその前後、先頭・末尾に混ぜ、隣り合う患者の「受診あり／なし」（先の予定の有無も）を交互にする。束の抽出の登録ごとの `last_source_state`・作業の有無と理由が、同じ台帳を1人ずつの読み（今の口）で抽出したときとすべて一致する。種を固定した乱数で状態の並びを作る形を3本以上（種は試験の名前か引数に出す）。`zero` と `fixture` の両方で。
- T-BB8（H10）：試験用の連携元の実装で、`FindPatientsAsync`・`ReadHistoriesAsync` の結果の `Key`・`Patient` を1つだけ別の登録のものにして返すと、抽出が `source_failed` で、登録・作業・作業の印が変わらない（8.4 の (2) の照らし）。

構造：

- T-S3（AC7）：4.2 の3つの型を参照するアセンブリの集合が {`Zero.Modules.FhirApi`} とちょうど一致する。調べる部品は名前で絞らず、`Zero.Api`・`Zero.ReceiptSystem.Mock`・Records・BillingLink が集めた中にあることも確かめる（集め方が壊れて何も調べずに通るのを防ぐ）。変異（Records か BillingLink に一時的に型の参照を足して落ちるのを見る）を一度確かめ、実装の PR の「確かめたこと」に書く。

### 13.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- 12節の AC2 の測定（3000人・ふだんの負荷、300人・混んだ負荷、連鎖のロックを持つ時間）。測り方は PR #414 と同じく、本体の API で患者・受付・診察の確定を作り、診療支援層の API で台帳に登録し、医事職員で `POST /api/care/extraction-runs` を呼ぶ。3000人は作るのに時間がかかるので、患者と受付の作成は試験の中で DB に直接入れてよい（測るのは抽出だけ）。
- 架空の医療機関で連携元を `zero` にして一覧を開き、拾われた患者と件数が、束にする前の main（同じデータ）と同じであることを確かめる。データは T-BB7 と同じ形（束の境目に読めない患者を混ぜ、受診あり／なしを交互にした 205人以上）にする。
- アプリのログを取り込み、束1回につき1行で、架空の患者番号・氏名・患者IDが出ていないことを確かめる。

### 13.3 確かめないこと（理由）

- HTTP の運び方の束（`POST [base]` の Bundle）：この設計では HTTP の口を作らない（`fhir-read-api.md` 7.3）。
- 外の FHIR サーバーが `batch` を持たないときの扱い：外の連携元をつなぐときに決める（14節）。

## 14. 未決事項

| 項目 | いつ・誰が決めるか |
| --- | --- |
| 外の FHIR サーバー（既存の電子カルテ）が `batch` を持たない・entry の数を限るときの扱い（1件の読みに戻すか、束の大きさを構成で変えるか） | HTTP の連携元を作るとき（ADR-0027 の見直す条件）。CapabilityStatement の `batch` の宣言を読んで決める形を候補にする |
| 台帳が 3000人を大きく超える医療機関、夜間の自動の抽出 | 夜間の抽出のチケット（`care-followup.md` 10節、`fhir-read-api.md` 13節）。抽出を同期の画面の操作から外すかと一緒に |
| 監査の量（抽出1回で台帳の人数×3件）の保存と書き出しへの影響 | M5 の終了条件（`tenant-export.md` の `care` の範囲）を決めるとき。今は困っていない（3.2） |
| 予定と受診をまとめた entry（1人1 entry）にするか | 今は FHIR の標準の検索だけで組む。`_revinclude` などは基本形に入れない（`fhir-read-api.md` 5.1） |

## 15. 申し送り

- PM へ：(1) この実装の PR で #415 を閉じる（AC7）。#416 は、実装の PR の AC2 の測定が収まったら閉じてよい（本番前の確かめの中身がこの測定のため）。(2) `care-followup.md` 4.2 の「読みに時間の上限（既定 10 秒）」を 8.3 の2段に直すのは実装の PR で行う。(3) **実装のチケットを切るときは、12節の AC1〜AC9 に加えて、次も受入条件に写す**：`care-followup.md` 4.2 の 10秒の記述を 8.3 の2段に直す、#415 を閉じる、analyst への申し送り（下）が済んでいるか実装の PR で確かめる。
- analyst へ：`hazards.md` の HZ-2xx に次を足し、対策と試験を書く。
  - 「抽出の読みを束にしたとき、応答の並びのずれ・一部の束の失敗・切り詰め・一部の entry の失敗で、受診の途切れた患者を拾わない」（11節の H1〜H4。試験は T-BB3〜T-BB5、T-BA4）。
  - 「束の結果を台帳の登録へ戻す対応付けがずれ、別の患者の予定・受診で判定する」（H10。試験は T-BB7・T-BB8）。8.3 の件数の不変条件は数の一致しか確かめないので、**この道の対策として書かない**（対策は 8.4 の照らし）。
  - 「一覧が出ない状態が続き、職員が連携元の設定を外す・手で回す抜け道に流れる」（H5。今の hazards.md に連携元が読めない状態が続く危険の項がない。確かめは AC2 の測定）。
  - 「抽出の監査の書き込みのあいだ、同じ医療機関のカルテの閲覧が遅れる・止まる」（H9。確かめは AC2 の測定）。
- security（実装の PR のレビュー）へ：4.2 の型の参照の試験（T-S3）が、#415 の推奨の答えとして足りるか。束が1件の読みより広く読めないこと（6.1 の同値の約束、T-BA1・T-BA3）。
- `fhir-read-api.md` 13節の「抽出の読みをまとめる」の行は、この設計メモを指すように直した（このPR）。

## 16. 実装の進め方とリスク区分（PM への提案）

| 順 | 中身 | 担当 | 区分の案 | 依存 |
| --- | --- | --- | --- | --- |
| 1 | 本体の側：`IFhirReadPort.ReadBatchAsync`、FhirApi の束の処理（5・6・7節）、Patients・Reception の標準 API のための読みの口と1人ずつの口の移し替え（4.2）、`metadata` の `batch`、T-BA1〜T-BA8・T-S3 | developer（受入テストを先に qa） | A | この設計メモと ADR-0034 の取り込み |
| 2 | 診療支援層の側：`IClinicalSource` の束の読み、`FhirRestClinicalSource` の束と応答の確かめ（8.1・8.2）、1件の読みの読み直しを改める（AC6）、`FixtureClinicalSource`、抽出の流れと時間の上限（8.3）、T-BB1〜T-BB8（T-BB7・T-BB8 は AC9）、AC2 の測定 | developer（受入テストを先に qa） | A | 1 |

- 順1で `IFhirReadPort` に `ReadBatchAsync` を足すと、既存の受入試験 `Issue308StructureAcceptanceTests` の T-Z5（口のメソッドが `ReadAsync` の1つだけであること）が必ず落ちる。T-Z5 を `ReadBatchAsync` にも広げる書き換え（T-BA8）は、既存の試験の期待値の変更なので**関門の変更**に当たる。PM は実装のチケットに、理由の記録・`gate-change-approved` の手配・どう広げたか（医療機関・クライアントの項目がないことの確かめを弱めていないか）の独立レビューを前もって組む。

1・2 を1つの PR にするか分けるかは PM が決める（#417 は1枚のチケット。分けるなら 1 を先に取り込む）。実装の PR には、臨床安全とセキュリティのレビューをかける（`design-and-verification.md` 2.2）。

## 改訂の記録

- 2026-12-08：v0.1。構造・API・監査・失敗の扱い・危険事象・受入条件の案を書いた（#417）。
- 2026-12-08：v0.2。PR #420 のレビュー（対象 dd44891）を受けて直した。`date` の範囲が違う entry は範囲ごとに分けて読む形だけにし、境目の試験を T-BA6 に足した（6.2・H11）。束の結果に答えた鍵・handle を持たせ、登録へ戻した直後の2か所で照らす形と、束の境目に読めない患者を混ぜた試験を足した（5.2・8.4・H10・AC9・T-BB7・T-BB8）。別の医療機関の患者が予約・受付を持つ場面と、患者番号が重なる場面を束の試験に足した（AC8・T-BA1a）。あわせて、分離レベルの文言（6.1）、Patient が返った患者の範囲（8.3）、AC2 の線と同時の抽出・閲覧の待ちの測定、申し送りの広げ（15節）、T-Z5 の書き換えが関門の変更に当たること（16節）を直した。
- 2026-12-08：16節の順2の行に、13.1 の T-BB7・T-BB8（AC9）を足した（#417 の実装（順2）の PR。PM の指示）。
