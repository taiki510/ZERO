# 検査結果の表示と医師の確認（構造・データ・API）

- チケット：#534（M3-05、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：ADR-0050（この設計メモで決めた、確認の単位と行の持ち方、検査会社の訂正の受け方、誰が確認できるか）。従うもの：ADR-0045（検査結果を Orders に置く。決定3の「訂正は M3-05 まで拒む」と決定4の「確認は結び付けの行を指す」をここで形にする）、ADR-0016（スキーマをまたぐ外部キーを張らない）、ADR-0022（患者番号と版）、ADR-0014（設定は定義を持つモジュールが宣言する）、ADR-0012（監査は業務と同じトランザクション）、ADR-0007（医療機器プログラムに当たりうる機能を分ける）、ADR-0028（書き出しの形の版）
- 土台の設計メモ：`docs/specs/lab-results-import.md`（以下「取り込みメモ」。特に 5節のデータモデル、6.1 の取り込みの手順、11節の M3-05・06・07 との約束）、`docs/specs/lab-orders-and-nutrition-requests.md`（以下「検査の指示メモ」）、`docs/specs/tenant-export.md` 20節（以下「書き出しの 20節」）、`docs/specs/experience-design.md`（以下「体験の設計」。3.2・3.4・5.2 の X.参照「検査結果」、K-03）。書いていない共通の決まり（`tenant_id` と行単位のセキュリティ、`tenant_id` を先頭にした一意制約と外部キー、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`、拒否の記録、409 は中身を返さない、冪等キー `requestId`）は取り込みメモと処方メモ（`docs/specs/prescriptions.md`）5節・6節のとおり
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-05、REQ-603 の1〜6、REQ-604 の1〜2・4〜7（3の引継ぎは後。8.3）、REQ-302（時系列に結果を出す）、REQ-602 の4〜6（確認との関係）、CASE-01-R4 の前半・CASE-01-S3
- この設計メモは約束（データの形、状態、取り違えの防ぎ方、失敗したときの扱い）に絞る。実装の細部（クラスの分け方、照会の書き方）は実装者が決める
- 画面と操作の流れは範囲の外で、画面設計担当（`ux-designer`）が設計メモの取り込みの後に節を足す（13節）。画面が読む API とデータの形は 7節に書く

## 1. 目的と利用場面

取り込んで患者に結び付いた検査結果を、医師・看護師・管理栄養士が、患者ごとに項目の時系列（表とグラフ）で見る。検査を指示した医師（指示のない結果では結び付けのときに選ばれた医師）は、自分の「未確認の結果」の一覧から、または診察画面の参照の面（X.参照「検査結果」）から結果を開き、「確認済み」にする。確認した医師と日時が残る。検査会社が結果を訂正して送り直したら、新しい値が出て、確認は「未確認」に戻る。

- 誰が：医師（見る・確認する）、看護師・管理栄養士（見る）。医事職員は今と同じく照合のために報告の詳細（取り込みメモ 7.7）を見るだけで、患者の時系列は読まない（REQ-701 の REQ-302 の行）。
- いつ：再診の診察の中（CASE-01 の場面4。K-03：診察画面から3手で確認済みにする）、届いた結果をまとめて確かめるとき（F-医師-6）。
- 危ないこと：
  - 医師が確認していない結果が「確認済み」に見える・一覧から消える（訂正の後、別の値を見て確認した、確認の途中で訂正が届いた）
  - 確認すべき結果が誰の一覧にも出ずに埋もれる（指示した医師が退職・休み、訂正で未確認に戻ったのに前の確認者が気づかない）
  - 検査会社の訂正を取り込めずに拒んだ後、検査会社が誤りと分かっている前の値が、印なしに「今の値」「確認済み」のまま医師に出続ける
  - 別の患者の結果を、開いている患者の結果として見る・確認する
  - 結び付けを取り消した後、前の患者の側に結果・「確認済み」が残る、結び付け直した側に確認が引き継がれる、確認した医師が取消を知らない
  - 単位の違う値を同じ列に並べて、値の上下を読み違える
  - ソフトが目標値と比べた印・換算した値を出して、医療機器プログラムに当たる表示になる（[R-SaMD] F-14・F-15）
  - 検査会社の印と、ZERO が基準範囲と比べた印を取り違える

範囲の外（作り直しなしに足せる形にする。11節）：確認の引継ぎ（REQ-604 の3）、O欄への引用（M3-06）、結果への対応（M3-07）、紙の結果（REQ-601 の4）、検査会社をまたいで項目をつなぐ対応表（JLAC10。#64）、不等号つきの値を数として扱うこと。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-603 の1（項目ごとの日付順の表。単位の違う値を同じ列に混ぜない） | 6.1 の系列の鍵（検査会社・項目の符号・単位）、7.1 |
| REQ-603 の2（数値の項目のグラフ） | 7.1 の系列の点（数の値だけ）。描き方は 13節 |
| REQ-603 の3（基準範囲外の印は、その結果の検査会社の基準範囲との比較だけ） | 6.2 の比べ方（1か所）、7.1 の `referenceComparison` |
| REQ-603 の4（値を変えない。換算値を出さない） | 6.2・6.3、5節（値の表は追記だけ） |
| REQ-603 の5（訂正は最新の値を出し、前の値と訂正の事実を履歴で見られる。表と一覧に「訂正あり」） | 5.2・5.3、6.4、7.1・7.2・7.5 |
| REQ-603 の6（検査会社の印は届いたとおり、基準範囲外の印と分けて出す） | 7.1 の `labFlag` と `referenceComparison` を別の項目にする |
| REQ-604 の1（指示した医師の未確認の一覧。患者ID・氏名・検査・採取日・報告日・基準範囲外の印の有無） | 6.6、7.3 |
| REQ-604 の2（確認済みにすると医師と日時が残り、一覧から消える） | 5.4、6.5、7.4 |
| REQ-604 の4（確認しても値は変わらない） | 5.4（確認は別の表。値の表に触れない） |
| REQ-604 の5（いつから残っているか。目立たせる日数は設定、既定は目立たせない） | 6.6 の `pendingSince`、5.6 の設定 |
| REQ-604 の6（訂正で未確認に戻り、前に確認した医師の一覧に「訂正あり」で出る。前の確認は履歴に残る） | 6.4・6.5（確認は値の版を指す）、6.6 の一覧の条件、7.2 の確認の履歴 |
| REQ-604 の7、REQ-602 の4・6（取消で確認は外れ、確認した医師に知らせる。結び付け直しは未確認） | 6.5 の規則（確認は結び付けの行を指す）、6.7 の取消の知らせ、5.5 |
| REQ-302（時系列に結果を出す） | 6.8 の時系列の口 |
| 共通の【患者の照合】 | 6.5 の2（確認の本文の `patientId` と結び付けの患者をサーバーで照らす）、7節（患者ごとの読みは応答の先頭に `patientId`） |
| CASE-01-R4 の前半（確認した医師と日時） | 5.4、7.2 |
| CASE-01-S3（ソフトが目標値と比べない） | 6.2、6.3、10.1 の LV-3 |
| #534 の申し送り（PR #655 の clinical 推奨2：違った欄を求め直して出す。qa 推奨1：検査会社を出す） | 6.9、7.2・7.5 |
| #534 の申し送り（PR #766 の推奨：書き出しの符号の違反の分け方、拒否の記録の細工の試験） | 12節 |
| 拒んだ訂正の印と知らせ（PR #826 の臨床安全レビューの必須1。HZ-522 の「古い値で判断する」） | 5.7、6.10、7.1〜7.4・7.8 |
| 確認する医師によらない未確認の一覧（PR #826 の臨床安全レビューの必須2。HZ-527） | 3.3、6.6、7.3・7.4 |
| 危険事象の一覧との結び付け（PR #826 の臨床安全レビューの必須3） | 15節 |

## 3. 比べた案と選んだもの

### 3.1 確認の単位と、確認の行が指すもの（ADR-0050 の決定1）

取り込みメモ 11節は「確認の行は結び付けの行と値の行の組を指す」「確認済みは、生きている結び付けで、かつ今の値の版に確認があるときだけ」と約束した。そのうえで、医師が1回の操作で確認する単位を決める。

| 案 | 内容 | 良い点 | 悪い点 |
| --- | --- | --- | --- |
| A（採用） | 操作は報告（1検体の1回の報告）ごと。1回の確認を「確認の行」1行（結び付けを指す）と、そのとき画面に出ていた値の版ごとの「確認の項目の行」（値の版を指す）に分けて持つ | 医師が見る単位（1枚の報告）と操作が合う。訂正で一部の項目だけが新しい版になると、その項目に確認がなくなり、報告が「未確認」に戻ることが形から成り立つ。前の確認が「どの値を見たか」を版の行で残す（REQ-604 の6「その時の値」） | 行が2つの表に分かれる |
| B | 値（項目）ごとに確認する | 細かく残せる | 1つの報告に十数項目あり、医師の手数が増える（K-03 の3手に収まらない）。一部だけ確認した中途の状態が生まれる |
| C | 報告ごとに1行だけ持ち、「どの版を見たか」を持たない | 単純 | 訂正で未確認に戻す規則を、確認の時刻と訂正の時刻の前後で決めることになる。同じトランザクションの `now()` が並ぶと前後が決まらない。その時の値を残せない |

A を選ぶ。確認の行は `(tenant_id, link_id, patient_id)` と `(tenant_id, link_id, report_id)` で結び付けを、確認の項目の行は `(tenant_id, result_id, report_id)` で値の版を指す（どれも複合の外部キー。5.4）。これで「確認の患者＝結び付けの患者」「確認した値＝その報告の値」を DB が守る。

### 3.2 検査会社の訂正の受け方（ADR-0050 の決定2。取り込みメモ 11節の「報告の患者の情報・指示の識別子が変わる訂正は、照合をやり直すか拒むかを M3-05 で決める」）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 同じ検査会社・同じ受付番号で中身の違う報告を「訂正」として受ける。ただし、報告の識別の欄（指示の識別子・患者番号・氏名・カナ・生年月日・性別・採取日）が前と1字でも違えば、ファイル全体を拒む（`report-identity-changed`）。前の報告にあった項目が訂正に無ければ拒む（`report-item-missing`）。値の欄が変わった項目だけに新しい版を足す | 採る。結び付けと確認は報告の識別の情報を前提にしている。識別が変わる訂正を受けて照合をやり直すと、既に確認・対応した結果が黙って別の患者に移りうる（いちばん重い危険）。拒めば職員が検査会社に確かめ、要るなら手で結び付けを取り消して付け直す（取り込みメモ 6.4・6.3。理由が残る） |
| B | 識別が変わる訂正も受け、照合をやり直す | 採らない。確認済み・対応中の結果の患者が、取り込みの操作だけで変わる。取消の知らせ（6.7）と対応の中止（M3-07）を取り込みの中で起こすことになり、全部か無しかのトランザクションが重くなる |
| C | 訂正を新しい報告（別の行）として入れ、前の報告に「置き換え済み」の印 | 採らない。同じ受付番号が2つの報告になり、取り込みメモ 5.3 の一意（`UNIQUE (tenant_id, source_id, accession_no)`）と、結び付け・確認が報告を指す形を崩す |

訂正に無い項目を「取り消された」と読まずに拒むのは、【推測】：検査会社の訂正は報告全体を送り直すのが普通で、項目が欠けたのが取り消しか送り漏れかをファイルから見分けられないため。どちらに読んでも黙って値を消す・残すことになる。拒否は全部か無しか（取り込みメモ 3.3）のため同じファイルのほかの結果も入らないが、これは今の `report-changed` と同じ扱いで、画面の文（取り込みメモ 13節）もそのまま使える。

**拒んだ後に古い値が出続けることへの対策**（PR #826 の臨床安全レビューの必須1）：拒むだけでは、医師が開く患者の結果の表・報告・未確認の一覧・時系列に前の値が今の値のまま出続け、確認済みならそのまま「確認済み」に見える。拒否は取り込みの画面で医事職員にしか出ない。そこで、拒んだファイルの中で既にある報告に当たる中身の違う報告を、拒んだ取り込みの子の行（5.7）に残し、その報告に「検査会社の訂正が届いたが取り込めていない」の印（`blockedCorrection`）を付ける（6.10）。印は医師の見るすべての面（7.1・7.2・7.3・時系列）に出し、確認済みの報告でも、確認する医師と前に確認した医師に知らせる（既読にするまで。取消の知らせ 6.7 と同じ形）。印は値を変えない・隠さない（訂正の中身は届いていないので、ZERO が値を選び直すことはできない）。拒んだ後に正しい値を入れる道（報告の取消と入れ直し）はまだなく（14節の3）、その間に残る危険は 9節と 15節に書く。

### 3.3 誰が確認できるか・確認する医師が使っていないとき（ADR-0050 の決定3。取り込みメモ 11節の「確認する医師の付け替え（M3-05）」を置き換える）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 確認できるのは `lab_result.confirm`（医師）を持つ職員なら誰でも。一覧は「自分が確認する結果」（`scope=mine`。結び付けの `reviewer_staff_id` が自分、または同じ結び付けで前の版を自分が確認した）と、「確認する医師によらない全部の未確認」（`scope=all`。医療機関の未確認のすべてと、取り込めていない訂正の印のある報告。行ごとに確認する医師と、その医師が今 `lab_result.confirm` を持つか（`reviewerActive`）を出す）の2つを出す。付け替えの表（引継ぎ。REQ-604 の3）は作らない | 採る。HZ-527（使っていない医師のまま埋もれる）を、ほかの医師が2つ目の一覧で見つけて確認できるようにして減らす。付け替えは REQ-604 の3で M3-05 の範囲の外（チケットの受入条件）で、作る形は 11節で約束する |
| B | 確認できるのは結び付けの `reviewer_staff_id` の医師だけ。ほかの医師は付け替えてから確認する | 採らない。小さな診療所で、別の医師が再診で結果を見て説明する場面（CASE-01 の場面4 の型）で確認できず、付け替えの表と手順が先に要る |
| C | 取り込みメモ 11節のとおり、付け替えの表と使っていない医師の一覧を M3-05 で作る | 採らない。A で危険を減らせ（残る危険は下と 15節）、REQ-604 の3は後と決まっている。付け替えの表を作っても、#84 までと数日の休みの間は「使っていない」ことを見分けられない点は同じ。表を先に作ると、付け替えの規則（誰が・誰に・理由）を要求なしに決めることになる |

**「使っていない医師」を今の仕組みで見分けられる範囲**（PR #826 の臨床安全レビューの必須2）：

- この設計を決めたときは、利用者の無効化（#84）がまだなく、`IStaffDirectory.IsActivePhysicianAsync` は医師の職種を持つ職員をすべて「使っている」と返した。これだけで「使っていない医師が確認する結果」を決めると、一覧はいつも空になり、HZ-527 の対策として働かない。
- 決めたときに見分けられたのは、職種の変更（`access.staff_role_change`。REQ-701 の3）で医師の職種を外された職員だけ（`GetStaffOperationStatesAsync(…, lab_result.confirm)` が偽）。退職した医師の職種を外す運用なら、その医師の結果は `reviewerActive = false` になる。#84 の実装Aから、利用停止・無効にした職員もこの読みで偽になる（Orders は変えずに済んだ。`Issue84StoppedReviewerTests` が確かめる）。#84 の実装Eから、医師の職種があって有効でも、**今ログインできない医師**（資格情報が未発行・再発行待ち、2つ目の要素の鍵を外された、仮のパスワードの期限が切れた）は `reviewerActive = false` にする。確認はログインできないと行えないため（`staff-administration.md` 15節。`Issue84ReviewerWhoCannotLogInTests`）。失敗によるロックは短いので見ない。
- **休み**（一時的に使っていない医師）：長い休みは、#84 の利用停止にすれば `reviewerActive = false` になる（その間はログインできない。`staff-administration.md` 4.1・15節）。数日の休みは表せない。休みだけの状態を足すかは、確認の引継ぎ（REQ-604 の3）で決める。
- このため、`reviewerActive` だけに頼らず、`scope=all`（確認する医師によらない全部の未確認）を医師なら誰でも開けるようにし、`pendingDays`・`overdue`（設定 `orders.lab_review.highlight_after_days`）で古いものを目立たせる。休みの医師の結果は「確認する医師は使っている」と読まれたまま、`scope=all` の古い順の並びと日数で見つける形になる。設定の既定は値なし（REQ-604 の5）で、既定のままでは目立たせないので、ほかの医師が `scope=all` を開かない限り見つからない。これは残る危険として HZ-527 の「まだ確かめていないこと」に載せる（15節）。左の列に `scope=all` の件数を出す（7.4）ことで、開かなくても件数の増えに気づけるようにする。

比べた案：`scope=all` を作らず、#84 を待って「使っていない医師が確認する結果」だけを出す案は、#84 までと数日の休みの間に HZ-527 が防げないので採らない。設定の日数を過ぎたものだけを出す案は、既定が値なしのため既定では何も出ないので採らない（日数は目立たせ方に使う）。

【推測】：指示した医師でない医師が確認したとき、指示した医師の一覧からは消える。確認したのが誰かを結果の表示に出す（7.2 の `reviews`）ので、指示した医師は必要なら見られる。指示した医師に別に知らせる形は、架空の流れで要ると分かったときに足す（14節の2）。

### 3.4 時系列の列（系列）の分け方（取り込みメモ 14節の2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 系列の鍵を（検査会社、検査会社の項目の符号、単位の文字）にする。同じ検査会社・同じ符号で単位だけが違う系列には「単位が違う系列あり」の印を付ける | 採る。REQ-603 の1（単位の違う値を同じ列に混ぜない）を、文字の比べだけで確実に守れる。検査会社をまたいで同じ検査をつなぐには項目の対応表が要り、JLAC10 の利用条件の調査（#64）を待つ |
| B | ZERO の検査マスタの符号に対応させてつなぐ | 採らない（今は対応表がない。対応表を作るときに鍵へ足す。11節） |
| C | 項目の名前でつなぐ | 採らない。名前の表記の揺れで、別の検査を同じ列に並べうる |

単位の文字は届いたとおりに比べる（`mg/dL` と `mg/dl` は別の系列）。【推測】：大文字・小文字の違いを同じ単位と読むと、`mU/L` と `MU/L` のような意味の違う単位を混ぜる危険が残るため、正規化しない。

### 3.5 時系列の口を置く場所

結果は Orders の表にある（ADR-0045）。患者の結果の表（7.1）は Orders の API とし、過去の記録の時系列（REQ-302）には Records の既存の口 `IPatientTimelineSource` を Orders が実装して報告を1件ずつ足す（検査の指示 `LabOrderTimelineSource` と同じ形）。M3-06 の引用が使う読みの口は、Records が定め Orders が実装する（取り込みメモ 11節の約束のとおり）。この設計メモは、その口が返す中身を 6.3 の照会 `CurrentPatientLabValues` に1つにまとめ、表・時系列・引用が同じ照会を通る形にする（口の型そのものは M3-06 の設計で決める）。

## 4. モジュールと責任

| モジュール | 責任 |
| --- | --- |
| `Zero.Modules.Orders` | 訂正の取り込み（6.4）、確認の表と規則（5.4・6.5）、取消の知らせ（6.7）、患者の結果の表・未確認の一覧・確認の API（7節）、時系列の口の実装（6.8）、設定の値と変更の履歴の保存（5.6。Kernel の `ITenantSettingWriter`（書く口）と `ITenantSettingListing`（一覧に出す口）を実装する）、書き出し（12節） |
| `Zero.Modules.Records` | 変えない（既存の `IPatientTimelineSource` を Orders が実装する。M3-06 で引用の口を定める） |
| `Zero.Modules.Patients` | 公開の口 `IPatientIdentityMatching` に、（患者、基本情報の版の番号）ごとの照合の情報を引く読みを足す（6.9。#733 で書き出しの確かめ用に `IPortablePatientCheck.GetMatchIdentitiesAsync` として作った読みと同じ中身を、通常の口に出す）。患者の表示（患者番号・氏名）の読みは既存の口を使う |
| `Zero.Modules.Access` | 変えない。`lab_result.confirm`（医師）、`record_history.read`（医師・看護師・管理栄養士）、`IStaffDirectory.GetStaffOperationStatesAsync`（確認する医師が今 `lab_result.confirm` を持つか。3.3）・表示の名前を使う。`IsActivePhysicianAsync` は、決めたときは医師の職種を持つ職員をすべて真と返したので、使っていない医師の見分けには使わない |
| `Zero.Kernel` | 設定の一覧に出す口 `ITenantSettingListing`（`Zero.Kernel.Settings`）を足す。Access の `GET /api/settings` が、権限の行の後に、この口を実装したモジュールの行を鍵の順に足す（5.6） |
| `Zero.Modules.Settings` | 変えない（設定の値は Orders が自分の表に持つ。5.6） |
| `Zero.LabResultFiles` | 変えない（訂正も同じ形式・同じ部品で読む。取り込みメモ 3.2 の守りはそのまま） |
| web | 画面（13節。`ux-designer` が足す） |

## 5. データモデル

すべて `orders` スキーマ。医療機関で分ける表（`IsolatedTables`）に足す。追記だけの表は `OrdersModule.AppendOnlyTables` に足し、書き換え・削除・TRUNCATE をトリガーで拒む。性格 `finalized` の表を足すので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る（lessons「バックエンドとDB」の #259）。

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `lab_report_correction`（新） | 確定版・保存期間あり | SELECT、INSERT |
| `lab_result`（列を足す） | 確定版・保存期間あり（変えない） | SELECT、INSERT（変えない） |
| `lab_result_import`（列を足す） | 確定版・保存期間あり（変えない） | SELECT、INSERT（変えない） |
| `lab_result_review`・`lab_result_review_item`（新） | 確定版・保存期間あり | SELECT、INSERT |
| `lab_result_unlink_ack`（新） | 確定版・保存期間あり | SELECT、INSERT |
| `lab_result_import_rejection_report`（新） | 確定版・保存期間あり | SELECT、INSERT |
| `lab_result_blocked_correction_ack`（新） | 確定版・保存期間あり | SELECT、INSERT |

### 5.1 版の数え方（言葉）

- **報告の改訂**：報告の最初の取り込みを改訂1とし、訂正を受けるたびに改訂2、3…と数える。改訂1は今の `lab_report` の行そのもの（`import_id`・`reported_on`・`content_sha256`）。改訂2以降は `lab_report_correction` の行。
- **値の版**：`lab_result.version_number`。同じ報告・同じ項目の中で1から欠けずに続く。訂正で値の欄（4.3 の12〜19。項目の名前・値の種類・値・単位・基準範囲の下限・上限・文字・検査会社の印）が前の版と変わった項目だけが次の版になる。訂正で初めて現れた項目は版1で、改訂を指す。
- **今の値**：報告の項目ごとに、いちばん大きい版。

### 5.2 訂正 `lab_report_correction`（REQ-603 の5）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー |
| `report_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, report_id) REFERENCES orders.lab_report` |
| `revision_no` | `smallint` | 非NULL、`CHECK (revision_no >= 2)`、**`UNIQUE (tenant_id, report_id, revision_no)`** |
| `import_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, import_id) REFERENCES orders.lab_result_import`（この訂正を入れた取り込み） |
| `reported_on` | `date` | 非NULL（訂正のファイルの報告日） |
| `content_sha256` | `bytea` | 非NULL、32バイト（作り方は取り込みメモ 5.3 と同じ）。`UNIQUE (tenant_id, report_id, content_sha256)` |
| `changed_item_count`・`added_item_count` | `smallint` | 非NULL、0以上（値の欄が変わった項目・新しく現れた項目の数。両方0の訂正は「再報告」。6.4 の5） |

- `UNIQUE (tenant_id, id, report_id)`（値の行が改訂と報告を組で指すため）。
- **番号の続き方をトリガーで守る**（BEFORE INSERT）：`revision_no = 2` なら同じ報告の訂正がないこと、`n > 2` なら `n-1` があること。
- 改訂の `content_sha256` が報告の改訂1（`lab_report.content_sha256`）と同じ行は、アプリで作らない（6.4 の2で「既に取り込み済み」に数える）。試験で確かめる。

### 5.3 値の行に足す列 `lab_result`

- **`CHECK (version_number = 1)` を外す**（取り込みメモ 5.3・11節の約束）。
- `correction_id uuid NULL`：`FOREIGN KEY (tenant_id, correction_id, report_id) REFERENCES orders.lab_report_correction (tenant_id, id, report_id)`（MATCH SIMPLE。NULL は改訂1の値）。
- `CHECK (version_number = 1 OR correction_id IS NOT NULL)`（版2以降は必ず訂正から来る）。NULL を当てた行で拒まれることを試験で確かめる（lessons「バックエンドとDB」の CHECK と NULL）。
- 一意：既存の `UNIQUE (tenant_id, report_id, item_code, version_number)` に加え、部分の一意の索引 `(tenant_id, report_id, item_code, correction_id) WHERE correction_id IS NOT NULL`（1つの訂正で同じ項目に2つの版を作らない）。
- **版の続き方をトリガーで守る**（BEFORE INSERT）：`version_number = 1` なら同じ報告・同じ項目の行がないこと、`n > 1` なら `n-1` があること。
- 値の行の `import_id` は、改訂1の値なら報告の `import_id`、訂正の値なら訂正の `import_id` と同じ（アプリで守り、書き出しの確かめ（書き出しの 20.5 の (R)）が確かめる）。
- **項目の順 `item_no smallint NOT NULL`**（`CHECK (item_no >= 1)`。PR #874 の画面の確認の必須4への設計担当の判断 issuecomment-7799956304）：検査会社のファイルの行の順を残し、画面の項目を検査会社の並び（同じ報告の HbA1c → 空腹時血糖 など）で出す。
  - 最初に届いた報告では、ファイルの行の順に 1..n。訂正では、版1の項目の番号を引き継ぎ（版2以降も同じ番号）、訂正で初めて現れた項目には、今の最大の番号の次から、ファイルの行の順に振る（ファイルの先頭にあっても最後に足す。前に見た並びを動かさないため）。
  - 部分の一意の索引 `ux_lab_result_item_no (tenant_id, report_id, item_no) WHERE version_number = 1`（同じ報告の版1で番号が重ならない）。版の続き方のトリガー（`orders.lab_result_version_guard`）が、版2以降の番号が前の版と同じことを確かめる。
  - 移行 `20261218010000_LabResultItemOrder` は列を足し、既にある行を報告ごとに項目の符号の順（`COLLATE "C"`）で埋める。値の行は追記だけ（`lab_result_immutable` のトリガーが UPDATE を拒む）なので、同じ移行の中でだけトリガーを止めて埋め、すぐ戻す（RLS の FORCE も同じ移行の中で外して戻す）。移行の後もトリガーが効いていることは、`Issue534ItemOrderTests.After_the_item_order_migration_even_the_owner_cannot_update_or_delete_a_stored_value_because_the_append_only_trigger_is_back_on` が確かめる（トリガーが有効（`tgenabled = 'O'`）であることと、所有者の接続で、CHECK・NOT NULL を満たす値（今の値のまま）の UPDATE 2つと DELETE が、トリガーの符号 `ZR005` と「追記だけの表」の文で拒まれること。アプリの接続は権限で先に止まり、CHECK に反する値の UPDATE は CHECK で止まるので、トリガーが無効でも通ってしまう。既存の `Issue533LabResultDatabaseTests` はこの2つの形でしか確かめていないので、根拠にしない。PR #874 のセキュリティの再確認 M1）。
  - 読み出しは項目の順で並べる（7.2 の項目と版の履歴、項目名の要約 `itemNames`、7.1 の系列の並び（13.7））。

### 5.4 確認 `lab_result_review`・`lab_result_review_item`（REQ-604 の2・4・6）

`orders.lab_result_review`（1回の確認の操作。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`id` | `uuid` | 主キー |
| `link_id` | `uuid` | 非NULL |
| `patient_id`・`report_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, link_id, patient_id) REFERENCES orders.lab_result_link (tenant_id, id, patient_id)`** と **`FOREIGN KEY (tenant_id, link_id, report_id) REFERENCES orders.lab_result_link (tenant_id, id, report_id)`**（どちらも取り込みメモ 5.4 で用意した一意を使う） |
| `reviewed_by`・`reviewed_at` | | 非NULL |
| `item_count` | `smallint` | 非NULL、1以上（確認の項目の行の数。アプリが同じトランザクションで項目を書き、試験で一致を確かめる） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, reviewed_by, request_id)` |

- `UNIQUE (tenant_id, id, report_id)`（項目の行が同じ報告の値だけを指すため）、`UNIQUE (tenant_id, id, link_id, patient_id)`（M3-07 の対応が「どの確認に基づくか」を患者と組で指すため。11節）。
- **取り消した結び付けに確認を足さない**（BEFORE INSERT）：`link_id` の結び付けに取消の行がないこと。違えば SQLSTATE（Orders の次の空き）で拒む。アプリの 409（6.5 の3）の最後の守り。

`orders.lab_result_review_item`（その確認で医師が見た値の版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`review_id`・`result_id` | `uuid` | 主キー `(tenant_id, review_id, result_id)` |
| `report_id` | `uuid` | 非NULL。**`FOREIGN KEY (tenant_id, review_id, report_id) REFERENCES orders.lab_result_review (tenant_id, id, report_id)`** と **`FOREIGN KEY (tenant_id, result_id, report_id) REFERENCES orders.lab_result (tenant_id, id, report_id)`**（確認した値は、その確認の報告の値に限る） |

- 値の表（`lab_result`）には触れない（REQ-604 の4：確認しても値は変わらない）。

**確認の状態**（列に持たず、Orders の中の1つの照会 `LabReportReviewState` で決める。一覧・表・時系列・後のチケットがこれを使う）：

| 報告の確認の状態 | 条件 |
| --- | --- |
| 対象外 | 生きている結び付けがない（照合できなかった、または取り消された） |
| 確認済み | 生きている結び付けがあり、報告の**すべての今の値**が、その結び付けを指すどれかの確認の項目の行に入っている |
| 未確認（訂正あり） | 生きている結び付けがあり、その結び付けに確認が1つ以上あるが、今の値のうち確認の項目にないものがある（訂正で新しい版・新しい項目ができた） |
| 未確認 | 生きている結び付けがあり、その結び付けに確認がない |

- 確認の状態は結び付けの行ごとに決まるので、取り消した結び付けの確認は数えない。結び付け直した新しい結び付けには確認がない（REQ-602 の6。取り込みメモ 3.4 の約束が形から成り立つ）。
- 「訂正あり」の印は確認の状態と別に、報告に訂正（改訂2以降）があり、かつ値の版2以降か訂正で足された項目があるときに付ける（7.1 の `correctionState`）。確認済みの後に訂正を受けて、その訂正の値を確認し直した報告は「確認済み」で、「訂正あり」の印は残る（REQ-603 の5）。

### 5.5 取消の知らせの既読 `lab_result_unlink_ack`（REQ-602 の4の後半）

確認済み（確認が1つ以上ある）の結び付けが取り消されたことを、その結び付けで確認した医師ごとに知らせる。知らせそのものは行を持たず、「取消の行があり、その結び付けに自分の確認があり、自分の既読の行がない」で決める（6.7）。既読の行だけを持つ。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`link_id`・`staff_id` | `uuid` | 主キー `(tenant_id, link_id, staff_id)` |
| `patient_id` | `uuid` | 非NULL、**`FOREIGN KEY (tenant_id, link_id, patient_id) REFERENCES orders.lab_result_unlink (tenant_id, link_id, patient_id)`**（取消の行に `UNIQUE (tenant_id, link_id, patient_id)` を足す。取り込みメモ 5.4 の取消の行は既にこの組の列を持つ） |
| `acked_at` | `timestamptz` | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, staff_id, request_id)` |

- 既読にできるのは、知らせの相手になりうる医師だけ（アプリで確かめる。6.7。条件は取り込みメモ 6.4.1 の「知らせの相手を広げる決まり」）。

### 5.6 取り込みの行に足す列と、設定

- `lab_result_import.corrected_report_count integer NOT NULL DEFAULT 0 CHECK (corrected_report_count >= 0)`。取り込みメモ 5.2 の `CHECK (report_count = new_report_count + duplicate_report_count)` を `report_count = new_report_count + duplicate_report_count + corrected_report_count` に置き換える（既存の行は0で成り立つ）。
- 設定（ADR-0014。Orders が定義を宣言する）：`orders.lab_review.highlight_after_days`。区分 `ClinicalRule`、整数 1〜90、**既定は値なし（目立たせない）**（REQ-604 の5。`tenant-settings.md` 4.3 の「診療ルールの値の既定は使わない」）。設定の画面に出す例は `open-questions.md` 4.1 の V-02（7日。【推測】、「医師の確認前」）。
- 設定の値の置き場と形（architect の答え：#534 の issuecomment-7790073872 の案A。介護連携の設定 `CareSettings` と同じ形。ADR は要らない）：
  - 表 `orders.setting`（今の値）：`tenant_id`、`key`（`^orders\.[a-z0-9_.]{1,100}$` の CHECK）、`value jsonb`、`revision bigint`（1以上）、`updated_at`、`updated_by`。主キー (`tenant_id`, `key`)。更新できる（SELECT・INSERT・UPDATE）。
  - 表 `orders.setting_change`（変更の履歴。追記だけ）：`tenant_id`、`id`、`key`、`revision`、`old_value jsonb`、`value jsonb`（既定に戻したときは null）、`reason`（1〜500字）、`changed_by`、`changed_at`。主キー (`tenant_id`, `id`)、(`tenant_id`, `key`, `revision`) で一意。UPDATE・DELETE・TRUNCATE をトリガーで拒む（SELECT・INSERT だけ）。
  - 値の形：JSON の整数 1〜90。文字・小数・範囲の外は 400（`tenant-settings.md` の書く口の形）。`useDefault` は値をなし（既定）に戻す。古い `revision` での書き込みは 409。
  - 変更のたびに監査 `settings.changed` を1件（`target_type` は `orders_setting_change`、`target_id` は変更の行の ID。理由と値は監査に入れない）。
  - 読めない値（表の値が範囲の外・整数でない・形の違う JSON）は、目立たせない（`overdue` を常に false）側に倒し、7.3 の `highlightAfterDaysSource` を `failSafe` にする（`tenant-settings.md` 4.4）。設定の一覧（`GET /api/settings`）でも、その行は `source = failSafe`・`value = null` で出す。
  - 書き出しは 12節。

### 5.7 拒んだ訂正 `lab_result_import_rejection_report`・`lab_result_blocked_correction_ack`（PR #826 の臨床安全レビューの必須1）

拒んだ取り込みの行（取り込みメモ 5.5）は、最初に見つかった拒否の1件（符号・行・欄・受付番号）しか持たず、検査会社（`source_id`）も持たないので、どの報告の訂正が入らなかったかを確かに引けない。そこで子の表を足す。

`orders.lab_result_import_rejection_report`（拒んだファイルの中で、既にある報告に当たり、中身が違った報告。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`rejection_id`・`report_id` | `uuid` | 主キー `(tenant_id, rejection_id, report_id)`。`FOREIGN KEY (tenant_id, rejection_id) REFERENCES orders.lab_result_import_rejection`、`FOREIGN KEY (tenant_id, report_id) REFERENCES orders.lab_report` |
| `reason` | `text` | 非NULL、`CHECK (reason IN ('identity-changed', 'item-missing', 'date-regressed', 'blocked-by-other'))`。`blocked-by-other` は、その報告の訂正自体は受けられたが、同じファイルの別の拒否で全部か無しかにより入らなかったもの |
| `content_sha256` | `bytea` | 非NULL、32バイト（拒んだ報告の中身の要約値。作り方は取り込みメモ 5.3 と同じ） |

- 書くのは、ファイルを報告ごとに分けて既にある報告と比べるところ（6.4 の2）まで進んだ拒否だけ。その手前で止まる拒否（形式の壊れ・上限超え。取り込みメモ 4節）では報告を確かに分けられないので書かない（拒否の行だけが残る。15節の残る危険）。
- 6.4 の3は、最初の違反で止めずにファイルのすべての報告を比べ終えてから拒み、既にある報告に当たり中身の違うもの（前のどの改訂とも違うもの）を全部この表に書く。応答（400）と拒否の行の符号・行・欄・受付番号は、今のとおり最初の違反の1件。
- 拒否の行と同じ新しいトランザクションで書く（取り込みメモ 5.5 の「取り込みを取り消した後に、拒否の行と監査を一緒に書く」に乗る）。

`orders.lab_result_blocked_correction_ack`（取り込めていない訂正の知らせを、医師が既読にした行。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`rejection_id`・`report_id`・`staff_id` | `uuid` | 主キー `(tenant_id, rejection_id, report_id, staff_id)`。`FOREIGN KEY (tenant_id, rejection_id, report_id) REFERENCES orders.lab_result_import_rejection_report` |
| `link_id`・`patient_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, link_id, patient_id) REFERENCES orders.lab_result_link (tenant_id, id, patient_id)`（既読にしたときの生きている結び付けと患者） |
| `acked_at` | `timestamptz` | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, staff_id, request_id)` |

- 同じ報告に同じ中身（`content_sha256`）の拒否が繰り返し届いても、そのどれかを既読にした医師には、もう一度知らせない（6.10）。中身が違う新しい拒否は、新しい知らせになる。
- 既読は知らせを消すだけで、報告の印（`blockedCorrection`）は消さない（6.10 の1）。

## 6. 規則と手順

### 6.1 系列（REQ-603 の1）

- 系列の鍵は（`lab_report.source_id`、`lab_result.item_code`、`lab_result.unit`）。単位が空の値は「単位なし」の系列で、単位のある系列と混ぜない。
- 系列の名前は、その系列の今の値のうち採取日がいちばん新しいものの `item_name`。名前が途中で変わっても同じ系列（鍵に名前を入れない）。
- 同じ検査会社・同じ項目の符号で単位の違う系列があれば、どちらの系列にも `otherUnitSeries`（ほかの単位の系列の鍵の一覧）を付ける。画面は「単位が違う系列あり」と出し、横に並べるか隣に置く（13節）。
- 系列の点は、その患者の**生きている結び付け**の報告の**今の値**だけ（6.3）。採取日の新しい順。同じ採取日に同じ系列の値が2つ以上（別の受付番号）あれば両方出す（並べ替えの二次の鍵は報告日、受付番号）。

### 6.2 基準範囲との比べ（REQ-603 の3。比べる場所は Orders の中の1か所 `LabReferenceComparison`）

- 比べるのは、その値に付いて届いた検査会社の基準範囲（`reference_low`・`reference_high`）だけ。医師・医療機関の目標値、ほかの検査会社・ほかの日の基準範囲とは比べない。目標値を持つ設定を作らない（CASE-01-S3）。
- 値が数（`value_kind = 'numeric'`）で、下限があり値 < 下限なら `below`、上限があり値 > 上限なら `above`、それ以外で下限か上限が1つ以上あれば `within`。境界の値（＝下限・＝上限）は `within`【推測】：検査会社の基準範囲の書き方は「以上・以下」が普通のため。
- 下限も上限もない、または値が文字（`<0.5` などを含む）なら `not-compared`。基準範囲の文字（`reference_text`。例「(-)」）とは比べない（文字の比べは判定を足すことになるため）。
- 比べは `numeric` どうしの正確な比べ（浮動小数にしない）。結果は応答の `referenceComparison` に入れ、画面は比べ直さない。
- 検査会社の印（`lab_flag`）は計算し直さず、`referenceComparison` と別の項目で返す（REQ-603 の6）。両者が食い違っても（印が `H` で比べは `within` など）どちらも直さず、そのまま出す。

### 6.3 患者の今の値 `CurrentPatientLabValues`（表・時系列・M3-06 の引用が通る1つの照会）

- 返すのは、その患者の生きている結び付け（取り込みメモ 5.4 の `CurrentLabReportLinks`）の報告の、項目ごとの今の値だけ。取り消した結び付けの報告・古い版は返さない（古い版は報告の詳細 7.2 の履歴でだけ見る）。
- 項目ごとに：値 ID（`resultId`）・版の番号・報告 ID・結び付け ID と番号・採取日・報告日（今の改訂の報告日）・検査会社（ID・符号・名前）・項目の符号と名前・値の種類・値（届いた文字と数）・単位・基準範囲（下限・上限・文字）・検査会社の印・`referenceComparison`・`correctionState`（`none`・`corrected`（版2以降）・`added-by-correction`（訂正で現れた版1））・`blockedCorrection`（その報告に取り込めていない訂正があるか。6.10。報告の印を項目ごとにも付け、表の値のそばに出せるようにする）。
- **値の表示の桁**（HZ-529。取り込みメモ 14節の3 と hazards.md の「表示の桁の扱いは M3-05」をここで決める）：表・報告・確認の窓・時系列に出す値は、届いた文字（`valueText`）をそのまま出す。数（`valueNumeric`）から文字を作り直さない（`7.40` を `7.4` にしない、桁を丸めない・足さない）。数は、グラフの点の位置と基準範囲との比べ（6.2）にだけ使う。グラフの点の吹き出し・軸のそばの値の表示も届いた文字を使う。基準範囲の下限・上限は元の文字を持たない（取り込みメモ 5.3）ので、末尾の0を除いた10進の文字で出す（指数表記にしない）。応答は `valueText` と `valueNumeric` の両方を返し、画面は数を文字に直して表に出さない（13節に入れる）。
- 換算・計算した値（eGFR、平均、前回との差など）は返さない（REQ-603 の4、[R-SaMD] F-15）。

### 6.4 訂正の取り込み（取り込みメモ 6.1 の5を置き換える）

取り込みメモ 6.1 の1〜4・6〜9 はそのまま。5を次に置き換える。

1. 報告ごとに、同じ検査会社・同じ受付番号の報告が既にあるかを見る。なければ新しい報告（今のまま）。
2. あれば、ファイルの報告の中身の要約値（取り込みメモ 5.3 の作り方）を、その報告の改訂1と改訂2以降の**どれか**と比べる。どれかと同じなら「既に取り込み済みの報告」に数えて入れない（検査会社が前の送付を含めて送り直す場合。前の改訂と同じ中身の送り直しで、新しい改訂を古い値に戻さない）。
3. どれとも違えば訂正。次をすべて確かめ、1つでも違えばファイル全体を拒む（何も書かない。拒否の記録と監査は今の `report-changed` と同じ形。取り込みメモ 5.5・8節）。最初の違反で止めずに、ファイルのすべての報告を比べ終えてから拒み、既にある報告に当たる中身の違う報告をすべて拒んだ訂正の子の行（5.7）に書く（応答と拒否の行は最初の違反の1件）：
   1. 報告の識別の欄（4.3 の3〜9：指示の識別子・患者番号・氏名・カナ・生年月日・性別・採取日）が、保存した報告と届いた文字のまま同じ。違えば 400 `report-identity-changed`（行の番号・受付番号・欄の名前。値は返さない）。
   2. 保存した報告のすべての項目の符号が、訂正にもある。なければ 400 `report-item-missing`（行の番号は訂正の報告の最初の行・受付番号・欄 `itemCode`。欠けた符号は返さない）。
   3. 訂正の報告日が、その報告の今の改訂の報告日以後。前なら 400 `report-date-regressed`（古い報告が後から届いた疑い。黙って新しい値を古い値で置き換えない）【推測】。
4. 訂正を受ける報告ごとに、報告の勧告ロック（取り込みメモ 6.3 と同じ鍵）を**報告 ID の順に**取る。ロックの順は「医療機関の取り込みの勧告ロック → 受付の行（ID の順）→ 報告の勧告ロック（ID の順）→ 行 → 監査」。手の結び付け・取消（受付の行 → 報告のロック）、確認（報告のロック。6.5）と順が逆にならない。ロックの下で、2・3の比べを読み直して決め直す。
5. 訂正の行（`revision_no` = 今の最大＋1）を足し、項目ごとに：値の欄が今の版と同じなら何も足さない。違えば版を1つ上げた値の行（`correction_id` は訂正の行）。訂正で初めて現れた項目は版1の値の行（`correction_id` は訂正の行）。項目の順（`item_no`。5.3）は版1の番号を引き継ぎ、初めて現れた項目は最後に足す。変わった項目も新しい項目もない訂正（報告日だけが違う）も訂正の行として残す（「再報告」。確認の状態は変わらない）。
6. 照合（取り込みメモ 6.2）はやり直さない。結び付け・取消・`initial_outcome` は変わらない（3の1で識別が同じことを確かめたため）。照合できなかった報告の訂正も同じ形で入り、一覧（取り込みメモ 7.3）の印の要約は今の値から作る。
7. 件数：取り込みの行の `corrected_report_count` に数える。応答（取り込みメモ 7.2）に `correctedReportCount` を足す。
8. 監査：訂正ごとに `lab_report.corrected`（報告 ID、患者 ID（生きている結び付けがあれば）、訂正の改訂の番号）。

- 拒否の符号 `report-changed` は作らなくなる（訂正として受けるため）。拒否の記録の表（取り込みメモ 5.5）の `code` は書式の CHECK なので DB を変えない。画面の文（取り込みメモ 13節の `report-changed` の行）は、`report-identity-changed`・`report-item-missing`・`report-date-regressed` に同じ趣旨（どの受付番号か、このファイルのほかの結果も入っていない、検査会社に確かめる、緊急の結果は検査会社の連絡で扱う）で引き継ぐ。

### 6.5 確認する（`POST /api/lab-reports/{reportId}/reviews`。REQ-604 の2・6。共通の【患者の照合】）

本文：`requestId`、`patientId`（画面に出ている患者）、`linkNo`（画面が出した結び付けの番号）、`resultIds`（画面が出していた今の値の ID の一覧）。本文の知らない項目は 400。

1. 権限 `lab_result.confirm`（医師）。報告を読む（見えなければ 404）。報告の勧告ロックを取る。**以下はロックの下で読み直して確かめる。**
2. 冪等キー：同じ職員・同じ `requestId` の確認があれば、その行の報告・患者・結び付け・値の ID の集合を今回のパス・本文と比べ、すべて同じなら 200 で同じ結果、1つでも違えば 409 `request-id-reused`（何も書かない。前の確認の中身は返さない）。
3. 生きている結び付けがなければ 409 `lab-report-not-linked`。`linkNo` が生きている結び付けの番号でなければ 409 `lab-report-link-conflict`（並べた後に取消・結び付け直しがあった）。
4. 本文の `patientId` が生きている結び付けの患者でなければ **409 `lab-result-context-mismatch`**（拒否の記録と監査 denied。何も書かない）。3より後に照らすのは、結び付け直しの後の古い画面を「別の患者」でなく「結び付けが変わった」として返すため（どちらも何も書かない）。
5. `resultIds` の集合が、報告の今の値の ID の集合と同じでなければ 409 `lab-report-changed-since-view`（画面が出した後に訂正が届いた。医師が見ていない値を確認済みにしない）。
6. その結び付けで、今の値がすべて既に確認の項目に入っていれば 409 `already-reviewed`（別の医師が先に確認した、または二重送信の別の `requestId`。画面は読み直す）。
7. 確認の行と、今の値ごとの確認の項目の行を書く（前の確認で既に入っている値も、今回見たので入れる）。監査 `lab_report.reviewed`（報告 ID、患者 ID）。応答は 201、確認の ID・確認した医師・日時。

- 一覧から報告をまとめて確認する API は作らない（体験の設計 UI-5-9：確認はその結果を開いた表示からだけ）。
- 確認は取り消せない（追記だけ）。誤って確認したときは、M3-07 の対応で扱うか、14節の3。

### 6.6 未確認の一覧（REQ-604 の1・5・6）

医師 D の「自分の未確認の結果」（`scope=mine`）は、確認の状態（5.4）が「未確認」か「未確認（訂正あり）」の報告のうち、次のどちらかに当たるもの：

- 生きている結び付けの `reviewer_staff_id` が D
- 同じ生きている結び付けで、D が確認したことがある（訂正で未確認に戻った結果を、前に確認した医師の一覧に再び出す。REQ-604 の6）

「確認する医師によらない全部の未確認」（`scope=all`。3.3）は、医療機関の、生きている結び付けのある報告のうち、確認の状態が未確認・未確認（訂正あり）のもの、または取り込めていない訂正の印（6.10）のあるもの（確認済みでも出す）。医師なら誰でも見られる（HZ-527）。行ごとに確認する医師（表示の名前）と `reviewerActive`（その医師が今 `lab_result.confirm` を持ち、かつ今ログインできるか。`IStaffDirectory.GetStaffOperationStatesAsync` と `GetLoginStatesAsync` でまとめて引く。職種の変更で医師を外した職員、利用停止・無効の職員、資格情報がそろっていない職員（#84）が偽。数日の休みは表せない。3.3）を出す。

- 「使っていない医師が確認する結果」の数（`reviewerInactiveCount`）は、`scope=all` の行のうち `reviewerActive = false` の数。`scope=inactive-reviewer` は作らない（ほぼいつも空になる一覧を対策と見せないため）。
- `scope=all` の並びは、緊急の印 → `reviewerActive = false` → 取り込めていない訂正の印 → `pendingSince` の古い順。

行の中身（7.3）と並び：

- `pendingSince`：生きている結び付けの `linked_at` と、その結び付けの後に入った訂正のうち、値の版が増えたもの・訂正で項目が足されたもの（`added-by-correction`）の取り込みの日時の、遅いほう（足された項目だけの訂正でも、その訂正から数え直す）。取り込めていない訂正の印だけで一覧に出ている確認済みの報告は、印の元の拒否の日時（6.10）。`pendingDays` は DB の `now()` の日本の日付との差。
- 設定 `orders.lab_review.highlight_after_days` に値があり `pendingDays` がそれ以上なら `overdue = true`。値がなければ常に `false`（既定は目立たせない）。
- 並びは、検査会社の緊急の印（`P`・`HH`・`LL`）を含むものを先に、その中で `pendingSince` の古い順。【推測】：取り込みメモ 7.3 の照合できなかった一覧と同じ並べ方にし、画面ごとに並びが変わらないようにする。
- 件数（`totalCount`。上限で切った後も全体の数）と、緊急の印を含む件数（`urgentCount`）を先頭に出す。`scope=all` では `reviewerInactiveCount` と、取り込めていない訂正の印のある件数（`blockedCorrectionCount`）も出す。
- 行は報告ごとで、患者 ID・患者番号・氏名は、その報告の生きている結び付けの患者から引いて組み立てる（結び付けの行から患者 ID を取り、その ID で Patients の表示を引き、行の中でほかの報告の患者と組み替えない。HZ-010）。別の医療機関の報告・知らせは出ない（行単位のセキュリティと共通のフィルタ。HZ-011）。

### 6.7 結び付けの取消と確認（REQ-602 の4・6、REQ-604 の7）

- 取り込みメモ 6.4 の取消の手順は変えない。取消で、その結び付けの確認は数えなくなり（5.4）、未確認の一覧からも消える（取消した報告は前の患者の側に出ない。6.3）。
- 取消の知らせ：取り消した結び付けに確認が1つ以上あれば、その結び付けで確認した医師ごとに、自分の未確認の一覧の応答の `unlinkNotices` に出る（前の患者の患者 ID・患者番号・氏名、報告 ID、採取日、項目の名前の並び、確認した日時、取消の日時・職員・理由）。**M3-07 で相手を足す**（#536、`lab-result-followups.md` 6.7、ADR-0057）：取り消した結び付けを指す対応の指示を出した医師にも、確認していなくても出す。中身に `followUps[]`（その結び付けの指示ごとに、指示 ID・種類・状態・`contactedPatient`。値は出さない）を足す（確認した医師の知らせにも付ける）。既読にする（`POST /api/lab-reports/{reportId}/links/{linkNo}/unlink-notices/ack`、本文 `requestId`・`patientId`（取り消した結び付けの患者））まで出し続ける。【推測】：知らせを一定の日数で消すと、休みの医師が気づかないまま消える。
- **#1145 で相手をさらに足した**（取り込みメモ 6.4.1）：取り消した報告と同じ検体かもしれない**別の報告**が同じ患者に結び付いたまま残っていれば、その報告を確認した医師・対応を指示した医師にも出す。確認済みの報告は開き直されないので、報告の印だけでは届かないため。各知らせに `remaining[]`（残っている報告）、`basis`（どちらの報告の側の知らせか）、`nowLinkedToThisPatient`（取り消した報告が、今は同じ患者に結び付け直されている）を足す。結び付け直されても、既読にするまで知らせは消さない。出す条件、既読の 403 `not-reviewer` の条件（出す条件より緩い）、書き出しの取り込みの照らしは、取り込みメモ 6.4.1 の「知らせの相手を広げる決まり」の1か所に置く。
- **#1199 で相手に「同じ報告の、同じ患者への前の結び付けで確認・指示した医師」を足した**（取り込みメモ 6.4.1、`documents.md` 14節の4）：結び付け直した後、誰も確認しないうちにもう一度取り消しても、前に値を見た医師に知らせる。上の「確認した日時」（`reviewedAt`）は取り消した結び付けでの確認だけで、前の結び付けだけに関わった医師では null。
- **#1169 で既読の働きを足した**（`lab-result-followups.md` 6.6b）：残っている報告を確認した・対応を指示した医師の既読は、その報告への対応の「対応済み」の止めも外す。既読の口・条件・表は変えない。窓に、記録すると担当が対応済みにできるようになることを書く。この患者の検体でないときに案内する操作は、残っている報告の結び付けの取り消しだけで、指示の取り下げを代わりに案内しない（同 6.6b の5・13.17）。`remaining[]` に `concernsMe`・`toldPatient` を足す（同 6.6b の8）。
- 既読の手順：権限 `lab_result.confirm`。取消の行がなければ 404。本文の `patientId` が取り消した結び付けの患者でなければ 409 `lab-result-context-mismatch`（拒否の記録）。自分がその結び付けで確認しておらず、その結び付けに対応の指示も出していなければ 403 `not-reviewer`（後半の条件は M3-07 で足す。`lab-result-followups.md` 6.7。#1145・#1199 で広げた条件は、取り込みメモ 6.4.1）。既に既読なら 200（同じ `requestId` なら同じ結果、別の `requestId` でも二重に書かない）。監査 `lab_report.unlink_notice_acked`。
- 結び付け直した報告は、新しい結び付けの `reviewer_staff_id` の一覧に「未確認」で出る（REQ-602 の6）。前の結び付けで確認した医師の一覧には、新しい結び付けの確認の対象としては出ない（前の患者の側の確認を引き継がない）。

**記録の版を刷った医師にも出す**（#550 の D。正本は `documents.md` 7.4.4）：その結び付けが生きているときに、その報告を引用した記録の版を刷った医師を、相手に足した（残っている報告の側・前の結び付け・既読の口・件数・取り込みの照らしも同じ）。知らせごとに、なぜ自分に出ているかの `myInvolvement[]`（`reviewed-or-instructed`・`record-printed`）と、引用した版と写しの目的・日の `recordVersions[]` を返す。`remaining[]` の行には、`recordVersions[]` と、差し込んだ文書の `documentVersions[]` を足した。刷っただけの医師では `reviewedAt` は null、`reviewedByMe`・`concernsMe` は偽のまま。表は直接読まず、Records の口 `IRecordVersionLabUses` で受け取る。

知らせには、取り消した結び付けの値を差し込んだ文書の版（渡した古い版・取消した文書を含む）を `documentVersions[]` として添える（#550、`documents.md` 6.7）。口には、取り消した結び付けの ID のほかに報告・患者・取消の時刻を渡す（同じ患者へ結び付け直した値は、差し込んだときの結び付けの ID だけでは見つからないため）。口 `ILabResultDocumentUses` は Orders が定め、Documents が実装する。文書の中身は返さず、医師だけが読む一覧（確認待ちの `unlinkNotices[]`）に限り、管理栄養士・医事職員も読む対応の一覧には足さない。

版ごとに、紙が外に出たかを4つの項目で返す（#550 の C、`documents.md` 6.7）：渡すために刷ったか `handoutPrinted`、渡したか `handedOver` と最後の日 `lastHandedOverOn`、写しの目的ごとの `copies[]`（`purpose`・`lastPrintedOn`）。日付は日本の日付。渡すための印刷と写しは1つにまとめない（写しだけを院外に出した版を「外に出ていない」と読ませないため）。書いている途中の下書きでは偽・null・空。

### 6.8 過去の記録の時系列（REQ-302）

- Orders が `IPatientTimelineSource` を実装する `LabReportTimelineSource` を足す。項目の種類 `lab-report`、職種 `physician`（検査の指示の続きとして読む。`LabOrderTimelineSource` と同じ）。
- 1件＝その患者の生きている結び付けの報告1つ。時刻は採取日（日本の日付の 0:00）。行には報告 ID・結び付けの番号・採取日・報告日・検査会社の名前・項目の名前の並び・検査会社の印の要約（`hasUrgentFlag`・`hasAbnormalFlag`。取り込みメモ 7.3 と同じ）・`hasOutOfReference`（6.2 で `above`・`below` が1つ以上）・確認の状態・`correctionState`・`blockedCorrection`（6.10）。値そのものは出さない（時系列から結果の表 7.1 へ移って見る）。
- 読める職員は `record_history.read` を持つ職員（医師・看護師・管理栄養士）。ほかの職種には空を返す。`IncludeVoided` のときも、取り消した結び付けの報告は出さない（前の患者の側に結果を残さない。HZ-528）。

### 6.9 違った欄を求め直す（PR #655 の clinical 推奨2）

- 結び付けの行は `identity_differ` しか持たない（取り込みメモ 5.4）。読むときに、`LabResultMatching.Differences`（取り込みメモ 6.3 の6 の1か所の規則）を、報告の照合の材料・結び付けの `demographics_version` の版の照合の情報（Patients の版で引く読み。4節）・結び付けの指示の診療日に対して計算し直し、違った欄の名前の一覧（`differingFields`：`patientNumber`・`orderRef`・`birthDate`・`sex`・`kana`・`collectedOn`）を返す。書き出しの照らし直し（書き出しの 20.5 の (L)）と同じ計算で、値はどれも後から変わらない。
- 自動の結び付けは `differingFields` を空で返し、`method = 'auto'` と一緒に出す（自動は生年月日・性別だけを比べ、カナは比べていない。取り込みメモ 6.2 の注）。
- 患者の結果の表（7.1）の報告ごとの結び付け、報告の詳細（7.2）の結び付けの履歴、確認の前の表示に出す。医師が、手で・違いを理由つきで結び付けた結果を確認するときに、どの欄が違ったかを見られるようにする。

### 6.10 取り込めていない訂正の印と知らせ（PR #826 の臨床安全レビューの必須1。HZ-522）

1. **印 `blockedCorrection`**：報告に、拒んだ訂正の子の行（5.7）が1つ以上あり、そのうちどれかが次の両方に当たるとき、報告に印が付く（Orders の中の1つの照会 `LabReportBlockedCorrections` で決め、表・報告・一覧・時系列・後のチケットがこれを使う）。
   - その子の行の `content_sha256` が、その報告のどの改訂（改訂1と `lab_report_correction`）の要約値とも同じでない（その中身が後で入っていない）。
   - その子の行の拒否の日時より後に、その報告の改訂が取り込まれていない（検査会社が後で受けられる訂正を送り直し、それが入れば、その報告の今の中身は検査会社の新しい報告になる。3.2 の【推測】：訂正は報告全体の送り直し）。
   印は確認の状態（5.4）と別の項目で、確認済みの報告にも付く。印は値を変えない・隠さない。印の中身は、最も新しい当てはまる拒否の日時・理由（`reason`）・当てはまる拒否の数。値・氏名・届いた識別の欄の中身は出さない。
2. **印を出す場所**：7.1 の `reports[]` と各点（6.3）、7.2 の先頭（拒否の日時・理由の一覧。医事職員の読みにも出す）、7.3 の行（`scope=mine`・`scope=all`）、時系列の行（6.8）。結び付けのない報告（照合できなかった報告）は、取り込みメモ 7.3 の照合できなかった一覧の行と 7.7 に同じ印を出す（医事職員が見る）。
3. **医師への知らせ**：印のある報告に生きている結び付けがあれば、その結び付けの `reviewer_staff_id` と、その結び付けで確認したことのある医師ごとに、`scope=mine` の応答の `blockedCorrectionNotices[]` に出す（報告 ID、患者 ID・患者番号・氏名、採取日、検査会社の名前、拒否の日時、理由、確認の状態、前に自分が確認したか）。同じ報告で同じ `content_sha256` の子の行のどれかをその医師が既読にしていれば出さない（5.7）。確認済みの報告は「確認済み」のまま、`scope=mine` の未確認の行には戻さず、この知らせとして出す（確認の状態を変えると「確認済み」の意味が「今の値を見た」と「訂正の中身を見た」で揺れるため。知らせは確認と別に既読にする）。確認する医師が使っていない医師なら、`scope=all` の行（印つき）で見つける（6.6）。患者に結果を伝える対応の担当には、M3-07 が対応の指示ごとの印と確かめで届ける（`lab-result-followups.md` 6.6a。この知らせの相手は変えない）。
4. **既読**（`POST /api/lab-reports/{reportId}/blocked-corrections/{rejectionId}/ack`、本文 `requestId`・`patientId`）：権限 `lab_result.confirm`。報告を読む（見えなければ 404）。報告の勧告ロックを取り、ロックの下で確かめる。子の行がなければ 404。生きている結び付けがなければ 409 `lab-report-not-linked`。本文の `patientId` が生きている結び付けの患者でなければ 409 `lab-result-context-mismatch`（拒否の記録と監査 denied。何も書かない）。自分が確認する医師でも、その結び付けで確認した医師でもなければ 403 `not-reviewer`。既に既読（同じ中身のどれかを含む）なら 200（同じ `requestId` なら同じ結果、別の `requestId` でも二重に書かない）。冪等キーの使い回しは 409 `request-id-reused`。監査 `lab_report.blocked_correction_acked`。
5. **確認との関係**：印のある報告も確認できる（6.5 は変えない）。確認するのは今の値（前の改訂の値）で、印は確認で消えない。確認の窓に印を出す（13節）。【推測】：印のある報告の確認を拒むと、正しい値を入れる道がない間（14節の3）、その報告がずっと未確認の一覧に残り、ほかの未確認を埋もれさせる。医師が印を見たうえで今の値を確認したことを残すほうが、何を見たかが分かる。
6. **印が消えるのは** 1の条件が成り立たなくなったときだけ（検査会社が受けられる訂正を送り、それが取り込まれたとき）。職員が印を手で消す操作は作らない（14節の3。取消と入れ直しの道と一緒に設計する）。報告の結び付けを取り消すと、報告は前の患者の 7.1・7.3・時系列から消え（6.3・6.7）、印は照合できなかった一覧と 7.7 に残る。

## 7. API

権限：患者ごとの読み（7.1・7.2 の患者の結果）は `record_history.read`（医師・看護師・管理栄養士。REQ-701 の REQ-302 の行。表を変えない）。未確認の一覧・確認・既読は `lab_result.confirm`（医師。REQ-701 の REQ-604 の行）。報告の詳細（7.2）は今の `lab_result.import.view`（医事職員を含む照合のため）か `record_history.read` のどちらか（口の上で `RequireAnyOperation` で2つを受ける。管理栄養士は記録の時系列から 7.2 を開く。PR #874 のコードレビューの必須 M1）。ただし生きている結び付けのない報告（照合できなかった報告、結び付けを取り消した報告）は患者の記録ではないので、`lab_result.import.view` がないと 403（拒否の記録を残す）。本文の知らない項目は 400。書き込みの 409 は中身を返さない。患者ごとの読みは応答の先頭に `patientId` を置き、`IPatientAccessAudit.OpenAsync` を通す。

| API | 内容 |
| --- | --- |
| 7.1 `GET /api/patients/{patientId}/lab-results?from=&before=` | 患者の結果の表。先頭に `patientId`、`pendingCount`（この患者の未確認の報告の数。確認する医師によらない。X.参照のタブの件数）。`series[]`：系列の鍵（`sourceId`・`itemCode`・`unit`）、検査会社の名前、項目の名前、値の種類、`otherUnitSeries`、点の並び（6.3 の項目ごとの中身）。`reports[]`：報告 ID、採取日、報告日、検査会社、結び付け（番号・方法・`identityDiffer`・`differingFields`・指示 ID・確認する医師）、確認の状態、`correctionState`、`blockedCorrection`（6.10 の1。なければ null）、最後の確認（医師・日時）、検査会社の印の要約、`hasOutOfReference`、`followUps[]`（M3-07 で足す。生きている結び付けの対応の指示の要約：ID・種類・状態・訂正の印・取り込めていない訂正の印。確認済みで指示のない報告は空。`lab-result-followups.md` 6.9）。期間は採取日。目標値・換算値の項目はない |
| 7.2 `GET /api/lab-reports/{reportId}`（取り込みメモ 7.7 を広げる） | 先頭に `patientId`（今の生きている結び付けの患者。ないときは null。PR #826 の臨床安全レビューの推奨1。画面はこれを開いている患者と照らす。13節）。足すもの：`blockedCorrections[]`（6.10 の2。拒否の ID・日時・理由。医事職員の読みにも出す）、`orderedTests[]`（結び付けが指示を指すとき、その指示の検査の名前の一覧。HZ-526 の当座の手当て。15節）、検査会社（`sourceId`・`code`・`name`。PR #655 の qa 推奨1）、項目ごとの今の値（`resultId` を含む。O欄への引用（#535）の候補の `sourceId` と照らす）、改訂の一覧（番号・報告日・取り込みの日時）、項目ごとの版の履歴（`resultId`・版・値・単位・基準範囲・検査会社の印・`referenceComparison`・改訂の番号。項目と版の履歴は項目の順 `item_no`（5.3）で並べる）、確認の履歴（確認ごとに医師・日時・見た値の版・`byMe`（読んだ職員自身の確認か。画面の「あなたが先に確認済み」の文に使う。PR #874 の画面の確認の必須7）。取り消した結び付けの確認も、その結び付けの下に出す）、結び付けの履歴に `differingFields`、今の確認の状態。患者への `OpenAsync` は今のとおり履歴に出る患者ごと。取り込みの閲覧（`lab_result.import.view`）を持たない職員（`record_history.read` だけで読む管理栄養士など）には、結び付けの履歴を生きている結び付け1件だけに絞り、取り消した結び付け（前の患者の ID・取消の理由・違った欄・その結び付けでの確認）を返さず、前の患者への `OpenAsync`（閲覧の記録）も呼ばない（PR #874 のセキュリティのレビューの推奨 R5。生きている結び付けがなければ今のとおり 403）。**値を読めない職員（`record.history.read` を持たない医事職員）には、項目と版の履歴の並べと、確認の履歴の見た値の並びを返さず、`itemNames` と `valuesWithheld: true` を返す**（#1092。取り込みメモ 13.13 の A5） |
| 7.3 `GET /api/lab-reviews/pending?scope=mine\|all&limit=` | 未確認の一覧（6.6）。先頭に `totalCount`・`urgentCount`、`highlightAfterDays`（設定の値か null）と `highlightAfterDaysSource`（`stored`＝保存した値、`default`＝値なし（既定）、`failSafe`＝保存した値が読めず目立たせない側に倒した。5.6。issuecomment-7790073872）、`scope=all` では `reviewerInactiveCount`・`blockedCorrectionCount`。行：報告 ID、患者を見分ける組（下の「患者を見分ける組」）、項目の名前の並び、採取日、報告日、検査会社の名前、`hasOutOfReference`、検査会社の印の要約、確認の状態（未確認・未確認（訂正あり）、`scope=all` の印だけの行は確認済み）、`correctionState`、`blockedCorrection`、`pendingSince`・`pendingDays`・`overdue`、確認する医師と `reviewerActive`（`scope=all` のとき）、前に自分が確認したか。`scope=mine` には `unlinkNotices[]`（6.7。患者は前の患者。M3-07 で、取り消した結び付けに対応を指示した医師への知らせと、各知らせの `followUps[]` を足す。件数 7.4 の `unlinkNotices` もこの相手で数える）と `blockedCorrectionNotices[]`（6.10 の3。患者は今の結び付けの患者）を付け、どちらにも患者を見分ける組を置く。**患者を見分ける組**（`items[]`・`unlinkNotices[]`・`blockedCorrectionNotices[]` に共通。受付一覧 `GET /api/encounters`（visit-flow 7.1）の行と同じ名前・同じ形で、入れ子にせず行の中に平たく並べる）：`patientId`、`patientNumber`、`name`、`nameKana`、`birthDate`（`yyyy-MM-dd`）、`age`（サーバーが日本の日付で求めた満年齢。端末の時計で数えない）、`sex`（`male`・`female`・`other`・`unknown` の符号。表示の言葉は画面が決める）、`hasSameKana`、`hasActiveIdentityLink`（どれも `PatientBanner` から）。組み立て：(1) 行と2種類の知らせに出る患者 ID をまとめて `IPatientDirectory.GetBannersAsync` を1回呼び、患者 ID を鍵にして行の中でだけ組を作る（並び順で組み合わせない。HZ-010）。(2) 値は患者の今の版から取る（取消の知らせの前の患者も今の版。結び付けたときに比べた版は 7.2 の `differingFields`）。(3) 患者 ID に当たる `PatientBanner` がなければ、欠けた行や識別の欄が null の行を出さず、応答全体を失敗にする（受付一覧と同じ）。(4) ログと例外の文に患者の情報を出さない。`items[]` は `OpenAsync` を呼ばずに識別情報を返すので、`patients.md` 5節の「`OpenAsync` を呼ばずに識別情報を返してよい口」の表に行を足した（PR #835 のセキュリティのレビューの必須1。返す範囲・呼ばない理由・監査・`scope=all` が日を限らないことは、その行に書いた）。2種類の知らせは表の例外にせず、下の注のとおり出た患者ごとに `patient.viewed` を残す。（architect の答え：#534 の issuecomment-7749495265。PR #835 で書き換えた。ADR は要らない） |
| 7.4 `GET /api/lab-reviews/pending/count` | `{ mine, all, reviewerInactive, unlinkNotices, blockedCorrectionNotices }`（左の列の件数。体験の設計 3.3 の UI-4-4。読めないときは画面が「（件数を読み込めません）」） |
| 7.5 `POST /api/lab-reports/{reportId}/reviews` | 6.5。201 で確認の ID・医師・日時 |
| 7.6 `POST /api/lab-reports/{reportId}/links/{linkNo}/unlink-notices/ack` | 6.7 |
| 7.7 `POST /api/lab-result-imports`（取り込みメモ 7.2） | 応答の件数に `correctedReportCount` を足す。拒否の符号に `report-identity-changed`・`report-item-missing`・`report-date-regressed` を足し、`report-changed` をなくす（6.4）。拒んだときは拒んだ訂正の子の行（5.7）を書く。応答（400）は変えない |
| 7.8 `POST /api/lab-reports/{reportId}/blocked-corrections/{rejectionId}/ack` | 6.10 の4 |

- 7.3 は複数の患者を出すので、監査は `lab_reviews.pending_viewed`（件数と scope。`patients.md` 5節の表の行。患者ごとの `patient.viewed` は、行を開いたとき 7.1・7.2 で残す）。取消の知らせは前の患者の情報を出すので、`unlinkNotices` に出た患者ごとに `patient.viewed` を残す（lessons「設計メモ・調査」の閲覧の範囲）。`blockedCorrectionNotices` も同じく、出た患者ごとに `patient.viewed` を残す。
- 照合できなかった一覧（取り込みメモ 7.3）と報告の詳細（7.7）の行に `blockedCorrection` を足す（6.10 の2）。
- **#1145 で足した項目**（中身と返す条件は取り込みメモ 6.4.1）：7.1 の `reports[]` と各点・7.2 の生きている結び付け・7.3 の `items[]`・時系列の行（6.8）に真偽の `sameSpecimenUnlinked`（この報告と同じ検体かもしれない別の報告の、この患者との結び付けが取り消されている）。7.2 の結び付けに `previousUnlinks[]`・`sameSpecimenLinks[]`（`lab_result.import.view` を持つ職員だけ。管理栄養士の応答には項目ごと入れない）。7.3 の `unlinkNotices[]` に `remaining[]`・`basis`・`nowLinkedToThisPatient`。7.4 の `unlinkNotices` は、広げた相手で一覧と同じ読みから数える。監査は増えない（どれも、その読みが既に `OpenAsync` を通す患者の情報。7.3 の `items[]` に足すのは真偽だけで、識別の欄は増えない）。
- **#550 の D で足した項目**（6.7）：7.3 の `unlinkNotices[]` に `recordVersions[]`・`myInvolvement[]`、`unlinkNotices[].remaining[]` に `recordVersions[]`・`documentVersions[]`。7.4 の `unlinkNotices` も広げた相手で数える。監査は増えない。
- **#1169 で足す項目**（定義は `lab-result-followups.md` 6.6b の8）：7.3 の `unlinkNotices[].remaining[]` に真偽の `concernsMe`（読んでいる医師が、残っている報告の今の結び付けを確認したか、対応を指示した）と `toldPatient`（その結び付けの指示で、患者に伝えた記録がある）。監査は増えない（知らせの患者ごとの `patient.viewed` が既にある）。

## 8. 監査

| 符号 | いつ | 中身（患者の情報の文字は入れない） |
| --- | --- | --- |
| `lab_report.reviewed` | 6.5 | 報告 ID、患者 ID |
| `lab_report.corrected` | 6.4 の8 | 報告 ID、患者 ID（生きている結び付けがあれば）。改訂の番号と変わった項目の数は訂正の行にある |
| `lab_report.unlink_notice_acked` | 6.7 | 報告 ID、患者 ID |
| `lab_report.blocked_correction_acked` | 6.10 の4 | 報告 ID、患者 ID |
| `lab_reviews.pending_viewed` | 7.3 | 件数、scope |
| 拒否の記録（denied） | 6.5 の4・6.7・6.10 の4 の `lab-result-context-mismatch` | 操作、職員、対象の ID |
| 既存の `patient.viewed` | 7.1、7.2（今のとおり）、7.3 の `unlinkNotices`・`blockedCorrectionNotices` に出た患者 | 患者 ID |
| 既存の `lab_result.import_rejected` | 拒んだ取り込み（取り込みメモ 8節。変えない） | 拒んだ取り込みの行。拒んだ訂正の子の行（5.7）は、その行からたどる |

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 確認の画面を開いた後に訂正が届いた | 409 `lab-report-changed-since-view`。何も書かない。画面は読み直して新しい値と「訂正あり」を出す |
| 確認の画面を開いた後に結び付けが取り消された・結び直された | 409 `lab-report-not-linked`・`lab-report-link-conflict`。何も書かない |
| 画面の患者と結果の患者が違う（患者の切り替えの遅れ、古い画面） | 409 `lab-result-context-mismatch`。何も書かない。拒否の記録 |
| 2人の医師が同時に確認する | 報告の勧告ロックで並ぶ。後の人は 409 `already-reviewed` |
| 二重送信（同じ `requestId`） | 200 で同じ結果。確認の行は1つ |
| 同じ `requestId` で別の報告・別の患者・別の値の集合 | 409 `request-id-reused`。何も書かない |
| 医師でない職員が確認する・未確認の一覧を読む | 403。拒否の記録 |
| 訂正で識別の欄が変わった・項目が欠けた・報告日が戻った | 400 `report-identity-changed`・`report-item-missing`・`report-date-regressed`。ファイル全体を入れない（全部か無しか）。画面の文は 6.4 の最後。ファイルの中で既にある報告に当たる中身の違う報告は、すべて拒んだ訂正の子の行（5.7）に残る |
| 訂正を拒んだ後（片付けの道ができるまで。14節の3） | 何が残るか：(1) 報告の値は前の改訂のまま「今の値」で、医師の表・報告・確認の窓・時系列・M3-06 の引用の候補に出る。(2) 確認の状態は変わらない（確認済みなら確認済み）。(3) そのうえで、報告に `blockedCorrection` の印が付き、7.1・7.2・7.3・時系列に出る（6.10 の1・2）。確認する医師と前に確認した医師には、既読にするまで知らせが出る（6.10 の3）。(4) 印は、検査会社が受けられる訂正を送り直して取り込まれるまで消えない（6.10 の6）。(5) 正しい値を ZERO に入れる手段はない。医師は印を見て、検査会社に確かめた結果（電話・紙）をもとに判断し、記録には ZERO の外で確かめた値として書く。識別の欄が変わった訂正（検体の取り違えの疑い）で、前の患者の結果でないと確かめられたときは、職員が結び付けを理由つきで取り消せば（取り込みメモ 6.4）、前の患者の表・一覧・時系列から消える。取り消した報告を別の患者に結び付け直すと、前の改訂の値（誤りと分かっている値）が新しい患者に出るので、結び付け直さない（画面の文で促す。13節）。(6) 項目が欠けた訂正・報告日が戻った訂正は、検査会社が直したファイルを送るまで、何度届いても拒まれ、印が残る |
| 形式の壊れ・上限超えで、報告に分ける前に拒んだファイルに訂正が入っていた | 子の行は書けず、印は付かない（5.7）。医事職員には今のとおり拒否が出る（取り込みメモ 13節）。15節の残る危険 |
| 訂正と確認が同時に届く | 報告の勧告ロックで並ぶ。訂正が先なら確認が 409 `lab-report-changed-since-view`。確認が先なら、訂正で未確認（訂正あり）に戻る |
| 訂正と取消・結び付けが同時に届く | 受付の行 → 報告のロックの順で並ぶ（6.4 の4）。どちらが先でも、訂正は結び付けを変えない |
| 確認する医師が退職・休み | `scope=all` の一覧に出て、ほかの医師が確認できる（3.3）。職種の変更で医師を外した職員と、利用停止・無効にした職員（#84）の結果は `reviewerActive = false` で先に並び、件数（`reviewerInactive`）が左の列に出る。職種も外さず、停止も無効化もしていない退職者と、数日の休みは見分けられず、`scope=all` の古い順と日数（`pendingDays`、設定があれば `overdue`）でしか見つからない。設定の既定は値なしで、ほかの医師が `scope=all` を開かなければ見つからない（15節の残る危険） |
| 確認済みにした報告と同じ検体かもしれない別の報告の結び付けが取り消された（#1145） | 確認の状態は変えない。確認した医師に取消の知らせが出て（6.7）、報告・表・一覧・時系列に印が付く。医師が確かめ、この患者の検体でなければ、この報告の結び付けを取り消す |
| 上の知らせを医師が開く前に、取り消された別の報告が同じ患者に結び付け直された（#1145） | 知らせは消えない。「その後、この患者に結び付け直されています」を添えて、既読にするまで残る（取り込みメモ 6.4.1） |
| 確認の窓を開いた後に、同じ検体かもしれない別の報告の結び付けが取り消された（#1145） | 確認は通る（409 にしない）。確認した医師に取消の知らせが出る（取り込みメモ 6.4.1 の案 E） |
| 確認した医師が退職した後に結び付けが取り消された | 知らせはその医師の一覧に残るが、読まれない。14節の4（残る危険） |
| 設定の日数が範囲の外 | 設定モジュールが境界で 400（`tenant-settings.md`） |

## 10. どう確かめるか

### 10.1 自動の試験（名前に `LV-xx` と受入条件を入れる）

| 番号 | 確かめること |
| --- | --- |
| LV-1 | 系列：同じ検査会社・同じ符号で単位が `%` と `mmol/mol` の値が別の系列になり、両方に `otherUnitSeries` が付く。単位が空の値は別の系列。別の検査会社の同じ符号は別の系列。項目の名前が変わっても同じ系列（REQ-603 の1） |
| LV-2 | 基準範囲との比べ：下限・上限の両方・片方・なし、値＝下限・＝上限（`within`）、下限−0.000001（`below`）、文字の値（`not-compared`）、`7.40` と `7.4` の比べ（数で比べる）。検査会社の印 `H` と比べの `within` が食い違っても両方そのまま返る（REQ-603 の3・6） |
| LV-3 | CASE-01-S3・F-15：応答（7.1・7.2・7.3）の項目の名前の一覧を固定し、目標値・換算値・前回との差の項目がないこと。設定の定義に、検査の値と比べる閾値のキーがないこと。P1 の HbA1c 7.4 % が、医師の目標（架空の 7.0 %）を設定しても印を変えないこと（設定がそもそも受け付けない） |
| LV-4 | 確認：医師が確認すると確認の行と今の値ごとの項目の行ができ、確認した医師・日時が返り、未確認の一覧と `pendingCount` から消え、値の行が変わらない（REQ-604 の2・4、CASE-01-R4 の前半）。看護師・管理栄養士・医事職員は 403 |
| LV-5 | 訂正で未確認に戻る：確認済みの報告の1項目だけを訂正したファイルを取り込むと、その項目が版2になり、報告が「未確認（訂正あり）」になり、指示した医師と前に確認した医師（指示した医師でない医師を含む）の一覧に出る。前の確認（医師・日時・見た版1の値）は 7.2 の履歴に残る。訂正の値を確認すると確認済みに戻り「訂正あり」の印は残る（REQ-604 の6、REQ-603 の5） |
| LV-6 | 訂正の受け方：変わらない項目は版が増えない。訂正で足された項目は版1で `added-by-correction`。報告日だけが違う再報告は訂正の行だけができ、確認の状態が変わらない。前の改訂と同じ中身の送り直し（改訂1の中身を、改訂2の後に）は「既に取り込み済みの報告」で、今の値が古い値に戻らない。識別の欄（3〜9のそれぞれ）が違う・項目が欠けた・報告日が戻った訂正は、それぞれの符号でファイル全体が拒まれ、同じファイルの新しい報告も入らない（全部か無しか） |
| LV-7 | 確認と訂正の競合：確認の画面が出した `resultIds` の後に訂正が入ると 409 `lab-report-changed-since-view` で何も書かれない。並べて同時に送ると、どちらの順でも「医師が見ていない値に確認の項目がある」状態ができない |
| LV-8 | 共通の【患者の照合】：別の患者の `patientId` で確認すると 409 `lab-result-context-mismatch`、何も書かれず拒否の記録が残る。DB の試験で、結び付けと違う患者・違う報告の確認の行、別の報告の値を指す確認の項目の行、取り消した結び付けへの確認の行を直接 INSERT すると、外部キーとトリガーが拒む |
| LV-9 | 取消と結び付け直し（REQ-602 の4・6、REQ-604 の7）：確認済みの報告の結び付けを取り消すと、前の患者の 7.1・時系列・未確認の一覧から消え、確認した医師の `unlinkNotices` に出て、既読にするまで残る。確認していない医師は既読にできない（403。M3-07 の後は、その結び付けに対応を指示した医師も知らせを受けて既読にできる。`lab-result-followups.md` の LF-7 が確かめる）。別の患者に結び付け直すと、新しい確認する医師の一覧に「未確認」で出て、前の確認は数えられない |
| LV-10 | 一覧：`scope=mine` に、確認する医師が自分の報告と、前に自分が確認して訂正で戻った報告だけが出る。`scope=all` に、確認する医師によらず医療機関の未確認のすべてが出て、ほかの医師が開いて確認できる（HZ-527）。「使っていない医師」は、試験で医師Bの職種を職種の変更の API（`access.staff_role_change` を書く既存の口）で医師から管理者に変えて作り、医師Bが確認する報告が `scope=all` で `reviewerActive = false` になって先に並び、`reviewerInactiveCount`・7.4 の `reviewerInactive` に数えられ、医師Aが確認できることを確かめる。職種を変えていない医師の報告は `reviewerActive = true`。利用停止・無効にした医師も偽になることは、#84 の `Issue84StoppedReviewerTests.SA7_LV10_…` が確かめる。`totalCount`・`urgentCount` が上限を超えても正しい。並びが緊急の印 → `pendingSince` の古い順（`scope=all` は 6.6 の順） |
| LV-11 | いつから残っているか：`pendingSince` が結び付けの日時、訂正の後は訂正の取り込みの日時（値の版が増えた訂正と、項目が足されただけの訂正の両方。足されただけの訂正で数え直すこと）。設定なしで `overdue` はいつも偽。設定 7 で、7日目から真（境界）。日付は DB の `now()` の日本の日付で、走らせる時刻帯で変わらない（REQ-604 の5） |
| LV-12 | 冪等キー（取り込みメモ LR-18 の形）：確認の二重送信（同時を含む）で確認の行は1つで 200。同じ `requestId` で別の報告・別の患者・別の `resultIds` は 409 `request-id-reused` で何も書かない。既読も同じ |
| LV-13 | 時系列（REQ-302）：生きている結び付けの報告が `lab-report` として出て、取り消した結び付けの報告は `IncludeVoided` でも出ない。管理栄養士は読め、医事職員には空 |
| LV-14 | 違った欄（6.9）：理由つきで手で結び付けた報告（番号だけ違う、カナだけ違う、採取日が指示の前）の 7.1・7.2 に、その欄の名前だけが `differingFields` に出る。自動の結び付けは空。結び付けの後に患者の基本情報を直しても、結び付けの版で計算するので変わらない |
| LV-15 | 版の続き方：DB の試験で、版を飛ばした値の行・`correction_id` のない版2・同じ訂正で同じ項目に2つの版・番号を飛ばした訂正の行を直接 INSERT すると拒まれる |
| LV-16 | 順番を変えても成り立つ（`design-and-verification.md` 3.5。種を固定）：取り込み（新しい報告・訂正・送り直し・拒まれる訂正）、手の結び付け、取消、確認、既読を乱数で並べ、操作ごとに「確認済みの報告では、今の値がすべて生きている結び付けの確認の項目にある」「確認の患者＝結び付けの患者」「値の版は欠けずに続く」「取り消した結び付けの報告は患者の 7.1 に出ない」を確かめる |
| LV-17 | CASE-01 の場面4：P1 を開いた X.参照の読み（7.1）に D-84・D-56・D-27 の HbA1c（7.5・7.6・7.4 %）が1つの系列で並び、P1' の 8.3 % が出ない。医師Aが D-27 の報告を確認すると、医師Aと日時が残る |
| LV-18 | 拒んだ訂正の印と知らせ（6.10。HZ-522、15節の (a)）：医師Aが確認済みにした P1 の報告に、(i) 識別の欄（患者番号）を変えた訂正、(ii) 1項目を欠いた訂正を、それぞれ取り込むと拒まれ、拒んだ訂正の子の行が理由つきでできる。そのあと、P1 の 7.1 の報告と各点・7.2 の先頭・時系列の行に `blockedCorrection` が出て、値は前の改訂のまま、確認の状態は「確認済み」のまま。医師Aの `scope=mine` の `blockedCorrectionNotices` に出て、`scope=all` に印つきで出る（確認済みでも）。医師Aが既読にすると知らせは消えるが印は残る。同じ中身の拒否がもう一度届いても医師Aにはもう一度出ず、中身の違う拒否は出る。同じファイルにある別の報告の受けられる訂正は `blocked-by-other` で子の行に残り、その報告にも印が付く。そのファイルを直したもの（受けられる訂正だけ）を取り込むと、その報告の印が消える。結び付けのない報告では、照合できなかった一覧（取り込みメモ 7.3）に印が出る。既読の冪等キーと `patientId` の照合（409 `lab-result-context-mismatch`、何も書かない）、確認していない医師の既読（403）も確かめる |
| LV-19 | 一覧の患者の組と医療機関の分け（HZ-010・HZ-011。PR #826 の臨床安全レビューの推奨2）：P1・P2 の報告が並ぶ 7.3（`scope=mine`・`scope=all`）・`unlinkNotices`・`blockedCorrectionNotices` で、各行の患者 ID と患者番号・氏名が同じ患者の組で、報告 ID と患者の組が結び付けの組と同じ。別の医療機関に同じ受付番号・同じ医師の名前の報告と知らせを作っても、7.1〜7.4・7.8 に出ず、既読・確認は 404（`TenantIsolation` の場合に足す）。7.2 の先頭の `patientId` が今の生きている結び付けの患者で、取り消した後は null |
| LV-20 | 値の表示の桁（HZ-529。6.3）：`7.40`・`-0.5`・`0.123456`・`<0.5` の値が、7.1・7.2・7.3 の応答の `valueText` に届いた文字のまま出て、`7.40` の点の数が `7.4` で比べられる。画面の試験で、表と確認の窓に `7.40` がそのまま出て、`<0.5` はグラフに点がない |
| LV-21 | 指示の検査の名前（HZ-526 の当座の手当て。15節）：HbA1c と空腹時血糖の指示に HbA1c だけの報告が結び付いたとき、7.2 の `orderedTests` に2つの検査の名前が、項目に HbA1c だけが出る。指示のない結び付けでは `orderedTests` が空 |
| LV-22 | 一覧と知らせの患者を見分ける組（7.3。HZ-010、LS-7。architect の答え #534 の issuecomment-7749495265）：同じ読みで生年月日の違う P1・P1' の未確認の報告を並べ、各行の `nameKana`・`birthDate`・`age`・`sex` がその行の `patientId` の患者の今の値と一致し、`hasSameKana` が真。`unlinkNotices`・`blockedCorrectionNotices` の患者の組も同じ。患者 ID に当たる患者の表示がない不整合では応答全体が失敗し、欠けた行が出ない |
| LV-23 | 画面の約束（13節。画面の自動の試験。名前に LS の番号を入れる。PR #835 の臨床安全レビューの推奨5）：(LS-1) `patientId` が開いている患者と違う 7.1・7.2 の応答を出さない。(LS-2) 患者を切り替えた後・タブを開き直した後に届いた前の 7.1・7.2 の応答を捨てる。(LS-3) 確認の要求の `linkNo`・`resultIds` が窓に出した 7.2 の応答の値と同じ。(LS-4) LP から開くときに患者を開く口（`patients-ui.md` 2.2）を通る。(LS-7) LP の行と知らせの患者の組を組み替えない。あわせて、LX のタブを開いたときに開く報告が 13.3 の決め方どおりであること（緊急の印のない採取日の古い報告と、緊急の印のある新しい報告が未確認のときは新しいほう。緊急の印がなく、採取日の古い報告に後から訂正が入ったときは採取日の古いほう。未確認がなければ採取日のいちばん新しい報告）、取り込めていない訂正の印が 13.14 の4の全部の場所に文字で出ること、取消の知らせの［確かめたと記録する］が確かめの窓を出し、最初のフォーカスが［やめる］であること（13.7） |

同じ検体かもしれない別の報告の取消の印と知らせ（#1145）の試験は、取り込みメモ 10.1 の LR-26〜LR-34 に置く（取消の側と読む側で同じ組を確かめるため、1つの表にまとめる）。

わざと壊して試験が落ちるかを見る（主な防御を作るので行う）：6.5 の5（値の集合の比べ）を外す、確認の状態の照会で「生きている結び付け」の条件を外す、6.4 の3の1（識別の欄の比べ）を外す、6.4 の2で「どれか」を「最新」にする、確認の項目の行の `(result_id, report_id)` の外部キーを外す、`LabReportBlockedCorrections` の1つ目の条件（中身が後で入っていない）を外す、6.4 の3で最初の違反で止める（子の行を全部書かない）、の7つで、それぞれ LV-7・LV-9・LV-6・LV-6・LV-8・LV-18・LV-18 が落ちることを、実装の PR の「確かめたこと」に書く。

### 10.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- `scripts/dev-app.sh` で起動し、医事職員で架空のファイルを取り込み、医師Aで 7.3 → 7.1 → 7.5 を `curl` で通し、DB の確認の行を見る。
- 1項目を訂正したファイルを取り込み、7.3 に「未確認（訂正あり）」で戻ること、7.2 に前の値と前の確認が残ることを見る。識別の欄を変えた訂正が拒まれ、値・結び付け・確認の行の数が変わらず、拒んだ訂正の子の行が1つ増えることを見る。そのあと医師Aの 7.1・7.3 に `blockedCorrection` と `blockedCorrectionNotices` が出て、既読で知らせが消え、印が残ることを見る。
- 医師Bの職種を医師から外し、医師Bが確認する報告が `scope=all` で `reviewerActive = false` になることを見る。
- 確認済みの報告の結び付けを取り消し、医師Aの 7.3 に `unlinkNotices` が出て、既読で消えることを見る。
- 画面ができた後（13節）は、ブラウザで K-03（診察画面から3手で確認済みにする）を通す。

## 11. 後のチケットとの約束（作り直しなしに足せること）

| 後のもの | この設計メモが約束する形 |
| --- | --- |
| O欄への引用（M3-06） | 引用の候補は 6.3 の `CurrentPatientLabValues` だけ（生きている結び付けの今の値）。引用は値 ID（版の行）と結び付け ID を持つ。引用した後に訂正が入ったら、引用した値は古い版を指したまま記録に残る（記録は追記だけ）。M3-06 の設計で、引用の印に「この値は訂正された」を出すか（引用の値 ID の版より大きい版があるかで決まる）、書き手に知らせるかを、結び付けの取消（取り込みメモ 11節）と一緒に決める。Records が定める読みの口の型は M3-06 で決める。引用の候補には `blockedCorrection`（6.10）も渡し、取り込めていない訂正のある値を引用するときに書き手に見えるようにする（出し方は M3-06 で決める）。**M3-06（#535）で作った**：口は `IQuotableLabValues`（`record-quotations.md` 4.2）、訂正・取消・取り込めていない訂正の印は同 6.5・14.7、書き手への知らせは作らず本番前の後続チケット（同 15節の1） |
| 結果への対応（M3-07） | （#536 で設計した：`lab-result-followups.md`、ADR-0057。取消の知らせ（6.7）の相手に、取り消した結び付けに対応を指示した医師を足し、既読の 403 の条件を広げる。同メモ 6.7）対応は結び付けの行を `(tenant_id, link_id, patient_id)` で指し（取り込みメモ 11節）、加えて「どの確認に基づくか」を `(tenant_id, review_id, link_id, patient_id)` で指せる（5.4 の一意）。「結果が訂正された」の印は、対応が指す確認の項目の版より大きい版が同じ報告にあるかで決まる（REQ-604 の6 の後半。結び付けが生きている指示だけ。取り消した結び付けの指示には、結び付け直した先の訂正を出さない。同メモ 6.6）。取消の知らせ（6.7）に対応の担当と対応を指示した医師を足すときは、知らせを「取消の行＋知らせる相手の決まり＋既読の行」の形のまま、相手の決まりを足す（`lab_result_unlink_ack` の主キーは職員ごとなので、表を変えずに使える） |
| 確認の引継ぎ（REQ-604 の3） | 確認する医師の付け替えは、結び付けを `(tenant_id, link_id, patient_id)` で指す別の追記だけの表（新しい確認する医師、理由、職員、日時）に持つ。今の確認する医師は「付け替えの最後の行、なければ結び付けの `reviewer_staff_id`」と読み、6.6 の `scope=mine` の条件と `scope=all` の確認する医師・`reviewerActive` の `reviewer_staff_id` をこの読みに置き換える。休みを表すなら、このチケットか職員の管理の要求で職員の状態として決め、`reviewerActive` の読みに足す（3.3）。確認の表は変えない |
| 職員の無効化（#84） | `reviewerActive` は `IStaffDirectory.GetStaffOperationStatesAsync` を通して読むので、#84 の実装Aで利用停止・無効の職員が偽になり、Orders は変えずに働く。実装Eで、今ログインできない職員も偽にした（3.3）。LV-10 の利用停止・無効の場合は `Issue84StoppedReviewerTests` に足した |
| 拒んだ訂正の片付け（14節の3） | 印（6.10）は拒んだ訂正の子の行（5.7）から読むので、片付け（報告の取消と入れ直し、または印を理由つきで閉じる）は、子の行を指す追記の行を足し、6.10 の1の条件に「片付けの行がない」を足す形で入る。子の行と既読の表は変えない |
| 紙の結果（REQ-601 の4） | 紙の結果の値も `lab_result` の行で、確認・訂正（紙の再入力）・系列は同じ規則。系列の鍵の検査会社は、紙の結果の出どころを `lab_result_source` に登録して持つか、紙の結果の設計で決める |
| 検査会社をまたぐ項目の対応（JLAC10。#64） | 系列の鍵に「ZERO の項目の符号」を足し、対応表がある項目は検査会社をまたいでつなぐ。単位の違う値を同じ列に混ぜない規則は変えない（鍵に単位を残す） |
| 不等号つきの値（取り込みメモ 14節の3） | 今は文字の値で、グラフに出ず、比べは `not-compared`。数として扱うときは、値の種類を足し（例 `bounded`）、比べの規則（6.2）を1か所で足す |
| 書き出し | 12節 |
| FHIR | 確認は Observation の外の情報。訂正は Observation の `status = corrected` と前の版の参照に境界で変換する（ADR-0003） |

## 12. 書き出し（書き出しの 20.2 の A）と、PR #766 の申し送り

#733 は取り込み済み（書き出しの 20.6 で形の版16）。このチケットの実装の PR は、同じ PR で次を行う（書き出しの 20.2 の「#733 の後に検査の表・列を足す PR」の決まり）：

- 新しい表（`lab_report_correction`・`lab_result_review`・`lab_result_review_item`・`lab_result_unlink_ack`・`lab_result_import_rejection_report`・`lab_result_blocked_correction_ack`）と足した列（`lab_result.correction_id`、`lab_result_import.corrected_report_count`）を、書き出しの 4.2 の表・20.4 の項目の種類・20.5 の取り込みの確かめに足し、形の版を1つ上げる。古い版の書き出しは、訂正・確認・既読を0件として読み、`corrected_report_count` を0とする（足すだけの変更。5.4 の版の決まり）。
- 取り込みの確かめに足すもの（規則の符号は実装の PR で決める）：訂正の番号の続き方と、訂正の値の `import_id` が訂正の `import_id` と同じ（(R)）。訂正の報告の識別の欄は、元の DB で報告の行に1つしかないので照らす相手がない（6.4 の3の1は取り込みのときにだけ効く）。確認の時刻が結び付けの時刻以後で、取り消した結び付けなら取消の時刻以前。確認の項目が、確認の時刻にその項目の今の版だった（確認の時刻より前に入った版のうち最大）。確認した職員が、その時点で `lab_result.confirm` を持つ（時点の職種）。既読の職員が、その結び付けで確認した職員。確認の行の `item_count` が項目の行の数と同じ。拒んだ訂正の子の行の報告が、同じ医療機関の報告で、子の行の `content_sha256` が32バイト。取り込めていない訂正の既読の職員が、既読の結び付けの確認する医師か、その結び付けで確認した職員。古い版の書き出しは、拒んだ訂正の子の行と既読を0件として読む（印は付かない。古い書き出しには、どの報告の訂正を拒んだかの情報がないため）。
- 書き出しの 20.5 の (R) の「値の版は1から欠けずに続く」は、版2以降が入っても書き直さずに使う（20.2 で決めたとおり）。
- 項目の順（5.3 の `item_no`）を、同じ形の版18の値の行の項目 `itemNo` として書き出す。取り込みの確かめ：項目がない行は共通の `field.missing`、1より小さい番号は `value.invalid`、同じ報告の版1の番号の重なりは `value.duplicate`、版2以降の番号が同じ報告・同じ項目の版1と違うものは `orders.lab_result_item_no_mismatch`。版17以前の書き出しは、報告ごとに項目の符号の順（序数の比べ）で1から振る（移行で既存の行を埋めた決まりと同じ）。
- 設定の2つの表（5.6。issuecomment-7790073872 の案A。介護連携の設定と同じ扱い）：`orders.setting_change` を項目の種類 `orders.setting_change`（`orders/setting_change.ndjson`。項目 `id`・`key`・`revision`・`oldValue`・`value`・`reason`・`changedAt`・`changedBy`。鍵と `revision` の順）として同じ形の版で書き出す。`orders.setting` は書き出さず、取り込みのときに鍵ごとの最大の `revision` の行から作り直す。取り込みの確かめ：知らない鍵と読めない値は `orders.setting_invalid`、鍵ごとの `revision` が1から欠けずに続かない・`oldValue` が前の行の `value` と合わないものは `orders.setting_history_inconsistent`、変更した職員がその時点で `settings.update` を持たないものは職員の規則で拒む。古い版の書き出しは、変更の履歴を0件（値なし）として読む。
- PR #766 の推奨（チケット #534 のコメント）：(1) 検査会社の符号の重なりを `id` の `value.duplicate` でなく `code` の違反として報告し、セットの名前の重なり（`ak_lab_set_name`）を DB の制約任せにせず `name` の `value.duplicate` にする（`OrdersPortability.Lab.cs`）。(2) 拒んだ取り込みの記録（`orders/lab_result_import_rejection.ndjson`）の `code`・`fieldName`・`accessionNo` を細工する試験を足し、取り込みの出力に値が出ないことを縛る。

## 13. 画面と操作の流れ

画面設計担当（`ux-designer`）が #534 で足した節。見本は `design/mocks/lab-exam.html`（X.参照「検査結果」）、`lab-confirm.html`（確認済みにする確かめの窓）、`lab-results.html`（検査結果の画面）、`lab-pending.html`・`lab-notices.html`（未確認の結果の一覧と知らせ）、`lab-notice-confirm.html`（結び付けの取消の知らせを記録する確かめの窓）。見た目の値は `design/mocks/visual/tokens.css` から読み（`design/mocks/lab.css`）、1366×768 と 1920×1080 で撮って確かめた（13.14）。下の「設計の前に決まっていたこと」は、構造の設計（architect）がこの節に求めたもので、満たす場所は 13.15 に一覧にした。

### 13.1 体験の設計のどこに当たるか・誰がどこで使うか

| 画面（記号） | 体験の設計の場所 | 使う人と場面 | 回数の見込み【推測】 |
| --- | --- | --- | --- |
| X.参照「検査結果」（LX） | 5.2 の X.参照「検査結果」のタブ。K-03。F-医師-2 | 医師が診察室で、患者と話しながら（CASE-01 の場面4）。キーボード中心（P-04） | 再診の多くで1回（結果のある再診） |
| 検査結果の画面（LR） | 3.2 の「開いている患者」の組の「検査結果」。3.4 の「未確認の結果の一覧 → 患者を開く → 検査結果」 | 医師：一覧から届いた結果を確かめる（F-医師-6）。看護師：結果の連絡の前に値を見る（F-看護-3 の前段）。管理栄養士：指導の前に HbA1c・体重以外の検査の経過を見る（F-栄養-2） | 医師は1日に数回、看護師・管理栄養士は患者ごとに随時 |
| 未確認の結果の一覧（LP）と知らせ | 3.2 の業務の組「未確認の結果の一覧」。F-医師-6。3.3 の件数 | 医師が外来の合間・終わりに、患者を開かずに | 1日に数回 |
| 確認済みにする確かめの窓（LC） | UI-5-1・5-9。K-03 の3手目 | 医師（LX・LR から） | 報告ごとに1回 |
| 版と確認の履歴の窓（LH） | ― | 医師・看護師・管理栄養士（訂正の前の値・前の確認を見る） | 訂正のあった報告で |

- **管理栄養士の入口**（設計メモの最後の項の問い）：体験の設計 3.2 の表は検査結果の画面を「医師・看護師」としていたが、REQ-603 と `record_history.read` は管理栄養士も読む。入口は「開いている患者」の組の［検査結果］（LR）とし、同じ画面を職種で出し分けない（［確認済みにする］と確認の操作だけを `lab_result.confirm` で出す）。栄養指導の画面（N。M3-09）からは、この画面を開くボタンを置く（N の画面の設計で置き場を決める）。体験の設計 3.2 の表は、この PR で「医師・看護師・管理栄養士」に直す。
- 医事職員は LX・LR・LP を使わない（7節の権限。左の列に出さない）。照合のための報告の詳細と、取り込みの画面の文は 13.12。

### 13.2 画面と移り方

```
［業務の組］未確認の結果（LP）──行を選ぶ ─▶ 選んだ行の帯［結果を開く］(Enter)─▶ 患者を開く（patients-ui 2.2 の口）─▶ LR（その報告を開いた状態）
            └［知らせ］─▶ 知らせの並び ─［結果を開く］（取り込めていない訂正だけ）─▶ 患者を開く ─▶ LR
                                       └［確かめたと記録する］（画面を移らない）
［開いている患者の組］検査結果（LR）── 列の見出し（採取日）を選ぶ ─▶ 右の面にその報告 ─［確認済みにする］─▶ LC ─▶ LR に戻る
診察画面 X ── X.参照［検査結果（未確認 N）］─▶ LX（先に確かめる報告を開いた状態）─［確認済みにする］─▶ LC ─▶ LX に戻る（画面を移らない。体験の設計 3.4）
過去の記録 H の時系列の「検査結果」の行 ─［検査結果の画面で開く］─▶ LR（その報告を開いた状態。同じ患者なので患者は開き直さない）
報告（LX・LR）─［版と確認の履歴を開く］─▶ LH（窓。読むだけ）
```

- LP から結果を開くとき、開いている患者が別の患者なら、`patients-ui.md` 2.2 の口のとおり切り替える（UI-3-6 の知らせ、保存していない入力があれば UI-3-8 の確かめ、前の患者の画面を閉じる）。診察中の医師が LP から別の患者の結果を開くと、診察画面を離れることになるので、LP の選んだ行の帯の説明の文に「患者を開き、検査結果の画面でこの報告を開きます」と書く（見本 `lab-pending.html`）。
- LX から LR へ移るボタンは置かない。診察中に画面を移ると書きかけの SOAP が見えなくなる（体験の設計 3.4）。LX の「項目ごと」（13.3）で経過を見る。

### 13.3 X.参照「検査結果」（LX）

見本：`design/mocks/lab-exam.html`（1366×768）。体験の設計 5.2 の器のまま。参照の面の幅（1366 で約 38%、1920 で約 30%）に収める。

```
1366×768 の参照の面（約 445×540）
+---------------------------------------------+
| [本日と前回][前回まで][検査結果（未確認 1）][病名・既往歴]   ← タブの名前に件数と「未確認」（UI-4-4）
+---------------------------------------------+
| 見方［報告ごと｜項目ごと］   10:08 時点 [読み直す] |
| 取り込めていない訂正あり 1件（10/17）   ← あるときだけ  |
| 報告の並び（採取日の新しい順。3行の高さで区画の中をスクロール） |
|  選択中 2026/11/14  未確認    基準範囲外あり       |
|         2026/10/17  確認済み  基準範囲外あり       |
| ┌ 開いた報告（見出しは区画の上に留める）──────┐ |
| │ 検査結果 前回（採取 2026/11/14） 未確認        │ |
| │ [確認済みにする]                                │ |
| │ 届いた日 2026/11/16 架空検査センター 受付番号 … │ |
| │ HbA1c（NGSP）                         7.4 %     │ |
| │ 基準範囲 4.6〜6.2 [基準範囲より上] 検査会社の印：H │ |
| │ これまで：7.6 %（10/17。取り込めていない訂正あり）│ |
| │           7.5 %（09/19。訂正あり）               │ |
| │ …（項目の並び）                                │ |
| │ 指示した検査・結び付け・確認する医師・確認の履歴  │ |
| └────────────────────────────┘ |
+---------------------------------------------+
```

**優先順位**（上が先。1366×768 でスクロールせずに見えるもの＝ 1〜4。13.13 の V-08）：

1. タブの名前の未確認の件数（V-04 のまま）。
2. 開いた報告の見出し：採取日と「本日」か「前回」か（体験の設計 5.2 の参照の面の決まりの1。採取日が今日なら「本日（採取 12/12）」）、確認の状態、取り込めていない訂正の印、［確認済みにする］。
3. 報告の並び（どの報告を開いているか。「選択中」の文字）。
4. 先頭の2項目の値と印。
5. 残りの項目、指示した検査、結び付け、確認の履歴。

**タブを開いたときに開く報告**：未確認の報告（未確認・未確認（訂正あり））があれば、そのうち、検査会社の緊急の印（`P`・`HH`・`LL`。7.1 の検査会社の印の要約）を含むもの → 採取日の古い順 → 同じ採取日なら報告日の古い順、の先頭。なければ採取日がいちばん新しい報告。決め方に使う値は、どれも LX が読む 7.1 の `reports[]` にある（確認の状態・検査会社の印の要約・採取日・報告日）。

- LP の並び（緊急の印 → `pendingSince` の古い順。6.6）とは、緊急の印の後が違う（PR #835 のコードのレビューの必須1）。`pendingSince` は結び付けの日時と訂正の取り込みの日時から求める値で、7.1 にない。7.1 に足さない理由：LP は患者をまたいで「どれだけ待たせているか」で並べる一覧で、LX は1人の患者の報告を診察の中で採取の順に読む面である。1人の患者に未確認の報告が2つ以上あっても、報告の並びに全部が状態（未確認／未確認（訂正あり））つきで出て、タブの名前に件数が出るので、どれが先に開いても残りを見落とさない。違いが出るのは、採取日の古い報告に後から訂正が入ったとき（LP では後ろ、LX では先）だけ。LP の行から開くときは選んだ報告を開く（LS-4）ので、LP で選んだものと違う報告が開くことはない（ただし、LP を読んだ後・開く前に、選んだ報告の結び付けが取り消された・別の患者に結び付け直されたときは、今は同じ患者の採取日のいちばん新しい報告が知らせなしに開く。直すまで `docs/requirements/hazards.md` の HZ-555 に置く。PR #916 の臨床安全・コードレビューの推奨 R1）。これで K-03 は［検査結果（未確認 1）］→［確認済みにする］→ 窓の［確認済みにする］の3手に収まる。タブを開くたびにこの決め方で選び直し、前に開いていた報告を引き継がない（参照の面の決まりの5と同じ理由。患者によって最初に見えるものを変えない）。

**報告の並び**：1行＝1報告。列は「選択中」・採取日・状態（未確認／未確認（訂正あり）／確認済み）・印（基準範囲外あり／検査会社の緊急の印あり／取り込めていない訂正あり。なければ「印なし」）。行を選ぶ（↑↓ と Enter、またはクリック）と下の報告が入れ替わる。報告の入れ替えは軽い操作で、確かめを出さない。

**取り込めていない訂正の件数の行**（PR #835 の臨床安全レビューの推奨3）：期間によらず、この患者の報告に取り込めていない訂正（`blockedCorrection`）があれば、報告の並びの上に注意の形で「取り込めていない訂正あり 1件（10/17）」（採取日を3件まで。4件目からは「ほか N件」）を出す。確認済みの報告は開く報告に選ばれず、報告の並びは3行の高さなので、ここに出さないと、印のある古い報告が並びの下に隠れたまま診察が進む。日付を押す（Enter）とその報告を開く。タブの名前には足さない（タブの名前は未確認の件数だけ。V-04 のまま。名前が長くなり 1366 でタブの列が切れるため）。

**見方の切り替え［報告ごと｜項目ごと］**：既定は「報告ごと」で、タブを開くたびにこれに戻す。「項目ごと」は、系列（6.1）を選ぶ欄と、その系列のグラフ（13.6 と同じ描き方。高さ 140px）と、縦の表（行＝採取日の新しい順。列＝値・基準範囲との比べ・検査会社の印・状態・訂正）を出す。「訂正」の列には、その報告の項目に版の訂正があれば「訂正あり（第2版）」、その報告に取り込めていない訂正があれば「取り込めていない訂正あり」（注意の形）を文字で出す。どちらもなければ空にせず「―」（PR #835 の臨床安全レビューの必須1。値を読む場所ごとに印を出す）。狭い面に横の表（LR）を入れると列が切れるため、縦にする。確認済みにする操作は「項目ごと」には置かない（報告を開いた表示からだけ。UI-5-9）。

**「これまで」の行**：報告の各項目の下に、同じ系列（6.1 の鍵が同じ）の前の値を新しい順に2つまで、「これまで：7.6 %（10/17）、7.5 %（09/19）」と出す（体験の設計 5.2 の「値を並べるだけ」）。値は届いた文字（`valueText`）、日付は採取日。前回との差・矢印・増えた減ったの言葉は出さない（6.3、UW-1-5）。値ごとに、その報告に取り込めていない訂正があれば「7.6 %（10/17。取り込めていない訂正あり）」（注意の形の文字）、その項目に版の訂正があれば「7.5 %（09/19。訂正あり）」と、日付の括弧の中に文字で添える（PR #835 の臨床安全レビューの必須1。検査会社が誤りとした値・別の人の値のこともある値を、印なしで前回の値として読ませない。13節の「設計の前に決まっていたこと」の「表の値のそば」）。印のある値が並ぶと1行に収まらないので、印のある値は1つずつ改行して並べる。同じ系列に前の値がなければ行を出さない。単位の違う系列があれば「単位が違う系列あり（mmol/mol）」を添え、その値は並べない（REQ-603 の1）。

**処方の変わった日を並べる形**（体験の設計 5.2 の表が M3-05 で検討するとしたもの）：M3-05 では入れない。理由：(1) 処方の変更の日は Prescriptions の読みで、7.1 にない（API とモジュールの読みを足すことになる）。(2) 値と処方の日を並べると、変更の前後で値を比べる読み方を画面が促し、`ui-guidelines.md` 0.2 の線に近づく。要るなら、要求を足してから、LR の表に「処方の変わった日」の行を足す形で検討する（13.16 の3）。

### 13.4 報告の表示（LX と LR で同じ部品）

報告を開いた表示は 7.2（報告の詳細）を読み、応答の先頭の `patientId` を、開いている患者の ID（画面が持つ値）と照らす（13.8）。項目の並びは報告の中の項目の順（検査会社の順）。

**見出し**：「検査結果　前回（採取 2026/11/14）」＋確認の状態のラベル＋取り込めていない訂正の印＋（医師だけ）［確認済みにする］。2行目に「届いた日 2026/11/16　架空検査センター　受付番号 …」。確認済みなら3行目に「確認済み：架空 一郎　2026/11/16 09:30」（CASE-01-R4 の前半）。見出しは報告の区画の上に留める（項目をスクロールしても、どの報告か・状態・確認の操作が見える）。

**項目の行**：

| 何を | 言葉・形 | 理由 |
| --- | --- | --- |
| 項目の名前・値・単位 | 名前は `item_name`、値は届いた文字（`valueText`）をそのまま（`7.40` を `7.4` にしない。HZ-529。6.3）、単位を半角の空白を挟んで（UW-4-3）。値は等幅の数字で右に揃える | 桁の読み違え |
| 基準範囲 | 「基準範囲 4.6〜6.2」。下限だけ・上限だけは「基準範囲 4.6 以上」「基準範囲 6.2 以下」。文字の範囲は「基準 (-)」。下限・上限は末尾の0を除いた10進の文字（6.3） | ― |
| 基準範囲との比べ（`referenceComparison`） | `above`「基準範囲より上」・`below`「基準範囲より下」は **1px の実線の枠のラベル**。`within`「基準範囲内」・`not-compared`「比べていない（基準範囲がない）」「比べていない（文字の値）」は**枠なしの淡い文字**。どれも文字で出し、色を付けない（下の「色」） | 検査会社の範囲との比べであることを言葉で示す（REQ-603 の3）。印がないことを「範囲内」と読ませない（比べていない値と分ける。UI-4-1） |
| 検査会社の印（`labFlag`） | 「検査会社の印：H」。印がなければ「検査会社の印：なし」。届いた文字のまま（H・L・HH・LL・P など）で、言い換え（「高」「異常」）をしない。枠を付けず、比べのラベルと**別の場所**（比べの右）に置く | REQ-603 の6。比べの印と言葉・形・置き場の3つで分ける（15.2 の (d)） |
| 検査会社の緊急の印（`P`・`HH`・`LL`） | 上に加えて、項目の行の先頭と報告の並び・一覧の行に「検査会社の緊急の印あり」（注意の形：2px の破線、茶の文字。VD-5-4 の注意の印） | 緊急の結果の見落とし。検査会社の印なので、ZERO の判定と読ませない言葉にする |
| 訂正 | 版2以降の項目に「訂正あり（第2版）」、訂正で足された項目に「訂正で追加」（`ui-guidelines.md` 4節の形）。報告の見出しにも「訂正あり」。［版と確認の履歴を開く］で前の値を見る | REQ-603 の5 |
| これまで | 13.3（LX だけ。LR は表がその役をする） | P-10 |

**色**（`visual-design.md` VD-2-4 が、この設計メモで臨床安全と決めるとしたもの）：基準範囲との比べ・検査会社の印には**色を付けない**。理由：(1) 赤系は安全の印（アレルギー・誤り）だけ（VD-2-3）。(2) 値の高い低いに色を付けると、検査会社の範囲との比べを ZERO の判定のように読ませ（`ui-guidelines.md` 0.2）、同じ面のアレルギーの印を埋もれさせる（VD-1-1）。(3) 範囲外の項目が多い患者（2型糖尿病の再診の多く）で、ほとんどの行が色で埋まる。比べは枠と言葉で、緊急の印だけを注意の形で目立たせる。グラフにも色の帯（範囲外を赤く塗る、など）を使わない。検査会社が緊急の印を付けなかった危険な値は「基準範囲より上」の枠だけになる。この残る危険は 15.2 の (h) に置き、本番前に見直す（ZERO 独自の閾値で緊急と判定しない）。

**報告の上の段（項目の前に出すもの）**：

- 取り込めていない訂正（`blockedCorrections` があるとき。6.10）：注意の形の囲み「**取り込めていない訂正：**この報告に、検査会社の訂正が届きましたが、取り込めていません（2026/10/24 届いた。理由：前の報告にあった項目が欠けていた）。表の値は訂正の前の値です。訂正の中身は検査会社に確かめてください。」。拒否が2つ以上なら最も新しいものを書き、「ほか1件」を添えて履歴（LH）に全部を出す。理由の言葉は 13.12 の表。理由が `identity-changed` のときは、2文目を「患者・検体の情報が前の報告と違う訂正です。この結果がこの患者のものかを、検査会社に確かめてください。」にする。確認済みの報告でも出す。
- 手で結び付けた報告（`method` が手、または `differingFields` が空でない）：「結び付け：手で結び付けた（違った欄：カナ・採取日。理由：…。架空 花子 10/19 08:40）」を項目の**前**に出す（6.9。医師が違いを見てから値を読む）。違った欄の言葉：`patientNumber`「患者ID」、`orderRef`「指示」、`birthDate`「生年月日」、`sex`「性別」、`kana`「カナ」、`collectedOn`「採取日（指示の診療日より前）」。理由・職員・日時は 7.2 の結び付けの履歴から出す（13.13 の2）。
- 前に結び付けを取り消した検体かもしれないとき（#1145。取り込みメモ 6.4.1）：注意の形の囲みを、取り込めていない訂正の囲みの次、対応の欄・結び付けの行・値の前に出す。留める見出しの中には入れない。値を読む前に、この患者の結果かを疑えるようにするため。LX は短い形、LR・LC（13.5）・LM3（取り込みメモ 13.8）は全体の形。
  - 医師・看護師（`previousUnlinks` があるとき）の全体の形：「**同じ検体かもしれない別の報告の結び付けが、この患者から取り消されています。**」、「受付番号 SPC-4101　架空検査センター　採取 2026/12/20（この結果と採取日・検査の指示が同じ）。架空 美咲が 2026/12/21 15:30 に取り消しました。」、「理由：…」、次にすること。
    - 理由が60字を超えるときは、一部も出さず、閉じた `details` の「理由の全文を読む（312字）」にする。途中で切らないのは、日本語は文の終わりで意味が決まり、「…ではなかった」が切れると逆に読めるため。
    - `nowLinkedToThisPatient` が真なら、太字「**受付番号 SPC-4101 の報告は、その後、この患者に結び付け直されています。**」を足す。
    - LR の次にすること：「採り直した正しい検体のこともあります。この患者の検体でないと確かめられたら、［結び付けを確かめる］を開いて、この報告の結び付けを取り消してください。分からないときは検査会社に問い合わせてください。」。囲みを出している間、［結び付けを確かめる］は囲みの最後に置き、結び付けの行には出さない（囲みを読んだ所から見えるように。同じボタンを2つ並べない）。このボタンのない職員には「取り消せる職員に頼んでください」と書く。
  - LX の短い形：いつも出すのは、太字の文と「この患者の検体かを確かめてください。」、結び付け直しの太字の文だけ。残り（どの報告か、理由の全文、左の列の［検査結果］から取り消す道順）は、閉じた `details`「取消の理由と、次にすることを読む」に入れる。参照の面は幅が狭く、理由500字で値が画面の外に出るため。**閉じている間の高さは、理由の長さで変わらない**。
  - `sameReport` が真なら、太字の文を「**この報告は、前にこの患者との結び付けが取り消され、結び付け直されています。**」にし、受付番号・結び付け直しの文・「採り直した…」を出さない。
  - 2件以上：別の報告で結び付け直されていないもの → 別の報告で結び付け直されているもの → 同じ報告、それぞれ取消の新しい順。先頭の1件を上の形で出し、残りは同じ囲みの閉じた `details`「ほか 1件の取消を読む」に全部出す（LX では上の `details` の中に続ける）。次にすることは最後に1回だけ。
  - 管理栄養士（`sameSpecimenUnlinked` が真のとき）：「**同じ検体かもしれない別の報告の結び付けが、この患者から取り消されています。**この患者の結果として説明する前に、医師に確かめてください。」。理由・職員・受付番号は応答にない。
  - 印の短い形：「別の報告で結び付けの取消あり」。`blockedCorrection` の印のある場所のすべて（13.14 の4）で、そのすぐ後に、同じ注意の形で並べる。両方あるときは両方出し、これだけのときに「印なし」と出さない。LX の件数の行は、訂正の行の下に別の行で「別の報告で結び付けの取消あり 1件（12/20）」。「これまで」は「7.6 %（10/17。取り込めていない訂正あり。別の報告で結び付けの取消あり）」。グラフと「項目ごと」には、画面を作るときに足す。
- 自動の結び付けは「結び付け：自動（患者ID・生年月日・性別が一致）」を項目の**後**に出す（6.9 の注のとおり、カナは比べていないので「一致」に入れない）。

**項目の後に出すもの**：指示した検査（`orderedTests`。「指示した検査：HbA1c、空腹時血糖、脂質（11/14 架空 一郎）」。指示がなければ「指示した検査：なし（指示のない結果）」）と「届いた項目：6項目」を並べる。照らして印を付けない（HZ-526 の当座の手当て。14節の8）。確認する医師、確認の履歴（「確認の履歴：なし」か、最後の確認の医師・日時と見た値の版）、［版と確認の履歴を開く］。

**版と確認の履歴の窓（LH）**：7.2 の改訂の一覧、項目ごとの版の履歴（版・値・単位・基準範囲・比べ・検査会社の印・改訂の番号）、確認の履歴（確認ごとに医師・日時・見た値の版）、結び付けの履歴（取り消した結び付けの確認はその結び付けの下に）、取り込めていない訂正の一覧（日時・理由）。古い版の行は `ui-guidelines.md` 4節の「訂正済み（第N版に置き換え）」の帯で、打ち消し線を使わない。読むだけの窓で、閉じるボタンは「閉じる」（読むだけの窓は確かめのダイアログでないため。UW-2-9 と同じ考え）。

### 13.5 確認済みにする（確かめの窓 LC）

見本：`design/mocks/lab-confirm.html`。`visual-design.md` 5.9 の確かめのダイアログ。重い操作（`ui-guidelines.md` 5節）。

| 部分 | 中身 |
| --- | --- |
| 見出し | 「検査結果を確認済みにする」 |
| 対象 | 「対象の患者：架空 春子（カクウ ハルコ）　患者ID 0000101　1958/03/14（満68歳）　女」（UI-5-1、UW-3 の型） |
| 患者の枠の下の行 | 「検査：採取 2026/11/14　届いた日 2026/11/16　架空検査センター　受付番号 …」、自動で結び付いた報告は「結び付け：…」（13.4 と同じ文）、「指示した検査：…　届いた項目：6項目（下の表）」、取り込めていない訂正があれば 13.4 の囲みと同じ文（注意の形）。**この行は留まる**ので、長さの変わる「結び付け：手で結び付けた（…理由…）」は入れず、下のスクロールする区画に置く（#1145。理由は500字までで、［やめる］と［確認済みにする］を窓の外へ押し出すため） |
| スクロールする区画「確認する値」の先頭 | 前に結び付けを取り消した検体かもしれないときの 13.4 の囲み（全体の形。次にすることは「この患者の検体か分からないときは、［やめる］で閉じて、検査会社に問い合わせてください。」）、手で結び付けた報告の結び付けの行（#1145） |
| 何が起きるか | 「この報告の 6項目の値を確認済みにします。確認済みにすると、未確認の結果の一覧から消えます。取り消せません。」（訂正の後の確認し直しでは「訂正で変わった値を含む 6項目の値を確認済みにします。…」） |
| 内容 | 項目・値・単位・基準範囲・基準範囲との比べ・検査会社の印の表（全項目。13.4 と同じ言葉）。訂正のある項目には「訂正あり（第2版）」 |
| ボタン | ［やめる］と［確認済みにする］（重い操作の形）。最初のフォーカスは［やめる］（UI-5-4）。送る間は「確認済みにしています…」（UI-5-6） |

- **送るもの**：`patientId` は画面が開いている患者の ID、`linkNo` と `resultIds` は**窓に出した報告の 7.2 の応答から**取る（窓を開くときに報告を読み直さず、窓に並べた値の ID をそのまま送る。窓と送る中身を食い違わせない）。`requestId` は窓を開いたときに作り、送り直しでは同じものを使う。
- **確認の後**：窓を閉じ、報告の見出しに完了の知らせ「確認済みにしました（10:09）。」と「確認済み：架空 一郎　2026/12/12 10:09」を出す。報告の区画は同じ報告を開いたまま（次の未確認の報告へ自動で移らない。見ていない報告を続けて確認させないため）。未確認の報告が残っていれば、報告の並びの上に［次の未確認の報告を開く］を出す。タブの件数・左の列の件数を読み直す（K-03 の終わりの状態「参照の面の件数が減った」）。
- **断られたとき**（9節。どれも何も書かれていないので、「確認済みにしていません」を必ず書く。UW-3-1）：

| 応答 | 画面 |
| --- | --- |
| 409 `lab-report-changed-since-view` | 窓を閉じて報告を読み直し、見出しに注意「確認の間に検査会社の訂正が届きました。確認済みにしていません。新しい値を出したので、見てからもう一度［確認済みにする］を押してください。」。状態は「未確認（訂正あり）」、変わった項目に「訂正あり（第N版）」 |
| 409 `lab-report-not-linked`・`lab-report-link-conflict` | 窓を閉じて読み直す。注意「この報告の結び付けが変わりました（取消か結び付け直し）。確認済みにしていません。」。読み直した 7.2 の `patientId` が開いている患者でなければ、その報告を表示から外し、注意の文に「この報告は、もうこの患者の結果ではありません。」を足す |
| 409 `lab-result-context-mismatch` | 窓を閉じ、報告を読むだけにし、誤り「この画面は、開いている患者と合いません。確認済みにしていません。患者を開き直してください。」。送り直す操作は置かない（`lab-orders-ui.md` の LU-4 と同じ） |
| 409 `already-reviewed` | 窓を閉じて読み直す。確認したのが別の職員なら注意「別の医師（架空 二郎）が先に確認済みにしました（10:05）。」、自分なら「この報告は、あなたが先に確認済みにしています（10:05）。」（UI-6-7。409 は中身を返さないので、読み直した 7.2 の確認の履歴から書く） |
| 409 `request-id-reused` | 誤り「確認済みにできませんでした。報告を読み直してから、もう一度［確認済みにする］を押してください。」（画面の誤りで起きるもの。新しい `requestId` は読み直しの後の窓で作る） |
| 403 | UI-6-6 のとおりセッションを問い直してから、「この操作の権限がありません。必要なら管理者に頼んでください。」 |
| 通信の失敗・応答がない | 窓の中に誤り「確認済みにできたか分かりません（通信が切れました）。もう一度［確認済みにする］を押してください。同じ操作として送るので、二重には記録されません。」。同じ `requestId`・同じ中身で送り直す（6.5 の2で冪等） |

### 13.6 検査結果の画面（LR）

見本：`design/mocks/lab-results.html`（1366×768・1920×1080）。作業の型（体験の設計 4節）：左の面（約 58%）に時系列の表とグラフ、右の面（約 42%）に開いた報告（13.4 と同じ部品）。

- **見出しの行**：「検査結果　対象：患者ID 0000101　架空 春子」（UI-3-7）、「未確認 1件」、期間の切り替え［1年｜3年｜すべて］（採取日。既定は1年【推測】：糖尿病の再診で見る経過は1年ほどで足り、表の列が増えすぎない。7.1 の `from` に当てる）、「10:40 時点」、［読み直す］。読み込み中・失敗・空のときも、同じ見出しの行（画面の名前・患者ID・氏名）を出す。［読み直す］は、読み込み中は押せない形で残し、失敗のときだけ知らせのすぐ下に置く（#1415）。見出しの行と知らせは送らず、下の左の区画（表）と右の区画（報告）を、残りの高さの中で別々に送る。
- **時系列の表**：行＝系列（項目の名前（単位）と検査会社。6.1）、列＝報告（採取日）。列は**古い日が左、新しい日が右**（グラフの時間の向きと揃える）で、開いたときは右端（新しい日）まで送っておく。項目の列は左に留め、列の見出しの行は縦のスクロールで上に留める（どのますがどの報告の値かと、報告の印を、下の系列を読む間も見せる。PR #835 の臨床安全レビューの必須1）。列の見出しに採取日と状態（未確認・確認済み・訂正あり）と取り込めていない訂正の印。列の見出し（採取日）を選ぶと右の面にその報告が開く。行を選ぶとグラフがその系列になる。
- **表のます**：値（届いた文字）と、範囲外なら「基準範囲より上／下」の枠のラベル、検査会社の印があれば「検査会社の印：H」、訂正があれば「訂正あり（第2版）」、その報告に取り込めていない訂正があれば「取り込めていない訂正あり」（注意の形。見出しの印に加えて、ますごとにも出す。値と印を離さないため。必須1）。範囲内の値には何も添えず、基準範囲がない数の値には「範囲なし」、文字の値（`not-compared`）には「比べていない」を添える（範囲内と見分ける。`(2+)` のような値で検査会社の印がないとき、異常がないように見せない。UI-4-1。PR #835 の臨床安全レビューの推奨2）。値のない日は「―」。
- **単位の違う系列**：別の行に分け、項目の列の3段目に「単位が違う系列あり（mg/L）」と相手の単位を文字で出す。2つの行は隣に並べる（6.1）。
- **系列の並び**：系列の名前の順でなく、最も新しい報告の項目の順（検査会社の順）【推測】：報告の紙と同じ順で探せるため。項目の順は値の行の `item_no`（5.3）。期間の中で最も新しい報告にある系列をその報告の項目の順に先に、その報告にない系列は、その系列の最も新しい報告の新しい順、その中ではその報告の項目の順。最後は符号・単位・検査会社で決まった順にする（設計担当の判断 PR #874 issuecomment-7799956304）。
- **グラフ**（REQ-603 の2）：選んだ系列1つだけ。横は採取日（日の間隔に比例）、縦は値（軸の目盛りに単位を書く）。点は数の値（`valueNumeric`）だけで、点のそばに届いた文字のまま値を出す（HZ-529）。訂正のある点は「7.5（訂正あり）」、取り込めていない訂正のある報告の点は「7.6（取り込めていない訂正あり）」（注意の形の文字。点の形は変えず、文字で示す。必須1）。点をつなぐ細い線は値をつなぐだけ（傾向線・平均・回帰を描かない）。**基準範囲は点ごとの灰の縦の帯**で描き（その点の結果に付いて届いた範囲。範囲が日で違えば帯の長さが変わる）、範囲を横いっぱいの帯にしない（6.2 の「その結果の範囲とだけ比べる」を図でも守る）。目標値の線・色の塗り分けは描かない。文字の値（`<0.5` など）は点を描かず、グラフの下に「点なし（文字の値）：2026/09/19 <0.5」と出す。数の値が1つもない系列は「この項目は文字の値だけのため、グラフはありません。」。グラフには、同じ点の並びを読み上げに渡す文（`aria-label`）を付け、点ごとの「訂正あり」「取り込めていない訂正あり」も同じ言葉で入れる（目で見る人と読み上げで聞く人で、印の有無を変えない）。
- **右の面**：開いた報告（13.4）。何も開いていないときは「表の列の見出し（採取日）を選ぶと、ここに報告を開きます。」。医師は［確認済みにする］を出し、看護師・管理栄養士には出さない（状態のラベルは出す）。
- **1366×768**：表は約3系列が見え、残りは区画の中でスクロールする。グラフの高さは 150px に抑える（見本で確かめた）。

### 13.7 未確認の結果の一覧（LP）と知らせ

見本：`design/mocks/lab-pending.html`・`lab-notices.html`。一覧の型（体験の設計 4節）で、受付一覧（5.3）と同じ形：見出しの行、絞り込みの行、一覧（列の見出しを留める）、選んだ行の帯（下に留める）。

- **見出しの行**：「未確認の結果」、件数「3件（うち検査会社の緊急の印あり 1件）」（`totalCount`・`urgentCount`。上限で切ったときは「上の 50件を出しています（全部で 63件）」）、「12:40 時点の内容」、［一覧を読み直す］。
- **絞り込みの行**：範囲の切り替え［自分が確認する結果（3件）｜全部の未確認（6件。確認する医師が使っていない 1件）｜知らせ（2件）］。既定は「自分が確認する結果」。並びの説明「並び：緊急の印 → 古い順」と、設定があるときは「目立たせる日数：7日（設定）」。
- **知らせがあるとき**：どの範囲を選んでいても、一覧の上に注意の1行「確かめていない知らせが 2件あります（結び付けの取消 1件・取り込めていない訂正 1件）。」と［知らせを開く］を出す（知らせを埋もれさせない。一覧の行の数を減らさない）。
- **列**（1366 の幅に収める）：選択中｜患者ID｜氏名（2段目にカナ）｜生年月日｜性別｜検査（項目の名前の並び「HbA1c ほか5項目」、2段目に検査会社）｜採取日｜届いた日｜状態｜印｜残っている日数。「全部の未確認」では「検査」の2段目に「確認する医師：架空 二郎」、使っていない医師なら「確認する医師：架空 二郎（使っていない）」を足す（`reviewerActive = false`）。
  - 状態：「未確認」「未確認（訂正あり）」（どちらも未確認の形：2px の枠と太字）。「全部の未確認」の、取り込めていない訂正の印だけで出ている行は「確認済み」と印。
  - 印：「検査会社の緊急の印あり」（注意の形）、「基準範囲外あり」（1px の枠）、「取り込めていない訂正あり」（注意の形）。なければ「印なし」。
  - 残っている日数：「8日（12/04から）」（`pendingDays` と `pendingSince` の日付。UW-4-5。印の列に幅を譲るため、括弧の前で2段にする。#1145）。設定があり `overdue` なら、その上に「7日を過ぎた」（1px の枠のラベル。色を付けない。VD-2-7）。設定がなければ日数だけで、目立たせない（REQ-604 の5）。
  - 「前に自分が確認したか」が真の行は、状態の2段目に「前に確認：あなた」を出す（訂正で戻ったことが分かる）。
  - 患者の列の値は 7.3 の「患者を見分ける組」から出す（生年月日は `birthDate`、年齢は `age`、性別は `sex` の符号を「男」「女」「その他」「不明」に）。`hasSameKana` が真なら「同じ読みの患者あり」、`hasActiveIdentityLink` が真なら「同一人物の疑い」を、氏名の3段目に文字で出す（受付一覧 visit-flow 14節の「印」と同じ言葉・同じ置き場。UI-3-10）。知らせの患者の行も同じ。
- **選んだ行の帯**：「選んだ行：患者ID 0000303　架空 秋子（カクウ アキコ）　1949/11/30（満77歳）　女　採取 12/10　カリウム ほか7項目」と［結果を開く］（Enter）。**［確認済みにする］は一覧にも帯にも置かない**（UI-5-9。6.5 の最後）。選んだ行は報告 ID で持ち、読み直しで並びが変わっても帯の患者を変えない。消えたら選びを外す（体験の設計 5.3 と同じ）。
- **知らせの並び**（［知らせ］）：1件ずつ注意の形の知らせで出す。
  - 結び付けの取消（6.7）：「**結び付けを取り消した結果**　前の患者：患者ID 0000102　架空 春子（カクウ ハルコ）　1961/07/02（満65歳）　女」「採取 2026/12/01　HbA1c ほか4項目。あなたが 12/03 10:15 に確認済みにした結果です。架空 花子（医事職員）が 12/11 16:02 に結び付けを取り消しました（理由：…）。」「この結果をもとに患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してください。」と［確かめたと記録する］（最後の行に単独で置く。UI-2-6）。この結果を載せた文書・記録の版の並びと、記録を刷った医師への文（「あなたは、この結果を引用した記録を印刷しました（紹介・情報提供　2026/12/18）。」。確認・指示の文に並べ、確認・指示をしていなければその文は出さない）は `documents.md` 20.10・25節（#550 の E1）。取り消した報告の［結果を開く］は置かない（前の患者の結果ではなくなっているため）。
    - 残っている報告があるとき（`remaining[]`。#1145）：「**同じ検体かもしれない別の報告が、この患者に結び付いたままです（1件）。**」、報告ごとに「受付番号 SPC-7302　架空検査センター　採取 2026/12/20（取り消した結果と採取日・検査の指示が同じ）。確認済み（あなたが確認）。」と［受付番号 SPC-7302 の結果を開く］（ふつうの患者を開く口を通して LR へ）、最後に「採り直した正しい検体のこともあります。結果を開いて確かめ、この患者の検体でなければ、［結び付けを確かめる］から取り消してください。」。状態は「確認済み」（自分なら「（あなたが確認）」）・「未確認」・「未確認（訂正あり）」。
    - `basis` が `remaining-report` の知らせでは、「あなたが…確認済みにした結果です。」の代わりに「あなたは、この報告でなく、下の報告を確認しています。」（残っている報告を1つも確認しておらず、`concernsMe` が真の報告があれば「…下の報告に対応を指示しています。」。`concernsMe` もすべて偽なら、前の結び付けだけに関わった医師なので「…下の報告が前にこの患者に結び付いていたときに、確認したか、対応を指示しました。」。#1199）と書く。取り消された報告を自分が確認したと読ませないため。患者に伝えたことの文の出だしは、`this-report` で残りがあれば「この結果や下の報告の結果をもとに…」、`remaining-report` なら「下の報告の結果をもとに…」。
    - `basis` が `this-report` で `reviewedAt` が null の知らせ（取り消した結び付けに対応を指示しただけの医師と、前の結び付けだけに関わった医師。応答では分けられない）では、「あなたが…確認済みにした結果です。」の代わりに「あなたは、この結果がこの患者に結び付いていたとき（前の結び付けを含みます）に、確認したか、対応を指示しました。」と書く（#1199。何も書かないと、なぜ出ているかが分からず、前に既読にした知らせと同じものと読まれうる）。
    - `nowLinkedToThisPatient` が真のとき（#1145）：取消の文の後に「**その後、この患者に結び付け直されています。**取り違えの疑いが解けたとは限りません。」を足し、「前の患者：」を「患者：」にする（今も結び付いているため）。
    - 残っている報告の［…の結果を開く］は、押した時にその報告がもうこの患者のものでなければ、どの報告も開かず、LR の右の面に「選んだ結果は、もうこの患者の結果ではありません（結び付けが変わりました）。別の報告は開いていません。表の列の見出し（採取日）を選ぶと、報告を開きます。」を出してフォーカスを移す（表が空なら最後の文を除く。［読み直す］でも自動で開かない。職員が報告を選んだら消す）。LP の行・取り込めていない訂正の知らせ・過去の記録から開いたときも同じ（HZ-555。#1145）。
  - 取り込めていない訂正（6.10 の3）：「**取り込めていない訂正**　患者ID …　氏名（カナ）　生年月日　性別　確認済み（あなたが確認）」「採取 2026/10/17　架空検査センター。検査会社の訂正が 10/24 に届きましたが、取り込めていません（理由：…）。表の値は訂正の前の値です。訂正の中身は検査会社に確かめてください。」と［結果を開く］［確かめたと記録する］。理由が `identity-changed` のときは、2文目の後半を 13.4 の囲みと同じく「患者・検体の情報が前の報告と違う訂正です。この結果がこの患者のものかを、検査会社に確かめてください。」に差し替える（知らせだけを読んで結果を開かない医師にも、取り違えの疑いを伝える。PR #835 の臨床安全レビューの推奨1）。
  - ［確かめたと記録する］の重さは、知らせの種類で分ける（PR #835 の臨床安全レビューの必須2。`ui-guidelines.md` 5節の段）。
    - **取り込めていない訂正の知らせ**：確かめの窓を出さずに送る（軽い操作。UI-5-8）。記録しても、取り込めていない訂正の印は報告・表・一覧の行・時系列に残り（13.4・13.6・13.10）、医師が判断に使う手がかりは消えないため。消えるのはこの知らせだけ。
    - **結び付けの取消の知らせ**：短い確かめの窓を出す（重い操作。UI-5-1・5-4）。取消をした報告は前の患者の表・時系列・一覧から消える（6.7・6.8）ので、「前の患者に伝えたことを訂正するか」を判断する入口はこの知らせだけで、記録すると読み直す画面がなく、元に戻せないため。窓：見出し「結び付けの取消の知らせを確かめたと記録する」、対象「前の患者：架空 春子（カクウ ハルコ）　患者ID 0000102　1961/07/02（満65歳）　女」（知らせと同じ組。同じ読みの患者がいれば「同じ読みの患者あり」も）、検査「採取 2026/12/01　HbA1c ほか4項目。あなたが 12/03 10:15 に確認済みにした結果」、取消「架空 花子（医事職員）　12/11 16:02（理由：…）」、何が起きるか「記録すると、この知らせは消え、元に戻せません。この結果をもとに患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してから記録してください。」、ボタン［やめる］［記録する］、最初のフォーカスは［やめる］。残っている報告があるときは、2つの文の間に、記録すると対応の何が変わるか（下の「対応の止めを外す」）を足す。窓は1回だけで重ねない（UI-5-8）。長さの変わるもの（残っている報告・結び付け直し・検査・取消の理由）はスクロールする区画「確かめる知らせ」に、患者・「元に戻せません」と伝えたことの文・ボタンはその外に置く（#1145。載せた文書・記録の版の並びは区画の中。文が長くなった分、外の文の行を詰めて、1366×660 で失敗の知らせが出ても2つのボタンを窓の中に残す。#550 の E1。区画の中では「下の報告」を「残っている報告」と書く）。見本 `lab-notice-confirm.html`。
    - **対応の止めを外す**（#1169。`lab-result-followups.md` 6.6b の5・8。HZ-572・HZ-546）：この記録は、残っている報告への対応の完了の止めも外す。応答の `concernsMe`（その報告を自分が確認したか、対応を指示した）と `toldPatient`（患者に伝えた記録がある）で、当てはまる文だけを、**当てはまる報告の受付番号だけ**を名指しして出す（3件以上は「受付番号 X ほか 2件」。全部は区画の中で読める）。取り下げは案内しない。
      - 残っている報告の1件ごと（知らせと窓の両方）：`toldPatient` が真なら「**患者に伝えた記録があります。**」（偽でも「伝えていません」と書かない）。`concernsMe` が偽なら「この報告への対応は、今は、あなたの記録では変わりません。」（「今は」と書くのは、後でその医師がこの報告を確認するか対応を指示すると、前の記録が数えられるため。`lab-result-followups.md` 6.6b の5。PR #1204 の臨床安全 R1）。
      - 知らせ：`concernsMe` が真の報告があれば「まだ判断できないときは、記録せずに残してください。担当が対応済みにできないのは、この結果に関わる医師の誰かが記録するまでです。ほかの医師が記録すると、あなたが残していても、対応済みにできるようになります。」。止めは、関わる医師の1人の記録で外れ、ほかの関わる医師の知らせはその後も残るので、「残している間は止まる」と書かない（PR #1204 のコード M1・画面 U1）。
      - 窓（区画の外）：`concernsMe` が真「**受付番号 X の結果への対応を、担当が対応済みにできるようになります。**この患者の検体でなければ、記録の前に［やめる］で閉じ、その結果を開いて［結び付けを確かめる］から取り消してください。」。`toldPatient` が真「受付番号 X の結果は、患者に伝えた記録があります。伝え直しが要るかを判断してから記録してください。」。両方が真「記録すると、受付番号 X の対応済みの対応は、担当の一覧の先頭に出なくなります。」。
      - 2つの項目が1件でも応答になければ、上の代わりに「残っている報告への対応を読み込めていません。［やめる］で閉じ、［一覧を読み直す］を押してください。」を出し、［記録する］を押せない形にする（止めを外す記録だと知らせないまま記録させない）。
  - 送る `patientId` は、その知らせの応答の患者 ID（知らせは患者を開かずに出すので、開いている患者と照らさない。サーバーが結び付けと照らす）。取消の知らせでは、窓に出した知らせの組の値を送る。送った後は完了「知らせを確かめたと記録しました：架空 春子（患者ID 0000102）（12:41）。」。409 `lab-result-context-mismatch` などは「記録できませんでした。知らせを読み直してください。」と読み直し。
  - 知らせの並びは種類ごとにまとめ、まとまりごとに小見出し（「結び付けの取消（1件）」「取り込めていない訂正（1件）」）を置く。取消のまとまりを上にする。各知らせの先頭にも種類の言葉を太字で置く（種類の違う知らせを取り違えて記録しないため。必須2）。
  - 知らせがないとき：「確かめていない知らせはありません。」
- **左の列の件数**（体験の設計 3.3、7.4）：医師にだけ、「業務」の組に「未確認の結果（3件）」、その下に字下げして「全部の未確認（6件）」と「知らせ（2件）」。使っていない医師の結果があれば「全部の未確認（6件。うち使っていない医師 1件）」と2行で出す。読めないときは「未確認の結果（件数を読み込めません）」（UI-6-10）。各項目は LP をその範囲で開く。

### 13.8 誰の結果かを決める・見せる仕組み（HZ-006・007・010。共通の【患者の照合】の読み出し側）

`lab-orders-ui.md` 3節の LU-1〜LU-7 の型を当てる。最後の守りはサーバー（6.5 の4、409 `lab-result-context-mismatch`）で、画面の守りはその前で気づかせるため。

| 番号 | 約束 | 防ぐ誤り |
| --- | --- | --- |
| LS-1 | LX・LR の読み（7.1・7.2）は、画面が開いている患者の ID で頼み、応答の先頭の `patientId` を**画面が持つ開いている患者の ID** と照らす（照らす相手を応答から取らない）。違えば表示に使わず「検査結果を読み込めませんでした」にする。7.2 の `patientId` が null（結び付けがない）なら、患者の画面では出さない | 前の患者・別の患者の結果を、開いている患者の結果として見る（HZ-007） |
| LS-2 | 読みには「開いた回」の印を持たせ、患者を切り替えた後・タブを開き直した後に届いた前の応答は捨てる（遅れて届いた応答） | 切り替えの直後に前の患者の値が出る（HZ-006） |
| LS-3 | 確認の要求の `patientId` は開いている患者の ID、`linkNo`・`resultIds` は窓に出した 7.2 の応答（LS-1 で照らした応答）から取る | 別の患者・別の版の値を確認済みにする |
| LS-4 | LP から結果を開くときは、行の患者 ID で `patients-ui.md` 2.2 の口を通して患者を開き（帯2の切り替え・UI-3-6・UI-3-8）、開いた後に LR がその患者の ID で 7.1・7.2 を読む。行の報告 ID だけで報告を出さない | 一覧の行と違う患者の帯のまま、その報告を出す |
| LS-5 | LX・LR の見出しの行に、対象の患者（患者ID・氏名）を出す（UI-3-7。LX は診察画面の見出しの行のまま）。確かめの窓（LC）に患者の全部の識別を出す（UI-5-1） | 帯2と別の患者の結果を見ていると気づかない |
| LS-6 | 開き直したとき（再読み込み・戻る）は、患者を開き直してから 7.1・7.2 を読む。読み込みの間は前の患者の結果を出さない（UI-6-1） | 前の患者の結果が残って見える |
| LS-7 | LP の行と知らせの患者の情報は、応答の行の中の組のまま出し、ほかの行と組み替えない（6.6 の最後。HZ-010） | 患者 ID と別の患者の氏名が並ぶ |

通し試験（実装の PR）で、2つのタブで P1・P1'（同じ読み）を開き、P1' のタブの LX で確認済みにしても P1 の報告が確認済みにならないこと、P1 を開いた直後に P1' の遅れた 7.1 の応答が来ても出ないことを確かめる。

### 13.9 状態ごとの表示

| 状態 | LX（タブの中） | LR | LP |
| --- | --- | --- | --- |
| 読み込み中 | 「検査結果を読み込んでいます…」。前の患者の結果を残さない（UI-6-1） | 同じ | 「未確認の結果を読み込んでいます…」 |
| 空 | 「この患者の検査結果はありません。」（期間で絞るのは LR だけ） | 「この患者の検査結果はありません（期間：1年）。」と［すべて］を押せる | 「自分が確認する未確認の結果はありません。」／「医療機関の未確認の結果はありません。」（UI-6-10） |
| 読み込みの失敗 | 「検査結果を読み込めませんでした。［読み直す］を押してください。」タブの名前は「検査結果（件数を読み込めません）」 | 同じ | 「未確認の結果を読み込めませんでした。［一覧を読み直す］を押してください。」 |
| 患者が合わない応答（LS-1） | 読み込みの失敗と同じ文 | 同じ | ― |
| 権限なし | X は医師の画面なので出ない | 「この画面を使う権限がありません。必要なら管理者に頼んでください。」（医事職員が URL で開いたとき） | 医師以外は左の列に出さず、URL で開けば同じ文 |
| 同時に別の人が変えた | 13.5 の表。読み直したら「10:08 時点」を新しい時刻にする | 同じ | 一覧は読み直しで反映。選んだ行が消えたら「選んだ結果は一覧にありません（確認済みになったか、結び付けが変わりました）」 |
| 件数を読めない | タブ「検査結果（件数を読み込めません）」 | 見出し「未確認（件数を読み込めません）」 | 左の列の文（13.7） |

### 13.10 時系列（過去の記録 H）の検査結果の行

6.8 の行を、H の時系列に「検査結果　採取 2026/11/14（届いた日 11/16）　架空検査センター　HbA1c ほか5項目」と状態のラベル（未確認／未確認（訂正あり）／確認済み）、「訂正あり」、印（検査会社の緊急の印あり／基準範囲外あり／取り込めていない訂正あり）で出し、［検査結果の画面で開く］を添える。値は出さない（6.8）。日付は採取日。

### 13.11 主な流れと手数（キーボード）

| 流れ | 手数（クリック／キー） | 体験の設計の目標 |
| --- | --- | --- |
| K-03：診察画面で未確認の結果を確認済みにする | 3（［検査結果（未確認 1）］→［確認済みにする］→ 窓で Tab を1回で［確認済みにする］に移り Enter）。キーボードでは、タブの列で → で「検査結果」に移り Enter、Tab で報告の見出しの［確認済みにする］まで移る（見方・読み直す・報告の並びを越えて Tab 3回） | 3 ／ 0（K-03）。収まる |
| F-医師-6：一覧から結果を開いて確認済みにする | 4（行を選ぶ → Enter（結果を開く）→［確認済みにする］→ 窓の［確認済みにする］） | 目標なし（体験の設計 6節に K を足す案は 13.16 の4） |
| 知らせを確かめたと記録する | 取り込めていない訂正：2（［知らせを開く］→［確かめたと記録する］）。結び付けの取消：3（… → 窓で Tab を1回で［記録する］に移り Enter） | ― |

- Tab の順は見た目の順（UI-7-2）：LX は 見方 → 読み直す → 報告の並び → 報告の見出しの［確認済みにする］→ 項目 →［版と確認の履歴を開く］。報告の並びの中は ↑↓ で行を移り、Enter で開く。
- 近道のキーは足さない（UI-7-7）。［確認済みにする］に1つのキーの近道を付けない（UI-5-5）。

### 13.12 医事職員の画面の文（取り込みの拒否・照合できなかった一覧・取消の確かめ）

取り込みの画面・照合できなかった一覧・結び付けの取消の画面の配置と文は、取り込みメモ 13節（#713）が決める。**拒否の文は取り込みメモ 13.4、取消の窓の短い注意は 13.9 を正とし**、ここには写さない（同じ文を2か所に書くと、実装と受入テストが別々の文を写すため）。ここで決めるのは、印・知らせの理由の言葉と、下の注意の全文だけ。

| 拒否の符号・理由 | 印・知らせの理由の言葉（13.4・13.7） |
| --- | --- |
| `report-identity-changed`／`identity-changed` | 「患者・検体の情報が前の報告と違っていた」 |
| `report-item-missing`／`item-missing` | 「前の報告にあった項目が欠けていた」 |
| `report-date-regressed`／`date-regressed` | 「届いた日が前の報告より前だった」 |
| ―／`blocked-by-other` | 「同じファイルの別の報告を取り込めなかった」 |

- 照合できなかった一覧の行と報告の詳細（取り込みメモ 7.3・7.7）に「取り込めていない訂正あり」（注意の形）を出す。理由が `identity-changed` のときは、報告の詳細に、注意「患者・検体の情報が違う訂正が届いています。検体の取り違えの疑いがあります。検査会社に確かめ、前の患者の結果でないと分かったら、結び付けを理由つきで取り消してください。取り消した報告を、別の患者に結び付け直さないでください（表の値は、検査会社が誤りとした値です）。」を出す（9節の「訂正を拒んだ後」の (5)）。最後の括弧は、値の表が出ている画面だけに付ける。結び付けの取消の確かめの窓は、これを短くした注意にする（取り込みメモ 13.9）。結び付けの画面（手で結び付ける）で、印のある報告を選んだときも、報告の詳細と同じ文を出し、［結び付ける］の前に読めるようにする。

### 13.13 API への頼み（architect に確かめる）と、必ず見えるもの

1. **7.3 の行と知らせに、カナ・生年月日・性別を足す**：受けた（architect の答え：#534 の issuecomment-7749495265）。7.3 の「患者を見分ける組」として、受付一覧と同じ名前・同じ形で足した（PR #835 で 7.3 を書き換えた。試験は LV-22）。足すまでの間の一時的な扱いは要らなくなったので消した。実装の PR で、7.3 の欄を足すのと LP の列・知らせの患者の行を作るのを同時に行う。
2. **7.2 の結び付けの履歴に、手で結び付けたときの理由・職員・日時を含める**（取り込みメモ 7.7 にあるなら変更なし）。13.4 の「結び付け：手で結び付けた（…理由…）」に使う。
3. 7.4 の件数は、LX のタブの名前には使わない（タブは 7.1 の `pendingCount`。患者ごとの件数）。

**1366×768 でスクロールせずに見えるもの**（体験の設計 7節に V-08・V-09 として足した）：

- V-08（LX）：タブの名前の未確認の件数、開いた報告の見出し（採取日・本日か前回か・状態・取り込めていない訂正の印・［確認済みにする］）、報告の並びの選択中の行、先頭の2項目の値と印。**例外（#1145）**：前に結び付けを取り消した検体かもしれない囲み（13.4）が出ている報告には「先頭の2項目」を当てはめない。値より先に、この患者の結果かを疑えることを優先する（HZ-528）。このとき見えるものは、取り込みメモ 13.12 の LI-V19・LI-V20（1366×768 で先頭の1項目）。検査会社の緊急の印は、報告の並びに残る。
- V-09（LP）：見出しの行（件数・緊急の印の件数・時点）、範囲の切り替え、知らせの1行、一覧の行が3行以上（知らせの1行があるとき）、選んだ行の帯（識別と［結果を開く］）。

### 13.14 実装の後に見て確かめること（画面の確認）

1. 見本と並べて、1366×768 と 1920×1080 で LX・LC・LR・LP・知らせを撮る（V-08・V-09）。
2. K-03 を通す（3手。キーボードだけでも）。確認の後に同じ報告が開いたままで、タブと左の列の件数が減る。
3. 基準範囲との比べと検査会社の印が、言葉・形・置き場で分かれ、どれにも色がない。白黒にして見分けられる（UI-4-1）。`7.40` と `0.70` が届いた文字のまま、`<0.5` はグラフに点がない（LV-20）。
4. 取り込めていない訂正の印が、値を読む場所ごとに文字で出る（確認済みの報告でも）：LX の報告の見出し・報告の並び・その上の件数の行・「これまで」の各値・「項目ごと」の縦の表とグラフの点、LR の表の列の見出し（縦にスクロールしても見える）・表のます・グラフの点と読み上げの文、LP の行、知らせ、確かめの窓、時系列。「訂正あり」も同じ場所に出る。
5. 確かめの窓を開いたまま別の端末で訂正を取り込み、［確認済みにする］で 409 の文が出て、新しい値と「未確認（訂正あり）」が出る。
6. 2つのタブで P1・P1' を開き、13.8 の通し試験。
7. 看護師・管理栄養士で LR を開き、［確認済みにする］が出ず、状態のラベルは出る。医事職員の左の列に LP・LR が出ない。
8. 知らせで、結び付けの取消の［確かめたと記録する］は窓を出し（最初のフォーカスは［やめる］）、取り込めていない訂正のほうは窓を出さない。LP の行と知らせに、同じ読みの患者の「同じ読みの患者あり」が出る。
9. 未確認の報告が2つある架空の患者（緊急の印がなく、採取日の古いほうの報告に後から訂正を取り込んだもの）で LX を開き、採取日の古いほうが開いて、報告の並びにもう1つが「未確認」で出て、タブの名前が「未確認 2」になる（13.3 の「タブを開いたときに開く報告」。LV-23）。

### 13.15 設計の前に決まっていたことと、満たす場所

下の「画面の節に必ず入れること」の各項は、次で満たす：基準範囲外の印と検査会社の印の出し分け・目標値と換算値を出さない・グラフの範囲（13.4 の項目の行と色、13.6 のグラフ）、単位の違う系列と文字の値（13.3「これまで」、13.6）、確認は開いた表示からだけ・窓の中身・送るもの・409 の文（13.5）、患者の照合の読み出し側（13.8）、「未確認（訂正あり）」「訂正あり」（13.4、13.7）、`differingFields` と理由（13.4）、左の列の件数と `overdue`（13.7）、取消の知らせの文（13.7）、取り込めていない訂正の印・知らせ・医事職員の画面の文（13.4、13.7、13.12。印を出す場所は値を読む場所ごとに 13.14 の4で照らした：13.3 の「これまで」・件数の行・項目ごと、13.6 の表のます・留めた見出し・グラフの点と読み上げ。PR #835 の臨床安全レビューの必須1）、値の文字（13.4）、7.2 の `patientId` の照らし（13.8 の LS-1）、`scope=all` と使っていない医師（13.7）、`orderedTests`（13.4）、管理栄養士の入口（13.1）。

### 13.16 この節の未決事項

1. 期間の既定（1年）と系列の並び（報告の項目の順）は【推測】。架空の流れの通し点検で見直す。
2. LX の「報告の並び」の高さ（3行）は、報告の多い患者で前の報告を探しにくい。通し点検で、LR へ移らずに足りるかを見る。
3. 処方の変わった日を検査値の表に並べる形（13.3）は入れない。入れるなら要求を足してから。
4. 体験の設計 6節の手数の目標に、F-医師-6（一覧から開いて確認済みにする。4手）を K-10 として足すかは、体験の設計の次の直しで決める。
5. 確認の取り下げ（14節の1）と、指示した医師への知らせ（14節の2）を作るときは、LX・LR の報告の見出しと LP の知らせに置く（置き場だけ決めておく）。

### 設計の前に決まっていたこと（構造の設計が画面の節に求めたもの）

画面の節に必ず入れること：

- 基準範囲外の印（`referenceComparison`）と検査会社の印（`labFlag`）を、別の見た目・別の言葉で出す。検査会社の印には「検査会社の印」と分かる言葉を添える（REQ-603 の6）。目標値の線・色分け・換算値は出さない（6.2・6.3）。グラフに検査会社の基準範囲を描くなら、点ごとの範囲で描き、範囲が点で違うことが分かるようにする。
- 単位の違う系列を同じ列・同じグラフの軸に混ぜない。`otherUnitSeries` がある系列は「単位が違う系列あり」を文字で出す。文字の値（`<0.5` など）は表に出し、グラフでは点がないことが分かるようにする。
- 「確認済みにする」はその報告を開いた表示からだけ（UI-5-9）。確かめの窓に、患者（患者番号・氏名）、採取日、検査会社、項目と値を出し、送る `resultIds`・`linkNo` は窓に出したものと同じにする。409 `lab-report-changed-since-view` のときは「確認の間に検査会社の訂正が届いた。新しい値を見てから確認する」を出して読み直す。
- 結果を開く経路（未確認の一覧、X.参照、時系列）は、共通の【患者の照合】の読み出し側（#224。`patients-ui.md` 2.2 の患者を開く口）を通し、7.1・7.2 の応答の先頭の `patientId` を開いている患者と照らし、違う応答・患者を切り替える前の遅れた応答は捨てる（HZ-006・HZ-007 の型）。
- 「未確認（訂正あり）」「訂正あり」を、表の値と一覧の行の両方に文字で出す（REQ-603 の5）。訂正前の値と前の確認は、報告の履歴（7.2）から開ける。
- 結び付けが手で・違いを理由つきで行われた報告は、確認の表示に `differingFields` と理由を出す（6.9）。
- 未確認の一覧の件数（`mine`）・使っていない医師の件数・取消の知らせの件数を、左の列に文字で出す（体験の設計 3.3）。`overdue` の行は、設定があるときだけ目立たせる。
- 取消の知らせは、前の患者の情報と取消の理由を出し、「この結果をもとに患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断する」を添える（REQ-602 の4・5）。
- 取り込めていない訂正の印（`blockedCorrection`）を、表の値のそば・報告・一覧の行・時系列・確認の窓に文字で出す（例「検査会社の訂正が届いたが取り込めていない。この値は検査会社が訂正した可能性がある。検査会社に確かめる」）。確認済みの報告でも出す。色だけにしない。`blockedCorrectionNotices` は取消の知らせと並べて左の列の件数と一緒に出し、既読の操作を付ける。理由が `identity-changed` のときは、検体の取り違えの疑いがあることと、確かめて前の患者の結果でないと分かったら結び付けを取り消すこと、取り消した報告を別の患者に結び付け直さないこと（前の値は誤りと分かっている）を、医事職員の画面（照合できなかった一覧・報告の詳細・結び付けの取消の確かめ）に出す（9節）。
- 値は届いた文字（`valueText`）をそのまま出し、数（`valueNumeric`）を文字に直して表・吹き出しに出さない（6.3 の値の表示の桁。HZ-529）。
- 7.2 の応答の先頭の `patientId` も、7.1 と同じく開いている患者と照らす（照らす相手の値は、画面が開いている患者の ID で、応答から取らない。HZ-006・HZ-007）。null（結び付けがない）なら、患者の画面では出さない。
- `scope=all`（確認する医師によらない全部の未確認）は医師なら誰でも開けるようにし、件数（`all`・`reviewerInactive`）を左の列に出す。`reviewerActive = false` の行は「確認する医師は使っていない」と文字で出す。
- 確認の窓には、指示があれば `orderedTests`（指示した検査）と届いた項目を並べて出す（HZ-526 の当座の手当て。15節）。照らして印を付けることはしない（項目の対応がないため）。
- 体験の設計 3.2 の表で検査結果の画面の職種は「医師・看護師」。この設計メモは管理栄養士も読める（REQ-603 の「誰が」、`record_history.read`）ので、画面の節で管理栄養士の入口を決める。

## 14. 未決事項

1. 確認を誤って押したときの取り消し：作らない（確認は追記だけ）。誤確認の影響は「一覧から消える」ことで、残る危険として 15節の (c) に載せる。**本番前に決める**（PR #826 の臨床安全レビューの推奨5。K-03 の3手で押しやすくなり、押し誤った結果は一覧から消えて戻らない）。M3-07 の対応の一覧と合わせて「確認の取り下げ」（理由つきの追記。確認の行を指す）を決めるのが妥当。
2. 指示した医師でない医師が確認したとき、指示した医師に知らせるか：今は知らせない（3.3）。7.2 の確認の履歴で見られる。残る危険として 15節の (b) に載せる。**本番前に決める**（PR #826 の臨床安全レビューの推奨4。複数の医師で運用するときに把握の漏れが問題になる）。知らせるなら、取消の知らせ（6.7）と同じ「行を持たず既読だけを持つ」形で足せる。
3. 拒んだ訂正（6.4 の3。識別の欄が変わった・項目が欠けた・報告日が戻った）の片付け：今は拒み、報告に印を付けて医師に知らせる（6.10）。拒んだ後に正しい結果を入れる道（報告の取消と入れ直し）と、確かめた結果として印を理由つきで閉じる操作は、まだ作らない。その間に何がどこまで残るかは 9節の「訂正を拒んだ後」の行のとおり（前の値は今の値のまま印つきで出る、確認の状態は変わらない、印は受けられる訂正が入るまで消えない、正しい値を ZERO に入れる手段はない）。片付けの形は 11節の約束で足せる。後のチケットで設計する（PM にチケットを作るよう知らせる。ADR-0050 の見直す条件）。
4. 確認した医師が使っていない医師のときの取消の知らせ・取り込めていない訂正の知らせ：その医師の一覧に残るが読まれない（取り込めていない訂正は、報告の印として `scope=all` と患者の表には出る）。確認の引継ぎ（REQ-604 の3）で、知らせも引き継ぐ形を決める。#1145 の印（`sameSpecimenUnlinked`）は、確認済みの報告を `scope=all` に出さないので、確認した医師が読まないと、ほかの医師はその報告を開くまで気づかない。`scope=all` に出すかも一緒に**本番前に決める**（PR #1166 の臨床安全 R7）。
5. 単位の大文字・小文字の違い（`mg/dL`・`mg/dl`）で系列が分かれる：正規化しない（3.4）。架空の流れで同じ検査会社の中で揺れが出たら、検査会社ごとの単位の対応の設定を検討する。
6. 未確認の一覧の並びの【推測】（緊急の印 → 古い順）と、目立たせる日数の既定なし：設定と画面の通し点検で見直す。
7. 使っていない医師の見分け（3.3）：職種の変更で医師を外した職員と、利用停止・無効の職員（#84）は見分けられる。数日の休みは表せない。休みを表すかは確認の引継ぎ（REQ-604 の3）か職員の管理の要求で決める。
8. 指示の検査と結果の項目の対応（取り込みメモ 14節の2。HZ-526）：M3-05 でも決めない（15節の HZ-526 の行）。自動で照らすには、ZERO の検査マスタの検査と検査会社の項目の符号の対応表が要り、その形は検査会社をまたぐ項目の対応（JLAC10。#64）と同じ表で決めるのが筋のため。M3-05 は、確認の窓と 7.2 に指示した検査の名前（`orderedTests`）と届いた項目を並べて出し、医師が目で見比べられるところまでにする。自動の照らしは #64 の後の項目の対応表のチケットに送る（PM にチケットを作るよう知らせる）。

## 15. 危険事象（`hazards.md` に実装の PR で書く。PR #826 の臨床安全レビューの必須3）

取り込みメモ 12節と同じ形。番号は HZ-501〜599 の領域で、同時に進むほかのチケットと重ならないよう実装の PR で振る（今の最後は HZ-529）。`hazards.md` の書き直しは実装の PR（分担は analyst）で行い、ここでは直す項目と中身を結び付ける。

実装の PR #874 で書き入れた（PR #874 の臨床安全レビューの必須 M4）。15.1 の項目はそれぞれの行を直し、15.2 の (a)〜(h) を HZ-540〜547（(a)＝HZ-540 から順に (h)＝HZ-547）、同じレビューの必須 M2（「これまで」に別の検査会社の系列の値を前の値として並べる）を HZ-548 とした。HZ-530〜539 は、栄養指導の記録（`nutrition-records.md` 12節。HZ-515〜519 と HZ-530 以降を使う予定）と重ならないよう空けた。試験の名前と、まだ確かめていないこと（LV-21・13.8 の通し試験・LP と知らせの画面など）は `hazards.md` の各行にある。

### 15.1 既存の項目で直すもの

| 項目 | 直す欄 | 直す中身 | 対策の節 | 試験 |
| --- | --- | --- | --- | --- |
| HZ-522 | 対策・確かめている試験・まだ確かめていないこと | 「違う中身はファイルごと 400 `report-changed`」を、「前のどの改訂とも違う中身は訂正として値の版で受ける。識別の欄が変わる・項目が欠ける・報告日が戻る訂正は、それぞれ 400 `report-identity-changed`・`report-item-missing`・`report-date-regressed` でファイルごと拒む。前の改訂と同じ中身は取り込み済み（古い送付で今の値を戻さない）。拒んだときは、ファイルの中の既にある報告に当たる中身の違う報告をすべて子の行に残し、その報告に『取り込めていない訂正』の印を付けて医師に知らせる」に書き換える。まだ確かめていないことに、拒んだ後に正しい値を入れる道がないこと（14節の3）と、報告に分ける前に拒んだファイルの訂正には印が付かないことを足す | 3.2、5.7、6.4、6.10、9節 | LV-6・LV-18 |
| HZ-527 | 対策・確かめている試験・まだ確かめていないこと | 「M3-05 で付け替えと使っていない医師の一覧を作る」を、「医師なら誰でも確認できる。確認する医師によらない全部の未確認（`scope=all`）を医師なら誰でも開け、確認する医師が今 `lab_result.confirm` を持たない行（職種を外した職員）を先に並べ、件数を左の列に出す。付け替えは REQ-604 の3」に書き換える。まだ確かめていないことに、#84 までは職種を外していない退職者を見分けられないこと、休みは #84 の後も表せないこと（この2つは、#84 の実装Aの PR で一覧の文を直した）、目立たせる日数の既定が値なしで、ほかの医師が `scope=all` を開かなければ見つからないこと、を書く（対策は「減らす」で、「防ぐ」とは書かない） | 3.3、6.6、7.3・7.4 | LV-10 |
| HZ-528 | 対策・確かめている試験・まだ確かめていないこと | 確認の部分を足す：確認の行は結び付けを `(link_id, patient_id)`・`(link_id, report_id)` で指し、取り消した結び付けの確認は数えず、取り消した結び付けに確認を足せない（トリガー）。結び付け直しは未確認。確認した医師に取消を既読にするまで知らせる。まだ確かめていないことから「確認（M3-05）」を消し、引用（M3-06）だけを残す | 5.4・5.5、6.5・6.7 | LV-8・LV-9・LV-16 |
| HZ-529 | 対策・確かめている試験・まだ確かめていないこと | 「不等号つきの値は文字の値で数として扱わない（グラフに点を出さず、比べは `not-compared`）」「表示は届いた文字（`valueText`）のまま。数から文字を作り直さない。数はグラフの位置と基準範囲との比べにだけ使う」を対策に足し、まだ確かめていないことから「M3-05 で決める」「表示の桁の扱いは M3-05」を消す | 6.2、6.3 | LV-2・LV-20 |
| HZ-526 | 対策・まだ確かめていないこと | 対策に「確認の窓と報告の詳細に、指示した検査の名前と届いた項目を並べて出す（照らさない）」を足す。まだ確かめていないことの送り先を「M3-05 の表示の設計」から「#64 の後の項目の対応表のチケット」に書き換える（14節の8） | 7.2 の `orderedTests`、13節 | LV-21（自動の照らしは試験なし） |
| HZ-006・HZ-007・HZ-008・HZ-010 | 対策・確かめている試験 | 検査結果の画面（LX・LR・LP・知らせ）を対象に足す：応答の先頭の `patientId` を画面が持つ開いている患者の ID と照らす、開いた回の印で遅れた応答を捨てる、LP から開くときは患者を開く口を通す、確認で送る `linkNo`・`resultIds` は窓に出した応答から取る、一覧と知らせの患者の組を組み替えない（7.3 の「患者を見分ける組」）。（PR #835 の臨床安全レビューの推奨6） | 13.8 の LS-1〜7、7.3 | LV-22・LV-23、13.8 の通し試験 |

### 15.2 新しい項目

| 仮の題 | 起こりうること・害 | 対策の節 | 試験 | まだ確かめていないこと |
| --- | --- | --- | --- | --- |
| (a) 検査会社の訂正を拒んだ後、検査会社が誤りと分かっている前の値が、今の値・確認済みのまま医師に出続ける | 取り違え（識別が変わる訂正）なら別人の値で、項目の取り下げ・報告日の戻りなら誤りの値で、医師が説明・治療を判断する（HZ-522 の「古い値で判断する」の裏側） | 3.2、5.7、6.10、9節の「訂正を拒んだ後」、13.3（「これまで」の各値・件数の行・項目ごとの表）・13.4・13.6（表のます・留めた見出し・グラフの点と読み上げ）・13.7・13.10 の文字の印 | LV-18、LV-23 | 正しい値を入れる道と印を閉じる操作がない（14節の3）。報告に分ける前に拒んだファイルには印が付かない。画面の出し方は 13節の画面の試験 |
| (b) 指示した医師でない医師が確認し、指示した医師の一覧から黙って消える | 指示した医師が、自分の指示の結果が届き確認されたことを知らないまま、次の判断（追加の検査・説明）を漏らす | 3.3 の【推測】、7.2 の確認の履歴（医師・日時） | LV-5（前に確認した医師の一覧に出ることは確かめる）。知らせはない | 指示した医師への知らせは作っていない。本番前に決める（14節の2） |
| (c) 誤って確認すると取り下げられず、一覧から消える | 医師が見ていない（見たつもりの）結果が確認済みになり、誰の一覧にも出なくなる。異常値への対応が漏れる | 6.5（確認はその報告を開いた表示からだけ、窓に患者・値を出す。13節） | LV-4（開いた表示からだけ確認できること）。取り下げはない | 確認の取り下げは作っていない。本番前に決める（14節の1。M3-07 と合わせて） |
| (d) 検査会社の印と、ZERO が基準範囲と比べた印を取り違える | 検査会社の `H` と ZERO の `within` が食い違うとき、どちらかを相手のものと読み、異常を見落とす・正常を異常と読む | 6.2（比べは1か所、印は計算し直さず別の項目）、13節（別の見た目・別の言葉） | LV-2（食い違っても両方そのまま返る）。画面の試験 | 画面の出し分けは 13節の画面の試験で確かめる |
| (e) 確認の画面を開いた後に訂正・取消・結び付け直しが届き、古い値・古い結び付けのまま確認する | 医師が見ていない値（訂正の値）が確認済みになる。取り消した結び付け・別の患者の結果を確認する | 6.5 の3〜5（ロックの下で `linkNo`・`patientId`・`resultIds` の集合を今と比べ、違えば 409 で何も書かない）、5.4 のトリガー | LV-7・LV-8・LV-16。わざと壊す確かめ（6.5 の5を外すと LV-7 が落ちる） | なし |
| (f) 一覧・知らせの行で、ある患者の患者 ID と別の患者の氏名が組み合わさる、別の医療機関の報告・知らせが出る（HZ-010・HZ-011 の型。推奨2） | 別人の結果を開いて確認する、別の医療機関の患者の情報を見る | 6.6 の行の組み立て、7節の `patient.viewed` | LV-19 | なし |
| (g) 結び付けの取消の知らせを誤って記録して消し、前の患者への訂正の連絡の判断が漏れる（PR #835 の臨床安全レビューの必須2） | 取り込めていない訂正の知らせを片付けるつもりで隣の取消の知らせを記録すると、取消をした報告は前の患者の表・時系列から消えているので、判断の入口がなくなり、別の人の検査値を本人の値として伝えたままになる | 13.7（取消の知らせの記録だけ確かめの窓。前の患者の識別と「元に戻せません」、最初のフォーカスは［やめる］。知らせを種類ごとにまとめる） | LV-23（画面の試験） | 記録した取消の知らせを後から読み直す表示はない（読み直す表示を置くなら 7.3 を広げるので architect の確かめが要る） |
| (h) 検査会社が緊急の印を付けなかった危険な値が、範囲外のほかの値と同じ見た目で埋もれる（PR #835 の臨床安全レビューの推奨7） | 例えば高いカリウムに検査会社の `HH` が付かないとき、「基準範囲より上」の1pxの枠だけになり、医師が急ぎの対応を漏らす | 13.4（色を付けない。緊急の目立たせ方は検査会社の P・HH・LL の印に任せる。ZERO 独自の閾値を持たないのは医療機器プログラムの線のため） | なし | 院内で独自の「至急の値」を持つか、検査会社からの電話連絡などの運用で補うかは医学的な判断で、オーナーの確認が要る。**本番前に見直す** |

