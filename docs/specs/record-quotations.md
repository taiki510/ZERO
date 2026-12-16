# O欄への引用：予診の値と検査結果（構造・データ・API）

- チケット：#535（M3-06、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：ADR-0052（この設計メモで決めた、引用を文に写さず引用の行で持つこと、照らしの場所、引用の後の訂正・取消の扱い）。従うもの：ADR-0024（下書きと確定した版を別の表に持つ）、ADR-0037（取消・破棄の持ち方）、ADR-0043（予診は Records にある）、ADR-0045・0050（検査結果は Orders にあり、今の値は `CurrentPatientLabValues` の1つの照会で決める）、ADR-0002・0016（モジュールの境界、他のモジュールの表を読まない）、ADR-0028（書き出し）、ADR-0007（医療機器プログラムに当たる機能を入れない）
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-06 と3節の共通の受入条件、REQ-303 の4・6、REQ-302 の6、REQ-204 の4、CASE-01 の場面5（CASE-01-R5、CASE-01-S1 の「写す・引用する向き」）、`clinical-record.md` の「外れていたら困る前提」2
- 頼る設計：`preinterview.md` 6.9（予診の引用の読み `PreinterviewReader.ListQuotableAsync`。実装済み）、`lab-results-review.md` 6.3・11節（検査結果の今の値 `CurrentPatientLabValues` と M3-06 への約束。実装は #534 で進行中）、`record-corrections.md`（訂正・取消・書き直し）、`record-addenda.md`（追記）、`record-history.md`（時系列）、`tenant-export.md` 20.2 の A（検査の表を足す PR は同じ PR で書き出しに入れる）
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）が別の PR でこの設計メモに節を足す（14節）。ここでは画面が使う API とデータの形だけを決める
- 出てくる患者・職員・値は、すべて架空である

## 1. 目的と利用場面

CASE-01 の場面5（10:10、医師A）：医師Aが診察画面で P1 の SOAP を書く。X.参照の「本日と前回」に今日の予診（血圧 138/82 mmHg・脈拍 72 /分・体重 58.4 kg、看護師Aが 10:03 に記録）が、「検査結果」に前回採取の HbA1c が出ている。医師Aは値ごと（または予診ごと）に［O欄に引用］を押し、O欄に値が「どの記録の、いつ測った・採った値か」とともに入る。手で値を写さない（体験の設計の K-04。二重入力 0）。確定すると、記録の版に引用が残り、後で誰が読んでも出所をたどれる（CASE-01-R5）。

同じ読みの別の患者 P1'（HbA1c 8.3%）の値は、P1 の記録の引用の候補に出ない。古い画面や細工した要求で P1' の値を送っても、サーバーが拒み、下書きは変わらず、拒んだことが操作の記録に残る（REQ-303 の6、CASE-01-S1）。

使う人と状況：医師が、患者の前で、ノートPC（1366×768）か据え置きの画面で、キーボード中心に急いで書く。引用は書いている途中に何度も起き、保存は自動の保存（`PUT /draft`）で頻繁に走る。

この設計で作るもの：

1. 引用の候補の読み（その記録の患者の、予診と検査結果の今の値だけ）。
2. 下書きへの引用の出し入れ（自動の保存の本文に引用の一覧を足す）と、保存・確定のときの照らし。
3. 確定した版に引用を残すことと、読むときに引用ごとに出所の今の状態（訂正・取消・結び付けの取消の有無）を返すこと。
4. 検査結果の今の値を Records から読む口（Records が定め、Orders が実装する）。
5. 書き出し・取り込みの範囲に引用の表を入れる。

作らないもの：S・A・P 欄への引用（列は将来に足せる形にする。5.1）、引用した値の書き換え（値は出所の写しで、医師は外す・引用し直すだけ）、医師が診察で測った値（腹囲など）を記録の値の欄として持つこと（前提2。12節）、引用の後の訂正・取消を書き手に知らせる仕組み（15節の1。読むときの印だけを作る）、問診（M3-17）・療養計画書（M3-20b）への差し込み（同じ口を使える形にする。13節）、目標値との比較・計算値（REQ-302 の6、[R-SaMD] F-08・F-14・F-15）。

## 2. 関連する要求と、満たす場所

| 要求・受入条件 | 満たす場所 |
| --- | --- |
| REQ-303 の4（予診の値・検査結果を O欄に引用できる） | 6.2・6.3、7.1・7.2 |
| REQ-303 の4（引用した値は元の記録（測った日時・記録した人）への参照を持つ） | 5.1 の出所の列と写しの列、7.3 |
| REQ-303 の4、M3-06（候補は今の値だけ。訂正で置き換えられた値・取消した記録は出ない） | 6.1、4.2 の口の約束 |
| REQ-303 の6、M3-06（候補は記録の患者自身の値だけ。別の患者の値を送るとサーバーが拒み、下書きは変わらず、拒んだことが操作の記録に残る） | 6.1・6.2・6.3、5.1 の複合の外部キー、8節 |
| CASE-01-R5（引用の参照先が P1 自身の D0 の予診・D-27 の検査結果） | 11.1 の QT-14（通し） |
| CASE-01-S1 の「写す・引用する向き」（P1' の HbA1c 8.3% が候補に出ない・送っても拒む） | 11.1 の QT-03・QT-04・QT-14 |
| REQ-302 の6（表示は記録の内容を変えず、比較・判断を足さない） | 10節 |
| 共通：医療機関の分離、認可の表、書き出し、危険事象、架空のデータ、ログに患者情報を出さない | 8節、9節、12節、11.1 の QT-12・QT-13 |

## 3. 比べた案と選んだもの

### 3.1 引用の持ち方（ADR-0052 の決定1。`clinical-record.md` の前提2「文に写すか値の欄を持つか」）

| 案 | 良いところ | 困るところ |
| --- | --- | --- |
| A. 文に写すだけ（O欄の文に「BP 138/82」を差し込み、何も残さない） | 表が増えない | 出所への参照が残らない（REQ-303 の4 を満たさない）。保存のときに別の患者の値かを照らせない（文の中の数字は誰の値か分からない） |
| B. 文に写し、別に出所の参照の行を持つ（文の中の位置は持たない） | O欄は医師の文のまま読める | 医師が差し込んだ文の数字を書き換えても参照の行は残る。「8.3」と書き換えた文に、出所「7.2 の検査結果」の参照が付いたままになり、**出所の印が誤った値を裏付ける**。文の中に印の符号を埋めて位置を持てば防げるが、文の編集（貼り付け・消し方）ごとに符号の壊れを扱う必要があり、文の決まり（4欄の長さ・文字の検査）とも混ざる |
| **C. 文に写さず、記録の下書き・版に「引用の行」（出所の参照＋値の写し）を持ち、O欄の文と並べて出す。引用の行は書き換えられず、入れる・外すだけ（選んだ）** | 値と出所が1つの行で、値だけを書き換える道がない（出所の印が別の値を裏付けない）。保存のときに行ごとに患者と今の値を照らせる。予診の出所は同じスキーマの複合の外部キーで「記録の患者と同じ患者」を DB でも守れる（5.1）。書き直し（別の患者への写し。`record-corrections.md` 3.4）は文だけを写し、引用の行を写さないので、P1' の値が P1 の記録に運ばれない。療養計画書の差し込み（M3-20b）・問診（M3-17）にも同じ行の形と口が使える | 表が2つ増える（下書きの引用、版の引用）。読む側（画面・FHIR・書き出し）は文と引用の行の両方を出す必要がある |
| D. 記録に値の欄（項目・数値・単位・出所）を持ち、医師が値を入れる（前提2の「外れていたら」の形） | 正本にない値（腹囲など）も記録から再利用できる | 記録が値の正本の1つになり、予診・検査結果と二重の正本になる。前提2が外れたと分かってから足せばよい（Cの行に出所の種類を足す形で入る。12節） |

C を選んだ。前提2は「記録が値の正本を持たない」という前提で、C の引用の行は出所の写しで正本ではないので、前提は崩れない（12節で説明する）。

体験の設計（`experience-design.md` の X.記録の行「引用した値の参照（欄の中に印。出所を文字で）」、K-04「O欄に…出所つきで入った」）とは、O欄の区画の中に引用の行を出所の文字つきで並べる形で合う。文の中に値の文字を差し込むかどうかは画面の決めることでなく、この設計で「差し込まない」と決めた（画面の節で O欄の区画の中の置き方を決める。14節）。

### 3.2 写しを持つか、出所の行を読むだけにするか

| 案 | 内容 | 採否 |
| --- | --- | --- |
| **A（選んだ）** | 引用の行に、引用したときの値（項目の名前・値の文字・単位・測った日時か採取日・記録した職員）の写しを持つ。写しはサーバーが出所から作り、画面からは受けない | 確定した版の中身は Records の行だけで読める（真正性・見読性。予診の項目の名前が後で変わっても、検査結果の行が取り込みの誤りで読めなくなっても、記録に何が書かれたかは変わらない）。書き出しの取り込みで、写しと出所の一致を確かめて細工を見つけられる（9.3） |
| B | 出所の ID だけを持ち、読むたびに出所から値を引く | 版の中身が別のモジュールの行に頼り、Orders の行がなければ版の読みが欠ける。確定した版の表示が、出所の名前の変更で後から変わる |

### 3.3 照らす時点（ADR-0052 の決定3）

- 候補の読み（6.1）：記録の患者の今の値だけを返す。
- 保存（6.2）：**新しく足した引用**を照らす（出所が記録の患者の今の値か）。既に下書きにある引用は照らし直さない（自動の保存のたびに、看護師の訂正で保存が止まらないようにする。古くなった引用は確定のときに止める）。
- 確定（6.3）：**下書きにあるすべての引用**を照らし直す。どれかが今の値でなければ確定しない。確定した版に古い値を「今の値」として残さないため。訂正の下書き（`record-corrections.md`）が前の版の引用を持ち越した場合も、ここで照らす。
- 読み（6.5）：確定した版の引用は書き換えない（追記だけ）。読むときに、引用ごとに出所の今の状態を返す。

照らしにロックは取らない。理由：今日の予診（いちばん多い出所）の訂正・取消は受付の行をロックし（`preinterview.md` 6）、記録の確定も同じ受付の行をロックするので、同じ受付の予診とは1件ずつ進む。前の受付の予診と検査会社の訂正は、確定の照らしとコミットの間に入りうるが、その場合も読むときの印（6.5）がすぐに出る。Records から Orders の報告の勧告ロックを取ると、確定の手順（受付 → 処方の下書きの確かめ → 自分の行）に別のモジュールのロックが入り、順の確かめが増える割に、残る危険が小さい（15節の4に残す）。

### 3.4 拒んだときの区別（拒否の記録を残すもの・残さないもの）

| 場面 | 応答 | 拒否の記録 |
| --- | --- | --- |
| 出所が記録の患者の値でない（別の患者の値、医療機関の中に見つからない ID、別の医療機関の ID、結び付けのない検査結果） | 409 `quotation-source-not-of-patient` | 残す（取り違えの未遂。REQ-303 の6） |
| 出所は記録の患者の値だが、今の値でない（訂正で置き換えられた、取消された、結び付けが取り消された） | 409 `quotation-source-not-current` | 残さない（画面が開いている間に看護師・検査会社が直した、普通の行き違い。拒否の記録を取り違えの未遂の意味に保つ） |

見つからない ID と別の医療機関の ID を「別の患者」と同じ符号にするのは、ID があるかないかを応答で区別させないため（`tenant-isolation.md` の 404 と同じ考え）。

## 4. モジュールと責任

### 4.1 Records（変える）

- 引用の表（5.1）、下書きへの出し入れ（6.2）、確定のときの照らしと版への写し（6.3）、訂正の下書きへの持ち越し（6.4）、読みの応答の引用と状態（6.5）、候補の読みの API（7.1）、書き出し（9節）。
- 予診の出所は同じモジュールの中の `PreinterviewReader`（`ListQuotableAsync` と、ID で今の状態を引く読みを足す）を使う。モジュールをまたぐ口は要らない（ADR-0043 の根拠）。
- 検査結果の口 `IQuotableLabValues`（4.2）を定める。
- 書き出しの取り込みで Orders が引用の検査結果の側を確かめるための公開の読み `IPortableRecordQuotationCheck`（9.3）を足す。

### 4.2 Records が定め、Orders が実装する口 `IQuotableLabValues`

`IPatientTimelineSource` と同じ向き（Records は Orders を参照しない。Orders が Records を参照して実装する）。`lab-results-import.md` 11節・`lab-results-review.md` 3.5・11節の約束のとおり。

```csharp
// Zero.Modules.Records（public）
public interface IQuotableLabValues
{
    // その患者の生きている結び付けの報告の、項目ごとの今の値（CurrentPatientLabValues を通す）。採取日の新しい順。
    Task<QuotableLabValuePage> ListCurrentAsync(PatientId patient, DateOnly? collectedFrom, DateOnly? collectedBefore, int limit, CancellationToken ct);

    // 引用の照らしと、読むときの状態。ids のそれぞれについて、patient の値として今の状態を返す。
    Task<IReadOnlyDictionary<LabResultRef, QuotedLabValueState>> GetStatesAsync(PatientId patient, IReadOnlyCollection<LabResultRef> ids, CancellationToken ct);
}
```

- 識別子は Records の側の型（`LabResultRef`・`LabReportRef`・`LabResultLinkRef`。`IGuidIdentifier`、空の GUID を拒む）で受け渡す。素の `Guid` にしない（Reception の `PreinterviewVersionRef` と同じ理由。公開の口の識別子の試験 `Issue244ReceptionDatabaseTests` の形）。
- `QuotableLabValue`：`ResultId`・`ReportId`・`LinkId`・`LinkNo`・`VersionNumber`・`ItemCode`・`ItemName`・`ValueText`（届いた文字のまま。HZ-529）・`Unit`（届いた文字。空は「単位なし」）・`CollectedOn`・`ReportedOn`・`SourceName`・`LabFlag`・`ReferenceComparison`・`CorrectionState`・`BlockedCorrection`（bool）・`ReviewState`。中身は `lab-results-review.md` 6.3 の項目と同じで、Orders は同じ照会から作る（別の照会を書かない）。`QuotableLabValuePage` は値の並びと `Truncated`。
- `QuotedLabValueState`：`Current(QuotableLabValue)`・`Superseded`（同じ報告・同じ項目に大きい版がある。結び付けは生きている）・`Withdrawn`（その患者への結び付けが取り消された。報告が別の患者に結び付け直されていても `Withdrawn` で、結び直した先の患者は返さない）・`NotOfPatient`（その患者に結び付いたことのない値、見つからない ID）。`Superseded`・`Withdrawn` には、その値の報告の `BlockedCorrection` も返す。
- 読める範囲は呼んだ要求の医療機関だけ（行単位のセキュリティと共通のフィルタ）。権限の確かめは呼ぶ側（Records）が行う（7節）。
- Orders の実装がない構成では起動を止める（DI の登録漏れを、引用の候補が黙って空になる形にしない）。

**#534 の実装後に確かめる点**（#534 はまだ取り込まれていない。設計メモの約束に合わせたが、実装で食い違いが出うる）：

1. `CurrentPatientLabValues` が、1つの患者について、値 ID・版の番号・報告 ID・結び付け ID と番号・`correctionState`・`blockedCorrection`・確認の状態を1回の照会で返す形になっているか（`IQuotableLabValues` の実装がこの照会を通るだけで済むか）。別の照会になっていれば、#535 の実装の PR で `CurrentPatientLabValues` に寄せる。
2. 「`Withdrawn` と `NotOfPatient` の区別」に要る「その患者に結び付いたことがある報告か」は、結び付けの行（取り消した行を含む）から引ける（`lab-results-import.md` 5.4）。#534 で結び付けの行の形が変わっていないか。
3. 値の版の数え方（`lab-results-review.md` 5.1：値の欄が変わった項目だけが次の版になる）が実装どおりか。変わらない項目の値 ID が訂正で変わらないことを、引用が「古くならない」前提にしている（6.3）。
4. 期間の絞り込みの日付（採取日）の型と、日本の日付で比べること。
5. `ValueText` の上限（取り込みメモ 4.3 の 200文字）と項目の名前の上限が、引用の行の CHECK（5.1）と同じか。

### 4.3 Orders（変える）

- `IQuotableLabValues` の実装（`CurrentPatientLabValues` と結び付けの行を読む）。
- 書き出しの取り込みで、引用の検査結果の側を確かめる（9.3）。Records の `IPortableRecordQuotationCheck` を読む（Orders は Records を参照できる向き。呼ぶ順 records → orders のとおり、Orders の部分が後に動く）。

### 4.4 変えないもの

Reception（受付の状態は引用で変わらない）、BillingLink（引用は会計連携に何も送らず、`IEncounterRecordFacts` にも数えない）、Patients、Access（新しい操作を足さない。7節）。

## 5. データモデル

共通の決まりは `visit-flow.md` 5節のとおり（`tenant_id`・行単位のセキュリティ・一意制約と外部キーに `tenant_id`、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId`、スキーマをまたぐ外部キーを張らない）。CHECK は、NULL になれる列を NULL にした行を当てて拒まれることを試験で確かめる（lessons「バックエンドとDB」の CHECK と NULL）。

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `records.record_draft_quotation`（新） | 保存期間あり（下書きと同じ） | SELECT、INSERT、UPDATE（`removed_revision` だけ。トリガーで守る） |
| `records.record_version_quotation`（新） | 確定版・保存期間あり | SELECT、INSERT |
| `records.preinterview_measurement`（一意を足す） | 変えない | 変えない |

性格 `finalized`・`retention` の表を足すので、関門のファイル（`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。`record_version_quotation` は `RecordsModule.AppendOnlyTables` にも載せる（lessons の #259）。

### 5.1 引用の行（下書きと版で同じ列の組）

下書きは削除の権限を持たない（保存期間のある表）ので、外した引用は行を消さず `removed_revision` を入れる。下書きの今の引用は「`removed_revision IS NULL` の行」。外した行が残るので、書いている間に何を引用して外したかも残る。

`records.record_draft_quotation`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー（`QuotationId`） |
| `record_id`・`version_number`・`attempt_number` | | 非NULL。`FOREIGN KEY (tenant_id, record_id, version_number, attempt_number) REFERENCES records.record_draft`（どの下書きの試みの引用か） |
| `patient_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, record_id, patient_id) REFERENCES records.clinical_record (tenant_id, id, patient_id)`**（引用の患者は記録の患者） |
| `section` | `text` | 非NULL、`CHECK (section = 'objective')`（S・A・P への引用は将来に値を足す） |
| `position` | `smallint` | 非NULL、`CHECK (position BETWEEN 1 AND 100)`、`UNIQUE (tenant_id, record_id, version_number, attempt_number, position)`。引用した順に1から振る（外しても番号を詰めない） |
| 出所と写し | | 下の「出所と写しの列」 |
| `quoted_at` | `timestamptz` | 非NULL、`now()` |
| `quoted_by` | `uuid` | 非NULL（下書きの書き手。アプリが守り、書き出しで確かめる） |
| `added_revision` | `integer` | 非NULL（引用を足した保存の後の下書きの `revision`） |
| `removed_revision` | `integer` | NULL か `> added_revision`（外した保存の後の `revision`） |

- 1つの下書きの試みで、外していない引用は100まで（アプリが 400 `quotation-too-many`。下の部分の一意と合わせて上限を守る）。
- 同じ出所を同じ下書きに2回引用しない：部分の一意の索引 `(tenant_id, record_id, version_number, attempt_number, source_kind, source_id) WHERE removed_revision IS NULL`。
- 所有者のトリガー（BEFORE UPDATE）：`removed_revision` 以外の列の書き換えと、`removed_revision` の NULL 以外からの書き換えを拒む。BEFORE INSERT・UPDATE：下書きが確定済み（`finalized_version_id IS NOT NULL`）か破棄済みなら拒む（確定・破棄の後に引用が変わらない）。ただし INSERT の側は、書き出しの取り込みの入れる順と合うときだけ置く（9.1）。

`records.record_version_quotation`（確定した版の引用。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー（下書きの引用と同じ ID を使う。どの下書きの引用から来たかを ID でたどれる） |
| `version_id`・`record_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, version_id, record_id) REFERENCES records.record_version (tenant_id, id, record_id)` |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, record_id, patient_id) REFERENCES records.clinical_record (tenant_id, id, patient_id)` |
| `section`・`position` | | 下書きと同じ CHECK。`UNIQUE (tenant_id, version_id, position)`、`UNIQUE (tenant_id, version_id, source_kind, source_id)` |
| 出所と写し | | 下の「出所と写しの列」 |
| `quoted_at`・`quoted_by` | | 下書きの行の写し |

- 所有者のトリガー（BEFORE INSERT）：版の行が同じトランザクションで作られたもの（版の確定の中）でなければ拒む、までは求めない（版の表と同じく `zero_app` は INSERT だけで、書き換え・削除・TRUNCATE をトリガーで拒む）。版の引用が確定した下書きの外していない引用と同じ組であることは、アプリが確定の手順で守り（6.3）、書き出しの取り込みで確かめる（9.3）。

**出所と写しの列**（2つの表で同じ）

| 列 | 型 | 予診の測定値（`source_kind = 'preinterview_measurement'`） | 検査結果（`source_kind = 'lab_result'`） |
| --- | --- | --- | --- |
| `source_kind` | `text` | 非NULL、`CHECK (source_kind IN ('preinterview_measurement', 'lab_result'))` | |
| `source_id` | `uuid` | 測定値の ID | 値の ID（`orders.lab_result.id`。版の行） |
| `preinterview_version_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, source_id, preinterview_version_id, patient_id) REFERENCES records.preinterview_measurement (tenant_id, id, version_id, patient_id)`**（MATCH SIMPLE。測定値の患者が引用の患者＝記録の患者であることを DB で守る） | NULL |
| `lab_report_id`・`lab_link_id` | `uuid` | NULL | 非NULL（引用したときの報告と、生きていた結び付け。スキーマをまたぐので外部キーなし。アプリと書き出しで確かめる） |
| `lab_result_version` | `integer` | NULL | 非NULL、1以上 |
| `item_name` | `text` | 引用したときの項目の名前（1〜40文字） | 届いた項目の名前（取り込みの列と同じ上限） |
| `value_text` | `text` | 項目の桁にそろえた値の文字（`MeasurementValue.Format`。`preinterview.md` 6.5） | 届いた値の文字のまま（`7.40` を `7.4` にしない。HZ-529） |
| `unit` | `text` | UCUM の符号（`MeasurementUnit` の符号。表示名は画面の1か所。`preinterview.md` 15節） | 届いた単位の文字。単位なしは空文字 |
| `measured_at` | `timestamptz` | 非NULL（版の測った日時） | NULL |
| `collected_on` | `date` | NULL | 非NULL（採取日） |
| `recorded_by` | `uuid` | 非NULL（版を記録した職員） | NULL（記録した人は検査会社。読むときに報告から検査会社の名前を返す） |

- 種類ごとの組の CHECK（NULL を素通りさせないよう `IS NOT NULL` を明示する）：`(source_kind = 'preinterview_measurement' AND preinterview_version_id IS NOT NULL AND measured_at IS NOT NULL AND recorded_by IS NOT NULL AND lab_report_id IS NULL AND lab_link_id IS NULL AND lab_result_version IS NULL AND collected_on IS NULL) OR (source_kind = 'lab_result' AND lab_report_id IS NOT NULL AND lab_link_id IS NOT NULL AND lab_result_version IS NOT NULL AND collected_on IS NOT NULL AND preinterview_version_id IS NULL AND measured_at IS NULL AND recorded_by IS NULL)`。
- `item_name`・`value_text`・`unit` は制御文字なし、長さは出所の列の CHECK と同じ上限（4.2 の「#534 の実装後に確かめる点」の5）。
- 予診の測定値の表に `UNIQUE (tenant_id, id, version_id, patient_id)` を足す（上の複合の外部キーの参照先）。既存の行は一意なので移行で失敗しない。
- 写しの値の比較（引用の値が出所と同じか）は、保存の手順でサーバーが出所から作ることで守る。画面から値を受けない（7.2）。

## 6. 規則と手順

### 6.0 照合（すべての操作に共通）

記録をパスに持つ操作（候補の読み・保存・確定）は、本文（読みはクエリ）の `patientId`・`encounterId` を記録の行の患者・受付と照らし、違えば今の 409 `record-context-mismatch`（何も書かない）。**引用の候補の読みの照合で違ったときは、拒否の記録を残す**（lessons「照らし合わせは閲覧にも当てる」）。今の保存・確定の `record-context-mismatch` は拒否の記録を残していない。引用を含む保存（本文に `quotations` がある保存）で `record-context-mismatch` になったときも、拒否の記録を残す（引用の向きの取り違えの未遂に当たるため）。`quotations` のない保存・確定は今のまま変えない。

### 6.1 引用の候補（REQ-303 の4・6）

- 予診：`PreinterviewReader.ListQuotableAsync(記録の患者)`（`preinterview.md` 6.9。取消していない予診の今の版の測定値だけ）。
- 検査結果：`IQuotableLabValues.ListCurrentAsync(記録の患者, …)`（生きている結び付けの報告の今の値だけ）。
- **候補の患者は、要求の本文やクエリの患者でなく、記録の行の患者**。クエリの `patientId`・`encounterId` は記録の患者・受付と照らすためだけに使う（6.0）。
- 期間：予診は測った日時の日本の日付、検査結果は採取日で `from`・`before` を当てる。既定は絞らない。件数は種類ごとに上限（既定 200、最大 500）で切り、切ったら `truncated = true`（「ない」と読ませない）。

### 6.2 下書きへの出し入れ（`PUT /api/records/{recordId}/draft` に `quotations` を足す）

本文の `quotations` は任意。**ないときは引用を変えない**（今の画面・試験の本文のまま動く）。あるときは、下書きの外していない引用の全部の一覧（順は問わない）：`[{ "sourceKind": "preinterview_measurement" | "lab_result", "sourceId": "<uuid>" }]`。値・単位・日時は受けない（知らない項目は 400）。

今の保存の手順（`RecordsEndpoints.SaveAsync`：照合 → 下書きのロック → 書き手か → 破棄・確定済みか → `revision` の比べ）の後、下書きを書く前に：

1. 一覧の形の確かめ：同じ出所が2回あれば 400 `quotation-duplicated`、101以上なら 400 `quotation-too-many`、種類が知らない値なら 400。
2. 今の下書きの外していない引用と比べ、一覧にない引用を「外す」、一覧にあって下書きにない出所を「足す」に分ける。どちらもなければ引用には何もしない。
3. 「足す」の出所ごとに状態を引く（予診は `PreinterviewReader` の ID で引く読み、検査結果は `IQuotableLabValues.GetStatesAsync(記録の患者, …)`）。
4. 1つでも「記録の患者の値でない」（3.4）があれば、409 `quotation-source-not-of-patient`（本文に当たった一覧の位置だけを返す。値・患者は返さない）。何も書かない（下書きの4欄・診療の日時も変えない）。拒否の記録を新しいトランザクションで書く（8節）。
5. 1つでも「今の値でない」があれば、409 `quotation-source-not-current`（当たった一覧の位置と状態 `superseded`・`withdrawn` を返す）。何も書かない。拒否の記録は残さない。
6. 足す出所の写しを、3で引いた出所の値から作り、行を足す（`position` は下書きの最大＋1）。外す行に `removed_revision` を入れる。下書きの `revision` は今のとおり1つ上がる（引用だけを変えた保存も1回の保存）。
7. 応答に、今の引用の一覧（7.3 の形）を足す。

4・5の確かめは4欄の保存より前に行い、拒んだら4欄も書かない（受入条件「下書きは変わらず」。自動の保存で4欄の入力が失われないよう、画面は 409 を受けたら引用を除いた一覧で送り直す。14節）。

### 6.3 確定（`POST /api/records/{recordId}/finalize`）

今の確定の手順（`visit-flow.md` 6.2、`record-corrections.md` 6.x）の「版を書く」前に：

1. 下書きの外していない引用をすべて、6.2 の3と同じ読みで照らし直す。
2. 「記録の患者の値でない」があれば 409 `quotation-source-not-of-patient`、拒否の記録（予診は DB の外部キーがあるので起きないはずの経路で、検査結果の結び付け直しの後でも `Withdrawn` になるので、通常は起きない。細工した要求と DB の不整合の守り）。
3. 「今の値でない」があれば 409 `quotation-source-changed`（下書きの引用の ID と状態の一覧を返す）。何も書かない。画面は該当の引用に印を出し、医師が外すか、今の値で引用し直してから確定し直す（14節）。
4. 版の行を書いた後、外していない引用を版の引用の行に写す（同じ ID・`position`・出所・写し・`quoted_at`・`quoted_by`）。

予診の測定値は訂正で ID が変わる（`preinterview.md` 6.9）ので、引用した予診の別の項目だけが訂正されても、引用した測定値は「今の値でない」になる。同じ項目・同じ値の新しい測定値に黙って付け替えない（出所の参照を医師の知らないうちに変えない）。画面は「今の値で引用し直す」を1操作で出す（14節）。

### 6.4 訂正・追記・書き直し・破棄

| 操作 | 引用の扱い |
| --- | --- |
| 訂正の下書きを作る（`record-corrections.md`） | 元の版の引用を、同じ出所・写し・`quoted_at`・`quoted_by` のまま、新しい ID で訂正の下書きの引用に写す（`added_revision = 1`）。確定のときに 6.3 で照らし直すので、引用の後に訂正された値は訂正の版に「今の値」として残らない |
| 追記（`record-addenda.md`） | 追記は別の記録で、引用なしで始まる。元の記録の引用は写さない。追記の下書きにも同じ形で引用できる（追記の患者は元の記録の患者） |
| 書き直し（`record-corrections.md` 3.4。取消した記録を別の患者の受付へ写す） | **引用を写さない**（4欄の文だけを写す）。写す元は別の患者の記録で、引用は別の患者の値だから。予診の引用は DB の外部キーでも入らない（患者が違う） |
| 下書きの破棄 | 引用の行は破棄した試みの行として残る（消さない）。やり直しの試みは引用なしで始まる（訂正のやり直しは元の版から写し直す） |
| 記録の取消 | 版の引用は残る（記録の中身の一部）。取消した記録の引用は候補・時系列に出ない（記録ごと出ない） |

### 6.5 読むときの引用と状態

引用を返す読み（7.3）は、引用ごとに出所の今の状態を返す：

- `sourceState`：`current`（今の値）／`superseded`（引用の後に出所が訂正された）／`withdrawn`（予診が取消された、または検査結果の結び付けが取り消された）。
- `blockedCorrection`（検査結果だけ。報告に取り込めていない訂正がある。`lab-results-review.md` 6.10）。

確定した版の写しは変えず、状態だけを読むときに決める（記録は追記だけ。REQ-320）。状態を引けなかったとき（Orders の読みの失敗）は、読み全体を失敗にせず `sourceState = unknown` を返し、画面は「出所の状態を確かめられませんでした」と出す（記録の本文は読めるようにする。状態のない引用を「今の値」と読ませない）。

引用の行を返すすべての場所（lessons「画面」の、印が付く値を読む場所を全部並べる）：

| 読み | 返すもの |
| --- | --- |
| 受付ごとの記録の一覧（`GET /api/encounters/{encounterId}/records`）の下書きと確定した版 | 引用の一覧と状態（7.3） |
| 版の一覧と中身（`GET /api/records/{recordId}/versions`、`…/versions/{versionId}`） | 版ごとの引用の一覧と状態。古い版の引用も、その版の写しのまま返す |
| 過去の記録の時系列（`GET /api/record-history/{patientId}`、`record-history.md`） | 行ごとに `quotationCount` と `quotationSourceChanged`（今の版の引用に `current` でないものがあれば true）。値は返さない（行から版の中身へ移って見る） |
| FHIR の往復変換（`fhir-interchange.md`。記録の版の DocumentReference） | 版の中身の O の文の後に、引用を1か所の書式（Records の `QuotationText.Format`。例「引用：血圧（上） 138 mm[Hg]（測定 2026-12-16 10:03、記録 看護師A）」）の文で足す。出所の参照（Observation への参照）は、予診・検査結果の Observation への変換を作るチケットで足す（13節）。状態は出さない（版の中身だけを出す） |

## 7. API

権限は今の表を変えない。引用の候補の読みと引用を足す保存は `record.physician.write`（医師。記録を書く操作）で行い、加えて出所の種類ごとに今の読みの操作を持つかを確かめる：予診は `Operation.PreinterviewRecordView`（`preinterview.record` の閲覧）、検査結果は `Operation.RecordHistoryReadView`（`record.history.read` の閲覧。`lab-results-review.md` 7節が `record_history.read` と書いている操作）（どちらも医師は持つ。REQ-701 の表）。持たない種類は候補に出さず、その種類の引用を足す保存は 403（拒否の記録）。

### 7.1 `GET /api/records/{recordId}/quotation-candidates?patientId=&encounterId=&from=&before=&limit=`

照合（6.0）。記録が見えなければ 404。応答：

```json
{
  "patientId": "…",
  "preinterviewMeasurements": [
    { "sourceKind": "preinterview_measurement", "sourceId": "…", "preinterviewId": "…", "versionId": "…", "versionNumber": 1,
      "encounterId": "…", "sameEncounter": true, "itemName": "血圧（上）", "value": "138", "unit": "mm[Hg]",
      "measuredAt": "2026-12-16T10:03:00+09:00", "recordedBy": { "staffId": "…", "displayName": "看護師A" }, "quoted": false }
  ],
  "labValues": [
    { "sourceKind": "lab_result", "sourceId": "…", "reportId": "…", "linkNo": 1, "versionNumber": 1, "itemCode": "…", "itemName": "HbA1c",
      "valueText": "7.2", "unit": "%", "collectedOn": "2026-11-19", "reportedOn": "2026-11-20", "sourceName": "架空検査センター",
      "labFlag": null, "referenceComparison": "above", "correctionState": "none", "blockedCorrection": false, "reviewState": "reviewed", "quoted": false }
  ],
  "preinterviewTruncated": false,
  "labTruncated": false
}
```

- `quoted`：この記録の今の下書きに既に引用している出所か（二重に押させない）。
- `referenceComparison`・`labFlag` は検査結果の表（`lab-results-review.md` 7.1）と同じ値で、候補の表示にだけ使う。引用の写しには入れない（記録に比較の印を残さない。10節）。
- 監査：応答に患者の値を出すので `IPatientAccessAudit.OpenAsync`（受付ごとの記録の一覧と同じ扱い）。

### 7.2 `PUT /api/records/{recordId}/draft`（変える）

本文に任意の `quotations`（6.2）。応答に `quotations`（7.3 の形）を足す。新しい失敗：400 `quotation-duplicated`・`quotation-too-many`、403（出所の種類の読みの操作がない）、409 `quotation-source-not-of-patient`（`positions`）・`quotation-source-not-current`（`items: [{ position, state }]`）。

### 7.3 引用の形（読みの応答の中）

```json
{ "quotationId": "…", "section": "objective", "position": 1, "sourceKind": "lab_result", "sourceId": "…",
  "itemName": "HbA1c", "value": "7.2", "unit": "%", "measuredAt": null, "collectedOn": "2026-11-19",
  "recordedBy": null, "sourceName": "架空検査センター", "reportId": "…", "linkNo": 1, "preinterviewId": null,
  "quotedAt": "…", "sourceState": "current", "blockedCorrection": false }
```

- 予診は `measuredAt`・`recordedBy`（職員 ID と表示の名前）・`preinterviewId` を、検査結果は `collectedOn`・`sourceName`（読むときの検査会社の名前）・`reportId`・`linkNo` を持つ（出所を開く［元の記録を見る］のため）。
- 他人の下書きの見え方（REQ-302 の4）は今の下書きの決まりのまま（引用だけ別に見せない）。

### 7.4 `POST /api/records/{recordId}/finalize`（変える）

新しい失敗：409 `quotation-source-changed`（`items: [{ quotationId, state }]`）、409 `quotation-source-not-of-patient`。

## 8. 監査

| 符号 | いつ | 中身（REQ-704 の2：値・患者の情報の文字は入れない） |
| --- | --- | --- |
| 既存の `record.draft_saved` | 引用を変えた保存も含む | 今のまま（記録の患者、記録） |
| 既存の `record.finalized` | 確定 | 今のまま |
| **`record.quotation_denied`（新。拒否）** | 6.2 の4・6.3 の2（出所が記録の患者の値でない）、7.1・7.2 の出所の種類の読みの操作がない 403、6.0 の照合で違ったとき（候補の読みと、`quotations` を含む保存） | 患者：記録の患者。対象：記録（`ClinicalRecord`）。職員・時刻は監査の行の共通の列 |
| 既存の `patient.viewed` | 7.1 | 記録の患者 |

- 拒否の記録に、送られた出所の ID と出所の患者を入れない。監査の行は中身の列を持たず（REQ-704 の2）、出所の患者を記録の患者の監査の行に書くと、別の患者の識別子が記録の患者の監査に混ざる。取り違えの未遂があった事実（誰が・いつ・どの記録で）を残すのが目的で、これで足りる【推測】。
- ログには記録 ID・符号・位置だけを出し、値・項目の名前・患者の情報を出さない。

## 9. 書き出し・取り込み（`tenant-export.md` に実装の PR で足す。20.2 の A）

#733 は取り込み済みなので、実装の PR が同じ PR で次を行う（チケットの書き出しの受入条件、`tenant-export.md` 20.2 の「#733 の後に検査の表・列を足す PR」の決まり。引用の表は Records の表だが、検査結果を指す列を持つので同じ扱いにする）。

### 9.1 項目の種類と形の版

- Records の部分に `records.record_draft_quotation`（`records/record_draft_quotation.ndjson`、並べ方 `recordId`・`versionNumber`・`attemptNumber`・`position`）と `records.record_version_quotation`（`records/record_version_quotation.ndjson`、`versionId`・`position`）を足す。全部の列を書き、ID を保つ（2.2節）。
- 形の版を1つ上げる（実装の時点の main の版の次）。古い版の書き出しは引用を0件として読む（引用のなかった時代の書き出しなので知らせは要らない。足すだけの変更。5.4 の版の決まり）。古い版を名乗りながら引用のファイルを持つ書き出しは、知らない項目の種類として拒む。
- 入れる順：引用の行は、指す下書き・版の行の後に入れる。5.1 の「確定済み・破棄済みの下書きには引用を足せない」トリガーは、今の取り込みが下書きを最後の状態の行のまま INSERT する（確定済みの下書きの行が先に入る）なら、取り込みの引用の INSERT を拒む。実装の PR で今の Records の入れる順を確かめ、(a) 下書きを確定の印なしで入れ、引用を入れてから版と確定の印を入れる順にできればトリガーを置く、(b) できなければこのトリガーは置かず、確定済みの下書きに引用を足さないことはアプリの手順（6.2 の前の「確定済みか」の確かめ）と取り込みの (Q4)・(Q5) で守る。取り込みの間だけトリガーを外す・接続の利用者で分ける形はとらない（lessons「表の権限で守る設計は、所有者の権限で動く経路も数える」）。

### 9.2 Records が確かめること（取り込みの中。どれかに反したら取り込み全体を取り消す）

| 番号 | 確かめること | 符号（案） |
| --- | --- | --- |
| (Q1) | 引用の患者が記録の患者（DB の外部キー） | `reference.patient_mismatch` |
| (Q2) | 予診の引用：測定値・版が実在し、測定値の患者が引用の患者（DB の外部キー）。引用の時刻に、その版が予診の今の版で（`recorded_at <= quoted_at` で、`quoted_at` 以前に記録された後の版がない）、予診が取消されていない（取消の `voided_at` が `quoted_at` より後か、取消がない） | `reference.missing`、`records.quotation_source_not_current_at_time` |
| (Q3) | 予診の引用の写しが出所と同じ：`value_text` が測定値の `value` を項目の桁で書いた文字、`unit`・`measured_at`・`recorded_by` が測定値・版と同じ、`item_name` が引用の時刻の項目の名前（`measurement_item_change` の、`quoted_at` 以前の最後の行の `name`） | `records.quotation_snapshot_mismatch` |
| (Q4) | `quoted_by` が下書きの書き手で、書き出しの職員として実在する。`quoted_at` が下書きの最後の保存の時刻以前 | `reference.missing`、`records.quotation_quoted_by_not_author` |
| (Q5) | 版の引用の組（出所・写し・`position`・ID）が、その版を確定した下書きの試みの外していない引用の組と同じ。版の引用の `quoted_at` が版の確定の時刻以前 | `records.quotation_version_mismatch` |
| (Q6) | 外していない引用が下書きの試みごとに100以下、同じ出所が2回ない（DB の索引も拒む） | `records.quotation_too_many`、`value.duplicate` |
| (Q7) | 書き直しの記録（`rewrite_of_record_id` がある記録）の版1の引用の出所が、写す元の記録の引用の出所と1つも同じでない（写す元は別の患者なので、同じなら細工） | `records.quotation_copied_by_rewrite` |

### 9.3 Orders が確かめること（Orders の部分の取り込みの中。Records の公開の読み `IPortableRecordQuotationCheck.GetLabQuotationsAsync()` で、取り込んだ引用の検査結果の側を読む）

| 番号 | 確かめること | 符号（案） |
| --- | --- | --- |
| (QL1) | `source_id` の値の行が実在し、その報告が `lab_report_id`、版の番号が `lab_result_version` | `reference.missing`、`orders.quotation_source_mismatch` |
| (QL2) | `lab_link_id` の結び付けが実在し、報告が `lab_report_id`、患者が引用の患者。結び付けの時刻が `quoted_at` 以前で、取消がないか取消の時刻が `quoted_at` より後 | `orders.quotation_link_mismatch`、`orders.quotation_link_not_live_at_time` |
| (QL3) | 引用の時刻に、その値が同じ報告・同じ項目の今の版（`quoted_at` 以前に取り込まれた版のうち最大。`lab-results-review.md` 12節の確認の項目の確かめと同じ数え方） | `orders.quotation_source_not_current_at_time` |
| (QL4) | 写しが出所と同じ：`item_name`・`value_text`・`unit` が値の行と文字のまま同じ、`collected_on` が報告の採取日 | `orders.quotation_snapshot_mismatch` |

- 元の入口（6.2）が境界でかける検査（患者・今の値・写しは出所から作る）を、取り込みでも同じにかけるための確かめ（lessons「設計メモ・調査」の書き出しの範囲に表を足すとき）。書き出しが写しの値を細工して、出所の印が別の値を裏付ける形を通さない。
- 細工した書き出しを何も書かずに拒む試験（件数とハッシュ値を書き直して目録の確かめを通した上で）：(qx-a) 引用の `patientId` を同じ医療機関の別の患者に（記録の `patientId` はそのまま）、(qx-b) 予診の引用の `sourceId` を別の患者の測定値に（`patientId` もそろえて書き換え）、(qx-c) 検査結果の引用の `labLinkId` を別の患者の結び付けに、(qx-d) 写しの `valueText` を書き換え、(qx-e) `quotedAt` を出所の訂正の後にずらし、(qx-f) 版の引用を下書きにない出所に、(qx-g) 書き直しの記録に写す元の引用を写す。

## 10. 医療機器プログラムの見通し

- 引用は値と出所の写しで、比較の印・計算値を持たない（REQ-302 の6、[R-SaMD] F-14・F-15）。候補の表示には検査会社の基準範囲との比べ（`lab-results-review.md` 6.2。REQ-603 の3 で決めた表示）を出すが、引用の写し・記録の版には入れない。目標値と比べない（CASE-01-S3）。
- 状態（`superseded`・`withdrawn`）は出所の記録の事実で、値の良し悪しの判断ではない。
- 以上により、この機能は記録と表示にとどまり、医療機器プログラムに当たる部品を含まない（ADR-0007）。

## 11. どう確かめるか

### 11.1 自動の試験（実DB。名前に `QT-xx` と受入条件を入れる）

| 番号 | 確かめること |
| --- | --- |
| QT-01 | 候補（REQ-303 の4）：P1 の記録の候補に、P1 の取消していない予診の今の版の測定値と、生きている結び付けの報告の今の値だけが出る。訂正で置き換えられた版の測定値・取消した予診・訂正前の版の検査結果・結び付けを取り消した報告の値は出ない。期間・上限・`truncated` |
| QT-02 | 引用を足す保存：写しが出所の値（予診は項目の桁の文字と UCUM の符号、検査結果は届いた文字のまま `7.40`）で作られ、本文に値を入れると 400。`quotations` のない保存は引用を変えない。外すと `removed_revision` が入り、行は残る。同じ出所の2回・101件は 400。`revision` の食い違いは今の 409 |
| QT-03 | 【患者の照合】書く側（REQ-303 の6、CASE-01-S1）：P1 の下書きに P1' の測定値・P1' の HbA1c 8.3% の値・見つからない ID・別の医療機関の ID を送ると、どれも 409 `quotation-source-not-of-patient`、下書きの4欄・`revision`・引用の行が変わらず、`record.quotation_denied` の拒否の記録が残る。同じ本文に正しい引用と4欄の変更が混ざっていても何も書かない |
| QT-04 | 【患者の照合】読む側：P1 の記録の候補に P1' の値が出ない。`patientId=P1'` で P1 の記録の候補を読むと 409 `record-context-mismatch` で拒否の記録が残り、値を返さない。同じ医療機関の別の患者の値を拾わない・別の医療機関を返さない試験と、照会の患者の絞りを外すと落ちる試験を組にする（lessons「同じ患者のほかの記録を探す読み」） |
| QT-05 | DB の守り：`zero_app` で、予診の引用の患者を記録の患者と変えた行、測定値の患者と違う引用の行、種類の組の CHECK に反する行（NULL を当てた行を含む）、確定済みの下書きへの引用の INSERT、引用の行の `removed_revision` 以外の UPDATE、版の引用の UPDATE・DELETE を拒む |
| QT-06 | 今の値でない引用：画面を開いた後に看護師が予診を訂正・取消した、検査会社の訂正が入った、結び付けが取り消された、の3つで、その出所を足す保存は 409 `quotation-source-not-current`（状態つき）、拒否の記録は残らない |
| QT-07 | 確定（REQ-303 の4、6.3）：引用つきで確定すると版の引用が下書きの外していない引用と同じ組で残り、外した引用は残らない。下書きに引用した後で出所が訂正・取消・結び付けの取消になると、確定は 409 `quotation-source-changed` で何も書かない。引用し直すと確定できる。予診の別の項目だけを訂正した場合も、引用した測定値は付け替わらず 409 |
| QT-08 | 読むときの状態（6.5）：確定した版の引用は写しのまま、出所の訂正・取消・結び付けの取消の後に `sourceState` が `superseded`・`withdrawn` になり、検査結果の `blockedCorrection` が出る。6.5 の表の全部の読み（受付ごとの一覧の下書きと版、版の一覧と中身、時系列の `quotationSourceChanged`）で確かめる。Orders の読みが失敗すると `unknown` で、記録の本文は読める |
| QT-09 | 訂正・追記・書き直し・破棄（6.4）：訂正の下書きが元の版の引用を持ち越し、確定のときに照らし直される。追記は引用なしで始まる。書き直しは4欄だけを写し、引用を写さない（CASE-01-S1 の向き：P1' の記録を取消して P1 へ書き直すと、P1 の新しい記録に P1' の引用がない）。破棄した試みの引用は残り、やり直しは引用なしで始まる |
| QT-10 | 権限：医事職員・看護師・管理栄養士は候補の読み・引用を足す保存が 403（今の `record.physician.write` の表のまま）。書き手でない医師の引用を足す保存は今の 403 と拒否の記録 |
| QT-11 | 二重送信・同時：同じ `expectedRevision` の2つの保存は今のとおり片方が 409。同じ出所を足す2つの保存が同時に来ても、外していない引用は1つ（部分の一意） |
| QT-12 | 医療機関の分離：別の医療機関の記録の候補は 404、別の医療機関の出所 ID は `not-of-patient`、行単位のセキュリティで引用の表が読めない（REQ-703、NFR-015 の1） |
| QT-13 | 書き出し（9節）：引用つきの下書き・版（予診と検査結果、外した引用、訂正の版、書き直しの記録）が往復し、元と比べて同じになる。9.3 の (qx-a)〜(qx-g) を何も書かずに拒む。古い版の書き出しは引用0件で入る |
| QT-14 | 通し（`web/e2e/case01.e2e.ts` の場面5。CASE-01-R5・S1）：医師Aが P1 の診察画面で予診の血圧・脈拍・体重と HbA1c を O欄に引用し、確定すると、版の引用の出所が P1 の D0 の予診と D-27 の検査結果を指し、記録の表示に出所（測った日時・記録した看護師A、採取日・検査会社）が出る。P1 の候補に P1' の HbA1c 8.3% が出ない。P1' の値の ID を API で送ると拒まれる |
| QT-15 | 主な防御の順番の試験（`design-and-verification.md` 3.5）：種を固定した乱数で、予診の記録・訂正・取消、検査結果の取り込み・訂正・結び付けの取消、引用を足す・外す保存、確定、訂正の下書き、P1・P1' の切り替えを並べ、各操作の後に「どの記録の引用も、引用の患者＝記録の患者＝出所の患者（引用の時点）」と「確定した版の引用の写しが変わらない」を確かめる。落ちたら種と操作の列を出す |

わざと壊して試験が落ちるかを見る（主な防御を作るので行う）：6.2 の4で出所の患者の照らしを外す（QT-03 が落ちる）、候補の読みで記録の患者の代わりにクエリの `patientId` を使う（QT-04）、確定の照らし直しを外す（QT-07）、予診の引用の複合の外部キーを外す（QT-05）、取り込みの (Q3)・(QL2) を外す（QT-13）。実装の PR の「確かめたこと」に書く。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- `scripts/dev-app.sh` で起動し、看護師で P1 の予診を記録、医事職員で P1 と P1' の架空の結果を取り込み、医師で `curl` により 7.1 → 7.2 → 7.4 を通す。DB の引用の行と版の引用の行を `psql` で見る。
- P1' の値の ID を P1 の下書きに送り、409 と拒否の記録、下書きの `revision` が変わらないことを見る。
- 予診を訂正してから確定し、409 `quotation-source-changed` を見る。引用し直して確定した後、さらに予診を取消し、版の読みで `withdrawn` を見る。
- 書き出し → 別の医療機関へ取り込みの往復を手で1回行う。
- ログに値・項目の名前・氏名が出ていないことを見る。
- 画面ができた後（14節）は、ブラウザで K-04 を 1366×768 と 1920×1080 で通す。

## 12. `clinical-record.md` の前提2との関係

前提2「O欄の引用と療養計画書の差し込みは、値の正本（予診・検査結果）から値を写して出所への参照を残す形で足り、記録の中に構造化した値の欄を持たなくてよい」は、この設計で崩れない。引用の行は出所の写しで、医師が値を入れる欄ではなく、値の正本は予診・検査結果のままである。

前提2が外れた（正本にない値を記録からもう一度使う場面が多い）と分かったときは、`source_kind` に「記録の中で医師が入れた値」の種類を足す形で入る（出所の列の組と CHECK を足すだけで、引用の行・候補・照らし・書き出しの形は変えずに使える）。実装の PR で `clinical-record.md` の前提2の「作って確かめた結果」に、この設計で作ったことを書く。

## 13. 後のチケットとの約束

| 後のもの | 約束する形 |
| --- | --- |
| 療養計画書の差し込み（M3-20b） | 同じ候補の読み（予診は `ListQuotableAsync`、検査結果は `IQuotableLabValues`）と、出所と写しの列の組を使う。文書の側に引用の表を置くときも、6.2・6.3 と同じ照らし（記録の患者の今の値）と拒否の記録にする |
| 問診（M3-17） | 問診の値を引用するなら `source_kind` に種類を足す（出所の列と、複合の外部キーか口の照らし） |
| 予診・検査結果の FHIR の Observation | 6.5 の FHIR の行で文として出している引用を、Observation への参照（`DocumentReference.context.related` など）に変える。写しの文は残す |
| 引用の後の訂正・取消の知らせ（15節の1） | 状態は 6.5 の読みで決まる。知らせを作るときは、出所から引用している記録を引く Records の公開の読み（出所の ID → 記録・版・書き手）を足し、Orders の取消の知らせ（`lab-results-review.md` 6.7）と同じ「出来事＋相手の決まり＋既読の行」の形にする |
| S・A・P への引用 | `section` の CHECK に値を足す |

## 14. 画面と操作の流れ

画面を伴う（`design-and-verification.md` 2.1：X.記録の区画に新しい要素（書き換えられない引用の行と状態の印）を足し、X.参照の2つのタブに引用の操作を足す。患者の取り違えと記録の状態の見せ方に関わる）。体験の設計（`experience-design.md` の F-医師-3、X.記録・X.参照の行、K-04）の置き場は決まっているので、器の中の置き場の変更はないが、新しい部品の形を決める必要がある。画面設計担当（`ux-designer`）が、この設計メモに「画面と操作の流れ」の節と見本（`design/mocks/`）を**別の PR** で足し、`clinical-safety-reviewer` が確かめる（API とデータの形の整合は `architect` が見る）。

画面の節に必ず入れること（API はこれらを区別できる形にしてある）：

1. 引用の行は O欄の区画の中に、医師の文と見分けられる形で出し、値の文字を書き換えさせない（外す・引用し直すだけ）。出所（予診：測った日時・記録した職員、検査結果：採取日・検査会社）を文字で出す（REQ-303 の4）。
2. 候補は X.参照の「本日と前回」（予診）と「検査結果」（検査結果）から引用する。候補の読みは開いている患者の切り替えの共通の仕組みを通し、応答の `patientId` が開いている患者と違えば出さない（HZ-006・007）。
3. 409 `quotation-source-not-of-patient`・`quotation-source-not-current` を受けたとき、4欄の入力を失わずに、引用だけを除いて自動の保存を送り直す流れと、知らせの文。
4. 確定の 409 `quotation-source-changed` で、当たった引用に印を出し、［外す］と［今の値で引用し直す］を出す流れ。
5. `sourceState`（`superseded`・`withdrawn`・`unknown`）と `blockedCorrection` を、引用の行を出す全部の場所（6.5 の表）で文字で出す。印の強さは、印が促す操作（元の記録を開いて確かめる）から決める（lessons「画面」）。
6. 候補の `truncated`、出所の種類の読みの権限がない場合（今は医師だけが使うので起きないが、空と区別する）。
7. 単位の表示名は予診の1か所の変換を使う（生の UCUM の符号を出さない）。検査結果の単位・値は届いた文字のまま。

## 15. 未決事項と残る危険

1. **引用の後の訂正・取消を書き手に知らせるか**（`lab-results-review.md` 11節、`lab-results-import.md` 11節、HZ-133・HZ-528 の申し送り）。この設計は、記録を読むすべての場所で状態の印を出し、訂正の版の確定では古い引用を止めるところまで作る。書き手へ押し出す知らせは作らない。理由：検査結果の訂正・結び付けの取消は、確認する医師と確認した医師に既に知らせが出る（`lab-results-review.md` 6.7・6.10）。予診の訂正・取消は同じ受付の中で起きることが多く、確定の前なら 6.3 で止まる。確定の後の訂正で、引用した医師が確認する医師と違う場合は知らせが届かない。知らせの相手の決まりを、M3-07（結果への対応）の知らせと一緒に設計するのがよい【推測】。後のチケット案：「引用した記録の書き手に、出所の訂正・取消を知らせる」（目的：引用した値の誤りに書き手が気づく。受入条件：13節の形。依存：#535・M3-07。リスク区分：A。触るモジュール：Records・Orders・画面）。PM が臨床安全のレビューの結論と合わせて決める。
2. 予診の別の項目だけを訂正しても、引用した測定値は「今の値でない」になる（6.3）。同じ項目・同じ値の新しい測定値に自動で付け替えない。確定の 409 が多すぎると分かったら、画面の［今の値で引用し直す］で足りるかを、CASE-01 の数え直し（M3-23）で見る。
3. 拒否の記録に、送られた出所と出所の患者を残さない（8節）。取り違えの未遂の調べで出所が要ると分かったら、追記だけの表を Records に足す（lessons の「操作の記録に残る」の形）。
4. 確定の照らしとコミットの間に、前の受付の予診の訂正・検査会社の訂正が入ると、確定した版に古い引用が残りうる（3.3。ロックを取らない）。その場合も読むときの印がすぐに出る。危険事象の「残る危険」に書く。
5. 引用の候補を医師以外（看護記録・栄養指導の記録。REQ-305・306）に広げるときは、7節の権限（出所の種類ごとの読みの操作）を、その記録を書く操作に合わせて足す。管理栄養士の予診の絞り込み（`preinterview.md` 6.8）を候補にも掛ける。

## 16. ほかの文書との関係（実装の PR で直すもの）

1. `hazards.md`：HZ-006 に引用の向き（QT-03・QT-04・QT-14）を結び付ける。HZ-133 の「まだ確かめていないこと」の M3-06 の部分を、6.3・6.5・QT-07・QT-08 と 15節の1に置き換える。HZ-528 の「記録への引用（M3-06）」も同じ。新しい項目を HZ-101〜199（受付・診療録）に足す：「別の患者の値を O欄に引用する」→ 6.1・6.2・5.1・QT-03・QT-04・QT-14、「引用した値の文字が書き換えられ、出所の印が別の値を裏付ける」→ 3.1 の C・5.1（値を受けない）・QT-02、「書き直しで別の患者の引用が運ばれる」→ 6.4・QT-09・(Q7)、「取り込みで、引用が別の患者の値・細工した写しに結び付く」→ 9節・QT-13、「確定の後に出所が訂正・取消され、記録に古い値が残ったまま気づかれない」→ 6.5・QT-08・15節の1・4（残る危険）。
2. `record-history.md` 3節の行に `quotationCount`・`quotationSourceChanged` を足す。
3. `record-corrections.md`・`record-addenda.md` に 6.4 の行への参照を足す。
4. `fhir-interchange.md` の記録の版の変換に、6.5 の FHIR の行を足す。
5. `tenant-export.md` に 9節を新しい節として写し、形の版の履歴に足す。
6. `clinical-record.md` の前提2の「作って確かめた結果」（12節）。
7. `docs/requirements/case-measurements.md` の CASE-01-R5 の行。
8. `preinterview.md` 6.9 の「引用を文に写すか値の欄を持つかは M3-06 の設計で決める」を、この設計メモへの参照に直す。`lab-results-review.md` 11節の M3-06 の行も同じ。

## 17. 受入条件への申し送り

チケットの受入条件の下書きに足りない点（PM がチケットの受入条件に足すか、実装の PR の範囲として確かめる）：

1. **確定のときの照らし直し**：受入条件は候補と保存のときの照らしだけを書いている。下書きに引用した後で出所が訂正・取消された場合に、古い値のまま確定されない（409）ことを足す（6.3、QT-07）。
2. **確定した後の出所の訂正・取消の見え方**：引用した記録を読むときに、出所が訂正・取消・結び付けの取消になったことが分かる（6.5、QT-08）。書き手への知らせは範囲の外（15節の1）と明記する。
3. **書き直しで引用が運ばれない**（6.4、QT-09）。CASE-01-S1 の「写す向き」に当たる。
4. **読みの照合**：候補の読みで、開いている患者と記録の患者が違えば値を返さず拒否の記録を残す（6.0、QT-04）。受入条件は書く側の拒否だけを書いている。
5. **書き出し**：#733 の後に入るので、このチケットの PR で引用の2表を書き出しに入れ、形の版を上げ、9.2・9.3 の確かめを置く（チケットの書き出しの行のとおり。表が Records にあることだけを補う）。
6. **画面**：画面の節（14節）を `ux-designer` が別の PR で足し、取り込んでから画面を作る（チケットの「触るモジュール」に画面があるため）。
