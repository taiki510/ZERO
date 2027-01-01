# 臨床上の危険事象の一覧

ソフトウェアの誤りや使い方の誤りが、患者の害につながりうる事象（危険事象）を、業務の流れをまたいで1か所で追うための一覧。個々の危険は要求・設計メモ・試験で扱っているが、それらを危険事象ごとに結び付け、「どの試験で確かめたか」「まだ何を確かめていないか」を並べる。

最初は患者の識別（#87 の登録・検索、#88 の開いている患者の常時表示と取り違えの防止）だけを載せる。業務の流れが広がるのに合わせて、同じ形で育てる（#226。M3 での見直しは #212）。

## この一覧の使い方

- **安全の根拠は試験の結果であって、この一覧ではない。** 一覧を作ったこと、行があることは、危険が抑えられていることを示さない。各行の「確かめている試験」に挙げた試験が通っていること（と、PRで変異を入れて落ちることを確かめたこと）が根拠になる。試験のない対策は「まだ確かめていないこと」に書く。
- 新しい管理の工程は足さない。次のときに、その変更のPRで一覧を直す。
  - 要求・設計メモ・実装で、新しい危険事象に気づいたとき（レビューの指摘を含む）は行を足す。
  - 対策を足した・試験を足したときは、その行の「対策」「確かめている試験」を直し、「まだ確かめていないこと」から消す。
  - レビューの推奨を「関連する次の変更で」「本番前」に回したときは、患者の害につながるものを「まだ確かめていないこと」に書く。
- 臨床安全の担当（`clinical-safety-reviewer`）は、レビューのときにこの一覧を読み、新しい危険事象と、要求・試験との結び付けの漏れを指摘する（定義の変更は #226 の残りとして devops が行う）。
- 書く人：要求分析の担当（analyst）が書き始めた。以後は、行に関わる変更をした担当が直す。
- 一覧を直した記録は、この文書に書かない。どの HZ をなぜ直したかは PR の本文に書く（#1513。末尾の「改訂の記録」は 2026-12-30 までの分を残したもの）。

## 書き方

- ID は `HZ-<3桁の番号>`。百の位で業務の領域を分ける（患者の識別は HZ-001〜099。ほかの領域を足すときは、使っていない百の位を割り当て、下の「領域」の表に書く）。一度付けたIDは使い回さない。対策が要らなくなったら「廃止」と書いて残す。
- 1つの行に次を1〜数行で書く。
  - **起こりうること**：誰が、どの場面で、何を誤るか
  - **害**：患者にどう影響しうるか
  - **対策**：要求ID（受入条件の番号）と設計メモの節。画面と API の両方で守っているときは両方
  - **確かめている試験**：試験の名前（C# はメソッド名、画面は `it`・`test` の文の頭）。ファイルは下の「試験の置き場所」の略号で書く
    - 書くのは、試験の名前が名乗る範囲でなく、試験が `expect`（C# は `Assert`）で確かめた範囲。名前が中身より広い試験（名前に HZ・V の ID を含むのに一部しか確かめていないもの）を書き写すときは、確かめた範囲を添え、確かめていない部分を「まだ確かめていないこと」に書く。
    - 試験の名前を変える・範囲を書き足す・ID を外す PR では、同じ PR でこの行の「確かめている試験」と「まだ確かめていないこと」を合わせる。試験を直す担当が一覧を書き換えないときは、PR 本文に「一覧の HZ-xxx の行を合わせる要あり」と書き、PM を通して analyst に回す（`docs/specs/ux-design-quality.md` 4.2 の2。#846・#858）。
  - **まだ確かめていないこと**：試験がない対策、対策の限界、レビューで後に回した点、まだ作っていない機能
- 架空の例だけを使う。

### 領域

| ID の範囲 | 領域 | 関わる要求 |
| --- | --- | --- |
| HZ-001〜099 | 患者の識別（登録・検索・患者を開く・切り替え・基本情報の訂正・二重登録） | REQ-201〜204・208・209、REQ-205 の7、NFR-014、NFR-015、NFR-027 |
| HZ-101〜199 | 受付・診療録・会計連携の流れ（受付の作成と取消、診察の記録の下書きと確定、受付の状態、レセコンへの送信） | REQ-103、REQ-105、REQ-301、REQ-303、REQ-320、REQ-501〜503・505、NFR-012 の3・4、NFR-027 の3・4 |
| HZ-201〜299 | 予約と患者集団の継続管理（予約の状態、台帳の登録、受診中断と検査漏れの抽出、担当の割当・引継ぎ・閉じ方） | REQ-101、REQ-801〜813（`care.md`。#555 で #273 の設計と実装から書き起こした。検査漏れは #562、`missed-lab-follow-up.md`） |
| HZ-301〜399 | 書き出し・取り込み（医療機関単位の書き出し、空の DB への取り込み、復元・引っ越し） | REQ-703・NFR-015、NFR-016・NFR-017、`docs/specs/tenant-export.md`（#274）、ADR-0028 |
| HZ-401〜499 | 患者の安全情報（アレルギー・既往歴・他院の処方薬の記録と表示） | REQ-205・206、REQ-204 の5、REQ-402 の8（M3）、REQ-701 |
| HZ-501〜600 | 検査の指示・栄養指導の依頼・検査結果の取り込みと照合（指示の照合、「次回の受診時」の印、記録の確定との関係、セット、結果の患者への結び付け、結果の表示と医師の確認）。処方箋の印刷と交付（REQ-511、`prescription-slips.md`、ADR-0056）。文書の作成と出力（HZ-583〜600。REQ-324 の3・5、REQ-330〜333、`documents.md`、ADR-0063。#550。続きの番号の HZ-600 もここに含める） | REQ-410、REQ-412、REQ-601、REQ-602、REQ-603、REQ-604、`lab-orders-and-nutrition-requests.md`（#532・#537）、`lab-results-import.md`（#533）、`lab-results-review.md`（#534）、ADR-0042、ADR-0045 |
| HZ-601〜699 | 問診の取り込みと患者の申告（問診票の画像の添付、書き写し、確かめ、結び付けの取消・結び付け直し、別の患者の画像を移す、申告の表示、問診の項目の設定） | REQ-102、REQ-204 の4、REQ-205（申告と台帳の分け）、NFR-036 の4、`questionnaire-intake.md`（#546）、ADR-0054 |
| HZ-701〜799 | 栄養指導の記録の画面（書き始め、確定、訂正・取消、医師の「読んだ」）。HZ-501〜600 が埋まったため、栄養指導の続きをここに置く（依頼と記録の結び付けは HZ-515〜532） | REQ-304、REQ-306、REQ-412、`nutrition-records.md`（#538・#1126）、ADR-0053 |
| HZ-801〜899 | 職員の管理と権限（利用停止・無効化、資格情報の管理者の操作、使える管理者を残すこと、止めた医師の仕事の残り、安全設定の変更と確かめ） | NFR-006・007・009・010・013、REQ-701、`staff-administration.md`（#84）、ADR-0065 |
| HZ-901〜999 | 受付・診療録・会計連携の流れの続き（HZ-101〜199 が埋まったため）。項目は HZ-101〜199 と同じ章に置く | HZ-101〜199 と同じ（HZ-902 は REQ-302・303・321） |

M3 の段（資格確認・予診・検査・栄養指導・処方箋・次回の目安）の行がどこにあるかは、下の「M3 の業務の段ごとの結び付き」にまとめる。

### 試験の置き場所（略号）

| 略号 | ファイル |
| --- | --- |
| API受入 | `tests/Zero.Api.Tests/Patients/Issue87PatientsAcceptanceTests.cs` |
| API記録 | `tests/Zero.Api.Tests/Patients/Issue87PatientsRecordsTests.cs` |
| API組 | `tests/Zero.Api.Tests/Patients/Issue87PatientsIdentityPairTests.cs` |
| API安全 | `tests/Zero.Api.Tests/Patients/Issue87PatientsSecurityTests.cs` |
| DB | `tests/Zero.Api.Tests/Patients/PatientsDatabaseTests.cs` |
| 単体 | `tests/Zero.Api.Tests/Patients/PatientsUnitTests.cs` |
| 分離 | `tests/Zero.Api.Tests/TenantIsolation/PatientsCases.cs` |
| 画面 | `web/src/patients/patients.test.tsx` |
| 書式 | `web/src/patients/format.test.ts` |
| 帯2 | `web/src/shell/PatientBanner.test.tsx` |
| 土台 | `web/src/App.shell.test.tsx`・`web/src/App.lock.test.tsx` |
| 通し | `web/e2e/patients.e2e.ts`（本物のブラウザと本物のサーバー） |
| 受付API | `tests/Zero.Api.Tests/Reception/Issue244ReceptionAcceptanceTests.cs` |
| 受付DB | `tests/Zero.Api.Tests/Reception/Issue244ReceptionDatabaseTests.cs` |
| 受付遷移 | `tests/Zero.Api.Tests/Reception/Issue244ReceptionTransitionTests.cs` |
| 分離（受付） | `tests/Zero.Api.Tests/TenantIsolation/ReceptionCases.cs` |
| 受付画面 | `web/src/reception/reception.test.tsx` |
| 通し（受付） | `web/e2e/reception.e2e.ts`（本物のブラウザと本物のサーバー） |
| 職種API | `tests/Zero.Api.Tests/Auth/Issue185SessionRolesTests.cs`・`tests/Zero.Api.Tests/Auth/Issue185SessionRolesByStaffTests.cs` |
| 帯1受入 | `web/src/shell/Workspace.issue185.test.tsx` |
| 帯1 | `web/src/shell/Workspace.frame.test.tsx` |
| 通し（枠） | `web/e2e/shell-frame.e2e.ts`（本物のブラウザと本物のサーバー） |
| 連携API | `tests/Zero.Api.Tests/BillingLink/Issue246BillingLinkAcceptanceTests.cs` |
| 連携DB | `tests/Zero.Api.Tests/BillingLink/Issue246BillingLinkDatabaseTests.cs` |
| 連携障害 | `tests/Zero.Api.Tests/BillingLink/Issue246BillingLinkResilienceTests.cs` |
| 連携台本 | `tests/Zero.Api.Tests/BillingLink/ReceiptSystemContract/`（振る舞いの台本と模擬の相手の故障） |
| 予約API | `tests/Zero.Api.Tests/Reception/Issue345AppointmentAcceptanceTests.cs` |
| 予約DB | `tests/Zero.Api.Tests/Reception/Issue345AppointmentDatabaseTests.cs` |
| 予約順番 | `tests/Zero.Api.Tests/Reception/Issue345AppointmentOrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える） |
| 予約書出 | `tests/Zero.Api.Tests/Reception/Issue345AppointmentExportTests.cs` |
| 結付API | `tests/Zero.Api.Tests/Reception/Issue368AppointmentEncounterAcceptanceTests.cs`（予約と受付の結び付け。#368） |
| 結付DB | `tests/Zero.Api.Tests/Reception/Issue368AppointmentEncounterDatabaseTests.cs` |
| 結付順番 | `tests/Zero.Api.Tests/Reception/Issue368AppointmentEncounterOrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える） |
| 結付書出 | `tests/Zero.Api.Tests/Reception/Issue368AppointmentEncounterExportTests.cs` |
| 処方照合 | `tests/Zero.Api.Tests/Orders/Issue421PrescriptionMixupAcceptanceTests.cs`（患者・受付の照合と写す。#421） |
| 処方量 | `tests/Zero.Api.Tests/Orders/Issue421PrescriptionDoseAcceptanceTests.cs`（量・単位・基準・補足の量） |
| 処方確定 | `tests/Zero.Api.Tests/Orders/Issue421PrescriptionFinalizeAcceptanceTests.cs`（確定と、記録の確定・受付の状態との関係） |
| 処方DB | `tests/Zero.Api.Tests/Orders/Issue421PrescriptionDatabaseTests.cs` |
| 訂正受入 | `tests/Zero.Api.Tests/Records/Issue422CorrectionAcceptanceTests.cs` |
| 取消受入 | `tests/Zero.Api.Tests/Records/Issue422VoidRewriteDiscardAcceptanceTests.cs` |
| 訂正DB | `tests/Zero.Api.Tests/Records/Issue422RecordCorrectionsDatabaseTests.cs` |
| 版と履歴 | `tests/Zero.Api.Tests/Records/Issue422VersionsAndHistoryTests.cs` |
| 受付と会計 | `tests/Zero.Api.Tests/Records/Issue422EncounterAndBillingTests.cs` |
| 順番 | `tests/Zero.Api.Tests/Records/Issue422OrderIndependenceTests.cs` |
| 書き出し | `tests/Zero.Api.Tests/TenantExport/Issue422ExportTests.cs` |
| 処方順番 | `tests/Zero.Api.Tests/Orders/Issue421PrescriptionOrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える） |
| 処方単体 | `tests/Zero.Api.Tests/Orders/Issue421DoseRulesUnitTests.cs`（量の読み取り・換算の規則・補足の量の検出） |
| 処方画面 | `web/src/prescriptions/prescriptions.test.tsx` |
| 通し（処方） | `web/e2e/prescription-mixups.e2e.ts`（本物のブラウザと本物のサーバー） |
| 病名API | `tests/Zero.Api.Tests/Orders/Issue466DiseaseAcceptanceTests.cs`（付ける・変える・一覧・版の履歴の API。#466） |
| 病名読み | `tests/Zero.Api.Tests/Orders/Issue466DiseaseBillingReadTests.cs`（公開の読み `IEncounterDiseasesForBilling` と公開の型） |
| 病名DB | `tests/Zero.Api.Tests/Orders/Issue466DiseaseDatabaseTests.cs` |
| 病名順番 | `tests/Zero.Api.Tests/Orders/Issue466DiseaseOrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える） |
| 病名実装 | `tests/Zero.Api.Tests/Orders/Issue466DiseaseImplementationTests.cs`（実装の PR で足した試験） |
| 継続通し | `tests/Zero.Api.Tests/CareSupport/CareThroughTimeTests.cs`（時計を進める通し試験。CASE-02 と E2 の筋書き。#273） |
| 継続実装 | `tests/Zero.Api.Tests/CareSupport/CareImplementationTests.cs`（抽出の判定の単体と、記録の形が崩れたときの扱い。#273） |
| 継続DB | `tests/Zero.Api.Tests/CareSupport/CareDatabaseTests.cs`（`care` スキーマの制約。#273） |
| 継続失敗 | `tests/Zero.Api.Tests/CareSupport/CareFailureTests.cs`（患者の鍵の食い違い・登録の前の確かめ・認可。#273） |
| 継続構造 | `tests/Zero.Api.Tests/CareSupport/CareStructureTests.cs`（参照の向きと、本体の患者IDを使わないこと。#273） |
| 継続引き | `tests/Zero.Api.Tests/CareSupport/Issue308SourcePatientLookupAcceptanceTests.cs`（登録の前に連携元の患者を引いた記録。#308） |
| 会計照会 | `tests/Zero.Api.Tests/BillingLink/Issue542InquiryTests.cs`（会計の結果の照会。#542、`billing-link-m3.md` 14.4） |
| 会計済み | `tests/Zero.Api.Tests/BillingLink/Issue542ConfirmTests.cs`（受付を会計済みにする操作と自動の設定。14.6） |
| 会計順番 | `tests/Zero.Api.Tests/BillingLink/Issue542OrderTests.cs`（操作の順番を入れ替える） |
| 会計DB | `tests/Zero.Api.Tests/BillingLink/Issue542DatabaseTests.cs`（照会・伝票・会計済みの表の制約。14.5） |
| 会計権限 | `tests/Zero.Api.Tests/BillingLink/Issue542AuthorizationAndLogTests.cs`（職種・医療機関の分離・ログ） |
| 会計取消 | `tests/Zero.Api.Tests/BillingLink/Issue542SettledCancellationTests.cs`（会計済みの受付の取消。14.3） |
| 会計実装 | `tests/Zero.Api.Tests/BillingLink/Issue542ImplementationTests.cs`（実装の PR #601 で足した試験） |
| 連携画面 | `web/src/billing/billing.test.tsx`（画面B。会計の結果は「画面B の「4. 会計の結果」」の `describe`） |
| 通し（症例） | `web/e2e/case01.e2e.ts`（CASE-01 の通し試験。本物のブラウザと本物のサーバー） |
| 継続画面API | `tests/Zero.Api.Tests/CareSupport/Issue556CareScreenApiAcceptanceTests.cs`（画面のために足した API。#556） |
| 継続画面 | `web/src/care/care.test.tsx`（継続管理の画面 K1〜K8。#556） |
| 継続器受入 | `web/src/care/careFrame.acceptance.test.tsx`（継続管理の画面 K1〜K5・K8 と台帳の窓の載せ替え。受入テスト。#825） |
| 継続器実装 | `web/src/care/careTaskFrame.impl.test.tsx`（作業の詳細 K2・K4。実装の試験。#825） |
| 通し（継続器） | `web/e2e/care-frame.e2e.ts`（本物のブラウザ。応答は差し替え。#825） |
| 追記API | `tests/Zero.Api.Tests/Records/Issue548AddendumAcceptanceTests.cs`（記録の追記。#548） |
| 追記DB | `tests/Zero.Api.Tests/Records/Issue548AddendumDatabaseTests.cs` |
| 追記順 | `tests/Zero.Api.Tests/Records/Issue548OrderIndependenceTests.cs`（操作の順番を変えても成り立つか） |
| 追記出入 | `tests/Zero.Api.Tests/TenantExport/Issue548ExportTests.cs` |
| 追記画面 | `web/src/records/addenda.test.tsx`（画面X の追記の部品。#548） |
| 追記見直し | `web/src/records/addendaReview.test.tsx`（追記の知らせの場所・下書きの形・書きかけ。PR #656 の画面の確認の直し） |
| 追記訂正画面 | `web/src/records/addendumCorrection.acceptance.test.tsx`（追記の訂正・古い版・引用の表示の受入テスト。#658） |
| 追記書きかけ | `web/src/records/addendumUnsaved.acceptance.test.tsx`（画面H・画面X の書きかけの受入テスト。#658） |
| 追記結果 | `web/src/records/addendumOutcome.test.tsx`（結果が分からないとき・読み直しの失敗・保存を待つ間の入力と確定の窓の中身。実装の試験。#658） |
| 確定重なり受入 | `web/src/records/confirmOverlap.acceptance.test.tsx`（保存を待つ間にほかの窓・離れる操作があったときの、診察の記録と追記の確定の窓。受入テスト。偽のサーバー。#1296） |
| 確定重なり実装 | `web/src/records/confirmGate.impl.test.tsx`（同じ場面のうち、離れる前の確かめが出ない離れ方・離れる操作が先の場合・同時に届いた応答。実装の試験。#1296） |
| 指示重なり受入 | `web/src/records/confirmOverlapOrders.acceptance.test.tsx`（処方・検査の指示・栄養指導の依頼の確定の窓。保存と一覧の読み直しを待つ間。受入テスト。偽のサーバー。#1322） |
| 指示重なり実装 | `web/src/records/confirmOverlapOrders.impl.test.tsx`（処方の取消の窓、離れる操作の保存の間に確定へ進んだ順番、「確定へ進んでいません」の知らせの場所と送り方、離れる前の確かめのボタンの言葉と、出ている間に追記の欄が消えた場面。実装の試験。#1322） |
| 離れる重なり受入 | `web/src/records/confirmOverlapLeave.acceptance.test.tsx`（離れる前の確かめと、待っている追記の保存の結果。受入テスト。#1322） |
| 文書重なり受入 | `web/src/documents/confirmOverlapDocument.acceptance.test.tsx`（文書を書く画面の確定の窓。受入テスト。#1322） |
| 文書重なり実装 | `web/src/documents/confirmOverlapDocument.impl.test.tsx`（文書の「確定へ進んでいません」の知らせ。実装の試験。#1322） |
| 指導重なり受入 | `web/src/nutritionRecords/confirmOverlapNutrition.acceptance.test.tsx`（栄養指導の記録の破棄の窓と、確定の窓が保存を待たずに開くこと。受入テスト。#1322） |
| 通し（確定の知らせ） | `web/e2e/confirm-held-notice.e2e.ts`（「確定へ進んでいません」が面の中で読めることと、追記の欄が消えたときの離れる前の確かめ。本物のブラウザと本物のサーバー。応答だけを止める・失敗に替える。#1322） |
| 追記移行 | `tests/Zero.Api.Tests/Records/Issue658AddendumMigrationTests.cs`（行の入った表に追記の移行を当てる前後の比べ。#658） |
| 通し（追記） | `web/e2e/record-addenda.e2e.ts`（追記の流れと、訂正の窓の V-07 の物差し。本物のブラウザと本物のサーバー。#658） |
| 通し（追記の保存） | `web/e2e/addendum-save-confirm.e2e.ts`（訂正の下書きの、保存を挟む操作。本物のブラウザと本物のサーバー。#658） |
| 目安API | `tests/Zero.Api.Tests/Orders/Issue539NextVisitGuideAcceptanceTests.cs`（次回の目安の記録・取り除き・照合。#539） |
| 目安受付 | `tests/Zero.Api.Tests/Orders/Issue539NextVisitReceptionAcceptanceTests.cs`（受付一覧の目安・次の予約と、目安から取る予約） |
| 目安一覧 | `tests/Zero.Api.Tests/Orders/Issue539UnbookedListAcceptanceTests.cs`（次回の予約がない患者の一覧） |
| 目安前 | `tests/Zero.Api.Tests/Orders/Issue539PriorGuideAcceptanceTests.cs`（前の目安・後の目安の読みと、取り消した受付の目安） |
| 目安順 | `tests/Zero.Api.Tests/Orders/Issue539NextVisitOrderIndependenceTests.cs`（操作の順番を変えても成り立つか。#539） |
| 目安出入 | `tests/Zero.Api.Tests/TenantExport/Issue539NextVisitGuideExportTests.cs`（次回の目安の書き出しと取り込み。#539 の NV-17） |
| 医療機関情報 | `tests/Zero.Api.Tests/Access/Issue910FacilityProfileAcceptanceTests.cs`（医療機関の届け出た情報の記録と読み・権限・競合・送り直し・値の形・監査。#910） |
| 医療機関情報DB | `tests/Zero.Api.Tests/Access/Issue910FacilityProfileDatabaseTests.cs`（DB の CHECK・一意・外部キー・権限、関門の性格。#910） |
| 医療機関情報分離 | `tests/Zero.Api.Tests/Access/Issue910FacilityProfileIsolationTests.cs`（医療機関の分離。PS-29） |
| 医療機関情報順 | `tests/Zero.Api.Tests/Access/Issue910FacilityProfileOrderIndependenceTests.cs`（操作の順番を変えても成り立つか。#910） |
| 医療機関情報出入 | `tests/Zero.Api.Tests/TenantExport/Issue910FacilityProfileExportTests.cs`（書き出しと取り込み。#910） |
| 取消画面 | `web/src/diseases/diseases.cancel.test.tsx`（病名の取消の画面 U-5 の受入テスト。面D1・窓D5・取消の後・取消の段・段D3 の取消の帯・面D1 の古い表示。#848） |
| 取消画面実装 | `web/src/diseases/diseasePanel.cancelFocus.test.tsx`（面D1 の結果が分からない取消の窓を閉じた後のフォーカス・完了の知らせの形。#848 の実装の試験） |
| 病名読み画面 | `web/src/diseases/diseases.read.test.tsx`（看護師の段D6 の受入テスト。#848） |
| 取消連携画面 | `web/src/billing/billing.diseaseCancel.test.tsx`（画面B の送った後に取消した病名の示し。#848 の受入テスト） |
| 中途直し画面 | `web/src/billing/medicalDataCorrection.test.tsx`（画面B の中途データの直し（BL-5 の操作）の押した後の流れ。#848 の実装の試験） |
| 中途不明画面受入 | `web/src/billing/unknownResult.acceptance.test.tsx`（画面B の中途データで結果が分からないとき・`replace-not-allowed` の後・符号14 の拒否の受入テスト。#1309） |
| 中途不明画面 | `web/src/billing/unknownResult.test.tsx`（同じ範囲の実装の試験。台帳を読み直せないとき・符号14 の次の手。#1309・#1326・#1330） |
| 中途未読台帳受入 | `web/src/billing/unreadPendingLedger.acceptance.test.tsx`（画面B で、最後に読めた台帳の中途データの結果が分からないまま、台帳を読み直せないときの受入テスト。#1326） |
| 中途停止注意受入 | `web/src/billing/unreadStopCaution.acceptance.test.tsx`（画面B で、「レセコンに入れないで」の注意が出ていた・送信が 409 で断られた・操作を送っている間に、台帳を読み直せないときの受入テスト。#1330） |
| 中途送信画面 | `web/src/billing/medicalDataSend.acceptance.test.tsx`（画面B の「3. 中途データ」と送る窓の受入テスト。MD-V2〜V4・V6〜V8・V10・V12・V14〜V16。#543） |
| 中途送信画面実装 | `web/src/billing/medicalDataSection.test.tsx`（同じ節の実装の試験。フォーカス・来院と受付の状態・照会・確かめ直し・削除した後の状態。#543） |
| 会計器受入 | `web/src/billing/billingFrame.acceptance.test.tsx`（会計連携の4画面の載せ替えの受入テスト。画面B・確かめの窓3つ・レセコンの受付・照らし合わせる・設定。偽のサーバー。#822） |
| レセコン受付画面 | `web/src/billing/receiptVisits.test.tsx`（レセコンの受付の一覧・照らし合わせる・設定の実装の試験。#429・#822） |
| 照合断り受入 | `web/src/billing/receiptMatchRefused.acceptance.test.tsx`（照らし合わせる画面で断られた後の、続けての押し・フォーカス・文の受入テスト。偽のサーバー。#1407） |
| 照合断り実装 | `web/src/billing/receiptMatchRefused.test.tsx`（同じ画面の実装の試験。答えを待つ間のフォーカス、画面が消えた後の答え、「同じ日の受付がある」の段から結び付けて断られた・分からない後。#1407） |
| 通し（照合断り） | `web/e2e/receipt-match-refused.e2e.ts`（同じ画面の続けての押しとフォーカスの受入テスト。本物のブラウザ。レセコンの受付の一覧と、作る・結び付ける口の答えは差し替え。#1407） |
| 通し（照合断り実装） | `web/e2e/receipt-match-reason.e2e.ts`（断りの理由の全文と操作の列が同時に見えること。差し替えは同じ。#1407） |
| 通し（会計器） | `web/e2e/billing-frame.e2e.ts`（載せ替えた4画面の見える位置とフォーカス。本物のブラウザ。伝票・レセコンの受付などの応答は差し替え。#822） |
| 通し（会計器実装） | `web/e2e/billing-frame-impl.e2e.ts`（レセコンの受付の一覧の列の重なり。本物のブラウザ。一覧の応答は差し替え。#822） |
| 中途一覧実装 | `web/src/reception/medicalData.test.ts`（受付一覧の会計連携の列・絞り込み・件数の、中途データの分の実装の試験。#430・#543） |
| 中途止まる理由 | `web/src/billing/medicalDataStop.test.ts`（止まる理由と終わりの文の決め方、下見の応答の読み方、台帳を読み直せない間に残す注意の決め方の単体の試験。#543・#1326・#1330） |
| 中途一覧印 | `web/src/reception/medicalDataMarks.acceptance.test.ts`（受付一覧の会計連携の列の受入テスト。MD-V8・V9。#543） |
| 中途通し | `web/e2e/medical-data.e2e.ts`（中途データを確かめて送る通し試験。MD-V1・V2・V5・V7。本物のブラウザと本物のサーバー。MD-V1・V2・V5 は、下見の応答の中身だけを長い架空の内容に差し替える。#543） |
| 取消通し | `web/e2e/disease-cancel.e2e.ts`（病名の取消・段D6 の通し試験。本物のブラウザと本物のサーバー。#848） |
| 病名タブ戻り | `web/src/diseases/diseases.tabReread.test.tsx`（診察画面の［病名］のタブに戻ったときの面D1 の読み直し。業務画面ごと動かす実装の試験。#941） |
| 問診照合 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireIdentityTests.cs`（問診の患者・受付の照合、取消・結び付け直し、別の患者の画像の取り除きと移し。#546） |
| 問診画像 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireImageTests.cs`（画像の受け入れ・落とす情報・配信の見出し・監査とログ） |
| 問診状態 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireStateTests.cs`（確かめ・送り直し・同時の書き込み・申告と台帳・版・職種・医療機関・未入力・診察との前後） |
| 問診確かめ | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireConfirmationTests.cs`（確かめた時点の版と値・同じ職員の印・履歴の種類。QI-29） |
| 問診確かめ実装 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireConfirmationImplementationTests.cs`（実装の PR で足した QI-29 の試験） |
| 問診DB | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireDatabaseTests.cs`（DB の制約。QI-05） |
| 問診順番 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireOrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える。QI-21） |
| 問診理由 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireAccessReasonTests.cs`（過去の受付の問診の読みと開く理由。PR #933 のセキュリティ M1） |
| 問診同時 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireConcurrencyTests.cs`（診察の開始・記録の確定と問診の変更の同時、読みの途中の書き込みと結び付け直し。HZ-605・611・623） |
| 問診部品 | `tests/Zero.Api.Tests/Reception/Issue546ImageFilesComponentTests.cs`（画像の検査の部品の参照と細工した入力。QI-14・QI-27） |
| 問診出入 | `tests/Zero.Api.Tests/TenantExport/Issue546QuestionnaireExportTests.cs`（書き出しと取り込み。QI-19） |
| 問診出入実装 | `tests/Zero.Api.Tests/TenantExport/Issue546QuestionnaireExportImplementationTests.cs`（実装の PR で足した書き出しの試験） |
| 分離（問診） | `tests/Zero.Api.Tests/TenantIsolation/QuestionnaireCases.cs`（問診の口ごとの医療機関の分離。QI-17） |
| 問診画面API | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireScreenImplementationTests.cs`（画面の PR で足した API の試験） |
| 問診後続 | `web/src/questionnaires/questionnaireFollowups.test.tsx`（画面の PR のレビューで残った推奨と不具合の直しの試験。#546） |
| 問診最初の添付 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireFirstImageTests.cs`（問診のない受付への最初の添付の口の受入テスト。断られた画像・照合・権限・送り直し・同時・途中で止まった場合・乱数の順番。6.2a） |
| 問診面 | `web/src/questionnaires/questionnaireScreen.acceptance.test.tsx`（画面Q の対象の患者・書き写し・添付・取り違えを直す操作・失敗したとき。#546。以下「問診…」の画面の試験は、偽の API に当てる vitest） |
| 問診確かめ窓 | `web/src/questionnaires/questionnaireConfirm.acceptance.test.tsx`（確認済みにする窓、確認済みのあとの変更、書き写した職員と確かめた職員） |
| 問診診察 | `web/src/questionnaires/questionnaireExam.acceptance.test.tsx`（診察画面のまとまり・窓・処方の面の申告の行） |
| 問診遅れ | `web/src/questionnaires/questionnaireLate.acceptance.test.tsx`（遅れて届いた応答を捨てる、乱数の順番） |
| 問診切替 | `web/src/questionnaires/questionnaireSwitch.acceptance.test.tsx`（書き込み・取り違えを直す操作の途中で患者を切り替える、断られた操作） |
| 問診読直 | `web/src/questionnaires/questionnaireReread.acceptance.test.tsx`（別の職員が直した申告を黙って戻さない） |
| 問診古い | `web/src/questionnaires/questionnaireStale.acceptance.test.tsx`（60秒ごとの読み直しが失敗したときの「古い表示」） |
| 問診栄養 | `web/src/questionnaires/questionnaireDietitian.acceptance.test.tsx`（管理栄養士の入口と、読むだけの画面Q） |
| 問診面実装 | `web/src/questionnaires/questionnaireScreen.test.tsx`（実装の PR で足した画面の試験） |
| 問診見直 | `web/src/questionnaires/questionnaireReview.test.tsx`（PR #1125 のレビューの直しで足した画面の試験） |
| 問診保存結果受入 | `web/src/questionnaires/questionnaireSaveOutcome.acceptance.test.tsx`（書き写しの保存の結果が分からないとき、書きかけの間に取り消された後の知らせ。#546。偽の API） |
| 問診保存結果実装 | `web/src/questionnaires/questionnaireSaveOutcome.test.tsx`（同じ場面のうち受入テストにない道と、［直す理由を入れる］。PR #1284 の実装で足した。偽の API） |
| 問診ロック受入 | `web/src/questionnaires/questionnaireLockNotice.acceptance.test.tsx`（保存していない書き写しがロックで消えたことの、解いた後の知らせ。#546。偽の API） |
| 通し（問診） | `web/e2e/questionnaire.e2e.ts`・`web/e2e/questionnaire-exam.e2e.ts`（本物のサーバーと Chromium） |
| 問診項目設定 | `web/src/questionnaires/questionnaireItemSettings.acceptance.test.tsx`（画面QS「問診の項目の設定」。#546。偽の API） |
| 問診項目書きかけ | `web/src/questionnaires/questionnaireItemDraft.acceptance.test.tsx`（書いている間に項目の名前が変わる・使わない項目になる。偽の API） |
| 問診項目名前 | `web/src/questionnaires/questionnaireItemRename.acceptance.test.tsx`（確かめた後に項目の名前だけが変わった答え。偽の API） |
| 問診項目実装 | `web/src/questionnaires/questionnaireItemsScreen.test.tsx`（PR #1238 の実装で足した画面の試験。偽の API） |
| 問診項目権限 | `tests/Zero.Api.Tests/Reception/Issue546QuestionnaireItemPermissionTests.cs`（項目の書き込みの口の権限） |
| 通し（問診項目） | `web/e2e/questionnaire-items.e2e.ts`（本物のサーバーと Chromium。V-QS-1・2・7 は項目の一覧の応答だけを決まった中身に差し替える） |
| 処方箋発行 | `tests/Zero.Api.Tests/Orders/Issue541SlipIssueTests.cs`（刷れる版・患者の照合・送り直し・権限・監査。#541） |
| 処方箋中身 | `tests/Zero.Api.Tests/Orders/Issue541SlipContentTests.cs`（紙の写しの中身・ページ割り・収まらない行） |
| 処方箋組み | `tests/Zero.Api.Tests/Orders/Issue541SlipComposerUnitTests.cs`（写しを組む関数の単体の試験。刷れない文字・枚数の上限・写しの読み戻し） |
| 処方箋保険 | `tests/Zero.Api.Tests/Orders/Issue541SlipInsuranceAndFacilityTests.cs`（保険の選択・医療機関の情報・署名の設定） |
| 処方箋再発行 | `tests/Zero.Api.Tests/Orders/Issue541SlipReissueTests.cs`（区分・交付年月日・使用期間） |
| 処方箋交付 | `tests/Zero.Api.Tests/Orders/Issue541SlipHandoverTests.cs`（交付・始末・受付一覧の印・控え） |
| 処方箋一覧 | `tests/Zero.Api.Tests/Orders/Issue541SlipAttentionTests.cs`（日をまたぐ「始末の要る処方箋」の一覧） |
| 処方箋出さない | `tests/Zero.Api.Tests/Orders/Issue541SlipWaiverTests.cs`（医師の「出さない」の記録） |
| 処方箋DB | `tests/Zero.Api.Tests/Orders/Issue541SlipDatabaseTests.cs`（鎖・外部キー・CHECK・トリガー・権限・行単位のセキュリティ） |
| 処方箋順番 | `tests/Zero.Api.Tests/Orders/Issue541SlipOrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える。PS-40） |
| 処方箋患者一覧 | `tests/Zero.Api.Tests/Orders/Issue996PatientSlipsTests.cs`（患者の処方箋の一覧（8.4）・閲覧の理由・件数だけの口。PS-49。#996） |
| 処方箋見本照合 | `tests/Zero.Api.Tests/Orders/Issue996SlipPreviewTests.cs`（窓で見た中身と刷る中身の照らし、前の日の受付の印、使用期間、保険の有効期間。PS-50〜PS-52 など。#996） |
| 処方箋要約値 | `tests/Zero.Api.Tests/Orders/Issue996SlipDigestUnitTests.cs`（要約値・使用期間・備考の文の単体。#996） |
| 処方箋枠 | `tests/Zero.Api.Tests/Orders/Issue996SlipFrameTests.cs`（紙の枠に収まる段の数え方と、通し試験の PS-44 が測る場面がサーバーの作る中身と同じことの単体。#996） |
| 処方箋画面 | `web/src/prescriptions/prescriptionSlips.issue996.test.tsx`（処方箋の画面の受入テスト。偽の API。#996） |
| 処方箋画面実装 | `web/src/prescriptions/slips.impl.test.tsx`（実装の PR で足した画面の試験。偽の API。#996） |
| 通し（処方箋） | `web/e2e/prescription-slips.e2e.ts`（処方箋の画面の通し試験。本物のブラウザと本物のサーバー。#996） |
| 通し（処方箋残り） | `web/e2e/prescription-slips-remaining.e2e.ts`（処方箋の画面の通し試験の残り。本物のブラウザと本物のサーバー。理由の 403 と、前の日の受付の印は、応答を差し替える試験がある。#1086） |
| 理由の窓受入 | `web/src/shell/Workspace.issue1207.test.tsx`（開く理由の窓の求めが重なる場面の受入テスト。偽の API。#1207） |
| 理由の窓実装 | `web/src/shell/Workspace.issue1207.impl.test.tsx`（同じ場面の、実装の PR で足した試験。偽の API。#1207） |
| 医療機関情報画面 | `web/src/facility/FacilityProfileScreen.test.tsx`（医療機関の情報の設定の画面。#996） |
| 投与総量受入 | `tests/Zero.Api.Tests/Orders/Issue911TotalQuantityAcceptanceTests.cs`（#911） |
| 投与総量の理由 | `tests/Zero.Api.Tests/Orders/Issue911TotalQuantityCauseTests.cs`（#911） |
| 投与総量DB | `tests/Zero.Api.Tests/Orders/Issue911TotalQuantityDatabaseTests.cs`（#911） |
| 投与総量マスタ | `tests/Zero.Api.Tests/Orders/Issue911TotalUnitMasterTests.cs`（#911） |
| 投与総量の順番 | `tests/Zero.Api.Tests/Orders/Issue911TotalQuantityOrderIndependenceTests.cs`（#911） |
| 処方箋出入 | `tests/Zero.Api.Tests/TenantExport/Issue541PrescriptionSlipExportTests.cs`（書き出しと取り込み。PS-45） |
| 投与総量書き出し | `tests/Zero.Api.Tests/TenantExport/Issue911TotalQuantityExportTests.cs`（#911） |
| 医療機関情報頼みID | `tests/Zero.Api.Tests/Access/Issue910FacilityProfileRequestIdTests.cs`（#910） |
| 検査漏れ抽出 | `tests/Zero.Api.Tests/CareSupport/Issue562ExtractionTests.cs`（何を拾うか・受診中断と並ぶこと・拾い直し・使っていない種類・失敗。#562） |
| 検査漏れ印 | `tests/Zero.Api.Tests/CareSupport/Issue562MarksAndCloseTests.cs`（作業の印・閉じ方・患者の照合・開示・閉じた後） |
| 検査漏れ順番 | `tests/Zero.Api.Tests/CareSupport/Issue562OrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える） |
| 検査漏れ片付き | `tests/Zero.Api.Tests/CareSupport/Issue562SettledByOrderTests.cs`（実装の試験） |
| 検査漏れ閉じ方 | `tests/Zero.Api.Tests/CareSupport/Issue562CloseAfterEnrollmentEndedTests.cs`（登録が終わった作業の「結果を確かめた」、取り違えた指示の作業を閉じた後。実装の試験） |
| 検査漏れ参照 | `tests/Zero.Api.Tests/CareSupport/Issue562ReportReferenceTests.cs`（検査の報告が指す指示の参照の形。実装の試験） |
| 検査漏れDB | `tests/Zero.Api.Tests/CareSupport/Issue562DatabaseTests.cs`（`care` の表の制約と移行） |
| 検査漏れ別登録 | `tests/Zero.Api.Tests/CareSupport/Issue562StillMatchingVisitTests.cs`（受診中断の「閉じた後も」の列の外部キー。実装の試験） |
| 検査漏れ読み | `tests/Zero.Api.Tests/FhirApi/Issue562LabReadTests.cs`（本体の標準の読み `ServiceRequest`・`DiagnosticReport`） |
| 検査漏れ本体 | `tests/Zero.Api.Tests/FhirApi/Issue562ZeroSourceTests.cs`（連携元を本体にした抽出と詳細） |
| 検査漏れ出入 | `tests/Zero.Api.Tests/TenantExport/Issue562LabFollowUpExportTests.cs`（書き出しと取り込み） |
| 目安抽出読み | `tests/Zero.Api.Tests/FhirApi/Issue561GuideReadTests.cs`（本体の標準の読み。`ServiceRequest` の `FOLLOWUP`。#561） |
| 集計API | `tests/Zero.Api.Tests/CareSupport/Issue558CareMetricsTests.cs`（継続管理の指標の集計の口と、数から降りる一覧。#558） |
| 集計規則 | `tests/Zero.Api.Tests/CareSupport/Issue558MetricsRulesTests.cs`（数え方。DB を使わない。#558） |
| 集計画面 | `web/src/care/metrics/metrics.test.tsx`（画面K9・K10。偽の API。#558） |
| 通し（集計） | `web/e2e/care-metrics.e2e.ts`（V-52〜V-54。本物のブラウザと画面。集計と一覧の応答は差し替え。#1228） |
| 通し（症例2） | `web/e2e/case02.e2e.ts`（CASE-02 の通し試験。本物のブラウザと本物のサーバー。終わりの集計の確かめは #1228） |
| 目安抽出一致 | `tests/Zero.Api.Tests/FhirApi/Issue561SameAnswerTests.cs`（本体の一覧と同じ答えになること。#561） |
| 目安抽出本体 | `tests/Zero.Api.Tests/FhirApi/Issue561ZeroSourceTests.cs`（連携元を本体にした抽出と詳細。#561） |
| 目安抽出順番 | `tests/Zero.Api.Tests/FhirApi/Issue561OrderIndependenceTests.cs`（操作の順番を乱数（種を固定）で入れ替える。#561） |
| 目安抽出場面 | `tests/Zero.Api.Tests/CareSupport/Issue561ScenarioTests.cs`（`next-visit-follow-up.md` 5.7 の場面。#561） |
| 目安抽出拾い | `tests/Zero.Api.Tests/CareSupport/Issue561PickAndRepickTests.cs`（境目・拾い直し・条件の切り替え・失敗。#561） |
| 目安抽出開示 | `tests/Zero.Api.Tests/CareSupport/Issue561DisclosureTests.cs`（条件の表示・設定・詳細・印の文。#561） |
| 目安抽出DB | `tests/Zero.Api.Tests/CareSupport/Issue561DatabaseTests.cs`（`care` の表の制約。#561） |
| 目安抽出出入 | `tests/Zero.Api.Tests/TenantExport/Issue561NextVisitFollowUpExportTests.cs`（書き出しと取り込み。#561） |
| 目安抽出実装 | `tests/Zero.Api.Tests/CareSupport/Issue561ImplementationTests.cs`（判定の細部・印の文・移行。実装の試験。#561） |
| 当日の予約 | `tests/Zero.Api.Tests/CareSupport/Issue1177TodaysAppointmentTests.cs`（今日の予約がある患者を最終受診からの期間で拾わず、来なければ翌日に拾う。受入テスト。#1177） |
| 当日の予約順番 | `tests/Zero.Api.Tests/CareSupport/Issue1177OrderIndependenceTests.cs`（同。操作の順番を乱数（種を固定）で入れ替える。#1177） |
| 当日の予約本体 | `tests/Zero.Api.Tests/FhirApi/Issue1177ZeroSourceTests.cs`（同。連携元を本体にした抽出。#1177） |
| 当日の予約実装 | `tests/Zero.Api.Tests/CareSupport/Issue1177ImplementationTests.cs`（印の文・条件の文・ほかの理由の作業の印。実装の試験。#1177） |
| 目安抽出文 | `tests/Zero.Api.Tests/CareSupport/Issue561ScreenTextTests.cs`（画面に出す文が、実際の抽出と合うこと。#561） |
| 目安抽出範囲 | `tests/Zero.Api.Tests/FhirApi/Issue561GuideScopeTests.cs`（詳細で目安を読む・出す範囲。#561） |
| 目安一覧読み | `tests/Zero.Api.Tests/FhirApi/Issue561ListReadTests.cs`（一覧で目安を読む患者。実装の試験。#561） |
| 目安詳細画面 | `web/src/care/nextVisitDetail.acceptance.test.tsx`（作業の詳細。受入テスト。#561） |
| 目安閉じる画面 | `web/src/care/nextVisitClose.acceptance.test.tsx`（閉じる窓。受入テスト。#561） |
| 目安一覧設定画面 | `web/src/care/nextVisitListSettings.acceptance.test.tsx`（一覧と設定。受入テスト。#561） |
| 目安画面実装 | `web/src/care/nextVisitGuide.test.tsx`（実装の試験。#561） |
| 通し（目安） | `web/e2e/next-visit-follow-up.e2e.ts`（本物のブラウザ。応答は差し替え。#561） |
| 検査漏れ画面 | `web/src/care/missedLab.test.tsx`（K1・K2・窓。実装の試験） |
| 検査漏れ画面受入 | `web/src/care/missedLab.acceptance.test.tsx`（K1・K2・窓の受入テスト） |
| 通し（検査漏れ） | `web/e2e/missed-lab.e2e.ts`（V-15〜V-17。本物のブラウザ。サーバーは偽の応答） |
| 継続管理設定画面 | `web/src/care/careSettings.test.tsx`（日数の設定の画面。実装の試験。#1057） |
| 通し（継続管理設定） | `web/e2e/care-settings.e2e.ts`（本物のブラウザと API。#1057） |
| 台帳登録 | `tests/Zero.Api.Tests/FhirApi/Issue557EnrollmentAcceptanceTests.cs`（確かめと登録の API。連携元は本体。#557） |
| 台帳登録架空元 | `tests/Zero.Api.Tests/CareSupport/Issue557FixtureAcceptanceTests.cs`（架空の連携元で、読みの失敗・状態・記録の崩れを作る） |
| 台帳登録数え | `tests/Zero.Api.Tests/FhirApi/Issue557CountSearchAcceptanceTests.cs`（標準の読みの、件数だけの患者の検索） |
| 台帳登録DB | `tests/Zero.Api.Tests/FhirApi/Issue557DatabaseTests.cs`（`care` の表の制約） |
| 台帳登録移行 | `tests/Zero.Api.Tests/CareSupport/Issue557MigrationTests.cs`（移行と、数の規則。実装の試験） |
| 台帳登録失敗 | `tests/Zero.Api.Tests/FhirApi/Issue557WriteFailureTests.cs`（書き込みの途中の失敗。実装の試験） |
| 台帳登録出入 | `tests/Zero.Api.Tests/TenantExport/Issue557EnrollmentExportTests.cs`・`Issue557CorrectionRoundTripTests.cs`（書き出しと取り込み。後のものは実装の試験） |
| 台帳登録画面受入 | `web/src/patients/careEnrollment.acceptance.test.tsx`（基本情報の札と登録の窓。患者の切り替え・ロック・訂正との重なり） |
| 台帳登録画面 | `web/src/care/enrollment/enrollment.test.tsx`（札の状態・3つの窓・失敗。実装の試験） |
| 通し（台帳登録） | `web/e2e/care-enrollment.e2e.ts`（V-38・V-39・CE-5・CE-7・K-20。本物のブラウザとサーバー） |
| 背景出入 | `tests/Zero.Api.Tests/TenantExport/Issue609PatientBackgroundExportTests.cs`（患者の背景の5表の書き出しと取り込み。PB-1〜10。細工は次の2つ。#609） |
| 背景細工 | `tests/Zero.Api.Tests/TenantExport/Issue609PatientBackgroundTamperTests.cs`（同じ5表の細工した書き出し。PB-5） |
| 背景細工実装 | `tests/Zero.Api.Tests/TenantExport/Issue609PatientBackgroundTamperImplementationTests.cs`（同じ。実装の試験） |
| 予診対象受入 | `web/src/records/preinterviewEditTarget.acceptance.test.tsx`（訂正・取消の対象、文の分け、遅れて届いた応答、操作を出す組。偽のサーバー。#531） |
| 予診訂正受入 | `web/src/records/preinterviewCorrection.acceptance.test.tsx`（訂正の窓。同じ） |
| 測定設定受入 | `web/src/records/measurementItemSettings.acceptance.test.tsx`（測定の項目の設定の画面。#531） |
| 測定設定実装 | `web/src/records/measurementItemSettings.test.tsx`（同じ画面の、実装で決めた振る舞い） |
| 通し（測定設定） | `web/e2e/measurement-items.e2e.ts`（同じ画面。本物のサーバー） |
| 予診取消受入 | `web/src/records/preinterviewVoid.acceptance.test.tsx`（取消の窓、取消した予診の見せ方、操作の順番の入れ替え。同じ） |
| 予診編集実装 | `web/src/records/preinterviewEditing.test.tsx`（断られた後の続き、新規の予診で応答がないとき。実装の試験。同じ） |
| 予診栄養実装 | `web/src/records/preinterviewDietitianEntry.test.tsx`（管理栄養士が栄養指導の一覧から画面P に入る入口と、身長・体重だけの入力。実装の試験。同じ） |
| 予診栄養受入 | `web/src/records/preinterviewDietitianVisits.acceptance.test.tsx`（同じ入口。同じ患者に本日の受付が2つある場面が中心。受入テスト。同じ） |
| 通し（予診訂正） | `web/e2e/preinterview-corrections.e2e.ts`（V-PI-1〜6・11。本物のブラウザとサーバー） |
| 予診記録受入 | `web/src/records/preinterviewRecord.acceptance.test.tsx`（画面P の新規の予診の記録：Enter、記録中、2度押し、結果が分からないとき、別の患者・受付、離れるとき。偽のサーバー。#1362） |
| 予診記録実装 | `web/src/records/preinterviewRecord.impl.test.tsx`（同じ画面の、実装で決めた振る舞い。実装の試験。同じ） |
| 通し（予診の記録） | `web/e2e/preinterview-record.e2e.ts`（実際の Enter、ボタンと知らせの見え方、送り直し、2度押し。本物のブラウザとサーバー。範囲の外と送り直しの 403 は応答を差し替える） |

| 利用変更 | `tests/Zero.Api.Tests/Access/Issue84UsageTransitionTests.cs`（職員の利用停止・解除・無効化の API。#84。下の「利用」で始まる行は同じ #84） |
| 利用ログイン | `tests/Zero.Api.Tests/Access/Issue84UsageLoginAndSessionTests.cs`（停止・無効の人のログインとセッション） |
| 利用資格 | `tests/Zero.Api.Tests/Access/Issue84CredentialTests.cs`（管理者による資格情報の操作） |
| 利用同時 | `tests/Zero.Api.Tests/Access/Issue84ConcurrencyTests.cs`（2人の管理者の同時の操作） |
| 利用順番 | `tests/Zero.Api.Tests/Access/Issue84OrderIndependenceTests.cs`（順番を乱数で変える） |
| 利用DB | `tests/Zero.Api.Tests/Access/Issue84UsageDatabaseTests.cs`（表の制約と権限） |
| 利用実装 | `tests/Zero.Api.Tests/Access/Issue84DecidedInImplementationTests.cs`・`Issue84UsageMigrationTests.cs`・`tests/Zero.Api.Tests/TenantExport/Issue84UsageImportRulesTests.cs`（実装の試験） |
| 利用確認者 | `tests/Zero.Api.Tests/Orders/Issue84StoppedReviewerTests.cs`（停止・無効の医師が確認する検査結果） |
| 利用確認者ログイン | `tests/Zero.Api.Tests/Orders/Issue84ReviewerWhoCannotLogInTests.cs`（利用状態は有効でも、今ログインできない医師と確認者。#84 の実装E） |
| 利用一覧 | `tests/Zero.Api.Tests/Access/Issue84StaffListTests.cs`（職員の一覧の API） |
| 利用一覧順番 | `tests/Zero.Api.Tests/Access/Issue84DirectoryOrderTests.cs`（操作を乱数で並べて、一覧・件数・知らせと往復を見る） |
| 利用知らせ | `tests/Zero.Api.Tests/Access/Issue84NoticeTests.cs`（本人とほかの管理者への知らせ） |
| 利用知らせ戻し | `tests/Zero.Api.Tests/TenantExport/Issue84ReissuedAdminNoticeTests.cs`（取り込んだ管理者の再発行と知らせ） |
| 利用受付 | `tests/Zero.Api.Tests/Reception/Issue84StoppedPhysicianReceptionTests.cs`（担当医の候補と、残る表示名） |
| 利用継続管理 | `tests/Zero.Api.Tests/CareSupport/Issue84StoppedAssigneeTests.cs`（継続管理の担当） |
| 利用医師コード | `tests/Zero.Api.Tests/BillingLink/Issue84StoppedPhysicianLinkTests.cs`（レセコンの医師コードの対応） |
| 利用出入 | `tests/Zero.Api.Tests/TenantExport/Issue84UsageExportTests.cs`（書き出しと取り込み） |
| 利用認可 | `tests/Zero.Api.Tests/Authorization/AuthorizationImplementationTests.cs`（認可の実装の試験） |
| 利用申請 | `tests/Zero.Api.Tests/Access/Issue84ApprovalRequestTests.cs`（申請・承認・却下・取り下げ） |
| 利用兼務 | `tests/Zero.Api.Tests/Access/Issue84SelfApprovalTests.cs`（誰が承認できるか。兼務の設定） |
| 利用承認不可 | `tests/Zero.Api.Tests/Access/Issue84ApprovalInvalidationTests.cs`（承認できなくなる申請） |
| 利用申請同時 | `tests/Zero.Api.Tests/Access/Issue84ApprovalConcurrencyTests.cs`（同時の承認・却下） |
| 利用申請順番 | `tests/Zero.Api.Tests/Access/Issue84ApprovalOrderIndependenceTests.cs`（順番を乱数で変える） |
| 利用申請DB | `tests/Zero.Api.Tests/Access/Issue84ApprovalDatabaseTests.cs`（申請・決定の表の制約と権限） |
| 利用コマンド | `tests/Zero.Api.Tests/Access/Issue84AllowSelfApprovalCommandTests.cs`（運用者の `--allow-self-approval`） |
| 利用承認出入 | `tests/Zero.Api.Tests/TenantExport/Issue84ApprovalExportTests.cs`（申請・承認の書き出しと取り込み） |
| 利用承認規則 | `tests/Zero.Api.Tests/TenantExport/Issue84ApprovalImportRulesTests.cs`（同じ取り込みの規則。実装の試験） |
| 利用登録 | `tests/Zero.Api.Tests/Access/Issue84RegistrationTests.cs`（職員の登録の API） |
| 利用登録資格 | `tests/Zero.Api.Tests/Access/Issue84RegistrationCredentialTests.cs`（登録した人の資格情報と最初のログイン） |
| 利用登録DB | `tests/Zero.Api.Tests/Access/Issue84RegistrationDatabaseTests.cs`（登録の表の制約） |
| 利用本人確認 | `tests/Zero.Api.Tests/Access/Issue84SecondFactorVerificationTests.cs`（2つ目の要素の登録の本人確認と記録） |
| 利用登録出入 | `tests/Zero.Api.Tests/TenantExport/Issue84RegistrationExportTests.cs`（登録した職員の書き出しと取り込み） |
| 利用登録実装 | `tests/Zero.Api.Tests/Access/Issue84RegistrationDecidedInImplementationTests.cs`・`tests/Zero.Api.Tests/TenantExport/Issue84RegistrationImportRulesTests.cs`（実装の試験） |
| 運用無効戻し | `tests/Zero.Api.Tests/Access/Issue84DisableAndReactivateCommandTests.cs`（運用者の `--disable-user`・`--reactivate-user`。#84。下の「運用」で始まる行は同じ #84 の実装D） |
| 運用戻し記録 | `tests/Zero.Api.Tests/Records/Issue84ReactivatedPhysicianRecordTests.cs`（戻した医師が書きかけの記録を確定する） |
| 運用復旧 | `tests/Zero.Api.Tests/Access/Issue84RecoverAdminCommandTests.cs`（運用者の `--recover-admin`） |
| 運用解除 | `tests/Zero.Api.Tests/Access/Issue84UnlockUserCommandTests.cs`（運用者の `--unlock-user`） |
| 運用順番 | `tests/Zero.Api.Tests/Access/Issue84OperatorCommandOrderTests.cs`（運用者のコマンドを画面の操作の間に乱数で挟む） |
| 運用DB | `tests/Zero.Api.Tests/Access/Issue84OperatorActionDatabaseTests.cs`（運用者の理由の行と、鍵の記録の制約と権限） |
| 運用実装 | `tests/Zero.Api.Tests/Access/Issue84OperatorCommandImplementationTests.cs`（実装の試験） |
| 運用出入 | `tests/Zero.Api.Tests/TenantExport/Issue84OperatorCommandExportTests.cs`（コマンドを使った医療機関の書き出しと取り込み） |
| 安全認証 | `tests/Zero.Api.Tests/Access/Issue84AuthSettingTests.cs`（ロックの回数・時間、無操作の時間を変える API。#84。下の「安全」で始まる行は同じ #84 の実装F） |
| 安全承認 | `tests/Zero.Api.Tests/Access/Issue84PermissionSettingApprovalTests.cs`（権限の設定の申請と承認） |
| 安全承認DB | `tests/Zero.Api.Tests/Access/Issue84PermissionSettingDatabaseTests.cs`（権限の設定の履歴の制約と権限、移行） |
| 安全差 | `tests/Zero.Api.Tests/Access/Issue84SecurityReviewTests.cs`（安全設定の差の一覧と「確かめた」） |
| 安全照合 | `tests/Zero.Api.Tests/Access/Issue84SecurityReviewIntegrityTests.cs`（変更の記録がない差。操作を乱数で並べる試験を含む） |
| 安全実装 | `tests/Zero.Api.Tests/Access/Issue84SecuritySettingsImplementationTests.cs`（実装の試験） |
| 安全漏れ | `tests/Zero.Api.Tests/Access/Issue84SecurityReviewCoverageTests.cs`（差の一覧に出るはずの変更が漏れないこと。実装の試験） |
| 安全出入 | `tests/Zero.Api.Tests/TenantExport/Issue84SecuritySettingsExportTests.cs`（書き出しと取り込み） |
| 安全出入実装 | `tests/Zero.Api.Tests/TenantExport/Issue84SecuritySettingsExportImplementationTests.cs`（同じ。実装の試験） |
| 本日受付API | `tests/Zero.Api.Tests/Reception/Issue1302TodayEncountersAcceptanceTests.cs`（患者ごとの今日の受付を読む API。#1302。下の「本日受付」で始まる行は同じ #1302） |
| 本日受付受入 | `web/src/patients/todayEncounters.acceptance.test.tsx`（「本日」の札と受付の段の知らせ。受入テスト） |
| 本日受付開き | `web/src/patients/todayEncountersOpen.acceptance.test.tsx`（札から受付を開く操作。受入テスト） |
| 本日受付実装 | `web/src/patients/todayEncounters.impl.test.tsx`（実装の試験） |
| 前回API | `tests/Zero.Api.Tests/Records/Issue1364*Tests.cs`（前の受診の読みの口。#1364。`PV<番号>_` はこの中の試験） |
| 前回受入 | `web/src/records/previousVisits.acceptance.test.tsx`（参照の面の「本日と前回」「前回まで」。受入テスト。#1364） |
| 前回実装 | `web/src/records/previousVisits.test.tsx`（同じ。実装の試験） |
| 通し（前回） | `web/e2e/previous-visits.e2e.ts`（同じ。本物のブラウザ） |
| 通し（本日受付） | `web/e2e/patient-frame.e2e.ts` の PT-V で始まる試験（本物のブラウザ。応答は差し替え） |

## M3 の業務の段ごとの結び付き（#552）

各行に要求IDや設計メモを書いていないものがあるため、段ごとにここで結び付ける。試験の名前と確かめた範囲は、各行の「確かめている試験」「まだ確かめていないこと」が正本。この表も行があることも、危険が抑えられていることを示さない（上の「この一覧の使い方」）。#552 では試験を流し直していない。

段に行を足したら、この表の番号も直す。

段をまたぐ行は表に入れていない。段に関わる行を決めるときは、次も見る：検査・栄養指導の会計への送信（HZ-167〜171）、予診・検査の値の引用（HZ-177〜183）、確定の窓の重なり（HZ-186・191）、日付・時刻の取り違え（HZ-194）。

| 段 | 危険事象 | 要求 | 設計（`docs/specs/`、ADR） | 名前の挙がる自動の試験がない行 |
| --- | --- | --- | --- | --- |
| 資格確認（保険の記録） | HZ-013・014 | REQ-207、REQ-208 の5、REQ-501 の5 | `insurance.md`、`billing-link-m3.md` | なし |
| 資格確認（受付で保険を選び、確かめる） | HZ-143〜146 | REQ-103 の3、REQ-104、REQ-207 | `reception-insurance.md`、`insurance.md` | なし |
| 予診 | HZ-131〜135、188〜190、192、199 | REQ-106（134 は REQ-105 の2、133・199 は引用の REQ-303 の4・6 も） | `preinterview.md`、`visit-flow.md`、`record-quotations.md`、`record-history.md`、ADR-0043、ADR-0066 | なし |
| 検査の指示 | HZ-501〜509、537 | REQ-410（501 は REQ-601、502 は REQ-812 も） | `lab-orders-and-nutrition-requests.md`、`lab-orders-ui.md`、`missed-lab-follow-up.md`、ADR-0042 | なし |
| 検査結果の取り込み・照合 | HZ-520〜528、581、582 | REQ-601、REQ-602（527 は REQ-604 の3 も） | `lab-results-import.md`、ADR-0045 | HZ-526 |
| 検査結果の表示・医師の確認 | HZ-529、540〜548、555、556 | REQ-603、REQ-604 | `lab-results-review.md`、ADR-0050 | HZ-547・556 |
| 結果への対応 | HZ-570〜579 | REQ-605 の1〜4（579 は REQ-324 の3 も） | `lab-result-followups.md`、ADR-0057 | なし |
| 検査漏れの抽出 | HZ-223〜231 | REQ-812 | `missed-lab-follow-up.md`、ADR-0060 | なし |
| 栄養指導の依頼 | HZ-510〜514、516、533〜536 | REQ-412（512 は REQ-107、514 は REQ-702 の2 も） | `lab-orders-and-nutrition-requests.md`、`lab-orders-ui.md`、ADR-0042、ADR-0053 | なし |
| 栄養指導の記録 | HZ-515、517〜519、530〜532、701〜708 | REQ-306、REQ-412、REQ-320（ひな形は REQ-304） | `nutrition-records.md`、`record-templates.md`、ADR-0053 | HZ-704 |
| 処方箋 | HZ-560〜566 | REQ-511（560 は REQ-405、564 は REQ-207 も） | `prescription-slips.md`、ADR-0056 | なし |
| 次回の目安（入力と本体の一覧） | HZ-549〜554、580 | REQ-512、REQ-605 の5 | `next-visit-guide.md`、ADR-0051 | なし |
| 次回の目安（継続管理の抽出） | HZ-236〜251 | REQ-813 | `next-visit-follow-up.md`、ADR-0064 | なし |

### 別の患者の画面からの入力（[S-154] の型）を指示の種類ごとに当てる

開いたままの別の患者の画面から指示を入れる誤りを、書き込みの口がサーバーで断ることの代表の試験。画面の守り（切り替えで入力を持ち越さない・遅れた応答を捨てる）と、書けない範囲は各行にある。患者を選び違えたまま、その患者の画面で正しく操作した場合は、どれも断れない（HZ-001・108・205）。

| 指示・書き込みの種類 | 行 | 別の患者を指定すると断る試験（代表） |
| --- | --- | --- |
| 処方の入力・確定 | HZ-113 | `H2_create_save_finalize_or_discard_with_a_body_that_names_another_patient_or_encounter_is_409_prescription_context_mismatch_and_nothing_is_written` |
| 処方の訂正・取消 | HZ-136 | `C7_correcting_with_the_body_of_another_patient_or_encounter_is_409_context_mismatch_and_nothing_is_written_for_start_save_finalize_discard` |
| 病名の付ける・変える | HZ-125 | `DZ20_AC6_add_or_change_with_a_body_naming_another_patient_or_encounter_is_409_disease_context_mismatch_and_nothing_is_written` |
| 病名の取消 | HZ-125 | `DZ35_REQ406_6_a_body_patient_encounter_or_version_of_another_patient_is_409_disease_context_mismatch_writes_nothing_and_leaves_a_denial` |
| 検査の指示（入力・確定・破棄） | HZ-503 | `LO3_H2_a_body_that_names_another_patient_or_encounter_is_409_lab_order_context_mismatch_and_nothing_is_written` |
| 検査の指示の取消 | HZ-503 | 別の患者：`LO10_cancel_is_for_the_author_only_with_the_current_version_and_the_same_request_for_another_order_or_version_is_409_request_id_reused_and_cancels_nothing`／同じ患者の別の受付：`LO3_H2_cancel_with_another_encounter_of_the_same_patient_is_409_and_nothing_is_cancelled` |
| 栄養指導の依頼 | HZ-510 | `NR_H2_a_body_that_names_another_patient_or_encounter_is_409_context_mismatch_and_nothing_is_written` |
| 栄養指導の依頼の受け付け | HZ-510 | `NR4_accepting_with_another_patient_or_a_wrong_version_is_refused_and_nothing_is_written` |
| 次回の目安 | HZ-549 | `NV4_patient_check_recording_removing_or_reading_with_another_patients_id_is_409_context_mismatch_writes_nothing_and_leaves_a_denial` |
| 目安からの予約 | HZ-550 | `NV13_HZ204_booking_another_patient_from_a_guides_encounter_is_409_source_patient_mismatch_creates_nothing_and_leaves_a_denial` |
| 結果への対応の指示・連絡の記録 | HZ-570 | `LF10_every_write_with_another_patients_id_is_409_context_mismatch_writes_nothing_and_leaves_a_denied_record` |
| 受診時に説明 | HZ-578 | `LF3_explained_at_visit_is_rejected_for_contact_kinds_without_encounter_for_another_patients_cancelled_or_past_encounter_and_writes_neither_row` |
| 処方箋の印刷 | HZ-562 | `PS06_another_patient_with_the_same_kana_or_another_encounter_in_the_body_is_refused_with_a_denial_and_nothing_is_written` |
| 処方箋の交付・始末 | HZ-562 | `PS22_handover_and_settlement_with_another_patient_or_encounter_in_the_body_are_refused_with_a_denial` |
| 処方箋の「出さない」の記録 | HZ-562 | `PS46_another_patient_an_old_version_and_an_open_correction_are_refused` |
| 文書の書き込み | HZ-583 | `DOC31_HZ583_a_write_with_another_patient_or_another_encounter_is_a_409_changes_nothing_and_a_denial_is_recorded` |

予診（HZ-131）、保険（HZ-013・143）、検査結果の手の結び付け（HZ-521）、追記（HZ-147）、問診（HZ-601）、アレルギーなど（HZ-402）は指示ではないが同じ型で、試験は各行にある。指示の種類を足すチケットは、この表に行を足す。

## 出典

- [P-154] 日本医療機能評価機構 医療事故情報収集等事業「医療安全情報 No.154 電子カルテ使用時の患者間違い」（2019年9月）。電子カルテで患者Aの指示を出すつもりで、開いたままの患者Bの画面に入力した事例（処方・輸血・血液検査）。【要確認：検索で得た要約だけで確かめた。原文（med-safe.jp）は、このプロジェクトで取りに行ける宛先の一覧にないため読んでいない】
- 運用編14.3（混同の防止）は `non-functional.md` の NFR-027 を参照。

---

## 患者の識別（HZ-001〜099）

### HZ-001 検索の結果から、同姓同名・同じ読みの別の患者を選ぶ

- 起こりうること：医事職員・医師がカナや氏名で探し、同じ読み（例：カクウ タロウ）の別の患者の行を開く。
- 害：別人の記録を見て、受付・連絡・指示を別人に対して行う。
- 対策：REQ-203 の3（どの行にも患者ID・氏名・カナ・生年月日（年齢）・性別）、REQ-204 の2・NFR-027 の5（同じ読みの印を文字で）、UI-3-10。患者IDで1件だけ出ても自動で開かず、行を見てから開く（`patients-ui.md` 4.1節）。
- 確かめている試験：API受入 `REQ203_3_every_row_has_the_display_fields_and_results_are_capped_at_fifty_with_truncated_and_carry_no_address_or_phone`・`REQ204_2_search_marks_other_patients_with_the_same_kana_without_counting_itself`／画面「REQ-203-1・NFR-027-6：患者IDで1件だけ出ても自動では開かず…」／通し「REQ-203：患者IDで探すと自動では開かず、行の Enter で開く…」
- 確かめている試験（処方箋。#541。HZ-562）：処方箋一覧 `R8_two_patients_with_the_same_name_are_told_apart_by_number_and_birth_date_on_their_own_items`／処方箋交付 `PS22_handover_and_settlement_with_another_patient_or_encounter_in_the_body_are_refused_with_a_denial`／処方箋保険 `An_insurance_version_of_another_patient_is_refused_with_a_denial_only_when_printing`／処方箋出さない `PS46_another_patient_an_old_version_and_an_open_correction_are_refused`／処方箋患者一覧（#996）`PS49_no_prescription_of_another_patient_tenant_or_role_is_read`（同じ氏名・カナの2人で、それぞれ自分の処方だけが返る）
- 確かめている試験（検査漏れの作業。#562）：検査漏れ印 `LM10_every_write_to_a_missed_lab_task_with_another_patients_key_is_rejected_with_patient_mismatch_and_writes_nothing`（割当・連絡・閉じる・取り消すの4つに別の患者の鍵を送ると 409 `patient-mismatch` で、何も書かれず、拒否が監査に残る）／検査漏れ画面受入「HZ-001・UI-3-10：同じ読みの患者の印は、種類で絞っても、もう一方の作業へ替えても消えない」
- 確かめている試験（問診。#546）：問診面「REQ-102・REQ-204・HZ-001：対象の患者が分かる」（同じ画面の画像の真上に、氏名・カナ・患者ID・生年月日と年齢・性別）、通し（問診）「V-QI-01…」（氏名の長い患者で、項目ごとに見える）。
- 検査結果を結び付ける画面の検索（#713）：1人だけ見つかっても選ばず、行に患者ID・生年月日・年齢・性別・同じ読みの印を出す。確かめている試験：結付画面「REQ-602・HZ-521・HZ-001：患者を探す（結果の側から始め、自動で選ばない）」。
- 確かめている試験（台帳の登録。#557。開いている患者と違う患者を登録しない）：台帳登録 `EN3_lookup_of_patient_a_cannot_enroll_patient_b_and_the_refusal_is_recorded_on_the_lookup`・`EN4_correction_of_any_item_after_the_lookup_refuses_the_enrollment_without_showing_the_new_value`（氏名・カナ・生年月日・性別を1つずつ）・`EN6_a_used_lookup_with_different_content_is_409_and_another_patient_is_also_recorded_as_refused`・`EN23_the_refusal_is_recorded_even_when_the_connection_is_cut_while_refusing`・`ORDER_any_order_of_lookup_enroll_correct_end_and_resend_keeps_every_enrollment_tied_to_its_own_lookup`／台帳登録架空元 `EN4_enrollment_is_refused_and_recorded_when_the_patient_became_unusable_after_the_lookup`・`EN12_in_a_source_that_is_not_the_core_leading_zeros_belong_to_the_number_and_point_to_different_patients`／台帳登録DB `EN15_db_refuses_an_enrollment_pointing_to_a_lookup_of_another_patient_staff_or_tenant_and_a_second_use`・`EN15_db_refuses_to_change_or_clear_the_confirmed_lookup_of_an_enrollment`／台帳登録出入 `EN17_import_refuses_a_tampered_folder_as_a_whole_without_printing_values`／台帳登録画面受入「CE-2：…」の5件（前の患者の確かめ・台帳が、切り替えた後・ロックの後に届いても出さず、送らない）・「11.7 の2：確かめの応答の患者番号が開いている患者と違えば…」・「CE-3：窓に今の値と「変わった」を出し…」／台帳登録画面「CE-4・HZ-001：登録の応答が、別の患者を開いた後・札が外れた後（ロック）に届いても…」
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：PatientMatch `DOC03_HZ583_a_read_with_another_patient_or_encounter_is_a_409_at_every_read_and_a_denial_is_recorded`・`DOC31_HZ583_a_write_with_another_patient_or_another_encounter_is_a_409_changes_nothing_and_a_denial_is_recorded`・`DOC31_HZ583_creating_a_document_checks_the_patient_against_the_encounter_of_the_path`。
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導読み「NG-U9（NU1）…」（行の患者は、その行の記録の患者。同じ読みの印を出す）、指導記録「NG-U2（確定）・前書き2・HZ-001・HZ-532 …」（確定の窓に氏名・患者ID・生年月日）、指導の通し「HZ-010・HZ-007…」（確定の窓に、そのタブの患者の患者ID）、指導画面API `NG19_the_age_and_the_same_kana_mark_of_an_unread_row_are_those_of_its_own_patient`
- 確かめている試験（受診中断の抽出。#1177）：当日の予約 `SAFETY_an_appointment_today_of_a_namesake_or_of_the_same_number_in_another_clinic_does_not_hide_the_patient`（氏名・生年月日が同じ別の患者の今日の予約、別の医療機関の同じ患者番号の患者の今日の予約で、この患者が抽出から隠れない）
- 受付一覧の行の見分け（#1310）：生年月日と、年齢・性別を1つの列の2段にまとめた（「生年月日・性別」。1段目に生年月日、2段目に「満74歳・女」）。確かめている試験：`web/src/reception/billingAttention.acceptance.test.tsx` の「HZ-001・HZ-010：同じ読みの2人の行に、…」（同じ読みの2人と別の1人の3行で、氏名と取り違えの印・カナ・生年月日・年齢・性別が、どれもその行の患者の値）。幅と覆いの確かめは HZ-010。
- 作った対策（#820）：「患者を探す」「訂正の確かめ待ち」は、選んだ行の患者の識別（患者ID・氏名・カナ・生年月日と年齢・性別・印）を画面の下の帯に出し、開くボタンは帯の［患者を開く］だけにした。「同一人物の疑いの一覧」は1組を上下2段にし、患者IDのボタンと同じ行にその患者の識別だけを並べる。後から届いた前の検索の応答は捨てる。登録の途中（同じ人かを決める前）は、比べている患者の受付のボタンも、受付を頼む文も出さない。
- 確かめている試験（#820）：`web/src/patients/patientFrame.acceptance.test.tsx` の「#820 A 患者を探す：選んだ行の帯と、開く患者…」の「HZ-001：同じ読みの2人で2行目を選ぶと、…」「HZ-001：行ごとの［開く］を置かず、…」「【回帰】HZ-001：↓で2行目へ移って Enter、…」「UI-6-10・HZ-001：探す前・探している間・0件・失敗では帯を出さず、…」「UI-6-12・HZ-001：続けて探し、…」「HZ-001・UI-3-10（順番を変えても成り立つ。種 820・1288・77）：…」、「#820 G 訂正の確かめ待ち・H 同一人物の疑いの一覧：…」の3本、「UI-5-7・HZ-001：登録の途中で既存の患者と比べている間は、…」、`web/src/patients/patientFrame.impl.test.tsx` の「UI-5-7・HZ-001：登録の途中（同じ人かを決める前）は、読めなかった事実と「先に決める」だけを出し、…」、`web/e2e/patient-frame.e2e.ts` の「#820・V-01（帯1の利用者の氏名を除く）：…」（中身を最後まで送っても、帯2の患者の識別と操作の帯が見える）
- 対策（#1409・#1476。`patients-ui.md` 4.1）：患者を探すの結果が2件以上のときは、画面の側から行を選ばない。前の検索で選んだ患者も残さない。同じ読みの2人が出た一覧で Enter を続けても、職員が選んでいない患者は開かない。1件だけのときは、その行を選ぶ（開くのは次の Enter）。ただし、応答を待つ間に条件を打ち直していたら、前の条件の1件は選ばず、フォーカスも移さない（試験は HZ-015 の「確かめている試験（#1476）」）。レセコンの受付・予約一覧・訂正の確かめ待ちも同じ扱いにした（HZ-015）。
- 確かめている試験（#1409）：
  - `web/src/shell/unchosenRow.acceptance.test.tsx` の「#1409 受入条件3・HZ-001・HZ-015：患者を探す」（同じ読みの2件・4件・打ち切られた結果で、どの行も選ばれず、Enter を3回続けても開かない。条件を変えて探し直す8通りと、遅れて届いた応答の2通りで、前の選びが残らない。1件だけなら、その患者だけが開く。待つ間に移ったフォーカスを奪わない）。レセコンの受付は、同じファイルの「#1409 申し送り・HZ-001：レセコンの受付の読み直しが 403 のとき」（同じ日の読み直しが 403 なら、患者の行と帯が消え、患者の情報が残らない）と、HZ-015 に挙げた試験。
  - 通し試験 `web/e2e/unchosen-row.e2e.ts` の「#1409・HZ-001（患者を探す）：…」（本物のブラウザとサーバー。1366×768。同じ氏名・同じ読みの2人が出ても選ばれず、Enter を4回続けても開かない。↓↓ で2人目を選んで Enter を押すと、2人目が開く）。
  - 上の #820 の「HZ-001：同じ読みの2人で2行目を選ぶと、…」「HZ-001：行ごとの［開く］を置かず、…」は、探しただけでは誰も選ばれず、開くボタンがないことも確かめる。「HZ-001・UI-3-10（順番を変えても成り立つ。…）：…」は、探し直した後が、1件ならその患者だけ、2件以上なら誰も選ばれていないことも確かめる。
- 対策（#822・#787。`billing-link-m3-ui.md` 3節）：レセコンの受付の一覧と、選んだ行の帯で、「同じ読みの患者あり」「同一人物の疑い」を、受付一覧と同じ取り違えの印（`RowIdentityMarks`）で出す。帯には、レセコンの受付の時刻・患者番号・カナ・生年月日・診療科と、ZERO の患者ID・氏名を出す。読み直し・日付の変更で別の行を選ばない対策は HZ-108。
- 確かめている試験（#822）：会計器受入「HZ-001・#787_同じ読みの患者・同一人物の疑いの印を、…」（印のある行とその帯に2つの印が出て、印のない行とその帯には出ない）・「選んだ行の帯に、見分けるのに要る項目…」（同じ読みの2人目を選ぶと、帯が2人目のものになる）・「【回帰】行を選ぶ・上下に動く・読み直す…をどの順で行っても、…（乱数の種 %i）」（種3つ。帯と、［照らし合わせる］で開く患者が、選んだ行の患者だけ）／通し（会計器実装）「#822 HZ-001・HZ-108：レセコンの受付の一覧は、長い氏名・カナ、…」（1366 と 1920 の幅で、文字が隣の列に重ならず、横に送れない）／通し（会計器）「#822 V-01（レセコンの受付・照らし合わせる。…）…」（一覧を最後まで送っても、選んだ行の患者番号・患者ID・氏名と操作が見える）
- 作った対策（本日の受付。#1302、`patient-today-encounters.md` 9.6）：同じ読みの患者がいて、取消でない本日の受付があるとき、「本日」の札に、受付の時刻・診療科・担当医が来院した方の話と合うかを確かめる文と、合わないときの次の操作（受付一覧で確かめる）を出す。
- 確かめている試験（#1302）：本日受付受入「TE-27：…」（文が出るのは取消でない受付があるときだけ。0件・取消だけ・読み込み中・読めなかったとき、同じ読みの患者がいないときは出ない）、通し（本日受付）「#1302・PT-V3・HZ-001・HZ-108：…」（1366×660 で送らずに見える）。
- 左の列の「開いている患者」の組（#1365。`experience-design.md` 3.3.1）：業務の組と別の区画で送り、業務の画面にいるときも、組の見出し（氏名・患者ID）が列を送らずに見えるようにした。別の患者を開くと、患者の組は一番上から始まる。確かめている試験：`web/e2e/nav-columns.e2e.ts` の「V-59（患者の組だけ…）・V-01…・UI-3-7：…」の5件（医師・看護師・処方箋を許した設定の看護師・医事職員・管理栄養士。1366×768 で、患者の画面と業務の一番下の項目を開いたとき）、「V-59・UI-4-4：最も長い値を同時に当てた医師…」（帯2が3段の患者の 1366×768。660 で患者の組の一番下を開くと、帯2に氏名・患者IDが見える）、「UI-3-7・HZ-001（左の列の患者の組だけ）：…」（1366×660 で、同じ氏名・同じ読みの2人目を開くと、見出しと項目が2人目のものになり、1人目の遅れて届いた応答は出ない）／`web/src/shell/navScroll.impl.test.tsx` の「別の患者を開くと、患者の組は一番上から始まる。…」（一番上へ戻す処理を外しても上の通し試験は落ちない。その条件ではブラウザが自分で一番上に戻すためで、この処理を確かめるのはこちらの試験）。
- まだ確かめていないこと：
  - 患者を探すの結果が1件だけのとき、Enter を続けて押すと、行を読まずにその患者が開く（HZ-015 の「まだ確かめていないこと」）。
  - 本日の受付の文（#1302）の後半「合わなければ、受付一覧で確かめてください。」が出ることは、試験で照らしていない（TE-27 と PT-V3 が見るのは前半だけ）。
  - 左の列（#1365）：帯2が3段の患者で、1366×660 の患者の組を下へ送ると、組の見出し（氏名・患者ID）は上へ外れうる（`experience-design.md` 3.3.1 の「残る限界」。手元の実測で、外れること自体を確かめる試験はない）。患者は帯2で見分ける。
  - 同じ読みの判定は「読みの鍵」の完全一致だけで、小さい字・濁点の違い（ッ／ツ、ヴ／ブ）や聞き違いは印にならない（#222 の1。範囲は architect が決める）。
  - 白黒での見分け、実機の画面での読みやすさ（`patients-ui.md` 12節の画面の確認。`ux-designer` に回っている）。
  - 受付の窓口で別の患者を選んで受付を作ると、その誤りが診療録と会計連携に伝わる。その経路は HZ-108 に書いた。
  - 栄養指導の一覧（#752）：管理栄養士が、同姓同名・同じ読みの別の患者の行を開いて依頼を引き受け、別の患者の目的・注意点で指導する。設計で決めた対策（`lab-orders-and-nutrition-requests.md` 14.3・14.4）は、行と選んだ行の帯に患者ID・氏名・カナ・生年月日（年齢）・性別を出すこと、「同じ読みの患者あり」「同一人物の疑い」の印、引き受けを一覧の行からさせず患者を開いた画面だけに置くこと。確かめている試験（略号は「栄養指導の依頼と管理栄養士の一覧の画面（#752）」の節）：一覧画面「同じ読みの2人（P1 と P1′）の行を、患者ID・氏名・カナ・生年月日（満年齢）・性別・印で見分けられ…」・「一覧には、引き受ける操作・取消を確かめる操作を、どの行を選んでも置かない…」、依頼画面「V-21(a)」〜「V-21(g)」、依頼の通し「V-18（予約の行は置かない）・V-22・HZ-001：…」、`Issue752WorklistIdentityTests.cs`（一覧の見分けの項目と印が、開いた患者の値と同じ）。残る危険：印を見ずに開き、帯2も見ない。漢字が同じで読みの違う患者には印が出ない（カナ・生年月日・患者IDの列で見分ける。14.10 の1）。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：医事職員が、同じ読みの P1' の文書を P1 に刷って渡す。対策（`documents.md` 6節の冒頭・6.8・6.9・7.1）：一覧の応答の先頭に患者を、文書ごとに受付を返し、印刷・交付は開いている患者と文書の患者を照らす。紙のすべてのページに氏名・生年月日を刷る。確かめている試験（印刷・交付。#550 の C。`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：PrintRoleAudit `DOC31_HZ583_a_print_or_a_handover_with_another_patient_or_another_encounter_is_a_409_writes_nothing_and_a_denial_is_recorded`・`DOC31_HZ583_a_version_of_another_document_of_the_same_patient_or_of_another_patient_is_not_printed_copied_or_handed_over`／Handover `DOC20_HZ006_the_encounter_of_the_handover_must_be_a_live_encounter_of_this_patient_today`／Print `DOC18_REQ332_every_page_of_a_three_page_document_has_the_name_birth_date_version_print_time_and_page_number_and_no_line_is_lost`／Case `DOC24_DOC25_CASE01_v2_the_second_plan_is_written_from_the_patients_own_records_finalized_printed_and_handed_over_and_the_other_patients_plan_never_mixes_in`（別の患者 P1' の値・目標が P1 の紙に出ず、P1' の印刷・交付の行が変わらない）。読みの照らしは、上の PatientMatch の試験。窓口で紙を別の人に手渡すこと自体は、ソフトでは止められない（HZ-590）。
- 記録の版の印刷（#550 の D・E1）：紙の足の患者番号を画面と同じ7桁にそろえ、窓と紙の患者を照らせるようにする。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：RecordPrintRule `DOC28_HZ001_the_patient_number_on_the_paper_has_seven_digits_as_on_the_screens`／RecordPrintRoleAudit `DOC31_HZ583_HZ001_a_print_with_another_patient_or_another_encounter_is_a_409_makes_no_print_and_a_denial_with_the_purpose_is_recorded`／RecordPrintNotice `DOC37_HZ001_the_notice_of_one_patient_never_lists_a_version_of_the_other_patient`。画面は HZ-006・007。

### HZ-002 患者IDの入力誤りで、別の患者を開く・指す

- 起こりうること：医事職員が患者IDを1桁違い・隣の2桁の入れ替えで入れ、別の患者を開く。同一人物の疑いの印の相手を、誤ったIDで指す。印の相手の患者IDを入れて［表示する］を押し、応答を待つ間に別の番号へ打ち直すと、欄は新しい番号のまま前の番号の患者が相手に出て、その患者に印が付く（#1484）。
- 害：別人の記録を開いて操作する。別人どうしに印が付き、相手のアレルギーの印（REQ-205 の7）が別人に出る。
- 対策：患者番号に検査用の数字（Damm 方式）を持たせ、1桁違いと隣の入れ替えを弾く（NFR-027 の6、UI-3-11、ADR-0022、`patients.md` 3.1節）。DB でも検査用の数字を確かめる。7桁にそろえて見せる。印の相手は、相手の識別情報を並べた表を出すまで付けられない（`patients-ui.md` 4.8節）。相手の患者IDの欄を変えたら（打つ・候補のボタン）、並べた表を消し、後から届いた前の番号の答えも捨てる。並べた表の相手は、いつも欄の番号で探した患者になる（#1484）。
- 確かめている試験：単体 `PatientNumber_every_single_digit_error_and_adjacent_transposition_is_rejected_for_bodies_1_to_100000`・`PatientNumber_damm_check_digit_matches_the_known_value_572_to_4`／API受入 `REQ203_1_patient_number_with_a_wrong_check_digit_gives_400`／DB `REQ201_1_the_database_rejects_a_second_patient_with_the_same_number_and_a_number_failing_the_check_digit`／API受入 `REQ209_1_a_link_needs_a_reason_and_cannot_point_at_the_same_patient`／画面「REQ-203-1：検査用の数字が合わない患者IDは…」「REQ-209-1：相手を表示するまで［印を付ける］を押せず…」／書式「REQ-203-1：患者IDを7桁にそろえて見せ…」
- 確かめている試験（印の窓の打ち直し。#1484）：`web/src/patients/retypedLink.acceptance.test.tsx`（`qa` の受入テスト）「打ち直し方：「…」。その後に前の番号（1234）の応答が届いても、［印を付ける］から要求が出ない」（6通り）・「1234 と 5679 を続けて表示し、…」・「打ち直した後に、前の番号の「見つかりません」が届いても…」・「打つ・表示する・応答が届く、をどの順で行っても…」（種 1484・1476・20261230）など／同じフォルダの `retypedLink.impl.test.tsx`「#1484・HZ-002：前の番号の答えを、打ち直した番号の答えとして出さない」／通し `web/e2e/stale-lookup.e2e.ts`「#1484・HZ-002・REQ-209-1：…」（本物のサーバーの応答を遅らせ、印が付いた患者を API で照らす）
- 確かめている試験（台帳の登録。#557）：台帳登録 `EN3_lookup_of_patient_a_cannot_enroll_patient_b_and_the_refusal_is_recorded_on_the_lookup`・`EN4_a_shown_value_that_differs_from_the_source_refuses_the_enrollment`。画面では患者番号を打たせず、開いている患者の番号を使う（HZ-214）
- まだ確かめていないこと：
  - 2桁以上の誤りは、別の実在の番号に当たりうる（検査用の数字の限界）。そのときの守りは、行の識別情報を見て開くこと（HZ-001 と同じ）だけ。
  - 口頭で聞いた番号の聞き違いは、検査用の数字では弾けない。
  - 残る危険：打ち直していなくても、番号そのものを誤って入れれば、その番号の患者が相手に出る。並べた表を読まずに［印を付ける］を押すことは止められない。付けた印は、理由を書いて外せる（履歴に残る）。

### HZ-003 同じ人を二重に登録する

- 起こりうること：医事職員が既に登録されている人をもう一度登録する。原因は、重複の知らせを読み飛ばす、［登録する］の二度押し、応答が届かず押し直す、2人の職員が同時に同じ人を登録する、など。
- 害：記録・アレルギー・検査結果が2つの患者IDに分かれる（HZ-004 へ続く）。
- 対策：REQ-202（カナと生年月日が同じ患者がいれば、登録の前に候補を出し、職員が明示したときだけ別人として登録。見せた候補をすべて送る）。サーバーは連番のロックの下で重複を確かめ、同じ `requestId` の送り直しを1人にまとめる（`patients.md` 5.1節）。画面は、候補の段で Enter では登録せず、結果が分からないときは入力を変えさせずに同じ内容で送り直す（`patients-ui.md` 4.3節・6節）。統合は作らない（OQ-06）。
- 確かめている試験：API受入 `REQ202_1_same_kana_and_birth_date_gives_409_with_candidates_and_registers_nothing`・`REQ202_3_half_width_kana_and_different_spacing_still_match_as_candidates`・`REQ202_4_two_staff_registering_the_same_person_at_once_register_only_one_and_the_other_gets_the_candidate`・`REQ202_2_same_request_id_sent_twice_at_once_gives_the_same_patient_and_never_500_or_a_duplicate_candidate`・`REQ202_2_resending_the_same_registration_returns_200_with_the_same_patient_and_no_basic_information`・`REQ202_2_same_request_id_with_different_content_gives_409_request_id_reused_and_no_new_patient`・`REQ202_2_register_as_distinct_with_only_some_of_the_candidates_gives_409`／単体 `REQ202_3_half_width_kana_and_spaces_give_the_same_reading_key`／画面「REQ-202-1・4：候補があれば『まだ登録していません』の段を出し、Enter では別人として登録しない…」「REQ-202（臨床安全の必須2）：結果が分からないときは…同じ requestId・同じ内容で送り直す」「REQ-202（臨床安全の必須2の b）：409 request-id-reused では…」／通し「REQ-201・202・208・209：…」「12節の6'・6・8：応答が届かなくても同じ内容で送り直して1人・1版だけ。二度押しでも1人だけ…」「12節の5・9'：別のタブで同じ人が先に登録されたら『増えた』を出す…」
- 登録を送って画面を離れた後（#1539、`patients-ui.md` 4.4節の3）：
  - 対策：送信中の確かめに「登録されていません」と書かず、移っても登録は取り消されないことを書く。離れた後は、結果が届くまで「待っています」、届いたら結果を、どの画面でも本体の上に出し、職員が閉じるまで残す。登録されていないと分かる失敗（409・400・403）も知らせ、できたか分からないときと、分からない後の送り直しが 400・403 で断られたときは「できたかどうか分かっていません」とし、探してから入れ直すよう頼む。結果を待っている・分からないままロックしたときは、同じ利用者が解いた後に、もう登録されていることがあると知らせる。
  - 確かめている試験（通しのほかは、偽のサーバーの画面の試験）：`web/src/patients/lateResponse.impl.test.tsx` の「#1539 画面の設計 (1)（HZ-003）…」「#1539 画面の設計 (2)・(3)（HZ-003・HZ-007）…」（結果の表の行ごと）「#1539 画面の設計 (3)（UI-4-7・UI-7-6）…」「#1539 画面の設計 (3)（HZ-003・UI-6-12）：前の登録の知らせがあるままロックする」／`web/src/patients/lateResponse.acceptance.test.tsx` の「途中で止まった（…）」と「［登録されたか確かめる］の送り直しの途中で移り、…」／通し `web/e2e/late-registration.e2e.ts` の「#1539 画面の設計 (3)：過去の記録で前の登録の知らせが1件・2件・3件並んでも…」（過去の記録だけ、1366×660 だけ、応答は「重複の候補」に差し替え。#1415 で知らせを送る区画の外に置いた形で、一覧を下まで送っても知らせの文が全部見え、Shift+Tab で戻った先も隠れない）。
- まだ確かめていないこと：
  - 候補の条件は、読みの鍵と生年月日の完全一致だけ（REQ-202 の【推測】）。生年月日の1日違い、小さい字・濁点の違い、聞き違いは候補に出ない（#222 の1、`patients.md` 10節）。
  - 登録と、別の患者の識別情報の訂正が同時に起きると、重複の確かめをすり抜けうる（`patients.md` 10節。試験なし。起きても2人が同じ読みで残り、同じ読みの印が出る）。
  - 2xx なのに本文を読めない応答で「登録できませんでした」と誤って出る（#224 の臨床安全のレビューの推奨8。直す時期：関連する次の変更）。押し直してもサーバーが止めるので二重にはならないが、誤った文が出る。
  - 患者の登録の応答を見ないまま、別のタブで別の利用者がログインして画面が終わると（#1287）、登録が前の利用者の名前で済んでいることがあり、入力と `requestId` も消えるので、同じ `requestId` での送り直しはできない（ログアウトの場合と同じ形。HZ-112）。手がかりは、ログイン画面の知らせの3段落目「直前の操作（登録・確定・印刷など）は、やり直す前に済んだか確かめてください。」と、もう一度登録したときに出る重複の候補（REQ-202）。知らせに患者の氏名は出ず、ログインすると消える。知らせの文が出ることは `web/src/auth/sessionUserMatch.acceptance.test.tsx` の SU-12 が確かめているが、登録の応答を待つ間に画面が終わる場面の試験はない。
  - 分からないまま送り直して 400 で断られ、入力に戻った登録の画面では、登録済みのことがあるのに、画面の文と離れる前の確かめは「登録できませんでした」「登録されていません」と読める（#1539 で気づいた。離れた後の知らせだけは「分かっていません」にした）。同じ `requestId` を使い続けるので、押し直しても二重にはならない。離れて入れ直すと、重複の候補が頼りになる。
  - ロックを解いた後の知らせが出ない場面が2つ残る（PR #1555 のレビューで再現。直していない）。(1) 登録できた直後に「開く理由」の窓が出ている間にロックしたとき（登録済み）。(2) 前の登録の結果を待っている間に、別のタブなどでロックされ、登録がそのロックのために 403 で断られたとき（登録されていない）。どちらも、入れ直したときの重複の候補（REQ-202）か、受付で患者が見つからないことが頼りになる。
  - 応答の喪失は、通しで「応答だけを落とす」形でだけ確かめた。本物の回線の切れ方（要求が途中で切れる）では確かめていない。
  - 姓・名の分け目（#330、ADR-0029）は姓を先に固定するので、名・姓の順で登録した英字の氏名（例：架空の `Taro　Kakuu`・`タロウ　カクウ`）に分け目を入れると、1つの文字列の氏名とカナが `Kakuu　Taro`・`カクウ　タロウ` に変わり、語の並びと読みの鍵も変わる（`patient-name-parts.md` 4節）。その後に同じ人が窓口で前と同じ名・姓の順で名乗って登録されると、読みの鍵が一致せず重複の候補に出ない。分け目の有無そのものでは候補は変わらない（T-1 の受入条件）が、この「順の入れ替えを伴う訂正」は別。対策：識別情報の訂正として理由が要り、確かめ待ちの一覧に載る（REQ-208 の2・5）。登録の画面で英字の氏名を姓・名のどちらの順で入れるかを決めるのは T-2（ux-designer）。確かめている試験：未作成（T-1・#274 の実装で結び付ける）。読みの鍵を語の順に依らない形にするかは #222 の1（候補の条件の範囲）と一緒に決める。

### HZ-004 二重登録の後、記録が2つの患者IDに分かれ、片方だけを見て判断する

- 起こりうること：既に二重に登録された患者で、医師が古いIDを開いて処方する。アレルギーは新しいIDにだけ記録されている。
- 害：片方のIDにだけあるアレルギーを見ずに、アレルギーのある薬を処方する（REQ-209 の根拠。PR #44 の臨床安全のレビュー）。
- 対策：REQ-209（同一人物の疑いの印を相互に付け、帯2に「同一人物の疑い：相手の患者ID」を出し、そこから相手を開ける。記録は動かさない）、REQ-205 の7（相手のアレルギー「あり」の印）、REQ-209 の5（受付でどちらのIDかを職員が選ぶ）。帯2には相手の氏名を出さない（2人分の氏名が並んで読み違えるため。`patients-ui.md` 3節）。
- 確かめている試験：API記録 `REQ209_2_a_link_is_visible_from_both_patients_with_the_other_patients_id_and_number`・`REQ209_3_a_link_changes_neither_patient_nor_their_versions`・`REQ209_6_removing_a_link_needs_a_reason_and_keeps_who_when_and_why_in_the_history_and_allows_linking_again`／帯2「REQ-209-2：相手の患者IDを『同一人物の疑い：患者ID』で出し、相手の氏名は出さない」／通し「REQ-201・202・208・209：…」（帯2に相手の患者ID、帯2から相手を開ける）
- 対策と確かめている試験（前の受診。#1364）：前の受診がないとき・最後まで出したときの文は、範囲を「この患者ID では」に限り、「初診」「受診なし」と書かない（もう一方の患者ID の受診がありうるため）。前回受入「4：前の受診がなければ、範囲を患者ID に限った文だけを出す…」（PV-3 の組）・「新しい順に並び、開いているのは1件だけ。…最後まで出したら範囲を限った文が出る。…」。飛ばした受診・確定のない受診の数は、この患者ID の受付だけから数える：前回API `PV27_*`。残る危険：相手の患者ID に受診があるかは、ここでは知らせない（帯2の印だけ）。
- 対策と試験（継続管理の台帳。#557）：同一人物の疑いの印がある患者を台帳に登録する窓に、もう一方の患者IDでの受診・予約は数えないことを出す。誤りの向きは両方ある：来ている患者を拾う（要らない連絡）ことと、予定の超過の条件だけを使う設定で、予約がもう一方の患者IDにだけあると、来なくても拾われないこと。登録は止めない（`care-enrollment.md` 11.4）。台帳登録画面「11.4：同一人物の疑いの印があれば、もう一方の患者IDと、数えないことを知らせる（チェックは求めない）」。残る危険：印が付いていない二重登録では知らせが出ない。
- 作った対策（本日の受付。#1302、`patient-today-encounters.md` 8節の残る危険2・9.6）：有効な同一人物の疑いの印がある患者では、「本日」の札に、この患者IDの受付だけを出していることと、相手の受付は相手の患者を開いて確かめることを、受付が0件・読み込み中・読めなかったときも出す。
- 確かめている試験（#1302）：本日受付受入「TE-26：有効な同一人物の疑いの印がある患者では、…」（5つの状態。開いている患者の患者IDで出て、相手の患者番号を札に出さず、相手の受付を読まない）・「TE-26：印のない患者と、外した印だけの患者では出ない」、通し（本日受付）「#1302・PT-V3・…」。
- 残る危険（#1302）：相手の患者IDに今日の受付があるかは出さない（別の患者の情報を混ぜないため）。職員が相手を開いて確かめなければ、2つの患者IDのそれぞれに今日の受付ができる。
- まだ確かめていないこと：
  - 印は職員が気づいたときだけ付く。気づく前は何も出ない（対策の限界。統合を作らない間の残りの危険。OQ-06）。
  - 相手のアレルギーの印（REQ-205 の7、REQ-209 の4）は、アレルギーの記録（#89）がまだないので作っていない。#89 で、相手の状態が読めないときに印を出さないのではなく「読み込めなかった」と出すこと、相手が複数いるときは相手ごとに出すことを REQ-205 の7に足した。アレルギーの記録そのものの危険は HZ-401〜408。
  - 受付でどちらのIDかを選ぶ（REQ-209 の5）は、M3 の受付で作る。
  - 印を付ける・外すで結果が分からないときに、同じ要求を送り直すボタンがない（#224 の推奨3。サーバーは重複を防いでいる）。

### HZ-005 重複の候補を開いて確かめるときに、別人を同じ人と判断する

- 起こりうること：医事職員が登録の途中で候補（同じカナ・生年月日の既存の患者）を開き、住所・電話番号の違いを見落として「同じ人だった」とし、来院した人を既存の別人として扱う。または、同じ人かどうかを決める前に、開いた候補の患者へ、来院した人から聞いた内容を記録する（#1499）。決める前にロックの解除・移れなかった移動・別の画面への移動・読み込み中の操作が挟まり、候補の患者が段なしで（ふだんどおり記録できる形で）開く場合を含む（#1510）。または、別の患者（同一人物の疑いの相手など、似た氏名の人）を読み込んでいる間に「同じ人だった」と決め、書き始めた後に、遅れて届いたその別の患者へ画面が替わる（PR #1537 のレビューで見つかった。HZ-007 と同じ形）。
- 害：別人の記録に受付・記録が付き、連絡先を別人のものに書き換える。来院した人のアレルギー・既往歴・他院の処方薬・保険・予約が別人の記録に入り、本人の記録には残らない。
- 対策：開いて確かめる段で、入力した内容と開いた患者を並べ、違う項目を文字で示す。決めるまで連絡先の変更・訂正を押せない。「同じ人だった」の後も、入力した連絡先を変更の欄に自動で入れず、本人の確認を促す（`patients-ui.md` 4.3節・4.4節）。
- 確かめている試験：画面「REQ-202（臨床安全の必須1）：候補を開いて確かめる段で違う項目を文字で示し、決めるまで連絡先を変えさせない…」／通し「REQ-201・202・208・209：…」（違う項目に「違う」、変更のボタンが押せない、別の人だった→別人として登録）
- 対策（#1499。照らし合わせの段では、開いた候補の患者の札を読むだけにする。`patients-ui.md` 4.3節）：
  - アレルギー、既往歴・他院の処方薬、保険・資格確認、予約の4つの札は、書き込みの操作を出さない。予約は、行を選んでも操作と操作の注を出さない。書く権限のある職員には、札の先頭に「今はここで記録・変更できません。先に、同じ人かどうかを決めてください。」を出し、権限のない札には出さない。記録の内容と履歴は読める（別人かを見分ける材料を減らさない）。
  - 継続管理の札は、［確かめて台帳に登録する］［主担当を変える］［登録を終える］を押せなくし、ボタンごとに理由を添える。台帳と主担当の履歴は読める（`care-enrollment.md` 11.3）。
  - ［同じ人だった］の後と、段を終えて患者を開き直した後は、今までどおり記録できる。［別の人だった］は1回で候補に戻る。
  - 守りは画面だけで、サーバーは照らし合わせの段を知らない。
- 確かめている試験（#1499）：`web/src/patients/compareReadOnly.acceptance.test.tsx`（偽のサーバー）の次のもの。
  - 4つの札：「%s：アレルギー・既往歴・他院の処方薬・保険・予約の書き込みの操作が1つも出ず、…」（候補2人。検索から開いた同じ患者には操作が出る対照つき）・「予約の行を1件ずつ選んでも（クリック・Enter・ダブルクリック）、…」・「履歴は段の間も読める（アレルギー・既往歴・保険）。…」・「途中で止まった（読み込み中・読めなかった・読み直した）：どの間も理由の文が出て、…」・「#1499 受入条件1（権限がない。設計の2節）：…」のまとまり。
  - 継続管理の札：「#1499 受入条件1（継続管理の札。HZ-005・患者の識別）：…」のまとまり（3つのボタンが押せず、理由が付き、押しても窓が開かない。台帳を見るだけの職員には操作も理由も出ない。［同じ人だった］の後は、主担当の変更と登録の終了が開いている患者の登録へ送られる）。
  - 段を終えた後：「#1499 受入条件3（状態の移り変わり）：…」のまとまり（［同じ人だった］・遅れて届いた読み・［別の人だった］・左の列で移る）。
  - 順番：「種 %i：登録・候補を開く・別の人・同じ人・捨てて移る・探して開く・記録するをどの順でしても、…」（種 1499・5・20261230。実際に記録する操作はアレルギーだけ）。
  - 本物のブラウザでは、通し「REQ-201・202・208・209：…」が、保険と予約の札の理由の文と、［主保険を記録する］［予約を作る］が出ないこと、別人として登録した後の患者には出ることを確かめる。
- 対策（#1510。同じ人かを決めないまま、候補の患者を段なしで開かない。`patients-ui.md` 4.3節）：
  - 段と登録の入力は、開いている患者と1つにして持つ。段が消えるのは、［同じ人だった］を選んだとき・候補を閉じたとき・別の患者を開けたときだけ。別の患者を開けなかった・ログアウトできなかったときは、段も入力も残る。
  - 別の患者を読み込んでいる間に［同じ人だった］と決めたら、読み込み中の別の患者と、その開く理由の求めをやめる。後から届いても、決めた患者から替わらず、理由の窓も出ない。
  - ［入力を捨てて移る］で別の画面へ移ると、候補の患者も読み込み中の候補も閉じる。移る先が開いている患者の画面（過去の記録、結果への対応など）のときは、患者を探す画面を出して、閉じたことを知らせる。読み込み中に［入力に戻る］・［別人として登録する］を押した後に届いた候補も開かない。
  - ロックの後は、候補の患者も登録の入力も持ち越さない。同じ利用者が解いたときは、登録の入力が消えたことを知らせる（登録できたか分からないときは、患者を探して確かめるよう頼む）。
  - 段の間は、読めなかった予約の札で患者の開き直しを頼まず、保険の知らせで食い違いの確かめを頼まない。［同じ人だった］の直後の1秒は、「本日」の札のボタンへの続けての押しを受けない。
- 確かめている試験（#1510。どれも偽のサーバーの画面の試験）：
  - `web/src/patients/compareKept.acceptance.test.tsx`
    - ロックと解除：「#1510 受入条件1・2・5（HZ-005・患者の識別）：…」のまとまり（ロックの起こし方3つ、候補の読み込み中、候補の一覧、解除の後の読み直しの失敗4つ、別の利用者が解いた、決めた後は今までどおり開く対照）。
    - 移れなかった移動：「#1510 受入条件3・コメントの1（HZ-005・患者の識別）：…」のまとまり（同一人物の疑いの相手を開けない5とおり、相手の読み込み中、ログアウトできなかった）。
    - 移った後：「#1510 コメントの2（HZ-005・患者の識別）：…」の2つのまとまり（患者の組の外の移り先5つ、医師の［過去の記録］と医事職員の［結果への対応］）。
    - 読み込み中の操作：「#1510 コメントの3（HZ-005・HZ-007・患者の識別）：…」のまとまり。
    - 予約の札の文と2度押し：「#1510 受入条件4（途中で止まった）：…」、「#1510 への申し送り（…）：［同じ人だった］の続けての押し」。
    - 順番：「#1510 受入条件2・3（患者の識別。順番を変えても成り立つ）」の「種 %i：…」（種 1510・5・20261231。記録する操作はアレルギーだけ）。
  - `web/src/patients/compareKept.impl.test.tsx`：「#1510（HZ-005）：候補を閉じる・残す」、「PR #1537 の必須（HZ-005・HZ-007・患者の識別）：別の患者を読み込んでいる間に［同じ人だった］と決める」（相手の応答が 200・403・500、理由を選んだ後の読み込み、決めた患者の読み直しと理由の求めは捨てないこと、描き直しの前の押し）、「PR #1537 の推奨 R1：候補を閉じた知らせ」、「#1510（HZ-005）：段の間の読み直し（同一人物の疑いの印を外した後）」、「#1510 受入条件5：ロックで登録の入力が消えたことの知らせ」、「PR #1509 の画面の確認 R2：段の間の保険の知らせ」。
- 前の人の登録の応答と、照らし合わせの段（#1539）：次の人を候補と照らし合わせている間に、前の人の登録の応答が届いても、段も次の人の登録の入力も替えず、前の登録の知らせだけを出す（HZ-007 の #1539）。確かめている試験：`web/src/patients/lateResponse.acceptance.test.tsx` の「移った先：…」の、照らし合わせの段の行。候補の読み込み中に行き先を押したら、押した時点で読み込みをやめる：`web/src/patients/compareKept.impl.test.tsx` の「候補の読み込み中に行き先を押したら…」。
- まだ確かめていないこと：
  - 本人への確かめ方（生年月日や住所を本人に言ってもらう）は業務の側のことで、ソフトでは確かめていない。
  - 別のタブで同じ患者を開くと、照らし合わせの間でも記録できる（残る危険。守りが画面の段だけにあるため）。
  - 段を知っているのは基本情報の画面だけで、過去の記録などの患者の画面は段を見ない（残る危険。守りは、移るときの確かめを通れば候補を閉じることにある。確かめを通らずに画面を替える道を足すと、決めていない候補に書ける）。移った先の試験があるのは［過去の記録］と［結果への対応］で、検査結果・文書・処方箋・栄養指導などの画面へ移る場面は試験していない。
  - #1510 の場面には、本物のサーバーとブラウザの通し試験がない。開発担当がブラウザで操作して見たのは、段でのロックと解除、段から［過去の記録］への移動、［同じ人だった］の2度押しだけ（PR #1537 の本文）。
  - 続けての押しを受けないのは1秒まで（UI-5-6）。それより遅い2回目は、同じ場所に来たボタンに当たる。試験が押すのは［この予約で受け付ける］だけ。守りは「本日」の札だけで、違う項目も本日の予約もない候補では、2回目がアレルギーの札の［＋薬のアレルギーを記録する］に当たり、空の入力欄が開く（PR #1537 の画面の確認 E1。空のままでは記録できない）。
  - ロックで入力が消えた知らせは、閉じる前にもう一度ロックするか、ロックの間にページを読み直す（F5）と、解除の後に出ない（PR #1537 の画面の確認・動作確認が、ブラウザで見た。試験はない）。登録できたか分からなかった職員は、知らせを読めないまま入れ直すことがある（重複の候補には出るが、「別の人」として登録すれば二重になる。HZ-003）。
  - 通し試験は、アレルギー・既往歴・他院の処方薬の札と継続管理の札を見ていない（画面の試験だけ）。
  - 同一人物の疑いの印を付ける・外すと、基本情報の訂正の「食い違いを確かめたと記録する」は、段の間も止めない（来院した人から聞いた内容を書く操作ではないため。【推測】）。

### HZ-006 患者を切り替えたとき、前の患者の表示や入力が残る、または切り替わったことに気づかない

- 起こりうること：医事職員・医師が別の患者を開いた後も、画面の一部に前の患者の内容が残る。または、切り替わったことに気づかず、前の患者のつもりで入力する（[P-154] の事例の型）。
- 害：別の患者に記録・変更が入る。
- 対策：REQ-204 の1・3（帯2に識別情報を常に出す、保存していない入力を新しい患者に引き継がない、切り替える前に知らせる）、UI-3-1・3-3・3-6〜3-8。患者を開く口と閉じる口を1つずつにし、画面Cを患者ごとに作り直し、読み込みの間は前の患者の内容を出さない（`patients-ui.md` 2.2節）。登録の画面では前の患者を閉じ、帯2に「新しい患者を登録しています」と出す（同3節）。ロックで業務画面ごと消し、ロックを解いて開き直すのは同じ利用者のときだけ。
- 確かめている試験：帯2「新しい患者の登録中は、前の患者を出さずに『新しい患者を登録しています』と出す」／画面「REQ-202（臨床安全の必須1）：…別の人なら B2 に戻る」（閉じる口で知らせも消える）「入力のある登録の画面を離れるときは確かめ、既定は『この画面に残る』」「住所の変更の保存の応答が、別の患者を開いた後に届いても…」（離れる前の確かめを含む）／土台「設定した時間、操作がないと、業務画面の内容が消え、ロック画面が出る」「ロック画面で『別の利用者でログインする』を選ぶと、前の利用者の業務画面を出さずにログイン画面になる（NFR-012 の3）」
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV2_*`・`PV15_*`・`PV_in_any_order_of_operations_on_two_same_kana_patients_…`（種 1364・20261229）／前回受入「受入条件4・PV-6・HZ-006・HZ-007：応答に別の患者・別の受付のものが1つでもあれば、何も出さない」・「受入条件4・PV-5・HZ-006：遅れて届いた応答は…」・「6.6 の1：待つ間は…前の患者の内容を残さない…」／通し（前回）「PV-5（最初の読みだけ…）・HZ-006…」
- 過去の記録の一覧（#424、`web/src/records/history.test.tsx`）：`REQ-302-1`（患者IDを要求に入れ、行に患者ID・記録ID・版IDを持たせる）。応答の患者・行の患者が開いている患者と違えば何も出さない（`HZ-006：応答の患者ID・行の患者IDが…`）。通し（`web/e2e/record-history.e2e.ts`）：2つのタブで P1・P1' の過去の記録を開き、それぞれに自分の患者の記録だけが出る。
- 過去の記録の画面の載せ替え（#1415。PR #1576）：
  - 起こりうること：一覧を下へ送ると、見出し（氏名・患者ID）と今の条件の行が画面の外に出て、誰の、どの条件の記録を読んでいるかを本体の中で確かめられない（帯2は前から残る）。
  - 対策：見出し・今の条件の行・知らせを送る区画の外に置き、絞り込みの欄と一覧だけを送る。
  - 確かめている試験（送っても見えること）：通し `web/e2e/history-frame.e2e.ts`「#1415 受入条件1・11・V-01（…）：…」（医師だけ。1366×660・1366×768・1920×1080。一覧を最後まで送っても、帯2の患者を見分ける項目、見出しの氏名・患者ID、今の条件の行が全部見え、本体は送られない）。
  - 確かめている試験（見出しと一覧の患者の食い違い。偽の API）：`web/src/records/historyFrame.acceptance.test.tsx`「#1415 受入条件1・HZ-006・HZ-007・HZ-010（…）：操作の順番を入れ替えても、…」（種 1415・14153・14154。同じ読みの P1・P2 の開き替え、絞り込みの変更、基本情報へ移って戻る操作に、失敗する読みと遅れて届く読みを混ぜる。見出し・帯2の患者ID・今の条件の行と、一覧の記録の患者・条件が同じで、もう一方の患者の患者IDが本体に出ない）。
- 検査結果の画面（#534、`lab-results-review.md` 13.8 の LS-2・LS-6。PR #874）：診察画面の参照の面の「検査結果」（LX）と検査結果の画面（LR）の読み（7.1・7.2）に「開いた回」の印を持たせ、患者を切り替えた後・タブを開き直した後に届いた前の患者の応答を捨てる。確かめている試験：`web/src/labResults/labResults.patientMatch.test.tsx` の「LS-2：患者を切り替えた後に届いた前の患者の応答を捨てる（HZ-006）」（LX・LR のそれぞれで）`LS2_P1 の 7.1 の応答を遅らせ、P1′ に切り替えて P1′ の結果が出た後に返しても、P1 の値が出ない`・`LS2_P1 の報告の 7.2 の応答を遅らせ、P1′ に切り替えた後に返しても、P1 の報告の値が出ず、P1′ の画面から P1 の報告を確認できない`。ロック・セッションの失効（401・403）で LX の読みと確かめの窓が患者の情報を残さないことは、`web/src/labResults/labResults.review.test.tsx` の「確認で 403 を受けたら枠にセッションを問い直させ…」「読み（7.1）で 401・403 を受けたら枠に渡す…」（PR #874 の画面の確認の必須1）。
- 検査結果（LR）と結果への対応（LF2）の載せ替え（#1415 の PR A）：
  - 対策：見出しの行（画面の名前・患者ID・氏名）を、読み込み中・失敗・空を含むどの状態でも出す。本体（`<main>`）は送らず、中の区画を別々に送るので、下まで送っても帯2と見出しの行が残る。
  - 確かめている試験（見出しの患者と中身。`web/src/shell/labFrame.acceptance.test.tsx`。偽の API。同じ氏名・同じ読みの2人）：「#1415 受入条件1・HZ-006・HZ-010・HZ-570（…）：操作の順番を入れ替えても…」（種 1415・14151・14152・1570・15701・15702。患者の開き替え・画面の行き来・読み直し・指示の選び直しに、失敗と遅れて届く応答を混ぜる。見出しの患者が帯2と同じで、もう一方の患者の患者ID・メモ・電話番号・検査の値が本体に出ない）、「#1415 受入条件7・3（A）…」の11の状態（LF2）、「#1415 受入条件8・3（A）…」（LR の読み込み中・空・失敗・読めたとき）。
  - 確かめている試験（送っても見えること。本物のブラウザ）：`web/e2e/lab-frame.e2e.ts` の2件（1366×660・1366×768・1920×1080。LF2 の看護師は 1366×660 だけ。表・報告・左右の欄を最後まで送っても、帯2の項目と見出しの行が全部見える）、`web/e2e/lab-frame-panes.e2e.ts`「#1415・V-14（検査結果の画面だけ。…）…」（管理栄養士。結果のある患者とない患者を開き替え、開いた直後に、帯2と見出しがその患者のもの）。
- 未確認の結果の一覧（LP）・知らせ・過去の記録・左の列から LR を開く入口（#534、`lab-results-review.md` 13.8 の LS-4。PR #916）：［結果を開く］は、行の患者 ID で患者を開く共通の口（帯2の切り替え・UI-3-6・UI-3-8 の確かめ）を通り、開けたときだけ LR に移る。LR に渡す報告 ID は、その報告を開いた患者が開いている患者と同じときだけ当て、LR は開いている患者の ID（と、患者を開いたときに選んだ開く理由）で 7.1・7.2 を読む。確かめている試験：`web/src/shell/Workspace.labResults.test.tsx` の「医師の左の列に件数を出し、LP の P1′ の行から開くと、P1′ を開いて LR がその報告（P1′ の値）を開く」（患者を開いていない状態から LP の P1′ の行を開き、LR の見出しが P1′、開いた報告が行の報告（いちばん新しい報告でない）で値が P1′ のもの、P1 の値が出ない、7.1・7.2 を P1′ の ID と行の報告で読み P1 の 7.1 を読まない、を確かめる。帯2そのものは `expect` で見ていない）・「開く理由を求める設定：LP の行から理由を選んで開くと、LR は 7.1・7.2 にその理由を付けて読み、値を出す…」（PR #916 のコードレビューの必須 M1）。LP の［結果を開く］・Enter が行の患者 ID と報告 ID を渡すことは、`web/src/labResults/labPending.test.tsx` の「LS-7・HZ-010：同じ読みの P1・P1′ の行に…」。
- 対応待ちの一覧から患者を開く（#950、`lab-result-followups.md` 13.3 の6）：`web/src/labFollowUps/lf1List.acceptance.test.tsx` の「HZ-570・HZ-006 選んだ行の帯と、患者を開く（13.3 の6）」の各試験（「P1 を開いたまま一覧に戻って P1′ の行を開くと、P1 の指示を残さず P1′ の指示に替わる」を含む）。
- 問診（#546）で確かめている試験：問診遅れ「V-QI-05・HZ-006・HZ-007…」「主な防御（患者の取り違え）…」「17.7・HZ-006…」の各試験（応答を捨てない形、応答の患者を照らさない形に壊すと落ちる）、問診切替「REQ-204 の3・UI-3-8・HZ-006（17.1）…」、問診栄養「HZ-006：管理栄養士の「問診」は、栄養指導の一覧で選んだ行の患者を開いた回にだけ結び付く」・「HZ-006：P1 の行を開けなかったときの受付を、次に開いた患者に結び付けない」。
- 問診の保存の結果の知らせと、ロックの後の知らせ（#546、`questionnaire-intake.md` 17.16 の Q3・17.17。PR #1284）：
  - 対策：書き写しの保存の結果が分からないことは覚えておくが、別の患者・同じ患者の別の受付には持ち込まない。保存していない書き写しがロックで消えた知らせは、「あったか」の真偽だけを覚え、患者の情報と入力の中身を書かない。同じ医療機関の同じ利用者が解いたときだけ出し、問診を開いた・別の患者を開いた・患者を閉じた・もう一度ロックしたら消す。
  - 確かめている試験（保存の結果の知らせだけ）：問診保存結果受入「REQ-204・HZ-006（保存の結果の知らせだけ）：…」の2件（別の患者、同じ患者の別の受付。前の知らせと入力が出ず、次の 403 に「前の保存」を書かず、送る患者・受付が今のもので、`requestId` が前と違う）。
  - 確かめている試験（ロックの後の知らせだけ）：問診ロック受入「REQ-102・HZ-006（ロックの後の知らせだけ）：…」の4件（問診を開き直す、別の患者を開く、患者を閉じる、もう一度ロックして解く。どれも知らせが消える）。別の利用者・別の医療機関に出さないことは、同「REQ-204：前の人の書きかけのことを…」の5件と、問診保存結果実装「別のタブで別の利用者がログインしてロックし、その人が解いた：出さない」。
  - 残る危険：ロックの後の知らせは、どの患者の問診かを書かない。問診を開き直す前に別の患者を開くと知らせが消えるので、保存済みの「なし」を「あり」に直していた途中なら、「なし」のまま残ったことに気づかないことがある。セッションの失効・ログアウトで消えたときは、知らせを出さない（前の人の作業を別の人に知らせないため）。
- 予診の管理栄養士の入口（#531。上の問診の入口と同じ仕組み）：対策と試験は HZ-131 の「管理栄養士の入口」。患者の切り替えで確かめている試験は、予診栄養実装「V-PI-15（HZ-006・HZ-131）：…」、予診栄養受入「V-PI-15（HZ-006）：一覧の行を通らずに開いた患者に、前に選んだ行の受付を結び付けない」の2件（P1 の行を開けなかった（500）後に患者を探して P1・P3 を開く、画面P から「同一人物の疑い」の相手を直に開く）・「V-PI-15（HZ-006・HZ-131）：開き方の順番を変えても…」（種 531・1270）、通し `web/e2e/preinterview-dietitian.e2e.ts`「V-PI-17（HZ-006・HZ-131）：…」。
- 処方箋の画面（#996、`prescription-slips.md` 17.3・17.8・17.9a・17.18）：応答の患者・受付（控えは紙と処方も）を、開いている患者・頼んだものと照らし、違えば出さない。印刷用の要素 `#slip-print` は `#root` の外にあって画面を作り直しても消えないので、ロック・ログアウト・失効・患者の切り替え・画面を離れたときに空にする。確かめている試験：処方箋画面「HZ-006：%sの ID が開いている患者・受付と違えば、中身を出さず…」（8.1 と受付1件の、患者・受付の4通り）・「HZ-006：P1 の PS の読み込みが、P1' の PS を開いた後に届いても、P1 の処方を出さない」・「HZ-006・HZ-562：P1 の控えは、%s、同じ読みの P1' の画面に出ない」・「HZ-006・HZ-562：患者を切り替えていなくても、控えの応答の%sの ID だけが頼んだものと違えば出さない…」・「HZ-006：「この患者の処方箋」は、%s応答を出さない」・「HZ-006・HZ-561（8.3 の一覧。同じ読みの2人）：対応待ちの一覧は…」・「PS-V15：患者の情報が印刷用の要素に残らない」の (a)〜(f)（自動ロック、ログアウト、別の患者を開く、手でのロック、読みの 401、同じ患者の別の画面へ移る）／処方箋画面実装「別の患者の受付が返ってきたら、処方箋の中身も出さない（HZ-006）」／通し（処方箋）「PS-42・HZ-006・HZ-562：2つのタブで同じ読みの P1・P1' の処方箋の画面を開き…」／通し（処方箋残り）「HZ-562・HZ-006：処方箋の画面の2つの読み…理由の窓は1つで、選ぶと両方が出る」（403 は差し替え。同じ患者の2つの読みだけ）。別の患者を開く理由の窓と重なる場合（#1207。対策と試験の中身は HZ-562）：理由の窓受入「REQ-204 #1207 開く理由の窓を、後から届いた別の患者の求めで替えない…」・「REQ-204 #1207 待っている求めと、切り替えの知らせ…」・「REQ-204 #1207 主な防御（患者の取り違え）…」／理由の窓実装「REQ-204 #1207 P2 の最初の読みが失敗する…」・「REQ-204 #1207 P1 を閉じる・P1 の画面を離れる操作と重なる…」。
- 処方を作る・写す操作の結果が分からないまま、別の患者へ移る（#1507。略号は HZ-104 の #1507 の行）：
  - 起こりうること：P1 の処方を写した結果が分からないまま、同じ読みの P1' を開く。P1' の処方の面に P1 の知らせや下書きが残るか、P1 の確かめ直しが P1' で続き、P1 の処方を P1' のものと取り違える。
  - 対策：分からない間（応答を待つ間を含む）に画面を離れるときは、窓で知らせる。移ると処方の面を受付ごとに作り直し、知らせ・止め・`requestId` を P1' に持ち越さない。作成の要求には、開いている患者の ID を入れる。
  - 確かめている試験：作成受入「HZ-006・HZ-007・PU-3 #1507 結果が分からない作成を、別の患者に当てない」の組の「P1 の作成の結果が分からないまま P1' を開くと、P1' の写す操作は止まっていない。…」（窓に答えて移る。P1' に知らせが出ない。P1 を開き直すと、できていた下書きが1件だけ出る）／作成実装「UI-3-8・HZ-006 #1507 離れる前に知らせる」の組。応答を待つ間に移る場合は HZ-007 に書く。
  - まだ確かめていないこと：画面の試験（偽の API）だけで、本物のサーバーとブラウザでは、窓も患者の切り替えも確かめていない。移った後に残る危険は、HZ-104 の「残る危険（#1507）」の (1)。
  - 作れたと分かった後の一覧の読み直しに、別の患者の一覧が返ったとき（#821。略号は HZ-104 の #821 の行）：読めなかったときと同じに扱い、返った処方を出さず、「この受付の処方を読み込めませんでした。…」を出す。確かめている試験：処方面受入「一覧の読み直しが別の患者の一覧：…」（別の患者の薬の名前が画面に出ない。2件目を作れない）。
- 継続管理の作業の詳細と閉じる窓（次回の目安。#561）。確かめている試験：目安詳細画面「待つ間に一覧へ戻って同じ読みの別の患者の作業を開いたら、前の患者の目安を出さない（HZ-006・HZ-007）」・「読み直した応答が別の患者のものなら、目安も患者も出さず、操作も押せない」／目安閉じる画面「患者が違うと断られた（patient-mismatch）：窓を閉じて入力を捨て、目安の文も残さない（HZ-006）」・「窓を開いたまま読み直した応答が、別の患者のものだった：…（HZ-006・HZ-007）」
- 継続管理の画面の載せ替え（#825、`care-followup.md` 12.4〜12.7。PR #1349）：
  - 対策：作業の患者・見出し・知らせをスクロールする区画の外に置き、操作は本体の下の帯に留める。窓（K3・K5）にも作業の患者を出す。書き込みには、画面に出ている患者の鍵を送る。
  - 確かめている試験（患者が見え続けること）：通し（継続器）「#825・HZ-006：K2 で開いた直後も最後まで送っても…」（1366×768 と 1366×660、看護師と医事職員、担当あり・なし。1920×1080 は撮影で見ただけで、試験はない）・「#825・UI-6-9：K2 の下の方で誤記の印を付けても、もう一方の作業に替えても…」・「#825：K4 で記録に失敗しても（応答なし・422）…」・「#825・HZ-006：K3 で候補が20人いても…」・「#825・HZ-006：K5 でメモが2000字の試みでも…」（後の4件は 1366×660、看護師）。
  - 確かめている試験（送る患者と、食い違いの後）：継続器受入「K3［%s］：作業の患者と押せない理由を出し…画面の患者の鍵と版で送る」・「K5：作業の患者・試みのメモの全部の行・押せない理由を出し…」・「K5：409 patient-mismatch では窓を閉じて入れた理由を捨て、送り直さない」・「「%s」「%s」を、日本時間の 2026-12-01 09:55 として、画面の患者の鍵と一緒に送る」（K4）、継続器実装「HZ-006：409 patient-mismatch で書式が閉じたら、フォーカスは食い違いの知らせに移る」。
- 検査結果の取り込みと照合の画面（#713、`lab-results-import.md` 13.2 の1・10）：報告を結び付ける画面（LM2）・報告の画面（LM3）に入るとき、開いていた患者を閉じて帯2を「患者を開いていません」にする。保存していない入力（保険の入力の途中を含む）があれば、閉じる前に確かめる。確かめている試験：結付画面「P1 を開いたまま一覧を見ている間は閉じず、結び付けの画面に入ると「患者を開いていません」になる」／報告画面「入ると開いている患者を閉じ、帯2に患者を残さない…」／照合実装「…保険の入力の途中は、一覧までは黙って移れるが、入るときに確かめ、残るを選べば患者も入力も残る」（LM2・LM3）。閉じる処理・確かめる処理を1つずつ外すと落ちた。
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導記録「NG-U1（保存。通るとき）・HZ-110・HZ-007 …」・「NG-U1（保存。応答が遅いとき）・HZ-110・HZ-007 …」（次の患者の画面に前の患者の文が出ない）・「患者を切り替えながら、書き始める・書く・保存・確定・取消を乱数の順で…」（種1126）、指導読み「NG-U1（版の読み）…」・「NG-U1（［読んだ］）…」、指導診察「NG-U1（［読んだ］）…」
- 本日の受付（#1302、`patient-today-encounters.md` 7.1）：患者を切り替えると、「本日」の札・受付の段・開く理由の窓を、前の患者から持ち越さない。確かめている試験：本日受付受入「TE-12（%s）：患者A の応答を遅らせ、…」・「TE-23（%s）：理由の窓を待つ間に別の患者を開けば、…」・「TE-23（%s）：理由を選んだ後の読み直しを待つ間に別の患者を開けば、…」（どれも札と、2つの開き方の段）、本日受付実装「基本情報を離れた後に届いた応答では、…」・「結果が分からない間に「開く理由が要る」と届いたまま、…」（後の2件は、患者を探す画面へ移った後に、理由の窓が出ないこと。前の1件は、401 で枠を動かさないことも）。
- まだ確かめていないこと：
  - 処方箋の画面（#996）：ロック・ログアウト・失効で印刷用の要素が空になることは、画面の試験（jsdom）だけで、本物のブラウザでは確かめていない。
  - 過去の記録の画面（#1415）：送っても見出しと今の条件の行が見えることは、医師の画面だけで確かめた。操作の順番を入れ替える試験は偽の API の画面の試験だけで、本物のサーバーとブラウザでは確かめていない。
  - 検査結果の画面（#534）：LS-6（開き直したときに患者を開き直してから読む）には名前で結び付いた試験がない。設計メモ 13.8 の通し試験（2つのタブで P1・P1' を開き、P1 を開いた直後に P1' の遅れた 7.1 の応答が来ても出ない）は、PR #874・#916 では流しておらず、#534 の残り。
  - 検査結果と結果への対応の載せ替え（#1415 の PR A）：乱数の順の試験で遅らせるのは、7.1 の表・指示の並び・指示の詳細の読みだけ。患者の基本情報と報告（7.2）の読みは遅らせず、記録の操作も混ぜていない（7.2 の遅れは上の LS-2 の試験）。遅れて届く応答は、本物のサーバーとブラウザでは確かめていない。通し試験の Chromium はスクロールバーを描かないので、その幅での見え方も確かめていない。
  - LP から開く（LS-4）の画面の試験は、患者を開いていない状態から始めるものだけ。P1 を開いた状態から LP の P1′ の行を開いて、帯2が P1′ に替わり「患者を切り替えました」が出て、P1 の LR に P1′ の報告が出ないこと、報告を開いた患者と開いている患者が違うときに報告 ID を当てない枝、開く理由の窓で［やめる］を選んだときに LR に移らないことは、試験で確かめていない（PR #916 の臨床安全の推奨 R3。13.8 の通し試験と一緒に足す）。PR #916 の画面の確認・動作確認で、患者を開いたまま LP の別の患者の行から開き、帯2と LR がその患者に替わることを手で見た。LP で選んだ報告がもうその患者のものでないときは HZ-555、選んだ行の帯の患者が読み直しで替わるときは HZ-556。
  - REQ-204 と NFR-027 の受入条件の全体（帯2の作り直し、架空の患者を2人以上開き替えて表示が切り替わる画面の試験、条件ごとの試験）は #88 で、まだない。
  - 画面の側の患者ID・版の行のID・印のIDが素の `string` で、引数の取り違えを型で止められない（#224 の推奨5、#88 の受入条件。サーバーが 404 で止める）。
  - 問診（#546）の残り：P1 の画面Q を開いたまま P2 の画面Q へ直接替わる経路は今はなく（必ず一覧か別の画面を通り、画面が外れる）、開いた回の印だけを外す変異では試験は落ちない。関わる危険事象：HZ-601。保存の結果の知らせとロックの後の知らせ（PR #1284）は、偽の API に当てる画面の試験だけで、本物のサーバーとブラウザの通し試験はない（ロックの後の知らせが出て、問診を開き直すと消えることは、実装の担当が手元のブラウザで見た）。
  - 患者に結び付く画面の中にも対象の患者の氏名とIDを出す（UI-3-7）：処方の面（#421）では、同じタブで P1 の処方の面（下書き・写す元の候補・アレルギー「あり」）から P1' に切り替えて、P1' の画面に P1 の処方・候補・アレルギーが出ないことを、通し（処方）「HZ-006・HZ-007・UI-3-7：同じタブで P1 の処方の面…」で確かめた。写す元の候補の見出しに開いている患者を書くことは、処方画面 `PU4_写す元の候補の見出しに開いている患者を書き…` で確かめた。記録の画面での同じ確かめはまだない。
- O欄への引用（#535、`record-quotations.md` 6.0〜6.2・14.4）：引用の向きの取り違え（別の患者の予診・検査結果の値を、開いている患者の記録に引用する）は HZ-178 に書く。画面は、候補の応答の患者を開いている患者と照らし、患者を切り替えた後に届いた候補・保存の応答を捨て、「保存していない引用」を切り替えた先へ送らない。確かめている試験：`tests/Zero.Api.Tests/Records/Issue535*` の QT-03・QT-04、通し `web/e2e/record-quotations.e2e.ts` の「QS-1・QS-3・HZ-006」「QS-2・QS-5・HZ-006」「QU-3・HZ-006」「QS-2・HZ-006（引用の保存の応答が遅れる場合）」、画面 `web/src/records/quotationsExam.test.tsx` の「QS-1：候補の応答の患者が開いている患者と違えば…」「QS-2：画面が消えた後（患者の切り替えの後）に届いた断りでは、送り直さない」。
- 文書の画面（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：患者を切り替えた後に、前の患者の書きかけの文書・差し込みの候補・刷る紙の中身が残る。対策：刷る紙の中身は刷る間だけ画面に置き、応答の患者・文書が開いているものと違えば置かない（`documents.md` 6.8）。サーバーは患者と受付を照らし、違えば 409 で何も書かない（6節の冒頭。DOC-31）。印刷用の中身は、ロック・ログアウト・失効・患者の切り替え・画面を離れたときに捨てる（20.8）。前の受付の文書を書くときは「本日の受付ではありません」と出す（20.4）。サーバーの照らしの試験は HZ-008、交付の受付が今日のこの患者の生きた受付であることは Handover `DOC20_HZ006_the_encounter_of_the_handover_must_be_a_live_encounter_of_this_patient_today`（#550 の C）。画面の DOC-V13・DOC-V14 の試験は、下の「文書の一覧・窓口・訂正・取消の画面」の行。
- 記録の版の印刷（#550 の E1。`documents.md` 20.11・20.13・25節）：印刷の要素 `#record-print` には、応答の紙を刷る間だけ置き、`afterprint`・ロック・ログアウト・失効・患者の切り替え・画面を離れたときに捨てる。応答に患者の ID がないので、窓と患者を開いた回に加えて、紙の全ページの患者番号と版を窓のものと照らし、違えば刷らない。確かめている試験：`web/src/records/recordPrintLate.acceptance.test.tsx`「#550 E1 20.11 印刷用の中身を捨てる…」の4件（自動ロック・手でのロック・ログアウト・失効）／`web/src/records/recordPrint.test.tsx`「documents.md 20.13・HZ-006：応答の紙が、窓で確かめた患者・版のものでなければ刷らない」（別の患者の紙・別の版の紙・形の違う紙）／`web/src/records/recordPrint.acceptance.test.tsx`「印刷の画面を開いた時点で…」「印刷の画面を閉じた（刷った・やめた）ら、紙の中身を捨て…」。残る危険：同じ患者の別の記録の、同じ番号の版の紙を、サーバーが誤って返した場合は見分けられない（サーバーの照らしは HZ-583）。ロック・失効の自動の試験は画面の試験（jsdom）だけ（本物のブラウザでは、PR #1282 の動作確認で、自動ロックと Cookie の消えた後に紙の要素が空になることを手で見た）。残る危険：ブラウザの印刷の画面を開いたまま席を離れると、その間は画面の処理が止まり、自動ロックが効かない見込みがある（未確認。処方箋の印刷も同じ。PR #1282 のセキュリティ R2。アプリからは印刷の画面を閉じられないので、端末の画面ロックで補う。本番前）。窓が読む版も、患者・記録・版が窓のものと違えば中身を出さない：`web/src/records/recordPrint.test.tsx`「%s が返ったら、中身も目的も出さず…」（別の患者・別の記録・別の版）。遅れた印刷の結果の知らせを閉じずに継続管理の作業を開くと、上に留めた知らせが「この作業の患者」の氏名と患者IDを隠し、誰の作業か見えないまま連絡しうる（PR #1282 の臨床安全・動作確認の R1）。対策：知らせを、送る中身の上に重ねて留めない。過去の記録の画面では、送る区画の外（見出しの行の上）に置いて、送った所からも見えるようにする（#1415）。確かめている試験：`web/e2e/missed-lab.e2e.ts`「V-16・HZ-006（遅れて届いた印刷の結果の知らせが出たまま）…」（最後まで送っても作業の患者が見える）。ロックで消えた問診の入力の知らせ（#546）と重なっても両方が出る：`web/src/records/recordPrint.test.tsx`「HZ-006：ロックで消えた問診の入力の知らせ（#546）と、…」。残る危険：本体ごと送る画面で下へ送っている間に届いた知らせは、上へ戻るまで見えない（閉じるまで残る）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策（`documents.md` 20.4・20.13）：開いた回・患者・受付・文書が頼んだときと違う応答は、読みも書き込みも当てない。画面が消えた後は、読み直し・保存・確定を送らない。離れるときは先に保存し、保存できなければ移らない。確かめている試験：Late「…前の患者の応答（%s）が、同じ読みの別の患者を開いた後に届く」・「…画面が消えた後（ロック・ログアウト・失効）は、続きの要求を1つも送らない」の各組、Exam「作成の応答を待つ間に、同じ読みの別の患者を開いた…」・「HZ-006・HZ-007 遅れて届いた件数・一覧を、別の患者に当てない」の組、Write「HZ-006・HZ-101 前の受付の文書を書いている」・「HZ-006・HZ-110 離れる・破棄する」の組・乱数の順の試験（種 20261227・550）、サーバー `DOC36_HZ006_the_drafts_of_an_earlier_encounter_stay_apart_from_todays_and_the_patient_with_the_same_reading_is_not_counted`、通し（文書）1本目（同じ読みの別の患者の体重が候補に出ない、開いた後に前の患者の文・下書きの数が残らない）。
- 起こりうること・対策（同。別のタブでのロック。UI-6-6。PR #1318 のセキュリティ S1）：同じ端末の別のタブで画面をロックした後も、文書を書く画面と「文書」の面が、断られた（403）ことを枠に伝えず、患者の氏名・文書の中身が画面に残り続ける。対策：文書のどの読み・書き込みの 403 でも（開く理由の求めを除く）、枠にセッションを問い直させ、ロックされていればロック画面に替える。画面が消えた後に届いた 403 では問い直さない。確かめている試験：`web/src/documents/documentsReviewFix.test.tsx`「UI-6-6 文書の画面が 403 を受けたら…」の組（14の口・場面ごと。開く理由の求め、理由を選んだ後の 403、画面が消えた後を含む）、通し（文書）3本目（2つのタブ。保存でロック画面に移り、患者の氏名・患者番号・書いた文が消える）。残る危険：ロックした後、このタブで何も送らない間は、患者の情報が残る（ほかの画面と同じ）。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Handout「HZ-006・HZ-590 印刷の応答が、窓で確かめた文書の紙でない…」の組（別の患者・別の文書・古い版の紙を刷らない）／CounterFix「HZ-006・HZ-590 印刷の応答が、窓で確かめた紙と違う…」の組（知らせの全文、押せるのは［閉じる］だけ、2枚目だけ違う場合）／CounterLate「HZ-006・HZ-007 DOC-V13(a)…」「HZ-006 DOC-V13(c)…」「…主な防御を、順番を変えても成り立つかで確かめる…」の各組／List「HZ-006 DOC-V8 一覧の組…」／通し `web/e2e/documents-counter.e2e.ts`「DOC-V6・V13(a)…」（印刷の応答を待つ間に別の患者を開くと、紙が出ない）。
- 起こりうること・対策（交付の確かめ直しを待つ間に、別の患者・別の文書へ移る。#550 の E2b。PR #1374 のセキュリティ M1）：交付の送り直しに「記録済み」（200）と返り、今も渡してよいかを読み直している間に、別の患者・別の文書を開く。前の「渡してください」が、今開いている文書のことだと読まれる。対策（`documents.md` 20.9・20.13）：移った時点で確かめを打ち切り、遅れて届いた結果は当てない。前の文書の紙を確かめるまで渡さないことを枠の知らせに書き、別の患者なら氏名と文書の名前を出さない。確かめている試験：VerifyFix「HZ-006・HZ-007・HZ-592 交付の確かめ直しの後、読み直しを待つ間…」の組（別の文書・別の患者・会計連携・ロック、読めた・失敗した）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：CopyLate「HZ-006・HZ-007 DOC-V13（写しの窓の分）遅れて届いた印刷の応答」「HZ-006・HZ-007 DOC-V13（写しの窓の分）窓を開くための読み」の各組（別の患者・別の文書・ロックの後・閉じた後・開き直した後に届いた応答で、窓も紙も出さない）・「HZ-006 DOC-V14…刷った紙の中身を残さない」の組（ロック・ログアウト・別の患者・別の画面）・「HZ-006・UI-6-6 写しの印刷が 403 を受けた」・「HZ-006・HZ-007・HZ-589 主な防御を、順番を変えても…」（種 5503・55031・550313）／Copy「HZ-006・HZ-590 写しの応答が、窓で確かめた版の写しの紙でない…」の組（別の患者・別の文書・前の版・2ページ目だけ違う紙・「写し」の印のない紙などを、最初の応答でも送り直しの 200 でも刷らない。窓を開く読みの応答は、患者・文書・版の ID のどれか1つが違っても中身を出さない）／CopyDialog「HZ-006 別の患者の値なのに、確かめた印を送る行の ID が応答にない…」。応答が遅れる・取り違わる場面は、本物のサーバーでは確かめていない。
- 確かめの窓の後ろを操作できる（#821 の (3)。略号：記録面受入は `web/src/records/recordPanes.acceptance.test.tsx`、通し（記録面）は `web/e2e/record-panes-layout.e2e.ts`、窓の部品は `web/src/ui/Dialog.test.tsx`）：
  - 起こりうること：窓を開くボタンを2度押しすると、2回目の押しが窓の背景に当たり、フォーカスが後ろの指示の面へ移る。窓が出ているのに、打った文字が後ろの欄に入り、Tab で［患者を探す］［受付一覧］へ移って患者を替えられる。検査の取消の窓は、2度押しがなくても、区分の選択肢から Shift+Tab で後ろへ抜ける。直す前の動きで、検査・病名・処方の窓で起きた。
  - 対策：共通の窓の部品で直した。背景を押してもフォーカスを動かさない。窓の外へ出たフォーカスは窓に戻す。先頭が選択肢の組でも、Tab・Shift+Tab を窓の中で折り返す。
  - 確かめている試験：通し（記録面）「#821 HZ-006・HZ-104（1366×768。…を150ms の間隔で2度押し）：…」の組（記録の確定・訂正の確定・下書きの破棄・取消、検査の破棄・取消、病名の取消、処方の確定・破棄・取消の窓。後ろの4欄とサーバーの下書きが変わらず、患者の切り替えへ移れないこと）／窓の部品「#821・HZ-006・HZ-104：…」の2件・「#821・UI-7-6：窓の先頭が選択肢の組のとき…」の組。
  - まだ確かめていないこと：この組にない窓（予診・問診・文書・栄養指導など）は、同じ部品を使うが、本物のブラウザの2度押しでは試していない。

### HZ-007 遅れて届いた応答で、開いている患者が知らせなしに別の患者に入れ替わる

- 起こりうること：医事職員が患者A（架空 太郎）の住所を保存した直後に、患者B（架空 太朗）を開く。回線が遅く、Aの読み直しがBを開いた後に届き、画面と帯2がAに戻る。帯2の知らせは「患者を切り替えました：架空 太朗」のまま残る（#224 のコード・臨床安全のレビューの必須1）。
- 害：職員はBを開いたつもりで、Aの画面で連絡先の変更・訂正・印の付け外しをする。別人の識別情報・連絡先が書き換わる。
- 対策：画面が、開いている患者の世代・開いた回の印・読み直しの通し番号を持ち、頼んだときと同じ患者のときだけ応答を当てる。古い応答は成功も失敗も捨て、後から開いた患者を閉じない（PR #224 のコミット 25e9dc4・4ad5a5d。`patients-ui.md` 2.2節の「どの経路からでも同じ動き」）。
- 確かめている試験：#89 のアレルギー・既往歴・他院の処方薬の読む口（設計メモ `patient-background.md` 10.5節の表）は、`HZ007_late_allergy_open_response_of_previous_patient_is_discarded`・`HZ006_response_with_other_patient_id_in_same_open_session_shows_unreadable`（`web/src/shell/Workspace.issue89.test.tsx`）、`HZ007_late_reread_after_write_or_conflict_of_previous_patient_is_discarded(write/conflict)`・`HZ007_late_medical_open_response_of_previous_patient_is_discarded`・`HZ007_late_response_is_discarded_in_visit_screen_section_k2(open/reread_after_write/other_patient_id)`・`HZ006_…(7.2)`（`Workspace.issue89.late.test.tsx`）、`HZ007_late_refresh_response_of_previous_patient_is_discarded(R4/R5 × 成功/失敗、7.1・7.2)`・`HZ006_…(refresh)`（`web/src/patients/background/background.test.tsx`）。基本情報の画面は、画面「患者の取り違え：遅れて届いた応答」の6本（前の患者の読み直しが、別の患者を開いた後に届いても／失敗で届いても／ロックを解いた後の読み直しが…／続けて2人を開いたとき…／住所の変更の保存の応答が、別の患者を開いた後に届いても…／保存が版の食い違い（409）で返り…）。PR #224 で、直しを1つずつ外すと対応する試験が落ちることを確かめた。
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回受入「受入条件4・PV-5・HZ-006：…」（最初の読み・読み直し・続き・処方と記録の古い版の読みを、それぞれ待つ間に、別の患者・同じ患者の別の受付・画面を離れる）・「PV-6・HZ-007：版の読み（…）が別の患者のものなら…」・「続きの読みに別の患者の行があれば…」
- 確かめている試験（基本情報の訂正の後の知らせ。帯2と札の知らせだけ。#1351）：`web/src/patients/correctionRefused.acceptance.test.tsx` の「CR-14：…応答が後から届いても…」（断られた・受け付けられた）・「CR-15：断られた後の読み直しの応答が後から届いても…」（後から開いた患者に、前の患者の知らせも氏名も出さない）、画面「HZ-007：断られた後の読み直しの失敗が、別の患者を開いた後に届いた：…」（後から開いた患者を閉じず、前の患者の断りを出さない）。
- 確かめている試験（処方。#421）：通し（処方）「HZ-007・PU-3：P1 の処方の一覧・写す元の候補・アレルギーの読みの応答を遅らせ、P1' を開いた後に届かせても、P1' の画面に P1 の内容が出ない」（本物のブラウザで要求を止めて再現した）。処方画面 `PU3_一覧の応答の patientId が別の患者なら…`・`PU3_一覧の応答の encounterId が別の受付なら…`・`PU3_写す元の候補の応答の patientId が別の患者なら…`・`PU3_薬の検索の古い応答が後から届いても…`。
- 処方を作る・写す操作の応答が、別の患者を開いた後に届く（#1507。略号は HZ-104 の #1507 の行）：
  - 対策：処方の面を受付ごとに作り直し、面が消えた後に届いた応答は、成功も失敗も捨てる（知らせを出さず、P1 の一覧も読み直さない）。
  - 確かめている試験：作成受入「HZ-006・HZ-007・PU-3 #1507 結果が分からない作成を、別の患者に当てない」の組の「作成の応答を待つ間に、同じ読みの別の患者 P1' を開いた。…」の2件（応答が失われた・作れた。P1' の面に知らせも下書きも出ず、P1' の処方は新しい `requestId`・P1' の患者IDで作れる）／作成実装「UI-3-8・HZ-006 #1507 離れる前に知らせる」の組の「最初の応答を待つ間に窓で移って、同じ読みの別の患者 P1' を開いた。…」の2件。消えた後の応答を捨てる判定を外すと、作成受入の2件は P1 の読み直しを送ったことで落ちる（PR #1529 の本文）。
  - まだ確かめていないこと：遅れて届く応答は画面の試験（偽の API）だけで、本物のサーバーとブラウザでは再現していない。
- 確かめている試験（処方の訂正・取消の画面。#1071、`prescriptions-ui.md` の PU-9・PU-10、PC-V16・V17）：以下の略し方は、この一覧の #1071 の行で共通。取消＝`prescriptionCancel.issue1071`、訂正＝`prescriptionCorrections.issue1071`、周り＝`prescriptionAround.issue1071`、断り＝`prescriptionRefusals.issue1071`、実装＝`prescriptionCorrections.impl`（どれも `web/src/prescriptions/` の `.test.tsx`）、通し＝`web/e2e/prescription-corrections.e2e.ts`、API＝`tests/Zero.Api.Tests/Orders/Issue1071*.cs`。取消「PC-V16 …が遅れて、…を開いた後に届いても…」（(1) 処方の一覧・(2) 受付1件・(3) 版の一覧 × 別の患者・同じ患者の別の受付）・「PC-V16 (4) 取消の 409 の後の読み直しが遅れて…」・「PU-9・PU-10・HZ-007（種 1071 の乱数順）…」・「PC-V17（HZ-007）：…」・「PC-V17（読み込み中だけ）：…」／訂正「HZ-007（訂正の作成の応答が遅れた場合だけ）：…」・「どの順番でも、書き込みの要求の宛先は、そのとき開いている患者の受付の処方で…」／周り「PC-V8・HZ-007：前の日の行の［診察画面を開く］で…」／通し「PC-V16 (1)（(2)〜(4) は画面の試験）・HZ-007：…」。
  - PC-V16 の画面の試験は、守りの部品（面の生死の印・読みの順番の番号・応答の患者と受付の照らし・診察画面を作り直す印）を同時に外しても落ちない（PR #1164）。防いでいるのは、患者を移ると処方の面ごと状態が消える作りで、4つの部品それぞれを裏付ける試験ではない。取消の前の読みの患者・受付の照らしは、外すと PC-V17 の4本が落ちる。
- 過去の記録の一覧（#424）：`HZ-006・007：患者を切り替えたとき、遅れて届いた前の患者の応答で一覧が入れ替わらず…`（`web/src/records/history.test.tsx`。条件の印を付けた世代で、頼んだときと違う応答は捨てる。患者を切り替えると枠が画面を作り直す）。
- 確かめている試験（過去の記録の画面の載せ替え。#1415。偽の API）：`web/src/records/historyFrame.acceptance.test.tsx`「#1415 受入条件1・HZ-006・HZ-007・HZ-010（…）：操作の順番を入れ替えても、…」（前の患者・前の条件の読みが次の操作の後に届いても、見出し・今の条件の行と違う患者・条件の記録が出ない。中身は HZ-006 の行）・「#1415 受入条件1・3・11（…）：どの状態でも、…」の組の「応答が別の患者のもの」（患者IDの違う応答で「開いている患者と違う記録が返ったため、表示しません。…」と出て、見出しは開いている患者のまま。この応答は記録が0件なので、別の患者の行を出さないことは `history.test.tsx` の `HZ-006：応答の患者ID・行の患者IDが…` が確かめる）。
- 検査結果の画面（#534、`lab-results-review.md` 13.8 の LS-1。PR #874）：LX・LR の読み（7.1・7.2）は、応答の先頭の `patientId` を画面が持つ開いている患者の ID と照らし（照らす相手を応答から取らない）、違えば「検査結果を読み込めませんでした」にして値を出さない。7.2 の `patientId` が null（結び付けがない）なら出さず、確認の要求も出さない。確かめている試験：`web/src/labResults/labResults.patientMatch.test.tsx` の「LS-1：応答の先頭の patientId が開いている患者と違えば表示に使わない（HZ-007）」（LX・LR のそれぞれで）`LS1_7.1 の応答の patientId が開いている患者と違えば「検査結果を読み込めませんでした」にし、その値を出さない`・`LS1_7.2 の応答の patientId が開いている患者と違う・null なら、その報告の値を出さず、確認の要求も出さない`。過去の記録の画面の検査結果の行（13.10）は、`web/src/records/history.labReport.test.tsx` の「報告の行の患者が開いている患者と違えば、何も出さない（HZ-007）」。
- 継続管理の作業の詳細と閉じる窓（次回の目安。#561）：目安詳細画面「待つ間に一覧へ戻って同じ読みの別の患者の作業を開いたら、前の患者の目安を出さない（HZ-006・HZ-007）」・「2回押して応答の順が入れ替わっても、後に頼んだ読みの値だけを出す」／目安閉じる画面「窓を開いたまま読み直した応答が、別の患者のものだった：…（HZ-006・HZ-007）」
- 基本情報の訂正の、確かめの準備（同じ患者を探す検索）の応答（#1486）：確かめている試験（画面。偽のサーバー）`web/src/patients/correctionConfirmWait.acceptance.test.tsx` の「HZ-007（#1486。…）」の2件（待つ間に［やめる］で欄を閉じて開き直した後に応答が届いても、窓は開かず、書いた中身が残る／待つ間に別の患者を開いた後に届いても、前の患者の窓を開かず、開いた患者の版だけが増える）。
- 継続管理の画面の載せ替え（#825。PR #1349）：
  - 確かめている試験（作業の詳細と窓）：継続器受入「候補の応答が、一覧に戻って別の作業を開いた後に届いても、別の患者の作業に担当の窓を出さない（HZ-007）」・「応答が返らなくても30秒で「分かりません」になり、閉じられる。その後に届いた応答で、別の患者の窓を閉じず、完了とも書かない（HZ-007）」（K8）・「［%s］の応答が返らなくても30秒で…遅れて届いた応答で完了と書かない」（基本情報の札から開く、登録を終える窓と主担当の窓）、継続器実装「担当の候補を待つ間に［作業を閉じる］の窓を開いたら、届いた候補で窓を差し替えない…」。
  - 確かめている試験（対応候補の一覧。選んだ絞り込みと違う一覧から、別の患者の作業を開かない）：継続器受入「%s の応答を待つ間に %s を押すと、抽出の後に、最後に押した絞り込みの一覧だけが出る」・「抽出が失敗（%s）しても、待つ間に押した絞り込みの一覧だけが出て…」・「閉じた日を変えた後に、前の日の一覧の応答（%s）が遅れて届いても…」・「絞り込みを替えた後に、前の絞り込みの読みの失敗が遅れて届いても…」、通し（継続器）「#825：K1 で、最初の抽出を待たずに［閉じた作業］を押すと…」。
  - 画面を離れた後に届いた担当の候補を捨てる行だけを外しても、試験は落ちない（PR #1349）。防いでいるのは、作業ごとに画面を作り直す作りで、捨てる行は二重の守り。
- 対応待ちの一覧から患者を開く（#950）：`web/src/labFollowUps/lf1List.acceptance.test.tsx` の「HZ-007 P1 の読みが遅れている間に P1′ の行を開いても、開いた患者と、出た指示の患者が食い違わない（遅れた P1 の応答で入れ替わらない）」。
- 問診（#546）で確かめている試験：問診遅れ「V-QI-05・HZ-007：書き込みの応答が、患者を切り替えた後に届いたら捨てる…」「…60秒ごとの読み直しの応答が…」、問診切替「V-QI-05・HZ-006・HZ-007（17.10）…」「HZ-006・HZ-007・HZ-601（3-C）…」、問診面実装「HZ-007（17.10）：結果が分からない操作があるあいだは、ほかの書き込みを始めない」。
- 処方箋の画面（#996、`prescription-slips.md` 17.3 の2・19節の7）：発行の応答は、窓がまだ開いていて、処方・患者・受付が合うときだけ印刷用の要素に置く。窓や画面が消えた後に届いた応答は紙にせず、「…発行の結果を画面に出しませんでした。発行は記録されています。…」と知らせる。確かめている試験：処方箋画面「PS-V2 (a)（偽の API）：P1 の発行の応答（201）が…」・「PS-V2 (b)（偽の API）：503 の後の［発行されたか確かめる］の応答（200）が…」・「HZ-007・HZ-564：窓の先頭に対象の患者（氏名・カナ・患者ID・生年月日と年齢）が出て…」／処方箋画面実装「HZ-007：画面を離れた後に届いた発行の応答（17.3 の2）」の `%s が届いても紙の中身を置かず、印刷の画面を開かず、枠に知らせる`（201 と 503）／通し（処方箋）「PS-42・PS-V2 ${id}・HZ-007：P1 の応答を、P1' を開いた後に届けても…」（(a) 201、(b) 503 の後の送り直しの 200。発行は P1 の1枚だけ残る）。知らせに患者を書かないことの残りは HZ-562。
- 検査結果の取り込みと照合の画面（#713、`lab-results-import.md` 13.2 の2・4・8）：**同じ患者の報告が2つあると、患者も結び付けの番号も同じなので、サーバーの患者の照らしでは報告の取り違えが止まらない。** 画面は報告を開くたびに作り直し、応答の `reportId` を頼んだ報告と照らし、窓とパスは同じ1つの応答から取る。確かめている試験：報告画面「REQ-602・HZ-006・LI-V5（c）…：同じ患者の2つの報告を取り違えない」／結付画面「…LI-V5（e のうち結び付け）…：ロックの後に届いた結び付けの応答」／照合実装「ロックを解いて別の報告を開いた後の成功・409を、今の報告に当てない」「窓の患者と、送る番号・患者は、今の結び付けのもの」。
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導始め「NG-U1・HZ-010（結び付けられる依頼の読み）…」・「NG-U1・HZ-007（作成）…」・「HZ-007 %s が開いている患者・受付と違う応答は…」の組、指導記録「NG-U1（受付の記録の読み）…」・「NG-U1（［訂正する］）…」、指導読み「HZ-007 版の中身の %s が…」の組、`web/src/nutritionRecords/nutritionFocus.test.tsx`「HZ-007［記録を読み直す］で別の患者の内容が届いた…」、指導診察「NG-U1・HZ-007・HZ-010（別の患者）…」・「HZ-007 %s が、開いている患者・記録と違えば…」の組
- 本日の受付（#1302、`patient-today-encounters.md` 7.1）：
  - 対策：読み直すたびの回の番号、応答の `patientId` と開いている患者の照らし、患者を開くたびの画面の作り直しの3つで、古い応答と別の患者の応答を捨てる。患者が違う応答は、行を1件も出さず「読めなかった」にする。
  - 確かめている試験：本日受付受入「TE-12（%s）：…」の2つの組（遅れた応答、`patientId` の違う応答）・「TE-14：受け付ける前に始めた読み（0件）が、…」・「TE-21（順番を変えても成り立つ。種 %i）」（種 1302・820・31）。
  - 患者の切り替えの守りは3つが重なるので、1つだけ外しても「患者を切り替えた後に届く」試験は落ちない。3つとも外すと落ちることを、実装の担当が確かめた（PR #1425 の本文）。
- 登録の送信中・患者の読み込み中の移動（#1539、`patients-ui.md` 2.2節・4.2節・4.4節）：
  - 起こりうること：医事職員が登録を送り、応答を待たずに次の人の登録や別の患者の画面へ移る。後から前の登録の応答が届き、画面が前の人に替わって書きかけが消える、または次の人の登録に前の人の候補が並ぶ。読み込んでいる途中の患者も、別の画面へ移った後に開く。
  - 対策：登録の応答は、送った登録の `requestId` が、いま画面にある登録と同じときだけ当てる。違えば画面を替えず、本体の上に、送った時刻で名指しして結果を知らせる（前の人の氏名は出さない）。離れる前の確かめの窓が出ている間とログアウト中は、答えが決まるまで持っておく。患者の読み込みは、行き先を押した時点でやめる（いま出ている画面の押し直しでも、別の患者を開く操作でも。離れる前の確かめの窓の後ろで、前に頼んだ患者に替わらない。画面を替える口にも同じ守りを置く）。
  - 確かめている試験（通しのほかは、偽のサーバーの画面の試験）：`web/src/patients/lateResponse.acceptance.test.tsx` の「#1539 受入条件1(a)・2…」「#1539 受入条件1(b)・2…」「#1539 受入条件2（…順番を変えても成り立つ）」（種 1539・7・20261231）ほかのまとまり／`web/src/patients/lateResponse.impl.test.tsx` の「#1539 画面の設計 (2)・(3)（HZ-003・HZ-007）…」「#1539 画面の設計 (3)（HZ-003・HZ-007）：登録した患者を読み込んでいる間に移る」「#1539 画面の設計 (5)（HZ-007・患者の識別）…」「#1539 受入条件1(b)・2（HZ-007・患者の識別）：読み込み中に別の患者を押し、…」／`web/src/shell/Workspace.issue1207.test.tsx` の「#1539 画面の設計 (5)（HZ-007・患者の識別）…」（処方箋の2つの画面）／通し（本物のサーバーとブラウザ）`web/e2e/late-registration.e2e.ts` の「#1539 受入条件1(a)・2（HZ-003・HZ-007）…」「#1539 受入条件1(b)・2（HZ-007）：患者Aの読み込み中に別の患者Bを押し、…」。
- まだ確かめていないこと：
  - 患者の読み込み中に、行き先を押さずに欄へ打っていると、届いた患者に画面が替わる（帯2に切り替えの知らせは出る。#1539 の画面の設計「残ること」）。
  - 登録を送った後、結果が届く前にログアウトすると、登録できたかは分からないままになる（ログアウトの前の確かめには、結果の知らせが出ないことを書く。#1539。HZ-003）。
  - ロックを解いた後、覚えていた患者を読み直している間に画面を移る場合は、#1539 の範囲の外で、確かめていない。
  - 本日の受付（#1302）：遅れて届く応答は偽の API の画面の試験だけで、本物のサーバーでは再現していない。
  - 検査結果の画面（#534）：本物のブラウザ（通し）では再現していない（設計メモ 13.8 の通し試験は #534 の残り）。
  - 患者の基本情報の画面では、本物のブラウザ（通し）で再現していない（処方の面だけ通しで再現した）。
  - 同じ患者の読み直しが重なったときの通し番号（`reloadSeq`）には試験がない。
  - 開くのをやめた・開けなかったときも世代が進み、いまの患者の読み直しが捨てられて古い表示が残る（#88 への申し送りの(4)。取り違えではなく古い表示で、次の保存は版の照合で止まる）。
  - 印を付けるダイアログと検索の画面で、前の条件の応答が後から届くと表に出る（#224 の推奨6。表に患者IDと氏名が出るので読めば気づける）。
  - 栄養指導の依頼の画面（#752）：読みだけでなく、書き込みの応答も遅れて届く。管理栄養士が P1 の依頼を引き受け、応答が遅れる間に P2 の依頼を開くと、P1 の成功が P2 の画面に当たり、「依頼を引き受けました」と出てボタンが消える。P2 の依頼は誰も引き受けておらず、指導が漏れる。同じ患者の依頼 A の応答が B を開いた後に届くと、患者は合うので患者の照合では止まらず、A の目的・注意点で指導する。設計で決めた対策（`lab-orders-and-nutrition-requests.md` 14.4 の3〜6）：「開いた回」を依頼を開くたびに新しくし、読み・引き受け・取消の確かめの応答は、頼んだ回と違えば成功も失敗も捨てる。読みの応答は `patientId` と `nutritionRequestId` の両方を照らす。同じ回の中でも、書き込みを送る前に頼んだ読みの応答は使わない。医師の面も、一覧・保存・確定・取消の応答を同じ形で捨てる（14.6）。確かめている試験：依頼画面「V-21(a)」〜「V-21(g)」・「14.4 の5：引き受けを送る前に頼んだ読みの応答が、引き受けの後に届いても使わない…」・「…種752：開く・引き受ける・遅れた応答の順をどう入れ替えても…」、一覧画面「HZ-007 先に頼んだ読みが後に届いても…」、医師の面「V-31(a)」・「V-31(b)」・「V-31(d)」、医師の面（開発）「HZ-007 取消を送る前に頼んだ読みの応答が後から届いても…」・「HZ-007 破棄の応答が、別の受付の面を開いた後に届いても…」、時系列画面「HZ-007 依頼の行の患者が開いている患者と違えば、何も出さない」。残る危険：捨てた書き込みの結果には、一覧に戻るまで気づかない。サーバーの側の照合は HZ-510。
  - 栄養指導の記録の画面（#1126）：遅れて届く応答は偽の API の画面の試験だけで、本物のブラウザ（通し）では再現していない。
- 文書の画面（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：P1 の候補・印刷の応答が、P1' を開いた後に届き、P1' の画面に P1 の値や紙が出る。対策：一覧の応答は、サーバーが決めた患者の ID を先頭に、文書ごとに受付を返す（`documents.md` 7.1）。読みも**書き込み（保存・差し込み・写し・確定・訂正の開始・取消・破棄・確かめ・印刷・交付）も**、応答を、頼んだときの開いた回・患者・文書・窓と照らし、違えば成功も失敗も当てない：P1 の保存の応答で P1' の画面に確定の窓を開かない、P1 で押した文書の作成の応答で P1 の文書を書く画面へ移らない、「交付を記録しました」を P1' の画面に出さない（20.13）。同じ患者の別の文書でも同じ。画面の DOC-V13 の試験は、下の「文書の一覧・窓口・訂正・取消の画面」の行。
- 記録の版の印刷（#550 の E1）：P1 の版の印刷の応答が、P1' を開いた後・窓を閉じた後に届く。古い版の読みが、新しい版を開いた後に届き、見ている版と違う版を刷る。対策（`documents.md` 20.13）：応答は、頼んだときの窓の回と患者を開いた回が今と同じときだけ当て、違えば刷らずに枠の知らせで伝える（前の患者の氏名は出さない）。確かめている試験：`web/src/records/recordPrintLate.acceptance.test.tsx`「#550 E1 20.13 患者の識別…」の (a)〜(e)（成功と失敗のそれぞれ）・「#550 E1 20.13 刷る版の取り違え…」の3件・「種 %i：…」（操作の順番を入れ替える。種 5501・55012・550123）／`web/src/records/recordPrint.test.tsx`「窓を閉じた後に届いた結果の知らせ…」／`web/e2e/record-version-print.e2e.ts`「DOC-V21（紙。…）・DOC-V13・V14（記録の版だけ）…」（本物のサーバーとブラウザ）・「DOC-V21・V26：刷る前の知らせの1行が…」（同じ患者のまま届いた結果の知らせが、過去の記録の面を下へ送った所から見える。気づかずにもう一度刷るのを防ぐ。閉じても［この版を印刷する］が見えたまま）。取消の知らせの［患者を開いて過去の記録を見る］は、`web/src/labResults/unlinkNoticeVersions.acceptance.test.tsx`「#550 E1 ［患者を開いて過去の記録を見る］…」の3件（押した知らせの患者が開く。後から届いた読みで入れ替わらない）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策は HZ-006 の行と同じ。同じ患者の別の文書でも、文書の ID と開いた回で照らす。確かめている試験：Late「…療養計画書への応答（%s）が、同じ患者の紹介状を開いた後に届く」・「…応答の患者・文書の ID が今と違えば、欄を出さない」の各組、Exam「HZ-006・HZ-007 遅れて届いた件数・一覧を、別の患者に当てない」の組。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：CounterLate「HZ-007 DOC-V13(b)…」「HZ-007 DOC-V13(d)…」「HZ-006・HZ-007 DOC-V13 遅れて届いた読み」の各組（同じ患者の別の文書、窓を閉じた後）／VerifyFix「HZ-006・HZ-007・HZ-592 交付の確かめ直しの後、読み直しを待つ間…」の組（HZ-006 の同じ対策）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：CopyLate「HZ-006・HZ-007 DOC-V13（写しの窓の分）遅れて届いた印刷の応答」「…窓を開くための読み」の各組と「HZ-006・HZ-007・HZ-589 主な防御を、順番を変えても…」（成功・失敗・応答なしのどれでも、今の画面とフォーカスを変えない。捨てたことを、別の患者なら前の患者の氏名と文書の名前を出さずに、同じ患者ならどの文書の第何版かを名指して知らせ、写しの紙は出ていないと書く）。

### HZ-008 2つのタブや古い画面から、別の患者に書き込む

- 起こりうること：医事職員が2つのタブで別々の患者を開き、片方の保存がもう片方の患者に書かれる。または、ある患者の版や印のIDを、別の患者のパスに付けて送ってしまう。
- 害：別人の識別情報・連絡先・印が変わる。
- 対策：REQ-204 の4、NFR-027 の3・4。開いている患者はタブごとに持ち、サーバーのセッションに「開いている患者」を持たない。要求は対象の患者を必ずパスで指す（`patients-ui.md` 2.2節）。版・印は行のIDで受け、その行がパスの患者のものでなければ 404（`patients.md` 2節の NFR-027 の3）。
- 確かめている試験：API受入 `NFR027_3_a_correction_pointing_at_another_patients_version_gives_404_and_changes_neither_patient`・`NFR027_3_an_acknowledgement_for_another_patients_version_gives_404_and_the_review_stays`・`NFR027_3_the_404_for_a_mismatched_version_equals_the_404_for_a_nonexistent_version_byte_for_byte`・`NFR027_3_removing_a_link_through_a_patient_who_is_not_part_of_it_gives_404_and_keeps_the_link`・`Spec8_a_correction_is_audited_with_the_patient_who_was_changed_and_not_the_other`／通し「12節の5・9'：…2つのタブで別の患者を開き、片方の保存がもう片方に書かれない」
- 基本情報の訂正の、確かめの準備を待つ間（#1486。画面。偽のサーバー）：`web/src/patients/correctionConfirmWait.acceptance.test.tsx`「待つ間に生年月日を、%s直した：…（HZ-008 のうち、訂正後の値と同じ患者の知らせだけ）」の組（確かめの窓の「訂正後のカナ・生年月日と同じ患者がいます」が、窓に出ている中身についてのもの）と「待つ間に別の患者を開いた：…」（訂正は開いた患者にだけ、その患者の版を指して送る）。待つ間に読み直しで今の版が替わったら、前の版をもとにした確かめの窓を開かない（`correctionConfirmWait.impl.test.tsx`「待つ間に印を付け終え、…別の職員が直した版に替わった：…」）。2つのタブでは確かめていない。
- 栄養指導の記録の作成で、受付と違う患者を送って 409 になったときの拒否の記録が、その受付を対象に残ること（#752。前は受付の ID を記録の ID として残していた）：依頼画面API（略号は「栄養指導の依頼と管理栄養士の一覧の画面（#752）」の節）`Handover_a_refused_record_creation_for_another_patient_is_audited_against_the_encounter_not_a_record`。
- 検査結果の確認（#534、`lab-results-review.md` 6.5 の4・13.8 の LS-3。PR #874）：確認の要求の `patientId` は開いている患者の ID、`linkNo`・`resultIds` は確かめの窓に出した 7.2 の応答から取る。サーバーはロックの下で `linkNo`・`patientId`・`resultIds` を今の生きている結び付けと照らし、違えば 409 で何も書かない。確かめている試験：画面 `web/src/labResults/labResults.patientMatch.test.tsx` の `LS3_窓を開いた後に、別の resultIds（訂正の版2）を返す 7.2 にしても、送る patientId・linkNo・resultIds は窓に出した応答の値のまま`・`LS3_報告を出した後・窓を開く前に訂正が届いても、窓は読み直さず出した値（7.40）を並べ、その値の ID で送る`／サーバー `tests/Zero.Api.Tests/Orders/Issue534ReviewAcceptanceTests.cs` の `LV8_reviewing_with_another_patients_id_is_409_context_mismatch_with_a_denied_audit_and_nothing_is_written_in_both_directions`・`LV8_reviewing_after_an_unlink_is_409_not_linked_and_with_the_old_link_no_after_relinking_is_409_link_conflict_and_nothing_is_written`・`LV7_a_review_with_the_result_ids_shown_before_a_correction_arrived_is_409_changed_since_view_and_nothing_is_written`。
- まだ確かめていないこと：
  - 検査結果の確認（#534）：設計メモ 13.8 の通し試験（2つのタブで P1・P1' を開き、P1' のタブの LX で確認済みにしても P1 の報告が確認済みにならない）は、PR #874 では流しておらず、#534 の残り。
  - 同じ患者を同時に変更する流れ（`patients-ui.md` 12節の9・11）のうち、通し試験があるのは、2人の職員が氏名を訂正し、後の人が 409 で断られて入れ直す流れ（`web/e2e/correction-refused.e2e.ts`。#1351）と、2人が住所と電話番号・氏名と生年月日を別々に直し、後の人が断られて送り直す流れ（`web/e2e/correction-resend.e2e.ts`。#1391）だけ。同じ職員の2つのタブで断られる場面と、2つのタブでの食い違いの確かめの記録（12節の11）の通し試験はない。画面の試験（偽のサーバー）は、HZ-009 の #1351・#1391 の行。サーバーの版の照合で後の保存が 409 になることは API受入 `Spec5_5_two_staff_correcting_at_once_leave_one_new_version_and_one_409` で確かめた。
  - 記録・受付での同じ守り（NFR-027 の3・4）は M2.5 で作る（HZ-101、`docs/specs/visit-flow.md`）。処方での守りは #421 で作り、HZ-113 に書いた（処方照合・通し（処方）の試験）。
- 文書の口（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：別のタブで P1' を開いたまま、P1 の文書を保存・確定・印刷・交付する。対策（`documents.md` 6節の冒頭）：文書を指すすべての口が、読みも書き込みも、開いている患者と受付を必ず受け、文書の行と違えば 409 `document-context-mismatch` で何も書かず・何も返さず、拒否の記録を残す。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：読み PatientMatch `DOC03_HZ583_a_read_with_another_patient_or_encounter_is_a_409_at_every_read_and_a_denial_is_recorded`／作成・保存・確定など PatientMatch `DOC31_HZ583_a_write_with_another_patient_or_another_encounter_is_a_409_changes_nothing_and_a_denial_is_recorded`／印刷・写し・交付（#550 の C）PrintRoleAudit `DOC31_HZ583_a_print_or_a_handover_with_another_patient_or_another_encounter_is_a_409_writes_nothing_and_a_denial_is_recorded`・`DOC31_HZ583_a_version_of_another_document_of_the_same_patient_or_of_another_patient_is_not_printed_copied_or_handed_over`（患者と受付は合っていて、版だけが別の文書のもの）。画面の対策（書く画面は E2a で実装した。下の「文書を書く画面」の行。渡す画面は E2b で実装した）：409 を受けた画面は、入力を読むだけで残し、自動の保存を止め、患者を推し量って送り直す操作を置かない（20.13。画面の DOC-V13）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策（20.13）：保存・差し込み・写し・確定が患者の取り違えの 409（`document-context-mismatch`・`document-source-not-of-patient`）なら、入力を読むだけで残し、自動の保存を止め、［患者を開き直す］だけを置く。確かめている試験：Write「HZ-008・HZ-101 患者の取り違えの 409：残して止める」の組、Finalize「…確定が患者の取り違えの 409：窓を閉じ、残して止める」の組。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「HZ-008 DOC-V13 患者の取り違えの 409…」の組（記録していないと書き、［患者を開き直す］だけを置く）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：Copy「HZ-008 409 document-context-mismatch…」（送り直させず、［患者を開き直す］だけを置く）／CopyDialog「患者か受付が合わない（409 document-context-mismatch）…」（結果が分からない後なら、前に送った印刷の記録が残っていることがあると書く）。

### HZ-009 基本情報の変更・訂正で、触れていない項目が変わる、古い値で上書きする、または断られた訂正を済んだと思い込む

- 起こりうること：医事職員が住所だけを直したのに氏名やカナが変わる（または消える）。氏名を訂正したら住所・電話番号が消える。別の職員が先に直した住所を、古い画面から古い値に戻す。断られた後の送り直しや、欄を開いている間の読み直しの後の保存で、自分が触っていない欄に入った別の職員の直しを、前の値に戻す（#1391）。別の職員の先の訂正で自分の訂正が断られたのに、済んだと思い込んで離れる（#1351）。
- 害：識別情報が別人のものになる。直すはずだった氏名・生年月日・連絡先が、誤ったまま残る。連絡が別人や古い宛先に向かう。
- 対策：REQ-208（版を足す形で前の内容を残す、識別情報の訂正は理由を必須にし、確かめ待ちの一覧に出す）、REQ-201 の2（患者IDは変わらない）。画面は変えない項目を読んだ値のまま送り、変える項目だけを「前→後」で確かめさせる（`patients-ui.md` 4.6節）。サーバーは開いたときの版（`expectedVersionId`）と照合し、古い版からの保存を 409 にする（`patients.md` 5.5節）。
- 確かめている試験：API記録 `REQ208_1_contact_only_correction_needs_no_reason_and_keeps_the_previous_content_and_who_and_when`・`REQ208_2_each_identity_field_correction_without_a_reason_gives_400_and_adds_no_version`・`REQ208_2_a_difference_of_normalization_only_is_not_a_change_so_it_needs_no_reason_and_adds_no_version`／API受入 `Spec5_5_a_correction_from_a_stale_version_gives_409_without_basic_information_and_resending_the_same_content_gives_200`・`Spec5_5_two_staff_correcting_at_once_leave_one_new_version_and_one_409`・`REQ201_2_patient_id_and_number_do_not_change_after_corrections`／DB `REQ208_2_the_database_rejects_an_identity_correction_without_a_reason_even_without_the_app`・`REQ208_1_REQ209_6_the_app_role_cannot_update_or_delete_append_only_patient_rows`／画面「REQ-208-1：住所の変更は、識別の4項目を読んだ値のまま送り…」「REQ-208-2（画面のレビューの必須1）：…」「REQ-208-2：氏名の訂正は理由が空だと進めず…連絡先の3項目は読んだ値のまま送る」／書式「REQ-208-2：氏名・カナは…全角の空白1つにする」／通し「REQ-201・202・208・209：…」（変更の後も氏名・カナが残る）「12節の6'・6・8：…訂正は住所・電話番号を消さない」
- 対策（断られた訂正を済んだと思い込む。#1351。`patients-ui.md` 4.6節、UI-6-7・UI-6-2）：前は、断られた（409）後や、同一人物の疑いの印・食い違いの確かめを記録した後の読み直しで、別の職員が変えた氏名を「基本情報を訂正しました：（氏名）」と出していた。「訂正しました」は、この画面の訂正が受け付けられた後だけに出し、ほかの読み直しでは「基本情報が変わっていました」と出す。どちらかは呼ぶ側が必ず書く（既定を置かない）。断られた後の読み直しも失敗して画面が閉じるときは、読めなかったことの前に、入力した内容を保存していないことを出す。結果が分からない後の確かめ直しで断られたときは、保存されたかどうかを確かめられなかったと出す。
- 確かめている試験（#1351）：
  - 画面の試験（偽のサーバー）`web/src/patients/correctionRefused.acceptance.test.tsx`：409 で断られた後（CR-1〜5。断られたのは氏名・生年月日の訂正と住所の変更、相手が先に直したのは氏名・カナ・生年月日・性別・住所。電話番号の変更はない）、読み直しが遅い・失敗した（CR-6。「訂正しました」と出ないことだけ）、受け付けられた（CR-7・8）、入れ直した・やめた（CR-9・10）、結果が分からない後（CR-11・12）、400・403・404・500 など（CR-13）、訂正でない操作の後（CR-16〜18）、操作の順番を変えた列（CR-19。種 1351・208・6007）。
  - 画面「画面D・E：断られた後の読み直しも失敗した…」の組（断られたことの文が残り、患者を開き直すと消える。結果が分からない後は「保存していません」と言い切らない）。
  - 継続管理の窓の後は、`web/src/care/careFrame.acceptance.test.tsx`「別の職員の訂正を台帳の窓の後に読み直したときは、…」。
  - 通し `web/e2e/correction-refused.e2e.ts`「REQ-208・UI-6-7（#1351）：2人が同じ患者の氏名を訂正する。…」（本物のサーバーの 409。氏名だけ）。
- 対策（別の職員の直しを前の値に戻す。#1391。`patients-ui.md` 4.6節、UI-6-7・UI-5-6・UI-6-9）：前は、断られた（409）後も欄が最初に読んだ値のまま残り、そのまま送ると、別の職員の直しが前の値に戻った。409 を通らずに、同一人物の疑いの印を付けた後などの読み直しで版だけが新しくなる道もあった。今は、版が替わる読み直しのたびに、触っていない欄を読み直した内容に替え、触った欄の入力は残す（触ったかは、サーバーの保存の形で比べる）。だれが変えたかを知らせ、住所・電話番号の変更では、知らせが出てから1秒までの押しと、知らせが面の外にある間の押しを受けない。氏名などの訂正では、確かめの窓の「前」に別の職員の値が出る。結果が分からない後の確かめ直しで断られたときは、先に送った内容が保存されていることもあると書く。受け付けられた後の読み直しが失敗したときは、保存できたことを出す。確かめの準備を待つ間に版が替わって確かめの窓を開かなかったときは、その理由も出す。
- 確かめている試験（#1391）：
  - 画面の試験（偽のサーバー）`web/src/patients/correctionResend.acceptance.test.tsx`：断られた後の送り直し（RS-1〜5。7項目）、触った欄を相手も直していた（RS-6・7）、住所・電話番号の2度押し（RS-8）、結果が分からない後・400・403 の後（RS-9〜11）、やめる・別の患者（RS-12）、印を付けた後の読み直し（RS-13〜15）、操作の順番を変えた列（RS-16。種 1391・208・6007）。
  - 画面の試験 `web/src/patients/correctionResend.impl.test.tsx`：書き方だけを変えた欄、読み直しを待つ間に打った入力、確かめ直しで断られた直後の押しと Enter、知らせが面の外にある間の押し、フォーカス、断りの文、帯2に前の「訂正しました」が残らないこと、確かめの窓が出ている間に版が替わった場面。
  - 画面「画面D・E：断られた後の読み直しも失敗した…」の組の「…が受け付けられた後の読み直しが失敗した：保存できたことを…」。
  - 通し `web/e2e/correction-resend.e2e.ts`（2人の職員。住所と電話番号、氏名と生年月日。本物のサーバーの 409）、`web/e2e/correction-resend-notice.e2e.ts`（断られた直後の押しと Enter、知らせが面の外にある間の押し）。
- まだ確かめていないこと：
  - 触った欄を別の職員も直していたとき、知らせを読んでも「いまの内容」を見ずに送れば、別の職員の値を上書きする（職員が選んだ訂正として履歴に残る）。住所・電話番号には、値を並べる確かめの窓も「変更あり」の印もない（#1391 で残した）。
  - 自分の訂正が受け付けられてから読み直すまでの間に、別の職員がさらに氏名を直すと、帯2は「基本情報を訂正しました：（別の職員が直した氏名）」と出る（#1351 で残した。コードを読んで分かったことで、試験はない）。帯2の氏名は最新の内容で、別の職員の訂正は履歴に残る。
  - 保存の結果が分からないまま［やめる］で離れると、古い住所・電話番号が表示に残る（#224 の推奨2）。
  - 識別情報を訂正した後の、レセコン・検査会社などに渡した情報との食い違いの確かめ（REQ-208 の5）は、確かめ待ちの一覧の形だけで、外部との連携は M3 以降。
  - 姓・名の分け目（#330、ADR-0029）：訂正は「全部を送る」で、分け目のある患者に `nameParts` を送らないと「分け目を外す」と読む（`patient-name-parts.md` 5節）。分け目を知らない古い画面（T-2 の前の画面、閉じ忘れた古いタブ）から連絡先だけを直すと、理由が空なので 400 で止まる。しかし同じ古い画面から氏名・カナを理由つきで訂正すると、職員の「前→後」の確かめに分け目の変化が出ないまま、分け目が外れる。院内の表示は変わらず、その患者は JP-CLINS の書き出しで「姓・名が分かれていない」として止まる（HZ-012）ので、他の医療機関に誤った氏名は渡らないが、分け目を入れ直すまで書き出せない。対策：分け目の変化は識別情報の訂正として理由が要り、版と確かめ待ちの一覧に残る（5節）。T-2 で訂正の画面が開いたときの `nameParts` をそのまま送り、変化を「前→後」に出す。確かめている試験：未作成（T-1・#274 の実装で結び付ける。T-1 の「分け目のある患者に `nameParts` なしの連絡先の訂正を送ると 400」、T-2 の「開いたときの値で送る」）。古い画面からの理由つきの氏名の訂正で分け目が外れる場合の画面の知らせは、まだ対策がない（T-2 で、分け目が外れることを確かめの段に出すかを決める）。

### HZ-010 一覧や候補の行で、ある患者の患者IDと別の患者の氏名などが組み合わさって出る

- 起こりうること：検索の結果・重複の候補・確かめ待ちの一覧の行を組み立てるときに、別の患者の識別情報が混ざる（照会の結び付けの誤り）。
- 害：職員は行の識別情報を見て確かめたつもりで、別の患者を開く・別人として登録する。
- 対策：REQ-203 の3。一覧の行は、患者ごとの今の版から組み立てる（`patients.md` 4.8節）。
- 確かめている試験：API組 `REQ203_1_every_surface_shows_each_patients_own_number_and_identity_in_all_four_fields`・`REQ202_1_duplicate_candidate_rows_carry_each_candidates_own_number_and_identity`／受付API `REQ105_1_every_list_row_carries_its_own_patients_current_identity_even_for_look_alike_patients_and_after_a_correction`・`REQ105_1_list_rows_show_same_kana_and_mark_flags_and_the_current_version_values_after_a_correction`（受付一覧の行。#244）
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV16_two_patients_with_the_same_kana_on_the_same_days_…`（同じ読みの2人が同じ日に受診し、受診・記録・追記・処方がそれぞれ自分のものだけ）
- 管理栄養士の一覧（#537、`tests/Zero.Api.Tests/Orders/Issue537NutritionWorklistAcceptanceTests.cs`）：`NR3_HZ010_every_request_and_appointment_row_carries_its_own_patients_number_name_and_age_on_the_asked_date_even_after_a_correction`（4項目がすべて違う2人で、片方の氏名・生年月日を訂正して版をずらした後に、依頼の行と予約の行のそれぞれの患者番号・氏名・年齢（`?date=` の日の時点）が、その行の患者IDの患者の今の版のもの）。画面の行（#752）：足したカナ・生年月日・性別・2つの印がその患者の値と同じこと（`Issue752WorklistIdentityTests.cs`）、2月29日生まれの年齢が一覧の2種類の行で同じ数え方になること（依頼画面API `NR13_a_patient_born_on_february_29_turns_a_year_older_on_march_1_of_a_common_year_on_both_kinds_of_rows`。帯と同じ関数 `PatientAge.On` で数える）、選びが行の番号でなく依頼に付き、読み直しで別の患者の行に移らないこと（一覧画面「V-29 …」の2つ）、医師の面の「ほかの受付で出した依頼」に別の患者の依頼が混ざらないこと（依頼画面API `NR9_order_seed752_earlier_open_never_mixes_patients_or_loses_a_request_in_any_order_of_operations`）、医師の未読の一覧の行のカナがその患者の今の版のものであること（同 `Handover_NG8_the_unread_row_carries_the_current_kana_of_its_own_patient`）。
- 次回の目安と次の予約（#539。HZ-551）：「目安はあるが予約がない」の一覧 `tests/Zero.Api.Tests/Orders/Issue539UnbookedListAcceptanceTests.cs` の `NV18_HZ010_every_list_row_carries_its_own_patients_identity_category_cancellation_target_date_and_encounter_even_after_a_correction`（同じ読みの2人を含む3人で、受付を作る順と目安の日の順を食い違わせ、1人の氏名・カナ・生年月日を訂正した後に、各行の識別情報・区分・最後に取り消した予約・目安の日・行の受付が、その行の患者IDの患者のもの）、受付一覧の次の予約 `tests/Zero.Api.Tests/Orders/Issue539NextVisitReceptionAcceptanceTests.cs` の `NV19_HZ010_each_encounter_row_shows_the_next_appointment_of_its_own_patient_and_the_same_reading_neighbour_without_one_shows_null`（同じ読みの2人と4項目がすべて違う1人で、受付を作る順と予約を作る順を逆にし、受付一覧の行ごとの `nextAppointment` がその受付の患者の予約で、予約のない同じ読みの隣の行と受付の読みは `null`）。画面の側（#539 の画面の PR）：受付一覧の行と帯は、その行の応答の項目だけから出す（`web/src/nextVisit/nextVisit.booking.test.tsx` の「診察の後の行だけに、目安の日と予約の日を並べて出し…」・「選んだ行の帯に、状態によらず…」）。「次回の目安・予約なし」の一覧は、同じ読みの2人のうち押した行の患者と受付を予約に送る（同「「次回の目安・予約なし」の一覧から：…」、通し `web/e2e/next-visit.e2e.ts` の「REQ-605 の5・HZ-010・HZ-551・HZ-554：…」）。
- 検査結果の未確認の一覧と知らせ（#534、`lab-results-review.md` 6.6・7.3 の「患者を見分ける組」。PR #874）：一覧の行・取消の知らせ・取り込めていない訂正の知らせは、行の患者 ID の患者の今の版から組み、患者の表示が欠けた不整合では応答全体を失敗にする。確かめている試験：`tests/Zero.Api.Tests/Orders/Issue534PendingListAcceptanceTests.cs` の `LV22_each_pending_row_and_notice_carries_the_identity_set_of_its_own_patient_P1_and_P1prime_with_same_kana_and_different_birth_dates`・`LV22_each_blocked_correction_notice_carries_the_identity_set_of_its_own_live_link_patient_P1_and_P1prime_never_swapped`・`LV19_the_detail_patient_id_is_the_current_live_link_patient_and_null_after_unlinking`、`Issue534MissingBannerTests.cs` の `LV22_when_a_row_patients_banner_is_missing_the_whole_pending_list_fails_and_no_row_is_shown_without_its_identity`。画面の側（LS-7。PR #916）：LP の行・選んだ行の帯・知らせ・取消の確かめの窓は、7.3 の行の中の組だけから出し、組み替えない。確かめている試験：`web/src/labResults/labPending.test.tsx` の「LS-7・HZ-010：同じ読みの P1・P1′ の行に、それぞれの行の中の生年月日・同じ読みの印を出し、選んだ行の帯と［結果を開く］はその行の患者と報告」（同じ読みで生年月日の違う2人の行に、それぞれ自分の生年月日だけが出て、両方の行に「同じ読みの患者あり」が出る。P1′ の行を選ぶと帯に P1′ の患者ID と生年月日が出て、［結果を開く］・Enter が行の患者 ID と報告 ID を渡す）・「知らせがあれば、どの範囲でも一覧の上に件数の1行を出し…」（取消の知らせに前の患者の患者ID・生年月日が知らせの中の組のまま出る）・「必須2：…」（取消の確かめの窓に前の患者の患者ID が出る）。窓の氏名・生年月日を項目ごとに確かめる試験はない。選んだ行の帯には同じ読みの印を出していない（PR #916 の画面の確認の推奨 R3。関連する次の変更で）。
- 取消の知らせの相手と患者（#1199、`lab-results-import.md` 6.4.1）：同じ報告を別の患者に結び付け替えた前後の取消は、患者ごとに分け、別の患者への結び付けだけに関わった医師には、知らせもその患者のことも出さず、既読も断る。確かめている試験：`tests/Zero.Api.Tests/Orders/Issue1199RepeatedUnlinkNoticeAcceptanceTests.cs` の `With_a_link_to_another_patient_between_each_undo_reaches_only_the_doctors_of_that_patients_links`（P1・P1' に交互に結び付けて4回取り消し、それぞれの知らせの患者 ID・患者番号がその取消の患者のもの）・`A_doctor_who_reviewed_only_for_another_patient_is_not_told_and_cannot_ack`（生の本文に別の患者の ID と取消の理由がない）・`The_undo_of_a_report_does_not_reach_a_doctor_who_reviewed_the_remaining_resend_only_for_another_patient`、取り込みは `tests/Zero.Api.Tests/TenantExport/Issue1199RepeatedUnlinkNoticeExportTests.cs` の `An_ack_rewritten_to_a_doctor_who_was_not_involved_for_that_patient_is_refused`。共通の条件から「同じ患者」を外す変異で落ちたのは、取り込みの試験だけ（知らせの一覧と既読の口は、読む段階でも患者で絞っているため。PR #1220）。
- 検査結果の報告の詳細の結び付け（#1092、`lab-results-import.md` 7節「7.7 の結び付けの形」）：`links[].patient` は、結び付けの患者 ID を鍵にして今の版から引く（並び順で組み合わせない）。患者の表示が欠けていれば、応答全体を失敗にする。確かめている試験：詳細読み `A2_each_link_carries_the_current_identity_of_its_own_patient_and_its_own_order_and_never_the_ones_of_another_link`（どの結び付けにも1つ目の患者を出す変異で落ちた）。画面の側（#713）：照合実装「HZ-010：患者IDと生年月日をつなげて出さない」（報告の画面の患者の行で、患者ID・生年月日・性別の間に空白がある）。
- 栄養指導の記録の未読の一覧と、結び付けられる依頼（#538、`nutrition-records.md` 6.7・7.6）：未読の行の患者は、その行の記録の患者（`records.clinical_record.patient_id`）の今の版から引く（依頼の受付からは引かない）。結び付けられる依頼は患者の条件を SQL に入れる。確かめている試験：`tests/Zero.Api.Tests/Orders/Issue538NutritionReadMarksTests.cs` の `NG8_HZ010_every_unread_row_carries_the_number_name_birth_date_and_sex_of_its_own_records_patient_after_a_correction`、`Issue538NutritionRecordAcceptanceTests.cs` の `NG5_HZ010_linkable_requests_of_P1_return_only_P1s_accepted_uncancelled_requests_and_nothing_of_P1prime`。
- 処方箋の一覧と印（#541）：処方箋一覧 `R8_two_patients_with_the_same_name_are_told_apart_by_number_and_birth_date_on_their_own_items`（始末の要る処方箋の一覧の行）、処方箋交付 `PS30_correcting_or_cancelling_a_printed_prescription_marks_only_its_encounter_whether_or_not_the_handover_was_recorded`（受付一覧の印）。画面（#996）：処方箋画面「HZ-006・HZ-561（8.3 の一覧。同じ読みの2人）：対応待ちの一覧は…」（同じ読みの2人の行に、それぞれの患者ID・氏名・生年月日・対応が出て、選んだ行の患者・受付の処方箋の画面が開く）・「HZ-561（印の文字と行だけ。注意の形は画面の確認）：%s受付の行の状態の列に…」（印が、始末・刷り待ちの要る受付の行にだけ出る）。
- 過去の記録の一覧（#424、`tests/Zero.Api.Tests/Records/Issue424RecordHistoryTests.cs`）：`REQ302_1_history_of_each_patient_has_only_that_patients_records_…`（同じ読みの別の患者 P1・P1' で、応答の各行が要求した患者の記録だけ）。画面の側（#1415）：`web/src/records/historyFrame.acceptance.test.tsx`「#1415 受入条件1・HZ-006・HZ-007・HZ-010（…）：操作の順番を入れ替えても、…」（見出しの氏名・患者IDと、一覧の記録の患者が食い違わないことだけ。偽の API）、通し `web/e2e/history-frame.e2e.ts`「#1415 受入条件1・11・V-01（…）：…」（一覧を最後まで送っても、見出しの氏名・患者IDと帯2が見えることだけ。医師）。中身は HZ-006 の行。
- 受付一覧の器への載せ替え（#819。#775 を含む）：一覧が 1366 の幅で横にはみ出すので（16px の10列（#1310 で12列から直した）と状態の列の印。`ui-writing.md` UW-6-6）、一覧の区画の中だけを横にスクロールさせ、患者ID・氏名（取り違えの印を含む）・カナの列を左に留める（共通部品の表 `Table` の `sticky` の列。PR #828 の臨床安全の推奨 R1）。右端まで送っても、行の患者を見分ける列と取り違えの印が見えたまま。選んだ行は受付IDで持ち、帯に患者ID・氏名（カナ）・生年月日（年齢）・性別を出す（性別は #545 で足した。`web/src/reception/reception.issue819.test.tsx` の「M6・HZ-001：…」）。確かめている試験：通し試験 `web/e2e/reception-frame.e2e.ts` の「#819 PM の回答の2・UW-6-6・R1（HZ-010）…」、画面の試験 `web/src/reception/reception.issue819.test.tsx` の「HZ-010・7節：…」（読み直しで並びが変わる・ダブルクリック・帯の［患者を開く］）と「HZ-010・UI-3-10（順番を変えても成り立つ。種 819／7750／20261215）」。
- 受付一覧の列の置き直し（#1310、`visit-flow.md` 14.3）：受付と待ち、生年月日（年齢）と性別を、それぞれ1列・2段にまとめ、会計連携を「生年月日・性別」のすぐ右へ移した。列は、受付・待ち、患者ID、氏名、カナ、生年月日・性別、会計連携、診療科、担当医、来院、状態の10列。左に留める列（患者ID・氏名・カナ）は変えていない。「選択中」は、横に送っても見えるよう、左に留める患者ID の下に出す。確かめている試験：`web/src/reception/billingAttention.acceptance.test.tsx` の「列は「受付・待ち」…の10列で、この順」・「HZ-001・HZ-010：同じ読みの2人の行に、…」（別の患者の値が混ざらず、見出しの下の値がずれない。「選択中」は選んだ行の患者ID のますにだけ出る）、通し試験 `web/e2e/reception-billing-column.e2e.ts` の「#1310 受入条件2・3・HZ-107・HZ-010：…」（12件。短い氏名だけの日と、氏名10字・カナ22字までの長い日の、1366×768・1366×660・1920×1080、縦のスクロールバー 17px のあり・なし。患者を見分ける項目が省略されず覆われない）・「#1310 D 案・HZ-010：…」（2件。1366×768 で右の端まで送っても、先頭の行・同じ読みの行・11行目（長い日は、氏名が長く取り違えの印が2つある行）の3行で、選んだ行の患者ID・氏名・カナと「選択中」が見える）・「#1310 D 案・V-05：…」（1366×660 の短い日で、選んだ行の高さの変わりが 2px 以下）。
- 予約一覧の器への載せ替え（#823）：受付一覧と同じ形で、患者ID・氏名（取り違えの印を含む）・カナの列を左に、状態の列を右の端に留める。選んだ行は予約IDで持ち、帯に患者ID・氏名（カナ）・生年月日（年齢）・性別と予約を出す。読み直しで選んでいた予約がなくなったら、別の行を自動で選ばない。日付・担当医・一覧の種類を変えて読めなかったときは、見出し・列・日付・担当医を、残っている行のものにそろえる。送信中に窓を閉じて別の患者を選んだ後に応答が届いても、選んだ患者・開いている窓・選び直した日付を変えない。確かめている試験：画面の試験 `web/src/appointments/appointmentFrame.acceptance.test.tsx` の「HZ-010・画面の設計④：横に送るとき、…」「HZ-010・画面の設計⑤：読み直しで選んでいた予約が一覧からなくなったら、…」「UI-3-10：帯の1つの文に、…」「【回帰】HZ-010：読み直しで並びが変わっても、…」「【回帰】HZ-010：ほかの行を選んでいるときにダブルクリックすると、…」「【回帰】HZ-010・UI-6-1：日付を続けて変え、…」「【回帰】HZ-010・HZ-201・UI-3-10（順番を変えても成り立つ。種 …）：…」、`web/src/appointments/appointmentFrame.impl.test.tsx` の「#823 別の一覧の読み込みに失敗したとき、残っている行と見出し・日付・担当医が食い違わない（…）」の「［次の日］に失敗」「日付を打って Enter で失敗（…）」「担当医を選んで失敗」「［表示する］（予約日を過ぎて未処理）に失敗」「…［日ごとの一覧に戻る］に失敗したら、…」と、「#823 送信中に窓を閉じ、応答が後から届いても、選んだ患者・開いている窓・選び直した日付は変わらない（HZ-010・HZ-201）」の13件、通し試験 `web/e2e/appointment-frame.e2e.ts` の「#823・HZ-010・HZ-201：… 状態の文字は、患者の列（患者ID〜性別）を覆わずに右の端で全部読めるか、…」「#823・HZ-010・UI-2-6：1366×660 で、↓で一覧の下の端まで行を移っても…」「【回帰】#823・HZ-010：日付を変えて読み込む間に帯のボタンを押しても、…」
- 対応待ちの一覧と取消の知らせ（#950）：`web/src/labFollowUps/lf1List.acceptance.test.tsx` の「FS-4・HZ-010・HZ-570 同じ読みの P1・P1′ の行に、それぞれの行の患者ID・生年月日・同じ読みの印と、その行の対応・結果・指示が出る（ほかの行と組み替えない）」。サーバーの行の組は HZ-570 の「対応一覧API」。
- 検査結果（LR）と結果への対応（LF2）の見出しの行（#1415 の PR A）：一覧の行ではないが、見出しの患者ID・氏名と、下の検査の値・指示が別の患者の組になりうる。対策：見出しは開いている患者から出し、別の患者の応答は「読み込めませんでした」にして中身を出さない。確かめている試験：`web/src/shell/labFrame.acceptance.test.tsx` の、応答が別の患者のものの場合（「指示の並びの応答が別の患者のもの（FS-1）」「指示の詳細の応答が別の患者のもの（FS-1）」「失敗（応答が別の患者のもの（LS-1））：…」。見出しは開いている患者のまま、別の患者の指示・HbA1c の値が出ない）と、乱数の順の試験（HZ-006 の #1415 の行）。2人は氏名と読みが同じなので、見出しの違いは患者ID で確かめている。
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導始め「NG-U1・HZ-010（結び付けられる依頼の読み）…」・「NG-U2・HZ-532 依頼が2件ある患者で…」（同じ読みの患者の依頼が出ない）、指導読み「NG-U9（NU1）…」、指導診察「NG-U1・HZ-007・HZ-010（別の患者）…」、指導の通し「HZ-010・HZ-007…」、指導画面API `NG17_the_encounter_of_the_records_list_has_only_the_six_fields_of_the_encounter_in_the_path_and_the_dietitian_can_read_it`・`NG18_encounters_are_this_patients_from_fourteen_days_ago_to_today_without_cancelled_ones_newest_first`・`NG18_other_requests_count_the_unaccepted_and_the_cancelled_ones_by_their_own_conditions_without_ids_or_content`・`NG19_the_age_and_the_same_kana_mark_of_an_unread_row_are_those_of_its_own_patient`・`NG22_NG21_an_unacknowledged_voiding_of_an_earlier_encounters_request_is_on_the_card_or_at_least_in_the_timeline`、指導書きかけAPI `NG23_my_open_drafts_are_all_of_mine_of_this_patient_oldest_saved_first_and_nothing_of_another_patient_or_a_colleague`・`NG23_NG24_NG21_order_seed1126_drafts_and_states_stay_with_their_patient_and_writer_in_any_order_of_operations`
- 継続管理の一覧（#825。PR #1349）：列の見出しを上に留めたので、表の下まで送って ↑ で戻ると、選んだ行の氏名が見出しの下に隠れ、カナの同じ隣の行と見分けにくいまま Enter で開きうる（PR #1349 の画面の確認の U1）。対策：行に見出し1行の高さぶんの余白（`scroll-margin`）を置き、↑ で戻った行を見出しの下から出す。確かめている試験：通し試験 `web/e2e/missed-lab.e2e.ts` の「#825・HZ-010（K1 で ↑ で戻る）：…」と `web/e2e/care-metrics.e2e.ts` の「#825・HZ-010（K10 で ↑ で戻る）：…」（どちらも 1366×768 と 1366×660。先頭の行まで1行ずつ戻る。余白のない版では、4件とも落ちた）。
- まだ確かめていないこと：
  - 予約一覧（#823）：実際の Windows の字体・縦のスクロールバーのある幅で、状態の列が留まるかは測っていない。ヘッドレスの Chromium では 1366 の幅で留まり、1093×614（125%）では留まらず「状態の列は右にあります」の文が出る。
  - 画面の表の側で、行と識別情報の組が崩れないことは、通しで少数の患者を見ただけ。
  - 受付一覧の左に留める列は、受付の時刻と待ちの列を留めない（横に送ると見えなくなる。受付の時刻は選んだ行の帯に出る）。
  - 受付一覧の、1366 の幅で横に送る前の位置に入らない列（#1310 で列を置き直した後。1366×768・1366×660、ヘッドレスの Chromium）：状態の列を右の端に留めているので（HZ-146・HZ-501）、診療科（氏名・カナの短い日は右側、長い日はほぼ全部）・担当医・来院の列はその下に隠れ、横に送って見る（診療科は選んだ行の帯で読める）。患者を見分ける列（患者ID・氏名と取り違えの印・カナ・生年月日・性別）と会計連携の列は隠れない（会計連携は HZ-107）。1920×1080 ではすべての列が横に送らずに入る。実際の Windows の字体での幅は測っていない。
  - 右の端に留めた状態の列が、患者を見分ける列を覆う（PR #872 の臨床安全の必須 S2）：状態の列は区画の右の端に約390px を不透明に重ねるので、区画の見える幅が減ると（行が多くて Windows の縦のスクロールバー（約17px）が出る、ブラウザを 110%〜125% に拡大する、1366 より狭い画面・半分の幅のウィンドウ）、生年月日（年齢）の列から順に、カナ・氏名（取り違えの印）の列まで覆い、同じ読みの2人を行の生年月日で見分けられなくなる。対策：共通部品の表 `Table` が、表の左の端から患者を見分ける列（`keepClear`。患者ID・氏名・カナ・生年月日・性別）の右の端までと状態の列の幅とが、区画の見える幅（縦のスクロールバーを除く `clientWidth`）に両方入るときだけ状態の列を留める。今の形で入らないときは、留めるのをやめる前に、状態の列を狭める形（印の幅を15字分にし、資格確認と保険の印も印の単位で折り返す。表の `data-sticky-end-fit="compact"`。PR #872 の画面の確認の必須 M1）で測り直し、入れば狭めて留める。狭めても入らない幅では留めず（測る前も留めない）、状態の列は横に送って見る。そのときも、本日の検査あり・会計連携の要対応の件数は見出しの行に出る。1366×768 の 100% で縦のスクロールバーが出ても留められるよう、一覧のますの左右の余白を刻み1にした。#1310 からは、会計連携の列（`preferClear`。できれば覆わせない列）も覆わずに入る形があればそれを先に選び、なければ患者を見分ける列だけを守って留める（順は、今の形で両方・狭める形で両方・今の形で患者の列だけ・狭める形で患者の列だけ・留めない）。#1310 の版で測った「生年月日・性別」の列と状態の列の間は、1366×768 で、氏名・カナの短い日が 229px（スクロールバー 17px で 212px。どちらも今の形）、氏名10字・カナ12〜13字の日が 172px（今の形。スクロールバー 17px で 260px。狭める形）。狭める形では、印の多い行が4段になる（ヘッドレスの Chromium、試験の架空のデータで測った）。確かめている試験：通し試験 `web/e2e/reception-first-view.e2e.ts` の「PR #872 S2・M2・HZ-010・HZ-146・HZ-501：…」（印の多い日（氏名・カナの短い患者だけ）で、1366×768 でスクロールバー 17px・1280×720・1280×720 でスクロールバー・1242×698 でスクロールバー（110%）・1093×614（125%）・1093×614 でスクロールバー。氏名10字・カナ12〜13字の日で、1366×768 でスクロールバー 17px（留めることを求める）・1280×720 でスクロールバー・1093×614 でスクロールバー（留めないことを求める）。短い日の 1366×768 も留めることを求める。ほかの大きさでは留めるかを問わず、どちらでも覆わないことを求める（短い日の 1093×614 は、#1310 で幅が空いて留まるようになったので、「留めない」の期待を外した）。横に送る前・「生年月日・性別」の列が左に留めた列のすぐ右に来る位置・状態の列の右の端まで送った位置・右の端の位置で、患者ID・氏名と取り違えの印・カナ・生年月日・性別のますの文字が、左の端・真ん中・右の端のどの点でも覆われていないことを、その点の要素で確かめる。スクロールバーは、区画の右と下に 17px の枠を足して見える幅を狭めて当てる）と、「PR #872 S1・M1・…」（両方の日で、1366×768・1366×660（100%・スクロールバーなし）の幅で、「生年月日・性別」の列と状態の列の間が 17px より大きい）と、`web/e2e/reception-billing-column.e2e.ts` の「【回帰】#1310 受入条件3・HZ-010・HZ-146・HZ-501：…」（11件。1280×720・1242×698・1093×614 の短い日と長い日。患者を見分ける項目がどの位置でも覆われず省略されない）。留め方の順と幅の境：`web/src/ui/Table.stickyEnd.test.tsx` の「#1310 画面の設計1節：…」（jsdom で幅を差し替える。9件）。
  - カナの折り返しと、スクロールバー1本ぶんの見込み（#965。通し点検 #957 の A-1）：カナのますは省略せず全角12字で折り返す（字は落とさない。22字は12字＋10字の2行。`width: max-content` と `max-width` で、表が狭められても1字ずつには折れない）。性別を `keepClear` に足した（上）。`Table` は、縦のスクロールバーがまだ出ていないとき、あとで出ても覆わないよう1本ぶん（見えない div で実測）を引いて、入るかを判定する。確かめている試験：通し試験 `web/e2e/reception-first-view.e2e.ts` の「#965 V-05 P-1・P-2：カナ22字・氏名10字・同じ読みの印と同一人物の疑いの印のある日（…）に、状態の列を留めたとき、全行の患者ID・氏名・カナ・生年月日・性別のますが状態のますと重ならず、カナは省略されない」（1366×768・1366×768 でスクロールバー 17px の枠・1366×660・1920×1080。全13行を項目ごとの `boundingBox` で、カナは全字が読めてますに収まることを確かめる）。見込みの部品の試験：`web/src/ui/Table.stickyEnd.test.tsx`（jsdom で幅・高さを差し替える。スクロールバーが出ていなければ1本ぶんを引いてぎりぎりの幅では留めず、出ていれば引かない。見込みの引き算を外すと落ちることを1回確かめた）。ヘッドレスの Chromium はスクロールバーを描かず見込みの幅が 0 になるので、通し試験は見込みの道を通らない。
  - 状態の列を留めない幅（S2・M1。#1310 の版で測り直した）：区画の見える幅が、患者を見分ける列（「生年月日・性別」まで）の右の端と、狭める形の状態の列の幅の和より狭いと、状態の列は横に送る前の位置に入らない。#1310 で患者を見分ける列の幅が減り、留まる幅が広がった。通し試験の日で測ると（ヘッドレスの Chromium）、留まらないのは、氏名・カナの長い日の 1093×614（125%）で縦のスクロールバー 17px があるときだけ。長い日の 1280×720・1242×698（110%。スクロールバー 17px）・1093×614（スクロールバーなし）と、短い日の 1280×720・1242×698・1093×614 では留まる。このうち試験が「留まること」を求めるのは、短い日の 1280×720 と 1242×698（スクロールバーなし）だけで、ほかは今の版で測った結果。長い日の 1242×698 でスクロールバーなしと、1024×768、留まる・留まらないの境の幅は、#1310 の後に測っていない。留めないときは、見出しの行の「状態の列の注意：N件」の右に、淡い文字で「状態の列は右にあります（横に送ると見えます）」を出す（注意の知らせの形にはしない。留まっているときは出ない）。確かめている試験：通し試験の「#965 V-05 P-3：…」（1366×768 では出ず、1093×614 で縦のスクロールバー 17px のときは出る。#1310 で、スクロールバーなしの 1093×614 では留まるようになったので、条件を替えた）と、上の「【回帰】#1310 …」（留まらないときだけ出る）。留めないときの「資格確認：確認できなかった」「要対応：記録はすべて取消」と取消のラベルは、その文があっても横に送らないと見えない（HZ-146・HZ-501）。実際の Windows の字体・スクロールバーでの幅は測っていない。
  - 状態の列を留めたために、会計連携の列が隠れる幅（#1310）：1366 より狭い幅では、患者を見分ける列と状態の列を優先し、会計連携の列（約168px）は状態の列の下に入ってよいことにした。通し試験の日で測ると、短い日の 1093×614 で 107px（スクロールバー 17px で 124px）、長い日の 1242×698（スクロールバー 17px）で 138px、長い日の 1093×614（スクロールバーなし）で 165px が隠れる。最後の条件では、会計連携の文字は横に送らないと読めない。見出しの行の補足の文で知らせる。読み違いの危険と試験は HZ-107。
  - 行が一覧の見える高さを超える大きさ（#1310、画面の設計の相談への答え2の3節）：1093×614（縦のスクロールバー 17px）で状態の列が狭める形で留まると、印が4段の行の高さが、一覧の見える高さを超える（画面の設計の測定で、見える高さ 92px に対し 99px と 101px の行が1つずつ）。最後の印は縦に約 6px 送って読む。縦に送った位置で氏名が見えないと、印を別の行の患者のものと読む。確かめている試験：上の S2・M2 と「【回帰】#1310 …」の、部品 `web/e2e/support/receptionList.ts` の `expectRowsSeen`（1366 より狭い画面の高い行だけ、状態のラベルと印を1つずつ、下の端が見えるまで縦に送り、その同じ位置で患者ID と氏名の1行目が覆われていないことを求める。1366 以上の幅では、行が見える高さを超えたら落とす）。残ること：カナ・生年月日・性別が同じ位置で見えることは求めていない。会計連携の文が長い行は、文を読み終える前に氏名が上へ出る（選んだ行の帯に患者が出る）。

### HZ-011 別の医療機関の患者が、検索・候補・印の相手に出る

- 起こりうること：複数の医療機関を1つのシステムで扱うときに、医療機関Aの職員が、Bの同じ読み・生年月日の患者を検索や登録の候補で見る、またはBの患者を印の相手に指す。
- 害：別の医療機関の患者を自院の患者と取り違える。情報が漏れる。
- 対策：REQ-203 の4、REQ-209 の7、REQ-703、NFR-015（行単位のセキュリティと照会の共通フィルタ。ADR-0004）。別の医療機関の患者は「存在しない」と同じ応答にする。
- 確かめている試験：API安全 `ISO_reads_other_tenants_patients_are_invisible_to_open_search_candidates_review_counts_and_the_links_list`・`ISO_writes_correction_acknowledgement_link_and_removal_through_other_tenants_ids_give_404_and_change_nothing`・`ISO_a_request_id_used_in_another_tenant_does_not_return_that_tenants_patient`／API記録 `REQ209_7_a_patient_of_another_tenant_cannot_be_the_other_side_and_the_400_equals_the_one_for_a_nonexistent_id`／分離（全エンドポイントの事例）／受付API `ISO_another_clinics_user_cannot_read_or_write_an_encounter_and_the_answer_equals_that_of_a_nonexistent_id`・`ISO_two_clinics_with_the_same_patient_number_and_same_day_do_not_see_each_others_same_day_conflict`／受付DB `row_level_security_hides_reception_rows_without_a_tenant_and_from_another_tenant_and_refuses_foreign_writes`・`an_encounter_cannot_point_at_a_department_of_another_tenant`／受付遷移 `ISO_another_clinic_cannot_lock_an_encounter_so_it_cannot_be_moved`／分離（受付）（受付の6つの口。#244）
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV7_another_clinics_visit_is_404_…`・`PV15_*`（続きの位置に別の医療機関の受付を渡しても、同じ 400）／分離の目録 `tests/Zero.Api.Tests/TenantIsolation/RecordsCases.cs` の `previous-visits`
- 確かめている試験（#245）：記録API `ISO_another_clinics_physician_cannot_read_create_save_or_finalize_and_the_answer_equals_that_of_a_nonexistent_id`／記録DB `row_level_security_hides_records_rows_without_a_tenant_and_from_another_tenant_and_refuses_foreign_writes`・`a_version_or_draft_cannot_point_at_a_record_of_another_patient_or_another_record`
- 確かめている試験（#534。PR #874）：`tests/Zero.Api.Tests/Orders/Issue534PendingListAcceptanceTests.cs` の `LV19_another_tenants_reports_reviews_and_notices_never_appear_and_review_ack_and_reads_across_tenants_are_404`・`LV19_another_tenants_blocked_correction_notice_marked_row_and_count_never_appear_and_acking_its_real_rejection_is_404_and_writes_nothing`、`LV11_one_tenants_setting_never_applies_to_another_tenants_pending_list_or_settings_list`（`Issue534HighlightSettingTests.cs`）／分離（`TenantIsolation/OrdersCases.cs` に #534 の口を足した）
- 確かめている試験（#1199）：`tests/Zero.Api.Tests/Orders/Issue1199RepeatedUnlinkNoticeAcceptanceTests.cs` の `The_second_undo_in_one_clinic_is_told_only_to_the_doctor_of_that_clinic`（2つの医療機関に同じ受付番号の報告があり、同じ順で取り消しても、2回目の取消の知らせは互いに出ず、別の医療機関からの既読は 404 で何も書かない）
- 確かめている試験（過去の記録と写す元の一覧の受診の日。#1397）：`tests/Zero.Api.Tests/Orders/Issue1397HistoryVisitDateAcceptanceTests.cs` の `VD9_*`（別の医療機関の医師がその患者の過去の記録を読むと 404 で、本文は存在しない患者と同じ）／`Issue1397CopySourceVisitDateAcceptanceTests.cs` の `CS5_*`（別の医療機関の医師がその受付の写す元を読むと 404 で、処方の ID を返さない）
- まだ確かめていないこと：特になし（M3 で足すエンドポイントは、そのつど分離の事例を足す）。書き出し・取り込み（#274）の経路で他の医療機関のデータが混ざる危険は HZ-302 に書いた。

### HZ-012 他の医療機関に書き出した姓・名が、院内で表示している氏名と違う形で渡り、受け手が取り違える

- 起こりうること：JP-CLINS（電子カルテ情報共有サービスの仕様）の形などで他の医療機関に患者を書き出すとき（M4、#307）、または独自の公開形式で書き出して取り込むとき（#274）に、姓・名の分け目（#330、ADR-0029）から作った姓（family）・名（given）が、院内の帯2や一覧に出る1つの文字列の氏名と違う形で渡る。次の3つの形がある。
  - (a) 分け目の境の誤り：3語以上の氏名で、医事職員が境を1語ずれた位置に入れる（架空の例：`架空　太郎　次郎` を姓 `架空　太郎`・名 `次郎` と分けるべきところを、姓 `架空`・名 `太郎　次郎` と分けた）。1つの文字列とは食い違わないので DB の制約では止まらない。
  - (b) 姓と名の入れ替わり：名・姓の順で登録した英字の氏名（架空の `Taro　Kakuu`）に、そのままの順で分け目を入れる（姓 `Taro`・名 `Kakuu`）。変換の部品の不具合で family と given を逆に入れる。
  - (c) 空白の変換の誤り：JP-CLINS の書き出しで全角空白を半角に直す（規則 R1113）ときに、部品の中の空白を直し忘れる・消す・2つにする。独自の公開形式の書き出しで誤って半角に直す（保存の形のまま書く決まりに反する）。FHIR からの取り込みで半角を全角1つにそろえずに比べ、合っている氏名を拒む・食い違う氏名を通す。
- 害：受け手の医療機関で、氏名を姓・名で照合・検索・並べる仕組みが別の人に当てる、または同じ人を見つけられずに別人として扱う。紹介状・検査結果・処方の情報が別の患者に結び付く、またはアレルギーなどの情報が本人の記録に届かない。院内の表示は1つの文字列のままなので、ZERO の側では誤りに気づきにくい。
- 対策：
  - 1つの文字列を正本のまま残し、分け目は「姓＋全角空白＋名＝1つの文字列」（カナも同じ）を DB の CHECK で守る。分け目から渡る姓・名をつなぐと必ず表示している氏名になる（ADR-0029、`patient-name-parts.md` 3節の D・4節）。表示・検索・重複の確かめ・`PatientBanner` は1つの文字列だけを使う。
  - 書き出しも移行も分け目を推し量って保存しない。分け目のない患者は JP-CLINS の形で書き出さずに「姓・名が分かれていない」と患者番号で知らせる（同 6節）。
  - 分け目の変化は識別情報の訂正として理由が要り、版と確かめ待ちの一覧に残る（同 5節、REQ-208 の2・5）。
  - 空白の変換は JP-CLINS の変換の中だけで行い、独自の公開形式は保存の形のまま書く。取り込みは「つなぐと一致」を確かめ、合わなければ何も書かずに拒む（同 6節・7節、`tenant-export.md` 5節）。
- 確かめている試験：未作成（T-1・#274 の実装で結び付ける）。置く予定：T-1 の DB の試験（4つの一部だけ・つなぐと不一致・空の部分・前後の空白を CHECK で拒み、CHECK を1つずつ外すと落ちる）、英字・3語・分け目なしの氏名の登録、独自の公開形式の往復で4項目が一致すること（`patient-name-parts.md` 10節）。JP_Patient_eCS の検証で分け目のある患者の氏名の誤りが0件・分け目のない患者が書き出されず知らせられることは #307 で置く（同 11節）。
  #307 の実装の PR で置いた試験（`tests/Zero.Api.Tests/FhirApi/Interchange/`。`fhir-interchange.md` 9.1 の T-P6・T-L1・T-L2）：(b) の変換の部品の入れ替わりは `Issue307PatientAcceptanceTests.AC5_T_P6_names_with_parts_put_family_and_given_in_place_without_swapping`（往復変換）と `Issue307JpClinsAndValidationAcceptanceTests.AC5_T_L1_jp_clins_patient_uses_half_width_spaces_and_family_given_in_place`（JP-CLINS 向け）が、書き出した `family`・`given` を試験の中で書いた姓・名の文字列と直接比べる（3語の氏名と英字の氏名。変換で `family` と `given` を入れ替えると両方が落ちることを壊して確かめた。往復の読み直しは「姓＋全角空白＋名＝1つの文字列」を確かめるので、入れ替えは読み直しでも拒まれる）。(c) の空白は、JP-CLINS 向けの半角への変換を同じ T-L1 が部品ごとに（半角1つ・全角が残らない・2つにならない）、往復変換で全角のまま書くことと読み直しで空白をそろえないことを `AC5_T_P6_names_without_parts_are_written_as_text_only_with_full_width_spaces_kept`・`AC5_T_P6_reader_does_not_normalize_half_width_spaces_in_round_trip` が確かめる。分け目のない患者を JP-CLINS 向けに書き出さないことは `AC5_T_L2_patient_without_name_parts_is_not_written_for_jp_clins_and_reports_name_parts_missing`。JP_Patient_eCS のプロファイルでの検証そのものは #73 で行う（`fhir-interchange.md` 5.5）。分け目の列はまだ DB にないので、これらは読み直した写しに分け目を差し込んで変換を直接呼ぶ。
- まだ確かめていないこと：
  - (a) の境の誤りと、(b) のうち職員が名・姓の順のまま分け目を入れた入れ替わりは、1つの文字列と食い違わないので、制約でも試験でも防げない（対策の限界。`patient-name-parts.md` 8節、ADR-0029 の影響）。院内の表示は変わらないので職員は見て気づけない。分け目を入れるときに姓・名を並べて見せる（T-2 の受入条件）ことと、確かめ待ちの一覧で別の職員が見ることだけが守り。英字の氏名を窓口でどちらの順で入れるかの決まりは T-2 で決める。
  - (b) のうち変換の部品が family と given を逆に入れる不具合、(c) の空白の変換の誤りは、#307 の変換の試験で置く（まだない）。置く予定：`fhir-interchange.md` 9.1 の T-P6・T-L1。書き出した JSON の `family`・`given`・`text` を、試験の中で書いた架空の患者の分け目（3語・英字の氏名を含む）の期待値の文字列と直接比べ、`family` と `given` を入れ替えると落ちることを壊して確かめる（同 9.1 の (f)）。往復の比べ（同 T-C1、書き出しの中の読み直し）は、書き出しと読み直しが同じ対応表で誤ると打ち消し合うので、この不具合の対策に数えない。往復の読み直しは半角空白を全角にそろえずに比べる（同 8節）。
  - 分け目を入れる運用（全員か、JP-CLINS に出す患者だけか）は、JP-CLINS への接続を目標にするかのオーナーの判断を待つ（`patient-name-parts.md` 12節）。
  - 名・姓の順の英字の氏名に分け目を入れると読みの鍵が変わり重複の候補に当たらなくなる危険は HZ-003 に、古い画面からの訂正で分け目が外れる危険は HZ-009 に書いた。

---

### HZ-013 別の患者に保険を記録する・直す・取り消す

- 起こりうること：別の患者を開いたまま（または2つのタブで）保険を記録・直す・取り消す・確かめを記録する。画面の誤りで、ある患者のパスに別の患者の保険の件・版の ID を送る（#90、`docs/specs/insurance.md` 5.1・6.2節）。
- 害：別の人の保険で請求・処方箋が出る。他人の被保険者番号が別の患者の記録に入る（個人情報の漏れ）。
- 対策：書き込みの本文の `patientId` をパスの患者と照らし、違えば 409 `patient-mismatch` で何も書かず、拒否の記録と試みた操作の監査（結果「拒否」）を残す。件・版の ID がパスの患者のものでなければ 404。版の表は件の表へ（患者・種類を含む）複合の外部キーで結び、確かめの記録・確かめ終わりも患者を含む外部キーで結ぶ。取り消しは版として残る。公開の読みの口 `IPatientInsuranceDirectory` は患者と組でしか引けない。画面は患者の切り替えの共通の仕組み（#224、HZ-006・007）を使う（画面は後続のチケット）。
- 確かめている試験：`tests/Zero.Api.Tests/Patients/Insurance/Issue90InsuranceTests.cs` の `Issue90_HZ013_別の患者の本文で保険を記録すると409で何も書かない`（記録・直す・取り消す・確かめの4つの口で 409・行数が変わらない・拒否の監査が1件ずつ）、`Issue90_HZ013_別の患者の件や版をパスの患者で指すと404でどちらの患者の版も増えない`、`Issue90_公開の読みの口は患者と組で引き別の患者の件や版は無いと返す`、`Issue90_REQ207_5_DBの制約が種類に合わない列や前の版とのつながりの誤りや作成の版への確かめ終わりを拒む`（件と違う患者・種類の版を外部キーで拒む）。
- 対策（画面。#90、`insurance.md` 13.6節）：節I（保険・資格確認）の書き込みのパスと本文の患者は、画面Cを開いた回の値だけから取り、件・版の ID は押した行が持つ値から取る。入力の段とダイアログの見出しに対象の患者の氏名と患者IDを出す。読み・書き込みの応答は、頼んだ回が今の回と同じときだけ当て、読みの応答の患者が違えば捨てる。409 `patient-mismatch` では入力を読むだけで残し、患者を推し量って送り直す操作を置かない。保存していない入力があるまま別の患者を開くときは知らせ、切り替えたら入力を捨てる。
- 確かめている試験（画面。#90）：`web/e2e/insurance-mixups.e2e.ts` の `HZ-013（13.6 の1）：2つのタブで古いタブから記録・資格確認・直す・取り消すを送ると表示中の患者にだけ入り別の患者の保険は変わらない`、`HZ-013（13.6 の2）：本文の患者をずらして実際のサーバーに送ると409の文が出て入力が読むだけで残りどちらの患者にも書かれない`（どちらも実際のサーバーに送る通し試験）。画面の試験 `web/src/shell/Workspace.issue90.test.tsx` の `Issue90_HZ013_2つのタブで古いタブから書くと表示中の患者にだけ入り別の患者は変わらない`・`Issue90_HZ013_本文の患者がずれると409の文が出て入力が読むだけで残る（画面の側。偽のサーバーに本文を書き換えて送る）`・`Issue90_HZ007_前の患者の保険の読みが別の患者を開いた後に届いても節Iに出さない`・`Issue90_HZ006_読みの応答の患者が要求の患者と違えば捨てて「保険を読み込めませんでした」にする`・`Issue90_UI38_入力の段に入力があるまま別の患者を開こうとしたら知らせ切り替えたら入力を捨てて新しい患者に引き継がない`、`web/src/shell/Workspace.issue90.impl.test.tsx` の `Issue90_HZ013_件がその患者のものでない404では「対象の保険が見つかりませんでした」と出して読み直し入力を残す`・`Issue90_REQ208_5_HZ014_HZ013_画面Gに別の患者の保険の行が混ざっても行の患者を開きその患者の節Iのその版の行にフォーカスし別の患者の保険を読まない`。
- 確かめている試験（処方箋の側。#541。HZ-564）：処方箋保険 `PS24_a_retracted_insurance_is_not_printed_until_another_choice_is_made`
- まだ確かめていないこと：受付で別の患者の保険を選ぶ危険は HZ-143（M3-01、#530）。別の患者の保険で処方箋が出る危険は HZ-564（#541）。

### HZ-014 保険を直した・取り消したのに、レセコンの保険を直し忘れる

- 起こりうること：ZERO で保険の番号・期間を直した、または取り消したのに、レセコン（ORCA）の側の保険を直さない（#90、`docs/specs/insurance.md` 4.4・5.7節。REQ-208 の5）。
- 害：請求の誤り・返戻。資格のない保険で受診させる。
- 対策：直した版・取り消した版は、確かめ終わりの記録ができるまで、基本情報の訂正と同じ確かめ待ちの一覧と件数に `kind: insurance` で出る（一覧は番号を返さない）。確かめ終われるのは書く権限（`insurance.record`）のある医事職員だけ。新しく記録した件は一覧に載せない（新しい保険をレセコンに入れたかは、組合せの対応（INS-2）で分かる）。
- 確かめている試験：`Issue90_REQ208_5_保険を直すと確かめ待ちに載り確かめ終えると消える`、`Issue90_REQ208_5_確かめ待ちを読める職種はみな保険を読めるので保険の行を足しても見られない職員に出ない`（権限の包含）、`Issue90_REQ208_5_確かめ待ちの保険の行は件の種類を持ち番号は持たない`（画面Gの「保険（主保険）」「保険（公費）」。13.12 の要望1）。
- 対策（画面。#90、`insurance.md` 13.4・13.8・13.9節）：節Iに、確かめ待ちの版（訂正・取消）を件の中に1版1行で出し、取り消した件も前の訂正の版が残る間は「取り消した保険」に出し続ける（どの順に確かめ終えても、残った版を節Iで確かめ終われる）。確かめ終わりは押した行の版の `versionId` に送る。画面Cの見出しの下に確かめ待ちの版の数の知らせを出す。画面G（確かめ待ちの一覧）は保険の行を「対象」の列と項目名で描き分け、知らない `kind` の行も落とさず、行から開くと節Iのその版の行にフォーカスを移す。
- 確かめている試験（画面。#90）：`web/src/shell/Workspace.issue90.test.tsx` の `Issue90_REQ208_5_HZ014_` で始まる6件（1版1行・知らせの数、その版の versionId で送り行と知らせが消える、確かめ待ちの版が2つある件で前の版から記録すると後の版の行が残る、画面Gの描き分け、画面Gの行から開いてその版の行にフォーカス）、`web/src/shell/Workspace.issue90.impl.test.tsx` の `Issue90_REQ208_5_HZ014_K-I4は今の版でない版の確かめでは今の版がどれかを添え書きする`・`Issue90_REQ208_5_HZ014_画面GはinsuranceKindがあれば保険（主保険）・保険（公費）と出しなければ保険とだけ出す`。
- 対策（#611、`insurance.md` 9節）：レセコンの組合せ番号と、そのとき見ていた保険の件・版の組を会計連携に対応づけて持つ。対応の表は変えず、読むときに今の版と比べ、組の中の件が直された・取り消されたら対応を `stale` とし、会計連携の確かめ待ちの一覧（`GET /api/billing/insurance-link-reviews`）に `link-stale` で出す。レセコンの患者番号の対応がある患者の有効な件で、どの対応にも入っていないものは `not-linked` で出す（新しい保険のレセコンへの入れ忘れ）。職員が今の版で対応づけ直すと消える。書くときは件・版がその患者の今の版で取り消されていないこと、位置と種類が合うことを確かめ、本文の患者とパスの患者が違えば 409 で何も書かない。一覧は患者ID・件のID・理由だけを返す。
- 確かめている試験（#611）：`Issue611_HZ014_correcting_a_linked_insurance_marks_the_link_stale_and_lists_it_as_awaiting_confirmation`・`Issue611_HZ014_retracting_a_linked_insurance_marks_the_link_stale_and_lists_it`・`Issue611_HZ014_linking_again_with_the_current_versions_clears_the_awaiting_confirmation`・`Issue611_HZ014_an_active_insurance_in_no_combination_is_listed_as_not_linked_but_a_retracted_one_is_not`・`Issue611_HZ014_a_correction_racing_with_the_link_never_leaves_a_current_mark_on_an_old_version`・`Issue611_HZ014_in_any_order_of_recording_linking_correcting_and_retracting_the_review_list_matches_what_the_receipt_side_would_miss`（種を固定した乱数の順番）・`Issue611_HZ014_a_version_that_is_no_longer_current_a_retracted_insurance_or_a_wrong_kind_for_the_position_is_refused_and_nothing_is_written`。
- 処方箋の側（#541）：直した・取り消した保険のまま処方箋が出る危険は HZ-564 で扱う。確かめている試験：処方箋保険 `PS24_a_corrected_insurance_must_be_selected_again_and_the_document_then_carries_the_new_number`
- まだ確かめていないこと：来院の送信に組合せ番号を載せ、古い対応・対応のない保険では送らないこと（REQ-501 の5。`billing-link-m3.md` 11節の2。送信に組合せ番号を載せるチケットで）。レセコンから組合せの一覧を受け取って照らすこと（`matched`。M4）。保険と対応の表は #612 で書き出し・取り込みの範囲に入った（`tenant-export.md` 19節。取り込みで欠ける・別の患者に結び付く危険は HZ-314）。

### HZ-015 患者を選ぶ一覧で、職員が選んでいない行が選ばれた形で出て、別の患者を開く

- 起こりうること：看護師が2行目の患者の予診の途中で再読み込みする（または、ログインし直す、一覧へ戻る、選んだ受付が一覧から消える）。画面が先頭の行を選び、既定の操作（［予診を開く］など）が、同じ姓・同じ性別の別の患者を指す。直前の患者のつもりで押す、または Enter を続ける（#1363）。
- 起こりうること（受付一覧のほか。#1409）：患者を探す（2件以上の結果の先頭の行）・予約一覧（今の時刻に一番近い予約の行）・レセコンの受付（先頭の行）・訂正の確かめ待ち（先頭の行）でも、画面の側が行を選んでいた。同じ読みの2人が並ぶ一覧や、レセコンの受付の日付の欄で Enter を続けると、職員が選んでいない患者が開く。レセコンの受付では、照らし合わせる画面から戻った最初の読みが失敗し、読み直すと、開いていた受付でなく先頭の患者が選ばれた。
- 起こりうること（待つ間の打ち直し。#1476）：患者を探すで、応答を待つ間に欄を打ち直しても、前の条件の1件の行へフォーカスが移った。打ち直した条件で探すつもりの Enter で、前の条件の患者が開く。レセコンの受付・予約一覧の日付の欄でも、続きを打っている欄から一覧の区画へフォーカスが移った（行ではないので患者は開かない）。
- 害：別の患者に予診・記録・会計連携の操作をする。医師は、別の患者の値を読んで判断しうる。
- 対策（#1363。`experience-design.md` 5.3、`visit-flow.md` 14.3・14.11）：画面の側から行を選ばない。選ばれた形で出るのは、職員が選んだ受付と、開いていた受付（受付から開いた画面から戻ったとき。左の列に「この受付」が出ていれば、それと同じ受付。［次の予約を取る］などで患者だけを開いていたときは、その操作をした行の受付）だけ。開いていた受付が分からない・一覧にないときは、先頭の行も選ばず、帯に「受付を選んでいません。…」「選んだ受付は一覧にありません。…」を出し、操作のボタンを出さない。一覧の読み直しを待つ間に職員が行を選んだら、応答が届いても、前の行へ選びもフォーカスも戻さない。フォーカスは一覧の区画に置き、Enter では何も開かない。直前の患者・受付は、保存領域・URL・履歴に残さない（`web-shell.md` 2.2）。
- 対策（#1409。`experience-design.md` 5.3、`patients-ui.md` 4.1・4.9、`appointments.md` 13.15、`billing-link-m3-ui.md` 3節）：上の4つの一覧でも、画面の側から行を選ばない。
  - 選んでいない間は、帯に「〇〇を選んでいません。一覧の行を選んでください。」だけを出し、操作のボタンを出さない。帯は選んだ後と同じ高さを取り、選んだときに一覧が縮んで、押した行が帯の下に隠れないようにする。
  - フォーカスは一覧の区画に置く。区画での Enter では何も開かず、↓ か Tab で先頭の行に入って初めて選ばれる。待つ間に職員が別の欄へ移っていたら、奪わない。訂正の確かめ待ちは、開いてもフォーカスを移さない（前からの動き）。
  - 日付・担当医・表示を変えたとき、2件以上の結果に探し直したときは、前に選んでいた行も残さない。
  - レセコンの受付は、照らし合わせる画面から戻った最初の読みが失敗しても、開いていた受付を覚えておき、読み直せたときにその受付だけを選び直す。一覧になければ選ばず、日付を変えたら忘れる。
  - 例外：患者を探すの結果が1件だけのときは、条件に合うただ1人なので、その行を選ぶ。自動では開かず、開くのは次の Enter。
- 対策（#1476。`patients-ui.md` 4.1、`appointments.md` 13.15、`billing-link-m3-ui.md` 3節）：応答が届いたとき、今の欄の内容が、頼んだときの内容と違えば（打ち直した）、結果へフォーカスを移さない。患者を探すでは、1件でも行を選ばず、帯に［患者を開く］を出さない（今の条件に合うただ1人とは言えないため）。比べるのは打った回数でなく内容で、元の条件へ戻した場合と、画面が自分でひらがなをカタカナへ直した場合は、打ち直しに数えない。照合できなかった結果の［受付番号で報告を開く］は、打ち直すと前の答えを捨てる（前からの動き）。
- 確かめている試験：画面 `web/src/reception/selectedRow.acceptance.test.tsx` の「#1363 受入条件3（3節の7）：…」（職種ごとに開いた直後、業務画面を作り直した後、失効の後のログイン、読み込みの間にフォーカスを動かした場合）・「#1363 受入条件3（3節の8）：…」（開いていた受付だけが選ばれる、受付を通らずに患者を開いた後・患者を閉じた後は選ばない）・「#1363 受入条件3（3節の9）：…」（戻ったとき・［一覧を読み直す］で受付が消えた場合）・「#1363 受入条件3・4（3節の10）：…」・「#1363：どの順番で操作しても、…（乱数の種を固定）」のまとまり、`web/src/reception/selectedRow.impl.test.tsx` の「#1363・HZ-015：15秒ごとの自動の読み直しで、…」・「#1363・HZ-015：一覧へ戻ったときに選ばれるのは、…」のまとまり、`web/src/reception/reception.issue819.test.tsx` の「#1363・HZ-015：取り消した後の読み直しを待つ間に職員が別の行を選んだら、…」（確かめたのは、受付の取消の後の読み直しの場面）、`web/src/documents/documentsLeaveSite.test.tsx` の「#1363・HZ-015 文書の一覧から受付一覧へ戻る」（会計連携から文書の一覧へ移った後）／通し試験 `web/e2e/leave-site.e2e.ts` の「#1363 3節の7・10（看護師・医師・医事職員、1366×768・1366×660）：…」（本物のブラウザの再読み込みの後、同じ姓・同じ性別の2人のどちらも選ばれておらず、Enter では何も開かない）。
- 確かめている試験（#1409）：
  - 画面 `web/src/shell/unchosenRow.acceptance.test.tsx`（偽のサーバー。同じ読みの2人を含む4人）：
    - 「#1409 受入条件2・3・HZ-015：… は、画面の側から行を選ばない」（レセコンの受付・予約一覧・訂正の確かめ待ち・処方箋の対応待ち。開いた直後、読み直し・0件・失敗の後、選んだ行が消えた後に、どの行も選ばれず、帯に患者も操作もなく、Enter を3回続けても患者が開かない。職員が選んだ行は、並びが替わっても同じ患者のまま）。
    - 「#1409 受入条件2・HZ-015・HZ-001：… の日付の欄」（レセコンの受付・予約一覧。日付の欄の Enter と、［日付を変える］［前の日］などのボタンの後）・「#1409 受入条件3・HZ-015・HZ-001：予約一覧の、日付のほかの選び直し」（担当医の絞り込み・［日ごとの一覧に戻る］）。
    - 「#1409 受入条件2：レセコンの受付を開いた直後（HZ-015・HZ-001）」（先頭の行の種類3つ。フォーカスは一覧の区画で、↓ で先頭の行に入って初めて選ばれる。読み込みの間に動かしたフォーカスを奪わない）・「#1409 申し送り・HZ-015・HZ-001：照らし合わせる画面から、レセコンの受付へ戻る」（戻った読みの失敗3つ。受付が消えていた・別の日に変えた場合）・「#1409・HZ-015・HZ-001：どの順番で操作しても、…（乱数の種を固定）」（レセコンの受付。種3つ）。
    - 「#1409 受入条件3・HZ-001・HZ-015：患者を探す」（中身は HZ-001）。
  - 画面 `web/src/patients/reviewsSelection.impl.test.tsx` の「#1409・HZ-015：選んでいた訂正が一覧から消えたら選びを外し、…」（次の読み直しで同じ訂正が戻っても、選び直さない）、`web/src/ui/ListArea.test.tsx` の「#1409・HZ-015：一覧の区画 ListArea」の3件（区画へフォーカスを移すのは求めたときだけ。↓ で行に入る。Enter では行へ移らない）。
  - 通し試験 `web/e2e/unchosen-row.e2e.ts` の3件「#1409・HZ-015・HZ-001（レセコンの受付）：…」「#1409・HZ-001（患者を探す）：…」「#1409・HZ-015（予約一覧・訂正の確かめ待ち）：…」（本物のブラウザ。患者を探すは 1366×768、ほかは 1366×660・1366×768・1920×1080。Enter を4回続けても画面が変わらず、患者を開く要求が出ない。患者を探すのほかは、見えている一番下の行を押しても、選んだ行が帯の下に隠れない）。
- 確かめている試験（#1476）：
  - 画面 `web/src/patients/retypedSearch.acceptance.test.tsx`（応答は試験が手で返す。同じ読みの2人を含む4人）：
    - 「#1476 受入条件1・HZ-015・HZ-001：患者を探すで、応答を待つ間に打ち直した」（患者ID・カナ・生年月日・電話番号の打ち直し、欄を空にした、別の欄に足した、［探す］へ戻った、フォーカスが body にある、前の条件の結果が4件。フォーカスが結果へ移らず、Enter を続けても患者を開く要求が出ない）。
    - 「#1476 受入条件2・#1409：…」（打ち直していなければ1件の行へ進める。全角の数字・先頭の 0・ひらがな・元の条件へ戻した場合を含む）。
    - 「#1476 受入条件3・HZ-015：… の日付の欄で Enter を押し、一覧を待つ」（レセコンの受付・予約一覧）。
    - 「#1476・HZ-015・HZ-001：どの順番で打つ・探す・応答が届くをしても、…（乱数の種を固定）」（種3つ）。
  - 画面 `web/src/patients/retypedSearch.impl.test.tsx` の「#1476・HZ-015・HZ-001：待つ間に打ち直した後に届いた、前の条件の1件」の2件（患者を探すで、選ばれた形にならず、帯に［患者を開く］が出ない。レセコンの受付へ戻った読みを待つ間に打ち直したら、開いていた受付の行へ移らない）、`web/src/labMatching/labUnmatched.acceptance.test.tsx` の「【回帰】#1476 受入条件3：応答を待つ間に受付番号を打ち直したら、…」。
  - 通し試験 `web/e2e/unchosen-row.e2e.ts` の「#1476・HZ-015・HZ-001（患者を探す）：…」（本物のサーバーの応答を遅らせ、同じ氏名・同じ読みの2人の番号で打ち直す。1366×768）・「#1476・HZ-015（レセコンの受付・予約一覧）：…」（レセコンの受付の一覧は差し替え。1366×768）。
- まだ確かめていないこと：
  - 応答が届いた後に打ち始めた場合は防げない（#1476）。1件の結果ならフォーカスは行に移っているので、打った文字は欄に入らず、続けての Enter でその患者が開く（残る危険。開いた後は帯2で見分ける。HZ-002）。
  - 職員が自分で隣の行を選ぶ誤りは防げない（帯の患者の見分けに頼る。HZ-001）。
  - 患者を探すの結果が1件だけのとき、Enter を続けて押すと、行の氏名・生年月日を読まずにその患者が開く（残る危険。条件の入れ誤りで別の患者が1件だけ出た場合も同じ。開いた後は帯2で見分ける。HZ-002）。
  - 次の一覧は、コードを読んで、画面の側から行を選ばないと判断しただけで、動かして確かめていない：同一人物の疑いの一覧（行を選ぶ形でない）、処方の訂正の下書き、照合できなかった結果、検査結果の確かめ待ち、結果への対応の一覧、次回の目安・予約なし、栄養指導の一覧・未読、継続管理の対応候補と集計から開いた作業（戻ったときに、開いていた作業だけを選ぶ）。
  - この患者の処方箋、患者ごとの結果への対応、取消した記録から書き直すときの候補（`web/src/records/CorrectionParts.tsx`）は、今も先頭の行を選ぶ。診察画面の栄養指導の記録（`web/src/nutritionRecords/NutritionReferenceTab.tsx`）は、画面の側から1件を開く（取消の確かめ待ち、未読、いちばん新しいものの順）。どれもコードを読んだ判断。開いている患者1人の中の一覧なので別の患者は開かないが、同じ患者の別の処方箋・別の結果・別の記録を選んだつもりで押す・読む誤りは、ここでは扱っていない。
  - 最も長い氏名の行を選んだとき（患者を探す・レセコンの受付・訂正の確かめ待ち）：識別の文が折り返すと、選ぶ前に取った高さより帯が高くなり、一覧の下の端の行が帯の下に隠れうる。確かめたのは短い氏名だけ。
  - レセコンの受付・予約一覧・訂正の確かめ待ちの通し試験は、一覧の応答を差し替えている。本物のサーバーの応答で Enter を続けて押す試験は、患者を探すだけ。

## 受付・診療録・会計連携の流れ（HZ-101〜199）

M2.5 の一本の流れ（`docs/specs/visit-flow.md`、#243）の設計で書き始めた。試験は #244〜#247 で作る。#244（受付）の試験は HZ-101・105・108・109 に書き入れた。括弧の中は、試験の方針（`visit-flow.md` 11.1）で置く予定の試験。作ったチケットが試験の名前を書き入れる。HZ-111 は M3 で作る機能の行で、M2.5 では対策も試験も置かない。

### HZ-101 診察画面が別の患者・別の受付のまま、記録を保存・確定する

- 起こりうること：医師が2つのタブで別々の受付を開き、片方の下書きをもう片方の患者・受付に保存・確定する。または古い画面から、別の受付の記録に書く。
- 害：別人の診療録に所見や計画が残る。別人の受付が「診察終了」になる。
- 対策：REQ-301 の1、NFR-027 の3・4。記録の書き込みはすべて本文に `patientId`・`encounterId` を持ち、サーバーが記録・受付の患者と照らして 409 `record-context-mismatch`（`visit-flow.md` 6.2・6.3・7節）。DB は版・下書きを記録と患者の組の外部キーで結ぶ（5.2）。下書き（`records.record_draft`）の `patient_id`・`record_id`・`version_number`・`tenant_id` は、表の所有者が作る `BEFORE UPDATE` のトリガーで書き換えを拒み、`zero_app` からは外せない（`visit-flow.md` 5節の共通の決まり。PR #251 の security の必須1）。受付の状態（`reception.encounter_state`）の `tenant_id`・`encounter_id` も同じ形で守る。
- 確かめている試験：受付DB `app_connection_cannot_rewrite_the_identifying_columns_of_the_state_row_and_the_row_stays`・`app_connection_cannot_disable_the_trigger_cannot_turn_off_triggers_by_session_setting_and_the_trigger_is_enabled`（受付の状態の行の守る列。#244 の PR で、トリガーを作らない移行に変えると両方が落ちることを確かめた）／受付API `REQ301_1_start_with_a_patient_that_does_not_belong_to_the_encounter_is_409_and_nothing_changes`・`REQ103_5_cancel_with_a_different_patient_in_the_body_is_409_context_mismatch_and_changes_nothing`（受付の書き込みの本文の患者の照らし合わせ。#244）
- 確かめている試験（#245）：記録API `NFR027_a_body_that_names_another_patient_or_encounter_is_409_record_context_mismatch_and_nothing_is_written`・`NFR027_a_body_that_names_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_can_be_finalized`・`NFR027_a_save_or_finalize_without_the_patient_or_encounter_in_the_body_is_400_and_writes_nothing`／記録DB `app_connection_cannot_rewrite_the_identifying_columns_of_a_draft_and_the_row_stays`・`the_owner_connection_cannot_swap_the_draft_to_another_record_by_removing_the_other_row_first`・`app_connection_cannot_disable_the_trigger_cannot_turn_off_triggers_by_session_setting_and_the_trigger_is_enabled`・`a_version_or_draft_cannot_point_at_a_record_of_another_patient_or_another_record`／診察画面 `HZ-101：受付の患者が帯2の患者と違えば、4欄を出さない`・`NFR-027：保存が 409 record-context-mismatch なら、入力を残したまま読むだけにし、自動の保存も止める`／記録API（実装）`the_soap_text_does_not_reach_the_logs_or_the_answers_on_refused_and_failed_paths`（409 `record-context-mismatch` の応答とログに SOAP の文・氏名が出ない）
- 確かめている試験（#309）：通し試験（本物のブラウザ、1366×768）`web/e2e/record-mixups.e2e.ts` `NFR-027 の4・HZ-101：2つのタブで別の患者の受付を開き、片方で保存・確定しても、もう片方の患者の記録に書かれず、開いていない受付は確定されない`（保存・確定の要求が別の患者・受付を名指しすると 409 で断られ画面は読むだけになる／どちらの患者の記録にも書かれない／正しい確定は開いた受付だけ／もう片方のタブの受付は診察中のまま。サーバーの患者・受付の照らし合わせを外した作業コピーで落ちることを確かめた）
- 確かめている試験（確定の窓の患者。#821。略号は HZ-104 の #821 の行）：通し（処方面）「#821 V-07・HZ-101…」の4件（記録の確定の窓と処方の確定の窓。それぞれ 1366×660・1366×768。最も長い氏名で、窓の氏名・患者ID・生年月日と、確定・［やめる］のボタンが、開いた直後・内容を最後まで送った後・確定を送っている間・結果が分からない間の4つの時点で見える）。見えることだけで、別の患者への書き込みを断ることは上の試験が受け持つ。
- 確かめている試験（検査結果への対応。#1026）：画面 `web/src/labFollowUps/patientSide.acceptance.test.tsx`「HZ-571・HZ-101 ［受診時に説明したと記録する］を出す条件」の節（診察画面で開いた、今日の、取消でない受付からだけ出す。検査結果の画面・別の日・取消された受付では出さない）。API `Issue1026FollowUpReadAuditTests` の `With_the_access_reason_setting_both_reads_of_a_patient_without_a_visit_today_need_a_reason_and_return_nothing_without_it`（今日の受付がない患者の対応の並びと詳細は、開く理由がないと 403 で中身を返さない）。
- 対策と確かめている試験（前の日の受付。#1071、`prescriptions-ui.md` 14.9・14.19 の6・6a）：訂正の下書きの一覧から、前の日の受付の診察画面を開けるようになった。見出し・参照の面・次回の目安に「本日」と出ると、今日の受付のつもりで前の日の受付に書く。診療日が今日でなければ、日付と「本日ではありません」を出し、「本日」を「受付日」に替える。画面 `prescriptionCorrections.impl.test.tsx`「訂正の下書きの一覧から開いた前の日の受付を「本日」と書かず、…」（診察画面の全部の文に「本日」が残らないこと）。
- 起こりうること・対策（「本日」の札から受付を開く。#1302、`patient-today-encounters.md` 7.4・9.2）：同じ患者の本日の受付が2件あるとき、隣の行の受付を開いて、その受付に書く。患者と受付の組は正しいので、サーバーは止めない。対策：押した行の受付を、開いている患者のまま開き、ほかの受付の画面を捨てる。行に受付時刻・診療科・担当医・状態を出し、ボタンの読み上げの説明に時刻・診療科・状態を結ぶ。開いただけでは状態を進めない。画面の側からどの受付も勧めず、受付一覧の行も選ばない。
- 確かめている試験（#1302）：本日受付開き「TE-15・HZ-101：…」の3つ（押した行の受付が開き、書き込みを送らない。前に開いた受付の画面が、同じ種類でも別の種類でも残らない）・「TE-15：保存していない入力があれば…」・「TE-28：…」の2つ（受付一覧で選ばれるのは、職員が開いた・選んだ受付だけ）・「TE-29（%s）：…」（ボタンは職種の既定と［受付一覧で見る］だけで、どれも主な操作の形でない）。
- 残る危険（#1302）：同じ患者の別の受付を職員が選び間違えることは、ソフトでは止められない。行の表示を見て気づくことに頼る。
- まだ確かめていないこと：画面の側の守り（開いている患者の表示）は #88。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：見出しに受付の日時を出し、本日でなければ「（本日の受付ではありません）」と書く。取り違えの 409 は HZ-008 の行と同じ。確かめている試験：Write「見出しの受付に日付と「（本日の受付ではありません）」が出る…」と、HZ-008 の行の2つの組。

### HZ-102 共用の端末で、前の医師の下書きに別の医師が書き足す・確定する

- 起こりうること：ロックの後に別の医師が認証し、前の医師の書きかけの下書きにそのまま書き足して確定する。
- 害：書き手と確定者が食い違い、誰の判断の記録か分からなくなる（真正性）。
- 対策：NFR-012 の3、REQ-320 の1。保存・確定でサーバーが下書きの作成者と今の職員を照らし、違えば 403 `not-draft-author`（`visit-flow.md` 6.2・6.3）。版の表は `CHECK (finalized_by = author)`（5.2）。下書きの `author` は、表の所有者が作る `BEFORE UPDATE` のトリガーで書き換えを拒み（`visit-flow.md` 5節の共通の決まり）、アプリの不具合で作成者が今の職員に書き換わって照らしがすり抜けることを防ぐ。他人の下書きの中身は返さない（7.2）。
- 画面の側の対策（#185）：帯1に今の利用者の氏名と職種を出す（UI-2-2）。帯1の「ロック」「ログアウト」（UI-2-3）。ロックで業務画面ごと消し、別の利用者には画面を引き継がない（NFR-012 の3、HZ-006）。前の医師の書きかけに気づかずに書き足す場面の手がかりになる。止めるのはサーバーの照らし（上）で、画面の側は気づくための補助。
- 確かめている試験：
  - 画面の側（#185）：帯1受入「UI-2-2：帯1に氏名と、セッションの職種の名前（日本語）が出る」「UI-2-3：「ロック」を押すと POST /api/auth/lock を呼び、業務画面を消してロック画面を出す」「UI-2-3：「ログアウト」を押すと POST /api/auth/logout を呼んでからログイン画面を出し、業務画面は残らない」／土台「ロック画面で『別の利用者でログインする』を選ぶと、前の利用者の業務画面を出さずにログイン画面になる（NFR-012 の3）」。共用の端末の全体の試験は HZ-112 に並べる。
  - サーバーの照らし（#245）：記録API `NFR012_3_a_second_physician_cannot_save_or_finalize_the_first_physicians_draft_and_the_denial_is_recorded`・`a_second_physician_reusing_the_first_physicians_request_id_is_still_refused_and_gets_no_version`・`the_list_shows_only_the_own_draft_text_and_the_name_of_the_other_author_and_finalized_versions_to_both_physicians`／記録DB `app_connection_cannot_rewrite_the_identifying_columns_of_a_draft_and_the_row_stays`（`author` を含む）・`app_connection_cannot_disable_the_trigger_cannot_turn_off_triggers_by_session_setting_and_the_trigger_is_enabled`・`a_version_finalized_by_someone_other_than_the_author_is_refused_by_the_database_in_this_stage`・`the_owner_connection_cannot_swap_the_draft_to_another_record_by_removing_the_other_row_first`／記録API（実装）`the_soap_text_does_not_reach_the_logs_or_the_answers_on_refused_and_failed_paths`（作成者でない医師の 403 の応答とログに SOAP の文が出ない）
- 起こりうること・対策（#1173）：医師Aの保存の応答が遅れている間にロックし、同じ端末で医師Bがログインすると、画面が消えた後に届いた「破棄済み」の応答を受けて、医師Aの文を医師Bの下書きとして新しい記録に作りうる。対策：画面が消えた後は、新しい記録を作らない（`record-corrections.md` 16.6）。確かめている試験：`web/src/records/discardRewrite.impl.test.tsx` の「#1173 画面が消えた後（ロックなど）に届いた「破棄済み」（HZ-102）」（確かめを外すと落ちる。この試験は画面を消すところまでで、別の医師のログインは挟まない。ログインが替わった後の守りは、下の #1287 の行）。
- 起こりうること・対策（#1201。PR #1221 のセキュリティの指摘）：前の保存の終わりを待っていた保存・破棄や、応答の後の記録の読み直しが、ロックで画面が消えた後に動き出し、同じ端末で次にログインした医師の名前の書き込み・閲覧として送られうる。対策：待った後に画面が残っているかを確かめ、消えていたら送らない（`record-corrections.md` 16.6）。確かめている試験：`web/src/records/draftNumbers.impl.test.tsx` の「HZ-102：画面が消えた後（ロックなど）に届いた応答で、次にログインした人の名前の操作・閲覧を送らない（#1201。…）」のまとまり（順番を待っていた保存、［訂正する］の後の読み直し、保存・確定の応答の後の読み直し、保存を待っていた破棄。確かめを外すと落ちる）。偽のサーバーの画面の試験で、画面を消してから応答を返す。別の医師のログインは挟まない（ログインが替わった後の守りは、次の行）。
- 対策（#1287。同じタブで利用者が替わったとき。`session-user-match.md` 4.3、ADR-0067）：上の #1173・#1201 の画面の側の確かめに加えて、1回のページの読み込みを1人の利用者（医療機関を含む）にだけ結び付ける。別の利用者のログインが成功したら、業務画面を描かずにページを読み込み直す。読み込み直すまでに前の医師の処理の続きが動いても、要求に付く申告（`X-Zero-Screen-User`）は前の医師のままなので、サーバーが 401 `session-user-mismatch` で断る（HZ-112 の SM-H1）。確かめている試験：`web/src/auth/sessionUserMatch.acceptance.test.tsx` の「SU-14（#1287）：1回のページの読み込みは、1人の利用者にだけ結び付く」のまとまり（読み込み直しを何もしない関数に差し替え、ログアウトの後のログインとロック画面の再認証のそれぞれで、読み込み直しを1回だけ頼むこと、業務画面を描かないこと、その後に送る要求の申告が前の利用者のままであることを見る。診察画面の保存・破棄そのものは動かしていない）。壊して確かめた（PR #1329）：読み込み直しを呼ばない、結び付きを後の利用者に書き換える、ログアウトで結び付きを消す、の3つとも、SU-14 が落ちる。補助の通し試験 `web/e2e/session-user-match-impl.e2e.ts`「SU-18（補助。1つのタブ・ロックを通る道だけ）・HZ-102：…」（医師Aの保存の応答を止め、次の保存を待たせたままロックし、医師Bがログインした後に応答を届けても、Bの名前の書き込みが送られず、Aの下書きが残る）は、#1201 の画面の側の確かめだけでも止まるので、この対策の根拠にはしない。
- 確かめている試験（#309。#1287 で期待を変えた。前の医師の残ったタブからの操作だけ）：通し試験（本物のブラウザ、1366×768）`web/e2e/record-mixups.e2e.ts` `NFR-012 の3・HZ-102（前の医師の残ったタブからの操作だけ。作成者の照らし 403 not-draft-author は API の試験と SU-19）：医師Aが下書きを書いたままロックし、医師Bが認証した後は、残っていたAのタブの保存・確定が断られ（401 session-user-mismatch）、ログイン画面で終わり、Aの下書きは変わらず版もできない`（Aが保存した後に帯1の［ロック］→別の利用者でログイン→医師Bが認証。Bの画面にAの中身は出ない。Aの画面が残った2つのタブからの保存と確定は、画面の利用者とセッションの利用者の照合で 401 になり、ログイン画面と知らせで終わる。Bのタブは使い続けられる。Aの下書きは版の番号も中身も変わらず、確定した版もできない。管理者の職種の変更の操作で dev-nurse を一時的に医師にし、試験の最後に必ず看護師に戻す）。利用者の照合が先に断るので、この通し試験は、作成者の照らし（403 `not-draft-author`）の根拠にはならない。作成者の照らしは、サーバーを上の記録API `NFR012_3_a_second_physician_cannot_save_or_finalize_the_first_physicians_draft_and_the_denial_is_recorded` が、断られた画面の扱いを `web/src/records/exam.test.tsx` の「SU-19（#1287。HZ-102）：下書きの保存・確定が 403 not-draft-author で断られると、記録の欄が読むだけになる」（保存・確定の2件。偽のサーバー。書いた文は残り、自動の保存も止まる）が確かめる。
- 確かめている試験（#1521。確定の答えを待つ間に画面が消えた）：`web/src/records/examOutcomeUnknown.acceptance.test.tsx`「確かめ直しの答えを待つ間に画面が消えた（ロックなど）：…」、`web/src/records/examOutcomeUnknown.impl.test.tsx`「%sの答え（200）を待つ間に画面が消えた（ロックなど）：…」の組（最初の確定・確かめ直し。文書の件数の読み直しも含め、続きの要求を送らない）。
- まだ確かめていないこと：
  - 最初の保存で、「記録を作る」の応答を待つ間に画面が消えても、画面の側は確かめずに、続けて下書きの保存を送る（`web/src/records/ExamScreen.tsx` の `saveDraftNow`。#1521 より前からある形で、コードを読んで分かった。動かして確かめていない。試験もない）。別の利用者がログインした後なら、要求の申告は前の利用者のままなので #1287 の照合（上の対策の行）で断られ、作成者の照らしもある想定だが、この道を通した確かめはない。
  - 記録の画面で、ロックの前に下書きとして保存すること（HZ-110、NFR-012 の4）。#245 の診察画面は、画面を移るとき・ログアウトのときは先に下書きを保存するが、手動のロック・自動のロックの前には保存しない（保存していない入力は捨てる。`web-shell.md` 2.0節、PR #263 の臨床安全の推奨1）。対策そのものを作っていない（試験がないのではない）。#247 に任せていたが #247 にも PR #302 にも入らなかったので、#312 に付け替えた。

### HZ-103 確定した記録が後から書き換わる

- 起こりうること：アプリの不具合や、実行用のDBの利用者からの直接の UPDATE・DELETE で、確定した版の中身が変わる。
- 害：診療の判断の根拠が知られずに変わる。
- 対策：REQ-320 の3、ADR-0024。確定した版を別の表に置き、`zero_app` に INSERT・SELECT だけを与える。起動時の確かめで UPDATE・DELETE などの権限が付いていれば止める（`visit-flow.md` 5.2）。
- 確かめている試験（#245）：記録API `REQ320_3_after_finalizing_save_is_409_and_no_route_can_change_or_delete_the_finalized_version`／記録DB `REQ320_3_app_connection_cannot_update_delete_or_truncate_the_finalized_version_or_the_record_and_cannot_delete_drafts`・`REQ320_3_app_connection_may_insert_and_select_the_finalized_tables_and_may_not_do_more`／実装の試験 `REQ320_3_the_records_append_only_tables_are_checked_at_startup_and_match_the_finalized_tables_of_the_gate_rules`（起動時の確かめ・関門の性格の一覧との突き合わせ。関門のファイルに記録の表を載せるまで落ちる）
- 確かめている試験（#421、確定した処方。REQ-404 の2）：処方DB `REQ404_2_the_app_role_cannot_update_delete_or_truncate_finalized_prescription_rows`・`REQ404_2_the_app_role_has_no_update_delete_or_truncate_privilege_on_the_append_only_tables_and_no_write_privilege_on_the_masters`・`REQ404_2_the_app_role_cannot_add_a_line_to_a_content_already_named_by_a_draft_or_a_finalized_version`・`REQ404_2_the_app_role_cannot_add_a_timing_dose_to_a_line_whose_content_is_already_named_by_a_draft_or_a_finalized_version`（中身を別の表に分けたので、指されている中身への INSERT もトリガー `ZR003` で拒む。`prescriptions.md` 5.3）・`REQ404_2_a_version_without_the_supersedes_and_reason_pair_of_the_record_versions_is_refused_by_a_check`（訂正の理由も前の版もない2つ目の「今の確定版」を拒む）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC13_another_physician_can_correct_the_reason_is_saved_with_the_draft_and_the_first_version_does_not_change`／Database `DOC10_HZ103_the_rows_of_a_finalized_version_cannot_be_updated_deleted_truncated_or_added_to_even_by_the_owner`・`DOC13_while_a_draft_is_alive_the_database_refuses_another_attempt_and_the_next_version_and_a_correction_without_a_reason`・`DOC14_R1_the_database_refuses_to_change_or_finalize_a_discarded_draft_and_to_add_to_or_cancel_what_must_not_be`／Finalize `DOC10_finalizing_a_revision_the_physician_did_not_see_is_a_409_and_a_finalized_document_cannot_be_saved_or_finalized_again`・`DOC14_R1_a_draft_discarded_by_another_physician_cannot_be_saved_copied_into_or_finalized_from_an_open_screen`／OrderIndependence `DOC29_HZ103_HZ583_HZ584_inserted_values_stay_with_their_patient_and_finalized_versions_never_change_in_any_order_without_printing_and_handover`／Database `DOC26_every_table_is_row_secured_and_the_app_can_do_no_more_than_the_design_table`／ReviewFix `DOC11_HZ103_a_draft_read_while_it_is_being_saved_returns_the_contents_and_the_revision_of_the_same_save`。
- まだ確かめていないこと：DB の所有者・管理者による変更の検出は要約値（REQ-320 の4、T-25）で、M2.5 では作らない。書き出し・取り込み（#274）の経路で確定した記録が書き換わる危険は HZ-304 に書いた。
- 対策（#422、訂正・取消。`docs/specs/record-corrections.md` 5・6節、ADR-0037）：訂正は新しい版の行で、古い版は書き換えない（REQ-321 の1・2）。版は一つ前の版だけを置き換えられる（版の番号まで含めた複合の外部キー）。訂正の理由は空・空白だけ（全角の空白を含む）では確定できない（アプリ 400 `correction-reason-required` と DB の CHECK。今までの CHECK が全角の空白を通していたのも直した）。取消は追記だけの表 `records.record_voiding` で、版の中身を変えない。取消の後に版・下書きを足すこと、最新でない版の取消、訂正の途中の取消、破棄・確定した下書きの書き換え、確定した下書きの破棄は、所有者のトリガー（SQLSTATE `ZR002`、記録ごとの勧告ロック）が拒む。下書き・版・取消の書き手は記録の書き手に複合の外部キーで縛る。
- 確かめている試験（#422）：訂正受入 `HZ103_REQ321_1_2_4_a_correction_makes_version_2_the_old_version_row_is_unchanged_and_who_when_why_are_kept`・`HZ103_REQ321_3_a_correction_with_an_empty_or_blank_reason_is_400_and_no_version_is_added`・`HZ103_REQ321_5_another_physician_cannot_start_a_correction_and_nothing_is_written_but_the_denial`・`HZ103_REQ326_a_correction_based_on_a_version_that_is_no_longer_latest_is_409_version_not_latest`／訂正DB `HZ103_REQ321_3_a_correction_version_with_a_blank_or_too_long_reason_is_refused_by_the_check`・`HZ103_REQ321_2_a_version_can_supersede_only_the_previous_version_of_the_same_record`・`HZ103_HZ108_after_a_voiding_no_version_or_draft_can_be_added_to_the_record`・`HZ103_HZ105_a_discarded_draft_cannot_be_updated_a_finalized_draft_cannot_be_rewritten_or_discarded`・`HZ103_concurrent_voiding_then_version_insert_the_version_waits_and_is_refused`・`HZ103_REQ320_3_the_new_tables_allow_only_select_and_insert_to_the_app_and_have_forced_row_security`／順番 `HZ101_HZ103_HZ105_HZ108_invariants_hold_for_a_random_order_of_corrections_voids_discards_and_rewrites`（種 422・4220・42200）／書き出し `HZ103_an_export_with_a_version_added_after_the_voiding_is_refused_by_the_trigger`
- 追記の移行（#658 で確かめた）：行の入った記録の表に追記の移行を当てても、前からある記録・版・下書き・破棄・取消の値は変わらない。確かめている試験：追記移行 `The_addendum_migration_leaves_existing_records_versions_drafts_voidings_and_discards_unchanged`（試験用の少ない行。件数の多い DB では確かめていない）。
- 版の引用（#535、`record-quotations.md` 5.1）：確定した版の引用の行は、所有者でも書き換え・削除・TRUNCATE できず、既にある版に後から引用を足せない（トリガー `record_version_quotation_append_only`・`record_version_quotation_seal`）。確定・破棄した下書きの引用も足せず、外せない（`record_draft_quotation_guard`。9.1 の (a) を選んだので、取り込みのためにこの守りを外していない）。確かめている試験：`tests/Zero.Api.Tests/Records/Issue535*` の `QT05_HZ103_*`（5本）、`QT08_QT16_HZ103_a_finalized_quote_keeps_its_copy_and_every_reading_shows_the_state_of_the_source`、順番の試験 `QT15_HZ103_HZ133_HZ528_the_quotes_stay_with_their_patient_and_finalized_quotes_never_change_in_any_order`。
- 確定した文書の版（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：対策（`documents.md` 5.1・5.2・5.5）：確定した版・その欄・差し込みの写し・取消・印刷・交付の表には INSERT・SELECT だけを与え、確定した版に後から行を足させない（子を先に、版を最後に書く封）。訂正は新しい版で、理由がなければ確定できない。版の中身の要約値（`content_sha256`）を持つ。様式の版も書き換えず、版を足しても前の文書は変わらない。確かめている試験：確定した版・訂正・順番は上の A・B の試験、様式の版は Template `DOC01_a_new_template_version_does_not_change_finalized_documents_or_open_drafts_and_the_correction_keeps_the_old_template_version`。印刷・交付（#550 の C）は PrintDatabase `DOC26_HZ103_print_and_handover_rows_are_append_only_even_for_the_owner_and_no_row_is_visible_to_another_clinic`（行の UPDATE・DELETE・TRUNCATE が、所有者の接続でも通らない）／PrintOrder `DOC29_K2_a_document_leaves_the_clinic_only_when_every_condition_holds_at_that_moment_in_any_order_of_operations_without_copied_goals`（印刷・交付を混ぜた順番でも、確定した版の中身と要約値が変わらない）。
- 確かめている試験（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：刷った事実の行は追記だけ：RecordPrintDatabase `DOC38_HZ103_the_rows_can_only_be_added_by_the_app_and_are_invisible_to_and_not_writable_as_another_clinic`／RecordPrintRule `DOC38_HZ528_even_the_owner_cannot_change_or_remove_the_rows`。
- 対策と確かめている試験（処方を後の日に訂正したとき。#1397）：訂正しても、版ごとの確定した人と日時は版の一覧に残り、第1版の中身は変わらない。画面は、受診の日と確定の日時を別の所に出す。`tests/Zero.Api.Tests/Orders/Issue1397HistoryVisitDateAcceptanceTests.cs` の `VD3_*`（28日後の訂正）／写す元の一覧と写した後の文は `web/src/prescriptions/copySourceVisit.test.tsx`、過去の記録の見出しと「確定」の文は `web/src/records/historyVisit.test.tsx`。

### HZ-104 二度押しや結果の分からない確定で、版が2つできる・違う内容が確定する

- 起こりうること：通信の途絶で確定の結果が分からず、医師が内容を直して確定し直す。または2つのタブから同じ下書きを確定する。
- 害：同じ診察の記録が2つの版で食い違う。医師が見ていない内容が確定する。
- 対策：REQ-320 の5、NFR-022。冪等キーと `UNIQUE (tenant_id, record_id, version_number)`、`expectedRevision` の照合。確定した版に、確定したときの下書きの `revision`（`finalized_from_revision`）を残し、送り直しの照らしはこの書き換えられない値で行う（`visit-flow.md` 5.2・6.2）。結果が分からないときは同じキーでの送り直しだけを許す（14節の前提）。記録の作成（`POST /api/encounters/{encounterId}/records`）も `requestId` を持ち、同じ職員の同じ `requestId` の送り直しは、同じ受付・患者・種類なら1回目の記録を 200 で返し（`open-draft-exists` にならない）、違えば 409 `request-id-reused`（`visit-flow.md` 6.3）。結果の分からない作成を送り直しても記録は1つのまま。
- 確かめている試験（#245）：記録API `REQ320_5_finalize_twice_with_the_same_request_id_returns_the_same_version_and_adds_nothing`・`REQ320_5_finalize_sent_at_the_same_time_with_the_same_request_id_makes_one_version_and_both_succeed`・`REQ320_5_finalize_with_different_request_ids_at_the_same_time_makes_one_version_and_the_other_is_409`・`REQ320_5_a_second_finalize_with_a_new_request_id_is_409_and_the_same_request_id_with_another_revision_is_request_id_reused`・`a_stale_revision_is_409_on_save_and_on_finalize_and_nothing_is_overwritten_or_finalized`・`create_with_the_same_request_id_returns_the_first_record_and_other_cases_are_refused`・`stopped_midway_when_only_the_encounter_transition_cannot_be_written_the_version_is_not_left_either`／記録DB `a_second_version_1_and_a_reused_finalize_request_id_are_refused_by_unique_constraints`・`two_drafts_cannot_share_the_same_create_request_id_of_the_same_author`／診察画面 `HZ-104：確定の結果が分からないときは、同じ requestId・同じ revision で送り直す操作だけを出し、4欄は読むだけのまま`・`HZ-104：409 draft-revision-conflict なら、保存されている内容とこの画面の入力を並べ…`／記録API `a_second_physician_reusing_the_first_physicians_request_id_is_still_refused_and_gets_no_version`（別の医師が同じ冪等キーを使い回しても、前の医師の版を返さない）
- 起こりうること・対策（確定の 403 と、検査の指示の取消・作成の 5xx。#1508。`visit-flow.md` 14.7・`lab-orders-ui.md` 7節）：確定が 403 で断られたのに確定したと思う。検査の指示の取消・作成が 5xx のとき、サーバーでは終わっていることがあるのに「取消できませんでした」「作れませんでした」と出し、医師が理由を書き直して取消す・同じ指示を2つ作る。対策：確定の 403 は「記録は確定していません。…」と書く（結果が分からない後の確かめ直しの 403 では書かない）。取消・作成の 5xx は「確かめられませんでした」とし、同じ `requestId` で確かめ直し、窓を閉じた後と作成の後は一覧を読み直して今の状態を出す。
- 確かめている試験（同）：`web/src/records/examFailures.acceptance.test.tsx`「#1508 受入条件3：記録の確定が 403」のまとまり、`web/src/labOrders/labOutcomeUnknown.acceptance.test.tsx` の2つのまとまり（取消・作成。同じ `requestId` で送ること、読み直しの失敗を含む）。まだ確かめていないこと：記録の確定が 503 のほかの 5xx のときは、今も「確定できませんでした」と言い切る（#1508 の範囲の外。#1521 で直す）。
- 確かめている試験（#309）：通し試験（本物のブラウザ、1366×768）`web/e2e/record-mixups.e2e.ts` `REQ-320 の5・HZ-104：確定の要求がサーバーに届いて応答だけ落ちたとき、同じ requestId・同じ revision での送り直しだけが出て、送り直しても版は1つのまま`（`route.abort('connectionreset')` で応答だけ落とす。サーバーでは確定済みで、画面は送り直す操作だけを出し4欄は読むだけ。送り直しは同じ requestId・同じ revision で、同じ版を返し、版は1つのまま。送り直しの requestId を変えた作業コピーで落ちることを確かめた）
- まだ確かめていないこと：2つのタブから同じ下書きを同時に確定する通し（API の `REQ320_5_finalize_with_different_request_ids_at_the_same_time_makes_one_version_and_the_other_is_409` が確かめている）。
- 起こりうること・対策（確定の結果が分からないのに、言い切る。#1521。`visit-flow.md` 14.7）：確定はサーバーで終わっていて応答が 500 などになると、「確定できませんでした」と出し、医師が内容を直して確定し直そうとする。確かめ直しが 403・429 などで断られると「確定していない」と読む。確かめ直しの 200 だけで「確定しました」と書くと、その後に取消・訂正された記録を今の記録と読む。確定が分からないまま離れる・文書へ移ると、確かめる操作が消える。対策：応答がない・5xx（`quotation-source-unreadable` を除く）・読めない 200 は「分からない」とし、同じ `requestId`・版・`revision` で確かめる操作だけを残す。確かめ直しでは、サーバーが同じ `requestId` を探した後の断りだけを「確定していない」とする。200 の後は記録を読み直してから、完了・取消や訂正があった・読み直せなかった、を書き分ける。離れる・ログアウトの窓（ほかに書きかけがあるとき）、［状態を戻す］、文書へ移る操作は、確定が分かっていないことを書く（後の2つは進まない）。
- 確かめている試験（#1521。略号は HZ-110 の #1521 の行）：結果受入「#1521 受入条件1・3：記録の確定が、…」「#1521 受入条件1：確かめ直して、確定していないと決まったとき…」「#1521 受入条件1：確かめ直しが 200 で、…」「#1521 受入条件1・3：操作の順番を変えても…」（種 1521・15210・15211）のまとまり、離れる受入「#1521 受入条件1・2：確定の結果が分からない間に、…」、結果実装「#1521 受入条件1・2：確定が分からない間に、処方の保存も失敗した…」、通し `web/e2e/exam-outcome-unknown.e2e.ts`「#1521 受入条件1・3（…）：確定がサーバーで終わり、応答だけ 500。…」（1366×660・1366×768）。
- まだ確かめていないこと（同）：本物の 502・504・通信の切断は起こしていない。ほかに書きかけがないときは、確定が分からないまま、確かめの窓なしで移れる（残る危険。開き直せば今の状態を読める）。
- 対策（#422、同時の訂正。REQ-321 の6・REQ-326）：1つの版に生きている下書きは1つ（試みの番号を主キーに入れ、次の試みは前の試みの破棄の行を外部キーで指す）。訂正の作成・取消・破棄は `requestId` か本文で指した版・試みで送り直しを同じ結果にする（`record-corrections.md` 6.1・6.3・6.5）。
- 確かめている試験（#422）：訂正受入 `HZ104_REQ321_6_two_corrections_started_at_the_same_time_make_one_draft_and_the_other_is_409`・`HZ104_REQ321_6_finalizing_the_same_correction_from_two_tabs_makes_one_version_and_nothing_is_overwritten`・`HZ104_REQ321_1_sending_the_same_correction_request_twice_returns_the_same_draft_and_a_reused_request_id_is_409`／取消受入 `HZ104_REQ323_1_voids_sent_at_the_same_time_make_one_voiding`・`HZ104_resending_the_discard_of_attempt_1_after_attempt_2_was_started_returns_200_and_does_not_discard_attempt_2`／訂正DB `HZ104_REQ326_a_second_attempt_cannot_be_inserted_while_the_previous_attempt_is_not_discarded`
- 対策（#547、ひな形の［入れる前に戻す］。`record-templates.md` 14.5）：確定の応答だけが届かないと、画面の文だけを戻して、サーバーに確定した所見を消したと思い込みうる。［入れる前に戻す］も［テンプレート］と同じ条件（`readOnly`）で押せない形にし、確定の結果が分からない間・衝突を解いている間は4欄を変えない。確定できた時点で控えを捨て、読み直しが終わるまで［テンプレート］も押せない。栄養指導の下書き（#1126）では、結果が分からない間は確かめの窓が閉じず、保存の衝突・もう保存できない下書きの間は2つとも押せない（`web/src/nutritionRecords/nutritionTemplate.test.tsx`「保存が衝突している間は…」）。確かめている試験：診察画面 `web/src/records/templateExam.test.tsx`「TV-4(2)：確定の結果が分からない間は…（HZ-104）」「TV-4(3)：保存が衝突して…」「TV-4：確定できて、読み直しの応答が遅れている間は…（HZ-104）」（押せない条件を外すと3件とも落ちることを確かめた）。
- 起こりうること（栄養指導の記録の画面。#1126。PR #1160 のレビュー）：管理栄養士が確定・破棄の窓を開いている間に、自分の別のタブで同じ下書きを確定・破棄していた。画面が「下書きが消えた」ことだけを見て「確定しました」「訂正をやめました。今の記録は第1版のままです」と書くと、窓で確かめた文と違う文が確定したこと・訂正が確定していることに気づかない。版を見比べるとき、前の版を今の版と読む。
- 対策（同）：「確定しました」「破棄しました」「取消にしました」は、自分の要求に 200 が返ったときだけ書く。断られたとき・結果が分からないときは、断りの符号と読み直した記録の状態の組で文を決め、確定されている内容を出して確かめさせる（`nutrition-records.md` 15.11、`web/src/nutritionRecords/conclusion.ts`）。別の画面で確定・破棄された下書きでは、破棄の操作を押せない。前の版は「訂正済み（第N版に置き換え）」の札と灰系の地で今の版と分ける（同 15.9、UI-4-2）。版を切り替えたら、版の番号を書いた札の見出しへフォーカスを移し、キーボードと読み上げでも、どの版に替わったかが分かるようにする（同 15.12。画面の確認 U8）。
- 確かめている試験（同）：指導結果「HZ-104（確定。%s。409 draft-already-finalized）…」の組（初版・訂正）・「HZ-104（確定。結果が分からない後、%s）…」の組・「HZ-104（破棄。%s。409 draft-already-finalized）…」の組・「HZ-104（確定。%s。409 draft-discarded）…」の組・「HZ-104（破棄。訂正）200 でも…」・「HZ-104（取消。409 record-already-voided）…」・「HZ-104 もう保存できない下書き…」・「HZ-104・UI-4-2 前の版を開いている間は…」（直す前の画面で、どれも落ちることを確かめた）、`web/src/nutritionRecords/nutritionFocus.test.tsx`「HZ-104 %s：中身を待つ間から札の見出しにあり…」の組（［第1版を見る］［第2版を見る］［今の版に戻る］）。
- 起こりうること（見ていない別の下書きに、保存・確定が届く。#1183。医師の記録・追記・栄養指導の記録）：タブAで第1版の下書きの確定の窓を開いたまま（または書きかけのまま）、タブBで同じ下書きを確定し、［訂正する］で理由と文を書きかける。`revision` は版・試みごとに1から数え直すので、2つの下書きの番号が偶然そろう。直す前は、サーバーが最新の下書きを `revision` だけで照らしていたため、タブAの［確定する］で第2版の書きかけが確定して「確定しました」と出た。タブAの保存（自動の保存を含む）は、訂正の書きかけを前の文で上書きし、訂正の理由も消した。訂正をやめて作り直したとき（試みだけが違う）も同じ。
- 害（同）：医師・管理栄養士が確かめていない書きかけが、確定した記録として残り、次の診療の判断に使われる。訂正の書きかけと理由が、気づかないうちに失われる。
- 対策（同。REQ-320 の5、REQ-321 の1、`visit-flow.md` 6.2・6.3・14.6・14.7、`record-corrections.md` 6.2・RC-2、`nutrition-records.md` 6.2・6.3）：
  - サーバー：保存・確定の本文で `versionNumber`・`attemptNumber` を必須にし（ない・形が違えば 400）、名指しされた下書きだけを見る。確定済みは `draft-already-finalized`、破棄済みは `draft-discarded`、なければ `draft-not-found`、`revision` 違いは `draft-revision-conflict`（どれも 409）で、何も書かず、応答に下書きの中身を入れない。同じ `requestId` の送り直しも、名指しした下書きが1回目と違えば 409 `request-id-reused`。
  - 画面：保存は開いている下書きの番号、確定は確定の窓を開いたときの対象の番号を送り、「最新」を推し量って入れ直さない。
  - 断られたとき：別の画面で確定・破棄されたことを文で知らせ、保存していなかった入力を画面に残し、別の下書きへの上書きを選ばせない。診察の画面では、入力を次の下書きの欄に入れず「保存できなかった入力」として残し、続けて打った文が次の下書きに入らないよう、フォーカスと欄の選択を移す。下書きが替わったら、どこを見ていても記録の面を理由の知らせまで送る（訂正の理由の欄まで送って下の帯のボタンを押すと、知らせが面の外に隠れ、欄の中身だけが替わって見えた。PR #1208 の画面の確認 U1）。保存を待つ間に下書きが替わったら、確定の窓を開かない。確定のボタンの2度押しの2回目では、1回目の応答が返る前でも後でも、替わった下書きの確定の窓を開かず、知らせも消さない（80〜300ms の間隔の2度押しで、見ていない第3版の窓が開いた。同 U4）。押している間に替わったときも同じ。残した入力がある間に確定の窓を開いたら、その入力がこの内容に入っていないことを窓に書く。
  - 断られた理由の知らせ（診察の画面。#1138 で足した）：読み直しを待つ間に別の操作をしても、理由の知らせを残す。残す入力がなく、押したボタンや書いていた欄が消えたときは、フォーカスを理由の知らせへ移す。確定が「既に確定」で断られたら、窓で見た文と別の画面で確定された文は違うことがあるので、「確定した内容を下で確かめてください。」と書く（`visit-flow.md` 14.6・14.7）。
- 確かめている試験（同。サーバー。どれも3種類の記録で流す）：
  - 直す前に落ちた再現（番号を送らない本文）：`Records/Issue1183ReproductionTests` の `HZ104_a_finalize_without_draft_numbers_never_finalizes_a_correction_the_window_did_not_show`・`HZ104_a_save_without_draft_numbers_never_overwrites_a_correction_or_its_reason`。
  - 別の下書きに届かない（`Records/Issue1183DraftNumbersAcceptanceTests`。保存・確定とも）：`DN1_a_window_left_open_on_version_1_cannot_save_or_finalize_the_correction_with_the_same_revision`・`DN2_a_window_left_open_on_a_discarded_attempt_cannot_save_or_finalize_the_next_attempt_with_the_same_revision`・`DN3_a_window_left_open_on_version_2_cannot_save_or_finalize_the_draft_of_version_3_and_version_2_does_not_change`・`DN4_numbers_of_a_draft_that_does_not_exist_are_409_draft_not_found_and_an_older_revision_is_still_draft_revision_conflict`。
  - 番号の誤り・送り直し・権限・二重の確定（同じファイル）：`DN5_missing_or_malformed_numbers_are_400_on_save_and_finalize_and_write_nothing`・`DN6_resending_the_same_finalize_after_a_correction_was_started_returns_the_first_version_and_never_finalizes_the_correction`・`DN7_right_numbers_do_not_open_the_draft_to_another_patient_another_author_another_role_or_another_facility`・`DN8_finalizing_the_same_draft_from_two_tabs_makes_one_version_and_the_second_is_409_draft_already_finalized`（続けて送った場合。同時には送っていない）。#1138 の PR で、DN5 に試みの番号の上限を超える値（32768・65537。桁落ちで試み1に化けない）、DN7 に、書き手でない職員がない番号を名指ししても 403 になることを足した（この2つは、実装を壊して落ちることは確かめていない）。
  - 試みだけが違う送り直し：`Records/Issue1183DraftNumbersTests` の `Resending_a_finalize_with_another_attempt_of_the_same_version_is_request_id_reused_not_the_finalized_version`。
  - 順番の入れ替え（種 1183・11830）：`Records/Issue1183OrderIndependenceTests` の `HZ104_two_tabs_never_save_or_finalize_a_draft_they_have_not_seen_in_any_order`。
- 確かめている試験（同。画面。偽のサーバー）：
  - 診察と追記 `web/src/records/draftNumbers.acceptance.test.tsx`：「%s：保存と確定の本文に、その下書きの版・試み・revision を入れる」の組・「確定の窓を開いている間に、別の画面で確定されて訂正が始まっていた（revision は同じ）：…」（それぞれ診察・追記）、「保存する前に別の画面で%s：書いた文は画面で読めるまま残り…」の組・「衝突（409 draft-revision-conflict）の読み直しで、下書きが別の版に替わっていた：…」（診察）、「保存する前に別の画面で確定されて訂正が始まっていた（revision は同じ）：…」（追記）。
  - 栄養指導 `web/src/nutritionRecords/draftNumbers.acceptance.test.tsx`：「%s：保存と確定の本文に…」の組・「確定の窓を開いている間に…」・「保存する前に別の画面で%s（revision は同じ）：…」の組。
  - 残した入力・名指しの番号（診察）と、分からない確定の後（追記）`web/src/records/draftNumbers.impl.test.tsx`：「保存できなかった入力を画面に残す（#1183）」の組・「確定の結果が分からない後の［確定されたか確かめる］は…」・「確定の窓を開いた後に、前の操作の読み直しが遅れて届いて下書きが替わっても…」・「同じ下書きが別の画面で保存されていた（食い違いの表示の間）に［破棄する］が済んだ：…」・「確定できたか分からないまま［やめる］と、別の画面で確定して訂正が始まっていた：…」。
  - 断られた理由の知らせ（診察。#1138）同じ `draftNumbers.impl.test.tsx`：「自動の保存が断られ、読み直しを待つ間に［内容を確かめて確定する］を押しても…」・「確定が「既に確定」で断られ、残す入力も次の下書きもない：…」。
- 確かめている試験（同。通し。診察の画面を本物のサーバーとブラウザの2つのタブで。1366×768）：`web/e2e/record-draft-numbers.e2e.ts`「#1183・HZ-104：別のタブで確定して訂正を書きかけた後、前のタブで書いた文は…」・「#1183・HZ-104：長い文を書いて次の欄へ移ったとき（自動の保存）に断られても…」・「#1183・HZ-104：確定の窓を開いたまま、別のタブで確定して訂正を書きかけた。…」・「#1183・HZ-104：訂正の理由まで面を送って［…］を押し、断られた（…）：…」の組（［下書きを保存する］は1366×660、［内容を確かめて訂正を確定する］は1366×768）・「#1183・HZ-104：確定のボタンの2度押し（…）：…」の組（応答が返る前・返った後・1回の押下の途中）。サーバーと画面の守りを壊すと試験が落ちることは、実装の担当が確かめた（壊した所と落ちた試験は PR #1208 の本文。サーバーの2か所は同時に壊した）。
- まだ確かめていないこと（同）：追記・栄養指導の画面を、本物のブラウザの2つのタブで操作する通しはない（画面とサーバーを別々に確かめた）。断られた直後に続けて打った文が次の下書きに入らないことは、Playwright の文字の挿入とキー入力で確かめ、OS の日本語入力の変換の途中では確かめていない。処方の保存・確定は、番号を両方省いた本文を今も最新の下書きを指すものとして受ける（HZ-136）。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：対策（`documents.md` 5.3・6節の冒頭・6.5）：作成・確定・訂正の開始・取消・破棄・確かめ・印刷・交付は `requestId` で送り直しを同じ結果にし、保存・前回の写し・確定は `expectedRevision` を照らす。同時に始めた訂正は主キーで片方が落ちる。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC13_only_the_current_version_can_be_corrected_and_simultaneous_corrections_leave_one_draft`・`DOC23_the_same_request_twice_is_the_same_result_with_one_row_and_other_contents_are_a_409`・`DOC23_creating_twice_makes_one_document_and_the_same_request_for_another_target_is_a_409`・`DOC23_a_double_click_on_finalize_makes_one_version`・`DOC23_the_second_save_and_the_second_copy_are_a_revision_conflict_and_add_nothing`。印刷・交付（#550 の C）は Handover `DOC23_the_same_request_id_with_another_content_or_document_is_a_409_for_the_print_and_the_handover`（同じ `requestId` の交付を同時に2回送っても1行）／Print `DOC23_HZ104_the_same_print_request_arriving_twice_at_the_same_time_makes_one_row_and_both_answers_are_the_same_paper`（渡すための印刷・写しの2通り。文書の受付の行のロックを先に持ち、同じ `requestId` の2つの要求が待ったところで放す。応答は 201 と 200 で、2つの紙の中身は同じ。印刷の行・番号・操作の記録は1つ）。渡すための印刷を続けて送ると同じ中身が返り、行が増えないことは、HZ-589 の Print の試験で確かめた。
- 起こりうること（予診の訂正・取消。#531、`preinterview.md` 15.11 の PI-H7）：訂正・取消の応答が届かず、看護師がもう一度記録して版が2つできる。または、届いていたのに「記録していない」と読む。
- 対策（同。`preinterview.md` 6.3・6.4・15.6）：結果が分からない間は欄を読むだけにし、同じ本文・同じ `requestId` の送り直しだけを出す。送り直しが断られても「していません」と言い切らない。別の画面で先に訂正されていたら（409 `version-not-latest`）、今の版を読み直して見せ、職員がもう一度押すまで送らない。2度押しの2回目は「もう一度押した」と数えない：中身を今の版に替えた後は、続けて押した2回目以降と、替えてから1秒以内の押しを受けない。受けなかった押しからも1秒を数え直す（およそ0.6秒おきの3回目が通っていた。同 PR の動作確認 R3）（直す前は、100〜500ms の間隔の2度押しで、見ていない第2版が取消され、第2版の値が古い画面の値に戻った。PR #1259 のレビュー）。今の版があると分かった後に記録せずに閉じたら、並びを読み直し、札に古い値を残さない。完了の知らせは、読み直した今の状態と照らしてから出す。
- 確かめている試験（同）：
  - 訂正：予診訂正受入「V-PI-11・15.6（HZ-104、PI-H7）：…」の組（応答がない・5xx・符号のない 400 の後の送り直しで第2版が1つだけ、送り直しが断られたときの文、［やめる］の後の文、その間に取消・訂正されたとき）・「V-PI-12：別の画面で先に訂正されていた…」の組、予診編集実装「訂正：言い切らない文で今の版に替わり…」・「先に訂正された今の版が、触った欄だけ入力と同じで…」。
  - 取消：予診取消受入「V-PI-11・V-PI-12・15.6（取消の側。HZ-104、PI-H7）」の組、予診編集実装「取消：まだ有効だと知らせ…」。
  - 2度押し：予診訂正受入・予診取消受入「送っている間は、…続けて2回押しても1回だけ送る」、予診編集実装「%s：描き直しの前に2回目の押しが届いても、1回だけ送る」。409 の後（同じボタンがまた押せるようになった後）は、予診編集実装「%s・%sの後：2回目（2度押しと数えられるもの・数えられないもの）では送らず、窓・入力・知らせが残る。…」の組（訂正・取消 × 最初の送信・送り直し・［もう一度読み込む］）、同「%s：受けなかった押しからも数え直す。600ミリ秒おきに何回押しても送らず…」（訂正・取消。数え直しを外すと落ちる）、通し `web/e2e/preinterview-double-press.e2e.ts`「V-PI-12・HZ-104（…）：…409 の後、同じ点に続けて届いた2回目の押しでは送られず…」の2つ（訂正・取消。それぞれ最初の送信と送り直し。1366×768、長い聞き取り）。
  - 409 の後に記録せずに閉じたときの読み直し：予診編集実装「15.6：新しい版があると分かった後に、記録せずに閉じたら、並びを読み直す（古い値を札に残さない）」のまとまり。
  - 通し（予診訂正）「V-PI-11（二重にならないことだけ。…）・PI-H7・HZ-104：…」（サーバーで処理が済んだ後に応答だけを落とす。訂正の版も取消も1つ）。
  - サーバー：`Issue531PreinterviewTests` の `PI09_only_author_corrects_with_reason_new_version_keeps_old_and_void_rules`（古い版の番号の訂正は 409。取消は、同じ `requestId` なら 200 で取消の行は1つ、違えば 409）。訂正を同じ `requestId` で送り直したときは、API の試験では見ておらず、上の通しで確かめている。
- まだ確かめていないこと（同。409 の後の2度押しの守りの限り。PR #1259 の臨床安全 R4）：
  - 前の押しから1秒を超えて間のあいた押しは、替わった中身を読んでいなくても送る（残る危険。知らせを読んで押し直したのか、読まずに押したのかは見分けられない）。
  - 指（タッチの画面）での2度押しは、画面の試験でも本物の端末でも確かめていない。
- 起こりうること（新規の予診。#531・#1362。PR #1014・#1240 の臨床安全のレビュー）：予診を記録した応答だけが届かない。看護師が記録されていないと読んで、値を直して送り直し、同じ受付に予診が2件残る（同じ受付に予診が2件あること自体は正しい使い方なので、サーバーは止めない）。2度押しの2回目が、もう1件を送る。
- 害（同）：医師が、食い違う2件のうち古い・誤ったほうの値で判断する。
- 対策（同。`preinterview.md` 6.2・15.6・15.14）：
  - 応答がない・5xx・知らない断りのとき、記録できなかったと言い切らない。欄を読むだけにし、最初の本文と `requestId` をそのまま送る［もう一度送って確かめる］だけを出す。値を直して送る操作はない。`requestId` は、記録のボタンを押すたびに新しく作る。
  - 送り直しが断られたら、並びを読み直してから、測った日時を挙げて並びで確かめるよう頼む。読み直せなければ、読み込めなかったことと［もう一度読み込む］を足す。欄に戻すのは、前の要求も記録されていないと分かる断り（測った日時などの 400、欄の形の 400 `errors`、422、409 `encounter-cancelled`）だけ。
  - 送り直しが 200 なら、その予診の今の状態を照らし、取消・訂正されていれば「予診を記録しました」でなく今の状態を知らせる。
  - 送っている間は、もう一度送らない。答えの後1秒以内の押しと続けて押した2回目は受けない（送り直しの答えの後も同じ）。
  - 送っている間と結果が分からない間は、画面の中の移動・ログアウトの前に確かめる。分からない間は、送り直せなくなると伝える文にする。
- 確かめている試験（同）：
  - 送り直し：予診記録受入「#1362 受入条件4（HZ-104）：応答だけが届かなかった後に送り直しても、予診は2件にならない」のまとまり（応答がない・5xx・知らない符号・符号のない 400、届いていなかった場合、範囲の外を確かめた後、送り直し中の二重の押し、断りの6種、欄に戻れる断りの3種、取消・訂正済みの 200、押すたびに新しい `requestId`）、通し（予診の記録）「#1362 受入条件4・HZ-104：記録がサーバーに届いて応答だけ落ちたとき、…」（本物のサーバーで1件のまま）。
  - 並びの読み直し：予診記録実装「%s：1回目が後から記録されていても、頼む文が出た時点で並びに出ている」・「%s で、並びも読み直せない：…」の組（どちらも送り直しの断りの6種）、予診記録受入「送り直しは 200 だが、並びを読み直せない：…」。欄の形の誤り：予診記録実装「%s：1回目も同じ本文で断られているので、入力を残して欄を書ける形に戻し、その欄へ移る」（聞き取り・測った日時）。
  - 2度押し：予診記録受入「#1362 画面の設計 2.3（HZ-104・HZ-132）：…」のまとまり・「描き直しの前に2回目の押しが届いても、1回だけ送る」、予診記録実装「［もう一度送って確かめる］の場所に替わって出た［予診を記録する］に当たっても送らず、…」、通し（予診の記録）「#1362・HZ-104・HZ-132（記録できた・範囲の外・結果が分からない × 150ms・600ms × ボタンの中央と左右の端）：…」。
  - 順番の入れ替え：予診記録受入「#1362（HZ-104・HZ-131）：記録・応答の途絶・送り直し・受付の移りをどの順番で行っても、…」（種 1362・13620）。
  - 離れるとき：予診記録受入「#1362 画面の設計 2.6（UI-3-8・HZ-104）：…」のまとまり。再読み込み・閉じる・戻るの確かめが、記録している間と失敗（500）の後に出ること：`web/src/shell/leaveSite.acceptance.test.tsx`「予診：記録しているあいだと、記録に失敗した後は出て、記録し終えたら出ない」。
  - 予診編集実装「新規の予診で%s：「記録できませんでした」と言い切らず、並びを読み直して確かめてもらう。届いていれば並びに出る」（応答がない・5xx）。サーバーは `Issue531PreinterviewTests` の `PI16_same_request_id_returns_same_preinterview_and_different_content_is_409`。
- まだ確かめていないこと（同）：
  - 結果が分からないまま画面を離れ、開き直して新しく書くと、2件になりうる（残る危険）。離れる窓の文と並びで気づき、誤ったほうを取消す。
  - **自動・手動のロックやセッション切れでは、離れる窓が出ない**。「分からない」ことの知らせも［もう一度送って確かめる］も欄の入力と一緒に消え、ロックを解いた看護師が並びを見ずに入れ直すと2件になる。守りは並びだけ（残る危険。`preinterview.md` 15.14。ロックで入力が消えること自体は #312）。
  - 再読み込み・閉じる・戻るの確かめの文はブラウザが決めるので、「分からない」ことは伝えられない（HZ-015）。
  - 最初の送信の結果が分からず、並びの読み直しも失敗する組は、試験がない（送り直しの断りの後は上の試験がある）。
  - 2度押しの守りはキーボードの押しを数えない。答えの後はフォーカスがボタンを離れる作りを頼みにしており、ボタンで Enter を押し続けたときの試験はない（PR #1410 の臨床安全 S4）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：起こりうること（#1306）：確定の窓を開いたまま、別の画面でその下書きが確定され、訂正の下書きが始まる。`revision` は訂正の下書きで1から数え直すので、そろうと、見ていない訂正の書きかけが保存で上書きされ、確定で確定する。確定の結果が分からない後の確かめ直しで、別の画面が違う内容で確定していたのに「確定しました」と出す。対策（6.4 の1・6.5・26.4・26.7）：保存・写し・確定は `versionNumber`・`attemptNumber`・`expectedRevision` の3つで下書きを名指し、生きている下書きと違えば 409 `no-open-draft` で何も書かない。窓は、保存の後に読み直した1つの応答だけから作り、その応答の番号で確定する。「確定しました」と書くのは自分の要求に 200 が返ったときだけで、断られたら読み直した状態（確定・破棄・下書き・分からない）で答え、確定されていればその内容を同じ画面に出す。確かめている試験：サーバー `tests/Zero.Api.Tests/Documents/Issue1306DraftNumbersTests.cs` の `HZ104_*` の全部（番号のない本文、別の下書き、ない番号、形の違う番号、訂正が始まった後の送り直し、2つのタブの乱数の順）、Finalize「…窓に出た内容と、確定される版が同じ」・「…確定の窓を開いている間に、その下書きが別の画面で変わった」・「…確定の結果が分からない間」の各組、Write「HZ-104・HZ-110 書いている間に、別の画面で確定・破棄された」の組、通し（文書）1本目（窓に出た文がそのまま確定した版になる）。
- 起こりうること・対策（書く画面の知らせと状態の札。PR #1318 の画面 U1・U4）：確定の結果が分からない間の知らせと［確定されたか確かめる］が、欄を下へ送ると見えない。窓を閉じた後に確定できたのに、面の札が「下書き 第1版」のままで、まだ直せると読む。対策（`documents.md` 27節の13・15）：知らせを欄と一緒に送らない所に置く。確定できたと分かれば診察画面へ戻って知らせ、戻れなければ札を「確定」にして下書きの形を外す。確かめている試験：`web/src/documents/documentsScreenFix.test.tsx`「HZ-104・HZ-110 U1…」・「HZ-104 U4…」の組、通し（文書）2本目（最後の欄まで送った状態）・4本目（窓を閉じた後の確定）。
- 記録の版の印刷の窓を開いている間に、別の医師がその記録を訂正・取消した（#550 の E2a。PR #1282 の臨床安全 R2）：サーバーは断らず新しい状態の紙を返すので、窓で見た状態と違う紙が出る。対策（`documents.md` 20.11）：紙の写しの枠の文を窓の状態と比べ、違えば刷った後の知らせに紙の状態をそのまま書き、渡してよいか確かめさせる。確かめている試験：`web/src/records/recordPrintState.acceptance.test.tsx`。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「HZ-589・HZ-104 DOC-V5 訂正の版の確定…」「HZ-104・HZ-110 訂正の下書き…別の医師が破棄した…」「REQ-333・HZ-104 ほかの医師の下書きの破棄…」の各組／通し `web/e2e/documents-counter.e2e.ts`「DOC-V6・V10・V11…」（印刷・交付の窓で、患者と2つのボタンが送らずに見える。1366×768・1366×660）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き）。二重の記録と、続けての押し）：Copy「2度押し：…」（応答の前と、応答の150ミリ秒後の押しで、記録は1件・印刷の画面は1回）・「REQ-331 写しの印刷の結果が分からない…」の組の「…［もう一度試す］は同じ requestId・同じ本文で送り…」／CopyMarks「REQ-331 HZ-104 続けて押した2回目で刷らない…」の組（読み直しが終わって150・600ミリ秒後の押しを受けない。印が変わった後と、409 の後）。
- 処方を作る・写す操作の結果が分からない（#1507。略号 作成受入・作成実装は `web/src/prescriptions/createUnknown.acceptance.test.tsx`・`createUnknown.impl.test.tsx`、作成文書は `web/src/documents/documentsRxUnknown.impl.test.tsx`、通し（作成）・通し（作成の見え方）は `web/e2e/prescription-create-unknown.e2e.ts`・`prescription-create-unknown-layout.e2e.ts`）：起こりうること：［この処方を写す］［新しい処方を書く］の要求はサーバーに届いて下書きができたのに、応答だけが失われる。画面が「作れませんでした」と言い切り、医師がもう一度押すと、同じ下書きが2件でき、両方を確定する。または、前からある下書きを「今作れたもの」と取り違えて、別の下書きに書き足す。
- 対策（#1507、チケットの【画面の設計】）：応答なし・5xx は「作れたか確かめられませんでした」とし、「作れなかった」と書かない。分かるまで、ほかの処方を作る・写す操作を止め、確かめ直しは最初と同じ `requestId`・同じ本文だけで送る（サーバーは同じ `requestId` の処方を、受付の状態や写す元より先に探す）。一覧から「作れた」と読むのは、自分の版1の下書きで、最初に送った時点でこの画面が見ていなかった、写した元が同じものが、ちょうど1件のときだけ。確かめ直しで「作っていない」と書くのは、サーバーが同じ `requestId` を探した後に返す断りだけ。写した元が今の写す元の一覧にないときは、薬と量を確かめるよう、その下書きのカードに注意を出す（中身と試験は HZ-140 の #1507 の行）。分からない間に画面を離れるときは、窓で知らせる。作れたと分かってからも、読み直した一覧でその下書きを開き終えるまでは、作る・写す操作を何も受けない（この間に押すと新しい `requestId` で送られ、同じ薬の下書きが2件になる。PR #1529 のコード M1）。その読み直しが別の読みに追い越されて失敗したら読み直し、それも読めなければ、処方を読み込めなかったことと「処方は作れています」を1つの知らせで書き、その中に［読み直す］を出す（文は下の #821 の行。止めたままにしない。読めたら、どれが作れた下書きかを知らせ、その見出しへフォーカスを移す）。開いた後1秒の間は、続けての押し（2度押しの2回目）を受けない。
- 確かめている試験（#1507）：作成受入「応答が失われた：…」の2組、「前から自分の下書きが開いているとき、それを「今作れた下書き」と取り違えない」の組、「二度押し」の組、「断られたときの知らせ」の組、「結果が分からない作成を、別の患者に当てない」の組（3件。対策と試験の中身は HZ-006・HZ-007 の #1507 の行）、「操作と失敗の順番を入れ替えても、…新しい作成を送らない」（種 1507・2028）／作成実装「知らせと、行に頼らない確かめ直し」・「どれを「作れた」と読むか」・「作れたと分かってから、一覧で開き終えるまで」（最初の応答で作れた・確かめ直しで作れたの両方で、一覧を待つ間に同じ操作・別の操作を押しても1件だけ。止まったままにならない）・「確かめ直しの答えごとの表示」（作れたのに一覧を読めないときの［読み直す］を含む）・「続けての押しと、待つ間に移ったフォーカス」・「一覧の読み直しも失敗したとき」・「離れる前に知らせる」の各組／作成文書（文書を書く画面へ移らず、知らせる）／通し（作成）の3件（本物のサーバー。応答だけを落とす・要求が遅れて届く）／通し（作成の見え方）の「…知らせの全文と［作れたか確かめる］が同時に見え…」の4件（1366×660・768。確かめ直しが 403 で文が増えたとき、新しい下書きが並びの先頭・最後のときを含む）と「処方を写した応答も、続く一覧の読み直しも届かないとき…」（1366×768）と「処方は作れた（201）が、続く一覧の読み直しだけが読めないとき（…）…」の4件（1366×660・768 × 通信の失敗・サーバーの 500）。
- 残る危険（#1507）：(1) 窓で移ることを選んだ、またはロック・期限切れ・ブラウザの終了で画面が消えた後、戻って同じ処方をもう一度作り、最初の要求が遅れて届くと、下書きが2件になる。(2) 結果が分からない間に、別の画面で同じ元の写し（または新しい処方）を作ると、それを「作れた下書き」と読み、最初の要求が遅れて届くと2件になる。(3) 押す前に別の画面で同じ操作の下書きが作られていて、この画面の一覧が古いときも、(2) と同じになる。どれも、処方の面を読み直せば2件ともカードに出る。未確定の下書きが残る間は、記録を確定できない。(2)・(3) を、見つけた後に同じ `requestId` で送って確かめる形にしなかったのは、医師が押していない作成を画面が自動で送ることになり、その場合に必ず2件になるため。
- 処方の面の載せ替え（#821 の (1)、PR #1571。略号 処方面受入・処方面実装は `web/src/prescriptions/panelLayout.acceptance.test.tsx`・`panelLayout.impl.test.tsx`、通し（処方面）・通し（量の組）は `web/e2e/prescription-panel-layout.e2e.ts`・`prescription-dose-pairs.e2e.ts`。ほかの略号は #1507 の行と同じ）：
  - 作れたのに一覧を読めない：
    - 起こりうること：「処方は作れています」だけを読み、一覧を読めていないことに気づかない。確定した処方も下書きも、この受付にはないと読む。
    - 対策：500・通信の失敗・別の患者の一覧のどれでも、「この受付の処方を読み込めませんでした。確定した処方も下書きも、今は見えていません。処方は作れています。［読み直す］を押すと、一覧に出ます。」を必ず出す。読めるまで消さず、作る・写す操作は止めたままにする。
    - 確かめている試験：処方面受入「作れたと分かった後に一覧を読めない（HZ-104・HZ-006）」の組（500・通信の失敗・別の患者の一覧の3通りと、前からある下書きの保存の失敗が先に出ているとき）／通し（作成の見え方）「処方は作れた（201）が、続く一覧の読み直しだけが読めないとき（…）…」の4件（全文と［読み直す］が同時に見える）。
  - 時点と量の読み違え：
    - 起こりうること：「朝 1錠・昼 0.5錠・夕 1錠」の「昼」と「0.5錠」が行の境で分かれ、隣の時点の量と読み違える。
    - 害：用量を誤ったまま確定する・写す。
    - 対策：時点と量を折れない1組にし、折るのは組と組の間だけにする（字は変えない）。
    - 確かめている試験：通し（量の組）「HZ-104（時点と量の組が折れないことだけ）#821(1)：…」（確定した処方のカード・写す元の一覧・確定の窓。1920×1080・1366×768・1366×660 と、文の幅 80〜480px）／処方面実装「時点と量の組」の組（字を変えずに組を作る）。
    - まだ確かめていないこと：同じ部品を使う、過去の記録の画面・訂正の見比べ・［元を見る］では、折れ方を測っていない。印刷した紙は、この対策の範囲の外。
  - 欄の並べ替えで、量・単位・投与総量が別の薬に付く：
    - 起こりうること：1つの薬の欄を2つの段に分けたため、2行目の量・単位・投与総量・誤りの知らせが、1行目の薬のものに見える、または1行目の薬として保存される。
    - 害：違う量・違う単位（製剤量と成分量）の処方が確定する。
    - 対策：1つの薬の欄を同じ行にまとめ、欄・印・誤り・1日量はその薬の範囲にだけ出す。行を消しても、残った薬の値を動かさない。
    - 確かめている試験：処方面受入「単位：…」（1行目・2行目）・「投与総量：…」・「保存の誤り（400）・選び直しが要る印・保存した内容からの1日量は、…」（1行目・2行目）・「どの順番で直しても…」（種 821・1529・20261231）・「欄は、薬ごとに…」・「表の意味を明示して残す：…」／通し（処方面）「#821 2節・HZ-104：…投与総量の行は薬の下の段の先頭に全部見える」の2件（1366×768・1920×1080）・「#821 2節・UI-7-2：…Tab の順が見た目と同じ…」の2件（同じ大きさ）。単位・投与総量・行の対応をわざと壊すと落ちることは、実装の担当が確かめた（壊した所と落ちた試験は PR #1571 の本文）。
    - まだ確かめていないこと：日本語入力の変換の途中と、実際の端末では見ていない。
  - 押し間違いで、薬の行が抜ける・下書きを捨てる：
    - 起こりうること（確定の押しが失われる。直す前の動き）：欄を離れたときの自動の保存が、ボタンを押している間に済むと、文の増減でボタンが動き、確定の押しが失われる。もう一度同じ所を押すと、そこに来た［下書きを破棄する］に当たる。
    - 起こりうること：量を打った瞬間や自動の保存で、下の段の文の長さが変わり、［時点ごとに量を変える］のあった所に［行を消す］が来る。または、［行を消す］の2度押しの2回目が、上がってきた次の薬の行に当たる。どちらも確かめの窓は出ず、元に戻す操作もない。
    - 害：要る薬が抜けた処方が確定する（確定の窓で行を読めば気づける）。
    - 対策（PR #1571 の画面の確認 U1・E1、動作確認 M1）：2つの操作を1組にして、いつも段の右の端に置き、長さの変わる文では左右に動かさない。1366 より狭い幅と1600px 以上では、1日量の文をその下の決まった1段に出し、保存の前後で段の数も変えない。［行を消す］を押した後1秒の間、同じ所の続けての押しと、続けての Enter・空白キーを受けない。ボタンを押している間は、自動の保存が済んでもカードの見え方を変えない。破棄と確定は縦に並べない。
    - 確かめている試験：通し（処方面）「#821・UI-2-6（PR #1571 の画面の確認 U1）：…」の3件（1280×800・1366×768・1920×1080）・「#821（PR #1571 の動作確認 M1）：…」の2件（1366×768・1920×1080）・「#821・UI-5-6（PR #1571 の画面の確認 E1）：…」（1920×1080）／処方面実装「行を消した後と、ボタンを押している間」の組。
    - 残る危険：1秒より後の押し直しと、消したことに気づかないまま確定する場合。行が減ったことは知らせていない。1366×768 の時点ごとの行は、保存の前後で下の段が1段増減し、［行を消す］が上下に動く（左右は同じなので、チェックとは重ならない）。
    - まだ確かめていないこと：訂正の下書きでは、この操作を試していない。［訂正の下書きを破棄する］のすぐ下に訂正の確定がある形は、前から残る。
- 検査の指示の［行を消す］で、次の検査の行まで消える（#821 の (2)。`lab-orders-ui.md` 4.2。直す前の動き）：
  - 起こりうること：行を消すと、次の行が同じ所へ上がり、フォーカスも次の行の［行を消す］に移る。2度押しや Enter の2回の2回目がそこに当たり、次の検査も消える。確かめの窓は出ず、元に戻す操作もない。
  - 害：要る検査が抜けた指示が確定する（確定の窓で検査の一覧を読めば気づける）。
  - 対策：処方の面と同じ守りを使う。押した後1秒の間、同じ所の続けての押しと、続けての Enter・空白キーを受けない。受けなかった押しからも数え直す。
  - 確かめている試験：`web/src/labOrders/labPanelRows.impl.test.tsx`「マウスで押した %i ミリ秒後に…」の組（0・150・600）・「受けなかった押しからも数え直し…」・「キー「%s」を続けて打っても…」の組（守りを外すと落ちることを、実装の担当が確かめた）／通し `web/e2e/lab-panel-rows.e2e.ts`「#821(2)・HZ-104（1366×768）：検査の［行を消す］の2度押し…」（間は150ms。本物のブラウザ）。
  - 残る危険：1秒より後の押し直しと、消したことに気づかないまま確定する場合。行が減ったことは知らせていない。指（タッチ）での2度押しは試していない。
- 病名の修飾語の［外す］で、次の修飾語まで外れる（#821 の (3)。PR #1587 の申し送り）：
  - 起こりうること：［外す］を押すと行が消えて次の修飾語が同じ場所に上がり、2度押しや Enter の続けての押しで、残したい修飾語まで外れる。違う病名のまま確定する。
  - 対策：処方・検査の［行を消す］と同じく、続けての押しを受けない。フォーカスは次の［外す］へ、最後の1つなら検索の欄へ移す。
  - 確かめている試験：`web/src/diseases/diseases.test.tsx`「#821・HZ-104：修飾語の［外す］を続けて押しても、…」の組（マウス・Enter。守りを外すと2件とも落ちることを、PR #1593 のセキュリティのレビューが確かめた）。
  - 残る危険：受けなかった押しは知らされない。間を置かずに2つ続けて外そうとした医師は、2つ目が残っていることを、並びを見て気づくしかない。検査の［行を消す］も同じ。

### HZ-105 記録のある受付が取り消され、記録が受付から浮く

- 起こりうること：医事職員が誤った受付を取り消すのと同時に、医師がその受付に記録を作る。
- 害：取り消した受付に記録が残り、会計にも一覧にも出ない。
- 対策：REQ-103 の5。取消と記録の作成が同じ受付の行をロックし、記録があれば取消を 409 にする（`visit-flow.md` 6.4）。
- 確かめている試験：受付遷移 `REQ103_5_an_awaiting_billing_encounter_with_nothing_at_the_receipt_system_and_no_records_can_be_cancelled`（#244 では診察終了・会計待ちの受付の取消を 409 で確かめていた。#422・#431 で、記録・処方がなく、レセコンに何もない（台帳の答え None）会計待ちの受付は取り消せる（200）を確かめる形に替え、名前も #431 で替えた。生きている記録があれば 409 `encounter-has-records` は次の試験と #422 の `HZ105_H1_…`、レセコンに受付・中途データがあれば止まることは HZ-123 の試験が確かめる）／受付API・記録API `REQ103_5_encounter_with_a_record_cannot_be_cancelled_and_a_cancelled_encounter_cannot_get_a_record`（#244 の Skip を #245 で外した。記録の有無の口は Records の本物の実装）・記録API `a_cancel_and_a_record_create_sent_at_the_same_time_never_leave_a_cancelled_encounter_with_a_record`・`REQ320_6_a_second_record_or_a_finalize_after_the_status_moved_on_keeps_the_status_and_cancel_is_then_refused`（#245）
- 対策（#422）：下書きを理由つきで破棄できる（破棄は行を足す形）。受付の取消の確かめ（`IEncounterRecordPresence`）は生きている記録だけを数える（破棄した下書きしかない記録・取消した記録を数えない）。記録がすべて取消された「診察終了」の受付も取り消せ、予約は「予約済み」に戻る（ADR-0037 の決定3、`record-corrections.md` 3.1・6.6）。会計連携へ送った後の受付は 409 `encounter-billing-submitted`。
- 確かめている試験（#422）：取消受入 `HZ105_HZ108_a_draft_written_on_the_wrong_encounter_can_be_discarded_with_a_reason_and_then_the_encounter_can_be_cancelled`・`HZ105_after_discarding_a_version_1_draft_a_new_record_can_be_started_on_the_same_encounter`／受付と会計 `HZ105_H1_an_encounter_that_still_has_a_live_record_cannot_be_cancelled_and_is_not_marked`・`HZ105_H1_a_live_correction_draft_blocks_the_cancel_of_the_encounter`・`HZ105_H1_an_in_examination_encounter_whose_only_draft_was_discarded_can_be_cancelled`・`HZ108_H1_voiding_and_cancelling_the_same_encounter_at_the_same_time_never_leaves_a_cancelled_encounter_with_a_live_record`
- 対策（#431、BL-5）：#422 の 409 `encounter-billing-submitted` を `IEncounterReceiptCancellationCheck`（`billing-link-m3.md` 12.6）に置き換えた。答えは受付の行のロックの下、記録の有無の確かめの前に聞き、記録・処方のある受付は今のとおり 409 `encounter-has-records`。レセコンの受付の取消の口は、外へ送る前に Reception の `CanCancelLockedAsync` で記録の有無を確かめ、結果のトランザクションで `CancelLockedAsync` が確かめ直す（その間に記録ができたら、結果 `cancelled` は残し ZERO の受付は取り消さない。以後の送信は 409 `receipt-visit-cancelled`）。試験：`Issue431VisitCancellationTests.M3B21_an_encounter_that_still_has_a_live_record_is_409_encounter_has_records_before_anything_is_sent`・`M3B21_a_draft_made_between_the_two_transactions_keeps_the_encounter_records_the_cancelled_result_and_later_sends_are_409_receipt_visit_cancelled`。
- 対策（#542、`billing-link-m3.md` 14.4・14.6・14.9）：会計の結果の照会と「会計済み」にする操作も、本文の患者を受付の患者と照らし、違えば 409 `record-context-mismatch`（部品を呼ばない・何も書かない・拒否の記録を残す）。照会では、相手が返す伝票の患者（患者番号・氏名カナの読み・生年月日）を受付の患者と照らし、違う・比べられないときは `patient_mismatch` にして、金額を出さず・伝票の行を残さず・会計済みにさせない（監査には残す）。結び付けの後に患者の対応を付け替えたら、照会・会計済みとも 409 `patient-link-changed`。最新の照会が `patient_mismatch` なら、それより前の `found` でも会計済みにできない。画面は `patient_mismatch` を「患者が一致しないため表示しません」とだけ出し、伝票を含む `patient_mismatch` の応答は形の誤りとして何も出さない。
- 確かめている試験（#542）：会計照会 `AC3_an_inquiry_naming_another_patient_is_refused_without_calling_the_receipt_system_or_writing`（M3B-28）・`AC3_an_answer_of_another_patient_is_patient_mismatch_with_no_amount_shown_kept_or_settleable`（M3B-29。患者番号・氏名カナ・生年月日の違いと識別情報の欠け）・`AC3_a_patient_the_receipt_system_does_not_know_is_patient_mismatch`・`AC3_after_the_patients_receipt_number_was_moved_the_inquiry_is_refused_and_not_sent`（M3B-31）／会計済み `AC3_confirming_with_another_patient_in_the_body_is_refused_before_anything_is_written`（M3B-28）・`AC3_when_the_latest_inquiry_turned_into_patient_mismatch_an_older_found_cannot_settle`・`AC3_after_the_patients_receipt_number_was_moved_confirming_is_refused`（M3B-31）／会計順番 `D1_only_the_latest_found_inquiry_of_the_right_patient_settles_whatever_the_order`／会計DB `AC5_an_inquiry_row_pointing_at_another_patients_visit_link_is_refused_by_the_foreign_key`／会計権限 `AC1_logs_and_audit_rows_never_carry_the_receipt_patient_number_invoice_numbers_or_amounts`／連携画面 `HZ-106：患者が一致しない（patient_mismatch）は「患者が一致しないため表示しません」だけで`・`HZ-106：応答が patient_mismatch なのに伝票を含んでいたら、形の誤りとして何も出さない`・`REQ-510-1：照会は開いている受付の患者を本文に入れて送り、応答の結果を出す`／通し（症例）`CASE-01（場面1〜5・7・9 と9の後）`（S1：照会・会計済みは P1 の受付と患者で行い、P1' には本日の受付が作られない（受付一覧に P1' の行がなく、P1 の受付は1件だけ）。P1' には受付も会計の結果もないので、P1' の会計の結果が P1 の画面に出ないことは、この試験では確かめていない。「まだ確かめていないこと」の患者の切り替えの項目を参照）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC15_HZ105_an_encounter_with_a_live_document_cannot_be_cancelled_until_it_is_discarded_or_cancelled`・`DOC15_HZ105_a_document_created_while_the_encounter_is_being_cancelled_does_not_stay_in_a_cancelled_encounter`／Implementation `DOC15_HZ105_HZ158_the_documents_left_on_an_encounter_are_counted_by_state_and_not_mixed_with_another_encounter`。
- まだ確かめていないこと：
  - 処方（Orders）の受付の取消の数え方は、破棄した処方も「ある」に数えたまま（`prescriptions.md` 13節の10。`record-corrections.md` 10節の3は数えないことを勧める）。処方の下書きを破棄した受付は、まだ取り消せない。
  - 書き手の医師が不在だと、誤った受付の下書きを破棄できず受付を取り消せない（HZ-124）。
- 文書のある受付（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：生きている下書きか、取消していない確定した文書のある受付が取り消され、文書が受付から浮く。対策（`documents.md` 6.2・6.6）：受付の取消の確かめの種類に `document` を足して止める。作成は受付の行をロックし、取消の受付では作れない。破棄・取消は医師なら誰でもできるので、行き止まりにならない（HZ-124）。確定した文書の取消と、別の医師の下書きの破棄は、文書の一覧（左の列の「文書」）で医師が行う（#550 の E2b）。交付の記録だけでは止めず、交付は取消した受付を指したまま残る（6.9）。確かめている試験：文書のある受付は上の A・B の試験（同時に送る場合を含む）。交付の記録だけの受付（#550 の C）は PrintExport `DOC27_HZ308_K1_K3_prints_handovers_methods_and_the_setting_made_by_ordinary_operations_round_trip_unchanged`（交付に使った受付を取り消せ、その交付が書き出しと取り込みの後も同じ受付を指す）。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「REQ-333・HZ-589 文書の取消…」「REQ-333・HZ-104 ほかの医師の下書きの破棄…」の各組（文書のある受付を取り消すための片付けが、画面からできる）／`web/src/reception/documentKind.issue550.test.ts`（片付ける所の言葉）。

### HZ-106 会計連携で別の患者の会計になる

- 起こりうること：医事職員がレセコンの患者番号を打ち間違え、別の患者の番号に対応づける。または送る内容を組み立てるときに別の受付の値が混ざる。
- 害：別人の会計・請求に診療が付く。
- 対策：REQ-501 の5。患者の対応は一つの番号に一人（`UNIQUE (tenant_id, external_patient_number)`）、対応づけは画面が表示していた ZERO の患者番号と照らし、違えば 409 `patient-number-mismatch`（`visit-flow.md` 5.3・7.3）。送信の行は、患者・患者番号を含む4列の外部キーで対応の記録と結ぶ（5.3）。送る内容は受付の行から一度だけ組み立てて台帳に残し、送り直しも同じ値を使う（5.3）。
  - M3（ADR-0035、`billing-link-m3.md`。#423）：医師・診療科の対応表を来院の送信の前に要るものにし、送信の行を対応の記録と4列の外部キーで結ぶ（4.1・4.2、BL-1）。レセコンの受付を ZERO の受付に結び付けるとき（持ち主が `receipt_system`）は、レセコンの受付の患者番号・診療日・診療科を ZERO の患者の対応・受付と照らし、違えば結び付けない（6.4、BL-3）。患者の対応そのものの誤りに備え、レセコンの受付が返す患者の氏名カナ・生年月日を ZERO の患者と比べ、合わない・比べられなければ止める（6.4。HZ-108 の新しい入口と同じ守り）。結び付けは ZERO の受付・レセコンの受付のどちらから見ても1つ（一意制約）。試験は予定（M3B-07・12。BL-3 で置く）。
- 確かめている試験（#246）：連携API `REQ501_5_linking_conflicts_are_409_and_add_nothing_wrong_confirmation_existing_link_and_a_number_already_used_by_another_patient`・`B01_REQ501_1_what_the_mock_received_and_the_ledger_row_equal_the_encounter_and_the_link_and_extra_body_items_are_ignored`・`B01_REQ501_1_two_patients_sent_in_turn_each_reach_the_mock_with_their_own_values`・`REQ501_a_screen_left_on_another_patient_cannot_submit_inquire_or_resend_409_record_context_mismatch_and_nothing_is_written`／連携DB `REQ501_the_submission_table_refuses_content_that_does_not_fit_and_a_patient_and_number_pair_that_differs_from_the_link`・`REQ501_after_a_number_is_moved_to_another_patient_the_same_day_409_does_not_show_the_other_patients_encounter`
- 対策（#431、BL-5）：削除・新しい世代・「レセコンで直した」・レセコンの受付の取消と、削除・取消の照会・送り直しは、本文の患者・受付を送信の行・受付と照らし、違えば 409 `record-context-mismatch`（部品を呼ばない・何も書かない）。別の医療機関の送信は種類を問わず 404。`zero` では、レセコンの受付を取り消せたトランザクションでだけ ZERO の受付を取り消す。試験：`Issue431AuthorizationAndLogTests` の M3B25、`Issue431OrderTests`（J4・K）。
- 対策（#543、検査・栄養指導の部分。`billing-medical-data.md` 12.5・12.10）：受付ごとの読み（`IEncounterLabOrdersForBilling.ListAsync`・`INutritionRecordFacts.ListForBillingAsync`）とまとめ読み（`…ManyAsync`）は受付で絞り、返った指示・記録の患者・受付が送る受付と違えば送らずに 500（何も書かない）。前の受付の指示（`DueFromEarlier`）は患者を照らし、送る受付の指示が混ざっても 500。取り込みでは、検査・栄養指導の明細と「直した」の写しが指す版の患者・受付を送信・記録の行と照らし、違えば `billing_link.lab_item_mismatch`・`billing_link.nutrition_item_mismatch`、別の医療機関の版は `reference.missing` で何も入れない。試験：`Issue543PatientIsolationTests`（LN-15。`DueFromEarlier` を別の患者の指示に差し替えた口で 500）、`Issue543ExportTests`（LN-12 の細工18通り）。壊して確かめた（PR #939、`billing-medical-data.md` 12.13.1 の (4)）：`LabOrderStore.DueAsync` の患者の絞り・`SameDayForBillingAsync` の受付の絞り・`NutritionRecordStore.ListForBillingAsync` の受付の絞りをそれぞれ外すと、LN-15 の3件（`LN15_the_send_preview_and_mock_of_p1_carry_nothing_of_a_same_name_same_birthdate_patient_p2_or_of_another_tenant`・`LN15_the_open_nutrition_draft_409_of_p1_counts_and_names_only_p1s_drafts`・`LN15_cancelling_p2s_lab_and_correcting_p2s_nutrition_record_marks_only_p2s_encounter_in_the_reception_list`）が落ち、LN-02 は落ちない。BillingLink 側の照らし（500）も一緒に外すと、LN-15 は P2 の値（当日の検査の名前、下書きの件数、前の受付の指示）が P1 の下見・明細に出ることで落ちる（500 だけに頼っていない）。
- 対策（#543 の画面・#1039。`billing-link-m3-ui.md` 14.4・14.5・14.8、`billing-medical-data.md` 6.1a）：画面は、下見の患者・受付が開いているものと違えば表も窓も出さず、前の患者の遅れた応答を捨てる。結び付けの後に患者番号の対応が変わった受付では、レセコンで入れる案内を出さず管理者に知らせさせる。見た内容の印（`contentsVersion`）は受付・結び付けごとに違い、別の受付で見た印では送れない（409 `contents-changed`）。同じ世代の送り直しも、患者番号の対応が変わっていれば 409 `patient-link-changed` で止める。
- 確かめている試験（#543・#1039）：`Issue543ContentsVersionTests` の `MDV7_5_the_contents_version_seen_for_another_patients_encounter_is_409_contents_changed`・`MDV7_1_when_the_visit_link_changed_after_looking_the_send_is_409_contents_changed`・`MDV7_5_another_clinics_encounter_is_404_before_the_contents_version_is_looked_at_and_equals_an_unknown_encounter`／`Issue1039ResendBlockerTests` の `E2_a_resend_after_the_patient_number_was_moved_to_another_patient_is_409_patient_link_changed_and_sends_nothing`・`E2_the_same_attempt_key_returns_the_current_state_even_after_a_draft_opened_and_a_wrong_patient_is_record_context_mismatch_first`（患者の照らしが止まる理由より先）／中途送信画面 `MD-V6_…`（8件：患者だけ・受付だけ違う応答、窓を開くときの読み直しだけ違う患者、患者を切り替えた後に届いた前の患者の下見・照会・送信の応答）・`MD-V2b_終わりの文は1つだけ：…` のうち患者番号の対応の変更との組の2件／中途送信画面実装 `HZ-106・HZ-107_レセコンの受付が…なら、止まる理由があっても送る操作もレセコンで入れる案内も出さない`（取消済み・取消の結果待ち）／中途直し画面 `14.8_HZ-106_削除の窓は、患者番号の対応が変わった受付では、別の患者の会計に入っているおそれと、管理者に知らせることを書く。削除は止めない`／中途通し `MD-V1・MD-V2・MD-V5：…`（送る窓の患者ID・氏名・生年月日・対象の受付が、4つの時点でスクロールせずに見える）。壊して確かめた（PR #1067）：画面で、下見の患者・受付の照らしを外し、あわせて窓を開く前の下見を使い回すようにすると、MD-V6 の4件と MD-V7 の3件が落ちる。
- 対策と確かめている試験（PR #1067 の画面の確認 M1。`billing-link-m3-ui.md` 14.2・14.3）：患者番号の対応が変わって「レセコンにも入れないで」と出ている画面に、来院の受理の文の「会計を進めてください」と、送らない検査の「レセコンで入れてください」を並べない。中途送信画面実装 `14.2・14.3：…` の `患者番号の対応が変わった（HZ-106）`・`レセコンの受付の取消の結果待ち`／中途止まる理由 `14.3_「送らない検査」の枠に入れないよう書くのは、終わりの文が「入れないで」のときだけ`。
- 対策と確かめている試験（#1309。`billing-link-m3-ui.md` 14.5・14.6）：台帳を読み直せないときに、結果が分からない操作があって節 3 を残す場合でも、読み直した受付が開いている患者のものでなければ何も残さない。符号14（医師コード）の拒否でも、患者番号の対応が変わった受付では、手で入れる案内を重ねない。中途不明画面 `HZ-106_読み直した受付が別の患者のものなら、結果が分からない操作があっても、節も確かめ直しも出さない`（確かめたのは削除の結果が分からない場面）・`HZ-106・HZ-168_ほかに止まる理由（患者番号の対応が変わった）があれば、手で入れる案内を重ねない`。壊して確かめた（PR #1317）：別の患者の受付でも節 3 を残すと1件、符号14でほかに止まる理由を見ないと2件が落ちる。
- 対策と確かめている試験（#1330。`billing-link-m3-ui.md` 14.5）：
  - 患者番号の対応が変わった受付では、台帳を読み直せない間も「レセコンにも入れないで、管理者に知らせてください」を残す。最後に読めた下見で分かっていたときと、送信が 409 `patient-link-changed` で断られたときの両方。相違と重なったときも、台帳は読めて下見だけ読めないときも残す。「確かめるまで」とは書かない（読み直しても片付かない）。
  - 注意・断られた理由・送る窓は、読み直した受付が別の患者のものだったとき、別の受付を開いたとき、遅れて届いた失敗では残さない。
  - 試験：中途停止注意受入 `患者番号の対応が変わった（…）…`（中途データの4つの状態×読み直しの失敗）・`…で断られ、読み直しも失敗…` のうち `patient-link-changed` の組・`…別の患者のものだったら、何も残さない…`・`…持ち越さない…`・`…遅れて失敗しても…`・`【回帰】［その受付の会計連携を開く］で…`（画面の中から直接移る道。画面B の `key` を固定すると落ちる。PR #1380 の本文）／中途不明画面 `14.5：患者番号の対応が変わったときの注意…` の `describe` の全部（相違との重なり、下見だけ読めない順番、受理に進んだら捨てる、取消の受付では残さない）／中途止まる理由 `14.5：…（#1330。HZ-107・HZ-106）` の2つの `describe`。
  - この状態は、対応を付け替える操作がまだないので、本物のサーバーでは作れない。偽のサーバーの答えで確かめた。
- 対策と確かめている試験（#1061、確定と同時の送信）：背景の処理は、仕事を作るときに受付のロックの後に読んだ患者を仕事の行に残し、送信の中心がその患者を受付の患者と照らす（違えば送らずに `blocked`。`billing-automation.md` 6.1）。職員が先に来院を送った受付でも同じ道を通る。`Issue1061StaffSentFirstTests.BL8_12_a_round_for_one_clinic_settles_only_its_own_staff_first_encounters_and_each_medical_data_keeps_its_own_patient`（同じ医療機関の2人で、仕事と中途データの患者がその受付の患者。別の医療機関の受付は変わらない）。
- 対策と確かめている試験（#1327、［レセコンで直した］。`billing-link-m3.md` 12.5、`diseases-ui.md` 14.16）：記録の前に、職員が見た内容の印（受付・患者・基準の送信を含む。HZ-111 の行）を照らし、別の患者・別の受付の表を見たまま記録させない。`Issue1327CorrectionContentsVersionTests` の `CV6_with_an_old_version_a_wrong_patient_…`（本文の患者が違えば 409 `record-context-mismatch`）・`CV7_a_version_that_was_not_seen_on_this_encounter_is_409_contents_changed`（下見の印、同じ患者の本日の別の受付の印、同じ読み・同じ生年月日の別の患者の受付の印）・`CV7_another_clinics_encounter_is_404_before_the_version_is_looked_at_and_equals_an_unknown_encounter`（別の医療機関からの要求は、印がなくても形が違っても 404 で、ない受付と同じ本文）／`Issue1327CorrectionContentsUnitTests.Every_part_the_encounter_the_patient_and_the_submission_change_the_version_and_the_same_id_in_another_part_is_different`／画面の受入テスト `correctionContentsVersion.acceptance.test.tsx` の `画面を開いたときに表を読めない（%s）…`・`前の表を見た後に医師が訂正し、読み直すと台帳だけが新しい（表は %s）…`・`409 contents-changed の後（%s）の読み直しで、台帳は読めて表だけ読めない（%s）…` のうち、別の患者の応答・同じ患者の別の受付の応答の場合（表を出さず、［レセコンで直した］を押せない）。
- 対策と確かめている試験（#1382、中途データの同じ世代の送り直し。`billing-link-m3.md` 12.13 の8）：レセコンの受付の取消が不明の間も、患者・受付の照らし合わせ、権限、医療機関の確かめを先に答え、取消の状態は権限のない職員と別の医療機関に知らせない。何も書かず、相手に送らない。`Issue1382ResendWhileCancellingTests` の `RC9_HZ106_while_the_cancellation_is_unknown_a_wrong_patient_staff_without_permission_and_another_clinic_are_refused_first_and_learn_nothing_about_the_cancellation`（別の患者は 409 `record-context-mismatch`、看護師は 403、別の医療機関は 404）。取り消す受付に中途データが入ることを止める対策は、HZ-107・HZ-123 の #1382 の行。
- 対策（#822、会計連携の画面の載せ替え。`billing-link-m3-ui.md` 14.2）：
  - 見出しの行に、患者と、受付の日付・時刻をいつも出し、今日の受付だけ「（本日）」を添える（前は、前の日の受付でも「本日」と出た）。
  - 対応づけ・来院の送信・会計済みの3つの窓で、患者（氏名・カナ・患者ID・生年月日と年齢・性別）を中途データの窓と同じ部品で出す。送っている間は窓を閉じられない。
  - 削除・［レセコンで直した］・削除の送り直しの応答を待つ間に画面が消えたら（別の患者を開いた・ロックされた）、応答が届いても読み直し・知らせを続けない（PR #1342 のコードの P1）。
- 確かめている試験（#822）：
  - 見出し：会計器受入「%sは、受付の日付を必ず出し、今日の受付だけ「（本日）」を添える」（4件。日付をまたぐ前後を日本時間で数える。患者ID・氏名も見出しにある）。
  - 窓：会計器受入「［$name］の窓は、共通の患者の部品に…」（3つの窓）・「【回帰】［$name］の窓を開いただけ・Esc で閉じただけでは何も送らず、…」／通し（会計器）「#822 V-07(3)（確かめの窓3つ。最も長い氏名）：…」（1366×660 と 1366×768 で、患者の氏名・患者ID・生年月日と年齢と、操作の列が全部見える。開いた直後と送信中。来院の送信と会計済みは、結果が分からない間も）。
  - 送っても残る：通し（会計器）「#822 V-01（会計連携。…）」（1366×660 と 1366×768 で、左右の面を最後まで送っても、帯2の患者と見出しの行の患者・受付が残る。#1365 の取り込みで通るようになった）。
  - 画面が消えた後：中途不明画面「HZ-106_%s の応答を待つ間に画面が消えたら、…」（直しの3操作。応答の後に要求が1つも増えない）。
  - 一覧：会計器受入「【回帰】別の患者の受付に結び付いた行は、…」（操作を出さず、Enter でも何も開かない）。
  - 壊して確かめた（PR #1406 の本文）：受付の患者と帯2の患者の照らしを外すと23件、画面が消えた後も続けると3件、前の日の受付にも「（本日）」を付けると2件が落ちる。
- 同じ患者の、違う来院の受付にレセコンの受付が結び付く危険（照らし合わせる画面の続けての押し。#1407）は、HZ-108 に書いた。
- まだ確かめていないこと：
  - 画面が消えた後の試験（#822）は、直しの3操作だけ。対応づけ・来院の送信・会計済みでは試していない（コードには同じ確かめがある）。消える前に送った操作はサーバーで進むので、結果は、次に受付を開いた人が台帳の状態で知るだけになる。
  - レセコンの患者情報（氏名カナ・生年月日）と照らして対応づけるのは M4（`visit-flow.md` 13節の5）。M2.5 は「未確認」と示すだけ。M3 の `receipt_system` の結び付け・作成では照らす（`billing-link-m3.md` 6.4。BL-3）が、`zero` の来院の送信と対応づけそのものでは照らさないまま。
  - 「医師の確定と同時に送る」を選んだ医療機関では、中途データが医事職員の下見を通らずに送られ、人が見る対策の1段が外れる（`billing-automation.md` 1節）。#1061 で、職員が来院を先に送った「会計待ち」の受付も自動で送る対象になった。患者の照らし（対策の #1061 の行）で守り、中身はレセコンで会計を確定する前に医事職員が見ることに頼る。
  - 中途データを送った後に患者番号の対応が別の患者へ変わった受付では、画面B にその理由が出ず、「ZERO から送らない検査」の枠は「レセコンで入れてください」のまま（止まる理由は、送る操作がある状態でだけ出すため）。従うと別の患者の会計に入る。今は対応を付け替える操作がなく、この状態を作れない。付け替え（次の項目）を作るときに、一緒に直す（PR #1067 の臨床安全 R4。本番前）。
  - M2.5 では、誤った対応を付け替えられない。画面B は「管理者に知らせて」と出すが、管理者の手順もない（`visit-flow.md` 13節の11、14.8。PR #251 の臨床安全の推奨8）。模擬の相手だけの間は害がないが、誤りは送信のたびに続く。実接続（M4）の前、本番前に、付け替え（M3。5.3）とレセコンの患者情報との照らし合わせを作る。
  - 会計の結果の画面で、別の患者の受付を開いたまま患者を切り替えたときに前の患者の会計の結果が出ないこと（`billing-link-m3.md` 14.11 の動かして確かめることの3つ目）は、画面の自動の試験がなく（通し試験 CASE-01 の S1 は P1' に受付がないことだけを確かめ、P1' には会計の結果がないので、この場面を確かめていない）、PR #601 でも実ブラウザで試していない（PR #601 の本文の「確かめていないこと」）。照会の相手は模擬だけで、ORCA の収納情報（`incomeinfv2`）の患者の識別情報の照らしは M4 の部品で確かめる（14.13）。

### HZ-107 結果の分からない送信を送り直して二重に登録する、または「不明」を「受理」と見誤る

- 起こりうること：
  - レセコンの応答が途切れ、届いたのに届いていないと判断して送り直す。または一覧で「不明」と「受理」が同じに見え、会計を確かめない。
  - 同じ患者・同じ日・同じ診療科の2つ目の受付（REQ-103 の4）を送ると、相手が二重登録の疑いで返して「不明」になり、照会が1つ目の受付の来院を見つけて、届いていない2つ目が「受理」になる（PR #251 の臨床安全の必須1）。
  - ORCA の受付画面でも受け付ける運用だと、ZERO の来院の送信は16で登録されず、照会は ORCA で作られた受付を見つけて「受理」と読む。ZERO が送った医師と時刻は ORCA に入らず、食い違いが黙って残る（受付の持ち主が2つある場合。#275 で確かめた：`docs/research/weborca-mock-comparison.md` の「受付の持ち主と、送るきっかけ」、見本 `tests/fixtures/weborca/` の o2・o3）。対策は ADR-0035（#423）で決めた（下の対策の4つ目）。M2.5 の製品は模擬の相手にだけつながっているので、いま起きる危険ではない。
  - 「医師の確定と同時に送る」医療機関で、中途データの自動の送信が黙って抜ける（#1061）。背景の処理が確定した受付を見つける前に、医事職員が来院を送り終える・会計済みにする・日付が変わると、はじめの作りでは仕事ができず、状態にも何も出なかった（「自動の対象外」と区別がつかない）。
  - 受付一覧で、レセコンに入っている分を「届かなかった」と読んで、もう一度送る・手で入れる、または要対応に気づかない（#1310）。見出しの内訳が、「一部だけ登録」と「警告つき受理」の行を「前回届かなかった」に数えていた。会計連携の列は一覧の右の外にあり、1366 の幅では横に送らないと「不明」「一部だけ登録」が読めなかった。文が途中で隠れると、「受理」だけに読める、「未送信」が「送信」と逆に読める。
  - レセコンの受付の取消の結果が分からない間に、中途データを同じ世代で送り直す（#1382）。順番：取消が拒まれる → 記録を作り直す → 中途データを送り、拒まれる → 取消を照会して「不明」になる（または照会の結果を待っている）→ 医事職員が古い画面から、または自動の処理が送り直す。中身は変わっていないので中身の比べでは止まらず、直す前は、取り消した・取り消しかけのレセコンの受付に明細が届いた。
  - 同じ患者の同じ日に、診療科の違う2つ目の受付を誤って作り、来院を2件送る。二重の送信を止める鍵（下の対策の2つ目）に診療科が入っているので、診療科が違うと止まらない。作る前に気づかせる対策は HZ-193（#1302）。
- 害：二重の会計・請求。届いていない会計に気づかない。処方・検査などが会計に入らないまま誰も気づかない。2つ目の来院の会計が漏れるか、1つ目と取り違えて扱われる。台帳も「受理」と残る。
- 対策：
  - REQ-502 の2、REQ-503 の3・5。「不明」は照会が済むまで送り直せない（409）。部品の例外は「不明」に読み替える（`visit-flow.md` 5.3・6.5・6.6・7.5）。画面は「不明」と「受理」を同じ見た目にしない（14.3）。
  - 来院の登録の送信を、照会の鍵（患者番号・診療日・診療科）ごとに一つにする（DB の一意の索引）。2つ目の受付の送信は 409 `same-day-visit-already-submitted` で止め、部品を呼ばず、レセコンで直接扱う（`visit-flow.md` 5.3・6.5 の手順5・6.6）。これで照会の `found` は、その送信のものと読める。模擬の相手の二重登録の疑いの返し（7.5）は、同じ送信の送り直しのときだけ起きる。
  - 409 `same-day-visit-already-submitted` の本文の `encounterId` は、見つかった送信の患者が今の受付の患者と同じときだけ返し、違えば返さない（`visit-flow.md` 6.5 の手順5。PR #251 の security の推奨1）。M3 で付け替えた後に、別の患者の受付IDを返してそれを開く入口にしないため。
  - M3（ADR-0035、`billing-link-m3.md`。#423）：レセコンの受付の持ち主を医療機関ごとの設定の1つの値にする（`zero`・`receipt_system`。決定2）。`receipt_system` では来院の送信を 409 で止める。照会は受付時刻か相手の受付の識別子で1件に絞り、絞れなければ「不明」（`ambiguous_match`）。見つかった受付は医師・診療科・受付時刻を送信と比べ、違えば「相違」（`conflict`）にして受理と読まない（6.2・6.3、BL-3）。`zero` の来院の送信の前に、その日のレセコンの受付を会計済みも含めて引き、同じ患者・日・診療科で、ZERO の送信の受理で結び付けた（`owner = 'zero'` の `visit_link` に載った）もの以外の受付があれば 409 `receipt-visit-exists-elsewhere` で送らない（ADR-0035 決定7、6.1。ORCA の16 は会計前・同じ保険組合せの受付しか見ないため、それに頼らない）。照合で「レセコンにだけある受付」を出す（BL-6）。
  - M3 の続き（PR #435 の臨床安全の再レビュー）：1つの ZERO の受付に来院の送信と `receipt_system` の結び付けを並べない（ADR-0035 決定2、`billing-link-m3.md` 6.1・6.2・6.4）。送信の行（「拒否」・どの `owner`・M2.5 の行も）のある受付への結び付けは、受付をロックした後に 409 `visit-registration-exists` で止める。結び付けのある受付からの初めての送信・送り直し・照会は、受付に `visit_link` の行が1つでもあれば 409 `visit-registration-not-used` で止め、送る前の確かめも部品も呼ばない。受理か一致した照会を書くときに受付の側の結び付けが重なれば、結び付けを足さず「不明」（`encounter_already_linked`）にし（一意制約の違反もやり直して同じ扱い）、照合（BL-6）の一覧にこの受付の印を出す。この「不明」は自動の再送・照会の試し直し（BL-8）の対象にしない。
  - 同じ来院のレセコンの受付から別の ZERO の受付を作る入口（設定を `receipt_system` に変えた後、「拒否」の送信のある受付 E への結び付けが 409 になった職員が、同じレセコンの受付から 6.4 の「作る」で受付 E2 を作り、E を送り直す）：送る前の確かめが数えないのを `owner = 'zero'` の結び付けに載った受付だけにし、職員の操作で結び付けた受付（`owner = 'receipt_system'`）は数えるので、E の送り直しは 409 `receipt-visit-exists-elsewhere` で止まる（ADR-0035 決定7、6.1。PR #435 の臨床安全の再レビュー（776c0ed）の必須1）。
  - 置く予定の試験：M3B-04〜08・11（BL-3。M3B-07 に送信のある受付への結び付けの 409・同時の要求・`encounter_already_linked`、M3B-08 に送信と結び付けを並べる手順・結び付けのある受付の送り直しと照会の 409・「作る」を通る入口の 409（数えない行を `owner` で絞らない変異で落ちる））、組C の C10・C11（BL-2）。まだないので下の「確かめている試験」には入れない。
- 対策（#1061。`billing-automation.md` 8.1・8.3）：背景の処理が見つける受付を、「診察終了」だけから「会計待ち」「会計済み」と、今日より前の31日に広げた。「会計待ち」の受付には中途データを自動で送る。職員が中途データも送ってあれば送らず `superseded`。「会計済み」の受付には送らず（済んだ会計に、職員の知らないうちに明細を足さない。受付のロックの後に確かめるので、見つけた後に会計済みになった受付も止まる）`blocked`（`encounter-settled`）、今日より前の受付には送らず `expired` を、受付ごとの `automaticSend` に残す。二重に送らないことは、受付のロックの後の確かめ・受付ごとに1つの仕事・同じ冪等キーで守る。
- 確かめている試験（#1061。`tests/Zero.Api.Tests/BillingLink/`）：
  - 職員が先に送り終えた順番（受入テスト `Issue1061StaffSentFirstTests`）：`BL8_09_when_staff_finished_the_visit_send_before_the_job_was_made_…`・`BL8_09_when_staff_finished_the_medical_data_send_before_the_job_was_made_…`・`BL8_09_when_the_encounter_was_settled_before_the_job_was_made_…`・`BL8_09_a_round_while_the_staff_visit_send_is_waiting_for_the_answer_…`・`BL8_09_when_the_staff_visit_send_was_unknown_…`（「不明」は照会の後まで進まない）・`BL8_09_when_staff_sent_the_visit_first_and_the_medical_data_cannot_be_converted_…`・`BL8_09_whatever_the_order_…`（順番の入れ替え。会計済みにする操作は列に入っていない）、`Issue1061CommitUnknownTests.BL8_11_…`。対象を広げすぎないこと：`BL8_07_by_default_…`・`BL8_07_an_encounter_finalized_before_the_switch_…`・`BL8_09_nothing_is_sent_for_an_encounter_cancelled_…`。
  - 実装で決めた形（`Issue1061ImplementationTests`）：`BL8_09_an_awaiting_billing_encounter_staff_had_sent_first_gets_its_medical_data_automatically`・`BL8_09_an_encounter_settled_before_detection_ends_as_blocked_encounter_settled`・`BL8_09_an_encounter_settled_while_its_job_was_waiting_is_not_sent_either_and_staff_can_still_send_by_hand`・`BL8_10_an_encounter_first_seen_on_a_later_day_…`・`BL8_10_unseen_encounters_are_looked_for_back_to_31_days`。
  - 同時の送信：`Issue434ConcurrencyAndIsolationTests` の `BL8_09_…_racing_on_the_encounter_lock_…`（来院・中途データの2件）。「他端末使用中」の自動の送り直しと職員の送り直しは、同じクラスの `BL8_03_…_racing_on_the_encounter_lock_…` と `BL8_03_…_while_the_automatic_resend_is_waiting_for_the_answer_…`（#714）。
- 確かめている試験（#246）：連携API `B05_…`・`B06_…`・`B07_…`（不明 → 照会 → 受理・送り直し、模擬の相手に1件）・`B10_REQ503_3_refused_inquiries_and_resends_give_the_codes_of_the_table_return_the_current_state_and_add_no_attempt`・`B11_…`（4本。同時・鍵の使い回し）・`B04b_…`（3本。2つ目の受付の印と 409、同時の送信）・`B04_REQ502_1_2_every_row_of_the_status_table_gives_the_same_value_in_the_encounter_list_and_in_state`／連携DB `B19_the_result_table_refuses_rows_whose_kind_outcome_ref_and_cause_do_not_fit_together`／連携障害 `B12_…`・`B13_…`・`B16_…`・`B22_…`（2本）・`B25_…`・`REQ503_1_a_part_that_returns_nothing_usable_or_throws_becomes_unknown_with_the_cause_and_the_request_ends_with_200_and_no_secret_in_answer_or_log`／連携台本 `C4_sending_the_same_key_again_is_not_accepted_and_the_inquiry_afterwards_still_points_at_the_one_visit`・`C9_…`（2本）
- 対策（#431、BL-5）：削除が済むまで新しい世代を送らない（409 `replace-not-allowed`。不明・一部だけ登録・削除が `deleted` でないときも）。新しい世代の送る前の確かめは、削除済みの世代の相手の識別子を除かずに数え、削除を受理と読んだのに相手に残っていれば 409 `receipt-medical-data-exists`（`billing-link-m3.md` 12.4）。1つの中途データの世代に削除の送信は1つ（一意の索引）、新しい世代はすぐ前の世代だけを指す（外部キー）。試験：`Issue431NewGenerationTests.M3B20_when_a_deletion_read_as_deleted_left_the_data_at_the_receipt_system_the_new_generation_is_409_receipt_medical_data_exists`・`Issue431DeletionTests.M3B19_two_simultaneous_deletions_with_different_keys_make_exactly_one_deletion_submission`・`Issue431DatabaseTests`。
- 確かめている試験（#432、BL-6 の照合）：`Issue432ReconciliationTests` の `AC2_*`・`AC3_*`（受付の一致・食い違い・ZERO にだけある・レセコンにだけある、持ち主が2つの兆し `owner_split_sign`）、`Issue432ReviewFollowUpTests` の `AC2_an_unknown_that_reached_the_receipt_system_shows_its_ledger_state_and_the_receipt_only_row_points_back_to_the_encounter`・`AC3_the_receipt_only_row_made_by_an_encounter_already_linked_send_names_that_encounter_and_another_patients_row_does_not`、`Issue432OrderTests`（照合の間に台帳が動いたとき）、`Issue432RulesUnitTests` の患者番号・診療科の違いの試験（`ReconciliationRules.Classify` の単体の試験。PR #482 の臨床安全の推奨1）
- 確かめている試験（#848、PR #934。BL-5 の画面の操作。`diseases-ui.md` 14.16）：中途直し画面 `14.16_削除が 503 なら窓を閉じ、［削除されたか確かめる］にフォーカス。通信の失敗の後も、確かめ直しは同じ idempotencyKey・同じ本文で送り、結果が分かるまでほかの操作を出さない`（確かめ直しで新しい鍵を作る形に壊すと落ちることを確かめた）・`14.16_送り直しが通信の失敗なら、［送られたか確かめる］は同じ idempotencyKey・同じ replacesSubmissionId・同じ内容の印で送る。窓を閉じても、新しい鍵の操作を出さない`（#543 で窓を替え、名前と中身を直した）・`14.16_HZ-107_中途データが不明（unknown）の間は、印があっても削除・レセコンで直した・送り直しを出さない`・`14.16_送信の間は窓の操作を押せず、二度押しでも要求は1件`・`14.16_UI-7-6_窓を［やめる］で閉じると…窓を開き直すと新しい idempotencyKey…`。
- 対策（#543 の画面・#1039。`billing-link-m3-ui.md` 14.5・14.6）：「不明」では照会だけを出し、送る・送り直す操作もレセコンで入れる案内も出さない。送った結果が分からなければ、同じ鍵・同じ本文の確かめ直しだけを出し、「1つも送っていません」と書かない。会計済みで未送信の受付では送信をすすめず、手で入れる前にレセコンの会計に入っているかを確かめさせる。削除の状態が不明なら照会、残っている・届かなかった・拒まれたなら送り直しを出す（PR #934 の時点ではなかった操作）。
- 確かめている試験（#543・#1039）：中途送信画面 `MD-V10（画面の側だけ）_不明では照会だけを出し…`・`14.5・MD-V12_…：「1つも送っていません」と書かず、確かめ直しは同じ鍵・同じ印・同じ本文で送る（HZ-107）`（3件）・`14.5_送信の間は窓の操作を押せず、二度押しでも要求は1件`・`MD-V14（文だけ。形は画面の確認）_会計済みで未送信の受付では、すすめない文を画面と窓の両方に出す`・`MD-V15_相違…`・`14.6_削除の状態 … では［…］を出し、新しい内容の送信を出さない`（不明の照会は送った先と本文まで、残っている・認証の失敗は操作が出ることまで）／中途送信画面実装 `HZ-107_…主な操作の［照会］・直しの操作に置く`（相違・不明・送った後の変更）・`14.6_中途データの照会の結果が分からなければ、同じ鍵でもう一度照会する…`・`14.6_…では、送る・送り直す操作を出さない`（送信中・一部だけ登録・受理）・`MD-V14_会計済みで未送信なら、送る操作を主の形にせず…`／中途止まる理由 `MD-V14・HZ-107_会計済みで、手で入れるしかない理由だけなら…`・`HZ-107_同じ日の別の受付で送っているときは、レセコンに入っていると言い切らず…`／中途直し画面 `14.6_削除の状態 … は黙らず、要対応の文と［削除を送り直す］を出す`・`14.16_14.6_削除がレセコンに拒まれた（rejected）ときは［レセコンで直した］と［削除を送り直す］を出し、削除し直しの本文は削除の送信を指す`／`Issue1039ResendBlockerTests` の `E2_an_inquiry_of_an_unknown_send_is_not_stopped_by_an_open_correction_draft`・`E2_the_same_attempt_key_returns_the_current_state_even_after_a_draft_opened_and_a_wrong_patient_is_record_context_mismatch_first`／`Issue543ContentsVersionTests` の `MDV7_3_the_same_key_and_body_after_the_contents_changed_still_returns_the_current_state_200_and_sends_once`。
- 対策と確かめている試験（PR #1067 の動作確認 M1。`billing-link-m3-ui.md` 14.5）：結果が分からない送信の確かめ直しが断られても、「1つも送っていません」と書かない（最初の送信が受理されていることがあり、信じて手で入れると二重になる）。読み直した中途データの状態を見るよう書き、「受理」「送信中」「不明」なら手で入れさせない。レセコンの一覧を読めない 503 では、分からないままにして同じ鍵の確かめ直しを残す。中途送信画面実装 `14.5_HZ-107_確かめ直しが …：受理されているのに「送っていません」と書かず…`（9件：403・404・400・409 の6種）・`14.5_HZ-107_確かめ直しが断られた後、状態の読み直しが終わるまで、古い「未送信」を出さない`・`14.5_HZ-107_窓を閉じた後の［送られたか確かめる］が 403 でも、同じ文にする`・`14.5_HZ-107_確かめ直しでレセコンの一覧を読めなければ（503）…`。削除の途中・不明の間は、病名を比べてレセコンで直す注意も出さない（同 `削除の状態 … を見出しに出す…` の `unknown`・`deleting`）。
- 対策と確かめている試験（PR #1067 の臨床安全 M1・画面の確認 M1・動作確認 M1。`billing-link-m3-ui.md` 14.3・14.5）：中途データの送信・削除の結果が分からない間（台帳の送信が不明・送信中、削除が不明・送信中。この画面から送っている間と、応答が届かず送れたか・削除できたか分からない間。窓の中も閉じた後も）は、「ZERO から送らない検査」の枠も「まだレセコンに入れないでください」にする。検査だけを手で入れると、後の照会がそれを ZERO の送信と読み、処方・病名が漏れたまま「受理」になりうるため。送れたか分からないまま窓を閉じた後は、「未送信」「1つも送っていません」・すべてをレセコンで入れる案内も出さない。中途送信画面実装 `HZ-107・HZ-171_中途データの…の間は、送らない検査の枠も入れないよう書く`（送信の不明・送信中、削除の不明・送信中の4件）・`HZ-107・HZ-171_送っている間と、送れたか分からない間は、窓の中の枠も、窓を閉じた後の節の枠も…`・`HZ-107_送れたか分からないまま窓を閉じて読み直したら手で入れるしかない理由ができていても…`・`HZ-107_確かめ直しが断られた後、状態の読み直しが終わるまでは、枠も入れないよう書く`・`HZ-107_削除の応答が届かず、削除できたか分からない間も、枠に入れないよう書く`。
- 対策（#1309。`billing-link-m3-ui.md` 14.5・14.6、`diseases-ui.md` 14.16）：
  - 削除・［レセコンで直した］・削除の送り直しは、500 系（符号の有無を問わない）と通信の失敗を「結果が分からない」とし、「何も変えていません」「できませんでした」と書かず、同じ鍵・同じ本文で確かめ直す。
  - その確かめ直しが断られても（403・404・400・409）、「していない」と言い切らず、読み直した状態で確かめるまでレセコンで手で直さないよう書く。
  - 結果が分からない操作があるときは、台帳を読み直せなくても節 3 に注意と同じ鍵の確かめ直しを残し、読み直す前の状態・表・ほかの操作は出さない。
  - 送信・削除・削除の送り直しに 200 が返っても、レセコンでの結果は不明のことがある（同じ鍵の要求には今の状態が返る）。台帳を読み直せるまで、節 3 に「手で入れない（直さない）」注意を残す。送信が受理なら、受理したことも残す。台帳を読めた後にまた読めなくなったときは、読めた台帳の状態で決める（下の #1326）。
  - この画面から送った削除の結果が分からない間と読み直しの間、拒否・未送信（前回は届かなかった）でレセコンに中途データがないときは、病名を比べてレセコンを直す指示を出さない。
  - 符号14 の拒否で、すべてをレセコンで入れる案内を出すときは、まだ入っていないこと（会計済みの受付では、会計に入っているか）を先に確かめさせる。送り直した結果が分からない間は、この案内を消す。
- 確かめている試験（#1309）：
  - 中途不明画面受入：`［%s］が %s：「何も変えていません」「できませんでした」と書かず…`（3操作×500・502・504・符号つきの500）・`［%s］が %i の後、確かめ直しが %i %s で断られても、「していない」と言い切らず、確かめるよう書く`・`【回帰】［%s］が最初の送信で 409 なら…`（広げすぎないこと）・`種 %i（%s）`（失敗と読み直しの順番を入れ替える）・`PR #1067 動作確認 R7_削除できたか分からない間（%s）は、病名を比べてレセコンを直す注意を出さない…`・`確かめ直しが %i %s、台帳の読み直しが %s：注意が残り、「送っていません」「未送信」と出さない…`。
  - 中途不明画面：`14.5・14.16：…` の `describe` の全部（直しの操作の確かめ直しが断られて読み直しも失敗、結果が分からないまま読み直しに失敗、送信の窓を閉じた後、読み直しが終わるまで古い状態と指示を出さない、削除の送り直しの結果が分からない間は前の削除の指示を並べない。結果が分からない操作がなければ節を残さないこと）・`同じ世代の送り直しでは直らないので、すべてをレセコンで入れるよう案内し…`（未会計の受付で、まだ入っていないことを先に確かめさせる）・`HZ-107_会計済みなら、レセコンで会計に入っているかを先に確かめさせる`・`HZ-107_送り直した結果が分からない間は、すべてをレセコンで入れる案内を消す`。
  - 中途不明画面（200 の後）：`14.5・14.16：200 が返っても、台帳を読み直せるまで「手で入れないで」を残す…` の `describe` の全部（送信は最初・窓の中の確かめ直し・台帳を読めない間の確かめ直しの3通りに、不明・送信中・受理・拒否の4つ。直しの操作は3操作に3通り。読み直しが遅れて成功したときの完了の知らせとフォーカス。読み直しが終わるまで古い状態と指示を出さないこと）・`UI-7-6：台帳の読み直しが続けて失敗しても…` の `describe` の全部・`14.8_病名の取消の注意は、レセコンに中途データがある・ありうるときだけ出す…`（4件）。
  - 壊して確かめた（PR #1317。500 系から読み直しの間までの数は、200 の後の試験を足す前の版で測った）：500 系を 503 だけに戻すと42件、確かめ直しの断りに最初の断りの文を使うと17件、読み直しの失敗で節 3 を外すと16件が落ちる。削除の結果が分からない間・読み直しの間にも指示を出す形にすると、それぞれ3件・1件が落ちる。200 の後の注意は、送信の受理だけ外すと3件、受理以外だけ外すと9件、直しの操作で外すと14件が落ちる。レセコンに中途データがないときも病名の指示を出すと3件が落ちる。
- 対策（#1310。`billing-link-m3-ui.md` 6.3、`visit-flow.md` 14.3）：見出しの内訳は、列の文字・絞り込みと同じ言葉で、1つの行を1回だけ数え、合計を件数と同じにする。当てはまらない行を、具体的な名前の区分に落とさない（「そのほか」に数える）。会計連携の列を「生年月日・性別」のすぐ右に置き、1366 の幅では横に送らずに全部読めるようにする。状態の列が会計連携の列に掛かる幅では、見出しの行に「会計連携の列の一部が状態の列に隠れています（横に送ると見えます）」を出す。
- 確かめている試験（#1310）：
  - 内訳（`web/src/reception/billingAttention.acceptance.test.tsx`）：「#1310 受入条件1・HZ-107：要対応の内訳は、…」（一部だけ登録・警告つき受理・会計待ちが付いていない行を「前回届かなかった」に数えない）、「#1310 画面の設計2節：…」の2つの `describe`（2つの状態を持つ行は1回だけ、削除済みの中途データの送信の状態は数えない）、「#1310 受入条件1：どの状態の組み合わせでも、…」（来院と中途データの状態の、900 を超える組み合わせで、列・絞り込み・内訳が食い違わず、「そのほか」が出ない）、「#1310 受入条件1（画面）：…」（見出しの文の全体と絞り込みの行の数）。
  - 列の置き方：`web/e2e/reception-billing-column.e2e.ts` の「#1310 受入条件2・3・HZ-107・HZ-010：…」（12件。1366×768・1366×660・1920×1080、縦のスクロールバー 17px のあり・なしで、横に送る前に全行の会計連携が全部読める）・「#1310 画面の設計1節・HZ-107：…」（11件。1366 より狭い幅で、状態の列が掛かるときだけ補足の文が出て、送れば全部読める。見出しの要対応の件数はいつも出る）、`web/e2e/reception-first-view.e2e.ts` の「PR #872 S1・M1・…」（4つの日と3つの大きさの12件。横に送る前は全行が全部読め、1366 の幅で右の端まで送った位置では、左に留めた列に隠れる幅が 8px（1字の半分）以下）、`web/src/ui/Table.stickyEnd.test.tsx` の「#1310 画面の設計1節：…」（留め方の順と、掛かっているかの判定）。
- 対策（#1326。`billing-link-m3-ui.md` 14.5、`diseases-ui.md` 14.16）：
  - この画面から何も送っていなくても、最後に読めた台帳で中途データの結果が片付いていなければ、台帳を読み直せない間、節 3 に注意を残す。送信が不明・送信中・相違、または中途データの状態がない応答なら「レセコンに手で入れないでください」、削除が不明・送信中・知らない値なら「レセコンの中途データを手で直したり入れたりしないでください」。相違は、送ったものと内容の違う中途データがレセコンにあり、手で入れると同じく二重になるので残す。
  - 前に読んだ状態・表・ほかの操作は出さず、確かめる手は［状態を読み直す］だけにする。
  - 読み直せなくなったときに、まだ送っていない送る窓・削除の窓は閉じて捨て、開きかけの送る窓は開かない（注意の手前に重い操作を残さず、読み直せたときに古い内容の窓を開き直さない）。送っている間の窓が開いていれば、フォーカスを後ろの注意へ移さない。
  - 結果が分かっていた受付（未送信・受理・警告つき受理・一部だけ登録・拒否と、削除の結果が分かっている状態）と、読み直した受付が別の患者のものだったときは残さない（HZ-106）。
- 確かめている試験（#1326）：
  - 中途未読台帳受入（照会の後）：`照会が %s：二度押しでも照会は1件…`（5件。「不明」の受付で［中途データを照会する］を押し、答えが200（受理に変わった・不明のまま）・409 の2種・404 で、続く自動の読み直しが失敗する）・`照会が %s（自動では読み直さない）…`（3件。応答なし・504・403 の後に、押した［状態を読み直す］が失敗する）。
  - 中途未読台帳受入（開いた時から）：`%s（読み直しの失敗：%s）…`（12件。開いて［状態を読み直す］を押し、失敗させる。不明は失敗の仕方6通り、送信中・削除の不明・削除の送信中は500と通信の失敗）・`%s でも、注意が残る`（不明で、会計済みの受付と見るだけの職員）・`読み直しが続けて失敗しても、待つ間も…`・`開いた時は受理でも、最後に読めたときに削除の結果が不明へ変わっていれば…`・`読み直せて「不明」のままなら…`。
  - 中途未読台帳受入（広げすぎないこと）：`【回帰】最後に読めたときに結果が分かっていた（%s）…`（9件）・`不明 → 読み直しの失敗 → 読み直せて %s と分かった…`（3件）・`…別の患者のものだったら、何も残さない…`・`…%sを開いたら、前の受付の注意を持ち越さない…`（2件）・`…遅れて失敗しても、その画面に注意も失敗も出さない`・`種 %i`（4件。読めた・読めない・照会・別の患者の受付が返る、の順番を入れ替える）。
  - 中途不明画面 `14.5：最後に読めた台帳で結果が片付いていなければ…` の `describe` の全部（相違・状態がない応答・知らない削除の状態で残すこと。この画面からの操作の結果も分からないときに同じ注意を重ねないこと。照会が504で、台帳も読めず、読めた後にもう一度照会すると同じ鍵で送ること）・`14.5：窓を開いている・開こうとしている間に台帳を読み直せなくなったら…` の `describe` の全部（7件。相違で送り直す窓を開いた後・内容を読んでいる間・送っている間、未送信の送る窓、削除の窓）／中途止まる理由 `14.5：台帳を読み直せない間に残す注意は…` の `describe` の全部（状態ごと）。
  - 壊して確かめた（PR #1331 の本文の数）：この直しを戻すと52件（うち受入テスト36件）、残す状態から送信中を外すと6件、相違・状態がない応答・知らない削除の状態を外すとそれぞれ2件、結果が分かっていても残すと34件が落ちる（窓の試験を足す前の版で測った）。窓の扱いを戻すと7件が落ちる。
- 対策（#1330。`billing-link-m3-ui.md` 14.5）：台帳を読み直せない間の節 3 に、次も残す。
  - 最後に読めたときに、レセコンの受付の取消が結果待ちだった：「レセコンに手で入れないでください（取り消す受付に入るおそれがあります）」。
  - 送信が 409 で断られ、続く読み直しも失敗した：最後に読めた台帳が「未送信」でも、断られた理由（取消の結果待ち、ほかの操作が既に送っている、レセコンに中途データが残っている・既にある）に合う注意。どれも「1つも送っていません」と書かない。読み直しが終わるまで、前に読んだ状態を出さない。
  - `receipt-medical-data-exists` の注意は、台帳を一度読めて「未送信」などのままでも、また読めなくなれば残す（台帳は、ZERO から送っていない中途データのことを知らない）。台帳が受理・一部だけ登録・不明などに進んでいれば、台帳の状態で決める。
  - 削除・削除の送り直し・［レセコンで直した］・送信を送っている間の窓。答えが届かなければ、注意と同じ鍵の確かめ直しを残す。読み直せても、窓を自分から開き直さない。
  - ほかの照会の答えが届いても、開いている窓の後ろへフォーカスを移さない（窓の後ろの操作を Enter で動かさせない）。
- 確かめている試験（#1330）：
  - 中途停止注意受入の全部（229件。注意が残る、広げすぎない、送っている間、409 の10種類、順番を入れ替える `種 %i`）。
  - 中途不明画面 `14.5：送信が 409 receipt-medical-data-exists で…`・`14.5：送信が 409 で断られた後の表示…`・`UI-7-6：ほかの窓を開いている間に…` の `describe` の全部／中途止まる理由 `14.5：…（#1330。HZ-107・HZ-106）` の2つの `describe`。
  - 中途通し `#1330・HZ-107・UI-6-2・UI-7-6：…`（1366×660 と 1366×768 で、いちばん長い注意の全体と［状態を読み直す］が同時に見え、フォーカスが注意に置かれる。断りの答えと台帳の失敗はブラウザの側で差し替えた）。
  - 壊して確かめた（中途停止注意受入・中途未読台帳受入・中途不明画面・中途止まる理由で数えた）：15か所を1つずつ壊し、どれでも試験が落ちた。取消の結果待ちの注意を外すと 40 件、対応の変更の注意を外すと 31 件、409 の後の注意をすべて外すと 97 件、`receipt-medical-data-exists` を読めたら捨てると 5 件・受理と読めても残すと 4 件、送信を送っている間に節を残さないと 10 件、削除などを送っている間に節を残さないと 15 件、照会の後のフォーカスが窓を見ないと 9 件、下見の失敗で対応の変更を忘れると 2 件。残りの6か所は実装の PR の本文
- 対策と確かめている試験（#1327、［レセコンで直した］が 409 `contents-changed` で断られた後。`diseases-ui.md` 14.16）：読み直した状態が不明・送信中などの間は、「中途データの状態を確かめてください」と書き、レセコンを直す・消す指示を出さない。画面の受入テスト `correctionContentsVersion.acceptance.test.tsx` の `追記 B_%s：読み直した状態が %s なら、状態を確かめるよう書き…`（最初の送信と確かめ直しの2通りに、送信の不明・送信中、削除の不明・送信中・削除済み（送り直しが要る）・届かなかった、受付の取消、レセコンの受付の取消済み・結果待ち）・`印は残っているが［レセコンで直した］が出ない状態（削除が不明）なら、状態を確かめるよう書く`（記録が 200 の後）。結果が分からない間の確かめ直しは、台帳を読み直して印が替わっても、同じ鍵・同じ印・同じ本文で送る（同 `結果が分からない間に台帳を読み直して印が替わっても…`）。
- 対策（#1382。`billing-link-m3.md` 12.4・12.13 の8、`billing-medical-data.md` 6.2）：
  - レセコンの受付の取消が結果待ち・不明の間は、中途データの同じ世代の送り直しも、最初の送信と同じ 409 `visit-cancellation-unsettled` で止める（何も書かず、相手に送らない）。自動の送り直しも止まり、取消の結果が分かっても自動では再開しない（職員が送り直す）。
  - 中途データの照会は、中身を送らないので止めない（止めると「不明」が片付かない）。
  - ほかの職員が先に送って受理・不明になっている受付では、取消の状態でなく中途データの状態（`already-accepted`・`inquiry-required`）を答える。`visit-cancellation-unsettled` への画面の文は「1つも送っていません」で、信じて手で入れると二重になるため。
  - 来院の送り直しには足していない。取消を送れるのは来院が受理された受付だけで、受理された来院の送り直しは 409 `already-accepted` で止まる。
- 確かめている試験（#1382）：
  - `Issue1382ResendWhileCancellingTests`（模擬のレセコンにつないだ API の試験。中身は栄養指導）：
    - 止まること：`RC1_…`（不明。「残っている」と分かれば同じ中身で送れる）・`RC2_…`（取消の照会の結果待ち。レセコンの側で手で取り消した受付に中途データが入らない）・`RC3_…`（送る前の一覧を読む間に不明になる）・`RC4_…`（中途データが拒まれた後に取消を送って不明になる順番。2件）・`RC5_…`（自動の送り直し。止まった記録が1行残り、繰り返さない）。
    - 止めすぎないこと：`RC6_…`（取消が拒まれたと分かっている）・`RC7_…`（中途データの照会）・`RC8_…`（同じ鍵の確かめ直しは今の状態を返し、もう一度送らない）。
    - 来院の送り直し：`RC10_…`（結果待ち・不明のどちらでも相手に届かない）。順番：`RC11_…`（照会と送り直しを乱数で並べる。種 1382・13821）。権限と患者の照らし（`RC9_…`）は HZ-106。
  - `Issue1382ResendOrderTests.HZ107_while_the_cancellation_is_unknown_a_resend_of_medical_data_another_staff_already_sent_answers_the_state_of_the_medical_data`（受理・不明の2件）。
  - 画面（偽のサーバー）：中途送信画面実装 `#1382_HZ-107_拒否の後の送り直しが、レセコンの受付の取消の結果待ちで断られたら…`（窓を閉じて理由を書き、もう一度送らない）／中途停止注意受入 `%s が 409 %s で断られ、読み直しも失敗（%s）：…` に足した「拒否の後の送り直し」と `visit-cancellation-unsettled` の組（読み直しが 500・通信の失敗の2件。手で入れないよう書く注意が残る）。
  - 壊して確かめた（PR #1395 の本文）：確かめを外すと RC1〜RC5・RC11 の8件、中途データの状態より先に答えると `Issue1382ResendOrderTests` の2件、中身の比べの後に移すと RC4 の2件、入り直しで確かめないと RC3、照会も止めると RC7 が落ちる。
- 対策（#822。`billing-link-m3-ui.md` 14.3・14.5）：
  - 対応づけ・来院の送信・会計済みの窓は、送っている間に実行を続けて押しても1回しか送らない。
  - 確かめ直しが断られた後の「手で入れないで」の対象を、「下の表の内容」に絞る（送らない検査まで入れるなと読ませない）。送らない検査を入れてよいかは、その枠の文が答える。
  - 受理を見込める間は、送らない検査の枠に「中途データが受理された後に」と順番を書く。先に手で入れると、送る前の確かめが 409 `receipt-medical-data-exists` で送信を止めるか、届いていない送信の後の照会が、手で入れた分を ZERO の送信と読む。出す条件は HZ-168。
- 確かめている試験（#822）：会計器受入「【回帰】［$name］の窓は、送っている間に実行を続けて押しても、1回しか送らない」（3つの窓。送っている間は Esc でも閉じない）・「「手で入れないで」の知らせは、対象を「下の表の内容」に絞る…」（送信の応答が届かず、確かめ直しが 403 の場面の文）・「状態の移り変わり：送っている間は「まだ入れないで」、…」・「状態の移り変わり：送れたか分からなくなったら、…」（順番の文を残さず「まだレセコンに入れないでください」に替わる。窓の中と、閉じた後）／中途送信画面実装 `14.5_HZ-107_確かめ直しが …`（断られ方ごとに、絞った文）。
- まだ確かめていないこと：
  - #822 の分（残る危険）：
    - 確かめ直しが断られ、台帳は読めて中途データの内容だけ読めないと、「下の表の内容を」と書くのに、その表が画面にない（コードを読んだ判断。この組み合わせの試験はない）。
    - レセコンが内容を断った拒否（符号13・14 以外）の後に、処方・病名の追加・検査・栄養指導だけが変わった受付では、画面が内容の変更に気づかず（HZ-111 の、符号14 の案内と同じ判定）、順番の文を出さずに「レセコンで入れてください」と書く。先に検査を入れると、次の送信は 409 `receipt-medical-data-exists` で止まる作り。この場面を通した試験はない。
    - 会計まで済ませた分も、送る前の確かめで見つかるかは、実際の ORCA で確かめていない（`billing-medical-data.md` 7.2）。
  - #1309 の分：本物の中継機の時間切れによる 502・504 と、レセコンの時間切れによる 200 の「不明」は試していない（画面へ返る応答をブラウザの側で差し替えて代えた）。通し試験（Playwright）はない。結果が分からないまま画面を開き直す・患者を切り替えると、同じ鍵の確かめ直しは失われ、後は台帳の状態を読んで確かめることに頼る。
  - #1326 の分（残る危険）：
    - 受付を開いて最初の読み込みから失敗すると、状態を1度も知らないので、注意は出ず、読み込みの失敗だけになる。注意が残っている間に画面を開き直し、そこで読み込みに失敗したときも同じ。
    - 注意は最後に読めた状態で決める。その後に別の職員の操作や自動の送信で状態が変わっていても、読み直せるまで分からない（最後が「未送信」なら注意は出ない）。最後が「受理」だった受付でも、読み込みの失敗だけになり、受理だったことも手で入れないことも画面に残らない。
    - 模擬のレセコンに本当に「不明」を返させた通しは流していない（台帳の応答をブラウザの側で差し替えて代えた）。
  - #1330 の分（残る危険）：
    - 削除・［レセコンで直した］・削除の送り直しが、最初の操作で 409 で断られ（別の職員が先に削除している、など）、続く台帳の読み直しも失敗すると、節 3 ごと消え、断られた理由も残らない。前からあり、直していない。
    - `receipt-medical-data-exists` で断られた知らせは、画面を閉じて開き直すと消える（台帳を読めても「未送信」としか出ない）。次の送信はサーバーがまた断るが、手で入れることは止められない。
    - 409 の答えと読み直しの失敗は、偽のサーバーとブラウザの側の差し替えで作った。2人の職員が本物のサーバーで同時に操作した通しは流していない。
  - #1382 の分：
    - 実際のレセコンが、取り消した受付への中途データを拒むかは確かめていない（模擬のレセコンだけ）。
    - 本物のサーバーのこの 409 が本物のブラウザの画面に出ることは、PR #1395 の動作確認で手で見ただけで、通し試験はない。
    - 最初の送信では、取消の確かめが「既に送っている」より先に答える（前からあり、直していない。PR #1395 のコードの推奨 R1。コードを読んだだけ）。別の職員の送信が受理された後に取消が不明になり、「未送信」のままの古い画面から送ると、相手には送らないが、画面は「1つも送っていません」と書く。続く読み直しで台帳の状態が出て、読み直せないときも手で入れないよう書く注意が残る。
  - 符号14 が実物の ORCA の中途データでもいつも医師コードの誤りを指すかは、確かめていない（模擬のレセコンだけ）。符号14 の案内でレセコンに手で入れた後も、ZERO の状態は「拒否」のままで送り直しも押せる（#1022）。別の職員がもう一度手で入れるのは、「まだ入っていないことを確かめてから」の文だけで守る（ZERO からの送り直しは、送る前の確かめでレセコンに中途データがあれば 409 `receipt-medical-data-exists`。この場面を通した試験はない）。
  - 受付一覧を右の端まで送った位置で、会計連携の最初の字が隠れうる（#1310）：左に留めた列（患者ID・氏名・カナ）の下に、会計連携の左の端が入る。通し試験の日（1366×768・1366×660）で測った幅は、短い日が 0px、氏名10字・カナ12〜13字の日が 4px で、最初の字は読める。担当医・診療科の名前が試験のデータより長い日は、1字以上隠れうる。そのとき「未送信」が「送信」、「未結び付け」が「結び付け」と、逆の意味に読める。その長さの名前では試験していない。横に送る前の位置では全部読め、送る前には［会計連携を開く］の先でも状態を読めるので、受け入れる（【推測】担当医・来院を見に右へ送ることは、会計連携を読むことより少ない。画面の設計の相談への答え2の2節）。
  - 1366 より狭い幅で、会計連携の列が状態の列の下に隠れる（#1310。隠れる幅と条件は HZ-010）：横に送る前は、文の途中までしか読めないか、まったく読めない。気づく手がかりは、見出しの行の補足の文と「会計連携の要対応：N件」だけ。氏名・カナの長い日の 1093×614（スクロールバーなし）では、列のほぼ全部が隠れるのに、補足の文は「一部が」と出る（文は画面の設計どおり。PR #1324 で見直しの要否をレビューに出した）。
  - 「会計待ちが付いていない」「前回届かなかった」だけを出す絞り込みはない（#1310）。見出しの内訳で件数は分かるが、行は「会計連携の要対応だけ」から探す。
  - 会計連携の列の幅は、ヘッドレスの Chromium の字体で測っただけ。長い日の 1366×768 では、列の右の端と状態の列の間が 3px しかなく、実際の Windows の字体では、狭める形に変わるか、列が隠れうる（測っていない。#1310）。
  - 確定と同時の送信の状態（`automaticSend`）は API の応答（受付一覧の行と会計連携の画面の読み）までで、画面にはまだ文がない（`billing-link-m3-ui.md`、`billing-automation.md` 9節）。`blocked`（会計済み）・`expired`（日付をまたいだ）で送られなかったことは、画面では中途データの「未送信」としてしか見えない。
  - 背景の処理が31日より長く止まった、診療日の31日より後に記録を確定した受付は、今も `automaticSend` が `null` のまま抜ける。31日は【推測】（`billing-automation.md` 8.1）。背景の処理が止まっている間も `null` のまま（同 11節の7）。
  - 前の日の受付に残した `expired` は、今日の受付だけの受付一覧には出ない。前の日の受付を開いたときと照合で気づくことに頼る。
  - 「他端末使用中」の自動の送り直しは、会計済みになった受付でも止まらない（`billing-automation.md` 11節の10）。
  - 中途データの「不明」（MD-V10）は画面の試験だけで確かめた。通し試験から模擬の相手に時間切れを起こす手段がない（PR #1067 の「確かめていないこと」）。削除が届かなかった（`not_delivered`）ときの［削除を送り直す］は、中途不明画面受入の直しの操作の試験（#1309）で押して確かめた。
  - M3 の対策（ADR-0035。持ち主の設定、送る前の確かめ、照会の比べと「相違」）はすべてまだ試験がない（BL-2・BL-3 で置く）。
  - `zero` で、送る前の確かめと送信の間（数秒）に ORCA で保険組合せ違い・会計済みの受付ができると止まらない。照合（BL-6）で「レセコンにだけある受付」として見つけるまで二重の受付が残る（ADR-0035 決定6）。照合を `zero` の医療機関でいつ回すかは、手での実行は #432（BL-6）、自動の実行は #434（BL-8）で決める。
  - 画面（画面B の「不明」と「受理」の見た目、照会の前に送り直しを出さないこと）は、#246 の API の PR では作っていない（画面B は別のチケット）。2つ目の受付の印は API（`sameDayVisitSubmittedElsewhere`）まで。
  - 実際のレセコンが相手の側で遅れて処理する場合（`visit-flow.md` 9.2）は、実接続（M4）で確かめる。取り消しの合図に従わない部品は、BillingLink の待ちは切れるが後ろで送り続けうる（`billing-link.md` 13節の8）。
  - 2つ目の来院のレセコンへの送り方と、レセコンで職員が直接登録した来院を照会が `found` と読む場合は M4 で決める（`visit-flow.md` 13節の10）。M3 で診療行為・病名を送るときも、2つ目の受付で確定した記録は来院の登録がないため ZERO から送れず、レセコンで直接扱うことになる（PR #251 の臨床安全の再レビューの推奨4。HZ-111）。
  - 2つ目の受付は、受付一覧の会計連携の列で「未送信」（基本の見た目）のまま残り、普通の未送信と見分けられない（14.3）。医事職員が送るべき行と読んで毎回 409 を見るか、「レセコンで直接扱う分」と覚えて、本当に送り忘れた別の未送信を見落とす。レセコンで直接扱ったかを ZERO に残す手段もない（PR #251 の臨床安全の再レビューの推奨2。一覧の行を別の文字で出す。#246・#247 の画面に入らず（会計連携の画面Bは2つ目の受付を示すが、受付一覧の行は普通の「未送信」のまま）、#253 の申し送りに残っているので、#253 で扱う）。
  - 「鍵ごとに送信は一つ」と、409 の本文に同じ患者の他の受付の `encounterId` を返してよいことは、M2.5 で患者の対応を付け替えられないことを前提にしている。M3 で付け替え（5.3）を作ると、同じ日・同じ診療科に付け替え前と後の送信が同じ患者番号で並びうる。そのとき正しい患者の送信が索引で止まり 409 の `encounterId` が別の患者の受付を指す、照会の `found` が付け替え前の誤った送信の来院を指す、が起きうる（PR #251 の臨床安全の再レビューの推奨3、セキュリティのレビューの推奨1）。409 の本文の `encounterId` は同じ患者のときだけ返す形にした（対策の3つ目）ので、別の患者の受付を指すことはない。索引で正しい患者の送信が止まることと照会の読み方は残るので、付け替えの設計で一緒に見直す（`visit-flow.md` 13節の11）。

### HZ-108 受付を別の患者で作り、その誤りが記録・会計に伝わる

- 起こりうること：医事職員が受付の窓口で、同姓同名・同じ読みの別の患者を選んで受付を作る（HZ-001・002 の選び間違い）。受付の患者が、そのまま記録（`clinical_record.patient_id`）と会計連携の送信の患者になるので、医師はその受付から開いた別人の診察画面に書く。
- 害：別人の診療録に所見や計画が残り、別人の会計に診療が付く。医師が下書きを作った後に誤りに気づいても、M2.5 では受付を取り消せず下書きも捨てられないので、来院していない患者に「受付あり・最終来院日」（`IPatientVisitInfo`）と下書きが残る。
- 対策：受付は患者を開いてから作る（患者を開く段の守りは HZ-001・002）。受付一覧の行に生年月日と同じ読みの印を出す（REQ-105 の1、UI-3-10、`visit-flow.md` 14.3、`patients.md` 5節）。受付の段の見出し・帯2・完了の知らせ（「受付しました：患者ID・氏名…」）に患者を出す（`visit-flow.md` 14.4）。診察画面の帯2に開いている患者を出す（HZ-006、#88）。画面を開いただけ・診察を始めただけでは記録を作らない（14.6）ので、医師が書き始める前なら受付を取り消せる。
- 確かめている試験：受付API `REQ105_1_every_list_row_carries_its_own_patients_current_identity_even_for_look_alike_patients_and_after_a_correction`・`REQ105_1_list_rows_show_same_kana_and_mark_flags_and_the_current_version_values_after_a_correction`（一覧の行の識別情報と印）・`REQ103_7_marked_patient_needs_an_explicit_choice_and_the_409_names_the_other_patient`（印のある患者は選ばせる）・`REQ103_4_two_clerks_accepting_the_same_patient_at_the_same_time_yield_one_created_and_one_409`・`REQ103_double_submit_with_the_same_request_id_returns_the_first_result_and_a_different_content_is_409`・`REQ103_concurrent_double_submit_with_the_same_request_id_creates_one`（同時の受付・二重送信。#244 の PR で同じ日のロックを外して流すと、同時の二重送信の試験は落ち、2人の同時の受付の試験は単独で3回流して3回とも落ちた。ただし受入試験をまとめて流した1回では通ったので、2人の同時の受付の検出は要求の重なり方に頼る）・`IPatientVisitInfo_a_cancelled_encounter_is_not_counted_so_the_patient_is_opened_without_appointment_and_has_no_last_visit`（取り消した受付で「来院あり」にしない）
- 作った対策（本日の受付。#1302、`patient-today-encounters.md` 8節の残る危険4・9.1・9.3）：患者を開いて本日の受付が出たとき、その受付は、同じ読みの別の人を取り違えて作ったものかもしれない。「この方は受付済み」と言い切る文を出さず、受付ごとに受付時刻・診療科・担当医を出して、来院した方の話と照らせるようにする。担当医の名前が読めなければ「（名前のない職員）」と出す。
- 確かめている試験（#1302）：本日受付受入「TE-11：受付の時刻・診療科・担当医・来院の種類・状態と件数が出て、…」（言い切る文がないことも）・「TE-25：…」（札と段の行で、受付ごとの値が入れ替わらない）・「TE-27：…」（同じ読みの患者がいるときの文。HZ-001）。
- まだ確かめていないこと：
  - 残る危険（#1302）：取り違えて作られた受付を、後から来た本人のものと読んで続きへ進むと、別の人の予診などを本人の値として読む。時刻・担当医の話が偶然合う、または照らさずに進めば気づけない。
  - 画面の側の対策は、受付画面の試験（「REQ-105-1：各行に、その行の患者の識別情報と受付の項目を10列で出し…」「REQ-103-2・3・6：選んだ4項目と開いている患者を送り…」「REQ-103-7：同一人物の疑いの印がある患者は、段を開いた時点から選択を出し…」「REQ-103-7・REQ-204-3：［相手の患者を開く］で…入力した診療科などを引き継がない」）と通し（受付）で確かめた（#244）。偽のAPIと少数の患者で見ただけで、患者が多い日の一覧の行と識別情報の組は、サーバーの試験（上の受付API）に頼る。
  - 画面が 409 `identity-link-acknowledgement-required` を示さずに `identityLinkAcknowledged=true` を送っても、サーバーでは見分けられない（守りは画面にしかない。#257 の臨床安全の推奨7）。画面は印のある患者で段を開いた時点から選択を出し、選ぶまで送らない（受付画面の試験）。画面を通らない呼び出しの守りはない。
  - 下書きの破棄と、確定した記録の取消・正しい患者への書き直しは #422 で作った（`record-corrections.md`、ADR-0037。HZ-105・HZ-118〜123）。取消は書き直しを自動で行わず、書き直しは同じ診療日の、別の患者の受付へだけ写せる。取消した記録の行は受付ごとの一覧に残り、過去の記録の一覧では既定で出ない。試験：取消受入 `HZ108_REQ323_1_3_voiding_with_a_reason_adds_a_voiding_row_keeps_the_version_and_does_not_change_the_encounter`・`HZ108_REQ323_4_voiding_does_not_rewrite_automatically_and_the_rewrite_copies_the_voided_version_into_a_new_unfinalized_draft_of_p1`／版と履歴 `HZ108_REQ323_2_a_voided_record_is_hidden_from_the_history_by_default_and_shown_with_the_voiding_when_asked`／受付と会計 `HZ108_H1_when_every_record_of_a_finished_encounter_is_voided_the_status_stays_the_list_marks_it_and_the_encounter_can_be_cancelled`。画面と本物のブラウザの通し（P1・P1'）は #422 の画面の作業で置く（まだない）。
  - 確定した処方の取消は #540 で作った。記録と処方をすべて取消した「診察終了」の受付は取り消せ、生きている処方が1つでもあれば止まる（`X9_*`・`X10_*`。HZ-138）。受付一覧の「処方はすべて取消」（`prescriptionsAllCancelled`）は、同じ読みの P1・P1' の受付で、取消した P1' の行にだけ出て P1 の行には出ず、同じ受付に生きている処方が残れば出ない（受付の印 `HZ141_HZ108_correction_in_progress_and_all_cancelled_marks_appear_only_on_the_row_of_the_corrected_or_cancelled_encounter`・`HZ108_all_cancelled_mark_is_not_shown_while_another_prescription_of_the_same_encounter_is_live`）。
  - 予約から受付を作る経路（#306）では、患者を選ぶ時点が受付の窓口から予約を作る時点（多くは電話）に移り、予約の患者の誤りが受付に伝わる。その経路は HZ-205 に書いた。
  - レセコンの受付から ZERO の受付を作る・結び付ける経路（持ち主が `receipt_system`。ADR-0035、`billing-link-m3.md` 6.4。BL-3 #429）：患者はレセコンの患者番号から患者の対応（`patient_link`）で決まり、受付の窓口で患者を開いてから作る守り（上の対策）を通らない。対応が1件誤っていれば（HZ-106）、別人の ZERO の受付ができる・既存の別人の受付に結び付き、医師はその受付から別人の診察画面を開いて書く。対策（設計で決めた。試験は予定の M3B-12、BL-3 で置く）：作る・結び付ける前に、レセコンの受付が返す患者の識別情報（氏名カナ・生年月日）と ZERO の患者の識別情報を並べて示し、職員の確かめ（`identityConfirmed`）を経る。サーバーは相手の受付を読み直して生年月日とカナの読みの鍵を比べ、合わない・比べられなければ 409 `receipt-patient-identity-mismatch` で止める（職員の確かめでは越えられない）。作る操作は、同一人物の疑いの印のある患者では窓口と同じく選択を求める（REQ-103 の7）。本文の患者と受付の患者が違えば 409 `record-context-mismatch`。応答と完了の知らせに患者を出す。残り：同じ読み・同じ生年月日の別人（双子など）に誤って対応づけていると、比べでは見分けられない（窓口の HZ-001 と同じ限界。画面の並べ表示で性別・住所などを見て確かめる）。
  - 受付の後に、別の患者だったと分かったときの付け替えの手順はない（受付を取り消して作り直すだけ）。
  - 書き出し・取り込み（#274）の経路で受付・記録が別の患者に結び付く危険は HZ-301 に書いた。
  - 別の患者に書いた記録に追記が付いているとき（#548）は、追記の書き手が先に追記を取消（下書きなら破棄）してからでないと、元の記録を取消せない（HZ-150。追記API `HZ108_an_original_with_a_live_addendum_cannot_be_voided_until_the_addendum_is_voided_or_discarded`）。追記の書き手が不在だと取消が止まる。
- 対策（#822。レセコンの受付の一覧と、照らし合わせる画面。`billing-link-m3-ui.md` 3節・4節）：
  - 読み直した後は、レセコンの受付の識別子で同じ行を選び直す。選んでいた受付が消えたら、どの行も選ばず、もう一度読み直しても先頭の行を選ばない（前は、2回目の読み直しで先頭の行が選ばれた）。読み直しを待つ間に職員が選び直した行は、応答が届いても戻さない。
  - 日付を変えたら、読み終えるまで前の日の行・件数・選択・帯を出さない。読めなかったとき・0件のときも残さない。
  - 日付は、端末の設定で形の変わらない `YYYY/MM/DD` の文字の欄にし、形の違う日・未来の日では読み直さない。
  - 照らし合わせる画面では、「合わない」「比べられない」を注意の印で出し、作る・結び付ける操作を出さない（結果はサーバーの値だけを使う）。
- 確かめている試験（#822）：
  - 読み直し：レセコン受付画面「選んだ行が読み直しで消えたら何も選ばず、…」・「読み直しを待つ間に別の行を選んだら、…」／会計器受入「【回帰】行を選ぶ・上下に動く・読み直す…（乱数の種 %i）」（種3つ。並びが変わる・行が消える読み直し）。
  - 日付：レセコン受付画面「別の日を読んでいる間は、…1つも残さない…」／会計器受入「別の日を読んで%sときは、…」（503・通信の失敗・403・0件の4つ）・「別の日を読んでいる間は、前の日の行からは患者を開けない…」・「日付の欄に%sを入れたら、…」（形の違う文字・暦にない日・空・先の日）。壊して確かめた（PR #1406 の本文）：前の日の行を残すと、レセコン受付画面の1件が落ちる（受入テストは落ちなかったので足した試験）。
  - 照らし合わせる：会計器受入「%sサーバーの照らし合わせの結果が %s なら、…」（3つの結果）・「識別情報が合う行の［ZERO の受付を作る］は、…」（確かめの欄を入れるまで何も送らない）／通し（会計器）「#822 V-01（レセコンの受付・照らし合わせる。…）…」（最後まで送っても、帯2の患者と見出しの受付の日時が見える）。
- 照らし合わせる画面の続けての押し（#822 で見つけ、#1407 で直した。`billing-link-m3-ui.md` 4.7・5.1）：
  - 起こりうること：［ZERO の受付を作る］が「同じ日・同じ診療科の受付がある」（409 `same-day-encounter-exists`）で断られると、同じ所に［…の受付に結び付ける］が、確かめの欄を入れたまま押せる形で出る。続けて押すと、注意を読まずに結び付けが送られ、同じ日の2回目の来院のレセコンの受付が、1回目の来院の ZERO の受付に結び付く。以後の中途データ・会計の照会が、違う来院の受付で行われる（HZ-106）。結び付けを外す操作はなく（`billing-link-m3.md` 4.1）、2回目の来院の受付は同じレセコンの受付に結び付けられない。
  - 別の患者の受付には結び付かない：結び付ける先は、サーバーが返した同じ患者の受付で、サーバーは結び付けの前に、患者・識別情報・診療日・診療科をもう一度照らす。
  - 対策：断りを出した後の続けての押し（ダブルクリックの2回目からと、1秒までのマウス・指の押し。受けなかった押しから数え直す）を、段の中のボタンで受けない。結び付けて断られた・結果が分からない後も同じ。フォーカスを断りの理由へ移し、理由の全文とボタンが同時に見える所まで送る（押し続けた Enter はボタンに届かない）。注意の文に、結び付けは後から外せないことと、違う来院のときの道を書く。
  - 確かめている試験：
    - 続けての押し：通し（照合断り）「#1407・HZ-108・UI-5-6：…150ms 後に、1回目と同じ座標と、…」（1366×768 と 1366×660）・「#1407・HZ-108：1366×660、［ZERO の受付を作る］を Enter で押したまま離さず、…」／照合断り受入「#1407・HZ-108：断られた直後の続けての押しを受けない…」の5件（結び付けなし・結び付けありの 409、［やめる］、503・応答なしの後の作る操作、候補への結び付けを断られた後）・「…どの順番・間隔で押しても、…（乱数の種 %i）」（種3つ。同じ読みの2人の受付を行き来し、開いている患者の受付へだけ送る）／照合断り実装「#1407・HZ-108・UI-5-6：「同じ日の受付がある」の段（5.1）から結び付けて、…」の3件（409 `encounter-cancelled`・応答なし・503。間をあけた押しで、同じ受付へ同じ内容を1件だけ送る）。
    - 二重に送らない・意図した押しは1手：照合断り受入「#1407・HZ-108：二重に送らない・意図した押しは1手で通る…」の3件／通し（照合断り）「…キーボードで［ZERO の受付を作る］を押して断られたら、…」（Tab 2回と Enter で、断りに出た受付へ1件だけ送る）。
    - フォーカスと文：照合断り受入「#1407・UI-6-9・UI-7-6：…」（答え8種類）・「#1407・HZ-108：断りの文…」／照合断り実装「#1407・UI-7-9・UI-6-12：…」の4件（待つ間に職員が移した所から奪わない、一覧へ戻った後に断りを出さない）／通し（照合断り実装）「#1407・HZ-108・UI-6-2：…」（帯2が最も高い患者で、理由の全文と2つのボタンが同時に見える。1366×660 と 1366×768）。
    - 壊して確かめた（#1407 の PR の本文）：続けての押しを数え始めないと画面の試験14件と通し（照合断り）の座標の2件、フォーカスを移さないと12件、待つ間のフォーカスも奪うと2件が落ちる。
  - 残る危険：
    - 読まずに1秒あけて押す職員は止められない。同じ来院かどうかはサーバーが判定せず、職員が注意を読むことに頼る。409 になるのは画面を開いた後に別の職員が受付を作ったときだけなので、確かめの欄や窓は足さない（毎回重ねると、読まずに押す癖がつく。`billing-link-m3-ui.md` 5.1）。
    - 画面を開いた時点で受付があるとき（候補を選んで［この受付に結び付ける］を押す形）も、違う来院の受付を選べる。画面には受付の時刻・担当医・来院の種類が出るが、違う来院なら結び付けないことを書いた文はない。
- 書き直しと引用（#535）：取消した記録を正しい患者へ書き直すとき、4欄の文だけを写し、引用は写さない（HZ-180）。

### HZ-109 受付の状態を誤って進め・取り消し、待っている患者が見落とされる

- 起こりうること：看護師・医事職員・医師が受付一覧で隣の行を選んだまま［受付を取り消す］や［診察を始める］を押し、待っている患者が「取消」（灰色）や「診察中」になる。M2.5 には状態を戻す操作がない（`visit-flow.md` 10.1）。また、医師が受付一覧で Enter を2回続けると、診察画面を開いた直後のフォーカスが［診察を始める］にあるため、選んだ行のまま診察が始まる（14.11）。
- 害：一覧を見る職員が、その患者は済んだ・診察室にいると読み違え、呼ばれないまま待たせる。診療の遅れで、記録の取り違えではない（取消の後は新しい受付を作り直せる）。
- 対策：選んだ行の操作の帯に対象の患者を出す（14.3）。取消は理由つきのダイアログで、最初のフォーカスが理由の欄、Enter 1回では取り消さない（14.5、UI-5-4）。診察画面を開いただけでは「診察中」にしない（14.6）。
- 確かめている試験：記録API `REQ320_2_6_finalizing_makes_version_1_by_the_server_and_moves_the_encounter_to_examination_finished`・`stopped_midway_when_the_audit_cannot_be_written_no_record_draft_change_version_or_transition_is_left`・`stopped_midway_when_only_the_encounter_transition_cannot_be_written_the_version_is_not_left_either`・実装の試験 `stopped_midway_when_only_the_version_cannot_be_written_the_encounter_does_not_move_to_examination_finished`（逆向き。#245）／受付API `opening_the_encounter_or_the_patient_does_not_start_the_examination`・`REQ301_2_only_physicians_may_start_an_examination_and_state_stays_accepted`・`REQ103_5_cancel_keeps_who_when_and_why_and_a_second_press_with_the_same_reason_is_not_an_error`・`REQ105_2_status_moves_only_by_the_defined_operations_and_there_is_no_path_to_set_a_status_directly`（状態を直接指定する道がないことだけ。手での戻しの道は下の RL の試験）・`stopped_midway_when_the_audit_cannot_be_written_no_encounter_or_transition_is_left`／受付DB `owner_connection_cannot_change_state_without_a_transition_row_foreign_key_refuses`・`app_connection_cannot_move_the_state_to_a_transition_that_does_not_match`／受付遷移（6.1 の遷移の表の行ごと：`REQ105_2_record_finalized_*`・`REQ105_2_billing_submitted_*`・`REQ105_2_a_lock_taken_in_an_earlier_transaction_cannot_be_used_in_a_later_one`）（#244）
- まだ確かめていないこと：
  - 画面の側の対策（操作の帯の患者、取消のダイアログの最初のフォーカス、Enter 1回では取り消さない）は、受付画面の試験（「HZ-109：↑↓ で行を選ぶと、選んだ行の操作の帯の患者が変わる…」「REQ-103-5・HZ-109：対象の患者と受付を出し、最初のフォーカスは理由の欄…」）と通し（受付）で確かめた（#244）。［診察を始める］は診察画面の試験 `REQ-301-2：受付済みの受付は［診察を始める］を押すまで4欄を書けない` で確かめた。受付一覧の行の Enter は、医師なら診察画面を開く（#245）。
  - 「開いただけで『診察中』にしない」の効き目は、Enter の2回で弱まる（行を選び間違えたまま Enter を続けると、診察が始まる）（PR #251 の臨床安全の推奨2）。
  - ログインの直後（#819 で、医師・看護師・医事職員の行き先は受付一覧）に、何も触らずに Enter を続けて先頭の受付の診察が始まる経路は、#1363 でなくした。受付一覧は画面の側から行を選ばず、フォーカスは一覧の区画にあって、Enter では何も開かない（HZ-015 の試験）。↓ か Tab で行に入った後は、上の「Enter の2回」がそのまま残る。
  - 状態の手での戻し（理由つき）は #545（M3-16）で設計した（`reception-list-remaining.md` 4節・7.2、ADR-0055）。戻せるのは今日の受付の決めた3つの段だけで、理由・職員・時刻を遷移の行（`cause = manual_revert`）に残す。戻しの危険は HZ-157〜166。実装の PR #924 で、戻しの道は受付API の `RL01_each_revert_in_the_table_moves_the_state_back_and_keeps_reason_staff_db_time_and_request_id_and_the_list_row_shows_it`（表の組ごとに戻り、理由・職員・DB の時刻・requestId を残す）・`RL02_reverts_outside_the_table_are_400_revert_not_defined_and_write_nothing`（表にない組・前へ進める組は 400）・`RL05_who_may_revert_follows_the_table_and_a_refusal_is_403_with_a_denial_record`・受付DB `RL14_a_manual_revert_row_without_reason_or_request_id_outside_the_table_with_null_from_or_by_the_system_is_refused_by_check` が確かめる。前に根拠に挙げていた試験は、名前が中身より広くなった（`status-reverts` の道を試していない）ので、確かめている範囲の名前 `REQ105_2_status_moves_only_by_the_defined_operations_and_there_is_no_path_to_set_a_status_directly` に直した（`reception-list-remaining.md` 15.2 の7。PR #924 の臨床安全の S3）。

### HZ-110 下書きの入力が保存されずに失われ、医師が気づかない

- 起こりうること：医師が診察画面で SOAP を書いている間に、自動の保存が通信の失敗などで失敗する。自動ロックや画面の作り直しの直前の保存が失敗する。または診療の日時を受付の診療日と違う日に直したまま書き続ける。または、下書きを破棄した後に同じ画面で書き直した文が、破棄した記録への保存になって断られ、読み直しで欄から消える（#1173）。
- 害：書いたつもりの所見・計画が残らず、医師が気づかないまま確定する、または書き直しで内容が変わる。
- 対策：REQ-303 の2、NFR-012 の4。入力が止まって3秒で自動の保存、ロックの前に下書きとして保存する（`visit-flow.md` 14.6、UI-6-3）。保存の版の食い違い（`draft-revision-conflict`）は並べて見せる（14.6）。`clinicalAt` の日付が受付の診療日と違っても、下書きの保存は止めずに受け付け、応答と `myDrafts` の `clinicalAtOutsideServiceDate` を true にして画面に注意を出す。400 `clinical-at-outside-service-date` は確定だけで返す（`visit-flow.md` 6.3・7節。PR #251 のコードの再レビューの推奨1）。日付の誤りで自動の保存やロックの前の保存が本文ごと拒まれ続けることはない。
- 対策（#1173、破棄の後の書き直し）：破棄できたと分かった時点で欄を空の新しい下書きに替え、記録を作る要求の番号を作り直す。読み直しを待つ間に書いた文は上書きしない。破棄の応答が分からないときは読み直して確かめ、確かめられないまま後の保存が「破棄済み」と断られたら、欄の文を消さずに新しい記録の下書きとして保存する。訂正・書き直し・引用のある下書きは、新しい記録にはせず文を欄に残して知らせる（`record-corrections.md` 16.6）。
- 確かめている試験（#1173、破棄の後の書き直し）：画面 `discardRewrite.acceptance.test.tsx` の「#1173 受入条件1・2：下書きを破棄した後、画面を開き直さずに書く（HZ-110）」「#1173 受入条件3：破棄の応答が分からないとき（HZ-110）」のまとまり、`discardRewrite.impl.test.tsx` の「#1173 破棄できたか分からず、読み直しも失敗した後に書いた文（HZ-110）」のまとまり／通し `record-discard-rewrite.e2e.ts` の `#1173 受入条件1・2（S の欄だけ。HZ-110）…`・`#1173 受入条件3（サーバーでは破棄が終わり、応答だけ届かない場合。HZ-110）…`。
- 対策（#1183、別の画面で終わった下書きに書いた文）：診察の画面で、書いていた下書きが別の画面で確定・破棄されていて保存を断られたら、保存していない入力（変えた欄・足す引用・訂正の理由・診療の日時）を「保存できなかった入力」として記録の面に残し、知らせと一緒に見える位置まで面を送る。読み直しを待つ間に書いた分も残し、読み直しに失敗した画面にも出す。消すのは職員の操作だけで、確かめの窓に、どの下書きのどの項目かと消す文の全部を出す。画面を離れる前にも、残っていることを知らせる（`visit-flow.md` 14.6）。
- 確かめている試験（#1183）：`web/src/records/draftNumbers.acceptance.test.tsx`「保存する前に別の画面で%s：書いた文は画面で読めるまま残り…」の組、`web/src/records/draftNumbers.impl.test.tsx` の「保存できなかった入力を画面に残す（#1183）」の組（「消す窓に、どの下書きのどの項目の何を消すかを全部出す…」「下の帯の［%s］を押して断られた…」「読み直しも失敗して診察画面を開けないときも…」を含む）、通し `web/e2e/record-draft-numbers.e2e.ts` の、保存を断られる場面の試験（HZ-104 に挙げたもの。確定の窓を開いたままの試験を除く）。
- 起こりうること・対策（#1138。診察の画面で、読み直しを待つ間に書いた文。`visit-flow.md` 14.6）：［訂正する］が断られた後の読み直しが遅い間に、［この受付に新しい記録を書く］で書き始めた文が、遅れて届いた読み直しで訂正の下書きに替わって消える。破棄の応答が届かず、確かめると別の画面で確定されていたときの、読み直しを待つ間に書いた文も同じ。対策：どちらも「保存できなかった入力」として残してから替える。［訂正する］の後では、書いた文の保存が途中なら終わるのを待って読み直し、保存できた文を「保存できなかった」と書かない。読んでいる間に保存が始まった・先に終わったときも、読み直してから開く（#1201。前は、先に保存が終わった文が、古い読み直しの結果で欄から消えた）。［取消した記録を写して書き直す］の応答を待つ間に書いた文も残し、そのときはフォーカスを写した下書きの S へ移さない（#1201。続けて打った文が、写した下書きに入らないように）。残した入力は新しいものを上に置き、破棄された下書きに書いたものは「破棄された訂正の下書き（第2版）」のように書いて、同じ版の新しい下書きと見分ける。1件を消したとき、フォーカスを別の入力の消すボタンに移さない（続けて押して、残したい入力を消さないように）。
- 確かめている試験（同）：`web/src/records/draftNumbers.impl.test.tsx`「［訂正する］が断られた後の読み直しが遅れて届いた：…」・「［訂正する］が「新しい版がある」で断られ、読み直しが遅い間に新しい記録を書いた。その保存が、…」の組（途中・先に終わった・欄を先に開いていた。#1201。本物のサーバーで起きる順番に作り直した）・「［取消した記録を写して書き直す］の応答を%s：…」の組（#1201）・「破棄の応答がなく、確かめたら別の画面で確定されていた：…」・「訂正の下書きが別の画面で破棄されていた：…」（破棄された下書きの名前）・「消す窓に、どの下書きのどの項目の何を消すかを全部出す…」（並びと、消した後のフォーカス）。偽のサーバーの画面の試験だけで、本物のブラウザの通し試験にはしていない。
- 確かめている試験（#245）：記録API `REQ303_3_a_clinical_time_on_another_day_is_saved_with_a_flag_and_blocks_only_the_finalize_until_it_is_fixed`・`REQ303_2_a_draft_is_not_lost_when_the_browser_is_closed_and_the_physician_logs_in_again`／診察画面 `REQ-303-2：最初の保存で記録を作り、開いた受付と患者・読んだ revision を本文に入れて下書きを保存する`・`HZ-110：画面を離れるときは、知らせより先に下書きを保存してから移る…`・`HZ-110：離れる前の保存に失敗したら、移らずに確かめを出す…`・`HZ-110：帯1の［ログアウト］でも、先に下書きを保存してからログアウトを頼む…`（#263 の帯1のログアウトを取り込んだ後に足した）
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導記録「NG-U1（保存。通るとき）・HZ-110・HZ-007 …」・「NG-U1（保存。失敗するとき。%s）・HZ-110 …」の組・「NG-U1（保存。失敗するとき。［確定した記録］のタブを開いているとき）・HZ-110 …」・「NG-U1（保存。応答が遅いとき）・HZ-110・HZ-007 …」・「NG-U19（%s）・HZ-110・HZ-532 …」の組・「通信の失敗では、入力を残して文を出し、確定させない…」・「409（別のタブで先に保存した）では、黙って上書きせず…」
- 起こりうること・対策（栄養指導の記録の画面。#1126。PR #1160 のレビュー）：［訂正する］［書きかけの訂正を開く］を押した後、読み直しの応答が遅い間に、前の書きかけの欄がまだ出ていて、そこに書いた訂正が、別の記録に入るか、黙って消える。対策：押した時点で前の書きかけを保存して欄を閉じ、応答が届くまで「読み込んでいます…」だけを出す（`nutrition-records.md` 15.2）。確かめている試験：指導結果「HZ-110（%s）応答が遅い間は、前の書きかけの欄がなく…」の組・「HZ-110（読み直しに失敗）…」（直す前の画面で落ちることを確かめた）。
- 起こりうること・対策（同。PR #1160 の動作確認）：別の画面で確定・破棄された下書きに書いて［下書きを保存する］を押すと、断りの知らせは出るが、ボタンが押せるままで、もう一度押せば保存できると読む。入力はその画面にしか残っていないので、写さずに離れると失う。対策：保存・破棄・確定のどれも押せない形にし、フォーカスを「要る文を写してから…」の知らせへ移す（`nutrition-records.md` 15.11）。入力は写せるように残す。確かめている試験：`web/src/nutritionRecords/nutritionFocus.test.tsx`「HZ-110（%s）フォーカスは知らせへ移り、保存・破棄・確定のどれも押せない…」の組（押せない形とフォーカスを1つずつ外すと、どちらでも落ちることを確かめた）。
- 起こりうること・対策（#1287。別のタブでのログイン。`session-user-match.md` 4.2・6節）：共用の端末の別のタブで別の利用者がログインすると、前の利用者のタブは次の要求かタブに戻ったときにログイン画面になり、保存していない入力が消える。続けて前の利用者がそこでログインし直すと、今度は後の利用者のタブが終わり、その人の保存していない入力が消える。入力を残さないのは、後の利用者に患者の情報が見え、書き足せるのを防ぐため（NFR-012 の3）。対策：ログイン画面の知らせで、保存していない入力が消えたことと、ここでログインすると相手の保存していない入力も消えるので先に保存を頼むことを伝える。保存済みの下書きは残り、本人がログインし直せば続けられる。前のログインの回に送った要求の 401 が遅れて届いても、ログインし直した後の画面を終わらせない（終わらせると、書き直した入力が消える）。
- 確かめている試験（#1287）：`web/src/auth/sessionUserMatch.acceptance.test.tsx` の「SU-12（#1287）：…」のまとまり（知らせの3段落が文字のとおり出る。「同じ利用者がログインし直した後に、その前に送った要求の 401 session-user-mismatch が届いても、画面も入力も残る」を含む）、`web/src/auth/sessionUserMatch.impl.test.tsx` の「#1287 前のログインの回に送った要求の、type のない 401（前のセッションの失効）」・「#1287 ログアウトの応答を待つ間に、利用者が替わったと分かった」のまとまり、通し `web/e2e/session-user-match.e2e.ts`「SU-17（記録の確定）・NFR-012 の4：…」（医師がログインし直すと保存済みの下書きから続けられ、その後は看護師のタブが同じ知らせで終わる）。画面の試験の入力は問診の書き写しで、診察の記録の欄では試していない。
- 起こりうること・対策（保存の失敗の知らせが残る。#1361。`visit-flow.md` 14.6）：診察の画面で保存が1回失敗した後、次の保存が成功しても「保存できませんでした」が残り、「保存しました」と並ぶ。医師が保存できたかを判断できず、本当に失敗したときの知らせも見過ごすようになる。逆に、応答を待つ間に書いた続きがまだ保存できていないのに知らせを消すと、全部保存できたと読む。対策：保存の失敗の知らせは、画面の文がすべて保存できたときだけ消す。ほかの操作の知らせ（破棄・確定を断られたなど）は、同じ文でも消さない。下書き・患者が替わったら、前の失敗の知らせを残さない。保存を断られて書けなくなったとき（別の画面での保存との衝突など）は、確定の帯に「保存しています…」を残さず「保存できませんでした」と出す。衝突の後に選んだ画面の入力がサーバーの内容と同じなら、サーバーに保存した時刻で「保存しました」と出す（前は「保存しています…」のまま残り、保存できたかを判断できなかった）。
- 確かめている試験（#1361）：`web/src/records/examSaveNotice.acceptance.test.tsx` の「#1361 受入条件1」「#1361 受入条件2」「#1361 受入条件3」「#1361 操作の順番を変えても成り立つこと」のまとまり（乱数の順は種 1361・13610・13611）、`web/src/records/examSaveNotice.impl.test.tsx` の「#1361 保存の失敗の知らせを消すのは、画面の文がすべて保存できたときだけ（UI-4-7）」のまとまりと「#1361 保存を断られた後に、下の帯を「保存しています…」のまま残さない（UI-4-7）」のまとまり、`web/src/records/discardRewrite.impl.test.tsx`「#1361：その後に保存し直せたら、…」、通し `web/e2e/exam-save-notice.e2e.ts`・`web/e2e/exam-save-focus.e2e.ts`（衝突の後の帯の文と、サーバーに残った文）。3秒の自動の保存と、欄を離れたときの保存も、「#1361 受入条件1」のまとまり（両方）と通し `exam-save-notice.e2e.ts`（自動の保存）が、サーバーに残った文まで確かめている。
- 起こりうること・対策（保存の失敗の文と、衝突の見比べ。#1508。`visit-flow.md` 14.6）：(a) 5xx の後に「保存できませんでした」とだけ出ると、サーバーでは保存が終わっていることがあるのに失われたと思い、書き直す。入力が残っていること・次に何をするかも分からない。対策：5xx は「保存できたか確かめられませんでした」、429 は「少し待ってから」とし、入力が残ることと押すボタンを書く。(b) 別の画面での保存と衝突したとき、見比べに4欄しか出ないと、診療の日時・訂正の理由・引用の違いに気づかないまま選び、片方の値が黙って失われる。対策：違うものだけ行を足し、［この画面の入力で保存する］では「この画面の入力」に出した値をそのまま保存する。サーバーに断られた引用だけは入らず、入らなかったことを知らせる。衝突が続けて2回起きても同じ（足し直した引用を二重に送ると、サーバーが断って引用が落ちる。PR #1528 の動作確認で見つかった）。(c) ［入力を捨てて切り替える］を Enter で続けて押すと、S の欄に空の行が入り、自動で保存される。対策：続けての押しを1秒の間受けない。
- 確かめている試験（#1508）：`web/src/records/examFailures.acceptance.test.tsx` の「#1508 受入条件2：…」「#1508 受入条件7：…」（5つ。診療の日時をこの画面で書き換えた衝突、日時・理由・引用の3つを変えた衝突と、続けて2回の衝突（体重・血圧の組・まだ保存していない引用）を含む）「#1508 受入条件7・5：…」「#1508 受入条件8：…」のまとまり、`web/src/ui/holdRepressKey.test.ts`（ほかのキー・日本語入力の Enter は止めない）、通し `web/e2e/exam-failure-notices.e2e.ts`「#1508 受入条件2・3・7・8・9（…）：…」（1366×660・1366×768。本物のブラウザの Enter の続けての押し、知らせの全文が見えること、サーバーに残った日時・引用。時刻を書き換えた、続けて2回の衝突を含む）。
- 起こりうること・対策（保存の結果が分からないのに、言い切る。#1521。`visit-flow.md` 14.6。上の #1508 の項目の続き）：(a) 応答がない・5xx・読めない 200 では、サーバーで保存が終わっていることがある。帯や離れる前の窓が「保存できませんでした」と言い切ると、医師は失われたと思って書き直す。［入力を捨てて移る］では下書きも消えたと読み、別の患者の内容を書いて消したつもりの下書きが残って、後で確定されうる。(b) 次の保存が 400・403・429 で断られると、前の「分からない」が「できませんでした」に戻る。(c) 文を元に戻すと「変更なし」になって保存を送らず、サーバーには消したはずの文が残る。(d) 届いていた保存と次の保存が衝突すると、「別の画面で」「まだ保存されていません」と出る。(e) 続けて2回衝突すると、2回目の知らせが面の上に隠れる。対策：知らせは「確かめられませんでした」、帯は「保存できたか不明」とし、入力を残す。分からない間は、欄が前に保存した内容と同じでも「保存していない変更がある」と扱って必ず送り、断られただけでは終わらせない。離れる・ログアウトの窓は「確かめられないまま、入力が失われるか、下書きに残ります」と書き、右のボタンを［このまま移る］［このままログアウトする］にする（破棄も保存の送り直しもしない）。［状態を戻す］と文書へ移る操作は進めず、理由を知らせる。分からない保存の後の衝突は「この画面の保存かもしれません」と書く。衝突は、そのたびに知らせまで面を送る。(f) 破棄・［状態を戻す］が衝突などで断られたとき、「何も破棄していません」「状態を戻していません」が面の上に隠れると、破棄した・戻したつもりで進み、誤った内容の下書きが残る。対策：その知らせの頭が見えるまで面を送る。衝突の知らせと一緒に出るときも、上にあるこの知らせから見せる。
- 確かめている試験（#1521。略号は、結果受入・離れる受入・結果実装が `web/src/records/examOutcomeUnknown.acceptance.test.tsx`・`examLeaveUnknown.acceptance.test.tsx`・`examOutcomeUnknown.impl.test.tsx`。断りのないものは偽のサーバーの画面の試験）：(a) 結果受入「#1521 受入条件2・3：…」のまとまり、離れる受入「#1521 受入条件2・HZ-110：離れる前の記録の保存が、…」「#1521 受入条件2：記録のほかにも…」「#1521 受入条件2：［状態を戻す］の前の…」「#1521 受入条件2：文書を書く画面へ移る前の…」のまとまり。(b) 結果実装「#1521 受入条件2：前の保存が分からないまま、次の保存が断られた…」「#1521 受入条件2：前が応答なしで、…」、離れる受入「…前の保存が分からないまま、離れる前の保存が断られた・衝突した…」のまとまり。(c) 結果受入「#1521 受入条件2：分からない間は…」のまとまり。(d) 結果受入「#1521 受入条件2：分からない保存の後の衝突で、…」のまとまり、結果実装「#1521・HZ-110：頼んだ操作（破棄・［状態を戻す］）をしていないとき…」のうち破棄の3件。(f) 同じまとまり（文と、面を送る順番）、通し `web/e2e/exam-not-done-notice.e2e.ts`（1366×660・1366×768。面を下まで送った後でも、知らせの全文が見えること）。(e) 結果受入「#1521 衝突が続けて2回起きたとき、…」（フォーカス）、通し `web/e2e/exam-outcome-unknown.e2e.ts`「#1521（…）：保存の衝突が続けて2回起きた。…」（1366×660・1366×768。知らせの全文が見えること）。分かった後に、出したままの理由から済んだことを外すこと：結果実装「#1521 分かった後に、…」のまとまり。衝突の見比べの左右（日時・理由・引用・4欄）の取り違え（PR #1528 の動作確認 R4）：結果受入「#1521 衝突の見比べの左右…」。
- 起こりうること・対策（#1363。再読み込み・タブを閉じる・ブラウザの「戻る」）：書きかけのまま F5 を押す・タブを閉じる・「戻る」を押すと、入力が知らせなしに消える。対策：画面の中の移動で止まる入力（UI-3-8）がある間だけ、ブラウザの標準の確かめを出す。条件は画面の中の移動の前の確かめと同じ1か所（`web/src/shell/unsaved.ts`）で決め、窓の中の入力（予診の訂正、テンプレートの答え）も数える。ロック・ログアウト・失効・利用者の切り替えでは出さない（`web-shell.md` 2.2）。
- 確かめている試験（#1363）：画面 `web/src/shell/leaveSite.acceptance.test.tsx` の全部（対象の入力ごとに「開いただけでは出ない・入力すると出る・なくすと出ない」、保存の間・失敗の後・保存の後、ロック・ログアウト・失効・切り替えでは出ない、画面の中の移動で止まるときだけ出る（乱数の種を固定））、「#1363 受入条件1…」で始まるまとまり・試験：`web/src/diseases/diseases.leave.test.tsx`（病名）、`web/src/records/addendumUnsaved.acceptance.test.tsx`（追記の訂正）、`web/src/nextVisit/nextVisit.exam.test.tsx`（次回の目安）、`web/src/documents/documentsWrite.acceptance.test.tsx`（文書）、`web/src/documents/documentsLeaveSite.test.tsx`（文書の一覧から始めた訂正。#550 の E2b）、`web/src/nutritionRecords/nutritionRecord.acceptance.test.tsx`（栄養指導の記録）、`web/src/labFollowUps/patientSide.acceptance.test.tsx`（連絡の試み）、`web/src/patients/patients.test.tsx`（患者の登録）、`web/src/reception/reception.test.tsx`（受付を作る）、`web/src/appointments/appointments.test.tsx`（予約）、`web/src/shell/Workspace.issue90.test.tsx`（保険）。通し `web/e2e/leave-site.e2e.ts` の「#1363 3節の2（予診）・HZ-110：…」・「#1363 3節の2（診察・文書）・HZ-110：…」（本物のブラウザの確かめが出て、残ると患者・入力・フォーカスがそのまま）・「#1363 3節の4・NFR-012…」（利用者が替わったときの読み込み直しを止めない）。
- 起こりうること・対策（検査の指示の確定を待つ間の変更。#1460）：確定へ進む準備（保存と一覧の読み直し）を待つ間と、確定できた後に一覧を読み直すまでに書いた変更が、知らせなしに消えていた。対策：その間は読むだけにする。詳しい対策・試験・まだ確かめていないことは HZ-186 の「検査の指示と処方の確定」の項目。保存や読み直しの失敗・窓を閉じた後・確定を断られた後に、入力が残ってまた書けることの試験：`web/src/labOrders/labConfirmWait.acceptance.test.tsx`「#1460 確定へ進めなかったときと、窓を閉じた後は、また書ける（書けないままにしない。HZ-110）」のまとまり。
- 起こりうること・対策（予診の記録を待つ間の入力。#1362）：予診には下書きがなく、記録の応答を待つ間に打った字が、応答の後に欄を空にする処理で黙って消える。消えた字はどこにも残らない。対策（`preinterview.md` 15.14）：記録している間は欄を読むだけにし、テンプレートも押せない。送っている間と結果が分からない間も「入力あり」を続け、画面の中の移動の前に確かめる。確かめている試験：予診記録受入「ボタンは aria-disabled でフォーカスを残し、欄は全部読むだけ、テンプレートも押せない。…」・「#1362 画面の設計 2.6（UI-3-8・HZ-104）：…」のまとまり。
- 起こりうること・対策（記録した後に続けて入れた予診の値。#1362。PR #1410 の画面の確認 U1）：完了の知らせが帯に残ったまま次の値（血圧の後の体重など）を入れ、それも記録できたと読んで席を離れ、ロックで失う。医師はその値のないまま診察する。対策（同 15.14）：知らせが出ている間に測定値か聞き取りに入力があれば、同じ知らせの後ろに太字で「今入れている内容は、まだ記録していません。」を足し、入力がなくなれば外す。確かめている試験：予診記録実装「#1362 15.14・UI-4-7・HZ-110：記録した後に続けて入れた値を、記録できたと読ませない（PR #1410 の画面の確認 U1）」のまとまり、`web/src/records/preinterviewTemplate.test.tsx`「#1362（PR #1410 の画面の確認 U1）：記録した後にテンプレートで聞き取りに入れたときも、…」、通し（予診の記録）「#1362 U1・UI-4-7・UI-6-2（1366×660 と 1366×768。氏名14字・病名6件）：…」（全文とボタンが見える。太字）。
- 起こりうること・対策（離れる前の確かめが出ない入力と、確かめの後に残る入力。#1386。`web-shell.md` 2.2）：(a) アレルギー・既往歴・他院の処方薬の段、継続管理の連絡の記録、会計連携・受付の状態の名前・医療機関の情報の設定に書きかけがあるまま移ると、確かめなしに消える。(b) ［入力を捨てて移る］を選んだ後に画面が替わらない（開く理由の窓の［やめる］、読み込みの失敗、ログアウトの失敗、左の列の今の画面をもう一度押した）と、入力が画面に残ったまま次の確かめが出ず、知らせなしに消える（問診・基本情報・診察・結果への対応・栄養指導などでも起きた）。(c) 書きかけの段がある間に別の段を開く・別の件を取り消すと、書きかけが置き換わる・閉じる。診察画面の［状態を戻す］は、画面の中の移動の確かめを通らずに画面を開き直す。［療養計画書を作る］は、文書を作ってしまった後に確かめが出る。(d) 確かめが2つ続けて出るとき、1つ目への続けての押し（ダブルクリック、Enter の2回押し）が2つ目の同じボタンに当たり、既往歴などの入力が、確かめを読まれないまま消える。(e) 新しい患者の登録の途中で、候補の患者を開いて照らし合わせている間にアレルギーなどを書くと、［別の人だった：登録に戻る］で確かめなしに消え、左の列で移ると「登録の途中です」の確かめだけで消える。消える前に記録すれば、別の人と判断した患者の記録に入る（HZ-005）。(f) 片付いた書きかけの「途中の入力が残っているので…［やめる］を押してから」の知らせが、次の段に書き始めるとまた出て、案内どおりに［やめる］を押した職員が、正しく書いている入力を捨てる。(g) 確かめの文が「保存していない入力があります」だけだと、自動で保存される診察の記録のことと読み、記録していない既往歴を捨てる。対策：(a) の入力も、画面の中の移動・ログアウトの前の確かめと、ブラウザの確かめの条件（`web/src/shell/unsaved.ts`）に入れた。入力の印は、入力を持つ画面の側だけが消し、職員が［入力を捨てて移る］を選んだだけでは消さない。左の列で、入力を持つ今の画面をもう一度押しても何もしない。1つの確かめに答えた後や、離れる前の保存ができた後も、同じ患者の残りの入力（基本情報・受付・予約の段、アレルギー・既往歴の段、保険）があれば続けて確かめる（設定・登録の途中の確かめの後も同じ）。(c) は、段を開かない・画面を開き直さない・文書を作らずに理由を知らせる。(d) は、確かめごとに窓を作り直して最初のフォーカスを［この画面に残る］へ戻し、替わってから1秒までの続けての押しを、マウスでもキーでも受けない（`web/src/shell/LeaveDialog.tsx`）。(e) は、照らし合わせの段では書き込みの操作を出さず、書きかけも「記録できたか分からない」入力も生まれないようにした（#1499。対策と試験は HZ-005）。#1386 で足した［別の人だった］の知らせは、場面がなくなったので消した。(f) は、名指しした段が片付いた時点で知らせを捨てる。(g) は、どの患者のどの節の入力が失われるかと、自動では記録されないことを書く。連絡とアレルギー・既往歴などの記録は、送っている間と、記録できたか分からないときは「記録していない」と書かない。
- 確かめている試験（#1386）：画面 `web/src/shell/unsavedRecords.acceptance.test.tsx` の「#1386 受入条件1・2（UI-3-8・UI-6-3・HZ-110）…」「#1386 受入条件4（UI-5-8）…」「#1386 受入条件1（患者の識別。…）…」「#1386 受入条件1・4：1つの画面に入力が2つあるとき…」「#1386 受入条件1：診察画面で、書きかけが見えていなくても…」「#1386 受入条件1・2・4：記録を送っている間・失敗した後は出て…」「#1386 受入条件2：継続管理の作業を離れるほかの操作でも…」のまとまり、`web/src/shell/unsavedStayed.acceptance.test.tsx` の全部（移るのをやめた・開けなかった・ログアウトできなかった・今の画面をもう一度押した。操作の順は種 1386・13860・20261229）、`web/src/labFollowUps/patientSide.acceptance.test.tsx` の「#1386 受入条件3・HZ-110：結果への対応で、…」、`web/src/nutritionRecords/nutritionRecord.acceptance.test.tsx` の「#1386 受入条件3・HZ-110：栄養指導で、…」、`web/src/shell/unsaved.impl.test.tsx` の全部（段の置き換え・別の件の取消、［状態を戻す］、続けての確かめとその2度押し、設定の後の保険、登録の照らし合わせの途中（#1499。書き始めるボタンも入力の欄もなく、左の列で移る前の確かめは登録の途中の1つだけで、［別の人だった］は確かめも知らせも出さずに1回で戻ること）、片付いた知らせが戻らないこと、記録できたか分からない連絡・アレルギー、登録の途中でのログアウトの失敗）、`web/src/documents/documentsBackground.impl.test.tsx`（［療養計画書を作る］）、通し `web/e2e/leave-twice.e2e.ts`「#1386 受入条件1・HZ-110：長い氏名の患者で、1つ目の確かめの［入力を捨てて移る］を続けて2回押しても…」（1366×768 と 1920×1080。マウスの2回目の押しが2つ目の窓の同じボタンに当たっていることも照らす）。通し試験にしたのは (d) の診察画面だけで、ほかは画面の試験だけ。
- 起こりうること・対策（記録の応答を待つ間の入力と、途中で失われる書きかけ。#1492。`patient-background.md` 13.7、`care-followup.md` 12.8）：(a) アレルギー・既往歴・他院の処方薬・継続管理の連絡などを送って応答を待つ間に書き足した内容が、「記録しました」と一緒に黙って消える（症状のないまま記録され、重さの情報が抜ける）。取り消し・服用終了の窓では、1回目が実は記録されていて応答だけが届かないとき、理由・時期を書き直して送ると、サーバーは中身を比べずに受け付けたと答えるので、「取り消しました」と出て、記録には前の理由が残る（いつ薬をやめたか、なぜ取り消したかが、職員の書いたものと食い違う。取り消しの理由は後から直せない）。(b) アレルギー・既往歴などの件を直している途中で、その件がほかの職員に取り消されると、段が出なくなり、書きかけが消える。診察画面で別のタブを見ていると、消えたことにも気づかない。(c) 基本情報の読み直しに失敗して患者が閉じると、何が消えたかが分からない。対策：(a) 送った段・窓の入力は、応答を待つ間は書き換えられないようにする（隣の段は書ける）。背景の段と確かめの窓（取り消し・服用終了・「なし」）は、記録できたか分からない間（切断・5xx）も止めたまま、同じ内容を送り直して確かめる（窓を閉じて開き直しても同じ。継続管理の連絡と作業の窓は、分からない間も書ける）。継続管理の作業の窓、同一人物の疑いの印の窓の理由、記録・追記の取消と下書きの破棄の理由も、送っている間は止める（印の窓の相手の患者IDは打ち直せる）。409 で閉じた背景の窓の入力は、件・分類ごとに残す。連絡を書いている間に作業が閉じられて書式が出せなくなったら、書いていた中身を見せる。(b) 書いていた中身を、節の中の知らせに出す。職員が閉じるまでは、画面を離れる前（ログアウト・再読み込みも）と診察画面の［状態を戻す］の前に確かめ、知らせが残っていることを書く（見えないタブに出ていることがあるため）。(c) 消えることは変わらないが、失われた入力を患者（氏名・患者ID）と節の名前で書き、記録できたか分からないものは確かめるよう書く。
- 確かめている試験（#1492）：画面 `web/src/patients/background/recordWait.acceptance.test.tsx` の全部（待つ間に書けたものが、応答の後に画面に残るか、記録されるか、消えたと知らせること。成功・断り・分からないとき、訂正と確かめの窓、作業が閉じられた連絡、患者の切り替え、件の取り消し（(b)。見えないタブでの取り消しと、知らせを閉じずに離れる前の確かめを含む）、実は記録された後に窓で書き直して送る場面、アレルギー・既往歴の書きかけがある基本情報の読み直しの失敗（(c)）。操作の順は種 1496・14920・20261231）、`web/src/patients/background/recordWait.impl.test.tsx` の全部（待つ間と分からない間の止め方と文（段と窓）、送り直し、消えた件の知らせと離れる前・［状態を戻す］の前の確かめの文、処方元の選び、読み直しの失敗の文）、`web/src/care/recordWait.impl.test.tsx` の全部（作業の窓4つと連絡の書式）、`web/src/patients/linkWait.impl.test.tsx` の全部（印を付ける・外す窓の理由）、`web/src/records/reasonWait.impl.test.tsx` の全部（記録の取消・下書きの破棄が使う共通の窓）、通し試験 `web/e2e/background-record-wait.e2e.ts` の2件（本物のサーバーで、服用終了・取り消しの応答だけが切れた後に、窓の入力が読むだけで、わけとボタンが 1366×660 で見え、送り直しても1回目の内容で1回だけ記録されていること。見えないタブに出た知らせの、離れる前の確かめ）。
- まだ確かめていないこと：
  - 保存の結果が分からない場面（#1521）の通し試験はない（通しは、続けて2回の衝突と、確定の 500 だけ）。本物の中継機の 502・504 と通信の切断は起こしていない（PR #1565 は、本物のサーバーに要求を届けて応答だけを 500・429 に替えて画面を見た）。
  - ［このまま移る］［このままログアウトする］を選ぶと、入力が失われたか下書きに残ったかは分からないまま離れる（残る危険。開き直して下書きを読むまで確かめられない）。分からないことの印は画面の中だけにあり、ロック・再読み込みの後は出ない。
  - 前の保存が分からないまま 400・429 で断られたとき、今度書いた続きが保存されていないことまでは書かない（「確かめられませんでした」のまま。残る危険）。
  - 処方・検査・依頼だけの保存が結果の分からない失敗で終わったときは、各面の知らせが「保存できませんでした」と言い切る（#1521 の範囲の外）。
  - 予診には下書きがなく、記録していない入力は、自動・手動のロックやセッション切れで知らせなしに消え、戻らない（残る危険）。記録した後に続けて入れた値も同じで、上の足した文を読まずに席を離れると失う。
  - ブラウザの確かめ（#1363）の限界：ブラウザやPCの強制終了・電源断では出ない。文はブラウザが決めるので、どの患者の何が失われるかを書けない。確かめが出ている間は、画面の時計が止まり、自動ロックが答えるまで遅れる。確かめの最初のフォーカスはブラウザが決めるので、続けた Enter で離れてしまうことがある。
  - 画面の中の移動でも確かめが出ない入力は、ブラウザの確かめも出ない（条件が同じなので）。継続管理の設定と検査会社の画面は、枠に入力の有無を知らせていないので、書きかけが確かめなしに消える（#1386 の範囲の外。コードを読んだだけで、動かして確かめていない。試験もない）。
  - アレルギー・既往歴などの段と継続管理の連絡の書きかけは、画面のロック（自動ロックを含む）とセッション切れで、知らせなしに消え、戻らない（残る危険。予診と同じ。前の利用者の入力を次の利用者に見せないため、画面の中に残さない）。
  - アレルギー・既往歴・他院の処方薬の確かめの窓（取り消しの理由、服用終了の時期、「なし」の出どころ）が 409 で閉じると（記録されていないと分かるとき）、入力は同じ窓を開き直すと戻るが、開き直す前に患者を離れると確かめなしに消える（残る危険。コードを読んだだけで、試験はない）。
  - 基本情報の読み直しに失敗すると、患者を閉じてシステムの状態の画面へ移るので、書きかけが消える（残る危険。知らせるだけで、戻せない）。名前を出すのはアレルギー、既往歴・他院の処方薬、保険・資格確認だけで、受付・予約の段の書きかけは名前が出ない（保存済みの段と見分ける印がないため）。保険・資格確認の名前が出ることの試験はない。
  - 継続管理の窓（担当を決める・誤記の印・作業を閉じる・作業を取り消す）が 409 で閉じると、書いたメモや理由は残らない。「記録していません」と知らせることの試験は、担当を決める（`already-assignee`）と誤記の印（`already-retracted`）だけ。断られた後の読み直しも失敗すると、窓ごと消えて入力が失われる（コードを読んだだけ。試験はない）。
  - 職員管理の窓（役割・本人確認、職員の登録）は、送っている間も欄を書ける（#1492 では直していない。#1546 に分けた。患者の記録ではない。コードを読んだだけ）。
  - #1492 の「待つ間は書けない」「知らせを残す」は主に画面の試験で確かめている。本物のブラウザの通し試験は、他院の処方薬の服用終了・取り消しと、既往歴の件の取り消しだけで、アレルギー・「なし」の窓と、応答を待つ間の入力は見ていない。記録の取消・下書きの破棄の窓の試験は、共通の窓の部品だけで、各画面から開く形では確かめていない。
  - 継続管理の連絡の確かめの窓は、本物のブラウザでは見ていない（画面の試験だけ）。
  - 別のタブでのログイン（#1287）で消えた入力は戻せない（対策は知らせるだけ）。前の利用者の「保存できなかった入力」（#1183。下の項目）も、この知らせが出るだけで、中身は消える。後の利用者は、前の利用者がログインし直すまで、自分の入力が消えることを知らされない。
  - 先にログイン画面になっていたタブ（失効・ログアウトの後）には、その後に別のタブで別の利用者がログインしても、知らせが出ない。そこでログインすると、相手の保存していない入力が、先に知らされずに消える（#1287 の【画面の設計】6節。前からある動き。記録に残る人は誤らない）。
  - 栄養指導の記録（#1126）：保存を送っている最中に［ロック］を押すと、送った後に書き足した分は、保存されずに失われる（ロックの前の保存は、進んでいる保存の完了を待つだけで、書き足した分を送り直さない。失うのは応答を待つ間の入力。下の「ロックの直前の保存」と同じ扱い）。
  - 破棄や確定を断られた知らせが出ているときに保存が失敗すると、知らせは保存の失敗に替わり、その後に保存できると何も残らない（知らせの置き場が1つのため。#1361 の前からある動き。PR #1372 の臨床安全 S1）。破棄・確定ができていないことを見落としうる。下書きは画面に開いたままで、記録は変わらない。
  - 「記録を作る」の送り直しが、別の画面の保存を知らせずに上書きしうる（#1575 の1。前からある動き。コードを読んだだけで、再現していない。試験もない）：最初の保存で記録はできたが応答が届かず、同じ医師が別の端末で同じ受付の続きを書いて保存した後、元の画面で保存し直すと、サーバーが今の `revision` を返すので衝突にならず、別の端末で書いた所見・計画が消えて「保存しました」と出る。消えるのは確定前の本人の下書き。
  - ロックの直前の保存は、対策に書いてあるが作っていない（手動の［ロック］・自動ロックとも。3秒の自動の保存で、失いうるのは最後の数秒の入力。`visit-flow.md` 14.6）。#247 に任せていたが #247 にも PR #302 にも入らなかったので、#312 に付け替えた。#312 は振り分けで `backlog`（失うのは確定していない最後の数秒の入力で、別人の記録に書かれる・確定した記録が壊れる形ではない。ロックの直前に保存できなかったときの知らせ（14.13 の U4）を M3 の記録の設計で決めるので、それと一緒に作る）。
  - 「保存できなかった入力」（#1183）は、画面の中だけにあり、サーバーには残らない。画面をロックすると（自動ロックを含む）、知らせなしに消える。長い所見を写す前に席を離れると、その文が記録から漏れうる（PR #1208 の臨床安全の推奨 R2。画面の文で知らせることと、ロックの前の保存（#312）での扱いは決めていない）。
  - 再読み込み（F5）で診察画面に戻る作り（URL に受付ID を持つ。`visit-flow.md` 14.2）は #245 では作っていない。再読み込みすると患者を開いていない受付一覧に戻り、どの行も選ばれていない（下書きはサーバーに残る。保存できていない入力があれば、前にブラウザの確かめが出る。#1363、HZ-015）。
  - 自動ロックの直前に保存できなかったとき、ロックを解いた後に知らせる手段がこの版にはない（`visit-flow.md` 14.13 の U4。M3 の記録の設計で決める）。
  - 文書を書く画面（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：別の患者や別の文書へ移った後に、前の文書の自動の保存の失敗が届き、最後の入力が消えたことに気づかない。対策（`documents.md` 20.4・20.13）：離れる前に保存し、できなければ移らずに確かめを出す。離れた後に届いた失敗は、前の患者の氏名を出さずに知らせる。試験は、下の「文書を書く画面」の行の Late「DOC-V13・HZ-110…」の組。
  - 栄養指導の下書き（#1126）：ロックの直前の保存は手で動かして見ただけで（DB の下書きに残った）、自動の試験はない。ログアウトの直前の保存は画面で見ていない。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策（20.4・20.5・26.7）：保存に失敗・重なり・別の画面での確定や破棄のどれでも、打った入力を画面に残して知らせ、下書きの読み直しで打った欄を消さない。離れるときは先に保存し、もう保存できない入力があれば確かめの窓を出す。確かめている試験：Write「HZ-110・HZ-104 保存の衝突・失敗・結果が分からない」・「HZ-104・HZ-110 書いている間に、別の画面で確定・破棄された」の組、「読み直しを待つ間に別の欄へ打った文を、読み直した下書きで消さず…」、Late「DOC-V13・HZ-110 捨てた書き込みの結果を、黙って消さない」の組、通し（文書）2本目（保存の失敗の間も、対象の患者とボタンが見える）。残る危険：捨てた書き込みの失敗は枠の知らせだけで伝える。
- 起こりうること・対策（保存の失敗の知らせ。PR #1318 の画面 U1・U2）：下の欄を書いている間に保存が失敗・重なっても、知らせが欄と一緒に送られて見えない。誤りの欄の枠と文の色が、ない色の名前のために出ず、保存されない入力に気づかない。対策：知らせを欄の区画の外に置き、誤りは共通の欄の形で出し、ない名前を検査で止める。確かめている試験：`web/src/documents/documentsScreenFix.test.tsx`「HZ-104・HZ-110 U1…」・「HZ-110 U2…」の組、`web/src/ui/cssValues.test.ts`「#1318 定義のない見た目の値の名前を止める」、通し（文書）2本目。
- 起こりうること・対策（自動の保存が動き直さない。PR #1318 の動作確認 Q2）：差し込みや写しの結果が分からない間に書いた文が、［読み直す］の後も保存されない。失敗の知らせは消えるので医師が気づかず、ロックすると、途切れている間に書いた文が量に関係なく全部失われる。対策（`documents.md` 27節の18）：書き込みの列が空いたとき、送れる入力が残っていて失敗の知らせがなければ、3秒の自動の保存を入れ直す。確かめている試験：`web/src/documents/documentsScreenFix.test.tsx`「HZ-110 Q2…」の組（差し込みが届いていた・いなかった場合、［読み直す］も失敗した場合、送らなかった差し込みの後、破棄が断られた後）、通し（文書）1本目（本物のサーバーに文が残る）。残る危険：保存の失敗の知らせが出ている間は、自動ではやり直さない（次に打つか、［下書きを保存する］を押すまで保存されない）。
- 起こりうること・対策（同。全角で届いた検査値。PR #1318 のコード M2・臨床安全 S2）：全角の検査値を差し込んだ下書きが、どの欄を書いても保存を断られ続け、書いた文がサーバーに残らない。対策と試験は HZ-587 の「全角で届いた検査値」の行。E2b で、帯1の［ロック］でも自動ロックでも、ロックの前に文書の書きかけを送るようにした（どちらも `web/src/App.tsx` の `lockScreen` を通る。試験は下の CarryOver「HZ-110 持ち越し4・9…」で、［ロック］を押す場合だけ。自動ロックで送ることの試験はない）。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：CarryOver「HZ-110 持ち越し3…」「HZ-110 持ち越し4・9…」「HZ-110・HZ-593 持ち越し2…」「HZ-110 持ち越し10…」の各組／CounterFix「HZ-110 ロックの前の保存…」の組（保存の失敗が、ロックを解いた後に分かっても知らせる）。残る危険：ロックの後に消えた文は、消えたことしか知らせない（患者の氏名と中身は出さない）。
- 確かめている試験（文書の設定の画面（#550 の E2c。略号 Templates・Handover は `web/src/documents/documentSettings<略号>.acceptance.test.tsx`、Screen は `documentSettingsScreen.test.tsx`、通しは `web/e2e/document-settings.e2e.ts`））：様式・渡し方・見直しの月数の書きかけは、別の行き先・再読み込み・閉じるの前に確かめ、様式を直しに行っても残る。Templates「保存していない入力があるまま離れる…」、Screen「書きかけを失わない…」の2件。
- 起こりうること・対策（保存の失敗の知らせの上書き。#550、PR #1488。`documents.md` 30節の10）：文書を離れた後に届いた「最後の入力を保存できませんでした」が、次に捨てた操作の知らせに替わって消え、医師が入力の消えたことに気づかない。対策：この知らせと、交付の「確かめるまで、紙を渡さないでください。」（HZ-592）は、職員が閉じるまで、次の知らせと並べて残す（`web/src/documents/lateNotices.ts`）。まだ確かめていないこと：残ることの試験（CarriedFix「HZ-592 枠の知らせ…」）は交付の知らせだけで、保存の失敗の知らせが次の知らせの後も残ることの試験はない。
- 打った直後の［ロック］（#821 の (3) で、本物のブラウザで確かめた）：
  - 確かめたこと：1度は保存した下書きなら、打った約200ミリ秒後に［ロック］を押しても、画面は欄を離れたときの保存をロックの知らせより先に送り、打った文が残る。確かめている試験：通し `web/e2e/record-confirm-notice.e2e.ts`「#821 HZ-110（1度は保存した下書きがある記録）：…」。
  - 残る危険：**まだ1度も保存していない記録の最初の入力は失われる**。欄を離れると記録を作る要求を送るが、その応答を待つ間にサーバーがロックし、続く保存が断られる。空の下書きだけが残り、再認証した後も、入力が消えたことは知らされない。医師が診察を始めてすぐ書き、3秒以内にロックして席を離れたときに起きる。前からある動きで、ロックの処理を変えることになるので、#312 で扱う（本番の前。少なくとも、入力が消えたことを解いた後に知らせる。文書・患者の登録・問診の画面にはその知らせがある）。1度は保存した下書きでも、2つの要求がサーバーで追い越せば同じことが起こりうる（試していない）。自動ロック（10分の無操作）では、3秒の自動の保存が先に済むので起きない。

### HZ-111 送った後に確定・訂正した記録が、会計に反映されない（M3）

- 起こりうること：医事職員が会計連携を送った後に、医師が同じ受付で記録を確定する、または確定した記録を訂正・取り消す。会計の席はレセコンの内容が最新だと思って会計を締める。
- 害：診療行為・病名を送るようになると（M3）、レセコンの会計・請求が記録と食い違う。
- 対策：M2.5 は来院の登録だけを送り、記録の中身（診療行為・病名）を送らないので、送った後の記録がレセコンの内容と食い違うことはない（`visit-flow.md` 13節の9）。M3 で、送った時点の写しと今の中身を比べた「送った後に変わった」の印（時計の前後に頼らない。下の #431 の対策。当初の「送信の `requested_at` と最後の確定・訂正・取消の時刻を比べる」案は #431 で置き換え、#543 で書きぶりを直した）と、送った後の訂正・取消の送信を作る（REQ-505、`visit-flow.md` 10.6、14.13 の U7）。ADR-0035（#423）の後の置き場：中途データは受付の結び付けがある受付だけに送り（`billing-link-m3.md` 4.2、BL-4）、送った後に変わった印・中途データの削除と送り直し・会計確定後の示し方は BL-5 で作る。持ち主が `receipt_system` のとき、受付の取消でレセコンの受付は ZERO から取り消さず、職員に知らせる（`visit-flow.md` 10.6）。
- 対策（#422、口だけ）：`IEncounterRecordFacts` が、版1の確定・訂正・取消の最後の時刻と、その最大の `LastChangedAt` を返す（時刻はどれも DB の now()。下書きの保存・破棄は数えない）。取消した記録は確定した記録の件数に数えないので、記録がすべて取消された受付は送信が 409 `no-finalized-record`。送った後に記録をすべて取消した受付は、受付一覧に「記録はすべて取消」の印が出る（`record-corrections.md` 4.2・6.6・7.5）。受付の取消の止め（当初の 409 `encounter-billing-submitted`）は #431 で `IEncounterReceiptCancellationCheck` に置き換えた（HZ-123）。
- 確かめている試験（#422）：受付と会計 `HZ111_H1_facts_report_the_last_finalize_correction_and_voiding_times_and_a_change_after_sending_is_later_than_the_request`・`HZ111_H1_saving_or_discarding_a_correction_draft_does_not_change_the_facts`・`HZ111_H1_after_a_rejected_send_a_voided_encounter_stays_marked_and_can_be_cancelled_because_nothing_is_at_the_receipt_system`（#431 で期待を置き換えた）・`HZ106_H1_a_finished_encounter_whose_records_are_all_voided_cannot_be_sent_to_billing`
- 対策（#430、BL-4）：中途データ（処方）は、受付に結び付いた確定済みの処方の今の版だけを送り、下書き・破棄・確定していない記録は送らない（`billing-medical-data.md` 6.1）。送った内容は明細の表（`billing_link.submission_drug_item`・`_timing`）に量の型のまま残し、元の処方の版と行を指す（4.3。BL-5 の「送った後に変わった」の比べの土台）。量は `DoseRules` の決まった規則だけで変換し、変換できない行・請求用コードのない行が1つでもあれば受付ごと送らない（409 `dose-not-convertible`・`drug-claim-code-missing`。4.4）。明細の量の組は DB の CHECK でも縛る（成分量・基準の誤り・時点ごとの量に1日量、を拒む）。
- 確かめている試験（#430）：中途データ送信 `MD02_MD03_zero_owner_sends_the_finalized_prescription_as_drug_items_with_the_dose_basis_kept_and_the_mock_receives_the_same_items`・`MD02_a_draft_prescription_or_a_discarded_one_is_not_sent_only_the_current_finalized_version_is`・`MD02_an_encounter_whose_record_is_not_finalized_is_409_and_nothing_is_written`・`MD03_a_line_whose_dose_cannot_be_converted_stops_the_whole_encounter_with_409_dose_not_convertible_and_nothing_is_written`・`MD03_a_prn_usage_line_with_a_daily_dose_left_from_before_911_is_409_dose_not_convertible_and_nothing_is_written_nor_sent`（頓用の行の1日量は送信で受付ごと止める。所有者の接続で入れた確定版で確かめる）・`MD03_a_prn_usage_line_with_a_daily_dose_is_refused_when_saved_400_as_needed_requires_once_and_never_reaches_the_send`（#911 から、保存でもこの形を拒む）。保存で拒んでも、#911 の前に確定した版・書き出しから取り込んだ版・それを写して保存せずに確定した版には頓用の1日量が残りうるので、送信の側の止め（`MedicalDataDoseBasis` の頓用の枝）は保存の側の止めと別に要り、両方を確かめる（PR #945 のコード M1・臨床安全 M2）・`MD03_a_drug_without_a_claim_code_is_409_drug_claim_code_missing_listing_every_hit_line`／中途データDB `MD04_a_drug_item_with_ingredient_basis_a_missing_or_wrong_dose_a_wrong_per_or_a_visit_submission_is_rejected`（3f86cd8 で試験の補助を管理用の接続に替えて通る）／中途データ順番 `Order_medical_data_sends_swapped_patients_repeats_inquiries_resends_and_another_clinic_in_any_order_keep_the_guards`（I4）／組C `C15_the_drug_items_arrive_with_the_dose_types_unchanged_and_an_empty_medical_data_is_rejected_E02`。
- 対策（#431、BL-5）：「送った後に変わった」の印は、送った時点の写し（記録の確定した版と取消の行の数 `record_change_count`、送った明細の処方の版の集まり）と今の中身の比べで決め、時計の前後に頼らない（`billing-link-m3.md` 12.2 の1・12.3。記録の基準は受付で1つの送信 R）。中身が変わった中途データは同じ世代で送り直さない（409 `source-changed-since-submission`）。受理済みの中途データは、削除（`kind = 'medical_data_deletion'`）が `deleted` になってから新しい世代（`generation` を1つ増やし前の世代を指す）で送り直す（409 `replace-not-allowed`。12.4）。削除がレセコンに拒まれたら「レセコンで訂正が要る」と示し、職員が「レセコンで直した」（`billing_link.manual_resolution`。追記だけ）を記録すると、その時点の写しまで印が消え、さらに変われば戻る（12.5）。**削除済みの世代（新しい世代を送る前の R）を指す「直した」は 409 で受けない**（記録すると印が消えて新しい世代の送り忘れ、またはレセコンの手入力と新しい世代の二重になりうる。#431 のPMの記録・PR #476 の臨床安全の必須1。設計メモ 12.5 にも反映）。
- 確かめている試験（#431）：印 `Issue431ChangedMarkTests` の M3B17 の試験すべて（特に `M3B17_HZ111_a_voiding_whose_transaction_began_before_the_send_and_committed_after_it_still_marks_the_record_part`）／新しい世代 `Issue431NewGenerationTests.M3B20_resending_the_same_generation_after_the_contents_changed_is_409_source_changed_since_submission_and_does_not_reach_the_mock` ほか／削除 `Issue431DeletionTests`／直した記録 `Issue431ManualResolutionTests`（`M3B18_a_resolution_on_a_deleted_generation_before_the_new_generation_is_409_writes_nothing_and_keeps_the_mark_and_the_resend_needed` を含む）／順番 `Issue431OrderTests.Order_corrections_prescription_changes_sends_deletions_new_generations_and_resolutions_in_any_order_keep_the_mark_and_ledger_guards`／DB `Issue431DatabaseTests`。
- 対策（#432、BL-6）：台帳とレセコンの照合で、結び付けのある受付の最大の世代の中途データを照会し、ZERO が考える形（受理ならある・削除済みならない）と比べて食い違いを出す（`billing-link-m3.md` 13.4）。削除を送ったが消えていない世代（`rejected`・`still_present`・`not_delivered` など）がレセコンに残っていれば、「直した」の記録がなくても `medical_data_deletion_not_done` で食い違いにする。「レセコンで直した」の記録だけでは一致と数えない（12.5）。
- 確かめている試験（#432）：中途データの照合 `Issue432ReviewFollowUpTests` の `AC2_accepted_medical_data_that_is_at_the_receipt_system_keeps_the_visit_a_match`・`AC2_accepted_medical_data_missing_at_the_receipt_system_is_a_mismatch`・`AC2_another_medical_data_entered_at_the_receipt_system_besides_the_accepted_one_is_a_mismatch`・`AC2_deleted_medical_data_still_at_the_receipt_system_is_a_mismatch`・`AC2_medical_data_only_said_to_be_fixed_at_the_receipt_system_is_never_counted_as_a_match`・`AC5_when_the_medical_data_cannot_be_listed_the_run_could_not_reconcile_and_shows_no_match`、削除が済んでいない世代（PR #482 の臨床安全の必須1）`HZ111_medical_data_whose_deletion_was_rejected_and_not_fixed_is_a_mismatch_not_a_match`・`HZ111_medical_data_whose_deletion_was_found_still_present_is_a_mismatch_until_the_resend_deletes_it`・`HZ111_medical_data_whose_deletion_was_not_delivered_is_a_mismatch`・`Issue432RulesUnitTests` の `HZ111_*`
- 対策（#540）：処方の訂正の確定と取消も「送った後に変わった」の印の時刻に入る（`EncounterPrescriptionFacts.LastCancelledAt`。`prescriptions.md` 15.8 の1・2）。取消した処方は次の世代の明細に入らない。試験：`B1_*`・`B2_cancelling_one_of_two_prescriptions_after_sending_marks_the_change_and_the_new_generation_sends_only_the_remaining_one`（HZ-138）。
- 対策（#543、M3-14。`billing-medical-data.md` 12節、ADR-0058）：中途データに、その受付で出した「当日」の検査の指示の今の版（行が指す検査マスタの版の請求用コード）と、確定して取消していない栄養指導の記録の今の版（指導の日時・時間・形・依頼・書き手だけ。中身・算定の項目は持たない）を入れる。「次回の受診時」「日付」の指示は送らず、下見の `labsNotSent` に示す。印の部分 `lab_orders`・`nutrition` は、送った明細の版の集まり（「直した」の写しがあればその写し）と今の集まり（`IEncounterLabOrdersForBilling.GetFactsManyAsync`・`INutritionRecordFacts.GetEncounterFactsManyAsync`）を比べて決め、時計の前後に頼らない（12.7）。件数が NULL の #543 より前の行は比べない。「送り直すものなし」の判定と削除を受ける前提を検査・栄養指導まで広げた（12.8）。栄養指導の下書きがあれば 409 `open-nutrition-record-drafts`、請求用コードのない当日の検査は 409 `lab-claim-code-missing` で送らない。
- 確かめている試験（#543）：`Issue543LabSendTests`（LN-01〜03）・`Issue543NutritionSendTests`（LN-04・05・14）・`Issue543ChangedMarkTests`（LN-06〜08。時計の見落としは `LN06_*` の取消・確定のトランザクションを送信より先に始める試験）・`Issue543OrderPropertyTests`（LN-13。種を固定した順番の試験）・`Issue543DatabaseTests`（LN-09）・`Issue543DuplicateAndFailureTests`（LN-16）・`Issue543ExportTests`（LN-12）。壊して確かめた（PR #939、12.13.1 の (2)・(5)）：印の比べを送信の時刻と最後の変更の時刻の比べにすると `LN06_HZ111_a_change_whose_transaction_began_before_the_send_and_committed_after_it_still_marks`（lab・nutrition の2件）が落ちる。削除の前提（`CorrectionOperations` の止める条件）を処方・病名だけに戻すと `LN07_deletion_premise_1_…`（2件）と `LN07_deletion_premise_2_…` が、「送り直すものなし」の判定（`EncounterLedger.NothingToResend`）を処方・病名だけに戻すと `LN07_when_every_sent_lab_order_and_nutrition_record_is_cancelled_and_nothing_else_was_sent_…` と `LN07_deletion_premise_2_…`（削除の後の `resendRequired`）が落ちる。
- 対策（#543、件数。#543 のコメントで申し送られた臨床安全の R1・R2）：中途データの行の検査・栄養指導の件数（`lab_item_count`・`nutrition_item_count`）が NULL の行は検査・栄養指導の部分を比べない（#543 より前の行のため。12.7）。新しい行の件数は、書く口が1つ（`MedicalDataLedger.InsertAsync`）で、null にできない明細の一覧の数から入れる。DB は2列が両方 NULL か両方非NULL かだけを CHECK で縛り、新しい行で非NULL であることは縛らない（12.4）。試験：`LN09_every_medical_data_row_the_app_writes_has_both_new_counts_set_and_matching_its_item_rows`（手動・検査だけ・栄養指導だけ・新しい世代・同じ世代の送り直し・自動の送信の6通り）。
- まだ確かめていないこと（#543）：「次回の受診時」の検査を当たる受付で採っても ZERO からは送らない（下見に示し、医事職員がレセコンで入れる。REQ-411 で採取の記録を足すまで。HZ-168）。当日の検査を採らずに患者が帰ったとき、取消せるのは指示を書いた医師だけで、その医師が不在なら「レセコンで直した」で閉じるしかない（12.12。HZ-167）。件数の非NULL は DB で縛っていないので、後から別の書く口（移行・取り込み以外の道）が両方 NULL の新しい行を書くと、その受付では送った後の検査の取消・栄養指導の訂正で印が出ない（取り込みは 12.10 の確かめで、件数 NULL の行を指す明細を拒む）。
- 確かめている試験（#848、PR #934。削除と送り直しの画面の一部。`diseases-ui.md` 14.16）：中途直し画面 `14.16_12.12_削除の窓に、患者の枠・対象の受付（前の日の診療日…）・レセコンの受付を出し、本文は画面B の受付・患者と今の中途データの送信…`・`14.16_［レセコンで直した］の窓にも対象の受付を出し、本文は kind=fixed_at_receipt…`・`14.16_削除済み・送り直しが要るときだけ［新しい内容で送り直す］を出し、本文は replacesSubmissionId…`・`14.16_14.6_削除がレセコンに拒まれた（rejected）ときは［レセコンで直した］と［削除を送り直す］を出し、削除し直しの本文は削除の送信を指す`（#543 で名前と中身を直した）・`14.16_送った後に変わった印がなく、一部だけ登録でもなければ、削除・レセコンで直したを出さない（印は来院の状態の側で読む）`・`14.16_409 なら窓を閉じて…画面B を読み直す。次の操作は新しい鍵`／取消連携画面 `DC-V8_会計待ち（BL-5 の操作が画面B にある前提）…`・`DC-V8_会計済み（BL-5 の操作が画面B にある前提）…`（受入テスト。偽の応答の印を、本物と同じ来院の状態の側 `state.changedAfterSubmission` に置いた）。本物のサーバーで、病名の取消の後に画面B に［中途データを削除する］［レセコンで直した］が出て、削除 → 送り直しで印が消えることを、PR #934 で動かして確かめた（自動の試験にはしていない）。
- 対策（#543 の画面・#1039。`billing-link-m3-ui.md` 14.5〜14.8、`billing-medical-data.md` 6.1a）：
  - 職員の送信（最初の送信と新しい世代）に、窓で見た下見の内容の印（`contentsVersion`）を必須にする。サーバーが送る直前の内容と、レセコンの一覧を読む前と後の2回比べ、違えば 409 `contents-changed` で何も書かず送らない。画面は自動で送り直さず、読み直した内容をもう一度確かめさせる。印のない送信は 400。自動の送信は、本文の値でなくサーバーの中の呼び方で見分ける。
  - 同じ世代の送り直し（`/resends`）も、止まる理由（処方の訂正・栄養指導の記録の下書きなど）があれば 409 で何も書かず送らない（#1039 の E2）。
  - 「送った後に変わった」の印を、画面B の「3. 中途データ」に部分の名前つきで、受付一覧の会計連携の列に注意の形で出し、要対応の件数に入れる。
  - 削除の窓に、削除の後に送り直せない理由があれば書く（削除は止めない）。
- 確かめている試験（#543・#1039）：`Issue543ContentsVersionTests` の `MDV7_*`（見た後の変更5通り・一覧を読んでいる間の変更・止まる理由が先・印がない／形の違う 400・本文で自動を名乗る 400・新しい世代・送る内容でない変更では止まらない・順番の試験 `MDV7_in_any_order_of_looks_changes_drafts_deletions_and_sends_only_the_last_seen_contents_are_ever_sent`）／`Issue1039ResendBlockerTests` の `E2_a_resend_while_a_draft_is_open_is_409_with_the_reason_writes_and_sends_nothing_and_passes_after_it_is_discarded`（3件）・`E2_a_correction_draft_started_while_the_receipt_side_list_is_being_read_stops_the_resend_on_reentry`・`E2_the_automatic_resend_also_stops_with_open_prescription_correction_and_is_not_repeated`・`E2_in_any_order_of_opening_and_discarding_drafts_a_resend_reaches_the_receipt_system_only_when_no_draft_is_open`／中途送信画面 `MD-V7_…`（3件：送る本文の印は窓に出した下見のもの、409 の後に自動で送り直さない、新しい世代）・`MD-V8_…`（部分の名前。知らない値を含む4件）・`MD-V16_…`（3件）・`14.6・#1039_E2_拒否の後に処方の訂正の下書きができていれば、送り直しを押せず、理由を出す…`／中途一覧印 `MD-V8_…`（6件）／中途通し `MD-V7・MD-V12・K-16・HZ-111・HZ-171：…`（窓を開いている間に別の端末の医師が病名を取消すと送信は0件で、見直して送ると受理になる）。壊して確かめた（PR #1067）：サーバーで印の比べと送り直しの止まる理由の確かめを外すと、`Issue543ContentsVersionTests`・`Issue1039ResendBlockerTests` の40件のうち20件が落ちる。画面の側は HZ-106 の同じ確かめ（MD-V7 の3件が落ちる）。
- 対策と確かめている試験（#1309。`billing-link-m3-ui.md` 14.5・14.6）：新しい世代の送り直しが 409 `replace-not-allowed`（中身が元に戻っていた）で断られたら、次の窓を同じ世代の送り直しに戻し、画面を開き直さなくても送れる。その後また中身が変われば、新しい世代で送る。符号14 の拒否の後に内容が変わっていれば（印、または送った病名の取消）、手で入れさせず、対応づけが直ってから送り直すよう書く。中途不明画面受入 `内容が変わって新しい世代で送り直し → … 409 replace-not-allowed → 次は同じ世代の送り直しになり…`・`新しい世代の送り直しの応答が届かず、確かめ直しが 409 replace-not-allowed でも…`・`抜けた後にもう一度内容が変われば、また新しい世代で送り直せる（…HZ-111）`／中途不明画面 `送った後に内容が変わっていれば（%s）、送り直しは新しい世代（対応表を読み直す）になるので…`。壊して確かめた（PR #1317）：`replace-not-allowed` の後も新しい世代のままにすると3件、符号14 で内容の変更を見ないと1件が落ちる。
- 対策（#1327。`billing-link-m3.md` 12.5、`diseases-ui.md` 14.16）：［レセコンで直した］が、職員の見ていない後の訂正まで「直した」にしないようにする。
  - 台帳の応答の一番外側の `correctionContentsVersion`（見た内容の印）を、記録の本文の `expectedCorrectionContentsVersion` で送らせる。印がない・形が違えば 400、今の内容と違えば 409 `contents-changed` で、何も書かない。この照らしは `nothing-to-resolve` より前（見た後に内容が送ったときのものへ戻っても、レセコンに足した内容に気づけるように）。同じ鍵の記録があれば、印を比べず今の状態を返し、二重に記録しない。
  - 画面は、中途データの内容の表を読めない間と読み込み中は［レセコンで直した］を押せない形にする（台帳の後に表を読む）。窓は、変わったところ・表の内容に直したと記録すること・見比べていなければ［やめる］を示し、送る印は窓を開いた時点のものにする。
  - 断られた後は自動で送り直さず、前の表を出さずに読み直して、読み直した状態に合わせて次にすること（見比べて直す、足した内容をレセコンから消す、状態を確かめる）を書く。記録が 200 でも印が残れば、また変わっていることを注意で書く。
- 確かめている試験（#1327）：
  - `Issue1327CorrectionContentsVersionTests`：`CV1_…`（記録の訂正・処方の量・病名の取消・当日の検査の取消・栄養指導の訂正を見た後に入れると 409、何も書かず印が残る。見直すと記録できる）・`CV2_…`（内容が送ったときに戻っても `nothing-to-resolve` でなく `contents-changed`）・`CV3_…`（3本。同じ鍵の確かめ直し、届いていなかった要求の確かめ直し、同時の要求）・`CV4_…`（2本。止まる理由がある受付・削除が拒まれた受付などでも印があり、記録できる）・`CV5_…`（2本。来院だけの受付、件数が NULL の古い送信で、「送った後に変わった」が比べない部分の変更も断る）・`CV6_…`（3本。`nothing-to-resolve` など今ある 409、送り直す前の世代を見た印）・`CV7_…`（2本。HZ-106）・`CV8_fixed_at_receipt_without_a_wellformed_version_is_400_…`・`CV9_…`（印は台帳の応答の一番外側だけ）・`CV10_…`（見る・変える・記録・確かめ直しの順番を入れ替える）。
  - `Issue1327CorrectionContentsUnitTests`：読みの並びで印が変わらないこと、受付・患者・送信・各部分のどれが違っても変わること、値が文字列化に出ないこと。
  - 画面の受入テスト `correctionContentsVersion.acceptance.test.tsx`：送る印と本文（`本文に、台帳の応答の印を…`・`窓を開いた後に台帳を読み直して印が替わっても…`・`台帳の印が null なら押せない形にし…`）、窓の文、`%s：読み直しの間は1文目だけを出し…`、`追記 A_%s：…`（足した内容をレセコンから消すよう書く）、表を読めないとき（`画面を開いたときに…`・`前の表を見た後に…`・`409 contents-changed の後…`）、`%s：完了とだけ書かず…`。
  - 画面の実装の試験 `medicalDataCorrection.test.tsx` の「#1327」：`読みの順：…`・`409 の後に印が消え、中途データが %s でも…`・`窓を開いた後に始まった読み直しの下見が、409 の後に届いても、前の表を出さない`・`台帳の印だけを読めないときは…`。
  - 中途通し `medical-data.e2e.ts` の「#1327」の2本：`#1327・V-07（…）`（窓と結果が分からない間の節が 1366×660・768 で見え、2度押しで2件送らない。印と 409 は応答を差し替えた）・`#1327・HZ-111：…`（本物のサーバーで、窓を開いている間に栄養指導の記録の取消・病名の取消があると記録されず、見直すと記録できる）。
  - 壊して確かめた（PR #1342 の本文）：「変わった」がないときに印を比べず `nothing-to-resolve` を先に返すと `CV2` の2件、来院だけの受付で病名を読まないと `CV4`・`CV7` など、表の読み込み中でも押せる形・台帳より先に下見を頼む形・断られる前の下見を捨てない形にすると実装の試験が落ちる。
- まだ確かめていないこと（#1309 の符号14 の案内。PR #1317 の臨床安全 R3。直していない）：案内の「内容が変わったか」は、処方の訂正・取消、病名の追加、検査の指示や栄養指導の記録の変更を拾わない。拒否された中途データはレセコンにないものとして扱い、「送った後に変わった」の印は診察の記録の変更しか比べないため（印のほかに見るのは、送った病名の取消だけ。コードを読んだ判断）。これらだけが変わった受付では、新しい世代で送り直せるのに、「また拒否されます」とすべてをレセコンで入れる案内が出る。手で入れる表は今の内容なので、古い処方を入れさせることはない。手で入れた後の ZERO からの送信は、送る前の確かめ（409 `receipt-medical-data-exists`）が止める作りだが、この場面を通した試験はない（HZ-107）。
- まだ確かめていないこと（#543 の画面）：栄養指導の記録を送った後に確定して印が出ることの通し試験（MD-V8 の通し試験の部分）は書いていない。画面の試験とサーバーの LN-06 で別々に確かめた。残る限界（`billing-link-m3-ui.md` 14.5）：別の受付からの病名の取消はこの受付の行をロックしないので、比べた直後に取消されると送られ、「送った後に変わった」の印で知らせる。#543 より前に作った送信の行（件数が NULL。架空のデータにしかない）の送り直しは、検査・栄養指導の違いで止まらない。
- まだ確かめていないこと：「直した」の記録の履歴の表示は作っていない（`billing-link-m3-ui.md` 14.13）。処方の取消（REQ-405）を足した後の、処方のある受付の通しの確かめ（12.8）。同じ日・同じ診療科の2つ目の受付で確定した記録は ZERO から送れない（HZ-107）。病名の中途データと病名の部分の印は BL-4b（#467）。レセコンの求める量の基準（内服の数量が1日量・製剤の単位か）は WebORCA に当てて確かめていない（`billing-medical-data.md` 11節の2）。照合は中途データの識別子があるかだけを比べ、明細（薬・量）は比べない。同じ識別子のまま ORCA で明細が直された場合や、送った後に記録が変わった（12.3 の印）受付も、照合では「一致」に出る。照合の行にその印を並べるかは画面の節で決める（PR #482 の臨床安全の推奨5）。ZERO から中途データを送っていない受付は照会しないので、レセコンで職員が手で入れた中途データや2つ目の受付の扱いは照合に出ない（`billing-link-m3.md` 13.7。PR #482 の臨床安全の推奨4）。
- まだ確かめていないこと（#1327。残る危険）：
  - 職員がレセコンを直した後、［レセコンで直した］を押す前に画面を読み直すと、表と印が両方新しくなって照らしを通る。防ぐのは窓の「見比べていなければ［やめる］」の文だけ。
  - その読み直しで、足した内容が取消されて「送った後に変わった」の印もボタンも消えると、409 も起きず、レセコンに足した内容が残ったことを ZERO からは知らせられない（#1327 の前の作りでも同じ）。
  - 台帳の中の読みと読みの間に訂正が入る場合は、試験で割り込めず確かめていない（印と記録の写しを同じ読みの値から作ることで守る）。
  - 台帳の読みと内容の表の読みの間に確定した記録が、後で取消されると、照らしを通る。表には取消された分が残り、それを見てレセコンに足した職員が［レセコンで直した］を押すと記録でき、「送った後に変わった」の印も消える。レセコンには余分な内容が残る（PR #1342 の動作確認が、応答の間に割り込ませて再現した。直し方の案は #1083）。
  - 断られた後の「足した内容をレセコンから消して」の知らせは、画面を離れると残らない。印も消えた受付では、開き直しても、印・ボタン・知らせのどれも出ない（PR #1342 の臨床安全 R2）。
  - 「ZERO から送らない検査」をレセコンに手で入れた後に、医師がその指示を取消しても気づけない。「送った後に変わった」の印も、見た内容の印も、当日の指示しか比べない（PR #1342 の臨床安全 E1）。
- 対策（#822。`billing-link-m3-ui.md` 14.3・14.6）：
  - 「この受付の内容」の表で、量の出ない処方の行（請求用コードなし・量を変換できない）に「量・用法・日数は、医師に確かめてください。」を足す。医事職員は処方の画面を読めず、手で入れる量を確かめる先が画面になかった（PR #1067 の臨床安全 R1）。
  - 中途データの内容の表を出せないときは、［中途データを削除する］を主の形にせず、開いた直後のフォーカスも置かない（見ずに消させない）。
- 確かめている試験（#822）：会計器受入「量の出ない処方の行（…）だけに、…」（2種類の行に出て、量の出ている処方の行・請求用コードのない検査の行には出ない）・「【回帰】処方の%sを、サーバーが返す本物の符号で…」（1日量・1回量・時点ごとの量・2つの換算）・「【回帰】検査の外注・院内を、…」／中途不明画面「中途データの内容を読めないときは、［中途データを削除する］を主の形にせず、…」・「内容を読めれば、…主の形になる…」
- まだ確かめていないこと（#822。残る危険）：量の出ない処方の行には、薬の名前しか出ない。医師に口頭などで確かめた量を、レセコンに正しく入れたかを ZERO は確かめられず、確かめたことも残らない。医師が不在なら確かめられない。

### HZ-112 共用の端末で、前の職員の名前のまま患者・受付を操作する

- 起こりうること：医事職員A（架空）がログアウトもロックもせずに受付の端末を離れる。医事職員B（架空）が帯1を見ないまま、Aの名前で患者の登録、連絡先の変更、識別情報の訂正、受付の作成・取消をする（NFR-012 の3。PR #263 の臨床安全の必須1）。
- 害：監査の記録に、操作した人としてAが残る。誰が識別情報を直したのか、誰が受付を作った・取り消したのかを後から確かめられず、取り違えが起きたときに原因を追えない（真正性）。
- 対策：帯1に今の利用者の氏名と職種を出す。職種はサーバーのセッションの応答の `roles` から取り、権限から推し量らない。表にない職種も隠さない（UI-2-2、`ui-writing.md` 6節、`authentication.md` 7.1節）。帯1の「ロック」（自動ロックと同じ経路。再読み込み・別のタブでもロック画面）と「ログアウト」（サーバーが終えてから画面を移し、失敗したら業務画面のまま知らせる）（UI-2-3、`web-shell.md` 2.0節）。自動ロック（NFR-012 の1）。ロックを解くには再認証。別の利用者がログインしたときは、前の利用者の業務画面・開いていた患者を引き継がない（NFR-012 の3、HZ-006）。
- 確かめている試験：職種API の10件（`UI2_2_the_session_reply_carries_only_nurse_for_a_nurse_only_staff`・`UI2_2_the_roles_of_another_staff_in_the_same_clinic_do_not_leak_into_the_reply`・`UI2_2_a_locked_session_reply_does_not_carry_the_roles` など）／帯1受入「UI-2-2：帯1に氏名と、セッションの職種の名前（日本語）が出る」「UI-2-2：職種は権限の一覧から推し量らない…」「UI-2-3：「ロック」を押すと…ロック画面を出す」「UI-2-3：ロックのAPIが失敗しても、画面はロック画面を出す…」「UI-2-3：「ログアウト」を押すと…業務画面は残らない」「UI-2-3：ログアウトのAPIが失敗したら、ログイン画面に移らず業務画面のまま…」「UI-5-6：失敗の後は、もう一度押せる…」／帯1「表にない名前は隠さず「不明な職種」と出す…」「職種のない利用者は「職種なし」と帯1に出す…」「ログアウトの応答を待つ間も「ロック」は押せ…」／通し（枠）「UI-2-3・NFR-012：「ロック」を押して再読み込みしても、別のタブで開いても、ロック画面に戻り…」「UI-2-2：帯1に利用者の氏名と、サーバーが返す職種が出る」「UI-2-3・UI-7-1：キーボードだけで「ログアウト」でき、サーバーのセッションが終わる…」／土台「設定した時間、操作がないと、業務画面の内容が消え、ロック画面が出る」「ロック画面で『別の利用者でログインする』を選ぶと、前の利用者の業務画面を出さずにログイン画面になる（NFR-012 の3）」。PR #263 の臨床安全のレビューで、ログアウトの失敗を握りつぶしてログイン画面に移る形に壊すと、帯1受入の2件が落ちることを確かめた。
- 起こりうること（#1287。別のタブで利用者が替わったとき。`session-user-match.md` 1節）：共用の端末で、Aのタブを開いたまま、別のタブでBがログインすると、ブラウザの Cookie が全部のタブで入れ替わる。
  - SM-H1：Aの氏名が出たままのタブで患者の登録・受付の作成・記録の確定・印刷などをすると、Bの名前で記録に残る。
  - SM-H2：Aのタブの読み・操作の知らせが、離席したBの無操作の時刻を進め、Bの自動ロック・失効が遅れる。Aのタブの自動ロック・ログアウトが、Bのセッションをロックする・終える。
  - SM-H3：Aのタブで患者を開くと、見ていないBが閲覧した記録が残る。Bの権限で読めた患者の情報が、Aの画面に出る。
- 対策（#1287。`session-user-match.md` 3・4節、ADR-0067、NFR-012 の受入条件5）：認証の要るすべての API（読みを含む）で、画面が表示している利用者の申告を、セッションの利用者（医療機関を含む）と照らす。違えば 401 `session-user-mismatch`、申告がなければ 400 `screen-user-required` で、処理に入らずに断り、何も書かない。無操作の時刻も進めず、Bのセッションは終えない。ログアウトの口でも、違う申告は断る。断られた画面は、患者の情報と入力を消してログイン画面と知らせになる。タブに戻ったとき・ロックの後・パスワードを変えた後・403 の後にも問い合わせて気づく。同じタブで利用者が替わったときの守りは HZ-102 の #1287 の行。
- 確かめている試験（#1287。API は `tests/Zero.Api.Tests/Auth/` の `Issue1287SessionUserMatchTests`・`Issue1287BusinessWriteTests`・`Issue1287PrintAndImportTests`・`Issue1287OrderIndependenceTests`、画面は `web/src/auth/sessionUserMatch.acceptance.test.tsx`、通しは `web/e2e/session-user-match.e2e.ts`）：
  - どの口も断る：API `SU1_SU4_every_endpoint_that_needs_a_login_refuses_the_previous_users_tab`（別の利用者と、別の医療機関の同じ利用者ID）・`SU2_every_endpoint_that_needs_a_login_answers_400_when_the_screen_does_not_say_whom_it_shows`
  - SM-H1：API `SU3_a_business_write_from_the_previous_users_tab_is_refused_and_leaves_no_row`（患者の登録、受付の作成、記録の確定、処方の確定、処方箋の印刷の記録）・`SU3_a_print_or_an_import_from_the_previous_users_tab_is_refused_and_leaves_no_row`（記録の版の印刷の記録、検査結果のファイルの取り込み）。どちらも DB の全部の表が変わらないことと、本人がログインし直せば同じ本文が通ることを見る。`SU11_in_any_order_what_is_written_or_viewed_carries_the_user_shown_on_the_tab`（3つのタブと3人の操作の順番を乱数で変える。種4つ）／通し「SU-17（受付の作成）…」「SU-17（記録の確定）…」「SU-17（印刷。記録の版の写しだけ。…）…」（本物のブラウザの2つのタブ）
  - SM-H2：API `SU5_a_refused_request_does_not_keep_the_later_users_session_alive`・`SU6_the_previous_users_tab_cannot_lock_or_end_the_later_users_session`
  - SM-H3：API `SU7_the_previous_users_tab_cannot_open_a_patient_and_no_view_is_recorded_for_the_later_user`・上の `SU11_…`（閲覧の記録を含む）
  - 断られた画面・問い合わせ：画面「SU-12（#1287）：…」（業務画面・ロック画面・新しいパスワードの画面。患者の氏名・入力が残らない）・「SU-15（#1287）：…」のまとまり
  - 壊して確かめた（PR #1329）：照合を外すと SU-1〜11 の46件が、照らす前に無操作の時刻を進めると SU-5 の6件が、ログアウトの比べを外すと SU-6・10・11 が落ちる。
- 起こりうること（#1402。ブラウザの記憶からの復元）：Aが患者を開いたまま「戻る」でアプリの外へ離れ、別のタブでBがログインする（またはログアウトする）。その後に「進む」を押すと、ブラウザが前のページを記憶から復元し、Aの氏名・患者・入力がサーバーの答えが届くまで見える。答えが遅い・届かない間は見えたままになる（直す前の動き。PR #1385 の動作確認）。
- 対策（#1402。`web-shell.md` 2.3、NFR-012 の3）：離れ始めた時点で画面の全体を無地で覆い（ブラウザが復元の瞬間に出す「最後に描いた絵」に患者を残さない）、記憶に入るときに業務画面を窓ごと見えなくし、復元されたらセッションを尋ね直す。離れなかったときは、覆いは時間で外れる。見せるのは、同じ利用者で業務画面に進めると答えが届いたときだけ。別の利用者・未ログイン・確かめられないときは、患者も入力も捨ててログイン画面にする。ロック画面で離れたときは、サーバーの答えによらず再認証までロックのまま。
- 確かめている試験（#1402）：
  - 離れ始めたときの覆い：通し `web/e2e/leave-cover.e2e.ts`（離れる前に描かれるコマが、どれも覆われている。とどまると外れて、入力とフォーカスが残る）、画面の実装の試験 `web/src/shell/leaveCover.impl.test.tsx`（必ず外れること、ロック・記憶に入るときとの順番）。復元の瞬間に描かれる絵そのものは、画面のメモリを外から読んで測った（`web-shell.md` 2.3 の「測った結果」。自動の試験ではない）
  - 画面の受入テスト `web/src/shell/restoredPage.acceptance.test.tsx`（「#1402 受入条件1…」「…受入条件2…」「…受入条件3…」「…（順番を変えても成り立つ）」のまとまり。種 1402・14020・20261229）
  - 画面の実装の試験 `web/src/shell/restoredPage.impl.test.tsx`：離れた時点で見えない、同じ利用者なら入力・窓・フォーカスが戻る、後から出た窓も見えない、「#1402（NFR-012・HZ-112）：ロック中に離れて復元されても、再認証なしでは解けない」のまとまり
  - 通し `web/e2e/restored-page.e2e.ts` の4件（復元を有効にした Chromium。復元が起きたことを先に照らし、復元の後のコマごとに、ページの文字と欄の値を見る。復元の瞬間に描かれる絵は見ない。別の利用者・未ログイン・サーバーに届かない・同じ利用者）
- まだ確かめていないこと：
  - 職員が帯1を実際に読むかどうかは、ソフトでは確かめられない（対策の限界）。離席のときにロック・ログアウトするかは運用に頼り、自動ロックまでの時間はAの名前で使える。この時間は既定が10分で、管理者1人が1〜60分の間で変えられる（#84 の実装F）。延ばすほど、この危険が増える（気づく手段は HZ-809）。#1287 の照合も、Aのセッションのまま、BがAの画面を使うことは止められない（`session-user-match.md` 7節）。
  - 別のタブでBがログインしても、Aのタブで次の要求が断られるか、タブに戻るまでは、Aの画面（患者の情報を含む）が見えたままになる（`session-user-match.md` 7節。記録は誤らない）。
  - 「進む」での復元（#1402）で残ること：確かめの窓で「離れる」を選んだ後、行き先の応答に1秒より長くかかる（窓が出ない場合は5秒）と、覆いが先に外れ、復元の瞬間に患者の画面が一瞬（数十ミリ秒）出うる（測っていない。`web-shell.md` 2.3 の限界）。Chromium のほかのブラウザ（Safari・Firefox）での動きは確かめていない。確かめ終わるまで、患者と入力は見えない形でページの中に残る（開発者ツールを使えば読める）。
  - 処方箋の印刷の画面が、利用者の入れ替わりで終わる流れは、通し試験では見ていない（サーバーが断ることは SU-3）。
  - ロックしたときに保存していない入力が確かめなしに消えること（PR #263 の臨床安全の推奨1）。ロックの前に下書きとして保存する対策は作っていない（HZ-110、#312）。
  - 帯1の［ログアウト］の後に別の利用者がログインし、前の利用者の氏名や開いていた患者が出ないことを通しで確かめる試験（PR #263 の臨床安全の推奨2。#88 か、次に帯を触る変更で）。通しで見たのは、ロック画面の［別の利用者でログインする］を通る道で、後の医師の氏名が帯1に出て、前の医師の書き込みが送られないことまで（SU-18。HZ-102）。前の利用者の氏名や開いていた患者が出ないことは、SU-18 では照らしていない。画面の試験では、ページを読み込み直すまでの間に前の利用者の氏名も患者も出ないことを SU-14 が、読み込み直した後（画面を描き直して代える）に前の患者を引き継がないことを `web/src/questionnaires/questionnaireLockNotice.acceptance.test.tsx` の「REQ-204：前の人の書きかけのことを、別の利用者・別の医療機関に知らせない」のまとまりが確かめている。
  - 登録できたか分からない状態でログアウトすると、「患者を探して確かめてください」の案内が残らず、次の職員が同じ患者を二重に登録しうる（PR #263 のコード・画面のレビューの推奨1。確かめの文で知らせるようにした（試験：帯1「登録できたか分からないままログアウトを押すと、ログアウトで案内が消えることを書いた専用の文で確かめる…」。#245 の PR で足した）が、案内をログイン画面に持ち越してはいない。同一人物の疑いの一覧で後から拾う。HZ-003）。
  - 実際のブラウザでの見え方の独立の確かめ（PR #263 の動作確認のレビューで、環境の都合で未実施）。

### HZ-113 別の患者・別の受付の画面で処方を入れる・確定する、または別の患者の処方を写す

- 起こりうること：医師が、開いたままの別の患者（同じ読みの P1'）の診察画面や古いタブで処方を入れて確定する。保存・確定の要求が、別の患者・別の受付（同じ患者の別の診療科の受付を含む）を名指ししてしまう。前回の処方を写すときに、同じ読みの別の患者の処方を写す（医療安全情報 No.154、CASE-01-S1 の写す向き）。古い受診の処方を後の日に訂正すると、訂正した日時で並んで一覧の先頭に来て、前回の処方と読んで写す（同じ患者の古い処方。#1397）。
- 害：別人に薬が処方される。本来の患者に処方が出ない。写した処方に別人の薬・量が入る。
- 対策：REQ-402・REQ-403 の4、NFR-027。処方・中身・下書き・版・写した元は、同じ患者の行しか指せない複合の外部キー（`prescriptions.md` 5.3節。写した元は `(tenant_id, copied_from_version_id, patient_id)`）。作成は受付の行をロックし、受付の患者と本文の患者を照らす。保存・確定・破棄は本文の患者・受付を処方の行と照らし、違えば 409 `prescription-context-mismatch` で何も書かない（6.1節）。写す元は同じ患者の今の確定版だけで、違えば 409 `copy-source-mismatch`（6.4節）。どちらも拒否の記録と監査（denied）に残す（8節）。画面は開いた受付の値だけを要求に入れ（PU-1）、写す元の候補は受付から患者を決める口だけで読み（PU-4）、409 では読むだけにして送り直さない（PU-5）。
- 確かめている試験：処方照合 `H2_create_save_finalize_or_discard_with_a_body_that_names_another_patient_or_encounter_is_409_prescription_context_mismatch_and_nothing_is_written`・`H2_a_body_that_names_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_gets_the_prescription`・`REQ403_1_4_the_copy_sources_are_only_the_opened_patients_finalized_prescriptions_even_for_a_patient_with_the_same_reading`・`REQ403_4_copying_another_patients_finalized_prescription_by_id_is_409_copy_source_mismatch_and_creates_nothing`／処方DB `H2_a_prescription_copied_from_another_patients_version_is_refused_by_the_foreign_key`・`H2_a_content_draft_or_version_that_names_another_patient_or_another_prescription_is_refused`・`H2_a_null_in_a_composite_foreign_key_column_is_refused_so_the_match_simple_check_is_not_skipped`／処方順番 `ORDER_prescriptions_never_cross_patients_finalized_versions_never_change_and_finished_encounters_have_no_open_drafts_in_any_order`（種 421・4211・42111）／通し（処方）「H2・HZ-101・REQ-404 の5・HZ-401：2つのタブで同じ読みの P1・P1' の診察画面を開き…」／処方画面 `PU1_…`・`PU4_…`。
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV16_*` の全部（処方の口に、この患者と別の患者の受付・版を渡しても空で、下書き・取消の件数にも入らない。口が患者だけ・受付だけの違うもの、頼んだ版の欠けた答えを返したら、応答全体を返さない。別の患者の記録の行がこの患者の受付を指していても返さない）。参照の面に写す操作は置いていない（写すのは処方の面の［前回の処方を写す］だけ）。
- 確かめている試験（問診。#546）：問診遅れ「HZ-113：同じ患者の別の受付（09:55 と 14:00）でも、前の受付の問診の画像が遅れて届いたら捨てる」、問診栄養「HZ-113：選んだ行の受付（09:55）に問診がなければ、同じ患者の同じ日の別の受付（14:00）の問診を出さず…」。
- 確かめている試験（患者の取り違え・確定した版の書き換えを、操作の順番を変えて。#821 の (3)。偽の API の画面の試験）：`web/src/records/recordPanes.acceptance.test.tsx`「種 %i：70回の操作のどの後でも、5つの決まりが成り立つ」の組（保存・確定・訂正・取消・患者の移動を並べ替え、送る患者・受付が開いているものと同じで、確定した版が変わらないこと。処方の画面の操作は入れていない）。
- 対策（古い受診の処方を前回の処方と読まない。#1397、`record-history.md`・`prescriptions.md`・`prescriptions-ui.md`）：過去の記録と写す元の一覧は、処方の並び・期間の絞り込み・件数の切り方を、確定の日時でなく受診の日（受付の診療日・受付の時刻）で決める。行には受診の日・受付の時刻・診療科を出し、写す元の一覧では開いている受付の処方に「この受付」を付ける。写す元の一覧は、処方の行の下に線を引き、列を上に揃え、薬を1剤ごとに分けて、隣の受診の薬・量と読み違えないようにする。処方の受付が別の患者のもの・見つからないときは、行を落とさず、読み全体を失敗にする。
- 確かめている試験（#1397。API は `tests/Zero.Api.Tests/Orders/Issue1397*Tests.cs`）：自分の患者の処方と受診の日だけが出る `VD7_*`・`CS4_*`／並び・期間・切り方 `VD2_*`・`CS1_*`・`CS2_*`・`VR1_*`・`VR9_*`／操作の順番 `RD1_*`（種 1397・20261228）／受付が別の患者のもの・存在しない `VR7_*`／画面 `web/src/records/historyVisit.test.tsx`（過去の記録の見出し）・`web/src/prescriptions/copySourceVisit.test.tsx`（写す元の一覧の列と「この受付」、薬が1剤ごとに分かれる）／通し `web/e2e/prescription-copy-source-visit.e2e.ts`（同じ日の2つの受付の処方を、受付の時刻・診療科・「この受付」で見分ける。3剤の処方2件の行の下の線・上揃え・薬の切れ目・量が途中で折れないことを3つの画面の大きさで見る）
- まだ確かめていないこと：
  - 拒否の記録の確かめは「拒否の記録が1件以上ある」までで、どの拒否か（`order.prescription_context_mismatch`・`order.copy_source_mismatch`）までは試験で照らしていない（#443 の臨床安全の推奨3）。
  - 別の患者に確定してしまった処方は、#540 で書き手の医師が取消せるようになり、取消した処方は写す元の候補・前回の処方から外れる（`prescriptions.md` 15.6.3、13節の9 を閉じた。HZ-139。試験 `X1_*`・`X2_*`・`X7_*`）。書き手が不在のときは取消せず、候補に出続ける（HZ-137）。
  - 取り込みの経路で、処方が別の患者・受付に結び付く・別の患者の版を写した処方が入る危険は HZ-308。

### HZ-114 量の基準（1回量か1日量か、製剤量か成分量か）・単位を取り違える、写すときに基準・単位・時点ごとの量が変わる、補足に書いた量を見落とす

- 起こりうること：医師が1日量のつもりで1回量として入れる（1日 3錠 が 1回 3錠 × 3回 になる）。成分量の 500mg を製剤量の 500錠 と入れる。その薬に使えない単位・桁を超える値を入れる、全角・「,」の数字を別の値として読まれる。前回の処方を写すときに、基準・単位・時点ごとの量（インスリン 朝6・昼4・夕8）が落ちる・変わる。補足の自由記述に書いた量（「1日2錠まで」）が構造化した量と食い違うのを見落とす。注射・外用の投与総量（キット・本・g・枚）に、1回量の単位（「単位」）や別の薬の単位・桁を超える値を入れる、投与総量を入れないまま確定する（#911）。医師が入れた投与総量が、1日量×日数に対して足りない・多すぎる（例：1日18単位×28日分に1キット）。
- 起こりうること・対策（薬の欄を打ち替えて候補を選ばないまま、別の薬のつもりで量を直す。#1475）：元の薬に別の薬の量が付く。候補から選んでいない間は量・単位を読むだけにする。HZ-901。
- 起こりうること・対策（欄が狭く、量の末尾の桁が切れて読める。#821、PR #1571 の臨床安全 M1）：下書きのカードで `100000` が `10000` に見え、1桁多く入れたことや、写した処方の量に気づかない。
  - 対策（`prescriptions-ui.md` 4.3・4.4）：量・時点ごとの量・投与総量の欄は、入れた文字の分だけ広げ、6桁と小数3桁を末尾まで見せる。用法の名前も、入らないときは次の段へ送って広げる。
  - 確かめている試験：通し（処方面）「#821・HZ-114（PR #1571 の臨床安全 M1・R2）：…」の2件（1366×768・1920×1080）。
  - 残る危険：字体の違う端末では、文字の幅が変わりうる（幅は「0」の字の幅から決めるので、数字はその字体に合わせて広がる）。
- 害：過量・過少の投与（数倍の取り違えになりうる）。投与総量が欠ける・誤ると、薬局が交付するキット・本の数を決められない、または誤った数が交付される。
- 対策：REQ-402 の2・3・4・10〜14、REQ-404 の5、オーナー判断 #57。量は数値・単位・基準を1つの型（`DoseQuantity`）で持ち、基準・単位のない量は型でも DB の CHECK・外部キーでも保存できない（`prescriptions.md` 4.3・5.3節）。単位はその薬に使える単位・その単位の基準と桁だけ（複合の外部キー）。読み取りは丸めずに拒み理由を返し、全角は半角に直して返し、「,」は拒む（4.4節）。1日量・成分量の換算は `DoseRules` の1か所で、変換できないときは値を出さない。写すときは元の行を全列（時点ごとの量を含む）そのまま写す。確定の確かめ（画面P3）に1回量と1日量を基準・単位・製剤量か成分量かつきで並べ、入れた基準の欄に「入れた量」と添える（`prescriptions-ui.md` 5節）。補足に数字と量の単位があれば確かめを求め、確かめた行を版に残す（4.5節）。量の上限などの判定は作らない（REQ-402 の7）。
  投与総量（#911。`prescription-slips.md` 3.4・3.5・5.2・5.3・7.6、ADR-0056 の決定3）：投与総量は1回量・1日量と別の型（`TotalQuantity`。基準はいつも製剤量）と別の列で持つ。単位は、行の版のその薬に投与総量の単位としてある単位・その桁だけ（マスタ `orders.drug_total_unit` と複合の外部キー。数と単位は揃っているか、すべてないかを CHECK で守る）。保存の API は境界で同じ確かめをかけ（`total-unit-not-allowed`・桁の符号・片方だけの `total-incomplete`）、書き出しの取り込みも同じ確かめをかける。投与総量が要るかは、行の版の単位の有無でなく薬の投与経路（注射・外用）で決め、要る行に投与総量がなければ中身は揃わず、確定は 400 `prescription-incomplete`（行ごとの `total-quantity-missing` と、医師の入力で直るか・マスタの更新が要るかの理由 `totalQuantityCause`）。写す・訂正で写すときは投与総量も写す。マスタの新しい版で、注射・外用の薬に投与総量の単位がないファイルは読み込みを拒む（`master-total-units-missing`）。投与総量は換算も比べもせず、確定前の確認（画面P3）で1日量の隣に「3キット（製剤量）」と並べる（臨床安全の R5）。
- 確かめている試験：処方量 `REQ402_4_12_an_invalid_amount_is_400_with_the_reason_code_and_nothing_is_rounded_or_saved`・`REQ402_12_full_width_digits_are_normalized_to_half_width_saved_and_returned_to_the_screen`・`REQ402_2_10_a_unit_not_allowed_for_the_drug_or_a_basis_that_does_not_match_the_unit_is_400_and_not_saved`・`REQ402_2_10_an_amount_without_its_unit_or_basis_is_400_dose_incomplete_even_in_a_draft`・`REQ402_11_14_review_shows_once_and_daily_and_ingredient_amounts_computed_by_the_rules_and_not_convertible_reasons`・`REQ402_13_14_per_timing_doses_are_saved_structured_read_back_finalized_and_the_daily_amount_is_not_convertible_when_they_vary`・`REQ402_3_a_note_with_a_number_and_a_dose_unit_is_flagged_and_finalize_is_409_until_the_physician_acknowledges_the_line`・`REQ402_10_11_the_dose_types_and_the_single_rules_class_exist_and_a_dose_quantity_cannot_be_built_without_unit_per_and_substance`／処方DB `REQ402_2_10_12_a_line_without_unit_or_basis_with_a_unit_not_allowed_or_beyond_the_decimals_is_refused_by_the_database`・`REQ402_13_a_timing_dose_is_only_accepted_on_a_per_timing_line_with_a_known_timing_and_a_positive_amount_within_the_decimals`／処方照合 `REQ403_1_5_the_copy_keeps_a_reference_to_the_source_version_and_changing_and_finalizing_the_copy_leaves_the_source_unchanged`（写すときの基準・単位・時点ごとの量）／処方確定 `REQ404_5_the_review_before_finalize_lists_drug_amount_unit_basis_once_and_daily_usage_and_days_for_every_line`／処方単体（規則ごと）／通し（処方）「H2・HZ-101・REQ-404 の5・HZ-401：…確定の確かめに量・基準・1日量・用法・日数…」（確定の確かめの表の欄）。
  投与総量（#911）：投与総量受入 `PS43_*`（単位でない単位・桁を超える値・片方だけ・内服への投与総量が 400、写す・訂正で写す、review の total）・`PS16_*`（注射・外用の行に投与総量がない処方は確定が 400。古い版を指す行も止まり、訂正で今の版の薬を選び直すと確定できる）・`PS16_R9_*`／投与総量の理由 `PS16_R9_cause_codes_and_the_message_say_master_update_required_only_when_the_master_lacks_the_units`／確定での当て直し `Issue911FinalizeRecheckTests.PS16_a_draft_saved_complete_before_911_whose_current_insulin_line_has_no_total_is_400_on_finalize_and_no_version_is_made`（中身が `complete = true` のまま今の版の注射の行に投与総量がない下書き。#911 の移行の前に保存した下書きと、投与総量だけが欠ける中身を受ける書き出しの取り込みで入りうる。確定は保存のときの `complete` だけでなく今読んだ行に `MasterIndex.IsComplete` を当て直して 400、版は増えない。`not-entered` と `master-update-required` の両方。PR #945 のコード M2・臨床安全 M1）／投与総量DB `PS43_db_*`・`PS41_*`／投与総量マスタ `PS38_*`・`PS41_*`／投与総量の順番 `ORDER_finalized_injection_and_external_lines_always_have_a_total_of_their_drugs_unit_finalized_versions_never_change_and_patients_never_cross`（不変条件 I1〜I6、種は試験の本文）／投与総量書き出し `PS43_export_*`／画面 `prescriptions.total.test.tsx`（投与総量の欄、確定前の確認の列「3キット（製剤量）」・「―」、理由の文）。薬の選び直しと全角の数字（#996、`prescription-slips.md` 17.11 の PS-V14）：同じファイルの「PS-V14：別の注射の薬を選び直すと投与総量が空に戻り…」・「PS-V14：「３」を保存すると欄が「3」になり…」・「PS-V14：半角に直した知らせが出たまま別の薬を選び直したら、前の薬の数の知らせを残さない」・「PS-V14：保存の応答が届くまでに欄を書き換えたら、直した値を入れない」・「PS-V14：投与総量のない注射の行は、確定前の確認の投与総量の列に「未入力」と出す」。
- まだ確かめていないこと：
  - 製剤量への換算（成分量 ÷ 含量）は、製剤の単位の数が整数になるときだけ出す（300mg ÷ 250mg は「変換できない」）。半錠の換算を出すかは臨床安全のレビューで見る。
  - 投与総量のないまま確定した版（#911 より前に確定した注射・外用の処方。中身を後から変えないので残る）は、そのままでは処方箋を刷れない（409 `slip-not-printable` の `total-quantity-missing`。HZ-563、#541）。医師が訂正で投与総量を入れると刷れる。会計連携・過去の記録では、投与総量がないまま読まれる。
  - 投与総量が1日量×日数に対して足りない・多すぎることは、ソフトは計算も比べもしない（`prescription-slips.md` 3.4 の案 B を採らない）。守りは医師の確定前の確認だけ（残りの危険）。
  - 内服用滴剤（記載要領では投与総量）は、今の投与経路（`oral`）では内服と見分けられず、投与総量を求めない（`prescription-slips.md` 15節の8）。
  - 投与総量は会計連携（レセコン）に送らない（`billing-medical-data.md` 4.4。`prescription-slips.md` 15節の9）。
- 紹介状に書く処方の量（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：文にするときに量の名前・基準が落ちる。対策（`documents.md` 4節）：処方箋の量の書き方と同じ1つの関数を通し、求まらない量は「計算できない」「記載なし」と出して行を落とさない。危険事象と確かめている試験は HZ-598（DOC-35）。

### HZ-115 記録を確定した後に処方の下書きが残り、「診察終了」の受付から処方が漏れる

- 起こりうること：医師が処方を下書きのまま記録を確定する、または記録の確定の後に処方を足す。医事職員は「診察終了」を見て会計連携・処方箋に進む。
- 害：処方が会計・処方箋から漏れ、患者に薬が出ない。
- 対策：ADR-0036 の決定3、`prescriptions.md` 3.3・6.5節。医師の SOAP の記録の確定は、同じ受付に確定も破棄もしていない処方の下書き（他の医師の分を含む）があれば 409 `open-prescription-drafts`。記録の確定の後（`examination_finished`・`awaiting_billing`）の受付には処方を作らせない（409 `encounter-examination-finished`）。どちらも受付の行のロックで順に並ぶ。処方の確定は受付の状態を変えない。画面は、下書きがあるうちは記録の［内容を確かめて確定する］を押せなくし、記録の確定の確かめに処方の件数（0件も）を出す（`prescriptions-ui.md` 4.6節）。
- 処方を作れたか分からないまま記録を確定する（#1507、PR #1529 の臨床安全 R1。#821 で確定の窓を直した。略号は HZ-104 の #821 の行）：
  - 起こりうること：処方を作る・写す操作の結果が分からない間や、処方の一覧を読めない間も、記録の［内容を確かめて確定する］は押せる。サーバーで下書きが作られていれば、記録の確定は 409 で止まる。作られていなければ確定でき、「診察終了」の受付には処方を足せない。医師が処方を出したつもりのままになる。
  - 対策（`prescriptions-ui.md` 4.6・5節）：記録の確定の窓の「この受付の処方」の行に、作れたか分からないこと・一覧を読み込めていないこと・窓を開いた後に現れた下書きを、注意の形で書く。「なし」と書くのは、一覧を読めていて、分からない処方も下書きもないときだけ。まだ送っていない間は「［やめる］を押して、処方の面を見てください。」を足す。処方の確定の窓の見比べの行も、読めない・分からないときに件数だけを書かない。確定は止めない。
  - 確かめている試験：処方面実装「記録の確定の窓の「この受付の処方」の行（全文…）」の組・「処方の確定の窓の見比べの行：…」の組／処方面受入「記録の確定の窓：…」の4件／通し（処方面）「#821 V-07・HZ-101・HZ-104・HZ-115：…」の2件（1366×660・1366×768。最も長い文でも、区画を送れば全部読める）。
  - 残る危険：確定の窓のその行を読まずに確定すると、同じことが起きる。ほかの手がかりは、処方の面の「処方を作れたか確かめられませんでした。」と、画面を離れる前の窓（HZ-104 の #1507 の行）。
- 確定の窓の注意が、送らないと見えない・後から現れて気づかない（#821 の (3)。略号：記録面受入は `web/src/records/recordPanes.acceptance.test.tsx`、通し（記録面）は `web/e2e/record-panes-layout.e2e.ts`、窓の部品は `web/src/ui/Dialog.test.tsx`）：
  - 起こりうること：SOAP が長い記録では、処方・検査の指示・栄養指導の依頼の行が、送る区画の下のほうに隠れる。読めていない・下書きがあることに気づかずに確定し、「診察終了」の受付に足せなくなる。窓を開いて長い記録を下まで読んでいる間に下書きが現れても、上に隠れて気づかない。
  - 対策：3つの行を送る区画の先頭に置き、開いた直後に送らずに見せる。次回の目安の行は区画の外に留める。窓を開いた後に注意が新しく現れたら、区画を先頭へ戻す（フォーカスは動かさない。確定を送った後は動かさない）。
  - 確かめている試験：通し（記録面）「#821 追補2節・V-07・HZ-115（…）：…」の4件（記録・訂正。1366×660・1366×768。最も長い氏名と4つの注意が一緒に出る状態）／記録面受入「%sの窓の並び（追補2節。HZ-115）：…」の組／通し `web/e2e/record-confirm-notice.e2e.ts`「#821 HZ-115（1366×660。最も長い氏名）：…」（下まで送った後に処方の下書きが現れたら、先頭へ戻って全文が見える。先頭へ戻す処理を外すと落ちることを、実装の担当が確かめた）。
  - 残る危険：見えている注意を読まずに確定できる（画面は確定を止めない。サーバーに下書きがあれば、処方・検査の指示・栄養指導の依頼のどれでも 409 で止まる）。
  - 残る危険：確定を送っている間に現れた注意では、送信が断られて押し直せる形に戻っても、区画を先頭へ戻さない。下まで送っていた医師は、注意が増えたことに気づかずに押し直せる（下書きがサーバーにあれば、処方・検査の指示・栄養指導の依頼のどれでも確定は止まる。「確かめられない」ことの注意は止めない）。
- 訂正の下書きとの関係（#540、ADR-0041）：記録の確定を止めるのは、新しい処方（版1）の下書きだけにした。確定した処方の訂正の下書き（版2以降）は記録の確定を止めない（止めると、無関係の記録の確定・記録の訂正の確定が止まるため）。訂正の下書きの置き去りで誤った版が送られ・刷られる危険は HZ-141 で扱う（中途データの送信を 409 `open-prescription-correction` で止め、書き手に閉じていない訂正の下書きを返す）。試験は訂正受入 `C11_an_open_correction_draft_does_not_block_finalizing_a_record_while_a_version_1_draft_still_does`・`C10_*`（訂正の下書きがあっても記録の確定が通る。版1の下書きは今のまま止める）。
- 確かめている試験：処方確定 `H1_a_record_cannot_be_finalized_while_a_prescription_draft_is_open_and_after_finalizing_or_discarding_it_the_encounter_moves_to_examination_finished`・`H1_another_physicians_open_prescription_draft_also_blocks_the_record_finalize`・`H1_after_the_record_is_finalized_creating_or_copying_a_prescription_is_409_encounter_examination_finished_and_adds_no_row`・`REQ404_1_2_a_physician_finalizes_and_the_server_records_who_and_when_and_the_encounter_status_does_not_change`／処方順番（不変条件 I4。「記録の確定 → 作成」の並びを種によらず差し込む）。
- まだ確かめていないこと：
  - 受付の状態を手で戻す・進める操作（`visit-flow.md` 10.1）を作るときに同じ確かめを通すこと（`prescriptions.md` 13節の7）。→ #545 で設計した：手で前へ進める操作は作らず、「診察終了」に入る道は医師の記録の確定だけに保つので、戻した後に作った処方の下書きも記録の確定で確かめられる（`reception-list-remaining.md` 4.3 の3、ADR-0055 の決定1）。実装の PR #924 で、受付API `RL11_after_reverting_a_prescription_can_be_made_a_draft_blocks_finalizing_the_record_and_finalizing_both_returns_to_finished_without_touching_the_appointment` が確かめる（戻した後に作った処方の下書きが記録の確定を止め、両方を確定すると「診察終了」に戻る）。
  - 処方のある受付の取消（HZ-105）と処方の作成が同時に来たときの試験 `H1_a_cancel_and_a_prescription_create_sent_at_the_same_time_…` で、受付の行のロックを外すと落ちるか（#443 の臨床安全の推奨6）は確かめていない。

### HZ-116 マスタの版の中身が後から変わり、確定した処方の読み方が医師の確定の後に変わる

- 起こりうること：同じ出典・版のマスタを中身を変えて読み込み直す、または版の行を書き換える。確定した処方の単位の表示名・用法の名前・含量が、確定の後に別の値で読まれる。写した行の薬が販売中止になっているのに、そのまま確定する。
- 害：確定した処方と処方箋・会計連携の内容が食い違う。使えない薬が処方される。
- 対策：`prescriptions.md` 3.2節。読み込んだ版の行（`master_release`・`drug`・`drug_unit`・`usage`）は、所有者を含むどの役割からも UPDATE・DELETE・TRUNCATE できない（トリガー、SQLSTATE `ZR002`）。同じ出典・版で中身の要約値が違うファイルは読み込まない。処方の行は版の行を外部キーで指し、行ごとに出典と版が分かる（REQ-402 の9）。写した行の薬・用法が今の版で使えなければ印を付け、確定を 409 `master-entry-unavailable` で止める（REQ-403 の3）。
- 確かめている試験：処方DB `REQ402_9_even_the_owner_cannot_update_or_delete_a_loaded_master_release_row_ZR002`・`REQ402_9_switching_the_current_master_release_is_allowed_for_the_owner`／処方量 `REQ402_9_each_line_shows_the_master_source_and_version_of_its_drug_and_usage`・`REQ402_9_a_save_naming_a_master_release_that_is_no_longer_current_is_409_master_release_changed`／処方照合 `REQ403_3_a_copied_line_whose_drug_became_unavailable_is_marked_and_cannot_be_finalized_until_the_physician_reselects_it`・`REQ403_3_a_copied_line_from_an_old_master_release_is_marked_release_outdated_when_the_entry_changed_and_blocks_finalize`。投与総量の単位（#911）：投与総量マスタ `PS41_*`（読み込んだ行の書き換えの拒否・分離・前の版の読み直し）／投与総量受入 `PS43_copying_after_the_master_changed_moves_a_line_to_the_current_release_only_when_its_total_unit_set_is_the_same`（単位の組が同じときだけ今の版に移す）。
- まだ確かめていないこと：
  - 同じ出典・版で中身を変えたファイルの読み込みを止めることの自動の試験はない（読み込みの口は開発の種まきだけ。本物のマスタの読み込みのコマンド（OQ-09）のチケットで試験を置く）。
  - 医療機関の削除・保存期間の後の削除でマスタの行を消す流れ（`prescriptions.md` 13節の6）。
  - 取り込みの経路で、取り込み先のマスタの中身が元と違う危険は HZ-309、マスタの版がなくて取り込めない危険は HZ-310。

### HZ-117 訂正の下書きを、別の患者の画面から書く・確定する

- 起こりうること：2つのタブで P1 と P1' を開き、P1' の記録の訂正の下書きに、P1 の画面から P1 の内容を書いて確定する。
- 害：別人の記録の訂正として、別の患者の所見が確定する。
- 対策：訂正の作成・保存・確定・取消・破棄の本文の `patientId`・`encounterId` を記録の患者・受付と照らし、違えば 409 `record-context-mismatch` で何も書かない（`record-corrections.md` 6.0）。訂正の下書きの患者・書き手は記録の患者・書き手に複合の外部キーで縛る。
- 確かめている試験（#422）：訂正受入 `HZ101_NFR027_starting_a_correction_with_another_patient_or_encounter_in_the_body_is_409_and_nothing_is_written`・`HZ101_NFR027_saving_or_finalizing_a_correction_draft_from_another_patients_screen_is_409_and_nothing_is_written`／取消受入 `HZ101_NFR027_voiding_from_another_patients_screen_is_409_and_nothing_is_written`・`HZ101_NFR027_discarding_from_another_patients_screen_is_409_and_nothing_is_written`
- まだ確かめていないこと：画面の帯の表示と、409 を受けたときの読むだけの表示（`record-corrections.md` 16.2 の RC-8）の画面の試験は、#422 の画面の作業で置く。

### HZ-118 取消を、正しい患者への書き直しと思い込む

- 起こりうること：医師が P1' の記録を取消しただけで、P1 に書き直したと思い込む。
- 害：P1 のその日の診療の記録が欠ける。
- 対策：取消は書き直しを自動で行わない（REQ-323 の4）。取消の応答に `encounterRecordsAllVoided` を返し、画面が「正しい患者への書き直しはまだ」を示す（`record-corrections.md` 16.5）。写す元の候補は、まだ書き直していない取消だけ（書き直し済みを外す）。
- 確かめている試験（#422）：取消受入 `HZ108_REQ323_4_voiding_does_not_rewrite_automatically_and_the_rewrite_copies_the_voided_version_into_a_new_unfinalized_draft_of_p1`・`HZ108_REQ323_4_a_voiding_already_rewritten_cannot_be_copied_again_to_p1_or_p3_and_leaves_the_candidates`
- 取消の窓で、取消す記録の中身が見えず、正しい記録を取消す（#821 の (3)。PR #1593 の臨床安全の必須 M2）：
  - 起こりうること：同じ受付に記録が2件あるとき、隣のカードの［取消にする］を押しても、低い画面の窓には記録の番号と確定の日時しか出ず、取り違えに気づかない（直す途中の動き）。取消は元に戻せず、正しい記録が「取消」になって畳まれ、次に読む職員が所見や計画を読み落とす。
  - 対策：取消す版の全文を送る区画の先頭に置き、開いた直後に S の文を見せる。「取消は、正しい患者への書き直しではありません」の文は、全部を区画の外に留める（`record-corrections.md` 16.5）。
  - 確かめている試験：通し `web/e2e/exam-windows-low.e2e.ts`「#821(3)・HZ-118・V-07 の物差しで（…）：記録の取消の窓で、…」の2件（1366×660・1366×768。氏名が最も長い患者。同じ受付の2件の記録のそれぞれで、押した記録の中身だけが出ること、取消されたのが窓で見た記録だけであることも）。
  - 残る危険：見えている中身を読まずに取消せる。2件の記録の S の先頭が同じ文なら、送って読まないと違いに気づけない。
- 取消の窓で、元に戻せないことと、残る指示に気づかない（#821 の (3)。PR #1593 の臨床安全の必須 M3、動作確認の必須 M2）：
  - 起こりうること：低い画面では、短い記録でも、「元に戻せません」と、残る処方・検査の指示・依頼の文が区画の下に隠れる（直す途中の動き）。医師が後で戻せるつもりで取消す。または、別の患者の記録を取消して指示も消えたと思い込み、残った検査の指示で別人が採血される（HZ-503・HZ-508）。
  - 対策：「取消は元に戻せません。」と、残る処方・検査の指示・依頼の件数（読めないときは、確かめられなかったこと）を、1行で区画の外に留める（`record-corrections.md` 16.5）。
  - 確かめている試験：通し `web/e2e/exam-windows-low.e2e.ts` の上と同じ2件（長い記録と短い記録の両方で、開いた直後・理由を書いた後・最後まで送った後・取消している間。検査の指示を読めないときも）／画面 `web/src/records/recordVoidWindow.impl.test.tsx` の「#821 (3)・HZ-118・HZ-503・HZ-508 記録の取消の窓：…」の組（全部残る・検査だけ読めない・3つとも読めない・どれも0件）。1行を区画の中へ戻すと落ちることを、実装の担当が確かめた。
  - 残る危険：外の1行は件数だけで、残った指示をどうすればよいか（別の患者の指示なら検査の面で取消す、など）は、区画を送らないと見えない。処方が残ることは取消の後の知らせでも出るが、検査の指示と依頼が残ることは出ない（#1079）。処方の件数は確定と下書きの合計で、内訳は区画の中にだけ出る。
- まだ確かめていないこと：画面の知らせの試験（#422 の画面の作業）。診察の日のうちに書き直さなければ候補から消え（同じ診療日だけ）、P1 のその日の記録は欠けたまま（HZ-120）。

### HZ-119 書き直しで、本当に別の患者の記録を写す・1つの取消を重ねて写す

- 起こりうること：写す元の候補から、P1' に正しく書かれた記録を誤って取消して P1 に写す。P1 に書き直した後、同じ取消を P1 の別の受付や P3 の受付へもう一度写す。2つの受付で同時に写す。
- 害：別人の診療の内容が、別の患者の記録になる。同じ内容が2人の記録に残る。
- 対策：写せるのは自分が書き、自分が理由つきで取消した記録だけ（取消の行への複合の外部キー）。同じ患者へは写せない（CHECK）。1つの取消に生きている書き直しは1つ（アプリ 409 `rewrite-source-already-rewritten` と、写す元の記録の勧告ロックを取る所有者のトリガー）。書き直しの記録の取消は写す元にしない。候補に写す元の患者（患者番号・氏名・生年月日）を出し、写したことは両方の患者の監査に残る（`record.draft_created`・`record.rewrite_source_copied`）。候補を返した患者ごとに監査を残す（`record.rewrite_sources_listed`）。
- 確かめている試験（#422）：取消受入 `HZ108_REQ323_4_copying_the_same_voiding_into_two_encounters_at_the_same_time_makes_one_rewrite`・`HZ108_REQ323_4_after_discarding_the_rewritten_draft_or_voiding_the_rewritten_record_the_voiding_can_be_copied_again`・`HZ108_HZ010_each_rewrite_candidate_row_shows_the_patient_number_name_and_birth_date_of_that_records_own_patient`・`HZ108_REQ704_the_candidate_list_audits_each_returned_patient`／訂正DB `HZ108_REQ323_4_a_rewrite_record_must_point_at_a_voiding_of_the_same_author_and_another_patient`・`HZ108_REQ323_4_a_second_live_rewrite_of_the_same_voiding_and_a_rewrite_of_a_rewrite_are_refused_by_the_trigger`・`HZ108_two_concurrent_rewrites_of_the_same_voiding_leave_only_one`
- まだ確かめていないこと：最初の1回を P3 に写す読み違いは止められない（P3 の記録を取消せば、元の取消から写し直せる）。

### HZ-120 書き直した記録の診療日が、実際の診察の日とずれる

- 起こりうること：翌日以降に誤りに気づいた医師が、今日の P1 の受付を作って書き直し、P1 の診察の所見・計画が今日の記録として確定する。
- 害：記録の真正性が崩れ、来院していない日の受付・最終来院日・会計連携の来院が P1 に付く。
- 対策：写す先は写す元と同じ診療日の受付だけ（409 `rewrite-service-date-mismatch`、候補も同じ日だけ）。`clinical_at` は写す元の取消した版の値を引き継ぎ、確定の条件 `clinical-at-outside-service-date` が2つ目の守り（`record-corrections.md` 3.4.1）。
- 確かめている試験（#422）：取消受入 `HZ108_REQ323_4_rewriting_into_an_encounter_of_another_service_date_is_409_and_not_a_candidate`・`HZ108_REQ323_4_a_record_corrected_before_voiding_is_rewritten_from_the_voided_latest_version_not_version_1`（引き継ぐのは取消したときの版）
- まだ確かめていないこと：別の日に気づいたときは書き直せず、P1 のその日の記録が欠ける（`record-corrections.md` 15節の8）。医師が書き直しの下書きの `clinical_at` を打ち直すと2つ目の守りは越えられる。2つ目の守りを確かめる受入試験 `HZ108_REQ323_4_a_rewrite_draft_whose_clinical_at_was_moved_to_another_day_is_refused_at_finalize_and_adds_no_version` は、未来の日時を保存しようとして保存の検査（今より後の日時は 400）で落ちる（#422 の実装の PR に書いた。試験の直しが要る）。

### HZ-121 受付ごとの一覧で、取消した別の患者の内容を、この患者の記録として読む

- 起こりうること：P1' の受付を開いた医師が、取消した P1 の所見を P1' の記録として読む。過去の記録の一覧に、取消した記録が普通の記録として出る。
- 害：別人の所見で次の診療の判断をする。
- 対策：受付ごとの一覧は取消した記録に `voiding`（職員・日時・理由）を付け、書き直した先（P1）を出さない。画面は取消した記録の4欄を既定で畳む（`record-corrections.md` 7.2・16.2 の RC-5）。過去の記録の一覧は取消した記録を既定で出さず、`includeVoided=true` で印つきで出す（7.4）。
- 確かめている試験（#422）：取消受入 `HZ108_REQ323_2_the_encounter_record_list_still_shows_the_voided_record_with_the_voiding_and_without_the_rewrite_target`／版と履歴 `HZ108_REQ323_2_a_voided_record_is_hidden_from_the_history_by_default_and_shown_with_the_voiding_when_asked`・`HZ108_REQ323_4_the_history_of_p1_shows_the_rewrite_source_record_but_not_the_other_patient`
- 対策と確かめている試験（診察画面の前回の記録。#1364）：参照の面には取消した記録の中身を出さず、件数だけを出す。前回API `PV4_*` の2つ（取消・下書き・古い版の中身が応答の本文のどこにもない。書き直しの元は ID だけ）・`PV_in_any_order_…`／前回受入 PV-3 の取消の場面
- まだ確かめていないこと：画面で4欄を既定で畳むことの画面の試験と通し（#422 の画面の作業。PR #445 の臨床安全の推奨1）。

### HZ-122 訂正済みの古い版を、最新の内容として読む

- 起こりうること：古い版（第1版）を開いた医師が、訂正の前の値（誤記の HbA1c など）を今の記録として読む。
- 害：誤った値で次の判断をする。
- 対策：版の一覧と中身は、版ごとに状態（`current`・`superseded`・`voided`）と置き換えた版を返し、状態は表から読むたびに決める（`record-corrections.md` 7.3）。画面は開いた版の上に、版の番号と状態の帯をいつも出す（16.3・16.8）。過去の記録の一覧の行は最新の版で、版の番号を返す（画面が「訂正あり（第N版）」を出す）。
- 確かめている試験（#422）：版と履歴 `HZ103_REQ324_1_2_every_version_is_listed_with_status_and_opens_with_the_content_as_finalized`・`HZ108_REQ324_1_a_voided_record_shows_the_voiding_and_only_the_voided_version_is_voided`・`HZ103_REQ302_3_the_history_row_of_a_corrected_record_is_the_latest_version_with_its_number`・`REQ704_opening_the_version_list_and_a_version_is_recorded_as_a_patient_view`
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV4_cancelled_draft_and_superseded_…`／前回受入「記録の古い版は［古い版を見る］から開いたときだけ出る」・「読み直しで版が変わったら、開いていた版の一覧は閉じる」・「3：読み直しの失敗は、前の内容に「古い表示」と時点を付けて残す…」／前回実装「版の一覧から第1版を開くと、「訂正済み」の帯の下に古い中身が出る。…」・「一覧を読んだ後に、その記録が取消されていた…」
- 対策と確かめている試験（読んだ後に取消・訂正されたと分かったときの知らせの置き場。#1364、`record-history.md` 6.5。処方も同じ）：知らせが今の中身の後ろ（面の外）に出ると、取消された中身を今の内容として読み続ける。知らせは、押したボタンのある見出しのすぐ下・中身の前に、［読み直す］と一緒に出し、全部が見えるまで面を送る。前回実装「#1364 PV-30…」の組／通し（前回）「PV-30…」（1366×660・1366×768 の2つのタブで、処方と記録の知らせの全文と［読み直す］が見える）・「PV-30（操作の後のフォーカス…」（［読み直す］の後、フォーカスが同じタブの先頭の［読み直す］にある）。残る危険：取消されたかもしれない今の中身は、読み直すまで知らせの下に残る。
- まだ確かめていないこと：画面の帯の試験（#422 の画面の作業）。

### HZ-123 送った後に取消した受付で、レセコンの側に別の患者の来院が残る

- 起こりうること：「会計待ち」の P1' の受付の記録を取消しても、レセコンには P1' の来院・会計の元が残る。
- 害：別人の会計に診療が付く（HZ-106 の害）。
- 対策（#422）：受付一覧に「記録はすべて取消」の印を出す。
- 対策（#431、BL-5。当初の「送った後の受付は取り消せない（409 `encounter-billing-submitted`）」を差し替え）：受付の取消は、Reception が定め BillingLink が実装する `IEncounterReceiptCancellationCheck`（登録がなければ起動を止める）の答えで止める。`zero` では、レセコンの受付が生きている間は 409 `receipt-visit-cancellation-required` で、レセコンの受付の取消の口（`POST /api/encounters/{id}/receipt-visit-cancellations`）が、レセコンの受付を先に取り消し、取り消せたと分かったトランザクションで ZERO の受付を取り消す（レセコンの受付が生きたまま ZERO の受付だけが取消になる形を作らない）。取り消せなかったら知らせ、照会・送り直しで閉じられる。取消の口・取消の照会・送り直しは、どれも受付の取消の権限の印（`appointment.manage`）が要る。中途データがあれば 409 `medical-data-deletion-required`、送信中・不明なら 409 `billing-state-unsettled`、`zero` の相違（conflict）は黙って取り消さず 409 `receipt-visit-conflict`。`receipt_system` は ZERO の受付を取り消し、「レセコンの側で受付の取消が要る」を「レセコンで取り消した」の記録まで受付一覧に出す（`billing-link-m3.md` 12.6）。送った後の記録の取消は「送った後に変わった」の印にも出る（12.3。HZ-111）。
- 対策（#431、PR #478 の臨床安全の必須1）：画面を開き直した後も、結果の分からない・拒まれた取消と削除を API から見つけて照会・送り直しで閉じられるよう、画面Bの台帳の応答（`GET /api/encounters/{id}/billing-submissions`）に、取消の送信（`visitCancellation`）と最大の世代の削除の送信（`medicalDataDeletion`）の ID・状態・照会が要るか・最後の試行を返す。受付一覧の行と画面Bの状態にも取消の送信の状態（`visitCancellation`）を出し、トランザクション1と2の間に下書きができて「レセコンの受付は取消済み」で残った受付には `receiptVisitCancellation: "cancelled_at_receipt"` を出す。`billing.operate` だけを持つ職員も状態を見られる（照会・送り直しは印が要る。12.6）。
- 確かめている試験（#431）：`Issue431VisitCancellationTests`（M3B-21・22。`M3B21_while_the_cancellation_is_in_flight_a_medical_data_send_is_409_and_does_not_reach_the_mock` を含む：取消の送信中の中途データの送信は 409 `visit-cancellation-unsettled`）、`Issue431ReopenTests`（管理用の接続で ID を読まず、API の応答だけで「unknown → 開き直す → 照会 → 取消済み」「rejected → 開き直す → 送り直し」「削除の unknown → 開き直す → 照会 → 削除済み → 新しい世代」と、取消済みで残った受付の示しを通す）、`Issue431AuthorizationAndLogTests`（取消の権限の印・照らし合わせ）、`Issue431OrderTests.Order_receipt_visit_cancellations_inquiries_resends_reception_cancels_and_hand_cancellations_in_any_order_never_cancel_a_zero_encounter_whose_receipt_visit_is_alive`、受付と会計 `HZ111_H1_after_a_rejected_send_a_voided_encounter_stays_marked_and_can_be_cancelled_because_nothing_is_at_the_receipt_system`
- 確かめている試験（#432、BL-6 の照合）：`Issue432ReviewFollowUpTests.HZ123_a_zero_encounter_cancelled_while_the_receipt_visit_is_alive_is_never_a_match_even_after_recording_cancelled_at_receipt`（`receipt_system` の取り残しは一致にならない。「レセコンで取り消した」の記録の後も同じ）・`AC2_in_a_receipt_system_clinic_a_linked_visit_cancelled_at_the_receipt_system_is_a_mismatch_and_not_receipt_only`、`Issue432RulesUnitTests.HZ123_a_cancelled_zero_encounter_with_no_receipt_visit_is_a_match_only_when_it_was_read_as_cancelled`（受付の取消は状態が取消と読めたときだけ。PR #482 の臨床安全の推奨3）
- 対策と確かめている試験（#1327）：「レセコンで取り消した」の記録（`receipt_visit_cancelled_at_receipt`）には、見た内容の印（HZ-111）を求めない。印が付いていれば 400 で何も書かない。`Issue1327CorrectionContentsVersionTests.CV8_the_record_of_a_visit_cancelled_at_the_receipt_does_not_take_a_version_and_works_without_it`。
- 対策と確かめている試験（#1382。`billing-link-m3.md` 12.13 の8）：取消が結果待ち・不明の間は、中途データの同じ世代の送り直し（自動を含む）も 409 `visit-cancellation-unsettled` で止め、取り消す受付に明細を入れない。`Issue1382ResendWhileCancellingTests` の `RC1_…`〜`RC5_…`・`RC11_…`（場面ごとの中身は HZ-107 の #1382 の行）。
- 対策（#540）：受付一覧に「処方はすべて取消」の印（`prescriptionsAllCancelled`）を出し、処方をすべて取消した受付は、送った中途データを削除して受付を取り消せる（HZ-138）。
- まだ確かめていないこと：取消のダイアログの画面（画面R3。画面設計の後）。ORCA の受付の取消が中途データのある受付を拒むか（12.10 の WebORCA の確かめ）。中途データの中身がある受付で、取消の結果を待つ間に中途データを送る順番のうち、残りの分：確かめたのは、栄養指導のある受付の同じ世代の送り直し（取消の照会の結果待ち。`RC2_…`）と、中身のない受付の最初の送信（取消の送信の結果待ち。`M3B21_…`）だけで、処方・検査のある受付と、中身のある受付の最初の送信は確かめていない（守りの 409 は中身を見ずに答える）。取消・削除の送信の状態の画面の表示と、照会・送り直しのボタン（画面 12.12 の後）。

### HZ-124 書き手の医師が不在で、下書きの破棄・記録の取消ができない

- 起こりうること：書き手の医師が退職・長期の休みで、誤った受付（P1'）の下書きを破棄できず、受付を取り消せない。
- 害：来院していない患者に受付と最終来院日が残る（HZ-108 が閉じない）。
- 対策：#422 では書き手だけが訂正・取消・破棄できる（REQ-321 の5・REQ-323 の6 の【推測】。DB の CHECK と外部キーも書き手に縛る）。
- 確かめている試験：（書き手だけであること）訂正受入 `HZ103_REQ321_5_another_physician_cannot_start_a_correction_and_nothing_is_written_but_the_denial`・取消受入 `HZ108_REQ323_6_another_physician_cannot_void_and_nothing_is_written_but_the_denial`・`HZ102_another_physician_cannot_discard_the_draft_and_nothing_is_written`
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC15_HZ105_an_encounter_with_a_live_document_cannot_be_cancelled_until_it_is_discarded_or_cancelled`。
- まだ確かめていないこと：残る危険。本番の前に、少なくとも破棄と取消を医療機関が許した医師に広げるかを決める（`record-corrections.md` 15節の3）。
- 記録のほかの、書いた本人しか片付けられないもの（#84 の実装G1で足した。`staff-administration.md` 15節の表）：処方（書きかけの確定・破棄、確定したものの訂正・取消）、検査の指示と栄養指導の依頼（書きかけの確定・破棄、確定したものの取消）、栄養指導の記録（管理栄養士）、予診の訂正・取消（看護師・医師・管理栄養士）。害：別の患者に確定した処方が「今の処方」として残り、次回に写される。別の患者への検査の指示が残り、次の受付で不要な採血をする。別の患者に書いた測定値が残る。処方・指示の書きかけは、同じ受付でほかの医師の記録の確定も止める。対策は、その人を無効にする前に本人に片付けてもらうよう窓で頼むこと（HZ-810）。試験：`Issue84AuthorOnlyOperationsTests.SM_V8_the_items_only_the_author_can_do_match_every_author_only_403_in_the_source`（ほかの人には 403 になる操作が、15節の表と合う）。残る危険：HZ-810。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：記録・処方と違い、文書の訂正・取消・破棄は医師なら誰でもできる形に決めた（`documents.md` 6.6 の【推測】）。理由は必須で、行は消えず、書き手でない医師には下書きの中身を見せない。訂正の版の紙には、訂正した医師の氏名が載る。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC13_another_physician_can_correct_the_reason_is_saved_with_the_draft_and_the_first_version_does_not_change`・`DOC14_another_physician_can_discard_a_draft_with_a_reason_without_seeing_its_contents`。残る危険：別の医師が、書き手の意図を確かめずに取消す・訂正する（書き手への知らせは設計にない）。

### HZ-125 別の患者・別の受付に病名を付ける・変える、別の患者の病名の履歴を読む、または送り直しで別の患者に付いたと見誤る

- 起こりうること：医師が、開いたままの同じ読みの P1' の診察画面や古いタブで、P1 の病名を付ける・転帰を付ける・直す。変える要求が、別の患者の受付・別の病名の版を名指しする。P1 の受付の画面から P1' の病名の版の履歴を開く。画面が患者を切り替えても要求の識別子（`requestId`）を作り直さず、P1 に付けたときと同じ識別子で P1' に付ける要求が届き、P1 の病名の ID が「付いた」として返る。
- 害：別人に病名が付き、その病名で会計（BL-4b）・診療の判断が進む。本来の患者に病名が付かず、会計から漏れる。別の患者の病名を開く入口になる。
- 対策：REQ-401、NFR-027、#466 の受入条件1・6。付ける操作は受付の行をロックし、受付の患者と本文の患者を照らす。変える操作は病名の患者・受付の患者・前提の版の病名と患者を本文と照らし、違えば 409 `disease-context-mismatch` で何も書かず、拒否の記録と監査（`disease.context_mismatch`、denied）に残す（`diseases.md` 6.1・8節）。版の履歴は問い合わせの受付から患者を決め、病名の患者と照らした後にだけ閲覧の記録を通す。`encounterId` を省いた・形が違うときは 400（6.4節）。送り直しは「同じ職員・同じ識別子」で探し、付ける操作は同じ受付・同じ患者・同じ中身、変える操作は同じ病名・同じ前提の版・同じ受付・同じ中身のときだけ同じ版を返し、違えば 409 `request-id-reused` で1回目の ID を返さない（6.2 の2・6.3 の3）。中身・版は同じ患者の病名だけを指す複合の外部キー（5.3節）。
- 対策（#470。`diseases.md` 15.5.1・15.5.2・15.10）：別の患者・別の受付に付けてしまった病名は、医師が病名ごとに取消せる（REQ-406）。取消は本文の患者を病名の行（手順1）と受付の行（手順2）の両方と照らし、`versionId` は同じ病名・同じ患者の版に限る（手順6）。違えば 409 `disease-context-mismatch` で何も書かず、拒否の記録と監査（denied）に残す。受付には DB の外部キーがないので、「本文の患者と受付は P1'、病名は P1」の組を止めるのは手順1だけ。同じ `requestId` を別の病名・別の患者の病名の取消に使うと 409 `request-id-reused` で1回目の ID を返さない。取消の前の読みも受付から患者を決め、病名の患者と照らした後にだけ閲覧の記録を通す（409 で値を返さず `patient.viewed` を残さない）。取消の行は病名の患者と同じ患者・同じ病名の版だけを指す複合の外部キー（15.3）。取消した病名は今の病名・重複の知らせ・`ListAsync` から外れ、版の履歴には残る（REQ-406 の9・10）。
- 確かめている試験：病名API `DZ20_AC6_add_or_change_with_a_body_naming_another_patient_or_encounter_is_409_disease_context_mismatch_and_nothing_is_written`・`DZ20_AC6_reading_another_patients_disease_history_through_this_encounter_is_409_without_content_and_without_patient_viewed`・`DZ20_AC6_reading_disease_history_without_a_valid_encounter_id_is_400_or_404_without_content_and_without_patient_viewed`・`DZ10_DZ20_AC1_AC6_adding_with_a_request_id_already_used_for_another_patient_or_another_encounter_is_409_request_id_reused_without_the_first_ids`・`DZ10_DZ20_AC5_AC6_changing_with_a_request_id_already_used_for_another_disease_or_another_patients_disease_is_409_request_id_reused_and_no_version_is_added`・`DZ10_a_request_id_used_by_another_physician_is_not_matched_and_does_not_return_the_other_physicians_disease`／病名DB `DZ03_AC1_a_null_in_a_composite_foreign_key_column_is_refused`・`DZ04_AC1_a_content_or_version_that_names_another_patient_or_another_disease_is_refused_by_the_composite_foreign_keys`／病名順番 `DZ25_…`（種 466・4661・46611）／病名実装 `DZ20_each_mismatched_add_change_or_history_read_leaves_exactly_one_denial_with_the_disease_context_mismatch_code`・`DZ22_AC6_another_clinics_version_id_as_expected_version_is_answered_like_a_nonexistent_version_and_writes_nothing`。
- 確かめている試験（#470、取消の照合。`tests/Zero.Api.Tests/Orders/Issue470DiseaseCancelAcceptanceTests.cs`）：`DZ35_REQ406_6_a_body_patient_encounter_or_version_of_another_patient_is_409_disease_context_mismatch_writes_nothing_and_leav…`（本文の患者・受付・版の取り違えの5つの組が 409 で何も書かれず、拒否の記録が1件。「本文の患者と受付は P2、病名は P1」の組 `CancelBody(p2, e2, v1)` を含む）・`DZ34_REQ406_5_reusing_a_request_id_for_another_disease_or_another_patients_disease_is_409_request_id_reused_without_the_firs…`・`DZ45_REQ406_19_previewing_another_patients_disease_through_this_encounter_is_409_without_values_or_patient_viewed_and_leaves…`・`DZ45_DZ46_another_clinics_ids_are_404_like_nonexistent_ids_for_cancel_preview_and_current_read_and_record_no_view`／取消DB `DZ30_REQ406_1_2_3_…`（別の患者の病名・別の病名の版を指す取消を複合の外部キーが拒む）・`DZ30_REQ406_2_a_null_in_a_required_or_composite_foreign_key_column_is_refused`／取消順番 `DZ25_REQ406_cancellation_invariants_hold_for_any_order_of_operations`（種 4701・4702・4703。P1' の操作で P1 の行が増えない）・病名順番 `DZ25_…`（取消の操作を足した列）。実装の PR #781 で1つずつ壊して確かめた（PR #781 の本文の「確かめたこと」）：取消の手順1（本文の患者と病名の患者）の照合を外すと、DZ35 の照合（「本文の患者と受付は P2、病名は P1」の組が 200 になる）・取消順番 DZ25（3つの種）・DZ44 が落ちる。手順2（受付の患者と本文の患者）の照合を外すと、DZ35 の照合（「本文の患者は病名と同じだが、受付が別の患者」の組が 200 になる）・取消順番 DZ25（2つの種）が落ちる。取消の前の読みの手順4 の照合を外すと、DZ45 の照合の試験が落ちる。
- 確かめている試験（遅れて届いた・別の受付の応答を出さないこと。画面）：`web/src/diseases/diseases.test.tsx`「DU3_一覧の応答の patientId・encounterId が開いた受付と違えば…」・「DU3_P1 の一覧の応答を遅らせ…」・「DU3_P1 の版の履歴の応答を遅らせ…」。
- 対策と確かめている試験（#821 の (2)。画面。略号 病名面受入・病名の同名・病名の表は `web/src/diseases/diseasePanelLayout.acceptance.test.tsx`・`web/src/diseases/sameNameRows.impl.test.tsx`・`web/e2e/disease-table-layout.e2e.ts`）：同じ患者の別の病名の行を取り違えないこと。病名の表の列を「病名」「開始日」にまとめたので、開始日と、確定した医師・日時を行に残し、行の読み上げの名前にも入れる（同じ名前の病名が並んでも見分けられる）。病名面受入「種 %i：並びの変わる表のどの行のボタンを押しても、段・窓・送った先・変わる病名が、その行の病名と同じ」の組（種 821・1500）・「継続中と転帰済みの表が、件数の入った名前で別々に出る…」・「確定した後：フォーカスは、その病名の行…」／病名の同名「どの行にも、その病名の開始日と確定の日時が出る…」・「読み上げの名前だけでも、4つの行を見分けられる…」・「%s の行の［主病・疑いを変える］：…その病名だけに版を足す」の組（開始日と読み上げの名前を外すと落ちることを、実装の担当が確かめた）。
- 病名の確定の窓で、患者の行とボタンが窓の外に切れる（#821 の (3)。PR #1593 のコード・臨床安全の必須 M1。直す途中の動き）：対策：中身だけを送る共通の区画に載せ、患者とボタンを区画の外に留める。確かめている試験：通し `web/e2e/exam-windows-low.e2e.ts`「#821(3)・HZ-125・V-07 の物差しで（…）：病名の訂正の確定の窓で、…」の2件（1366×660・1366×768。氏名が最も長い患者、理由500字。開いた直後・最後まで送った後・結果が分からない間）。追加・転帰・重なる病名がある場合の高さは測っていない（同じ部品）。
- まだ確かめていないこと：
  - 版ごとの取消は作らないので、取り違えた受付で前からある病名に転帰・訂正を足した場合は、その受付を取り消せないまま残る（REQ-406 の「作らないもの」）。取消の前の読みが `createdInThisEncounter = false` と `versions` で前からある病名であることを示す（HZ-152 の (b)）。取消で新しく生まれる危険は HZ-152（誤って取消した病名を戻せず付け直せない、診察終了の後は訂正でも戻せない）・HZ-153（取消を正しい患者への付け直しと思い込む）。
  - 取消の画面（U-5。#848、PR #934）の試験：取消画面 `DU8_取消の要求は URL が押した行の病名、本文が開いている受付の patientId・encounterId と、取消の前の読みが返した今の版…`・`DU8_取消の前の読みの応答の先頭が開いている受付・患者と合わない…`・`DU8_HZ125_P1 の取消の前の読みを遅らせたまま P1′ に切り替えると窓が閉じ…`・`DU8_DC-V9_結果の分からない取消の後に患者を切り替えると…次の取消は新しい requestId で送る`・`DU8_窓を開き直すたびに新しい requestId を作る`・`3.5_種 ${seed}：開く・切り替え・遅れた応答・送る・やめるをどの順に並べても、窓の病名と取消の要求は開いている患者のもの`（`diseases.md` 15.13 の本文の値と `requestId` の作り直し）、取消画面実装 `14.13_UI-7-6_結果が分からない（503）まま Esc で閉じると、フォーカスは面D1 に残した［取消にできたか確かめる］（body でない）`・`14.13_UI-7-6_通信の失敗のまま［やめる］で閉じても、フォーカスは［取消にできたか確かめる］…`（結果の分からない取消を確かめる操作を見失わない。この確かめを外すと2本とも落ちることを確かめた）。本物のブラウザの通しは取消通し（`disease-cancel.e2e.ts`）の DC-V2 (d)・DC-V4。患者の切り替えを本物のブラウザで通す試験はなく、画面の試験だけで確かめる。
  - 開始日も確定の日時も同じ、同じ名前の病名が2つ並んだときは、行の文字だけでは見分けられない（分までの表示。#821）。
  - 1366×768 で氏名が最も長い患者（1366×660 ではどの患者でも）では、病名の面を開いた直後に「継続中（N件）」だけが見え、病名は面を送らないと読めない（残る危険。PR #1587）。主病・疑いを見ないまま別のタブへ移りうる。

### HZ-126 確定した病名が黙って書き換わる（版の枝分かれ、同時の変更の上書き、マスタの行の書き換え）

- 起こりうること：2人の医師が同じ病名を同時に変え、片方の変更（転帰・主病の印）が黙って消える。確定した版・中身・修飾語が後から書き換わる。読み込んだマスタの行（傷病名コード）が書き換わり、確定した病名の送る符号が変わる。
- 害：転帰の付け忘れ・二重の主病のまま会計・診療が進む。訂正の前の内容が失われ、誰が何を確定したかが分からなくなる（REQ-320・321）。
- 対策：#466 の受入条件5。版は追記だけ（`zero_app` に UPDATE・DELETE・TRUNCATE を与えない）。版は前の版を指す1本の列で、同じ版を2つの版が置き換えることを一意の制約が拒む。変える操作は患者ごとの勧告ロックの下で前提の版が今の版かを確かめ、違えば 409 `disease-version-conflict`（`diseases.md` 5.3・6.0節）。版が指した中身に修飾語を足すと `ZR003`。病名・修飾語のマスタの行は所有者からも書き換え・削除・TRUNCATE できない（`ZR002`）。送る傷病名コードは版が指すマスタの行の値（今の版で引き直さない。4.3節）。
- 確かめている試験：病名API `DZ07_AC5_two_changes_sent_at_the_same_time_from_the_same_version_one_wins_and_the_other_is_409_disease_version_conflict`・`DZ07_a_change_based_on_a_superseded_version_is_409_disease_version_conflict_and_does_not_overwrite`・`DZ11_AC5_outcome_updated_and_corrected_make_versions_2_3_4_and_earlier_versions_and_contents_do_not_change`／病名DB `DZ05_AC5_the_version_chain_is_linear_numbered_without_gaps_and_a_correction_needs_a_reason`・`DZ06_AC5_…`・`DZ08_AC5_even_the_owner_cannot_update_or_delete_a_loaded_disease_master_row_ZR002`・`DZ08_AC5_even_the_owner_cannot_truncate_the_disease_master`／病名読み `DZ15_AC3_AC4_ListAsync_returns_only_the_versions_finalized_on_that_encounter_the_latest_per_disease_with_typed_fields`（新しいマスタの版で符号が変わっても版の値）／病名順番 `DZ25_…`（I2・I3）／病名実装 `DZ08_the_fictional_disease_master_loads_once_and_a_file_with_the_same_version_but_changed_content_is_refused`。
- まだ確かめていないこと：本物のマスタ（MEDIS 標準病名マスタなど。OQ-09）の読み込みの口はまだなく、架空のマスタの開発の種まきだけ。

### HZ-127 「診察終了」の後に病名の版が増える、または受付の外で付けた転帰がレセコンに届かない

- 起こりうること：記録の確定（`examination_finished`）・会計待ちの後の受付で病名を付ける・変え、送った後に送る内容が変わる。月末に受付なしで転帰をまとめて付け直し、その転帰がどの受付の送信にも載らない。
- 害：レセコンの病名と ZERO の病名が食い違い、請求の誤り・病名漏れになる。
- 対策：#466 の受入条件2、`diseases.md` 3.4・4.4節。版は必ず受付で確定し（`encounter_id` 非NULL）、受付が `accepted`・`pre_examined`・`in_examination` のときだけ版を足す（受付の行のロックの下で確かめる。`DiseasesEndpoints.StatusRefusal` が拒まない3つの状態）。それ以外は 409 `encounter-examination-finished`・`encounter-cancelled`。病名の版がある受付は取り消せない（409 `encounter-has-records`）。受付なしの確定は作らない。例外：病名の取消（REQ-406。#470）は版を足さないが、診察終了・会計待ち・会計済みの受付の病名も取消せ、取消すとその受付の `ListAsync` が返す版が減る。減るのは取消した病名の版だけで、診察終了の時点の集合を S0、取消した病名の版を C とすると、いまの集合 S は S = S0 − C（`diseases.md` 4.4 を書き直した 15.6。REQ-406 の7・9）。送った後の取消は「送った後に変わった」の印で拾う（REQ-406 の13。HZ-156）。取消の後に版を足すことは、アプリ（409 `disease-cancelled`）と所有者のトリガー（版の INSERT の取消の確かめ）の両方が拒む（`diseases.md` 15.3・15.5.4）。
- 確かめている試験：病名API `DZ13_AC2_adding_or_changing_on_a_finished_awaiting_billing_or_cancelled_encounter_is_409_and_adds_nothing`・`DZ13_an_encounter_with_a_finalized_disease_version_cannot_be_cancelled_409_encounter_has_records`・`DZ13_a_cancel_and_a_disease_add_sent_at_the_same_time_never_leave_a_cancelled_encounter_with_a_disease_version`／病名順番 `DZ25_…`（I4。#470 で S = S0 − C に書き直した。「記録の確定 → 付ける」「診察終了の受付の病名を別の受付で変える」「取消の後の転帰（409 `disease-cancelled`）」「診察終了の受付の病名を、同じ患者の別の受付から取消す」の4つを種によらず必ず1回ずつ差し込み、前提がなければその場で作り、終わりに4つとも起きたことを確かめる。最後の差し込みが、C が空でない形で S = S0 − C を確かめる。PR #781 の 2c210871）／病名実装 `DZ13_AC2_adding_and_changing_on_an_in_examination_encounter_succeed_and_the_status_stays_in_examination`／取消 `DZ33_REQ406_3_after_cancelling_outcome_update_and_correction_are_409_disease_cancelled_and_a_second_cancel_is_409_disease_al…`・`DZ35_REQ406_7_a_disease_can_be_cancelled_from_an_encounter_of_the_same_patient_in_any_state_but_cancelled_and_the_operating_…`・`DZ39_REQ406_12_…`（取消した病名の版だけの受付は取り消せ、取消していない版が1つでもあれば 409 `encounter-has-records`）／取消DB `DZ31_REQ406_3_the_trigger_refuses_a_new_version_on_a_cancelled_disease`（実装の PR #781 で、版の INSERT のトリガーの取消の確かめを外すと、転帰・変更・訂正の3つとも落ちることを確かめた）。
- まだ確かめていないこと：受付の外で病名を整理する操作（月末の転帰の付け直し）は作っていない（`diseases.md` 12節の未決1）。受付の状態を手で戻す操作を作るときは、戻した後に増えた版を「送った後に変わった」（BL-5）で扱う（12節の未決2）。→ #545 で設計した：会計連携の側に送信・照会・確定の行か終わりのない確定と同時の送信の仕事があれば「診察終了」から戻せないので、戻した受付には送信の行がなく、「送った後に」版が増えることは起きない。戻している間に足した版は、再び確定した後の初めての送信に載る（`reception-list-remaining.md` 15.3、ADR-0055 の決定3）。`IsCurrent = false` の版を送るかは BL-4b で決める（12節の未決3）。

### HZ-128 マスタにない病名（未コード化）を、コード化した病名と気づかずに送る

- 起こりうること：医師がマスタにない病名を自由記述で付け、医事職員が未コード化の符号（`0000999`）のまま送ったことに気づかない。
- 害：レセコンで病名の確認・返戻になり、請求が遅れる。
- 対策：REQ-401 の1、`diseases.md` 4.2・7.2節。未コード化の病名は `coded: false` で、一覧・版の履歴でコード化した病名と見分けられる。公開の読みは未コード化の病名を決まった符号と名前で返す（符号は `DiseaseClaimCode.Uncoded` の1か所）。マスタの傷病名コードは未コード化の符号と重なれない（CHECK と読み込みの確かめ）。
- 確かめている試験：病名API `DZ10_AC1_an_uncoded_disease_is_added_with_the_physicians_text_and_is_marked_as_not_from_the_master`／病名読み `DZ15_AC3_AC4_…`（未コード化は `0000999` と名前）・`DZ01_AC4_the_uncoded_claim_code_is_one_constant_0000999_and_the_public_types_exist`／病名DB `DZ02_AC4_the_disease_master_refuses_a_claim_code_that_is_not_seven_digits_or_is_the_uncoded_code`。
- 確かめている試験（#1475。画面）：病名の欄に打っただけではマスタにない病名として付かないこと。`web/src/diseases/nameText.acceptance.test.tsx`「まだ選んでいない段で打っただけ：…」。打っただけの文字が残ったまま確定へ進む危険は HZ-901。
- 確かめている試験（#821 の (2)。画面。略号 病名面受入・病名の同名・病名の表は `web/src/diseases/diseasePanelLayout.acceptance.test.tsx`・`web/src/diseases/sameNameRows.impl.test.tsx`・`web/e2e/disease-table-layout.e2e.ts`）：病名の一覧で、「マスタにない病名」の印を病名の前に文字で出し、病名の文字に破線の下線を引く。病名面受入「主病・疑い・マスタにない病名の印は、その病名の行だけに文字で出る…」／病名の表「#821(2)：…200文字の病名と3つの印がある病名の表は横にはみ出さず…」の3件（1366×660・1366×768・1920×1080。印と病名の文字が切れない。破線の下線がある）。
- まだ確かめていないこと：未コード化の符号 `0000999` は一次資料で確かめていない【要確認】（12節の未決6）。BL-4b の下見で「マスタにない病名」を知らせる表示は後のチケット。表記の揺れ（全角・半角の空白など）で未コード化の病名の重複の知らせがすり抜ける（#469 の PM の申し送り(4)。知らせるだけなので見送り）。

### HZ-129 別の受付・別の患者の会計の結果を見せる、または誤って会計済みにする

- 起こりうること：医事職員が会計の窓口で受付の会計の結果を照会したとき、同じ患者・同じ日・同じ診療科の別の受付の伝票を、この受付の伝票として読む。特に、同じ日・同じ診療科の2つの来院で片方だけ会計が済んだとき、もう一方の受付の照会がその伝票を見つけて「会計確定済み」と読み、会計の済んでいない受付を「会計済み」にする（PR #570 のコードのレビューの必須1）。古い照会の結果のまま会計済みにする。1つの伝票で2つの受付を会計済みにする。
- 害：会計の済んでいない来院が「会計済み」に見え、未収・会計漏れに気づかない（日の終わりの見直し CASE-01-R12 でも見つからない）。別の来院の金額を患者に伝える。
- 対策：`billing-link-m3.md` 14.2 の5・5の2、14.4 の表の8〜12、14.5・14.6 の4。受付とレセコンの側は `visit_link`（患者番号・診療日・診療科）だけで突き合わせ、同じまとめ伝票番号の組が1つで、かつ同じ鍵の来院がレセコンの受付の一覧にも ZERO の側にも1つだけのときだけ `found` にする（それ以外は `ambiguous` で伝票・金額を出さず、会計済みにできない。受付は「会計待ち」に残り R12 で見つかる）。レセコンの受付の一覧が読めなければ `unavailable`。別の受付の会計済みに使った伝票は使わない（`invoice_settled_elsewhere`、`settlement_confirmed_invoice` の `UNIQUE (tenant_id, invoice_number)`）。会計済みは受付の最新の照会だけで行い、古い照会・別の受付の照会は 409 `settlement-inquiry-stale`。照会の後に同じ鍵の来院が増えた・レセコンの受付を取り消した・結び付けを外したときも会計済みにしない。確認の行は外部キーで受付・照会・患者に結ぶ（14.5）。会計済みの受付は取り消せない（409 `encounter-settled`。14.3）。画面は `ambiguous` の理由と数だけを出す。
- 確かめている試験（#542）：会計照会 `AC3_two_invoice_groups_are_ambiguous_and_show_no_amount`（M3B-29）・`AC1_an_invoice_of_another_day_or_another_department_is_not_a_candidate`・`AC3_receipt_system_owner_two_encounters_on_the_same_key_with_only_one_settled_are_both_ambiguous`・`AC3_zero_owner_with_a_second_visit_registered_directly_at_the_receipt_system_is_ambiguous`・`AC3_a_second_zero_encounter_on_the_same_key_makes_the_inquiry_ambiguous_even_when_the_receipt_system_lists_one_visit`・`AC3_when_the_receipt_visit_list_cannot_be_read_the_inquiry_is_unavailable_not_found`・`AC3_an_invoice_already_used_for_another_encounters_settlement_is_ambiguous`（M3B-36）／会計済み `AC3_an_older_inquiry_cannot_settle_only_the_latest_one_can`・`AC3_an_inquiry_of_another_encounter_cannot_be_used_to_settle_this_one`・`AC3_when_a_second_encounter_on_the_same_key_appeared_after_the_inquiry_confirming_is_refused_as_stale`・`AC3_when_the_receipt_visit_was_cancelled_after_the_found_inquiry_confirming_is_refused`（M3B-31・32）・`AC4_one_invoice_confirmed_for_two_encounters_at_the_same_time_settles_only_one`・`AC4_two_clerks_confirming_at_the_same_time_settle_once_and_the_other_is_already_settled`・`AC4_the_same_key_sent_for_two_encounters_at_the_same_time_lets_only_one_through`・`AC2_with_the_setting_on_only_a_found_inquiry_settles`（M3B-33）／会計順番 `D1_only_the_latest_found_inquiry_of_the_right_patient_settles_whatever_the_order`・`D2_one_invoice_settles_at_most_one_encounter_whatever_the_order`／会計DB `AC5_the_confirmation_tables_refuse_a_second_settlement_a_reused_invoice_a_reused_key_and_a_foreign_inquiry`・`AC5_the_inquiry_checks_refuse_every_mix_of_outcome_cause_and_count_including_nulls`（M3B-35）／会計取消 `AC2_a_settled_encounter_whose_records_are_all_voided_cannot_be_cancelled_by_the_receipt_visit_cancellation_and_nothing_is_sent` ほか2件（M3B-37）／会計実装 `AC3_when_only_the_receipt_visit_is_cancelled_and_the_encounter_remains_confirming_and_inquiring_are_409_receipt_visit_cancelled`・`AC1_the_reception_list_row_carries_only_the_latest_inquiry_state_and_time_without_amounts`・`AC2_found_then_confirm_settles_the_encounter_with_the_transition_pointing_to_the_confirmation_and_no_amount_in_the_reply`／連携画面 `HZ-129：決められない（ambiguous）は理由と数を出し、伝票・金額を出さず会計済みにできない`・`REQ-510-4：照会が古くなった（409 settlement-inquiry-stale）ときは会計済みにせず、読み直して知らせる`・`REQ-502-3：受付一覧の会計連携の列は、最新の照会が伝票を見つけたら「会計確定済み」を足し、受理の文字を消さない`／通し（症例）`CASE-01（場面1〜5・7・9 と9の後）`（R12：症例の患者の本日の受付がすべて「会計済み」か「取消」で、P1 の会計の結果は照会で見つけた伝票と会計済みにした職員を持つ）。
- まだ確かめていないこと：`ambiguous` になった受付を進める・誤って会計済みにした受付を戻す手当てはない。#545（M3-16）の手での戻しは「会計待ち」「会計済み」から戻さないと決めた（会計連携の台帳の事実と状態を食い違わせないため。`reception-list-remaining.md` 4.2・15.3、ADR-0055 の決定1）。職員はレセコンで確かめ、受付は「会計待ち」（または「会計済み」）のまま残る（「会計待ち」は R12 で見つかる。誤って「会計済み」にした受付は R12 で見つからない）。流れを決めるのは別のチケット（`reception-list-remaining.md` 16節の6）。模擬の相手が会計を確定した受付の取消を拒むこと（12.7）はまだ入れていない（14.3。ZERO の側は 409 `encounter-settled` で部品を呼ばない）。ORCA の受付の一覧の範囲（7.2）と収納情報の実際の形は M4 で確かめる。照会で `found` になった後に結び付けを外したら会計済みにしない（409 `receipt-visit-not-linked`）という対策には試験がない（`receipt-visit-not-linked` を確かめているのは、照会する前から結び付けがない `AC3_an_encounter_without_a_receipt_visit_link_cannot_be_inquired` だけ）。M3 には結び付けを外す操作がない（`billing-link-m3.md` 4.1・13節）ので今は起こらないが、`visit_link_current` と外す操作を足す変更で、この試験を足す（PR #613 の臨床安全のレビューの推奨1）。

### HZ-130 会計の結果が取得できないのに0円・未収なしと見せる

- 起こりうること：レセコンが止まっている・応答が途切れた・伝票や未収の一覧が途中で切れた・金額の項目が欠けたときに、画面が「0円」「未収なし」「伝票はまだありません」と出し、医事職員が会計が済んだ・未収がないと読む。
- 害：未収の見落とし。患者に誤った金額を伝える。
- 対策：`billing-link-m3.md` 14.4 の6・14.5・14.9、REQ-510 の3。照会できない・一覧が途切れたときは `unavailable`（「取得できなかった」）とし、候補0件で途切れのないときだけ `not_found`（「伝票はまだありません」）にする。金額は `null`（取得できなかった、`obtained: false`）と0を型と応答で分け、未収の一覧の途切れは未収だけ `obtained: false` にする。相手の応答の形の誤り（負の請求額など）は `unavailable` で、サーバーの誤りにしない。DB は金額の負を拒み（未収は過払いの負を受ける）、`null` を0にしない。`unavailable` では会計済みにできない。ZERO は金額を足し合わせない（2伝票は2行。ADR-0006）。
- 確かめている試験（#542）：会計照会 `AC1_an_unreachable_or_malformed_answer_is_unavailable_with_no_zero_and_cannot_settle`・`AC1_a_truncated_invoice_list_without_candidates_is_unavailable_not_no_invoice`・`AC1_a_missing_amount_is_not_obtained_and_an_overpaid_unpaid_stays_negative`・`AC1_no_candidate_and_no_truncation_is_not_found_and_shows_no_amount`・`AC1_an_encounter_never_inquired_reads_as_none_with_no_invoice`・`AC1_two_invoices_of_one_group_stay_two_lines_and_nothing_is_added_up`（M3B-30・26）／会計権限 `AC1_an_adapter_that_throws_is_unavailable_and_its_message_is_not_logged_or_shown`／会計DB `AC5_the_invoice_amounts_refuse_negatives_except_unpaid_and_keep_null_apart_from_zero`／会計実装 `AC1_a_negative_billed_amount_from_the_adapter_is_unavailable_not_a_server_error`／連携画面 `REQ-510-3・HZ-130：取得できなかった金額は「取得できなかった」と出し、0 円と出さない`・`REQ-510-3・HZ-130：照会できなかった（unavailable）は「取得できなかった」と出し、金額・0円・「伝票はまだありません」を出さない`・`REQ-510-3：伝票がない（not_found）は「伝票はまだありません」と出し、取得できなかったと分ける`。
- まだ確かめていないこと：模擬の相手を止めた状態で照会し、画面に「取得できなかった」が出て「0円」が出ないこと（`billing-link-m3.md` 14.11 の動かして確かめることの2つ目）は、実ブラウザで見ていない。開発の環境の模擬の相手に照会を「届かない」にする故障の値がないため（PR #601 の本文の「確かめていないこと」）。画面の自動の試験と API の試験では確かめている。古い照会の結果を今の結果と読まないための守りは、照会日時を一緒に出すこと（14.1）だけである。

### HZ-131 別の患者の受付に予診を記録する・別の患者の予診を読む

- 起こりうること：看護師が受付一覧で隣の行の患者を開き、別の人の血圧・体重を記録する。古い画面の患者IDで要求する。
- 害：医師が別の人の値を見て判断する。
- 対策：`preinterview.md` 6.1。要求の `patientId` と受付の患者を照らし、違えば 409 `preinterview-context-mismatch` で何も書かず、拒否の記録と監査を残す。受付ごとの読み・時系列は受付の患者の予診だけを返す。
- 確かめている試験：`Issue531PreinterviewTests` の `PI06_other_patient_id_is_409_writes_nothing_and_leaves_denial_record`（患者が違う）・`PI06_correct_void_and_versions_with_another_encounter_of_the_same_patient_are_409_and_write_nothing`（同じ患者の別の受付）。医療機関の分離は `TenantIsolation/PreinterviewCases.cs`。通し（症例）`CASE-01（場面1〜5・7・9 と9の後）`（PI-14：P1 の予診が、別の端末で開いた P1' の患者の画面と過去の記録に出ない。患者の画面で照らすのは体重の値と聞き取りの文。過去の記録は、出ているのが準備で置いた P1' 自身の検査結果の1件だけで、記録も予診も1件もないことを確かめる）。別の患者の受付に記録した予診が残っている間は、受付の取消が予診を理由に断られること：`Issue531PreinterviewTests` の `PI10_encounter_with_live_preinterview_cannot_be_cancelled_until_preinterview_is_voided_and_status_stays_pre_examined`・`PI10_when_every_physician_record_is_voided_the_all_voided_mark_shows_despite_a_live_preinterview_and_only_the_preinterview_blocks_the_cancel`。
- 起こりうること（訂正・取消の画面。#531、`preinterview.md` 15.11 の PI-H1・PI-H6・PI-H8）：
  - (PI-H1) 別の患者の予診を、取消でなく訂正で正しい値に書き換えて片付ける。別の患者の値が古い版として残り、取り違えだったと分からない。
  - (PI-H6) 前の日の予診が別の患者のものだったと気づいて取消し、その値を正しい患者の本日の受付に入れる（害は HZ-181）。
  - (PI-H8) 過去の記録で、選んだ行と違う予診・違う受付に書く。遅れて届いた別の患者・別の予診の応答が、開いている画面や窓に出る。
- 対策（同。`preinterview.md` 15.3・15.4・15.6・15.7）：
  - (PI-H1) 訂正の窓に、別の患者の予診だったときは［取消にする］を使う案内を出す。
  - (PI-H6) 取消の窓と完了の知らせの文を、受付の日が本日か前の日か（日本時間）で分ける。前の日なら、本日の受付に入れないよう書く。
  - (PI-H8) 窓は、開いた札の患者・受付・予診と、出している版の番号だけを送り、患者と受付の日を窓に出す。遅れて届いた応答は、患者・受付・予診のIDと、窓・画面が残っているかで照らして捨てる。照合の 409 では読むだけにし、送り直しを置かない。
- 確かめている試験（同）：
  - (PI-H1) 予診訂正受入「窓に、版の番号と、別の患者の予診なら［取消にする］を使う案内が出る。…」、通し（予診訂正）「V-PI-1・PI-H1：…」（案内が 1366×660 と 1366×768 で見える）。
  - (PI-H6) 予診対象受入「V-PI-5・15.4・15.6・PI-H6（HZ-131・HZ-181）：…」の組（日付の境目、端末の時間帯、日付をまたいで開いていた画面）、通し（予診訂正）「V-PI-2・PI-H6：…」の2つ・「V-PI-5（前の日の受付の取消だけ。…）・PI-H6・HZ-131：…」（同じ読みの別の患者の予診が変わらないことも見る）。管理栄養士の文は、予診編集実装「管理栄養士の取消：…」。
  - (PI-H8。書く相手) 予診対象受入「V-PI-5・15.7 の1〜3・6（患者の識別）：…」の組・「15.6（取り違えの未遂。REQ-204 の4）：…」の組、予診取消受入「主な防御（design-and-verification.md 3.5）：…」の組（操作の順番の入れ替え。種 531・1243）。
  - (PI-H8。遅れた応答) 予診対象受入「V-PI-13・15.7 の3〜5（HZ-131、PI-H8）：…」の組、予診編集実装「15.7 の3〜5（HZ-131、PI-H8）：…」の組・「409 の後の今の版の読み直しの途中で画面が消えたら…」・「版の読みの応答が%sのもの：…」・「続けて2件を訂正し、先の読み直しが後から届いても…」。
- 起こりうること・対策（新規の予診の記録の、遅れて届いた応答。#1362）：記録の応答を待つ間に別の患者・同じ患者の別の受付の予診を開き、前の画面の知らせや結果が今の画面に当たる。対策：画面P は受付と開いた回ごとに作り直し、消えた後の応答では何もしない。帯に対象の患者ID・氏名を出す。確かめている試験：予診記録受入「P1 の記録の応答を待つ間に、%s（%s）の予診を開いた後で応答（%s）が届く：…」の組（別の患者・同じ患者の別の受付 × 記録できた・422・5xx）・「%sの応答を待つ間に画面が消えたら（ロック・ログアウト）、届いた後に要求を1つも送らない」（記録・送り直し）・「帯の「同一人物の疑い」の相手を直に開くとき：…」。帯の患者ID・氏名が下まで送っても見えること：通し（予診の記録）「#1362 受入条件2・3・REQ-410 の5（…）：…」。送り直しの応答を待つ間に別の患者を開く組の試験はない（画面が消えた場合だけ）。
- 起こりうること（管理栄養士の入口。#531、`preinterview.md` 15.2）：管理栄養士が栄養指導の一覧で P1 の行を開いた後に別の患者を開き、前に選んだ行の受付が画面に残っていて、P1 の受付に別の人の体重を記録する。
- 対策（同）：受付IDは、行を開いた回の印・患者IDと一緒に持ち、どちらかが今と違えば使わない。患者を開き直す・閉じると捨てる。一覧の行から開いたのでなければ［予診］を出さない。画面P は受付と開いた回ごとに作り直す。
- 確かめている試験（同）：予診栄養実装「V-PI-15（HZ-006・HZ-131）：…」のまとまり（依頼の行と予約の行、本日の受付のない行、続けて別の患者の行、患者を探すから開いたとき、前の患者を開く応答が遅れたとき。捨てる処理と照らしは二重で、両方を外すと落ちる）、通し `web/e2e/preinterview-dietitian.e2e.ts`「V-PI-17（HZ-006・HZ-131）：…」（本物のサーバーで、同じ読みの2人のそれぞれの受付に書く）。
  - 同じ患者に本日の受付が2つある場面（サーバーの照合では止まらない）：予診栄養受入「V-PI-15（HZ-131）：同じ患者に本日の受付が2つあるとき…」の組（予約の行と依頼の行を両方の順で開いて記録する、書きかけを捨てて再受付の行を開く、患者を開く応答の順が入れ替わる、午前の受付の並びの応答が再受付を開いた後に届く、看護師を兼ねる職員が受付一覧と行き来する）。開き方の順番の入れ替え「V-PI-15（HZ-006・HZ-131）：開き方の順番を変えても…」（種 531・1270）も、同じ患者の2つの行を含む。通し `web/e2e/preinterview-dietitian-visits.e2e.ts`「V-PI-17（HZ-131。同じ患者の本日の受付が2つ）：…」（本物のサーバーで、依頼の行2つから順に記録し、それぞれの受付にだけ残り、2つの受付は「受付済み」のまま）。同じ患者なら前に選んだ行の受付を使い続ける形に壊すと、予診栄養受入の5件が落ち、予診栄養実装は落ちない（PR #1270 の動作確認）。
- 診察画面の予診の並び（#821 の (3)。略号：記録面受入は `web/src/records/recordPanes.acceptance.test.tsx`、通し（記録面）は `web/e2e/record-panes-layout.e2e.ts`、窓の部品は `web/src/ui/Dialog.test.tsx`）：
  - 起こりうること：予診が2件以上あると、測定値のない予診や取消した予診が上に並び、使う血圧が送らないと見えない。前に測った値を今の値と読む。
  - 対策（`preinterview.md` 15.5）：診察画面だけ、有効で測定値のある予診・有効な予診・取消した予診の順にし、組の中は測った日時の新しい順にする。どの予診にも測った日時を出す。並び方は読み上げの名前にも書く。読み直して札の順が変わっても、フォーカスは同じ札に残す。予診の画面（画面P）の並びは変えない。
  - 確かめている試験：記録面受入「#821 (3) 参照の面の予診（画面の設計4節。HZ-006・HZ-131）」のまとまり（並び、引用がその予診の値だけを送ること、別の患者の応答の予診を出さず、別の患者へ移ると前の予診が残らないこと、画面P の並びが変わらないこと）／`web/src/records/preinterviewOrder.impl.test.tsx`（フォーカス）／通し（記録面）「【回帰】#821 4節・UI-8-5（参照の面。…）：血圧…」（値と単位が折れない）。
  - 残る危険：測った日時を誤って入れた予診は、正しい予診より上に並びうる。
- まだ確かめていないこと：
  - 同じ患者に本日の受付が2つあるとき、管理栄養士がもう一方の受付の行を選び、そちらに記録する（残る危険。PR #1270 の動作確認の推奨 R2）。栄養指導の一覧の行も画面P も、受付の時刻を出さない（管理栄養士は受付を読めない。`preinterview.md` 15.2）。氏名・患者IDは同じで帯2と見出しでは気づけず、患者と受付の組は正しいのでサーバーも止めない。予約の行は予約の時刻、依頼の行は依頼の内容と確定の時刻で見分けるしかない。
  - 管理栄養士の入口のうち、予約の行からは偽のサーバーの画面の試験だけ（通し試験は依頼の行だけ）。看護師を兼ねる職員の受付一覧との行き来も同じ。予約一覧から開くと［予診］が出ないことは、自動の試験がない（PR #1270 の動作確認で手で確かめた）。
  - 管理栄養士が、栄養指導の一覧で隣の行の患者を開く取り違え（残る危険。帯2と画面P の見出しの氏名・患者IDで気づく）。
  - 看護師が受付一覧で隣の行の患者を開く取り違え。通し試験では P1' に本日の受付がなく、一覧に行がない。
  - 逆向き（P1' に予診があるとき、P1 の画面に出ないこと）は、画面からは確かめていない。
  - 遅れて届いた応答のうち、画面P を開いた直後の最初の読み、診察画面・過去の記録の側。PI-H8 の上の試験は、画面P で訂正・取消・版の読みをした後の応答だけを遅らせている（PR #1014 の臨床安全のレビューの推奨1の残り。#821）。画面P を開いた直後の最初の読みを遅らせるのは、予診栄養受入の「午前の受付の並びが、再受付の予診を開いた後に遅れて届いても…」の1件（同じ患者の別の受付。一覧に戻ってから再受付を開く）だけで、別の患者の最初の読みは遅らせていない。この1件は、守りを壊して落ちることを確かめた記録がない。
  - 案内の文を読まずに、訂正で書き換えること・本日の受付に入れることは止められない（残る危険。測った日時に本日の時刻を付ければ、サーバーは通す）。

### HZ-132 単位・桁を取り違えた値が、確かめなしに記録され医師が読む

- 起こりうること：体重を g で、体温を ℉ で読んだつもりで打つ。58.4 を 584 と打つ。
- 害：誤った値で判断・処方量を決める。
- 対策：`preinterview.md` 5.4・6.2。単位は項目に固定し、要求の単位が項目と違えば 400（`measurement-unit-mismatch`）。小数の桁は項目の桁まで。医療機関が範囲を設定した項目では、範囲の外の値は確かめの印がないと 422 で、確かめた値を保存する（DB の CHECK で印と範囲の判定が一致）。範囲・印は読みでは返さず、異常の印は付けない（医療機器プログラムに近づかないため。3.3）。
- 確かめている試験：PI-02・PI-03・PI-04・PI-05。画面の「値を確かめたので保存する」が、422 で示した値にだけ確かめの印を付けること：`web/src/records/preinterviewPanel.test.tsx` の PI-04 の3件（PR #593 のコードのレビュー必須3）。通し（症例）`CASE-01 の場面3で範囲の外の値を入れたとき（PI-04・HZ-132 の、範囲を設定した項目の画面の流れ）`（脈拍に架空の範囲 30〜200 を設定した状態だけ。範囲の外の値は［予診を記録する］では何も記録されず受付は「受付済み」のまま、値を変えると項目の文と［値を確かめたので保存する］が消え、その値も範囲の外なら改めて確かめを求め、確かめると脈拍にだけ印を付けて記録され、保存した後の表示に範囲や「異常」の文が出ない）。
- 起こりうること（訂正の画面。#531、`preinterview.md` 15.11 の PI-H4）：予診の訂正で、範囲の外の値を確かめずに通す。前の版で確かめた印が、替わった値にも付いたままになる。
- 対策（同。`preinterview.md` 15.3・15.6）：範囲の外の値は、触っていない行も含めて、確かめるまで押せない。値を変えたとき・別の画面で先に訂正されて欄の値が替わったときは、その欄の確かめを外す。印は、確かめた項目だけに付ける。422 が返ったら、応答の範囲で確かめ直してもらう。
- 確かめている試験（同）：予診訂正受入「V-PI-9（REQ-106 の3(b)、HZ-132、PI-H4）：…」の3件、「何も記録せず、触った欄は入力を残し、触っていない欄は今の値になる。替わった欄の「この値を確かめた」は外れる。…」（V-PI-12）。
- 起こりうること（測った日時のずれ。PR #724・#1240 の臨床安全のレビュー）：端末の時間帯が日本でないと、欄の「測った日時」が別の時刻として記録され、医師が値の時点を読み違える。
- 対策と確かめている試験（同。REQ-106 の4）：欄の値を、端末の時間帯でなく日本時間として読む。新規は `web/src/records/preinterviewPanel.test.tsx`「REQ-106-4・UW-4-2：端末の時間帯が %s でも、予診の「測った日時」は日本時間として送る」の組、訂正は予診訂正受入「端末の時間帯 %s：時刻を触らなければ秒まで元の測った日時を送り…」（触れば、受付の日のその時刻を送る）。
- 起こりうること（設定の画面。#531、`preinterview.md` 15.11 の PI-H4）：管理者が、範囲を消す・広げる・項目を足し直すことで、桁の打ち間違いの確かめが出なくなることに気づかない。2人の管理者が続けて直し、画面を開いた時の古い範囲で、先に直された範囲を戻す。
- 対策（同。15.8・15.9）：範囲を変える・消す前に、前と後の範囲と、確かめを求めなくなることを欄の下に出す。足した後は、範囲がまだないこと（足し直しなら、前の範囲が引き継がれないことも）を知らせる。欄の値と `revision` は一緒にしか新しくせず、先に変えられていたら、触っていない欄は今の値にして、見比べてから保存させる。読み直しを待つ間と失敗している間は、ほかの行の［変える］を押せない。範囲を変えても、記録した予診は変わらない。
- 確かめている試験（同）：測定設定受入「変える（15.8）：…」の組（知らせの文）・「触った下限は入力が残り…」・「使わない項目と同じ名前は足せる（作り直し）。…」、測定設定実装「REQ-106・#531（HZ-132）：…」の4件（古い欄の値を新しい `revision` で保存しない）、通し（測定設定）「V-MS-2・HZ-132（…）」（1366×660 と 1366×768 で、知らせの全文と［保存する］が一緒に見える）・「V-MS-3・HZ-132：…」（範囲を入れると予診の入力と訂正で確かめが出て、消すと出ない。記録した予診は変わらない）。
- 起こりうること（新規の予診の2度押し。#1362）：範囲の外の値で［予診を記録する］を続けて2回押し、2回目が出たばかりの［値を確かめたので保存する］に当たって、値を見直さずに記録される。
- 対策（同。`preinterview.md` 15.14）：［予診を記録する］は帯の右の端に固定し、確かめのボタンはその左に出す（同じ点に替わって出ない）。答えの後1秒以内の押しと続けて押した2回目は受けない。
- 確かめている試験（同）：予診記録受入「%s：2度押しと数えられる2回目も、600ミリ秒おきの3回も送らず、知らせが残る。間を置いた押しは送る」の範囲の外（422）の組、通し（予診の記録）の2度押しの試験（「#1362・HZ-104・HZ-132（…）：…」。範囲の外で、2回目の後も確かめのボタンが出たままで記録が増えない）と「#1362 受入条件2・UI-6-2（…）：…」（確かめのボタンが出ても［予診を記録する］が動かない）。
- 対策と確かめている試験（範囲を一時的に広げたとき。#84 の実装F）：広げてから戻しても、管理者の安全設定の差の一覧に出る。安全漏れ `SA61_a_measurement_range_that_was_widened_and_put_back_is_still_shown_but_a_change_of_the_order_alone_is_not`・`SA61_a_measurement_item_that_was_stopped_and_used_again_is_still_shown`（HZ-809）。
- まだ確かめていないこと：範囲は既定で設定しないので、設定するまで桁の誤りは止まらない（残る危険）。管理者が知らせを読まずに範囲を消す・広げすぎることは止められない（残る危険。数の妥当さは画面が判断しない。ADR-0007）。血圧の上と下の取り違えは確かめを作っていない（16節の2）。端末の時計そのものがずれているときの「測った日時」は、今より5分を超えて先だけをサーバーが断る（6.2 の5）。

### HZ-133 訂正・取消した予診の値が、時系列・引用の候補に出続ける

- 起こりうること：誤って記録した体重を取り消したのに、医師の時系列や記録への引用の候補に古い値が出る。
- 害：取り消した値で判断する。
- 対策：`preinterview.md` 6.8・6.9。読みは今の版だけ、取消した予診は `includeVoided` のときだけ。引用の読み（`ListQuotableAsync`）は取り消していない予診の今の版だけ。
- 確かめている試験：`PI09_only_author_corrects_with_reason_new_version_keeps_old_and_void_rules`・`PI13_timeline_shows_preinterview_with_profession_author_values_and_hides_voided_by_default`、引用の読みは `HZ133_quotable_measurements_are_only_current_versions_of_live_preinterviews_of_that_patient`（訂正で置き換えた版・取消した予診・別の患者の値が出ないことを値まで見る）。
- 起こりうること（訂正・取消の画面。#531、`preinterview.md` 15.11 の PI-H2・PI-H3）：
  - (PI-H2) 画面に出ている取消した予診の値を、今の値と読む。予診をすべて取消した受付も「予診済み」のままなので、医師が予診は済んでいると読む。別の患者の予診を取消した受付が「予診待ち」に戻らず、その患者の予診が抜ける。
  - (PI-H3) 訂正・取消したことが、診察中の医師に伝わらない。
- 対策（同。`preinterview.md` 15.5・15.6）：
  - (PI-H2) 取消した予診は、画面P・診察画面・過去の記録で値を畳み、開くと「取消した予診です。有効な予診ではありません。」の帯を付ける。過去の記録では既定で出さない。訂正の前の値は版の窓だけに出す。有効な予診がない受付では、画面P と診察画面に注意を出し続ける。取消の完了の知らせで、受付が「予診待ち」に戻らないことと、この患者の予診がまだなら記録することを書く。
  - (PI-H3) 完了の知らせで、医師に自動で知らせないことと、口で伝えることを書く。
- 確かめている試験（同）：
  - 取消した値と注意：予診取消受入「V-PI-6・15.5（HZ-133）：…」の組（画面P・診察画面・過去の記録・管理栄養士）、通し（予診訂正）「V-PI-6（画面P と診察画面。…）・PI-H2・HZ-133：…」。
  - 訂正の前の値：予診訂正受入「訂正すると、新しい値だけが並びに出て…」（画面P・過去の記録）、通し（予診訂正）「V-PI-4・REQ-106：…」（診察画面も）。
  - 完了の知らせ：予診取消受入「PI-H2（HZ-133）：取消すると、値が並びから隠れて…」（医師に伝える文も）・「受付がまだ「受付済み」（身長・体重だけの予診）なら…」、予診編集実装「受付の状態を読めないときは、…」、予診訂正受入「前の日の受付を過去の記録から訂正すると…」。
- 起こりうること（過去の記録の空の表示。PR #1259 の申し送り5）：記録が取消したものだけの患者で、過去の記録に「確定した記録はまだありません」とだけ出て、取消した記録があることに気づかない。対策：「（取消した記録を除く）」と、［取消を表示］での見方を出す。取消した記録があるかどうかは、この読みでは分からないので、あるとは書かない。確かめている試験：`web/src/records/history.test.tsx`「UI-6-10：取消した記録だけの患者で「記録は1つもない」と読ませない。…」。
- 起こりうること（訂正の途中で項目が使われなくなる。PR #1259 の臨床安全 R2）：訂正の窓で値を直している間に、管理者がその項目を「使わない」にする。409 の後の読み直しで行がなくなり、記録していない値を、今の版と同じ・記録したと読む。対策：行がなくなった項目の名前と入れた値を出し、記録できないことを知らせる。確かめている試験：`web/src/records/preinterviewItemTurnedOff.acceptance.test.tsx` の2件（その項目だけを直していたとき・ほかの項目も直していたとき）。
- 診察画面で、取消した血圧が有効な血圧より上に並ぶ（#821 の (3)。追補1節。略号：記録面受入は `web/src/records/recordPanes.acceptance.test.tsx`、通し（記録面）は `web/e2e/record-panes-layout.e2e.ts`、窓の部品は `web/src/ui/Dialog.test.tsx`）：対策：取消した予診は、測った日時が新しくても、有効な予診のすべてより下に並べ、「取消」の札と理由を出す。値は開くまで出さない。確かめている試験：記録面受入「取消した予診（追補1節。HZ-131・HZ-133）：…」・「取消した予診が2件（追補1節）：…」・「【回帰】取消した予診だけの受付（追補1節。HZ-133）：…」。
- まだ確かめていないこと：予診を引用した医師の記録（#535、`record-quotations.md`）は、確定の前に訂正・取消されれば確定が 409 で止まり（6.3、`QT07_*`）、確定の後なら記録を読むすべての場所に印が出る（6.5、`QT08_*`）。引用した書き手に、確定の後の訂正・取消を**知らせる仕組みはない**（同15節の1。本番前の後続チケット。HZ-182）。受付一覧では、有効な予診のない「予診済み」を見分けられない（残る危険。画面P か診察画面を開けば注意で分かる）。診察画面は予診を自動で読み直さないので、開いたままの画面には、読み直すまで訂正・取消の前の値が残る。医師への口での伝え忘れは止められない（残る危険）。

### HZ-134 受付の状態に「予診済み」を足して、状態で分ける処理が漏れる

- 起こりうること：「受付済みなら診察前」と書いた比べや変換が、予診済みを診察中・終了として扱う。予診済みの受付を取り消せない、診察を始められない、FHIR に変換できない。
- 害：受付一覧・会計連携・診察画面で受付が誤った状態に見え、診察や会計が抜ける。
- 対策：`preinterview.md` 6.6、`visit-flow.md` 5.1・6.1。状態の符号は Reception の1か所（`EncounterStatusCodeNames`）から読み、画面は `isBeforeExamination` などの比べにまとめた。予診済みは `accepted` と `in_examination` の間の順に置いた。取り込みの遷移の一覧にも足した。
- 確かめている試験：
  - 診察の開始と記録の確定：`Issue531PreinterviewTests.PI08_start_examination_and_finalize_record_proceed_from_pre_examined`（API）。画面は `web/src/records/exam.test.tsx` の「PI-19（#531）」（予診済みの受付に［診察を始める］が出て、押すまで S の欄は読むだけで、押すと診察の開始を送る）。受付・FHIR の既存の試験。
  - 受付の取消と予約：`Issue531PreExaminedAppointmentTests.PI08_cancelling_a_pre_examined_encounter_made_from_an_appointment_returns_the_appointment_to_booked`（予診が生きている間は 409 で予約は来院のまま。予診を取り消した後は受付を取り消せて、予約が予約済みに戻る）。
  - 会計連携：`Issue531PreExaminedBillingTests` の2件（API）。来院の送信と中途データの送信は、予診済みの受付が拒まれ、何も送られない。レセコンで会計済みでも、会計済みの確かめは 409 `encounter-not-finished` で拒まれ、予診済みのまま。
  - 状態の変換：PI-11。サーバーは `PI11_every_encounter_status_has_a_code_that_round_trips_and_a_fhir_status`、画面は `web/src/records/preinterview.test.ts` の PI-11。
  - 画面の状態の比べ：`web/src/records/preinterview.test.ts` の「PI-19：予診済みは「診察を始める前」の側に入り…」。会計の表示は `web/src/reception/preExaminedDisplay.issue531.test.ts` の6件（受付一覧の会計連携の列・絞り込み・要対応の件数・待ち時間・取消の可否と、画面Bの案内の、関数が返す値）。
  - 取り込みの遷移：`Issue531PreinterviewExportTests` の往復（予診済みを通る3つの道）。
- まだ確かめていないこと：
  - 来院の送信と中途データの送信で、受付の状態による拒否が予診済みに効くこと。上の試験の予診済みの受付には確定した記録がなく、状態の比べを崩しても2つの送信は拒まれて試験が落ちない。
  - 会計の結果の照会のときの自動の会計済みが、予診済みの受付を進めないこと。
  - 会計の表示（`billing/format.ts`・`reception/format.ts`）が、受付一覧と画面Bに出た形。試験は関数が返す値だけを見ている。
  - 受付一覧の状態の絞り込み［診察待ち］に、予診済みの行が残ること（PR #1240 の臨床安全のレビューの推奨 R1。試験がない）。

### HZ-135 取り込みで、予診が別の患者・別の日・別の職員に結び付く

- 起こりうること：書き出し・取り込みで予診の表が運ばれない、または受付・患者・職員の対応がずれる。
- 起こりうること（測定の項目の名前。#1244、`preinterview.md` 17.8 の NM-H4）：書き出しの中の測定の項目の名前だけが書き換わり、取り込み先で過去の予診の名前がすべて変わる。
- 害：引っ越した先で予診が消える、別の人の値に見える。名前が変わると、過去の値が別のものの値として読まれる（HZ-188）。
- 対策：`preinterview.md` 14節（PI-17）、`tenant-export.md` 18節。6つの表を書き出しの形の版10で範囲に入れた。取り込みは、予診の受付と患者の組、測った日と診療日、作成者・書き手・取消した職員の実在と時点の職種、記録した職種、取消した職員が書いた職員であること、遷移 `preinterview_recorded` の出どころ（同じ受付の予診の版1と書き手）、取り消した受付に生きている予診がないことを確かめ、反したら何も書かずに拒む。
- 確かめている試験：`TenantExport/Issue531PreinterviewExportTests`（往復と、pi-a〜pi-g ほかの細工の拒否）、`Issue345FormatVersionTests.PI17_a_version_9_export_without_preinterview_files_is_imported_and_one_claiming_version_9_with_them_is_refused`。
- 対策と確かめている試験（測定の項目の名前。`preinterview.md` 17.6、`tenant-export.md` 18.2）：項目の名前を、同じ `revision` の変更の履歴の行のすべてと照らす。履歴があるのに同じ `revision` の行がない項目も拒む。試験は `TenantExport/Issue1244MeasurementItemNameExportTests` の `PI26_*`（往復で名前が元と同じ、#1244 の前にできた5つの形を拒まない、細工12通りを何も書かずに拒む）と、`TenantExport/Issue1244CurrentChangeExportTests` の `PI26_HZ135_*`（細工3通り）。
- 残る危険（同）：履歴もそろえた書き換えと、その項目の履歴の行をすべて消した書き換えは止められない（履歴のない項目は、開発用の種で正しくできるため）。
- まだ確かめていないこと：医療機関の書き出しには、医療機関ごとの表がすべて「書き出す」か「範囲外」に振り分けられていることを確かめる網がない（main に前からある穴。PR #593 の臨床安全のレビュー）。

### HZ-136 処方の訂正を別の患者の画面から書く・医師の見ていない版から訂正・取消する（M3-11）

- 起こりうること：P1 と P1' を2つのタブで開き、P1' の処方の訂正に P1 の量を入れて確定する。別のタブで訂正された後の古い画面から、もう一度訂正・取消する。
- 害：別人の処方として薬が確定し、会計連携と処方箋に伝わる。医師の見ていない中身を取消す。
- 対策（#540）：訂正の作成・保存・確定・取消・破棄の本文の `patientId`・`encounterId`・`versionId` を処方と照らし、違えば 409 で何も書かない（`prescriptions.md` 15.6.0）。古い版からは 409 `version-not-latest`（中身は返さず最新の版の ID だけ）。訂正の下書きの元の版・書き手を複合の外部キーで縛り（15.5）、DB のトリガーは最新でない版の取消・訂正中の取消を拒む（`ZR004`）。
- 確かめている試験（#540）：訂正受入 `C5_starting_a_correction_from_a_version_that_is_not_the_latest_is_409_version_not_latest_and_does_not_return_the_content`・`C7_correcting_with_the_body_of_another_patient_or_encounter_is_409_context_mismatch_and_nothing_is_written_for_any_operation`／取消受入 `X5_cancelling_from_an_old_version_is_409_version_not_latest_and_a_version_1_draft_is_409_prescription_not_finalized`／DB `D5_*`・`D8_*`・`D10_*`／順序 `ORDER_corrections_and_cancellations_never_leave_two_current_versions_never_touch_cancelled_prescriptions_and_never_cross_patients_in_any_order`
- 対策（画面。#1071、`prescriptions-ui.md` の PU-8〜PU-11、14.6、14.10）：要求に、開いている患者・受付と押したカードの版（下書きは版と試みの番号）を入れる。取消の窓は開く前に読み直して患者と中身を出す。窓を開いている間に版が替わったら、取消せずに中身を替え、受付の状態によらず替わった版を確かめるチェックを求める。
- 確かめている試験（#1071 の画面。略し方は HZ-007）：取消「［取消にする］は、押した後に受付の処方の一覧と受付1件を読み直してから窓を開き…」・「第2版以上の処方は…最新の版を送る」・「同じ受付に処方が2件あるとき…」・「PC-V10 (1)(2)(4)：…」・「PC-V10 (3)：…」・「PC-V10（もう一度同じ 409 の場合だけ）：…」・「PC-V10 (5)：…」・「PC-V10（読み直したら取消になっていた場合だけ）：…」・PC-V16・PC-V17（HZ-007）／訂正「［訂正する］は、開いた患者・受付と押したカードの版を送り…」・「保存・確定・破棄の本文に…versionNumber・attemptNumber・revision が入る」・「同じ処方の下書きが別のタブで破棄され、作り直されて番号が替わっていたら…」・「#1077 の R1：…」（PC-V19）／断り「PC-V10（訂正の確定の…）」・「PC-V10（訂正の保存の…）」・「UI-5-2（…）」／通し「PC-V4・HZ-136（受入条件9）：…」・「PC-V1：1366×…」
- 対策と確かめている試験（別の画面で下書きが入れ替わった後。#1071、`prescriptions-ui.md` 14.10）：手元のカードは、処方の ID・版・試みの番号がすべて同じ下書きにだけ結び付ける。違えば、一覧の下書きを新しいカードで出し、古い入力を次の下書きに写さない。実装「第2版が確定し、第3版の訂正の下書きがある：…」・「確定の結果が分からない間に第3版の訂正が始まっていた：…次の保存は第3版を指す」・「［内容を確かめて訂正を確定する］を押したら下書きがなくなっていた：…」（PC-V22。照らしを処方の ID だけに戻すと落ちることを確かめた）
- 対策（下書きに打った値が前の値に戻る。#1071）：量・日数・理由などの入力を、画面の更新が遅れて走ったときにも、打った時点の値で保存する形に直した。前の形では、混んだときに、打った値が黙って前の値に戻ることがあった。
- まだ確かめていないこと：この値の戻りを決まって起こす試験は書けていない（画面の更新が遅れる混み方をしたときにだけ起きる）。確定の前には、変更の表と第2版の全部の行を確かめの窓に出す。
- 確かめている試験（#1071 の API。見ていない下書きへの保存・確定と、処方の並び）：`E1a_*`・`E1b_*`・`E1c_*`・`E1e_*`・`E1f_*`・`ORDER_two_tabs_never_save_or_finalize_a_correction_draft_they_have_not_seen`（PC-V20）・`L1_the_order_of_finalized_prescriptions_stays_the_order_of_their_first_finalization_after_corrections_and_a_cancellation`
- 対策と確かめている試験（過去の記録と写す元の一覧の並び。#1397）：同じ受付の処方2件は、訂正しても、第1版を確定した順のまま並ぶ。`tests/Zero.Api.Tests/Orders/Issue1397VisitDateTests.cs` の `VR2_*`
- まだ確かめていないこと：版と試みの番号を**送らない**保存・確定の本文は、今も最新の下書きを指すものとして受ける（`prescriptions.md` 15.6.2。画面は必ず送る）。

### HZ-137 処方の取消を、正しい患者への処方と思い込む（M3-11）

- 起こりうること：取り違えた P1' の処方を取消しただけで、P1 に処方を出したと思い込む。
- 害：P1 の処方が欠ける。
- 対策（#540）：書き直しの写しを作らない（15.3 の4）。区分 `mixup` の取消の応答に、受付の処方がすべて取消になったか（`encounterPrescriptionsAllCancelled`）を返し、画面で「正しい患者の処方はまだ出ていません」を示す（画面は U-4）。
- 確かめている試験（#540）：取消受入 `X7_cancelling_a_mixup_does_not_create_a_prescription_for_the_right_patient_and_the_wrong_patients_next_visit_does_not_offer_it`・`X8_with_two_prescriptions_cancelling_one_reports_that_not_all_are_cancelled_and_the_other_stays_current`
- 対策（画面。#1071、`prescriptions-ui.md` 14.6 の8、14.7 の2）：取消の区分に既定を置かず、区分・理由・チェックがそろうまで送れない。取り違えを選ぶと、窓の中と取消の後に「正しい患者・受付の処方は、まだ出ていません」の注意を出す。
- 確かめている試験（#1071 の画面。略し方は HZ-007）：取消「PC-V3（HZ-142・HZ-137・HZ-158）：…」・「PC-V5：取り違え=…」・「取り違えの注意は、同じ受付を開いている間は残り、開き直したら出ない…」・「PC-V10（取消の prescription-already-cancelled だけ。…）」
- まだ確かめていないこと：P1 の受付が既に「診察終了」なら新しい処方を作れない（`prescriptions.md` 15.14 の2）。
- 残るもの（#1071、14.16）：取り違えの注意は、受付を開き直すと消える。正しい患者の側の画面には何も出ない。
- 書き手の医師が不在のとき（臨床安全レビューの推奨2。#567）：取消は書き手しかできないので、取り違えて確定した P1' の処方が、書き手が戻るまで写す元の候補と会計連携に出続ける（15.14 の1）。代わりに取消す道は作っていない。

### HZ-138 処方をすべて取消した受付で、レセコンにやめた薬が残る・受付を取り消せない（M3-11。#488）

- 起こりうること：送った後に処方をすべて取消すと、中途データの削除が 409 `no-prescriptions-to-resend` で止まり、受付の取消が `MedicalDataLive` で止まる。
- 害：レセコンにやめた薬が残り、会計に載る。取り違えた受付を閉じられない（HZ-108・HZ-123 が閉じない）。
- 対策（#540）：削除する世代の送った明細が処方だけで、その版がすべて Orders の「取消した処方の版」なら削除を許し、削除の後は送り直しを求めない（`prescriptions.md` 15.8 の3〜5。`EncounterLedger.NothingToResend`）。処方の版が見えない取り込み先では今の 409 の守りが残る（HZ-306）。
- 対策（#470。`diseases.md` 15.7 の3、ADR-0048 の決定4）：「送り直すものなし」の判定を病名の明細を含む世代に広げた。受付に今の処方と今の病名（`ListAsync`。取消を除く）がなく、削除する世代の送った明細（処方と病名）が1件以上あり、送った処方の明細の版がすべて取消した処方の版で、送った病名の明細の版がすべて取消した病名の版（`EncounterDiseaseCancellations.CancelledVersions`）なら削除を許す（REQ-406 の14）。#540 の「削除する世代の送った明細が処方だけ」の条件は、この判定に置き換わった（病名の明細を含む世代も、送った病名がすべて取消なら削除できる）。409 の守りが残るのは、送った明細の版が Orders に見えない取り込み先（処方は版6以下、病名は版8以下の書き出しの取り込み先）と、取消していない処方・病名が残る受付だけ。病名の側の危険は HZ-156。
- 確かめている試験（#540）：会計連携 `B3_every_prescription_cancelled_after_sending_still_lets_the_medical_data_be_deleted_and_nothing_is_left_to_resend`（処方だけを送った世代。病名の明細を含む世代は下の #470 の DZ42 が確かめる）・`B4_a_prescription_that_was_never_cancelled_keeps_the_old_behaviour_deletion_with_a_live_prescription_needs_a_resend`／取消受入 `X9_an_examination_finished_encounter_with_every_record_and_prescription_cancelled_can_be_cancelled_but_one_live_prescription_still_blocks`
- 確かめている試験（#470、広げた判定。`diseases.md` 15.12 の DZ-42）：`Issue470DiseaseCancelBillingTests` の `DZ42a_REQ406_14_…`（病名だけを送った世代で病名をすべて取消すと削除でき、`resendRequired = false`、送り直しが 409 `medical-data-empty`、受付の取消の口が中途データを生きていると扱わない）・`DZ42b_REQ406_14_when_every_sent_prescription_and_every_sent_disease_are_cancelled_…`（処方と病名を送り、両方すべて取消した世代も同じ）・`DZ42b_REQ406_14_when_every_prescription_is_cancelled_but_a_sent_disease_remains_deletion_still_requires_a_resend`・`DZ42c_REQ406_14_when_only_some_sent_diseases_are_cancelled_deletion_still_requires_a_resend`・`DZ42e_REQ406_15_on_a_settled_encounter_the_api_still_accepts_the_nothing_to_resend_deletion`、`Issue433BillingLinkExportTests` の `DZ42d_REQ406_14_Import_OldFormatWithoutDiseasesKeepsADiseaseOnlyGenerationUndeletableAndStillNeedingAResend`（病名の見えない版8の取り込み先は今のまま 409）。実装の PR #781 で、`NothingToResend` の病名の条件を「今の病名が0なら許す」に変えると DZ42d が落ちることを確かめた（PR #781 の本文の「確かめたこと」）。
- 対策と確かめている試験（#543 の画面。`billing-link-m3-ui.md` 14.8）：送った内容をすべて取消した受付（下見の止まる理由が `medical-data-empty`）の削除の窓には「今は、削除の後に送り直せません」を出さず、正しい削除をためらわせない。中途送信画面 `MD-V16_送った内容をすべて取消した受付（medical-data-empty）では、その注意を出さない（正しい削除をためらわせない）`／中途止まる理由 `14.8_削除の窓の注意は、止まる理由がない・送るものがない受付では出さず…`。
- 対策と確かめている試験（処方の取消の画面。#1071、`prescriptions-ui.md` 14.6・14.7 の4）：会計待ち・会計済みの受付の処方の取消では、窓と取消の後の知らせに、会計連携の注意（医事職員に確かめてもらう）を出す。残る処方があっても出す。取消「PC-V3（HZ-142・HZ-137・HZ-158）：…」・「PC-V5：取り違え=…」（略し方は HZ-007）。
- 残るもの（#1071 の臨床安全のレビューの R1）：会計待ち・会計済みの受付で処方を**訂正**した後は、会計の側に伝える文を出していない。送った受付は受付一覧の「送った後に変わった」で見えるが、レセコンへ手で入れた受付にはこの印が出ず、前の日の受付は今日の一覧に載らない。
- まだ確かめていないこと：処方と病名を両方送った世代で処方をすべて取消し、病名の見えない取り込み先で削除する場面（設計メモのレビューの M6）の試験（DZ42d は病名だけを送った世代）。

### HZ-139 取消した・訂正済みの処方を、今の処方として読む・写す（M3-11）

- 起こりうること：受付の処方の一覧・時系列・前回の処方で、取消した P1' の処方や訂正前の版を今の処方として読み、次の受診で写す。
- 害：やめた薬・誤った量が次の処方に入る。
- 対策（#540）：今の確定版（`CurrentFinalizedVersions`）から取消を外し、写す元は今の版だけ（409 `copy-source-not-current`）。時系列は既定で取消を出さず、出すときは状態 `cancelled` と取消（日時・職員・区分・理由）を付ける。過去の記録の画面（`HistoryScreen`）は、取消した処方を「確定」と出さず、取消の帯を出して薬を畳む。状態と取消の印が食い違う応答は出さずに止める。一覧は取消を `cancelled[]` に分ける。
- 確かめている試験（#540）：取消受入 `X1_*`・`X2_copying_a_cancelled_prescription_is_409_copy_source_not_current_and_nothing_is_written`／訂正受入 `C13_*`・`C15_copying_version_1_after_it_was_corrected_through_the_api_is_409_copy_source_not_current_and_nothing_is_written`／過去の記録の画面（web `history.test.tsx`）「HZ-139：「取消を表示」で返った取消した処方は、「確定」と出さず、取消の帯…を出し、薬は畳む」「HZ-139：状態が cancelled なのに取消の印がない…応答は、出さずに止める」
- 対策（診察画面の前回の処方。#1364、`record-history.md` 6.5）：取消した処方は中身を出さず件数だけを出す。版の一覧では「今の処方」と書かず（患者が今飲んでいる薬と読めるため）、「この処方の最新の版」とする。読んだ後に取消・訂正されていたら、古い版も出さず読み直しを頼む（知らせの置き場と試験 PV-30 は HZ-122）。
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV4_cancelled_draft_and_superseded_…`・`PV28_a_correction_finalized_between_…`・`PV_in_any_order_…`／前回受入 PV-3・PV-4・PV-26 の組
- 対策（画面。#1071、`prescriptions-ui.md` 14.8、PU-13）：取消した処方は見出しだけにして畳み、開いた中身と古い版の中身の上に「今の処方ではありません」を出す。版の一覧は状態を文字で出す。
- 確かめている試験（#1071 の画面。PC-V6。略し方は HZ-007）：訂正「PC-V6：第2版で取消した処方は見出しだけが出て…」・「PC-V6：第3版まである処方の版の一覧は新しい順で…」・「版の一覧を読めないときは、古い版がないと読ませない…」
- 確かめている試験（状態の札。#821。略号は HZ-104 の #821 の行）：処方面受入「新しい処方の下書きは札「下書き」、確定した処方・取消した処方は別の札で、…」・「下書き → 確かめの窓 → 確定：…」・「確定が終わらなかった（%s）：カードは札「下書き」のまま残り、…」の組（応答なし・503・403・409 の3通り）。
- 対策（別の画面で第2版が確定した後の古い下書き。#1071、`prescriptions-ui.md` 14.10）：同じ医師が2つのタブで開き、片方で第2版を確定した後、もう片方に残った下書きのカードが「今の処方は第1版のままです」と出すと、訂正前の量を今の処方と読む。断られたら一覧を読み直し、今の版は手元の番号でなく読み直した一覧から書く。読めなければ書かない。書いた内容は、今の処方の下に「もう保存できない」と読むだけで残し、下書きの件数に数えない。
- 確かめている試験（同上。PC-V22）：実装「第2版が確定し、第3版の訂正の下書きがある：…」・「破棄されて作り直された下書きが第2版として確定している：…」・「二度目の破棄が 200 になる間に第2版が確定していた：…」・「新しい処方の下書き（版1）が別の画面で確定し、訂正が始まっている：…」・「確定の結果が分からない間に第3版の訂正が始まっていた：…」
- 対策と確かめている試験（取消した処方の出る場所。#1397）：取消した処方は写す元に出ない。過去の記録では「取消を表示」のときだけ、その受診のもとに「取消」として出る（受付も取消した場合を含む）。`tests/Zero.Api.Tests/Orders/Issue1397*Tests.cs` の、写す元に出ない `CS3_*`・`VR2_*`／過去の記録 `VD5_*`・`VR4_*`
- まだ確かめていないこと：白黒にした撮影で見分けられるかは、画面の確認に残る。過去の記録の画面の帯は記録の取消の帯の形に合わせた仮のもので、#1071 では変えていない。

### HZ-140 訂正・取消の前に写した処方が、誤った中身のまま残る（M3-11）

- 起こりうること：P1 の版1を次の受診の処方に写した後で、版1の量の誤りに気づいて訂正・取消する（臨床安全レビューの推奨1。#567）。
- 害：写した処方は誤った量のまま確定・送信される。
- 対策：写した処方は `copied_from_version_id` で元の版を指しているので、後から辿れる。
- 対策（画面。#1071）：訂正が閉じるまでの間は、写す元の候補（段P2）と、写した下書きの「元を見る」に「訂正中」「訂正する前の内容です」を出す（14.12。試験は HZ-141）。記録・病名を取消した後は、その受付に残る処方の件数と［処方の面を開く］を出す（14.13）。
- 確かめている試験（#1071。略し方は HZ-007）：周り「PC-V13：残る処方が…」・「PC-V13：件数は、…取消の後に読み直した一覧で数える」・「PC-V13：処方が残っていなければ…読み直せなければ「残っていない」と読ませない」・「PC-V13：区分「取り違え」で病名を取消した後…」・「PC-V13：区分「その他」では出さない。…」／実装「記録の取消の後に残った処方を取消すと、…」・「記録の取消の後に残る処方がなければ、フォーカスは［受付一覧に戻る］に置く」・「病名を区分「取り違え」で取消した後、処方を読み直せなければ…」／通し `web/e2e/prescription-corrections-notices.e2e.ts`「HZ-140・14.13：1366×768 で、…頼む文と［処方の面を開く］の全体が見え、…」／API `L3_a_draft_copied_from_a_prescription_shows_that_its_source_is_being_corrected_until_the_correction_is_closed`
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：SourceMark `DOC16_HZ584_a_change_of_the_plan_it_was_copied_from_is_told_also_through_one_plan_between_until_a_physician_acknowledges_it`。
- 写す操作の応答が失われ、分かるまでの間に写した元が訂正・取消された（#1507。略号は HZ-104 の #1507 の行）：
  - 起こりうること：開いた下書きに、訂正される前の薬と量が入っている。医師が気づかずに確定する。
  - 対策：結果が分からなくなった後や、作れたのに一覧を読めなかった後に下書きを開くとき、写す元の一覧を読み直し、写した元の版がもうなければ「写した元の処方は、写す元の一覧に今はありません（訂正・取消された可能性があります）。薬と量を確かめてください。」を、その下書きのカードの見出しのすぐ下に出す。確定の窓を開いて閉じても、保存しても、別の処方を作っても消さず、その下書きを確定・破棄するまで残す。後から届いたときは、職員がまだ下書きの見出しにいれば、注意が見えるまで面を送る。処方の確定の窓にも、内容の区画の先頭に同じ注意を出す。窓を開いた後に届いたら、区画を先頭まで送って見せる（フォーカスは動かさない。確定は止めない。#821）。
  - 確かめている試験：作成実装「写した元が今の一覧にない注意は、その下書きのカードに残る」の組／通し（作成の見え方）「開いた下書きの写した元が今の一覧にないとき、…」の2件（1366×660・768。下書きがほかに2件あり、新しい下書きが最後に並ぶとき。写す元の一覧の応答は差し替え）。確定の窓（#821。略号は HZ-104 の #821 の行）：処方面受入「処方の確定の窓：写した元が今の一覧にない（%s）ことを、窓の中でも読める」の2件（窓を開く前・開いた後に分かった）・「処方の確定の窓：写した元が今もあるときは、その注意を出さない」／通し（処方面）「#821 V-07・HZ-101・HZ-140：…」の2件（1366×660・1366×768。写す元の一覧の応答は差し替え）。
  - 残る危険：写す元の一覧を読めないときは、注意を、カードにも確定の窓にも出さない（元があるともないとも書かない）。画面を離れて開き直すと、注意は出ない。どちらのときも、確定の窓には「写し（元：…）」とだけ出る。
- まだ確かめていないこと：訂正・取消の確定の応答に「この版から写した処方」を返して医師に見直させること（推奨1）は #540 では作っていない。別のチケットで作る。
- 残るもの（#1071、14.16）：訂正・取消の前にこの処方を写した先に、誤った中身が残ることを、訂正・取消の後に知らせない（写した先を返す口がない）。
- 療養計画書の写し（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：前回の計画から写した目標・指導が、写した元の訂正・取消の後も残る。処方と違い、写した元の変化を、確定の後も写した先のすべての読みに出し、医師が確かめるまで印刷・交付を止める（`documents.md` 6.7・6.8）。確かめている試験（印刷・交付。#550 の C。`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Print `DOC18_DOC19_HZ584_a_change_of_the_plan_copied_from_stops_the_print_until_a_physician_acknowledges_it_and_the_copy_shows_it`。危険事象は HZ-584。

### HZ-141 訂正の下書きのまま、医事職員が送る・処方箋を印刷する、または下書きを置き去りにする（M3-11）

- 起こりうること：医師が量の誤りに気づいて訂正の下書きを作り、確定も破棄もせずに離れる。誤りと分かった元の版が今の確定版のまま、送信・処方箋・次回の写しに使われる。
- 害：誤った量の薬が会計に載り、患者に渡る。
- 対策（#540）：訂正の下書きがある受付の中途データの送信は 409 `open-prescription-correction`（書き手を返す）で止まる（`prescriptions.md` 15.8 の0）。書き手には受付・日をまたいで閉じていない訂正の下書きを返す（`GET /api/prescriptions/open-corrections`）。写す元の候補と受付一覧に `correctionInProgress` の印を出す。
- 確かめている試験（#540）：会計連携 `B5_an_open_correction_draft_stops_sending_medical_data_409_open_prescription_correction_and_nothing_is_written`・`B6_an_open_correction_draft_blocks_the_automatic_send_on_finalize_with_open_prescription_correction_and_nothing_is_sent`／訂正受入 `C12_*`・`C13_*`／受付の印 `HZ141_HZ108_correction_in_progress_and_all_cancelled_marks_appear_only_on_the_row_of_the_corrected_or_cancelled_encounter`（「処方の訂正中」が訂正中の P1' の行にだけ出て、破棄で消える）・`REQ405_2_when_the_slip_state_says_reissue_required_the_list_row_and_the_correction_and_cancel_responses_carry_it_only_for_that_prescription`（処方箋の判定を試験用に真にすると、受付一覧の `prescriptionSlipReissueRequired` と訂正の確定・取消の応答の `printedSlipAffected` が、その処方にだけ真になる。M3-12 の印刷の判定がこの口につながる）／過去の記録の画面「HZ-141：訂正の下書きがある処方には「訂正中」の印が出る」
- 確かめている試験（診察画面の前回の処方・記録。PC-V18 の (1)、PV-22。#1364）：前回受入「受入条件3・PV-21・PV-22・HZ-141・HZ-149：…」（「本日と前回」「前回まで」のそれぞれで、訂正中の処方と記録にだけ「訂正中」「訂正する前の内容です」が出る）／前回API `PV22_*`・`PV28_a_correction_finalized_between_…`（訂正が読みの途中に確定しても、古い版が印なしで出ない）
- 対策（処方箋。#541、`prescription-slips.md` 3.8・7.3 の5）：訂正の下書きがある処方は、処方箋の発行も交付の記録も 409 `correction-in-progress` で止める。発行の応答が届かずに同じ `requestId` で送り直したときも、送り直すまでの間に訂正が始まっていれば同じ 409 にし、訂正前の写しを返さない（7.1 の手順3）。409 には、発行は済んでいると分かるよう、発行の回・日時・職員を付ける。訂正を破棄すれば、送り直しで同じ写しが返る。始末の記録は止めない（渡した後の薬局への連絡を遅らせないため）。
- 確かめている試験（処方箋。#541）：処方箋発行 `PS04_a_prescription_with_an_open_correction_is_not_printed_until_it_is_discarded_or_finalized`・`PS08_PS04_resending_while_a_correction_is_open_returns_no_document_and_the_same_slip_comes_back_after_it_is_discarded`／処方箋交付 `PS34_a_slip_cannot_be_handed_over_while_the_prescription_is_being_corrected`・`PS34_after_the_correction_is_finalized_the_slip_is_outdated_and_only_a_settlement_can_be_recorded`
- 対策と試験（処方箋の画面。#996、`prescription-slips.md` 17.5・17.6）：訂正中の処方の今の紙の行に、［渡したと記録する］を押す前から「この紙を渡さずに医師に確かめてください」を出す。送り直しで訂正中と分かったときは、発行が済んでいるかどうかを分けて知らせ、［印刷する］を出さない。処方箋画面「交付：訂正中の処方の今の紙には、押す前から…」・「PS-V13 (a)(b)（偽の API）：送り直しで訂正中と分かったら…」・「PS-V13（発行が残らなかった 503 の後）：…」。本物のサーバーとつないで確かめた試験：通し（処方箋残り）「PS-V13・HZ-561 (a)(b)・発行が残らなかった…」（#1086。最初の 503 は差し替え、その後の確かめ直しは本物）。
- 対策（画面。#1071、`prescriptions-ui.md` 14.4・14.9・14.11・14.12）：訂正の下書きのカードに、今の処方は元の版のままであることを出す（別の画面で下書きが確定・破棄されていたら出さない。HZ-139）。書き手の閉じていない訂正の下書きを、受付・日をまたぐ一覧と左の列の件数で出し、そこから診察画面を開ける。受付一覧の「処方の訂正中」は注意の件数に数える。訂正の下書きはタブの「下書き」に数えない。段P2 の行と「元を見る」に「訂正中」「訂正する前の内容です」を出す（写すことは止めない）。
- 確かめている試験（#1071。PC-V7・V8・V9 と、V18 の (2)・「元を見る」。略し方は HZ-007）：訂正「［訂正する］は、…今の処方は第1版のままと出る」・「HZ-141（カードの印だけ）：…」・「PC-V7：自分の訂正の下書きは…」・「PC-V7：別の医師の訂正の下書きも…」・「PC-V18 (2)：…」・「PC-V18（「元を見る」）：…」／周り「PC-V8：左の列に件数が出て…」・「PC-V8・HZ-007：…」・「PC-V8：開いたときに下書きがもうなければ…」・「PC-V8：0件でも件数を出す。…」・「PC-V8：時間がたっても自動では読まない…」・「PC-V9（…）：「処方の訂正中」は注意の件数に入り…」／実装「受付一覧を開いた・［一覧を読み直す］を押したときに読み、…」／通し「PC-V8（前の日の1件を破棄する流れだけ）・HZ-141：…」／受付一覧の通し `reception-frame.e2e.ts` の「#819・V-05：…（#1071 PC-V9。3段になる行はない）」（2つの高さ）と、`reception-first-view.e2e.ts` の日「…処方の訂正中・処方はすべて取消の印がある日（#1071 PC-V9）」を流す試験／API `L3_*`・`L4_open_corrections_carry_the_birth_date_and_the_same_kana_mark_of_the_facility_and_no_other_identity`
- 対策と確かめている試験（訂正中の写す元の一覧。#1397）：訂正中でも、写す元の行の位置と受診の日は変わらない。`tests/Zero.Api.Tests/Orders/Issue1397*Tests.cs` の、行の位置 `CS3_*`／受診の日 `RD1_*`（訂正を途中で置く操作を混ぜる）
- まだ確かめていないこと：写すことは止めないので、印の見落としで写されることはありうる。段P2 で選んで開いた全部の行（PC-V18 の (3)）は、その表示が今の画面にまだないので、印を作っておらず、確かめていない（14.18 の6。#1165）。参照の面の「前回の処方」（同 (1)）は #1364 で作り、確かめた（上の行）。
- 書き手の医師が不在のとき（臨床安全レビューの推奨A。#567）：訂正の下書きの確定も破棄も書き手しかできないので、その受付の中途データの送信と、その処方の処方箋の印刷・交付の記録（#541）は書き手が戻るまで止まり、医事職員が頼んでも閉じない。会計が遅れ、患者に処方箋を渡せない。代わりに破棄する道は作っていない（HZ-124 と同じ残り）。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：訂正の下書きがある文書は、渡すための印刷・その送り直し・交付を 409 `correction-in-progress` で止める（`documents.md` 3.4・6.8・6.9）。医師の誰でも破棄でき、破棄すれば元の版を刷れる。置き去りの下書きは、患者の文書の一覧に「訂正中」と出し、件数に数える（`documents.md` 6.10・7.1。HZ-599）。確かめている試験（印刷・交付。#550 の C。`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Print `DOC18_DOC20_DOC36_a_version_that_must_not_be_handed_over_stops_the_list_the_print_and_the_handover_with_the_same_code`（「訂正中」の場合）・`DOC18_DOC23_sending_the_same_print_again_does_not_give_the_paper_once_the_version_must_not_be_handed_over`（同）／Handover `DOC20_HZ591_a_paper_printed_before_a_correction_cannot_be_recorded_as_handed_over_and_discarding_the_correction_lets_it`／SourceMark `DOC36_HZ599_the_clerk_sees_a_draft_a_finalized_document_and_a_correction_in_progress_of_every_physician`／CountsAndReview `DOC36_HZ599_each_document_is_counted_once_from_the_draft_to_the_handover_and_through_a_correction`。

### HZ-142 誤って取消した処方を戻せず、「診察終了」の受付では出し直せない（M3-11）

- 起こりうること：タブの誤りや取り違えの後始末で、要る処方を取消す。取消は戻らず、受付が `examination_finished`・`awaiting_billing` なら版1の新しい処方も作れない（3.3）。
- 害：要る薬が会計から消え、M3-12 の後は処方箋も刷れない。
- 対策（#540）：取消は理由と区分を要し、本文の患者・受付・版の照合で別のタブの処方を取消さない。取消の確認の画面に患者の識別情報・中身・戻せないことを出す（U-4 への申し送り）。
- 確かめている試験（#540）：取消受入 `X3_*`・`X6_a_cancel_without_a_usable_reason_is_400_and_an_unknown_cause_is_400_and_nothing_is_written`
- 対策と確かめている試験（診察画面の前回の処方。#1364）：前回の受診で処方が取消されていれば、参照の面に「取消した処方 N件」を注意の形で出し、それより前の処方は「前回より前」と書く。前回受入 PV-3 の「記録は確定・処方は取消だけ」などの場面・「PV-20・HZ-142：…」、前回API `PV27_*`・`PV14_PV27_*`（間の受診で取消・下書きだけのものを、20件の外まで数える）
- 対策（画面。#1071、`prescriptions-ui.md` 14.6 の注意とチェック）：取消の窓に、受付の状態に合う出し直しの注意を出し、出し直せない状態では確かめのチェックを求める。決まっていない流れ（新しい受付）は案内しない。
- 確かめている試験（#1071 の画面。略し方は HZ-007）：取消「PC-V3（HZ-142・HZ-137・HZ-158）：…」（受付の状態8つ × 区分2つ）・「PC-V10 (3)：…」／通し「PC-V1：1366×…」
- まだ確かめていないこと：出し直しは、#545（M3-16）の手での戻しで、**今日の受付で、会計連携の側に何も始まっていない（送信・照会・確定と終わりのない確定と同時の送信の仕事がない）「診察終了」の受付**だけ ZERO の中でできる（医師が「診察中」に戻して版1を作り、記録を確定し直す。`reception-list-remaining.md` 15.3）。確定と同時の送信を使う医療機関では、確定から一回り（既定30秒）のうちに戻せなくなる。「会計待ち」・「会計済み」・会計連携の行のある受付・過去の日の受付（`prescriptions.md` 15.14 の2 の (a) の別の日）では、ZERO の外での対応（レセコンでの入力・手書きの処方箋）が続く。この流れは別のチケットで決める（`reception-list-remaining.md` 16節の6）。

### HZ-143 受付で別の患者の保険を選ぶ・確かめる（M3-01）

- 起こりうること：医事職員が、別の患者を開いた画面や古いタブから、受付に別の患者の保険の件・版を選ぶ、または資格確認を記録する。画面の誤りで別の患者の ID を送る（#530、`docs/specs/reception-insurance.md` 6.1・6.2節）。
- 害：別の人の保険で請求・処方箋が出る。他人の保険の確かめが別の患者の記録に残る。
- 対策（設計。#530）：保険は受付の行から読んだ患者と組でしか引かない（本文の `patientId` は使わない）。合わなければ 409 `insurance-not-available` で何も書かず、拒否の記録と監査「拒否」。ない版と別の患者の版は同じ応答。本文の `patientId` が受付の患者と違えば 409 `record-context-mismatch`。選択と資格確認の表は受付へ `(encounter_id, patient_id)` の複合の外部キーで結ぶ。画面は患者の切り替えの共通の仕組み（HZ-006・007）を使う（13節の申し送り4）。
- 確かめている試験（#530）：`Issue530SelectionTests` の `Issue530_HZ_別の患者の保険の版を選ぶと409で選択が増えない`・`Issue530_HZ_ない版と別の患者の版と別の医療機関の版は応答が1バイトも違わない`・`Issue530_HZ_本文の患者が受付と違うと409で何も書かず拒否の記録も残さない`・`Issue530_HZ_辞書にない版は古い版_取り消し_種類違いより先に409_insurance_not_available`、`Issue530EligibilityTests` の `Issue530_HZ_別の患者の保険を確かめると409で行が増えない_ない件と別の医療機関の件と応答が同じ`、`Issue530DatabaseTests` の `Issue530_受付の患者と違う患者の行は複合の外部キーで拒まれる`、`Issue530OrderIndependenceTests`（種 530001・530004）、`Issue530ExportTests` の `Issue530_別の患者の保険の版を指す選択の中身を細工した書き出しは拒まれ何も取り込まれない`。画面（仮）：`web/src/reception/InsuranceDialog.test.tsx` の `M1：見出しの下に患者ID・氏名（カナ）・生年月日（満年齢）・性別と…`・`M1：同じ氏名・同じ受付時刻の別の患者は…`（同じ読みの患者の対話を患者IDと生年月日で見分けられる。PR #657 の画面の確認の必須 M1）。
- まだ確かめていないこと：画面（13節。画面設計担当が足す）での通しの確かめ。

### HZ-144 期間外・期間の記録のない保険を、期間内と見て受け付ける・確認済みにする（M3-01）

- 起こりうること：受付で保険を選ぶとき、または資格確認を「確認済み」と記録するときに、受付の診療日に期間外の保険、期間の記録のない保険を、期間内と見てしまう（#530、`reception-insurance.md` 3.4・6.1・6.2節。`insurance.md` 6.2節の申し送り）。
- 害：資格のない保険で受け付け、窓口の負担が誤る、返戻になる。
- 対策（設計。#530）：期間の判定は Patients の `InsuranceValidity.On` だけを使い、受付の診療日を基準にする。選択の応答の各版と、資格確認の応答の `insuranceValidity` に返す。`unspecified` は「期間の記録なし」として別に出す。止めない（期限切れの保険証で来て新しい保険が分かる流れを妨げない）。
- 確かめている試験（#530）：`Issue530_REQ207_2_受付の診療日で期間外が出る`（開始日の前日・開始日・終了日・終了日の翌日・期間の記録なし）、`Issue530_REQ207_2_期限切れの件を確認済みと記録すると期間外と返る`。
- まだ確かめていないこと：画面の知らせ方（13節の申し送り3）。受付一覧に「選んだ保険が期間外」を出すか（`reception-insurance.md` 12節の3）。

### HZ-145 選んだ後に保険が直された・取り消されたのに、受付の古い選択のまま使われる（M3-01）

- 起こりうること：受付で保険を選んだ後に、#90 で保険を直す・取り消す。受付の選択は選んだときの版を指したまま残る（#530、`reception-insurance.md` 3.6・6.4節）。
- 害：古い番号・取り消した保険で請求、処方箋が出る。
- 対策（設計。#530）：受付1件の応答に各版の `isCurrentVersion`・`insuranceRetracted` を返し、画面が出す。組合せ番号を送るチケットと処方箋（M3-12）で、使う前に今の版か・取り消されていないか・選択があるかを確かめ、黙って古い番号を使わない（`reception-insurance.md` 10節）。HZ-014 の確かめ待ちとあわせる。
- 確かめている試験（#530）：`Issue530_保険を直すと受付の選択が古い版と分かり取り消すと取り消しと分かる`、`Issue530_確かめの途中で件が取り消されたら409_insurance_retractedで受付の行もPatientsの行も監査も残らない`（確かめの途中の取り消し。PR #657 の臨床安全レビューの推奨3で HZ-144 から移した）。画面（仮）：`web/src/reception/InsuranceDialog.test.tsx` の `HZ-145：取り消された公費と古い版の公費は選ぶ欄に入れず…`・`HZ-145：直された公費の今の版を選び直すと…`・`HZ-145：409（取り消された保険が含まれる）の後に読み直しても…`（取り消された・直された公費を外して選び直せ、409 を繰り返さない。PR #657 の必須）、`M2・HZ-145：今の選択は選んだときの版の番号で出し…`（直された件は選んだ版と今の版の番号を並べ、取り消された件も種類と番号を出す。職員が見ていない内容を選んだことにしない。PR #657 の画面の確認の必須 M2）、`M2：同じ保険者番号の主保険2件は…`（同じ保険者番号の別の保険を記号・番号・期間で見分けられる）。
- 確かめている試験（処方箋の画面。#996）：処方箋画面「PS-V17：切り替えの読み直しで刷れなくなっていたら（previewDigest が null）…」（保険が後で直されていれば窓を閉じ、刷らずに理由を出す）・「PS-V19（偽の API。…）HZ-146：前の日の受付の保険の理由から窓を開くと…」（理由の行の［保険と資格確認］から、前の日の受付でも選び直しの窓が開く）。
- まだ確かめていないこと：仮の画面はある（受付一覧の「保険と資格確認」）。画面設計担当の確認（13節）はまだ。印刷する側は、保険を選んでいない・古い版・取り消した・別の患者の保険なら処方箋を刷らない（HZ-564。#541）。送る側の確かめは、組合せ番号を送るチケット。
- まだ確かめていないこと（#882、PR #879 の臨床安全レビューの必須1）：保険の画面（#90）の K-I3（保険の取消）に、「本日の受付があります。この保険を受付で選んでいるときは、取り消した後に受付の［保険と資格確認］で選び直してください」の添え書き（`insurance.md` 13.8）が**まだない**。
  - 作れるようになった（#1302）：添え書きは、選んだ保険を読まずに、受付があれば一律に出す形なので、要るのは「この患者の本日の受付の有無と時刻」だけである。前は、画面Cがそれを読んでおらず、患者で絞って読む口もなかった。#1302 で口（`GET /api/patients/{patientId}/encounters/today`）を足し、画面Cの「本日」の札と受付の段が読むようになった。この口は受付の時刻を返し、保険の選択は返さない。保険の札で使う形（読めなかったときの文を含む）は、添え書きを作るチケットで決める。**#1302 では添え書きを作っていない。**
  - 害と今の守り：添え書きがないと、職員は取り消した後に受付の選び直しへ誘われない。今の守りは、受付の対話を開けば取り消された件が「取消」と分かり、選び直せること（`Issue530_*`、画面（仮）の試験）と、送る・印刷する側で使う前に確かめる予定（上の対策）。取り消した保険のまま請求・処方箋が出る害を防ぐのは後者で、添え書きは気づきを早める補助。
  - いつ作るか：M3-01 の受付の画面のチケット、または添え書きだけのチケット（まだない。PM が起こす。読む口は #1302 でできた）。受入条件の案は `insurance.md` 13.8 の K-I3 の項の下。添え書きを作ったら、その画面の試験の名前を、この HZ-145 の「確かめている試験」に結び付け、この項を閉じる。設計の側で「作らない」を受け入れるかは architect・ux-designer の判断。

### HZ-146 受付の資格確認のまとめが実態と違う（M3-01）

- 起こりうること：受付一覧の資格確認のまとめが、(i)「確認できなかった」を別の保険・別の種類の「確認済み」で隠す（例：まだ記録していない公費の「確認できなかった」の後に主保険を確かめる）、(ii) 選んだ保険を確かめていないのに「確認済み」と出す（公費だけ、選んでいない古い件だけを確かめた）、(iii) 解決した受付を「確認できなかった」に固める（期限切れの保険証の件を「確認できなかった」とした後に、新しい保険を記録して確かめて選んだ）、(iv) 前の日の受付の処方箋を再発行するために保険を選び直すとき、今日確かめた資格をその受付の記録に足し、受診の日に確かめたように読める（#996、PR #1046 の臨床安全の R7）（(i)〜(iii) は #530、`reception-insurance.md` 6.3節。PR #650 のコードレビューの必須 M1、臨床安全レビューの必須1）。
- 害：(i)(ii) 資格のない受診のまま診察・会計が進む。(iii) 印が毎日出て読まれなくなり、本当の「確認できなかった」を見落とす。偽りの「確認済み」を書かせる圧力になり、記録の真正性を損なう。
- 対策（設計。#530）：保険を指さない「確認できなかった」の行に、何についての確認か（`target_kind`。非NULL）を持たせ、同じ種類の、数える件を指す後の行でだけ解く。今の選択があれば、選んだ件と保険を指さない行だけで決め、選んだ件に確かめていないものがあれば `incomplete`。選択がなければ受付一覧の `insuranceSelected = false` で別に分かる。規則は Reception の中の1つの関数に置き、規則の表（6.3節の表の1〜14）をそのまま単体の試験にする。
- 確かめている試験（#530）：`Issue530SummaryRuleUnitTests` の `Issue530_REQ104_2_まとめの規則`（6.3節の表の1〜14 を1件ずつ。単体）、`Issue530EligibilityTests` の `Issue530_REQ104_2_まとめの規則_表の番号ごと`（同じ表を API 越しに）と `Issue530_REQ104_2_確認できなかった受付が一覧で分かり_資格確認のない受付はnone`。
- 画面（受付一覧の器への載せ替え。#819）：受付一覧の行では、`incomplete` を短い言葉「資格確認：一部未確認」で出す（`ui-writing.md` 6.5 の表。UW-6-1〜6-4：「確認済み」「未記録」「確認できなかった」と別の言葉で、済んだように読める言葉にしない）。選んだ行の帯・保険と資格確認の窓では長い言葉のまま（UW-6-1）。「確認済み」は枠なしの控えめな文字（共通部品の印の `muted`）、`incomplete`・`none` は 1px の枠、`not_verified` は注意の形で、形でも見分ける。まとめが読めない行（`eligibility` が null・欠けている・知らない値）には資格確認の印を出さず、「確認済み」として扱わない（PR #844 の臨床安全の実装前の確かめの必須1）。確かめている画面の試験：`web/src/reception/reception.issue819.test.tsx` の「#775-1・VD-5-10：2段目の印は共通部品の印で…」（`incomplete` の短い言葉と長い言葉を出さないこと）・「#775-1・5.4節：「資格確認：確認済み」は…」・「#819 画面の設計の PM の回答1・UI-6-10・HZ-146：資格確認が読めていない行…」。通し試験 `web/e2e/reception-frame.e2e.ts` の「#775-1・VD-3-2・VD-5-10…」（本物のブラウザで「一部未確認」が見え、長い言葉が行にない）。
- 画面（受付一覧の行の印が、横に送る前の位置で見えること。PR #872 の臨床安全の必須 S1）：受付一覧は 1366 の幅で横にはみ出し、はみ出すのは右の列からなので、状態の列の「資格確認：確認できなかった」「要対応：記録はすべて取消」（注意の印）と受付の状態のラベル（取消のラベル。UI-4-3）が、横に送らないと見えない位置に出うる（直す前は、1366×768 で状態の列の左の約130px だけが入り、印のほとんどと会計連携の列が区画の外だった）。対策：状態の列を一覧の右の端に留め（共通部品の表 `Table` の `stickyEnd`）、ラベルを印の左に置き、印を印の単位で折り返して、患者を見分ける左の列（患者ID〜「生年月日・性別」）を覆わない幅に収める。確かめている試験：通し試験 `web/e2e/reception-first-view.e2e.ts` の「PR #872 S1・M1・HZ-146・HZ-501・UI-4-3：…」（印の多い日（氏名・カナの短い患者だけ）と、氏名10字・カナ12〜13字の同じ読みの2人と同一人物の疑いの印のある日の両方で、1366×768・1366×660・1920×1080（100%・スクロールバーなし）の横に送る前の位置で、すべての行の状態のラベルと注意の印・本日の検査ありが一覧の区画の中に見え、患者を見分ける列も隠れない。印のいちばん多い行と取消の行を含む。すべての行の印が区画の中にあり、ほかの列に覆われていないことを、その点の要素で確かめる。右の端まで送った後も同じ）。
- 画面（氏名・カナの長い患者のいる日にも、1366×768 で状態の列を留めること。PR #872 の画面の確認の必須 M1。詳しくは HZ-010）：今の形の状態の列が患者を見分ける列と両方入らないときは、留めるのをやめる前に、状態の列を狭める形（印の幅を15字分にし、資格確認と保険の印も印の単位で折り返す）で留める。行は高くなる（印の多い行で4段）。確かめている試験：上の S1・M1 の試験（氏名10字・カナ12〜13字の日）と、「PR #872 S2・M2・…」の、その日の 1366×768 でスクロールバー 17px の試験（留めることを求める）。
- 画面（右の端に留めた状態の列が、狭い幅で患者を見分ける列を覆わないこと。PR #872 の臨床安全の必須 S2。詳しくは HZ-010）：状態の列を留めるのは、患者を見分ける列（患者ID〜「生年月日・性別」）と、（狭める形の）状態の列が区画の見える幅に両方入るときだけ。入らない幅（縦のスクロールバー・ブラウザの拡大・狭い画面）では、患者を見分ける列を優先して状態の列を留めず、状態の列は横に送って見る。確かめている試験：通し試験 `web/e2e/reception-first-view.e2e.ts` の「PR #872 S2・M2・HZ-010・HZ-146・HZ-501：…」（留めたときはすべての行の印が見え、留めないときも状態の列の右の端まで送った位置で印がすべて見える）。
- 画面（カナの折り返しと留めない幅の文。#965。詳しくは HZ-010）：カナ22字の日にも状態の列が留まり、性別まで覆わないこと、留まらない幅では見出しの行に「状態の列は右にあります（横に送ると見えます）」が出ることを、通し試験 `web/e2e/reception-first-view.e2e.ts` の「#965 V-05 P-1・P-2：…」（全13行・項目ごと）と「#965 V-05 P-3：…」（1366×768 では出ず、1093×614 で縦のスクロールバー 17px のときは出る）で確かめる。縦のスクロールバー1本ぶんの見込みは、`web/src/ui/Table.stickyEnd.test.tsx`（jsdom で幅を差し替える）で確かめる。
- 画面（会計連携の列を移した後も、状態のラベルと印が見えること。#1310。詳しくは HZ-010）：会計連携の列を「生年月日・性別」のすぐ右へ移しても、状態の列は右の端に留めたまま。会計連携の列を覆わないためだけに、留めるのをやめることはしない。確かめている試験：通し試験 `web/e2e/reception-billing-column.e2e.ts` の「【回帰】#1310 受入条件3・HZ-010・HZ-146・HZ-501：…」（11件。1280×720・1242×698・1093×614。直す前に留まっていた3つの組（短い日の 1280×720（スクロールバー 17px のあり・なし）と 1242×698（なし））で今も留まり、状態のラベルと印が、留まれば横に送る前に、留まらなければ送って見える）・「#1310 受入条件2・3・…」（1366 以上の幅で、すべての行の状態のラベルと印が横に送る前に見える）。1366 より狭い画面で印の多い行が一覧の見える高さを超えるときは、縦に送って確かめる（HZ-010）。
- 前の日の受付から開いた保険の窓（(iv)。#996、`prescription-slips.md` 17.6）：前の日の受付では「資格確認を記録する」の段を出さず、患者の保険の画面で記録するよう案内する。受付の日を「（本日の受付ではありません）」と出す。あわせて、「保険はまだ選ばれていません」と「保険なし（この受付では保険を使いません）」を窓の中で見分ける（臨床安全の R8）。確かめている試験：処方箋画面「PS-V19（偽の API。選び直した後の再発行までは通し試験）HZ-146：前の日の受付の保険の理由から窓を開くと…」（段が出ない、受付の日が出る、候補の読みに開く理由を渡す）、`web/src/reception/InsuranceDialog.test.tsx` の「#996：一度も選んでいない受付は「まだ選ばれていません」で…」・「#996：空の組を選んだ受付は「保険なし」と出し、未選択と見分ける」・「#996：主保険を選んでいる間は［保険なしで受け付ける］を押せず、何も送らない」。今日の受付で保険を一度も選んでいない場合だけは、本物のサーバーで通し（処方箋残り）「PS-V19（今日の受付で、保険を一度も選んでいない場合だけ）…」も確かめる（理由の行の［保険と資格確認］で開いた窓に患者番号が出て、［保険なしで受け付ける］を押すと窓が「保険なし」を出し、閉じると理由の行の入口が消えて印刷のボタンが押せる。前の日の受付の窓は、この試験では確かめない）。処方箋の画面から開いた窓で、開いた後に今日の受付が取り消された・日付が変わったとき（候補の読みが 403 `access-reason-required`）は、閲覧の理由の窓を出して読み直す：同じファイルの「#996：理由の窓を出し、選んだ理由で候補の保険を読み直す。権限がないとは言わない」・「#996：理由を選ばずに閉じたら保険を出さず、［読み直す］でもう一度選べる」。
- まだ確かめていないこと（#996）：前の日の受付で保険を選び直した後、理由が消えて再発行できるまでの流れは、繰り返し流れる通し試験がない（通し試験のブラウザは DB に届かず、前の日の受付を作れない）。#1086 で、手元の DB の日時を過去へずらし、本物のサーバーとブラウザで一度だけ確かめた。今日の受付の同じ流れは通し（処方箋残り）「PS-V19（今日の受付だけ）・HZ-564：…」が確かめる。画面が段を出さないだけで、前の日の受付に資格確認を足すことをサーバーは止めていない（17.6 は画面の決まり）。受付一覧の印は、「保険なし」を選んだ受付にも「保険：未選択」が残る（17.6。窓を開けば見分けられる）。
- まだ確かめていないこと：受付一覧の区画の見える幅が、患者を見分ける列（性別まで）と狭める形の状態の列の和より狭いとき（#1310 の版の通し試験の日では、氏名・カナの長い日の 1093×614（125%）で縦のスクロールバー 17px があるときだけ留まらなかった。1024×768 と、留まる・留まらないの境の幅は測っていない。HZ-010）は、状態の列を留めないので、「資格確認：確認できなかった」「要対応：記録はすべて取消」と取消のラベルは、見出しの行の文で右にあることは分かるが、横に送らないと見えず、見出しの行に件数もない（PR #872 の S2。患者を見分ける列を覆わないことを優先した）。Windows の実物のスクロールバー（ヘッドレスは幅 0）と、縦のスクロールバーが出入りする流れは画面では確かめていない。画面設計担当の確認（13節の申し送り1）は #819 の画面の確認で行う。行の短い言葉に、読み上げで長い言葉を渡すこと（UW-6-5。目安）はまだしていない（行の読み上げの名前は、患者・受付時刻・診療科・状態だけ）。保険を指さない行で職員が種類を誤って選んだときは、まとめも誤る（画面で既定値を置かない。13節の申し送り2）。

### HZ-147 別の患者の記録に追記する（M3-19）

- 起こりうること：医師が2つのタブで P1・P1'（同じ読み）を開き、P1 について電話で聞いた内容を、P1' の確定した記録に追記して確定する。または古い画面・別のタブの本文の患者・受付のまま追記を作る・保存する。
- 害：別人の記録の下に、後から分かった情報（アレルギーの聞き取りなど）が結び付き、P1' の診療で使われる・P1 の診療で見落とされる。
- 対策：追記の作成・保存・確定で、本文の患者・受付をパスの記録の患者・受付と照らし、違えば 409 `record-context-mismatch` で何も書かず、作成の拒否を記録に残す（`record-addenda.md` 6.0）。追記の患者は元の記録の患者と同じであることを、患者を含む複合の外部キーで DB が守り、受付が同じことは所有者のトリガー（ZR002）が守る（5.1・5.3）。画面は、追記の入口を元の記録のカードの［追記する］だけにし、要求の患者・受付は開いた受付の値、版はカードの版を送る（AD-1）。下書きのカードの見出しに元の記録・版と、確定の確かめに開いている患者を出す（AD-2）。
- 対策（追記の訂正。#658）：訂正の入口は直す追記の［この追記を訂正する］だけにし（AD-7）、送る版はその追記の最新の版（元の記録の版ではない）、患者・受付は元の記録の行の値にする（AD-8）。下書きは直す追記のすぐ下に出す（AD-9）。版の一覧や過去の記録の読み直しに別の患者の記録が混ざったら、書きかけがあっても中身を出さない（AD-10）。
- 確かめている試験：追記API `HZ101_creating_an_addendum_with_the_other_patients_id_or_encounter_is_409_record_context_mismatch_and_writes_nothing`・`HZ101_saving_and_finalizing_an_addendum_with_another_patient_is_409_and_writes_nothing`・`REQ322_2_an_addendum_is_shown_only_with_its_own_original_not_with_other_records_of_the_same_patient_or_of_the_same_reading_patient`。追記DB `HZ101_a_direct_insert_of_an_addendum_with_a_patient_different_from_the_original_is_refused_by_the_foreign_key`・`HZ101_a_direct_insert_of_an_addendum_with_an_encounter_different_from_the_original_is_refused_by_the_trigger`。追記順 `HZ101_HZ103_HZ108_invariants_hold_for_a_random_order_of_addendum_operations`（種 548・5480・54800）。追記出入 `HZ101_an_export_whose_addendum_names_a_patient_different_from_its_original_is_refused_and_nothing_is_imported`。追記画面「HZ-101：［追記する］は、開いた受付・患者とカードの版で送る…」・「HZ-101：受付の違う記録が2行あるとき、2行目の［追記する］は2行目の記録・受付・版で送り…」（画面H）・「HZ-101：［この追記を取消にする］は、その追記の記録と最新の版、その行の受付で送り…」（画面H）。
- 確かめている試験（#658）：追記訂正画面「HZ-147（画面H）：受付の違う2行で、古い行の1件目を訂正すると…」・「HZ-147（画面X）：第2版の追記を訂正すると…」・「HZ-147：版の一覧の応答が別の患者のものなら、中身を出さない」。追記書きかけ「HZ-147：読み直しの答えに別の患者の記録が混ざったら…」・「種 %d：2行の追記を入り混ぜて書く・保存する・訂正する・確定する・破棄する・取消す」（種 658・6580・65800。どの書き込みも、その記録の本当の受付・患者を名指しする）。通し（追記）「REQ-322・HZ-147・HZ-150：…」（P1' への追記と訂正が、画面X・画面H とも同じ読みの P1 に出ず、確定・訂正・取消の窓に P1' の患者ID が出て、P1 の記録は最後まで変わらない）・「V-07 の物差しで：追記の訂正の窓…」（1366×768 と 1366×660 で、氏名・患者ID・生年月日と年齢が全部見える。画面X から開いた訂正の窓だけ）。
- まだ確かめていないこと：P1' の画面を P1 と読み違えて書くことは止められない（追記を取消して、正しい患者の記録に書き直す）。新しい追記（第1版）の確定の窓と、画面H から開いた訂正の窓は、V-07 の物差しで測っていない（#658）。

### HZ-148 元の記録だけを読み、追記を見落とす（M3-19）

- 起こりうること：医師が過去の記録・受付ごとの記録を開いたとき、元の記録の下の追記（後から分かったアレルギーの聞き取りなど）に気づかずに判断する。
- 害：後から分かった情報を使わずに処方・指示を決める。
- 対策：追記は独立の行にせず、元の記録を開くといつも一緒に出す（受付ごとの一覧・過去の記録の一覧・版の一覧。`record-addenda.md` 7.2〜7.4）。元のカードに「追記あり（N件）」を出し、追記を書いた職員・確定の日時とともに元の本文の下に出す（AD-3）。看護師・管理栄養士も元の記録と一緒に読める。
- 対策（追記の引用。#658）：追記に引用した値も、O の文が空でも、画面X では O の見出しの下に値と出所の印つきで出す。画面H では追記の中に件数と「出所の確かめが要る引用あり」を出し、［引用した値を見る］で値を読める（`record-quotations.md` 14.7）。
- 確かめている試験（#658）：追記訂正画面「画面X：O の文が空でも、確定した追記の引用を…」・「画面H：追記の中に件数と「出所の確かめが要る引用あり」を出し…」。追記見直し「AD-3（推奨）：元の記録の見出しの行にも「追記あり（N件）」を出し…」。通し（追記）「REQ-322・HZ-147・HZ-150：…」（画面X・画面H の両方で、元の記録の下に「追記あり（1件）」と追記の中身・書いた職員が出る）。
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV21_*`（追記が元の記録と一緒に返り、取消した追記は件数だけ）／前回受入「受入条件3・PV-21…」（追記の全文と「追記あり（N件）」が2つのタブに出る）／前回実装「P が空の記録は「（記載なし）」。書き直し・取消した追記の件数も出る」
- 確かめている試験：追記API `REQ322_2_the_encounter_list_shows_the_addendum_under_the_original_and_not_as_its_own_row`・`REQ322_2_the_history_list_shows_addenda_under_the_original_and_hides_voided_ones_unless_asked`・`REQ322_2_the_version_list_of_the_original_names_its_addenda_and_the_version_list_of_the_addendum_names_the_original`・`REQ322_2_REQ701_nurses_and_dietitians_read_addenda_with_the_original_and_clerks_cannot`。追記画面「REQ-322-2：追記は元の記録のカードの中に「追記あり（N件）」と…」。
- まだ確かめていないこと：期間・職種の絞り込みは元の行に当てるので、元が期間の外なら、期間の中に書いた追記も出ない（`record-addenda.md` 7.3 の【推測】）。画面H の追記の表示は、［追記する］・追記の取消の画面の試験で一緒に見ている（追記あり・取消した追記の件数）。
- 記録の版の印刷（#550 の D・E1）：紙に元の記録だけが出て、追記があることに気づかない。対策（`documents.md` 7.4.3）：取消していない確定した追記があれば「追記 N件あり（この紙には入っていません）」と刷る。確かめている試験：RecordPrint `DOC28_HZ148_the_original_says_how_many_finalized_addenda_that_are_not_voided_exist_and_says_nothing_when_there_is_none`。刷る前の窓にも「追記がN件あります。この紙には入りません。」と出す：`web/src/records/recordPrint.acceptance.test.tsx`「確定した、取り消していない追記の数だけを…」「追記が0件なら…」。残る危険：追記の中身は同じ紙に出ないので、受け取った人が追記の紙を求めなければ読まれない。

### HZ-149 訂正の前の版に対して書いた追記を、訂正した版の文に対するものとして読む（M3-19）

- 起こりうること：第1版に対して書いた追記を、元を訂正した後の第2版の文に対するものとして読む。
- 害：追記が前提にしていた記述が訂正で変わっているのに気づかず、追記の意味を取り違える。
- 対策：追記は書き始めたときの元の版（ID と番号）を持ち、版の表への複合の外部キーで縛る。作成のときに最新でない版を送ると 409 `version-not-latest`（`record-addenda.md` 3.4・6.1）。元の今の版より小さい版を指す追記には、見出しに「第M版に対して書いた追記です（今は第K版）」を出す（AD-4）。追記の下書きのカードの見出しと確定の確かめには、追記が実際に指す版を出し、元の今の版と違えば同じ注意を下書きの段にも出す（下書きを作った後に元が訂正された場合。`record-addenda.md` 14節の7）。
- 対策（追記の訂正。#658）：訂正の下書きの見出しと確かめの窓で、追記の版（第2版にする、など）と、追記が指す元の版を言葉で分けて出す（AD-9）。元が後で訂正されていれば、同じ注意を下書きと窓にも出す。
- 確かめている試験（#658）：追記訂正画面「HZ-147（画面H）：…」（見出しの2つの版と、元が訂正された注意）・「窓に、患者・元の版・追記の前と後の版・理由の全文・空にした欄・変えた欄が出て…」。
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV21_*`／前回受入「受入条件3・PV-21・PV-22・HZ-141・HZ-149：…」（第1版への追記にだけ「第1版に対して書いた追記です（今は第2版）」が出る）
- 確かめている試験：追記API `HZ103_an_addendum_on_a_version_that_is_not_the_latest_is_409_version_not_latest_without_content`・`REQ322_3_an_original_with_an_addendum_can_still_be_corrected_and_the_addendum_keeps_pointing_at_version_1`。追記DB `HZ103_a_direct_insert_of_an_addendum_pointing_at_an_unknown_or_foreign_version_or_with_a_broken_shape_is_refused`。追記画面「REQ-322-2：…元を後で訂正したら、追記が指す版を出す」・「HZ-149：下書きの見出しと確定の確かめは、元の今の版ではなく追記が指す版を出し…」。
- まだ確かめていないこと：「指す版が元の最新の版」は DB では守らない（取り込みで第1版への追記が止まるため。5.3 の注）。アプリの作成の手順だけが守る。

### HZ-150 取消した記録の下に有効な追記が残る（M3-19）

- 起こりうること：別の患者に書いた記録を取消したのに、その記録に付けた追記が有効な記録として残る（取消と追記の作成が同時に走った場合を含む）。
- 害：HZ-108 の害（別人の記録）が、追記の形で時系列に残る。
- 対策：生きている追記（下書き・確定）がある元の記録は取消せない（409 `record-has-live-addenda`。追記の書き手が先に取消・破棄する。`record-addenda.md` 3.3 の V1・6.4）。DB でも、取消のトリガーが生きている追記を拒み、追記の INSERT のトリガーが取消した元を拒む。どちらも元の記録の勧告ロックを取るので、同時に走っても1件ずつになる（5.3）。取り込みでは、取消した元に生きた追記が残るファイルを拒む（`records.voided_original_has_live_addendum`）。画面は、有効な追記がある記録の［取消にする］で確かめを開かず、追記の書き手と状態を出す（AD-5）。
- 確かめている試験：追記API `HZ108_an_original_with_a_live_addendum_cannot_be_voided_until_the_addendum_is_voided_or_discarded`・`HZ108_an_addendum_to_a_voided_record_is_409_record_voided`。追記DB `HZ108_a_direct_insert_of_a_voiding_of_an_original_with_a_live_addendum_is_refused_by_the_trigger`・`HZ108_concurrent_addendum_insert_then_voiding_of_the_original_the_voiding_waits_and_is_refused`・`HZ108_concurrent_voiding_of_the_original_then_addendum_insert_the_addendum_waits_and_is_refused`・`HZ108_a_direct_insert_of_an_addendum_to_a_voided_record_or_to_an_addendum_is_refused_by_the_trigger`。追記順（c）。追記出入 `HZ108_addenda_with_their_originals_and_voidings_round_trip_unchanged_in_the_import_order_of_the_design`・`HZ108_an_export_without_the_voiding_row_of_an_addendum_whose_original_is_voided_is_refused_and_nothing_is_imported`。追記画面「HZ-108：有効な追記（確定・他の医師の下書き）がある記録の［取消にする］は…」・「HZ-150：写す元に取消した追記があったときは、件数と「追記は写されません」を出す…」。書き直しの候補の件数は追記API `HZ150_rewrite_sources_carry_the_number_of_voided_addenda_of_each_voided_record`。
- 確かめている試験（#658）：通し（追記）「REQ-322・HZ-147・HZ-150：…」（追記が残る間は、別の医師が書いた元を取消せず、確かめの窓も開かない。追記を取消した後は取消せる）。追記見直し「HZ-108：知らせは押した元の記録のカードの中に「注意」として出て…」。追記移行 `The_addendum_migration_leaves_existing_records_versions_drafts_voidings_and_discards_unchanged`（移行の前からある記録でも、有効な追記があると取消を DB が拒む）。
- まだ確かめていないこと：追記の書き手が不在（非番・退職）だと、元の記録を取消せない（`record-addenda.md` 12節の1。`record-corrections.md` 15節の3 の見直しの条件に足した）。書き直し（RC メモ 6.4）では追記を写さない（12節の2）。暫定の対策として、書き直しの段（段W1）で写す元に取消した追記があった件数と「追記は写されません」を出す（14節の8）が、医師が読まずに写すことは止められない。

### HZ-151 追記に書いた内容が会計に届くと思い込む（M3-19）

- 起こりうること：医師が追記に「この検査も行った」と書き、指示（検査・処方）を足さずに終える。
- 害：行った検査・処方が会計に載らない、または院内の指示の記録から漏れる。
- 対策：追記は会計連携の事実（`IEncounterRecordFacts` の件数・時刻・`ChangeCount`）に数えず、受付の状態も動かさない（`record-addenda.md` 3.6・4.2）。追記の欄と確定の確かめに「会計に関わる内容（行った検査・処方など）は、追記ではなく指示で入れてください」を出す（AD-6）。
- 確かめている試験：追記API `REQ505_1_finalizing_voiding_and_discarding_addenda_do_not_change_the_billing_facts_of_the_encounter_or_its_status`・`REQ322_1_an_addendum_can_be_finalized_on_another_day_and_while_a_prescription_or_order_draft_is_open_and_does_not_move_the_encounter`。追記画面「HZ-101：［追記する］は…」（注意の文）。
- まだ確かめていないこと：注意を読まないことは止められない（対策の限界）。

### HZ-152 誤って取消した病名を戻せず付け直せない、または「診察終了」の後は訂正でも戻せず病名ごと取消す（#470）

- 起こりうること：(a) 付けた医師でない医師が、P1 の後の受診の「診察終了」の受付を開いたまま、同じ読みの P1' の画面と思い込んで（または重複と読み違えて）、P1 の正しい「2型糖尿病」（架空）を取消す。取消は戻らず、P1 に病名を付けられる受付（受付済み・診察中）がないので、次の受付まで付け直せない。(b) 取り違えた P1' の受付で、P1' に前からある正しい病名に誤って転帰「治癒」を付け、受付が「診察終了」になった後に気づく。訂正も版を足すのでできず、戻したい医師が病名ごとの取消に流れると、P1' の正しい病名まで消える。
- 害：(a) その病名が今の病名・重複の知らせ・会計連携の送信から外れ、送り直すと病名の抜けた中途データになる（レセプトの病名漏れ）。看護師・管理栄養士の読み（REQ-407）からも消え、糖尿病のない患者として指導・処置の準備をしうる。(b) 誤った転帰のまま会計に送られ、P1' の病名が治癒に見える。病名ごと取消すと (a) と同じ害が P1' に起きる。
- 対策：REQ-406 の19（取消の前に、患者の識別情報、病名と開始日、付けた受付の日と版の数・前からある病名であること、戻せないこと、付けられる受付がないこと、送った受付があることを示す。値はサーバーが返す）、REQ-406 の3・4・6（理由と区分、医師の見ている版だけ、受付・病名・要求の患者の照合）、13・15（送った後の取消の印と、送り直す前にレセコンの病名を確かめる示し）。
- 確かめている試験：`Issue470DiseaseCancelAcceptanceTests` の DZ45（取消の前の読み：付けられる受付がない・前からある病名・別の患者の病名の照合）、`Issue470DiseaseCancelAddableEncountersTests`（付けられる受付が、付ける操作の受ける状態と同じ）、`Issue470DiseaseCancelBillingTests` の DZ45・DZ38（送った受付）、DZ33（別のタブで転帰を付けた後の古い版からの取消が 409 `disease-version-conflict`）、取消DB `DZ31_REQ406_4_the_trigger_refuses_a_cancellation_pointing_to_a_version_that_is_not_the_latest`（実装の PR #781 で、取消のトリガーの最新の版の確かめを外すとこの試験が落ちることを確かめた）。画面（U-5。#848、PR #934。`diseases-ui.md` 14.3）：取消画面 `DU8_［取消にする］で先に窓を開き…`・`DU8_取消の要求は URL が押した行の病名、本文が開いている受付の patientId・encounterId と、取消の前の読みが返した今の版…`（取消の前の読みと要求の名指し）、`DU9_患者の枠は帯2と同じ値…`・`DU9_取消にする病名は…`・`DU9_転帰済みの病名は…`・`DU9_版が2つ以上なら版の履歴…`・`DU9_窓を開いている間に一覧を読み直して行の中身が変わっても…`（窓の中身）、`DC-V2_(a)`〜`(e)` の7本（前からある病名の注意 (a)〜(c) とチェック、付け直せる受付がない注意とチェック、送った受付の日、前の日の受付で「本日」を出さず札に日付）、`DC-V3_区分は既定を選ばず…`・`DC-V3_UI-5-4_最初のフォーカスは見出しで…`（揃うまで押せない・Enter と二度押しで送らない）、`14.10_DU-10_取消が 409 disease-version-conflict なら…チェックを外し…`、`14.3_UI-7-6_［やめる］・Esc で閉じると…`／取消通し `DC-V2 (d)（後の受付の版がない形…）`（前の日の受付・前からある病名の注意とチェック・「本日」なし）・`DC-V1：1366×660 と 1366×768 で…`（最も長い窓で患者・受付の行・操作が見え続ける）。
- 対策と確かめている試験（#821 の (2)。画面。略号 病名面受入・病名の同名・病名の表は `web/src/diseases/diseasePanelLayout.acceptance.test.tsx`・`web/src/diseases/sameNameRows.impl.test.tsx`・`web/e2e/disease-table-layout.e2e.ts`）：押す行を間違えて、正しい病名を取消さないこと。行の［取消にする］は、窓で実行するボタンと同じ重い操作の形にし、行の右の端に、同じ段の隣のボタンから24px以上離して置く。病名面受入「行の［取消にする］［訂正する］は重い操作の形…」・「種 %i：並びの変わる表のどの行のボタンを押しても…」の組／病名の同名「%s の行の［取消にする］：窓にその行の開始日が出て、その病名だけを取消す」の組（同じ名前の病名が4件並ぶ表）／病名の表「#821(2)：…［取消にする］は同じ段の隣のボタンからも、折れたときの上の段のボタンからも24px以上離れている」の3件。［取消にする］が次の段へ折れたとき（1920×1080 の3列の器）も、上の段の［訂正する］との間を24px空ける（同じ3件が測る）。
- まだ確かめていないこと：戻す・付け直す流れは作らない（REQ-406 の「作らないもの」の1つ目・3つ目）。#545（M3-16）で処方（HZ-142）と一緒に決めた：今日の受付で、会計連携の側に何も始まっていない「診察終了」の受付なら、医師が「診察中」に戻して付け直せる（`reception-list-remaining.md` 15.3、ADR-0055）。それ以外（「会計待ち」・「会計済み」・会計連携の行のある受付・過去の日の受付。確定と同時の送信を使う医療機関では確定から一回りの後のほとんど）は、ZERO の外での対応（医事職員がレセコンで病名を確かめる、医師が次の受付で付け直す・訂正する）が続き、別のチケットで決める（同 16節の6）。起こりやすさは `orders.md` の「外れていたら困る前提」の1・2 の実演で見る。

### HZ-153 病名の取消を、正しい患者への病名の付け直しと思い込む（#470）

- 起こりうること：取り違えた P1' の病名を取消しただけで、P1 に病名を付けたと思い込む。
- 害：P1 の病名が欠け、会計連携の病名漏れ・病名のない患者として診療・指導が進む。
- 対策：REQ-406 の11（区分「取り違え」の取消の後、「正しい患者の病名はまだ付いていない」と示す。正しい患者への付け直しは自動で行わず、取消した病名から別の患者へ写す操作も作らない。処方の HZ-137 と同じ形）。
- 確かめている試験：`Issue470DiseaseCancelAcceptanceTests` の DZ38（取消の応答が区分 `mixup` を返す）。画面（U-5。#848、PR #934。`diseases-ui.md` 14.4）：取消画面 `DC-V4_取り違え：完了の知らせ…と「正しい患者の病名はまだ付いていません」が出て…`・`DC-V4_その他：完了の知らせだけで…出さない`・`14.4_取消の後の注意は、画面の入力でなくサーバーの応答の cause で決める`・`14.4_「正しい患者の病名はまだ付いていません」には閉じる操作がなく、ほかの操作の後も残り、患者を切り替えると消える`／取消通し `DC-V2 (d)…・DC-V4（取り違えだけ…）`（本物のブラウザで、取り違えの取消の後に完了の知らせにフォーカス）。
- まだ確かめていないこと：P1 の受付が既に「診察終了」なら病名を付けられない（REQ-406 の「作らないもの」の2つ目）。#545（M3-16）の手での戻しで付けられるのは、P1 の受付が今日の受付で、会計連携の側に何も始まっていないときだけ（HZ-152 と同じ条件。`reception-list-remaining.md` 15.3）。それ以外は ZERO の外での対応が続く。

### HZ-154 看護師・管理栄養士が、取り違えて付いた（まだ取消していない）病名で、別の人向けの処置・指導の準備をする（#470）

- 起こりうること：医師が P1' に誤って付けた「慢性腎臓病」（架空）がまだ取消されていない間に、管理栄養士が REQ-407 で P1' の今の病名を読み、腎臓病の食事の指導を準備する。
- 害：患者に合わない指導・処置が行われる。
- 対策：取り違えの入口は医師の側の守り（HZ-125 の対策、REQ-406 の6）で減らし、気づいた後は REQ-406 の9 で今の病名から外れる。看護師・管理栄養士が読む病名は医師の読みと同じ今の病名だけ（REQ-407 の1・2）。
- 確かめている試験：`Issue470DiseaseCancelAcceptanceTests` の DZ37・DZ46（取消した病名が看護師・管理栄養士の読みから外れる）。実装の PR #781 で、看護師の読みの応答に取消した病名を足すと DZ37・DZ46（看護師・管理栄養士）・DZ43 の往復が落ちることを確かめた。
- まだ確かめていないこと：取消すまでの間は防げない（医師の読みと同じ種類の残る危険。見る職種と場面が増える）。指導の依頼（REQ-412）の病名と今の病名の食い違いを示すかは決めていない。

### HZ-155 取消・訂正した病名が、開いたままの看護師・管理栄養士の画面に読み直すまで残る（#470）

- 起こりうること：管理栄養士が P1 の病名を開いたまま、医師が取り違えた病名を取消す・転帰を訂正する。画面は読み直すまで前の病名を出し続ける（検査の指示の HZ-508 と同じ形）。
- 害：取消した病名・誤った転帰で指導・処置の準備をする。
- 対策：REQ-407 の8（#470 の設計メモ `diseases.md` 15.11 で決めた）。開く・画面の切り替え・タブが見えるようになったときに読み直し、最後に読めた時刻を示し、3分を超えたか読み直しが失敗したら古い表示と分かる見せ方にして読み直しの操作を出す（ADR-0032 の決定4 の契機と値。周期の読み直しは置かない）。医師の病名の一覧も同じ。
- 確かめている試験（U-5。#848、PR #934。`diseases-ui.md` 14.7）：病名読み画面 `DC-V7（看護師の段D6。破線の枠は画面の確認）_最後に読めた時刻を出し、3分を超えると「古い表示」の印と注意の知らせ（表の中身は残す）。［読み直す］で消え、取消された病名が消える`・`DC-V7（看護師の段D6…）_読み直しに失敗したら…`・`DC-V7（看護師の段D6…）_タブが見えるようになったとき、前に読んでから15秒以上なら読み直し…`、`DU11_P1 の読みを遅らせたまま P2 の予診を開き…`（前の患者の病名を出さない）、`REQ407_6_DC-V6（看護師だけ…）_段D6 に付ける・変える・取消す…を置かず、取消した病名・版・確定した医師を出さない`／取消画面 `DC-V7（医師の面D1。破線の枠は画面の確認）_` の3本（医師の面D1 の同じ3つの形）／取消通し `DC-V6（看護師だけ…）・DC-V7（看護師の段D6…）…`（本物のブラウザで、時計を進めて古い表示になり、読み直すと取消した病名が消える。読み直しの失敗も示す）。
- 確かめている試験（面D1 の「受付の中で画面を切り替えたとき」の契機。#941）：病名タブ戻り `REQ407_8_#941_［病名］のタブを離れて戻ると、15秒たっていなくても一覧の読み直しの要求が出て、その間に取消された病名が今の病名の表から消え、取消の段に移る…`・`REQ407_8_#941（破線の枠は画面の確認）_3分を超えて「古い表示」になった面D1 は、［病名］のタブに戻ると読み直して古い表示の印と注意の知らせが消え…`・`REQ407_8_#941_DU-3：タブを行き来して読み直しが重なったら、最後に頼んだ読みだけを当てる…`・`REQ407_8_#941_DU-3：タブに戻ったときの読み直しが届く前に別の患者の診察画面に移ったら…`。診察画面（`ExamScreen.tsx`）が［病名］のタブに移るたびに面D1 に読み直しを頼み、面D1 は開いたときと同じ読み（最後に頼んだ読みだけを当て、開いた受付・患者と照らす。面は受付・患者ごとに作り直す）を通す。タブに移るときの頼みを外すと4本とも落ち、最後に頼んだ読みだけを当てる照らしを外すと3本目が落ちることを確かめた（#941 の PR）。
- まだ確かめていないこと：破線の枠（古い表示の外枠）は画面の確認（`ux-designer`）だけで確かめ、自動の試験にしていない。管理栄養士の段D6 は、栄養指導の画面（M3-09）がまだないので作っていない。医師の面D1 の［病名］のタブに戻ったときの読み直し（#941）は画面の試験（偽の API）と架空データのアプリでの操作で確かめ、通し試験にはしていない。「送った後に変わった」の印は面D1 に出していない（どの画面にもまだ出ていない。#941 の範囲外）ので、面D1 の読み直しで最新になるのは今の病名と取消した病名の段まで。4本目の試験（別の患者に移ったら前の患者の病名を出さない）は、面を受付・患者ごとに作り直す仕組みの補助で、タブに戻ったときの頼みを外しても読みが届かないので落ちるが、作り直しを外す変異では確かめていない（同じ守りは、面D1 の `diseases.test.tsx` の `DU3_P1 の一覧の応答を遅らせ、P1′ に替えた後に返しても P1′ の面に出ない` が確かめている）。読み直しの契機の間（最長で3分の示しまで）は、取消・訂正した病名が画面に残りうる（周期の読み直しを置かない残り。`diseases.md` 15.14 の4）。前の日の受付の予診を開く理由つきで開いたときに段D6 が読めないことは、PR #934 で開く理由を渡すよう直した（試験は置いていない。予診の画面と同じ値を渡すだけ）。

### HZ-156 送った後に病名を取消した受付で、レセコンに別の患者・やめた病名が残る、または正しい病名が消える（#470）

- 起こりうること：(a) 取り違えた P1' の受付で付けて会計連携で送った病名（架空の「2型糖尿病」）を、医師が取消す。医事職員が「送った後に変わった」の印や `cancelledDiseaseCount` を見落とす、または削除・送り直しをしないまま月末になる。(b)「送り直すものなし」の判定を誤る（例：病名の見えない取り込み先で真になる、取消していない病名が残るのに真になる）。削除でレセコンの正しい病名が消え、送り直しも求められない（HZ-306 の病名の側）。(c) 会計済みの受付で病名を取消し、医事職員が API の許す削除・新しい世代の送り直しへ進み、締めた会計と食い違う。
- 害：(a) レセコンに P1 の病名が P1' の病名として残り、P1' の請求に載る（別の患者の病名での請求）。(b) レセコンの病名が抜け、レセプトの病名漏れになる。(c) 請求の済んだ会計と ZERO・レセコンの病名が食い違い、請求の誤り・二重の訂正になる。
- 対策：REQ-406 の13（送った受付に印。病名の版が複数の受付にまたがるときはそれぞれ）・14（「送り直すものなし」の条件）・15（レセコンの病名を確かめる示し。会計済みの受付では削除・送り直しを促さない）、`diseases.md` 15.7 の1〜5（印の判定は今のまま、`NothingToResend` の4つの条件と取り込み先の守り、`cancelledDiseaseCount`、会計済みの受付では画面で削除・送り直しを主の操作にせず「レセコンで直した」を主にする）、15.2 の同時の理由づけ（取消と送信がどう並んでも印のないまま送られない）。
- 確かめている試験：`Issue470DiseaseCancelBillingTests` の DZ40（印・`cancelledDiseaseCount`・新しい世代に取消した病名が入らない。2つの受付で送った病名を含む）、DZ41（取消と送信の同時・止めた取消の間の送信。#543 から、取消が先に確定すれば送信は 409 `contents-changed` で1つも書かれず、見直して送る形で確かめる）、DZ42 の (a)(b)(c)(e)、`Issue433BillingLinkExportTests` の DZ42d（版8の取り込み先は今のまま）。
- 確かめている試験（画面の示し。#848、PR #934。`diseases-ui.md` 14.8・14.16）：取消連携画面 `DC-V8_会計待ち：cancelledDiseaseCount が1以上なら中途データの枠に注意の文を出し、数（版の数）を出さない…`・`DC-V8_cancelledDiseaseCount が0・null なら、取消した病名の注意を出さない`・`DC-V8_会計済み：注意の文を会計済みの文に替え…`・`DC-V8_会計済み（BL-5 の操作が画面B にある前提）：操作の並びは［レセコンで直した］が主で、［中途データを削除する］は別の組にあり、すぐ左に「すすめません」の文を置く`・`DC-V8_会計待ち（BL-5 の操作が画面B にある前提）：…「すすめません」の文を出さない`（受入テスト。PR #934 で、偽の応答の「送った後に変わった」の印を本物と同じ来院の状態の側に置き直した）／中途直し画面 `14.16_会計済みの受付の削除の窓に、すすめない文を出す`・`14.16_12.12_削除の窓に、患者の枠・対象の受付…・レセコンの受付を出し…`（(a) の別の患者：窓に患者と受付を出す）。本物のサーバーでは、会計待ちの受付で、病名の取消の後に画面B に注意の文と［中途データを削除する］［レセコンで直した］が出て、削除 → 新しい内容で送り直すで `cancelledDiseaseCount` が0・印が消えることを確かめた（PR #934。自動の試験にはしていない）。
- 対策と確かめている試験（#1309。`diseases-ui.md` 14.8）：中途データが拒否・未送信（前回は届かなかった）で、レセコンに比べる病名がないときは、取消した病名の注意を出さない（同じ世代の送り直しは、内容が変わっていればサーバーが 409 `source-changed-since-submission` で止め、新しい世代は今の病名で組むので、取消した病名は送られない）。一部だけ登録・レセコンが削除を受け付けなかったときは出す。中途不明画面 `14.8_病名の取消の注意は、レセコンに中途データがある・ありうるときだけ出す…`（4件）。
- 確かめている試験（#543 の画面。`billing-link-m3-ui.md` 14.7・14.8）：中途送信画面 `MD-V16_…`（3件。請求用コードのない検査で止まる受付の削除の窓には、削除の後に送り直せないことを出し、削除は止めない。`medical-data-empty` の受付・止まる理由のない受付では出さない）／中途直し画面 `14.8_下見を読めていなければ、削除の後に送り直せるか分からないことを窓に書く（黙って削除させない）`。「送った後に変わった」の印の見せ方は MD-V8（HZ-111）。
- まだ確かめていないこと（拒否の後に手で入れた受付。PR #1317 の臨床安全 R5。直していない。本番前に #1022 で扱う）：上の #1309 の対策は、拒否された中途データならレセコンに比べる病名がないとみなす。符号14 の拒否の案内どおりに医事職員がすべてをレセコンに手で入れた受付には、当てはまらない。その後に医師が病名を取消しても、取消した病名の注意は出ず、案内は「対応づけが直ってから送り直してください」に替わるだけで、手で入れた病名を直すよう書いた文はない。取消した病名がレセコンに残り、請求に載りうる（(a) と同じ害）。ZERO は手で入れたことを知らないので、#1022（手で入れたことの記録）ができるまで見分けられない。
- まだ確かめていないこと：会計済みの受付での並び（［レセコンで直した］が主）は画面の試験だけで、本物のサーバーでは確かめていない（模擬のレセコンで会計済みの受付を作る手段がない）。(a) の見落としは印と示しで知らせるだけで、医事職員が読まなければ防げない（対策の限界）。(c) は API で止めておらず画面の勧め方だけで守る。会計確定の後の中途データの削除をレセコンがどう扱うか（病名が消えるか）は確かめていない（`diseases.md` 15.14 の2。M4 の ORCA の部品で確かめてから、API で止めるかを決め直す）。

HZ-157〜166 は、受付の状態の手での戻し・表示名・絞り込み・自動の反映（#545、M3-16）の設計メモ `docs/specs/reception-list-remaining.md` 11節で足した（PR #901。最初の版の仮の H-1〜H-6 と、臨床安全・コードのレビューで見つかったもの）。実装の PR #924 で、「確かめている試験」に試験の名前を書き入れた（API の受入テストは `tests/Zero.Api.Tests/Reception/Issue545*AcceptanceTests.cs`、画面の試験は `web/src/reception/reception.issue545.test.tsx`（受入テスト）・`reception.issue545.impl.test.tsx`（実装の試験）など。名前は確かめた範囲で書く）。

### HZ-157 会計連携の側で何かが始まった後に「診察終了」から戻し、会計と処方が食い違う（#545）

- 起こりうること：医師が会計に送った（来院の登録・中途データ）・会計の照会をした受付を「診察終了」から「診察中」に戻し、処方を足して確定する。または、確定と同時の送信（ADR-0038）の仕事ができてまだ送信の行がない受付（持ち主 `receipt_system` で結び付けを待つ、一回りの前）を戻すと、仕事が「診察終了でない」で `blocked` に終わり、確定し直しても自動では送られない（受付ごとに仕事は1つ）。
- 害：会計の漏れ、患者に渡す薬と会計の食い違い。自動で送られると思っている医事職員が送らない。
- 対策：`reception-list-remaining.md` 4.3 の2・5.2、ADR-0055 の決定3。BillingLink が実装する `IEncounterRevertBlockers` が、送信・照会・確定の行か、終わりのない仕事があれば戻しを止める（409 `revert-blocked-by-billing`）。会計連携の行と仕事を足す操作はすべて受付の行をロックしてからで、戻しもロックの下で確かめる。直しは訂正の道（REQ-505）。
- 確かめている試験：受付API `RL10_a_finished_encounter_with_billing_activity_or_an_unfinished_auto_send_job_cannot_be_reverted_and_the_list_says_why`・`RL10_a_finished_encounter_with_only_a_visit_link_a_finished_job_or_a_same_day_send_elsewhere_can_be_reverted`・`RL10_a_receipt_system_encounter_after_sending_medical_data_is_awaiting_billing_and_cannot_be_reverted`・`RL10_after_a_revert_a_staff_send_is_refused_because_the_encounter_is_not_finished`（戻した後の職員の送信の止め）・`RL12_a_revert_racing_a_staff_send_never_leaves_a_billing_row_on_an_in_examination_encounter`・`RL12_a_revert_racing_the_auto_send_round_never_leaves_an_unfinished_job_on_in_examination_and_never_blocks_the_job_by_the_revert`・`RL13_seed_545_random_orders_of_reception_records_billing_and_revert_keep_the_invariants_after_every_step`・`RL17_reverting_after_a_blocked_job_and_finalizing_again_makes_no_new_job_and_the_list_keeps_the_old_result`・`RL19_the_list_rows_revert_matches_what_the_operation_answers`・`RL21_the_billing_link_implements_the_revert_blockers_and_records_and_orders_implement_open_work`／取り込み `RL20_an_export_that_bypasses_a_revert_guard_or_has_a_bad_status_label_is_refused_as_a_whole_and_writes_nothing`／画面（診察画面の処方・検査の面で、戻せない受付を［状態を戻す］へ案内しない。PR #924 の臨床安全の S1）`prescriptions.test.tsx`・`labOrders.test.tsx` の「#545 14.8・PR #924 の臨床安全の S1」の3件ずつ。
- まだ確かめていないこと：中途データの行で戻しを止める分かれ（5.2）は守りとして残しているが、中途データを送ると受付が「会計待ち」に進むので、今の API ではその分かれを通る場面を作れず、試験で通っていない（RL-10 の置き換え。PR #924 の本文の「確かめていないこと」）。会計連携の止めがある受付の画面（押せない［状態を戻す］と理由の文）は、画面の試験（`reception.issue545.impl.test.tsx` の「会計連携の止めがある受付では押せない形にし、理由を文字で出す」）だけで、動かした確かめはない。仕事が終わった（`blocked`・`withdrawn`）受付は戻せ、確定し直しても自動では送られない（今の決まり。一覧の会計連携の列は終わった仕事の結果を出したまま。手で送る）。

### HZ-158 状態を戻せば取り違えが片付いたと思い、別の患者のつもりで書いたものが受付に残る（#545）

- 起こりうること：医師が架空の患者 P1 のつもりで P1' の受付で診察を始め、P1 の処方の下書きを作る。気づいて「診察中」から戻し（理由「別の患者」）、一覧で「受付済み」に戻ったのを見て片付いたと思う。後で P1' を診るとき、P1' の受付に P1 の薬の下書きが残っている。予診も同じで、看護師が戻して片付けたと思うと、P1 の血圧・血糖が P1' の予診として医師に読まれる（HZ-131）。記録がすべて取消された受付を戻すと、一覧の「記録はすべて取消」の印が消え、後始末の途中と分からない。
- 害：P1' に別の人の薬・病名が出る、別の人の測定値で判断する。
- 対策：`reception-list-remaining.md` 4.4・4.5・13節、ADR-0055 の決定6・7。戻しは何も破棄・取消しないと決め、Reception が定め Records・Orders が実装する `IEncounterOpenWork` で、戻す前（1件の受付の応答）と後（戻しの応答）に、受付に残るものの種類・下書きか確定か・件数を返す。画面は片付けの道（下書きの破棄、記録・処方・病名・予診の取消）を示す。一度「診察終了」に進んだ「診察中」にも一覧の印を出す。
- 確かめている試験：受付API `RL25_open_work_lists_kinds_states_and_counts_on_the_encounter_and_on_the_revert_and_reverting_discards_nothing`・`RL25_a_finished_encounter_shows_its_finalized_record_and_prescription_before_and_after_the_revert`・`RL25_a_finished_encounter_counts_its_finalized_lab_order_disease_and_nutrition_request_with_the_record_before_and_after_the_revert`・`RL25_lab_orders_diseases_and_nutrition_requests_are_counted_by_kind_and_state_on_the_encounter_and_on_the_revert_and_discarded_or_cancelled_ones_are_not`・`RL25_a_preinterview_left_on_a_pre_examined_encounter_is_counted_and_survives_the_revert`・`RL25_an_encounter_with_nothing_left_returns_an_empty_open_work_not_null`・`RL25_the_same_patients_previous_day_and_second_same_day_encounters_are_not_counted_on_this_encounter`・`RL23_a_finished_encounter_whose_records_and_prescriptions_are_all_voided_can_be_reverted_and_keeps_both_marks_while_in_examination`・`RL23_an_in_examination_that_never_finished_does_not_show_prescriptions_all_cancelled_and_ever_finished_is_false`／画面 `reception.issue545.test.tsx` の V-RL-08（2件。窓を開いた直後の残るものの表とお知らせ、読めないときは戻させない）・V-RL-10（3件。窓の対象の固定）・V-RL-11（3件。診察画面の知らせ A・B の全文と置き場）、`reception.issue545.impl.test.tsx` の「SOAP に書いて保存していない間も［状態を戻す］は押せる形のまま…押すと下書きを保存してから窓を開く」（保存してから窓を開き、窓の読みは保存の後）・「PR #924 の画面の確認の M4」（戻して開き直した後、完了の知らせ（残るもの）にフォーカスを置く）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Implementation `DOC15_HZ105_HZ158_the_documents_left_on_an_encounter_are_counted_by_state_and_not_mixed_with_another_encounter`（受付に残る文書を、書きかけ・確定に分けて、その受付の分だけ数える）。
- 対策と確かめている試験（処方の片付け。#1071、`prescriptions-ui.md` 14.3・14.6）：「受付済み」「予診済み」に戻した受付でも、診察を始めずに、確定した処方を取消でき、処方の下書き（版1・訂正）を破棄できる（入力・保存・確定と［訂正する］は診察を始めるまで止まる）。取消の窓の出し直しの注意は受付の状態に合わせる。略し方は HZ-007。取消「PC-V3（HZ-142・HZ-137・HZ-158）：…」／訂正「PC-V3c（カードだけ。HZ-158）：…」・「PC-V3c（訂正の下書きがある場合だけ）：…」／実装「%s の受付では、版1の下書きの入力と確定は止まり、診察を始めずに破棄だけができる」／通し「PC-V3c（「受付済み」・訂正の下書きなしだけ）・HZ-158：…」
- 診察画面の［状態を戻す］は、保存していない入力（SOAP・処方・検査の下書き）を下書きとして保存してから窓を開く（PR #924）。別の患者のつもりで書いた入力が、その受付の下書きとして残る経路が1つ増えたが、保存した下書きは窓の「残るもの」と完了の知らせの「この受付に残っているもの」に数えて出す（上の impl の2件）。
- まだ確かめていないこと：件数を示すだけで、職員が片付けなければ防げない（対策の限界）。片付けは書き手だけができる操作で、書き手が不在なら残る（HZ-124 と同じ）。

### HZ-159 戻した受付が「診察中」のまま取り残され、足した処方が会計に届かない（#545）

- 起こりうること：医師が前の日の受付を「診察終了」から戻して処方を足し、記録を確定し直すのを忘れる。その受付はどの職員の一覧にも出ず（一覧は今日だけ）、会計連携の送信は「診察終了でない」で止まり、日の終わりの見直し（CASE-01-R12）も今日の受付しか見ない。今日の受付でも、処方だけ確定して記録を確定し直さないと「診察中」に残る（「診察終了」へは記録の確定だけで進む）。
- 害：足した処方・病名が会計に届かず、誰も気づかない。
- 対策：`reception-list-remaining.md` 4.2・7.2 の手順5a、ADR-0055 の決定1。戻せるのは今日の受付だけ（409 `revert-not-today`）。今日の受付は一覧に「診察中」と戻しの印（`lastManualRevert`）で出続け、R12 で見つかる。戻した受付の診察画面で、記録を確定し直すまで会計に送れないことを示す（13節）。
- 確かめている試験：受付API `RL22_a_past_days_encounter_cannot_be_reverted_409_revert_not_today_and_its_revert_is_null`・`RL22_a_revert_saved_yesterday_resent_today_with_the_same_request_id_returns_200_and_the_same_result`・`RL11_after_reverting_a_prescription_can_be_made_a_draft_blocks_finalizing_the_record_and_finalizing_both_returns_to_finished_without_touching_the_appointment`・`RL01_after_reverting_from_examination_finished_and_finalizing_again_last_manual_revert_is_null_but_the_count_stays`／画面 `reception.issue545.test.tsx` の V-RL-11 場面1（知らせ A の全文。「記録を確定し直すと「診察終了」になります」）、`reception.issue545.impl.test.tsx` の「PR #924 の M2」の2件（戻した「診察中」で訂正を確定する窓が「診察終了」になると言う）。
- まだ確かめていないこと：過去の日の受付の 409 `revert-not-today` を画面で起こした確かめ（開発用のアプリで過去の日の受付を作れない。API の試験だけ）。過去の日の受付で処方・病名を出し直す流れはない（ZERO の外での対応。設計メモ 16節の6）。

### HZ-160 戻されて処方が足されたことに、医事職員が気づかない（#545）

- 起こりうること：レセコンが受付の持ち主の形（`receipt_system`）で、医事職員がレセコンの側で入力を始めた受付を、医師が「診察終了」から戻して処方を足す（受付の結び付けだけでは戻しを止めない）。確定し直すと最後の遷移が確定になり、戻しの印 `lastManualRevert` が消える。
- 害：レセコンの入力と ZERO の処方が食い違い、会計の漏れになる。
- 対策：`reception-list-remaining.md` 5.2・7.1。一覧の行に、確定し直した後も残る `manualRevertCount` を返し、戻したことのある受付を見分けさせる（見せ方は 14節）。
- 確かめている試験：受付API `RL01_each_revert_in_the_table_moves_the_state_back_and_keeps_reason_staff_db_time_and_request_id_and_the_list_row_shows_it`・`RL01_after_reverting_from_examination_finished_and_finalizing_again_last_manual_revert_is_null_but_the_count_stays`（確定し直した後も `manualRevertCount` が残る）・`RL18_the_history_lists_transitions_in_order_with_reasons_only_for_revert_and_cancel_and_records_an_audit_with_the_patient`（状態の履歴）。
- まだ確かめていないこと：一覧の行の「状態を戻したことあり」の印の画面の試験はない（動作確認で目で見た。PR #924 の動作確認のコメント）。レセコンの側の入力は ZERO から見えず、結び付けだけの受付を止めない判断の残りの危険（対策の限界）。

### HZ-161 戻した後に受付を取り消し、予約が「受診済み」のまま残る（#545）

- 起こりうること：予約から作った受付で医師が記録を確定する（予約は受診済み）→「診察終了」から戻す →（別の患者の記録だったと分かり）記録を取消す → 受付を取り消す。今の予約の戻し（`ReturnAppointmentOnCancelAsync`）は取消の前の状態が「診察終了」「会計待ち」のときだけ「受診済み」を戻すので、予約が「受診済み」のまま残る（`appointments.md` 6.2 の不変条件を破る）。
- 害：来ていない予約が受診済みに見え、取り直し・来院せずの判断を誤る（M5 の受診中断の抽出は受付で判定するので安全な側）。
- 対策：`reception-list-remaining.md` 4.3・5.3、ADR-0055 の決定6。予約が `fulfilled` で最後の出来事がこの受付なら、取消の前の状態が「診察中」でも `encounter_cancelled` で「予約済み」へ戻す。
- 確かめている試験：受付API `RL24_finalize_then_revert_then_void_then_cancel_returns_the_fulfilled_appointment_to_booked_without_an_inconsistency`・`RL24_cancelling_an_unreverted_accepted_or_in_examination_encounter_still_returns_the_arrived_appointment_to_booked`・`RL23_a_reverted_in_examination_with_a_live_record_cannot_be_cancelled`・`RL13_seed_545_random_orders_of_reception_records_billing_and_revert_keep_the_invariants_after_every_step`。
- まだ確かめていないこと：なし（画面の確認で、戻した「診察中」の受付の帯の［受付を取り消す］が押せる形のまま出ることが推奨に挙がった。押すとサーバーが 409 `encounter-has-records` で止める。PR #924 の画面の確認の R2）。

### HZ-162 古い一覧から、別の患者の受付や先に進んだ受付を戻す（#545）

- 起こりうること：自動の反映で行が入れ替わる間に、職員が古い表示を見て別の患者の行を戻す、または他の職員が先に進めた・戻した受付を戻す。
- 害：別の患者の受付の状態が変わり、診察の順番・会計の判断を誤る。
- 対策：`reception-list-remaining.md` 3.6・7.2、ADR-0055 の決定2。本文の `patientId`・`fromStatus`・`expectedSequence` を受付の行のロックの下で照らし、違えば 409（`record-context-mismatch`・`encounter-status-changed`）で何も変えない。一覧の行は受付ID で組み、ダイアログの対象は開いたときの値で固定する。
- 確かめている試験：受付API `RL07_a_patient_id_of_another_patient_in_the_same_clinic_is_409_record_context_mismatch_and_writes_nothing`・`RL08_a_stale_from_status_or_sequence_is_409_encounter_status_changed_with_only_the_current_state_and_no_identity`・`RL03_in_examination_reverts_to_the_state_just_before_starting_and_a_different_to_status_is_409_revert_target_changed`・`RL06_another_clinics_encounter_is_404_with_the_same_body_as_a_missing_id_and_nothing_changes`・`RL09_*`（5件。二重送信）／画面 `reception.issue545.test.tsx` の V-RL-02（窓を開いたまま自動の反映で状態が進んでも、窓の対象は変わらず、送ると 409 の注意）・V-RL-10（3件）・V-RL-01（自動の反映で帯の患者と選んだ行が変わらない）、`reception.issue545.impl.test.tsx` の「PR #924 の M1」の2件（［診察を始める］の後に受付を読み直し、窓が読み直した戻す先・番号で開く）。
- まだ確かめていないこと：2人のセッションを並べた 409 は動作確認で2つのタブで確かめた（PR #924 の動作確認のコメント）が、自動の試験は偽の API の画面の試験だけ。

### HZ-163 確定した記録のある受付が「受付済み」に戻り、まだ診ていないと読まれる（#545）

- 起こりうること：一度「診察終了」に進んだ受付を「受付済み」まで戻す。
- 害：同じ患者を二度診る、記録があるのに取り消そうとする。
- 対策：`reception-list-remaining.md` 4.2・4.3 の4、ADR-0055 の決定1。「診察中」から戻せるのは一度も「診察終了」に進んでいない受付だけ（409 `revert-not-allowed`）。戻す先はサーバーが決め、一つ前の段へだけ戻す。DB の CHECK で戻しの組を縛る。
- 確かめている試験：受付API `RL04_an_in_examination_encounter_that_once_reached_examination_finished_cannot_go_back_further`・`RL03_in_examination_reverts_to_the_state_just_before_starting_and_a_different_to_status_is_409_revert_target_changed`・`RL03_after_revert_and_restart_the_target_is_taken_from_the_latest_examination_started`・`RL02_reverts_outside_the_table_are_400_revert_not_defined_and_write_nothing`・`RL12_a_revert_racing_a_record_finalize_keeps_state_and_transitions_consistent_and_no_finalized_record_on_accepted`／受付DB `RL14_a_manual_revert_row_without_reason_or_request_id_outside_the_table_with_null_from_or_by_the_system_is_refused_by_check`。
- まだ確かめていないこと：なし。

### HZ-164 表示名を変えて、ある状態を別の状態（に近い）名前で呼ぶ（#545）

- 起こりうること：管理者が「受付済み」を「診察中」と呼ぶ、「会計待ち」を「会計済」（会計済みの既定の名前と1字違い）と呼ぶ。
- 害：「会計待ち」と「会計済み」・「診察終了」の取り違え、送る・送らないの誤り、未収の見落とし。設定の誤りは全職員が毎日読む。
- 対策：`reception-list-remaining.md` 6.3 の3・4、ADR-0055 の決定4。有効な名前の重複と、ほかの状態の既定の名前を拒む（400）。近い名前は API では拒まず、設定の画面で7つの名前を並べて確かめさせる（14節で決める）。
- 確かめている試験：受付API `RL15_names_against_the_rules_are_400_and_the_value_does_not_change`・`RL15_only_an_administrator_can_change_the_names`・`RL15_a_stale_expected_revision_is_409_and_keeps_the_first_save`・`RL15_an_unreadable_stored_value_falls_back_to_the_default_names_with_fail_safe`・`RL15_an_override_shows_in_the_list_history_and_labels_endpoint_while_the_status_codes_stay_the_same`・`RL29_every_role_reads_the_same_seven_names_as_the_list_without_audit_or_patient_data`・`RL29_another_clinics_names_never_appear_in_this_clinics_labels_or_list`／画面 `reception.issue545.impl.test.tsx` の「REQ-105-4 #545 14.9」の8件（含まれる名前・組の名前・同じ名前の誤り、確かめの窓の7つの前後、409、共有の名前）。
- まだ確かめていないこと：処方・会計などほかの面は、器を開いた後にほかの職員が変えた名前を、受付一覧を開くかログインし直すまで古いまま出す（PR #924 の「見てほしい点」）。名前の規則は今の名前・既定の名前とだけ比べ、前の版の名前とは比べない。そのため、A を X と呼んだ版の後に B を X と呼ぶ版を作ると、古い名前のままの面と新しい一覧で、同じ X が別の状態を指しうる（PR #924 の臨床安全の S2）。診察画面の知らせ A・B と戻す窓のお知らせの文の中の「診察終了」「診察中」は固定の言葉で、名前を変えた日には見出しの名前と別の言葉になる（PR #924 の画面の確認の R1。設計メモ 14.7・14.8 の直しと合わせて後で直す）。

### HZ-165 自動の反映が止まった・古い応答で上書きされたのに気づかず、古い状態を見て動く（#545）

- 起こりうること：通信の途絶で読み直しが止まる、15秒ごとの読み直しと操作の後の読み直しが重なって古い応答が後から届き、新しい一覧を上書きする（HZ-007 の型）。
- 害：診察・会計の順番の誤り、「戻したのに戻っていない」と読んで二度目の操作や問い合わせを招く。
- 対策：`reception-list-remaining.md` 3.5・7.4・13節、ADR-0055 の決定5。最後に読めた時刻（`serverNow`）を示し、頼んだ順の番号で古い応答を捨てる。操作はサーバーで照らすので、古い表示からの書き込みは 409。
- 確かめている試験：受付API `RL16_each_kind_of_change_changes_the_list_version_and_the_refresh_returns_the_new_list`・`RL16_an_unchanged_list_answers_changed_false_without_patient_data_or_audit`・`RL16_without_a_known_version_the_refresh_returns_the_same_contents_as_the_list_and_records_list_refreshed`・`RL16_the_refresh_does_not_extend_the_idle_limit_and_a_locked_session_is_refused`・`RL16_a_service_date_other_than_today_is_400`・`RL16_roles_without_appointment_manage_view_cannot_refresh`／画面 `reception.issue545.test.tsx` の「HZ-165（新しい応答が先に届き、古い応答が後に届く）」「HZ-165（古い応答が先に届き、新しい応答が後に届く）」・V-RL-01。
- 患者の基本情報の「本日」の札（#1302、`patient-today-encounters.md` 7.1・9.2）：札の受付は自動では読み直さない（操作のない閲覧の記録を積まないため）。受付の段を開くとき・受け付けた後に読み直し、受付を開いた先の画面は今の状態を読む。読めないときは「受付が既にあるかどうかは分かっていません」と出す。いつ読んだ値かは出さない（応答にサーバーの時刻がなく、端末の時計では誤りうるため）。
- 確かめている試験（#1302）：本日受付受入「TE-13（…）：…」の組（読めないときに、受付なしと読める文を出さない）・「TE-14：…」・「TE-19：札で0件と読んだ後に、別の職員が別の診療科で受け付ける。…」（段を開くと、読み直した受付が出る）。
- 残る危険（#1302）：札を開いたまま時間がたつと、状態が進んだこと・別の職員が受け付けたことが札に出ない。古いことを示す文もない。
- まだ確かめていないこと：自動の読み直しが2回続けて失敗したときの表示（V-RL-07）と、ロック中に読み直しを止めることの画面の試験・動かした確かめはない（PR #924 の動作確認のコメント）。

### HZ-166 絞り込みで要対応の行や待っている患者が隠れる（#545）

- 起こりうること：医師が「自分の担当」、医事職員が「診察終了」で絞ったまま、会計連携の失敗・不明・記録の取消の行や待っている患者を見落とす。共用の端末で前の職員の絞り込みが引き継がれ、次の職員が絞られていることに気づかない（HZ-112 の型）。
- 害：対応の漏れ、待っている患者の見落とし。
- 対策：`reception-list-remaining.md` 3.4・13節、ADR-0055 の決定5。絞り込みは画面の中だけで、API は一日分を返し、見出しの件数（会計連携の要対応。#872）は絞り込みと関係なく一日分で数える。利用者が替わったとき・ロックを解いたときの絞り込みの扱いと、絞り込み中であることの見せ方は 14節（画面の設計）で決める。
- 扱い（14.3 で決めた）：絞り込みはタブの中に持ち、読み直し・自動の反映・ロックの解除では保つ。受付一覧を開き直したとき（行き先の列から開く・再読み込み）と、ログアウトとログイン（器を作り直す）では既定に戻る。絞り込み中は絞り込みの行の右の端に「絞り込み中　N件／全 M件」と［絞り込みを外す］を出す。選んだ受付が絞り込みで隠れたら、帯にも操作にもその受付を使わず、帯に「選んだ受付は一覧にありません（絞り込みから外れました）。…」を出して、別の行を自動で選ばない（PR #924 の画面の確認の M8。受付ID は持ったままにし、絞り込みを外すと同じ受付が帯に戻る）。
- 確かめている試験：画面 `reception.issue545.test.tsx` の V-RL-04（［診察終了］で絞ったときの行と「絞り込み中」の件数）、`reception.issue819.test.tsx` の「#545 14.3・14.4（PR #924 の画面の確認の M5・M6・M8）」の3件（隠れたときの帯の文と、別の行を自動で選ばないこと、［絞り込みを外す］の後のフォーカス）と「#819 画面の設計2の②・4節」（会計連携の絞り込みで隠れたときの帯と「絞り込み中」の文）。
- まだ確かめていないこと：開き直し・ログインで既定に戻ること、ロックの解除で保つことの試験はない（部品を作り直すと初めの値に戻る作りで、動かした確かめもしていない）。見出しの件数が絞り込みと関係なく一日分のまま（V-RL-05）の通し試験はない。見出しの件数は会計連携の要対応だけを数え、隠れた患者の行は数えない。

### HZ-167 実施していない検査を請求する（#543）

- 起こりうること：「次回の受診時」「日付」の検査の指示を、指示を出した受付の中途データで送る。または、前の受付の指示が当たる受付（別の用件の受診を含む）で、採っていない検査を送る。当日の指示で、採らずに患者が帰った検査を送る。
- 害：患者が実施していない検査の費用を負担する、請求の誤り（返戻・査定）。
- 対策：その受付で出した「当日」の指示で、確定して取消していない今の版だけを送る（ADR-0058 の決定1、`billing-medical-data.md` 12.6 の手順8）。「次回の受診時」「日付」の指示は、指示の受付でも当たる受付でも送らず、当たる受付の下見に `labsNotSent` として示すだけ。「日付」の指示は DB の CHECK で指示の日より後に限られ、指示の受付には当たらない。当日の指示を送った後に医師が取消せば印 `lab_orders` が出て、削除と新しい世代で直せる（12.7・12.8）。
- 確かめている試験：`LN01_R9_only_same_day_finalized_lab_orders_are_sent_with_the_values_of_the_version_and_next_visit_date_cancelled_and_discarded_ones_are_not`（2件）・`LN01_an_encounter_whose_only_lab_order_is_next_visit_and_has_no_other_item_is_still_409_medical_data_empty_and_nothing_is_written`・`LN01_the_preview_shows_the_same_day_labs_to_be_sent_with_name_claim_code_and_destination_and_not_the_next_visit_one_and_writes_and_asks_nothing`・`LN02_next_visit_and_date_orders_from_an_earlier_encounter_that_fall_on_this_encounter_are_not_sent_and_are_listed_in_labsNotSent`・`LN13_in_any_order_of_…`（「次回の受診時」の指示が明細に入らない）。壊して確かめた（PR #939、12.13.1 の (1)）：`SameDayForBillingAsync` から `timing = 'same_day'` の絞りを外すと、LN-01 の4件が落ちる。
- まだ確かめていないこと：当日の指示で採らずに帰った患者の検査は、医師が取消すまで送られる（印と取消で直す）。取消せるのは指示を書いた医師だけで、採っていないと知る看護師・医事職員は取消せない。医師が不在ならレセコンで直して「直した」を記録するしかなく、ZERO には結果の来ない当日の指示が「指示済み」のまま残り、それを見つける抽出はない（M5-08 は「次回の受診時」だけが対象。12.12。HZ-506 と同じ形）。

### HZ-168 採った検査が会計に届かない（送り漏れ。#543）

- 起こりうること：前の受付で出た「次回の受診時」「日付」の検査を、当たる受付で採ったが、ZERO はその検査を中途データで送らない。医事職員が下見の知らせを見落とし、レセコンに入れない。
- 害：請求漏れ（患者への直接の害は小さいが、検査をしたのに会計にない記録の食い違いが残る）。
- 対策：当たる受付の下見に、送らない検査を `labsNotSent`（指示の日・指示した医師・検査の名前）として示す（12.6、ADR-0058 の決定1）。送信は止めない。採取の記録（REQ-411）を足したら、採った検査を送れるようにする。
- 確かめている試験：`LN02_next_visit_and_date_orders_from_an_earlier_encounter_that_fall_on_this_encounter_are_not_sent_and_are_listed_in_labsNotSent`・`LN02_cancelling_an_encounter_in_between_moves_the_next_visit_order_onto_the_sent_encounter_but_the_sent_items_do_not_change_and_no_mark_appears`
- 対策と確かめている試験（#543 の画面。`billing-link-m3-ui.md` 14.2〜14.4）：画面B と送る窓に、送る内容の表とは別の枠で「ZERO から送らない検査（前の受付の指示）」を出し、採った検査だけをレセコンで入れるよう書く（送信・削除の結果が分かっている間。分からない間は入れないよう書く：HZ-107）。中途送信画面 `MD-V2（文と操作だけ。見える位置は通し試験）_…`（枠・指示の日・医師・検査の名前・案内の文。検査の指示の取消・出し直しを案内しない＝MD-V2c）・`窓に、対象の患者・受付（日付つき）…全部の内容を出し…`（窓にも枠が出る）／中途通し `MD-V1・MD-V2・MD-V5：…`（1366×660 と 1366×768 で、枠の見出しと2件の指示の行が、開いた直後にスクロールせずに見える）。ほかの理由が残っていて「まだレセコンに入れないで」と出ている間は、枠も入れないよう書く（中途送信画面実装 `14.2・14.3：…` の `手で入れるしかない理由と、書きかけの栄養指導（HZ-168・HZ-170）`。PR #1067 の画面の確認 M1）。
- 確かめている試験（#1309。符号14 の拒否の案内）：中途不明画面 `HZ-106・HZ-168_ほかに止まる理由（…）があれば、手で入れる案内を重ねない`（患者番号の対応の変更・処方の訂正の途中の2件。確かめたのは、理由が出て、表をすべてレセコンで入れる案内が出ないことまで）。
- 対策（#822。`billing-link-m3-ui.md` 14.3・14.9）：枠の文を、画面の状態に合わせて3つから選ぶ。
  - 「中途データが受理された後に、レセコンで入れてください」と順番を書くのは、次のすべてに当たるときだけ。来ない受理を待って、採った検査を入れ忘れさせないため。
    1. 中途データが、未送信・届かなかった・削除の後（送り直していない）か、次の送信で原因が変わりうる拒否（認証の失敗、他端末使用中、または、内容を断られたが、送った後に内容が変わっていて、符号が13でない）
    2. 送れない理由がない（片付くのを待つだけの理由でも、あれば出さない）
    3. 会計済みでない
    4. 「すべてレセコンで入れる」案内（符号14 で、内容の変更なし）を出していない
  - 結果が分からない間と「入れないで」と書く間は「まだレセコンに入れないでください」、ほかは順番のない「レセコンで入れてください」にする。
  - 手で入れるしかない理由と、片付くのを待つ理由が重なった受付では、台帳を読み直せない間も「まだレセコンに入れないでください」の注意を残す（後で確定した分の漏れを防ぐ。HZ-170。前は節ごと消えた。#1330 の申し送り）。
- 確かめている試験（#822。枠の文は、偽のサーバーで、節と送る窓の両方を見る）：
  - 出す：会計器受入「送れる状態の%sでは、…」（5件）・「医師コードの拒否（符号14）でも、送った後に内容が変わっていれば…」（2件）・「符号13・14 以外の拒否（符号10）で、…変わっていれば…」（2件）。
  - 出さない：会計器受入「【回帰】会計済みの受付の%sでは、…」（5件）・「【回帰】医師コードの拒否（符号14）で、…変わっていなければ、…」・「【回帰】%sで、送った後に内容が変わっていなければ、…」（符号13・10）・「【回帰】診療科コードの拒否（符号13）では、…変わっていても…」（2件）・「【回帰】未送信でも、止まる理由が「待つ」だけ…」（6件。節だけ）・「【回帰】送れない状態の%sでは…」（10件。節だけ）／中途送信画面実装「HZ-168_中身でない原因の拒否（認証の失敗）でも、手で入れるしかない理由があれば…」・「HZ-168_会計済みの受付では、符号13・14 でない拒否で…」（どちらも節だけ）。
  - 移り変わり：会計器受入「状態の移り変わり：…」の3件（符号14 で内容が変わったと分かった、送っている間から受理、送れたか分からなくなった）。
  - 残す注意：中途不明画面「HZ-168・HZ-170_手で入れる前に片付くのを待つ受付で…」（請求用コードのない検査と、栄養指導の下書きの組。読み直せたら消える）・「片付くのを待つ理由のない受付では、…」。
  - 壊して確かめた（PR #1406 の本文）：会計済みでも順番の文を出すと6件、止まる理由があるのに出すと9件、残す注意を外すと1件が落ちる。
- まだ確かめていないこと：
  - REQ-411 までは、採ったかどうかを ZERO は知らないので、医事職員の目に頼る。受理の後に検査を入れたかも、ZERO には残らない。
  - 順番の文は「受理を見込める」ときに出すだけで、受理を約束しない（#822）。設定や端末の状態が直らず拒否が続く、または誰も送らないと、採った検査は入らないまま残る。気づく手がかりは、受付一覧の「中途データ：未送信」「要対応：拒否」。
  - 中途データの認証の失敗・他端末使用中は、模擬のレセコンが返さないので、偽の応答だけで確かめた（#822）。
  - 残す注意（#822）は、台帳を読めないときだけ出る。台帳は読めて中途データの内容だけ読めないと、読み込みの失敗だけになり、「まだ入れないで」は出ない（コードを読んだ判断）。一度も内容を読めていない受付でも出ない。
  - 量の出ない処方は、医師に確かめてレセコンに手で入れるしかない（HZ-111）。

### HZ-169 ソフトが栄養指導の算定の項目を選ぶ、または記録の中身が医事職員・レセコン・ログに出る（#543）

- 起こりうること：中途データに栄養指導を入れるとき、ソフトが記録の時間・形から算定の項目（点数の区分）を選んで送る。または、記録の4欄（指導の中身）が下見・明細・レセコン・ログに出る。
- 害：管理栄養士・医師の判断なしに算定が決まる（[R-SaMD] の該当側に寄る）。医事職員が見る必要のない指導の中身が見える（REQ-701 の見せる範囲の外）。
- 対策：明細の表と部品の型に、算定の項目・中身の列を持たない（指導の日時・時間・形・依頼の有無・書き手だけ。ADR-0058 の決定3、12.4）。部品は表せない明細を拒む（12.9）。下見は時間・形・書き手・版の番号だけを返し、記録の ID を返さない（12.6）。ログ・監査には検査の名前・請求用コード・栄養指導の時間・形・記録の ID を出さない（12.11）。
- 確かめている試験：`LN04_R9_finalized_live_nutrition_records_are_sent_as_their_current_version_with_only_the_facts_and_voided_ones_and_the_physicians_record_are_not`（明細の表の列、模擬の相手に届いた値、部品の型の名前）・`LN04_the_preview_shows_only_the_facts_of_the_nutrition_records_and_not_their_content_nor_the_physicians_record_and_writes_and_asks_nothing`・`LN10_the_clerk_preview_shows_lab_names_and_the_nutrition_facts_but_no_nutrition_record_content`・`LN10_logs_and_audit_carry_neither_lab_names_claim_codes_nor_nutrition_record_ids`・`LN11_the_adapter_submission_carries_typed_lab_and_nutrition_items_and_the_nutrition_item_has_no_claim_or_content_member`。壊して確かめた（PR #939、12.13.1 の (3)）：記録の主観の欄（Subjective）を読みの口・部品の明細・下見に写すと、LN-04 の2件と LN-10 の3件（`LN10_staff_without_billing_operate_…` の看護師・医師の下見の2件と `LN10_the_clerk_preview_…`）が落ちる。
- 確かめている試験（#543 の画面・#1039。応答に中身が出ないこと）：`LN10_the_clerk_preview_…`（下見の応答の生の本文）・`LN04_the_preview_shows_only_the_facts_…`（下見の応答の全体）のほか、409 の応答は `LN05_an_open_nutrition_record_draft_is_409_open_nutrition_record_drafts_with_count_and_author_only_and_after_finalize_or_discard_it_can_be_sent`（2件。4欄の中身と記録の ID がない）・`E2_a_resend_while_a_draft_is_open_is_409_with_the_reason_writes_and_sends_nothing_and_passes_after_it_is_discarded`（送り直しの 409）。画面は中途送信画面 `14.3_送れるときの表に、4つの組を件数つきで出し…栄養指導は事実だけで、記録を開く操作を置かない`（算定の項目はレセコンで選ぶよう書く）。
- まだ確かめていないこと：記録の4欄に入れた目印の文字が画面に出ないことの通し試験（`billing-link-m3-ui.md` 14.12 の MD-V11）は書いていない。実際のレセコン（ORCA）が栄養指導の明細をどう算定に結び付けるか（模擬の相手だけ。M4）。算定の項目をレセコンで医事職員が選ぶ手順は、運用の手順書にない。

### HZ-170 指導の前に送り、指導の記録が会計に届かない（#543）

- 起こりうること：栄養指導の依頼がある受付で、管理栄養士が記録を確定する前に、医事職員が中途データを送る。または記録を下書きのまま置いて送る。
- 害：栄養指導の請求漏れ。後から確定した記録に気づかず、会計を締める。
- 対策：栄養指導の記録の下書き（版1・訂正の下書き）が残っていれば 409 `open-nutrition-record-drafts`（件数と書き手だけ）で送らない（12.6 の手順4）。記録のない依頼は送信を止めず、下見に `nutritionRequestsAwaitingRecord` の数を示す。送った後に記録を確定すると印 `nutrition` が出る（12.7）。
- 確かめている試験：`LN05_an_open_nutrition_record_draft_is_409_open_nutrition_record_drafts_with_count_and_author_only_and_after_finalize_or_discard_it_can_be_sent`（2件）・`LN04_a_request_without_a_record_is_not_sent_does_not_stop_the_send_and_is_counted_in_nutritionRequestsAwaitingRecord`・`LN06_a_new_finalized_nutrition_record_a_correction_or_a_voiding_after_sending_marks_nutrition_and_not_records`（new_record）
- 対策と確かめている試験（#543 の画面。`billing-link-m3-ui.md` 14.3・14.4・14.7）：記録がまだない依頼の数と「今日の指導なら、記録の確定を待つ」を画面B に出す。止まる理由があるときは「このまま送れます」と書かず、下書きが残る受付ではレセコンで入れる案内も出さない。中途送信画面 `14.3_送れるときの表に…`・`MD-V2（文と操作だけ…）_…`・`MD-V2b_依頼が0件なら…`・`MD-V2b_終わりの文は1つだけ：栄養指導の記録の下書きとの組`・`MD-V3_…`（「確定していない記録 1件」の行）・`MD-V4_窓を開いた後に止まる理由が2つできて 409 になったら…`／中途止まる理由 `依頼がなければ出さず、止まる理由があるときは「このまま送れます」と書かない`／中途通し `MD-V1・MD-V2・MD-V5：…`（依頼の知らせがスクロールせずに見える）／サーバー `MDV7_4_when_a_reason_to_stop_appears_after_looking_the_409_names_that_reason_and_the_preview_has_no_contents_version`（栄養指導の下書き）。送った後の確定は、画面B と受付一覧の「送った後に変わった」の印で知らせる（MD-V8。HZ-111）。
- まだ確かめていないこと：記録を書く前に（下書きもない状態で）送ったときは止めない（12.6。下見の `nutritionRequestsAwaitingRecord` で示すだけで、医事職員の目に頼る）。書き手の管理栄養士が不在で下書きが置き去りになると送れない（HZ-531）。

### HZ-171 古い検査マスタの版を指す指示の請求用コードが欠け、受付の中途データ全体が送れない（#543）

- 起こりうること：請求用コードのない検査マスタの版（2026.12.1 など）を指す当日の検査の指示が1つでもある受付で、中途データを送ろうとする。
- 害：処方・病名・栄養指導を含む中途データ全体が送れず、医事職員がレセコンへ全部を手で入れることになる（入れ漏れ・入れ誤り）。409 の文が「検査」だけを言うので、医事職員が検査だけをレセコンに入れ、残りは送れたと思うと、処方・栄養指導の会計が抜ける（PR #939 の動作確認の推奨 R2）。
- 対策：409 `lab-claim-code-missing` で、当たった行をすべて返して何も書かない。別の版の値で請求用コードを補わない（12.4。HZ-116 と同じ考え）。開発の種まきは、請求用コードを持つ 2026.12.2 を今の版にする（PR #939。新しい指示は 2026.12.2 を指す）。
- 確かめている試験：`LN03_same_day_rows_pointing_to_a_version_without_claim_codes_are_409_lab_claim_code_missing_listing_every_hit_row_and_nothing_is_written_or_sent`・`LN03_a_dose_not_convertible_prescription_and_a_lab_without_claim_code_return_the_prescription_409_first_and_nothing_is_written`・`The_seed_makes_lab_master_2026_12_2_current_and_every_current_lab_test_has_a_claim_code`（DevApp）
- 対策（#543 の画面。`billing-link-m3-ui.md` 14.3・14.4・14.7）：送る前に、止まる理由の先頭に「この受付の中途データは、1つも送っていません（処方・病名・検査・栄養指導のどれも）。」を出し、送る操作を押せない形にする。手で入れるしかない理由だけのときに限り、「この受付の内容」の表をすべてレセコンで入れる案内を出し、ほかの理由が残る間は「まだレセコンに入れないでください。」とする。請求用コードのない検査も表の行に出す。医師に当日の指示の取消と出し直しを頼む道は案内しない（「診察終了」以後は出し直せず、検査が抜けたまま送れるようになる。PR #1020 の臨床安全 S1）。受付一覧は、来院が受理でも中途データが未送信なら「受理／中途データ：未送信」と出し、絞り込みで探せる。
- 確かめている試験（#543 の画面）：中途送信画面 `MD-V2（文と操作だけ。見える位置は通し試験）_…`（MD-V2c を含む）・`MD-V2b_…`（13件。終わりの文が1つだけ）・`MD-V3_送る明細に入らない行（請求用コードのない検査・薬、量に直せない処方）と、書きかけの栄養指導が、内容の表の行に出る`・`MD-V4_…`（窓を開いた後に理由ができた 409）・`会計連携の絞り込みに「中途データ：未送信」と「送った後に変わった」があり…`／中途送信画面実装 `HZ-171_送れなければ、止まる理由の知らせに置く`／中途一覧印 `MD-V9_…`（8件。診察の途中・取消・来院が未送信か不明の受付には出さない）／中途通し `MD-V1・MD-V2・MD-V5：…`（1つも送っていないこと・理由・手で入れる案内が、1366×660 と 1366×768 で開いた直後にスクロールせずに見え、送る操作が押せない）・`MD-V7・MD-V12・K-16・HZ-111・HZ-171：…`（一覧の「受理／中途データ：未送信」が、送った後に「受理／中途データ：受理」に変わる）。
- 対策と確かめている試験（PR #1067 の画面の確認 M2。`billing-link-m3-ui.md` 14.6・14.7）：中途データを削除して送り直していない受付を「受理」と出さず、画面B と受付一覧の両方で「要対応：削除済み（送り直していない）」にし、要対応の件数と「中途データ：未送信」の絞り込みに入れる。送り直すものがなければ「削除済み」だけにする。来院の受理の文で会計を進めるよう促さない。中途送信画面実装 `14.6・14.8：…`（止まる理由の有無・送り直すものなし・ほかの削除の状態4種）・`来院が…で中途データが未送信なら、来院の節で会計を進めるよう促さない（HZ-171）`／中途一覧実装 `削除したまま送り直していなければ「受理」と出さず、要対応の件数・内訳と、「中途データ：未送信」の絞り込みに入る` ほか `中途データを削除した後の行…` の組／サーバー `Issue543ListResendTests` の `The_reception_list_tells_whether_deleted_medical_data_still_has_to_be_resent`（2件。一覧と画面B の値が同じ）。
- 残る危険（#1022。本番前）：
  - 削除の後にレセコンへ手で入れた受付も、「要対応：削除済み（送り直していない）」のまま残る（下と同じく、手で入れたことを記録する口がないため）。
  - 案内どおりレセコンに手で入れた後も、ZERO では「未送信」のまま残る。手で入れたことを記録する口がないので、別の職員がもう一度レセコンに入れる、または止まる理由がなくなった後に ZERO から送り、二重に入れうる。今は「まだ入っていないことを確かめてから」の文と、送る前の確かめ（レセコンに中途データがあれば 409 `receipt-medical-data-exists`）だけで守る。
  - 手で入れた後に処方・検査・栄養指導が変わっても、「送った後に変わった」の印が出ず、照合（BL-6）にも出ない（どちらも ZERO から送った中途データを元にするため）。レセコンに古い内容が残る。
- 対策（PR #1067 の臨床安全 M1）：届いたか分からない送信の後に、送らない検査だけを手で入れさせない（処方・病名が漏れたまま「受理」になりうる）。試験は HZ-107 の `HZ-107・HZ-171_…`。結果が分かっている状態では入れる案内を残す（中途送信画面実装 `結果が分かっている…では、採った検査を入れる案内のままにする…（HZ-168）` の8件。#822 から、未送信と削除済みでは「中途データが受理された後に」の順番つきの文になる）。
- 対策と確かめている試験（#822。`billing-link-m3-ui.md` 14.3）：すべてをレセコンで入れる受付で、表の量の出ない処方の行に「量・用法・日数は、医師に確かめてください。」を書く（量を確かめる先がないまま、推し量って入れさせない）。会計器受入「量の出ない処方の行（…）だけに、…」。手で入れるしかない受付では、送らない検査の枠に受理を待つ文を出さない（HZ-168 の試験）。
- まだ確かめていないこと（#822）：医師に確かめた量を正しく入れたかは、ZERO では確かめられない（HZ-111）。
- まだ確かめていないこと：白黒での見分け（MD-V13）は画面の確認で見る。本物のマスタの読み込み（M4 の前、OQ-09）で、古い版を指す指示が残る移行の手順は決めていない。

### HZ-172 今日診ていない所見・聞いていない答えが、ひな形から記録に残る（#547）

- 起こりうること：「胸部：ラ音なし」のような決まった文を、診ずに入れて確定する。
- 害：診察していない所見が診療録に残り、後の診療の判断を誤らせる。
- 対策（`record-templates.md` 5.4・6.1・14.4）：ひな形に既定の答えを持つ列がない（サーバー）。画面は何も選ばれていない状態で始め、決まった文も1つずつ選んだものだけを入れる（#547）。
- 確かめている試験：`RT10_tables_have_no_target_range_formula_or_default_columns_and_unknown_fields_are_400`（列の一覧に既定の列がない）／画面 `web/src/records/templateText.test.ts`「答えのない項目と、選んでいない決まった文は行ごと出さず、「なし」などを補わない」・`web/src/records/templateExam.test.tsx`「RT-09・TV-2：呼び出しただけでは何も送らず、何も答えなければ入れられない…」「TV-2：決まった文は、チェックを入れたものだけが入る」。予診の聞き取り（#993）：`web/src/records/preinterviewTemplate.test.tsx`「TV-9：呼び出しただけでは何も送らず…」。栄養指導の記録（#1126）：`web/src/nutritionRecords/nutritionTemplate.test.tsx`「窓に、開いている患者・受付・栄養指導の欄の名前が出る。選ばなかった文は入らず…」。
- まだ確かめていないこと：決まった文の中身が所見かどうかはソフトには分からず、医師が診ずに選ぶことは止められない。1つの決まった文に複数の所見を書くと、1つの選択で全部入る。

### HZ-173 ひな形に患者の情報が入り、別の患者の記録に出る（#547）

- 起こりうること：実際の記録の文を貼ってひな形を作る。
- 害：別の患者の情報が記録に混ざる。医療機関のひな形では、ほかの職員にも見える。
- 対策：記録からひな形を作る口がない。作る画面に注意を出す（#547）。書き換えれば表から消える。監査とログに名前・中身を出さない。他の職員のひな形は見えない。
- 確かめている試験：`RT02_own_templates_of_others_are_404_even_for_a_caller_without_the_target_operation`・`RT14_audit_has_the_id_and_neither_audit_nor_log_has_name_or_content`／画面 `web/src/records/templateManage.test.tsx`「自分のものだけを一覧に出し、案内の3行をいつも出す…」。
- まだ確かめていないこと：文の中の氏名は見つけられない。

### HZ-174 ソフトがひな形の中身を作る・判定する（#547）

- 起こりうること：目標値との比べ、計算値、勧めが足される。
- 害：医師が決めていない内容・判定が記録に入る（[R-SaMD] F-30 の該当側）。
- 対策：列と API の項目がない。知らない項目は 400。ソフト付属のひな形はない（開発用の種の架空のひな形は、開発用の環境だけ）。
- 確かめている試験：`RT10_tables_have_no_target_range_formula_or_default_columns_and_unknown_fields_are_400`。
- 画面（#547）は、サーバーが返した中身と医師の答えだけを文にする。`web/src/records/templateText.test.ts`「3つの種類を項目の順に改行でつなぎ…」「答えのない項目と…「なし」などを補わない」。
- まだ確かめていないこと：今後、画面に候補や判定を足す変更は、この危険を見直す。

### HZ-175 ひな形への答えが、別の患者の記録に入る（#547）

- 起こりうること：ひな形に答えている間に患者を切り替え、前の患者の答えを入れる。同じ受付で下書きが別のものに替わる。
- 害：別の患者の所見・聞き取りが診療録に残る。
- 対策（`record-templates.md` 14.7・14.8）：切り替えで答えを捨てる。入れる先は始めたときの下書きだけ。遅れて届いた応答は「開いた回」で捨てる。下書きが替わったら入れられない形にする。窓に対象の患者と入れる先を出す（#547）。
- 確かめている試験：画面 `web/src/records/templateExam.test.tsx`「TV-5(1)・RT-11：…次の患者の画面には窓も文も出ない」「TV-5(2)・RT-11：…（draft-already-finalized／draft-discarded／record-voided）…」／通し `web/e2e/record-templates.e2e.ts`「#547 の TV-1・TV-6：長い氏名と50項目でも、患者・入れる先・名前・ボタンが見える」。予診の聞き取り（#993）：`web/src/records/preinterviewTemplate.test.tsx`「TV-10：テンプレートの中身の応答が遅れている間に画面が替わると…」／通し `web/e2e/preinterview-templates.e2e.ts`「REQ-304・#993 の TV-9(3)・TV-13・TV-14…」。栄養指導の記録（#1126）：`web/src/nutritionRecords/nutritionTemplate.test.tsx`「TV-5(1) と同じ形：…」「窓を開いている間に、自動の保存で「別の画面で確定された」と分かったら…」「別の書きかけ（訂正の下書き）を開くと…」「HZ-175 確定の窓には…」。
- まだ確かめていないこと：同じ受付で下書きが替わる場面の、本物のブラウザでの通し。サーバーはひな形の答えを受け取る口を持たず、記録の保存の口の照合は変えていない。

### HZ-176 ひな形の呼び出しで、書きかけの文・引用が消える（#547）

- 起こりうること：呼び出しが書きかけの SOAP を置き換える。［入れる前に戻す］が、入れた後に書き足した文や、足した引用まで消す。
- 害：医師が書いた内容が失われ、気づかないまま確定する。
- 対策（`record-templates.md` 14.5）：後ろに足すだけ。上限を超えたら全部入れない。［入れる前に戻す］は4欄の文が次に変わったら消し、引用の行には触れない（#547）。確定できた時点で控えを捨てる。
- 確かめている試験：画面 `web/src/records/templateText.test.ts`「今の文の後ろに足す…」「上限ちょうどは入り、1文字超えたらどの欄にも入れない」・`web/src/records/templateExam.test.tsx`「TV-4(1)：戻すと4欄が直前の文になり…」「TV-4：確定できて、読み直しの応答が遅れている間は、戻すが消え…」・`web/src/records/quotationsExam.test.tsx`「TV-4(4)：O に引用があり…引用の行は2つとも残る」。予診の聞き取り（#993）：`web/src/records/preinterviewTemplate.test.tsx`「TV-11：…」「TV-12：…」「TV-12(4)：…」、書きかけを離れるときの確かめは `web/src/shell/Workspace.issue993.test.tsx`「TV-15：…」。栄養指導の記録（#1126）：指導記録「NG-U4（…」・`web/src/nutritionRecords/nutritionTemplate.test.tsx`「［入れる前に戻す］で直前の文に戻り…」「［入れる前に戻す］は、欄を手で直す・…」「自動の保存では消えず…」。
- まだ確かめていないこと：画面のロックで書きかけの予診が失われること（予診は自動では保存しない）。再読み込み・タブを閉じる・「戻る」の前には、ブラウザの確かめが出る（#1363。HZ-110）。離れると答えた後は戻せない。

### HZ-177 予診・検査の値を、ひな形の数値に手で写して誤る（#547）

- 起こりうること：体重や HbA1c をひな形の数値の項目で打つ。
- 害：写し誤りが記録に残る。出所が残らず、元の値の訂正も届かない。
- 対策（`record-templates.md` 5.4）：値は引用で入れる（#535）。単位は項目に決まっていて、閉じた一覧から選ぶ（API と DB で拒む）。作る画面で案内する（#547）。
- 確かめている試験：`RT04_invalid_contents_are_400_and_nothing_is_saved`（`unit`）・`RT04_database_rejects_wrong_kind_columns_and_ignores_no_null`・`RT04_every_unit_of_the_closed_list_can_be_saved`／画面 `web/src/records/templateManage.test.tsx`「自分のものだけを一覧に出し、案内の3行をいつも出す…」「医師：一覧に使う場所の列を出し…」（予診のテンプレートの案内。#993）／`web/src/nutritionRecords/nutritionTemplate.test.tsx`「左の列の［記録のテンプレート］から開き…」（栄養指導のテンプレートの案内。#1126）。
- まだ確かめていないこと：単位の一覧に `kg`・`mm[Hg]` があるので、打つことは止めない（家で測った値を聞き取る場面があるため）。

### HZ-178 別の患者の予診の値・検査結果を O欄に引用する（#535）

- 起こりうること：同じ読みの患者 P1 と P1' を続けて（または2つのタブで）開いた医師が、P1 の記録に P1' の血圧や HbA1c を引用する。候補に別の患者の値が混ざる、患者を切り替えた後に前の患者の候補・保存の応答が届く、古い画面や細工した要求が別の患者の値の ID を送る、のどれでも起きうる。
- 害：別の人の値を根拠に診断・処方する。確定した記録と、後の紹介状・療養計画書にも誤った値が残る。
- 対策（`record-quotations.md` 5.1・6.0〜6.3・14.4）：候補は要求の患者でなく**記録の行の患者**で引く。保存と確定の両方で、出所が記録の患者の値かをサーバーが照らし、違えば 409 で何も書かず、拒否の記録 `record.quotation_denied` を残す。予診の引用は、引用の患者・記録の患者・測定値の患者が同じことを DB の複合の外部キーが守る。画面は 14.4 の QS-1〜QS-5。
- 確かめている試験：`tests/Zero.Api.Tests/Records/Issue535*` の `QT03_*`・`QT04_*`・`QT05_HZ133_*`・`QT15_*`、通し `web/e2e/record-quotations.e2e.ts`（HZ-006 の行）。通し（症例）`CASE-01（場面1〜5・7・9 と9の後）`（S1 の引用する向き。同じ読みの P1' に HbA1c 8.3% があるとき、P1 の診察画面と検査結果の引用の候補に出るのは P1 自身の 7.4% だけで、P1' の値の ID を足して下書きを保存すると 409 `quotation-source-not-of-patient` で下書きが変わらない。確定した版の引用の出所は、どれも P1 自身の予診と検査結果。P1' には予診がないので、別の患者の予診の値を引用する向きは、この試験では確かめていない）。
- まだ確かめていないこと：検査結果の引用には DB の外部キーがない（Orders の別のスキーマ）。アプリの照らしを通らない書き込みは DB では止まらず、読むときの状態（`unknown`）と取り込みの確かめ（QL1・QL2）で見えるだけである。

### HZ-179 引用した値の文字が書き換えられ、出所の印が別の値を裏付ける（#535）

- 起こりうること：引用した値が文の一部だと、医師が数字を打ち直しても「予診 看護師A」の印が残る。または、画面や細工した要求が、出所と違う値を送る。
- 害：元の記録と違う値が、確かめた値として読まれ、根拠にされる。
- 対策（`record-quotations.md` 3.1・5.1・6.2）：値は文に写さず、引用の行（出所の参照と写し）として持つ。写しはサーバーが出所から作り、値を含む要求は 400。画面の引用の行は入力欄でなく、外す・引用し直すだけができる。DB は外した印のほかの書き換えを拒む。
- 確かめている試験：`QT02_a_value_or_any_other_unknown_field_sent_by_the_client_is_a_400_and_nothing_is_written`、`QT02_HZ529_*`、`QT05_HZ103_only_removed_revision_can_be_set_once_and_nothing_else_even_by_the_owner`、通し「QT-14（K-04 の流れ…）」（O欄の文が変わらない）。
- まだ確かめていないこと：医師が、引用の横の文に違う値を手で書くことは止めない（文は自由な記述）。

### HZ-180 取消した記録の書き直しで、別の患者の引用が運ばれる（#535）

- 起こりうること：P1' の受付に誤って書いた P1 の診察の記録を取消し、P1 へ書き直す。写す元の引用は P1' の予診・検査結果の値なので、4欄と一緒に写すと P1 の記録に P1' の値が入る。
- 害：HZ-178 と同じ。取り違えを直す操作の中で新しい取り違えが起き、気づきにくい。
- 対策：書き直しは4欄の文だけを写し、引用を写さない（`record-quotations.md` 6.4）。書き直しの前に「引用は写しません」と画面に出す。取り込みでも、写す元の引用をそのまま持つ書き直しの記録を拒む（予診は出所、検査結果は出所と結び付けが同じもの。9.2 の (Q7)）。検査の報告が書き直した先の患者に結び付け直された後の、同じ値の引用は正しいので通す（HZ-315）。
- 確かめている試験：`QT09_HZ108_CASE01_S1_rewriting_the_voided_record_of_P2_for_P1_copies_the_four_fields_but_none_of_P2s_quotes`、`QT13_HZ108_qx_g_quotes_of_the_voided_record_copied_into_the_rewritten_record_are_refused`、`QT13_HZ315_a_rewritten_record_quoting_the_same_result_after_the_report_was_relinked_to_its_own_patient_round_trips`（結び付けを直した後の場面で、引用の結び付けまで写す元のものにした細工を拒むところ）。
- まだ確かめていないこと：写した文の中に医師が手で書いた P1' の値が残ることは、機械では見つからない（書き直しの確かめで医師が読む。既存の HZ-108 と同じ）。

### HZ-181 前の受付の予診・前に採った検査結果の引用を、本日の所見として読む・書く（#535）

- 起こりうること：前回の血圧や1か月前の HbA1c を引用した記録を、後日ほかの医師が「この日の値」と読む。開いている受付が違う画面で「この受付の予診」という札を見て、今日の値と読む。
- 害：古い値で治療を変える・変えない。
- 対策（`record-quotations.md` 7.3・14.2）：本日の受付でない値は、太い枠の札の中に日付を入れる（「前の受付の予診 2026/11/14」「検査結果 採取 2026/11/14」）。日付のない「この受付の予診」は、引用した受付の下書きと確定の窓だけに出す。「本日」「前回」を引用の行に使わない。
- 確かめている試験：通し「14.2（下書きの O の欄と確定の窓…）」、画面「日付のない「この受付の予診」は下書きと確定の窓だけ…」、API の `QT01_REQ303_4_a_candidate_carries_the_source_the_value_as_recorded_and_whether_it_is_from_this_encounter_and_already_quoted`。
- 起こりうること（引用でなく、前の日の予診の付け替え。#531、`preinterview.md` 15.11 の PI-H6）：看護師が、前の日の予診が別の患者のものだったと気づいて取消し、その値を正しい患者の本日の受付に記録する。医師が前の日の血圧・体重を今日の値と読む。
- 対策と確かめている試験（同）：前の日の受付では、取消の窓と完了の知らせに、本日の受付に入れないことと、残す必要があれば医師に伝えることを書く（`preinterview.md` 15.4・15.6）。試験は HZ-131 の (PI-H6)。
- まだ確かめていないこと：札の日付を実際の医師が見落とさないかは確かめられない（研究開発の段階）。前の日の値を、測った日時に本日の時刻を付けて本日の受付に入れることは止められない（残る危険。PI-H6）。

### HZ-182 確定の後に出所が訂正・取消され、記録に古い値が残ったまま気づかれない（#535）

- 起こりうること：引用して確定した後で、看護師が予診を訂正する、検査会社の訂正が入る、検査結果の結び付けが取り違えとして取り消される。確定した記録は書き換えないので、引用は古い値・別の患者の値のまま残る。
- 害：後の診療が、誤りと分かっている値を根拠にする。
- 対策（`record-quotations.md` 6.3・6.5・14.7）：下書きなら確定が止まる。確定した後は、記録を読むすべての場所（下書き・確定した記録・版・前回まで・過去の記録）に、訂正・取消・結び付けの取消を別の言葉の印で出す。状態を確かめられないときは「確かめられません」と出し、今の値と読ませない。
- 確かめている試験：`QT07_*`・`QT08_*`、通し「QU-4」「QU-5」「QU-5・HZ-528」。
- 起こりうること・対策（保存の衝突の見比べ。#1521。`record-quotations.md` 14.7）：見比べの「引用した値」に印がないと、訂正・取り消された値のある側を、気づかずに選ぶ。左右で状態の新しさが違うと、同じ値に違う印が付き、選ぶための違いと読む。対策：値ごとに訂正・取消・確かめられない・取り込めていない訂正の印を出し、同じ出所には、衝突で読み直した状態を左右とも同じに出す。検査結果の取消は、値の上の囲みにする。
- 確かめている試験（同）：`web/src/records/examOutcomeUnknown.acceptance.test.tsx`「#1521 受入条件4：衝突の見比べの「引用した値」で、…」のまとまり。
- 起こりうること（引用元を読めず、確定できない。#1508）：検査結果を引用した下書きの確定で、検査結果の側を読めない（503 `quotation-source-unreadable`）。引用した値が今の値かを照らせないので、サーバーは何も確定しない。
- 害（同）：読めない状態が続くと、記録が下書きのまま残り、受付が「診察終了」にならず、会計とその後の診療で今日の記録を読めない。医師が確定したと思って次の患者へ移ると、確定されていないことに気づかない。
- 対策（同。`record-quotations.md` 6.6・14.6）：照らせない値を今の値として確定させない（止めたままにする）。窓の中に、確定していないこと・入力が残っていること・「検査結果の引用を外せば確定できます。」を出す。逃げ道は、［やめる］→ O の欄の検査結果の引用の［外す］→ もう一度確定、の順。4欄の文と予診の引用は残る。検査結果を読めるようになれば、引用したままもう一度確定できる。
- 確かめている試験（同）：`web/src/records/examFailures.acceptance.test.tsx`「#1508 受入条件4：引用元を読めず確定できない（503）」のまとまり（文のとおりに外して確定できるところまで）、`web/src/records/quotationsExam.test.tsx`「503（検査結果を読めない）は「確定できたか分からない」にせず、もう一度確定できる」。残る危険：引用を外して確定した記録には、その検査結果を見て書いたことが残らない（要るときは、O の文に書くか、後で追記する）。確定した記録に引用を足すには訂正が要る。
- 起こりうること・対策（続けて引用し直した。#1508）：2件を続けて［今の値で引用し直す］と、1件目の「O欄の文に前の値を書いていないか確かめてください」が2件目の知らせに替わって消え、O の文に前の値が残る。対策：引用し直した値を1つの知らせに並べて残し、後の引用が断られても消さない。確かめている試験：`web/src/records/examFailures.acceptance.test.tsx`「#1508 受入条件6：…」のまとまり、`web/src/records/quotationsExam.test.tsx`「#1508：引用し直した後の「O欄の文を確かめてください」は、ほかの保存では消えず、…」。
- 対策（予診を訂正・取消した職員の側。#531、`preinterview.md` 15.6・15.11 の PI-H3）：完了の知らせに「医師には自動で知らせません」と書き、診察が始まっているとき（前の日の受付では、この予診を引用した記録があるとき）は医師に伝えるよう促す。
- 確かめている試験（同）：予診訂正受入「訂正すると、新しい値だけが並びに出て…」・「前の日の受付を過去の記録から訂正すると、知らせは「この予診を引用した記録があるときは」になる」、予診取消受入「PI-H2（HZ-133）：取消すると…」（本日の受付）。前の日の受付の取消の「この予診を引用した記録があるときは…」の文は、試験で見ていない。
- まだ確かめていないこと：
  - 記録の衝突の見比べ（下の #1521 の対策）：「この画面の入力」だけにある引用は、画面が前に読んだ状態の印を出すので、印がなくても今の値とは限らない。その値は、保存で断られるか確定で止まる想定。印の確かめは偽のサーバーの画面の試験だけで、本物の予診の訂正・検査の取消から起こして見比べに出してはいない。
  - 予診を直した職員が、医師に伝え忘れることは止められない（残る危険。PI-H3）。
  - **引用した書き手への知らせはない**（15節の1。実在の患者に使う前には要る。本番前の後続チケット）。記録を開かない限り気づけない。
  - 確定の照らしからコミットまでの間に訂正が入ると、古い値のまま確定しうる（ロックを取らない。3.3）。その場合も、読むときの印はすぐに出る。
  - 追記の引用の状態は、#658 で画面に出した（試験は HZ-148・HZ-528）。追記の画面で引用を足す・外す操作はない。

### HZ-183 FHIR に変換した記録で、取り消された値の引用が状態なしに外へ渡る（#535）

- 起こりうること：FHIR の版の変換（`fhir-interchange.md` 5.3）は、引用を O の文の後の1行の文で出し、出所の今の状態を出さない。結び付けを取り消した（別の患者のものと分かった）検査結果の引用も、印なしで渡る。
- 害：受け手が、取り消された値・別の患者の値をその患者の値として読む（HZ-311 の型）。
- 対策：今は、FHIR の書き出しは往復の確かめの範囲で、実在の受け手に渡る経路がない（`record-quotations.md` 15節の6）。
- 確かめている試験：出所の今の状態を出さないことの対策は作っていないので、なし。引用の文が O の医師の文の後に出ることと、取消した記録では本文ごと出ないことは `Issue535QuotationInterchangeTests.HZ311_quotes_follow_the_objective_text_in_order_and_a_voided_record_gives_out_no_quote`（HZ-311）。
- まだ確かめていないこと：**本番前に**、状態を添えるか、取り消された引用をどう扱うかを決める（同17節の9）。

### HZ-184 追記の訂正を下書きのまま直し終えたと思い、誤った追記が今の追記として読まれ続ける（#658）

- 起こりうること：医師が追記の誤りに気づいて訂正を書き始め、保存しただけで、または結果の分からない確定の後に、確定しないまま画面を離れる。
- 害：誤った内容の追記（聞き取りを誤ったアレルギーなど）が今の追記として出続け、ほかの職員がそれで判断する。
- 対策：訂正の下書きは直す追記のすぐ下に出し、見出しに「追記の訂正の下書き（追記の第3版。今の追記は第2版のまま）」の形で、まだ直っていないことを出す（`record-addenda.md` 9節の AD-9）。今の追記は、訂正を確定するまでそのまま出す。破棄の窓と、破棄した後の知らせにも、今の追記が残ることを出す。確定できたら「追記を訂正しました（第2版）」を出し、結果が分からないときは言い切らずに確かめ直す（14節の11）。同じ元に確定していない追記があれば、ほかの医師にも「追記を書いているか、訂正しています（確定前）」を出す。
- 確かめている試験：追記訂正画面「HZ-147（画面H）：…」・「HZ-147（画面X）：…」（見出しの文）・「状態：訂正の下書きがある追記には、訂正も取消も出さず、理由を文で出す…」・「窓に、患者・元の版・追記の前と後の版…」（確定した後の知らせと第2版）・「破棄：今の追記はそのまま残ると窓に出し…」・「途中で止まった後の［やめる］：一覧を読み直し、サーバーで済んでいた確定を実際の状態で出す」。追記結果「確かめ直しも分からない（404）：［一覧を読み直す］で…」。追記画面「HZ-108：有効な追記（確定・他の医師の下書き）がある記録の［取消にする］は…」（ほかの医師に出す文）。通し（追記）「REQ-322・HZ-147・HZ-150：…」（訂正の下書きの見出しと、確定した後の版）。
- まだ確かめていないこと：保存した訂正の下書きを残したまま離れると、その記録を開かない限り気づけない（受付一覧に、追記の下書きが残っている印はない）。見出しを読まないことは止められない。保存していない書きかけで離れるときの確かめは HZ-185。

### HZ-185 書きかけの追記が知らせなしに消え、後から分かった情報が記録に残らない（#658）

- 起こりうること：医師が追記・追記の訂正を書いている途中で、過去の記録の絞り込みを変える、別の行を操作して一覧が読み直される、別の患者・別の画面に移る、ログアウトする。追記の下書きは自動では保存しないので、入力が消える。
- 害：電話で聞いたアレルギーなどの情報が記録に残らず、医師は書いたつもりでいる。訂正なら、誤った追記が残る（HZ-184）。
- 対策（`record-addenda.md` 9節の AD-10）：書きかけは追記の下書きごとに数え、理由の欄だけの変更も数える。過去の記録では、絞り込みを変える前に確かめを出し、別の行の操作で読み直しても入力を残す。読み直しに失敗したときと、書きかけの下書きが別の画面で終わっていたときは、前の一覧と入力を残して知らせる。患者・画面を移る前とログアウトの前にも確かめ、診察画面では残っているもの（病名の入れかけなど）を全部並べる。別の患者の記録が混ざった読み・403・404 では残さない（取り違えの防止を先にする。HZ-147）。
- 確かめている試験：追記書きかけの全体（「別の行の「%s」：確かめを出さずに読み直し…」・「1つの元に下書きが2つあっても…」・「［絞り込む］：…」・「［絞り込みをやめる］：…」・「途中で止まった（%s）：前の一覧と書きかけを残し…」・「書きかけの下書きが別の画面で終わっていた（%s）：…」・「病名の入れかけと追記の書きかけが同時にあると…」・「別の患者を開く（%s。…）：…」・「別の画面へ移る：%s（…）：…」・「ログアウト（O の欄だけが書きかけ）：…」など）。追記見直し「UI-3-8：追記の下書きに保存していない入力があるまま受付一覧へ移ろうとすると…」・「UI-3-8：画面H の追記の下書きに入力すると…」。追記訂正画面「別の画面で保存していた（409 draft-revision-conflict）：入力と理由を残し…」。追記結果「保存の応答がない：入力を残し…」・「［入力を捨てて読み直す］の読み直しが失敗した：…」。どれも jsdom の画面の試験で、サーバーは偽の応答。
- 起こりうること・対策（保存できた入力を「失われます」と書き続ける。#1322。UI-4-7）：確定へ進む保存を待つ間に離れる前の確かめが出て、その間に保存が終わっても、確かめが「入れた内容は失われます」のまま残る。医師は保存できていないと読んで、同じ追記をもう一度書きうる。対策：出ている間に追記の保存が終わったら、残っているものだけの文に替える。書きかけだった追記のすべてについて、保存の成功の応答を受け取ったときだけ「追記の下書きは保存できました。保存していない入力はもうありません。」と出し、ボタンを「移る」「ログアウトする」にする。確かめている試験：離れる重なり受入「%s：保存が終わった。確かめは出たままで、…」の組・「保存は終わったが、別の追記に保存していない入力がある：「失われます」を残す…」・「%s：保存が失敗した（500）。…」の組（入力と失敗の知らせが残り、フォーカスは窓の中）、指示重なり実装「%s：「入力を捨てて」の言葉をボタンからも消し、…」（過去の記録と診察画面）。
- 起こりうること・対策（保存していないのに「保存できました」と出る。#1322。PR #1447 のレビューの必須）：離れる前の確かめが出ている間に、一覧の読み直しの失敗（診察画面は 500・404 など、過去の記録は 403・404 と別の患者の記録が混ざった読み）で、書きかけの追記の欄が画面ごと消える。直す前は、欄が消えたことを保存できたことと取り違えて「追記の下書きは保存できました」と出した。医師は残ったと思って移り、アレルギーの聞き取りなどが失われる。対策：書きかけの印が消えたことではなく、保存の成功の応答だけを根拠にする。欄が消えただけの追記が1つでもあれば「入れた内容は失われます」と［入力を捨てて移る］を残す。確かめている試験：指示重なり実装「%s：読み直しに失敗して欄が消えた。「保存できました」と書かず、…」の組（診察画面の 500・404、過去の記録の 403・404。画面を移る・ログアウト）・「過去の記録：読み直しに別の患者の記録が混ざって一覧を消した。…」・「過去の記録（500）：前の一覧と入力が残る。…」・「診察画面：%s」の組（1つは保存でき、もう1つは欄が消えた／保存できた後に欄が消えた）、通し（確定の知らせ）「HZ-185：追記を確定した後の読み直しが失敗し、保存していない別の追記の訂正が消えた。…」。欄が消えたことを保存できたと数える形に戻すと、指示重なり実装の6件が落ちることを、実装の担当が確かめた（PR #1447 の本文）。
- 残る危険（同）：保存の応答より先に欄が消えると、保存がサーバーに届いていても「失われます」のままになる（二重に書くことはあっても、失ったことには気づける側に倒した）。欄が消えて入力が失われること自体は、下の画面X の項目のとおり残る。
- まだ確かめていないこと：
  - ロック（手動・自動）では、保存していない追記の入力が消える（#312。本番前）。
  - ブラウザのタブを閉じる・再読み込みする・「戻る」の前には、ブラウザの確かめが出る（#1363）。確かめている試験は `web/src/records/addendumUnsaved.acceptance.test.tsx` の「#1363 受入条件1・2・HZ-110：追記の訂正の書きかけがあるあいだだけ、…」。限界（強制終了、文を書けない）は HZ-110。
  - 画面X では、読み直しに失敗すると画面全体が誤りの表示になる。前の一覧と入力を残す守りは画面H だけにある（`record-addenda.md` 14節の11）。確定・取消の結果が分からないまま［やめる］を押すと一覧を読み直すので、通信が切れているときに重なりやすい：読み直しも失敗し、同じ画面の別の追記の書きかけと病名の入れかけが消え、「まだ分かっていません」の知らせも見えなくなる（確定しようとした追記は保存済み。PR #1129 の臨床安全の推奨 R1）。

### HZ-186 確定の窓で確かめた内容と違う内容が確定される、確定へ進む間に書き足した文が消える（追記 #658、元の記録 #1138、検査の指示・処方 #1460）

- 起こりうること：医師が追記・追記の訂正を書いて確定へ進むと、画面は先に下書きを保存する。その応答を待つ間に誤りに気づいて欄を直す（「架空薬 14単位」を「24単位」に）。窓が今の欄の値（24単位）を出すと、医師はそれを確かめて確定するが、残るのは先に保存した内容（14単位）になる。サーバーの `expectedRevision` の照合は、送る番号としては正しいので止められない。
- 害：医師は直ったと思い、誤った用量やアレルギーの聞き取りが今の追記として残り、ほかの職員がそれで判断する。書き足した文は、知らせなしに消える。
- 起こりうること（元の記録とその訂正。診察の画面。#1138）：窓には保存した内容が出るので、窓と確定された版は食い違わない。しかし、確定へ進む保存の応答を待つ間と、確定できた後に記録を読み直す間に書き足した文は、窓にも確定された版にも入らず、読み直しで知らせなしに消える（直す前の動き）。
- 害（同）：医師は書いたつもりのまま診察を終え、所見・計画・用量の直しが記録から漏れる。
- 対策（追記。`record-addenda.md` 9節の AD-11）：窓に出す4欄・理由・引用と、確定で送る `expectedRevision` を、同じ1つの保存の結果から取る。確定へ進む保存の間と、窓を開いている間は、欄と理由を書けなくし、「保存しています…」を操作の行のすぐ上に出す。新しい追記（第1版）と訂正で同じ部品を使う。
- 対策（元の記録とその訂正。#1138。`visit-flow.md` 14.7）：［内容を確かめて確定する］（訂正は［内容を確かめて訂正を確定する］）を押してから窓が開くまで、窓を開いている間、確定できた後に記録を読み直すまでは、4欄・訂正の理由・診療の日時・テンプレート・引用を書けなくし、［下書きを破棄する］も押せなくする。待つ間は「保存しています…」を出し、続けて押した分は何もしない。保存できない・窓を閉じた・確定が断られたときは、入力を残してまた書けるようにし、窓を閉じたとき・確定が断られたときは押したボタンにフォーカスを戻す。確定の結果が分からない間だけは書けないままにする（HZ-104）。
- 起こりうること・対策（引用が断られた回の確定。#1508。`visit-flow.md` 14.7・`record-quotations.md` 14.5）：確定へ進む保存で、4欄は保存できたが引用はサーバーに断られた。そのまま窓が開くと、医師は引用が入ったつもりで、引用のない内容を確定する。引用が入っていない知らせが、送り直しの失敗で消えることもあった。対策：断られた回は窓を開かず、引用が入っていないことと「確定へ進んでいません」を出す。もう一度押したときだけ、引用のない内容で開く。知らせは、送り直しが失敗しても、衝突の見比べの間も消さない。引用だけで文のない O は「（空）」でなく「（文はありません。引用した値だけです）」と出し、引用があることを確定の窓で読めるようにする。
- 確かめている試験（同）：`web/src/records/examFailures.acceptance.test.tsx`「#1508 受入条件5：…」（2つ）「#1508 受入条件7・5：…」「#1508 受入条件9：…」のまとまり、`web/src/records/quotationsExam.test.tsx`「#1508：引用つきの保存も、引用を除いた送り直しも 403…」。過去の記録で取消した追記の O は `web/src/records/addenda.test.tsx`「#1508 受入条件9：過去の記録で、取消した追記の O に文がなく、…」。
- 確かめている試験（追記）：追記結果「%s：待つ間は欄と理由を書けない。欄の値が変わっても、窓に出るのは保存した内容で、確定された版と同じ」（訂正・引用があり変更のない訂正・新しい追記の3通り）・「%s：保存を挟んで開いた窓を Esc で閉じると…」（閉じた後に直すと、次の窓に直した内容が出る）・「［下書きを保存する］の応答を待つ間に続きを書いた：…」（確定へ進まない保存では、続きが書きかけとして残る）。通し（追記の保存）「HZ-186：訂正の保存を待つ間は欄に打っても入らず、窓に出た文がそのまま確定される。…」（診察画面の訂正だけ。本物のキー入力）。窓に今の欄の値を渡す・欄を書けるままにする、のどちらに壊しても、追記結果の試験が落ちることを確かめた（PR #1129 の本文）。
- 確かめている試験（元の記録とその訂正。#1138。画面。偽のサーバー）：
  - `web/src/records/examSaveConfirm.acceptance.test.tsx`。待つ間：「%s：応答を待つ間は4欄（訂正は理由も）を書けず…」の組（下書き・訂正の下書き）・「自動の保存の途中で続きを書いてから確定へ進む：…」・「待つ間は、欄の外から4欄に文を入れる操作（［テンプレート］）と…」・「診療の日時を直した保存を待つ間に…」・「待つ間に O欄への引用を足そうとしても…」・「待つ間に［内容を確かめて確定する］を続けて押しても…」・「待つ間に別の患者の受付に移ったら…」。進めなかったとき・窓を閉じた後：「%s：窓を Esc で閉じると…」の組・「保存の失敗（%s）：…」の組（500・応答がない・403・400）・「診療の日時が不正（%s）で…」の組・「別の画面での保存と衝突した（409）：…」。確定の後：「%s：読み直しの応答が遅れている間に欄へ打っても入らない…」の組。順番の入れ替え：「%s（種 %i）：…」の組（種 1138・11380・11381）。
  - `web/src/records/draftNumbers.impl.test.tsx`：「確定そのものが断られた（%s）：…」の組（診療の日時、検査の指示の下書き、処方の下書き、500、403。訂正の下書きで流す）・「確定へ進む保存を待つ間、確定のボタンは押せない形（aria-disabled）でも…」・「確定へ進む保存を待つ間に、間を空けて確定のボタンをもう一度押し…」・「確定へ進む保存を待つ間は、［O欄に引用］を押しても…」。
- 確かめている試験（同。通し。本物のサーバーとブラウザ。1366×768）：`web/e2e/exam-save-confirm.e2e.ts`「HZ-186（元の記録の確定。#1138）：…」（本物のキー入力が、保存を待つ間は4欄と訂正の理由に、第1版の確定の後の読み直しを待つ間は4欄に入らない。窓を閉じるとフォーカスが戻る。サーバーに残った版が窓に出た文と同じ。日本語入力の変換の途中（Chromium の変換の命令で作った状態）で確定へ進んでも、窓の文と確定された版が同じ。#1201）。守りを1つずつ外すと画面の試験が落ちることは、実装の担当が確かめた（外した所と落ちた試験は PR #1221 の本文）。
- まだ確かめていないこと：
  - 追記：過去の記録の画面と新しい追記は、本物のブラウザの通し試験にはしていない（部品は同じで、画面の試験はどちらも過去の記録の画面で行っている）。
  - 元の記録（#1138）：変換の途中は、ブラウザの命令で作った状態だけで確かめた。OS の本物の日本語入力では確かめていない。確定へ進む保存には時間切れがなく、応答が来ないままだと欄が書けないままになる（本番前に決める。PR #1221 の臨床安全の推奨 S2）。テンプレート・引用・診療の日時を止めることと、保存や確定が断られた後にまた書けることは、画面の試験だけで、本物のブラウザの通し試験にはしていない。
- 文書の確定（#550 の E2a。UI-5-11）：確定の窓を開く前の保存を待つ間は欄を読むだけにし、書き足しを窓の外に残さない。待つ間に離れる前の確かめの窓が開いたら、確定の窓を重ねて開かない（開く理由の窓など、ほかの窓との重なりは HZ-191）。確定の結果が分からないまま窓を閉じた後も、欄は読むだけのまま。確かめている試験（`web/src/documents/documentsFinalize.acceptance.test.tsx`）：「保存の応答を待つ間：欄は読むだけで…窓の文と確定される版が同じ」・「保存の応答を待つ間に［診察に戻る］を押した：後から確定の窓を開かない」・「分からないまま窓を閉じた：欄は読むだけのまま…」・「送信中も窓を閉じられ、閉じた後に届いた応答で、別の窓を開かない」。文書の一覧と窓口（#550 の E2b）も、読み直しを待った後に開く窓は、離れる途中なら開かない：`web/src/documents/documentsCounterFix.test.tsx`「UI-5-11 応答を待ってから開く窓」・`web/src/documents/documentsVerifyFix.test.tsx`「UI-5-11 紙が出なかった（もう一度印刷する）」の組（印刷の窓。訂正・取消・破棄の窓は同じ関数を通るが、試験は印刷の窓だけ）。
- 検査の指示と処方の確定（#1460・#1464。UI-5-10 の(3)、`lab-orders-ui.md` 5節・7節）：
  - 起こりうること（検査の指示。直す前の動き）：確定へ進む準備（保存と一覧の読み直し）を待つ間も欄を書けた。医師が「外注」を「院内」に直しても、窓に出て確定されるのは外注のまま。画面の欄は院内なので、窓を読み落とすと気づかない。確定できた後、一覧を読み直すまでに書いた変更も消える。
  - 起こりうること（処方。直す前の動き）：待つ間の欄は読むだけだったが、出したままの薬の候補は押せた（Enter でも選べた）。欄は別の薬に替わるのに、窓に出て確定されるのは元の薬になる。
  - 起こりうること（検査の指示。別の画面の保存の上書き。直す前の動き。#1464）：同じ医師が同じ受付を2つの画面で開き、画面2で検査を替えて保存する。書きかけのない画面1で確定へ進むと、読み直した版だけが画面1に入り、欄は古いまま残る。窓を［やめる］で閉じて外注を院内に直すと、古い検査のまま保存され（3秒の自動の保存でも）、画面2で替えた検査が知らせなしに消える。
  - 害：医師の意図と違う検査の出し先・検査の日・項目や、違う薬が確定される。医師は直ったと思っている。
  - 対策（検査の指示。待つ間）：［内容を確かめて確定する］を押してから窓が開くまで、同じ面のどの下書きも読むだけにし、行・候補・セット・破棄も止める。窓を開かなかったとき・閉じたときは、入力を残してまた書ける。確定できた指示は、一覧を読み直すまで読むだけのままにする。
  - 対策（検査の指示。別の画面の保存。#1464）：確定へ進む準備で読み直した版が、この画面で保存した（または読んだ）版と違えば、版だけを取り込まず、窓を開かずに止める。欄は黙って替えず、読むだけにし、面の上の知らせへフォーカスを移す。［保存されている内容に切り替える］を押すと、別の画面の内容からまた書ける。処方と栄養指導の依頼は、前からこの形。
  - 対策（検査の候補と薬の候補）：読むだけの間は、出したままの候補を押しても Enter でも選べない。候補は消さずに選べない形で残す（消すと下のボタンが動き、続けて押した分が別の操作に当たるため）。
  - 対策（検査の指示。確定の結果が分からないとき）：応答がない・5xx・形の違う応答は「結果が分からない」とする。そのまま窓を閉じたら、その指示を読むだけのままにし、カードの中に知らせと［確定されたか確かめる］を残す。押すと同じ `requestId` で送り直す。最初の確定がなかったと決まる答え（409 `draft-revision-conflict`・`master-entry-unavailable` など）のときだけ、その答えの扱いに戻す。403・404・5xx などでは分からないままにする。
  - 確かめている試験（画面。偽のサーバー）：
    - `web/src/labOrders/labConfirmWait.acceptance.test.tsx`（受入。検査の指示）。待つ間：「$name を待つ間に「$edit」をしても入らない。…」の組（出し先・検査の日・行を消す・候補・セット。画面・窓・確定された指示が同じ）・「%s を待つ間に、入れてある日付を直しても入らない。…」の組・「保存していない変更がなく、読み直しだけを待つ間に…」・「候補を探す応答が、確定へ進んだ後に届いた：…」・「先の保存の途中で続きを書いてから確定へ進む：…」・「待つ間は、下書きを破棄できない…」・「下書きが2つ：…」・「待つ間に別の患者の受付に移った：…」。また書けること：「#1460 確定へ進めなかったときと、窓を閉じた後は、また書ける…」のまとまり。確定の後：「読み直しの応答が遅れている間に「%s」をしても入らない…」の組。順番の入れ替え：「種 %i：…」の組（種 1460・14600）。別の画面の保存の上書き（#1464）：「#1464 検査の指示：確定の準備で読み直したら別の画面で保存されていた…」のまとまり（チケットの順、替えたものごと、保存と読み直しの間、読み直しの失敗、下書きが2つ、別の患者の受付への移動、順番の入れ替え（種 1464・14640））。直す前の画面では、18件のうち13件が落ちる。
    - `web/src/records/confirmWaitWrites.acceptance.test.tsx`（受入）。検査の指示・処方・栄養指導の依頼の3つとも「%sを待つ間は、面の欄をどれも書けない。…」の組、処方の「候補を%s（%s を待つ間）：別の薬に替わらない。…」の組。
    - `web/src/labOrders/labFinalizeUnknown.test.tsx`（実装の試験。検査の指示の、結果が分からないまま窓を閉じた後）：「%s：その指示は読むだけのままで、確かめる操作が残り…」の組（応答がない・500・502・503・読めない 200）・「ほかの下書きは書けて、確定もできる。…」・「最初の確定が届いていた指示は、…」・「確かめ直しが %s：…分からないままにし、…」の組・「確かめ直しで、最初の確定がなかったと決まった（使えない検査がある）：…」・「確かめ直しで、別の画面で保存されていたと分かった…」。別の画面の保存に気づいたときに、知らせが見えてフォーカスがあり、書きかけがないのに「まだ保存されていません」と書かないこと：「#1464 …」の4つ（組を含む）。
    - `web/src/labOrders/labPanelLayout.acceptance.test.tsx`（受入。検査の面の作り直し。#821 の (2)）：衝突のときに切り替えるボタンと、確定できたか分からない知らせが、その下書きのカードだけに、前と同じ置き場で出て、どちらの入力も残る。「下書き2件の一方の保存が、別の画面の保存と衝突した：…」「確定できたか分からないまま窓を閉じた：…」。窓に出る患者・受付・中身を減らさないこと：「確定の窓：患者・受付…」。
    - 通し（1366×660・1366×768。本物のサーバーとブラウザ。画面を2つ開く）：`web/e2e/lab-confirm-conflict.e2e.ts`「HZ-186・UI-6-9 …：同じ医師の別の画面で検査の日を替えて保存した。…」（窓を開かずに止まり、知らせの全文が見え、サーバーに別の画面の内容が残る。切り替えた後は、その内容から続けて確定できる）。
    - 守りを1つずつ外すと試験が落ちることと、本物のブラウザとサーバーでの動き（検査の指示の待つ間と結果が分からない後、処方の薬の候補）は、実装の担当が確かめた（PR #1466 の本文）。
  - まだ確かめていないこと：
    - 待つ間に書けないこと・結果が分からない後・処方の薬の候補の、本物のブラウザでの確かめは一時的な通し試験で行ったもので、残していない。続けて流れる自動の通し試験があるのは、別の画面の保存（#1464）だけ。
    - 処方の訂正の下書きの薬の候補は、同じ部品を通るが試していない。処方の薬の候補の試験が照らすのは、欄の薬・窓の薬・確定に送る版までで、サーバーに残った版の薬の名前は照らしていない。
    - 処方で、確定できた後に一覧を読み直すまでに書いた変更は試していない。コードを読んだ範囲では、その間も欄は書け、書いた分は「もう保存できない下書き」として残る。
    - 応答がいつまでも来ないと、書けないままになる（時間切れがない。上の元の記録と同じ形で、本番前に決める）。
    - 結果が分からないまま窓を閉じた後に、診察画面を離れて開き直すと、［確定されたか確かめる］は残らない。開き直したときの一覧（下書きか確定か）で出る。
    - 書きかけのある検査の指示で確定へ進み、先の保存が別の画面の保存と衝突したとき（409）は、前から止まって知らせも出るが、面を知らせまで送らない。低い面では、知らせが見えないことがある（コードを読んだ判断。#1464 では直していない）。
- 患者の基本情報の訂正（#1486。UI-5-10 の(3)・UI-7-9、`patients-ui.md` 4.6節）：
  - 起こりうること（直す前の動き）：医事職員が［訂正の内容を確かめる］を押し、同じ患者を探す検索の応答を待つ間に氏名・カナ・生年月日・性別・理由を直す。直した値は確かめの窓にも送る中身にも入らず、訂正が受け付けられて欄が閉じると、知らせなく消える。
  - 害：職員は直ったと思い、誤った識別情報が今の版になる。ほかの職員がそれで患者を確かめる。
  - 対策：待つ間と確かめの窓が出ている間は、氏名・カナ・生年月日・理由の欄を読むだけにし、性別を選べなくする。待つ間は「同じ患者を探しています。終わるまで書き換えられません。」と出し、続けて押した分は何もしない。［やめる］は押せる。窓を閉じた後・検索が失敗した後・断られた後は、また書ける。
  - 確かめている試験：`web/src/patients/correctionConfirmWait.acceptance.test.tsx`（受入。偽のサーバー）の「REQ-208（#1486。受入条件2）…」（欄の値・確かめの窓・残った版が同じ）・「…もう一度押した」（窓も訂正も1つ）・「…また書ける（書けないままにしない）」・「…操作の順番を変えても成り立つこと」の「種 %i：…」（種 1486・14860）のまとまり。受入は、待つ間に書けて窓に反映される作りでも通るので、読むだけにすることは `correctionConfirmWait.impl.test.tsx`「待つ間は、確かめていることを文字で出し、どの欄も読むだけにする。…」が確かめる。本物のサーバーとブラウザは `web/e2e/correction-confirm-wait.e2e.ts`（1366×768・1920×1080。カナの欄に打っても入らず、2度押ししてもボタンが動かない）。待つ間の読むだけを外すと画面の試験が落ちることは、実装の担当が確かめた（PR #1503 の本文）。
  - まだ確かめていないこと：検索の応答がいつまでも来ないと、［やめる］で入力を捨てるまで書けない（時間切れがない）。

### HZ-187 確かめた下書きと違う下書きを破棄する（#1173）

- 起こりうること：同じ医師が、同じ受付を2つの画面で開いている。画面1で下書きに書き足し、［下書きを破棄する］を押して理由を書く。その間に画面2で同じ下書きを破棄（または確定）し、新しい下書きを書いて保存する。画面1の保存が断られて読み直しが入り、開いている下書きが画面2の新しい下書きに替わる。画面1の［破棄する］が、替わった後の下書きに向かう。
- 起こりうること（窓を開く前に替わる。#1201）：画面2が先に破棄して書き直していて、画面1は気づいていない。画面1で欄に書き足し、そのまま［下書きを破棄する］をマウスで押すと、押し始めたところで保存が送られて断られ、離すまでの間に欄が画面2の下書きに替わる。窓は替わった後の下書きを指して開き、最後まで進めると画面2の下書きが破棄される。窓に出る種類・版・保存の時刻（分まで）は同じことがあり、見分けられない。画面1の破棄が「破棄できた」と返り、続けて画面2の下書きが開いたときも、片付いていないように見えて、もう一度破棄しうる。
- 害：医師が見ていない所見・計画が、戻せない形で破棄される。画面には「破棄しました」とだけ出るので、失ったことに気づかない。破棄の理由にも、別の下書きについて書いた理由が残る。
- 対策（`record-corrections.md` 16.6、RC-2）：破棄の窓が、開いたときの下書きを持つ。送る直前に今の下書きと照らし、替わっていたら何も送らずに窓を閉じて、替わった理由と何も破棄していないことを知らせる。窓に書く下書きも、開いたときのもののままにする。サーバーは、同じ書き手が値をそろえて送った破棄を断らないので、守るのは画面だけである。
- 対策（窓を開く前。#1201。`record-corrections.md` 16.6）：押し始めたときに欄に出ていた下書きと、離したときの下書きが違えば、また2度押しの2回目なら、窓を開かない。替わった知らせに「今は別の訂正の下書き（第2版）を開いています」のように書き、「破棄しました」の知らせにも続ける。知らせの後に改めて押したときの窓には、先に見ていた下書きとは別の下書きだという注意を出す（文の書き出しは出さない。同じ書き出しの下書きを見分けられないため）。
- 確かめている試験：画面 `web/src/records/discardRewrite.impl.test.tsx` の「#1173 破棄の窓を開いた後に、開いている下書きが別のものに替わったとき（HZ-187）」のまとまり（別の画面での破棄・確定、残る下書きがある・ない、保存の応答が返る前・返った後の8通りと、替わったと数えない場合）／通し `web/e2e/record-discard-target.e2e.ts` の `HZ-187：別の画面で下書きを破棄して…`・`HZ-187：別の画面で下書きを確定して…`（保存の応答が届く前・届いた後。画面2の操作は API で行い、画面2の下書きがサーバーに残ることまで見る）。どちらも、直す前の画面で落ちることを確かめた。下書きが見つからず片付き方が分からないときに「別のものに替わりました」と書くこと（#1138）は、`web/src/records/draftNumbers.impl.test.tsx`「破棄の窓を開いている間に、下書きが見つからない（draft-not-found）と分かった：…」。
- 確かめている試験（窓を開く前。#1201）：
  - 画面 `web/src/records/discardSeenDraft.acceptance.test.tsx`（受入。33件）。押している間・2度押し「%s。マウスで押している間に替わった：…」の組、キーボード「%s。Tab で移ったところで替わった（チケットの順番）：…」の組、遅い・失敗する読み直し「保存が断られた後の読み直しが%s間に押した：…」の組、知らせの文「REQ-320・HZ-187：替わったことの知らせで、欄に出ているのが別の下書きだと分かる（#1201）」のまとまり、窓の見分け「REQ-320・HZ-187：破棄の窓で、どの下書きを破棄するのかが見分けられる（#1201）」のまとまり（S が同じで P だけが違う下書きを含む）、操作の順番の入れ替え（種 1201・187・20261226）。
  - 画面 `web/src/records/draftNumbers.impl.test.tsx` の「REQ-320・HZ-187：別の下書きに替わったことの知らせと、破棄の窓（#1201。…）」のまとまり（注意を出す・出さない分かれと、破棄の後のフォーカス）。
  - 通し `web/e2e/record-discard-target.e2e.ts`（1366×768）の `HZ-187：別の画面で下書きを破棄して書き直した。［下書きを破棄する］を${by}に欄が替わっても、…（#1201）` の2件（マウス・キーボード。画面2の下書きがサーバーに残ることまで見る）と、`欄を書いていて［下書きを破棄する］をマウスで押す：…`（替わっていないときは1回で開く）。
  - 押し始めとの照らし・2度押しの止め・窓の注意・破棄の後の知らせを1つずつ外すと、それぞれ画面の試験が落ちることを確かめた（外した所と落ちた試験は #1201 の実装の PR の本文）。
- 残る危険（#1201）：保存していない入力が残らない形で替わり、フォーカスが［下書きを破棄する］に残ったまま Enter を押すと、窓は開く。止めるのは窓の注意だけで、読まずに理由を書いて進めれば、別の下書きが破棄される。
- まだ確かめていないこと：書き直しの下書き・引用のある下書きで窓を開く前に替わる場面（同じ関数を通るが、試験は初版と訂正だけ）。残る下書きがない場合は、画面の試験だけで、本物のサーバーの通し試験にはしていない。栄養指導の記録・処方・検査の指示・追記の下書きの破棄が同じ形にならないかは、この行では確かめていない。

### HZ-188 測定の項目の名前が変わり、確定した過去の予診の値が別のものの値として読まれる（#1244）

- 起こりうること：管理者が「腹囲」を「腹囲（立位）」に、または「体重」を「腹囲」に変える。予診の版は項目の名前の写しを持たないので、確定した過去の予診が、訂正の前の版も含めて新しい名前で出る。理由も前の版も残らず、画面からは気づけない。標準の「体重」の種類の項目に「腹囲」と名付けると、入れた腹囲が、体重として血圧の組・管理栄養士の範囲・継続管理で扱われる。
- 害：医師が、測り方の違う値や別のものの値を、同じ項目の経過として読んで判断する。
- 対策（`preinterview.md` 17.2・17.3、ADR-0066）：項目の名前は作った後に変えない。API は 400 で断り、DB は所有者のトリガー（`ZR001`）で拒む。標準の種類の項目は、標準の名前でだけ作れる。見えない文字・行の区切りの入った名前は、足すときに断る。直すときは、項目を「使わない」にして新しい名前の項目を足す。
- 確かめている試験：`tests/Zero.Api.Tests/Records/Issue1244MeasurementItemNameTests.cs` の `PI20_*`・`PI21_*`・`PI24_*`（API）、`Issue1244MeasurementItemNameDatabaseTests.cs` の `PI22_*`（アプリの役割と所有者の UPDATE、名前を変えたことのある項目と予診の入った DB への移行）、`tests/Zero.Api.Tests/Documents/Issue1244PastNameDisplayTests.cs` の `PI23_*`（受付ごとの読み・版の一覧の全部の版・時系列・引用の候補・文書の候補で、記録した時の名前のまま。取消した予診と、乱数で並べた操作（種 1244・12440）を含む）。画面（#531）は名前の欄も［標準の名前に戻す］も置かず、読んだ名前をそのまま送る：測定設定受入「V-MS-4：名前は変えられず、保存では読んだ名前をそのまま送る（HZ-188）」の組。
- まだ確かめていないこと：#1244 の前に名前を変えた項目の過去の版は、今の名前のまま出る（残る危険。架空のデータだけ）。標準と違う名前になっている標準の項目は、画面で2段目に「予診の画面での名前：…」と出るが、片付けるかどうかは管理者に任せる（足し直しの道は 15.8・15.9）。

### HZ-189 同じに見える名前の測定の項目が2つ並び、値を別の欄に入れる・どちらの値か読み違える（#1244）

- 起こりうること：管理者が、使っている「腹囲」と全角・半角や空白、画面に出ない文字だけが違う名前の項目を足す、または使わなくした項目を「使う」に戻す。予診の画面に同じに見える欄が2つ並び、看護師が前と違う方に入れる。独自の「体重」に入れた値は、標準の体重として扱われない。
- 害：経過が2つに分かれ、医師が値の抜け・古い値で判断する。どちらの項目の値かを読み分けられない。
- 対策（`preinterview.md` 17.4）：足すときと「使う」に戻すときに、使っている項目の名前と標準の7つの名前に、同じに見える名前（NFKC・空白・見えない文字・大文字小文字の違いを除いて同じ）なら 409 で断る。#1244 の前に標準と違う名前にした標準の項目も、「使う」に戻すときに照らす。同時の2人は、医療機関ごとのロックで1件ずつにする。
- 確かめている試験：`Issue1244MeasurementItemNameTests` の `PI25_*`（同時の2人は、足す・戻すの4組）、`tests/Zero.Api.Tests/Records/Issue1244DecidedInImplementationTests.cs` の `PI25_HZ189_*`（画面に出ない文字、標準と違う名前の標準の項目、409 の相手）。画面（#531）は、送る前に名前の欄・状態の欄の下で止める：測定設定受入「V-MS-4：「使う」に戻すとき、同じ名前の項目を使っていれば止まる（17.4。HZ-189）」の組・「入力が不正（15.8・15.9）：…」の足す側。戻せない理由の案内が、従えば通るものだけであること：測定設定実装「REQ-106・#531（17.4、HZ-189）：…」の2件。応答が届かない足す操作で2つにしないこと：測定設定受入「V-MS-6（足す：応答がない）：…」の組、通し（測定設定）「V-MS-6（足す。本物のサーバー）・HZ-189：…」。
- まだ確かめていないこと（残る危険）：
  - 「腹囲」と「おなか回り」のような言い換え、見た目が似た別の文字（キリル文字の「О」、片仮名の「カ」と漢字の「力」）は止められない。
  - 既に並んでいる同じ名前の項目は、管理者が片方を使わなくするまで残る。
  - 標準の項目を足す・「使う」に戻すときは、標準の名前なら照らさない。#1244 の前からある独自の「体重」を使ったまま標準の「体重」を足すと、同じ名前の欄が新しく2つ並ぶ。

### HZ-190 測定の項目を足し直した後、前の項目の値を見落とす、または文書に古い値だけが候補に出る（#1244）

- 起こりうること：名前や単位の誤りを直すために、管理者が項目を「使わない」にして新しい項目を足す。経過が2つの項目に分かれ、医師が前の値に気づかない。文書の様式の欄は前の項目を指したままなので、新しい値が候補に出ず、前の項目の古い値だけが出る。新しい項目には入力の確かめの範囲がなく、桁の打ち間違いに確かめが出ない（HZ-132）。
- 害：経過の変化を見落とす。古い値が今の値として患者や紹介先に渡る。
- 対策（`preinterview.md` 17.1、`documents.md` 6節）：前の値は、前の名前と測った日時で読める。文書の候補には測った日付が出て、値は医師が選ぶ。
- 確かめている試験：`Issue1244PastNameDisplayTests` の `PI23_past_versions_keep_the_name_in_every_reading_after_a_refused_rename_and_a_remade_item`（足し直した後も、前の値が前の名前で読める所だけ）。同じ試験は、足し直した後の様式の欄の候補に前の項目の値だけが出ること（この危険があること）も示している。
- まだ確かめていないこと：文書の候補に測った日付が出ることを、足し直した項目で確かめる試験はない。管理者が様式の結び直し・範囲の入れ直しを忘れることは止められない（残る危険）。設定の画面（#531）は、「使わない」にするときに様式の結び直しが要ることを、足した後に範囲がまだないこと・前の範囲が引き継がれないことを知らせる（測定設定受入「「%s」を使わないにするとき、文書の様式の結び直しが要ることも出す…」・「使わない項目と同じ名前は足せる（作り直し）。…」、測定設定実装「標準の項目が違う名前になっていて、…」）。どの様式が前の項目を指しているかは出さない。
- 確かめている試験（文書の設定の画面（#550 の E2c。略号 Templates・Handover は `web/src/documents/documentSettings<略号>.acceptance.test.tsx`、Screen は `documentSettingsScreen.test.tsx`、通しは `web/e2e/document-settings.e2e.ts`））：様式の欄が使わない予診の項目を指していれば、そうと分かり、新しくは選べない。Templates「予診の項目：使っている項目だけを選べ…」。測定の項目の設定の側からは、どの様式が指しているかは分からないまま（残る危険）。

### HZ-191 見ていない確定の窓で確定する（ほかの窓・離れる操作と、保存を待って開く確定の窓が重なる。#1296）

- 起こりうること：医師が確定へ進む操作を押すと、画面は先に下書きを保存し、その応答が返ってから確定の窓を開く。応答を待つ間に、医師が受付一覧・別の患者・ログアウトを押して離れる前の確かめが出る、または破棄の窓を開く。直す前は、応答が返った時点で確定の窓も重なって開き、フォーカスが後ろの確定の窓へ移りえた。手前の窓に答えるつもりの Enter やクリックが、見ていない［確定する］に当たる。離れる前の確かめに答えた後、次の患者を読み込む間に、前の患者の確定の窓が開くこともあった。
- 害：医師が内容を確かめていない記録・追記が確定され、ほかの職員がそれを確かめた記録として読む。確定した版は消せず、訂正・取消で直すしかない。次の患者を開いたつもりで、前の患者の記録を確定しうる。
- 起こりうること（処方・検査の指示・栄養指導の依頼・文書。#1322）：処方・検査の指示・栄養指導の依頼は、保存に加えて一覧の読み直しも待つので、同じことが両方の間に起きる。応答を待つ間に指示の別のタブへ移ると、隠れた面の中に見えない確定の窓が開く。文書は、離れる操作を先に押した場合と、確定の準備の間に「開く理由」の窓が出た場合に起きる。保存を待って開く栄養指導の記録の破棄の窓も重なる。どれも、直す前の画面で受入テストが落ちて、起きることを確かめた（PR #1371 の本文）。
- 害（同）：確かめていない処方・検査の指示・依頼・文書が確定される。別の患者を開いたつもりで、前の患者のものを確定しうる。
- 起こりうること・害（窓を開かずに終わったとき。PR #1344 の臨床安全 S1）：窓を開かないだけだと、医師は押したことで確定したと思い込み、記録・処方・指示が下書きのまま残って、薬や検査が出ない。
- HZ-186 との違い：HZ-186 は窓に出た内容と確定される内容の食い違い、この行は窓そのものを見ていないこと。
- 対策（診察の記録と追記（それぞれの訂正を含む）、処方・検査の指示・栄養指導の依頼・文書の確定、処方の［取消にする］、栄養指導の記録の破棄。`ui-guidelines.md` UI-5-11。`web/src/shell/leaving.ts`）：窓を開く直前に確かめ、次のどれかなら窓を開かない。後から開き直しもせず、欄を書ける形に戻し、職員がもう一度押す。
  - ほかの窓が出ている。
  - 確定へ進む操作を押した後に、画面を離れる操作（画面の移動・別の患者・ログアウト・文書を書く画面）があった。離れるのをやめた後も開かない。
  - 離れる操作の応答（離れる前の保存・移る先の読み出し・ログアウト）を待っている。離れる前の保存は、診察画面・文書を書く画面・栄養指導の記録のどれも数える（#1322）。
  - 画面が消えた。
  - 窓を描く面が、別のタブへ移って隠れている（処方・検査の指示・栄養指導の依頼。#1322）。
- 対策（同。窓どうし）：窓は開くと同時に描き、続けて届いたほかの応答の判定から見えるようにする。診察画面の［状態を戻す］も保存を待ってから窓を開くので、同じ判定を通す。
- 対策（離れる前の確かめ自身。#1322）：離れる前の保存を待った後に出す確かめは、ほかの窓が出ていれば重ねず、今の画面に残る。ほかの窓が出ている間に保存の失敗などの知らせが出ても、フォーカスを窓の後ろへ移さない。
- 対策（窓を開かずに終わったことを知らせる。#1322）：「確定へ進んでいません。確定するときは、もう一度［（押したボタンの名前）］を押してください。」を、確定の窓を開かなかった画面に注意の形で出す（処方の取消は「取消へ進んでいません。…」。栄養指導の記録の破棄には出ない）。処方（確定と取消）と検査の指示では、押したボタンのあるカードの中の、ボタンの行のすぐ上に出し、どの指示のことかを取り違えないようにする（UI-6-2）。処方・検査の指示・栄養指導の依頼・追記では、知らせが見えるようになった時点で、面をそこまで1回送る（別のタブにいたら、戻ったとき）。押すボタンの行も一緒に見せ、両方が入らない低い面では知らせを優先し、面が知らせより低ければ1行目に合わせる（UI-6-9）。前の確定の結果が分からない下書きでも事実と合うように、「確定していません」とは書かない。フォーカスが失われていれば画面の中に戻し、職員が移した先からは奪わない。
- 確かめている試験（診察の記録と追記。#1296。画面。偽のサーバー。すぐ消えた窓も数える）：
  - 追記（過去の記録の画面と診察画面の両方。確定重なり受入「#1296 %s の追記の確定：…」のまとまり）：離れる前の確かめが出ている「$name：保存が終わっても確定の窓を開かず、離れる前の確かめだけが出たまま。…」（新しい追記・追記の訂正と、別の画面・別の患者・ログアウトの組。残って押し直すと、保存した内容の窓が開いて確定できることまで）／次の患者に移る「離れる前の確かめで［入力を捨てて移る］を押し、別の患者の画面に替わった後に…」・「$name：…移った先の患者を読む間に保存が終わった：…」／ログアウト「$name：…［入力を捨ててログアウトする］を押し、…」／破棄の窓「保存を待つ間に、別の追記の破棄の窓を開いた：…」。
  - 診察の記録（下書きと訂正の下書き。確定重なり受入「#1296 診察の記録の確定（%s）：…」のまとまり）：「$how（追記の書きかけが残るので、離れる前の確かめが出る）：…」・「別の患者を開く（残る入力がないので、保存できたら確かめずに移る）：…」・「保存を待つ間に［状態を戻す］を押した…」（どちらの窓が開くかは決めず、1つしか出ないことを見る）・「保存を待つ間に、追記の破棄の窓を開いた：…」。
  - 記録と追記の両方で確定へ進む：確定重なり受入「%s：先に開いた確定の窓だけが出たままで、後の保存が終わっても2つ目を重ねない」。追記どうし：確定重なり実装「2つの追記で確定へ進み、保存の応答が同時に届いた：…」。
  - 離れる前の確かめが出ない離れ方・離れる操作を先に押した場合（確定重なり実装）：文書を書く画面「確定へ進んだ後に［療養計画書を作る］を押した：…」・「［療養計画書を作る］を先に押し、…」、ログアウト「%s：ログアウトの応答を待つ間に確定の窓を開かない。…」の組・「ログアウトの応答を待つ間に［確定へ進む］を押した：…」、別の患者「別の患者を開く途中（読み出しを待つ間）に［確定へ進む］を押した：…」、引用だけの追記「引用だけがあり書き足しのない追記（離れる前の確かめが出ない）で、…」（離れる操作の印は試験が動かす）。離れるのをやめた後「離れる前の確かめで［この画面に残る］を押した後に保存が終わった：…」。
  - 判定と印を1つずつ外すと、それぞれ試験が落ちることを、実装の担当が確かめた（外した所と落ちた件数は PR #1344 の本文）。「画面が消えた」だけを外した確かめは、そこにない。
- 確かめている試験（処方・検査の指示・栄養指導の依頼・文書・栄養指導の記録。#1322。同）：
  - 処方・検査の指示・栄養指導の依頼の3つとも（指示重なり受入）：
    - 離れる前の確かめ：「$name（追記の書きかけが残るので確かめが出る）：確定の窓を開かず、…」（保存・読み直しのそれぞれの間と、別の画面・別の患者・ログアウトの組。残って押し直すと、その患者・受付・版で1回だけ確定できることまで）・「離れる操作の間に保存が失敗した（500）：…」。
    - 前の患者の窓：「%sを待つ間に別の患者を開いた（残る入力がないので、確かめずに移る）：…」・「離れる操作の後に確定へ進んだ（…）：…」・「別の患者の読みに失敗して、前の患者の画面に残った：…」・「離れる前の確かめで［入力を捨てて移る］を押し、…」・「ログアウトの応答を待つ間に読み直しが終わった：…」。
    - 同じ画面のほかの窓：「%sを待つ間に、追記の破棄の窓を開いた：…」・「読み直しを待つ間に、同じ面の確定したものの［取消にする］の窓を開いた：…」・「［内容を確かめて確定する］を続けて2度押した：…」。検査の指示だけは、その下書き自身の破棄の窓「%sを待つ間：確定の窓を重ねず、破棄の窓だけが残る。…」（#1460 で待つ間は［下書きを破棄する］を押せなくしたので、今この試験が確かめているのは、確定の窓だけが開くこと。押しても破棄の窓が開かないことは HZ-186 の「待つ間は、下書きを破棄できない…」）。
    - 2つの操作を続けた：「$name：窓は1つだけで、見える所に出て、…」・「$from の確定を待つ間に、$to のタブへ移った：…」・「追記の確定と $name の確定：…」・「$name の確定と、保存を待ってから開く［状態を戻す］：…」。
    - 開けなくなっていないこと：「ほかの窓がなく、離れてもいない：今までどおり、…」、処方の「理由を選ぶ間は確定の窓を重ねず、選んだ後に確定の窓が1回だけ開いて、確定できる」。
    - 操作の順番を入れ替えた「種 %i」（種 1322・13221・13222。窓は同時に1つまでで、押したものだけが確定する）。
  - 離れる操作の保存を待つ間に確定へ進んだ順番（3つとも。指示重なり実装）：「保存が終わって別の患者へ移る：…」・「保存が終わって離れる前の確かめが出る：…」。
  - 処方の［取消にする］（指示重なり実装）：「%sが出た：取消の窓を重ねない。…」・「別の患者を読む間に読み直しが終わった：前の患者の取消の窓を開かない」・「ほかの窓がなく、離れてもいない：今までどおり取消の窓が1つだけ開く」。
  - 文書（文書重なり受入）：「%s（別の患者を開く）：…」・「%s（ログアウト）：…」・「別の患者を読む間に［内容を確かめて確定する］を押した：…」・「$name：確定の窓を重ねず、離れる前の確かめだけが出る。…」・開く理由の窓「差し込む値の候補の読みが理由を求めて窓を出した後に、…」と「確定の準備の読み直しそのものが理由を求めた：…」・「続けて2度押しても、確定の窓は1つだけ開き、…」。
  - 栄養指導の記録（指導重なり受入）：破棄の窓「%s（別の患者を開く）：…」・「$how（$to）が、保存に失敗した：…」・「ログアウトの応答を待つ間は、破棄の窓を開かない。…」・「ほかの窓がなく、離れてもいない：…」。確定の窓は保存を待たずに開くので重ならないことは「保存していない・保存中は［内容を確かめて確定する］を押せず、…」・「保存を待って離れる途中に押しても、確定の窓は開かない。…」。
  - 離れる前の確かめ自身：離れる重なり受入「$name の保存を待って離れる途中に、追記の破棄の窓を開いた：…」（3つの指示）、文書重なり受入「離れる前の保存を待つ間に、［下書きを破棄する］の窓を開いた：…」。フォーカス：指示重なり受入「待つ間に職員がフォーカスを移した欄（追記の所見）から、奪わない」、離れる重なり受入「［入力を捨ててログアウトする］の応答を待つ間に保存が終わり、…」・「確定の窓を開かずに終わったとき、待つ間に職員がフォーカスを移した所から、…」。
  - 知らせ（指示重なり実装）：3つの指示の「$name：面の中に「確定へ進んでいません」と出し、もう一度押すと消える」・「$name：別のタブへ移っている間に終わったら、…」・「$name：離れる前の確かめが出ている間に終わったら、…」・「$name：同じ面の欄を書いている間は、…」・「$name：窓が開いたときは出さない（…）」、「$name：知らせは、その下書きのカードの中（…）に出す。…」（処方・検査の指示）、「知らせが%s：押すボタンの行を先に、知らせを後に送り…」の組（面に入る高さ・面より高い）、「追記：カードの中に、このカードのボタンの名前で出す。…」。処方の取消の知らせと、それが取消を押した処方のカードの中に出ることは、上の「%sが出た：取消の窓を重ねない。…」の中で見ている。
  - 知らせ（ほか）：処方の下書きが2つあるとき `web/src/prescriptions/prescriptionCorrections.impl.test.tsx`「下書きが2つある：%sを押したら、知らせはその下書きのカードの中…」の組（版1・訂正）。診察の記録は確定重なり実装「%s：ログアウトの応答を待つ間に確定の窓を開かない。…」の組の中。文書は文書重なり実装「HZ-191 離れる前の確かめが出て、この画面に残った：…」・「HZ-191 確定の準備の間に、開く理由の窓が出た：…」。知らせの場所・送り方・文書と診察の記録の知らせを直す前の形に戻すと、11件が落ちることを、実装の担当が確かめた（PR #1447 の本文）。
  - 本物のブラウザの配置（通し（確定の知らせ））：「HZ-191・UI-6-2 …：待つ間に別のタブへ移って戻ると、「確定へ進んでいません」の全文が見える…」（1366×660・1366×768・1920×1080。処方・検査の指示・栄養指導の依頼）・「HZ-191・UI-6-9 …：「診察終了」から戻した氏名の長い患者（面が低い）で、…」（1366×660・1366×768）。
  - 守りを18か所で1つずつ外すと、15か所で試験が落ちることを、実装の担当が確かめた（知らせを見える位置へ送る直しより前の版）。落ちなかった3か所は、文書と栄養指導の記録の「離れる保存を待っている間」の印と、処方のフォーカスの守りで、同じ場面をほかの守りが先に止めるためとみている（PR #1447 の本文）。
- 患者の基本情報の訂正の確かめの窓（#1486。確定の窓と同じ判定を使う）：
  - 起こりうること・害：確かめの準備の検索を待つ間に、印を付ける窓や離れる前の確かめが出ていると、応答が届いた時点で確かめの窓が重なり、手前の窓に答えるつもりの操作が、見ていない［訂正する］に当たりうる。
  - 対策：ほかの窓が出ている・画面を離れようとした・読み直しで今の版が替わった、のどれかなら窓を開かず、後から開き直しもしない。「訂正の確かめへ進んでいません。訂正するときは、もう一度［訂正の内容を確かめる］を押してください。」と注意の形で出し、窓が開くまで残す。
  - 確かめている試験：`web/src/patients/correctionConfirmWait.impl.test.tsx`「HZ-191・UI-5-11（#1486）…」の3件（印を付ける窓・離れる前の確かめ・別の職員が直した版に替わった）。通し `web/e2e/correction-confirm-wait.e2e.ts`（1366×768・1920×1080）は、印を付ける窓の場面で、窓が1つで知らせが見えることを確かめる。ほかの窓・離れる操作を見る判定、今の版の判定を外すと画面の試験が落ちることは、実装の担当が確かめた（PR #1503 の本文）。
  - まだ確かめていないこと：［印を外す］・［食い違いを確かめたと記録する］の窓を開いた場合と、ログアウトや別の患者の読み出しを待つ間に応答が届く場合の試験はない。離れる前の確かめが出る場面の通し試験はない。
- 残る危険（#1322）：
  - 処方・検査の指示・栄養指導の依頼の確定を待つ間に別のタブへ移ると、そのタブに戻るまで「確定へ進んでいません」が見えない。別の画面・別の患者へ移ると、画面が消えるので知らせは出ない。押したことで確定したと思い込みうる（中身は下書きとして残る）。同じ面の欄を書いている間は面を送らないので、知らせが面の外に隠れたままのことがある。
  - 栄養指導の記録の破棄の窓を開かずに終わっても、知らせが出ない（下書きは残る）。
  - 離れる前の確かめを、ほかの窓に重ねずに終えたときも、知らせが出ない。画面は移らず、職員はもう一度押す。
- まだ確かめていないこと：
  - 待つ間に破棄などの窓を開き、保存が終わる前に閉じた場面。離れる操作がなければ確定の窓は開く作りで、試験はない。
  - 自動の通し試験（本物のサーバーとブラウザ）は、処方・検査の指示・栄養指導の依頼で、別のタブへ移った・離れる前の確かめが出た、の2つの場面だけである。診察の記録と追記（#1296）は、実装の担当が、応答を遅らせた本物のブラウザで3つの場面（［状態を戻す］、文書を書く画面へ移る、追記から受付一覧へ移る。PR #1344 の本文）を手で確かめただけである。別の患者への移動・文書・栄養指導の記録・処方の取消は、画面の試験だけである。
  - 1366×660 の処方・検査の指示では、知らせの全文と一緒に見えるのは、押すボタンの半分ほどである（面が約118px で両方は入らない）。1920×1080 の処方では、［内容を確かめて確定する］が、知らせの有無によらず面の右端の外にあり、横に送らないと見えない（薬の表が列より広い。画面の作りの問題で、直していない）。
  - 読み出し・検索を待って確かめの窓を開く画面のうち、問診で窓が重なるか。保存を待つ窓ではないので、#1322 の対象の外とした（患者の基本情報の訂正は、上の #1486 の項目）。

### HZ-192 欄の Enter で、入れ終えていない予診が記録される（#1362）

- 起こりうること：看護師・管理栄養士が、次の欄へ進むつもりで測定の欄の Enter を押す。打ちかけの値や、一部の項目だけの予診が記録され、受付が「予診済み」に進みうる。
- 害：医師が、打ちかけの値を測った値として読む。または、残りの測定や聞き取りがないまま、予診が終わったと見て診察を始める。
- 対策：欄の Enter と `form` の送信からは記録しない。記録は帯の［予診を記録する］を押したときだけ（UI-7-5、`preinterview.md` 15.14）。
- 確かめている試験：予診記録受入「#1362 受入条件1（UI-7-5・HZ-192）：…」のまとまりの3件（測定の7つの欄と測った日時、項目のない医療機関の `form` の送信、送っている間と結果が分からない間）、通し（予診の記録）「#1362 受入条件1・UI-7-5・HZ-192（…）：…」（看護師。実際の Enter で、サーバーの件数まで）、`web/e2e/preinterview-dietitian-visits.e2e.ts`「V-PI-17（HZ-131。同じ患者の本日の受付が2つ）：…」（管理栄養士。体重の欄の Enter で記録されない）。テンプレートの窓の数値の欄の Enter で予診が送られないことは `web/e2e/preinterview-templates.e2e.ts`「REQ-304・#993 の TV-9(3)・TV-13・TV-14：…」。
- まだ確かめていないこと：［予診を記録する］にフォーカスがあるときの Enter では記録される（意図した操作）。入れ忘れた項目があっても、ボタンを押せば記録され、知らせは出ない（残る危険）。

### HZ-193 今日の受付があることに気づかず、別の診療科で2つ目の受付を作る（#1302）

- 起こりうること：医事職員・看護師が、今日 糖尿病内科で受付済みの患者を F2（患者を探す）や予約一覧から開き、まだ受け付けていないと読んで、内科で受け付ける。同じ診療科ならサーバーが 409 `same-day-encounter-exists` で止めるが、診療科が違えば正しい受付でもありうるので止めない（REQ-103 の4）。#1302 の前は、「本日」の札に予約だけが出て、受付があることはどこにも出なかった（#1359 の A-1）。
- 害：予診・記録・会計が2つの受付に分かれる。医師が片方だけを開き、もう片方に書かれた予診・記録に気づかずに判断する。来院が2件送られうる（二重の送信を止める鍵に診療科が入っているため。HZ-107）。
- 対策（`patient-today-encounters.md` 7.2・7.3・9.3〜9.5）：
  - 「本日」の札に、本日の受付の有無と、受付ごとの時刻・診療科・担当医・状態を出す。受付があれば、［受付する］を［受付をもう1つ作る］に替え、主な操作の形（青）にしない。
  - 読み込み中・読めなかったときも青にせず、「受付はありません」と読める文を出さない。
  - 受付の段を開いたときと、同じ診療科の 409 の後に読み直し、取消でない受付をすべて段の中に出す。予約一覧から段が開いた状態で始まる道では、この知らせだけが守りになる。
  - 確かめ終わるまで送れない（最長10秒。過ぎたら、読めなかったと出して送れる）。知らせが出た・替わった直後の1秒は、マウスもキーボードも受けない。
  - 1秒を過ぎていても、知らせの全体が見えていない間の押しは受けず、知らせを見える所へ出してフォーカスを移し、そこから1秒を数える。段が長い患者（同一人物の疑いの印、同じ読み）では、知らせが画面の下に切れたまま、欄の Enter で送れたため（PR #1425 の画面の確認の U1）。
  - 送信中と結果が分からない間は、知らせを替えない（いま送った受付を、既にある受付と読ませないため）。
- 確かめている試験：
  - 札：本日受付受入「TE-11：…」・「TE-13（「本日」の札）：…」の組・「TE-13（札の読み込み中）：…」・「TE-14：…」・「TE-25：…」。
  - 段：本日受付受入「TE-13」の段の組・「TE-17（…）：…」・「TE-18：…」（予約一覧から始まる道。受付1件と2件）・「TE-19：…」・「TE-20（…）：…」（取消を除く）・「TE-30：…」・「TE-33：…」（409 の後の読み直し）。
  - 直後の押し：本日受付受入「TE-32：…」、本日受付実装「409 の後の読み直しで知らせが出た直後の%sは送らず、…」（マウス・欄の Enter・ボタンのキーボードの押し）・「409 の後の読み直しも読めなければ、…」・「受付の選択肢が後から届いて段が出たときは、…」。
  - 見えていない間の押し：通し（本日受付）「#1302・PT-V9・HZ-193：…」の2件（受付がある・読めなかった。1366×660、欄の Enter）、本日受付実装「予約一覧から開いた段で、「%s」の知らせが画面の下に切れている間の%sは送らず、…」の6件・「一度見える所へ出した後に、読み直して知らせが替わったら、…」・「知らせの全体が見えていれば、1秒を過ぎた最初の押しで送る（余計に止めない）」。
  - 見え方（通し（本日受付））：「#1302・PT-V2・…」（受付2件と予約2件が、開いた直後に送らずに見える）・「#1302・PT-V4・…」（段の知らせの全文が見える）。
  - サーバー：本日受付API `TE2_two_departments_come_back_in_order_of_acceptance_with_their_own_department_and_physician`・`TE3_another_patients_encounter_and_the_same_patients_yesterday_encounter_are_not_mixed_in`・`TE10_at_the_tokyo_midnight_boundary_only_encounters_of_the_tokyo_today_come_back`。
- 残る危険（同 8節）：
  - 段を開いて読んだ後、送るまでの間に、別の職員が別の診療科で受け付けると、2つ目ができる。受付一覧に2行出る。
  - 同じ人が2つの患者IDを持つとき、もう一方のIDの受付は出ない（HZ-004）。
  - 予約から受け付けて 409 `appointment-already-arrived`（別の職員が同じ予約で先に受け付けた）を受けた後は、本日の受付を読み直さない（PR #1425 の臨床安全の S1。まだ直していない）。段に出るのは「この予約は、既に受け付けられています。」だけで、「本日の受付があります」の知らせは出ない。札から開いた段では、そのまま「予約なしで受け付ける」と別の診療科を選んで送ると、注意のないまま2つ目ができる。［やめる］で札に戻ると、「本日の受付はありません。」と［この予約で受け付ける］の付いた行が残る（段を開き直せば読み直し、知らせが出る）。
  - 予約一覧から受け付けた後、札から受付を開き、左の列の［基本情報］で戻ると、使い終わった予約の受付の段が、欄が空のまま、また開く（PR #1425 のコードの R1。#1302 の前からある形で、まだ直していない）。本日の受付の表が隠れ、まだ受け付けていないように見える。段に本日の受付の知らせが出て、同じ予約で送ってもサーバーが 409 `appointment-already-arrived` で止める。
  - 知らせを読まずに1秒を過ぎてから押す、または診療科を選び間違えると、2つ目ができる。その受付に予診などを書いた後は、先にそれを取り消さないと受付を取り消せない。
  - 出ている受付が、別の人を取り違えて作ったものかもしれない（HZ-108）。
- まだ確かめていないこと：1366×660 で409 の理由の欄も出て段が最も長いとき、送信のボタンの位置で受付の行も見えるか（PT-V5。画面の確認で見る）。読み上げソフトで知らせがどう読まれるか。

### HZ-194 日付・時刻の欄で、月と日、午前と午後を取り違えて記録する（#777）

- 起こりうること：端末の表示言語が日本語でないと、ブラウザの日付・時刻の部品は「mm/dd/yyyy」「AM/PM」の形になる。日本の書き方のつもりで入れて、月と日、午前と午後が入れ替わる。
- 害：測った日時・診療の日時・病名の開始日などが、違う日時で残る。値の前後や経過を読み違える。
- 対策：日付・時刻の欄は、ブラウザの部品を使わない文字の欄にし、日付は `YYYY/MM/DD`、時刻は24時間制の `HH:MM` で受ける（VD-5-9・UW-4-7）。形は入れる前から欄の下に出す。読めない字は、推し量って埋めず、送らずに誤りを出す（絞り込みでは「条件なし」として当てない）。直した画面：予診の「測った日」「時刻」、過去の記録の診療の日（#777 の1本目）、診察画面の「診療の日」「時刻」、病名の開始日と転帰日、検査の指示の「検査の日付」、結果への対応の「連絡した日」「伝えた日」「説明した日」と「時刻」（#777 の2本目）。診察画面は、日付から時刻へ移った時点では保存しない（新しい日付と古い時刻の組を残さない）。読めない日時のまま確定・保存を押すと、違う欄へ移る。検査の指示は、読めない日付の間は保存を送らない（日付のない中身で、前に保存した日付を消さない）。
- 確かめている試験：`web/src/ui/DateField.test.tsx`（受ける形・受けない形、誤りを出す時）、`web/src/records/preinterviewPanel.test.tsx`「#777：%s して送ると、…」、`web/src/records/history.test.tsx`「#777・UW-4-7：診療の日は文字の欄で、…」、`web/e2e/date-fields.e2e.ts`（表示言語 en-US・時間帯 New York の端末で、予診・過去の記録・診察画面・病名）、`web/src/records/examSaveNotice.impl.test.tsx`「#777：診療の日時は日付と時刻の2つの欄…」、`web/src/diseases/diseases.test.tsx`「#777：開始日・転帰日は文字の欄…」、`web/src/labOrders/labOrders.test.tsx`「#777：検査の日付は文字の欄…」、`web/src/labFollowUps/LabFollowUpDetail.test.tsx`「#777：連絡の試みの日付と時刻は文字の欄…」。
- まだ確かめていないこと：検査の指示の「検査の日付」、結果への対応の「連絡した日」「伝えた日」「説明した日」と「時刻」を、表示言語が日本語でない端末のブラウザで打つ流れ（画面の試験と、ja-JP の通し試験まで）。
- 残る危険：形が正しければ、違う日付（打ち間違い）はそのまま記録される。診察画面の3秒の自動の保存は、欄の中で打つ手が3秒止まったときに、その時点で読める日付（打ちかけの「2026/12/1」など）を保存して欄を閉じる（受付の日と違えば、要対応の注意が出て確定できない）。

### HZ-195 前回でない処方・記録を、前回のものと読む（#1364）

- 起こりうること：前回の受診で薬をやめた・記録が取消された・下書きのままなのに、参照の面に出たそれより前の処方を、前回の処方と読む。記録は残り、処方だけが取消された受診（手書きの処方箋で渡した）で、変えた後の薬を飲んでいるのに、その前の薬・量を続ける。
- 害：やめた薬・変える前の量を処方する。
- 対策（`record-history.md` 6.2・6.5・7.4）：どれが前回かはサーバーが決め、前回の受診の日のものでなければ見出しを「前回より前（日付）」にする。前回の受診に確定したものがない・取消や下書きが別にあることを、記録と処方で別々に、受付ごとに文で出す（取消・下書きがあれば注意の形）。間に飛ばした受診の数も出す。版の一覧に「今の処方」と書かない。
- 確かめている試験：前回API `PV12_*`・`PV13_*`・`PV14_PV27_*`・`PV27_*`・`PV28_*`（読みの途中に確定が入っても「なし」と返さない）／前回受入「…PV-3・HZ-139：前回の受診に確定した処方・記録がないときの文が…」の全部・「PV-26：…」の2つ／前回実装「c：確定したものがある受付に、下書きもある…」・「前回の受診に両方なく、処方はそれより前にもない…」
- まだ確かめていないこと：文が出ていても読み飛ばされることは残る。取消した処方の中身はここに出さないので、何が取消されたかは［過去の記録］で見る。

### HZ-196 同じ日の別の科の処方に気づかず、同じ薬・同じ種類の薬を重ねて出す（#1364）

- 起こりうること：先に受け付けた受付を後から診る医師が、後の受付で済んだ処方（または、先の受付で書きかけの処方）を知らずに、同じ薬・同じ種類の薬を出す。
- 害：同じ薬を二重に飲む（低血糖など）。
- 対策（`record-history.md` 6.2・6.6 の13）：この受付より後の受付があれば、「本日と前回」「前回まで」の両方のタブに注意を出す（中身は出さず［過去の記録］へ案内する）。先の受付は「本日 先の受付」として中身・取消の件数・下書きの書き手を出す。
- 確かめている試験：前回API `PV20_*`・`PV2_*`／前回受入「PV-20・HZ-142：この受付より後の受付があれば、2つのタブの両方に注意が出る」の3つ・「同じ日の先の受付は「本日」の組に…」・PV-3 の本日の先の受付の場面／通し（前回）「PV-20（通し試験の分）…」（1366×660 で注意の全文が送らずに見える）・「PV-1（同じ日の先の受付の記録だけ…）・PV-20…」（本物のサーバー）
- **残る危険**：注意は、診察画面を開いたとき・［前回まで］を開いたとき・［読み直す］を押したときの読みで決まる。**診察画面を開いた後にできた受付と、開いた後に確定した処方・記録は、読み直すまで出ない**（自動では読み直さない。1回ごとに閲覧の記録が残るため）。画面には「10:14 時点の内容」と出すが、古いことに気づかせる知らせはない。注意は受付があることだけを言い、処方が済んでいるかは言わない（PR #1396 の臨床安全 R2）。同じ薬・同じ種類の薬が重なったことを、確定のときに調べる仕組みはない。

### HZ-197 訂正した処方を、別の日の処方と読む（#1364）

- 起こりうること：訂正の確定の日が見出しに出て、前回の処方を本日のもの、または別の受診のものと読む。
- 害：今日もう処方したと思って出さない、または古い処方を直近のものとして続ける。
- 対策（`record-history.md` 6.1・6.2・7.2）：見出し・並び・前回の決め方は、どれも受付の診療日で決める。確定の日時は「確定：」の後にだけ出す（過去の記録と写す元の一覧は #1397。HZ-113）。
- 確かめている試験：前回API `PV1_*`（今日訂正して確定した前回の処方が、元の受付の日のまま）／前回受入「訂正して今日確定した処方も、見出しは受付の日…」／前回実装「PV-1（受入テストの1件目と同じ流れ）…」
- 一度だけ確かめたこと（PR #1459 の動作確認）：前の日の受付の処方を本日訂正する流れを、本物のサーバーと画面で通した。前の日の受付は API から作れないので、API で作った受付・確定の日時を手元の使い捨ての DB の中で過去へずらし、その後の訂正と読みは本物の API と画面で行った。11/14 の処方を本日訂正すると、画面は「処方　前回（2026/11/14）」「訂正あり（第2版）」「確定：…2026/12/30 13:42」になった。
- まだ確かめていないこと：この流れを繰り返し流れる通し試験はない（通し試験は前の日の受診の応答を差し替えている）。壊れたことに気づけるのは、API の試験と画面の試験に分けた範囲だけ。

### HZ-198 前回の計画を、今日の計画・済んだ指示と読む（#1364）

- 起こりうること：今日の下書きの隣で長い前回の計画・処方を送りながら読み、途中で、今日のもの・もう出した指示と読み違える。
- 害：必要な検査・処方を、済んだと思って出さない。
- 対策（`record-history.md` 6.3・6.4）：「前回から（本日でない）」の組の見出しと、「前回まで」の受診の行（日付・診療科）を、その中身を送り終えるまで面の上に留める。
- 確かめている試験：通し（前回）「V-61…」（1366×660 で、前回の P の最後の行まで送った位置で見出し・日付が見え、最後の行が覆われない）
- まだ確かめていないこと：本日の問診があるときの位置は、通し試験の場面に入っていない。

### HZ-199 遅れて届いた知らせで予診の行が動き、選んだのと別の値を O 欄に引用する（#1364）

- 起こりうること：診察画面を開いた直後に［O欄に引用］を押そうとした瞬間、前の受診の読みが届いて予診の上に注意・先の受付の中身が入り、下の行が動く。押した場所に別の値の［O欄に引用］が来る。
- 害：違う項目の値（血圧のつもりで体重など）を、出所つきの確かな値として記録に残す。
- 対策（`record-history.md` 6.11 の PV-29）：行が動いた直後の短い間、「本日と前回」の面のマウスの押しを受けない（確定の窓などと同じ `usePressGuard`）。キーボードの押しはフォーカスした要素に届き、場所のずれの影響を受けないので止めない。
- 確かめている試験：前回実装「#1364 PV-29…」の2組（13の注意・先の受付の中身。止まる間と、その後・キーボードは届くこと）／通し（前回）「PV-20（通し試験の分）・PR #1396 の臨床安全 R1…」（動く前の［O欄に引用］の場所を押しても、別の項目は引用されない）
- まだ確かめていないこと：ほかのものが遅れて入って行が動く場面（問診の要約など）は、この守りの対象にしていない。残る危険（PR #1459 のコードの推奨。直していない）：「本日と前回」で［古い版を見る］・［この版を開く］を押し、答えが届く前に予診の［O欄に引用］へ移って押すと、知らせや中身が見えるように面を送った瞬間に、隣の値の［O欄に引用］に当たることがある。引用した値は項目の名前つきで O 欄に見え、確定の前に外せる。

### HZ-901 薬（病名）の欄を打ち替えて候補を選ばず、画面で見ていた薬（病名）と違う、元の薬（病名）で確定する（#1475）

- 起こりうること：医師が、薬の入った行の薬の欄を別の薬の名前に打ち替え、候補を選ばないまま次の欄へ移る。欄には打った文字が残るが、下書きの薬は元のまま。そのまま確定へ進むと、窓には元の薬が出て、元の薬で確定される。薬を足した行に名前を打っただけだと、その行が抜けたまま確定される。別の薬のつもりで量を直すと、元の薬に別の薬の量が付く。打ち直した直後の Enter で、前の文字で探した候補が選ばれる。病名の欄（付ける・訂正）も同じ形。直す前の動きは PR #1466 の動作確認（K1）で見つかった。 検査を足す欄の同じ形は HZ-537（#1484 で直した）。
- 害：やめたはずの薬が出る、替えたつもりの薬が出ない、別の薬の量で出る。病名では、意図と違う病名が記録と会計連携に入る。医師は、画面で見ていた文字のとおりになったと思っている。
- 対策（`prescriptions-ui.md` 4.2・4.3・4.5、`diseases-ui.md` 5.1、`ui-guidelines.md` 4節）：
  - 確定を止める：欄の文字が、選んでいる薬・病名の名前と違う間は、確定へ進むボタンを押せなくし、処方では窓を開く処理の入口でも照らす。離れても元の薬に戻さない（黙って戻すと、替えたつもりのまま元の薬で進むため）。
  - 理由を出す：欄のすぐ下に「候補から選んでいません。今の薬は「…」のままです。」の印と［元の薬に戻す］を、「確定できない理由」に行の番号を、保存の状態に「行1の薬の欄の文字は保存していません」を出す。
  - 量を止める：その行の量・量の基準・単位・時点ごとの量・投与総量を読むだけにする。
  - 今の欄の文字で探した候補だけを出し、選べる。探せなかったときは「該当する薬はありません」と書かない。
  - 打った直後に候補を見せる：候補の一覧を欄のすぐ下に置き、欄と Enter で選ばれる候補が見える位置まで面を送る（低い画面で候補が面の外に出て、見ていない薬を Enter で選ばないように）。
  - 打った文字を黙って消さない：保存の応答・読み直しでは消さない。診察画面を離れる前・［状態を戻す］の前に知らせる。病名の訂正が 409 になった後の［今の版をもとにやり直す］でも、文字を残して確定の窓を開かない。
  - ［元の薬に戻す］の2度押しの2回目は、詰まってきた欄やボタン（［行を消す］など）に渡さない（1秒。別の所の押しは止めない）。
- 確かめている試験（受入。画面。偽のサーバー）：
  - `web/src/prescriptions/drugText.acceptance.test.tsx`：「#1475 受入条件1（$name）：…」のまとまり（新しい処方・写した処方・訂正の下書き）、「止まる行の数え方」・「元の薬に戻す…」・「選んでいない間は、その行の量を読むだけにする…」・「保存は止めない。…」・「PM の追記：今の文字で探した候補だけを出し、選べる」のまとまり、操作の順番の入れ替え「種 %i：…」（種 14751・14753・14754）。
  - `web/src/diseases/nameText.acceptance.test.tsx`：「#1475 受入条件2・受入条件1（病名：$name）：…」のまとまり（付ける・マスタにない病名を選んだ後・訂正）ほか。
- 確かめている試験（実装の試験。画面）：
  - `web/src/prescriptions/drugText.impl.test.tsx`：打った文字・印・止めが、同じ患者のもう1つの処方・別の患者・同じ患者の別の受付に移らない。離れる前の窓と［状態を戻す］の案内。保存を待つ間に足した行が消えない。別の画面で破棄・確定された下書きに文字と印が残る。
  - `web/src/diseases/diseases.leave.test.tsx`「#1475 病名の欄に打っただけ（まだ選んでいない）でも、…」、`web/src/ui/UnpickedNotice.test.tsx`（2度押し）。
  - `web/src/diseases/nameText.impl.test.tsx`：「#1475 病名：409 の後に打ち替えて［今の版をもとにやり直す］」のまとまり（窓が開かず文字と印が残る。選ぶ・戻すと、今の版の訂正として送られる）、結果が分からないまま窓を閉じた後に出したままの候補を押しても病名が替わらない。
  - `web/src/ui/showPick.test.tsx`（候補を見える所へ送る順。ほかの欄へ移った後は送らない）。
- 確かめている試験（通し。本物のサーバーとブラウザ。1366×768）：`web/e2e/prescription-mixups.e2e.ts`「#1475：薬の欄に別の薬の名前を打って候補を選ばずに離れると、…」（確定された薬がサーバーでも選んだ薬であることまで見る）・「#1475：［元の薬に戻す］を同じ所で続けて2回押しても…」。`web/e2e/pick-list-visible.e2e.ts`（1366×660・1366×768・1920×1080。薬と病名の欄で、打った直後と↓の後に、欄・Enter で選ばれる候補・戻すボタンが見える。行が1つの処方と、病名を付ける段だけ）。
- 守りを1つずつ外すと画面の試験が落ちることは、実装の担当が確かめた（外した所と落ちた試験は #1475 の実装の PR の本文）。
- まだ確かめていないこと：OS の本物の日本語入力（変換の途中は、試験の部品が作った状態で確かめた）。訂正の下書きと、病名の確定・訂正（409 の後を含む）は、本物のサーバーの通し試験にはしていない（409 の後に窓が開かず文字と印が残ることは、手元のブラウザと本物のサーバーで操作して確かめた）。
- 残る危険：
  - 守りは画面だけにある。サーバーには選んだ薬・病名だけが届き、欄に何が見えていたかは分からない。
  - 選んでいる薬と同じ名前で、コードだけが違う薬を打っただけのときは、止まらない（名前の文字で比べるため）。確定の窓にはコードが出る。
  - 打った文字は保存しないので、画面がロックされると消え、解いた後は元の薬（病名）が知らせなしに出る（PR #1496 の動作確認で起きた）。確定の窓には元の薬が出る。

### HZ-902 前回の記録の本文をコピーして貼り、直し忘れたまま確定する

- 起こりうること：医師が、参照の面に出ている前回までの記録の本文（S・O・A・P）を選んでコピーし、今日の SOAP に貼り、今日の内容に直し忘れたまま確定する。写す操作がなくても、並べて見ながら書く画面では、これがいちばん手軽な経路になる。コピーした後に別の患者を開いて貼ると、別の患者の文が入る【推測：クリップボードは患者の切り替えをまたいで残る】。
- 害：今日診ていない所見、聞いていない訴え、前の計画が、今日の事実として確定記録に残る。それを読んだ医師・看護師・管理栄養士が判断を誤る。別の患者の文なら、別人の所見・病状で診療する。
- 対策（一部だけ）：前回の記録の所見を今日の欄へ写す操作は置かない（`experience-design.md` 5.2。要求もない）。前回の内容は見出しに受診の日を出し、「本日でない」組に分ける（`record-history.md` 6.3・6.4。HZ-195・198）。予診・検査の値は、出所の印がつく引用で入れる（REQ-303 の4・6。HZ-178〜182）。定型の文はひな形で入れる（REQ-304。HZ-172）。誤りに気づいた後は、訂正で直す（REQ-321）。
- 確かめている試験：なし（対策の限界）。
- まだ確かめていないこと：コピーと貼り付けはブラウザの機能で、画面では止められない。貼った文かどうかは、記録に残らず、確定の窓でも見分けられない。実際にどのくらい起こるかは分からない。所見を写す操作を足すときは、先に要求とこの行を見直す（根拠：PR #732 の臨床安全のレビューの推奨2）。

## 予約と患者集団の継続管理（HZ-201〜299）

実験 E2（`docs/research/e2-population-management-fhir.md` 2.4〜2.6節・5節の6。PR #255 の臨床安全のレビューの推奨1）で見つかった、受診中断の抽出から患者が漏れる危険。#271 で足したときは予約（#306）も継続管理（#273）も作っておらず、試験はなかった。その後に作った対策と試験は行ごとに書き入れた。継続管理の要求は `care.md`（REQ-801〜811。#555）にある。HZ-212〜218 は、#273 の申し送り（Issue #273 のコメントの (a)〜(f)、`docs/specs/care-followup.md` 11.1）から #555 で足した。HZ-219 は PR #565 の臨床安全レビューの推奨1から足した。HZ-220〜222 は #556（画面）の PM の推奨から足した。HZ-223〜231 は検査漏れの抽出（#562）の設計メモ `missed-lab-follow-up.md` 9節から、実装の PR #1076 で足した。HZ-262 は、連絡の書式の載せ替え（#825）の実装前の確かめと画面の設計の指摘から足した。

### HZ-201 来院しなかった予約を「取り消し」と同じ状態にして、受診中断の抽出から漏れる

- 起こりうること：架空の患者が糖尿病の再診の予約日に来なかった。医事職員が予約を「取り消し」にする（または、予約の型に「来院せず」がなく、取り消しか受付の取消に押し込む）。抽出は取り消した予約を対象にしないので、この患者は拾われない（E2 の S09 の B）。予約一覧で隣の行（別の患者の予約）を選んだまま取り消す・来院せずにする誤りも同じ害になる。一覧からのダイアログの本文の患者は一覧の行の値なので、サーバーの照らし（本文の患者 = 予約の患者）では守れない（`appointments.md` 13.14。PR #377 の臨床安全のレビューの推奨4）。
- 害：受診が途切れた患者に誰も連絡せず、治療の中断に気づくのが遅れる。
- 対策：予約に「予約済み・来院・受診済み・来院せず・取り消し」を分けて持ち、来院せずを取り消しにも受付の `cancelled` にも押し込まない（REQ-101 の7、#306）。境界で FHIR の Appointment の noshow と cancelled に分けて変換する（#306・#308）。設計：`docs/specs/appointments.md` 5.2・6.1（出来事の種類ごとの前と次の状態の組を DB の CHECK で限る）、9.1（Appointment への対応）、ADR-0031。取消は理由の種類を必須にし、来院せずとは別の操作にする（同 7.1）。
- 作った対策（#345、T-1）：予約の表（`reception.appointment`・`appointment_event`・`appointment_state`）。出来事の `(cause, from_status, to_status)` を 6.1 の8つの組に限る CHECK（1件目を別の項に分けた形）、`previous_sequence` の CHECK（2件目以降は非NULL）、前の出来事の「次」とこの出来事の「前」を結ぶ外部キー、いまの状態の行を最後の出来事（状態・番号・予約の日）に結ぶ外部キー。来院せず（`POST /api/appointments/{id}/no-show`）と取消（`…/cancel`。理由の種類が必須で、`noshow` は種類にない）を別の口にし、取り消し・来院せずからは戻し以外に進めない。予約日を過ぎた予約の変更は 409 `appointment-overdue`。書き出しで出来事を書き出し、取り込みで組・番号・つながりを確かめる。
- 確かめている試験：予約API `REQ101_7_HZ201_booked_noshow_and_cancelled_are_reached_by_their_operations_and_the_list_tells_noshow_from_cancelled`・`REQ101_4_noshow_and_revert_keep_who_and_when_and_copy_the_previous_content`・`REQ101_7_a_future_appointment_cannot_be_marked_noshow_422_and_nothing_is_written`・`REQ101_4_cancelled_and_noshow_appointments_go_nowhere_except_revert_from_noshow_and_nothing_is_written`・`REQ101_4_HZ201_an_overdue_appointment_cannot_be_changed_in_any_item_409_appointment_overdue`・`stopped_midway_when_the_audit_cannot_be_written_no_appointment_or_event_is_left`、予約DB `REQ101_4_events_outside_the_transition_table_or_breaking_the_chain_are_refused_by_the_database`・`REQ101_7_HZ201_a_first_event_other_than_created_booked_is_refused_by_the_check`・`REQ101_7_HZ201_a_noshow_appointment_cannot_return_to_booked_through_a_later_event_without_previous_sequence`・`REQ101_7_the_state_row_cannot_differ_from_the_last_event_even_for_the_owner`・`REQ101_4_app_connection_cannot_rewrite_the_identifying_columns_of_the_state_row`、予約順番 `REQ101_4_HZ201_appointment_history_patient_and_tenant_hold_in_any_order_of_operations`、予約書出 `REQ101_4_appointments_and_their_events_are_exported_and_the_import_restores_them_with_the_state_rebuilt_from_the_last_event`・`REQ101_4_import_rejects_a_file_with_a_broken_appointment_history_and_imports_nothing`（#345）。来院せずの予約から受付を作るには戻しを明示し（`revertNoShow`）、戻しと来院の両方が出来事に残り、前日に来なかった予約・別の患者の来院せずは戻らない：結付API `REQ101_7_a_no_show_appointment_needs_revertNoShow_and_then_leaves_the_revert_and_the_arrival_in_the_history`・`REQ101_7_revertNoShow_does_not_skip_the_today_and_patient_checks_so_a_past_no_show_stays_and_another_patients_no_show_stays`（#368）。FHIR の Appointment への変換（noshow と cancelled の分け）は #308 で置いた（次の行）
- 確かめている試験（FHIR の読み。#308）：`Issue308FhirReadAcceptanceTests` の `AC4_T_A1_each_appointment_state_maps_one_to_one_and_noshow_and_cancelled_are_different_values`（5つの状態が1対1。来院せずは取り消しの理由を持たない。`status` で絞れる）・`AC4_T_A2_reverted_noshow_and_appointment_restored_by_cancelling_the_encounter_are_booked`
- 作った対策（#376、T-3。画面）：来院せずと取り消しを、操作の名前（［来院せずにする］／［予約を取り消す］）・別々のダイアログの見出しと本文の1文目・使い分けの文・実行のボタンの文字で分け、取り消しは理由の種類（4つ。既定なし）を選ぶまで押せない。予約の日が今日以前の予約の取り消しでは「来院しなかったのなら来院せず」の注意と［来院せずにするに切り替える］を出す。一覧の状態の列は来院せずを灰にせず、取り消しだけを理由の種類つきの灰系にする。予約日を過ぎて未処理の予約は「要対応」の文字と注意の枠で出し、件数を見出しに出し、［表示する］で日をまたいだ一覧（`GET /api/appointments?view=overdue`。期間で切らない）にする（`appointments.md` 13.3・13.4・13.7・13.8）。隣の行の誤り：行ごとにボタンを並べず、選んだ行の患者と予約を操作の帯に大きく出し、ダイアログにも対象の患者と予約を出す。選んだ行は予約IDで覚え、読み直しで同じ予約がなければ選びを外す。クリックで選んだ行にフォーカスも移し、ダイアログを閉じた後にフォーカスが前の行に戻って選びが替わる誤りを防ぐ（#376 の実装で見つけて直した）。
- 確かめている試験（T-3）：画面 `web/src/appointments/appointments.test.tsx` の「来院せずと取り消しの区別」の5本（`HZ-201：来院せずにするのダイアログは別の見出し…`・`HZ-201：予約日を過ぎた予約の取り消しでは、注意の枠で…`・`HZ-201：取り消しは理由の種類（4つ。既定なし）を選ぶまで押せず…`・`HZ-201：409 appointment-arrived は…`・`REQ-101-7：二度押しで同じ操作を2回送らない`）、「画面AP1」の `REQ-101-3：…来院せずは灰にせず、取り消しは理由の種類つきで灰系`、「予約日を過ぎて未処理」の3本、「選んだ行に操作が向かう」の5本と、実装で足した `HZ-201：同じ患者に2行あるとき、2行目を選んで…`・`UI-3-10：初めに選んだ行…ダイアログを Esc で閉じても、選びが初めの行に戻らない`。予約API `HZ201_overdue_view_returns_unprocessed_appointments_before_today_oldest_first_and_the_count_matches`（#376）
- 確かめている試験（器への載せ替え。#823）：`web/src/appointments/appointmentFrame.acceptance.test.tsx` の「HZ-201：予約済み・来院・受診済み・来院せずは同じ形のラベル（plain）、取り消しだけが灰系…」「【回帰】13.4（…）：出す操作と並び・理由の文は変えない」「画面の設計⑤（…）：左端（Enter の既定の操作）だけが主な操作の形で、…」「AP5・HZ-201・409 appointment-arrived：…」「AP5・HZ-201・UI-5-1：「元に戻せません」の文は理由の種類より前に、…」「【回帰】AP5 → AP4・HZ-201：…」「【回帰】AP4／AP5／AP6・二重に送った：…」「AP4／AP5／AP6・UI-5-6・…：断られたら理由を窓の中に残して…」、`web/src/appointments/appointmentFrame.impl.test.tsx` の「#823 予約の窓で送ったときの 403（…）」の「来院せずにする：…」と「#823 送信中に窓を閉じ、応答が後から届いても、選んだ患者・開いている窓・選び直した日付は変わらない（HZ-010・HZ-201）」の「…：別の患者の同じ窓を開いた後に届いても、その窓を閉じず、…その窓の実行は、その患者に送る」ほか、`web/e2e/appointment-frame.e2e.ts` の「#823・UI-5-1・HZ-201：1366×660 で、最も長い氏名の患者の本日の予約を取り消す窓は、…」「#823・AP4／AP5／AP6・UI-5-6：実行を押した同じ座標を、…もう一度押しても、…」
- 確かめている試験（診療支援層の側。#273）：継続通し `HZ201_noshow_appointment_is_not_treated_like_cancelled_and_is_picked_by_C1`（来院せずの予約を C1 で拾い、取り消しと同じに扱わない。E2 の (a)。REQ-803 の3）。予約の側から FHIR の noshow を出す変換は #308
- 作った対策（#820）：予約の3つの窓（来院せずにする・取り消す・来院せずを戻す）で、送信中に窓を閉じた後に 403・応答なし・500 で終わったときと、結果が分からないまま閉じたときに、送った予約の患者と予約を入れた知らせを出す（前は何も出なかった）。結果が分からない後の送り直しが断られても「できなかった」と言い切らない。結果が分からないまま閉じたら予約を読み直す。取り消す窓は、断られた後に「来院しなかったのなら」の注意を出さない。患者の基本情報では、予約が多くても失敗に気づけるよう、知らせが見える所まで中身を送る。
- 確かめている試験（#820）：`web/src/patients/patientFrame.acceptance.test.tsx` の「#820 予約一覧の3つの窓：閉じた後の失敗と、結果が分からないとき…」と「#820 C の予約の札の3つの窓：…」の全部、`web/src/patients/patientFrame.impl.test.tsx` の「来院せずにする：500 の後に［来院せずにしたか確かめる］を押して閉じ、403 が届いたら、…」、`web/e2e/patient-frame.e2e.ts` の「#820・UI-7-6：本物のブラウザで、…」の2本と、「#820・HZ-201・UI-6-9（実装者が足した試験）：…、予約が10件ある患者で、…」の2本・「#820・UI-6-9（実装者が足した試験）：1366×768、予約の窓を送信中に閉じ、別の予約の窓を開いている間に 403 が届いたら、…」
- 作った対策（#1302）：受け付けた後、予約を読み直すまでの間、受け付ける前の予約の行と操作を「本日」の札に残さない。試験は HZ-204 の「受け付けた後、…」。
- 残る危険（#820）：知らせが届いたときに職員がほかの札か入力の欄へ移っていると、画面を動かさないので、予約の札へ戻るまで失敗の知らせが見えないことがある。
- まだ確かめていないこと：医事職員が来院しなかった予約を誤って「取り消し」にする操作の誤りは、型を分けても防げない（対策の限界。画面の見せ方は上の T-3 で置いたが、読まずに選べば防げない）。予約の日が過ぎた予約で選べる理由の種類を絞るかは、臨床安全の担当と決める（`appointments.md` 13.8）。予約なしで受け付けた患者の予約が「予約済み」のまま残り、職員が誤って来院せずにしうる（`appointments.md` 10.2。抽出は受付で判定するので漏れない）。予約日を過ぎた予約を変更で先の日付に動かして来なかった事実を上書きする道は、API の 409 `appointment-overdue` で止める（同 7.1。試験は T-1）。

### HZ-202 予約を取り消して取り直していない・次の予約がない患者が、抽出の条件の上で拾えない

- 起こりうること：架空の患者が予約を電話で取り消し、取り直さないまま、または診察の後に次の予約を立てないまま、受診が途切れる。抽出の条件が「予定日を過ぎて受診がない」だけだと、過ぎた予定がないので拾えない（E2 の S10・S25）。
- 害：受診が途切れた患者に誰も連絡しない。
- 対策：抽出の条件に「最終受診からの期間」（C2）を「予定の超過」（C1）と並べて置く（どちらも事務的な条件。値は設定で、既定は使わない。ADR-0014）。どの条件で抽出したかを利用者に見せる（F-23 の非該当側の条件）。使っていない条件と、設定が読めないため使っていない条件を、別の文でいつも見せる（REQ-803 の1・2・8、`care-followup.md` 6.3・7.1・8.1。#273）。画面では、拾えない漏れの要点を表の上に1行で、説明の全文を表のすぐ下に畳まずに出す（`missed-lab-follow-up.md` 12.3。#562）。本体の「次回の目安があり、予約がない患者」の一覧（#539、`next-visit-guide.md` 6.7）は、目安の後に予約を取り消して取り直していない患者を `cancelled` で、予約を取らなかった患者を `not_booked` で載せる（設定によらない。HZ-552）。書き出しの取り込みは、取り消した受付に今の版が「記録」の目安が残るファイルを全体で拒む（5.5。取り違えたままの目安が一覧の元にならない）。
- 確かめている試験（#273）：継続実装 `HZ202_E2_S10_S25_C1_alone_does_not_pick_cancelled_or_unbooked_but_C2_does_with_no_visit_in_lookback`、継続通し `HZ202_C2_off_does_not_pick_cancelled_and_not_rebooked_patient_and_limitation_is_shown`・`AC_range4_conditions_default_to_unused_and_nothing_is_picked_and_user_is_told`・`AC_range4_conditions_show_value_and_which_condition_picked_the_patient_CASE02_S4`・`AC_range4_unreadable_condition_setting_is_shown_as_unreadable_not_as_not_configured`・`AC_boundary_C2_is_picked_at_exactly_42_days_not_at_41_E2_S03_S04`
- 確かめている試験（#539）：目安順 `ORDER_HZ202_the_unbooked_list_matches_the_6_7_rules_after_every_step_whatever_the_order_of_guides_removals_encounter_cancels_bookings_and_cancellations`（種 539・5391・53911、各36手。目安の記録・`mixup`・`withdrawn`・受付の取消・予約・予約の取り消し・来院せずを乱数で並べ、毎手の後に一覧の全行（載るか・区分・目安の日・基準の日・行の受付・最後に取り消した予約・`latestVisitAfterGuide`・件数）を、試験の中に 6.7 の文から書いた規則と比べる。`overdue` は見ない）／目安一覧 `NV7_HZ202_a_patient_who_cancelled_and_did_not_rebook_is_listed_as_cancelled_with_the_last_cancellation_and_disappears_after_rebooking`／目安前 `NV22_HZ202_a_withdrawn_or_mixup_guide_on_a_cancelled_encounter_stops_deciding_and_the_previous_guide_lists_the_patient_again`／目安出入 `NV17_a_file_where_a_cancelled_encounter_still_has_a_set_guide_is_refused_whole`・`NV17_a_guide_moved_to_another_patient_than_its_encounter_is_refused_whole`・`NV17_a_guide_whose_service_date_differs_from_its_encounter_is_refused_whole`（書き出しの取り込みの拒否。拒む理由を Orders の規則の符号 `orders.next_visit_guide_on_cancelled_encounter`・`orders.next_visit_guide_encounter_mismatch` で照らす。取り込みの3つの確かめを1つずつ外すと、それぞれ当たる試験が落ちることは開発担当の手元で見た。PR #887 の本文）
- 確かめている試験（画面の置き場所。#562）：検査漏れ画面「12.3 K1：拾えない漏れの1行と、説明の全文（HZ-202・HZ-216・HZ-227）」の「%s：受診中断と検査の両方の例が出る」（使っている条件の6通りの文）・「1つも使っていない・設定が読めない：例を並べず、何も拾っていないと書く」・「検査の条件を%s：説明の全文が表の下に畳まずに出て、［説明を見る（N件）］で見出しにフォーカスが移る」。全文は架空の説明の文で確かめていて、サーバーの受診中断の文が画面に出ることは通しで見ていない
- 対策（次回の目安。#561）：3つ目の条件として、台帳の患者のうち、次回の目安の日から決めた日数がたっても、その後の予約がない患者を拾う（REQ-813、`next-visit-follow-up.md` 5.1。既定は使わない）。C2 を使っていなくても、目安のある患者は、予約を取り消した・取らなかったのどちらでも拾える。
- 確かめている試験（#561）：目安抽出一致 `NB1_all_20_rows_of_the_table_give_the_same_patients_guide_date_encounter_and_category_as_the_list_of_the_main_system`／目安抽出拾い `NB2_the_guide_is_picked_on_the_nth_day_in_japan_time_and_not_on_the_day_before`／目安抽出順番 `NB13_after_every_extraction_in_any_order_the_answers_match_the_main_system_no_overdue_patient_is_lost_and_nobody_absent_can_be_closed_as_visited`／目安抽出文 `The_limitations_do_not_contradict_the_guide_condition_and_call_the_list_by_the_name_on_the_screen`（API の限界の文）／目安一覧設定画面「%s：目安の例が出る」・「R2：%s（予定の超過を使わない）では、予約したが来院しなかった患者も拾えないと書く」・「最終受診からの期間を使うときは、目安の条件を足しても今の文のまま」・「次回の目安だけを使う医療機関で、設定が読めないときは「何も拾っていない」と書く」（表の上の1行）
- 対策（今日の予約。#1177）：最終受診からの期間（C2）は、今日来るはずの予約がある患者を、その日だけ拾わない（要らない作業を減らすため。HZ-218）。拾い漏れにしないために、来院せず・取り消し・誤登録・仮の予約・空き待ちは数えず、その日のうちに拾う。来なければ、予約の状態が何のままでも翌日に拾う（`care-followup.md` 6.3）。条件の表示の文にも「今日来る患者は除く」と出す。
- 確かめている試験（#1177）：当日の予約 `AC2_a_patient_who_did_not_come_is_picked_on_the_next_day_whatever_the_appointment_became`（翌日の予約の状態8通り）・`AC2_a_patient_who_did_not_come_is_picked_even_if_nobody_opened_the_list_on_the_day`・`AC1_AC2_a_patient_with_no_visit_in_the_lookback_is_not_picked_on_the_day_of_the_appointment_but_on_the_next_day`・`AC1_AC2_today_ends_at_midnight_in_japan_time`・`AC1_AC2_with_the_overdue_condition_in_use_the_patient_is_held_on_the_day_and_picked_by_C2_on_the_next_day`・`AC2_after_the_task_was_closed_the_patient_is_not_picked_on_the_day_and_is_picked_again_when_she_does_not_come`・`AC3_a_no_show_cancelled_or_mistaken_appointment_today_does_not_hide_the_patient_on_that_day`・`AC3_a_patient_held_in_the_morning_is_picked_on_the_same_day_once_the_appointment_is_no_show_cancelled_or_mistaken`・`AC3_with_two_appointments_today_the_patient_is_held_only_while_one_of_them_is_still_expected`・`AC5_…`（次回の目安・予定の超過の答えは変わらない）・`FAILURE_when_the_source_fails_on_the_next_day_nothing_is_written_and_the_patient_is_picked_once_it_recovers`・`SAFETY_an_appointment_today_of_a_namesake_…`／当日の予約順番 `ORDER_in_any_order_an_expected_patient_gets_no_new_task_and_an_absent_patient_is_never_lost_nor_closed_as_visited`（種3つ）／当日の予約本体 `AC1_AC2_AC3_with_the_main_system_as_source_the_morning_list_is_empty_and_only_those_who_did_not_come_are_picked`／当日の予約実装 `The_text_of_the_condition_says_that_a_patient_expected_today_is_not_picked`
- 残る危険（#1177）：来なかった患者を見つけるのが最大1日遅れる。別の用件・別の診療科の今日の予約でも、その日は拾わない（診療科で絞っていないため。HZ-216 と同じ形で、1日だけ）。
- 集計（#558）：画面K9の上の説明で、条件を使っていても拾えない患者・指示があることと、いまの条件での説明への導線を出す（集計画面 `HZ-253・HZ-255：期間といまを分け、開いても抽出を動かさず、null は0件と出さない` は抽出を動かさないことを確かめる。通し（集計）の V-52 は、この説明の段落が、開いた直後に 1366×768・1366×660 で送らずに全部見えることを確かめる。応答は差し替え。文言は太字の1文だけを照らし、かっこの中の例、導線のボタンがあること、押した先は照らしていない）。
- 対策と確かめている試験（条件の設定が変わったとき。#84 の実装F）：抽出の条件の設定を変えると、元に戻した後も、管理者の安全設定の差の一覧に出る。安全漏れ `SA61_a_change_to_a_setting_that_the_screen_does_not_list_is_shown_and_stays_after_it_was_put_back`・`SA61_an_unreadable_stored_value_of_a_setting_that_the_screen_does_not_list_is_shown_as_invalid`（HZ-809）。
- まだ確かめていないこと：C2 も次回の目安の条件も使わない設定（既定）のままだと、この患者は拾えない（対策の限界。使っていないことは条件の表示と `limitations` に出す）。受診を診療科で絞るかは、#273 で「絞らない」と決め、条件の表示に出すことにした（試験は継続通し `HZ_range6_visit_after_the_appointment_for_another_reason_counts_as_a_visit_and_the_limitation_is_shown`）。その結果、予定日の後に別の用件で受診した患者・別の用件の先の予約がある患者が拾えない危険は HZ-216 に分けた。表の上の1行と表の下の全文を、職員が読むか（試験では分からない）。

### HZ-203 取り消した作業がある予定に新しい作業が作られず、割当済みに見える

- 起こりうること：架空の患者の未受診で作った連絡の作業を、担当の看護師が取り消した（担当の誤りなど）。後で同じ予定についてもう一度割り当てようとすると、条件付きの作成が取り消した作業に一致して何も作らないのに、割当の判定は「割当済み」になる（E2 の S26）。
- 害：担当が付いていない患者を、付いていると思い込み、誰も連絡しない。
- 対策：割当は診療支援層の保存先に持つのを基本形にし、閉じた（完了・取消）作業の後の扱いを #273 で決めて動かす。基本形でも、次の2つを守る：割当済みと判定するのは、その予定に開いた（完了・取消していない）作業があるときだけにする。取り消した作業がある予定にも新しい作業を作れる（重複を防ぐ鍵を「予定ごとに1つ」にせず、「予定ごとに開いた作業は1つ」にする）。同じ鍵を予定ごとに1つにすると、基本形でも同じ S26 の失敗が起こる（PR #310 の臨床安全のレビューの推奨2）。本体へ書き戻す場合は、判定を書き戻しの応答を見てから確定し、作られなかったら「割当なし」と知らせ、取り消した作業がある予定にも新しい作業を作れるようにする（#308 の受入条件、E2 の報告 2.5節）。
- 対策（#273 で決めた形。上の「予定ごとに開いた作業は1つ」から変えた）：重複を防ぐ鍵を「患者ごと・作業の種類ごとに、開いた作業は1つ」にする（`care-followup.md` 3.5。DB の部分一意制約）。最終受診からの期間の条件には予定がなく、予定ごとの鍵では同じ患者に2つの作業が開いて2人が電話しうるため。割当済みと判定するのは開いた作業があるときだけ。取り消した作業の後は次の抽出ですぐ新しい作業を作る。対応済みで閉じた後は、事実の指紋が変われば新しい作業を作り、変わらなければ拾い直しの日数（設定。既定は使わない）まで作らずに「閉じた後も残っている患者」の欄に出す（S27 を黙って落とさない）。閉じた後に連絡の誤記の印が付いたら、すぐ拾い直す（REQ-804、`care-followup.md` 6.4）。本体への書き戻しは作っていない。
- 確かめている試験（#273）：継続DB `HZ203_db_allows_only_one_open_task_per_patient_and_kind`・`HZ203_db_allows_a_new_open_task_after_the_previous_one_is_cancelled`、継続実装 `HZ203_S26_cancelled_task_does_not_suppress_a_new_task_even_with_the_same_facts`・`HZ203_S27_done_task_with_the_same_facts_is_suppressed_until_the_repick_days`、継続通し `HZ203_cancelled_task_does_not_block_a_new_task_for_the_same_patient`・`HZ203_S27_done_task_with_same_facts_is_not_repicked_but_shown_as_still_matching_after_close`・`HZ203_S27_done_task_with_same_facts_is_repicked_after_the_configured_days`・`HZ203_retraction_after_close_makes_the_done_task_repickable_without_waiting`・`AC_CASE02_v4_patient_who_missed_the_booked_appointment_gets_a_new_task_when_the_fact_changed`
- 対策（登録し直した患者。#1019）：抑えと「閉じた後も」の欄に使う閉じた作業は、同じ台帳の登録のものだけにする。台帳を終えて登録し直した患者は、前の登録で対応済みにしていて事実の指紋が同じでも、条件に当たれば一度は拾い直す（REQ-804 の6、`care-followup.md` 6.4）。直す前は患者の鍵だけで選んでいたので、前の登録で「他院へ移った」などで閉じた判断が、戻ってきた患者を抑えていた。前の登録の開いた作業が残っている間は2つ目を作らず、それを閉じた後の抽出で作る。直す前のデータで前の登録の作業を指す印は、移行 `StillMatchingTaskOfSameEnrollment` が NULL にし、有効な登録は次の抽出で拾い直される（`tenant-export.md` 17.12）。
- 確かめている試験（#1019、`tests/Zero.Api.Tests/TenantExport/Issue1019ReenrollmentExportTests.cs`）：登録し直した患者に新しい作業ができ、前の登録の閉じた作業が「閉じた後も」に出ない `AC2_HZ203_reenrolled_patient_gets_a_task_of_the_new_enrollment_and_is_not_suppressed_by_the_task_of_the_previous_enrollment`、新しい登録の作業を閉じた後は抑えて欄に出す `AC2_HZ203_closing_the_task_of_the_new_enrollment_suppresses_it_and_points_to_its_own_task_and_the_export_can_be_imported`、前の登録の開いた作業を後から閉じた場合 `AC2_export_can_be_imported_when_the_open_task_of_the_previous_enrollment_is_closed_after_the_patient_was_enrolled_again`、操作の順番を変えても、抽出の後に有効な登録の患者が「開いた作業」と「閉じた後も」のちょうど一方に出る `AC2_any_order_of_enroll_end_extract_close_and_cancel_keeps_references_in_the_same_enrollment_and_the_export_importable`（種3つ）、直す前のデータを移行して取り込んだ先の最初の抽出で拾い直す `AC3_data_left_by_the_version_before_the_fix_can_be_exported_and_imported_after_the_upgrade`（登録が有効な場合）
- 残る危険（#1019）：前の登録で対応したばかりの患者を、登録し直した直後にもう一度拾い、同じ患者へ2度目の連絡が行くことがある（漏らすより、もう一度見るほうに倒した）。移行で印を NULL にした患者は、次の抽出までの間「閉じた後も」の欄に出ない（抽出は一覧を開くときに動く。この間の画面は確かめていない）。前の登録の開いた作業を、登録し直した後に閉じた場合も、対応したその次の抽出で同じ患者をもう一度拾う（検査漏れの作業でも同じ）。拾い直した作業からは、前の登録で対応したことが分からない：連絡は0回と出て、前に閉じた作業があることを一覧も詳細も示さないので、経過を知らない職員がもう一度電話しうる。［閉じた作業］の一覧（既定は直近30日）を探せば前の記録は読める。取り消し・事実の変化で作り直した作業でも同じ（PR #1050 の臨床安全の推奨 R1・R2）。
- 対策（次回の目安。#561）：最後の閉じた作業のうち、受診の途切れ（予定の超過・最終受診からの期間）の抑えに使うのは、その理由を1つでも持つ作業だけにする。次回の目安だけで拾って閉じた作業は使わない（HZ-251）。次回の目安の側の抑えは HZ-237。
- 確かめている試験（次回の目安。#561）：目安抽出文 `Closing_a_task_that_was_picked_only_by_the_last_visit_lets_the_guide_create_a_new_one`・`S2_3_when_the_last_visit_also_became_too_old_while_the_task_was_open_a_new_task_is_created`
- 対策（検査漏れの作業。#562）：片付いたかを、作業でなく指示ごとに、患者のいま有効な登録の対応済みの作業で決める。取り消した作業、閉じた後の誤記の印、「結果を確かめた」で閉じた後の結び付けの取消、なくなった予約では、片付いたとしない（`missed-lab-follow-up.md` 5.3）。
- 確かめている試験（#562）：検査漏れ抽出 `LM7_the_same_order_is_picked_again_when_the_close_no_longer_settles_it`（取消・誤記の印・結び付けの取消の3通り）・`LM7_an_order_closed_with_a_booking_is_picked_again_when_the_booking_is_lost_or_14_days_after_its_day_without_a_result`（予約の取り消し・来院せず・誤登録・予約の後も結果なしの4通り）／検査漏れ順番 `LM14_after_every_extraction_each_overdue_order_is_in_the_open_task_or_counted_outside_it_or_settled_in_the_current_enrollment`（種4つ）／検査漏れ出入 `LM13_import_refuses_a_tampered_missed_lab_row_as_a_whole_and_does_not_show_its_values`（前の登録・別の患者・開いた作業・種類の違う作業を指す「閉じた後も」を拒む）
- 対策（今日の予約。#1177）：受診の途切れで拾い、予約を取って対応済みで閉じた患者は、その予約の当日、新しい作業を作らず「閉じた後も残っている患者」に出す。来なければ翌日に新しい作業を作る。取り消した作業の後は、欄に出さず、同じ日に作る（`next-visit-follow-up.md` 5.6・5.7 の31〜34）。
- 確かめている試験（#1177）：当日の予約 `AC2_after_the_task_was_closed_the_patient_is_not_picked_on_the_day_and_is_picked_again_when_she_does_not_come`（閉じ方4通り × 当日の来院せず・翌日）・`AC2_after_the_task_was_closed_a_patient_who_came_on_the_day_leaves_the_closed_list_and_is_not_picked`
- 残る危険（#1177）：予約を取って閉じた患者が、予約の当日の朝、来院するまで「閉じた後も残っている患者」の欄に出る。欄の行には予約の日が出ないので、閉じた作業を開いて予定の経過を見ないと、その日に来る患者だと分からず、要らない電話をしうる。担当のある作業は増えず、来院すれば次の抽出で欄から消える。欄からも消して漏らすより、害が小さい側に倒した。
- 集計（#558）：取り消した作業は理由ごとの件数で出し、「閉じた後も残っている患者」は種類ごとの件数と、更新した抽出の日時を付けて出す（集計API `MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない`・`MT16_いまの数の日時は_その数を更新した抽出の日時で_確かめていなければnull`）。
- まだ確かめていないこと：本体へ書き戻す場合（#308 の拡張）の判定。事実の指紋が予定の日時を含まないため、日時だけを変えた取り直しで拾い直さない場合は HZ-217 に分けた。「閉じた後も残っている患者」の欄の患者には担当がいない。件数は一覧の上（#556）と集計（#558）に出す（REQ-805 の4、REQ-811 の1。画面の試験「REQ-803-8：開くと抽出してから条件と一覧を読み、条件と限界の文を畳まずに出し、別の欄の件数は0件でも出す」、集計画面「V-55・HZ-254：知らせの全文と、閉じた後も（種類ごと）・台帳の要確認の横の抽出の日時が出る」）。職員がその件数を見て動くかは試験では分からない。

### HZ-204 予約の「来院」が、別の患者の受付に結び付く、または受付を取り消した後も残る

- 起こりうること：
  - (a) 医事職員が受付一覧で同姓同名の別の患者の行を選び、その受付に予約を結び付ける。仮の予約（REQ-101 の2）を来院のときに患者に結び付ける場面も同じ。本当の予約の患者の予約が「来院・受診済み」になり、結び付けた先の患者にも来ていない予約が付く。
  - (b) 医事職員が受付を誤りとして取り消す（`cancelled`。`docs/specs/visit-flow.md` 6.4）が、結び付いた予約の状態は「来院」のまま残る。E2 の 2.4節の S21（予定は来たことになっているのに受診の記録がない）の食い違いが ZERO の中で起こる。
- 害：抽出が来ていない患者を「受診あり」と数え、受診が途切れた糖尿病の患者に誰も連絡しない（HZ-201 と同じ害。原因は患者の取り違えと、予約と受付の状態の食い違い）。受付の取り違え（HZ-108）が予約にも伝わる。
- 対策（#306 で作る）：予約を受付に結び付けるのは、予約と受付の患者が同じときだけにし、DB の制約で守る（REQ-101 の8）。受付を取り消したら、結び付いた予約の状態を来院の前に戻し、その変更を履歴に残す（REQ-101 の4・8）。抽出が「受診あり」をどちらの記録（予約の状態か、取り消していない受付か）で判定するかを #306 と #273 で決め、2つの記録が食い違わない形にする。設計（#306。`docs/specs/appointments.md`、ADR-0031）：(a) は受付 → 予約の外部キーに患者を含め、予約の出来事 → 受付の外部キーに予約を含める（5.2）。API でも開いている患者と予約の患者を照らす（6.3、7.1）。(b) は受付の取消と予約の戻しを同じトランザクションで行う（6.4）。「受診あり」の正本は取り消していない受付とし、FHIR では取り消した受付を `entered-in-error` で出す（3.6、9.2。`docs/specs/care-followup.md` 6.2 と同じ判定）。予約の日が今日でない予約には結び付けない（6.3 の4）。
- 作った対策（#368、T-2）：受付に `appointment_id`（NULL 可）を足し、受付 → 予約の外部キーを `(tenant_id, appointment_id, patient_id)` → 予約 `(tenant_id, id, patient_id)` にした（(a)。予約と受付の患者が違う行は所有者でない実行用の利用者でも入らない）。予約の出来事 → 受付の外部キーを `(tenant_id, encounter_id, appointment_id)` → 受付 `(tenant_id, id, appointment_id)` に変えた（来院・受診済みの出来事は、その予約から作った受付だけを指せる）。予約から受付（`POST /api/encounters` の `appointmentId`）は、`patient_day` → 予約のいまの状態の行の順にロックし、予約があるか（404）→ 開いている患者と予約の患者の照らし（409 `appointment-patient-mismatch`。本文に予約の状態・結び付いた受付を入れない）→ 今日か（409 `appointment-not-today`）→ 状態、の順に確かめる。2つ目の受付は 409 `appointment-already-arrived`。(b) は受付の取消と同じトランザクションで、予約が来院で最後の出来事がこの受付なら、出来事 `encounter_cancelled` で予約済みに戻す（`appointments.md` 6.4）。記録の確定で受付が診察終了に進んだら、予約を受診済みにする（6.5）。書き出しに受付の `appointmentId` を足し（形の版3）、取り込みで受付の予約の患者と、来院・受診済みの出来事の受付がその予約から作った受付であることを確かめる（5.3）。
- 確かめている試験：(a) 結付API `REQ101_8_arriving_with_another_patients_appointment_is_409_mismatch_and_writes_nothing`・`REQ101_8_the_patient_check_comes_before_the_state_check_so_another_patients_appointment_is_409_mismatch_in_every_state_without_an_encounterId`・`REQ103_1_unknown_appointment_and_another_tenants_appointment_are_404_with_the_same_body_and_write_nothing`・`REQ103_1_an_appointment_of_another_day_is_409_not_today_and_nothing_is_written`・`REQ103_1_a_second_encounter_from_an_arrived_or_fulfilled_appointment_is_409_with_the_first_encounter_and_a_cancelled_appointment_is_409`・`REQ103_1_two_encounters_from_the_same_appointment_at_the_same_time_let_only_one_through`・`REQ103_1_dietitian_and_admin_cannot_arrive_from_an_appointment_403_with_a_denied_record_and_nothing_written`、結付DB `an_encounter_for_another_patients_appointment_is_refused_by_the_foreign_key_even_without_the_application_check`・`an_encounter_cannot_point_to_another_tenants_appointment`・`an_appointment_event_cannot_point_to_an_encounter_that_was_not_made_from_that_appointment`・`a_linked_encounter_cannot_be_moved_to_another_appointment_and_an_appointments_patient_cannot_be_changed_even_by_the_owner`・`the_application_user_cannot_update_or_delete_encounters_so_the_link_cannot_be_rewritten`。(b) 結付API `REQ101_8_cancelling_a_linked_encounter_returns_the_appointment_to_booked_and_records_from_status_staff_and_time`・`REQ101_8_resending_the_cancel_after_another_encounter_arrived_changes_nothing_and_keeps_the_appointment_arrived_with_the_new_encounter`・`REQ101_8_finalizing_the_record_of_a_linked_encounter_makes_the_appointment_fulfilled_and_a_second_finalize_changes_nothing`・`REQ101_8_finalizing_the_record_of_an_encounter_without_an_appointment_touches_no_appointment`・`REQ101_8_an_arrived_appointment_cannot_be_cancelled_or_changed_from_the_appointment_side`。両方：結付順番 `REQ101_8_HZ204_appointment_and_encounter_links_hold_in_any_order_of_operations`（操作の順番を変えても 6.2 の不変条件1〜4と「受付の患者 = 予約の患者」が保たれ、別の患者の画面からの結び付けは必ず 409）。書き出し：結付書出 `REQ101_8_the_encounters_appointmentId_is_exported_and_the_import_restores_the_link_and_the_arrived_state`・`REQ101_8_the_import_restores_an_appointment_returned_to_booked_by_cancelling_its_encounter`・`REQ101_8_import_rejects_a_file_whose_encounter_belongs_to_another_patient_than_its_appointment_and_imports_nothing`・`REQ101_8_import_rejects_a_file_whose_encounter_points_to_an_unknown_appointment_and_imports_nothing`・`REQ101_8_import_rejects_an_arrived_appointment_whose_event_points_to_an_encounter_of_another_appointment_and_imports_nothing`（#368）。受付 → 予約の外部キーから患者を外す、受付の取消から予約の戻しを外す、予約から受付で患者の照らしを外す、の3つの変異で、それぞれ上の試験が落ちることを PR #368 の実装の PR で確かめた
- 診療支援層の側（#273）：#306 と決めることになっていた「受診あり」の判定は、`care-followup.md` 6.2 で「数える Encounter」（取り消し・誤登録を数えない。予約が受診済みでも、それを果たした受診がなければ果たしていないとする）に決めた。試験：継続通し `AC_E2_S21_fulfilled_appointment_without_encounter_is_not_treated_as_attended`・`AC_E2_S13_entered_in_error_encounter_does_not_count_as_a_visit`（REQ-803 の3）
- 作った対策（#820）：患者の基本情報の先頭に「本日」の札を置き、サーバーの今日の予約だけを時刻の順に出す。受け付けるボタンは、画面ではこの札だけに置き（「予約」の札には置かない）、押した行の予約の受付の段を札の中に開く。受け付けられる予約が2件以上のときは、どれも勧めない（主な操作の形にしない）。
- 確かめている試験（#820）：`web/src/patients/patientFrame.acceptance.test.tsx` の「#820 C 患者の基本情報：「本日」の札…」の「HZ-204：…」の3本・「画面の設計3節：受け付けるボタンは「本日」の札だけに置き、…」・「UI-6-12・HZ-001・HZ-204（順番を変えても成り立つ。種 820・204・31）：…」、`web/e2e/patient-frame.e2e.ts` の「#820・V-06：…」（本日の予約2件とボタンが、開いた直後に見える）・「【回帰】#820・HZ-204・HZ-205：…」
- 作った対策（#1302、`patient-today-encounters.md` 9.1）：「本日」の札で、受付と予約の対応を `appointmentId` で出す（受付の行に「再診（予約 10:00 から）」、予約の行に「10:05 の受付」）。取消した受付と、受付と食い違う予約は対応させない。予約が読めない間は「再診（予約から）」とだけ出す。受け付けた後は予約を読み直し、届くまで［この予約で受け付ける］を残さない。
- 確かめている試験（#1302）：本日受付受入「TE-31：…」の4件（受付2件・予約2件で入れ替わらない、取消と受け付け直しの2件、対応が見つからない・食い違い、予約が読めない間）、本日受付API `TE1_an_encounter_made_from_an_appointment_returns_that_appointment_id`、本日受付実装「受け付けた後、予約の読み直しが届くまで、受け付ける前の予約の行（［この予約で受け付ける］）を札に出さない（HZ-204）」、通し（本日受付）「#1302・PT-V2・HZ-108・HZ-204：…」（対応の文が送らずに見える）。
- 確かめている試験（FHIR の読み。#308）：`Issue308FhirReadImplementationTests` の `AC4_only_encounters_made_from_an_appointment_reference_it_even_when_cancelled_and_cancelled_encounters_are_entered_in_error`（取り消した受付は `entered-in-error`。予約から作った受付だけが予約を指す）
- まだ確かめていないこと：同じ患者の別の予約（同じ日の別の時刻・別の種類）に結び付ける誤りは、患者が同じなので制約では防げない（対策の限界。別の日の予約は 409 `appointment-not-today` で止める。結び付ける予約の時刻・種類の見せ方は `appointments.md` 13節（画面の設計）に渡した）。(a) の外部キーが守るのは予約と受付の患者が同じことで、予約の患者そのものの誤りは守らない（HZ-205）。

### HZ-205 電話の予約で別の患者を選び、その誤りが予約からの受付で受付・診療録・会計に伝わる

- 起こりうること：医事職員が電話で予約を受けるとき、保険証も診察券も手元になく、同じ読みの別の患者（架空の「ヤマダ ハナコ」が2人いる、など）を選んで予約を作る。当日、本人が来院すると、職員は予約一覧の行から予約の患者を開き、予約から受付を作る。受付は予約の患者で作られ、API の照らし（開いた患者 = 予約の患者）も受付 → 予約の外部キーも、両方が同じ誤った患者なので通る。患者を誤る時点が、窓口で本人を前にする受付から、本人を確かめられない電話の予約に前倒しになる。
- 害：医師が別の患者の受付で記録を書いて確定し、別人の診療録に所見や計画が残り、会計も別人に付く（HZ-108・HZ-106 と同じ害）。本当の予約の患者には予約が残り、抽出では来院した本人が「受診なし」、取り違えた相手が「受診あり」に見える（HZ-204 と同じ害）。
- 対策：予約の作成の応答と予約一覧の行に、同じ読みの患者の有無と同一人物の疑いの印を出す（`appointments.md` 7.1）。予約を作る段で生年月日などで患者を確かめられるようにし、予約から受付を作る段で開いた患者の識別情報（患者番号・生年月日・同じ読みの患者の有無）を見せて来院した本人と照らせるようにする（同 13節。画面の設計で決める）。誤りに気づいたら、受付を取り消し（記録を書く前なら取り消せる。HZ-108）、予約を登録の誤りで取り消して、正しい患者で受け付け直す（同 6.4）。
- 作った対策（#345、T-1）：予約の作成の 201（と同じ職員・同じ `requestId` の送り直しの 200）に、本文の患者の識別情報（患者ID・患者番号・氏名・カナ・生年月日・年齢・性別）と、同じ読みの患者の有無・同一人物の疑いの印の有無を返す（`OpenAsync` を呼ばず、`reception.appointment_created` が患者IDつきで閲覧の記録を兼ねる。8.1）。予約一覧の行も同じ項目を、患者IDを鍵にして患者ごとの今の版から組み合わせる。印のある患者は確かめ（`identityLinkAcknowledged`）がないと 409 で作らない。
- 確かめている試験：予約API `HZ205_create_response_carries_same_kana_and_identity_mark_flags_of_the_booked_patient`・`HZ205_create_response_identity_is_that_of_the_body_patient_not_the_look_alike_without_address_or_phone_and_is_audited_without_opening_the_patient`・`REQ101_3_HZ205_list_rows_carry_their_own_patients_identity_and_flags_time_kind_status_and_memo_presence_only`・`REQ101_1_marked_patient_needs_identity_link_acknowledgement_and_the_409_carries_no_identity_information`・`REQ101_1_resend_with_the_same_request_id_and_content_returns_200_with_the_same_identity_and_writes_nothing`（#345）。画面での見せ方は T-3 で置く
- 作った対策（#368、T-2）：予約から作る受付は予約の患者で作り、開いている患者が予約の患者と違えば 409 `appointment-patient-mismatch`（この照らしは「予約の患者が来院した本人か」は守らない。上の「起こりうること」のとおり）。誤りに気づいたときの戻し：受付を取り消すと予約が予約済みに戻り、予約を登録の誤りで取り消して、正しい患者で予約し直して受け付けられる。
- 確かめている試験（T-2）：結付API `REQ101_8_after_the_return_the_appointment_can_be_arrived_again_with_the_right_patient_but_not_with_the_wrong_one`（#368）
- 作った対策（#376、T-3。画面）：予約から受付は、予約一覧の行から先に予約の患者を開き（帯2が予約の患者になる）、画面Cの中の受付の段で行う（患者を開かずに受け付ける経路を置かない）。段の見出しに対象の患者（患者ID・氏名・カナ・生年月日と年齢・性別）、「本人の確かめ」の一文、結び付ける予約（時刻・診療科・担当医・種類）と、この患者の本日のほかの予約を出す。同じ読みの患者がいる・同一人物の疑いの印がある患者では、来院した方の生年月日を入れさせ、対象の患者と合うまで受け付けられない（合わないときは直し方を出す）。電話の予約（画面AP3）も同じく、印のある患者では聞いた生年月日が合うまで予約できず、合わなければ［患者を探し直す］を出す。予約した後の残る知らせの識別情報と印は 201 の応答の値で出し、開いている患者と違えば誤りの形で知らせる。409 `appointment-patient-mismatch` では段を閉じ、別の患者を自動では開かない。別の患者を開くと入力中の段は閉じ、入力を引き継がない（`appointments.md` 13.2・13.5・13.6）。この照らしは画面だけのもので、サーバーには送らない。
- 確かめている試験（T-3）：画面 `web/src/appointments/appointments.test.tsx` の「予約から受付：患者を先に開き、識別情報で照らす」の7本（`REQ-103-1：［患者を開いて受け付ける］は先に予約の患者を開き…`・`HZ-205：同じ読みの患者がいる患者では、来院した方の生年月日を入れるまで…`・`HZ-205：印のない患者には生年月日の欄を出さず…`・`HZ-205：409 appointment-patient-mismatch は文を出して段を閉じ…`・`13.2：患者Aの予約の読み出しが遅れて届いても…` など）、「予約を作る：電話の本人の確かめ」の3本、`HZ-205：2行目を選んで［患者を開いて受け付ける］を押すと…`、「別の患者を開いたら、入力中の段を閉じる」の2本。予約API `HZ205_overdue_rows_carry_the_identity_of_the_patient_and_are_matched_by_patient_id`（#376）
- 作った対策（#823・#1273）：載せ替えの後も、取り違えの印は患者の行の氏名のますに出し、帯と窓に選んだ行の患者の識別情報を出す。予約を作る段で、同じ日にすでに予約があるという知らせが出た直後の続けての押し（1秒以内のマウスの押し・ダブルクリックの2回目以降・続けての Enter）を受けない。知らせは、開いている患者が違うと気づく手がかりの1つなので、読まれないまま2件目が入るのを防ぐ。防げない道は、下の「まだ確かめていないこと」に挙げた。
- 確かめている試験（#823・#1273）：`web/src/appointments/appointmentFrame.acceptance.test.tsx` の「【回帰】HZ-205・UI-3-10：取り違えの印（…）は、その患者の行の氏名のますにだけ…」「AP4／AP5／AP6・UI-5-1：窓の患者の枠に、…（同じ読みの別の患者の値を出さない）…」、`web/src/appointments/appointmentFrame.impl.test.tsx` の「#1273 予約を作る：同じ日の予約があると断られた後の続けての押し（REQ-101-5・HZ-205）」の「ダブルクリックの2回目（…）も、…」「キーボード：…」
- 作った対策（#820）：同じ日の予約の知らせ（#1273）を読まずに2件目が入る道を2つ塞いだ。替わった直後の押しを受けなかったら、フォーカスを知らせへ戻す（続く Enter・Space では送られない）。断られた後に予約の日を変えたら、前の日の知らせと確かめ済みの印を消す（変えた先の日にも予約があれば、その日の知らせを出す）。予約を取り消す窓で「その他」を選ぶと、必須になる理由の欄まで区画を送る。
- 確かめている試験（#820）：`web/src/patients/patientFrame.acceptance.test.tsx` の「#820 予約を作る段：同じ日の2件目を、知らせを読まずに入れない…」の全部（「順番を変えても成り立つ」を含む）、`web/e2e/patient-frame.e2e.ts` の「#820・HZ-205・UI-6-9：1366×660、最も長い氏名の患者で、同じ日の予約の知らせとボタンが送らずに見え、…」「【回帰】#820・HZ-204・HZ-205：…」「#820・HZ-205（実装者が足した試験）：…「その他」を選んだ直後に、…」
- まだ確かめていないこと：同じ日の予約の知らせ（#1273）を読まないまま2件目の予約が入る道が、1つ残る（開いている患者に入り、取り消せて履歴も残る）。1秒を超えてから、読まずに押す。PR #1288 の動作確認で見つかったほかの2つ（受けなかった押しのすぐ後の Enter・Space、断られた後に予約の日を変える）は、#820 で直した。DB の制約と API では防げない（対策の限界。`appointments.md` 10.2）。画面の生年月日の照らしは、印のない患者では出さない（`appointments.md` 13.13 の U1。本番前に、受付の段で診察券の患者IDで照らす形を見直す候補）。生年月日も同じ相手を電話で取り違えたときは照らしでも気づけない。記録を書いた後に気づいた場合は、HZ-108 と同じく M2.5 では受付を取り消せない。

### HZ-206 予約の不具合のせいで、記録の確定・受付の取消ができない、または予約と受付の食い違いが残る

- 起こりうること：予約が業務の道では起きないはずの状態にある（不具合・取り込みの誤り・管理用の接続での手直しなどで、記録のない受付に結び付いた予約が「受診済み」、予約の最後の出来事が別の受付を指す、など）。その受付について、
  - (a) 医師が記録を確定しようとする（確定で予約を「受診済み」に進める。`docs/specs/appointments.md` 6.5）、または医事職員が誤った受付を取り消そうとする（取消で予約を「予約済み」に戻す。同 6.4）。予約の食い違いを理由に、確定・取消がまるごと失敗する。
  - (b) 確定・取消は通るが、予約は想定外の状態のまま残り、予約と受付の食い違い（取り消した受付に予約の「来院」が残る、確定した受付の予約が「受診済み」にならない、など）に誰も気づかない。
- 害：(a) 医師が診察の記録を確定できず、確定した記録を次の診療で参照できない・会計連携に送れない（HZ-111 と同じく会計に反映されない）。別の患者で作った受付を取り消せず、その受付で記録・会計が続きうる（HZ-108・HZ-106 と同じ害）。正本でない予約のために、正本の記録と受付の操作が止まる。(b) 予約一覧の状態が事実と違い、職員がそれを見て「来院せず」にする・予約を取り直さないなどの誤った対応をしうる。FHIR の Appointment の状態だけを見る外部の道具では、来ていない患者を「受診あり」に数えうる（E2 の 2.3節の表の S21）。
- 対策：確定も取消も通し、予約の行は変えずに残し、食い違いを監査とログ（患者情報は出さない）で知らせる（`docs/status/decisions.md` の 344周、`appointments.md` 14節の8。区分2の設計判断。医師が確定できない・誤った受付を取り消せない害のほうが、予約の食い違いより大きいため。PR #341 の臨床安全のレビューの推奨1）。設計メモ 6.4・6.5 の「それ以外は不具合として例外にし、全体を取り消す」は、#370 の直し（`appointments.md` v0.6）でこの決定に合わせた。「受診あり」の正本は取り消していない受付で（同 3.6）、M5 は予約が `fulfilled` でも果たした受付がなければ果たしていないとする（`docs/specs/care-followup.md` 6.2）ので、(b) の食い違いは受診中断の抽出では拾う側に倒れる。食い違いが起きる道そのものは、6.2 の不変条件（DB の外部キーと、同じトランザクションでの遷移）で狭めている（HZ-204）。
- 作った対策（#368）：受付の取消（6.4）と記録の確定（6.5）で、予約が想定外の状態なら予約の行を変えずに操作を通し、監査 `reception.appointment_inconsistency_detected`（患者IDは予約の行から、対象は予約）と警告のログ（操作の種類・予約と受付のID・予約の状態の符号だけ。`ReceptionLog`）を残す。
- 確かめている試験：結付API `REQ101_8_if_the_appointment_is_in_an_unexpected_state_the_cancel_still_goes_through_the_appointment_stays_and_the_mismatch_is_audited_and_logged_without_patient_data`（取消の側）・`REQ101_8_if_the_appointment_is_in_an_unexpected_state_the_finalize_still_goes_through_the_appointment_stays_and_the_mismatch_is_audited_and_logged_without_patient_data`（確定の側。予約が `booked`・`cancelled` の2行）（#368）。どちらも、管理用の接続で出来事を足してから予約のいまの状態を動かして食い違いを作り、操作が 200 で通ること・予約の行が変わらないこと・監査が1件増えること・ログに患者情報が出ないことを確かめる。
- 作った対策（#376、T-3。画面で気づく手段。`appointments.md` 13.11 の2・13.12）：予約一覧と患者ごとの予約の行に、6.2 の不変条件に反する組（(a) 来院・受診済みで最後の出来事の受付が取り消されている、(b) 取り消していない受付がこの予約を指し、その受付が最後の出来事の受付と違うか、予約が予約済み・来院せず・取り消し）を `encounterMismatch` で返し、(b) では食い違った受付の ID `mismatchEncounterId` を返す。日ごとの一覧の応答に件数 `mismatchCount`（期間で切らない。管理栄養士は栄養指導の行だけで数える）。画面は状態の列を「要確認：受付と食い違い（予約は○○）」の文字と注意の枠で出し、見出しに件数を0件でも出し、選んでも予約の操作（受付・来院せず・取り消し）を出さず、管理者に知らせる文を出す。受付の取消で予約が戻らなかった（予約から作った受付なのに `restoredAppointmentId` がない）ときは、受付の取消を成功として出したうえで「要確認」をその場で出す。直す手順は画面で作らない（U3、#378）。
- 確かめている試験：記録の確定の側で、記録の版が確定として残ったこと（`records.record_version` の版1が下書きの版から確定されたこと）を、確定の側の試験に足した。ログに予約のメモが出ないことの確かめは、準備の予約にメモ（架空）を入れて行うようにした（取消の側・確定の側の両方。#306 の申し送り、#376）。画面で気づく手段：予約API `HZ206_arrived_appointment_whose_encounter_was_cancelled_outside_the_business_path_is_marked_mismatch_in_row_and_count`（(a)）・`HZ206_booked_appointment_still_pointed_to_by_a_live_encounter_is_mismatch_and_names_that_encounter_for_the_jump`（(b) の予約済み）・`HZ206_arrived_appointment_also_pointed_to_by_another_live_encounter_is_mismatch_and_names_the_other_encounter_for_the_jump`（(b) の別の受付。予約は来院のまま、最後の出来事の受付と別の取り消していない受付がこの予約を指す。判定の式の `ev.encounter_id IS DISTINCT FROM e.id` と、見る先の受付の選び方を1つずつ外すとこの試験が落ちることを確かめた。PR #387 のコードのレビューの必須1）・`HZ206_a_consistent_arrival_is_not_marked_and_cancelling_the_encounter_returns_the_appointment_and_reports_it`、画面 `web/src/appointments/appointments.test.tsx` の「予約と受付の食い違い・受付の取消」の4本（`HZ-206：食い違いの行は「要確認：受付と食い違い（予約は来院）」の注意の枠で…`・`HZ-206：予約から作った受付の取消では…「結び付いていた予約を予約済みに戻しました」を残す`・`HZ-206：予約から作った受付なのに restoredAppointmentId が null のときは…「要確認」を出す`・`HZ-206：予約なしの受付の取消には…出さない`）、`HZ-206：食い違いの行が「予約済み・本日」…でも、帯に受付・来院せず・取り消しの操作を出さない`、実装で足した `HZ-206：患者の予約の節でも、食い違いの行は「要確認」の文字で出し…`（#376）
- 確かめている試験（器への載せ替え。#823）：`web/src/appointments/appointmentFrame.acceptance.test.tsx` の「REQ-101-7・HZ-206：「要対応：予約日を過ぎて未処理」と「要確認：受付と食い違い」は注意の印（caution）1つだけで、…」「【回帰】UI-6-10・HZ-206：要対応・要確認の件数は、0件でも読めなくても出す（…）」「【回帰】13.4（…）：…」の食い違いの行（予約の操作を出さない）
- 作った対策（#820）：「本日」の札でも、受付と食い違う予約の行に「要確認：」を出し、その行には操作を置かない。
- 確かめている試験（#820）：`web/src/patients/patientFrame.acceptance.test.tsx` の「HZ-206：受付と食い違う予約の行は「要確認：」を出し、その行に操作を置かない」
- 作った対策（#1302）：「本日」の札に受付が出るようになっても、受付と食い違う予約は「要確認：」のままにし、受付との普通の対応に見せない（予約の行に受付の時刻を出さず、受付の行に予約の時刻を足さない）。
- 確かめている試験（#1302）：本日受付受入「TE-31：対応する受付が見つからない「来院」の予約は、…」の食い違いの行。
- まだ確かめていないこと：
  - 残すもの（本番前に必ず決める。#378）：
    - 直す手順：食い違った予約を誰がどう直すか（管理者の操作か、管理用の手順書か）。決まるまでは、職員は「要確認」の印で気づけるが、画面からは直せない（予約の操作を出さない）。
  - #308 の Appointment の変換で、受付を取り消した予約の「来院」をそのまま出すかは、#308 で決める。
  - この食い違いを残した医療機関の書き出しを取り込む道は、HZ-307 に分けた。

### HZ-207 抽出の読みを束にしたとき、応答のずれ・一部の束の失敗・切り詰め・一部の entry の失敗のまま判定し、受診の途切れた患者を拾わない

連携元を `zero`（本体）にした医療機関で、受診中断の抽出の読みを、患者100人ずつの読みの束（batch。1回の口の呼び出しで多くの患者を読む形）にまとめる（`docs/specs/fhir-read-batch.md`、ADR-0034、#417）。束にすると、1件ずつ読むときにはなかった「束の一部だけが読めた」「応答の並びが要求と合わない」状態が生まれる。設計メモ 11節の H1〜H4 をまとめた行。

- 起こりうること：
  - (a) 並びのずれ（H1）：本体または外の FHIR サーバーの不具合で、束の応答の entry（束の中の1つ1つの読み）の並びがずれ、架空の患者Aの entry に患者Bの受診が入る。
  - (b) 一部の束の失敗（H2）：台帳 300人を3つの束で読み、2つ目の束だけが 503・時間切れになる。読めた1つ目と3つ目の束の患者だけで判定し、2つ目の束の患者を「先の予定なし・受診なし」や「対象外」に数える、または作業の印を更新しない。
  - (c) 切り詰め（H3）：本体が上限（200 entry）を超えた束を、黙って先頭の 200 だけ処理して返す。
  - (d) 一部の entry の失敗（H4）：ある患者の予定の entry だけが 422（1人の件数の上限）・400 なのに、ほかの entry だけで進め、その患者の予定・受診を「ない」とする。
- 害：(a) では受診の途切れた A を「受診あり」と数えて拾わない（HZ-201〜203 と同じ「受診が途切れた患者に誰も連絡しない」害）。(b)〜(d) では読めなかった患者の判定が誤り、拾うべき患者を拾わない、または閉じるべきでない作業の印が変わる。どれも一覧は普通に出るので、職員は漏れに気づけない。
- 対策：
  - 診療支援層は束の応答を厳しく読み直し、1つでも合わなければ連携元が読めない（`ClinicalSourceUnavailableException`。抽出は `source_failed` で、読めた分も使わない）にする（設計メモ 8.2）。確かめる中身：束全体が 200 で `batch-response` であること（1）、entry の数が送った数とちょうど同じで、entry は位置で対応させること（2。(a)(c)）、すべての entry が 200 であること（3。(d)）、続きのページがないこと（4）、各 entry のリソースがその entry で求めた患者のものであること（5。(a)。違うものを黙って捨てずに読めないにする）。
  - 1件の読みでも、求めた患者でないリソースがあれば黙って除かずに読めないにする（設計メモ 8.2 の5の後段、AC6）。
  - 本体は上限を超えた束を切り詰めず、束全体を 422 にして何も読まない（設計メモ 5.4。(c)）。
  - 抽出は全部か無しか：束の失敗・時間切れは抽出全体の失敗にし、途中まで読めた結果を使わず、登録の状態・作業・作業の印を更新しない（設計メモ 8.3、`care-followup.md` 6.1 の4。(b)）。書き込みの前に、読みの結果の数が台帳の登録の数とちょうど同じであることも確かめる（8.3 の件数の不変条件。(b) の取りこぼしの守り。数しか見ないので、並べ替えのずれは HZ-208 の対策で守る）。
- 確かめている試験（#417。`tests/Zero.Api.Tests/CareSupport/Issue417SourceBatchAcceptanceTests.cs`・`tests/Zero.Api.Tests/FhirApi/Issue417ZeroExtractionBatchAcceptanceTests.cs`・`Issue417BatchAcceptanceTests.cs`）：
  - T-BB3（(a)(c)(d)、AC5）：`AC5_T_BB3_find_patients_throws_source_unavailable_when_the_batch_response_is_out_of_line`（9通り）、`AC5_T_BB3_read_histories_throws_source_unavailable_when_the_batch_response_is_out_of_line`（11通り。entry の過不足・入れ替え・別の患者の予定・受診・Patient、entry の 422・404・400、束全体の 503、batch-response でない、続きのページ、searchset でない）。
  - AC6（1件の読み）：`AC6_single_read_of_appointments_with_another_patients_appointment_is_unavailable_not_silently_filtered`、`AC6_single_read_of_encounters_with_another_patients_encounter_is_unavailable_not_silently_filtered`、`AC6_single_patient_lookup_whose_result_has_a_patient_without_the_requested_identifier_is_unavailable`、対照 `AC6_control_single_reads_without_foreign_resources_still_read_normally`。
  - T-BB4（(b)、AC4）：`AC4_T_BB4_when_one_of_three_batches_fails_the_extraction_is_source_failed_and_nothing_changes`（連携元 `zero`。患者の引き・履歴の2つ目の束の 503、履歴の束の entry の 422）、`AC4_T_BB3_one_failing_batch_out_of_three_makes_the_whole_read_unavailable_and_nothing_is_returned`（連携元の口だけ）。
  - T-BB5（(b)、時間切れ）：`AC4_T_BB5_when_the_whole_read_exceeds_its_deadline_at_the_second_batch_the_extraction_is_source_failed_and_writes_nothing`。
  - T-BA4（(c)、本体）：`AC8_T_BA4_zero_entries_is_400_and_201_entries_is_422_without_reading_or_auditing_and_200_entries_pass`。
- まだ確かめていないこと：
  - 外の FHIR サーバー（既存の電子カルテ）が `batch` を持たない・entry の数を限るときの扱いは、HTTP の連携元を作るときに決める（設計メモ 14節）。そのとき (a)〜(d) が外の相手で起きる形を、この行に足す。
  - 束の全 entry が同じ時点を読むことは約束しない（設計メモ 6.1 の2。READ COMMITTED）。読みの途中で入った受付が一部の entry にだけ見えるのは1件ずつ読むときと同じで、次の抽出で正しい側に戻る（対策の限界。害は1回の抽出の遅れに限る）。

### HZ-208 束の結果を台帳の登録へ戻す対応付けがずれ、別の患者の予定・受診で判定する

- 起こりうること：束にすると、結果の並べ替えが2か所で新しく生まれる（設計メモ 8.4）。(1) 診療支援層の `FhirRestClinicalSource` が、system（番号の種類）の合わない鍵を束から抜いた位置と、100人ずつの束の境目を数え直して元の並びに戻す。(2) 抽出（`ExtractionService`）が、Patient が返った患者（台帳の一部）だけの履歴を、台帳の登録へ戻すときにもう一度位置を数え直す。どちらかで数え直しが1つずれると、架空の患者Aの登録に患者Bの予定・受診が付く（設計メモ 11節の H10）。たとえば 100番目に「連携元で見つからない」患者がいると、101番目以降が1つずつずれる。
- 害：受診の途切れた A を「受診あり」と数えて拾わない（HZ-201〜203 と同じ害）、または来ている B を拾って職員が要らない連絡をする。応答そのものは正しく、ずれは応答を読んだ後に起きるので、束の応答の読み直し（HZ-207 の対策、設計メモ 8.2）では捕まらない。結果の数も合うので、件数の不変条件（設計メモ 8.3）でも捕まらず、職員は気づけない。
- 対策：束の結果に、答えた相手を持たせ、戻した直後の2か所で照らす（設計メモ 5.2・8.4）。
  - 結果は答えた相手（`SourcePatientKeyedLookup.Key`、`SourcePatientHistory.Patient`）を持つ。`FhirRestClinicalSource` は、`Key` を束の entry の要求から、`Patient` を束に入れた handle（患者の参照）から付ける（応答の中身から推測しない）。
  - (1) `FhirRestClinicalSource` が並びを戻した直後に、i 番目の結果の `Key`・`Patient` が i 番目の要求の鍵・handle と等しいこと、(2) `ExtractionService` が登録へ戻した直後に、登録ごとに、結果の `Key` がその登録の鍵と、履歴の `Patient` がその登録の Patient の handle と等しいことを照らす。1つでも違えば連携元が読めない（抽出は `source_failed`。書き込まない）。
  - 照らしは、並べ替えを行った関数とは別の箇所（戻した結果を受け取る側）で書き、位置の数え直しをせず、要求と結果を同じ添字で読むだけにする（並べ替えと同じ誤りを照らしが繰り返さないため）。
  - 8.3 の件数の不変条件は数の一致しか確かめないので、この危険の対策に数えない（設計メモ 15節）。
- 確かめている試験（#417）：
  - T-BB7（AC9）：架空の連携元で `AC9_T_BB7_fixture_all_six_unreadable_states_at_batch_boundaries_do_not_shift_results_between_enrollments`、`AC9_T_BB7_fixture_seeded_ledger_results_equal_one_by_one_reads`（種 41711・41712・41713）、本体を連携元にして `AC9_T_BB7_zero_source_unreadable_patients_at_batch_boundaries_do_not_shift_results_between_enrollments`、`AC9_T_BB7_zero_source_seeded_ledger_results_equal_one_by_one_reads`（種 41701。本体では `NotFound`・`KeySystemMismatch` だけを作れる）。
  - T-BB8（(2) の照らし）：`AC9_T_BB8_results_answering_a_different_enrollment_make_the_extraction_source_failed_and_change_nothing`（鍵・handle を隣の登録のものに、2つの入れ替え、1つ少ない、を引きと履歴の両方で）。
  - (1) の照らし：`AC9_find_patients_returns_one_result_per_key_in_the_same_order_with_the_answered_key_across_batch_boundaries_and_skipped_systems`、`AC9_read_histories_returns_one_result_per_patient_in_the_same_order_with_the_answered_patient_and_only_that_patients_facts`。
  - 変異で確かめた（#417 の実装の PR）：抽出で履歴を登録へ戻す位置を1つずらすと T-BB7 が落ち（照らしで `source_failed`）、照らしも外すと登録ごとの結果の違いで落ちる。`FhirRestClinicalSource` で戻す位置を1つずらすと (1) の試験と T-BB7（zero）が落ち、(1)・(2) の照らしを両方外しても T-BB7（zero）が結果の違いで落ちる。
- まだ確かめていないこと：
  - 照らしが守るのは「並べ替えのずれ」で、連携元そのものが別の患者の結果を返す誤りは HZ-207 の (a) の対策（設計メモ 8.2 の5）で守る。台帳の登録の鍵そのものが誤っている（別の患者を台帳に載せた）誤りは、この行では守らない（台帳の登録の前の確かめ。`care-followup.md` 6.5）。

### HZ-209 抽出の一覧が「連携元が読めない」のまま出ない状態が続き、職員が連携元の設定を外す・手で回す抜け道に流れる

- 起こりうること：連携元を `zero` にした医療機関で、台帳が大きい、または機械が混んでいると、抽出の読みが時間の上限を超え、一覧を開くたびに「連携元が読めない」（503 `care-source-unavailable`、`source_failed`）になる。PR #414 の測定（台帳 300人、架空）では、1人あたり約13〜17ms で、ふだんでも台帳が約600〜750人を超えると上限の 10秒に届き、混んだときは 300人でも3回中2回が失敗した（設計メモ 1節）。抽出は黙って漏らさず「読めない」と出すが（`care-followup.md` 6.1 の4）、作業の一覧が何日も出ないと、看護師・医事職員が、連携元の設定を外して台帳だけで回す、紙の名簿や表計算で手で拾い直す、などの抜け道に流れる（#416）。
- 害：抽出が動かないあいだ、受診が途切れた糖尿病の患者を誰も拾わない（HZ-201〜203 と同じ害）。抜け道では、抽出の条件・指紋・台帳の要確認（`care-followup.md` 6.7）の守りが効かず、手で拾う人の見落としがそのまま漏れになる。設定を外すと、外したこと自体が「抽出が動いている」安心材料になりうる。
- 対策：
  - 抽出の読みを束にし、本体の口の呼び出しを台帳 N 人で 3N 回からおおよそ 2×⌈N/100⌉ 回に減らす（設計メモ 3節・8.1。AC1）。
  - 時間の上限を2段にする：1回の口の呼び出しは 10秒のまま、抽出の読み全体は 30秒（設計メモ 8.3。`care-followup.md` 4.2 の「既定 10 秒」は実装の PR で直す）。超えたら今と同じく `source_failed` で「読めない」と出し、黙って漏らさない。一覧を開いた職員が待つ時間なので、これ以上は延ばさない。
  - 規模の線を測って決める：台帳 3000人（糖尿病内科の無床診療所の台帳の規模の目安。【推測】。設計メモ 1節の注）で、ふだんの負荷で抽出1回が全体の上限の3分の1（10秒）以内、台帳 300人を混んだ状態（load average 10 以上）で `completed`。収まらなければ上限を延ばさず PM に報告し、設計を見直す（AC2）。
- 確かめている試験：まだない。確かめは自動の試験ではなく、実装の PR の「確かめたこと」に書く AC2 の測定（設計メモ 12節・13.2）。あわせて T-BB1（台帳 205人の抽出が `completed` で、`ReadBatchAsync` が6回、`ReadAsync` が0回。AC1）：`AC1_T_BB1_extraction_of_205_patients_on_the_zero_source_completes_with_six_batch_calls_and_no_single_reads`。読み全体の上限 30秒は `Section8_3_the_whole_read_deadline_is_30_seconds_and_section8_1_batches_hold_100_patients`。
- まだ確かめていないこと：
  - AC2 の測定。#416 は、この測定が収まったら閉じる（設計メモ 15節の PM へ）。
  - 対策の限界：DB の障害など、束にしても「読めない」が続く原因は残る。続いたときの気づき方は、一覧の「最後の抽出の日時・結果」（`care-followup.md` 8.1 の `GET /conditions`）だけで、何日続いたら誰に知らせるか、続くあいだの手での拾い方（紙の運用の手順）は決めていない。本番前に、運用の手順書（M5 の終了条件）で決める。
  - 台帳が 3000人を大きく超える医療機関、夜間の自動の抽出は、夜間の抽出のチケットで決める（設計メモ 14節）。

### HZ-210 抽出の監査の書き込みのあいだ、同じ医療機関のカルテの閲覧が遅れる・止まる

- 起こりうること：束の読みでは、entry ごとの監査（最大 200件）を、束の読みのトランザクションの最後にまとめて書き、そのあいだ同じ医療機関の監査の連鎖のロック（監査の記録を1本の鎖につなぐための順番待ち。ADR-0012 決定1・3）を持つ（設計メモ 7節）。看護師が一覧を開いて 3000人の抽出が動いている最中に、同じ医療機関の医師が診察中の架空の患者のカルテを開くと、その閲覧の監査が連鎖のロックを待つ。2人が同時に一覧を開くと抽出が2本重なり、待ちが伸びる（設計メモ 11節の H9）。
- 害：閲覧は監査が書けるまで患者情報を返さない（ADR-0012 決定2の fail-closed）ので、ロックの待ちが時間切れになると、医師がアレルギー・禁忌・処方中の薬を画面で読めず、禁忌薬の処方やアレルギーのある薬の投与につながりうる（ADR-0012 の「この決定の意味」と同じ害）。時間切れにならなくても、診察中の画面が遅れる。
- 対策：束の上限を 200 entry にし、監査は束の最後にまとめて書いて、連鎖のロックを持つ時間を束ごとの 200件の書き込みに限る（設計メモ 5.4・7節）。束は並行にせず順に1つずつ呼ぶ（8.1）ので、ロックは束と束のあいだで手放される。線を測って決める：AC2 で、束1回でロックを持つ時間、(1) 同じ医療機関で2人が同時に一覧を開く場面の抽出の時間とロックの待ち、(2) 3000人の抽出の最中に別の職員がカルテを開く操作の応答の時間を測る。(2) の待ちによる遅れが 1秒を超える、または (1) で抽出が 30秒を超えたら、束の上限 200 を下げるか、読みの前に医療機関ごとの抽出のロックを試す形（取れなければ読まずに「抽出中」）を検討するため PM に報告する（設計メモ 12節の AC2）。線の 1秒は、診察中の画面の操作の待ちとして妥当と考えた値（【推測】。設計メモの値）。
- 確かめている試験：まだない。確かめは実装の PR の「確かめたこと」に書く AC2 の測定。
- まだ確かめていないこと：
  - AC2 の測定。
  - 閲覧が止まったときの臨床上の害は、閲覧の失敗を画面で「データがない」と見分けられること、停止時の写し（NFR-045）と紙の運用で抑える前提に立つ（ADR-0012 決定2。判断待ち #101 の仮の方針）。この行の対策は、抽出が閲覧を止める道を狭めるだけである。
  - 夜間の自動の抽出に移せば、診察の時間帯と重ならなくなる（設計メモ 14節。夜間の抽出のチケットで決める）。

### HZ-211 日付の範囲が違う読みをまとめて読み、狭い範囲の予定・受診が欠ける、または誤って件数の上限に当たる

- 起こりうること：本体の束の処理は、同じ種類の entry を集めてまとめて読み、1人の件数の上限（500件。501件目があればその entry は 422）で切る（設計メモ 6.2）。同じ束に、`date` の範囲が違う予定・受診の entry（例：架空の患者Pの `Appointment?patient=P&date=ge<広い>` と `date=ge<狭い>`）があるとき、最も広い範囲でまとめて読んで entry ごとに絞ると、患者ごとに 501件で切った広い範囲の読みからは、狭い範囲の中の件数が分からない。新しい側の狭い範囲の予定が黙って欠ける、または狭い範囲では 500件以下なのに誤って 422 になる（設計メモ 11節の H11。PR #420 の臨床安全のレビューの推奨）。
- 害：欠けた場合は、Pの先の予定や受診を「ない」と誤り、抽出の判定が誤る（HZ-201〜203 と同じ害の向きと、要らない連絡の向きの両方がありうる）。応答は 200 のままなので、HZ-207 の対策（entry がすべて 200）では捕まらない。誤って 422 の場合は、抽出全体が「読めない」になる（HZ-209 の害）。
- 今の抽出で起きるか：抽出は1回の中で、すべての患者の予定・受診を同じ基準日・同じ遡る期間（`date=ge<基準日−遡る期間>`。`care-followup.md` 6.1）で読むので、今の診療支援層の束には範囲の違う entry が並ばない。それでもこの行を置くのは、束の口（`IFhirReadPort.ReadBatchAsync`）が抽出専用ではない本体の標準 API の読みの口で（ADR-0034）、条件ごとに遡る期間を変える・別の部品が束を使うと、この道がそのまま開くため。害が「黙って欠ける」で、職員から見えないことも置く理由である。
- 対策：範囲（`from`・`to` の組）ごとに分けて読み、その結果をその範囲の entry にだけ使う。最も広い範囲でまとめて読んで絞る形は採らない（設計メモ 6.2）。束の i 番目の entry の応答は、同じ要求の1件の読みと同じにする（設計メモ 6.1 の同値の約束）。
- 確かめている試験（#417 順1。`tests/Zero.Api.Tests/FhirApi/Issue417BatchAcceptanceTests.cs` ほか）：T-BA6 の `AC8_T_BA6_appointments_with_different_date_ranges_in_one_batch_are_counted_per_range_not_cut_by_the_widest_range`、`AC8_T_BA6_encounters_with_different_date_ranges_in_one_batch_are_counted_per_range_too`、`AC8_T_BA6_entries_with_the_same_range_but_different_status_use_the_limit_before_the_status_filter`、`AC8_T_BA6_only_the_patient_with_501_appointments_is_422_with_failed_audit_and_the_other_entries_of_the_batch_are_200`。
- まだ確かめていないこと：抽出の条件ごとに遡る期間を変える設計にするときは、この行の T-BA6 が通っていることを前提に、診療支援層の束の組み方（範囲の違う entry を同じ束に並べるか）を決める。

### HZ-212 台帳に登録していない患者は、受診が途切れても拾われない

- 起こりうること：医師・看護師が、糖尿病と診断した架空の患者を、診察の後に継続管理の台帳に登録し忘れる。抽出は台帳の患者だけを見る（`care-followup.md` 3.3、REQ-801）ので、この患者が受診をやめても、対応候補に一度も出ない。
- 害：受診が途切れた患者に誰も連絡しない。台帳の数が実際より少ないことに気づかず、「継続管理をしている」ことが安心材料になる。
- 対策：管理の対象は職員が決めて登録する（F-22 の非該当側の条件。病名・処方から自動で載せない。`care.md` の「外れていたら困る前提」の1）。指標の集計（REQ-811 の1）に台帳の数と期間の登録の数を出し、責任者が月ごとに見て、登録の数が少なすぎないかに気づけるようにする。
- 確かめている試験：まだない（対策は登録の操作と集計で、集計は M5-04）
- 集計（#558）：期間の終わりの有効な登録の数と、期間に登録した数を出し、登録が少なすぎないかに気づけるようにする。台帳の患者がいなければ「何も拾いません」と出す（集計API `MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない`）。
- まだ確かめていないこと：登録の漏れを見つける手段（本体で糖尿病の病名がある患者のうち台帳にいない人を、本体の側で一覧にする、など）は作っていない。プログラムが対象を判定する形に寄るので、作るなら区分（F-22・F-23）を見直してから決める。架空の 300 人の台帳での実演（`care.md` の前提1の確かめ方）。

### HZ-213 台帳に載った患者が連携元で読めなくなり、開いた作業もないまま継続管理から外れる

- 起こりうること：既存の電子カルテ（連携元）で、架空の患者の記録が統合され番号が付け直される、使われていない記録になる、死亡になる、記録の形が崩れる。台帳の登録は古い番号のまま残り、抽出はこの患者を判定できない。開いた作業がなければ作業の印（`care-followup.md` 6.6）にも出ず、件数にしか出ない（v0.1 の形）。
- 害：受診が途切れても誰も気づかない。台帳に載っていることが「管理中」という安心材料になる（HZ-212 より気づきにくい）。
- 対策：抽出のたびに、有効なすべての登録の連携元での状態を更新し、「読める」以外の登録を、対応候補の一覧の「台帳の要確認」の欄に、登録ごとに患者番号・状態・その状態になってから最初の抽出の日つきで出す。欄から消えるのは登録を終えるか読めるに戻ったときだけ。抽出しなかった日は状態を変えない（REQ-802 の3〜5、`care-followup.md` 6.7。PR #322 の臨床安全レビュー必須1）。1人の記録の形の崩れで抽出全体を止めない（REQ-803 の9）。
- 確かめている試験（#273、#417）：継続通し `AC_6_7_enrollment_that_becomes_unreadable_in_source_is_listed_not_silently_dropped`、継続実装 `AC_6_1_3_one_malformed_record_marks_only_that_enrollment_and_other_patients_are_still_picked`・`AC_6_1_3_record_level_shape_errors_are_not_reported_as_the_source_being_unavailable`、`tests/Zero.Api.Tests/CareSupport/Issue417FixtureExtractionBatchAcceptanceTests.cs` の `AC9_T_BB7_fixture_all_six_unreadable_states_at_batch_boundaries_do_not_shift_results_between_enrollments`
- 対策（登録の側。#557）：生年月日の記録がない患者を登録させない（本人の照らしができず、一度も抽出されない登録になるため）。患者の基本情報の札「継続管理」に、読むたびに今の連携元と照らした状態で「台帳の要確認」と注意を出す（抽出を待たない）。患者は読めても、最後の抽出で予約・受診・検査の記録の形が崩れていた登録にも出す（ただの「登録あり」に見せない）。生年月日の訂正のために終えた後は「今は継続管理の対象ではありません」と登録し直しの案内を出す（`care-enrollment.md` 6.2・6.3・11.3）。
- 確かめている試験（#557）：台帳登録架空元 `EN21_patient_without_a_full_birth_date_gets_no_lookup_id_and_cannot_be_enrolled`・`EN22_search_reports_the_current_identity_state_before_any_extraction_without_birth_dates_or_names`・`EN22_when_the_source_cannot_be_read_the_ledger_is_still_returned_with_a_null_state`・`EN22_malformed_appointment_encounter_or_lab_record_is_reported_from_the_last_extraction_while_the_patient_is_readable`／台帳登録失敗 `S9_a_write_that_fails_halfway_leaves_no_enrollment_and_the_same_lookup_can_be_used_later`（途中で失敗したのに、登録できたことにしない）／台帳登録画面「CE-6 札が、今の状態を言い違えない」の全件・「11.5 登録できない患者・確かめられない患者」・「CE-4 結果が分からないとき、二重に登録しない・誤った結果を出さない」／通し（台帳登録）「CE-7・HZ-213：登録した後に生年月日を訂正すると…」
- 対策と試験（登録のときの本人の確かめの記録がない登録。#825）：札の注意に、次にすることを職種に合わせて添える（登録を終えられる職員には、終えてから登録し直すこと。ほかの職員には、医師か看護師に頼むこと。`care-enrollment.md` 13節）。継続器受入「本人の確かめの記録がない登録（identity_unconfirmed）の注意に、職種に合う次の操作を添える」
- 集計（#558）：「台帳の要確認」のいまの数（更新した抽出の日時つき。確かめていなければ「まだ確かめていない」）と、期間の終わりまでの最後の有効な抽出の数を出し、いまの欄へ降りられる（集計API `MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない`・`MT16_いまの数の日時は_その数を更新した抽出の日時で_確かめていなければnull`）。
- まだ確かめていないこと：記録の崩れは、次の抽出までは札に出ない（札は患者だけを読む）。記録が直っても、次の抽出までは注意が残る。「台帳の要確認」の欄を画面に出すこと（M5-02）。欄の件数を一覧の上と集計に出し、人の目に入るようにすること（REQ-805 の4、REQ-811 の1。M5-02・M5-04）。欄に長く残った登録を目立たせる日数は持たない（最初の抽出の日を出すだけ）。

### HZ-214 台帳の登録で患者番号を打ち間違え、別の患者を登録する

- 起こりうること：看護師が、架空の患者Aを台帳に登録するつもりで、患者番号を1桁打ち間違え、連携元の別の患者Bを登録する。連携元の番号には、本体の検査用の数字（ADR-0022）のような打ち間違いの守りがあるとは限らない。
- 害：Aは台帳にいないので、受診が途切れても拾われない（HZ-212 と同じ害）。Bは管理の対象でないのに拾われ、関係のない患者に連絡が行く。HZ-001・002 と同じ取り違えの、継続管理での新しい入口。
- 対策（打ち間違いへの守り）：登録の前に、(1) 患者番号で連携元の患者を引き、氏名・カナ・生年月日・性別・患者番号を見せ（何も書かない）、職員がその表示を読んで本人かを確かめる（REQ-801 の1・2）。**打ち間違いを止めるのは、この画面の確かめだけ**。(2) の登録の送信は (1) で見た生年月日を写して送るので、打ち間違えて別の患者Bを引いたときは、Bの生年月日を送ることになり、サーバーの照らしは一致して通る。つまり、サーバーの照らしは打ち間違いを止めない（PR #565 の臨床安全レビュー必須1）。#557 の画面では、番号を打つ入口をなくした：基本情報の札が、開いている患者の番号で引く。職員は番号を打たず、窓に出た5項目を読んで登録する。登録には、その職員が30分以内に引いた確かめの行が要り、確かめを通らない登録はサーバーが拒む（`care-enrollment.md` 3.1・6.2）。
- 対策（(1) と (2) の間の入れ替わりへの守り。打ち間違いとは別の入口）：(2) でサーバーが連携元を引き直し、その番号の患者がちょうど1人・使われている・死亡でない・生年月日が送られた値と一致するときだけ登録する（REQ-801 の1、`care-followup.md` 6.5。PR #322 の臨床安全レビュー必須2）。(1) を見た後に連携元でその番号の患者が付け替わった・使われなくなった場合を止める。
- 確かめている試験（#557）：台帳登録 `EN2_enrollment_without_or_with_a_malformed_lookup_id_is_400_and_writes_nothing`・`EN2_unknown_other_staffs_and_other_tenants_lookups_are_refused_with_the_same_answer_and_write_nothing`／通し（台帳登録）「K-20・REQ-801：診察画面から、患者を探し直さず番号も打たずに、開いている患者を台帳に登録できる…」
- 確かめている試験：(1) と (2) の間の入れ替わり・連携元の状態への守りは（#273、#308）：継続失敗 `HZ001_enrollment_with_a_birth_date_that_differs_from_the_source_patient_is_rejected_and_writes_nothing`・`HZ001_enrollment_of_inactive_deceased_ambiguous_or_missing_source_patient_is_rejected`・`HZ001_enrollment_with_a_key_system_that_differs_from_the_configured_system_is_rejected`、継続引き `AC6_T_L1_lookup_writes_one_lookup_row_and_the_audit_targets_that_row`（引いたことが記録に残る）
- 対策と試験（確かめ直した表示を読む前に登録しない。#825）：窓の［もう一度確かめる］をマウスで押した後は、読めてから0.5秒、［台帳に登録する］を押せなくし、二度押しの2回目で登録を送らない（`care-enrollment.md` 13節）。継続器受入「%sの［もう一度確かめる］をマウスで二度押ししても、似た患者のいない患者の登録は送られず、0.5秒の後に押せる」（患者を確かめられなかった後と、登録が断られた後）
- まだ確かめていないこと：API を直接使うと、打ち間違えた番号の別の患者を引いて、その人の値で登録できる（サーバーは打ち間違いを見分けない）。画面では、もともと別の患者を開いていれば、その患者を登録しうる（HZ-001）。連携元が本体でない医療機関では札を出さないので、画面からは登録できない（`care-enrollment.md` 12節）。

### HZ-215 登録の前の確かめで、同じ生年月日の別の患者を本人と取り違える

- 起こりうること：架空の患者Aと同じ生年月日の別の患者Bが連携元にいる。看護師がBの基本情報を開いたまま（または API に打ち間違えた番号でBを引き）、画面に出たBの生年月日がAと同じなので、氏名を読み飛ばして登録する。サーバーの照らし（生年月日の一致）は通る。
- 害：HZ-214 と同じ（Aが拾われず、Bに要らない連絡が行く）。サーバーでは止められず、画面の確かめだけが守りになる。これは HZ-214 と同じ限界（打ち間違いはそもそもサーバーの照らしでは止まらない。`care-followup.md` 6.5）で、この行は、その画面の確かめのうち、生年月日が同じで目で見分けにくい場合を分けたもの。
- 対策：確かめの表示で、生年月日と患者番号を氏名と同じ大きさで出す。連携元に同じ読みか同じ生年月日の別の患者がいるときは、そのことを表示に出す（REQ-801 の2・3）。台帳の登録の後、最初の連絡（REQ-807）で本人に氏名・生年月日を確かめる運用は、要求にしない（連絡の手順は医療機関が決める）。
- 対策（#557）：窓に、読みが同じ・生年月日が同じ・両方が同じ患者の人数を出す（誰かは出さない）。1人でもいるか、数えられないときは、「5項目を読み、登録する患者だと確かめた」のチェックがないと登録できず、サーバーも 422 で止める。数えられなかったものを「いません」と出さない（`care-enrollment.md` 6.1・6.2・11.4）
- 確かめている試験（#557）：台帳登録 `EN7_counts_same_kana_same_birth_date_and_both_without_the_patient_himself_and_never_shows_who_they_are`・`EN8_similar_patients_of_another_tenant_are_not_counted`・`EN9_a_similar_patient_requires_the_acknowledgement_on_the_server`／台帳登録架空元 `EN1_EN9_patient_whose_kana_gives_no_reading_key_has_null_kana_counts_and_needs_the_acknowledgement`・`EN7_similar_patients_whose_record_is_inactive_or_deceased_are_counted_too`／台帳登録移行 `EN7_the_count_excludes_the_patient_himself_and_a_count_of_zero_means_not_counted`・`EN9_any_similar_patient_or_unknown_count_needs_the_acknowledgement`／台帳登録画面「CE-1 似た患者の3つの場合を見分けて出す」／通し（台帳登録）「V-38・UI-5-1・HZ-215：…」
- 対策と試験（確かめ直した表示を読む前に登録しない。#825）：HZ-214 の「［もう一度確かめる］をマウスで二度押ししても…」と同じ。
- まだ確かめていないこと：職員が、出た人数を見て本当に見分けられるか（表示とチェックがあることまでしか確かめていない）。1文字違いの読み・聞き違いの読みは数えない。#272 の比べ方で、CASE-02 の前に「同じ生年月日の別の患者がいる患者を登録する」変種を当てる。

### HZ-216 予定の日の後に別の用件の受診や、別の用件の先の予約があると、受診が途切れた患者を拾えない

- 起こりうること：糖尿病で通っていた架空の患者が、再診の予約日に来ず、2週間後に風邪で受診する（同じ診療所の別の用件）。抽出は受診を診療科・用件で絞らない（`care-followup.md` 6.2 の決定）ので、この受診を「受診あり」と数え、C1 にも C2 にも当たらない。別の診療科の先の予約（例：眼科の検査の予約）があるときも「先の予定あり」になる。
- 害：糖尿病の継続受診が途切れていても、別の受診があるあいだ拾われない。風邪の受診で糖尿病の治療が話題にならなければ、誰も気づかない。
- 対策：絞らないことと、その限界（`limitations`）を、いつも出す（REQ-803 の8）。画面では、表の上に要点の1行（使っている条件によって「別の用件の受診や予約がある患者」か「別の用件で受診した患者」を例に入れる）、全文は表のすぐ下に畳まずに出す（`missed-lab-follow-up.md` 12.3。#562）。絞り込みは、本体の診療科のマスタと #308 の `serviceType` の変換が決まった後に別のチケットで足す（`care-followup.md` 10節）。「次回の目安」による抽出（M5-07）は、目安が糖尿病の再診の予定として残るので、この漏れを一部拾える：目安の後に別の用件で受診しただけの患者は、受診では消さずに拾う（#561。HZ-244）。目安の後の日に別の用件の**予約**があるあいだは、次回の目安の条件でも拾えない（HZ-247 の限界の文に出す）。
- 確かめている試験（#273）：継続通し `HZ_range6_visit_after_the_appointment_for_another_reason_counts_as_a_visit_and_the_limitation_is_shown`（漏れることと、限界の文が出ることを確かめる。漏れを防ぐ試験ではない）
- 確かめている試験（画面の置き場所。#562）：検査漏れ画面「12.3 K1：拾えない漏れの1行と、説明の全文（HZ-202・HZ-216・HZ-227）」（確かめた範囲は HZ-202 と同じ。検査の条件だけを使うときは、1行の例は「受診の途切れた患者」になり、別の用件の受診は例に出ない）
- 集計（#558）：画面K9の上の説明で、拾えない型があることと、いまの条件での説明への導線を出す。
- まだ確かめていないこと：漏れそのもの（対策の限界）。診療科での絞り込み。単科の診療所（一般内科・糖尿病内科）では、診療科で絞っても同じ科の別の用件の受診は区別できない。用件で区別するなら、予約の種類か「次回の目安」（M5-07）を使うことになる。

### HZ-217 同じ予定の記録の日時だけを変えて取り直し、また来なかったとき、新しい作業にならない

- 起こりうること：対応済みで閉じた架空の患者の予約を、連携元で、予約を作り直さずに同じ記録の日時だけ先に変えて取り直す。患者がまた来ず、予約の状態も「予約済み」のまま放っておかれる。事実の指紋は最後の予定の参照と状態だけで、日時を含まない（`care-followup.md` 6.4、`ExtractionRules.Fingerprint`）ので、前の作業を作ったときと同じ指紋になり、新しい作業ができない。
- 害：受診が途切れた患者が、拾い直しの日数（既定は使わない）がたつまで拾われない。「閉じた後も残っている患者」の欄には出る（REQ-804 の4）ので、黙っては落ちないが、作業の一覧には出ない。
- 対策：「閉じた後も残っている患者」の欄に出す（S27 を黙って落とさない）。欄の件数を一覧の上と集計に出す（REQ-805 の4、REQ-811 の1）。指紋に予定の開始日時を入れることは、PR #335 の臨床安全レビュー推奨1として #340 に記録してある。#308 で予約の取り直しの表し方（作り直すか、同じ記録を更新するか）を決めるときに直す。ZERO 本体が連携元のときは、予約日を過ぎた予約の変更を 409 `appointment-overdue` で止めている（HZ-201）ので、過ぎた予約の日時を書き換える道は狭い。次回の目安の条件（#561）は、拾い直しを指紋でなく目安の組（目安とその日）で決めるので、この漏れの影響を受けない。ただし C1・C2 だけで拾う患者では、この項目のまま。
- 確かめている試験：まだない（欄に出ることは継続通し `HZ203_S27_done_task_with_same_facts_is_not_repicked_but_shown_as_still_matching_after_close` で確かめているが、日時だけ変えた場合の試験はない）
- まだ確かめていないこと：指紋に日時を入れる直し（#340）。既存の電子カルテが連携元のとき、予約の取り直しをどう表すか。

### HZ-218 C2 の日数が医療機関で1つなので、受診の間隔が違う患者を早く・遅く拾う

- 起こりうること：C2 を 42日に設定した診療所で、8週ごと（56日）に通う架空の患者が、毎回の予約の前に拾われる（予定を立てていない場合）。逆に 180日に設定すると、4週ごとに通う患者は5か月近く拾われない。
- 害：早く拾う側では、要らない連絡が増え、職員が一覧を読み飛ばすようになる（アラート過多。Notion 11）。遅く拾う側では、受診の途切れに気づくのが遅れる。
- 対策：C1（予定の超過）を主に使い、予定のある患者は予定の日を基準に拾う。C2 は予定を立てていない患者の受け皿にする（REQ-803 の1、`care.md` の「外れていたら困る前提」の2）。値の候補を2つ（42日・180日）出典つきで出し、設定の既定は使わない（ADR-0014）。患者ごとの間隔は「次回の目安」による抽出（REQ-813。#561）で扱う：患者ごとの目安の日から数えるので、間隔が違っても同じ日数だけ遅れて拾う。
- 確かめている試験（#561）：目安抽出拾い `NB15_with_4_8_and_12_week_intervals_everyone_is_picked_n_days_after_the_guide_while_the_last_visit_alone_picks_too_early`（4・8・12週の架空の3人。次回の目安では全員が目安の日から N 日後、C2 だけでは間隔の長い患者を早く拾う）
- 架空の集団で数えた結果（#559 の報告 `docs/research/care-followup-through-report.md` 2.3節。製品の判定の関数に、4週・8週・12週ごとに通う34・33・33人を1日ずつ当てた。自動の試験ではない）：C2 が42日だと、通い続けている8週・12週ごとの66人を、次の受診の前に拾った（予約のある人は、来院の前に一覧を開いたとき）。90日だと最大6人、180日だと0人。来なくなった4週ごとの患者で予約のない人を拾うのは、90日で62日、180日で152日遅れた。1つの日数では、早すぎと遅すぎを両方は避けられない。次回の目安（14日）と予定の超過（14日）を組で使うと、早すぎは0人、遅れは全員14日だった。
- 対策（今日の予約。#1177）：上の数え方では、予約がある100人では、来院の前に開くと66人を拾っていた（#1177 で拾わなくした）。予約がない100人でも66人を拾い、これは今も変わらない（数え直しはしていない）。C2 は、今日来るはずの予約がある患者を、その日は拾わない（`care-followup.md` 6.3）。開いている作業があれば、印の文に「今日の予約があり…」と出し、「先の予約がない」と読んで、その日に来る患者へ電話しないようにする。
- 確かめている試験（#1177）：当日の予約 `AC1_a_patient_with_an_appointment_today_and_no_visit_yet_is_not_picked_by_C2_while_a_patient_without_one_is`・`AC1_AC2_a_patient_with_no_visit_in_the_lookback_is_not_picked_on_the_day_of_the_appointment_but_on_the_next_day`・`AC1_AC2_today_ends_at_midnight_in_japan_time`・`AC1_AC2_with_the_overdue_condition_in_use_the_patient_is_held_on_the_day_and_picked_by_C2_on_the_next_day`・`AC3_with_two_appointments_today_the_patient_is_held_only_while_one_of_them_is_still_expected`・`AC5_with_both_conditions_an_appointment_today_holds_only_the_C2_reason`／当日の予約順番 `ORDER_in_any_order_…`（種3つ）／当日の予約本体 `AC1_AC2_AC3_with_the_main_system_as_source_…`／当日の予約実装 `The_mark_says_there_is_an_appointment_today_only_while_the_patient_is_still_expected`
- まだ確かめていないこと：#1177 で直した後の、同じ集団での数え直し。人数の割合と来院のずれは実験で置いた値で、実際の診療所での割合は分からない。予約を取っていない患者は、今も間隔の長い人を早く拾う。目安を記録していない患者は、今も C2 に頼る。

### HZ-219 まだ条件に当たる患者の作業を、「受診を確かめた」で閉じる

- 起こりうること：看護師が、架空の患者Aの作業を開き、別の患者Bの受診を見てAが受診したと思い込み、「受診を確かめた」で閉じる。Aはまだ条件に当たっている。
- 害：事実の指紋が変わらないので、拾い直しの日数を使わない既定では、Aの作業は二度と作られない。「閉じた後も残っている患者」の欄に出るだけで、担当はいない（HZ-203 の S27 の形に、取り違えの入口が加わる）。
- 対策（#561 で変えた形）：「受診を確かめた」を選べるかは、サーバーが1つの決まりで決め、`visitConfirmable` で画面に返す。次回の目安で拾った作業では、先の予約か、作業を作った日以後の受診を、抽出が確かめたときだけ。ほかの条件だけで拾った作業では、「条件に当たらなくなった」の印があるとき（または同じことを確かめたとき）。印も、拾った理由が残っているあいだは付けない（`next-visit-follow-up.md` 5.4・5.5）。
- 対策：「受診を確かめた」は、作業に「条件に当たらなくなった」の印（連携元の事実から付く）があるときだけ選べる（REQ-809 の1）。欄の件数を一覧の上と集計に出す（REQ-805 の4、REQ-811 の1）。
- 確かめている試験（#556）：継続画面API `OUTCOME1_visit_confirmed_is_accepted_only_when_the_task_is_marked_no_longer_matching`（サーバーで 422 `outcome-not-allowed`）、継続画面 `REQ-809-1・HZ-219：閉じ方に既定を置かず、選べない閉じ方は隠さず押せない形で理由を出す`
- 確かめている試験（#561）：目安抽出場面 `NB10_each_scene_of_the_table_gives_its_mark_its_way_to_close_and_what_the_next_extraction_does`（場面ごとに 200 か 422 か）・`NB10_scene_16_a_task_that_could_be_confirmed_loses_that_when_the_patient_cannot_be_judged_and_the_others_are_still_written`／目安抽出DB `Db_allows_a_found_visit_or_booking_only_on_a_missed_visit_task_that_was_judged`／目安抽出順番 `NB13_…`／継続画面 `#561・HZ-219：…`（印があっても `visitConfirmable` が偽なら選べず、理由の文が出る）
- 対策（画面。#561、`next-visit-follow-up.md` 12.3）：閉じる窓は、選べない理由を場合ごとに書き分け、受診中断の条件を1つも使っていないと分かっているときと、台帳の登録を終えたときは、［抽出し直す］を案内しない。次回の目安の漏れが残るときは、今の事実と「閉じた後：」を知らせ、受診の日付がなければ受診があったとは書かない。422 で断られた後は、閉じていないことと選び直すことを出す。
- 確かめている試験（画面と文。#561）：目安閉じる画面「4.1「受診を確かめた」を選べない理由（HZ-219）」の各試験・「4.2 の1段落目（S1）：受診の日付がないのに、受診があると読める文を出さない（HZ-219）」の各試験・「「受診を確かめた」が 422 で断られた：…」／目安画面実装「R1 の後半：受診中断の条件を1つも使っていないとき、効かない［抽出し直す］を頼まない（HZ-219）」の各試験／目安抽出文 `The_text_of_the_mark_only_says_what_was_confirmed`・`S2_2_a_booking_cancelled_after_the_last_extraction_leaves_the_visit_confirmable_without_any_visit_and_a_new_task_is_created`／通し（目安）「V-51：K6 で、…」（知らせの全文と閉じ方の並びが、低い画面でも見える）
- 対策（今日の予約。#1177）：C2 が今日来るはずの患者を拾わなくなっても、開いている作業の印は、来院が確かめられるまで外さず、「受診を確かめた」では閉じられない。ほかの条件で拾った作業でも、受診の後にまた C2 の日数がたっていれば同じ（`next-visit-follow-up.md` 5.4・5.5、5.7 の31〜35）。
- 確かめている試験（#1177）：当日の予約 `AC4_on_the_day_of_the_new_appointment_the_open_task_keeps_its_mark_and_cannot_be_closed_as_visited_until_the_patient_comes`（その後に受診・来院せず・取り消し・翌日）・`AC4_an_appointment_marked_as_arrived_without_a_visit_record_does_not_clear_the_open_task`（未確定と、来院の印だけの予約）・`AC5_the_mark_of_a_task_picked_by_the_guide_on_the_day_of_an_appointment_is_unchanged`／当日の予約順番 `ORDER_in_any_order_…`／当日の予約実装 `A_task_whose_patient_lapsed_again_cannot_be_closed_as_visited_just_because_of_an_appointment_today`（予定の超過・次回の目安で拾った作業）・`The_mark_says_there_is_an_appointment_today_only_while_the_patient_is_still_expected`・`The_mark_of_a_task_picked_by_the_overdue_condition_also_says_there_is_an_appointment_today`
- 対策と試験（閉じる窓の理由の文。#1058）：今日の予約がある患者では「先の予約がなく」と書かず、今日の予約の受診がまだ確かめられていないと書く（印の文と食い違わないように）。画面の窓の試験「REQ-809 HZ-219：今日の予約がある患者では、…」（`visitWindowText.test.tsx`）、通し「#1058：K6 で、…今日の予約がある患者…」。
- 残る危険（#561）：閉じる窓の知らせを読んでも、最後の抽出の古い値のまま「受診を確かめた」で閉じられる（画面は知らせるだけで、選ぶことは止めない）。目安の後に予約がある・来院しなかった予約がある状態（目安が「予約なし」でない）では、知らせ自体が出ない。どちらも、抽出の印が古いまま閉じられるという前からある形（HZ-225）。
- 残る危険（#561）：来院しなかった予定だけの条件（C1）で拾った作業は、その予定が後から「取り消し」「誤登録」に直されると、受診がなくても「条件に当たらなくなった」になり、「受診を確かめた」で閉じられる（`next-visit-follow-up.md` 14節の1）。
- 集計（#558）：対応済みの数は閉じ方の内訳と並べ、「受診した人数ではありません」を出す。閉じ方ごとに一覧へ降りられる（集計API `MT8_期間のすべての数から降りた一覧の行の数が一致し_件数と行の形は変わらない`）。
- まだ確かめていないこと：「その他」で閉じる道は残るので、同じ取り違えは「その他」とメモでは起こりうる（メモ必須で、何を確かめたかが後から読める）。

### HZ-220 作業を閉じるときに、台帳の登録まで誤って終える

- 起こりうること：看護師が、架空の患者Aの作業を「他院へ移った」で閉じるとき、「台帳の登録も終える」を選ぶ。実際には紹介状を書いただけで、Aは戻ってくる予定だった。または、K1 の「台帳の要確認」の氏名のない行（連携元で読めない患者）で、患者IDを読み違えて別の患者Bの登録を終える（K8）。
- 害：台帳を終えた患者は、以後の抽出で拾われない（受診が途切れても誰も気づかない）。作業を閉じるだけなら「閉じた後も残っている患者」の欄に出るが、台帳を終えるとその欄にも出ない。
- 対策：台帳を終えるのは `care.enrollment.manage` を持つ職員（医師・看護師）だけで、サーバーが確かめ、持たなければ 403 で作業も台帳も変えない（版の食い違いより先に返す。`care-followup.md` 8.5・12.11 の6）。閉じるダイアログでは「終える」「終えない」に既定を置かず、選ぶと閉じる内容の要約に台帳を終えることを書く（12.7 の K6）。台帳の版は K2 に描いた応答から送り、古ければ 409 で何も変えない。K8 は氏名を出せないので、患者ID・連携元での状態・その日・主担当・登録の開始日を出し、「本体か連携元で患者IDを確かめてから終えてください」と書く。理由は既定なし（12.7）。検査漏れの作業を閉じる窓は、「終える」を選ぶと、結果のない指示が残っていても拾わず、「閉じた後も残っている患者」にも出ないことを書く。K8 は、残る作業の全部と、受診の途切れも結果のない検査の指示も拾わなくなることを書く（`missed-lab-follow-up.md` 12.6・12.7。#562）。誤って終えたときは、登録し直せば、前の登録で閉じた作業に抑えられずに、条件に当たる患者を拾う（#1019。HZ-203）。
- 確かめている試験（#556）：継続画面API `END1_close_with_end_enrollment_closes_the_task_and_ends_the_enrollment_together_with_two_audit_records`・`END3_a_clerk_without_enrollment_manage_gets_403_before_any_conflict_and_nothing_or_audit_is_written`・`END4_a_stale_enrollment_version_is_409_and_neither_the_task_nor_the_enrollment_changes`・`ORDER_close_with_end_enrollment_in_any_order_never_leaves_only_one_of_task_and_enrollment_changed`、継続画面 `REQ-809-1・12.7：他院へ移った＋台帳も終える`・`REQ-809-1：care.enrollment.manage を持たない職員には、台帳を終える選択を出さず`・`K8：台帳の登録を終える`
- 確かめている試験（#562）：検査漏れ画面受入「拾う：選び直すたびに文が替わる（予約あり → 他院へ移った → 終える → 終えない → その他）。理由の外の指示が1件」（「終える」で拾わないと書き、拾うと読める文が消える）／検査漏れ画面「連携元で読めなくなった患者：要確認の欄と、登録を終える窓（K8）に、2つの作業が出る。拾わなくなることも書く」・「「他院へ移った」と「終える」を選ぶと、閉じる内容に、もう一方の作業が開いたままだと書く」／検査漏れ抽出 `LM7_a_patient_enrolled_again_is_picked_again_and_the_still_matching_mark_never_points_to_the_previous_enrollment`（終えている間は拾わず、登録し直すと拾う）
- 対策と試験（#557）：登録を終える入口が、患者の基本情報の札にも増えた。窓は K1 と同じ部品で、患者（氏名・生年月日・患者ID）と、登録・主担当・開いた作業・起きることを出す。誤って終えた後は、札に「今は継続管理の対象ではありません」と終えた登録・終えた職員が出て、そこから登録し直せる。遅れて届いた登録の送り直しは、終えた登録を生き返らせない。台帳登録 `EN6_a_late_resend_after_the_enrollment_ended_does_not_revive_it`／台帳登録画面「11.6：終える窓は、開いている患者・登録・主担当・開いた作業・起きることを出し…」・「11.6：生年月日が違う登録を終える窓には、別の患者のものだったおそれを出す…」・「CE-6：終えた登録だけのときは、対象でないことと…」／通し（台帳登録）「V-39・UI-5-1：…」
- 対策と試験（次回の目安。#561）：受診中断の作業を閉じる窓でも、次回の目安の漏れが残るとき（目安の後に予約がなく、日数を過ぎている）は、「台帳の登録も終える」と、次回の目安の後の予約がないままでももう拾わず「閉じた後も残っている患者」にも出ないと書く。目安閉じる画面「%s：閉じ方を選び直すと文も変わる（…）」・「「終える」を選んだ後にほかの閉じ方へ替えたら、登録を終える文を残さない（…）」／目安抽出文 `When_the_enrollment_has_ended_nothing_is_picked_nor_listed_after_the_close_even_after_the_repick_days`（文のとおりに、拾わず欄にも出ない）
- 対策と試験（K8 の患者IDの読み違い。#825）：氏名を出せない患者の窓では、患者IDを独立した行に出し、その下に連携元での状態、患者の枠の下に注意を置く。通し（継続器）「#825・UI-5-1：K1 から開く登録を終える窓で、患者IDが独立した行に出て…」（1366×660、看護師）
- まだ確かめていないこと：終えた台帳を元に戻す操作はない（登録し直す）。受診中断の作業を閉じる窓は、次回の目安の漏れが残るとき以外は、終えると拾わなくなる文を出さない（いつも出すのは検査漏れの作業の窓と K8）。「他院へ移った」の判断そのものの誤り（画面では防げない）。

### HZ-221 連携元を読めない患者・亡くなった患者が、「受診なし」「予定なし」の患者に見える

- 起こりうること：連携元が止まっている、患者IDが連携元に見つからない、本人の照らしに合わない、などで患者の予定・受診を読めない。画面が、読めなかったことを「最終受診：なし」「予定なし」と出し、職員が「長く来ていない患者」として電話をかける（または、もう通っていないと判断して閉じる）。連携元で死亡の記録がある患者を、ふつうの未受診の患者として扱い、家族に受診を勧める電話をかける。
- 害：読めない患者について誤った判断で作業を閉じる、または連絡する。亡くなった患者の家族に受診を促す連絡が行く。
- 対策：API は読めなかったとき `readable=false` と、決まった値の `unreadableReason` を返す（`care-followup.md` 12.11 の8）。画面は値でなく `readable` で出し分け、最終受診・予定・電話番号を「分かりません（連携元を読めません）」と出して理由を文で添える。読めた患者の「受診なし」は「受診なし（400日以内）」と期間つきで出す。連携元での状態が「読める」以外（死亡・使われていない）の患者は、氏名と電話番号の隣に同じ状態の文を出す（12.5）。連携元に死亡の記録がない構成（本体）では、条件の限界の文に「亡くなった患者も台帳を終えるまで拾われる」と出す（表の上は要点の1行だけで、この文は表のすぐ下の、畳まない全文に出る。`missed-lab-follow-up.md` 12.3。#562）。検査だけを読めないときも、「検査の指示はありません」「0件」とは書かず、読めないわけを出す（同 12.5）。
- 確かめている試験（#556）：継続画面API `UNREADABLE1_when_the_source_is_down_detail_and_list_say_unreadable_with_a_reason_from_the_closed_set_and_never_look_like_no_visit`・`UNREADABLE2_every_unreadable_reason_the_api_returns_is_one_of_the_agreed_values`・`UNREADABLE3_a_deceased_patient_is_readable_and_carries_the_source_state_so_the_screen_can_show_it_next_to_the_name`、継続画面 `12.11-8：連携元を読めなかった行は`・`12.11-8：連携元を読めない作業では`・`12.5：連携元での状態が「読める」以外の患者は`・`12.7：連携元を読めないときの予約の候補は`
- 確かめている試験（#562）：検査漏れ画面「読めない理由 %s（患者 %o）：わけを書き、「指示はありません」と読ませない」（9通り）／検査漏れ印 `LM10_the_detail_does_not_show_orders_of_a_patient_who_cannot_be_read_even_after_the_enrollment_ended`（死亡・使われていない記録・本人の照らしに合わない・連携元を読めないとき、指示の一覧と件数を 0 でなく `null` で返す）
- まだ確かめていないこと：亡くなった患者も拾われるという文は、表の上の1行の例に入らないので、下の全文を読まないと気づかない。本体が連携元のとき、亡くなったことが本体に記録されないため、死亡の印が出ない（HZ-213 と同じく、台帳を終える運用に頼る）。読めない状態が長く続くときの知らせ（HZ-209）。

### HZ-222 患者の食い違いで書き込みが拒まれた後、同じ入力を別の患者へ送り直す

- 起こりうること：看護師が、架空の患者Aの作業の画面で連絡の記録を入れて送る。その間に画面が別の作業（患者B）の応答で描き直されていた、または一覧の古い行の値で送ったため、サーバーが 409 `patient-mismatch` で拒む。画面が入力を残したまま読み直すと、Bの作業の画面にAについて入れた内容（電話の結果・メモ）が残り、そのまま［記録する］を押すとBの記録になる。
- 害：別の患者の連絡の記録が残る（電話がつながった・本人が受診を望まない、などの誤った記録）。その記録をもとに作業が閉じられ、Bの受診の途切れが見逃される。
- 対策：409 `patient-mismatch` の後は、書式を閉じて入力を捨て、送り直す道を作らない（`care-followup.md` 12.8）。書き込みの `patientKey`・`expectedVersion` は、いま K2 に描いている応答から取り、一覧の行の値を使わない。応答の作業のIDと患者の鍵が頼んだものと違えば中身を出さない。読みの回の印で、古い読みの応答を描かない（HZ-006・HZ-007）。サーバーは患者の鍵を作業に照らして拒む（8.5）。
- 確かめている試験（#556）：継続画面 `HZ-006：409 patient-mismatch の後は、書式を閉じて入力を捨て`・`HZ-006：書き込みの本文の patientKey と expectedVersion は`・`HZ-006：応答の作業の ID・患者の鍵が、頼んだものと違うときは`・`HZ-007：作業 A の読みを止めて作業 B を開き`
- まだ確かめていないこと：本物のブラウザでの通しの試験（CASE-02 の e2e。開発用のアプリの構成では試験用の連携元を使えないため、#556 では作っていない）。

### HZ-223 検査は済んでいるのに「結果なし」と拾われ、患者をもう一度呼ぶ・採る。または、結果がないのに「結果を確かめた」で閉じる

- 起こりうること：
  - 架空の患者Aは指示どおり採血していて、結果は届いているが、「照合できなかった結果」の一覧に残っている（または、患者だけに結び付いて指示に結び付いていない、検査会社からまだ届いていない）。抽出は「結果なし」と拾い、看護師が「検査に来てください」と電話する。一覧に残った結果が緊急の印のものでも気づかない（HZ-524）。
  - 逆に、基準にした受診の取り消しや日数の設定の変更で条件から外れただけの作業を、結果が付いたと思って「結果を確かめた」で閉じる。
- 害：要らない採血と来院。緊急の値の見落とし。逆の側では、結果のない指示が「済み」になる。
- 対策：
  - 「検査をしていない」と書かず、「結び付いた結果がない」とだけ書く。開いた作業の詳細に、「患者に連絡する前に確かめること」を件数によらずいつも出す（照合できなかった結果、指示を選ばずに結び付けた結果、指示の中身。`missed-lab-follow-up.md` 12.4）。患者だけに結び付いた報告の数 `resultsWithoutOrderCount` を出し、0件でも「まだ照合できていない結果は、この数に入りません」と添え、読んでいないときは「分かりません」とする。限界の文にも出す（7.1 の5）。
  - 確定した日が400日より前の指示でも、その結果を読み落とさないよう、報告は患者ごとの最も早い確定日から読む（4.4）。
  - どの指示の結果か読めない形の参照を持つ報告は、「指示のない結果」と数えず、その患者を「台帳の要確認」に出して拾わない（「実装で決めたこと」）。
  - 「結果を確かめた」（`lab_resolved`）で閉じられるのは、理由の指示がすべて、結果が結び付いたか終わったと抽出が確かめたとき（`lab_reasons_resolved`）だけ。サーバーが 422、DB の CHECK も拒む（5.4・5.5）。台帳の登録が終わった作業も、サーバーが 422 にする。期間の外に出て確かめられない指示は「当たらなくなった」としない。
  - 日数を変える画面（#1057）で、「検査会社から結果が届くまでの日数より短くすると、結果を待っている指示も拾う」「照合できなかった結果に残っている患者も拾う」を畳まずに出し、確かめの窓にも効き方を書く。例や勧める日数は出さない（ADR-0014）。
- 確かめている試験（日数の設定の画面。#1057）：継続管理設定画面「保存したことがなければ2つとも「使わない」で、日数の欄は空・押せず、例の日数を出さない。説明を畳まずに出す」・「確かめの窓は［やめる］にフォーカスを置き、今の値・新しい値・理由・効き方を出す。…」／通し（継続管理設定）「#1057：管理者が継続管理の日数の設定を見て変えられ、…」（1366×768・1920×1080 で開いた直後に、説明の文が全部見える）
- 確かめている試験（拾いすぎの側）：検査漏れ抽出 `LM1_only_active_orders_are_judged_and_only_reports_that_carry_a_result_count_as_a_result`／検査漏れ本体 `LM1_LM9_a_real_order_without_a_result_is_picked_up_after_14_days_and_the_marks_follow_linking_and_unlinking_of_the_result`・`LM1_a_real_order_finalized_450_days_ago_for_a_day_within_400_days_is_picked_up_without_a_result_and_not_with_a_result_collected_before_400_days`・`LM1_LM5_reports_are_read_from_each_patients_earliest_finalized_active_order_when_it_is_before_400_days`／検査漏れ参照 `A_report_whose_order_reference_cannot_be_read_is_malformed_and_never_counted_as_a_result_without_an_order`（12通りの形）・`A_patient_whose_report_points_to_an_order_in_an_unreadable_form_is_listed_for_checking_and_not_picked_as_having_no_result`／検査漏れ印 `LM9_reports_linked_to_the_patient_without_an_order_are_counted_separately_and_never_as_a_result_of_the_order`・`LM11_the_texts_of_a_missed_lab_task_never_use_the_words_of_a_missed_visit_and_the_stored_reason_does_not_change_with_the_setting`（作業の文に「検査をしていない」「検査を受けてください」「推奨」が出ない）／検査漏れ画面受入「HZ-223：患者に連絡する前に確かめること（12.4）」（3職種 × 件数 1・0・`null`）・「LM-4：検査の中身と、してはいけない言い方が画面に出ない」／検査漏れ画面「まとまり3つと、結果の言葉4つが別々に出る。確かめられない指示を「結び付いた結果がない」と出さず、日付は拾ったときのものと書く」／通し（検査漏れ）の V-16（看護師・医事職員で、確かめることの3項目が開いた直後に見える）
- 確かめている試験（結果がないのに閉じる側）：検査漏れ印 `LM9_a_task_that_dropped_out_of_the_condition_without_a_result_cannot_be_closed_as_resolved_and_is_picked_again_after_cancelling`（受診の取り消し・日数の変更）・`LM9_one_order_with_a_result_and_one_that_dropped_out_without_a_result_is_not_resolved`・`LM9_a_reason_order_that_left_the_400_days_is_shown_as_unknown_and_never_as_no_longer_matching`／検査漏れDB `LM9_db_refuses_an_outcome_of_the_other_kind_an_unresolved_lab_resolved_and_lab_values_on_a_missed_visit_task`／検査漏れ画面受入「LM-9：「結果を確かめた」を選べない理由（12.6 の表。上から最初に当たるもの）」
- 確かめている試験（照合できなかった結果を開く道。#713）：一覧画面「%s：作業の画面の文が替わり、一覧の上に探している患者の氏名・カナ・生年月日…」「一覧が0件なら、まだ届いていないことがあるので検査会社に問い合わせるよう…」「全体が上限（500件）を超えたら、見つからなくても残っていないとは限らないと出す…」「管理栄養士にはボタンを出さず、確かめてもらうよう書く」／通し（検査漏れ）「LI-V2・LI-V7：作業から開いた「照合できなかった結果」で…」。K2 の項目1は、#713 で「画面がまだありません」から［照合できなかった結果を開く］に替わった。
- まだ確かめていないこと：
  - 一覧に残った結果を、作業の患者のものだと気づけるかは、職員の目に任せる（表記の違う氏名の結果が抜けるので、画面は絞り込まない）。一覧の上限（500件）を超えた分は出ない（超えたことは注意で出す）。検査会社からまだ届いていない結果は、一覧からは分からない。
  - 日数の設定の画面の説明を読まずに短い日数を入れることは、画面では止められない。検査会社から結果が届くまでの日数はシステムが知らないので、短すぎるかは判定しない。
  - 案内を読まずに電話することは、画面では止められない。抽出の後に結び付けが取り消された作業は、サーバーは「結果を確かめた」で閉じるのを通す（画面が止める。通すのは登録が有効なときだけで、次の抽出で拾い直す）。

### HZ-224 受診中断の開いた作業、前に閉じた作業、別の指示で開いた作業のせいで、検査漏れが拾われない・見えない

- 起こりうること：架空の患者に、受診中断の作業が既に開いている、別の指示の作業を対応済みで閉じている、または先に当たった指示の作業が開いている。重複を防ぐ数え方が患者ごとだと、新しい検査漏れが「対応中」「対応済み」に埋もれる。先の指示に結果が付いて「当たらなくなった」と出た作業を後回しにすると、後から当たった指示の漏れが誰の目にも触れない。
- 害：結果のない指示に誰も気づかない。
- 対策：作業の種類を分け、開いた作業は患者・種類ごとに1つにする（`missed-lab-follow-up.md` 2.6）。片付いたかを、患者のいま有効な登録の対応済みの作業で、指示ごとに決める（5.3）。作業の理由の外で当たっている指示の数（`uncoveredOrderCount`）を、どの印の作業でも一覧と詳細に出す（5.2・12.3）。「閉じた後も」の列が別の登録の作業を指すことは、DB の外部キーも拒む。
- 確かめている試験：検査漏れ抽出 `LM6_a_missed_lab_task_is_opened_next_to_a_missed_visit_task_and_closing_one_does_not_change_the_other`・`LM7_a_task_closed_as_done_suppresses_the_same_order_shows_it_as_still_matching_and_lets_another_order_through`・`LM7_a_patient_enrolled_again_is_picked_again_and_the_still_matching_mark_never_points_to_the_previous_enrollment`／検査漏れ印 `LM9_an_order_that_became_overdue_after_the_task_is_counted_and_shown_and_is_picked_after_the_task_is_closed`・`LM9_an_order_settled_in_the_previous_enrollment_is_counted_outside_the_task_that_stayed_open_after_enrolling_again`／検査漏れ順番 `LM14_after_every_extraction_each_overdue_order_is_in_the_open_task_or_counted_outside_it_or_settled_in_the_current_enrollment`（種4つ。抽出の直後に、当たる指示のどれもが、開いた作業の理由・理由の外の数・同じ登録の対応済みの作業のどれかにあることを、設計メモの文から数え直して比べる）／検査漏れ片付き `An_order_settled_by_an_earlier_closed_task_is_not_picked_again_after_a_later_task_for_another_order_is_closed`（逆の側。片付けた指示を拾い直さない）／検査漏れDB `LM7_db_refuses_a_still_matching_mark_that_points_to_a_task_of_another_enrollment`／検査漏れ画面「12.3 K1：抽出の後の印」（印と、理由の外の数の7通り）
- まだ確かめていないこと：
  - 対応済みで閉じた指示は、当たり続けていても新しい作業にならず、「閉じた後も」の欄に出るだけ（この欄の行には担当がいない。HZ-203）。
  - 順番の試験の患者は2人（登録し直しの場面は1人）で、受診中断の条件は使っていない。両方の種類が混じる順番は、書き出しの試験（検査漏れ出入 `LM14_…`）で参照が崩れないことだけを見ている。

### HZ-225 検査漏れだけを使う設定で抽出が動き、受診中断の作業に「当たらなくなった」と付いて閉じられる

- 起こりうること：医療機関が受診中断の条件を「使わない」に戻し、検査の結果なしだけを使う。受診中断の判定が空の条件で動き、開いている受診中断の作業に「条件に当たらなくなった」の印が付く。看護師が「受診を確かめた」で閉じる。逆（受診中断だけを使う）では、検査漏れの作業に同じことが起きる。
- 害：受診が途切れたままの患者・結果のない指示が「済み」になり、誰も連絡しない。
- 対策：使っていない条件の種類の作業の印・「閉じた後も」の列・件数には触らない。台帳の登録が終わった患者の「管理対象から外れた」だけは、種類によらず付ける（`missed-lab-follow-up.md` 5.4）。
- 確かめている試験：検査漏れ抽出 `LM8_an_extraction_that_uses_only_one_kind_leaves_the_tasks_and_still_matching_marks_of_the_other_kind_untouched`（両方の向き。作業の行の全部の列と「閉じた後も」の列が前のまま。検査漏れだけを使った後も、受診中断の作業を「受診を確かめた」で閉じられない）・`LM8_when_the_condition_is_turned_off_or_unreadable_the_remaining_task_says_so_and_cannot_be_closed_as_resolved`（検査の条件を使わない・設定が読めないとき、印の日付を出し、「結果を確かめた」を 422 にする）／検査漏れ画面「検査の条件をいま使っていないときだけ、検査の結果なしの行の印の前に抽出の日を付ける」・「検査の条件を使っていないときは、印がいつの抽出のものかと、その後の変化が入っていないことを書く」
- 対策と試験（次回の目安。#561）：次回の目安だけを使う抽出は、検査漏れの作業・件数・「閉じた後も」に触らない（目安抽出拾い `NB8_an_extraction_that_only_uses_the_guide_does_not_touch_the_missed_lab_tasks_nor_their_counts`）。検査漏れだけを使う抽出は、先の予約ができていても、受診中断の作業に触らない（目安抽出場面 `NB8_scene_17_an_extraction_that_only_uses_missed_labs_does_not_touch_the_missed_visit_task_nor_the_closed_list`）。受診中断の条件どうしの切り替えは HZ-241。
- 対策と試験（閉じる窓を開いた後に事実が変わったとき。#561）：読み直した事実に窓の文を替え、選べなくなった閉じ方は送れなくする。目安閉じる画面「窓を開いた後に事実が変わったとき：窓の文が、読み直した事実に替わる（HZ-225）」の各試験。読み直すのは、422・409 で断られた後と［予約を読み直す］の後だけ。作業の詳細は、印に抽出の日を付ける（目安詳細画面「開いた受診中断の作業は「印（日付の抽出）」、閉じた作業は「閉じる前の印（日付の抽出）」。文はサーバーのまま」）。
- 集計（#558）：「閉じた後も残っている患者」のいまの数は、種類ごとに、その種類を探した最後の抽出の日時を付ける（集計API `MT16_いまの数の日時は_その数を更新した抽出の日時で_確かめていなければnull`／集計画面 `HZ-254：片方の種類だけ古ければ、その種類の名前で出す`）。
- まだ確かめていないこと：条件を使わなくなる前に「当たらなくなった」と付いた受診中断の作業は、その古い印のまま「受診を確かめた」で閉じられる（受診中断の側は、条件をいま使っているかを見ない）。職員が古い印と気づく手がかりは、作業の詳細の印の抽出の日だけで、一覧の受診中断の行には日が付かない。また、医療機関の台帳に有効な登録が1つもなくなると、残った作業に「管理対象から外れた」の印が付かない（前からの動き。PR #1076 の本文）。

### HZ-226 別の患者の指示・報告が混ざり、結果のない患者を「結果あり」とする

- 起こりうること：連携元の応答の不具合で、架空の患者Aの読みに患者Bの指示・報告が入る。検査会社の報告が、別の患者の指示を指す。取り違えて結び付けた結果を、正しい患者へ結び付け直した後も、前の患者に「結果あり」が残る。患者番号が付け替わり、別の人の検査を読む。
- 害：結果のないAが「結果あり」になって拾われない。詳細に別の患者の指示の日付が出る。
- 対策：束の応答のどの指示・報告も、求めた患者のものかを照らし、違うもの・患者の参照がないものが1つでもあれば全体を読めない扱いにする（`fhir-read-batch.md` 8.2 の5）。報告の患者は、生きている結び付けの患者を正とする（`missed-lab-follow-up.md` 4.1・4.2）。死亡・使われていない記録・生年月日の照らしに合わない患者の検査は読まない（4.4）。
- 確かめている試験：検査漏れ印 `LM10_a_report_of_another_patient_that_points_to_the_order_does_not_count_as_its_result`／検査漏れ本体 `LM10_opening_a_task_never_shows_an_order_or_result_when_the_read_contains_another_patients_order_or_report`・`LM10_an_order_or_report_of_another_patient_in_the_batch_fails_the_whole_extraction_and_changes_nothing`（どちらも、指示・報告 × 別の患者・参照なしの4通り）・`LM10_no_lab_read_is_sent_for_a_patient_who_is_deceased_inactive_or_whose_birth_date_differs`／検査漏れ読み `LM3_diagnostic_report_follows_the_live_link_when_it_is_cancelled_and_made_again_for_another_patient`
- まだ確かめていないこと：本体で別の患者の指示に結び付けた誤りそのもの（HZ-520・HZ-521）は、この照らしでは見つからない。結び付けを直すまで、その指示は「結果あり」のまま拾われない。

### HZ-227 拾えない指示を、一覧に出ないので漏れがないと思う

- 起こりうること：次の指示は、結果がなくても一覧に出ない。台帳に登録していない患者の指示、院内で行う検査の指示、次の受診がまだない・次の受診まで長くあいた「次回の受診時」の指示、一部の結果だけが届いた指示（HZ-526）、検査の日（「次回の受診時」は確定した日）から400日を過ぎた指示、指示の日や予定の日より前に採った検体の結果が結び付いた指示（HZ-525）。看護師は一覧が空なのを見て、検査漏れはないと思う。
- 害：一覧に出ない漏れに誰も気づかない。一覧があることが安心材料になる。
- 対策：検査の条件を使っている間は、拾えないものを7つの文でいつも出す（`missed-lab-follow-up.md` 7.1）。画面では、要点の1行を表の上に、全文を表のすぐ下に畳まずに出す（12.3）。使っていないとき・設定が読めないときは、拾っていないことを別の文で出す。日付のある指示は、確定した日でなく検査の日から数え、1年後のような遠い日付でも拾う（5.1）。
- 確かめている試験：検査漏れ印 `LM11_the_conditions_say_when_missed_labs_are_not_picked_and_list_every_kind_of_miss_that_cannot_be_picked`（7つの文。設定14日で386日・180日で220日と、日数が計算した値で出る）／検査漏れ抽出 `LM1_orders_with_a_date_are_picked_from_the_14th_day_and_only_while_the_test_day_is_within_400_days`・`LM1_an_order_finalized_401_days_ago_for_a_day_36_days_ago_is_picked_at_36_days_and_not_at_37_days`・`LM1_an_order_for_the_next_visit_is_counted_from_the_finalized_day_for_the_400_days_limit`・`LM2_an_order_for_the_next_visit_is_counted_from_the_first_counted_visit_after_the_ordering_visit`／検査漏れ画面「12.3 K1：拾えない漏れの1行と、説明の全文（HZ-202・HZ-216・HZ-227）」／通し（検査漏れ）の V-15（条件の3つと、例を並べた拾えない漏れの1行の全体が、1366×768・1366×660 で開いた直後に見える。［説明を見る］で説明の見出しと本文が見える。説明の全文は架空の文）
- 集計（#558）：検査の結果なしを探していない月・一部だけ探した月・途中で止まった月を、列の見出しと0件のそばに出す（集計規則 `MT15_種類ごとに_探した実行と探さなかった理由を分ける`／集計画面 `HZ-253・HZ-227：途中で抽出が止まった月は「の後は探していない」を添え、月末まで探した月には添えない（日本時間の日付で比べる）`・`HZ-252・HZ-253：一度も探していない月は、理由の4つ（重なりも）を出し、0件を漏れがないと読ませない`／通し（集計）の V-52（一部の日だけ探した組）・V-53（一度も探していない組）。見える範囲は HZ-253。途中で止まった月の通し試験はない）。
- まだ確かめていないこと：漏れそのもの（対策の限界。文を出すだけで、拾えるようにはしない）。表の上の1行に出る例は一部だけで、台帳にいない患者・院内の検査は、下の全文を読まないと分からない。文が読まれるかは試験では分からない。

### HZ-228 別の患者に取り違えて出した検査の指示を拾い、その患者を検査に呼ぶ

- 起こりうること：医師が架空の患者Bの画面で、患者Aのつもりで検査の指示を確定した（HZ-503）。書き手の医師が不在で取り消せないまま日がたつ（HZ-506）。抽出はBの「結果なし」と拾い、職員がBに検査に来るよう電話する。
- 害：Bに要らない採血。Aの検査が漏れていることには気づかない。
- 対策：作業は「結び付いた結果がない」とだけ言い、検査を勧める文・優先度を出さない。連絡の前に、指示の中身がこの患者で合っているかを、医師・看護師は本体の［過去の記録］で確かめ、見られない職種（医事職員・管理栄養士）は医師か看護師に確かめてもらうよう案内する（`missed-lab-follow-up.md` 12.4 の項目3）。取り消せないときは「その他」とメモで閉じる（5.5）。
- 確かめている試験：検査漏れ画面受入「HZ-223：患者に連絡する前に確かめること（12.4）」の項目3（3職種の文）・「LM-4：検査の中身と、してはいけない言い方が画面に出ない」／通し（検査漏れ）の V-16（項目3が開いた直後に見える。看護師・医事職員）／検査漏れ印 `LM11_the_texts_of_a_missed_lab_task_never_use_the_words_of_a_missed_visit_and_the_stored_reason_does_not_change_with_the_setting`／検査漏れ閉じ方 `A_task_for_an_order_given_to_the_wrong_patient_closed_as_other_with_a_note_is_not_picked_again`（「その他」とメモで閉じた当日・1日後・61日後の抽出で新しい作業にならず、「閉じた後も」に残り、メモも残る）
- まだ確かめていないこと：取り違えた指示そのものを見つける仕組みはない。医事職員・管理栄養士の画面には検査の名前が出ず、確かめを頼まずに電話することは止められない。「その他」で閉じた後も、拾い直しの日数を使う設定では、その日数の後にもう一度拾う。

### HZ-229 検査の読みの失敗・遅れで、受診中断の抽出も止まり、対応候補が更新されない

- 起こりうること：検査の指示・結果の読みだけが失敗する・遅い・1人の指示が500件を超える。抽出は全部か無しかなので、受診中断の抽出も止まる（HZ-207・HZ-209 の新しい原因）。
- 害：一覧が古いままで、受診の途切れた患者にも結果のない指示にも気づかない。続くと抜け道に流れる（HZ-209）。
- 対策：失敗の実行を残し、「読めない」と出す。前の一覧と印は変えない。1人の記録の形の崩れは「台帳の要確認」に出し、ほかの患者は続ける。検査の条件を使わない設定なら、検査を1回も読まない（`missed-lab-follow-up.md` 5.4・8節）。時間を測る（10.3）。
- 確かめている試験：検査漏れ抽出 `LM12_when_the_source_fails_at_any_point_of_the_reads_nothing_changes_for_either_kind_and_one_failed_run_is_kept`（読みの回数ごとに失敗させる）・`LM12_a_malformed_lab_record_of_one_patient_is_listed_for_checking_and_does_not_stop_the_other_patients`／検査漏れ本体 `LM12_when_only_one_of_the_lab_reads_fails_nothing_changes_including_missed_visit_tasks_and_one_failed_run_remains`（指示の2つの読みと報告の読みの3通り）・`LM12_opening_a_task_while_only_one_of_the_lab_reads_fails_says_source_unavailable_and_still_shows_the_patient`・`LM8_with_only_the_visit_condition_no_lab_read_is_sent_by_the_extraction_or_by_opening_a_task`・`LM8_after_the_lab_condition_is_turned_off_or_its_setting_becomes_unreadable_the_remaining_task_is_opened_without_reading_labs`
- 確かめ方（試験でないもの）：台帳300人・1人5指示（架空）で、抽出は最も長い回で2.7秒（目安は10秒以内）。PR #1076 の「抽出の時間」に書いた。
- まだ確かめていないこと：台帳が300人を超えるとき・機械が混んでいるときの、検査の読みを足した時間。作業が600件近く並ぶ一覧を開くと3.0秒かかった。1人の指示が500件を超えたとき、読みの口が 422 を返すことは確かめた（検査漏れ読み `LM3_LM5_500_orders_…`）が、そのとき抽出全体が止まることは #562 の試験では見ていない。失敗が何日続いたら誰に知らせるかは HZ-209 と同じく決めていない。

### HZ-230 同じ患者に2種類の開いた作業があり、受診中断のつもりで検査の結果なしの作業を閉じる（またはその逆）

- 起こりうること：架空の患者に「受診中断」と「検査の結果なし」の作業が両方開いている。看護師が受診を確かめて、検査の結果なしの作業のほうを閉じる。患者の鍵は同じなので、409 `patient-mismatch` では止まらない。もう一方の作業へ替えた直後に、前の作業の応答が遅れて届き、画面の中身が入れ替わる。
- 害：結果のない指示（または受診の途切れ）が「対応済み」になり、誰も追わない。
- 対策：種類を、一覧の行・詳細の見出し・閉じる窓・取り消す窓に、いつも文字で出す。もう一方の作業が開いたままであることを、行・詳細・窓に出す（`missed-lab-follow-up.md` 12.3・12.4・12.6）。種類と合わない閉じ方は 422 で、DB の CHECK も拒む（5.5・6節）。作業を替えた後に届いた前の作業の応答は捨てる（12.10）。「台帳の要確認」にも、開いた作業の全部を種類つきで出す（7.2）。
- 確かめている試験：検査漏れ抽出 `LM6_a_missed_lab_task_is_opened_next_to_a_missed_visit_task_and_closing_one_does_not_change_the_other`・`LM6_when_a_patient_with_both_tasks_becomes_unreadable_the_list_still_works_and_shows_both_tasks_with_their_kinds`／検査漏れ印 `LM9_an_outcome_of_the_other_kind_is_rejected_with_422_and_changes_nothing`／検査漏れDB `LM9_db_refuses_an_outcome_of_the_other_kind_an_unresolved_lab_resolved_and_lab_values_on_a_missed_visit_task`／検査漏れ画面受入「HZ-230：どの作業か」（窓の種類ともう一方の作業、替えた後の送り先の ID、読み・閉じた後の読み直しの遅れて届いた応答）／検査漏れ画面「2種類の開いた作業を持つ患者：種類ともう一方の作業（担当）が、両方の行に出る」・「もう一方の作業へ替えると、替わったことを知らせ、フォーカスは画面の見出しに移る。連絡の記録を書いている間は替えられない」／通し（検査漏れ）の V-16・V-17（種類・もう一方の作業が、低い画面でも見える。もう一方の作業を見るのは V-16、窓の種類を見るのは V-17）
- まだ確かめていないこと：**残る危険**：種類を読まずに「その他」などの、どちらの種類でも使える閉じ方で閉じることは止められない（メモは残る。結果のない指示は「閉じた後も」の欄に出るだけになる）。遅れて届いた応答は画面の試験だけで、本物のブラウザでは再現していない。

### HZ-231 残りの指示は仕組みが拾い直すと読んで作業を閉じる・取り消すが、実際は拾われない

- 起こりうること：架空の患者の作業に、結果のない指示が残っている。看護師が「残りは次の抽出で新しい作業になる」と読んで閉じる。ところが、台帳の登録が終わっている、検査の条件を使っていない、患者を読めない、指示の後の受診がまだない、指示が400日の外に出ている、のどれかで拾われない。
- 害：結果のない指示が、作業にも「閉じた後も」の欄にも出ず、誰も気づかない。
- 対策：「新しい作業になる」「もう一度拾う」と書くのは、拾う条件がそろっていると確かめられたときだけにする。そろわなければ、拾わないことと「閉じた後も」にも出ないことを書く（`missed-lab-follow-up.md` 12.6 の「閉じた後」の表）。確かめられない指示は、場合と閉じ方によらず「この後は拾いません」と先頭に書く。まだ受診がない「次回の受診時」の指示は、受診の後に本当に拾う閉じ方（まだ選んでいないとき・予約あり・取り消し）でだけ「次の受診があるまで拾いません」と書く。「予約あり」には、400日を過ぎると拾わないことを添える。誤記の印の窓（K5）も同じ分けにする。台帳の登録が終わった患者の開いた作業でも、詳細に理由の外の指示を出す（7.2）。登録が終わった作業の「結果を確かめた」は、画面だけでなくサーバーも 422 で止める（5.5）。
- 確かめている試験（API。文が実際と合うこと）：検査漏れ印 `HZ231_after_closing_the_remaining_order_is_picked_only_while_the_patient_is_enrolled_and_the_condition_is_in_use`（閉じる4通りの後に抽出を動かす）・`HZ231_an_order_waiting_for_the_next_visit_is_picked_after_that_visit_only_when_the_task_was_closed_with_a_booking`（予約あり・その他の2通り）・`LM9_after_the_enrollment_ended_the_detail_of_the_open_task_still_shows_the_orders_of_the_task_and_the_orders_outside_it`／検査漏れ閉じ方 `A_task_whose_enrollment_ended_cannot_be_closed_as_resolved_even_while_the_mark_of_the_last_extraction_remains`・`An_enrollment_that_is_being_ended_while_the_task_is_closed_as_resolved_is_waited_for_and_the_close_is_rejected`（登録が終わった作業は「結果を確かめた」で閉じられない。登録を終える操作と重なったときも）
- 確かめている試験（画面。文の全体で照らす）：検査漏れ画面受入「HZ-231：閉じる窓（K6）の「閉じた後」の文」・「HZ-231：取り消す窓（K7）の続く文」・「HZ-231：結果がないまま条件から外れた作業の知らせ（K6 の上）」・「HZ-231：誤記の印の窓（K5）」／検査漏れ画面「理由の外の指示の数（%s）：読めたときはいま読んだ数、読めないときは最後に確かめたときの数」／通し（検査漏れ）の V-17（文が最も長い場面でも、低い画面で全部が見え、閉じ方の並びが 96px 以上見える）
- 対策と試験（次回の目安。#561）：受診中断の作業を閉じる窓の「閉じた後：」が、拾い直されると読める新しい入口になった。登録が有効な間は「次の抽出の後もこのままなら、新しい作業になるか、「閉じた後も残っている患者」に出る。欄に出るだけのときは担当が付かない」とだけ書き、登録が終わっている・終える・終えるか選ぶ前は「もう拾わない」と書く（`next-visit-follow-up.md` 12.3）。目安閉じる画面「4.2 の2段落目（S2）：閉じた後にどうなるかを、言い切れないことは言い切らない（HZ-244）」の各試験／目安抽出文 `When_the_enrollment_has_ended_nothing_is_picked_nor_listed_after_the_close_even_after_the_repick_days`。残る危険：「予約あり」を選んでいる間は知らせを出さない。新しい作業になるか欄に出るだけかは書き分けない。
- 対策と試験（次回の目安。#1058）：受診中断の作業の閉じる・取り消す・誤記の印の窓は、拾うと読める文を、拾う条件がそろっていると分かっているときだけ出す。登録を終えた・条件を使っていない・設定が読めない・連携元の状態・患者を読めないときは、拾わないと書き、条件や患者を確かめられないときは「分かりません」と書く（`next-visit-follow-up.md` 12.3）。画面の窓の試験「REQ-809 HZ-231：K7…」「REQ-807 HZ-231：K5…」「REQ-809 HZ-231：K6…」（`visitWindowText.test.tsx`）、API `After_cancelling_or_retracting_the_next_extraction_does_what_the_dialog_said`（書いた文が実際の抽出と合う）、通し「#1058：K6 で、…登録を終えた患者…」。残る危険：前の登録の作業が残ったまま登録し直した患者では、拾われるのに「拾いません」の文が出る。
- まだ確かめていないこと：
  - **残る危険**：窓を開いた後に、別の職員が設定や台帳を変えた場合（文は開いたときの値のまま）。台帳の登録が終わったときの「結果を確かめた」はサーバーが止めるが、ほかの閉じ方では、「新しい作業になります」などの古い文のまま閉じられる。この場面の試験はない。
  - 窓の文を読んでも、本体で結果を確かめないまま閉じること。
  - 検査を読めないときは、確かめられない指示・まだ受診がない指示を見分けて書けない（どの指示も「拾いません」とだけ書くので、拾うとは読めない）。

### HZ-232 似た患者の数を読めなかったのに、「いない」と読まれて登録される

- 起こりうること：架空の患者Aを登録するとき、連携元の「生年月日が同じ患者」の検索だけが失敗する。画面が「0人」や「ほかにいません」と出し、看護師は似た患者Bがいることに気づかず登録する。
- 害：HZ-215 と同じ（別の患者を登録する）。守りが黙って外れる。
- 対策：数えられなかったものは 0 でなく `null` で返し、画面はその行に「確かめられませんでした」、注意の先頭に「似た患者がいないとは限りません」と出す。「確かめた」のチェックも求める。標準の口は、読みの鍵を作れない値を 0件でなく 400 にする（`care-enrollment.md` 5節・6.1・11.4）。
- 確かめている試験（#557。試験の印は HZ-215）：台帳登録 `EN10_when_only_the_birth_date_count_fails_it_is_null_not_zero_and_needs_the_acknowledgement`／台帳登録架空元 `EN10_when_every_count_fails_the_patient_is_shown_the_counts_are_null_and_the_acknowledgement_is_required`／台帳登録数え `EN13_a_phonetic_value_without_a_reading_key_is_400_not_zero_and_the_message_does_not_repeat_it`／台帳登録画面「CE-1 似た患者の3つの場合を見分けて出す」／通し（台帳登録）「V-38・UI-5-1・HZ-215：…」（一部だけ読めないとき、注意の1行目が低い画面でも見える）
- まだ確かめていないこと：数が少なく数えられる場合（連携元が本体でなく、読みの照合の意味が違うとき。`care-enrollment.md` 12節）。

### HZ-233 同じ患者が、表記の違う患者番号で二重に台帳に載る

- 起こりうること：架空の患者を、番号 `101` と `0000101` で2回登録する。鍵の文字が違うので「有効な登録は1つ」の守りにかからない。
- 害：同じ患者に作業が2つでき、片方だけを閉じて、もう片方が残る・2人が別々に電話する。片方の登録だけを終えて、外れたと思う。
- 対策：連携元が本体のとき、入口（確かめ・登録・検索・作業への書き込み）で番号を本体の形にそろえてから使う。形に合わない値は 400。連携元が本体でないときは、先頭の 0 も番号の一部として扱う（別の患者のことがある）（`care-enrollment.md` 7節）。
- 確かめている試験（#557）：台帳登録 `EN11_zero_padded_numbers_are_stored_searched_and_returned_without_the_zeros_and_cannot_enroll_twice`・`EN11_a_number_that_is_not_the_core_form_is_400_at_the_three_entrances_and_not_a_source_failure`／台帳登録架空元 `EN12_in_a_source_that_is_not_the_core_leading_zeros_belong_to_the_number_and_point_to_different_patients`
- まだ確かめていないこと：同じ人が2つの患者番号を持つ場合（HZ-003・HZ-004）は、別の患者として2つ登録できる。窓では、同一人物の疑いの印があるときだけ知らせる。

### HZ-234 台帳の登録を終えた後に登録し直さず、継続管理から外れたままになる

- 起こりうること：架空の患者の生年月日を訂正した後、看護師が「登録を終えてから登録し直してください」に従って登録を終えたが、登録し直す前に呼ばれ、そのままになる。
- 害：以後の抽出で拾われない。終えた患者は対応候補の一覧にも出ないので、誰も気づかない。
- 対策：基本情報の札に「今は継続管理の対象ではありません」と終えた登録を出し、生年月日の違いで終えたと見られるとき（理由が「他院へ移った」「死亡」でないとき）は、登録し直しの案内を出す。登録し直す操作は同じ札にある（`care-enrollment.md` 11.3）。
- 確かめている試験（#557。試験の印は HZ-213）：台帳登録画面「CE-6：終えた登録だけのときは、対象でないことと、いちばん新しい登録の期間・理由・終えた職員を出し…」／通し（台帳登録）「CE-7・HZ-213：…」（終えた直後に案内が出て、登録し直すと消える）
- まだ確かめていないこと：その患者の基本情報を開かなければ気づかない。終えることと登録し直すことを1つの操作にはしていない（`care-enrollment.md` 12節）。

### HZ-235 正しい登録に「登録し直してください」と誤った注意が出て、終えたまま継続管理から外れる

- 起こりうること：看護師が基本情報を開いた後、別の職員が生年月日を訂正する。看護師は窓に出た新しい値を確かめて登録したが、画面が開いたときの古い生年月日と比べて「違います。登録し直してください」と出し、看護師が登録を終える。または、訂正を元に戻した後も、前の抽出の「違う」が残って出る。
- 害：正しい登録が終えられ、HZ-234 につながる。
- 対策：生年月日を比べるのは画面でなくサーバーで、読むたびに連携元の今の値と照らす（`currentSourceState`）。登録の後と、確かめた値が画面と違ったときは、基本情報・帯2・札を読み直す。今が「読める」に戻っていれば、最後の抽出が「違う」でも印と注意を出さない（`care-enrollment.md` 6.3・11.3）。
- 確かめている試験（#557。試験の印は HZ-213・HZ-313）：台帳登録架空元 `EN22_search_reports_the_current_identity_state_before_any_extraction_without_birth_dates_or_names`（訂正した・戻した）／台帳登録画面受入「CE-3：窓に今の値と「変わった」を出し、その値だけを送り、登録の後は基本情報と帯2を読み直して「台帳の要確認」を出さない」・「CE-3：登録せずに［やめる］でも…「登録し直してください」を出さず…」／台帳登録画面「CE-6 札が、今の状態を言い違えない」（今は読めて、最後の抽出が生年月日の違いのとき）
- まだ確かめていないこと：本当に別の患者だったかは仕組みでは分からず、職員が「変更・訂正の履歴」を見て決める。

### HZ-236 本体の「目安はあるが予約がない」の一覧と継続管理の抽出が違う規則で判定し、片方だけに出る

- 起こりうること：本体の一覧では架空の患者Aが「予約がない」と出ているのに、継続管理では拾われない（または逆）。規則が2か所にあるので、一方だけを直したときや、標準の形への変換・読む期間の絞りで食い違う。
- 害：継続管理だけを見る職員が、Aの受診の途切れに気づかない。2つの一覧を見比べた職員が、どちらも信用しなくなる。
- 対策：規則の正本を `next-visit-guide.md` 6.7 とし、変えるときは両方を同じ PR で直す（ADR-0064）。基準の日が400日より前の目安では、基準の日からの予定を読み直す（`next-visit-follow-up.md` 4.5・5.1）。
- 確かめている試験（#561）：目安抽出一致 `NB1_all_20_rows_of_the_table_give_the_same_patients_guide_date_encounter_and_category_as_the_list_of_the_main_system`（標準の読みの口を通した答えを、本体の一覧の応答と比べる）・`NB6_guides_older_than_400_days_agree_with_the_list_and_only_those_patients_have_their_appointments_read_again`／目安抽出順番 `NB13_after_every_extraction_in_any_order_the_answers_match_the_main_system_no_overdue_patient_is_lost_and_nobody_absent_can_be_closed_as_visited`（抽出のたびに本体の一覧と比べる）
- まだ確かめていないこと：2つの日数の設定は別々なので、違う値にすると、載る日がずれる（継続管理の設定のカードは、本体の一覧の印には効かないと書く。目安一覧設定画面「6節 設定：次回の目安の日数のカード」の各試験、通し（継続管理設定）で保存を確かめた）。同じ日の2つの受付に同じ目安の日の目安があるときは、どちらの受付の目安として出るかが違いうる（患者・日・区分は同じ）。基準の日から1,200日を過ぎた目安は、本体の一覧にだけ残る（目安抽出一致 `NB6_a_guide_recorded_1201_days_ago_is_not_read_while_the_list_still_shows_it`。限界の文に出す）。

### HZ-237 「まだ早い」と閉じた作業が、本当に目安を過ぎた患者を隠す

- 起こりうること：架空の患者（次は8週後）が、最終受診からの期間（4週）で拾われる。看護師が「まだ早い」と「その他」で閉じる。その後、目安を過ぎても予約がない。受診も予約も変わっていないので、前の作業と「同じ事実」とみなして作業を作らない。
- 害：目安を過ぎた患者が、誰の作業にもならない。
- 対策：次回の目安で拾い直すかは、受診と予約の事実（指紋）でなく、同じ目安・同じ目安の日で前に対応したかで決める（`next-visit-follow-up.md` 5.3）。対応済みでも、取った予約の取り消し・受診の取り消し・閉じた後の誤記の印があれば拾い直す。
- 確かめている試験（#561）：目安抽出拾い `NB9_a_task_closed_as_too_early_does_not_hide_the_patient_once_the_guide_is_really_overdue`・`NB9_a_guide_that_was_dealt_with_is_picked_again_only_after_something_undoes_it`／目安抽出場面 `NB9_scenes_7_and_28_every_time_the_booking_that_closed_the_task_is_cancelled_the_patient_is_picked_again`。「予約あり」で閉じた予約がなくなったことだけで拾い直す規則（5.3 の4。より先の日付の取り消し済みの予定が作業より前からあり、指紋が変わらない場面）は、目安抽出実装 `A_guide_closed_with_a_booking_is_picked_again_when_that_booking_is_lost_even_if_a_later_appointment_was_already_cancelled`（取り消し・誤登録・見つからない。来院した予約では拾い直さない）・`A_guide_closed_with_a_booking_is_picked_again_when_it_is_cancelled_although_a_later_appointment_was_cancelled_before_the_task`（抽出から閉じる操作まで通す）。目安抽出拾いの `booking-cancelled` は、取り消し済みの予定を作業の後に足すので、別の規則（5.3 の6）でも通る
- まだ確かめていないこと：同じ目安で「その他」とメモで閉じると、拾い直しの日数を使わない設定では、作業はもう作られない。「閉じた後も」の欄に出るだけで、担当はいない。

### HZ-238 来院しなかっただけの患者の作業が「条件に当たらなくなった」と見え、「受診を確かめた」で閉じられる

- 起こりうること：架空の患者に連絡して予約を取り直したが、また来院しなかった。「予約がある」「経過日数が数え直しになった」ために、作業に「条件に当たらなくなった」と付く。看護師が「受診を確かめた」で閉じる。
- 害：一度も来ていない患者が「受診した」と残り、誰も連絡しない。
- 対策：拾った理由が残っているあいだは「条件に当たらなくなった」としない。来院しなかった予定の理由は、日数を数え直さず、受診したかだけで決める。来院しなかった予約だけでは「受診を確かめた」を使えない（`next-visit-follow-up.md` 5.4・5.5。どの条件で拾った作業も）。
- 確かめている試験（#561）：目安抽出場面 `NB10_each_scene_of_the_table_gives_its_mark_its_way_to_close_and_what_the_next_extraction_does`（9・18・19・21・26 ほか）・`NB9_scene_20_when_the_booking_that_closed_a_no_show_task_is_also_missed_the_patient_is_shown_and_then_picked`／目安抽出順番 `NB13_…`（取り直しと来院せずが2回以上続く列を含む）／目安抽出実装 `Issue561RuleTests`
- まだ確かめていないこと：HZ-219 の「残る危険（#561）」（予定が後から取り消し・誤登録に直されたとき）。

### HZ-239 別の患者に入れて取り除いた目安の作業が残り、受診の電話が続く

- 起こりうること：医師が架空の患者Bの画面で、患者Aの目安を記録した。気づいて「取り違え」で取り除いたが、Bの作業が残り、職員がBに受診を勧める電話を続ける。
- 害：Bに要らない連絡。Aの目安が記録されていないことには気づかない。
- 対策：取り違え・受付の取り消しで取り除かれたことは確かめられるので、理由は消え、「条件に当たらなくなった」になる。見つからない目安（読む期間の外に出た）とは分ける（`next-visit-follow-up.md` 5.4）。Bの前の受診の目安が残っていれば、それで判定し直す。
- 確かめている試験（#561）：目安抽出場面 `NB10_each_scene_…`（25）・`NB10_scene_25_when_a_mistaken_guide_is_removed_the_previous_guide_is_judged_as_a_new_pair`
- まだ確かめていないこと：取り違えた目安そのものを見つける仕組みはない（HZ-549）。取り除くまでは拾われる。

### HZ-240 目安を取り除いただけなのに「受診を確かめた」と残る

- 起こりうること：医師が架空の患者の目安を「次回を出さない」にした・日を延ばした。作業に「条件に当たらなくなった」と付き、看護師が、受診も予約も確かめないまま「受診を確かめた」で閉じる。
- 害：記録では受診したことになり、後で経過を読む職員が誤る。
- 対策：次回の目安で拾った作業は、先の予約か、作業を作った日以後の受診を抽出が確かめたときだけ「受診を確かめた」を使える（サーバーが 422 で止める）。印の文も「受診も先の予約も確かめられていない」と書く（`next-visit-follow-up.md` 5.5・7.3）。取り込みでも同じ組を拒む。
- 確かめている試験（#561）：目安抽出場面 `NB10_each_scene_…`（11・25）／目安抽出開示 `The_text_of_the_mark_does_not_claim_a_visit_or_a_booking_when_only_the_guide_was_removed`／目安抽出出入 `NB14_import_refuses_a_tampered_guide_row_as_a_whole_and_does_not_show_its_values`／継続画面 `#561・HZ-219：…`／目安閉じる画面「4.1「受診を確かめた」を選べない理由（HZ-219）」の「目安が変わっただけ」（閉じる窓で、目安が変わったか取り除かれただけと言い分ける）
- まだ確かめていないこと：言い分けを読んでも「その他」で閉じる道は残る（メモは必須）。

### HZ-241 条件を切り替えた・日数を延ばしただけで、受診していない患者の作業が閉じられ、「閉じた後も」の欄からも消える

- 起こりうること：医療機関が、最終受診からの期間の条件をやめて、次回の目安の条件に切り替える。目安のない架空の患者の開いた作業に、一斉に「条件に当たらなくなった」と付き、「受診を確かめた」で閉じられる。閉じた後も条件に当たっていた患者は、欄から消える。
- 害：受診が途切れたままの患者が、まとめて見えなくなる。
- 対策：拾った理由が残っているかを、条件をいま使っているかによらず、今の事実で決める。設定を変えただけでは、印も「閉じた後も」の欄も変えない（`next-visit-follow-up.md` 5.4・5.6。受診中断のどの条件にも当てる）。
- 確かめている試験（#561）：目安抽出拾い `NB16_changing_the_conditions_alone_never_clears_the_mark_nor_the_closed_list`／目安抽出実装 `A_task_whose_condition_was_loosened_says_that_the_reason_remains_until_a_booking_is_made`（「拾った理由が残っている」の文が出る）
- まだ確かめていないこと：受診中断の条件をすべてやめたとき（検査漏れだけを使う・何も使わない）は判定が動かず、前の抽出の印と欄がそのまま残る（HZ-225）。

### HZ-242 作業の後に受診だけがあった患者1人のために、医療機関全体の抽出が止まる

- 起こりうること：予約なしで受診し、新しい目安のない架空の患者の作業は、「まだ条件に当たる」と「受診を確かめた」が同時に成り立つ。DB の制約がこの組を許さないと、その1人のために抽出の書き込み全体が取り消される。
- 害：ほかの患者の作業も検査漏れも作られず、対応候補が古いままになる。
- 対策：2つを別の値で持ち、制約もこの組を許す（`next-visit-follow-up.md` 5.5・6.1）。読めない・対象外の患者では偽に戻す。
- 確かめている試験（#561）：目安抽出場面 `NB10_scene_3_one_patient_who_only_visited_does_not_stop_the_tasks_of_the_others_nor_the_missed_labs`・`NB10_scene_16_…`／目安抽出DB `Db_allows_a_found_visit_or_booking_only_on_a_missed_visit_task_that_was_judged`

### HZ-243 来たばかりの患者に、目安を過ぎているとして電話する

- 起こりうること：架空の患者が昨日、別の用件で受診した。医師が新しい目安を記録しなかったので、古い目安を過ぎたとして今日拾われ、職員が「来ていないようですが」と電話する。
- 害：患者の不信、要らない連絡。続くと一覧が読み飛ばされる。
- 対策：受診しただけでは拾い直さない（一度対応した同じ目安の作業は作らない）。拾えないもの・拾いすぎの説明に「連絡の前に最後の受診を確かめる」と出し、詳細の応答に、目安の後の最新の受診の日を入れる（`next-visit-follow-up.md` 5.3・7.2・7.3）。
- 確かめている試験（#561）：目安抽出場面 `NB9_scene_27_a_second_walk_in_visit_after_confirming_the_first_does_not_pick_the_same_guide_again`・`NB9_scene_8_after_the_booked_visit_happened_without_a_new_guide_the_patient_is_shown_and_not_picked`／目安抽出開示 `NB11_the_conditions_say_whether_guides_are_used_and_list_every_kind_of_miss_that_cannot_be_picked`
- 対策と試験（画面。#561、`next-visit-follow-up.md` 12.2）：作業の詳細の電話番号より上の節に、目安の後の受診の日と、連絡の前に確かめる注意を出す。目安詳細画面「予約がなく、目安の後に受診があるとき（HZ-243）：受診の日と、連絡の前に確かめる注意を出す」・「受診の注意は、予約がなく受診があるときだけ：%s のときは出ない（…）」／通し（目安）「V-49：K2 を開いた直後、…」（注意が最初の画面に見える）
- まだ確かめていないこと：**残る危険**：受診より後に初めて条件に当たった患者は拾う（別の用件の受診で漏れを消さないため。HZ-244 と引き換え）。注意の印に職員が気づくか（使ってみないと分からない）。節は画面を開いたときの内容で、その後の受診は読み直すまで出ない。

### HZ-244 別の用件で受診したことで、済んでいない目安の漏れが見えなくなる

- 起こりうること：糖尿病の再診の目安を過ぎた架空の患者が、かぜで受診する。職員が「受診を確かめた」で閉じ、目安の漏れは誰の作業にもならない。
- 害：HZ-216 と同じ（糖尿病の継続受診が途切れたまま）。
- 対策：受診では目安の漏れを消さない。作業は「まだ条件に当たる」のままにし、閉じた後は「閉じた後も残っている患者」の欄に出す。印の文に「作業の後に受診があるが、先の予約がない（次回の目安の日は過ぎたまま）」と書く（`next-visit-follow-up.md` 5.5〜5.7・7.3）。閉じる窓は、閉じる前に先の予約か新しい目安を確かめるように知らせ、一覧の欄には担当が付いていないことと、予約が要るときにすることを出す（同 12.3・12.4）。
- 確かめている試験（#561）：目安抽出場面 `NB10_scene_3_closed_as_other_is_also_shown_after_closing_and_not_picked_again`・`NB9_scene_4_after_confirming_the_visit_the_patient_is_picked_again_when_the_days_since_the_last_visit_pass`／目安抽出実装 `A_visit_without_a_booking_or_a_new_guide_is_said_as_it_is`／目安抽出文 `After_a_visit_without_a_booking_closing_the_task_creates_nothing_and_leaves_the_patient_on_the_list_without_an_assignee`・`S2_1_a_guide_that_was_dealt_with_before_the_conditions_were_switched_only_leaves_the_patient_on_the_list`／目安閉じる画面「4.2 の1段落目（S1）：…」・「4.2 の2段落目（S2）：…（HZ-244）」の各試験／目安一覧設定画面「件数の行と見出しが「閉じた後も残っている患者」になり、行の文はサーバーのまま。1件以上のとき、担当がないことと、要るときにすること（R4）を書く」
- まだ確かめていないこと：欄に出た患者を誰が見るか（担当はいない）。閉じた作業は開き直せず、連絡も記録できない。閉じる窓の知らせは、閉じることを止めない。

### HZ-245 栄養指導の予約だけを取って「予約あり」になり、診察の取り漏れが隠れる

- 起こりうること：管理栄養士が架空の患者に電話し、栄養指導の予約を取って「予約あり」で閉じる。診察の予約は取られていない。
- 害：診察の受診の途切れが、栄養指導の予約が済むまで、どの一覧にも出ない。
- 対策：案内だけで、仕組みでは防げない。予約の種類を標準の読みで渡していないので、診察の予約だけを数えることはできない。限界の文に「別の用件の予約でも拾えない」と出す（`next-visit-follow-up.md` 7.2）。画面（同 12.2・12.3。#561）では、診察の予約を取る権限のない管理栄養士に、診察の予約を医事職員か看護師に頼む案内を電話番号の上に出し、詳細と閉じる窓の「予約あり」に、予約の種類（診察・栄養指導）はこの画面では分からないと書く。
- 確かめている試験：漏れを防ぐ試験はない。限界の文は目安抽出開示 `NB11_the_conditions_say_…`。案内と文は、目安詳細画面「V-50（画面の試験の分。…）：管理栄養士に、診察の予約を頼む案内が電話番号より上に出る（HZ-245）」の各試験・「予約があるとき：下の「予定の経過」を指し、種類（診察・栄養指導）は分からないと書く（R3・HZ-245）」／目安閉じる画面「4.3「予約あり」：予約の種類は分からないと書く（HZ-245）」の各試験／通し（目安）「V-50（並びだけ。…）」
- まだ確かめていないこと：**残る危険**。案内を読んで引き継ぐか、予約の種類を確かめるかは、画面では止められない（使ってみないと分からない）。

### HZ-246 種類の違う指示を、次回の目安か検査の指示と読み違える

- 起こりうること：目安と検査の指示は、標準の形では同じ資源（`ServiceRequest`）で届く。連携元が種類の絞りを無視すると、検査の指示を目安と、目安を「結果のない検査」と読む。
- 害：受けなくてよい検査の連絡や、間違った日付での受診の連絡が行く。
- 対策：届いたものの種類（目安では予定であることも）を1件ずつ照らし、違うものが1つでもあれば、連携元が読めない扱いにして抽出の全体を止める。検査の読みにも同じ照らしを当てる（`next-visit-follow-up.md` 4.5）。本体の側も、種類の指定がない検索を断る。監査も別の種類で残す。
- 確かめている試験（#561）：目安抽出本体 `NB7_a_guide_of_another_patient_or_a_request_of_another_kind_fails_the_whole_extraction_and_writes_nothing`・`NB7_a_guide_mixed_into_the_lab_orders_fails_the_whole_extraction_and_writes_nothing`／目安抽出読み `NB3_guides_and_lab_orders_never_appear_in_the_search_of_the_other`・`NB3_requests_without_one_known_category_or_with_an_occurrence_or_an_upper_bound_are_400_and_a_single_read_is_refused`
- まだ確かめていないこと：ZERO でない連携元（種類の符号が違うことがある）。

### HZ-247 拾えない型の患者を、一覧に出ないので漏れがないと思う（次回の目安）

- 起こりうること：次の患者は、次回の目安の条件では拾えない。目安を記録していない・医師が「次回を出さない」とした患者、来院しなかった予約だけがある患者、目安の後の日に別の用件の予約がある患者、目安を記録した最後の受診から1,200日を過ぎた患者、台帳にいない患者。職員は一覧が空なのを見て、漏れはないと思う。
- 害：一覧に出ない漏れに誰も気づかない。
- 対策：条件を使っているあいだは、拾えないものを文でいつも出す。使っていない・設定が読めないを、別の文で出す（`next-visit-follow-up.md` 7.2）。
- 確かめている試験（#561）：目安抽出開示 `NB11_the_conditions_say_whether_guides_are_used_and_list_every_kind_of_miss_that_cannot_be_picked`（API の文）／目安一覧設定画面「%s：目安の例が出る」・「R2：%s（予定の超過を使わない）では、予約したが来院しなかった患者も拾えないと書く」・「最終受診からの期間を使うときは、目安の条件を足しても今の文のまま」（画面の表の上の1行）／目安詳細画面「医師が「出さない」にした（HZ-247）：4行の代わりに、先に医師に確かめる注意を出す。%s」（開いた作業で「出さない」が分かる。一覧に出ない患者の漏れは対象外）
- 集計（#558）：画面K9の上の説明と、いまの条件での説明への導線で出す。
- まだ確かめていないこと：漏れそのもの（対策の限界）。表の上の1行に出る例は一部だけで、目安を記録していない患者・1,200日を過ぎた患者・台帳にいない患者は、表の下の全文を読まないと分からない。文が読まれるかは試験では分からない。

### HZ-248 別の患者の目安で拾う

- 起こりうること：連携元の応答の不具合で、架空の患者Aの読みに患者Bの目安が入る。患者番号が付け替わり、別の人の目安を読む。
- 害：Aに要らない連絡が行く。または、Bの目安でAの漏れが隠れる。
- 対策：届いた目安と、読み直した予定の患者を1件ずつ照らし、違えば抽出の全体を止める。死亡・使われていない記録・生年月日の照らしに合わない患者の目安は読まない。閉じる操作は患者の鍵で照らす（`next-visit-follow-up.md` 4.5・8節）。
- 確かめている試験（#561）：目安抽出本体 `NB7_a_guide_of_another_patient_or_a_request_of_another_kind_fails_the_whole_extraction_and_writes_nothing`・`NB7_the_guides_of_a_patient_who_is_deceased_inactive_or_whose_birth_date_differs_are_not_read`／目安抽出開示 `NB7_a_task_picked_by_a_guide_cannot_be_closed_with_the_key_of_another_patient_nor_with_an_old_version`／目安抽出読み `NB5_guides_of_another_tenant_are_never_returned_and_look_like_an_unknown_patient`
- まだ確かめていないこと：本体で別の患者に記録した目安そのもの（HZ-549）は、この照らしでは見つからない。読み直した予定に別の患者の予定が混ざる場合は、既存の予定の読みと同じ照らしを通る作りにしたが、この場面だけの試験は置いていない。

### HZ-249 本体の一覧と継続管理の一覧から、別々の職員が同じ患者に2回電話する

- 起こりうること：受付の職員が本体の「目安はあるが予約がない」の一覧から、看護師が継続管理の対応候補から、同じ日に架空の患者Aへ電話する。
- 害：患者の不信。2つの予約が取られる。
- 対策：条件の説明に「本体の一覧にも同じ患者が出る。連絡の前に、予約が取られていないかを確かめる」と出す（`next-visit-follow-up.md` 7.2）。
- 確かめている試験（#561）：目安抽出開示 `NB11_the_conditions_say_…`（API の文）
- まだ確かめていないこと：**残る危険**。本体は診療支援層を知らないので、本体の一覧に「継続管理で対応中」とは出せない。電話したが予約を取らなかったことは、もう一方の一覧からは分からない。

### HZ-250 目安の読みの失敗で、受診中断・検査漏れの抽出も止まる

- 起こりうること：次回の目安の読みだけが失敗する・遅い・1人の目安が500件を超える。抽出は全部か無しかなので、ほかの条件の抽出も止まる（HZ-229 と同じ形）。
- 害：一覧が古いままで、受診の途切れにも検査の漏れにも気づかない。
- 対策：黙って残りの条件だけで続けない（目安で拾った作業に誤った印が付くため）。失敗の実行を残し、前の一覧と印は変えない。1人の記録の形の崩れは「台帳の要確認」に出し、ほかの患者は続ける。条件を使わない設定なら、目安を1回も読まない（`next-visit-follow-up.md` 8節）。
- 確かめている試験（#561）：目安抽出本体 `NB12_when_only_the_guide_search_or_the_second_appointment_read_fails_nothing_changes_for_any_kind_of_task`・`NB12_opening_a_task_while_the_guide_search_fails_still_shows_the_patient_and_says_the_guide_cannot_be_read`・`NB11_no_guide_is_searched_by_default_when_turned_off_or_when_the_setting_cannot_be_read_neither_by_an_extraction_nor_by_a_detail`／目安抽出拾い `NB12_a_broken_guide_puts_only_that_patient_on_the_list_to_check`・`NB12_an_extraction_that_loses_the_source_at_any_read_changes_no_task_of_any_kind`／目安抽出読み `NB3_500_guides_are_returned_and_the_501st_makes_the_search_422_with_a_failed_audit_of_its_own_kind`
- まだ確かめていないこと：**残る危険**：目安の読みが続けて失敗するあいだ、受診中断も検査漏れも更新されない。失敗が何日続いたら誰に知らせるかは HZ-209 と同じく決めていない。

### HZ-251 次回の目安で拾って閉じた作業が、その後の本当の受診の途切れを隠す

- 起こりうること：架空の患者が、目安の日を過ぎて、予約のないまま来たばかりで受診している。次回の目安の条件だけで拾われ、看護師が「その他」か「受診を確かめた」で閉じる。その後、受診も予約もないまま、最終受診からの期間の日数がたつ。最後の受診は作業を作る前（同じ日を含む）なので、受診と予約の事実は作ったときと同じで、「同じ事実」とみなすと作業を作らない（HZ-237 の逆向き）。
- 害：次回の目安の条件を使い始めただけで、今まで拾えていた受診の途切れが、誰の作業にもならない。「閉じた後も」の欄には閉じた直後から出たままなので、途切れても見え方が変わらない。糖尿病の治療の中断に気づくのが遅れる。
- 対策：予定の超過・最終受診からの期間で当たったときは、その2つの理由を1つでも持つ閉じた作業とだけ比べて、作るかを決める。次回の目安だけで拾った作業では抑えない（`next-visit-follow-up.md` 5.3、5.7 の29・30）。拾い直しの日数を使わない設定（既定）でも拾う。
- 確かめている試験（#561。PR #1175 の臨床安全 S1・動作確認 Q1）：目安抽出実装 `A_patient_whose_guide_task_was_closed_is_picked_when_the_visits_stop_on_the_same_day_as_a_patient_without_a_guide`（抽出から閉じる操作まで通す。「その他」「受診を確かめた」の両方の閉じ方。目安の記録のない患者と同じ日に拾う）・`A_task_picked_only_by_the_guide_does_not_hide_the_patient_when_the_visits_stop_later`（同じ2つの閉じ方の判定。前の日は作らず、当日と100日後は作る。次回の目安の条件を使わない場合と比べる）・`The_closed_task_shown_for_a_suppressed_patient_is_one_that_deals_with_a_condition_met_now`（抑えたとき、欄が取り消した作業を指さない）
- まだ確かめていないこと：**残る危険**：次回の目安で拾って対応を終えたばかりの患者でも、最終受診からの期間の日数がたてば、もう一度作業になる（目安の作業が開いている間に日数がたっていれば、閉じた次の抽出ですぐに）。2度目の連絡になりうるが、漏らすより害が小さい側に倒した。作り直した作業から、前の作業があったことは分からない（HZ-203 の残る危険と同じ）。予定の超過の条件（C1）で同じことが起きる場面は、試験を置いていない（判定は最終受診からの期間と同じ関数）。

### HZ-252 抽出していない・失敗した月の「拾った 0件」「要確認 0件」を、漏れがないと読む

- 起こりうること：責任者が集計を開き、抽出をしていない月や、連携元を読めなかった月の0件を見て、受診の途切れた患者はいないと読む。
- 害：途切れた患者の対応が行われず、治療の中断に気づくのが遅れる。
- 対策：実行の数を、条件を使って終えた・条件なし・連携元の失敗の3つに分けて返す。有効な抽出がなければ「要確認」は `null` で、画面は「まだ確かめていない」と出す（REQ-811 の1、`care-metrics.md` 5.3・14.4）。
- 確かめている試験：集計API `MT16_いまの数の日時は_その数を更新した抽出の日時で_確かめていなければnull`／集計規則 `MT15_種類ごとに_探した実行と探さなかった理由を分ける`／集計画面 `HZ-252・HZ-253：一度も探していない月は、理由の4つ（重なりも）を出し、0件を漏れがないと読ませない`
- まだ確かめていないこと：抽出の回数が少ないことが問題かは、ZERO は判断しない（日数と回数を出すだけ）。

### HZ-253 片方の種類の条件だけを使った月に、もう片方の「0件」を漏れがないと読む

- 起こりうること：受診中断の条件だけを使った月（途中でやめた・片方の設定だけが読めない月も）の、検査の結果なしの「0件」を、結果のない指示はないと読む。
- 害：結果のない指示や受診の途切れに誰も気づかない（HZ-227 と同じ害）。
- 対策：種類ごとに、探した実行の数・日数・最後の日と、探さなかった理由を返す。画面は列の見出しに「この期間は探していない」「一部の日だけ探した」と理由を出し、0件のそばにも添える（REQ-811 の1、`care-metrics.md` 5.3・14.4）。
- 確かめている試験：集計規則 `MT15_種類ごとに_探した実行と探さなかった理由を分ける`／集計画面 `HZ-253：一部だけ探した月は注意の印と、ほかの回が使っていない・読めないことを出す`・`HZ-253・HZ-227：途中で抽出が止まった月は「の後は探していない」を添え、月末まで探した月には添えない（日本時間の日付で比べる）`／通し（集計）の V-52（検査の結果なしを一部の日だけ探した組。開いた直後に 1366×768・1366×660 で、列の見出しの「一部の日だけ探した」と理由、0件のます「探した9日の中で0件」が送らずに見える）・V-53（検査の結果なしを一度も探していない期間に、前から開いた作業が1件の組。1366×660 で、表の10行（使っていた条件から取り消した作業まで）のどれを読んでいる間も、列の見出しの印「この期間は探していない」と理由が見える）。どちらも応答は差し替え
- まだ確かめていないこと：下まで送る確かめ（V-53）は、上の組の 1366×660 の、表の行の範囲だけ。表の外（台帳・抽出・条件の移り変わりの部分）まで送ったとき、1366×768 などほかの大きさ、一部の日だけ探した組、受診中断の側を探していない組、スクロールバーが幅を取る場合は確かめていない。応答を差し替えているので、サーバーの応答の形との一致は V-52・V-53 では分からない。

### HZ-254 抽出の失敗が続いているのに、前に確かめた「要確認 0件」「閉じた後も 0件」を、いま確かめた0件と読む

- 起こりうること：連携元の失敗などが続いた後で、古い抽出の結果を今の状態と読む。
- 害：読めなくなった患者や、閉じた後も途切れている患者を見に行かない。
- 対策：「要確認」「閉じた後も」には、その数を更新した抽出の日時を付ける（最後の実行の日時は付けない）。一度も確かめていなければ `null`。画面は、古い数があれば右の区画の上に知らせを出す（REQ-811 の1、`care-metrics.md` 5.5・14.4）。
- 確かめている試験：集計API `MT16_いまの数の日時は_その数を更新した抽出の日時で_確かめていなければnull`／集計画面 `HZ-254：連携元の失敗・条件なしの後は、前の抽出の数であることを、開いている作業が0件でも出す`・`HZ-254：片方の種類だけ古ければ、その種類の名前で出す`・`HZ-254：一度も抽出していない・どの数も確かめていない・確かめ済みの片方だけ、の3つを分ける`・`V-55・HZ-254：知らせの全文と、閉じた後も（種類ごと）・台帳の要確認の横の抽出の日時が出る`／集計API `MT16_閉じた後もと要確認がある組は_失敗_条件なし_片方だけの抽出で_更新した数だけ日時が進む`／通し（集計）の V-52（最後の抽出が連携元の失敗の組。開いた直後に 1366×768・1366×660 で、知らせの全文と右の区画の4つの行が送らずに見え、閉じた後も・台帳の要確認の行に前の抽出の日時がある。応答は差し替え）
- まだ確かめていないこと：失敗が何日続いたら誰に知らせるかは決めていない（HZ-209 と同じ）。通し試験は連携元の失敗の組だけで、ほかの場合（条件なし・片方の種類だけ・確かめていない）は画面の試験で確かめる。

### HZ-255 「対応済み 6件」を、受診した6人と読む

- 起こりうること：連絡がつかないまま閉じた作業や、拾い直した同じ患者も入った件数を、受診に戻った人数と読む。
- 害：継続管理がうまく回っていると誤り、手順を見直さない。
- 対策：合計と閉じ方の内訳を並べ、「受診した人数ではありません」「どの数も件数で、人数ではありません」を出す（`care-metrics.md` 5.3・14.3）。
- 確かめている試験：集計API `MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない`／集計画面 `HZ-253・HZ-255：期間といまを分け、開いても抽出を動かさず、null は0件と出さない`／通し（集計）の V-52（画面の上の説明の1段落目が、開いた直後に 1366×768・1366×660 で送らずに全部見える。応答は差し替え。「件数で、人数ではありません」の文言そのものと「受診した人数ではありません」は照らしていない）
- まだ確かめていないこと：**残る危険**：注意の文が読まれるかは、使ってみないと分からない。

### HZ-256 閉じるまでの日数が短いので、うまく回っていると読む

- 起こりうること：閉じた作業だけの中央値を見る。長く開いたままの作業は入っていない。
- 害：対応されずに残っている患者に気づかない。
- 対策：開いたままの作業の、作ってからの日数（`openAgeDays`）と、割当・連絡のないまま閉じた件数（`none`）、一度も担当を決めていない・連絡を試みていない数を並べて出す（`care-metrics.md` 5.3）。
- 確かめている試験：集計規則 `MT5_中央値と最大は件数が0なら値なし`・`MT3_期間の終わりの数は_後の割当_連絡_閉じるで変わらない`／集計API `MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない`／通し（集計）の V-52（開いた直後に 1366×768 で、開いていた作業の「作ってから」の中央値・最長と、一度も担当を決めていない数が送らずに見える。1366×660 で見えることを測るのは開いていた作業の件数まで。応答は差し替え）
- まだ確かめていないこと：「この期間に対応済みにした作業だけ」の注意の文の表示は、撮影で確かめただけ。割当・連絡のないまま閉じた件数（`none`）と、一度も連絡を試みていない数の見え方は、通し試験で確かめていない。

### HZ-257 期間の終わりの数と、いまの数を取り違える

- 起こりうること：先月の終わりに開いていた件数を、いま残っている件数と読む。または逆。
- 害：残っている作業を片付いたと思う。
- 対策：左右の区画に分け、期間の終わりの数には「〇月〇日が終わった時点（いまの数ではありません）」、一覧の見出しには期間の終わりより後に閉じた作業が入ることを書く。戻れない数は「いま」だけに出す（`care-metrics.md` 5.2・14.3・14.6）。
- 確かめている試験：集計API `MT3_過ぎた期間の数は_後の抽出や操作で変わらない`／集計画面 `HZ-257：期間の終わりの数には、終わりより後に閉じた作業が入ることを書き、今日までの期間には書かない`・`HZ-257：前の月を続けて押し、前の応答が後から届いても、後に頼んだ期間だけを出す`・`HZ-257：サーバーの400では、見出しの期間と数を両方とも前の応答に戻し、欄の下に誤りを出す`／通し（集計）の V-54（期間の終わりに開いていた作業の一覧で、期間の終わりより後に閉じた作業も入ることを書いた文が、1366×768・1366×660 で送らずに見える。応答は差し替え）
- まだ確かめていないこと：なし

### HZ-258 数から降りた一覧が、その数と違う作業を出す

- 起こりうること：「担当を決めていない 2件」を押すと、別の条件で選んだ作業が並ぶ。誤った指定を無視して全部の一覧が出る。
- 害：割り当てるべき患者を見落とす。
- 対策：作業を選ぶ関数を集計と一覧で1つにし、誤った指定は 400 にする。画面は、応答の絞り込みが頼んだものと違えば行を出さない（REQ-811 の4、`care-metrics.md` 6.2）。
- 確かめている試験：集計API `MT8_期間のすべての数から降りた一覧の行の数が一致し_件数と行の形は変わらない`・`MT9_誤った絞り込みは400で_絞り込みのない一覧の応答は変わらない`／集計画面 `HZ-258：数を押すと、その数の条件で一覧を読み、戻るとフォーカスが押した数に戻り、抽出は動かない`・`HZ-258：応答の絞り込みが頼んだものと違えば、行を出さず失敗にする`・`HZ-258：「一度も連絡を試みていない」の数からも降りられる`・`HZ-258：いまの数（…）を押すと、その数の条件で一覧を読む`（開いている作業・担当なし・担当ごと）・`HZ-258：「…」の数は対応候補の欄へ移り、抽出は動かず、［集計に戻る］で戻る`（閉じた後も・要確認）／集計API `MT8_MT7_いまのすべての数から降りた行の数が一致する`／通し（症例2）の CASE-02（本物のサーバーで、受診中断の「対応済み（予約あり）」の数を押すと、行の数がその数と一致し、閉じた患者の行があり、同じ読みの別の患者の行はない）
- まだ確かめていないこと：降りている間に作業が変わると件数は違いうる（一覧の見出しに出す）。

### HZ-259 条件の1つの設定が読めなかった間の「拾った作業」を、全部の条件で探した数と読む

- 起こりうること：受診中断の条件の1つだけ読めない月の件数を、そのまま受け取る。
- 害：読めなかった条件に当たる患者の漏れに気づかない。
- 対策：条件の行と「拾った作業」の横に「設定が読めない間があった」と間を出す。読めない条件を「使っていない」と書かない（`care-metrics.md` 14.4・14.5）。
- 確かめている試験：集計画面 `HZ-259：途中の間だけ読めないときは、値の並びに入れず、間を出す`・`HZ-259：期間の全部で読めなければ「使っていない」と書かず「設定が読めない」とする`・`HZ-259：同じ日に読めなくなって直ったときは時刻を添え、間が2つなら「ほかに1回」とする`・`HZ-259：期間の抽出で条件の設定が読めなかったら、「拾った作業」の横にも印を出す`／集計API `MT6_MT15_設定が読めない実行は_その条件の種類の読めない回に数える`／通し（集計）の V-52（途中の間だけ読めない組で、条件のますの印と間、「拾った作業」の印が、1366×768・1366×660 で送らずに見える。応答は差し替え）
- まだ確かめていないこと：なし

### HZ-260 条件の値を変えた前後の数を比べ、患者が増えた・減ったと読む

- 起こりうること：予定の超過を14日から21日に変えた月の件数を、前の月と比べる。
- 害：抽出の条件の変化を、患者の受診の変化と取り違える。
- 対策：期間の中の値の変化と、最初に抽出した日を出す。前の月との差や割合は出さない（REQ-811 の2、`care-metrics.md` 5.4・14.5）。
- 確かめている試験：集計規則 `MT6_条件の値は完了した実行だけで_期間の最初の実行はいつも入る`／集計画面 `HZ-260：値が変わったら前後と最初に抽出した日を出し、2回以上は縮める`／通し（集計）の V-52（値が1回変わった組で、前後の値と最初に抽出した日が、1366×768・1366×660 で送らずに見える。応答は差し替え）
- まだ確かめていないこと：なし

### HZ-261 集計を職員の評価に使い、連絡がつかないまま早く閉じる方へ寄る

- 起こりうること：担当ごとの閉じた数や日数を並べて比べる。
- 害：連絡や確認を省いて閉じ、受診の途切れた患者が残る。
- 対策：職員ごとの閉じた数・日数を返さない。担当ごとの開いた件数は表示名の順（REQ-811 の3、`care-metrics.md` 5.5）。
- 確かめている試験：集計API `MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない`（応答の項目がこの一覧のとおりで、足すと落ちる）
- まだ確かめていないこと：**残る危険**：数を見て個人を評価することは、仕組みでは止められない。表示名の順は、担当が1人の場面でしか確かめていない。

### HZ-262 1回の連絡が、2件の連絡の記録として残る

- 起こりうること：看護師が電話の後に連絡を書いて［記録する］を押す。サーバーには記録されたが、応答が届かず「記録できませんでした」と出る。看護師は記録されていないと思い、書き直して記録する。画面が前と違う送信の番号（`clientRequestId`）で送ると、サーバーは別の連絡と見て、2件目を残す。
- 害：次の担当が、連絡した回数と経過を誤って読む。2回かけてつながらなかったと見て、もう一度かけるはずの患者を「連絡がつかない」で閉じると、受診の途切れが続く。
- 対策：連絡の書式を開いたときに送信の番号を作り、失敗の後の押し直しは同じ番号で送る（`care-followup.md` 12.6）。書いている間・失敗の後にもう一度［連絡を記録する］を押しても、書式・入力・番号を作り直さず、送っている間は何もしない（同。#825）。サーバーは、同じ番号・同じ中身の再送には前の結果を返し、中身が違えば 409 `client-request-id-reused` で何も書かない（同 8.2）。2件残ったときは、片方に誤記の印を付けると、一覧の連絡の回数に数えない（REQ-805 の1、REQ-807）。
- 確かめている試験：
  - サーバー：継続失敗 `IDEMPOTENCY_resending_the_same_contact_returns_the_same_result_without_a_second_row`・`IDEMPOTENCY_same_client_request_id_with_another_task_patient_or_content_is_rejected_and_nothing_is_added`
  - 画面（#825。偽の API に当て、送った本文を見る）：継続器受入「失敗（%s）の後も、日・時刻・方法・結果・メモが残り、送り直しは同じ日時・同じ requestId」・「書いている途中でもう一度［連絡を記録する］を押しても…」・「失敗（%s）の後にもう一度［連絡を記録する］を押しても…（同じ連絡を2件残さない）」・「送っている間にもう一度［連絡を記録する］を押しても何も起きず…」・「送っている間にもう一度［連絡を記録する］を押し、その後に失敗（%s）しても…」、継続器実装「送っている間も［記録する］は disabled にせず…」（送っている間にもう一度押しても、送るのは1回）。押し直すたびに書式を作り直す形に壊すと、継続器受入の5件が落ちた（PR #1349）。
- まだ確かめていないこと：
  - **残る危険（前からある2つの道。#825 の画面の設計のとおり、PR #1349 では直していない）**：どちらも、最初の送信がサーバーに記録されていると2件になる。
    - 応答がなかった後に［やめる］で書式を閉じ、もう一度書いて記録する。新しい書式は新しい番号で送る（この動きは今の決まりで、継続器受入「%sに［連絡を記録する］を押すと、結果とメモが空の新しい書式になり、前と違う clientRequestId で送る」が確かめている）。閉じるときに、記録されていたかを確かめる案内は出ない。
    - 応答がなかった後に入力を直して［記録する］を押すと、409 `client-request-id-reused` になる。画面は「書式を閉じて、もう一度記録してください。」と案内するので、そのとおりにすると2件になる。
  - 応答がなかった後に、記録せずに一覧や別の作業へ移り、開き直して書いたときも、番号は新しくなる（コードを読んだ見込み。動かしていない）。離れるときの確かめは作っていない（`care-followup.md` 12.12 の「#556 では作っていない」）。
  - 直し方の案（画面の設計。#825 のコメント）：応答がないときは「記録できませんでした」と言い切らず、作業を読み直して、同じ記録がないかを確かめてから記録するよう案内する。まだ作っていない。
  - 409 `client-request-id-reused` の後の画面の文と動きには、試験がない。応答が失われた後の送り直しで1件だけ残ることは、サーバーと画面の試験で別々に確かめただけで、通しでは確かめていない。

---

## 書き出し・取り込み（HZ-301〜399）

医療機関単位の書き出しと空の DB への取り込みの実演（`docs/specs/tenant-export.md`、ADR-0028、#274）で書き始めた。患者の識別（HZ-011）と記録（HZ-103・HZ-108）の危険の、取り込みの経路の版にあたる。通常の書き込みでは、アプリが他の値から決めるので食い違いようがない値（記録の患者は受付から決める、など）が、取り込みではファイルに別々に書かれていて、細工や書き出しの不具合で食い違ったまま入りうる（`tenant-export.md` 3.3節）。試験は、受入テスト（PR #331、qa。リスクA）と、#274 の実装の PR で足した補いの試験（拒んだ理由の種類を確かめる `TenantExportRejectionReasonTests`）で、どちらも `tests/Zero.Api.Tests/TenantExport/` にある。取り込みで拒んだ理由は、出力に「ファイル・行・項目・規則の符号」で出る（値は出さない。`tenant-export.md` 3.1節）。

### HZ-301 取り込みで、受付・記録・記録の版が別の患者に結び付く

- 起こりうること：運用者が復元の演習や引っ越しで書き出しを空の DB に取り込む。書き出しの不具合や、書き出したフォルダの細工で、次のような食い違った行が入る。
  - 受付の `patientId` が別の患者（同じ医療機関の別の患者、または取り込み先の別の医療機関の患者）を指す。
  - 記録（`clinical_record`）と、その版・下書きの `patientId` がそろって別の患者 Y に書き換わり、受付は患者 X のまま（どの参照も実在する）。
  - 記録の版の `patientDemographicsVersion` が、別の患者にだけある基本情報の版を指す（確定した時点の氏名が別人のものに見える）。
  - 取り込みで ID を振り直して対応表で付け替える形にすると、付け替えの誤りが新しい取り違えの経路になる。
- 害：取り込み先で、医師が開いた患者の診療録に別人の所見・計画が出る。別人のアレルギーや処方の根拠を見て判断する（HZ-108 と同じ害が、取り込んだ過去の記録すべてに及ぶ）。
- 対策：内部の ID と医療機関 ID を書き出しでも取り込みでもそのまま保ち、付け替えをしない（`tenant-export.md` 2.2節の A、ADR-0028）。モジュールをまたぐ参照の実在と組み合わせを、持ち主のモジュールの公開の口で確かめる（受付の患者の実在、記録の受付と患者の組、記録の版の患者と基本情報の版の組と時点。同 3.3節の (A)）。同じモジュールの中の参照は DB の複合の外部キーで守る。どれかに反したら取り込み全体を取り消し、医療機関は無効のまま残す（同 10節）。例外は、予約の 6.2 の 1(c) に反する予約を拒まずに入れて知らせる1つだけで（HZ-307、352周）、予約の外部キーの検査を含むほかの検査は今までどおり拒む。各行は通常の書き込みと同じ専用の型（`PatientId`、`PatientNumber` の検査用の数字など）に読んでから入れる（同 6.2節の5）。
- 確かめている試験（#274）：`Import_RejectsATamperedExportWritesNothingAndLeavesTheTenantInactive`（`tenant-export.md` 8節の5 の (a) 受付の患者を別の医療機関の患者に、(g) 記録の患者を同じ医療機関の別の患者に、(h) 記録の版の基本情報の版を別の患者の版に書き換えた書き出し）・`Import_RejectsEachTamperForTheIntendedRule`（(a) は `reference.missing`、(g) は `reference.patient_mismatch`、(h) は `reference.missing`、確定より後に記録された同じ患者の版を指す細工（h2）は `records.demographics_after_finalized` で拒むこと）・`Import_PreservesReferencesBetweenDataWithoutRenumberingAnyId`・`Import_RestoresEveryRowOfEveryTableOfTheV1ScopeColumnForColumn`。実装の PR で、組み合わせの確かめを外すと (g) が、版の組を患者を見ずに番号だけで確かめると (h) が落ちることを確かめた。受付の患者の実在の確かめを外したときは、(a) は記録の受付と患者の組の確かめでも拒まれるので受入試験は落ちず、`Import_RejectsEachTamperForTheIntendedRule` の (a) が落ちる（二重の守り）。
- 確かめている試験（#612、保険と組合せ番号の対応。`tests/Zero.Api.Tests/TenantExport/Issue612InsuranceExportTests.cs`・`Issue612InsuranceExportImplementationTests.cs`）：`Insurance_Import_RejectsEachTamperAndWritesNothing`（版・確かめ・確かめ終わり・組合せの中身が別の患者の件・版を指す細工、版のない件）と `Insurance_Import_RejectsEachTamperWithTheIntendedRuleAndLine`（同じ細工が `reference.patient_mismatch`・`patients.insurance_without_versions` などの規則の符号と行の番号で拒まれる。組の中身の版が別の件の版・位置に合わない種類・書き出しにない版）、`Insurance_RoundTrip_RandomOperationOrderNeverBindsAnInsuranceVersionToAnotherPatientOrTenant`（種 6121・6122）、`Insurance_RoundTrip_CombinationMembersAndRemovalsKeepEveryColumnAndStayBoundToTheSameVersions`。
- 対策（#470、病名の取消。`diseases.md` 15.9）：取消の行（`orders/disease_cancellation.ndjson`。形の版16から）は、操作した受付が実在して受付の患者が取消の `patientId` と同じこと（`IPortableEncounterCheck`。`reference.missing`・`reference.patient_mismatch`）、取消した病名が書き出しの中の病名で取消の `patientId` が病名の患者と同じこと（`orders.disease_cancellation_mismatch`）、取消した版が同じ病名の版で番号が合うこと（`orders.disease_cancellation_mismatch`・`reference.missing`）を確かめ、1つでも反すれば取り込み全体を取り消す。DB でも、取消の行は病名の患者と同じ患者・同じ病名の版だけを指す複合の外部キーで縛る（15.3）。取消の行の確かめは病名の4つのファイルの確かめの後に行う。取消の確定・確定者の側の確かめと、取消を書き出さないときの危険は HZ-304 に書いた。
- 確かめている試験（#470。`tests/Zero.Api.Tests/TenantExport/Issue470DiseaseCancelExportTests.cs`）：`DZ43_REQ406_16_a_tampered_cancellation_is_refused_by_the_intended_rule_and_nothing_is_written`（c1 操作した受付を別の患者の受付に → `reference.patient_mismatch`、c2 受付がない → `reference.missing`、c4 取消の患者を病名の患者と違う患者に・c5 別の患者の病名の取消に → `orders.disease_cancellation_mismatch`、c6 書き出しにない病名 → `reference.missing`、c7 別の病名の版・c8 版の番号が合わない → `orders.disease_cancellation_mismatch`、c9 書き出しにない版 → `reference.missing`。どれも DB の外部キーより先にアプリの確かめが止め、何も入らず、出力に病名・理由の値が出ない）・`DZ43_REQ406_16_a_tenant_with_cancelled_diseases_round_trips_and_the_cancelled_diseases_stay_cancelled_in_every_read`（取消の行が全部の列で元と同じ）。
- #561 の試験の印 `HZ-301`（目安抽出範囲 `The_guide_is_read_for_every_open_task_and_for_a_closed_one_only_while_the_enrollment_is_active`・`A_closed_task_stops_showing_the_guide_when_the_enrollment_ends_later`、目安抽出本体 `NB4_the_memo_the_physician_and_the_reason_for_removal_never_appear_in_the_searches_care_responses_logs_or_care_tables`）は、この行の取り込みの結び付きを確かめていない。確かめているのは、登録を終えた患者の閉じた作業で目安を読まないことと、目安のメモ・医師・取り除きの理由が出ないこと。印は、番号が決まる前の候補の番号のまま。この行の根拠にしない。
- 患者の背景（アレルギー・既往歴・他院の処方薬。#609）の件・版・台帳が別の患者に結び付く危険と、その対策・試験は HZ-316 に書いた。
- まだ確かめていないこと：
  - 書き出しの細工のうち、参照の組み合わせが正しいまま中身だけを正規の値の範囲で書き換えたもの（例：受付と記録の患者をそろって別の患者に書き換え、受付の行も合わせる）は、取り込みの確かめでは見つからない。ハッシュ値は運ぶ途中の壊れを見つけるだけで、改ざんを防ぐ署名ではない（`tenant-export.md` 12節の4。暗号化・署名は M4・本番前に必ず決める）。
  - 承継の移行（他の製品から来るデータ。ID を振り直す）は M4 の別の検証で、この行の対策（ID を保つ）が使えない。そのときに付け替えの取り違えの行を足す。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：文書・差し込み・写し・印刷・交付が別の患者に結び付いて入る。対策（`documents.md` 11節の X1〜X4・X7）：文書の患者が受付の患者と同じこと、差し込みの出所が実在してその患者の値で、写しが出所と同じこと、血圧の上下、写した元が同じ患者の療養計画書の版であることを照らし、1つでも反すれば全体を拒む。正しい操作の後にできる形（結び付けの取消の後に残る差し込みなど）は拒まない。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Export `DOC27_HZ308_a_tampered_export_is_refused_by_the_rule_that_guards_it_and_nothing_is_written`（X1〜X4・X7 の細工）・`DOC27_HZ315_the_same_result_in_the_documents_of_both_patients_after_the_report_was_relinked_round_trips`。印刷・交付の患者・版・受付（#550 の C）は PrintExport `DOC27_HZ308_K1_K3_prints_handovers_methods_and_the_setting_made_by_ordinary_operations_round_trip_unchanged`・`DOC27_HZ308_K1_K3_K7_a_tampered_print_handover_or_method_is_refused_and_nothing_is_written`／OutputRule `DOC27_HZ308_each_tampering_of_a_print_a_handover_a_method_or_a_setting_is_refused_by_its_own_rule`。見つけられない細工：差し込んだ時に今の値・確認済みだったか、前の作り方の版で作った病名・処方の文。
- 確かめている試験（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`。対策は `tenant-export.md` 33節）：刷った事実と、刷った医師の既読が往復で変わらないこと、別の患者の記録・報告・結び付けを指す行を拒むこと：RecordPrintExport `DOC38_HZ301_prints_and_the_acknowledgements_of_doctors_who_only_printed_round_trip_unchanged`・RecordPrintExport `DOC38_HZ301_a_tampered_print_link_or_acknowledgement_is_refused_and_nothing_is_written`／RecordPrintRule `DOC38_HZ301_each_tampering_of_a_print_is_refused_by_its_own_rule`。残る危険：刷った後に取り消された報告では、結び付けの行だけを落とした細工を見分けられず、後の取消が刷った医師に出なくなる。
- 記録の版の印刷（#550 の D）の試験の続き：RecordPrintRule `DOC38_HZ301_a_version_36_export_is_read_without_prints_and_one_claiming_36_with_the_files_is_refused`。残る危険の続き（`tenant-export.md` 33節）：印刷の行を結び付けの行ごと落とした細工と、刷った職員を、その時点で医師だった別の医師に替えた細工も見分けられない。前の細工では刷ったこと自体が消え、後の細工では、後の取消の知らせが刷っていない医師に出て、刷った医師に出ない。

### HZ-302 書き出し・取り込みで、他の医療機関のデータが混ざる

- 起こりうること：
  - 医療機関 A の書き出しに、同じ DB の医療機関 B の患者・受付・記録・職員・監査の記録が混ざる（読みの共通フィルタや行単位のセキュリティの抜け）。B の患者は A と同じ患者番号・似た氏名を持ちうる（患者番号は医療機関ごとの連番）。
  - 既に医療機関 C が動いている DB に A を取り込み、C の行が変わる、A の職員から C の患者が見える、C の職員から A の患者が見える。
  - 書き出しに2つ目の医療機関や、行ごとの `tenantId` を足した細工で、別の医療機関のデータとして入る。
- 害：取り込み先で、自院の患者として別の医療機関の患者を開く（同じ患者番号・似た氏名の取り違え）。別の医療機関の診療録が漏れる（HZ-011 の取り込み版）。
- 対策：医療機関の項目は各行に持たせず目録に1つだけ書き、形の上で2つの医療機関を1つの書き出しに入れられない（`tenant-export.md` 2.2節）。書き出しは `ITenantContext` からだけ医療機関を決め、口に `TenantId` の引数を持たせない（同 8節の6）。取り込みは目録の医療機関 ID・コードが既にあれば拒み、知らない項目を拒む（同 6.2節の3、8節の5 の (b)(c)(f)）。取り込み先でも行単位のセキュリティと照会の共通フィルタで分ける（REQ-703、NFR-015、ADR-0004・ADR-0015）。
- 確かめている試験（#274）：`Export_ContainsNoRowOfOtherTenant`（B の UUID と目印の文字列が生のバイト列に出ない。職種の変更の履歴の番号は行の `id` 項目で比べ、比べた件数が0でないことも確かめる）・`Export_ReferencesAreClosedWithinTheExport`・`Import_IntoAnEmptyDatabaseShowsOnlyTheImportedTenantAndNoRowOfAnotherTenant`・`Import_IntoADatabaseWithAnotherTenant_LeavesItsRowsUnchangedAndDoesNotLeakInEitherDirection`・`Import_RejectsATamperedExportWritesNothingAndLeavesTheTenantInactive`（8節の5 の (a)(b)(c)(f)）・`Import_RejectsTheSameExportImportedTwice`・`TenantPortableSection_ImplementationsNeverTakeATenantIdParameter`・`RandomOperationOrder_AcrossTwoTenants_ExportThenImportKeepsRowsBytesAndIsolation`。確定者を、取り込み先に既にある医療機関 C の医師に書き換えた細工（8節の5 の (m)）は、職員の実在を行単位のセキュリティの内側で確かめるので「いない職員」として拒む（`Import_RejectsEachTamperForTheIntendedRule` の (m) が `reference.missing` を確かめる）。
- 確かめている試験（#612、保険）：`Insurance_Import_RejectsReferencesToAnotherTenantsStaffOrInsuranceAndLeavesTheOtherTenantUntouched`（他の医療機関の職員・件を指す細工を拒み、取り込み先の別の医療機関が変わらない）、`Insurance_Export_OfOneTenantNeverContainsAnotherTenantsInsuranceAndImportsSideBySideStayApart`。組合せの中身の版は Patients の公開の口 `IPortableInsuranceCheck` で行単位のセキュリティの内側から読むので、別の医療機関の版は「ない」（`reference.missing`）。
- 確かめている試験（#949、検査結果への対応）：`FollowUps_Export_ContainsNoRowOfAnotherTenantAndImportNeitherTouchesNorAcceptsIdsOfAnotherTenant`。
- 確かめている試験（#752、見えない文字だけの目的・取消の理由）：`tests/Zero.Api.Tests/TenantExport/Issue752BlankPurposeRoundTripTests.cs` の `NR12_a_purpose_and_a_cancel_reason_finalized_before_the_stricter_check_survive_export_and_import_unchanged`（入口の判定を厳しくする前に確定した依頼があっても、書き出しの取り込みが拒まれず、元のまま戻る。混ざらないことではなく、戻せることの確かめ）。
- 確かめている試験（継続管理の「閉じた後も」の印。#1019・#562）：`AC4_import_still_refuses_a_still_matching_reference_that_is_not_a_done_task_of_the_same_enrollment`（`Issue1019ReenrollmentExportTests.cs`。取り込み先に別の医療機関の作業を指す細工を拒む）／検査漏れ別登録 `Db_refuses_a_still_matching_missed_visit_mark_that_points_to_another_tenant_patient_or_enrollment`（受診中断の列）・検査漏れDB `LM7_db_refuses_a_still_matching_mark_that_points_to_a_task_of_another_enrollment`（検査漏れの列。どちらも、別の医療機関・別の患者・前の登録の作業を DB の外部キーが拒む）。
- 確かめている試験（#609、患者の背景の5表）：背景出入 `PB6_The_export_holds_no_background_of_another_clinic_and_an_import_does_not_change_or_show_it`（書き出しに別の医療機関の5表の ID と目印が出ない。取り込みの前後で、既にある医療機関の行が変わらず、互いの患者が見えない）・`PB6_Pointing_at_a_patient_an_entry_or_a_staff_of_another_clinic_already_at_the_target_is_refused_as_missing`（取り込み先に実在する別の医療機関の患者・件・職員を指す細工を `reference.missing` で拒む）・`PB9_Any_order_of_operations_in_two_clinics_survives_the_round_trip`（操作の順番を乱数（種を固定）で入れ替えた2つの医療機関）。
- まだ確かめていないこと：
  - 共通フィルタと行単位のセキュリティを外した接続で読むと `Export_ContainsNoRowOfOtherTenant` が落ちることは、実装の PR で壊して確かめていない（書き出しの照会は各モジュールの SQL に `tenant_id = @tenant` を書き、実行用の利用者の行単位のセキュリティの下で読む。2つを同時に外す壊し方が、モジュールごとの SQL の書き換えになるため）。
  - v1 の範囲の外の表（会計連携の台帳、医療機関の設定、認証と認可の出来事の履歴）は、範囲に足すときに同じ確かめを足す（`tenant-export.md` 9節）。
  - 書き出したファイルを運ぶ途中・置いた場所で、別の医療機関の書き出しと取り違えて取り込む運用の誤りは、目録の医療機関コードを運用者が見ることだけが守り（手順書は M4）。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：文書の表も `tenant_id` と行単位のセキュリティ（FORCE）で分け、書き出しはその医療機関の行だけを出し、取り込みで照らす相手は取り込み先の医療機関の行の中だけで探す（`documents.md` 5節・11節）。別の医療機関の行を指すものは、見つからない ID と同じに拒む。確かめている試験（作成・確定・書き出し。`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Database `DOC26_NFR015_1_another_clinic_sees_and_changes_no_row_of_any_table_through_the_app_connection`／RoleAudit `DOC26_NFR015_1_another_clinics_documents_versions_and_copy_sources_are_the_same_404_as_unknown_ids_at_every_route`／Export `DOC27_REQ703_the_export_of_one_clinic_has_no_document_row_of_the_other_clinic_in_any_file`・`DOC27_REQ703_an_id_of_another_clinic_in_the_same_database_is_refused_for_the_same_reason_as_an_unknown_id`。印刷・交付・渡し方（#550 の C）：PrintDatabase `DOC26_HZ103_print_and_handover_rows_are_append_only_even_for_the_owner_and_no_row_is_visible_to_another_clinic`／PrintRoleAudit `DOC26_NFR015_1_another_clinics_document_patient_encounter_and_method_are_the_same_404_as_unknown_ids_at_every_print_handover_and_count_route`／PrintExport `DOC27_REQ703_the_export_of_one_clinic_has_no_print_handover_or_method_of_the_other_clinic_in_any_file`・`DOC27_HZ308_K1_K3_K7_a_tampered_print_handover_or_method_is_refused_and_nothing_is_written`（別の医療機関に実在する ID を、見つからない ID と同じ規則で拒む）。
- 確かめている試験（記録の版の印刷。#550 の D）：Issue550RecordPrintExport `DOC38_REQ703_the_export_of_one_clinic_has_no_print_of_the_other_clinic`。

### HZ-303 取り込みで、記録の作成者・確定者・担当医が別の職員に結び付く、または確定できない職種の職員が確定者になる

- 起こりうること：書き出しの不具合や細工で、記録の版の `finalizedBy`・`author`、受付の `attendingPhysician` などが、別の実在の職員を指す。または、その時点で医師の職種を持たない職員（医事職員など）を担当医・確定者として指す。今の職種で確かめる実装だと、後で職種が変わった職員の過去の記録を誤って拒む、または逆に通す。
- 害：取り込み先で、記録を誰が確定したかが誤って見え、内容の問い合わせ・責任の所在・訂正の判断を別の医師に向ける。医師でない職員が確定した記録に見え、確定の真正性が崩れる。
- 対策：作成者・確定者の参照の実在を Access の公開の口で確かめる（`tenant-export.md` 3.3節の (A)）。担当医が医師であること、記録の作成者・確定者がその時点で記録を書ける職種であることを、行の日時の時点の職種（職員の職種と職種の変更の履歴から決める）で確かめる（同 3.3節の (B)）。作成者・確定者と日時をそのまま入れ、DB の既定値に任せない（同 6.2節の5）。元と取り込み先で作成者・確定者を比べる（同 7.2節）。
- 確かめている試験（#274）：`Import_PreservesCreatorsAndFinalizersAndTheirStaffExistInTheTarget`・`Import_PreservesEveryTimestampToTheMicrosecondInsteadOfUsingTheImportTime`・`Import_RejectsATamperedExportWritesNothingAndLeavesTheTenantInactive`（8節の5 の (i) 担当医を医師でない職員に、(k) 確定者を確定の時点で受付の職種だけの職員に、(l) 確定者を書き出しにない職員に、(m) 確定者を取り込み先の別の医療機関の医師に、(n) 確定前の下書きの作成者を受付の職種だけの職員にした書き出し）・`Import_RejectsEachTamperForTheIntendedRule`（(i)(k)(n) が `role.not_held_at_time`、(l)(m) が `reference.missing` で、確定者・作成者の確かめそのもので拒まれること。知らない項目・欠けなど別の理由で拒まれて通ってしまう取り違いを見分ける。臨床安全のレビューの推奨）。時点の職種の確かめ：医師を、確定より後の日時に「看護から医師へ」変えた細工（p）は、いまの職種（医師）で確かめると通る。(p) は受付の担当医の確かめ（Access の時点の判断）で先に拒まれるので、Records が渡す日時までは確かめない。実装の PR で、Access の時点の判断をいまの職種に置き換えると (p) が落ちることを確かめた（受入試験の (i)(k)(n) は、いまの職種でも拒まれる職員を使うので、時点の確かめを外しても落ちない）。記録の作成（`createdAt`）と確定前の下書きの保存（`lastDraftedAt`）は受付の遷移を作らないので、その時点の職種は Records の確かめにしかない。これは `Import_RejectsEachTamperForTheIntendedRule` の (q)(r) が確かめる。下書きだけの記録を書いた医師に職種の履歴「医師→看護→医師」を足し（履歴はいまの職種とつながる）、(q) は記録の作成の後・下書きの保存の前に看護になって保存の後に戻る形で、下書きの `author` が `role.not_held_at_time` で拒まれること、(r) は記録の作成の直前に看護になって保存の前に戻る形で、記録の `author` が `role.not_held_at_time` で拒まれることを見る。診察の開始の時点では医師なので、受付の確かめでは拒まれない。Records が渡す `createdAt`・`lastDraftedAt` を `DateTimeOffset.MaxValue`（いまの職種で確かめるのと同じ）に変えると (q)(r) が落ちることを確かめた（PR #334 の臨床安全のレビューの必須1）。職種の変更の履歴がいまの職種とつながらない細工（o）は `access.role_history_inconsistent` で拒む。
- 確かめている試験（#612、保険）：`Insurance_Import_RejectsEachTamperAndWritesNothing`（件の作成者・版の記録者・確かめの記録者・確かめ終わりの職員を、その時点で `insurance.record` を持たない看護師にした細工が `role.not_held_at_time`、実在しない職員が `reference.missing`）、`Insurance_Import_RejectsEachTamperWithTheIntendedRuleAndLine`（組合せ番号の対応の記録者を看護師にした細工が `role.not_held_at_time`、外した職員を実在しない職員にした細工が `reference.missing`。どちらも `billing.operate` で確かめる）。
- 確かめている試験（#609、患者の背景）：背景細工 `PB5_A_recorder_without_the_right_role_at_that_time_is_refused`（件・版・台帳の記録者を、その時点で区分の記録の権限を持たない職員にした細工が `role.not_held_at_time`）、背景出入 `PB6_Pointing_at_a_patient_an_entry_or_a_staff_of_another_clinic_already_at_the_target_is_refused_as_missing`（別の医療機関の職員は `reference.missing`）。
- まだ確かめていないこと：
  - 確定者を、その時点で確定できる職種を持つ別の実在の医師に書き換えた細工は、実在・職種の確かめを通るので見つからない（HZ-301 と同じ署名の限界。`tenant-export.md` 12節の4）。
  - 職種の変更の日時はアプリの時計、記録・受付の日時は DB の時計で書かれる。2つの時計のずれより短い間の職種の変更と確定は、時点の判断を誤りうる（実際の運用では秒より短いずれで、職種の変更と確定が同じ秒に起きることはまれ。`tenant-export.md` 3.3節の (B) の一覧）。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：対策（`documents.md` 11節の X6）：確定・訂正・取消・破棄・知らせの確かめの職員がその時点で医師であること、印刷・交付の職員が文書を印刷できる職種であることを照らす。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Export `DOC27_HZ308_a_tampered_export_is_refused_by_the_rule_that_guards_it_and_nothing_is_written`（X6。確定・取消・破棄・知らせの確かめを看護師にした細工）。印刷・交付（#550 の C）は OutputRule `DOC27_HZ308_each_tampering_of_a_print_a_handover_a_method_or_a_setting_is_refused_by_its_own_rule`（刷った職員が管理栄養士、渡した職員が管理者だけ）・`DOC27_K3_the_print_and_the_handover_of_staff_who_later_became_only_administrators_are_imported`（後で職種が変わった職員の行は拒まない）。残る危険：版に写した医師の氏名（`physician_name`）は後から変わりうるので照らさず、細工された名前は見つけられない（11節の末尾）。
- 確かめている試験（記録の版の印刷。#550 の D。刷った職員が、刷った時点で医師であること）：Issue550RecordPrintExport `DOC38_HZ301_a_tampered_print_link_or_acknowledgement_is_refused_and_nothing_is_written`（管理栄養士・管理者・その時点では看護師だった職員に替えた行を拒む）・Issue550RecordPrintRule `DOC38_HZ301_each_tampering_of_a_print_is_refused_by_its_own_rule`（管理者と、版を画面で読める看護師・管理栄養士に替えた行を拒む。PR #1544）。

### HZ-304 取り込みで、確定した記録が書き換わる、または確定していない記録が確定した記録として入る

- 起こりうること：取り込みの口が、確定した版の表に通常の確定の流れを通らずに行を書く。そのため、書き出しの不具合や細工で中身（SOAP の欄）や `finalizedAt` が変わった版、別の版を置き換える `supersedesVersionId` を持つ版、確定していない下書きの中身を持つ版が、確定した記録として入りうる。取り込み先で、実行用の DB の利用者（`zero_app`）に確定した版の表の UPDATE・DELETE の権限が付いたまま動く。
- 害：診療の判断の根拠が知られずに変わる（HZ-103 の取り込み版）。取り込み先では、元の DB の監査の連鎖が記録庫として別に置かれ、稼働中の連鎖は取り込みの記録から始まるので、取り込みの前の書き換えに気づきにくい。
- 対策：確定した版は書き出しのまま入れ、作り直さない（`tenant-export.md` 4.2節）。下書きと確定した版の参照（`finalizedVersionId`）と版の連なり（`supersedesVersionId`）は、同じモジュールの中の参照として DB の外部キーに任せる（同 3.3節）。取り込み先でも `zero_app` に INSERT・SELECT だけを与え、起動時の確かめで余分な権限を見つけたら止める（ADR-0024、HZ-103 の対策）。書き出した監査の記録庫を、連鎖の検証の部品で確かめてから取り込む（同 6.2節の2）。元と取り込み先で確定した版の行と中身、版の履歴を比べる（同 7.2節）。
- 確かめている試験（#274）：`Import_PreservesTheFinalizedStateAndTheAppCannotUpdateOrDeleteFinalizedVersionsInTheTarget`・`Import_PreservesTheVersionHistoryOfPatientsRecordsEncountersRolesAndIdentityLinks`・`Import_KeepsTheAuditArchiveAsAVerifiableChainAndStartsANewChainWithTheImportAsEntryNumber1`・`Import_ThenExportAgainGivesTheSameBytesExceptTheExportIdentityAndTheAuditArchive`・`Import_RejectsAMalformedExportBeforeWritingAnything`（(g) 記録庫の連鎖の破れ、(h) 末尾の不一致）。取り込みでは、確定した版が、結び付いた下書きの中身（4欄・診療の日時・最後の保存の日時）・版の番号・`revision` を写したものであることも確かめる（`records.version_differs_from_draft`。`tenant-export.md` 3.3節の (B) の一覧）。
- 対策（#470、病名の取消。`diseases.md` 15.9）：取消を書き出さないと、取り込み先で取消した病名が今の病名として戻り、会計連携（`ListAsync`・「送り直すものなし」）・重複の知らせ・看護師と管理栄養士の読みに出る（取消した病名が、確定した今の病名として入る）。そのため取消を書き出しの範囲に入れ（形の版16）、古い版を名乗りながら取消のファイルを持つ書き出しは知らない項目の種類として拒む。取り込みでは、取消した版がその病名の最新の版であること（取消の後に版がない。`orders.disease_cancellation_not_latest`）、同じ病名の取消が2行ないこと（`value.duplicate`）、取消した職員が取消の時点で `order.confirm` を持つこと（医師。`role.not_held_at_time`）、取消の時刻が取消した版の確定の時刻より後であること（`orders.time_out_of_order`）を確かめる。所有者のトリガー（最新でない版の取消・取消の後の版の INSERT を拒む）は取り込みでも働く。受付の取消の確かめ `orders.disease_on_cancelled_encounter` は、取消した病名には当てない（取消した病名の版しかない受付は取り消せるため。取消していない病名には今のまま当てる）。取消より前の形の版の書き出しは取消なしとして入る（取消のなかった時代の書き出し）。
- 確かめている試験（#470。`tests/Zero.Api.Tests/TenantExport/Issue470DiseaseCancelExportTests.cs`）：`DZ43_REQ406_16_a_tenant_with_cancelled_diseases_round_trips_and_the_cancelled_diseases_stay_cancelled_in_every_read`（医師の一覧の `current`・`cancelled`、看護師の読み、版の履歴、各受付の `ListAsync`、取消の行と範囲の全部の表が元と同じ）・`DZ43_REQ406_16_a_tampered_cancellation_is_refused_by_the_intended_rule_and_nothing_is_written`（c3 取消した職員が書き出しにない → `reference.missing`、c10 取消の後に版がある → `orders.disease_cancellation_not_latest`、c11 同じ病名の取消が2行 → `value.duplicate`、c12 取消した職員が医事職員 → `role.not_held_at_time`、c13 版の確定より前の取消 → `orders.time_out_of_order`）・`DZ43_REQ406_16_a_tenant_whose_cancelled_encounter_has_only_a_cancelled_disease_can_be_imported`・`DZ43_REQ406_16_the_cancelled_encounter_exception_applies_only_to_cancelled_diseases`・`DZ43_REQ406_16_an_export_of_the_version_before_cancellations_is_imported_without_cancellations_and_without_a_notice`・`DZ43_REQ406_16_an_export_claiming_the_version_before_cancellations_but_carrying_the_cancellation_file_is_refused`。実装の PR #781 で、`orders.disease_on_cancelled_encounter` の例外（取消した病名には当てない）だけを外すと、`DZ43_…_can_be_imported` と、取消した病名の版しかない取消の受付を持つ場面を使う往復・細工の13通りが、その規則で拒まれて落ちることを確かめた（例外が取消していない病名に広がっていないことは `DZ43_…_the_cancelled_encounter_exception_applies_only_to_cancelled_diseases` が確かめる。PR #781 の本文の「確かめたこと」）。
- 確かめている試験（#609、患者の背景の取り消し）：背景細工実装 `A_retraction_or_a_discontinuation_missing_only_from_the_versions_is_refused`（取り消しの版だけ・服用終了の版だけを抜いた書き出しを `patients.background_ledger_mismatch` で拒む。服用終了の後の取り消しを抜いたものは有効な件の数が変わらず、入ると、誤りとして取り消した薬が「服用終了」の薬として戻って見える）。
- まだ確かめていないこと：
  - 版と下書きの両方の中身をそろえて正規の値の範囲で書き換えた細工は見つからない（下の行）。
  - 書き出しの中の確定した版の中身を正規の値の範囲で書き換えた細工は、記録庫の連鎖とは別の行なので、取り込みの確かめでは見つからない。記録の版のハッシュ値の連鎖（T-25、REQ-320 の4）ができたら、取り込みでその連鎖を検証するかを T-25 の設計で決める（`tenant-export.md` 12節の1）。それまでの守りは書き出したファイルの署名（同 12節の4、M4・本番前）。
  - 取り込み先で過去の監査ログを検索できない（記録庫のまま。同 12節の1、M4）ので、取り込みの後に「いつ誰が確定したか」を監査から確かめる手段は、確定した版の `finalizedBy`・`finalizedAt` だけになる。
- 文書（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：対策（`documents.md` 11節の X5・X8 と入れる順）：確定した版の中身が、確定した下書きの中身と同じで、要約値が作り直した値と同じことを照らす。版の番号の欠けと、知らない形の版を拒む。交付の記録・取消も書き出し、取り込み先で取消した文書や未交付に見えることを防ぐ。確定した版を守るトリガーは、取り込みのために外さない。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Export `DOC27_HZ308_corrections_discarded_attempts_mutual_copies_cancelled_documents_and_changed_sources_round_trip_unchanged`・`DOC27_HZ308_a_tampered_export_is_refused_by_the_rule_that_guards_it_and_nothing_is_written`／PortabilityRule `DOC27_HZ308_a_tampered_row_is_refused_by_the_rule_that_guards_it_even_when_the_digest_was_rebuilt`。印刷・交付（#550 の C）は PrintExport `DOC27_HZ308_K1_K3_prints_handovers_methods_and_the_setting_made_by_ordinary_operations_round_trip_unchanged`（往復し、取り込み先でも印刷・交付の行を書き換えられない）・`DOC27_HZ308_K1_K3_K7_a_tampered_print_handover_or_method_is_refused_and_nothing_is_written`。残る危険：版・下書き・要約値をそろえて書き換えた細工は見つからない（記録と同じ。書き出しの署名は M4）。
- 確かめている試験（記録の版の印刷。#550 の D。書き出しにない版・記録と合わない版を刷ったことにする行を拒む）：Issue550RecordPrintRule `DOC38_HZ301_each_tampering_of_a_print_is_refused_by_its_own_rule`。

### HZ-305 書き出した後に元の環境で続いた記録が、取り込み先にない

- 起こりうること：運用者が引っ越しのために書き出した後も、元の環境で職員が受付・記録を続ける（医療機関を無効にしていない）。書き出しの後の記録は取り込み先に入らず、取り込み先で使い始めると、その間の記録が欠けたまま診療が続く。
- 害：取り込み先で、直近の受診の記録・確定した所見・訂正が見えず、それを前提に判断する。
- 対策：書き出しは、実行した時点の一貫した読み取り（REPEATABLE READ）で、目録に書き出しの日時を書き、監査に `tenant_export` を残す（`tenant-export.md` 6.1節）。引っ越しの手順では、書き出しの前に元の医療機関を `--deactivate-tenant` で無効にする（ログインと業務の操作が止まる）ことを手順書（M4）に書く。
- 確かめている試験：`Export_RecordsTheExportInTheAuditChainWithAnActorKindOfSystemButNotInsideTheArchive`（書き出しの記録が元の監査に残る）。無効の医療機関は書き出せない（`Export_RefusesAnUnknownOrDeactivatedTenantCodeAndWritesNothing`）ので、v1 では「書き出す間だけ有効にする」運用になる。
- まだ確かめていないこと：無効にしてから書き出す手順がない（書き出しは有効な医療機関だけ）。引っ越しの手順（止める・書き出す・取り込む・元を止めたままにする）と、書き出しの後の元の記録を見つける方法（元の監査の `tenant_export` より後の記録を数える）は、M4 の手順書と全量書き出しで決める。

### HZ-306 会計連携の台帳が範囲の外で、取り込み先で二重に送る・送り漏れる（M3 で足す）

- 起こりうること：v1 の書き出しは会計連携の台帳（`billing_link.*`）を含まない（`tenant-export.md` 4.2節）。取り込み先では、会計連携へ送った受付の状態（会計待ち）と遷移の `sourceId` は残るが、送信の台帳がないので、M3 で再送や照合を作ると、取り込み先で同じ受付をもう一度送る、または送ったはずのものを未送信と見なす。
- 害：レセコンに同じ会計が二重に入る、または送り漏れて請求が欠ける（患者への請求の誤り）。
- 対策：v1 では範囲の外の参照として目録の `externalReferences` に挙げる（`Export_WritesTheManifestAndOneFilePerItemTypeInFormatVersion1`・`Export_ReferencesAreClosedWithinTheExport` が確かめる）。M3 の区切りで、会計連携の台帳を範囲に最初に足す（`tenant-export.md` 9節、ROADMAP の M3）。ADR-0035（#423）の後は、台帳に加えて受付の結び付け（`billing_link.visit_link`）・医師と診療科の対応表・レセコンの受付の持ち主の設定も範囲に入れる（`billing-link-m3.md` 9節の BL-7）。結び付けがないと、取り込み先で同じ受付をもう一度送る・別のレセコンの受付に結び付け直す。
- 作った対策（#433、BL-7）：形の版4で、会計連携の台帳（送信・試行・結果・受付の結び付け・医師と診療科の対応表・持ち主の設定・照合・閲覧の記録など15の項目の種類）を書き出しの範囲に入れ、1つのトランザクションで取り込む（`tenant-export.md` 14節）。取り込みは、送信の患者・受付の食い違い、結び付けの出どころ・診療科・欠け（受理の結果があるのに結び付けがない）、遷移 `billing_submitted` の `sourceId` と逆向きの欠け、対応表の付け替えの鎖、試行の番号、設定の変更、照合の件数、時点の職種を確かめ、1つでも反すれば何も入れない。M2.5 の形の送信の行は、書き出しで何も書き出さずに拒む（取り込みでも拒む）。医師・診療科の付け替えが同じ職員・同じ診療科の前の行を指すことを DB の外部キーで縛った（移行 `MappingReplacesSameOwner`）。処方（Orders）を含まない版6以下の書き出しから取り込んだ場合、取り込み先では送った後に変わった印が「変わった」に出るので、ZERO に送り直す処方がない受付では中途データの削除を送らない（409 `no-prescriptions-to-resend`。`tenant-export.md` 14.2 の (b)）。形の版7（#447）からは処方も範囲に入り、取り込み先の処方は元と同じなので、処方の印は出ない（`tenant-export.md` 15節）。形の版9（#554）からは病名も範囲に入り、送った病名の明細・「直した」の記録が指す病名の版を、取り込む医療機関の中の版で、病名・患者・受付・送った値まで照らす（`tenant-export.md` 16.5 の (C)。見えない版は `reference.missing`、見えるが違えば `billing_link.disease_item_mismatch`、同じ送信の同じ版の2行目は `value.duplicate`）。取り込み先の病名は元と同じなので、病名の明細を持つ受付でも印は元と同じになる。
- 確かめている試験（`tests/Zero.Api.Tests/BillingLink/Issue433BillingLinkExportTests.cs`）：
  - 往復：`BillingLink_RoundTrip_AllItemTypesAndCodesSurviveExportAndImport`（全部の表と状態・原因の符号の行を作り、書き出し→取り込みで行が元と同じ。書き出し直すとファイルがバイトで一致）。
  - 二重に送らない・未送信と見なさない：`BillingLink_Import_AcceptedVisitCannotBeSentAgainInTargetAndUnsettledOnesAreNotUnsent`（取り込み先で受理・不明・送信中の受付を送ると 409 `already-submitted` で相手は呼ばれない。送信中は期限の後に「不明」になり照会を受ける。状態の本文が、送った後に変わった印も含めて元と同じ（試験の受付は病名の明細を持たない）。受理した受付に処方の印が出ない（#447 から））・`BillingLink_Import_OldFormatWithoutPrescriptionsCannotDeleteAcceptedMedicalData`（版6の書き出しを取り込むと、処方の見えない受理済みの受付に処方の印が出て、中途データの削除が 409 `no-prescriptions-to-resend` で相手は呼ばれない。#447 で上の試験から移した）・`BillingLink_Import_LinkedEncounterCannotBeLinkedAgainAndTheSameKeysCannotBeSentAgainInTarget`（取り込んだ行に結び付けと送信の一意の索引が効く）・`BillingLink_Import_ReceiptSystemOwnerIsKept`（持ち主 `receipt_system` が既定に戻らない）。
  - M2.5 の形：`BillingLink_Export_RefusesATenantWithALegacySubmissionAndWritesNothing`・`BillingLink_Import_RejectsALegacySubmissionRowAndImportsNothing`。
  - 細工：`BillingLink_Import_RefusesTamperedLedgersAndWritesNothing`（19の場合。患者・診療日・診療科の食い違い、結び付けの出どころと欠け、鎖、遷移の `sourceId` と欠け、設定、seq、時点の職種、試行の番号、照合の件数、患者の対応の重なり）。
  - 古い版・分離：`BillingLink_Import_OldFormatWithBillingSubmittedReportsTheEncounters`・`BillingLink_Export_ContainsNoLedgerRowOfOtherTenantAndImportDoesNotTouchOtherTenants`。
  - 壊して確かめた（#433 の PR）：`visit_link_missing`・`status_transition_missing` の確かめ、書き出しの拒み、削除の止め方を外すと、それぞれ上の試験が落ちる。
  - 病名（#554。`tests/Zero.Api.Tests/BillingLink/Issue554BillingLinkDiseaseExportTests.cs`）：`BillingLink_RoundTrip_SentDiseaseItemsAndResolutionsSurviveAndAreNotExternalReferences`（送った病名の明細・「直した」の記録が往復し、範囲の外の参照に挙げない）、`BillingLink_RoundTrip_AcceptedVisitWithDiseaseItemsShowsTheSameLedgerInTheTarget`（病名の明細を持つ受理済みの受付の台帳の本文が、送った後に変わった印を含めて元と同じ。版7の取り込みでは本文が変わることも見て、比べ方が印の違いを拾えることを確かめる。#575 の臨床安全のレビューの推奨2）、`BillingLink_Import_RefusesDiseaseReferencesThatDoNotMatchTheVersion`（(q1)〜(q6)・(p4)(p5)）、`BillingLink_Import_Version7WithDiseaseItemsReportsDiseasesNotInExportWithOnlyACount`。壊して確かめた（#554 の PR）：明細と「直した」の記録の受付の照らしを外すと、(q2)(q6) が落ちる。
- 処方の取消（#540。`prescriptions.md` 15.8 の3〜5）：処方をすべて取消した受付の削除を許すのは、削除する世代の送った病名の明細が0件で、送った処方の明細の版がすべて Orders の「取消した処方の版」と分かるときだけ。見えない処方の明細を含む世代と、病名の明細を含む世代は、今のまま 409 `no-prescriptions-to-resend` で止まる。取消は書き出しの形の版12で範囲に入る（`orders/prescription_cancellation.ndjson`）。試験：`B3_*`・`B4_*`（HZ-138）。
- 病名の取消（#470。`diseases.md` 15.7 の3・15.9）：送った病名の明細の版がすべて取消した病名の版と分かれば、病名の明細を含む世代も削除を許す（HZ-138 の #470 の対策）。病名の見えない取り込み先（形の版8以下）では、病名の明細の版が取消した版に入らないので、今のまま 409 `no-prescriptions-to-resend`・`resendRequired = true`・「レセコンで直した」が 409 `resend-required`。取消は書き出しの形の版16で範囲に入り（`orders/disease_cancellation.ndjson`）、その取り込み先では取消も元と同じに入るので、「送り直すものなし」の判定は元の環境と同じ結果になる。試験：`Issue433BillingLinkExportTests.DZ42d_REQ406_14_Import_OldFormatWithoutDiseasesKeepsADiseaseOnlyGenerationUndeletableAndStillNeedingAResend`（版8の書き出しの取り込み先で、病名だけを送った世代の削除が 409・`resendRequired = true`・「レセコンで直した」が 409 のまま）、`Issue470DiseaseCancelExportTests.DZ43_REQ406_16_a_tenant_with_cancelled_diseases_round_trips_and_the_cancelled_diseases_stay_cancelled_in_every_read`（取消を含む取り込み先で、取消の行と各受付の `ListAsync` が元と同じ）。実装の PR #781 で、`NothingToResend` の病名の条件を「今の病名が0なら許す」に変えると DZ42d が落ちることを確かめた。取消を含む取り込み先で、中途データの状態の本文（`resendRequired`・`cancelledDiseaseCount`）を元と比べる試験はない（DZ43 は台帳の元になる `ListAsync` と取消の行を比べる）。取消の取り込みの確かめは HZ-301・HZ-304 に書いた。病名の側の誤判定の危険は HZ-156 の (b)。
- 対策と確かめている試験（#1061、確定と同時の送信。`billing-automation.md` 15.3）：取り込みが足す `imported`（自動では送らない）の対象を、背景の処理が見つける範囲に合わせて、「診察終了」だけから、中途データを送っていない「会計待ち」「会計済み」（設定を変えた後に確定したもの）に広げた。広げないと、取り込み先の最初の一回りがこれらの受付を拾い、移行元と両方から中途データを送りうる。中途データを送ってある受付には足さない（送ってあるのに「手で送る」を出さない）。試験：`Issue1061ExportTests.BL8_21_2_after_import_encounters_staff_had_moved_to_awaiting_billing_or_settled_without_a_job_are_not_sent_automatically_and_are_shown_as_not_sent`（持ち主 `zero`）、`Issue434ExportTests.BL8_21_2_import_does_not_mark_as_imported_an_encounter_whose_medical_data_staff_had_sent_or_that_was_finalized_before_the_switch`・`BL8_21_2_after_import_no_open_job_finalized_encounter_or_busy_submission_is_sent_automatically`（「診察終了」・終わりのない仕事・「他端末使用中」）。
- まだ確かめていないこと：
  - 書き出しの後に元の環境で送った分は、取り込み先にない（HZ-305 と同じ形）。持ち主が `zero` なら送る前の確かめ（billing-link-m3.md 6.1）が止めるが、それは模擬の相手でしか確かめていない。手順書（M4）で、書き出しの前に送信を止める。
  - 病名を含まない古い書き出し（形の版8以下。病名は #554 の版9で範囲に入った）から取り込んだ先では、病名の明細を持つ受付の送った後に変わった印が、実際と違って「変わった」に出る。この印と 409 の文が、正しい中途データを手で消す案内になりうる（#487 の臨床安全の推奨2）。取り込みは知らせ `orders.disease_not_in_export`・`billing_link.disease_not_in_export` を出す。中途データの削除の守りは #582（本番前。`tenant-export.md` 16.10 の1）。処方の印は版7（#447）から出ない。

### HZ-307 受付の取消で決定どおりに残した予約の食い違いのために、医療機関の書き出しを取り込めない（復元・移行ができない）

- 起こりうること：不具合や移行のずれで、予約が想定外の状態になる。医事職員がその予約の受付を取り消すと、HZ-206 の決定どおり取消は通り、予約は「来院」または「受診済み」のまま、最後の出来事の受付は取り消し済みで残る（`appointments.md` 6.2 の 1(c) に反する状態）。後日、運用者が引っ越しや復元の演習で医療機関を書き出し、空の DB に取り込む。取り込みが 1(c) に反する予約を拒むと、この1件のために取り込み全体が取り消され、医療機関は無効のまま残る（PR #370 の臨床安全のレビューの必須1）。
- 害：移った先・復元した先で、その医療機関の全患者の診療録を読めず、書けない（電子保存の見読性と保存性が、復元の場面で失われる）。原因は正本でない予約の1件で、障害のときに最後に頼る道が止まる。14節の8の決定（正本でない予約の食い違いのために正本の操作を止めない）の趣旨が、取り込みの場面で逆になる。
- 対策：取り込みも14節の8の決定に揃える（`docs/status/decisions.md` の 352周。区分2の設計判断）。6.2 の 1(c) に反する予約は拒まずに入れ、取り込みの出力に予約の ID と規則の符号を出して知らせる（値・患者情報は出さない。拒んだ理由の出し方と同じ形、`tenant-export.md` 3.1節）。細工への守りは、予約の取り込みの検査（`appointments.md` 5.3。受付の `appointmentId` の予約の患者が受付の患者と同じこと、来院・受診済みの出来事の受付がその予約から作った受付であること。どちらも DB の外部キーでも止まる。受付を作るときの同じ守りは HZ-204）で残り、これに反するファイルは今までどおり取り込み全体を拒む。線引き：予約の取り込みで拒まずに入れて知らせるのは 6.2 の 1(c) に反する予約だけで、外部キーの検査（上の2つ）、参照の実在、出来事の番号と遷移、DB の制約に反すれば、今までどおり取り込み全体を取り消す（352周。HZ-301 の「全体を取り消す」の唯一の例外）。拒むまま書き出しの前に検出して直す案は、検出と直す手順が T-3 まで決まらないので採らない。設計メモの 5.3・6.2 の直しは #370 で qa が行う。
- 作った対策（#368）：取り込みは、いまの状態が来院・受診済みで最後の出来事の受付が取り消されている予約を、予約も受付もファイルのとおりに入れ、成功の出力に「知らせ」として予約の ID と規則の符号 `reception.appointment_encounter_cancelled` だけを出す（`ITenantPortableSection.Notices`。値・患者情報・取消の理由は出さない）。受付の `appointmentId` の予約が書き出しにない・患者が違う、来院・受診済みの出来事の受付がその予約から作った受付でない、のどれかは、今までどおり取り込み全体を拒む（`reference.missing`。DB の外部キーでも止まる）。
- 確かめている試験：
  - 1(c) を拒まずに入れて知らせること：結付書出 `REQ101_8_an_inconsistency_left_by_cancelling_an_encounter_as_decided_is_exported_and_imported_as_is_and_reported`（管理用の接続で想定外の状態にする → 受付を取り消す → 書き出す → 取り込む。取り込みが成功し、行が元と同じで、出力に予約の ID と規則の符号が出て、患者情報が出ない）・`REQ101_8_import_accepts_an_arrived_appointment_whose_last_event_points_to_a_cancelled_encounter_and_reports_only_its_id_and_the_rule_code`（#368）。
  - 外部キーの守りが残ること（1(c) を緩める変更でこれらが拒むまま通ることが、この行の安全の根拠になる）：結付書出 `REQ101_8_import_rejects_a_file_whose_encounter_belongs_to_another_patient_than_its_appointment_and_imports_nothing`（受付の患者が予約の患者と違うファイルを拒み、何も入れない）・`REQ101_8_import_rejects_an_arrived_appointment_whose_event_points_to_an_encounter_of_another_appointment_and_imports_nothing`（来院の出来事が別の予約の受付を指すファイルを拒み、何も入れない）・`REQ101_8_import_rejects_a_file_whose_encounter_points_to_an_unknown_appointment_and_imports_nothing`（存在しない予約を指すファイルを拒み、何も入れない）（#368）。
- まだ確かめていないこと：
  - 取り込んだ先でも食い違いは残る。職員は予約一覧の「要確認」の印で気づける（HZ-206 の T-3 の対策。#376）が、取り込みの出力に出た予約を誰がどう直すかは、HZ-206 の直す手順と一緒に本番前に決める（#378）。
  - 1(c) を拒まなくした分、書き出しの細工で 1(c) に反する予約を入れても取り込みでは止まらない。患者の取り違えにつながる組み合わせは外部キーで止まるが、予約の状態そのものの細工は出力の知らせだけになる（対策の限界。改ざんへの守りは HZ-301 の「まだ確かめていないこと」と同じく、署名を M4・本番前に決める）。

### HZ-308 取り込みで、処方・処方の版が別の患者・別の受付・別の職員に結び付く、または別の患者の版を写した処方が入る

- 起こりうること：運用者が復元の演習や引っ越しで、処方を含む書き出し（形の版7、#447）を取り込む。書き出しの不具合や細工で、次のような行が入る。
  - 処方とその子の行（中身・下書き・版）の `patientId` がそろって別の患者 Y に書き換わり、受付は患者 X のまま（DB の複合の外部キーは通る形）。または、処方の受付・患者が、取り込み先にある別の医療機関 C の受付・患者を指す。
  - 写した処方の `copiedFromVersionId` が、別の患者の確定した版を指す。
  - 版の `author`・`finalizedBy` が、処方の作成者でない同じ医療機関の医師、または C の職員に書き換わる。
  - 会計連携の明細・「直した」の記録が、別の患者の処方の版や C の処方の版を指す。
  - （病名。形の版9、#554）病名と子の行（中身・版）の `patientId` がそろって別の患者に書き換わる。版の受付が別の患者・取消の受付・C の受付を指す。版が別の病名・別の患者の病名の版を置き換える（版の連なりの付け替え・枝分かれ）。版が別の病名の中身を指す。会計連携の送った病名の明細・「直した」の記録が、別の患者・別の受付・C の病名の版を指す。
  - （検査。形の版16、#733）検査の指示と子の行（中身・下書き・版・取消）の `patientId` がそろって別の患者に書き換わる。指示の受付・患者が別の患者・取消の受付・C の受付を指す。検査結果の結び付けが、別の患者の指示に（患者もそろえて）付け替わる、照合の材料（指示の識別子・患者番号・生年月日・採取日）と合わない自動の結び付けになる、違い（患者番号・採取日など）を隠して `identityDiffer = false` の手の結び付けになる、取消した指示に生きたまま残る、番号が欠ける。報告・値・取り込みの記録が別の検査会社・別の取り込みを指す。報告の氏名・カナ・項目の名前に、向きを変える文字・幅のない文字が入る（取り込み先の照合できなかった一覧で氏名が違って見え、手の結び付けを誤る）。
  - （栄養指導の依頼。形の版16、#733。#537 の表を検査と同じ版で入れた）依頼とその子の行（下書き・版・取消・受け付け）の `patientId` がそろって別の患者に書き換わる。依頼の受付・患者が別の患者・取消の受付・C の受付を指す。受け付けが別の患者・別の依頼の版を指す、受け付けた人が管理栄養士でない・C の職員になる。医師が確定していない版2（訂正の版の形）や、下書きの開いたままの版が入る。取り消した受付に生きている依頼が残る。
  - （検査結果への対応。形の版26、#949）対応の指示・対応の記録・取り下げ・確かめの行が、別の患者・別の報告・別の結び付け・別の指示に付け替わる（患者もそろえて書き換わる形を含む）。書き手が、その時点で職種を持たない職員（訂正後の値を確かめた医事職員など）や C の職員になる。
- 害：取り込み先で、医師が開いた患者の処方の一覧に別人の薬・量が出る。前回の処方を写すと、別人の薬・量が入る（HZ-113 と同じ害が、取り込んだ過去の処方すべてに及ぶ）。「誰が確定したか」が別の医師になる（HZ-303 と同じ害）。（依頼）管理栄養士の一覧と依頼を開いた画面に、別の患者の依頼・医師が確定していない目的が出て、別の患者に指導する、または指導が行われない（HZ-510・HZ-512 と同じ害が、取り込んだ依頼に及ぶ）。
- 対策：`tenant-export.md` 15.5 の (A)（処方の受付と患者の組を受付の持ち主の口で確かめる、版の患者と基本情報の版の組、職員の実在）、(H)（写した元は書き出しの中の確定した版で、同じ患者の版。アプリの確かめ `orders.copy_source_patient_mismatch` と DB の複合の外部キー `fk_prescription_copied_from` の二重）、(B) の `orders.writer_not_author`（書き手は処方の作成者）、(C)（会計連携の明細の処方の版の患者・受付を、Orders の公開の口 `IPortablePrescriptionCheck` で確かめる）。病名は同 16.5 の (A)（病名・版の受付と患者の組）、(V)（版の連なりと中身。アプリの確かめと DB の複合の外部キー・一意の二重）、(B)（取消の受付、版1、書き手）、(C)（会計連携の病名の明細・「直した」の記録の版を、Orders の公開の口 `IPortableDiseaseCheck` で確かめる）。どれも行単位のセキュリティの内側で引き、別の医療機関の行は見えない。反したら取り込み全体を取り消す（同 10節）。検査は同 20.5 の (A)（指示の受付と患者の組・診療日、版と結び付けの基本情報の版、職員の実在）、時点の職種（指示・中身・版・下書きの破棄・取消は `order.confirm`、セット・検査会社は `settings.update`、取り込み・拒否・手の結び付け・その取消は `lab_result.import`、指示のない結び付けの確認する医師は `order.confirm`）、(O)（書き手は指示の作成者、取消の受付・診察終了の受付、版と下書き、名前と使える検査、時刻の前後、中身のそろい）、(R)（報告と取り込みの検査会社、値と報告の取り込み、値の版の続き方、取り込みの件数）、(L)（結び付けの指示と患者の組、番号の続き方、取消と結び付けの組、最初の結果、自動の結び付けの照らし直し（通常の照合と同じ `LabResultMatching` の番号の照らし・本人と検体の照らしを、結び付けの基本情報の版に対して呼ぶ）、手の結び付けの違いの判定の計算し直し（`LabResultMatching.Differences`。採取日を含む6つの欄）、確認する医師、取消した指示の生きた結び付け）、(V)（報告・値・取り込みの記録の文字に、結果のファイルの入口と同じ関数 `LabResultFieldRules` の欄の決まり、名前と理由に API と同じ関数 `LabTextRules`）。Patients の口 `IPortablePatientCheck.GetMatchIdentitiesAsync` は、（患者、基本情報の版の番号）ごとの照合の情報を、行単位のセキュリティの内側で、いまの医療機関の中だけから引く。 依頼（#733）は `tenant-export.md` 20.11：(V)（目的・指導してほしいこと・注意点・取消の理由に、入口と同じ関数 `NutritionRequestsEndpoints.IsAcceptableText`・`HasPurpose`）、ファイルの中の参照（子の行の患者は依頼の患者、受け付け・取消・下書きの版は同じ依頼の版）、(A)（依頼の受付と患者の組、版の基本情報の版、職員の実在）、時点の職種（作成・破棄・確定・取消は `order.nutrition_request.confirm`、受け付けは `record.nutrition.write`）、(O)（書き手は依頼の作成者、取り消した受付に生きている依頼がない `orders.nutrition_request_on_cancelled_encounter`、診察終了の受付に開いた下書きがない、版ごとにその版を指す下書きがちょうど1つで中身が同じ（版2以降と、下書きが開いたままの版はここで止まる）、取消は今の版、時刻の前後）。DB の複合の外部キー（受け付け・取消の (版, 依頼)・(版, 患者)）が二重に守る。
- 確かめている試験：`Issue447PrescriptionExportTests` の `Orders_Import_RejectsAPrescriptionCopiedFromAnotherPatientsVersion`（15.9 の3）、`Orders_Import_RejectsEachTamperForTheIntendedRule`（(o1)(o7)(o8)(o12)(o14)(o19)(o21)・(p1)(p2)）、`PortablePrescriptionCheck_ReturnsNothingForAnotherTenantsVersion`、`Orders_Export_ContainsNoPrescriptionOrMasterReferenceOfOtherTenantAndImportDoesNotTouchOtherTenants`（6）、`Orders_RoundTrip_RandomOperationOrderNeverBindsAPrescriptionToAnotherPatientOrTenant`（順番を乱数で入れ替える）、`Issue447BillingLinkPrescriptionExportTests.BillingLink_Import_RefusesPrescriptionReferencesOfAnotherPatientOrTenant`（(o11)(p3)）（#447）
- 確かめている試験（病名。#554）：`Issue554DiseaseExportTests` の `Disease_Import_RejectsEachTamperForTheIntendedRule`（患者の組 d1〜d3、基本情報の版 d4・d5、時点の職種 d6・d7、職員 d8、版の連なり d9〜d11・d18・d24、版1 d12、中身 d13・d23、取消の受付 d17、書き手 d21、時刻 d19・d26、別の医療機関の ID p1〜p3）、`Disease_RoundTrip_RandomOperationOrderNeverBindsADiseaseToAnotherPatientOrTenant`（順番を乱数で入れ替える。種 5541・5542）、`Disease_Export_ContainsNoDiseaseOfOtherTenantAndImportDoesNotTouchOtherTenants`（分離と、取り込み先の `ListAsync` が A の受付では元と同じ版・C の受付では空）、`PortableDiseaseCheck_ReturnsNothingForAnotherTenantsVersion`、`Disease_RoundTrip_AllDiseaseItemTypesSurviveExportAndImport`・`Disease_RoundTrip_ImportedDiseasesAreListedTheSameAndTheVersionChainContinuesInTheTarget`（往復）、`Issue554BillingLinkDiseaseExportTests.BillingLink_Import_RefusesDiseaseReferencesThatDoNotMatchTheVersion`（(q1)(q2)(q5)(q6)(p4)(p5)）。壊して確かめた（#554 の PR）：版の連なりのアプリの確かめを外すと d9〜d11・d18 が、受付と患者の組の確かめを外すと d1〜d3 と乱数の試験が、版1の確かめを外すと d12 が落ちる。`IPortableDiseaseCheck` の医療機関の条件を外しても、行単位のセキュリティが別の医療機関の版を見せないので試験は通る（二重の守りの片方。両方を外す変異は試していない）。
- 確かめている試験（検査。#733）：`Issue733LabExportTests` の `Lab_Import_RejectsEachTamperForTheIntendedRule`（20.5 の規則ごとの細工。(A) a1〜a12、時点の職種 r1〜r11、(O) o1〜o10、(R) q1〜q4、(L) l1〜l12、(V) v1〜v17、別の医療機関の ID t1〜t4。どれも目当ての符号・ファイル・行・項目で拒み、何も残らず、出力に ID・値・`PostgresException` を出さない）、`Lab_Import_RefusesAResultRowThatCarriesValueNumeric`、`Lab_Import_AcceptsALinkWhoseDemographicsVersionWasRecordedAfterTheLinkTime`（拒まないこと (iv)。(i)(ii)(iii)(v) は往復の場面）、`Lab_Matching_AReportOnACancelledOrderWithADifferentBirthDateIsStillOrderCancelled`（照合の3つの関数の呼ぶ順）、`Lab_Database_InTheImportedTenantForeignKeysAndTriggersStillRefuseTheTamperedLinkRows`（DB の外部キー・トリガーの二重の守り）、`Lab_Export_ContainsNoLabRowOfOtherTenantAndImportDoesNotTouchOtherTenants`（分離）、`Lab_RoundTrip_RandomOperationOrderNeverBindsALabResultToAnotherPatientOrOrder`（順番を乱数で入れ替える。種 7331・7332）、往復の3つの試験。
- 確かめている試験（栄養指導の依頼。#733）：`Issue733NutritionExportTests` の `Nutrition_Import_RejectsEachTamperForTheIntendedRule`（患者・受付・基本情報の版・職員 na1〜na8、時点の職種 nr1〜nr6、(O) no1〜no12（医師が確定していない版2 no11、下書きが開いたままの版 no12 を含む）、値の形 nv1〜nv3、別の医療機関の ID nt1〜nt3。どれも目当ての符号・ファイルで拒み、何も残らず、出力に ID・値・`PostgresException` を出さない）、`Nutrition_Database_InTheImportedTenantForeignKeysStillRefuseAnAcceptanceOfAnotherPatientOrAnotherRequestsVersion`（DB の二重の守り）、`Nutrition_Export_ContainsNoRequestRowOfOtherTenantAndImportDoesNotTouchOtherTenants`（分離）、`Nutrition_RoundTrip_RandomOperationOrderNeverMovesARequestVersionCancellationOrAcceptanceToAnotherPatient`（種 7371・7372）、往復の3つの試験（5表の全列、受付ごとの一覧・管理栄養士の一覧・依頼を開いた本文、取り込み先で確定・受け付けが続く）。
- 確かめている試験（検査結果への対応。#949。規則は `tenant-export.md` 26節）：`Issue949FollowUpExportTests` の `FollowUps_Import_RefusesInstructionsRecordsAndAcksThatPointToAnotherPatientReportLinkOrInstruction`・`FollowUps_Import_RefusesRowsWrittenByStaffWithoutTheRoleAtThatTimeIncludingACorrectionAckByAClerk`・`FollowUps_Import_RefusesValuesTheApiWouldRefuseInKindsInstructionsRecordsAndReasons`・`FollowUps_Export_ContainsNoRowOfAnotherTenantAndImportNeitherTouchesNorAcceptsIdsOfAnotherTenant`、`Issue949FollowUpExportImplementationTests` の `FollowUps_Import_AnUnlinkNoticeAckByAPhysicianWhoNeitherReviewedNorInstructedIsRefused`（取消の知らせの既読を、確認も指示もしていない医師のものにした行）。同じ患者の別の結び付けに、確認とそろえて付け替えた細工は通る（守れるのは署名だけ）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：PortabilityRule `DOC27_the_rebuilt_digest_of_an_untouched_version_is_the_stored_one_and_the_export_imports_with_every_row_equal`・`DOC27_HZ308_a_tampered_row_is_refused_by_the_rule_that_guards_it_even_when_the_digest_was_rebuilt`／Export `DOC27_HZ308_corrections_discarded_attempts_mutual_copies_cancelled_documents_and_changed_sources_round_trip_unchanged`・`DOC27_HZ308_a_tampered_export_is_refused_by_the_rule_that_guards_it_and_nothing_is_written`。
- 確かめている試験（文書の印刷・交付・渡し方・設定の書き出し。#550 の C、同じフォルダ）：PrintExport `DOC27_HZ308_K1_K3_prints_handovers_methods_and_the_setting_made_by_ordinary_operations_round_trip_unchanged`（往復）・`DOC27_HZ308_K1_K3_K7_a_tampered_print_handover_or_method_is_refused_and_nothing_is_written`（患者・受付・版・渡し方・職員・確かめた基本情報の版を替えた細工を、1つごとに新しい取り込み先に入れ、細工ごとに決まった規則の符号で拒み、行が入らず、出力に ID・氏名が出ない。別の医療機関に実在する ID は、見つからない ID と同じ規則で拒む）・`DOC27_K5_HZ586_a_pair_and_an_old_row_with_only_the_upper_pressure_are_imported_and_a_wrong_pair_is_refused`（誤った血圧の組は `documents.blood_pressure_pair` で拒む）／OutputRule `DOC27_HZ308_each_tampering_of_a_print_a_handover_a_method_or_a_setting_is_refused_by_its_own_rule`・`DOC27_K3_the_print_and_the_handover_of_staff_who_later_became_only_administrators_are_imported`・`DOC27_X8_a_reason_of_a_setting_change_with_a_tab_a_line_break_or_an_invisible_character_does_not_stop_the_import`（設定を変えた理由の入口が受け付ける文字を、取り込みが拒んで書き出しの全体を戻せなくしない）。
- まだ確かめていないこと：
  - 改ざんへの守りは、拒む規則の範囲まで。正規の形のまま別の正しい値に書き換えた細工（同じ患者の別の処方の版を写した元にする、など）は通る。署名は M4・本番前（`tenant-export.md` 12節の4。HZ-301 と同じ）。
  - その一つとして、処方の `encounterId` を、同じ患者の取り消していない別の受付に付け替えた細工は、今のどの規則も通る。医師が見る「どの受診日の処方か」が変わる（#447 の臨床安全のレビューの推奨3）。守れるのは署名だけ。
  - （病名）版2以降の版の `encounterId` を、同じ患者の取り消していない別の受付に付け替えた細工は、今のどの規則も通る（版1は病名を付けた受付と照らす）。版1も、病名の `createdEncounterId` とそろえて付け替えれば通る。医師が見る「どの受診で付けた・変えたか」と、会計連携の送信の対象（その受付で確定した版。付け替え先がまだ送っていない受付なら、その受付の中途データに病名が入る）が変わる。台帳の送った明細がその版を指していれば (C) が拒むが、指していなければ通る。守れるのは署名だけ（`tenant-export.md` 16.5。#575 の臨床安全のレビューの推奨1）。
  - （検査。#733）照合の材料と結び付けをそろえて別の患者に書き換えた細工（報告の指示の識別子・患者番号・生年月日・採取日と、結び付けの患者・指示・基本情報の版を、すべて別の患者 Y のものにそろえる）は、20.5 の (L) の照らし直しを通る。照らし直しは書き出しの中の値どうしの食い違いしか見つけられない。守れるのは署名だけ（`tenant-export.md` 12節の4。本番前。20.5 の「確かめないもの」。PR #734 の臨床安全・セキュリティのレビューの推奨1）。
  - （検査）セット・検査会社の名前と、指示の取消・結び付け・その取消の理由は、API と同じく制御文字だけを拒み、向きを変える文字（Cf）は拒まない（取り込みを入口より厳しくしない。API の側で拒むかは #753）。
  - （栄養指導の依頼）依頼と子の行・受付をそろえて、同じ患者の取り消していない別の受付に付け替えた細工は、今のどの規則も通る（処方の受付の付け替えと同じ。守れるのは署名）。受け付けと取消の時刻の前後は確かめない（どちらも受付の行のロックで並ぶが、記録の時刻はトランザクションの開始の時刻で、正しい操作でも前後が逆に記録されうる）。
  - 会計連携の明細が、同じ患者の別の受付の処方の版を指す細工、`lineNo` はそのままで `drugCode` だけ変えた細工は、`billing_link.drug_item_prescription_mismatch` で拒む実装だが、受付だけ・薬のコードだけを変えた細工の試験はまだない（今の (o11) は患者と受付が両方変わる。#447 の臨床安全のレビューの推奨1。qa が実装の PR で足す）。
- 記録への引用（#535）の取り込みは HZ-315。

### HZ-309 取り込み先のマスタの中身が元と違い、または確定した処方の値を書き換えたまま入り、確定した処方の読み方が変わる

- 起こりうること：処方を含む書き出しを取り込む。取り込み先の ZERO が持つマスタの、同じ出典・版のファイルの中身が元と違う。取り込み先で、元と違う版が「今の版」になる。または、細工で確定した版の行の値（1回量・1日量の基準 `dosePer`、日数 `durationValue`、量）を、正規の値の範囲で書き換える。
- 害：確定した処方の単位の表示名・用法の名前・含量が、医師の確定の後に別の値で読まれる。写した行の「今の版でない」の印と確定の可否が元と変わる。基準や量の書き換えは、1回量と1日量の取り違え（数倍の過量・過少。HZ-114 と同じ害）になる。
- 病名（形の版9、#554）：病名のマスタ（`kind = 'disease'`）も同じ参照で読み込む。中身の病名の名前（`orders.disease_name_mismatch`）、指す版の行が使えること（`orders.disease_entry_unavailable`）、修飾語の数（`orders.disease_modifier_count_mismatch`）、変わり方ごとに変えてよい項目（`orders.disease_change_kind_mismatch`）を確かめる（`tenant-export.md` 16.5 の (B)）。同じ版の別の使える病名にそろえて書き換えた細工は通る（処方と同じ限界。署名だけが守る）。
- 対策：ADR-0039。マスタの行は書き出さず、取り込み先の ZERO が持つマスタの目録から読み込み、書き出しの要約値と照らす（`tenant-export.md` 15.5 の (M)。目録にない・要約値や公開日の違う版は、医療機関を作る前に止める）。行の版を別の版に付け替えない。今の版は書き出しのとおりにする（15.7 の 4b）。確定した版の行は、指す版の中で使える薬・用法であること（15.5 の (B)）、`drugName` が同じ版の薬の名前と同じこと、時点ごとの量の時点が用法の時点の中にあることを確かめる。
- 確かめている試験：`Issue447PrescriptionExportTests` の `Orders_RoundTrip_AllPrescriptionItemTypesSurviveExportAndImport`（1）、`Orders_Export_WritesNoMasterRowsAndNamesEachLineMasterBySourceAndVersion`・`Orders_Import_StopsBeforeWritingWhenTheMasterContentHashDiffers`・`Orders_Import_KeepsTheCurrentMasterReleaseOfTheSource`（2）、`Orders_Import_RejectsEachTamperForTheIntendedRule` の (o3)(o4)(o5)(o9)(o10)(o13)(o15)(o16)(o17)(o18)(o20)（#447）
- 検査（形の版16、#733）：検査マスタ（`kind = 'lab'`）も同じ参照で読み込み、行は書き出さない。指示の行の名前（`orders.lab_test_name_mismatch`）、指す版にその符号の検査があること（`reference.missing`）、確定した版の行の検査が使えること（`orders.finalized_line_unavailable`）を確かめる（`tenant-export.md` 20.5 の (A)(O)）。指示の行の `testCode`・`testName` を、同じ版の別の検査にそろえて書き換えた細工は通る（医師の確定と違う検査として読まれ、採血される。処方の薬の書き換えと同じ限界で、守れるのは署名だけ）。
- 確かめている試験（病名。#554）：`Issue554DiseaseExportTests` の `Disease_Export_ManifestPutsDiseasesInScopeAndWritesNoMasterRows`（マスタの行を書かず、出典と版の文字で参照する）、`Disease_Import_StopsBeforeWritingWhenTheDiseaseMasterReferenceIsWrong`（要約値・公開日の違い、目録にない版、今の版なし、行の版が参照にない）、`Disease_Import_RejectsEachTamperForTheIntendedRule` の d14（名前）・d15（修飾語の数）・d16（マスタにない修飾語）・d20（変わり方）・d22（使えない病名・修飾語）・d25（値の検査）、`Disease_Import_RejectsAnUpdatedVersionThatAlsoChangesTheMasterRelease`。
- 確かめている試験（検査。#733）：`Issue733LabExportTests` の `Lab_Export_WritesNoLabTestRowsAndTheLabMasterReferenceIsLoadedInTheTargetWithLinesPointingToTheSameSourceAndVersion`、`Lab_Import_StopsBeforeWritingWhenTheLabMasterReferenceIsWrong`（目録にない版・要約値の違い・行の版が参照にない）、`Lab_Import_RejectsEachTamperForTheIntendedRule` の a8（マスタにない符号）・o7（名前）。
- まだ確かめていないこと：
  - 確定した版の行の `drugCode`・`drugName`・単位を、同じ版の別の使える薬にそろえて書き換えた細工は、今のどの規則も通る。医師の確定と違う薬として読まれ、`dosePer` の書き換えより重い（#447 の臨床安全のレビューの推奨3）。守れるのは署名（M4・本番前）だけ。
  - 要約値が結び付けるのはマスタのファイルで、読み込んだ DB の行ではない。読み込みのコードが新しい項目を読むように変わると、同じファイル（同じ要約値）からでも、元と取り込み先で行の中身が違いうる（`tenant-export.md` 15.10 の4）。今の架空のマスタでは起きていない。
  - 細工の限界：行の `dosePer`・`durationValue`・量を正規の値の範囲で書き換えると、どの確かめも通る。HZ-114 と同じ害が取り込みの経路で起き、守りは署名（`tenant-export.md` 12節の4。M4・本番前）だけになる。

### HZ-310 取り込み先の ZERO が元と同じ版のマスタを持たないため、処方を含む医療機関を復元・移行できない

- 起こりうること：本物のマスタ（M4 で外から読み込む）を使っていた医療機関、または取り込み先の ZERO の版が新しく、元のマスタの版のファイルを持たない。運用者が書き出しを取り込むと、`orders.master_release_unavailable` で止まる。
- 害：移った先・復元した先で、その医療機関の全患者の診療録・処方を読めず、書けない（HZ-307 と同じ「復元の道がなくなる」形）。
- 対策：止める側に倒す（`tenant-export.md` 15.1・15.8、ADR-0039 の決定2）。行の版を別の版に付け替えて入れると、確定した処方が医師の確定していない中身で読まれる（HZ-309）ので、付け替えない。埋め込みのマスタのファイルは、一度出した版を消さない（15.3）。外から目録を足す道は、本物のマスタの読み込みのコマンド（OQ-09）のチケットで決める（15.10 の3）。
- 確かめている試験：`Issue447PrescriptionExportTests` の `Orders_Import_StopsBeforeWritingWhenTheTargetHasNoMasterOfTheSameSourceAndVersion`（目録にない版で止まる）、`OrderMasterCatalog_EmbeddedReleasesAreNeverChangedOrRemoved`（埋め込みのマスタを変えない・消さない）、`Orders_Import_OldFormatReportsPrescriptionsNotInExport`・`Issue447BillingLinkPrescriptionExportTests.BillingLink_Import_OldFormatWithDrugItemsReportsPrescriptionsNotInExportWithOnlyACount`（古い版の知らせ）（#447）
- 確かめている試験（病名。#554）：`Issue554DiseaseExportTests.Disease_Import_AcceptsCorrectionThatOnlyReselectsTheSameEntryFromTheCurrentRelease`（同じ病名・修飾語を今のマスタの版で選び直した正しい訂正を拒まず、引っ越し・復元が止まらない。#575 の臨床安全のレビューの推奨4。比べ方を符号だけにすると落ちることを壊して確かめた）、`Disease_Import_StopsBeforeWritingWhenTheDiseaseMasterReferenceIsWrong`（目録にない版で止まる）、`Disease_Import_FormatVersion7ExportIsReadAsWithoutDiseasesAndAVersion7ExportWithDiseaseFilesIsRefused`・`Issue345FormatVersionTests.A_version_8_export_without_disease_files_is_imported_with_no_diseases_and_reports_diseases_not_in_export`・`Issue554BillingLinkDiseaseExportTests.BillingLink_Import_Version7WithDiseaseItemsReportsDiseasesNotInExportWithOnlyACount`（古い版の知らせ）、`OrderMasterCatalog_EmbeddedReleasesAreNeverChangedOrRemoved`（病名のマスタ 2026.12.2 を足した）。
- 確かめている試験（処方箋。#541）：処方箋出入 `PS45_an_export_of_the_previous_format_version_is_imported_as_having_no_slips`・`PS45_an_old_format_version_that_carries_slip_files_is_refused`
- まだ確かめていないこと：
  - 外から目録を足す道（OQ-09、M4 の前）がまだないので、本物のマスタを使った医療機関の移行はできない。
  - 形の版8以下の書き出しは病名を含まない（病名は #554 の版9から）。取り込みは成功し、版7・8では出力に `orders.disease_not_in_export` を出す（`tenant-export.md` 16.6）。この書き出しから取り込んだ先で、処方と病名を送った受付の中途データを削除すると、送り直しが病名なしになりうる（16.10 の1。守りは #582。本番前）。
  - 形の版6以下の書き出しは処方を含まない。取り込みは成功し、出力に「処方は書き出しにない」を出す（15.5 の最後）が、処方の履歴は取り込み先にない（HZ-305 と同じ害）。
  - （検査。#733）形の版15以下の書き出しは検査の指示・検査結果を含まない。取り込みは成功し、出力に知らせ `orders.lab_not_in_export` を出す（`tenant-export.md` 20.6）が、取り込み先には検査の指示・結果がなく、照合できなかった報告と、緊急の印（`HH`・`LL` などの検査会社の印）のついた結果も消える。取り込み先で「本日の検査あり」が出ず、結果の来た検査を確かめられない（HZ-305 と同じ害）。確かめている試験：`Issue733LabExportTests.Lab_Import_AnOldFormatExportIsReadAsWithoutLabAndAnOldFormatExportWithLabFilesIsRefused`。
  - （検査）検査の指示の版の `orders.demographics_after_finalized` は、処方・病名・記録の版と同じ規則のまま（確定とほぼ同時に基本情報を直すと、正しい書き出しを拒みうる）。4つの版で扱いを1つに決めるのは #754（`tenant-export.md` 20.10 の4）。
  - 元の DB の時計が、動いている間に大きく戻った（時刻合わせの大きな補正）と、正しい処方でも時刻の前後が逆の行ができ、取り込みが `orders.time_out_of_order` などの時刻の規則で止まる。今ある時刻の規則（`role.not_held_at_time` など）と同じ扱いで、拒む側にした（`tenant-export.md` 15.5 の (B)）。この場面を直す道（運用者が理由を書いて時刻の規則だけを外す、など）はまだない。

### HZ-311 FHIR で書き出した記録を、受け手が `status`（取消・置き換え）を見ずに使い、取り消した・訂正前の記録、または別の患者の記録で診療する

- 起こりうること：運用者が `--export-fhir`（#307）で書き出した患者ごとの Bundle を、移行先・他のシステムが読むときに、DocumentReference の `status`（`entered-in-error`・`superseded`）を見ずに、すべての版を有効な記録として取り込む。**重い場合**：取消（ADR-0037）のよくある理由は「別の患者に書いた」ことで、患者 P1 の所見を P1' に書いて確定し取り消した記録は、P1' の Bundle に入る（HZ-121 と同じ形が院外で起きる）。
- 害：訂正前の内容・取り消した内容で次の診療の判断をする。重い場合は、別人（P1）の所見を P1' の記録として読む。受け手が `status` を正しく扱っても、P1 の診療情報が P1' の書き出しで院外に出る。
- 対策：取消した記録はすべての版を `entered-in-error`、訂正前の版を `superseded` にして出す（`fhir-interchange.md` 5.3、ADR-0040）。**取消した記録は S/O/A/P の本文を出さない**（取り消した事実・版・理由・誰がいつだけを渡す。同 3.5 の甲2）ので、重い場合の別人の所見は受け手に渡らない。`summary.json` と公開する定義の説明に「`status` が `current` でない版を診療に使わない」「`entered-in-error` の記録は本文を含まない」と書く（同 6節の3）。読み直しは、取消の Provenance のない `entered-in-error`・本文のある `entered-in-error` を拒む（同 8節）。
- 確かめている試験（#307 の実装の PR。`tests/Zero.Api.Tests/FhirApi/Interchange/`）：
  - 主な根拠は、ZERO の側で決まる2つ：(1) **取消した記録の本文を出さない**：`Issue307RecordAcceptanceTests.AC4_T_R4_voided_records_are_entered_in_error_on_all_versions_without_any_body_and_with_voiding_provenance`（すべての版が `entered-in-error`、添付に `data` がなく、別の患者の所見として書いた本文の文字列が書き出し先のどのファイルにも、JSON の文字列の値にも、base64 を戻した文字列にも現れない）、`Issue307RoundTripAcceptanceTests.AC_roundtrip_T_C1_items_not_exported_appear_nowhere_in_the_export`、`AC_roundtrip_T_S1_round_trip_holds_after_every_operation_in_random_order_seed`（乱数の順の操作のたびに取消した記録の本文が出ない）。(2) **読み直しで拒む**：`AC4_T_R4_reader_rejects_entered_in_error_without_voiding_and_body_on_voided_record`（取消の Provenance のない `entered-in-error`、本文のある `entered-in-error`、取消した記録の `current` を拒む）。訂正前の版の `superseded` と `replaces` は `AC4_T_R2_corrections_are_amended_replacing_the_previous_version_with_reason_in_provenance`。確定していない訂正の下書きを出さないことは `AC4_T_R5_unfinalized_correction_draft_of_a_finalized_record_is_not_exported_and_the_last_finalized_version_stays_current`。取消した記録の添付に本文を付ける・取消を `current` のまま出すと、これらが落ちることを壊して確かめた（同 9.1 の (c)・(h)）。
  - 記録の引用（#535）：O の文に足す引用の文も、取消した記録では出ない（`Issue535QuotationInterchangeTests.HZ311_quotes_follow_the_objective_text_in_order_and_a_voided_record_gives_out_no_quote`）。
  - 補助の対策（受け手が読むかを ZERO の側で確かめられないもの）：`summary.json` と定義の説明の注意の文。`Issue307ExportCommandAcceptanceTests.AC_isolation_T_X1_export_contains_only_the_tenants_patients`（`summary.json` に `entered-in-error`・`current` の注意がある）と `Issue307JpClinsAndValidationAcceptanceTests.AC2_T_D2_definitions_are_written_with_substituted_urls_and_validate_cleanly`（定義の説明にも同じ文がある）。
- まだ確かめていないこと：
  - 受け手が `status` を見るかは ZERO の側では確かめられない（対策の限界）。訂正前の版（`superseded`）の本文は出すので、`status` を見ない受け手は訂正前の内容を読みうる。
  - 受け手が以前に受け取った本文を、後の書き出しの `entered-in-error` で無効にするかは受け手の側の振る舞い。
  - 訂正・取消の理由（職員が書く自由な文）は出すので、そこに別の患者の情報が書かれていれば渡る。Bundle を患者ごとに切り出して他所に渡さない運用（同 10節）で抑える。

### HZ-312 FHIR で書き出した患者の過去の版を、受け手が今の版として取り込み、訂正前の識別情報で照合・登録する

- 起こりうること：`--export-fhir`（#307）の患者ごとの Bundle には、同じ `id` の Patient が版の数だけ並ぶ（`fhir-interchange.md` 5.1）。Patient には `status` がなく、今の版を示すのは `meta.versionId` の最大値だけ。受け手が最初の entry や任意の1件を患者として取り込む。
- 害：識別情報の訂正（氏名・生年月日・性別）の前の値で、移行先が患者を照合し、別の患者に結び付ける、または同じ人を別人として二重に登録する。
- 対策：entry を「患者の版の Patient とその Provenance の組」を版の昇順に並べ（順に更新として取り込むと今の版が残る）、読み直しでその並びを確かめる（同 5.1・8節）。`summary.json` と公開する定義の説明に「`meta.versionId` が最大の版が今の版。それより前の版を照合・登録に使わない」と書く（同 6節の3）。同一人物の疑いの印は今の版にだけ付ける（同 5.1）。
- 確かめている試験（#307 の実装の PR。`tests/Zero.Api.Tests/FhirApi/Interchange/`）：
  - 主な根拠は、ZERO の側で決まる2つ：(1) **entry の並び**：`Issue307PatientAcceptanceTests.AC1_T_P1_bundle_has_one_jp_patient_and_one_provenance_per_version_in_ascending_order`（版の昇順で、最後の Patient が今の版）。印が今の版にだけ付くことは `AC2_T_P3_identity_link_suspicion_is_only_on_the_current_version_and_round_trips_including_removals`。JP-CLINS 向け（患者を1人ずつ渡す用途）は今の版だけを出すことを `Issue307JpClinsAndValidationAcceptanceTests.AC5_T_L1_jp_clins_patient_of_a_corrected_patient_uses_only_the_current_version`。(2) **読み直しで拒む**：`AC1_T_P1_reader_rejects_bundles_whose_patient_versions_are_reordered_or_whose_pairs_are_shifted`（降順・組のずれ・版の欠け）、`AC1_T_P1_reader_rejects_wrong_patient_number_check_digit_and_a_second_patient_id`、`AC2_T_P3_reader_rejects_suspicion_on_past_version_missing_required_part_or_partial_removal`。Patient の並びを降順にすると落ちることを壊して確かめた（同 9.1 の (i)）。
  - 補助の対策（受け手が読むかを ZERO の側で確かめられないもの）：`summary.json` と定義の説明の「`meta.versionId` が最大の版が今の版」の注意の文。`Issue307ExportCommandAcceptanceTests.AC_isolation_T_X1_export_contains_only_the_tenants_patients`・`Issue307JpClinsAndValidationAcceptanceTests.AC2_T_D2_definitions_are_written_with_substituted_urls_and_validate_cleanly`。
- まだ確かめていないこと：最初の entry を取る受け手は、並びでは守れない（昇順では最も古い版を取る）。受け手がどの版を取るかは ZERO の側では確かめられない（対策の限界）。説明の文だけが守り。

### HZ-313 取り込みで、継続管理の作業・連絡・割当が別の患者に結び付く、または閉じた作業が移らずに同じ患者へ2度目の連絡が行く

- 起こりうること：運用者が復元の演習や引っ越しで、診療支援層の保存先（`care`）を含む書き出し（#560。`tenant-export.md` 17節）を取り込む。書き出しの不具合や細工で、次のような行が入る。
  - 作業の患者の鍵が、作業が属する台帳の登録の鍵と違う。誤記の印が、別の患者の作業の連絡の試みを指す。「閉じた後も残っている患者」の印が、別の患者の閉じた作業を指す。
  - 割当・連絡の記録者が、取り込み先にある別の医療機関の職員、またはその時点で作業を扱えない職員を指す。作業の担当が割当の履歴と食い違う。
  - 閉じた作業の後に追記された連絡・割当が入る（取り込みは閉じた作業を開いたまま入れてから閉じるので、DB のトリガーが効かない）。
  - 台帳の鍵（患者番号）と本体の患者番号が別の時点・別の書き出しから来て、同じ番号が別の患者を指す。
  - 閉じた作業や事実の指紋が移らず、取り込み先の最初の抽出で、元で対応済みにした患者に新しい作業ができる。
  - 連携元が本体（種類 `zero`）でない医療機関で、運用者が取り込み先に置いた連携元の構成（`CareSupport:Sources:<医療機関コード>`）が、system（患者番号の種類）は同じなのに元と別の実体（既存の電子カルテの検証用の環境、承継した別の院の環境など、番号の振り方が違うもの）を指す。台帳・作業の鍵（患者番号）は書き換わらないまま、取り込み先の連携元で別の実在する患者に当たって読めてしまう。`care.key_system_differs`・`care.source_not_configured` は出ず、鍵のほかに本人を見分ける値がなければ「台帳の要確認」にも出ない（PR #585 の臨床安全レビュー必須1）。
- 害：取り込み先で、職員が作業を開くと、別の患者の連絡の経過・引継ぎのメモが出る。「つながった・予約あり」で閉じた記録が別の患者のものになり、本来の患者の受診の途切れが見過ごされる（HZ-202 と同じ害）。対応済みの患者に2人目が電話する。連携元の構成が別の実体を指すときは、作業の詳細に連携元から読んだ別の人の氏名・電話番号が、元の患者の連絡の経過・引継ぎのメモと一緒に出て、別の人に受診の勧めの電話をし、元の患者の受診の途切れが見過ごされる。
- 対策：`tenant-export.md` 17節。継続管理の保存先を本体と同じ書き出しの部分にし、同じ時点で読み、1つのトランザクションで入れる（ADR-0044）。作業の鍵と登録の鍵の照らし（アプリの `care.task_patient_key_mismatch` と DB の複合の外部キーの二重）、誤記の印が同じ作業の試みを指すこと（DB の複合の外部キー）、「閉じた後も」の印がこの登録の対応済みの作業を指すこと（アプリの `care.still_matching_task_mismatch`。別の登録・別の患者・別の医療機関の作業を指すことは DB の複合の外部キーも拒む。対応済みであることはアプリだけの守り。抽出も同じ登録の作業だけから印を付けるので、登録し直した患者がいても書き出しは拒まれない。#1019、17.12）、職員の実在と時点の職種（行単位のセキュリティの内側）、`care.assignment_history_inconsistent`・`care.attempt_after_close`・`care.assignment_after_close`（17.5）。台帳の鍵と本体の患者番号は同じ書き出しで運び、どちらも書き換えない。連携元で読めない鍵は最初の抽出で「台帳の要確認」に出る（HZ-213）。反したら取り込み全体を取り消す。連携元の構成が別の実体を指すことは取り込みでは確かめられないので、登録のときに確かめた生年月日を台帳に残し（`care.enrollment.identity_birth_date`）、連携元を読むたびに比べて、合わない登録を「台帳の要確認」（`identity_mismatch`）に出し、作業に氏名・電話番号を出さない（`tenant-export.md` 17.2 の (3)、care-followup.md 6.7。#587 で実装した。照らしの値は DB のトリガーが書き換えを拒み、照らしに合わない作業を「予約あり」で閉じることもサーバーが 409 `patient-identity-unconfirmed` で拒む）。取り込みの出力に、構成が同じ実体を指すことは確かめていない旨（`care.source_identity_not_verified`）を出す（17.6）。
- 確かめている試験：取り込みの規則（#560、`tests/Zero.Api.Tests/TenantExport/Issue560CareExportTests.cs`）：同じ患者の鍵に結び付いたまま `Care_RoundTrip_EveryTaskContactAndAssignmentStaysWithTheSamePatientKey`（17.9 の3）、全部の列の往復 `Care_RoundTrip_RowsAreIdenticalAndReExportIsByteIdentical`（2）、細工を規則の符号で拒む `Care_Import_RejectsEachTamperForTheIntendedRule`（6。c1〜c12・c14〜c18 の21通り）、分離 `Care_Export_ContainsNoRowOfOtherTenantAndImportDoesNotTouchOtherTenants`（7）、乱数の列 `Care_RoundTrip_RandomOperationOrderNeverBindsATaskToAnotherPatientOrTenant`（8。種3つ）、構成がないときの知らせ `Care_Import_ReportsMissingSourceConfigurationAndIdentityNotVerifiedWithoutShowingKeys`（10）、連携元 `zero` で作業の詳細・一覧・台帳の検索の本文が元と同じ `Care_AfterImport_TaskDetailShowsTheSamePatientFromTheZeroSource`（4）、移した後の最初の抽出で閉じた作業を抑える分岐と閉じた後の誤記の印から拾い直す分岐を元の側で通ったことを先に確かめ、取り込み先でも同じになり対応済みの患者に作業を作らない `Care_AfterImport_FirstExtractionDoesNotRecreateClosedTasksWithUnchangedFacts`（5。HZ-203）。実装担当の足しの試験（`Issue560CareExportUseTests.cs`）：通常の API だけで作った履歴（同じ時刻の引継ぎの後に閉じる）が取り込めて同じに見える `Care_AfterImport_HistoryMadeThroughTheApiIsImportedAndLooksTheSame`（4の足し）、鍵の system が違うときの知らせと「台帳の要確認」 `Care_Import_ReportsKeySystemDifferencesAndTheFirstExtractionListsThemForReview`（10）、構成が別の実体を指すとき別の人の氏名・電話番号を出さない `Care_AfterImport_SourcePointingToAnotherEntityShowsNoOtherPersonAndListsForReview`（11）。閉じる・取り消すの日時が前の割当・連絡より後になる（取り込みの「閉じた後の追記」の確かめと合う）ことは `tests/Zero.Api.Tests/CareSupport/Issue560ClosedAtImplementationTests.cs`。本人の照らし（#587、`tests/Zero.Api.Tests/CareSupport/Issue587IdentityBirthDateAcceptanceTests.cs`）：`AC3_extraction_marks_identity_mismatch_creates_no_task_and_lists_for_review_without_other_persons_name`、`AC3_extraction_after_mismatch_keeps_open_task_open_and_marks_it_unreadable`、`AC4_task_detail_read_before_any_extraction_after_mismatch_returns_identity_mismatch_and_no_other_persons_data`、`AC4_task_list_row_after_mismatch_returns_identity_mismatch_and_no_other_persons_name_or_dates`、連携元の生年月日がない・一部しかないときの `AC4_source_patient_without_full_birth_date_is_not_readable_before_extraction_and_open_task_is_not_closed`・`AC3_source_patient_without_full_birth_date_creates_no_task_in_extraction`、`AC5_legacy_enrollment_without_identity_birth_date_is_identity_unconfirmed_even_for_the_same_person`、`AC8_identity_birth_date_never_appears_in_responses_logs_or_audit_when_it_differs_from_source`、`AC9_random_operation_order_never_shows_other_persons_data_or_creates_task_for_unconfirmed_identity`。予約ありで閉じるのを止めることと DB の書き換えの拒否は `Issue587IdentityBirthDateImplementationTests.cs`（`Close_with_appointment_is_rejected_…` の3つ、`Db_refuses_to_rewrite_identity_birth_date_including_backfilling_a_legacy_enrollment`）。登録し直した患者がいる書き出し（#1019、`tests/Zero.Api.Tests/TenantExport/Issue1019ReenrollmentExportTests.cs`）：通常の操作の後の書き出しを取り込める `AC1_AC2_export_can_be_imported_after_the_task_was_closed_the_enrollment_ended_and_the_patient_was_enrolled_again`・`AC2_export_can_be_imported_when_the_open_task_of_the_previous_enrollment_is_closed_after_the_patient_was_enrolled_again`・`AC2_any_order_of_enroll_end_extract_close_and_cancel_keeps_references_in_the_same_enrollment_and_the_export_importable`（種3つ）、直す前のデータも版を上げれば書き出して取り込める `AC3_data_left_by_the_version_before_the_fix_can_be_exported_and_imported_after_the_upgrade`（登録し直した登録が有効・終えた、の2通り）、別の患者・別の医療機関・前の登録・同じ登録の取り消した作業を指す細工を規則の符号で拒み、何も入れない `AC4_import_still_refuses_a_still_matching_reference_that_is_not_a_done_task_of_the_same_enrollment`（4通り）、アプリを通さない書き込みでも DB が別の登録の作業を拒む `AC4_database_refuses_a_still_matching_reference_to_a_task_of_another_enrollment`（前の登録・別の患者の2通り）。
- 確かめている試験（検査漏れの作業。#562、形の版30）：検査漏れ出入 `LM13_open_closed_and_reenrolled_missed_lab_tasks_round_trip_with_every_column`（全部の列の往復）・`LM13_import_refuses_a_tampered_missed_lab_row_as_a_whole_and_does_not_show_its_values`（種類と合わない理由・閉じ方・印、「閉じた後も」の指し先の14通りを規則の符号で拒み、何も入れない）・`LM14_the_export_can_be_imported_after_any_order_of_operations`（種2つ）／検査漏れ別登録 `Db_refuses_a_still_matching_missed_visit_mark_that_points_to_another_tenant_patient_or_enrollment`
- 確かめている試験（登録の確かめと主担当の履歴。#557、形の版32）：台帳登録出入 `EN17_enrollments_lookups_with_counts_and_primary_staff_history_survive_a_round_trip`・`EN17_import_refuses_a_tampered_folder_as_a_whole_without_printing_values`（別の患者・別の職員の確かめを指す、確かめの使い回し、履歴のつながりの崩れなど）・`EN17_a_ledger_reenrolled_after_a_birth_date_correction_survives_a_round_trip`。検索の応答と札に、登録のときの生年月日を出さず、本人の照らしを通らない登録では終えたときのメモを出さない：台帳登録架空元 `EN22_search_reports_the_current_identity_state_before_any_extraction_without_birth_dates_or_names`・`EN22_end_note_is_withheld_unless_the_identity_check_passes`
- 残る危険（#1019）：直す前の版で作り終えた書き出しのファイルのうち、「閉じた後も」の印が前の登録の作業を指す行を含むものは、取り込みが拒み、戻せない。元の DB があれば、版を上げて書き出し直せる。元の DB を失うと戻せないので、本番ではこの版より後の書き出しだけを控えに数える（`tenant-export.md` 17.12）。
- まだ確かめていないこと：
  - 連絡・割当・拾った理由の行の `taskId` を同じ医療機関の別の患者の作業に付け替えた細工、作業の `enrollmentId` と鍵をそろえて別の患者の登録に付け替えた細工、台帳の鍵を同じ医療機関の別の実在する患者番号に書き換えた細工は、今のどの規則も通る（照らす2つ目の値が書き出しの中にない）。守れるのは署名（`tenant-export.md` 12節の4。M4・本番前。HZ-301 と同じ）。
  - 閉じたときの予定の参照（`outcomeAppointmentRef`）と拾った理由の参照は連携元の値で、取り込みでは確かめない（連携元を読まないため）。
  - 取り込み先の連携元の構成が元と同じ実体を指すことは、取り込みでは確かめられない。本人の照らし（生年月日）は、別の実体で同じ番号に**生年月日が同じ別の人**がいるときは止めない。この残りは、移行の手順書（M4）の「取り込みの後、数人の作業の詳細を元の画面と比べる」手順で確かめる。手順書ができるまで、連携元が本体でない医療機関の引っ越しは本番で行わない（`tenant-export.md` 17.10 の4）。

### HZ-314 移行・復元で、保険の記録・確かめ待ち・組合せ番号の対応が欠ける、または別の患者の保険・組合せとして入る

- 起こりうること：運用者が復元の演習や引っ越しで書き出しを取り込む。
  - 保険の記録（#90）と組合せ番号の対応（#611）が書き出しの範囲の外にあると、取り込み先で保険が0件になり、直した・取り消した保険の確かめ待ち（HZ-014）も消える。古い形（版12以下）の書き出しを取り込むと同じことが起きる。
  - 書き出しの不具合や細工で、保険の版・確かめ・確かめ終わり・組合せの中身が、別の患者の件・版を指す。版のない件（今の版が決まらない件）、番号の飛んだ版、取り消した件の後の版、確かめ終わりの欠けが入る。
  - 受付の保険の選択・資格確認（#530）が欠ける、または選択の中身・資格確認が別の患者の保険の版・件や確かめの記録を指す。
- 害：取り込み先の受付で保険を選べず記録し直しになる、または古い・別の人の保険で受付・請求・処方箋が出る（HZ-013 の取り込み版）。直した保険をレセコンに入れたかの確かめが消え、レセコンの保険の直し忘れが見過ごされる（HZ-014 の取り込み版）。組合せ番号の対応が欠けると、会計連携が対応のない保険を `not-linked` として出し直し、別の組合せ番号で対応づけ直す誤りの入口になる。
- 対策（#612、`tenant-export.md` 19節・`insurance.md` 8節）：形の版13で保険の4表と組合せ番号の対応の3表を一緒に範囲に入れ、ID を保ったまま全列を運ぶ（今の版は作り直さず版の表から決まる）。取り込みは、件・版・確かめ・確かめ終わりの患者の組（`reference.patient_mismatch`）、版の種類、版のない件（`patients.insurance_without_versions`）、版の連なりと移り方、確かめ終わりの版の種類、確かめた日、値の形、記録者の時点の権限、組合せの中身の版の患者・件・種類と位置・対応づけの時点、付け替えの鎖、有効な対応の重なりを確かめ、1つでも反すれば何も入れない（19.3）。版12以下の書き出しは保険0件で入れ、知らせ `patients.insurance_not_in_export` を出す（19.4）。
- 確かめている試験：`Insurance_RoundTrip_AllFourTablesAndCombinationLinksSurviveExportAndImportWithEveryColumn`（4表の全列と書き出し直しのバイト一致）、`Insurance_RoundTrip_ImportedInsuranceReadsTheSameAndReviewQueueAndLatestVerificationAreKept`（API の読み・確かめ終わり・最後の確かめが元と同じ）、`Insurance_Export_ManifestPutsInsuranceInScopeAndNoLongerListsItAsExcluded`、`Insurance_Import_AVersion12ExportWithoutInsuranceIsStillImportedWithZeroInsuranceRows`・`Insurance_Import_AVersion12ExportReportsInsuranceNotInExportAndTheCurrentVersionDoesNot`・`Insurance_Import_ANewerExportThatClaimsVersion12ButHasInsuranceFilesIsRefusedAndWritesNothing`、`Insurance_Import_RejectsEachTamperAndWritesNothing`・`Insurance_Import_RejectsEachTamperWithTheIntendedRuleAndLine`、`Insurance_Import_ATamperedLaterFileStopsTheWholeImportEvenWhenTheEarlierInsuranceFilesAreValid`、`Insurance_Import_RunningTheSameImportTwiceDoesNotDuplicateInsuranceRows`、`Insurance_RoundTrip_CombinationMembersAndRemovalsKeepEveryColumnAndStayBoundToTheSameVersions`。受付の保険の選択・資格確認の3表（#530。形の版14。版13以前の書き出しは0件として読む）：`Issue530ExportTests` の `Issue530_書き出しと取り込みの往復で選択と中身と資格確認が元どおりに戻る`・`Issue530_別の患者の保険の版を指す選択の中身を細工した書き出しは拒まれ何も取り込まれない`・`Issue530_資格確認のtarget_kindを件の種類と違えた書き出しは拒まれ何も取り込まれない`・`Issue530_insurance_recordを持たない職員の資格確認にpatient_verification_idを付けた書き出しは拒まれ何も取り込まれない`・`Issue530_実装_資格確認の職員だけを確かめの記録の職員と違えた書き出しは受付の側の規則で拒まれる`。
- まだ確かめていないこと：
  - 件・版・確かめの患者をそろって同じ医療機関の別の実在する患者に書き換えた細工は、参照の組が正しいので取り込みでは見つからない（HZ-301 と同じ署名の限界。`tenant-export.md` 12節の4）。
  - 確かめ・対応づけの時点で件が取り消されていなかったこと、組の中身の版が対応づけた時点の今の版だったことは確かめない（記録した日時の前後で決まり、DB の時計の精度に頼るため。`tenant-export.md` 19.3）。古くなった対応は読むときに `stale` になる。
  - 版12以下の書き出しからの取り込みでは保険が欠けたままで、知らせを見て保険を記録し直すのは運用の手順（M4 の手順書）に頼る。
### HZ-315 取り込みで、引用が別の患者の値・細工した写しに結び付く。または、正しい書き出しが取り込みの照らしで拒まれる（#535）

- 起こりうること：
  - 書き出しの不具合や細工で、引用の行が別の患者の測定値・検査結果を指す、写しの値が出所と違う、確定した版の引用が下書きと違う、書き直しの記録に写す元の引用が入る。
  - 逆に、引用と予診の訂正・検査結果の取り込みが重なって作られた**正しい**書き出しを、取り込みが「引用の時刻に今の値でなかった」と判断して拒み、その医療機関の復元・引っ越しができない。
  - 取り違えを正しく直した記録（検査の報告を別の患者に結び付けて引用・確定 → 結び付けを直す → 記録を取消して正しい患者へ書き直す → 同じ値を引用する）を、取り込みが「写す元の引用を写した細工」と判断して拒む。検査結果の値の ID は、結び付け直しても変わらないため。書き出しは成功するので、復元が要るときまで気づけない（PR #1016 のレビュー）。
  - 文書（#550）の写しに、処方の補足・測定の項目の名前・職員の氏名の入口は受け付け、文書の入口は拒む文字（貼り付けで混ざる幅のない空白など）が入っていて、取り込みがその医療機関の書き出しの全体を拒む。確定した版の写しは直せないので、取り除けない（PR #1187 のコードレビューの必須）。
- 害：前者は HZ-178・HZ-179 と同じ。後者は、復元の手段がなくなり、診療録そのものを失う。
- 対策（`record-quotations.md` 9.2・9.3、`tenant-export.md` 29節）：引用の患者・出所・写し・版の組・書き直しを取り込みで照らし、1つでも反すれば何も書かずに全体を拒む。別々のトランザクションの `now()` どうしの前後は、拒否の条件にしない。書き直しの記録の検査結果の引用は、値の ID だけでなく結び付けまで写す元と同じときだけ拒む（(Q7)）。
- 対策（文書。`documents.md` 11節の X8）：写しの列には文字の検査をかけず、出所との一致（X2）と要約値（X5）で守る。
- 確かめている試験：`tests/Zero.Api.Tests/TenantExport/Issue535*` の `QT13_HZ308_a_tampered_draft_quote_is_refused_by_its_rule_and_nothing_is_written`、`QT13_HZ103_version_quotes_that_differ_from_the_finalized_draft_are_refused`、`QT13_HZ108_qx_g_*`、`QT13_overlap_*`（4本）、`QT13_HZ308_HZ529_*`、`QT13_HZ315_a_quote_pointing_to_the_cancelled_link_of_the_same_report_to_another_patient_is_refused`（同じ検査結果の報告が別の患者から結び付け直されたとき、引用の結び付けだけを、取り消した別の患者のものに替えた細工を拒む。QL2 の結び付けの患者の照らしだけを外すと落ちる）、`QT13_HZ315_a_rewritten_record_quoting_the_same_result_after_the_report_was_relinked_to_its_own_patient_round_trips`（取り違えを直して書き直した記録の引用が、下書きのままでも確定の後でも取り込める。(Q7) を値の ID だけで比べると落ちる）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Export `DOC27_HZ315_the_same_result_in_the_documents_of_both_patients_after_the_report_was_relinked_round_trips`／ReviewFix `DOC27_HZ315_copies_with_invisible_characters_accepted_at_their_own_entrance_round_trip_unchanged`。
- まだ確かめていないこと：引用の出所を、**同じ患者の**古い版の値に変えて写しもそろえた細工は入る（`QT13_the_guarantee_stops_there_*`。読むときに「訂正されました」の印が出る）。

### HZ-316 移行・復元で、アレルギー・既往歴・他院の処方薬が欠ける、別の患者の記録として入る、または「なし（確認済み）」として入る（#609）

- 起こりうること：運用者が復元の演習や引っ越しで書き出しを取り込む。
  - 患者の背景の5表（件・3つの版・区分の台帳。#89）が書き出しになく、取り込み先で記録が黙って消える（版30までの書き出しは、実際にこうなっていた）。
  - 書き出しの不具合や細工で、件・版・台帳のどれかが別の患者を指す。アレルギーの件があるのに、台帳が「なし（確認済み）」になっている。取り消しの版だけが抜けて、誤りとして取り消した記録が戻って見える。
- 害：禁忌の薬を避ける根拠がないまま処方する。記録があったことを知らないまま、確かめたつもりになる（HZ-401 の取り込み版）。別人のアレルギー・服薬を見て判断する（HZ-402 の取り込み版）。
- 対策（`tenant-export.md` 30節）：形の版31で5表を範囲に入れ、ID を保ったまま全部の列を運ぶ（台帳も作り直さず運ぶ。作り直すと「なし（確認済み）」と確認日が消える）。取り込みは、行を入れる前に、患者・件の組、区分、版の連なりと移り方、台帳の件数の移り方、件と台帳の対応、値の形、記録者の時点の職種を確かめ、1つでも反すれば何も入れない（30.4。件と台帳の対応は DB の制約が守らないので、ここが唯一の守り）。版30以下の書き出しは0件で入れ、知らせ `patients.background_not_in_export` をいつも出す。その患者は「未確認」になり、「なし」には見えない（30.6）。
- 確かめている試験：背景出入の `PB1_*`〜`PB10_*` と背景細工の `PB5_*`、背景細工実装。危険ごとの対応は HZ-302（医療機関の分離）・HZ-303（記録者）・HZ-304（取り消しの版の欠け）・HZ-401（状態）・HZ-402（患者の組）・HZ-404（全部の列と版の連なり）・HZ-407（職種）の行に書いた。正しい書き出しを拒まないことは `PB8_Entries_whose_order_and_time_are_reversed_are_not_refused`（番号の順と日時の順が逆の並び）・`PB8_A_nurse_who_left_the_role_after_recording_and_a_dietitian_who_recorded_a_food_allergy_are_not_refused`・`PB10_A_clinic_filled_by_the_synthetic_patient_generator_can_be_moved_with_its_allergies`、途中で止まったときに何も残らないことは `PB5_A_failure_in_a_later_part_leaves_no_background_rows`。
- まだ確かめていないこと（残る危険）：
  - **件の最後の訂正の版だけを抜いた書き出しは止まらず、訂正前の内容が今の内容として入る。** 医師が、直したはずの古い原因を見て処方しうる。訂正は台帳に行を作らないので照らす相手がない（背景細工実装 `The_guarantee_stops_there_an_export_that_lost_only_the_last_correction_comes_in_with_the_content_before_it` で、止まらないことを固定した）。守れるのは書き出しの署名だけ（`tenant-export.md` 12節の4。M4・本番前）。
  - 件・版・台帳をそろえて別の患者に付け替えた、または正しい形の別の文字に変えた細工も、同じく署名でしか守れない（HZ-301 と同じ限界）。
  - **「なし（確認済み）」の後に足した薬のアレルギーを、件・版・台帳の行（`entry_created`）ごとそろえて抜いた書き出しは止まらず、帯が「なし（確認済み）」に戻る。** 医師がアレルギーのある薬を処方しうる。「未確認」と違って聞き直すきっかけがない（PR #1112 の臨床安全 R1。動作確認で取り込めることを確かめた。止まらないことを固定する自動の試験はなく、#337 に回した。守れるのは署名、または監査の記録との照らし）。
  - 版30以下の書き出しだけが残った医療機関では、聞き直して記録するまで、アレルギーなどが戻らない。
  - 古い版から取り込んだことの知らせは、運用者の出力にしか出ず、診察する職員の画面には出ない（「未確認」とだけ見える）。画面に出すかは M4 の移行の手順書で決める。
  - 元の DB で件と台帳が既に食い違っている患者がいる医療機関は、書き出しは成功するが取り込みで全体を拒まれ、復元が要るときまで気づけない。書き出しの時点で知らせるかは #337（本番前）。

## 患者の安全情報：アレルギー・既往・他院の処方薬（HZ-401〜499）

#89（REQ-205・206 の受入条件の書き足し）で書き始め、#89 の実装の PR #405 で「確かめている試験」に試験の名前を書き入れた。処方とアレルギーの自動照合は作らない（#59（OQ-04））ので、ここに挙げる対策は、記録が正しく残り、正しく見えるところまでである。処方の画面での見え方（REQ-402 の8）は M3 の処方の設計メモで、この行に足す。二重登録で片方のIDにだけアレルギーがある危険は HZ-004 に書いた（対策の REQ-205 の7 は #89 で作る）。

### HZ-401 「未確認」・読み込めない・一部の分類だけ確かめた状態が「アレルギーなし」に見える

- 起こりうること：医師・看護師が帯やアレルギーの欄を見て、まだ聞いていない患者、読み込みに失敗した患者、管理栄養士が食物だけ「なし」を記録した患者を、「アレルギーはない」と読む。他院の処方薬の一覧が空なのを「他院の薬はない」と読む。
- 害：アレルギーのある薬を処方・投与する（処方は M3）。他院の薬との重複投与や相互作用を、医師が目で確かめる材料が欠ける。
- 対策：REQ-205 の4（訂正で分類を変えられず、分類を誤ったときは取り消して記録し直す。件のなくなった分類が「あり」のまま残る、または前の「なし（確認済み）」に戻ることがない）、REQ-205 の1（記録のない分類は「未確認」）、2（分類ごとの「なし（確認済み）」と確認日）、5（帯に状態を文字で常に出す。「あり」のときだけにしない）、9（分類が一つでも未確認なら全体を「なし」にしない。確認日は最も古い日）、10（読み込みの失敗を「読み込めなかった」と出す。ADR-0012 の画面の約束）。REQ-206 の5・9（既往歴・他院の処方薬も「未確認」と「なし」を分け、失敗を空にしない。他院の処方薬の「件」は服用中の件で、最後の服用中の件を服用終了にすると「未確認」に戻り、服用終了の件だけのときも服用中の欄を空で出さない）。REQ-205 の13・REQ-206 の11（閲覧の範囲が一部の職種の帯・欄は、範囲の外を「この職種では表示しない」と出し、見られる分類だけで全体を「なし（確認済み）」と見せない）。UI-3-4・UI-3-5。
- 確かめている試験（#89、`tests/Zero.Api.Tests/Patients/Background/`）：`REQ205_9_summary_follows_rule`（API の27通り）と `REQ205_9_summary_rule_unit_follows_the_table`（単体の27通り）、`REQ205_1_…`、`REQ205_13_summary_with_hidden_categories_never_reports_whole_none`、`REQ205_13_dietitian_sees_food_only_and_never_a_whole_none`・`REQ205_13_clerk_sees_drug_and_other_only_and_never_a_whole_none`、`REQ205_10_ledger_and_entries_disagreeing_gives_500_without_content`、REQ-206 の5の3つ（HZ-406 の欄）。画面の帯の文と失敗の表示は `web/src/shell/Workspace.issue89.test.tsx`。
- 確かめている試験（#609、書き出しと取り込み）：背景出入 `PB3_Present_none_confirmed_and_the_three_ways_of_unconfirmed_stay_as_they_were_with_the_same_dates`（「あり」「なし（確認済み）」と3通りの「未確認」が、取り込み先でも同じ状態・同じ確認日）・`PB7_An_export_of_the_previous_format_is_imported_without_background_with_a_notice_and_reads_as_unconfirmed`（患者の背景のない古い版から取り込んだ患者は「未確認」で、「なし」に見えない）・`PB7_The_format_version_and_the_five_files_must_agree`、背景細工 `PB5_A_broken_ledger_of_a_section_is_refused`・`PB5_Entries_hidden_behind_a_ledger_that_says_none_and_other_disagreements_are_refused`（件があるのに「なし（確認済み）」と読める台帳を拒む）。
- 作った対策と、確かめている試験（#820）：アレルギーを記録できなかったのに、できたと思って離れ、未記録のまま残る誤りを防ぐため、結果の知らせを見える所に出し、フォーカスが失われていれば知らせへ移す（`patient-background.md` 13.7）。`web/e2e/patient-frame.e2e.ts` の「#820・UI-6-9・UI-4-7・UI-7-6（実装者が足した試験）：…」の2本。確かめの窓の中で失敗したときは、知らせは窓の後ろに出て、窓を閉じるまで見えない（窓は開いたまま残る）。
- まだ確かめていないこと：
  - 「なし（確認済み）」が古くなっても、確認日を出すだけで確かめ直しを促さない（確かめ直しの間隔は医療機関の設定にする余地があるが、この版では作らない）。
  - 処方の画面（REQ-402 の8）での見え方（#421）：処方を入れている間、帯2に「あり（薬）」「なし（確認済み）」「未確認」がその患者の状態どおりに見える位置で出て、確定の確かめ（画面P3）にも同じ文が出ることを、通し（処方）「REQ-402 の8・HZ-401：処方を入れている間、帯2のアレルギーの表示に…」と「H2・HZ-101・REQ-404 の5・HZ-401：2つのタブで…」（タブごとに自分の患者の状態が出る）で確かめた。処方の薬とアレルギーを照らす印は作らない（REQ-402 の7、オーナー判断 #59）。
  - 開いたままの画面の表示が古くなる危険は HZ-408。
  - 問診の「アレルギーあり」は記録を自動では変えない（REQ-102 の5）ので、職員が記録するまでは「未確認」のまま（「なし」には見えないが、問診を読まずに処方すると見落とす）。
  - 問診（#546）の同じ型：書き写していないアレルギー・服用中の薬を「申告なし」と読む危険は HZ-610、申告の「なし」を記録と取り違える危険は HZ-614、1つの版に同じ種類の答えが2つ入る危険は HZ-624。

### HZ-402 アレルギー・既往・他院の処方薬を、別の患者に記録する

- 起こりうること：看護師が2つのタブで別々の患者を開き、片方の患者のアレルギーをもう片方の画面で入れる。古い画面から、別の患者の件を訂正・取り消す。
- 害：本人にアレルギーが記録されず（HZ-401 へ続く）、別人に誤ったアレルギー・服薬が付く。
- 対策：REQ-205 の8・REQ-206 の8（本文の患者IDをサーバーが要求の先の患者と照らし、食い違えば拒んで何も書かない。訂正・取り消し・服用終了・変わりないことの記録の対象の件が要求の先の患者のものでなければ、存在しない件と同じ形で拒み、何も書かない。件のIDを指定する閲覧も、件が要求の先の患者のものでなければ存在しない件と同じ形で拒み、監査ログには返したデータの患者IDを残す（REQ-205 の8・11）。NFR-027 の3・4）。REQ-204（帯の常時表示、患者の切り替えで前の入力を引き継がない）。誤って記録した件は、理由「別の患者のものだった」で取り消し、正しい患者に記録し直す（付け替えはしない。NFR-027 の2）。
- 確かめている試験（#89、`tests/Zero.Api.Tests/Patients/Background/`）：`HZ402_write_with_body_patient_differing_from_path_is_rejected_and_writes_nothing`（8操作）、`HZ402_write_to_other_patients_entry_is_not_found_and_writes_nothing`（件だけが別の患者）、`HZ402_state_event_id_of_other_patient_is_not_found`、`HZ402_reading_other_patients_entry_is_not_found_and_not_audited_as_path_patient`、`HZ402_entry_of_another_kind_under_the_wrong_path_is_not_found`、`random_order_writes_always_land_on_the_path_patient_only`。画面の遅れた応答は HZ-007 の欄（#89 の `HZ007_…`・`HZ006_…`）。
- 確かめている試験（#609、書き出しと取り込み）：背景細工 `PB5_A_row_moved_alone_to_another_patient_is_refused`（件・版・台帳のどれか1つだけを別の患者にした細工を `reference.patient_mismatch` で拒む）・`PB5_A_reference_to_nothing_in_the_export_is_refused`・`PB5_A_section_that_differs_from_its_entry_and_a_repeated_id_are_refused`、背景細工実装 `Unknown_codes_and_a_version_in_the_table_of_another_section_are_refused`、背景出入 `PB9_Any_order_of_operations_in_two_clinics_survives_the_round_trip`（往復の後も、件は元の患者のまま）。件・版・台帳をそろえて別の患者に付け替えた細工は止まらない（HZ-316）。
- まだ確かめていないこと：本物のブラウザで2つのタブを開いて書き込む通しの試験を #89 に入れるか（HZ-101 は #309 で入れた）。

### HZ-403 同時に・古い画面から書き込み、他の職員が足した件が見えないまま状態が変わる

- 起こりうること：医師と看護師が同じ患者のアレルギーを開き、看護師が薬の件を足した後に、医師が古い画面から薬の分類に「なし（確認済み）」を記録する、または件を取り消す。
- 害：足したアレルギーが「なし」に上書きされたように見える、または消える。
- 対策：REQ-205 の2（取り消していない件がある分類に「なし（確認済み）」を記録できない）、REQ-205 の8・REQ-206 の8（画面が見ていた版を照らし、版が進んでいれば拒んで最新を読み直す。REQ-206 では、件の訂正・取り消し・服用終了・変わりないことの記録、「なし（確認済み）」の記録と、その「変わりない」の記録のすべてに当てる）、REQ-206 の7（効力を失った「なし（確認済み）」への「変わりない」の記録は拒む）、REQ-205 の3（件を足すと前の「なし」は効力を失う）。
- 確かめている試験（#89、`tests/Zero.Api.Tests/Patients/Background/`）：`HZ403_stale_version_is_rejected_and_writes_nothing`（件の版。訂正・取り消し・服用終了・変わりない）、`HZ403_stale_state_version_is_rejected_and_writes_nothing`（状態の版。「なし」とその「変わりない」）、`HZ403_operation_does_not_advance_state_version`、`HZ403_concurrent_writes_with_same_version_let_only_one_succeed`（同じ版を見た2つの要求が同時に届いたとき、片方だけが通る）、`REQ205_8_…`（作成の二重送信は同じ `requestId` で1件だけ・古い画面・同時の「なし」と作成）、`REQ206_7_reconfirm_on_lost_effect_none_confirmation_is_rejected_and_writes_nothing`、DB の守り `REQ205_2_the_ledger_rejects_inconsistent_rows_without_the_app`・`REQ205_2_the_ledger_records_each_entry_event_only_once_without_the_app`（台帳の部分一意索引3つ。同じ件の作成・取り消し・服用終了は一度だけ）。画面の側（拒まれたら確かめのダイアログを閉じ、入力を残し、読み直した最新の上に知らせを出し、次は読み直した版で送る。設計メモ `patient-background.md` 13.7節）は `web/src/shell/Workspace.issue89.late.test.tsx` の `REQ205_8_retract_dialog_conflict`・`REQ205_8_none_dialog_conflict`・`REQ206_8_discontinue_dialog_conflict`。
- まだ確かめていないこと：読み直しで変わった件・状態の行に「変わりました（HH:MM 職員）」の文字の印を付けること（13.7節）は作っていない（帯の「アレルギーの記録が変わりました」の知らせだけ）。409 の知らせを「ほかの職員」と「別の画面のあなた」で出し分けていない（画面のセッションが職員IDを持たないため。PR #405 のコードのレビューの推奨5）。2つのタブで別の患者を開いた通しの試験は書いていない。

### HZ-404 記録したアレルギー・服薬が、跡を残さずに消える・書き換わる

- 起こりうること：職員が件を誤って取り消す・書き換える。アプリの不具合や直接のDBの操作で履歴の行が書き換わる。
- 害：アレルギーの記録が失われ、なぜ消えたか、前に何が書かれていたかを確かめられない。
- 対策：REQ-205 の4・REQ-206 の3（版として残し、取り消しは理由が要り、物理的に消す操作がない。履歴の行をアプリとDBの両方で書き換え・削除できない。REQ-320 の3と同じ守り）。REQ-205 の4（取り消しで件がなくなった分類は「なし」ではなく「未確認」に戻る）。REQ-205 の11（監査ログ）。
- 確かめている試験（#89、`tests/Zero.Api.Tests/Patients/Background/`）：`REQ205_4_the_app_role_cannot_update_or_delete_background_rows`（zero_app の UPDATE・DELETE・TRUNCATE）、`REQ205_4_retracting_the_last_entry_returns_to_unconfirmed_never_to_none_confirmed`、`REQ205_4_history_keeps_previous_content_and_retraction_reason_in_the_raw_body`、`random_order_state_always_matches_the_model_and_rows_never_shrink`、台帳の部分一意索引3つ `REQ205_2_the_ledger_records_each_entry_event_only_once_without_the_app`（同じ件の作成・取り消しを2回書く行を DB が拒む。台帳の件数が件の版と食い違って、読む口が 500 のまま戻らなくなる道を塞ぐ）。権限の一覧（`DatabasePrivilegeManifest`）と関門の規則（`DatabasePrivilegeRules.cs`、PR #405 の a2ecb65）に5表を「確定版・保存期間あり」として載せた。
- 確かめている試験（#609、書き出しと取り込み）：背景出入 `PB1_All_columns_of_the_five_tables_survive_the_round_trip_and_the_second_export_is_byte_identical`（版と台帳の全部の列）・`PB2_Physician_dietitian_and_clerk_read_the_same_background_and_keep_the_same_scope`（履歴つきの読みも同じ）・`PB4_Recording_continues_at_the_target_and_a_resent_request_does_not_make_a_second_entry`、背景細工 `PB5_A_broken_chain_of_versions_is_refused`（途中の版の欠け、取り消した件の後の版など）・`PB5_Content_that_changed_in_a_version_that_only_carries_it_is_refused`、背景細工実装 `A_retraction_or_a_discontinuation_missing_only_from_the_versions_is_refused`。`The_guarantee_stops_there_an_export_that_lost_only_the_last_correction_comes_in_with_the_content_before_it` は、止まらないこと（HZ-316 の残る危険）を固定する試験で、対策の根拠ではない。
- まだ確かめていないこと：管理用の接続での誤操作や復元の誤りで台帳と件の版が食い違うと、表が追記だけなので、その患者のアレルギーは「読み込めなかった」のまま戻らない。そのときの直し方（訂正の行を足すか、管理の手順か）は決めていない（PR #405 の臨床安全のレビューの推奨5。復元・保守の手順で決める）。

### HZ-405 原因の自由記述があいまい・誤記で、処方のときに該当に気づかない

- 起こりうること：原因が「抗生物質」「痛み止め」のように広い、薬名の誤記、商品名と一般名の違いで、医師が処方する薬と結び付けられない。
- 害：アレルギーのある薬を処方する。
- 対策：対策の限界。自動照合を作らない（#59）ので、医師が件を読んで判断する。帯で「あり」と分類を出し、件を開かせる（REQ-205 の5・9）。原因のコードの欄を空で持ち、M3 で医薬品マスタからの選択を足せる形にする（REQ-205 の3）。
- 確かめている試験：なし（対策の限界）。
- まだ確かめていないこと：医薬品マスタからの選択（M3）。照合をしないこと自体が残りの危険で、医師が目で確かめる前提に立つ（#59 のオーナー判断）。重症度を構造化しないこと（`patient.md` の「外れていたら困る前提」の2）。

### HZ-406 他院の処方薬の記録が古く、やめた薬が服用中に見える、または新しい薬がない

- 起こりうること：他院で処方が変わったのに記録が直されず、医師が古い一覧を今の服薬として読む。服用をやめた薬を取り消して記録し直し、いつまで飲んでいたかが分からなくなる。［変わりない］の2度押しの2回目が別の薬に当たり、確かめていない薬の最終確認の日が今日に変わる（知らせを見せるために画面を送ると、押した場所に別の薬の［変わりない］が来る。PR #1315 の動作確認 M2）。
- 害：重複投与・相互作用を見落とす。やめた薬を前提に処方を決める。
- 対策：REQ-206 の6（服用中と服用終了を分けて示す）、7（最後に確かめた日を件ごとに出し、「変わりない」を記録できる。取り消した件・服用終了の件・効力を失った「なし」には記録できない）、8（古い画面からの服用終了・「変わりない」は版の照らし合わせで拒む。古い内容に新しい確認日が付かない）、5（すべてやめたときは服用終了にしたうえで「なし（確認済み）」を記録でき、取り消して書き直す必要がない）、2（出どころを残す）。根拠は [L-療担] 第20条第1号ロ（診察時に服薬状況を確かめる）。［変わりない］の2度押しには、結果が届いた直後と画面を送った直後から1秒は続けての押しを受けないことと、完了の知らせに薬の名前を入れること（#820。`patient-background.md` 13.7）。
- 確かめている試験（#89）：`REQ206_7_reconfirm_on_discontinued_entry_is_rejected_and_writes_nothing`（服用終了の件への「変わりない」の拒み）、`REQ206_5_discontinuing_last_active_entry_returns_status_to_unconfirmed`（最後の服用中の件を服用終了にしたときの「未確認」への戻り）、`REQ206_5_none_confirmation_can_be_recorded_while_discontinued_entries_exist`（服用終了の件があっても「なし（確認済み）」を記録できる）、`REQ206_5_only_discontinued_entries_show_unconfirmed_with_discontinued_list`、`REQ206_6_discontinued_entry_is_listed_apart_with_end_period`、`REQ206_6_discontinued_entry_cannot_be_discontinued_again`、`REQ206_6_discontinued_entry_can_be_retracted_and_rerecorded_as_active`、`REQ206_7_reconfirm_on_retracted_entry_is_rejected_and_writes_nothing`、`REQ206_7_reconfirm_on_lost_effect_none_confirmation_is_rejected_and_writes_nothing`、`REQ206_7_last_checked_date_is_shown_for_each_entry_and_content_is_unchanged`、`REQ206_2_entry_without_source_is_rejected`、`HZ403_stale_version_is_rejected_and_writes_nothing`（他院の薬の行）、DB の守り `REQ206_6_entry_versions_reject_forbidden_transitions_without_the_app`、日付 `REQ206_7_checked_confirmed_and_discontinued_dates_are_facility_local_near_midnight`（`tests/Zero.Api.Tests/Patients/Background/`）。
- 確かめている試験（#820。2度押し）：通し `web/e2e/patient-frame.e2e.ts` の「#820・UI-5-6・HZ-406（実装者が足した試験）：…」の6件（患者の基本情報。1366×660・1366×768・1920×1080 × 記録した・失敗した）、画面 `web/src/shell/Workspace.issue89.late.test.tsx` の「#820 結果が届いた後の続けての押しで、別の件に記録しない（…）」の5件（患者の基本情報と診察画面）。守りを外すと、どちらも落ちる。
- まだ確かめていないこと：オンライン資格確認・お薬手帳の電子データの取り込みはない（`patient.md` の「外れていたら困る前提」の3）。確かめた日が古いことを目立たせる閾値は持たない。結果が届いてから1秒を超えた押しは受けるので、読まずにゆっくり2回押すと別の薬に当たりうる（知らせの薬の名前で気づく）。指（タッチの画面）での2度押しは試していない。

### HZ-407 職種の範囲の外で記録される（医事職員が「なし」にする、管理栄養士が薬の分類を変える）

- 起こりうること：医事職員が窓口で聞いた「アレルギーはない」を記録する。管理栄養士が栄養指導で聞いた薬のアレルギーを、薬の分類に記録する、または薬の分類を「なし」にする。
- 害：確かめる立場にない職員の記録で、薬の分類の状態が決まる（HZ-401 へ続く）。
- 対策：REQ-205 の6・REQ-206 の11（画面とAPIの両方で拒む。訂正・取り消しでは対象の件に記録されている分類で範囲を確かめ、訂正で分類を変えられない（REQ-205 の4）ので、管理栄養士が食物の件を訂正で薬の分類へ移す道はない。REQ-701 の1、`authorization.md` 3.1節の `allergy.record`・`allergy.record.food`）。閲覧の範囲も同じ表に従い、範囲の外の分類・既往歴・他院の処方薬は API の応答に含めない（REQ-205 の13、REQ-206 の11。範囲の外を書き込む操作も、それを見て書く画面も出ない）。
- 確かめている試験：職種の表そのものは `tests/Zero.Api.Tests/Authorization/AuthorizationTestSupport.cs` の表で確かめている。アレルギーの API の範囲は #89 の `REQ205_6_staff_kind_scope_is_enforced`（職種4 × 操作4 × 分類3）、`REQ205_4_correction_changing_category_is_rejected_and_writes_nothing`、`REQ205_13_dietitian_response_is_unchanged_by_drug_and_other`・`REQ205_13_clerk_response_is_unchanged_by_food`・`REQ205_13_reading_an_out_of_scope_entry_is_404_identical_to_a_nonexistent_one`、`REQ206_11_…`（`tests/Zero.Api.Tests/Patients/Background/`）。
- 確かめている試験（#609、取り込み）：背景細工 `PB5_A_recorder_without_the_right_role_at_that_time_is_refused`（管理栄養士が記録した薬・その他のアレルギーと他院の処方薬、医事職員が記録した食物アレルギー・既往歴、管理栄養士の薬の「なし」を拒む）。背景出入 `PB2_Physician_dietitian_and_clerk_read_the_same_background_and_keep_the_same_scope`（取り込み先でも、管理栄養士・医事職員に見える範囲が元と同じ）・`PB8_A_nurse_who_left_the_role_after_recording_and_a_dietitian_who_recorded_a_food_allergy_are_not_refused`（正しい記録は拒まない）。
- まだ確かめていないこと：管理栄養士が聞いた薬のアレルギーを、医師・看護師に伝える手段（この版では作らない。栄養指導の記録（REQ-306）に書く）。

### HZ-408 開いたままの画面で、帯やアレルギーの欄の状態が古いまま出る

- 起こりうること：医師が9時に患者を開いたまま診察を続け、9時5分に看護師が別の端末で薬のアレルギーの件を足す。医師の帯は「未確認」や「なし（確認済み）」のまま出続ける。管理栄養士が食物の件を取り消して「未確認」に戻っても、別の端末の帯は「あり（食物）」のまま出る。帯は状態を常に出す（REQ-204 の5、REQ-205 の5）ので、古い表示も「確かな表示」として読まれやすい。
- 害：帯の「なし（確認済み）」や「未確認」を見て、足されたばかりのアレルギーに気づかず、アレルギーのある薬を処方する（処方は M3。REQ-205 の5で処方の画面にも同じものを出すので、そこでも同じことが起きる）。
- 対策：書き込みの側は、古い画面から書き込むと版の照らし合わせで拒まれ、最新を読み直す（REQ-205 の8、HZ-403）。読む側は、設計メモ `patient-background.md` 8節・13.3節で決めた次の形（#89）：開いたままの画面で、R1 患者を開いた／R2 画面の切り替え／R3 自分の書き込みの後／R4 見えている間の60秒ごと／R5 タブが見えるようになった・窓が前面に戻った（前の読みから15秒以上）に読み直す。R4・R5 は人の口の応答の印（`openToken`）を付けた `refresh` の口で読む。`refresh` の口は無操作の時刻を進めず、読めたときは閲覧を `*_refresh` の種類で残す。印がない・合わないと 403 `refresh-not-opened` で中身を返さず、閲覧として残さず、拒否を `authorization.denied` に記録する。帯・節K1・K2 に「HH:MM 時点」を添える。読む要求は20秒で取り消して失敗と同じに扱い、失敗では前の内容を出さず「読み込めなかった」にする。最後に読めてから3分を超えたら、まとめの文・分類の行・件を出さず「読み直せていません（最後に読めたのは HH:MM）」にしてすぐ読み直す。読み直しで変わったら「アレルギーの記録が変わりました（HH:MM）」を出す。
- 確かめている試験（#89）：自動の読み直しの口 `HZ408_refresh_without_open_token_is_forbidden_and_recorded`・`HZ408_refresh_with_mismatched_open_token_is_forbidden_and_recorded`（この2つは 403 `refresh-not-opened`・中身を返さない・閲覧として残さない・`authorization.denied` が1件増える）・`HZ408_refresh_after_open_in_same_session_is_recorded_as_refresh_and_has_no_token`（200・`openToken` が返らない・閲覧が1件増える。`*_refresh` の種類で残ることは確かめていない。下の「まだ確かめていないこと」）（`tests/Zero.Api.Tests/Patients/Background/`）と `HZ408_open_token_is_rejected_when_any_part_differs`（DB なし）。画面の読み直し（`web/src/patients/background/background.test.tsx`）：`HZ408_R4`（60秒ごとに印を見出しに付けて refresh の口）、`HZ408_refresh_that_does_not_return_within_timeout_shows_unreadable`（20秒で要求を取り消し、前のまとめを出さず失敗の表示にする。R4 を重ねないことは下の「まだ確かめていないこと」）、`HZ408_banner_hides_summary_when_not_read_for_three_minutes`（3分で「読み直せていません」にして refresh の口で読み直す）、`HZ408_refresh_forbidden_rereads_with_human_endpoint`、読み直しが続けて失敗しても人の口を繰り返し呼ばない試験（PR #405 の臨床安全のレビューの推奨1）、R4 で変わったときの「変わりました」。処方の面（`web/e2e/exam-frame.e2e.ts`）：`#666 HZ-408・P-14：アレルギーを読み直して帯2の文が変わると、指示の面の先頭の文も同時に同じ文に変わる…`（確かめているのは、処方の面に移り直す R2 で読み直したとき、帯2が「あり」に変わり、指示の面の先頭が帯2と同じ新しい文になって前の文が残らないことと、変わる前の「未確認」を「なし」と出さないこと。名前の「別に読まない」は要求の数を数えておらず確かめていない。R4・R5 での変わり方も確かめていない）。戻した受付の知らせで指示の面が低いときも、処方の面を開いた時点でアレルギーの文の全部が見えること（#1106。`web/e2e/exam-reverted-notice.e2e.ts` の V-RL-13）。遅れて届いた読み直しの応答は HZ-007 の欄。
- 確かめている試験（問診。#546）：問診古い「HZ-408（3-A'…）：60秒ごとの読み直しが失敗したら、古い申告を最新のように見せ続けない」の各試験、問診診察「V-QI-04・HZ-408・HZ-611…」、通し（問診）「V-QI-04…・HZ-408…」。
- まだ確かめていないこと：
  - 2つのブラウザ（文脈）から同じ患者を開き、片方で件を足し・取り消したとき、もう片方の帯が決めた契機で変わる通しの試験 `HZ408_banner_updates_on_trigger(trigger)`（設計メモ 10.5節）は書いていない。R4 は PR #405 の動作確認で、Playwright で別の画面から件を足し、70秒で帯が変わることを手で確かめた。
  - R5（タブが見えるようになったとき）の画面の試験と、節K1・K2 の3分の「読み直せていません」の画面の試験 `HZ408_sections_hide_content_when_not_read_for_three_minutes(section)` は書いていない（帯と同じ読む部品の状態で出し分けている）。
  - 画面Cと診察画面の切り替え（R2）で、既往歴・他院の処方薬（7.2）を読み直していない（帯のアレルギーだけ。PR #405 のコードのレビューの推奨3。R4 で最大60秒のうちに拾う）。
  - 読み直しの間隔（60秒）と R5 の15秒の間は古い表示が残る（対策の限界）。
  - 上の試験のうち、名前が中身より広いものがある（#858 で確かめた）。名前の範囲を安全の根拠にしない。
    - `HZ408_refresh_after_open_in_same_session_is_recorded_as_refresh_and_has_no_token`：確かめているのは、200 で `openToken` が返らないことと、閲覧が1件増えることだけ。閲覧が `*_refresh` の種類で残ることは `Assert` していない。
    - `HZ408_refresh_that_does_not_return_within_timeout_shows_unreadable`：確かめているのは、20秒で失敗の表示になり要求が取り消されることまで。名前の「次の R4 は重ねない」は、この試験では確かめていない（別の試験が、時間切れの手前の19秒まで次の要求を送らないことを確かめている。時間切れの後は確かめていない）。
  - `refresh` の口が無操作の時刻を進めないこと（対策の文。設計メモ 10.2節の `HZ408_refresh_does_not_extend_session_idle_time`）は、どの試験も `Assert` していない。口に `DoesNotExtendSessionMetadata` を付けていることはコードで見えるだけ（#858 で確かめた）。
  - `web/e2e/exam-frame.e2e.ts` の「受入条件4・V-03・P-14・HZ-408」の試験は、この行の「確かめている試験」に挙げていない。確かめているのは、開いた時点で処方の面の先頭に帯2と同じアレルギーの文が出て見えることで、開いたままの画面で古い表示が残る危険は上の読み直しの試験が受け持つ。HZ-408 の根拠として写すときは、この範囲を添える。`web/e2e/prescription-panel-layout.e2e.ts` の「#821 V-03・P-14・HZ-408：…」の2件も同じで、確かめているのは、処方の下書きを書きながら、帯2のアレルギーの印と処方の面の先頭のアレルギーの文が見えることだけ（1366×768 は2行目まで。1366×660 は1行目まで見え、2行目を送って読む間は帯2の印が見える）。
  - 処方の確定の前に読み直して変わっていれば知らせること（M3 の処方の設計メモ）。
  - 問診（#546）の同じ型：診察を始めた後に変わった問診を開いたままの診察画面で読まずに処方する危険は HZ-611（`changeTiming` と自動の読み直しの口）。

## 検査の指示・栄養指導の依頼（HZ-501〜600）

#532（検査の指示と架空の検査マスタ）の実装の PR で書き始めた。材料は `docs/specs/lab-orders-and-nutrition-requests.md` 15節の7（臨床安全の確認 PR #573・#617 の申し送りを含む）。栄養指導の依頼（#537）の行（HZ-510〜514）は、#537 の実装の PR で書いた（略号：依頼受入＝`Issue537NutritionRequestAcceptanceTests.cs`、依頼一覧＝`Issue537NutritionWorklistAcceptanceTests.cs`、依頼DB＝`Issue537NutritionDatabaseTests.cs`、依頼順番＝`Issue537NutritionOrderIndependenceTests.cs`）。試験の略号：検査受入＝`tests/Zero.Api.Tests/Orders/Issue532LabOrderAcceptanceTests.cs`、検査本日＝`Issue532LabDueTests.cs`、検査DB＝`Issue532LabOrderDatabaseTests.cs`、検査順番＝`Issue532LabOrderOrderIndependenceTests.cs`（いずれも同じフォルダ）。画面の実装（#532 の画面のPR）で足した試験の略号：検査画面＝`web/src/labOrders/labOrders.test.tsx`、検査画面X＝`web/src/labOrders/labOrders.exam.test.tsx`、検査受付＝`web/src/reception/reception.test.tsx`、検査履歴＝`web/src/records/history.test.tsx`、検査e2e＝`web/e2e/lab-mixups.e2e.ts`、検査画面API＝`tests/Zero.Api.Tests/Orders/Issue532LabUiReadTests.cs`。

### HZ-501 「次回の受診時」の検査が、次の受付で見落とされる

- 起こりうること：医師が前回の診察で「次回の受診時に採血（HbA1c・空腹時血糖）」と指示したのに、次の受付で受付の職員・看護師がそれに気づかず、採血せずに診察が進む。次の受付を取り消して作り直したときに印が消える・元の受付に残る。
- 害：検査の値がないまま治療の判断をする、検査のためにもう一度来てもらう。
- 対策：REQ-410 の5。結び付けを保存せず、読むときに「指示の受付の診療日 ＝ 前回の受診日（取消していない受付の、より前の最新の日。Reception の1か所の定義）」で当てる（3.2節、ADR-0042 の決定2）。受付一覧と受付の読みに `labDueCount`（数だけ。医事職員も見る）、看護師・医師は `GET /api/encounters/{id}/lab-orders/due` で中身（指示の日・指示した医師・検査と検体）を見る（6.6・7.4節）。受付を取り消すと印は次の受付へ移る。`IEncounterOrderStateSource` の登録がなければ起動を止める。
- 確かめている試験：検査本日 `LO6_next_visit_order_marks_only_the_first_later_visit_day_of_the_same_patient_and_skips_cancelled_visits_other_patients_same_day_and_later_visits`・`LO6_cancelling_the_next_visit_moves_the_mark_to_the_following_visit_and_cancelling_the_order_or_a_draft_gives_no_mark`・`LO6_same_day_and_date_orders_mark_the_order_encounter_and_the_encounters_on_the_scheduled_day_only`・`LO7_due_is_read_by_physicians_and_nurses_only_and_a_mark_for_another_patient_is_never_returned_for_this_encounter`
検査受付 `REQ-410-5：labDueCount が1以上の行の状態の列に「本日の検査あり」を出し、0 の行・取消の行には出さない…`／検査画面 段L5 の `LU7_REQ-410-5：見出しに開いている患者を書き…`・`REQ-410-5：0件と読み込みの失敗を別の文で出す。応答の患者が違えば失敗として扱い、中身を出さない`／検査e2e `LU-7・REQ-410 の5：看護師の予診の画面の「本日の検査」は開いている患者の受付に当たる指示だけを出し…`／検査画面API `LU6_list_marks_finalized_and_due_orders_authored_by_the_current_physician_only`
- 受付一覧の行の「本日の検査あり」が、横に送る前の位置で見えること（PR #872 の臨床安全の必須 S1）：受付一覧は 1366 の幅で横にはみ出す。状態の列が区画の右の外に出ると、看護師・医事職員は見出しの行の件数（本日の検査あり：N件）しか見えず、どの行かが分からない。対策：状態の列を一覧の右の端に留め、印を印の単位で折り返す。氏名・カナの長い患者がいて入らない日は、状態の列を狭めて留める（HZ-146 の画面の項目と同じ。PR #872 の画面の確認の必須 M1）。確かめている試験：通し試験 `web/e2e/reception-first-view.e2e.ts` の「PR #872 S1・M1・HZ-146・HZ-501・UI-4-3：…」（印の多い日（氏名・カナの短い患者だけ）と、氏名10字・カナ12〜13字の同じ読みの2人と同一人物の疑いの印のある日の両方で、1366×768・1366×660・1920×1080（100%・スクロールバーなし）の横に送る前の位置で、すべての行の印が区画の中にあり、覆われていない）と、「PR #872 S2・M2・…」の 1366×768 でスクロールバー 17px の2件（両方の日）。
- 会計連携の列を移した後も「本日の検査あり」が見えること（#1310）：対策と試験は HZ-146 の #1310 の項目と同じ（通し試験 `web/e2e/reception-billing-column.e2e.ts` の「【回帰】#1310 受入条件3・HZ-010・HZ-146・HZ-501：…」の11件。印を1つずつ確かめるので、「本日の検査あり」を含む）。
- まだ確かめていないこと：取消した指示が、看護師の段L5・受付一覧に、読み直すまで残ること（HZ-508）。段L5 の読み直しの促しは決めていない。受付一覧の印が横に送る前に見えることは、ヘッドレスの Chromium の字体で測っただけ（実際の Windows の字体では測っていない）。区画の見える幅が、患者を見分ける列（性別まで）と狭める形の状態の列の和より狭いとき（#1310 の版の通し試験の日では、氏名・カナの長い日の 1093×614（125%）で縦のスクロールバー 17px があるときだけ留まらなかった。境の幅は測っていない。HZ-010）は、患者を見分ける列を覆わないよう状態の列を留めないので、どの行が「本日の検査あり」かは横に送って見る（見出しの行の件数と、「状態の列は右にあります（横に送ると見えます）」の文は出る。PR #872 の S2、#965）。確かめている試験（#965）：通し試験の「#965 V-05 P-1・P-2：…」（カナ22字の日の全13行で、状態の印が留まって見える）・「P-3：…」と、`web/src/ui/Table.stickyEnd.test.tsx`。
- 残る危険（#1145）：同じ指示に、取り消した報告と、同じ検体かもしれない送り直しの両方が結び付いていると、片方を取り消しても指示は「結果あり」のままで、「本日の検査あり」に戻らない。検体を採り直すつもりで取り消しても、次の受診で採血が漏れうる（`lab-results-import.md` 6.4.1 の「残る危険」の7。残っている報告は HZ-528 の知らせで分かる）。

### HZ-502 間の受診に印が移り、予定した受診で検査が漏れる。「日付」の指示の日に受付がなく、どこにも出ない

- 起こりうること：D-28 に「次回の受診時」の指示を出した後、D-14 に風邪で受診すると、印は D-14 に出て、予定していた D0 の定期受診には出ない。D-14 で採血しなければ、D0 でも誰も気づかない。「日付」の指示の日に患者が来なければ、印はどこにも出ない。
- 害：検査が行われないまま、気づかれない。
- 対策：今の規則（3.2節の案 A）の振る舞いとして試験で固定し、規則を変えたときに気づけるようにする。印の中身に指示の日と指示した医師を出し（7.4節）、看護師・医師が別の用件の受診だと気づく手がかりを残す。台帳の患者で検査の結果なしの条件（日数の設定）を使っていれば、検査の日（間の受診の日、または指定した日。その日に受付がなくても）から設定の日数がたっても結果がない指示を、継続管理の作業として拾う（REQ-812、`missed-lab-follow-up.md` 2.2・5.1。#562）。
- 確かめている試験：検査本日 `LO6_cancelling_the_next_visit_moves_the_mark_to_the_following_visit_and_cancelling_the_order_or_a_draft_gives_no_mark`（間の受診で D-14 に出て D0 に出ないこと）・`LO6_next_visit_order_marks_…`（指示の日と指示した医師が中身に出ること）
- 確かめている試験（後から拾う側。#562）：検査漏れ抽出 `LM2_an_order_for_the_next_visit_is_counted_from_the_first_counted_visit_after_the_ordering_visit`（間の別の用件の受診の日から数えて拾う）・`LM2_when_the_visit_used_as_the_basis_is_cancelled_the_basis_moves_to_the_following_visit`・`LM1_orders_with_a_date_are_picked_from_the_14th_day_and_only_while_the_test_day_is_within_400_days`（日付の指示の日に受付がなくても拾う）
- まだ確かめていないこと：**残る危険**：台帳にいない患者と、設定を使わない医療機関（既定は使わない）では、間の受診・日付の日に受付がない漏れに気づく仕組みがまだない（`missed-lab-follow-up.md` 11節の2）。拾えるのは、設定の日数がたった後で、その日のうちには気づかない。拾えない指示の種類は HZ-227。後の受付へは印を持ち越さない（同 2.2）。

### HZ-503 別の患者・別の受付の画面で検査の指示を入れる・確定する・取り消す、または取消の送り直しで別の患者の指示を取り消したと思い込む

- 起こりうること：医師が、開いたままの同じ読みの P1' の画面や古いタブで、P1 の検査の指示を作る・保存する・確定する・破棄する・取り消す。同じ患者の別の受付（内科と糖尿病内科）の指示を、もう一方の受付の画面から触る。画面が要求の識別子（`requestId`）を作り直さず、P1 の指示 A の取消と同じ識別子で P2 の指示 B の取消が届き、A の取消の結果が 200 で返って B が残る。
- 害：別人に検査が指示され採血される。本来の患者の検査が残らない。取り消したつもりの別の患者の指示が残り、その患者の次の受付で「本日の検査あり」と出て採血される。
- 対策：REQ-410 の6、共通の【患者の照合】。受付をパスに持つ操作は受付の患者を正とし、指示をパスに持つ操作（保存・確定・破棄・取消）は本文の `patientId`・`encounterId` の両方を指示の行と照らす。違えば 409 `lab-order-context-mismatch` で何も書かず、拒否の記録と監査（denied）に残す（6.1節）。取消の冪等キーは、前の取消の行の指示・患者・取り消した版の3つが今回と同じときだけ 200、1つでも違えば 409 `request-id-reused`（6.4節の2）。中身・下書き・版・取消は同じ指示・同じ患者だけを指す複合の外部キー（5.4節）。
- 確かめている試験：検査受入 `LO3_H2_a_body_that_names_another_patient_or_encounter_is_409_lab_order_context_mismatch_and_nothing_is_written`・`LO3_H2_a_body_that_names_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_gets_the_order`・`LO3_H2_cancel_with_another_encounter_of_the_same_patient_is_409_and_nothing_is_cancelled`・`LO10_create_with_the_same_request_gives_the_same_order_and_the_same_request_for_another_patient_is_409_request_id_reused_and_adds_nothing`・`LO10_cancel_is_for_the_author_only_with_the_current_version_and_the_same_request_for_another_order_or_version_is_409_request_id_reused_and_cancels_nothing`／検査DB `LO1_a_content_row_is_accepted_when_consistent_and_refused_for_another_patient_another_service_date_or_a_missing_key_column`・`LO2_a_cancellation_row_is_append_only_and_one_per_order_and_the_author_must_be_the_canceller`／検査順番 `ORDER_lab_orders_never_cross_patients_finalized_versions_never_change_and_finished_encounters_have_no_open_drafts_in_any_order`（種 532・5321・53211）
画面（#532）：検査画面 `LU1_REQ-410-2：新しい下書きは…本文の患者・受付は開いた受付の値`・`LU4：保存で 409 lab-order-context-mismatch を受けたら、カードを読むだけにして文を出し…`・`LU5_REQ-410-3：確かめの画面に対象の患者と受付・どこに出るかの文・検査と版を出し…`・`LU3_一覧の応答の patientId・encounterId が開いた受付と違えば「読み込めませんでした」で、その検査を出さない`・`LU3_P1 の一覧・セットの応答を遅らせ、P1 の面を閉じて P1′ を開いた後に返しても…`・`LU3_検査の検索の古い応答が後から届いても…`・`6.1：前の受付の指示の取消は patientId に開いた患者、encounterId に応答の orderEncounterId…`・`取消_request-id-reused では「取消しました」と出さない`／検査履歴 `HZ-139：「取消を表示」で返った取消した検査の指示は…行の患者IDが違えば何も出さない`／検査e2e `LU-1・LU-5・HZ-101・REQ-410 の3：2つのタブで同じ読みの P1・P1' の診察画面を開き…名指しを取り違えた確定はどちらにも書かれない`・`LU-7・REQ-410 の5：…`
- 確かめている試験（#821 の (2)。画面。同じ受付の別の指示を取り違えないこと）：`web/src/labOrders/labPanelLayout.acceptance.test.tsx`「種 %i：どのカードのボタンを押しても、窓・送った先・状態の変わる指示が、そのカードの指示と同じ」の組（種 821・1500。下書き3件・確定2件・前の受付の指示2件）・「取消の窓（%s）…」の組（この受付・前の受付）。
- 取り違えて出した指示を取消しただけで、正しい患者にも指示を出したと思い込む（`lab-orders-ui.md` 6節の出し直しの文。#821 の (2)）：
  - 起こりうること：低い画面（1366×660）の取消の窓で、区分「取り違え」を選んでも、出し直しの文が送る区画の下に隠れ、1行も読まないまま［取消にする］を押せる（PR #1587 の動作確認の推奨1。直す前の動き）。
  - 対策：出し直しの文を区分のすぐ下（理由の欄の前）に置き、選んだときに区画をその文まで送る。取消の後の完了の知らせにも同じ文を残す（低い画面では、面を送って読む）。
  - 確かめている試験：`web/src/labOrders/labFields.impl.test.tsx`「「取り違え」を選ぶと、文の全部が区分のすぐ下・理由の欄の前に出て…」、通し `web/e2e/lab-panel-rows.e2e.ts`「#821(2)・HZ-503（1366×660）：検査が%i件の指示の取消の窓で…」の2件（2件・12件）。
  - 残る危険：文を読まずに押す場合。低い画面で「取り違え」を選んだ後は、「元に戻せません」と、看護師に伝える文が区画の下に隠れる。看護師に伝える文は、取消の後の知らせで見せる（HZ-508）。
- まだ確かめていないこと：LU-3 のうち、段L5（本日の検査）の遅れた応答の試験がない（設計メモ 16.1）。409 `lab-order-context-mismatch` の画面の試験は保存だけで、破棄・取消は共通の `onProblem` を通ることに頼っている（確定は e2e）。サーバーを止めたときの確定が同じ `requestId` で確かめ直すことの部品の試験（16.2 の12）もない（取消は #1508 の `web/src/labOrders/labOutcomeUnknown.acceptance.test.tsx` にある）。いずれも後の変更で置く。
- 別のタブで先に取消した指示を取消そうとしても、断りの答えが見えない（#821 の (3)。PR #1587 の動作確認）：
  - 起こりうること：指示が2件あり、下まで送って1件目を取消すと、「既に取消されています」が面の上に隠れ、窓だけが閉じる。取消できなかったと思い、残った別の指示を取消す。直す前の動き。
  - 対策：断られたら窓を閉じ、答えの知らせへフォーカスを移して、見える位置まで面を送る。残った指示の［取消にする］にはフォーカスを置かない。
  - 確かめている試験：`web/src/labOrders/labCancelRefused.impl.test.tsx`「#821・HZ-503：検査の指示の取消を断られたら、…」の組（先に取消・別の画面で変更・指示した医師でない）／通し `web/e2e/lab-cancel-refused.e2e.ts` の2件（1366×660・1366×768。全文が見え、残りの1件は取消されない）。
- 検査の指示の確定・取消の窓で、患者の行とボタンが窓の外に切れる（#821 の (3)。PR #1593 のコード・臨床安全の必須 M1。直す途中の動き）：
  - 起こりうること：低い画面で「取り違え」を選ぶと［取消にする］が消え、取消せないと思ってやめ、誤った指示が残る（HZ-508 の採血につながる）。結果が分からない間は患者の行が窓の外に出て、どの患者の指示かを見ずに確かめ直す。
  - 対策：中身だけを送る共通の区画に載せ、患者・押せない理由・ボタンを区画の外に留める。
  - 確かめている試験：通し `web/e2e/exam-windows-low.e2e.ts`「#821(3)・HZ-503・…：検査の指示の確定の窓で、…」の2件と「#821(3)・HZ-503・HZ-508・…：検査の指示の取消の窓で、…」の2件（1366×660・1366×768。検査12件、氏名が最も長い患者。開いた直後・「取り違え」を選んだ後・最後まで送った後・結果が分からない間）。前の受付の指示の取消の窓は、この大きさでは測っていない（同じ部品）。
- 記録を取消すと検査の指示も消えると思い込み、別の患者の指示が残る：対策（取消の窓で、残る件数を区画の外に出す）・試験・残る危険は HZ-118 の #821 の行（PR #1593 の臨床安全の必須 M3）。

### HZ-504 指示が下書きのまま記録が確定され、「診察終了」の受付から検査が漏れる

- 起こりうること：医師が検査の指示を下書きのまま、記録を確定して受付を「診察終了」にする。
- 害：指示が確定されず、次回の受付に「本日の検査あり」が出ない。
- 対策：記録の確定の口 `IEncounterOpenOrderDrafts` が検査の指示の下書きも返し、Records は処方の下書きがあれば 409 `open-prescription-drafts`、検査だけなら 409 `open-order-drafts` で止める（4.2・6.5節）。作成と記録の確定は同じ受付の行をロックし、「診察終了」の後の作成は 409 `encounter-examination-finished`（3.3節の不変条件）。生きている指示がある受付は取り消せない（409 `encounter-has-records`）。
- 確かめている試験：検査受入 `LO5_H1_a_lab_order_draft_blocks_the_record_finalize_with_open_order_drafts_and_a_prescription_draft_too_gives_open_prescription_drafts_and_encounter_finishes_only_after_it_is_settled`・`LO5_H1_a_discarded_lab_order_draft_lets_the_record_finalize_pass`・`LO5_an_encounter_with_a_live_lab_order_cannot_be_cancelled_until_the_order_is_discarded_or_cancelled`／検査順番 `ORDER_…`（I4）
- まだ確かめていないこと：他の医師の下書きで記録が確定できないときの扱い（設計メモ 15節の3）は処方と一緒に見直す。

### HZ-505 セットを展開したとき、使えなくなった検査が黙って抜けた指示が確定する

- 起こりうること：マスタの版が上がり、セットの中の検査が使えなくなった。画面がセットを展開するとき、その検査を黙って足さず、医師は全部入ったと思って確定する。
- 害：必要な検査が行われない。
- 対策：セットは符号で持ち、読むときに今の版で引き直して、ない・使えない符号に `availability`（`not-in-release`・`unavailable`）の印を付けて返す（3.4・7.1節）。保存・確定は今の版の使える検査だけを受け付ける（`lab-test-unavailable`・`master-entry-unavailable`）。
- 確かめている試験：検査受入 `LO8_only_the_admin_creates_and_updates_sets_and_a_set_with_an_unknown_code_is_400_and_physicians_read_active_sets_with_availability`・`LO_master_the_same_test_twice_or_an_unknown_or_unavailable_code_or_an_old_release_is_refused_and_a_retired_test_cannot_be_finalized`
画面（#532）：検査画面 `REQ-410-1：使えない・版にない項目は足さず、名前（なければ符号）と理由を知らせに出す。既に入っている検査も知らせる。知らせは保存の後も残る`
- まだ確かめていないこと：実際の使えなくなったセットを使う流れを、本物のサーバーを通して確かめていない（部品の試験は模擬の応答）。

### HZ-506 書き手が不在で、別の患者に出した検査の指示を取り消せず、その患者の次の受付で「本日の検査あり」と出て採血しうる

- 起こりうること：P1' に誤って出した「次回の受診時」の指示を、書き手の医師が退職・休みで取り消せない（取消は書き手だけ。ADR-0041）。
- 害：P1' の次の受付で「本日の検査あり」と出て、不要な採血をしうる。
- 対策：取消は書き手だけ（DB の CHECK と書き手の外部キーも書き手に縛る）。印の中身に指示の日と指示した医師を出す（7.4節）。
- 確かめている試験：検査受入 `LO10_cancel_is_for_the_author_only_…`（作成者でない医師は 403）／検査DB `LO2_a_cancellation_row_is_append_only_and_one_per_order_and_the_author_must_be_the_canceller`
- まだ確かめていないこと：HZ-124 と同じ残る危険。本番の前に、医療機関が許した医師に取消を広げるかを `record-corrections.md` 15節の3と一緒に決める。

### HZ-507 確定した検査の指示が後から書き換わる、または取消した指示を今の指示として読む

- 起こりうること：確定した版の検査・日・外注か院内かが、アプリや DB の操作で書き換わる。取消した指示が受付の一覧・「本日の検査あり」・時系列に今の指示として出る。
- 害：医師が確定していない検査を採血する、取り消した検査を採血する。取消の後も、看護師の段L5 や受付一覧が、読み直すまで取消した指示を出し続ける（HZ-508）。
- 対策：指示・中身・行・確定した版・取消は追記だけ（`zero_app` に UPDATE・DELETE を与えない。起動時の確かめ `OrdersModule.AppendOnlyTables`）。確定・破棄した下書きの印はトリガーが一度だけにし、指されている中身への行の追加を封のトリガーが拒む。検査マスタの行は所有者でも書き換え・削除できない。今の確定版は「取消の行がない」の1つの照会で決め、一覧・印・時系列・受付の取消の確かめが同じ照会を使う（5.4節）。
- 確かめている試験：検査DB `LO2_the_application_role_cannot_update_delete_or_truncate_finalized_lab_order_rows`・`LO2_the_seal_refuses_an_item_added_to_a_content_that_a_version_or_a_draft_already_points_to`・`LO2_lab_master_rows_cannot_be_updated_deleted_or_truncated_even_by_the_owner_and_never_by_the_application_role`／検査受入 `LO4_finalizing_twice_with_the_same_request_gives_one_version_and_a_second_request_after_finalizing_is_refused`・`LO9_a_finalized_order_appears_in_this_patients_timeline_only_and_a_cancelled_one_only_with_include_voided_and_clerks_and_dietitians_do_not_see_it`・`LO_a_draft_cannot_be_cancelled_and_a_cancelled_order_is_shown_as_cancelled_and_not_as_current_and_can_still_be_cancelled_after_examination_finished`／検査順番 `ORDER_…`（I3・I5）／画面（#532）：検査画面API `LO9_cancelled_lab_order_in_timeline_carries_the_reason_for_physicians_and_nurses_but_clerks_and_dietitians_get_no_row_with_it`・`LO9_timeline_lab_order_items_carry_the_specimen_of_the_master`／検査履歴 `HZ-139：「取消を表示」で返った取消した検査の指示は、取消の帯（区分と理由）を出して中身を畳む…`・`REQ-410-3：確定した検査の指示が、指示の日・検査の日・外注院内と検体ごとにまとめた検査つきで出る…`・`REQ-701・UI-6-10：権限のため検査の指示を除いたとき…`／検査画面 `取消_区分と理由が揃うまで押せない。「当日」の取消は古い表示の文を出し…`・`取消_「次回の受診時」の指示の取消では古い表示の文を出さない…`
- 対策と確かめている試験（#821 の (2)。画面の状態の見せ方）：検査の面のカードは、共通の札の文字（「下書き」「確定」「取消」）と、枠・地の形で見分ける（枠・地の形は撮影で見ただけで、試験が照らすのは札の文字）。打ち消し線は使わない。取消・確定の結果が分からない間は、終わった札を出さない。`web/src/labOrders/labPanelLayout.acceptance.test.tsx`「下書きは「下書き」、確定は「確定」、取消は「取消」の共通の札を…」・「前の受付で出した指示に、下書き・取消の札を出さない…」・「確定すると、その指示だけが確定の札になる…」・「取消にすると…」・「確定の答えが%s：下書きの札のままで…」「取消の答えが%s…」の組（応答なし・503・403・409）・「種 %i：どの順番でも、札の種類が指示の状態と同じ」の組。
- まだ確かめていないこと：看護師の段L5 と過去の記録の検査の行は、まだ共通の札にしていない（#821 の (3)）。検査の指示の訂正（版2）は作っていない（3.5節。M3-04 の後のチケット）。書き出し・取り込みの経路で指示・結果が別の患者に結び付く危険は HZ-308（#733 で範囲に入れた）。

### HZ-508 取消した検査の指示が、看護師の段L5・受付一覧に、読み直すまで残り、取消した検査のために採血される

- 起こりうること：医師が検査の指示を取り消した後も、看護師が段L5（本日の検査）を開いたままにしている、または受付一覧を読み直していないので、取消した指示が「本日の検査」「本日の検査あり」に出続ける。医師が、取消の後の「古い表示の文」を看護師に伝えない。
- 害：取消した検査のために採血される。P1' に誤って出した指示を取り消した場合は、別人の検査の採血になる。
- 対策：取消の後に「古い表示の文」を出し（「当日」と前の受付の指示が対象。「日付を決める」はサーバーが指示の日より後しか受け付けないので漏れない）、読み直せば取消した指示は出ない（HZ-507 の単一の照会）。取消の行には「本日の検査あり」を出さない。
- 起こりうること・対策（取消できたか分からない。#1508）：取消が 5xx で、サーバーでは終わっていたのに「取消できませんでした」と出ると、「古い表示の文」が出ず、医師が看護師に伝えない。逆に、終わっていないのに取消したと思うと、採血される。対策：言い切らずに確かめ直させる。窓を閉じたら一覧を読み直し、取消されていれば「古い表示の文」を、まだなら「まだ取消されていません」を出す。前の受付の指示は、一覧から消えたことだけを書く。続けて2件取消したとき、1件目の「取消されていました」を2件目の答えと読むと、有効なままの指示で採血される（PR #1528 の画面の確認で見つかった）。対策：今の操作の知らせを先頭に置き、終わったと分かった前の知らせは次の取消を送るときに片付け、文に検査の名前を入れる。知らせが頼む操作のボタンは、知らせの中に置く。
- 「取り違え」で取消した医師に、看護師に伝える文が見えない（#821 の (2)。PR #1587 の臨床安全のレビューの必須 M1）：
  - 起こりうること：1366×660 の取消の窓で「取り違え」を選ぶと、出し直しの文に押されて、看護師に伝える文が区画の下に隠れる。取消した後も、完了の知らせへフォーカスを移すときに面が知らせの下の端に合い、同じ文が面の上に隠れる（1366×768 でも同じ。直す前の動き）。医師は一度もこの文を見ずに取消を終え、看護師に伝えない。
  - 対策：取消の後、面を完了の知らせの先頭まで送り、「取消しました」と看護師に伝える文の全部を、手で送らなくても見せる（この受付の指示・前の受付の指示）。知らせは、見出しの「完了：」と同じ行から書き始めて低くする。一覧の読み直しに失敗したときは、［読み直す］で戻った後に、同じ知らせの先頭へ送り、フォーカスも移す。
  - 確かめている試験：通し `web/e2e/lab-panel-rows.e2e.ts`「#821(2)・HZ-508（%s）：…の指示…を「取り違え」で取消すと、「取消しました」と、看護師に伝える文の全部が、面を手で送らなくても見える…」の8件（1366×660・1366×768。この受付・前の受付。検査2件・12件。12件は氏名が最も長い患者）と「#821(2)・HZ-508（1366×660）：取消はできたが一覧の読み直しに失敗したとき…」。
  - 対策と確かめている試験（#821 の (3)。一覧の読み直しに失敗している間）：［読み直す］を押す前から、「取消しました」と看護師に伝える文を出し、フォーカスを移す。`web/src/labOrders/labCancelRefused.impl.test.tsx`「#821 (3)・UI-4-7・UI-7-6・HZ-508：…」のまとまり（続けて作った指示の答えと、前の「取消しました」が並ばないことも）。
  - 残る危険：取消の後、読み直しを待つ間に検査の面のほかの欄を書き始めたときは、入力を妨げないよう面を送らない。面がさらに低くなる場面（指示のタブの並びが3段に折れるなど）は測っていない。
- 確かめている試験：`web/src/labOrders/labOutcomeUnknown.acceptance.test.tsx`「#1508 受入条件1：検査の指示の取消が 5xx（終わったかどうか分からない）」のまとまり（この受付の指示・前の受付の指示）と「#1508 受入条件1：続けて2件の取消が分からなかった・知らせが頼む操作」のまとまり、通し `web/e2e/exam-failure-notices.e2e.ts`「#1508 受入条件1（1366×768）：検査の指示の取消が…」（この受付の指示。サーバーで取消が終わっていた場合）と「#1508 受入条件1（…）：2件続けての取消・読み直し・作成が 500 のとき…」（1366×660・1366×768・1920×1080。文とボタンが一緒に見えること）／検査画面 `取消_区分と理由が揃うまで押せない。「当日」の取消は古い表示の文を出し、「取り違え」のときだけ出し直しの文を出す。取消の後の知らせにも残る`・`取消_「次回の受診時」の指示の取消では古い表示の文を出さない…`／検査受付 `REQ-410-5：labDueCount が1以上の行の…取消の行には出さない…`
- 記録だけを取消し、残った検査の指示で採血される：HZ-118 の #821 の行（取消の窓で、残る件数を区画の外に出す。PR #1593 の臨床安全の必須 M3）。取消の後の知らせには出ない（#1079）。
- まだ確かめていないこと：残る危険。採血の前に段L5 を読み直すよう促すことは決めていない（設計メモ `lab-orders-ui.md` 17節の LU-U8。PM が記録して決める）。看護師の画面を自動で読み直す仕組みもない。

### HZ-509 取り違えで取消した指示を、ZERO の中で正しい患者に出し直せず、控えが漏れる

- 起こりうること：取り違えで指示を取り消した後、正しい患者に今日の受付がない、または記録を確定した後は、ZERO の中で出し直す経路がない。画面は「ZERO の外で控える」と伝えるだけで、医師が出し直しの文を読み流す、または控えた紙をなくす。処方の HZ-137・142 と同じ型。
- 害：正しい患者の次の受診で、必要な検査が漏れる。
- 対策：「取り違え」の取消で出し直しの文を、ダイアログと取消の後の知らせの両方に残す。
- 確かめている試験：検査画面 `取消_区分と理由が揃うまで押せない。…「取り違え」のときだけ出し直しの文を出す。取消の後の知らせにも残る`
- まだ確かめていないこと：残る危険。ZERO の中で次の受診に向けて指示を出す経路（受付のない日に指示を出す、など）は作っていない。作るかは設計メモ 17節の LU-U8 として PM が記録して決める。栄養指導の依頼の同じ型は HZ-534。

### HZ-510 別の患者・別の受付の画面で栄養指導の依頼を入れる・確定する・取り消す・受け付ける、または送り直しで別の依頼を取り消した・受け付けたと思い込む

- 起こりうること：医師が、開いたままの P1' の画面や古いタブ、同じ患者の別の受付の画面で、P1 の依頼を作る・保存する・確定する・破棄する・取り消す。管理栄養士が一覧から開いた後に別の患者の画面で受け付ける。画面が `requestId` を作り直さず、P1 の依頼 A の取消・受け付けと同じ識別子で P2 の依頼 B に届き、A の結果が 200 で返って B が残る。
- 害：別人に栄養指導が依頼される・行われる。取り消したつもりの依頼が管理栄養士の一覧に残る。受け付けたつもりの依頼が誰にも受け付けられないまま残る。
- 対策：共通の【患者の照合】（6.1節）。受付をパスに持つ作成は受付の患者を正とし、依頼をパスに持つ保存・確定・破棄・取消は本文の `patientId`・`encounterId` の両方を依頼の行と照らす。受け付けは本文の `patientId` を依頼の患者と照らす。違えば 409 `nutrition-request-context-mismatch` で何も書かず、拒否の記録と監査（denied）に残す。依頼を開く読みは応答の先頭に `patientId`・`encounterId` を置く（7.6節）。作成・取消・受け付けの冪等キーは、前の行の対象・患者（・版）が今回と同じときだけ 200、1つでも違えば 409 `request-id-reused`（6.7・6.9節）。DB は版・取消・受け付けを依頼の患者への複合の外部キーで縛る（5.5節）。
- 確かめている試験：依頼受入 `NR_H2_a_body_that_names_another_patient_or_encounter_is_409_context_mismatch_and_nothing_is_written`・`NR_H2_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_gets_the_request`・`NR8_create_and_finalize_with_the_same_request_give_one_result_and_the_same_request_for_another_patient_is_409_request_id_reused`・`NR8_cancel_is_for_the_author_only_with_the_current_version_and_the_same_request_for_another_request_or_version_is_409_request_id_reused_and_cancels_nothing`・`ISO_another_clinics_staff_cannot_read_create_save_finalize_cancel_accept_or_open_and_the_answer_equals_that_of_a_nonexistent_id`／依頼一覧 `NR4_opening_a_request_puts_the_patient_and_encounter_first_so_the_screen_can_check_the_open_patient`・`NR4_accepting_with_another_patient_or_a_wrong_version_is_refused_and_nothing_is_written`・`NR6_accepting_twice_with_the_same_request_is_200_with_one_row_and_another_dietitian_or_another_request_gets_already_accepted_or_request_id_reused`／依頼DB `NR1_an_acceptance_is_accepted_for_the_same_patients_finalized_version_and_refused_for_another_patients_version_or_another_requests_version_or_a_missing_key_column`・`NR1_a_version_refuses_text_over_1000_characters_another_patient_and_a_finalizer_who_is_not_the_author`／依頼順番 `ORDER_nutrition_requests_never_cross_patients_finalized_versions_never_change_and_finished_encounters_have_no_open_drafts_in_any_order`（種 537・5371・53711。I1・I2・I5）
- 対策（画面。#752、設計メモ 14.4〜14.6）：依頼は、開いている患者の切り替えの共通の仕組みを通して開き、応答の `patientId`・`nutritionRequestId` を開いている患者・開いた依頼と照らす。引き受け・取消の確かめは、患者を開いた画面からだけ行い、送る患者は開いている患者。遅れて届いた引き受け・取消の確かめの応答を、後で開いた別の依頼に当てない（場面は HZ-007）。医師の面は、一覧の応答の先頭の `encounterId`・`patientId` を開いた受付・患者と照らし、照らさなかった応答の値を取消に使わない。
- 確かめている試験（画面。#752）：依頼画面「V-21(a)」〜「V-21(g)」・「V-24（開いた直後）…続けて Enter を押しても引き受けない」・「409 context-mismatch：…」、医師の面「V-31(a)」〜「V-31(d)」と「REQ-412-3・HZ-510 照合の 409（nutrition-request-context-mismatch）を受けたら止まる」の組、医師の面（開発）「REQ-412-1・HZ-510 下書きの保存・破棄」の組。
- まだ確かめていないこと：残る危険：引き受けは確かめの窓を出さず1回で送り、取り消せない（14.5。誤って引き受けても、依頼は記録が確定するまで一覧に残り、別の管理栄養士も記録できる）。

### HZ-511 依頼が下書きのまま記録が確定され、「診察終了」の受付から栄養指導が漏れる

- 起こりうること：医師が依頼を下書きのまま、記録を確定して受付を「診察終了」にする。画面（#752）では、下書きにもなっていない入力（書いた直後、下書きの作成の失敗の後、文字数の超過）があるまま記録を確定する。サーバーに下書きがないので 409 では止まらず、医師は依頼を出したつもりでいる。
- 害：依頼が確定されず、管理栄養士の一覧に出ない。患者は栄養指導を受けずに帰る。
- 対策：記録の確定の口 `IEncounterOpenOrderDrafts` が依頼の下書きも返し、Records は 409 `open-order-drafts` で止める（中身は返さない。4.2・6.5節）。作成と記録の確定は同じ受付の行をロックし、「診察終了」の後の作成は 409 `encounter-examination-finished`。生きている依頼がある受付は取り消せない（409 `encounter-has-records`）。
- 対策（画面。#752、設計メモ 14.6 の「保存できていない入力がある確定」）：下書きにもなっていない入力があるうちは、記録を確定させない。タブに「依頼（保存していない入力あり）」、確定の帯に理由と［依頼の面を開く］を出す。依頼の面が照合の 409 で止まったときも確定させない。欄を離れたときにも保存する。書いているあいだに別の画面で記録が確定されたら、入力を読める形で残す。
- 確かめている試験：依頼受入 `NR_H1_a_request_draft_blocks_the_record_finalize_and_finishes_only_after_it_is_settled_and_a_finished_encounter_takes_no_new_request`・`NR_an_encounter_with_a_live_request_cannot_be_cancelled_until_the_request_is_discarded_or_cancelled`／依頼順番 `ORDER_…`（I4）
- まだ確かめていないこと：他の医師の下書きで記録が確定できないときの扱いは、処方・検査の指示と同じ（HZ-504）。画面（#752）：409 の `kinds` で文を決め、確定の帯に依頼の下書きの件数を出す（設計メモ 14.6）。確かめている試験：医師の面「帯は止まる理由を1文にまとめ…」・「依頼だけに下書きがあるときは…」・「記録の確定の 409 open-order-drafts は、kinds（…）で文を分け、原因でない種類を案内しない」。帯の高さが変わらないこと（V-28）は、自動の試験でなく撮影の見比べで確かめた（依頼の保存していない入力だけがあるときは、通し試験「REQ-412-1・HZ-511：依頼の保存に失敗したまま…」が確かめる）。下書きにもなっていない入力：依頼未保存＝`web/src/nutritionRequests/nutritionUnsaved.exam.test.tsx`「REQ-412-1・HZ-511 保存できていない依頼の入力があるうちは、記録を確定できない」の組（入力の直後・作成の失敗・1001文字・照合の 409・記録の保存を待つあいだ）、医師の面（開発）「HZ-511 書いているあいだに別の画面で記録が確定された…」、`web/e2e/nutrition-request-states.e2e.ts`「REQ-412-1・HZ-511：…」。残る危険：止めるのは、その入力がある画面だけ。同じ受付を開いた別の画面・別の端末からの確定は止まらない（書いていた画面には入力が残り、保存できなかったことが出る）。

### HZ-512 管理栄養士が依頼に気づかない（一覧から依頼が消える）、2人が同じ依頼を受け付ける、取り消した依頼を受け付ける

- 起こりうること：確定した依頼が、前の日の依頼・日付を変えた一覧・取消と受け付けの競合で管理栄養士の一覧から消える。2人の管理栄養士が同時に受け付けて二重に指導する。医師が取り消した依頼を管理栄養士が受け付けて指導する。受け付けた後に取り消された依頼に、受け付けた管理栄養士が気づかない。
- 害：栄養指導が行われない、二重に行われる、取り消した（別の患者に出した）依頼の指導が行われる。
- 対策：一覧は、取消も受け付けもしていない確定済みの依頼を日付によらず出し、その日に受け付けた依頼は取消していても「取消」の印つきで出す（受け付けと取消の時刻の前後では決めない。6.8 の2）。受け付けと取消は依頼の受付の行のロックで順に並べ、ロックの下で `requestId` → 取消・版 → 受け付け済みの順に確かめる（6.9節）。受け付けは依頼ごとに1行（主キー）。予約と依頼は別の行のまま返す（6.8 の5）。
- 確かめている試験：依頼一覧 `NR3_the_worklist_shows_nutrition_appointments_and_unaccepted_requests_side_by_side_with_patient_physician_content_and_encounter_status`・`NR3_accepting_records_the_dietitian_and_time_and_an_accepted_request_without_a_record_stays_for_any_day_like_an_unaccepted_one`（#538 で、受け付けた依頼も記録まで後の日に残す形に直した）・`NR3_a_request_without_an_encounter_that_day_shows_no_encounter_and_a_cancelled_unaccepted_request_leaves_the_list`・`NR6_two_dietitians_accepting_at_the_same_time_leave_exactly_one_acceptance_and_the_same_request_sent_twice_at_once_gives_200_twice`・`NR6_cancel_before_accept_refuses_the_accept_and_cancel_after_accept_is_allowed_and_shown_as_cancelled_on_the_list`・`NR6_a_cancel_and_an_accept_sent_at_the_same_time_never_leave_a_request_that_is_cancelled_and_accepted_but_missing_from_the_list`／依頼DB `NR1_a_second_acceptance_for_the_same_request_is_refused_by_the_primary_key_and_the_same_request_id_by_the_same_staff_is_refused_by_the_unique_key`／依頼順番 `ORDER_…`（I5・I6）
- #538（`nutrition-records.md` 6.8、ADR-0053 の決定5）で一覧の閉じ方を置き換えた：受け付けた依頼は、生きている確定した栄養指導の記録が結び付くまで日付によらず出し（下書きだけなら「記録中」）、受け付けた後に取消した依頼は、管理栄養士が取消を確かめるまで日付によらず「取消」で出す。その日に確定した記録のある依頼もその日の一覧に出す。行に `record`（`none`・`drafting`・`finalized`）と `cancellationAcknowledgement` を足した。確かめている試験：`Issue538NutritionRequestLinkTests` の `NG9_an_accepted_request_without_a_finalized_record_stays_on_later_days_shows_drafting_and_leaves_after_a_finalized_record`・`NG9_a_request_cancelled_after_acceptance_stays_as_cancelled_on_later_days_until_a_dietitian_acknowledges_it`、栄養日付 `NG9_HZ512_a_request_finalized_on_another_day_than_its_acceptance_is_on_the_list_of_both_days_and_of_no_other_day`・`NG9_a_correction_finalized_on_a_later_day_brings_the_request_back_only_to_the_list_of_that_day`（受け付けた日と確定した日が違う依頼が、確定した日の一覧に出る。#929）。#537 の臨床安全の推奨4（受け付けた後に取り消された依頼の扱い）は、この取消の確かめで扱った。
- 確かめている試験（(e) その日に確定した記録のある依頼。#752）：依頼画面API（略号は「栄養指導の依頼と管理栄養士の一覧の画面（#752）」の節）`Handover_NG9e_a_request_accepted_earlier_shows_on_the_day_its_record_was_finalized_only_and_returns_for_any_day_after_the_record_is_voided`（確定した日と別の日の一覧に出ない。記録を取消すと、どの日の一覧にも戻る）。
- まだ確かめていないこと：一覧の読みが記録のモジュールの読みに失敗したとき（DB の時間切れなど）は一覧全体が出ない（依頼が黙って消える向きではない）が、その応答の試験はない。書く操作（記録の作成・確定・訂正・取消、依頼の取消）で受付の行のロック待ちが時間切れになったときは、503「もう一度操作してください」になり何も書かれない（#1515。EF Core が包んだ失敗の中を共通の処理 `DatabaseFailureExceptionHandler` が見る。栄養障害 `DB503_when_the_encounter_row_stays_locked_…` で確かめた）。受け付けた管理栄養士への、取消の知らせはない（HZ-516）。画面（#752）：開いたままの一覧に、その後に出た依頼が出ず、待っている患者が指導を受けずに帰る。対策（14.3）は、ログインの直後にこの一覧を出すこと、「10:25 時点の内容」の表示、開くたび・ほかの画面から戻ったとき・ブラウザのタブがまた見えたときの読み直し、読めないときに0件と出さないこと（14.8）。確かめている試験：一覧画面「管理栄養士はログインの直後に一覧が出て…」・「V-29 …」の2つ（タブがまた見えたときの読み直しを含む）・「患者の画面から戻ったときに読み直す…」・「REQ-412-2・HZ-512・UI-6-10 空・読めない・読み直しの失敗」の組、`Workspace.issue819.landing.test.tsx`「3.5：管理栄養士 → 栄養指導の一覧（#752）」、医師の面「依頼の一覧を読めないときは「依頼（読めません）」とし、0件と出さない」、依頼の通し「V-23・…」・「V-18…」。残る危険：タブを見える状態で開いたまま席に戻ったときは、［一覧を読み直す］を押すまで新しい依頼が出ない（自動の読み直しは置かない。理由は 14.3）。 医療機関の書き出し・取り込み（#733）：形の版15以下の書き出しには依頼がなく、取り込み先では依頼が0件になる（受け付けていない依頼も消え、栄養指導が行われない）。取り込みは拒まずに入れ、知らせ `orders.nutrition_request_not_in_export` を検査の知らせと別に出す（`tenant-export.md` 20.11。確かめている試験：`Issue733NutritionExportTests.Nutrition_Import_AnOldFormatExportIsReadAsWithoutRequestsAndAnOldFormatExportWithRequestFilesIsRefused`）が、元に依頼があったか・何件かは古い目録から分からないので、知らせは件数なしでいつも出る。運用者が元の環境で受け付けていない依頼を確かめる手順は、M4 の手順書で決める。

### HZ-513 ソフトが依頼の中身に目標・指導の方針を入れる

- 起こりうること：サーバー・画面が依頼の欄に既定の文・候補・目標値（エネルギー量など）を入れる、欠けた欄を補う。
- 害：医師が決めていない目標・方針で栄養指導が行われる（[R-SaMD] F-30 の該当側に入る）。
- 対策：中身は医師の入れた3つの自由記述だけ（4.4節、REQ-412 の4）。作成した直後の下書きは3つとも空。知らない項目（目標値など）・欠けた欄は 400 で、補わない。サーバーは長さ（1000文字）と制御文字（改行・CR・タブだけ通す）を確かめて保存するだけで、版には下書きの文字をそのまま写す。目的のない依頼は確定させない（アプリの 400 `nutrition-request-incomplete` と DB の CHECK）。
- 確かめている試験：依頼受入 `NR2_NR5_physician_writes_purpose_guidance_and_cautions_and_finalizes_and_the_software_fills_nothing_in`・`NR2_text_is_validated_at_the_boundary_length_control_characters_unknown_fields_and_nothing_is_added_by_the_server`／依頼DB `NR1_a_version_with_a_blank_purpose_is_refused_and_a_filled_one_is_accepted`
- 確かめている試験（画面。#752）：医師の面「HZ-513 欄は空で始まり、前の依頼・候補・例文を入れない。ほかの受付の依頼があっても欄に写さない」。
- まだ確かめていないこと：なし。記録のひな形（M3-18、#547）の使える場所は医師の SOAP・栄養指導の記録・予診の聞き取りの3つで、依頼には使わない（`record-templates.md` 3.5）。

### HZ-514 管理栄養士の一覧から、今日の受付のない患者の依頼の中身を、理由なしに・閲覧の記録なしに読む

- 起こりうること：一覧の読み（受付をまたぐ）が、今日の受付のない患者の依頼の中身も返し、理由を選ばせる設定（REQ-702 の2）と閲覧の記録を通らずに中身が読める。`?date=` で過去の日を選ぶと、その日に受付のあった患者の中身が出る。
- 害：診療に関わらない患者の記録が理由なしに読まれ、後から辿れない。
- 対策：依頼の中身は、今日（DB の時刻の Asia/Tokyo の日付。`?date=` によらない）の受付がある患者の行にだけ入れ、その患者ごとに1件の閲覧の記録（`patient.viewed`、対象 `nutrition_worklist`）をコミットしてから返す。ほかの行は中身を `null` にし `contentWithheld` を付ける（6.8 の6）。中身は依頼を開く読みで、ほかの記録の読みと同じく閲覧の監査（今日の受付の有無・理由）を通して見る。決まりにない理由は「理由なし」と同じに扱い、理由を選ばせる設定では 403 `access-reason-required`。
- 確かめている試験：依頼一覧 `NR3_the_worklist_gives_the_content_only_for_patients_with_an_encounter_today_and_records_one_view_per_such_patient_and_none_for_the_others`・`NR7_choosing_a_past_date_does_not_widen_the_content_and_a_cancelled_row_is_decided_the_same_way`・`NR7_with_the_access_reason_setting_the_list_still_opens_and_a_request_of_a_patient_without_an_encounter_today_needs_a_reason_to_open`・`NR_opening_a_request_records_a_view_of_that_patient_and_the_contents_are_not_in_the_logs_or_audit_rows`・`NR3_the_worklist_and_opening_a_request_are_open_to_dietitians_physicians_and_nurses_and_closed_to_clerks_and_admins`
- まだ確かめていないこと：予約だけの行（依頼のない患者）は氏名・年齢・時刻・受付の状態を出し、閲覧の記録は積まない（予約一覧と同じ扱い）。画面で、理由を選ばせる設定でも一覧が開き、行から理由を1回だけ選んで中身が出ることは、依頼画面「V-20（画面の側…）」で確かめている（API の側は偽の応答。実際の設定の API とつないだ通し試験はない）。中身を除いた行を「記載なし」と読む危険は HZ-536。

### 栄養指導の記録（#538）

`docs/specs/nutrition-records.md` 12節の表を、#538 の実装の PR で書いた。(c) は HZ-512 の直しに当て、残りを HZ-515〜519・HZ-530・HZ-531 に振った（HZ-520〜529 は検査結果が使っている）。試験の略号：栄養記録＝`tests/Zero.Api.Tests/Orders/Issue538NutritionRecordAcceptanceTests.cs`、栄養DB＝`Issue538NutritionRecordDatabaseTests.cs`、栄養既読＝`Issue538NutritionReadMarksTests.cs`、栄養結び付け＝`Issue538NutritionRequestLinkTests.cs`、栄養種類＝`Issue538NutritionRecordKindsTests.cs`、栄養順番＝`Issue538NutritionOrderIndependenceTests.cs`（どれも `tests/Zero.Api.Tests/Orders/`）、栄養出入＝`tests/Zero.Api.Tests/TenantExport/Issue538NutritionRecordExportTests.cs`。#929 で足した分：栄養権限＝`Issue929NutritionPermissionMatrixTests.cs`、栄養障害＝`Issue929NutritionDatabaseFailureTests.cs`、栄養日付＝`Issue929NutritionWorklistDayTests.cs`（3つとも `tests/Zero.Api.Tests/Orders/`）、栄養往復変換＝`tests/Zero.Api.Tests/FhirApi/Interchange/Issue929NutritionNotInterchangedTests.cs`。

### HZ-515 別の患者の依頼に栄養指導の記録を結び付ける・別の患者の受付に書く

- 起こりうること：管理栄養士が P1 の画面を開いたまま、一覧から P1' の依頼を選ぶ。P1' の受付に P1 の指導を書く。
- 害：別人の記録として残り、依頼した医師が別の患者の指導を読む。
- 対策：作成は、パスの受付と依頼の受付の行を EncounterId の順にロックし、ロックの下で依頼を読み直して、依頼の患者と受付の患者を照らす（409 `nutrition-request-patient-mismatch`。何も書かず、拒否を記録する。6.0・6.1）。保存・確定・訂正・取消・破棄・既読・取消の確かめは本文の患者（と受付）を照らす。結び付けは後から変えない。書き出し・取り込みは依頼の患者と記録の患者を照らす（`orders.nutrition_record_request_patient_mismatch`）。結び付けられる依頼の一覧は、患者の条件を SQL に入れる。
- 確かめている試験：栄養記録 `NG5_linking_a_record_on_P1s_encounter_to_P1primes_accepted_request_is_409_patient_mismatch_writes_nothing_and_is_recorded_as_a_denial`・`NG5_save_finalize_correct_void_discard_read_and_void_ack_with_another_patient_or_encounter_are_409_and_write_nothing`・`NG5_HZ010_linkable_requests_of_P1_return_only_P1s_accepted_uncancelled_requests_and_nothing_of_P1prime`／栄養順番 `NG15_…`／栄養出入 `NG14_import_refuses_each_tamper_for_the_intended_rule_and_writes_nothing` の `a1_record_moved_to_another_patient_while_the_request_stays`（依頼をそのままに記録だけを別の患者へ移した書き出しを `orders.nutrition_record_request_patient_mismatch` で拒み、何も書かない）・`a2_…`（書き出しにない依頼を指す記録）
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導始め「NG-U2・HZ-532 依頼が2件ある患者で…」（選んだ依頼・受付・開いている患者を送る）・「NG-U1・HZ-010（結び付けられる依頼の読み）…」・「NG-U1・HZ-007（作成）…」・「HZ-007 書き始めの 409 %s では…」の組（`record-context-mismatch`・`nutrition-request-patient-mismatch`）、指導記録「患者を切り替えながら、書き始める・書く・保存・確定・取消を乱数の順で…」（種1126）、指導の通し「HZ-010・HZ-007…」
- まだ確かめていないこと：DB では患者の一致を守らない（モジュールをまたぐため。3.2 の B）。画面の側の照合（HZ-006・007・008）は、一覧から依頼を開く所までを #752 で確かめ（V-21。HZ-510）、記録を書く面は #1126 の画面の試験（上）で確かめた。同じ患者の別の依頼に結び付ける誤りは、患者の照合では止まらない（HZ-532）。

### HZ-516 取消した依頼の中身で指導・記録する

- 起こりうること：受け付けた後に医師が依頼を取消した（別の患者に出した）のに、管理栄養士が覚えていた中身で後日指導する。画面（#752）では、次の3つの場面でも起こる。
  - 開いたままの一覧・依頼を最新と読む。本日の受付がある患者は一覧の行で目的・注意点まで読めるので、依頼を開かずに指導を始める。
  - 予約の行の「この一覧に依頼 N件」に取消した依頼が数えられ、取消した依頼しかない患者に有効な依頼があると読む。［予約］で絞ると、取消の行は見えない。
  - 別の管理栄養士が取消を確かめ、引き受けた本人の一覧から、知らせなしに「取消」の行が消える。
- 害：別の患者のための指導が行われる。
- 対策：取消した依頼には結び付けられない（409 `nutrition-request-cancelled`）。受け付けた後の取消は、管理栄養士が確かめる（`orders.nutrition_request_cancellation_ack`）まで日付によらず一覧に「取消」で残る（6.8 の (d)）。生きた記録のある依頼は取消せない（409 `nutrition-request-has-records`。3.4）。依頼を開くと `cancelled` が真。
- 対策（画面。#752、`lab-orders-and-nutrition-requests.md` 14.3・14.5・14.6）：
  - 取消した依頼は、一覧の行に内容を出さず（応答からも除く。7.6）「この依頼で指導しないでください」と出し、依頼の画面では内容を畳んで注意を先頭に出し、［依頼を引き受ける］を出さない。
  - 時点の表示と、開くたび・タブがまた見えたときの読み直し。取消の後の引き受けは 409 `nutrition-request-not-current` で止まり、読み直して取消の形にする。
  - 予約の行は、有効な依頼と取消した依頼を分けて数え、取消だけの患者には「この一覧に依頼なし」「取消した依頼 1件」の2段で出す。絞り込みで変えない。
  - 取消の確かめはどの管理栄養士でもできる形のままにし、確かめの窓を出す。引き受けたのが別の職員なら、窓に「取消をその職員に伝えてから記録してください」と出す。確かめた人と日時を、行と依頼の画面に、サーバーの応答の値（`ackedBy`・`ackedAt`）で出す。
  - 医師の取消の窓と取消の後の知らせに、引き受けた管理栄養士へ直接伝えるよう出す。
- 確かめている試験：栄養記録 `NG6_cancelled_unaccepted_draft_only_and_later_requests_are_409_and_write_nothing`／栄養結び付け `NG7_a_request_with_a_live_draft_or_finalized_record_cannot_be_cancelled_and_can_after_discard_and_void`・`NG7_a_record_creation_and_a_request_cancellation_sent_together_…`・`NG9_a_request_cancelled_after_acceptance_stays_as_cancelled_on_later_days_until_a_dietitian_acknowledges_it`／栄養出入 `NG14_import_refuses_a_record_of_an_earlier_day_than_its_requests_encounter_and_accepts_the_opposite_order`（依頼の受付の診療日が、結び付いた記録の受付の診療日より後の書き出しを `orders.nutrition_record_before_request` で拒む。依頼を出した日時は比べないので、前の日の受付に後から出した依頼はこの規則では止まらない。#929）
- 確かめている試験（画面と API の変更。#752）：依頼画面「V-25 引き受けた後に取消…」・「V-32・V-24…」・「V-33 …」・「読み直しの失敗：前の内容は残すが、［依頼を引き受ける］を押せなくする…」、一覧画面「REQ-412-2・HZ-516 V-30 …」の組・「HZ-516 取消した依頼の行は、応答に中身があっても出さず…」、依頼画面API `NR11_acknowledging_a_cancellation_that_a_colleague_already_acknowledged_returns_the_colleague_and_the_colleagues_time`・`NR10_NR13_the_worklist_and_the_opened_request_tell_who_cancelled_when_and_why_kind_but_not_the_reason_and_the_worklist_drops_the_content_of_a_cancelled_row`、医師の面「引き受け済みの依頼を取消す（…）：引き受けた管理栄養士に直接伝える文を窓と取消の後の知らせの両方に出し…」、医師の面（開発）「結果が分からないまま閉じた取消が終わっていたら、引き受けた管理栄養士に直接伝える文と出し直しの文を出し…」・「窓を開いている間に引き受けられていた依頼を取消したら…」、`web/e2e/nutrition-request-states.e2e.ts`「HZ-516（取消の後の知らせ）…」の2つ（低い画面でも、直接伝える文が読める）、時系列画面「HZ-516・HZ-535 取消した依頼は中身を畳み…」。
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導始め「NG-U6・M3-09 取消した依頼（確かめ待ち・確かめ済み）・引き受けていない依頼の画面には…」・「NG-U6・HZ-516 書き始める前の画面を開いている間に依頼が取消されたら…」・「NG-U8・HZ-532（%s…）…」の組（取消した依頼の中身を出さない）、指導診察「NG-U6・HZ-516（札。%s）…」の組・「NG-U6・HZ-516（409 nutrition-request-has-records）…」、指導の通し「NG-U6・HZ-516：書きかけがある間…」、指導画面API `NG18_other_requests_count_the_unaccepted_and_the_cancelled_ones_by_their_own_conditions_without_ids_or_content`
- まだ確かめていないこと：
  - 残る危険：ほかの受付で出した依頼を取消す間に引き受けられると、取消の後はその依頼が医師の面から消えるので、引き受けた人を知らせに出せない（管理栄養士の一覧には「取消」が残る）。
  - 残る危険：この受付の依頼でも、窓を開いている間に引き受けられ、取消の後の読み直しに失敗すると、引き受けた人を知らせに出せない（管理栄養士の一覧には「取消」が残る。取消の応答に引き受けた人を返せば両方なくなる。後の変更で行う）。
  - 残る危険：「依頼なし」で記録を書けば止まらない。
  - 残る危険：引き受けた後に開いたままの依頼の画面・一覧では、取消に気づかない。サーバーが止めるのは、引き受けと、記録を依頼に結び付けるときだけで、指導そのものは止まらない。
  - 残る危険：予約の行の2段目（取消した依頼の件数）を読まない。
  - 残る危険：別の管理栄養士が、引き受けた本人に伝えないまま取消を確かめると、前の日までに引き受けた依頼は本人の一覧からその場で消え、気づく手がかりがない（確かめた人と日時が一覧に残るのは、今日引き受けた依頼の、今日のあいだだけ）。

### HZ-517 依頼した医師が、栄養指導の記録の確定・訂正・取消に気づかない

- 起こりうること：確定しても医師の画面に出ない。訂正された版を読まない。読んだ記録が取消されたのに、その内容で次の方針を決める。
- 害：指導の結果が診療に反映されない。誤った記録に基づく判断。
- 対策：版を指す既読（`records.nutrition_record_read`。3.5）。未読は依頼した医師だけに出し、訂正で「訂正あり（未読）」、読んだ記録の取消は確かめる（`records.nutrition_record_void_ack`）まで「取消（未確かめ）」。3つの状態を、医師の未読の一覧（NU1。`GET /api/nutrition-records/unread`）・診察画面の依頼の札・参照の「栄養指導」のタブ・記録を読む画面（NV）に、同じ文字で出す（#1126。依頼の一覧の `records.finalized` は取消した記録を含まないので、`records.voided` で返す）。左の列に件数をいつも出し、［読んだ］は今の版の中身を開いた表示でだけ押せる。読む間に訂正されたら 409 `version-not-latest` で止め、自動で送り直さない。既読は依頼した医師だけ（403 と DB の外部キー）。
- 確かめている試験：栄養既読 `NG8_a_finalized_record_is_unread_only_for_the_requesting_physician_then_read_then_unread_corrected_after_a_correction_then_read_again`・`NG8_a_record_voided_after_reading_is_voided_unacknowledged_until_acknowledged_and_one_voided_before_reading_never_appears`・`NG8_a_physician_who_did_not_request_cannot_mark_read_or_acknowledge_and_no_row_is_added`／栄養DB `NG1_a_read_row_is_only_for_the_requesting_physician_…`・`NG1_a_void_acknowledgement_is_only_for_a_voided_record_and_only_by_the_requesting_physician`／依頼画面API `Handover_NG9e_…`（記録を取消すと、依頼が管理栄養士の一覧に「記録がまだ」で戻る。HZ-512）
- まだ確かめていないこと：依頼した医師が不在だと誰の未読にもならない（14節の2）。読む前に取消された記録（`voided`）は知らせを出さない。依頼していない医師・看護師が読んだ記録の取消は誰にも知らされない。未読の一覧が上限（100件）を超えたときは `truncated` だけを返す。残る危険（画面。#1126）：診察画面の札と参照のタブは自動で読み直さないので、開いている間の訂正・取消は［読み直す］か［読んだ］を押すまで出ない（時点を出す。左の列の件数だけは60秒ごとに変わる）。未読の一覧は先頭の100件だけで、101件目から後の取消（未確かめ）は一覧に出ない（札とタブには出る）。
- 確かめている試験（画面。#1126）：指導読み「NG-U9（NU1）…」・「NG-U9（NV の未読）…」・「NG-U9・NG-U2（NV の訂正あり）…」・「NG-U9・HZ-517（409 version-not-latest）…」・「［読んだ］を押す間に取消されたら…」・「NG-U9・NG-U10・HZ-517（NV の取消（未確かめ））…」・「左の列の件数は…」、指導診察「NG-U9・HZ-517（X の札。…）…」の組・「NG-U9（タブの名前・組・並び）…」・「NG-U9・HZ-517（参照のタブの 409 version-not-latest）…」・「HZ-517 前の受付の依頼の記録が…」、指導の通し「NG-U15・NG-U9…」、指導配置「V-43…」・「V-44・V-45…」、指導画面API `NG21_the_timeline_tells_the_requesting_physician_all_five_states_like_the_version_list_and_tells_nobody_else`・`NG22_a_record_voided_after_reading_stays_visible_on_the_request_until_acknowledged_and_even_after_the_request_itself_is_cancelled`・`NG22_a_record_voided_before_reading_is_voided_and_a_request_with_another_record_splits_finalized_and_voided_newest_voiding_first`・`NG22_NG21_an_unacknowledged_voiding_of_an_earlier_encounters_request_is_on_the_card_or_at_least_in_the_timeline`
- 左の列（#1365。`experience-design.md` 3.3.1）：業務の組と患者の組を別々に送る形にし、来たことに気づくべき件数を前に出した結果、［栄養指導の記録・未読］は前より下になった。残る危険：医師が患者を開いている間、1366×768 と 1366×660 では、列を送らないとこの項目（件数）が見えない（前は上から2番目で、いつも見えた。3.3.1 の「残る限界」の手元の実測で、見えないこと自体を確かめる試験はない）。開いている患者の分は、診察画面の依頼の札と参照の「栄養指導」のタブ（上の「指導診察」の試験）で気づける。ほかの患者の分は、列を送るまで気づけない。列を送れば項目を押して画面を開けることは、`web/e2e/nav-columns.e2e.ts` の「#1365 受入条件2・UI-7-2：…」（医師・1366×660）で確かめている。

### HZ-518 職種と記録の種類を取り違える

- 起こりうること：管理栄養士が医師の SOAP を書く・確定する。医師が栄養指導の記録を書く。
- 害：誰が書いた記録か（REQ-320 の真正性）が崩れる。
- 対策：種類ごとの API と入口の操作（`record.nutrition.write`。3.3）。記録の種類が API と違えば 404（存在しない ID と同じ本文）。取り込みでは、時点の職種を種類ごとに確かめる（栄養指導は `record.nutrition.write`）。
- 確かめている試験：栄養記録 `NG4_a_dietitian_cannot_create_save_finalize_correct_void_or_discard_a_physician_soap_and_each_refusal_is_recorded`・`NG4_a_physician_record_id_on_the_nutrition_api_and_a_nutrition_record_id_on_the_physician_api_are_404_with_the_same_body_as_a_missing_id`・`NG4_physicians_nurses_clerks_and_admins_cannot_call_the_nutrition_record_write_apis`／栄養出入 `NG14_import_refuses_each_tamper_for_the_intended_rule_and_writes_nothing` の `r1_…`（管理栄養士の職種を持っていない時点の下書きの破棄）・`r2_…`（同じく依頼の取消の確かめ）を `role.not_held_at_time` で拒む、`v3_…`（医師の SOAP に指導の時間・形が入った書き出し）を拒む／栄養権限 `NG4_HZ518_the_routes_that_ask_for_the_nutrition_record_operations_are_exactly_the_ones_in_the_matrix`（栄養指導の記録の操作だけを求める口と、道の名前が栄養指導の記録の口であるもの16が、アプリの登録と一致する。ほかの操作と並べて求める定型文の口は含まない）・`NG4_HZ518_no_combination_of_roles_without_the_operation_reaches_a_nutrition_record_route_under_any_state_of_the_permission_settings`（管理栄養士を含まない16通りの職種の組が、書く操作を求める9つの口をすべて入口の認可の 403 で断られる。見る操作を求める7つの口で入口で断られるのは、医師も看護師も含まない4通りの組だけで、医師か看護師を含む12通りは入口を通る（読みの5つは 200。既読・取消の確かめの2つは、依頼した医師でないので記録の側で断る）。権限の設定の3つの状態のどれでも同じで、何も書かれない）・`NG4_no_permission_setting_can_widen_the_nutrition_record_operations`
- 確かめている試験（画面。#1126）：指導読み「NG-U11 栄養指導を書く入口は管理栄養士だけ…」・「NG-U11（NV の中）…」・「NG-U11（N の中）…」、指導診察「NG-U11・前書きの8（参照のタブ）…」、指導の通し「権限（実物の API と画面）…」
- まだ確かめていないこと：1人が医師と管理栄養士の職種を両方持つと両方書ける（REQ-701 の4）。取り込みの時点の職種の細工は、下書きの破棄と取消の確かめの2つだけで、栄養指導の記録の作成・確定・取消の時点の職種は細工で確かめていない。

### HZ-519 栄養指導の記録が医師の SOAP として扱われる

- 起こりうること：管理栄養士の確定で受付が「診察終了」に進む。会計連携の「確定した記録」に数えられる。医師の受付の記録の一覧・書き直しの元・追記の元・往復変換に SOAP として出る。
- 害：診察前に受付が進み、医師の記録が漏れる。会計が医師の診察なしに送られる。
- 対策：種類で分ける場所の表（4.3）：確定は受付を進めない、医師の一覧・書き直しの元・追記の元から外す、受付の取消は止める（`encounter-has-records`）、会計連携の確定した記録に数えない。DB の種類の一覧と表を照らす試験。
- 確かめている試験：栄養種類 `NG12_…`（5件）／栄養記録 `NG2_finalizing_a_nutrition_record_on_an_examination_finished_encounter_leaves_the_encounter_status_as_it_is`／栄養往復変換 `NG12_HZ519_the_fhir_export_carries_the_physicians_soap_only_and_no_trace_of_a_finalized_corrected_voided_or_draft_nutrition_record`（FHIR の書き出しに、栄養指導の記録の ID・文字が、確定・訂正・取消・下書きのどれも出ない）
- 対策（#543、新しい読みの口。`billing-medical-data.md` 12.5、`nutrition-records.md` 4.3 の表に行を足した）：会計連携が読む `INutritionRecordFacts.ListForBillingAsync`（送る栄養指導の明細）と `GetEncounterFactsManyAsync`（印の栄養指導の部分）は、記録の種類が栄養指導のものだけを読み、医師の記録（確定した SOAP）は栄養指導の明細・下見・印の比べに混ざらない。医師の記録は従来どおり `IEncounterRecordFacts` で「確定した記録」に数え、栄養指導の記録は数えない（LN-14）。
- 確かめている試験（#543）：`LN04_R9_finalized_live_nutrition_records_are_sent_as_their_current_version_with_only_the_facts_and_voided_ones_and_the_physicians_record_are_not`・`LN04_the_preview_shows_only_the_facts_of_the_nutrition_records_and_not_their_content_nor_the_physicians_record_and_writes_and_asks_nothing`（医師の記録の版が明細・下見に出ない）、`LN06_a_new_finalized_nutrition_record_a_correction_or_a_voiding_after_sending_marks_nutrition_and_not_records`（栄養指導の変化は `nutrition` だけを出し `records` を出さない）、`LN14_a_nutrition_only_encounter_without_a_physician_record_is_still_409_no_finalized_record_and_the_dietitians_finalize_does_not_move_the_encounter`
- 壊して確かめた（PR #939）：`ListForBillingAsync` から種類の絞り（`RecordType == NutritionGuidance`）を外すと、医師の記録（時間・形を持たない）を栄養指導として読もうとして 500 になり、`Issue543NutritionSendTests` の9件のうち8件（LN-04 の4件・LN-05 の4件）が落ちる。落ちる理由は「時間・形のない確定した版」の止めで、医師の記録の値が明細に出ることを確かめる形ではない。`GetEncounterFactsManyAsync` から種類の絞りを外すと、医師の記録の版が栄養指導の今の集まりに入り、送った直後に `nutrition` の印が出て、`Issue543*` の91件のうち26件（`LN06_a_new_finalized_nutrition_record_…`「送った直後：印が出ないはずが [nutrition]」、LN-07・LN-08・LN-13 など）が落ちる。
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導診察「栄養指導の記録と処方：残っている種類をすべて並べ…」・「栄養指導の記録だけ：医師に確かめさせる文を出さない…」・「医師の記録だけ：栄養指導の記録があると出さず…」・「知らない種類：黙って落とさず「ほかの記録」と出し…」（受付の取消が残っている記録で止まったときに、栄養指導の記録を医師の記録と分けて出す）、受付一覧 `web/src/reception/reception.test.tsx`「HZ-605（…）：問診が残っている受付（%j）の 409 は…」の組のうち、栄養指導の記録を含む2例（問診も残っているときも、栄養指導の記録を医師に頼ませない）、指導画面API `NG20_the_cancellation_of_an_encounter_names_the_nutrition_record_apart_from_the_physicians_record`・`NG20_every_record_type_and_a_type_added_later_is_counted_by_exactly_one_kind`
- まだ確かめていないこと：表にない場所が後から足されたとき（#543 の2つの読みの後の、さらに新しい読みの口）。往復変換（FHIR）が栄養指導の記録を出さないことは上の栄養往復変換で確かめたが、記録を書き出しに出す版ができたら（今は医師の SOAP だけ）見直す。
- 記録の版の印刷（#550 の D・E1）：紙にした栄養指導の記録を、受け取った人が医師の診察の記録と読む。対策（`documents.md` 7.4.3・20.11）：記録の種類と、書いた職員の職種を、すべてのページの頭の題に刷る（1枚目だけだと、2枚目が医師の記録に見える）。確かめている試験：RecordPrint `DOC28_HZ519_every_page_of_a_three_page_record_has_the_kind_with_the_profession_the_patient_the_version_the_state_the_number_the_time_and_the_page`（医師の記録・追記・栄養指導の記録の3種類）・`DOC28_an_addendum_says_the_date_and_version_of_the_original_and_a_guidance_says_the_minutes_and_the_form_of_that_version`。画面：窓の対象にも紙と同じ「栄養指導の記録（管理栄養士）」を出す。`web/e2e/record-version-print.e2e.ts`「DOC-V21（紙。診察の記録と栄養指導の記録の第1版だけ）…」（本物のブラウザの紙の全ページの頭に、種類と職種が出る）。4欄のほかに紙に刷られる中身（指導の時間・形、追記した元の記録の版）も、刷る前に窓で見せる：`web/src/records/recordPrint.test.tsx`「documents.md 7.4.3・20.11：4欄のほかに紙に刷られる中身も、刷る前に窓で見える」の3件。

### HZ-530 ソフトが栄養指導の記録の中身を作る

- 起こりうること：作成の時点で欄に方針・献立の文が入る、時間・形に既定が入る、依頼の中身が写る。
- 害：管理栄養士が決めていない内容が確定する（[R-SaMD] F-30 の該当側）。
- 対策：作成した下書きは4欄が空、時間・形は NULL（4.4）。確定は時間・形が欠ければ 400 `nutrition-record-incomplete`。
- 確かめている試験：栄養記録 `NG11_S4_a_new_draft_is_empty_with_no_minutes_or_form_and_nothing_of_the_request_is_copied_into_it`・`NG11_unknown_fields_out_of_range_minutes_unknown_forms_and_a_finalize_without_minutes_or_form_are_refused`
- まだ確かめていないこと：記録のひな形（M3-18、#547）は、本人が選んで入れた文だけが入る形にした（`record-templates.md` 3.5、HZ-172・HZ-174）。栄養指導の記録の画面（#1126）では、4欄・時間・形が空で始まり、依頼・前回・値を欄へ写す操作を置かない（指導記録「NG-U3・CASE-01-S4 …」・「NG-U3（「依頼なし」の下書きの分）…」）。テンプレートの呼び出し（#1126）も、選んだ文だけが入り、時間・形には触れない（指導記録「NG-U4（S・P に文のあるテンプレート。…」・`web/src/nutritionRecords/nutritionTemplate.test.tsx`「窓に、開いている患者・受付・栄養指導の欄の名前が出る。選ばなかった文は入らず…」）。

### HZ-531 書き手の管理栄養士が不在で、依頼を取消せない・別の患者に書いた栄養指導の記録を取消せない

- 起こりうること：生きた記録のある依頼は取消せず、書き手が不在だと閉じない。同じ不在で、別の患者（P1'）の受付に書いた記録も取消せない。
- 起こりうること（書きかけがある間。#1126）：医師が依頼の取り違えに気づいても取消せず、管理栄養士の画面にも何も出ない。直接伝えなければ、別の患者向けの目的・注意点のまま指導を続けて確定できる（サーバーは止めない）。
- 害：誤った依頼が依頼の一覧に残る。P1' の時系列に有効な栄養指導の記録として残り、次回に読まれる。P1' の受付も取り消せない（HZ-124 の栄養指導の記録の版）。
- 対策：不在そのものにはない（記録の取消は書き手だけ。ADR-0037）。画面（#1126）：医師の札と 409 の文に、書いた管理栄養士の名前と、直接伝えて破棄か取消をしてもらうこと、正しい指導なら依頼を残すことを出す。取消・破棄の後の知らせは、残っている記録に合わせる。受付の取消が止まったときは、問診が一緒に残っているときも、書いた管理栄養士に頼むことを医事職員に出す（文は `web/src/reception/remainingRecords.ts` の1か所で作る）。
- 確かめている試験：指導診察「NG-U6・HZ-516（札。…）…」の組・「NG-U6・HZ-516（409 nutrition-request-has-records）…」、指導記録「NG-U18・HZ-531（…）…」の組、指導の通し「NG-U6・HZ-516：書きかけがある間…」、受付一覧 `web/src/reception/reception.test.tsx`「HZ-605（…）：問診が残っている受付（%j）の 409 は…」の組のうち、栄養指導の記録を含む2例
- まだ確かめていないこと：残る危険：書きかけがある間、医師が直接伝えなければ指導は止まらない。書き手以外に取消を広げる対策は、HZ-124 と一緒に本番の前に決める（RC メモ 15節の3 の見直す条件に足す）。依頼した医師の側の不在で依頼を取消せないことは HZ-533。

### 栄養指導の依頼と管理栄養士の一覧の画面（#752）

`docs/specs/lab-orders-and-nutrition-requests.md` 14.14 の案と、PR #1044 の臨床安全のレビューの必須 M1・M2・推奨 R2 を、画面の設計の PR #1044 で書いた。画面は #752 の実装のPRで作り、「確かめている試験」に名前を入れた。V-・NR- の番号は同メモ 14.11・11.1。試験の略号（HZ-001・007・010・510〜516・533〜536 で使う）：依頼画面API＝`tests/Zero.Api.Tests/Orders/Issue752NutritionScreenApiTests.cs`、一覧画面＝`web/src/nutritionRequests/nutritionList.acceptance.test.tsx`、依頼画面＝同じフォルダの `nutritionDetail.acceptance.test.tsx`、医師の面＝`nutritionPanel.acceptance.test.tsx`、医師の面（開発）＝`nutritionPanel.test.tsx`、時系列画面＝`nutritionHistory.acceptance.test.tsx`、依頼の通し＝`web/e2e/nutrition-requests.e2e.ts`。今ある行（HZ-001・007・010・510・512〜518）に当たるものはその行に足し、ここには新しい行だけを置く。

### HZ-532 同じ患者の別の依頼に、栄養指導の記録を結び付ける

- 起こりうること：同じ患者に依頼が2つある（医師Aの前の依頼と、医師Bの新しい依頼）とき、管理栄養士が別の依頼を選んで記録を書く。患者は合っているので、照合では止まらない。
- 害：古い目的で指導した記録になる。結び付けた依頼は記録済みになって一覧から消え、医師Aの未読に自分の依頼でない指導が出る。医師Bには知らせが出ない。結び付けは訂正で変えられない。
- 対策：結び付ける依頼を選ぶ画面の行に、依頼した医師・目的・確定の日時・依頼を出した受付の日を並べ、選んだ依頼を確定の確かめの窓にも出す（`nutrition-records.md` 15.4・15.6。#1126）。左の列から来たときは、依頼が1件でも選んでおかない。選んだ依頼と違う依頼の書きかけは自動で開かず、別の依頼の書きかけと出す。左の「依頼」の段に「依頼なし」と出すのは、出している記録がどれも「依頼なし」のときだけにし、読み込み中・取消した記録だけの受付では「依頼なし」と出さない（15.2。依頼のある記録を取消した後、「依頼なし」と読んで書き直さないため）。「依頼なし」を選んだときの知らせは注意の形で出し、依頼の目的が長くても見える所まで面を送り、書き始めるボタンの横の帯にも件数を出す（15.4 の2・3。PR #1160 の画面の確認 U9）。結び付けなかった依頼は、一覧に残る（6.8 の (b)）。
- 確かめている試験：指導始め「NG-U2・HZ-532 …」の2つ・「NG-U20・HZ-532 …」・「NG-U8・HZ-532（…）…」の組、指導記録「NG-U2（確定）・前書き2・HZ-001・HZ-532 …」、指導の通し「NG-U2（作成・保存・確定で送った値）…」（結び付けなかった依頼が一覧に残ることは、`NG9_an_accepted_request_without_a_finalized_record_stays_on_later_days_…` が依頼1つの場面で確かめている。依頼が2つの場面はない）／指導始め「NG-U12（作成）結果が分からない後に依頼を選び直したら、要求の ID を作り直す…」、指導結果「HZ-532 依頼のある記録を取消した後も「依頼なし」と出さず…」・「HZ-532 取消した記録（どれも依頼なし）だけの受付では…」・「HZ-532「依頼なし」を選んだときの知らせは、3つとも「注意」の形で出る」・「HZ-532「依頼なし」を選ぶと、帯に…件数が続き…」、`web/e2e/nutrition-records-narrow.e2e.ts`「HZ-532 依頼の目的が1000字でも…」（選んだ直後に3つの注意の全部が画面の中に見える）、指導画面API `NG17_NG21_two_requests_of_the_same_physician_are_told_apart_by_the_finalized_time_of_the_linked_request_in_every_reading`
- まだ確かめていないこと：残る危険：2つの依頼の目的の文が似ているとき。注意を読まずに、別の依頼の書きかけの［開く］を押すとき。

### HZ-533 ほかの受付で出した誤った依頼を取消せず、管理栄養士の一覧に残る

- 起こりうること：医師が P1' に誤って出した依頼に、別の日に気づく。診察画面に今の受付の依頼しか出なければ、前の受付の依頼を取消す道がない。または、依頼した医師が退職・休みで取消せない（取消は依頼した医師だけ。検査の指示の HZ-506 と同じ型）。
- 害：別の患者に出した依頼が一覧に残り、その目的・注意点で P1' に指導する。
- 対策：医師の面に「ほかの受付で出した、記録がまだの依頼」の組を出し、そこから取消せる（7.5 の `earlierOpen`、14.6）。取消には、依頼を出した受付の `encounterId` と版を応答の行から送る。50件を超えたら、ほかにもあると出す。
- 確かめている試験：依頼画面API `NR9_earlier_open_lists_only_this_patients_unfinished_requests_of_other_encounters_newest_first_with_their_own_encounter_and_version`・`NR9_a_request_of_another_encounter_can_be_cancelled_with_the_rows_encounter_and_version_and_a_409_does_not_return_the_list`・`NR9_fifty_rows_are_counted_after_dropping_requests_with_a_finalized_record_and_the_cut_is_reported`・`NR9_order_seed752_…`、医師の面「V-31(c) …」・「ほかの依頼が50件で切れているときは…」（取消が依頼した医師だけで、今の版に限ることは、依頼受入 `NR8_cancel_is_for_the_author_only_with_the_current_version_…`）
- まだ確かめていないこと：残る危険：依頼した医師が不在のとき、患者に本日の受付がなく診察画面を開けないときは、取消せない。取消を広げるかは HZ-124・HZ-506 と一緒に、本番の前に決める。記録があって取消せない場合は HZ-531。

### HZ-534 取り違えで取消した依頼を、ZERO の中で正しい患者に出し直せず、栄養指導が漏れる

- 起こりうること：医師が P1' に誤って出した依頼を取消した後、正しい患者 P1 の受付が「診察終了」になっている（作成は 409 `encounter-examination-finished`）、または P1 に今日の受付がない。画面は「ZERO の外で控える」と伝えるだけなので、医師が文を読み流す、または控えをなくす。検査の指示の HZ-509 と同じ型。
- 害：正しい患者の栄養指導が漏れる。
- 対策：取消の区分が「取り違え」なら、出し直しの文を、取消の窓と取消の後の知らせの両方に出す。P1 の受付が「診察終了」か、今日の受付がなければ ZERO の中で出し直せず、外で控えることも書く（14.6）。
- 確かめている試験：医師の面「引き受け済みの依頼を取消す（取り違え／その他）：…出し直しの文は取り違えのときだけ両方に出す」、医師の面（開発）「結果が分からないまま閉じた取消が終わっていたら…」（「診察終了」の受付に新しい依頼を作れないことは、依頼受入 `NR_H1_a_request_draft_blocks_the_record_finalize_and_finishes_only_after_it_is_settled_and_a_finished_encounter_takes_no_new_request`。これは漏れの起きる条件で、対策の確かめではない）
- まだ確かめていないこと：残る危険：ZERO の中で次の受診に向けて依頼を出す道がない。作るかは HZ-509（`lab-orders-ui.md` 17節の LU-U8）と一緒に決める。

### HZ-535 依頼の取消の理由から、取り違えた相手の患者のことが、関わりのない画面に出る

- 起こりうること：医師が取消の理由に、取り違えた相手の患者の氏名・患者IDを書く。その理由が、管理栄養士の一覧・依頼の画面・患者の時系列に出る。検査の指示の時系列の行は理由を返すので、同じ形で作ると起こる。
- 害：別の患者のことが、開いている患者の画面と記録に出る。読んだ職員が、開いている患者のことと取り違える。
- 対策：一覧・依頼を開く読み・時系列のどれでも、理由を返さない（7.6・7.7）。画面は、取消した医師・日時・区分だけを出す（14.5）。理由の欄の近くに、相手の患者の氏名・患者IDを書かないよう出す（14.6）。
- 確かめている試験：依頼画面API `NR10_the_timeline_shows_requests_to_physicians_nurses_and_dietitians_and_a_cancelled_one_only_when_asked_and_never_with_the_reason`・`NR10_NR13_the_worklist_and_the_opened_request_tell_who_cancelled_when_and_why_kind_but_not_the_reason_…`、依頼画面「HZ-535 取消の理由が応答に入ってしまっても、画面のどこにも出さない…」、時系列画面「HZ-516・HZ-535 …」、医師の面「引き受け済みの依頼を取消す（…）」（理由の欄の近くの添え書き）
- まだ確かめていないこと：残る危険：医師の依頼の一覧（7.5 の `cancelled`）には理由が出る。添え書きを読まずに、相手の患者のことを書くことは止めない。

### HZ-536 一覧の中身を除いた行を「記載なし」と読み、医師の注意点を見ずに指導する

- 起こりうること：今日の受付のない患者の行は、中身を除いて返る（`contentWithheld`。HZ-514）。画面がこれを、医師が書かなかった欄と同じ「記載なし」と出し、管理栄養士が、注意点はないと読んで指導を組む。
- 害：医師が書いた注意点（食事の制限など）に反した指導をする。
- 対策：中身を除いた行には「内容は、依頼を開いて見てください（本日の受付がないため、ここには出しません）」と出し、書かれていない欄の「記載なし」と分ける。1行に収まらない内容は「…」で切れたことを示す（14.3）。サーバーは `contentWithheld` を付けて、空の文字と見分けられる形で返す（6.8 の6）。
- 確かめている試験：依頼一覧 `NR3_the_worklist_gives_the_content_only_for_patients_with_an_encounter_today_and_records_one_view_per_such_patient_and_none_for_the_others`（サーバーの応答だけ）、一覧画面「V-19 中身を除いた行は開いて見るよう書き、「記載なし」と書かない。…」、依頼画面「V-20（画面の側…）」・「最初の読みの失敗：中身がないことを「記載なし」と出さず…」
- まだ確かめていないこと：残る危険：「…」の先を開かずに、一覧で読めた分だけで指導する。

### HZ-537 検査を足す欄で打ち直した直後の Enter で、前の文字で探した別の検査が指示に入る

- 起こりうること：医師が「血糖」と打って候補が出た後、「尿」と打ち直してすぐ Enter を押す。次の候補が届くまで前の候補が残っていると、「空腹時血糖」が指示に入る。候補を押す、↓ と Enter でも同じ。回線が遅いほど起きやすい（#1484。直す前の画面で再現した）。
- 害：頼むつもりのない検査を採血し、要る検査が漏れる。
- 対策（`lab-orders-ui.md` 4.2）：文字を変えたらその場で前の候補を消し、今の文字で探した候補だけを選べるようにする。待つ間は「探しています…」を前の一覧と同じ高さで出し、下のボタンや選択の位置を動かさない。入った検査は、名前・検体・符号とともに行に出て、確定の確かめの画面にも出る。候補が出たとき・↑↓で移ったときは、欄と選んでいる候補が見える位置まで面を送る（薬・病名の欄と同じ部品。#821。修飾語を探す欄も同じ）。
- 確かめている試験：`web/src/labOrders/retypedLabTest.acceptance.test.tsx`（`qa` の受入テスト）「打ち直し方：「…」。直後（次の候補を頼む前）に…」「…次の候補の応答を待つ間に…」（打ち直し方3つ × 選び方3つ。後の組は保存で送る中身も照らす）・「打ち直した後の検索が失敗した：…」・「打つ・候補が届く・Enter・↓・候補を押す、をどの順で行っても…」（種 1484・1475・20261230）／同じフォルダの `retypedLabTest.impl.test.tsx`「#1484（lab-orders-ui.md 4.2）：次の候補を待つ間の見せ方」／通し `web/e2e/stale-lookup.e2e.ts`「#1484・HZ-537・REQ-410：…」（1366×768 と 1920×1080）／通し `web/e2e/lab-disease-fields.e2e.ts`（1366×660 と 1920×1080。下書きが1つの指示で、打った直後に、検査を足す欄・修飾語を探す欄と、それぞれ Enter で入る候補が見える）
- まだ確かめていないこと：残る危険：
  - 届いた候補を見ずに Enter を押すと、今の文字の候補の先頭が入る（先頭の候補は見える位置に出る。2つ目より後の候補は、低い画面では面を送るか ↓ で移らないと見えないことがある）。入った検査は行と確定の画面で気づくしかない。
  - 処方の薬の欄の同じ形は #1475 で扱う。

### 検査結果の取り込みと照合（#533）

`docs/specs/lab-results-import.md` 12節の表を、#533 の実装の PR で書いた。番号は、同時に進む栄養指導の依頼（#537）と重ならないよう HZ-520 から振った。試験の略号：結果取込＝`tests/Zero.Api.Tests/Orders/Issue533ImportAcceptanceTests.cs`、結果結付＝`Issue533ManualLinkAcceptanceTests.cs`、結果DB＝`Issue533LabResultDatabaseTests.cs`、結果順番＝`Issue533LabResultOrderIndependenceTests.cs`、結果構造＝`Issue533LabResultStructureTests.cs`、結果実装＝`Issue533ImplementationTests.cs`（いずれも同じフォルダ）。#1092（画面に要る読みの追加）の略号（同じフォルダ）：件数引き＝`Issue1092CountLookupImportsAcceptanceTests.cs`、詳細読み＝`Issue1092ReportDetailAcceptanceTests.cs`、閲覧監査＝`Issue1092UnlinkedViewAuditAcceptanceTests.cs`、読み順番＝`Issue1092OrderIndependenceTests.cs`、読み実装＝`Issue1092ImplementationTests.cs`。#713（画面）の略号（`web/src/labMatching/`）：取込画面＝`labImport.acceptance.test.tsx`、一覧画面＝`labUnmatched.acceptance.test.tsx`、結付画面＝`labLink.acceptance.test.tsx`、報告画面＝`labReport.acceptance.test.tsx`（ここまで `qa` の受入テスト）、照合実装＝`labMatching.guards.test.tsx`（実装者の試験）、通し（照合）＝`web/e2e/lab-matching.e2e.ts`、通し（検査漏れ）＝`web/e2e/missed-lab.e2e.ts`。#1133（取り消した検体の送り直し）の略号：送直自動＝`tests/Zero.Api.Tests/Orders/Issue1133AutoMatchingAcceptanceTests.cs`、送直手＝同じフォルダの `Issue1133ManualLinkAcceptanceTests.cs`、送直順番＝同 `Issue1133SpecimenResendOrderTests.cs`、送直書出＝`tests/Zero.Api.Tests/TenantExport/Issue1133SpecimenResendExportTests.cs`、送直画面＝`web/src/labMatching/sameSpecimen.acceptance.test.tsx`（ここまで `qa` の受入テスト）、送直実装＝`tests/Zero.Api.Tests/Orders/Issue1133ImplementationTests.cs`（実装者の試験）。#1145（取り消しても残る送り直し）の略号：残送取消＝`tests/Zero.Api.Tests/Orders/Issue1145UnlinkingStaffAcceptanceTests.cs`、残送読み＝同じフォルダの `Issue1145ReadingStaffAcceptanceTests.cs`、残送知らせ＝同 `Issue1145ReviewerNoticeAcceptanceTests.cs`、残送順番＝同 `Issue1145RemainingResendOrderTests.cs`、残送書出＝`tests/Zero.Api.Tests/TenantExport/Issue1145RemainingResendExportTests.cs`、残送読直＝`web/src/labMatching/remainingResend.acceptance.test.tsx`、通し（残送）＝`web/e2e/lab-remaining-resend.e2e.ts`（ここまで `qa` の受入テスト）、残送報告画面＝`web/src/labMatching/remainingResend.test.tsx`、残送結果画面＝`web/src/labResults/sameSpecimen.test.tsx`（実装者の試験）。#1199（誰も確認しないうちの2回目の取消）の略号：再取消＝`tests/Zero.Api.Tests/Orders/Issue1199RepeatedUnlinkNoticeAcceptanceTests.cs`、再取消文書＝`tests/Zero.Api.Tests/Documents/Issue1199RepeatedUnlinkNoticeDocumentTests.cs`、再取消書出＝`tests/Zero.Api.Tests/TenantExport/Issue1199RepeatedUnlinkNoticeExportTests.cs`（いずれも `qa` の受入テスト）。設計メモ 10.1 の「わざと壊す」8つの確かめの結果は PR #655 の本文にある。

検査結果の表示と医師の確認（#534、`docs/specs/lab-results-review.md` 15節）の実装の PR #874 で、HZ-522・526〜529 を直し、15.2 の (a)〜(h) を HZ-540〜547 として、PR #874 の臨床安全レビューで見つかった「検査会社をまたいで前の値を並べる」を HZ-548 として足した。番号は、栄養指導の記録（`nutrition-records.md` 12節）が HZ-515〜519 と HZ-530 以降を使う予定なので、重ならないよう HZ-540 から振った。試験の略号（いずれも `tests/Zero.Api.Tests/Orders/`）：確認受入＝`Issue534ReviewAcceptanceTests.cs`、表示訂正＝`Issue534DisplayAndCorrectionAcceptanceTests.cs`、一覧受入＝`Issue534PendingListAcceptanceTests.cs`、確認DB＝`Issue534LabReviewDatabaseTests.cs`、確認順番＝`Issue534LabReviewOrderIndependenceTests.cs`、確認追加＝`Issue534ClinicalSafetyFollowUpTests.cs`、日数設定＝`Issue534HighlightSettingTests.cs`、項目の順＝`Issue534ItemOrderTests.cs`。画面の略号（いずれも `web/src/`）：結果照合画面＝`labResults/labResults.patientMatch.test.tsx`、結果画面＝`labResults/labResults.review.test.tsx`、結果文字＝`labResults/labText.test.ts`、時系列の結果＝`records/history.labReport.test.tsx`。設計メモ 10.1 の「わざと壊す」7つの確かめの結果は PR #874 の本文にある（5つは落ち、1つは生き残り、1つは流していない。下の HZ-522・HZ-528）。

### HZ-520 検査結果が自動で別の患者に結び付く

- 起こりうること：指示の識別子か患者番号の片方が誤ったファイル、取り消した・確定していない指示、生年月日・性別の違う報告が、自動で誰かの記録に入る。同じ読みの P1・P1' の取り違え（CASE-01）。
- 害：別人の検査値で治療の判断をする。
- 対策：自動の結び付けは、指示の識別子と患者番号の両方が同じ患者に当たり、確定した生きている指示で、生年月日・性別（M ↔ male、F ↔ female だけ）が同じで、採取日が指示の診療日より前でなく、前に同じ患者から結び付けを取り消した検体と見なせないときだけ（設計メモ 6.2 の規則 1〜12。12 は #1133 で足した。対策と試験は HZ-528）。**自動の照合はカナ・氏名を比べない**（表記の揺れで違って見えやすいため。自動の「違いなし」は生年月日・性別だけを比べた結果で、手の結び付けの「違いなし」（カナも比べる。HZ-521）と同じ意味ではない。報告の詳細（7.7）は方法（自動・手）と一緒に出す）。それ以外は照合できなかった一覧へ、理由の符号つきで入る。結び付けの行は指示の患者と複合の外部キーで縛り、取り消した・確定していない指示への行はトリガーが拒む（5.4）。
- 確かめている試験：結果取込 `LR2_only_a_report_whose_order_ref_and_patient_number_both_match_links_automatically_and_P1_order_with_P1prime_number_links_to_neither`・`LR2_each_rule_1_to_11_puts_the_report_in_the_unmatched_list_with_its_own_reason`・`LR2_sex_pairs_only_M_male_and_F_female_pass_…`・`LR16_CASE01_HbA1c_values_of_P1_and_P1prime_can_be_made_and_P1_never_gets_the_P1prime_value`／結果DB `DB_a_link_row_whose_patient_differs_from_the_orders_patient_is_refused_…`・`DB_triggers_refuse_link_numbers_…`／結果実装 `LR2_sex_pairs_for_female_unknown_and_other_patients_…`・`DB_a_link_row_to_a_cancelled_order_is_refused_by_the_link_guard_trigger_…`・`LR2_a_patient_number_that_exists_only_in_another_clinic_is_patient_not_found_…`／結果順番 `ORDER_results_never_attach_to_the_wrong_patient_…`
- 対策（結び付いた後に気づく。#1092）：報告の詳細（7.7）は、結び付けごとに患者の今の版（患者ID・氏名・カナ・生年月日・年齢・性別）と、指示の診療日・医師・検査の名前、方法（自動・手）を返し、ファイルに書かれた患者の情報（`subject`）と見比べられるようにする。自動の結び付けは、取り込んだ職員が読んでも `byMe` を偽にする（自分が患者を選んで結び付けたと思わせない）。
- 確かめている試験（#1092）：詳細読み `A2_each_link_carries_the_current_identity_of_its_own_patient_…`・`A2_a_previous_links_order_is_still_shown_after_that_order_was_cancelled`／読み実装 `An_automatic_link_is_not_byMe_even_for_the_staff_who_imported_the_file`。画面の側（#713）：報告画面「自動で結び付いた報告は「自動（患者ID・生年月日・性別が一致）」と、氏名・カナを比べていないことを書く…」。報告の画面（LM3）は、ファイルの側と患者の情報を左右に並べる。
- まだ確かめていないこと：自動で結び付いた報告の氏名・カナが患者と違っても、**印は出ない**（自動の照合はカナを比べない。番号・指示・生年月日・性別が合っている組）。画面は「氏名・カナは比べていません」と書くだけなので、見比べるかは職員に任せる残る危険。

### HZ-521 手で結び付けるとき、別の患者・別の患者の指示を選ぶ、違いの印が出ないまま結び付く

- 起こりうること：照合できなかった報告を、同じ読みの別人や、別の患者の指示に結び付ける。ファイルの患者番号・指示の識別子だけが違う組で、カナ・生年月日・性別が同じため違いに気づかない。患者の基本情報が並べの後に訂正される。
- 害：別人の検査値が記録に残る。
- 対策：並べ（`link-preview`）は応答の先頭に選んだ患者の ID を置き、番号・生年月日・性別・カナ・指示の識別子・採取日と指示の日（HZ-525）のそれぞれに違いの印を付ける（7.4）。違いがあれば理由がないと結び付けない（400）。本文の患者と指示の患者が違えば 409 `lab-result-context-mismatch` で何も書かず、拒否の記録に残す。並べで見た基本情報の版が今と違えば 409 `patient-demographics-changed`。
- 確かめている試験：結果結付 `LR6_a_difference_in_kana_birth_date_or_sex_needs_a_reason_…`・`LR6_only_the_patient_number_differs_or_only_the_order_ref_differs_…`・`LR6_when_the_patient_demographics_were_corrected_after_the_preview_…`・`LR7_choosing_another_patients_order_is_409_context_mismatch_…`／結果実装 `LR6_preview_marks_only_the_patient_number_when_only_the_number_differs_…`・`LR6_after_a_demographics_correction_the_link_with_the_old_version_is_409_…`
- 対策（#1092）：並べ（7.4）の選んだ患者に、年齢・同じ読みの患者がいるかの印・同一人物の疑いの印を足した（患者の検索と同じ項目）。
- 確かめている試験（#1092）：詳細読み `A3_the_link_preview_patient_has_age_same_reading_and_suspected_same_person_marks_of_the_chosen_patient_within_the_clinic`（疑いの印は付けた2人だけに出て、同じ読みの P1 には出ない。別の医療機関の同じ読みの患者では印が付かない）。
- 対策（画面。#713、`lab-results-import.md` 13.2・13.5〜13.7）：結果の側と選んだ患者を同じ並びの表で比べ、違いの印はサーバーの値のまま出す。患者・指示・確認する医師を自動で選ばない。選び直した時点で、前の患者の列・指示・医師・理由を消す。窓に出したものだけを送る。継続管理の作業から来た「探している患者」は一覧の上に出すだけで、結び付ける画面には出さず、検索の欄にも入れない。
- 確かめている試験（画面。#713）：結付画面「REQ-602・HZ-521・HZ-001：患者を探す…」「REQ-602・HZ-521：結果の側と選んだ患者を、同じ並びで比べる」「REQ-602・HZ-521・LI-V5（窓に出したものだけを送る）」「REQ-602・HZ-006・HZ-007・LI-V5：患者を選び直す・遅れて届いた応答」「HZ-006・HZ-007・HZ-521：操作の順番を入れ替えても…」（種 713・7131・71320）／一覧画面「REQ-602・LI-V7：継続管理の作業から開く…」（探している患者が URL・保存領域・要求に入らず、ロック・左の列で移ると消える）／照合実装「検索の結果の行と、選んだ後の表・窓に「同一人物の疑い」の印が出る」（試験の名前に「窓」とあるが、見ているのは検索の行と比べる表だけ）／通し（照合）「REQ-602・HZ-521・LI-V13・LI-V14…」（本物のサーバーで同じ読みの P1・P1' を見分ける）「HZ-521・LI-V3…」「HZ-521・LI-V4…」「HZ-521・HZ-528・LI-V16・LI-V3…」（右の列が長くても、理由の欄を書くときに比べた5行と違う欄の注意が見える。応答は差し替え）。選んだ回の照らし、応答の患者・報告の照らし、選び直しで消すことを1つずつ外すと、結付画面の試験が落ちた。
- 起こりうること（PR #1119 のレビューで足した）：(1) ファイルに患者番号が7桁（`0000102`。ZERO の画面と書面の形）で書かれていると、本人なのに「患者IDが違う」と出る。「違う」が見慣れた印になり、本当に違うときも理由を書いて進む。(2) 前に取り消した患者を選んでも、比べた欄に違いがなければ（検体の取り違え）何も出ず、取り消した結び付けをやり直す（HZ-528）。(3) 一覧を開いている間に別の職員が結び付けた報告で、患者を探して選べてしまう。
- 対策（同）：(1) 患者番号は、先頭の 0 があってもなくても番号として比べる（`LabResultMatching.Differences` の1か所。並べ・結び付け・違った欄・書き出しの取り込みで共用）。書式・検査用の数字の誤りは今までどおり「違う」。(2) 画面が取消の事実と理由を出し、違いがなくても結び付ける理由を必須にする（同じ報告の結び付け直しでは、サーバーは必須にしない。別の報告の取消ではサーバーも必須にする。HZ-528）。(3) 結び付いている報告では探す欄を出さず、今の患者・結び付けた職員・日時と［報告を開く］を出す。
- 確かめている試験（同）：(1) 結果実装 `LR6_the_patient_number_is_compared_as_a_number_so_leading_zeros_are_not_a_difference_but_another_or_malformed_number_is`（本人の7桁・0なし、別人の7桁、検査用の数字の誤り）。(2) HZ-528 の「確かめている試験（同）」。(3) 照合実装「一覧を開いている間に別の職員が結び付けた報告…」「窓から送って「先に結び付けています」と出た後も…」。
- まだ確かめていないこと：違う欄の印が急いでいる職員の目に入るか（印は出るが、読まずに理由を書いて進むことは止められない）。患者の表示（氏名・カナなど）が応答で欠けたときに画面がどう出すかの試験はない（PR #1100 の臨床安全 R1）。結び付ける窓に「同一人物の疑い」の印が出ることの試験はない（窓には出している。「同じ読みの患者あり」が窓に出ることは、結付画面「REQ-602・HZ-521・LI-V5（窓に出したものだけを送る）」で見ている）。
- 残る危険（#1484 の調べで見つけた）：「患者を探す」で応答を待つ間に条件を打ち直して Enter を押しても、何も知らせずに受けず、打ち直す前の条件の患者が一覧に出る。件数の行に探した条件（「患者ID 1234」など）が出て、相手は職員が行を選ぶまで決まらず、選んだ後に結果の患者と並べて比べるので、印の窓（HZ-002）のように選ばないまま相手が入れ替わることはない。コードを読んだ判断で、動かしていない。直す時期：関連する次の変更。

### HZ-522 ファイルの一部だけが入る、同じ結果が二重に入る、訂正が黙って上書きされる、`requestId` の使い回しで別の操作をしたと思わせる

- 起こりうること：保存の途中で失敗し、前半の報告だけが入る。同じファイル・同じ受付番号を二度取り込む。中身の違う同じ受付番号（訂正・中間報告の後の最終報告）が黙って捨てられる・上書きされる。画面の再送で同じ `requestId` が使い回され、別のファイルを取り込んだ・別の報告を結び付けた・別の結び付けを取り消したと思わせる。
- 害：残りの結果が来ていないと誤解する、古い値で判断する、結び付け・取消が済んだと思い込んで別の患者の結果が残る。
- 対策：1ファイルを1つのトランザクションで入れ、失敗すれば何も残さない（6.1 の7）。同じファイルは SHA-256 で一度だけ（200 `alreadyImported`）、同じ受付番号で同じ中身は数えるだけ。前のどの改訂とも違う中身は、訂正として値の版で受ける（#534。`lab-results-review.md` 3.2・6.4）。識別の欄が変わる・項目が欠ける・報告日が戻る訂正は、それぞれ 400 `report-identity-changed`・`report-item-missing`・`report-date-regressed` でファイルごと拒む。前の改訂と同じ中身は取り込み済み（古い送付で今の値を戻さない）。拒んだときは、ファイルの中の既にある報告に当たる中身の違う報告をすべて子の行に残し（5.7）、その報告に「取り込めていない訂正」の印を付けて、確認した医師に既読にするまで知らせる（6.10）。印は報告の見出し・報告の並び・件数の行・「これまで」の各値・LR の表のます・過去の記録の検査結果の行に文字で出す（13.3・13.4・13.6・13.10）。#534 の前の `report-changed` はなくなった。`requestId` は、取り込み（ファイルの要約値）・手の結び付け（報告・患者・指示）・取消（結び付け・患者）を前の要求と比べ、1つでも違えば 409 `request-id-reused` で何も書かない（6.1 の3、6.3 の2、6.4 の2）。表は追記だけで、所有者でも書き換えられない。
- 確かめている試験：結果取込 `LR3_the_same_file_twice_is_200_alreadyImported_and_no_row_changes_…`・`LR3_same_accession_with_a_changed_identity_rejects_the_whole_file_and_nothing_enters_but_a_reordered_same_report_is_not_a_change`（#534 で `report-changed` から `report-identity-changed` に書き換わった）・`LR5_when_the_last_report_fails_to_save_…`・`LR18c_reusing_a_request_id_for_another_file_…`／結果結付 `LR18a_reusing_a_request_id_for_another_report_patient_or_order_…`・`LR18b_reusing_a_request_id_when_unlinking_another_report_or_patient_…`／結果DB `DB_the_app_connection_can_only_select_and_insert_…`
- 確かめている試験（#534。PR #874）：表示訂正 `LV6_a_correction_whose_identity_field_changed_rejects_the_whole_file_with_report_identity_changed_and_records_the_blocked_report`・`LV6_a_correction_missing_an_item_is_report_item_missing_a_regressed_report_date_is_report_date_regressed_and_resending_an_older_revision_does_not_roll_back`・`LV18_a_blocked_correction_marks_a_reviewed_report_everywhere_keeps_its_values_and_state_notifies_the_reviewer_until_acked_and_the_mark_survives_the_ack`・`LV18_after_unlinking_a_blocked_report_and_relinking_it_to_another_patient_the_mark_and_a_notice_follow_the_new_link`／確認追加 `LV18_a_doctor_who_reviewed_but_is_not_the_assigned_reviewer_is_notified_of_a_blocked_correction_and_can_ack_it_once`／確認受入 `LV5_a_correction_of_one_item_returns_a_reviewed_report_to_pending_corrected_…`・`LV5_a_correction_that_only_adds_an_item_also_returns_the_report_to_pending_corrected_…`／確認DB `LV15_db_rejects_skipped_versions_…`／結果実装 `LR4_the_rejection_code_line_field_accession_and_file_hash_are_kept_…`（拒んだ行に `report-identity-changed` と欄 `sex` が残る形に書き換わった）／結果画面「取り込めていない訂正の届いた日は日本時間の日付（協定世界時の先頭10文字にしない。HZ-522）」「報告の並びの印は印ごとに分け…」。わざと壊す確かめ（PR #874 の本文）：6.4 の3の1（識別の欄の比べ）を外すと LV6 の7件、6.4 の2を「最後の改訂と比べる」にすると LV6 の送り直しの試験、最初の違反で止めると LV18 の2件が落ちた。
- 対策（#1092）：取り込みの一覧（7.1）に、拒んだ取り込みの行（日時・職員・符号・行・欄・受付番号）を、取り込んだ行と合わせて新しい順に出し、取り込んだ行に訂正の件数を足した。同じファイルの送り直し（7.2 の `alreadyImported`）は、先に取り込んだ職員と日時を返す（送り直した職員が取り込んだと思わせない）。拒否の行の受付番号から、既にある報告を開ける（7.10）。
- 確かめている試験（#1092）：件数引き `A7_the_import_list_mixes_rejections_newest_first_with_who_when_code_line_field_and_accession_and_shows_the_corrected_count`・`A7_already_imported_names_the_staff_who_imported_it_first_not_the_staff_who_sent_it_again_and_writes_nothing`・`A6_the_accession_number_finds_exactly_its_reports_with_lab_date_and_whether_a_live_link_exists_and_returns_no_patient_information_or_value`／読み実装 `R2_the_same_bytes_already_imported_by_another_clinic_are_a_new_import_and_never_name_that_clinics_staff_or_time`（同じバイトのファイルが別の医療機関にあっても「取り込み済み」にならず、その職員・日時が出ない）。
- 対策（画面。#713、`lab-results-import.md` 13.2 の9・13.3・13.4・13.7・13.9）：拒んだときは「このファイルの結果は、1件も取り込まれていません」と、理由・受付番号・次にすること・緊急の結果の扱いを出す。応答がないときは「入っていない」と言わず、同じ `requestId` で送り直させる。取り込めなかった行も「これまでの取り込み」に残し、次の職員に伝える。
- 確かめている試験（画面。#713）：取込画面「REQ-601・LI-V8：拒んだ理由…」（符号ごと・欄の名前ごと）「REQ-601・LI-V9：取り込みの結果が分からないとき…」「REQ-601：これまでの取り込み…」／通し（照合）「REQ-601・LI-V1（V-34）・LI-V8 の (a)…」「REQ-601・LI-V9…」。送り直しで `requestId` を作り直す変異で、取込画面の試験が落ちた。
- まだ確かめていないこと：
  - 拒んだ後に正しい値を入れる道と、印を閉じる操作がない（設計メモ 14節の3）。報告に分ける前に拒んだファイル（形の誤りなど）の訂正には印が付かない。
  - 拒んだ訂正の照会の1つ目の条件（子の行の中身が改訂1と違う）を外しても試験が落ちなかった（PR #874 の変異の5。API の操作では改訂1と同じ中身の子の行を作れない）。細工した書き出しの試験を足すかは #534 の残り。
  - LR の表のますと過去の記録の行の印は PR #874 で、LP の行の印（印の列の「取り込めていない訂正あり」。全部の未確認では、確認済みの行もこの印で並ぶ）と取り込めていない訂正の知らせは PR #916 で作った。知らせは `web/src/labResults/labPending.test.tsx` の「知らせがあれば、どの範囲でも一覧の上に件数の1行を出し…」（件数の1行・種類ごとの小見出し・`identity-changed` の文）と「必須2：…」（窓を出さずに知らせの患者で記録する）で確かめている。LP の行の印を名指しで確かめる画面の試験はない（PR #916 の画面の確認・動作確認で、確認済みの行に「確認済み」と「取り込めていない訂正あり」が並ぶことを手で見た）。グラフ・「項目ごと」はまだ作っていない（13.14 の4の残りの場所は #534 の残りの画面で確かめる）。確認済みで印だけで出る LP の行の「残っている日数」は、結び付けた日でなく最後に拒んだ訂正の届いた日から数える（7.3 の `pendingSince`）。未確認で待たせている日数と読まれうるので、この行の日数の出し方を設計 13.7 で決める（PR #916 の臨床安全の推奨 R5。関連する次の変更で）。
  - 中身の違う受付番号が1件あると、同じファイルのほかの患者の結果（緊急の印のものを含む）も入らない。画面はそのことと受付番号・緊急の結果の扱いを書く（#713。上の画面の試験）が、検査会社の連絡を受けて別に扱うのは職員に任せる残る危険。拒否の符号・受付番号は、拒んだ取り込みの行（設計メモ 5.5）に残り、監査がその行を指す（結果実装 `LR4_the_rejection_code_line_field_accession_and_file_hash_are_kept_…`）。
- 残る危険（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：未確認の結果を引用した記録の版を紹介先に渡した後に、検査会社の訂正で値が変わっても、刷った医師には知らせが出ない。刷り直した紙には「※出所が訂正された」が出る（確かめている試験：RecordPrint `DOC28_HZ522_the_state_of_a_quotation_is_printed_under_that_quotation_only`。取り込めていない訂正の印も同じ試験で見る。HZ-540）。

### HZ-523 壊れた・細工したファイルで記録が変わる、ZERO が止まる、日本時間の早朝にその日の報告が拒まれる

- 起こりうること：大きすぎる・行が多すぎる・文字の壊れたファイル、指数表記の値、見えない文字。日本時間の 0〜9 時に、その日の報告が UTC の日付で「未来」として拒まれる。
- 害：記録が壊れる、取り込みが止まる。
- 対策：読みの部品 `Zero.LabResultFiles` は参照なし・時計なしで、ファイル全体を DB に書く前に確かめる（4節の上限、1 MiB・5,000 行・1 行 2,000 バイト・1,000 報告）。一時ファイルを作らない。取り込む日は DB の `now()` の日本の日付。拒んだ取り込みは、拒否の符号・行・欄を拒んだ取り込みの行（5.5）に残し、監査がその行を指す（なぜ入っていないかを後から調べられる）。
- 確かめている試験：結果取込 `LR4_broken_or_wrong_format_or_over_limit_files_are_rejected_…`・`LR4_expected_codes_for_representative_breakages`・`LR4_a_file_over_1_MiB_is_413_…`・`LR14_…`（2件）／結果構造 `LR13_the_file_reader_project_references_no_project_or_package_…`・`LR13_the_built_assembly_references_only_allowed_types_and_members_…`・`LR13_the_allow_list_rule_itself_rejects_…`・`LR13_the_upload_entrance_does_not_use_IFormFile_…`・`LR13_importing_a_large_file_leaves_no_new_file_in_the_temp_folder`／結果実装 `LR4_a_rejected_file_changes_nothing_and_is_audited_once_…`・`LR4_the_rejection_code_line_field_accession_and_file_hash_are_kept_…`
- まだ確かめていないこと：性能（5,000 行・1,000 報告のファイルの取り込みの時間）は測っていない（5,000 行がちょうど通ることだけを見た）。

### HZ-524 照合できなかった結果・緊急の結果が埋もれる。結果の付いた指示が取り消され、結果が宙に浮く

- 起こりうること：照合できなかった報告が一覧の奥に埋もれる。緊急・異常の印のある報告が後ろに並ぶ。結果の付いた指示を医師が取り消す。
- 害：緊急の値に誰も気づかない。結果がどの指示のものか分からなくなる。
- 対策：一覧は件数（`totalCount`・`urgentCount`）を返し、緊急の印のある報告を先に並べる（7.3）。結果の付いた指示の取消は 409 `lab-order-has-results`（DB のトリガーでも拒む）。結び付けを取り消せば、報告は一覧へ戻り、指示は「指示済み」に戻る。
- 確かめている試験：結果取込 `LR17_…`・`LR10_import_makes_the_order_ResultAvailable_…`／結果結付 `LR8_…`・`LR11_cancelling_an_order_and_linking_a_report_to_it_at_the_same_time_…`
- 対策（#1092）：件数だけを返す口（7.9）を足した。一覧（7.3）と同じ SQL で数えるので、件数と一覧が食い違わない。60秒ごとの自動の読みに使えるよう、監査を残さず、無操作の時刻も進めない。
- 確かめている試験（#1092）：件数引き `A1_the_count_equals_the_unmatched_list_totals_after_import_link_and_unlink_even_beyond_the_list_limit_and_returns_nothing_but_two_numbers`・`A1_the_count_leaves_no_audit_and_does_not_extend_the_session_while_the_list_does_both`。
- 対策（画面。#713、`lab-results-import.md` 13.1・13.3・13.5・13.8）：左の列に件数と緊急の件数をいつも出し、60秒ごとに読み直す。読めないときは「件数を読み込めません」と出し、0件と読ませない。取り込みの結果で、照合できなかった件数を注意の形で出して一覧へ導く。緊急の印のある行を選ぶと、すぐ結び付けられないときは医師に知らせるよう出す。結び付いていない報告の画面では、「医師の［検査結果］には出ていません」と書く。
- 確かめている試験（画面。#713）：一覧画面「REQ-602：左の列の件数…」「REQ-602・HZ-524（一覧の印と件数）…」／取込画面「REQ-601：取り込みの結果と、照合できなかった件数」／報告画面「REQ-602・HZ-524・LI-V14（画面の側）…」（一度も結び付いていない・取り消した直後・結び付け直した後）／照合実装「60秒ごとに件数だけの口で読み…」／通し（照合）「LI-V1…」「LI-V2…」。
- まだ確かめていないこと：一覧の件数を見ても誰も手を付けない日が続くことは、画面では止められない（古さで知らせる仕組みはない）。別のタブで結び付けた後の件数は、最長60秒古い。取り消しのあった患者では、取り直した正しい検体の結果（緊急の値を含む）も、採取日か指示が前と同じなら手の確かめに回り（#1133、HZ-528）、職員が結び付けるまで医師の［検査結果］に出ない（`lab-results-import.md` 6.2.1 の「残る危険」の5。緊急の印の行は一覧の先頭に並ぶ。`previously-unlinked` の緊急の報告が、印のない古い報告より先に並び `urgentCount` に数えられることは、残送取消 `LR35_an_urgent_resend_held_back_as_previously_unlinked_is_listed_before_older_reports_without_a_flag_and_counted_as_urgent` で確かめた。#1145）。
- 左の列（#1365。`experience-design.md` 3.3.1）：患者を開いている間も件数の行が見えるように、業務の組と患者の組を別々に送る形にし、［照合できなかった結果］を［対応待ち］の前へ出して字下げをやめた。
- 確かめている試験（#1365）：`web/e2e/nav-columns.e2e.ts` の「V-59・HZ-524（左の列の件数の行が、患者を開いている間も見えることだけ）：…」（看護師・医事職員（受付の持ち主がレセコン）・処方箋を許した設定の看護師の 1366×660 で、緊急の印の件数の文が、患者の画面と受付一覧で、帯2が3段の患者でも見える。字下げがない）。処方箋を許した設定の看護師は、試験がセッションの応答を差し替えたもので、実際の設定で項目が出ることを確かめた根拠にはしない。
- 残る危険（#1365。患者を開いている間）：
  - 列を送らないと［照合できなかった結果］が見えないのは、医師の 1366×660 と、帯2が3段の患者を開いた医師の 1366×768。気づく道は、看護師・医事職員の左の列と、取り込みの結果の画面。
  - 業務の下の項目を開いている間は、件数の行が業務の組の上へ外れうる（看護師の 1366×660 で外れることは、通し「3.3.1 の「現在の項目を見せる処理」の3…」が前提として確かめている。ほかの職種の［照合できなかった結果］について確かめる試験はない）。
  - 見える・見えないの職種と大きさは 3.3.1 の「残る限界」の手元の Chromium での実測で、「見えない」ことを確かめる試験はない。Windows の字体と、幅を取るスクロールバーでは確かめていない。

### HZ-525 指示より前に採った検体を手で指示に結び付け、次の受診の「本日の検査あり」が消えて検査が漏れる

- 起こりうること：指示の識別子のない（または誤った）報告が照合できなかった一覧に入る。医事職員が並べで患者を選び、「結び付けられる指示」に出た、採取日より後に医師が出した「次回の受診時」の指示を選んで結び付ける。自動の照合なら規則11（`collected-before-order`）で止まる組。
- 害：指示が「結果あり」になり、6.5 で次の受診の「本日の検査あり」が消える。看護師が採血せず、医師は指示より前の値を指示の結果として見て判断する（HZ-501 と同じ型の漏れ）。
- 対策：手の結び付けで指示を選んだとき、採取日が指示の診療日より前なら違い（欄 `collectedOn`）とし、理由がないと結び付けない（400 `link-reason-required`。自動の照合の規則11と同じ境界。設計メモ 6.3 の6）。並べは指示の候補ごとに `collectedBeforeOrder` の印を出す（7.4）。
- 確かめている試験：結果実装 `LR6_a_report_collected_before_the_chosen_order_date_is_marked_in_the_preview_and_needs_a_reason_to_link_to_that_order`
- 確かめている試験（画面。#713）：結付画面「指示を1つも選ばれた状態にせず…指示ごとにサーバーの印を出す…」（採取日が指示の日より前の印）「%s：理由を入れるまで窓を開けず…」「指示を選ぶと、その指示が「結果あり」になり「本日の検査あり」に出なくなることを窓に書く（HZ-525・HZ-526…）」。
- まだ確かめていないこと：「次回の受診時」の指示に、指示を出した日（＝診療日）に採った検体が結び付く場合と、「日付」の指示に予定日より前の検体が結び付く場合は、境界（診療日より前）を通るので印にならない。本日の印を消してよいかは、設計メモ 14節の2（指示の検査と結果の項目の対応）と一緒に決める（PR #655 の臨床安全レビューの推奨3）。
- 残る危険（#1145）：HZ-501 と同じ。同じ指示に送り直しの報告が残っていると、前の報告を取り消しても「本日の検査あり」に戻らない。

### HZ-526 指示の一部の検査だけの報告でも指示が「結果あり」になり、残りの検査が採られない

- 起こりうること：HbA1c と空腹時血糖の指示に、HbA1c だけの報告が結び付く（検体を分けた、検査会社が分けて送った）。
- 害：指示が「結果あり」になり、6.5 で「本日の検査あり」が消える。残りの検査が行われていない・結果が来ていないことに気づかない。
- 対策：指示の検査と結果の項目は照らさない（`lab-results-import.md` 6.5・14節の2）。当座の手当てとして、確認の窓（LC）と報告の詳細に、指示した検査の名前（7.2 の `orderedTests`）と届いた項目を並べて出し、医師が見比べて気づけるようにする（照らさない。#534、`lab-results-review.md` 7.2・13.4・13.5）。
- 確かめている試験：なし。設計メモ 10.1 の LV-21（7.2 の `orderedTests` に指示の2つの検査の名前、項目に HbA1c だけが出る）の名前を持つ試験は PR #874 にない。画面の試験の架空の応答は `orderedTests` を持つが、指示と項目の並べ方を確かめてはいない。
- 対策と試験（画面。#713）：結び付けの画面・窓に、指示の検査の名前と届いた項目を両方出し、窓に「結果あり」になって「本日の検査あり」に出なくなることを書く。結付画面「指示を選ぶと、その指示が「結果あり」になり…（HZ-525・HZ-526…）」。画面は2つを照らさない。
- まだ確かめていないこと：LV-21 の試験（#534 の残り）。並べて出すのは気づかせるためで、残りの検査が採られないこと自体は防がない。指示の検査と結果の項目の対応表を決めるまで（#64 の後の項目の対応表のチケット。設計メモ 14節の8）、この危険は残る。

### HZ-527 確認する医師が使っていない医師のまま結び付き、結果が誰にも確認されずに埋もれる

- 起こりうること：指示した医師が退職・休みで使っていない医師になった後に、その指示の結果が結び付く（確認する医師は指示の書き手。HZ-506 と同じ型）。
- 害：正しい患者の結果が、誰にも確認されない。
- 対策：結び付けは止めない（止めると結果が届かない）。医師なら誰でも確認できる（#534、`lab-results-review.md` 3.3）。確認する医師によらない全部の未確認（`scope=all`）を医師なら誰でも開け、確認する医師が今 `lab_result.confirm` を持たない行（職種を外した職員と、#84 で利用停止・無効にした職員）を先に並べ、件数（`reviewerInactiveCount`）を出す（6.6、7.3・7.4）。利用停止・無効の医師には、手での結び付けで新しく確認を割り当てられない（`staff-administration.md` 15節）。利用状態が有効でも今ログインできない医師（未発行・再発行待ち・2つ目の要素なし・仮のパスワードの期限切れ）も新しい確認者に選べず、すでに確認者なら `reviewerActive` が偽になり、上の「使っていない医師」と同じように先に並べて数える（同 15節、`lab-results-import.md` 7.5、`lab-results-review.md` 3.3・6.6）。失敗によるロック中の医師と、期限の内の仮のパスワードの医師は選べる。指示の書き手が今ログインできなくても、指示のある結果の結び付けは止めない。付け替えは REQ-604 の3。この対策は埋もれる危険を「減らす」もので、「防ぐ」ものではない。
- 確かめている試験（#534。PR #874）：一覧受入 `LV10_mine_lists_only_reports_I_review_or_previously_reviewed_and_all_lists_every_pending_report_that_any_physician_can_review`・`LV10_a_report_whose_reviewer_lost_the_physician_role_is_reviewer_active_false_listed_first_counted_and_reviewable_by_another_physician`・`LV10_order_is_urgent_flag_first_then_oldest_pending_since_and_total_and_urgent_counts_are_correct_beyond_the_limit`・`LV11_pending_since_is_the_link_time_and_moves_to_the_correction_import_time_and_overdue_is_always_false_without_the_setting`・`LV11_with_the_setting_7_a_report_becomes_overdue_on_day_7_and_not_on_day_6`／日数設定 `LV11_*`（5件。読めない設定値は目立たせないに戻る、既定は値なし、医療機関ごと、管理者だけが変えられる）／利用確認者 `SA7_LV10_a_report_whose_reviewer_is_stopped_is_reviewer_active_false_listed_first_counted_and_reviewable_by_another_physician`（利用停止と無効の両方。#84）・`SA7_a_report_cannot_be_assigned_to_a_suspended_physician`／利用確認者ログイン `SA7_a_physician_who_cannot_log_in_now_cannot_be_chosen_as_the_reviewer_until_the_credentials_are_complete`（未発行・仮のパスワードだけ・再発行待ち・2つ目の要素の解除・仮のパスワードの期限切れ。そろえた後は選べる）・`SA7_LV10_reports_of_a_reviewer_who_can_no_longer_log_in_are_listed_first_counted_and_reviewable_by_another_physician`（再発行待ち・2つ目の要素の解除・期限切れ）・`SA7_a_result_with_an_order_is_linked_even_if_the_author_cannot_log_in_and_is_shown_as_having_no_usable_reviewer`・`SA7_a_physician_locked_out_by_wrong_passwords_or_given_a_fresh_temporary_password_can_still_be_chosen_as_the_reviewer`／画面（#84 の実装G1。`web/src/labMatching/labLink.acceptance.test.tsx`）：結び付けで `reviewer-not-physician` が返ったとき、「医師ではありません」と言い切らず、医師でないか今ログインできないと書き、選べる医師がいなければ管理者に伝えるよう出す
- まだ確かめていないこと：
  - 残る危険：職種も外さず、利用停止も無効化もしていない退職者は「使っていない医師」と見分けられない（退職のときに管理者が無効にする運用が要る）。数日の休みは表せない（長い休みは利用停止で表せるが、その間はログインできない）。
  - 目立たせる日数の既定は値なし（ADR-0014）で、ほかの医師が `scope=all` を開かなければ見つからない。
  - 画面（PR #916）：医師の左の列に「未確認の結果（N件）」と、字下げした「全部の未確認（N件。うち使っていない医師 N件）」「知らせ（N件）」を出し、LP の範囲の切り替えでも `scope=all` を開ける。全部の未確認の行には、確認する医師と「（使っていない）」を文字で出す。確かめている試験：`web/src/shell/Workspace.labResults.test.tsx` の「医師の左の列に件数を出し…」（7.4 の件数から3行の文を作る）・「UI-6-10：件数を読めないときは…」・「7節：未確認の結果を確認できない職種（看護師）の左の列には LP を出さない」、`web/src/labResults/labPending.test.tsx` の「3.3：全部の未確認では、確認する医師と、使っていない医師を文字で出す」。使っていない医師の行が実際にある状態と、上限で切った表示（「上の N件を出しています」）は、画面の試験の偽の応答だけで、開発用のアプリでは確かめていない（PR #916 の動作確認・画面の確認の「確かめられなかったこと」。データの用意が重い）。V-09（1366×660・1366×768 で LP の行が3行以上見える）の通し試験はまだない（#534 の残りの申し送りに書いた）。
- 左の列（#1365。`experience-design.md` 3.3.1）：業務の下の項目を開いた後でも、患者の画面へ移ると（別の患者を開いたときも）業務の組を一番上へ戻し、［未確認の結果］が隠れたまま残らないようにした。確かめている試験：`web/e2e/nav-columns.e2e.ts` の「3.3.1 の「現在の項目を見せる処理」の3…」（医師の 1366×768 で［記録のテンプレート］から［診察］へ戻った後と、別の患者を開いた後に、［未確認の結果（N件）］が見える）、「V-59・UI-4-4：最も長い値を同時に当てた医師…」（1366×768 と 660 の、患者の画面・受付一覧・未確認の結果の画面で見える）／`web/src/shell/navScroll.impl.test.tsx` の「業務の下の項目から患者の画面へ移ると、…業務の組は一番上へ戻る」。
  - 残る危険：業務の下の項目を開いている間は、［未確認の結果］は区画の上へ外れる（通し 3.3.1 の3が、医師の 1366×768 で前提として確かめている）。患者の画面にいる間に職員が業務の組を送った位置は、次に画面を移るまで残る。患者を開いた医師の 1366×660 と、帯2が3段で項目が最も多い患者の 1366×768 では、［全部の未確認］とその［知らせ］が列を送らないと見えず、ほかの医師の分（使っていない医師を含む）に気づく代わりの道がない（3.3.1 の「残る限界」の手元の実測で、試験はない）。

### HZ-528 結び付けの取消の後、前の患者に結果・確認・引用が残る。結び付け直しで確認が引き継がれる

- 起こりうること：別の患者に結び付いた結果を取り消し、正しい患者に結び付け直す。
- 害：前の患者の記録に別人の値が残り、それで判断する。前の患者で付けた確認が、結び付け直した結果の確認として読まれる。
- 対策：取消は追記の行で、取り消した結び付けは「生きている結び付け」から外れ、報告は照合できなかった一覧に戻り、指示は「指示済み」に戻る。結び付け直しは新しい番号の結び付けで、前の結び付けを指すもの（確認・対応・引用）は引き継がない（設計メモ 3.4・6.4・11節）。
- 対策（確認。#534、`lab-results-review.md` 5.4・5.5・6.5・6.7）：確認の行は結び付けを `(link_id, patient_id)`・`(link_id, report_id)` の複合の外部キーで指し、取り消した結び付けの確認は数えず、取り消した結び付けに確認を足せない（トリガー）。結び付け直しは新しい確認する医師の一覧に「未確認」で出る。確認済みの報告の結び付けを取り消すと、確認した医師に既読にするまで知らせ（`unlinkNotices`）、知らせの相手になりえない医師は既読にできない（相手は #536・#1145・#1199 で広げた。下）。過去の記録の時系列には生きている結び付けの報告だけが出る。
- 確かめている試験：結果結付 `LR8_unlinking_returns_the_report_to_the_unmatched_list_and_the_order_to_Ordered_and_relinking_to_another_patient_gets_a_new_link_number_…`／結果実装 `LR10_a_next_visit_order_is_counted_on_the_next_visit_before_its_result_and_not_after_and_comes_back_when_the_link_is_undone`
- 確かめている試験（診察画面の前回の記録・処方。#1364）：前回API `PV18_quoted_values_of_a_previous_record_and_its_addendum_…`（結び付けを取り消した後も、引用の値は確定したときのまま、出所の状態が変わる）・`PV18_when_the_lab_side_cannot_be_read_…`（読めなければ、その引用だけ「分からない」）
- 確かめている試験（確認。#534、PR #874）：一覧受入 `LV9_unlinking_a_reviewed_report_removes_it_from_the_previous_patient_and_notifies_each_reviewer_until_acked_and_others_cannot_ack`・`LV9_relinking_to_another_patient_starts_unreviewed_for_the_new_reviewer_and_the_previous_review_does_not_count`／確認受入 `LV8_reviewing_after_an_unlink_is_409_not_linked_and_with_the_old_link_no_after_relinking_is_409_link_conflict_and_nothing_is_written`／確認DB `LV8_db_rejects_a_review_whose_patient_or_report_differs_from_its_link_and_an_item_that_points_at_another_reports_value`・`LV8_db_rejects_a_review_on_an_unlinked_link_and_the_app_cannot_update_or_delete_reviews_items_or_acks`／確認順番 `LV16_reviewed_means_every_current_value_was_seen_on_the_live_link_and_unlinked_reports_never_show_in_any_order`／確認追加 `LV16_every_review_row_has_an_item_count_equal_to_its_item_rows_after_reviews_corrections_and_re_reviews`／表示訂正 `LV13_the_record_history_lists_live_linked_reports_for_physician_nurse_and_dietitian_but_not_for_the_clerk_and_never_unlinked_ones`／日数設定 `LV9_reading_the_pending_list_with_an_unlink_notice_adds_exactly_one_patient_viewed_for_the_previous_patient`。画面：結果画面「確認の間に結び付けが別の患者に移ったら、断られた知らせを報告の外に出し、報告を外して「もうこの患者の結果ではありません」を足す（13.5）」「取消だけ（409 lab-report-not-linked）で表の報告が残らないときも同じ知らせを出す」（PR #874 の臨床安全の必須 M3）。わざと壊す確かめ（PR #874 の本文）：確認の状態の照会で生きている結び付けの条件を外すと `LV9_relinking_…` が落ちた。確認の項目の複合の外部キーを外す変異は流していない（移行の書き換えになるため。`LV8_db_rejects_…` が外部キーの違反を直接照らす）。
- 対策（#1092）：開く理由が要るときの 403 は、理由の要る患者を全員、患者 ID と結び付けの番号だけで返す（氏名・生年月日・患者番号は入れない）。1つの理由を、その読みで開く患者の全員の閲覧の記録に残す。管理栄養士には今の結び付けの患者だけを返すので、前の患者がいることは 403 からも分からない（7節「開く理由が要るときの形」）。
- 確かめている試験（#1092）：詳細読み `A2_the_dietitian_gets_only_the_live_link_with_its_patient_and_nothing_of_the_previous_patient_and_leaves_no_view_of_the_previous_patient`（足した患者・指示の情報でも、前の患者のものが管理栄養士に出ない）・`A2_byMe_is_decided_separately_for_the_link_and_for_its_unlink_by_the_reading_staff`／閲覧監査 `A4_LI_V15d_when_a_reason_is_required_for_one_of_the_previous_patients_403_returns_nothing_and_leaves_no_record_and_with_a_reason_both_records_remain`／読み実装 `R3_403_lists_every_patient_who_needs_a_reason_by_id_and_link_numbers_only_and_one_reason_opens_and_is_recorded_for_all_of_them`。
- 起こりうること（#713 の PR #1119 のレビューで足した）：医師が「この患者の検体ではない」と取り消した結果を、取消の事実と理由を知らない別の職員が、同じ患者にもう一度結び付ける。検体の取り違えでは、カナ・生年月日・患者番号・指示の番号がすべて同じなので、違いの印は1つも出ない。
- 対策（画面。`lab-results-import.md` 13.6・13.7）：患者を選ぶ前（取り消した結び付けのすべて）、同じ患者を選んだ後（指示の選びの先頭）、結び付ける窓の3か所に、取り消した職員・日時・理由を出す。同じ患者を選んだら、比べた欄に違いがなくても結び付ける理由を**必須**にし、入れるまで窓を開けない（空白だけは不可。取消の理由は写さない）。前に取り消したのが別の患者だけなら求めない。
- **同じ報告**を結び付け直すときは、サーバー（結び付けの API、6.3 の6）では理由を必須にしていない。違いがなければ、前に取り消した患者でも理由なしで受ける（**別の報告**で取り消した検体と同じ検体と見なせるときは、サーバーも必須にする。下の #1133）。理由（設計メモ 13.6）：(1) 画面は取消の履歴と送る番号（`expectedLinkNo`）を同じ読みから作るので、古い履歴のまま送ればサーバーが番号の違い（409 `lab-report-link-conflict`）で止め、読み直した後の画面が理由を求める。(2) この API を呼ぶのはこの画面だけ。(3) 必須にすると「違わないときの理由は任意」という API の約束が変わる（確認受入 `LV8_reviewing_after_an_unlink_…` が、同じ患者に理由なしで結び付け直している）。
- 確かめている試験（同）：
  - 理由の必須：報告画面「HZ-521・HZ-528：前に取り消した患者をもう一度選ぶと、比べた欄に違いがなくても、理由を入れるまで窓を開けない（空白だけも不可）」「前に取り消したのが別の患者だけなら、違いのない患者を選んだときに理由を求めない」「取り消した後の［患者を選んで結び付ける］で LM2 に入り、取り消した患者を選ばれた状態にしない。番号は次を送る」（書いた理由が送られる）。
  - 3か所の知らせ・指示を選ばないとき・比べている間に別の職員が結び付けて取り消したとき：照合実装「REQ-602・HZ-521・HZ-528・LI-V16：前に取り消した患者を、もう一度選ぶとき」の5本。番号の違いで止まるのは偽のサーバーでの確かめで、本物のサーバーの 409 は結果結付 `LR8_unlinking_returns_…`（取り消した後に古い番号で送る。相手は別の患者）。
  - 見え方：通し（照合）「HZ-521・HZ-528・LI-V16・LI-V3…」の2本（1366×768・1366×660。応答は差し替え。取消の理由が500字のとき、患者を選んだ直後と窓に知らせの1行目が見える）。
- 起こりうること（別の受付番号での送り直し。#1133）：
  - (a) 取り消した検体の結果を、検査会社が別の受付番号で送り直す。新しい報告になるので、番号・生年月日・性別が合えば、知らせも理由もなく同じ患者にまた自動で結び付く。手で結び付けるときも、比べた欄に違いが出ず、新しい報告には自分の取消の履歴がない。
  - (b) 並べを開いた後に、別の職員が別の報告の結び付けを取り消す。別のこと（生年月日の誤記など）について書いてあった理由のまま同じ患者に結び付き、取消は誰にも伝わらない（PR #1144 の臨床安全 S1）。
- 対策（#1133。`lab-results-import.md` 6.2 の12・6.2.1・6.3 の6・7.4・7.5・13.6・13.7）：
  - 同じ検体と見なす条件：同じ患者（患者 ID）の、別の報告の取り消した結び付けで、採取日が同じか、ファイルの指示の識別子が、取り消した結び付けの指示かその報告のファイルの指示と同じ。自動の照合・並べ・手の結び付けが、同じ1か所の条件（`LabResultMatching.SameSpecimen`）を使う。
  - 自動では結び付けず、理由 `previously-unlinked`（画面では「前に結び付けを取り消した検体かもしれない」）で照合できなかった一覧に回す。
  - 並べが、当たる取消（検査会社・受付番号・採取日・職員・日時・理由、今は同じ患者に結び付け直されているか）を返し、画面が指示の選びの先頭と結び付ける窓に出す。
  - 比べた欄に違いがなくても、理由を必須にする。画面だけでなく**サーバーでも**求める（400 `link-reason-required`）。
  - 画面が窓に出した取消の ID を送り、サーバーが報告のロックの下で求め直した取消と照らす。違えば、理由があっても 409 `same-specimen-unlinks-changed` で何も書かない。画面は窓を閉じ、理由を消し、並べを読み直して取消を知らせる。ほかの読み直しで取消が増えたときも、理由を消してその訳を出す。
- 確かめている試験（#1133）：
  - 自動で結び付けない：送直自動 `LR19_a_resent_specimen_whose_link_was_undone_is_never_linked_automatically_and_goes_to_the_unmatched_list`（11場面）・`LR19_in_one_file_only_the_resent_specimens_are_held_back_and_the_other_reports_still_link_and_a_second_resend_is_held_back_too`。
  - 関係のない報告・別の患者・別の医療機関の報告は止めない：送直自動 `LR20_bc_after_an_undone_link_an_unrelated_report_of_the_same_patient_and_a_report_of_another_patient_on_the_same_day_still_link_automatically`・`LR20_d_an_undone_link_in_another_clinic_with_the_same_accession_and_day_does_not_hold_back_this_clinics_report`。取消がない2つ目の報告と、前からある理由の符号が変わらないことは `LR20_a_…`・`LR20_e_…`。
  - 並べの知らせと、サーバーの理由の必須：送直手 `LR21_the_preview_tells_who_undid_the_link_when_and_why_and_linking_needs_a_reason_even_though_no_field_differs`・`LR21_choosing_the_other_patient_shows_no_notice_and_nothing_of_the_previous_patient_or_of_the_undone_link`・`LR21_a_report_on_the_list_for_another_reason_also_gets_the_notice_and_the_reason_is_required`（2場面）・`LR21_nowLinkedToThisPatient_is_true_only_while_the_original_is_linked_to_the_same_patient_and_every_undo_is_listed_newest_first`・`LR21_empty_or_malformed_order_refs_never_count_as_the_same_and_another_clinics_undo_and_the_chosen_order_do_not_matter`。
  - 知らせた取消の照らし：送直手 `LR25_abc_an_undo_that_was_not_shown_stops_the_link_even_with_a_reason_and_after_rereading_the_shown_undo_and_a_reason_link_it`・`LR25_d_if_the_original_is_relinked_and_undone_again_after_rereading_the_old_single_id_is_refused`・`LR25_e_ids_that_do_not_apply_another_patients_list_another_clinics_id_and_malformed_ids_are_refused_and_nothing_is_written`・`LR25_g_a_double_submit_makes_one_link_and_resending_the_recorded_body_is_200_even_after_another_undo`。当たる取消がなければ今までの本文で通ることは `LR25_f_…` の2本。
  - 順番と同時：送直順番 `LR22_in_any_order_no_report_links_over_an_undone_link_that_was_not_shown_and_unrelated_reports_still_link`（種 1133・11331・113311）・`LR23_undoing_the_original_and_importing_the_resend_at_the_same_time_ends_as_one_of_the_two_orders_without_an_error`・`LR23_undoing_the_original_and_linking_the_resend_by_hand_at_the_same_time_ends_as_409_or_as_linked_first_without_an_error`。LR23 は、どちらが先になっても正しい形で終わることを見る（先後は決めていない）。
  - 書き出しと取り込み・DB の制約：送直書出 `LR24_a_held_back_resend_one_linked_by_hand_with_a_reason_and_a_pair_whose_first_was_undone_later_all_survive_export_and_import`／送直実装 `The_replaced_check_accepts_previously_unlinked_and_still_refuses_an_unknown_reason`・`An_id_that_is_not_utf8_or_is_the_empty_guid_is_400_not_500_and_nothing_is_written`。
  - 画面（偽のサーバー）：送直画面の「REQ-602・HZ-528（#1133）：…」の6つのまとまり（「LM1 の理由」「LM2・LC1 の、別の報告の取消の知らせ」「理由の欄の名前と、押せない理由」「比べている間に別の報告の取消が増えて、409 same-specimen-unlinks-changed で断られた後」「ほかの読み直しで、別の報告の取消が増えたとき」「書式の誤りなど、知らない 400 のとき」）。
  - 通し（照合）：「HZ-528（#1133）：…」の2本（1366×768・1366×660。応答は差し替え。長い知らせでも、指示・理由の欄・窓のボタンに届く）と「REQ-602・HZ-528（#1133。本物のサーバー）：比べている間に、同じ採取日の別の報告の結び付けが取り消されたら…」（(b) の場面）。
- 残る危険（同じ報告の結び付け直し。#713）：
  - 知らせを読まずに、中身のない理由を書いて進むことは止められない（画面が見るのは、空白だけでないことと500字までであることだけ）。1366 の幅で取消の理由が500字のときは、指示を選ぶ所まで送ると知らせが上に隠れる（PR #1119 の撮影）。
  - 画面を通さずに API を直接呼べば、**同じ報告**は理由なしで結び付け直せる。別の画面や外のシステムから結び付ける口を足すときに、サーバーでも必須にするかを決め直す。
  - 同じ人の二重の登録（別の患者 ID）を選んだときは、理由を求めない（選ぶ前の知らせには、取り消した患者が出る）。コードを読んで分かったことで、試験はない。
- 残る危険（別の受付番号での送り直し。#1133。`lab-results-import.md` 6.2.1 の「残る危険」の1〜4）：
  - 送り直しが**先に**届いて自動で結び付き、その後に前の報告を取り消すと、送り直しは前の患者に結び付いたまま残る。残っていることは、取り消す職員・読む職員・既に確認した医師に知らせる（#1145。下）が、自動では外さない。`LR23_…`・`LR24_…` はこの状態を正しい操作の結果として通すだけで、防いではいない。
  - 採取日とファイルの指示の識別子の両方が変わった送り直しは、別の検体と見分けられず、自動で結び付く（`LR20_bc_…` の (b) と同じ形）。手で結び付けるときも、ファイルに指示の識別子がなく採取日も違えば、職員が前と同じ指示を選んでも、知らせも理由の必須も出ない（`LR21_empty_or_malformed_…` が今の動きとして確かめている）。
  - 同じ人の二重の登録（別の患者 ID）に向けた送り直しは当たらず、自動で結び付きうる。手で結び付けるときも、知らせも理由の必須も出ない（患者 ID で比べるため）。二重の登録の場面の試験はない。
  - 中身のない理由を書いて進むことは、ここでも止められない。ただし、前の取消の事実・理由は、医師・看護師の画面に出る（#1145。下）。
- 起こりうること（取り消しても残る送り直し。#1145）：
  - (a) 前の報告 A と同じ検体の送り直し X が、どちらも自動で結び付いた後に、A だけが「この患者の検体ではない」と取り消される。X は患者に残り、別人の値が確認され、説明される。X を先に確認していた医師は、X をもう開かないので気づかない。
  - (b) A の取消の後に、職員が中身のない理由で X を手で結び付ける。値を読む医師には、前の取消が伝わらない。
  - (c) X を確認した医師が知らせを開く前に、事情を知らない職員が A を同じ患者に結び付け直す（PR #1166 の臨床安全 S1）。
- 対策（#1145。`lab-results-import.md` 6.4.1）：残っていることを、読むときに求めて次の5つの相手に知らせる。当たるかは #1133 と同じ1か所の条件（`LabResultMatching.SameSpecimen`）で決める。
  - 取り消す職員：取り消す窓と、取り消した後の報告の画面に、残っている報告を1件ずつ出す。残っている間は開き直しても出る。取り消した後の読み直しに失敗したら、残りがないように見せず、確かめられなかったと書く。
  - X を読む医師・看護師：値の前と、確認する窓に、どの報告を・だれが・いつ・なぜ取り消したかと、次にすることを出す。長い理由は途中で切らず、開いて全文を読む形にする。
  - X を読む管理栄養士：事実と「医師に確かめてください」だけ。理由・職員・受付番号はサーバーが返さない。
  - 一覧・表・過去の記録で X を読む職員：印「別の報告で結び付けの取消あり」。
  - X を既に確認した医師・X に対応を指示した医師（同じ患者への X の前の結び付けでだけ確認・指示した医師を含む。#1199。下）：A の取消の知らせに、残っている報告を添えて出す。既読にするまで残り、A が結び付け直されても消えない（X が取り消されれば、X の取消の知らせに替わる）。
- 確かめている試験（#1145）：
  - 取り消す職員に知らせる・なければ何も増えない：残送取消 `LR26_before_and_after_the_undo_the_report_lists_the_resend_that_stays_on_the_patient_without_values_or_file_names`・`LR26_the_resend_is_listed_when_only_the_day_or_only_the_order_matches_and_when_it_was_linked_by_hand`（5場面）・`LR26_two_resends_…`・`LR26_relinking_…`、`LR27_without_a_matching_report_nothing_is_added_for_anyone`（4場面）・`LR27_the_undo_itself_keeps_its_body_response_rows_and_audit_whether_or_not_a_resend_stays`・`LR27_reading_…`。
  - 読む職員に伝える：残送読み `LR28_after_the_undo_the_remaining_report_tells_who_undid_the_other_one_when_and_why_and_is_marked_wherever_it_is_read`・`LR28_a_resend_linked_by_hand_after_the_undo_also_tells_the_reader_even_when_the_reason_says_nothing_about_it`（(b)）・`LR28_relinking_…`・`LR28_an_undone_link_to_the_other_patient_is_never_shown_on_this_patient`・`LR28_several_…`、管理栄養士は `LR29_a_dietitian_is_told_only_the_fact_and_no_response_carries_the_reason_the_staff_or_the_other_accession`。
  - 既に確認した医師に知らせる：残送知らせ `LR30_the_doctor_who_reviewed_only_the_remaining_report_is_told_until_acked_and_uninvolved_doctors_are_not`・`LR30_relinking_the_undone_report_before_the_ack_does_not_take_the_notice_away`（(c)）・`LR30_a_review_made_after_the_undo_still_brings_the_notice`・`LR30_the_doctor_who_reviewed_both_…`・`LR30_undoing_the_remaining_report_…`、既読は `LR31_…` の2本。
  - 同時と順番：残送順番 `LR32_when_the_undo_meets_another_operation_on_the_resend_both_sides_tell_of_each_other_afterwards`（取り込み・手の結び付け・確認）・`LR33_in_any_order_the_lists_the_marks_and_the_notices_agree_on_the_same_pairs`（種 1145・11451・114511）。
  - 書き出しと取り込み：残送書出 `LR34_an_ack_by_the_doctor_who_reviewed_only_the_remaining_report_survives_export_and_import`（4場面）・`LR34_an_ack_rewritten_to_a_doctor_who_has_nothing_to_do_with_either_report_is_refused`（3場面）。
  - 画面（偽のサーバー）：残送読直「REQ-602・HZ-528・LI-V25：取り消した後の読み直しに失敗したとき、残る報告がないように見せない」の5本／残送報告画面「HZ-528・LI-V24：窓 LC2 に、取り消しても残る報告を出す」「…LM3 の、前の患者に残っている報告」「HZ-528・LI-V23・V24：LM3 の、いまの結び付けの前にあった取消」「HZ-528：取り消したと分かった後の読み直しの失敗…」／残送結果画面「HZ-528・LI-V27：…印を、値を読む場所のすべてに出す…」「HZ-528・LI-V24：取消の囲みの文（LX・LR・LC）」「HZ-528・LI-V23：長い理由（LR・LC）…」「HZ-528・LI-V24：医師への取消の知らせと、確かめたと記録する窓（LP）」。
  - 見え方（本物のサーバー。1366×768・1366×660）：通し（残送）「HZ-528・LI-V17…」「…LI-V18…」（2本）「…LI-V19…」「…LI-V21…」「…LI-V22…」。
- 残る危険（#1145。`lab-results-import.md` 6.4.1 の「残る危険」の1〜7）：
  - 知らせを見た職員・医師が動かなければ、X は残る。照合できなかった一覧の A の行には、残りがあることは出ない（開けば出る）。
  - 採り直した正しい検体にも印が出て、正しいと分かっても消す操作がない。印が見慣れて読まれなくなりうる。
  - X を確認した医師が使っていない医師なら、知らせは読まれない（ほかの医師には X の印で伝わる）。
  - 記録への引用・文書には、この印が出ない。対応の担当の一覧・詳細には、下の #1169 の注意が出る。
  - 採取日と指示の両方が変わった送り直しと、二重の登録は当たらない。手で選んだ指示は条件に使わないので、向きによって当たらないことがある。
  - A が誤って同じ患者に結び付け直されると、X の印は全画面で消え、管理栄養士には何も出ない。医師・看護師には、X の報告に「その後、この患者に結び付け直されています」つきで残る。
  - A と X が同じ指示に結び付いていると、A を取り消しても指示は「結果あり」のまま（HZ-501・HZ-525）。
- 起こりうること（誰も確認しないうちの2回目の取消。#1199）：医師が確認した結果の結び付けを取り消し、医師が知らせを既読にする。同じ患者へ結び付け直し、誰も確認しないうちにもう一度取り消す。知らせの相手が、取り消した結び付けで確認・指示した医師だけだと、2回目の知らせはどの医師にも出ず、前に値を見た医師が、別の患者の値だったことを知らないままになる（文書が外に出ているときは HZ-589）。
- 対策（#1199。`lab-results-import.md` 6.4.1、`lab-results-review.md` 6.7・13.7）：
  - 相手を「取り消した結び付けか、同じ報告の、同じ患者への、それより番号が小さい結び付けで確認・指示した医師」に広げる。取り消しても残る送り直し X の側も同じ。1か所の条件（`LabResultMatching.InvolvedUpTo`）で決め、知らせの一覧・件数・既読の口・取り込みの照らしが同じものを使う。
  - 広げないもの：別の患者への結び付けだけに関わった医師、後の結び付けだけに関わった医師、別の医療機関の医師。対応の「対応済み」の止めを外せる医師も広げない（HZ-572）。
  - 前の結び付けでの確認を、今の確認と読ませない：`reviewedByMe`・`concernsMe`・`reviewedAt` は今の（取り消した）結び付けだけの値のままにし、画面は、前の結び付けだけに関わった医師に「前にこの患者に結び付いていたときに、確認したか、対応を指示しました」と書く。
- 確かめている試験（#1199。略号は HZ-520 の前の説明）：
  - 2回目・3回目の取消が届く、取消1つに知らせは1つ、既読、間の結び付け直し：HZ-589 の「確かめている試験（誰も確認しないうちの2回目の取消。#1199…）」と、再取消 `A_doctor_who_reviewed_both_links_gets_one_notice_for_each_undo`。
  - 残っている送り直しの側：再取消 `The_undo_of_a_report_reaches_the_doctor_involved_only_in_an_earlier_link_of_the_remaining_resend`（確認した・指示しただけの2通り。`concernsMe`・`reviewedByMe` が偽であることも照らす）。
  - 広げない相手：再取消 `A_doctor_who_reviewed_only_for_another_patient_is_not_told_and_cannot_ack`・`A_doctor_who_reviewed_only_an_unrelated_report_of_the_same_patient_is_not_told_and_cannot_ack`・`The_undo_of_a_report_does_not_reach_a_doctor_who_reviewed_the_remaining_resend_only_for_another_patient`。後の結び付けで確認した医師に前の取消を出さないことは `The_third_undo_…` の中で照らす。
  - 書き出しと取り込み：再取消書出 `An_ack_of_the_second_undo_by_the_doctor_of_the_first_link_survives_export_and_import`（4通り）・`An_ack_rewritten_to_a_doctor_who_was_not_involved_for_that_patient_is_refused`（2通り）。
  - 画面の文の分けと、本物のサーバーでの流れ：HZ-589 に書いた残送結果画面の4件と通し（残送）。通し（残送）は、残っている報告の側と取り消した報告の側の両方を見る。
  - わざと壊す確かめ（PR #1220 の本文の表）：条件を4通りに1つずつ壊し、どれも関係する試験が落ちた。
- 残る危険（#1199）：
  - 前の結び付けのときに出した対応の指示は、2回目の知らせの `followUps[]` に入らない（取り消した結び付けの指示だけ）。前の結び付けのときに患者に伝えていたことは、2回目の知らせからは分からない。この場面で `followUps[]` に何が出るかを照らす試験はない。
  - 画面の文は、前の結び付けで確認したのか、指示したのかを分けない（応答が分けないため）。
  - 知らせの読みに照会が1つ増えた。件数の多いデータでかかる時間は測っていない。
- 対策（対応の指示が付いた X が P の検体でないとき。#1169。`lab-result-followups.md` 6.6b の5・13.17）：P の検体でないときの操作は、X の結び付けの取り消しだけ。指示の取り下げは、その代わりにならない（X は P の結果として残り、P に伝えた後でも訂正の連絡の判断が求められない）。詳細（LF2）の医師への注意と、確かめたと記録する窓は、結び付けの取り消しを案内し、窓と知らせは取り下げを案内しない。取り下げの窓は、取り下げても結果は P に残ることを先に書く。まだ判断できないときは、記録も取り下げもせずに残す。
- 確かめている試験（#1169。試験の名前と印は HZ-572）：画面 `web/src/labFollowUps/specimenDoubt.acceptance.test.tsx` の「FS-9・HZ-572 医師に出す注意（3.2）」、`web/src/labResults/specimenDoubtNotice.acceptance.test.tsx` の「FS-12・HZ-572 医師の知らせと、確かめたと記録する窓…」（窓と知らせに「取り下げ」が出ない）、`web/src/labFollowUps/specimenDoubt.test.tsx` の「FS-14・HZ-572 指示を取り下げる窓…」。API `LF24_a_withdrawn_instruction_leaves_the_open_list_silently_and_only_undoing_the_resend_tells_that_the_patient_was_contacted`。
- まだ確かめていないこと（#1145）：注意が2つ並んだとき（取り込めていない訂正と前の取消）の読みやすさ、白黒での見分けは、画面の確認で見る。診察画面（LX）で医師が閉じた「取消の理由と、次にすることを読む」を開かないまま確認へ進む場合は、確認する窓の囲みで読む形にしたが、読まれるかは確かめられない。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：SourceMark `DOC17_HZ589_the_notice_of_a_cancelled_link_names_the_documents_that_still_carry_the_value_and_only_those`／ReviewFix `DOC17_HZ589_cancelling_the_link_made_again_to_the_same_patient_also_names_the_documents_filled_under_the_first_link`・`DOC17_HZ589_a_report_moved_between_patients_names_only_the_documents_of_the_patient_whose_link_was_cancelled`。
- まだ確かめていないこと：
  - 記録への引用（M3-06、#535）：引用した検査結果の結び付けが取り消されると、下書きの確定は 409 で止まり、確定した記録を読むすべての場所に「この患者の結果として取り消された（別の患者の結果だった可能性がある）」と、予診の取消と違う言葉の囲みが出る（`record-quotations.md` 6.3・6.5・14.7。`QT07_*`・`QT08_*`・`QT15_*`、通し「QU-5・HZ-528」の2本）。追記の訂正と新しい追記の確定の確かめの窓でも、取り消された検査結果の引用があれば確定を押せず、とれる道（下書きの破棄と、訂正なら追記の取消）を出す（#658。追記訂正画面「HZ-528：取り消された検査結果の引用が保存の応答で分かれば…」・「確定を引用で断られた（%s %d）：…」、追記結果「新しい追記（第1版）では、下書きを破棄して追記し直すよう案内する…」。確定した追記の引用の案内は、追記結果「確定した追記の、取り消された検査結果の引用では…」）。引用した記録の**書き手への知らせはまだない**（同15節の1。本番前の後続チケット。HZ-182）。検査結果の引用の DB の外部キーはなく（別のスキーマ）、アプリの照らしと取り込みの確かめだけで守る。
  - 取消の知らせを画面で既読にする操作（13.7 の［確かめたと記録する］と確かめの窓）は PR #916 で作った。確かめている試験は HZ-546。
  - 取り消した前の患者を、今の患者の LX・LR を開くたびに 7.2 が開く（PR #874 の臨床安全の推奨 R6）。管理栄養士（取り込みの閲覧 `lab_result.import.view` を持たない職員）の読みは、PR #916 で 7.2 の結び付けを生きている結び付けだけに絞り、前の患者の ID・取消の理由・その結び付けでの確認を返さず、前の患者の閲覧の記録も残さないようにした（PR #874 のセキュリティの推奨 R5）。確かめている試験：`tests/Zero.Api.Tests/Orders/Issue534ItemOrderTests.cs` の `R5_a_reader_without_import_view_sees_only_the_live_link_and_not_the_previous_patient_of_an_unlinked_one`（P1 で確認して取り消し、P2 に結び付け直した報告を管理栄養士が読むと、生の本文に P1 の ID と取消の理由がなく、結び付けは P2 の1件だけ、P1 の閲覧の記録が増えず P2 はちょうど1件増える。看護師・医師は今までどおり結び付けの1・2の両方を読む）。照合を受け持つ医師・看護師の読みでは、今も前の患者の閲覧の記録がこの職員の名で残る。開く理由を求める設定では、LR は患者を開いたときに選んだ理由を 7.1・7.2 に付ける（PR #916 のコードレビューの必須 M1）が、7.2 はその理由を前の患者の閲覧の記録にも使う。LX（今日の受付の診察画面から開く）は理由を付けないので、前の患者に今日の受付がないと、7.2 が前の患者の閲覧で 403 になり、今の患者の報告を読めない・確認できないことがある（PR #874 の推奨 R6 のまま。#1092 で 403 が理由の要る患者を全員返すようになったので、画面が誰の分の理由かを言えるが、LX の画面はまだ使っていない）。直す時期は関連する次の変更（architect に確かめる）。管理栄養士の 7.2 には、報告の `subject`（ファイルに書かれた氏名・患者番号など）が今も返る（PR #916 のコードレビューの推奨 R2。返さないか、返す理由を設計 7節に書くかを関連する次の変更で決める）。
  - 取消の知らせ（6.7）は、確認した医師と、その結び付けに対応を指示した医師に出る（#536、`lab-result-followups.md` 6.7。同じ患者への前の結び付けで確認・指示した医師にも出る。#1199。上）。対応の指示があった結果は、担当の職種（看護師・医事職員など）の対応の一覧の `unlinkNotices` にも、確かめるまで出る（`contactedPatient` が真なら目立たせる）。確かめている試験：`LF7_*`（API）。担当の職種の一覧の画面（LF1）は #950 で作った。確かめている試験：対応一覧画面（`web/src/labFollowUps/lf1List.acceptance.test.tsx`）「FS-4・HZ-528 「患者に伝えていた」を先、「中止になった」を後に分け、前の患者の組・対応・取消・取消の時点の記録を、それぞれの知らせの中に出す（値は出さない）」。ほかは HZ-572。対応の指示を介さずに、取り消す前の患者の結果を読んで説明・指導した看護師・管理栄養士には、今も何も届かない（PR #916 の臨床安全のレビューの「既存の問題」。記録への引用 M3-06・栄養指導の記録で、引用・説明した人への知らせを決めるときに扱う）。
- 文書に差し込んだ値（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：結び付けを取り消した後も、前の患者の療養計画書・紹介状に別の患者の値が残る。対策（`documents.md` 6.5・6.7〜6.9）：下書きは確定できない。確定した版は「別の患者の値だった」と返し、渡すための印刷と交付を止める。確認した医師・対応を指示した医師への知らせに、その値の入った文書の版（渡した古い版・取消した文書を含む）を添える。文書は、差し込んだときの結び付けの ID でなく報告と患者で探すので、同じ患者へ結び付け直した後の取消でも、前の結び付けのときに差し込んだ文書が出る。確かめている試験（下書きの確定・確定の後の印）：Finalize `DOC11_HZ588_a_source_changed_after_it_was_inserted_stops_the_finalization_until_it_is_inserted_again_or_removed`／SourceMark `DOC16_HZ589_the_physician_is_told_that_the_link_was_cancelled_but_not_whose_result_it_was`。知らせに出る版は上の SourceMark・ReviewFix の試験と、NoticeAndCandidate `DOC17_K8_HZ589_the_notice_says_for_each_version_whether_it_was_printed_to_hand_out_handed_over_or_went_out_as_a_copy`（対応の一覧の応答に文書の版が出ないことも照らす）。文書の知らせは、医師だけが読む一覧に限り、管理栄養士・医事職員も読む対応の一覧には足さない（DOC-17）。危険事象は HZ-588・HZ-589。文書に差し込んだ値は、同じ患者へ結び付け直すと「今の値」に戻るが、前の結び付けの確認は引き継がない。今の結び付けで医師が確認するまで、渡すための印刷・写し・交付を止める（6.8 の表の7）。確かめている試験（印刷・交付。#550 の C。`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Print `DOC18_DOC19_DOC20_HZ589_when_a_source_changes_after_the_print_the_new_print_the_same_print_again_and_the_handover_stop_and_the_copy_shows_the_state`（結び付けの取消の後に、新しい印刷・送り直し・交付が止まる）／RelinkedPrint `J1_J3_DOC18_DOC20_…`・`J2_DOC18_DOC20_DOC23_…`・`J6_DOC19_HZ596_…`・`J7_DOC19_…`・`J8_…`／OutputRule `DOC18_HZ585_a_review_of_one_of_two_relinked_reports_is_not_enough_to_print_copy_or_hand_over`。もう一度取り消したとき、渡した版・写しを刷った版が、前の結び付けで確認した医師にも知らせで出ること：RelinkedPrint `DOC17_HZ589_the_second_cancellation_…`・`J3_DOC17_HZ589_…`（確かめた範囲は HZ-589）。
- 起こりうること（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`。略号は RecordPrint・RecordPrintSuspicion・RecordPrintNotice・RecordPrintRoleAudit・RecordPrintOrder・RecordPrintExport・RecordPrintDatabase・RecordPrintRule）：検査結果を引用した記録の版を紹介先・開示先に渡した後に、結び付けが取り消され、紙が外に出たことに医師が気づかない。結び付け直しただけで疑いの解けていない値を、印のないまま刷って渡す。取り消した報告と同じ検体の、送り直しの報告を引用した記録を刷り、取消の知らせが来ても、自分が渡した紙のことだと分からない。
- 対策（同）：結び付け直した後と、同じ検体かもしれない別の報告が取り消された後は、医師が確認するまで刷れない（`documents.md` 7.4.2）。確認済みの送り直しは、版の読みの `sameSpecimenUnlinkExists` で刷る前に知らせる（窓の文は下の E1）。刷った事実と、そのとき生きていた結び付けを残し、取り消されたら、刷った医師・確認した医師・指示した医師に、版と写しの目的・日を知らせる。残っている送り直しを引用した版も、その報告の行に出す（同 7.4.4）。
- 確かめている試験（同。番号は `documents.md` 23.2）：
  - 止める・止めない：RecordPrintSuspicion `R3_R4_…`・`R7_…`・`R10_…`・`R14_…`・`R16_…`（止まる）、`R1_…`・`R5_…`・`R6_…`・`R15_…`・`R18_…`（止めない・確認で通る）／RecordPrintRule `R14_HZ528_a_removed_report_of_the_same_order_but_another_collection_day_also_stops_the_print`。
  - 知らせ：RecordPrintNotice `R2_HZ528_…`（2件）・`R8_…`・`R9_…`・`R11_…`（取消と印刷が重なる）・`R12_…`・`R13_R17_…`・`R15_…`・`R19_…`。
  - 操作の順番によらないこと：RecordPrintOrder `DOC37_HZ528_in_any_order_no_suspected_value_is_printed_without_a_review_and_every_doctor_who_printed_is_told`（4つの種）。
  - 途中で止まれば何も残らず紙も返さないこと：RecordPrintRoleAudit `DOC34_HZ528_…`。DB：RecordPrintDatabase `DOC38_HZ528_…`／RecordPrintRule `DOC38_HZ528_even_the_owner_cannot_change_or_remove_the_rows`。書き出し・取り込み：RecordPrintExport `DOC38_HZ528_…`・`DOC38_HZ301_prints_and_the_acknowledgements_of_doctors_who_only_printed_round_trip_unchanged`。
- 残る危険（同）：刷った医師が休み・退職なら読まれない。引用した記録の書き手には直接は出ない（書きかけの記録に残っている報告を引用している書き手にも。`documents.md` 24節の4）。確認済みの送り直しでは、印刷の窓の知らせを読み飛ばせる。同じ検体と見分けられない送り直しには効かない。
- 残る危険（同。逆向きの誤り。PR #1237 の臨床安全 R2）：正しい患者に結び付いていた結果を職員が誤って取り消し、その間に医師が確かめて刷ると、紙には「別の患者の値だった」と出たまま外に出る。後で結び付け直しても、その紙が誤りだったことは、刷った医師にも受け取った人にも伝わらない（取り消されている間の印刷は、結び付けの行を持たない）。
- 対策（画面。#550 の E1。`documents.md` 20.10・20.11）：印刷の窓は、開くときに版を読み直し、結び付けの取消された引用は値ごとのチェックがそろうまで押せず、同じ検体かもしれない別の報告の取消は、開いた直後に見える1行と引用の下の文で知らせる。取消の知らせと確かめの窓に、その結果を載せた文書・記録の版を1版1行で並べ（取り消した版を「最新」と出さない。読めなければ「ないとは限りません」）、刷った医師には印刷したことを、確認・指示の文と分けて書く。訂正の連絡の文は「患者に伝えたことや、渡した紙・写しがあれば」に広げた。
- 確かめている試験（画面。#550 の E1）：
  - 印刷の窓：`web/src/records/recordPrint.acceptance.test.tsx`「#550 E1 DOC-V21 結び付けの取消がある引用…」の5件・「DOC-V25（記録の版の窓だけ）：409 lab-result-unreviewed…」・「409 copy-unlinked-unacknowledged…」・「503 quotation-source-unreadable…」／`web/src/records/recordPrint.test.tsx`「窓を開くときに版を読み直し、開いた後に付いた取消の印（別の患者の値）を、押す前に出す…」。見え方：`web/e2e/record-version-print.e2e.ts`「DOC-V26…」・「DOC-V21・V26：刷る前の知らせの1行が注意の形…」（1366×768 と 1366×660）。
  - 取消の知らせ：`web/src/labResults/unlinkNoticeVersions.acceptance.test.tsx`「#550 E1 DOC-V27…」の7件・「#550 E1 DOC-V28 なぜ自分に出ているか…」の9件（していないことを「した」と書かない）／`web/src/labResults/citedVersions.test.tsx`（取り消した版の札、状態が読めない版、「取消の前に刷った紙」の注意、読めない並び）。窓の見え方：`web/e2e/record-version-print.e2e.ts`「DOC-V27・LI-V22…」（応答は差し替え）。

### HZ-529 値の桁・単位を読み違える

- 起こりうること：`7.40` の末尾の0、`-0.5`、単位が空の値、指数表記（`1e3`）、全角の数字。
- 害：桁のずれた値・別の単位の値で治療の判断をする。
- 対策：値は届いた文字と数の両方を持ち、文字から数への変換は部品の書式の確かめの1か所に限る（4.3 の14・15、5.3）。指数表記・全角の数字は `field-invalid` で拒む。単位は換算せず届いたとおり持ち、空は「単位なし」（NULL にしない）。
- 対策（書き出しの取り込み。#733）：書き出しの取り込みも数を書き出しから入れず、届いた文字（`valueText`）を部品の同じ1か所の変換（`LabResultFieldRules.TryParseNumber`。読み取りと同じ関数）に通して作る。数の書式に通らない文字は `value.invalid`、`valueNumeric` の項目を持つ行は知らない項目として拒む（`tenant-export.md` 20.4）。基準範囲は元の文字を持たないので、小数点以下6桁の10進の文字列で書き、JSON の数は受けない。確かめている試験：`Issue733LabExportTests.Lab_Import_RefusesAResultRowThatCarriesValueNumeric`、`Lab_RoundTrip_AllFifteenLabItemTypesSurviveExportAndImport`（`7.40`・`-0.5`・`0.123456`・`123456789` の文字と数が元と同じ）、細工 v4・v5・v13。
- 確かめている試験：結果取込 `LR1_import_keeps_item_value_text_and_number_unit_reference_dates_and_source_and_round_trips_7_40_minus_0_5_and_empty_unit`・`LR14_comma_control_characters_invisible_characters_…`／結果実装 `LR4_a_rejected_file_changes_nothing_and_is_audited_once_…`（`1e3`）
- 対策（表示。#534、`lab-results-review.md` 6.1〜6.3・13.3・13.4）：不等号つきの値は文字の値で数として扱わない（グラフに点を出さず、比べは `not-compared`）。表示は届いた文字（`valueText`）のまま。数から文字を作り直さない。数はグラフの位置と基準範囲との比べにだけ使う。系列は（検査会社、項目の符号、単位）で分け、単位の違う値を同じ列に並べない（`otherUnitSeries` で別の単位の系列があることだけを知らせる）。
- 確かめている試験（#534。PR #874）：表示訂正 `LV1_series_are_keyed_by_source_item_code_and_unit_so_percent_and_mmol_per_mol_and_empty_unit_never_share_a_column`・`LV2_reference_comparison_uses_only_the_lab_range_with_inclusive_bounds_and_the_lab_flag_is_returned_unchanged_even_when_they_disagree`（LV-20 の部分：`7.40`・`6.20`・`<0.5` が 7.1・7.2 の応答に届いた文字のまま出て、`7.40` の数が 7.4。7.3 の応答と `-0.5`・`0.123456` の文字の形は確かめていない）・`LV3_responses_have_no_target_value_converted_value_or_difference_fields_…`
- 確かめている試験（栄養指導の記録の画面。#1126。略号は「栄養指導の記録の画面」の節）：指導記録「NG-U21（検査の値。…）…」（値は届いた文字のまま出て、「未確認」「訂正あり」「取り込めていない訂正あり」が値のますに出る）
- まだ確かめていないこと：
  - 画面で表と確かめの窓に `7.40` がそのまま出ることを名指しで確かめる試験はない（画面の試験の架空の応答は `7.40` を使い、LS-3 の試験は窓に `7.40` が並ぶことを見ている）。グラフ（`<0.5` に点を出さない）は作っていない（#534 の残り）。
  - LX の「これまで」と LR の列の「単位が違う系列あり（…）」の添え書き（13.3。PR #874 の臨床安全の推奨 R3）は画面に作ったが、画面の試験はない。単位の違う値は並べないので読み違えは起きないが、添え書きが消えると別の単位の経過に気づけない。
  - 検査会社をまたいで前の値を並べる危険は HZ-548。
  - 栄養指導の記録の画面の値の表（#1126）で、単位が値と一緒に出ることを確かめる試験はない。
- O欄への引用（#535）：引用の写しは、届いた値・単位の文字のまま（`7.40` を `7.4` にしない）サーバーが作り、画面も変えずに出す。確かめている試験：`QT02_HZ529_the_copy_is_made_by_the_server_from_the_source_and_kept_with_who_when_and_where`、`QT13_HZ308_HZ529_quotes_removed_quotes_correction_versions_and_a_rewritten_record_round_trip_unchanged`、画面「検査結果の値と単位は届いた文字のまま、予診の単位は表示名で出す…」。

### HZ-581 結び付いていない検査結果を誰が見たかが残らない、患者ごとの監査の検索に出ない

番号は、main と開いている PR が使っていない HZ-581 から振った（#1092）。結び付いていない問診の HZ-609 と同じ型。

- 起こりうること：照合できなかった報告には、ファイルに書かれた氏名・カナ・生年月日と値が見えるが、誰の結果かが決まっていないので、患者の閲覧の記録が残らない。結び付けを取り消した報告では、前の患者の閲覧の記録だけが残り、本当は別の患者（P1'）のものかもしれない結果を見たことが残らない。手の結び付けの並べ（7.4）でも、選んだ患者の記録だけが残り、結果の側の氏名を見たことが残らない。
- 害：漏れの調べで、誰がその結果を見たかを見落とす。
- 対策：生きている結び付けのない報告を 7.4・7.7 で返すたびに、報告を対象にした `lab_report.unlinked_viewed`（患者 ID・氏名・受付番号・値は入れない）を、前の患者の閲覧の記録に加えて残す。生きている結び付けのある報告を 7.4 で別の患者と並べたときは、結び付いている患者の閲覧の記録も残す。記録を書けなければ報告を返さない。**残る危険**：患者 ID で監査を検索するだけでは出ない。報告を対象にして、結び付けの行（`lab-results-import.md` 5.4）と合わせてたどる。
- 確かめている試験：閲覧監査 `A4_LI_V15a_…`（読みごとに1件、氏名・受付番号・値が監査にない）・`A4_LI_V15b_c_…`（取り消した後は前の患者の記録に加わり、結び付け直すと止まる）・`A4_LI_V15d_…`（2件。中身を返さない読みでは残さない）・`A4_LI_V15e_…`（監査を書けないと返さない）／読み実装 `R1_the_link_preview_records_the_view_of_the_report_side_too_unlinked_viewed_without_a_live_link_and_the_linked_patient_with_one`・`R1_a_link_preview_that_returns_nothing_leaves_no_view_record`／読み順番 `A2_A4_A5_in_any_order_every_unlinked_read_is_recorded_once_no_value_reaches_the_clerk_and_each_link_shows_its_own_patient`（種 1092・10921・109211）。変異は2〜3個を一度に入れて流し（PR #1100）、どの試験がどの記録を守るかは、試験が見ている中身から割り当てた（1つずつ外して確かめたのではない）。
- まだ確かめていないこと：患者 ID から、結び付いていない報告の閲覧をたどる監査の検索（HZ-609 と一緒に、本番の監査の運用を決めるときに決める）。受付番号から報告を引く口（7.10）は、患者の情報・値を返さないので監査を残さない。続けて報告を開けば残る。

### HZ-582 応答が届かなかった結び付け・取消を「していない」と読み、別の患者に結び付け直す・違う医師に届いたことに気づかない

`lab-results-import.md` 12節の #713 の候補のうち、結び付け・取消の結果が分からないときの2つをまとめた（取り込みの側は HZ-522）。

- 起こりうること：架空の医事職員が P1' の報告を結び付ける途中で通信が切れる。サーバーでは記録が終わっているか、まだ処理中かもしれない。「結び付けていない」と読んで、もう一度別の患者・別の医師でやり直す。サーバーの送り直しの判定（6.3 の2、6.4 の2）は確認する医師と理由を比べないので、医師を変えて前の `requestId` で送ると 200 が返り、前の医師のまま記録されたことに気づかない。
- 害：選んだつもりの医師の未確認の一覧に出ず、結果の確認が遅れる。直す前の理由が残る。結び付いた患者を取り違えて覚える。
- 対策（画面。13.2 の9）：応答がない・5xx・送り直しの 403・404 では「できていない」と言い切らない。`requestId` は窓を開くたびに作り、同じ窓の送り直しだけが同じものを使う。送信中と結果が分からない間は中身を変えられない。閉じたら報告を読み直し、時刻つきで今の状態（誰が・どの患者に・どの医師で）と「後から記録されることがあります」を出す。送り直しの成功も、記録された結び付けから文を作る。
- 確かめている試験：結付画面「REQ-602・HZ-521・LI-V10：結び付けられたか分からないとき」（(a)〜(e)）／報告画面「REQ-602・LI-V10：取消が断られたとき・取り消せたか分からないとき」／照合実装「取消が 400 で断られて理由を直したら、別の requestId で、直した理由を送る」「…最初の1回で断られたとき」／通し（照合）「REQ-602・HZ-521・LI-V10 の (a)・(c)（結び付け）…」「REQ-602・LI-V10 の (a)・(c)（取消）…」（本物のサーバーで、後から記録された最初の要求の医師・理由が出る）。
- まだ確かめていないこと：**結果が分からない間にロックがかかると、「確かめられませんでした」の知らせが画面ごと消える。** 解いた後は一覧から始まり、その報告を確かめるよう促すものがない（PR #1113 の臨床安全 R9。`UI-6-8` で中身を消す決まりとの兼ね合いがあり、本番前に決める）。サーバーが医師・理由の違う送り直しを断らないことは変えていない。

### 検査結果の表示と医師の確認（#534）

`lab-results-review.md` 15.2 の (a)〜(h) と、PR #874 の臨床安全レビュー（必須 M2）で見つかった1件。試験の略号は「検査結果の取り込みと照合（#533）」の冒頭の段落。

### HZ-540 検査会社の訂正を拒んだ後、検査会社が誤りと分かっている前の値が、今の値・確認済みのまま医師に出続ける

- 起こりうること：検査会社が、識別の欄（患者番号・性別など）を変えた訂正、項目を取り下げた訂正、報告日の戻った訂正を送る。ZERO はファイルごと拒み、報告は前の改訂の値と「確認済み」のまま残る（15.2 の (a)。HZ-522 の「古い値で判断する」の裏側）。
- 害：取り違え（識別が変わる訂正）なら別人の値で、項目の取り下げ・報告日の戻りなら誤りの値で、医師が説明・治療を判断する。
- 対策：拒んだ訂正を子の行に残し、報告に「取り込めていない訂正」の印を付け、確認した医師に既読にするまで知らせる。既読にしても印は残る（`lab-results-review.md` 3.2、5.7、6.10、9節の「訂正を拒んだ後」）。印は文字で、報告の見出し・報告の並び・件数の行・「これまで」の各値（注意の形）・LR の表のます・過去の記録の検査結果の行に出す（13.3・13.4・13.6・13.10）。
- 確かめている試験：表示訂正 `LV18_a_blocked_correction_marks_a_reviewed_report_everywhere_keeps_its_values_and_state_notifies_the_reviewer_until_acked_and_the_mark_survives_the_ack`・`LV18_after_unlinking_a_blocked_report_and_relinking_it_to_another_patient_the_mark_and_a_notice_follow_the_new_link`／確認追加 `LV18_a_doctor_who_reviewed_but_is_not_the_assigned_reviewer_is_notified_of_a_blocked_correction_and_can_ack_it_once`／結果画面「取り込めていない訂正の届いた日は日本時間の日付…（HZ-522）」「報告の並びの印は印ごとに分け…」／時系列の結果「検査結果の報告の行が混ざった応答でも、記録を出し、報告の行を値なしで、状態・訂正・印の文字つきで出す」
- 確かめている試験（画面。PR #916）：LP の取り込めていない訂正の知らせ（左の列の「知らせ（N件）」から開く）。`web/src/labResults/labPending.test.tsx` の「知らせがあれば、どの範囲でも一覧の上に件数の1行を出し、［知らせを開く］で知らせの並びに移る」（どの範囲でも件数の1行が出る、種類ごとの小見出し、`identity-changed` は取り違えの疑いの文に差し替える）・「必須2：…」（窓を出さずに知らせの患者で記録する）。左の列の知らせの件数は `web/src/shell/Workspace.labResults.test.tsx` の「医師の左の列に件数を出し…」。
- 確かめている試験（取り込みと照合の画面。#713）：識別の変わった訂正が届いた報告（取り違えの疑い）を結び付ける・見る・取り消すとき、注意を出す。結付画面「HZ-540・lab-results-review.md 13.12：検体の取り違えの疑いのある報告を結び付けるとき」／報告画面「検体の取り違えの疑い（identity-changed）では、確かめ方と結び付け直さないことの全文を出す（HZ-540）」「…短い注意を窓にも出す（HZ-540）」。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：SourceMark `DOC16_R2_HZ540_a_refused_correction_is_told_while_the_value_stays_current_and_the_same_contents_again_do_not_bring_the_notice_back`。
- まだ確かめていないこと：正しい値を入れる道と印を閉じる操作がない（設計メモ 14節の3）。報告に分ける前に拒んだファイルには印が付かない。グラフの点と読み上げ・「項目ごと」の表は作っていない（#534 の残り）。LP の行の印は名指しの画面の試験がない（HZ-522）。
- 文書に差し込んだ値（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：拒んだ訂正のある報告の値は「今の値」のままなので、文書に印なしで残る。対策（`documents.md` 3.1・5.7・6.7・6.8）：取り込めていない訂正があることを、出所の状態と別に返し、医師が確かめた記録がなければ確定・印刷・交付を止める。確かめた後に別の訂正が拒まれたら、確かめ直しになる。医師が確かめた知らせは、同じ中身の訂正がもう一度拒まれても戻らず、違う中身なら戻って、渡すための印刷・交付をまた止める。写しには「※取り込めていない訂正あり」と刷る。確かめている試験（`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Print `DOC18_K4_HZ540_a_blocked_correction_stops_the_print_until_a_physician_acknowledges_it_and_only_a_different_one_stops_it_again`／CopyPrint `DOC19_HZ540_a_blocked_correction_is_shown_under_the_value_of_a_copy`。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：CopyPaper `DOC19_HZ540_the_paper_of_the_version_read_shows_a_blocked_correction_without_its_value`（窓で見せる紙に印が出て、拒んだ値は出ない）／Copy「DOC-V20（印の種類ごと…）」の「取り込めていない訂正」・「確かめた履歴（acknowledgements）から「※」を作らない…」／CopyMarks「…窓を開いた後に、紙に出る印が変わった…」の組の「取り込めていない訂正」「取り込めていない訂正が取り込まれて、印が消えた」（どちらも刷らずに確かめ直させる）。

### HZ-541 指示した医師でない医師が確認し、指示した医師の一覧から黙って消える

- 起こりうること：医師なら誰でも確認できる（3.3 の【推測】）ので、指示した医師Aの患者の報告を医師Bが確認する（15.2 の (b)）。
- 害：医師Aが、自分の指示の結果が届き確認されたことを知らないまま、次の判断（追加の検査・説明）を漏らす。
- 対策：7.2 の確認の履歴に医師・日時を残し、報告の表示に出す。確認の後に訂正で戻った報告は、前に確認した医師の一覧にも出す。409 `already-reviewed` の文は、自分か別の医師かを分けて書く（13.5）。
- 確かめている試験：確認受入 `LV5_a_correction_of_one_item_returns_a_reviewed_report_to_pending_corrected_for_the_ordering_and_the_previous_reviewer_and_keeps_the_previous_review`／確認追加 `LV5_the_review_history_in_the_report_detail_names_the_value_versions_each_doctor_saw`／結果画面「409 already-reviewed の後は、読み直した確認の履歴から自分か別の医師かを分けて書く（byMe=…）」
- まだ確かめていないこと：指示した医師への知らせは作っていない。本番前に決める（設計メモ 14節の2）。M3-07（#536、`lab-result-followups.md`）では確認の取り下げも作らず、対応の指示は確認する医師を持たない（同 11節の「確認の引継ぎ」）ので、この危険は M3-07 で変わらない。確認の取り下げを作るときの対応の指示の扱いは、同 11節の約束と ADR-0057 の「見直す条件」にある。
- 対策（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：記録の版の印刷は、取消による疑いのない未確認の結果では止めない。止めると、刷るために確認が付き、診ている医師の一覧から消えるため（`documents.md` 23.1）。確かめている試験：RecordPrintSuspicion `R1_HZ541_a_result_nobody_reviewed_is_printed_when_no_link_was_ever_removed`・`R5_HZ541_a_link_to_another_patient_that_was_removed_is_no_suspicion_for_this_patient`・`R18_HZ541_a_report_of_a_different_specimen_is_not_stopped_by_the_unlink_and_its_print_raises_no_notice`。残る危険：取消で疑いが出た結果で止まったときは、刷りたい医師が確認すれば刷れ、診ている医師の一覧から消える。印刷の窓は、止まったときに「確認すると、この結果は、確認する医師の「未確認の結果」から消えます。」と出す（#550 の E1。`web/src/records/recordPrint.acceptance.test.tsx`「DOC-V25…」）が、止めはしない。

### HZ-542 誤って確認すると取り下げられず、一覧から消える

- 起こりうること：医師が見ていない（見たつもりの）報告を確認済みにする（15.2 の (c)）。
- 害：その報告が誰の一覧にも出なくなり、異常値への対応が漏れる。
- 対策：確認はその報告を開いた表示からだけ行い、確かめの窓（LC）に患者の全部の識別・全項目の値・「取り消せません」の文を出し、最初のフォーカスは［やめる］にする（6.5、13.5）。
- 確かめている試験：確認受入 `LV4_reviewing_records_the_reviewing_physician_and_time_removes_the_report_from_pending_and_does_not_change_any_value`／結果照合画面 `LS3_*`（2件。窓に出した値の ID で送る）。最初のフォーカスが［やめる］であることを名指しで確かめる画面の試験はない（PR #874 の画面の確認で手で見た）。
- まだ確かめていないこと：確認の取り下げは作っていない。M3-07（#536、`lab-result-followups.md`）でも作らなかった。本番前に決める（設計メモ 14節の1）。作るときは、取り下げた確認を根拠にした開いた対応の指示の扱い（止めるか印か）を同じチケットで決める（`lab-result-followups.md` 11節の約束、ADR-0057 の「見直す条件」）。それまでは、誤った確認の後に出した対応の指示は、医師が取り下げる（`lab-result-followups.md` 6.5。取り下げの画面は #950）。

### HZ-543 検査会社の印と、ZERO が基準範囲と比べた印を取り違える

- 起こりうること：検査会社の `H` と、ZERO の比べの `within` が食い違う（15.2 の (d)）。
- 害：どちらかを相手のものと読み、異常を見落とす・正常を異常と読む。
- 対策：比べは Orders の中の1か所で、検査会社の印は計算し直さず別の項目で返す（6.2）。画面は別の言葉（「検査会社の印：H」と「基準範囲より上」）・別の見た目・別の置き場で出し、色を付けない。範囲内の値には何も添えず、範囲がない数は「範囲なし」、文字の値は「比べていない」（13.4・13.6）。
- 確かめている試験：表示訂正 `LV2_reference_comparison_uses_only_the_lab_range_with_inclusive_bounds_and_the_lab_flag_is_returned_unchanged_even_when_they_disagree`／結果画面「報告の並びの印は印ごとに分け、緊急の印は注意の形、範囲外は枠のラベルにする…」
- まだ確かめていないこと：報告の表示と LR の表のますでの出し分け（「検査会社の印：H」「範囲なし」「比べていない」）を名指しで確かめる画面の試験はない（PR #874 で画面に作り、撮影で見た）。

### HZ-544 確認の画面を開いた後に訂正・取消・結び付け直しが届き、古い値・古い結び付けのまま確認する

- 起こりうること：医師が LX で報告を開き、確かめの窓を出している間に、訂正の取り込み・結び付けの取消・別の患者への結び付け直しが通る（15.2 の (e)）。
- 害：医師が見ていない値（訂正の値）が確認済みになる。取り消した結び付け・別の患者の結果を確認する。断られたことに気づかず、別の人の値をこの患者の値として読み続ける。
- 対策：ロックの下で `linkNo`・`patientId`・`resultIds` の集合を今と比べ、違えば 409 で何も書かない（6.5 の3〜5、5.4 のトリガー）。画面は、断られた知らせを報告の表示の外（報告の並びの上）に出し、読み直した報告がもうこの患者のものでなければ「この報告は、もうこの患者の結果ではありません。」を足す（13.5。PR #874 の臨床安全の必須 M3）。
- 確かめている試験：確認受入 `LV7_a_review_with_the_result_ids_shown_before_a_correction_arrived_is_409_changed_since_view_and_nothing_is_written`・`LV7_a_review_and_a_correction_sent_at_the_same_time_never_leave_a_reviewed_report_with_a_value_the_physician_did_not_see`・`LV8_reviewing_after_an_unlink_is_409_not_linked_…`／確認DB `LV8_db_*`（2件）／確認順番 `LV16_reviewed_means_every_current_value_was_seen_on_the_live_link_and_unlinked_reports_never_show_in_any_order`／結果画面「確認の間に結び付けが別の患者に移ったら…」「取消だけ（409 lab-report-not-linked）で…」。わざと壊す確かめ（PR #874 の本文）：6.5 の5（値の集合の比べ）を外すと LV7 の2件が落ちた。
- まだ確かめていないこと：409 `lab-report-changed-since-view` の文を画面で起こして見ていない（コードの文を設計の表と照らしただけ。PR #874 の画面の確認の「見ていないこと」）。

### HZ-545 一覧・知らせの行で、ある患者の患者 ID と別の患者の氏名が組み合わさる、別の医療機関の報告・知らせが出る

- 起こりうること：未確認の一覧・取消の知らせ・取り込めていない訂正の知らせの行を組み立てるときに、別の患者の識別情報が混ざる。別の医療機関の報告が出る（15.2 の (f)。HZ-010・HZ-011 の型）。
- 害：別人の結果を開いて確認する。別の医療機関の患者の情報を見る。
- 対策：行は行の患者 ID の患者の今の版から組み、表示が欠けたら応答全体を失敗にする（6.6、7.3）。別の医療機関の報告・知らせは「存在しない」と同じ応答（7節）。
- 確かめている試験：一覧受入 `LV22_*`（2件）・`LV19_*`（3件）／`Issue534MissingBannerTests.cs` の `LV22_when_a_row_patients_banner_is_missing_…`。HZ-010・HZ-011 にも書いた。画面の側（LS-7。PR #916）：LP の行・選んだ行の帯・知らせ・取消の確かめの窓は 7.3 の行の中の組だけから出す。`web/src/labResults/labPending.test.tsx` の「LS-7・HZ-010：…」・「知らせがあれば…」・「必須2：…」（確かめた範囲は HZ-010 に書いた）。
- まだ確かめていないこと：窓の氏名・生年月日を項目ごとに確かめる画面の試験はない。選んだ行の帯に同じ読みの印は出ない（PR #916 の画面の確認の推奨 R3）。選んだ行を報告 ID だけで持つので、読み直しで帯の患者が知らせなしに替わりうる（HZ-556）。

### HZ-546 結び付けの取消の知らせを誤って記録して消し、前の患者への訂正の連絡の判断が漏れる

- 起こりうること：取り込めていない訂正の知らせを片付けるつもりで、隣の取消の知らせを記録する（15.2 の (g)）。
- 害：取消をした報告は前の患者の表・時系列から消えているので判断の入口がなくなり、別の人の検査値を本人の値として伝えたままになる。
- 対策：取消の知らせの記録だけ確かめの窓を出し、前の患者の識別と「元に戻せません」を出し、最初のフォーカスは［やめる］。知らせを種類ごとにまとめる（13.7）。サーバーは、確認していない医師の既読を 403 にする（6.7）。
- 確かめている試験：一覧受入 `LV9_unlinking_a_reviewed_report_removes_it_from_the_previous_patient_and_notifies_each_reviewer_until_acked_and_others_cannot_ack`（サーバーの側）。画面（LV-23 の 13.7 の部分。PR #916）：`web/src/labResults/labPending.test.tsx` の「知らせがあれば、どの範囲でも一覧の上に件数の1行を出し、［知らせを開く］で知らせの並びに移る」（種類ごとの小見出しで取消のまとまりが上、前の患者の組、訂正の連絡の判断を促す文）・「必須2：取り込めていない訂正は窓を出さずに送り、送る患者は知らせの患者。結び付けの取消は確かめの窓（最初のフォーカスは［やめる］）を出してから送る」（取り込めていない訂正は窓を出さない。取消は窓が出て、最初のフォーカスが［やめる］、窓に前の患者の患者ID と「元に戻せません」の文が出て、［記録する］を押すまで送らない。送る `patientId` は前の患者）・「取消の知らせの記録で通信が切れたら、窓の中に文を出し、送り直しは同じ requestId」・「UI-7-6：知らせを記録して知らせごと消えたら、フォーカスを残っている知らせの最初の操作へ、なければ見出しへ移す（body に落とさない）」（PR #916 の画面の確認の必須 M1）。
- 害（同じ検体かもしれない別の報告が残るとき。#1169）：記録は、残っている報告への対応の完了の止めも外す。対応済みの指示は、担当の一覧の先頭から消える。
- 対策（#1169。`lab-result-followups.md` 13.17）：知らせと窓に、残っている報告ごとに、患者に伝えた記録があるかと、読んでいる医師の記録で変わるかを出し、窓のスクロールしない所に、記録すると担当が対応済みにできるようになること・伝え直しの判断・一覧の先頭から消えることを、当てはまる受付番号を名指しして書く。患者の検体でなければ、記録の前に閉じて結び付けを取り消すよう案内する。これらを決める項目が応答になければ記録させない。
  - 誤って記録したときの戻し方（既読は元に戻せない）：残っている報告がこの患者の検体でなければ、その結び付けを取り消す。まだ判断できず、連絡も止めたいなら、開いている指示を取り下げ、この患者の検体と分かったら指示し直す（既読は残っているので、指示し直しても止まらない）。記録する前なら、記録も取り下げもせずに残せば、残っている報告に関わる医師（確認したか、対応を指示した医師）の誰かが記録するまでは、対応済みにできないまま止まる。関わる医師が2人以上いるときは、ほかの1人が記録すると、自分が残していても止めは外れ、自分の知らせは残る。知らせには、このことを書く（「残している間は止まる」と読ませない）。対応済みの指示を担当の一覧に戻す方法はない（HZ-572 の「残る危険（#1169）」）。
- 確かめている試験（#1169。画面と通しの名前の印は HZ-572）：`web/src/labResults/specimenDoubtNotice.acceptance.test.tsx` の「FS-12・HZ-572 …」、`web/src/labResults/sameSpecimen.test.tsx` の「HZ-528・LI-V24：医師への取消の知らせと、確かめたと記録する窓（LP）」（自分が関わる報告の有無で、止めが外れる文が出る・出ない）と、その中の「HZ-546・HZ-572：自分が残していても、ほかの関わる医師が記録すれば担当が対応済みにできることを書き…」（知らせの文。関わる医師の1人の記録で外れることは API の `LF22_only_a_doctor_involved_in_the_resend_releases_the_completion`）、通し `web/e2e/lab-remaining-resend.e2e.ts` の「HZ-572・LI-V22（#1169…）」、API `LF28_*`（知らせの2つの項目と、外れる・外れないの一致）。
- まだ確かめていないこと：窓で Enter を押すと記録されずに閉じること、［記録する］の二度押しで1回だけ記録されることは、試験でなく PR #916 の画面の確認・動作確認で手で見た。記録した取消の知らせを後から読み直す表示はない（置くなら 7.3 を広げるので architect の確かめが要る）。取消の知らせに取り消した職員の職種は出ない（7.3 に項目がない。PR #916 の臨床安全の推奨 R4、見送り）。窓の患者の帯の札は「対象の患者」で、下の文で前の患者だと補っている（札を「前の患者」にするのは、PR #916 の画面の確認の推奨 R4。関連する次の変更で）。

### HZ-547 検査会社が緊急の印を付けなかった危険な値が、範囲外のほかの値と同じ見た目で埋もれる

- 起こりうること：高いカリウムに検査会社の `HH` が付かない（15.2 の (h)）。
- 害：「基準範囲より上」の 1px の枠だけになり、医師が急ぎの対応を漏らす。
- 対策：色を付けない。緊急の目立たせ方は検査会社の P・HH・LL の印に任せる（13.4）。ZERO 独自の閾値を持たないのは、医療機器プログラムに当たらない線を守るため（ADR-0007）。
- 確かめている試験：なし。
- まだ確かめていないこと：院内で独自の「至急の値」を持つか、検査会社からの電話連絡などの運用で補うかは医学的な判断で、オーナーの判断が要る。**本番前に見直す**（PR #874 の臨床安全レビューの「オーナーへの確認事項」）。

### HZ-548 「これまで」の前の値に、別の検査会社の系列の値を並べる

- 起こりうること：同じ患者に2つの検査会社（院内の分析装置を検査会社として登録したものと外注、検査会社の切り替えなど）の結果があり、項目の符号と単位が重なる。医師が LX で報告を開くと、「これまで」に別の検査会社の値が前の値として並ぶ（PR #874 の臨床安全の必須 M2。直す前の実装は系列を符号と単位だけで探していた）。
- 害：符号は検査会社ごとの番号なので、別の検査（または別の測り方）の値を、この項目の前回の値として読み、経過を誤って判断する。REQ-603 の1 の「検査会社をまたいでつながない」が画面で破れる。
- 対策：系列は（検査会社、項目の符号、単位）で分ける（6.1）。画面の「これまで」は、開いた報告の検査会社（7.2 の `source.sourceId`）・項目・単位が同じ系列だけで探す（13.3）。
- 確かめている試験：表示訂正 `LV1_series_are_keyed_by_source_item_code_and_unit_…`（サーバーの系列の分け方）／結果画面「「これまで」は開いた報告と同じ検査会社の系列の値だけ（別の検査会社の同じ符号・単位の値を前の値にしない。6.1・REQ-603 の1）」
- まだ確かめていないこと：LR のグラフ・「項目ごと」の表は作っていない（作るときに同じ鍵で系列を選ぶことを試験で確かめる）。

過去の記録の画面への追記（#534。PR #874 の臨床安全の必須 M1）：時系列の口に検査結果の報告（`lab-report`）を足すと、知らない種類の行をすべて処方として読んでいた過去の記録の画面が応答全体を読めなくなり、検査結果のある患者で記録・処方が1件も出なくなった（見読性。前回の処方・経過を確かめないまま診療を進める）。PR #874 で、検査結果の行を別に読み、値を出さずに状態・訂正・印の文字つきで出すように直した（`lab-results-review.md` 13.10）。確かめている試験：時系列の結果「検査結果の報告の行が混ざった応答でも、記録を出し…」「検査結果を読めない職種で lab-report が除かれた種類に挙がっても、応答を読めなくしない」。まだ確かめていないこと：時系列に新しい種類を足すたびに、古い画面が応答全体を読めなくなる型は残る（画面の読み出しが知らない種類を拒む作り）。時系列の口に種類を足す変更では、その応答を読む画面（過去の記録の画面 H）の試験に新しい種類の行を混ぜる。

### 次回の目安と次の予約（#539）

材料は `next-visit-guide.md` の 15節の4。番号は、先に取り込まれた #534（PR #874）の HZ-540〜548 と重ならないよう HZ-549 から振った（PR #887 の main の取り込みで、はじめに振った HZ-540〜545 を付け直した）。画面（14節）は #539 の画面の PR で足した。画面の試験の略称は、面＝`web/src/nextVisit/nextVisit.exam.test.tsx`、予約＝`web/src/nextVisit/nextVisit.booking.test.tsx`、取違＝`web/src/nextVisit/nextVisit.mixup.test.tsx`（テスト担当が動作確認で書いた、遅れた応答・受付の照らし・二重の送信・同時の変更の試験）、通し＝`web/e2e/next-visit.e2e.ts`。

### HZ-549 別の患者の画面で目安を入れる・取り除く・読む

- 起こりうること：パスの受付と本文の患者が違う、または画面ごと別の患者を開いて目安を入れる。
- 害：別の患者が一覧に載る・載らず、本来の患者の取り漏れが見えない。
- 対策：記録・取り除き・読みは本文・問い合わせの `patientId` を受付の患者と照らし、違えば 409 で何も書かず、拒否を残す（設計メモ 6.1）。気づいた後は `mixup` で取り除き、前の受付の目安に戻る（6.7 の1）。取り違えの受付を取り消したときは、その受付の `withdrawn` も効かなくなる（NV-22。#866）。
- 確かめている試験：目安API `NV4_patient_check_recording_removing_or_reading_with_another_patients_id_is_409_context_mismatch_writes_nothing_and_leaves_a_denial`／目安一覧 `NV10_the_latest_guide_decides_withdrawn_stops_listing_mixup_falls_back_and_walk_in_visits_do_not_hide_the_patient`／目安前 `NV22_HZ202_a_withdrawn_or_mixup_guide_on_a_cancelled_encounter_stops_deciding_and_the_previous_guide_lists_the_patient_again`
- 確かめている試験（画面）：面の「HZ-549 目安の面は、開いている患者・受付にだけ結び付く」の2件（入力中に別の患者へ移ると確かめが出て入力が残らない、送っていた保存の応答が移った後の患者の面・帯に出ない）・「409 next-visit-guide-context-mismatch：…」・「理由の種類に既定がなく、選ぶまで実行できない。…」・「取り違えで取り除くと「未記録」に戻り、…」・「取り消した受付では、…」。取違の「前の患者の目安の読みが、別の患者を開いた後に届いても、…」・「別の受付の目安が返ったら使わず、…（中身を出さない・入力を出さない）」・「［目安を保存する］を続けて2度押しても、…」。
- まだ確かめていないこと：医師が初めから別の患者を開き、その患者の画面と気づかずに入れる誤りは、API でも画面でも止まらない（面の見出しの受付と、帯の患者の表示で気づくことに頼る）。受付を取り消さない取り違えで `withdrawn` を選び誤ると前の目安に戻らない（残る危険。画面は理由の種類を既定なしで選ばせ、効き方を前の目安の日付つきで出す）。

### HZ-550 目安から別の患者で予約を取る

- 起こりうること：目安の受付から予約を取るとき、画面に残った別の患者で予約する。
- 害：目安の患者は予約がないまま残り、別の患者に要らない予約ができる。
- 対策：予約の作成に `sourceEncounterId` を受け、受付の患者と予約の患者が違えば 409 `appointment-source-patient-mismatch` で何も作らず拒否を残す。同じ `requestId` の送り直しでも照らし直す。取り消した受付は 409、受付の日以前の予約は 422（設計メモ 6.6。HZ-204 の型）。
- 確かめている試験：目安受付 `NV13_HZ204_booking_another_patient_from_a_guides_encounter_is_409_source_patient_mismatch_creates_nothing_and_leaves_a_denial`・`NV13_a_resend_with_the_same_requestId_is_checked_again_so_a_mismatched_source_is_409_not_200`・`NV13_a_cancelled_source_is_409_a_date_not_after_the_visit_is_422_and_an_unknown_or_other_clinics_encounter_is_the_same_404`
- 確かめている試験（画面）：予約の「受付一覧から：…押した行の受付 ID を必ず送る。…」・「「次回の目安・予約なし」の一覧から：…」・「409 appointment-source-patient-mismatch：…」・「未記録・読めないときは…どれでも受付 ID は送る」、通しの「HZ-550：…」（途中で受付 ID を別の患者のものに書き換えると、サーバーが断ってどちらの患者にも予約ができず、画面は入力と送信を止める）。取違の「前の患者の受付・目安の読みが、同じ読みの別の患者の段を開いた後に届いても、…」・「別の受付の目安が返ったら使わず、…（目安の日の候補も出さない）」・「［予約する］を続けて2度押しても…」・「結果が分からない予約は、…」・「種 …：開く・遅れた読みが届く・予約する、の順番を入れ替えても、…」（種 539・999・20261222）。
- まだ確かめていないこと：なし。

### HZ-551 一覧の行・受付一覧の次の予約が、別の患者の事実と組み合わさる

- 起こりうること：一覧の行の識別情報・区分・取り消し・目安、受付一覧の `nextAppointment` が、並びの位置のずれなどで別の患者のものになる。
- 害：別の患者に電話する。予約があると見誤って帰す。
- 対策：3つの読みの結果を患者ID・受付ID を鍵にして組み合わせる（設計メモ 6.5・6.8。HZ-010 に結び付ける）。重ねて読む受付の集まりは、渡した受付の部分集合でなければ例外で止める。
- 確かめている試験：目安一覧 `NV18_HZ010_every_list_row_carries_its_own_patients_identity_category_cancellation_target_date_and_encounter_even_after_a_correction`／目安受付 `NV19_HZ010_each_encounter_row_shows_the_next_appointment_of_its_own_patient_and_the_same_reading_neighbour_without_one_shows_null`／目安前 `NV21_HZ010_prior_and_later_guides_come_only_from_the_encounters_own_patient_not_from_other_patients_or_another_clinic`・`NV22_f_in_one_list_call_X_with_a_live_withdrawn_stays_unlisted_and_Y_with_a_cancelled_withdrawn_is_listed_regardless_of_others_cancellations`
- 確かめている試験（順番）：目安順 `ORDER_patient_check_guides_and_bookings_never_cross_patients_or_clinics_and_versions_are_append_only_in_any_order`（種 887・8871・88711、各40手。毎手、一覧の行の受付がその行の患者の受付であることも見る）
- 確かめている試験（画面）：予約の「診察の後の行だけに、…」・「選んだ行の帯に、…」・「条件・設定の日数・人数を一覧の上に出し、…区分と取り消した予約を行の患者のものとして出す」、通しの「REQ-605 の5・HZ-010・HZ-551・HZ-554：…」（同じ読みの2人のうち、取り消した患者の行だけが「予約を取り消した」になる）。氏名・カナの長い患者がいる日に、受付一覧の状態の列の目安の印が右の端で切れないこと：`web/e2e/reception-first-view.e2e.ts` の「…診察の後の行に次回の目安の印があり、氏名・カナの長い患者もいる日（#539）に、…」（1366×768・1366×660・1920×1080）。
- まだ確かめていないこと：受付一覧の `nextAppointment` は、順番を入れ替える試験では見ていない（NV-19 の決まった場面だけ）。

### HZ-552 予約を取り消して取り直していない、または別の用件の予約・受診で、定期の受診の取り漏れが一覧から消える

- 起こりうること：予約の取り消しを「予約あり」と数える。目安の日より前に済んだ別の用件の予約（来院・受診済み）、予約なしの別の用件の受診で、「予約あり」「受診済み」とみなす。
- 害：予定した受診の取り漏れが一覧に載らず、受診が途切れる（HZ-202・HZ-216 の型）。
- 対策：数えるのは基準の日より後の予約済み・来院せずの予約だけ。取り消しは `cancelled` の区分で載せ、取り直すと消える。予約のない受診は判定に使わず、目安の後の受診の日を一覧に出す（設計メモ 3.3・6.7 の2）。
- 確かめている試験：目安一覧 `NV7_HZ202_a_patient_who_cancelled_and_did_not_rebook_is_listed_as_cancelled_with_the_last_cancellation_and_disappears_after_rebooking`・`NV8_REQ512_4_noshow_and_an_appointment_restored_by_encounter_cancellation_count_as_booked_but_a_visited_appointment_does_not`・`NV9_HZ216_same_day_appointments_do_not_count_a_preexisting_later_booking_counts_until_visited_and_any_kind_counts`
- 確かめている試験（取り消した受付・画面）：目安前 `NV22_HZ202_a_withdrawn_or_mixup_guide_on_a_cancelled_encounter_stops_deciding_and_the_previous_guide_lists_the_patient_again`（取り消した受付の「出さない」が効き続けない）／通しの「REQ-605 の5・HZ-010・HZ-551・HZ-554：…」（予約を取り消すと一覧に「予約を取り消した」で載り、取り直すと消える）／面の「入力中→保存：…」（保存の後に目安と次の予約の日・種類を並べる）。
- 残る危険（予約の後に目安を早めた場合。PR #999 の臨床安全の推奨 R3）：予約を取った後に医師が目安を早い日に変えても、予約は前の日のまま残り、「予約あり」なので一覧に載らない。気づく手がかりは、目安を保存した後の面・受付一覧の行と帯・予約を作る段に、目安の日と予約の日が並んで出ることだけ（差や「遅い」の言葉は出さない。設計メモ 14.8）。
- 対策（台帳の患者。#561）：同じ規則で、継続管理の対応候補にも出る（目安の日から決めた日数の後。既定は使わない）。どちらの一覧にも同じ患者が出ることの危険は HZ-249。
- まだ確かめていないこと：別の種類の予約（診察でない予約）が予約済みのあいだは載らない（15節の2。残る危険。受付一覧の行には予約の種類を出さず、選んだ行の帯と予約を作る段に出す）。目安の後の予約に来なかっただけの患者は本体のどこにも出ない（REQ-512 の4 の決定どおり。HZ-201）。

### HZ-553 別の日・別の用件の受診で目安を保存する・出さないにして、前の目安が一覧の元でなくなる

- 起こりうること：かぜの内科の受診で「未記録」を埋めようとして目安を保存する、`withdrawn` にする。同じ日の別の受付の `withdrawn` が別の医師の「記録」を打ち消す。
- 害：前の日の糖尿病内科の目安の取り漏れが一覧から消える。
- 対策：同じ日は「記録」を `withdrawn` より先に選ぶ（6.7 の1）。目安の読みに `priorGuide`・`laterGuideBaseDate` を返し、画面で打ち消される前の目安の日を見せる（7.1・14.2・14.3）。
- 確かめている試験：目安一覧 `NV10_on_the_same_day_a_set_guide_beats_withdrawn_even_if_withdrawn_was_recorded_later_two_sets_pick_the_earlier_target_and_all_withdrawn_is_not_listed`／目安前 `NV20_prior_guide_is_chosen_like_the_list_mixup_skips_withdrawn_stops_same_day_set_wins_two_sets_take_the_earlier_and_its_own_guide_is_never_used`・`NV20_later_guide_base_date_is_the_newest_later_day_with_a_set_or_withdrawn_guide_ignoring_mixup_and_the_same_day`
- 確かめている試験（画面）：面の「未記録：決め方に既定がなく、タブ・見出し・帯に「未記録」と前の目安を出す…」・「理由の種類に既定がなく、…種類ごとに効き方を前の目安の日付つきで出し、…」・「前の目安が同じ日の別の受付の「記録」なら、…」・「入力中のまま確定の窓を開くと、…」・「取り消した受付に「出さない」が残っていても、帯は…」、取違の「結果が分からない取り除きは、…同じ理由の種類で確かめ直す」、通しの「V-07・UI-7-1：…記録の確定の窓で…」（3件）・「V-07・UI-7-1：…訂正の確定の窓でも…」（2件）（開いた直後から結果が分からないときまで、対象の患者・次回の目安の行・操作のボタンが送らずに見える）。
- 残る危険（入力したまま記録を確定した場合。PR #999 の臨床安全の推奨 R3）：目安を入力したが保存せずに記録を確定すると、目安は残らず、前の目安か「未記録」のままになる。確定の帯と確定の窓に注意の形で「保存していません。確定しても目安は残りません。」と出すが、確定は止めない（目安は確定の後でも保存できる。設計メモ 14.3）。
- まだ確かめていないこと：別の日の受付で別の医師が `withdrawn` にすると前の目安に戻らない（残る危険。ADR-0051 の見直す条件）。医師が「出さない」にした受付は、受付一覧の行・帯と予約を作る段では「次回の目安：未記録」と出て、入れ忘れと見分けられない（残る危険。`next-visit-guide.md` 14.4。医事職員は医師の指示で予約を取るかを決める。本番前に、受付の要約に取り除きの種類を足すかを決めて記録する）。

### HZ-554 設定が読めない・ないときに、過ぎた患者が一覧から消える

- 起こりうること：`orders.next_visit_guide.overdue_after_days` がない・壊れている。
- 害：一覧が出ない、または過ぎた患者が隠れる。
- 対策：一覧は設定によらず全員を返し、設定は「過ぎた」の印だけに使う。読めない設定は `settingState = unreadable` で知らせ、印を付けない（設計メモ 3.6）。
- 確かめている試験：目安一覧 `NV11_REQ605_5_without_the_setting_nobody_is_overdue_and_with_14_days_the_boundary_is_14_true_13_false_and_overdue_rows_come_first`・`NV11_an_unreadable_setting_still_returns_the_rows_with_setting_state_unreadable_and_no_overdue_mark`
- 確かめている試験（画面）：予約の「条件・設定の日数・人数を一覧の上に出し、…」（設定ありで日数・人数とまとまりを出す）・「設定が %s：…」（なし・読めないを別の文で出し、どちらでも全員を出す）・「画面が知らない条件の符号は、…」・「空・失敗・権限なしを別の文で出す。…」。設定の書き出し・取り込みの境目（365 を通し 366 を拒む）：`tests/Zero.Api.Tests/TenantExport/Issue534OrdersSettingExportTests.cs` の `Setting_Import_AcceptsTheUpperLimitOfEachDefinitionAndRejectsOneAboveIt`。
- まだ確かめていないこと：設定がある日数で「過ぎた」患者が出る形を、実際のアプリの通し試験では見ていない（画面の試験の作った応答だけ）。

### HZ-580 同時の変更で、別の医師が入れた目安が、知らせなしに消える

番号は、#536 の HZ-570〜579 の続きから振った。

- 起こりうること：医師 A が目安の欄を開いているあいだに、医師 B（または別のタブの自分）が目安を変える。A の画面が読み直されて版の番号だけが新しくなると、A の保存が 409 にならずに通り、B の目安とメモを置き換える（PR #999 のコード M1・臨床安全 S1・動作確認 M1 で見つかった）。保存の前に頼んだ古い読みが後から届き、保存した目安が画面で古い値に戻る形もある。
- 害：B が決めた受診の時期とメモが、誰も気づかないまま失われる（前の版は履歴に残る）。予約が誤った時期になる。
- 対策：サーバーは、送られた版の番号が今の版と違えば 409 `next-visit-guide-changed` で何も書かない（設計メモ 6.2）。画面は、欄か取り除きの窓を開いているあいだ・送っているあいだは読み直しを当てず、開いたときの版の番号で送る。409 の後は、今の目安を読み終えてから、誰が変えたかと今の目安（メモがあればそのこと）を見せ、次の保存をさせる。知らせは次に押すボタンと一緒に見える位置に出す（14.2）。
- 確かめている試験：目安API `NV5_two_saves_with_the_same_expected_version_at_once_let_only_one_through_and_the_other_is_409_changed`、`tests/Zero.Api.Tests/Orders/Issue539GuideRecordedByMeTests.cs`（今の版を記録したのが読んだ本人か）。
- 確かめている試験（画面）：取違の「HZ-580 ほかの医師の変更を、知らせずに置き換えない…」の全件（欄を開いただけ・値を入れた後の読み直し、保存の後に届いた古い読み、［入力をやめる］の後の読み直し、確かめ直しで古い版が返る場合）、面の「409 next-visit-guide-changed：…」と、先に変えた人ごとの文・「409 の後、今の目安を読み終えるまで、…」、通しの「UI-6-2・UI-7-6・HZ-580：…」（1366×768・1366×660）。
- 残る危険：知らせを読まずに［目安を保存する］をもう一度押せば、B の目安を置き換える（止めない。前の版は履歴に残る）。

### HZ-555 LP・知らせで選んだ報告が、開く前にその患者のものでなくなり、LR が知らせなしに同じ患者の別の報告を開く

- 起こりうること：医師が未確認の結果の一覧（LP）を開いたまま、医事職員が報告 X（P1。検査会社の緊急の印 HH のカリウムなど）の結び付けを取り消す、または別の患者に結び付け直す。医師が古い一覧の X の行（または取り込めていない訂正の知らせ）で［結果を開く］を押すと、P1 は開くが、7.1 の表に X がないので、LR は採取日のいちばん新しい P1 の別の報告 Y を知らせなしに開く（`LabResultsScreen` の `choose`）。PR #916 の臨床安全・コードレビューの推奨 R1、動作確認の推奨1で見つかった（動作確認では、患者 13 の 12/01 の報告を取り消して別の患者に結び付け直した後に古い行から開き、13 の 11/15 の別の報告が開いた）。
- 害：医師が Y を「一覧で選んだ緊急の結果」と読み違える（「カリウムは高くなかった」と受け取る）。Y が未確認なら、そのまま Y を確認する流れにもなる（窓には Y の値が出るので、確認の中身は Y として正しい）。別の患者の結果は出ない（LS-1・LS-4）。設計メモ 13.6 の注の「LP で選んだものと違う報告が開くことはない」が破れる。
- 起こりうること（入口が増えた。#1145）：医師が取消の知らせを読んで、残っている報告 X を職員が取り消した後に、同じ知らせの［受付番号 … の結果を開く］を押す。知らせを読んだ人が X を取り消すので、ちょうど起きやすい。
- 対策（#1145。`lab-results-review.md` 13.7）：渡された報告が 7.1 の表にないときは、どの報告も開かず、右の面に「選んだ結果は、もうこの患者の結果ではありません（結び付けが変わりました）。別の報告は開いていません。」を出してフォーカスを移す。［読み直す］でも別の報告を自動で開かない。職員が報告を選んだら消す。LP の行・2種類の知らせ・過去の記録のどこから開いても同じ（同じ `LabResultsScreen` の口）。
- 確かめている試験（#1145。略号は「検査結果の取り込みと照合（#533）」の節の #1145 の並び）：残送結果画面「HZ-555・LI-V26（ほかの報告がない場合を含む）：渡された報告が、もうこの患者の結果にないとき」の3本／通し（残送）「HZ-555・LI-V26…」（本物のサーバーで、知らせを開いた後に X を取り消す。ほかの報告がある場合）。
- まだ確かめていないこと：LP の行・取り込めていない訂正の知らせ・過去の記録から開いたときは、同じ口を通ることをコードで見ただけで、入口ごとの試験はない。

### HZ-556 LP の選んだ行の帯の患者が、読み直しで知らせなしに別の患者に替わる

- 起こりうること：LP の選んだ行は報告 ID だけで持つ（`selectedId`）。医師が報告 X の行（P1）を選んだ後、同じ医師が確認する別の患者 P1′ に X が結び付け直され、読み直す。X の行は P1′ の行として残り、選んだ行の帯は P1′ の組に替わるが、13.9 の「選んだ結果は一覧にありません」の知らせは出ない。PR #916 の臨床安全の推奨 R2 で見つかった。
- 害：医師が帯を P1 のつもりで読み、［結果を開く］で P1′ を開く。設計 13.7 の「読み直しで並びが変わっても帯の患者を変えない」が破れる。［結果を開く］の後は、帯2の切り替えの知らせ（「患者を切り替えました」）と LR の見出しで P1′ と分かるので、今は確認の取り違えにはつながりにくい。
- 対策：まだない。案：選びを `(reportId, patientId)` で持ち、読み直しで患者が替わったら選びを外して 13.9 の文を出す。
- 確かめている試験：なし（`web/src/labResults/labPending.test.tsx` の「13.9：読み直しで選んだ行が消えたら選びを外し、そのことを知らせる」は、行が消えた場合だけを確かめる）。
- まだ確かめていないこと：上の対策と、読み直しで選んだ報告の患者が替わる場合の画面の試験。直す時期：関連する次の変更で。

### 処方箋に刷る医療機関の届け出た情報（#910。M3-12a）

材料は `prescription-slips.md` の 11節の HZ-566 の案。発行そのものの危険（HZ-560〜565）は、次の「処方箋の印刷と交付」にある。

### HZ-566 医療機関の情報が空・誤って刷られる、別の医療機関の情報が刷られる

- 起こりうること：処方箋の「保険医療機関の所在地及び名称」「電話番号」「都道府県番号」「医療機関コード」が、記録されていないまま・形の誤った値のまま刷られる。別の医療機関の情報が読み出されて刷られる。
- 害：薬局が医療機関を取り違える・問い合わせ先が分からない。請求の医療機関コードが合わない。
- 対策：届け出た情報は Access の版の表（`access.facility_profile_version`）に追記だけで持ち、書けるのは `settings.update` を持つ管理者だけ（3.10・8.2）。値の形は型（`PrefectureCode`・`MedicalInstitutionCode`）と API の境界と DB の CHECK の両方で拒む（5.7。名称・所在地の制御文字も DB で拒む）。期待の版の食い違い・頼みの ID の使い回しは 409 で何も書かない。医療機関の分離は Access の文脈の照会の共通フィルタと行単位のセキュリティの二重（5.7）。情報がなければ処方箋の発行を 409 `slip-not-printable`（理由 `facility-profile-missing`）で止め、刷った版の ID を発行に残す（3.10。#541）。
- 確かめている試験：医療機関情報 `PS27_without_a_version_the_read_is_404_and_the_admin_records_version_1_then_2_and_reads_the_latest`・`PS27_malformed_values_unknown_fields_and_missing_fields_are_400_and_nothing_is_written`・`PS27_only_the_admin_can_read_or_record_and_a_refused_request_writes_nothing`・`PS27_an_expected_version_that_is_not_the_current_one_is_409_without_the_stored_values_and_writes_nothing`・`PS27_resending_the_same_request_id_returns_the_same_version_and_changing_its_content_is_409_request_id_reused`／医療機関情報頼みID `PS27_another_admin_of_the_same_tenant_reusing_a_request_id_is_409_request_id_reused_and_writes_nothing`・`PS29_another_tenants_admin_reusing_this_tenants_request_id_records_its_own_version_1`／医療機関情報DB `PS27_the_database_refuses_malformed_prefecture_institution_code_phone_name_and_address_from_the_app_connection`・`PS27_the_app_connection_cannot_update_delete_or_truncate_a_recorded_version`・`PS27_the_database_keeps_the_version_chain_consecutive_and_unique_per_tenant`／医療機関情報分離 `PS29_each_tenants_api_read_shows_only_its_own_current_version`・`PS29_each_tenants_directory_get_current_returns_only_its_own_current_version`・`PS29_get_version_with_another_tenants_version_id_returns_null_and_with_its_own_returns_that_version`・`PS29_a_tenant_without_a_version_reads_404_and_null_while_another_tenant_has_one`・`PS29_row_security_alone_hides_the_other_tenants_rows_from_the_app_role_and_refuses_writing_them`・`PS29_another_tenants_admin_cannot_add_a_version_to_this_tenant_and_its_own_record_starts_at_version_1`／医療機関情報出入 `PS27_export_a_value_the_api_would_refuse_is_refused_on_import_too`／処方箋保険（#541）`PS27_a_tenant_without_its_facility_profile_cannot_print_until_an_administrator_records_it`・`PS29_each_tenant_prints_only_its_own_facility_and_never_borrows_the_other_tenants`
- 確かめている試験（順番）：医療機関情報順 `PS29_in_any_order_each_tenant_reads_only_its_own_latest_version_and_recorded_versions_never_change`（種 910・91001・20261217）
- 確かめている試験（画面。#996、17.10）：医療機関情報画面「まだ登録されていなければ、処方箋を印刷できないと知らせ…」・「変えた欄にだけ「変更あり」と今の内容を出し、別の職員が先に変えたら、入力を残したまま今の版を読み直す」・「結果が分からないときは、同じ要求の ID で送り直す…」・「変える権限がなければ、読むだけの欄にし、保存のボタンを出さない」／処方箋画面実装「医療機関の情報が未登録（サーバーの見本の facility は null）でも、処方の中身と刷れない理由を出す」。
- まだ確かめていないこと（画面。#996）：別の職員が先に変えた後にそのまま保存すると、自分が触っていない欄も、画面に残った前の値で書き直す（保存は全部の欄を送る。欄に「変更あり」と今の内容は出る。送る値までは試験で見ていない）。
- まだ確かめていないこと：医療機関コードの検証番号の規則は、出典で確かめられるまで当てていない（5.7）。届け出た値そのものの正しさ（地方厚生局への届け出と合っているか）はソフトでは確かめられない（管理者が記録する）。

### 処方箋の印刷と交付（#541・#996。M3-12c・M3-12d）

材料は `prescription-slips.md` の 11節の表と、17.18 の表（#996 で足す分）。API・DB・書き出しは #541、画面（処方箋の画面、印刷用の要素、始末の窓、対応待ち・この患者の処方箋の一覧）と、画面のための API（`previewDigest`・8.4 など）は #996 で作った。「処方箋画面」「処方箋画面実装」の試験は偽の API で画面だけを確かめたもので、本物のサーバーとつないで確かめたのは「通し（処方箋）」「通し（処方箋残り）」と「通し（症例）」の場面10。前の日の受付は通し試験の準備の API で作れず、通し試験のブラウザは DB に届かないので、前の日の受付の画面を本物のサーバーとつないで繰り返し流れる試験はない（PS-V11 (a)(c)・V16・V19・V20 の前の日の分。自動の V20 は 8.1 の応答の印と日付を差し替えて見え方だけを見る）。これらは #1086 で、手元の DB の受付・確定・発行の日時を過去へずらし、本物のサーバーとブラウザで一度だけ確かめた。

### HZ-560 古い版・取消した処方・訂正中の処方の処方箋を刷る・渡す、印刷の後の訂正・取消が医事職員に届かない

- 起こりうること：訂正の前の版・取消した処方・訂正中の処方の処方箋を刷る、古い紙を渡す。印刷の後の訂正・取消（とくに受付の日と違う日の訂正）に医事職員が気づかず、古い紙について薬局に連絡しない。院内へ訂正した版を画面が院外と表示し、古い紙を今も有効と読む（#996、PR #1001 の臨床安全の確かめ）。
- 害：患者が誤った量・取りやめた薬で調剤を受ける。
- 対策（`prescription-slips.md` 3.8・4.3・7.1・7.3・8.3）：発行は、処方の勧告ロックの下で今の確定版かを確かめる（409 `version-not-latest`・`prescription-cancelled` など）。訂正中は発行も、発行の送り直し（同じ `requestId`）も、交付の記録も止める（HZ-141）。送り直しで写しを返すのは、その紙が今の紙（`current`）で、処方が訂正中でないときだけ（7.1 の手順3）。交付の記録は今の紙（`current`）だけ。印刷の後に訂正・取消すると、受付一覧の印と、受付の日をまたぐ一覧（`GET /api/prescription-slips/attention`）に、始末を記録するまで出し続ける。交付の記録があるかどうかは問わない。画面（#996。17.1・17.2・17.5・17.6・17.9）：処方の見出しに今の版の院外・院内を出し、院内へ訂正・取消した処方では、刷れない理由を1行だけにして、刷る操作と見本を出さず、紙ごとの始末の案内を出す。紙の状態を4つの言葉で出し、［渡したと記録する］は今の紙にだけ置く。窓を開いている間の訂正・取消は、何も発行していないことと、次にすることを知らせる。受付一覧の行の印・見出しの件数・「処方箋の対応待ち」の一覧で知らせる。
- 確かめている試験：処方箋発行 `PS02_a_draft_only_a_cancelled_and_an_inside_prescription_are_not_printed`・`PS02_a_prescription_whose_reception_was_cancelled_is_not_printed`・`PS03_PS05_a_version_replaced_by_a_correction_is_not_printed_and_the_corrected_version_is`・`PS05_the_old_version_id_of_a_cancelled_prescription_is_not_printed_even_after_it_was_printed_once`・`PS04_a_prescription_with_an_open_correction_is_not_printed_until_it_is_discarded_or_finalized`・`PS08_resending_after_the_slip_stopped_being_current_does_not_return_the_document`・`PS08_PS04_resending_while_a_correction_is_open_returns_no_document_and_the_same_slip_comes_back_after_it_is_discarded`／処方箋交付 `PS20_handing_over_the_current_slip_keeps_who_and_when_resending_is_200_and_a_second_handover_is_409`・`PS21_a_replaced_an_outdated_a_cancelled_and_a_settled_slip_cannot_be_handed_over_and_the_state_is_told`・`PS30_correcting_or_cancelling_a_printed_prescription_marks_only_its_encounter_whether_or_not_the_handover_was_recorded`・`PS30_PS31_after_a_correction_to_inside_dispensing_the_old_slip_is_listed_and_settling_it_clears_the_marks`・`PS31_settling_the_old_slip_clears_the_mark_even_without_a_recorded_handover_and_printing_the_new_version_alone_does_not`・`PS34_a_slip_cannot_be_handed_over_while_the_prescription_is_being_corrected`・`PS34_after_the_correction_is_finalized_the_slip_is_outdated_and_only_a_settlement_can_be_recorded`／処方箋DB `PS32_db_a_settled_slip_cannot_be_handed_over_and_handover_and_settlement_name_the_patient_of_the_slip`／処方箋一覧 `PS33_a_prescription_of_yesterday_changed_today_appears_until_the_old_slip_is_settled_and_the_new_version_is_printed`・`PS33_prescriptions_of_another_tenant_do_not_appear`・`R8_two_patients_with_the_same_name_are_told_apart_by_number_and_birth_date_on_their_own_items`／処方箋順番 `PS40_in_any_order_slips_point_to_the_current_version_states_and_marks_follow_the_rules_and_patients_never_cross`
- 確かめている試験（#996）：処方箋患者一覧 `PS49_the_same_prescriptions_as_the_visit_list_appear_newest_visit_first_and_no_drug_or_dose_is_returned`（院内へ訂正した処方が「院内・始末が要る」、取消した処方が「取消・始末が要る」と返る）／処方箋見本照合 `PS50_every_other_refusal_comes_before_the_comparison_and_the_digest_of_an_unprintable_prescription_is_null`（訂正中・古い版・取消は、要約値の食い違いより先に、それぞれの理由で止まる）／処方箋画面「PS-V10（偽の API。入口は受付一覧だけ。1366×768 の見え方と、ほかの2つの入口は通し試験）HZ-560・HZ-561：%sした処方は、院外と出さず…」（院内へ訂正・取消の2通り）・「PS-V4（4つの言葉。白黒の見分けは画面の確認）：…」・「窓を開いている間に医師が取消した（prescription-cancelled。17.6 の R3）：…」・「窓を開いている間に処方が訂正された（version-not-latest。%s）：…」・「HZ-561（印の文字と行だけ。注意の形は画面の確認）：%s受付の行の状態の列に…」（受付一覧の印）・「PS-V6（偽の API。件数・失敗・呼ぶ口だけ。…）：…」（見出しの件数。読めなければ前の件数を残さない）／処方箋画面実装「HZ-560：交付が訂正中で断られ、読み直しにも失敗して紙の行が消えても、「渡さずに医師に確かめて」を出してフォーカスを移す」
- 対策と確かめている試験（訂正・取消の画面。#1071、`prescription-slips.md` 17.5、`prescriptions-ui.md` 14.5・14.7）：刷った処方を訂正・取消した直後に、診察画面で医師に古い紙のことと次にすることを出し、［処方箋の画面を開く］を置く（回の番号「（第1回）」は書かない。14.19 の1）。訂正の確定の窓は、院外・院内の変更を版の文と変更の表の先頭に出す。略し方は HZ-007。訂正「HZ-560・HZ-561：刷った後に%s直後（printedSlipAffected が真）…」・「HZ-560・HZ-561：%sが、古くなった紙がない…」（各3通り。PC-V12）・「PC-V2b …」・「PC-V2b (4) …」／通し「PC-V2：1366×…」
- 確かめている試験（#1086）：通し（処方箋残り）「PS-V10・HZ-560・HZ-561：院内へ訂正した処方は、左の列・受付一覧・対応待ちのどの入口から開いても…」（1366×768。取消した処方は受付一覧の入口だけ）・「PS-V6・HZ-560：…」（見出しの件数が自動の読み直しで増え、読めなければそう出る。自動では一覧の閲覧の記録を積まない。人の操作をせず自動の読み直しだけを回して、画面の無操作のロックがかかる）
- まだ確かめていないこと：受付一覧の行の印（始末が要る・刷り待ち）を本物のサーバーとつないで見る試験はない。件数の自動の読み直しがサーバーの無操作の時刻を進めないことは、通し試験では見ていない（API の試験 `Reading_the_count_neither_extends_the_session_nor_writes_an_audit_entry` が確かめている）。印の注意の形と白黒の見分けは画面の確認で見る。残り：すでに渡した紙を薬局が使うことは、ソフトでは止められない（連絡を促すだけ）。

### HZ-561 再発行・訂正後の発行で紙が2枚出回り、二重に調剤される。新しい版が刷られず患者が処方箋なしで帰る

- 起こりうること：元の紙と新しい紙が同時に出回る。再発行で使用期間が延びる。訂正の後の版を刷り忘れる。疑義照会で薬局が変えた量で調剤を済ませた後に、知らせを消すためだけに要らない処方箋を刷る。刷らない件の知らせが積もり、本当に始末の要る件が埋もれる。前の日の受付の、一度も刷っていない処方（医師が渡さないことにした、停止中に手書きで渡した、など）を後から初めて刷り、何か月も前の処方が、今日の交付年月日の有効な処方箋になる。紙に「再発行」の印がなく、薬局も古い処方と気づけない（#996、PR #1046 の臨床安全の S3）。院外から院内へ訂正した後、古い紙と院内の薬で二重に渡る。2つの端末が同じ処方の再発行を同時に進め、紙が1枚余分に出る。前の日の紙をなくした患者に、その受付から再発行する入口がなく、新しい処方で出し直した「第1回」の紙と前の紙が両方有効に見える。再発行の備考で、同じ日の別の処方の紙まで使えないと薬局が読み、薬が欠ける（ここまでの4つは #996 で足した。17.18）。
- 害：二重の調剤・過量。または薬が渡らない。古い処方が調剤されると、その後にやめた・変えた薬や量が渡る。
- 対策（3.6・3.7・3.13・4.3・5.4・7.7）：発行は処方ごとの番号の鎖で、2枚目からは区分が要る（紙に「再発行（第N回）」と、前の処方箋を使わない旨の備考を刷る。備考は、同じ版の再発行では「同じ処方の、この紙より前に発行した処方箋（第N回まで。直前の発行の番号 …）は使用しないでください。」、訂正の後の発行では「同じ処方の、先に発行した処方箋は使用しないでください。」。日付でなく直前の発行の番号で指し、「同じ処方の」で別の処方の紙と分ける。#996 で変えた。6.6）。同じ版の再発行は交付年月日を変えられない（DB の CHECK）。古い版の紙は、同じ版の再発行で置き換わっていた紙も含めて、始末を1枚ずつ記録するまで知らせる。訂正の後の版を刷っていないことも知らせる（`newVersionPending`）。新しい紙が要らないときは、医師だけが版ごとに理由つきで「出さない」を記録でき、その版を刷ろうとすると 409 `slip-waived` で確かめを求める。窓で見た中身（再発行の回を含む）と違えば発行しないので（`previewDigest`。7.1 の手順6）、同時の再発行は1枚だけになる。前の日の受付の処方箋は、患者の処方箋の一覧（8.4・17.9a「この患者の処方箋」）から開いて再発行できる。院内へ訂正した処方では、紙が薬局で使われると二重に渡ることを画面に書く。始末の窓は紙の状態を文字で出し、今の紙のときだけ「有効な処方箋がなくなります」を記録の前に出す（17.5）。使用期間を過ぎた再発行は、押す前に薬局で受け付けられないと知らせる（17.4）。前の日の受付の処方を初めて刷るときは（#996）、受付の処方箋の一覧（8.1）が `firstSlipAfterServiceDate` を返し、処方箋の画面と印刷の確かめの窓が、押す前に受付の日と医師に確かめることを示し、窓でチェックを求める（17.3）。再発行の紙は、「再発行（第N回）」を題の行の左に置き、伸び縮みするのを処方の欄だけにして、備考と欄外の発行の番号が紙の下で切れないようにする（6.6・17.7。最初の版は普通の再発行でも欄外が切れた。PR #1082 の臨床安全の S1）。「この患者の処方箋」と保険の窓を開いた後に今日の受付が取り消された・日付が変わったときは、閲覧の理由の窓を出して読み直し、入口を閉ざさない（17.6・17.13）。
- 確かめている試験：処方箋再発行 `PS10_a_reissue_of_the_same_version_carries_the_mark_the_remark_and_the_first_slip_date`・`PS10_PS14_the_cause_is_required_correction_is_refused_for_the_same_version_and_other_needs_a_reason`・`PS11_the_first_slip_of_a_corrected_version_must_be_a_correction_reissue_dated_today`・`PS13_a_reissue_tells_when_the_use_period_has_elapsed_from_the_fifth_day`／処方箋DB `PS12_db_the_app_connection_can_only_continue_the_chain_of_slips_with_the_right_cause_version_and_date`・`PS12_db_a_slip_cannot_go_back_to_an_older_version`・`PS14_db_reasons_forms_insurance_positions_and_the_stored_text_keep_their_shape`・`PS32_db_a_settled_slip_cannot_be_handed_over_and_handover_and_settlement_name_the_patient_of_the_slip`・`PS46_db_a_waiver_points_to_a_version_of_its_own_prescription_and_patient_once`／処方箋交付 `PS30_PS31_after_a_correction_to_inside_dispensing_the_old_slip_is_listed_and_settling_it_clears_the_marks`・`PS30_a_second_correction_with_no_newly_outdated_slip_does_not_say_a_slip_is_affected`・`Settling_the_current_slip_is_allowed_and_tells_that_no_valid_slip_remains`・`PS31_settling_the_old_slip_clears_the_mark_even_without_a_recorded_handover_and_printing_the_new_version_alone_does_not`・`PS35_every_slip_of_the_old_version_including_the_replaced_one_must_be_settled_after_a_correction`／処方箋出さない `PS37_the_pending_new_version_stays_after_settling_the_old_slip_until_the_new_version_is_printed`・`PS37_a_correction_to_inside_dispensing_and_a_cancellation_do_not_leave_a_pending_print`・`PS37_after_a_pharmacy_inquiry_the_next_day_the_waiver_clears_the_pending_print_and_printing_it_needs_an_acknowledgement`・`PS37_the_waiver_belongs_to_one_version_and_a_further_correction_is_pending_again`・`PS46_the_physician_records_once_that_the_corrected_version_is_not_issued_and_resending_is_200`・`PS46_only_a_physician_can_record_it_and_a_wrong_patient_in_a_refused_request_is_not_counted_as_a_mix_up`・`PS46_it_cannot_be_recorded_where_no_new_slip_is_pending`／処方箋順番 `PS40_in_any_order_slips_point_to_the_current_version_states_and_marks_follow_the_rules_and_patients_never_cross`／処方箋出入 `PS45_rows_the_api_would_not_have_written_are_refused_on_import`
- 確かめている試験（#996。API と単体）：処方箋見本照合 `PS51_two_terminals_that_saw_the_same_second_slip_make_only_one_and_the_later_one_must_look_again`（続けて・同時の2通り）・`PS52_only_a_never_printed_prescription_of_an_earlier_day_is_marked_and_it_can_still_be_printed`・`PS13_the_end_of_the_use_period_is_told_before_the_reissue_and_agrees_with_the_response`・`PS40_whatever_happens_between_the_window_and_the_print_an_issued_slip_equals_the_preview_that_was_read`（種 996・1046）／処方箋患者一覧 `PS49_a_handed_over_slip_of_an_earlier_day_is_found_from_the_patient_and_reissued_from_its_visit`・`PS49_the_same_prescriptions_as_the_visit_list_appear_newest_visit_first_and_no_drug_or_dose_is_returned`・`PS49_a_patient_with_a_visit_today_is_not_asked_for_a_reason_on_the_slips_of_an_earlier_visit`・`The_count_follows_the_list_of_this_tenant_only`（始末と刷り待ちの件数が一覧と同じ）／備考の文：上の処方箋再発行 `PS10_a_reissue_of_the_same_version_carries_…`・`PS11_…`（期待を新しい文に変えた。「令和」が入らないこと、3枚目が第2回の番号を指すことも見る）と、処方箋要約値 `PS10_the_reissue_remark_names_the_same_prescription_and_the_previous_label_and_fits_two_rows`
- 確かめている試験（#996。画面）：処方箋画面「PS-V10（偽の API。入口は受付一覧だけ。1366×768 の見え方と、ほかの2つの入口は通し試験）HZ-560・HZ-561：%sした処方は…」（院内へ訂正したときの「薬が二重に渡ります」の文を含む）・「PS-V11 (b)(d)（偽の API。文・フォーカス・別の端末の発行の知らせ）：…」・「PS-V11 (a)(c)（偽の API。注意の有無と文）：…」・「PS-V17・HZ-561・HZ-564：slip-already-issued で再発行の形に切り替わるとき…」・「PS-V16 (a)（偽の API。…）：患者から辿って前の日の受付を開き…」・「PS-V20（偽の API。スクロールせずに見えることは通し試験）HZ-561：前の日の受付の処方を初めて刷るとき…」・「PS-V8（偽の API。第%i回）：始末の窓「%s」が…」・「PS-V18：今の紙を「回収した」で始末すると…」・「始末：選んだ紙の slipId・開いている患者と受付…」・「刷り待ち：医事職員には医師に確かめるよう出し…」・「出さないの記録：医師は理由を選んで記録でき…」・「HZ-561（印の文字と行だけ。注意の形は画面の確認）：%s受付の行の状態の列に…」・「HZ-006・HZ-561（8.3 の一覧。同じ読みの2人）：…」／処方箋画面実装「交付・始末・出さないの記録が断られたとき」の各試験／通し（処方箋）「PS-48・PS-V8・HZ-561：古い版の紙・再発行で置き換わった紙・今の紙の始末の窓が…」（始末の窓を本物のブラウザで見たのはこの1本だけ）・「PS-44・PS-V3・HZ-561・HZ-562・HZ-563：どの場面の紙も…」（再発行の紙で、備考の文・発行の番号・枚数が欠けずに枠の中にある。詳しくは HZ-563）／閲覧の理由（403）：処方箋画面実装「この患者の処方箋：理由の窓を出し、選んだ理由で1回だけ読み直して行を出す。…」・「この患者の処方箋：理由を選ばずに閉じたら、行を出さず…」、`web/src/reception/InsuranceDialog.test.tsx` の2本（HZ-146）
- 対策と確かめている試験（訂正・取消の画面。#1071、`prescription-slips.md` 17.5）：刷った処方を院内へ訂正した医師に、院内の薬を渡す前に薬局で受け取っていないかを確かめるよう診察画面で出す。院外のまま訂正したときは新しい紙を刷るか出さないかを、取消は古い紙の始末を知らせる。web の `prescriptionCorrections.issue1071.test.tsx` の「HZ-560・HZ-561」6本（PC-V12）。院外・院内の変更の見せ方は「PC-V2b」（同じファイル）と通し `prescription-corrections.e2e.ts` の「PC-V2：…」
- 確かめている試験（#1086）：通し（処方箋残り）「PS-V10・HZ-560・HZ-561：…」（古い紙が1枚ずつ出て、始末すると残りだけになる）・「PS-V13・HZ-561 …」の3本（送り直しで訂正中と分かったとき。破棄・確定・発行が残らなかった）・「PS-V11 (d)・HZ-561：…」（2つのタブの再発行で、増える発行は1つ）・「PS-V20・HZ-561（…8.1 の応答の印と日付だけを差し替える）：…」（注意とチェックが 1366×660・1366×768 でスクロールせずに見える）・「PS-V19（今日の受付で、保険を一度も選んでいない場合だけ）・PS-V20 (b)・PS-V11 (a)（交付の当日だけ）：…」（今日の受付の初回には前の日の注意とチェックが出ず、同じ日の再発行には使用期間を過ぎた注意が出ず最後の日が出る）
- まだ確かめていないこと：前の日の受付の画面（PS-V16・PS-V20）と、使用期間を過ぎる再発行（PS-V11 (a)）・前の日に発行した紙の今は切れた保険での再発行（PS-V11 (c)）は、本物のサーバーとつないで繰り返し流れる試験がない（自動の試験は偽の API か応答の差し替え）。#1086 で、手元の DB の日時を過去へずらして一度だけ確かめた。閲覧の理由の求めは、処方箋の画面の2つの読みが重なる場合を通し（処方箋残り）で確かめた（HZ-562）。残り：医師に確かめたかどうかはソフトでは確かめられない（チェックは職員の申告）。同じ版の紙が2枚出回ることは止められない（新しい紙の「再発行（第N回）」・備考と、紙ごとの発行の番号で薬局が気づく形。3.6）。#996 より前に発行した紙の写しの文は変えないので、控えには日付で指す前の文が残る（6.6・17.18）。交付・始末・「出さない」は誤って記録しても取り消せない（15節の13）。誤った「出さない」は、刷れば直る。

### HZ-562 別の患者・別の受付の処方箋を刷る・渡す

- 起こりうること：2つのタブ、窓口で続けて刷る、遅れて届いた発行の応答で前の患者の紙を刷る。取り込んだ書き出しで、発行の行と写しの患者が食い違う。受付に処方が2つあるとき、選んでいない方の処方の紙を刷る・渡す・始末する。控えを開いたとき、別の患者・別の回の控えが出る（#996）。
- 害：別人の薬を受け取る。患者の情報が別人に渡る。
- 対策（5.4〜5.6・7.0・13節）：発行・交付・始末・「出さない」の本文の患者・受付を処方と照らし、違えば 409 で何も書かず拒否の記録を残す。発行から患者への複合の外部キー。写しのどのページにも患者の氏名・生年月日・患者番号と発行の番号がある。別の医療機関の処方・発行は 404。取り込みは、写しの要約値・形・行との一致を確かめて拒む。画面（#996。17.2・17.3）：発行の応答は、窓が開いていて、処方・患者・受付が合うときだけ印刷用の要素に置く。選んだ処方は処方の ID で持ち、読み直しで並びが変わっても移らない。控えは、患者・受付・処方・紙の ID が頼んだものと合い、後から選んだものだけを出す。紙の患者番号は、ほかの画面と同じ7桁で刷る。別の患者・別の処方の要約値（`previewDigest`）では発行しない。欄外の患者番号・発行の番号・枚数は、上の欄が伸びても紙の下で切れない（17.7。HZ-563 の対策）。
- 確かめている試験：処方箋発行 `PS06_another_patient_with_the_same_kana_or_another_encounter_in_the_body_is_refused_with_a_denial_and_nothing_is_written`・`PS07_staff_of_another_tenant_get_404_for_printing_reading_handover_settlement_and_waiver_and_nothing_is_written`・`PS08_the_same_request_id_with_another_prescription_version_cause_or_reason_is_refused`・`PS08_two_simultaneous_sends_of_the_same_request_id_make_one_slip_and_both_name_it`／処方箋中身 `PS19_a_prescription_beyond_one_page_is_split_between_lines_and_every_page_says_its_number_of_the_total`／処方箋交付 `PS20_PS36_a_request_id_cannot_be_reused_for_another_slip_or_another_outcome_and_a_resent_settlement_is_200`・`The_list_of_an_encounter_shows_its_outside_prescriptions_with_a_preview_equal_to_what_is_printed_and_nothing_of_others`・`PS22_handover_and_settlement_with_another_patient_or_encounter_in_the_body_are_refused_with_a_denial`／処方箋出さない `PS46_another_patient_an_old_version_and_an_open_correction_are_refused`／処方箋一覧 `PS33_prescriptions_of_another_tenant_do_not_appear`・`R8_two_patients_with_the_same_name_are_told_apart_by_number_and_birth_date_on_their_own_items`／処方箋DB `PS12_db_a_slip_points_to_a_finalized_version_of_its_own_prescription_patient_and_physician`・`PS32_db_a_settled_slip_cannot_be_handed_over_and_handover_and_settlement_name_the_patient_of_the_slip`・`PS46_db_a_waiver_points_to_a_version_of_its_own_prescription_and_patient_once`・`The_four_tables_are_isolated_per_tenant_with_forced_row_security`／処方箋順番 `PS40_in_any_order_slips_point_to_the_current_version_states_and_marks_follow_the_rules_and_patients_never_cross`／処方箋出入 `PS45_a_document_that_disagrees_with_its_row_is_refused_even_with_a_recomputed_digest`・`PS45_a_document_of_a_wrong_shape_or_with_forbidden_characters_is_refused_even_with_a_recomputed_digest`・`PS45_rows_the_api_would_not_have_written_are_refused_on_import`
- 確かめている試験（#996）：処方箋患者一覧 `PS49_no_prescription_of_another_patient_tenant_or_role_is_read`／処方箋見本照合 `PS50_the_digest_of_the_other_patient_with_the_same_kana_or_of_the_other_prescription_does_not_print_this_one`・`PS40_whatever_happens_between_the_window_and_the_print_an_issued_slip_equals_the_preview_that_was_read`／処方箋画面「PS-V2 (a)（偽の API）：…」・「PS-V2 (b)（偽の API）：…」・「PS-V2 (c)（偽の API）：…」・「HZ-562：患者を切り替えていなくても、発行の応答の%sの ID だけが違えば…」・「HZ-562：2つ目を選ぶと、操作の帯・見本・窓が2つ目の処方になり…」・「HZ-562：2つ目の窓をやめて1つ目を選び直すと…」・「HZ-562：%s、2つ目の処方の紙の行で始末を記録すると…」・「HZ-006・HZ-562：P1 の控えは、%s、同じ読みの P1' の画面に出ない」・「HZ-006・HZ-562：患者を切り替えていなくても、控えの応答の%sの ID だけが…」・「HZ-562：第1回の控え、第2回の控えを続けて開くと…」／処方箋画面実装「紙の患者番号は、サーバーの写し（桁をそろえない番号）を、ほかの画面と同じ7桁で並べる（17.7、HZ-562）」／通し（処方箋）「PS-42・HZ-006・HZ-562：2つのタブで同じ読みの P1・P1' の処方箋の画面を開き…」・「PS-42・PS-V2 ${id}・HZ-007：…」((a)・(b))・「PS-42・PS-V2 (c)：窓を Esc で閉じた後に届いた写しも置かず…」・「PS-44・PS-V3・HZ-561・HZ-562・HZ-563：どの場面の紙も…」（どのページにも患者番号・発行の番号・枚数があり、枠の中にある）／処方箋枠 `PS44_the_scenes_measured_in_the_browser_are_exactly_what_this_server_would_print`／通し（症例）の CASE-01 の場面10（窓と刷った中身が P1 で、P1' の氏名が刷った中身に出ない。交付の記録が P1 の1枚に残る）
- 確かめている試験（#1086）：通し（処方箋残り）「PS-V7・HZ-562・HZ-565：1つの受付の2つの処方は、選んだ方だけが刷られ…」・「HZ-562・HZ-006：処方箋の画面の2つの読み（控えと一覧の読み直し）が重なって開く理由を求められても（403 は差し替え）、理由の窓は1つで…」
- 開く理由の窓が重なる場面（#1207。PR #1082 の R8 の不具合を直した。`patients-ui.md` 2.2節）
  - 起こりうること：P1 の処方箋の読み直しを待つ間に、帯2の「同一人物の疑い」から P2 を開き、P2 の理由の窓が出ている所へ、P1 の読みが 403 `access-reason-required` で返る。窓が P1 のものにすり替わると、職員は P2 のつもりで P1 の理由を選ぶ。直す前は、P2 が開かないのに「患者を切り替えました」（氏名は P1）と出て、P2 に切り替わったと読みえた。
  - 対策：理由の求めを並べ、窓を1つずつ出す（`web/src/shell/reasonAsks.ts`）。出ている窓は答えるまで別の患者の求めで替えず、選んだ理由は窓の患者にだけ使う。P2 を開いている途中は P1 の読みの求めを待たせ、［やめる］・失敗の後に、何も選んでいない窓で出す。患者が開いた・閉じたら、残りの求めと窓を終える。画面を移ったら、待っている読みの求めを終える。P2 を開き始めたら、前の「患者を切り替えました」を消す。
  - 確かめている試験（どれも偽の API）：
    - 理由の窓受入「REQ-204 #1207 開く理由の窓を、後から届いた別の患者の求めで替えない（…P1 の読みは「$name」…）」：10本を、P1 の読みが「処方箋の画面」と「この患者の処方箋」の2通りで。P2 の窓が先・P1 の窓が先・P2 は理由が要らない・［やめる］・理由を選んだ後の失敗・［開く］の二度押しで、窓の患者、選びかけた理由、理由を付けた要求、帯2、切り替えの知らせを見る。
    - 理由の窓受入「REQ-204 #1207 待っている求めと、切り替えの知らせ（…）」：P1 の読みが2つ待っていても窓は1回。前の切り替えの知らせが消え、P2 をやめても出直さない。
    - 理由の窓受入「REQ-204 #1207 主な防御（患者の取り違え）：…」：操作と応答の順番を乱数（種 1207・12070・120700）で入れ替える。
    - 理由の窓実装「REQ-204 #1207 P2 の最初の読みが失敗する（…）」：404・500 で失敗の知らせが残り、待っていた P1 の窓が出て、選ぶと P1 の処方箋が出る。
    - 理由の窓実装「REQ-204 #1207 P1 を閉じる・P1 の画面を離れる操作と重なる（…）」：登録に移った・患者を探す画面に移った・P2 が開いた直後に、P1 の窓を出さない。
    - 理由の窓実装「#1207 窓を待つ求めの順番（reasonAsks）」：さらに別の患者を開き始めた場合、窓の二度押し、患者が開いた・閉じた場合の求めの終わり方（画面を通さない単体）。
- まだ確かめていないこと：受付に処方が2つある場面で、選んでいない方の紙を渡す・始末する取り違えは、偽の API の画面の試験だけ（通し試験は発行まで）。控えの中身が別の患者・別の回にならないことも偽の API だけ。開く理由の窓が重なる場面（#1207）は、保険の窓からの求めが P2 の窓と重なる場合の試験がない（処方箋の画面と同じ口を使うことを差分で見ただけ）。本物のサーバーが理由を求める設定で通す試験もない（403 は差し替え。通し試験は足していない）。残り（#996。19節の7）：画面を離れた後に発行の応答が届いた知らせには、どの患者の発行かを書かない（開いている別の患者の画面に識別情報を出さないため）。職員が知らせを読み落とすか、どの患者だったかを思い出せないと、発行したのに紙のない処方が残る。「処方箋の対応待ち」には出ない（始末も刷り待ちもない今の紙は載らない。処方箋患者一覧 `PS49_a_handed_over_slip_…` が確かめている）ので、辿るには、その患者の処方箋の画面か「この患者の処方箋」を開くしかない。取り込みは、写しの患者番号だけを、発行の行が指す基本情報の版と照らし、氏名・生年月日・性別は照らしていない（書き出しのそこだけを別の患者の値に書き換えると、控えがその値を見せる見込み。PR #1015 のセキュリティの R1）。

### HZ-563 処方箋の量の書き方が欠ける・誤って読まれる

- 起こりうること：注射・外用の投与総量、屯服の1回量が欠ける。成分量を製剤量と、1日量を1回量と読む。古い版のマスタを指す注射の行が内服の書き方で刷られる。長い行が枠からはみ出して切れる。
- 害：薬局が量を取り違える（数倍の過量・過少）、交付する本数を決められない。
- 対策（3.4・6節・7.1 の5）：分量の欄の名前（分量・1回量・投与総量）と基準を1か所（`PrescriptionSlipComposer`）で組み、画面は写しを並べるだけにする。投与総量が要るかは薬の投与経路で決める（行の版によらない）。書き方の決まりに合わない・枠に収まらない処方は、行ごとの理由を付けて 409 `slip-not-printable` で止める。枠に収まるかは、処方の行と、値で伸びる上下の欄（所在地と名称・氏名・備考に、#996 で記号・番号、公費の番号、生年月日、電話、医師名、第2公費を足した）を段で数えて決める（`ExcessRows`。6.7）。紙で伸び縮みするのは処方の欄だけで、ほかの欄は縮まない（17.7）。紙に刷れない文字（制御文字・書式の文字）が補足などにあるときも止める（`text-not-printable`）。処方の側の守り（注射・外用で投与総量がなければ確定できない、マスタの単位の抜けを拒む）は #911（HZ-114）。
- 確かめている試験：処方箋中身 `PS15_PS18_each_kind_of_line_is_written_with_its_quantity_label_basis_and_directions_as_in_the_design_examples`・`PS15_per_timing_doses_that_are_all_equal_still_print_the_daily_amount`・`PS16_an_injection_line_without_a_total_quantity_is_not_printed_whichever_master_release_it_points_to_and_prints_after_a_correction`・`PS16_an_external_line_without_a_total_quantity_is_not_printed`・`PS17_a_daily_dose_that_does_not_divide_into_one_dose_is_not_printed`・`PS17_an_as_needed_line_with_a_daily_dose_or_a_number_of_days_is_not_printed`・`PS19_a_prescription_beyond_one_page_is_split_between_lines_and_every_page_says_its_number_of_the_total`・`PS47_the_width_of_a_drug_name_counts_the_line_number_and_half_and_full_width_characters_at_the_row_boundary`・`PS47_a_line_of_exactly_the_limit_prints_even_when_sent_to_the_second_page_and_one_row_more_is_refused`・`PS47_a_line_that_fits_only_the_first_page_is_refused_wherever_it_stands`・`PS47_a_quantity_text_longer_than_its_column_is_counted_in_rows`・`PS47_a_two_digit_line_number_is_counted_in_the_drug_name_rows_on_a_page_filled_to_its_capacity`・`PS47_a_total_quantity_with_a_long_unit_name_is_counted_in_rows`・`PS47_a_long_facility_cell_reduces_the_capacity_of_every_page`・`PS47_a_long_patient_name_reduces_the_capacity_counting_four_thirds_per_full_width_character`・`PS47_a_frame_too_long_for_one_ordinary_line_is_refused_for_the_whole_prescription`／処方箋組み `A_line_break_or_a_tab_in_a_note_becomes_one_wide_space_and_other_characters_stay`・`A_text_that_cannot_be_printed_stops_the_line_or_the_whole_slip`・`Twenty_pages_print_and_the_twenty_first_page_stops_the_slip`／投与総量マスタ `PS38_*`
- 確かめている試験（画面。#996）：通し（処方箋）「PS-V1（8行の処方。…）・PS-V9（患者・薬・枚数だけ）・PS-44（ページ数だけ）・PS-V7（見本だけ。控えは見ていない）」（内服の錠の8行で、窓で見た行の薬名・分量・用法が印刷用の要素にすべてあり、PDF のページ数が枚数と同じ）／処方箋画面「PS-V12：slip-frame-too-long が先頭に出て…」（氏名などが長くて止まるときに、直しようのない行の訂正を医師に頼ませない）
- 確かめている試験（紙の枠。PS-44・PS-V3。#996、PR #1082 の臨床安全の S1・コードの M1）：通し（処方箋）「PS-44・PS-V3・HZ-561・HZ-562・HZ-563：どの場面の紙も…」（8場面・10枚。初回と再発行の7行、所在地と名称が5段と公費2つ、長い氏名・医師名・記号・番号・電話番号、2枚に分かれる13行、薬名200字と補足の13段の行が2枚目、署名、最も長い値の組。処方の各行から枚数までが欠けずにあり、紙の余白と処方の欄の枠の内側にあることを要素ごとに測り、文字が欄の左右にはみ出さないこと、PDF のページ数も見る。発行の応答の中身を長い値に差し替えて刷る）／処方箋枠 `PS44_the_scenes_measured_in_the_browser_are_exactly_what_this_server_would_print`（差し替える中身が、サーバーが同じ値から作る中身と同じ）・`PS47_every_cell_that_can_grow_is_counted_and_cells_in_the_same_row_are_counted_once`（17通り）・`PS47_a_long_doctor_name_takes_a_row_from_the_page_so_the_seventh_line_moves_to_the_next_sheet`。処方の欄を前の作り（80mm 固定）に戻すと通し試験が落ちることを、開発担当が1回確かめた（PR #1082 の本文）
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Source `DOC35_HZ598_HZ563_every_amount_is_written_with_its_name_number_unit_and_basis_as_on_the_prescription_slip_and_no_line_is_dropped`。
- 確かめている試験（#1086）：通し（処方箋残り）「PS-V9・PS-V3 (4)・HZ-563：成分量・時点ごと・頓用・投与総量・補足の行（主保険と公費2つ、2枚）で…」（窓と刷る形の紙の文字が行ごとに同じで、第1回と再発行。分量が2段以上に折り返す行を含む紙で、要素が枠の中にある）
- まだ確かめていないこと：紙の文字は印刷の表示の要素の中身で比べた（PDF の見え方は画面の確認が目で見る）。分量の欄が最も長くなる組（桁の上限の量に【原薬量】、上限の桁の投与総量と長い単位）を本物の操作で作って紙で測ってはいない。字の幅は試験のコンテナのフォントで測ったので、端末のフォントが広いときの備えは処方の欄の余り（約 11mm。17.7）だけ。実際のプリンターでは確かめていない。残り：紙に収めるために医師が補足（留意事項）を削る訂正をすると、補足の情報が薬局に届かなくなる（ソフトは削り方を示さない）。
- 紹介状に書く処方（#550。作成・確定・取り込み・印刷・交付は実装した。書く画面は E2a、一覧・印刷・交付・訂正・取消の画面は E2b、写しの窓は PR #1488 で実装した）：処方箋と同じ関数で量を書くが、処方箋なら刷るのを止める行も落とさずに出す（`documents.md` 4節）。危険事象と確かめている試験は HZ-598（DOC-35）。

### HZ-564 取り消した・古い版・選んでいない・別の患者の保険で処方箋が出る

- 起こりうること：受付で保険を選んだ後に直された・取り消された保険、別の患者の保険、選んでいないままで刷る。公費だけの組を主保険と取り違える（HZ-013・014・143・145 の続き）。窓で見た後に保険が選び直され、見たものと違う保険で刷られる。保険の有効期間の外を、交付年月日でなく今日で判定して示す（この2つは #996 で足した）。
- 害：薬局での請求の誤り・返戻。別人の保険番号が紙に出る。
- 対策（3.9・5.4）：受付で「保険なし」を含む選択をしていなければ刷らない。選んだ版が今の版でない・取り消されている・別の患者のものなら止める。紙に収まらない3つ目の公費も止める。使った版を、主保険・公費1・公費2の列に分けて発行に残す。期間外は止めずに知らせる（発行の前にも、処方ごとの `insuranceOutOfPeriod` で、交付年月日の時点で判定して窓に出す。8.1）。窓に出した中身の全体（保険・患者の氏名・医療機関の情報・署名の設定・交付年月日・再発行の回と、2つの知らせ）を要約値 `previewDigest` で照らし、違えば 409 `slip-preview-changed` で何も発行しない（7.1 の手順6。#996）。窓の中身は 8.1 の見本だけから出し、保険や医療機関の情報を別の口から集めない（17.3）。
- 確かめている試験：処方箋保険 `PS23_without_an_insurance_selection_nothing_is_printed_and_choosing_no_insurance_prints_an_empty_insurance`・`PS23_PS25_a_main_only_a_public_only_and_a_combined_selection_are_kept_apart_in_the_document_and_in_the_row`・`PS24_a_corrected_insurance_must_be_selected_again_and_the_document_then_carries_the_new_number`・`PS24_a_retracted_insurance_is_not_printed_until_another_choice_is_made`・`PS25_three_public_expenses_are_not_printed`・`PS26_an_insurance_out_of_its_period_on_the_slip_date_is_printed_and_the_response_tells_it`・`An_insurance_version_of_another_patient_is_refused_with_a_denial_only_when_printing`／処方箋DB `PS14_db_reasons_forms_insurance_positions_and_the_stored_text_keep_their_shape`
- 確かめている試験（#996）：処方箋見本照合 `PS50_a_change_after_the_window_was_read_stops_the_print_and_the_reread_preview_is_what_gets_printed`（保険・氏名・医療機関の情報・署名の設定の4通り）・`PS50_a_slip_date_that_moved_after_the_window_was_read_stops_the_reissue`・`PS50_a_change_that_does_not_reach_the_paper_does_not_stop_the_print`・`PS26_two_prescriptions_of_one_visit_tell_the_insurance_period_each_on_its_own_slip_date`・`PS40_whatever_happens_between_the_window_and_the_print_an_issued_slip_equals_the_preview_that_was_read`／処方箋要約値 `PS50_the_digest_of_a_first_issue_changes_when_the_day_changes_so_a_window_opened_yesterday_cannot_print_today`・`PS50_the_digest_changes_with_the_patient_the_lines_the_issue_number_and_both_warnings`／処方箋画面「HZ-007・HZ-564：窓の先頭に対象の患者（氏名・カナ・患者ID・生年月日と年齢）が出て…」・「PS-V11 (b)(d)（偽の API。…）：slip-preview-changed では何も刷らず…」・「PS-V11 (a)(c)（偽の API。注意の有無と文）：…」・「PS-V17・HZ-561・HZ-564：slip-already-issued で再発行の形に切り替わるとき、窓の中身・previewDigest・requestId が一緒に替わり…」／処方箋画面実装「保険なしで受け付けた受付（サーバーの insurance は null）でも、保険の欄が空の紙を見せて刷れる」・「HZ-564：刷った後に紙の保険が直された印が %s なら、見比べるよう知らせる文は %d 件」（印があれば1件、なければ0件）
- まだ確かめていないこと：刷った後に保険が直された・取り消されたことは、始末の知らせにはせず（3.9）、処方箋の画面に「紙の保険を、今の保険と見比べてください。」と出すだけ（#996。文が出ることは上の試験で見たが、偽の API の印による）。窓を開いている間に保険を選び直す場面（PS-V11 (b)）と、刷った後に保険が直され、PS の［保険と資格確認］で選び直して再発行する流れ（今日の受付）は、通し（処方箋残り）「PS-V11 (b)・HZ-564：…」・「PS-V19（今日の受付だけ）・HZ-564：…」で確かめた。前の日の受付の同じ流れは、繰り返し流れる通し試験がない（#1086 で手元の DB の日時を過去へずらして一度だけ確かめた）。

### HZ-565 印刷の記録と紙の実態が違う

- 起こりうること：取りやめた印刷が「印刷済み」に見える。紙詰まりの刷り直しが「再発行」になる。開いたままのページや保存した PDF から刷り直しても記録に残らない。後から写しの中身が変わる。控えや見本、アプリの画面をそのまま印刷し、発行の記録のない紙ができる。印刷を待つ間に送り直して、記録が2枚になる（#996）。
- 害：どの紙が出回っているか分からない。何を渡したかを後から示せない。
- 対策（3.1・5.4・7.1・7.5・9節）：発行の記録は「紙の中身を出した」ことを表し、紙に刷った番号と照らす。写しは刷った文字列そのものを要約値つきで残し、書き換えられない（権限は SELECT・INSERT だけ）。同じ頼みの送り直しは同じ発行を返して行を増やさない。応答は `no-store`。控えは刷れない（`printable: false`）。画面（#996。17.3・17.8）：印刷用の要素 `#slip-print` には、発行の応答を受けて照らした中身だけを刷る間だけ置き、`afterprint` で捨てる。中身がないときにアプリの画面を印刷すると「この画面は処方箋ではありません」だけが出る。控えと見本は印刷用の要素に入れない。結果が分からないときは、同じ `requestId`・同じ本文で送り直す。
- 確かめている試験：処方箋発行 `PS01_a_clerk_prints_a_finalized_outside_prescription_and_the_issue_row_keeps_staff_time_version_and_the_digest_of_the_stored_text`・`PS01_printing_leaves_one_print_audit_on_the_slip_and_a_view_audit_and_no_drug_name_reaches_the_audit_or_the_log`・`PS08_resending_the_same_request_returns_the_same_slip_and_writes_one_row`・`PS08_resending_after_the_slip_stopped_being_current_does_not_return_the_document`・`PS08_two_simultaneous_prints_with_different_request_ids_make_one_slip`・`When_the_audit_cannot_be_written_no_slip_handover_settlement_or_waiver_remains`／処方箋組み `A_document_is_never_made_while_a_reason_to_stop_remains`・`The_stored_text_is_read_back_to_the_same_document_and_the_import_rules_accept_what_is_printed`／処方箋交付 `The_copy_shows_the_stored_document_is_not_printable_not_cached_and_leaves_a_view_audit`／処方箋DB `The_app_role_can_only_append_to_the_four_tables_and_cannot_rewrite_or_delete_their_rows`／処方箋出入 `PS45_slips_handovers_settlements_and_waivers_round_trip_and_the_stored_text_and_its_digest_do_not_change`・`PS45_a_stored_text_that_does_not_match_its_digest_is_refused`
- 確かめている試験（#996）：処方箋見本照合 `PS08_resending_returns_the_same_document_even_when_the_name_the_insurance_or_the_digest_has_changed_since`・`PS51_two_terminals_that_saw_the_same_second_slip_make_only_one_and_the_later_one_must_look_again`／処方箋画面「受入条件「発行 → 交付」：送る本文は窓の 8.1 の版と previewDigest…」（刷る間だけ置き、閉じたら空にする）・「二重に送る：［印刷する］を続けて押しても、発行の要求は1つで…」・「PS-V17（503 の後）：［発行されたか確かめる］は…」・「応答が来ないまま切れた後の送り直しも…」・「HZ-565（印刷用の要素だけ。印刷した見え方は PS-V7 の通し試験）：控えを開いても…」・「PS-V15：患者の情報が印刷用の要素に残らない」の (a)〜(f)／通し（処方箋）「PS-V1（8行の処方。…）・PS-V9（患者・薬・枚数だけ）・PS-44（ページ数だけ）・PS-V7（見本だけ。控えは見ていない）」（刷るものがない画面の印刷の表示では、案内の文だけが見えてアプリが隠れる。発行の後は印刷用の要素だけが見え、`afterprint` の後に空になる）
- 確かめている試験（#1086）：通し（処方箋残り）「PS-V7・HZ-562・HZ-565：…」（控えを開いた画面の印刷の表示は「この画面は処方箋ではありません」だけで、印刷用の要素は空）
- まだ確かめていないこと：印刷の画面は、試験では差し替えていて、実際のプリンターと Windows・macOS のブラウザでは確かめていない（12.3）。残り：保存した PDF・画面の写しからの刷り直しは記録に残らない。

### 検査結果への対応の指示と記録（#536。M3-07）

材料は `lab-result-followups.md` の 15節の表。試験の名前の頭は、受入テストのクラス（`tests/Zero.Api.Tests/Orders/Issue536*.cs`）と画面の試験（`web/src/labFollowUps/labFollowUps.acceptance.test.tsx`）。PR #940 のレビューの直しで足した試験は、サーバーが `Issue536FollowUpReviewFixTests`、画面が `web/src/labFollowUps/LabFollowUpDetail.test.tsx`（下では「詳細の画面」）。画面の `FS*` と「詳細の画面」の試験は、どれも詳細（LF2 の `LabFollowUpDetail`）だけを描く。#536 の実装の PR #940 で作った画面は詳細だけで、LF1 対応待ちの一覧・知らせ・左の列の件数・X.参照と LR の対応の欄・確認の窓の続きの段・医師の窓（取り下げ・受診時に説明）・電話番号の欄はなかった。このうち患者を開かずに気づく側（LF1 対応待ちの一覧・知らせ・左の列の件数・取消の知らせの確かめの窓）は #950 で作った。患者を開いた側（X.参照と LR の対応の欄、確認の窓の続きの段、医師の窓、電話番号の欄）は #1026（PR #1090）で作った。#1026 の試験は、受入テストが画面 `web/src/labFollowUps/patientSide.acceptance.test.tsx`（下では「患者側画面」）、通し `web/e2e/lab-followups-patient.e2e.ts`（下では「患者側通し」）、実装者の通し `web/e2e/lab-followups-reading.e2e.ts`（下では「患者側読み通し」）、API `Issue1026FollowUpDenialAcceptanceTests`（下では「対応拒否API」）、実装者の試験が `web/src/labFollowUps/followUpParts.test.tsx`（下では「患者側部品」）と `Issue1026FollowUpReadAuditTests`（下では「対応閲覧API」）。#950 の試験は、受入テストがサーバー `tests/Zero.Api.Tests/Orders/Issue950FollowUpListTests.cs`（下では「対応一覧API」）、画面 `web/src/labFollowUps/lf1List.acceptance.test.tsx`（下では「対応一覧画面」）、通し `web/e2e/lab-followups-list.e2e.ts`（下では「対応一覧通し」）、実装者の試験が `Issue950FollowUpListSqlTests`（下では「対応一覧SQL」）と `web/src/labFollowUps/LabFollowUpListScreen.test.tsx`（下では「対応一覧実装」）。書き出しの7表は #949 で入れた（下の HZ-574。試験は `tests/Zero.Api.Tests/TenantExport/Issue949*.cs`。下では「出入」）。

### HZ-570 別の患者の対応の指示・連絡の記録・完了を、開いている患者のものとして書く

- 起こりうること：一覧の行の取り違え、遅れて届いた応答、同じ読みの患者で、別の患者の指示に記録する・別の患者の指示を開いている患者の画面に出す。具体例（#950 の受入テストの実装前の確かめ）：看護師が、ある患者の取消の知らせの窓にメモを書いてやめ、別の患者の知らせの窓を開くと、前の患者のメモが残っていて、別の患者の記録として送られる。
- 対策：対応の表の複合の外部キー（指示・記録・取り下げ・確かめの行が指示の患者・報告・結び付けと同じ。設計メモ 5.2〜5.7）、書く口の【患者の照合】（409 `lab-result-context-mismatch`。6.2〜6.7）、一覧の行の患者の組を患者 ID を鍵に組む（7.3）、詳細はパスの患者でない指示を 404 にし、画面は応答の `patientId` を開いている患者と照らし、遅れた応答を捨てる（13.4 の5）。LF1 からは患者を開く口を通り、選んだ行の指示を開いた回に結び付けて渡す。選んだ指示がその患者の並びになければ、ほかの指示を代わりに開かずに知らせる。取消の知らせの窓は、知らせごとに作り直してメモを持ち越さず、送る患者と指示は、いま開いている患者でなく知らせのものにする（#950）。
- 確かめている試験：`LF10_*`・`LF11_*`（`Issue536FollowUpUnlinkAndPatientAcceptanceTests`）、`LF17_*`（`Issue536FollowUpDatabaseAndOrderTests`。種 536・5361・53611）、画面 `FS1_*`・`FS2_*`・`FS3_*`（どれも詳細 LF2 の応答・要求）。確かめの窓の対象の患者の枠（カナ・生年月日と年齢・性別・同じ読みの印。UI-5-1）は詳細の画面の「窓の対象の患者の枠」の試験。書き出し→取り込みで別の患者・別の報告・別の結び付け・別の指示を指す行を拒むことは、出入 `FollowUps_Import_RefusesInstructionsRecordsAndAcksThatPointToAnotherPatientReportLinkOrInstruction`（#949）。
- 確かめている試験（LF1。#950）：対応一覧画面「FS-4・HZ-010・HZ-570 同じ読みの P1・P1′ の行に、それぞれの行の患者ID…が出る」、「HZ-570 範囲を切り替えた後に届いた前の範囲の応答を捨てる」、「HZ-570・HZ-006 選んだ行の帯と、患者を開く」の各試験、「HZ-570 送る患者と指示は、知らせのもの（いま開いている患者ではない）…」、「HZ-570・HZ-572 P1′ の窓にメモを入れて…後に P3 の窓を開くと、メモは空で、P3 の患者・指示に note は null、別の requestId で送る（前の患者のメモを持ち越さない）」、「HZ-570・HZ-572 操作の順番を入れ替えても成り立つ」（種 950・9501・95011）。対応一覧API `R2_R3_another_tenants_instructions_and_notices_never_enter_the_list_or_the_counts_and_each_row_keeps_its_own_patient`。対応一覧通し K-11。対応一覧実装「選んだ指示がこの患者の並びになければ、ほかの指示を代わりに開かずに知らせる…」。
- 対策（患者を開いた側。#1026）：指示の並び（`LabFollowUpsScreen`）も応答の `patientId` を開いている患者と照らし、遅れた応答を捨てる。患者の基本情報の応答の `patientId` が頼んだ患者と違えば、どの画面から開くときも患者を開かない（電話番号だけでなく氏名の取り違えも止める）。確認・指示・説明・取り下げの窓は開くたびに作り直し、前の報告・指示・患者の入力を持ち越さない。連絡の試みの書きかけは指示の ID ごとに持ち、別の指示の書式に出さない。
- 確かめている試験（#1026）：患者側画面「対応の欄」の節の「HZ-570 開いた報告の指示だけを出し、報告を切り替えると入れ替わる…」、「窓の入力を、別の報告・別の指示・別の患者に持ち越さない」・「LF2 の電話番号と、結果への移り方」（同じ読みの患者への切り替え、番号なし、遅れた応答、患者の違う応答）・「指示の並び」（FS-1・FS-2）・「指示を取り下げる窓」の各節、「HZ-570 ［取り下げる］の理由を入れてやめると、別の行の…理由は空で…」、「操作の順番を入れ替えても成り立つ」（種 1026・10261・10262）。`web/src/shell/Workspace.labResults.test.tsx`「HZ-570・FS-1（#1026）：患者の基本情報の応答が、頼んだ患者（P1′）でなく P1 のものなら…」。対応閲覧API `Reading_a_patients_follow_ups_and_one_detail_each_record_one_view_of_that_patient_and_none_of_the_other`（別の患者のパスで指示を読むと 404 になることを含む）。患者側通し「V-11…」（電話番号の違う同じ読みの患者を先に開いてから切り替える）と「K-12・K-13…」（同じ読みの P2 には何も付かない）。
- 起こりうること・対策（見出しの行。#1415 の PR A）：種類・状態・［指示を取り下げる］を、指示の並びより上の見出しの行に出す。同じ患者の別の指示を選び直したときに前の指示のものが残ると、別の指示を取り下げる（取り下げは元に戻せない）。対策：この3つは詳細の部品（`LabFollowUpDetail`）が見出しの行の中に描き、下の中身と同じ1つの応答から出す。詳細を読めていない間（読み込み中・失敗）は出さない。前の指示の遅れた応答は捨てる。
- 確かめている試験（#1415 の PR A。`web/src/shell/labFrame.acceptance.test.tsx`。偽の API）：
  - 選び直し：「#1415 の画面の設計5節（LF2）・HZ-570：…」の2件（待つ間と、読めた・読めない後に、前の指示のメモ・種類・状態が残らない。読めた後の取り下げの窓は、選び直した指示のメモと患者ID）。
  - 遅れた応答：「#1415・HZ-570：同じ患者の別の指示を選んだ後に、前の指示の詳細が遅れて届いても…」の3件（2つ目が読めた後・読めなかった後・まだ届かない間。読めなかった1件を除く2件は、取り下げの送り先が2つ目の指示であることまで）。遅れた応答を捨てる守りを外すと、LR・LF2 の画面の試験が2件落ちた（PR #1574 の実装者の記録）。
  - 読めていない間：「#1415 受入条件7・3（A）…」の11の状態（種類・状態・［指示を取り下げる］・電話番号が出ない）。
  - 順番を入れ替えて：乱数の順の試験（HZ-006 の #1415 の行。種 1570・15701・15702 は指示の選び直しを多くした列）。
- 起こりうること・対策（指示の並びの位置。#1415 の PR A）：見出しの行の段数が、選んだ指示の種類・状態・［指示を取り下げる］の有無や読み込み中かで変わると、下の指示の並びが上下に動く。指示を2度押しすると、2回目が別の指示や［対応待ちの一覧に戻る］に当たり、知らせなく別の指示が開く。医師が違う指示のメモを見て話す、連絡の試みを別の指示に記録する（連絡の試みには確かめの窓がない）。PR #1574 の最初の版で起きた（医師、1366 の幅、氏名が空白を含めて12字から。応答が速くても起きる。臨床安全 S1・動作確認 M1）。対策：見出しの行に、その患者の指示のどれを選んでも足りる場所を先に取り、段数を変えない。
- 起こりうること・対策（指示の並びの中の送り。#1415 の PR A）：指示が4件以上ある患者で、1件を取り下げた・対応済みにした後（または閉じた指示を一覧から直接開いた後）に、並びを下まで送って別の指示を2度押しすると、閉じた指示の行が1回目で消えて並びの送りが戻り、残りの行が32px下がって、2回目が1つ上の指示に当たる。害は上の行と同じ。PR #1574 の2番目の版まで起きた（応答を遅らせなくても起きる。コード M1）。対策：一度並びに出した指示の行は、この画面を開いている間は消さない。
- 確かめている試験（指示の並びの位置。#1415 の PR A）：
  - `web/e2e/lab-followups-head.e2e.ts`「#1415・HZ-570・UI-5-6（結果への対応。医師）…」（本物のサーバーとブラウザ。状態の違う3つの指示で、選んだ後・読み込み中・失敗のときに並びの上端が動かない。1366×660 で、応答を遅らせないときと 400ms 遅らせたときに、2度押しの後、最初に押した指示とそのメモが出ている。氏名8〜20字で動かない）。最初の版に戻すと落ちた。
  - `web/src/labFollowUps/LabFollowUpsScreen.headRow.test.tsx`「医師：見えない場所取りは…」「看護師：見えない場所取りは…」と「連絡がつかない試みを記録すると…」（記録で状態が替わっても、取る場所が同じ）。
  - `web/e2e/lab-followups-head.e2e.ts`「#1415・HZ-570（結果への対応。医師）：開いた指示が4件・5件の患者で、1件目を画面から取り下げ…」（並びの中の送り。1366×660・1920×1080。2度押しの後、押した指示が開き、並びの送りの位置・行の順が変わらない）。直す前の版では、4通りとも1つ上の指示が開いて落ちた。
  - `web/src/labFollowUps/LabFollowUpsScreen.headRow.test.tsx`「HZ-570：対応済みにした指示の行は…」「HZ-570：一覧の行から開いた閉じた指示の行は…」（偽の API。別の指示を選んでも行が消えない）。行を残す条件を外すと2件とも落ちた。
- 残る危険（指示の並びの中の送り。#1415 の PR A。前からの形）：記録した直後の並びの読み直しが届くと、閉じた指示が並びの後ろへ移り、開いている指示の行が上へ詰まる。その瞬間に並びを押すと、隣の指示に当たりうる。［閉じたものを表示］を2度押しすると、2回目が、同じ場所に出た閉じた指示を開きうる（どちらもコードを読んだ判断で、動かしていない）。
- 残る危険（指示の並びの位置。#1415 の PR A）：見ている間に別の職員が結び付けを取り消すと、状態の文が「対応済み（後で結び付けが取り消された）」などの長いものに替わり、読み直したときに見出しの行が伸びて並びが動くことがある。
- まだ確かめていないこと（#1415 の PR A）：指示が替わると詳細の部品を作り直す指定（`key`）は、外しても落ちる試験がない（PR #1574。前の応答を捨てる守りと二重にしてある）。指示を選び直す間に遅れて届く応答は、本物のサーバーとブラウザでは確かめていない。

### HZ-571 伝えていないのに対応済みになる。誤って閉じたまま戻せない

- 対策：完了は明示の記録だけ（つながった試みでは閉じない。6.1）、対応済みにするは確かめの窓（方法に既定なし。13.8）、誤記の印で戻せる（6.5。詳細 LF2 の対応の記録の行ごとに［誤記の印を付ける］と確かめの窓（理由は必須）を置いた。受診時に説明の完了の印は医師だけ）、冪等キー。窓を開いた後に別の職員が先に対応済みにしたときは、窓の中で知らせ、詳細と指示の並びを読み直す（13.8・13.9。同じ患者にもう一度電話する誤りを減らす）。
- 確かめている試験：`LF5_*`・`LF6_*`・`LF12_*`（`Issue536FollowUpAcceptanceTests`）。詳細の画面の「誤記の印を付ける」（理由が空の間は押せない、開いている患者で `retraction` を送る、印の付いた行と医師でない職員の受診時に説明の完了には出さない）と「窓を開いた後に別の職員が先に対応済みにした」（409 を窓の中に出し、読み直す）。書き出し→取り込みで、状態の移り変わりを破る行を拒み、取り込んだ後もトリガーが効くことは、出入（#949）`FollowUps_Import_RefusesRowsThatBreakTheStateTransitionsOfAnInstruction`・`FollowUps_Database_AfterImportTheAppendOnlyAndStateTriggersStillRefuseInTheTarget`。
- 確かめている試験（LF1。#950）：対応一覧画面「13.2・HZ-571 一覧にも帯にも、対応済みにする・連絡の試みを記録する・見たと記録する・確認済みにする操作を置かない（行からは書き込まない）」、対応一覧通し K-11（一覧から開いて対応済みにするまで）。
- 対策（患者を開いた側。#1026）：［受診時に説明したと記録する］は、診察画面で開いている患者の、今日の、取消でない受付からだけ出す。記録できたか分からない間は、同じ `requestId`・同じ中身だけを送り直し、欄を変えられない（分からないままの送り直しが 403 になっても、最初の操作を捨てない）。日時の初期値は窓・書式を開いた時刻で、空なら送らない。日時の欄がない「いま説明した」は、端末の時刻でなくサーバーの時刻で残す（端末の時計が進んでいると断られ、説明したのに記録できなかった。PR #1090 のコード M1）。窓のない操作（連絡の試み・取り込めていない訂正を見た）が失敗しても、フォーカスは押したボタンに残り、続けて送り直せる（PR #1090 の画面 U2）。前の記録の後の読み直しが、次に押したボタンの送信中に終わっても、前のボタンへは移らない（同 U5）。医師でない職員の「受診時に説明」の完了と、その誤記の印の 403 は、拒否の記録と監査に残す。
- 確かめている試験（#1026）：患者側画面「［受診時に説明したと記録する］を出す条件」・「受診時に説明したと記録する窓」・「指示を取り下げる窓」・「LF2 の送り直し」の各節と「操作の順番を入れ替えても成り立つ」（種 1026・10261・10262）、「PR #940 のコード N1：結び付けが取り消された後の完了に誤記の印を付ける窓は、「開いた状態（対応待ち）に戻ります」と言わない」。患者側部品「指示を取り下げる窓：記録できたか分からない間の送り直しと閉じ方」。対応拒否API `A_nurses_or_clerks_explained_at_visit_completion_is_403_…`・`A_nurses_retraction_of_an_explained_at_visit_completion_is_403_…`。患者側通し「K-12・K-13…」（説明したと記録する・対応済みにするまでと、その後のフォーカス）。
- 確かめている試験（PR #1090 のレビューの直し）：詳細の画面「UI-7-6・FS-7 操作の後のフォーカス」の節（通信切れと送り直し、400、［見たと記録する］の通信切れ、409 で書式が消えた後、誤記の印を付けた後、前の記録の読み直しが遅れて終わったとき）。患者側読み通し「FS-7・UI-7-6…」（本物のブラウザで、キーボードだけで送り直す）と「HZ-573・HZ-579…」（端末の時計を90秒進めて「いま説明した」を記録できる）。
- 起こりうること・対策（見出しの行の状態。#1415 の PR A）：記録した後も見出しの行に前の状態が残ると、「対応待ち」と読んで同じ患者にもう一度電話する、または誤記の印で開いた状態に戻ったのに「対応済み」と読んで連絡が漏れる。対策：見出しの行の状態は、下の中身と同じ応答から出し、記録の後と、別の職員が先に対応済みにしていた（409）ときに読み直して替える。読み直しに失敗したら、前の状態を残し、「最新の内容は読み込めていません。［読み直す］を押してください。」と出す。
- 確かめている試験（#1415 の PR A。偽の API）：
  - `web/src/shell/labFrame.acceptance.test.tsx`「#1415・HZ-571：結果への対応（LF2）で記録した後、読み直すと…」の4件（対応済みにした、取り下げた、どちらかをしようとしたら別の職員が先に対応済みにしていた（409）2件。見出しの行の状態が替わり、［指示を取り下げる］が消える）。記録の後に読み直さないようにすると、LR・LF2 の画面の試験が10件落ちた（PR #1574 の実装者の記録）。
  - `web/src/labFollowUps/LabFollowUpsScreen.headRow.test.tsx` の3件：「対応済みの記録に誤記の印を付けると…」（「対応待ち」に戻る）、「連絡がつかない試みを記録すると…」（「連絡がつかず残す」に替わる）、「見出しの行（患者ID・氏名・種類・前に読んだ状態）は残り…」（誤記の印の後の、詳細の読み直しの失敗だけ。［読み直す］で今の状態に替わる）。
- まだ確かめていないこと（#1415 の PR A で気づいた、前からの形。直していない）：記録の後の読み直しに失敗した知らせが、［読み直す］で読めた後も残る。記録の後に指示の並びの読み直しが失敗すると、詳細ごと「読み込めませんでした」に替わり、記録した知らせが消える（記録できたか分からず、もう一度電話しうる。［読み直す］で読めれば、記録と状態が出る）。

### HZ-572 結び付けを取り消した結果に基づき、誤った患者に連絡し続ける・連絡したことに誰も気づかない

- 起こりうること：取消の後も指示が開いたまま残る。取消の後に伝えた記録へ誤記の印を付けて、別人の結果を伝えた知らせが弱まる・消える（PR #932 の臨床安全 S3）。同じ患者に取消の知らせが2件（患者に伝えていたものと、伝える前に中止になったもの）あり、中止になった方を選んで確かめたと記録したのに、伝えていた方に記録され、訂正の連絡が要る知らせが消える（#950 の受入テストの実装前の確かめ）。医師の「自分が指示した」の範囲で、一覧の上の1行の件数が開いた先と食い違い（1件と出て開くと0件、または知らせがあるのに出ない）、医師が「もう誰かが確かめた」と読んで訂正の連絡が抜ける。看護師Aの送信が届かず、その間に看護師Bが記録し、Aの送り直しに「記録しました」と出て、Aのメモ（訂正の連絡が要る、など）が残っていないことに気づかない（どちらも PR #1047 のレビュー）。
- 対策：状態 `stopped_by_unlink`（6.1）、担当の職種と指示した医師への知らせと `contactedPatient`（取消の時点の事実で決め、`after_unlink = true` の印では変えない。6.7）、`after_unlink` の一致をトリガーで確かめる（5.3）。指示した医師への知らせは、確認メモの取消の知らせを「確認した、または指示した医師」に広げた（`/api/lab-reviews/pending` の `unlinkNotices[].followUps[]`）。担当の職種には LF1 で、左の列の「知らせ（N件）」、どの範囲でも一覧の上に出る1行（件数は範囲の［知らせ（N件）］・開いた先と同じ 7.3a の `unlinkNotices`。読めないときは消さずに、読めないことを出す）、知らせの範囲（患者に伝えていたものを先に、太い破線の枠で）を出し、確かめの窓は知らせの指示 ID で送る（患者では決めない）。送った結果が分からない間は同じ操作（同じ `requestId`・同じ本文）だけを送り直し、先に別の職員が記録していたときは、送り直しでも、今回のメモが残っていないことを伝える（残っている記録が誰のものかを API が `ackedBy` で返す）。記録できたか分からないまま窓を閉じ、知らせが消えていたら、記録されていることを伝える。送信中もメモを変えられない（#950）。
- 確かめている試験：`LF7_*`・`LF8_*`（`Issue536FollowUpUnlinkAndPatientAcceptanceTests`。`LF8_relinking_to_P2_…` は、P1 の側の指示に印・値・確認の状態が出ないことに加えて、結び付け直した先（P2）の報告の確認の状態が「未確認」（`pending`）で、訂正の事実が `correctionState = corrected` で出ることを確かめる。テスト担当が 9f655bf5 で期待を確認メモ 5.4 に合わせた）、`LF17_*`。書き出し→取り込みの後の守りは出入（#949）`FollowUps_Database_AfterImportTheAppendOnlyAndStateTriggersStillRefuseInTheTarget`・`FollowUps_Import_RefusesRowsThatBreakTheStateTransitionsOfAnInstruction`。
- 確かめている試験（LF1。#950）：対応一覧画面「REQ-602-5・HZ-572 取消の知らせの範囲」「REQ-602-5・HZ-572 取消の知らせの確かめの窓」の各試験（「HZ-572 同じ患者に「伝えていた」と「中止になった」の2件があるとき…「中止になった」方の窓と送り先はその指示で、「伝えていた」知らせは残る」を含む）、対応一覧API `R6_reading_the_list_records_one_list_view_and_one_patient_view_per_former_patient_in_the_notices_and_the_count_records_none`、対応一覧SQL（記録した時点の職種、種 951）、対応一覧通し V-13・K-11、対応一覧実装「HZ-572 一覧の上の知らせの1行は、どの範囲でも、範囲の［知らせ（N件）］・開いた先と同じ知らせを数える」の各試験（医師の「自分が指示した」の範囲の「自分が指示した看護師の担当の知らせだけがあるとき、1行を出さない…」と「別の医師が指示した医師の担当の知らせがあるとき…1行を同じ件数で出し…」、「UI-6-10 件数だけを読めないとき…」を含む）、「記録の結果の伝え方」（「最初の送信が失敗した後の送り直しが 200 のとき…」「送信中と送り直しの間は、メモを変えられない…」を含む）、「失敗の後に［やめる］で窓を閉じ、読み直しで知らせが消えたときのフォーカス」、対応一覧SQL `Resending_an_unlink_ack_says_whose_record_remains_so_another_nurses_record_is_not_reported_as_mine`（送り直しで、残っている記録が誰のものかを返し、別の看護師のメモだけが残る）。
- まだ確かめていないこと：対応の指示を介さずに結果を伝えた職員には知らせが届かない（HZ-528 の「まだ確かめていないこと」）。
- 起こりうること（同じ検体かもしれない別の報告の取消。#1169）：報告 A と、同じ検体の送り直し X が同じ患者に結び付き、X に対応の指示がある。A が「この患者の検体ではない」と取り消されても、X の指示は中止にならない。対応の担当（医事職員は検査結果の画面を読めない）が疑いを知らないまま、別人の値かもしれない結果で患者に連絡する。伝えて閉じた後の取消では、伝え直しの判断が漏れる。
- 対策（#1169。`lab-result-followups.md` 6.6b）：当たるかは #1133・#1145 と同じ1か所の条件（`LabResultMatching.SameSpecimen`）で決め、表に残さず読むたびに求める。
  - 注意：対応の一覧・詳細・患者ごとの指示の並び・結果の表の「対応」の欄・確認し直す窓の表に出す。担当に返すのは `specimenDoubt: { confirmedByPhysician }` だけで、A の値・理由・職員・ほかの患者のことは返さない。項目のない応答は「読み込めませんでした」にし、疑いなしと出さない。
  - 完了の止め：X のこの結び付けを確認したか対応を指示した医師が、A の取消の知らせを確かめたと記録するまで、対応済み・受診時の説明・「いま説明した」を 409 `lab-followup-specimen-doubt` にする。当たる取消が複数なら全部の記録が要る。A を同じ患者に結び付け直しただけでは外れない。連絡の試み・誤記の印・取り下げは止めない。
  - 伝えた後：確かめ待ちの間は、完了した指示も開いている一覧の先頭に戻し、件数（`specimenDoubtCount`）に数える。
  - 医師が記録した後も注意は残す（A が同じ患者に結び付け直されていれば消える）。
  - 知らせが出ない医師しかいないとき：指示した医師に頼むか、別の医師が指示し直すと、その医師にも知らせが出て外せる。
- 確かめている試験（#1169。API。`tests/Zero.Api.Tests/Orders/Issue1169SpecimenDoubt{Acceptance,Information,Order}Tests.cs`・`Issue1169ImplementationTests.cs`）：
  - 注意と並び・件数：`LF20_undoing_the_other_report_marks_the_nurses_and_the_clerks_instructions_everywhere_and_puts_them_first`・`LF20_a_limited_list_still_counts_every_doubt_and_keeps_the_oldest_doubt_first`。当たらない取消では変わらない：`LF21_unrelated_undos_change_neither_the_mark_nor_the_order_nor_the_counts_and_the_completion_goes_through`。
  - 完了の止めと外し方：`LF22_until_a_physician_confirms_no_role_can_complete_but_attempts_retractions_withdrawals_and_instructions_go_through`・`LF22_explaining_right_now_is_refused_without_leaving_an_instruction_and_the_same_instruction_goes_through_without_it`・`LF22_only_a_doctor_involved_in_the_resend_releases_the_completion`・`LF22_when_two_matching_reports_are_undone_both_have_to_be_confirmed`・`LF22_a_confirmation_made_before_the_resend_arrived_counts_once_that_doctor_is_involved_in_the_resend`、実装 `Resending_a_recorded_completion_after_the_undo_returns_the_same_result_while_a_new_completion_is_refused`・`Resending_a_recorded_explained_right_now_instruction_after_the_undo_returns_the_same_result_while_a_new_one_is_refused`。
  - 結び付け直し：`LF23_linking_the_undone_report_back_does_not_clear_the_doubt_until_the_doctor_confirms`・`LF23_after_the_confirmation_linking_back_clears_the_mark_and_another_undo_of_the_same_report_brings_the_stop_back`・`LF23_linking_the_undone_report_to_another_patient_keeps_the_mark_after_the_confirmation`・`LF23_another_matching_undo_after_the_confirmation_brings_the_doubt_and_the_stop_back`。
  - 伝えた後・取り下げ・X の取消：`LF24_an_undo_after_the_completion_brings_the_instruction_back_first_until_a_doctor_confirms`・`LF24_marking_the_completion_as_a_mistake_reopens_it_with_the_doubt_and_the_stop`・`LF24_a_withdrawn_instruction_leaves_the_open_list_silently_and_only_undoing_the_resend_tells_that_the_patient_was_contacted`・`LF24_undoing_the_resend_itself_replaces_the_doubt_with_the_undo_notice`。
  - 返す情報：`LF25_the_undo_adds_nothing_but_the_doubt_and_its_count_and_never_tells_about_the_undone_report_or_the_other_patient`。
  - 同時と順番：`LF26_when_the_undo_meets_the_completion_it_ends_either_not_completed_or_completed_and_listed_with_the_doubt`・`LF26_in_any_order_the_doubts_the_list_the_count_and_the_stop_agree_and_some_doctor_can_always_release_it`（種 1169・11691・116911）。
  - 書き出しと取り込み：`LF27_unconfirmed_and_confirmed_doubts_and_one_raised_after_the_completion_survive_export_and_import_with_the_same_stop`（`Issue1169SpecimenDoubtExportTests`）。
  - 医師の知らせの項目と外せる道：`LF28_concerns_me_is_true_for_the_reviewer_and_the_instructor_of_the_resend_false_for_the_undone_reports_reviewer_and_predicts_the_release`・`LF28_a_doctor_who_reviewed_only_the_previous_link_of_the_resend_is_not_concerned_and_does_not_release_it`・`LF28_told_patient_says_whether_any_instruction_of_the_resend_has_a_live_record_of_telling_the_patient`・`FS13_when_the_involved_doctor_is_away_another_doctor_who_instructs_on_the_resend_gets_the_notice_and_releases_the_stop`（開いている指示・対応済みの指示）。#1199 で X の前の結び付けだけに関わった医師にも知らせが出るようになった後も、その医師の既読では止めが外れず、今の結び付けに関わる医師の既読で外れること：再取消 `The_ack_of_the_doctor_of_an_earlier_link_does_not_release_the_completion_of_the_follow_up_on_the_remaining_resend`（略号は HZ-520 の前の説明）。
- 確かめている試験（#1169。画面。偽のサーバー）：
  - `web/src/labFollowUps/lf1List.acceptance.test.tsx` の「FS-9・HZ-572 一覧の「確かめ」の列…」（FS-11 の一覧を含む）。
  - `web/src/labFollowUps/patientSide.acceptance.test.tsx` の「FS-9・FS-10・HZ-572 診察画面・検査結果の画面の「対応」の欄（#1169）」（FS-11 の結果の表を含む）。
  - `web/src/labFollowUps/specimenDoubt.acceptance.test.tsx` の「FS-9・HZ-572 担当…」「FS-9・HZ-572 医師に出す注意」「FS-9 疑いのない指示では…」「FS-10・HZ-572 ［対応済みにする］を押せない理由と、409」「FS-10・HZ-572 確かめ待ちの注意の［読み直す］」「FS-11・HZ-572 詳細の応答に…」。
  - `web/src/labResults/specimenDoubtNotice.acceptance.test.tsx` の「FS-12・HZ-572 医師の知らせと、確かめたと記録する窓…」。
  - `web/src/labFollowUps/specimenDoubt.test.tsx` の「FS-14・HZ-572 指示を取り下げる窓…」「HZ-572・HZ-573 確認し直す窓の「この報告への対応」の表の印」「FS-11・HZ-572 患者ごとの指示の並び（7.2）の応答」「UI-7-6・HZ-572 ［読み直す］が、記録の後の読み直しに追い越された」。
- 確かめている試験（#1169。通し。本物のサーバー。一覧の見え方は応答の差し替えを含む）：`web/e2e/lab-specimen-doubt.e2e.ts` の「HZ-572・流れ…」「HZ-572・FS-13…」（開いている指示）、`web/e2e/lab-followups-reading.e2e.ts` の「V-12（診察中・同じ検体の取消を医師がまだ確かめていない…）」、`web/e2e/lab-remaining-resend.e2e.ts` の「HZ-572・LI-V22（#1169…）」、`web/e2e/lab-followups-list.e2e.ts` の V-10、`web/e2e/lab-followups-patient.e2e.ts` の V-11。
- わざと壊す確かめ（#1169。PR #1204 の本文の表）：11通りを1つずつ壊し、どれも API の試験が落ちた。
- 残る危険（#1169）：
  - 連絡の試みは止めないので、注意を見落として伝えることはありうる。
  - 医師が中身を確かめずに知らせを記録すると、完了の止めが外れる（注意は残る。HZ-546）。
  - 採り直した正しい検体でも1度止まる。注意が見慣れて読まれなくなりうる。
  - 条件が #1145 と同じなので、採取日とファイルの指示の両方が変わった送り直しと、二重の登録（別の患者 ID）には出ない。
  - A が同じ患者に結び付け直されていて医師の既読もあると、担当には何も出なくなる。順番は問わず、既読の後に事情を知らない職員が結び付け直しても注意が消え、記録した医師にも伝わらない。
  - 指示を取り下げると、疑いが残っていても担当の一覧に出ない（詳細と患者ごとの読みには出る）。つながった試みで患者に伝えていた場合も同じ。X の結び付けを取り消せば 6.7 の知らせが出る。
  - 対応済みの指示は、医師が知らせを記録すると担当の一覧の先頭から消え、記録を打ち消さずに戻す操作はない（画面の設計の N2）。
  - この仕組みを入れる前に付いた既読と、古い書き出しから取り込んだ既読も「医師が確かめた」と数える。その医師は、止めを外す記録だとは知らされていない。
- まだ確かめていないこと（#1169。PR #1204 の本文）：患者に伝えた後で知らせが4つ重なった医師の詳細は測っていない（V-11 の状態に入っていない）。診察画面で取消の囲みのある報告が自動で開くと、囲みと先頭の値を見せる送り（LI-V19・V20）で「受診時に説明する結果」の件数の行が上へ隠れる（V-12 の通し試験はタブの名前の件数を照らす）。一覧は、カナが17字の患者が並ぶと 1366 の幅で表が横にはみ出し、「確かめ」の印の端が切れる（この PR より前からの作り）。
- 対策（#1026）：詳細（LF2）に、取消の知らせを確かめた記録（誰が・いつ・メモ）を出す。LF2 の同じ窓も `ackedBy` を使い、先に別の記録があったときは「記録しました」と言わず、今回のメモが残っていないことを伝える。LF1 で「記録できたか分からない」まま閉じた知らせの控えは、指示の ID ごとに持ち、知らせの範囲を読めたときにだけ外して、消えていた知らせを患者ごとに伝える。#1026 より前は、(1) 窓を閉じた後の読み直しが失敗した、(2) 範囲を切り替えた、(3) 2件続けて分からなくなった、の順番で、知らせが黙って消えていた（PR #1047 のコード R5・臨床安全 R7・動作確認 R4）。
- 確かめている試験（#1026）：患者側画面「LF2 の取消の知らせ」の節（確かめた記録が出る、`ackedBy` の4通り、訂正を見たと記録する間に結び付けが取り消されたときの知らせ）、「LF1 の「記録できたか分からない」知らせの控え」の節（上の (1)〜(3) を1つずつ）。
- 残る危険（LF1 の「記録できたか分からない」知らせが黙って消える順番。#1026 のコードを読んで分かったもので、試験はない）：控えは一覧の画面の中にだけある。
  - 記録できたか分からないまま窓を閉じ、知らせを読み直せないうちに、一覧の画面を離れる（患者を開く、左の列からほかの画面へ移る、左の列の［対応待ち］・［知らせ］を押して開き直す、ブラウザを読み込み直す）と、控えも失われる。戻ったときに知らせが消えていても、何も伝えない。
  - 窓を閉じた直後の読み直しが、サーバーが最初の送信を書き終える前に届くと、知らせはまだ並びにあり、控えはそこで外れる。次に読んだときに消えていても、伝えない。
  - 控えのある間に別の患者の知らせを記録し、先に別の職員の記録があったとき、続く読み直しで控えの知らせが出ると、「今回のメモは残っていません」の知らせと入れ替わる（知らせの場所は1つ）。
  - どれも、サーバーに記録は残っている（誰が・いつ・メモは LF2 で読める）。起こりうるのは、先に別の職員が記録していて自分のメモが残っていないのに、書いた人がそれに気づかず、訂正の連絡が抜けること。
- 残る危険：確かめた記録のメモは、LF2 を開いた人にだけ見える。窓のメモに「訂正の連絡が要る。医師に頼む」と書いて記録すると、知らせは一覧から消え、頼んだ相手には何も届かない（PR #1047 の臨床安全の E1 の残り）。
- 医師への取消の知らせの文（#550 の E1）：「患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してください。」に広げた。確かめている試験：`web/src/labResults/unlinkNoticeVersions.acceptance.test.tsx`「訂正の連絡の文は、渡した紙・写しにも触れる（知らせと確かめの窓）」。対応の担当の知らせ（LF1・LF2）の文は変えていない。紙・写しのことは、担当には出ない（HZ-600）。

### HZ-573 訂正の前の値を伝える。訂正後の値を誰も確かめないまま閉じる

- 起こりうること：担当が訂正の印を確かめた後、医師が訂正後の値を見ないまま閉じる（PR #932 の S2）。値を見ていない職種（医事職員）が「訂正後の値を見た」と記録して印を消し、訂正の前の値を伝える。医事職員が API の応答から訂正の前後の値を読む（PR #935 の M1）。指示のメモが長い報告で、対応の欄が値を覆い、基準範囲外の値や訂正の印が読めないまま説明する（PR #1090 の最初の版。臨床安全 S1）。項目の多い報告を確認し直すとき、「この報告への対応」の表が窓の下に隠れ、訂正の前の値をもう患者に伝えたことに気づかないまま確認済みにする（同じ版。画面 U1）。
- 対策：訂正の印は結び付けが生きている指示だけ（6.6 の1）、報告が確認済みでなければ閉じられない（6.4 の5・6）、訂正の印の確かめは `record.history.read` を持つ職種だけ（医事職員は 403 `cannot-read-values`。6.6 の4・8）、値の並べは値を読める職員にだけ返し `correctionValuesWithheld` を返す（7.1）、画面は値の表と［訂正後の値を見たと記録する］を応答で出し分ける（13.6 の2）。
  画面の［訂正後の値を見たと記録する］が送る `resultIds` は、詳細（7.4）が返す今の値の ID の全部（`correctionValues.currentResultIds`。値の並べを返す職員にだけ返す）。PR #940 の最初の版は変わった項目の ID だけを送り、一部の項目だけが訂正された報告で必ず 409 になって印を消せなかった（コード M1・臨床安全 S1）。
- 確かめている試験：`LF9_*`（`Issue536FollowUpCorrectionAcceptanceTests`。医事職員と値の (1)〜(4)）、`LF9_one_item_corrected_the_ids_the_detail_returns_are_enough_to_ack_…`（`Issue536FollowUpReviewFixTests`。1項目だけの訂正で、詳細が返す ID で 201、変わった項目の ID だけでは 409、医事職員の詳細に ID の並べが出ない）、`LF17_*`、出入（#949）`FollowUps_Import_RefusesRowsWrittenByStaffWithoutTheRoleAtThatTimeIncludingACorrectionAckByAClerk`（取り込みでも、医事職員が訂正を確かめた行を拒む）と `FollowUps_Import_RefusesExplanationsOnAnotherDayAcksByANonAssigneeAndTwoNeverClosedInstructions`（担当の職種でも医師でもない職員の確かめを拒む）、画面 `FS6_*`・`FS8_*`、詳細の画面の「訂正後の値を見たと記録する：送る resultIds は今の値の全部」（窓が送る `resultIds` が応答の `currentResultIds` と一致する）と「訂正が届いた（409 lab-report-changed-since-view）」（窓の中で知らせ、読み直した値で確かめ直す）。
- 対策（報告の詳細。#1092）：`GET /api/lab-reports/{reportId}` も、`record.history.read` を持たない職員（医事職員）には、値の並べ（`items`・`results`・`history`）と確認の履歴の見た値を応答に入れず、項目の名前と `valuesWithheld: true` だけを返す。それまでは医事職員にも値を返していたので、対応の詳細で隠した値をこの口から読めた。
- 確かめている試験（#1092）：詳細読み `A5_LI_V11_a_linked_report_the_clerk_gets_item_names_only_and_no_value_list_value_id_or_reviewed_values_while_nurse_physician_and_dietitian_get_values`・`A5_LI_V11_a_never_linked_or_unlinked_report_withholds_values_from_the_clerk_only_and_the_dietitian_is_403`・`A5_the_decision_follows_the_permission_and_not_the_clerk_role_a_clerk_who_is_also_a_nurse_gets_values`／読み順番 `A2_A4_A5_in_any_order_…`。
- 確かめている試験（LF1 の行の印。#950）：対応一覧画面「HZ-573・HZ-579 確かめの印は、その行にだけ、当てはまるものをすべて文字で出す（訂正された・医師の確認待ち・取り込めていない訂正・検体の取り違えの疑い）。なければ「印なし」」。
- 対策（#1026）：訂正の後に医師が確認し直す窓に「この報告への対応」の表を出す（指示ごとの種類・メモ・状態と、患者に伝えたか・いつ・方法）。伝えたかを読めないときは「伝えていません」と言わず、読み込めないと書く。閉じた指示は、確認の後に新しく指示すると書く。対応の件数と患者に伝えた件数は、値の表の前の、スクロールしても隠れない所にも1行で出す。指示を読めていないときは、その1行を「この報告への対応を読み込めていません。患者に伝えた後かもしれません。…」にし、対応がないように見せない。報告の対応の欄は、上に留まる見出しに入れず、値と一緒にスクロールさせる（メモは省略しない）。
- 確かめている試験（#1026）：患者側画面「訂正の後に確認し直す窓の「この報告への対応」」の節と、「PR #940 のコード N1：訂正後の値を見たと記録する間に結び付けが取り消されたら（409）…」。患者側通し「V-11…」（訂正・取り違えの疑い・医師の確認待ちの3つの知らせと、押せない理由が全部見える。詳細の応答の一部を差し替えた）。
- 確かめている試験（PR #1090 のレビューの直し）：患者側読み通し「HZ-573・HZ-579…」（医師、1366×768 と 1366×660、8項目。メモ500字の指示3件と、51字の指示2件で、全項目の値がスクロールで読める。診察画面と検査結果の画面の両方。確認し直す窓を開いた直後に、対応の件数と伝えた件数の1行と実行のボタンが見える）、患者側部品「HZ-573・HZ-579 報告の対応の欄の置き場」「HZ-573 確認し直す窓の、隠れない1行」（読めていないとき・伝えたか読めないときの文を含む）。
- 残る危険：確認し直す窓の1行は件数だけで、何をいつ伝えたかは値の表の下までスクロールしないと読めない。指示を読めていないと書いても、確認済みにする操作は止めない。
- 残る危険（結果への対応 LF2。#1415 の PR A）：1366×660 の医師の画面で、見出しの行が2段になる患者（氏名が長い）か、指示が5件ある患者（氏名が短くても）では、確かめの知らせが4つ重なると、3つ目からの知らせと［対応済みにする］が下の端で切れる。「結果が訂正されました」が隠れると、電話の前に気づかず、訂正の前の値を伝えうる。左の区画を送れば読める。取り違えの疑いの知らせは先頭に出る。［対応済みにする］は、訂正の印が消えるまで押せない（V-11 が見る状態は、氏名10字・指示1件だけ）。

### HZ-574 指示された対応が誰の一覧にも出ない

- 起こりうること：担当の職員が患者を開かないかぎり、指示・訂正の印・取り込めていない訂正の印・取消の知らせがあることに気づかない。一覧と件数の絞り込みが、指示の状態（6.1）と食い違い、開いた指示が一覧から落ちる。
- 起こりうること（形の版25以下の書き出しから戻したとき。PR #940 の臨床安全 S3 の5で足した経路）：版25以下の書き出しは対応の7表を持たない（版26で入れた。#949）。それを取り込む（復元・移し替え）と、開いた指示が誰の一覧からも消え、「伝えた」「取消の後に伝えていた」の記録も消える。
- 対策：種類の `assignee_role` は変えない（5.1。トリガーが拒む）、一覧の条件（6.8）、完了は明示だけ。書き出し・取り込みに7表を入れた（#949、形の版26。設計メモ 12節、`tenant-export.md` 26節）。取り込みは、API が受けた正しい操作の並び（同じ種類の開いた指示が2つになる並び、確かめた後に結び付けを取り消した並びを含む）を拒まない順で入れる。版16〜25の書き出しは対応の行を持たないので、取り込むと知らせ `orders.lab_followup_not_in_export` をいつも出す（元に対応があったかは古い目録から分からない）。**知らせが出たら、元がまだ動くなら、版26で書き出し直す。それができなければ、元の医療機関の「対応待ち」の画面（LF1。看護師・医事職員・医師のそれぞれで開く。#950 より前の版では画面がなく、一覧の API だけ）で、(1) 開いた指示、(2) 結果が訂正された印・取り込めていない訂正の印のある指示、(3) まだ確かめていない取消の知らせ（特に「患者に伝えていた」もの）を確かめ、取り込み先で引き継ぐ。(1)(2) は指示を出し直す。先に対応の種類を登録しておく（種類も7表の1つなので、版25以下には入っておらず、種類がないと指示を出せない）。(3) は取り込み先で作り直せないので、元で訂正の連絡が要るかを判断し終える。**
- 確かめている試験：`LF4_*`・`LF15_*`・`LF16_*`（API の一覧の口）。出入（#949）：`FollowUps_RoundTrip_AllSevenTablesSurviveExportAndImportWithEveryColumn`（7表の全列）、`FollowUps_RoundTrip_ListsNoticesCountsAndDetailsLookTheSameAndTheApiKeepsRefusingInTheTarget`（取り込み先の一覧・知らせ・件数・詳細が元と同じ）、`FollowUps_RoundTrip_TwoOpenInstructionsOfTheSameKindReachedByRetractingACompletionAreImported`、`FollowUps_RoundTrip_AcksMadeBeforeTheLinkWasCancelledAndTheUnlinkNoticeAckOfAPhysicianWhoOnlyInstructedAreImported`、`FollowUps_RoundTrip_AnExplanationAtAVisitThatWasCancelledAfterwardsIsImported`、`FollowUps_RoundTrip_AnyOperationOrderAcceptedByTheApiIsImportedWithTheSamePatientsAndStates`（種 9491〜9493）、`FollowUps_Import_AVersion25ExportReportsThatFollowUpsAreNotInTheExportAndTheCurrentVersionDoesNot`（版25の知らせ。今の版では出ない）。
- 対策（患者を開かずに気づく。#950）：LF1 対応待ちの一覧・知らせ・左の列の件数（読めないときは「（件数を読み込めません）」で0件と見分ける）。一覧と件数の絞り込みは SQL で行い、条件は `LabFollowUpState`（6.1）の意味を写したもの。上限で切れた一覧は、出した件数と全部の件数を出す。
- 確かめている試験（#950）：対応一覧API `R2_R3_every_boundary_instruction_is_in_exactly_the_list_6_8_says_in_the_order_it_says_and_the_counts_match`・`R2_a_limited_list_keeps_the_first_rows_the_whole_counts_and_every_unlink_notice`・`R2_R3_seed_950_whatever_order_things_happen_in_the_counts_always_equal_the_lists_and_no_open_instruction_is_missing`、対応一覧SQL `Seed_951_…`（乱数の並びで、一覧・件数・詳細の状態が一致する）、対応一覧画面「REQ-605-2・HZ-574 左の列の件数」「REQ-605-2・HZ-574 LF1 の一覧」の各試験、対応一覧通し V-10・K-11、対応一覧実装「HZ-574 一覧の件数と読み直し」。
- 起こりうること（診察中の説明。PR #1090 の画面 U4・動作確認 M3）：「受診時に説明」の指示がある患者を診察中に開いても、［受診時に説明したと記録する］が画面の下に隠れて見つからず、説明や記録をしないまま診察を終える（件数の行は見えるので、指示があることは分かる）。
- 対策（診察中の説明。#1026）：引用の案内を対応の欄の後へ移す。件数の行の［採取 …］を1回押せば、報告がもう開いていても、対応の欄まで送る。この場で説明を記録できる指示を、対応の欄の先頭に置く（ほかの指示の長いメモの下や「ほか N件」に隠さない）。
- 確かめている試験（診察中の説明。#1026）：患者側読み通し「V-12・K-13（診察中・氏名が短い…」「V-12・K-13（診察中・氏名が長い…」（1366×768 と 1366×660、下書きなし・あり）、患者側部品「V-12・UI-7-6 引用の案内の置き場と、［採取 …］から対応の欄への移り方」の節と「この場で説明を記録できる「受診時に説明」は…」。
- 起こりうること・対策（患者の中の指示の並び。#1415 の PR A）：開いた指示が5件以上ある患者で、5件目からが指示の並びの下に隠れ、4件で全部だと読んで連絡が漏れる（PR #1574 の画面 U2）。対策：並びの右の端の、送っても動かない所に「開いている指示 5件」と出す。
- 確かめている試験（患者の中の指示の並び。#1415 の PR A）：`web/e2e/lab-followups-head.e2e.ts`「#1415・HZ-574（結果への対応。医師）：開いた指示が5件の患者で…」（1366×660・1366×768・1920×1080。5件目が隠れている間も、送った後も件数が見える）、`web/src/labFollowUps/LabFollowUpsScreen.headRow.test.tsx`「件数は、対応待ちと連絡がつかず残すだけを数える…」。
- 残る危険（患者の中の指示の並び。#1415 の PR A）：開いた指示が4件以上あって閉じたものもあると、［閉じたものを表示］は並びの下に隠れ、手がかりは縦のスクロールバーだけ。閉じたものがあることに気づかないことがある。
- まだ確かめていないこと：左の列の件数は、画面を移ったとき・記録したとき・一覧を読んだときに読み直し、時間では読み直さないので、開いたままの間に出た指示はすぐには数に入らない。
- 残る危険：閉じたものの範囲は古い順に上限までで、上限を超えると新しく閉じた指示が出ない（6.8 の日付の絞り込みは API にまだない）。
- 残る危険：版25以下で書き出したものしか残っていないとき、書き出しの後ろにあった開いた指示は戻せない。知らせは「対応が書き出しにない」ことだけを伝え、何件あったかは分からない（運用者が、確認済みの報告を医師と見直す）。

### HZ-575 確認済みにして指示を出さなかった結果が、誰の一覧にも出ない（CASE-03-R6 の穴）

- 対策：患者の結果の表（確認メモ 7.1）の `reports[].followUps[]`（確認済みで指示のない報告は `[]`。画面は「対応の指示なし」と出す。6.9）。
- 確かめている試験：`LF15_*`（指示した場合）。
- 対策（#1026）：診察画面の検査結果（X.参照）と検査結果の画面（LR）の、確認済みの報告に「対応」の欄を出し、指示がなければ「対応：対応の指示なし」と書く。読めていなければ「対応の指示なし」と言い切らず、読めていないと書く。確認済みにした窓を、そのまま対応を指示する段に変え、指示しないで終えるには［対応を指示せずに閉じる］を押させる。後からも［対応を指示する］で指示できる。
- 確かめている試験（#1026）：患者側画面「対応の欄」・「診察画面の件数」・「確認の窓の続き」・「指示がサーバーに残ったのに応答が失われ、そのまま窓を閉じた」の各節。患者側部品「指示を読めていないときは「対応の指示なし」と言い切らず…」。患者側通し「V-12・V-13…」（タブの名前の件数、［対応を指示せずに閉じる］の後の「対応の指示なし」）と「K-12・K-13…」。
- 残る危険：「対応の指示なし」は、その患者の報告を開いた人にだけ見える。指示しなかった場合を拾う一覧はない（設計メモ 14.1 の3）。本番前に決める（14.2 の臨床安全 R4）。

### HZ-576 ソフトが値から対応を決める・勧める、病状を告げる文面を作る

- 対策：種類とメモは医師が選ぶ・書く。値から既定・並びを変えない（6.2 の注、13.14）。
- 確かめている試験：`LF1_the_kind_list_is_in_display_order_has_no_default_…`。一覧の並びを値で変えないことは、対応一覧画面「13.3 の5・HZ-576 並びはサーバーの並びのまま（指示の日時・患者番号で並べ替えない）」と、対応一覧API `R2_R3_every_boundary_instruction_is_in_exactly_the_list_6_8_says_…`（#950）。

### HZ-577 指示の重なりで同じ患者に二重に電話する、誤った種類の指示が残る

- 対策：同じ結び付け・同じ種類の開いた指示は1つ（6.2 の5。アプリとトリガー）、取り下げ（6.5）。
- 確かめている試験：`LF2_*`・`LF6_*`。
- 残る危険（PR #1047 の臨床安全の R4・E2）：担当は職種の単位で、対応待ちの一覧は同じ職種の全員に同じ行を同じ順で出し、「いま誰かが対応している」印はない。2人の看護師が同じ行を同時に開いて、同じ患者に二重に電話することがある（先に対応済みにした後の記録は 409 で止まるが、電話は止まらない）。
- 対策（#1026）：指示・取り下げを記録できたか分からない間は、同じ `requestId`・同じ中身で送り直す。分からないまま閉じたら、報告・指示を読み直し、残っていた指示を対応の欄に出す（もう一度指示させない）。医師の［指示を取り下げる］の窓を置いた。詳細（LF2）の連絡の試みの書きかけは、一覧へ戻る・別の患者を開く・ログアウトする前に確かめる（E2 への対応。連絡した事実が残らず、もう一度電話する誤りを減らす）。同じ種類の指示がすでにあるときの［その指示を開く］は、応答を待つ間に別の画面へ移っていたら何もしない（後から開いた患者の書きかけを、確かめなしに消さない。PR #1090 のセキュリティ R1）。
- 確かめている試験（#1026）：患者側画面「指示がサーバーに残ったのに応答が失われ、そのまま窓を閉じた」の節、「途中で通信が切れたら、種類とメモを残し、送り直しは同じ requestId・同じ中身で送る（同じ指示を2つ作らない）」、「UI-3-8 連絡の試みの書きかけを、確かめなしに消さない」の節（ログアウトの前の確かめは試験にない）。患者側部品「指示を取り下げる窓：記録できたか分からない間の送り直しと閉じ方」。`web/src/shell/Workspace.labResults.test.tsx`「HZ-577・HZ-570 ［その指示を開く］…」の節（待つ間に別の患者を開いて書き始めた場合を含む）。
- 対策（#1363）：連絡の試みの書きかけ・結果が分からない記録があるまま、ブラウザのタブを閉じる・読み込み直す・「戻る」を押すと、ブラウザの確かめが出る（前は確かめなしに消えた）。確かめている試験：`web/src/labFollowUps/patientSide.acceptance.test.tsx` の「#1363 受入条件1・2・HZ-110：結果への対応で、…」。限界は HZ-110。
- 残る危険（PR #1090 の臨床安全 R4）：画面をロックしたとき（［ロック］と、無操作の自動のロック）も、画面が作り直されるので、連絡の試みの書きかけは確かめなしに消える。記録できたか分からない間にロックすると、送り直しに使う `requestId` も失われ、解除の後に同じ連絡をもう一度書くと、二重の記録になりうる。解除した後は、書き直す前に、詳細の連絡の記録の並びで残っているかを見る。

### HZ-578 「受診時に説明」を別の患者・別の日の受付に結び付ける

- 対策：受付の患者が結び付けの患者と同じ、受付が取消でなく今日（6.2 の4・7、6.4 の3）。説明した日時（`occurred_at`）の日本の日付が受付の診療日と同じでなければ 400 `occurred-not-on-visit-day`、今より後は 400 `occurred-in-future`（指示の口の `completeAtVisit` と記録の口の両方。設計メモ 14.2 の臨床安全 R2。PR #940 のコード M2 で足した。それまでは3日前の日時を今日の受付に付けられ、未来の日時は DB の CHECK で 500 になっていた）。
  取り込みも同じ日付の照らしをかける（`orders.lab_followup_not_on_visit_day`。#949。後で取り消された受付は拒まない）。
- 確かめている試験：`LF3_*`（`Issue536FollowUpAcceptanceTests`）、`LF3_explained_at_visit_with_a_time_not_on_the_encounters_day_is_400_…`（`Issue536FollowUpReviewFixTests`）、出入（#949）`FollowUps_Import_RefusesExplanationsOnAnotherDayAcksByANonAssigneeAndTwoNeverClosedInstructions`（説明の日時を前の日にした行）と `FollowUps_Import_RefusesInstructionsRecordsAndAcksThatPointToAnotherPatientReportLinkOrInstruction`（別の患者の受付）。
- 確かめている試験（［受診時に説明したと記録する］の窓。#1026）：患者側画面「［受診時に説明したと記録する］を出す条件」の節（別の日・取消された受付では出さない）と「受診時に説明したと記録する窓」の節（開いている患者・この受付・この指示で送る。別の患者・取消・今日でない受付の 409 を窓の中に出す）。

### HZ-579 取り込めていない訂正のある結果を伝えて閉じる。閉じた後の拒まれた訂正が担当に届かない

- 起こりうること（診察中の説明）：指示のメモが長い報告で、対応の欄が「取り込めていない訂正」の囲みを覆い、別人の検体の疑いがある結果と気づかないまま患者に説明する（PR #1090 の最初の版。臨床安全 S1）。
- 対策：指示の印（`blockedCorrection`）と担当の確かめ（6.6a）、`identity-changed` では確かめても閉じられない・ほかは確かめるまで閉じられない（6.4 の7）、画面の押せない理由（13.6 の3）。
- 確かめている試験：`LF19_*`（`Issue536FollowUpCorrectionAcceptanceTests`）、`LF17_*`、画面 `FS6_*`。出入（#949）`FollowUps_Import_RefusesExplanationsOnAnotherDayAcksByANonAssigneeAndTwoNeverClosedInstructions`（取り込みでも、担当の職種でも医師でもない職員の確かめを拒む）。LF1 の行の印は、対応一覧画面「HZ-573・HZ-579 確かめの印は、その行にだけ…」と、対応一覧通し V-10（印の右端が切れない）（#950）。
- 対策（#1026）：囲みは対応の欄の前に置き、対応の欄は上に留まる見出しに入れない。留まる見出しには「取り込めていない訂正あり」の印を残し、値までスクロールしても見える（件数の行の［採取 …］で対応の欄まで送ると、囲みは上へ隠れるが、印はボタンのすぐ上に残る）。
- 確かめている試験（#1026）：患者側読み通し「HZ-573・HZ-579…」（本物の拒まれた訂正と、メモ500字の指示3件で、囲みの全体がスクロールで読める）、患者側部品「HZ-573・HZ-579 報告の対応の欄の置き場」。
- 残る危険：連絡の試みは止めないので、画面の印を見落として伝えることはありうる。

HZ-528 への追記（#536）：前の患者（P1）の結び付けを取り消して P2 に結び付け直した後に訂正が届いても、P1 の側に残った対応の指示に訂正の印・取り込めていない訂正の印は付かず、P1 の詳細は値・印・確認の状態を返さない（設計メモ 6.6 の1・3、6.6a の1、7.4）。取消のある指示への確かめの行はトリガーが拒む。確かめている試験：`LF8_*`・`LF17_*`、画面 `FS5_*`。

HZ-501 への追記（#539）：受付一覧の行に `nextVisitLabCount`（その受付で「次回の受診時」に出した、今の検査の指示の数）を出す。目安と並べて、次の受診で採る検査があることを受付・予約の側で読めるようにする。確かめている試験：目安受付 `NV15_REQ512_2_3_encounter_rows_carry_the_guide_summary_without_memo_the_next_visit_lab_count_and_the_next_appointment`。

HZ-501 への追記（#533）：結果が今結び付いている指示（`ResultAvailable`）は「本日の検査あり」に数えない（検査の指示メモ 3.2）。結果が来た検査をもう一度採らないため。間の受診で採った結果が予定の受診の前に結び付いた場合も、予定の受診に印は出ない。指示より前に採った検体を手で結び付けて印が消える経路は HZ-525、一部の検査だけの報告で印が消える経路は HZ-526。確かめている試験：結果実装 `LR10_a_next_visit_order_is_counted_on_the_next_visit_before_its_result_and_not_after_…`・`HZ501_a_result_drawn_at_an_in_between_visit_and_linked_before_the_planned_visit_…`。

### 文書の作成と出力：療養計画書・紹介状（#550。M3-20b）

材料は `documents.md`（v0.4。設計メモ）の 15節の表と、PR #1151・#1157 のレビュー。**作成・確定・書き出し（A・B。PR #1187）と、印刷・交付・件数・見直しの時期（C。PR #1226）と、記録の版の印刷（D と、その窓 E1）と、文書を書く画面（E2a。PR #1318）と、渡す画面（文書の一覧・印刷・交付・訂正・取消。E2b。PR #1374）と、管理者の設定の画面（E2c）と、写しの窓（PR #1488）は実装済み**。どの行にも共通して、次のとおり読む（行ごとには繰り返さない）。

- 「対策」のうち、作成・確定・書き出し・印刷・交付・件数・記録の版の印刷の分は、サーバー（API・DB・取り込み）で働いている。画面の分のうち働いているのは、「文書を書く画面（#550 の E2a…）」「文書の一覧・窓口・訂正・取消の画面（#550 の E2b…）」「文書の設定の画面（#550 の E2c…）」「写しの窓（#550、PR #1488）」と「#550 の E1」の行に書いたものだけで、ほかは設計で決めたことにとどまる。紙の見え方は、通し試験の印刷用の表示と PDF で見ただけで、本物のプリンターでは確かめていない。節の番号だけのものは `documents.md` の節。
- 「確かめる予定」の DOC-xx は `documents.md` 13.1 の受入テストの番号。作成・確定・書き出し（A・B）の実装の PR で、できた試験の名前を「確かめている試験」に入れた。印刷・交付・件数（DOC-18〜23・36 と、DOC-32 のうち紙を渡す職員の応答）は、C の PR で同じように入れた。記録の版の印刷（DOC-28・37・38）は D の PR で入れた。渡す側（E2b）・設定（E2c）・写しの窓（PR #1488。DOC-V20 など）の分は、それぞれの画面の行に試験の名前を書いた。書く側の分は、「文書を書く画面（#550 の E2a…）」の行に試験の名前を書いた。
- 画面の設計は 20節（PR #1157）。DOC-V で始まる番号は、20.17 の画面の確かめの表の番号。画面と試験があるのは、書く側（E2a）・渡す側（E2b）・写しの窓（PR #1488）・管理者の設定（E2c）と記録の版の印刷の窓（E1）。
- 「写しの窓（#550、PR #1488）」の行の略号：Copy・CopyMarks・CopyLate は `web/src/documents/documents<略号>.acceptance.test.tsx`、CopyDialog・CarriedFix は `web/src/documents/documents<略号>.test.tsx`、紙の照らしは `web/src/documents/copyPaper.test.ts`、CopyPaper（サーバー、実 DB）は `tests/Zero.Api.Tests/Documents/Issue550CopyPaperTests.cs`、通し（写し）は `web/e2e/documents-copy.e2e.ts`。画面の試験は偽のサーバーで動く。本物のサーバーとつないで確かめたのは、通し（写し）に書いた流れだけ。
- 記録の版の印刷（REQ-324 の3・5。7.4）の危険は、HZ-528・HZ-541・HZ-589・HZ-596 と、HZ-148・HZ-519・HZ-522 の書き足しに書いた。

### HZ-583 別の患者の値・病名・処方が文書に入り、患者や他の医療機関に渡る

- 起こりうること：医師が、同じ読みの患者 P1 と P1' を続けて（または2つのタブで）開き、P1 の療養計画書・紹介状に P1' の予診の値・検査結果・病名・処方を差し込む。古い画面や細工した要求が P1' の値の ID を送る。差し込みを入れ替えた後に、前に入っていた P1' の値が新しい出所の付いた値として残る。下書きの読みと保存が重なり、外したはずの値を含む古い中身に新しい `revision` が付いて返って、見ていない中身を確定する、または古い中身へ黙って戻す（PR #1187 のレビューの必須）。
- 害：患者が別人の値に基づく計画を受け取る。紹介先の医師が別人の値・処方で診療する。P1' の情報が P1 や他の医療機関に漏れる。
- 対策（6節の冒頭・6.3〜6.5）：候補は要求の患者でなく**文書の行の患者**で引く。文書を指すすべての口が、開いている患者と受付を必ず受けて照らす。保存と確定の両方で、出所がその患者の値かをサーバーが照らし、違えば 409 で何も書かず、拒否の記録を残す。差し込みを入れる・外す・入れ替える欄には値を受けない（400 `value-with-source-change`）。下書きの中身と `revision` は、文書のロックの下で読み、いつも同じ保存のものを返す（7.1）。
- 確かめる予定：DOC-02（書く側。P1' の ID・別の医療機関の ID）・DOC-03（読む側）・DOC-08（入れ替えの後に前の値が残らない）・DOC-11（下書きの行を DB で直接 P1' の値に替えてから確定しても 409）・DOC-25（P1' の側が変わらない）・DOC-26（医療機関の分離）・DOC-29（操作の順番を入れ替える）・DOC-31（書き込みの口の患者・受付の照合）。画面は DOC-V2（候補に別の患者の値がなく、どれも選ばれていない）・DOC-V3（入れ替えの間に前の値が見えない）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Database `DOC26_HZ583_the_app_can_change_only_the_columns_of_the_design_table_and_every_other_column_is_refused`・`DOC02_R4_HZ584_the_database_refuses_a_field_copied_from_another_patients_version_and_a_half_reference`・`DOC02_HZ583_the_patient_of_a_draft_a_field_and_a_source_is_tied_to_the_document`・`DOC14_R1_the_database_refuses_to_change_or_finalize_a_discarded_draft_and_to_add_to_or_cancel_what_must_not_be`／Finalize `DOC14_R1_a_draft_discarded_by_another_physician_cannot_be_saved_copied_into_or_finalized_from_an_open_screen`・`DOC11_HZ583_a_draft_row_switched_in_the_database_to_another_patients_value_is_refused_at_the_finalization_and_recorded`／OrderIndependence `DOC29_HZ103_HZ583_HZ584_inserted_values_stay_with_their_patient_and_finalized_versions_never_change_in_any_order_without_printing_and_handover`／PatientMatch `DOC02_HZ583_a_source_of_another_patient_of_another_clinic_or_unknown_is_the_same_409_and_nothing_is_written`・`DOC02_HZ583_one_wrong_value_among_right_ones_or_one_wrong_half_of_a_blood_pressure_stops_the_whole_save`・`DOC03_HZ583_the_candidates_the_copy_sources_and_the_patients_list_have_nothing_of_the_other_patient`・`DOC03_HZ583_a_read_with_another_patient_or_encounter_is_a_409_at_every_read_and_a_denial_is_recorded`・`DOC03_every_read_without_the_patient_or_the_encounter_is_a_400_and_an_unknown_document_is_a_404`・`DOC31_HZ583_a_write_with_another_patient_or_another_encounter_is_a_409_changes_nothing_and_a_denial_is_recorded`・`DOC31_a_write_without_the_patient_or_the_encounter_or_with_an_unknown_item_is_a_400_and_changes_nothing`・`DOC31_HZ583_creating_a_document_checks_the_patient_against_the_encounter_of_the_path`／Source `DOC08_HZ587_when_a_source_is_removed_or_replaced_no_value_is_accepted_with_it_and_nothing_of_the_old_value_remains`／ReviewFix `DOC11_HZ103_a_draft_read_while_it_is_being_saved_returns_the_contents_and_the_revision_of_the_same_save`。
- 確かめている試験（印刷・交付。#550 の C）：PrintRoleAudit `DOC31_HZ583_a_print_or_a_handover_with_another_patient_or_another_encounter_is_a_409_writes_nothing_and_a_denial_is_recorded`・`DOC31_HZ583_a_version_of_another_document_of_the_same_patient_or_of_another_patient_is_not_printed_copied_or_handed_over`／PrintDatabase `DOC18_DOC19_HZ583_the_database_refuses_a_print_of_another_patient_or_version_and_a_half_kind_purpose_or_acknowledgement`・`DOC20_HZ592_the_database_refuses_a_handover_of_another_patient_or_version_or_by_an_unknown_method`／Case `DOC24_DOC25_CASE01_v2_the_second_plan_is_written_from_the_patients_own_records_finalized_printed_and_handed_over_and_the_other_patients_plan_never_mixes_in`（P1' の値と計画を送ると拒み、P1 の紙に P1' の値・目標が出ず、P1' の計画・印刷・交付の行が変わらない）。取り込みで印刷・交付の患者を P1' に、交付の受付を P1' の受付に替えた細工を拒むことは、PrintExport `DOC27_HZ308_K1_K3_K7_…`・OutputRule `DOC27_HZ308_each_tampering_…`（HZ-308）。
- まだ確かめていないこと：
  - 出所は別のスキーマにあるので、DB の外部キーでは守れない。アプリの照らし（保存・確定）と取り込みの確かめだけで守る。
  - 医師が、別の患者の値を文の欄や値の欄に手で書くことは止められない（手で入れたことが分かるだけ）。
- 確かめている試験（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：RecordPrint `DOC28_HZ583_a_version_of_another_record_an_unknown_version_and_a_draft_are_the_same_404`／RecordPrintRoleAudit `DOC31_HZ583_HZ001_a_print_with_another_patient_or_another_encounter_is_a_409_makes_no_print_and_a_denial_with_the_purpose_is_recorded`・`DOC31_HZ583_the_patient_is_checked_before_the_quotations`／RecordPrintNotice `DOC37_HZ001_the_notice_of_one_patient_never_lists_a_version_of_the_other_patient`（知らせに別の患者の版が出ない）／RecordPrintDatabase `DOC38_HZ583_the_database_refuses_a_print_of_another_patient_record_or_version_and_an_unknown_purpose`。あわせて RecordPrint `DOC28_the_purpose_and_the_shape_of_the_body_are_checked_first_and_leave_no_denial`／RecordPrintDatabase `DOC38_HZ528_the_database_refuses_a_link_row_of_another_patient_or_print_and_a_second_row_of_the_same_report`／RecordPrintExport `DOC38_HZ301_a_tampered_print_link_or_acknowledgement_is_refused_and_nothing_is_written`。
- 起こりうること・対策（訂正・取消の理由に、取り違えた相手の情報を書く。#550 の E1）：医師・管理栄養士が、記録の訂正の理由に「架空 花子さんの値だった」のように書き、別の患者の氏名・患者ID がこの患者の記録に残る（消せない）。訂正の理由の欄（診察の記録・追記・栄養指導の記録）の名前の行に「ほかの患者の氏名・患者IDは書かないでください」と出す。紙には理由を刷らない。確かめている試験：`web/e2e/record-version-print.e2e.ts`「DOC-V29…」。残る危険：書くことは止められない。
- 確かめている試験（記録の版の印刷の窓。#550 の E1）：`web/src/records/recordPrint.acceptance.test.tsx`「医師は、%sを刷れる。送り先はその記録のその版で…」・「409 record-context-mismatch…」（紙を出さず、送り直せない）。遅れて届いた応答は HZ-007、紙の照らしは HZ-006。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：候補はサーバーが返したこの患者の値だけで、どれも選ばない。差し込みは出所の ID だけを送り、値を送らない。確かめている試験：Write「DOC-V3・HZ-583・HZ-585 差し込む・入れ替える・外す」・「HZ-597・HZ-583 手で直す・手で入れる値と日付」の組、通し（文書）1本目（本物のサーバーで、同じ読みの別の患者の体重が出ない）。残る危険：手で打った値が別の患者のものかは分からない。

### HZ-584 前回の写しで、別の患者の目標・指導が入る。写した後に、写した元が取消されたことに気づかない

- 起こりうること：医師が、別の患者の療養計画書から目標・指導を写す。または、P1 の前回（D-112）の計画に誤って P1' の目標が書かれていて、今回の計画に写して確定・交付した後で、前回の計画の誤りに気づいて取消す。今回の計画には差し込みの印が出ない（HZ-140 の文書の版）。2つ前の計画の誤りが、1つ前を通って入ることもある。
- 害：別人の目標・行動・指導が、患者の有効な計画として残り、患者がそれに従う。
- 対策（5.3・5.7・6.4・6.7・6.8）：写せる元は、同じ患者の、取消していない療養計画書の今の版だけ。写した元の版を患者と組の外部キーで指し、別の患者の版からの写しを DB も拒む。写した元の訂正・取消を、確定の後もすべての読みで返し、写しが続いた先までたどる。医師が確かめた記録がなければ、確定・渡すための印刷・交付を 409 で止める。
- 確かめる予定：DOC-02（写した元を P1' の版にする行を DB が拒む）・DOC-09（写せる元と写す欄）・DOC-12（確定の前の確かめ）・DOC-16（確定の後の印、2つ前の計画）・DOC-18（印刷を止める）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Database `DOC02_R4_HZ584_the_database_refuses_a_field_copied_from_another_patients_version_and_a_half_reference`／Finalize `DOC12_HZ584_the_finalization_needs_exactly_the_notices_of_now_and_the_version_keeps_the_acknowledgement`・`DOC12_a_notice_that_appeared_after_the_screen_was_opened_is_not_passed_unseen`／OrderIndependence `DOC29_HZ103_HZ583_HZ584_inserted_values_stay_with_their_patient_and_finalized_versions_never_change_in_any_order_without_printing_and_handover`／PatientMatch `DOC03_HZ583_the_candidates_the_copy_sources_and_the_patients_list_have_nothing_of_the_other_patient`／SourceMark `DOC16_HZ584_a_change_of_the_plan_it_was_copied_from_is_told_also_through_one_plan_between_until_a_physician_acknowledges_it`・`DOC16_R3_the_older_version_of_the_same_document_is_not_counted_as_a_changed_copy_source`／Source `DOC09_HZ584_the_goal_the_focus_and_the_guidance_are_copied_with_where_they_came_from_and_nothing_else`・`DOC09_HZ584_another_patients_plan_an_old_version_and_a_cancelled_document_cannot_be_copied_from`。
- 確かめている試験（印刷・交付。#550 の C）：Print `DOC18_DOC19_HZ584_a_change_of_the_plan_copied_from_stops_the_print_until_a_physician_acknowledges_it_and_the_copy_shows_it`（写した元の取消・訂正の2通り。確かめるまで印刷・交付が止まり、写しの紙にはその欄の下に状態が出る）／Case `DOC24_DOC25_CASE01_v2_the_second_plan_is_written_from_the_patients_own_records_finalized_printed_and_handed_over_and_the_other_patients_plan_never_mixes_in`（別の患者の計画からの写しを拒み、写した後に書き直した欄も写した元をたどれる）。操作の順番を入れ替える PrintOrder の試験には、前回の写しを入れていない。
- まだ確かめていないこと：前回の計画の誤りに誰も気づいていなければ、写した後の印は出ない。写した中身がこの患者のものかは、医師が読んで確かめる（HZ-593）。
- 起こりうること・対策（管理者が様式の欄の名前・役割・選択肢の言葉を直す。#550 の E2c、PR #1420）：同じ符号のまま「食事の目標」が「運動の目標」になった様式に、前回の計画の食事の文が写り、違う意味の目標として確定・交付される。サーバーは、符号（`field_key`・`choice_key`）と種類に加えて、欄の名前・役割と、前回選んだ選択肢の言葉が今回の様式と同じときだけ写し、違えば写さずに `notCopied` で返す。医師の「前回の計画」では、その欄に写すチェックを出さず、前回の文の下に「写せません」と理由（変わった後の名前など）を出す。送った後にサーバーが写さなかった欄は、名前と理由を知らせる。確かめている試験：Issue550TemplateSettingsApiTests `DOC09_HZ584_a_field_whose_name_role_or_chosen_wording_was_changed_by_the_administrator_is_not_copied_and_is_told`（名前だけ・役割だけ・選んだ言葉だけを1つずつ）・`DOC09_a_new_template_version_with_the_same_names_roles_and_chosen_wording_still_takes_the_previous_plan`、`web/src/documents/documentsTemplateChanged.test.tsx`「HZ-584 様式の欄が直されて…」「HZ-584・HZ-110 選んだのに、サーバーが写さなかった欄を知らせる」の組、`web/e2e/document-settings.e2e.ts`「HZ-584・REQ-331・DOC-V22（1366×660）：…」（管理者が画面で直し、医師が画面で写す）。
- 残る危険：名前も役割も同じまま、欄の使い方だけを変えた場合は見分けられない（様式の中のほかの欄との関係、医療機関の中の取り決め）。取り込みの確かめ（`DocumentsPortability.cs`）は、この照らしを入れる前に写した行を拒まないように、符号と種類だけで照らす。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：写す元は、サーバーが返したこの患者の、取消していない療養計画書の今の版だけを出す。写した欄に、写した元の日付・版と、訂正・取消の印を出す。写した元が訂正・取消されていたら、確定の窓で1件ずつ確かめるまで［確定する］を押せない。窓を開いた後に取消されたときは、確定が 409 で断られ、窓を読み直した内容に替えて確かめ直させる。確かめている試験：Write「DOC-V4・HZ-593 前回の計画から写す」の組、Finalize「DOC-V7・HZ-586・HZ-593 知らせを1件ずつ確かめ、変わったら確かめ直す」の組、通し（文書）1本目（写した文と、同じ読みの別の患者の文が混ざらない）・2本目（窓を開いた後に写した元を取消すと、確かめ直すまで確定できない）。残る危険：取消した計画の文が別の患者のものだったかは、医師が読んで確かめる。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「HZ-584・HZ-588 DOC-V20（知らせの確かめだけ…）」の組（確定の後の知らせを1件ずつ確かめ、そろってから1回で記録する）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：CopyPaper `DOC19_HZ584_the_paper_of_the_version_read_shows_a_change_of_the_plan_copied_from_even_after_it_was_acknowledged`（写した元の訂正・取消の2通り。医師が確かめ終えた後も紙に出る）／Copy「DOC-V20（印の種類ごと…）」の「写した元の訂正」「写した元の取消」・「医師が確かめ終えた知らせも、写しの窓から消えず「確かめ済み」を添えて残る…」／CopyMarks「…窓を開いた後に、紙に出る印が変わった…」の組の「写した元の訂正」「写した元の取消」・「「※」が隣の欄へ移っただけの紙…」。

### HZ-585 医師が見ていない検査結果を患者に渡す

- 起こりうること：取り込んだばかりで、まだ医師が確認していない検査結果を、療養計画書・紹介状に差し込んで渡す。確認の後に検査会社の訂正が届いて未確認に戻った報告の値を差し込む。
- 害：危険な値を医師が見ないまま、患者や紹介先が先に受け取る。対応が遅れる。
- 対策（3.2・6.3〜6.5）：報告の確認の状態が「確認済み」のときだけ差し込める。候補には「未確認のため差し込めない」と出し、確認の画面への道を示す。保存と確定の両方で照らす（409 `lab-result-unreviewed`）。確認の単位は値でなく報告（検査結果への対応を閉じる条件と同じ）。
- 確かめる予定：DOC-05（未確認の値、未確認に戻った報告は差し込めない）・DOC-11（差し込んだ後に報告が未確認へ戻ると、確定が 409）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Finalize `DOC11_HZ585_when_another_item_of_the_report_is_corrected_the_finalization_waits_for_the_review_and_needs_no_new_insertion`／Source `DOC05_HZ585_a_lab_result_that_no_physician_has_reviewed_is_shown_as_unreviewed_and_cannot_be_inserted`。
- 対策（印刷・交付。#550 の C）：渡すときと写しを刷るときにも、差し込んだ値を**今の結び付けで**確認した医師がいることを確かめる（6.8 の表の7。結び付けを取り消して同じ患者へ結び付け直した後、確認の前は 409 `lab-result-unreviewed`）。渡すための印刷・送り直し・交付・写しのすべてに効く。
- 確かめている試験（印刷・交付。#550 の C）：RelinkedPrint `J1_J3_DOC18_DOC20_the_document_waits_for_a_physician_to_review_the_result_linked_again_and_that_physician_is_told_when_the_link_is_cancelled_again`・`J2_…`・`J4a_…`・`J4b_…`・`J4c_…`・`J5_…`・`J6_DOC19_HZ596_…`・`J7_DOC19_…`・`J8_with_two_reports_linked_again_reviewing_only_one_of_them_lets_nothing_through`／OutputRule `DOC18_HZ585_a_review_of_one_of_two_relinked_reports_is_not_enough_to_print_copy_or_hand_over`／PrintOrder `DOC29_K2_…`（操作の順番を入れ替えても、渡せた時点の条件が成り立つ）。
- まだ確かめていないこと：確定した後に、同じ報告の**別の**項目だけが訂正されて未確認に戻ったときは、印刷・交付を止めない（6.8。差し込んだ値は、医師が一度確かめた今の値のため）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：未確認の検査結果には［差し込む］を出さず、結果を開く道を出す。結び付け直した後に未確認へ戻った値があれば、窓を開く前に止める。確かめている試験：Write「未確認・単位違いの行は消さず、差し込めない理由を出す…」、Finalize「409 lab-result-unreviewed：…」・「DOC-V24・HZ-585 結び付け直した後の未確認は、窓を開く前に止める」、サーバー `DOC03_HZ585_an_inserted_lab_result_tells_the_physician_its_report_in_the_draft_and_the_version_and_a_preinterview_value_does_not`、通し（文書）1本目（未確認の HbA1c に［差し込む］がない）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：Copy「REQ-331 HZ-585 DOC-V24（写しの窓だけ）…」の組（送る前から押せず、どの値かと理由を出し、その値の報告を開く道を置く。窓を開いた後に未確認へ戻った 409 でも紙を出さない。確認した後に開き直せば刷れる）／CopyPaper `DOC19_a_version_with_an_unreviewed_result_still_returns_the_paper_while_the_copy_stays_stopped`（紙の中身は医師に見せるが、印刷の口は止まったまま）／CopyDialog「REQ-331 HZ-592 結果が分からない後に断られた…」の組の「結び付け直した結果が未確認（409 lab-result-unreviewed）」。

### HZ-586 文書の値を取り違える（別の項目の欄、血圧の上下、単位・桁）

- 起こりうること：身長の欄に体重、HbA1c の欄に血糖が入る。血圧の上と下が入れ替わる、別の日の上と下が組になる。単位の違う値がそのまま入る。`7.40` が `7.4` に変わる。
- 害：患者・紹介先の医師が、誤った値で状態や治療を判断する。
- 対策（5.2・5.4・6.1・6.4）：様式の欄が受ける項目（予診の項目、検査会社と項目の符号の組）と単位を決め、保存でサーバーが照らす。換算しない。血圧は1つの予診の版から上と下を組で入れる。値は出所の文字のまま写し、桁を変えない。
- 確かめる予定：DOC-06（血圧の組）・DOC-07（桁・単位・欄の項目、候補に出所の項目の名前が出る）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Database `DOC06_HZ586_the_database_refuses_half_of_a_blood_pressure`／PatientMatch `DOC02_HZ583_one_wrong_value_among_right_ones_or_one_wrong_half_of_a_blood_pressure_stops_the_whole_save`／Source `DOC06_HZ586_a_blood_pressure_is_the_upper_and_the_lower_of_one_measurement_and_never_half_or_reversed`・`DOC07_HZ586_the_values_are_inserted_with_the_digits_that_arrived_and_the_copy_keeps_where_they_came_from`・`DOC07_HZ586_a_value_of_another_item_another_laboratory_or_another_unit_is_a_400_and_nothing_is_written`・`DOC07_HZ586_when_the_administrator_mapped_the_wrong_item_the_physician_sees_the_name_and_code_of_the_source`／Template `DOC01_HZ586_a_template_that_would_take_a_wrong_item_or_unit_or_has_an_unknown_shape_is_a_400_and_nothing_is_written`。
- 起こりうること・対策（紙の行の割れ。#550 の C）：紙の行が数値の途中で割れ、次の行の頭だけが値に読める。目標の文「130/80 mmHg 未満」が「1」と「30/80 mmHg 未満」に、「7.0%」が「7.」と「0%」に分かれる。院外の人は元の画面で確かめられない（PR #1226 の臨床安全 M1）。数字・小数点・`/` などのまとまりを、頭の `<` などと後ろの単位ごと次の行へ送り、途中で割らない（`documents.md` 20.11）。
- 確かめている試験（紙の行の割れ。#550 の C）：PaperUnit `DOC18_HZ586_HZ598_an_amount_or_a_target_is_never_split_between_two_rows_of_the_paper`（文の欄と処方の一覧。前の文を1字ずつ34字まで延ばし、行をつながずに見る。全角・範囲・検査の単位を含む）・`DOC18_HZ586_a_number_longer_than_a_row_fills_the_rows_and_a_long_unit_gives_way_before_the_number`。
- 起こりうること・対策（測定の一覧。#550 の C）：紹介状の測定の一覧に、血圧の上だけを差し込む、別の日の上と下を並べる。一覧でも、候補・保存・DB・取り込みのすべてで、1つの予診の版の上と下の組だけを受け、紙に「血圧 138/82 mmHg（…測定）」と1行で刷る（6.3・6.4・6.8）。
- 確かめている試験（#550 の C）：NoticeAndCandidate `DOC06_K5_HZ586_blood_pressure_in_the_list_of_measurements_is_offered_inserted_and_printed_only_as_a_pair`・`DOC06_K5_an_unchanged_pair_can_be_saved_again_and_the_correction_keeps_it`／PrintDatabase `DOC06_K5_HZ586_the_database_takes_a_pair_in_the_list_of_measurements_only_with_two_different_ids_and_two_values`／PrintExport `DOC27_K5_HZ586_a_pair_and_an_old_row_with_only_the_upper_pressure_are_imported_and_a_wrong_pair_is_refused`。
- まだ確かめていないこと：
  - **残る危険**：様式を作る管理者が欄の対応を誤ると（LDL の欄に HDL の符号）、単位が同じなので止まらない。候補に出所の項目の名前を出し、医師が見て気づくことに頼る（6.3）。
  - 手で入れる値の打ち間違いは、文字の形（数字・小数点・先頭の `<` `>`）だけを見て、値の良し悪しは見ない（6.4 の5）。
  - 1行（全角34字）より長い数値は、紙で割れる。決まった語にない単位（`documents.md` 20.11）は、数値と別の行に離れうる（数値は割れない）。
  - #550 の C より前に、測定の一覧へ上だけ・下だけを差し込んだ行は、そのまま残る（紙には項目の名前つきの1行で出る。11節の X3）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：候補に項目の名前・符号・検査会社・単位・日付を出し、入れ替える前に今の値を出す。確かめている試験：Write「DOC-V2・REQ-331-3・HZ-586 差し込む値の候補」の組、Finalize「DOC-V7・HZ-586・HZ-593 知らせを1件ずつ確かめ、変わったら確かめ直す」の組、`web/src/documents/documentsCarryOver.acceptance.test.tsx`「HZ-586・HZ-588 持ち越し5・11…」の11（候補の見出しの単位を、紙と同じ「mmHg」で書く。#550 の E2b）。
- 起こりうること・対策（文書の設定の画面（#550 の E2c。略号 Templates・Handover は `web/src/documents/documentSettings<略号>.acceptance.test.tsx`、Screen は `documentSettingsScreen.test.tsx`、通しは `web/e2e/document-settings.e2e.ts`）。`documents.md` 20.12・29節の6・7）：(1) 1つの欄に別々の検査会社の項目が2つあり、符号も名前も同じで、管理者がどちらの会社のものかを読み違えて外す・残す。(2) 既にある欄を［直す］と、今の対応が見えないまま選び直し、前の項目が隠れて残る。(3) 別の管理者が先に検査の対応を直したのに、見ないまま前の対応で上書きする。対策：表でも窓でも、項目を1つ1行で名前・〔符号〕・検査会社の組で書く。窓では選んだ項目をいつも一覧にし、1つずつ外す。先に変えられていたら、今の項目と前の項目を欄の名前と同じ行に並べ、そこへ面を送る。今の版を読めないうちは保存させない。
- 確かめている試験（同）：(1) Screen「HZ-586：別々の検査会社の項目が2つある欄で…」の3件・通し1・2本目（同じ名前・同じ符号の2社）。(2) Templates「DOC-V22・HZ-586：検査の欄は、どの検査会社のどの項目かを欄の名前と並べる」の組、Screen「会社を選び替えても…」。(3) Templates「別の管理者が先に版を足した…」「409 の後、今の版を読めない…」、Screen「別の管理者が検査の項目を直した後の 409…」、通し2本目。
- まだ確かめていないこと（同）：管理者が、名前の違う項目を同じ単位の欄に選ぶこと、違いの表示を読まずに上書きすることは止まらない（上の残る危険。窓と表に、見比べるよう書く）。

### HZ-587 手で直した値を、出所の値として読む

- 起こりうること：医師が差し込んだ値を手で直す。後で別の医師や本人が、予診・検査会社が報告した値として読む。
- 害：元の記録と違う値が、確かめられた値として判断の根拠になる。
- 対策（5.4・6.4・6.8）：差し込みの写しと欄の値を別々に持ち、「差し込みのまま・手で直した・手で入れた」は比べて決める（印だけを付け替えられない）。手で直した値には、医師に出所の値と日付を並べて返す。紙に出所の日付を付けない（HZ-597）。
- 確かめる予定：DOC-08（直す・戻す・外す・入れ替える）・DOC-18（紙の日付）。画面は DOC-V3（手で直した値のある欄を入れ替える）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Finalize `DOC11_HZ587_a_value_corrected_by_hand_is_stopped_in_the_same_way_when_its_source_changes`／Source `DOC08_HZ587_a_value_corrected_by_hand_is_told_apart_from_its_source_and_does_not_take_the_date_of_the_source`・`DOC08_HZ587_when_a_source_is_removed_or_replaced_no_value_is_accepted_with_it_and_nothing_of_the_old_value_remains`。
- 確かめている試験（印刷。#550 の C）：Print `DOC18_HZ597_HZ587_the_value_is_printed_with_its_own_date_and_a_value_changed_by_hand_never_with_the_date_of_the_source`。
- まだ確かめていないこと：手で直した・手で入れたという印は、紙には出さない（6.8 の【推測】）。紙だけを読む患者・紹介先には、手で直した値だと分からない。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：差し込んだ値と欄の値を比べて、「差し込み：…」「手で直した　直す前の値：…」「手で入れた」を文字で分け、手で直した値には直す前の値と出所の日付を並べる。確かめている試験：Write「HZ-597・HZ-583 手で直す・手で入れる値と日付」の組、Finalize「保存してから下書きを読み直し、その1つの応答から窓を作る…」。
- 起こりうること・対策（直した値と「差し込み済み」。PR #1318 の画面 U5・動作確認 R2）：差し込んだ値を手で直した後も、候補に「差し込み済み」と出て、欄の値が出所の値のままだと読む。元の値へ戻す道もない。対策：「差し込み済み」は差し込んだ値のままのときだけにし、直した後は「（手で直した）」と［差し込む］を出す。確かめている試験：`web/src/documents/documentsScreenFix.test.tsx`「HZ-587 U5…」の組、通し（文書）1本目（本物のサーバーで、差し込み直すと元の値に戻る）。
- 起こりうること・対策（全角で届いた検査値。PR #1318 のコード M2・臨床安全 S2）：検査会社から全角で届いた文字の値（「＜０．５」「（－）」）を差し込むと、医師が触っていないのに、画面が半角に直して送る。値が「手で直した・日付なし」に変わって、検査会社の値だと分からなくなるか、下書き全体の保存が断られる（HZ-110）。対策：差し込んだ値と文字のまま同じなら、届いた文字のまま比べて送る。半角に直すのは、手で打った値だけにする。確かめている試験：サーバー `Issue550WriteScreenFixTests` の `DOC08_HZ587_a_lab_value_that_arrived_in_full_width_stays_inserted_with_its_date_while_other_fields_are_saved_and_finalized`、`web/src/documents/documentsReviewFix.test.tsx`「HZ-587・HZ-597・HZ-110 検査会社から届いた文字のままの値…」の組（別の欄を保存して確定するまで、値・日付・差し込みの印が変わらない。手で打った全角は直して「手で直した」と出す）。

### HZ-588 訂正・取消された値のまま文書を確定する。確定の後に変わったことに気づかない

- 起こりうること：差し込んだ後に、予診が訂正・取消される、検査会社の訂正が入る、結び付けが取り消される、病名・処方が訂正・取消される。確定した文書は書き換えないので、古い値・別の患者の値のまま残る（HZ-133・HZ-139・HZ-182 の文書の版）。
- 害：誤りと分かっている値を患者・紹介先に渡し、後の診療でも根拠にする。
- 対策（3.1・6.3・6.5・6.7・6.8）：候補は今の版だけ。確定で、外していないすべての差し込みを照らし直し、変わっていれば、差し込み直すか外すまで 409 で止める（確かめの印では通さない）。確定の後は、下書き・今の版・古い版・一覧のすべての読みで、訂正・取消・結び付けの取消を分けて返す。読めないときは「確かめられない」とし、今の値と読ませない。医師には、対応が要る文書の件数を出す（6.10・20.6）。渡した紙の病名が誤りだった（訂正の版ができた）ときも数え、出所を読めないときは0件にせず「確かめられません」と出す。
- 確かめる予定：DOC-04（候補に古い版・取消が出ない、送っても拒む）・DOC-11（確定の照らし直し）・DOC-16（確定の後の印）・DOC-17（結び付けの取消の知らせ）・DOC-18（渡す直前）・DOC-36（件数に入るもの・入らないもの、読めないとき）。画面は DOC-V8。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Finalize `DOC11_HZ588_a_source_changed_after_it_was_inserted_stops_the_finalization_until_it_is_inserted_again_or_removed`・`DOC11_HZ587_a_value_corrected_by_hand_is_stopped_in_the_same_way_when_its_source_changes`・`DOC11_when_the_lab_results_cannot_be_read_an_insertion_and_a_finalization_are_a_503_but_a_text_only_save_passes`・`DOC12_HZ584_the_finalization_needs_exactly_the_notices_of_now_and_the_version_keeps_the_acknowledgement`／SourceMark `DOC16_HZ588_HZ589_a_source_changed_after_the_finalization_is_marked_at_every_read_and_the_version_itself_does_not_change`・`DOC16_R2_HZ540_a_refused_correction_is_told_while_the_value_stays_current_and_the_same_contents_again_do_not_bring_the_notice_back`／Source `DOC04_the_candidates_are_the_current_versions_only_and_older_or_cancelled_or_unfinished_ones_cannot_be_saved`。
- 確かめている試験（印刷・件数。#550 の C）：CountsAndReview `DOC36_HZ589_which_changes_need_attention_before_and_after_the_handover`／CopyPrint `DOC19_HZ588_an_updated_outcome_of_a_disease_is_shown_as_a_newer_version_and_not_as_a_correction`／Print `DOC18_DOC19_DOC20_HZ589_when_a_source_changes_after_the_print_…`（予診・検査結果・病名・処方の変化の後に、印刷・送り直し・交付が止まる）／RelinkedPrint `J4c_a_correction_of_the_inserted_item_stops_it_as_a_changed_source_and_the_review_does_not_let_it_through`。
- まだ確かめていないこと：
  - **残る危険**：文書を確定した医師に、直接は知らせない（14節の4）。結び付けの取消の知らせは、検査結果を確認した医師・対応を指示した医師に出る。予診・病名・処方の訂正・取消は、その患者を開いて「対応が要る」の件数を見るまで気づけない。
  - **残る危険**：渡し終えた文書の病名の、転帰・疑い・主病の**更新**は、件数に入れない（過去の紹介状がまとめて「対応が要る」になり、別の患者の値だった文書が埋もれるため。6.10）。一覧の行の印だけなので、開かなければ、紹介先に渡した病名の疑いが後で確定したことなどに気づけない。医師が誤りの直しを「訂正」でなく疑い・主病の更新や転帰として記録したときも、同じく件数に出ない。
  - 確定の照らしとコミットの間に出所が変わる隙間が残る（6.5。ロックを取らない）。読むときの印と、渡す直前の確かめで受ける。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：確定の直前にサーバーが照らし直し、差し込んだ値の出所が変わっていれば 409 `document-source-changed` で断る。画面は窓の中で、確定していないことと変わった値を出し、［閉じて直す］だけを置く（確かめの印では通さない）。書いている欄にも、出所の訂正・取消の印を出す。確かめている試験：Finalize「409 document-source-changed：窓では通せない…」、Write「DOC-V24・HZ-589 出所の印を、書いている欄に出す」の組。
  - **残る危険**：予診を訂正・取消した画面の知らせは、その値を引用した記録だけを挙げ、差し込んだ文書には触れない（PR #1259 の臨床安全 R3。`documents.md` 27節の末尾）。確定した文書の値が古くなったことは、文書の一覧の「対応が要る」と件数（E2b。医師だけ）に出るので、患者を開かなければ気づけない。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「HZ-584・HZ-588 DOC-V20…」の組／CarryOver「HZ-586・HZ-588 持ち越し5・11…」の5（元が変わって断られた後に、候補を読み直す）／List「HZ-589・HZ-591・HZ-600 DOC-V9…」の組。写しの窓の印（DOC-V20 の残り）は、下の「写しの窓」の行。
- 起こりうること・対策（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き）。`documents.md` 20.10、`ui-guidelines.md` の UI-5-12）：医師が写しの窓を開いた後、刷るまでの間に、出所の訂正・取消や登録の変化が入る。サーバーは、窓で何を見せたかを受け取らないので止めず、医師が見ていない「※」の載った紙が院外に出る。対策：窓に、欄ごとの印と、サーバーが写しの印刷と同じ関数で組み立てた紙の全体（`copyPaper`）を出す。届いた紙を、印刷の画面に渡す前に窓の紙と全ページ照らし、版の状態のほかに1つでも違えば刷らない。変わった印を名指して知らせ、読み直した中身で確かめ直させる（目的は残し、チェックは外す）。
- 起こりうること・対策（同。写した元のさらに元の変化。PR #1488 のコード M1・動作確認 Q1）：A から B、B から C へ写した計画で、B が訂正され A が取消されたとき、C の写しの窓の「確定の後に変わったこと」に B の訂正だけが出て、A の取消と「別の患者の内容が含まれていないか、写した文を読み直してください。」が出ない。医師が、別の患者の内容かもしれない文を読み直さずに院外へ出す（HZ-589）。対策：直接の写し元の印と、種類も相手の文書も同じ知らせだけを重ねて出さず、ほかは全部出す。確かめている試験：CopyDialog「HZ-588 DOC-V20 写した元（2026/08/27）と、そのさらに元（2026/06/04）の両方が変わった…」の組（訂正・取消の4通り）／通し（写し）4本目（本物のサーバーで、B の訂正と A の取消）。
- 起こりうること・対策（同。今の版の知らせが画面の外へ下がる。PR #1488 の画面 U1）：右の面の「前の版」を中身より上に置くと、版が増えるほど今の版の「出所が訂正された」と中身が下がり、1366×660 では見えないまま、医師が下の帯の操作へ進める。対策：「前の版」を右の面の一番下に置く。確かめている試験：CopyDialog「今の版の、変わったことの知らせ・確かめの欄・紙の中身より後ろに置く…」／通し（写し）2本目（前の版が3つの文書で、知らせと中身の1行目が 1366×768 と 1366×660 で送らずに見える）。
- 確かめている試験（同）：CopyMarks「REQ-331 HZ-588 窓を開いた後に、紙に出る印が変わった…」の組（予診・病名・写した元・取り込めていない訂正・氏名・生年月日の変化、印が消えたとき、結果が分からない後の送り直しの 200、2枚に増えたとき、版の状態と重なったとき、3件以上）・「HZ-588 UI-6-11 印が変わった後の読み直しに失敗した」／Copy「REQ-331 HZ-588・HZ-596 写しの窓：…」の組（刷る内容の全体、印の種類ごと、元を読めないとき）／`copyPaper.test.ts`「REQ-331 HZ-588 comparePaper…」・「REQ-331 markChanges…」の組／CopyPaper `DOC19_the_paper_of_the_version_read_is_the_paper_of_a_copy_before_and_after_a_source_changes`（予診・病名・処方の訂正と取消、検査結果の訂正、結び付けの取消の8通り）・`DOC19_HZ588_the_paper_of_the_version_read_says_that_a_disease_was_updated_and_not_corrected`・`DOC19_HZ588_HZ590_a_paper_read_before_a_change_differs_from_the_copy_printed_after_it_even_when_the_same_request_is_sent_again`／通し（写し）1本目「HZ-588・DOC-V20・V15…」（本物のサーバーで、窓を開いた後に予診の体重を訂正すると、「※」の付いた紙を刷らずに知らせ、確かめ直すと1回だけ出る）。
- まだ確かめていないこと（同）：本物のサーバーと画面をつないで見たのは、予診の体重の訂正と、写した元の訂正と取消が重なった組だけ（後の方は、窓を開く前に変わった場合）。ほかの種類の変化は、画面（偽のサーバー）とサーバーを別々に確かめた。紙が出た後の変化は、紙に出ない（HZ-596）。

### HZ-589 別の患者の値だった文書を、分かった後に刷って渡す。交付済みのまま気づかれない

- 起こりうること：10:20 に医師が、HbA1c を差し込んだ P1 の療養計画書を確定する。10:40 に医事職員が、その検査結果は P1' のものと気づいて結び付けを取り消す。11:21 に別の医事職員が、知らずに印刷して渡す。または、渡した第1版に P1' の値が入っていて、第2版でその差し込みを外した後や文書を取消した後に結び付けが取り消され、紙が患者の手元にあることがどこにも出ない（PR #1151 の臨床安全レビューの必須 S1・S2）。または、結び付けを取り消した後に、同じ報告を同じ P1 に結び付け直し（文書は「今の値」に戻り、渡せる）、後で本当に P1' の結果だったと分かってもう一度取り消したのに、2回目の取消の知らせに文書が出ず、医師が「この値を載せた文書はない」と読む（PR #1187 のレビューの必須）。または、1回目の取消の知らせを医師が既読にした後に、同じ P1 に結び付け直し、誰も確認しないうちにもう一度取り消したとき、2回目の取消の知らせがどの医師にも出ず、P1' の値が載った紙が院外にあることに誰も気づかない（#1199 で直した）。
- 害：P1 が別人の値の計画を受け取り、P1' の検査値が P1 や紹介先に漏れる。回収・説明がされない。
- 対策（3.5・5.7・6.7〜6.9）：渡すための印刷・その送り直し・交付が同じ1つの確かめを通り、出所が訂正・取消・結び付けの取消なら 409、読めなければ 503 で止め、医師の訂正か取消に回す。写した元の変化と、取り込めていない検査会社の訂正は、医師の確かめの記録がなければ止める。一覧と結び付けの取消の知らせは版の単位で数え、渡した版・渡すために刷った版は、古い版・取消した文書でも出す。取消の知らせの文書は、報告と患者の組で、その取消より前に差し込んだものを探す（6.7）。渡した今の版は、病名の更新や生年月日の変化と重なっても「対応が要る」に数え、検査結果を読めない間は「確かめられません」と出す（6.10）。
- 対策（誰も確認しないうちの2回目の取消。#1199。`documents.md` 14節の4、`lab-results-import.md` 6.4.1）：取消の知らせを、取り消した結び付けか、**同じ報告の、同じ患者への、それより前の結び付け**で確認・指示した医師に出す。差し込みには確認が要るので、値を載せた文書があれば、相手の医師が必ず1人はいる。取消1つに知らせは1つで、1回目の既読で2回目は消えない。前の結び付けだけに関わった医師には、そのことを画面の文で書く。相手の決め方の詳しい対策と、ほかの試験は HZ-528。
- 確かめる予定：DOC-16（渡した古い版の印）・DOC-17（知らせに渡した版が出る）・DOC-18（確定 → 結び付けの取消 → 印刷、送り直し）・DOC-20（印刷 → 結び付けの取消 → 交付）・DOC-36（重なったとき・読めないときの件数）。画面は DOC-V11（止まったときに「渡さないでください」が出る）・DOC-V9（窓口に欄の名前や別の患者のことが出ない）・DOC-V8（「確かめられません」）。
- 画面の設計で足した対策（20節）：渡した版を訂正するとき、確定の窓に「第1版は渡している。渡した紙は戻らない」と訂正の理由を出す（20.7）。写しの窓と写しの紙に、欄ごとの状態を出し、別の患者の値が載る版は、見た行を確かめないと刷れない（6.8・20.10。DOC-19）。交付の送り直しが「記録済み」と答えた後は、文書を読み直して、渡せるときだけ「渡してください」と出す（20.9。DOC-V12）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：SourceMark `DOC16_HZ588_HZ589_a_source_changed_after_the_finalization_is_marked_at_every_read_and_the_version_itself_does_not_change`・`DOC16_HZ589_the_physician_is_told_that_the_link_was_cancelled_but_not_whose_result_it_was`・`DOC16_DOC36_when_the_lab_results_cannot_be_read_the_state_is_unknown_and_the_row_stays_in_the_list`・`DOC17_HZ589_the_notice_of_a_cancelled_link_names_the_documents_that_still_carry_the_value_and_only_those`・`DOC36_HZ590_the_reason_code_is_the_first_of_the_design_table_when_several_apply`／RoleAudit `DOC32_HZ600_HZ589_the_raw_answers_to_the_clerk_and_the_nurse_have_no_draft_old_version_cancelled_content_reason_or_source_state`／ReviewFix `DOC17_HZ589_cancelling_the_link_made_again_to_the_same_patient_also_names_the_documents_filled_under_the_first_link`・`DOC17_HZ589_a_report_moved_between_patients_names_only_the_documents_of_the_patient_whose_link_was_cancelled`。
- 起こりうること（結び付け直しと写し。#550 の C）：結び付けを取り消した後に、同じ患者へ結び付け直すと、医師が確認する前でも文書が渡せる状態に戻る。窓口が紙を渡した後に（または、医師が写しを紹介先・開示先に出した後に）、やはり別の患者の結果だったと分かって、もう一度取り消す。結び付け直した後の値を確かめた医師が1人もいないまま、紙が外に出ている（PR #1187 の臨床安全 R4、PR #1198 の臨床安全 S1。知らせは、#1199 の後は、前の結び付けで確認・指示した医師に出る）。または、写しだけを院外に出した文書が、取消の知らせに「渡していない」とだけ出て、医師が、紙は外に出ていないと読む（同 S2）。
- 対策（同）：差し込んだ検査結果の値を、今の結び付けで確認した医師がいなければ、渡すための印刷・写しの印刷・それぞれの送り直し・交付を 409 で止める（6.8 の表の7）。結び付け直した後に刷った・渡した紙には、写しも含めて、その結び付けを確認した医師が必ずいるので、次の取消の知らせが届く。確認を待っている文書は「対応が要る」に数える（6.10）。取消の知らせは、渡すために刷ったか、渡したか（最後の日）、写しを刷った目的と日を、別の項目で返す（6.7）。
- 確かめている試験（印刷・交付・知らせ。#550 の C）：Print `DOC18_DOC19_DOC20_HZ589_when_a_source_changes_after_the_print_the_new_print_the_same_print_again_and_the_handover_stop_and_the_copy_shows_the_state`／RelinkedPrint `J1_J3_…`・`J2_…`・`J4a_…`・`J4b_…`・`J4c_…`・`J5_…`・`J6_…`・`J7_…`・`J8_…`（2回目の取消の知らせの2本は下）／CopyPrint `DOC19_HZ589_a_copy_with_values_of_another_patient_needs_exactly_the_rows_that_are_of_another_patient_now`・`DOC19_HZ589_a_copy_is_stopped_while_the_sources_cannot_be_read_and_a_version_without_lab_results_is_not`／NoticeAndCandidate `DOC17_K8_HZ589_the_notice_says_for_each_version_whether_it_was_printed_to_hand_out_handed_over_or_went_out_as_a_copy`・`DOC16_DOC17_HZ589_the_version_that_was_handed_over_is_still_named_after_the_value_was_removed_or_the_document_cancelled`／Handover `DOC20_DOC23_the_same_handover_sent_again_answers_that_it_was_recorded_even_if_the_document_must_not_be_handed_over_now`／CountsAndReview `DOC36_HZ589_which_changes_need_attention_before_and_after_the_handover`・`DOC36_HZ589_while_the_lab_results_cannot_be_read_needs_attention_is_unknown_and_never_zero`／PrintOrder `DOC29_K2_…`／OutputRule `DOC18_HZ585_…`。画面の文は `documents.md` 20.10（取消の知らせは #550 の E1、文書の画面は E2b で作った）。
- 確かめている試験（誰も確認しないうちの2回目の取消。#1199。略号は HZ-520 の前の説明）：
  - 文書の名前が載る：再取消文書 `HZ589_the_second_undo_before_anyone_reviews_names_the_finalized_and_the_cancelled_document_to_the_doctor_who_reviewed_under_the_first_link`（確定した文書と取り消した文書の版・確定した医師が、前の結び付けで確認した医師の2回目の知らせに出る。確定しただけの医師には知らせが出ない）。
  - 外に出た紙が分かる（#550 の C）：RelinkedPrint `DOC17_HZ589_the_second_cancellation_before_anyone_reviews_tells_the_physician_of_the_first_link_what_was_handed_over_and_what_went_out_as_a_copy`（結び付け直す前に渡した版が「渡した」印と渡した日つきで、写しだけを刷った版が目的（紹介先）と刷った日つきで、紙が外に出ていない版が印なしで、前の結び付けで確認した医師の2回目の知らせに出る。1回目の知らせを結び付け直しの前に読む・後に読む、の2通り。写しを刷っただけの医師には出ない）・`J3_DOC17_HZ589_the_version_handed_over_after_the_second_review_is_named_the_same_to_the_physician_of_the_first_link_and_of_the_second`（結び付け直した後に別の医師が確認し、渡してから取り消すと、その医師と前の結び付けで確認した医師の両方に、同じ版・渡した印・日で出る）。
  - 知らせが届く：再取消 `The_second_undo_before_anyone_reviews_reaches_the_doctor_who_reviewed_or_instructed_under_the_first_link`（確認した・指示しただけ × 1回目を結び付け直しの前に読む・後に読む、の4通り。どの結び付けにも関わらない医師には出ない）・`Two_unread_undos_of_the_same_report_are_told_separately_and_reading_one_leaves_the_other`・`The_third_undo_reaches_the_reviewers_of_every_earlier_link_to_the_same_patient`、順番を入れ替えた確かめは残送順番 `LR33_in_any_order_the_lists_the_marks_and_the_notices_agree_on_the_same_pairs`（種 1145・11451・114511）。
  - 広げない相手：再取消 `With_a_link_to_another_patient_between_each_undo_reaches_only_the_doctors_of_that_patients_links`・`The_second_undo_in_one_clinic_is_told_only_to_the_doctor_of_that_clinic`。
  - 既読：再取消 `The_doctor_of_the_first_link_can_ack_the_second_undo_once_and_no_one_else_and_no_other_patient_can`・`Linking_the_report_again_before_the_ack_neither_removes_the_second_notice_nor_refuses_the_ack`（同じ患者・別の患者に結び付け直した2通り）。
  - 画面（偽のサーバー）：残送結果画面「HZ-528・HZ-589：なぜ自分に出ているかの分け（知らせの一覧と窓）：…」の4件。通し（残送。本物のサーバー、1366×768）「HZ-589・HZ-528（#1199）：…」（知らせが出て、前の結び付けのことだと書き、記録すると消える。文書は使っていない）。
- まだ確かめていないこと：
  - 結び付け直す**前に**渡していた紙・刷っていた写しは、上の対策（6.8 の表の7）では止まらない。2回目の取消の知らせで気づくことに頼る。患者を開けば「対応が要る」に出るが、開かなければ気づかない。
  - 渡した紙の回収・患者と紹介先への連絡は、ソフトの外の作業で、済んだかを記録する場所がない。知らせの相手は医師で、紙を渡した職員には届かない（6.7）。文書を確定した医師にも、その報告の、その患者への結び付けで確認も指示もしていなければ、直接は届かない（知らせに確定した医師の氏名は出る。14節の4）。
  - 知らせの相手の医師が休み・退職なら、2回目の取消の知らせも読まれない（#1199）。文書は「対応が要る」に数えるが、患者を開かないと見えない。
  - 1回目の知らせを結び付け直しの後に読むと、「今は同じ患者に結び付け直されている」の印が付いているので、解決したと読んで、紙を回収せずに既読にすることがある。2回目の取消があれば知らせはまた届くが、なければ何も出ない。
  - 2回目の取消の知らせに、渡した印・写しの目的が付くことを確かめたのは、訂正も取消もしていない文書の今の版と、前の結び付けで結果を確認した医師まで。渡した後に訂正した古い版・取り消した文書が渡した印つきで出ることは、1回目の取消（NoticeAndCandidate の `DOC16_DOC17_HZ589_…`）でだけ確かめた。確認せずに対応を指示しただけの医師への2回目の知らせは、文書のない場面（再取消）でだけ確かめた。
  - 照らしとコミットの間、刷ってから渡すまでの間に変わる隙間が残る（刷った後の変化は交付の確かめで受ける。交付を記録せずに渡すと止まらない）。
  - 代償：病名の転帰・主病の更新のような、誤りでない変化でも止まる。訂正の版を作らないと渡せない（3.5 の【推測】）。
- 対策（残っている送り直しを差し込んだ文書。#550 の D）：文書に差し込んだ結果と同じ検体かもしれない別の報告が取り消されたとき、確認した医師への知らせの、残っている報告の行に、その文書を渡したか・写しを刷ったかを出す（`documents.md` 7.4.4）。書きかけの文書も出す（同 24節の4）。確かめている試験：RecordPrintNotice `R20_HZ589_a_document_with_the_resend_that_was_handed_over_is_shown_at_the_side_of_the_resend`／RecordPrintRule `HZ589_a_draft_document_with_the_resend_is_listed_at_the_side_of_the_resend`。残る危険：その文書を渡すこと・写しを刷ることは止めない。
- 対策（記録の版の紙。#550 の D）：別の患者の値だった検査結果の引用がある版は、医師が当たる引用をちょうど全部確かめないと刷れず、出所を読めなければ止める（同 7.4.1・7.4.2）。確かめている試験：RecordPrint `DOC28_HZ589_values_that_belong_to_another_patient_are_printed_only_with_exactly_those_quotations_acknowledged`・`DOC28_HZ589_a_voided_preinterview_needs_no_acknowledgement_and_naming_it_is_refused`・`DOC28_HZ589_while_the_lab_results_cannot_be_read_only_a_version_that_quotes_one_is_stopped_and_it_can_still_be_read`／RecordPrintNotice `R8_a_print_made_with_the_acknowledgement_while_the_link_was_removed_raises_no_notice_and_is_not_counted_as_a_copy`／RecordPrintSuspicion `R16_HZ528_when_both_are_quoted_the_resend_needs_a_review_first_and_then_the_unlinked_value_needs_the_acknowledgement`。
- 対策（取消の知らせの画面。#550 の E1。`documents.md` 20.10）：その値を載せた文書・記録の版を、患者に渡した → 写しを刷った → 渡すために刷った の順に出し、どちらの記録もない版は畳む。写しだけの版には「患者に渡した記録はありません」と並べて、外に出たことが分かるようにする。取り消した版は、取消の札を先に出し、「取消の前に刷った紙には、「取消」と出ていません。」と書く。確かめている試験：`web/src/labResults/unlinkNoticeVersions.acceptance.test.tsx`「取り消した報告の版：「誰がいつ取り消したか」の次に…」・「項目がない（%s）：…」／`web/src/labResults/citedVersions.test.tsx`「#550 E1 documents.md 23節：取り消した版を「最新」と出さない」（文書・記録 × 取り消した報告・残っている報告の4か所）・「…取消の前に刷った紙の注意」・「#550 E1 documents.md 20.10：紙が外に出た事実だけを太字にする」。残る危険：(1) 紙に渡した記録が残っていないだけの版（交付を記録せずに渡した）は、「渡した記録はありません」と出る。(2) 取り消した**後**に、別の患者の値と確かめて刷った記録の版（紹介用など）と、結び付け直した後に刷った版は、1つ前の取消の知らせの写しに数えない。どちらも、ほかに刷った記録がなければ「印刷の記録がない版 1件」に畳まれるので、知らせを読む医師が「この版の紙は外に出ていない」と読み、訂正の連絡は要らないと判断しうる（PR #1282 の臨床安全 R1・動作確認 R1。前者は本物のサーバーで再現した）。前者の紙には「※別の患者の値だった」と出る。後者は、もう一度取り消されれば、その印刷つきで知らせが出る。畳む行の名前は、E2a で、数えた範囲だけを言う文に直した（次の行）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：書いている欄に、出所の印（訂正・取消・別の患者の値だった・結び付け直した後、未確認）を出す。取消の知らせの畳む行は、取り消した報告の版では「取り消した結び付けでの印刷の記録がない版 N件（取り消した後の印刷は数えていません）」と書く（PR #1282 の臨床安全 R1）。確かめている試験：Write「DOC-V24・HZ-589 出所の印を、書いている欄に出す」の組、`web/src/labResults/unlinkNoticeVersions.acceptance.test.tsx`「#550 E2a HZ-589 畳む行の名前…」。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「HZ-589・HZ-104 DOC-V5…」「REQ-333・HZ-589 文書の取消…」の各組（渡した日と、渡した紙が戻らないことを書く）／Handout「HZ-589・HZ-591・HZ-592 DOC-V11 交付が断られた…」「HZ-589・HZ-592 DOC-V12…」の各組／List「HZ-589・HZ-591・HZ-600 DOC-V9…」の組／VerifyFix「HZ-589・HZ-590・HZ-592 交付の確かめ直しが 200 でも、手元の紙と違う版なら…」「HZ-589 取消の窓：前の版を渡したかを読めない」の各組（一覧を読めないことを「渡していない」と読ませない）／通し `web/e2e/documents-counter.e2e.ts`「DOC-V6・V-47（HZ-589 のうち、この窓だけ）…」（渡した日と別の患者の値の知らせが、取消の窓で送らずに見える。別の患者の値は応答の状態を差し替えて作る）。**残る危険**：(1) 訂正の確定の窓が「渡している」と書くのは、直す前の1つの版だけ。第1版を渡し、渡していない第2版を訂正して第3版を確定するときは、第1版の紙が患者の手元にあることが窓に出ない（一覧の第1版の行には「交付後に訂正」と出る。PR #1374 のコード R5・臨床安全 R3。後続は #550 のコメント）。(2) 取消の窓・一覧で気づいた後の、渡した紙の回収は、ソフトの外で行う。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：Copy「REQ-331 HZ-589 DOC-V20 別の患者の値が載る版：値ごとに確かめるまで刷れない…」の組（チェックが全部と目的がそろうまで押せず、確かめた行の ID だけを送る。窓を開いた後に別の患者の値が増えた・減ったら、チェックを全部外して確かめ直させる。閉じて開き直すとチェックは残らない）／CopyMarks「HZ-589 別の患者の値が載る版：付けたチェックは全部外れ…」／CopyLate「HZ-006・HZ-007・HZ-589 主な防御を、順番を変えても…」（種 5503・55031・550313）／CopyPaper `DOC19_the_paper_of_the_version_read_is_the_paper_of_a_copy_before_and_after_a_source_changes`（結び付けの取消）・`DOC19_a_version_with_an_unreviewed_result_still_returns_the_paper_while_the_copy_stays_stopped`・`DOC19_a_version_whose_sources_cannot_be_read_still_returns_the_paper_while_the_copy_stays_stopped`／通し（写し）2本目「DOC-V6・V-47（写しの窓の分）…」（別の患者の値2件の窓で、患者・版の状態・知らせ・2つのボタンが送らずに見える。別の患者の値は、応答を差し替えて作る）。
- **残る危険**（同）：印が変わって紙を出さなかった写しも、サーバーには印刷の記録が1件残る。文書の「写しを刷った記録」と、結び付けの取消の知らせに「写しを刷った」と出るので、医師が、出ていない紙を探す・紹介先に要らない連絡をすることがある。実際より多く知らせる側なので受け入れる（少なく知らせると、外に出た紙に気づけない。`documents.md` 20.10）。記録が残ることは CopyMarks と通し（写し）1本目で見た。取消の知らせにそう出るところは、画面を通しては確かめていない。

### HZ-590 患者を見分ける情報のないページができ、窓口で別の患者に渡す

- 起こりうること：様式から氏名・生年月日の欄を外す。2ページ目以降に患者の情報がない。会計の窓口で何人分もの書類をまとめて渡すときに、ページが別の患者の束に混ざる。確定の後に氏名・生年月日が訂正され、窓口の職員が前の氏名の紙と気づかずに渡す。生年月日の誤りが直された後に、誤った生年月日・年齢の紙を渡す。
- 害：患者が別人の計画に従う。別人の病名・検査値が漏れる。
- 対策（3.3・5.2・6.7〜6.9・8.1）：氏名・生年月日の欄を様式から外せない（API と DB の外部キー）。サーバーがページに割り、どのページの頭にも氏名・生年月日（確定の時点の写し）を、足に版・出力日時・「N枚中M枚目」を刷る。確定の後に氏名・生年月日が変わった文書は、印（`patientDemographicsChanged`）を看護師・医事職員にも返す。**氏名**の変化は、渡すための印刷・その送り直し・交付を、渡す職員が確かめるまで 409 `patient-demographics-changed` で止め、確かめた版を行に残す（印刷で確かめても、交付でもう一度確かめる）。受けるのは、氏名も生年月日も今の登録と同じ版だけ（生年月日が誤っていた途中の版を、確かめた印にしない）。**生年月日**の変化は登録の誤りの直しなので、職員の確かめでは通さず、409 `patient-birth-date-changed` で医師の訂正に回す（6.8）。写しと記録の版の紙には、前の氏名・生年月日のまま、登録が変わったことを頭に刷る（6.8・7.4）。
- 確かめる予定：DOC-01（欄のない様式を API と DB が拒む）・DOC-18（3枚の文書のすべてのページ、氏名の訂正の後の印刷）・DOC-20（氏名・生年月日の訂正の後の交付）・DOC-19（登録の変化の文）、13.2（PDF にして目で見る）。画面は DOC-V10（印刷と交付の窓）・DOC-V15（紙の全ページ）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Database `DOC01_HZ590_the_database_refuses_a_template_version_without_exactly_one_patient_identity_field_and_a_field_added_later`／Finalize `DOC12_a_document_longer_than_the_page_limit_cannot_be_finalized`／SourceMark `DOC36_HZ590_the_reason_code_is_the_first_of_the_design_table_when_several_apply`・`DOC36_HZ590_a_changed_name_is_told_to_every_reader_without_the_value_and_an_address_is_not`／Template `DOC01_HZ590_REQ331_11_a_template_without_exactly_one_patient_identity_field_is_refused_when_created_and_when_a_version_is_added`。
- 対策（印刷・交付。#550 の C）：印刷・交付の判定と、行に残す版の番号に、1回だけ読んだ同じ基本情報を使う（別々に読むと、間に入った誤った訂正を、確かめた印として残す）。頭の高さが増えた分は本文の段から引き、頭を切らない。氏名が長ければ行を分け、字を落とさない。紙の文書の番号は、ID の先頭8文字だけにすると、続けて作った別の患者の文書と同じになる（ID は作った時刻から始まる）ので、末尾4文字を足す（6.8。PR #1226 の動作確認 R1）。
- 確かめている試験（印刷・交付。#550 の C）：Print `DOC18_REQ332_every_page_of_a_three_page_document_has_the_name_birth_date_version_print_time_and_page_number_and_no_line_is_lost`・`DOC18_HZ590_after_a_change_of_name_the_clerk_must_acknowledge_the_registration_seen_and_the_paper_keeps_the_name_of_the_finalization`・`DOC18_DOC20_HZ590_the_registration_in_between_with_a_wrong_birth_date_is_not_accepted_as_the_one_seen_for_the_print_nor_the_handover`・`DOC18_HZ590_a_corrected_birth_date_cannot_be_acknowledged_away_and_needs_a_correction_by_a_physician`・`DOC18_K1_HZ590_a_birth_date_corrected_while_the_request_waits_never_leaves_a_row_that_acknowledges_a_wrong_registration`／Handover `DOC20_HZ590_the_name_acknowledged_for_the_print_must_be_acknowledged_again_for_the_handover`／CopyPrint `DOC19_HZ590_a_copy_is_not_stopped_by_a_change_of_registration_but_every_page_says_it_without_the_new_values`／PaperUnit `DOC19_HZ590_a_taller_header_takes_lines_from_the_body_instead_of_cutting_it`・`DOC18_HZ590_a_field_that_continues_is_named_on_the_next_page_and_a_long_name_is_never_split_between_pages`・`DOC18_HZ590_documents_made_within_the_same_minute_have_different_numbers_on_the_paper`／PrintOrder `DOC29_K2_…`（氏名・生年月日の変化を混ぜた順番）／PrintDatabase `DOC18_DOC19_HZ583_…`（写しの行に、氏名を確かめた印を付けられない）／PrintExport `DOC27_HZ308_K1_K3_prints_…`・`DOC27_HZ308_K1_K3_K7_…`、OutputRule `DOC27_HZ308_each_tampering_…`（氏名を確かめた印刷・交付が往復し、確かめた版を生年月日の違う版などに替えた細工を拒む）。ここまではサーバーが返す中身。紙に刷った見え方は、下の「文書の一覧・窓口・訂正・取消の画面」の行の通しで見た（本物のプリンターでは見ていない）。
- まだ確かめていないこと：
  - 氏名と生年月日が同じ患者は、紙の頭だけでは見分けられない（患者番号は、様式に欄を置いたときだけ出る）。
  - 氏名が変わった後も、職員が確かめれば前の氏名の紙を渡せる（6.8。生年月日が変わった紙は渡せない）。新しい氏名の紙が要るときは、医師が訂正の版を作る。交付を記録せずに渡すと、刷った後の訂正には気づけない。
  - **残る危険**：生年月日の登録を直しても、直す前に渡し終えた文書は「対応が要る」に数えない（渡した全部の文書に当たり、別の患者の値だった文書が埋もれるため。6.10）。一覧の行の印だけなので、誤った生年月日の紙が紹介先に残っていることに気づかないことがある。写しの紙は、登録が変わったことだけを刷り、今の値は刷らない。
  - 住所・性別だけが訂正されたときは印が出ない。様式にその欄があれば、紙には前の住所・性別が出る。
  - 実際のプリンターで、頭と足が切れずに出るかは確かめられない。
- 確かめている試験（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：RecordPrint `DOC28_HZ590_a_change_of_registration_after_the_finalization_is_said_on_every_page_without_the_new_value`（登録の変化の文が全ページに出て、今の値は出ない）・`DOC28_HZ519_…`（3枚の全ページに、確定の時点の氏名・生年月日）。窓でも、刷る前に、変わった項目だけを値なしで知らせる（#550 の E1）：`web/src/records/recordPrint.acceptance.test.tsx`「確定の後に患者の登録（%s）が変わっていたら、刷る前に窓で知らせる…」「登録が変わっていなければ…」。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Handout「HZ-590・HZ-006 DOC-V10 氏名・生年月日が確定の後に変わった…」の組／CounterFix「HZ-006・HZ-590 印刷の応答が、窓で確かめた紙と違う…」の組／CounterFix「HZ-590 刷った後に新しい版へ置き換わった」の組（手元の古い紙を、新しい版として渡させない）／VerifyFix「HZ-590・HZ-592 氏名の変更で断られた後の読み直しで、版も替わっていた」の組（刷っていない第2版を「印刷の画面に送りました」と書かない。窓で確かめた紙と違う版に差し替えて刷らせない）／通し `web/e2e/documents-counter.e2e.ts`「DOC-V6・V10・V11…」（刷った後の改姓は、確かめるまで記録できない。訂正が始まると断られる）。
- 確かめている試験（文書の設定の画面（#550 の E2c。略号 Templates・Handover は `web/src/documents/documentSettings<略号>.acceptance.test.tsx`、Screen は `documentSettingsScreen.test.tsx`、通しは `web/e2e/document-settings.e2e.ts`））：氏名・生年月日の行に［外す］がなく、足す種類にも出ない。Templates「DOC-V22・HZ-590：氏名・生年月日の欄を外せない…」の組・「乱数の種550：…」（どの順で直しても、氏名の欄は1つ）、通し1本目。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：Copy「…%sの登録が確定の後に変わった…」の3件（氏名・生年月日・両方。止めずに、変わったことを窓と紙に出す）・「HZ-006・HZ-590 写しの応答が、窓で確かめた版の写しの紙でない…」の組／CopyMarks「…窓を開いた後に、紙に出る印が変わった…」の組の「氏名の登録」「生年月日の登録」・「氏名の登録が変わった：窓の患者の氏名も…」（窓の患者は今の氏名、紙は確定した時点の氏名）／CopyPaper `DOC19_HZ590_HZ596_every_page_of_an_old_a_latest_and_a_cancelled_version_is_the_same_as_the_copy_also_after_the_name_changed`・`DOC19_HZ588_HZ590_a_paper_read_before_a_change_differs_from_the_copy_printed_after_it_even_when_the_same_request_is_sent_again`／通し（写し）3本目「DOC-V15（写しの紙の分）…」（氏名が2行で、訂正版と登録の変化の文が全部出る紙でも、頭・本文・足の字が切れない。印刷用の表示で測った。氏名が1行の紙は測っていない）。
- 起こりうること・対策（手元の古い紙のまま、新しい版が選ばれる。#550、PR #1488。`documents.md` 30節の8・9。PR #1374 のコードの再確認 R1・動作確認 R2）：渡すための印刷・交付の結果が分からない間に第2版が確定し、窓を閉じた後や、遅れて一覧が届いた後に、第2版が選ばれたままになる。職員が、手元の第1版の紙を第2版と思って渡す。対策：版が替わっていたら選択を外し、手元の紙を渡さないよう知らせる。画面を開いてから一度でも文書を選んだら、一覧が届いても自動で選ばない。確かめている試験：CarriedFix「HZ-590・HZ-592 確かめ直しで外した選択が、後から届いた一覧で新しい版に戻らない…」・「HZ-590・HZ-592 結果が分からないまま窓を閉じた」の組（交付・印刷、版が替わっていないとき、別の文書を選んだ後）。

### HZ-591 古い版・取消・訂正中の文書を刷る・渡す

- 起こりうること：医師が誤りに気づいて訂正・取消した（または訂正を書いている途中の）療養計画書・紹介状を、医事職員が知らずに刷って渡す。前に刷って置いてあった紙を渡す。
- 害：患者・紹介先が、誤りと分かっている計画・情報に従う。
- 対策（3.4・6.8・6.9）：渡すための印刷・その送り直し・交付は、今の確定版だけを通す（409 `document-cancelled`・`version-not-latest`・`correction-in-progress`）。今の版を刷った記録がなければ、確かめないと交付を記録できない（409 `version-not-printed`）。第2版からは「この文書の前の版は使用しないでください」と刷る。
- 確かめる予定：DOC-14（取消した文書）・DOC-18（古い版・取消・訂正中・下書きの印刷、送り直し）・DOC-20（交付は今の版だけ。印刷の後に訂正が始まった・終わった・取消された文書の交付）。画面は DOC-V9（渡せない版の中身を出さない）・DOC-V11。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC13_only_the_current_version_can_be_corrected_and_simultaneous_corrections_leave_one_draft`・`DOC14_a_cancelled_document_cannot_be_corrected_copied_or_handed_out_and_its_version_does_not_change`。
- 確かめている試験（印刷・交付。#550 の C）：Print `DOC18_DOC20_DOC36_a_version_that_must_not_be_handed_over_stops_the_list_the_print_and_the_handover_with_the_same_code`・`DOC18_a_draft_that_was_never_finalized_cannot_be_printed_or_handed_over`・`DOC18_DOC23_sending_the_same_print_again_does_not_give_the_paper_once_the_version_must_not_be_handed_over`／Handover `DOC20_HZ591_a_paper_printed_before_a_correction_cannot_be_recorded_as_handed_over_and_discarding_the_correction_lets_it`・`DOC20_REQ332_a_version_that_was_not_printed_to_hand_out_needs_an_acknowledgement_that_stays_in_the_row`／PrintOrder `DOC29_K2_…`。
- まだ確かめていないこと：**残る危険**：前に刷った紙、保存した PDF を、交付を記録せずに渡すことは止められない。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Amend「REQ-333・HZ-591 訂正の開始…」の組／Handout「HZ-589・HZ-591・HZ-592 DOC-V11…」の組／List「HZ-589・HZ-591・HZ-600 DOC-V9…」の組／VerifyFix「HZ-591・HZ-599 窓を開く前の読み直しで渡せないと分かった」「UI-4-2・VD-1-3 一覧の印の形と、選んでいる文書…」の各組（左の一覧と件数も今の状態になる。「渡せない」「訂正中」を「未交付」と違う形で出す）。

### HZ-592 渡していないのに「交付済み」、渡したのに記録がない

- 起こりうること：印刷しただけの文書や別の版を渡したことにする。別の患者・別の日の受付に交付を付ける。文書は渡す**前**に記録し、処方箋は渡した**後**に記録するので、続けて行う窓口で順を取り違える。記録した後に、患者が帰っていた・紙が出なかったなどで、渡さずに終わる。紙を渡した後に記録しようとしたら、その間に出所が変わっていて記録できない。
- 害：患者が計画を受け取っていないのに見直しまで放置される。訂正の後に、どの紙が患者の手元にあるかを誤る。
- 対策（6.9・6.10）：印刷と交付を別の記録にし、印刷だけでは交付済みにしない。交付は今の版だけに付き、交付した日の受付の患者を照らす。日時はサーバーの時刻。交付の後に訂正・取消されたことを、版ごとの状態で分けて出し、訂正の版は「未交付」になる。
- 確かめる予定：DOC-20（交付の照合と確かめ）・DOC-21（訂正・取消の後の状態）・DOC-23（二重に送っても1行）。画面は DOC-V11・DOC-V12。
- 画面の設計で足した対策（20.9）：ボタンの名前を処方箋の［渡したと記録する］と分けて［交付を記録する］とし、記録しない側を［まだ渡さない（閉じる）］とする。渡し方を選んだ状態にしない。記録の後の文は「紙を患者に渡してください」。
- 対策（渡し方。#550 の C）：使える渡し方がなくなって、渡したことを記録できなくなるのを、API・DB・取り込みで防ぐ（窓口で手渡しは使わないにできず、符号も変えられない。7.3）。
- 確かめている試験（交付。#550 の C）：Handover `DOC20_REQ332_printing_is_not_handing_over_and_the_record_keeps_the_version_encounter_method_staff_and_the_time_of_the_server`・`DOC20_HZ006_the_encounter_of_the_handover_must_be_a_live_encounter_of_this_patient_today`・`DOC21_the_state_of_each_version_follows_the_facts_handed_corrected_after_the_handover_and_cancelled_after_the_handover`・`DOC20_REQ332_a_version_that_was_not_printed_to_hand_out_needs_an_acknowledgement_that_stays_in_the_row`・`DOC20_K7_HZ592_…`・`DOC01_DOC20_DOC32_K7_…`／PrintRoleAudit `DOC34_REQ801_REQ332_a_print_a_copy_and_a_handover_each_leave_one_entry_with_the_patient_the_target_the_staff_and_the_purpose`／PrintDatabase `DOC18_DOC19_HZ583_…`・`DOC26_HZ103_print_and_handover_rows_…`・`DOC20_HZ592_the_database_refuses_a_handover_of_another_patient_or_version_or_by_an_unknown_method`・`DOC20_K7_HZ592_the_app_connection_cannot_switch_off_or_delete_the_method_of_handing_over_at_the_window_nor_change_its_code`／OutputRule `DOC27_HZ308_each_tampering_of_a_print_a_handover_a_method_or_a_setting_is_refused_by_its_own_rule`・`DOC21_HZ592_HZ596_…`・`DOC20_K7_a_method_is_added_once_and_another_clinics_method_is_the_same_404_as_an_unknown_one`／PrintExport `DOC27_HZ308_K1_K3_prints_…`・`DOC27_K7_a_clinic_that_never_read_the_handover_methods_round_trips_without_the_standard_rows`・`DOC27_HZ308_K1_K3_K7_…`。
- まだ確かめていないこと：**残る危険**：交付の誤記録を直す道がない（記録した後に渡さなかった場合を含む）。渡した後に出所が変わると、渡した事実を記録できない（14節の3。どちらも #1153、本番前）。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：Handout「REQ-332 DOC-V11 交付の窓…」「HZ-589・HZ-592 DOC-V12…」「HZ-006・HZ-592 DOC-V14…」の各組（渡し方を選ぶまで記録できない、分からない間に「渡してよい」と読ませない、応答なしに紙ができない）／VerifyFix（下の行）／通し `web/e2e/documents-counter.e2e.ts`「DOC-V8・V11・V14・K-33…」。
- 起こりうること・対策（交付の送り直しに「記録済み」と返った後。#550 の E2b。PR #1374 のコード M1・臨床安全 M1・セキュリティ M1・動作確認）：第1版の交付の応答が失われ、確かめ直すまでに医師が訂正の第2版を確定する。画面が、今の版が渡せることだけを見て「紙を患者に渡してください」と書き、職員が手元の第1版の紙を渡す。または、読み直しを待つ間・失敗した後に別の操作をして、「確かめるまで渡さないでください」が消える。対策（`documents.md` 20.9）：記録した版と今の版が同じときだけ「渡してください」と書く。違えば渡さないよう書き、選択を外す。待つ間も「渡さないで」を出し続け、済まないうちに移ったら枠の知らせに残す。確かめている試験（`web/src/documents/documentsVerifyFix.test.tsx`）：「HZ-589・HZ-590・HZ-592 交付の確かめ直しが 200 でも…」（第2版の確定、その後の読み直しの失敗、第2版がさらに訂正中）・「HZ-006・HZ-007・HZ-592 交付の確かめ直しの後、読み直しを待つ間…」・「HZ-592 印刷の結果が分からない後に断られた」（「印刷していません」と言い切らない）・「REQ-332 交付の窓の「本日の受付」…」（一覧を読めないことを「本日の受付がない」と書かない。もう渡した版に、記録が増えることを書く）の各組／通し `web/e2e/documents-counter.e2e.ts`「DOC-V12・V13…」（本物のサーバー。応答が失われた間に第2版が確定した場面で、待つ間と結果の知らせが 1366×768・1366×660 で見える）・「DOC-V6・V10・V11…」（印刷から続けて開いた窓の3つのボタンが、氏名の長い患者でも切れない）。残る危険：知らせを読まずに渡すことは止められない。
- 確かめている試験（文書の設定の画面（#550 の E2c。略号 Templates・Handover は `web/src/documents/documentSettings<略号>.acceptance.test.tsx`、Screen は `documentSettingsScreen.test.tsx`、通しは `web/e2e/document-settings.e2e.ts`））：窓口で手渡しに［使わない］を出さず、渡し方の名前を変える欄を置かない（変えると、過去の交付の意味が変わる）。Handover「渡し方（20.12・7.3）」の組。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き）。写しを交付と読ませない・結果を言い切らない）：Copy「REQ-331 HZ-592 写しを刷る：送る本文と紙。交付には数えない」の組（交付の窓に進まず、文書は未交付のまま。「印刷しました」と言い切らない）・「REQ-331 写しの印刷が断られた」「REQ-331 写しの印刷の結果が分からない…」の各組／CopyDialog「REQ-331 HZ-592 結果が分からない後に断られた：最初に送った印刷の記録のことを落とさない」の組／通し（写し）1本目（写しを刷っても、一覧は「未交付」のまま）。
- 起こりうること・対策（「確かめるまで、紙を渡さないでください。」が消える・別の患者の話と読まれる。#550、PR #1488。`documents.md` 30節の10・11。PR #1374 の臨床安全の再確認 R1・動作確認 R1）：交付の結果を確かめる間に別の文書へ移ると出る枠の知らせが、次の操作の知らせに替わって消える。同じ患者を開き直しただけで「別の患者を開いたため」と書き、職員が、手元の紙を今の患者のものでないと読む。対策：交付の知らせは、職員が閉じるまで、次の知らせと並べて残す。別の患者かは、開いた回でなく患者で決める。確かめている試験：CarriedFix「HZ-592 枠の知らせ「確かめるまで、紙を渡さないでください。」」の組の2件。結果が分からないまま窓を閉じた後に版が替わっていた場面は HZ-590 の行。残る危険：知らせを読まずに渡すこと・閉じることは止められない。

### HZ-593 前回の目標・指導を、見直さずに今回の計画として確定する

- 起こりうること：医師が、時間のない再診で前回の目標・指導をすべて写し、読み直さずに確定する。達成した目標・合わなくなった指導がそのまま残る。
- 害：患者の今の状態に合わない計画（低血糖があるのに前の目標のまま、など）を渡し、治療の見直しが遅れる。
- 対策（6.4、16節の2）：写す欄を医師が選ぶ。値・主病・達成の状況・回は写さない（今回確かめて入れる）。写したままの欄と、写した後に直した欄を比べて返し、画面で示す。画面では、写す欄を選んだ状態で始めず、「すべて選ぶ」を置かず、写したままの欄の名前を確定の窓にもう一度並べる（20.5・20.7）。
- 確かめる予定：DOC-09（写す欄と写さない欄、写した元が残る）、画面の DOC-V4・DOC-V7。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Source `DOC09_HZ584_the_goal_the_focus_and_the_guidance_are_copied_with_where_they_came_from_and_nothing_else`・`DOC09_a_field_that_already_has_text_is_replaced_only_when_it_is_named_and_missing_fields_are_told`。
- 上の試験が確かめているのは、写す欄と写さない欄、写した元が残ることまで。画面の対策（写す欄を選んだ状態で始めない、写したままの欄を確定の窓に並べる）は、下の「文書を書く画面」の行。写す前の保存を待つ間に写す先へ打った文が、確かめなしに消えないこと（#550 の E2b）は `web/src/documents/documentsCarryOver.acceptance.test.tsx`「HZ-110・HZ-593 持ち越し2…」の組。
- まだ確かめていないこと：見直さずに確定することは止められない（ソフトは中身の良し悪しを判断しない）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：対策：写す欄は空から始まり、すべて選ぶ操作を置かない。写した欄に札を出し、窓にも「前回から写したままの欄」を並べる。文のある欄は、消える欄の名前を出して確かめてから写す。確かめている試験：Write「DOC-V4・HZ-593 前回の計画から写す」の組、Finalize「保存してから下書きを読み直し、その1つの応答から窓を作る。写したままの欄・日付なしの値を並べ…」、通し（文書）1本目（写し）・2本目（窓を開いた後に写した元が取消されると、確かめ直すまで確定できない）。
- 起こりうること・対策（写した選択の欄。PR #1318 のコード M1・臨床安全 S1）：重点を置く領域のような選択の欄を写しただけなのに、サーバーが「比べられない」（null）と返し、画面が「写した後に直した」と出して、確定の窓の「前回から写したままの欄」にも載せない。医師は、見直した欄だと読んで、前回の重点のまま確定する。対策：選択の欄も、選んだ符号の集まりで、サーバーが写した元と比べて返す（並びの違いは直したことにしない）。比べられなかったときは、「直した」とも「写したまま」とも言い切らず、「前回から写した（直したか確かめられない）」と出し、確定の窓にも別の行で並べる。確かめている試験：サーバー `Issue550WriteScreenFixTests` の `DOC09_HZ593_a_copied_choice_field_tells_whether_it_is_still_as_copied_even_when_the_choices_were_reordered_and_until_it_is_finalized`、`web/src/documents/documentsReviewFix.test.tsx`「HZ-593 写した選択の欄…」の3件（写した直後・直した後・比べられないとき）、通し（文書）3本目（本物のサーバーで、写した直後と直した後）。

### HZ-594 ソフトが目標・指導を作る、達成の印を付ける

- 起こりうること：欄の既定の値、検査値からの目標の提案、目標との比較の印（達成・未達成、基準範囲の高い・低い）が、医師の判断より先に出る。
- 害：医師や患者がソフトの出した目標・印を医師の判断として受け取り、個別の事情（年齢・低血糖の危険・腎機能）に合わない治療になる。医療機器プログラムに当たりうる機能が、確かめなしに入る。
- 対策（5.2・12節、REQ-331 の7・9）：目標値・範囲・計算式・既定の答えの列を持たない。候補・文書・紙の応答に、比較の印と提案の項目を入れない。
- 確かめる予定：DOC-25（候補・文書・紙の応答に、比較の印・目標の提案の項目がない。CASE-01-v2 の S6）。
- 確かめている試験（#550 の C）：Case `DOC24_DOC25_CASE01_v2_the_second_plan_is_written_from_the_patients_own_records_finalized_printed_and_handed_over_and_the_other_patients_plan_never_mixes_in`（候補・写す元の候補・文書・版・刷った紙の応答に、比較・提案を表す名前の項目と、「達成しました」「推奨」などの文がない。新しい計画の目標・行動・指導・達成の状況・重点・主病の欄が空で始まる）／OutputRule `DOC22_the_setting_is_listed_with_its_range_and_without_a_suggested_number`（見直しの月数に、既定の数を出さない）。
- まだ確かめていないこと：医療機関が様式の欄の名前や選択肢の名前に目標値を書くこと（「HbA1c 7.0未満」など）は止めない。医療機関が用意した様式の文として読まれる。
- 確かめている試験（文書の設定の画面（#550 の E2c。略号 Templates・Handover は `web/src/documents/documentSettings<略号>.acceptance.test.tsx`、Screen は `documentSettingsScreen.test.tsx`、通しは `web/e2e/document-settings.e2e.ts`））：新しい様式に目標値・例文を入れず、見直しの月数に例や勧める数を出さない。Templates「種類は選んだ状態にせず…」、Handover「HZ-594（設定の画面の分だけ）：…」。

### HZ-595 見直しの時期が、実際より先に延びて見える

- 起こりうること：別の患者に作って取消した文書の交付、同じ計画の渡し直し、誤字を直した版の交付で、経過が0日に戻る。交付の記録のない患者が、見直しの時期でない患者に見える。
- 害：計画の見直しが遅れる。
- 対策（6.10、REQ-333）：取消していない療養計画書ごとに**最初に**交付した日を取り、そのうち最も新しい日から数える。取消した文書の交付を数えない。交付の記録がなければ「交付の記録なし」と出し、設定が読めないことも分けて返す。目立たせる月数は医療機関が設定し、既定は使わない（ADR-0014）。
- 確かめる予定：DOC-22（月末・日付の境、取消した文書、渡し直し、訂正の版）。
- 確かめている試験（#550 の C）：CountsAndReview `DOC22_REQ333_…` の4本（交付まで経過を出さない、暦と日本の日付、渡し直し・訂正の版・取消した文書、設定が読めないとき）／PaperUnit `DOC22_HZ595_the_elapsed_time_follows_the_calendar_at_the_end_of_a_month`（10-31 から2月の末日など）／OutputRule `DOC22_the_setting_is_listed_with_its_range_and_without_a_suggested_number`（設定の一覧に範囲と保存した値が出て、既定の数は出ない）。
- まだ確かめていないこと：交付を誤って記録すると、見直しの時期がずれたまま直せない（HZ-592。#1153）。ZERO を使う前に紙で渡した計画は数えられない。目立たせるのは時期の事実だけで、見直しが要るかは医師が決める。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：診察画面の直前の交付は、サーバーの日付と月数をそのまま書き、画面で計算しない。読めないときは「なし」と出さない。確かめている試験：Exam「REQ-333・HZ-595 直前の交付の文」の組、サーバー `DOC22_REQ333_the_counts_answer_carries_the_same_care_plan_review_as_the_list_through_handover_setting_correction_unreadable_setting_and_cancellation`。
- 文書の一覧の先頭（#1550）：直前の交付はサーバーの `carePlanReview` だけから出し、行の交付日から計算しない。読めないとき・項目がないときは「なし」と出さない。行にもっと新しい交付日が見えるときは、数え方を1文で添える。確かめている試験：`web/src/documents/documentsListHandover.test.tsx` の「REQ-333・HZ-595 DOC-V30 一覧の先頭の、療養計画書の直前の交付」の組。

### HZ-596 写し・古い記録の版の紙を、最新として読む

- 起こりうること：開示などのために刷った文書の写しや、記録の古い版・取消した版の紙を、受け取った人や職員が今の内容として読む。患者に渡す紙と取り違えて渡す。
- 害：訂正・取消された内容で診療・説明をする。
- 対策（6.8・7.4）：写しは目的を必ず選び、すべてのページの頭に「写し」と版の状態（最新・訂正済み・取消）を刷る。記録の版の印刷も、すべてのページに版の番号・状態・出力日時を刷る。どちらも医師だけ（REQ-701）。別の患者の値だった欄・検査結果の引用がある版は、医師が見た行を1つずつ確かめるまで刷れず、出所を読めなければ止める（予診の取消の引用は、状態を刷るだけで止めない）。
- 確かめる予定：DOC-18（渡す紙）・DOC-19（写し）。画面は DOC-V20（写しの窓。試験は下の「写しの窓」の行）。記録の版の印刷の窓（DOC-V21）は下。
- 起こりうること・対策（写しの回り道。#550 の C）：渡すための印刷が「結果が未確認」で止まったときに、代わりに写しを刷って紹介先に出す。写しも同じ条件で止める（6.8）。
- 確かめている試験（写し。#550 の C）：CopyPrint `DOC19_HZ596_every_page_of_a_copy_says_that_it_is_a_copy_and_which_version_replaced_it_or_that_the_document_was_cancelled`・`DOC19_HZ589_a_copy_with_values_of_another_patient_…`・`DOC19_REQ701_only_a_physician_can_print_a_copy_…`／RelinkedPrint `J6_DOC19_HZ596_a_copy_is_not_a_way_around_and_the_physician_who_reviewed_the_new_link_is_told_which_copies_went_out`・`J7_DOC19_…`・`DOC17_HZ589_the_second_cancellation_…`（写しだけを刷った版が、2回目の取消の知らせに目的と日つきで出る）／NoticeAndCandidate `DOC17_K8_HZ589_…`（同じく1回目の取消）／OutputRule `DOC21_HZ592_HZ596_an_old_version_of_a_cancelled_document_says_cancelled_and_its_copy_also_says_it_was_replaced`。
- まだ確かめていないこと：紙の状態は刷った時点のもので、刷った後の訂正・取消は紙に出ない。出力日時を見て、画面で確かめ直すことに頼る。
- 起こりうること・対策（記録の版への回り道。#550 の D）：文書の写しが「結果が未確認」で止まったときに、代わりに同じ値を引用した記録の版を刷って出す。記録の版の印刷も、結び付け直した後の未確認で止める（同じ検体かもしれない別の報告が取り消された後の未確認でも止める）。確かめている試験：RecordPrintSuspicion `R3_R4_…`・`R7_…`・`R10_…`・`R14_…`。
- 確かめている試験（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：RecordPrint `DOC28_a_latest_a_replaced_a_voided_and_an_old_version_of_a_voided_record_say_their_state_and_never_the_text_of_a_reason`（最新・訂正済み・取消・取消した記録の古い版が、すべてのページの頭に出る）・`DOC28_HZ519_…`（全ページの版の番号・出力日時）・`DOC28_HZ589_values_that_belong_to_another_patient_are_printed_only_with_exactly_those_quotations_acknowledged`／RecordPrintSuspicion `R16_…`／RecordPrintRule `R14_HZ528_a_removed_report_of_the_same_order_but_another_collection_day_also_stops_the_print`。
- 確かめている試験（記録の版の印刷の窓。#550 の E1。窓の版の状態を、紙の写しの枠と同じ言葉で、取消を先に出す）：`web/src/records/recordPrint.test.tsx`「documents.md 7.4・20.11：窓の版の状態は、紙の写しの枠と同じ言葉で出す（取消を先に見る）」の3件（取り消した記録の古い版・最後の版、3つある版の第1版）／`web/src/records/recordPrint.acceptance.test.tsx`「版の状態が「%s」と出る」・「第2版：訂正の理由の文は窓に出さず…」。刷った後は、紙が出たかを確かめるよう頼み、「印刷しました」と言い切らない：`web/src/records/recordPrint.test.tsx`「印刷の画面を閉じると窓も閉じ…」。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：Copy「REQ-331 HZ-596 写しの入口…」の組（医師だけ。渡せない版でも、紙の頭に「写し」と版の状態が出る）・「REQ-331 HZ-596 前の版の写し…」の組（右の面のその版のボタンからだけ刷り、版を選ぶ欄を置かない。帯のボタンはいつも今の版。一覧を読めないことを「前の版はない」と読ませない）・「REQ-331 HZ-588・HZ-596 写しの窓：…」の組（目的を選ぶまで押せない、取消した版を「最新」と書かない）・「26.5 窓を開いた後に、別の医師に…」（版の状態だけが変わった紙は、新しい状態で刷り、食い違いを知らせる）／CopyPaper `DOC19_HZ590_HZ596_every_page_of_an_old_a_latest_and_a_cancelled_version_is_the_same_as_the_copy_also_after_the_name_changed`／通し（写し）1本目（第1版を、その版のボタンから「訂正済み（第2版に置き換え）」と刷る）。

### HZ-597 文書の値がいつの値かを、誤って読む

- 起こりうること：手で直した値が出所の採取日とともに紙に出て、検査会社がその日に報告した値と読まれる。日付のない値を、記入日の値と読む。
- 害：古い値・医師が入れた値を、その日の検査の結果として治療の判断に使う。
- 対策（5.3・6.4・6.8）：手で入れた・手で直した値の日付は別の列（`value_date`）に持ち、出所の日付を引き継がない。医師が入れなければ「日付なし」と、画面にも紙にも出す。今日より後の日付は拒む。
- 確かめる予定：DOC-08（手で直した値に出所の日付が付かない、先の日付を拒む）・DOC-18（紙の「日付なし」）。画面は DOC-V2（候補の日付）・DOC-V3（日付を自動で入れない）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Source `DOC08_HZ587_a_value_corrected_by_hand_is_told_apart_from_its_source_and_does_not_take_the_date_of_the_source`。
- 確かめている試験（印刷。#550 の C）：Print `DOC18_HZ597_HZ587_the_value_is_printed_with_its_own_date_and_a_value_changed_by_hand_never_with_the_date_of_the_source`。
- まだ確かめていないこと：
  - 「日付なし」と刷っても、読む人が記入日の値と思い込むことは残る。
  - 差し込みの候補で古い日付の値を選ぶことは止めない（どの日の値を書くかは医師が決める。REQ-331 の3）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：値の日付を自動で入れず、入れなければ「日付なし」と出す。今日より後の日付は送る前に断る。確かめている試験：Write「HZ-597・HZ-583 手で直す・手で入れる値と日付」の組。
- 対策（全角で届いた検査値。PR #1318 のコード M2・臨床安全 S2）：触っていない差し込みの値が「日付なし」に変わらないよう、届いた文字のまま扱う。試験は HZ-587 の同じ行。

### HZ-598 紹介状で、病名の「疑い」や、処方の量の名前・基準が落ちる。候補の切れ・欄のない情報を「ない」と読む

- 起こりうること：疑いの病名が確定した病名として書かれる。「1日3錠」が「1回3錠」と、成分量が製剤量と読まれる。量の決まらない行が黙って落ちる。候補が上限で切れているのに、医師が「ほかにない」と読む（PR #1151 の臨床安全レビューの必須 S6）。
- 害：紹介先の医師が、過量・過少の処方の継続や、誤った病名に基づく治療をする。続けている薬に気づかない。
- 対策（4節・6.3）：病名・処方の文に必ず入れるもの（「の疑い」、量の名前と基準）を決め、処方箋と同じ1つの関数で量を書く（HZ-114・HZ-563）。求まらない量は行を落とさず「計算できない」「記載なし」と出す。候補が上限で切れたことを返し、続きを読めるようにする。
- 確かめる予定：DOC-35（疑い、量の書き方の種類ごと、処方箋の書き方との一致、候補の切れ）。画面は DOC-V2（「ほかに前の値があります」が出る）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Source `DOC35_HZ598_a_suspected_disease_is_written_as_suspected_with_its_start_and_outcome`・`DOC35_HZ598_HZ563_every_amount_is_written_with_its_name_number_unit_and_basis_as_on_the_prescription_slip_and_no_line_is_dropped`・`DOC35_HZ598_when_the_candidates_are_cut_it_is_told_and_the_rest_can_be_read`。
- 起こりうること・対策（紙の行の割れ。#550 の C）：紙の行が処方の量の途中で割れる。「1回0.5錠」が「1回0.」と「5錠」に分かれると10倍の量に、「1日分量：1500mg」が「1」と「500mg」に分かれると3分の1に読める（PR #1226 の臨床安全 M1）。量のまとまりを単位ごと次の行へ送る（`documents.md` 20.11。HZ-586 と同じ部品）。
- 確かめている試験（紙の行の割れ。#550 の C）：PaperUnit `DOC18_HZ586_HZ598_an_amount_or_a_target_is_never_split_between_two_rows_of_the_paper`（薬名の長さを1字ずつ変え、1日分量・1回量・時点ごとの量・投与総量が、どれも1つの行に全部あること）。
- 起こりうること・対策（候補の続き。#550 の C）：候補が読みの口の件数で切れ、欄に当たる値が1件も出ず、続きへ進む道もないので「ほかにない」と読む。切れたら、欄に当たる行がなくても続きの日付を返す（6.3）。
- 確かめている試験（候補の続き。#550 の C）：NoticeAndCandidate `DOC35_K6_HZ598_when_the_read_is_cut_the_first_answer_may_be_empty_but_leads_to_the_older_values_each_exactly_once`／Implementation `K6_HZ598_a_read_cut_with_nothing_for_the_field_still_continues_and_a_read_of_one_day_says_there_is_more_without_repeating_it`。
- まだ確かめていないこと：
  - **残る危険**：紹介状に、アレルギー・他院の処方薬の欄の種類がない（14節の9。本番前）。紹介先が処方の一覧だけを見て「ほかに薬はない」「アレルギーはない」と読みうる。それまでは、医師が文の欄に書くことに頼る。
  - 医師が候補から選び落とした病名・薬は、紹介先には分からない。

### HZ-599 書きかけ・訂正中のまま忘れられ、患者が紙なしで帰る

- 起こりうること：医師が療養計画書・紹介状を下書きのまま（または訂正の途中で）次の患者に移る。会計の窓口で「渡す紙はない」と読んで患者を帰す。
- 害：患者が計画・紹介状を受け取らず、受診・見直しが遅れる。
- 対策（6.10・7.1・20.6）：患者の文書の一覧に、未交付の今の版と、中身なしの「書きかけあり」（書き手と最後の保存の日時）「訂正中」を出し、窓口の職員が帰す前に医師に聞けるようにする。件数は、前の受付の分と、渡した版を訂正している途中のものを含めて患者の単位で数え、左の列・会計連携・処方箋の画面に出す。今日の受付が2つある患者では、両方の受付の文書を並べる。書きかけの文書は、記録の確定・会計連携の送信を止めない（6.2）。
- 確かめる予定：DOC-36（「書きかけあり」「訂正中」「未交付」が、医事職員の読む一覧に出て、破棄・取消・交付で消える）・DOC-32（書きかけの**中身**が医師でない職員に返らないこと）。
- 画面で確かめる予定：DOC-V8（件数の文、前の受付、今日の受付が2つ）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：SourceMark `DOC16_DOC36_when_the_lab_results_cannot_be_read_the_state_is_unknown_and_the_row_stays_in_the_list`・`DOC36_HZ599_the_clerk_sees_a_draft_a_finalized_document_and_a_correction_in_progress_of_every_physician`。
- 確かめている試験（件数・渡せない理由。#550 の C）：CountsAndReview `DOC36_HZ599_each_document_is_counted_once_from_the_draft_to_the_handover_and_through_a_correction`（前の受付の未交付、渡した版の訂正中、破棄・取消、渡せない版を落とさないこと。医事職員・看護師・医師で同じ件数）・`DOC36_HZ589_while_the_lab_results_cannot_be_read_needs_attention_is_unknown_and_never_zero`（検査結果を読めない間も、未交付・書いている途中の件数は変わらない）／Print `DOC18_DOC20_DOC36_a_version_that_must_not_be_handed_over_stops_the_list_the_print_and_the_handover_with_the_same_code`／Handover `DOC20_HZ006_the_encounter_of_the_handover_must_be_a_live_encounter_of_this_patient_today`（今日の受付が2つなら、両方を一覧の応答に返す）。
- まだ確かめていないこと：**残る危険**：会計連携も処方箋の画面も開かず、左の列の件数も見ない窓口（院内処方で会計連携を使わない医療機関など）では、気づけない（20.18 の1）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：診察画面のタブ・確定の帯・記録の確定の後の知らせに、この受付の下書きの数を出す（未交付の版の訂正中も含む）。読めないときは0件に見せない。確かめている試験：Exam「DOC-V23・HZ-599・HZ-600 X を開いただけでは、患者の文書の一覧を読まない」・「HZ-599 記録を確定した後に、書いている途中の文書を知らせる」の組、サーバー `DOC36_HZ599_the_live_drafts_are_counted_by_encounter_including_a_correction_of_an_undelivered_version_and_drafts_by_a_colleague`、通し（文書）2本目（タブと帯の数）。訂正の下書きの続きは、文書の一覧の［続きを書く］から書ける（E2b）。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：List「REQ-332・HZ-599 DOC-V8…」の組（左の列・会計連携・処方箋の画面）／`web/src/prescriptions/slips.impl.test.tsx`「REQ-332 HZ-599 処方箋を印刷した後の窓に、渡していない文書の件数の1行を出す…」の組（件数と［文書を開く］。読めないときに「ありません」と書かない）／CarryOver「HZ-599 持ち越し1…」の組／CounterFix「HZ-599 件数の保管役…」の組（遅れて届いた前の数で戻さない。読めないときに古い数を今の数に見せない。最後の読みが失敗した後に、前の読みの数を当てない）／VerifyFix「HZ-591・HZ-599 窓を開く前の読み直しで渡せないと分かった」の組。

### HZ-600 紙を渡すだけの職員に、取消した文書の中身・理由・直す前の値が見える

- 起こりうること：P1 について書いた文書を誤って P1' に作り、取消す。医事職員が P1' の一覧からその文書を開き、P1 の目標・指導の文や、「P1 の値だった」という取消の理由を読む。手で直す前の値を、今の値と読んで患者に伝える。
- 害：別の患者の情報が漏れる。取消した内容・直す前の値を、患者に伝える。
- 対策（7.1・8.1・9.1）：医師でない職員に返すのは、渡せる状態の今の版の紙に載る中身と、一覧の項目だけ。取消した文書は、取消したこと・日時・職員だけ。理由・直す前の値・出所の ID・下書き・古い版は、応答に入れない。患者の情報を返す応答はすべて、開く理由と閲覧の記録を通す。
- 確かめる予定：DOC-32（職種ごとの口と、応答の生の本文）・DOC-33（開く理由と閲覧の記録）・DOC-30（ログ・監査・409 に出ない）。
- 確かめている試験（文書の作成・確定・書き出し。#550 の A・B、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：Correction `DOC14_another_physician_can_discard_a_draft_with_a_reason_without_seeing_its_contents`／RoleAudit `DOC32_REQ701_only_a_physician_can_write_a_document_and_a_refused_write_changes_nothing`・`DOC32_REQ701_who_can_create_a_document_and_open_each_read`・`DOC33_REQ801_1_every_read_needs_a_reason_when_the_patient_has_no_encounter_today_and_leaves_one_record_of_the_view`／RoleAudit `DOC32_HZ600_HZ589_the_raw_answers_to_the_clerk_and_the_nurse_have_no_draft_old_version_cancelled_content_reason_or_source_state`。
- 確かめている試験（印刷・交付・件数。#550 の C）：PrintRoleAudit `DOC32_HZ600_the_paper_for_the_clerk_and_the_nurse_has_no_source_no_value_before_the_edit_and_nothing_about_the_copy`・`DOC32_REQ701_who_can_print_to_hand_out_print_a_copy_and_record_a_handover`・`DOC32_REQ701_the_counts_are_read_by_the_roles_that_print_and_only_the_physician_gets_needs_attention`・`DOC33_REQ801_1_a_print_and_its_resend_need_a_reason_without_an_encounter_today_and_each_leaves_one_record_of_the_view`・`DOC33_REQ801_1_reading_only_the_counts_is_recorded_apart_from_the_list_and_still_needs_a_reason`・`DOC33_HZ600_reading_only_the_counts_of_many_patients_is_found_by_the_bulk_view_screening`・`DOC30_the_logs_the_audit_and_the_answers_of_prints_and_handovers_have_no_value_and_no_digest`／CopyPrint `DOC19_REQ701_only_a_physician_can_print_a_copy_even_of_the_latest_version_that_the_clerk_can_hand_out`／OutputRule `DOC19_REQ701_5_every_refused_copy_leaves_one_denial_and_one_audit_entry_whatever_the_role`（看護師・医事職員が写しを刷ろうとして断られたことが、拒否の記録と監査に1件ずつ残り、後から追える）。
- まだ確かめていないこと：渡せる紙の中身は、窓口の職員にも見える（刷って渡すため。処方箋と同じ判断）。
- 確かめている試験（記録の版の印刷。#550 の D、`tests/Zero.Api.Tests/Documents/Issue550<略号>Tests.cs`）：RecordPrintRoleAudit `DOC32_REQ701_only_a_physician_prints_a_version_of_any_kind_of_record_and_nothing_is_read_for_the_others`・`DOC32_REQ701_only_a_physician_reads_that_a_link_of_the_same_specimen_was_removed`・`DOC30_the_logs_the_audit_and_the_refusals_have_no_name_no_value_no_text_of_the_record_and_no_reason`・`DOC33_REQ801_1_a_print_needs_a_reason_without_an_encounter_today_and_leaves_one_record_of_the_view`／RecordPrintRule `HZ600_the_added_items_are_in_no_scope_of_the_follow_up_list`（記録・文書の版が、医師でない職員も読む対応の一覧に出ない）・`DOC32_REQ701_only_a_physician_reads_that_the_registration_changed`／RecordPrintNotice `DOC37_HZ600_the_added_items_are_only_in_the_notice_of_the_doctor_and_in_no_other_answer`（足した項目は刷った医師の知らせにだけ出て、対応の一覧・報告の詳細・検査結果の読みにはどの職種にも出ない）。
- 確かめている試験（記録の版の印刷を専用の操作 `record.version.print` で決める。#550、PR #1544）：`tests/Zero.Api.Tests/Documents/Issue550RecordPrintOperationTests.cs` の `REQ701_2_no_state_of_the_permission_settings_lets_a_combination_without_the_physician_print`（設定を最大まで広げる・範囲の外の値を直接書く・読めなくする、のどれでも、医師を含まない職種の組み合わせは 403 で、印刷の行が増えない。看護師か管理栄養士を含む組み合わせの版の読みに、印刷の窓の2項目 `sameSpecimenUnlinkExists`・`patientDemographicsChanged` がない）・`REQ701_3_removing_the_physician_role_stops_the_next_print_and_giving_it_back_allows_the_next_one`（医師を外すと次の操作から刷れず、2項目も返らない）・`REQ701_in_any_order_of_role_changes_and_settings_only_the_current_physician_prints_and_every_refusal_has_its_own_name`（種を固定した3通りの順番）・`REQ701_5_every_refused_print_is_recorded_under_the_name_of_the_print_operation_whatever_the_role_the_record_or_the_ids`（断った応答に記録の目印の文がなく、拒否の記録が操作の名前で1件ずつ残る）。
- 文書を書く画面（#550 の E2a。略号 Exam・Write・Finalize・Late は `web/src/documents/documents<略号>.acceptance.test.tsx`、通し（文書）は `web/e2e/document-write.e2e.ts`）：医師のために足した項目（`carePlanReview`・`draftsByEncounter`・`reportId`）は、医師でない職員の応答に項目ごと入れない。文書の権限のない職員には、診察画面にタブを出さず、口も呼ばない。確かめている試験：サーバー `DOC32_REQ701_HZ600_the_items_added_for_the_physicians_screen_are_absent_from_the_raw_answers_to_the_nurse_and_the_clerk`、Exam「REQ-701・HZ-600 書けない文書・権限のない職員」の組。
- 確かめている試験（文書の一覧・窓口・訂正・取消の画面。#550 の E2b。`web/src/documents/documents<略号>`、断りのないものは画面の試験）：List「HZ-589・HZ-591・HZ-600 DOC-V9…」の組（窓口に、理由の自由記述と渡せない版の中身を出さない）。
- 確かめている試験（写しの窓（#550、PR #1488。略号は HZ-583 の前の前書き））：CopyPaper `DOC32_REQ701_only_the_version_read_of_a_physician_returns_the_paper_and_reading_it_is_not_a_print`（写しの紙は、医師の版の読みにだけ入り、文書の読みと一覧には入らない。看護師・医事職員・管理栄養士・管理者は 403 で、応答に中身がない。読んでも印刷の記録は残らない）／RoleAudit `DOC32_HZ600_HZ589_the_raw_answers_to_the_clerk_and_the_nurse_have_no_draft_old_version_cancelled_content_reason_or_source_state`（出してはいけない項目に `copyPaper` を足した）／Copy「REQ-331 HZ-596 写しの入口…」「REQ-331 HZ-596 前の版の写し…」の組の看護師・医事職員の各2件（［写しを印刷する］・前の版の行・写しを刷った記録を出さない）。

## 問診の取り込みと患者の申告（HZ-601〜699）

材料は `questionnaire-intake.md` の13節の表（HZ-601〜619。表の上からの順）、PR #933 のレビューで見つかった危険事象（HZ-620〜624）、画面の設計の答え（#546 のコメント 3-B）で見つかった HZ-625、問診の項目の設定の設計（17.19 の8 の QS-a〜e）の HZ-626〜630。バックエンド（API・DB・書き出し）は PR #933、画面は #546 の画面の PR で作った。どの行にも共通して、次はまだ確かめていない（行ごとには繰り返さない）。

- 画面の試験のうち、実物の写真（向き 6 のカメラの写真）の表示。V-QI-10（手数）の通し試験は画像1枚の問診だけで、画像が2枚以上・画像のない問診の手数と、キーボードだけの操作は数えていない。実際の用紙・スキャナ・端末のカメラでは確かめていない（架空の画像だけ）。
- 設計メモ 12.2 のうち、psql で受付と違う患者の結び付け・ハッシュの違う中身を入れて拒まれること、`exiftool` などの外の道具での確かめ（どちらも自動の試験の結果で代えている）。

### HZ-601 問診（画像・入力）を別の患者の受付に結び付ける・別の患者の画面から書く

- 起こりうること：医事職員が P1 の受付を開いたつもりで、P2 の問診票の画像を添付する・書き写す。古い画面・別のタブ（HZ-008）から、もう別の患者に結び付いた問診に書く。
- 害：別人のアレルギー・服薬の申告で、医師が処方を判断する。
- 対策：設計メモ 6.0・6.1（本文の受付をロックしてから、パスの問診の今の結び付けと本文の `patientId`・`encounterId` を照らし、違えば 409 `questionnaire-context-mismatch`、何も書かず拒否を記録）、5.3（結び付けの患者＝受付の患者を DB の複合の外部キーで守る）。画面は14節の帯と画像の並び、遅れて届いた応答を捨てる（7.3。HZ-006・HZ-007）。
- 確かめている試験：問診照合 `QI01_creating_or_relinking_on_P1s_encounter_with_P2s_patientId_is_409_writes_nothing_and_is_recorded_as_a_denial`（作成と結び付け直しで 409 `questionnaire-context-mismatch`、DB の指紋が変わらない、拒否が増える、番号が進まない）・`QI01_the_database_rejects_a_link_row_whose_patient_differs_from_the_encounters_patient`（アプリの接続で、受付と違う患者の結び付けの行が外部キーで拒まれ、同じ患者なら通る）・`QI02_each_operation_on_P1s_questionnaire_with_P2s_patient_or_encounter_is_409_writes_nothing_returns_no_bytes_and_is_recorded`（添付・入力・確かめ・取り除き・取消・移し・中身・履歴の8つの口 × 患者・受付の16通りで、409・画像のバイト列と自由記述が応答にない・指紋と番号が変わらない・拒否が増える・画像の閲覧が増えない）。問診順番 `QI21_random_sequences_of_…`（種 546・5463・54621。操作ごとに、患者ごとの読みに出る問診が今の結び付けのものだけ、画像が模型と同じ、ほかの問診の画像 ID が出ない）。
- 確かめている試験（問診のない受付への最初の添付。6.2a）：問診最初の添付 `QI01_6_2a_another_patient_no_permission_…_are_refused_and_nothing_is_written`（P1 の受付に P3 の患者 ID を送ると 409 `questionnaire-context-mismatch` で、拒否が1件増え、DB の指紋が変わらない。既に問診がある受付は 409 で、その問診に足さない）・`QI10_6_2a_resending_returns_the_same_pair_…_and_a_changed_request_is_409`（同じ `requestId` で受付を P2 に変えると 409。P2 へ結び付け直した後の送り直しでも、P1 に2つ目の問診を作らず、P2 の問診に足さない）・`QI21_6_2a_random_sequences_of_first_images_…`（種 546・5465・54650）。
- 画面で確かめている試験：問診面「画像の真上の「見比べる患者」に…読みは今の患者と受付を名指しする」・「ファイルのバイト列をそのまま、患者・受付・変更の番号・種類を付けて送り…」・「問診のない受付では、問診の作成と添付を、今の患者と受付を名指しした1つの要求で送る（6.2a。先に問診だけを作らない）…」、問診切替「HZ-601・HZ-007（6.2・6.2a・17.7）：問診のない P1 での操作の途中で P2 を開いても、P2 に書かない」「HZ-006・HZ-007・HZ-601（3-C）…」「HZ-601・HZ-007（3-C・6.2a）：問診のない P1 で、問診を作る要求か続きの要求の結果が分からなくなったとき」の各試験と「HZ-601（6.2a の4）：問診のない受付への最初の添付の間に、別の職員が先に問診を作っていたら…」（見ていないその問診へ自動で添付しない）、通し（問診）「V-QI-01…」（1366×660・1366×768 で見比べる患者と画像が同時に見える）・「QI-20…」。
- まだ確かめていないこと：上の範囲のほかは、節の冒頭のとおり。

### HZ-602 画像の中身の口のパスに別の問診の画像 ID を入れ、別の患者の画像を読む

- 起こりうること：P1 の問診の中身の口（`…/questionnaires/{P1 の問診}/images/{画像}/content`）に P2 の画像の ID を入れる。照合は P1 で通るので、ID だけで画像を引くと P2 の画像が返り、閲覧の記録が P1 に付く。結び付いていない問診の口（7.5）から、照合なしに結び付いている問診の画像を読む。
- 害：別の患者の申告が漏れる・誤って読まれる。監査の記録が別の患者に付く。
- 対策：6.9・7.3・7.5 の `(tenant_id, questionnaire_id, image_id)` の組で引き、なければ存在しない ID と同じ 404。
- 確かめている試験：問診照合 `QI26_reading_P2s_image_id_through_P1s_questionnaire_path_is_the_same_404_as_a_missing_id_and_no_view_is_recorded`（404・P2 のバイト列が本文にない・本文が存在しない ID と同じ・画像の閲覧が増えず P2 に付かない）・`QI26_the_unlinked_content_route_serves_neither_a_linked_questionnaire_nor_another_questionnaires_image_and_records_no_view`（404・本文が存在しない ID と同じ・`questionnaire.unlinked_viewed` が増えない、自分の画像だけ 200 で1件増え患者 ID を持たない）。
- まだ確かめていないこと：なし（この行の対策の範囲で）。QI-26 (e)：画像を ID だけで引く形に壊すと 問診照合の `QI26_reading_P2s_image_id_…`・`QI26_the_unlinked_content_route_…` の2件 が落ちることを、画面の PR で確かめた。

### HZ-603 2人分の問診票を取り違えてスキャンし、画像の中身が受付の患者と違う

- 起こりうること：受付で P1 と P2 の問診票を取り違えてスキャンし、P1 の受付に P2 の問診票の画像が入る。
- 害：医師が P2 の申告を P1 のものとして読む。
- 対策：添付の直後の表示で見比べる（14節）、確かめ（6.5）、取り除き・移し・取消（6.6・6.10・6.7）。**残る危険**：サーバーは画像の中の氏名を照らせない。看護師が確かめるまでの間に医師が読みうる。確かめの状態を読みの先頭に出す（14節）。
- 確かめている試験：問診照合 `QI03_unlinking_from_P1_leaves_the_fact_and_reason_hides_the_content_from_P1_and_relinking_to_P2_shows_it_unconfirmed_without_P1s_ids`（取消の理由がないと 400、取消の後の P1 の読みに問診が出ず自由記述・薬・画像 ID が出ない、中身の口は 409 `questionnaire-unlinked`、P2 に結び付け直すと同じ画像と入力が出て `unconfirmed`、P1 の患者・受付の ID が P2 の読み・履歴に出ない）。問診状態 `QI08_a_nurse_confirmation_records_staff_time_and_nurse_and_any_later_entry_attach_or_removal_makes_it_changed_after_confirmation`（確かめの職員・時刻・職種、後の入力・添付・取り除きで `changed-after-confirmation`）。
- まだ確かめていないこと：画像の中身と受付の患者が合っているかは、ソフトでは確かめられない（残る危険）。画面は、画像の真上に見比べる患者を出し、窓のチェックで見比べたことを言い切らせる（問診面・通し（問診）「V-QI-01…」）。職員が実際に見比べたかは分からない。

### HZ-604 確認済みにする窓で、見ていない画像まで確認済みにする

- 起こりうること：画像が2枚以上ある問診で、看護師が1枚目だけを見て確認済みにする。窓を開いた後に添付・移された画像も確認済みに含まれる。PR #904 の臨床安全のレビュー S1。
- 害：別の患者の画像に「確認済み」が付き、医師が別人のアレルギー・服薬の申告で処方を判断する（HZ-603 の守りが、見ていない画像には効かない）。
- 対策：画面が、開いた回の中で画像の枠に出した画像の ID を覚え、まだ出していない画像があれば確認済みにする窓のチェックを押せなくする。409 の後に生きている画像の集まりが変わればチェックを外す（17.7）。サーバーは `expectedChangeNumber` で、窓を開いた後の変更だけを止める。**残る危険**：画面に出たことは、職員が画像の氏名を読んだことを保証しない。
- 確かめている試験：`expectedChangeNumber` の食い違いが 409 になることは、問診状態 `QI11_two_entries_with_the_same_expected_change_number_end_with_one_and_the_other_is_409_questionnaire_changed`（入力どうし）。
- 画面で確かめている試験：問診確かめ窓「(a)(b) HZ-604…」・「HZ-604：読み込めなかった画像は「見た」に数えない」・「(e) HZ-604…409…3枚目を見るまで押せない」・「(e) HZ-604：1枚を取り除いて別の1枚を足した差し替え（枚数は同じ）の 409 でも、チェックが外れて押せない」、問診遅れ「P1 の画像を2枚とも見た後に P2 を開いて P1 に戻ると、2枚目は「まだ見ていない」に戻る」、通し（問診）「QI-20…」。どの画像も「見た」と数える形に壊すと、この画面の5件が落ちる。
- まだ確かめていないこと：画面に出たことが、読んだことを保証しない（残る危険）。

### HZ-605 結び付けの取消の後、前の患者に申告・確かめが残る。結び付け直しで確かめが引き継がれる

- 起こりうること：P1 の受付から取り消した問診の申告が、P1 の画面・履歴に残る。P2 に結び付け直した問診が、P1 のときの確かめのまま「確認済み」で出る。
- 害：前の患者の過去の申告として別人の申告を読む。確かめていない内容を確かめ済みと読む。
- 対策：5.7・6.7 の4・6.9（今の結び付けの確かめだけを数える。結び付け直すと `unconfirmed` から始まる）。画面は、自分の書き込みの番号を問診の ID と組で持ち、開いている間に別の問診へ替わったら、番号の大小によらず知らせ、書きかけの保存を止め、替わった先の確認の状態を前の申告に添えない（17.18。PR #1125 のセキュリティ M1）。問診が残る受付を取り消そうとしたときの文は、結び付けの取消へ導く（17.11）。
- 確かめている試験：問診照合 `QI03_…`（HZ-603 の欄）。問診順番 `QI21_…`（操作ごとに、確かめの状態が模型どおり：取消の後の結び付け直しで `unconfirmed`）。問診状態 `QI08_a_correction_reason_is_required_only_while_the_current_link_has_a_confirmation_and_not_after_relinking`（結び付け直した後は確かめがなく `unconfirmed` で、理由なしの入力が通る）。
- 画面で確かめている試験：問診面「QI-20 の取消・HZ-605：結び付けを取り消す」の各試験（理由、結果が分からないとき、同じ `requestId`）、通し（問診）「QI-20 の取消・V-QI-08…」（P1 に中身が残らず、P4 で「未確認」から始まる）。取消済みの受付からもう一度取り消すと 409 `questionnaire-unlinked` で、結び付け直した先に触らない（問診画面API `Unlinking_from_the_encounter_it_was_already_unlinked_from_…`）。取り消した受付の行からも問診を開ける（問診面実装「HZ-605・HZ-006…」）。問診見直「HZ-006・HZ-605（セキュリティ M1）…」の3件（番号の小さい別の問診に替わった場面。番号だけで比べる形に戻すと3件とも落ちる）。
- 対策（読みの途中の結び付け直し。PR #1213 のセキュリティ P1）：問診の読み・履歴・結び付いていない問診の読みは、結び付け（結び付いていないこと）と変更の番号を同じ1つの文で読み、その番号までの行だけを出す。別の文で読むと、間に「取消 → 別の患者への結び付け直し → 入力」が確定したとき、P2 の受付で書いた申告が P1 の読みに出る。
- 読みの途中の結び付け直しの試験：問診同時 `HZ605_the_link_and_the_change_number_are_read_together_so_an_entry_written_for_another_patient_never_appears`（受付ごとの読みと、自動の読み直しの口）・`HZ605_a_relink_to_another_patient_committed_in_the_middle_of_the_reads_is_left_out_of_the_encounter_read_and_the_history`・`HZ605_an_image_attached_for_the_new_patient_in_the_middle_of_the_unlinked_read_does_not_appear_without_an_owner`。番号を別の文で読む元の形に戻すと、P1 の読みに P2 の自由記述が出て落ちる。
- 完了の知らせの試験（書き込みは通ったが、その後に取り消された・別の問診に替わった）：問診後続「書き込みは通ったが、読み直した今の状態がその答えと合わないとき…」（最初の添付の確かめ直しの3つの場合と、書き写しの保存）。
- 対策（書きかけの間に取り消された後の知らせ。17.11。PR #1284）：取り消されたことを注意の形で1つだけ出し、保存の知らせ・変更の知らせと重ねない。入力は画面に残して保存を止め、別の問診に替わっていても、その中身を書きかけの隣に出さない。書いていた欄が押せなくなってフォーカスが失われたら、［読み直す］でなく知らせに移す（［読み直す］に移すと、続けて押した Enter で入力を捨てる）。ほかのボタンにフォーカスがあれば動かさない。
- 書きかけの間に取り消された後の知らせの試験（この知らせだけ）：問診保存結果受入「REQ-204・HZ-605（書きかけの間に取り消された後の知らせだけ）：…」の10件（保存した・結果が分からない保存を送り直した・60秒の読み直しが届いた・別の問診に替わった後に保存した・別の問診に替わり60秒の読み直しが届いた、の5つの場面で、フォーカスが失われたときと、ほかのボタンにあるとき）、問診保存結果実装「分からない間に、60秒の読み直しで取り消しが分かった：…」（知らせが取り消しの1つだけで、［読み直す］の後も「保存されています」と書かない）。フォーカスを移さない形・いつでも移す形に壊すと5件ずつ、保存の知らせを重ねる形に壊すと1件が落ちた（PR #1284 の実装の担当が確かめた）。
- まだ確かめていないこと：書きかけの間に取り消された後の知らせのフォーカスは、欄が押せなくなってフォーカスが失われることを試験の中で模して確かめた（jsdom では自然に起きない）。本物のブラウザでは、直す理由の欄の Enter で保存した場面だけを実装の担当が手で見た。通し試験はない。

### HZ-606 束に1枚だけ混ざった別の患者の問診票が、前の患者の画面に残る

- 起こりうること：P1 の問診の束に P2 の問診票が1枚混ざる。取り除いた後もその画像が P1 の履歴・配信に残り、医師が P1 の過去の申告として読む。本来の患者 P2 の受付へ移せず、P2 の申告（アレルギーなど）がカルテから漏れる（HZ-528 と同じ型を画像1枚の単位で）。
- 害：別人の申告で判断する。本人の申告が漏れる。
- 対策：取り除きの理由の種類 `wrong_patient` の画像は、その問診の側（どの結び付けでも）で中身を返さない（5.5・6.9。409 `questionnaire-image-misfiled`）。患者を持たない一覧（7.6）から、DB の中身のまま正しい受付の問診へ移す（6.10）。移すと移す先の確かめが外れる。**残る危険**：取り除くときに理由の種類を誤る（`other` を選ぶ）と、中身は前の患者の履歴に残る。理由を選び直して送り直したときに前の理由のまま残る経路は HZ-620。
- 確かめている試験：問診照合 `QI22_a_wrong_patient_image_is_never_served_on_P1s_side_even_after_relinking_and_unreadable_ones_still_are`（409 で閲覧が増えない、`unreadable` の画像は 200 で同じバイト列、`misfiledImageCount` が1、結び付け直した先でも 409、7.6 の一覧に出て元の問診・受付・患者の ID と受付日が出ない）・`QI22_transferring_a_wrong_patient_image_to_P2_shows_the_same_bytes_only_on_P2_leaves_P1_unchanged_and_cannot_be_repeated`・`QI22_only_wrong_patient_images_of_this_clinic_can_be_transferred_and_two_transfers_at_once_end_with_one`・`QI22_a_wrong_patient_image_can_be_moved_back_into_the_questionnaire_it_was_removed_from`。問診DB `QI05_a_transferred_image_must_come_from_a_wrong_patient_removal_with_the_same_hash_and_only_once`。問診順番 `QI21_…`（操作ごとに、`wrong_patient` で取り除いた画像の中身の口が 409）。問診出入 `QI19_relinked_removed_and_changed_after_confirmation_questionnaires_round_trip_and_image_bytes_return_with_the_same_sha256`。
- 画面で確かめている試験：問診面「V-QI-07・HZ-606：画像を取り除く」の各試験（理由の4つは初めは選ばれていない、「別の患者のもの」は結果の文を示す、最後の1枚は問診ごとの取消を勧める、履歴では事実だけを出し中身を取りに行かない）。
- 対策（書き写しが残ること）：別の患者の画像を取り除いても、その画像から書き写した申告は残る。取り除く窓と完了の知らせに、申告が残ること・見比べることを書く（PR #1125 の臨床安全 R1）。試験は 問診後続「HZ-606：別の患者の画像を取り除いても…」の3件。**残る危険**：職員がその文を読まずに、別の患者の申告を残す。
- まだ確かめていないこと：理由の種類の選び誤り（残る危険）。

### HZ-607 移す先を待つ画像を、別の患者の受付へ移す（移す先を選び誤る）

- 起こりうること：7.6 の一覧から画像を移すとき、移す先の受付を選び誤る。
- 害：別人の申告が、さらに別の患者に付く。
- 対策：移す先の照合（6.10 の2）、移す先の帯と画像の並び（14節）、移した後に確かめが外れる。**残る危険**：サーバーは画像の中の氏名を照らせない。
- 確かめている試験：問診照合 `QI22_transferring_a_wrong_patient_image_to_P2_…`（移す先の患者と受付が食い違うと 409 で指紋が変わらない、移すと P2 は `changed-after-confirmation`、P2 の読み・履歴に移す元の問診・画像・P1 の ID が出ない、P1 は `confirmed` のまま、2回目は 409 `questionnaire-image-already-transferred`）。
- 画面で確かめている試験：問診面「別の患者のものとして取り除いた画像を、移す先の患者と見比べてから移す」、問診切替「HZ-607：問診のない受付へ画像を移すときに、別の職員が先に問診を作っていたら…見ていないその問診へ自動で移さず…」。
- まだ確かめていないこと：移す先の選び誤り（残る危険）。移す窓の大きさと並びは、撮影（1366×660）で見ただけで、通し試験はない。

### HZ-608 結び付いていない問診を、別の患者の受付へ結び付け直す

- 起こりうること：取り消した問診（7.5）を、本来の患者でない受付に結び付け直す。
- 害：別人の申告が付く。
- 対策：先の受付の照合（6.7。本文の `patientId` と先の受付の患者が同じことだけ）、先の受付の帯と画像の並び（14節）、結び付け直すと `unconfirmed` から始まる。**残る危険**：取り消した問診は患者を持たないので、先の受付を選び誤ってもサーバーは照らせない。
- 確かめている試験：問診照合 `QI01_…`（結び付け直しの照合）・`QI25_relinking_an_unlinked_questionnaire_to_another_patients_encounter_with_that_patients_id_is_allowed_and_starts_unconfirmed`（照らせないことを示す：P3 の受付に P3 の ID なら通り `unconfirmed`、P2 の ID なら 409）・`QI28_the_unlinked_list_and_detail_hide_the_previous_patient_set_aside_is_hidden_by_default_and_relinking_removes_it`（一覧と中身に前の患者・受付の ID と受付日が出ない）。
- 画面で確かめている試験：問診面「結び付け先の患者を出し、選んだ問診の画像を全部見てチェックを入れるまで押せない…」・「窓を開いている間に別の問診を選び直したら、前に選んだ問診の画像が遅れて届いても出さず…」、通し（問診）「QI-20 の取消・V-QI-08…」。
- まだ確かめていないこと：先の受付の選び誤り（残る危険）。

### HZ-609 結び付いていない問診・移す先を待つ画像を誰が読んだかが、患者ごとの監査の検索に出ない

- 起こりうること：患者を持たない問診・画像を読んだ記録を、患者 ID で監査を検索しても見つけられない。
- 害：漏れの調べで見落とす。
- 対策：閲覧の記録 `questionnaire.unlinked_viewed`・`questionnaire.misfiled_image_viewed`（患者 ID なし、対象は問診・画像）を残し、対象から取消の行・取り除きの行を辿れる。**残る危険**：患者 ID で検索するだけでは出ない。検索で辿る扱いは本番前に決める（16節の13）。
- 確かめている試験：問診照合 `QI28_…`（一覧・中身の閲覧が3件以上残り、患者 ID を持たない）・`QI26_the_unlinked_content_route_…`（自分の画像を読むと1件増え、患者 ID を持たない）。問診画像 `QI18_each_operation_leaves_its_audit_with_the_right_patient_and_the_logs_hold_no_entry_text_reason_or_bytes`。
- 移す先を待つ画像の一覧（7.6）は、並べた画像ごとに元の患者の閲覧を残す（問診画面API `The_list_of_misfiled_images_leaves_a_view_record_for_each_image_it_shows`。PR #933 のセキュリティ R2）。
- まだ確かめていないこと：患者 ID からの辿り方（16節の13。本番前）。

### HZ-610 書き写していないアレルギー・服用中の薬を、医師が「申告なし」と読む

- 起こりうること：問診のアレルギー・服用中の薬の項目に答えの行がない（書き写していない、医療機関に項目がない）のを、医師が「申告なし」と読む。HZ-401 の「未確認」が「なし」に見えるのと同じ型。問診票のない患者に、断られた画像の後の空の問診が「未確認・未入力」と出て、紙の問診票が確認を待っていると読む（PR #1125 の動作確認 M1）。
- 害：アレルギーのある薬を処方する。存在しない問診票を探す。空の問診が残って受付を取り消せない。
- 対策：答えの行がない標準の項目を、読みの応答の `unansweredStandardKinds` でサーバーが示す（5.7・6.9）。確かめた時点の値（`confirmedStandardAnswers`）も、答えがなければ `answered: false` で返し「なし」にしない。画面は「未入力」と出す（14節。確認済みにする窓でも、患者の答えと違う枠つきの印にする）。問診のない受付への最初の添付は、作成と添付を1つのトランザクションで行い、断ったら問診も作らない（6.2a）。中身のない問診は「問診票（中身なし）」と出し、「未確認」「未入力」と処方の面の申告の行を出さない（17.8・17.9）。**残る危険**：画像の移し（6.10）は作成と移しが2つの要求のままで、途中で切れると中身のない問診が残りうる（16節の14。表示は「問診票（中身なし）」になる）。
- 対策（書いていない申告を選ばせない）：画面Q が最初の未入力の欄（アレルギーの「あり」など）へフォーカスを移すのは、開いたときと、問診を始めた・画像を付けた後の1回だけにする。読み直し・保存のたびに移すと、主訴に打っている空白で「あり」が選ばれ、紙にない申告が残る（PR #1238 の画面の U1）。開いた直後の読み込み中や、画像の添付などの応答を待つ間に、職員が画面を押した・打ったときは、欄にもボタンにも移さず、見出しか知らせに置く（#1248 と、#546 の 2026-12-26 の申し送り）。
- 対策（項目の設定。17.19 の3・5）：画面QS に「アレルギー」「服用中の薬」を使わないにする操作を置かない。API か取り込みで使わないになっているときと、項目が1つもないときは、書き写せず「未入力」と出ることを書き、戻す・足す操作を出す。
- 確かめている試験：問診最初の添付 `QI04_6_2a_every_unacceptable_file_is_refused_with_its_code_and_leaves_no_questionnaire_and_the_encounter_can_still_be_cancelled`・`QI04_6_2a_when_the_image_cannot_be_stored_the_questionnaire_is_rolled_back_too_and_the_same_request_can_be_sent_again`（画像の中身の行だけを DB に断らせても、問診が残らない）・`QI21_6_2a_random_sequences_of_first_images_…`（種 546・5465・54650。どの順番でも中身のない問診が残らない）。問診画面API `QI04_a_refused_first_image_leaves_no_questionnaire_and_the_encounter_can_still_be_cancelled`・`The_first_image_creates_the_questionnaire_and_the_image_together_and_sending_it_again_returns_the_same_pair`・`Two_first_images_sent_at_the_same_time_make_one_questionnaire`。問診状態 `QI23_unanswered_standard_items_are_listed_and_never_shown_as_no`。問診確かめ `QI29_c_confirmed_standard_answers_are_the_two_kinds_from_the_confirmed_version_and_unanswered_is_not_no`・`QI29_d_e_history_kinds_separate_confirmations_per_version_unanswered_kinds_and_last_change_kind_after_a_transfer`（履歴の版ごとの `unansweredStandardKinds`）。
- 画面で確かめている試験：問診面「V-QI-02・HZ-610…」「HZ-610：問診のない受付で、断られた最初の画像（…）は、理由を書き、「この受付に問診はありません。」のまま…」（413・415・422 の2つ・400）、問診診察「V-QI-02・HZ-610：まとまりと処方の面でも、未入力を「なし」と出さず…」（`unansweredStandardKinds` だけを差し替えると表示が変わる）「HZ-610（17.6・17.8・17.9）：画像も書き写しもない問診を、紙の問診票が確認待ちであるとも、アレルギーが未入力であるとも読ませない」、問診栄養「権限がない：申告を「記録とは別」と書いて文字で出し…（HZ-610・HZ-614）」、問診見直「HZ-610・UI-4-2（画面6）…」「HZ-610（画面7。17.6・17.8・17.9）…」「REQ-102 の1・HZ-610（動作確認 M1。6.2a）…」、通し（問診）「QI-20…」（服用中の薬の未入力が、どの面でも「なし」と出ない）・「QI-04・HZ-610（6.2a。…）：問診のない受付で PDF と途中で切れた PNG を選ぶと、断られて…」（医師の診察画面と処方の面に問診が出ず、受付を取り消せる）。
- 書いていない申告を選ばせないことの試験：問診面実装「UI-7-6・UI-6-7（画面の U1）：問診を始めた画面のまま読み直し・保存をしても…」の5件（書き写しだけで始めた・画像を付けた後の［読み直す］、保存が通った後・400 の後、始める応答を待つ間に左の列へ移っていた）。直す前の形に戻すと5件とも落ちた。添付・始める応答を待つ間の入力は、問診面実装「#1248（17.12）：添付・始める応答を待つ間に画面を押した・打ったら…」の6件。開いた直後の読み込み中の入力は、問診後続「HZ-610（17.12。#1248 と同じ形）…」の5件（打った・押した・問診のない受付・変更ありの問診・何もしていない）。直す前は、打った後にアレルギーの「あり」へフォーカスが移り、3件が落ちた。
- 項目の設定で確かめている試験：問診項目設定「V-QS-7（QS-b）…」のうち「ふつうの状態：…」（2つの行に操作がない）・「%s が使わない：何が起きているかを出し、［使うに戻す］で、同じ項目を使うに戻す…」（2つの項目）、「V-QS-8…」のうち「0件：何が起きるかと足す操作だけを出す…」・「読み込めないときは、「項目がない」と読ませず…」。
- まだ確かめていないこと：画像の移し（6.10）が途中で断られてから「問診票（中身なし）」と出るまでを、通して確かめた試験はない。1つの版に同じ標準の種類の答えが2つ入ったときの扱いは HZ-624。
- 関わる危険事象：HZ-401。

### HZ-611 診察を始めた後に変わった問診を、開いたままの診察画面で読まずに処方・確定する

- 起こりうること：医師が診察を始めた後・記録を確定した後に、問診が添付・入力・確かめ直しされる。開いたままの診察画面に出ないまま、申告「アレルギー：あり」を読まずに処方・確定する（HZ-408 の型）。
- 害：アレルギーのある薬を処方する。
- 対策：6.2 は受付の状態を問わず添付を許す。読みの応答に `changeTiming`（診察を始めた後・診察終了の後に変わったか）と `lastChangedAt` を持たせる（5.7）。比べる時刻 `changed_at` は、受付と問診の行をロックした後の `clock_timestamp()` で決め、ロックを待つ前の `now()` で比べない（5.2・16節の12。#926 の教訓）。開いたままの画面を ADR-0032 の契機で、`openToken` つきの自動の読み直しの口で読み直す（6.9）。**残る危険**：記録を確定した後に足された問診は、確定した記録の判断に入っていない。確定の後の変更を医師に知らせる仕組みは作らない（16節の10）。
- 確かめている試験：問診状態 `QI24_change_timing_is_none_before_examination_started_after_start_and_finished_after_finalizing_and_confirmation_does_not_move_it`・`QI24_the_refresh_route_answers_only_with_the_open_token_of_the_same_session_staff_patient_and_encounter`。同時に来た場合は、問診同時 `HZ611_a_change_that_began_before_the_transition_but_committed_after_it_is_marked_as_after_it`（受付の行のロックで問診の書き込みを待たせ、その間に遷移をコミットする。入力・画像の添付・問診のない受付への最初の添付 × 診察の開始は `after-examination-started`、入力・画像の添付 × 診察終了は `after-examination-finished`。#546 の試験の PR で、入力と添付が使う時刻（`AddChangeAsync`）の `clock_timestamp()` を `now()` に壊すと落ちることを確かめた）。
- 画面で確かめている試験：問診診察「V-QI-04・HZ-408・HZ-611：診察を始めた後の変更が、開き直さずに医師の面へ出る」の各試験（履歴の口・人の口・画像を呼ばない。確認済みにした後も印が消えない）、通し（問診）「V-QI-04・V-03（処方の一覧の最初の2行は #821…）・HZ-408…」（1366×660・1366×768 で、60秒の読み直しだけで処方の面に前の値つきで出る）・「V-QI-11・V-04（血圧の値だけ）・HZ-408…」（氏名の長い患者・画像1枚で、確認済みのあとの変更と診察を始めた後の変更がある。アレルギーだけが変わった状態は 1366×660・1366×768 で、まとまりの見出し・本日の日時・状態・変更の印・アレルギーと服用中の薬の申告・予診の見出しと血圧の値がスクロールなしで見える。服用中の薬も変わった状態でも、2つの大きさで、2つの確認済みの時点の値と血圧の値が見える）。「あり」のまま薬の名前だけが変わった申告を、処方の面で変わっていないと読ませないことは、問診後続「HZ-614・HZ-611（17.9）…」の2件。
- **残る危険**：薬の名前がいくつも並ぶような長い申告では、1366×660 の診察画面で予診の血圧の値が参照の面の外に出うる。申告は切らずに折り返す（処方の判断に要るため）ので、面の中で送って読む。ふつうの長さなら、アレルギーと服用中の薬の両方が確認の後に変わっても見える（#546 で、項目の名前の幅・長い主訴・予診の枠の余白を詰めて直した。血圧の行の下端 y=644 → 602。#1259 の予診の札の形に合わせ直した後は 600。面の下端 y=604）。本日の血圧を見ないまま診察・処方する危険は、この行と V-04 で扱う。
- まだ確かめていないこと：
  - 同時の試験は、遷移を本物の API でなく管理用の接続で入れている（順番を固定するため）。問診の確かめ・取り除き・移し・取消・結び付け直しが遷移と同時に来る場合は試験がない。
  - この申告の行があるときの、処方の下書きの2行目の見え方は、試験にしていない。1366×768 でも面を送って読む約束にした（`experience-design.md` 7節の V-03）。申告の行がなければ、最初の2行が面の中に見える（#821。氏名が短く、写した下書きでなく、1行目が投与総量の要る薬・時点ごとの量・長い量や用法の名前の薬でないとき。写した下書きと時点ごとの量では、1366×768 で2行目が面の外になる（PR #1571 の臨床安全の実測。試験なし）。通し試験 `web/e2e/prescription-panel-layout.e2e.ts`「#821 V-03・P-14・HZ-408：1366×768 …」）。
- 関わる危険事象：HZ-408。

### HZ-612 確かめた後に変わった内容を「確かめ済み」と読む

- 起こりうること：看護師が確認済みにした後に、書き写しの直し・添付・取り除きがあったのに、医師が「確認済み」と読む。
- 害：確かめていない申告で判断する。
- 対策：3.5・5.7・`expectedChangeNumber`。変更ありは `changed-after-confirmation`。確かめた時点の版・値はサーバーが決める（`confirmedEntryVersionNumber`・`confirmedStandardAnswers`。7.2）。確かめた後の入力には直した理由を求める（HZ-622）。
- 対策（項目の名前。17.19 の6の7。S1）：確かめた後に保存し直した版で、値が同じでも項目の名前が違う答えは、変わった項目に数え、前後の名前と値を並べて出す。「変わっていません」「同じ」に数えない。言い方だけの直しか、意味の違う変更かは画面で見分けず、確かめる職員が紙と見比べて決める。
- 確かめている試験：問診状態 `QI08_a_nurse_confirmation_…`（後の入力・添付・取り除きで `changed-after-confirmation`）・`QI11_two_entries_with_the_same_expected_change_number_…`・`QI11_an_unlink_and_an_entry_sent_together_never_leave_an_entry_written_after_the_unlink`。問診確かめ `QI29_a_the_confirmed_entry_version_is_the_one_at_the_confirmation_not_the_latest_and_null_for_an_image_only_confirmation`・`QI29_a_after_relinking_the_version_saved_under_the_previous_link_is_the_confirmed_entry_version`・`QI29_c_…`・`QI29_c_an_unconfirmed_questionnaire_has_only_the_state_and_every_other_confirmation_field_null`。問診確かめ実装 `QI29_confirmation_fields_follow_the_confirmed_version_and_the_history_lists_display_kinds_and_confirmations_separately`。問診順番 `QI21_…`（操作ごとに、確かめの状態が模型どおり）。
- 画面で確かめている試験：問診確かめ窓「V-QI-03・HZ-612…」の各試験（どこにも「確認済み」とだけは出さない、履歴を読めないときに「変わっていない」と読ませない）。
- 項目の名前で確かめている試験：問診項目名前「V-QS-11（S1。HZ-612 の型）…」の各試験（名前だけ・名前と値・値だけ・元に戻した、の7つの場合 × 画面Q の表・医師の［問診票を見る］の表・確認済みにする窓。表は全部の行と「ほか N項目」の数を比べる）・「主な防御（確かめた内容と今の内容の違いを…省かない。HZ-612）…」（種 546・5469・54610。画面Q の表だけ）、通し（問診項目）「V-QS-11 の (a)（S1…）…」（3つの場所）。PR #1238 の記録では、名前の違いを数えない形に壊すと15件が落ちた。
- まだ確かめていないこと：読みの組み合わせで、確かめの状態と版がずれて出る経路は HZ-623。白黒の画面での3状態の見分け。
- 関わる危険事象：HZ-626（名前を変えただけで、まだ保存し直していない問診は、確認の状態が「確認済み」のまま）。

### HZ-613 確かめた職員が書き写し・取り除き・移しもしていて、確かめの独立性が低いことを医師が読めない

- 起こりうること：書き写した看護師が自分で確かめる。PR #904 の臨床安全のレビュー R1。
- 害：書き写しの誤りを、同じ人の目で見逃す。
- 対策：止めずに「書き写しと同じ職員」の印で見せる（17.6）。印はサーバーが決める `confirmedEntryEnteredBy`・`confirmedByAlsoChanged`（5.7・7.2）。
- 確かめている試験：問診確かめ `QI29_b_also_changed_is_true_when_the_confirming_nurse_herself_corrected_removed_or_transferred_in_the_range`・`QI29_b_also_changed_is_false_when_another_staff_made_the_changes_or_the_nurse_only_attached_a_file`・`QI29_b_the_range_starts_after_the_previous_confirmation_or_the_current_link_and_same_number_confirmations_do_not_empty_it`・`QI29_f_every_staff_field_is_staff_id_and_display_name_of_the_staff_who_did_it`。
- 画面で確かめている試験：問診確かめ窓「V-QI-09・HZ-613…」の各試験（窓・確認の状態の印）、通し（問診）「QI-20…」（別の職員なら印が出ない）。本人かどうかは、表示名でなく `staffId` で比べる（問診画面API `The_session_carries_the_staff_id_…`）。
- まだ確かめていないこと：なし（この行の対策の範囲で）。

### HZ-614 「アレルギーなし」の申告を記録と取り違える・申告で記録が変わる

- 起こりうること：処方の面で申告の「なし」を読み、台帳の「未確認」を問い直さずに処方する（HZ-401 の型）。問診の入力・確かめで、アレルギー・服薬の台帳が書き換わる。
- 害：アレルギーのある薬を処方する。台帳が患者の申告だけで変わる。
- 対策：3.6・14節（申告と台帳を分け、問診の側から Patients の書き込みの口を呼ばない）。処方の面の申告の行は、「なし」を確認の状態にかかわらず出さない（17.9）。「なし」に薬の名前などの詳細が付いた答えは、画面が保存を止め、画面を通さずに入っていたら中身ごと出す（17.18）。
- 確かめている試験：問診状態 `QI12_entering_and_confirming_allergies_yes_and_medications_yes_does_not_change_the_patients_allergy_or_medication_records`・`QI12_the_reception_questionnaire_code_does_not_reference_the_patients_write_entrances`。問診確かめ `QI29_c_…`（確かめた時点の「あり」を今の「なし」と別に返す）。
- 画面で確かめている試験：問診診察「V-QI-04・HZ-614：処方の面の申告の行を出す条件（17.9 の表の行ごと）」（今の申告が「なし」のときは出さない。「あり」「分からない」から変わったときだけ前の値つきで出す。台帳の文は変わらない）、問診面「選んだ項目だけを送り…アレルギーの台帳には書かない（REQ-102 の5）」、問診見直「HZ-614（コード M1・臨床安全 M1）…」の2件（止める守り・隠さない守りを外すと、それぞれ落ちる）。
- まだ確かめていないこと：なし（この行の対策の範囲で）。
- 関わる危険事象：HZ-401。

### HZ-615 壊れた・細工したファイルで ZERO が止まる・記録が変わる・一時ファイルが残る・ブラウザで別の物として動く

- 起こりうること：スキャナの出力や外から持ち込んだファイルが壊れている・細工されている。
- 害：受付が止まる。位置の情報などが残る。ブラウザで画像以外として動く。
- 対策：3.3・6.3・7.3（受ける形式を JPEG・PNG に限り、構造を検査して付帯情報を落とし、一時ファイルを使わず、配信の見出しを固定する。検査の部品は参照を許した型だけに限る）。
- 確かめている試験：問診画像 `QI04_…`（3本。受け入れない形式・構造の誤ったファイル（PDF・GIF・HEIC・途中で切れた JPEG・終わりの後のバイト列・画素の上限超えなど）を、決めた状態と符号で拒み問診と受付が変わらない、5 MiB 超は長さの見出しの有無にかかわらず 413 で何も書かない、上限ちょうどは受け入れ11枚目は 409）・`QI06_…`（3本。EXIF・XMP・ICC などを落とし、向きだけの最小の APP1 を残す）・`QI07_the_image_upload_entrance_does_not_use_IFormFile_ReadFormAsync_or_EnableBuffering_and_has_a_request_size_limit`・`QI15_served_images_carry_fixed_headers_the_stored_media_type_regardless_of_accept_and_no_patient_data_in_the_file_name`。問診部品 `QI14_…`（3本）・`QI27_…`（3本。種を固定した変異と名前を付けた細工した入力で、時間と記憶の上限の中で 422 か落とした画像で終わる）。
- まだ確かめていないこと：`exiftool` などの外の道具での確かめ（設計メモ 12.2）。QI-27 の変異：長さ 0 の PNG の区画で位置を進めない形に壊すと 問診部品 `QI27_named_crafted_inputs_…`（`png-10001-chunks`） が落ちることを、画面の PR で確かめた。

### HZ-616 構造は正しいが画素の壊れた画像が受け入れられ、医師が読めない

- 起こりうること：構造の検査は通るが、画素が壊れていて読めない画像が残る。
- 害：申告を読めない。
- 対策：添付の直後の表示で職員が見る（14節）。**残る危険**（復号しないため）。
- 確かめている試験：なし（12.2 の手での確かめ）。
- まだ確かめていないこと：実際に壊れた画素の画像を、ブラウザで開いて読めないと分かること（画面は、読み込めない画像を「見た」に数えない。問診確かめ窓「HZ-604：読み込めなかった画像は…」）。

### HZ-617 1つの受付に問診が2つあり、どれが本人か分からない

- 起こりうること：同じ受付に2つの問診が作られる・結び付く。
- 害：どちらの申告が本人か分からない。
- 対策：6.2・6.7 の受付のロックの下の確かめ。
- 確かめている試験：問診状態 `QI09_a_second_questionnaire_on_one_encounter_is_409_and_two_concurrent_creations_end_with_one`。問診DB `QI05_a_confirmation_of_an_unlinked_link_and_a_second_link_without_unlinking_the_first_are_refused`。
- まだ確かめていないこと：なし（この行の対策の範囲で）。

### HZ-618 生きている問診のある受付を取り消し、問診が宙に浮く

- 起こりうること：問診が結び付いたまま受付を取り消す。
- 害：問診がどの受付にも見えず、申告が漏れる。
- 対策：6.8（生きている問診のある受付の取消を拒み、取り消した受付には新しい問診を作らない）。
- 確かめている試験：問診状態 `QI09_an_encounter_with_a_live_questionnaire_cannot_be_cancelled_until_the_questionnaire_is_unlinked_and_a_cancelled_one_takes_no_new_questionnaire`。
- まだ確かめていないこと：なし（この行の対策の範囲で）。

### HZ-619 取り込みで、問診・画像が別の患者・細工した画像で入る

- 起こりうること：書き出しのファイルが壊れている・書き換えられていて、取り込みで問診の結び付けの患者が受付の患者と違う、取消・確かめの行が別の結び付けを指す、画像のバイト列がハッシュと違う。
- 害：別人の申告が付いた状態で復元される。
- 対策：11節（`tenant-export.md` 24節）。結び付けの患者が受付の患者と違えば、何かを書く前に `reference.patient_mismatch` で全体を拒む（DB の複合の外部キーでも止まるが、運用者に拒んだ行が分かるよう規則の符号で拒む。PR #933 のコードレビュー M1）。取消・確かめの行は、指す結び付けと受付・患者がそろい、確かめの番号がその問診の最後の変更の番号以下であることを確かめる。
- 確かめている試験：問診出入 `QI19_a_tampered_export_is_refused_whole_without_writing_anything`（細工ごとに、全体を拒み何も書かず、拒んだ規則の符号が期待のもの。q-c の結び付けの患者の書き換えは `reference.patient_mismatch` だけを期待する。PR #933 で、アプリの確かめを外すと外部キーの拒否（23503）になって落ちることを確かめた）・`QI19_relinked_removed_and_changed_after_confirmation_…`。問診出入実装 `Questionnaires_with_images_confirmations_transfers_and_unlinks_round_trip_and_a_changed_image_file_is_refused`。
- まだ確かめていないこと：取り込みは、確かめの後の版に直した理由があるかを確かめない（形だけを確かめる。`tenant-export.md` 24節）。

### HZ-620 取り除きの理由を変えた送り直しが、前の理由のまま成功に見える

- 起こりうること：医事職員が画像を「読めない」で取り除き、応答が届かなかった。見直して別の患者の問診票だと気づき、「別の患者のもの」を選び直して、画面が同じ `requestId` のまま送る。サーバーが職員と `requestId` だけを比べると 200 を返し、DB には `unreadable` が残る。PR #933 の臨床安全のレビュー M2。
- 害：職員は「別の患者のもの」で取り除けたと受け取るが、画像は前の患者の照合で配信され続け、移す先を待つ一覧にも出ない（HZ-606 の対策が効かない）。
- 対策：同じ職員・同じ `requestId` の送り直しでも、`reasonKind`・`reason`・`disposition` と `expectedChangeNumber + 1` を取り除きの行と比べ、違えば 409 `request-id-reused` で何も書かない（6.6。取消の送り直し 6.7 の3 と同じ形）。
- 確かめている試験：問診状態 `QI10_resending_create_attach_entry_confirm_and_removal_with_the_same_requestId_returns_200_with_one_row_and_a_changed_body_is_409`（同じ `requestId` で、理由の種類を `wrong_patient`（扱いつき）・`other`（文つき）に変えたもの、期待の番号を変えたものがそれぞれ 409 `request-id-reused`、取り除きの行は `unreadable` のまま扱いなし、番号は取り除きの番号のまま）。PR #933 で、中身の比べを外すと落ちることを確かめた。
- 画面で確かめている試験：問診面「HZ-620：取り除きの応答が届かない間は、理由を選び直せない…」。
- まだ確かめていないこと：なし（この行の対策の範囲で）。

### HZ-621 過去の受付の問診を、開く理由なしに読み、閲覧の記録が残らない

- 起こりうること：問診の読みの口（受付ごとの読み・自動の読み直し・履歴・患者ごとの一覧・画像の中身）が、患者を開く口の「開く理由」の決まり（REQ-702 の3）を通らない。開く理由を求める設定の医療機関で、過去の受付の問診を理由なしに読め、`patient.viewed_without_appointment` も残らない。PR #933 のセキュリティのレビュー M1。
- 害：今日の受診のない患者の申告を、理由の記録なしに読める。漏れの調べで辿れない。
- 対策：5つの口を `IPatientAccessAudit.OpenAsync` に通す（6.9）。「今日の受付」は、読む問診の受付（患者ごとの一覧は、その患者の今日の受付があるか）で決める。理由が要るのになければ 403 `access-reason-required` で中身を返さず拒否を記録し、理由の符号が誤りなら 400。画像の中身は、閲覧の記録に加えて `questionnaire.image_viewed` を残す。
- 確かめている試験：問診理由 `REQ702_with_the_reason_setting_every_questionnaire_read_of_a_past_encounter_is_403_without_content_and_200_with_a_reason`（5つの口のそれぞれで、理由なしは 403・中身（入力の文・画像の ID・バイト列）が本文にない・拒否が1件増え閲覧の記録が増えない、誤った理由は 400、理由つきは 200・`patient.viewed_without_appointment` が1件増え `patient.viewed` は増えない、画像はバイト列が同じで `questionnaire.image_viewed` も1件増える）・`REQ702_3_with_the_default_setting_a_past_encounter_read_is_viewed_without_appointment_and_a_today_read_is_patient_viewed`（既定の設定で、過去の受付の読みは `patient.viewed_without_appointment`、今日の受付の読み・一覧・履歴は `patient.viewed` で3件）。PR #933 で、`OpenAsync` を通さず閲覧だけを残す形に壊すと、2本とも落ちることを確かめた。
- 画面で確かめている試験：問診面「REQ-702・HZ-621…：開く理由を求める設定」の各試験（選んだ理由を、読み・画像・履歴・60秒ごとの読み直しのすべてに付ける。どの読みが 403 `access-reason-required` になっても申告・画像を消し、読み直しを止める）。
- まだ確かめていないこと：なし（この行の対策の範囲で）。

### HZ-622 確認済みの問診を、直した理由なしに直す

- 起こりうること：看護師が確認済みにした後に、医事職員が書き写しを直し、アレルギーを「あり」から「なし」に変える。理由を送らずに保存できると、書き写しの誤りの直しか、患者の申告の取り下げかが記録から分からない。PR #933 の臨床安全のレビュー M1。
- 害：医師が「未確認（変更あり）」の前後の値を見ても、変わった訳が分からない。確認済みの内容を訂正した理由が残らず、電子保存の真正性を欠く。
- 対策：今の結び付けに確かめの行がある問診への入力は、直した理由（1〜200文字）を求め、なければ 400 `correction-reason-required` で何も書かない（6.4 の5、16節の9の1）。受付と問診の状態の行をロックした下で数えるので、確かめと入力が同時に来ても、確かめの後の入力が理由なしで通らない。結び付け直した後は今の結び付けに確かめがないので、理由は要らない。
- 確かめている試験：問診状態 `QI08_a_nurse_confirmation_…`（確かめの後の理由なしの入力が 400 `correction-reason-required`、指紋・番号・状態が変わらない、理由つきなら通り理由が残る）・`QI08_a_correction_reason_is_required_only_while_the_current_link_has_a_confirmation_and_not_after_relinking`（確かめの前は理由なしで通る、確かめの後は理由なし・空白だけ・201文字が 400 で指紋が変わらない、理由つきは通り履歴の最後の版に理由がある、結び付け直した後は理由なしで通り理由が残らない、確かめ直すとまた 400）。問診順番 `QI21_…`（確かめの後の理由なしの入力が 400 で番号が進まない）。PR #933 で、理由の確かめを外すと、QI-08 の2本と QI-21 の種 5463・54621 が落ちることを確かめた（種 546 は落ちなかった。その列では確かめの後の入力が起きないとみられるが、列を読んで確かめてはいない）。
- 画面で確かめている試験：問診面「HZ-622：確認済みの問診を直すときは、直す理由を入れるまで保存できず…」。
- まだ確かめていないこと：取り込みは、確かめの後の版に理由があるかを確かめない（HZ-619）。確かめと入力が同時に来たときの同時の試験はない（ロックの順で守る）。

### HZ-623 受付ごとの読みで、確かめの状態と版が別々の時点で読まれ、確かめていない版が「確認済み」で出る

- 起こりうること：受付ごとの読み（`QuestionnaireViews.BuildAsync`）は、今の変更の番号と、変更・版・答え・画像・確かめを READ COMMITTED の別々の文で読む。番号を読んだ直後に入力の保存がコミットされると、`confirmation.state` が `confirmed` のまま、`entry` に確かめていない新しい版（例：アレルギー「なし」）が出る。PR #933 の臨床安全のレビューの推奨 R1。
- 害：60秒後の読み直しで直るが、その間、医師の面に確かめていない内容が「確認済み」で出る（HZ-612 の型）。
- 対策：最初に読んだ変更の番号までに終わった行（変更・版・画像・取り除き・確かめ）だけで、読みと履歴を組み立てる（`QuestionnaireViews.AsOf`。画面の PR）。後から入った行は、次の読みで出る。
- 確かめている試験：問診画面API `Rows_committed_after_the_change_number_was_read_do_not_appear_in_the_same_read`（行の選び方だけ。版を絞らない形に壊すと落ちる）。読んでいる途中に書き込みをコミットさせる試験は、問診同時 `HZ623_an_entry_committed_in_the_middle_of_the_encounter_read_does_not_appear_as_confirmed`（受付ごとの読みの途中で、確認済みの問診のアレルギーを直す。その読みは直す前の番号・「確認済み」・版・「あり」のままで、次の読みで番号・状態・版・「なし」がそろって新しくなる）・`HZ623_an_image_committed_in_the_middle_of_the_history_read_does_not_appear_in_that_history`（履歴の読みの途中で画像を添付する。その履歴の番号・変更の列・画像に出ない）。#546 の試験の PR で、`BuildAsync` と履歴の `AsOf` を外すと2件とも落ちることを確かめた。
- 読みの途中に取消・別の患者への結び付け直し・入力が確定する場合は、HZ-605 の「読みの途中の結び付け直し」の3つの試験（自動の読み直しの口を含む）。
- まだ確かめていないこと：読みの途中に確かめ・取り除きがコミットされる場合。

### HZ-624 1つの版に同じ標準の種類の答えが2つ入り、確かめた時点の値の片方だけが出る

- 起こりうること：使わなくした「アレルギー」の項目の答えを持ち越したまま、新しい「アレルギー」の項目にも答えると、1つの版に同じ標準の種類の答えが2つ入る。`confirmedStandardAnswers` は表示の順で最初の1つだけを返す。PR #933 の臨床安全のレビューの推奨 R2。
- 害：片方が「あり」でも「なし」だけが出うる。
- 対策：同じ標準の種類の答えを1つの版に2つ入れることを 400 `questionnaire-answer-invalid` にする（画面の PR）。画面は「「○○」の答えが2つあります。片方を消すと保存できます。」と書き、保存を押せなくする。
- 対策（項目の設定。17.19 の3・5）：同じ種類の項目を2つ作らせない。［標準の4つの項目を足す］は項目が1つもないときだけ出し、使わない標準の項目は、同じ項目を使うに戻す。同じ種類が2つあるときは、使う項目がある限り、使わない行に操作を置かない。
- 確かめている試験：問診画面API `An_answer_of_only_spaces_and_two_answers_of_the_same_standard_kind_are_refused_and_nothing_is_written`、問診面実装「HZ-624（6.4）…」。
- 項目の設定で確かめている試験：問診項目設定「V-QS-8…」（0件のときだけ出る。「主訴」だけが使わない・読み込めないときは出ない）、「同じ標準の種類の項目が2つ：使うものを上に出し、使わないものには操作を置かない（HZ-624）」、「%s が使わない：…」（`PUT` で同じ項目を戻す）、「標準の種類（%s）の行がない：…」（1つだけ足す）、「標準の項目を戻す・足すが 409 questionnaire-item-conflict：…」（使うに戻す側だけ）。
- まだ確かめていないこと：取り込みは、版の中の種類の重なりを確かめない（PR #933 より前に作られた書き出しは、架空のデータだけ）。
- 同じ種類の項目が2つとも使わないとき：問診後続「HZ-624：同じ標準の種類の2行が両方「使わない」なら…」（どちらにも［使うに戻す］を出し、片方を戻すと、もう片方の操作が消える）。
- 関わる危険事象：HZ-610・HZ-401。

### HZ-625 触っていない欄を古い内容のまま保存し、別の職員が直した申告を黙って前に戻す

- 起こりうること：医事職員が主訴だけを直している間に、看護師がアレルギーの申告を「なし」から「あり」に直す。保存は1つの版に全部の答えを入れるので、画面が変更の番号だけを最新にし、触っていないアレルギーの欄を古い「なし」のまま送ると、サーバーは正しい続きの版として受け付ける。
- 害：直されたアレルギーの申告が、誰も気づかないまま「なし」に戻る。医師は、直したはずの看護師の確認も含めて信じ、処方を判断する。
- 対策：画面は、職員が触った欄だけを書きかけとして持つ。別の職員の変更の後に読み直したら、触っていない欄は最新の内容に替え、触った欄には「今保存されている内容」を添える。変更の番号は、欄を替えるのと同じ更新で進め、番号だけを先に進めない。読み直すまでは古い番号で送り、サーバーの 409 `questionnaire-changed` に止めさせる（`questionnaire-intake.md` 17.17 の 3-B、`ui-guidelines.md` UI-6-7）。保存は届いたが応答がなかったときに、保存し終えた答えが書きかけとして残らないよう、読み直した内容と同じになった欄は触っていない扱いに戻す（17.18。PR #1125 のコード M2）。**残る危険**：画面を通さず、最新の番号と古い答えを送る要求は、サーバーでは見分けられない。触った欄について、職員が「今保存されている内容」を読まずに保存する。
- 対策（項目の一覧の読み直し。17.19 の6の3〜6）：人の操作の読み直しと保存の後では、項目の一覧と問診を同じ更新で当て、60秒ごとの読み直しでは一覧を読まない。書きかけの欄は、初めて入れたときの項目の名前を持ち続ける。書きかけを外すとき（保存の応答が届かなかった場合を含む）は、先に名前を比べて知らせる。
- 確かめている試験：問診読直「3-B：主訴だけを書きかけた間に、別の職員がアレルギーの申告を直しても、古い申告で上書きしない…」の各試験（保存の 409 の後、60秒ごとの読み直しの後、［読み直す］を押さずに保存した後。送る本文のアレルギーが最新か）・「主な防御（別の職員が直した申告を黙って戻さない。HZ-625）：入力・別の職員の直し・60秒の経過・［読み直す］・保存・応答の届かない保存の順番を乱数で入れ替えても…」（種 546・5462・54602）。触っていない欄を古いまま、番号だけを進める形に壊すと、この11件が落ちる。読み直した内容と同じになった欄を「触った欄」のまま残す形に壊すと、乱数の試験の種 546・54602 が落ちる（種 5462 は落ちない）。問診見直「HZ-625（コード M2）…」（応答がない保存 → 読み直し → 看護師の直し → 主訴だけの保存。外さない形に壊すと落ちる）。
- 項目の一覧の読み直しで確かめている試験：問診項目書きかけ「V-QS-12（S2。HZ-625 と同じ…）…」の各試験（うち「(c) 別の職員の保存で 409 → 読み直し → 保存…」は、別の職員の主訴を残し、読み直した番号で送る。「60秒ごとの読み直しでは項目の一覧を読まず…」）、「V-QS-6…」のうち「(d) 保存の応答が届かず…書きかけを外すときに、比べずに終わらせない」、「主な防御（書いた答えの問いが、黙って別の問いに入れ替わらない）…」（種 546・5463・54603）。
- まだ確かめていないこと：同じ形の画面（予診・記録・処方など、版の番号で同時の変更を止め、欄の全部を送る画面）を、同じ見方で洗い出すこと。
- 一覧と問診の片方だけが先に届いた間：問診後続「［読み直す］の後、先に%sだけが届いた間は…」の2件（欄の名前も答えも変わらず、両方がそろってから替わる）。
- 関わる危険事象：HZ-612・HZ-408・HZ-626・HZ-630。

### HZ-626 問診の項目の名前を違う意味に変え、前の問いへの答えを新しい問いへの答えと読む

- 起こりうること：管理者が項目「たばこ」を「お酒」に変える。「たばこ」への「なし」が、次の道で「お酒：なし」になる。(1) 確認済みの後に、別の職員が主訴だけを直して保存し、名前だけが変わった答えが「変わっていません」に数えられる。(2) 書きかけの間に項目の一覧を読み直し、選んだ答えの問いの名前だけが入れ替わる。(3) 開いたままの画面で、前の名前を見て入れた答えが、新しい名前で保存される。設計の候補 QS-a。
- 害：聞いていない問いへの「なし」を、看護師が確認済みにし、医師が申告として判断に使う。
- 対策：画面QS は、名前を変えるときに何が起きるかを出し、「聞くことは同じで、言い方だけを直す」にチェックを入れるまで保存させない。名前を書き換え直すとチェックを外す（17.19 の3・4）。画面Q は、欄の下に「書き写したときの名前」「入力したときの名前」を出し、保存の後に、違う名前で残った答えを項目ごとに知らせる（17.19 の6の1・5・6。S2）。確かめた後の名前の違いは変わった項目に数える（同 7。S1。HZ-612）。
- 確かめている試験（名前を変えるとき）：問診項目設定「V-QS-2（見え方は通し試験）・QS-a：…」の3件、「409（別の人が先に変えた）：…」（チェックが外れる）、通し（問診項目）「V-QS-2（1366×660…）…」（40文字から40文字で、3文・チェック・［保存する］が見える）、問診項目実装「V-QS-9（コードと動作確認の M1）…」の8件（結果が分からず読み直しもできない間に直した名前・並び順・状態が、前に押した内容の完了で消えない）。
- 確かめている試験（道ごと）：(1) HZ-612 の欄の「V-QS-11…」と乱数の試験。(2) 問診項目書きかけ「V-QS-12…」の各試験と「主な防御（書いた答えの問いが、黙って別の問いに入れ替わらない）…」、通し（問診項目）「V-QS-12 の (a)…」・「V-QS-13（1366×660）…」（面を下まで送ったままでも、注意の全文と保存のボタンが見える）。(3) 問診項目書きかけ「V-QS-6：保存の後に、答えごとに名前を比べて知らせる」の各試験（書きかけの欄・触っていない欄・読み直しの失敗・応答が届かない・名前が変わらない・別の問診に替わった）。欄の下の前の名前は、同「6の1・2…」のうち「名前が変わった項目：…」、通し（問診項目）「V-QS-3：…」（画面Q・［問診票を見る］・履歴の第1版と第2版）。PR #1238 の記録では、保存の後に名前を比べない形に壊すと15件、入力したときの名前を今の名前に替える形に壊すと2件が落ちた。
- **残る危険**：
  - 管理者が文を読まずにチェックを入れる。職員が注意を読まずに保存・確認する。
  - (3) は保存した後にしか気づけない。読み直す前に画面を離れると、知らせが出ない。サーバーで断る案は #1222 の (c)。
  - まだ一度も確認済みにしていない問診では、保存した後、前の名前は履歴にしか残らない。
- 関わる危険事象：HZ-612・HZ-625。

### HZ-627 標準の「アレルギー」「服用中の薬」の名前を変える・使わないにする

- 起こりうること：標準の「アレルギー」の名前を「花粉症」に変える。診察画面と処方の面は名前を見ずに標準の種類で出すので、花粉症への「なし」が「アレルギー（申告） なし」と出て、処方の面では申告の行が消える。使わないにすると、どの患者も「未入力」になり、印が読まれなくなる（HZ-610）。設計の候補 QS-b。
- 害：聞いていないアレルギーを「なし」と読み、アレルギーのある薬を処方する。
- 対策：画面QS は、標準の4つに名前の欄を出さず、この2つには使わないにする操作も置かない。API か取り込みで別の名前・使わないになっていたら、その間の答えの扱いを書き、次に進む操作を1つだけ出す。両方が重なれば名前を先に戻させ、違う名前のまま使うに戻す道を作らない（17.19 の3・5）。項目の書き込みは、設定を変える権限のある職員だけ（サーバー）。違う名前の間に確かめられた答えは、標準の名前で保存し直すと「名前が変わった」と出る（HZ-612）。
- 確かめている試験：問診項目設定「V-QS-7（QS-b）：標準の4つの項目は名前を変えられず…」の各試験（ふつう・使わない・別の名前・その両方・行がない・直している間に別の名前になり 409）、問診項目実装「行の操作（［使うに戻す］［標準の名前に戻す］）が 409・結果不明のとき、読み直した今の行だけで伝える」の4件、問診項目名前「…(a) 標準の項目が違う名前の間に確かめられ、標準の名前に戻された（QS-b…）」（3つの場所）、通し（問診項目）「V-QS-7（1366×768。見え方…）…」（状態の文と操作が右の端で切れない）、問診項目権限 `VQS10_the_four_professions_other_than_the_administrator_are_refused_by_all_three_item_writes_and_nothing_is_written`（4職種 × 3つの口が 403 で、DB の指紋が変わらない）。PR #1238 の記録では、別の名前のまま使うに戻せる形に壊すと5件、別の名前になっても直す欄を続ける形に壊すと1件が落ちた。
- **残る危険**：API は、管理者の権限があれば、標準の項目の名前の変更・使わないにする・別の名前での作成を受け付ける。「アレルギー」を「花粉症」・使わないにする要求が管理者では 200 になることを、問診項目権限の同じ試験が確かめている。画面を通さない変更は止まらない（#1222 の (a)。本番前）。違う名前の間に書き写し、その後に保存し直していない答えは、診察画面に「アレルギー（申告）」とだけ出て、名前が違ったことが出ない。
- 関わる危険事象：HZ-610・HZ-612・HZ-614。

### HZ-628 「食べ物のアレルギー」などの項目を足し、申告を標準の項目でなくそこへ書き写す

- 起こりうること：管理者が「食べ物のアレルギー」「飲んでいる薬」のような項目を足す。医事職員は紙の申告をそこへ書き写し、標準の項目は「未入力」のまま残る。設計の候補 QS-c。
- 害：足した項目の答えは処方の面に出ない。医師が、患者の書いたアレルギー・薬の申告に気づかずに処方する。
- 対策：「項目を足す」の札に、アレルギーと服用中の薬は標準の項目に書き写すことと、足した項目の答えが処方の画面に出ないことを、いつも出す。名前に「アレルギー」か「薬」が入ると、欄のすぐ下にも出す。足す欄に入れたときは、2つの文までが見えるように送る（送らないと、1366×768 では2つとも画面の外に出たまま足せた。PR #1238 の画面の U2）。「薬の飲み忘れ」のように正しい項目もあるので止めない（17.19 の4）。標準の項目の「未入力」の印は残る（HZ-610）。
- 確かめている試験：問診項目設定「V-QS-14（QS-c）：名前に「アレルギー」「薬」があると、標準の項目へ書き写すことを欄の下に出す。止めない」の3件（足す欄と直す欄。「家族の体質」では出ない。足すことは通り、直す欄の［保存する］は押せる。札の文は除いて、欄の下で増えた分だけを数える）、問診項目実装「HZ-628（17.19 の4）：「項目を足す」の札に、アレルギーと薬は標準の項目に書き写すことを、いつも出す」の2件（札の文の全文が、開いた直後・「アレルギー」のない名前・ある名前・欄の誤り・足した後・ほかの項目を直している間と、医療機関の項目が1つもないときに出ている）・「V-QS-14・HZ-628（画面の U2）…」の1件（送るきっかけ）、通し（問診項目）「V-QS-14（1366×768…）…」「V-QS-14（1366×660…）…」（「食べ物のアレルギー」と打った時点で、2つの文と［項目を足す］の全部が見える）。
- **残る危険**：「かぶれるもの」のような言い方は見分けない。文を読まずに足せる。
- 関わる危険事象：HZ-610。

### HZ-629 同じ名前の項目が2つ並び、片方だけに書き写す

- 起こりうること：管理者が、すでにある名前の項目を足す・同じ名前に変える。見えない文字や全角と半角だけが違い、同じに見える名前も含む。書き写しの画面に同じ名前の欄が2つ並び、職員は片方だけに書く。設計の候補 QS-d。
- 害：もう片方を見た職員・医師が、書かれている申告を「未入力」と読む。
- 対策：画面QS で、使わない項目と標準の4つの名前も含めて比べ、同じなら断る。前後の空白・見えない文字を除き、全角と半角をそろえて比べる。見えない文字の入った名前は、それだけで断る（17.19 の3・5）。書き写しの画面にいつもある欄の「自由記述」と同じ名前も断る。足す要求の送り直しは、同じ符号で二重に足さない。
- 確かめている試験：問診項目設定「入力が不正（17.19 の3・5。QS-d）：送らずに、理由を欄に出す」の各試験（空白・全角と半角・使わない項目・標準の項目・見えない文字・直すとき）、「直すときの見えない文字…」の2件（前から見えない文字のある項目の横に、見た目が同じ名前を足させない）、「V-QS-9…」のうち「足す」の4件（2度押し・届いていた・届いていない・遅れて届いた）、通し（問診項目）「V-QS-9（足す送り直しだけ…）…」。
- 「自由記述」と同じ名前：問診後続「HZ-629：書き写しの画面にいつもある欄…」の3件。
- **残る危険**：API は同じ名前と見えない文字を受け付ける（#1222 の (b)）。画面は読んだ一覧と比べるので、一覧を読んだ後に別の管理者が同じ名前を足すと、止まらない（この場合の試験もない）。似た名前と、英字の大文字・小文字だけの違いは断らない。
- 関わる危険事象：HZ-610・HZ-624。

### HZ-630 書いている間に使わない項目になり、書いた申告が黙って落ちる・戻せなくなる

- 起こりうること：医事職員が項目「サプリメント」に「あり、週に3回くらい」と書いている間に、管理者がその項目を使わないにする。保存は 400 で断られ、項目の一覧を読み直すと欄がなくなり、書いた答えが送る内容から落ちる。または、使わない項目に残っている答えを「未入力に戻す」にして保存し、入れ直せなくなる。設計の候補 QS-e。
- 害：患者の申告が、誰も気づかないまま問診から抜ける。
- 対策：使わない項目になった書きかけは、読める形で残し、自由記述に書くよう案内する。［この入力を捨てる］を押すまで保存を止め、画面を離れる前にも確かめる。保存済みの答えのある欄は残し、「今は使わない項目です。未入力に戻して保存すると、入れ直せません。」と出す（17.19 の6の2〜4）。画面を開いた後に足された項目の答えが60秒ごとの読み直しで届いたときは、使わない項目と決めつけず、［読み直す］を頼む（使う項目を未入力に戻させない。PR #1238 の臨床安全 R1）。問診ごと替わった（結び付け直した）ときは、問診を結び付けた後に項目の一覧も読み直す。60秒ごとの読み直しで届いて使う項目か分からない間は、「開いた後に書き写された」と言わず、入れ直せないおそれを書く（PR #1265 のコード M1）。
- 確かめている試験：問診項目書きかけ「V-QS-5（保存・読み直しの道。QS-e）：…」の3件（400・［読み直す］・409 の後。送る本文に使わない項目が入らず、主訴は入る）、「V-QS-12…」のうち「(b) 別の書きかけの項目が使わないになって保存が 400…」、「6の1・2…」のうち「使わない項目の答えの欄：残り、未入力に戻すと入れ直せないことを書く…」、問診項目実装「画面Q（17.19 の6）：使わない項目になった入力の、離れる前の確かめと名前」の2件、通し（問診項目）「V-QS-12 の (a)…・V-QS-5（保存の道だけ）…」（断られた保存が何も残さない）・「V-QS-4：…」（答えが画面Q と［問診票を見る］に残る。別の患者の新しい問診には欄が出ない）。
- 開いた後に足された項目：問診後続「画面を開いた後に足された使う項目の答えが…」と、対になる「一覧を読んだときから答えがあった、使わない項目には…」。
- 問診が替わった・断られた後：問診後続「HZ-630（PR #1265 のコード M1・画面 U1・動作確認 M1）…」の7件（結び付けた直後、その後に項目の一覧だけ読めない、60秒ごとの読み直しで問診が現れた・別の問診に替わった、確認済みにする窓の 409 の後と開くときの読み直し、添付の 409 の後）。
- **残る危険**：職員が、自由記述に書き直さずに捨てる。「入れ直せません」の文を読まずに未入力に戻して保存する。
- 関わる危険事象：HZ-625。

---

## 栄養指導の記録の画面（HZ-701〜799。#1126、M3-09b）

`docs/specs/nutrition-records.md` 15.15 の案 (i)〜(p) を、画面を作った #1126 の実装の PR で足した。試験の略号（HZ-104・110・517〜519・530〜532 でも使う）：指導始め＝`web/src/nutritionRecords/nutritionWrite.acceptance.test.tsx`、指導記録＝同 `nutritionRecord.acceptance.test.tsx`、指導読み＝同 `nutritionReading.acceptance.test.tsx`、指導診察＝同 `nutritionExam.acceptance.test.tsx`、指導結果＝同 `nutritionOutcome.test.tsx`（実装の PR のレビューの後に開発担当が足した。どれも偽の API）、指導の通し＝`web/e2e/nutrition-records.e2e.ts`、指導配置＝`web/e2e/nutrition-records-layout.e2e.ts`（本物のサーバー）。サーバーの試験の略号：指導画面API＝`tests/Zero.Api.Tests/Orders/Issue1126NutritionScreenApiTests.cs`、指導書きかけAPI＝同じフォルダの `Issue1126NutritionDraftListsTests.cs`。今ある行（HZ-001・006・007・010・110・515〜519・529〜532）に当たる試験はその行に書き、ここには新しい行だけを置く。

### HZ-701 別の受付の指導として栄養指導の記録を書く

- 起こりうること：同じ患者に受付が2つある日や、別の日の受付に、別の受付の指導として書く。
- 害：指導の日・受付が誤って残り、会計連携にも別の受付の指導として渡る。
- 対策：今日の受付が1つのときだけ自動で決め、2つ以上なら選ぶまで書き始められない（15.4）。見出しの行と確定の窓に受付を出す。その受付の後に出された依頼は選べない。
- 確かめている試験：指導始め「NG-U2・HZ-532 依頼が2件ある患者で…」・「NG-U2・HZ-007 別の日の受付を選ぶと…」、指導の通し「NG-U2（作成・保存・確定で送った値）…」
- まだ確かめていないこと：残る危険：選び誤りはサーバーでは止まらない（同じ患者の受付のため）。

### HZ-702 まとめて書いた記録の時刻が、書き始めた時刻のまま確定する

- 起こりうること：指導の後でまとめて書き、始めた時刻を直し忘れる。
- 害：指導を始めた時刻が誤って残る。
- 対策：欄のそばに書き始めた時刻のままであることを出し、確定の窓にも出す。別の日の受付では欄を空にし、入れるまで確定できない（15.5・15.6）。既定の時刻はサーバーの時刻。
- 確かめている試験：指導記録「NG-U5 …」の2つ、指導の通し「…NG-U5（端末の時計がずれているとき）…」
- まだ確かめていないこと：残る危険：注意を読まずに確定する。

### HZ-703 依頼した医師が、読まずに［読んだ］を押す・押し忘れる

- 起こりうること：記録を開いただけで中身を読まずに［読んだ］を押す。読んだのに押し忘れる。
- 害：読んでいない内容が、読んだことになる。
- 対策：開いただけでは既読にしない。未読の一覧と過去の記録では押せず、今の版の中身を出した表示でだけ押せる。未読は件数で残る（15.8〜15.10）。
- 確かめている試験：指導読み「NG-U9（NV の未読）…」・「NG-U9（NU1）…」・「NG-U9（H の未読・訂正あり）…」、指導診察「NG-U2・HZ-532（依頼が2件・記録が2件）…」・「NG-U1（同じ患者の別の記録）…」（遅れて届いた別の記録でなく、今開いている記録に［読んだ］が付く）
- まだ確かめていないこと：残る危険：長い記録の途中までで押せる（画面は最後まで送ったかを数えない）。

### HZ-704 値の表に出ない検査を、測っていないと読む

- 起こりうること：栄養指導の記録の画面の値の表は検査を先頭の5項目だけ出すので、ほかの項目の結果がないと読む。
- 害：検査の結果を知らずに指導する。
- 対策：表の下に「検査結果をすべて見る（ほか N項目）」の入口を出す（15.2）。
- 確かめている試験：なし（画面の試験は印と値の分だけ）。
- まだ確かめていないこと：「ほか N項目」の数を確かめる試験。残る危険：HbA1c が先頭の5項目に入らない検査会社がある（15.15 の未決1）。

### HZ-705 過去の記録が、記録の種類が増えたために丸ごと読めなくなる

- 起こりうること：栄養指導の記録や、画面が知らない種類の記録が1件あると、時系列の全部を読めなくなる。
- 害：過去の記録・病名・処方を見ずに診療する。
- 対策：栄養指導の記録の行を足し、知らない種類の行は「この画面では出せない記録が N件あります」と件数を出して、ほかの行を出す（15.13）。
- 確かめている試験：指導読み「NG-U14・NG-U7（H。…）…」の組、指導の通し「NG-U14：…」
- まだ確かめていないこと：なし。

### HZ-706 自分の書きかけに気づかず、同じ指導を別の受付に二重に書く

- 起こりうること：前の日の受付に書きかけがあるのに、今日の受付に新しく書く。
- 害：同じ指導が別の日の指導として2つ残り、会計連携にも渡る。
- 対策：受付を決める前に、ほかの受付の自分の書きかけを並べる。依頼の画面のボタンは［書きかけの記録を開く］になる。書きかけを読めなければ書き始めさせない。同僚の書きかけは名前だけ出す（15.3・15.4）。
- 確かめている試験：指導始め「NG-U16…」の組・「NG-U17 …」・「二重に送った…」、指導の通し「NG-U16(1)…」、指導書きかけAPI の NG-23・NG-24／同じ受付への送り直しで記録が2つにならないことは、指導始め「NG-U12（作成。%s）…」の組
- まだ確かめていないこと：残る危険：並びを見ても新しく書ける。別の管理栄養士との二重は名前を出すだけで止めない。患者を開かなければ「依頼なし」の書きかけに気づけない（患者をまたぐ一覧はない。REQ-325）。

### HZ-707 値の表に印が出ないことを、基準範囲の中と読む

- 起こりうること：栄養指導の記録の画面の値の表は、検査会社の印・基準範囲を出さない。印がないので問題のない値と読む。
- 害：外れた値・緊急の印のある値を見落として指導する。
- 対策：表の見出しの下に「基準範囲・検査会社の印は、この表に出していません。」と出す（15.2）。未確認・訂正・取り込めていない訂正の印は、値のますに出す（HZ-529）。
- 確かめている試験：指導記録「NG-U21（検査の値。印ごとと、1つの値に2つ重なる分）…」（値のますの印。最後に、上の文が出ることも確かめている）。
- まだ確かめていないこと：残る危険：文を読まない。緊急の印のある値も、この表では見分けられない。

### HZ-708 書きかけがあるため、誤って確定した記録の訂正・取消に着けない

- 起こりうること：同じ受付に自分の書きかけがあり、確定した記録へ移れない。
- 害：誤った記録が残り、依頼した医師の「未読」と会計連携に残り続ける。
- 対策：「書きかけ」と「確定した記録」のタブに分け、書きかけを残したまま訂正・取消へ進める。過去の記録から来たときは、選んだ記録の札を開く（15.2）。
- 確かめている試験：指導記録「NG-U19（…）…」の組、指導の通し「NG-U19…」
- まだ確かめていないこと：残る危険：タブの件数を見落とす。書き手が不在なら直せない（HZ-531 と同じ）。

## 職員の管理と権限（HZ-801〜899。#84）

`docs/specs/staff-administration.md` 18節の候補 (a)〜(i) のうち、実装A（利用状態と、今ある穴）と実装B（申請と承認）が受け持つものを足し、実装C（職員の登録・未発行・本人確認の方法）、実装D（運用者のコマンド）、実装E（一覧と知らせ）、実装F（安全設定）に合わせて直した。(f) は HZ-527 に書いた。(c)（医師などを無効にした後に残る仕事と、それを片付けるために止めた人を戻して使うこと）は HZ-810（実装G1）。(g) は HZ-806、(h) は HZ-807。候補になかった HZ-808 は PR #1283 のレビューで、HZ-809 は実装Fで足した。画面は実装G1（職員・申請・権限の一覧）で、窓の文と見せ方の対策と試験を HZ-801〜807 に足した。自分のアカウント（帯1から開く、知らせとパスワードの対話）は実装G2で足し、知らせの画面の対策と試験を HZ-803 に足した。安全設定の確かめの画面は実装G3で足し、対策と試験を HZ-809 に足した。画面の試験のファイルは、略さずに `web/src/staff/` の名前（`staffList.acceptance` は `staffList.acceptance.test.tsx`。通し試験の `staff-account` は `web/e2e/staff-account.e2e.ts`）で書く。

「未発行」は、登録されたが、パスワードと2つ目の要素の両方がまだそろったことのない人をいう（同 5.1）。下の「守る変更」は、管理者の職種を付ける・外す、管理者を無効にする・戻す、自分への医師の職種の付与、兼務を許す変更をいう（`staff-administration.md` 4.4節）。「兼務」は、申請した管理者が自分で承認してよいとする医療機関の設定で、既定は許さない。

### HZ-801 退職した職員・乗っ取られた人が、入り続ける

- 起こりうること：辞めた職員のアカウントが残る。端末をなくした・乗っ取られたのに、開いているセッションが使われ続ける。止めたつもりが、進行中のログインやほかの端末のセッションが残る。
- 害：入ってはならない人が患者の情報を読み、別の人の名前で記録・処方を書く。
- 対策：利用停止・無効化で、ログインとその人のすべてのセッションを同時に止める（`staff-administration.md` 4.1・7.3）。要求ごとにも利用状態を見る（二重の守り）。ログインと停止は同じ行をロックするので、どちらが先でも有効なセッションが残らない。止めた人への応答は、いない人と同じにする。停止したまま資格情報を替えられる。書き出しと取り込みを挟んでも、停止・無効のまま残る。画面は、停止を一覧から3手で送れる形にし、無効の人と停止中の人を件数つきの絞り込みで出し、行に最後のログインを出す（実装G1）。
- 確かめている試験：利用ログイン `SA1_a_stopped_user_with_the_right_credentials_gets_the_same_401_as_an_unknown_user_and_no_session`・`SA1_failed_logins_while_suspended_neither_count_nor_lock_nor_record_whom_they_were_for`・`SA2_every_session_of_the_stopped_user_ends_with_the_reason_and_the_next_request_is_401_while_others_stay`・`SA2_a_session_left_open_by_mistake_is_still_401_for_a_stopped_user_and_is_ended_by_the_disabling`・`SA3_*`（3つ。ログインが先・停止が先・同時）／利用DB `SA4_*`（行と職種が残る、アプリの接続では消せない）／利用出入 `SA70_part_A_after_the_import_only_an_active_admin_is_reissued_and_the_stopped_people_stay_out_until_resumed`／利用一覧 `SA50_every_member_is_listed_with_their_own_roles_state_and_last_login_even_when_disabled_or_suspended`（停止・無効の人も一覧に出る。最終ログインは、ログインした医師の日時と、一度もログインしていない人の空を見る）／画面（実装G1。`staffUsage.acceptance`・`staffList.acceptance`）：「対象の枠・起きること・停止で残ること・理由の注を出し、選んだ人へ開いたときの版番号で1回だけ送る。完了の文は名指し」・「既定は「無効を除く」。絞り込みはどれも件数つきで…」・「行に、利用・氏名と利用者ID・職種・ログイン・印が出る…」
- まだ確かめていないこと：残る危険：管理者が止めなければ残る。最終ログインから気づくための一覧の画面はできた（実装G1）が、管理者が開かなければ気づかない。停止の前に始まっていた要求は最後まで動き、画面に出ている患者の情報は消えない（`staff-administration.md` 17節の6）。止めた人へのログインの試みが誰あてかは記録に残らない（22節の8。本番前）。

### HZ-802 診療中の医師を誤って停止・無効にし、診療が止まる

- 起こりうること：同じ氏名の別の職員と取り違える、急いでいて押し間違える。
- 害：医師がカルテもアレルギーも見られず、記録と処方を確定できない。
- 対策：停止は、別の管理者がいなくても1人で直ちに解ける。解いた後は前のパスワードと2つ目の要素でそのまま入れる。1人の管理者が、有効な人をいきなり無効にすることはできない（先に停止。409 `suspend-first`。DB の制約でも拒む）。管理者の無効化は、別の管理者の承認まで効かない。無効まで進めた誤りは、戻しを申請し、承認されれば戻る（管理者でない人の戻しは、兼務を許していれば1人でできる）。承認できる人がいないときは、運用者が `--reactivate-user` で、管理者でない人を前の資格情報のまま直接戻せる（同 12節）。運用者の `--disable-user` は停止を経ずに無効にできるので、変える前に対象の氏名・職種・利用状態と最後の変更（誰が・いつ・理由）を出し、利用者IDを打ち直させる。打ち直しの間に対象の状態か職種が変わったら、何も変えずに断る。版番号で、古い画面から送った停止が解除の後に効かないようにする。画面の窓は、対象の氏名・利用者ID・職種・利用と、今ログイン中か（画面ロック中を含む）を、送る前に見せる。利用（停止・解除・無効・戻す）・職種・資格情報（仮のパスワード・認証アプリ）の窓は、開いたときに読み直すので、職員の画面を開いた後に始まったログインも出る。ログイン中の人には、停止・仮のパスワード・認証アプリの3つの窓で「診察中でないかを確かめてください」も出す（仮のパスワードと認証アプリも、出すとその人のログインが終わり、前の資格情報に戻せないため）。資格情報の窓は、読み直しが届く前に押されて、ログイン中と分かったら、出さずに止めて見せる。読み直せなければ、いつの時点の内容かと、本人に確かめることを出す。同じ氏名の人がいれば、その人の利用者ID と職種を並べる。読み直しで行の順が変わっても、窓の対象は開いたときの人のまま替わらない。古い画面からの停止が断られたら「今の操作は行っていません」と今の状態を出す（実装G1）。
- 確かめている試験：利用変更 `SA5_SA18_the_only_admin_suspends_a_physician_and_resumes_at_once_so_the_physician_logs_in_with_the_same_credentials`・`SA18_disabling_an_active_member_without_the_admin_role_is_409_suspend_first_and_changes_nothing`・`SA5_an_old_revision_is_409_with_the_current_values_and_a_resent_suspension_does_not_work_after_the_resumption`／利用DB `SA18_the_database_accepts_only_the_transitions_actors_and_approvals_of_the_design`／利用申請 `SA10_returning_a_disabled_person_waits_for_another_admin_and_old_sessions_stay_dead`（看護師と管理者）・`SA10_SA12_disabling_an_admin_waits_for_another_admin_and_ends_their_sessions_when_applied`／運用者のコマンド（実装D）：運用戻し記録 `SA44_a_physician_disabled_by_mistake_during_a_visit_finishes_their_own_draft_after_the_operator_brings_them_back`（医師。画面からの戻しは承認できず、運用者が戻した後、前のパスワードと2つ目の要素で入り、書きかけの記録を本人の名前で確定できる）・運用無効戻し `SA44_a_person_disabled_by_mistake_comes_back_with_the_same_credentials_and_the_waiting_request_is_out_of_date`（医師。待っていた戻しの申請は承認できなくなる）・`SA42_before_changing_the_operator_sees_who_stopped_the_person_when_and_why_and_a_wrong_retyping_changes_nothing`（無効にする・戻すの両方）・`SA42_if_the_person_was_changed_while_the_operator_is_typing_they_are_not_disabled_over_that`（打ち直しの間に、停止が解かれた・別の管理者が無効にした）・運用実装 `SA42_if_the_roles_were_changed_while_the_operator_is_typing_the_person_is_left_as_they_are`（打ち直しの間に職種が変わった）／一覧の API（実装E）：利用一覧 `SA50_every_member_is_listed_with_their_own_roles_state_and_last_login_even_when_disabled_or_suspended`（氏名・利用者ID・職種・利用状態）・`SA50_a_person_is_shown_as_logged_in_only_while_the_session_could_still_be_used`（今ログイン中・ロック中・なし）／画面（実装G1）：`staffList.acceptance`「下の一郎（ck-ichiro）の窓を開いたまま読み直しで行の順と版が変わっても、窓の対象は替わらず、選んだ人へだけ送る」・「同じ氏名の判定は、空白を除き全角と半角をそろえて比べ…」、`staffTargetOrder.acceptance`（種 84・2026・1366。操作を乱数で並べても、送り先は帯と窓に出ている人）、`staffUsage.acceptance`「SM-V8（停止の窓）：医師がログイン中・画面ロック中のどちらでも…」・「自分の別の画面が停止して解除した後に停止を押す…」、`staffReview.impl`「仮のパスワード・認証アプリの出す前の窓は、開いたときに読み直す」の4つ（画面を開いた後に医師がログインした場面を、2つの窓の両方で見る。読み直しが届く前に押した・読み直せない・別の管理者が認証アプリを登録していた）、通し試験 `staff-admin-review`「職員の画面を開いた後にログインした職員…」（実際のサーバー）、通し試験 `staff-admin` の SM-V3・SM-V14・SM-V16（実際のサーバーで、同じ氏名の2人の下の人だけが止まる。2度押しで別の操作に当たらない）・SM-V1（1366×660 で、対象とボタンが送らずに見える）
- まだ確かめていないこと：残る危険：画面からの戻しは、承認されるまで効かない。兼務を許していない、管理者が1人の医療機関では、運用者が戻す（`--reactivate-user`）か兼務を許す（`--allow-self-approval`）まで、医師は入れない。管理者の職種も持つ医師は `--reactivate-user` では戻せず、`--recover-admin` で新しいパスワードと2つ目の要素を受け取る。窓の「ログイン中」は窓を開いたときの値で、その後に始まった診察は分からない。有効な人（管理者を兼ねる医師）を無効にする申請の窓とその承認の窓は、枠にログイン中かを出すだけで、「診察中でないかを確かめてください」は出さない（承認の窓は読み直しもしない。承認すると、その場で入れなくなる）。継続管理の主担当を停止している間に抽出された作業は担当なしになり、解除しても戻らない（利用継続管理 `SA7_a_task_extracted_while_the_primary_member_is_suspended_has_no_assignee_and_stays_so_after_the_resumption_until_reassigned` が今の振る舞いを確かめる）。

### HZ-803 1人の管理者が医師になりすまして、記録・処方を確定する

- 起こりうること：1人の管理者（または乗っ取られた管理者のアカウント）が、もう1人の管理者を止めて「別の管理者」がいないことにし、医師のパスワードの再設定と2つ目の要素の登録の両方を行う。自分の2つ目の要素を自分で付け替える。架空の職員を登録し、職種の承認とパスワード・2つ目の要素の用意を1人で済ませて、その人として入る。失敗のロックの回数や無操作の時間を1人で緩めて、医師のパスワードを試しやすくする・離席した医師の画面を長く使えるようにし、差の一覧も自分で「確かめた」にして隠す。
- 害：医師でない人の判断が、医師の名前で確定した記録・処方として残る。
- 対策：「別の管理者」には利用停止・2つ目の要素のない・仮のパスワードの期限が切れた管理者も数え、1人では減らせないようにする（`staff-administration.md` 4.2）。守る変更は申請になり、別の管理者が承認するまで効かない（申請した本人の承認は 409 `needs-another-admin`）。申請した人の利用状態・資格情報・職種が動いた申請は、元に戻っても承認できない。兼務を許すには別の管理者の承認か、数える管理者が1人のときの運用者のコマンドが要る。承認した人のない適用と、申請・決定の記録の書き換えは DB でも拒む。自分を対象にした再設定・2つ目の要素の登録と解除を断り、拒否を記録する（8.1）。登録した人は職種なし・未発行で始まり、最初の職種も同じ申請と承認を通る。未発行の人は入れず、パスワードと2つ目の要素は、ほかに数える管理者がいれば、同じ管理者が両方は出せない（8.2）。2つ目の要素の登録・再登録には本人確認の方法を必須にし、登録・再登録・解除を、誰が誰にしたかとともに追記だけの表に残す。運用者が `--recover-admin` で出した鍵も同じ表に残し、理由の行（`operator_account_action`）を必ず指す。指せるのは同じ人の復旧の行だけで、DB が強制する。アプリの接続では、理由の行を足すことも書き換えることもできない（5.10）。管理者を復旧すると、前にその人が出した申請は承認できなくなる。登録した人の記録は、DB でも書き換えられない。本人には、ほかの人が自分に行ったことを知らせ、ほかの管理者には、1人の管理者だけで決まった変更（自分で承認した職種の変更・無効化・戻し・権限の設定、管理者の停止と解除）と、兼務の変更、運用者のコマンドによる変更を知らせる（同 9節。実装E）。権限の設定（職種に許す範囲）は、広げるのも狭めるのも、別の管理者が承認するまで変わらない。兼務を許した医療機関だけは1人で変わる（同 11.3。実装F）。承認のない変更の行は DB でも拒む。権限の設定をどう広げても、医師だけの操作は医師のほかに開かない（REQ-701 の2）。失敗のロックの回数・時間と無操作の時間は1人で変えられるが、範囲（3〜10回、5〜1440分、1〜60分）を API と DB で限り、前後・理由・変えた人を残し、変えたことと、安全設定を「確かめた」と記録したことの両方を、ほかの管理者に知らせる（同 11.1・9節。実装F）。`--reissue-imported-admin` は本人とほかの管理者に知らせ、`--create-initial-admin` は知らせない（どちらも `second_factor_change` には残さない。同 21.5・21.6節）。画面は、承認できない理由（自分の申請・期限切れ・対象が変わった・申請した人が変わった）を文で出してボタンを押せなくし、資格情報の片方を自分が出したら、もう片方は別の管理者の氏名を出して押せなくする。同じ人が行える間は、一覧・職員・申請の画面の上に注意を出し続ける（実装G1。守りはサーバーの側）。知らせの画面（実装G2）は、全職種の帯1の［自分のアカウント］に、確かめていない知らせの件数を出し（ログインの直後と60秒ごと。読めなければ「件数を読み込めません」とし、前の件数を残さない）、開くと、だれが何をしたかと理由を出す。管理者には「ほかの管理者・運用者が行ったこと」を分けて出し、確かめる相手は対象の人でなく行った人とする。覚えのないものは確かめたと記録せず、行った人でない管理者（いなければ運用者）に伝えるよう書く。確かめた記録は日ごとで、画面に出ている項目だけを送り、内容を出せない知らせ（知らない種類・知らない設定・読めない値）がある日は記録させない。2度押しと Enter の押し続けで次の日の知らせを見ないまま記録しないようにし、記録の後は、次の日の知らせの文まで見えるように送る（`staff-administration.md` 20.9・21.9・21.10）。
- 確かめている試験：利用資格 `SA13_first_half_suspending_the_other_admin_does_not_let_one_admin_take_over_an_account`・`SA8_an_admin_changing_their_own_credentials_through_the_admin_endpoints_is_409_self_target_with_a_denial_record`／利用認可 `NFR006_1_NFR009_1_an_admin_cannot_remove_the_other_admins_role_alone_and_so_cannot_do_both_the_enrolment_and_the_reset`／利用変更 `SA6_SA13_an_admin_cannot_be_disabled_by_one_admin_and_the_request_waits_for_another`／利用申請 `SA10_SA11_a_role_change_has_no_effect_until_another_admin_approves_and_the_history_names_both_people`・`SA12_the_requester_cannot_approve_their_own_change_while_dual_role_is_not_allowed`／利用兼務 `SA12_every_combination_of_dual_role_other_admins_and_change_has_the_approver_of_the_table`・`SA12_whether_the_requester_may_approve_is_decided_by_the_values_at_approval_time`・`SA16_allowing_the_dual_role_takes_two_admins_and_stopping_it_takes_one`／利用承認不可 `SA14_a_change_cannot_be_approved_after_anything_about_the_requester_moved_even_if_it_moved_back`／利用コマンド `SA43_the_command_refuses_while_another_admin_still_counts_and_says_who_stopped_them`／利用申請DB `SA11_the_database_refuses_an_applied_change_that_no_other_admin_really_approved`・`SA11_the_application_can_only_append_to_the_approval_records`・`SA16_the_database_refuses_a_policy_change_to_true_without_another_admin_or_the_operator`／利用申請順番 `SA30_one_admin_alone_can_never_remove_the_others_become_a_physician_or_take_over_an_account`／利用承認出入 `SA70_part_B_requests_decisions_and_approved_histories_survive_the_round_trip_but_the_old_requests_cannot_be_approved`／利用順番（種 84・8401・20261226。無効になった管理者がいないことを操作ごとに見る）／職員の登録（実装C）：利用申請順番 `SA30_one_admin_alone_can_never_get_a_new_admin_or_a_new_account_with_registrations_in_the_mix`（種 8434・8435、兼務の有無の両方。1人の管理者が登録も含めて操作しても、登録した人に、兼務を許さなければどの職種も、許しても管理者の職種は付かず、使えるパスワードと2つ目の要素の両方がその管理者に渡らない）・利用登録 `SA21_a_registered_person_has_no_role_and_no_credentials_until_another_admin_approves_the_first_role`・`SA12_the_first_role_is_applied_at_once_only_when_the_dual_role_allows_it`・`SA14_the_first_role_is_not_approved_when_the_admin_who_registered_has_changed_since`・利用登録資格 `SA21_register_approve_issue_by_two_admins_and_log_in`（パスワードが先・2つ目の要素が先）・`SA21_a_person_who_logs_in_before_the_first_role_is_approved_can_do_nothing`・利用本人確認 `SA25_*`（5つ。方法がなければ 400 で何も変わらない、記録の中身、断られた操作は記録を残さない）・利用登録DB `SA25_the_database_refuses_an_enrolment_without_a_way_of_verification_and_people_of_another_clinic`・利用登録実装 `Who_registered_a_person_cannot_be_rewritten_through_any_connection`／運用者のコマンド（実装D）：運用順番 `SA30_operator_commands_in_any_order_keep_the_invariants_and_the_clinic_can_still_be_exported_and_imported`（種 8440・8441、兼務の有無の両方。管理者3人と医師1人で、画面の操作の間にコマンドを挟んでも、承認できなくなった申請が承認待ちに戻らず、利用状態の履歴がつながる）・運用復旧 `SA40_requests_made_before_the_recovery_by_either_admin_cannot_be_approved_afterwards`・`SA40_the_new_key_is_kept_in_the_second_factor_history_as_issued_by_the_operator_even_with_the_longest_reason`・運用DB `SA42_a_key_issued_by_the_operator_always_points_to_the_reason_kept_for_the_same_person`・`SA42_the_application_can_only_read_the_rows_of_its_own_clinic_and_cannot_pretend_to_be_the_operator`・運用実装 `SA42_a_key_cannot_be_recorded_as_issued_by_the_operator_on_the_strength_of_an_unlock`（ロックを解いた理由の行も、使い終わった復旧の行も指せない）／知らせ（実装E）：利用知らせ `SA52_a_person_is_told_everything_others_did_to_their_account_with_who_what_and_why`・`SA52_what_one_admin_did_alone_is_told_to_the_other_admins_with_who_and_whom`・`SA52_allowing_self_approval_with_the_approval_of_another_admin_is_told_only_to_the_admins_who_took_no_part`・`SA52_every_command_of_the_operator_is_told_to_all_admins_as_the_operators_doing`（ロックの解除・無効化・戻し。兼務の許可と復旧は次の2つ）・`SA52_allowing_self_approval_by_the_operator_is_told_to_the_admin_left_and_to_one_who_joins_later`・`SA52_a_recovery_by_the_operator_is_one_item_for_the_person_and_for_the_admins_and_never_the_key`／利用知らせ戻し `SA52_an_imported_admin_brought_back_by_the_operator_is_one_item_for_that_admin_and_one_for_the_other_admins_and_never_the_key`・`SA52_making_the_first_admin_is_not_told_and_other_authentication_events_are_never_items`／安全設定（実装F）：安全承認 `SA62_a_change_takes_effect_only_after_another_admin_approves_it_and_the_history_names_both`・`SA62_a_clinic_that_allows_self_approval_changes_it_alone_with_200_and_the_other_admins_are_told`（兼務なら1人で変わり、ほかの2人の管理者に、変えた人と設定が知らされる）・`SA62_an_admin_who_lost_their_standing_while_waiting_changes_nothing_and_leaves_no_request`・安全実装 `SA62_going_back_to_the_default_is_also_requested_and_the_requester_cannot_approve_it_alone`・安全承認DB `SA11_SA62_the_database_refuses_a_permission_change_that_no_admin_really_approved`・`SA11_SA62_the_application_cannot_write_a_permission_change_that_claims_to_be_older_than_approvals`・安全認証 `SA60_the_other_admins_are_told_who_changed_which_setting_from_what_to_what_and_the_one_who_did_it_is_not`（ロックの回数の変更で見る）・`SA60_values_outside_the_range_wrong_types_and_malformed_bodies_are_400_and_nothing_is_left`・安全差 `SA61_an_admin_who_loosens_a_setting_and_confirms_it_alone_cannot_keep_it_from_the_other_admins`（1人で緩めて自分で確かめると、差の一覧からは消えるが、緩めたことと確かめたことの2つがほかの管理者に知らされる）・利用知らせ `SA52_changes_seen_by_two_admins_and_the_suspension_of_a_non_admin_are_not_told_to_the_other_admins`（2人で変えた権限の設定は知らせない）／`tests/Zero.Api.Tests/Authorization/PhysicianOnlyTests.cs` `REQ701_2_with_every_permission_setting_widened_to_the_maximum_a_non_physician_combination_is_still_refused`／画面（実装G1）：`staffChanges.acceptance`「own_request」・「requester_changed」・「requester_changed（申請した人が変わった）：窓を閉じて読み直し…」・「申請と承認を同じ人が行えるようにする：対象は「医療機関の決まり」。できるようになることを全部書く」、`staffRegister.acceptance`「SM-V4（資格情報の画面の側）…」・「逆の順…」・「409 needs-another-admin…」、`staffRoles.acceptance` の4.4の表（守る変更5つと、当たらない2つの予告）、`staffList.acceptance`「申請と承認を同じ人が行える間は、SM1・SM2・SM4 の上に常に注意が出る…」、通し試験 `staff-admin` の SM-V2・V4・V15・V19。仮のパスワードと認証アプリの鍵が、閉じた後・ロックの後・戻るボタンの後に残らないこと：`staffRegister.acceptance` の SM-V6 の4つと、通し試験の SM-V6／知らせの画面（実装G2）：`accountNotices.acceptance`「帯1の［自分のアカウント］と件数」・「知らせの文：本人あて」・「知らせの文：ほかの管理者あて」・「知らない知らせ…：隠さず、件数に入れ、確かめたと記録させない」・「確かめたと記録する（5）」（「読んだ後に同じ日に増えた知らせは、送らない…」「同じ日の本人あてとほかの管理者あては、別々に送る…」など）、`account.impl`「記録した直後は、次の日のボタンにフォーカスがあっても…」・「知らせの文：設計の表にない組み合わせで、事実と違うことを書かない」、通し試験 `staff-account` の SM-V9（本物のサーバーで、登録された医師に件数が出て、だれが行ったかを読み、記録すると0件になる）・SM-V14（2度押しで次の日の知らせを記録しない。10日分で Enter を押し続けても次の日を記録せず、次の日の知らせの文が見える）・`account.impl`「中身を出せない設定の変更…は、確かめたと記録させない…」・7節（知らせの文。長い理由と接続元が切れない）
- まだ確かめていないこと：運用者のコマンドを並べた試験（運用順番）は、資格情報の操作と登録を並べず、「1人の管理者だけでは医師になりすませない」ことも見ていない（それを見る `SA30_one_admin_alone_*` には、運用者のコマンドを並べていない）。どちらの試験にも、権限の設定と認証の設定の変更は並べていない。残る危険（17節）：運用者をだまして `--disable-user` を打たせると、別の管理者を数から外せる。`--trust-source` を打たせると、攻撃する側の接続元が30日間、なじみのない接続元の合計のロックを受けない（続けての失敗のロックは残り、パスワードと2つ目の要素も要る）。最後の停止を出すことと、手順書（`docs/operations/staff-accounts.md`）で求める本人確認で減らすが、機械では止まらない。管理者が1人の医療機関では、ほかの職員の再設定と2つ目の要素の登録を止めず、記録だけを残す。そこで兼務を許すと、架空の2人目の管理者を、登録から最初のログインまで1人で作れる（HZ-804 の行き詰まりを防ぐ道と同じ道なので、止めない）。本人確認の方法は書かれた文を残すだけで、本当に確かめたかは分からない。兼務を許した医療機関では、数える管理者がほかにいなければ守る変更も1人で適用され（記録は `self`）、管理者が2人以上いても自分以外への医師の職種の付与と、権限の設定の変更は1人でできる。失敗のロックと無操作の時間は、兼務の設定によらず1人で緩められ、すぐ効く（範囲の上限まで。知らせを読むまで、ほかの管理者は気づかない）。管理者2人が示し合わせれば何でもできる。共用の端末で承認する管理者がログインしたまま離れると、申請した人が承認を押せる。知らせは気づくためのもので、操作は止めない。知らせは、帯1の件数に気づいて開かなければ読まれない（ログインの直後に自動では開かず、外への通知もない）。確かめたと記録するのに再認証はないので、離席した人の画面では、別の人が本人の読む前に記録できる（記録した知らせは、90日以内は「確かめた知らせ」に残る）。ほかに管理者がいなければ、ほかの管理者あての知らせを受け取る人がいない。パスワードの再設定と2つ目の要素の登録・解除は、本人にだけ知らせ、ほかの管理者には知らせない。2人が関わって承認した変更（権限の設定を含む。兼務を許す変更を除く）も、ほかの管理者には知らせない（差の一覧には出る。HZ-809）。

### HZ-804 使える管理者がいなくなり、誰もログインできない・診療の記録を読めない

- 起こりうること：最後の管理者を停止・降格する。2人の管理者が同時に、互いを停止する・互いの2つ目の要素を外す・互いを再設定する。使える管理者のいない書き出しを取り込む。管理者が1人の医療機関で、2人目を登録しても、まだ入れないその人を「別の管理者」に数えて資格情報を出せず、2人目を作れないまま、残った1人が入れなくなる。
- 害：職員の停止を解く人・失敗のロックを解く人がいなくなり、記録を読めないまま診療する。
- 対策：停止・無効化・降格は、使える管理者（有効で、パスワードと2つ目の要素があり、仮のパスワードのままならその期限が切れていない）が残らないなら 409 `last-admin`。申請の承認でも、適用する時点で数え直す。管理者の操作は医療機関ごとに1つずつにし、待った後に、操作した人が今も使える管理者かを読み直す（後の人は 403）。使える管理者にできる人のいない書き出しは取り込まない（`access.no_admin`）。未発行の管理者は、「使える管理者」にも「別の管理者」（数える管理者）にも数えない（4.2）。このため、最後の1人を減らす根拠にならず、唯一の管理者は、運用者が兼務を許した後に、2人目を最初のログインまで1人で作れる。資格情報がそろった時から数える。唯一の管理者が入れない・止められたときは、運用者が、失敗のロックなら `--unlock-user`、それ以外は `--recover-admin` で戻す（12節）。`--recover-admin` に `--suspend` を付けると、乗っ取られた人を同じトランザクションで止めるので、相手が要求を送り続けていても1回で終わる。`--disable-user` は、使える管理者が残らないなら断り、打ち直しの後にも数え直す。画面は、最後の管理者を止めようとして断られたとき（409 `last-admin`）、先に別の管理者がログインできるようにするよう出す。承認できる人がいないときは、候補の管理者の状態ごとに、することを1つずつ出し、承認のためだけに停止を解くよう勧めない（実装G1）。
- 確かめている試験：利用資格 `SA6_the_last_usable_admin_cannot_drop_the_admin_role_when_the_other_admin_cannot_log_in`／利用同時 `SA31_*`（待つ間にセッションが終わった・職種や2つ目の要素を失った人の要求が 403。互いの操作は、停止・2つ目の要素の解除・職種の変更の組）／利用実装 `An_admin_disabling_themselves_is_last_admin_when_alone_and_waits_for_another_admin_otherwise`／利用兼務 `SA6_the_only_usable_admin_cannot_drop_their_own_role_or_disable_themselves`・`SA6_an_approval_that_would_leave_no_usable_admin_is_409_last_admin_even_though_the_request_was_allowed`・`SA6_SA12_an_admin_can_leave_only_when_another_usable_admin_approves`／利用申請同時 `SA6_SA15_two_admins_removing_each_other_at_once_leave_one_usable_admin`／利用申請順番 `SA30_any_order_of_requests_approvals_and_account_operations_keeps_the_invariants`／利用コマンド `SA43_the_command_refuses_when_the_only_counted_admin_cannot_be_used`／利用出入 `SA70_part_A_an_export_without_an_active_admin_is_rejected_as_no_admin`／未発行の管理者（実装C）：利用登録資格 `SA24_the_only_admin_can_make_a_second_admin_to_the_end_after_the_operator_allowed_the_dual_role`（2人目が入れない間は、自分の降格が 409 `last-admin` で、自分の無効化も断られる。入れた後は守る変更に2人目の承認が要り、2人目の資格情報を1人で取り替えられない）・利用登録実装 `The_only_admin_issues_both_credentials_to_a_second_admin_once_and_never_again`・利用申請順番 `SA30_any_order_with_registrations_keeps_the_invariants_and_the_clinic_can_still_be_exported_and_imported`（種 8436・8437。登録を並べても、操作のたびに使える管理者が1人以上いる）／運用者のコマンド（実装D）：運用復旧 `SA40_the_only_admin_comes_back_with_a_new_password_and_key_and_nothing_from_before_works`（端末の紛失・失敗のロック・停止・2つ目の要素なし・無効）・`SA40_one_command_ends_the_attack_while_A_keeps_suspending_B_without_a_pause`・運用解除 `SA41_the_locked_person_can_log_in_with_the_same_password_and_key_and_everything_else_stays`（医師と、唯一の管理者）・運用無効戻し `SA43_the_last_usable_admin_cannot_be_disabled_even_by_the_operator`（ほかの管理者がいない・停止・2つ目の要素なし・仮のパスワードの期限切れ・無効）・`SA43_the_last_usable_admin_is_checked_again_after_the_retyping_and_nobody_is_blocked_while_the_operator_types`・運用順番 `SA30_operator_commands_in_any_order_keep_the_invariants_and_the_clinic_can_still_be_exported_and_imported`（種 8440・8441。コマンドを挟んでも、操作のたびに使える管理者が1人以上いる）／画面（実装G1）：`staffUsage.acceptance`「last-admin：止められなかったことと、先にすることを出す」、`staffRoles.acceptance` の SM-V18 の8つ（「管理者2人で一方が停止中…」〜「3人のうち2人が停止中で…」）、`staffChanges.acceptance`「自分の申請を選んだ帯（…）」の3つ
- まだ確かめていないこと：残る危険：残った1人の管理者が端末をなくす・失敗のロックにかかると、医療機関の中では戻せず、運用者がコマンドを打つまで管理者がいない。管理者が全員、本人として戻れない医療機関（1人だけの管理者の死亡など）は、どのコマンドでも管理者を持てない（`staff-administration.md` 17節の11。新しい管理者を立てる手順は 22節の13。本番前）。2人目を登録しても、パスワードと2つ目の要素がそろうまでは代わりにならない。仮のパスワードの期限は時刻で切れるので、操作がなくても使える管理者は減る。失敗のロックは、管理者1人が厳しい向き（3回・1440分）にも変えられる（実装F）。すると、診察の前に3回打ち間違えた医師が最長24時間ログインできず、記録もアレルギーも見られない。早く戻すには、別の管理者がロックを解くか、運用者が `--unlock-user` を打つ。

### HZ-805 止めた医師・登録し直した医師の受付を、レセコンへ送れない・別の医師の名前で送る

- 起こりうること：医師コードを対応づける前に医師を停止・無効にして、その受付を送れない。登録の誤りで登録し直した医師と古い職員が同じ氏名で並び、取り違えて符号を付ける。同じ人を、登録済みと気づかずにもう1人登録する、氏名を打ち間違えて登録する（氏名と利用者ID は後から変えられない）と、受付の担当医の候補に同じ氏名・似た氏名が並ぶ。
- 害：会計が遅れる。別の医師の診療として請求される。同じ医師の受付と記録が2人の職員に分かれる。
- 対策：対応づけは、今ログインできるかでなく医師の職種があるかで決め、停止・無効の医師にも付けられる（`staff-administration.md` 15節）。対応の一覧に利用者IDと利用状態を出し、同じ氏名の2人を見分けられるようにする。登録の窓は、送る前に氏名・利用者ID・職種の全部を大きく出し、後から変えられないことを入れる前から書く。同じ氏名の職員が既にいれば（空白・全角と半角の違いを除いて比べ、無効の人も数える）、その人の利用者ID・職種・利用を並べ、同じ人なら登録せずに無効から戻すよう出す。応答がないときの送り直しは、同じ番号で送るので、1人しか登録されない（実装G1）。受付を作る段と、レセコンの受付の照らし合わせでは、担当医の候補に同じ氏名の医師が2人以上いるとき（同じ比べ方）、候補・選んだ後の欄の下・受け付けた後の知らせ・担当医が違うときの注意に、利用者ID を添える（`staff-administration.md` 21.8、#1451）。
- 確かめている試験：利用医師コード `SA71_a_physician_stopped_before_the_link_can_be_linked_and_relinked_and_the_visit_is_sent_with_the_code`・`SA71_SA9_a_member_without_the_physician_role_or_of_another_tenant_is_still_400_and_nothing_is_linked`・`SA71_a_physician_registered_again_gets_the_same_code_by_the_procedure_of_chapter_15_and_the_export_can_be_imported`／画面（実装G1。`staffRegister.acceptance`）：「変えられないことを入れる前から書き、窓で全部を確かめて登録する…」・「同じ氏名の職員がいる（全角と半角・空白の違いを除いて。無効の人も）：その人の利用者ID・職種・利用と、無効から戻す案内を窓に出す」・「二重に押しても1回だけ送り、1人だけ登録される」・「結果が分からない：［登録できたか確かめる］は、同じ requestId・同じ中身で送り直す…」・「結果が分からない後に欄を直した：…同じ番号で違う中身を送らない」／受付の担当医（#1451）：
  - 候補を返す口（`tests/Zero.Api.Tests/Reception/Issue1451NamesakePhysicianAcceptanceTests.cs`）：`AC1_each_candidate_carries_its_own_user_id_and_the_chosen_one_of_two_namesakes_becomes_the_attending_physician`（職員ID と利用者ID の組、選んだ人が受付の担当医になる）・`AC1_when_one_of_two_namesakes_is_suspended_only_the_other_remains_with_its_own_user_id`・`ISO_a_namesake_of_another_tenant_and_a_non_physician_namesake_give_neither_a_candidate_nor_a_user_id`・`AC1_user_ids_of_candidates_are_not_given_without_the_permission_or_a_login`
  - 受付を作る段（`web/src/reception/namesakePhysician.acceptance.test.tsx`・`physicianLabel.impl.test.tsx`）：候補、選んだ後の欄、受け付けた後の知らせ、選び直し、応答がないときの確かめ直し、予約からの初めの値、同じ氏名がないときは氏名だけ
  - レセコンの受付の照らし合わせ（`web/src/billing/namesakePhysician.acceptance.test.tsx`）：候補、選び直した後、「レセコンの受付の担当医（…）と違います」、作った後の知らせ、同じ氏名がないときは氏名だけ。同（`namesakePhysician.impl.test.tsx`）：「予約の担当医（…）と違います」と、作った後の「担当医が、レセコンの受付（…）と ZERO の受付で違います」
  - 通し（`web/e2e/namesake-physician.e2e.ts`）：受付を作る段の選んだ後の表示が、最も長い氏名・利用者ID でも切れない（1366×768・1366×660）
- まだ確かめていないこと：会計連携の対応づけの画面には、まだ利用者IDと利用状態を出していない。受付の担当医（#1451）で、開いた候補の並びの見え方と、照らし合わせの画面で最も長い値が切れないかは、自動の試験では確かめない。予約の作成・変更の担当医、予約一覧の担当医の絞り込み、検査結果を結び付けるときの確認する医師でも、候補は氏名だけなので、別の職員を選びうる（確認する医師を取り違えると、結果が本人の「未確認の結果」に出ない）。受付一覧、「本日の受付」の知らせ、受け付ける予約の選択肢の担当医、照らし合わせで既にある ZERO の受付に結び付けるときの候補と注意も氏名だけ。同じ氏名の古い職員が停止中だと候補は1人になり、利用者ID は出ない。レセコンの医師コードが古い職員に対応づいたままだと、照らし合わせで同じ氏名の新しい職員を選んで「レセコンの受付の担当医（架空 一郎）と違います」と出て、何が違うのか分からない。これらは #1522 で扱う。氏名の打ち間違いそのものは、同じ氏名にならないので機械では見つからず、窓を読む人に頼る。残る危険：登録し直した医師に同じ符号を付けるには、古い職員を使っていない符号へ先に付け替える（1回で移す口はない。22節の9）。古い職員の受付の送信が終わる前に付け替えると、後から送り直した中途データが使っていない符号で届く。模擬の相手は知らない符号を拒むが、実際のレセコンの振る舞いは【要確認】。

### HZ-806 職種を取り違えて付け、医師でない人が処方・確定できる

- 起こりうること：同じ氏名の別の職員を選ぶ、付ける職種を間違える、古い一覧を見て送る。承認する人が、中身を取り違えて承認する。
- 害：医師でない人の判断が、確定した記録・処方になる。必要な職種が外れ、診療の仕事ができない。
- 対策：承認待ちになる変更は、承認されるまで効かない。承認する人に、対象と申請者の氏名・利用者ID・今の職種・利用状態と、変える前後・理由を返す。版番号で、古い一覧からの送信を 409 にする。同じ職員の承認待ちは、種類ごとに1つ。申請の後に対象の職種が動いた申請は承認できない。履歴に、申請した人と承認した人が残る。職種の変更は本人に知らせ、兼務で1人で適用した変更はほかの管理者にも知らせる（同 9節。実装E）。画面は、職種を変える窓と承認の窓に、対象の職員の枠・今と後・「付く：」「外れる：」・医師や管理者が付く注意を出す。承認すると何が起きるかを5つの種類のどれでも文で出し、知らない設定・職種の申請は承認させない。窓を開いた後に一覧が入れ替わっても、開いたときの申請へ送る（実装G1）。
- 確かめている試験：利用申請 `SA19_the_change_shows_target_requester_reason_before_and_after_so_that_a_namesake_is_not_approved_by_mistake`・`SA10_SA11_a_role_change_has_no_effect_until_another_admin_approves_and_the_history_names_both_people`・`SA19_asking_for_the_same_roles_creates_nothing_and_an_old_roles_revision_is_409_with_the_current_values`・`SA19_sending_the_same_change_twice_returns_the_same_request_and_a_different_one_is_409_change_pending`／利用承認不可 `SA14_a_new_change_made_while_the_old_one_is_blocked_stays_the_only_pending_one_after_the_requester_returns`・`SA14_a_usage_change_is_stale_when_the_roles_moved_and_a_role_change_does_not_apply_to_a_person_disabled_meanwhile`／知らせ（実装E）：利用知らせ `SA52_a_change_of_my_roles_that_i_took_part_in_is_told_to_me_unless_i_did_both_steps`・`SA52_what_one_admin_did_alone_is_told_to_the_other_admins_with_who_and_whom`（`changed-roles`・`added-a-role-to-myself`）／画面（実装G1）：`staffRoles.acceptance`「今の職種を入れた状態で開き、前後と変わるところを出す。202 の後は「まだ変わっていません」で…」・「予告と違う応答（予告はすぐ変わる、応答は 202）：…」・「医師が付く：その注意だけが出る」・「同じ氏名の別の人を開き直しても、前の人への操作の知らせと入力を持ち越さず…」、`staffChanges.acceptance`「同じ氏名の人への申請が2つある：…」・「窓を開いたまま一覧が入れ替わり、別の申請が先頭に来ても、開いたときの申請へ送る」・「対応表にない設定：…」・「知らない職種の入った値：…」、`staffLateHistory.acceptance`（前の人の履歴が、別の人の窓と画面に出ない。7つ）、通し試験 `staff-admin` の SM-V2・SM-V19
- まだ確かめていないこと：残る危険：承認する人が中身を見ずに承認すれば止まらない。兼務を許した医療機関では、2人目の目を通らずに適用される変更がある（HZ-803）。職種の申請が残ったまま対象の人を無効にし、7日の期限のうちに戻すと、その申請はまた承認できる（`staff-administration.md` 4.2 の6）。古い事情のまま承認すれば、要らない職種が付く。承認にはそのときも決まった人の承認が要り、応答に申請の日時・理由と、対象の利用状態の変更が出る。この並びで承認できること（この危険があること）は、登録の最初の職種の申請で、利用登録出入 `SA70_part_C_a_registration_with_other_operations_in_between_survives_the_round_trip` の `disabled-returned-then-approved` が示している。2人が承認した職種の変更は、ほかの管理者には知らせない（本人には知らせる）。

### HZ-807 承認が進まず、着任した医師や戻った職員が働けない

- 起こりうること：承認できる管理者がいない（1人だけ、ほかは停止中など）。職種・利用状態のほか、権限の設定（看護師に患者の登録を許す、など）も承認を待つ（実装F）。承認待ちに気づかないまま期限が切れる。申請した人の資格情報などが動き、承認できなくなる。
- 害：医師が記録・処方を確定できず、診療が滞る。設定を変えて任せるつもりだった仕事を、看護師・医事職員ができない。
- 対策：申請の応答で、承認できる管理者の数を返す。承認できない申請は、理由（`approveBlockedBy`）を返し、出し直せる。対象の本人も承認できる。却下には理由が残る。期限は7日。承認できる人がいない医療機関は、運用者が兼務を許す。管理者には、承認待ちの数を返す（`GET /api/auth/notices/count`。実装E）。権限の設定の申請も同じ一覧・期限・件数に入る。まだだれにも広げていない設定（サーバーは値なしで返す）と、既定に戻す申請も、画面は「なし」と前後を出して承認できる（PR #1449 のレビューで見つけて直した。前は画面が落ちて承認できなかった）。承認待ちは設定ごとに1つで、別の設定の申請は並んで待てる。画面は、承認待ちの件数を左の列にいつも出し（60秒ごとに読み直し、読めないときは前の件数を残さない）、202 の後は「まだ変わっていません」と、頼む相手の氏名・期限を出す。登録した人の画面に、最初のログインまでの4つの手順と、今は誰の番かを出す。却下の理由は全文を出す（実装G1）。
- 確かめている試験：利用申請 `SA17_the_answer_says_how_many_admins_can_approve_and_the_change_is_still_recorded`・`SA12_the_person_the_change_is_about_may_approve_it_when_they_are_a_usable_admin`・`SA19_a_rejected_change_never_applies_and_keeps_who_rejected_it_and_why`／利用承認不可 `SA14_a_change_expires_after_seven_days_and_can_only_be_made_again`・`SA19_canApprove_is_true_exactly_when_the_approval_goes_through`／利用登録 `SA21_after_a_rejection_a_withdrawal_or_an_expiry_the_person_stays_without_a_role_and_the_role_can_be_requested_again`（登録の最初の職種も出し直せる）／利用登録資格 `SA24_without_the_dual_role_the_only_admin_can_register_but_the_first_role_waits_and_says_nobody_can_approve`／利用コマンド `SA42_SA43_the_operator_can_allow_the_dual_role_when_exactly_one_admin_counts_and_it_is_recorded_as_the_system`／利用知らせ `SA52_the_count_is_the_number_of_unconfirmed_items_and_of_all_pending_requests_including_mine`／権限の設定（実装F）：安全承認 `SA62_a_request_that_was_closed_or_went_out_of_date_can_never_be_applied`（却下・取り下げ・期限切れ・設定が先に動いた・申請した人が停止された、の後に、出し直せば通る）・`SA62_sending_the_same_change_twice_is_one_request_and_a_different_one_waits_for_its_turn`／画面（実装G1）：`staffList.acceptance`「件数は60秒ごとに読み直し、読めないときは…」、`staffRegister.acceptance`「承認待ち：中身・申請した人・時刻、承認できる管理者の氏名の全員。2・3 は「あなた」と操作、4 は本人」・「却下：却下した人と、理由の全文（500字）」・「期限切れ」、`staffChanges.acceptance`「expired」・「stale」、`staffReview.impl`「権限の設定の申請：前か後が既定（サーバーは null で返す）でも、何が起きるかを出して承認できる」、通し試験 `staff-admin-review`「権限の設定：初めて広げる申請と、既定に戻す申請…」（実際のサーバー）、通し試験 `staff-admin` の SM-V15（「誰の番か」に従うだけで、資格情報のどちらの順でも最初のログインまで進む）
- まだ確かめていないこと：残る危険：左の列の件数は、管理者が画面を開いていなければ見えない（外への通知はない）。数える管理者がほかにいる間は、その人が入れなくても運用者のコマンドで兼務を許せない（停止の解除や再設定で戻すか、実装Dのコマンドで無効にする）。管理者が1人の医療機関は、前は1人で変えられた権限の設定も、運用者が兼務を許すまで変えられない。

### HZ-808 職員の停止・無効化を正しく行ったのに、その医療機関の書き出しを取り込めない（復元・移行ができない）

- 起こりうること：管理者が別の管理者の無効化を申請し、急ぐのですぐ停止し、その後で別の管理者が承認する。承認の側は通すのに、取り込みの規則が「申請のちょうど次の変更」を求めて、書き出しの全体を拒む。操作のときには何も起きず、復元・移行のときに初めて分かる。履歴は追記だけなので、後から直せない（PR #1283 のレビューの必須。取り込む前に見つけて直した）。職員の登録と承認の間に、停止・無効化・資格情報の用意などを挟んだときも、同じことが起こりうる。職員に結び付かない利用者が1人でも残っていると、書き出しの全体が拒まれる。権限の設定の申請（既定に戻す申請を含む）が、書き出しと取り込みで形が変わる・取り込みの規則に合わないと、同じことが起こる。データベースに入らない値が混ざった書き出しは、どの行のせいか分からないまま止まる。
- 害：移った先・復元した先で、その医療機関の全患者の診療録・処方を読めず、書けない（HZ-307 と同じ害。原因は、予約でなく職員の履歴の1行）。
- 対策：取り込みの規則を、承認の側が「前提が変わった」（`stale`）とする条件と同じにする（`staff-administration.md` 4.3・14節、`tenant-export.md` 34節）。間の停止・解除は通し、間に無効・戻しのある細工は拒む。両方のコードに、変えるときは一緒に変えると書いた。登録の口だけの決まり（共有を思わせる利用者ID、氏名の文字と長さ）と、登録した人がその時点で管理者だったかは、取り込みでは求めない。職員のない利用者は、DB がコミットのときに拒んで作らせず、取り込みは `access.user_without_staff` で行を指して断る（5.7・14節）。既定に戻す申請は、値のない申請と見分けられる形で残し、往復で変えない。JSON として正しくてもデータベースに入らない設定の値（NUL など）は、DB の誤りで止めず `value.invalid` で行を指して断る（21.7節。実装F）。この断りに当たる値は、データベースにある値からは書き出されないので、正しく使った医療機関の書き出しは新しく断られない。
- 確かめている試験：利用承認規則 `SA14_SA70_a_disabling_approved_after_the_person_was_suspended_or_resumed_meanwhile_survives_the_round_trip`（間が、停止／停止・解除／停止・解除・停止）・`SA14_SA70_a_person_disabled_returned_and_disabled_again_with_suspensions_between_survives_the_round_trip`・`SA14_SA70_an_approval_with_a_disabling_or_a_return_between_the_request_and_the_change_is_rejected`／乱数で並べた操作の後の往復（取り込めて、職員・申請・決定・履歴の行が変わらない。資格情報は比べない）：利用申請順番 `SA30_any_order_of_requests_approvals_and_account_operations_keeps_the_invariants`（種 8432・8433。登録なし）・`SA30_any_order_with_registrations_keeps_the_invariants_and_the_clinic_can_still_be_exported_and_imported`（種 8436・8437）・`SA30_one_admin_alone_can_never_get_a_new_admin_or_a_new_account_with_registrations_in_the_mix`（種 8434・8435）・運用順番 `SA30_operator_commands_in_any_order_keep_the_invariants_and_the_clinic_can_still_be_exported_and_imported`（種 8440・8441。運用者のコマンドを挟む）・利用一覧順番 `SA52_after_any_order_of_operations_the_list_the_counts_and_the_notices_match_what_happened`（種 8450・8451。権限の設定の申請・承認・取り下げをほかの操作の間に挟み、知らせを確かめた記録もある状態）。どれも兼務の有無の両方／登録（実装C）：利用登録出入 `SA70_part_C_a_registration_with_other_operations_in_between_survives_the_round_trip`（間に挟む操作の13の並び）・`SA70_part_C_people_registered_through_the_api_in_every_state_survive_with_the_person_who_registered_them`・`SA70_part_C_a_person_registered_by_somebody_who_was_not_an_admin_is_imported_as_it_is`・`SA70_part_C_an_export_of_the_version_before_registrations_is_read_with_nobody_as_the_person_who_registered`・`SA22_people_whose_names_and_login_ids_the_registration_would_refuse_still_survive_the_round_trip`／運用者のコマンド（実装D）：運用出入 `SA70_part_D_operator_commands_between_the_other_operations_survive_the_round_trip`（申請と承認の間にコマンドを挟む並びなど8つ）／職員のない利用者：利用登録DB `SA20_a_user_without_a_member_of_staff_cannot_be_committed_through_any_connection`・利用登録実装 `An_export_with_a_user_who_has_no_member_of_staff_is_refused_and_nothing_is_written`／権限の設定の申請（実装F）：安全出入 `SA70_SA61_an_imported_clinic_starts_without_a_previous_confirmation_and_its_old_history_is_not_reported_as_unrecorded`（承認された申請・承認待ちの申請と決定が、往復で変わらない。前からの承認待ちは承認できず、出し直せば通る）・安全出入実装 `SA70_a_request_to_go_back_to_the_default_is_written_and_read_back_unchanged`／入らない値：安全出入 `SA70_a_setting_value_that_the_database_cannot_hold_is_rejected_with_the_rule_and_the_line_and_nothing_is_written`・安全出入実装 `SA70_a_well_formed_json_value_that_jsonb_refuses_is_rejected_with_the_rule_and_the_file`（規則とファイルを見る。行の番号は前の試験だけ）
- まだ確かめていないこと：残る危険：2つの条件は別々のコードにあり、片方だけ変えると同じことが起きる。乱数の並びは決めた種の分だけで、権限の設定の申請を並べたのは利用一覧順番だけ（設定は患者の登録の1つ。職員の登録・運用者のコマンドとは混ぜていない）。運用者のコマンドの理由の行、2つ目の要素の登録の記録、知らせを確かめた記録は書き出しの範囲外で、移った先には残らない（`staff-administration.md` 14節。範囲に足すかは M4 で決める）。権限の設定・認証の設定の値とその履歴、安全設定を確かめた記録も範囲外で、移った先は既定の値と「前回なし」から始まる（値が既定に戻ることは安全出入の `SA70_SA61_…` が見る）。広げてあった権限は、設定し直して承認するまで使えない。既定より厳しくしてあったロックは緩む。今ある「職員のない利用者」は移行で探さず、止めない。作る道がなかったので残っていない見込み【推測】だが、残っていれば、その医療機関の書き出しは取り込めない（`staff-administration.md` 21.4節）。

### HZ-809 権限・認証・入力の範囲の設定が変わっていることに、誰も気づかない

- 起こりうること：管理者が、職種に許す範囲、失敗のロックの回数、無操作の時間、予診の測定の範囲、受診が途切れた患者を拾う日数などを、誤って・頼まれて一時的に変えたまま忘れる。運用者がデータベースを直接書き換え、画面の側には跡が残らない。変えた記録の行が消える・別の人の名前になる・別の申請の承認を使い回して、承認された変更に見せかける。差を見た人が、見た後に変わったものまで「確かめた」にする。
- 害：任せるつもりのない職種が記録・登録を続け、内容の誤りに気づくのが遅れる。離席した画面を別の人が使い、別の人の名前で記録が残る（HZ-112）。測定の範囲が広すぎ、桁の打ち間違いに確かめが出ない（HZ-132）。受診が途切れた患者を拾う条件が「使わない」や長い日数になり、一覧に載らない患者に誰も連絡しない（HZ-202）。
- 対策（NFR-013。`staff-administration.md` 11節・21.7節。実装F）：設定の値、兼務、職員ごとの職種・利用状態、予診の測定の範囲を、前回「確かめた」時点の写しと比べて差を返す。設定は、変えられるものの全部を比べる（設定の画面に並べないものも）。緩めてから元に戻した変更も出す（予診の測定の範囲は、範囲か「使う・使わない」を変えた回数で見る。並べ替えだけの変更は出さない）。医師の職種の付け外しは分けて出し、兼務は許している間ずっと出す。職員・権限の設定・認証の設定は、変更の履歴と監査を1行ずつ、操作した人も含めて照らし、承認を経た変更は、対象・値・申請した人が承認された申請のとおりかも照らして、合わないものを「変更の記録がない差」として、確かめた後も出し続ける。読めない保存値も出し続ける。確かめる操作は、見た内容から変わっていれば 409 `snapshot-changed` で断る。変更の履歴と確かめた記録は追記だけで、監査に残せなければ変更も確かめも成り立たない。
- 対策（画面。実装G3。`staff-administration.md` 20.11・20.12・21.10節）：安全設定の確かめの画面で、前回からの差を、読めない設定・変更の記録がない差・申請と承認・医師の職種・そのほかに分けて出す。守りの中身は、下の「画面」の行に試験と並べて書く。
- 確かめている試験：
  - 差に出る：安全差 `SA61_a_changed_setting_shows_the_values_and_who_asked_who_approved_when_and_why`・`SA61_a_setting_that_was_loosened_and_put_back_is_still_shown_with_both_changes`・`SA61_changes_to_people_show_the_person_and_giving_or_taking_the_physician_role_is_always_set_apart`・`SA61_self_approval_is_shown_even_after_it_was_confirmed_for_as_long_as_it_is_allowed`・`SA61_settings_that_appear_disappear_or_cannot_be_read_are_shown_apart_and_an_unreadable_one_stays_after_the_confirmation`・`SA61_the_ranges_of_the_preinterview_measurements_are_part_of_what_is_confirmed`・`SA61_every_module_that_can_change_a_setting_also_lists_its_settings`（設定を変えられるモジュールが、どれも一覧の口を持つ。キーの単位では次の試験が見る）・安全漏れ `SA61_every_key_that_the_settings_endpoint_accepts_is_in_the_difference_even_if_the_settings_screen_does_not_list_it`・`SA61_a_change_to_a_setting_that_the_screen_does_not_list_is_shown_and_stays_after_it_was_put_back`（受診中断の抽出の条件など5つ。元に戻した後も出る）・`SA61_an_unreadable_stored_value_of_a_setting_that_the_screen_does_not_list_is_shown_as_invalid`・`SA61_a_measurement_range_that_was_widened_and_put_back_is_still_shown_but_a_change_of_the_order_alone_is_not`・`SA61_a_measurement_item_that_was_stopped_and_used_again_is_still_shown`・安全実装 `SA61_an_item_named_after_another_module_never_replaces_or_hides_that_modules_item`
  - 記録のない変更：安全照合 `SA61_a_value_changed_directly_in_the_database_is_an_unrecorded_difference_even_after_it_was_confirmed`・`SA61_a_change_whose_audit_entry_is_missing_failed_or_names_someone_else_is_an_unrecorded_difference`・`SA61_an_audit_entry_that_points_to_a_deleted_history_row_is_an_unrecorded_difference`・`SA61_requests_confirmations_and_operator_actions_are_also_matched_with_the_audit_one_by_one`・安全実装 `SA61_a_rejection_or_withdrawal_erased_from_the_database_is_a_missing_row`・安全漏れ `SA61_an_approval_of_another_request_reused_with_the_rights_of_the_application_is_an_unrecorded_difference`（権限の設定・兼務）・`SA61_a_history_row_that_differs_from_the_request_it_points_to_is_an_unrecorded_difference`（値・キー・職員・申請した人など8つ）
  - 正しい操作を誤って「記録がない」と出さない：安全照合 `SA61_every_kind_of_change_made_by_two_admins_leaves_no_unrecorded_difference`・`SA61_changes_made_by_the_operator_commands_leave_no_unrecorded_difference`・`SA61_SA62_no_order_of_changes_and_confirmations_hides_a_change_or_reports_a_false_one`（種 8460〜8462。操作を乱数で並べ、確かめた後の変更が必ず差に出ることも見る）・安全出入実装 `SA70_SA61_an_approved_self_approval_left_behind_by_the_import_is_not_unrecorded_but_one_approved_after_it_still_is`（取り込んだ医療機関に残る、承認済みの兼務の申請）
  - 見ていない変更を確かめない：安全差 `SA61_what_changed_after_it_was_read_is_never_confirmed`・`SA61_a_confirmation_and_a_role_change_at_the_same_moment_never_hide_the_change_or_report_a_false_one`・`SA61_an_admin_whose_session_was_ended_while_waiting_confirms_nothing_and_the_change_stays_in_the_difference`
  - 変えた記録が残る：安全認証 `SA60_a_change_keeps_who_when_what_from_and_to_and_why_and_the_audit_points_to_that_row_without_the_reason`・`SA60_a_change_that_cannot_be_audited_leaves_nothing_and_the_same_request_works_afterwards`・`SA60_SA9_the_application_can_only_append_to_the_history_and_never_sees_or_writes_rows_of_another_clinic`・安全承認 `SA62_a_change_that_cannot_be_audited_leaves_nothing_and_works_afterwards`・安全差 `SA61_a_malformed_or_unknown_hash_confirms_nothing_and_the_audit_must_be_written_too`
  - 画面（実装G3。ファイルは `web/src/staff/` の `securityReview.acceptance`（下の「画面」）・`securityReviewText.acceptance`（「文」）・`securityReview.impl`（「実装」）と、通し試験 `web/e2e/staff-security-review.e2e.ts`（「通し」））：
    - 見ないまま「確かめた」にする：変わったまとまりごとのチェックが全部そろうまで記録を押せなくし、読み直したら内容が同じでもチェックを外す。画面「チェックは、変わったまとまりごとに1つ。…」・「まとまりが1つなら…」・「［読み直す］：内容もハッシュも同じでも、…」・「60秒ごとの自動の読み直しはしない…」。
    - 読んだ後に変わったものまで「確かめた」にする：409 `snapshot-changed` なら、記録していないことを出し、読み直してチェックを外し、変わった行に「読んだ後に変わった」の印を付ける。遅れて届いた前の読みは当てない。画面「差を読み直してチェックを全部外し、…」・「前からある行の、変えた人・理由だけが増えたときも、…」・「印の付く行が1つもなければ、…」・「409 の後に読み直せない：…」・「会計連携の設定が変わったときも、…」・「画面を離れて開き直した後に、…」・「［読み直す］を続けて押して…」・「種 %d：…」（種 84・1184・2184・3184。操作を乱数で60回並べる）、通し「SM-V11（本物のサーバー）：…」（職種を変えるのは、別の管理者でなく同じ管理者が API で）。実装「409 の後に読み直せず、［読み直す］で読めた：…」。
    - 記録できていないのに、できたと思う・2つ記録する：結果が分からないときは読み直し、分かったことだけを言う。2度押しは1回だけ送る。画面「200：完了の文にフォーカス。…」・「記録はできたが、続く読み直しができない：…」・「%s が、記録は残っていた：…」・「%s で、記録されていなかった…」・「応答がなく、読み直すと別の人の記録になっていた：…」・「読み直しもできない：…」・「400 など、ほかの断り：…」・「応答の前に2回押しても1回だけ送る。…」・「2度押し（%dms の間隔。…」（100・200ms）、通し「2度押し（150ms）：…」。実装「結果が分からず、読み直しもできなかった後の［読み直す］：…」（前回も自分の記録のとき）。
    - 差を見落とす・「変わっていない」「だれも変えていない」と読み違える：医師の職種・申請と承認の決まり・記録のない差を分けて出し、知らない種類・設定も隠さない。変えた人が分からない差は「この画面では分かりません」とし、記録と照らしていない設定があることを書く。読み込み中・読めないときに「差はありません」と書かない。文「category だけでなく項目も見て分け、…」・「兼務を「別の人が行う」に戻した変更は…」・「変えた人が分からない差を、だれも変えていないと読ませない：…」・「0件：照らした範囲だけを「ありません」と言う。…」・「列は「項目・前回・今・変えた人・日時・理由」。…」（変えてから戻した差）・「知らない設定は「不明な設定（キー）」と…」、画面「読み込み中は…」・「読めない：…」、通し「SM-V11（本物のサーバー）：…」（開発用の医療機関の設定の全部に名前がある）・「1366×660・氏名40字・…」「1366×768・氏名40字・…」（決まった応答で、409 の知らせと押せない理由・ボタンが同時に見え、表が横にはみ出さない）。
    - 偽の記録に出ている、関係のない人を疑う：操作した人の食い違いと申請との食い違いには「右に出ている人が…とは限りません。」を付ける。文「%s：項目・値・分かっていることの文の全体」（`audit_mismatch・actor_mismatch`・`request_mismatch` の行）。同じ項目がほかのまとまりにも並ぶときは、変えた人の下に「ここに出ている人が変えたとは限りません。」と断る。実装「承認された申請と合わない変更が「そのほかの変更」にも並ぶ：…」・「「変更の記録がない差」では、承認した人のいない記録の人を「変えた人」と言い切らない…」。
    - 権限のない人が開く：左の列に出さず、API は 403。画面「%s：項目を出さず、差の一覧の口も呼ばない」、通し「SM-V13（安全設定の確かめの分）：…」。開いた後に権限がなくなったら、前に読んだ内容を画面に残さない。実装「記録を送って 403：…」。
- まだ確かめていないこと（残る危険）：
  - 画面を開かなければ気づかない。確かめる時期を促す仕組みはない。
  - 200 の後と、結果が分からないときの知らせが、低い画面（1366×660）で見えるかの試験はない（409 のときは試験がある。知らせを出す場所と、区画を一番上へ送る処理は同じ）。
  - チェックは、読んだことの申告でしかない。読まずに入れても止まらない。
  - 対応表にない設定・知らない種類の差は、届いた値のまま出し、記録を止めない（`staff-administration.md` 20.11節）。管理者が意味の分からない差を「確かめた」にできる。
  - 広げすぎた権限の設定を狭めるのにも、別の管理者の承認が要る。承認されるまで、広がったまま使える（安全承認 `SA62_narrowing_a_permission_and_going_back_to_the_default_also_need_another_admin` が今の振る舞いを確かめる）。急ぐときは、別の管理者に承認を急いでもらう。権限の設定は職種の全員に効くので、1人の利用を止めても、同じ職種のほかの人には広がったまま残る。誤って使っている人が分かっているときだけ、その人の利用を止める（1人でできる）。
  - 前回の写しが知らない形だと、サーバーは差を返さずに止まる（`SecurityReviews.cs`。PR #1414 の推奨 R4）。その間は、画面は「安全設定を読み込めませんでした。」と出し、「確かめた」の記録もできない。直した後の応答の形が決まっていないので、この場合に絞った画面の試験はない。
  - 値が安全かどうかは示さない。差を見た人が中身を見ずに「確かめた」にすれば止まらない。
  - 会計連携・監査などほかのモジュールの設定と予診の測定の範囲は、前回との差だけを出す。履歴と監査を1行ずつ照らさないので、データベースを直接書き換えても「変更の記録がない差」にはならない（`staff-administration.md` 22節の10）。
  - データベースを直接書き換えた後に、同じ設定を画面や API で正しく変えると、「変更の記録がない差」から消える（履歴の行どうしのつながりは照らさない。同 21.7節）。それまでに誰も差の一覧を読んでいなければ、直接の書き換えに気づけない。
  - 予診の測定の範囲を広げて戻したときは、最後に変えた1件だけを出す。どこまで広げていたかは、測定の項目の変更の履歴で見る。
  - 所有者の権限で、履歴と監査の両方をそろえて書き換えると、「変更の記録がない差」には出ない。取り込みより前の時刻と偽った行、元と先の時計がずれた取り込み、職種の履歴が1つもない人の職種を版番号を変えずに書き換えた場合も同じ（後の1つは、前回との差には出る。同 11.2・21.7節）。
  - 今と同じ値への変更と、同じ内容を続けて2回「確かめた」にすることは断らない（専用の試験はない。同 21.7節）。

### HZ-810 無効にした職員の仕事が片付かないまま残る、または片付けるために、ほかの人がその名前で確定・取消する

- 起こりうること：退職した医師・看護師・管理栄養士を無効にした後で、別の患者に誤って出した処方・指示・予診や、書きかけの記録・処方が残っていたと分かる。書いた本人しか片付けられない（HZ-124）。困った管理者が、止めた人の停止を1人で解き（または2人で無効から戻し）、ほかの職員がその人の名前で確定・取消する。
- 害：別の患者への処方が「今の処方」として残り、次回に写される。残った指示で不要な採血をする。書きかけの残った受付を閉じられず、会計が止まる。ほかの人が使えば、誰がいつ確定・取消したかが偽りになり、後から確かめられない。
- 対策（`staff-administration.md` 15節・20.6・20.7。実装G1）：無効にする窓は、その人の職種ごとに「本人にしかできないこと」を並べ、本人に片付けてもらったかを確かめたチェックがないと押せない。停止の窓は、停止の間に残るもの（書きかけの処方・指示、未確認の検査結果）を出す。停止を解除する窓と無効から戻す窓は、最後に止めた理由と、ほかの人がその名前で使ってはならないことを出し、戻す窓は、本人が戻って使うことのチェックがないと押せない。無効・戻しの承認の窓も、同じ項目とチェックを出し、2人目が確かめる。運用者の手順書（`docs/operations/staff-accounts.md`）も、ほかの人が使うために戻さない・停止を解かないことと、無効にする前に残った仕事を確かめることを求める。止めた人の停止・解除・戻しと、その理由・操作した人は履歴に残る。
- 確かめている試験：`Issue84AuthorOnlyOperationsTests.SM_V8_the_items_only_the_author_can_do_match_every_author_only_403_in_the_source`（窓の項目の元の表が、本人だけに限る口の全部と合う。口が増えたら落ちる）／画面（実装G1）：`staffUsage.acceptance`「#84 SM-V8（無効にする窓）：本人にしかできないことが、職種と状態ごとに出る」の試験（職種ごとの項目、チェックと理由がそろうまで押せない）・「SM-V8（停止の窓）：医師がログイン中・画面ロック中のどちらでも…」・「#84 停止を解除する窓（20.6。SM-V8）」の「医師：職種は今のままと書き、最後の停止（日時・人・理由）と2つの注意を出す…」・「#84 無効から戻す窓（20.6。SM-V8）」の2つ、`staffChanges.acceptance`「無効にする：起きること・本人にしかできないことを出し、チェックがないと押せない」・「無効から戻す：前の職種・注意・チェック」
- まだ確かめていないこと：残る危険：窓は文で頼むだけで、仕事が残っているかは分からない（無効にする管理者は記録を読めない。件数を出す口は本番の前に作る。`staff-administration.md` 22節の3）。停止の解除は1人で、無効からの戻しは管理者が2人そろえば（兼務を許していれば1人で）でき、ほかの人が使うことを機械では止めない。停止を解除する窓にはチェックがなく、文だけである。本人が戻らなければ、残った処方・指示・予診は片付かない。ほかの医師に取消・破棄を広げるかは、本番の前に決める（HZ-124・HZ-506・HZ-531・HZ-533）。職種を外したときの注意には抜けがある：看護師を管理栄養士に変えると、血圧・聞き取りなどの入った予診をその人は取消せなくなるが、注意が出ない（PR #1449 の臨床安全の推奨 R2。後続）。

## 改訂の記録（2026-12-30 まで。以後は足さない）

この節に行を足さない。いつ・なぜ直したかは、変更した PR の本文と git の履歴（`git log -p -- docs/requirements/hazards.md`）で読む。並行の PR が同じ場所に1行ずつ足して、毎回衝突していたため（#1513）。下は、やめる前までの記録で、そのまま残す。

- 2026-12-30：#1451 の受入テスト（実装の前。PR #1519）に合わせて、HZ-805 の「まだ確かめていないこと」に、対策はまだ実装していないこと、用意した試験の範囲、実装しても残る危険（ほかの画面の同じ氏名、停止中の古い職員など）を足した（書き手は analyst）。
- 2026-12-30：自分のアカウントの画面（#84 の実装G2、PR #1491）に合わせて、HZ-803 に知らせの画面の対策と試験を足し、「知らせの画面はまだない」としていた残る危険と領域の前書きを今の状態に直した。HZ-809 の画面がない理由を実装G3 にした（書き手は analyst）。
- 2026-12-30：#1386（記録していない入力を確かめなしに消さない。PR #1489）に合わせて、HZ-110 に対策と試験を足し、直った2つを「まだ確かめていないこと」から外して、残る範囲を書いた（書き手は analyst）。同じPRのレビューを受けて、続けて出る確かめの2度押し、登録の照らし合わせの途中、片付いた知らせ、確かめの文の対策と試験、ロックと応答を待つ間に残る危険を足した。再確認を受けて、(e) の知らせの文（別の人と判断した患者への記録を勧めない、記録できたか分からない入力を分ける）を直し、HZ-005 に #1499 の残る危険を足した（書き手は開発担当）。
- 2026-12-30：#1484（打ち直した後の古い結果に操作が当たる欄）の実装の PR で、HZ-002 に、印の窓で前の番号の患者に印が付く場面と対策・試験・残る危険を、HZ-521 に、待つ間の打ち直しを黙って受けない残る危険を足した。検査を足す欄は、別の検査が入る危険の項目がなかったので HZ-537 を足した（空いていた番号。書き手は開発担当）。
- 2026-12-30：日付・時刻の欄を端末の表示言語によらない形にする1本目（#777）で、HZ-194（月と日、午前と午後の取り違え）を足した（書き手は開発担当）。
- 2026-12-30：PR #1449（#84 の実装G1）のレビューを受けて、HZ-810（`staff-administration.md` 18節の候補 (c)）を足し、HZ-124 に、記録のほかの、書いた本人しか片付けられないもの（処方・検査の指示・予診など）を足した。HZ-802 に、窓を開いたときの読み直しと、診察中でないかの確かめを出す窓を正確に書き、注意を出さない窓を残る危険に書いた。HZ-807 に、まだ広げていない権限の設定の申請を承認できることを足した（書き手は開発担当）。
- 2026-12-29：職員の管理の画面（#84 の実装G1）に合わせて、HZ-801〜807 と HZ-527 に画面の対策と試験を足し、「画面は実装G」としていた残る危険を今の状態に直した。HZ-805 に、同じ人の二重の登録・氏名の打ち間違いと、受付の担当医の候補で同じ氏名を見分けられないことを足した（書き手は開発担当）。
- 2026-12-29：#822（会計連携の4画面の載せ替え。PR #1406）に合わせて、HZ-001・106・107・108・111・168・171 の対策・試験・残る危険を足し、試験の置き場所に4つを足した。古くなった記述を直した：HZ-107 の「待つ理由が重なったときの注意は残らない」（残すようになった）、HZ-168 の「符号14 の拒否で枠がどう出るかは確かめていない」（試験ができた）、HZ-171 の枠の文。照らし合わせる画面の二度押し（#1407）は HZ-108 に書いた（書き手は analyst）。#1365 を取り込んで「#822 V-01（会計連携。…）」が通ったので、HZ-106 の「落ちている」を根拠の行に直した（書き手は開発担当）。

- 2026-12-29：PR #1414 のレビュー（臨床安全の必須 S1・S2 と推奨 R2・R3、セキュリティの必須 S2、コードの必須 M1）を受けて、HZ-809 に、変えられる設定の全部を比べること、測定の範囲の戻し、承認の使い回しの照合と、その試験を足した。HZ-809 の「急ぐときは」の対処と、HZ-804 のロックを厳しくする向きの危険を書いた。略号に安全漏れを足した（書き手は開発担当）。

- 2026-12-29：安全設定の変更の記録・権限の設定の承認・差の一覧（#84 の実装F、PR #1414）に合わせて、HZ-803・807・808 の起こりうること・対策・試験・残る危険を直し、HZ-809（設定が変わっていることに誰も気づかない）を足した。HZ-112 に、無操作の時間を管理者1人が60分まで延ばせることを書いた。HZ-808 の「権限の設定の申請は並べていない」は、利用一覧順番が並べるようになったので、並べた範囲に書き直した。略号に安全認証・安全承認・安全承認DB・安全差・安全照合・安全実装・安全出入・安全出入実装を足した（書き手は analyst）。

- 2026-12-28：左の列を「業務」と「開いている患者」の2つの区画に分ける実装（#1365、PR #1422）に合わせて、HZ-001・517・524・527 に、対策・試験と、患者を開いている間に列を送らないと見えないものの残る危険を足した（書き手は analyst）。

- 2026-12-28：予診の記録の帯・Enter・送り直し（#1362、PR #1410）に合わせて、HZ-192（欄の Enter で記録される）を足し、HZ-104 の「新規の予診」の起こりうること・対策・試験・残る危険を今の動きに直し（ロック・セッション切れでは離れる窓が出ないことを含む）、HZ-110 に記録を待つ間の入力と記録した後に続けて入れた値、HZ-131 に記録の遅れて届いた応答、HZ-132 に新規の予診の2度押しを足した。略号に予診記録受入・予診記録実装・通し（予診の記録）を足した（書き手は analyst）。

- 2026-12-29：#1382（レセコンの受付の取消が結果待ち・不明の間は、中途データの送り直しも止める。PR #1395）に合わせて、HZ-106・107・123 の対策・試験・残る危険を直した。PR #1385（#1363）のレビューを受けて、HZ-015 に読み直しを待つ間の決まりと試験、HZ-110 に［入力を捨てて移る］の後に入力が残る場面（#1386）、HZ-112 に「進む」で前の利用者の画面が復元される場面（#1402）を足した（#1398。書き手は analyst）。

- 2026-12-28：#1363（再読み込み・タブを閉じる・「戻る」の前の確かめと、受付一覧の選ばれた行）の実装で、HZ-015 を足し、HZ-109（ログインの直後に先頭の行が選ばれる経路をなくした）・HZ-110（ブラウザの確かめと、その限界）を直した。同じ理由で古くなった HZ-176・HZ-185・HZ-577 の「再読み込みでは確かめが出ない」も直した（書き手は開発担当）。

- 2026-12-28：職員の一覧・知らせ・今ログインできない医師と確認者（#84 の実装E、PR #1383）に合わせて、HZ-527・801・802・803・806・807・808 の対策・試験・残る危険を直した。HZ-803 の「`--create-initial-admin`・`--reissue-imported-admin` の鍵を記録に残すかは決めていない」は、残さないと決まったので外した。略号に利用確認者ログイン・利用一覧・利用一覧順番・利用知らせ・利用知らせ戻しを足した（書き手は analyst）。

- 2026-12-27：運用者のコマンド（#84 の実装D、PR #1338）に合わせて、HZ-802・803・804・808 の対策・試験・残る危険を直した。HZ-802 の「医師を戻す場面に絞った試験がない」、HZ-803・808 の「順番を入れ替える試験に運用者のコマンドを並べていない」、HZ-803 の「コマンドが2つ目の要素を出すときに記録を残すかは決めていない」（`--recover-admin` の分）は、試験か決めができたので外した。HZ-803 に、運用者のコマンドを並べた試験が見ていない範囲と、運用者をだましてコマンドを打たせる危険を書いた。略号に運用無効戻し・運用戻し記録・運用復旧・運用解除・運用順番・運用DB・運用実装・運用出入を足した（書き手は analyst）。

- 2026-12-27：職員の登録・未発行・本人確認の方法（#84 の実装C、PR #1312）に合わせて、HZ-803・804・808 の起こりうること・対策・試験・残る危険を直した。HZ-803 の「登録を並べていない」、HZ-808 の「乱数で並べた後の往復の試験がない」、HZ-806 の「無効から戻した人の古い申請を承認する並びの試験がない」は、試験ができたので外した。HZ-807 に登録の試験を足した。略号に利用登録・利用登録資格・利用登録DB・利用本人確認・利用登録出入・利用登録実装を足した（書き手は analyst）。

- 2026-12-27：PR #1283 のレビューを受けて、HZ-808（正しい操作でできた職員の履歴のために取り込めない）を足し、HZ-806 に、無効から戻した人の古い申請がまた承認できることを残る危険として書いた（書き手は開発担当）。

- 2026-12-27：職種の変更などの申請と承認（#84 の実装B、PR #1283）に合わせて、HZ-802〜804 の対策・試験・残る危険を直し、HZ-806（`staff-administration.md` 18節の (g)）・HZ-807（(h)）を足した。

- 2026-12-26：職員の利用停止・無効化（#84 の実装A）の実装の PR で、領域「職員の管理と権限」と HZ-801〜805 を足した（`staff-administration.md` 18節の (a)(b)(d)(e)(i)）。HZ-527 に、利用停止・無効の医師の対策と試験を足し、「#84 までは見分けられない」「休みは #84 の後も表せない」を今の残る危険に書き直した（書き手は開発担当）。

- 2026-12-25：継続管理の指標の集計（#558）の危険 HZ-252〜261 を足し、HZ-202・203・212・213・216・217・219・225・227・247 に集計での扱いを書き足した（`care-metrics.md` 9節）。
- 2026-12-04：患者の識別の HZ-001〜011 で書き始めた（#226）。材料は REQ-201〜209、NFR-027、`docs/specs/patients.md`・`patients-ui.md`、PR #219・#224 のレビュー、#88 への申し送り。
- 2026-12-04：受付・診療録・会計連携の流れの HZ-101〜107 を足した（#243、`docs/specs/visit-flow.md`）。試験はまだない。
- 2026-12-04：PR #251 のレビューを受けて、HZ-106・107 を直し（2つ目の受付の送信を 409 で止める対策、付け替えられないこと、一覧で普通の未送信に見えること、M3 の付け替えで前提が崩れること）、HZ-108〜111（受付の患者の誤りが記録・会計に伝わる、受付の状態の誤操作、下書きの消失、送った後の確定・訂正の反映）を足した。HZ-001・104・105 に結び付けと置く予定の試験を書き添えた（#243）。
- 2026-12-04：`visit-flow.md` の改訂（列単位の UPDATE をやめ所有者のトリガーで守る形、日付の違う下書きの保存を受け付ける形、409 の `encounterId` を同じ患者のときだけ返す形、記録の作成の `requestId`）に合わせて、HZ-101・102・104・107・110 の対策と置く予定の試験を直した。HZ-110 の「保存でも 400」の懸念は対策で解決した（#243）。
- 2026-12-04：業務画面の枠（#185、PR #263）の対策と試験を HZ-102 に書き入れ、共用の端末で前の職員の名前のまま患者・受付を操作する HZ-112 を足した（PR #263 の臨床安全の必須1）。
- 2026-12-04：受付（#244）の試験を、HZ-010・011・101・105・108・109 の「確かめている試験」に書き入れ、「まだ確かめていないこと」を直した。受付の分離の試験の印（`Hazard`）は `ISO` から HZ-011 に直した（PR #257 の臨床安全の推奨3）。
- 2026-12-04：短い記録（#245）の試験を、HZ-101〜105・109・110 の「確かめている試験」に書き入れ、「まだ確かめていないこと」を直した。
- 2026-12-04：試験の印（`Hazard`）と一覧を照らし、#245 の試験の漏れを HZ-011・101・102・104・110 に書き入れた。#263 の帯1のログアウトを取り込み、ログアウトの前の下書きの保存（HZ-110）と、登録できたか分からないままのログアウトの文（HZ-112）の試験を足した。
- 2026-12-05：HZ-101・102 で #247 に任せていた通しの試験が PR #302 に入らなかったので、#309 に付け替えた。予約と患者集団の継続管理の領域（HZ-201〜299）を足し、受診中断の抽出から患者が漏れる危険 HZ-201〜203 を書いた。材料は実験 E2 の報告 5節の6と PR #255 の臨床安全のレビューの推奨1。試験はまだない（#271）。
- 2026-12-05：HZ-101・102・104 で #309 に任せていた通しの試験（`web/e2e/record-mixups.e2e.ts`）を足し、「確かめている試験」に書き入れて「まだ確かめていないこと」から消した（#309）。
- 2026-12-05：PR #310 のレビュー（臨床安全・設計の必須）を受けて、閉じた #247 に任せたままだった箇所を付け替えた。ロックの直前の保存（HZ-102・110・112）は作っていない対策として #312 に、本物の通信の途絶での確定の送り直しの通し（HZ-104）は #309 に、受付一覧の2つ目の受付の見せ方（HZ-107）は #253 に。予約の「来院」が別の患者の受付に結び付く・受付の取消の後も残る危険 HZ-204 を足し（対策は #306）、HZ-203 の基本形にも作業の作り方の不変条件を書いた（#271）。
- 2026-12-05：書き出し・取り込みの領域（HZ-301〜399）を足し、取り込みで記録が別の患者・別の確定者に結び付く、他の医療機関のデータが混ざる、確定した記録が書き換わる危険 HZ-301〜304 を書いた（`tenant-export.md`、ADR-0028）。姓・名の分け目（#330、ADR-0029）で、他の医療機関に渡る姓・名が院内の表示と違う形で渡る HZ-012 を足し、HZ-009（古い画面からの訂正で分け目が外れる）と HZ-003（名・姓の順の英字氏名に分け目を入れると読みの鍵が変わる）に追記した。HZ-011・103・108 に取り込みの行への参照を足した。試験は未作成（PR #331 の受入テストと T-1 の実装で結び付ける）。材料は #274・#330 の臨床安全のレビューの申し送り（#274）。
- 2026-12-05：#274 の実装で、HZ-301〜304 の試験の名前を書き入れ（受入テスト PR #331 と、拒んだ理由の種類を確かめる補いの試験）、壊して確かめた結果を書いた。HZ-303 の「(i) は担当医だけ」を消して (k)〜(n) と時点の職種の確かめ (p) を足し、HZ-302 に (m) を足した。書き出しの後に元の環境で続いた記録が取り込み先にない HZ-305 と、会計連携の台帳が範囲外で二重送信・送り漏れが起こりうる HZ-306 を足した（PR #333 の申し送り）。
- 2026-12-06：PR #334 の臨床安全のレビュー（必須1・推奨1）を受けて、HZ-303 に記録の作成者・下書きの作成者の時点の職種を確かめる (q)(r) を足し、(p) の説明を受付の担当医の確かめに限った。HZ-302 の「確かめている試験」を試験の名前に直し、qa が直した `Export_ContainsNoRowOfOtherTenant` の古い記載を消した。
- 2026-12-06：予約の設計メモ（`docs/specs/appointments.md`、#306）の対策の節を HZ-201・HZ-204 の「対策」に書き入れた。試験は実装のチケットで書き入れる。
- 2026-12-06：PR #341 の臨床安全のレビュー（必須1・推奨5）を受けて、電話の予約で別の患者を選び、その誤りが予約からの受付で受付・診療録・会計に伝わる HZ-205 を足し、HZ-108・HZ-204 から参照した。HZ-201・HZ-204 の「まだ確かめていないこと」を、画面の扱いを設計メモ 13節に渡した後の形に直し、予約なしの受付で予約が残る点と、予約日を過ぎた予約の変更を止めたことを書いた（#306）。予約の不具合で確定・受付の取消ができない危険と、受付だけで帰った来院を「受診あり」に数える危険は、設計メモ14節の8・9で決めるときに足す。
- 2026-12-06：予約の表と API（#345、T-1）を作り、HZ-201・HZ-205 に作った対策と確かめている試験を書き入れた（PR #346 の臨床安全の実装前の確かめの推奨）。試験の置き場所の表に予約の4つのファイルを足した。HZ-204 は T-2 で書き入れる。
- 2026-12-06：予約の設計メモ 14節の8の決定（`docs/status/decisions.md` の 344周：記録の確定・受付の取消は通し、予約は変えず、食い違いを監査・ログで知らせる）を受けて、予約の不具合のせいで確定・取消ができない、または予約と受付の食い違いが残る HZ-206 を足した。試験は #370・#368 で書き入れる。14節の9（受付だけで帰った来院を「受診あり」に数える危険）は、#308・#273 で決めるときに足す（Refs #368）。
- 2026-12-06：PR #370 の臨床安全のレビュー（必須1）を受けて、受付の取消で決定どおりに残した予約の食い違いのために医療機関の書き出しを取り込めない HZ-307 を足し、対策に `docs/status/decisions.md` の 352周の決定（取り込みも14節の8に揃え、拒まずに入れて出力で知らせる）を書いた。HZ-206 の「まだ確かめていないこと」を、実装の試験で外すものと、T-3 で決めて本番前に必ず決めるもの（画面で気づく手段、直す手順。同レビューの推奨2）に分けた。試験は #370・#368 で書き入れる（Refs #368）。
- 2026-12-06：PR #374 の臨床安全のレビュー（必須1）を受けて、HZ-307 の細工への守りの出典から HZ-301（予約を扱っていない）を外し、予約の取り込みの検査（`appointments.md` 5.3）として書き直した。拒まずに入れるのは 6.2 の 1(c) だけで外部キーの検査は今までどおり拒むという線引きを HZ-307 に、その例外を指す1文を HZ-301 の対策に足した。HZ-307 の「確かめている試験」に、外部キーの守りが残ることを確かめる #370 の2つの受入試験を、#368 の実装の PR で確かめる予定として載せた（Refs #368）。
- 2026-12-06：予約と受付の結び付け（#368、T-2）を作り、HZ-201・HZ-204・HZ-205・HZ-206・HZ-307 に作った対策と確かめている試験を書き入れた。試験の置き場所の表に結び付けの4つのファイルを足した。HZ-206 の「害」の S21 の出典を E2 の 2.3節の表に直した（定義はそこ。PMの申し送り）。HZ-206 の確定の側の受入試験は、このときは準備の誤りで落ちていた（下の行で直した）。
- 2026-12-06：f5f78e5（qa）で確定の側の受入試験の準備が直り通るようになったので、PR #375 の臨床安全のレビュー（必須1）を受けて、HZ-206 の「確かめている試験」に確定の側の試験の名前を通るものとして書き入れ、「まだ確かめていないこと」から「受入試験が通っていない」を外した（記録の版を見ていないことは残した）。「対策」の設計メモ 6.4・6.5 の合わせを済んだ形（`appointments.md` v0.6）に直した（#368）。
- 2026-12-06：PR #387 のコードのレビュー（必須1）を受けて、HZ-206 の (b) のうち予約が来院のままで最後の出来事の受付と別の取り消していない受付がある組の予約APIの試験を足し、「確かめている試験」に書き入れ、「まだ確かめていないこと」から外した（#376）。
- 2026-12-07：患者の安全情報の領域（HZ-401〜499）を足し、アレルギー・既往・他院の処方薬の「未確認」が「なし」に見える、別の患者に記録する、古い画面から上書きする、跡なく消える、自由記述の原因に気づかない、他院の処方薬が古い、職種の範囲の外で記録される危険 HZ-401〜407 を書いた。HZ-004 に REQ-205 の7の書き足しを追記した。試験は #89 の実装で書き入れる（Refs #89）。
- 2026-12-07：PR #402 の臨床安全のレビュー（必須1〜3）を受けて、訂正で分類を変えられないこと（REQ-205 の4）と、訂正・取り消しの職種の範囲を件の分類で確かめることを HZ-401・HZ-407 の対策に、件が要求の先の患者のものかの照らし合わせ（REQ-205 の8）を HZ-402 の対策に書き、開いたままの画面で状態が古いまま出る HZ-408 を足した。HZ-408 の対策（読み直しの契機、読んだ時刻の表示）は #89 の設計メモで決める。作成の二重送信を HZ-403 の「まだ確かめていないこと」に足した（同レビューの推奨1。Refs #89）。
- 2026-12-07：PR #402 のコード・セキュリティのレビュー（必須）を受けて、他院の処方薬の「件」を服用中の件とし、服用終了の件だけのときの状態と、服用終了・変わりないことの記録への版の照らし合わせを HZ-401・HZ-403・HZ-406 に、件のIDを指定する閲覧の患者の照らし合わせと監査ログの患者IDを HZ-402 に、職種ごとの閲覧の範囲（REQ-205 の13、REQ-206 の11）を HZ-401・HZ-407 に書いた（Refs #89）。
- 2026-12-08：PR #405（#89 の実装）のコード・臨床安全のレビュー（必須）を受けて、HZ-403・404・408 の「確かめている試験」と「まだ確かめていないこと」を実装に合わせ（同時の書き込み・二重送信は確かめた、台帳の部分一意索引3つ、関門の規則に5表を載せた、ダイアログからの 409）、HZ-408 の対策に設計メモ 8節で決めた読み直しの形を書き、HZ-007 に #89 の遅れた応答の試験を足した。台帳の食い違いが戻らない危険を HZ-404 の残りに書いた。
- 2026-12-08：抽出の読みをまとめる束の設計メモ（`docs/specs/fhir-read-batch.md`、#417）の15節の申し送りを受けて、束の応答のずれ・一部の束の失敗・切り詰め・一部の entry の失敗で拾わない HZ-207（設計メモ 11節の H1〜H4）、束の結果を台帳の登録へ戻す対応付けのずれ HZ-208（H10。対策は 8.4 の照らしで、8.3 の件数の不変条件は対策に数えない）、一覧が出ない状態が続き抜け道に流れる HZ-209（H5、#416）、抽出の監査の書き込みのあいだ閲覧が遅れる・止まる HZ-210（H9）を足した。日付の範囲が違う読みをまとめて読む HZ-211（H11）も足した（今の抽出では範囲の違う entry が並ばないが、束の口は抽出専用でなく、害が黙って欠ける形で職員から見えないため）。H6〜H8（記録のない閲覧）は患者の害の経路でなく患者情報保護の危険で、設計メモ 11節と実装の PR のセキュリティのレビューで扱うので、この一覧には足さない。試験は #417 の受入テストと実装の PR で書き入れる。
- 2026-12-08：#423（ADR-0035、`docs/specs/billing-link-m3.md`）で、レセコンの受付の持ち主・受付の結び付け・照会の内容の比べを決め、HZ-106・107・111・306 の対策に M3 の置き場を書き足した。HZ-107 の【未対応・#275 の確かめ】を、決めた対策を指す形に直した（Refs #423）。PR #435 の臨床安全のレビュー（必須1・2、推奨4）を受けて、HZ-107 に `zero` の送る前の確かめ（会計済み・保険組合せ違いの受付で16 にならない経路）と止まらない残りを、HZ-108 にレセコンの受付から作る・結び付ける入口と識別情報の照らし合わせを足し、まだない試験を「予定」と書き分けた。PR #435 の臨床安全の再レビュー（必須1、推奨1・2）を受けて、HZ-107 に1つの受付に送信と結び付けを並べない止め方と、同じ来院のレセコンの受付から別の受付を作る入口の止め方（送る前の確かめで数えない結び付けを `owner = 'zero'` に絞る）と、置く予定の試験を足した。
- 2026-12-08：#417 の実装（順2）の PR で、HZ-207・208・209・211 の「確かめている試験」に試験の名前を書き入れ、HZ-208 に戻す位置をずらす変異の確かめを書いた。
- 2026-12-08：#422 の実装（訂正・取消・下書きの破棄・書き直し・版の閲覧。`docs/specs/record-corrections.md`、ADR-0037）の PR で、HZ-103・104・105・108・111 に対策と試験を書き入れ、設計メモ 11節の事象を HZ-117〜124 として足した。画面と通し試験の分は、画面の作業で書き入れる。
- 2026-12-09：#433（BL-7）の実装で、HZ-306 に作った対策と確かめている試験を書き入れ、「まだ確かめていないこと」を直した。
- 2026-12-10：#307 の設計メモ（`docs/specs/fhir-interchange.md`、ADR-0040）の PR #523 の臨床安全のレビュー（必須2）を受けて、FHIR で書き出した記録の `status` を受け手が見ない危険（取消した記録が別の患者の記録である重い場合を含む）HZ-311 と、過去の版の Patient を今の版として取り込む危険 HZ-312 を足した。HZ-012 の (b)(c) の試験の置き場所（T-P6・T-L1）を書いた。試験の名前は #307 の実装の PR で書き入れる。
- 2026-12-10：#555（M5-01）で、継続管理の要求（`care.md`、REQ-801〜811）を書き、領域の表の関わる要求を直した。#273 の申し送り（Issue #273 のコメントの (a)〜(f)、`care-followup.md` 11.1）から HZ-212〜218 を足し、HZ-201〜204 の「確かめている試験」に #273 の試験を書き入れた。HZ-203 の対策を、#273 で決めた鍵（患者ごと・作業の種類ごとに開いた作業は1つ）に書き換えた。試験の置き場所の表に継続管理の6つのファイルを足した。(b) の連携元で読めなくなった登録は、設計メモ 11.1 の台帳の要確認と同じものなので HZ-213 にまとめた。
- 2026-12-10：PR #565 の臨床安全レビューを受けて、HZ-214 の対策と試験を書き分けた（サーバーの生年月日の照らしは (1) と (2) の間の入れ替わりへの守りで、打ち間違いは止めない。打ち間違いへの守りは確かめの画面だけで、その試験はまだない）。HZ-215 の害に同じ限界であることを書いた。「受診を確かめた」で条件に当たる患者を閉じる HZ-219 を足した（推奨1）。HZ-203・HZ-213・HZ-217 の欄に、件数を一覧の上と集計に出す対策を結び付けた（推奨2）。
- 2026-12-10：#307 の実装の2つ目の PR で、HZ-311・HZ-312・HZ-012 の「確かめている試験」に試験の名前を書き入れた。HZ-311・HZ-312 は、主な根拠（取消した記録の本文を出さない・entry の並び・読み直しで拒む）と、補助の対策（受け手への注意の文）を書き分けた（PR #527 のレビューの推奨）。
- 2026-12-10：#560（M5-06）で、取り込みで継続管理の作業・連絡・割当が別の患者に結び付く HZ-313 を足した（`tenant-export.md` 17節、ADR-0044）。試験は実装の PR で書き入れる。
- 2026-12-10：PR #585 の臨床安全レビュー必須1を受けて、HZ-313 に「取り込み先の連携元の構成が元と別の実体を指し、鍵が別の患者に読めてしまう」経路と、その守り（台帳に残す本人の照らしの値）と残り（生年月日が同じ別の人。手順書 M4）を足した。
- 2026-12-10：#531（M3-02 予診）の実装の PR で、予診の危険 HZ-131〜135 を足した（`preinterview.md` 12節の5。HZ-129・130 は `billing-link-m3.md` が使う予定なので空けた）。
- 2026-12-11：PR #593 のレビュー（臨床安全・セキュリティ・コード）を受けて、HZ-131・133〜135 の「確かめている試験」を実際の試験の名前に直し、HZ-135 に書き出し・取り込みの対策を書いた。HZ-132 の単位の食い違いを 422 から 400 に直した（実装に合わせた）。
- 2026-12-10：#554（M3-24）の実装で、HZ-306・HZ-308〜310 の病名の「確かめている試験」に試験の名前を書き入れ、壊して確かめた結果を書いた。形の版は #542 が先に8を使ったので9になり、病名の行の「版8」を「版9」に、古い版の行を「版8以下」に直した。PR #575 の臨床安全のレビューの推奨に従い、HZ-308 の病名の残りの危険（版1も受付をそろえて付け替えれば通る）、HZ-306 の古い書き方（病名の印は版8以下だけ）、HZ-310 の選び直しの試験と #582 を書き入れた。
- 2026-12-11：#587（本人の照らしの実装）の PR で、HZ-313 の対策に実装したこと（照らしの値の DB での書き換えの拒否、照らしに合わない作業を「予約あり」で閉じることの拒否）と、本人の照らしの「確かめている試験」を書き入れた。
- 2026-12-11：#602（#542 の申し送り。`billing-link-m3.md` 14.10）で、会計の結果の照会と会計済みの危険 HZ-129（別の受付・別の患者の会計の結果を見せる、誤って会計済みにする）・HZ-130（取得できないのに0円・未収なしと見せる）を足し、HZ-106 に照会・会計済みの対策と試験を書き足した。試験は PR #601 の取り込み後の main で名前を確かめて書き入れ、試験の置き場所の表に #542 の9つの略号を足した。
- 2026-12-11：#560 の実装の PR で、HZ-313 の「確かめている試験」に、取り込みの規則と使う形の確かめ（17.9 の2〜8・10・11）の試験の名前を書き入れた。
- 2026-12-11：処方の訂正・取消（#540、`prescriptions.md` 15節）で HZ-136〜142 を足し、HZ-108・111・113・123・306 に対策と試験を書き入れた。
- 2026-12-11：保険の記録（#90）の HZ-013・HZ-014 を足した。保険の4つの表は書き出し・取り込みの範囲の外に置いた（`tenant-export.md` 4.2）ので、HZ-301〜303 への結び付けは範囲に足す後続のチケットで行う。
- 2026-12-11：#611（INS-2）の実装の PR で、HZ-014 に組合せ番号の対応の対策と試験を書き入れた。対応の3つの表も書き出し・取り込みの範囲の外（`tenant-export.md` 4.2）。
- 2026-12-11：#556（M5-02 継続管理の画面）の実装の PR で、HZ-220（台帳の登録を誤って終える）・HZ-221（読めない患者・亡くなった患者が「受診なし」に見える）・HZ-222（患者の食い違いの後に別の患者へ送り直す）を足し、HZ-219 の「確かめている試験」を書き入れた。試験の置き場所に「継続画面API」「継続画面」を足した。
- 2026-12-11：検査の指示・栄養指導の依頼の領域（HZ-501〜599）を足し、#532 の実装で HZ-501〜507 を書いた（`lab-orders-and-nutrition-requests.md` 15節の7）。
- 2026-12-11：#612 の実装の PR で、保険の4表と組合せ番号の対応の3表を書き出し・取り込みの範囲に入れ（`tenant-export.md` 19節）、HZ-314（移行・復元で保険・確かめ待ち・組合せ番号の対応が欠ける、別の患者の保険として入る。PR #610 の臨床安全レビューの推奨）を足した。HZ-301〜303 の「確かめている試験」に保険の試験を書き入れ、HZ-014 の「まだ確かめていないこと」を直した。
- 2026-12-12：#532 の画面の実装の PR で、HZ-501・503・505・507 の「確かめている試験」に画面の試験を書き入れ、古い「画面は未作成」の記述を直した。HZ-508（取消した指示の古い表示）・HZ-509（取り違えた指示を ZERO の中で出し直せない）を足した（臨床安全のレビューの必須1）。
- 2026-12-12：#530（M3-01 受付で使う保険の選択と資格確認）の設計メモの PR #650 で、HZ-143〜146 を足し、HZ-013 の「まだ確かめていないこと」を HZ-143 に結んだ。HZ-146 は PR #650 のコードレビューの必須 M1 と臨床安全レビューの必須1 から。試験の名前は受入テストの PR で書き入れる。
- 2026-12-12：#530 の実装の PR で、HZ-143〜146 の「確かめている試験」に受入テスト（PR #651）と単体の試験の名前を書き入れた。
- 2026-12-12：PR #657 のレビューの直しで、HZ-145 に画面の試験（取り消された・直された公費を外して選び直せる）を書き入れ、確かめの途中の取り消しの試験を HZ-144 から HZ-145 に移した。HZ-145・146 の「まだ確かめていないこと」を仮の画面がある状態に直した。HZ-314 に受付の保険の選択・資格確認の3表と `Issue530ExportTests` を結んだ（臨床安全レビューの推奨3）。
- 2026-12-12：検査結果の取り込みと照合（#533）の HZ-520〜524 を足し、HZ-501 に結果の付いた指示の扱いを追記した。
- 2026-12-13：PR #657 の画面の確認の必須の直しで、HZ-143 に対話の患者の見分けの行の画面の試験（M1）を、HZ-145 に選んだときの版の番号と今の版を並べて出す画面の試験（M2）を書き入れた。
- 2026-12-13：#533 の PR #655 の臨床安全レビューの必須1・2で、HZ-520 の対策から自動の照合が比べないカナを外し、古い「途中で止まる」の記述を消し、HZ-525（指示より前の検体の手の結び付け）・HZ-526（一部の検査だけの報告）・HZ-527（使っていない確認する医師）・HZ-528（取消の後に残る結果・確認）・HZ-529（値の桁・単位）を足し、HZ-522 に `requestId` の使い回し（LR18a・LR18b）を結んだ。
- 2026-12-14：#470 の要求の PR #741 の臨床安全レビューの必須1・推奨1〜3で、HZ-152（誤って取消した病名を戻せず付け直せない、診察終了の後は訂正でも戻せない）・HZ-153（取消を正しい患者への付け直しと思い込む）・HZ-154・HZ-155（看護師・管理栄養士の病名の読み）を足し、HZ-125 の「まだ確かめていないこと」を HZ-152・153 に結び、HZ-127 の対策に病名の取消の例外を書いた。HZ-147〜151 は記録の追記（#548、PR #656）が使うので飛ばした。
- 2026-12-14：#470 の設計メモ（`diseases.md` 15節、ADR-0048）で、HZ-155 の対策を決め（REQ-407 の8）、「まだ確かめていないこと」を残りに書き直した（Refs #470）。
- 2026-12-14：#470 の設計メモの PR #761 の臨床安全レビューの必須1・推奨4で、HZ-138・HZ-306 の対策を `diseases.md` 15.7 の3（「送り直すものなし」を病名に広げる）に合わせて直し、HZ-156（送った後の病名の取消で、レセコンに別の患者・やめた病名が残る、正しい病名が消える、会計済みの受付で食い違う）を足し、HZ-127 の対策の受付の状態に `pre_examined` を足した。
- 2026-12-14：栄養指導の依頼（#537）の実装の PR #743 で、HZ-510〜514 を足した。
- 2026-12-14：PR #743 の臨床安全レビューの必須1で、HZ-010 に管理栄養士の一覧の行の試験（`NR3_HZ010_…`）を結んだ。コードのレビューの必須 M-1 で、HZ-510・513 の「まだ確かめていないこと」の画面の箇所を画面のチケット #752 に結び付けた。
- 2026-12-14：#733（検査の指示・セット・結果を医療機関の書き出しの範囲に入れる）の実装で、HZ-308 に検査の起こりうること・対策・確かめている試験・まだ確かめていないこと（署名の限界、Cf を拒まない名前と理由）を、HZ-309 に検査マスタの行（`testCode` の書き換え）を、HZ-310 に古い版（版15以下で検査0件・照合できなかった報告と緊急の印が消える）と `demographics_after_finalized` を、HZ-529 に書き出しの取り込みの数の作り方を足し、HZ-507 の範囲外の記述を消した（PR #734 の臨床安全・セキュリティのレビューの推奨）。
- 2026-12-14：#733 の実装の PR #766 で、栄養指導の依頼の5表（#537）を検査と同じ版で範囲に入れたのに合わせ、HZ-308 に依頼の起こりうること・害・対策・確かめている試験・まだ確かめていないことを、HZ-512 に古い版の書き出しで依頼が消えることと知らせ `orders.nutrition_request_not_in_export` を足した（PR #757 の臨床安全の実装前の確かめの申し送り）。
- 2026-12-16：#90 の画面（`insurance.md` 13節）の実装の PR で、HZ-013 に画面の対策と試験（実際のサーバーに送る通し試験 `web/e2e/insurance-mixups.e2e.ts` の2件と画面の試験）を書き入れ、「まだ確かめていないこと」の2つのタブの通しの確かめを閉じた。HZ-014 に画面（節I・画面Cの知らせ・画面G）の対策と試験を書き入れた。
- 2026-12-16：受付一覧を器に載せ替えた #819 の実装で、HZ-010 に一覧を横に送ったときに患者を見分ける列を左に留める対策と試験（PR #828 の臨床安全の推奨 R1）を、HZ-146 に行の短い言葉「資格確認：一部未確認」と、読めていない行を「確認済み」として出さない画面の試験（R2、PR #844 の必須1）を書き添えた。
- 2026-12-17：PR #872（#819）の臨床安全レビューの必須 S1 で、HZ-146・HZ-501 に、受付一覧の状態の列を右の端に留め、横に送る前の位置で状態のラベル・注意の印・本日の検査ありが見える対策と通し試験を、HZ-010 の「まだ確かめていないこと」に、1366 の幅で横に送る前の位置に入らない列（会計連携・診療科・担当医・来院・性別）を書き添えた。推奨 R1 で、HZ-109 にログインの直後の行き先が受付一覧になったことによる Enter の経路を書き添えた。
- 2026-12-17：#882（PR #879 の臨床安全レビューの必須1）で、HZ-145 の「まだ確かめていないこと」に、K-I3 の「本日の受付」の添え書き（`insurance.md` 13.8）がまだないこと・理由・害と今の守り・いつ作るかを足した。添え書きの受入条件の案は `insurance.md` 13.8 に書いた。
- 2026-12-17：#882 の続き（PR #883 の臨床安全レビューの推奨1）で、HZ-145 の「まだ確かめていないこと」の理由を今の API に合わせて直した（今日の受付の一覧は受付ごとに患者・時刻・保険を選んだかを返すが、全患者の分で患者で絞る口がなく、画面Cでは使っていない。添え書きに要るのは受付の有無と時刻だけ）。作ったら試験の名前を結び付けて閉じることを書き添えた。推奨2（2件以上の受付・本日の決め方・K-I3 を開くときに読む）は `insurance.md` 13.8 の受入条件の案に足した。
- 2026-12-17：PR #872（#819）の臨床安全の再確認の必須 S2 で、HZ-010 に、右の端に留めた受付一覧の状態の列が、狭い幅・ブラウザの拡大・縦のスクロールバーで患者を見分ける列を覆う危険と、患者を見分ける列と両方入るときだけ留める対策・通し試験・留めない幅を、HZ-146・HZ-501 にその対策と試験を書き添えた。推奨 R3 で、HZ-010 に性別を見るには横に送ることを書き添えた。
- 2026-12-17：PR #872（#819）の画面の確認の必須 M1・M2 で、HZ-010・HZ-146・HZ-501 に、氏名・カナの長い患者のいる日は状態の列を狭める形で留める対策、氏名10字・カナ12〜13字の日の通し試験、留めない幅（狭める形の幅で決め直した値）を書き添え、試験の名前とそこで確かめたデータ・大きさを合わせた。
- 2026-12-17：#534 の実装の PR #874 で、`lab-results-review.md` 15節を書き入れた（PR #874 の臨床安全レビューの必須 M4、画面の確認の必須10）。HZ-522（`report-changed` をなくし、訂正を値の版で受け、識別の欄・項目の欠け・報告日の戻りを拒んで印を付ける形に）・HZ-526（指示した検査の名前を並べる当座の手当て。LV-21 の試験はまだない）・HZ-527（医師なら誰でも確認でき、`scope=all` で使っていない医師の行を先に並べる。「減らす」対策）・HZ-528（確認の行の複合の外部キー・トリガー・取消の知らせ）・HZ-529（届いた文字のまま出す、不等号つきの値を数にしない、系列の鍵）を直した。HZ-006・007・008・010・011 に、検査結果の画面の LS-1〜LS-3 の画面の試験（`labResults.patientMatch.test.tsx`）とサーバーの LV-8・LV-19・LV-22 を結び付けた。15.2 の (a)〜(h) を HZ-540〜547 として、レビューで見つかった「検査会社をまたいで前の値を並べる」（必須 M2）を HZ-548 として足し、時系列に新しい種類を足すと過去の記録の画面が読めなくなる型（必須 M1）を追記した。番号は栄養指導の記録が使う予定の HZ-515〜519・HZ-530 以降と重ならないよう HZ-540 から振った。設計メモ 15節に振った番号を書いた。
- 2026-12-17：#545（M3-16 受付一覧の残り）の設計メモの PR #901 の臨床安全レビューの必須 S1〜S4・推奨 R1・R3〜R5・R7 とコードレビューの必須 M1・M2 で、HZ-157〜166（手での戻し・表示名・絞り込み・自動の反映）を足した。HZ-109・HZ-115・HZ-127・HZ-129・HZ-142・HZ-152・HZ-153 の「M3-16 で」「M3 で」の記述を、設計で満たすこと（今日の受付で、会計連携の側に何も始まっていない「診察終了」だけ戻せる）と満たさないこと（ZERO の外での対応が続く）に書き直した（`reception-list-remaining.md` 15.3）。試験の名前は受入テストの PR で書き入れる。
- 2026-12-17：#539（次回の目安と次の予約）の実装で、HZ-549〜554（別の患者の画面での目安、目安から別の患者で予約、一覧・受付一覧の行の組み合わせ、取り消し・別の用件の予約や受診での取り漏れ、別の日の目安による打ち消し、設定が読めないとき）を足し、HZ-501 に受付一覧の「次回の受診時」の検査の数を追記した。番号は、はじめ HZ-540〜545 で振ったが、先に取り込まれた #534（PR #874）の HZ-540〜548 と重なったので、main の取り込みで HZ-549 からに付け直した。同じ PR で、HZ-202 に本体の一覧と書き出しの取り込みの対策と、操作の順番を入れ替える試験（`ORDER_HZ202_…`）と、書き出しの取り込みの拒否の試験（NV-17）を、HZ-551 に患者の照合の順番の試験を書き添えた。PR #887 の臨床安全の推奨 R1 で、HZ-010 に一覧の行と受付一覧の次の予約の試験（NV-18・NV-19）を結んだ。
- 2026-12-17：#534 の画面の PR #916（LP・知らせ・左の列の件数・LR の入口・7.2 の管理栄養士への絞り込み）の臨床安全の必須 S1 で、HZ-006（LS-4）・HZ-010・HZ-545（LS-7）・HZ-522・HZ-540（LP の行の印と取り込めていない訂正の知らせ）・HZ-527（左の列と `scope=all` の入口）・HZ-528（取消の知らせの記録と、管理栄養士の 7.2 の絞り込みの試験 `R5_…`）・HZ-546（知らせと確かめの窓の画面の試験）の「確かめている試験」と「まだ確かめていないこと」を、PR #916 の試験が `expect` で確かめた範囲に合わせて直した。推奨 R1（LP で選んだ報告が開く前にその患者のものでなくなると、LR が同じ患者の別の報告を黙って開く）を HZ-555、推奨 R2（LP の選んだ行の帯の患者が読み直しで知らせなしに替わる）を HZ-556 として足した。番号は、処方箋の設計メモ（`prescription-slips.md`）が使う HZ-560〜566 と重ならないよう HZ-555 から振った。
- 2026-12-17：#910（M3-12a 医療機関の届け出た情報）の実装で、`prescription-slips.md` 11節の案から HZ-566 を足した（発行に関わる「まだ確かめていないこと」は M3-12c）。処方箋の印刷の HZ-560〜565 は M3-12c の実装の PR で足す。
- 2026-12-18：#545（M3-16 受付一覧の残り）の実装の PR #924 の臨床安全の必須 S2・S3 で、HZ-157〜166 の「確かめている試験」に受入テスト（RL）と画面の試験の名前を、確かめた範囲で書き入れ、「まだ確かめていないこと」を実装の後の残り（中途データの分かれを試験で通っていない、ほかの面の古い名前と前の版の名前との重なり、絞り込みを既定に戻す確かめがない、など）に直した。HZ-158 に、診察画面の［状態を戻す］が保存していない入力を下書きとして保存してから窓を開く経路と、その下書きを残るものに数えることを書き足した。HZ-166 に、14.3 で決めた絞り込みの持ち方を書き足した。HZ-109 の根拠の試験の名前を、確かめている範囲の `REQ105_2_status_moves_only_by_the_defined_operations_and_there_is_no_path_to_set_a_status_directly` に直し、手での戻しの道を確かめる RL の試験を結んだ。HZ-115 の RL-11 を試験の名前にした。HZ-157 に、処方・検査の面が戻せない受付を［状態を戻す］へ案内しない試験（PR #924 の臨床安全の S1）を結んだ。
- 2026-12-20：#536（M3-07 検査結果への対応）の実装の PR で、`lab-result-followups.md` 15節の表から HZ-570〜579 を足し、HZ-528 に対応の扱いを追記した。HZ-573 には PR #935 の臨床安全 M1 の経路（値を見ていない職種が「見た」と記録する）を書き入れた。
- 2026-12-20：#848（病名の取消の画面 U-5）の実装の PR #934 の臨床安全の必須で、HZ-152・HZ-153・HZ-125・HZ-155・HZ-156・HZ-111・HZ-107 の「確かめている試験」に画面の試験（取消画面・病名読み画面・取消連携画面・中途直し画面）と取消通しの名前を、確かめた範囲で書き入れ、「まだ確かめていないこと」から U-5 の画面がないことを外して、残り（破線の枠は画面の確認だけ、面D1 はタブを戻っても読み直さない、会計済みの並びを本物のサーバーで確かめていない、削除の状態が不明などのときの照会・送り直しの操作がない、など）に直した。略号に、取消画面・取消画面実装・病名読み画面・取消連携画面・中途直し画面・取消通しを足した。
- 2026-12-20：#536 の実装の PR #940 のレビュー（コード M1・M2・M6、臨床安全 S1〜S3、動作確認の必須1）の直しで、HZ-570〜575・HZ-578 を直した。HZ-572 の「まだ確かめていないこと」から、テスト担当が 9f655bf5 で直した LF-8 の期待の誤りの記述を外した。HZ-571 に詳細 LF2 の［誤記の印を付ける］と窓の中の 409 を、HZ-573 に画面が送る `resultIds` の出どころと試験を、HZ-578 に説明した日時の照らしを書き入れた。HZ-574 に書き出しで7表が落ちる経路（#949 まで本番で使わない）と、LF1 などの画面がまだないことを書いた。画面の残りは #950、書き出しは #949。あわせて、設計メモ 14.2 の臨床安全 R1 のとおり、HZ-541・HZ-542 の「まだ確かめていないこと」を M3-07 で確認の取り下げを作らなかったこと・11節の約束・ADR-0057 の見直す条件に書き換え、HZ-528 の「説明・指導した看護師には何も届かない」の行を 6.7 の担当の職種への知らせに合わせて直した。
- 2026-12-21：#941（面D1 を［病名］のタブに戻ったときに読み直す。PR #934 の臨床安全の推奨 R1 の続き）で、HZ-155 の「確かめている試験」に面D1 のタブに戻ったときの読み直しの試験（病名タブ戻り）と、壊して確かめた結果を書き入れ、「まだ確かめていないこと」から「面D1 はタブを戻っても読み直さない」を外して、残り（通し試験にしていない、「送った後に変わった」の印は面D1 に出ていない、4本目の試験は補助）に直した。略号に病名タブ戻りを足した。
- 2026-12-21：#965（受付一覧の状態の列が生年月日を覆う不具合。PR #972）で、HZ-010 に、性別を覆わない列にしたこと、カナを12字で折り返すこと、見込みの試験、測り直した留めない幅（境は未測定）と留めないときの文を書き、前の幅の値（約1020px・約1100px）を外した。HZ-146・HZ-501 に新しい通し試験（P-1〜P-3）と、まだ確かめていない幅（1366 より狭い・110% 以上、Windows の実物のスクロールバー）を書き添えた（コードレビュー M2）。
- 2026-12-20：#546（M3-17 問診の取り込みと確かめ）の実装の PR #933 の臨床安全の必須 M3 で、領域 HZ-601〜699「問診の取り込みと患者の申告」を足した。`questionnaire-intake.md` 13節の表から HZ-601〜619 を、レビューで見つかった危険事象から HZ-620（取り除きの理由を変えた送り直し。臨床安全 M2）・HZ-621（過去の受付の問診を開く理由なしに読む。セキュリティ M1）・HZ-622（確認済みの問診を理由なしに直す。臨床安全 M1）・HZ-623（読みの時点のずれ。臨床安全 R1）・HZ-624（同じ種類の答えが2つ。臨床安全 R2）を足した。「確かめている試験」は試験の `Assert` が確かめた範囲で書き、画面の側（V-QI・QI-20・遅れて届いた応答）がまだないことを節の冒頭に書いた。HZ-006・HZ-007・HZ-401・HZ-408 に、問診の行への結び付けを書き足した。略号に、問診照合・問診画像・問診状態・問診確かめ・問診確かめ実装・問診DB・問診順番・問診理由・問診部品・問診出入・問診出入実装・分離（問診）を足した。
- 2026-12-21：#543（M3-14 検査と栄養指導を中途データに入れる）の実装の PR #939 の臨床安全の必須 S1 で、`billing-medical-data.md` 12.14 の書き足しを入れた。HZ-519 に会計連携の2つの読み（`ListForBillingAsync`・`GetEncounterFactsManyAsync`）を種類で分ける場所として足し、HZ-111 に件数の非NULL を DB で縛らず書く口の型と LN-09 で守ること（#543 のコメントの R1・R2）を足した。新しい危険事象の案 (a)〜(e) を HZ-167〜171 として足した（番号は main と開いている PR の使っていない HZ-167 から振った。書き手は analyst でなく開発担当）。同じ PR の必須 S2 で、12.13.1 の「壊して確かめる」(1)〜(5) を当てた結果（壊した箇所と落ちた試験）を HZ-106・HZ-111・HZ-167・HZ-169 と HZ-519 に書いた。
- 2026-12-22：#539 の画面の PR #999 のレビューの直しで、HZ-580（同時の変更で、別の医師の目安が知らせなしに消える）を足し、HZ-552・HZ-553 に残る危険を1つずつ書き、HZ-549・550・553 にテスト担当の試験（`nextVisit.mixup.test.tsx`）を結び付けた。
- 2026-12-22：#539 の画面の PR で、HZ-010・HZ-549〜554 の「画面は未作成」を外し、画面の試験と通し試験を結び付けた。HZ-552 に取り消した受付の目安の試験（NV-22）を結び、HZ-553 に「出さない」にした受付が受付一覧で「未記録」と出ることを書き添えた。
- 2026-12-22：#541 の実装の PR #1015 の臨床安全の必須 S1・S2 で、HZ-560・HZ-141 に、訂正中は発行の送り直し（同じ `requestId`）でも写しを返さないことと試験を足し、HZ-561 の対策の「前の紙の番号を刷る」（実装にない守り）を実際に刷る中身に直して、同じ版の再発行の備考が紙自身を指すように読める残りを書いた。推奨 R3 で、`Hazard` の印がある #541 の試験のうち一覧に名前のなかったものを、HZ-001・HZ-010・HZ-013・HZ-014・HZ-310・HZ-560〜565 の「確かめている試験」に足した。略号に処方箋組みを足した。
- 2026-12-22：#949（検査結果への対応の7表を書き出し・取り込みに入れる。形の版26）の実装の PR で、HZ-574 の「#949 が取り込まれるまで本番で使わない」を外し、対策（7表の往復、入れる順、版16〜25の知らせと、出たときに運用者がすること）・確かめている試験・残る危険に直した。HZ-302・HZ-308・HZ-570・HZ-572・HZ-573・HZ-578 に、取り込みの照らしの試験の名前を足した。
- 2026-12-22：#531 の残り（CASE-01 の通し試験の場面3）の PR #1014 のコードのレビューの必須 M1・臨床安全の必須 S1 で、HZ-106・HZ-129 の通し試験の名前を今の名前に直し、HZ-131・HZ-132 の「確かめている試験」に通し試験を確かめた範囲で足した。HZ-131 の「まだ確かめていないこと」を、残り（隣の行を開く取り違え、逆向き、遅れて届いた応答。最後は臨床安全の推奨 R1）に直した。
- 2026-12-22：#535（M3-06 O欄への引用）の実装の PR #1016 で、HZ-178 と HZ-315 の「確かめている試験」に、テスト担当が足した試験（CASE-01 の通し試験の引用する向き、`QT13_HZ315_*`）を確かめた範囲で足し、HZ-315 の「まだ確かめていないこと」から、その試験で確かめた1つ目を外した。HZ-131 の通し試験の説明を、P1' に前回の検査結果を置いた後の確かめ方に直した。
- 2026-12-22：#950（患者を開かずに検査結果への対応に気づく側。LF1 の一覧・知らせ・件数・取消の知らせの確かめの窓）の実装の PR で、HZ-570〜574・576・579 と HZ-006・007・010・528 に試験の名前を足し、HZ-570 にメモの持ち越し、HZ-572 に同じ患者の知らせ2件の具体例を足した。HZ-574 の版25以下から戻したときにすることを書き足し、「起こりうること」を版25以下の話と分かる形に直した（PR #1009 の臨床安全の推奨 R1・R2、コードの推奨 R2）。HZ-571・HZ-579 に #949 の試験の名前を、HZ-308 に対応の行の付け替えを足した。患者を開いた側の残りは #1026 に書き換えた。PR #1047 のレビュー（コード M1・臨床安全 S1・画面 M1・動作確認 M1・M2）の直しで、HZ-572 に、一覧の上の1行の件数・送り直しの伝え方の具体例と対策・試験を足し、HZ-572（E1）・HZ-577（R4・E2）に残る危険を書いた。
- 2026-12-22：#752（栄養指導の依頼と管理栄養士の一覧の画面の設計。PR #1044）で、依頼メモ 14.14 の案と、臨床安全のレビューの必須 M1・M2・推奨 R2 を書き入れた。HZ-001・007・010・510〜514・516 に、画面の場面・設計で決めた対策・残る危険と、実装のPRで確かめるもの（V-・NR- の番号。まだない試験なので「確かめている試験」に入れない）を足した。HZ-516 の「画面の節で決める」を 14.5 で決めたことに置き換えた。HZ-532〜536（同じ患者の別の依頼への結び付け、ほかの受付の依頼の取消、出し直しの漏れ、取消の理由の漏れ、中身を除いた行の読み違え）を足した（番号は main と開いている PR が使っていない HZ-532 から）。PR #926 の申し送りで、HZ-515・518 の「NG-14 はまだない」を今ある試験の名前と確かめた範囲に直し、HZ-517 の対策を、取消の知らせは未読の一覧だけに出ると書き分けた。略号に栄養出入を足した。
- 2026-12-22：#996 の画面の設計の PR #1046 の臨床安全の再確認の必須 S3 で、HZ-561 に、前の日の受付の一度も刷っていない処方を今日の処方箋として刷る危険と、設計で決めた対策（作るのは #996）、まだ確かめていないこと（PS-52・PS-V20）を足した。
- 2026-12-23：#1019（台帳を登録し直した患者がいる書き出し）の実装の PR #1050 で、HZ-203 に登録し直した患者の対策・確かめている試験・残る危険を足し、HZ-313 の「閉じた後も」の印の守りを「アプリだけ」から、DB の複合の外部キーとの二重（対応済みであることはアプリだけ）に直して、確かめている試験と、戻せない古いファイルの残る危険を足した。
- 2026-12-23：#535 の実装の PR #1016 で、引用の危険事象の番号を HZ-172〜177 から HZ-178〜183 に改めた（#547 の PR #1004 が HZ-172〜177 を先に使ったので、その次。中身は変えていない。順は同じで、旧 HZ-172 が HZ-178、旧 HZ-177 が HZ-183）。
- 2026-12-23：#535 の実装の PR #1016 のコードの必須 M1・臨床安全の必須 S1・セキュリティの必須 S1（同じ問題）で、HZ-315 に「取り違えを正しく直した記録の書き出しが拒まれる」を起こりうることとして足し、対策・確かめている試験を直した（題も「時刻の照らし」から「取り込みの照らし」に広げた）。HZ-180 の対策の (Q7) の説明を、検査結果は結び付けまで同じものを拒む形に直した。HZ-315 の対策の `tenant-export.md` の節の番号を29に直した。
- 2026-12-23：#996（処方箋の画面。M3-12d）の実装の PR #1082 で、`prescription-slips.md` 11節・17.18 の候補を HZ-560〜565 に入れ（院内へ訂正した版の表示、院内の薬との二重、再発行の重なり、前の日の紙の入口、備考の読み違え、窓で見た後の保険の選び直し、有効期間の判定の日）、HZ-561 の対策の「前の紙の番号は刷らない」と残りの「備考の日付が紙自身を指す」を、番号で指す新しい文に直した。HZ-146 に前の日の受付の資格確認（PR #1046 の臨床安全の R7・R8）を足した。`Hazard` の印と名前に HZ の番号のある #996 の試験を1つずつ照らし、HZ-001・006・007・010・114・141・145・146・560〜566 の「確かめている試験」に、`expect`・`Assert` が確かめた範囲で足した。試験の名前が「通し試験」に回しているのに通し試験がないもの（PS-V7 の控え、PS-V10・16・19・20）と、最も長い値の紙（PS-44）を「まだ確かめていないこと」に書いた。HZ-562 に、画面を離れた後の発行の知らせから患者を辿れない残りを足した。略号に、処方箋患者一覧・処方箋見本照合・処方箋要約値・処方箋画面・処方箋画面実装・通し（処方箋）・医療機関情報画面を足した。
- 2026-12-24：#996 の PR #1082 の最初のレビューの直し（`ecdce058`）に合わせた。紙の下が切れる不具合の直し方と試験（通しの PS-44・PS-V3、処方箋枠）を HZ-561・562・563 に足し、HZ-563 の「最も長い値では一度も刷っていない」を外して、紙で測っていない残り（分量の文字が2段以上の行）に書き直した。HZ-564 の「紙の保険が直された文の試験がない」を外した。HZ-114・146・560・561 に、足した画面の試験を加えた。通し試験がない項目に、回した先の #1086 を書いた。略号に処方箋枠を足した。
- 2026-12-23：#1026（検査結果への対応の画面のうち、患者を開いた側）の実装の PR #1090 で、HZ-570〜573・575・577・101 に対策と確かめている試験を足し、「#1026 で作る・直す」としていた「まだ確かめていないこと」「残る危険」を、作った画面に合わせて直した（同じ理由で HZ-574・578 の古い行も直した）。HZ-572 に、LF1 の「記録できたか分からない」知らせが黙って消える順番のうち、#1026 で直した3つと、まだ残る順番を書いた。HZ-577（タブを閉じたときの書きかけ）に、コードを読んで分かった残る危険を足した。同じ PR のレビュー（コード M1・R4、臨床安全 S1・R4、画面 U1〜U3、セキュリティ R1）の直しで、HZ-573・HZ-579 に長いメモが値と囲みを隠す経路と確認し直す窓の表が隠れる経路を、HZ-571 に「いま説明した」の時刻と失敗の後のフォーカスを、HZ-577 に［その指示を開く］とロックで書きかけが消える残る危険を足し、それぞれの対策と試験を書いた。HZ-571 の「まだ確かめていないこと」（誤記の印の後のフォーカス）と HZ-573 の「残る危険」（指示を読めていないとき）は、直して試験を足したので書き換えた。
- 2026-12-24：#1026 の PR #1090 のレビュー（画面 U4・動作確認 M3）の直しで、HZ-574 に、診察中に説明のボタンが隠れる経路と対策・試験を足し、HZ-579 に、［採取 …］で対応の欄まで送ったときの囲みと印の見え方を書いた。
- 2026-12-23：#547 の画面の実装の PR で、HZ-172〜177 と HZ-104 に画面の対策・確かめている試験を足し、「画面のチケットで足す」の記述を直した。
- 2026-12-24：#752 の実装の PR で、HZ-008・302・512・517 に、#752 の API の試験の名前を足し、HZ-001・007・010・510〜514・516・533〜536 の「画面はまだない」「まだない試験」を、作った画面と試験の名前に置き換えた（略号は「栄養指導の依頼と管理栄養士の一覧の画面（#752）」の節）。HZ-511 の帯の高さ（V-28）は撮影の見比べ、HZ-514 の理由つきの読みは画面の側だけと、確かめた範囲を書いた。HZ-516 に、ほかの受付で出した依頼の取消と引き受けが行き違ったときの残る危険を足した。
- 2026-12-24：PR #1089 のレビュー（臨床安全 S1・コード M1・画面 M1）で、HZ-511 に、下書きにもなっていない依頼の入力があるまま記録を確定する場面と、画面の対策・試験・残る危険を足した。HZ-516 に、取消の後の読み直しに失敗したときの残る危険を足した。
- 2026-12-24：#562（M5-08 検査漏れの抽出）の実装の PR #1076 で、`missed-lab-follow-up.md` 9節の表から HZ-223〜231 を足した。「確かめている試験」は、試験の `Hazard` の印と1つずつ突き合わせ、`Assert`・`expect` が確かめた範囲で書いた。HZ-502 を、台帳の患者で設定を使うときは後から拾う、と書き直した。HZ-202・216・221 の限界の文の置き場を「表の上に要点の1行、全文は表のすぐ下に畳まずに」に直し、HZ-220 に閉じる窓と K8 の文を足した。PR #1050 の臨床安全の推奨 R1〜R3 で、HZ-203 に拾い直した作業から前の対応が見えない残る危険と、登録し直した後に前の作業を閉じた場合を、HZ-220 に登録し直しで拾えることを、HZ-302 に `AC4_import_still_refuses_…` を足した。HZ-001・203・302・313 に #562 の試験を結び付けた。略号に検査漏れの12個を足した。HZ-526 は変わらない（一部の結果で拾えないことは HZ-227 に書いた）。同じ PR のレビューの後に、HZ-223（どの指示の結果か読めない報告）・HZ-228（取り違えた指示の作業を閉じた後）・HZ-231（登録が終わった作業の「結果を確かめた」をサーバーも止める）に対策と試験を足し、HZ-227 の V-15 の範囲を直し、略号を2つ足した。`Issue562LedgerSearchLeakTests` に誤って付いていた HZ-202 の印は外した。
- 2026-12-24：#609（患者の背景を書き出しの範囲に足す）の実装の PR で、HZ-316 を足した。HZ-302・303・304・401・402・404・407 の「確かめている試験」に、書き出しと取り込みの試験を `Hazard` の印と突き合わせて足し、HZ-301 から HZ-316 を指した。略号に3つ足した。残る危険（最後の訂正の版だけを抜いた書き出しなど）は、実装前の確かめ（PR #1104 の臨床安全）の申し送りによる。
- 2026-12-24：#1092（検査結果の取り込みと照合の画面に要る読みの追加と、閲覧の監査・医事職員への値の返し方の直し）の実装の PR で、HZ-581（結び付いていない検査結果を誰が見たかが残らない）を足した。HZ-010・HZ-520・521・522・524・528・573 に、足した読みの対策と確かめている試験を書き入れた。略号に件数引き・詳細読み・閲覧監査・読み順番・読み実装を足した。画面の側は #713 で確かめる。
- 2026-12-24：#546（M3-17）の画面の実装の PR で、HZ-601〜624 の「画面の側はまだ確かめていない」を、作った画面と試験の名前に置き換え、HZ-001・006・007・113・408 に問診の画面の試験を足した。HZ-602（QI-26 (e)）・HZ-615（QI-27）の変異の記録、HZ-623・624 の対策と試験を書いた。画面の設計の答え（#546 のコメント 3-B）から HZ-625（触っていない欄を古いまま保存し、別の職員が直した申告を戻す）を足した。略号に、問診画面API・問診面・問診確かめ窓・問診診察・問診遅れ・問診切替・問診読直・問診古い・問診栄養・問診面実装・通し（問診）を足した。
- 2026-12-24：#557（M5-03 台帳の登録の画面と、連携元の患者の検索）の実装の PR で、HZ-001・002・004・213・214・215・220・313 に、登録の入口の対策と確かめている試験を書き入れ、`care-enrollment.md` 10.3 の候補4つを HZ-232〜235 として足した。新しい4つは番号が後から決まったので、試験の `Hazard` の印は元の番号（HZ-213・215・313）のまま（各項目に書いた）。略号に「台帳登録」の10個を足した。
- 2026-12-24：#1061 の実装の PR で、HZ-107 に「確定と同時の送信で、中途データの自動の送信が黙って抜ける」を起こりうること・対策・確かめている試験・まだ確かめていないこととして足し、HZ-106 に確定と同時の送信の患者の照らしの試験と下見を通らないことを、HZ-306 に取り込みで自動の送信を止める範囲を広げたことと試験を足した（書き手は analyst でなく開発担当）。
- 2026-12-24：#658 の実装の PR #1129 のレビュー（セキュリティ・コードの必須 M1、臨床安全の必須 S1、画面の必須 U1）で、HZ-186（確定の窓で確かめた追記と違う内容が確定される）を足した。HZ-185 に、確定・取消の結果が分からないまま［やめる］を押したときに画面X の読み直しの失敗が重なりやすいことを足した（臨床安全の推奨 R1）。略号に通し（追記の保存）を足した（書き手は analyst でなく開発担当）。
- 2026-12-24：#713（検査結果の取り込みと照合の画面）の実装の PR で、HZ-582（応答が届かなかった結び付け・取消）を足し、`lab-results-import.md` 12節の #713 の候補を HZ-001・006・007・223・520〜522・524〜526・540・582 に書き入れた。HZ-223 の「主な対策がまだ働かない」を、一覧の画面ができたので外した。略号に取込画面・一覧画面・結付画面・報告画面・照合実装・通し（照合）・通し（検査漏れ）を足した（書き手は analyst でなく開発担当）。
- 2026-12-24：#713 の PR #1119 のレビュー（臨床安全 S1、コード M1、画面 U1・U2、動作確認 Q1〜Q3）の直しで、HZ-521 に、7桁の患者番号が「違う」と出る経路・前に取り消した患者を選ぶ経路・結び付いている報告で患者を探せる経路を、HZ-528 に「取り消した結び付けを、取消の事実と理由を知らずにやり直す」を足し、それぞれの対策・試験・残る危険を書いた。
- 2026-12-24：#713 の PR #1119 で、前に取り消した患者への結び付けの理由を画面で必須にした（`eb59c478`）のに合わせ、HZ-528 の「必須にしていない」を直し、サーバーでは必須にしない理由、試験、残る危険（API の直接の呼び出し、別の受付番号での送り直し、二重の登録）を書いた。HZ-521 の対策・試験を合わせ、「同一人物の疑い」の印を窓で見る試験がないことを書いた。HZ-010 に報告の画面の試験を足した。
- 2026-12-24：#546 の画面の実装の PR #1125 のレビュー（セキュリティ M1、コード M1・M2、臨床安全 M1、画面、動作確認 M1）の直しで、HZ-605 に「別の問診に替わったことを知らせない」、HZ-610 に「断られた画像の後の空の問診」、HZ-614 に「なし」に付いた詳細の扱い、HZ-625 に「保存し終えた答えが書きかけとして残る」の対策と試験を足した。HZ-611 に V-QI-11 の通し試験を足し、節の冒頭の「まだ確かめていない」から外した。略号に問診見直を足した。
- 2026-12-24：#546 の PR #1125 で、テスト担当が受入テストを 6.2a（作成と最初の添付を1つの要求にする）に合わせた後の試験の名前に、HZ-601・610・625 の「確かめている試験」をそろえた。HZ-601・610 に、最初の添付の API の受入テストと画面・通しの試験を足し、HZ-610 の「まだ確かめていないこと」に画像の移しの残りを書いた。略号に問診最初の添付を足した（書き手は analyst でなく開発担当）。
- 2026-12-24：#1057（継続管理の日数の設定の画面）の実装の PR で、HZ-223 に画面の対策と試験を足し、「日数を設定する画面がまだなく」を外して残る危険を書き直した。略号に継続管理設定画面・通し（継続管理設定）を足した（書き手は開発担当）。
- 2026-12-24：#1133 の実装の PR #1163 で、`lab-results-import.md` 12節の「HZ-528 の扱い」に沿い、HZ-528 に、取り消した検体が別の受付番号で送り直される経路と、並べを開いた後に別の報告の結び付けが取り消される経路、その対策・試験・残る危険（#1145 など4つ）を書いた。「サーバーでは必須にしていない」を同じ報告の結び付け直しに限る書き方にし、HZ-521 の対策の文も合わせた。HZ-524 に、取り直した正しい検体も手の確かめに回ることを足した。略号に送直自動・送直手・送直順番・送直書出・送直画面・送直実装を足した。
- 2026-12-24：#550（M3-20b 文書の作成と出力）の設計メモの PR #1151 で、`documents.md` 15節の候補を HZ-583〜600 として足し、HZ-001・006・007・008・103〜105・114・124・140・141・148・301〜304・519・528・540・563 に文書の分を書き足した（HZ-104・148 は 15節の一覧になく、書き足すときに加えた）。同じ PR で設計メモを v0.3 に直したのに合わせ、HZ-007・141・302・585・586・590・591・599 の対策と確かめる予定を直した（氏名の訂正の後の印刷・交付、DOC-11・20・27・36 など）。実装と試験はまだないので、試験は「確かめる予定」として受入テストの番号（DOC-xx）で書いた。領域の表の HZ-501〜599 を HZ-501〜600 に広げた。
- 2026-12-24：#550 の画面の設計の PR #1157 で、`documents.md` v0.4 に合わせ、HZ-006・007・008・110・141・519・583・587〜593・596〜599 の対策と確かめる予定を直した（生年月日の変化は職員の確かめで通さない、件数を患者の単位で数える、遅れて届いた書き込みの応答を当てない、交付の窓でも氏名を確かめる など。画面の試験は DOC-V の番号で書いた）。渡し終えた文書で「対応が要る」に数えないもの（病名の更新・生年月日の変化）を、HZ-588・HZ-590 の残る危険に足した。
- 2026-12-24：#1145 の設計の PR で、HZ-528 の残る危険の2つ（先に結び付いた送り直しが残ること、医師に前の取消が伝わらないこと）に、設計の場所と、実装がまだであることを書いた（「まだチケットがない」を外した）。HZ-520 の対策の「規則 1〜11」を、#1133 で足した12を含む形に直した。対策・試験は、実装の PR で足す（書き手は設計担当）。
- 2026-12-25：#550 の作成・確定・書き出し（A・B）の実装の PR で、HZ-583〜600 ほか文書の分の「確かめている試験」に、試験の今の名前を入れた。印刷・交付・画面の分は「確かめる予定」のまま。同じ PR のレビューの直しで、HZ-103・528・583・589・315 に、結び付け直した検査結果の取消、下書きの読みと保存の重なり、写しの見えない文字を足し、HZ-584 に写す欄の名前の残る危険を足した。文書の節の冒頭の「実装も試験もまだない」を直した。略号の ReviewFix は `Issue550ReviewFixTests.cs`。
- 2026-12-25：#561（M5-07 次回の目安による抽出）の実装の PR で、`next-visit-follow-up.md` 10節の候補15件を HZ-236〜250 として足し、HZ-202・216・217・218・219・225・552 に次回の目安の条件との関係を書き足した。受入テストの `Hazard` の印は、番号が決まる前に付けたので、元の番号（HZ-001・202・203・218・219・225・226・301・302・313）のまま。画面の設計が先のもの（いまの目安の表示、閉じた後の案内、管理栄養士の案内、表の上の1行）は、項目ごとに「まだ確かめていないこと」に書いた。略号に「目安抽出」の10個を足した（書き手は開発担当）。
- 2026-12-25：#561 の実装の PR #1175 のレビューの直しで、HZ-251（次回の目安で拾って閉じた作業が、その後の受診の途切れを隠す。臨床安全 S1・動作確認 Q1）を足し、HZ-203 に抑えに使う作業の範囲を書いた。HZ-237 の「確かめている試験」に、「予約あり」で閉じた予約がなくなったときの規則だけが効く試験を足し、前に挙げていた試験が別の規則でも通ることを書いた（コード M1・臨床安全 S2。書き手は開発担当）。
- 2026-12-25：#1145 の実装の PR で、HZ-528 に、取り消した後に残る報告の知らせと、医師の画面（検査結果・確認済みの窓・検査結果の確認待ち・取消の知らせ・過去の記録）に出す前の取消の対策・確かめている試験・残る危険を書き、「実装がまだ」を外した。HZ-501・524・525・555・572 に、同じ PR の対策と試験を足した。略号に残送の試験を足した（書き手は analyst でなく開発担当）。
- 2026-12-25：#1173 の実装の PR で、HZ-110 に、下書きを破棄した後に同じ画面で書き直した文が消える起こり方と、その対策・確かめている試験・残る危険を足した（書き手は analyst でなく開発担当）。同じ PR #1191 のレビュー（コード M1、臨床安全 S1・K1、セキュリティ M1・R1、動作確認 Q1）を受けて、HZ-187（確かめた下書きと違う下書きを破棄する）を足し、HZ-102 に、画面が消えた後に届いた応答の扱いを足した。
- 2026-12-25：#1126（栄養指導の記録の画面）の実装の PR で、`nutrition-records.md` 15.15 の案 (i)〜(p) を HZ-701〜708 として足し、HZ-517 の対策（「取消（未確かめ）」を未読の一覧だけに出す）を札・参照のタブにも出すことに直し、HZ-518・530〜532 に画面の対策・試験・残る危険を足した。HZ-001・006・007・010・110・515・516・519・529 には、#1126 の画面と API の試験の名前を各行に書き分けた。テンプレートの呼び出し（HZ-104・172・175・176・177・530）に、栄養指導の下書きの対策と試験を足した。同じ PR（#1160）のレビューの必須（コード M1〜M3、臨床安全 S1〜S3、画面 U1・U2・U4）を受けて、HZ-104 に別のタブで先に確定・破棄されていた場面、HZ-110 に読み直しを待つ間の欄、HZ-519・531 に問診と一緒に残っているときの文、HZ-532 に左の「依頼」の段を足し、HZ-707 の試験の記述を直した。同じ PR の画面の確認の必須 U8・U9 を受けて、HZ-104 に版を切り替えたときの見出し、HZ-532 に「依頼なし」の注意が見える所まで送ることと帯の件数を足した。
- 2026-12-25：#1183（記録の下書きの保存・確定で、版・試みを名指しする）の実装の PR #1208 で、HZ-104 に、見ていない別の下書きに保存・確定が届く場面と、その対策・確かめている試験・まだ確かめていないことを足した（書き手は analyst）。同じ PR のレビューを受けて、HZ-104 に、断られたことの知らせが面の外に隠れる場面の対策と試験を足し（画面の確認 U1）、確定のボタンの2度押しで見ていない下書きの窓が開く場面の対策と試験を足し（同 U4）、HZ-110 に「保存できなかった入力」の対策・試験・残る危険を足して、「別の画面で破棄された下書きに書いた文は欄から消える」という古い項目を置き換えた（臨床安全の推奨 R1。書き手は開発担当）。
- 2026-12-25：#1169 の実装の PR #1204 で、`lab-result-followups.md` 15節に沿い、HZ-572 に同じ検体かもしれない別の報告の取消を担当が知らないまま連絡する経路・対策・試験・残る危険を、HZ-528 に取り下げでなく結び付けの取り消しを案内する対策を、HZ-546 に完了の止めが外れる害・窓の対策・戻し方を足し、対応の担当に疑いが出ないという #1145 の残る危険を直した。
- 2026-12-25：#1169 の PR #1204 のレビュー（コード M1、画面 U1・R2、セキュリティ R1、臨床安全 R1・R2）の直しで、HZ-546 の「残せば対応済みにできないまま止まる」を、残っている報告に関わる医師の誰かが記録するまでに限り、ほかの医師の記録で外れることと、知らせの文の試験を足した。HZ-528 の「残る危険（#1145）」の途中に入っていた #1169 の対策と試験の2行を、残る危険の後へ移した（文は変えていない）。
- 2026-12-25：#1086（処方箋の画面の通し試験の残り）で、HZ-146・560〜565 に通し（処方箋残り）の試験を `expect` が確かめた範囲で書き、「回した先がない」「#1086 に入っていない」の記述を直した。PR #1082 の R8 を再現し、HZ-561・562 に直っていない不具合として書いた（書き手はテスト担当）。
- 2026-12-25：#561 の画面の実装の PR #1202 に合わせ、欄の旧い名前を「閉じた後も残っている患者」に替え、HZ-236・240・243・244・245・247 の「画面の設計が先」を画面の対策と試験の名前に置き換えた。HZ-219・220・225・231 に閉じる窓の対策と残る危険を、HZ-006・007・202・203・301 に試験の名前を足した。略号に #561 の画面などの8個を足した（書き手は analyst）。
- 2026-12-25：#1207（開く理由の窓のすり替わり）の実装の PR #1214 に合わせ、HZ-006・561・562 の「直っていない不具合」を外し、HZ-562 に対策・確かめている試験・残る限界（保険の窓、本物のサーバーでの通し）を書いた。略号に理由の窓受入・理由の窓実装を足した（書き手は analyst）。
- 2026-12-25：#546 の試験の PR #1213 に合わせ、HZ-611・623 に同時の試験を書き、「同時の試験はない」の記述を置き換えた。HZ-611 の V-QI-11 の試験の名前と範囲を直し、アレルギーと服用中の薬が両方変わると 1366×660 で血圧の値が面の外に出る不具合（直していない。#546）を残る危険に書いた。節の冒頭の V-QI-10 の記述を直し、略号に問診同時を足した（書き手は analyst）。
- 2026-12-25：#1138（診察の記録の確定へ進む保存を待つ間に書き足した文が消える）の実装の PR #1221 に合わせ、HZ-186 に元の記録とその訂正の起こりうること・対策・確かめている試験を足して見出しを広げ、「元の記録の確定は確かめていない」の記述を外した（起こる場面と守り方が追記と同じなので、行を分けない）。HZ-104 に断られた理由の知らせ、HZ-110 に読み直しを待つ間に書いた文の対策と試験を、HZ-187 に試験を1つ足した（書き手は analyst）。
- 2026-12-26：#546 の画面QS（問診の項目の設定）の実装の PR #1238 に合わせ、`questionnaire-intake.md` 17.19 の8 の候補 QS-a〜e を HZ-626〜630 として足した（試験の名前にある QS-a〜e は、この順でこの番号に当たる）。HZ-610・612・624・625 に、項目の設定・項目の名前・項目の一覧の読み直しの対策と試験、まだ確かめていないことを足し、略号に問診項目設定など6個を足した（書き手は analyst）。同じ PR で、HZ-628 に札の文の試験を足し、「試験はない」の記述を外した（書き手は開発担当）。レビューの指摘の直しで、HZ-610 に書いていない「あり」を選ばせない対策と試験、HZ-626 に直した入力が消えない試験、HZ-628 に2つの文が見える対策と試験を足した（書き手は開発担当）。
- 2026-12-26：#550 の C（印刷・交付・見直しの時期）の実装の PR で、`documents.md` 22.2・22.3 に沿い、HZ-528・540・585・586・589〜592・596・598 に対策・起こりうること・残る危険を、HZ-587・588・595・597 とあわせて確かめている試験を足した。HZ-528 に、記録の版の印刷（まだ作っていない）では取消の知らせに引用した版も印刷の有無も出ないことを書いた。ほかの項目（HZ-006・114・583・584・593・594・599・600 など）の「印刷・交付・画面はまだない」は、次の行で直した（書き手は開発担当）。
- 2026-12-26：同じ PR で main（#1199・#546・#1138）を取り込み、HZ-528・589 の文を、2回目の取消の知らせが前の結び付けの医師にも出る形に合わせた。#1199 と印刷・交付が重なる場面の試験がまだないことを HZ-589 に書いた。印刷・交付がまだないと書いていた HZ-001・006・007・008・103〜105・110・114・124・140・141・301〜304・563 を今の状態に直し、画面のほかの「確かめる予定」を試験の名前に置き換えた。HZ-148・519 は、記録の版の印刷（#550 の D）がまだないことに直した。文書の節の冒頭を直し、HZ-583・584・594・599・600 に印刷・交付・件数の試験を、HZ-593・599 に画面がまだないことを足した（書き手は analyst）。
- 2026-12-26：同じ PR でテスト担当が足した試験（573180b1）に合わせ、HZ-104 の同時の印刷と、HZ-589 の2回目の取消の知らせに渡した版・写しだけの版が出ることを、「まだ確かめていないこと」から「確かめている試験」へ移し、HZ-589 に残る範囲を書き直した。#550 の C の試験に付いた HZ の印と一覧を照らし、HZ-006・308・528・583・585・588・590・592・595・596 に抜けていた試験を足した（書き手は analyst）。
- 2026-12-26：#1177（今日の予約がある患者を C2 で拾わない）の実装の PR で、HZ-001・202・203・218・219 に対策・確かめている試験・残る危険を足した。HZ-218 に #559 の報告 2.3節の架空の100人の結果を写し、「集団での拾いすぎは数えていない」の記述を置き換えた。略号に当日の予約の4つを足した（書き手は開発担当）。
- 2026-12-26：#1201（下書きが替わった直後に［下書きを破棄する］を押すと、見ていない下書きを破棄しうる）の実装の PR で、HZ-187 に、窓を開く前に替わる順番・対策・確かめている試験・残る危険を足した。同じ PR で扱った PR #1221 の申し送りとして、HZ-102 に画面が消えた後の保存・破棄・読み直しを送らないこと、HZ-110 に先に終わった保存の文を消さないことと書き直しの応答を待つ間の文、HZ-186 に変換の途中の通し試験と、確定へ進む保存に時間切れがないこと（本番前）を書いた（書き手は analyst でなく開発担当）。
- 2026-12-26：PR #1226（#550 の C）の最初のレビューの直しで、HZ-586・598 に紙の行が数値の途中で割れることと対策・確かめている試験・残る限界を、HZ-590 に文書の番号が別の患者の紙と同じになることと対策を、HZ-600 に写しを断った記録の試験を、HZ-308 に設定の変更の理由の往復の試験を足した（書き手は開発担当）。
- 2026-12-26：#531 の残りの試験の PR #1240 に合わせ、HZ-134 の「確かめている試験」を API と画面の試験の名前・確かめた範囲に書き分けた。予約が予約済みに戻ることと、画面の試験がないという記述を外し、会計連携の送信の状態の比べ・自動の会計済み・画面に出た形を「まだ確かめていないこと」に残した（書き手は analyst）。
- 2026-12-26：#550 の D（記録の版の印刷）の実装の PR で、`documents.md` 23.3 の行（HZ-528・596・541・522・589・148・519・301〜304）を反映し、確かめている試験を足した。HZ-103・583・590・600 にも、D の試験の印に合わせて試験の名前を足した。「記録の版の印刷はまだ作っていない」の記述を外した（書き手は開発担当）。
- 2026-12-26：#1228 の通し試験の PR #1251 に合わせ、HZ-253 の「列の見出しの通し試験がない」を V-52・V-53 で確かめた範囲と残りに書き直し、HZ-202・227・254〜260 に V-52・V-54・CASE-02 の確かめた範囲を足した（書き手は analyst）。
- 2026-12-26：#546 の残り（画面の PR #1125・#1213・#1214・#1238 のレビューの推奨と不具合）の PR で、HZ-605・623 に読みの途中の別の患者への結び付け直しの対策と試験、HZ-606 に書き写しが残ることの知らせ、HZ-610 に開いた直後の入力とフォーカスを足し、HZ-611 の 1366×660 の不具合を直した記述に替えた。HZ-624・625 の「試験はない」を試験の名前に置き換え、HZ-629・630 に対策と試験を足した。略号に問診後続を足した（書き手は開発担当）。同じ PR の最初のレビューの直しで、HZ-630 に、問診が替わった・断られた後の注記の対策と試験を足した。
- 2026-12-26：#531 の訂正・取消の画面の PR #1259 に合わせ、`preinterview.md` 15.11 の候補を HZ-104（PI-H7）・131（H1・H6・H8）・132（H4 の訂正の側）・133（H2・H3）・181（H6）・182（H3）に足し、HZ-133 の「訂正・取消の画面はまだない」を外した。HZ-104 に、新規の予診の応答が届かず値を変えて送り直して2件になる危険を足した（一覧になかったもの。場面と守り方が同じなので番号を分けない）。あわせて PR #1240 のレビューの申し送りで、HZ-131 の古い件数の記述を直して PI-10 の試験を足し、HZ-132 に端末の時間帯で「測った日時」がずれる危険を、HZ-134 に［診察待ち］の絞り込みの試験がないことを書いた。PI-H4 の範囲を消す・広げる側は設定の画面の PR、PI-H5 は #1244 で書く。略号に予診訂正受入など5つを足した（書き手は analyst）。同じ PR の最初のレビューの直しで、HZ-104 に、409 の後の2度押しで見ていない版へ送られる場面の対策・試験と、記録せずに閉じた後の並びの読み直しを足した（書き手は開発担当）。
- 2026-12-26：#550 の E1（記録の版の印刷の窓と、結び付けの取消の知らせ）の実装の PR で、HZ-006・007・148・519・528・541・572・583・589・590・596 に対策・確かめている試験・残る危険を足し、記録の版の印刷の「画面はまだない」を外した。PR #1237 のレビューの申し送りで、HZ-528 に逆向きの誤り（誤って取り消している間に刷った紙）を、HZ-301 に見分けられない細工2つを、HZ-001・301・519・583・589・596 に D の試験の印に合う試験の名前を足した。文書の画面（E2）はまだない（書き手は開発担当）。
- 2026-12-26：#531 の管理栄養士の入口（画面P）の PR で、HZ-131 に栄養指導の一覧から予診を開く入口の取り違え、HZ-006 にその参照、HZ-104 に2度押しの数え直しと守りの限り（1秒を超えた押し・指の2度押し）、HZ-133 に過去の記録の空の表示を足した。略号に予診栄養実装を足した（書き手は開発担当）。
- 2026-12-26：#546 の残り（保存の結果が分からないときと、取り消し・ロックの後の知らせ）の PR #1284 に合わせ、HZ-006 に保存の結果の知らせとロックの後の知らせの対策・試験・残る危険（知らせが患者を書かず、別の患者を開くと消える）を、HZ-605 に書きかけの間に取り消された後の知らせの対策・試験と、通し試験がないことを足した。略号に問診保存結果受入・問診保存結果実装・問診ロック受入を足した（書き手は analyst）。
- 2026-12-27：#550 の E1 の PR #1282 のレビューの直しで、HZ-006・007・519・528・589 に、窓が読む版の照らし・知らせの見える場所・4欄のほかに紙に刷られる中身・太字の試験を足し、HZ-589 の残る危険に、取り消した後・結び付け直した後の印刷が「印刷の記録がない版」と出ることを書いた（書き手は開発担当）。同じ PR の動作確認の推奨の直しで、HZ-006 に、留めた知らせが継続管理の「この作業の患者」を隠す場面の対策・試験・残る危険を足した。
- 2026-12-27：#1244（測定の項目の名前を変えない）の実装の PR で、`preinterview.md` 17.8 の候補を HZ-188（NM-H1。15.11 の PI-H5）・HZ-189（NM-H2）・HZ-190（NM-H3）として足し、HZ-135 に取り込みの名前の書き換え（NM-H4）を足した。PR #1250 のレビューの推奨（臨床安全 R3・R5・R6、コード R3、セキュリティ R2・R3・R6）の残る危険を書いた（書き手は開発担当）。
- 2026-12-27：#531 の測定の項目の設定の画面（MS）の実装の PR で、`preinterview.md` 15.11 の PI-H4 の残り（範囲を消す・広げる・古い範囲で戻す）を HZ-132 に、画面の対策と試験を HZ-188〜190 に、訂正の途中で項目が使われなくなる場面を HZ-133 に足した。略号に測定設定受入・測定設定実装・通し（測定設定）を足した（書き手は開発担当）。
- 2026-12-27：#823（予約一覧の器への載せ替え）と #1273（同じ日の予約の知らせの後の続けての押し）の PR で、HZ-010・HZ-201・HZ-205・HZ-206 に対策と試験の名前を足し、HZ-010 に確かめていないこと（Windows の字体とスクロールバー）を足した（書き手は開発担当）。
- 2026-12-27：#1287（画面の利用者とセッションの利用者の照合）の実装の PR #1329 に合わせ、HZ-112 に別のタブで利用者が替わる危険（SM-H1〜H3）を、HZ-102 に同じタブで利用者が替わったときの対策を、HZ-110 に別のタブでのログインで入力が失われる場面を、HZ-003 に登録の応答を見ないまま画面が終わる場面を足した。HZ-102 の #309 の通し試験は、照合が先に断るようになったので、作成者の照らし（403 `not-draft-author`）の根拠から外し、API の試験と SU-19 に付け替えた（書き手は analyst）。
- 2026-12-27：#1310（受付一覧の会計連携の内訳と列の置き方）の PR #1324 で、HZ-001・HZ-010・HZ-107・HZ-146・HZ-501 に、10列の並び・会計連携を覆わない留め方・内訳の数え方の対策と試験を足し、古い記述（12列、会計連携の列は区画の右の外、性別は帯に出ない、留まらない幅の値）を直した。HZ-107 に、右の端まで送ると最初の字が1字以上隠れうることと 1366 より狭い幅で列が隠れることを、HZ-010 に、1093×614 で会計連携の列が隠れる幅と、高い行を縦に送って読むことを書いた。幅の値は、この PR の版（6d17ed828）で通し試験を流して測った。HZ-108 は、名前の変わった試験の引用だけを直した（書き手は analyst）。
- 2026-12-27：#820（患者の画面の器への載せ替え）の PR #1315 の動作確認の必須 M2 の直しで、HZ-406 に、［変わりない］の2度押しで別の薬の最終確認の日が変わる場面の対策・試験・残る危険を足した（書き手は開発担当）。
- 2026-12-27：#550 の E2a（文書を書く画面）の実装の PR で、HZ-104 に、`revision` が偶然同じ別の下書きが保存・確定される場面（#1306）と、記録の版を刷る間に状態が変わる場面を足し、HZ-006・007・008・101・110・186・583・585・586・589・593・595・597・599・600 に書く画面の対策・試験・残る危険を足した。「画面はまだない」を「渡す画面はまだない」に直した（書き手は開発担当）。
- 2026-12-27：同じ PR #1318 のレビューの直しで、HZ-593 に写した選択の欄、HZ-587・597・110 に全角で届いた検査値、HZ-006 に別のタブでのロックの後の 403 を足した。HZ-584・587・588 に書く画面の行を足し、HZ-588 に予診の知らせが文書に触れないこと、HZ-105 に画面からまだできない取消・破棄を残る危険として書いた。文書の節の冒頭・HZ-008・589・593 の「画面はまだない」「この PR ではしていない」を今の状態に直した（書き手は開発担当）。
- 2026-12-28：同じ PR #1318 の動作確認 Q2 の直しで、HZ-110 に、［読み直す］の後に自動の保存が動き直さない場面と、対策・試験・残る危険を足した（書き手は開発担当）。
- 2026-12-28：#1361（保存できた後も「保存できませんでした」が残る）の実装の PR で、HZ-110 に、保存の失敗の知らせが残る・早く消える場面と、対策・試験を足した（書き手は開発担当）。同じ PR #1372 のレビューを受けて、保存を断られた後に「保存しています…」が残る場面を足し、「まだ確かめていないこと」に、先に出ていたほかの操作の知らせが保存の失敗に替わることを足し、自動の保存の試験がないという古い行を外した。
- 2026-12-28：確定へ進む保存を待つ間にほかの窓が重なる不具合の直し（#1296、PR #1344）に合わせて、HZ-191（見ていない確定の窓で確定する）を足し、同じ形が残る処方・検査の指示・栄養指導の依頼と文書の確定（#1322）を残りとして書いた。略号に確定重なり受入・確定重なり実装を足した（書き手は analyst）。
- 2026-12-30：#1322（処方・検査の指示・栄養指導の依頼・文書の確定の窓を、ほかの窓に重ねない）の PR #1447 に合わせて、HZ-191 の対策の範囲を広げ（処方の取消・栄養指導の記録の破棄を含む）、「残り」の2項目を対策・試験に移し、窓を開かずに終わったときの知らせと、残る危険3つを足した。HZ-185 に、保存が終わった後も離れる前の確かめが「失われます」と書き続ける場面と対策を足した。略号に指示重なり受入・指示重なり実装・離れる重なり受入・文書重なり受入・指導重なり受入を足した（書き手は analyst）。
- 2026-12-28：#825（継続管理の画面の載せ替え）の PR #1349 のレビューの直しで、HZ-006 の試験の画面の大きさを直し（1366×768 と 1366×660）、HZ-010 に ↑ で戻ったときに氏名が見出しに隠れる場面を足し、HZ-213・214・215・220 に既にある対策と試験を結び付けた（書き手は開発担当）。
- 2026-12-28：#550 の E2b（文書の一覧・窓口・訂正・取消の画面）の PR #1374 のレビューと動作確認の直しで、HZ-592 に、交付の送り直しに「記録済み」と返った後に版が替わっていた場面を、HZ-006 に、確かめ直しを待つ間に別の患者・別の文書へ移る場面を足し、HZ-007・186・589・590・591・599 に新しい試験を結び付けた。試験と確かめた危険の結び付けの誤り（HZ-586・590・593）と、「渡す画面はまだない」など画面ができる前の記述を直した。HZ-589 に、訂正の確定の窓が2つ以上前の版の交付を書かないことを、残る危険として書いた（書き手は開発担当）。
- 2026-12-28：#1330（台帳を読み直せない間の「レセコンに入れないで」の注意と、送っている間の窓）の実装の PR で、HZ-107・HZ-106 に対策・試験・残る危険を足し、HZ-107 の「まだ確かめていないこと」から、直した2つの場面・送っている間・［削除を照会する］の後の3つを外した。略号に中途停止注意受入を足した（書き手は開発担当）。
- 2026-12-29：#1302（患者の基本情報に本日の受付を出す）の PR #1425 に合わせて、HZ-193（今日の受付に気づかず、別の診療科で2つ目の受付を作る）を足し、HZ-001・004・006・007・101・107・108・165・201・204・206 に対策・試験・残る危険を足した。HZ-145 は、患者で絞って本日の受付を読む口ができたので、添え書きがない理由の古い記述を直した（添え書きはまだない）。略号に本日受付API など5つを足した（書き手は analyst）。同じ PR のレビューの直しで、HZ-193 に、知らせが見えていない間の押しを受けない対策と試験、まだ直していない2つの動き（予約の 409 の後に読み直さない、使い終わった予約の段がまた開く）を足した（書き手は開発担当）。
- 2026-12-29：#1402（「進む」で前の利用者の患者と入力が復元されて見える）の実装の PR で、HZ-112 の「まだ確かめていないこと」にあった場面を、起こりうること・対策・試験に移し、残ることを書いた（書き手は開発担当）。同じ PR #1413 の動作確認の必須 M1 の直しで、復元の瞬間に離れる前の画面が一瞬描かれることへの対策（離れ始めたときの覆い）と試験を足した。
- 2026-12-29：#1086（処方箋の画面の通し試験の残り）で、前の日の受付の場面（PS-V11 (a)(c)・V16・V19・V20）を、手元の DB の日時を過去へずらして本物のサーバーで一度だけ確かめ、「本物のサーバーとつないだ試験はない」の記述を「繰り返し流れる試験はない」に直した。HZ-146 と HZ-561 に今日の受付の通し試験を足した（書き手はテスト担当）。
- 2026-12-29：#550 の E2c（管理者の文書の設定の画面）の実装の PR で、HZ-586 に、別々の検査会社の項目が2つある欄・今の対応を見ずに選び直す・先に直された対応の上書きの3つの場面を足し、HZ-110・190・590・592・594 に試験を結び付けた。文書の節の前書きの「渡す画面と設定の画面はまだない」を直した。レビューの直しで、HZ-584 に、様式の欄の名前・役割・選択肢の言葉を直した後の写しの場面・対策・試験を足し、残る危険を今の事実に替えた（書き手は開発担当）。
- 2026-12-30：#1322 の PR #1447 のレビューの直しで、HZ-185 に、保存していない追記の欄が消えただけで「保存できました」と出る場面と対策・試験・残る危険を足した。HZ-191 の知らせの場所（処方・取消はそのカードの中）と低い面での送り方を対策に書き、文書・診察の記録・処方の訂正の下書きの知らせの試験と、通し試験を結び付けた。略号に文書重なり実装・通し（確定の知らせ）を足した（書き手は開発担当）。
- 2026-12-30：#1364（診察画面の前回の記録・処方）の実装の PR #1459 の最初のレビューの直しで、HZ-122 に、読んだ後の取消・訂正の知らせが面の外に出て見えない場面の対策・試験（PV-30）と残る危険を足し、HZ-139 から指した。HZ-197 に、前の日の受付の処方を本日訂正する流れを動作確認で一度だけ通したことと、繰り返し流れる通し試験がないことを書いた。HZ-141 の行の指し先を直した（書き手は開発担当）。同じ PR の再確認の直しで、HZ-122 に、知らせの［読み直す］の後のフォーカスの通し試験を結び付け、HZ-199 に、面を送った直後の押しが守りの対象でないことを残る危険として書いた。main に先に入った #777 の HZ-194 と番号が重なったので、この PR で足した HZ-194〜198 を HZ-195〜199 に付け直した（付け直す前のレビューのコメントは古い番号のまま）。
- 2026-12-30：#1409（患者を選ぶ一覧で、画面の側から行を選ばない）の PR #1467 に合わせて、HZ-015 の題と中身を、受付一覧のほか、患者を探す・予約一覧・レセコンの受付・訂正の確かめ待ちに広げ、HZ-001 とともに対策・試験・残る危険を足した。両方の「まだ確かめていないこと」から、先頭の行を選ぶ動きの記述を外した。HZ-201 の試験の名前を1つ、変わった後の名前に直した（書き手は analyst）。
- 2026-12-30：#1476（待つ間に打ち直した後に届いた、前の条件の結果へ進めない）の実装の PR で、HZ-015 に起こりうること・対策・試験・残る危険を、HZ-001 に対策を足した。HZ-015 の、実装と違う記述（会計連携から戻ったときも開いていた受付を選び直す）を直し、画面の側から選ぶ患者1人の中の一覧に、抜けていた2つを足した（書き手は開発担当）。
- 2026-12-30：#1351（断られた訂正の後に「基本情報を訂正しました」と出る）の実装の PR #1452 で、「断られたのに訂正できたと思い込む」を HZ-009 に置いた。同時の変更と版の照合という同じ場面・同じ対策で起き、害（誤った識別情報・連絡先）も重なるので、新しい項目は作らず、見出し・起こりうること・害を広げた。対策・試験・残る危険を足し、HZ-007 に遅れて届いた応答の試験を、HZ-008 に通し試験のある範囲とない範囲を書いた（書き手は開発担当と analyst）。
- 2026-12-30：#1464（検査の指示：確定の準備で読み直した版だけを当て、別の画面で保存した内容を知らせなしに上書きする）の実装の PR で、HZ-186 の「まだ確かめていないこと」にあった場面を、起こりうること・対策・試験に移し、残ることを書いた（書き手は開発担当）。
- 2026-12-30：#1475（薬・病名の欄に、候補から選んでいない文字が残る間は確定へ進めない）の実装の PR で、HZ-901 を足し、HZ-114・HZ-128 から指した（書き手は開発担当）。初めは HZ-199 としたが、同じ日の PR #1459（#1364）が HZ-195〜199 を使うので、最初のレビューの直しで付け直し、領域の表に HZ-901〜999 を足した（付け直す前のレビューのコメントは古い番号のまま）。同じ直しで、409 の後の［今の版をもとにやり直す］と、低い画面で候補を見せる対策・試験、ロックで打った文字が消える残る危険を足した。
- 2026-12-31：#1391（断られた訂正を送り直すと、触っていない欄の相手の直しが前の値に戻る）の実装の PR で、HZ-009 の「まだ確かめていないこと」にあったこの場面と、帯2に前の「訂正しました」が残る場面を、起こりうること・対策・試験に移し、残ることを書いた（書き手は開発担当）。
- 2026-12-31：#1415（検査結果・結果への対応の載せ替え）の PR #1574 のレビューの直しで、HZ-570 に、指示を選ぶと並びが動き、2度押しで別の指示が開く場面の対策・試験・残る危険を、HZ-574 に、5件目からの指示が隠れる場面の対策・試験・残る危険を、HZ-573 に、知らせが下の端で切れる残る危険を足した（書き手は開発担当）。
- 2026-12-31：#1415 の PR #1574 の2回目のレビューの直し（コード M1）で、HZ-570 に、並びを下まで送った状態で閉じた指示の行が消え、2度押しで別の指示が開く場面の対策・試験・残る危険を足した（書き手は開発担当）。
- 2026-12-31：#821 の (2)（検査・病名の面の載せ替え）の実装の PR で、HZ-104 に検査の［行を消す］の2度押しの危険・対策・試験と、PR #1571 の申し送りの2点（確定の押しが失われて破棄に当たること、訂正の下書きで試していないこと）を、HZ-125・HZ-128・HZ-152・HZ-186・HZ-503・HZ-507 に、行・札・ボタンの対策と試験を足した。HZ-125・HZ-128 の「病名の画面は後のチケット」の古い記述を消した（書き手は開発担当）。
- 2027-01-01：#821 の (2) の PR #1587 のレビューの直しで、HZ-503 に、取消の窓の出し直しの文が低い画面で隠れる場面の対策・試験・残る危険を足した（書き手は開発担当）。
- 2027-01-01：同じ PR の臨床安全の再確認の必須 M1 の直しで、HZ-508 に、「取り違え」の取消の前後で看護師に伝える文が見えない場面の対策・試験・残る危険を足し、HZ-503 の残る危険の「取消の後の知らせにも残る」を、直した後の動きに合わせて書き直した（書き手は開発担当）。
- 2027-01-01：#821 の (3)（記録・確定の窓・予診・追記の面の載せ替え）の実装の PR で、HZ-006 に窓の後ろを操作できる場面を、HZ-104 に病名の修飾語の［外す］を、HZ-110 にロックの直前の入力の確かめを、HZ-113 に操作の順番の試験を、HZ-115 に確定の窓の注意の見え方を、HZ-131・HZ-133 に診察画面の予診の並びを、HZ-503・HZ-508 に検査の指示の取消の答えの見え方を足した。HZ-115・HZ-508 の残る危険のうち、直した分を消した（書き手は開発担当）。
- 2027-01-01：同じ PR #1593 のレビューの直し（コード M1・臨床安全 M1・M2）で、HZ-118 に、記録の取消の窓で取消す記録の中身が見えない場面を、HZ-125 と HZ-503 に、病名・検査の窓で患者とボタンが切れる場面を足した。HZ-110 のロックの残る危険の参照先を #312 にした（書き手は開発担当）。
- 2027-01-01：同じ PR の臨床安全の必須 M3 の直しで、HZ-118 に、取消の窓で元に戻せないことと残る指示に気づかない場面の対策・試験・残る危険を足し、HZ-503・HZ-508 から結び付けた。HZ-115 の残る危険に、確定を送っている間に現れた注意を足した（書き手は開発担当）。
- 2027-01-01：#821 の最後（面に残った古い形の載せ替え）の実装の PR で、HZ-537 の残る危険のうち、低い画面で候補の一覧が面の外に隠れることを、欄と選んでいる候補が見える位置まで面を送る形で直し、対策と試験を書いた。HZ-152 に、［取消にする］が折れたときの間隔を測る試験を、HZ-128 に、破線の下線を見る試験を足した（書き手は開発担当）。
