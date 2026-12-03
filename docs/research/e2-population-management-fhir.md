# 実験E2：標準の形式の架空データだけで動く患者集団管理の一例

確認日：2026-12-04（#249。ロードマップの M2.5「実験 E2」）

## 1. 問いと結論

問い：FHIR（JP Core の形）の架空の糖尿病の患者の集団だけを入力にして、ZERO の内部のテーブルを使わない小さなプログラムで「受診予定日を過ぎても受診のない患者を抽出し、担当に割り当てる」が動くか。予定日と割当をどのリソースで表し、何が足りず、割当をどう書き戻し、どんな独自の拡張が要ったか。

結論：

1. **抽出と割当は、FHIR R4 の標準のリソースと検索の口だけで動いた**。架空の55人（筋書きを決めた25人、種から作った30人）で、筋書きの期待との不一致は0件、検証の誤りも警告も0件だった（2.3節）。独自の**拡張（extension）は1つも要らなかった**。要った独自のものは、**作業の種類のコード1つ**（Task.code）と、**作業の識別子の名前空間1つ**（Task.identifier.system）だけだった。
2. **ただし、使ったリソースの半分は JP Core 1.2.0 の外にある**。受診予定日の Appointment、管理対象の登録と主担当の EpisodeOfCare、割当の Task は、JP Core 1.2.0 にプロファイルがなく、JP Core のサーバーの CapabilityStatement（サーバーが備える機能の宣言）にも載っていない。JP Core の範囲にあるのは Patient・Practitioner・Encounter だけだった（2.2節）。**「JP Core に沿った API だけ」では、この業務は組めない**。FHIR R4 本体のリソースまで使えば組める。
3. **JP Core の範囲だけで予定日を表す形（Encounter の status=planned）も試したが、情報が落ちた**。Encounter.status には「来院せず（noshow）」がなく、取り消しと区別できない。このため、予定日に来なかった患者（S09）を拾えなかった（2.4節）。予定日の表し方は Appointment が要る。
4. **割当の書き戻しは、Task の条件付きの作成（If-None-Exist）で二重に作らずに書けた**。同じ書き戻しを2回送っても、抽出をやり直しても、作業は増えなかった（2.5節）。ただし、条件付きの作成を備えるかはサーバーの任意で、JP Core のサーバーの宣言には Task がそもそもない。**書き戻し先が Task を受け付けるかが、標準 API だけで動くかの分かれ目になる**。
5. **抽出の条件（予定日と受診の有無）では拾えない患者がいた**。予定を取り消して取り直していない患者（S10）と、前回は来たが次の予定を立てていない患者（S25）は、どちらの形でも抽出されない。これは表し方の問題でなく、条件の問題である（2.6節）。

## 2. 調べたこと

### 2.1 方法

- 実験のコードは `experiments/e2-population-management/` に置いた。製品のソリューション（`Zero.slnx`）には入れず、CI でもビルドしない。ZERO の製品のプロジェクトも参照しない。部品は E1 と同じ版（`Hl7.Fhir.R4` 6.9.0、`Firely.Fhir.Validation.R4` 3.7.0、`Firely.Fhir.Packages` 6.3.0）を、このフォルダの `Directory.Packages.props` で固定した。.NET SDK は 10.0.404。
- FHIR パッケージは E1 の `fetch-packages.sh` で取ったもの（`hl7.fhir.r4.core` 4.0.1、`jp-core.r4` 1.2.0 スナップショット版、`jpfhir-terminology.r4` 2.2611.0。SHA-256 を照合済み）を使い、リポジトリには入れていない。
- 架空の集団は、筋書きを決めた患者 25 人（S01〜S25。境界・例外・食い違いを1つずつ置いた）と、種（20261204）を固定して作った患者 30 人（R01〜R30）、架空の職員 5 人（医師・看護・事務・栄養と、退職した看護）。氏名は「架空　患者S01」の形、医療機関コードは E1 と同じ実在しない値。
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
- FHIR R4 本体では、Appointment は成熟度3、Encounter・EpisodeOfCare・Task・CareTeam は成熟度2で、どれも試用（trial-use）である（FHIR 本体のパッケージの各 StructureDefinition の拡張 `structuredefinition-fmm` と `structuredefinition-standards-status`）。
- 参考：JP Core 自身も、予防接種の「次回接種予定日」は Immunization の独自の拡張（`JP_Immunization_DueDateOfNextDose`）で表している。予定日を FHIR の標準の項目でなく拡張で持つ先例が JP Core の中にある。

### 2.3 抽出と割当の結果

抽出の規則（`PopulationManagement.cs`。事務的な条件だけで、病名・検査値・処方は読まない）：

1. 管理対象は、`status=active` で `type` が `diab` の EpisodeOfCare がある患者。患者の記録が使われていない（`active=false`）か死亡なら外す。
2. 数える予定は、A では Appointment の `pending`・`booked`・`arrived`・`checked-in`・`fulfilled`・`noshow`、B では Encounter の `planned`。取り消し（`cancelled`）・誤登録は数えない。
3. 基準日より後の予定があれば対象にしない（取り直した予定がある）。
4. 最後に数える予定の日（**日本時間の日付**）から基準日までが、超過日数（設定の値。実験では14）**以下**なら対象にしない。
5. 受診は、`status` が来院〜終了（arrived・triaged・in-progress・onleave・finished）で、区分が設定の区分（実験では AMB）の Encounter。予定を参照している（A の `Encounter.appointment`）か、予定日の「前倒しの許容」（設定の値。実験では7日）より後に始まっていれば、受診ありとする。
6. 受診がなければ抽出する。同じ予定への作業（Task）が既にあれば、新しく作らない（AlreadyAssigned）。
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

S10 は、最初は A の期待を「予定なし」と書いて不一致になった。A では取り消した予定を数えないので、最後に数える予定が前回の（果たした）予定になり、「受診あり」に見える。気づかずに見落とす形なので、期待を実際の動きに合わせたうえで「拾えない」として残し、同じ形の S25 を足した。

全員（55人）の件数：A は抽出・新しく割当21、割当済み1、対象外27、予定なし1、外した5。B は抽出・新しく割当18、割当済み1、対象外16、予定なし15、外した5。A と B で結果が分かれたのは14人（うち種から作った患者9人）で、すべて最後の予定が fulfilled・noshow・cancelled の患者だった。

検証：入力（A は Appointment 137・Encounter 95・EpisodeOfCare 54・Patient 55・Practitioner 5・Task 1、B は Encounter 143・EpisodeOfCare 54・Patient 55・Practitioner 5・Task 1）と書き戻しの Task（A 21件、B 18件）、各 Bundle のすべてで、誤りも警告も0件だった。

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
- **二重に作らないために、Task.identifier を予定ごとに1つの値にし、条件付きの作成（If-None-Exist）で送った**。FHIR R4 の条件付きの作成は、一致が0件なら作り、1件なら何もせず 200 を返し、2件以上なら 412 を返す（[FHIR R4 http][fhir-http]）。手元でこの動きをまねたサーバーに当てると、A は1回目に21件作り、同じ transaction の再送では21件とも無視され、書き戻した後の抽出では新しい割当が0件、割当済みが22件（21件＋前からあった1件）になった。B も同じ形で18件だった。
- ただし、[FHIR R4 http][fhir-http] は条件付きの操作を「it is not expected that every server will implement them」としており、備えるかはサーバーの任意である。実験では本物の FHIR サーバーに送っていない。
- 識別子の値に予定のリソースのID（`Appointment/sched-...`）を使った。リソースのIDはサーバーが振るので、別のサーバーに移すと変わりうる（推定）。製品では予定の業務上の識別子（`Appointment.identifier`）を使うほうがよい（推定）。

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
| 抽出の条件と超過日数の値 | － | 実験の設定ファイル。FHIR には載せない |

要った独自の拡張（StructureDefinition の extension）：**なし**。要った独自の定義は、コード体系1つと識別子の名前空間1つ。

### 2.7 医療機器プログラムの観点で守ったこと

- 抽出の条件は、予定日・受診の有無・管理対象の登録・死亡・記録の使用の有無・担当だけにした。病名・検査値・処方・治療目標は入力にも入れていない（ADR-0007）。管理対象は病名からでなく、管理対象の登録（EpisodeOfCare）から選んだ。
- 割当の先は、主担当か、開いている作業の数で決めた。優先度の点数や患者ごとのリスクは使っていない（`docs/research/samd-feature-classification.md` の F-25 の補足の条件）。
- 超過日数は設定の値とし、実験の値（14日）は架空のもので、製品の既定にしない（ADR-0014）。何日にするかは医学的な判断を含むので、製品で決めるときはオーナーが決める（同 F-23・2.4節）。
- 医療機器に当たるかの確かめは、臨床安全の担当（clinical-safety-reviewer）がこのPRで行う。

## 3. 本プロジェクトへの影響

1. **M5 の基本形（ADR-0007「標準の形式とAPIだけで動く」）は、FHIR R4 本体の Appointment・EpisodeOfCare・Task まで使えば成り立つ**。拡張は要らず、要った独自のものはコード1つと識別子の名前空間1つだった。
2. **一方で、「JP Core に沿った API」だけでは成り立たない**。既存の電子カルテが JP Core の範囲の FHIR API しか出さない場合、予定日（Appointment）・管理対象の登録（EpisodeOfCare）・割当の書き戻し（Task）がない。とくに書き戻しは、相手が Task の作成を受け付けなければ、診療支援の部品が自分の保存先に持つしかない（推定）。これは「既存の電子カルテに自作の診療支援基盤を組み合わせる」場合の前提条件になる。
3. **ZERO 本体の標準 API（M4）には、JP Core の範囲に加えて、少なくとも Appointment（読み）、EpisodeOfCare（読み）、Encounter の `appointment` の検索、Task（読みと条件付きの作成）が要る**。M2.5・M3 の受付（ADR-0023）と予約（M3）の型は、Appointment に載る形（予定ごとの状態に「来院せず」と「取り消し」を分けて持つ、受付から予定への参照を持つ）にしておく。
4. **「予定日と受診の有無」の条件だけでは、取り消して取り直していない患者と、次の予定を立てていない患者を拾えない**。受診中断の抽出として使うには、「最終受診からの期間」の条件を並べて持つ必要がある（`samd-feature-classification.md` の F-23 は「最終受診からの期間など」を挙げている）。最終受診からの期間は Encounter だけで計算できるので、標準の形式の面では追加の要求はない（推定）。

## 4. オーナーへの確認事項

なし。

E2 の結果は「成り立つ（ただし FHIR 本体の資源まで使えば）」で、どちらの道（M5 を標準の API の上の別の部品にする／既存の電子カルテに組み合わせる）を選ぶかの材料になるが、ロードマップの「その結果で変えること」の範囲で PM が決められる（5節）。既存の電子カルテが Appointment・Task をどこまで出すかは、承継先の候補が決まってから調べることで、今は判断を要しない。

## 5. その結果で何を変えるか

ロードマップの E2 の「その結果で変えること」に当てはめると、**「成り立つ」側（ただし JP Core の外の FHIR R4 本体の資源が要る）**だった。次のように変えることを提案する（PM が `docs/status/decisions.md` に記録し、チケットにする）。

1. **M5 を、標準の API の上の別の部品として作る**（ロードマップの「成り立てば」のとおり）。入力は FHIR R4 の Patient・Practitioner・Encounter（JP Core のプロファイル）と、Appointment・EpisodeOfCare（FHIR 本体）。割当は Task で表す。
2. **ZERO 本体の標準 API（M4 の一部）を M5 の前に回し、範囲を「JP Core のサーバーの宣言＋α」と決める**。α は少なくとも、Appointment の読み（patient・status・date の検索）、EpisodeOfCare の読み（status・type・care-manager）、Encounter の `appointment` の検索、Task の読みと条件付きの作成（identifier・code・status・owner の検索）。M4 のチケットの受入条件にこの一覧を入れる。
3. **受付・予約の型に、Appointment に載ることを受入条件として入れる**：予定ごとに「予約済み・来院・受診済み・来院せず・取り消し」を分けて持つ（「来院せず」と「取り消し」を1つにしない）、受付（Encounter）から予定への参照を持つ。対象は M2.5 の受付（流れの段階2）と M3 の予約。来院しなかった予定を Encounter の cancelled に押し込むと、受診中断を拾えなくなるため（2.4節）。
4. **M5 の抽出の条件に、「最終受診からの期間」を「予定日と受診の有無」と並べて入れる**（M5 のチケットで）。どちらも事務的な条件（F-23）。期間の値は設定の値とし、既定は「使わない」（ADR-0014）。値はオーナーが決める。
5. **M5 の作業の種類のコードと識別子の名前空間を、製品の正規URLで決め直して公開する**（今は `.invalid`）。作業の種類のコードは束縛が example で検証に守られないので、受け取り側（M5）で既知のコードかを確かめる。
6. **既存の電子カルテに組み合わせる場合の前提として、「相手の FHIR API に Appointment・EpisodeOfCare（または同等の管理対象の登録）・Task の作成があるか」を確かめる項目を、見極めの材料として週次報告に載せる**。JP Core に沿うだけの相手では、M5 は割当を相手に書き戻せず、自分の保存先に持つことになる。

## 6. 未確認のまま残したこと

- 本物の FHIR サーバー（HAPI FHIR など）に入れて、検索の口と条件付きの作成が実際にどう動くかは試していない。手元でまねたのは、条件付きの作成の0件・1件・2件以上の場合分けまで。
- 国の「業務効率化サービスAPI」や、標準仕様書（基本要件）の参考資料にある API の仕様が、予約・作業（Appointment・Task）を含むかは確かめていない【要確認】。標準仕様書の PDF を本文で読めなかった（`docs/research/national-dx-connection.md` の S10・S19 は、構想と参考資料の存在までを確かめている）。
- JP_Encounter の class に一覧にないコードを入れても誤りにも警告にもならなかった理由（extensible の束縛を Firely がどう扱うか、v3-ActEncounterCode の展開の扱い）【要確認】。
- 担当の候補を PractitionerRole・CareTeam で表す形は試していない。
- 予定の識別子に業務上の識別子（`Appointment.identifier`）を使う形は試していない。
- 架空の集団は55人で、予定は1人あたり1〜5件。数千人・数年分の量で、受診を全部読んで照らすやり方が実用になるか（検索の回数・量）は試していない。
- 引継ぎ（担当の交代）、対応の記録、指標の集計（M5 の残り）は、この実験の範囲の外。

## 7. 出典の一覧（確認日はすべて 2026-12-04）

- 実験のコード：`experiments/e2-population-management/`、結果の出力：`experiments/e2-population-management/result-2026-12-04.md`（このPR）
- FHIR R4 本体のパッケージ 4.0.1：https://packages.fhir.org/hl7.fhir.r4.core/4.0.1 — `StructureDefinition-Appointment.json`・`-Encounter.json`・`-EpisodeOfCare.json`・`-Task.json`・`-CareTeam.json`（要素の定義、成熟度、試用の印）、`CodeSystem-appointmentstatus.json`、`CodeSystem-encounter-status.json`、`CodeSystem-task-code.json`、`CodeSystem-task-status.json`、`CodeSystem-episode-of-care-status.json`、`CodeSystem-episodeofcare-type.json`、`SearchParameter-Appointment-date.json` ほか（2.2節・2.3節の検索の口の表は、プログラムが正規URLで引いて確かめた）
- 同じ内容の公開ページ：https://hl7.org/fhir/R4/appointment.html 、https://hl7.org/fhir/R4/encounter.html 、https://hl7.org/fhir/R4/episodeofcare.html 、https://hl7.org/fhir/R4/task.html
- [fhir-http]：https://hl7.org/fhir/R4/http.html — 条件付きの作成（If-None-Exist）の動きと、サーバーが備えるかは任意であること
- JP Core 1.2.0 スナップショットパッケージ：https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz — プロファイルの一覧、`CapabilityStatement-jp-server-capabilitystatement.json`、`StructureDefinition-jp-encounter.json`、`StructureDefinition-jp-careplan.json`、`StructureDefinition-jp-immunization-duedateofnextdose.json`
- 用語集 2.2611.0：https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz
- ADR-0007：`docs/adr/0007-clinical-support-layer-and-samd-boundary.md`、ADR-0014：`docs/adr/0014-tenant-settings-store.md`
- 医療機器プログラムの仕分け：`docs/research/samd-feature-classification.md`（F-23・F-25、2.4節）
- 実験 E1 の報告：`docs/research/e1-fhir-jpcore-roundtrip.md`（パッケージの取得と検証器の構成）
- ロードマップ：`docs/status/ROADMAP.md`「実験 E2」

[fhir-http]: https://hl7.org/fhir/R4/http.html
