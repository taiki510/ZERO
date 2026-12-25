# 本体の標準 API の読みの基本形（FHIR R4。M5 の継続管理に要る範囲。構造・データ・API）

- チケット：#308（この設計メモは実装のための設計。チケットは閉じない）
- 状態：v0.4（2026-12-08。実装で決めた細部を 16節に書いた。v0.3：#410 のセキュリティのレビューを受け、クライアントの決まり方と口を使ってよい部品を決め、構造の試験が名前に関わらずすべての部品を調べる形にした）
- リスク区分：A（本体の外の部品に患者のデータを読ませる口と、その認可を作るため）
- 関連するADR：ADR-0002（モジュールの境界）、ADR-0003（業務データモデルが正本、FHIR は境界で変換）、ADR-0005（公開範囲と認証。外部アプリは別の限定された認証で M6）、ADR-0007（診療支援層の二段の接続）、ADR-0012（監査とトランザクション）、ADR-0015（医療機関の分離）、ADR-0016（モジュールの一覧と共通部品）、ADR-0022（患者番号）、ADR-0027（診療支援層は本体の診療の情報を FHIR の口からだけ読む）、ADR-0031（予約の状態、「受診あり」の正本は取り消していない受付）。この設計で **ADR-0033**（標準 API の読みの部品の置き場所、同じプロセスからの呼び方、クライアントと範囲による認可、クライアントを呼ぶ側の登録で決めること）を足す
- 材料：実験 E2 の報告（`docs/research/e2-population-management-fhir.md` 2.2・2.5・2.8・5節）、`docs/specs/care-followup.md`（#273。とくに 4.2・6.2・6.5・8節・10節・11.2）、`docs/specs/appointments.md`（#306。4.2・9節）、`docs/specs/patients.md`（5節の「患者情報を返す応答と閲覧の記録」）、#326（#322 のレビューの推奨。本番前）、#256 のオーナー判断（基本形の「FHIR / JP Core」に JP Core の外の FHIR R4 本体のリソースを含める）

## 1. 目的と利用場面

M5 の継続管理（診療支援層。`care-followup.md`）が、ZERO 本体の患者・予約・受診を **FHIR R4 の読みの口からだけ**読めるようにする（ADR-0027）。いまの診療支援層は、架空の連携元（リポジトリの中の FHIR の Bundle）だけを読んでいる。この設計で、本体そのものを連携元にできる。

| 誰・何が | いつ | 何を読む |
| --- | --- | --- |
| 診療支援層の抽出（看護師・医事職員が一覧を開くと動く。`care-followup.md` 3.4） | 一覧を開くたび | 台帳の患者ごとに、患者（患者番号で引く）、予定（予約）、受診（受付） |
| 診療支援層の一覧・詳細 | 一覧・詳細を開くたび | 患者の表示（氏名・カナ・生年月日・性別）、最終受診日、最後の予定 |
| 台帳の登録の前の確かめ（医師・看護師） | 登録の前 | 患者番号で引いた患者の表示 |
| 作業を「対応済み（予約あり）」で閉じる | 閉じるとき | 予定が同じ患者の、有効な予定か |

読む主体は今のところ、同じプロセスに載った診療支援層だけ（ADR-0027 の選択肢3）。外部のアプリ（M6）や、別のプロセスに出した診療支援層が HTTP で読む口は、この設計では**開けない**。ただし、範囲・認可・変換は、そのときにそのまま使える形にする（7.3節）。

## 2. 関連する要求と、この設計で満たす場所

| 出どころ | 内容（要約） | 満たす場所 |
| --- | --- | --- |
| #308 受入条件1、E2 5節の2 | 範囲を基本形と拡張に書き分ける | 5.1（基本形）・5.2（拡張）。E2 の書き方からの違いは 5.3 |
| #308 受入条件2、ADR-0007 | M5 の基本形が拡張（Task）なしで動くことを試験にする | 5.2、12.1 の T-B1・T-B2 |
| #308 受入条件3 | EpisodeOfCare の持ち主を #273 の結論に合わせて決める | 3.5（診療支援層が持つ。本体の範囲から外す） |
| #308 受入条件4、#306 | Appointment は予約の型を境界で変換し、noshow と cancelled を分けて返す | 6.2、12.1 の T-A1〜T-A4 |
| #308 受入条件5、E2 2.5節 | 書き戻しを入れるなら (1)〜(3) を受入条件にする | 入れない（5.2）。入れるときの受入条件を 5.2 に写した |
| #308 受入条件6、ADR-0015、ADR-0005 | 患者単位・操作単位の認可、医療機関の分離。トークンの範囲が M6 と食い違わない | 7節、12.1 の T-Z1〜T-Z8 |
| #308 受入条件7 | 範囲が #273 の「本体に要る入力」と一致 | 5.3 |
| #308 の PM の申し送り（#322 のセキュリティのレビュー推奨、#326 の対策1） | 登録の前の確かめの監査に患者の鍵を載せる形を、このチケットの受入条件に入れる | 3.6、8.2、9節、12.1 の T-L1〜T-L3 |
| #326 の対策3 | 患者番号・予定の参照を FHIR の検索に入れる前に確かめ、逃がす | 10.2、6.6、12.1 の T-E1〜T-E3 |
| #326 の対策2 | HTTP の連携元の資格情報の置き場所 | この設計では HTTP の連携元を作らないので当たらない（13節に残す） |
| `care-followup.md` 10節 | 監査の患者の欄、HTTP の連携元の形、患者の検索を足すか | 8節、3.3・13節、5.1 の注 |
| `appointments.md` 9節 | 予約の名前空間、メモと理由の文を出すか、Practitioner を出すか、出来事の一覧 | 6.2・6.4・6.5 |
| REQ-702 の2、`patients.md` 5節 | 患者情報を返す口は閲覧の記録を残す。呼ばずに識別情報を返してよい口は表に載せる | 6.1（住所・電話番号を出さない）、8.1、14節（`patients.md` の表に1行足す） |

## 3. 比べた案と選んだ理由

### 3.1 範囲：何を基本形に入れるか

E2 の報告 5節の2は、基本形を「JP Core のサーバーの宣言＋Appointment の読み（patient・status・date）、EpisodeOfCare の読み（status・type・care-manager）、Encounter の `appointment` の検索」、拡張を「Task の読みと条件付きの作成」とした。これは #273 の設計の前の見込みで、#273 で次が分かった（`care-followup.md` 11.2）。

| E2 の見込み | #273 の結論 | この設計 |
| --- | --- | --- |
| EpisodeOfCare を読む | 台帳は診療支援層が持つ。要らない | 入れない（3.5） |
| Encounter の `appointment` の検索の口 | 患者の受診を読んで手元で照らす。項目（`Encounter.appointment`）は要るが、検索の口は要らない | 項目は出す。検索の口は入れない |
| Practitioner の読み | 担当は ZERO の職員。予定の担当医は表示名で足りる | 入れない。予定の担当医は `participant.actor.display` だけ（6.2） |
| JP Core のサーバーの宣言の全体（23種類） | M5 が読むのは Patient・Appointment・Encounter だけ | M5 が読むものだけを作る。病名・検査・処方などは作らない（F-23。読めなければ抽出の条件に紛れ込まない） |
| Task の作成（拡張） | 割当は診療支援層の保存先に持つ。書き戻しは作らない | 作らない（5.2） |

**基本形は「M5 が要る読みだけ」にする**。全機能の汎用 FHIR サーバーを最初から作らない（ADR-0003）。JP Core のサーバーの宣言のほかのリソースと Practitioner は、使う部品ができたとき（#307 の往復変換、M6）に、同じ部品に足す。

### 3.2 読みの口の部品をどこに置くか

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A：各業務のモジュール（Patients・Reception）に FHIR の変換を置く | 予約の FHIR は Reception が作る | 業務のモジュールが `Hl7.Fhir.R4` に依存し、FHIR の版や正規URLの変更が業務のモジュールに散る。ADR-0003 の「変換を境界に置く」「FHIR への変換モジュールは業務モジュールの公開した型だけを使う」に合わない |
| **B：新しいモジュール `Zero.Modules.FhirApi` を置き、業務のモジュールの公開の読みの口から FHIR を組み立てる（選ぶ）** | 変換・検索の解釈・認可・監査を1か所に持つ。表を持たない | ADR-0003 の影響の項のとおり。#307（往復変換）も同じ部品に足せる（14節） |
| C：診療支援層の側（`Zero.CareSupport.Fhir`）に本体の変換を置く | 本体の型から直接 FHIR を作る | 診療支援層が本体の診療のモジュールを参照することになり、ADR-0027 を破る |

### 3.3 同じプロセスの診療支援層から、どう呼ぶか

ADR-0027 は、診療支援層が本体の診療のモジュールを参照せず、FHIR R4 の読みの口からだけ読むことを求め、HTTP の口を読む形になったらプロセスを分けるとした。

| 案 | 中身 | 判断 |
| --- | --- | --- |
| a：HTTP の FHIR の口を開け、診療支援層が同じアプリに HTTP で読みに行く | 外のアプリと同じ道 | 外から読める口を、M6 のトークン・失効・クライアントの登録なしに開けることになる（Notion 03 の受入条件「外部アプリの権限を失効できる」）。同じプロセスの中で資格情報を持たせる必要も出る。ADR-0027 ではこの形はプロセスを分ける時点 |
| b：診療支援層の宿主が `Zero.Modules.FhirApi` を参照し、FHIR の型（`Hl7.Fhir.Model.Patient` など）で受け取る | 速い | 宿主の参照の向きに本体の部品が入り、ADR-0027 の参照の向きの試験を緩める。FHIR の JSON を経ないので、外の連携元と同じ読み方（厳しい読み直し）を通らない |
| **c：小さな契約の部品 `Zero.Contracts.FhirRead` に「FHIR の読みの要求を受けて、FHIR の JSON を返す」口を置き、FhirApi が実装し、診療支援層は口だけを使う（選ぶ）** | 要求は「リソースの種類・ID・検索の引数」、応答は「状態コード・FHIR の JSON」。HTTP の FHIR の意味（検索の引数、状態コード、OperationOutcome）と同じ。口を Kernel に置かないのは、Kernel はすべてのモジュールが参照できるため（4.2） | 参照の向きは変わらない（どちらも契約の部品だけ。本体の診療のモジュールを参照しない）。診療支援層は外の連携元と**同じ解釈の部品**（10.1 の `FhirRestClinicalSource`）で JSON を厳しく読み直す。違うのは運び方（同じプロセスか HTTP か）だけになり、後で HTTP に替えても読み方と範囲は変わらない |

c を選ぶ。HTTP の口（`/fhir/r4/...`）は、M6 のクライアントの登録・トークン・失効ができるとき、または診療支援層を別のプロセスに出すとき（ADR-0027 の見直す条件）に、FhirApi の中の同じ読みの処理の前に置く（7.3節）。

### 3.4 認可：利用者の権限で読むか、クライアントの範囲で読むか

| 案 | 中身 | 判断 |
| --- | --- | --- |
| 利用者の委任だけ（SMART の `user/` の考え） | 抽出を動かした職員の権限（Access の操作）で読む | **抽出の結果が、誰が動かしたかで変わる**。管理栄養士は予約の権限が `appointment.manage.nutrition` だけで（`appointments.md` 7.1）、栄養指導以外の予約が見えない。管理栄養士が抽出を動かすと、診察の先の予約が見えずに「先の予定がない」と判定し、同じ患者が医事職員のときと違う結果になる。抽出の記録（`care.extraction_run`）の意味が崩れる |
| **クライアントの範囲（SMART の `system/` の考え）と、操作した職員の確かめの組（選ぶ）** | 診療支援層を1つのクライアントとして扱い、読める範囲（リソースと読み方）をクライアントに固定する。さらに、要求のたびに、操作した職員が診療支援層の操作（`care.*`）のどれかを持つことを本体の側でも確かめる | 抽出の結果が職員で変わらない。範囲はクライアントに固定で、患者の情報の種類（病名・検査・処方）を本体の側で閉じられる。職員の確かめで、診療支援層の口の中の誤りで権限のない職員の要求が通ることを防ぐ |
| クライアントの範囲だけ | 職員を確かめない | 診療支援層の中の誤りが、そのまま本体の患者情報の読みになる。採らない |

この判断の代償：管理栄養士は、診療支援層の画面を通して、台帳の患者の栄養指導以外の予約の日と状態を見られる（予約の画面では見えない）。診療支援層が見せるのは日・状態・取り消しの理由の種類だけで、メモ・理由の文は出さない（6.2）。この範囲を職種に許すかは M5 の要求（analyst）で確かめる（14節）。

### 3.5 EpisodeOfCare（管理対象の登録と主担当）を誰が持つか

#273 の結論（`care-followup.md` 3.3、ADR-0027 の影響）どおり、**診療支援層が台帳を持ち、本体は EpisodeOfCare を持たない**。#308 の範囲から外す。理由は `care-followup.md` 3.3（JP Core にプロファイルもサーバーの宣言もない、主担当は ZERO の職員、`type` の束縛が example）。連携元が EpisodeOfCare を出す場合に台帳へ取り込むかは、既存の電子カルテと組み合わせる見極めのとき（`care-followup.md` 10節）のまま。

### 3.6 登録の前の確かめの監査に、患者の鍵をどう載せるか（#326 の対策1）

監査の表（`audit.audit_entry`）は決まった列だけを持ち、患者の欄は本体の `PatientId` である（`audit-integrity-chain.md` 3.1）。連携元の患者の鍵（患者番号）は、連携元が本体でないときは `PatientId` にならない。

| 案 | 判断 |
| --- | --- |
| 監査の表に「連携元の患者の鍵」の列を足す | 監査の並べ方の版（`format_version`）が上がる。患者番号が監査の表に平文で載り、監査の出力に出る。採らない |
| 鍵のハッシュ値を `target_id` に入れる | 番号は桁が少なく、総当たりで戻せる。`target_id` は「対象の記録のID」で意味が崩れる。採らない |
| **診療支援層の表 `care.source_patient_lookup`（追記だけ）に、鍵・結果・職員・時刻を1行残し、監査はその行を対象（`target_type` = `care_source_patient_lookup`、`target_id` = 行のID）にして同じトランザクションで積む（選ぶ）** | 監査ログに中身を入れず、各モジュールの履歴の表を指す既存の決まり（`audit-integrity-chain.md` 12.2）と同じ形。「この患者番号を誰が引いたか」は表を鍵で引き、監査を `target_id` で照らせば分かる。逆向き（監査の記録から鍵）も `target_id` でたどれる |

連携元が本体のときは、これに加えて本体の側の監査（8.1）に `PatientId` つきで残る。

## 4. モジュールと責任

### 4.1 プロジェクトと参照の向き

| プロジェクト | 持つもの | 参照してよいもの |
| --- | --- | --- |
| `src/Zero.Kernel`（足す） | 本体の識別子とコードの名前空間の定数 `ZeroFhirNamespaces`（6.4） | なし（今のまま） |
| `src/Zero.Contracts.FhirRead`（新規。アセンブリ `Zero.Contracts.FhirRead`） | 読みの口 `IFhirReadPort`、要求と応答の型（4.2）だけ。業務の判断・表・DI の登録を持たない | なし |
| `src/Modules/Zero.Modules.FhirApi`（新規） | 検索の引数の解釈と確かめ、認可（7節）、業務の型から FHIR R4 への変換（6節）、監査（8.1）、`IFhirReadPort` の実装（4.2 の「クライアントの決まり方」）、クライアントと範囲の一覧（7.2）、`metadata`（CapabilityStatement）。**表・スキーマ・DbContext を持たない** | Kernel、Audit、Tenancy、Access、Patients、Reception、Contracts.FhirRead、`Hl7.Fhir.R4`（既にある 6.9.0） |
| `src/Modules/Zero.Modules.Patients`（足す） | 公開の読み：`IPatientDirectory.FindByNumberAsync(PatientNumber, ct) → PatientId?`（#417 で `IStandardApiPatientReads` に移した。`fhir-read-batch.md` 4.2）。ほかは既存の `GetBannerAsync`・`GetDemographicsAsync`・`GetCurrentDemographicsVersionAsync` を使う | 今のまま |
| `src/Modules/Zero.Modules.Reception`（足す） | 公開の読み：`IAppointmentDirectory`（`appointments.md` 4.2 の設計どおり。まだ実装がない）、`IEncounterDirectory.ListForPatientAsync(PatientId, DateOnly from, ct)`（取り消した受付も含めて返す。`EncounterSummary` に `Cancelled` の状態が入る）。#417 で `IStandardApiAppointmentReads`・`IStandardApiEncounterReads` に移した（`fhir-read-batch.md` 4.2） | 今のまま |
| `src/CareSupport/Zero.CareSupport.Fhir`（足す） | `FhirRestClinicalSource`（10.1）：`IClinicalSource` を、FHIR の REST の読み（要求の組み立てと、応答の JSON の厳しい読み直し）で実装する。運び方は `IFhirReadPort` | Core、`Hl7.Fhir.R4`、**Kernel・Contracts.FhirRead（足す）** |
| `src/Modules/Zero.Modules.CareSupport`（足す） | 連携元の種類 `zero`（10.1）、`care.source_patient_lookup`（9節） | Kernel・Audit・Tenancy・Access・Core・Fhir に、**Contracts.FhirRead を足す**（宿主が医療機関ごとに連携元を組み立て、`FhirRestClinicalSource` に口を渡すため）。**FhirApi・Patients・Reception は参照しない** |

- `ModuleStructureTests` の許す参照の一覧に、`Zero.Contracts.FhirRead` = []、`Zero.Modules.FhirApi` = [Kernel, Audit, Tenancy, Access, Patients, Reception, Contracts.FhirRead] を足し、`Zero.CareSupport.Fhir` に Kernel と Contracts.FhirRead、`Zero.Modules.CareSupport` に Contracts.FhirRead を足す。試験が調べるアセンブリは、名前で絞らない（いまは `Zero.Kernel`・`Zero.Modules.*`・`Zero.CareSupport.*` だけを調べ、`Zero.Api` や `Zero.ReceiptSystem.Mock` のような名前の決まりの外の部品を見ていない）。試験の出力にある `Zero.*` のアセンブリを、試験の部品（名前が `.Tests` で終わるもの）を除いてすべて調べ、一覧に行のない部品があれば落とす。そのため、`Zero.ReceiptSystem.Mock` = [Kernel, BillingLink]（csproj の注釈どおり）と、`Zero.Api` = [実装の時点で参照する Kernel・各モジュール・`Zero.ReceiptSystem.Mock` など。**Contracts.FhirRead を含めない**] の行も足す。ADR-0027 の参照の向き（診療支援層は本体の診療のモジュールを参照しない）はそのまま。
- **`Zero.Contracts.FhirRead` を参照してよいのは、`Zero.Modules.FhirApi`・`Zero.CareSupport.Fhir`・`Zero.Modules.CareSupport` の3つだけ**。`Zero.Api` も例外にしない（口の登録は FhirApi の `AddFhirApiModule` が行い、`Zero.Api` は `AddFhirApiModule` を呼ぶだけなので、口の型を使う理由がない）。試験は、上の許す参照の一覧とは別に、「`Zero.Contracts.FhirRead` を参照するアセンブリの集合が、ちょうどこの3つと一致する」を確かめる（足りなくても余分があっても落ちる。12.1 の T-S1）。Records・BillingLink・Platform・`Zero.Api`・`Zero.ReceiptSystem.Mock` や、今後足す AI の部品が、どんな名前であっても口の型を参照すると落ちる。製品のプロセスに入る部品は `Zero.Api` から参照で辿れるので、`Zero.Api` を参照する試験の出力に必ず入る。調べるのはコンパイルされたアセンブリの参照（メタデータ）なので、csproj に直接書かず推移的な参照で口の型を使っても落ちる。口を使う部品を増やすときは、この一覧を変える PR でセキュリティのレビューを受ける。
- 構造の試験が止めるのはコンパイル時の参照だけで、`IServiceProvider` から型の名前で口を引いて反射で呼ぶ道は残る（ADR-0033 の既知の限界）。わざわざ書かないと通れない道で、レビューで目に付き、職員の確かめ（7.1）と読みごとの監査（8.1）はその道でも効く。プロセスを分けるまでの限界として受け入れる。
- `Zero.CareSupport.Fhir` が Kernel を参照するのは `ZeroFhirNamespaces` のためだけ。Kernel は本体の診療の型（`PatientId` を含む）も持つので、`Zero.CareSupport.*` と宿主で `PatientId` を使わない既存の反射の試験（`care-followup.md` 4.1）はそのまま効かせる。
- FhirApi は ADR-0002 の入口3つを持つ：`AddFhirApiModule`、`MapFhirApiEndpoints`（この設計では何も登録しない。HTTP の口は 7.3 の時点で足す）、`MigrateAsync`（表がないので何もしない）。
- FhirApi は他のモジュールの表を読まない。読むのは 4.1 の表の公開の口だけ（ADR-0002）。

### 4.2 契約の部品に置く口（`IFhirReadPort`）と、クライアントの決まり方

```
namespace Zero.Contracts.FhirRead;

public interface IFhirReadPort
{
    Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken);
}

// 種類（"Patient" など）、ID（読みのときだけ）、検索の引数（名前と値。値は FHIR の検索の逃がし（\, \| \$ \\）を済ませた文字列。URL の符号化はしない）
public sealed record FhirReadRequest(string ResourceType, string? Id, IReadOnlyList<KeyValuePair<string, string>> Parameters);

// HTTP と同じ意味の状態コードと、FHIR R4 の JSON（リソース、searchset の Bundle、または OperationOutcome）
public sealed record FhirReadResponse(int StatusCode, string Json);
```

- 口は**読むだけ**。書き込みの口はこの契約の部品に置かない（拡張の書き戻しを作るときは、別の口として決め直す。5.2）。
- 医療機関と操作した職員は、要求の値から受け取らない。呼んだ側の要求のスコープの `ITenantContext` と `ICurrentUser`（認証したセッション）から FhirApi が読む（ADR-0015）。
- **クライアントも要求の値から受け取らない**。`FhirReadRequest` にクライアントの項目を置かない（呼ぶ側が名乗れる値にしない）。
- 応答を FHIR の JSON の文字列にするのは、同じプロセスでも外の連携元と同じ読み直しを通すため（3.3 の c）。
- 口を Kernel に置かず別の部品にするのは、Kernel はすべてのモジュールが参照できる（`ModuleStructureTests`）ためで、口の型を参照できる部品を参照の向きの試験で3つに限る（4.1）。

**クライアントの決まり方**（7.1 の2の入力の出どころ）：

FhirApi の中の読みの処理は、クライアントを引数に取る `internal` の形にする。

```
// Zero.Modules.FhirApi の中（internal。ほかのモジュールからは呼べない）
internal sealed record FhirClient(FhirClientId Id, IReadOnlySet<FhirScope> Scopes, IReadOnlySet<Operation> RequiredStaffOperations);
internal sealed class FhirReadService
{
    Task<FhirReadResponse> ReadAsync(FhirClient client, FhirReadRequest request, CancellationToken cancellationToken);
}
```

- `FhirClientId`・`FhirScope` は FhirApi の中の型（`FhirScope` は 7.2 の書き方を解釈して作る。文字列のまま比べない）。
- **同じプロセスの呼び出し**：`AddFhirApiModule` が、`IFhirReadPort` を「内蔵のクライアント `zero-care-support`（7.2）に結び付けた実装」として DI に登録する。この実装は、クライアントを登録のときに固定して持ち、`FhirReadService.ReadAsync(ZeroCareSupport, request, ct)` を呼ぶだけ。呼ぶ側がクライアントを選ぶ道はない。この口を受け取れるのは 4.1 の3つの部品だけなので、「`IFhirReadPort` を受け取れる＝診療支援層」が構造の試験で成り立つ。同じプロセスで2つ目のクライアントが要るとき（たとえば AI の部品）は、口の型を共有せず、別のクライアントに結び付けた別の口（別の型）を足し、その口を使える部品を同じく試験で限る（`IFhirReadPort` の参照を許す一覧を広げない）。
- **HTTP の呼び出し（M6。この設計では作らない）**：HTTP の受け口（FhirApi の `MapFhirApiEndpoints`）が、トークンからクライアントを決め（クライアントの登録の表を引き、失効を確かめる）、`FhirReadService.ReadAsync(<トークンのクライアント>, request, ct)` を直接呼ぶ。HTTP の受け口は `IFhirReadPort`（内蔵のクライアントに結び付いた口）を通さない。7.3 の「受け口だけを足す」は、`FhirReadService` の前に受け口を足すことを指す。
- **試験**：`FhirReadService` を `InternalsVisibleTo`（`Zero.Api.Tests`）で試験から呼び、範囲を減らした試験用のクライアントで 7.1 の2が効くことを確かめる（12.1 の T-Z9）。試験用のクライアントは試験のコードの中だけで作り、製品のクライアントの一覧（7.2）には入れない。

### 4.3 1回の読みの流れ（同じプロセス）

1. 診療支援層の `FhirRestClinicalSource` が `FhirReadRequest` を組み立てる（10.2 の確かめと逃がし）。
2. `IFhirReadPort.ReadAsync`（FhirApi の、内蔵のクライアント `zero-care-support` に結び付けた実装。4.2）が、**新しいサービスのスコープ**を作り、呼んだ側の医療機関と職員をそのスコープに引き継ぐ。新しいスコープは自分の作業の単位（接続とトランザクション）を持つ。呼んだ側のトランザクションが開いていても混ざらない（HTTP で別の要求として読むのと同じ形。`care-followup.md` 4.2 の「連携元の読みは、作業の単位の外で」を、呼んだ側の作りに頼らずに守る）。
3. 新しいスコープで作業の単位を始め（ADR-0012。読み取りだけでもトランザクションの中、ADR-0015）、7.1 の順で認可し、公開の読みの口で業務の型を読み、6節で FHIR に変える。
4. 8.1 の監査を同じトランザクションで積んでコミットし、JSON を返す。監査が書けなければ読みも返さない（ADR-0012 の既存の決定）。
5. 時間の上限：1回の読みは 10 秒（`care-followup.md` 4.2 の連携元の読みの上限と同じ値）。超えたら 503 の OperationOutcome。

## 5. 範囲

### 5.1 基本形（作るもの）

| 読み | 要求 | 必須の引数・制約 | 返すもの |
| --- | --- | --- | --- |
| 機能の宣言 | `metadata` | なし | CapabilityStatement（5.1 のこの表の対話と検索の引数だけを宣言する。`kind=instance`、`fhirVersion=4.0.1`、`format=json`） |
| 患者を番号で引く | `Patient?identifier=<system>\|<value>` | `identifier` がちょうど1つ。system は `ZeroFhirNamespaces.PatientNumber` と一致。value は患者番号の形（`PatientNumber` の解釈を通る） | searchset。0件か1件（患者番号は医療機関の中で一意。ADR-0022）。検査用の数字が合わない値は 0件 |
| 似た患者を数える（#557） | `Patient?phonetic=<カナ>&_summary=count`、`Patient?birthdate=<YYYY-MM-DD>&_summary=count`、両方を並べた形 | `_summary=count` が必須。`phonetic`・`birthdate` は1つずつ、どちらか一方か両方。`identifier` と組み合わせられず、束の entry にもできない | searchset の `total` だけ（`entry`・`link` を出さない）。値の決まりは `care-enrollment.md` 5節、ADR-0062 |
| 患者を読む | `Patient/<id>` | id は `PatientId` の形（uuid） | Patient（6.1）。ないとき・別の医療機関のときは同じ 404 |
| 患者の予定 | `Appointment?patient=<id>&date=ge<日付>` | `patient` がちょうど1つ（`Patient/<id>` か `<id>`）。`date` は `ge`・`gt`・`le`・`lt` の日付（`YYYY-MM-DD`）を0〜2個。`status`（カンマ区切りのコード）は任意 | searchset（6.2） |
| 患者の受診 | `Encounter?patient=<id>&date=ge<日付>` | `patient` がちょうど1つ。`date` は上と同じ。`status` は任意 | searchset（6.3）。取り消した受付も `entered-in-error` で返す（数えるかは読む側が決める。`care-followup.md` 6.2） |
| 患者の検査の指示（#562） | `ServiceRequest?patient=<id>&category=<system>\|LAB&authored=ge<日付>`（または `occurrence=`） | `patient`・`category` がちょうど1つ。`category` は `LAB`（目安は次の行）。`authored`・`occurrence` はどちらか一方を0〜2個 | searchset。要素の一覧と決まりは `missed-lab-follow-up.md` 4.2。検査の名前・値・指示した医師を出さない |
| 患者の次回の受診の目安（#561） | `ServiceRequest?patient=<id>&category=http://terminology.hl7.org/CodeSystem/v2-0276\|FOLLOWUP&authored=ge<日付>` | `patient`・`category` がちょうど1つ。`authored` は0〜2個で、下限の `ge`・`gt` だけ（上限の `le`・`lt` は 400）。`occurrence` は受け付けない。`LAB` と一緒には求められない | searchset。要素の一覧と決まりは `next-visit-follow-up.md` 4.2。`authoredOn` は目安を記録した受診の日。メモ・記録した医師・取り除きの理由を出さない |
| 患者の検査の結果の有無（#562） | `DiagnosticReport?patient=<id>&category=<system>\|LAB&date=ge<日付>` | `patient`・`category` がちょうど1つ。`date` は0〜2個 | 同上。値・検査会社・受付番号を出さない |

共通の決まり：

- **患者ごとの読みに限る**：Appointment と Encounter は `patient` のない検索を受け付けない（400）。集団をまとめて読む口（`patient` なしの検索、`_include`・`_revinclude`、`$everything`、Bulk Data の `$export`）は基本形に入れない（7.3）。
- **知らない引数は 400**（FHIR の `handling=strict` と同じ扱い。黙って無視して広い結果を返さない）。`_count`・`_sort`・`_elements` も基本形では受け付けない。
- **件数の上限**：1回の検索の結果は 500 件まで。超えるときは切り詰めずに 422 の OperationOutcome（`too-costly`）を返す（切り詰めた結果で「先の予定がない」と判定させないため）。400日の範囲の1人の予定・受診では、診療所の規模で超えない見込み。
- 並び：`start`（受診は `period.start`）の古い順、同じなら ID の順。
- `Patient?name=`・`birthdate=` などの名前での検索は入れない。台帳の登録の画面のチケット（`care-followup.md` 10節）で、検索の記録（`patient.searched` と同じ扱い）と一緒に決める。→ #557 で決めた（`care-enrollment.md` 5節、ADR-0062）。一覧を返す検索は入れず、`phonetic`・`birthdate` を `_summary=count` のときだけ受けて件数だけを返す（上の表。#557 で実装した）。

### 5.2 拡張（この設計では作らない）

| 拡張 | 扱い |
| --- | --- |
| Task の読み（identifier・code・status・owner の検索）と条件付きの作成（`If-None-Exist`） | **作らない**。M5 の基本形は、割当・連絡・引継ぎを診療支援層の保存先（`care` スキーマ）に持ち、Task の書き戻しなしで動く（ADR-0007、ADR-0027、`care-followup.md` 3.5）。`metadata` は Task を宣言せず、`Task` への要求は 404（11節） |

**拡張がなくても基本形が動くことの試験**（受入条件2）：12.1 の T-B1・T-B2。診療支援層の連携元の口（`IClinicalSource`）には Task の読み書きのメソッドがなく、作っても呼べない形であることも合わせて確かめる。

**書き戻しを作るときの受入条件**（後のチケットにそのまま写す。E2 報告 2.5節の対策案、#308 受入条件5）：

1. 割当の判定は書き戻しの応答を見てから確定する。作業が作られなかった（201 でない）とき、一致した作業を読み、開いていなければ「割当なし」として利用者に知らせる。件数の「割り当てた」は、開いた作業ができたことを確かめた数にする。
2. 取り消した作業がある予定・患者にも新しい作業を作れる（識別子に割当の回を含めるか、条件を開いた作業だけに一致させる）。診療支援層の重複の鍵（患者ごと・作業の種類ごとに開いた作業は1つ。`care-followup.md` 3.5）と食い違えない。
3. `If-None-Exist` の条件の値は検索の値として逃がし（10.2 と同じ関数）、HTTP では URL の符号化をする。識別子には予定の業務上の識別子（`Appointment.identifier`。6.2）を使い、論理IDを使わない。
4. 書き込みの口は、この設計の読みの口（`IFhirReadPort`）と分け、範囲（7.2）に `system/Task.c` を足すことを、クライアントごとに決める。

### 5.3 #273 の「本体に要る入力」の一覧との照合（受入条件7）

| `care-followup.md` 11.2 の行 | 11.2 の結論 | この設計 | 一致 |
| --- | --- | --- | --- |
| Patient の読みと識別子での検索。表示・電話番号・`active`・`deceased` | 要る | 識別子での検索と読みは作る。表示（氏名・カナ・生年月日・性別）と `active` は出す。**電話番号は出さない**（6.1）。**`deceased` は ZERO に死亡の記録がないので出せない**（6.1） | 違う（2点）。下の注 |
| Appointment の患者・日付での検索。`identifier`・`status`（noshow と cancelled を分ける）・`start`・取り消しの理由 | 要る。`identifier` を必ず出す | 作る。`identifier` を必ず出す。取り消しの理由は種類のコードと決まった表示で出し、職員が書いた文は出さない（6.2） | 一致（理由の文を出さない点は 11.2 の範囲の中。診療支援層が使うのは表示だけ） |
| Encounter の患者・日付での検索。`identifier`・`status`・`class`・`period`・`appointment` の参照 | 要る。`appointment` の検索の口は要らない | 作る。検索の口は作らない | 一致。E2 の基本形の案（`appointment` の検索）は外した（3.1） |
| EpisodeOfCare | 要らない | 作らない（3.5） | 一致。#308 の受入条件1の基本形の案から外した |
| Practitioner | 要らない。外すかは #308 | 作らない（3.1） | 一致 |
| Task | 要らない | 作らない（5.2） | 一致 |
| Patient の氏名・カナ・生年月日での検索 | 登録の画面を作るとき。足すかを #308 で決める | 作らない（5.1 の最後） | 一致 |

違う2点の扱い（どちらを直したか）：

- **電話番号**：本体では、電話番号を返す口は患者を開く口として閲覧の記録（`IPatientAccessAudit.OpenAsync`）を残し、医療機関の設定によっては閲覧の理由を選ばせる（REQ-702 の2、`patients.md` 5節）。機械の読みの口で理由を選ばせる形はまだなく、電話番号を返すと、受付のない患者の電話番号を理由なしに読める道ができる。**この設計（本体の側）を正とし、電話番号は出さない**。診療支援層は電話番号がないときの表示（作業の詳細に「電話番号は患者の画面で確かめる」と出し、本体の患者の画面へ移れる）を持つ。`care-followup.md` 8.1 の詳細の「電話番号（連携元）」は、連携元が出すときだけ出す、と読む（今の実装も `Phone` は空を許す）。電話番号を出す形は 13節の未決。
- **死亡**：ZERO の患者には死亡の記録がまだない（`patients.md`）。出せないので出さない。連携元が本体のとき、`care-followup.md` 6.7 の「連携元で死亡」は起きず、亡くなった患者は職員が台帳を理由 `deceased` で終えるまで抽出され続ける。危険事象として analyst に申し送る（14節）。

## 6. 変換（業務の型 → FHIR R4。ADR-0003。FHIR の形を内部の型にしない）

### 6.1 患者 → Patient

| ZERO | Patient | 注 |
| --- | --- | --- |
| `PatientId` | `id` | 論理IDは内部のID（uuid）。職員には見せない ID だが、API の利用者には見える（ADR-0022 の「モジュールの間・APIの間で患者を指す」）。推測されにくいことには頼らない（認可は 7節） |
| 患者番号（`PatientNumber`。検査用の数字つき） | `identifier`（`system` = `ZeroFhirNamespaces.PatientNumber`、`value` = 番号、`use=usual`） | 診療支援層は患者をこれで指す（ADR-0027） |
| 今の版の氏名（ADR-0029 の分け目があれば姓・名） | `name[0]`：`use=official`、`text` = 氏名、分け目があれば `family`・`given` | |
| 今の版のカナ | `name[1]`：`text` = カナ、拡張 `http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation` = `SYL` | JP Core の書き方。診療支援層の読み（`FhirFacts`）と同じ |
| 生年月日 | `birthDate` | |
| 性別 | `gender`（`male`・`female`・`other`・`unknown` をそのまま） | |
| （なし） | `active` = `true` | ZERO に「使われていない記録」の状態はない。統合（OQ-06）を作るときに、消える側を `false` と `link`（`replaced-by`）で出す |
| 今の版の番号 | `meta.versionId` | 版の行の ID は出さない |

**出さないもの**：住所・郵便番号・電話番号（`address`・`telecom`）、死亡（記録がない）、同一人物の疑いの印（`link`）、版の一覧、訂正の理由。住所・電話番号を出さないことで、この口の応答は患者の検索の結果の行と同じ範囲（`patients.md` 5節の表の1行目）に収まる。同一人物の疑いの印を出さない影響は 13節。

### 6.2 予約 → Appointment（`appointments.md` 9.1 の対応表のうち、出すものを決める）

| ZERO | Appointment | 決定 |
| --- | --- | --- |
| `AppointmentId` | `id`、`identifier`（`system` = `ZeroFhirNamespaces.Appointment`、`value` = 予約ID） | `identifier` は必ず出す（`care-followup.md` 11.2）。予約ID は変わらないので、業務上の識別子として使える |
| いまの状態 | `status`：`booked`・`arrived`・`fulfilled`・`noshow`・`cancelled` | 1対1（`appointments.md` 6.1）。**「来院せず」は `noshow`、「取り消し」は `cancelled`。混ぜない**（HZ-201、受入条件4） |
| 取り消しの理由の種類 | `cancelationReason.coding`（`appointment-cancellation-reason`：`pat`・`prov`・`oth-err`・`other`）と `cancelationReason.text` = **種類の決まった表示**（「患者の都合」「医療機関の都合」「誤って作った予約」「その他」） | **職員が書いた理由の文は出さない**。`cancelled` のときだけ出す |
| 診療日・開始時刻・長さ | `start`（`+09:00` 付き）・`end`・`minutesDuration` | |
| 患者 | `participant`：`actor.reference` = `Patient/<PatientId>`、`required=required`、`status=accepted` | |
| 担当医（あれば） | `participant`：`actor.display` = 表示名だけ、`status=accepted` | Practitioner の参照は出さない（3.1）。表示名は職員の名前で、患者の情報ではない |
| 予約の種類 | `appointmentType.coding`（`system` = `ZeroFhirNamespaces.AppointmentKind`、`consultation`・`test_only`・`nutrition_guidance`） | |
| 診療科 | `serviceType.coding`（`system` = `ZeroFhirNamespaces.Department`、`code` = 診療科の符号、`display` = 名前） | 符号は医療機関ごとのマスタの値で、医療機関をまたいで意味を持たない。Encounter と同じ写し方 |
| 作った時刻 | `created` | |
| 最後の出来事の番号・時刻 | `meta.versionId`・`meta.lastUpdated` | |

**出さないもの**：メモ（`comment`）、職員が書いた取り消しの理由の文、出来事の一覧（前の状態・職員・時刻）、作った職員、冪等キー、同一人物の確かめの印。M5 が使わず、職員が書いた文は患者や家族の事情を含みうるので、本体の外に出す範囲を最小にする（`appointments.md` 9節の冒頭の宿題への答え）。出来事の一覧は `_history`・Provenance で後から出せるが、基本形では出さない（落とす項目として、#307・全量の書き出しの側で持つ）。

### 6.3 受付 → Encounter（`appointments.md` 9.2、`visit-flow.md` 10.8）

| ZERO | Encounter | 決定 |
| --- | --- | --- |
| `EncounterId` | `id`、`identifier`（`system` = `ZeroFhirNamespaces.Encounter`） | |
| 受付の状態 | `status`：受付済み → `arrived`、診察中 → `in-progress`、診察終了・会計待ち → `finished`、取消 → `entered-in-error` | 診察が終われば受診は終わったものとし、会計は受診の状態に入れない。受付の取消は受付の誤りなので `cancelled` でなく `entered-in-error`（`appointments.md` 9.2） |
| （なし） | `class` = `AMB`（`http://terminology.hl7.org/CodeSystem/v3-ActCode`） | ZERO の受付はすべて外来。電話の再診などの区分は ZERO にまだないので出さない |
| 受付の時刻 | `period.start` | `+09:00` 付き。`period.end` は出さない（終わった時刻を持たない） |
| 患者 | `subject` = `Patient/<PatientId>` | |
| 診療科 | `serviceType`（6.2 と同じ写し方） | 診療支援層はまだ絞らない（`care-followup.md` 6.2） |
| 予約 | `appointment` = `Appointment/<AppointmentId>` | 予約から作った受付だけ。取り消した受付でも参照を残す |
| 担当医 | `participant`：`individual.display` = 表示名だけ | |
| 来院の種類（初診・再診） | 出さない | M5 が使わない |

### 6.4 名前空間（`ZeroFhirNamespaces`。Kernel の1か所）

| 定数 | 使う所 | 今の値 |
| --- | --- | --- |
| `PatientNumber` | Patient.identifier.system | `https://zero-emr.invalid/fhir/sid/patient-number` |
| `Appointment` | Appointment.identifier.system | `https://zero-emr.invalid/fhir/sid/appointment` |
| `Encounter` | Encounter.identifier.system | `https://zero-emr.invalid/fhir/sid/encounter` |
| `AppointmentKind` | Appointment.appointmentType | `https://zero-emr.invalid/fhir/CodeSystem/appointment-kind` |
| `Department` | serviceType | `https://zero-emr.invalid/fhir/CodeSystem/department` |

- `.invalid` は仮の値で、公開しない。#307 で、正規URLを Kernel の1つの定数 `ZeroFhirCanonical.Base` にまとめ、上の値と診療支援層の作業の種類のコードと名前空間（`CareSupportCodeSystems`）を、値（パスの形）を変えずにそこから組み立てる形にした（`fhir-interchange.md` 3.3・4.2、ADR-0040）。`Base` の値そのものは #77（製品の名前と公開）の後に決める。
- 患者番号の system は、今は上の ZERO の名前空間だけを出す。JP Core が勧める OID の形（`urn:oid:1.2.392.100495.20.3.51.1` に保険医療機関コード10桁を続けたもの）は、保険医療機関コードを医療機関の設定に持つときに2つ目の identifier として足す（`fhir-interchange.md` 3.4・11節）。値が変わっても、診療支援層の構成（`PatientIdentifierSystem`）を同じ値から作れば合う（10.1）。

### 6.5 予約の自由な文を出さないことの位置づけ

ADR-0027 は、診療支援層を別のプロセスに出すのは実在の外部の連携元につなぐときとした。いまは同じプロセスでも、この口は「本体の外の部品に読ませる口」なので、AI を含む外の部品（M6）に渡る範囲と同じ考えで最小にする。職員の自由な文（予約のメモ・理由、受付の理由、記録の本文）は、基本形の口から出さない。出すときは、そのクライアントの範囲（7.2）に足すかを、M6 の範囲の設計で決める。

### 6.6 検索の値の解釈（本体の側）

- 値は FHIR の検索の逃がし（`\,`・`\|`・`\$`・`\\`）を解いてから確かめる。逃がしていない `,` は「どれか」の区切り、`|` は system と value の区切りとして扱う。
- 患者番号の値は `PatientNumber` の形（数字だけ、長さの上限）、ID は uuid、日付は `YYYY-MM-DD`、状態は FHIR のコードの一覧に限る。
- 日付だけの値（`date=ge2026-01-01` など）は、**日本時間の日付**として本体の側で解釈する（予約・受付の日付は日本時間の診療日。E2 の S20、`care-followup.md` 4.2）。世界時で解釈すると、日本時間の0時〜9時の予定・受診が境目の日に範囲から落ち、「開始が今日以後」の判定（`care-followup.md` 6.5）で今朝の予定を取りこぼしうる。形が違えば 400 の OperationOutcome。文には入力の値を入れない（ログ・応答に患者番号を出さない）。
- 要求の引数（とくに患者番号）をログに出さない。アプリのログには、相関ID・リソースの種類・状態コード・件数だけを出す。

## 7. 認可とトークンの範囲

### 7.1 判断の順（要求のたびに。FhirApi の中）

1. **医療機関**：呼んだ側のスコープの `ITenantContext` から決まる（認証したセッション。ADR-0015）。未設定なら 401 相当の OperationOutcome で何も読まない。要求の値（ID・検索の引数）から医療機関を決めない。
2. **クライアント**：呼んだクライアントが範囲（7.2）に、そのリソースと読み方（`r`・`s`）を持つか。持たなければ 403 と拒否の記録（3と同じ）。クライアントは要求の値でなく、呼ぶ側の登録から決まる（4.2）：同じプロセスでは `IFhirReadPort` の DI の登録に結び付いたクライアント（今は `zero-care-support` だけ）、HTTP（M6）ではトークンのクライアント。
3. **操作した職員**：呼んだ側の `ICurrentUser` が業務画面に進めるセッションの職員で、クライアントに結び付けた操作（7.2 の「職員に求める操作」）のどれかを持つか（Access の `OperationPolicy` で判定。`authorization.md` 3節）。持たなければ 403 と拒否の記録（`access.authorization_denial` と監査の `denied`）。拒否の記録は、呼んだ側から渡された `CancellationToken` で書かない（`CancellationToken.None` か、FhirApi が持つ時間の上限だけの取り消し）。呼んだ側の取り消しで拒否の記録を避けられないようにするため（`lessons.md`「バックエンドとDB」#85）。読みそのものは、取り消されれば返さないので呼んだ側の取り消しに従う。職員のいない呼び出し（夜間の自動の抽出など）は、この設計では受け付けない（13節）。
4. **患者単位**：要求が1人の患者に限られていること（5.1 の「患者ごとの読みに限る」）。`Patient/<id>`・`patient=<id>` の患者がいまの医療機関にいなければ、ないときと同じ 404（読み）か 0件（検索）。行単位のセキュリティ（ADR-0015）がその下で効く。
5. 検索の引数の確かめ（6.6）。

### 7.2 内蔵のクライアントと範囲

範囲の書き方は、SMART App Launch 2.2.0 の範囲にそろえる（出典：https://hl7.org/fhir/smart-app-launch/scopes-and-launch-context.html 、確認日 2026-12-08）。範囲は `patient/`・`user/`・`system/` のどれかで始まり、リソースの種類、`.`、`cruds` の部分の文字列が続く。`r` は1件の読み（vread と履歴を含む）、`s` は検索。`user/` は「利用者が読めるもの」、`system/` は「クライアントのシステムが直接許されたもの（多くは利用者なし）」を表す。この口は `r` のうち履歴（`_history`）を作らない（5.1）。

| クライアント | 範囲（コードの定数。設定では変えない） | 職員に求める操作 | 出す項目の限り |
| --- | --- | --- | --- |
| `zero-care-support`（同じプロセスの診療支援層） | `system/Patient.rs`、`system/Appointment.rs`、`system/Encounter.rs`、`system/ServiceRequest.s`、`system/DiagnosticReport.s`（最後の2つは #562。検索だけ。`ServiceRequest` は、検査の指示と次回の受診の目安（#561）の2種類を読む。似た患者を数える検索（#557）は `system/Patient.rs` の `s` に入り、範囲を足していない） | `care.task.read`・`care.extraction.run`・`care.task.handle`・`care.enrollment.manage` のどれか | 6節の「出さないもの」を出さない。病名・検査の値と名前・処方・記録のリソースは範囲になく、口もない。検査は指示の日付・状態と結果の有無だけ（ADR-0060）。次回の受診の目安は、目安を記録した受診・その日・目安の日・状態だけで、メモ・医師・取り除きの理由は出さない（ADR-0064） |

- `system/` にしたのは 3.4 の理由（抽出の結果を職員で変えない）。ただし本体の側でも職員を確かめるので、職員のいない「機械だけ」の読みにはならない。
- `*`（すべてのリソース）、書き込み（`c`・`u`・`d`）は持たせない。
- 範囲はリソースの種類ごとにしか決められない。`system/ServiceRequest.s` を持つクライアントは、検査の指示と次回の受診の目安の両方を読める。`ServiceRequest` にほかの種類を足すとき・外部のアプリに範囲を開けるときは、読ませてよいかを設計で決め直す（#561）。
- この表は FhirApi の中の定数の一覧（`FhirClients`）で、`IFhirReadPort` の DI の登録はこの表の `zero-care-support` の行を指す（4.2）。表の行を足すのは、クライアントを足す設計の PR（セキュリティのレビューを受ける）に限る。

### 7.3 M6 の外部アプリ向け API と食い違わないこと（受入条件6）

M6 は「外部アプリ向けAPI（範囲を限ったトークン、失効、監査）」（ROADMAP）で、ADR-0005 は「外部アプリは別の限定された認証を使う」とする。この設計は、M6 の設計が次の形を取ることを前提にし、それを妨げない作りにする。M6 の設計がこれと違う形を選ぶときは、この節と ADR-0033 を見直す。

| M6 で決まること | この設計がそろえていること |
| --- | --- |
| クライアントを医療機関ごとに登録し、範囲を登録で限り、失効できる | クライアントと範囲の組で認可する（7.1 の2）。読みの処理（`FhirReadService`）はクライアントを引数に取る形にしてあり（4.2）、M6 ではトークンから決めたクライアントを渡すだけでよい。内蔵のクライアントも同じ表の1行として扱える形（クライアントの識別子と範囲の定数）にしておく |
| トークンは範囲を限り、短い期限で、医療機関に結び付く（要求の値で医療機関を変えられない） | 医療機関は要求の値から決めない（7.1 の1）。HTTP の口を足すときは、トークンから `ITenantContext` とクライアントを決め、7.1 の2以降はそのまま使う |
| 職員の代わりに動くアプリ（`user/`）と、裏で動くアプリ（`system/`）を分ける | 同じ判断の順で、`user/` の範囲なら 7.1 の3を「職員の権限で読めるものだけ」（予約なら `appointment.manage.view` などで種類を絞る）に替える。`system/` の範囲は、登録のときに医療機関の管理者が範囲を明示して許す |
| 集団をまとめて読む（Bulk Data の `$export`、`patient` なしの検索） | 基本形には入れない（5.1）。足すときは、別の範囲として M6 で決める（患者ごとの監査が成り立たないため） |
| 監査にクライアントを残す | いまの監査の表にクライアントの列はない。内蔵のクライアントは1つなので、操作の種類（`fhir.*`）と操作した職員で分かる。M6 で外部のクライアントを足すときに、監査の表に列を足す（`format_version` を上げる。13節） |
| HTTP の口 | `FhirReadService`（4.2）の前に HTTP の受け口（`/fhir/r4/...`。検索は `POST [type]/_search` の本文でも受け、患者番号を URL に入れない道を用意する。`care-followup.md` 8.1 の注と同じ考え）を足すだけで、変換・範囲・認可・監査は同じ実装を通す。受け口は内蔵のクライアントに結び付いた `IFhirReadPort` を通さない（通すと、外部アプリが `zero-care-support` の範囲で読めてしまう） |

診療支援層を別のプロセスに出すとき（ADR-0027 の見直す条件）は、`zero-care-support` を M6 のクライアントの1つとして登録し直し、範囲は 7.2 のまま、運び方を HTTP に替える（10.1 の `IFhirReadPort` の HTTP の実装）。

## 8. 監査（ADR-0012。`AuditAction` に足し、`audit-integrity-chain.md` 12.3 の一覧も直す）

### 8.1 本体の側（FhirApi。連鎖 `audit`）

| 操作の種類 | 患者の欄 | いつ |
| --- | --- | --- |
| `fhir.patient_read` | 必須（読んだ患者） | `Patient/<id>` の読み。番号の検索で1件返したとき |
| `fhir.patient_searched` | なし | 番号の検索で0件のとき |
| `fhir.patient_counted`（#557） | なし | 似た患者を数える検索。拒んだとき・失敗したときも同じ種類。検索の値も件数も入れない |
| `fhir.appointments_searched` | 必須（`patient` の患者） | 予定の検索（0件でも残す） |
| `fhir.encounters_searched` | 必須（`patient` の患者） | 受診の検索（0件でも残す） |
| `fhir.service_requests_searched`・`fhir.diagnostic_reports_searched` | 必須（`patient` の患者） | 検査の指示・結果の有無の検索（0件でも残す。#562） |
| `fhir.follow_up_requests_searched`（#561） | 必須（`patient` の患者） | 次回の受診の目安の検索（0件でも残す）。`category` をほかの引数の誤りより先に読み、`FOLLOWUP` を名乗る要求は、拒んだときもこの種類で残す。`category` のない・知らない `ServiceRequest` の要求の拒否は `fhir.service_requests_searched` |

- 成否は `succeeded`・`denied`（7.1 の2・3で拒んだ）・`failed`。拒んだときの患者の欄は、要求の患者がいまの医療機関にいるときだけ入れる（ほかの医療機関の患者の有無を記録の差で見せない）。
- 操作した利用者は職員（`actor_kind = staff`）。対象（`target_type`・`target_id`）は入れない。検索の引数・件数の中身・名前空間は入れない。
- `metadata` は患者の情報を返さないので記録しない。
- **量**：抽出1回で、台帳の患者1人につき3件（患者・予定・受診）が積まれる。台帳 300人なら 900件。一覧を開くたびに抽出が動く（`care-followup.md` 3.4）ので、1日数回で数千件になる。監査の連鎖は医療機関ごとに1件ずつ書くので、抽出の時間に効く。12.2 で測り、重ければ 13節の「まとめた読み（`batch`）」を検討する。
- `patients.md` 5節の表に、この口を1行足す（14節。住所・電話番号を返さないので `OpenAsync` を呼ばない。記録は `fhir.patient_read`（患者ID必須）で、検索の `patient.searched` より強い）。

### 8.2 診療支援層の側（#326 の対策1）

`care.source_patient_looked_up` を、患者の欄なし・対象なしから、**対象 = `care.source_patient_lookup` の行**（`target_type` = `care_source_patient_lookup`）に改める（3.6）。表は 9節。行と監査は同じトランザクションで書く。連携元の種類（`fixture`・`zero`・将来の HTTP）によらず同じ。

- 連携元が読めなかった（503）・構成がない（409）ときも、引こうとしたことを残す（行の `result` = `source_unavailable`・`not_configured`、監査は `failed`）。
- 「この患者番号を誰が引いたか」の調べ方：`care.source_patient_lookup` を鍵で引き、行の ID で監査の記録を照らす。逆向き（監査の記録から鍵）は `target_id` で行を引く。両方向の照合を試験にする（12.1 の T-L2）。

## 9. データモデル

FhirApi は表を持たない。診療支援層の `care` スキーマに1つ足す。

`care.source_patient_lookup`（登録の前の確かめで連携元の患者を引いた記録。追記だけ。性格「確定版・保存期間あり」。`zero_app` は SELECT・INSERT だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | NOT NULL、行単位のセキュリティ（ADR-0015） |
| `id` | `uuid` | 主キー `(tenant_id, id)` |
| `patient_key_system` | `text` | NOT NULL、長さの CHECK（`care.enrollment` と同じ） |
| `patient_key_value` | `text` | NOT NULL、長さの CHECK（同上） |
| `looked_up_by` | `uuid`（`StaffId`） | NOT NULL |
| `looked_up_at` | `timestamptz` | NOT NULL、既定 DB の時計 |
| `result` | `text` | NOT NULL、CHECK（`readable`・`inactive`・`deceased`・`not_found`・`ambiguous`・`key_system_mismatch`・`malformed`（ここまでは Core の `SourceState` の符号と同じ）・`source_unavailable`・`not_configured`） |

- 索引：`(tenant_id, patient_key_system, patient_key_value, looked_up_at)`（鍵で引くため）。
- 氏名・生年月日など、引いた結果の表示は保存しない（`care-followup.md` 5.3）。
- 書き出し（ADR-0028、`tenant-export.md`）では、`care` の他の表と同じ扱い（M5 の区切りで範囲を決める。ROADMAP の M5 の終了条件）。
- 新しい確定版の表なので、移行・権限の一覧と同じ PR で関門の規則（`DatabasePrivilegeRules.cs`）に性格を載せる（lessons「バックエンドとDB」。`gate-change-approved` が要る）。

## 10. 診療支援層の側の変更

### 10.1 連携元の種類 `zero` と `FhirRestClinicalSource`

- `CareSupport:Sources:<医療機関コード>:Kind` に `zero`（本体を連携元にする）を足す。`zero` はどの環境でも選べる（架空のデータでない）。`PatientIdentifierSystem` は `zero` のとき省き、`ZeroFhirNamespaces.PatientNumber` を使う（書かれていて違えば起動を止める）。資格情報は要らない（同じプロセス。HTTP の連携元の資格情報は 13節）。
- `FhirRestClinicalSource`（`Zero.CareSupport.Fhir`）が `IClinicalSource` を実装する：
  - `FindPatientAsync`：`Patient?identifier=<system>|<value>`。0件 → `NotFound`、2件以上 → `Ambiguous`、`active=false` → `Inactive`、`deceased` → `Deceased`。
  - `ReadAppointmentsAsync`・`ReadEncountersAsync`：`patient=<論理ID>&date=ge<基準日−400日>`。
  - 応答の JSON は、架空の連携元と同じく**厳しい読み方で読み直す**（`care-followup.md` 4.3）。応答の状態コードの扱い：200 → 読む、404（検索では起きない）・400・403・422・5xx → `ClinicalSourceUnavailableException`（読めた分も使わない。`care-followup.md` 6.1 の4）。1件のリソースの形の崩れ → `ClinicalSourceRecordMalformedException`（既存の扱い）。
  - searchset の `Bundle.link` に `next`（続きのページ）があれば、`ClinicalSourceUnavailableException`（読めた分も使わない）。続きを読まずに進むと、2ページ目にある最後の予定を見落として抽出から漏れるため。本体の口はページに分けない（5.1。超えれば 422）ので `zero` では起きないが、同じクラスを外の HTTP の連携元にも使うため、ここで決めておく。続きを読む形は、HTTP の連携元を作るときに決める。
  - 運び方は `IFhirReadPort`。HTTP の連携元を作るときは、同じクラスに HTTP の `IFhirReadPort` の実装を渡す（URL の符号化はその実装の中だけで行う）。
- `fixture` の連携元はそのまま残す（試験と e2e で使う）。

### 10.2 検索の値の確かめと逃がし（#326 の対策3）

- `SourcePatientKey`・`SourceRef` の値は、境界の型で文字の種類と長さを限る（#273 で入れた確かめのまま）。
- 検索の値を組み立てるのは1つの関数だけにし、FHIR の検索の値で意味を持つ `\`・`,`・`|`・`$` を `\` で逃がす（`\` を最初に）。逃がしは system と value に別々にかけてから `|` でつなぐ。
- 本体の側（6.6）はこれを解いてから形を確かめるので、逃がしの漏れは 400 になり、別の患者の検索にはならない。

### 10.3 電話番号がないときの表示

連携元が電話番号を出さない（`zero` のとき）作業の詳細は、電話番号の欄に「電話番号は患者の画面で確かめてください」と出し、本体の患者の画面（患者番号で検索する画面）へ移れるようにする。患者を開くのは本体の画面で、閲覧の記録と理由はそこで残る。画面の細部は `care-followup.md` 12節に画面設計担当が足す（14節）。

## 11. 失敗したとき・誤って使われたときの扱い

| 状況 | 本体の口の応答（OperationOutcome） | 診療支援層の扱い |
| --- | --- | --- |
| 知らない引数・形の違う値・`patient` のない検索 | 400（`issue.code` = `invalid`・`not-supported`） | 連携元が読めない（503 `care-source-unavailable`）。診療支援層の組み立ての誤りなので、抽出は何も書かない |
| 基本形にないリソース（Task・EpisodeOfCare・Practitioner・Condition など） | 404（`not-supported`） | 呼ぶメソッドがない |
| 基本形にない読み方（`_history`・`$everything`・書き込み） | 405 | 同上 |
| クライアントの範囲の外 | 403（`forbidden`）、拒否の記録 | 読めない |
| 職員が診療支援層の操作を持たない | 403（`forbidden`）、拒否の記録 | 診療支援層の口は先に自分の操作で 403 にしているので、ここに来るのは診療支援層の誤り |
| 医療機関が未設定 | 401 相当（`login`） | 読めない |
| 別の医療機関の患者の ID・番号 | 読みは 404、検索は 0件（ないときと同じ本文。ADR-0015） | `NotFound` |
| 結果が 500 件を超える | 422（`too-costly`）。切り詰めない | 読めない。抽出を止め、件数を誤って判定しない |
| 時間切れ（10秒）・DB の失敗・監査が書けない | 503（`transient`） | 読めない（503） |
| 患者番号の検査用の数字が合わない | 0件 | `NotFound`（登録の前の確かめで「見つからない」） |
| 呼んだ側のトランザクションが開いている | 混ざらない（4.3 の2。別のスコープ） | ― |
| 呼んだ側が読みの途中で取り消す | 読みは返さない。拒否の記録はそれでも書く（7.1 の3） | 読めない |
| 連携元の searchset に続きのページ（`next`）がある | （本体の口では起きない） | 読めない（10.1） |

## 12. どう確かめるか

### 12.1 自動の試験（実DB。`tests/Zero.Api.Tests/FhirApi/` と `tests/Zero.Api.Tests/CareSupport/`）

受入テストは qa が実装より先に書く（リスクA）。試験の名前は受入条件の番号（`AC1`〜`AC7`）か、下の符号を含める。

範囲（受入条件1・7）：

- T-R1：`metadata` が Patient（read・search の `identifier` と、件数だけの `phonetic`・`birthdate`。#557）・Appointment（search の `patient`・`date`・`status`）・Encounter（search の `patient`・`date`・`status`）だけを宣言し、Task・EpisodeOfCare・Practitioner を宣言しない。
- T-R2：Task・EpisodeOfCare・Practitioner・Condition への要求が 404、`Patient/<id>/_history` が 405。
- T-R3：知らない引数（`_count`・`name`・`appointment` など）が 400。`patient` のない Appointment・Encounter の検索が 400。

Appointment（受入条件4）：

- T-A1：同じ患者に「予約済み・来院・受診済み・来院せず・取り消し」の予約を1つずつ作ると、`status` がそれぞれ `booked`・`arrived`・`fulfilled`・`noshow`・`cancelled` で返る。**来院せずと取り消しが別の値で返る**。
- T-A2：来院せずを戻した予約は `booked`、受付を取り消して戻った予約は `booked` で返る（`appointments.md` 6.1 の遷移）。
- T-A3：取り消した予約の `cancelationReason` が種類のコードと決まった表示だけで、職員が書いた理由の文とメモが応答の JSON のどこにも現れない（架空の文字列で探す）。
- T-A4：`identifier` がすべての Appointment にあり、Encounter の `appointment` の参照が、その予約から作った受付にだけあり、取り消した受付にも残る。取り消した受付は `entered-in-error`。

拡張なしの基本形（受入条件2）：

- T-B1：連携元の種類を `zero` にした医療機関で、`care-followup.md` 9.2 の時間を進める通し試験（CASE-02 の (b)：予定→取り消し→未受診→抽出→割当→連絡→引継ぎ→予約を取って閉じる）が、本体の予約・受付の API で作ったデータで通る。本体に Task の口がない状態で通ることを、T-R2 と同じ試験の中で確かめる。
- T-B2：T-B1 の間に本体の口に来た要求が、Patient・Appointment・Encounter の読みだけである（口の呼び出しを記録して確かめる）。
- T-B3：`FhirRestClinicalSource` が、`Bundle.link` に `next` のある searchset を受けると「連携元が読めない」にし、読めた分を使わない（10.1。試験用の口の実装で応答を作る）。

認可と分離（受入条件6）：

- T-Z1：医療機関 A の職員の要求で、医療機関 B の患者の ID の `Patient/<id>` が、存在しない ID と同じ 404・同じ本文。B の患者番号の検索が 0件。`Appointment?patient=<Bの患者>` が 0件。
- T-Z2：診療支援層の操作を1つも持たない職員（管理者）のセッションで呼ぶと 403 と拒否の記録。`care.task.read` を持ち `care.enrollment.manage` を持たない管理栄養士も読める（範囲は職員の操作の種類によらない）。
- T-Z3：管理栄養士と医事職員が同じ台帳で抽出を動かすと、同じ件数・同じ患者が拾われる（3.4。管理栄養士に見えない種類の予約を含むデータで）。
- T-Z4：職員のいない呼び出し（`ICurrentUser` が空）は 401 相当で何も読まない。
- T-Z5：要求の引数に医療機関とクライアントを入れる道がない（`FhirReadRequest` と `IFhirReadPort.ReadAsync` の引数に、医療機関・クライアントの項目がない）ことを、型の反射で確かめる。
- T-Z6：Patient の応答に `address`・`telecom`・`deceased`・`link` がない（住所・電話番号を入れた架空の患者で、文字列が JSON に現れない）。
- T-Z7：同じ読みの2人の患者（同姓同名・別の生年月日）で、一方の患者番号の検索が他方を返さず、`Appointment?patient=` が他方の予約を返さない。
- T-Z8：呼んだ側がトランザクションを開いたまま `IFhirReadPort` を呼んでも、読みと監査は別のトランザクションでコミットされ、呼んだ側の取り消しで監査が消えない。
- T-Z9：範囲が `system/Patient.rs` だけの試験用のクライアント（4.2 の「試験」）で `FhirReadService` を呼ぶと、`Patient?identifier=` は 200、`Appointment?patient=`・`Encounter?patient=` は 403 で、拒否の記録（`denied`）が残る。範囲が `system/Patient.s` だけのクライアントでは `Patient/<id>` が 403。職員の操作は揃えた状態で確かめる（7.1 の2が何もしなければ落ちる試験にする）。
- T-Z10：DI から受け取った `IFhirReadPort` は、内蔵のクライアント `zero-care-support` で判定される（同じ要求で、T-Z9 の試験用のクライアントと結果が違う）。
- T-Z11：拒否の記録は、呼んだ側の `CancellationToken` を取り消した状態でも残る（7.1 の3）。

監査（受入条件6、#326 の対策1）：

- T-L1：登録の前の確かめ（`POST /api/care/source-patients/lookup`）で、`care.source_patient_lookup` に鍵・職員・結果の行が1つでき、監査 `care.source_patient_looked_up` の対象がその行を指す。連携元が読めないときも行（`source_unavailable`）と `failed` の監査が残る。
- T-L2：患者番号から監査の記録を、監査の記録から患者番号を、それぞれたどれる（両方向）。監査の表と行のどちらにも氏名・生年月日が入らない。
- T-L3：`zero` の連携元で、Patient の読み・予定・受診の検索のたびに `fhir.*` の監査が患者IDつきで1件ずつ残り、0件の予定の検索でも残る。拒んだ要求は `denied`。

値の確かめと逃がし（#326 の対策3）：

- T-E1：`,`・`|`・`$`・`\` を含む値の逃がしと解きの往復（単体）。逃がしていない `|` を2つ含む値が 400。
- T-E2：検査用の数字の誤った患者番号が 0件。数字以外・長すぎる値が 400 で、応答とログに値が現れない。
- T-E3：`date` に時刻・タイムゾーン・知らない接頭辞（`sa` など）が来ると 400。
- T-E4：日本時間の0時〜9時に始まる予定・受診が、その日本時間の日付の `date=ge<日付>` に含まれ、前日の `date=lt<日付>` に含まれない（6.6 の境目）。

構造：

- T-S1：`ModuleStructureTests` が、`Zero.Modules.CareSupport` が FhirApi・Patients・Reception を参照しないこと、`Zero.Modules.FhirApi` の参照が 4.1 の一覧どおりであること、**`Zero.Contracts.FhirRead` を参照するアセンブリの集合が、ちょうど {`Zero.Modules.FhirApi`・`Zero.CareSupport.Fhir`・`Zero.Modules.CareSupport`} と一致する**ことを確かめる。調べるアセンブリは名前で絞らず、試験の出力にある `Zero.*` のアセンブリを試験の部品（`.Tests` で終わるもの）を除いてすべて集める（4.1）。集めた中に `Zero.Api`・`Zero.ReceiptSystem.Mock`・`Zero.Contracts.FhirRead` と3つの部品があることも確かめる（集め方が壊れて何も調べずに通るのを防ぐ）。変異（一時的に参照を足して落ちるのを見る）で、(1) 名前の決まりの外の部品（`Zero.ReceiptSystem.Mock`、または試験のために一時的に足す `Zero.Probe` のような部品）が口の型を使うと落ちること、(2) `Zero.Api` が口の型を使うと落ちることを一度ずつ確かめ、実装の PR の「確かめたこと」に書く。
- T-S2：`care.source_patient_lookup` に UPDATE・DELETE ができない（`zero_app`）。目録の試験・分離の試験の対象に入る。

### 12.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- 架空の医療機関で、連携元を `zero` にして、本体の画面で予約を作り・来院せずにし・取り消し、受付を作って取り消してから、診療支援層の一覧を開き、拾われた患者・最終受診日・最後の予定（来院せずと取り消しの区別）が、本体の予約の画面と食い違わないことを目で確かめる。
- 作業の詳細で電話番号の代わりに 10.3 の表示が出て、本体の患者の画面に移れる。
- 台帳 300人（架空）で抽出1回の時間と監査の件数を測り、PR に書く（8.1 の量）。10秒の上限・一覧を開く時間の目安に収まらなければ、13節の `batch` のチケットを PM に出す。
- アプリのログに患者番号・氏名が出ていない（ログを取り込んで架空の値で探す）。

### 12.3 確かめないこと（理由）

- 外部の FHIR の検証器（JP Core のプロファイル）に通すこと：#307 が製品の検証の試験を作る。この口の応答も、#307 の試験の対象に足す（14節）。
- HTTP の口・トークン：この設計では作らない（7.3）。

## 13. 未決事項

| 項目 | いつ・誰が決めるか |
| --- | --- |
| 電話番号を標準の口で出す形（閲覧の記録と理由の扱い、範囲を分けるか） | M5 の要求（analyst）で、受診の間の電話の業務の流れと合わせて。それまで出さない（5.3） |
| 職員のいない読み（夜間の自動の抽出）の主体と範囲 | 夜間の抽出のチケット（`care-followup.md` 10節） |
| 監査にクライアントの列を足す | M6 の外部アプリ向け API の設計 |
| HTTP の口、トークン、クライアントの登録と失効、HTTP の連携元の資格情報の置き場所（#326 の対策2） | M6、または診療支援層を別のプロセスに出すとき（ADR-0027 の見直す条件）。資格情報は設定ファイルに置かず、環境変数か秘密の保存先から読む（#326 のまま、本番前） |
| 抽出の読みをまとめる（FHIR の `batch`、患者ごとの3回を1回に） | 12.2 の測定（PR #414）で、台帳約600〜750人で上限に届くと分かった。#417 で設計した（`docs/specs/fhir-read-batch.md`、ADR-0034） |
| 同一人物の疑いの印を `Patient.link`（`seealso`）で出すか | 二重登録の患者の受診が別の番号に付き、台帳の番号の側では「受診なし」になる（多めに拾う側の誤り）。M5 の要求で、診療支援層に見せるかと一緒に |
| 製品の正規URL（`ZeroFhirCanonical.Base` の値）、患者番号の system（JP Core の OID の形） | `fhir-interchange.md` 11節（正規URLの値は #77 の後、OID の形は保険医療機関コードを持つとき） |
| Practitioner、JP Core のサーバーの宣言のほかのリソース | #307・M6 で使う部品ができたとき |
| 検査の指示と結果の有無（`ServiceRequest`・`DiagnosticReport` の検索） | #562（M5-08）。→ `missed-lab-follow-up.md` 4節・ADR-0060 で決めた。`zero-care-support` の範囲に `system/ServiceRequest.s`・`system/DiagnosticReport.s` を足す。検査の値・名前は出さない。5.1・7.2・8.1 の表は実装の PR で揃える |

## 14. 申し送り

- PM へ：#326 の対策1・3は、この設計の実装で片付く（8.2・10.2）。対策2（HTTP の連携元の資格情報）は残る。#326 の本文をそう直すか、実装の PR で #326 を「対策1・3済み」と書くよう、実装のチケットの受入条件に入れる。
- analyst へ：(1) `hazards.md` に「連携元が本体のとき、ZERO に死亡の記録がないため、亡くなった患者が台帳を終えるまで抽出され、家族に連絡が行きうる」を足す（5.3、対策は台帳を終える操作と、死亡の記録を作るときに `deceased` を出すこと）。(2) 「二重登録の患者では、別の番号の受診が数えられず多めに拾われる」を足す（13節）。(3) M5 の要求で、管理栄養士が診療支援層を通して栄養指導以外の予約の日と状態を見ることを許すか（3.4）、電話番号を診療支援層に出すか（5.3）を決める。(4) 「電話をかけるために本体の画面で開いた患者が、作業の患者と別人で、別の患者に電話し、元の作業を『つながった』で閉じる」を、HZ-001・002 の新しい入口として足す（10.3。対策は、移るときに患者番号を画面が引き継いで職員に打たせないことと、開いた患者の番号・氏名・生年月日を作業の患者と並べて照らせること）。(5) 実装の PR で、HZ-201・HZ-204 の「まだ確かめていないこと（#308）」を T-A1〜T-A4 の試験の名前で「確かめている試験」に移し、HZ-203 の「本体へ書き戻す場合」の対策を 5.2 を指す形にし、HZ-011 に T-Z1 を書く。
- ux-designer へ：`care-followup.md` 12節の作業の詳細に、電話番号がないときの表示と本体の患者の画面への移り方（10.3）を足す。移るときは患者番号を画面が引き継ぎ（職員に打たせない。患者番号を URL に入れない `care-followup.md` v0.3 の決定と両立する形で）、開いた患者の番号・氏名・生年月日を作業の患者と並べて照らせるようにする（15節の順3の受入条件に入れる）。
- #307 の設計へ：FHIR の変換は `Zero.Modules.FhirApi` に足し、正規URLを `ZeroFhirNamespaces` にまとめ（`CareSupportCodeSystems` を含む）、この口の応答（6節）を製品の検証の試験の対象に入れる。往復変換の Patient（版ごと＋Provenance）は、この口の Patient（今の版の識別情報だけ）と別の変換として持ってよい。
- PM へ（M5 の要求のチケット）：3.4 の代償（管理栄養士が栄養指導以外の予約の日と状態を見られる）を確かめることを、M5 の要求のチケットの受入条件に書く（申し送りだけで終わらせない）。
- M6 の設計へ：外部のクライアントを足すとき、番号の検索で0件の `fhir.patient_searched` の記録の形（クライアントの列と合わせて）を決める（総当たりの検索の跡を残すため。いまの呼び手は診療支援層だけで、`care.source_patient_lookup` に鍵が残るので足りる）。
- `patients.md` 5節の表に、この口の行を足す（このPRで足した）。`audit-integrity-chain.md` 12.3 の一覧に `fhir.*` の4つと `care_source_patient_lookup` を足すのは実装の PR で行う。

## 15. 実装の進め方とリスク区分（PM への提案）

| 順 | 中身 | 担当 | 区分の案 | 依存 |
| --- | --- | --- | --- | --- |
| 1 | 契約の部品 `Zero.Contracts.FhirRead` の口、Kernel の名前空間、Patients・Reception の公開の読み（`FindByNumberAsync`・`IAppointmentDirectory`・`ListForPatientAsync`）、`Zero.Modules.FhirApi`（クライアントと範囲・変換・認可・監査）、12.1 の T-R・T-A・T-Z・T-E2〜T-E4・T-L3・T-S1。受入条件に、`ModuleStructureTests` が名前で絞らずすべての `Zero.*`（試験の部品を除く）を調べる形にすることと、許す参照の一覧に `Zero.ReceiptSystem.Mock`（Kernel・BillingLink）と `Zero.Api` の行を足すこと（4.1）を入れる。また、読みの種類ごとに職員に求める操作を分けるか（#410 のセキュリティの推奨1。番号の検索は登録の前の確かめと抽出の操作に限る、など）を決めて書く | developer（受入テストを先に qa） | A | この設計メモと ADR-0033 の取り込み |
| 2 | 診療支援層：`FhirRestClinicalSource`、連携元の種類 `zero`、検索の値の逃がし、`care.source_patient_lookup` と監査、12.1 の T-B・T-L1・T-L2・T-E1・T-S2。受入条件に、連携元 `zero` が死亡を出さないことを抽出の条件の表示 `limitations`（`care-followup.md` 8.1）に出すことを入れる（5.3） | developer（受入テストを先に qa） | A | 1 |
| 3 | 作業の詳細の電話番号の表示（10.3） | ux-designer → developer | B | 2 |

1・2 を1つの PR にするか分けるかは PM が決める。実装の PR には、臨床安全とセキュリティのレビューをかける（`design-and-verification.md` 2.2）。

## 16. 実装で決めたこと（#308 の実装の PR）

設計メモが名前や細部を決めていなかったもので、実装で決めたもの。レビューで違えば、設計メモか実装のどちらかを直す。

| 項目 | 決めたこと |
| --- | --- |
| 拒否の記録の口 | Access に公開の口 `IAuthorizationDenialLog.RecordAsync(操作の符号, ct)` を足した（医療機関・利用者は `ITenantContext`・`ICurrentUser` から）。操作の符号は監査の種類と同じ `fhir.*`。拒否の記録と監査（`denied`）は同じトランザクションで、時間の上限（10秒）だけの取り消しで書く（7.1 の3） |
| 認可の確かめの順 | 医療機関・職員（401）→ 種類の振り分け（404・405。読みでないので記録しない）→ クライアントの範囲（7.1 の2）→ 職員の操作（7.1 の3。`IStaffDirectory.CanStaffPerformAsync`）→ 引数の確かめ（400）→ 患者。引数の解釈は権限の確かめの前に行うが、400 を返すのは権限の確かめの後（拒否の記録の患者の欄に、形の正しい患者IDを使うため） |
| `fhir.*` の監査の患者の欄 | 種類としては患者を必須にしない（`AuditAction` の `requiresPatient` を立てない）。拒んだ要求で患者がいまの医療機関にいないときに患者の欄を空にするため（8.1）。成功の記録は、`patient_searched` の0件のときを除き、必ず患者を入れる。患者が見えない（別の医療機関・ない）読みと検索は、患者の情報を返さないので記録しない（404・0件） |
| 読みの種類ごとに職員に求める操作を分けるか（15節の順1、#410 のセキュリティの推奨1） | この PR では分けない。どの読み（Patient の番号の検索・Appointment・Encounter）も、7.2 の「職員に求める操作」のどれか1つを持てば通す（T-Z2 のとおり、`care.task.read` だけの管理栄養士も読める）。理由：抽出の結果が誰が動かしたかで変わらないようにする（3節の選んだ案）ため。読みの種類で絞る形は、M6 の `user/` の範囲（7.3）を足すときに改めて決める |
| 件数の上限を超えたとき | 422 と、監査 `failed`（患者つき）。`status` の絞り込みは上限の判定の後に行う（上限は期間の中の全件で数える） |
| `IAppointmentDirectory`・`IEncounterDirectory.ListForPatientAsync` | 引数を `(PatientId, DateOnly? fromDate, DateOnly? toDate, int limit, ct)` にした（`date` の ge・gt・le・lt を、日本時間の診療日の閉じた範囲に直して渡す）。`AppointmentSnapshot` は職員が書いた文（メモ・理由の文）と作った職員を持たない（`appointments.md` 4.2 の列挙から外した。口から渡さなければ出しようがない） |
| 患者番号の値の形 | 半角の数字 1〜18 桁だけ（全角・空白・ハイフンは 400。画面の入力の正規化はしない）。形が正しく検査用の数字が合わないものは 0件 |
| `identifier` の system が違う | 400（0件にしない） |
| `Encounter.serviceType` | FHIR R4 では 0..1 の CodeableConcept（配列でない）なので、1つの CodeableConcept で出す |
| 空の searchset | `entry` を出さない（FHIR の JSON は空の配列を持たない） |
| 連携元 `zero` の制約の表示 | 抽出の条件の `limitations` に、連携元（本体）に死亡の記録がないことを出す（15節の順2） |
| `Zero.CareSupport.Fhir` の Kernel の参照 | 許すが使わない（名前空間の定数は宿主の連携元の構成で使う） |

## 改訂の記録

- 2026-12-08：v0.1。構造・データ・API を書いた（#308）。
- 2026-12-08：v0.2。#410 のセキュリティの必須1を受け、クライアントを要求の値でなく呼ぶ側の登録（同じプロセスでは DI の登録、HTTP ではトークン）で決める形にし（4.2・7.1・7.3）、口を契約の部品 `Zero.Contracts.FhirRead` に移して使ってよい部品を構造の試験で3つに限った（4.1・T-S1）。範囲の足りない試験用のクライアントの試験（T-Z9〜T-Z11）を足した。あわせて推奨のうち、拒否の記録を呼んだ側の取り消しで書き損じないこと（7.1）、日付を日本時間で解釈すること（6.6・T-E4）、続きのページがあれば読めない扱いにすること（10.1・T-B3）、申し送り（14・15節）を足した。
- 2026-12-08：v0.3。#410 のセキュリティの必須1（30a7ccd 対象）を受け、構造の試験が名前の決まりの外の部品（`Zero.Api`・`Zero.ReceiptSystem.Mock`・今後の AI の部品）を調べない穴を塞いだ。調べる部品を名前で絞らず、口の型を参照する部品の集合が許した3つとちょうど一致することを確かめる形にし、`Zero.Api` の例外を外した（4.1・T-S1）。変異の確かめを、名前の決まりの外の部品と `Zero.Api` に参照を足して落ちることにした。`Zero.ReceiptSystem.Mock` と `Zero.Api` の行を許す参照の一覧に足すことを順1の受入条件にした（15節）。反射で口を使う道が残ることを既知の限界として書いた（4.1、ADR-0033）。
- 2026-12-08：v0.4（#308 の実装。developer）。実装で決めた細部を16節に書いた。
- 2026-12-08：13節の「抽出の読みをまとめる」の行を、#417 の設計メモ `fhir-read-batch.md` と ADR-0034 を指すようにした。
- 2026-12-22：13節に、検査の指示と結果の有無の読み（#562）の行を足した。
- 2026-12-24：5.1 の名前での検索の行に、#557 の設計（`care-enrollment.md`、ADR-0062）の行き先を書き足した。
- 2026-12-24：#557 の実装の PR で、似た患者を数える検索（`phonetic`・`birthdate` と `_summary=count`）を 5.1 の表に、監査の種類 `fhir.patient_counted` を 8.1 に足し、7.2 と 12.1 の T-R1 をそろえた。
- 2026-12-25：#561（M5-07）の実装の PR で、5.1・7.2・8.1 に次回の受診の目安の検索（`ServiceRequest` の `FOLLOWUP`）を足した。範囲の行は増えていない（`system/ServiceRequest.s` で両方を読む）。
