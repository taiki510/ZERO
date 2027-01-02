# 設計判断の記録（ADR）

後から「なぜこうしたのか」を知りたくなる判断を残す。決定済みのことは、見直す条件を満たさない限り蒸し返さない。

## 一覧

| 番号 | 題 | 状態 | 出どころ |
| --- | --- | --- | --- |
| [0001](0001-technology-stack.md) | 試作の技術構成 | 採用 | Notion 04・09（オーナー決定） |
| [0002](0002-modular-monolith.md) | モジュール分割型モノリスとモジュールの境界 | 採用 | Notion 04・10、境界の細部はM0で追加 |
| [0003](0003-business-model-as-source-of-truth.md) | 業務データモデルを正本とし、FHIR / JP Core は境界で変換する | 採用 | Notion 04 |
| [0004](0004-multi-tenant-single-codebase.md) | 医療機関単位のデータ分離と単一のコード | 採用 | Notion 02・04・09 |
| [0005](0005-network-exposure-and-authentication.md) | 公開範囲と認証の方式 | 採用 | Notion 04・10 |
| [0006](0006-receipt-computer-integration.md) | レセコンは連携し、診療報酬計算は作らない | 採用 | Notion 03・04 |
| [0007](0007-clinical-support-layer-and-samd-boundary.md) | 診療支援層の二段の接続と、医療機器に当たりうる機能の分離 | 採用 | Notion 04・06・09 |
| [0008](0008-ai-agent-development-organization.md) | AIエージェントの組織による開発と決裁権限 | 採用 | 2026-12-01 オーナー決定 |
| [0009](0009-development-environment-and-ci.md) | 開発環境と自動検査の基本構成 | 採用 | M0で決定 |
| [0010](0010-windows-linux-vm-host.md) | 開発とCIの実行基盤を、Windows端末上のLinux仮想マシンに置く | 採用（PMの起動の仕方は ADR-0011 で、PM と担当のうち Claude Code を動かす場所は ADR-0049 で置き換え。旧クラウド方式の ADR-0046 は停止） | 2026-12-01 オーナー決定（ADR-0008 の実行場所を置き換え） |
| [0011](0011-continuous-pm-with-usage-guard.md) | PMの定例サイクルを、使用量を見張りながら続けて回す | 採用 | 2026-12-01 オーナー指示（ADR-0010 の1日3回の起動を置き換え）。PM の周の起こし方は ADR-0011 のとおり（作業 VM の `zero-pm-loop`）。Claude Code の実行先と、実行先ごとの使用量の選び方は ADR-0049 で足した（旧クラウド方式の ADR-0046 は停止） |
| [0012](0012-audit-transaction-and-hash-chain.md) | 監査ログと業務の書き込みのトランザクション、閲覧の記録の扱い、ハッシュ値の連鎖の共通方式 | 提案 | #80（T-03）、#56（OQ-01）の仮の方針 A |
| [0013](0013-database-roles.md) | DBの利用者を、テーブルの所有者（スキーマ移行用）とアプリの実行用に分ける | 採用 | M2 で決定（#79） |
| [0014](0014-tenant-settings-store.md) | 医療機関ごとの設定は、定義を持つモジュールと値を預かる設定モジュールに分ける | 提案 | #81（設計メモ `docs/specs/tenant-settings.md`） |
| [0015](0015-tenant-isolation-rls-and-query-filter.md) | 医療機関の分離を、DBの行単位のセキュリティと照会の共通フィルタの二重で守る | 採用 | M2 で決定（#78） |
| [0016](0016-m2-module-map-and-shared-kernel.md) | M2 のモジュールの切り方、共通部品、モジュールをまたぐ参照の確かめ方 | 採用 | M2 で決定（#78） |
| [0017](0017-independent-audit-cycle.md) | PMから独立した監視役を置く | 採用 | 2026-12-02 オーナー指示 |
| [0018](0018-login-entrance-protection.md) | ログインの入口の守り：接続元の決め方、回数の制限、接続元を加味したロック | 採用 | #146（設計メモ `docs/specs/authentication.md` 12節） |
| [0019](0019-design-before-build-and-verify-after.md) | 作る前の設計と作った後の確かめを工程に組み込み、担当の判断で道具を使わせる | 採用 | 2026-12-02 オーナー指示（ADR-0008 の品質の支え方を補う）。画面設計担当の範囲は ADR-0047 で広げた |
| [0020](0020-agent-credential-exposure.md) | 無人のエージェントに、Claude と GitHub のトークンを読み出させない | 採用 | #149（Claude Security F5） |
| [0021](0021-stale-state-table-cleanup.md) | 保存期間のない状態の表の片付けは、実行用の利用者が、絞り込みのポリシーの内側で行う | 採用 | #188（設計メモ `docs/specs/login-source-cleanup.md`） |
| [0022](0022-patient-identifiers-and-demographic-versions.md) | 患者の識別子を内部のIDと職員が使う患者番号に分け、基本情報は追記だけの版で持つ | 提案 | #87（設計メモ `docs/specs/patients.md`） |
| [0023](0023-visit-flow-modules-and-state-linkage.md) | 受付・診療録・会計連携のモジュールと、モジュールをまたぐ状態の連動（同じトランザクションで公開メソッドを呼ぶ） | 提案 | #243（設計メモ `docs/specs/visit-flow.md`） |
| [0024](0024-record-drafts-and-finalized-versions.md) | 診療録の下書きと確定した版を別の表に持ち、確定した版を表の権限で守る | 提案 | #243（設計メモ `docs/specs/visit-flow.md` 5.2節） |
| [0025](0025-agents-out-of-pm-cycle.md) | 担当を、PMの周から切り離した別のプロセスで動かす | 採用（時間の上限・連続運転の待ち・止まりの通知は ADR-0030 で改めた） | オーナーの指示（2026-12-04） |
| [0026](0026-verification-weight-by-promises.md) | 確かめの重さを、変更が作る・変える約束で決め、リスクAの実装前の確かめを2段に分けて試す | 採用（2段の確かめは #622 で標準にした。決定3の画面の部分は ADR-0047 で置き換えた） | オーナー判断（2026-12-03・12-04、#228。ADR-0019 の一部を変える） |
| [0027](0027-care-support-layer-placement.md) | 診療支援層の置き場所と、本体の診療の情報を FHIR の口からだけ読む決まり | 提案 | #273（設計メモ `docs/specs/care-followup.md`） |
| [0028](0028-tenant-export-format-and-scope.md) | 医療機関単位の書き出しの形と、監査ログ・認証のデータの扱い | 提案（決定7の取り込みの流れは ADR-0069 で改めた） | #274（設計メモ `docs/specs/tenant-export.md`） |
| [0029](0029-patient-name-parts.md) | 患者の氏名は1つの文字列を正本のまま残し、姓・名の分け目を任意で足して文字列と食い違えないよう DB で縛る | 提案 | #305（設計メモ `docs/specs/patient-name-parts.md`） |
| [0030](0030-agent-supervision.md) | PMが動いている担当を監督する：任せ方、様子の見える化、見張りがPMを起こす、連絡と区切り、使用量の段階 | 採用 | オーナーの指示（2026-12-05、#311・#319・#320。ADR-0025 の一部を改める） |
| [0031](0031-appointment-state-and-encounter-link.md) | 予約は Reception に置き、状態と中身を追記だけの出来事で持ち、受付の `appointment_id` と複合の外部キーで同じ患者を守る。「受診あり」の正本は取り消していない受付 | 提案 | #306（設計メモ `docs/specs/appointments.md`） |
| [0032](0032-patient-background-ledger-and-reread.md) | アレルギー・既往歴・他院の処方薬を、件の版と区分の台帳の追記だけで持ち、版を行の ID で照らす。開いたままの画面は決めた契機で読み直す | 提案 | #89（設計メモ `docs/specs/patient-background.md`） |
| [0033](0033-standard-read-api-placement-and-client-scopes.md) | 本体の標準 API（FHIR R4）の読みは `Zero.Modules.FhirApi` に置き、同じプロセスの診療支援層は Kernel の読みの口から FHIR の JSON で読む。HTTP の口は M6 まで開けず、認可はクライアントに固定した範囲（SMART の書き方）と操作した職員の確かめの組 | 提案 | #308（設計メモ `docs/specs/fhir-read-api.md`） |
| [0034](0034-standard-read-batch-and-audit-unit.md) | 本体の標準 API の読みを、患者ごとの読みを並べた束（FHIR の batch）でまとめ、1件の読みと同じ応答・同じ監査にする。まとめて読む公開の口は FhirApi だけが使える型に分ける | 提案 | #417（設計メモ `docs/specs/fhir-read-batch.md`） |
| [0035](0035-receipt-visit-ownership-and-send-trigger.md) | レセコンの受付の持ち主を医療機関ごとの設定（`zero`・`receipt_system`）で1つに決め、ZERO の受付とは BillingLink の結び付けで対応させる。照会で見つけた受付は医師・診療科・受付時刻を比べてから受理と読み、違えば「相違」 | 提案 | #423（設計メモ `docs/specs/billing-link-m3.md`。#275 の結果） |
| [0036](0036-orders-module-masters-and-record-finalize-link.md) | 処方を指示のモジュール（Orders）に置き、医薬品・用法のマスタを医療機関ごとの版で持ち（アプリは読むだけ）、処方の下書きが残る受付の記録の確定を止める | 提案（決定3の不変条件の範囲は ADR-0041 で狭めた） | #421（設計メモ `docs/specs/prescriptions.md`） |
| [0037](0037-record-voiding-discard-and-encounter-after-voiding.md) | 記録の取消・下書きの破棄を追記だけの表に持ち、記録がすべて取消された受付は状態を変えずに印を出し、取り消せるようにする | 提案 | #422（設計メモ `docs/specs/record-corrections.md`） |
| [0038](0038-background-jobs-in-process-per-tenant.md) | 背景の処理は同じプロセスの中で、医療機関ごとに作業の単位を分けて動かし、職員の操作と同じ手順・同じロックの順を通す。自動の操作の主体は台帳に種類で残す | 提案 | #434（設計メモ `docs/specs/billing-automation.md`） |
| [0039](0039-order-masters-referenced-not-exported.md) | 医療機関の書き出しでは処方のマスタを書き出さず、版を出典と版で参照し、取り込み先の ZERO が持つマスタから読み込む | 提案（決定2の目録を外から足す口は ADR-0071 で改め、決定3の読み込みのトランザクションは ADR-0069 で改めた） | #447（設計メモ `docs/specs/tenant-export.md` 15節） |
| [0040](0040-fhir-interchange-placement-and-validation.md) | FHIR / JP Core の往復変換は `Zero.Modules.FhirApi` に置き、検証器は試験の部品だけの依存にする。正規URLは Kernel の1つの定数から組み立て、独自の拡張・コード体系は版の種類と同一人物の疑いの印の2つに限る。記録は版ごとの DocumentReference と Provenance で、取消は `entered-in-error` と NULLIFY で表す | 提案 | #307（設計メモ `docs/specs/fhir-interchange.md`） |
| [0041](0041-prescription-correction-and-cancellation.md) | 処方の取消を追記だけの表に持ち、破棄は列のまま試みの番号と部分の一意の索引で守る。訂正の下書きは「診察終了」の後も作れ、記録の確定は止めないが会計連携の送信は止める。処方をすべて取消した受付は中途データを削除できる | 提案（決定3の判定は ADR-0048 で病名の側に広げた） | #540（設計メモ `docs/specs/prescriptions.md` 15節。ADR-0036 の決定3の一部を改める） |
| [0042](0042-lab-orders-nutrition-requests-placement.md) | 検査の指示と栄養指導の依頼を Orders に種類ごとの表で置き、「次回の受診時」は前回の受診日で読むときに結び付け、管理栄養士の一覧は Orders が読み、検査のセットは符号で持つ | 提案 | #532・#537（設計メモ `docs/specs/lab-orders-and-nutrition-requests.md`） |
| [0043](0043-preinterview-placement-units-and-pre-examined-state.md) | 予診を Records に置き、測定の項目は単位と桁を変えない行で持ち、範囲の外の確かめを測定値の行に残し、受付の状態「予診済み」を足す | 提案 | #531（設計メモ `docs/specs/preinterview.md`） |
| [0044](0044-care-support-data-as-tenant-export-section.md) | 診療支援層の保存先を、医療機関の書き出しの部分の1つとして書き出す | 提案 | #560（設計メモ `docs/specs/tenant-export.md` 17節） |
| [0045](0045-lab-results-in-orders-and-untrusted-file-reading.md) | 検査結果を Orders に置き、外から来る結果のファイルは依存のない部品で全部を読んでから1つのトランザクションで入れる。今の形式は別のプロセスに隔離せず、隔離する時点の条件を決める | 提案 | #533（設計メモ `docs/specs/lab-results-import.md`） |
| [0046](0046-cloud-pm-with-vm-waker-and-duty-rotation.md) | クラウドセッションを仮想マシンの起こし役と当番の記録で運転する | 旧方式・停止（ローカル移行は ADR-0049） | #674・#687・#689・#691 |
| [0047](0047-ui-design-first-rules-and-periodic-walkthrough.md) | 画面は、画面の設計を先に決め、決まりに照らして確かめ、定期の通し点検で見直す | 採用 | 2026-12-12 オーナー判断（#659 の計画の採用）。#663。ADR-0026 の決定3の画面の部分を置き換え、ADR-0019 の画面設計担当の範囲を広げる |
| [0048](0048-disease-cancellation.md) | 病名の取消を追記だけの表に持ち、医師なら誰でも、取消の受付を除くどの受付からも取消せる。送った病名がすべて取消された受付も中途データを削除して閉じられる。看護師・管理栄養士は別の操作と別の口で今の病名だけを読む | 提案 | #470（設計メモ `docs/specs/diseases.md` 15節。ADR-0041 の決定3を病名に広げる） |
| [0049](0049-local-claude-runtime-and-workspace.md) | ローカルの Claude Code の実行環境を、作業・CI の VM から分ける | 採用（移行済み） | 2026-12-15 オーナー判断 |
| [0050](0050-lab-result-review-and-corrections.md) | 検査結果の確認は、結び付けを指す確認の行と、医師が見た値の版を指す項目の行で持つ。検査会社の訂正は値の版として受け、報告の識別が変わる訂正は拒んで報告に印を付ける。確認は医師なら誰でもでき、確認する医師によらない全部の未確認の一覧を置く | 提案 | #534（設計メモ `docs/specs/lab-results-review.md`。ADR-0045 の決定3・4を形にする） |
| [0051](0051-next-visit-guide-placement-and-unbooked-rule.md) | 次回の目安を Orders に下書きなしの追記だけの版で置き、「目安はあるが予約がない」を患者ごとの最新の目安と予約の日で判定する。一覧は Orders が Reception の読みで組み、目安から予約を取るときは結び付けを保存せずに照らす | 提案 | #539（設計メモ `docs/specs/next-visit-guide.md`） |
| [0052](0052-record-quotations-as-rows-with-source-and-snapshot.md) | O欄への引用は、文に写さず、記録の下書き・版に「引用の行」（出所の参照とサーバーが作る値の写し）として持つ。保存で新しい引用、確定ですべての引用を、記録の患者の今の値かで照らし、引用の後の訂正・取消は読むときの状態で示す | 提案 | #535（設計メモ `docs/specs/record-quotations.md`） |
| [0053](0053-nutrition-records-as-record-type-with-request-link-and-read-marks.md) | 栄養指導の記録を記録の種類として同じ表に足し（種類ごとの別の API と操作）、依頼への結び付けは記録の行に写しで持って2つの受付の行のロックの下で照らす。記録の結び付いた依頼は取消せず、未読は版を指す既読の行で決め、受け付けた依頼は記録か取消の確かめまで一覧に残す | 提案 | #538（設計メモ `docs/specs/nutrition-records.md`。ADR-0023 の決定5に2つの受付の行の順を足し、ADR-0042 の一覧の規則の一部を置き換える） |
| [0054](0054-questionnaire-images-in-reception-db-and-structural-validation.md) | 問診を Reception に置き、問診票の画像は DB に持つ。画像は本体で復号せず、依存のない部品で構造を確かめて付帯の情報を落とし、隔離の時点の条件を足す | 提案 | #546（設計メモ `docs/specs/questionnaire-intake.md`。ADR-0045 の決定2の条件に足す） |
| [0055](0055-encounter-manual-revert-and-list-refresh.md) | 受付の状態の手での戻しは表で決めた一つ前の段へだけ行い、会計連携の事実で止める。表示名は符号を変えずに設定で持ち、受付一覧は版を比べる読み直しで反映する | 提案 | #545（設計メモ `docs/specs/reception-list-remaining.md`。ADR-0037 の「見直す条件」に答える） |
| [0056](0056-prescription-slip-printing-issuance-and-total-quantity.md) | 処方箋は、サーバーが決めた印字の中身をブラウザの印刷で刷り、発行を処方ごとの番号の鎖で追記だけの表に持つ。投与総量は1回量・1日量と別の型で医師が入れ、医療機関の届け出た情報は Access に置く | 提案 | #541（設計メモ `docs/specs/prescription-slips.md`） |
| [0057](0057-lab-result-followups-on-reviews-with-derived-state.md) | 検査結果への対応の指示は、結び付けと根拠の確認を指す追記だけの行で持ち、状態は列に持たず事実の行から決める。完了は明示の記録で誤記の印で戻せ、訂正の印と取消の知らせは確かめの行で閉じる。対応の種類は医療機関の表に持つ | 提案 | #536（設計メモ `docs/specs/lab-result-followups.md`。ADR-0050 の決定3の取消の知らせの相手を広げる） |
| [0058](0058-billing-lab-and-nutrition-send-triggers.md) | 会計連携の中途データに、検査は「当日」の確定した指示だけを、栄養指導は確定した記録（実施の事実）だけを入れる。栄養指導の算定の項目は ZERO で選ばない | 提案 | #543（設計メモ `docs/specs/billing-medical-data.md` 12節） |
| [0059](0059-record-templates-expand-to-text.md) | 記録のひな形は、答えを文にして下書きに入れ、記録には値の列もひな形への参照も持たない。ひな形は Records に医療機関のものと職員本人のものを行で持つ | 採用 | #547（設計メモ `docs/specs/record-templates.md`） |
| [0060](0060-lab-order-facts-for-care-support.md) | 診療支援層に渡す検査の情報を、指示の日付・状態と結果の有無に限り（値と名前は出さない）、検査漏れを別の種類の作業にして指示ごとに片付きを決める | 採用 | #562（設計メモ `docs/specs/missed-lab-follow-up.md`） |
| [0061](0061-github-hosted-runners-for-public-repository.md) | リポジトリを公開し、CIを GitHub のホストランナーで動かす。グレー・該当側の機能は、コードをリポジトリに入れる前にオーナーの判断を受ける | 採用（ADR-0010 のうち、CIの実行先とセルフホストランナーに関わる部分を置き換え） | 2026-12-23 オーナー判断 |
| [0062](0062-count-only-patient-search-in-standard-read.md) | 標準の読みの口に、件数だけを返す患者の検索（読み・生年月日）を足す。患者の一覧は返さず、患者を探すのは本体の検索で行う | 提案 | #557（設計メモ `docs/specs/care-enrollment.md`） |
| [0063](0063-documents-module-template-versions-and-value-sources.md) | 文書（療養計画書・紹介状など）を新しいモジュール Documents に置き、様式は版の行で、差し込んだ値は「文書の値」と「出所の写し」の両方で持つ。出所が変わった差し込みは直すまで確定できず、印刷と交付は別の記録にする | 提案 | #550（設計メモ `docs/specs/documents.md`） |
| [0064](0064-next-visit-guide-as-service-request-and-extraction.md) | 次回の目安を計画の `ServiceRequest`（`intent = plan`、`FOLLOWUP`）で診療支援層に渡し、「予約がない」の判定は診療支援層で本体と同じ規則で組む。拾った患者は受診中断の作業の3つ目の理由にし、拾い直しは目安の参照と日の組で、「受診を確かめた」は予定か受診を確かめたときだけにする | 提案 | #561（設計メモ `docs/specs/next-visit-follow-up.md`） |
| [0065](0065-staff-change-approval-and-admin-counting.md) | 職種の変更はすべて申請と決定の組で行い、管理者の付け外しなどの守る変更は兼務を許していても別の管理者の承認を要する。管理者の利用停止は1人で即時にできるが、停止した人も「別の管理者」に数え続ける。申請の後に申請者の状態・職種・資格情報が変わった申請は、二度と承認できない | 提案 | #84（設計メモ `docs/specs/staff-administration.md`。`authorization.md` 7.1節の限界を塞ぐ） |
| [0066](0066-measurement-item-name-is-immutable.md) | 測定の項目の名前も、単位・桁と同じく、作った後に変えない。版に名前の写しは持たせず、API と DB のトリガーで断る | 提案 | #1244（設計メモ `docs/specs/preinterview.md` 17節。ADR-0043 の決定2に名前を足す） |
| [0067](0067-screen-user-match-on-every-authenticated-request.md) | 画面が表示している利用者を、認証の要る全部の要求（読みを含む）でヘッダーに申告させ、セッションの利用者（医療機関を含む）と違えば共通の入口で断る。1回のページの読み込みは1人の利用者にだけ結び付ける | 採用 | #1287（設計メモ `docs/specs/session-user-match.md`） |
| [0068](0068-lab-order-number-and-specimen-collection.md) | 検査の指示に短い依頼番号（検査用の数字つき）を付けて結果の照合のキーにし、採取は検体の種類ごとの追記だけの行で持つ。取り違えは採取とは別の行に持ち、その記録がある指示には自動で結び付けない。提出の記録と、採取をきっかけにした会計への送信は後に回す | 提案 | #1629（設計メモ `docs/specs/specimen-collection.md`。ADR-0045 の決定4の照合に番号の読み方と条件を足す） |
| [0069](0069-import-in-one-transaction-with-role-switch.md) | 医療機関の取り込みの書き込みを1つのトランザクションにし（失敗しても何も残さず、消す口を作らない）、所有者の接続の中でデータを書く間だけ実行用の役割に切り替える | 採用 | #1634（設計メモ `docs/specs/tenant-import-retry.md`。ADR-0028 の決定7と ADR-0039 の決定3を改め、ADR-0013 の初期化に所属を1つ足す） |
| [0070](0070-orca-adapter-in-process-and-verify-before-send.md) | ORCA の部品は同じプロセスの中に置き（出す時点の条件を決める）、来院と中途データを送る前に毎回、相手の患者と照らす。取り消す操作は照らさない。患者番号は相手が返した番号を持つ。読みも書きも、相手の医療機関を確かめてから行い、警告と応答のない送信を照会だけで受理にしない | 提案 | #1636（設計メモ `docs/specs/orca-adapter.md`。ADR-0023・0038 が残した時期に答える） |
| [0071](0071-external-order-masters-by-operator-folder.md) | 外のマスタは運用者のコマンドでファイルから読み込み、取り込みのときは運用者が渡すフォルダを目録に足す。要約値を書き出しと照らし、埋め込みの出典は名乗らせず、一度受け付けた原本は後の版でも取り込めるように、検証を「形」と「中身」に分ける | 提案 | #1668（設計メモ `docs/specs/order-master-loading.md`。ADR-0039 の決定2を改める） |
| [0072](0072-restored-environment-gates.md) | 戻した環境を DB 自身に見分けさせ、確かめが済むまで門を閉じる | 採用 | #1643（設計メモ `docs/specs/db-backup-restore.md` 5・6節） |

## 書き方

ファイル名は `NNNN-<英語の短い名前>.md`。次の見出しで書く（Notion 09 の意思決定記録の項目に合わせている）。

```
# ADR-NNNN 題
- 状態：提案 / 採用 / 置き換え済み（ADR-xxxx）
- 日付：
- 決定者：オーナー / AI（決裁権限の区分）
## 背景（論点）
## 選択肢
## 決定
## 根拠
## 影響
## 見直す条件
```

既存のADRを覆すときは新しいADRを書き、元のADRの状態を「置き換え済み」にする。Notionの方針を覆すことになる場合は、ADRを書く前にオーナーの判断待ちにする。
