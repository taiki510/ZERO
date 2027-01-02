# 処方の入力と確定（構造・データ・API）

- チケット：#421（リスクA）。この設計メモは実装の前の設計で、#421 を閉じない
- ADR：ADR-0036（この設計メモで決めた、モジュール・マスタの持ち方・記録の確定との関係）
- 関連する設計メモ：`docs/specs/visit-flow.md`（受付・記録の照合の形、状態の連動、ロックの順。この設計メモはその形を処方に当てる）、`docs/specs/record-history.md`（#424。患者の時系列に各モジュールが読む口で足す形）、`docs/specs/billing-link-m3.md`（BL-4：確定した処方を中途データとして送る）、`docs/specs/patient-background.md`（アレルギーの状態）、`docs/specs/tenant-export.md`（#274）
- 画面と操作の流れは範囲の外で、`docs/specs/prescriptions-ui.md`（画面設計担当 `ux-designer`）に書く（14節）。ここでは画面が使う API とデータの形だけを決める

## 1. 目的と利用場面

医師が、診察の中で処方を入れ、確かめて確定する（REQ-402〜404）。糖尿病・生活習慣病の外来では、前回の処方を写して一部を変えて出すことが多い（REQ-403、CASE-01 の場面6・7）。

- 誰が：医師（入力・確定）。代行入力（REQ-307）は後のチケット。
- いつ：診察画面で受付を開いている間。患者の前で、急いでいることが多い。キーボード中心。
- 危ないこと：
  - 別の患者・別の受付の画面で処方を入れる・確定する（医療安全情報 No.154。H2）
  - 別の患者の処方を写す、訂正前・取消済みの処方を写す（REQ-403 の4・6、CASE-01-S1 の写す向き）
  - 量の基準（1回量か1日量か、製剤量か成分量か）・単位の取り違え（REQ-402 の10〜14）
  - 処方が下書きのまま受付が「診察終了」になり、会計連携・処方箋から漏れる（H1）

範囲は REQ-402（入力）・REQ-403（写す）・REQ-404（確定）。訂正・取消（REQ-405）、処方箋（REQ-511）、会計連携への送信（REQ-501、BL-4）、代行入力（REQ-307）は後のチケットで、作り直しなしに足せる形にする（12節）。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-402 の1（マスタから選ぶ） | 5.3 の行は医薬品のマスタの行を外部キーで指す。7.2 |
| REQ-402 の2・10（数値・単位・基準を型で持つ、使える単位だけ） | 4.3 の量の型、5.3 の量の列の CHECK と、医薬品の単位の行への複合の外部キー |
| REQ-402 の3、REQ-404 の5（補足の量の確認） | 4.5、6.3 の手順6 |
| REQ-402 の4・12（正の整数・正の数、小数の桁、全角、「,」） | 4.4 の読み取りの規則、5.3 の CHECK |
| REQ-402 の5・6（複数の薬、院外・院内） | 5.3 の中身と行 |
| REQ-402 の7（判定を持たない） | 4.6。量の上限・相互作用・禁忌・重複の判定はどこにも置かない |
| REQ-402 の8（アレルギーの状態が常に出る） | 7.5。既存の患者の帯の印（REQ-204 の5、#89）と読む口を使い、処方の側に写しを持たない |
| REQ-402 の9（マスタの出典と版） | 5.2 の版の表、行ごとの版の列 |
| REQ-402 の11・14（変換の規則、1回量と1日量の併記） | 4.4 の `DoseRules`、7.3 の `review` |
| REQ-402 の13（時点ごとの量） | 4.3 の `TimedDose`、5.3 の `prescription_line_timing_dose` |
| REQ-403 の1〜7（写す） | 6.4 |
| REQ-404 の1〜3・5（医師だけ、書き換えない、二度送り、確認の一覧） | 6.3、5.3 の `prescription_version` の権限、8節 |
| REQ-302 の5（前回の処方の一覧。#424 の引き継ぎ） | 7.4 と 4.2 の時系列の口 |
| H1（記録・受付との連動） | 3.3、6.5 |
| H2（照合の形の使い回し） | 3.4、6.1 |

## 3. 比べた案と選んだもの

### 3.1 処方を置くモジュール（ADR-0036 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 新しいモジュール `Zero.Modules.Orders`（スキーマ `orders`）。処方を入れ、後で検査・処置の指示と栄養指導の依頼（REQ-410〜414）も入れる | 指示は「医師が出し、確定し、会計連携・処方箋・実施に使われる」共通の流れを持つ | 採る |
| B. 処方だけの `Zero.Modules.Prescriptions` | 検査の指示で同じ形のモジュールがもう一つ要り、受付・記録との連動の口が倍になる | 採らない |
| C. Records に入れる | 記録の確定の守り（ADR-0024）は使い回せるが、記録のモジュールが指示・マスタ・量の型まで持ち、大きくなる。ADR-0002 の例も「診療録・処方」を分けている | 採らない |

依存の向き：`… ← Reception ← Records ← Orders ← BillingLink`。Orders は Records を参照してよい（Records が定める口を Orders が実装するため。4.2）。BillingLink は Orders を参照してよい（BL-4 で確定した処方を読むため）。病名（REQ-401）をどこに置くかは病名のチケットで決める（13節の1）。→ #466 で Orders に置いた（`docs/specs/diseases.md` 3.1節）。

### 3.2 医薬品・用法のマスタの持ち方と版（ADR-0036 の決定2。T-06 のうち医薬品・用法の部分）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 医療機関ごとの表に、版（リリース）ごとに行を持つ。アプリの接続は SELECT だけ。読み込みは所有者の接続（開発の種まき・運用のコマンド） | ADR-0015 の分離の規則にそのまま載る（対象外の一覧を増やさない）。医療機関ごとの採用薬・用法の違い（Notion：施設ごとの差は設定で出す）にも広げられる。処方の行から同じスキーマのマスタの行へ外部キーを張れ、「使える単位」「小数の桁」を DB の制約で守れる | 採る |
| B. 医療機関に属さない共通の表 | 本物のマスタ（数万件）を一度だけ持てる。しかし ADR-0015 の対象外の一覧に足すセキュリティのレビューが要り、医療機関ごとの採用の違いは別の表が要る | 採らない（本物のマスタの件数で困ったら見直す。ADR-0036 の見直す条件） |
| C. マスタをコードの中のファイルだけに持ち、DB に入れない | 簡単だが、処方の行から外部キーで指せず、版の更新にアプリの配布が要る | 採らない。ただし架空のマスタの元のファイルはリポジトリに置き、A の表へ読み込む |

- 版は `orders.master_release` の行で、出典（`source`）と版（`version`）を持つ。医薬品と用法は別々の版を持つ（`kind`）。今使う版は `orders.master_current` が指す。古い版の行は消さない（確定した処方の行が指し続けるため）。
- **読み込んだ版の行は、二度と書き換えない**（確定した処方は、名前の写し `drug_name` のほか、単位の表示名・用法の名前と1日の回数・含量を、行が指すマスタの行から読むため。版の中身が変わると、確定した処方の読み方が医師の確定の後に黙って変わる）。守りは2つ：
  - DB：`master_release`・`drug`・`drug_unit`・`usage` に、UPDATE と DELETE を**どの役割からも**拒むトリガー（関数 `orders.master_row_immutable()`、SQLSTATE `ZR002`）を置く。所有者の接続も止まる（行単位のセキュリティや権限では所有者を止められないため）。`master_current` は今の版の切り替えに UPDATE が要るので除く。
  - 読み込み：版の表に、読み込んだファイルの中身の要約値（`content_sha256`。正規化した JSON の SHA-256）を持つ。同じ `(kind, source, version)` がすでにあり、要約値が同じなら何もしない（読み込み直しは無害）。**違えば読み込みを止める**（`master-version-content-changed`。直すときは版を上げる）。
  - 医療機関の削除・保存期間の後の削除の流れを作るときは、このトリガーの扱いをそのチケットで決める（13節の6）。
- 架空のマスタは `src/Modules/Zero.Modules.Orders/Masters/` に置くファイル（JSON）で、出典は `ZERO架空マスタ`、版は `2026.12.1` から始める。薬の名前は実在の製品名・会社名を使わない（例：`架空薬A錠 250`、コードは `ZX` で始める）。CASE-01 の「降圧薬Z」もこのファイルに置く。
- 読み込み：開発の種まき（`DevelopmentSeed`、`ReceptionModule.SeedDevelopmentDepartmentsAsync` と同じ形の `OrdersModule.SeedDevelopmentMastersAsync`）と試験。外のマスタのファイルは、運用者のコマンド `--load-master` で読み込み、`--use-master` で今の版を切り替える（#1668。`order-master-loading.md` 5・6節）。同じ読み込みの関数を使うが、運用者のコマンドだけは「今の版がない種類だけを今の版にする」。本物のマスタの入手と変換は M4 の前（OQ-09）。
- 本物のマスタ（YJコード・HOT、用法の標準）の形には寄せすぎない。架空のマスタの項目は、処方に要るもの（コード、名前、製剤の単位、含量、使える単位と小数の桁、使えるかどうか）に絞る。日レセのマスタを写さない（REQ-402 の根拠、[R-ORCA] 2.7節）。

### 3.3 記録の確定・受付の状態と、処方の確定の関係（H1。ADR-0036 の決定3）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 処方の確定は別の操作で、受付の状態を変えない。記録（医師の SOAP）の確定は、同じ受付に確定していない処方の下書きがあれば拒む（409 `open-prescription-drafts`）。**`examination_finished` 以降の受付には処方を作らせない**（409 `encounter-examination-finished`） | 「診察終了」は「医師の記録と処方が確定した」を意味し続ける。記録の確定の後に下書きができる経路がないので、「下書きのある受付は `examination_finished` でない」が常に成り立つ。医事職員が「診察終了」を見て送信・処方箋に進んでも、処方の漏れが起きない | 採る |
| B. 処方の確定も受付を「診察終了」に進める | 記録が下書きのまま「診察終了」になり、ADR-0023 の連動の意味（記録の確定で終わる）が崩れる | 採らない |
| C. 記録の確定で、その受付の処方の下書きも同時に確定する | 処方の確定の前の確認（REQ-404 の5）と補足の量の確認（REQ-402 の3）を、記録の確定の中に持ち込むことになる。片方の検査の失敗で両方が止まる。Records が Orders の確定を呼ぶので、口が書き込みの向きに増える | 採らない |
| D. 記録の確定は止めず、下書きの処方があることを応答で知らせるだけ | 知らせを見落とすと、処方が下書きのまま会計連携・処方箋に進む | 採らない |
| E. A と同じだが、記録の確定の後も処方の作成を許し、確定していない下書きを受付の状態とは別の印として受付一覧・BillingLink に出し、送信を止める | 確定の後に処方を足せる。しかし印を受付一覧・医事職員の画面・BillingLink（BL-4 はまだない）のすべてで見る口が要り、どれか1つの見落としで漏れる。「診察終了」の意味も「記録は確定、処方は分からない」に弱まる | 採らない（確定の後に処方を足す必要が架空の流れで繰り返し出たら、REQ-405 か受付の状態を戻す操作と一緒に見直す。13節の7） |

（#540 で変更：この不変条件の「処方の下書き」は、新しい処方（版1）の下書きを指す。訂正の下書き（版2以降）は `examination_finished` 以降でも作れ、記録の確定を止めない。15.3 の3、ADR-0041。）

A の結果、受付の状態は次のとおり動く（6.5 で試験に書く）：

| 起きたこと | 受付の状態 |
| --- | --- |
| 処方を確定した（記録はまだ下書き） | 変わらない（`accepted`・`in_examination` のまま） |
| 処方の下書きがある受付で、記録を確定しようとした | 記録の確定を拒む（409 `open-prescription-drafts`）。状態は変わらない |
| 処方をすべて確定（または下書きを破棄）した後に記録を確定した | `examination_finished`（今までどおり） |
| 記録の確定の後（`examination_finished`・`awaiting_billing`）に処方を作ろうとした | 作成を拒む（409 `encounter-examination-finished`）。状態は変わらない。足すときの流れは 13節の7 |
| 処方（下書き・確定）がある受付を取り消そうとした | 拒む（409 `encounter-has-records`。記録があるときと同じ） |

処方の下書きを医師が要らなくなったときのために、下書きの破棄（6.6）をこのチケットで作る（A で記録の確定を止めるので、破棄がないと止まったままになる）。

この形で成り立つこと（11.1 の順番を変える試験の不変条件）：**受付が `examination_finished`・`awaiting_billing` のとき、その受付に確定も破棄もしていない処方の下書きはない。** 理由：下書きができるのは作成（6.2・6.4）だけで、作成は受付の行をロックして状態を確かめ、`accepted`・`in_examination` のときだけ下書きを足す。記録の確定（6.5）も同じ行をロックして下書きを数え、0件のときだけ状態を進める。2つは同じ行のロックで順に並ぶので、どの順でも「下書きがあるのに進む」「進んだ後に下書きができる」は起きない。今の受付の状態は後ろへ戻らない（visit-flow.md 6.1）。M3 で足す手での戻し（visit-flow.md 10.1）は `in_examination` へ戻すので不変条件を崩さないが、**手で `examination_finished` へ進める操作を足すときは、6.5 と同じ確かめを通す**（そのチケットで、`IEncounterOpenOrderDrafts` を Reception からも呼べる形にするかを決める。13節の7）。

### 3.4 照合の形の使い回し（H2）

記録（visit-flow.md 5.2・6.2・6.3）と同じ形を処方にそのまま当てる。共通の部品には切り出さない。

| 記録で使った形 | 処方での形 |
| --- | --- |
| 記録の行（変えない）が患者と受付を持ち、作るときに `IEncounterProgress.LockAsync` で読んだ受付の患者と本文の `patientId` を照らす | 処方の行（`orders.prescription`、変えない）が同じ。6.2 |
| 下書き・版が `(tenant_id, record_id, patient_id)` の複合の外部キーで記録を指し、患者の違う行を DB が拒む | 中身・下書き・版が `(tenant_id, prescription_id, patient_id)` で処方を指す。写した元も `(tenant_id, copied_from_version_id, patient_id)` で指し、**別の患者の版を写した処方は DB が拒む**（記録にはなかった守り。5.3） |
| 保存・確定の本文の `patientId`・`encounterId` を記録の患者・受付と照らし、違えば 409 `record-context-mismatch` | 409 `prescription-context-mismatch`。6.1 |
| 下書きの作成者だけが保存・確定でき、違えば 403 `not-draft-author` | 同じ |
| 確定は `expectedRevision` で医師が見た内容だけ | 同じ。加えて、確定した版は医師が見た中身の行（`content_id`）そのものを指す |
| 冪等キーはロックの後に確かめる | 同じ |

切り出さない理由：照らす処理は数行で、使う側がまだ2つ。切り出すと Reception か Kernel に「本文の患者と受付を照らす」部品を置くことになり、エラーの符号・監査の対象がモジュールごとに違うので結局分岐する。守りの正しさは共通の部品ではなく、**同じ形の試験**（11節の H2 の試験と、`web/e2e/record-mixups.e2e.ts` と同じ形の通し試験）で揃える。検査の指示（REQ-410）で3つ目が来たら、切り出すかを改めて見る（13節の4）。

### 3.5 量の型と変換の規則の置き場所（T-05）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. Orders の公開の型（`DoseQuantity` など）と、Orders の中の1つの静的クラス `DoseRules` に変換を集める | 量を使うのは Orders と、その右の BillingLink（BL-4）・処方箋だけ。どれも Orders を参照できる | 採る |
| B. Kernel に置く | Patients の他院の処方薬（自由記述）や設定の「単位つきの量」（tenant-settings.md）と混ざる。用量の意味（1回量・1日量、製剤量・成分量）を持つのは処方だけ | 採らない |

### 3.6 下書きの中身の持ち方

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 中身（`prescription_content`）を保存のたびに新しく足し（追記だけ）、下書きの行は今の中身を指す。確定した版も中身を指す | 医師が確定の前に見た中身と確定した中身が同じ行になる。行の表に UPDATE・DELETE が要らず、行の制約（量・単位・基準）を下書きでも DB で守れる | 採る |
| B. 下書きの行を UPDATE・DELETE で書き換え、確定のときに版の行へ写す | 下書きの行の表に DELETE が要る（ADR-0024 は下書きに DELETE を与えない）。写すときの誤りがありうる | 採らない |
| C. 下書きの中身を jsonb で持つ | 下書きの量・単位を DB の制約で守れない | 採らない |

中身は保存のたびに増える（1回の保存で行が薬の数だけ）。診療所の規模では小さいと見込む（11.2 で件数を見る）。

中身と行を別の表に分けたので、行の表の UPDATE・DELETE を止めるだけでは中身を守り切れない（下書きや確定した版が指している中身に、INSERT で行・時点ごとの量を足せてしまう）。そのため、下書きか版が既に指している中身への行・時点ごとの量の INSERT をトリガーで拒む（5.3。#449 のコードのレビューの必須1で足した）。

## 4. モジュールと責任

### 4.1 Orders の責任

- 処方（REQ-402〜404）：下書き・中身・確定した版、写す、破棄。
- 医薬品・用法のマスタの版と読み（3.2）。
- 量の型と変換の規則（4.3・4.4）、補足の量の検出（4.5）。
- 他のモジュールへの口の実装（4.2）。

### 4.2 公開する型・口と、変える他のモジュール

Orders が公開するもの（ほかは `internal`）：

- `readonly record struct PrescriptionId`、`PrescriptionVersionId`、`MasterReleaseId`（`IGuidIdentifier`）。`DrugCode`・`UsageCode`・`DoseUnitCode`（英数字と `_`、1〜32文字に限る値の型）。
- 量の型（4.3）と `DoseRules`・`DoseConversion`（4.4）。
- `IEncounterPrescriptionFacts`（読み取り。BillingLink が BL-4・BL-5 で使う。受付ごとの確定した処方の今の版と最後の確定時刻）。このチケットでは型と実装だけを置き、使うのは BL-4。

他のモジュールの変更（左が口を定め、右が実装する。ADR-0023 の決定4）：

| 口 | 定める | 実装する | 変えること | 登録がないとき |
| --- | --- | --- | --- | --- |
| `IEncounterRecordPresence`（既存） | Reception | Records と **Orders** | 1つの実装だったものを複数にする。Reception は登録されたすべてに聞き、どれかが「ある」なら取消を拒む。各実装は `Source`（`records`・`orders`）を持ち、起動時に Reception が両方の登録を確かめる（今の `ReceptionModule` の確かめを広げる）。**#421 の実装では `Source` と両方の登録の確かめを作っていない**（Reception は登録されたすべてに聞く。13節の11は残る） | 起動を止める |
| `IEncounterOpenOrderDrafts`（新） | Records | Orders | 記録の確定（visit-flow.md 6.2）の手順4の後に、医師の SOAP のとき呼ぶ。`Task<IReadOnlyList<OpenOrderDraft>> ListAsync(EncounterId, ct)`（`OpenOrderDraft`＝種類 `prescription`・作成者の `StaffId`） | 起動を止める（なければ「下書きなし」と読んで記録を確定させてしまうため） |
| `IPatientTimelineSource`（record-history.md 3節） | Records | Orders | REQ-302 の5（前回の処方の一覧）を時系列に足す。型は #448 で決めた（record-history.md 3節。`PrescriptionTimelineSource`。今の確定版だけを返し、`order.confirm.view` を持たない職員には空を返す） | 処方の項目が時系列に出ないだけ（起動は止めない） |
| `IVisitPrescriptions`（record-history.md 7.5） | Records | Orders | 診察画面の「本日と前回」「前回まで」に、受付ごとの今の確定版・取消の件数・下書きの有無を返す（#1364）。`order.confirm.view` を持たない職員には空 | 起動を止める |

- `IEncounterOpenOrderDrafts` を Records が定めるのは、Records（左）が Orders（右）を参照できないため。Orders は Records を参照してこの口を実装する。
- 写しの元の確かめに Records は関わらない（処方の中だけで閉じる）。

### 4.3 量の型

```
enum DosePer { Once, Daily }                 // 1回量か1日量か。DB 'once'・'daily'
enum DoseSubstance { Product, Ingredient }   // 製剤量か成分量か。DB 'product'・'ingredient'
enum UsageTiming { Morning, Noon, Evening, Bedtime }  // DB 'morning'・'noon'・'evening'・'bedtime'

readonly record struct DoseAmount            // 正の数。生成は 4.4 の Parse か、桁を確かめる生成の関数だけ
readonly record struct DoseQuantity(DoseAmount Amount, DoseUnitCode Unit, DosePer Per, DoseSubstance Substance)
readonly record struct TimedDose(UsageTiming Timing, DoseAmount Amount)

abstract record LineDose
  sealed record UniformDose(DoseQuantity Quantity) : LineDose
  sealed record TimedDoses(DoseUnitCode Unit, DoseSubstance Substance, IReadOnlyList<TimedDose> Doses) : LineDose
      // 時点ごとの量は常に1回量（Per = Once）。同じ行の時点の単位・基準は1つ
```

- 素の `decimal`・`string` で量を受け渡さない（CLAUDE.md）。基準のない量の値は型として作れない。
- 小数の桁（単位ごと）は医薬品のマスタの「薬と単位の組」が持つ（5.2 の `drug_unit.decimals`、0〜3）。`DoseAmount` は桁を知らないので、桁の確かめは `DoseAmount.Parse(text, decimals)` で行う。

### 4.4 読み取りと変換の規則（`DoseRules`。一か所）

読み取り（`DoseAmount.Parse(string text, int decimals)`、日数・回数は `PositiveCount.Parse(string text)`）。結果は値か、理由の符号：

1. 前後の空白（半角・全角）を除く。
2. 全角の数字 `０`〜`９` と全角の `．` を半角に直す（直した文字列を応答で返し、画面が入力欄に示す。REQ-402 の12）。ほかの全角の文字は直さない。
3. `,` または `，` を含めば `comma-not-allowed`（小数点とも桁の区切りとも読まない）。
4. 形が `^(0|[1-9][0-9]{0,5})(\.[0-9]+)?$` でなければ `not-a-number`（符号・指数・空・`.5` の形を拒む）。日数・回数は `^[1-9][0-9]{0,2}$`（1〜999）でなければ `not-a-positive-integer`。
5. 値が0なら `not-positive`。
6. 小数部の末尾の0を除いた桁数が `decimals` を超えれば `too-many-decimals`（許す桁を返す）。丸めない。

変換（`DoseRules`。結果は `DoseConversion`：`Converted(DoseQuantity)` か `NotConvertible(理由)`。黙って片方の値を別の基準として使わない。REQ-402 の11）：

| 規則 | 入力 | 変換できないとき |
| --- | --- | --- |
| `DailyFromOnce` | 1回量の `UniformDose`、用法の1日の回数 | 用法に1日の回数がない（頓用）→ `usage-has-no-daily-count` |
| `DailyFromTimed` | `TimedDoses` | 時点ごとの量が全部同じなら、その量×時点の数。違えば `varies-by-timing`（REQ-402 の14：1日量の欄に値を入れず時点ごとの量を並べる） |
| `OnceFromDaily` | 1日量の `UniformDose`、1日の回数 | 回数がない → `usage-has-no-daily-count`。割り切れない、または単位の桁に収まらない → `not-exactly-divisible` |
| `IngredientFromProduct` | 製剤量、薬の含量（製剤の単位1つあたりの成分の量と単位） | 含量がない → `no-strength`。単位が製剤の単位でない → `unit-mismatch` |
| `ProductFromIngredient` | 成分量、含量 | 含量がない → `no-strength`。単位が含量の単位でない → `unit-mismatch`。割り切れない・桁に収まらない → `not-exactly-divisible` |

- 計算は `decimal` で行う。変換した値の小数の桁は、変換の先の単位の桁（マスタ）に収まるときだけ出す（丸めない）。
- 確定前の確認（REQ-404 の5）、処方箋（REQ-511）、会計連携（REQ-501）は、どれもこの `DoseRules` の結果を使い、自分で計算しない（BL-4・処方箋のチケットのレビューで見る）。

### 4.5 補足の自由記述の量の検出（REQ-402 の3）

- `NoteQuantityDetector.HasQuantity(string note)`：数字（小数を含む）の直後（空白を挟んでよい）に、量の単位の語が続くかだけを見る。比べ方：
  1. 補足と単位の語の両方を、Unicode の NFKC（互換の文字を分けて直す正規化。`string.Normalize(NormalizationForm.FormKC)`）で正規化してから比べる。これで全角の英数字（`２ｍｇ`）、1文字の単位（`㎎` U+338E → `mg`、`㎍` → `μg`、`㎖` → `ml`、`㏄` → `cc`、`㎏` → `kg`）、マイクロの記号（`µ` U+00B5 → `μ` U+03BC）、半角のかな（`ｶﾌﾟｾﾙ`）が同じ形になる。
  2. 単位の語は、大文字と小文字を区別せずに比べる（`StringComparison.OrdinalIgnoreCase` 相当。`5MG`・`5 Mg`・`10ML` も当たる）。
  3. 単位の語は、医薬品のマスタの単位の表示名（今の版）と、固定の一覧（`mg`・`g`・`kg`・`μg`・`mcg`・`mL`・`L`・`cc`・`錠`・`カプセル`・`包`・`単位`・`U`・`滴`・`枚`・`本`・`吸入`・`噴霧`・`個`）の和。長い語から先に当てる（`mg` を `g` と読まない）。
- 正規化は検出のためだけに使い、保存する補足の文字は変えない。
- 量の妥当性は判断しない（数字と単位の並びを見るだけ）。誤って当たる（「2週後に」は当たらない、「1日2錠まで」は当たる）のは、医師が確かめるだけなので許す。
- 確定の要求は `acknowledgedNoteLines`（行の番号の配列）を持ち、当たった行のすべてが入っていなければ確定を拒む（409 `note-quantity-unacknowledged`、当たった行の番号を返す）。確かめた行の番号は版に残す（5.3）。

### 4.6 持たないもの（REQ-402 の7、オーナー判断 #59）

用量の上限、相互作用、禁忌、重複投与、アレルギーとの照合の判定を、API にも画面にも持たない。量の検査は形式（必須、単位、桁、数値の形、正の数）だけ。マスタにも、上限・禁忌などの判定に使う項目を置かない（置くと判定を作りたくなる）。

## 5. データモデル

共通は visit-flow.md 5節のとおり（`tenant_id` と行単位のセキュリティ、一意制約・外部キーは `tenant_id` を先頭に、外部キーは `NO ACTION`・`RESTRICT`、スキーマをまたぐ外部キーを張らない、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId` から）。

### 5.1 表の一覧と権限

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `orders.master_release` | その他（マスタ） | SELECT |
| `orders.master_current` | その他（マスタ） | SELECT |
| `orders.drug` | その他（マスタ） | SELECT |
| `orders.drug_unit` | その他（マスタ） | SELECT |
| `orders.usage` | その他（マスタ） | SELECT |
| `orders.prescription` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_content` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_line` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_line_timing_dose` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_draft` | 保存期間あり（下書き） | SELECT、INSERT、UPDATE |
| `orders.prescription_version` | 確定版・保存期間あり | SELECT、INSERT |

- マスタの表は所有者（`zero_owner`）の接続でだけ書く（種まき・運用のコマンド）。アプリはマスタを書き換えられない。所有者も、読み込んだ版の行は書き換え・削除できない（INSERT だけ。トリガー、3.2）。
- 性格 `finalized` の表を足すので、`DatabasePrivilegeRules`（関門のファイル）の変更と `gate-change-approved` が要る。起動時の確かめ（`DatabaseRoleGuard` の7）の追記だけの表に、`OrdersModule.AppendOnlyTables` から `orders.prescription`・`prescription_content`・`prescription_line`・`prescription_line_timing_dose`・`prescription_version` を渡す（Records と同じ形）。
- `orders.prescription_draft` の守る列のトリガー（visit-flow.md 5節）：`tenant_id`・`prescription_id`・`version_number`・`patient_id`・`author` を書き換えさせない（関数 `orders.prescription_draft_keep_identity()`、SQLSTATE `ZR001`）。

### 5.2 マスタ

`orders.master_release`（版。1行が出典の1つの版）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`MasterReleaseId`） |
| `tenant_id` | `uuid` | 非NULL |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('drug','usage'))`（#466 で `'disease'` を足した。`docs/specs/diseases.md` 5.2節） |
| `source` | `text` | 非NULL、1〜100文字（出典。例 `ZERO架空マスタ`） |
| `version` | `text` | 非NULL、1〜50文字 |
| `published_on` | `date` | 非NULL（出典の公開日） |
| `loaded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `content_sha256` | `text` | 非NULL、`CHECK (content_sha256 ~ '^[0-9a-f]{64}$')`（読み込んだファイルの中身の要約値。3.2 の読み込み直しの照合） |

- `UNIQUE (tenant_id, kind, source, version)`、`UNIQUE (tenant_id, id, kind)`。
- `master_release`・`drug`・`drug_unit`・`usage` には UPDATE・DELETE を拒むトリガー `orders.master_row_immutable()`（`ZR002`）を置く（3.2）。

`orders.master_current`（今使う版。種類ごとに1行）：`tenant_id`、`kind`（主キー `(tenant_id, kind)`）、`release_id`、`FOREIGN KEY (tenant_id, release_id, kind) REFERENCES orders.master_release (tenant_id, id, kind)`。

`orders.drug`（医薬品。版ごと）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`release_id` | `uuid` | 主キーの一部。`release_kind text NOT NULL CHECK (release_kind = 'drug')` を置き、`FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind)`（用法の版を指せない） |
| `code` | `text` | 主キーの一部（`DrugCode`） |
| `name` | `text` | 非NULL、1〜200文字 |
| `name_kana` | `text` | 非NULL（検索用） |
| `product_unit` | `text` | 非NULL（製剤の単位の符号。例 `tablet`） |
| `strength_amount` | `numeric(14,4)` | NULL 可（含量。製剤の単位1つあたりの成分の量）。`CHECK (strength_amount > 0)` |
| `strength_unit` | `text` | `CHECK ((strength_amount IS NULL) = (strength_unit IS NULL))` |
| `route` | `text` | 非NULL、`CHECK (route IN ('oral','injection','external'))` |
| `available` | `boolean` | 非NULL（販売中止などで使えなければ false。REQ-403 の3） |
| `claim_code` | `text` | NULL 可、`^[0-9]{9}$`（レセプト電算処理用の医薬品コード。BL-4 で足す。`billing-medical-data.md` 4.5） |

`orders.drug_unit`（薬ごとに使える単位。REQ-402 の2・12）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`release_id`・`drug_code` | `uuid`・`uuid`・`text` | すべて非NULL（主キーの一部）。`FOREIGN KEY (tenant_id, release_id, drug_code) REFERENCES orders.drug` |
| `unit_code` | `text` | 非NULL（`DoseUnitCode`。例 `tablet`・`mg`・`unit`） |
| `unit_label` | `text` | 非NULL（表示名。例 `錠`・`mg`・`単位`） |
| `substance` | `text` | 非NULL、`CHECK (substance IN ('product','ingredient'))`（この単位で書いた量が製剤量か成分量か） |
| `decimals` | `smallint` | 非NULL、`CHECK (decimals BETWEEN 0 AND 3)` |

- 主キー `(tenant_id, release_id, drug_code, unit_code)`。`UNIQUE (tenant_id, release_id, drug_code, unit_code, substance, decimals)`（処方の行の外部キーの参照先）。

`orders.usage`（用法。版ごと）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`release_id` | | 主キーの一部。`release_kind = 'usage'` で `drug` と同じ守り |
| `code` | `text` | 主キーの一部（`UsageCode`） |
| `name` | `text` | 非NULL（例 `1日3回 毎食後`） |
| `timings` | `text[]` | 非NULL、要素は `morning`・`noon`・`evening`・`bedtime` だけ（`CHECK (timings <@ ARRAY['morning','noon','evening','bedtime'])`）。頓用は空 |
| `times_per_day` | `smallint` | NULL 可（頓用は NULL）。`CHECK (times_per_day BETWEEN 1 AND 24)`、`CHECK (cardinality(timings) = 0 OR times_per_day = cardinality(timings))` |
| `duration_kind` | `text` | 非NULL、`CHECK (duration_kind IN ('days','times'))`（日数で出すか回数で出すか） |
| `available` | `boolean` | 非NULL |

- `UNIQUE (tenant_id, release_id, code, duration_kind)`（処方の行の外部キーの参照先）。

### 5.3 処方

**複合の外部キーの列は非NULL にする（この節のすべての表と 5.2 のマスタ）。** 外部キーは MATCH SIMPLE で、列が1つでも NULL なら確かめを飛ばし、`CHECK (content_complete)` も NULL を通す（#438 のセキュリティ確認で、`content_complete = NULL` の版が別の患者の中身を指せることを一時の DB で確かめた）。同一性（処方・患者・中身）や「揃った中身」を運ぶ列は、表の中で「非NULL」と書いたとおり `NOT NULL` にし、EF のモデルでも NULL を許す型（`bool?`・`Guid?`）にしない。NULL 可の外部キーは、意味として「ない」を表す `copied_from_version_id`・`finalized_version_id`・`supersedes_version_id` と、量・用法の「まだない」（中身が `complete` でないときだけ。上の量の組の CHECK で、`content_complete` の行では非NULL を求める）と、投与総量の「ない」（`prescription_line` の `total_amount`・`total_unit`・`total_unit_decimals`。3つが揃っているか、すべてないかを CHECK で守る。`orders.drug_total_unit` への外部キー。`prescription-slips.md` 5.3、#911）に限る。

`orders.prescription`（処方。1件1行、変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`PrescriptionId`） |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL（`PatientId`） |
| `encounter_id` | `uuid` | 非NULL（`EncounterId`。受付なしの処方は今は作らない） |
| `author` | `uuid` | 非NULL（`StaffId`） |
| `copied_from_version_id` | `uuid` | NULL 可。`FOREIGN KEY (tenant_id, copied_from_version_id, patient_id) REFERENCES orders.prescription_version (tenant_id, id, patient_id)`（**写した元は同じ患者の確定した版だけ**。REQ-403 の4・5、CASE-01-S1） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` |
| `create_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, author, create_request_id)` |

- `UNIQUE (tenant_id, id, patient_id)`。受付と患者の組は、作るときに `LockAsync` で読んだ受付の患者と照らしてから書く（記録と同じ。スキーマをまたぐ外部キーは張らない）。

`orders.prescription_content`（中身。保存のたびに1行足す。変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`prescription_id`・`patient_id` | `uuid` | すべて非NULL。`FOREIGN KEY (tenant_id, prescription_id, patient_id) REFERENCES orders.prescription (tenant_id, id, patient_id)` |
| `dispensing` | `text` | 非NULL、`CHECK (dispensing IN ('outside','inside'))`（院外・院内。REQ-402 の6） |
| `complete` | `boolean` | 非NULL（すべての行が揃い、行が1つ以上ある。アプリが決める。true の中身だけを確定できる） |
| `created_at`・`created_by` | | 非NULL |

- `UNIQUE (tenant_id, id, prescription_id, patient_id)`（下書きから）、`UNIQUE (tenant_id, id, prescription_id, patient_id, complete)`（版から）、`UNIQUE (tenant_id, id, complete)`（行から）。どれも外部キーの参照先。

`orders.prescription_line`（中身の1行＝1つの薬。REQ-402 の5）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`content_id`・`content_complete` | `uuid`・`uuid`・`boolean` | すべて非NULL。`FOREIGN KEY (tenant_id, content_id, content_complete) REFERENCES orders.prescription_content (tenant_id, id, complete)` |
| `line_no` | `smallint` | 主キー `(tenant_id, content_id, line_no)`、`CHECK (line_no BETWEEN 1 AND 50)` |
| `drug_release_id`・`drug_code` | | 非NULL。`FOREIGN KEY (tenant_id, drug_release_id, drug_code) REFERENCES orders.drug`（マスタにない薬は入らない。REQ-402 の1。行ごとの出典と版。REQ-402 の9） |
| `drug_name` | `text` | 非NULL（選んだときの名前の写し。マスタが変わっても版の中身が読める） |
| `dose_mode` | `text` | `CHECK (dose_mode IN ('uniform','per_timing'))`。NULL は「量がまだない」（中身が `complete` でないときだけ） |
| `dose_amount` | `numeric(14,4)` | `CHECK (dose_amount > 0)`、`CHECK (dose_amount = round(dose_amount, dose_unit_decimals))` |
| `dose_unit`・`dose_substance`・`dose_unit_decimals` | | `FOREIGN KEY (tenant_id, drug_release_id, drug_code, dose_unit, dose_substance, dose_unit_decimals) REFERENCES orders.drug_unit (tenant_id, release_id, drug_code, unit_code, substance, decimals)`（**選んだ薬に使える単位・その単位の基準と桁だけ**。REQ-402 の2・10・12） |
| `dose_per` | `text` | `CHECK (dose_per IN ('once','daily'))` |
| `usage_release_id`・`usage_code`・`duration_kind` | | `FOREIGN KEY (tenant_id, usage_release_id, usage_code, duration_kind) REFERENCES orders.usage (tenant_id, release_id, code, duration_kind)` |
| `duration_value` | `integer` | `CHECK (duration_value BETWEEN 1 AND 999)`（REQ-402 の4。上限は形式（3桁）で、量の判定ではない） |
| `note` | `text` | 非NULL（空可）、200文字以下 |

量の組の CHECK（REQ-402 の2・10。基準・単位のない量を DB が拒む）：

- `dose_mode IS NULL` ⇔ `dose_unit`・`dose_substance`・`dose_unit_decimals`・`dose_per`・`dose_amount` がすべて NULL
- `dose_mode = 'uniform'` ⇒ 5つすべて非NULL
- `dose_mode = 'per_timing'` ⇒ `dose_amount IS NULL` かつ `dose_unit`・`dose_substance`・`dose_unit_decimals` が非NULL かつ `dose_per = 'once'`
- `(usage_release_id, usage_code, duration_kind, duration_value)` はすべて NULL か、すべて非NULL
- `content_complete` ⇒ `dose_mode`・`usage_code`・`duration_value` が非NULL
- `UNIQUE (tenant_id, content_id, line_no, dose_mode, dose_unit_decimals)`（時点ごとの量の参照先）

`orders.prescription_line_timing_dose`（時点ごとの量。REQ-402 の13）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`content_id`・`line_no` | | `line_dose_mode text NOT NULL CHECK (line_dose_mode = 'per_timing')`、`unit_decimals smallint NOT NULL`、`FOREIGN KEY (tenant_id, content_id, line_no, line_dose_mode, unit_decimals) REFERENCES orders.prescription_line (tenant_id, content_id, line_no, dose_mode, dose_unit_decimals)` |
| `timing` | `text` | 非NULL、`CHECK (timing IN ('morning','noon','evening','bedtime'))`。主キー `(tenant_id, content_id, line_no, timing)` |
| `amount` | `numeric(14,4)` | 非NULL、`CHECK (amount > 0)`、`CHECK (amount = round(amount, unit_decimals))` |

- DB で守れないもの（アプリが保存のときに確かめ、試験を置く）：時点が用法の `timings` の中にあり、`complete` の中身では用法の時点がすべて揃っている。`complete` の中身に行が1つ以上ある。
- **指されている中身には足させない**（REQ-404 の2の「DBでも」）：`prescription_line`・`prescription_line_timing_dose` の INSERT は、同じ医療機関の `prescription_draft.content_id` か `prescription_version.content_id` が既にその中身を指していればトリガー（`orders.prescription_content_sealed`、AFTER INSERT の行のトリガー、SQLSTATE `ZR003`）で拒む。確定した処方に、新しい版も監査もないまま薬・時点が増えるのを防ぐ。正しい流れは「中身 → 行 → 時点ごとの量 → 下書きの差し替え・版」の順に書くので当たらない。AFTER にしたのは、値の CHECK・外部キーの拒否を先に出すため。中身の ID はその場で作る uuid なので、同じ中身への同時の書き込みは考えない（行のロックは中身の表の UPDATE の権限が要るので使わない）。`prescription_version` に `(tenant_id, content_id)` の索引を置く。

`orders.prescription_draft`（下書き。版ごとに1行）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`prescription_id`・`version_number` | | 主キー。`CHECK (version_number >= 1)` |
| `patient_id` | `uuid` | 非NULL、処方への複合の外部キー |
| `author` | `uuid` | 非NULL |
| `content_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, content_id, prescription_id, patient_id) REFERENCES orders.prescription_content (tenant_id, id, prescription_id, patient_id)`（**同じ処方・同じ患者の中身だけ**） |
| `revision` | `integer` | 非NULL、`CHECK (revision >= 1)`（保存のたびに1つ増やす） |
| `last_drafted_at` | `timestamptz` | 非NULL |
| `finalized_version_id` | `uuid` | NULL 可、`FOREIGN KEY (tenant_id, finalized_version_id, prescription_id) REFERENCES orders.prescription_version (tenant_id, id, prescription_id)` |
| `discarded_at`・`discarded_by` | | `CHECK ((discarded_at IS NULL) = (discarded_by IS NULL))`、`CHECK (finalized_version_id IS NULL OR discarded_at IS NULL)`（確定と破棄の両方はない） |

`orders.prescription_version`（確定した版。追記だけ。REQ-404 の2）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`PrescriptionVersionId`） |
| `tenant_id`・`prescription_id`・`patient_id` | `uuid` | すべて非NULL。処方への複合の外部キー |
| `version_number` | `integer` | 非NULL、`UNIQUE (tenant_id, prescription_id, version_number)` |
| `supersedes_version_id`・`correction_reason` | | 記録の版と同じ CHECK：`CHECK ((version_number = 1) = (supersedes_version_id IS NULL))`、`CHECK ((version_number = 1 AND correction_reason IS NULL) OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason)) BETWEEN 1 AND 500))`（版1は NULL、版2以降は前の版と理由が要る。訂正の理由も前の版もない2つ目の「今の確定版」を DB が拒む。REQ-405 の口。今は常に版1） |
| `content_id`・`content_complete` | `uuid`・`boolean` | どちらも非NULL。`CHECK (content_complete)`、`FOREIGN KEY (tenant_id, content_id, prescription_id, patient_id, content_complete) REFERENCES orders.prescription_content (tenant_id, id, prescription_id, patient_id, complete)`（**揃った中身だけ・同じ処方の中身だけを確定できる**） |
| `author`・`finalized_by` | `uuid` | 非NULL、`CHECK (finalized_by = author)`（代行入力で置き換える。記録と同じ） |
| `finalized_at` | `timestamptz` | 非NULL、既定 `now()` |
| `finalized_from_revision` | `integer` | 非NULL |
| `finalize_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, finalized_by, finalize_request_id)` |
| `patient_demographics_version` | `integer` | 非NULL（ADR-0022） |
| `acknowledged_note_lines` | `smallint[]` | 非NULL、既定 `'{}'`（補足の量を医師が確かめた行。REQ-402 の3） |

- `UNIQUE (tenant_id, id, patient_id)`（写した元の外部キーの参照先）、`UNIQUE (tenant_id, id, prescription_id)`。
- 「今の確定版」は、`supersedes_version_id` で指されていない版で、取消（REQ-405 で足す追記だけの表 `orders.prescription_cancellation`）がないもの。この判定は Orders の中の1つの照会（`CurrentFinalizedVersions`）にまとめ、写す元の候補・一覧・時系列・BL-4 のすべてが使う。

## 6. 手順

すべて1つの作業の単位のトランザクション。ロックの順は visit-flow.md 6.0 のとおり（受付の行 → 自分の行 → 監査）。

### 6.1 照合（どの操作にも共通）

- 受付をパスに持つ操作（作成・一覧・写す元の候補）：`LockAsync` か `IEncounterDirectory.GetAsync` で読んだ受付の患者を正とする。作成の本文の `patientId` がそれと違えば 409 `prescription-context-mismatch`。
- 処方をパスに持つ操作（保存・確定・破棄）：本文の `patientId`・`encounterId` を処方の行の患者・受付と照らし、違えば 409 `prescription-context-mismatch`。何も書かない（拒否の記録は残す）。
- 画面は、本文の `patientId`・`encounterId` を、開いている受付（画面の URL の受付）から入れる（記録と同じ。画面の側は `prescriptions-ui.md` 3節）。

### 6.2 作成（写さない）

`POST /api/encounters/{encounterId}/prescriptions`

1. `LockAsync(受付)`。見えなければ 404。本文の `patientId` と照らす（6.1）。
2. 同じ職員の同じ `requestId` の処方があれば、同じ受付・同じ患者・同じ写した元なら 200 で同じものを返す。違えば 409 `request-id-reused`。
3. 取消の受付なら 409 `encounter-cancelled`。`examination_finished`・`awaiting_billing` なら 409 `encounter-examination-finished`（3.3。記録の確定の後に下書きを作らせない）。受付の状態は手順1でロックして読んだものを使う。
4. 処方・空の中身（行なし、`complete = false`、`dispensing` は本文、既定 `outside`）・版1の下書き（`revision = 1`）を足す。
5. 監査 `prescription.draft_created`。

同じ受付に下書きを複数持てる（院外と院内を分ける、など）。二度押しは `requestId` で防ぐ。

### 6.3 確定

`POST /api/prescriptions/{prescriptionId}/finalize`

1. 処方の行を読む（見えなければ 404）。6.1 の照合。
2. `LockAsync(受付)`。取消なら 409 `encounter-cancelled`。
3. 同じ `requestId` の版があれば、同じ処方で `finalized_from_revision` が `expectedRevision` と同じならその版を 200 で返す。違えば 409 `request-id-reused`。
4. 下書きを `FOR UPDATE` で読む。作成者でなければ 403 `not-draft-author`。破棄済みは 409 `draft-discarded`、確定済みは 409 `draft-already-finalized`、`revision` が違えば 409 `draft-revision-conflict`。中身が `complete` でなければ 400 `prescription-incomplete`（揃っていない行の番号と、行ごとの `lineProblems`。7.2）。保存のときの `complete` だけに頼らず、今読んだ行に同じ判定（`MasterIndex.IsComplete`）を当て直し、投与総量の要る行（注射・外用）に投与総量がなければ同じ 400 で止める（#911 より前に保存した下書きと、投与総量だけが欠ける中身を受ける取り込みで、`complete = true` のまま残りうるため。#911）。
5. 各行の薬・単位・用法を今の版（`master_current`）で確かめる。行の版が今の版でない、薬・用法が今の版にない、`available = false` のどれかなら 409 `master-entry-unavailable`（行の番号と理由 `drug-unavailable`・`usage-unavailable`・`release-outdated`）。REQ-403 の3。
6. 補足の量（4.5）：当たった行が `acknowledgedNoteLines` にすべて入っていなければ 409 `note-quantity-unacknowledged`。
7. 患者の基本情報の版の番号を読む。
8. 版を足し（`content_id` は下書きの今の中身）、下書きの `finalized_version_id` を入れる。受付の状態は変えない（3.3）。
9. 監査 `prescription.finalized`。

操作の権限 `order.confirm`（医師だけ。設定で変えられない。REQ-404 の1）で、看護師・管理栄養士・医事職員は 403（何も書かない。拒否の記録は残す）。

「結果が分からない」（503 `commit-outcome-unknown`）のときは同じ `requestId`・`expectedRevision` で送り直す（手順3で同じ版が返る。REQ-404 の3）。

### 6.4 写す（REQ-403）

作成の本文に `copyFromVersionId` を入れる。6.2 の手順1〜3の後に：

1. 写す元の版を読む。見えなければ 404 `copy-source-not-found`。元の処方の患者が受付の患者と違えば 409 `copy-source-mismatch`（中身を返さない。REQ-403 の4）。DB の外部キー（5.3）も同じことを拒む。
2. 元の処方ごとの勧告ロック `pg_advisory_xact_lock(hashtextextended('orders.prescription:' || tenant_id || ':' || 元の prescription_id, 0))` を取ってから、元が今の確定版か（`CurrentFinalizedVersions`）を確かめる。違えば 409 `copy-source-not-current`（REQ-403 の6・7）。
   - 行のロック（`FOR SHARE`・`FOR UPDATE`）は使わない。PostgreSQL の行ロックの句には表の UPDATE の権限が要り、`zero_app` は `orders.prescription` と版の表に SELECT・INSERT しか持たない（visit-flow.md 5節の「INSERT・SELECT だけの表の行はロックできない」と同じ理由。#438 のセキュリティ確認で一時の DB に当てて確かめた）。**`orders.prescription`・`prescription_version` は SELECT・INSERT のままにし、ロックのために UPDATE を与えない**（与えると、アプリの接続から処方の `patient_id`・`encounter_id`・`copied_from_version_id` を書き換えられる形になる）。勧告ロックは表の権限が要らず、`StaffEndpoints` の `access.staff.roles` と同じ形。
   - REQ-405 の訂正・取消は、**同じ鍵の勧告ロック**を取ってから版・取消の行を足す（行のロックは使わない）。写す側は今の受付 → 元の処方の勧告ロック、訂正の側は元の受付 → 元の処方の勧告ロックの順で、どちらも「受付 → 処方の勧告ロック」の順なので逆順にならない（visit-flow.md 6.0 の「受付の行 → 自分の行」の「自分の行」を勧告ロックで置き換える）。トランザクションの終わりで自動で外れる `_xact_` の版だけを使う。
   - 鍵の衝突（別の処方が同じ 64 ビットの値になる）は、無関係の処方の操作を余分に待たせるだけで、誤りにはならない。
3. 元の中身の行を、新しい中身に写す。行ごとに、薬の行と単位の行、用法の行が、今の版に**同じ内容で**あれば（コード・名前・製剤の単位・含量・`available = true`・単位の基準と桁が同じ、投与総量の単位の集まり（符号・表示名・桁）が同じ。#911、`prescription-slips.md` 5.2）、今の版を指して写す。投与総量の列（`total_amount`・`total_unit`・`total_unit_decimals`）も写す。同じでなければ、元の版を指したまま写す（DB の外部キーは古い版の行で満たされる）。この行は一覧で印（`availability`）が付き、5の確かめで確定できない（REQ-403 の3）。医師が選び直すと今の版になる。
4. 新しい中身の `complete` は、写した行がすべて揃っていれば true（ただし今の版でない行があれば確定は手順5で止まる）。`dispensing` は元のものを写す。
5. 処方の `copied_from_version_id` に元の版を入れる。元の版・中身は変えない（REQ-403 の1・5）。

写す元の候補は `GET /api/encounters/{encounterId}/prescription-sources`（7.4）で、受付の患者の今の確定版だけを返す。パスに患者IDを取らず、受付から患者を決める（画面が別の患者の ID を渡す経路を作らない）。

### 6.5 記録の確定との関係（Records の変更。3.3）

visit-flow.md 6.2 の手順4（下書きの確かめ）の後、手順5の前に足す：記録の種類が医師の SOAP なら `IEncounterOpenOrderDrafts.ListAsync(受付)` を呼び、1件でもあれば 409 `open-prescription-drafts`（件数と作成者の `StaffId` を返す。中身は返さない）。

- 受付の行は手順2でロック済み。処方の下書きを作る操作（6.2）も同じ受付の行をロックするので、「数えた後に下書きが増えて記録が確定する」は起きない。保存（6.7）は下書きを増やさない。
- 記録の確定の後は、6.2 の手順3が作成を拒むので、この確かめをすり抜けて下書きができる経路はない（3.3 の不変条件）。2件目の SOAP の確定でもこの確かめは呼ぶが、その時点で下書きは0件のはずで、1件でもあれば不変条件が崩れた印として 409 にする（止める側に倒す）。
- 他の医師の下書きも数える（受付の状態は医事職員が見るもので、誰の下書きかによらない）。その医師に破棄か確定を頼むことになる（13節の3）。

### 6.6 下書きの破棄

`POST /api/prescriptions/{prescriptionId}/discard`（本文：`patientId`、`encounterId`、`expectedRevision`）。6.1 の照合、`LockAsync`、作成者だけ（403）、確定済みは 409、`revision` を照らす。`discarded_at`・`discarded_by` を入れる。行は消さない（ADR-0024：下書きに DELETE を与えない）。二度目は同じ結果の 200。監査 `prescription.draft_discarded`。

### 6.7 保存

`PUT /api/prescriptions/{prescriptionId}/draft`。受付のロックは取らない（記録の保存と同じ）。6.1 の照合、下書きを `FOR UPDATE`、作成者（403）、破棄・確定済み（409）、`revision`（409 `draft-revision-conflict`）。本文の行を 4.4 の規則で読み、行ごとの誤りを 400 で返す（下の 7.3）。誤りがなければ新しい中身と行を足し、下書きの `content_id` を差し替え `revision` を1つ増やす。

- 行の薬・単位・用法は本文の符号と、画面が検索した版（`drugReleaseId`・`usageReleaseId`）で受ける。版が今の版でなければ 409 `master-release-changed`（画面はマスタを読み直す）。写した行で古い版のままの行は、変えていなければ古い版のまま受け付ける（6.4 の3）。
- 量がまだない行（薬だけ選んだ行）は保存できる（中身は `complete = false`）。量の値・単位・基準の**一部だけ**がある行は 400（`dose-incomplete`）。基準・単位のない量の値は、保存でも受け付けない。
- 用法と日数（回数）は揃えて送る。片方だけの行は 400 `usage-duration-incomplete`（行の CHECK が「用法・日数は全部 NULL か全部ある」なので。#421 の実装で決めた。画面は両方が入るまで送らず、用法だけ選んだ状態は開き直すと消える）。
- 投与総量（#911。`prescription-slips.md` 3.4・3.5・7.6）：行の `total`（`amount` は文字列、`unit`）を受ける。片方だけは 400 `total-incomplete`。本文の版のその薬に投与総量の単位がない・違う単位は 400 `total-unit-not-allowed`（内服の薬に投与総量を入れたときも）。桁は 4.4 の規則の符号（`total.amount` に付け、`too-many-decimals` なら `allowedDecimals`）。中身の `complete` は、投与総量が要る薬（行の版の薬の `route` が `injection`・`external`）の行に投与総量があることも求める（`MasterIndex.IsComplete`。確定・印刷と同じ1つの判定）。頓用の用法（1日の回数がない）の行は、1日量の量は 400 `as-needed-requires-once`（`dose.per`）、日数の種類が「日」は 400 `as-needed-requires-times`（`duration.kind`）。

## 7. API

権限：書く操作は `order.confirm`、読む操作は `order.confirm.view`（どちらも今の `PermissionTable` の行のまま。医師だけ）。患者の情報を返す読みは、記録と同じく `IPatientAccessAudit.OpenAsync` を呼ぶ。本文の知らない項目は 400。書き込みの応答・409 は処方の中身を返さない（記録と同じ）。ただし保存（`PUT …/draft`）の 200 は、保存した `revision` の `review` と行ごとの `availability` を返す（その要求の本文とマスタから作る値で、他の処方や他の人の書いた中身を含まない）。409 は今までどおり中身を返さない。

保存の応答に `review` を返す理由（#442 の問い2）：返さないと、画面は保存（自動の保存は3秒ごと）のたびに一覧（7.3）を読み直し、そのたびに `IPatientAccessAudit.OpenAsync` が `patient.viewed` を残す。閲覧の監査が保存の回数で膨らみ、「誰がいつ患者を開いたか」が読みにくくなる。処方のためだけに閲覧の監査を省く例外を作ることもしない（`patient-background.md`・`visit-flow.md` 7.2 の閲覧の監査の口を崩さない）。保存は照合（6.1）と作成者の確かめを通った後に応答し、監査 `prescription.draft_saved` を既に残すので、新しい監査は要らない。

### 7.1 マスタ

| API | 内容 |
| --- | --- |
| `GET /api/order-masters/drugs?q=&limit=` | 今の版の、使える薬の検索（名前・かな・コードの前方一致、上限50）。項目：`releaseId`、`source`、`version`、`code`、`name`、`productUnit`、`strength`（`amount`・`unit` か `null`）、`route`、`units`（`code`・`label`・`substance`・`decimals`） |
| `GET /api/order-masters/usages` | 今の版の、使える用法の全件。`releaseId`、`source`、`version`、`code`、`name`、`timings`、`timesPerDay`、`durationKind` |

### 7.2 作成・保存・確定・破棄

| API | 本文 | 応答 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/prescriptions` | `requestId`、`patientId`、`dispensing`（省略で `outside`）、`copyFromVersionId`（任意） | 201：`prescriptionId`、`revision`。6.2・6.4 |
| `PUT /api/prescriptions/{prescriptionId}/draft` | `patientId`、`encounterId`、`expectedRevision`、`dispensing`、`lines`（下） | 200：`revision`、`lastDraftedAt`、`normalized`（全角を直した量・日数の文字列を行ごとに。REQ-402 の12）、`review`（保存した `revision` のもの。7.3 と同じ形）、`availability`（行ごとに。`lineNo` と 7.3 の値） |
| `POST /api/prescriptions/{prescriptionId}/finalize` | `requestId`、`patientId`、`encounterId`、`expectedRevision`、`acknowledgedNoteLines` | 200：`prescriptionId`、`versionId`、`versionNumber`、`finalizedAt`、`encounterStatus` |
| `POST /api/prescriptions/{prescriptionId}/discard` | `patientId`、`encounterId`、`expectedRevision` | 200 |

`lines` の1件：

```json
{
  "lineNo": 1,
  "drugReleaseId": "…", "drugCode": "ZX0001",
  "dose": { "mode": "uniform", "amount": "1.5", "unit": "tablet", "per": "once", "substance": "product" },
  "usageReleaseId": "…", "usageCode": "ZU0103",
  "duration": { "kind": "days", "value": "28" },
  "note": ""
}
```

- 時点ごと：`"dose": { "mode": "per_timing", "unit": "unit", "substance": "product", "doses": [ { "timing": "morning", "amount": "6" }, { "timing": "noon", "amount": "4" }, { "timing": "evening", "amount": "8" } ] }`。
- 量・日数は**文字列**で受ける（JSON の数値は浮動小数点として読まれうるため。4.4 の規則で読む）。`dose`・`usageCode`・`duration` は省略できる（量がまだない行）。
- `substance` は本文で受け、選んだ単位のマスタの `substance` と違えば 400 `dose-basis-mismatch`（画面の取り違えを黙って直さない）。
- 400 の本文：`errors` に `lineNo`・`field`（`dose.amount`・`doses[1].amount`・`duration.value` など）・`code`（4.4 の理由の符号、`unit-not-allowed`、`timing-not-in-usage` など）・`allowedDecimals`（桁のとき）。
- 投与総量（#911。注射・外用の行）：行に `"total": { "amount": "3", "unit": "kit" }`（量と同じく文字列。単位はその薬の投与総量の単位だけ。6.7）。`field` は `total`・`total.amount`・`total.unit`。
- 確定の 400 `prescription-incomplete`（揃っていない行がある）の本文：`lines`（揃っていない行の番号）と `lineProblems`（行ごとに `lineNo`・`reasons`（`incomplete`・`total-quantity-missing`）・`totalQuantityCause`（投与総量がないときだけ。`not-entered`＝医師が入れていない、`reselect-current-drug`＝古い版の薬なので今の版の薬を選び直す、`master-update-required`＝今の版の同じ薬にも投与総量の単位がなく、マスタの更新が要る）・`message`（その行の文）。画面は `totalQuantityCause` の符号から自分の文（`web/src/prescriptions/format.ts` の `totalMissingText`。「一覧の薬」など画面の言い方）を出し、`message` は画面以外の呼び手のための控えとする。2つの文は言い方が違うが、言う中身（何が足りず、誰が何をするか）は同じに保つ（#911 のコードの R2））。`master-update-required` の行があれば、`title` も「マスタの更新が要ります」と言う（`prescription-slips.md` 3.4 の R9）。

### 7.3 受付の処方の一覧

`GET /api/encounters/{encounterId}/prescriptions`（記録の一覧と同じ形）：応答の先頭に `encounterId`・`patientId` を置き、その下に次の配列を置く。`encounterId`・`patientId` は `IEncounterDirectory.GetAsync` で読んだ受付の値（6.1 で正とするもの）。今の記録の一覧（`RecordsEndpoints.ListAsync`）が既に先頭に返している形にそろえる（画面が、遅れた応答やサーバーの誤りを開いた受付と照らすため。#442 の問い1）。

| 配列 | 1件 |
| --- | --- |
| `finalized` | `prescriptionId`、`versionId`、`versionNumber`、`author`・`finalizedBy`（`staffId`・`displayName`）、`finalizedAt`、`copiedFrom`（下）、`dispensing`、`lines`（下）、`acknowledgedNoteLines` |
| `myDrafts` | `prescriptionId`、`versionNumber`、`revision`、`lastDraftedAt`、`copiedFrom`（下。元の `lines` も含む）、`dispensing`、`complete`、`lines`、`review`（下） |
| `otherDrafts` | `prescriptionId`、`author`（中身を返さない。REQ-302 の4 と同じ） |

`lines` の1件（読み）：書いた値（7.2 と同じ形。量は保存した文字列ではなく正規の10進の表記）に加えて、`drugName`、`drugSource`・`drugVersion`、`usageName`、`usageSource`・`usageVersion`、`unitLabel`、`availability`（`ok`・`drug-unavailable`・`usage-unavailable`・`release-outdated`。下書きと写す元の候補の行にだけ付け、確定した版の行には付けない）、`total`（投与総量の `amount`・`unit`・`unitLabel`。ないときは `null`）、`totalRequired`（行の版の薬が投与総量を要るか）、`totalUnits`（行の版のその薬の投与総量の単位 `code`・`label`・`decimals`。#911）。薬の検索（7.1）の1件にも `totalRequired`・`totalUnits` を足した。

`copiedFrom`（写した元の要約。写していなければ `null`。#442 の問い3）：`versionId`、`versionNumber`、`finalizedAt`、`finalizedBy`（`staffId`・`displayName`）、`dispensing`、`serviceDate`・`acceptedAt`・`department`（**元の処方の**受付の診療日・受付の時刻・診療科。写した先の受付の値ではない。#1397）。`myDrafts` の `copiedFrom` にだけ、元の版の `lines`（`finalized` の行と同じ形。`availability` は付けない）を足す。

- 写した元は、複合の外部キー `(tenant_id, copied_from_version_id, patient_id)`（3.4・5.3）で同じ患者の版に限られる。同じ一覧の読み（`OpenAsync` を通した後）で返すので、別の患者の情報が混ざる道はない。
- 元の行を下書きの一覧に付ける理由：写す元の候補（7.4）から引く形では、元が候補の上限（20件）より古いときと、REQ-405 の後に元が訂正・取消されたときに引けない。元の版は変わらない（REQ-403 の5）ので、下書きに付ければいつでも同じものを見比べられる。下書きは1受付に数件で行も少なく、応答の重さは問題にならない。
- `finalized` の側は要約だけにする（行まで付けると、版を辿る閲覧（REQ-405 の後）と役目が重なる）。

`review`（確定前の確認に使う。REQ-404 の5、REQ-402 の14。サーバーが 4.4 の規則で作り、画面は計算しない）：行ごとに

- `once`：1回量（`amount`・`unitLabel`・`per`・`substance`）か、`notConvertible`（理由）。時点ごとの量のときは `timed`（時点と量の並び）
- `daily`：1日量か `notConvertible`（`varies-by-timing` など）
- `ingredient`：製剤量で入れた行の成分量か `notConvertible`（`no-strength`）。成分量で入れた行は製剤量。**入れた基準のまま**換算した値で、`once` と同じ形（`per` つき）で返す：1回量で入れた行は1回分、1日量で入れた行は1日分、時点ごとに入れた行は時点ごとの並び（`timed`）。もう一方の基準（1回分から1日分など）の成分量は返さず、画面も掛け算・割り算で作らない（4.4 の `DoseRules` を一か所に保つ。#442 のレビューの必須1）
- `noteHasQuantity`：補足に量が書かれている（4.5）
- `blocking`：確定を止める理由の一覧（`incomplete`・`total-quantity-missing`・`master-entry-unavailable`。`incomplete` は量・用法・日数の欠けだけ）
- `total`（投与総量の `amount`・`unitLabel`。ないときは `null`。換算も比べもしない）、`totalRequired`、`totalQuantityCause`（投与総量が要るのにないときの理由。7.2 の確定の 400 と同じ符号。#911、`prescription-slips.md` 7.6）

`review` は一覧と保存の応答（7.2）で同じ関数（4.4 の `DoseRules` の結果）から作り、別の計算をしない。

確定の要求の `expectedRevision` に、この `review` を読んだときの `revision` を入れる（医師が見た確認の一覧と確定した中身が同じであることを `revision` と `content_id` で保つ）。

### 7.4 写す元の候補と前回の処方

`GET /api/encounters/{encounterId}/prescription-sources?limit=`：受付の患者の、今の確定版（`CurrentFinalizedVersions`）を**受診の新しい順**に（上限20）。順と切り方は、受付の（診療日、受付の時刻、受付の ID）の大きい順、同じ受付の中は第1版を確定した順（`record-history.md` 3節の決まりと同じもの `OrderVisits` を使う。確定の日時で並べて切ると、前回より前の処方を訂正したときにそれが1行目に来て、前回の処方が上限からこぼれうる。#1397）。応答の先頭に、7.3 と同じく `encounterId`・`patientId`（受付から決めた値）を置く（#442 の問い1）。項目は 7.3 の `finalized` と同じ（`copiedFrom` も要約だけで、元の `lines` は付けない）で、各行に `availability`（写したときに印が付くかを前もって見せる）と、その処方の受付の `serviceDate`・`acceptedAt`・`department`（どの受診の処方か。#1397）を付ける。この受付の処方も含む。訂正済み・取消の版は出さない（REQ-403 の6。REQ-405 の後、履歴として出すときは別の項目にし、写す操作の対象にしない）。

前回の処方の一覧（REQ-302 の5）は、#424 の時系列に `IPatientTimelineSource` で足す（4.2。12節の P-5）。項目は今の確定版だけで、訂正済み・取消は印つき（#424 の引き継ぎの受入条件）。

### 7.5 アレルギーの状態（REQ-402 の8）

処方の側にアレルギーの状態を写さない。画面は、既存の患者の帯の印（REQ-204 の5）と `patient-background.md` 7.1 の読む口を、受付の患者の ID で使う。「未確認」と「なし」の見分け（HZ-401）は、その読む口の3つの値をそのまま使う（処方の画面での置き方は `prescriptions-ui.md` 2.1・5節に書いた）。

## 8. 監査

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `prescription.draft_created` | 必須 | `prescription` | 6.2・6.4（写した元の版の ID を対象の補足に入れる） |
| `prescription.draft_saved` | 必須 | `prescription` | 6.7 |
| `prescription.finalized` | 必須 | `prescription_version` | 6.3 |
| `prescription.draft_discarded` | 必須 | `prescription` | 6.6 |
| 既存の `patient.viewed` など | 必須 | `patient` | 7.3・7.4（`OpenAsync`） |

- 薬の名前・量・補足は監査ログとアプリのログに出さない（ID から辿れる）。
- 拒否（403・409 の照合の誤り）は既存のとおり拒否の記録に残す。409 `prescription-context-mismatch`・`copy-source-mismatch` は、取り違えの未遂として拒否の記録に残す（記録の `record-context-mismatch` と同じ扱いにそろえる）。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別のタブ・別の患者の画面から保存・確定 | 409 `prescription-context-mismatch`、何も書かない（6.1） |
| 別の患者の処方を写そうとする | 409 `copy-source-mismatch`。DB の外部キーも拒む |
| 訂正済み・取消の処方、選んでから写すまでに訂正された処方を写す | 409 `copy-source-not-current` |
| 写した薬がマスタで使えない | 行に `availability` の印、確定は 409 `master-entry-unavailable` |
| 保存の間にマスタの版が変わった | 409 `master-release-changed`。画面はマスタを読み直す |
| 単位がその薬に使えない、基準が単位と合わない | 400 `unit-not-allowed`・`dose-basis-mismatch` |
| 桁を超える、0、負、全角、「,」 | 4.4 の符号で 400。丸めない |
| 医師以外の確定 | 403 |
| 二度押し・送り直し | `requestId` で同じ結果 |
| 確定の直前に別のタブで中身を変えた | 409 `draft-revision-conflict` |
| 補足の量を確かめていない | 409 `note-quantity-unacknowledged` |
| 処方の下書きを残して記録を確定 | 409 `open-prescription-drafts` |
| 処方のある受付を取り消す | 409 `encounter-has-records` |
| 取消の受付に処方を作る・確定する | 409 `encounter-cancelled` |
| 記録の確定の後（`examination_finished`・`awaiting_billing`）の受付に処方を作る | 409 `encounter-examination-finished`（3.3。下書きが「診察終了」のまま漏れる経路を作らない） |
| 同じ出典・版のマスタを、中身を変えて読み込み直す | 読み込みを止める（`master-version-content-changed`）。版の行への UPDATE・DELETE はトリガーが拒む（`ZR002`、3.2） |
| 別の医療機関の処方・受付の ID | 404（行単位のセキュリティで見えない） |
| マスタが読み込まれていない医療機関 | マスタの読みは空、作成はできるが保存は 409 `master-not-loaded`。ログに医療機関IDだけを出す |

危険事象の一覧（`docs/requirements/hazards.md`）には、実装のPRで次の2つを足す（#421 の受入条件。この設計メモでは足さない）：「別の患者・別の受付の画面で処方を入れる・確定する（写す元の取り違えを含む）」→ 6.1・6.4・11 の H2 の試験、「量の基準・単位の取り違え」→ 4.3〜4.4・5.3・11 の量の試験。

設計のレビュー（#438）で見えた次の危険も、同じ実装のPRで analyst に足してもらう（対策と試験の結び付けを書いておく）：

- 記録の確定の後の処方の下書きが「診察終了」のまま漏れる → 3.3・6.2 の手順3、11.1 の作成の拒否と順番を変える試験の不変条件
- マスタの版の中身が変わり、確定した処方の読み方が変わる → 3.2 のトリガーと要約値、11.1 のマスタの試験
- 補足に書いた量を見落とす（量の取り違えの事象に入れてもよい） → 4.5、11.1 の `NoteQuantityDetector` の試験
- 同じ受付で同じ薬を二重に確定する → 13節の8（判定は作らず、並べて見せる）
- 別の患者に確定した処方を REQ-405 まで取り消せず、写す元に出続ける → 13節の9
- HZ-008（処方での守りは M3）と HZ-105（処方のある受付の取消）の対策を、処方の試験（11.1 の H2・H1）に結び付け直す

## 10. 医療機器プログラムの見通し

入力の形式の検査（必須・単位・桁・数値の形）と、決まった式の換算（1回量×回数、含量での換算）、補足の文字の並びの検出だけで、`docs/research/samd-feature-classification.md` の F-11・F-12（非該当）の範囲。用量の判定（F-13）は作らない（4.6）。換算は医師が入れた値を別の基準で併記するだけで、量の妥当性を判断しない。

## 11. どう確かめるか

### 11.1 自動の試験（試験の名前は受入条件が分かるように）

量の型と規則（DB の要らない単体の試験）：

- `DoseAmount.Parse`：`"1.5"`（桁1）可、`"1.25"`（桁1）は `too-many-decimals`、`"1.50"`（桁1）可、`"１．５"` は `"1.5"` に直して可、`"1,5"`・`"1，000"` は `comma-not-allowed`、`"0"` は `not-positive`、`"-1"`・`"+1"`・`"1e2"`・`".5"`・`""` は `not-a-number`。日数 `"０"`・`"1.0"`・`"1000"` は拒む。
- `DoseRules` の規則ごと：1回量1.5錠×3回＝1日量4.5錠、頓用は `usage-has-no-daily-count`、時点ごと 6・4・8 単位は `varies-by-timing`、6・6・6 は18、1日量 1錠÷3回は `not-exactly-divisible`、含量 250mg/錠で 2錠＝500mg、含量なしは `no-strength`、500mg÷250mg＝2錠、300mg÷250mg は `not-exactly-divisible`。
- `NoteQuantityDetector`：当たる例（`1日2錠まで`、`２ｍｇ`、`6単位`、`5㎎に減量`、`10㎖`、`2㏄`、`5MG`、`5 Mg`、`50µg`、`1ｶﾌﾟｾﾙ`）と当たらない例（`2週後に`、`腹痛時`）。

DB（実DB、`tests/Zero.Api.Tests/Orders/`）：

- 量の組の CHECK：基準なし・単位なし・桁超え・0 の行を所有者でなく実行用の接続で直接 INSERT して拒まれる。薬に使えない単位、単位と違う基準・桁の行が外部キーで拒まれる。
- 別の患者の版を `copied_from_version_id` に入れた処方、別の処方の中身を指す下書き・版、`complete = false` の中身を指す版が拒まれる。
- 複合の外部キーの列の非NULL（5.3 の冒頭。MATCH SIMPLE で確かめが飛ぶ穴を塞ぐ）：実行用の接続で、次の列を1つずつ NULL にした行の INSERT が拒まれる（1列1本。NULL 以外の値は、NULL でなければ外部キーで拒まれる組＝別の患者・別の処方・揃っていない中身にして、NULL のときだけ通る形にならないことを確かめる）。`prescription_content` の `prescription_id`・`patient_id`、`prescription_line` の `content_complete`、`prescription_version` の `prescription_id`・`patient_id`・`content_id`・`content_complete`、`prescription_draft` の `patient_id`・`content_id`。`orders.drug_unit` の `drug_code`・`release_id` は所有者の接続で同じく拒まれる。
- 写す操作が実行用の接続（`zero_app`）で通る（6.4 の2の勧告ロック。行のロックの句を使うと権限の誤りで落ちる）。H2 の API の試験（写す）がこの役を兼ねる。権限の一覧の試験で、`orders.prescription`・`prescription_version` に UPDATE がないことも確かめる。
- 版の表・中身・行に実行用の接続で UPDATE・DELETE が拒まれる（権限の一覧の試験と、`DatabaseRoleGuard` の7）。マスタの表に実行用の接続で INSERT・UPDATE が拒まれる。
- 指されている中身への INSERT（5.3）：実行用の接続で、確定した版の中身と、開いている下書きの中身に、正しい値の行を足すと `ZR003` で拒まれ、版の指紋が変わらない。同じ行は誰も指していない中身には足せる。下書きを差し替えた後に、その中身の行へ時点ごとの量を足すと `ZR003` で拒まれる。
- 版の CHECK（5.3）：版9で前の版も理由もない版、前の版のない版2、理由のない（空白だけの）版2、前の版を指す版1が CHECK で拒まれ、前の版と理由のある版2は通る。
- マスタの版の不変（3.2）：所有者の接続でも `master_release`・`drug`・`drug_unit`・`usage` の UPDATE・DELETE がトリガーで拒まれる（`ZR002`）。同じ `(kind, source, version)` で中身を変えたファイル（含量を 250 から 500 に、単位の表示名・用法の名前を変える）を読み込むと止まり、行が変わらない。同じ中身の読み込み直しは何も変えずに成功する。`master_current` の切り替えはできる。
- 医療機関の分離（既存の共通の形に表を足す）。

API（受入条件ごと）：

- H2：本文の患者・受付が違う保存・確定・破棄が 409 で何も書かれない（`NFR027_…` と同じ形）。別の患者の版を写すと 409 で処方が作られない。訂正済みの版を写すと 409（訂正は REQ-405 の後に足す。それまでは DB に直接版を足して作る）。
- 確定：看護師・管理栄養士・医事職員で 403 と何も書かれない。二度送って版が1つで確定日時が同じ。補足の量の確認がないと 409。写した使えない薬の行で 409。
- H1：処方だけ確定しても受付の状態が変わらない。下書きがあると記録の確定が 409、破棄か確定の後に記録を確定すると `examination_finished`。`examination_finished`・`awaiting_billing` の受付への作成（写すときも）が 409 `encounter-examination-finished` で、処方の行が増えない。処方のある受付の取消が 409。
- 順番を変えても成り立つか（`design-and-verification.md` 3.5）：患者 P1・P1'（同じ読み）の受付を2つ開き、操作（作成、写す、保存、確定、破棄、記録の確定、相手の受付の ID で送る）を `System.Random(421)` などの固定の種で並べた列を流し、毎回「P1' の受付・患者に処方の行・中身・版が増えていない（P1' を開いた操作を除く）」「確定した版の中身が変わらない」「下書きのある受付が `examination_finished` でない」を確かめる。落ちたら種と操作の列を出す。
- 順番を変える試験の操作の列には「記録の確定 → 作成」の並びが必ず入るようにし（種を変えても入るよう、列の中に一度は差し込む）、3.3 の不変条件が設計どおりの実装で成り立つことを確かめる。
- わざと壊す確かめ：6.1 の照合を外す、5.3 の写した元の外部キーから `patient_id` を外す、6.5 の呼び出しを外す、6.2 の手順3の `examination_finished` の拒否を外す、の4つで試験が落ちることを実装のPRに書く。

画面（ブラウザの通し試験）：`web/e2e/record-mixups.e2e.ts` と同じ形で、2つのタブで P1・P1' の診察画面を開き、P1' のタブで処方を確定しても P1 に処方ができない（逆も）。画面の側の守り（遅れた応答・409 の後の自動の保存・アレルギーの読み直し・確定の止め方）の試験は `prescriptions-ui.md` 13.1 に並べた。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空のマスタを種まきしたアプリで、CASE-01 の場面6・7（P1 の前回の処方を写し、1つの量を変えて確定）を API と画面で通し、R6（写した元が P1 自身の D-28 の処方）と S1（写す向き）の合否を `docs/requirements/case-measurements.md` に書く。
- curl で、別の患者の版を写す・別の受付の ID で確定する・全角の量・「,」の量・桁超え・医師以外の確定を送り、応答と DB の行を見る。ログに薬の名前・量が出ていないことを見る。
- 空の DB と、架空のデータの入った DB の両方に移行を当てる。架空の処方を1受付3行×100受付で入れ、保存を10回ずつした後の中身の件数と一覧の応答の時間を見る（3.6 の見込みの確かめ）。

## 12. 作り直しなしに足せること・チケットの順

| 後のもの | 受け方 |
| --- | --- |
| 訂正・取消（REQ-405） | 版の `supersedes_version_id`・`correction_reason`（記録と同じ CHECK）、取消は追記だけの表を足す。写す側との競合は 6.4 の2と同じ鍵の勧告ロック（行のロックは使わず、処方と版の表に UPDATE を与えない）。→ #540 で 15節に決めた |
| 処方箋（REQ-511） | 確定した版の中身と `DoseRules` の併記をそのまま使う。全量（外用・注射の本数）の項目は 13節の2 |
| 会計連携（BL-4） | `IEncounterPrescriptionFacts` で確定した版を読む。量は 4.3 の型で渡す |
| 代行入力（REQ-307） | 版に `instructing_physician` を足し、`CHECK (finalized_by = author)` を置き換える（記録と同じ） |
| 検査の指示（REQ-410） | 同じ Orders に、同じ形（変えない指示の行・中身・下書き・版）で足す。6.5 の口の `OpenOrderDraft` の種類を足す |
| FHIR（ADR-0003） | 境界で MedicationRequest に変換する。時点ごとの量は時点ごとの dosageInstruction、単位は単位の符号から UCUM などへの対応表（変換の実験のチケットで） |

#421 の中の作る順（1つのPRでも、分けてもよい。分けるときは開発担当が決める）：

- P-1 マスタの表・種まき・量の型と `DoseRules`・`NoteQuantityDetector`（単体の試験）
- P-2 処方の表・作成・保存・確定・破棄・一覧（H2 の API の試験）
- P-3 写す（6.4）
- P-4 Records・Reception の変更（6.5、取消の口）と H1 の試験
- P-5 時系列に足す（#424 の取り込みの後。`IPatientTimelineSource` の型を決める）と書き出し（#274）：書き出しは別のチケットを起こすことを勧める。形は「処方・中身・行・時点の量・下書き・版を書き出し、マスタは書き出さず、行の版は出典と版の文字で書く。取り込む先に同じ出典と版のマスタがなければ取り込みを止める」。→ #447 で `docs/specs/tenant-export.md` 15節に決めた（取り込み先の ZERO が持つマスタのファイルから、同じ出典・版・中身の要約値の版を読み込む。ADR-0039）
- 画面（`prescriptions-ui.md`）と通し試験（その 13.1）

## 13. 未決事項

1. 病名（REQ-401）のモジュール：Orders に入れるか、別にするか。病名は指示ではなく患者の問題の一覧なので、病名のチケットの設計で決める。病名のマスタは、3.2 の版の表の `kind` に `disease` を足せば同じ形で持てる。→ #466 で Orders に置き、マスタも同じ版の表に足した（`docs/specs/diseases.md`）。
2. 全量（外用の g、注射の本数）と、処方箋・会計連携に要る調剤の量：REQ-511・BL-4 の設計で、行に「全量」の項目（量の型の `DosePer` に `Total` を足すか、別の列か）を決める。BL-4 では全量を送らない（`billing-medical-data.md` 4.4・11節の3）。REQ-511 のチケットで決める。今の架空のマスタは、内服の錠・カプセルと、インスリン製剤の単位（日数で出す）に限る。→ #541 で決めた（`docs/specs/prescription-slips.md` 3.4・5.2・5.3、ADR-0056 の決定3：投与総量を別の型 `TotalQuantity` と行の別の列で医師が入れ、単位はマスタの `orders.drug_total_unit` だけ。この節の 5.3・6.3・6.4・6.7・7.2・7.3 は #911・#541 の実装の PR で直した）。残り：会計連携に投与総量を送るか（`prescription-slips.md` 15節の9）、内服用滴剤（同8）。
3. 他の医師の処方の下書きが残って記録が確定できないとき：作成者でない医師に破棄を許すか（理由つき）。まず作成者だけで作り、架空の流れで困るかを見る。
4. 照合の部品の切り出し：検査の指示（REQ-410）を足すときに改めて見る（3.4）。
5. 本物のマスタの件数（数万件）での、医療機関ごとの持ち方の重さ（3.2 の B への見直し）：M4 の前、OQ-09 の入手の後。
6. マスタの版の行を消す流れ（医療機関の削除、保存期間の後の削除）：3.2 のトリガーは DELETE も拒むので、その流れを作るチケットで扱いを決める。
7. 記録の確定の後に処方を足す流れ：今は 409 で止める（3.3）。受付の状態の手での戻し（visit-flow.md 10.1。`in_examination` へ戻す）を作るチケットで、戻した後に処方を足し、記録の確定か手での前進で `examination_finished` に戻す流れを決める（手での前進は 6.5 と同じ確かめを通すこと）。それでも足りなければ、3.3 の案 E と比べて決める。

レビュー（#438）の推奨の申し送り（関連する次の変更で扱う）：

8. 同じ受付の他の処方（確定したもの・自分の下書き）を確定前の確認に並べて見せる（重複の判定はしない。F-13 にしない）：`prescriptions-ui.md` 5節（「この受付の他の処方」）と P-2。
9. REQ-405 を、BL-4 の送信と架空の通しで写す操作を当たり前に使い始める前に置く（別の患者に確定した処方が写す元に出続けるため）：REQ-405 のチケットの順で。→ #540 で 15節に決めた（取消した処方を `CurrentFinalizedVersions` から外す）。
10. 受付の取消を止める「処方がある」（`IEncounterRecordPresence`）に、破棄しただけの処方を数えるかを1行決め、試験に入れる：P-4。→ #540 で 15.4 に決めた（破棄だけの処方・取消した処方は数えない）。
11. `IEncounterRecordPresence` の両方の登録の確かめを、Reception ではなく宿主（`Zero.Api`）か各モジュールの側に置く（Reception が右のモジュールの名前を知らないように）：P-4。
12. `prescription_draft` の `finalized_version_id`・`discarded_at`・`discarded_by` を、NULL から値へ一度だけ入れられるトリガーにする（記録の `record_draft.finalized_version_id` の既存の問題と一緒に）：P-2。→ #540 で 15.5 のトリガーに入れた。
13. 変換の先の単位がその薬の `drug_unit` にないときの扱い（`NotConvertible` の `no-target-unit` にするか、含量の単位の桁を `drug` に持つか）：P-1 の `DoseRules` の単体試験で。
14. 散剤で両方の基準を同じ単位（`g`）で書く薬を足すときの `drug_unit` の主キー（単位の符号を分けるか、主キーに基準を入れるか）：13節の2と一緒に、散剤をマスタに足すとき。 → #1668 で「主キーに基準を入れる」に絞った（符号を分けると、違う符号が同じ表示になる。`order-master-loading.md` 12節の6）。
15. 読みの権限（`order.confirm.view` が医師だけ）を、看護師・医事職員が処方を見る場面に合わせて見直す：P-5・REQ-511。→ #541 で決めた（`prescription-slips.md` 8.1、ADR-0056 の決定6）：`order.confirm.view` は変えず、処方箋の印刷を許された職員に、受付の処方箋の一覧で今の確定版と取消した版の印字の行だけを見せる。印刷・交付・始末は `prescription.print`（医師・医事職員。看護師は設定 `staff.prescription_print_roles` で足す）、読みは `prescription.print.view` で、#541 で実装した。
16. `ModuleStructureTests.AllowedReferences` に、依存の向きどおりに `Zero.Modules.Orders` の行を足し、`BillingLink`・`Zero.Api` の許可に `Orders` を足す（関門を広げる変更ではない）：P-1・P-4。
17. `acknowledged_note_lines` の要素の範囲（1〜50）の CHECK：見送ってよい（行の番号の取り違えは 409 の照合で先に止まる）。

セキュリティ確認（#438、対象 744f9b0）の推奨の申し送り：

18. マスタの版の表（`master_release`・`drug`・`drug_unit`・`usage`）に `BEFORE TRUNCATE … FOR EACH STATEMENT` のトリガーを足し、所有者の `TRUNCATE`（`CASCADE` つきで処方まで消えるもの）も拒む。行単位のトリガーは TRUNCATE で動かないため、3.2 の「どの役割からも書き換え・削除できない」はそれで初めて成り立つ：P-1。
19. `NoteQuantityDetector` で、マスタの単位の表示名を正規表現に組み込むなら `Regex.Escape` を通し、`matchTimeout` を付ける（正規表現を使わない比べ方でもよい）。本物のマスタの表示名がそのまま検出の式になるため：P-1。
20. 境界の書式の検査をそろえる：4.4 と値の型（`DrugCode` など）の正規表現の末尾を `\z` にする（`$` は末尾の改行の前でも当たる。PR #282）。量・日数の文字列と `q` に長さの上限を置く。マスタの符号の列（`drug.code`・`usage.code`・`drug_unit.unit_code`）に値の型と同じ書式の CHECK を置く：P-1。
21. `orders.usage` の時点と回数の CHECK を `cardinality(timings) = 0 OR (times_per_day IS NOT NULL AND times_per_day = cardinality(timings))` にする（`times_per_day` が NULL だと今の式は通る）：P-1。
22. 確定の要求の `acknowledgedNoteLines` は、補足の量が当たった行の番号のうち重複のないものだけを受け、それ以外は 400 にする（確かめていない行の番号や大量の値が、変えられない版に「医師が確かめた行」として残らないように。17 の CHECK の見送りとは別に、アプリの境界で確かめる）：P-2。
23. トリガーの例外の文言（`ZR001`・`ZR002`）には表と列の名前だけを入れ、行の値を入れない（Npgsql が伏せるのは DETAIL だけで、RAISE の文言はアプリのログに出る）：P-1・P-2。
24. 本物のマスタの読み込みのコマンド（OQ-09、M4 の前）は外から来るファイルを受ける境界として設計する：項目ごとの検証（符号の書式、名前・表示名の長さと制御文字、含量の範囲）、アプリの処理と分けた実行（所有者の接続を使うため）、読み込みの監査：そのチケットの設計で。 → #1668 で決めた（`order-master-loading.md`）。読み込みと切り替えは実装した。引っ越しで外のマスタを渡す口（同 7節）はこれから。

## 14. 画面と操作の流れ

`docs/specs/prescriptions-ui.md` に書いた（診察画面の中の「処方」の面、写す元の選び方、量と基準の見せ方、確定の確かめ、記録の確定との関係の見せ方）。画面が要るのにこの設計メモで受けていなかったものは、その 11節の「architect への問い」に並べ、4つとも 7〜7.4 で受けた（#442 の確かめ。問い4はサーバーを変えない決着）。

## 15. 訂正・取消（REQ-405。#540 で決めた）

- チケット：#540（M3-11、リスクA）。この節は実装の前の設計で、#540 を閉じない。元の文書は `docs/requirements/m3-m5-remaining-scope.md` の M3-11
- ADR：ADR-0041（この節で決めた。訂正の下書きと「診察終了」の関係で ADR-0036 の決定3の不変条件の範囲を狭め、取消・破棄の持ち方と、処方をすべて取消した受付の中途データの削除を決めた）
- 土台：`docs/specs/record-corrections.md`（#422、ADR-0037。記録の訂正・取消の形。この節はそれを処方に当て、違えるところだけ理由を書く）、`docs/specs/billing-link-m3.md` 12節（#431。送った後に変わった印・中途データの削除と送り直し・受付の取消）、`docs/specs/tenant-export.md` 15節（#447）、#488（削除の 409 の扱いの申し送り）
- 画面と操作の流れは、画面設計担当（`ux-designer`）が `docs/specs/prescriptions-ui.md` に節を足して書く（U-4）。ここでは画面が使う API とデータの形だけを決める

### 15.1 目的と利用場面

| 誰が | いつ | 何をする | 守ること |
| --- | --- | --- | --- |
| 医師 | 確定した処方の誤り（量・日数・薬）に気づく。会計の前・会計連携に送った後・処方箋を印刷した後のどれもありうる | 理由を付けて訂正し、新しい版を確定する（REQ-405 の1） | 医師が見ている最新の版からだけ訂正が始まる。古い版は残り、版を辿れる。訂正の前の内容は書き換わらない |
| 医師 | 別の患者（P1'）・別の受付に処方を確定してしまった（HZ-108・HZ-113 の後始末） | 理由と「取り違え」の区分を付けて取消す。正しい患者（P1）の処方は、P1 の受付で新しく作る | 取消した処方が、写す元の候補・前回の処方・会計連携・処方箋に「今の処方」として出なくなる（13節の9） |
| 医師 | 処方が要らなくなった（重複して確定した、など） | 理由を付けて取消す | 同上 |
| 医事職員 | 会計連携に送った後に、処方が訂正・取消された | 受付一覧の「送った後に変わった」の印を見て、中途データを削除して送り直す（billing-link-m3.md 12.4）。処方をすべて取消した受付では、削除だけをして閉じる（15.8） | 送った中身と今の中身の違いを見落とさない（HZ-111）。処方をすべてやめた受付でも、レセコンの中途データを消す道が止まらない（#488） |
| 医事職員 | 処方箋を印刷した後に、処方が訂正・取消された（M3-12 で印刷を足した後） | 受付一覧の印を見て、古い処方箋を回収・再発行し、持ち帰った後なら薬局へ連絡する（REQ-405 の2・4。連絡はソフトの外） | 印刷した版が今の版でないことを、受付一覧で知らせる口を用意する（15.9） |

危ないこと：

- 訂正の前の内容：医師の見ていない版（別のタブで既に訂正された版）から訂正を始める、訂正の下書きを別の患者の画面で書く、訂正済みの古い版を今の処方として読む。
- 会計連携：訂正・取消がレセコンに届かない（HZ-111）。処方をすべて取消した受付で、レセコンにやめた薬の中途データが残り、ZERO の受付も取り消せない（#488）。
- 取り違え：取消を「正しい患者に出し直した」と思い込む（記録の HZ-118 と同じ形）。取消した P1' の処方が P1' の次の受診で写される。
- 処方箋：訂正・取消の前の内容の処方箋が薬局に渡る（REQ-405 の2・4。M3-12 で閉じる）。

### 15.2 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-405 の1（理由が要る、アプリとDB、古い版が残る） | 15.5 の版の CHECK・取消の表の CHECK、15.6 の手順、15.7 の版の一覧 |
| REQ-405 の2（処方箋の印刷の後の知らせ） | 15.9（口と項目をこのチケットで置き、印刷の事実は M3-12 が入れる） |
| REQ-405 の3（会計連携を送った後の印と、取消・送り直しが要ることの示し） | 15.8（billing-link-m3.md 12.3・12.4 の形がそのまま働くことと、#488 の変更） |
| REQ-405 の4（持ち帰った後の薬局への連絡） | 15.9 の2（M3-12 で交付の記録を足すときに、同じ知らせに含める） |
| REQ-403 の6（訂正済み・取消を写さない） | 15.5 の `CurrentFinalizedVersions` に取消を足す。6.4 の手順2（勧告ロックの下の確かめ）はそのまま |
| REQ-302 の5、#448 の引き継ぎ（時系列で訂正済み・取消が正しく出る） | 15.7 の時系列 |
| REQ-323 の5（記録の取消で、残る処方を知らせて取消へ進める） | 15.7 の受付の処方の一覧と取消の応答（画面は ux-designer） |
| REQ-505 の1〜4 | 15.8 |
| #447（書き出し・取り込み） | 15.10 |
| 共通の【患者の照合】（m3-m5-remaining-scope.md 3節） | 15.6.0 |

### 15.3 比べた案と選んだもの

**1. 取消の持ち方**

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 追記だけの表 `orders.prescription_cancellation`（処方ごとに1行。`zero_app` は SELECT・INSERT） | 誰が・いつ・なぜ取消したかを、確定した版と同じ守り（表の権限）で残せる。記録の `record_voiding`（ADR-0037 の決定1）と同じ形 | 採る |
| B. 版の表に状態の列を足す | 版の表に UPDATE が要る（ADR-0024 が避けたもの。4.2 の「ロックのために UPDATE を与えない」とも食い違う） | 採らない |
| C. 取消を「中身が空の新しい版」で表す | 版の CHECK（揃った中身だけ。5.3）を崩し、「今の確定版」が空の処方として残る。BL-4 の明細の不変条件（今の確定版をすべて明細にする）にも例外が要る | 採らない |

**2. 訂正の下書きのやり直しと、下書きの破棄の持ち方**（record-corrections.md 10節の6、ADR-0037 の「処方の破棄の持ち方は訂正の設計で決める」）

今の下書きの主キーは `(tenant_id, prescription_id, version_number)` なので、訂正の下書き（版2）を破棄すると、同じ版の訂正をもう一度始められない（record-corrections.md 3.3 と同じ問題）。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 破棄は今の列（`discarded_at`・`discarded_by`）のまま。下書きに試みの番号 `attempt_number` を足して主キーに入れ、「処方ごとに生きている下書きは1つ」を**部分の一意の索引**で守る。破棄・確定の列は NULL から値へ一度だけ入れられる、を所有者のトリガーで守る（13節の12 をここで閉じる） | 処方の破棄には理由の要求がない（REQ-404・405 のどちらも求めない）。守りたいこと（生きている下書きは1つ、破棄・確定は戻らない、破棄した職員・時刻が書き換わらない）は、索引とトリガーで DB が守れる。今の版1の破棄の API・画面・書き出しの形を変えずに済む | 採る |
| B. 記録と同じく、破棄を追記だけの表に移す（ADR-0024 の「破棄は行を足す」、ADR-0037 の決定2） | 2つのモジュールの形がそろう。ただし今の列を表に移す移行と、書き出しの形・取り込みの確かめの作り直しが要る。記録で B を採った理由（理由つきの破棄の記録を、書き換えられる表に置かない）は、理由を持たない処方の破棄には当たらない | 採らない（処方の破棄に理由が要ると決めたときに見直す。ADR-0041） |
| C. 破棄した下書きの行を使い回す | 破棄の記録と食い違う | 採らない |

**3. 訂正の下書きと「診察終了」の関係**（ADR-0036 の決定3。3.3）

3.3 の不変条件は「`examination_finished`・`awaiting_billing` の受付に処方の下書きはない」。訂正は確定した後に行うので、多くは記録の確定の後（`examination_finished` 以降）に起きる。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 不変条件の対象を「新しい処方（版1）の下書き」に狭める。訂正の下書き（版2以降）は、取消でない受付ならどの状態でも作れ、**記録の確定は止めない**。ただし**会計連携の中途データの送信は止め**（15.8 の0）、置き去りにならないよう書き手に受付をまたいで見せ（15.7 の「閉じていない訂正の下書き」）、写す元の候補・時系列・処方箋の印刷に「訂正中」の印を付ける（15.7・15.9） | 記録の確定を止めない理由：止める相手は記録で、処方の訂正と関係のない記録の確定（記録の訂正の確定を含む）が止まる。送信を止める理由：訂正の下書きの間、医師が意図した中身（訂正）はまだ下書きにあり、元の確定版は誤りと分かった中身である。これを送れば、3.3 の H1（意図した処方が下書きのまま会計・処方箋から漏れる）と同じ形の漏れになる。「訂正を確定すれば変わった印で届く」は確定したときにしか成り立たず、置き去りにされた訂正の下書きでは印も出ない。印だけで知らせる形は 3.3 が案 E（どれか1つの見落としで漏れる）として退けたので、送信は止め、止められない読み（写す・時系列・印刷）には印を付けて、書き手の見落としを受付をまたいだ一覧で拾う | 採る（ADR-0041） |
| B. 訂正も `examination_finished` 以降では作らせない | 記録の確定の後に誤りに気づく場面（REQ-405 の「会計の前・処方箋を渡す前・渡した後」）のすべてで訂正できない | 採らない |
| C. 訂正の下書きも記録の確定（記録の訂正の確定を含む）を止める | 記録の訂正の確定が、無関係の処方の訂正の途中で止まる。漏れの害は送信と処方箋で起きるので、止めるならそちら（A の送信の止め方）で足りる | 採らない |
| D. 訂正の下書きは何も止めず、受付一覧の「処方の訂正中」の印だけで知らせる（この PR の初めの案） | 置き去りの訂正の下書きのまま、誤りと分かった元の版が送信・処方箋・次回の写しに使われ、変わった印も再発行の知らせも出ない（臨床安全レビューの指摘）。会計連携の中途データの送信の止め方も、黙って変わる | 採らない |

**4. 取り違えた処方の、正しい患者への書き直し**

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 書き直しの写しを作らない。P1' の処方を取消し、P1 の受付で新しく作る（P1 自身の前回の処方から写してよい） | 写す元は同じ患者の確定した版だけ（5.3 の `copied_from_version_id` の複合の外部キー。HZ-113 の主な守り。CASE-01-S1）を例外なく保てる。処方はマスタから選ぶ数行の構造化した中身で、記録の文章と違い手で入れ直す手間が小さい | 採る |
| B. 記録の書き直し（record-corrections.md 3.4）と同じく、取消した処方から別の患者へ写す | 写す元の患者の一致に例外を作り、その例外の条件（自分が取消した、取り違えの区分、同じ診療日、1つの取消から1つ）をすべて DB で守る仕組みが要る。例外の道が、別の患者の処方を写す（HZ-113）の入口になる | 採らない |

取消の応答と画面は、区分が「取り違え」のとき「正しい患者の処方はまだ出ていません」を示す（記録の HZ-118 の形。画面は ux-designer）。

**5. 処方をすべて取消した受付の中途データの削除**（#488）

今の削除（billing-link-m3.md 12.4）は「ZERO に今の処方・病名が1つもなければ 409 `no-prescriptions-to-resend`」。この止め方は、処方の見えない取り込み先（版6以前の書き出しから取り込んだ医療機関）で、削除の後に送り直せずレセコンの中途データだけが消えるのを防ぐためのもの（#433、tenant-export.md 14.2 の (b)）。REQ-405 の後は、処方をすべて取消した受付も同じ 409 に当たり、(1) レセコンにやめた薬の中途データが残り、(2) 受付の取消（12.6）が `MedicalDataLive` で止まり、(3) 「レセコンで直した」の記録（12.5）でも `MedicalDataLive` は外れない（12.5 の2つ目の点）。取り違えた受付（HZ-108）の後始末が、どの道でも閉じない。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 「処方が見えない」と「処方をすべて取消した」を分ける。今の処方・病名がなく、削除する世代の送った病名の明細が0件で、送った処方の明細の版がすべて、Orders が「取消した処方の版」と答える版なら、削除を許す。削除の後は「送り直すものなし」として閉じる（送り直しを求めない） | 取消は ZERO に行として残るので、Orders は「その版の処方を知っていて、取消した」と答えられる。見えない取り込み先では明細の版が Orders に見えないので、今の 409 の守りが残る | 採る（ADR-0041） |
| B. 今のまま 409 | 上の (1)〜(3) が閉じない | 採らない |
| C. 今の処方・病名が0なら、いつでも削除を許す | 処方の見えない取り込み先で、送り直せない削除を許す（#433 の守りを崩す） | 採らない |

**6. 処方箋の印刷の後の知らせの置き場所**（REQ-405 の2。M3-12 で使う）

印刷（M3-12）も Orders に置く（m3-m5-remaining-scope.md の M3-12 の「触るモジュール」）。印刷した版と今の確定版の比べは Orders の中で閉じ、受付一覧へは、Reception が定め Orders が実装する読みの口（記録の `IEncounterRecordStateSource` と同じ形。ADR-0023 の決定3：印は持たずに照会で決める）で渡す。訂正・取消の手順から Reception へ書き込む連動は足さない。

### 15.4 モジュールと責任

| モジュール | このチケットで受け持つこと |
| --- | --- |
| Orders | 訂正の下書きの作成・保存・確定、取消、下書きの破棄の対象の指定、版の一覧、書き手の閉じていない訂正の下書きの一覧。`CurrentFinalizedVersions` に取消を足す。下の口の実装の変更 |
| BillingLink | 中途データの送信を訂正の下書きで止める（15.8 の0）、削除の確かめ（15.8 の3）、削除の後の「送り直すものなし」の状態（15.8 の4）、「レセコンで直した」の確かめ（15.8 の5）。Orders の表は読まず、`IEncounterOpenOrderDrafts`・`IEncounterPrescriptionFacts` だけを使う（ADR-0002） |
| Reception | 新しい読みの口 `IEncounterOrderStateSource` を定め、受付一覧の行に項目を足す（15.7） |
| Records | 時系列の要求の型 `PatientTimelineQuery` に `IncludeVoided` を足し、Orders の口に渡す（15.7）。`IEncounterOpenOrderDrafts` の行の型 `OpenOrderDraft` に `IsCorrection` を足し、記録の確定は `IsCorrection = false` の行だけで止める（下の表） |
| 画面 | ux-designer が `prescriptions-ui.md` に節を足す |

口の変更（左が口を定め、右が実装する。ADR-0023 の決定4）：

| 口 | 定める | 実装する | 変えること | 登録がないとき |
| --- | --- | --- | --- | --- |
| `IEncounterPrescriptionFacts` | Orders | Orders | `CurrentVersions` から取消した処方の版を除く（`CurrentFinalizedVersions` を使うので自動）。`CancelledVersions`（その受付の、取消した処方のすべての確定版の ID）と `LastCancelledAt` を足す | ― |
| `IEncounterPrescriptionContents` | Orders | Orders | 取消を除く（同上） | ― |
| `IEncounterOpenOrderDrafts` | Records | Orders | 確定も破棄もしていない下書きを、版1も訂正（版2以降）も今までどおりすべて返し、行に `IsCorrection`（版2以降なら真）を足す。**呼ぶ側で絞る**：Records の記録の確定は `IsCorrection = false` の行が1件でもあれば 409（今の `open-prescription-drafts`。15.3 の3）。BillingLink の中途データの送信は今までどおり全件を数え、`IsCorrection = true` の行があれば 409 `open-prescription-correction`、ほかの行があれば今の 409 `open-order-drafts`（15.8 の0）。口を2つに分けない（同じ受付の同じ下書きを、2つの照会で数え違えないため） | 起動を止める（今のまま） |
| `IEncounterRecordPresence` | Reception | Orders | 「生きている処方」＝確定も破棄もしていない版1の下書きがある、または確定した版があり取消していない処方。破棄だけの処方・取消した処方は数えない（13節の10 をここで閉じる。record-corrections.md 10節の3 の勧めのとおり） | 起動を止める（今のまま） |
| `IEncounterOrderStateSource`（新） | Reception | Orders | 受付の集まりについて `EncounterOrderState(HasLivePrescription, HasCancelledPrescription, HasOpenCorrectionDraft, SlipReissueRequired, SlipSettlementRequired)` を返す（`SlipSettlementRequired` は #541 で足した。始末の記録のない古い紙があるときだけ真）。処方のない受付は結果に含めなくてよい | 起動を止める（印が出ないまま、受付の取消・送信の 409 の理由が分からなくなるため。`IEncounterRecordStateSource` と同じ） |
| `IPatientTimelineSource` | Records | Orders | 要求の `IncludeVoided` が真のときだけ取消した処方を返し、行に `cancellation` を付ける（15.7） | 今のまま |

### 15.5 データモデル

共通の決まりは 5節の冒頭と 5.3 の冒頭（複合の外部キーの列は非NULL）のとおり。既存の表の変更は所有者の移行ファイルで行い、既存の行（架空のデータ）は新しい列の既定値で新しい CHECK を満たす（版の表の行の中身は書き換えない）。

`orders.prescription`（変更）

- `UNIQUE (tenant_id, id, patient_id, author)` を足す（取消・下書き・版の書き手の外部キーの参照先）。

`orders.prescription_draft`（変更）

| 列・制約 | 内容 |
| --- | --- |
| `attempt_number` | `smallint`、非NULL、既定 1、`CHECK (attempt_number >= 1)`、`CHECK (version_number > 1 OR attempt_number = 1)`（版1の下書きはやり直さない。破棄したら新しい処方を作る） |
| 主キー | `(tenant_id, prescription_id, version_number, attempt_number)` に変える |
| `base_version_id`・`base_version_number` | `uuid`・`integer`。`CHECK ((version_number = 1) = (base_version_id IS NULL))`、`CHECK ((base_version_id IS NULL) = (base_version_number IS NULL))`、`CHECK (base_version_number IS NULL OR base_version_number = version_number - 1)`、`FOREIGN KEY (tenant_id, base_version_id, prescription_id, base_version_number) REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number)`（**訂正の下書きは、同じ処方の一つ前の版から作る**） |
| `correction_reason` | `text`。`CHECK (version_number > 1 OR correction_reason IS NULL)`、`CHECK (correction_reason IS NULL OR char_length(correction_reason) <= 500)`。下書きでは空を許す（書きかけ）。空で確定できないのは版の CHECK とアプリ |
| `create_request_id` | `uuid`。`CHECK ((version_number = 1) = (create_request_id IS NULL))`、`UNIQUE (tenant_id, author, create_request_id)`（訂正の下書きの作成の冪等キー。版1は今までどおり `prescription.create_request_id`） |
| 生きている下書きの一意 | `CREATE UNIQUE INDEX … ON orders.prescription_draft (tenant_id, prescription_id) WHERE finalized_version_id IS NULL AND discarded_at IS NULL`（**処方ごとに生きている下書きは1つ**。同時に2つのタブで訂正を始めても2つ目は一意の違反） |
| 1つの版に破棄していない下書きは1つ | `CREATE UNIQUE INDEX … ON orders.prescription_draft (tenant_id, prescription_id, version_number) WHERE discarded_at IS NULL`（確定した下書きと生きている下書きが同じ版の番号に並ばない） |
| 処方への外部キー | `FOREIGN KEY (tenant_id, prescription_id, patient_id, author) REFERENCES orders.prescription (tenant_id, id, patient_id, author)` に置き換える（**下書きの書き手は処方の書き手だけ**。訂正の下書きも同じ。今の版1の下書きは書き手が処方の書き手なので満たす） |
| `finalized_version_id` の外部キー | `FOREIGN KEY (tenant_id, finalized_version_id, prescription_id, version_number) REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number)` に置き換える（確定した下書きとその版の番号がずれない。記録の PR #441 の推奨5 と同じ） |

`orders.prescription_version`（変更）

| 変更 | 内容 |
| --- | --- |
| `supersedes_version_number`（新しい列、`integer`） | `CHECK ((supersedes_version_id IS NULL) = (supersedes_version_number IS NULL))`、`CHECK (supersedes_version_number IS NULL OR supersedes_version_number = version_number - 1)`。前の版の外部キーを `(tenant_id, supersedes_version_id, prescription_id, supersedes_version_number) REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number)` に置き換える（**一つ前の版だけを置き換えられる**） |
| `UNIQUE (tenant_id, id, prescription_id, version_number)` | 上と、下書きの `base_version_id`・`finalized_version_id`、取消の `cancelled_version_id` の外部キーの参照先 |
| 処方への外部キー | `FOREIGN KEY (tenant_id, prescription_id, patient_id, author) REFERENCES orders.prescription (tenant_id, id, patient_id, author)` に置き換える（**版の書き手は処方の書き手だけ**。`CHECK (finalized_by = author)` と合わせて、訂正を確定できるのも書き手だけ） |
| 訂正の理由の CHECK の置き換え | record-corrections.md 5.2 の `ck_record_version_correction_reason` と同じ式（全角の空白を含む空白だけを拒み、上限は除く前の長さで500文字） |

- 版の行の `supersedes_version_id`・`supersedes_version_number`・`correction_reason` は、確定した下書きの `base_version_id`・`base_version_number`・`correction_reason` を写す。

`orders.prescription_cancellation`（新しい。取消。処方ごとに1行、追記だけ。REQ-405 の1）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`prescription_id` | `uuid` | 主キー（処方の取消は一度だけ） |
| `patient_id`・`author` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, prescription_id, patient_id, author) REFERENCES orders.prescription (tenant_id, id, patient_id, author)` |
| `cancelled_version_id`・`cancelled_version_number` | `uuid`・`integer` | 非NULL。`FOREIGN KEY (tenant_id, cancelled_version_id, prescription_id, cancelled_version_number) REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number)`（取消したときの最新の版。医師が見て取消した版） |
| `cause` | `text` | 非NULL、`CHECK (cause IN ('mixup','other'))`（`mixup`＝別の患者・別の受付に確定した。画面の知らせと危険事象の数えに使う。15.3 の4） |
| `reason` | `text` | 非NULL、記録の取消の理由と同じ CHECK（全角の空白を含む空白だけを拒む、500文字以下） |
| `cancelled_by` | `uuid` | 非NULL、`CHECK (cancelled_by = author)`（書き手だけ。15.14 の1） |
| `cancelled_at` | `timestamptz` | 非NULL、既定 `now()` |
| `cancel_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, cancelled_by, cancel_request_id)` |

- 表の性格は「確定版・保存期間あり」。`zero_app` は SELECT・INSERT。医療機関で分ける表（`IsolatedTables`）に足し、行単位のセキュリティ（`tenant_isolation`、FORCE）を置く。性格 `finalized` の表が増えるので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。起動時の確かめ（`DatabaseRoleGuard` の7）の追記だけの表の一覧（Orders の一覧）にも足す。

**今の確定版**（5.3 の `CurrentFinalizedVersions`）：`supersedes_version_id` で指されていない版で、**その処方に `prescription_cancellation` の行がない**もの。今の `PrescriptionStore.CurrentVersionCondition` に `NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.tenant_id = v.tenant_id AND c.prescription_id = v.prescription_id)` を足す。写す元の候補・一覧・時系列・BL-4・`IEncounterPrescriptionFacts` のすべてがこの1つの照会を通る（別に書かない）。

**所有者のトリガー**（DB での最後の守り。record-corrections.md 5.4 と同じ考え）：関数は `orders` スキーマに所有者が置き（`SECURITY INVOKER`）、`zero_app` に EXECUTE を与えない。SQLSTATE は Orders の次の空き（今の使われ方は `ZR001`〜`ZR003`。実装で `ZR004` を使う）。読む前に、6.4 の2と**同じ鍵**の処方ごとの勧告ロックを取る。鍵は、トリガーの中にも今のアプリ（`PrescriptionStore.LockPrescriptionAdvisoryAsync`）と**同じ式** `pg_advisory_xact_lock(hashtextextended('orders.prescription:' || tenant_id || ':' || prescription_id, 0))` を書く。鍵の式を関数にまとめない（関数にするとアプリとトリガーの呼び出しに `zero_app` の EXECUTE が要り、関数の権限の一覧 `DatabasePrivilegeManifest.FunctionExecute` を変える関門の変更になるため。記録の訂正の前例 `RecordCorrections` の移行と同じ判断）。式の食い違いを防ぐため、前置きの文字列（`orders.prescription:`）と種（`0`）は Orders のモジュールの定数に置き、移行の SQL とアプリの両方がその定数から式を組む（記録の `RecordsModule.RecordLockSeed` と同じ形）。トリガーとアプリが同じ値の鍵を取ることを試験で確かめる（15.15）。トリガーの関数は所有者が持ち、`zero_app` に EXECUTE を与えない（トリガーの関数は、発火のときに EXECUTE を確かめられない。記録の訂正のトリガーと同じ）。関数の権限の一覧は変えない。

| 対象 | いつ | ロック | 拒むもの |
| --- | --- | --- | --- |
| `prescription_version` | BEFORE INSERT | その処方 | その処方に取消の行がある（取消の後に訂正が確定しない） |
| `prescription_draft` | BEFORE INSERT | その処方 | その処方に取消の行がある（取消の後に訂正の下書きができない） |
| `prescription_cancellation` | BEFORE INSERT | その処方 | (1) `cancelled_version_number` がその処方の版の番号の最大でない。(2) 確定も破棄もしていない下書きがある（訂正の途中の下書きを残したまま取消さない） |
| `prescription_draft` | BEFORE UPDATE | ― | (1) 同一性の列（`prescription_id`・`version_number`・`attempt_number`・`patient_id`・`author`・`base_version_*`・`create_request_id`）を変える。(2) `finalized_version_id`・`discarded_at`・`discarded_by` の、NULL でない値を変える（一度だけ。13節の12）。(3) 破棄・確定した下書きの中身（`content_id`・`revision`・`correction_reason`）を変える |

- 写す（6.4）は、写す元の処方の勧告ロックの下で「今の確定版か」を確かめる（今のまま）。取消・訂正の確定も同じ鍵を取るので、「選んでから写すまでに取消された」は 409 `copy-source-not-current` になる。写す元の確かめを DB のトリガーにはしない（書き出しの取り込みでは、写した後に訂正された元の版を指す処方が正しく入るため。写した時点では今の確定版だった）。

### 15.6 手順

すべて1つの作業の単位のトランザクション。ロックの順は「処方の受付の行（`LockAsync`）→ 処方の勧告ロック → 自分の行（下書きの `FOR UPDATE`）→ 監査」（6.4 の2 と同じ。visit-flow.md 6.0 の「自分の行」の前に勧告ロックを入れる）。アプリはトリガーに任せず、同じ勧告ロックを先に取って確かめる（409 の理由を正しく返すため）。

#### 15.6.0 照合（すべての操作に共通。共通の【患者の照合】）

- 処方をパスに持つ操作（訂正の作成・保存・確定・取消・破棄）は、本文の `patientId`・`encounterId` を処方の行の患者・受付と照らし、違えば 409 `prescription-context-mismatch`。何も書かない。拒否の記録を残す（6.1 と同じ。取り違えの未遂として 8節の扱い）。
- 訂正の作成と取消は、本文の `baseVersionId`・`versionId`（医師が画面で見ている版）を処方の最新の確定版と照らし、違えば 409 `version-not-latest`（最新の版の ID と番号だけを返す。中身は返さない）。版の ID の外部キー（15.5）が、別の処方・別の患者の版を指す行を拒む（2つ目の守り）。
- 版の一覧（15.7）は、応答の先頭に処方の `patientId`・`encounterId` を置き、画面が開いている患者と照らす（7.3 と同じ）。

#### 15.6.1 訂正の下書きを作る（REQ-405 の1）

`POST /api/prescriptions/{prescriptionId}/corrections`（本文：`requestId`、`patientId`、`encounterId`、`baseVersionId`）

1. 処方を読む（見えなければ 404）。15.6.0 の照合。
2. `LockAsync(処方の受付)`。取消の受付なら 409 `encounter-cancelled`。`examination_finished`・`awaiting_billing` でも作れる（15.3 の3）。
3. 同じ職員の同じ `requestId` の訂正の下書きがあれば：同じ処方・同じ `baseVersionId` なら 200 で同じものを返す。違えば 409 `request-id-reused`。
4. 処方の書き手が今の職員でなければ 403 `not-prescription-author`（拒否の記録。中身を返さない）。
5. 処方の勧告ロックを取る。取消した処方なら 409 `prescription-cancelled`。
6. 最新の下書きを `FOR UPDATE` で読む。確定も破棄もしていない下書きがあれば 409 `open-draft-exists`（その版の番号と書き手だけを返す）。確定した版がなければ 409 `prescription-not-finalized`（版1の下書きは破棄か確定をする）。
7. `baseVersionId` が最新の確定版でなければ 409 `version-not-latest`。
8. 新しい中身を作る：元の版の中身の行を、**6.4 の手順3と同じ関数**で写す（薬・単位・用法が今の版に同じ内容であれば今の版を指し、違えば元の版を指したまま `availability` の印が付き、確定は 6.3 の手順5で止まる）。`dispensing` は元のまま。`complete` は 6.4 の手順4と同じ。
9. 下書きを足す：`version_number = 最新 + 1`、`attempt_number` は同じ版の最後の試み + 1（なければ 1）、`base_version_*`、`correction_reason` は NULL、`author` は今の職員、`revision = 1`、`create_request_id`。
10. 監査 `prescription.correction_started`。受付の状態は変えない。

応答：201 `prescriptionId`、`versionNumber`、`attemptNumber`、`revision`。

#### 15.6.2 訂正の保存と確定

- 保存は今の `PUT /api/prescriptions/{prescriptionId}/draft`（6.7）に `correctionReason` を足す。対象は処方の生きている下書き（部分の一意の索引で1つ）。版1の下書きに `correctionReason` を送れば 400 `correction-reason-not-allowed`。理由も `revision` に含まれる中身になり、医師が見た理由で確定する。破棄・確定した下書きへの保存は今のまま 409。
- 確定は今の `POST /api/prescriptions/{prescriptionId}/finalize`（6.3）をそのまま使い、次を足す：
  - 手順2の後：処方の勧告ロックを取り、取消した処方なら 409 `prescription-cancelled`。
  - 手順4：版2以降で、理由が空・空白だけ（全角の空白を含む。DB の CHECK と同じ除き方）・500文字超なら 400 `correction-reason-required`・`correction-reason-too-long`。
  - 手順5（マスタの今の版）・手順6（補足の量の確認）は訂正でもそのまま当てる（訂正の版も、今のマスタで医師が確かめた中身にする）。
  - 手順8：版の行の `supersedes_*`・`correction_reason` に下書きの値を写す。受付の状態は変えない。
  - 応答に `printedSlipAffected`（15.9。その操作で古くなった紙があるときだけ真。`prescription-slips.md` 4.3、#541）を足す。
- **指す下書き（#1071。HZ-136）**：保存・確定の本文に `versionNumber`・`attemptNumber` を足し、画面が見ている試みを指す。`revision` は下書きごとに1から数え直すので、番号がないと、別のタブで破棄して作り直した下書きに、見ていない保存・確定が届く。合う下書きがなければ 409 `draft-not-found`、指した下書きが確定・破棄済みなら 409 `draft-already-finalized`・`draft-discarded`（どれも何も書かない）。画面は必ず両方を送る。両方とも送らない本文は最新の下書きを指す（#1071 より前の形のまま）。片方だけは 400。
- 訂正の作成を同時に二重に送ったとき（同じ `requestId`）は、一意の索引の違反の後に1回だけやり直し、先に作られた下書きを 200 で返す（#1071。#636 の1）。別の要求なら 409 `open-draft-exists`。
- 同時の訂正：生きている下書きは処方ごとに1つ（15.5 の索引）なので、2つ目のタブ・2人目の作成は 15.6.1 の手順6 で 409、すり抜けても索引の違反（409 `open-draft-exists` に直す）。同じ下書きを2つのタブで確定すると、後の方は `revision` か `draft-already-finalized` で 409。

#### 15.6.3 取消（REQ-405 の1）

`POST /api/prescriptions/{prescriptionId}/cancel`（本文：`requestId`、`patientId`、`encounterId`、`versionId`、`cause`（`mixup`・`other`）、`reason`）

1. 処方を読む（404）。15.6.0 の照合。
2. `LockAsync(処方の受付)`（取消と、受付の取消・記録の確定・会計連携の送信を、同じ行で1件ずつにする）。
3. 取消の行があれば：同じ職員・同じ `requestId` なら 200 で同じ結果。違えば 409 `prescription-already-cancelled`。
4. 書き手でなければ 403 `not-prescription-author`。
4a. 取消の受付なら 409 `encounter-cancelled`（訂正の作成と同じ。取消の受付に確定した処方は普通ないが、止める側に倒す。15.12）。
5. 処方の勧告ロックを取る。確定した版がなければ 409 `prescription-not-finalized`（版1の下書きは破棄する）。確定も破棄もしていない下書き（訂正の途中）があれば 409 `open-draft-exists`（先に破棄する）。
6. `versionId` が最新の確定版でなければ 409 `version-not-latest`。
7. `cause` が値の外なら 400。理由が空・空白だけ・500文字超なら 400 `cancel-reason-required`・`cancel-reason-too-long`。
8. 取消の行を足す。受付の状態は変えない（ADR-0037 の決定3と同じ考え。状態は後ろへ戻らない）。
9. 監査 `prescription.cancelled`。

応答：200 `prescriptionId`、`cancelledAt`、`encounterStatus`、`encounterPrescriptionsAllCancelled`（この受付に生きている処方がなくなったか。画面が「受付の取消を医事職員に頼む」か「正しい患者の処方を出す」かを示すため）、`printedSlipAffected`。

#### 15.6.4 下書きの破棄（変更）

今の `POST /api/prescriptions/{prescriptionId}/discard`（6.6）の本文に `versionNumber`・`attemptNumber`（必須）を足し、最新の下書きではなく本文で指した試みを対象にする（試み1の破棄を送り直しても、別のタブで始めた試み2を破棄しない。record-corrections.md 6.5 と同じ）。既に破棄していれば 200（今のまま）。訂正の下書きを破棄しても、元の確定版は今の確定版のまま。

#### 15.6.5 写す・受付の取消・記録の確定との関係

- 写す（6.4）：取消した処方の版は `CurrentFinalizedVersions` から外れるので、写す元の候補に出ず、写せば 409 `copy-source-not-current`。今の手順のまま。
- 受付の取消：`IEncounterRecordPresence` の Orders の実装が取消した処方を数えなくなる（15.4）。記録をすべて取消し、処方をすべて取消した `examination_finished` の受付は、取り消せる（record-corrections.md 3.1 の A）。`awaiting_billing` は billing-link-m3.md 12.6 の口（中途データが残れば `MedicalDataLive`。削除は 15.8）。
- 記録の確定：版1の下書きだけが止める（15.4）。会計連携の中途データの送信は、訂正の下書きでも止まる（15.8 の0）。

### 15.7 API

権限：書く操作は `order.confirm`、読む操作は `order.confirm.view`（今の行のまま。医師だけ）。患者の情報を返す読みは `IPatientAccessAudit.OpenAsync` を呼ぶ。本文の知らない項目は 400。書き込みの応答・409 は処方の中身を返さない。

| API | 本文 | 応答 |
| --- | --- | --- |
| `POST /api/prescriptions/{prescriptionId}/corrections`（新） | `requestId`、`patientId`、`encounterId`、`baseVersionId` | 201：`prescriptionId`、`versionNumber`、`attemptNumber`、`revision`。15.6.1 |
| `PUT /api/prescriptions/{prescriptionId}/draft`（変更） | 今の本文に `correctionReason`（版2以降だけ）と、`versionNumber`・`attemptNumber`（#1071。15.6.2） | 今のまま。15.6.2 |
| `POST /api/prescriptions/{prescriptionId}/finalize`（変更） | 今の本文に `versionNumber`・`attemptNumber`（#1071。15.6.2） | 今の応答に `printedSlipAffected` |
| `POST /api/prescriptions/{prescriptionId}/cancel`（新） | `requestId`、`patientId`、`encounterId`、`versionId`、`cause`、`reason` | 200。15.6.3 |
| `POST /api/prescriptions/{prescriptionId}/discard`（変更） | 今の本文に `versionNumber`・`attemptNumber` | 今のまま。15.6.4 |
| `GET /api/prescriptions/open-corrections`（新） | ― | 今の職員が書き手の、確定も破棄もしていない訂正の下書き（版2以降）の一覧。受付・日をまたいで返す。件ごとに `prescriptionId`、`patientId`、患者の表示名（受付一覧と同じ項目。Patients の公開の口で読む）、`encounterId`、受付の診療日、`versionNumber`、`attemptNumber`、作った時刻。処方の中身は返さない。置き去りの訂正の下書きを書き手に見せ、確定か破棄で閉じてもらうため（15.3 の3、15.13）。受付一覧と同じく一覧の読みとして扱い、患者ごとの `OpenAsync` は呼ばない（中身を開くのは受付の処方の一覧で、そこで呼ぶ）。件ごとに `birthDate`・`age`・`hasSameKana`（同じ読みの患者あり）も返す（`prescriptions-ui.md` 14.15 の1。#1071 で足した。識別情報を読めないときは `null` のままで、「印なし」とは言わない）。`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい口」の表に載る（#836。一覧の単位の記録は積まない理由もそこ）。どの画面に出すかは画面の節 |
| `GET /api/prescriptions/{prescriptionId}/versions`（新） | ― | 先頭に `prescriptionId`・`patientId`・`encounterId`。`versions`：版ごとに `versionId`、`versionNumber`、`finalizedAt`、`finalizedBy`（`staffId`・`displayName`）、`correctionReason`、`dispensing`、`lines`（7.3 の確定した版の行と同じ形）、`acknowledgedNoteLines`。`cancellation`：`cancelledVersionNumber`、`cancelledAt`、`cancelledBy`、`cause`、`reason`（なければ `null`）。古い版を開く（REQ-405 の1「古い版は残る」）。`OpenAsync` に渡す「今日の受付があるか」は、#1364 の実装から、この処方の受付の日でなく**患者**で決める（`IPatientVisitInfo.HasVisitTodayAsync`。前の受診の処方の古い版を、今日の診察画面から開くため。`record-history.md` 7.6） |

受付の処方の一覧（7.3。変更）：

- `finalized` の各件に `correctionInProgress`（この処方に訂正の下書きがあるか。書き手と版の番号だけ）を足す。`finalized` は今の確定版だけ（取消を含まない）。
- 配列 `cancelled` を足す：この受付の取消した処方ごとに `prescriptionId`、`lastVersionNumber`、`cancellation`（`cancelledAt`・`cancelledBy`・`cause`・`reason`）、`lines`（取消した版の行）。画面は既定で行を畳み、見出しに取消と理由を出す（取消した別の患者の処方を、この患者の処方として読ませない。記録の HZ-121 の形。見せ方は ux-designer）。
- 応答の先頭に `viewerStaffId`（読んでいる職員。画面が書き手かどうかを氏名でなく ID で決めるため。許可はサーバーが決める。#1071）を足す。
- `finalized` は、処方を最初に確定した順（版1の `finalizedAt`）に並べる。訂正で並びと番号が替わると、別の処方を取消す取り違えになる（#1071。HZ-136）。
- `myDrafts[].copiedFrom` に `correctionInProgress`（写した元の処方に訂正の下書きがあるか。`finalized` の各件と同じ形）を足す（#1071。HZ-140・141）。
- `myDrafts` の訂正の下書きに `base`（`versionId`・`versionNumber`・`finalizedAt`・`finalizedBy`・`dispensing`・`lines`）と `correctionReason` を足す（元の版と見比べる。`copiedFrom` と同じ考え）。`otherDrafts` は訂正の下書きも書き手だけを返す（今のまま）。

写す元の候補（7.4）：候補は今のまま（今の確定版だけ。取消・訂正済みは出さない）。各件に `correctionInProgress`（受付の処方の一覧と同じ形）を足す。訂正中の版を写すことは止めない（訂正を破棄することもあり、写すかどうかは医師が決める）が、画面は訂正中であることを示す（置き去りの訂正の下書きのまま、誤りと分かった元の版を次の受診で黙って写さないため。15.13）。

時系列（7.4 の後半、`IPatientTimelineSource`）：Records の `PatientTimelineQuery` に `IncludeVoided`（既定 `false`。記録の `includeVoided` と同じ値を渡す）を足す。`false` では取消した処方を返さない。`true` では、取消した処方を、取消した版で返し、行に `cancellation`（`cancelledAt`・`cause`・`reason`）を付ける。訂正済みは今のまま「今の確定版（`versionNumber ≥ 2`）」で出す（#448 の決め方のまま）。前回の処方として出す今の確定版にも `correctionInProgress` を付ける（写す元の候補と同じ理由）。

受付一覧（Reception。変更）：行に `prescriptionsAllCancelled`（`HasCancelledPrescription && !HasLivePrescription`、状態が `examination_finished`・`awaiting_billing`）、`prescriptionCorrectionInProgress`（`HasOpenCorrectionDraft`）、`prescriptionSlipReissueRequired`（`SlipReissueRequired`）、`prescriptionSlipSettlementRequired`（`SlipSettlementRequired`。#541）を足す。`IEncounterOrderStateSource` は受付の集まりをまとめて読む（受付ごとに呼ばない）。文言・見た目は画面の節。

### 15.8 会計連携（BillingLink の変更。REQ-405 の3、REQ-505、#488）

> #470 で変更：この節の3・4・7 の「送り直すものなし」の条件（送った病名の明細が0件）は、`diseases.md` 15.7 の3 に置き換えた（送った病名の明細の版がすべて取消した病名の版なら、病名を送った世代も当たる）。そちらを正とする。

0. **中途データの送信は、訂正の下書きで止まる**（billing-medical-data.md の手順4の変更。15.3 の3）：手順4は今までどおり `IEncounterOpenOrderDrafts` の全件を数える。`IsCorrection = true` の行が1件でもあれば 409 `open-prescription-correction`（「処方の訂正が確定していません。医師に訂正の確定か破棄を頼んでください」。書き手の職員の ID だけを返し、中身は返さない）、版1の下書きなら今の 409 `open-order-drafts`。新しい世代の送り直し（削除の後）も同じ手順4を通るので同じく止まる。背景の処理による送信（ADR-0038。確定と同時の送信）も同じ手順を通り、billing-automation.md 8.4 の「ほかの 409」として `blocked`（符号 `open-prescription-correction`）になる。医事職員は、医師が訂正を確定か破棄した後に手で送る。訂正の前の量がレセコンに届き、その後の確定まで食い違いが残る道を作らない（「送った後に変わった印」は訂正を確定したときにしか出ないため）。送った後に訂正の下書きを作った場合は、今まで送った中途データはそのまま残り、訂正の確定で 1 の印が出る（作っただけでは印は出ない。受付一覧の「処方の訂正中」で見える）。
1. **送った後に変わった印**：billing-link-m3.md 12.3 の処方の部分は「`IEncounterPrescriptionFacts.CurrentVersions` と送った明細の版の集まりの違い」で決まる。訂正（版が置き換わる）も取消（版が集まりから消える）も集まりを変えるので、BillingLink の判定は変えずに印が出る。`lastChangedAt` は `LastFinalizedAt`・`LastCancelledAt` と記録の時刻の大きい方（示すためだけ）。
2. **同じ世代の送り直し**（12.4 の最後の点）：訂正・取消の後は 409 `source-changed-since-submission` になり、新しい世代の送り直しへ進む（今のまま）。新しい世代は今の確定版を読み直すので、取消した処方は送らない。
3. **中途データの削除の確かめ**（12.4 の `no-prescriptions-to-resend` を置き換える。15.3 の5）：受付のロックの後、次の順で決める。
   - ZERO に今の処方（`CurrentVersions`）か病名があれば、今のまま削除を受ける（削除の後に新しい世代で送り直す）。
   - どちらもなく、削除する世代の送った病名の明細（`submission_disease_item`。件数は `disease_item_count`）が0件で、送った処方の明細の版（`submission_drug_item.prescription_version_id`）が1つ以上あり、そのすべてが `IEncounterPrescriptionFacts.CancelledVersions` に入っていれば、削除を受ける（「送り直すものなし」の削除）。病名の明細を見るのは、書き出しが病名を範囲に入れていない（tenant-export.md 15節。M3-24 で足す）ため、取消を含む版の書き出しの取り込み先は「処方と取消は見えるが病名は見えない」環境になり、「ZERO に病名がない」が「病名を送っていない」を意味しないから。病名を送った世代を「送り直すものなし」で消すと、レセコンから病名も消え、ZERO から送り直せない（#433 の守りが病名の側で崩れる）。
   - それ以外（明細の版が Orders に見えない＝処方の見えない取り込み先、病名の明細がある世代で ZERO に病名がない＝病名の見えない取り込み先・病名だけを送った世代、など）は、今のまま 409 `no-prescriptions-to-resend`（符号・文言は今のまま。#433 の守り）。
   - 受付のロックの下で読むので、読んだ後に処方が増えることはない（`examination_finished` 以降は版1を作れず、取消した処方は訂正できない）。
4. **削除の後の状態**：中途データの状態（12.4 の「状態」）に `resendRequired`（真偽）を足す。`false`（「削除済み・送り直すものはありません」）は、3 の2つ目と**同じ条件**のときだけ：削除が `deleted` で、ZERO に今の処方・病名がなく、削除した世代の送った病名の明細が0件で、送った処方の明細の版が1つ以上あり、そのすべてが `IEncounterPrescriptionFacts.CancelledVersions` に入っている。それ以外はすべて今のまま `true`（「削除済み・送り直しが要る」）。とくに、元の環境で削除まで終えた受付を処方の見えない取り込み先（版6以前の書き出し）に取り込んだ場合は、明細の版が Orders に見えないので `true` のまま（「今の処方がない」だけで `false` にしない。#433 の守り）。病名を一緒に送った世代を、病名の見えない取り込み先（取消を含む版の書き出し。病名は範囲の外）に取り込んだ場合も、病名の明細があるので `true` のまま。値は読むときに決め、台帳に持たない（ADR-0023 の決定3）。`false` のとき、送り直し（`replacesSubmissionId`）は今のまま 409 `medical-data-empty`。受付の取消の口（12.6）は、削除が `deleted` なので `MedicalDataLive` に当たらず、来院の取消（`ZeroOwnedLive` など）へ進める。
5. **「レセコンで直した」**（12.5 の `fixed_at_receipt`）：R の削除が `deleted` のときの 409 `resend-required` は、`resendRequired = false`（4 の条件。処方をすべて取消したと Orders が答えられる場合だけ）のときは返さず、記録を受ける（送り直す道がないので、記録の部分の印を消す道を残す）。処方の見えない取り込み先では `true` のままなので、今のまま 409 `resend-required`。
6. 処方の一部だけを取消した受付は、今のまま「削除 → 新しい世代」で、残る処方だけを送り直す。
7. tenant-export.md 14.2 の (b) は、3 の3つ目の場合（処方の見えない取り込み先）に絞られ、そこでは 3（削除の 409）・4（`resendRequired = true`）・5（`fixed_at_receipt` の 409）のどれも今のまま働く。書き出しの版が取消を含む版（15.10）からの取り込み先では、取消も元と同じに入るので、処方の側の判定は元と同じ結果になる。病名の側は、M3-24 までは書き出しの範囲の外なので、元の環境と取り込み先で結果が違いうる（元の環境では今の病名があり通常の削除の道、取り込み先では病名が見えない）。このため 3 の2つ目は削除する世代の病名の明細が0件のときに限り、病名の明細がある世代は取り込み先では 3（409 `no-prescriptions-to-resend`）・4（`true`）・5（409 `resend-required`）のどれも今のまま働く（送り直せない削除をさせない側に倒す）。M3-24 で病名が範囲に入った後も、この条件は外さない（病名の取消の扱いは 15.14 の3 で #470 が決める）。

### 15.9 処方箋の印刷の後の知らせ（REQ-405 の2・4。M3-12 で使う口）

1. このチケットで置くもの：`IEncounterOrderStateSource` の `SlipReissueRequired`、受付一覧の `prescriptionSlipReissueRequired`、訂正の確定・取消の応答の `printedSlipAffected`。印刷の表がまだないので、値は常に偽。口がつながっていること（受付一覧まで値が届くこと）を、Orders の中の判定を試験用に真にして確かめる（M3-12 が判定の中身だけを足せばよい形にする）。
2. M3-12 が決めること：印刷の記録（印刷した版・日時・職員）を Orders に持ち、`SlipReissueRequired` を「印刷した版が今の確定版でなくなった（訂正・取消）処方があり、再発行か回収の記録がない」で決める。院外処方で交付の記録がある（患者が持ち帰った）ときは、同じ知らせに「薬局への連絡が要る」を含める（REQ-405 の4。連絡はソフトの外）。古い版を印刷できないこと（M3-12 の受入条件）は、印刷の対象を `CurrentFinalizedVersions` に限ることで守る。訂正の下書きがある処方を刷るときは、受付の処方の一覧と同じ `correctionInProgress` で訂正中であることを示す（置き去りの訂正の下書きのまま、誤りと分かった元の版の処方箋を黙って渡さないため。15.13）。示すだけにするか刷るのを止めるかは M3-12 で決め、M3-12 の受入条件に入れる。
   - → #541 で決めた（`prescription-slips.md` 3.6・3.8・4.3・8.3、ADR-0056 の決定2）：訂正中の処方は刷るのを（発行の送り直しを含めて）止め、刷っておいた紙の交付の記録も止める（409 `correction-in-progress`）。始末の知らせ（`SlipSettlementRequired`）は「印刷した版が今の確定版でなくなった発行に**始末の記録（回収・薬局に連絡）**がない」で決め、交付の記録の有無によらない（再発行を刷っただけでは消えない。上の「再発行か回収の記録」を置き換える）。`SlipReissueRequired` は、始末の知らせか「訂正の後の版をまだ刷っていない」のどちらかで立つ。前の日の受付の処方の訂正・取消でも見えるよう、受付の日をまたぐ一覧を置く。#541 で実装した：Orders の中の口は `IPrescriptionSlipState`（処方ごとの2つの真偽と、操作で古くなった紙があるか）で、1 の試験用の判定もこの口を差し替える。

### 15.10 書き出し・取り込み（#447 の範囲。tenant-export.md 15節に足す）

取消の行を書き出さないと、取り込み先で取消した処方が今の確定版として戻る（取り違えた患者の処方が写す元の候補と会計連携に戻る）ので、このチケットの中で足す。

- 項目の種類 `orders.prescription_cancellation` を足す。`orders.prescription_draft` に `attemptNumber`・`baseVersionId`・`baseVersionNumber`・`correctionReason`・`createRequestId`、`orders.prescription_version` に `supersedesVersionNumber` を足す。形の版を1つ上げる（実装の時点の最新の版 + 1。同じ時期に M3-24（病名を範囲に入れる）が版を上げるなら、先に取り込まれた方の次にする）。古い版の書き出しは、新しい列を既定値（試み1、ほかは NULL）、取消なしとして取り込む（取消のなかった時代の書き出しなので、それが正しい）。
- 入れる順（15.2 の「処方 → 中身 → 行 → 時点ごとの量 → 確定した版 → 下書き」）の後に取消を入れる。同じ処方の版は番号の順、下書きは（版の番号, 試み）の順。下書きの UPDATE は使わない（最後の状態の行をそのまま INSERT する。今のまま）。15.5 のトリガーは取り込みでも働く（取消の後に版・下書きが入る書き出しは拒まれる）。
- 取り込みで確かめること（15.5 の外部キー・索引と二重。規則の符号で、どのファイルの何行目かを出して拒む）：取消の患者・書き手が処方の患者・書き手と同じ（`orders.cancellation_mismatch`）、取消した版がその処方の最後の版（`orders.cancellation_not_latest`）、訂正の下書きの元の版が一つ前の版（`orders.correction_base_mismatch`）、生きている下書きが処方ごとに1つ。時点の職種（取消した職員が取消の時点で医師）を、確定と同じく `IPortableStaffCheck` で確かめる。
- BillingLink の取り込みの確かめ（tenant-export.md 15.5 の (C)）は、送った明細の版が Orders にあることを確かめるだけで、取消は見ない（今のまま）。

### 15.11 監査

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `prescription.correction_started` | 必須 | `prescription` | 15.6.1（元の版の ID を対象の補足に） |
| `prescription.finalized` | 必須 | `prescription_version` | 6.3（訂正の確定も同じ符号。版の番号は版の行から辿れる） |
| `prescription.cancelled` | 必須 | `prescription` | 15.6.3（取消した版の ID を補足に。理由と区分の文は監査に入れない。行から辿れる） |
| `prescription.draft_discarded` | 必須 | `prescription` | 6.6（版の番号・試みを補足に） |
| `patient.viewed` など | 必須 | `patient` | 版の一覧（`OpenAsync`） |

- 薬の名前・量・補足・訂正と取消の理由は、監査ログとアプリのログに出さない（理由は自由記述で患者の情報を含みうる）。
- 409 `prescription-context-mismatch` は取り違えの未遂として拒否の記録に残す（今のまま）。`version-not-latest` は通常の競合として拒否の記録に残す。

### 15.12 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別のタブ・別の患者の画面から訂正・取消 | 409 `prescription-context-mismatch`、何も書かない |
| 別のタブで既に訂正された処方を、古い版を見たまま訂正・取消 | 409 `version-not-latest`（最新の版の番号を返す。画面は読み直す） |
| 同じ処方を2つのタブで同時に訂正し始める | 2つ目は 409 `open-draft-exists`（DB の部分の一意の索引が最後の守り） |
| 訂正の途中で取消 | 409 `open-draft-exists`（先に破棄）。DB のトリガーも拒む |
| 取消した処方を訂正・写す | 409 `prescription-cancelled`・`copy-source-not-current`。DB のトリガーも訂正を拒む |
| 書き手以外の医師の訂正・取消 | 403 `not-prescription-author`。DB の `CHECK (finalized_by = author)`・`CHECK (cancelled_by = author)` と書き手の外部キー。書き手が不在のときに困ることは 15.14 の1 |
| 医師以外の訂正・取消 | 403（`order.confirm`） |
| 理由が空・空白だけ・長すぎる | 400。DB の CHECK も拒む |
| 訂正で、写した行のマスタが今の版にない・使えない | 行に `availability` の印、確定は 409 `master-entry-unavailable`（医師が選び直す） |
| 二度押し・送り直し | `requestId` で同じ結果 |
| 訂正の下書きがある受付で中途データを送る（職員・背景の処理） | 409 `open-prescription-correction`。背景の処理は `blocked`（15.8 の0） |
| 送った後の訂正・取消 | 受付一覧の「送った後に変わった」の印（15.8 の1）。同じ世代の送り直しは 409 `source-changed-since-submission` |
| 処方をすべて取消した受付で中途データの削除 | 受ける（15.8 の3）。削除の後は「送り直すものなし」 |
| 処方の見えない取り込み先で中途データの削除 | 今のまま 409 `no-prescriptions-to-resend`。元の環境で削除まで終えた受付も、`resendRequired = true` のままで、「レセコンで直した」は 409 `resend-required`（15.8 の4・5） |
| 誤って取消した（取消す処方・患者を取り違えた） | 戻す操作はない（取消は追記だけで戻らない）。受付が `in_examination` なら版1の新しい処方を作り直す。`examination_finished`・`awaiting_billing` では作れない（3.3）ので、M3-16 までは ZERO の外での対応になる（15.13・15.14 の2） |
| 取消の受付への訂正の作成・確定・取消 | 409 `encounter-cancelled`（取消の受付に確定した処方は普通ないが、止める側に倒す） |

### 15.13 危険事象（`hazards.md` への書き入れ。実装の PR で analyst か実装者が書く）

番号は m3-m5-remaining-scope.md 3節の決まりに従う（処方の訂正・取消・会計連携は HZ-101〜199 の空き、処方箋に関わるものは M3-12 で HZ-501〜 に入れる）。既存の行の「対策」「確かめている試験」にも書き入れる：HZ-111（訂正・取消の後の変わった印）、HZ-113（取消した処方を写す元から外す。13節の9 を閉じる）、HZ-108・HZ-123（取り違えた受付の取消まで閉じる道）、HZ-306（取り込み先の削除の守りは、見えない処方の明細を含む世代と、病名の明細を含む世代の両方に残る。許すのは、送った明細が処方だけで、その版がすべて取消した処方の版と分かる世代に限る）。

| 案 | 起こりうること | 対策（この設計） |
| --- | --- | --- |
| 訂正の下書きを別の患者の画面で書く・医師の見ていない版から訂正を始める | P1 と P1' を2つのタブで開き、P1' の処方の訂正に P1 の量を入れて確定する。別のタブで訂正された後の古い画面から、もう一度訂正する | 15.6.0 の照合（409）、`version-not-latest`、訂正の下書きの元の版・書き手の複合の外部キー（15.5） |
| 取消を、正しい患者への処方と思い込む | P1' の処方を取消しただけで、P1 に処方を出したと思い込む。P1 の処方が欠ける | 書き直しの写しを作らない（15.3 の4）。区分 `mixup` の取消の応答・画面で「正しい患者の処方はまだ出ていません」を示す。残り：P1 の受付が当日に `examination_finished` なら新しい処方を作れない（3.3。15.14 の2） |
| 処方をすべて取消した受付で、レセコンにやめた薬が残る・受付を取り消せない（#488） | 削除が 409 で止まり、受付の取消が `MedicalDataLive` で止まる | 15.8 の3〜5 |
| 取消した・訂正済みの処方を、今の処方として読む | 受付の処方の一覧・時系列・版の一覧で、取消した P1' の処方や古い版を、今の処方として読み、次の受診で同じ薬を出す | `CurrentFinalizedVersions` から外す（写す元・前回の処方に出ない）。時系列は既定で取消を出さない。一覧では取消を畳み、版には版の番号と状態の帯を出す（画面の節） |
| 処方箋を印刷した後の訂正・取消が、処方箋と薬局に届かない | 古い処方箋が渡る | 15.9（このチケットは口まで。閉じるのは M3-12） |
| 訂正の下書きのまま、医事職員が送る・処方箋を印刷する | 誤りと分かった訂正の前の版が送られ・印刷される | 送信は 409 `open-prescription-correction` で止まる（背景の処理も `blocked`。15.8 の0）。印刷は訂正中の印を示す（15.9 の2。止めるかは M3-12）。訂正の下書きを作る前に送った分は、訂正の確定で変わった印（15.8 の1）が出る |
| 訂正の下書きを確定も破棄もしないまま置き去りにし、誤った元の版が送信・処方箋・次回の写しに使われる | 医師が量の誤りに気づいて訂正の下書きを作り、次の患者に呼ばれて離れる。元の版は今の確定版のままで、確定していないので変わった印も再発行の知らせも出ない。次の受診で、誤った元の版が写す元の候補に出て写される | 送信は止まる（15.8 の0。医事職員が気づいて医師に頼む）。書き手に受付・日をまたいで閉じていない訂正の下書きの一覧を見せる（15.7 の `open-corrections`）。写す元の候補・前回の処方・処方箋の印刷に `correctionInProgress` の印を出す（15.7・15.9）。残り：写すことと印刷は止めないので、印の見落としで写される・刷られることはありうる（写した後は医師が確定の前に中身を見る） |
| 誤って取消した処方を戻せず、「診察終了」の受付では出し直せない | タブの誤りや取り違えの後始末で、正しい患者 P1 の処方・要る処方を取消す。取消は戻らず（15.5 のトリガー）、受付が `examination_finished`・`awaiting_billing` なら版1の新しい処方も作れない（3.3）。要る薬が会計から消え、M3-12 の後は処方箋も刷れない | 取消の確認の画面に、患者の識別情報・処方の中身・戻せないことを出す（画面の節への申し送り。15.16）。本文の患者・受付・版の照合（15.6.0）で、別のタブの処方を取消さない。残り：取消の後の出し直しは、受付の状態の手での戻し（M3-16）までは ZERO の外での対応（レセコンでの入力・手書きの処方箋など）になる（15.14 の2） |

### 15.14 未決事項

1. 書き手の医師が不在のときの訂正・取消（記録の 15節の3、HZ-124 と同じ）。まず書き手だけで作り、記録と一緒に見直す（代行入力 REQ-307 のチケットか、作成者以外に許す設定を足すとき）。
2. 正しい患者の受付が `examination_finished`・`awaiting_billing` のときに新しい処方を作れない（3.3、13節の7）。当たる場面は、(a) 取り違えに別の日に気づいた・正しい患者の当日の受付が既に診察終了、(b) 誤って取消した（取消す処方・患者を取り違えた、要る処方を取消した）処方を、診察終了の受付で出し直す（取消は戻らない。15.13）。受付の状態の手での戻し（M3-16）で足す流れを、そのチケットで (a)(b) の両方について決める。それまでは ZERO の外での対応になる。
   - **#545（M3-16）で決めた**（`reception-list-remaining.md` 15.3、ADR-0055）：(a)(b) とも、正しい患者の**今日の**受付が「診察終了」で、会計連携の側に何も始まっていない（送信・照会・確定と、終わりのない確定と同時の送信の仕事がない）ときだけ、医師が「診察中」に戻して版1の処方を作り、記録を確定し直せる。確定と同時の送信を使う医療機関では、確定から一回り（既定30秒）のうちに戻せなくなる。「会計待ち」・「会計済み」・会計連携の行のある受付・過去の日の受付（(a) の別の日）は戻さないので、ZERO の外での対応が続き、流れは別のチケットで決める（同 16節の6）。13節の7・15.13 の表の「M3-16 まで」も、この範囲に読み替える。
3. 病名の取消（#470）を足したとき：15.8 の3 の2つ目の判定に、病名の側の「取消した版」を足すかを #470 で決める。→ **#470 で決めた：足す**（`diseases.md` 15.7 の3、ADR-0048 の決定3。送った病名の明細の版がすべて取消した病名の版なら、病名を送った世代も「送り直すものなし」で閉じられる。病名の見えない取り込み先は今のまま偽）。15.8 の3・4・7 の病名の条件は、実装の PR で `diseases.md` 15.7 に合わせて直す。
4. 取消の区分（`cause`）の値を増やすか（重複して確定した、など）。架空の流れで `other` の理由に同じ言い方が繰り返し出たら足す。
5. 版の一覧・取消した処方を、看護師・医事職員に見せるか（13節の15）。M3-12（処方箋）と一緒に決める。

### 15.15 どう確かめるか

**DB（実 DB、`tests/Zero.Api.Tests/Orders/`）**

- 取消の表：理由が空・全角の空白だけ・501文字、区分が値の外、`cancelled_by ≠ author`、別の患者・別の書き手の取消、最新でない版の取消、生きている下書きのある処方の取消、2回目の取消が、実行用の接続の直接の INSERT で拒まれる。UPDATE・DELETE が拒まれる（権限の一覧の試験と `DatabaseRoleGuard` の7）。
- 取消の後の版・下書きの INSERT がトリガーで拒まれる。トリガーとアプリの勧告ロックの鍵が同じ値になる（Orders の定数から組んだ式を、移行の SQL とアプリの両方で同じ処方に当てて比べる。15.5）。関数の権限の一覧（`FunctionExecute`）に Orders の関数が増えていない（今の監査の試験が通り続ける）。
- 下書き：生きている下書きの2つ目、破棄していない同じ版の下書きの2つ目が索引で拒まれる。元の版が一つ前でない・別の処方の版の訂正の下書きが外部キーで拒まれる。破棄・確定の列の書き換え（値から NULL・別の値）、同一性の列の書き換え、破棄した下書きの中身の書き換えがトリガーで拒まれる。破棄の後の試み2は作れる。
- 版：前の版が一つ前でない版、全角の空白だけの理由の版、書き手でない版が拒まれる。
- 複合の外部キーの新しい列の非NULL（5.3 の冒頭と同じ形で1列1本）。
- 医療機関の分離（新しい表を共通の形に足す）。

**API（受入条件ごと）**

- 訂正：確定した処方を理由つきで訂正し、版2が今の確定版になり、版1が版の一覧に残る。理由がないと 400。書き手以外の医師・看護師・医事職員で 403 と何も書かれない。二度送って版が1つ。古い版を見たままの訂正・取消が 409 `version-not-latest`。`examination_finished`・`awaiting_billing` の受付でも訂正できる。訂正の下書きがあっても記録の確定が通る（版1の下書きは今のまま止める）。書き手の `open-corrections` に、別の日・別の受付の閉じていない訂正の下書きが出て、確定・破棄の後は出ない。別の医師の一覧には出ない。写す元の候補と時系列の前回の処方で、訂正の下書きがある版に `correctionInProgress` が付き、写すことはできる。
- 取消：取消した処方が、受付の一覧の `finalized`・写す元の候補・時系列（既定）・BL-4 の中身・`IEncounterPrescriptionFacts.CurrentVersions` から消え、`cancelled`・時系列（`includeVoided`）・版の一覧に出る。取消した処方を写すと 409。訂正の途中の取消が 409。
- 【患者の照合】：本文の患者・受付が違う訂正の作成・保存・確定・取消・破棄が 409 で何も書かれず、拒否の記録が残る（別の患者を指定して拒まれる受入テスト）。
- 受付の取消：記録をすべて取消し処方をすべて取消した `examination_finished` の受付を取り消せる。処方が1つでも生きていれば 409 `encounter-has-records`。破棄だけの処方は数えない。
- 会計連携の送信（15.8 の0）：訂正の下書きがある受付の中途データの送信が 409 `open-prescription-correction` で何も書かれず、版1の下書きでは今のまま 409 `open-order-drafts`。確定と同時の送信（背景の処理）が `blocked`（符号 `open-prescription-correction`）になる。訂正を確定か破棄した後は送れ、確定した後なら版2が送られる。
- 会計連携（#431 の形）：送った後に処方を訂正すると印 `prescriptions` が出て、同じ世代の送り直しが 409、削除 → 新しい世代で版2が送られ印が消える。取消でも同じ。処方をすべて取消した（病名なし）受付で削除が受けられ、`resendRequired = false`、送り直しが 409 `medical-data-empty`、受付の取消の口が `MedicalDataLive` を返さない。版6の書き出しの取り込み先では今のまま 409 `no-prescriptions-to-resend`（`BillingLink_Import_OldFormatWithoutPrescriptionsCannotDeleteAcceptedMedicalData` が通り続ける）。`resendRequired = false` のときの「レセコンで直した」が受けられる。処方と病名を両方送った世代で処方をすべて取消し、病名の見えない状態（取消を含む新しい版の書き出しを取り込んだ先。病名は範囲の外）にすると、削除が 409 `no-prescriptions-to-resend`、（元の環境で削除まで終えたものを取り込んだ場合）`resendRequired = true`、`fixed_at_receipt` が 409 `resend-required` になる（15.8 の3・4・7）。元の環境で処方を送り削除まで終えた（`deleted`）受付を版6の書き出しで取り込むと、取り込み先では `resendRequired = true` のままで、`fixed_at_receipt` が今のまま 409 `resend-required` になる（15.8 の4・5）。
- 処方箋の知らせの口：判定を試験用に真にすると、受付一覧の行と訂正・取消の応答に値が届く（15.9 の1）。
- 書き出し：訂正・取消・破棄した訂正の下書きを含む医療機関を書き出して取り込み、受付の処方の一覧・版の一覧・写す元の候補・時系列・会計連携の状態の本文が元と同じ。取消の患者・書き手を細工した書き出し、取消の後に版がある書き出しが、規則の符号で拒まれ何も入らない。古い版の書き出しが取消なしとして入る。
- 順番を変えても成り立つか（`design-and-verification.md` 3.5）：11.1 の順番を変える試験の操作の列に、訂正の作成・保存・確定・破棄・取消・写す（訂正・取消した元から）を足し、毎回「今の確定版は処方ごとに高々1つ」「取消した処方に版・下書きが増えない」「写した処方の元は、写した時点で今の確定版だった」「P1' の操作で P1 の行が増えない」を確かめる。
- わざと壊す確かめ：`CurrentFinalizedVersions` の取消の条件を外す、取消のトリガーの最新の版の確かめを外す、15.6.0 の照合を外す、15.8 の3 の `CancelledVersions` の判定を「処方が0なら許す」に変える（版6の取り込みの試験が落ちる）、15.8 の4 の `resendRequired` を「今の処方・病名が0なら `false`」に変える（上の取り込み先の試験が落ちる）、15.8 の3・4 の病名の明細が0件の条件を外す（処方と病名を両方送った世代の取り込み先の試験が落ちる）、BillingLink の手順4で `IsCorrection` の行を数えないようにする（送信の試験が落ちる）、の7つで試験が落ちることを実装の PR に書く。

**画面（ブラウザの通し試験）**：2つのタブで P1・P1' を開き、P1' のタブで P1' の処方を訂正・取消しても P1 の処方が変わらない（逆も）。画面の側の試験は ux-designer の節に並べる。

**実装の後に動かして確かめること（PR の「確かめたこと」）**

- 架空のデータで、P1' に取り違えて確定した処方の流れ（P1' の受付で記録と処方を確定 → 来院を送り中途データを送る → 医師が記録を取消し処方を区分 `mixup` で取消 → 医事職員が中途データを削除（送り直すものなし）→ レセコンの受付を取り消し ZERO の受付も取消）を、API と画面で模擬の相手に対して通し、各段の 409・印・状態を見る。
- 送った後に量を訂正し、削除と新しい世代の送り直しで、模擬の相手に版2の明細が届くことを見る。
- curl で、別の患者の処方の ID で取消・訂正を送る、古い版の ID で取消を送る、理由が全角の空白だけの取消を送り、応答と DB の行を見る。ログに薬の名前・量・理由が出ていないことを見る。
- 空の DB と、架空のデータの入った DB の両方に移行を当てる（既存の下書き・版の行が新しい CHECK・外部キーを満たす）。

### 15.16 他の文書の変える箇所（実装の PR で直す。この PR では食い違いを残さないため下の印だけ足す）

- この設計メモの 3.3・6.2 の手順3・6.5：不変条件の対象を「版1の下書き」と読む（ADR-0041）。13節の9・10・12 はこの節で閉じた。
- `billing-link-m3.md` 12.4 の `no-prescriptions-to-resend`・12.5 の `resend-required`：15.8 を正とする（印を足した）。
- `billing-medical-data.md` の中途データの送信の手順4と、失敗の表の `open-order-drafts` の行：訂正の下書きでは 409 `open-prescription-correction` で止める（15.8 の0。印を足した）。`billing-automation.md` 8.4 の「ほかの 409」の例にも足す。
- `tenant-export.md` 14.2 の (b)：15.8 の7（印を足した）。
- `record-corrections.md` 10節の4・6、15節の1・4：この節で決めた。
- `record-history.md` 3節の処方の取消の印：15.7 の時系列。
- `prescriptions-ui.md`：ux-designer が節を足す（U-4。確定した処方のカードの［訂正する］［取消にする］、取消の区分の選び方、取消した処方の畳み方、版の一覧、受付一覧の3つの印、書き手の閉じていない訂正の下書きの一覧（`open-corrections`）を医師がどこで見るか、写す元の候補・前回の処方の「訂正中」の印、送信が `open-prescription-correction` で止まったときの医事職員への示し方）。申し送り：**取消の確認の画面には、患者の識別情報（氏名・生年月日など、取り違えの照合に使う項目）・取消す処方の中身・取消は戻せないこと・診察終了の受付では出し直せないことを出す**（15.13 の「誤って取消した処方」）。
- 下書きの破棄の本文（15.6.4）：`versionNumber`・`attemptNumber` を要るものにしたので、今の呼び出し元（画面の `web/src/prescriptions/api.ts` は版1・試み1を送る）と試験の手助け（`OrdersTestBase.DiscardRxAsync`）を直した（#540）。

### 15.17 実装で決めた細部（#540）

設計の後に、実装で決めたこと・設計と違えたこと。

1. 下書きのトリガー：新しいトリガーを足さず、今の `prescription_draft_keep_identity`（`ZR001`）を広げた。足した列（試み・元の版・作成の要求・作成の時刻）を変えられない列に入れ、確定・破棄した下書きの中身・`revision`・理由を変えられないようにした。
2. 下書きに `created_at`（作成の時刻。既定は今）を足した。閉じていない訂正の一覧（`open-corrections`）の並びと、書き出しの `createdAt` に使う。
3. 確定の理由の確かめ（15.6.2 の手順4）は、マスタの今の版と補足の量の確認（手順5・6）の後に行う。理由の欠けた訂正の確定でも、先に「使えなくなった薬」を知らせ、医師が中身を選び直してから理由を足せるようにするため（試験 C14）。
4. 保存で理由が500文字を超えると 400 `correction-reason-too-long` にする。下書きの CHECK（15.5 の500文字）があるので、DB に送る前に止める。受入の試験 C2 は「501文字の理由を保存でき、確定で 400」と見ており、この点が食い違う（PR #607 の試験の扱いは実装の PR に書いた）。
5. 取消の区分が値の外のときは 400 `invalid-cancel-cause`。
6. 破棄の本文の `versionNumber`・`attemptNumber` が欠けていれば 400、その下書きがなければ 409 `draft-not-found`。
7. 中途データの状態の応答の `resendRequired` は、削除が `deleted` のときだけ値を持ち、ほかは `null`。受付一覧の応答の `medicalData` にも同じ判定の値を返す（#543。`billing-medical-data.md` 6.3）。
8. 臨床安全レビューの推奨1（取消・訂正の確定の応答で「この版から写した処方」を返す）は作っていない。`hazards.md` の HZ-140 に残りとして書いた。
9. 移行で既存の訂正の版に `supersedes_version_number` を埋める UPDATE は、版の表の FORCE ROW LEVEL SECURITY を同じ移行の中で外して流す（`WithoutForcedRowSecurity`。`tenant-isolation.md` 3.4節）。外さないと所有者の接続にも行が見えず、何も埋めないまま CHECK で移行が止まる（臨床安全レビューの M3 で、架空のデータの入った DB に当てて見つけた。試験 `Issue540MigrationTests`）。main の API では版2以降の下書き・版は作れないので、既存の DB にあるのは版1の下書き・版だけで、版2の行は試験が直接入れたものに限る。
10. 過去の記録の画面（`HistoryScreen`）は、`includeVoided` で返る取消した処方を「確定」と出さず、記録の取消と同じ形の帯（取消・日時・区分・理由）を出して薬を畳む。状態と取消の印が食い違う応答は出さない。訂正の下書きがある処方には「訂正中」を出す（臨床安全レビューの M1。処方の画面の畳み方は U-4 で決める）。
