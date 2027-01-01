# 確定した記録の訂正・取消・下書きの破棄・版の閲覧（構造・データ・API）

- チケット：#422（リスクA）。この設計メモは実装の前の設計で、実装も #422 で行う
- 範囲：REQ-321（訂正）、REQ-323 の1〜4・6（取消と書き直し）、REQ-324 の1・2の前半（版の一覧と、確定した時点の中身）、REQ-326（同時の訂正）、下書きの破棄（`visit-flow.md` 13節の3、HZ-105・108）。追記（REQ-322）、版の並べ表示・印刷・出力（REQ-324 の2の後半・3〜5）、代行入力（REQ-307）、REQ-323 の5（結び付いた処方・会計連携の取消へ進める）は入れない（15節）
- 関連するADR：ADR-0012（作業の単位・冪等キー）、ADR-0013（表の性格と権限）、ADR-0015（医療機関の分離）、ADR-0023（モジュールと状態の連動。決定3：後から変わった印は照会で決める）、ADR-0024（下書きと確定した版の表。訂正は新しい版の行、破棄は行を足す）、ADR-0031（予約の状態）、ADR-0036（PR #438。処方と記録の確定の関係）。この設計で **ADR-0037**（取消・破棄の持ち方と、記録がすべて取消された受付の扱い）を足す
- 下敷きにする設計メモ：`docs/specs/visit-flow.md`（5.2・6.0〜6.4・7.2・10.3・10.6）、`docs/specs/appointments.md`（6.4・6.5）、`docs/specs/record-history.md`（#424。PR #437）、`docs/specs/prescriptions.md`（#421。PR #438）、`docs/specs/billing-link-m3.md`（BL-5）、`docs/specs/tenant-export.md`

## 1. 目的と利用場面

M2.5 の記録は「下書き → 確定」だけで、確定した記録を直す道と、誤った患者・受付に書いた記録から戻る道がない。この設計で、確定した版を書き換えずに（ADR-0024）、次の4つを足す。

| 誰が | いつ・どんな状況で | 何をする |
| --- | --- | --- |
| 医師（記録の書き手。診察室か、診察の後に。ノートPC 1366×768 か 1920×1080、キーボード中心） | 確定した記録に誤り（打ち間違い、数値の誤記）を見つけた | 記録を訂正する。最新の版の写しから訂正の下書きを作り、理由を書いて確定する。古い版は「訂正済み」として残る |
| 医師（書き手） | 同じ読みの別の患者 P1' の受付に、P1 の診察の記録を書いて確定してしまったと気づいた | P1' の記録を理由つきで取消す。P1 の受付を開き、取消した記録の文章を写した下書きを作って確かめ、確定する（書き直し） |
| 医師（書き手） | 書きかけの下書きが要らなくなった（誤った受付で書き始めた、訂正をやめた） | 下書きを理由つきで破棄する。確定していない記録しかない受付は、破棄の後に医事職員が取り消せる |
| 医師・看護師・管理栄養士（過去の記録を読める職種。record-history.md 1節） | 過去の診療を確かめる、監査・開示の求めに応じる | 記録の版の一覧を開き、どの版も確定した時点の中身のまま読む。取消した記録は「取消を表示」で読む |
| 医事職員 | 受付一覧で、記録がすべて取消された受付に気づく | 印を見て、来院していない患者の受付なら取り消す。会計連携へは送れない（409） |

仮説への寄与：H2（取り違えは止めるだけでなく、起きた後に跡を残して戻せる）と H1（訂正・取消が、受付の状態と会計連携の「送った後に変わった」に作り直しなしにつながるか）。

## 2. 受入条件と、この設計で満たす場所

| #422 の受入条件 | 満たす場所 |
| --- | --- |
| 訂正：版番号が一つ大きい下書き → 確定で最新の版。古い版は書き換わらず、置き換えた版が分かる | 5.2（下書きの `base_version_id`、版の `supersedes_version_id`）、6.1・6.2、7.3 の `supersededByVersionId` |
| 訂正の理由が空・空白だけ（全角の空白を含む）・NULL では確定できない（アプリと DB） | 5.2 の CHECK の置き換え（今の CHECK は全角の空白だけの理由を通す。5.2 の注）、6.2 の手順 |
| 訂正した職員・日時・理由が残る | `record_version` の `finalized_by`・`finalized_at`・`correction_reason`（既存の列） |
| 訂正できるのは元の記録の書き手の医師だけ（403、何も書かれない） | 6.1・6.2（`clinical_record.author` と照らす）。DB では、下書き・版の `author` を記録の書き手に縛る複合の外部キー（5.2）と、版の `CHECK (finalized_by = author)`（今のまま）の2つで守る |
| 同時の訂正で、後から確定した人は 409 | 5.2（版ごとに生きている下書きは1つ。DB で守る）、6.1 の 409 `open-draft-exists`、既存の `UNIQUE (tenant_id, record_id, version_number)` |
| 訂正の下書きでも、本文の患者・受付が違えば 409 で何も書かれない | 6.0 の照合を訂正の作成・保存・確定・取消・破棄のすべてに当てる |
| 取消：理由つき、理由が空なら拒む（アプリと DB）。版の中身は変わらない | 5.3 `records.record_voiding`（追記だけ）、6.3 |
| 取消した記録は時系列で既定では出ず、「取消を表示」で印・職員・日時・理由とともに見られる | 7.4（record-history の `includeVoided`） |
| 書き直し：別の患者として開いた受付の新しい下書きに写す。写したことと写した元が残る。同じ患者・同じ受付なら拒む | 5.2 の `clinical_record.rewrite_of_record_id`（書き手を含む取消への複合の外部キーと、患者が違う CHECK）、5.4（1つの取消に生きている書き直しは1つ）、6.4（同じ診療日の受付だけ） |
| 下書きを理由つきで破棄。行を消さず「破棄した」行を足す。破棄の後なら受付を取り消せる | 5.3 `records.record_draft_discard`、6.5、6.6（`IEncounterRecordPresence` の意味の変更） |
| 取消できるのは書き手の医師だけ | 6.3、5.3 の `CHECK (voided_by = author)` |
| 記録がすべて取消された受付の状態を決め、試験で確かめる | 3.1（状態はそのまま、印を出す、取り消せるようにする）、6.6、12.1 の H1 |
| 版の一覧と、確定した時点の中身 | 7.3 |
| 版を見る操作が閲覧の記録に残る | 7.3、8節 |
| `IEncounterRecordFacts` が最後の確定・訂正・取消の時刻を返し、BillingLink が送信の時刻と比べられる | 4.2、12.1 の H1 |
| 危険事象の一覧の書き入れと、訂正・取消に固有の事象の追加 | 11節（足す事象の案。書き入れは実装の PR） |
| 本物のブラウザの通し試験（P1・P1'） | 12.2 |
| 書き出し・取り込みの範囲 | 13節（#422 の中で足す） |
| 画面は ux-designer が設計し、画面の確かめを受ける | 16節（16.15.3 の画面の確認） |
| #424 の引き継ぎ：過去の記録の一覧に印と古い版の操作 | 7.4 |

## 3. 比べた案と選んだもの

### 3.1 記録がすべて取消された受付の状態（H1。ADR-0037 の決定3）

受付 E（P1' の受付）の医師の記録がすべて取消された。E は `examination_finished`（または送った後の `awaiting_billing`）にいる。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 状態はそのまま。記録の側の事実（生きている記録がない）を照会で読み、受付一覧に印を出す。会計連携への送信は「確定した記録がない」で止まる。`examination_finished` でも、生きている記録・処方がなければ受付を取り消せるようにする | 状態は後ろへ戻らない（`visit-flow.md` 6.1）。Records から Reception へ書き込む連動が増えない（取消は受付の状態を変えない）。来院していない P1' の受付は取消で閉じられ、最終来院日（`IPatientVisitInfo`）にも残らない | 採る |
| B. 最後の記録の取消で、受付を `in_examination` へ自動で戻す | 「状態は後ろへ戻らない」を崩す。`awaiting_billing`（送った後）では戻せず、場合分けが要る。予約の「受診済み」も戻す連動が要る。P1' が実際に来院していたか（書き直すか、受付を取り消すか）は医師・医事職員にしか分からないのに、機械が先に決める | 採らない |
| C. 状態を足す（「記録取消」） | 受付の状態の軸に、記録の状態の軸を混ぜる（ADR-0023 の F を採らなかった理由と同じ。`docs/requirements/workflow.md` 4節） | 採らない |
| D. 状態はそのまま、印だけ（取り消せるようにはしない） | P1' の受付が「診察終了」のまま残り、来院していない患者に最終来院日が残る（HZ-108 の害が閉じない）。手での戻し（`visit-flow.md` 10.1、後のチケット）を待つことになる | 採らない |

A の結果：

| 受付の状態 | 生きている記録・処方 | 取消（受付） | 会計連携の送信 | 受付一覧 |
| --- | --- | --- | --- | --- |
| `accepted`・`in_examination` | なし（下書きを破棄した、または取消した） | できる（今までどおり） | ―（診察終了でないので送れない） | 普通の表示 |
| `examination_finished` | なし（取消だけ） | **できる**（新しく許す。6.6） | 409 `no-finalized-record`（既存。数え方を変える。4.2） | 「記録はすべて取消」の印（7.5） |
| `awaiting_billing` | なし（取消だけ） | 409 `encounter-billing-submitted`（レセコンの側の受付の取消が要る。BL-5 #431 の受付の取消で扱う） | 送った後なので、送った後に変わった印（BL-5）で扱う | 同じ印 |
| どれでも | 生きている記録・処方がある | 409 `encounter-has-records`（今までどおり） | 今までどおり | 普通の表示 |

- 「生きている記録」は、破棄していない確定前の下書きがある記録か、確定した版があり取消していない記録（6.6）。処方は Orders の実装が自分の規則で答える（10節）。
- `examination_finished` からの取消は「後ろへ戻す」ではなく、終わりの状態（`cancelled`）へ進む遷移なので、6.1 の「状態は後ろへ戻らない」と食い違わない。
- 予約から作った受付では、記録の確定で予約が「受診済み」（`fulfilled`）になっている（`appointments.md` 6.5）。`examination_finished` の受付を取り消すときは、予約の `fulfilled` を `booked` に戻す出来事を足す（6.6。ADR-0031 の「見直す条件」の、受付を前へ戻すときに予約の出来事を足す、と同じ形の追加）。

### 3.2 取消と破棄の持ち方（ADR-0037 の決定1・2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. どちらも追記だけの表（`records.record_voiding`、`records.record_draft_discard`）。`zero_app` には INSERT・SELECT だけ | 誰が・いつ・なぜ取消・破棄したかを、確定した版と同じ守り（表の権限）で残せる。ADR-0024 の「破棄は行を足す形」と、visit-flow.md 10.3 の `record_voiding` のとおり | 採る |
| B. 下書きの表に `discarded_at`・`discarded_by`・理由の列を足す（処方の下書きの形。prescriptions.md 5.3） | 下書きの表には UPDATE があるので、破棄した職員・理由を実行用の接続から書き換えられる。「確定と破棄の両方はない」は同じ行の CHECK で書けて簡単 | 採らない（理由つきの破棄の記録を、書き換えられる表に置かない）。処方との違いは 10節の6 |
| C. 版の表に状態の列（取消）を足す | 版の表に UPDATE が要る（ADR-0024 が避けたもの） | 採らない |

A で「確定と破棄の両方はない」「取消の後に版・下書きが増えない」を DB で守るため、所有者のトリガーを置く（5.4）。

### 3.3 訂正の下書きのやり直し（破棄の後にもう一度訂正する）

今の下書きの主キーは `(tenant_id, record_id, version_number)`。訂正の下書き（版2）を破棄すると、破棄した行が主キーを占め、版2の訂正をもう一度始められない。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 下書きに `attempt_number`（試みの番号）を足して主キーに入れる。試み2以降は、前の試みの破棄の行を複合の外部キーで指す | 「1つの版に生きている下書きは1つ」を DB で守れる（前の試みが破棄されていなければ次を作れない。主キーで同じ番号の試みも1つ）。版1は試み1だけ（版1の下書きを破棄したら、新しい記録を作る） | 採る |
| B. 破棄した下書きの行を使い回す（破棄を取り消す） | 破棄の記録（追記だけ）と食い違う | 採らない |
| C. 下書きに独立の ID を持たせ、生きている下書きの一意はアプリだけで守る | 同時の訂正の守り（REQ-326）が DB に残らない | 採らない |

### 3.4 書き直しの写し（REQ-323 の4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 正しい患者の受付で、記録を作る操作に「写す元＝取消した記録」を付ける。新しい記録の行に写した元（記録・患者）を持ち、**取消の行への複合の外部キー**と **患者が違う CHECK** を置く | 写せるのは自分が取消した記録だけ・別の患者へだけ、を DB が守る。1つの取消から生きている書き直しを1つにするため、写す元の記録の勧告ロックを取る（3.4.2・5.4） | 採る |
| B. 取消の操作の中で、正しい患者の受付を指定して下書きまで作る | REQ-323 の4（自動では書き直さない）に反する。誤った受付を指定する機会が、取消の確かめの中に紛れる | 採らない |
| C. 書き直しは医師が手で写す（クリップボード） | 写した元が記録に残らない（REQ-323 の4） | 採らない |

同じ患者の別の受付への書き直し（例：同じ日の内科と糖尿病内科の受付を取り違えた）は、#422 の【推測】（同じ患者は訂正で直す）に従い拒む。ただし訂正では受付を移せないので、この場合は取消のあと手で書き直すことになる。15節の2に残す。

#### 3.4.1 書き直しの診療日（PR #441 の臨床安全の必須1）

書き直しの下書きは、写す先の受付で確定する。確定には「`clinical_at` の日付が受付の診療日と同じ」の条件がある（`visit-flow.md` 6.2 の手順4、`clinical-at-outside-service-date`）。受付の診療日はサーバーが受付の時刻から決めるので、過去の日付の受付は作れない。HZ-108 の主な流れ（受付の窓口で P1 ではなく P1' を選んだ）では、その日の P1 の受付はない。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| a. 写す先を、写す元の受付と同じ診療日の受付に限る。`clinical_at` は写す元の取消した版の値を引き継ぐ | 診察の当日に気づけば、医事職員が P1 の受付を作り（P1 は実際にその日に来院している）、そこへ書き直す。記録の診療日は実際の診察の日のまま。引き継いだ `clinical_at` は同じ日なので確定の条件を満たし、仮に別の日の受付に写せてしまっても既存の確定の条件が止める（2つ目の守り） | 採る |
| b. どの日の受付にも写せるようにし、写す元の `clinical_at` を引き継いで、書き直しだけ確定の条件を外す | 来院していない日の P1 の受付ができ、最終来院日（`IPatientVisitInfo`）と会計連携にその日の来院として出る（害が移るだけ）。確定の条件に例外を作る | 採らない |
| c. どの日の受付にも写し、`clinical_at` は写す先の受付の時刻（元の設計） | 所見・計画が書き直した日の記録になる（真正性が崩れる。必須1の害） | 採らない |

- 別の日に気づいたとき：#422 では書き直せない（候補に出ず、API は 409 `rewrite-service-date-mismatch`）。誤った P1' の記録は取消でき（HZ-108 の P1' の側の害は閉じる）、P1 の側には「その日の記録がない」が残る。取消の理由と監査で、どの記録を誰がなぜ取消したかは辿れる。その日付の P1 の記録を正しい日付で残す道は、受付なしの記録（`record_context = 'no_encounter'`、M3。15節の5）で写す元の `clinical_at` を引き継いで作る形を、そのチケットで決める（15節の8）。来院していない日の受付を作る道は作らない。
- 候補の期限：元の設計の「取消から30日」は、上の a で「写す先の受付と同じ診療日」に置き換える（期限の日数は要らなくなる）。30日には業務上の根拠がなく、別の日の書き直しを候補に出すこと自体が上の c の害につながるため。
- 同じ診療日かどうかは、写す元の記録の受付と写す先の受付の `service_date`（Reception の `IEncounterDirectory.GetAsync`）で比べる。受付の表は Reception のものなので、DB の制約ではなくアプリで確かめ、確定の条件（引き継いだ `clinical_at` の日付 = 写す先の受付の診療日）を2つ目の守りにする。医師が下書きの `clinical_at` を写す先の日付に打ち直せば2つ目の守りは越えられるが、1つ目（作成の 409）は越えられない。

#### 3.4.2 1つの取消から生きている書き直しはいくつか（PR #441 の臨床安全の必須2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| a. 1つの取消から、生きている書き直しは1つまで。写した下書きを破棄した・写した記録を取消した後は、もう一度写せる。書き直しの記録を取消したものは写す元にしない（元の取消から写し直す） | 同じ内容が2回残る・3人目の患者へ写る（P1 に写した後に P3 へ）を止める。写し間違い（P3 へ写した）は、その書き直しを取消せば元の取消からやり直せる | 採る |
| b. 1つの取消から、書き直しは一度だけ（破棄・取消の後も写せない）。部分の一意の索引で守る | 写した下書きの破棄・取消からやり直す流れを塞ぐ（写す先を誤ったときに戻れない） | 採らない |
| c. 回数を制限せず、候補で「書き直し済み」を見せるだけ | 必須2の害が画面の読み違いで起きる | 採らない |

- 「生きている書き直し」は、写す元を指す記録のうち、生きている記録（4.2 の定義：破棄していない確定前の下書きがあるか、確定した版があり取消していない）。
- 守り方：アプリ（6.4 の手順4）と DB（5.4 の `clinical_record` の BEFORE INSERT のトリガー）の両方。生きている書き直しの有無は他の行の状態で決まり、一意の索引では書けないので、トリガーが写す元の記録の勧告ロック（5.4）を取ってから数える。同時に2つの受付で写しても、後の方は前の方のコミットを待って拒まれる。生きている書き直しが死ぬ（破棄・取消）向きの変化は、追記だけの行で起き、元に戻らないので、数えた後に生き返ることはない。
- 書き直しの記録を取消したもの（`rewrite_of_record_id` が NULL でない記録の取消）は写す元にしない。同じ内容の写す元が2つ（元の取消と、書き直しの取消）になり、両方から写して重複するのを防ぐ。

### 3.5 版を読む権限

版の一覧と中身は、過去の記録の閲覧（#424）と同じ操作 `record.history.read.view`（医師・看護師・管理栄養士）で読む。REQ-302 の3（「訂正あり」から古い版を開く）は過去の記録の閲覧の一部で、別の権限にすると「一覧は見えるが古い版は開けない」職種ができるため。受付ごとの記録の一覧（`GET /api/encounters/{id}/records`、医師だけ）は変えない。

## 4. モジュールと責任

### 4.1 変えるモジュール

| モジュール | 変えること |
| --- | --- |
| Records | 表（5節）、訂正・取消・破棄・書き直し・版の閲覧の API（7節）、`IEncounterRecordPresence`・`IEncounterRecordFacts` の意味（4.2）、新しい口 `IEncounterRecordStateSource` の実装、書き出し・取り込み（13節） |
| Reception | 受付の取消の規則（`examination_finished` からの取消。6.6）、予約の `fulfilled` → `booked`（6.6）、受付一覧の印（7.5）、新しい口 `IEncounterRecordStateSource` の定義と起動時の確かめ |
| BillingLink | 変えない（`IEncounterRecordFacts` の数え方が変わるので、`no-finalized-record` の試験を足す。12.1） |
| Orders（#421） | 変えない。10節の整合を守る |

依存の向き（`Kernel ← … ← Reception ← Records ← Orders ← BillingLink`）は変えない。Records から Reception への書き込みは今のまま `IEncounterProgress` だけで、取消・破棄は受付の状態を書かない。

### 4.2 公開する口の変更

- `IEncounterRecordPresence.HasAnyRecordAsync`（Reception が定め、Records と Orders が実装）：Records の実装の意味を「**生きている**記録が1件でもあれば true」に変える。生きている記録＝(a) 破棄していない確定前の下書き（どの版でも）があるか、(b) 確定した版があり取消していない記録。破棄した下書きしかない記録・取消した記録は数えない。名前は変えない（Orders の実装と並ぶため）。xmldoc を直す。
- `IEncounterRecordFacts.GetAsync`（Records が定め、BillingLink が使う）：

  ```csharp
  public sealed record EncounterRecordFacts(
      int FinalizedPhysicianRecordCount, // 確定した版があり、取消していない医師の記録の件数（取消を数えない）
      DateTimeOffset? LastFinalizedAt,   // 版1の確定の最後の時刻（今の意味のまま）
      DateTimeOffset? LastCorrectedAt,   // 版2以降の確定の最後の時刻
      DateTimeOffset? LastVoidedAt)      // 取消の最後の時刻
  {
      public DateTimeOffset? LastChangedAt => /* 3つの最大。どれもなければ null */;
  }
  ```

  取消した記録の版1・訂正の時刻も、最後の時刻には数える（送った後に確定し、その後取消した、も「変わった」）。下書きの保存・破棄は数えない（確定した内容が変わらないため）。時刻はどれも DB の `now()` で入れた値（REQ-320 の2）。BillingLink の判定（`requested_at < LastChangedAt` なら「送った後に変わった」）は BL-5 で作り、#422 は試験でつながることだけを確かめる（12.1）。
  （BL-5 #431 で変更：「送った後に変わった」は時刻の前後でなく、送った時点の写し（確定した版と取消の行の数 `ChangeCount` など）と今の値の比べで決める。`LastChangedAt` は示すためだけに使う。`billing-link-m3.md` 12.2 の1・12.3 を正とする。）
- 新しい口 `IEncounterRecordStateSource`（Reception が定め、Records が実装。受付一覧の印のため）：`Task<IReadOnlyDictionary<EncounterId, EncounterRecordState>> GetAsync(IReadOnlyCollection<EncounterId>, ct)`、`EncounterRecordState(bool HasLiveRecord, bool HasVoidedRecord)`。受付一覧は、`HasVoidedRecord && !HasLiveRecord` で状態が `examination_finished`・`awaiting_billing` の行に印を出す。登録がなければ起動を止める（印が出ないまま送信の 409 の理由が分からなくなるため。ADR-0023 の決定4）。起動時の確かめは、prescriptions.md 13節の11 の勧め（宿主か各モジュールの側に置く）に合わせて置く。
- Records の公開の型を足す：`EncounterRecordState` は Reception に置く（口を定める側）。Records の新しい型は `internal`。

## 5. データモデル

`records` スキーマ。共通の決まりは `visit-flow.md` 5節（`tenant_id` を先頭に含む一意・外部キー、行単位のセキュリティ、`NO ACTION`、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`）。

### 5.1 表と権限

| 表 | 性格 | `zero_app` の権限 | 変更 |
| --- | --- | --- | --- |
| `records.clinical_record` | 確定版・保存期間あり | SELECT、INSERT | 列を足す（書き直しの元） |
| `records.record_draft` | 保存期間あり（下書き） | SELECT、INSERT、UPDATE | 列を足し、主キーを変える |
| `records.record_version` | 確定版・保存期間あり | SELECT、INSERT | 列を足し、CHECK と外部キーを置き換える |
| `records.record_voiding` | 確定版・保存期間あり | SELECT、INSERT | 新しい |
| `records.record_draft_discard` | 確定版・保存期間あり | SELECT、INSERT | 新しい |

- 新しい2つの表は医療機関で分ける表（`IsolatedTables`）に足し、`tenant_id` の行単位のセキュリティ（`tenant_isolation`、FORCE）を置く（`visit-flow.md` 5節の共通の決まり）。
- 性格 `finalized` の表が2つ増えるので、関門のファイル（`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。起動時の確かめ（`DatabaseRoleGuard` の7）の追記だけの表の一覧（`RecordsModule.AppendOnlyTables`）にも2つを足す。
- 既存の表の変更は所有者の移行ファイルで行う。既存の行（M2.5 の架空のデータ）は、新しい列の既定値（試みの番号 1、ほかは NULL）で新しい CHECK を満たす。移行で版の表の行を書き換えない（列の追加は既定値つきの `ALTER TABLE … ADD COLUMN` で、既存の行の中身を変えない）。

### 5.2 既存の表の変更

`records.clinical_record`（書き直しの元。REQ-323 の4）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `rewrite_of_record_id` | `uuid` | NULL 可 |
| `rewrite_of_patient_id` | `uuid` | NULL 可。`CHECK ((rewrite_of_record_id IS NULL) = (rewrite_of_patient_id IS NULL))`、`CHECK (rewrite_of_patient_id IS NULL OR rewrite_of_patient_id <> patient_id)`（**同じ患者へは写せない**）、`FOREIGN KEY (tenant_id, rewrite_of_record_id, rewrite_of_patient_id, author) REFERENCES records.record_voiding (tenant_id, record_id, patient_id, author)`（**写せるのは取消した記録だけで、写した元の患者はその記録の患者、新しい記録の書き手は取消した記録の書き手**。PR #441 のセキュリティの必須2） |

- 同じ受付へは写せないことは、患者が違えば受付も違う（受付は1人の患者のもの）ので、上の CHECK で足りる。
- 1つの取消から生きている書き直しは1つ、書き直しの記録の取消は写す元にしない、は 5.4 のトリガーで守る（3.4.2）。同じ診療日の受付だけに写すことは、受付の表が Reception のものなのでアプリで守る（3.4.1）。

`records.record_draft`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `attempt_number` | `smallint` | 非NULL、既定 1、`CHECK (attempt_number >= 1)`、`CHECK (version_number > 1 OR attempt_number = 1)`（版1の下書きはやり直さない。破棄したら新しい記録を作る） |
| 主キー | | `(tenant_id, record_id, version_number, attempt_number)` に変える |
| `previous_attempt_number` | `smallint` | `CHECK ((attempt_number = 1) = (previous_attempt_number IS NULL))`、`CHECK (previous_attempt_number IS NULL OR previous_attempt_number = attempt_number - 1)`、`FOREIGN KEY (tenant_id, record_id, version_number, previous_attempt_number) REFERENCES records.record_draft_discard (tenant_id, record_id, version_number, attempt_number)`（**前の試みを破棄していなければ次の試みを作れない**＝1つの版に生きている下書きは1つ） |
| `base_version_id`・`base_version_number` | `uuid`・`integer` | `CHECK ((version_number = 1) = (base_version_id IS NULL))`、`CHECK ((base_version_id IS NULL) = (base_version_number IS NULL))`、`CHECK (base_version_number IS NULL OR base_version_number = version_number - 1)`、`FOREIGN KEY (tenant_id, base_version_id, record_id, base_version_number) REFERENCES records.record_version (tenant_id, id, record_id, version_number)`（訂正の下書きは、同じ記録の一つ前の版から作る） |
| `correction_reason` | `text` | `CHECK (version_number > 1 OR correction_reason IS NULL)`、`CHECK (correction_reason IS NULL OR char_length(correction_reason) <= 500)`。下書きでは空を許す（書きかけ）。空で確定できないのは版の表の CHECK とアプリ（6.2） |
| `create_request_id` | `uuid` | `CHECK ((version_number = 1) = (create_request_id IS NULL))`、`UNIQUE (tenant_id, author, create_request_id)`（訂正の下書きの作成の冪等キー。版1は今までどおり `clinical_record.create_request_id`） |

- `UNIQUE (tenant_id, record_id, version_number, attempt_number, patient_id, author)`（破棄の行の外部キーの参照先）。
- 記録への外部キーを `FOREIGN KEY (tenant_id, record_id, patient_id, author) REFERENCES records.clinical_record (tenant_id, id, patient_id, author)` に置き換える（**下書きの書き手は記録の書き手だけ**。訂正の下書きも同じ。PR #441 のセキュリティの必須2。版1の下書きの書き手は記録の書き手と同じ（`visit-flow.md` 5.2）なので既存の行は満たす。参照先の UNIQUE は 5.3 で足す）。
- `finalized_version_id` の外部キーを `FOREIGN KEY (tenant_id, finalized_version_id, record_id, version_number) REFERENCES records.record_version (tenant_id, id, record_id, version_number)` に置き換える（確定した下書きとその版の行の版の番号がずれない。今の外部キーは版の番号を含まず、版2の下書きに版1の ID を入れられる。PR #441 のセキュリティの推奨5）。
- 今の下書きを読む照会（`LockLatestDraftAsync`）は `ORDER BY version_number DESC, attempt_number DESC`。
- 守る列のトリガー（`records.record_draft_keep_identity()`）の守る列に `attempt_number`・`previous_attempt_number`・`base_version_id`・`base_version_number`・`create_request_id` を足す。5.4 の2つの守りも同じ関数に足す。

`records.record_version`

| 変更 | 内容 |
| --- | --- |
| `supersedes_version_number`（新しい列、`integer`） | `CHECK ((supersedes_version_id IS NULL) = (supersedes_version_number IS NULL))`、`CHECK (supersedes_version_number IS NULL OR supersedes_version_number = version_number - 1)`。外部キー `(tenant_id, supersedes_version_id, record_id)` を `(tenant_id, supersedes_version_id, record_id, supersedes_version_number) REFERENCES records.record_version (tenant_id, id, record_id, version_number)` に置き換える（**一つ前の版だけを置き換えられる**。今の外部キーは同じ記録のどの版でも指せる） |
| `UNIQUE (tenant_id, id, record_id, version_number)` | 上と、下書きの `base_version_id`・`finalized_version_id` の外部キーの参照先 |
| 記録への外部キーの置き換え | `FOREIGN KEY (tenant_id, record_id, patient_id, author) REFERENCES records.clinical_record (tenant_id, id, patient_id, author)`（**版の書き手は記録の書き手だけ**。`CHECK (finalized_by = author)` と合わせて、確定した職員も書き手だけ。PR #441 のセキュリティの必須2。既存の版1の行は書き手が記録の書き手なので満たす） |
| `ck_record_version_correction_reason` の置き換え | `(version_number = 1 AND correction_reason IS NULL) OR (version_number > 1 AND correction_reason IS NOT NULL AND length(btrim(correction_reason, E' \t\n\r\f\x0B　')) >= 1 AND char_length(correction_reason) <= 500)`（上限は除く前の長さで測る。除いた後で測ると、1文字の後に空白を100万個続けた理由が通る。PR #441 のセキュリティの推奨1）。**今の CHECK は `btrim` に除く文字を渡していないので、全角の空白だけの理由を通す**（#245 の全部空の CHECK と同じ除き方にそろえる）。既存の行はすべて版1で理由が NULL なので、置き換えで違反する行はない |

- 版の行の `supersedes_version_id`・`supersedes_version_number`・`correction_reason` は、確定した下書きの `base_version_id`・`base_version_number`・`correction_reason` を写す（6.2）。

### 5.3 新しい表

`records.record_voiding`（取消。記録ごとに1行、追記だけ。REQ-323）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`record_id` | `uuid` | 主キー（記録の取消は一度だけ） |
| `patient_id` | `uuid` | 非NULL |
| `author` | `uuid` | 非NULL（記録の書き手の写し）。`FOREIGN KEY (tenant_id, record_id, patient_id, author) REFERENCES records.clinical_record (tenant_id, id, patient_id, author)`（`clinical_record` に `UNIQUE (tenant_id, id, patient_id, author)` を足す） |
| `voided_version_id`・`voided_version_number` | `uuid`・`integer` | 非NULL。`FOREIGN KEY (tenant_id, voided_version_id, record_id, voided_version_number) REFERENCES records.record_version (tenant_id, id, record_id, version_number)`（取消したときの最新の版。医師が見て取消した版） |
| `reason` | `text` | 非NULL、`CHECK (length(btrim(reason, E' \t\n\r\f\x0B　')) >= 1 AND char_length(reason) <= 500)`（上限は除く前の長さ） |
| `voided_by` | `uuid` | 非NULL、`CHECK (voided_by = author)`（書き手だけ。医療機関が許した職員に広げるときは、代行入力の CHECK の置き換えと同じく所有者の移行で置き換える） |
| `voided_at` | `timestamptz` | 非NULL、既定 `now()` |
| `void_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, voided_by, void_request_id)` |

- `UNIQUE (tenant_id, record_id, patient_id, author)`（書き直しの外部キーの参照先）。
- `clinical_record` に足す `UNIQUE (tenant_id, id, patient_id, author)` は、取消・下書き・版の書き手の外部キーの参照先。
- 理由の空白の除き方は #245 の全部空の CHECK にそろえる。NBSP（U+00A0）・ゼロ幅空白（U+200B）だけの理由は DB を通る（アプリは NBSP を拒み、U+200B は拒まない）。打つのは認証された書き手本人で、他人の記録を壊す道ではないので、#422 では足さない（PR #441 のセキュリティの推奨2）。

`records.record_draft_discard`（下書きの破棄。下書きの試みごとに1行、追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`record_id`・`version_number`・`attempt_number` | | 主キー |
| `patient_id`・`author` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, record_id, version_number, attempt_number, patient_id, author) REFERENCES records.record_draft (…)` |
| `reason` | `text` | 非NULL、取消と同じ CHECK（全角の空白を含む空白だけを拒む、500文字以下） |
| `discarded_by` | `uuid` | 非NULL、`CHECK (discarded_by = author)`（下書きの書き手だけ） |
| `discarded_at` | `timestamptz` | 非NULL、既定 `now()` |

### 5.4 所有者のトリガー（DB での最後の守り）

アプリは 6節の手順で同じことを先に確かめる。トリガーは、アプリの誤りや手順の抜け（受付のロックの取り忘れを含む）でも次が起きないための守り。関数は `records` スキーマに所有者が置き（`SECURITY INVOKER`）、`zero_app` に EXECUTE を与えない（`visit-flow.md` 5節の守る列のトリガーと同じ）。SQLSTATE は `ZR001`（既存）と同じ系列で `ZR002` を使う。

**記録ごとの勧告ロック**（PR #441 のセキュリティの必須1）：トリガーは「他の行があるか」を読むだけでは、まだコミットしていない行が見えない（取消と版の追加が同時に走ると両方残る。セキュリティの確認で、受付のロックを取らない2つの接続で再現した）。そこで、下の表の「ロック」の列のトリガーは、読む前に記録ごとの勧告ロック `pg_advisory_xact_lock(records.record_lock_key(tenant_id, record_id))` を取る。`records.record_lock_key` は `hashtextextended(tenant_id::text || ':' || record_id::text, <Records の定数>)` を返す所有者の関数（`IMMUTABLE`）。勧告ロックの関数は PUBLIC が実行できるので、`zero_app` が発火させても動く。トランザクションの終わりで外れる。鍵の衝突（別の記録と同じ値）は、待つことが増えるだけで誤りは起きない。

| 対象 | いつ | ロック | 拒むもの |
| --- | --- | --- | --- |
| `record_version` | BEFORE INSERT | その記録 | その記録に取消の行がある（取消の後に訂正が確定しない） |
| `record_draft` | BEFORE INSERT | その記録 | その記録に取消の行がある（取消の後に訂正の下書きができない） |
| `record_voiding` | BEFORE INSERT（新しい） | その記録 | (1) `voided_version_number` がその記録の版の番号の最大でない（医師が見た最新の版でない版を取消の対象にしない。7.3 の状態はこの値で決まる。PR #441 の臨床安全の推奨3）。(2) 破棄していない確定前の下書きがある（訂正の途中の下書きを残したまま取消さない） |
| `record_draft` | BEFORE UPDATE | ― | (1) その試みに破棄の行がある（破棄した下書きを保存・確定しない）。(2) `finalized_version_id` が NULL でないものを書き換える（確定は一度だけ。prescriptions.md 13節の12 が挙げた記録の既存の問題をここで閉じる） |
| `record_draft_discard` | BEFORE INSERT | ― | 対象の下書きを `FOR SHARE` で読み、`finalized_version_id` が NULL でない（確定した下書きは破棄しない） |
| `clinical_record` | BEFORE INSERT（新しい。`rewrite_of_record_id` が NULL でない行だけ） | **写す元の記録** | (1) 写す元の記録を指す生きている書き直し（3.4.2 の定義）が既にある。(2) 写す元の記録そのものが書き直し（`rewrite_of_record_id` が NULL でない）（PR #441 の臨床安全の必須2） |

- 勧告ロックで、取消と版・下書きの追加、2つの書き直しの作成は、同じ記録について1件ずつになる。後の方は前の方のコミットを待ってから読むので、両方は残らない。
- 書き直しのトリガーの「生きている書き直し」は、書き直しの記録の下書き・破棄・版・取消を読んで決める。死ぬ向き（破棄・取消の追加）は追記だけで戻らない。書き直しの記録の破棄・取消が、新しい書き直しの作成と同時に走ると、作成の側がまだ生きているものとして数えて拒むことがある（安全な向き。送り直せば通る）。
- 破棄の行の INSERT は勧告ロックを取らない。確定と破棄の同時は `FOR SHARE` と下書きの行ロックで1件ずつになる（セキュリティの確認で、両方の順で確かめた）。
- 実行用の接続が `FOR SHARE` を使えるのは `record_draft` に UPDATE があるため（PostgreSQL の決まり）。

## 6. 手順

すべて1つの作業の単位のトランザクション。ロックの順は `visit-flow.md` 6.0（受付のいまの状態の行 → 自分の行 → 予約の行 → 監査）に、記録ごとの勧告ロック（5.4）を「受付の行の後、自分の行の前」に入れる。勧告ロックを2つ取るのは書き直し（6.4）だけで、写す元の記録 → 新しい記録の順（新しい記録の鍵は作る前に他の取引から見えないので、逆の順で待つ取引はない）。アプリは 5.4 のトリガーに任せず、手順の中で同じ勧告ロックを先に取ってから確かめる（409 の理由を正しく返すため。トリガーが同じトランザクションで同じ鍵を取り直しても待たない）。冪等キーの確かめは受付のロックの後。

### 6.0 照合（すべての操作に共通）

記録をパスに持つ操作（訂正の作成、保存、確定、取消、破棄）は、本文の `patientId`・`encounterId` を記録の患者・受付と照らし、違えば 409 `record-context-mismatch`。何も書かない（今の保存・確定と同じ。NFR-027 の3）。書き直し（6.4）は、パスの受付の患者と本文の `patientId` を照らす（今の作成と同じ）。

### 6.1 訂正の下書きを作る（REQ-321 の1・5・6）

`POST /api/records/{recordId}/corrections`

1. 記録を読む（見えなければ 404）。6.0 の照合。
2. `IEncounterProgress.LockAsync(受付)`。
3. 同じ職員の同じ `requestId` の訂正の下書きがあれば：同じ記録・同じ `baseVersionId` なら、その下書きの版の番号・`revision` を 200 で返す。違えば 409 `request-id-reused`。
4. 記録の書き手が今の職員でなければ 403 `not-record-author`（拒否の記録。中身を返さない）。
5. 取消した記録なら 409 `record-voided`。
6. 最新の下書きを `FOR UPDATE` で読む。破棄していない確定前の下書きがあれば 409 `open-draft-exists`（その版の番号と書き手を返す。訂正の途中の下書き、または版1が確定していない）。確定した版がなければ（版1の下書きを破棄した記録）409 `record-not-finalized`。
7. 本文の `baseVersionId` が最新の確定した版でなければ 409 `version-not-latest`（医師が見ていない版を元に訂正させない。最新の版の ID を返す）。
8. 下書きを足す：`version_number = 最新 + 1`、`attempt_number` は同じ版の最後の試み + 1（なければ 1。前の試みは破棄済みのはず。5.2 の外部キーが守る）、`base_version_*`、4欄と `clinical_at` は最新の版の写し、`correction_reason` は空、`author` は今の職員、`revision = 1`。
9. 監査 `record.correction_started`。受付の状態は変えない。

### 6.2 訂正の保存と確定

- 保存は今の `PUT /api/records/{recordId}/draft` に `correctionReason` を足す（版2以降の下書きだけ。版1の下書きに送ったら 400）。理由も `revision` に含まれる中身になり、医師が見た理由で確定する。保存・確定の本文には `versionNumber`・`attemptNumber` を必ず入れ、サーバーは最新の下書きでなく、その番号の下書きだけを読む（`visit-flow.md` 6.2・6.3。#1183、HZ-104）。
- 確定は今の `POST /api/records/{recordId}/finalize`（`visit-flow.md` 6.2）をそのまま使い、次を足す：
  - 手順4の後：破棄した下書きなら 409 `draft-discarded`（保存も同じ）。取消した記録なら 409 `record-voided`。版2以降で、理由が空・空白だけ（全角の空白を含む。`string.IsNullOrWhiteSpace` と、DB の CHECK と同じ除き方の両方）なら 400 `correction-reason-required`。
  - 手順6：版の行の `supersedes_version_id`・`supersedes_version_number`・`correction_reason` に下書きの値を写す。
  - 手順7：版2以降でも `RecordFinalizedAsync` を呼ぶ（受付は既に `examination_finished` 以降なので「既に先にいる」で変わらない。経路を1つに保つ）。prescriptions.md 6.5 の処方の下書きの確かめも同じく通る（10節の1）。
- 同時の訂正（REQ-321 の6・REQ-326）：1つの版に生きている下書きは1つ（5.2）なので、2つ目のタブ・2人目の作成は 6.1 の手順6で 409。同じ下書きを2つのタブで確定すると、後の方は `revision` か `draft-already-finalized` で 409。どちらも上書きにならない。片方のタブで確定・破棄してから新しい下書き（次の版・次の試み）が始まっていても、もう片方のタブの保存・確定は前の版・試みを指すので、`draft-already-finalized`・`draft-discarded` の 409 になり、新しい下書きには当たらない（#1183）。

### 6.3 取消（REQ-323 の1・3・6）

`POST /api/records/{recordId}/void`（本文：`requestId`、`patientId`、`encounterId`、`versionId`（画面で見ている最新の版）、`reason`）

1. 記録を読む（404）。6.0 の照合。
2. `LockAsync(受付)`（取消と、記録の作成・確定・受付の取消を、同じ行で1件ずつにする）。
3. 取消の行があれば：同じ職員・同じ `requestId` なら 200 で同じ結果を返す。違えば 409 `record-already-voided`。
4. 書き手でなければ 403 `not-record-author`。
5. 最新の下書きを `FOR UPDATE` で読む。確定した版がなければ 409 `record-not-finalized`（確定前の下書きは破棄する。6.5）。破棄していない確定前の下書き（訂正の途中）があれば 409 `open-draft-exists`（先に破棄する）。
6. `versionId` が最新の版でなければ 409 `version-not-latest`。手順5・6は、記録の勧告ロック（5.4）を取ってから読む。取消のトリガーも同じことを確かめる。
   - 5の2（#548。`record-addenda.md` 6.4）：この記録を元とする生きている追記（取消しておらず、確定した版があるか下書きを破棄していないもの）があれば 409 `record-has-live-addenda`。応答は件数と、追記ごとの `recordId`・書き手（`staffId`・表示名）・状態（`draft`・`finalized`）だけ（中身を返さない）。取消のトリガーも同じことを確かめる。
7. 理由が空・空白だけ・500文字を超えれば 400 `void-reason-required`・`void-reason-too-long`。
8. 取消の行を足す。受付の状態・予約は変えない（3.1）。
9. 監査 `record.voided`。応答：`recordId`、`voidedAt`、`encounterStatus`、`encounterRecordsAllVoided`（この受付の医師の記録に、生きているものがなくなったか。画面が「受付の取消を医事職員に頼む」か「この受付に書き直す」かを示すため）。

### 6.4 書き直し（REQ-323 の4）

O欄の引用（#535）の扱いは `record-quotations.md` 6.4 に従う：訂正の下書きは元の版の引用を新しい ID で写し、確定のときに照らし直す。書き直しは4欄の文だけを写し、**引用を写さない**（写す元は別の患者の値のため）。`GET /api/records/rewrite-sources` の行に `hasQuotations`（引用があるかの真偽）を足し、画面が写す前に知らせる。破棄した下書きの引用は行として残り、取消した記録の版の引用も残る。

今の `POST /api/encounters/{encounterId}/records` に、任意の `rewriteOfRecordId` を足す。

1. `LockAsync(パスの受付)`、受付の患者と本文の `patientId` を照らす（409 `record-context-mismatch`）。
2. 冪等キー（今の手順2）。同じ `requestId` の記録の `rewrite_of_record_id` も照らす。
3. 取消の受付なら 409（今のまま）。
4. 写す元を読む（見えなければ 404。別の医療機関の記録は存在しないのと同じ）。写す元の記録の勧告ロック（5.4）を取ってから、次の順で確かめる。
   1. 取消していなければ 409 `rewrite-source-not-voided`。
   2. 写す元の書き手が今の職員でなければ 403 `not-record-author`。
   3. 写す元の患者がこの受付の患者と同じなら 409 `rewrite-same-patient`（同じ患者は訂正で直す。3.4）。記録の種類が違えば 400。
   4. 写す元の受付の診療日が、この受付の診療日と違えば 409 `rewrite-service-date-mismatch`（3.4.1。写す元の受付の診療日だけを返す）。
   5. 写す元そのものが書き直しの記録なら 409 `rewrite-source-is-rewrite`（元の取消から写す。3.4.2）。
   6. 写す元を指す生きている書き直しがあれば 409 `rewrite-source-already-rewritten`（その書き直しの `recordId` だけを返す。患者・中身は返さない。3.4.2）。
5. 今の手順4（`open-draft-exists`）。
6. 記録の行（`rewrite_of_*` を入れる）と版1の下書きを足す。4欄と `clinical_at` は**取消したときの版**（`voided_version_id`）の写し（`clinical_at` を引き継ぐので、記録の診療日は実際の診察の日のまま。3.4.1）。確定は医師が中身を確かめてから、今までどおりの確定で行う（自動では確定しない）。
7. 監査：`record.draft_created`（この受付の患者）と `record.rewrite_source_copied`（写す元の患者。対象は写す元の記録）。

写す元の候補：`GET /api/records/rewrite-sources?encounterId=`（7.1）。次をすべて満たす記録。

- 今の職員が書き手で、取消してある。
- 写す元の受付の診療日が、この受付の診療日と同じ（3.4.1。元の設計の「取消から30日以内」を置き換えた）。
- 患者がこの受付の患者と違う。
- 写す元そのものが書き直しの記録でなく、写す元を指す生きている書き直しがない（**まだ書き直していない取消だけ**。書き直し済みの取消は一覧から外す。3.4.2、11節の「取消を書き直しと思い込む」の対策）。

中身は返さない（写す元の患者の患者番号・氏名・生年月日、診療の日時、取消の日時・理由だけ）。候補の一覧はロックを取らない（選んだ後の作成の手順4で、ロックの中で確かめ直す）。

### 6.5 下書きの破棄

`POST /api/records/{recordId}/discard`（本文：`patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision`、`reason`）

1. 記録を読む（404）。6.0 の照合。
2. `LockAsync(受付)`（破棄で受付を取り消せるようになるので、受付の取消と1件ずつにする）。
3. 本文の `versionNumber`・`attemptNumber` の下書きを `FOR UPDATE` で読む（なければ 404）。最新の下書きではなく本文で指した試みを対象にするので、試み1の破棄を送り直しても、別のタブで始めた試み2を破棄しない（試み1は破棄済みなので下の 200 になる。PR #441 の臨床安全の推奨2）。下書きの書き手でなければ 403 `not-draft-author`。既に破棄していれば 200（前の破棄の結果を返す。理由は書き換えない）。確定していれば 409 `draft-already-finalized`。`revision` が違えば 409 `draft-revision-conflict`。
4. 理由が空・空白だけ・500文字超なら 400。
5. 破棄の行を足す。下書きの行は消さない・変えない。版1の下書きの破棄なら、記録は「確定していない・生きていない」記録として残る（時系列・一覧に出さない。7.4）。
6. 監査 `record.draft_discarded`。

記録の作成（`visit-flow.md` 6.3 の手順4）の `open-draft-exists` は、破棄した下書きしかない記録を数えない（破棄の後に、同じ受付で新しい記録を書き始められる）。

### 6.6 受付の取消の変更（Reception。3.1）

`visit-flow.md` 6.1 の「受付を取り消す」の行と 6.4 を次に変える。

| 今の状態 | 生きている記録・処方（`IEncounterRecordPresence` のすべての実装） | 結果 |
| --- | --- | --- |
| `accepted`・`in_examination`・`examination_finished` | なし | `cancelled` へ |
| 同じ | あり | 409 `encounter-has-records` |
| `awaiting_billing` | どれでも | 409 `encounter-billing-submitted`（BL-5 が、レセコンの側の受付の取消と合わせて扱う） |

（BL-5 #431 で変更：`awaiting_billing` の 409 `encounter-billing-submitted` は、BillingLink が実装する口 `IEncounterReceiptCancellationCheck` の答えに置き換える。`billing-link-m3.md` 12.6 を正とする。）

- 予約（`appointments.md` 6.4 の手順3）：予約が `fulfilled` で、最後の出来事の受付がこの受付なら、出来事 `encounter_cancelled` を足して `booked` に戻す（`fulfilled` → `booked` を出来事の種類と前後の状態の CHECK に足す）。`arrived` のときは今のまま。それ以外は今のまま不具合の印として通す。`appointments.md` 6.2 の不変条件（予約の「受診済み」は取り消していない受付が結び付いているときだけ）は、同じトランザクションで戻すので保たれる。#545（M3-16）で、「診察終了」から手で戻した「診察中」の受付の取消でも、同じく `fulfilled` を `booked` に戻す（`reception-list-remaining.md` 4.3・4.5、`appointments.md` 6.4 の手順3 の注）。表の `in_examination` の行（生きている記録・処方がなければ取消せる）は変えない。
- 記録の取消（6.3）と受付の取消は同じ受付の行をロックするので、「数えた後に生きている記録ができる」は起きない（今の 6.4 と同じ理由）。書き直し（6.4）は別の患者の受付に記録を作るので、取消す受付の数えには入らない。

## 7. API

本文の知らない項目は 400。書き込みの応答と 409 は記録の中身を返さない（`visit-flow.md` 7.2）。

### 7.1 書く操作（権限 `record.physician.write`。医師だけ。書き手かどうかは各手順で確かめる）

| API | 本文 | 応答 |
| --- | --- | --- |
| `POST /api/records/{recordId}/corrections` | `requestId`、`patientId`、`encounterId`、`baseVersionId` | 201：`recordId`、`versionNumber`、`revision`。6.1 |
| `PUT /api/records/{recordId}/draft`（変更） | 今の項目 + `correctionReason`（版2以降だけ） | 今のまま。6.2 |
| `POST /api/records/{recordId}/finalize`（変更なし） | 今のまま | 今のまま（`versionNumber` が2以上になる）。6.2 |
| `POST /api/records/{recordId}/void` | `requestId`、`patientId`、`encounterId`、`versionId`、`reason` | 200：`recordId`、`voidedAt`、`encounterStatus`、`encounterRecordsAllVoided`。6.3 |
| `POST /api/records/{recordId}/discard` | `patientId`、`encounterId`、`versionNumber`、`attemptNumber`、`expectedRevision`、`reason` | 200：`recordId`、`versionNumber`、`discardedAt`。6.5 |
| `POST /api/encounters/{encounterId}/records`（変更） | 今の項目 + `rewriteOfRecordId`（任意） | 今のまま。6.4 |
| `GET /api/records/rewrite-sources?encounterId=` | ― | 先頭に `encounterId`・`patientId`（パスの受付と、その受付の患者＝書き直す先。受付から決めた値。遅れた応答を画面が捨てるため。処方の候補 `prescription-sources` と同じ形。16.14 の2）と `items`。`items` は 6.4 の候補（同じ診療日・まだ書き直していない取消だけ。上限20、取消の新しい順）で、各行に `recordId`、`patient`（写す元の患者の `patientNumber`・氏名・生年月日。内部の患者IDは返さない）、`clinicalAt`、`voidedAt`、`reason`、`voidedAddendumCount`（その記録に付いていた取消した追記の件数。追記は写さないことを段W1 で知らせるため。`record-addenda.md` 14節の8）。監査は 8節 |

### 7.2 受付ごとの記録の一覧（`GET /api/encounters/{encounterId}/records`。変更）

応答の先頭の `encounterId`・`patientId` は今のまま（`visit-flow.md` 7.2）。各配列の項目は次のとおり（太字が足すもの。ほかは今の応答にある）。

| 配列 | 項目 | どの行を返すか |
| --- | --- | --- |
| `finalizedVersions` | `recordId`、`versionId`、`versionNumber`、`author`（記録の書き手。`StaffId`・表示名）、`finalizedAt`、`finalizedBy`、`clinicalAt`、`lastDraftedAt`、4欄、**`voiding`**（`voidedBy`・`voidedAt`・`reason`。なければ `null`）、**`rewriteOf`**（`recordId`・`voidedAt`。なければ `null`） | 各記録の最新の確定した版（取消した記録も含む）。取消した記録では、この版が取消したときの版（5.4 のトリガーが `voided_version_number` を版の番号の最大に限る） |
| `myDrafts` | `recordId`、`versionNumber`、**`attemptNumber`**、`revision`、`clinicalAt`、`clinicalAtOutsideServiceDate`、`lastDraftedAt`、4欄、**`baseVersionId`**（版1は `null`）、**`correctionReason`**（版1は `null`）、**`rewriteOf`**（`recordId`・`voidedAt`。書き直しでなければ `null`） | 書き手が今の職員で、確定しておらず、破棄していない下書き。1つの記録に最大1件（5.2） |
| `otherDrafts` | `recordId`、`author` | 他の職員の、確定しておらず破棄していない下書き。中身・`revision`・試みの番号・時刻を返さない（今のまま） |

- **`attemptNumber` を返す**（16.14 の1）。破棄（6.5）の本文に要る値で、画面は操作した下書きのカードの値をそのまま送る（RC-2）。返さないと画面が試みの番号を推し量ることになり、6.5 の「本文で指した試みだけを破棄する」守りが画面の側で崩れる（試み1の破棄の送り直しが、別のタブで始めた試み2に当たる）。
- **`rewriteOf` は写した元の記録の `recordId` と、その取消の `voidedAt` だけ**（16.14 の3）。写した元の患者（ID・氏名）・取消の理由・中身は返さない（P1 の受付の画面に P1' の識別情報を出さない。RC-7、7.4 と同じ考え）。`voidedAt` は、画面を開き直したときも書き直しの下書き・画面X2 に「写した元の取消：日時」を出すため。`finalizedVersions` の `rewriteOf` も同じ形にそろえる。
- 取消した記録も `finalizedVersions` に含める。受付ごとの一覧から隠さないのは、この受付に何があったか（なぜ記録がないか）を医師が見るため。
- 取消した記録の行は、別の患者（P1）の診察の内容でありうる。P1' の受付を開いた医師が、それを P1' の記録として読まないよう、画面は**取消した記録の4欄を既定で畳み**、行の見出しに「取消（理由）」を出す。4欄は明示の操作で開く（PR #441 の臨床安全の推奨1、11節の (c)、16節の RC-5）。書き直した先（患者）は、この一覧に出さない（P1' の受付の画面に P1 の識別情報を出さないため。書き直した先は写した医師が 6.4 で知っている）。
- `author` の `StaffId` は、画面が［訂正する］［取消にする］を出すか決める表示の補助（16.4・16.5）。許可はサーバーが各手順で確かめる（6.1・6.3）。
- 今の M2.5 の決まり「各記録の最新の版だけ」はそのまま（古い版は 7.3）。

### 7.3 版の一覧と中身（権限 `record.history.read.view`。3.5）

| API | 応答 |
| --- | --- |
| `GET /api/records/{recordId}/versions?accessReason=` | `patientId`、`recordId`、`encounterId`、`recordType`、`author`、`voiding`（上と同じ。なければ `null`）、`rewriteOf`、`versions`（版の番号の大きい順）：`versionId`、`versionNumber`、`status`（`current`＝最新・`superseded`＝訂正済み・`voided`＝取消したときの版）、`supersededByVersionId`、`finalizedAt`、`finalizedBy`、`correctionReason`、`clinicalAt` |
| `GET /api/records/{recordId}/versions/{versionId}?accessReason=` | 上の1件の項目 + 4欄・`lastDraftedAt`・`patientDemographicsVersion`。確定した版の行をそのまま返す（REQ-324 の2の前半）。刷れる職員（医師）には、印刷の窓のための `patientDemographicsChanged`（確定の後に登録が変わった項目の符号）と、引用の `sameSpecimenUnlinkExists` も返す（#550 の D。`documents.md` 24節の3） |
| `POST /api/records/{recordId}/versions/{versionId}/prints` | 版の印刷（REQ-324 の3・5。医師だけ）。`documents.md` 7.4 |

- 状態は版の表と取消の表から読むたびに決める（列に持たない。ADR-0024）。取消した記録の古い版は `superseded` のまま、取消したときの版だけが `voided`。
- 判定の順は record-history.md 1節と同じ（認証 → 操作の権限 403 → 記録の取得 404（別の医療機関は存在しないのと同じ）→ 閲覧の記録と理由（`IPatientAccessAudit.OpenAsync`）→ 読む）。`versionId` が別の記録の版なら 404。
- 応答に `patientId` を持つので、画面は開いている患者と照らし、違えば出さない（record-history.md 5節の HZ-007 の試験と同じ形）。

### 7.4 過去の記録の一覧（record-history.md 2節。#424 の引き継ぎ）

- 条件 `includeVoided`（既定 `false`）を足す。`false` では取消した記録の行を返さない。`true` で返し、行に `voiding` を付ける（REQ-323 の2）。
- 行に `rewriteOf`（`recordId`。写した元の患者のIDは返さない。別の患者の識別情報を P1 の一覧に出さないため。写した元の中身は 7.3 で版を開く権限と閲覧の記録を通して読む）を足す。
- 行の `versionNumber` が2以上なら「訂正あり（第N版）」（REQ-302 の3）。古い版は、行の `recordId` から 7.3 を開く。
- 破棄した下書きは返さない（版1を破棄した記録は、どの条件でも出さない）。`otherDrafts` も同じ。

### 7.5 受付一覧（Reception。変更）

行に `recordsAllVoided`（`IEncounterRecordStateSource` の `HasVoidedRecord && !HasLiveRecord` で、状態が `examination_finished`・`awaiting_billing`）を足す。文言・見た目は画面の節。

## 8. 権限と監査

- 操作の権限は今の `PermissionTable` の行を使う（`record.physician.write`、#424 の `record.history.read`）。新しい行は足さない。書き手だけ（訂正・取消・書き直し）、下書きの書き手だけ（保存・確定・破棄）は手順の中で確かめ、拒否は拒否の記録に残す（`denied`）。
- 監査（`AuditAction` に足す。すべて `audit` の連鎖。患者IDは書いた行・読んだ行の患者から取る。理由・本文は入れない（REQ-704 の2）。対象の ID から辿れる）：

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `record.correction_started` | 記録の患者 | `clinical_record` | 6.1 |
| `record.finalized`（既存） | 同 | `record_version` | 訂正の確定も同じ符号（版の番号は対象の行から辿れる） |
| `record.voided` | 同 | `clinical_record` | 6.3 |
| `record.draft_discarded` | 同 | `clinical_record` | 6.5 |
| `record.draft_created`（既存） | 書き直し先の患者 | `clinical_record` | 6.4（書き直しも同じ符号） |
| `record.rewrite_source_copied` | **写す元の患者** | `clinical_record`（写す元） | 6.4。写す元の患者の記録が別の患者の下書きに写されたことを、写す元の患者の側からも辿れるように |
| `record.rewrite_sources_listed` | **返した候補の患者**（候補1件ごとに1行。0件なら患者なしの1行） | 候補の `clinical_record` | 7.1 の候補。候補は別の患者の氏名・生年月日・取消の理由を返すので、`docs/process/lessons.md` の「検索や一覧の監査を『検索した』だけにしない」に従い、返した患者を残す（PR #441 の臨床安全の推奨4・セキュリティの推奨4）。同じ診療日・今の職員の取消・最大20件に限られるので、行の数は小さい |
| 既存の `patient.viewed`・`patient.viewed_without_appointment` | 記録の患者 | `clinical_record`（版の一覧）・`record_version`（版の中身） | 7.3 |

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 書き手でない医師が訂正・取消・書き直す | 403 `not-record-author`。拒否の記録。何も書かない |
| 看護師・医事職員が訂正・取消・破棄 | 403（操作の権限） |
| 別の患者・受付の画面のまま訂正の作成・保存・確定・取消・破棄 | 409 `record-context-mismatch`。何も書かない |
| 2つのタブ・2人で同じ記録を訂正 | 2つ目の作成は 409 `open-draft-exists`。同じ下書きの確定の競合は 409 `draft-revision-conflict`・`draft-already-finalized` |
| 見ていた下書きが別のタブで確定・破棄され、別の下書き（次の版・次の試み）が始まった後の保存・確定（`revision` が偶然同じ場合を含む） | 409 `draft-already-finalized`・`draft-discarded`。本文の版・試みの下書きだけを対象にするので、新しい下書きは変わらない（6.2。#1183） |
| 画面で見ていた版より新しい版がある（別のタブで訂正した）のに、訂正・取消しようとした | 409 `version-not-latest`（最新の版の ID だけを返す） |
| 訂正の理由が空・全角の空白だけ | 400 `correction-reason-required`。DB の CHECK も拒む |
| 取消・破棄の理由が空 | 400。DB の CHECK も拒む |
| 取消した記録を訂正・取消 | 409 `record-voided`・`record-already-voided`。DB でも取消の後の版・下書きを拒む（5.4） |
| 訂正の途中の下書きがある記録を取消 | 409 `open-draft-exists`（破棄してから取消） |
| 確定していない記録を取消 | 409 `record-not-finalized`（破棄を使う） |
| 書き直しの写す元が取消していない・同じ患者 | 409 `rewrite-source-not-voided`・`rewrite-same-patient`。DB の外部キー・CHECK も拒む |
| 書き直しの写す元の診療日が、写す先の受付の診療日と違う（翌日以降に気づいた） | 409 `rewrite-service-date-mismatch`。何も書かない。その日付の記録を残す道は 15節の8（3.4.1） |
| 書き直し済みの取消をもう一度写す（同じ患者の別の受付、3人目の患者、2つのタブで同時） | 409 `rewrite-source-already-rewritten`。同時でも DB のトリガー（勧告ロック）が後の方を拒む。写した下書きを破棄した・写した記録を取消した後は、もう一度写せる（3.4.2） |
| 書き直しの記録を取消したものを写す元にする | 409 `rewrite-source-is-rewrite`（元の取消から写す） |
| 破棄を送り直したときに、別のタブで次の試みが始まっていた | 本文の版・試みの下書きを対象にするので、前の試みの破棄の 200 を返し、次の試みは破棄しない（6.5） |
| 別の医療機関の記録・版の ID | 404（存在しない ID と同じ本文） |
| 取消・破棄・訂正の作成の結果が分からない（503 `commit-outcome-unknown`） | 同じ本文で送り直す。取消・訂正の作成は `requestId`、破棄は本文の版・試みの状態で同じ結果を返す（ADR-0012） |
| 記録がすべて取消された送った後の受付を取り消そうとした | 409 `encounter-billing-submitted` |
| 生きている処方が残る受付を取り消そうとした | 409 `encounter-has-records`（処方の取消は REQ-405） |

## 10. 処方（#421、ADR-0036）との整合

1. 記録の確定の手順（prescriptions.md 6.5 の「処方の下書きがあれば 409 `open-prescription-drafts`」）は、訂正の確定でも同じ経路で通る。訂正できる記録は確定済みで、受付は `examination_finished` 以降なので、prescriptions.md 3.3 の不変条件（その状態で処方の下書きはない）により通常は 0件。1件あれば不変条件が崩れた印として 409 にする（prescriptions.md 6.5 の2つ目の点と同じ）。
2. 受付の取消（6.6）を `examination_finished` から許しても、prescriptions.md 3.3 の不変条件は崩れない（`cancelled` の受付には処方を作れない。prescriptions.md 6.2 の手順3）。取消の可否は `IEncounterRecordPresence` のすべての実装に聞くので、生きている処方があれば取り消せない。
3. `IEncounterRecordPresence` の Records の実装は「生きている記録」に変える（4.2）。Orders の実装が破棄した処方を数えるかは prescriptions.md 13節の10 で P-4 が決めるが、**記録と同じく数えない**ことを勧める（破棄した下書きのために受付を取り消せないと、HZ-108 の害が処方で残る）。
4. 記録の取消は、同じ受付の処方を取消さない（REQ-405 は後続）。P1' の受付に確定した処方が残っていれば、受付を取り消せず、その処方は P1' の写す元の候補に出続ける（prescriptions.md 13節の9 と同じ問題）。取消の応答の `encounterRecordsAllVoided` は記録だけを見る。REQ-323 の5（結び付いた処方・会計連携を知らせ、取消へ進める）は REQ-405 と BL-5 のチケットで作る（15節の1）。危険事象の案は 11節。
5. 書き直し（6.4）は記録の文章だけを写し、処方を写さない。P1 の処方は P1 の受付で新しく作る（別の患者の処方を写すことは、prescriptions.md 5.3 の外部キーが DB で拒む。この設計はそれを緩めない）。
6. 破棄の持ち方が処方（下書きの列、理由なし）と記録（追記だけの表、理由つき）で違う。記録は #422 の受入条件（理由つき、行を足す）と ADR-0024 の「破棄は行を足す」に従った。処方の主キー `(tenant_id, prescription_id, version_number)` も、訂正（REQ-405）の下書きを破棄した後に同じ版の訂正をやり直せない問題（3.3）を持つ。REQ-405 の設計で、この設計メモの 3.2・3.3 の形にそろえるかを決める（15節の4）。

## 11. 危険事象（hazards.md への書き入れの案）

実装の PR が、HZ-103・104・105・108・111 の「対策」「確かめている試験」「まだ確かめていないこと」に作った範囲を書き入れ、次を足す（番号は空いている HZ-113 以降。analyst か実装者が書く）。

| 案 | 起こりうること | 対策（この設計） |
| --- | --- | --- |
| 訂正の下書きを別の患者の画面で書く | 2つのタブで P1 と P1' を開き、P1' の記録の訂正の下書きに P1 の内容を書いて確定する | 6.0 の照合（409）、訂正の下書きの患者は記録の患者に複合の外部キーで縛られる。画面の帯の表示（画面の節） |
| 取消を書き直しと思い込む | 医師が P1' の記録を取消しただけで、P1 に書き直したと思い込む。P1 の記録が欠ける | 取消は書き直しを自動で行わない（REQ-323 の4）。取消の応答・画面で「正しい患者への書き直しはまだ」を示す（画面の節）。写す元の候補は「まだ書き直していない取消」だけ（書き直し済みを外す。6.4、3.4.2）。残り：診察の日のうちに書き直さなければ、候補から消え（同じ診療日だけ）、P1 のその日の記録は欠けたまま（下の「書き直しの診療日のずれ」） |
| 書き直しで、本当に別の患者の記録を写す | 写す元の候補から、P1' に正しく書かれた記録を誤って取消し、P1 に写す | 写せるのは自分が書き、自分が理由つきで取消した記録だけ（6.4、5.2 の外部キー）。候補に写す元の患者を出す。写したことは両方の患者の側の監査に残る |
| 取消した記録の受付に、処方・送信が残る | P1' の記録だけを取消し、P1' の処方・会計連携の送信が残る | 受付の取消は生きている処方があれば止まる（6.6）。送った後は送信の 409 と BL-5。処方の取消・知らせは REQ-405（15節の1）。画面（16.5・16.9）：取消の確かめ（画面C1）と取消の後の知らせに、この受付に残る処方の件数と「記録の取消では処方は取消されない」を出し、処方が残るときは「受付の取消を頼んでください」を出さず「処方が残るため、受付はまだ取り消せません」とする。受付一覧の操作の帯と画面R3 の 409 `encounter-has-records` の文も、記録だけでなく処方が残ることを示す。試験は 16.15.1 の「取消の後の知らせ」。残り：確定した処方を取消す操作は REQ-405 までなく、処方は P1' の処方の履歴と写す元の候補に残る（知らせで、次の受診で写さないよう読ませるだけ） |
| 書き直した記録の診療日が、実際の診察の日とずれる（PR #441 の臨床安全の (a)） | 翌日以降に誤りに気づいた医師が、今日の P1 の受付を作って書き直し、P1 の診察の所見・計画が今日の記録として確定する。来院していない日の受付と最終来院日、会計連携の来院が P1 に付く | 写す先は写す元と同じ診療日の受付だけ（6.4 の手順4の4、候補も同じ日だけ）。`clinical_at` は写す元の値を引き継ぎ、確定の条件（`clinical-at-outside-service-date`）が2つ目の守り（3.4.1）。残り：別の日に気づいたときは書き直せず、P1 のその日の記録が欠ける（15節の8）。医師が書き直しの下書きの `clinical_at` を打ち直すと2つ目の守りは越えられる |
| 1つの取消を重ねて写す・3人目の患者へ写す（PR #441 の臨床安全の (b)） | P1 に書き直した後、同じ取消がまだ候補に出て、P1 の別の受付や P3 の受付へもう一度写す。2つの受付で同時に写す | 1つの取消に生きている書き直しは1つ（3.4.2）。アプリ（409 `rewrite-source-already-rewritten`）と DB（5.4 の `clinical_record` のトリガー。写す元の記録の勧告ロック）。候補から書き直し済みを外す。書き直しの記録の取消は写す元にしない。残り：最初の1回を P3 に写す読み違いは止められない（候補と写す先の受付に患者を出す。写したことは両方の患者の監査に残り、P3 の記録を取消せば元の取消から写し直せる） |
| 受付ごとの一覧で、取消した別の患者の内容を読む（PR #441 の臨床安全の (c)） | P1' の受付を開いた医師が、取消した P1 の所見を P1' の記録として読む | 取消した記録の4欄を既定で畳み、見出しに取消と理由を出す（7.2、16節）。画面の試験で確かめる |
| 書き手が不在で、破棄・取消ができない（PR #441 の臨床安全の (d)） | 書き手の医師が退職・長期の休みで、誤った受付（P1'）の下書きを破棄できず、受付を取り消せない。来院していない患者に受付と最終来院日が残る（HZ-108 が閉じない） | #422 では書き手だけ（15節の3）。残る危険として書き、15節の3の見直す条件に、この場面を書く |
| 送った後に取消した受付で、レセコンの側に P1' の来院が残る（PR #441 の臨床安全の (e)。HZ-106・HZ-111 に結び付ける） | `awaiting_billing` の P1' の受付の記録を取消しても、レセコンには P1' の来院・会計の元が残る。別人の会計に診療が付く（HZ-106 の害） | 受付の取消は 409 `encounter-billing-submitted`、受付一覧の印（7.5）、`IEncounterRecordFacts.LastVoidedAt` による「送った後に変わった」（BL-5）。レセコンの側の取消は BL-5（#431）。HZ-106 の「まだ確かめていないこと」に、この経路を書く |
| 訂正済みの古い版を、最新の内容として読む | 段V1・画面H で古い版（第1版）を開いた医師が、訂正の前の値（誤記の HbA1c など）を今の記録として読み、次の判断に使う | 開いた版の中身の上に、版の番号と状態の帯（「第1版　訂正済み（第2版に置き換え）」）をいつも出す（最新の版も。16.3・16.8）。灰系で読むだけ。確かめは 16.15.2 の訂正の通し、16.15.3 の3 |
| 訂正の下書きで、開いた元の版を入力欄と読み違える | 訂正の下書きのカードで［元の版（第N版）を見る］を開いた医師が、元の版の文を直したつもりで入力欄を直さず（または逆に）確定する | 元の版は既定で閉じ、開いたときだけ灰系・読むだけで、入力欄と形を変えて出す（16.4）。画面X2 に「第1版 → 第2版」と変えた欄の印を出す。確かめは 16.15.3 の1 |
| 記録がすべて取消された「診察終了」の受付を会計へ送る | 医事職員が「診察終了」を見て送る | 送信は 409 `no-finalized-record`（取消を数えない。4.2）。受付一覧の印（7.5） |

## 12. どう確かめるか

### 12.1 自動の試験（実 DB。`tests/Zero.Api.Tests/Records/`。名前は受入条件が分かるように）

- REQ-321：訂正の作成で版の番号が1大きい下書き → 確定で最新、古い版の行が書き換わらない（行の全列を前後で比べる）、`supersededByVersionId`。理由が NULL・空・半角の空白・全角の空白・改行だけで 400、同じ行を実行用の接続で直接 INSERT して CHECK が拒む。書き手でない医師の作成・保存・確定が 403 で、版・下書き・監査の業務の行が増えない（拒否の記録だけ）。2つの作成を同時に送ると 201 と 409。破棄の後にもう一度訂正できる（試み2）。破棄していない試みがあるときに試み2の行を直接 INSERT すると外部キーが拒む。一つ前でない版を指す版の行を直接 INSERT すると拒む。
- 照合：訂正の作成・保存・確定・取消・破棄に、別の患者・別の受付を本文に入れて 409、何も書かれない（`NFR027_…` と同じ形）。
- REQ-323：取消で取消の行ができ、版の中身が変わらない。理由が空・全角の空白で 400 と CHECK。書き手でない医師が 403。取消の後の訂正の作成・確定が 409、取消の後に版・下書きの行を直接 INSERT するとトリガーが拒む。書き直し：別の患者の受付で写した下書きができ、写した元が残る。同じ患者の受付へは 409、取消していない記録は 409、他の医師の取消した記録は 403。直接 INSERT で同じ患者・取消していない元を拒む。
- 破棄：破棄の行ができ、下書きの行が変わらない。破棄の後の保存・確定が 409、直接 UPDATE はトリガーが拒む。確定した下書きの破棄の行を直接 INSERT するとトリガーが拒む。`finalized_version_id` の書き換えをトリガーが拒む。
- 受付ごとの一覧（7.2）と書き直しの候補（7.1）の形：試み1を破棄して試み2を始めると、`myDrafts` の行が試み2だけで `attemptNumber` が 2。その値で破棄でき、試み1を指す破棄の送り直しは 200 で試み2が残る（6.5）。書き直しの下書きと確定した書き直しの `rewriteOf` が `recordId`・`voidedAt` だけで、写した元の患者の ID・氏名が応答の本文のどこにも出ない。候補の応答の先頭の `encounterId`・`patientId` がパスの受付とその患者。
- H1（受付の状態）：下書きだけの受付は破棄の後に取り消せる（HZ-105・108）。記録がすべて取消された `examination_finished` の受付は状態が変わらず、受付一覧に印が出て、送信が 409 `no-finalized-record`、取消ができ、予約から作った受付なら予約が `booked` に戻る。`awaiting_billing` は 409 `encounter-billing-submitted`。生きている記録が1件でも残れば 409 `encounter-has-records`。
- H1（会計連携）：送信の後に訂正・取消すると、`IEncounterRecordFacts` の `LastChangedAt` が台帳の送信の `requested_at` より後になる（BillingLink の試験の中で、口の値と台帳の行を比べる）。取消した記録が `FinalizedPhysicianRecordCount` に数えられない。
- 版の閲覧：版の一覧の状態（`current`・`superseded`・`voided`）、どの版も確定した時点の中身、閲覧の記録が残る、別の医療機関の記録が 404、別の記録の版の ID が 404、看護師が読めて医事職員が 403。過去の記録の一覧で取消が既定で出ず、`includeVoided=true` で印つきで出る。
- 書き手の DB の守り（PR #441 のセキュリティの必須2）：実行用の接続から、記録の書き手でない `author` の訂正の下書き、`author = finalized_by` が書き手でない版、取消した記録の書き手でない `author` の書き直しの記録を直接 INSERT すると、外部キーが拒む。
- 同時に走ったとき（PR #441 のセキュリティの必須1。受付のロックを取らない2つの実行用の接続で、トランザクションを開いたまま交互に流す）：(1) 取消の INSERT（未コミット）→ 版2の INSERT → 取消のコミット：版2の INSERT は待ってから `ZR002` で拒まれる。(2) 版2の INSERT（未コミット）→ 取消の INSERT → 版2のコミット：取消の INSERT は待ってから「最新の版でない」で拒まれる。(3) 下書きの INSERT と取消を同じ2つの順で流し、片方が拒まれる。取消の行の `voided_version_number` が最新でない INSERT は、同時でなくても拒まれる。
- 書き直しの回数（PR #441 の臨床安全の必須2）：P1 に書き直して確定した後、同じ取消を P1 の別の受付・P3 の受付へ写すと 409 `rewrite-source-already-rewritten` で何も書かれず、候補の一覧からその取消が消えている。写した下書きを破棄した後、写した記録を取消した後は、もう一度写せて候補にも戻る。書き直しの記録の取消は候補に出ず、写すと 409 `rewrite-source-is-rewrite`。2つの受付から同じ取消を同時に写すと 201 が1つと 409 が1つ。アプリの確かめを通さず、実行用の接続で同じ取消を指す2つ目の生きている記録を直接 INSERT するとトリガーが拒み、2つの接続で同時に INSERT すると片方が拒まれる。
- 書き直しの診療日（PR #441 の臨床安全の必須1）：書き直しの下書きの `clinical_at` が写す元の取消した版の値と同じ。写す元と別の診療日の受付への書き直しが 409 `rewrite-service-date-mismatch` で何も書かれず、候補にも出ない（試験の時計で受付の日を変える）。
- 破棄の対象（PR #441 の臨床安全の推奨2）：試み1を破棄し、試み2を作った後に、試み1の破棄を同じ本文で送り直すと 200 で、試み2が破棄されていない。
- 候補の監査：候補を2件返すと、`record.rewrite_sources_listed` がその2人の患者IDで残る。
- 権限の一覧の試験：新しい2つの表が `finalized` で、`zero_app` が UPDATE・DELETE・TRUNCATE できない、起動時の確かめに載る。新しい2つの表に行単位のセキュリティ（FORCE とポリシー）がある。理由の CHECK が、除く前の長さが 500 文字を超える理由（1文字の後に空白を続けたもの）を拒む。
- 順番を変えても成り立つか（`design-and-verification.md` 3.5）：P1・P1'（同じ読み）の受付を開き、操作（作成、保存、確定、訂正の作成・保存・確定、取消、破棄、書き直し、受付の取消、相手の受付の ID で送る）を `System.Random(422)` で並べた列を流し、毎回「確定した版の行が変わらない」「取消した記録に版・下書きが増えない」「1つの記録・版に生きている下書きは1つ以下」「取り消した受付に生きている記録がない」「P1' の行が増えるのは P1' を指した操作だけ（書き直しの写す元の読みを除く）」を確かめる。落ちたら種と操作の列を出す。
- わざと壊す確かめ（PR の「確かめたこと」に書く）：版の理由の CHECK を今の `btrim` に戻す → 全角の空白の試験が落ちる。取消の後の版を拒むトリガーを外す → 直接 INSERT の試験が落ちる。トリガーの勧告ロックを外す → 同時の試験が落ちる。書き直しのトリガーを外す → 2つ目の書き直しの直接 INSERT の試験が落ちる。下書き・版の外部キーから `author` を外す → 書き手でない行の直接 INSERT の試験が落ちる。書き直しの候補の同じ診療日の絞り込みを外す → 診療日の試験が落ちる。訂正の作成の照合を外す → 照合の試験が落ちる。`IEncounterRecordPresence` で取消を数える → 受付の取消の試験が落ちる。

### 12.2 本物のブラウザの通し試験（`web/e2e/`、1366×768）

同じ読みの P1・P1' の受付を作る。P1' の受付に医師が記録を書いて確定する。P1' の記録を理由つきで取消す。P1' の受付の記録の一覧で、取消した記録の4欄が既定で畳まれていることを確かめる。同じ日に P1 の受付を開き、写す元の候補から取消した記録を選んで書き直し、確かめて確定する。確定の後、P1 の別の受付・別の患者の受付の候補にその取消が出ないことを確かめる。P1' の過去の記録で取消が既定で出ず「取消を表示」で印・職員・日時・理由が出ること、P1 の記録に写した元が出ること、P1' の受付が受付一覧で印つきになり、取り消せることを確かめる。訂正の通し（訂正 → 古い版を開く）と破棄の通し、操作する要素の文字は 16.15.2・16.12。

### 12.3 実装の後に動かして確かめること

- 架空のデータの入った DB に移行を当て、既存の版・下書きの行が変わらないこと、新しい CHECK・主キー・外部キーに違反しないこと（版の表の行を移行の前後で比べる）。空の DB にも当てる。
- API を実際に呼ぶ：上の 9節の各行。応答とログに理由・本文・患者の氏名が出ないこと。

## 13. 書き出し・取り込み（#274 の範囲）

#422 の中で足す。理由：取消の行を書き出さないと、取り込んだ先で取消した記録が生きた記録として戻る（取り違えた患者の記録が正しい記録に見える）。下書きの表の列も変わるので、書き出しの形はどのみち変える。

- `records.record_voiding`・`records.record_draft_discard` を書き出す（tenant-export.md 4.2 の表に足す）。下書き・版・記録の項目に新しい列を足す。
- 取り込みは、DB の CHECK・外部キー・トリガー（5.4）で守られる。取り込みの順は、版 → 取消、下書き → 破棄 → 次の試みの下書き、取消 → 書き直しの記録（外部キーの向き）。取消の後の版・下書きのように行の順でトリガーに当たる組は、元の DB で起きない形なので、取り込みが止まってよい。
- 時点の職種の確かめ（tenant-export.md 3.3）に、取消・破棄・訂正の作成の時点で医師であること、取消・破棄の職員が書き手であること（DB の CHECK が守る）を足す。

## 14. 他の設計メモの変える箇所

この PR では、各設計メモに「#422 で変えた。`record-corrections.md` の何節」とだけ書き足す。本文の書き換えは実装の PR が行う。

| 設計メモ | 箇所 | 変えること |
| --- | --- | --- |
| `visit-flow.md` | 6.1 の受付の取消の行、6.4 | 6.6 の表 |
| `visit-flow.md` | 4.1 の口の一覧 | `IEncounterRecordStateSource` |
| `visit-flow.md` | 4.2 の `IEncounterRecordFacts` | 4.2 の型 |
| `visit-flow.md` | 5.2 の表 | 5.2・5.3 |
| `visit-flow.md` | 10.3、13節の3 | この設計メモへの参照 |
| `appointments.md` | 5節の出来事の CHECK、6.4 の手順3、`fulfilled` が終わりの状態であること | 6.6（`fulfilled` → `booked`） |
| `record-history.md` | 2節の行、4節の #422 | 7.4。`includeVoided`（既定 `false`）は、**取消の API と同じ実装の PR で**入れる（取消だけが先に入ると、P1' の時系列に取消した P1 の内容が普通の記録として出るため。PR #441 の臨床安全の推奨6。#422 の実装の受入条件に入れる） |
| `tenant-export.md` | 4.2・3.3 | 13節 |

## 15. 未決事項

1. REQ-323 の5（取消した記録に結び付いた処方・会計連携を知らせ、その取消へ進める）：処方の取消（REQ-405）と BL-5（#431）のチケットで作る。それまでは、受付の取消が生きている処方で止まること（6.6）と、送った後の受付の 409 で止める。
2. 同じ患者の別の受付への書き直し：#422 では拒む（3.4）。架空の流れで、同じ日の2つの診療科の受付を取り違える場面が繰り返し出たら、写す先を「別の患者か、同じ患者の別の受付」に広げるかを決める（DB の CHECK を `rewrite_of_encounter_id <> encounter_id` を含む形に変える）。
3. 訂正・取消・破棄を医療機関が許した職員に広げる設定（REQ-321 の5・REQ-323 の6）：まず書き手だけ（#422 の【推測】）。広げるときは、`CHECK (voided_by = author)`・`CHECK (discarded_by = author)`・版の `CHECK (finalized_by = author)`、下書き・版・書き直しの書き手の外部キー（5.2）を代行入力（10.4）と一緒に置き換える。見直す条件：書き手の医師が不在（退職・長期の休み）で、誤った受付の下書きを破棄できず受付を取り消せない場面（HZ-108 が閉じない。11節の (d)）。本番の前に、少なくとも破棄と取消を医療機関が許した医師に広げるかを決める（架空のデータでの試作では医師の不在が起きないため、#422 では作らない）。もう1つの見直す条件（#548。`record-addenda.md` 12節の1）：元の記録に他の医師の生きている追記があると元を取消せない（6.3 の5の2）ので、追記の書き手が不在だと、元の記録の取消も閉じない。
4. 処方の破棄・訂正の下書きのやり直しの形を記録にそろえるか（10節の6）：REQ-405 の設計で決める。
5. 受付なしの記録（`record_context = 'no_encounter'`、M3）の取消・訂正のロック：今は受付の行をロックして1件ずつにしている。受付のない記録では受付の行がない。取消と版・下書きの追加、書き直しの作成は、記録ごとの勧告ロック（5.4）で1件ずつになるので、そのチケットでは、受付の行の代わりにこの勧告ロックで足りるか（記録の作成と冪等キーの確かめを含めて）を決める。
6. 破棄した下書きの中身を誰が読めるか：#422 では、破棄した下書きは一覧・時系列に出さない（監査で辿れるだけ）。開示の求めで要るかは REQ-324 の5（出力）と一緒に決める。
7. FHIR への変換（ADR-0003）：取消した記録は Composition の `status = entered-in-error`、訂正済みの版は来歴（`relatesTo` の `replaces`）に当てる見込み。往復変換のチケット（#307）で確かめる。
8. 別の日に気づいた書き直し（3.4.1）：#422 では拒む。P1 のその日の記録を正しい日付で残す道は、受付なしの記録（5）のチケットで、写す元の `clinical_at` を引き継いで作る形を決める。来院していない日の受付を作る道は作らない。

## 16. 画面と操作の流れ

- 書く担当：画面設計担当（`ux-designer`）。確かめる担当：`architect`（7節の API との整合。16.14 の問い）、`clinical-safety-reviewer`（患者・記録の取り違え、状態の見分け、確かめの重さ）
- 従う決まり：`docs/specs/ui-guidelines.md`（以下 `UI-x-y`）、`docs/specs/visit-flow.md` 14節（受付一覧＝画面R1、受付の取消＝画面R3、診察画面＝画面X、確定の確かめ＝画面X2）、`docs/specs/record-history.md`（過去の記録＝画面H）、`docs/specs/prescriptions-ui.md`（同じ形の先例。PU-1〜7）
- **API とデータの形の正本は 5〜9節**。この節は画面の側だけを決める。画面が要るのに 7節で受けていないものは 16.14 に並べる。
- 決めるのは**約束を作る部分**だけ：どの患者・どの記録・どの版への操作かを決める・見せる仕組み（16.2）、状態の見せ方（16.3）、訂正・取消・破棄・書き直しの操作と確かめの重さ（16.4〜16.7）、409 と読み直しの流れ（16.9）。並び・余白・欄の幅は開発担当の試作に任せ、画面の確認で直す（`design-and-verification.md` 2.1）。
- ボタン・見出し・ラベルの文字（16.12 の表）は、画面の自動の試験と通し試験（12.2）が要素を探す手がかりにするので、実装で変えるときはこの節も直す。

### 16.1 利用場面・画面の大きさ・画面の一覧

利用場面は 1節の表のとおり。画面の側から次のように読む。

| 場面 | 誰が | 端末・状況 | 回数 |
| --- | --- | --- | --- |
| 確定した記録の打ち間違い・数値の誤記を直す（訂正） | 医師（書き手） | 診察室のPC。診察の直後か、次の患者の合間。急いでいることが多い | 1日に数件【推測：P-01、P-07】 |
| 別の患者（P1'）の受付に書いて確定した記録を取消し、正しい患者（P1）に書き直す | 医師（書き手） | 同上。気づくのは確定の直後か、医事職員・看護師に言われたとき。P1 は会計を待っているか帰った後 | まれ（月に数件）【推測】 |
| 要らなくなった下書きを捨てる（破棄） | 医師（書き手） | 同上 | まれ【推測】 |
| 古い版・取消した記録を読む | 医師・看護師・管理栄養士 | 各自の席。過去の記録（画面H）から。監査・開示の求めのとき | まれ【推測】 |
| 記録がすべて取消された受付に気づき、取り消す | 医事職員 | 受付・会計の席。受付一覧（画面R1）で | まれ【推測】 |

- 画面の大きさ：1366×768 を最小、1920×1080 を主にする（P-03）。本体は約 1160×570（`visit-flow.md` 14.1）。
- キーボードだけで、訂正（16.4）・取消と書き直し（16.5・16.7）を最後まで通せる（P-04、UI-7-1）。
- 画面は新しく作らず、今の画面に足す。新しいのは重なる画面（ダイアログ）3つと、画面の中の段2つ。

| 記号 | 画面 | 種類 | 主な API（7節） |
| --- | --- | --- | --- |
| 画面X（変える） | 診察画面。「この受付の確定した記録」のカードに、状態のラベル・［訂正する］・［取消にする］・［古い版を見る］を足す。訂正の下書きのカード、書き直しの入口を足す | 業務画面 | 7.1・7.2 |
| 画面X2（変える） | 記録の確定の確かめ。訂正の確定・書き直しの確定のときの行を足す | ダイアログ | `POST /api/records/{id}/finalize` |
| 画面C1（新しい） | 取消の確かめ（重い） | ダイアログ | `POST /api/records/{id}/void` |
| 画面D1（新しい） | 下書きの破棄の確かめ（中くらい・理由つき） | ダイアログ | `POST /api/records/{id}/discard` |
| 段W1（新しい） | 書き直しの写す元を選ぶ | 画面X の中の段 | `GET /api/records/rewrite-sources`、`POST /api/encounters/{id}/records`（`rewriteOfRecordId`） |
| 段V1（新しい） | 版の一覧と、1つの版の中身 | 画面X・画面H の、記録のカードの下に開く段 | 7.3 |
| 画面H（変える） | 過去の記録。「取消を表示」、行の状態のラベル、［古い版を見る］ | 業務画面 | 7.4 |
| 画面R1・R3（変える） | 受付一覧の「記録はすべて取消」の印、受付の取消の条件 | 業務画面・ダイアログ | 7.5、6.6 |

```
画面X（P1' の受付）─ 記録のカードの［取消にする］──▶ 画面C1 ─［取消にする］──▶ 画面X（カードは「取消」で畳む。16.5 の知らせ）
                                                                                   └─［受付一覧に戻る］──▶ 画面R1
画面R1 ─ P1 の受付の行 ─［診察画面を開く］──▶ 画面X（P1 の受付）─［取消した記録を写して書き直す］──▶ 段W1 ─［この記録を写す］
        ──▶ 画面X（書き直しの下書き）─［内容を確かめて確定する］──▶ 画面X2 ─［確定する］──▶ 画面X
画面X ─ 記録のカードの［訂正する］──▶ 画面X（訂正の下書きのカード）─［内容を確かめて訂正を確定する］──▶ 画面X2（訂正）
画面X ─ 下書きのカードの［下書きを破棄する］──▶ 画面D1 ─［破棄する］──▶ 画面X
画面X・画面H ─［古い版を見る］──▶ 段V1 ─［この版を開く］──▶ 段V1（版の中身）
画面R1 ─「記録はすべて取消」の行 ─［受付を取り消す］──▶ 画面R3
```

### 16.2 どの患者・どの記録・どの版への操作かを決める・見せる仕組み

取り違えは、「別の患者の画面のまま操作する」「見ていない版を訂正・取消する」「取消した別の患者の内容をこの患者の記録として読む」「書き直しの写す元・写す先を取り違える」「遅れて届いた別の患者の応答が出る」の5つの道で起きる。最後の守りはサーバーの照合（6.0、7.3）とDBの制約で、画面の守りはその前で気づかせるためのもの（UI-3-7）。

| 番号 | 約束 | 防ぐ誤り |
| --- | --- | --- |
| RC-1 | 訂正の作成・保存・確定・取消・破棄・書き直しの要求に入れる `patientId`・`encounterId` は、画面X が開いた受付の値だけ（画面X の既存の値をそのまま使う）。帯2の表示・別のタブ・入力から取らない | 帯2を別の患者に替えた後、前の受付の画面から送る |
| RC-2 | `baseVersionId`（訂正の作成）・`versionId`（取消）は、**操作したカードに出ている版**の ID。`versionNumber`・`attemptNumber`・`expectedRevision`（保存・確定・破棄。保存・確定は #1183 から）は、**操作した下書きのカードに出ている下書き**の値（確定・破棄は、確かめの窓を開いたときの値）。画面が「最新の版」「最新の試み」を推し量って入れ直さない（サーバーが 409 `version-not-latest` で止め、画面は読み直して見せ直す。16.10） | 別のタブで訂正した後の、見ていない版を訂正・取消する。送り直しで別の試みを破棄する（6.5）。見ていない下書きを確定・上書きする（HZ-104） |
| RC-3 | 記録の一覧（`GET /api/encounters/{id}/records`）・書き直しの候補・版の一覧と中身の読みは、頼んだときの「開いた回」の印と `encounterId`（版は `recordId`）を持たせ、今と違えば捨てる。応答の先頭の `patientId`（版の一覧・中身は 7.3、一覧は既存、候補は 7.1）が開いている患者と違えば表示に使わず、「読み込めませんでした」にする | 前の患者の遅れた応答で、版・候補・取消したカードが別の患者のものに入れ替わる（HZ-007。lessons の「開いた回」） |
| RC-4 | 確かめの画面（画面X2・C1・D1）と段W1 の見出しに、対象の患者（患者ID・氏名・カナ・生年月日と年齢・性別）と受付を出す。記録の番号と版の番号（「記録1　第2版」）も出す（UI-5-1） | 別のタブ・別の患者・別の記録を訂正・取消する |
| RC-5 | **取消した記録の4欄は既定で畳む**（画面X・画面H の両方）。見出しに「取消」と取消した職員・日時・理由を出し、［取消した内容を開く］で開く。開いた中身の上に帯「取消した記録です。有効な記録ではありません（理由：…）」を出し、背景を灰系にする（打ち消し線は使わない。ui-guidelines 4節）。開いた状態は覚えない（画面を開き直すと畳む） | P1' の受付・時系列を開いた医師が、取消した P1 の所見を P1' の記録として読む（11節の (c)、7.2） |
| RC-6 | 書き直しの段W1 では、**写す先**（この受付の患者）と**写す元**（取消した記録の患者）を、見出しの語を変えて別の行に出す（「書き直す先（この受付）」「写す元の患者（取消した記録の患者）」）。写す元の患者を、帯2と同じ大きさ・同じ並びにしない（帯2の患者と読み違えないよう、表の行の中の文字にする） | 写す元の患者を開いている患者と読む。写す先を取り違える（11節の「書き直しで、本当に別の患者の記録を写す」） |
| RC-7 | 写した後の画面（書き直しの下書きのカード・画面X2）には、写す元の患者の識別情報を出さない。出すのは「取消した記録から写した文章」と、写す元の取消の日時だけ（7.2・7.4 と同じ考え）。写す元の患者を見て確かめるのは段W1 の1回 | P1 の画面に P1' の氏名が残り、どちらの患者の画面か迷う |
| RC-8 | 409 `record-context-mismatch` を受けたら、その記録・下書きのカードを読むだけにし（入力は残し、選択・コピーはできる）、自動の保存を止め、「この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください」と出す。患者を推し量って送り直す操作は置かない（`visit-flow.md` 14.6 と同じ） | 合わない状態のまま入力を続け、送り直しで別の患者に入る |

### 16.3 状態の見せ方（ui-guidelines 4節の当てはめ）

ラベルは ui-guidelines 4節の表の文字をそのまま使う（UI-4-1・4-2）。新しいのは「書き直し」と「記録はすべて取消」（16.13 で 4節に足すことを書く）。

| どこ | 状態 | ラベルの文字 | 形 |
| --- | --- | --- | --- |
| 記録のカード（画面X）・行（画面H） | 版1の確定 | 「確定（第1版。確定：架空 一郎 2026/12/08 10:40）」 | 実線の枠 |
| 同 | 訂正した記録（最新の版が第2版以降） | 「訂正あり（第2版。確定：…）」と［古い版を見る］ | 実線の枠。ラベルの横に操作 |
| 同 | 取消 | 「取消（取消：架空 一郎 2026/12/08 10:20　理由：…）」と［取消した内容を開く］ | 灰系の背景。既定で畳む（RC-5） |
| 同 | 書き直しの記録（確定） | 上の確定・訂正ありのラベルに「書き直し（取消した記録から写した）」を添える | 確定と同じ |
| 下書きのカード（画面X） | 版1の下書き | 「下書き（最後に保存 10:31）」（今のまま） | 破線の枠・黄系の淡い背景 |
| 同 | 訂正の下書き | 「訂正の下書き（第2版。元：第1版）（最後に保存 10:31）」 | 下書きと同じ |
| 同 | 書き直しの下書き | 「下書き・書き直し（取消した記録から写した。写した元の取消：2026/12/08 10:20）」 | 下書きと同じ |
| 段V1 の版の一覧 | `current`／`superseded`／`voided` | 「最新」（第2版以降は「最新（訂正あり）」）／「訂正済み（第N版に置き換え）」／「取消（この版のときに取消）」 | 訂正済み・取消は灰系の背景と本文の上の帯。打ち消し線は使わない |
| 画面X の見出しの「記録：」 | この受付の医師の記録がすべて取消 | 「記録：すべて取消（この受付に有効な記録はありません）」 | 文字だけ |
| 画面R1 の状態の列 | 記録がすべて取消された受付（`recordsAllVoided`） | 状態の文字（「診察終了」「会計待ち」）の下に「要対応：記録はすべて取消」 | 注意の枠（赤は使わない。UI-8-4） |

- 古い版を最新と読まないよう、段V1 で開いた版の中身の上には、いつも版の番号と状態の帯（「第1版　訂正済み（第2版に置き換え）」）を出す。最新の版を開いたときも「第2版　最新」と出す（帯のない版の中身を作らない）。
- 状態は、読んだ応答の値（`versions[].status`、`voiding`、`versionNumber`）から出し、画面で推し量らない（7.3 の「読むたびに決める」）。

### 16.4 訂正（REQ-321。画面X のカードと画面X2）

**入口**：画面X の「この受付の確定した記録」のカードに［訂正する］を置く。出す条件（表示の補助。許可はサーバー）：記録の書き手が今の利用者で、取消しておらず、その記録に訂正の下書きがない。書き手でない医師には出さない（押して 403 になる操作を見せない）。

```
+------------------------------------------------------------------------------------------------------+
| この受付の確定した記録                                                                                  |
| 記録1  確定（第1版。確定：架空 一郎 2026/12/08 10:40）  診療の日時 2026/12/08 09:10                         |
|   S（患者の訴え） … O … A … P …（今のまま全文）                                                          |
|   [訂正する]  [古い版を見る]（第2版以降だけ）            （間を空ける）                  [取消にする]     |
+------------------------------------------------------------------------------------------------------+
```

- ［訂正する］を押したら：`POST /api/records/{id}/corrections`（`baseVersionId` はこのカードの版。RC-2）。確かめの画面は出さない（下書きを作るだけで軽い。UI-5-8）。`requestId` は押すたびに作り、送る間は押せなくする。
- 作れたら、そのカードを**訂正の下書きのカード**に替える（別の場所に新しいカードを作らない。どの記録の訂正かを位置で取り違えないため）。最初のフォーカスは S の欄。

```
+------------------------------------------------------------------------------------------------------+
| 記録1  訂正の下書き（第2版。元：第1版）  最後に保存 10:51                                                  |  ← 破線の枠・黄系の淡い背景
|   S（患者の訴え） [                         ] | O（変更あり） [                                         ] |
|   A（評価）       [                         ] | P（計画）     [                                         ] |
|   訂正の理由*（500文字まで） [__________________________________________]                                |
|     訂正を確定するには理由が要ります（何を、なぜ直したか）                                                     |
|   [元の版（第1版）を見る]                                                                                |
|   [下書きを保存する] 保存しました（10:51）  [下書きを破棄する]   （間を空ける）  [内容を確かめて訂正を確定する] |
+------------------------------------------------------------------------------------------------------+
```

- **元の版との区別**：
  - 4欄は訂正の下書き（黄系の淡い背景・破線）。元の版は、［元の版（第1版）を見る］で、カードの下に読むだけで開く。開いた所の上に「元の版（第1版。確定：架空 一郎 2026/12/08 10:40）。訂正を確定すると「訂正済み」になります」と出し、背景を灰系にする（入力欄と同じ見た目にしない）。既定では閉じる（1366×768 で、入力の4欄と元の4欄が同時に並ぶと、どちらに打っているか迷うため）。
  - 欄の名前の横に、元の版と文字が違う欄だけ「（変更あり）」を出す（画面で元の版の文字と比べるだけ。内容の判定ではない）。変更のない訂正（4欄がすべて元と同じ）は止めない（理由だけを直す場合がありうる。サーバーも止めない）が、画面X2 に「4欄は元の版と同じです」と出す。
  - 元の版の中身は、記録の一覧（7.2）の、このカードの版の中身を使う（読み直さない。読み直すと `patient.viewed` が増えるため。訂正の作成で写された中身と同じ版）。
- **訂正の理由の欄**（REQ-321 の3、UI-5-7、UI-6-4）：欄の下に、入れる前から「訂正を確定するには理由が要ります（何を、なぜ直したか）」と書く。空・空白だけ（全角の空白を含む）の間は［内容を確かめて訂正を確定する］を押せなくし、ボタンの近くに「訂正の理由が空のため、確定できません」と出す。理由は下書きの一部として自動の保存で送る（`correctionReason`。6.2）。500文字の9割を超えたら「あと N 文字」。
- **保存**：版1の下書きと同じ（自動の保存、［下書きを保存する］、保存の状態の文字。`visit-flow.md` 14.6、UI-4-7）。要求は `PUT /api/records/{id}/draft`。
- **画面X2（訂正）**：見出しを「訂正を確定する」、実行のボタンを［訂正を確定する］にする（UI-5-3）。今の画面X2 の行（患者・受付・診療の日時・4欄の全文）に次を足す。
  - 「記録1　第1版 → 第2版（第1版は「訂正済み」として残り、書き換えられません）」
  - 「訂正の理由：…（全文）」。4欄と同じスクロールする区画の先頭に置く（500文字まであり、区画の外に置くと低い画面で操作のボタンが窓の外に出る。V-07。PR #999）
  - 4欄のうち「（変更あり）」の欄に同じ印。4欄が元と同じなら「4欄は元の版と同じです」。
  - 受付の状態の行は「受付の状態は変わりません」（訂正の確定は受付を進めない。6.2）。
  - 開くまでの保存・`expectedRevision` の結び付け、最初のフォーカス、Enter で確定しないこと、結果が分からないときの扱いは、今の画面X2（`visit-flow.md` 14.7）のまま。
- **確定できたとき**：カードを「記録1　訂正あり（第2版。確定：…）」にして読むだけにし、「訂正を確定しました（10:55）。第1版は［古い版を見る］で読めます」を残す。フォーカスはそのカードの見出し。
- **やめるとき**：［下書きを破棄する］（16.6）。破棄すると、カードは元の確定した版の表示に戻る。

### 16.5 取消（REQ-323 の1〜3・6。画面X のカードと画面C1）

**入口**：記録のカードの［取消にする］。［訂正する］から間を空けて右に置き、形を変える（UI-2-6）。出す条件：書き手が今の利用者で、取消しておらず、訂正の下書きがない（訂正の下書きがあるときは、カードの［取消にする］の場所に「訂正の下書きがあるため取消できません。取消すには、先に訂正の下書きを破棄してください」と出す。409 `open-draft-exists` の前に気づかせる）。

```
+----------------------------------------------------------------------------------------------+
| 記録を取消にする                                                                                  |
| 患者ID 0001235  架空 太朗（カクウ タロウ）1980/01/02（満46歳）  男                                   |
| 本日 09:05 受付　内科　担当 架空 一郎　受付の状態：診察終了                                          |
| 記録1　第1版（確定：架空 一郎 2026/12/08 10:40）　診療の日時 2026/12/08 09:10                         |
| ------------------------------------------------------------------------------------------ |
| S … O … A … P …（取消す版の全文。読むだけ。ここから次の線までが、送る区画）                           |
| 取消した記録は消えません。「取消」の印と理由をつけて残り、元に戻せません。                                   |
| （この受付に処方が残っているとき）この受付の処方（確定 1件）は、記録を取消しても取消されません。              |
| 書き直せるのは、同じ日（2026/12/08）の受付だけです。別の日の受付には書き直せません。                        |
| ------------------------------------------------------------------------------------------ |
| 取消は元に戻せません。処方 1件・検査の指示 1件・依頼 1件は、取消されずに残ります。                          |
|   （ここから下は、送る区画の外。いつも見える）                                                          |
| 取消は、正しい患者への書き直しではありません。別の患者の記録なら、取消の後に、正しい患者の同じ日の受付を     |
|   開き、［取消した記録を写して書き直す］を押してください。                                              |
| 取消の理由*（500文字まで） [______________________________________________]                       |
|   理由を入れると［取消にする］を押せます                                                              |
|                                   [やめる]   （間を空ける）   [取消にする]                          |
+----------------------------------------------------------------------------------------------+
```

- 重い操作（ui-guidelines 5節の「取消」）。対象の患者・受付・記録と版の番号・取消す版の全文を出す（UI-5-1、RC-4）。値は画面X が読んだ受付と記録の一覧から出す。
- **送る区画と、区画の外に留めるもの**（#821。PR #1593 の臨床安全の必須 M2・M3）：取消す版の全文を区画の先頭に置く。同じ受付に記録が2件あるとき、隣のカードの［取消にする］を押しても、中身の先頭（S の文）を見て気づけるようにするため（取消は元に戻せない）。区画の外（理由の欄のすぐ上）には、次の2つの文を、全部留める。記録の長さによらず、送った先に隠れない（HZ-118）。
  - 「取消は元に戻せません。」と、取消されずに残るものの件数を1行で。件数は、処方（確定と下書きの合計）・検査の指示（確定）・依頼（栄養指導の依頼。確定）の順に「処方 N件・検査の指示 N件・依頼 N件は、取消されずに残ります。」と書く。0件のものは書かない。読み込み中・読めなかったものは「検査の指示が残っているかは、確かめられませんでした。」と書く（読めないことを0件に見せない。UI-6-10）。
  - 「取消は、正しい患者への書き直しではありません。…」。低い画面で区画をつぶさないよう2行に収まる長さにし、書き直せる日付と別の日の受付の注意は区画の中へ移した。
  - 1366×660 と 1366×768 で、開いた直後に、中身の先頭（S の文）・「元に戻せません」・残る件数（読めないときは、そのこと）・書き直しではないことの4つが送らずに見えることを、通し試験 `web/e2e/exam-windows-low.e2e.ts` が、長い記録と短い記録の両方で照らす（1366×660 で区画の高さは126px）。文の出し分けは `web/src/records/recordVoidWindow.impl.test.tsx`。
  - 残りの詳しい文（消えないこと、残る処方・検査の指示・依頼をどうすればよいか、書き直せる日付）は区画の中の、版の全文の後ろに置く。**低い画面では、短い記録でも、区画を送らないと見えない**（全部を外に置くと、中身の区画がつぶれるため）。
- **この受付に残る処方**（10節の4。記録の取消では処方は取消されない）：画面C1 を開くときに、この受付の処方の一覧（`GET /api/encounters/{encounterId}/prescriptions`。prescriptions.md 7.3。面P1 と同じ読み）を読み、応答の先頭の `encounterId`・`patientId` を画面X の受付と照らす（RC-3。合わなければ使わない）。生きている処方（`finalized`・`myDrafts`・`otherDrafts`。6.6 の受付の取消を止めるもの）が1件以上あれば、上の図の行「この受付の処方（確定 N件・下書き M件）は、記録を取消しても取消されません」を、送る区画の中の「取消した記録は消えません。…」の文の下に、同じ大きさで出す（0件の種類は書かない）。読み込み中・読めなかったときは「この受付の処方が残っているかを確かめられませんでした（記録を取消しても、処方は取消されません）」と出す（読めないことを「処方なし」に見せない。UI-6-10）。件数と、読めなかったことは、区画の外の1行にも出す（上の「送る区画と、区画の外に留めるもの」）。処方の件数で［取消にする］を押せなくはしない（取り違えた記録を取消すのを止めない）。
- **取消は書き直しではないこと**（11節の「取消を書き直しと思い込む」）：上の文を、理由の欄より上に、本文と同じ大きさで出す（小さい補足にしない）。「同じ日の受付」であることもここで書き（3.4.1。取消の後に別の日の受付を探して迷わないため）、日付と、別の日の受付には書き直せないことは、区画の中の最後に書く。
- 理由が空・空白だけの間は［取消にする］を押せず、押せない理由を欄の近くに出す（UI-5-7）。最初のフォーカスは見出し（取消す内容を読むため。UI-5-4）。Tab の順は 理由の欄 →［やめる］→［取消にする］。理由の欄の Enter では送らない。Esc で閉じ、カードの［取消にする］にフォーカスを戻す（UI-7-6）。
- 要求：`requestId`（ダイアログを開くたびに作る）、`patientId`・`encounterId`（RC-1）、`versionId`（カードの版。RC-2）、`reason`。送る間は［取消にする］を押せなくし「取消しています…」（UI-5-6）。
- **取消できたとき**：ダイアログを閉じ、記録の一覧を読み直し、カードを「取消」の畳んだ形にする（RC-5）。画面の上に次を残す（数秒で消さない。UI-4-7）。
  - いつも：「記録1を取消しました（10:20）。**正しい患者への書き直しはまだです。** 書き直すときは、正しい患者の同じ日の受付を開き、［取消した記録を写して書き直す］を押してください」
  - 取消の応答の後に、この受付の処方の一覧をもう一度読む（画面C1 を開いたときの件数を使い回さない。開いている間に処方が確定・破棄されうるため）。照らし方は画面C1 と同じ。
  - この受付に生きている処方が1件以上あるとき（`encounterRecordsAllVoided` によらず）、続けて：「**この受付の処方（確定 N件・下書き M件）は取消されていません。** 記録の取消では処方は取消されません。確定した処方は、この患者の処方の履歴と［前回の処方を写す］の候補に残ります。別の患者の処方なら、次の受診で写さないでください」。下書きがあるときは「処方の下書きは「処方」のタブで破棄できます」を足す。確定した処方を取消す操作は REQ-405 で足す（15節の1。処方の取消へ進む操作は `prescriptions-ui.md` 14.13 で決めた。この文を残したまま、後ろに［処方の面を開く］を足す。#1071）。
  - 処方の一覧を読めなかったとき：「この受付の処方が残っているかを確かめられませんでした。「処方」のタブで確かめてください（記録の取消では処方は取消されません）」。
  - 応答の `encounterRecordsAllVoided` が true で、次の3つのどれかで出し分ける（受付を取り消せない受付に、取消を頼ませない）。
    - 生きている処方が0件と分かり、応答の `encounterStatus` が「会計待ち」（`awaiting_billing`）でない：「この受付の医師の記録は、すべて取消になりました。患者がこの受付で来院していないなら、医事職員に受付の取消を頼んでください（受付一覧に「記録はすべて取消」と出ます）」
    - 生きている処方がある、または処方の一覧を読めなかった：「この受付の医師の記録は、すべて取消になりました。**処方が残るため、受付はまだ取り消せません**」（読めなかったときは「処方が残っていると、受付は取り消せません」）。「受付の取消を頼んでください」は出さない
    - `encounterStatus` が「会計待ち」：「この受付の医師の記録は、すべて取消になりました。会計連携へ送った後のため、受付はここでは取り消せません（レセコンの側の取消が要ります）。医事職員に知らせてください」（BL-5 #431）
  - フォーカスは［受付一覧に戻る］（次は正しい患者の受付を開くため）。ただし、処方が残っている・確かめられないときは［処方の面を開く］に置く（`prescriptions-ui.md` 14.13。#1071）。正しい患者の画面へ直接移る操作は置かない（患者は受付一覧か患者を探す画面から開く。帯2の患者を開く口を1つに保つため。`patients-ui.md`）。
- 取消は受付の状態を変えない（3.1）。見出しの受付の状態はそのまま。

### 16.6 下書きの破棄（画面D1。中くらい・理由つき）

**入口**：下書きのカード（版1の下書き・訂正の下書き・書き直しの下書き）の［下書きを破棄する］。［下書きを保存する］の右に間を空け、確定のボタンから離す（UI-2-6）。

```
+------------------------------------------------------------------------------+
| 下書きを破棄する                                                                |
| 患者ID 0001235  架空 太朗（カクウ タロウ）1980/01/02（満46歳）  男                  |
| 本日 09:05 受付　内科　　記録1　訂正の下書き（第2版）　最後に保存 10:51              |
| 破棄した下書きは戻せません。破棄したことと理由は記録に残ります。                       |
| （訂正の下書きのとき）元の確定した版（第1版）はそのまま残ります。                       |
| （先に見ていた下書きと別のとき）注意：この画面で先に見ていた下書きとは別の下書きです…   |
| 破棄の理由*（500文字まで） [________________________________]                   |
|                          [やめる]   （間を空ける）   [破棄する]                    |
+------------------------------------------------------------------------------+
```

- 重さは中くらい（ui-guidelines 5節の「下書きを捨てる」）。ただし理由が要るので、確かめの画面で理由を入れる（UI-5-7）。下書きの4欄の全文は出さない（中くらいの確かめ。カードの上で見えている）。患者と受付と下書きの種類は出す（RC-4。破棄で受付を取り消せるようになるため、どの受付の下書きかを読ませる）。
- 既定のフォーカスは理由の欄、Esc で閉じる。理由の欄の Enter では送らない。
- 要求：`patientId`・`encounterId`（RC-1）、`versionNumber`・`attemptNumber`・`expectedRevision`（**このカードの下書きの値**。RC-2）、`reason`。保存していない変更があっても、先に保存しない（捨てる下書きを保存すると `revision` が変わるだけで意味がない。破棄の後に入力は消える、とダイアログに書く：「保存していない変更も破棄されます」）。
- **自動の保存との関係**：画面D1 を開いている間は、この下書きの自動の保存を止める（ダイアログが重なり入力できないので、保存するものも増えない）。開くときに保存の途中なら、終わるのを待ってから、その応答の `revision` をカードの値として使う。これで、ダイアログを開いた後に自分の自動の保存が `revision` を進めて 409 `draft-revision-conflict` になることはない。それでも 409 `draft-revision-conflict` になったら（別のタブで同じ下書きを保存した）、破棄はされていないので、ダイアログを閉じて `visit-flow.md` 14.6.1 の決め方で取り込み（16.10）、その知らせの頭に「何も破棄していません。」、終わりに「内容を確かめて、もう一度［下書きを破棄する］を押してください。」を足す（選ぶ欄があるときは、頭の文だけを足し、選び終えるまで破棄を止める。#1598）。記録の面は、この知らせの頭が見えるまで送る（UI-6-9）。読み直せず並べられなかったときは、この文を出さず、開けなかった画面の知らせだけにする（#1521）。やめたときは自動の保存を元に戻す。
- **破棄できたとき**：版1の下書き → カードを消し、「下書きを破棄しました（10:35）」を残す。この受付にほかに記録がなければ、見出しの「記録：」を「まだありません」に戻す。訂正の下書き → カードを元の確定した版の表示に戻し、「訂正の下書きを破棄しました（10:35）。記録1は第1版のままです」。書き直しの下書き → 「書き直しの下書きを破棄しました。写した元の取消は、もう一度書き直しの候補に出ます」。
  - 読み直して別の画面の下書きが開いたときは、この知らせに「今は別の訂正の下書き（第2版）を開いています。内容を確かめてください。」と続ける（文の決め方は `visit-flow.md` 14.6 と同じ。#1201）。別の画面が先に破棄していても、サーバーは前の結果を 200 で返すので、続けないと、作り直された下書きが「破棄できていない下書き」に見える。
  - 記録の面をこの知らせまで送る。フォーカスが失われていれば（押したボタンが消えた・押せなくなった）、この知らせへ移す（UI-7-6。#1201）。
- **破棄の後の書き直し**（#1173。HZ-110）：破棄できたと分かった時点で、読み直しを待たずに欄を空の新しい下書きに替え、記録を作る要求の `requestId` を作り直す（前の番号のままだと、サーバーは破棄した記録を返し、続く保存が 409 `draft-discarded` になる）。読み直しを待つ間に書いた文は、読み直しの結果で上書きしない。破棄を送ってから結果が分かるまで、この下書きの保存（自動の保存・画面を離れる前の保存）は順番を待たせる。
- **破棄の応答が分からないとき**（届かない、5xx、`commit-outcome-unknown`。#1173）：窓を出したまま記録を読み直して確かめる。
  - 下書きがなくなっていれば、破棄できたときと同じにする（時刻は分からないので知らせに書かない）。別の画面で確定されていれば、確定されていると知らせる。
  - 下書きが残っているときは、画面を閉じずに入力を残し、「破棄できませんでした…」と知らせる。読み直しも届かないときは、サーバーでは終わっていることがあるので言い切らず、「破棄できたかどうか確かめられませんでした。画面の文は残っています。…」と知らせる。後の保存でどちらだったか分かったら、この知らせを「前の下書きは破棄されていました。画面の文は、新しい下書きとして保存しました。」か「下書きは破棄されていません。破棄するときは、もう一度［下書きを破棄する］を押してください。」に替える（#1201）。その後の保存が 409 `draft-discarded` で断られたら（サーバーでは破棄が終わっていた）、欄の文を消さない。ふつうの下書きは、欄の文をそのまま新しい記録の下書きとして保存する。訂正・書き直し・引用のある下書きは、元の記録や出所とのつながりを失うので新しい記録にはせず、文を欄に残して、破棄されていることと、次にすること（要る文を写してから、もう一度［下書きを破棄する］を押すと片付く）を知らせる。
  - 画面が消えた後（ロックなど）に「破棄済み」と届いたときは、新しい記録を作らない（応答が遅れている間に、同じ端末で別の医師がログインしていることがある）。順番を待っていた保存、保存の終わりを待っていた破棄、応答の後の記録の読み直しも、画面が消えていたら送らない（送ると、次にログインした人の名前の操作・閲覧になる。#1201、HZ-102）。
- **破棄するのは、窓を開いたときの下書きだけ**（RC-2。#1173、HZ-187）：窓を開いてから・［破棄する］を押して保存の終わりを待つ間に、下書きが別のものに替わることがある（別の画面で破棄・確定され、保存が断られて読み直したとき）。サーバーは、同じ書き手が値をそろえて送った破棄を断らないので、画面が送る直前に照らす。
  - 替わっていたら何も送らずに窓を閉じ、「破棄しようとした下書きは、既に破棄（確定）されていました（別の画面で…）。今の操作では何も破棄していません」と知らせる（欄には別の下書きが出ているので、「この下書き」と書かない）。別の下書きが開いたときは「今は別の下書きを開いています。内容を確かめてください」と続ける。破棄するなら、窓を開き直す。
  - 替わったと数えないもの：自分の保存で `revision` だけが進んだとき（新しい `revision` で破棄する）と、前の破棄がサーバーでは終わっていて、画面の文をそのまま新しい記録に保存し直したとき（医師が見ている文は同じなので、その新しい記録を破棄する。保存し直せなかったときは窓を閉じ、文を欄に残して知らせる）。
  - 窓に書く下書き（種類・最後に保存した時刻）は、替わった後も開いたときのもののままにする。［破棄する］を押したら、保存の終わりを待つ間から［やめる］と二度押しを受けない。
- **窓を開く前に下書きが替わったとき**（#1201、HZ-187）：欄を書いていて［下書きを破棄する］を直接押すと、押し始めたところで欄の自動の保存が走り、離すまでの間に、断られて別の下書きに替わることがある。
  - 窓を開くのは、押し始めたときに欄に出ていた下書きが、離したときも出ているときだけにする。替わっていたら窓を開かず、替わった理由の知らせも消さない。2度押しの2回目では開かない。確定のボタン（`visit-flow.md` 14.6）と同じ決まりで、同じ関数を使う。比べた案：(a) 替わった後しばらく押せなくする。何秒なら読んだことになるかを決められず、キーボードの Enter も止めてしまう。(b) 確定のボタンと同じ照らし方にする。(b) を採った。
  - 知らせの後に改めて押したときは、今開いている下書きの窓を開く。窓には、注意の枠で「この画面で先に見ていた下書きとは別の下書きです（別の画面で書いたもの）。残す文がないか、欄の内容を確かめてから破棄してください。」と出す。種類（訂正の第2版）も最後に保存した時刻（分まで）も、先に見ていた下書きと同じことがあるため。比べた案：4欄の文の書き出しを出す。訂正の下書きは最新の版の文を写して作るので、S の書き出しが同じことがあり、途中や末尾だけの違いも見分けられないので採らない。
  - 注意を出すのは、見ていた下書きが片付いた代わりに、画面が別の画面の下書きを開いたとき（保存・破棄・確定・［訂正する］の後の読み直し）。自分で［訂正する］・［この記録を写す］を押して始めた下書き、別の画面の内容を取り込んだ同じ下書き（`visit-flow.md` 14.6.1）には出さない。いつも出すと、読み飛ばされるため。続けて書いて保存しても、その下書きを開いている間は消さない（別の画面で書いた文は残っているため）。
  - 保存の状態の文（「保存しています…」など）は幅を取っておき、文が変わっても帯のボタンを動かさない。押している間に動くと、1回目の押下が空振りするため。

### 16.7 書き直し（REQ-323 の4。段W1）

**入口**：画面X（医師）の「この受付の確定した記録」の下、［この受付に新しい記録を書く］の隣に［取消した記録を写して書き直す］を置く。この受付にまだ記録がないときも、4欄の上に同じボタンを出す（P1 の受付を開いた直後に押せるように）。

- 候補は、押したときにだけ読む（`GET /api/records/rewrite-sources?encounterId=`）。画面X を開くたびに読まない（候補を読むと、返した別の患者ごとに監査が残るため。8節の `record.rewrite_sources_listed`）。
- 受付の状態が「受付済み」のときは、記録の面と同じく［診察を始める］を押すまで押せない（`visit-flow.md` 14.6）。取り消した受付では出さない。
- この受付に自分の確定していない記録（下書き・訂正の下書き・書き直しの下書き、まだ保存していない4欄の入力を含む）があるときは押せず、ボタンの近くに「書きかけの下書きがあるため写せません。下書きを確定するか破棄してから写してください」と出す。理由：記録の作成は、同じ職員・同じ受付・同じ種類の確定していない記録があれば 409 `open-draft-exists`（`visit-flow.md` 6.3 の手順4）で、受付の状態によらない。押させてから 409 にすると、写した文章と自分の入力のどちらかを選ばせる表示に落ち、何が起きたかが読めない。保存していない入力があるまま写すと、自動の保存の作成と書き直しの作成が競う。それでも 409 `open-draft-exists` になったときは 16.10。

```
+--------------------------------------------------------------------------------------------------------+
| 取消した記録から書き直す                                                                     [やめる]  |
| 書き直す先（この受付）：患者ID 0001234  架空 太郎（カクウ タロウ）1975/04/01（満51歳）  男　本日 09:02 受付 内科 |
| あなたが取消し、まだ書き直していない記録（この受付と同じ診療日 2026/12/08 のものだけ）                          |
| 写す元の患者（取消した記録の患者）         | 診療の日時        | 取消の日時        | 取消の理由                   |
| 患者ID 0001235 架空 太朗（カクウ タロウ）1980/01/02 | 2026/12/08 09:10 | 2026/12/08 10:20 | 患者の取り違え（別の患者に記載） |
| 選んだ記録：患者ID 0001235 架空 太朗 さんの、2026/12/08 09:10 の記録（10:20 取消）                         |
|   この記録の文章を、患者ID 0001234 架空 太郎 さんの新しい下書きに写します。                                   |
|   写した下書きは、確かめて確定するまで記録になりません。写したことは両方の患者の記録に残ります。                  |
|   [この記録を写す]                                                                                       |
+--------------------------------------------------------------------------------------------------------+
```

- 見出しの「書き直す先」は RC-4 のとおり、患者ID・氏名・カナ・生年月日と年齢・性別と受付を出す（画面X の受付から。同じ読みの P1・P1' を見分ける手がかりを、写す前の確かめ（RC-7）で減らさない）。写す元の行にも、患者ID・氏名・カナ・生年月日を出す（7.1 の `patient` にカナがなければ足す。16.14 の5）。
- 段として開く（重なる画面にしない）。写すのは下書きを作るだけなので、確かめのダイアログは足さない（UI-5-8）。代わりに、選んだ行の下に、写す元と写す先の両方の患者を名前で書いた1文を出し、その下に［この記録を写す］を置く（選んだ行と押すボタンの間に、読む文を挟む）。RC-6 のとおり、写す先と写す元は語を変えて出す。
- 候補の中身（4欄）は出さない（7.1 は返さない）。中身は写した後の下書きで確かめる。
- 最初のフォーカスは一覧の1行目。↑↓で選び、Tab で［この記録を写す］へ移り Enter。一覧の行の上の Enter では写さない（写す元の患者の名前の文を読ませるため）。
- 要求：`POST /api/encounters/{encounterId}/records`（`patientId`・`encounterId` は RC-1、`rewriteOfRecordId` は選んだ行の `recordId`、`requestId` は段を開くたびに作る）。続けて今までどおり記録の一覧を読み直し、書き直しの下書きを開く。
- **写した後**：段を閉じ、書き直しの下書きのカード（16.3 のラベル）を開く。4欄の上に次を出す（RC-7。写す元の患者の名前は出さない）。
  - 「取消した記録から写した文章です。この患者（架空 太郎）の診察の内容か確かめ、要るところを直してから確定してください。診療の日時は、写した元のまま（2026/12/08 09:10）です」
  - フォーカスは S の欄。
- **画面X2（書き直し）**：今の画面X2 に「書き直し：取消した記録（2026/12/08 10:20 取消）から写した文章です」の1行を、4欄と同じスクロールする区画の先頭に足す。ほかは今のまま（受付の状態は「診察終了」になる）。
- **候補がないとき**（UI-6-10）：「この受付と同じ診療日（2026/12/08）に、あなたが取消し、まだ書き直していない記録はありません。別の日に取消した記録は、ここでは書き直せません」。読み込めなかったときと同じ見た目にしない。
- 候補に書き直し済みの取消は出ない（6.4）。ある取消を写した後、同じ取消が他の受付の段W1 に出ないことは、通し試験で確かめる（12.2）。

### 16.8 版の一覧と古い版（REQ-324 の1・2の前半。段V1）、過去の記録の一覧（画面H。7.4）

**段V1**：記録のカード（画面X）・行（画面H）の［古い版を見る］で、そのカード・行の下に開く。［古い版を見る］は、版の番号が2以上か、取消した記録のときに出す（版が1つの記録に出しても見るものが同じため）。

```
| 版の一覧：記録（診療の日時 2026/12/08 09:10。書いた職員：架空 一郎）                                  [閉じる] |
| 版    | 状態                       | 確定                         | 訂正の理由                    |           |
| 第2版 | 最新（訂正あり）            | 架空 一郎 2026/12/08 10:55    | HbA1c の値の誤記を直した       | [この版を開く] |
| 第1版 | 訂正済み（第2版に置き換え）  | 架空 一郎 2026/12/08 10:40    | ―                             | [この版を開く] |
| 第1版　訂正済み（第2版に置き換え）  ← 開いた版の中身の上の帯（灰系）                                             |
|   S … O … A … P …                                                                                    |
```

- **行の形**（#821。PR #1593 の画面の必須 U1）：上の図は画面H（過去の記録。面が広い）の表。画面X（診察画面）の記録と追記のカードでは、表にせず、1つの版を縦に積んだ行にする（1段目：版・状態・［この版を開く］、その下：確定した職員と日時、訂正の理由）。診察画面の記録の面は、1920×1080 で参照の面と並ぶと約570pxしかなく、表では［この版を開く］が面の外に出て押せず、「訂正の理由」が1字ずつに折れるため。参照の面の版の一覧（`record-history.md` 6.5）と同じ形。1920×1080・1366×768・1366×660 で、記録と追記の両方の行が面の左右の端の中に収まることを、通し試験 `web/e2e/record-version-list.e2e.ts` が照らす。
- 要求：`GET /api/records/{id}/versions` と `…/versions/{versionId}`。画面H から開くときは、画面H を開いたときの `accessReason` をそのまま付ける。画面X から開くときは、画面X が記録の一覧（7.2）を開いたときに `accessReason` を付けていれば（今日でない受付・取り消した受付。`visit-flow.md` 7.2 の `OpenAsync`）、その値をそのまま付け、付けていなければ付けない（7.3 の判定も `OpenAsync` に任せるので、一覧で要った受付では版でも要る。付けないと 403 `access-reason-required` になる）。段V1 で新しく理由を尋ねない（同じ患者を開く理由は、画面を開いたときに一度選んだもの）。それでも 403 `access-reason-required` になったら 16.10。
- 応答の `patientId` が開いている患者と違えば、何も出さず「読み込めませんでした」にする（RC-3、7.3）。
- 開いた版の中身には、いつも版の番号と状態の帯を出す（16.3）。取消した記録の版の一覧の上には、取消の帯（RC-5 と同じ文）を出す。
- 版の並べ表示・違いの表示は作らない（REQ-324 の2の後半。15節の範囲外）。

**画面H**（7.4）：

- 絞り込みの欄に、チェックボックス「取消を表示」を足す（既定は外す）。ほかの条件と同じく［絞り込む］で当て、一覧の上の当てている条件の文（record-history.md 2節）に「取消を含む」を足す（欄を入れて［絞り込む］を押し忘れたときの注意も、今の仕組みで出る。UI-6-10）。
- 取消の行は、RC-5 のとおり既定で4欄を畳み、見出しに「取消（取消：職員 日時　理由：…）」を出す（UI-4-5）。
- 行の状態のラベルは 16.3 のとおり（「訂正あり（第N版）」と［古い版を見る］、「書き直し（取消した記録から写した）」）。書き直しの行に、写した元の患者・中身は出さない（7.4、RC-7）。
- 取消の行が「取消を表示」で増えたとき、件数が分かるよう、当てている条件の文の後に「（うち取消 N 件）」を出す。

### 16.9 受付一覧と受付の取消（画面R1・R3。3.1・6.6・7.5）

- **画面R1 の状態の列**：`recordsAllVoided` が true の行は、状態の文字の下に「要対応：記録はすべて取消」を注意の枠で出す（16.3）。会計連携の列は、「診察終了」の行で「未送信」と出さず「送れない（確定した記録がない）」と出す（送るべき行と送れない行を見分けるため。送信は 409 `no-finalized-record`）。
- **選んだ行の操作の帯**：［受付を取り消す］の押せる条件を 6.6 に合わせて変える。

| 行 | ［受付を取り消す］ |
| --- | --- |
| 「診察終了」で `recordsAllVoided` | 押せる。操作の帯に「この受付の医師の記録はすべて取消されています。処方が残っていなければ、来院していない患者の受付は取り消せます（記録の取消では処方は取消されません）」。受付一覧は処方が残るかを知らない（7.5 は記録だけを見る）ので、「取り消せます」と言い切らない。処方が残っていればサーバーが 409 `encounter-has-records` を返し、画面R3 の文（下）で処方が残ることを示す。処方が残る行で押せない表示にするかは 16.16 の RW-4 |
| 「診察終了」でそれ以外 | 今のまま押せない（「記録があるため取り消せません」） |
| 「会計待ち」（`recordsAllVoided` でも） | 押せない。「会計連携へ送った後のため、ここでは取り消せません（レセコンの側の受付の取消が要ります）」（409 `encounter-billing-submitted`。BL-5 #431） |
| 「受付済み」「診察中」 | 今のまま（下書きを破棄した後は取り消せる。残っていればサーバーが 409 `encounter-has-records`） |

- **画面R3**：`recordsAllVoided` の受付では、受付の行の下に「この受付の医師の記録は、すべて取消されています（取消した記録は消えずに残ります）」を足す。予約から作った受付の「予約は予約済みに戻ります」（`appointments.md` 13.10）は、「診察終了」の受付でも同じく出す（予約が「受診済み」から「予約済み」に戻る。6.6）。409 `encounter-has-records` の文は「この受付には、記録か処方（確定したもの・下書き）が残っているため、取り消せません。記録をすべて取消しても、処方は取消されません。どれが残っているかを、診察した医師に確かめてもらってください（下書きなら、書いた医師が破棄すると取り消せます）」に変える（M2.5 の「下書きを捨てる操作がない」の文を替える）。「下書きなら破棄」だけを示さない（記録をすべて取消した受付で、残っているのが確定した処方のとき、医師には破棄する下書きがない）。`recordsAllVoided` の受付でこの 409 になったときは、先頭に「この受付の医師の記録はすべて取消されていますが、処方が残っている可能性があります」を足す。

### 16.10 状態ごとの表示と 409 の出し分け

| 場面 | 表示 |
| --- | --- |
| 読み込み中（候補・版） | 「書き直しの候補を読み込んでいます…」「版を読み込んでいます…」。前の患者・前の記録の内容を出さない（UI-6-1、RC-3） |
| 読み込めなかった | 「読み込めませんでした。［読み直す］を押してください」。空の文と同じ見た目にしない（UI-6-10） |
| 403 `not-record-author`・`not-draft-author` | 「この記録は別の医師が書いたため、訂正・取消・書き直しはできません」／「この下書きは別の利用者のものなので、保存・確定・破棄できません」。カードを読むだけにする |
| 403 `access-reason-required`（段V1・画面H の版） | 「この記録を開くには、開く理由が要ります」と出し、record-history.md の画面H と同じ理由の選び方を出す。選んで［開く］で、同じ要求をその理由つきで送り直す。セッションの問い直しにしない（ログインし直しても直らない） |
| 403（それ以外） | UI-6-6 のとおりセッションを問い直す（ロック中ならロック画面へ） |
| 400 `correction-reason-required`・`void-reason-required`・`void-reason-too-long` | 理由の欄のすぐ近くに「理由を入れてください」「理由は500文字までです」。画面で止めているので通常は起きない |
| 409 `record-context-mismatch` | RC-8 |
| 409 `version-not-latest` | 「この記録は、別の画面であなたが訂正しています（最新：第N版）。最新の内容を読み直しました。もう一度確かめてから操作してください」。記録の一覧を読み直し、ダイアログを閉じる（UI-5-2、UI-6-7。書き手しか訂正できないので相手は自分） |
| 409 `open-draft-exists`（訂正の作成） | 「この記録には、別の画面であなたが始めた訂正の下書きがあります。読み直しました」。読み直して、その下書きのカードを出す |
| 409 `open-draft-exists`（書き直しの作成。16.7 の出す条件で通常は起きない。別のタブで書き始めていた） | 「この受付には、あなたの書きかけの下書きがあります（別の画面で書き始めた可能性があります）。写していません。下書きを確定するか破棄してから写してください」。段W1 を閉じ、記録の一覧を読み直して、その下書きのカードを出す。写した文章と並べる表示にはしない（何も写していないため） |
| 409 `open-draft-exists`（取消） | 「訂正の下書きがあるため取消できません。先に訂正の下書きを破棄してください」。ダイアログを閉じ、読み直す |
| 409 `record-voided`・`record-already-voided` | 「この記録は既に取消されています（別の画面で取消した可能性があります）」。読み直して取消の形で出す。同じ `requestId` の送り直しの 200 は、ふだんの完了と同じ |
| 409 `record-not-finalized` | 「この記録は確定していないため、取消・訂正できません。下書きは［下書きを破棄する］で捨ててください」 |
| 409 `draft-discarded` | 「この下書きは、別の画面で破棄されています」。記録を読み直して切り替え、保存していなかった入力は、別の下書きの欄に入れずに読むだけで残す（写し取れる。`visit-flow.md` 14.6 の「書いていた下書きが別の画面で終わっていたとき」。追記はカードの中に残す。#1183） |
| 409 `draft-revision-conflict`・`draft-already-finalized` | 今の画面X・X2 のまま（`visit-flow.md` 14.6・14.7）。`draft-revision-conflict` は、訂正の下書きでも `visit-flow.md` 14.6.1 の決め方（理由も1つの欄と数える。#1598）。破棄（画面D1）から返ったときは 16.6 の「自動の保存との関係」（何も破棄していないと書き、ダイアログを閉じて取り込む） |
| 409 `rewrite-source-already-rewritten`・`rewrite-source-not-voided`・`rewrite-source-is-rewrite` | 「選んだ記録は、選んでから写すまでの間に書き直されたか、写せない記録になりました。候補を読み直しました」。段W1 を読み直す。何も作られていない |
| 409 `rewrite-service-date-mismatch` | 「選んだ記録は、この受付と診療日が違うため写せません（写す元の診療日：2026/12/07）」。段W1 を読み直す |
| 409 `rewrite-same-patient` | 「同じ患者の記録は書き直せません。訂正を使ってください」（候補に出ないので通常は起きない） |
| 結果が分からない（503 `commit-outcome-unknown`、応答なし） | 取消・訂正の作成・破棄・書き直し：ダイアログ（段）を閉じず、「できたかどうか確かめられませんでした」と［もう一度送って確かめる］（同じ本文・同じ `requestId`。ADR-0012）と［やめる］だけ。内容・理由を直して送る経路を作らない。訂正の確定は今の画面X2 のまま |
| ロック・自動ロック | 訂正の下書き・理由も、版1の下書きと同じく、画面を作り直す前に保存する（UI-6-3）。開いていた確かめのダイアログは閉じる（ロックの後に開き直したときは、カードから操作し直す） |

### 16.11 主な流れと手数（キーボード）

| 流れ | 手順 | 手数 |
| --- | --- | --- |
| 訂正（1つの欄の数値を直す） | カードの［訂正する］（Tab で移り Enter）→ S にフォーカス → Tab で直す欄へ移り直す → Tab で理由の欄へ移り理由を入れる → Tab で［内容を確かめて訂正を確定する］→ Enter → 画面X2 で Tab で［訂正を確定する］→ Enter | 約10回と、直す文字・理由の文字 |
| 取消して書き直す（P1' → P1） | P1' のカードの［取消にする］→ 画面C1 で Tab で理由の欄、入れる → Tab 2回で［取消にする］→ Enter → ［受付一覧に戻る］（フォーカス済み）Enter → 受付一覧で P1 の行へ ↓ → Enter（診察画面）→［取消した記録を写して書き直す］→ ↓ で選ぶ → Tab で［この記録を写す］Enter → 確かめて［内容を確かめて確定する］→ 画面X2 で［確定する］ | 約16回と理由の文字。P1 の受付がまだなければ、医事職員の受付の作成が間に入る |
| 下書きを破棄する | ［下書きを破棄する］→ 理由を入れる → Tab 2回で［破棄する］→ Enter | 約4回と理由の文字 |

- 重い操作（訂正の確定・取消）に近道のキーを付けない（UI-5-5）。新しい近道のキーは足さない。
- 理由の欄の Enter は改行も送信もしない（1行の欄。日本語の変換の Enter で送らない。UI-7-8）。

### 16.12 画面の文字（試験が探す手がかり）

| 種類 | 文字 |
| --- | --- |
| ボタン | ［訂正する］［取消にする］［古い版を見る］［取消した内容を開く］［元の版（第N版）を見る］［内容を確かめて訂正を確定する］［訂正を確定する］［下書きを破棄する］［破棄する］［取消した記録を写して書き直す］［この記録を写す］［この版を開く］［やめる］［閉じる］ |
| ダイアログ・段の見出し | 「訂正を確定する」「記録を取消にする」「下書きを破棄する」「取消した記録から書き直す」「版の一覧」 |
| 欄 | 「訂正の理由」「取消の理由」「破棄の理由」、画面H のチェックボックス「取消を表示」 |
| 状態のラベル | 16.3 の表 |
| 受付一覧の印 | 「要対応：記録はすべて取消」 |

### 16.13 共通の決まりの当てはめと、ui-guidelines に足すこと

| 決まり | 当てはめ |
| --- | --- |
| UI-4-5（取消は既定で外してよい、出すときは表の形） | 画面H は既定で外す。画面X の受付ごとの一覧は外さず、4欄を畳む（7.2：この受付になぜ記録がないかを医師が読むため） |
| UI-5（重さ） | 訂正の下書きを作る・書き直しで写すのは軽い（下書きを作るだけ。確かめを足さない）。破棄は中くらい（理由つき）。取消・訂正の確定は重い |
| UI-5-7（理由が要る操作） | 訂正の理由は下書きの欄に、取消・破棄の理由は確かめの画面に置く。どれも空の間は実行を押せない |
| UI-2-6（取り返しのつかない操作の置き場所） | ［取消にする］は［訂正する］から離して右に、形を変える |

外れるところ：UI-4-2（新しい状態は、4節の表に足してから画面に使う）。「書き直し」「要対応：記録はすべて取消」は、このPRでは ui-guidelines に足さず、実装のPR（画面で使うのと同じPR）で 4節の表に足す。

`ui-guidelines.md` に足すこと（このPRでは変えない。実装のPRで足し、画面の確認で形を確かめる）：

- 4節の表：「書き直し（取消した記録から写した）」（形は下書き・確定と同じで、ラベルを添える。防ぐ誤り：写した文章を自分が書いたものと区別できない）と、受付一覧の「要対応：記録はすべて取消」（防ぐ誤り：記録のない「診察終了」の受付を送る・放置する）。
- 4節の表の「訂正済み（古い版）」に「開いた版の中身の上に、版の番号と状態の帯をいつも出す（最新の版も）」を足す。
- 5節：中くらいの例に「下書きの破棄（理由つきのとき）」、軽い例に「訂正の下書きを作る」「取消した記録を写して下書きを作る」。
- 9節の用語：「訂正の理由／取消の理由／破棄の理由」「書き直し（取消した記録を、正しい患者の受付に写して書き直すこと）」「版（第N版）」。使わない言葉：「削除」「無効化」（既にある）、「移動」（書き直しは記録を移さない）。

### 16.14 architect への問い（7節で受けていないもの）

| 番号 | 画面が要るもの | 使う所 | 今の 7節・PR #445 の前提 | 答え（architect） |
| --- | --- | --- | --- | --- |
| 1 | `myDrafts` の各行に `attemptNumber`（破棄の本文に送る試みの番号。RC-2） | 16.6 | 7.2 は返すと書いていない。PR #445 の前提3は「返さない」。返さないと、画面が試みの番号を推し量ることになり、6.5 の「本文で指した試みを対象にする」守りが画面の側で崩れる。**実装の前に決めたい** | 受けた（必須）：7.2 の `myDrafts` に `attemptNumber` を足した。PR #445 の前提3は「返す」に変え、破棄の試験は `myDrafts` の値を送る形にする |
| 2 | 書き直しの候補（`rewrite-sources`）の応答の先頭に `encounterId`（と書き直す先の `patientId`） | RC-3 | PR #445 の前提1は `items` の配列だけ | 受けた：7.1 の応答を `{ encounterId, patientId, items }` にした（`patientId` は書き直す先＝パスの受付の患者）。`items` の行の `patient` は `patientNumber`・氏名・生年月日で、内部の患者IDは返さない |
| 3 | `myDrafts` の書き直しの下書きに `rewriteOf`（`recordId` と、写した元の取消の `voidedAt`。患者は返さない） | 16.3・16.7 の書き直しの下書きのラベル（開き直したときも出す） | 7.2 は `finalizedVersions` の `rewriteOf` だけ | 受けた：7.2 の `myDrafts` に `rewriteOf`（`recordId`・`voidedAt`）を足し、`finalizedVersions` の `rewriteOf` も同じ形にそろえた |
| 4 | 記録の一覧の `finalizedVersions` の各行の `versionNumber` と、書き手（`author`）。取消した記録の版は「取消したときの版」 | 16.3 の「第N版」、16.4・16.5 の出す条件 | 7.2 に明記がない（今の応答にあれば足りる） | 受けた：今の応答にある（`visit-flow.md` 7.2）。7.2 に項目の表を書き、取消した記録の行は取消したときの版であること（5.4 のトリガーが守る）を明記した |
| 5 | 書き直しの候補の `items[].patient` にカナ | 16.7 の写す元の行（RC-4） | 7.1 は `patientNumber`・氏名・生年月日 | 未（実装のPRで決める。返さないなら、行は患者ID・氏名・生年月日のままで、写す前の1文の患者IDで見分ける） |

1〜4 は 7.1・7.2 に反映した（PR #446 で architect）。

### 16.15 どう確かめるか

#### 16.15.1 画面の自動の試験（部品の試験。`web/src/records/` に置く）

| 守り | 試験で確かめること |
| --- | --- |
| RC-1・RC-2 | 訂正の作成の `baseVersionId`、取消の `versionId`、破棄の `versionNumber`・`attemptNumber`・`expectedRevision` が、操作したカードの値と同じ。`patientId`・`encounterId` が画面X の受付の値 |
| RC-3 | 書き直しの候補・版の一覧・版の中身の**それぞれ**で、P1 の応答を遅らせ、帯2で P1' を開いた後に返しても P1' の画面に出ない。応答の `patientId` が開いている患者と違えば何も出ない |
| RC-5 | 記録の一覧に取消した記録があると、4欄の文字が既定で画面に出ず、見出しに「取消」と理由が出る。［取消した内容を開く］で出て、帯の文が付く。画面H の「取消を表示」でも同じ |
| RC-7 | 書き直しの下書きのカードと画面X2 に、写す元の患者の氏名・患者IDが出ない |
| RC-8 | 訂正の保存・確定・取消・破棄で 409 `record-context-mismatch` を返すと、カードが読むだけになり、その後に時間を進めても保存の要求が出ない |
| 理由が空の止め方（UI-5-7） | 訂正の理由・取消の理由・破棄の理由が空・半角の空白・全角の空白だけの間、実行のボタンが押せず、押せない理由が出る。Enter を続けて押しても取消・訂正の確定の要求が出ない（UI-5-4） |
| 取消の後の知らせ | 取消の応答の `encounterRecordsAllVoided` が true / false で、16.5 の文が出し分けられる。「書き直しはまだです」がいつも出る |
| 取消の後の知らせ（残る処方。10節の4） | この受付に確定した処方が1件ある受付で記録を取消すと（`encounterRecordsAllVoided` が true）、画面C1 と取消の後の知らせに「処方（確定 1件）は取消されていません」と「処方が残るため、受付はまだ取り消せません」が出て、「受付の取消を頼んでください」が出ない。処方が0件なら「受付の取消を頼んでください」が出る。処方の一覧の読み込みが失敗したときは「確かめられませんでした」が出て、「受付の取消を頼んでください」が出ない。処方の一覧の応答の `patientId` が開いている患者と違えば、その件数を使わない。`encounterStatus` が `awaiting_billing` なら、レセコンの側の取消が要る文が出る |
| 受付の取消の 409（16.9） | 画面R3 で 409 `encounter-has-records` を返すと、「記録か処方」「処方は取消されません」の文が出て、「下書きなら破棄」だけの文にならない |
| 書き直しの入口（16.7） | この受付に自分の確定していない記録（保存していない4欄の入力を含む）があると［取消した記録を写して書き直す］が押せず、理由が出る |
| 候補を読む時 | 画面X を開いただけでは `rewrite-sources` の要求が出ず、［取消した記録を写して書き直す］で1件出る |

#### 16.15.2 本物のブラウザの通し試験（12.2 に足す。1366×768）

- 12.2 の流れを、16.12 の文字で操作する（P1' の［取消にする］→ 理由 →［取消にする］、P1 の［取消した記録を写して書き直す］→ 行を選ぶ →［この記録を写す］→［内容を確かめて確定する］→［確定する］）。
- 訂正の通し：記録を確定 →［訂正する］→ 1つの欄と理由を入れる → 画面X2 で「第1版 → 第2版」と理由が出る →［訂正を確定する］→ カードが「訂正あり（第2版）」→［古い版を見る］→ 第1版を開くと「訂正済み（第2版に置き換え）」の帯と元の文が出る。画面H でも同じ行が「訂正あり（第2版）」。
- 破棄の通し：P1' の受付（「診察中」）に下書きを書き →［下書きを破棄する］→ 理由 →［破棄する］→ 受付一覧で P1' の受付を取り消せる。

#### 16.15.3 実装の後に見て確かめること（画面の確認）

1. 1366×768 と 1920×1080 で、訂正の下書きのカードで、入力の4欄・理由の欄・確定のボタンが同時に見え、［元の版を見る］で開いた元の版を入力欄と読み違えない（16.4）。
2. 画面C1 に、患者・受付・記録と版の番号・取消す版の全文と「取消は書き直しではありません」の文が出て、1366×768 で［やめる］［取消にする］が常に見える（16.5）。
3. P1' の受付を開き直して、取消した記録の4欄が畳まれている。白黒の撮影で「取消」「訂正済み」「訂正の下書き」「下書き」が文字で見分けられる（RC-5、16.3）。
4. 段W1 で、書き直す先と写す元の患者が別の語で出て、帯2の患者と見分けられる。写した後の画面に写す元の患者が出ない（RC-6・7）。
5. 受付一覧で、記録がすべて取消された「診察終了」の受付に印が出て、［受付を取り消す］が押せる。「会計待ち」では押せず理由が出る（16.9）。確定した処方が残る受付で記録を取消したとき、医師の画面の知らせと、医事職員の画面R3 の 409 の文から、処方が残るため取り消せないことが読める（16.5・16.9）。
6. キーボードだけで 16.11 の流れを通せ、フォーカスの印が見える。サーバーを止めて取消・破棄すると、「できたかどうか確かめられませんでした」と送り直しの操作だけが出る（16.10）。

### 16.16 未決事項（画面）

- RW-1：取消した後、書き直していない取消を思い出させる表示（「まだ書き直していない取消が N 件あります」）を、医師の画面のどこかに出すか。今は取消の直後の知らせ（16.5）と段W1 の候補だけで、画面を閉じると気づく手がかりがない（11節の「取消を書き直しと思い込む」の残り）。候補の API は受付ごとなので、出すには医師ごとの件数を返す口が要る。架空の流れで書き直し忘れが繰り返し出たら決める【推測】。
- RW-2：診療の日時の［直す］は、訂正の下書きでも今の画面X と同じく出す。訂正で診療の日時を直したとき、画面X2 に「診療の日時を直しています（09:10 → 09:15）」を出すかは、実装で `clinicalAt` の差を見られるかを確かめて決める。
- RW-3：書き手の不在で破棄・取消できない場面（15節の3）を広げるときは、画面の出す条件（書き手だけ）と 16.10 の 403 の文を変える。
- RW-4：受付一覧で、記録はすべて取消だが処方が残る行の［受付を取り消す］を、押せない表示にするか。今は押せて、サーバーの 409 と画面R3 の文で処方が残ることを伝える（16.9）。押せない表示にするには、7.5 の行に「生きている処方がない」（または受付を取り消せるか）を返す項目が要る（architect）。REQ-405（処方の取消）を作るときに、処方の取消へ進む口と合わせて決める。
