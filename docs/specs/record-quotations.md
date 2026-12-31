# O欄への引用：予診の値と検査結果（構造・データ・API）

- チケット：#535（M3-06、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- 版：v0.5（2026-12-23。実装の PR #1016 のレビューの必須を反映：(Q7) は検査結果の結び付けまで同じものだけを拒む（9.2・9.3）、引用し直した後・断られた後のフォーカス（14.5・14.6）、下書きの行の操作の並びと［元の記録を開く］を出す行（14.7）、札が出ても枠の行数を減らさない（14.7）、下書きの枠の形（14.2））。v0.4（2026-12-22。実装の PR で、受入テストの引継ぎ（PR #1006）が挙げた決めていない点を決めた：検査結果の側を読めないとき（6.6）、引用は下書きがあることが前提（6.2）、100件の数え方と確かめの順（6.2）、取り込みの順は 9.1 の (a)、断られた保存でも外す分は送る（14.5）、件数の数え方（6.5）、`hasQuotations`（6.4）と `preinterviewEncounterId`（7.3））。v0.3（2026-12-16。#535 の画面の設計：14節に画面と操作の流れ（14.1〜14.13）と見本 `design/mocks/quote-exam.html`・`quote-states.html` を足した。API への頼みは 14.10。architect の答えで 7.1 に `standardKind` と権限のない種類の `null`、7.3 に `preinterviewVersionId`・`standardKind`・`currentSourceId`、7.4 の 409 に `currentSourceId`、4.2 の `Superseded` に `CurrentResultId` を足し、8節の拒否の記録を 7.2 だけに直した。コードのレビューで、14.7 の見出しの数え方（`unknown` を数え、「出所を確かめられない N件」で分ける。H の行は「出所の確かめが要る引用あり」）と 14.2 の文の入力の伸び方を決め、16節の11を足した）。v0.2（2026-12-16。PR #868 の臨床安全レビューの要修正を反映：確定した版に後から引用を足させない（5.1）、取り込みで時刻の前後を照らさない（3.3・9.2・9.3）、本日・前回の見分けと検査結果の取消の文字（7.3・14節）、危険事象と申し送り（15〜17節））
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

**オンラインの手順が保証すること**（9.2・9.3 の取り込みの確かめは、これと同じ言葉で書く。v0.2。臨床安全レビュー 必須2）：

- 保証する：(i) 出所が実在し、記録の患者の値であること。(ii) 写しが、その出所の行の値から作られたこと。(iii) 照らしたときに読めた（コミット済みの）出所の状態で、その出所が今の値だったこと。(iv) 確定した版の引用の組が、確定した下書きの外していない引用の組と同じであること。
- 保証しない：引用の時刻（`quoted_at`）や確定の時刻に、出所が今の値だったこと。照らしからコミットまでの間に、別のトランザクションが出所を訂正・取消しうる（下のとおりロックを取らない）。また、時刻はどれも DB の `now()`（トランザクションを始めた時刻）で、別のトランザクションの時刻の前後はコミットの順と一致しない。今の値かどうかは、読むときの状態（6.5）が出す。

照らしにロックは取らない。理由：今日の予診（いちばん多い出所）の訂正・取消は受付の行をロックし（`preinterview.md` 6）、記録の確定も同じ受付の行をロックするので、同じ受付の予診とは1件ずつ進む。前の受付の予診と検査会社の訂正は、確定の照らしとコミットの間に入りうるが、その場合も読むときの印（6.5）がすぐに出る。Records から Orders の報告の勧告ロックを取ると、確定の手順（受付 → 処方の下書きの確かめ → 自分の行）に別のモジュールのロックが入り、順の確かめが増える割に、残る危険が小さい（15節の4に残す）。ロックを取っても、上の「保証しない」の2つ目は消えない（ロックを待つ前に始まったトランザクションの `now()` は、待った後にコミットした相手より前になる）。時刻の前後を保証するには、出所の各モジュールの時刻の取り方（予診の記録、検査結果の取り込み、項目の変更）まで変える必要があり、この機能の範囲に見合わない。

### 3.4 拒んだときの区別（拒否の記録を残すもの・残さないもの）

| 場面 | 応答 | 拒否の記録 |
| --- | --- | --- |
| 出所が記録の患者の値でない（別の患者の値、医療機関の中に見つからない ID、別の医療機関の ID、結び付けのない検査結果） | 409 `quotation-source-not-of-patient` | 残す（取り違えの未遂。REQ-303 の6） |
| 出所は記録の患者の値だが、今の値でない（訂正で置き換えられた、取消された、結び付けが取り消された） | 409 `quotation-source-not-current` | 残さない（画面が開いている間に看護師・検査会社が直した、普通の行き違い。拒否の記録を取り違えの未遂の意味に保つ） |

見つからない ID と別の医療機関の ID を「別の患者」と同じ符号にするのは、ID があるかないかを応答で区別させないため（`tenant-isolation.md` の 404 と同じ考え）。

## 4. モジュールと責任

### 4.1 Records（変える）

- 引用の表（5.1）、下書きへの出し入れ（6.2）、確定のときの照らしと版への写し（6.3）、訂正の下書きへの持ち越し（6.4）、読みの応答の引用と状態（6.5）、候補の読みの API（7.1）、書き出し（9節）。
- 予診の出所は同じモジュールの中の `PreinterviewReader`（`ListQuotableAsync` と、ID で今の状態を引く読みを足す）を使う。モジュールをまたぐ口は要らない（ADR-0043 の根拠）。`QuotableMeasurement` に `ItemId`・`StandardKind` を足す（`ListQuotableAsync` は既に項目の行を読んでいる。7.1）。ID で引く読みは、`superseded` の測定値について、出所の予診の今の版で同じ `item_id` の測定値の ID も返す（7.3 の `currentSourceId`。予診の今の値の決め方＝「同じ予診の今の版の、同じ `item_id` の測定値」を Records の中の1か所に置く）。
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
- `QuotedLabValueState`：`Current(QuotableLabValue)`・`Superseded(LabResultRef? CurrentResultId)`（同じ報告・同じ項目に大きい版がある。結び付けは生きている。`CurrentResultId` は同じ報告・同じ `item_code` で版の番号がいちばん大きい値の ID（`lab-results-import.md` 5.3 の `UNIQUE (tenant_id, report_id, item_code, version_number)`）で、Orders が `CurrentPatientLabValues` から返す。同じ照会を通し、別の照会を書かない。今の値を決めるのは出所を持つ Orders で、画面が組み立て直さない。ADR-0052 の決定2。7.3 の `currentSourceId`）・`Withdrawn`（その患者への結び付けが取り消された。報告が別の患者に結び付け直されていても `Withdrawn` で、結び直した先の患者は返さない）・`NotOfPatient`（その患者に結び付いたことのない値、見つからない ID）。`Superseded`・`Withdrawn` には、その値の報告の `BlockedCorrection` も返す。
- `Current`・`Superseded`・`Withdrawn` に共通の `ReviewedOnLiveLink`（#550 の C、`documents.md` 6.8 の表の7）：生きている結び付けで確認した医師がいるか。`Current` はその値の版が今の結び付けの確認の項目にあるか、`Superseded` は今の結び付けに確認が1つでもあるか。`Withdrawn` ではいつも偽。文書の印刷・交付が使う。記録では、版の印刷だけが使う（#550 の D。`documents.md` 7.4.2。引用・確定・読みでは使わない）。
- 同じく共通の `SameSpecimenUnlinkExists`（#550 の D。`documents.md` 7.4.2 の (b)）：同じ検体かもしれない別の報告の、この患者への結び付けを、一度でも取り消しているか。`Withdrawn` ではいつも偽。使うのは記録の版の印刷と、下の 7.3 の `sameSpecimenUnlinkExists` だけ。
- 読める範囲は呼んだ要求の医療機関だけ（行単位のセキュリティと共通のフィルタ）。権限の確かめは呼ぶ側（Records）が行う（7節）。
- Orders の実装がない構成では起動を止める（DI の登録漏れを、引用の候補が黙って空になる形にしない）。

**#534 の実装後に確かめる点**（#534 はまだ取り込まれていない。設計メモの約束に合わせたが、実装で食い違いが出うる）：

1. `CurrentPatientLabValues` が、1つの患者について、値 ID・版の番号・報告 ID・結び付け ID と番号・`correctionState`・`blockedCorrection`・確認の状態を1回の照会で返す形になっているか（`IQuotableLabValues` の実装がこの照会を通るだけで済むか）。別の照会になっていれば、#535 の実装の PR で `CurrentPatientLabValues` に寄せる。
2. 「`Withdrawn` と `NotOfPatient` の区別」に要る「その患者に結び付いたことがある報告か」は、結び付けの行（取り消した行を含む）から引ける（`lab-results-import.md` 5.4）。#534 で結び付けの行の形が変わっていないか。
3. 値の版の数え方（`lab-results-review.md` 5.1：値の欄が変わった項目だけが次の版になる）が実装どおりか。変わらない項目の値 ID が訂正で変わらないことを、引用が「古くならない」前提にしている（6.3）。
4. 期間の絞り込みの日付（採取日）の型と、日本の日付で比べること。
5. `ValueText` の上限（取り込みメモ 4.3 の 200文字）と項目の名前の上限が、引用の行の CHECK（5.1）と同じか。
6. `GET /api/lab-reports/{reportId}`（`lab-results-review.md` 7.2）が、`items[]`（項目ごとの今の版）と `history[]` の各行に `resultId` を返すか（14.3 の照らし `resultId == sourceId` に使う）。#534 の実装の PR #874 では返している（architect が確かめた）。`lab-results-review.md` 7.2 の表には書かれていないので、16節の9で書き足す。

### 4.3 Orders（変える）

- `IQuotableLabValues` の実装（`CurrentPatientLabValues` と結び付けの行を読む）。
- 書き出しの取り込みで、引用の検査結果の側を確かめる（9.3）。Records の `IPortableRecordQuotationCheck` を読む（Orders は Records を参照できる向き。呼ぶ順 records → orders のとおり、Orders の部分が後に動く）。

### 4.4 変えないもの

Reception（受付の状態は引用で変わらない）、BillingLink（引用は会計連携に何も送らず、`IEncounterRecordFacts` にも数えない）、Patients、Access（新しい操作を足さない。7節）。

#550 で `QuotableLabValue` に検査会社の ID（`SourceId`）を足した（文書の欄が「どの検査会社のどの符号の値を受けるか」を持つため。`documents.md` 4節）。記録への引用の応答には出さない。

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
| `version_id`・`record_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, version_id, record_id) REFERENCES records.record_version (tenant_id, id, record_id) DEFERRABLE INITIALLY DEFERRED`（下の「確定した版に後から引用を足させない」） |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, record_id, patient_id) REFERENCES records.clinical_record (tenant_id, id, patient_id)` |
| `section`・`position` | | 下書きと同じ CHECK。`UNIQUE (tenant_id, version_id, position)`、`UNIQUE (tenant_id, version_id, source_kind, source_id)` |
| 出所と写し | | 下の「出所と写しの列」 |
| `quoted_at`・`quoted_by` | | 下書きの行の写し |

- **確定した版に後から引用を足させない**（v0.2。臨床安全レビュー 必須1）：版の引用の行は、その版を作るトランザクションの中でだけ入れられる。処方の `orders.prescription_content_sealed`（`prescriptions.md` 5.3、SQLSTATE `ZR003`。「既に指されている中身には行を足させない」）と同じ考えで、所有者のトリガー（AFTER INSERT の行のトリガー。CHECK・外部キーの拒否を先に出す）が、**引用の行が指す版の行が既にあれば拒む**。そのために、確定の手順（6.3 の4）は版の ID を先に決め、**版の引用の行を先に、版の行を後に**書く。`version_id` から `records.record_version` への外部キーは遅らせて照らす（`DEFERRABLE INITIALLY DEFERRED`。前例は `care-followup.md` 5.2 の `care.extraction_run` を指す外部キー。EF Core は作れないので移行ファイルに SQL で書き、目録の試験で `condeferrable`・`condeferred` を確かめる）。遅らせても照らすのはコミットのときで、版の行のない引用の行はコミットできない（守りは弱まらない）。版の ID はその場で作る uuid なので、同じ版への同時の書き込みは考えない。これで、確定の手順の不具合（訂正の確定で元の版の ID に写す、送り直しの経路で既にある版に写し直す）や実行用の接続からの INSERT で、確定した版に、新しい版も確定の監査もないまま引用が増えることを DB が拒む。SQLSTATE は、同じ意味の符号を使う前例（Records の `ZR001` は受付と同じ意味なので同じ符号）に倣い `ZR003` を候補とし、実装の PR で Records の定数に置く。
  - 判定の方法は実装の設計で変えてよい（例：版の行が今のトランザクションで作られたかを行の情報で見る）。変えるときは、(1) 別のトランザクションからの INSERT を必ず拒むこと、(2) セーブポイント（入れ子のトランザクション）の中で書いても正しい確定を拒まないこと、(3) 書き出しの取り込み（1つのトランザクション。9.1）で通ること、を実装の PR で試験とともに示す。
  - 版の引用の組が確定した下書きの外していない引用と同じであることは、アプリが確定の手順で守り（6.3）、書き出しの取り込みで確かめる（9.2 の (Q5)）。版の表と同じく `zero_app` は INSERT だけで、書き換え・削除・TRUNCATE はトリガーで拒む。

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

実装で決めたこと（v0.4）：

- **引用は下書きがあることが前提**。記録がまだない受付（何も書いていない）では候補も読めない。画面は「［O欄に引用］は、記録を書き始めて下書きを保存すると使えます。」と出し、引用のために空の記録を作らない（空の下書きが受付に残り、書き始めたと読まれるため）。
- `quotations: null` は項目がないのと同じ（引用を変えない）。
- 確かめの順は、種類の読みの操作（403）→ 記録の患者の値か（409 `not-of-patient`）→ 今の値か（409 `not-current`）→ 検査結果の側を読めたか（503。6.6）→ 上限。別の患者の値が1つでも混ざれば、ほかの理由より先に拒否の記録を残すため。
- `position` は外した引用も番号を持ち続ける（使い回さない）。上限の100件は、1つの下書きの試みの中で**外したものを含めて**数え、超える保存は 400 `quotation-too-many`。

4・5の確かめは4欄の保存より前に行い、拒んだら4欄も書かない（受入条件「下書きは変わらず」。自動の保存で4欄の入力が失われないよう、画面は 409 を受けたら引用を除いた一覧で送り直す。14節）。

### 6.3 確定（`POST /api/records/{recordId}/finalize`）

今の確定の手順（`visit-flow.md` 6.2、`record-corrections.md` 6.x）の「版を書く」前に：

1. 下書きの外していない引用をすべて、6.2 の3と同じ読みで照らし直す。
2. 「記録の患者の値でない」があれば 409 `quotation-source-not-of-patient`、拒否の記録（予診は DB の外部キーがあるので起きないはずの経路で、検査結果の結び付け直しの後でも `Withdrawn` になるので、通常は起きない。細工した要求と DB の不整合の守り）。
3. 「今の値でない」があれば 409 `quotation-source-changed`（下書きの引用の ID と状態の一覧を返す）。何も書かない。画面は該当の引用に印を出し、医師が外すか、今の値で引用し直してから確定し直す（14節）。
4. 版の ID を決め、外していない引用を版の引用の行に写し（同じ ID・`position`・出所・写し・`quoted_at`・`quoted_by`）、**その後に**版の行を書く（5.1 の「確定した版に後から引用を足させない」。版の行が先にあると DB が拒む）。

予診の測定値は訂正で ID が変わる（`preinterview.md` 6.9）ので、引用した予診の別の項目だけが訂正されても、引用した測定値は「今の値でない」になる。同じ項目・同じ値の新しい測定値に黙って付け替えない（出所の参照を医師の知らないうちに変えない）。画面は「今の値で引用し直す」を1操作で出す（14節）。

### 6.4 訂正・追記・書き直し・破棄

| 操作 | 引用の扱い |
| --- | --- |
| 訂正の下書きを作る（`record-corrections.md`） | 元の版の引用を、同じ出所・写し・`quoted_at`・`quoted_by` のまま、新しい ID で訂正の下書きの引用に写す（`added_revision = 1`）。確定のときに 6.3 で照らし直すので、引用の後に訂正された値は訂正の版に「今の値」として残らない |
| 追記（`record-addenda.md`） | 追記は別の記録で、引用なしで始まる。元の記録の引用は写さない。追記の下書きにも同じ形で引用できる（追記の患者は元の記録の患者） |
| 書き直し（`record-corrections.md` 3.4。取消した記録を別の患者の受付へ写す） | **引用を写さない**（4欄の文だけを写す）。写す元は別の患者の記録で、引用は別の患者の値だから。予診の引用は DB の外部キーでも入らない（患者が違う）。写す元の一覧（`GET /api/records/rewrite-sources`）の行に `hasQuotations`（引用があるかの真偽だけ。値・件数は返さない）を足し、画面が「引用は写しません」と書き直しの前に知らせる（v0.4） |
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
| 過去の記録の時系列（`GET /api/record-history/{patientId}`、`record-history.md`） | 行ごとに `quotationCount` と `quotationSourceChanged`（今の版の引用に `current` でないものがあれば true）。値は返さない（行から版の中身へ移って見る）。件数は画面の行の数にそろえ、同じ予診の版・同じ状態の血圧の上と下を1件と数える（v0.4） |
| 前の受診（`GET /api/encounters/{encounterId}/previous-visits`、`record-history.md` 7節。#1364） | 記録と追記の今の版ごとの引用の一覧と状態（7.3）。診察画面の参照の面が値まで出すため |
| FHIR の往復変換（`fhir-interchange.md`。記録の版の DocumentReference） | 版の中身の O の文の後に、引用を1か所の書式（Records の `QuotationText.Format`。例「引用：血圧（上） 138 mm[Hg]（測定 2026-12-16 10:03、記録 看護師A）」）の文で足す。記録者は職員の名前でなく `Practitioner/<職員の ID>` で書き、検査会社の名前は入れない（v0.4。どちらも読むときに引く名前で、版の中身でない。この変換は名前を出さない今の決まりに合わせる）。出所の参照（Observation への参照）は、予診・検査結果の Observation への変換を作るチケットで足す（13節）。状態は出さない（版の中身だけを出す） |

### 6.6 検査結果の側を読めないとき（v0.4）

検査結果の状態と候補は、Records から Orders の口（4.2）で読む。その読みが DB の失敗（`PostgresException`）で終わったときは、次のとおりにする。ほかの例外は受けず、今の 500 のまま（プログラムの誤りを「読めなかった」に隠さない）。

| 操作 | 扱い |
| --- | --- |
| 検査結果の引用を足す保存・検査結果の引用がある下書きの確定 | 503 `quotation-source-unreadable`。何も書かない（照らせない値を「今の値」として残さない）。拒否の記録は残さない |
| 引用の候補の読み | 503 `quotation-source-unreadable`（検査結果の権限があるとき）。空の一覧や一部だけの一覧を返さない（「検査結果がない」と読ませない） |
| `quotations` のない保存、予診だけを足す保存、外すだけの保存、予診の引用だけの確定 | そのままできる（検査結果の側を読まない） |
| 引用を返す読み（6.5） | 検査結果の引用だけ `sourceState = unknown`。記録の本文は読める |

確定の 503 は「確定していない」と決まるので、画面は「確定できたか分からない」の流れにせず、もう一度押せる形で知らせる。確定した後に、出所が「記録の患者の値でない」と読めたとき（起きないはずの DB の不整合）も `unknown` と出す。

## 7. API

権限は今の表を変えない。引用の候補の読みと引用を足す保存は `record.physician.write`（医師。記録を書く操作）で行い、加えて出所の種類ごとに今の読みの操作を持つかを確かめる：予診は `Operation.PreinterviewRecordView`（`preinterview.record` の閲覧）、検査結果は `Operation.RecordHistoryReadView`（`record.history.read` の閲覧。`lab-results-review.md` 7節が `record_history.read` と書いている操作）（どちらも医師は持つ。REQ-701 の表）。持たない種類は、7.1 ではその種類の配列を `null` にし（403 にせず、拒否の記録も残さない）、その種類の引用を足す保存（7.2）は 403（拒否の記録）。7.1 で拒否の記録を残さないのは、画面を開くたびに拒否の記録が積もり、取り違えの未遂と見分けられなくなるため（ADR-0052 の決定3の「拒否の記録を取り違えの未遂に保つ」。architect の決定、PR #875）。

### 7.1 `GET /api/records/{recordId}/quotation-candidates?patientId=&encounterId=&from=&before=&limit=`

照合（6.0）。記録が見えなければ 404。応答：

```json
{
  "patientId": "…",
  "preinterviewMeasurements": [
    { "sourceKind": "preinterview_measurement", "sourceId": "…", "preinterviewId": "…", "versionId": "…", "versionNumber": 1,
      "encounterId": "…", "sameEncounter": true, "standardKind": "systolic_bp", "itemName": "血圧（上）", "value": "138", "unit": "mm[Hg]",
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
- `standardKind`：予診の測定の項目の標準の種類（`systolic_bp`・`diastolic_bp` など。`preinterview.md` 5.2。医療機関が足した項目は `null`）。血圧の上と下を1つのボタン・1行にまとめるため（14.2）。項目の名前で組を作らない（#1244 の前に、標準と違う名前に変えた項目がありうる。今は変えられない。`preinterview.md` 17節）。検査結果の候補には持たない。
- **権限のない種類**：`preinterviewMeasurements`・`labValues` は、その種類の読みの操作（7節の冒頭）がないときは `null`、操作があって値がないときは `[]`。`null` のときは対応する `preinterviewTruncated`・`labTruncated` を `false` にする。画面の型は `T[] | null` にし、`null` を空として扱わない（14.8）。
- 予診の候補に項目の ID は足さない。参照の面の表示との照らしは `measurementId == sourceId` で行う（14.3。`preinterview.md` 6.5 の受付ごとの予診の読みは、測定値ごとに `measurementId` を返している）。
- `referenceComparison`・`labFlag` は検査結果の表（`lab-results-review.md` 7.1）と同じ値で、候補の表示にだけ使う。引用の写しには入れない（記録に比較の印を残さない。10節）。
- 失敗：検査結果の側を読めなければ 503 `quotation-source-unreadable`（6.6）。`labFlag` は届いた印が空なら `null`。検査結果の候補が上限で切れたとき、画面は開いている報告の採取日の1日分（`from`＝採取日、`before`＝翌日）を読み足す（v0.4）。
- 監査：応答に患者の値を出すので `IPatientAccessAudit.OpenAsync`（受付ごとの記録の一覧と同じ扱い）。

### 7.2 `PUT /api/records/{recordId}/draft`（変える）

本文に任意の `quotations`（6.2）。応答に `quotations`（7.3 の形）を足す。新しい失敗：400 `quotation-duplicated`・`quotation-too-many`、403（出所の種類の読みの操作がない）、409 `quotation-source-not-of-patient`（`positions`）・`quotation-source-not-current`（`items: [{ position, state }]`）、503 `quotation-source-unreadable`（6.6）。

### 7.3 引用の形（読みの応答の中）

```json
{ "quotationId": "…", "section": "objective", "position": 1, "sourceKind": "lab_result", "sourceId": "…",
  "itemName": "HbA1c", "value": "7.2", "unit": "%", "measuredAt": null, "collectedOn": "2026-11-19",
  "recordedBy": null, "sourceName": "架空検査センター", "reportId": "…", "linkNo": 1, "preinterviewId": null,
  "preinterviewVersionId": null, "standardKind": null,
  "quotedAt": "…", "sourceState": "current", "blockedCorrection": false, "currentSourceId": null }
```

- 予診は `measuredAt`・`recordedBy`（職員 ID と表示の名前）・`preinterviewId` を、検査結果は `collectedOn`・`sourceName`（読むときの検査会社の名前）・`reportId`・`linkNo` を持つ（出所を開く［元の記録を見る］のため）。
- 予診は `preinterviewEncounterId`（出所の予診の受付）も持ち、検査結果は `null`（v0.4。［元の記録を開く］で、前の受付の予診の版を読む口（受付ごと）を呼ぶのに要る）。
- 予診は `sameEncounter`（出所の予診の受付が記録の受付と同じか。候補の `sameEncounter` と同じ意味で、読むときに Records の中で決める）も持ち、検査結果は `null`。本日の値と前回の値を画面が見分けて出すため（14節の1。v0.2）。
- 予診は `preinterviewVersionId`（引用の行の列。5.1）と `standardKind`（読むときに出所の測定値 → 項目を引いて返す。項目の `standard_kind` は書き換えられない列（`preinterview.md` 5.2 のトリガー）で、測定値の `item_id` も変わらないので、写しの列を足さない。どちらも Records の中）も持ち、検査結果はどちらも `null`。画面が同じ予診の版の血圧の上と下を1行にまとめるため（14.2）。
- `currentSourceId`：`sourceState = superseded` で、同じ項目の今の値があるときだけ、その出所の ID が入る。ほかは `null`（`current`・`withdrawn`・`unknown`、同じ項目が訂正で消えたとき）。予診は Records が出所の予診の今の版から同じ `item_id` の測定値を引き（4.1）、検査結果は `QuotedLabValueState.Superseded` の `CurrentResultId`（4.2）。「同じ項目の今の値」は出所を持つ側の決まりで決め、画面で項目の鍵を照らして組み立て直さない（ADR-0052 の決定2の「今の値の意味が画面ごとに分かれない」）。引用の表に項目の鍵の写しの列を足さずに済む（5.1・9節を変えない）。architect の決定（PR #875）。
- `sameSpecimenUnlinkExists`（真偽。#550 の D、`documents.md` 7.4.2）：1つの版の読み（`GET /api/records/{recordId}/versions/{versionId}`）の検査結果の引用に、その版を印刷できる職員（医師）にだけ返す。ほかの読み・ほかの職員の応答には項目ごと入れない。`withdrawn`・`unknown` では偽。
- 他人の下書きの見え方（REQ-302 の4）は今の下書きの決まりのまま（引用だけ別に見せない）。

### 7.4 `POST /api/records/{recordId}/finalize`（変える）

新しい失敗：409 `quotation-source-changed`（`items: [{ quotationId, state, currentSourceId }]`。`currentSourceId` は 7.3 と同じ意味。6.3 の照らしで既に状態を引いているので、追加の読みは要らない）、409 `quotation-source-not-of-patient`、503 `quotation-source-unreadable`（6.6。検査結果の引用があるときだけ）。

## 8. 監査

| 符号 | いつ | 中身（REQ-704 の2：値・患者の情報の文字は入れない） |
| --- | --- | --- |
| 既存の `record.draft_saved` | 引用を変えた保存も含む | 今のまま（記録の患者、記録） |
| 既存の `record.finalized` | 確定 | 今のまま |
| **`record.quotation_denied`（新。拒否）** | 6.2 の4・6.3 の2（出所が記録の患者の値でない）、7.2 の出所の種類の読みの操作がない 403（7.1 は権限のない種類を `null` にするだけで、拒否の記録を残さない。7節の冒頭）、6.0 の照合で違ったとき（候補の読みと、`quotations` を含む保存） | 患者：記録の患者。対象：記録（`ClinicalRecord`）。職員・時刻は監査の行の共通の列 |
| 既存の `patient.viewed` | 7.1 | 記録の患者 |

- 拒否の記録に、送られた出所の ID と出所の患者を入れない。監査の行は中身の列を持たず（REQ-704 の2）、出所の患者を記録の患者の監査の行に書くと、別の患者の識別子が記録の患者の監査に混ざる。取り違えの未遂があった事実（誰が・いつ・どの記録で）を残すのが目的で、これで足りる【推測】。
- ログには記録 ID・符号・位置だけを出し、値・項目の名前・患者の情報を出さない。

## 9. 書き出し・取り込み（`tenant-export.md` に実装の PR で足す。20.2 の A）

#733 は取り込み済みなので、実装の PR が同じ PR で次を行う（チケットの書き出しの受入条件、`tenant-export.md` 20.2 の「#733 の後に検査の表・列を足す PR」の決まり。引用の表は Records の表だが、検査結果を指す列を持つので同じ扱いにする）。

### 9.1 項目の種類と形の版

- Records の部分に `records.record_draft_quotation`（`records/record_draft_quotation.ndjson`、並べ方 `recordId`・`versionNumber`・`attemptNumber`・`position`）と `records.record_version_quotation`（`records/record_version_quotation.ndjson`、`versionId`・`position`）を足す。全部の列を書き、ID を保つ（2.2節）。
- 形の版を1つ上げる（実装の時点の main の版の次）。古い版の書き出しは引用を0件として読む（引用のなかった時代の書き出しなので知らせは要らない。足すだけの変更。5.4 の版の決まり）。古い版を名乗りながら引用のファイルを持つ書き出しは、知らない項目の種類として拒む。
- 入れる順：引用の行は、指す下書き・版の行の後に入れる。5.1 の「確定済み・破棄済みの下書きには引用を足せない」トリガーは、今の取り込みが下書きを最後の状態の行のまま INSERT する（確定済みの下書きの行が先に入る）なら、取り込みの引用の INSERT を拒む。実装の PR で今の Records の入れる順を確かめ、(a) 下書きを確定の印なしで入れ、引用を入れてから版と確定の印を入れる順にできればトリガーを置く、(b) できなければこのトリガーは置かず、確定済みの下書きに引用を足さないことはアプリの手順（6.2 の前の「確定済みか」の確かめ）と取り込みの (Q4)・(Q5) で守る。取り込みの間だけトリガーを外す・接続の利用者で分ける形はとらない（lessons「表の権限で守る設計は、所有者の権限で動く経路も数える」）。(b) を選んだときは、選んだことと、確定済みの下書きに引用を足さない守りがアプリの手順と取り込みの (Q5) だけになることを、実装の PR の本文と、16節の1で足す危険事象の「まだ確かめていないこと」に書く（臨床安全レビュー 推奨5。確定した版の引用は 5.1 のトリガーで変わらないので、害は下書きの行に留まる）。
- **実装は (a) を選んだ**（v0.4）。取り込みは「下書き（確定の印なし）→ 下書きの引用 → 破棄 → 版の引用 → 版 → 下書きの確定の印」の順で書き、下書きの引用のトリガーを置いたまま正しい書き出しが入る。形の版は 29（はじめ 26 で作ったが、#949 が版26、#541 が版27、#547 が版28を先に使ったので、その次）。
- 5.1 の版の封は「版の行が既にあるか」で判定する。版の ID は確定のトランザクションの中で作り、コミットの前に外へ出ないので、指す版のない引用の行を先に置いておくことはできない（指す版がないままの行は、遅らせた外部キーがコミットで拒む）。
- 版の引用の行は、5.1 の「確定した版に後から引用を足させない」トリガーがあるので、**指す版の行より先に**入れる（版を指す外部キーは遅らせて照らすので、取り込みの1つのトランザクションの中で通る）。版の行を先に入れる順にすると、正しい書き出しが入らない。

### 9.2 Records が確かめること（取り込みの中。どれかに反したら取り込み全体を取り消す）

| 番号 | 確かめること | 符号（案） |
| --- | --- | --- |
| (Q1) | 引用の患者が記録の患者（DB の外部キー） | `reference.patient_mismatch` |
| (Q2) | 予診の引用：測定値・版が実在し、測定値の患者が引用の患者（DB の外部キー）。引用の時刻にその版が今の版だったかは確かめない（3.3 の「保証しない」。今の値かどうかは読むときの状態 6.5 が出す） | `reference.missing` |
| (Q3) | 予診の引用の写しが出所と同じ：`value_text` が測定値の `value` を項目の桁で書いた文字、`unit`・`measured_at`・`recorded_by` が測定値・版と同じ、`item_name` がその項目がこれまでに持った名前のどれか（`measurement_item_change` の行の `name` と今の名前。時刻で1つに絞らない） | `records.quotation_snapshot_mismatch` |
| (Q4) | `quoted_by` が下書きの書き手で、書き出しの職員として実在する。`added_revision`・`removed_revision` が下書きの `revision` 以下 | `reference.missing`、`records.quotation_quoted_by_not_author`、`records.quotation_revision_out_of_range` |
| (Q5) | 版の引用の組（出所・写し・`position`・ID・`quoted_at`・`quoted_by`）が、その版を確定した下書きの試みの外していない引用の組と同じ | `records.quotation_version_mismatch` |
| (Q6) | 外していない引用が下書きの試みごとに100以下、同じ出所が2回ない（DB の索引も拒む） | `records.quotation_too_many`、`value.duplicate` |
| (Q7) | 書き直しの記録（`rewrite_of_record_id` がある記録）の引用が、写す元の記録の引用と1つも同じでない。比べるのは、予診は出所（`source_id`）、検査結果は出所と結び付け（`source_id` と `lab_link_id`）。写す元は別の患者なので、予診の出所や検査結果の結び付けまで同じなら細工。検査結果の値の ID だけが同じことは拒まない（報告の結び付けを正しい患者へ直しても値の ID は変わらず、書き直しの記録が同じ値を自分の患者の結び付けで正しく引用しうる。別の患者の結び付けは (QL2) が拒む。PR #1016） | `records.quotation_copied_by_rewrite` |

### 9.3 Orders が確かめること（Orders の部分の取り込みの中。Records の公開の読み `IPortableRecordQuotationCheck.GetLabQuotationsAsync()` で、取り込んだ引用の検査結果の側を読む）

| 番号 | 確かめること | 符号（案） |
| --- | --- | --- |
| (QL1) | `source_id` の値の行が実在し、その報告が `lab_report_id`、版の番号が `lab_result_version` | `reference.missing`、`orders.quotation_source_mismatch` |
| (QL2) | `lab_link_id` の結び付けが実在し、報告が `lab_report_id`、患者が引用の患者（取り消した結び付けでもよい。引用の時刻に生きていたかは時刻で確かめない。3.3） | `orders.quotation_link_mismatch` |
| (QL3) | （v0.2 で外した。引用の時刻に今の版だったかは確かめない。3.3 の「保証しない」） | — |
| (QL4) | 写しが出所と同じ：`item_name`・`value_text`・`unit` が値の行と文字のまま同じ、`collected_on` が報告の採取日 | `orders.quotation_snapshot_mismatch` |

- 元の入口（6.2）が境界でかける検査（患者・写しは出所から作る）を、取り込みでも同じにかけるための確かめ（lessons「設計メモ・調査」の書き出しの範囲に表を足すとき）。書き出しが写しの値を細工して、出所の印が別の値を裏付ける形を通さない。
- **取り込みは、3.3 の「保証する」(i)〜(iv) だけを確かめ、別のトランザクションの `now()` どうしの前後を拒否の条件にしない**（v0.2。臨床安全レビュー 必須2）。v0.1 は (Q2)・(Q3)・(QL2)・(QL3) で「引用の時刻に今の値だったか」を時刻の前後で決めていたが、時刻はトランザクションを始めた時刻でコミットの順と一致しないので、取り込みと保存、看護師の訂正と医師の保存、項目の名前の変更と引用が重なると、正しく作られた書き出しを拒み、その医療機関の書き出しの全体が取り込めなくなる（復元・引っ越しの手段の不全）。比べた案「保存と確定で、照らしからコミットまで出所をロックする」は、3.3 のとおりロックを取っても時刻の前後が保証されず、出所の各モジュールの時刻の取り方まで変える必要があるので選ばなかった。同じトランザクションの中で入れた行の時刻が等しいこと（`quoted_at` と、その保存の下書きの行など）を確かめに使うのはよい。
- 外したことで残る危険：書き出しを細工して、引用の出所を**同じ患者の**古い版の値に変え、写しもその値にそろえたものは入る。別の患者の値・写しと出所の食い違いは今までどおり拒む。入った古い値には、読むときの状態（6.5）で `superseded` の印が付く。
- 細工した書き出しを何も書かずに拒む試験（件数とハッシュ値を書き直して目録の確かめを通した上で）：(qx-a) 引用の `patientId` を同じ医療機関の別の患者に（記録の `patientId` はそのまま）、(qx-b) 予診の引用の `sourceId` を別の患者の測定値に（`patientId` もそろえて書き換え）、(qx-c) 検査結果の引用の `labLinkId` を別の患者の結び付けに、(qx-d) 写しの `valueText` を書き換え、(qx-e) 予診の引用の `itemName` を、その項目が持ったことのない名前に、(qx-f) 版の引用を下書きにない出所に、(qx-g) 書き直しの記録に写す元の引用を写す。
- 取り違えを直した後の正しい書き出しが入る試験（PR #1016 のレビューの必須）：報告を P1' に結び付けて引用・確定 → 結び付けを P1 に直す → P1' の記録を取消して P1 へ書き直す → P1 で同じ値を引用する。下書きのままでも確定の後でも往復する。同じ場面で、引用の結び付けだけを P1' のものに替えた細工は (Q7) で拒む。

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
| QT-03 | 【患者の照合】書く側（REQ-303 の6、CASE-01-S1）：P1 の下書きに P1' の測定値・P1' の HbA1c 8.3% の値・見つからない ID・別の医療機関の ID を送ると、どれも 409 `quotation-source-not-of-patient`、下書きの4欄・`revision`・引用の行が変わらず、`record.quotation_denied` の拒否の記録が残る。同じ本文に正しい引用と4欄の変更が混ざっていても何も書かない。`quotations` を含む保存で本文の `patientId` を P1' にすると 409 `record-context-mismatch` で何も書かず、`record.quotation_denied` が残る（6.0）。`quotations` のない保存の `record-context-mismatch` は今のまま拒否の記録を残さない |
| QT-04 | 【患者の照合】読む側：P1 の記録の候補に P1' の値が出ない。`patientId=P1'` で P1 の記録の候補を読むと 409 `record-context-mismatch` で拒否の記録が残り、値を返さない。同じ医療機関の別の患者の値を拾わない・別の医療機関を返さない試験と、照会の患者の絞りを外すと落ちる試験を組にする（lessons「同じ患者のほかの記録を探す読み」） |
| QT-05 | DB の守り：`zero_app` で、予診の引用の患者を記録の患者と変えた行、測定値の患者と違う引用の行、種類の組の CHECK に反する行（NULL を当てた行を含む）、確定済みの下書きへの引用の INSERT、引用の行の `removed_revision` 以外の UPDATE、版の引用の UPDATE・DELETE を拒む。**確定した版の封**（5.1）：既にある版に、別のトランザクションから正しい値の引用の行（記録の患者の今の値、写しも出所と同じ）を足すと拒まれ、版の引用の組が変わらない。訂正の確定で、新しい版でなく元の版の ID に引用を写すと拒まれる。指す版の行がないままの引用の行はコミットで拒まれる。正しい確定（引用の行 → 版の行の順）は通る |
| QT-06 | 今の値でない引用：画面を開いた後に看護師が予診を訂正・取消した、検査会社の訂正が入った、結び付けが取り消された、の3つで、その出所を足す保存は 409 `quotation-source-not-current`（状態つき）、拒否の記録は残らない |
| QT-07 | 確定（REQ-303 の4、6.3）：引用つきで確定すると版の引用が下書きの外していない引用と同じ組で残り、外した引用は残らない。下書きに引用した後で出所が訂正・取消・結び付けの取消になると、確定は 409 `quotation-source-changed` で何も書かない。引用し直すと確定できる。予診の別の項目だけを訂正した場合も、引用した測定値は付け替わらず 409 |
| QT-08 | 読むときの状態（6.5）：確定した版の引用は写しのまま、出所の訂正・取消・結び付けの取消の後に `sourceState` が `superseded`・`withdrawn` になり、検査結果の `blockedCorrection` が出る。6.5 の表の全部の読み（受付ごとの一覧の下書きと版、版の一覧と中身、時系列の `quotationSourceChanged`）で確かめる。Orders の読みが失敗すると `unknown` で、記録の本文は読める |
| QT-09 | 訂正・追記・書き直し・破棄（6.4）：訂正の下書きが元の版の引用を持ち越し、確定のときに照らし直される。追記は引用なしで始まる。書き直しは4欄だけを写し、引用を写さない（CASE-01-S1 の向き：P1' の記録を取消して P1 へ書き直すと、P1 の新しい記録に P1' の引用がない）。破棄した試みの引用は残り、やり直しは引用なしで始まる |
| QT-10 | 権限：医事職員・看護師・管理栄養士は候補の読み・引用を足す保存が 403（今の `record.physician.write` の表のまま）。書き手でない医師の引用を足す保存は今の 403 と拒否の記録 |
| QT-11 | 二重送信・同時：同じ `expectedRevision` の2つの保存は今のとおり片方が 409。同じ出所を足す2つの保存が同時に来ても、外していない引用は1つ（部分の一意） |
| QT-12 | 医療機関の分離：別の医療機関の記録の候補は 404、別の医療機関の出所 ID は `not-of-patient`、行単位のセキュリティで引用の表が読めない（REQ-703、NFR-015 の1） |
| QT-13 | 書き出し（9節）：引用つきの下書き・版（予診と検査結果、外した引用、訂正の版、書き直しの記録）が往復し、元と比べて同じになる。9.3 の (qx-a)〜(qx-g) を何も書かずに拒む。結び付けの直しと書き直しを重ねた正しい記録（9.3 の終わり）が往復する。古い版の書き出しは引用0件で入る。**重なりの試験**（9.3 の「`now()` どうしの前後を拒否の条件にしない」）：トランザクションを重ねて作った正しい書き出しが入る。(1) 検査結果の取り込み（訂正の版を入れる）のトランザクションを開いたまま、医師の保存が前の版を引用してコミットし、その後に取り込みがコミットする。(2) 看護師の予診の訂正と医師の保存を両方の向きで重ねる（保存が先に始まり、訂正のコミットの後に読んで新しい版を引用する、とその逆）。(3) 予診の項目の名前の変更と引用が重なった形（引用は前の名前、変更の時刻は引用より前。#1244 で名前の変更を断るようになったので、その前にできた行を管理用の接続で作る）。どれも書き出して別の医療機関へ取り込むと、引用の行が元と同じで入る |
| QT-14 | 通し（`web/e2e/case01.e2e.ts` の場面5。CASE-01-R5・S1）：医師Aが P1 の診察画面で予診の血圧・脈拍・体重と HbA1c を O欄に引用し、確定すると、版の引用の出所が P1 の D0 の予診と D-27 の検査結果を指し、記録の表示に出所（測った日時・記録した看護師A、採取日・検査会社）が出る。P1 の候補に P1' の HbA1c 8.3% が出ない。P1' の値の ID を API で送ると拒まれる |
| QT-15 | 主な防御の順番の試験（`design-and-verification.md` 3.5）：種を固定した乱数で、予診の記録・訂正・取消、検査結果の取り込み・訂正・結び付けの取消、引用を足す・外す保存、確定、訂正の下書き、P1・P1' の切り替えを並べ、各操作の後に「どの記録の引用も、引用の患者＝記録の患者＝出所の患者（引用の時点）」と「確定した版の引用の写しが変わらない」を確かめる。落ちたら種と操作の列を出す |
| QT-16 | 今の値の ID と画面の組の項目（7.1・7.3・7.4。architect の決定、PR #875）：`currentSourceId` が、予診の訂正で同じ項目が新しい版に残ったときはその測定値の ID、項目が消えたときは `null`、予診の取消のときは `null`。検査結果の訂正で同じ符号の版2が入ったときは版2の値の ID、結び付けを取り消したときは `null`。`current` の引用は `null`。7.4 の 409 `quotation-source-changed` の `items[].currentSourceId` が 7.3 と同じ値。7.3 の `preinterviewVersionId`・`standardKind` が出所の版と項目の値で、検査結果は `null`。7.1 の候補の `standardKind` が項目の標準の種類（医療機関が足した項目は `null`）。7.1 で出所の種類の読みの操作がない種類の配列が `null`（`truncated` は `false`）、操作があって値がない種類は `[]` で、7.1 では拒否の記録が増えない（7.2 でその種類を足す保存は 403 と拒否の記録） |

わざと壊して試験が落ちるかを見る（主な防御を作るので行う）：6.2 の4で出所の患者の照らしを外す（QT-03 が落ちる）、候補の読みで記録の患者の代わりにクエリの `patientId` を使う（QT-04）、確定の照らし直しを外す（QT-07）、予診の引用の複合の外部キーを外す（QT-05）、確定した版の封のトリガー（5.1）を外す（QT-05 の「既にある版に足す」が落ちる）、取り込みの (Q3)・(QL2) を外す（QT-13）。実装の PR の「確かめたこと」に書く。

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

- 療養計画書・紹介状への差し込み（#550）は、引用の行の種類を足す形でなく、Documents の `draft_source`・`version_source` に置いた（ADR-0063。`documents.md` 5.4）。出所を引く口は、予診が Records の `IQuotablePreinterviewValues`、検査結果がこのメモの 4.2 の口、病名・処方が Orders の `IQuotableOrders`。

## 14. 画面と操作の流れ

画面を伴う（`design-and-verification.md` 2.1：X.記録の区画に新しい要素（書き換えられない引用の行と状態の印）を足し、X.参照の2つのタブに引用の操作を足す。患者の取り違えと記録の状態の見せ方に関わる）。体験の設計（`experience-design.md` の F-医師-3、X.記録・X.参照の行、K-04）の置き場は決まっているので、器の中の置き場の変更はないが、新しい部品の形を決める必要がある。画面設計担当（`ux-designer`）が、この設計メモに「画面と操作の流れ」の節と見本（`design/mocks/`）を**別の PR** で足し、`clinical-safety-reviewer` が確かめる（API とデータの形の整合は `architect` が見る）。

画面設計担当（`ux-designer`）が #535 で足した節（14.1〜14.13）。見本は `design/mocks/quote-exam.html`（診察画面。K-04 の3手目の直後）と `design/mocks/quote-states.html`（状態ごとの表示）。見た目の値は `design/mocks/visual/tokens.css` から読み（`design/mocks/quote.css`）、1366×768 と 1920×1080 で撮って確かめた（14.11）。見本の中の `QU-n` は、この節の最後の「設計の前に決まっていたこと」の n 番に当たる。

### 14.1 体験の設計のどこに当たるか・誰がどこで使うか

| 画面の部分 | 体験の設計の場所 | 使う人と場面 | 回数の見込み【推測】 |
| --- | --- | --- | --- |
| X.記録の O の欄の「引用した値」 | 5.2 の X.記録の行「引用した値の参照（欄の中に印。出所を文字で）【M3-06】」。F-医師-3 | 医師が診察室で、患者と話しながら SOAP を書く（CASE-01 の場面5）。キーボード中心（P-04） | 再診のほとんどで、受付ごとに 3〜5件 |
| X.参照「本日と前回」の予診の値の［O欄に引用］ | 5.2 の X.参照「本日と前回」の行（「本日」の組：予診の値の［O欄に引用］）。K-04 | 同上 | 同上 |
| X.参照「検査結果」の項目の［O欄に引用］ | 5.2 の X.参照「検査結果」の行（［O欄に引用］【M3-06】）。`lab-results-review.md` 13.3・13.4 の LX | 同上（結果のある再診。K-03 で確認した後に引用することが多い） | 結果のある再診で 1〜3件 |
| 引用を読む場所（確定した記録・版・前回まで・過去の記録 H） | 6.5 の表。`record-history.md` | 医師・看護師・管理栄養士（記録を読める職種）。後日の再診、訂正の前 | 記録を開くたび |

- 器の中の置き場は変えない（体験の設計 5.2 のとおり）。新しく決めるのは、O の欄の中の引用の行の形、参照の面のボタンの置き方、状態の印の形と文。
- 引用できるのは医師だけ（7節の権限。今は `record.physician.write`）。看護記録・栄養指導の記録への引用（15節の5）は、その画面の設計で足す。
- **追記の下書き（`record-addenda.md`）には、この画面から引用を足さない**【推測】（API で付いた引用の表示は 14.7 の表。#658）。追記は過去の記録 H の窓で書き、窓には参照の面がない。API は追記への引用を受ける（6.4）ので、要るとなったら、追記の窓に「この受付の予診」だけを選ぶ欄を足す形で検討する（14.13 の2）。

### 14.2 O の欄の「引用した値」（X.記録。QU-1・QU-7）

見本：`quote-exam.html` の O の欄、`quote-states.html` の A。

```
1366×768 の O の欄（約 345×135。他の3欄と同じ大きさ）
O（診察・検査で分かったこと）  引用 4件            ← 欄の見出しの行に件数（スクロールしても見える）
+-------------------------------------------+
| 足背動脈 触知良好。下腿浮腫なし。          |  ← 医師の文（いつもの入力欄。2行以上）
|-------------------------------------------|
| 引用した値                                 |  ← 灰の地。医師の文と線で分ける
| 血圧 138/82 mmHg                  [外す]  |
| [この受付の予診] 10:03 測定 記録 架空 看子 |
| HbA1c（NGSP） 7.4 %               [外す]  |
| [[検査結果 採取 2026/11/14]] 架空検査センター |  ← 本日の受付でない値は太い枠の札に日付を入れる
+-------------------------------------------+  （枠ごとスクロール）
```

- **置き場**：O の欄の枠の中で、医師の文の下に「引用した値」の並びを置く。枠の高さは他の3欄と同じ（V-02 の4行は枠の高さで数える）で、文と並びを合わせて枠の中でスクロールする。文の部分は少なくとも2行を残す。文の入力（`textarea`）は内容に合わせて高さが伸び、入力の中ではスクロールしない（スクロールは枠の1つだけ。枠のスクロールの中にもう1つのスクロールを作ると、引用の並びに届かない・どちらを回しているか分からなくなるため）。入力している行（カーソル）が枠の外に出たら、枠をその行が見えるまでスクロールする。件数は欄の見出しの行に「引用 4件」と出す（枠をスクロールしても見える）。
  - 理由：1366×768 の SOAP の4欄は、どの欄も V-02 の4行ちょうどで余りがない（見本で確かめた）。欄の外（O の欄の下や SOAP の下）に並びを置くと、A・P の欄か X.指示（V-03 の処方の2行）を削ることになる。体験の設計 5.2 の X.記録の行が「欄の中に印」としている置き場にも合う。
  - 1920×1080（4欄を縦に並べる）では、O の欄の高さを他の欄の 1.8 倍にして、文の2行と引用の3件ほどが枠の中で見えるようにする（見本で確かめた）（S・A・P は 1366×768 の4行より高いまま）。
  - 1366×768 で見えるのは、文と最初の1件ほど。残りは枠のスクロールで見る（14.13 の1。CASE-01 の数え直し（M3-23）で、見落としや手間がないかを見る）。引用を足したときは、足した行が見えるところまで枠をスクロールする（フォーカスは移さない。14.3）。
- **枠の形**：下書きの間は、他の3欄の入力と同じ破線の枠にする（引用が0件でも同じ。UI-4-2。O だけを実線にすると確定した形に見える。PR #1016）。
- **医師の文と見分ける形**：並びの上に小見出し「引用した値」、灰の地（`surface-muted`）、文との間に線。各行は入力欄でなく、値の文字は選べるが書き換えられない（UI-4-1：形と文字の両方で分ける）。
- **行の中身**（1つの引用＝2行）：
  - 1行目：項目の名前と値と単位（「血圧 138/82 mmHg」「HbA1c（NGSP） 7.4 %」）と［外す］。値は等幅の数字。
  - 2行目：出所の種類の札と出所の文字。
    | 出所 | 札 | 札の後ろの文字 |
    | --- | --- | --- |
    | 予診で `sameEncounter = true` | 「この受付の予診」（細い枠）。**下書きの O の欄と確定の窓だけ**。ほかの場所は下の「日付の入れ方」 | 「10:03 測定　記録 架空 看子」（測った時刻と記録した職員。下書き・確定の窓では、開いている受付の日と同じなので日付を書かない） |
    | 予診で `sameEncounter = false` | 「前の受付の予診 2026/11/14」（太い枠。日付を札の中に入れる） | 「10:01 測定　記録 架空 看子」。同じ日の先の受付の値も、この札と日付で出す |
    | 検査結果（すべて） | 「検査結果 採取 2026/11/14」（太い枠。採取日を札の中に入れる） | 検査会社の名前（`sourceName`） |
  - **日付の入れ方（予診で `sameEncounter = true` の札）**：「この受付」は、読む画面によって別の受付を指してしまう。今日の受付の診察画面で前の記録の引用を見ると、「この受付」を今日の受付と読み、前回の値を今日の値と取り違える。このため、下書きの O の欄と確定の窓（引用を足した受付と同じ受付の画面）以外のすべての場所（X.参照の「前回まで」、版、過去の記録 H、確定した記録の並び。14.7 の「印を出す場所」と同じ）では、札を「この記録の受付の予診 2026/12/12」とし、記録の受付の日を札の中に入れる。開いている受付と別の受付の画面で出すときは、太い枠にする（「前の受付の予診」「検査結果」の札と同じ形）。日付なしの「この受付の予診」は、同じ受付の下書き・確定の窓だけ。
  - 「本日」「前回」のような今日からの相対の言葉は、引用の行には使わない。理由：引用の行は確定した記録に残り、後日に読まれる。そのときの「本日」は読む日を指してしまう。受付からの言葉（「この受付」「前の受付」）と日付だけを使う（14節の1の「前回の値を本日の所見として読ませない」を、後で読むときにも守る）。参照の面（候補の側）は体験の設計 5.2 の「本日」「前回」の言葉のまま（14.3）。
  - 単位：予診は UCUM の符号を、予診の画面と同じ1か所の変換（`web/src/records/preinterview.ts` の表示名。`mm[Hg]` → mmHg、`/min` → 回/分）で出す。生の符号を出さない。検査結果の値・単位は届いた文字のまま（`7.40` を `7.4` にしない。HZ-529）。UW-4-3 の空白の決まり（英字の単位の前に半角の空白）は予診だけに当て、検査結果は届いた文字の単位を空白1つで添える（`lab-results-review.md` 13.4 と同じ）。
- **血圧の上と下**：同じ予診の版の「血圧（上）」と「血圧（下）」（測定の項目の標準の種類が `systolic_bp`・`diastolic_bp`）は、参照の面の1つのボタンで2つの引用を足し、O の欄では1行「血圧 138/82 mmHg」にまとめて出す（K-04 の3手に収めるため。データは2つの引用の行のまま）。［外す］は2つを外す。2つの状態が違う（片方だけ訂正された、など）ときは、まとめずに「血圧（上） 138 mmHg」「血圧（下） 82 mmHg」の2行に分けて、それぞれに印を出す。**1行にまとめる条件**：2つの引用が、同じ `preinterviewVersionId`、`standardKind` が `systolic_bp` と `diastolic_bp`、`sourceState` と `blockedCorrection` がどちらも同じ（7.3）。`preinterviewId` だけで組にしない（片方だけ引用し直した後などに、別の版の上と下を1行にまとめてしまうため）。項目の名前でも組にしない。
- **並び**：`position` の順（引用した順）。外しても番号は詰めないが、画面は外していない行だけを順に出す。
- **［外す］**：軽い操作で、確かめを出さない（UI-5-8。外しても参照の面から引用し直せる）。押すと、外した後の一覧で保存する（6.2）。保存の後、フォーカスは次の行の［外す］に、なければ O の文に移す。
- **確定した記録・版・前回まで**：同じ形で、O の文の後に並べる（［外す］はなく、状態の印と［元の記録を開く］。14.7）。
- **書き直し（取消した記録を正しい患者へ写す。6.4）**：引用は写さない。書き直しの面（`RewritePanel`）の写す内容の説明に「引用した値は写しません。正しい患者の参照の面から引用し直してください。」を1行足す（元の記録に引用があるときだけ）。訂正の下書きは元の版の引用を写す（6.4）ので、訂正の下書きの O の欄にも同じ並びが出て、外す・足すができる。

### 14.3 引用の候補と［O欄に引用］（X.参照。QU-2・QU-6）

見本：`quote-exam.html` の参照の面、`quote-states.html` の C。

**候補の読み**：診察画面が下書きを読んだ後（記録 ID が決まった後）、7.1 を、開いている患者の ID・受付の ID で読む（期間は絞らない）。応答はボタンを出すかどうかと、引用で送る `sourceId` を決めるためだけに使い、値の表示は今の面の読み（予診は `preinterview.md` 7.2 の受付の予診の読み、検査結果は `lab-results-review.md` 7.2）のまま。ボタンは、表示している値と候補が同じ出所のときだけ出す（下の照らし方）。こうすると、見えている値と引用される値が食い違わない（測定値・検査結果の値の行は書き換わらず、訂正は別の ID になるので、同じ ID なら同じ値）。

| 面 | 表示している値 | 照らす候補 | ボタン |
| --- | --- | --- | --- |
| 「本日と前回」の「本日」の組の予診（この受付の予診） | `preinterview.md` 7.2（受付ごとの予診の読み。6.5）の今の版の測定値 | `preinterviewMeasurements[]` のうち `sourceId` が表示している測定値の `measurementId` と同じもの（検査結果の `resultId == sourceId` と同じ形。測定値の行は書き換わらないので、同じ ID なら同じ値） | 値の行ごとに［O欄に引用］。血圧は上と下で1つ |
| 「本日と前回」の「本日」の組：同じ日の先の受付の予診 | 候補だけ（`sameEncounter = false` で測った日が受付の日と同じ） | ― | 見出し「予診　本日 先の受付（09:12 測定）」と記録した職員の後に、値の行ごとに［O欄に引用］ |
| 「本日と前回」の「前回から」の組：前の受付の予診 | 候補だけ（`sameEncounter = false` で測った日が受付の日より前）。いちばん新しい1つの予診だけ | ― | 畳んだ1行「予診　前回（11/14 10:01 測定）　記録：架空 看子　4項目」。開くと値の行ごとに［O欄に引用］。既定で畳む（前回の値を今日の値の並びと同じ高さに並べない。体験の設計 5.2 の参照の面の決まりの1・2） |
| 「検査結果」（LX）の開いた報告の項目 | `lab-results-review.md` 7.2 の項目の今の値 | `labValues[]` のうち `sourceId` が項目の今の値の ID（`resultId`。同 6.3 の項目の中身。#534 の実装は `items[]` に返している。4.2 の確かめる点の6）と同じもの | 項目の行の右下に［O欄に引用］。「項目ごと」の見方・LR（検査結果の画面）・「本日と前回」の検査結果の要約には置かない（引用の操作を、どの報告の値かが見えている表示に限る。UI-5-9 と同じ考え） |

- 「本日と前回」の前の受付の予診を出すのは、いちばん新しい1つだけにする【推測】。それより前の予診は引用の元に出さない（「前回まで」の時系列は M3 の別のチケットで中身を作り、引用は置かない）。
- **押したとき**：
  1. ボタンを「引用しています…」の文字に変え、押せなくする。O の欄の並びの最後に、候補の値で「引用しています…」の行（破線の枠）を出す。
  2. 自動の保存を待たずに、下書きの保存（7.2）をすぐ送る。本文は今の4欄と、外していない引用の全部の一覧に足す出所を加えたもの。保存は今の自動の保存と同じ送り口で1つずつ順に送る（引用の保存と自動の保存を重ねて送らない）。
  3. 応答の `quotations`（7.3）で O の欄の並びを描き直す（並びに出すのは、いつもサーバーの応答の写し。画面の候補の値で確定の行を作らない）。ボタンは「引用済み」の文字に変わり、押せない（二重に引用しない。候補の `quoted` と同じ）。`role="status"` で「O欄に引用しました：血圧 138/82 mmHg」を読み上げに届ける。
  4. フォーカスは押したボタンの位置に残す（次の値をすぐ引用できる。K-04）。O の欄の枠は、足した行が見えるまでスクロールする。
- **外したとき**：参照の面のその値のボタンは、保存の応答の後に［O欄に引用］に戻る。
- 読むだけの記録（他人の下書き・確定した記録・取消した記録）を開いているときは、ボタンを出さない（今の4欄の「読むだけ」の判定と同じ）。

### 14.4 誰の値かを決める・見せる仕組み（HZ-006・007。QU-2）

| 番号 | 約束 | 防ぐ誤り |
| --- | --- | --- |
| QS-1 | 候補の読み（7.1）は、画面が開いている患者の ID・受付の ID で頼み、応答の `patientId` を**画面が持つ開いている患者の ID** と照らす（照らす相手を応答から取らない）。違えば候補を使わず、14.8 の「候補を読み込めませんでした」にする | 別の患者の値の出所を、開いている患者の引用の元にする |
| QS-2 | 候補の読みと引用の保存には「開いた回」の印を持たせ、患者・受付を切り替えた後、診察画面を開き直した後に届いた前の応答は捨てる（並びも描き直さない）。サーバーには送った記録の患者で書かれている（6.0）ので、送り直さない | 切り替えの直後に前の患者の候補・引用が出る |
| QS-3 | 送る `sourceId` は、QS-1 で照らした候補の応答の値だけ。表示している面の値の ID から直接作らない（候補にない値は引用できない） | 今の値でない値・別の患者の値を送る |
| QS-4 | 引用の保存の本文の `patientId`・`encounterId` は、今の下書きの保存と同じく、開いている記録のもの | 本文と記録のずれ（サーバーは 409 `record-context-mismatch` と拒否の記録） |
| QS-5 | 患者を切り替えると、候補・O の欄の並び・ボタンの状態をすべて空にしてから読む（UI-6-1。今の X の区画と同じ） | 前の患者の引用が残って見える |

- 引用の行には患者の情報を出さない（出所の値と日時だけ）。対象の患者は、今のとおり見出しの行と帯2で見る（UI-3-7）。

### 14.5 保存で引用を断られたとき（409。QU-3）

見本：`quote-states.html` の F。

自動の保存・引用の保存のどちらでも、本文に `quotations` を入れた保存が次で断られたら、4欄の入力を失わない流れにする（6.2 の最後）。

1. 409 `quotation-source-not-of-patient`（`positions`）・`quotation-source-not-current`（`items`）を受けたら、当たった位置の出所を一覧から除き、**1回だけ**すぐ送り直す（4欄は同じもの。`revision` は断られた保存の前のまま）。
2. 送り直しも同じ 409 なら、`quotations` を本文から省いて（引用を変えない保存。6.2）4欄だけを保存する。これで4欄は必ず保存の流れに戻る。**外す分は、どの送り直しでも送る**（v0.4。`quotations` を省くのでなく、足す分だけを全部やめ、下書きに残す引用の一覧を送る。外す操作は照らしの対象でなく断られないので、医師が外した引用が黙って戻らない。確定の窓・下の 400・403・503 の流れも同じ。外す分もないときは `quotations` を省く）。
3. 「引用しています…」の行を消し、ボタンを［O欄に引用］か「引用できません」（候補を読み直して、なくなっていたとき）に戻す。候補を読み直す。
4. 知らせ（O の欄の見出しのすぐ上。押したボタンから見える位置。lessons「画面」の知らせの置き場）：
   - `quotation-source-not-current`（注意）：「引用できませんでした：血圧 138/82 mmHg（引用の前に予診が訂正されていました）。ほかの入力は保存しました（10:12）。参照の面を読み直したので、今の値を引用してください。」。状態が `withdrawn` なら括弧の中を「引用の前に予診が取消されていました」、検査結果の `withdrawn` は「この患者の結果として取り消されていました」にする。
   - `quotation-source-not-of-patient`（エラー）：「引用できませんでした：開いている患者の値ではありません。ほかの入力は保存しました（10:12）。帯の患者を確かめ、参照の面を読み直してください。」。画面の作りでは起きないはずの経路（古い画面・細工）なので、患者の取り違えの疑いとして強い形にする。
   - 2の後は「ほかの入力は保存しました」の代わりに保存の結果の今の文（UI-4-7）。4欄の保存も失敗したら、「ほかの入力は保存しました」を書かずにこの知らせを残し、保存の失敗の知らせ（`visit-flow.md` 14.6）と並べる。応答がない・403・別の画面の保存との衝突（409）のどれで失敗しても消さず、衝突の見比べの間も、［この画面の入力で保存する］の後も出しておく。断られた引用は待ちに戻さない（#1508）。
   - 確定へ進む保存（［内容を確かめて確定する］）で断られたときは、確定の窓を開かない（`visit-flow.md` 14.7、#1508）。
5. 知らせは、次に引用を足す・外すまで出したままにする（どの引用についての答えかを持ち、別の操作の後は消す。lessons「画面」の #259）。
- 400 `quotation-duplicated`・`quotation-too-many`：画面は同じ出所を2回送らず（ボタンが「引用済み」）、100件で［O欄に引用］を押せなくする（「引用は 100件までです」を O の欄の見出しの行に出す）ので、通常は起きない。起きたら「引用できませんでした（引用の一覧が正しくありません）。ほかの入力は保存しました。画面を開き直してください。」とし、1・2と同じく4欄を保存する。
- 403（出所の種類の読みの権限がない）：14.8 の権限なしの文。4欄は2と同じく保存する。引用を除いた送り直しも 403 なら、引用の種類の権限でなく保存そのものを断られている（ロック中など）ので、引用を「保存していない引用」に戻し、次の保存で一緒に送る。このとき、4欄・訂正の理由・診療の日時を何も変えていない間は、自動の保存で送り直さない（断られる保存を、操作なしで繰り返さない。#1508）。
- 503 `quotation-source-unreadable`（6.6）：「引用できませんでした（検査結果を読めませんでした）」の形で知らせ、足す分をやめて4欄は2と同じく保存する（v0.4）。
- 通信の失敗・サーバーの障害：今の「保存できませんでした」の流れ（UI-6-2・6-3）。「引用しています…」の行は「保存していない引用」の文字に変えて残し、次の保存で一緒に送る（4欄の入力と同じく失わない）。外す操作は行に戻し、［外す］をもう一度押せるようにする。保存を待つ間に押された分は次の保存が送る。画面を離れた後・患者を切り替えた後は送り直さない（v0.4）。
- **フォーカス**（UI-7-6。PR #1016）：断られると参照の面と候補を読み直し、押した［O欄に引用］・［今の値で引用し直す］が作り直されて消える。消える前に、フォーカスを4の知らせへ移す。ほかの欄に入力しているとき（自動の保存で断られたとき）は動かさない。

### 14.6 確定（確かめの窓と 409 `quotation-source-changed`。QU-4）

見本：`quote-states.html` の B・E。

- **確かめの窓（記録を確定する・訂正を確定する）**：今の窓の SOAP の内容の O の文の後に、引用の並び（14.2 の形。［外す］なし）を全部出す（UI-5-1：確定される中身の全体。V-07 の「内容の区画だけをスクロール」のとおり、患者と操作は留める）。下書きを読んだ時点で状態が `current` でない引用がある（7.3 の `sourceState`）なら、［確定する］を押せなくし、「確定できない理由：出所が変わった引用が 1件あります。外すか、今の値で引用し直してください。」（UW-3 の「確定できない理由」の型。UI-5-7）。`unknown` は止めない（状態を引けないだけ。最後の照らしはサーバー）が、「出所の状態を確かめられなかった引用が 1件あります（確定のときにサーバーが確かめます）。」を出す。置き場は内容の区画の中で、処方・検査の指示・依頼の3行と「保存できなかった入力」の注意の次（確定を止めない事実の知らせなので、区画の外に留めない。VD-5-17。`visit-flow.md` 14.7。#821）。
- **409 `quotation-source-changed`（`items: [{ quotationId, state }]`）を受けたとき**：
  1. 窓の中に知らせ（エラー）：「確定できませんでした。引用した値のうち 1件の出所が、引用の後に変わりました。印の付いた引用を外すか、今の値で引用し直してから、もう一度確定してください。入力は残っています。」。［確定する］は押せなくし、フォーカスは知らせに移す（UI-6-5）。
  2. ［やめる］で窓を閉じると、O の欄の当たった行に印を出し（左の太い線と注意の地。印の文字は 14.7 の表）、枠をその行までスクロールし、フォーカスを最初の当たった行の操作に移す。O の欄の見出しの行にも「出所が変わった 1件」（注意の形）を出す。
  3. 当たった行の操作：
     - `superseded`：［今の値で引用し直す］と［外す］。印の横に今の値を出す（「今の値：136/82 mmHg（第2版）」）。今の値は、409 の `items[].currentSourceId`（下書きを読み直したときは 7.3 の `currentSourceId`）で決める：候補（7.1）を読み直し、`sourceId == currentSourceId` の値を表示する。画面で項目の鍵を照らして「同じ項目」を探さない（今の値の決め方はサーバー。7.3）。［今の値で引用し直す］は、古い出所を外して `currentSourceId` の出所を足す1回の保存（6.2）で、確かめを出さない（参照の面の［O欄に引用］と同じ重さ）。保存の後に完了の知らせ「引用し直しました（10:16）：血圧 136/82 mmHg。O欄の文に前の値を書いていないか確かめてください。」（医師の文が前の値を引いていることがあるため。値を比べる・直す判断は書かない）。続けて引用し直したときは、この知らせに値を足していき、前の分を消さない（「引用し直しました（10:16・10:17）：体重 63.8 kg、脈拍 76 /分。…」）。後の引用が断られても残す。その引用が下書きからなくなったとき（外した・もう一度引用し直した）にその値だけを除き、確定した・下書きが替わったときに全部消す（#1508）。今の値が見つからない（`currentSourceId` が `null`＝同じ項目が訂正で消えた、または候補の上限の外）ときは、［外す］だけを出し「今の値はありません」を添える。血圧の上と下は、2つの引用のそれぞれの `currentSourceId` で引用し直す。引用し直した行は新しい行に替わるので、フォーカスは次の当たった行の［今の値で引用し直す］（なければ［外す］）へ、当たった行がなくなったら完了の知らせへ移す（UI-7-6。PR #1016。予診の訂正は1回で全項目の版が変わり、続けて押すため）。
     - `withdrawn`（予診）：［外す］だけ。
     - `withdrawn`（検査結果）：［外す］だけ。行の上の囲み（14.7）。
  4. 引用し直す・外すで当たった行がなくなったら、窓をもう一度開いて確定する（窓を開き直すと最新の下書きで中身を出す。UI-5-2）。
- **503 `quotation-source-unreadable`（検査結果を読めない。6.6）**：何も確定していない。窓の中に知らせ（エラー）「確定できませんでした。検査結果を読めないため、引用した値が今の値かを確かめられませんでした。入力は残っています。しばらくしてから、もう一度確定してください。検査結果の引用を外せば確定できます。」。［確定する］は押せるまま。検査結果を読めない状態が続いても、［やめる］→ O の欄の検査結果の引用の［外す］→ 確定、の順で確定できる（予診の引用は残してよい。#1508）。
- 409 `quotation-source-not-of-patient`（確定のとき）：窓の中に知らせ（エラー）「確定できませんでした：引用した値に、開いている患者の値でないものがあります。入力は残っています。画面を開き直してから、引用を確かめてください。」。通常は起きない経路（6.3 の2）なので、引用し直しの操作は出さず、開き直しで下書きと状態を読み直させる。

### 14.7 出所の状態の印（引用を出す全部の場所。QU-5）

見本：`quote-states.html` の B・D。

**印の文字と形**（どれも文字で出し、赤系は使わない。VD-2-3。強さは、印が促す操作＝元の記録を開いて確かめる、記録を訂正する、から決める。lessons「画面」）：

| 状態 | 印の文字 | 形 | 操作 |
| --- | --- | --- | --- |
| `current` | なし（印を出さない） | ― | 確定した記録では［元の記録を開く］ |
| `superseded`（予診・検査結果） | 「引用の後に予診が訂正された」／「引用の後に検査結果が訂正された」 | 注意の形の札（2px の破線、茶の文字）。行の2行目の下 | ［元の記録を開く］（下書きでは 14.6 の操作） |
| `withdrawn`（予診） | 「引用の後に予診が取消された」 | 同上 | ［元の記録を開く］（取消の帯つきで開く） |
| `withdrawn`（検査結果） | 行の**上**に囲み：「**この患者の結果として取り消された検査結果です。**別の患者の結果だった可能性があります。記録を直すときは訂正してください。」（下書きでは最後の文を「この引用を外してください。」） | 注意の形の囲み（札でなく、値の前に置く。値を読む前に読む） | なし（結び付けを取り消した報告は、この患者の画面では開けない。`lab-results-review.md` の LS-1） |
| `unknown` | 「出所の状態を確かめられませんでした」 | 注意の形の札 | ［元の記録を開く］（開いた先で今の状態を見る） |
| `blockedCorrection = true`（検査結果） | 「取り込めていない訂正あり」 | 注意の形の札（`ui-guidelines.md` 4節の検査結果の印の表と同じ言葉・形） | ［元の記録を開く］（LR でその報告を開く） |

- 下書きの行の操作の並び：1行目に、止まった理由を直す操作を［今の値で引用し直す］［外す］の順で置く（14.9 の Tab の順。［やめる］の後のフォーカスも［今の値で引用し直す］に入る）。［元の記録を開く］は、下書きでは `unknown` と「取り込めていない訂正あり」の行だけに出し、`superseded` の行に重なるときは印の並びに置く（PR #1016）。
- 検査結果の `withdrawn` を予診の取消と同じ札・同じ言葉にしない（HZ-528。多くは取り違えの直しで、記録の中に別の患者の値が残っていることを示す）。囲みにして値の前に置き、言葉で「別の患者の結果だった可能性」を書く。
- **見出しの数え方**：並びに `current` でない引用があるときは、並びの小見出し（確定した記録では「引用した値 4件」）の横に、状態で分けた2つの札（注意の形）を出す。O の欄が枠の中でスクロールしても、欄の見出しの行の件数の横にも同じ札を出す（下書きのとき）。
  - 「出所が変わった N件」：`superseded`・`withdrawn` の数。
  - 「出所を確かめられない N件」：`unknown` の数。
  - 1366 の幅では、件数は欄の名前の横に、2つの札は次の1行に並ぶ。札で見出しが折れて増えた高さは指示の面から取り、O の欄の枠の行数（V-02。1366×768 で4行、1366×660 で3行）を減らさない（PR #1016）。
  - 0 件の札は出さない（`unknown` だけの並びでは「出所を確かめられない N件」だけ）。`blockedCorrection` は数えない（出所は `current` のままで、行の印だけ）。
  - 決めたこと（PR #875 のコードのレビュー 必須1）：`unknown` も見出しで数える。見出しで数える集まりは、API の `quotationSourceChanged`（7節の H の行。「今の版の引用に `current` でないものがあれば true」）と同じにする。理由：数えないと、Orders の読みが失敗して `unknown` だけになった記録で、見出しにも H の行にも何も出ず、1366×768 では枠のスクロールの下にしか状態が出ない（14.13 の1）。一方で、状態が分からないだけのものを「変わった」と言い切ると、出所が訂正・取消された（検査結果では別の患者の結果だった可能性を含む）と読ませてしまう。このため数には入れ、文字は「変わった」と「確かめられない」に分ける。H の行のように状態ごとの数がなく真偽の1つだけの所は、両方を含む言葉「出所の確かめが要る引用あり」にする。API の項目の名前と定義は変えない（architect の決め）。
- ［元の記録を開く］の行き先：予診はその受付の予診の画面（版の履歴。`preinterview.md` 7.2 の版の読み）、検査結果は検査結果の画面（LR）でその報告を開いた状態（同じ患者なので患者は開き直さない。`lab-results-review.md` 13.2）。
- 「訂正された」の後に、元の値と今の値の差・矢印は出さない（UW-1-5。値の比べを画面が促さない）。下書きの 14.6 の「今の値」は、引用し直す操作の中身として出す。

**印を出す場所**（6.5 の表の読みと、引用の値を読む場所を全部並べた。lessons「画面」の印の場所）：

| 場所 | 読み | 出すもの |
| --- | --- | --- |
| X.記録の下書きの O の欄（訂正の下書きを含む） | 受付ごとの記録の一覧の下書き | 14.2 の並び＋状態の印。欄の見出しの行の件数と「出所が変わった N件」「出所を確かめられない N件」（上の見出しの数え方） |
| X.記録のこの受付の確定した記録 | 受付ごとの記録の一覧の確定した版 | 14.2 の並び（［外す］なし）＋状態の印＋［元の記録を開く］ |
| 記録の確定・訂正の確定の確かめの窓 | 同上（下書き） | 14.6 の並び＋状態の印＋確定できない理由 |
| 記録の下書きの衝突の見比べ（409 の後の「保存されている内容」「この画面の入力」。`visit-flow.md` 14.6。#1521） | 衝突の後に読み直した下書きの引用 | 左右で引用が違うときだけ「引用した値」に1件ずつ、値と札の文、状態の印。左右に同じ出所があれば、どちらにも読み直した状態の印を出す（片方だけに出すと、内容の違いと読まれる）。取消された検査は、値の上の囲みに「選んだ後に、この引用を外してください。」（［外す］はない） |
| 版の一覧と版の中身（`VersionsPanel`。古い版を含む） | 7.3 の版ごとの引用 | 版の写しのまま＋今の状態の印（古い版でも出所の状態は今の状態） |
| X.参照「前回まで」の記録と追記（#1364。`record-history.md` 6.4） | 前の受診（`previous-visits`）の今の版の `quotations`。古い版は版の中身 | 同上 |
| 過去の記録 H の時系列の行 | `record-history` の `quotationCount`・`quotationSourceChanged` | 行に「引用 4件」、`quotationSourceChanged` なら「出所の確かめが要る引用あり」（注意の形の札。`unknown` を含むので「変わった」と言い切らない。上の見出しの数え方）。値は出さない（行から版の中身へ移って見る） |
| H の記録の中身（行を開いた表示） | 版の中身 | 確定した記録と同じ |
| X の確定した追記（取消した追記の中身を含む。#658） | 受付ごとの記録の一覧の `addenda` | 確定した記録と同じ。O の文が空でも、引用があれば O の見出しと並びを出す |
| H の確定した追記（#658） | 過去の記録の一覧の `addenda` の件数と `quotationSourceChanged` | 「引用 N件」と「出所の確かめが要る引用あり」を、元の記録の件数に足さず追記の中に出す。値は［引用した値を見る］（版が2以上なら［この追記の古い版を見る］）で読む |
| 追記の訂正の下書き（#658） | X は一覧の下書き、H は件数だけ | 「引用した値 N件（前の版から引き継ぎます。…）」と、X では値の並びと印（操作なし） |
| 追記の確定・訂正の確定の確かめの窓（#658） | 窓を開く前の保存の応答の引用 | X・H とも値の全部と印。`current` でない出所（`unknown` を除く）があれば確定を押せなくし、追記では引用を外せないので、下書きの破棄と追記の取消・新しい追記を案内する |
| X.参照「本日と前回」の前回の記録の要約 | 「前回まで」と同じ | P だけのときは出さない（引用の値を出さないため）。［S・O・A も見る］で O を出したときは「前回まで」と同じ（#1364） |
| FHIR の版の変換 | ― | 出さない（15節の6。本番前に決める） |

### 14.8 状態ごとの表示

| 状態 | 参照の面のボタンの所 | O の欄の並び |
| --- | --- | --- |
| 候補を読み込み中 | ボタンの代わりに、まとまりの見出しの下（検査結果では、開いた報告の値の並びのすぐ前。この表の、面やまとまりの上に出す知らせは、検査結果ではどれもここに置く。並びの上に置くと、対応の欄のボタンを画面の外へ押し下げる。PR #1090 の画面 U4）に1行「引用の候補を読み込んでいます…」。値は今の面の読みのとおり出す | 下書きの読みの今の「読み込んでいます…」に含める（前の患者の引用を残さない。UI-6-1） |
| 候補の読み込みの失敗・患者が合わない応答（QS-1） | 参照の面の上に注意「引用の候補を読み込めませんでした。［O欄に引用］は使えません。［候補を読み直す］」 | 変えない（並びは下書きの読みから出す） |
| 出所の種類の読みの権限がない（7.1 のその種類の配列が `null`。今は起きない。QU-6） | その種類のまとまりの見出しの下に1行「予診の値を引用する権限がありません。」／「検査結果を引用する権限がありません。」（UW-3 の操作の権限がない型）。ボタンは出さない。候補が空のときの「表示している値にボタンがない」と区別する | ― |
| 候補が上限で切れた（`preinterviewTruncated`・`labTruncated`。QU-6） | 注意「引用の候補が多いため、新しい 200件だけを読みました。」。LX で開いた報告の項目が候補になければ、同じ報告の採取日で 7.1 を `from`・`before` を付けて読み直し、それでもなければ「引用できません（候補の上限の外）」 | ― |
| 表示している値が候補にない（訂正・取消・結び付けの取消の後で、面の読みが古い） | ボタンの代わりに「引用できません（今の値でありません。［読み直す］を押してください）」 | ― |
| 引用がない | ボタンだけ | 並び（小見出しを含む）を出さず、欄の見出しの行に件数を出さない。空の説明の文も出さない（UW-5-1。ボタンの置き場で分かる） |
| 送っている間 | 「引用しています…」 | 破線の枠の行「引用しています…」 |
| 引用の保存が断られた（409） | 14.5 | 14.5 |
| 同時に別の人が変えた（下書きの `revision` の競合。今の UI-6-7 の流れ） | ― | 今の流れのまま。引用はサーバーの下書きの読み直しで描き直し、送れなかった引用は「保存していない引用」として残して次の保存で送る |
| 患者を切り替えた | すべて空にしてから読む（QS-5） | 同じ |

### 14.9 主な流れと手数（キーボード）

| 流れ | 手数（クリック） | 体験の設計の目標 |
| --- | --- | --- |
| K-04：予診の血圧・脈拍・体重を O欄に引用 | 3（血圧の［O欄に引用］→ 脈拍 → 体重）。血圧の上と下は1つのボタン | 3 ／ 0（K-04）。収まる |
| 検査結果の値を引用 | 2（［検査結果（未確認 N）］→ 項目の［O欄に引用］）。K-03 の後なら1 | 目標なし |
| 確定で止まった引用を今の値で引用し直して確定 | 4（［やめる］→［今の値で引用し直す］→［内容を確かめて確定する］→［確定する］） | 目標なし（起きる回数は 15節の2 で見る） |

- **キーボード**：Tab の順は見た目の順（UI-7-2）。参照の面の中は、まとまりの見出し → 値の行の［O欄に引用］の順。押した後にフォーカスが残るので、Tab で次の値の［O欄に引用］へ移って Enter（K-04 はキーボードでも Tab と Enter を3組）。O の欄の中は、文の入力 → 引用の行の［外す］（［今の値で引用し直す］があればその前）→ A の欄。
- 近道のキーは足さない（UI-7-7）。引用は軽い操作で確かめを出さないので、1つのキーの近道も要らない。

### 14.10 読む API と使う項目、API への頼みと architect の答え

| 画面の部分 | 読む API | 使う項目 |
| --- | --- | --- |
| 参照の面のボタン | 7.1 | `patientId`（QS-1）、`preinterviewMeasurements[]` の `sourceId`・`preinterviewId`（前の受付の予診を1つに束ねる。14.3）・`versionId`・`encounterId`・`sameEncounter`・`standardKind`・`measuredAt`・`recordedBy`・`itemName`・`value`・`unit`・`quoted`、`labValues[]` の `sourceId`・`reportId`・`quoted`、`preinterviewTruncated`・`labTruncated`、配列が `null`（権限なし。14.8） |
| 参照の面の値の表示 | `preinterview.md` 7.2（受付ごとの予診の読み。6.5）、`lab-results-review.md` 7.2（今のまま） | 測定値の `measurementId`・`standardKind`、項目の今の値の `resultId` |
| O の欄の並び・状態の印 | 7.2 の応答・受付ごとの記録の一覧・版の読み（7.3 の形） | `quotationId`・`position`・`sourceKind`・`itemName`・`value`・`unit`・`measuredAt`・`collectedOn`・`recordedBy`・`sourceName`・`sameEncounter`・`sourceState`・`blockedCorrection`・`preinterviewId`・`preinterviewVersionId`・`standardKind`・`currentSourceId`・`reportId`・`linkNo` |
| 過去の記録 H の行 | `record-history` | `quotationCount`・`quotationSourceChanged` |
| 保存・確定の断り | 7.2・7.4 の 409 | `positions`、`items[].position`・`state`、`items[].quotationId`・`state`・`currentSourceId` |

API への頼みへの architect の答え（PR #875 のレビュー。7節・4.2・8節に入れた。ADR は要らない＝ADR-0052 の決定2・4の中の、口と応答の項目の細部）：

1. **測定の項目の標準の種類**：認める。7.1 の予診の候補と 7.3 に `standardKind` を足した（7.3 は写しの列を足さず、読むときに出所の測定値 → 項目から引く）。検査結果は `null`。
2. **出所の中の項目の鍵（`itemId`・`itemCode`）**：別の形にした。項目の鍵は足さず、7.3 と 7.4 の 409 の `items` に `currentSourceId`（`superseded` で同じ項目の今の値があるときだけ、その ID）を足した。「同じ項目の今の値」は出所を持つ側の決まりで、画面で組み立て直すと ADR-0052 の決定2に反し、検査結果の符号を 7.3 で返すには引用の表に写しの列が要るため。14.6 は `currentSourceId` で、14.3 の予診の照らしは `measurementId == sourceId` で行う。
3. **`lab-results-review.md` 7.2 の `resultId`**：ある（#534 の実装 PR #874 の `items[]`・`history[]`）。文書に書かれていないので 16節の9で書き足す。
4. **権限のない種類を `null`**：認める。7.1 では 403 にせず拒否の記録も残さない（7節の冒頭）。8節の `record.quotation_denied` の行を「7.2 の 403」だけに直した。
5. （頼みになかったもの）7.3 に `preinterviewVersionId` を足した。血圧の上と下を同じ版でまとめるため（14.2）。

### 14.11 実装の後に見て確かめること（画面の確認）

1. 見本と並べて、1366×768 と 1920×1080 で、X（本日と前回・検査結果のタブ）、O の欄の並び、確定の窓、14.7 の印のすべての状態を撮る。1366×768 で V-02（各欄の枠が4行以上）と V-04 が崩れていないこと、O の欄の見出しの行の件数が見えること。
2. K-04 を通す（3手。キーボードだけでも Tab と Enter）。押した後にフォーカスがボタンの位置に残り、O の欄の枠が足した行までスクロールする。
3. 本日の受付でない予診と検査結果の引用の行に、太い枠の札と日付（「前の受付の予診 2026/11/14」「検査結果 採取 2026/11/14」）が出て、「本日」「前回」の言葉が引用の行にないこと。翌日に H で同じ記録を開いても読み違えないこと。今日の受付の診察画面で、前の受付の記録（X.参照の「前回まで」・版・H）の引用を開き、日付のない「この受付の予診」の札がどこにも出ず、「この記録の受付の予診 2026/12/12」のように日付が札の中にあること（日付のない札は、下書きの O の欄と確定の窓だけ）。
4. 14.4 の通し試験：2つのタブで P1・P1'（同じ読み）を開き、P1' の候補が P1 の参照の面に出ないこと。P1 を開いた直後に P1' の遅れた 7.1 の応答が来ても出ないこと。細工した要求で P1' の HbA1c 8.3% を P1 の下書きに送ると、エラーの知らせが出て、4欄が保存され、引用は増えないこと（CASE-01-S1）。
5. 予診を別の端末で訂正してから［O欄に引用］→ 14.5 の注意の知らせ、4欄は保存される。引用した後に予診を訂正してから確定 → 14.6 の流れで［今の値で引用し直す］→ 確定できる。
6. 確定の後に、予診の訂正・予診の取消・検査結果の結び付けの取消・取り込めていない訂正を起こし、14.7 の「印を出す場所」の全部で印が文字で出ること。検査結果の結び付けの取消が、予診の取消と違う形（囲み）と言葉で出ること。白黒にして見分けられること（UI-4-1）。
7. 単位が「mmHg」「回/分」で出て、`mm[Hg]`・`/min` が画面のどこにも出ないこと。検査結果の `0.70` が届いた文字のまま出ること。
8. 書き直し（取消した記録を正しい患者へ写す）で引用が写らず、書き直しの面に 14.2 の1行が出ること。

### 14.12 設計の前に決まっていたことと、満たす場所

下の「設計の前に決まっていたこと」の各項は、次で満たす：1（引用の行の形・書き換えさせない・出所の文字・本日の受付でない値の見分け）→ 14.2、2（候補の置き場・患者の照らし）→ 14.3・14.4、3（保存の 409 で4欄を失わない流れと知らせ）→ 14.5、4（確定の 409 の印と操作）→ 14.6、5（状態の印を全部の場所で文字で。検査結果の `withdrawn` の言葉）→ 14.7、6（`truncated`・権限なし）→ 14.8、7（単位の表示名）→ 14.2。

### 14.13 この節の未決事項

1. 1366×768 の O の欄で、引用が枠の中のスクロールの下に隠れる（見えるのは文と最初の1件ほど）【推測：足りる】。件数と「出所が変わった N件」「出所を確かめられない N件」は欄の見出しの行に出し、確かめの窓には全部を出すので見落としは防げると考える。CASE-01 の数え直し（M3-23）と次の通し点検で、引用が多い再診（5件以上）で読みにくくないかを見る。足りなければ、SOAP の4欄の高さの配分（体験の設計 5.2・V-02）を見直す。
2. 追記の下書きへの引用（14.1）。追記の引用の**表示**は 14.7 の表に決めを足し、画面に出した（#658）。足す・外す操作は作っていない。
3. 前の受付の予診を「本日と前回」に1つだけ出すこと（14.3）。2つ以上前の値を引用したい場面があるかは、通し点検で見る。
4. 予診の値を「全部引用する」1つのボタン（K-04 を1手にする）は置かない。値ごとに見て押すことで、引用する値を医師が選ぶ形を残す（体験の設計の K-04 は「値ごと」）。手数が問題になったら、体験の設計の K-04 と合わせて見直す。

### 設計の前に決まっていたこと（構造の設計が画面の節に求めたもの）

画面の節に必ず入れること（API はこれらを区別できる形にしてある）：

1. 引用の行は O欄の区画の中に、医師の文と見分けられる形で出し、値の文字を書き換えさせない（外す・引用し直すだけ）。出所（予診：測った日時・記録した職員、検査結果：採取日・検査会社）を文字で出す（REQ-303 の4）。**本日の受付でない値**（予診の `sameEncounter = false`、検査結果のすべて）は、引用の行に日付と「前回」のような文字を出し、前回の血圧などを本日の所見として読ませない（v0.2。臨床安全レビュー 推奨1。候補の側も同じ）。
2. 候補は X.参照の「本日と前回」（予診）と「検査結果」（検査結果）から引用する。候補の読みは開いている患者の切り替えの共通の仕組みを通し、応答の `patientId` が開いている患者と違えば出さない（HZ-006・007）。
3. 409 `quotation-source-not-of-patient`・`quotation-source-not-current` を受けたとき、4欄の入力を失わずに、引用だけを除いて自動の保存を送り直す流れと、知らせの文。
4. 確定の 409 `quotation-source-changed` で、当たった引用に印を出し、［外す］と［今の値で引用し直す］を出す流れ。
5. `sourceState`（`superseded`・`withdrawn`・`unknown`）と `blockedCorrection` を、引用の行を出す全部の場所（6.5 の表）で文字で出す。印の強さは、印が促す操作（元の記録を開いて確かめる）から決める（lessons「画面」）。検査結果の `withdrawn` は「この患者の結果として取り消された（別の患者の結果だった可能性がある）」と分かる文字にし、予診の取消と同じ印・同じ言葉にしない（HZ-528。結び付けの取消は多くの場合、取り違えの直し。v0.2。臨床安全レビュー 推奨2）。
6. 候補の `truncated`、出所の種類の読みの権限がない場合（今は医師だけが使うので起きないが、空と区別する）。
7. 単位の表示名は予診の1か所の変換を使う（生の UCUM の符号を出さない）。検査結果の単位・値は届いた文字のまま。

## 15. 未決事項と残る危険

1. **引用の後の訂正・取消を書き手に知らせるか**（`lab-results-review.md` 11節、`lab-results-import.md` 11節、HZ-133・HZ-528 の申し送り）。この設計は、記録を読むすべての場所で状態の印を出し、訂正の版の確定では古い引用を止めるところまで作る。書き手へ押し出す知らせは作らない。理由：検査結果の訂正・結び付けの取消は、確認する医師と確認した医師に既に知らせが出る（`lab-results-review.md` 6.7・6.10）。予診の訂正・取消は同じ受付の中で起きることが多く、確定の前なら 6.3 で止まる。確定の後の訂正で、引用した医師が確認する医師と違う場合は知らせが届かない。記録の版を**刷った医師**には、結び付けの取消の知らせが出る（#550 の D、`documents.md` 7.4.4）が、書き手への知らせの代わりにはならない。**書き手への知らせは、本番前の後続チケットで扱う**（v0.2。臨床安全レビューの結論：今の段階では許容、実在の患者に使う前には要る。チケットは PM が作る）。
2. 予診の別の項目だけを訂正しても、引用した測定値は「今の値でない」になる（6.3）。同じ項目・同じ値の新しい測定値に自動で付け替えない。確定の 409 が多すぎると分かったら、画面の［今の値で引用し直す］で足りるかを、CASE-01 の数え直し（M3-23）で見る。
3. 拒否の記録に、送られた出所と出所の患者を残さない（8節）。取り違えの未遂の調べで出所が要ると分かったら、追記だけの表を Records に足す（lessons の「操作の記録に残る」の形）。
4. 確定の照らしとコミットの間に、前の受付の予診の訂正・検査会社の訂正が入ると、確定した版に古い引用が残りうる（3.3。ロックを取らない）。その場合も読むときの印がすぐに出る。危険事象の「残る危険」に書く。書き出しの取り込みもこの時点の前後を確かめない（3.3 の「保証しない」、9.3）。
6. **FHIR の版の変換で、引用の状態を出さない**（6.5 の表の最後の行。臨床安全レビュー 推奨3）。結び付けを取り消した（別の患者のものと分かった）検査結果の引用も、印なしで外へ渡る（HZ-311 と同じ型）。今の FHIR の書き出しは往復の確かめの範囲で、実在の受け手に渡る経路がまだないので、この設計では変えない。本番前に、状態を添えるか `withdrawn` の引用をどう扱うかを決める（17節の9）。
5. 引用の候補を医師以外（看護記録・栄養指導の記録。REQ-305・306）に広げるときは、7節の権限（出所の種類ごとの読みの操作）を、その記録を書く操作に合わせて足す。管理栄養士の予診の絞り込み（`preinterview.md` 6.8）を候補にも掛ける。

## 16. ほかの文書との関係（実装の PR で直すもの）

1. `hazards.md`：HZ-006 に引用の向き（QT-03・QT-04・QT-14）を結び付ける。HZ-133 の「まだ確かめていないこと」の M3-06 の部分を、6.3・6.5・QT-07・QT-08 と 15節の1に置き換える。HZ-528 の「記録への引用（M3-06）」も同じ。新しい項目を HZ-101〜199（受付・診療録）に足す：「別の患者の値を O欄に引用する」→ 6.1・6.2・5.1・QT-03・QT-04・QT-14、「引用した値の文字が書き換えられ、出所の印が別の値を裏付ける」→ 3.1 の C・5.1（値を受けない）・QT-02、「書き直しで別の患者の引用が運ばれる」→ 6.4・QT-09・(Q7)、「取り込みで、引用が別の患者の値・細工した写しに結び付く」→ 9節・QT-13、「確定の後に出所が訂正・取消され、記録に古い値が残ったまま気づかれない」→ 6.5・QT-08・15節の1・4（残る危険）。v0.2 で足すもの（臨床安全レビュー 推奨6）：
   - HZ-103（確定した版）の対策に、5.1 の「確定した版に後から引用を足させない」トリガーと QT-05 を結び付ける（必須1）。9.1 で (b) を選んだときは、確定済みの下書きに引用が足せることを「まだ確かめていないこと」に書く（推奨5）。
   - 新しい項目「前回の受付の予診・前に採った検査結果の引用を、本日の所見として読む・書く」→ 7.3 の `sameEncounter`・14節の1（画面の節で形を決め、画面の試験を結び付ける）（推奨1）。
   - 新しい項目を HZ-301〜399（書き出し・取り込み）に：「重なったトランザクションで作られた正しい書き出しが、時刻の照らしで拒まれ、復元・引っ越しができない」→ 3.3 の「保証する・保証しない」・9.3 の「`now()` どうしの前後を拒否の条件にしない」・QT-13 の重なりの試験（必須2）。残る危険に「同じ患者の古い版へ出所を付け替えた細工は入る（読むときの `superseded` で見える）」。
   - 新しい項目「FHIR の版の変換で、結び付けを取り消した値の引用が状態なしに外へ渡る」→ 15節の6・17節の9（本番前。HZ-311 の型）（推奨3）。
   - HZ-133・HZ-528 の「まだ確かめていないこと」に、確定の後の訂正・取消・結び付けの取消を書き手に知らせない穴（15節の1。本番前の後続チケット）を残す。
2. `record-history.md` 3節の行に `quotationCount`・`quotationSourceChanged` を足す。
3. `record-corrections.md`・`record-addenda.md` に 6.4 の行への参照を足す。
4. `fhir-interchange.md` の記録の版の変換に、6.5 の FHIR の行を足す。
5. `tenant-export.md` に 9節を新しい節として写し、形の版の履歴に足す。
6. `clinical-record.md` の前提2の「作って確かめた結果」（12節）。
7. `docs/requirements/case-measurements.md` の CASE-01-R5 の行。
8. `preinterview.md` 6.9 の「引用を文に写すか値の欄を持つかは M3-06 の設計で決める」を、この設計メモへの参照に直す。`lab-results-review.md` 11節の M3-06 の行も同じ。
9. `lab-results-review.md` 7.2 の `GET /api/lab-reports/{reportId}` の表に、「項目ごとの今の値（`resultId` を含む）」と、`history[]` の各行の `resultId` を書き足す（#534 の実装 PR #874 は返している。14.3 の照らしに使う。4.2 の確かめる点の6）。
10. `preinterview.md` 6.5 の受付ごとの予診の読みの本文に、測定値ごとの `measurementId` を書き足す（今のコード `PreinterviewEndpoints.PreinterviewVersionJson` は返している。14.3 の照らし `measurementId == sourceId` に使う）。
11. 見本 `design/mocks/exam.html`（121〜122行）と `design/mocks/visual/exam.html`（127〜128行）の O の欄は、引用を医師の文の中に「（本日 予診）」の点線（`components.css` の `.quote`）で出したまま。14.2 の決め（文に写さない。ADR-0052。引用の行に「本日」を使わない）と食い違うので、画面の実装の PR で、この2つの O の欄を `quote-exam.html` の形（枠の中の「引用した値」の並び）に直す。直すまでは、O の欄の形は `quote-exam.html` と 14.2 を正とする（PR #875 のコードのレビュー 推奨1）。

## 17. 受入条件への申し送り

チケットの受入条件の下書きに足りない点（PM がチケットの受入条件に足すか、実装の PR の範囲として確かめる）：

1. **確定のときの照らし直し**：受入条件は候補と保存のときの照らしだけを書いている。下書きに引用した後で出所が訂正・取消された場合に、古い値のまま確定されない（409）ことを足す（6.3、QT-07）。
2. **確定した後の出所の訂正・取消の見え方**：引用した記録を読むときに、出所が訂正・取消・結び付けの取消になったことが分かる（6.5、QT-08）。書き手への知らせは範囲の外（15節の1）と明記する。
3. **書き直しで引用が運ばれない**（6.4、QT-09）。CASE-01-S1 の「写す向き」に当たる。
4. **読みの照合**：候補の読みで、開いている患者と記録の患者が違えば値を返さず拒否の記録を残す（6.0、QT-04）。受入条件は書く側の拒否だけを書いている。
5. **書き出し**：#733 の後に入るので、このチケットの PR で引用の2表を書き出しに入れ、形の版を上げ、9.2・9.3 の確かめを置く（チケットの書き出しの行のとおり。表が Records にあることだけを補う）。
6. **画面**：画面の節（14節）を `ux-designer` が別の PR で足し、取り込んでから画面を作る（チケットの「触るモジュール」に画面があるため）。画面の節には、本日の値と前回の値の見分け（14節の1。予診の `sameEncounter = false` と検査結果の引用に日付と「前回」のような文字）と、検査結果の `withdrawn` の文字（14節の5）を入れる（v0.2）。
7. **確定した版に後から引用を足させない**（v0.2。臨床安全レビュー 必須1）：既にある版に引用の行を足すと DB が拒む（5.1 のトリガー、QT-05）。受入条件の「確定した記録は変わらない」に、版の引用の行も含むことを足す。
8. **書き出しの取り込みが重なりで正しい書き出しを拒まない**（v0.2。必須2）：取り込みは時刻の前後で「今の値だったか」を判定しない（9.3、QT-13 の重なりの試験）。
9. **本番前に決めること**（このチケットの範囲の外）：FHIR の版の変換で引用の状態を出すか、`withdrawn` の引用をどう扱うか（15節の6。臨床安全レビュー 推奨3）。確定の後の出所の訂正・取消を書き手に知らせること（15節の1。PM が後続チケットを作る）。
