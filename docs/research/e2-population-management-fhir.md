# 実験E2：標準の形式の架空データだけで動く患者集団管理の一例

確認日：2026-12-04（#249。ロードマップの M2.5「実験 E2」）

## 1. 問いと結論

問い：FHIR（JP Core の形）の架空の糖尿病の患者の集団だけを入力にして、ZERO の内部のテーブルを使わない小さなプログラムで「受診予定日を過ぎても受診のない患者を抽出し、担当に割り当てる」が動くか。予定日と割当をどのリソースで表し、何が足りず、割当をどう書き戻し、どんな独自の拡張が要ったか（FHIR の extension と、ADR-0007 の意味の拡張の両方。下の言葉の使い分けを参照）。

この報告での言葉の使い分け（PR #255 の設計のレビューを受けて足した）：

- **FHIR の extension**：FHIR のリソースに独自の項目を足す仕組み（StructureDefinition で定義する拡張）。この報告で「extension」と書くときはこちらだけを指す。
- **ADR-0007 の「拡張」**：ADR-0007 の決定にある、診療支援層と本体のつなぎ方の二段のうちの上の段。「基本形：国の標準と同じ形式とAPI（FHIR / JP Core …）だけで動く」「拡張：診察画面への組み込み、書き込み、イベント通知など、標準で足りない機能は、自作本体の上でだけ使える拡張にする」。この報告では「ADR-0007 の拡張」と書く。ADR-0007 は「どの機能に拡張が必要だったかを記録する」ことも求めているので、その一覧を 2.8節に置いた。

結論：

1. **抽出と割当の判定は、FHIR R4 の標準のリソースと検索の口から読んだ値だけで動いた**。架空の57人（筋書きを決めた27人、種から作った30人）で、筋書きの期待との不一致は0件、検証の誤りも警告も0件だった（2.3節）。**FHIR の extension は1つも要らなかった**。要った独自の定義は、**作業の種類のコード1つ**（Task.code）と、**作業の識別子の名前空間1つ**（Task.identifier.system）だけだった。ただし、これは「ADR-0007 の拡張が要らなかった」という意味ではない（結論6）。
2. **ただし、使ったリソースの半分は JP Core 1.2.0 の外にある**。受診予定日の Appointment、管理対象の登録と主担当の EpisodeOfCare、割当の Task は、JP Core 1.2.0 にプロファイルがなく、JP Core のサーバーの CapabilityStatement（サーバーが備える機能の宣言）にも載っていない。JP Core の範囲にあるのは Patient・Practitioner・Encounter だけだった（2.2節）。**「JP Core に沿った API だけ」では、この業務は組めない**。FHIR R4 本体のリソースまで使えば組める。
3. **JP Core の範囲だけで予定日を表す形（Encounter の status=planned）も試したが、情報が落ちた**。Encounter.status には「来院せず（noshow）」がなく、取り消しと区別できない。このため、予定日に来なかった患者（S09）を拾えなかった（2.4節）。予定日の表し方は Appointment が要る。
4. **割当の書き戻しは、Task の条件付きの作成（If-None-Exist）で、開いた作業を二重に作らずに書けた**。同じ書き戻しを2回送っても、抽出をやり直しても、作業は増えなかった（2.5節）。**ただし、同じ予定への作業を取り消した（cancelled）患者では、プログラムは「割り当てた」と判定したのに、サーバーには何も作られなかった**（S26。条件付きの作成は識別子だけで照らすので、取り消した作業に一致して何もしない）。誰の作業にもならないまま、抽出の件数では割当済みに見える。また、同じ予定への作業を完了（completed）にした患者は、その後も来なくても、同じ予定では以後ずっと「割当済み」になり拾い直されない（S27）。製品での対策案は 2.5節と 5節の2。さらに、条件付きの作成を備えるかはサーバーの任意で、JP Core のサーバーの宣言には Task がそもそもない。書き込みは ADR-0007 では「拡張」に当たる（結論6）。
5. **抽出の条件（予定日と受診の有無）では拾えない患者がいた**。予定を取り消して取り直していない患者（S10）と、前回は来たが次の予定を立てていない患者（S25）は、どちらの形でも抽出されない。これは表し方の問題でなく、条件の問題である（2.6節）。また、「受診あり」は予定日の前倒しの許容より後の外来の受診ならどれでも数えるので、予定日の後に別の用件で受診した患者は、糖尿病の継続受診が途切れていても拾えない（2.6節）。
6. **「M5 の基本形（標準の形式とAPIだけで動く）が成り立つか」の答えは、ADR-0007 の「FHIR / JP Core」をどう読むかで変わる**（2.8節）。(i) JP Core の外の FHIR R4 本体のリソース（Appointment・EpisodeOfCare）も「FHIR」に含めて読むなら、**抽出（読み）は基本形で成り立つ**。(ii) JP Core（とそのサーバーの宣言）の範囲に限って読むなら、予定日・管理対象の登録が表せず、**抽出も基本形では成り立たない**。どちらの読みでも、**割当の本体への書き戻し（Task の作成）は ADR-0007 の「拡張」（書き込み）に当たり、基本形の外**である。この報告では (i) の読みで実験を組んだ。どちらの読みが ADR-0007 と構想の意図に合うかは方針の解釈なので、この報告では決めない（4節）。

## 2. 調べたこと

### 2.1 方法

- 実験のコードは `experiments/e2-population-management/` に置いた。製品のソリューション（`Zero.slnx`）には入れず、CI でもビルドしない。ZERO の製品のプロジェクトも参照しない。部品は E1 と同じ版（`Hl7.Fhir.R4` 6.9.0、`Firely.Fhir.Validation.R4` 3.7.0、`Firely.Fhir.Packages` 6.3.0）を、このフォルダの `Directory.Packages.props` で固定した。.NET SDK は 10.0.404。
- FHIR パッケージは E1 の `fetch-packages.sh` で取ったもの（`hl7.fhir.r4.core` 4.0.1、`jp-core.r4` 1.2.0 スナップショット版、`jpfhir-terminology.r4` 2.2611.0。SHA-256 を照合済み）を使い、リポジトリには入れていない。
- 架空の集団は、筋書きを決めた患者 27 人（S01〜S27。境界・例外・食い違いを1つずつ置いた。S26・S27 は PR #255 の臨床安全のレビューを受けて足した）と、種（20261204）を固定して作った患者 30 人（R01〜R30）、架空の職員 5 人（医師・看護・事務・栄養と、退職した看護）。氏名は「架空　患者S01」の形、医療機関コードは E1 と同じ実在しない値。
- 流れ：(1) 架空の集団を FHIR の Bundle（collection）に書き出し、(2) JSON にして厳しい読み方で読み直し、(3) **読み直した Bundle だけ**を抽出のプログラム（`PopulationManagement.cs`）に渡す。抽出のプログラムは、筋書きの値も ZERO の型も読まない。(4) 割当を Task の transaction の Bundle に書き、(5) 手元でまねたサーバーに当てて、(6) もう一度抽出する。
- 受診予定日の表し方を2つ試した。**A**：FHIR 本体の Appointment（受診は JP_Encounter で、Encounter.appointment で予定を参照する）。**B**：JP Core 1.2.0 にある JP_Encounter だけ（予定は status=planned の Encounter、来た予定はその Encounter が finished になる）。
- 書き出したリソースと書き戻しの Task は、Firely の検証器で FHIR 本体・JP Core 1.2.0・用語集・実験の独自のコード体系に照らして検証した。検証器が実際に検査していることは、わざと崩したリソース（対照）で確かめた（2.3節）。
- 結果の出力は `experiments/e2-population-management/result-2026-12-04.md`。2回動かして同じ出力になることを確かめた。患者の値（氏名など）は出さず、筋書きの番号・件数・結果の種類だけを出す。

動かし方：`cd experiments/e1-fhir-roundtrip && ./fetch-packages.sh && cd ../e2-population-management && dotnet run [-- --out <書き出したJSONを置くフォルダ>]`。手元では9秒ほどで終わった。

### 2.2 何をどのリソースで表したか

| 表したいこと | 使ったリソースと項目 | JP Core 1.2.0 のプロファイル | JP Core のサーバーの宣言 | 補足 |
| --- | --- | --- | --- | --- |
| 患者 | Patient | あり（JP_Patient） | あり | `active=false`（記録が使われていない）と `deceased`（死亡）で対象から外す |
| 職員（担当） | Practitioner（`active` で在職・退職） | あり（JP_Practitioner） | あり | 担当の候補（誰が割当を受けるか）は**設定の値**にした。標準には「この業務の担当の候補」を表す決まった場所がない（2.7節） |
| 管理対象の登録と主担当 | EpisodeOfCare（`status`、`type`、`careManager`） | **なし** | **なし** | `type` は FHIR の例示のコード体系 `episodeofcare-type` の `diab`（Post coordinated diabetes program）を使った。束縛は example（例示）なので、日本向けの決まったコードはない |
| 受診予定日（A） | Appointment（`status`、`start`、`participant`） | **なし** | **なし** | 予定ごとの状態（booked・fulfilled・noshow・cancelled）が持てる |
| 受診予定日（B） | Encounter（`status=planned`、`period.start`） | あり（JP_Encounter） | あり | noshow がない（2.4節） |
| 受診の有無 | Encounter（`status`、`class`、`period.start`、A では `appointment`） | あり（JP_Encounter） | あり（ただし `appointment` の検索の口はない） | 受診に数える区分（外来 AMB）は設定の値。電話（VR）は数えない設定で試した |
| 割当（担当への作業） | Task（`status`、`intent`、`code`、`focus`＝予定、`for`＝患者、`owner`＝担当、`identifier`） | **なし** | **なし** | `code` は独自のコード、`identifier` の名前空間も独自（2.5節） |
| 超過日数・前倒しの許容・受診に数える区分・担当の候補・基準日 | 実験の設定ファイル `settings.e2.json` | － | － | すべて架空の値で、製品の既定ではない（ADR-0014）。FHIR には載せていない |

- JP Core 1.2.0 のパッケージにあるプロファイルの一覧（`StructureDefinition-*.json`）に、Appointment・EpisodeOfCare・Task・CareTeam・Group のプロファイルはなかった。CarePlan（JP_CarePlan）はあるが、制約は `meta.lastUpdated` 1つだけで、サーバーの宣言には載っていない。
- JP Core のサーバーの CapabilityStatement（`CapabilityStatement-jp-server-capabilitystatement.json`、正規URL `http://jpfhir.jp/fhir/core/CapabilityStatement/JP_Server_CapabilityStatement`）に載っているリソースは、Patient、Coverage、Encounter、Location、Organization、Practitioner、PractitionerRole、Medication、MedicationRequest、MedicationDispense、MedicationAdministration、MedicationStatement、Immunization、Observation、Specimen、Media、ImagingStudy、DiagnosticReport、AllergyIntolerance、Condition、Procedure、FamilyMemberHistory、ServiceRequest の23種類だった（プログラムで読んで一覧にした）。
- FHIR R4 本体では、Appointment は成熟度3、Encounter・EpisodeOfCare・Task・CareTeam は成熟度2で、どれも試用（trial-use）である（FHIR 本体のパッケージの各 StructureDefinition の extension `structuredefinition-fmm` と `structuredefinition-standards-status`）。
- 参考：JP Core 自身も、予防接種の「次回接種予定日」は Immunization の独自の extension（`JP_Immunization_DueDateOfNextDose`）で表している。予定日を FHIR の標準の項目でなく extension で持つ先例が JP Core の中にある。

### 2.3 抽出と割当の結果

抽出の規則（`PopulationManagement.cs`。事務的な条件だけで、病名・検査値・処方は読まない）：

1. 管理対象は、`status=active` で `type` が `diab` の EpisodeOfCare がある患者。患者の記録が使われていない（`active=false`）か死亡なら外す。
2. 数える予定は、A では Appointment の `pending`・`booked`・`arrived`・`checked-in`・`fulfilled`・`noshow`、B では Encounter の `planned`。取り消し（`cancelled`）・誤登録は数えない。
3. 基準日より後の予定があれば対象にしない（取り直した予定がある）。
4. 最後に数える予定の日（**日本時間の日付**）から基準日までが、超過日数（設定の値。実験では14）**以下**なら対象にしない。
5. 受診は、`status` が来院〜終了（arrived・triaged・in-progress・onleave・finished）で、区分が設定の区分（実験では AMB）の Encounter。予定を参照している（A の `Encounter.appointment`）か、予定日の「前倒しの許容」（設定の値。実験では7日）より後に始まっていれば、受診ありとする。
6. 受診がなければ抽出する。同じ予定への作業（Task）が既にあれば、新しく作らない（AlreadyAssigned）。ただし、取り消した（cancelled）・誤登録（entered-in-error）の作業は「既にある作業」に数えない。完了した（completed）作業は数える（このため S27 は拾い直さない。2.5節）。
7. 割当の先は、主担当（`EpisodeOfCare.careManager`）が在職（`Practitioner.active=true`）ならその人、主担当がいないか退職していれば、担当の候補のうち開いている作業の少ない人（同数なら設定の並び順）。

筋書きの結果（期待はプログラムの中に書き、一致を照らした。全件一致）：

| 筋書き | A：Appointment | B：Encounter の planned |
| --- | --- | --- |
| S01 予定日から20日、受診なし | 抽出・主担当へ | 抽出・主担当へ |
| S02 予定日から10日（設定の日数以内） | 対象外 | 対象外 |
| S03 ちょうど14日（境界） | 対象外 | 対象外 |
| S04 ちょうど15日（境界） | 抽出 | 抽出 |
| S05 予定どおり受診（fulfilled、受診が予定を参照） | 対象外 | 予定なし（来た予定は finished の Encounter になり、予定として残らない） |
| S06 予定の3日後に受診（予定は booked のまま、参照なし） | 対象外 | 対象外 |
| S07 予定の3日前に前倒しで受診（参照なし） | 対象外 | 対象外 |
| S08 予定の10日前に別の用件で受診（前倒しの許容を超える） | 抽出 | 抽出 |
| S09 来院せず（noshow）、20日経過 | **抽出** | **予定なし（拾えない）** |
| S10 予定を取り消し、取り直していない | **対象外（拾えない）** | 予定なし（拾えない） |
| S11 過ぎた予定はあるが、先の予定を取り直した | 対象外 | 対象外 |
| S12 予定の後は電話の受診（VR）だけ | 抽出 | 抽出 |
| S13 予定の後の受診が誤登録（entered-in-error） | 抽出 | 抽出 |
| S14 死亡／S15 記録が使われていない／S16 管理を終えた／S24 管理対象の登録がない | 対象外 | 対象外 |
| S17 主担当が退職 | 抽出・候補から | 抽出・候補から |
| S18 主担当がいない | 抽出・候補から | 抽出・候補から |
| S19 同じ予定への作業が既にある | 割当済み（新しく作らない） | 割当済み |
| S20 予定が日本時間 0:30（UTC では前日）、日本時間で14日 | 対象外（UTC の日付で数えると15日で抽出される） | 対象外 |
| S21 予定は fulfilled だが受診の記録がない（食い違い） | 抽出（食い違いとして数えた） | 予定なし（B では食い違いが起こりえない） |
| S22 予定も受診もない（登録だけ） | 予定なし | 予定なし |
| S23 医師が主担当（担当の候補の外） | 抽出・主担当へ | 抽出・主担当へ |
| S25 前回は来たが、次の予定を立てていない | **対象外（拾えない）** | 予定なし（拾えない） |
| S26 同じ予定への作業を取り消した（cancelled） | 抽出・主担当へ（**ただし書き戻しで作られない**。2.5節） | 同左 |
| S27 同じ予定への作業を完了した（completed）が、その後も受診なし | 割当済み（**拾い直さない**。2.5節） | 同左 |

S10 は、最初は A の期待を「予定なし」と書いて不一致になった。A では取り消した予定を数えないので、最後に数える予定が前回の（果たした）予定になり、「受診あり」に見える。気づかずに見落とす形なので、期待を実際の動きに合わせたうえで「拾えない」として残し、同じ形の S25 を足した。

全員（57人）の件数：A は抽出・新しく割当22、割当済み2、対象外27、予定なし1、外した5。B は抽出・新しく割当19、割当済み2、対象外16、予定なし15、外した5。A と B で結果が分かれたのは14人（うち種から作った患者9人）で、すべて最後の予定が fulfilled・noshow・cancelled の患者だった。

検証：入力（A は Appointment 141・Encounter 97・EpisodeOfCare 56・Patient 57・Practitioner 5・Task 3、B は Encounter 147・EpisodeOfCare 56・Patient 57・Practitioner 5・Task 3）と書き戻しの Task（A 22件、B 19件）、各 Bundle のすべてで、誤りも警告も0件だった。

対照（わざと崩したリソース）：

| 崩し方 | 結果 | 分かること |
| --- | --- | --- |
| Appointment を booked にして start・end を除く | 誤り1（制約 app-3） | FHIR 本体の制約を検査している |
| Task の intent を除く | 誤り1（必須） | 同上 |
| JP_Patient の identifier を除く | 誤り1（必須） | JP Core の必須を検査している |
| Task.code に独自のコード体系にないコードを入れる | 誤りも警告も0 | Task.code の束縛は example なので、作業の種類のコードは検証では守られない |
| EpisodeOfCare.type に `episodeofcare-type` にないコードを入れる | 誤りも警告も0 | 同上（束縛は example） |
| JP_Encounter の class に v3-ActCode にないコードを入れる | 誤りも警告も0 | 束縛は extensible だが、この構成では検査されなかった（理由は調べていない【要確認】） |

### 2.4 B（JP Core の範囲だけ）で落ちたもの

- FHIR R4 の Encounter.status の値は planned・arrived・triaged・in-progress・onleave・finished・cancelled・entered-in-error・unknown で、cancelled の定義は「The Encounter has ended before it has begun」である（FHIR 本体のパッケージの `CodeSystem-encounter-status.json`）。来院しなかった予定を表す値はない。一方、Appointment.status には `noshow`（「Some or all of the participant(s) have not/did not appear for the appointment (usually the patient)」）と `cancelled` が別にある（同 `CodeSystem-appointmentstatus.json`）。
- 実験では、来院しなかった予定を B では cancelled にした。このため B は、来院しなかった患者（S09、R18）と、取り消した患者（S10）を区別できず、どちらも「予定なし」になった。来院しなかった予定を planned のまま残す送り手なら S09 は拾えるが、その場合は送り手ごとの約束に頼ることになる（推定）。
- B では、来た予定は同じ Encounter が finished になるので、「予定は来たことになっているのに受診の記録がない」食い違い（S21）は起こらない。これは B の利点である。
- JP Core のサーバーの宣言では、Encounter の検索の口は identifier・patient・class・date・status・type で、`appointment` はない。A のように受診と予定を参照で結んでも、JP Core の宣言どおりのサーバーでは「この予定を果たした受診」を検索で引けない。実験では、患者の受診を全部読んで手元で照らした。

### 2.5 割当の書き戻し

- 割当は Task で表した。`status=requested`、`intent=order`、`focus` に予定（Appointment か planned の Encounter）、`for` に患者、`owner` に担当、`reasonCode.text` に「受診予定日から14日を超えて受診の記録がない（設定の値）」。FHIR R4 の定義で、Task.focus は「The request being actioned or the resource being manipulated by this task」、Task.owner は「Individual organization or Device currently responsible for task execution」である（FHIR 本体のパッケージの `StructureDefinition-Task.json`）。
- **作業の種類のコードは独自にした**。FHIR R4 の `task-code` のコードは approve・fulfill・abort・replace・change・suspend・resume で、どれも対象のリソースの状態を変える依頼を表す（同 `CodeSystem-task-code.json`）。「受診のない患者に連絡する」作業に当たるものはない。実験では `https://zero-emr.invalid/fhir/CodeSystem/population-task-code` の `missed-visit-follow-up` を定義した（`definitions/`）。
- **二重に作らないために、Task.identifier を予定ごとに1つの値にし、条件付きの作成（If-None-Exist）で送った**。FHIR R4 の条件付きの作成は、一致が0件なら作り、1件なら何もせず 200 を返し、2件以上なら 412 を返す（[FHIR R4 http][fhir-http]）。手元でこの動きをまねたサーバーに当てると、A は1回目に22件を送って21件作り1件は作られず（S26。次の項目）、同じ transaction の再送では22件とも作られず、書き戻した後の抽出では、開いた作業のある21人と前からの作業がある2人（S19・S27）が割当済みの23件になり、新しい割当は S26 の1件だけ残った。B も同じ形（送ったのは19件、作ったのは18件）だった。
- ただし、[FHIR R4 http][fhir-http] は条件付きの操作を「it is not expected that every server will implement them」としており、備えるかはサーバーの任意である。実験では本物の FHIR サーバーに送っていない。
- 識別子の値に予定のリソースのID（`Appointment/sched-...`）を使った。リソースのIDはサーバーが振るので、別のサーバーに移すと変わりうる（推定）。製品では予定の業務上の識別子（`Appointment.identifier`）を使うほうがよい（推定）。
- **`If-None-Exist` の条件は URL エンコードしていない**（`PopulationManagement.cs` の `IfNoneExist = "identifier=" + identifier`）。[FHIR R4 http][fhir-http] は、If-None-Exist の値を「what would be in the URL following the "?"」（検索の URL の `?` の後ろと同じもの）とし、URL は RFC 3986 に沿ってパーセントエンコードし、UTF-8 で符号化するよう求めている（同ページの例 `identifier=http://my-lab-system|123` 自体はエンコードしていない）。このため、値に `&`・`,`・`$` や日本語などを含みうる識別子を本物のサーバーに送るときは、検索の値としてエンコードする必要がある（推定。どの文字をどうエンコードすれば各サーバーが受け付けるかは確かめていない【要確認】）。手元のまねは文字列の一致で照らすので、この違いは表に出ない。業務上の識別子を使う形（前の項目）と合わせて、M5 の設計で扱う。

#### 作業が閉じた後の書き戻しの限界（S26・S27。PR #255 の臨床安全のレビューの必須1を受けて足した）

- **取り消した作業があると、新しい割当が黙って捨てられる（S26）**。抽出のプログラムは、取り消した（cancelled）・誤登録（entered-in-error）の作業を「既にある作業」に数えないので、その患者を Assigned と判定し、同じ識別子（`<名前空間>|<予定の参照>`）で条件付きの作成を送る。一方、FHIR R4 の条件付きの作成は検索の条件に一致する件数だけを見るので、条件が `identifier=...` だけなら、取り消した作業が1件一致し、サーバーは何も作らずに 200 を返す（[FHIR R4 http][fhir-http] の 0件／1件／2件以上の場合分け。手元のまねも状態を見ずに数える）。結果として、**開いた作業は1件もないのに、判定は「割り当てた」、書き戻しは成功に見える**。実験では、書き戻した後のサーバーに開いた作業があるかを照らす確かめを足し、A・B とも S26 だけがこれに当たることを確かめた（`result-2026-12-04.md` の「Assigned と判定したのに、書き戻した後に開いた作業がない患者」）。
  - 起きる操作：看護師・事務が、作業を誤って割り当てた、担当を替える、などの理由で作業を取り消す。
  - 誤り方：担当の一覧にその患者が出ないので、担当は対応が要らないと受け取る。集団管理の責任者は抽出の件数に入っているので「割り当て済み」と読む。
  - 患者への影響：受診が途切れた患者が、誰の作業にもならないまま追われなくなる（受診中断の見落とし）。`docs/requirements/hazards.md` の HZ-107（結果の分からない送信を「受理」と見誤る）と同じ形の、書き戻しの結果の取り違えである。
- **完了した作業の後は、同じ予定では拾い直さない（S27）**。抽出のプログラムは完了した（completed）作業を「既にある作業」に数えるので、電話したがつながらず作業を完了にし、その後も来ない患者は、同じ予定については以後ずっと AlreadyAssigned になる。取り直した予定ができない限り、再び拾われない。これは「同じ予定に何度も作業を作らない」という決め方の結果で、方針として許すことも考えられるが、そう決めたことを明記しないと見落としに気づけない。
- どちらも筋書きで確かめたのは手元でまねたサーバーだけで、本物の FHIR サーバーで同じになるかは試していない（6節）。
- **製品での対策案**（M4・M5 で決める。5節の2・5節の5）：
  1. **判定は書き戻しの応答を見てから確定する**。条件付きの作成の応答が「作った（201）」でなければ、一致した既存の作業を読み、開いていなければ「割当なし」として扱い、利用者に知らせる。抽出の件数の「割り当てた」は、開いた作業ができたことを確かめた数にする。
  2. **識別子に割当の回を含める**（例：`<予定の識別子>#<回>`）か、条件付きの作成の条件に状態を加える（例：`identifier=...&status=requested,accepted,...`。開いた作業だけに一致させる）。後者はサーバーが Task の status の検索を備えることが前提で、JP Core のサーバーの宣言には Task がない。
  3. **完了した作業の後、同じ予定について拾い直すか・いつ拾い直すかを、M5 の設計で事務的な条件として決めて明記する**。拾い直す場合の日数は設定の値にし、医学的な判断を含むならオーナーに確かめる（F-23）。

### 2.6 足りなかったこと

| 足りなかったこと | どの形で | 何で補ったか |
| --- | --- | --- |
| 予定・管理対象・割当のプロファイル（Appointment・EpisodeOfCare・Task）が JP Core にない | A・B | FHIR R4 本体の定義で書いた |
| JP Core のサーバーの宣言に Appointment・EpisodeOfCare・Task がない | A・B | 宣言の外の API を前提にした（JP Core に沿うだけのサーバーでは動かない） |
| Encounter に「来院しなかった」がない | B | 拾えないことを確かめた（S09） |
| 受診と予定を結ぶ検索の口（Encounter の `appointment`）が JP Core の宣言にない | A | 患者の受診を全部読んで照らした |
| 予定どおり来なかったことを、予定の状態（booked のまま）からは知れない | A・B | 予定日の前後の受診を日付で照らした。前倒しの許容（設定の値）が要った（S06〜S08） |
| 作業の種類のコード | A・B | 独自のコード1つ（`missed-visit-follow-up`） |
| 作業を予定ごとに1つにする識別子の名前空間 | A・B | 独自の名前空間1つ |
| 「この業務の担当の候補」を表す場所 | A・B | 設定の値にした。PractitionerRole（JP Core にあり）や CareTeam（なし）で表す道もあるが試していない |
| 取り消して取り直していない患者、次の予定を立てていない患者 | A・B | **拾えない**。「予定日と受診の有無」の条件の限界。拾うには「最終受診からの期間」のような別の事務的な条件が要る（3節） |
| 予定日の後の、別の用件の受診と、糖尿病の継続受診の区別 | A・B | **区別していない**。「受診あり」は、予定日の前倒しの許容より後に始まった、受診に数える区分（実験では外来 AMB）の Encounter なら、診療科・目的を問わずどれでも数える。このため、予定日の後に別の診療科・別の用件で受診した患者は、糖尿病の継続受診が途切れていても「受診あり」に見えて拾えない（筋書きでは確かめていない。S08 は予定日の前の別の用件の受診で、前倒しの許容を超えるので拾えた）。診療科（`Encounter.serviceType` など）で絞るかは事務的な条件の範囲で決められる（推定）。M5 の抽出の条件を決めるときに扱う（PR #255 の臨床安全のレビューの推奨2） |
| 取り消した作業がある予定に、新しい作業を作り直す手段 | A・B | **なし**。条件付きの作成が取り消した作業に一致して何も作らず、判定と書き戻しの結果が食い違った（S26。2.5節） |
| 抽出の条件と超過日数の値 | － | 実験の設定ファイル。FHIR には載せない |

要った FHIR の extension（StructureDefinition で定義する独自の項目）：**なし**。要った独自の定義は、コード体系1つと識別子の名前空間1つ。ADR-0007 の意味の「拡張」が要った機能は 2.8節。

### 2.7 医療機器プログラムの観点で守ったこと

- 抽出の条件は、予定日・受診の有無・管理対象の登録・死亡・記録の使用の有無・担当だけにした。病名・検査値・処方・治療目標は入力にも入れていない（ADR-0007）。管理対象は病名からでなく、管理対象の登録（EpisodeOfCare）から選んだ。
- 割当の先は、主担当か、開いている作業の数で決めた。優先度の点数や患者ごとのリスクは使っていない（`docs/research/samd-feature-classification.md` の F-25 の補足の条件）。
- 超過日数は設定の値とし、実験の値（14日）は架空のもので、製品の既定にしない（ADR-0014）。何日にするかは医学的な判断を含むので、製品で決めるときはオーナーが決める（同 F-23・2.4節）。
- 医療機器に当たるかの確かめは、臨床安全の担当（clinical-safety-reviewer）がこのPRで行う。

### 2.8 ADR-0007 の「拡張」が要った機能（PR #255 の設計のレビューを受けて足した）

ADR-0007 は「どの機能に拡張が必要だったかを記録する（本体を自作する理由の根拠、APIの拡張を求める材料になる）」としている。この実験で、ADR-0007 の基本形（国の標準と同じ形式とAPIだけで動く）の外に出た、または読み方によっては外に出る機能は次のとおり。

| 機能 | 使ったもの | ADR-0007 での位置 |
| --- | --- | --- |
| (a) 割当の本体への書き戻し | Task の作成（POST）、条件付きの作成（If-None-Exist） | **拡張**。ADR-0007 は「書き込み」を拡張の例に挙げている。読み方 (i)・(ii) のどちらでも基本形の外 |
| (b) 受診予定日の読み | Appointment の読みと検索（patient・status・date） | **読み方による**。FHIR R4 本体のリソースだが、JP Core 1.2.0 にプロファイルがなく、JP Core のサーバーの宣言にもない（2.2節） |
| (c) 管理対象の登録と主担当の読み | EpisodeOfCare の読みと検索（status・type・care-manager） | **読み方による**。同上 |
| (d) 受診が果たした予定を引く | Encounter の `appointment` の検索の口 | **読み方による**。Encounter は JP Core にあるが、この検索の口は JP Core のサーバーの宣言にない（実験では使わずに、患者の受診を全部読んで照らした） |
| (e) 既存の作業の読み | Task の読みと検索（identifier・code・status・owner） | **読み方による**。(a) を本体に置かず、M5 が割当を自分の保存先に持つなら、本体からは読まなくてよい |

**読み方の2通りと、それぞれで E2 の結論がどう変わるか**。ADR-0007 の基本形は「国の標準と同じ形式とAPI（FHIR / JP Core、電子カルテ情報共有サービスの形式、業務効率化サービスAPIなど）」である。この「FHIR / JP Core」の FHIR に、JP Core にプロファイルのない FHIR R4 本体のリソースを含めて読むかは、ADR-0007 の本文からは決まらない（`docs/vision/README.md` も「標準の形式とAPIだけで動く基本形」とだけ書く）。この報告は (i) の読みで実験を組んだが、どちらが ADR-0007 と構想（Notion 04）の意図に合うかは方針の解釈なので、ここでは決めない。

| | (i) FHIR R4 本体のリソースも基本形に含める | (ii) JP Core（とそのサーバーの宣言）の範囲に限る |
| --- | --- | --- |
| 抽出（読み） | 基本形で**成り立つ**（Appointment・EpisodeOfCare を使う。(b)〜(d) は基本形の内） | 基本形では**成り立たない**。JP Core の範囲だけの形（B）では「来院せず」が落ち（2.4節）、管理対象の登録・主担当も表せない。(b)〜(d) は拡張になる |
| 割当 | 本体への書き戻し (a) は拡張。基本形では、M5 が割当を自分の保存先に（Task の形で）持つ | 同左 |
| ロードマップの E2 の「その結果で変えること」 | 「成り立てば」側：M5 を標準の API の上の別の部品として作り、ZERO 本体の標準 API（M4 の一部）を M5 の前に回す。本体の標準 API の基本形の範囲は「JP Core のサーバーの宣言＋FHIR 本体の Appointment・EpisodeOfCare（読み）」。Task の書き戻しは本体の拡張として別に置く | 「成り立たなければ」側：要った拡張（(a)〜(e)）を一覧にし、「自作の本体を使うか、既存の電子カルテに自作の診療支援基盤を組み合わせるか」の見極めの材料として週次報告に載せる |
| 既存の電子カルテと組み合わせる場合 | 相手が FHIR 本体の Appointment・EpisodeOfCare を出すかが分かれ目 | JP Core に沿うだけの相手では M5 は動かない。予定と管理対象の登録を、M5 の側で持つか別の形で受け取る必要がある（推定） |

## 3. 本プロジェクトへの影響

1. **M5 の抽出（読み）は、FHIR R4 本体の Appointment・EpisodeOfCare まで読めば、標準の形式だけで成り立つ**。FHIR の extension は要らず、要った独自の定義はコード1つと識別子の名前空間1つだった。これを ADR-0007 の基本形と呼べるのは、2.8節の読み方 (i) に立つ場合に限る。
2. **割当の本体への書き戻し（Task の作成）は、ADR-0007 の「拡張」（書き込み）に当たる**。ADR-0007 に従えば、M5 の基本形は「本体から標準の形で読み、割当は M5 自身の保存先に（Task の形で）持つ」で、本体への書き戻しは自作本体の上でだけ使える拡張になる。書き戻す場合は、取り消した作業があると作り直せず、判定とサーバーの結果が食い違う限界（2.5節）を、書き戻しの設計で塞ぐ必要がある。
3. **「JP Core に沿った API」だけでは、抽出も成り立たない**。既存の電子カルテが JP Core の範囲の FHIR API しか出さない場合、予定日（Appointment）・管理対象の登録（EpisodeOfCare）が読めない。これは「既存の電子カルテに自作の診療支援基盤を組み合わせる」場合の前提条件になる。
4. **ZERO 本体の標準 API（M4）には、JP Core の範囲に加えて、少なくとも Appointment（読み）、EpisodeOfCare（読み）、Encounter の `appointment` の検索が要る**（読み方 (i) なら基本形として、(ii) なら本体の拡張として）。Task の読みと条件付きの作成は、本体に置くなら拡張として置く。M3 の予約の型は、境界で Appointment に変換できる形（予定ごとに「来院せず」と「取り消し」を分けて持つ）にしておく。
5. **「予定日と受診の有無」の条件だけでは、取り消して取り直していない患者と、次の予定を立てていない患者を拾えない**。受診中断の抽出として使うには、「最終受診からの期間」の条件を並べて持つ必要がある（`samd-feature-classification.md` の F-23 は「最終受診からの期間など」を挙げている）。最終受診からの期間は Encounter だけで計算できるので、標準の形式の面では追加の要求はない（推定）。

## 4. オーナーへの確認事項

なし（この報告からオーナーに直接尋ねることはない）。

ただし、E2 の結論は、ADR-0007 の基本形の「FHIR / JP Core」に、JP Core の外の FHIR R4 本体のリソースを含めて読むかで変わる（2.8節）。この報告は (i)（含める）の読みで実験を組み、5節の提案は、どちらの読みを前提にするかを項目ごとに書いた。この読みが ADR-0007 と構想の意図に合うかは方針の解釈なので、判断待ちにするか、PM が `docs/status/decisions.md` に記録して進めるかは PM が決める。既存の電子カルテが Appointment・Task をどこまで出すかは、承継先の候補が決まってから調べることで、今は判断を要しない。

## 5. その結果で何を変えるか

ロードマップの E2 の「その結果で変えること」に当てはめると、読み方 (i) なら**「成り立つ」側（ただし JP Core の外の FHIR R4 本体のリソースが要り、割当の本体への書き戻しは拡張）**、読み方 (ii) なら**「成り立たない」側**になる（2.8節）。次のように変えることを提案する（PM が `docs/status/decisions.md` に記録し、チケットにする）。各項目の頭に、どちらの読みを前提にするかを書いた。

1. 【(i) の場合】**M5 を、標準の API の上の別の部品として作る**（ロードマップの「成り立てば」のとおり）。入力は FHIR R4 の Patient・Practitioner・Encounter（JP Core のプロファイル）と、Appointment・EpisodeOfCare（FHIR 本体）。**割当は M5 自身の保存先に Task の形で持つのを基本形とする**。本体への書き戻しは拡張として別に扱う（5節の2）。【(ii) の場合】2.8節の (a)〜(e) を「要った拡張」の一覧として週次報告に載せ、見極めの材料にする。
2. 【どちらでも】**ZERO 本体の標準 API（M4 の一部）の範囲を決めるとき、基本形と拡張を書き分けて受入条件にする**（M4 のチケットの受入条件にそのまま写せるように）。
   - 基本形（(i) の場合）：JP Core のサーバーの宣言＋Appointment の読み（patient・status・date の検索）、EpisodeOfCare の読み（status・type・care-manager）、Encounter の `appointment` の検索。(ii) の場合は、これらも拡張の側に置く。
   - ZERO 本体の拡張：Task の読みと条件付きの作成（identifier・code・status・owner の検索）。M5 の基本形はこれがなくても動くこと（ADR-0007「拡張がなくても基本形は動く」）を受入条件にする。
   - 書き戻しを入れる場合の受入条件（2.5節の対策案）：(1) 割当の判定は書き戻しの応答を見てから確定し、作業が作られなかった・一致した作業が開いていない場合は「割当なし」として利用者に知らせる、(2) 取り消した作業がある予定にも新しい作業を作れる（識別子に割当の回を含める、または条件を開いた作業だけに一致させる）、(3) `If-None-Exist` の条件の値を検索の値としてエンコードし、識別子には予定の業務上の識別子を使う。
3. 【どちらでも】**M3 の予約の型を、境界で Appointment に変換できる形にすることを受入条件として入れる**：予定ごとに「予約済み・来院・受診済み・来院せず・取り消し」を分けて持つ（「来院せず」と「取り消し」を1つにしない）。来院しなかった予約を、M2.5 の受付の `cancelled`（受付の誤りの取消。`docs/specs/visit-flow.md` の 6.4、5.1 の `encounter_status_change`）に押し込まない。受付から予約への参照は、M3 で受付に `appointment_id`（NULL 可）を足せば作り直しなしに持てる（同 10.1）ので、M2.5 の受付の型は変えなくてよい。ADR-0003 により業務データモデルが正本なので、FHIR の Appointment の形を内部の型にはしない。
4. 【どちらでも】**M5 の抽出の条件に、「最終受診からの期間」を「予定日と受診の有無」と並べて入れる**（M5 のチケットで）。どちらも事務的な条件（F-23）。期間の値は設定の値とし、既定は「使わない」（ADR-0014）。値はオーナーが決める。**F-23 の非該当側の条件（条件を利用者に開示し、施設側で設定する）を、M5 のチケットの受入条件に書く**（PR #255 の臨床安全のレビューの推奨3）。あわせて、「受診あり」に数える受診を診療科などで絞るかを決める（2.6節。同推奨2）。
5. 【どちらでも】**M5 の作業の種類のコードと識別子の名前空間を、製品の正規URLで決め直して公開する**（今は `.invalid`）。作業の種類のコードは束縛が example で検証に守られないので、受け取り側（M5）で既知のコードかを確かめる。**作業が閉じた（完了・取消）後の扱いを M5 の設計で決めて明記する**：取り消した作業の後は新しい作業を作れること、完了した作業の後に同じ予定について拾い直すか・いつ拾い直すか（2.5節。S26・S27）。どのモジュールが作業（割当）を持つかも M4・M5 の設計で決める（6節）。
6. 【どちらでも】**危険事象の一覧（`docs/requirements/hazards.md`）に、受診中断の抽出から患者が漏れる危険を足すよう、関連するチケット（M3 の予約の型、M5 の設計）に申し送る**。具体的には、(a) 来院せずを取り消しと同じ状態にすると拾えない（S09 の B）、(b) 取り消して取り直していない・次の予定がない患者は条件の上で拾えない（S10・S25）、(c) 取り消した作業があると書き戻しで作業が作られず、割当済みに見える（S26）。いまの一覧には予約・集団管理の領域がない。一覧を直すのは analyst の担当（PR #255 の臨床安全のレビューの推奨1）。
7. 【どちらでも】**既存の電子カルテに組み合わせる場合の前提として、「相手の FHIR API に Appointment・EpisodeOfCare（または同等の管理対象の登録）・Task の作成があるか」を確かめる項目を、見極めの材料として週次報告に載せる**。Task の作成がない相手では、M5 は割当を相手に書き戻せず、自分の保存先に持つ（これは ADR-0007 の基本形そのものである）。

## 6. 未確認のまま残したこと

- 本物の FHIR サーバー（HAPI FHIR など）に入れて、検索の口と条件付きの作成が実際にどう動くかは試していない。手元でまねたのは、条件付きの作成の0件・1件・2件以上の場合分けまで。取り消した・完了した作業に条件付きの作成が一致する動き（S26・S27）も、手元のまねで確かめただけである。
- `If-None-Exist` の値をどうエンコードすれば各サーバーが受け付けるか【要確認】（2.5節）。
- 国の「業務効率化サービスAPI」や、標準仕様書（基本要件）の参考資料にある API の仕様が、予約・作業（Appointment・Task）を含むかは確かめていない【要確認】。標準仕様書の PDF を本文で読めなかった（`docs/research/national-dx-connection.md` の S10・S19 は、構想と参考資料の存在までを確かめている）。
- JP_Encounter の class に一覧にないコードを入れても誤りにも警告にもならなかった理由（extensible の束縛を Firely がどう扱うか、v3-ActEncounterCode の展開の扱い）【要確認】。
- 担当の候補を PractitionerRole・CareTeam で表す形は試していない。
- 予定の識別子に業務上の識別子（`Appointment.identifier`）を使う形は試していない。
- 予定日の後の別の用件の受診で「受診あり」に見える形（2.6節）は、筋書きに置いていない。
- 架空の集団は57人で、予定は1人あたり1〜5件。数千人・数年分の量で、受診を全部読んで照らすやり方が実用になるか（検索の回数・量）は試していない。
- ZERO 本体が Task を受け取る場合に、どのモジュールが作業（割当）を持つかは決めていない（M4・M5 の設計で決める）。
- ADR-0007 の「FHIR / JP Core」に FHIR R4 本体のリソースを含めるかの読み（2.8節、4節）。
- 引継ぎ（担当の交代）、対応の記録、指標の集計（M5 の残り）は、この実験の範囲の外。

## 7. 出典の一覧（確認日はすべて 2026-12-04）

- 実験のコード：`experiments/e2-population-management/`、結果の出力：`experiments/e2-population-management/result-2026-12-04.md`（このPR）
- FHIR R4 本体のパッケージ 4.0.1：https://packages.fhir.org/hl7.fhir.r4.core/4.0.1 — `StructureDefinition-Appointment.json`・`-Encounter.json`・`-EpisodeOfCare.json`・`-Task.json`・`-CareTeam.json`（要素の定義、成熟度、試用の印）、`CodeSystem-appointmentstatus.json`、`CodeSystem-encounter-status.json`、`CodeSystem-task-code.json`、`CodeSystem-task-status.json`、`CodeSystem-episode-of-care-status.json`、`CodeSystem-episodeofcare-type.json`、`SearchParameter-Appointment-date.json` ほか（2.2節・2.3節の検索の口の表は、プログラムが正規URLで引いて確かめた）
- 同じ内容の公開ページ：https://hl7.org/fhir/R4/appointment.html 、https://hl7.org/fhir/R4/encounter.html 、https://hl7.org/fhir/R4/episodeofcare.html 、https://hl7.org/fhir/R4/task.html
- [fhir-http]：https://hl7.org/fhir/R4/http.html — 条件付きの作成（If-None-Exist）の動き（0件・1件・2件以上）、値が検索の URL の `?` の後ろと同じであること、サーバーが備えるかは任意であること、URL のエンコード（RFC 3986、UTF-8）
- JP Core 1.2.0 スナップショットパッケージ：https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz — プロファイルの一覧、`CapabilityStatement-jp-server-capabilitystatement.json`、`StructureDefinition-jp-encounter.json`、`StructureDefinition-jp-careplan.json`、`StructureDefinition-jp-immunization-duedateofnextdose.json`
- 用語集 2.2611.0：https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz
- ADR-0003：`docs/adr/0003-business-model-as-source-of-truth.md`、ADR-0007：`docs/adr/0007-clinical-support-layer-and-samd-boundary.md`、ADR-0014：`docs/adr/0014-tenant-settings-store.md`
- 一本の流れの設計メモ：`docs/specs/visit-flow.md`（5.1・6.4・10.1）
- 危険事象の一覧：`docs/requirements/hazards.md`（HZ-107・HZ-109）
- 医療機器プログラムの仕分け：`docs/research/samd-feature-classification.md`（F-23・F-25、2.4節）
- 実験 E1 の報告：`docs/research/e1-fhir-jpcore-roundtrip.md`（パッケージの取得と検証器の構成）
- ロードマップ：`docs/status/ROADMAP.md`「実験 E2」

[fhir-http]: https://hl7.org/fhir/R4/http.html
