# 処方箋の印刷と交付（構造・データ・API）

- 状態：設計（実装の前。#541、M3-12、リスクA）。この設計メモは #541 を閉じない
- 書いた担当：architect（構造・データ・API）。画面と操作の流れは 17節に `ux-designer` が書き足す
- ADR：ADR-0056（この設計で決めた、印刷の作り方・発行の記録の持ち方・投与総量の持ち方・医療機関の情報の置き場所）
- 関連：ADR-0036・ADR-0041（処方のモジュール・マスタの版・訂正と取消）、ADR-0023（受付との連動とロックの順）、ADR-0014（医療機関ごとの設定）、ADR-0039（書き出しでマスタを参照する）、ADR-0015（医療機関の分離）、ADR-0012（監査）
- 元の設計：`docs/specs/prescriptions.md`（4.3〜4.4 の量の型と `DoseRules`、5.2〜5.3、13節の2・15、15.9 の M3-12 への申し送り）、`docs/specs/reception-insurance.md`（10節の処方箋が載せる保険）、`docs/specs/insurance.md`（4.5・7.1、12節の6）、`docs/specs/tenant-settings.md`（3.1・3.4）
- 調査：`docs/research/prescription-form.md`（#905。様式第二号の欄、記載要領、印刷の作り方の候補とライセンス）

## 1. 目的と利用場面

医師が確定した院外処方から、法令と様式（療担規則 様式第二号）の項目をそなえた処方箋を印刷し、患者に渡す（REQ-511、CASE-01 の場面10）。印刷・再発行・交付・古い処方箋の始末の履歴を残す。

| 誰が | いつ・どんな状況で | 何をする | 守ること |
| --- | --- | --- | --- |
| 医事職員 | 会計の窓口で、会計と一緒に。何人分もの紙を続けて扱い、急いでいる | 受付の院外処方を選んで印刷し、患者に渡して交付を記録する | 別の患者の紙を刷らない・渡さない。今の確定版だけを刷る。量の基準が値のそばに必ず出る |
| 医師 | 診察室で（医療機関によっては医師が刷る） | 同じ | 同じ |
| 看護師 | 医療機関の設定で許したときだけ（REQ-701 の△） | 同じ | 同じ |
| 医事職員 | 紙詰まり・汚れ・患者の紛失で、もう一度刷る | 理由を付けて再発行する | 再発行と分かる。使用期間が延びない。前の紙を使わないことが紙に書かれる |
| 医事職員 | 印刷の後に医師が処方を訂正・取消した（REQ-405 の2・4）。訂正は受付の当日とは限らない（翌日の薬局からの問い合わせで前日の処方を訂正する、など） | 受付一覧の知らせと、受付の日をまたぐ「始末の要る処方箋」の一覧（8.3）を見て、古い紙を回収するか、持ち帰った後なら薬局に連絡し、その始末を記録する。訂正なら新しい版を刷る | 古い紙と新しい紙が同時に出回ったままにしない。始末の記録まで知らせが消えない。前の日の受付の処方の訂正でも、今日の画面から見つかる |
| 医師 | 印刷の後に処方を訂正したが、新しい紙が要らないとき（薬局の問い合わせ（疑義照会）で量の変更に同意し、薬局が変えた量で調剤を済ませた後に、カルテの処方を合わせる、など） | 「この版の処方箋は出さない」を理由つきで記録する（3.13・7.7） | 要らない有効な処方箋を刷らない（二重の調剤）。刷らないまま「刷り待ち」の知らせを積もらせない |

- 端末：会計の窓口の Windows のノートPC（1366×768）と、つながったプリンター。紙は A5 を標準とする（記載要領 第1の2）。ブラウザは Chromium 系（Edge・Chrome）を主に想定する。
- 急いでいるか：急ぐ。続けて何人分も刷るので、どの患者の紙かを取り違えないことを最優先にする。

範囲の外（`prescription-form.md` 2.6 と REQ-511 の補足）：電子処方箋（国の基盤への登録、医師の電子署名）、分割指示（様式第二号の二）、リフィル、変更不可・患者希望・一部保険外療養の印、使用期間の記載（4日を超える・3日以内の指定）、残薬への対応の指示、備考の「高一」「高７」など（12節で範囲の外の欄の扱いを決める）。院内処方の薬袋・薬剤情報提供書。

## 2. 関連する要求と、この設計で満たす場所

| 要求 | 中身 | 満たす場所 |
| --- | --- | --- |
| REQ-511 の1 | 医師が確定した処方だけを印刷できる | 7.1 の手順4（今の確定版だけ・訂正中は止める）、5.4 の版への複合の外部キー |
| REQ-511 の2 | 法令・様式の項目、量の基準を値のそばに、基準を印字できない量のある処方は印刷できない | 6節の印字の規則、3.4・3.5・5.2・5.3 の投与総量、7.1 の手順5（止める理由の一覧） |
| REQ-511 の3 | 印刷した職員・日時・版が残る、再印刷は「再発行」と分かる | 5.4 の `prescription_slip`（発行の鎖）、6.6 の再発行の印字 |
| REQ-511 の4 | 訂正・取消の後に古い版を印刷できない、印刷済みなら医事職員に知らせる | 7.1 の手順4、4.3 の知らせ（受付一覧の行と、日をまたぐ一覧 8.3）、7.4 の始末、3.13・7.7 の「この版は出さない」の記録 |
| REQ-511 の5 | 交付の記録（渡した職員・日時） | 5.5 の `prescription_slip_handover`、7.3 |
| REQ-511 の6 | 記名押印・署名の扱いを医療機関ごとに設定できる | 3.11 の設定 `orders.prescription_slip.signature_mode` |
| REQ-405 の2・4 | 印刷の後の訂正・取消を知らせる、持ち帰った後の薬局への連絡 | 4.3、7.4、8.3（`prescriptions.md` 15.9 の口に判定の中身を入れる） |
| REQ-402 の10・14 | 量の基準を処方箋でも取り違えない、1回量と1日量の併記 | 6節 |
| CASE-01-R10 | 処方箋を交付した記録（印刷した職員・日時）が残っている | 5.4・5.5、12.1 の PS-01・PS-20 |
| 共通の【患者の照合】（`m3-m5-remaining-scope.md` 3節） | 本文の患者・受付と対象を照らす | 7.0 |
| 共通の受入条件（分離・認可・監査・書き出し・危険事象） | | 5節の冒頭、9節、13節、11節 |

## 3. 比べた案と選んだもの

### 3.1 印刷の作り方（ADR-0056 の決定1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. ブラウザの印刷。サーバーが印字する文字をすべて決めて返し、画面（React）はそれを A5 の型に並べるだけにして `window.print()` で刷る。印刷用の要素は印刷の直前だけ置き、刷った後（`afterprint`）に捨てる | 依存部品を足さない。日本語の文字は端末のフォントで出る。量の書き方は C# の1か所（6節）で決まり、画面は計算しない（`prescriptions.md` 4.4 の決まりと同じ）。発行ごとにサーバーの記録ができる | **採る** |
| B. サーバーで PDF を作る（QuestPDF・PDFsharp・iText） | 紙の中身がサーバーで固まる。しかし PDFsharp・iText は AGPL、QuestPDF は OSI の認めない独自ライセンスで、OSS ライセンスが未決のこのリポジトリでは区分3（OSSライセンス）に触れる（`prescription-form.md` 4節の1）。日本語のフォントを同梱して埋め込む必要もある | 採らない |
| B'. サーバーで PuppeteerSharp（MIT）が Chromium を動かして HTML を PDF にする | ライセンスは問題ないが、配布用のコンテナに Chromium とフォントを入れ、本体のプロセスの横でブラウザを動かすことになる。保守の対象と攻撃の面（外の HTML を読む部品が本体の中で動く）が増える。ADR-0007・ADR-0045 の「信頼できないものを読む部品は隔離できる形に」の考えとも合わない | 採らない |
| C. ブラウザで PDF を作る（pdfmake・@react-pdf/renderer など。MIT） | 依存部品と数 MB 以上のフォントを画面に配る。PDF の中身がサーバーを通らない | 採らない |

A の弱いところと、その受け方：

- **紙に何が出たかをサーバーは知らない。** 記録は「サーバーが印字の中身を出した（印刷の操作をした）」の記録になる。そこで、出した中身そのもの（5.4 の `content`）と要約値を発行の行に残し、紙にはその発行の番号を刷る（6.6）。紙と記録を番号で突き合わせられる。
- **印刷の設定（倍率・余白・ブラウザが足すヘッダーとフッター）に左右される。** `@page { size: A5; margin: 0 }` で余白を印刷用の要素の内側に持つ（ページの余白を0にすると Chromium はヘッダー・フッターを刷らないとされるが、一次資料では確かめていない【要確認】。実装の後に実際の印刷の画面で確かめ、出るなら画面の文言で印刷の画面の設定を案内する。12.3・17節の5）。倍率は印字の型（17節）が枠からはみ出さないことを通し試験で確かめる（12.2）。
- **開いたままの古い印刷用のページから刷り直すのを、サーバーは止められない。** 印刷用の要素は、発行の応答を受けてから `afterprint` までしか画面に置かない（17節で ux-designer が型を決める）。アプリのほかの画面を Ctrl+P で刷ると、印刷用の CSS がアプリの中身を隠し「この画面は、渡すための紙ではありません」とだけ出す。発行の応答は `Cache-Control: no-store` にする。控え（7.5）は画面で見るだけで、印刷用の CSS は控えを刷らない。残る道（印刷の画面で「PDF に保存」したファイルから後で刷る、画面を写して刷る）は止められないので、刷った紙はその発行の番号を持つ同じ紙になる、という形で残りの危険（HZ-565）に書く。
- **PDF のファイルが要るとき**（NFR-031 の「PDF など」）：今は要らない。要るときは、ブラウザの「PDF に保存」で足りるかを M3-20 で見る。試験では Playwright の `page.pdf()`（Chromium）で印刷用の CSS のページを A5 の PDF にして確かめる（12.2）。

M3-20（文書出力。療養計画書・紹介状）も同じ作り方を使う見込み（`m3-m5-remaining-scope.md` M3-20 の「先に必要なもの」）。共通にするのは「サーバーが印字の中身を決め、発行を記録し、画面は並べるだけ・印刷用の要素は刷る間だけ」の作りで、表や API は共通にしない（文書の種類ごとに版と確定の形が違う）。

### 3.2 1枚の単位

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 1回の発行＝1つの処方の今の確定版 | 発行の行が1つの版を指し、再発行・訂正の後の発行の意味が版で決まる（3.6）。同じ受付に院外の処方が2つあれば紙が2枚になる | **採る** |
| B. 1回の発行＝受付の院外の処方のすべて | 紙は1枚で済むが、1枚が複数の処方の版を指し、どれか1つの訂正で紙全体の扱いが変わる。発行の行と版の対応が多対多になる | 採らない（受付の院外の処方は普通1つで、2つになるのは医師が分けたときだけ。困ったら見直す。15節の1） |

行が A5 の1枚に入りきらないときは、サーバーが行をページに割り（ページあたりの行の数は 17節で ux-designer が決める定数）、どのページにも患者の識別・発行の番号・「N枚中M枚目」を刷る（6.7）。画面で行を割ると、はみ出した行が隠れても気づけないため、割り方はサーバーが決めて中身に残す。

### 3.3 印字の中身をどこで作り、何を残すか

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. サーバーが印字する文字（量の書き方、和暦の日付、再発行の文など）をすべて作り、発行の行に写し（`content`。JSON の文字列を `text` で持つ。5.4）と要約値を残す。画面は写しを並べるだけ | 何を刷ったかが後から分かる（医療機関の情報・保険・患者の氏名が後で直されても）。量の書き方は C# の1か所で試験できる | **採る** |
| B. 発行の行には版と保険の版などの参照だけを持ち、刷るたび・見るたびに組み立て直す | 参照の先（医療機関の情報・患者の基本情報）が変わると、同じ発行の控えが刷った紙と違って見える | 採らない |
| C. 写しを列ごとの表に持つ | 印字の行は版の行から作る派生の値で、判断の元にしない。列にしても守る値がない（量の値・単位・基準の正本は版の行で、DB の制約がかかっている） | 採らない |

写しは正本ではない。量・単位・基準の正本は版の行（`prescriptions.md` 5.3）のままで、写しを読んで処方や会計に使う道は作らない。写しを JSON の文字列で持つのは、取り違えると危ない値を型で持つ決まり（CLAUDE.md）の例外ではなく、出した書面の記録だから（`record-quotations.md` の「値の写し」と同じ考え。ADR-0052）。写しを作る前の値は型で受け渡す。

写しの持ち方と要約値（コードレビューの M2）：

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. `content` を `text`（発行のときに直列化した JSON の文字列そのもの）で持ち、要約値はその文字列の UTF-8 のバイト列の SHA-256 にする | DB も書き出しも文字列を書き換えないので、どこで作り直しても同じ値になる。正規化の部品が要らない。後で電子署名を付けるときも、このバイト列に署名すればよい（3.11） | **採る** |
| B. `content` を `jsonb` で持ち、決まった正規化（RFC 8785 の JCS など）で要約値を作る | jsonb は保存のときに空白を落とし、項目の順を保たず、数を `numeric` の書き方で出す（2026-12-17、PostgreSQL 17 の文書 8.14 の冒頭と 8.14.1 で確かめた。例：`{"bar": …, "balance": …, "active": …}` が `{"bar": …, "active": …, "balance": …}` になり、`1.230e-5` が `0.00001230` になる）。発行のときの直列化と、DB から読み戻した値の直列化を同じにする正規化の部品が要り、数の書き方などで食い違いうる。正規化を後で変えると、残した要約値と署名が全部合わなくなる | 採らない |

写しの中を DB で探す用途はない（読むのは控えと書き出しだけ）ので、`jsonb` の利点は要らない。DB は `CHECK (content IS JSON OBJECT WITH UNIQUE KEYS)`（PostgreSQL 17 の文書 9.16 の表 9.48 で確かめた述語）で、JSON のオブジェクトであることだけを確かめる。中身の形は書き出しの取り込みでアプリが確かめる（13節）。

### 3.4 投与総量の持ち方（注射薬・外用薬。`prescription-form.md` 3節の2 (a)。ADR-0056 の決定3）

記載要領 第5の7(2)：分量は、内服薬は1日分量、内服用滴剤・注射薬・外用薬は投与総量、屯服薬は1回分量。今の処方の行は投与総量を持たない（`prescriptions.md` 13節の2）。糖尿病内科で中心になるインスリンも、今のままでは「1日量 ○単位・28日分」だけが刷られ、薬局が交付するキット・本の数を決められない。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 医師が投与総量を入れる。処方の行に「投与総量」の数値と単位を、1回量・1日量とは**別の型・別の列**で持つ。単位は、薬ごとにマスタが持つ「投与総量に使える単位」（キット・本・g・枚など）だけ。**投与経路が注射・外用の薬の行は、投与総量がないと中身が揃わない（確定・印刷できない）** | キット・本の数は、1日量×日数だけでは決まらない医師の判断（空打ち、使い始めの廃棄、残薬）。値・単位・基準を型と外部キーで守れる（REQ-402 の2・10 と同じ形） | **採る** |
| B. 1日量×日数と包装の規格（1キット＝300単位など）から計算する | 端数の切り上げ・使い始めの廃棄の規則をソフトが決めることになり、決めた規則の誤りが全員の処方に出る。時点ごとの量やスライドの処方で計算が成り立たない | 採らない |
| C. 量の型の `DosePer` に `Total` を足す | 投与総量は1回量・1日量と並ぶもう1つの「基準」ではなく、用法及び用量（1回量・回数・日数）とは別に要る量。`DosePer` に入れると、1回量の代わりに投与総量だけを入れた行が作れ、用法及び用量の1回量が欠ける | 採らない |
| D. 印刷のときに投与総量を入れ、処方の版には持たない | 医師の確定していない量が処方箋に載る。確定した版と紙が食い違う | 採らない |

型：Orders の公開の型に `readonly record struct TotalQuantity(DoseAmount Amount, TotalUnitCode Unit)` を足す（基準は常に製剤量。`DoseQuantity` と別の型にして、1回量・1日量の引数に投与総量を渡す誤りをコンパイルで止める）。`TotalUnitCode` は `DoseUnitCode` と同じ書式の別の型。

どの薬に要るか（臨床安全の S3・R6、コードレビューの補足）：行が指す薬の行（`orders.drug`。行の `drug_release_id` の版）の**投与経路 `route` が `injection`（注射）か `external`（外用）なら要る**。`route` は今のマスタの表にあり、CHECK で `oral`・`injection`・`external` に限られている（`20261208040000_InitialOrders.cs`。2026-12-17 にコードで確かめた）。古い版（2026.12.1〜.3）のインスリンの行も `route = injection` なので、古い版を指す確定版も「要る」と判定され、黙って内服の書き方で刷られない。

| 判定の案 | 採否 |
| --- | --- |
| 行の版の `drug_total_unit` に、その薬の行があるか | 採らない。投与総量の単位は新しい版（2026.12.4）にだけ足すので、古い版を指すインスリンの確定版が「要らない」と判定され、印刷で止まらずに「1日分量 18単位」と刷られる（臨床安全の S3）。マスタの取り込みで単位が抜けた注射・外用の薬も、黙って内服の書き方になる（R6） |
| その薬コードの今の版に単位があるか | 採らない。今の版から消えた薬・抜けた薬で同じ穴が残る |
| 行の版の薬の `route` | **採る**。どの版にもあり、抜けると CHECK で読み込めない。抜けても「要る」の側に倒れる（単位がなければ揃わず、確定・印刷が止まる。止まる向きの誤り） |

DB の制約では「要る」を守れない（別の表の値で決まる）ので、アプリが保存（`complete` の判定）・確定・印刷の3か所で、同じ1つの関数で確かめる。DB が守るのは「あるならその薬に使える単位・桁で、値・単位・桁が揃っている」まで（5.3）。

- 今の確定版でインスリンの行に投与総量がない処方（古い版 2026.12.3 を指す行を含む）は、印刷で止まり（7.1 の `total-quantity-missing`）、医師が訂正（`prescriptions.md` 15節）で今の版の薬を選び直して投与総量を足す（古い版の薬の行には投与総量の単位がないので、古い版を指したままでは揃わない）。
- マスタの読み込みの確かめ（R6）：新しい版のファイルで、`route` が注射・外用なのに `totalUnits` が空の薬があれば、読み込みを拒む（`master-total-units-missing`。薬の符号を出す）。今の版のファイル（2026.12.1〜.3）は要約値を変えないため対象の外にする（ファイルの `version` の値で決める。中の注射の薬は、古い版の行として揃わず止まる）。拒むのは、**読み込むとき**（運用者の `--load-master` と開発の種まき）だけ。引っ越し・復元の取り込みでは拒まない：一度受け付けた原本が後の版で拒まれると、その医療機関を移せなくなるため（#1668。`order-master-loading.md` 4.3・4.4節）。取り込んだ版に単位のない注射・外用の薬があっても、その行は揃わず、確定・印刷が止まる。
- 次の変更への申し送り（臨床安全の R9。M3-12b の受入条件に入れる）：2026.12.4 を読み込む前の環境（取り込み先がその版を持たない、など）では、注射の処方をどれも確定できなくなる（止まる向きで安全側だが、インスリンを処方できない）。12.4 を同じ配布物に入れて起動時に読み込むこと、読み込まれていないときの `total-quantity-missing` の応答と文言で「マスタの更新が要る」と分かること（医師が原因を取り違えて訂正を繰り返さない）を、M3-12b の受入条件にする。
- 内服用滴剤（記載要領では投与総量）は、今の `route` では内服と見分けられない。足すときに、マスタの薬に「投与総量が要る」の区分を足すか、剤形の列を足すかを決める（15節の8）。

架空のマスタ：新しい版（`zero-fictional-master-2026.12.4.json`）で、`ZX0101`・`ZXI001`（架空インスリン注）に投与総量の単位 `kit`（キット、桁0）を足し、外用の架空薬（軟膏 `g` 桁1、貼付剤 `sheet` 枚 桁0）を足す。名前は実在の製品名にしない。古い版の行を指す処方の行は今の版でないので、確定で止まる今の決まり（`prescriptions.md` 6.3 の手順5）のまま。

医師が入れた投与総量が、1日量×日数に対して足りない・多すぎる（例：1日18単位×28日分に1キット）ことは、計算しない設計（案 B を採らない）のため、ソフトは止めない。守りは医師の確定前の確認で、確定前の確認（`review`）に投与総量を1日量・日数の隣に並べる（7.6。臨床安全の R5。残りの危険として HZ-114 に書く。11節）。

### 3.5 屯服の分量（`prescription-form.md` 3節の2 (b)）

屯服（用法の1日の回数がない＝頓用。`orders.usage.times_per_day IS NULL`）は、分量を1回分量で書く。

- 印字：分量の欄に「1回分量」、用法及び用量に1回量・用法の名前（「頓用 痛いとき」）・回数（「10回分」）。1日量は刷らない（求められていない。決まらない）。
- 印刷できないもの：頓用で量を1日量（`per = daily`）で入れた行（1回量に換算できない。`DoseRules.OnceFromDaily` が `usage-has-no-daily-count`）、頓用を日数で出す行（何回分か分からない）。どちらも 7.1 で止める。
- 入力でも止める：保存で、頓用の用法に1日量の量を入れた行は 400 `as-needed-requires-once`、頓用の用法に日数（`duration.kind = days`）を入れた行は 400 `as-needed-requires-times` にする（`prescriptions.md` 6.7 に足す）。今の架空のマスタの頓用は回数で出す（`duration_kind = times`）ので、後者は新しいマスタの誤りを拾う守り。

### 3.6 再発行・訂正の後の発行・古い処方箋の始末（ADR-0056 の決定2）

起こること：同じ処方の紙が2枚以上出回ると、2つの薬局で二重に調剤されうる（電子処方箋の運用通知も、紙に出し直すときは重複して調剤されないようにと書く。`prescription-form.md` 2.6）。再発行の書き方の決まりは一次資料に見つからなかった（同 2.3）ので、次は設計の選択【推測】である。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 処方ごとに発行を番号の鎖（第1回、第2回…）で追記だけの表に持つ。2回目以降はすべて「再発行」と刷り、理由の区分を要る項目にする。版が変わった後の発行は区分 `correction`（訂正後）。**古い版の紙**（訂正・取消で今の確定版でなくなった版の発行。同じ版の再発行で置き換わっていた紙も含む。4.3 の優先の順）は、「回収した」か「薬局に連絡した」の**始末の記録**ができるまで、受付一覧と日をまたぐ一覧（8.3）に知らせを出し続ける。同じ版の再発行は、前の紙について紙に「前の処方箋を使わない」文を刷る | 発行の順と版の関係を DB の外部キーと CHECK で守れる（5.4）。知らせの消え方が「始末したと職員が記録した」に結び付き、訂正後の紙を刷っただけで古い紙が出回ったまま知らせが消えることがない | **採る** |
| B. 再発行のとき、前の紙を「無効にした」と記録すれば足りるとする（始末の記録を分けない） | 紙は手元にないことが多く（患者の紛失、持ち帰り）、記録しても薬局の側の紙は無効にならない。記録が実態を言い当てない | 採らない |
| C. `prescriptions.md` 15.9 の2の文言どおり「再発行か回収の記録」で知らせを消す | 訂正後の紙を刷っただけで、患者が持ち帰った古い版の紙について薬局への連絡の記録がないまま知らせが消える（REQ-405 の4 が残る） | 採らない（15.9 の2 をこの節で置き換える。16節） |

同じ版の再発行では始末の記録を求めない（求めるのは版が今でなくなった発行だけ）。同じ版の紙が2枚出回っても中身は同じで、二重の調剤の危険は残るが、紙の「再発行」の文と番号で薬局が気づく形にとどめる（残りの危険 HZ-561。電子処方箋の重複の確かめのような仕組みは紙にはない）。理由の区分が `lost`（紛失）のときは、7.1 の応答と画面で「前の紙が見つかったら使わないよう患者に伝える」を示す（17節）。

この残りの危険は、設計の判断として受け入れる（臨床安全のレビューの確認事項。オーナーの判断の区分3には当たらない。紙の処方箋の性質上、薬局の側の紙をソフトで無効にする道がなく、始末を求めても、紛失した紙については「回収した」と書けず、「薬局に連絡した」もどの薬局か分からないため実態と合わない）。ただし、同じ版で置き換わった紙も、その後に処方が訂正・取消されたら始末の対象に戻す（4.3 の優先の順。紛失したと思われた紙が誤った量のまま出回りうるため）。紛失による再交付の保険の扱い（請求の区分）は一次資料で確かめていないので、調査に回す（15節の12）。

### 3.7 交付年月日と使用期間

記載要領：交付年月日は「患者に処方箋を交付した年月日」、使用期間は交付の日を含めて4日以内なら書かない（`prescription-form.md` 2.3・2.5）。

- 新しい版の最初の発行（第1回と訂正後）：交付年月日は発行した日（医療機関の地域の日付。Asia/Tokyo）。
- 同じ版の再発行：交付年月日は、その版の最初の発行の交付年月日のまま（再発行で使用期間を延ばさない。延ばすと元の紙と新しい紙が同時に使える期間が延びる）。DB の CHECK で守る（5.4）。
- 再発行の日が、その交付年月日から数えて4日を過ぎていれば（式：`発行の日 > slip_date + 3日`。交付の日を含めて4日なので、`slip_date + 3日` の4日目は過ぎておらず、`slip_date + 4日` の5日目から過ぎている）、発行の応答と、発行の前の一覧（8.1）の処方ごとの項目に `usePeriodElapsed: true` を返し（#996。判定は1つの関数に出し、両方から呼ぶ）、画面は**発行の前に**「使用期間を過ぎています」と示す（17.4）（刷ることは止めない。止めるかどうかを決めるのは医師で、医師は新しい処方を出す）。4日はシステムの値（法令の原則）で、医療機関の設定にしない。
- **前の日の受付の処方を、初めて刷るとき**（#996。PR #1046 の臨床安全の S3）：交付年月日は今日になり、紙に「再発行」の印も付かない。何か月も前の処方でも、薬局でそのまま使える処方箋になり、薬局も古い処方と気づけない。画面は発行の前に注意を出し、医師に確かめたことのチェックを求める（17.3）。刷ることは止めない（前の日の夕方に刷り忘れた紙を翌日に出す場面が残る）。条件の判定はサーバーの1か所で行い、8.1 の `firstSlipAfterServiceDate` で返す。
- 使用期間の欄は刷らない（空欄＝4日以内）。4日を超える・3日以内の指定は範囲の外（15節の4）。
- 発行の日と交付の記録（7.3）の日が違ってもよい（刷った翌日に渡す）。交付の記録は実際に渡した時刻を残し、紙の交付年月日は書き換えない。

### 3.8 訂正中の処方の印刷（`prescriptions.md` 15.9 の2 で M3-12 に回された問い）

訂正の下書き（版2以降で、確定も破棄もしていないもの）がある処方は**印刷を止め、刷っておいた紙の交付の記録も止める**（どちらも 409 `correction-in-progress`。書き手の職員の ID だけを返す）。会計連携の送信を止めたのと同じ理由（`prescriptions.md` 15.3 の3。医師が誤りと分かった版を、印を見落として渡さない）。刷ってから訂正の下書きができることがあるので、渡す場面（交付。7.3）にも同じ止めを置く（臨床安全の S5）。画面は交付の操作のときに「医師が訂正中です。渡さずに医師に確かめてください」を示す（17節）。医事職員は医師に訂正の確定か破棄を頼む。

発行の**送り直し**（応答が届かず、同じ `requestId` でもう一度送る。7.1 の手順3）も、送り直すまでの間に訂正の下書きができていれば同じように止め、写しを返さない。行はもうできているが、写しを返せば、医師が誤りと分かった版の紙がそこで刷られるため（PR #1015 の臨床安全の S1・動作確認の M1）。409 には、発行は済んでいると分かるよう、その発行の回・日時・職員を付ける（18節の2）。訂正が破棄されれば、同じ `requestId` の送り直しで同じ写しが返る。確定すれば 409 `slip-not-current` になる。

交付の記録を止めても、事実を後で書けなくなる罠にはしない：訂正の下書きが破棄されれば紙は `current` に戻り、交付を記録できる。訂正が確定すれば紙は `outdated` になり、渡していてもいなくても始末（回収か薬局に連絡）を記録できる（7.4。交付の記録は要らない。S2）。止めを無視して渡してしまったときも、確定の後は始末の知らせが出る。書き手が不在で止まり続ける残りは HZ-141 の既存の残り（HZ-124 と同じ）に足す。

### 3.9 保険の載せ方（`reception-insurance.md` 10節。HZ-013・HZ-014・HZ-145 の続き）

処方箋に載せる保険は、**処方の受付の今の保険の選択**の版（位置0の主保険、位置1〜の公費）。Reception に公開の読み `IEncounterInsuranceSelectionReader`（`reception-insurance.md` 10節の形）を足し、Orders が受付の ID で読み、Patients の `IPatientInsuranceDirectory.CheckVersionsAsync(処方の患者, 版)`・`GetVersionAsync` で中身を読む（患者と組でしか引けない口。別の患者の版は「ない」）。

| 受付の選択 | 扱い |
| --- | --- |
| 選択の行がない（選んでいない） | 印刷を止める（409 `insurance-not-selected`）。黙って空の保険で刷らない |
| 空の組を選んだ（保険なしと選んだ） | 保険の欄を空にして刷る（公費・保険の欄は空欄でよい。記載要領 第1） |
| 公費だけの組（位置0の主保険がない。Reception は位置0を欠く組を許す。DB の CHECK は位置と種類の組だけで、取り込みの確かめ（`ReceptionPortability.cs` の (B)）も位置0を求めない。2026-12-17 にコードで確かめた） | 保険者番号・被保険者の記号・番号の欄と区分（被保険者・被扶養者）を空にし、公費の欄だけを刷る。写しの `insurance.main` は `null`（6.8） |
| 選んだ版が今の版でない・件が取り消された | 止める（409 `insurance-selection-stale`）。受付で選び直す |
| 選んだ版がその処方の患者のものでない（`CheckVersionsAsync` が「その患者の版でない」） | 止める（409 `insurance-patient-mismatch`）。Reception の DB の外部キーで受付の患者と選択の患者は同じなので、普通は起きない。起きたら、発行の書き込み（7.1）のときだけ取り違えの未遂として拒否の記録を残す（一覧の `blockers` を読むとき（8.1）は記録しない。読み直しの回数だけ記録が積もり、本当の未遂が埋もれるため。セキュリティの R3） |
| 公費が3つ以上 | 止める（409 `insurance-too-many-public-expenses`）。様式の公費の欄は2つ（第1公費・第2公費）。3つ以上は範囲の外（15節の5）。位置1を第1公費、位置2を第2公費に入れる（公費の位置は1から欠けずに続く。`ReceptionPortability.cs` の (B) の確かめ） |
| 交付年月日が保険の有効期間の外（`InsuranceValidity.On` が `NotYetValid`・`Expired`） | 刷ることは止めず、発行の応答と、発行の前の一覧（8.1）の処方ごとの項目に `insuranceOutOfPeriod` を返し、画面が示す（M3-01 の「選ぶことは止めない」と同じ） |

発行の行には、使った選択の番号と、主保険・第1公費・第2公費の版の ID を別々の列で残す（5.4。位置を列で表すので、公費だけの組と主保険だけの組を取り違えない。コードレビューの R1）。刷った後に保険が直された・取り消されたことは、発行の一覧（8.1）で `insuranceChangedSincePrint` として読むときに決めて示す（受付一覧の知らせにはしない。保険の訂正は確かめ待ちの一覧と会計連携の対応で既に知らせる。HZ-014）。

### 3.10 医療機関の情報の置き場所（ADR-0056 の決定4。`insurance.md` 12節の6）

様式の「保険医療機関の所在地及び名称」「電話番号」「都道府県番号」「点数表番号」「医療機関コード（7桁）」を持つ所が今ない（`prescription-form.md` 3節の1）。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. Access に、医療機関の届け出た情報の版の表 `access.facility_profile_version`（医療機関で分ける、追記だけ）を置き、公開の読み `IFacilityProfileDirectory` と管理者の API・書き出しの部分も Access に置く | 医療機関の運用の台帳（職員・権限の設定）と同じく管理者が書く情報で、Access には医療機関で分ける DB の文脈（行単位のセキュリティの効く `AccessDbContext`）、操作 `settings.read`・`settings.update` と仮の設定の口（`/api/settings`。`PermissionSettingEndpoints.cs`）、取り込みの職員の確かめ（`IPortableStaffCheck`）が既にある。新しい分離の仕組みを作らずに済む。処方箋のほかに文書（M3-20 の紹介状。Records）・FHIR（保険医療機関コードの OID。`fhir-interchange.md` 3.4。FhirApi）も使い、Orders・Records・FhirApi・CareSupport はどれも Access を参照できる（依存の向き） | **採る** |
| A'. Tenancy に表と読みの口を置く（最初の案） | Tenancy は Access を参照できない（Access が Tenancy を参照する。`ModuleStructureTests.cs` の `AllowedReferences`）ので、権限の確かめ（`RequireOperation`）と取り込みの職員の確かめ（`IPortableStaffCheck`）を Tenancy に置けない（コードレビューの M1）。表と読みの口は Tenancy、API と取り込みは Access と分けると、Access が Tenancy の書きの口を呼ぶ形で作れるが、ログインの前の入口が使う医療機関で分けない文脈（`TenancyDbContext`）の横に、医療機関で分ける文脈を新しく作ることになる（コードレビューの M3）。分離の仕組みを1つ増やす割に、得るものは置き場所の名前だけ | 採らない |
| B. 医療機関ごとの設定（`tenant-settings.md` の (A)）に持つ | 設定は自由な文字列を持たない決まり（同 3.4）。名称・所在地は自由な文字列で、版を辿りたい | 採らない |
| C. Orders の表に持つ | 文書（Records か Documents）が Orders を参照できず、同じ情報を二重に持つことになる | 採らない |

- 書けるのは `settings.update` を持つ職員（管理者）。点数表番号は医科の `1` に固定し、持たない（この試作は医科だけ）。
- 情報がない医療機関では印刷を止める（409 `facility-profile-missing`）。
- 発行の行には、使った版の ID を残す（5.4。後で住所が変わっても控えは刷った紙のまま）。
- 表は Access の今の医療機関で分ける DB の文脈に足し、分離の目録の試験に載せる。Access は使わない時点（ログインの前）の経路では読まない（読み手は処方箋の発行と管理者の画面だけで、どちらもログインの後）。
- 設定のモジュール（ADR-0014）ができたときも、この表は動かさない（設定ではなく医療機関の届け出た情報の台帳のため。API の置き場所 `/api/facility-profile` も変えない）。
- 「医療機関の分離」と「監査」の仕組みに新しい表と操作を足すので、この部分のチケット（14節の M3-12a）はリスクAとする（セキュリティの M1、コードレビューの M3）。

### 3.11 記名押印・署名（REQ-511 の6、Q-16、OQ-15）

医療機関ごとの設定 `orders.prescription_slip.signature_mode`（区分 `Operation`。列挙）：

| 値 | 刷るもの |
| --- | --- |
| `seal`（既定） | 確定した医師の氏名を刷り、その右に押印の枠（「印」）を刷る。医師が紙に押印する（記名押印） |
| `signature` | 氏名を刷らず、署名の欄だけを刷る。医師が紙に署名する |

- 印影の画像を刷る選択肢は作らない。押印に代えてよいかを一次資料で確かめられていない（`prescription-form.md` 2.5【要確認】）。実在の患者に使う前の判断（区分3「実在の患者に使い始めること」）に残す（15節の6）。
- 刷る氏名は、確定した版の `finalized_by` の職員の表示名（Access の `IStaffDirectory.GetDisplayNamesAsync`）。表示名が保険医の登録の氏名と同じであることは運用の前提（15節の7）。
- 発行の行に、使った値（`signature_mode`）を残す。
- 電子署名（HPKI）は作らない（NFR-064、OQ-15）。後で署名を付けるときは、写しの文字列（`content`。DB も書き出しも書き換えないバイト列。3.3）とその要約値（`content_sha256`）に署名する形で足せる。

### 3.12 様式にあって試作で持たない欄

様式の欄は印字の型（17節）にすべて置くが、次は値を刷らない（空欄・印なし）。空欄の意味が法令上の既定（後発医薬品への変更可、リフィルでない、使用期間4日以内、残薬は指示なし）と同じになる欄だけを空欄にする。

| 欄 | 空欄の意味 | 持たない理由と残り |
| --- | --- | --- |
| 変更不可（医療上必要）・患者希望 | 変更してよい・銘柄の希望なし | 処方の項目にない。足すときは保険医署名欄の扱いと一緒に（15節の3） |
| 一部保険外療養（2027-03-01 施行の様式） | ― | 今の様式（2026-06-01）で刷る。施行の前に様式の版を足す（15節の2） |
| リフィル可（回） | リフィルでない | 範囲の外 |
| 処方箋の使用期間 | 交付の日を含めて4日以内 | 3.7 |
| 残薬への対応の指示 | 指示なし | 範囲の外 |
| 備考の「６歳」「高一」「高７」「高８」「高９」、麻薬の免許番号、14日を超えた理由など | ― | 負担の区分を記録していない（`insurance.md` 12節の1）。備考には補足（行の `note`）と再発行の文（6.6）だけを刷る。15節の3 |

### 3.13 訂正の後の版の紙を出さない記録（臨床安全の S6。ADR-0056 の決定2）

`NewVersionPending`（訂正の後の版をまだ刷っていない。4.3）を消す道が「その版を刷る」だけだと、新しい紙が要らない訂正で困る。典型は疑義照会：医師が刷った処方について薬局から問い合わせがあり、医師が電話で量の変更に同意し、薬局は変えた量で調剤を済ませた。翌日、医師がカルテの処方を訂正して版2を確定する。版1の紙は薬局にあり、医事職員は「薬局に連絡した」で始末する（`SettlementRequired` は消える）。しかし版2の紙は誰も要らない。

- 刷らせると：誰も要らない有効な処方箋（区分 `correction`、交付年月日は今日）が1枚でき、患者に渡ると同じ薬がもう一度調剤されうる（二重の調剤。HZ-561）。刷った紙は `current` で、システムからは正しい状態に見える。
- 刷らずに置くと：件が 8.3 と受付一覧に残り続ける。疑義照会での訂正は珍しくないので件が積もり、本当に始末の要る件（古い紙が患者の手元にある）が埋もれる（S1 の守りが効かなくなる）。

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 「この版の処方箋は出さない」を、**医師が**理由の区分つきで、処方の版ごとに追記だけの表（5.8）に記録する（7.7）。`NewVersionPending` の条件に「今の確定版に出さないの記録がない」を足す。後で刷ることは止めないが、刷るときは記録を見たと確かめさせる（7.1 の手順4の `slip-waived`） | 新しい紙が要るかは、薬局と話した医師の判断（変えた量で調剤が済んだか、患者に紙を渡すか）。知らせの条件が履歴の事実（版と記録）だけで決まる（`lessons.md` の PR #903 の教訓）。訂正の確定の口（`prescriptions.md` 15節）を変えずに済む | **採る** |
| A'. A と同じ記録を、訂正の確定の本文の項目（「処方箋を出し直す・出し直さない」）で受ける | 確定のときにはまだ分からないことがある（患者が帰った後に薬局から連絡が来る）。確定の後に決めるには結局別の口が要り、口が2つになる。確定の口（`prescriptions.md`）の本文と冪等キーの比べを変えることになる | 採らない（画面は、`printedSlipAffected` が真の訂正の確定の直後に、7.7 を呼ぶ確かめを出してよい。17節の問い6） |
| B. 医事職員も記録できる（権限 `prescription.print`） | 医事職員は薬局と医師の間の合意を知らないことが多い。誤って記録すると、患者が処方箋なしで帰る（HZ-561 の「訂正の後に新しい版を刷らず」）。医事職員は 8.3 の件を見て医師に頼めばよい | 採らない |
| C. 知らせを職員が手で消す（理由なし、版によらない） | 何をもって消したかが残らない。次の訂正（版3）の知らせまで消える | 採らない |

- 記録は**版ごと**。版2に出さないの記録があっても、その後に版3へ訂正すれば、版3について改めて知らせる（新しい訂正は新しい量の誤りのことがあり、紙が要るかを医師がもう一度決める）。
- 記録できるのは、そのとき `NewVersionPending` が真の処方の、今の確定版だけ（一度も刷っていない処方・刷った版のままの処方には記録しない。7.7）。
- 古い版の紙の始末（`SettlementRequired`）は、この記録では消えない（版1の紙の始末は医事職員が 7.4 で記録する）。
- 記録の誤り（出さないと記録したが、実は紙が要った）の害は、患者が処方箋なしで帰ることで、患者か薬局からの問い合わせで気づく（紙はいつでも刷れる）。記録を取り消す道は作らず、刷ることで足りる（刷ると最後の発行の版が今の版になり、知らせの条件から外れる）。

## 4. モジュールと責任

### 4.1 受け持ち

| モジュール | 受け持つこと |
| --- | --- |
| Orders | 投与総量（マスタの表、行の列、型、保存・確定の確かめ、写す・訂正で写す）。処方箋の発行・交付・始末の表と API、訂正の後の版の紙を出さない記録（3.13）、印字の規則（6節）、印刷できるかの判定、受付一覧への知らせの判定（`IPrescriptionSlipState` の中身）、日をまたぐ始末の要る処方箋の一覧（8.3）。設定 `orders.prescription_slip.signature_mode` |
| Reception | 公開の読み `IEncounterInsuranceSelectionReader` を足す。`EncounterOrderState` に `SlipSettlementRequired` を足し、受付一覧の行に `prescriptionSlipSettlementRequired` を足す |
| Access | `access.facility_profile_version`、公開の読み `IFacilityProfileDirectory`、管理者の API（`/api/facility-profile`）、書き出しの部分（3.10）。操作 `prescription.print`・`prescription.print.view`・`settings.read`・`settings.update` と設定 `staff.prescription_print_roles` は既にある。`IStaffDirectory` を使う |
| Patients | 変えない（`IPatientDirectory`・`IPatientInsuranceDirectory`・`InsuranceValidity` を使う） |
| Tenancy | 変えない |
| Audit | 操作の種類と対象の種類を足す（9.2） |
| 画面 | ux-designer が 17節を書く |

`m3-m5-remaining-scope.md` 6.2 は M3-12 の「触る」を Orders だけ（Patients は使うだけ）としていたが、この設計で Reception（公開の読みと型）と Access（新しい表）にも触る。PM は組を見直す（14節で分け方を示す）。

依存の向き：Orders → Access・Reception・Patients は今の `AllowedReferences` の中（`ModuleStructureTests.cs`。2026-12-17 にコードで確かめた）。Access は今のまま（Kernel・Audit・Tenancy）で、新しい参照を足さない。`AllowedReferences` は変えない。

### 4.2 足す公開の口

| 口 | 定める | 実装する | 中身 |
| --- | --- | --- | --- |
| `IEncounterInsuranceSelectionReader`（新） | Reception | Reception | `Task<EncounterInsuranceSelectionSnapshot?> GetCurrentAsync(EncounterId, CancellationToken)`。選択の行がなければ `null`。あれば選択の番号（`Sequence`）と中身（位置・種類 `InsuranceKind`・`InsuranceId`・`InsuranceVersionId`）。患者の識別情報と保険の番号は持たない（番号は Patients の口で患者と組で読む）。BillingLink の組合せ番号の送信（`reception-insurance.md` 10節）も後で同じ口を使う |
| `IFacilityProfileDirectory`（新） | Access | Access | `Task<FacilityProfile?> GetCurrentAsync(CancellationToken)`（今の医療機関（`ITenantContext`）の今の版。なければ `null`）、`Task<FacilityProfile?> GetVersionAsync(FacilityProfileVersionId, CancellationToken)`（別の医療機関の版は行単位のセキュリティで見えず `null`） |
| `TotalQuantity`・`TotalUnitCode`（新しい型） | Orders | ― | 3.4 |
| `EncounterOrderState`（型を変える） | Reception | Orders | `SlipSettlementRequired` を足す。`SlipReissueRequired` の意味を 4.3 に決める |
| `IPrescriptionSlipState`（Orders の中の口。形を変える） | Orders | Orders | 今の `ReissueRequiredAsync`（処方の ID の集合を返す）を `Task<IReadOnlyDictionary<Guid, PrescriptionSlipFlags>> ReadAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken)` に置き換える。`PrescriptionSlipFlags(bool SettlementRequired, bool NewVersionPending)`（4.3）を1回の読みで返し、受付一覧の組み立て（`PrescriptionStore` の受付の集まりの読み）が2回読まないようにする（コードレビューの R4）。値がない処方は結果に含めない。今の実装 `NoPrintedPrescriptionSlips` を置き換える。訂正の確定・取消の応答の `printedSlipAffected` は、今は `ReissueRequiredAsync` で求めているが、この口でなく「その操作で `outdated` になった発行があるか」（4.3）を操作の中で数える形に置き換える（`NewVersionPending` が立つだけで真にしないため） |

### 4.3 受付一覧への知らせの判定（`prescriptions.md` 15.9 の口の中身）

発行の状態（読むときに決め、行に持たない。ADR-0023 の決定3）。**上から順に当て、最初に当たったものにする**（臨床安全の S4。1つの紙が2つ以上に当たるときの優先を決める）：

| 順 | 状態 | 条件 |
| --- | --- | --- |
| 1 | `settled`（始末した紙） | 始末の記録がある |
| 2 | `outdated`（古い版の紙） | 発行の版が今の確定版でない（訂正で置き換わった）か、処方が取消された。**同じ版の再発行で置き換わっていた紙（下の `replaced`）も、その後に訂正・取消があればここに入る** |
| 3 | `replaced`（再発行で置き換わった紙） | 同じ版のより後の発行がある（版は今の確定版のまま） |
| 4 | `current`（今の紙） | 上のどれでもない（版が今の確定版で、取消されておらず、より後の発行がなく、始末の記録がない） |

`outdated` を `replaced` より先にするのは、訂正が量の誤りのことがあり、紛失したと思われていた紙（`lost`）も含めて、出回りうる古い版の紙はどれも始末の判断の対象にするため。`print_failed`・`damaged` で置き換わった紙が訂正の後に `outdated` になったときは、手元で破棄した事実を「回収した（`retrieved`）」で記録する（7.4）。

処方ごとの印（`PrescriptionSlipFlags`。4.2）：

- `SettlementRequired`：その処方に `outdated` の発行が1つでもある。意味は「古い版の紙が出回りうる。回収か薬局への連絡を記録するまで消えない」。**交付の記録の有無によらない**（臨床安全の S2。交付の記録は任意（REQ-511 の5）なので、記録がないことは「渡していない」を意味しない）。どの紙に交付の記録があるか（`handover`：`recorded`・`not-recorded`）は一覧（8.1・8.3）で紙ごとに返し、画面は記録がある紙を「患者が持ち帰りました。薬局に連絡してください」、ない紙を「交付の記録がありません。紙が手元になければ薬局に連絡してください」と分けて示す（「手元にある」とは示さない。17節）。REQ-405 の4（持ち帰った後の薬局への連絡）は、この印と紙ごとの `handover` で満たす。
- `NewVersionPending`：処方が取消されておらず、今の確定版が院外処方で、その処方に発行が1つ以上あり、**最後の発行（`issue_number` の最も大きい発行）の版が今の確定版より古く、今の確定版に「出さない」の記録（5.8）がない**。意味は「訂正の後の版の紙をまだ刷っていない（出さないとも決めていない）」（臨床安全の R3・S6）。履歴の事実だけで決まり、取消・院内への切り替えの訂正では立たない（`lessons.md` の PR #903 の教訓：知らせを出す条件を、生きている記録の有無でなく履歴の事実で書く）。訂正の後の版を刷る（区分 `correction` の発行）か、医師がその版を出さないと記録する（7.7）と消える。出さないの記録は版ごとなので、その後にさらに訂正すると、新しい版について再び立つ（3.13）。
- `SlipReissueRequired`（`EncounterOrderState`、受付一覧の `prescriptionSlipReissueRequired`。受付ごと）：その受付のどれかの処方で `SettlementRequired` か `NewVersionPending` が真。意味は「処方箋について対応が要る」。
- `SlipSettlementRequired`（新。`EncounterOrderState`、受付一覧の `prescriptionSlipSettlementRequired`。受付ごと）：その受付のどれかの処方で `SettlementRequired` が真。
- 訂正の確定・取消の応答の `printedSlipAffected`（`prescriptions.md` 15.6.2・15.6.3）：その操作で `outdated` になった発行（その前は `current` か `replaced` だった発行）があれば真（確定・取消の手順の中で、同じ勧告ロックの下で数える）。`NewVersionPending` だけでは真にしない。
- **受付の日をまたぐ**：受付一覧は今日の受付だけを返す（`visit-flow.md` の `GET /api/encounters?serviceDate=`、`reception-list-remaining.md`）ので、前の日の受付の処方を訂正・取消すると、上の受付ごとの印は医事職員のどの画面にも出ない（臨床安全の S1）。そこで、`SettlementRequired` か `NewVersionPending` が真の処方を、受付の日によらず医療機関全体で返す一覧（8.3）を置く。受付一覧の画面は、この一覧の件数を見出しに出す（17節）。

## 5. データモデル

共通は `prescriptions.md` 5節・5.3 の冒頭のとおり（`tenant_id` と行単位のセキュリティ（FORCE）、一意制約・外部キーは `tenant_id` を先頭に、外部キーは NO ACTION・RESTRICT、スキーマをまたぐ外部キーは張らない、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId` から、複合の外部キーの列は非NULL）。自由記述の文字の項目は `patients.md` 4.3節の共通の拒否（制御文字・書式の文字・対になっていないサロゲート）を通す。

### 5.1 表の一覧と権限

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `orders.drug_total_unit` | その他（マスタ） | SELECT |
| `orders.prescription_slip` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_slip_handover` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_slip_settlement` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.prescription_slip_waiver` | 確定版・保存期間あり | SELECT、INSERT |
| `access.facility_profile_version` | 確定版・保存期間あり | SELECT、INSERT |

- 性格 `finalized` の表を足すので、関門のファイル（`DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る（移行・権限の一覧と同じ PR で載せる）。起動時の確かめ（`DatabaseRoleGuard` の7）の追記だけの表の一覧に渡す。Orders の表は今の `OrdersModule.AppendOnlyTables` に足す。今の Access には追記だけの表の一覧がない（宿主 `src/Zero.Api/DatabaseRoleGuard.cs` の `AppendOnlyTables` は Audit・Records・Orders・BillingLink の一覧だけをつなぐ。2026-12-17 にコードで確かめた）ので、M3-12a で `AccessModule.AppendOnlyTables` を新しく作り、宿主の `DatabaseRoleGuard.cs` でつなぐ（コードレビューの P2。14節の M3-12a の「触る」に宿主を入れた）。
- 情報資産の一覧（`docs/operations/information-assets.md`、NFR-066）に、6つの表の性格と患者情報の印を載せる（実装の PR。16節）。`prescription_slip.content` は、Patients の外で患者の氏名・生年月日・保険の番号を写して持つ初めての表になる（会計連携の表は氏名を持たない。`tenant-export.md`）。
- `orders.drug_total_unit` には、今のマスタの表と同じく UPDATE・DELETE を拒むトリガー（`orders.master_row_immutable()`、`ZR002`）と TRUNCATE を拒むトリガーを置く（`prescriptions.md` 3.2・13節の18）。

### 5.2 マスタ：`orders.drug_total_unit`（薬ごとの投与総量に使える単位。版ごと）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`release_id`・`drug_code` | `uuid`・`uuid`・`text` | 非NULL。`FOREIGN KEY (tenant_id, release_id, drug_code) REFERENCES orders.drug` |
| `unit_code` | `text` | 非NULL（`TotalUnitCode`。例 `kit`・`g`・`sheet`）。`drug_unit.unit_code` と同じ書式の CHECK |
| `unit_label` | `text` | 非NULL、1〜20文字（表示名。例 `キット`・`g`・`枚`） |
| `decimals` | `smallint` | 非NULL、`CHECK (decimals BETWEEN 0 AND 3)` |

- 主キー `(tenant_id, release_id, drug_code, unit_code)`。`UNIQUE (tenant_id, release_id, drug_code, unit_code, decimals)`（処方の行の外部キーの参照先）。
- マスタのファイルの薬に `totalUnits`（`code`・`label`・`decimals` の配列。投与総量の要らない薬では書かない）を足す。版の要約値（`content_sha256`）は今のまま、ファイルの `drugs` の項目をそのまま直列化した JSON から作る（`OrdersModule` のマスタの読み込み。2026-12-17 にコードで確かめた）。**要約値の作り方を変えず、今の版のファイル（2026.12.1〜.3）にも手を入れない**（`totalUnits: []` を足すだけでも要約値が変わり、読み込み直しが `master-version-content-changed` で止まり、古い書き出しの取り込みも止まる。12.1 の PS-41）。
- 写す・訂正で写すときの「今の版に同じ内容であるか」（`prescriptions.md` 6.4 の3）に、投与総量の単位の集まりが同じことを足す。

### 5.3 処方の行：`orders.prescription_line` に足す列

| 列 | 型 | 制約 |
| --- | --- | --- |
| `total_amount` | `numeric(14,4)` | NULL 可（投与総量がない）。`CHECK (total_amount > 0)`、`CHECK (total_amount = round(total_amount, total_unit_decimals))` |
| `total_unit` | `text` | NULL 可 |
| `total_unit_decimals` | `smallint` | NULL 可 |

- `CHECK ((total_amount IS NULL) = (total_unit IS NULL) AND (total_unit IS NULL) = (total_unit_decimals IS NULL))`（揃っているか、すべてないか。片方だけ NULL の行で外部キーを素通りしない）。式は `IS NULL` の比べだけで書き、NULL で素通りしない（lessons の OR と NULL）。
- `FOREIGN KEY (tenant_id, drug_release_id, drug_code, total_unit, total_unit_decimals) REFERENCES orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, decimals)`（**選んだ薬に投与総量の単位としてある単位・その桁だけ**）。3つの列が NULL の行は外部キーを確かめない。これは `prescriptions.md` 5.3 の冒頭の「NULL 可の外部キーは、意味として『ない』を表すものに限る」に当たる（投与総量がない）。5.3 の冒頭の一覧に足す（16節）。
- `CHECK (NOT content_complete OR …)` で「要る薬で揃っている」は守れない（3.4）。アプリが守る（7.6）。
- 既存の行はすべて3つの列が NULL で、どの CHECK も満たす（移行で行を書き換えない）。
- `prescription_line_timing_dose` は変えない（投与総量は行に1つ）。
- 保存・一覧・版の一覧・写す元の候補の行の項目に `total`（`amount`・`unit`・`unitLabel`）を足す（API は `prescriptions.md` 7.2・7.3 の行の形に足す。量と同じく文字列で受け、`DoseAmount.Parse(text, decimals)` で読む）。
- 量の型：`LineDose` は変えず、行に `TotalQuantity?` を足す（`UniformDose`・`TimedDoses` のどちらとも組める。インスリンの時点ごとの量＋投与総量）。

### 5.4 発行：`orders.prescription_slip`（1回の印刷で1行。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`PrescriptionSlipId`） |
| `tenant_id`・`prescription_id`・`patient_id` | `uuid` | 非NULL |
| `version_id`・`version_number`・`prescriber` | `uuid`・`integer`・`uuid` | 非NULL。`FOREIGN KEY (tenant_id, version_id, prescription_id, patient_id, version_number, prescriber) REFERENCES orders.prescription_version (tenant_id, id, prescription_id, patient_id, version_number, finalized_by)`（**同じ処方・同じ患者の確定した版だけ。刷る医師はその版を確定した医師**）。版の表に、この参照先の一意制約を足す |
| `issue_number` | `smallint` | 非NULL、`CHECK (issue_number BETWEEN 1 AND 999)`、`UNIQUE (tenant_id, prescription_id, issue_number)`（処方ごとの通し番号。同時の発行の片方を一意の違反で止める） |
| `prev_issue_number`・`prev_version_number`・`prev_slip_date` | `smallint`・`integer`・`date` | NULL 可。`CHECK ((issue_number = 1) = (prev_issue_number IS NULL))`、`CHECK ((prev_issue_number IS NULL) = (prev_version_number IS NULL) AND (prev_issue_number IS NULL) = (prev_slip_date IS NULL))`、`CHECK (prev_issue_number IS NULL OR prev_issue_number = issue_number - 1)`。`FOREIGN KEY (tenant_id, prescription_id, prev_issue_number, prev_version_number, prev_slip_date) REFERENCES orders.prescription_slip (tenant_id, prescription_id, issue_number, version_number, slip_date)`（**前の発行の番号・版・交付年月日を写し違えない**） |
| `reissue_cause` | `text` | NULL 可。`CHECK (reissue_cause IN ('correction','print_failed','damaged','lost','other'))`、`CHECK ((issue_number = 1) = (reissue_cause IS NULL))`、`CHECK (prev_version_number IS NULL OR (prev_version_number <= version_number AND ((coalesce(reissue_cause, '') = 'correction') = (prev_version_number < version_number))))`（**版が変わった発行はちょうど `correction`、同じ版の再発行は `correction` 以外**。`reissue_cause` が NULL でも素通りしないよう `coalesce` で比べる） |
| `reissue_reason` | `text` | NULL 可。`CHECK (reissue_reason IS NULL OR char_length(btrim(reissue_reason)) BETWEEN 1 AND 200)`、`CHECK (reissue_cause IS DISTINCT FROM 'other' OR reissue_reason IS NOT NULL)`（`other` は理由が要る）、`CHECK (reissue_cause IS NOT NULL OR reissue_reason IS NULL)`（第1回に理由が入らない。コードレビューの R2） |
| `slip_date` | `date` | 非NULL（交付年月日）。`CHECK (prev_slip_date IS NULL OR (prev_version_number < version_number AND slip_date >= prev_slip_date) OR (prev_version_number = version_number AND slip_date = prev_slip_date))`（**同じ版の再発行は交付年月日を変えない**。3.7） |
| `form_edition` | `text` | 非NULL、`CHECK (form_edition IN ('2026-06-01'))`（様式の版。版を足すときに CHECK を広げる。15節の2） |
| `signature_mode` | `text` | 非NULL、`CHECK (signature_mode IN ('seal','signature'))` |
| `patient_demographics_version` | `integer` | 非NULL（刷った患者の基本情報の版。ADR-0022） |
| `facility_profile_version_id` | `uuid` | 非NULL（Access の版。スキーマをまたぐので外部キーは張らない） |
| `insurance_selection_sequence` | `integer` | 非NULL、`CHECK (insurance_selection_sequence >= 1)`（受付の保険の選択の番号。選択の行がない受付では刷らない。3.9） |
| `main_insurance_version_id`・`public_expense1_version_id`・`public_expense2_version_id` | `uuid` | どれも NULL 可（位置0・位置1・位置2 の版。保険なしを選んだならすべて NULL、公費だけの組なら主保険が NULL）。`CHECK (public_expense2_version_id IS NULL OR public_expense1_version_id IS NOT NULL)`（第1公費なしに第2公費を持たない。式は `IS NULL` の比べだけで、NULL で素通りしない）。位置を列で表し、配列の位置の取り違えと要素の NULL を作れない形にする（コードレビューの R1） |
| `page_count` | `smallint` | 非NULL、`CHECK (page_count BETWEEN 1 AND 20)` |
| `content` | `text` | 非NULL、`CHECK (content IS JSON OBJECT WITH UNIQUE KEYS)`、`CHECK (octet_length(content) <= 262144)`（印字の中身の写し。発行のときに直列化した JSON の文字列そのもの。6.8・3.3） |
| `content_schema` | `smallint` | 非NULL、`CHECK (content_schema = 1)` |
| `content_sha256` | `text` | 非NULL、`CHECK (content_sha256 ~ '^[0-9a-f]{64}$')`（`content` の文字列の UTF-8 のバイト列の SHA-256。小文字の16進。正規化はしない。3.3） |
| `issued_at` | `timestamptz` | 非NULL、既定 `now()` |
| `issued_by` | `uuid` | 非NULL（`StaffId`） |
| `issue_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, issued_by, issue_request_id)` |

- `UNIQUE (tenant_id, id, patient_id)`（交付・始末の外部キーの参照先）、`UNIQUE (tenant_id, prescription_id, issue_number, version_number, slip_date)`（前の発行の外部キーの参照先）。
- 索引：`(tenant_id, prescription_id)`。
- 「古い版を刷らない」「訂正中は刷らない」「取消した処方は刷らない」は DB のトリガーにしない。書き出しの取り込みでは、刷った後に訂正・取消された版の発行が正しく入るため（`prescriptions.md` 15.5 の写す元と同じ判断）。アプリが処方の勧告ロックの下で確かめる（7.1）。
- `prescription_version` に `UNIQUE (tenant_id, id, prescription_id, patient_id, version_number, finalized_by)` を足す（行は書き換えない）。

### 5.5 交付：`orders.prescription_slip_handover`（1つの発行に1行まで。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`slip_id` | `uuid` | 主キー（1つの紙を2度渡さない） |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, slip_id, patient_id) REFERENCES orders.prescription_slip (tenant_id, id, patient_id)` |
| `handed_at` | `timestamptz` | 非NULL、既定 `now()` |
| `handed_by` | `uuid` | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, handed_by, request_id)` |

### 5.6 始末：`orders.prescription_slip_settlement`（1つの発行に1行まで。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`slip_id` | `uuid` | 主キー |
| `patient_id` | `uuid` | 非NULL。交付と同じ外部キー |
| `outcome` | `text` | 非NULL、`CHECK (outcome IN ('retrieved','pharmacy_notified'))`（`retrieved`＝紙を回収した・手元で破棄した、`pharmacy_notified`＝紙が手元になく（患者が持ち帰った、交付の記録はないが渡したかもしれない）、薬局に連絡した。交付の記録の有無によらず記録できる） |
| `note` | `text` | NULL 可、`CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 200)` |
| `settled_at`・`settled_by` | | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, settled_by, request_id)` |

所有者のトリガー（`SECURITY INVOKER`、`zero_app` に EXECUTE を与えない。SQLSTATE は Orders の次の空き。処方の勧告ロック（`prescriptions.md` 15.5 と同じ式・同じ定数）を取ってから読む）：

| 対象 | いつ | 拒むもの |
| --- | --- | --- |
| `prescription_slip_handover` | BEFORE INSERT | その発行に始末の行がある（始末した紙を渡さない） |

取り込みの順（発行 → 交付 → 始末）で、正しい書き出しを拒まない。

最初の案にあった「交付の行がない紙の `pharmacy_notified` を拒むトリガー」は置かない（臨床安全の S2）。交付の記録は任意（REQ-511 の5）なので、窓口で渡したが記録しなかった紙が訂正で古くなると、事実（薬局に連絡した）を書けず、事実と違う「回収した」でしか知らせを消せなくなるため。

交付・始末の記録の誤り（渡していない紙に交付を記録した、薬局に連絡したのに「回収した」と記録した）を直す道は、今は作らない（15節の13）。追記だけの表に取消の表を足すと、1つの紙に始末が2回以上ありうる形（試みの番号と部分の一意の索引。ADR-0041 の破棄と同じ形）になり、知らせの判定がその分だけ複雑になる。誤りの害のうち重いもの（誤って始末を記録して知らせが消える）は、始末の操作の前の確かめ（17節。どの紙を、どちらの始末で記録するかを示す）で減らし、残りを HZ-561 に書く。

### 5.7 医療機関の情報：`access.facility_profile_version`（追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`FacilityProfileVersionId`） |
| `tenant_id` | `uuid` | 非NULL。行単位のセキュリティ（FORCE） |
| `version` | `integer` | 非NULL、`CHECK (version >= 1)`、`UNIQUE (tenant_id, version)` |
| `prev_version` | `integer` | `CHECK ((version = 1) = (prev_version IS NULL))`、`CHECK (prev_version IS NULL OR prev_version = version - 1)`、`FOREIGN KEY (tenant_id, prev_version) REFERENCES access.facility_profile_version (tenant_id, version)` |
| `name` | `text` | 非NULL、前後の空白を除いて1〜100文字（届け出た名称） |
| `address` | `text` | 非NULL、1〜200文字（届け出た所在地） |
| `phone` | `text` | NULL 可（省略できる。記載要領）、`CHECK (phone ~ '^[0-9]{2,5}-[0-9]{1,4}-[0-9]{3,4}$')`（アプリの境界の正規表現は末尾を `\z` にする）。保存の形はハイフン区切りの半角数字 |
| `prefecture_code` | `text` | 非NULL、`CHECK (prefecture_code ~ '^(0[1-9]\|[1-3][0-9]\|4[0-7])$')`（表の中なので `\|` と書いた。実際の式の区切りは `|`） |
| `institution_code` | `text` | 非NULL、`CHECK (institution_code ~ '^[0-9]{7}$')`（保険医療機関の医療機関コード。ログインの医療機関コードとは別。数として扱わず先頭の0を落とさない） |
| `recorded_at`・`recorded_by` | | 非NULL |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, request_id)` |

- 今の版：`version` の最も大きい行。
- 医療機関の分離：Access の今の医療機関で分ける DB の文脈（`AccessDbContext`。照会の共通フィルタと行単位のセキュリティの二重。ADR-0015）に足し、分離の目録の試験に載せる。行単位のセキュリティのポリシーは Access の今の表と同じ書き方にし、アプリが実際に使う役割（`zero_app`）で効くことを試験で確かめる（lessons「RLS のポリシーを `TO <役割>` で絞るなら…」。PS-29）。
- 名称・所在地は自由記述の文字の共通の拒否（`patients.md` 4.3）を通す。
- 値の型（Access の公開の型）：`MedicalInstitutionCode`（7桁）、`PrefectureCode`。医療機関コードの検証番号の規則は、出典（厚生労働省の資料）で確かめられたときだけ境界の検査に足す（`insurance.md` 4.2 の保険者番号と同じ扱い。lessons「正しさが頼る外部の仕様は出典と確認日を付ける」）。
- 正規表現の末尾は `\z`（.NET。lessons の `$` と改行）。DB の `~` は `$` でよい。
- 開発の種まきの架空の値：名称「架空内科クリニック」、所在地「架空県架空市架空町1-1」、電話「000-0000-0000」、都道府県番号「13」、医療機関コード「0000000」。実在の医療機関の値にならないものを使う（0000000 は割り当てのない値と**推測**。実装の PR で検証番号の規則に照らして確かめる）。

### 5.8 出さないの記録：`orders.prescription_slip_waiver`（処方の版ごとに1行まで。追記だけ。3.13）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`version_id` | `uuid` | 主キー（1つの版に1行まで） |
| `prescription_id`・`patient_id`・`version_number` | `uuid`・`uuid`・`integer` | 非NULL。`FOREIGN KEY (tenant_id, version_id, prescription_id, version_number) REFERENCES orders.prescription_version (tenant_id, id, prescription_id, version_number)`（今ある一意制約 `ak_prescription_version_tenant_id_id_prescription_id_number`）と `FOREIGN KEY (tenant_id, prescription_id, patient_id) REFERENCES orders.prescription (tenant_id, id, patient_id)`（今ある `ak_prescription_tenant_id_id_patient_id`）。**同じ処方・同じ患者の確定した版だけ**（2026-12-17 に移行のコードで2つの一意制約があることを確かめた） |
| `reason` | `text` | 非NULL、`CHECK (reason IN ('pharmacy_inquiry','not_handed_to_patient','other'))`（`pharmacy_inquiry`＝薬局の問い合わせで変更に同意し、薬局が調剤を済ませた、`not_handed_to_patient`＝医師の判断で患者にこの版の紙を渡さない、`other`＝その他） |
| `note` | `text` | NULL 可、`CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 200)`、`CHECK (reason <> 'other' OR note IS NOT NULL)`（`other` は補足が要る。`reason` は非NULL なので、この式は NULL で素通りしない） |
| `recorded_at`・`recorded_by` | `timestamptz`・`uuid` | 非NULL（`recorded_at` の既定は `now()`） |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, recorded_by, request_id)` |

- 「その版が今の確定版で、`NewVersionPending` が真」「記録するのは医師」は DB で守らない（別の表の今の状態で決まり、書き出しの取り込みでは、記録の後に訂正された版の行も正しく入るため。5.4 の最後の項目と同じ判断）。アプリが処方の勧告ロックの下で確かめる（7.7）。
- 発行の表への参照は持たない（出さないの記録の後に、その版を刷ることもある。3.13）。

## 6. 印字の規則（量の書き方。サーバーの1か所 `PrescriptionSlipComposer`）

`prescriptions.md` 4.4 の `DoseRules` の結果だけを使い、自分で計算しない。換算できない（`NotConvertible`）ときは値を作らず、印刷を止める（7.1 の手順5）。

`PrescriptionSlipComposer` は DB も時計も読まない純粋な部品にする。今日の日付（医療機関の地域の日付）・版の行・マスタの行・患者・保険・医療機関の情報・設定の値は、呼ぶ側（7.1 の手順7・8）が読んで渡す（lessons：UTC で動く環境では日本時間の0〜9時に日付がずれる）。単体の試験は、日付の境界（元号の切り替わり、年齢の誕生日の前日・当日、4日目・5日目）を表で当てる。

### 6.1 基準の書き方

| 入れた基準 | 値のそばに刷る文字 |
| --- | --- |
| 製剤量（`product`） | 「（製剤量）」 |
| 成分量（`ingredient`） | 「【原薬量】」（検討会報告書が求める書き方。`prescription-form.md` 2.4。画面・API の「成分量」と同じ意味であることは画面の用語集に書く） |

- 投与総量は常に製剤量なので「（製剤量）」を付ける。
- 入れた基準のまま刷り、もう一方の基準への換算（成分量 ⇔ 製剤量）は刷らない（紙の上の数を増やさない。換算は確定前の確認（`review`）で医師が見る）。

### 6.2 分量の欄と、用法及び用量の欄

| 行の種類（判定の順） | 分量の欄 | 用法及び用量の欄 |
| --- | --- | --- |
| 1. 投与総量が要る行（薬の `route` が注射・外用。3.4。投与総量がなければここで止まる） | 「投与総量」＋投与総量（例「3キット（製剤量）」） | 1回量＋用法の名前＋日数か回数 |
| 2. 頓用（用法の1日の回数がない） | 「1回分量」＋1回量 | 1回量＋用法の名前＋回数（「10回分」） |
| 3. それ以外（内服） | 「1日分量」＋1日量 | 1回量＋用法の名前＋日数 |

1回量・1日量の求め方：

| 入れた形 | 1回量 | 1日量（3 の行だけ） | 止める場合 |
| --- | --- | --- | --- |
| 1回量（`uniform`・`once`） | 入れた値 | `DailyFromOnce` | ― |
| 1日量（`uniform`・`daily`） | `OnceFromDaily` | 入れた値 | 1回量が求まらない（`not-exactly-divisible`）→ `once-not-convertible`。頓用で1日量 → `as-needed-requires-once` |
| 時点ごと（`per_timing`） | 時点ごとに並べる（「朝6単位・昼4単位・夕8単位（製剤量）」） | `DailyFromTimed`。時点ごとに違えば「時点ごとに異なる（用法及び用量の欄）」と刷る（REQ-402 の14） | ― |

時点ごとに量が違う内服の分量の欄（臨床安全の R4）：記載要領は内服の分量を1日分量とし、合計は量の型から誤りなく出せる。それでも合計を刷らないのは、上位の要求 REQ-402 の14 が「出せないとき（1日の中で量が違うなど）は1日量の欄に値を入れず、時点ごとの量を並べて示す」と決めていて（確認事項 Q-21 のオーナーの判断待ちの間の既定）、設計メモで要求を覆さないため。時点ごとの量は用法及び用量の欄に並ぶので、薬局は1日の合計をそこから読める。合計を併記するかは、REQ-402 の14 を直すかの判断として analyst に回す（15節の14）。インスリン（注射）は分量の欄が投与総量なので、この問題に当たらない。

例（架空）：

- 内服：分量「1日分量 3錠（製剤量）」、用法及び用量「1回1錠（製剤量）　1日3回 毎食後　28日分」
- 成分量で入れた内服：分量「1日分量 750mg【原薬量】」、用法及び用量「1回250mg【原薬量】　1日3回 毎食後　28日分」
- インスリン：分量「投与総量 3キット（製剤量）」、用法及び用量「1回 朝6単位・昼4単位・夕8単位（製剤量）　1日3回 毎食直前　28日分」
- 頓用：分量「1回分量 1錠（製剤量）」、用法及び用量「1回1錠（製剤量）　頓用 痛いとき　10回分」

- 数の書き方は正規の10進の表記（末尾の0を落とす。`1.50` は `1.5`）。全角にしない。「,」を使わない。
- 回数・時点は用法のマスタの名前を日本語のまま刷る。「×3」「3×」「分3」は刷らない（報告書が排除する書き方。「分3」を使わないのは設計の選択。`prescription-form.md` 3節の2）。
- 行の補足（`note`）は「留意事項」として用法及び用量の下に刷る。補足の量の確かめ（REQ-402 の3）は確定で済んでいる。
- 薬名は行の `drug_name`（選んだときの名前の写し）。約束処方・記号での省略はしない。
- 最後の行の下は斜線と「以下余白」で余白を示す（記載要領 第5の7。型は 17節）。

### 6.3 患者の欄

- 氏名（今の基本情報の版。確定の後に氏名が訂正されていれば、訂正した氏名を刷る）、生年月日（和暦と西暦を併記。例「昭和33年4月5日（1958年）」。元号の切り替わりの日の表は Orders の中に1つ置き、境界の日の試験を置く）、年齢（交付年月日の時点の満年齢。医師法施行規則 第21条の「年齢」。様式に欄はないので生年月日の横に「（満68歳）」と刷る【推測】：`prescription-form.md` 2.1 の注）、性別（男・女）、区分（被保険者・被扶養者。主保険の `insured_relationship`。主保険がなければ印なし）。
- 欄外に患者番号（医療機関の中の番号）と発行の番号を小さく刷る（窓口で紙と画面を照らすため。17節）。

### 6.4 保険の欄

主保険の保険者番号（6桁は右詰め）・記号・番号・枝番、第1公費・第2公費の公費負担者番号・受給者番号（位置1・2。記載要領 第2の1の左上・右下）。番号は数字の文字列のまま（先頭の0を落とさない）。

### 6.5 医療機関・医師の欄

所在地・名称・電話番号・都道府県番号・点数表番号（`1`）・医療機関コード、医師の氏名と押印の枠か署名の欄（3.11）。

### 6.6 交付年月日と再発行の文

- 交付年月日：和暦（「令和8年12月17日」）。3.7 の規則。
- 2回目以降の発行は、題の行の左（「処方箋」の左）に「再発行（第N回）」を大きく刷る（前の決めは「上の余白に」。題の上に1行足すと、その分だけ下の欄が押し出されて切れたので、#996 で変えた。17.7）。
- 備考に次の文を刷る【推測。一次資料に定めがない。`prescription-form.md` 2.3】：
  - 同じ版の再発行：「再発行（第N回）。同じ処方の、この紙より前に発行した処方箋（第M回まで。直前の発行の番号 XXXXXXXX-M）は使用しないでください。」（M = N − 1。直前の発行の番号は、前の紙の欄外に刷った番号。例「再発行（第2回）。同じ処方の、この紙より前に発行した処方箋（第1回まで。直前の発行の番号 3F9A21C0-1）は使用しないでください。」）
    - #996 で変えた。前の文「令和8年12月17日に発行した処方箋は使用しないでください」の日付は、同じ版の再発行では新しい紙自身の交付年月日と同じになり（3.7）、薬局が新しい紙も使えないと読みうる（PR #1015 の臨床安全の R1・動作確認の R1。HZ-561）。日付をやめ、紙に刷ってある番号と「この紙より前」の順で指す。紙が3枚出回っても、番号の大きい紙が後だと分かる。「この紙だけが有効」とは書かない（その後にもう1回再発行すると偽になる）。根拠の種類：`推測`（再発行の書き方の定めは一次資料にない。紙にある番号だけで前後が決まる書き方が、今の時点で最も読み違えにくい）。
    - 「同じ処方の、」を入れる理由：1つの受付に院外処方が2つあると紙も2枚になる（3.2 の A）。片方だけを再発行したとき、この語がないと、もう片方の第1回の紙も「この紙より前に発行した処方箋」に当たると読め、その薬が調剤されない（PR #1046 の臨床安全の S2。HZ-561）。
    - 長さ：幅は1桁の回で 61.5字、2桁でも 63字で、備考の1段 32字（17.7）なら2段（64字）。基準の2段の中なので超過は増えず、ページの容量（6.7）は変わらない（見本 `ps-slip.html` の（1）と（4）で、1桁と2桁の回を撮って確かめた）。余りは1字しかないので、文を足すときは容量も測り直す。
  - 訂正後（`correction`）：「処方の訂正による再発行。同じ処方の、先に発行した処方箋は使用しないでください。」（39字で2段。「同じ処方の、」は上と同じ理由で #996 で足した）
- 欄外の発行の番号：`<発行の ID の先頭8文字（大文字の16進）>-<第N回>`（例 `3F9A21C0-2`）。控え（7.5）と紙を照らすための番号で、意味を持たせない。

### 6.7 ページ

処方の行を、行の数でなく「段」（本文 9pt の1行の高さ）の数で割る（17.7 で撮って測った。行の数の上限では、長い行1つで処方の欄を超える）。割る・止める判定・写しのページの割り当ては、Orders の1つの純粋な関数（`PrescriptionSlipComposer` の中。DB・時計を読まない）で行い、`preview`（8.1）、発行の写し（7.1 の手順8）、止める判定（7.1 の手順5・8.1 の `blockers`）は同じ関数を使う。

- 字の幅：Unicode のスカラー値（`Rune`）ごとに、U+0020〜U+007E と U+FF61〜U+FF9F を 0.5、それ以外を 1 と数える（迷う文字は多めに数える向きに倒す）。数えるのは写し（6.8）に入れる文字そのもの。患者の氏名は 12pt 太字なので、全角を 4/3 と数える（17.7 の表）。
- 字の幅を数えて行を割る部品は、文書の紙（`documents.md` 20.11）と共用する `Zero.Kernel.Printing.PaperTextWidth` に置く（#550 の C）。半角の幅は紙ごとに渡し、処方箋の紙は 0.5、折り返さない文書の紙は 0.7。処方箋の数え方と写しの中身は変えていない。
- 行の番号の幅：薬名の列の頭に紙では「N) 」（N は行の番号。半角の数字・「)」・空白）が刷られるので、薬名の幅に **`(Nの桁数 + 2) × 0.5`**（1〜9行目は 1.5、10〜99行目は 2、100行目以降は 2.5）を足して薬名の段を数える（臨床安全の N1。番号の分を数えないと、ちょうど上限の薬名が紙で1段多く折り返し、段の合計が容量を超える）。行の番号は写し（6.8）の `lineNo`。
- 1行が使う段：`max(薬名の段, 分量の段)`（薬名の段は上の番号の幅を足した幅で数える。分量は名前と値を合わせた `quantityLabel` と `quantityText`。分量の列は折り返す）＋用法及び用量の段（`directionsText`）＋留意事項の段（`noteText`。「留意事項：」の分の幅を足す。補足がなければ0）。各段は `ceil(幅 / 1段の字の数)`。1段の字の数は定数 `SlipDrugNameCharsPerRow`（薬名）・`SlipQuantityCharsPerRow`（分量）・`SlipTextCharsPerRow`（用法及び用量・留意事項）。
- ページごとの処方の欄の容量：`SlipRowsPerPage`（欄の上下の2段を除いた段の数）から、次を引く。2枚目以降は先頭の「（前の紙からの続き）」の1段。最後のページは「以下余白」の1段、それ以外は末尾の「（次の紙に続く）」の1段（どちらも1段なので、最後かどうかによらず1段引く）。さらに、上の欄・下の欄で値によって伸びる分（超過の段。下の「欄の可変の値」）を引く。したがって1枚目の容量は `SlipRowsPerPage − 1 − 超過`、2枚目以降は `SlipRowsPerPage − 2 − 超過`。
- 欄の可変の値：処方の欄の外で値によって伸びる欄（17.7 の表の全部）を同じ関数（`ExcessRows`）で段に数え、基準（紙でいつも取ってある段）を超えた段を「超過」とする（ページごとに同じ値）。紙の同じ行に並ぶ欄は、高い方だけが行を伸ばすので、大きい方を1回だけ数える（所在地及び名称と氏名の行だけは、足して数える。安全側）。それぞれの1段の字の数も定数で、17.7 で測る。「再発行（第N回）」の見出しは題の行の中に置くので数えない。伸びる欄を紙に足すときは、この関数と 17.7 の表と試験（`Issue996SlipFrameTests`）に同じPRで足す（#996 の最初の版は、記号・番号、生年月日、医師名、第2公費が伸びる分を数えておらず、普通の再発行で欄外の発行の番号が切れた。PR #1082 の臨床安全の S1・コードの M1）。`remarks` は件数と1件の長さを 6.8 の項目の表の上限（17.7 の値）に合わせる。
- 止める：どのページにも入らない行（段が `SlipRowsPerPage − 2 − 超過` を超える）は、その行を `line-too-long-for-slip`（行の番号つき）で止める。超過のせいで、ふつうの行1つ（2段）と続き・余白の印が入る容量（4段）を割るときは、処方ごとに `slip-frame-too-long`（8.1 の `blockers` に入る）で止める。どこかが切れたままの紙を刷らない。
- 割り方：上の条件を通った行を順に詰め、次の行が残りの段に入らなければ次のページへ送る（1つの行をページの間で割らない）。
- 定数（`SlipRowsPerPage` と各 `…CharsPerRow`）は Orders に置く。写しはページに割った結果を持つので、定数を後で変えても過去の発行は変わらない（`schema` は変えない）。取り込み（13節）はページの割り方を作り直して照らさない（`pageCount` と `pages` の数の一致だけを見る。定数は版で変わりうるため）。
- どのページにも、患者の欄・交付年月日・医療機関と医師の欄・発行の番号・「N枚中M枚目」を刷る（2ページ目以降に患者の識別がない紙を作らない。REQ-331 の11 と同じ考え）。値は 17.7。

### 6.8 写し（`content`）の形

```json
{
  "schema": 1,
  "formEdition": "2026-06-01",
  "slipLabel": "3F9A21C0-2",
  "issueNumber": 2,
  "reissue": { "cause": "lost", "headline": "再発行（第2回）", "remark": "再発行（第2回）。同じ処方の、この紙より前に発行した処方箋（第1回まで。直前の発行の番号 7B20D4E1-1）は使用しないでください。" },
  "slipDate": "2026-12-17", "slipDateText": "令和8年12月17日",
  "patient": { "patientNumber": "…", "name": "…", "birthDateText": "昭和33年4月5日（1958年）", "ageText": "満68歳", "sex": "male", "relationship": "insured" },
  "insurance": { "main": { "insurerNumber": "…", "symbol": "…", "number": "…", "branch": "…" }, "publicExpenses": [ { "payerNumber": "…", "recipientNumber": "…" } ] },
  "facility": { "name": "…", "address": "…", "phone": "…", "prefectureCode": "13", "scoreTableCode": "1", "institutionCode": "0000000" },
  "prescriber": { "name": "…", "signatureMode": "seal" },
  "pages": [ { "pageNumber": 1, "pageCount": 1, "lines": [ { "lineNo": 1, "drugName": "…", "quantityLabel": "1日分量", "quantityText": "3錠（製剤量）", "directionsText": "1回1錠（製剤量）　1日3回 毎食後　28日分", "noteText": null } ] } ],
  "remarks": [ "…" ]
}
```

- `insurance` は保険なしを選んだとき `null`。公費だけの組では `insurance.main` が `null`（3.9）。`publicExpenses` は0〜2件で、第1公費・第2公費の順。`patient.relationship` は主保険がなければ `null`。`reissue` は第1回で `null`。
- `remarks` は3件まで・1件64字まで（17.7 の表。超える入力はサーバーが 400 で拒む）。
- 値はすべて文字列か整数（`schema`・`issueNumber`・`pageNumber`・`pageCount`・`lineNo`）か `null` で持ち、小数を JSON の数にしない（量は文字列。量の書き方は 6.2 の規則で文字にしてから入れる）。
- 発行のときに Orders の1つの直列化の関数で文字列にし、その文字列をそのまま `content` に入れ、そのバイト列から要約値を作る（3.3）。控え（7.5）と発行の応答は、`content` を読んで型に戻してから返す。
- 画面はこの文字をそのまま並べ、足し算・書き換え・省略をしない（はみ出しは 12.2 の通し試験で見る）。文字は React の文字として描き、HTML として解釈しない（`dangerouslySetInnerHTML` を使わない。取り込みで入った写しも同じ）。

## 7. 手順

すべて1つの作業の単位のトランザクション。ロックの順は `prescriptions.md` 15.6 と同じ「処方の受付の行（`LockAsync`）→ 処方の勧告ロック → 自分の行 → 監査」。訂正の確定・取消も同じ順で同じ鍵を取るので、発行・交付・始末・出さないの記録と訂正・取消は1件ずつ並ぶ。

### 7.0 照合（すべての書き込みに共通。共通の【患者の照合】）

- 順：**操作の権限（403。口の `RequireOperation` で、何も読まずに先に確かめる）→ 対象を読む（404）→ 照合（409）**。今の処方の口と同じ順にし、権限のない職員の要求では照合まで進まない（権限のない職員が本文の患者を違えても、取り違えの未遂の記録を残さない。コードレビューの R8、セキュリティの R5）。7.1・7.3・7.4 のどれもこの順。
- 処方・発行をパスに持つ操作は、本文の `patientId`・`encounterId` を、処方の行の患者・受付と照らし、違えば 409 `prescription-context-mismatch`（発行をパスに持つ操作も同じ符号）。何も書かない。取り違えの未遂として拒否の記録を残す（`prescriptions.md` 8節と同じ扱い）。
- 発行の操作は、本文の `versionId`（画面が見ている版）を処方の今の確定版と照らし、違えば 409 `version-not-latest`（今の版の番号だけを返す）。
- 交付・始末は、本文の `slipId` がパスの処方の発行であることを、発行の行の `prescription_id`・`patient_id` で照らす（発行をパスに持つので、発行の行から処方を読み、本文の患者・受付と照らす）。

### 7.1 発行（印刷）

`POST /api/prescriptions/{prescriptionId}/slips`（本文：`requestId`、`patientId`、`encounterId`、`versionId`、`previewDigest`（必須。8.1 で読んだ値をそのまま返す。ない・形（小文字の16進64字）が違うは 400）、`reissue`（2回目以降は必須。`cause`・`reason`）、`waiverAcknowledged`（任意の真偽。手順4））

1. 操作の権限 `prescription.print`（ない職員は 403。何も読まず、何も書かない）。処方の行を読む（見えなければ 404）。7.0 の照合。
2. `LockAsync(処方の受付)`。取消の受付なら 409 `encounter-cancelled`。
3. 処方の勧告ロックを取る（手順3・4の確かめと、発行の行の書き込みまで、訂正・取消と1件ずつ並べる）。同じ職員の同じ `requestId` の発行があれば：同じ処方・同じ `versionId`・同じ `reissue`（区分と理由。どちらもないことを含む）で、その発行の状態（4.3）が今も `current` で、**処方に訂正の下書きがなければ**、200 で同じ発行（写しを含む）を返す（結果の分からない送信の送り直し。新しい行は作らない。手順10の閲覧の記録も積む）。状態が `current` でなければ（送り直すまでの間に訂正・取消・始末・再発行があった）409 `slip-not-current` で写しを返さない（古い版の紙を送り直しで刷らせない）。状態は `current` でも、訂正の下書きがあれば（送り直すまでの間に医師が訂正を始めた）409 `correction-in-progress` で写しを返さない（3.8。状態の決め方（4.3）は訂正の下書きを見ないので、別に確かめる）。処方・`versionId`・`reissue` のどれかが違えば 409 `request-id-reused`（中身を比べて違えば 409。`lessons.md` の冪等キーの決まり。コードレビューの R2）。冪等キーの確かめは、手順4の今の版の確かめより先に行う（送り直しを `version-not-latest` と取り違えない）。
4. 取消した処方なら 409 `prescription-cancelled`。`versionId` が今の確定版（`CurrentFinalizedVersions`）でなければ 409 `version-not-latest`。訂正の下書きがあれば 409 `correction-in-progress`（3.8）。院内処方（`dispensing = inside`）なら 409 `not-outside-dispensing`。今の確定版に出さないの記録（5.8）があり、その版の発行がまだなく、本文の `waiverAcknowledged` が真でなければ 409 `slip-waived`（理由の区分・記録した医師の ID・時刻だけ。補足は返さない）。画面は「医師がこの処方の処方箋を出さないと記録しています（理由）。刷る前に医師に確かめてください」を示し、確かめた後に `waiverAcknowledged: true` で送り直させる（要らない有効な処方箋を黙って刷らない。3.13）。`waiverAcknowledged` と `previewDigest` は手順3の送り直しの比べに入れない（前者は確かめの印で、発行の中身ではない。後者は、発行済みなら最初に照らした写しが返り、発行が残っていなければ手順4以降を通ってここで照らされる）。
5. 印刷できるかを判定する（8.1 の `blockers` と同じ関数）。1つでもあれば 409 `slip-not-printable`（`blockers`：符号と行の番号。中身は返さない）：
   - 行ごと：`total-quantity-missing`（3.4）、`once-not-convertible`・`as-needed-requires-once`・`as-needed-requires-times`（6.2・3.5）、`line-too-long-for-slip`（6.7。1行で1枚の処方の欄に入らない行。行の番号つき）、`text-not-printable`（紙に刷れない文字。18節の5）
   - 処方ごと：`slip-frame-too-long`（6.7。医療機関の所在地・患者の氏名・備考が長く、処方の欄の容量が足りない）、`too-many-pages-for-slip`（20枚を超える。18節の5）、`facility-profile-missing`（3.10）、`insurance-not-selected`・`insurance-selection-stale`・`insurance-patient-mismatch`・`insurance-too-many-public-expenses`（3.9）
   - `insurance-patient-mismatch` で止めたときだけ、取り違えの未遂として拒否の記録を残す（3.9。この手順は書き込みの要求なので記録する。8.1 の読みでは記録しない）。
6. 前の発行を読む（その処方の最後の `issue_number`）：
   - 前の発行がなく `reissue` がある → 400 `reissue-not-allowed`。
   - 前の発行があり `reissue` がない → 409 `slip-already-issued`（前の発行の番号・日時・発行した職員だけを返す。画面は「すでに印刷されています。再発行しますか」を示す。二度押し・2つの端末の同時の印刷で、黙って2枚目を刷らない）。
   - 前の発行の版が今の版より古い → 区分は `correction` に決まる。本文の `cause` が `correction` 以外なら 400 `reissue-cause-mismatch`。同じ版なら `correction` は 400。`other` で理由がなければ 400 `reissue-reason-required`。
   - **窓で見た中身との照らし**（#996。PR #1046 の設計の決定）：ここまでを通ったら、手順7・8の中身（1つの `SlipDraft`）を作り、8.1 と同じ関数で要約値を計算して、本文の `previewDigest` と比べる。違えば 409 `slip-preview-changed` で、発行の行を足さず、中身も何が変わったかも返さない。通常の競合として拒否の記録に残す（9.2）。同じなら、**比べたその `SlipDraft`** を写しにする（比べた後に作り直さない）。比べるのをこの位置にするのは、`version-not-latest`・`slip-waived`・`slip-not-printable`・`slip-already-issued`・`reissue-cause-mismatch` を先に返し、画面が理由ごとの文（17.4・17.6）を出せるようにするため。
     - 照らすのを保険だけにしない理由：(1) 2つの端末が同じ見本（「第2回として再発行します」）を読み、両方が再発行すると、`reissue` があり版も同じなので上の確かめを通り、遅い方が**黙って第3回を発行する**（二度目の紙が出回る。HZ-561）。中身の全体には再発行の見出し・備考の回が入るので、遅い方は止まる。(2) 氏名の訂正、医療機関の情報、医師の表示名、押印か署名、日付をまたいだ交付年月日と年齢も、窓と紙で同じようにずれうる。(3) 版の番号を項目ごとに送る案は、医師の表示名と `signature_mode` に送れる版がなく、紙に載る項目を足すたびに照らし忘れ、紙が変わらない変更（カナだけの訂正）でも止まるので採らない。
     - 要約値は保存しない（写しが残る）。表も移行も増えない。
7. 交付年月日を決める（3.7）。同じ版の再発行で、交付年月日から4日を過ぎていれば `usePeriodElapsed` を真にする。
8. 印字の中身を作る（6節）。患者の基本情報の今の版、医療機関の情報の今の版、受付の保険の選択と版の中身、医師の表示名、設定の `signature_mode` を読む。写しを1つの直列化の関数で文字列にし、その UTF-8 のバイト列から要約値を作る（3.3）。
9. 発行の行を足す（`issue_number` は最後 + 1。前の発行の列を写す。写しは手順6で照らした `SlipDraft` から作る）。一意の違反（同時の発行）は 409 `slip-already-issued` に直す。
10. `IPatientAccessAudit.OpenAsync`（応答が患者の識別情報と処方の中身を返すため。渡す「今日の受付があるか」は患者で決める。9.2）。監査 `prescription.printed`（対象は発行。版の ID と第N回は発行の行から辿る）。

応答 201：先頭に `prescriptionId`・`patientId`・`encounterId`（処方の行から決めた値。7.5・8.1 と同じ形）、`slipId`、`issueNumber`、`slipDate`、`usePeriodElapsed`、`insuranceOutOfPeriod`、`document`（6.8 の写し）。ヘッダー `Cache-Control: no-store`。

応答 200（手順3の送り直し）も、同じ形（先頭の ID と `document`）で返す。

画面は、`document` を持つ応答（201 と、送り直しの 200 のどちらも）の `patientId`・`encounterId`・`prescriptionId` が、頼んだときに開いていた患者・受付・処方（頼んだときの「開いた回」）と同じときだけ、`document` を印刷用の要素に置く。違えば（窓口で P1・P1' を続けて刷り、P1 の応答が P1' を開いた後に届いた、など）置かずに捨て、画面を読み直す（HZ-006・007、#224 の遅れて届いた応答の型。臨床安全の R2。17節の問い3）。

### 7.2 再発行

7.1 と同じ口で `reissue` を付けて送る。区分：`correction`（訂正後。サーバーが決まりで確かめる）、`print_failed`（紙が出なかった）、`damaged`（汚れ・破れ。手元で破棄した）、`lost`（患者が紛失した）、`other`（理由が要る）。

### 7.3 交付の記録

`POST /api/prescription-slips/{slipId}/handover`（本文：`requestId`、`patientId`、`encounterId`）。権限 `prescription.print`。

1. 操作の権限（403）。発行を読む（404）。発行の処方の行を読み、7.0 の照合。
2. `LockAsync(受付)`、処方の勧告ロック。
3. 同じ職員の同じ `requestId` の交付があれば、同じ紙なら 200 で同じ結果、別の紙なら 409 `request-id-reused`。この紙に別の要求の交付の行があれば 409 `slip-already-handed-over`（渡した職員・時刻だけ）。
4. 発行の状態（4.3）が `current` でなければ 409 `slip-not-current`（状態の符号 `replaced`・`outdated`・`settled` を返す）。**古い版・置き換わった紙・始末した紙を渡したと記録させない**（窓口で古い紙を手に取ったときに止める）。
5. その処方に訂正の下書きがあれば 409 `correction-in-progress`（書き手の職員の ID だけ。3.8。臨床安全の S5）。紙は刷った時点では今の確定版でも、医師が誤りと分かって訂正している版の紙を渡したと記録させない。訂正が破棄されれば交付を記録でき、確定すれば紙は `outdated` になり始末（7.4）で扱う。
6. 交付の行を足す。監査 `prescription.slip_handed_over`。

### 7.4 古い処方箋の始末の記録

`POST /api/prescription-slips/{slipId}/settlement`（本文：`requestId`、`patientId`、`encounterId`、`outcome`、`note`（任意））。権限 `prescription.print`。

1〜2. 7.3 と同じ（権限 → 読む → 照合 → ロック）。
3. 同じ職員の同じ `requestId` の始末があれば、同じ紙・同じ `outcome` なら 200、別の紙か別の `outcome` なら 409 `request-id-reused`。この紙に別の要求の始末の行があれば 409 `slip-already-settled`。この確かめは手順4の状態の確かめより先に行う（始末の後は状態が `settled` に変わるため）。
4. `outcome` は交付の記録の有無によらず受ける（`pharmacy_notified` は交付の記録がない紙にも記録できる。4.3・5.6。臨床安全の S2）。
5. 状態が `current` の紙も始末できる（患者が紙を返した、など）。そのときは応答に `currentSlipSettled: true` を返し、画面は「この処方の処方箋で有効なものがなくなりました」を示す。`replaced` の紙も始末できる（前の紙が見つかって返ってきた、など。知らせには関わらない）。
6. 始末の行を足す。監査 `prescription.slip_settled`。

### 7.5 控えを見る

`GET /api/prescription-slips/{slipId}`（権限 `prescription.print.view`）：発行の行と写し（`document`）、発行の状態（4.3）、交付・始末の記録。先頭に `prescriptionId`・`patientId`・`encounterId`。`OpenAsync` を呼ぶ。ヘッダー `Cache-Control: no-store`（同じ写しを返す GET なので、共用の窓口の端末のブラウザのキャッシュに残さない。セキュリティの R4）。応答に `printable: false` を付け、画面は「控え（印刷用ではありません）」と出して印刷用の CSS の対象にしない（3.1）。

### 7.6 処方の保存・確定の変更（`prescriptions.md` 6.3・6.7）

- 保存：行に `total` を受ける（`amount` は文字列、`unit`、本文の版の薬に投与総量の単位がない・違う単位は 400 `total-unit-not-allowed`、桁は 4.4 の規則の符号）。`complete` は「投与総量が要る薬（`route` が注射・外用。3.4）の行に投与総量がある」を足して決める。頓用の行の 3.5 の 400 を足す。
- 確定：手順4の `prescription-incomplete` に「投与総量がない」行が含まれる（揃っていない行の番号と理由 `total-quantity-missing`）。「要る」の判定は印刷（7.1 の手順5）と同じ1つの関数。
- 一覧・保存の応答の `review`：行に `total`（`amount`・`unitLabel`）を足す（換算はしない）。確定前の確認の画面は、投与総量を1日量・日数（回数）の隣に並べ、医師が「1日18単位×28日分に1キット」のような食い違いに気づけるようにする（ソフトは計算も比較もしない。3.4。臨床安全の R5。画面は `prescriptions-ui.md` の確定前の確認に足す）。
- 写す・訂正で写す：投与総量の列も写す（`prescriptions.md` 6.4 の3。今の版に同じ内容でなければ元の版を指したまま `availability` の印）。

### 7.7 訂正の後の版の紙を出さない記録（3.13。臨床安全の S6）

`POST /api/prescriptions/{prescriptionId}/slip-waivers`（本文：`requestId`、`patientId`、`encounterId`、`versionId`、`reason`、`note`（`other` は必須））。権限 `order.confirm`（医師だけ。処方を確定する操作と同じ。REQ-701 の表を変えない）。

1. 操作の権限（403。何も読まない）。処方の行を読む（404）。7.0 の照合（`prescription-context-mismatch`、拒否の記録）。
2. `LockAsync(処方の受付)`、処方の勧告ロック（7.3 と同じ順）。取消の受付なら 409 `encounter-cancelled`。
3. 同じ職員の同じ `requestId` の記録があれば：同じ処方・同じ `versionId`・同じ `reason`・同じ `note` なら 200 で同じ結果、どれかが違えば 409 `request-id-reused`。この確かめは手順4の状態の確かめより先に行う（記録の後は `NewVersionPending` が偽になり、送り直しを `slip-waiver-not-applicable` と取り違えないため。`lessons.md` の冪等キーの順）。その版に別の要求の記録があれば 409 `slip-waiver-already-recorded`（記録した医師・時刻だけ）。
4. 取消した処方なら 409 `prescription-cancelled`。`versionId` が今の確定版でなければ 409 `version-not-latest`。訂正の下書きがあれば 409 `correction-in-progress`。院内処方なら 409 `not-outside-dispensing`。`NewVersionPending`（4.3。出さないの記録の条件を除いた部分）が偽なら 409 `slip-waiver-not-applicable`（一度も刷っていない処方、今の版をもう刷った処方には記録しない）。
5. 出さないの記録の行を足す。監査 `prescription.slip_waived`（対象は処方の版 `PrescriptionVersion`。補足に `reason`。`note` は入れない）。

応答 200：`prescriptionId`、`versionId`、`recordedAt`。識別情報も処方の中身も返さないので `OpenAsync` は呼ばない（交付・始末の 200 と同じ。9.2）。

- 版1の紙の始末（`SettlementRequired`）はこの記録で消えない。医事職員が 7.4 で記録する（3.13）。
- 記録の後に刷ることは止めない（7.1 の手順4の `slip-waived` で確かめさせる）。

## 8. API

### 8.1 受付の処方箋の一覧

`GET /api/encounters/{encounterId}/prescription-slips`（権限 `prescription.print.view`）。先頭に `encounterId`・`patientId`（受付から決めた値。画面が開いている受付と照らす。`prescriptions.md` 7.3 と同じ）と、`serviceDate`（受付の診療日。`YYYY-MM-DD`）・`serviceDateIsToday`（診療日が、医療機関の地域の日付の今日か。画面の「（本日の受付ではありません）」はこれで決め、端末の時計で決めない。この2つは #996）。`OpenAsync` を呼ぶ。ヘッダー `Cache-Control: no-store`（セキュリティの R4）。受付の日によらず、どの日の受付でも読める（8.3 の一覧から前の日の受付を開くため）。`OpenAsync` に渡す「今日の受付があるか」は、**読む受付の日でなく患者で決める**（`IPatientVisitInfo.HasVisitTodayAsync`。9.2）。その患者に今日の受付がなく、医療機関が閲覧の理由を選ばせる設定なら、クエリの `accessReason`（`patients.md` 5.4 と同じ符号。9.2）が要り、なければ 403 `access-reason-required`（画面は理由を選ばせる。17節の問い6）。

`prescriptions`：この受付の処方のうち、今の確定版が院外のもの（取消していないもの）と、発行が1つでもあるもの（取消した処方と、刷った後に院内へ訂正した処方を含む）ごとに：

| 項目 | 中身 |
| --- | --- |
| `prescriptionId`・`versionId`・`versionNumber` | 今の確定版（取消なら取消した版） |
| `state` | `current`・`cancelled` |
| `correctionInProgress` | 訂正の下書きがあるか（書き手の ID と版の番号） |
| `slipStatus` | `not-printed`（今の版の `current` の発行がない）・`printed` |
| `printable`・`blockers` | 7.1 の手順4・5 と同じ関数の結果（符号と行の番号）。訂正中・取消・院内も `blockers` に入れる。紙に収まらない行・欄（`line-too-long-for-slip`・`slip-frame-too-long`。6.7）も同じ関数で `blockers` に入る。この読みでは `insurance-patient-mismatch` を拒否の記録に残さない（3.9） |
| `preview` | 今の版を今刷るとしたときの、刷る中身の全体。6.8 の写しのうち、発行で決まる項目（`slipLabel`・`issueNumber` の確定値）を除いたもの：`patient`・`insurance`・`facility`・`prescriber`・`slipDate`・`slipDateText`・`pages`（行と `pageCount`）・`remarks`・`reissue`（再発行のときの見出しと備考。まだ発行していない第1回は `null`。`reissue.cause` は、訂正の後の版なら `correction`、同じ版の再発行ではまだ決まっていないので `null`。画面はこれでボタンと窓の形を決める。17.4）。刷るときと同じ `PrescriptionSlipComposer` で作る（6.7。画面は別の口から集めず、計算もしない）。発行はしない。`blockers` が1つでもあっても、作れる範囲（行・ページ）で返す |
| `previewDigest`（#996） | 窓に出す中身の要約値。`preview` の全体と、下の `usePeriodElapsed`・`insuranceOutOfPeriod` を、Orders の1つの関数で直列化した文字列の SHA-256（小文字の16進）。`reissue.cause` は、見本では `null`・発行では値が入るので、計算の前に `null` にそろえる。`printable` が真の処方だけ値を返し、偽なら `null`。画面は中身を解釈せず、発行の本文（7.1）でそのまま返す |
| `usePeriodElapsed`（#996） | この `preview` のとおり今日刷ると、使用期間を過ぎるか。式は `今日 > preview.slipDate + 3日`（3.7）。今日は `PrescriptionSlipStore.TodayAsync`（医療機関の地域の日付）。第1回と訂正の後の版は交付年月日が今日なので、いつも偽。発行の応答と同じ名前・同じ関数。`preview` の中には入れない（`preview` は 6.8 の写しの一部という約束を保つ） |
| `usePeriodLastDate`（#996） | 使用期間の最後の日（`preview.slipDate + 3日`。`YYYY-MM-DD`）。3・4日目の再発行で、使えるのがいつまでかを患者に伝えるため（17.4）。`preview.slipDate` から決まるので、`previewDigest` には入れない |
| `firstSlipAfterServiceDate`（#996。臨床安全の S3） | 前の日の受付の処方を、初めて刷ることになるか（真偽）。式は「その処方の発行が1枚もない（`preview.reissue` が `null`）、かつ `serviceDate < 今日`」。今日は `usePeriodElapsed` と同じ `PrescriptionSlipStore.TodayAsync`。同じ版の再発行と、訂正の後の版の最初の紙では偽（前者は `usePeriodElapsed`、後者は `newVersionPending` の知らせが受け持つ）。`printable` によらず返す（保険を選び直しに行く前に気づける）。`preview` の中には入れない。`previewDigest` にも入れない：第1回の `preview.slipDate` は今日で、診療日は変わらないので、`preview` が同じならこの値も同じ（窓を開いたまま日付が変われば、交付年月日の違いで `slip-preview-changed` になる） |
| `insuranceOutOfPeriod`（#996） | `preview.slipDate` の日に、選んだ保険が有効期間の外か（3.9）。発行の応答と同じ名前。1つの受付に処方が2つあり片方が同じ版の再発行だと、交付年月日が処方ごとに違うので、受付に1つでなく処方ごとに返す |
| `finalized` | 今の確定版（取消なら取消した版）の確定：`finalizedAt`・`finalizedBy`（`staffId`・`displayName`）。確かめの窓・PS の見出しに出す（医事職員は処方の一覧を読めない） |
| `correctionInProgress` の書き手 | 上の `correctionInProgress` に `displayName` を含める（「医師（架空 一郎）が訂正中」の文に使う） |
| `outdatedBy` | 今の確定版でなくなった紙がある処方：処方が古くなった時刻・操作した医師（`displayName`）・訂正か取消か（8.3 の「古くなった時刻」と同じ値）。古い版の紙の始末の窓の文に使う |
| `slips` | 発行ごとに `slipId`、`issueNumber`、`slipLabel`、`versionNumber`、`isCurrentVersion`、`status`（4.3 の優先の順で決めた1つ）、`issuedAt`、`issuedBy`（`staffId`・`displayName`）、`reissueCause`・`reissueReason`、`slipDate`、`handover`（`handedAt`・`handedBy`）か `null`、`settlement`（`outcome`・`note`・`settledAt`・`settledBy`）か `null`、`insuranceChangedSincePrint` |
| `settlementRequired`・`newVersionPending` | 4.3 の `PrescriptionSlipFlags` |
| `slipWaiver` | 今の確定版の出さないの記録（5.8）：`reason`・`note`・`recordedAt`・`recordedBy`（`staffId`・`displayName`）か `null`。画面は刷る前の確かめにこれを示す（7.1 の `slip-waived`） |

`insurance`：受付の保険の選択の状態（`ok`・`no-insurance`（保険なしを選んだ。刷れる）・`not-selected`（選んでいない。刷れない）・`stale`・`too-many-public-expenses`）。受付に1つの `outOfPeriod`（#541）は**なくす**：今日で判定していて、上の処方ごとの `insuranceOutOfPeriod` と違う答えになりうる（#996。読んでいるのは試験だけで、`web/src` に使う所はない）。保険なしと未選択の符号は、画面の実装で取り違えないよう、1文字違いにならない名前にした（コードレビューの R6）。`facilityProfile`：`ok`・`missing`。

- 発行が1つもない院内の処方は返さない（処方箋を作らない）。刷った院外の処方を院内へ訂正したときは、古い版の紙の始末が要る（4.3 の `SettlementRequired`）ので返す。`printable` は偽で、`blockers` に `not-outside-dispensing` が入る。返さないと、8.3 と受付一覧に知らせが出ているのに始末を記録する紙が画面に出ず、薬局への連絡が漏れて二重の調剤につながる（HZ-561。#541 の実装前の確かめの1）。
- この口は処方の中身（薬名・量）を、医師でない職員（医事職員・設定で許した看護師）に返す。REQ-701 の表で処方箋の印刷を許された職員は、刷る紙で中身を見るので、印刷の権限で見せる（`order.confirm.view` の範囲は変えない。`prescriptions.md` 13節の15 にこの決着を書く。16節）。返すのは今の確定版と取消した版の印字の行だけで、下書き・版の履歴・訂正の理由は返さない。

### 8.2 書き込みと控え

| API | 権限 | 本文 | 応答 |
| --- | --- | --- | --- |
| `POST /api/prescriptions/{prescriptionId}/slips` | `prescription.print` | 7.1 | 201（7.1）。`no-store` |
| `POST /api/prescription-slips/{slipId}/handover` | `prescription.print` | `requestId`、`patientId`、`encounterId` | 200：`slipId`、`handedAt` |
| `POST /api/prescription-slips/{slipId}/settlement` | `prescription.print` | `requestId`、`patientId`、`encounterId`、`outcome`、`note` | 200：`slipId`、`settledAt`、`currentSlipSettled` |
| `GET /api/prescription-slips/{slipId}` | `prescription.print.view` | ― | 7.5。`no-store` |
| `GET /api/prescription-slips/attention` | `prescription.print.view` | ― | 8.3。`no-store` |
| `GET /api/prescription-slips/attention/count` | `prescription.print.view` | ― | 8.3。件数だけ。無操作の時刻を進めない |
| `GET /api/patients/{patientId}/prescription-slips`（#996） | `prescription.print.view` | ― | 8.4。`no-store` |
| `POST /api/prescriptions/{prescriptionId}/slip-waivers` | `order.confirm`（医師） | 7.7 | 200（7.7） |
| `GET /api/facility-profile` | `settings.read` | ― | 今の版（なければ 404） |
| `POST /api/facility-profile/versions` | `settings.update` | `requestId`、`expectedVersion`（初回は 0）、`name`、`address`、`phone`、`prefectureCode`、`institutionCode` | 201。`expectedVersion` が違えば 409 `facility-profile-version-conflict`。同じ職員の同じ `requestId` で中身が同じなら 200 で同じ版、違えば 409 `request-id-reused` |

- 本文の知らない項目は 400。書き込みの 409 は中身を返さない（`prescriptions.md` 7節と同じ）。
- 医療機関の情報の2つの口は Access に置く（3.10。`PermissionSettingEndpoints.cs` と同じく `RequireOperation` で守る）。
- 受付一覧（Reception）：行に `prescriptionSlipSettlementRequired` を足す（`prescriptionSlipReissueRequired` は今の項目のまま、4.3 の意味で値が入る）。版を比べる読み直し（ADR-0055 の決定5）の組み立ての関数に入るので、読み直しにも自動で入る。

### 8.3 始末・印刷の要る処方箋の一覧（受付の日をまたぐ。臨床安全の S1）

`GET /api/prescription-slips/attention`（権限 `prescription.print.view`）。受付の日によらず、医療機関全体で、4.3 の `SettlementRequired` か `NewVersionPending` が真の処方を返す（`prescriptions.md` の `open-corrections` と同じく、受付・日をまたぐ一覧）。

件ごとに：`prescriptionId`、`patientId`、患者の表示名（受付一覧と同じ項目。Patients の公開の口で読む）、`encounterId`、受付の診療日、`settlementRequired`、`newVersionPending`、始末の要る紙ごとの `slipId`・`slipLabel`・`issueNumber`・`issuedAt`・`handover`（`recorded`・`not-recorded`）、処方が古くなった時刻 `outdatedAt`（訂正の確定・取消の時刻）。応答は `{ "items": [...] }`。並びは古くなった時刻の古い順。

- 処方の中身（薬名・量）と写しは返さない。患者ごとの `OpenAsync` は呼ばない（中身を開くのは 8.1 の受付の処方箋の一覧で、そこで呼ぶ。`open-corrections` と同じ扱い）。患者の識別の欄（表示名）を返すので、実装の PR で `patients.md` 5節の「OpenAsync なしで識別情報を返してよい口」の表に行を足す（`lessons.md`。PR #835 の前例）。
- 件数の上限は置かない（始末すれば消える一覧で、たまり続けることを見せるのが目的）。並び替え・絞り込みは作らない。
- 受付一覧の画面は、この一覧の件数を見出しに出し、件を開くと 8.1 の受付の処方箋の一覧（前の日の受付でも開ける）に移る（17節の問い6）。
- 一覧の読みなので患者ごとの閲覧の記録は積まない。拒否の記録も残さない。一覧の単位の記録 `prescription.slip_attention_viewed`（患者 ID なし）を1件残す（18節の3）。
- 件数だけの口 `GET /api/prescription-slips/attention/count`（`{ "count": n }`。同じ権限）を別に置く。受付一覧の見出しが定期に読むので、無操作の時刻を進めず、患者の情報を返さず、監査も積まない（18節の3）。
- 医師が出さないと記録した版（7.7）の処方は、`NewVersionPending` が偽になるので、古い版の紙の始末が済んでいればこの一覧から消える（3.13）。件ごとに、`newVersionPending` が真の件は「医師に、刷るか出さないかを確かめる」ことが分かるように示す（17節の問い6）。
- 次の変更への申し送り（M3-12c の受入テストと実装の PR の受入条件に入れる）：
  - 臨床安全の R8：件の患者の表示名に患者番号と生年月日が入ることを受入テストで確かめる。同姓同名の P1・P1' の件を並べ、識別の欄で見分けられることを PS-33 か PS-40 に足す（前の日の受付を開く入口で、今日の受付一覧のような同じ日の文脈がないため）。
  - セキュリティの P1：`patients.md` 5節の表に行を足すとき、ほかの日をまたぐ一覧（`lab_reviews.pending_viewed` など）と同じく、一覧の単位の記録（例 `prescription.slip_attention_viewed`。件数だけで患者 ID を持たない）を1件残すかを決め、残すなら PS-33 にその記録が1件残ることを足す。
  - セキュリティの既存の問題 E2：`GET /api/prescriptions/open-corrections` も `OpenAsync` なしで患者番号・氏名・カナを返すのに、同じ表に行がなく一覧の単位の記録もない。8.3 の行を足すのと同じ PR で、この口の行も足し、記録をどうするかを決める。（#836 で済んだ：表に行を足し、一覧の単位の記録は足さないと決めた。出る患者が書き手自身の `prescription.correction_started` で既にたどれるため。8.3 の一覧は医療機関全体の処方を出し、この理由が当たらないので、P1 は M3-12c で別に決める。）

### 8.4 患者の処方箋の一覧（前の日の受付を開く入口。#996、PR #1046 の臨床安全の S1）

`GET /api/patients/{patientId}/prescription-slips`（権限 `prescription.print.view`。クエリ `accessReason` は 8.1 と同じ）。その患者の受付のうち、8.1 が処方を1つ以上返す受付を、受付の時刻の新しい順に返す。

要る理由：訂正も取消もない今の紙は 8.3 に出ず、受付一覧は今日の受付だけを出す。交付の翌日以降に患者が「処方箋をなくした」と来たとき、その受付の PS を開く入口がどこにもなく、職員は新しい受付と新しい処方で出し直すことになる。その紙は「第1回」で、「再発行」の印も前の紙を使わない旨の備考も付かず、前の紙と両方とも有効に見える（HZ-561）。

- 応答：`patientId`、`encounters`（受付ごとに `encounterId`・`serviceDate`・`acceptedAt`・`departmentName`・`attendingPhysician`（`staffId`・`displayName`）・`prescriptions`）、`truncated`（上限で切ったか）。
- `prescriptions`（条件と並びは 8.1 と同じ1つの関数）：`prescriptionId`、`versionNumber`、`state`（`current`・`cancelled`）、`dispensing`（`outside`・`inside`）、`slipCount`、`lastSlip`（最後の発行の `issueNumber`・`slipLabel`・`issuedAt`・`slipDate`・`status`（4.3）・`handover`（`recorded`・`not-recorded`）。発行がなければ `null`）、`settlementRequired`、`newVersionPending`。
- 薬名・量・写しは返さない（中身を見るのは 8.1）。患者1人の情報を返すので、`IPatientAccessAudit.OpenAsync` を通す（9.2。今日の受付の有無は患者で決める。受付がなければ理由が要る設定も同じ）。一覧の単位の記録は積まない。患者が見えなければ 404。
- 取消した受付も除かない（8.1 は受付の状態で絞らず、処方を取消した後に受付も取消すと、始末の要る紙が残りうる。「8.1 が処方を1つ以上返す受付」と合わせる）。
- 上限は受付 50 件。処方を引いて受付ごとにまとめ、**受付の時刻で並べた後に、受付の数で50件に切る**（時刻は Reception にあるので、処方を先に50件で切ると、並びと `truncated` がずれる）。超えたら `truncated: true`。根拠の種類：`推測`（毎月の受診で4年分。再発行の対象は数日以内の紙なので足りる）。
- モジュールの境界：処方は Orders が自分の表を患者で引き、受付の日・時刻・診療科・担当医は `IEncounterDirectory.GetAsync`（既にある公開の口）で読む。新しい表・公開の口・移行は要らない。

## 9. 権限・監査

### 9.1 権限（REQ-701 の表を変えない）

| 操作 | 医師 | 看護師 | 管理栄養士 | 医事職員 |
| --- | --- | --- | --- | --- |
| 発行・再発行・交付・始末（`prescription.print`） | ○ | △（`staff.prescription_print_roles`） | × | ○ |
| 受付の処方箋の一覧・患者の処方箋の一覧（8.4）・控え（`prescription.print.view`） | ○ | △に従う | × | ○ |
| 医療機関の情報を書く（`settings.update`） | 管理者だけ | | | |
| 訂正の後の版の紙を出さないと記録する（`order.confirm`。7.7） | ○ | × | × | × |

- 発行で刷る医師は、確定した版の医師（DB の外部キー）。刷る職員（`issued_by`）とは別。
- 試験：REQ-701 の表と `PermissionTable` に照らし、管理栄養士・設定で許していない看護師で 403 と何も書かれないこと、許した看護師で通ること。
- 日をまたぐ一覧（8.3）も `prescription.print.view` で、同じ表に従う。
- 医事職員が辿れる範囲：開いた患者の、院外の処方か発行した紙のある受付と処方（日を限らない。まだ1枚も発行していないものも含む。8.1・8.4 の条件）と、その印字の行（薬・量・用法・留意事項。8.1）・刷った紙の控え（7.5）。処方の下書き・訂正の理由・薬の履歴は、これらの口では返さない。開くたびに閲覧の記録が残り、今日の受付がない患者は理由を求める設定に従う（9.2）。

### 9.2 監査

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `prescription.printed`（既にある） | 必須 | `prescription_slip` | 7.1（版の ID・第N回・区分は対象の行から辿る。監査の行に補足の欄はない。18節の1） |
| `prescription.slip_handed_over`（新） | 必須 | `prescription_slip` | 7.3 |
| `prescription.slip_settled`（新） | 必須 | `prescription_slip` | 7.4（`outcome` は対象の行から辿る。`note` は入れない） |
| `prescription.slip_waived`（新） | 必須 | `prescription_version`（既にある対象の種類） | 7.7（`reason` は対象の版の「出さない」の記録から辿る。`note` は入れない） |
| `facility.profile_recorded`（新） | ― | `facility_profile_version` | 8.2（Access が書く。版の番号は対象の行から辿る。名称・所在地などの値は入れない） |
| `prescription.slip_attention_viewed`（新） | ― | なし | 8.3（一覧を読むたびに1件。件数の口では残さない。18節の3） |
| `patient.viewed` など | 必須 | `patient` | 7.1・7.5・8.1・8.4（`OpenAsync`） |

- 患者の識別情報か処方の中身を返す応答（lessons の「ついでに今の状態を返す」応答も数える）：発行の 201 と送り直しの 200（7.1 の手順3）、控え（7.5）、受付の処方箋の一覧（8.1）、患者の処方箋の一覧（8.4。患者1人の処方の状態を返す）。どれも `OpenAsync` を呼ぶ。409・交付・始末・出さないの記録（7.7）の 200 は識別情報も中身も返さない（発行の番号・職員・時刻・符号だけ）。日をまたぐ一覧（8.3）は患者の表示名だけを返し、中身を返さないので `OpenAsync` を呼ばない（`patients.md` 5節の表に行を足す）。
- `OpenAsync` を呼ぶ口（7.1・7.5・8.1・8.4）は `accessReason`（任意。7.1 は本文、GET はクエリ。`patients.md` 5.4 と同じ符号）を受けて渡す。前の日の受付の処方を訂正の後に刷る・開くときに、その患者に今日の受付がないことがあるため。理由が要るのになければ 403 `access-reason-required` で、発行の行は残さない（7.1 の `OpenAsync` は発行の行と同じ作業の単位の中で呼び、発行の行と閲覧の記録が片方だけ残らないようにする。拒否の記録の扱いは `audit-integrity-chain.md` 12.4 のまま）。
- **「今日の受付があるか」は、4つの口（7.1・7.5・8.1・8.4）とも患者で決める**（`IPatientVisitInfo.HasVisitTodayAsync`。取消した受付は数えない。`LabResultsEndpoints.OpenPatientAsync` と同じ形で、公開の口は既にある。#996、PR #1046 の設計の再確認の必須1）。患者の画面と保険の読みは患者で決めるので、今日の受付がある患者は理由なしで開かれる。#541 の実装（`PrescriptionsEndpoints.OpenPatientAsync`）は読む受付の日で決めていて、同じ患者の前の日の受付を開くと、渡す理由がないまま 403 `access-reason-required` で止まる。実装の PR で直す。同じ補助を使う処方の一覧などの口まで変えるかは実装で決めてよく、変えるなら PR に書く。
- `previewDigest`（8.1・7.1）は患者の氏名・保険・薬から作った値なので、監査ログ・アプリのログ・409 の本文に出さず、発行の写しにも残さない。
- 薬名・量・保険の番号・再発行の理由・始末の補足・出さないの記録の補足・医療機関の名称と所在地は、監査ログとアプリのログに出さない。
- 409 `prescription-context-mismatch` は取り違えの未遂として拒否の記録に残す。`insurance-patient-mismatch` は 7.1 の書き込みのときだけ残す（8.1 の読みでは残さない。3.9）。`version-not-latest`・`slip-already-issued`・`slip-preview-changed`・`slip-not-current`・`correction-in-progress`・`slip-waived`・`slip-waiver-not-applicable`・`slip-waiver-already-recorded` は通常の競合・拒否として拒否の記録に残す。
- 対象の種類（`AuditTargetType`）に `PrescriptionSlip`・`FacilityProfileVersion` を足し、`audit-integrity-chain.md` 12.3 の一覧も直す。

## 10. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別のタブ・別の患者の画面から刷る・交付・始末 | 409 `prescription-context-mismatch`、何も書かない、拒否の記録 |
| 画面で見ている版の後に医師が訂正した | 409 `version-not-latest`。画面は一覧を読み直す |
| 取消した処方・訂正中の処方・院内処方を刷る | 409 `prescription-cancelled`・`correction-in-progress`・`not-outside-dispensing` |
| 投与総量がない・1回量が求まらない・頓用の形が合わない・1行が1枚に入らない | 409 `slip-not-printable`（行の番号つき。`total-quantity-missing`・`once-not-convertible`・`as-needed-*`・`line-too-long-for-slip`）。医師が訂正する。医療機関の所在地・患者の氏名・備考が長すぎるときは `slip-frame-too-long`（処方ごと。医療機関の情報か `remarks` を見直す） |
| 医療機関の情報がない、保険を選んでいない・古い・公費が3つ以上 | 409 `slip-not-printable`（`facility-profile-missing`・`insurance-*`） |
| 二度押し・2つの端末で同時に刷る | 同じ `requestId` は同じ発行。別の `requestId` の2枚目は 409 `slip-already-issued`（再発行の理由を付けて送り直す）。同時の INSERT は一意制約で片方だけ |
| 2つの端末が同じ見本を読み、両方が同じ版を再発行する | 先の1つだけが発行され、遅い方は 409 `slip-preview-changed`（窓の回と違う）。黙って次の回を刷らない（7.1 の手順6） |
| 窓を開いた後に、保険の選び直し・氏名の訂正・医療機関の情報の変更・日付の変わりがあった | 409 `slip-preview-changed`。発行の行を足さない。画面は窓を閉じて読み直し、新しい内容を確かめさせる（17.3） |
| 前の日に渡した紙をなくした・汚した患者が来た | 患者の処方箋の一覧（8.4）からその受付の PS を開き、再発行する（17.1 の入口5）。新しい受付・新しい処方で出し直さない |
| 前の日の受付の、一度も刷っていない処方を刷る | 刷れる。発行の前に 8.1 の `firstSlipAfterServiceDate` で画面が示し、医師に確かめたチェックを求める（17.3） |
| 結果が分からない（503 `commit-outcome-unknown`） | 同じ `requestId` で送り直す（手順3。新しい発行は作らない） |
| 発行の応答が届かず、送り直すまでの間に医師が訂正の下書きを作った | 409 `correction-in-progress`（発行の回・日時・職員つき）。写しは返さず、紙は刷れない。破棄の後の送り直しは同じ写し（7.1 の手順3。3.8） |
| 印刷の画面で取りやめた・紙が詰まった | 発行の記録は残る（サーバーは紙を知らない）。刷り直しは再発行（`print_failed`）。紙には「再発行」と出る（3.1。HZ-565） |
| 古い版・置き換わった紙を渡そうとする | 交付の記録が 409 `slip-not-current` |
| 刷った後に医師が訂正の下書きを作り、刷っておいた紙を渡そうとする | 交付の記録が 409 `correction-in-progress`（7.3 の5）。画面は「医師が訂正中です。渡さずに医師に確かめてください」 |
| 窓口で渡したが交付を記録しなかった紙が、訂正・取消で古くなった | 始末の知らせが出る（交付の記録の有無によらない。4.3）。画面は「交付の記録がありません」と示し、「手元にある」とは示さない。紙が手元になければ「薬局に連絡した」を記録できる（7.4） |
| 前の日の受付の処方を、翌日に訂正・取消した | 今日の受付一覧には出ないが、日をまたぐ一覧（8.3）に出て、受付一覧の見出しに件数が出る |
| 交付・始末を誤って記録した | 今は直せない（15節の13）。始末の前の確かめ（17節）で減らす |
| 疑義照会などで、訂正の後の版の新しい紙が要らない | 医師が「この版は出さない」を理由つきで記録する（7.7）。`newVersionPending` が消え、古い版の紙の始末が済めば 8.3 からも消える。紙を刷らせて知らせを消す道に誘導しない（3.13） |
| 出さないと記録した版を刷ろうとする | 409 `slip-waived`。医師に確かめた後に `waiverAcknowledged` を付けて刷れる（7.1 の4） |
| 出さないと記録したが、実は紙が要った | 刷れば足りる（記録は取り消さない。3.13） |
| 医師でない職員が出さないと記録する | 403、何も書かない（7.7。3.13 の B を採らない） |
| 同じ版の再発行を交付年月日から4日の後に刷る | 刷れる。発行の前に 8.1 の `usePeriodElapsed` で画面が示す（17.4） |
| 保険の有効期間の外 | 刷れる。発行の前に 8.1 の処方ごとの `insuranceOutOfPeriod` で画面が示す（17.4） |
| 権限のない職員 | 403、何も書かない |
| 別の医療機関の処方・発行の ID | 404（行単位のセキュリティ） |
| 開いたままの古い印刷用のページから刷り直す・保存した PDF から刷る | 止められない。紙は同じ発行の番号を持つ（3.1。HZ-565） |
| ブラウザが印刷用の CSS を読まない・倍率を変えた | 枠のはみ出しは通し試験で見る（12.2）。実際のプリンターの差は確かめていないこと（12.3） |

## 11. 危険事象（`hazards.md` への反映案。実装の PR で analyst か実装者が書く）

番号は `m3-m5-remaining-scope.md` 3節の決まり（処方箋は HZ-501〜599）に従い、空いている HZ-560 から使う。領域の表の HZ-501〜599 の行に「処方箋の印刷と交付（REQ-511、`prescription-slips.md`、ADR-0056）」を足す。

**新しい危険事象にするか、HZ-114 の追記にするかの決め方**：HZ-114 は医師の**入力**での基準・単位の取り違えで、起こす人と場面が違う。紙の上の書き方の欠け・誤読（薬局が読み違える）は新しい行（HZ-563）にする。投与総量の**入力**（単位の取り違え、桁）は HZ-114 に追記する（入力の守りは同じ形の型と外部キー）。

| ID（案） | 起こりうること | 対策（この設計） | 確かめる試験（12.1） |
| --- | --- | --- | --- |
| HZ-560 | 古い版・取消した処方・訂正中の処方の処方箋を刷る、古い紙・訂正中の処方の紙を渡す。印刷の後の訂正・取消（とくに受付の日と違う日の訂正）が医事職員に届かず、古い紙について薬局に連絡しない。院内へ訂正した版を画面が院外と表示し、古い紙を今も有効と読む（#996 で足す。17.16 の PS-V10） | 今の確定版だけを勧告ロックの下で確かめて刷る（7.1 の4）。訂正中は刷るのも、発行の送り直しも、交付の記録も止める（3.8・7.1 の手順3・7.3 の5）。交付は `current` の紙だけ（7.3 の4）。印刷の後の訂正・取消で受付一覧の知らせと、受付の日をまたぐ一覧（4.3・8.3）。始末の知らせは交付の記録の有無によらない（4.3） | PS-02〜PS-05、PS-08、PS-21、PS-30、PS-31、PS-33、PS-34 |
| HZ-561 | 再発行・訂正後の発行で、元の紙と新しい紙が同時に出回り、二重に調剤される。再発行で使用期間が延びる。訂正の後に新しい版を刷らず、患者が処方箋なしで帰る。新しい紙が要らない訂正（疑義照会で薬局が変えた量で調剤を済ませた）の後に、知らせを消すために要らない有効な処方箋を刷り、それが患者に渡って二重に調剤される。刷らないまま知らせが積もり、本当に始末の要る件が埋もれる。**#996 で足す**：院外から院内へ訂正した後、古い紙と院内の薬で二重に渡る。2つの端末が同時に再発行して紙が1枚余分に出る。前の日の紙を再発行する入口がなく、新しい処方で出し直して両方が有効に見える。再発行の備考で、別の処方の紙まで使えないと薬局が読み、薬が欠ける。前の日の受付の、一度も刷っていない古い処方を、今日の日付の処方箋として知らせなしに刷り、やめた・変えた薬が調剤される | 発行の鎖と区分（5.4）、紙の「再発行」と備考の文（6.6）、同じ版の再発行は交付年月日を変えない（DB の CHECK。3.7）、古い版の紙（同じ版の再発行で置き換わっていた紙を含む。4.3 の優先の順）は始末の記録まで知らせ続ける（4.3）。訂正の後の版をまだ刷っていないことも知らせる（`NewVersionPending`）。新しい紙が要らないときは、医師が版ごとに「出さない」を理由つきで記録して知らせを消し（3.13・7.7）、記録した版を刷るときは 409 `slip-waived` で確かめさせる。窓で見た中身と違えば発行しない（`previewDigest`。7.1 の手順6）。前の日の受付の処方箋を患者から開いて再発行できる（8.4・17.9a）。前の日の受付の処方を初めて刷るときは、発行の前に注意を出し、医師に確かめたことのチェックを求める（8.1 の `firstSlipAfterServiceDate`。17.3）。出さないの記録は医師だけ（医事職員の誤った記録で患者が処方箋なしで帰らないように）。残り：同じ版の紙が2枚出回ることは止められない（紙に書く文と番号で薬局が気づく形。3.6 で設計の判断として受け入れた）。交付・始末を誤って記録すると直せず、誤った始末で知らせが消えうる（15節の13。始末の前の確かめで減らす）。医師が誤って「出さない」と記録すると、患者が処方箋なしで帰りうる（刷れば直る。患者か薬局からの問い合わせで気づく形） | PS-10〜PS-14、PS-31・PS-32、PS-35、PS-37、PS-46、PS-49・PS-51・PS-52（#996）、PS-48（始末の窓が今の紙・置き換わった紙・古い版の紙を文字で分ける。17.16 の PS-V8） |
| HZ-562 | 別の患者・別の受付の処方箋を刷る・渡す（2つのタブ、窓口で続けて刷る、遅れて届いた発行の応答で前の患者の紙を刷る） | 7.0 の照合（409）、発行・交付・始末の患者の複合の外部キー、どのページにも患者の識別と発行の番号（6.3・6.7）、交付の記録は発行の ID で結ぶ、発行の応答の先頭の ID が頼んだときの開いた回と同じときだけ印刷用の要素に置く（7.1） | PS-06・PS-07、PS-22、PS-40、PS-42（送り直しの 200 を含む。17.16 の PS-V2） |
| HZ-563 | 処方箋の量の書き方が欠ける・誤って読まれる（注射・外用の投与総量の欠け、屯服の1回量、成分量を製剤量と読む、1日量を1回量と読む、古い版のマスタを指す注射の行が内服の書き方で刷られる） | 6節の規則（分量の欄の名前、基準の文字、【原薬量】）、投与総量の必須を薬の投与経路で決める（3.4。行の版によらない）、マスタの読み込みで注射・外用の単位の抜けを拒む、止める理由（7.1 の5）、画面は写しを並べるだけ | PS-15〜PS-19、PS-38、PS-47、PS-44（紙の通し試験。分量の文字の最も長い行と、行の番号「N) 」を含めた段の境目の場合を含む）。残り：医師が紙に収めるために補足（留意事項）を削る訂正をすると、補足の情報が薬局に届かなくなる（止める向きの新しい残り。ソフトは補足の削り方を示さない。実装の PR で、危険事象の一覧の「まだ確かめていないこと」に書く） |
| HZ-564 | 取り消した・古い版の保険、選んでいない保険、別の患者の保険で処方箋が出る。公費だけの組を主保険と取り違えて刷る（HZ-013・HZ-014・HZ-145 の続き）。窓で見た後に保険が選び直され、見たものと違う保険で刷られる。有効期間の外を、交付年月日でなく今日で判定して示す（この2つは #996 で足す） | 3.9（選択がない・古い・別の患者は止める）。保険の版を位置ごとの列で発行に残し（5.4）、後の訂正を一覧で示す。窓で見た中身と違えば発行しない（7.1 の手順6）。有効期間は処方ごとに交付年月日で決める（8.1） | PS-23〜PS-26、PS-50、17.16 の PS-V11 |
| HZ-565 | 印刷の記録と紙の実態が違う（取りやめた印刷が「印刷済み」、刷り直しが「再発行」、開いたままのページ・保存した PDF からの刷り直しが記録に残らない） | 記録は「中身を出した」で、紙の番号で照らす（3.1）。印刷用の要素は刷る間だけ、`no-store`、控えは刷れない。残り：保存した PDF・画面の写しからの刷り直し。刷り直しが多いと「再発行」の目印が薄れる（17節の問い3で、発行の前に `preview` で確かめさせる流れを頼む） | PS-08、PS-44（通し試験） |
| HZ-566 | 医療機関の情報（名称・医療機関コード）が空・誤って刷られる。別の医療機関の情報が刷られる | 情報がなければ止める（3.10）。値の型と CHECK（5.7）。版を発行に残す。医療機関の分離（Access の文脈と行単位のセキュリティ。5.7） | PS-27、PS-29 |

既存の行の直し：

- HZ-114：「まだ確かめていないこと」の「全量（外用・注射の本数）は扱わない」を、投与総量の対策（3.4・5.2・5.3、型 `TotalQuantity`、保存・確定の確かめ）と試験（PS-15・PS-16・PS-43）に置き換える。「起こりうること」に「医師が入れた投与総量が、1日量×日数に対して足りない・多すぎる（例：1日18単位×28日分に1キット）」を足し、対策に「確定前の確認で投与総量を1日量・日数の隣に並べる（7.6）」、残りに「ソフトは計算も比較もしない（3.4 の B を採らない）ので、医師の確認だけが守り」を書く（臨床安全の R5）。
- HZ-141：「印刷は M3-12」を、印刷（送り直しを含む）と交付の記録は 409 `correction-in-progress` で止める（3.8・7.1 の手順3・7.3 の5）と試験 PS-04・PS-08・PS-34 に置き換える。書き手が不在のときの残りに印刷と交付も足す。
- HZ-013・HZ-014：「まだ確かめていないこと」に HZ-564 への参照を足す。
- HZ-145：処方箋の側の守りとして HZ-564 を参照する。

## 12. どう確かめるか

### 12.1 受入テストで確かめる受入条件（実装より先にテスト担当が書く。リスクA）

重要な条件（患者の識別・状態の移り変わり・失敗したときの扱い）に ★ を付けた。実装前の確かめはこの ★ が試験に入っているかを見る。

**発行（印刷）**

- PS-01 ★：医師が確定した院外処方を医事職員が刷ると 201 で、応答の先頭の `prescriptionId`・`patientId`・`encounterId` がその処方のもので、発行の行に刷った職員・時刻・版・第1回が残り、**DB から読んだ `content` の文字列の UTF-8 のバイト列の SHA-256** が `content_sha256` と一致する（CASE-01-R10。3.3）。
- PS-02 ★：下書きだけの処方、取消した処方、院内処方は刷れず、発行の行が増えない。
- PS-03 ★：画面が見ている版の後に医師が訂正を確定していると 409 `version-not-latest` で、何も書かれない。訂正の後の版は刷れる。
- PS-04 ★：訂正の下書きがある処方は 409 `correction-in-progress`。破棄・確定の後は刷れる（HZ-141）。
- PS-39：今日の受付がない患者の処方（前の日の受付）を、閲覧の理由を選ばせる設定の医療機関で `accessReason` なしで刷ると 403 `access-reason-required` で発行の行が増えない。理由を付けると刷れる（9.2）。
- PS-05 ★：取消した処方・訂正で置き換わった版を、古い `versionId` で刷ろうとすると 409 で何も書かれない（REQ-511 の4）。
- PS-06 ★：本文の `patientId`・`encounterId` を別の患者（同じ読みの P1'）・別の受付にすると 409 `prescription-context-mismatch` で何も書かれず、拒否の記録が残る（共通の【患者の照合】）。
- PS-07 ★：別の医療機関の職員が処方の ID で刷ると 404。
- PS-08 ★：同じ `requestId` の送り直しは同じ発行を返し、行が増えない。同じ `requestId` を別の処方に送る・同じ処方で `reissue` の区分か理由を変えて送ると 409 `request-id-reused`。送り直しの前に医師が訂正を確定していると 409 `slip-not-current` で写しを返さない。訂正の下書きがある間の送り直しは 409 `correction-in-progress` で写しを返さず行も増えず、破棄の後の送り直しは 200 で同じ発行（HZ-560・HZ-141）。別の `requestId` で2枚目を送ると 409 `slip-already-issued`。同時に2つ送ると発行は1つ。発行済みの後に中身（氏名・保険など）が変わっても、同じ `requestId` の送り直しは 200 で同じ写し（`previewDigest` は送り直しの比べに入らない。7.1 の手順3）。
- PS-09：管理栄養士・設定で許していない看護師は 403 で何も書かれず、設定で許した看護師は刷れる。権限のない職員が本文の患者を違えて送っても 403 で、取り違えの未遂の拒否の記録は増えない（7.0 の順）。

**再発行・訂正後**

- PS-10 ★：同じ版の再発行は理由の区分が要り、第2回の写しに「再発行（第2回）」と備考の文（6.6。「同じ処方の」と直前の発行の番号が入り、日付は入らない。第3回では第2回の番号と「第2回まで」）が入り、交付年月日が第1回と同じ。区分 `correction` は 400。
- PS-11 ★：訂正の後の版の最初の発行は区分 `correction` に限られ、交付年月日は発行の日。備考に「同じ処方の」が入る（6.6）。
- PS-12 ★：DB：同じ版で交付年月日の違う第2回、版が変わったのに `correction` でない発行、版が戻る発行、前の番号の飛ぶ発行、別の処方・別の患者の版を指す発行、刷る医師が確定した医師でない発行が、実行用の接続の直接の INSERT で拒まれる。
- PS-13：同じ版の再発行を、交付年月日 + 3日（交付の日を含めて4日目）に刷ると `usePeriodElapsed = false`、交付年月日 + 4日（5日目）に刷ると `true`（境界。3.7 の式）。発行の前に読んだ 8.1 の `usePeriodElapsed` も、4日目で偽・5日目で真で、続けて発行した応答と同じ。`usePeriodLastDate` は交付年月日 + 3日。
- PS-14：`other` で理由がない再発行は 400、DB も拒む。第1回に理由だけを入れた行は DB が拒む（5.4）。
- PS-50 ★（窓で見た中身と刷る中身。7.1 の手順6。#996）：8.1 を読んだ後に、(a) 別の使える保険に選び直す、(b) 患者の氏名を訂正する、(c) 医療機関の情報の新しい版を書く、(d) 日付が変わる、のそれぞれで、読んでおいた `previewDigest` の発行は 409 `slip-preview-changed`、発行の行が増えず、応答に中身も何が変わったかもなく、拒否の記録が残る。読み直した値なら刷れ、写しは読み直した `preview` と同じ。紙の中身が変わらない変更（カナだけの訂正）では止まらない。`previewDigest` がない・形が違うと 400。`printable` が偽の処方の `previewDigest` は `null`。
- PS-51 ★（再発行どうしの競合。HZ-561。#996）：第1回の後、2つの端末が同じ見本を読み、両方が `lost` で再発行すると（順に送る・同時に送るの両方）、発行は第2回の1つだけで、遅い方は 409。読み直すと第3回の見本になり、改めて送れば刷れる。
- PS-52 ★（前の日の受付の処方を初めて刷る。HZ-561。#996）：8.1 の `firstSlipAfterServiceDate` が、(a) 前の日の受付の、一度も刷っていない院外処方で真（保険を選んでいなくて `printable` が偽でも真）、(b) 今日の受付の、一度も刷っていない処方で偽、(c) 前の日の受付で刷った後の同じ版の再発行で偽（紙を始末した後も偽）、(d) 前の日の受付の、刷った後に訂正した版で偽。時計を進めて日付をまたぐと (b) が真になり、またぐ前に読んだ `previewDigest` の発行は 409 `slip-preview-changed`。真の処方も、読んだ `previewDigest` で刷れる。`serviceDate`・`serviceDateIsToday` が受付の診療日と合う。

**量の書き方**

- PS-15 ★：内服・成分量の内服・インスリン（時点ごと＋投与総量）・頓用の架空の処方の写しが、6.2 の例の文字と一致する（分量の欄の名前、基準の文字、【原薬量】、1日量の「時点ごとに異なる」）。
- PS-16 ★：注射・外用の薬の行に投与総量がない確定版は 409 `slip-not-printable`（`total-quantity-missing`、行の番号）で刷れない。前提に、**古い版のマスタ（2026.12.3）のインスリン（`ZX0101`・`ZXI001`。その版には投与総量の単位がない）を指す確定版**と、今の版（2026.12.4）のインスリンを指す確定版の両方を入れ、どちらも止まる（行の版によらない。3.4。臨床安全の S3）。止まった処方は、訂正で今の版の薬を選び直して投与総量を入れると刷れる。
- PS-17 ★：1日量で入れて1回量に割り切れない行は `once-not-convertible` で刷れない。頓用で1日量・日数の行は刷れない。
- PS-18：写しのどの文字にも「×3」「3×」「分3」と全角の数字・「,」がない。
- PS-19：行の段の合計がページの容量（6.7）を超える処方は複数ページに割られ、どのページの写しにも患者の欄・発行の番号・「N枚中M枚目」がある。1つの行をページの間で割らない。
- PS-47 ★（紙に収まる量。臨床安全の S1、設計の M1・M2）：ちょうど上限の段の行（`SlipRowsPerPage − 2 − 超過` 段）は刷れ、上限＋1段の行は 409 `slip-not-printable`（`line-too-long-for-slip`、行の番号）で発行の行が増えず、8.1 の `blockers` にも同じ符号が出る。上限の行が1枚目でなく2枚目以降に送られても、続きの印・「以下余白」を含めて容量に収まる（各ページの段の合計が容量以下）。分量の文字が長い行（「1日分量 時点ごとに異なる（用法及び用量の欄）」、桁の上限の値に【原薬量】を付けたもの、桁の多い投与総量）が、分量の段を数えた上で収まり、分量の段が薬名の段より多いときも切れない。医療機関の所在地・患者の氏名・備考が基準を超えると、その分だけ容量が減り、減らしても収まらないときは `slip-frame-too-long`。字の幅は半角・全角・半角カナの混じった値で、段の境目（ちょうど1段・1字超え）を当てる。**段の境目には行の番号の分を含める**（臨床安全の N1）：行の番号が1桁（幅 1.5）のとき薬名が全角20字（合わせて 21.5）は1段、21字（22.5）は2段。2桁（幅 2。10行目以降）のとき薬名が全角20字（22）は1段、21字（23）は2段。この組で、容量いっぱいまで詰めたページ（境目の行を並べて、段の合計がちょうど容量）が収まり、1字足すと次のページに送られる（または `line-too-long-for-slip`）。10行目以降の行を含む処方（11行以上）でも同じ。同じ入力で `preview` の `pages` と発行の写しの `pages` が同じ割り方になる。
- PS-38 ★：マスタの新しい版のファイルで、注射・外用の薬に `totalUnits` がないものは読み込みが `master-total-units-missing` で拒まれる。今の版（2026.12.1〜.3）の読み込み直しは拒まれない（3.4。臨床安全の R6）。

**交付・始末・知らせ**

- PS-20 ★：今の紙の交付を記録すると、渡した職員・時刻が残る。同じ紙の2度目は 409（同じ `requestId` の送り直しは 200）。同じ `requestId` を別の紙の交付に送ると 409 `request-id-reused`。始末も同じ形（送り直しは始末の後の状態でも 200、別の紙・別の `outcome` なら 409）。
- PS-21 ★：置き換わった紙・古い版の紙・始末した紙の交付は 409 `slip-not-current` で何も書かれない。
- PS-22 ★：交付・始末の本文の患者・受付が違うと 409 で何も書かれない。
- PS-30 ★：刷った処方を訂正・取消すと、訂正の確定・取消の応答の `printedSlipAffected` が真、受付一覧のその受付の行だけ `prescriptionSlipReissueRequired` と `prescriptionSlipSettlementRequired` が真。交付の記録の有無によらず `prescriptionSlipSettlementRequired` が真になる（交付した紙・交付を記録していない紙の両方で確かめる）。8.1 の紙の `handover` が `recorded`・`not-recorded` で分かれる。
- PS-31 ★：古い版の紙の始末（回収・薬局に連絡のどちらでも）を記録すると `prescriptionSlipSettlementRequired` が消える。訂正後の紙を刷っただけでは消えない。**交付を記録していない紙にも `pharmacy_notified` を記録できる**（臨床安全の S2）。
- PS-32：始末した紙の交付は DB のトリガーで拒まれる。
- PS-33 ★（受付の日をまたぐ。臨床安全の S1）：前の日の受付の処方を刷って交付し、今日（日付を進めた時計で）医師がその処方を訂正する。今日の受付一覧にはその受付の行が出ないが、日をまたぐ一覧（8.3）にその処方が `settlementRequired = true` で出る。そこから 8.1 を開いて古い紙の始末を記録すると 8.3 から `settlementRequired` が消え、新しい版を刷ると `newVersionPending` も消えて一覧から消える。取消・院内への訂正でも同じ（どちらも `newVersionPending` は立たない）。別の医療機関の処方は出ない。8.3 の応答に薬名・量が含まれない。
- PS-34 ★（訂正中の交付。臨床安全の S5）：刷った後に医師が訂正の下書きを作ると、その紙の交付は 409 `correction-in-progress` で何も書かれない。訂正を破棄すると交付を記録できる。訂正を確定すると紙は `outdated` になり、交付は `slip-not-current`、始末（`pharmacy_notified`）は記録できる。
- PS-35 ★（状態の重なり。臨床安全の S4）：第1回（版1）を刷り、同じ版で第2回（`lost`）を刷ると、第1回は `replaced`。その後に訂正を確定すると、第1回・第2回のどちらも `outdated` になり、`settlementRequired` が真。第1回・第2回の両方を始末するまで消えない。`print_failed` で置き換わった紙も訂正の後は `outdated` で、`retrieved` で始末できる。
- PS-36：始末の送り直しで、同じ `requestId`・同じ紙・別の `outcome` は 409 `request-id-reused`。
- PS-46 ★（出さないの記録の口。臨床安全の S6）：医事職員・看護師は 403 で何も書かれない（権限のない職員が本文の患者を違えても、取り違えの未遂の記録は増えない）。本文の患者・受付が違うと 409 `prescription-context-mismatch` で何も書かれず拒否の記録が残る。古い `versionId` は 409 `version-not-latest`、訂正の下書きがあると 409 `correction-in-progress`、一度も刷っていない処方・今の版をもう刷った処方・取消した処方・院内処方は 409（`slip-waiver-not-applicable`・`prescription-cancelled`・`not-outside-dispensing`）で、どれも行が増えない。同じ `requestId` の送り直しは記録の後でも 200（行は1つ）、同じ `requestId` を別の処方に送る・`reason` か `note` を変えて送ると 409 `request-id-reused`、別の `requestId` で同じ版に2つ目を送ると 409 `slip-waiver-already-recorded`。`other` で補足がないと 400、DB も拒む。DB：別の処方・別の患者の版を指す行、同じ版の2行目が、実行用の接続の直接の INSERT で拒まれ、UPDATE・DELETE も拒まれる。監査 `prescription.slip_waived` が1件残り、補足に `note` が入らない。
- PS-37 ★（新しい版の刷り待ち。臨床安全の R3・S6）：刷った処方を訂正し、古い紙を始末しただけでは `newVersionPending` が真のまま（受付一覧の `prescriptionSlipReissueRequired` も真）。訂正の後の版を刷る（区分 `correction`）と消える。院内への切り替えの訂正、取消では立たない。**疑義照会の場面**：版1を刷って交付し、翌日（日付を進めた時計で）医師が版2へ訂正し、医事職員が版1の紙に `pharmacy_notified` を記録し、医師が版2に出さないの記録（`pharmacy_inquiry`）をすると、`newVersionPending` が偽になり、受付一覧の `prescriptionSlipReissueRequired` も偽になり、8.3 からその処方が消える（発行の行は増えない）。その後に版2を刷ろうとすると 409 `slip-waived` で発行の行が増えず、`waiverAcknowledged: true` を付けると刷れる。別の組で、版2に出さないの記録をしたまま（刷らずに）版3へ訂正すると、版3について `newVersionPending` が再び真になる（記録は版ごと。3.13）。

- PS-49 ★（患者の処方箋の一覧。8.4。HZ-561。#996）：前の日の受付で刷って交付し、訂正も取消もない処方が、8.3 には出ず 8.4 に出て、その `encounterId` で 8.1 が読め、同じ版の再発行ができる。医事職員が読める。一度も刷っていない前の日の院外処方も出る。発行のない院内の処方・下書きだけの処方は出ない（8.1 と同じ条件）。同じ読みの P1・P1' で、互いの処方が出ない。別の医療機関の患者は 404。管理栄養士・設定で許していない看護師は 403。今日の受付がなく理由を選ばせる設定なら、理由なしは 403 `access-reason-required`。閲覧の記録が1件残る。応答に薬名・量がない。50 件を超えると `truncated` が真で、残るのは受付の時刻の新しい50件（1つの受付に処方が2つあるデータで）。処方と受付を取消した後も、始末の要る紙のある受付が出る。**今日の受付もある患者**では、理由を選ばせる設定でも、理由なしで 8.4・前の日の受付の 8.1・控え（7.5）・再発行（7.1）が通り、閲覧の記録が `patient.viewed` になる（今日の受付が取消されていれば 403）。

**保険・医療機関・設定**

- PS-23 ★：保険を選んでいない受付の処方は刷れない（8.1 の `insurance` が `not-selected`）。保険なしを選んだ受付は保険の欄が空で刷れる（`no-insurance`）。公費だけの組を選んだ受付は、写しの `insurance.main` が `null` で公費が第1公費に入り、発行の行の `main_insurance_version_id` が NULL・`public_expense1_version_id` が公費の版になる。主保険だけの組と見分けられる。
- PS-24 ★：選んだ保険を直した・取り消した後は `insurance-selection-stale` で刷れない。選び直すと刷れ、写しは新しい版の番号。
- PS-25：公費が3つの選択は刷れない。2つなら第1公費・第2公費に入る。
- PS-26：交付年月日が保険の有効期間の外でも刷れ、`insuranceOutOfPeriod` が真。1つの受付に処方が2つあり、片方が同じ版の再発行（交付年月日が前の日）のとき、8.1 の `insuranceOutOfPeriod` が処方ごとに分かれ、それぞれ発行の応答と同じ（交付年月日には有効で今日は期限切れの保険なら、再発行は偽、もう片方の第1回は真）。8.1 の `insurance` に `outOfPeriod` がない。
- PS-27 ★：医療機関の情報がない医療機関では刷れない。書けるのは `settings.update` を持つ職員だけで（ほかの職員は 403 で何も書かれない）、`expectedVersion` の競合は 409。値の形の誤り（都道府県番号 48、医療機関コード 6桁・末尾の改行、名称の制御文字）は 400、DB も拒む。書くと監査 `facility.profile_recorded`（対象 `FacilityProfileVersion`）が1件残り、補足に名称・所在地が入らない。同じ `requestId` の送り直しは同じ版、中身を変えると 409 `request-id-reused`。`access.facility_profile_version` の UPDATE・DELETE は実行用の接続で拒まれる。
- PS-29 ★（医療機関の分離。セキュリティの M1、コードレビューの M3）：2つの医療機関 A・B に別々の医療機関の情報の版を入れる。A の職員の `GET /api/facility-profile`・`IFacilityProfileDirectory.GetCurrentAsync`・A の処方の発行の写しの `facility` に B の値が出ない（逆も）。B の版の ID を A の文脈で `GetVersionAsync` すると `null`。B に版がなく A にだけあるとき、B の職員の発行は `facility-profile-missing` で止まる（A の版で刷られない）。分離の目録の試験に `access.facility_profile_version` が載り、行単位のセキュリティがアプリの役割（`zero_app`）で効く（照会の共通フィルタを外しても B の行が見えないことを、行単位のセキュリティだけで確かめる）。
- PS-28：設定 `signature_mode = signature` の写しには医師の氏名がなく署名の欄、既定では氏名と押印の枠。

**順番を変えても成り立つか**（`design-and-verification.md` 3.5）

- PS-40 ★：P1・P1'（同じ読み）の受付と処方を用意し、操作（発行、再発行、交付、始末、出さないの記録（`waiverAcknowledged` の有無を含む発行も）、訂正の作成・確定・破棄、取消、相手の ID で送る）を `System.Random(1245)` などの固定の種（交付・始末・出さないの記録が受け付けられる列になるものを選ぶ）で並べた列を流し、操作ごとに次を確かめる。「どの発行も、作られた時点でその処方の今の確定版を指し、訂正の下書きがなかった」「発行の送り直し（同じ `requestId`）が 200 で写しを返すのは、その時点でその紙が `current` で、処方に訂正の下書きがないときだけ（7.1 の手順3）。それ以外は 409 で行が増えない」「`current` の紙は処方ごとに高々1枚」「交付の記録はその時点で `current` で、処方に訂正の下書きがなかった紙にだけある」「各発行の状態が 4.3 の優先の順で1つに決まり、版が今の確定版でない（または処方が取消された）始末のない紙はどれも `outdated`（`replaced` にならない）」「`settlementRequired` が、`outdated` の紙があることと一致し、交付の記録の有無に左右されない」「`newVersionPending` が、取消されておらず院外で、最後の発行の版が今の確定版より古く、今の確定版に出さないの記録がないことと一致する」「出さないの記録はどれも、記録した時点でその処方の今の確定版を指し、その時点で最後の発行の版がそれより古かった」「出さないの記録のある版の最初の発行は、`waiverAcknowledged` を付けた要求からだけ作られた」「受付一覧の `prescriptionSlipReissueRequired` が、その受付の処方の `settlementRequired` か `newVersionPending` と一致する」「P1' の操作で P1 の発行・交付・始末が増えない」「8.1 を読んでから発行を送るまでの間に別の操作をはさんだとき、発行できたなら、写しの中身（`slipLabel`・`issueNumber`・`reissue.cause` を除く）は読んだ `preview` と同じ」。操作に「時計を1日進める」も混ぜ、日をまたいでも 8.3 の一覧が上の印と一致することを確かめる。落ちたら種と操作の列を出す。

**投与総量（処方の側）**

- PS-41：マスタの新しい版（`totalUnits` あり）を読み込め、今の版（2026.12.1〜.3）の読み込み直しが要約値の違いで止まらない（今の版の要約値が変わっていない）。`drug_total_unit` の UPDATE・DELETE・TRUNCATE が所有者でも拒まれる。
- PS-43 ★：投与総量の単位でない単位・桁を超える値・片方だけの投与総量の行が、API で 400、実行用の接続の直接の INSERT でも拒まれる。投与総量の単位を持たない薬（内服）に投与総量を入れると拒まれる。投与総量の要る薬（注射・外用）の行は揃わず（`complete = false`）、確定が 400。写すと投与総量も写る。

**写しと書き出し**

- PS-45 ★（写しの要約値。コードレビューの M2）：発行 → 書き出し → 別の医療機関への取り込みで、`content` の文字列と `content_sha256` が変わらず、取り込みの `orders.slip_content_digest_mismatch` で拒まれない。写しの文字列を1文字変えた書き出し、写しの項目の型・長さ・`pageCount` と `pages` の数が合わない書き出し、行の列と重なる写しの項目（`issueNumber`・`slipDate`・`formEdition`・`slipLabel` の番号・`patient.patientNumber`）が行と違う書き出し（要約値は作り直してある）、写しの文字に書式の文字（双方向の制御）を入れた書き出しが、それぞれの規則の符号で拒まれる（13節）。

**わざと壊す確かめ**（実装の PR に書く）：7.1 の手順4の今の版の確かめを外す（PS-03・PS-05 が落ちる）、訂正中の止めを外す（PS-04）、交付の訂正中の止めを外す（PS-34）、7.0 の照合を外す（PS-06・PS-22）、7.3 の手順4を外す（PS-21）、始末の要る判定を「再発行があれば消える」に変える（PS-31）、状態の優先を `replaced` が先に変える（PS-35）、始末の要る判定を「交付の記録がある紙だけ」に変える（PS-30・PS-31）、日をまたぐ一覧を今日の受付に絞る（PS-33）、同じ版の交付年月日の CHECK を外す（PS-12）、投与総量の要る判定を外す・行の版の `drug_total_unit` の有無に変える（PS-16・PS-43）、医療機関の情報の行単位のセキュリティを外す（PS-29）、要約値を DB から読み戻した値の再直列化で作る（PS-45）、`NewVersionPending` の条件から出さないの記録を外す・出さないの記録を版でなく処方で見る（PS-37）、7.1 の `slip-waived` の確かめを外す（PS-37）、7.7 の権限を `prescription.print` に変える（PS-46）、`previewDigest` の照らしを外す（PS-50・PS-51）、照らすのを保険だけにする（PS-50 の (b)(c)(d) と PS-51）、8.4 の患者の絞りを外す（PS-49）、今日の受付の有無を読む受付の日で決める形に戻す（PS-49）、`firstSlipAfterServiceDate` の日付の条件・発行が1枚もない条件を1つずつ外す（PS-52）。

### 12.2 画面と通し試験

- PS-48（通し試験。始末の窓。臨床安全の S4）：古い版の紙の行・今の紙の行・再発行で置き換わった紙の行で［始末を記録する］の窓を開き、それぞれ紙の状態の言葉（17.5）が出る。今の紙の窓には「有効な処方箋がなくなります」の注意が、記録の前に（［始末を記録する］を押す前に）出る。古い版の紙の窓にはその注意が出ない。
- PS-42 ★（通し試験 `web/e2e/`）：2つのタブで P1・P1' の受付を開き、P1' のタブで刷っても P1 の発行が増えず、P1 の印刷用のページに P1' の氏名が出ない（逆も）。同じタブで P1 の発行を頼み、応答を遅らせて P1' を開いた後に届けると、P1 の写しが印刷用の要素に置かれない（7.1 の応答の照らし。臨床安全の R2）。503 `commit-outcome-unknown` の後の送り直し（200）の応答を遅らせ、その間に P1' を開いた後に届けても、同じく置かれない（臨床安全の S3）。窓を Esc で閉じた後に届いた写しも置かれない。CASE-01 の場面10（医事職員が刷って交付を記録する）を `case01.e2e.ts` に足す。
- PS-44（通し試験）：印刷用のページを Playwright の `page.pdf({ format: 'A5' })` で PDF にし、ページ数が写しの `pageCount` と同じで、最も長い架空の値を**同時に**当てても枠からはみ出さない（要素の大きさを測る）：薬名200文字・補足200文字・分量の文字の最も長い形（時点ごとに異なる、桁の上限に【原薬量】、桁の多い投与総量）・氏名と所在地と名称の上限・再発行の文・`remarks` の上限。上限の行が2枚目以降に送られる処方も含める。**段の境目の場合**：行の番号「1) 」と「10) 」を含めて、薬名がちょうど1段（番号1桁なら全角20字、2桁なら20字）の行と、その1字上の行を、容量いっぱいまで詰めたページ（1枚目 14段・2枚目以降 13段）。番号の分を数えずに「22字ちょうど」の薬名を詰めると紙で折り返して段が増え、枠をはみ出す。これを要素の大きさで測る。収まらない組は印刷が止まること（PS-47）。`afterprint` の後に印刷用の要素がないこと、アプリの画面を印刷の CSS で開くと「この画面は、渡すための紙ではありません」だけになることを見る。
- 画面の側の試験は 17節に ux-designer が並べる。

### 12.3 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空のデータで CASE-01 の場面10 を画面で通し、実際の Chromium の印刷の画面（ヘッドレスでなく）で、A5・余白0・倍率100% でヘッダー・フッター（URL・日付）が出ないことを見る。出るなら印刷の画面の設定の手順を画面の文言に入れる（17節）。実際のプリンターでの差は確かめられないので「確かめていないこと」に書く。
- curl で、別の患者の処方の ID で刷る・古い版で刷る・古い紙を交付する・訂正中に刷る、を送り、応答と DB の行を見る。ログに薬名・量・保険の番号が出ないことを見る。
- 空の DB と、架空のデータ（確定したインスリンの処方を含む）の入った DB の両方に移行を当てる（行の新しい列が NULL で CHECK を満たし、インスリンの処方は印刷で `total-quantity-missing` になる。受入テストでは PS-16 が同じことを古い版のマスタを指す確定版で確かめる）。

## 13. 書き出し・取り込み（`tenant-export.md` に節を足す）

- 項目の種類 `orders.prescription_slip`・`orders.prescription_slip_handover`・`orders.prescription_slip_settlement`・`orders.prescription_slip_waiver`・`access.facility_profile_version`（Access の部分。Access の取り込みは他のモジュールより先なので、発行の行より先に入る）を足す。`orders.prescription_line` に `totalAmount`・`totalUnit`・`totalUnitDecimals` を足す。形の版を1つ上げる（実装の時点の最新 + 1）。古い版の書き出しは、投与総量なし・発行なし・出さないの記録なし・医療機関の情報なしとして取り込む。
- マスタは今のまま書き出さない（ADR-0039）。新しい版のマスタのファイル（`totalUnits` を含む）を取り込み先の ZERO が持っていなければ、今の規則どおり取り込みを止める。
- 入れる順：処方の版の後に発行（番号の順）、その後に交付、始末、出さないの記録（出さないの記録は版だけを指すので、発行との順は問わない）。DB の外部キー・CHECK・トリガー（5.6）は取り込みでも働く。
- 写し（`content`）は、書き出しのファイルに **JSON の文字列の値**（`"content": "{\"schema\":1,…}"`）として書き、取り込みはその文字列をそのまま `content` に入れる。オブジェクトとして埋め込まない（埋め込むと書き出し・取り込みの直列化で文字列が変わり、要約値が合わなくなる。3.3）。
- 取り込みで確かめること（規則の符号で、どのファイルの何行目かを出して拒む）：発行の患者が処方の患者と同じ（`orders.slip_mismatch`）、発行の写しの要約値が、`content` の文字列の UTF-8 のバイト列から作り直した値と同じ（`orders.slip_content_digest_mismatch`）、発行の時点で刷った職員が `prescription.print` を持つ職種（`IPortableStaffCheck`。看護師は、`PortableStaffUse` の決まり「△は、設定が v1 の範囲外なので許す」（`AccessPortability.cs`）のとおり受け入れる。コードレビューの R5）、交付・始末の職員も同じ、出さないの記録の職員が `order.confirm` を持つ職種（医師）で、記録の患者が処方の患者と同じ（`orders.slip_waiver_mismatch`）、医療機関の情報の版のつながりと、記録した職員が `settings.update` を持つ職種（Access の部分の中で確かめる）。
- 写しの中身の確かめ（セキュリティの R1）：要約値は誰でも作り直せるので、要約値の一致だけでは細工した写しを止められない（例：P1 の発行の行に、P2 の氏名・患者番号を入れた写しを要約値ごと作り直して入れると、控え（7.5）が先頭の `patientId` は P1 のまま P2 の氏名を見せる）。そこで取り込みで次を確かめる。
  - 形：6.8 の項目・型だけからなり（知らない項目は拒む）、文字の長さが上限の中、`pageCount` と `pages` の数と行の `page_count` が一致する（`orders.slip_content_invalid`）。
  - 文字：写しのすべての文字の値に、自由記述の文字の共通の拒否（`patients.md` 4.3。制御文字・書式の文字・対になっていないサロゲート）を当てる（`orders.slip_content_invalid`）。
  - 行と重なる項目：`issueNumber`・`slipDate`・`formEdition`・`slipLabel` の第N回と発行の ID の先頭8文字・`prescriber.signatureMode` が発行の行の列と一致する。`patient.patientNumber` が、発行の行の患者の患者番号（Patients の公開の口で読む）と一致する（`orders.slip_content_mismatch`）。氏名・保険の番号は、刷った時点の版の値で、取り込み先の今の版と違ってよいので照らさない。
  - レビューでは推奨（M3-12c で直す）だったが、設計に書いておけば実装の手間は小さいので、M3-12c の受入条件に入れる（PS-45）。
- 発行の `facility_profile_version_id` が取り込み先にあること（同じ書き出しの中で、先に Access の部分で入る）。
- 元の入口（API）が境界でかける検査を、取り込みでも同じ関数でかける（lessons「書き出し・取り込みの範囲に表を足すとき」）：医療機関の情報の値の形（5.7）と文字の共通の拒否、再発行の理由・始末の補足・出さないの記録の理由の区分と補足の長さと文字、投与総量の桁と単位（行の外部キーと同じ確かめ）、発行の鎖・区分・交付年月日の規則（5.4 の CHECK と同じ規則をアプリでも当てて、どのファイルの何行目かを出す）、保険の版の列（第1公費なしに第2公費を持たない）。画面は写しを文字としてだけ描く（6.8）。

## 14. チケットの分け方（PM へ）

触るモジュールが Orders・Reception・Access に広がった（4.1）ので、次の分け方を勧める。どれもこの設計メモを「設計」の欄に書けば、新しい設計メモは要らない。

| 案 | 目的 | 受入条件 | 依存 | リスク | 触るモジュール |
| --- | --- | --- | --- | --- | --- |
| M3-12a 医療機関の情報 | 処方箋・文書に刷る医療機関の届け出た情報を持つ | 3.10・5.7・8.2、PS-27・PS-29、書き出し（13節の該当分）。とくに：別の医療機関の職員で `GET /api/facility-profile`・`IFacilityProfileDirectory` に相手の値が出ない（2つの医療機関に別々の版を入れて確かめる）、分離の目録の試験に `access.facility_profile_version` が載り、行単位のセキュリティがアプリの役割で効く、監査 `facility.profile_recorded` が残る、関門のファイル（`DatabasePrivilegeRules.cs`）に性格 `finalized` で載る、`AccessModule.AppendOnlyTables` を新しく作り起動時の確かめ（`DatabaseRoleGuard` の7）に載る（5.1） | なし | **A**（医療機関ごとのデータ分離の表と、監査の新しい操作を足す。`workflow.md` の「リスク区分」。セキュリティの M1、コードレビューの M3） | Access、Audit、宿主（`src/Zero.Api/DatabaseRoleGuard.cs` の `AppendOnlyTables`。コードレビューの P2） |
| M3-12b 投与総量 | 注射・外用の投与総量を処方に入れ、確定で揃っていることを求める | 3.4・3.5・5.2・5.3・7.6、PS-16 の処方の側（確定で止まる）・PS-38・PS-41・PS-43、HZ-114 の追記、書き出し（行の列）、3.4 の申し送り（臨床安全の R9：2026.12.4 を配布物に入れて起動時に読み込む、読み込まれていないときの文言） | なし | A（用量・単位） | Orders |
| M3-12c 処方箋の発行・交付・始末 | REQ-511 の1〜6 | 3.6〜3.9・3.13・4.3・5.4〜5.6・5.8・6〜11・13節、PS-01〜PS-26・PS-28・PS-30〜PS-37・PS-39・PS-40・PS-45〜PS-47、PS-27・PS-29 のうち発行に関わる残り（医療機関の情報がない医療機関では刷れない、発行の写しの `facility` に別の医療機関の値が出ない、自分の版がない医療機関の発行が `facility-profile-missing` で止まる。API・DB・公開の読みの側は M3-12a の #910 で済み）、HZ-560〜566。6.7 の段の数え方と `line-too-long-for-slip`・`slip-frame-too-long`（PS-47）、CASE-01-R10、8.3 の申し送り（臨床安全の R8、セキュリティの P1・E2） | M3-12a、M3-12b、#90（済み） | A | Orders、Reception（公開の読みと型）、Audit |
| M3-12d 画面（#996） | 17節の画面と、17.18 の API の追加 | 17節の受入条件、PS-42・PS-44・PS-48。API の側は PS-08・PS-10・PS-11・PS-13・PS-26 に足した分と PS-49〜PS-52 | M3-12c（API）と 17節の取り込み | A（どの患者の紙かを見せる・確定の操作の画面と、発行の照らし） | 画面、Orders |

M3-12a と M3-12b は同時に進められる（別のモジュール）。M3-12c と M3-12d は1つのチケットにまとめてもよい（画面の設計が先に取り込まれていれば）。#541 は M3-12c に当て、ほかを新しいチケットにするかは PM が決める。

## 15. 未決事項

1. 1枚に受付の院外の処方をまとめるか（3.2 の B）。同じ受付で院外の処方を2つに分ける場面が架空の流れで繰り返し出たら見直す。
2. 様式の版の追加：2027-03-01 施行の様式（処方欄に「一部保険外療養」の列）を、施行の日より前に足す（`form_edition` の CHECK を広げ、交付年月日で版を選ぶ）。対象医薬品の告示と記載要領の書き方は未確認（`prescription-form.md` 5節）。PM はこの日付の入った改善候補のチケットを起こす。
3. 変更不可・患者希望・備考の負担の区分（「高一」など）・14日を超えた理由：処方・保険の項目を足すときに。
4. 使用期間の指定（4日を超える・3日以内）：処方の項目に足すときに、3.7 の再発行の規則と合わせて決める。
5. 公費が3つ以上の受付（様式の欄は2つ）。
6. 印影の画像：実在の患者に使う前に、押印に代えてよいかの照会をオーナーが判断する（区分3。`prescription-form.md` 4節の2）。今は作らない。
7. 刷る医師の氏名を、職員の表示名とは別の「保険医の登録の氏名」の項目に持つか（表示名に通称を使う医療機関で食い違う）。Access の職員の項目を足すチケットで。
8. 内服用滴剤：記載要領では投与総量だが、今の `route`（`oral`）では内服と見分けられない。架空のマスタに足すときに、薬に「投与総量が要る」区分か剤形の列を足し、3.4 の判定（注射・外用）に加える。投与総量の単位をマスタに持たせるだけでは「要る」にならない（3.4 の判定は `route` で決めるため）。
9. 会計連携（レセコン）への投与総量の送信：今は送らない（`billing-medical-data.md` 4.4・11節の3）。注射・外用の請求に要るので、BL の次の変更で決める。
10. FHIR：投与総量は MedicationRequest の `dispenseRequest.quantity` に変換できる。変換のチケットで。
11. 院内処方の薬袋・薬剤情報提供書：範囲の外。
12. 紛失による再交付の保険の扱い（請求の区分。患者の自己負担になるか）：一次資料で確かめていない（臨床安全のレビューの確認事項）。PM は `researcher` の調査のチケットを起こす。結果によって、再発行の区分 `lost` を会計連携に知らせるかを決める（今は知らせない）。
13. 交付・始末の記録の誤りを直す道（5.6）：今は作らない。架空の流れで誤記録が問題になったとき、または実在の患者に使う前の見直し（`before-production` で積む）で、取消の表（試みの番号と部分の一意の索引。ADR-0041 の破棄と同じ形）を足すかを決める。それまでの残りは HZ-561 に書く。
14. 時点ごとに量が違う内服の分量の欄に1日量の合計を併記するか（6.2。臨床安全の R4）：記載要領は内服の分量を1日分量とするが、REQ-402 の14 は時点ごとに違うときは1日量を入れないと決めている。要求の側の判断なので、`analyst` に REQ-402 の14 の見直し（Q-21 と一緒に）を回す。直すなら、合計は `DailyFromTimed` の値をそのまま刷れる（計算は量の型の1か所）。
15. 印刷の画面で取りやめる・紙詰まりで、患者の受け取る紙の多くに「再発行」が付き、目印が薄れる（臨床安全の R7）：17節の問い3で、発行の前に `preview` で確かめさせる流れを `ux-designer` に頼んだ。それでも多ければ、発行と印刷の完了を分ける（印刷の後に「刷れた」を記録する）案を見直す。
16. API の応答に既定で `Cache-Control: no-store` を付ける（セキュリティのレビューの既存の問題 E1。main に前からある）：この設計では、処方箋の口（7.1・7.5・8.1・8.3）にだけ付ける。全体の既定にするのは `SecurityHeaders.cs` の変更で、本番前（`before-production`）として PM がチケットを起こす。
17. 受付一覧で、「保険なし」を選んだ受付と、まだ選んでいない受付を見分ける（17.6。PR #1046 のコードの R1）：今は一覧の「保険：未選択」がどちらにも出る。`insuranceSelected` を真偽でなく3つの値（選んだ・保険なし・未選択）で返す変更になるので、受付一覧の項目を次に足すときに `reception-insurance.md` 6.4 と一緒に決める。

## 16. 他の文書の変える箇所（実装の PR で直す。食い違いを残さないため、この PR では印だけ足す）

- `prescriptions.md` 13節の2：この設計の 3.4 で決めた（印を足した）。13節の15：処方箋の印刷を許された職員には、受付の処方箋の一覧（8.1）で今の確定版の印字の行を見せる、で決着（印を足した）。15.9 の2：3.6 の C のとおり、知らせを消すのは古い版の紙の始末の記録（4.3）で、訂正中の印刷は止める（3.8）（印を足した）。5.3 の冒頭の NULL 可の外部キーの一覧に投与総量を足す、6.4 の3・6.7・7.2・7.3 に投与総量を足す、15.7 の `IEncounterOrderStateSource` の形に `SlipSettlementRequired` を足す（実装の PR）。
- `reception-insurance.md` 10節の「処方箋（M3-12）が載せる保険」：3.9 で決めた（印を足した）。
- `insurance.md` 12節の6：3.10 で決めた（印を足した）。
- `m3-m5-remaining-scope.md` 6.2 の M3-12 の行：触るモジュールに Reception・Access を足す（PM が組を見直すときに直す）。
- `hazards.md`：11節の反映（実装の PR）。
- `tenant-export.md`：13節（実装の PR）。
- `audit-integrity-chain.md` 12.3：9.2 の対象の種類（実装の PR）。
- `patients.md` 5節の「OpenAsync なしで識別情報を返してよい口」の表：8.3 の日をまたぐ一覧の行（実装の PR。`lessons.md` の PR #835 の前例）。
- `docs/specs/m2-modules.md` 3節の表の Access の行：受け持ちに「医療機関の届け出た情報（運用の台帳。`facility_profile_version`）」を、表に `facility_profile_version` を足す（ADR-0056 の「影響」。ADR-0016 の決定2の Access の受け持ちに足すもので、医療機関そのもの（Tenancy）の受け持ちは変えない。M3-12a の実装の PR。コードレビューの P1）。
- `docs/operations/information-assets.md`（NFR-066）：5.1 の6つの表の性格と患者情報の印（`prescription_slip.content` は患者の氏名・生年月日・保険の番号を持つ）（M3-12a・M3-12b・M3-12c の実装の PR。コードレビューの R7）。
- `prescriptions-ui.md` の確定前の確認：投与総量を1日量・日数の隣に並べる（7.6。M3-12b の画面）。
- `reception-insurance.md` 13節の仮の画面の申し送り（［保険の選択を外す］の知らせ「保険の選択を外しました」）：17.6 の新しい文「保険の選択を外しました。この受付は「保険なし」になります。」に変える（#996 の受入テストの PR で印を足した）。画面の試験 `web/src/reception/InsuranceDialog.test.tsx` の2か所の期待も、同じ PR で新しい文に変えた（PR #1046 のコードの R1）。

## 17. 画面と操作の流れ

画面の設計は `ux-designer` がこの節に書く（新しい面を足すので、`design-and-verification.md` 2.1 の表の「機能の設計メモの『画面』の節に見本つき」に当たる。見本は `design/mocks/` の HTML）。確かめは `clinical-safety-reviewer`（どの患者の紙かを見せる・確定に当たる操作）と、API・データの形との整合を architect が見る。

この設計から画面の設計に渡すこと（ux-designer への問い）：

1. 置き場所：医事職員が刷る面（受付一覧の行から開く会計の面か、受付1件の面か）と、医師が診察画面から刷る入口。体験の設計（`experience-design.md`）のどこに当たるか。
2. 印字の型（A5）：様式第二号の欄の配置、6.8 の写しの各項目の置き場所、欄外の患者番号と発行の番号、「再発行（第N回）」の見出し、斜線と「以下余白」、押印の枠と署名の欄。**1ページあたりの行の数（`SlipLinesPerPage`）**を、最も長い架空の値で枠に入る数として決める（サーバーの定数にする）。
3. 刷る前の確かめ：どの患者のどの処方の紙かを、氏名・生年月日・患者番号・薬の行（`preview`）で示す形。発行の前に `preview` で中身と紙の向き・用紙を確かめさせ、発行してから刷れない（取りやめ・紙詰まりで「再発行」が増える）場面を減らす流れ（臨床安全の R7）。`blockers` の符号ごとの文言（誰に何を頼むか。とくに `total-quantity-missing` と `correction-in-progress` は医師に頼む）。**遅れて届いた発行の応答**：応答の先頭の `prescriptionId`・`patientId`・`encounterId` が、頼んだときの「開いた回」と同じときだけ印刷用の要素に置き、違えば捨てて読み直す（7.1。窓口で P1・P1' を続けて刷ったときに前の応答で刷らない。HZ-006・007・562、臨床安全の R2）。開いている患者の切り替えの共通の仕組みを通す。
4. 再発行の流れ：`slip-already-issued` を受けたときの確かめ、理由の区分の選び方、`lost` のときの患者への伝え方、`usePeriodElapsed`・`insuranceOutOfPeriod` の示し方。
5. 印刷用の要素を刷る間だけ置く作り（3.1）と、アプリの画面を印刷したときの「この画面は、渡すための紙ではありません」。ヘッダー・フッターが出たときの印刷の画面の設定の案内。
6. 交付の記録の操作（刷った直後に渡すとき・後で渡すとき。訂正中で `correction-in-progress` になったときの「医師が訂正中です。渡さずに医師に確かめてください」）、古い紙の始末の操作（受付一覧の2つの知らせと、**受付の日をまたぐ一覧（8.3）の件数を受付一覧の見出しに出し、そこから前の日の受付の処方箋の一覧（8.1）に辿る流れ**。前の日の受付を開くときの閲覧の理由の選ばせ方）、紙ごとの交付の記録の有無の示し方（記録がない紙を「手元にある」と示さない。4.3）、始末の前の確かめ（どの紙を、回収・薬局に連絡のどちらで記録するか。記録は直せない。5.6）、訂正の後の版の刷り待ち（`newVersionPending`）の示し方（医事職員には「医師に、刷るか出さないかを確かめる」と分かる形）、医師が「この版の処方箋は出さない」を理由つきで記録する操作（7.7。`printedSlipAffected` が真の訂正の確定の直後に出してよい。3.13 の A'）、出さないと記録した版を刷ろうとしたときの `slip-waived` の確かめ（7.1 の4）、控えの見せ方（印刷用ではないことが分かる形）。
7. 医療機関の情報を書く管理者の面（設定の画面のどこか）。
8. 文言の決まり（`ui-writing.md`）に足す語：投与総量、1日分量・1回分量、【原薬量】（画面の「成分量」との関係）、再発行、始末（回収・薬局に連絡）、出さない（訂正の後の版の処方箋）。
9. 医師の確定前の確認（`prescriptions-ui.md`）に、投与総量を1日量・日数の隣に並べる形（7.6。臨床安全の R5）。

この相談は #541 にも `【相談】ux-designer` として書いた。

以下、問い1〜9への答え（画面の設計。`ux-designer`、2026-12-17）。見本は `design/mocks/ps-*.html`（見本で足す見た目は `design/mocks/ps.css`。値は `design/mocks/visual/tokens.css` から読む）。

実装（#996）の前の詰め（2026-12-22）：#541 の実装（18節）で決まった API に合わせ、院内へ訂正した処方の見せ方（17.2）、送り直しの文（17.6）、使用期間と保険の示し方（17.3・17.4）などを足した。見本は `ps-inside.html`・`ps-resend.html`・`ps-reissue-elapsed.html`・`ps-blockers.html`・`ps-patient.html`・`ps-first-late.html`。API に足すものは 17.18。

### 17.1 体験の設計のどこに当たるか（問い1）

- 場面：CASE-01 の場面10、F-医事-6「処方箋を渡す」（`experience-design.md` 2.1）。医師が刷る医療機関では、診察の後に X から。前の日の受付の処方を訂正した後の始末（4.3 の受付の日をまたぐ件）は、医事職員の手の空いたとき。
- 置き場：**開いている患者の組に、受付ごとの画面「処方箋」（記号 PS。作業の型）を足す**。入口は次の5つで、どれも `patients-ui.md` 2.2 の「患者を開く」の同じ口を通してから PS を開く（帯2の切り替え、UI-3-6 の知らせ、UI-3-8 の確かめ、今の「この患者を開く理由を選んでください」の窓）。
  1. 受付一覧（R1）の選んだ行の帯の［処方箋を印刷する］（医事職員の主な入口。`experience-design.md` 5.3 の表で決まっていた置き場）。並びは［保険と資格確認］の後・［次の予約を取る］の前（CASE-01 の場面9・10・11 の順）。このボタンが増えて 1366 の幅の1段に入らなくなるので、［状態を戻す］を並びから帯の右上へ移した（`reception-list-remaining.md` 14.6。PR #1082 の M3）。どの職種でも、見えるものの先頭（既定の操作）は変わらない（同 5.3 の #827 の確かめ）。
  2. 診察画面（X）の指示の面の処方のタブで、確定した院外処方のまとまりの［処方箋を印刷する］（医師が刷る医療機関）。
  3. 左の行き先の列の「開いている患者」の組の「本日 09:55 の受付」の下の「処方箋」。**処方の有無・院外か院内かによらず、いつも出す**（`prescription.print.view` を持つ職員だけ）。院外処方があるときだけ出すと、院外から院内へ訂正したとたんに、古い版の紙の始末をする画面への入口が消えるため（8.1。HZ-561。PR #1001 の臨床安全の推奨）。処方のない受付で開いたときは空の文が出る（17.13）。今日の受付だけに出すのは `experience-design.md` 3.3 のまま（前の日の受付は、始末・刷り待ちの件なら入口4、それ以外も含めて入口5から開く）。
  4. 業務の組の新しい一覧「処方箋の対応待ち」（受付の日をまたぐ件。8.3。17.9）の選んだ行の帯の［処方箋の画面を開く］。
  5. 「開いている患者」の組の**「この患者の処方箋」**（8.4。17.9a。見本 `ps-patient.html`）の選んだ行の帯の［処方箋の画面を開く］。今日の受付の有無によらず、患者を開いていれば出す（`prescription.print.view` を持つ職員だけ。医事職員も医師も使える）。前の日に渡した紙をなくした・汚した患者の再発行は、ここから入る：患者を探す（F2）→ 患者を開く →「この患者の処方箋」→ 受付の行 → PS。
     - 比べた案：過去の記録（H）の処方の行に入口を置く案は、医事職員が H を読めない（REQ-701）ので採らない。対応待ち（入口4）に今の紙もすべて出す案は、済んだ紙が毎日積もり、始末の要る件が埋もれる（HZ-561）ので採らない。根拠の種類：`一般の原則`（患者が窓口に来て始まる仕事は、患者から辿れる場所に置く）。
- 比べた案：

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 受付ごとの画面 PS（開いている患者の組）を足し、どの入口も患者を開いてから PS を開く | 帯2の患者と刷る紙の患者がいつも同じ（UI-3-7）。遅れて届いた発行の応答を、今の「開いた回」の印（`lessons.md` PR #224）で捨てられる。前の日の受付も、閲覧の理由を選ぶ今の窓で開ける。印刷・再発行・交付・始末・出さないの記録・控えを1か所に集められる | **採る** |
| B. R1 の選んだ行の帯から、患者を開かずに「印刷の確かめ」の窓だけを出す（`experience-design.md` 3.4 の今の線） | 手数は1つ少ない。しかし R1 で別の患者（P2）を帯2に開いたまま P1 の紙を刷る形ができ、帯2と刷る紙の患者が食い違う（UI-3-7、HZ-006）。前の日の受付（8.3）の入口に使えず、紙ごとの履歴・始末を見せる場所が別に要る | 採らない（`experience-design.md` 3.2・3.4 をこの設計に合わせて直した） |
| C. 会計連携の画面（B）の中に処方箋の区画を足す | 医事職員の会計（K-08）と同じ画面で済む。しかし医師の入口（X）と前の日の受付の始末の入口が合わない。B の面の高さを押し下げる | 採らない |

根拠：B を採らない理由は UI-3-7。「患者を開いてから」は UI-3-7・UI-3-8・`lessons.md` PR #224。PS を1つの画面にまとめたのは `一般の原則`（1つの対象（受付の処方箋）への操作を1か所に集める。医師と医事職員が同じ画面で同じ紙の履歴を読むので、「第2回の紙」のように同じ言葉で話せる）。

### 17.2 画面 PS「処方箋」の配置（作業の型。見本 `ps-screen.html`）

```
+----------------------------------------------------------------------------------------------+
| 帯1 ／ 帯2（開いている患者。印の行を含む）                                                     |
+------------+---------------------------------------------------------------------------------+
| 左の列     | 見出しの行：処方箋  架空 春子（患者ID 0000101）  本日 09:55 受付 糖尿病内科 担当 架空 一郎 |
| 開いている |            10:20 時点の内容 [読み直す]                              [受付一覧に戻る] |
| 患者の組   +----------------------------------------+----------------------------------------+
|  …         | 左の面：この受付の院外処方（8.1）       | 右の面：印刷の前の見本（preview）       |
|  処方箋 ◀  |  処方 第2版（院外。確定 10:05 …）       |  「印刷の前の見本（まだ発行していません）」|
|            |  刷れない理由：なし                     |  行1 薬名／分量／用法及び用量           |
|            |  知らせ（始末が要る紙・刷り待ち など）  |  行2 …                                 |
|            |  発行した紙（第N回ごとに1行・2段）      |  保険・医療機関・交付年月日・枚数       |
|            |   第1回 版1 … 状態：古い版の紙          |                                        |
|            |   交付：記録あり … [始末を記録する]     |                                        |
+------------+----------------------------------------+----------------------------------------+
|            | 操作の帯：対象「処方 第2版（院外）」  [内容を確かめて印刷する]／[再発行する]            |
|            |                         （医師だけ・刷り待ちのときだけ）[この版の処方箋を出さないと記録する] |
+------------+---------------------------------------------------------------------------------+
```

- 見出しの行：画面の名前「処方箋」、対象の患者の氏名と患者ID（UI-3-7）、対象の受付（日付・時刻・診療科・担当医）。前の日の受付（8.1 の `serviceDateIsToday` が偽）なら日付を太字にし「（本日の受付ではありません）」を添える（今日の受付と取り違えない）。
- 左の面（上から優先の順）：
  1. 処方ごとの見出し：「処方 第N版（院外）」か「処方 第N版（院内）」と確定した医師・時刻。院内は、`blockers` に `not-outside-dispensing` があるとき。取消した処方は括弧を付けず「処方 第N版」とする。訂正中なら「訂正中（医師 架空 一郎）」の印（文字）。取消なら「取消」の帯（`ui-guidelines.md` 4節）。
  2. **刷れない理由**（`blockers`）：1行ずつ、17.6 の表の文。ないときは「刷れない理由：なし」と出す（空にしない。読めていないのか、ないのかを分ける。`prescriptions-ui.md` 4.5 の「確定できない理由：なし」と同じ形）。
  3. 知らせ（あるときだけ）：前の日の受付の処方を初めて刷ること（`firstSlipAfterServiceDate`。いちばん上。文は 17.3）、始末が要る紙（`settlementRequired`）、刷り待ち（`newVersionPending`）、出さないの記録（`slipWaiver`）、保険の有効期間の外（処方ごとの `insuranceOutOfPeriod`）、刷った後に保険が直された（`insuranceChangedSincePrint`）。文は 17.4・17.5・17.6。始末が要る紙の知らせは、**状態が「古い版の紙」の紙を1枚ずつ箇条で並べ**、紙ごとに回・発行の番号と、交付の記録で分けた文（17.5）を付ける（1枚だけ連絡して済んだと思わない。再発行の後に訂正・取消すると2枚以上になる。4.3）。頭の文：院外への訂正は「処方が第2版に訂正され、次の紙は古い版の紙になりました。1枚ずつ［始末を記録する］で記録してください。」。始末した紙はこの並びから消える。
  4. 発行した紙の一覧（`slips`。新しい順）。1枚1行で2段：1段目「第N回（再発行の理由）　版N　発行 MM/DD HH:MM 職員　発行の番号 3F9A21C0-2」、2段目「状態：（17.5 の言葉）　交付：（記録あり HH:MM 職員／記録がありません）　始末：（…／―）」と、その紙の操作（［渡したと記録する］［始末を記録する］［控えを見る］）。
- 右の面：`preview` を印字の型（17.7）で描いた「印刷の前の見本」。見出しに「印刷の前の見本（まだ発行していません）」と文字で出し、地を下書きと同じ淡い色にする（発行した紙・控えと見分ける。UI-4-1）。紙の枚数も出す（「A5 で2枚に分かれます」）。発行の前に中身と枚数を確かめさせ、発行してから刷れない場面を減らす（臨床安全の R7。15節の15）。
- **院内へ訂正した処方・取消した処方**（8.1 は、発行が1つでもあれば返す。見本 `ps-inside.html`）。刷るものはないが、出回った紙の始末が残る：

| 場所 | 院内へ訂正した処方 | 取消した処方 |
| --- | --- | --- |
| 左の面の見出し | 「処方 第2版（院内）」 | 「処方 第1版」と「取消」の帯 |
| 刷れない理由 | 「院内処方に訂正されています。処方箋は刷れません。」だけ（17.6 の「出す順」） | 「この処方は取消されています。処方箋は刷れません。」だけ |
| 知らせ（`settlementRequired` のとき） | 「処方が第2版（院内）に訂正され、次の紙は古い版の紙になりました。院内で薬を渡すので、この紙が薬局で使われると薬が二重に渡ります。1枚ずつ［始末を記録する］で記録してください。」と、紙ごとの箇条（「第1回（発行の番号 3F9A21C0-1）：患者が持ち帰りました（交付 09:52 架空 事務子）。薬局に連絡してください。」） | 「処方が取消され、次の紙は古い版の紙になりました。1枚ずつ［始末を記録する］で記録してください。」と、紙ごとの箇条 |
| ほかの知らせ | 保険の知らせ（`insuranceOutOfPeriod`・`insuranceChangedSincePrint`）は**出さない**（刷らない処方の保険を直しに行かせない） | 同じ |
| 右の面 | 印刷の前の見本を**出さない**。タブの名前「印刷の前の見本（なし）」と、文「この処方の処方箋は刷れません。前に発行した紙の中身は、紙の行の［控えを見る］で見られます。」。［控えを見る］を押すと、ここに控えが出る（17.5） | 同じ |
| 操作の帯 | 「対象：処方 第2版（院内）　刷る処方箋はありません」。印刷・再発行・出さないの記録のボタンは出さない | 「対象：処方 第1版（取消）　刷る処方箋はありません」。同じ |

  見本を出さない理由：8.1 は止める理由があっても `preview` を返すが、院内の版を処方箋の型で描くと、刷って渡せる紙と読み違える（根拠の種類：`一般の原則`。できない操作の結果を、できるものと同じ形で見せない）。始末が済んだ後は知らせだけが消え、ほかは同じ。
- 刷れない理由があるとき（院内・取消のほか）：操作の帯のボタンは残して押せなくし、横に「印刷できない理由：左の面の「刷れない理由」を見てください」を出す（UI-5-7 と同じ形）。右の面の見本は、作れた範囲で出す。
- 処方が2つあるとき（3.2 の A）：開いたときは、刷れる処方のうち最初のもの（なければ最初の処方）を選んでおく。左の面に処方ごとのまとまりを縦に並べ、選んだまとまり（選択中）の見本を右の面に出す。操作の帯の対象の文に、どの処方かを書く（「対象：処方 第1版（院外）2つのうち1つ目」。括弧の中は、上の決まりで院外・院内・取消のどれかになる）。
- 院外の確定した処方がない受付：左の面に「この受付に、院外処方の確定したものはありません。」（空の状態。UI-6-10）。R1 の［処方箋を印刷する］は、この受付でも押せる【推測：受付一覧に院外処方の有無の項目を足すより、PS で空を示す方が一覧の API と幅を変えずに済む。押して空を見る1手の無駄は、院外処方のない受付で押す理由が少ないので小さい】。
- 1366×768：左右の面は 1:1。面ごとにスクロールする（器の決まり）。

### 17.3 印刷の確かめの窓と、発行の流れ（問い3。見本 `ps-confirm.html`）

PS の操作の帯の［内容を確かめて印刷する］で開く。処方箋の印刷は重い操作（`ui-guidelines.md` 5節の表）。窓は1つで、確かめを2回重ねない（UI-5-8）。窓は V-07 の形（患者と操作は留め、内容の区画だけがスクロールする）。

```
処方箋を印刷する
対象の患者：架空 春子（カクウ ハルコ）  患者ID 0000101  1958/03/14（満68歳）  女
本日 09:55 受付  糖尿病内科  担当 架空 一郎  処方 第2版（院外。確定 10:05 架空 一郎）
---------------------------------------------------------（ここから下だけスクロール）
次の処方箋を発行して印刷します。発行は記録に残り、取り消せません。刷り直すと「再発行」になります。
  行ごとに 薬名／分量（名前と値）／用法及び用量／留意事項（preview のまま。省かない）
  保険：主保険（保険者番号・記号・番号）／公費（なし）
  医療機関：架空内科クリニック  医師：架空 一郎（記名押印）  交付年月日：令和8年12月17日
  備考（再発行のときだけ）：紙に刷る文（preview.reissue.remark）
  紙：A5 で1枚
印刷の画面で、用紙「A5」、余白「なし」、倍率「100%」、「ヘッダーとフッター」を外す、になっているかを確かめてください。
---------------------------------------------------------
[やめる]                                                          [印刷する]
```

- 中身：対象の患者（UI-5-1）、受付、処方と版（確定した医師・時刻は 8.1 の `finalized`）、刷る内容の全体（`preview` の行）、保険の組、医療機関と医師と押印か署名、交付年月日、再発行のときの備考の文（`preview.reissue.remark`）、紙の枚数。**すべて 8.1 の `preview`（と `finalized`）の値で、別の口（患者の保険の一覧・`GET /api/facility-profile` など）から集めず、枚数も画面で数えない**（窓に出る保険・枚数と、実際に刷られる紙がずれない。刷るのと同じ `PrescriptionSlipComposer` が作る。6.7・8.1。臨床安全の S2）。量の文字はサーバーの `preview` をそのまま出す（画面で計算しない。6.8）。
- 窓を開くときに 8.1 を読み直す（PS が開いてから時間がたっていても、窓の中身は開いた時点の値。窓を開いている間の変化は、サーバーが発行で止める（`version-not-latest`・`slip-preview-changed` など）。窓を開いた後に変わったことを窓に出し続ける自動の読み直しはしない）。読み直している間は「内容を読み込んでいます…」を出し、［印刷する］を押せなくする。再発行の窓（17.4）も同じ中身を出す。
- **窓の中身と `previewDigest` は、必ず同じ 8.1 の応答から取る**（7.1 の手順6。片方だけ差し替えると、窓で見ていない中身を「見た」と送ることになる）。窓を開いたまま 8.1 を読み直して形を切り替えるとき（`slip-already-issued`・`reissue-cause-mismatch`・`slip-waived`）は、氏名や知らせだけでなく、**窓の中身の全体と `previewDigest` を差し替え、新しい `requestId` を作る**。理由を選んだ後なら、選びも空に戻す（回が変わったため）。中身を差し替えたときは、切り替えの文の後にいつも「刷る内容も読み直しました。もう一度確かめてください。」を添える（同時に保険や氏名が変わっていても、先ほど確かめた内容のままと思わせない。HZ-564。何が変わったかは比べずに、いつも出す。臨床安全の R9）。読み直せなかった・読み直したら刷れなくなっていた（`previewDigest` が `null`）ときは、切り替えずに窓を閉じ、PS を読み直して「刷れない理由」か読み込みの失敗を出す。
- **窓で見た中身と違うとき**（409 `slip-preview-changed`。見本 `ps-blockers.html` の右）：窓を閉じて PS を読み直し、左の面の先頭に注意「窓を開いた後に、この処方箋に刷る内容（患者の情報・保険・医療機関の情報・交付年月日・再発行の回など）が変わりました。何も発行していません。新しい内容を確かめてから印刷してください。」を出してフォーカスを移す（UI-5-2）。読み直した `slips` に、窓を開いたときになかった発行があれば、続けて「第2回が 10:31 に発行されています（架空 事務子）。もう1枚要るかを確かめてください。」を出す（別の端末の再発行に気づかず、もう1枚刷らせない。HZ-561）。何が変わったかは API が返さないので、それ以外は書き分けない。
- 印刷の設定の文：窓の中に常に置く。置く理由（`ui-writing.md` 5節の基準）：設定を誤ると刷り直しになり、刷り直しはすべて「再発行」として記録・印字されて目印が薄れる（臨床安全の R7）。実際の印刷の画面でヘッダー・フッターが出ないと確かめられたら（12.3）、その部分を外す。
- フォーカス：開いたとき窓の見出しに置く。Enter 1回で発行しない（UI-5-4）。［印刷する］に近道のキーを付けない（UI-5-5）。
- ［印刷する］を押した後：
  1. ボタンを押せなくし「発行しています…」（UI-5-6）。`requestId` は窓を開いたときに作り、送り直し（503 `commit-outcome-unknown` の後の［発行されたか確かめる］）でも同じ値を使う（作り直す場合は下の「`requestId` の決まり」）。
  2. `document` を持つ応答（201 と、［発行されたか確かめる］の送り直しの 200 のどちらも）を受けたら、**応答の `prescriptionId`・`patientId`・`encounterId` を、窓を開いたときの「開いた回」の印（帯2の患者を開いた回と、PS が読んだ受付・処方）と照らし**、同じときだけ印刷用の要素（17.8）に `document` を置く。窓を閉じた後（Esc など）に届いた応答は、開いた回の印が窓ごとに変わるので置かず、PS を読み直して紙の一覧で確かめさせる。違えば置かずに捨て、PS を読み直して注意「別の患者を開いたため、発行の結果を画面に出しませんでした。発行は記録されています。処方箋の画面を開き直して、紙の一覧を確かめてください。」を出す（HZ-006・007・562、臨床安全の R2）。
  3. 続けて印刷の画面（`window.print()`）を開く（窓を開いている間に日付が変わり、使用期間を過ぎたときは、発行の前に `slip-preview-changed` で止まるので、ここには来ない）。
  4. 印刷の画面が閉じたら（`afterprint`）、印刷用の要素の中身を捨て、窓を「印刷の後」の形に変える（17.5）。
- 「発行しています…」「発行できたかどうか確かめられませんでした」の間：窓は Esc で閉じられる（UI-7-6。やめる＝閉じるだけで、送った要求は止められないと文で示す：「閉じても、発行は進んでいることがあります。閉じた後は、処方箋の画面の紙の一覧で確かめてください。」）。閉じたらフォーカスは開いた元の［内容を確かめて印刷する］に戻し、閉じた後に届いた応答は置かない（上の2）。窓の中のボタンを押せなくしている間も、フォーカスは窓の中の「発行しています…」の文に残す。
- **`requestId` の決まり**（2枚目を黙って刷らず、別の内容の発行を前の発行と取り違えない）：
  - 結果が分からない（503、応答が来ない）間は、同じ `requestId`・同じ本文（`previewDigest` を含む）でだけ送り直す。その間に氏名を得るために 8.1 を読み直しても、窓の中身と本文は差し替えない。その間は再発行の理由と補足の欄を読むだけの形にする（変えて送ると 409 `request-id-reused` になり、前の発行の結果が分からなくなる）。409 `correction-in-progress` で発行済みと分かったとき（17.6）も同じ値を保つ。
  - 発行されていないと分かった答え（下の行を除く 400・409）の後に、内容を変えてもう一度送るとき（再発行の形に切り替えた、理由を選び直した、窓の中身を差し替えた）は、新しい `requestId` を作る。403 `access-reason-required` の後に理由を付けて送るときは同じ値でよい（発行の行は残らない。9.2）。
  - 窓を開き直したら、いつも新しい `requestId` を作る。
- **職員の氏名の出し方**：409 の本文は職員を ID だけで返す（18節の2）。文に出す「医師（架空 一郎）」「第1回 10:20 架空 事務子」の氏名は、409 を受けた後に 8.1 を読み直し、`correctionInProgress`・`slips`・`slipWaiver` の `displayName` から取る。読み直せなければ、氏名を省いて「医師が処方を訂正中です」「別の職員」と書く（ID を画面に出さない）。
- 409 の扱いは 17.6。どの 409 でも窓を閉じず（`version-not-latest`・`prescription-cancelled`・`slip-preview-changed`・送り直しの `slip-not-current` を除く）、文を患者の表示の下に出してフォーカスを移す（`lessons.md` PR #657 の M6）。
- 医師が「出さない」と記録した版（`slipWaiver` がある）：窓の内容の先頭に注意「医師（架空 一郎）がこの版の処方箋を出さないと記録しています（12/17 11:02。理由：薬局の問い合わせで変更に同意し、薬局が調剤を済ませた）。刷る前に医師に確かめてください。」と、チェック「医師に確かめ、刷ることにした」を出す。チェックするまで［印刷する］を押せず、「印刷できない理由：医師に確かめたことにチェックしていません」を出す（UI-5-7）。送るときに `waiverAcknowledged: true`。PS で先に `slipWaiver` を読んでいるので、409 `slip-waived` を待たずに窓で確かめる（409 で受けたときも同じ形に切り替える）。
- **前の日の受付の処方を、初めて刷るとき**（8.1 の `firstSlipAfterServiceDate`。臨床安全の S3。見本 `ps-first-late.html`）：窓の内容の先頭に注意「この処方は 2026/10/21（水）の受付のもので、処方箋をまだ一度も発行していません。今刷ると、交付年月日が今日（令和8年12月17日）の新しい処方箋になり、薬局でそのまま使えます。刷る前に医師に確かめてください。」と、チェック「医師に確かめ、刷ることにした」を出す。チェックするまで［印刷する］を押せない（理由の文は上の「出さない」と同じ。UI-5-7）。窓の受付の行にも「（本日の受付ではありません）」を添える。
  - PS の知らせにも同じ注意を出す（チェックはなし）。誤って選んだ行に、窓を開く前に気づける。一度刷れば消えるので、いつも出る知らせにはならない（17.4 の使用期間の注意を PS に出さない理由は当たらない）。
  - 日付は 8.1 の `serviceDate` と `preview.slipDateText` から出す。画面で今日かどうかを計算しない。
  - 何か月前からという区切りは置かない（前の日でも、紙を出さなかった理由が画面に残っていないのは同じ。区切りの日数を決めると診療上の判断になる）。刷らなかった理由を画面で推し量らない。
  - チェックを足す理由：使用期間を過ぎた再発行（17.4。チェックなし）は薬局が受け付けないが、こちらは薬局も気づけず、確かめられるのがこの窓だけになる。出さないの記録のチェックと同じ重さで、確かめの窓は1つのまま（UI-5-8）。根拠の種類：`一般の原則`（後の段で止まらない誤りには、手前に重い確かめを置く）。
  - サーバーに新しい 409 は足さない。医師に確かめたことはサーバーでは確かめられず（18節の8）、注意を見ていない窓からの発行は `previewDigest` で止まる（日付が変わると中身が違う。8.1）。
  - 出さないの記録（`slipWaiver`）とは同時に出ない（出さないの記録は、前の版の発行がある処方にだけ付く。7.7 の4）。

### 17.4 再発行の流れ（問い4。見本 `ps-reissue.html`）

- 窓の中身は 17.3 と同じ（8.1 の `preview` を窓を開いたときに読み直した値。保険・医療機関・医師・交付年月日・枚数。画面で集めない）。
- PS の操作の帯のボタンと窓の形は、8.1 の **`preview.reissue`** で決める（`slipStatus` で決めない。今の紙を始末した後は `not-printed` に戻るが、同じ版の発行があるのでサーバーは再発行の理由を求め、必ず 409 `slip-already-issued` になるため）：

| `preview.reissue` | ボタン | 窓 |
| --- | --- | --- |
| `null`（まだ一度も発行していない） | ［内容を確かめて印刷する］ | 第1回（17.3） |
| `cause` が `correction`（訂正の後の版の最初の紙） | ［内容を確かめて印刷する］ | 訂正の後の版（下） |
| 値があり、`cause` が `null`（同じ版をもう一度） | ［再発行する］ | 再発行（「再発行の理由」の段が入る） |

- 窓の見出し「処方箋を再発行する」。何が起きるか：「第N回として再発行します。紙の上に『再発行（第N回）』と、前の処方箋を使わない旨が刷られます。交付年月日は前の紙と同じ（令和8年12月17日）で、使用期間は延びません。薬局に出せるのは 2026/12/20（日）までです。」。最後の日は 8.1 の `usePeriodLastDate`（画面で足し算しない）。使用期間を過ぎているときは、最後の1文を出さない（下の注意が代わる）。患者に、いつまでに薬局へ行けばよいかを伝えられるようにする（PR #1046 の臨床安全の R5）。
- 理由（ラジオ。既定で選ばない）：「紙が出なかった（紙詰まりなど）」`print_failed`、「汚れた・破れた（手元で破棄した）」`damaged`、「患者が紛失した」`lost`、「その他（理由を書く）」`other`（200文字まで。空なら押せず「理由を入れると［再発行する］を押せます。」UI-5-7）。選ぶまで［再発行する］を押せない（「再発行できない理由：理由を選んでいません」。理由の段のすぐ下に出す。窓の内容の終わりに置くと、1366×768 ではスクロールの下に隠れる。UI-5-7）。
- 訂正の後の版を刷る（前の発行の版が今の版より古い）：理由は選ばせず、「処方の訂正による再発行（第1版 → 第2版）」と文で出す（`cause = correction`）。見出しは「処方箋を印刷する（訂正の後の版）」、ボタンは［印刷する］。古い版の紙が始末されていなければ、注意「第1回の紙（第1版）の始末がまだです。新しい紙を刷っても、古い紙の始末は別に記録してください。」（刷ることは止めない）。
- 409 `slip-already-issued`（二度押し・別の端末で刷られた）：窓を閉じず、8.1 を読み直して再発行の形に切り替え（中身と `previewDigest` と `requestId` も替える。17.3）、「すでに印刷されています（第1回 10:20 架空 事務子）。もう1枚刷るなら、理由を選んで［再発行する］を押してください。刷る内容も読み直しました。もう一度確かめてください。」を注意で出す。黙って2枚目を刷らない。
- `lost` を選んだら、理由の下に「前の処方箋が見つかったら使わないよう、患者に伝えてください。」を出し、印刷の後の窓（17.5）にも同じ文を残す（3.6）。
- **使用期間を過ぎる再発行**（3.7。同じ版の再発行だけで起きる。見本 `ps-reissue-elapsed.html`）：**発行の前に**、窓の内容の先頭（再発行の理由の上）に注意「使用期間を過ぎています（交付年月日 令和8年12月10日。4日以内）。再発行しても、この処方箋は薬局で受け付けられません。刷る前に医師に相談してください。」を出す。交付年月日の行にも「使用期間を過ぎています」を添える。刷ることは止めず、チェックも足さない（3.7。確かめはこの窓の1つにする。UI-5-8）。
  - 8.1 の処方ごとの `usePeriodElapsed` で出す。画面で日付を計算して代えない（判定はサーバーの1か所。端末の時計と医療機関の地域の日付がずれる）。
  - 主な場面は、前の日の受付の再発行（17.1 の入口5。訂正などで対応待ちに残っている処方なら入口4）。
  - PS の知らせには出さない：前の日の受付の PS では、すでに調剤の済んだ処方にもいつも出て、読まれない知らせになる（根拠の種類：`一般の原則`。知らせは、その場で判断が要る操作のときだけ出す）。
  - 窓を開いている間に日付が変わって過ぎたときは、発行の前に 409 `slip-preview-changed` で止まり（17.3）、開き直した窓にこの注意が出る。使用期間を過ぎた紙を先に発行してから知らせる場面は起きない。
- `insuranceOutOfPeriod`：8.1 の処方ごとの値で、処方のまとまりの知らせと窓の保険の行に「保険の有効期間の外です（交付年月日の時点）」を出す（刷ることは止めない）。院内・取消の処方では出さない（17.2）。
- 400 `reissue-cause-mismatch`（訂正の後の版を、別の端末が先に刷った）：409 `slip-already-issued` と同じ扱いにする。8.1 を読み直し、再発行の形に切り替えて、「すでに印刷されています（第2回 10:21 架空 事務子）。もう1枚刷るなら、理由を選んで［再発行する］を押してください。刷る内容も読み直しました。もう一度確かめてください。」を出す。400 `reissue-not-allowed`・`reissue-reason-required` は画面の誤りでしか起きないので、`request-id-reused` と同じ文（17.6）。

### 17.5 印刷の後・交付・古い紙の始末・出さないの記録（問い6。見本 `ps-after.html`・`ps-settle.html`）

**印刷の後の窓**（17.3 の4）：見出し「処方箋を印刷しました」。完了の知らせ「第N回の処方箋を発行し、印刷の画面を開きました（10:20。発行の番号 3F9A21C0-1）。紙が出たか、氏名と発行の番号を確かめてください。」（UI-4-7。窓を閉じた後も PS の紙の一覧に残る）。操作：［渡したと記録する］、［紙が出なかった（再発行する）］、［後で渡す（閉じる）］。フォーカスは完了の文に置き、Enter の既定を置かない。

**交付の記録**（7.3）：
- 置き場：PS の紙の一覧の、今の紙の行の［渡したと記録する］と、印刷の後の窓。今の紙のほかの行には出さない（サーバーも 409 `slip-not-current`）。
- 確かめの窓は置かない（UI-5-8）。押せるのは今の版の今の紙1枚だけで、取り違える相手がない。結果は紙の行に「交付：記録あり 10:22 架空 事務子」と残す（UI-4-7）。【推測：誤って押した害は、後で古くなったときの始末の文が「持ち帰りました」になるだけで、始末の2択（5.6）はどちらの文でも同じなので、毎回の窓に見合わない】
- 訂正中（8.1 の `correctionInProgress`）：窓口では紙を手渡してから［渡したと記録する］を押すので、409 を待たず、今の紙の行に前もって注意「医師（架空 一郎）が処方を訂正中です。この紙を渡さずに医師に確かめてください。」を出す（3.8。印を見落として渡さない）。
- 409 `correction-in-progress`（上を読んだ後に訂正が始まった場合）：同じ文を紙の行の下に出す。
- 409 `slip-not-current`：「この紙は古い版の紙になりました。渡さずに、処方箋の一覧を確かめてください。」と出して PS を読み直す。

**紙の状態の言葉**（4.3。PS と「処方箋の対応待ち」で同じ。UI-4-2。`ui-guidelines.md` 4節の「処方箋の紙の状態」の表に足した。#920）：

| 状態 | 画面の言葉 | 形 |
| --- | --- | --- |
| `current` | 今の紙 | 色を付けない |
| `replaced` | 再発行で置き換わった紙 | 灰系の地（訂正済みの古い版と同じ形。打ち消し線は使わない） |
| `outdated` | 古い版の紙（始末が要る） | 注意の形（2px の破線、茶の文字）。赤にしない（UI-8-4） |
| `settled` | 始末した紙（回収した／薬局に連絡した） | 灰系の地 |
| 知らない値 | 不明な状態（値） | 色を付けない |

**古い紙の始末**（7.4。記録は直せないので重い。5.6）：
- 置き場：紙の一覧の、始末した紙でない行の［始末を記録する］。古い版の紙の行では目立つ形、ほかは目立たない形（患者が紙を返したときなどにだけ使う）。
- 窓：対象の患者（UI-5-1）、受付、どの紙か（「第1回　版1　発行 12/17 09:50 架空 事務子　発行の番号 3F9A21C0-1」）、**紙の状態（上の表の言葉を文字で）**、その紙の交付の記録。見出しと「何が起きるか」の前の注意は、紙の状態で分ける（臨床安全の S4。取り消せない記録を、古い紙のつもりで今の紙に押さない）：

| 紙の状態 | 見出し | 状態の下の文 |
| --- | --- | --- |
| 古い版の紙（`outdated`） | 「古い処方箋の始末を記録する」 | 訂正：「紙の状態：古い版の紙（この紙は第1版）。今の処方は第2版（院外。確定 12/17 10:05 架空 一郎）です。」。院内へ訂正したときは「第2版（院内。確定 …）」。版と確定は 8.1 の `versionNumber`・`finalized`、この紙の版は `slips` の `versionNumber`。取消：「紙の状態：古い版の紙。処方が取消されました（12/17 09:40 架空 一郎）。」（8.1 の `outdatedBy`）。訂正のときに `outdatedBy` の時刻を使わないのは、処方ごとに1つ（始末の済んでいない最も古い紙のもの。18節の4）で、訂正が2回あると、選んだ紙と違う訂正の時刻が出るため |
| 今の紙（`current`） | 「今の紙の始末を記録する」 | 注意（記録の前に出す）「この紙は今の紙です。始末を記録すると、この処方の有効な処方箋がなくなります。患者が紙を返したとき、または紙を刷らなかったときだけ記録してください。古い版の紙を始末するときは、閉じて、その紙の行の［始末を記録する］を押してください。」。完了の後の「有効なものがなくなりました」（下の `currentSlipSettled`）は残す |
| 再発行で置き換わった紙（`replaced`） | 「前の紙の始末を記録する」 | 「この紙は再発行で置き換わった紙です。前の紙が見つかって返ってきたときに記録してください。」 |

見本 `ps-settle.html` の（3）が今の紙の窓。
- 交付の記録で案内の文を分ける（4.3。「手元にある」とは書かない）：記録あり「患者が持ち帰りました（交付 09:52 架空 事務子）。薬局に連絡してください。」、記録なし「交付の記録がありません。紙が手元になければ薬局に連絡してください。」。
- どちらで記録するか（ラジオ。既定で選ばない）：「回収した（手元で破棄した。刷られなかった紙もこちら）」「薬局に連絡した（紙が手元にない）」。補足（任意、200文字まで。例「架空薬局に電話 10:40」）。刷られなかった紙の案内は、発行は残ったが紙が出なかったとき（紙詰まり、送り直しの間の訂正。17.6）に、どちらを選ぶか迷わせないため（4.3 の `print_failed` と同じ扱い）。
- 何が起きるか：「この紙の始末を記録します。記録した後は直せません。」。実行のボタン［始末を記録する］。選ぶまで押せず「記録できない理由：回収したか、薬局に連絡したかを選んでいません」（UI-5-7）。開いたときのフォーカスは最初のラジオ。Enter で送らない（UI-5-4）。
- `currentSlipSettled` が真：完了の文に続けて注意「この処方の処方箋で有効なものがなくなりました。患者に紙が要るなら［再発行する］で刷ってください。」（始末の後も同じ版の発行があるので、ボタンは［再発行する］になる。17.4 の表）

**刷り待ち（`newVersionPending`）と出さないの記録**（7.7）：
- PS の知らせ（注意）：「訂正の後の版（第2版）の処方箋をまだ刷っていません。刷るか出さないかを医師に確かめてください。」。医事職員にはこの文と［内容を確かめて印刷する］だけを出す（出さないの記録は医師だけ。3.13 の B。ボタンは `Can` で出さない）。
- 医師には、操作の帯の右端（印刷のボタンから離す。UI-2-6）に［この版の処方箋を出さないと記録する］を出す。窓「この版の処方箋を出さないと記録する」：対象の患者、処方の版、古い版の紙の状態、理由（ラジオ。既定で選ばない）「薬局の問い合わせで変更に同意し、薬局が調剤を済ませた」`pharmacy_inquiry`、「この版の紙を患者に渡さない（医師の判断）」`not_handed_to_patient`、「その他（理由を書く）」`other`（補足が要る）。何が起きるか：「第2版の処方箋を出さないと記録します。記録は取り消せません。後で紙が要るときは印刷できます。古い版の紙（第1回）の始末は、この記録では済みません。」。実行［出さないと記録する］。
- 訂正の確定の直後（X。`printedSlipAffected` が真）：確定の完了の知らせに続けて注意「この処方の処方箋（第1回）は古い版の紙になりました。新しい紙を刷るか出さないかを決めてください。」と［処方箋の画面を開く］を出す。確定の窓に続けて別の確かめの窓を自動で開かない（同じ流れで確かめを重ねない。UI-5-8。3.13 の A' の「出してよい」は使わない）。
- 訂正の確定の直後の文は、確定した版で分ける。院内へ訂正したとき（`printedSlipAffected` が真で、確定した版が院内）：「この処方の処方箋（第1回）は古い版の紙になりました。院内処方になったので、新しい処方箋は刷りません。患者がすでに薬局で薬を受け取っていると、院内の薬と二重に渡ります。院内の薬を渡す前に、薬局で受け取っていないかを確かめ、古い紙の始末を医事職員に頼んでください。」（PS を開くのは主に医事職員なので、訂正した医師に最初に出るこの文にも書く。HZ-561）。取消の直後：「この処方の処方箋は古い版の紙になりました。古い紙の始末を医事職員に頼んでください。」。どちらも［処方箋の画面を開く］を添える（「刷るか出さないかを決めてください」と書くと、できない操作を頼むことになる）。応答に回の番号はないので、「（第1回）」は 8.1 を読めるときだけ入れ、読まないなら省く。
- 出さないの記録で断られたとき（7.7。窓を閉じて PS を読み直し、左の面の先頭に出してフォーカスを移す。どれも「記録していません。」で始める）：

| 符号 | 文（「記録していません。」の後） |
| --- | --- |
| `version-not-latest` | 処方が訂正されました（第N版）。新しい内容を確かめてください。 |
| `correction-in-progress` | 医師（氏名）が処方を訂正中です。訂正を確定するか破棄してから記録してください。 |
| `prescription-cancelled` | この処方は取消されています。出さないの記録は要りません。 |
| `not-outside-dispensing` | この処方は院内処方に訂正されています。出さないの記録は要りません。 |
| `slip-waiver-not-applicable` | この版の処方箋はもう印刷されています。紙を患者に渡さないときは、紙の行の［始末を記録する］で記録してください。 |
| `slip-waiver-already-recorded` | 別の医師（氏名）が先に記録しています（時刻）。自分なら「あなたが先に記録しています（時刻）。」（UI-6-7） |
| 503・応答が来ない | 窓を閉じず「記録できたかどうか確かめられませんでした。［記録されたか確かめる］を押してください（同じ内容で確かめるので、二重には記録しません）。」（「記録していません。」は付けない） |

- 自由に書く欄（再発行の理由の「その他」、始末と出さないの補足）の下に、入れる前から「患者の氏名・電話番号は書かないでください。」と書く（#907 のセキュリティの申し送り。応答と控えの一覧に出るため）。
- 記録の後：知らせは「医師（架空 一郎）がこの版の処方箋を出さないと記録しました（11:02。理由：…）。」（お知らせの形）に変わる。補足（`note`）も PS では出す（8.1 が返す）。

**控え**（7.5）：紙の行の［控えを見る］で、PS の右の面に控えを出す（画面を移らない）。見出し「控え（印刷用ではありません）　第1回　発行の番号 3F9A21C0-1」を文字で出し、印字の型を灰系の地で描く。印刷用の要素には置かない（3.1）。

### 17.6 刷れない理由と 409 の文（問い3）

`blockers` の符号ごとの文（PS の「刷れない理由」と、窓の 409 `slip-not-printable` で同じ文。誰に何を頼むかを書く。UW-3-1）：

| 符号 | 文 |
| --- | --- |
| `total-quantity-missing` | 行N：投与総量が入っていません。医師に処方の訂正を頼んでください。 |
| `line-too-long-for-slip`（6.7・7.1 の5） | 行N：薬名・分量・補足が長く、処方箋の1枚に収まりません。医師に、補足を短くする訂正を頼んでください。 |
| `slip-frame-too-long`（6.7・7.1 の5） | 医療機関の所在地・患者の氏名・備考が長く、処方の欄に入る量が足りません。管理者に知らせてください。 |
| `once-not-convertible` | 行N：1回量が求められません（1日量が回数で割り切れません）。医師に処方の訂正を頼んでください。 |
| `as-needed-requires-once` | 行N：頓用の量が1日量で入っています。医師に処方の訂正を頼んでください。 |
| `as-needed-requires-times` | 行N：頓用が日数で出されています。医師に処方の訂正を頼んでください。 |
| `correction-in-progress` | 医師（氏名）が処方を訂正中です。訂正を確定するか破棄するよう、医師に頼んでください。 |
| `prescription-cancelled` | この処方は取消されています。処方箋は刷れません。 |
| `not-outside-dispensing` | 院内処方に訂正されています。処方箋は刷れません。（8.1 が院内の処方を返すのは、発行した後に訂正したときだけ） |
| `text-not-printable`（行の番号あり。18節の5） | 行N：薬名か補足に、紙に刷れない文字（目に見えない制御の文字など）があります。医師に、補足を入れ直す訂正を頼んでください。補足のない行なら、管理者に知らせてください。 |
| `text-not-printable`（行の番号なし） | 患者の氏名・保険の記号や番号・医療機関の情報・医師の氏名のどれかに、紙に刷れない文字（目に見えない制御の文字など）があります。管理者に知らせてください。 |
| `too-many-pages-for-slip`（18節の5） | 行が多いか、薬名・補足が長く、処方箋が20枚を超えます。医師に、処方を分けるか補足を短くするよう頼んでください。 |
| `facility-profile-missing` | 医療機関の情報（名称・所在地・医療機関コードなど）が登録されていません。管理者に登録を頼んでください。 |
| `insurance-not-selected` | この受付の保険が選ばれていません。［保険と資格確認］で選んでください（保険を使わないときは、同じ窓の［保険なしで受け付ける］を押します）。 |
| `insurance-selection-stale` | 選んだ保険が、後で直されたか取り消されています。［保険と資格確認］で選び直してください。 |
| `insurance-patient-mismatch` | 選んだ保険がこの患者のものと確かめられません。刷らずに管理者に知らせてください。 |
| `insurance-too-many-public-expenses` | 公費が3つ以上選ばれています。処方箋に載せられる公費は2つまでです。［保険と資格確認］で選び直してください。 |
| 知らない符号 | 刷れない理由があります（符号）。管理者に知らせてください。 |

- **出す順と、絞り方**（PS と窓で同じ。見本 `ps-blockers.html`。直しようのないところを直しに行かせない。根拠の種類：`一般の原則`。原因を先に出し、原因を直せば消える結果は、頼みの文にしない）：
  1. `prescription-cancelled` か `not-outside-dispensing` があれば、その1行だけを出す（両方なら取消）。8.1 は同時に保険や投与総量の理由も返すが、刷らない処方について受付や医師に直しを頼むことになるので出さない。
  2. `correction-in-progress` は先頭に出す（訂正が終わると、ほかの理由も変わりうる）。
  3. `slip-frame-too-long` は、行ごとの理由より先に出す。このとき `line-too-long-for-slip` と `too-many-pages-for-slip` は上の表の文では出さず、その下に「行1・行3 も1枚に収まりませんが、上の理由を直すと収まることがあります。」の1行にまとめる（医師に頼む文を付けない。氏名などが長いと、ふつうの1行にも `line-too-long-for-slip` が付く。PR #1015 の動作確認の R2）。`too-many-pages-for-slip` だけなら「枚数も20枚を超えますが、上の理由を直すと減ることがあります。」。
  4. 残りはサーバーの返す順のまま。
- **保険の理由の行に［保険と資格確認］を置く**（`insurance-not-selected`・`insurance-selection-stale`・`insurance-too-many-public-expenses`。`appointment.manage` と `insurance.record.view` を持つ職員だけ）：押すと、受付一覧と同じ窓（`InsuranceDialog`）を、PS の受付で開く。閉じたら 8.1 を読み直し、フォーカスは押したボタン（消えていれば「刷れない理由」の行）に置く。置く理由：この窓の入口は今日の受付一覧にしかないので、前の日の受付（17.1 の入口4・5）で保険が後から直されていると、文が頼む選び直しがどこからもできず、再発行できない。選び直す API は受付の日を問わない（`reception-insurance.md` 6節）ので、API の追加は要らない。窓の見出しの「本日 09:55 受付」は、前の日の受付なら日付と「（本日の受付ではありません）」にする（今は「本日」と固定で書いている）。前の日かどうかは、8.1 の `serviceDateIsToday` を PS から窓に渡す。
  - **窓の読みに、患者を開いたときの理由を渡す**（設計の再確認の必須1 (b)）：窓が候補の保険を読む `fetchCandidates`（`GET /api/patients/{id}/insurances`）は、今は `accessReason` を付けない。今日の受付がない患者では、理由を選ばせる設定の医療機関で 403 になり、「患者の保険を読めませんでした。」で止まる。口は `accessReason` を受けるので、PS が持つ理由（開いた患者の `accessReason`）を窓に渡して付ける。受付一覧から開くときは今のまま（今日の受付がある）。
  - **前の日の受付では「資格確認を記録する」の段を出さない**（臨床安全の R7。HZ-146）。代わりに「資格確認は、受付の日だけここで記録できます。今日確かめた結果は、患者の保険の画面で記録してください。」と出す。前の日の受付に今日の確かめを足すと、受診の日に確かめたように読める。この窓を PS から開くのは、刷るための保険の選び直しだけ。「この受付の資格確認の記録」の一覧は残し、前の日の受付では時刻に日付を付ける（「2026/12/16 10:12 確認できた」）。
  - **「保険なし」を選べるようにする**（臨床安全の R8）：まだ一度も選んでいない受付（`selection` が `null`）では、「今の選択」の段に「保険はまだ選ばれていません。」と［保険なしで受け付ける］を出す。押すと空の組を送る（［保険の選択を外す］と同じ要求。API の追加は要らない）。空の組を選んだ受付では「保険なし（この受付では保険を使いません）」と出し、未選択と見分ける（刷れるかどうかが違う。3.9）。主保険か公費を選んでいる間は［保険なしで受け付ける］を押せない。［保険の選択を外す］の完了の文は「保険の選択を外しました。この受付は「保険なし」になります。」にする（外した後は、保険の欄が空の処方箋が刷れる）。受付一覧から開いた窓でも同じ。
    - **受付一覧の印は変えない**（PR #1046 のコードの R1。受入テストを書く前に決めた）：「保険なし」を選んだ受付にも、受付一覧の「保険：未選択」が残る。一覧の `insuranceSelected` は「今の選択に中身が1件以上あるか」（`reception-insurance.md` 6.4）で、空の組と未選択を分けないため。一覧の印で刷れるかどうかは決まらず（決めるのは 8.1 の `insurance` と `blockers`）、窓を開けば「保険なし（この受付では保険を使いません）」と「保険はまだ選ばれていません。」で見分けられ、残っても起きるのは窓をもう一度開く手間だけなので、取り違え・見落としにはならない。逆に、画面だけで印を消すと、本当に選んでいない受付の印まで消えうる。一覧でも見分けるには API が空の組を分けて返す必要があり、後の改善にする（15節に足した）。根拠の種類：`一般の原則`（分からないことを、分かったように見せない）。
- `total-quantity-missing` のうち、マスタの更新が要る場合（3.4 の R9）をサーバーの応答で見分けられるようになったら、文を分ける（M3-12b）。それまでは上の文。
- 窓の 409（`slip-not-printable` 以外）：
  - `version-not-latest`：窓を閉じて PS を読み直し、読み直した結果で文を分ける（できない操作を頼まない。17.5 と同じ型）：
    - 刷れる版がある：「処方が訂正されました（第N版）。何も発行していません。新しい内容を確かめてから印刷してください。」（UI-5-2）
    - 院内へ訂正されている（`not-outside-dispensing`）：「院内処方に訂正されました。何も発行していません。処方箋は刷れません。」
    - 処方が一覧から消えている（発行が1枚もないまま院内へ訂正。8.1 は返さない。取消は下の `prescription-cancelled`。読み直すまでの間に取消されて消えた場合もあるので、文は両方を書く）：「この処方は、院内処方に訂正されたか、取消されました。何も発行していません。処方箋は刷れません。」
    - ほかの刷れない理由がある：「処方が訂正されました（第N版）。何も発行していません。下の「刷れない理由」を確かめてください。」
  - `slip-preview-changed`：17.3 の「窓で見た中身と違うとき」
  - `prescription-cancelled`（窓を開いている間に医師が取消した。PR #1046 のコードの R3）：`version-not-latest` と同じく窓を閉じて PS を読み直し、左の面の先頭に「この処方は取消されました。何も発行していません。処方箋は刷れません。」を出してフォーカスを移す。サーバーは版の確かめより先に取消を確かめるので（7.1 の手順4）、取消は `version-not-latest` では届かない。発行が1枚もない処方なら一覧からも消えている（8.1 は返さない）が、文は同じにする
  - `prescription-context-mismatch`：「この画面の患者と処方が合いません。何も記録していません。処方箋の画面を開き直してください。」
  - `encounter-cancelled`：「この受付は取り消されています。処方箋は刷れません。」
  - `slip-not-current`（送り直しで）：窓を閉じて PS を読み直し、「発行は済んでいますが、その後に処方か紙の状態が変わったため、紙は刷れません。紙の一覧で、今の状態を確かめてください。」（紙は出ていないが発行は残り、古い版の紙なら始末が要る。前の文は、発行が済んだことが伝わらなかった）
  - `correction-in-progress` で、本文に `issueNumber` が**ある**（送り直しで、発行は済んでいる。3.8・18節の2。見本 `ps-resend.html`）：窓を閉じず、注意「第1回の処方箋は発行済みです（12/17 10:21 架空 事務子）が、紙は刷れません。医師（架空 一郎）が処方を訂正中です。訂正を確定するか破棄するよう、医師に頼んでください。」。その下に「訂正が破棄されたら、［印刷できるか確かめる］で同じ紙を刷れます。窓を閉じた後に刷るときは、再発行（理由「紙が出なかった」）になります。」。操作は［閉じる］と［印刷できるか確かめる］（同じ `requestId`・同じ本文で送る）だけにし、［印刷する］は出さない。200 なら 17.3 の2へ、訂正が確定していれば上の `slip-not-current`。
  - `correction-in-progress` で、`issueNumber` が**ない**：上の表の文。送り直しのときは頭に「発行していません。」を付ける（結果が分からなかった発行が、残っていないと分かったため）。
  - `request-id-reused`：「この内容では送れませんでした。窓を閉じ、紙の一覧で発行されたかを確かめてから、もう一度開いてください。」（画面の誤り。詳細に符号）
  - `access-reason-required`：今の「この患者を開く理由を選んでください」の窓を出し、選んだ理由で送り直す（PS・17.9a・控え・保険の窓を読むときの 403 も同じ。17.13）
  - 503 `commit-outcome-unknown`：「発行できたかどうか確かめられませんでした。［発行されたか確かめる］を押してください（同じ内容で確かめるので、2枚目にはなりません）。」（V-07 の結果が分からないときの形）
  - 通信の失敗：「発行できませんでした。何も記録していません。通信を確かめて、もう一度［印刷する］を押してください。」【推測：応答が来ないまま切れたときは結果が分からないので、503 と同じ文にする。送れなかったと分かるときだけこの文】

### 17.7 印字の型（A5。問い2。見本 `ps-slip.html`）

様式第二号の欄を、A5 縦（148mm×210mm）に、上から次の順で置く。紙の上の値は写し（6.8）の文字だけで、画面で書き換え・省略・計算をしない。

```
再発行（第2回）           処  方  箋                               ← 左は第2回以降だけ。大きく太く。初回も行の高さは同じ
              （この処方箋は、どの保険薬局でも有効です。）
| 公費負担者番号 | 第1公費           | 保険者番号             | 06139999          |
| 公費負担医療の受給者番号 | 第1公費 | 被保険者証の記号・番号 | 記号・番号（枝番） |
| 患者 氏名・生年月日（和暦（西暦））（満N歳）・男女・区分 | 保険医療機関の所在地及び名称・電話番号・保険医氏名［印］ |
|                                                         | 都道府県番号・点数表番号・医療機関コード |
| 交付年月日 | 令和8年12月17日 | 処方箋の使用期間（空欄）と様式の注 |
| 処方 | 変更不可（医療上必要）・患者希望 の欄（空）                                     |
|      | 1) 薬名                                          分量の名前と値                  |
|      |    用法及び用量                                                                |
|      |    留意事項：補足                                                              |
|      | （斜線）以下余白                                                                |
|      | リフィル可（ ）回（空）                                                          |
| 備考 | 再発行の文（6.6）、remarks                                                       |
| 保険医署名（空）                                                                         |
| 調剤済年月日・保険薬局の所在地及び名称・保険薬剤師氏名（空。薬局が書く）                    |
| 公費負担者番号・受給者番号（第2公費）                                                     |
（欄外の下）患者番号 0000101   発行の番号 3F9A21C0-2   1枚中1枚目
```

- 欄の名前は様式の言葉のまま刷る（`ui-writing.md` は画面に当て、紙には当てない。紙は様式と記載要領が決める）。
- 文字：本文 9pt、欄の名前 7pt、患者の氏名 12pt 太字、「再発行（第N回）」14pt 太字。番号は等幅の字体（UI-8-5 の考え）。日本語のフォントは端末のもの（3.1 の A）。
- 処方の行：1段目に「1)」と薬名（左）と分量（右。「1日分量」「1回分量」「投与総量」の名前を値の前に刷る）、2段目に用法及び用量、3段目に「留意事項：」と補足（ないときは段を作らない）。行の間に細い線。量の基準の文字（「（製剤量）」「【原薬量】」）は値の直後に同じ大きさで刷る（REQ-402 の10）。
- 最後の行の下に斜線と「以下余白」（6.2）。
- 押印の枠：`seal` のとき医師の氏名の右に 10mm 四方の枠と「印」。`signature` のとき氏名を刷らず、署名の空き（高さ 10mm）。長い氏名は枠の左で折り返す。
- ページ（6.7）：どのページにも上の欄（患者・保険・医療機関・医師・交付年月日）と欄外の患者番号・発行の番号・「N枚中M枚目」を刷る。最後のページ以外の処方の欄の末尾に「（次の紙に続く）」、2枚目以降の処方の欄の先頭に「（前の紙からの続き）」を刷る。

**1ページあたりの量（`SlipLinesPerPage` への答え）**：行の数で固定すると、最も長い架空の値（薬名200文字・補足200文字）の行1つが処方の欄を超える（撮って数えて18段）ので、行の数の上限ではどう決めてもはみ出しを防げない。上限を1行にすると、ふつうの処方も1行ごとに紙が分かれる。そこで、**行の数でなく「段」の数で割る**（6.7 に書いた。architect の確かめを経て採った）。続きの印・分量の文字・上下の欄の可変の値も段に数える（下）。

- 高さの配分（#996 で決め直した。前の決めは「処方の欄を 80mm に固定」）：**伸び縮みするのは処方の欄だけ**にし、ほかの部分は決めた高さから縮まない（縮むと、紙の下の端で黙って切れる）。処方の欄は、残りの高さを全部使う。

| 上から | 高さ | 決まり |
| --- | --- | --- |
| 紙の余白 | 上下 6mm ずつ | 部分の間は 1mm |
| 題の行 | 「処方箋」12pt と注 7pt の2行 | 「再発行（第N回）」14pt は左に置き、行の高さを増やさない |
| 保険の欄 | 番号の行は1段、受給者番号と記号・番号の行はいつも2段（9mm） | 欄の名前（7pt）の1行は 3mm（`--slip-row-label`） |
| 患者・医療機関の欄 | 所在地及び名称と、生年月日・電話の行はいつも2段（9mm）。保険医氏名の行は 10mm 以上 | 押印の枠は 10mm 四方。署名のときも空きを 10mm 残す |
| 処方の欄 | 残り全部 | 要る高さは、15段（4.5mm×15）と上下の欄の名前と線で約 76mm。超過0のとき、残りは約 87mm |
| 備考・署名・薬局・第2公費 | 備考はいつも2段（9mm）、保険医署名 5mm、調剤済年月日 9mm、第2公費1段 | |
| 欄外 | 7pt の1行（3mm） | 患者番号・発行の番号・枚数 |

  残りと要る高さの差（約 11mm）は、行の間の線・端末のフォントの行の高さの違い・上下の欄が数えた段より1段伸びる分の余り。余りで段を増やさない（`SlipRowsPerPage` は 15 のまま）。通し試験 PS-44 で測ると、処方の欄は超過0で 87.5mm、最も詰まる7行の紙でも「以下余白」が 15.8mm 残る（試験のコンテナのフォント）。
- 1行が使う段：6.7 の式。薬名の段 `ceil((行の番号の幅 + 薬名の幅) / 22)`（行の番号の幅は 6.7。1〜9行目は 1.5、10〜99行目は 2）、分量の段 `ceil(分量の幅 / 15)`、1段目は `max(薬名の段, 分量の段)`（分量の列は右の約 46mm で折り返し可にする。見本の（3）。折り返しても切らず、分量の文字の続きは次の段に出る）、用法及び用量の段 `ceil(幅 / 32)`、留意事項の段は補足がなければ0、あれば `ceil((補足の幅 + 5) / 32)`（5 は「留意事項：」の分）。幅は全角を1、半角を 0.5 と数える。処方の欄の各段（`.r1`・`.r2`・`.r3`）は `overflow-wrap: anywhere` で折り返す（英数字の長い語で、数えた段より増えない）。22・15・32 は、見本 `ps-slip.html` を A5 で撮って数えた、9pt の全角の字が薬名の列（約 82mm）・分量の列（約 46mm。撮ると「1日分量 時点ごとに異なる（用法及」の16.5字前後）・処方の欄の幅（約 128mm）に入る数（23 前後・16 前後・33 前後）から1字余らせた値。最初の机上の見積もり（28・40）は撮ってみると多すぎた。
- 処方の欄に入る段：処方の欄の上下の欄（「変更不可・患者希望」と「リフィル可」）を除いて **15段**（`SlipRowsPerPage = 15`）。続きの印：2枚目以降の先頭に「（前の紙からの続き）」で1段、最後のページは「以下余白」で1段、それ以外のページは末尾の「（次の紙に続く）」で1段を使う（最後かどうかによらず末尾の1段）。したがって容量は、**1枚目 14段、2枚目以降 13段**（どちらも、下の超過を引く前）。1枚の処方でも「以下余白」で14段。
- 上の欄・下の欄の可変の値（設計の M2 の (c)）：上の欄・下の欄は値で伸びる。次を同じ関数で段に数え、基準（いつも取ってある段）を超えた分（超過）を、どのページの容量からも引く。同じ行に並ぶ欄は大きい方だけを数える（6.7）。

| 可変の値 | 基準 | 1段の字の数（定数） | 上限（値の決まり） |
| --- | --- | --- | --- |
| 医療機関の所在地及び名称のセル（所在地と名称を続けて数える） | 2段 | 15（`SlipFacilityCharsPerRow`。撮ると15字ちょうど入る。間の空白1字は数えない（受入テスト PS47 の境目のとおり）ので、ちょうどの長さでは紙で1段多くなる。その1段は上の配分の余りに収まる。PS-44 の最も長い場面がこの形） | 名称100・所在地200（5.7）。超過で容量が減り、足りなければ `slip-frame-too-long` |
| 患者の氏名のセル（12pt 太字。字の幅は 9pt の 4/3 倍なので全角 1 字を 4/3 と数える） | 1段 | 10（`SlipPatientNameCharsPerRow`） | 氏名の上限（患者の登録の決まり）。超過で容量が減り、足りなければ `slip-frame-too-long` |
| 備考（再発行の文＋`remarks`） | 2段 | 32（`SlipRemarksCharsPerRow`） | `remarks` は 3件まで・1件 64字まで（6.8 に足す。【推測：今の `remarks` の中身は止める理由の補足程度で、長い文は要らない】） |
| 公費負担者番号（第1公費）と保険者番号の行（大きい方） | 1段 | 10（`SlipNumberCharsPerRow`） | 番号の決まり（8桁なので、ふつうは伸びない） |
| 受給者番号（第1公費）と、記号・番号（「・」と「（枝番）」の分を足す）の行（大きい方） | 2段 | 10（`SlipNumberCharsPerRow`） | 記号・番号の登録の決まり（`insurance.md`） |
| 生年月日・年齢・男女（空白と括弧の分を足す）と、電話番号の行（大きい方） | 2段 | 生年月日 15（`SlipBirthCharsPerRow`）、電話 10（`SlipPhoneCharsPerRow`） | 電話番号の決まり（5.7） |
| 保険医氏名（押印の枠の左の幅） | 2段 | 11（`SlipPrescriberCharsPerRow`） | 職員の氏名の決まり |
| 第2公費の番号2つ（欄の言葉の分を足す） | 1段 | 32（`SlipSecondPublicCharsPerRow`） | 番号の決まり |

- 割り方：6.7 のとおり、行を順に詰め、次の行が残りの段に入らなければ次のページに送る（1つの行をページの間で割らない）。ふつうの内服（薬名・用法及び用量が各1段、補足なし＝2段）なら1ページに7行（見本の（2））。
- **どのページにも入らない行**（`SlipRowsPerPage − 2 − 超過` の段を超える行）は刷らずに止める（7.1 の手順5の行ごとの止め `line-too-long-for-slip`）。2枚目以降に送られても続きの印・「以下余白」と合わせて容量に入る最大の行だけを通す。起きるのは、長い薬名（マスタの名前は 200文字まで。それだけなら 10段で入る）に長い補足が付いたとき、分量の文字が長く折り返したときなどで、医師が補足を短くする訂正で直せる。文は 17.6。見本の（1）は、薬名200文字・補足200文字の行（10＋1＋7＝18段）。#996 で高さの配分を直した後は、余り（上の高さの配分）で枠に入って見えるが、余りは端末のフォントの違いに備えた分なので当てにせず、段の数で止める（はみ出した紙では、行の続きが切れて読めなくなる）。超過で容量がふつうの行1つ（2段）と続き・余白の印（2段）を割るときは、処方ごとに `slip-frame-too-long` で止める。
- 定数（サーバー）：`SlipRowsPerPage = 15`、`SlipDrugNameCharsPerRow = 22`、`SlipQuantityCharsPerRow = 15`、`SlipTextCharsPerRow = 32`、`SlipFacilityCharsPerRow = 15`、`SlipPatientNameCharsPerRow = 10`、`SlipRemarksCharsPerRow = 32`、`SlipNumberCharsPerRow = 10`、`SlipBirthCharsPerRow = 15`、`SlipPhoneCharsPerRow = 10`、`SlipPrescriberCharsPerRow = 11`、`SlipSecondPublicCharsPerRow = 32`。通し試験 PS-44 が、サーバーが同じ関数で作った中身（`web/e2e/support/slipScenes.json`。同じであることは `Issue996SlipFrameTests` が確かめる）を紙に出し、要素ごとに枠の中かを測る。はみ出したら定数を小さくする。【推測：端末のフォントで字の幅が変わる。確かめたのは試験のコンテナのフォントだけ】
- 根拠：段で数えることは `一般の原則`（帳票の改ページは、入る高さで割る。行の数の上限だけで割ると、長い行で溢れるか、短い行で紙が増える）。

### 17.8 印刷用の要素と、アプリの画面を印刷したとき（問い5）

- 印刷用の要素は、アプリの根の要素（`#root`）の外の兄弟の要素 `#slip-print` に、発行の応答を受けて 17.3 の2で照らした後だけ置き、`afterprint` で中身を捨てる。画面には見せない（`@media screen` で隠す）。
- 印刷の CSS（`@media print`）：`@page { size: A5 portrait; margin: 0 }`。`#slip-print` に中身があるときは `#root` を隠して `#slip-print` だけを刷る。ないときは `#root` を隠し、`#root` の外に常に置いた文「この画面は、渡すための紙ではありません。処方箋と文書は、それぞれの画面の［内容を確かめて印刷する］から印刷してください。記録の写しは、過去の記録で版を開き、［この版を印刷する］から印刷してください。」だけを刷る（記録の文は #550 の E1 で足し、文書の印刷を足した E2b で、処方箋と文書の両方に当てはまる文に替えた。記録の写しは別の要素 `#record-print` に置き、そちらに中身があるときは A4 で刷る。`documents.md` 25節の2）。インラインのスタイル・スクリプトは使わない（UI-8-8）。
- **中身を捨てる場面**（セキュリティの R1）：`afterprint` に加えて、自動ロック・手でのロック・ログアウト・セッションの失効・開いている患者の切り替え・PS を離れたとき。`#slip-print` は `#root` の外にあり、画面を作り直しても消えないので、患者の情報を消す共通の仕組み（UI-6-8）からも空にする。
- 控え（17.5）と印刷の前の見本（17.2 の右の面）は `#root` の中なので刷られない（Ctrl+P で、発行の記録のない紙ができるのを止める）。
- ヘッダー・フッター（URL・日付）が出る環境なら、17.3 の印刷の設定の文で案内する（12.3 で確かめる）。

### 17.9 受付一覧の知らせと、受付の日をまたぐ一覧（問い6。見本 `ps-reception.html`）

- R1 の見出しの2行目の、「状態の列の注意：N件」の右に「処方箋の対応：N件（前の日を含む）」を足す（1行目に置くと 1366px で折り返し、件数が届いたときに一覧が下へ動いて行も減るため、#996 で2行目に変えた。件数が届く前も「処方箋の対応：読み込んでいます…」を同じ場所に出し、届いたときに配置を動かさない。`GET /api/prescription-slips/attention/count` の件数。18節の3。`prescription.print.view` を持つ職員だけに出し、ない職員には呼ばず、置き場ごと出さない。0件でも出す。読めないときは「処方箋の対応：（件数を読み込めません）」。UI-6-10）。**読み直し**：件数は受付一覧の版を比べる自動の読み直し（ADR-0055 の決定5）に乗らない（前の日の受付の処方の訂正では、今日の一覧の版が変わらない）。受付一覧を開いたとき、受付一覧の自動の読み直しのたびに件数だけの口も読み直して差し替える（読めなければ「件数を読み込めません」。前の件数を残さない）。**自動の読み直しで呼ぶ口は、無操作の時刻を進めない**（`authentication.md` 3節・ADR-0055 の決定5。設計の N1）：15秒ごとの自動の呼び出しで 8.3 を呼ぶと、無操作の時刻が進み、自動ロックが効かなくなる。自動で呼ぶ口には `DoesNotExtendSessionMetadata` を付け、監査（閲覧の記録）を積まない。**自動で呼ぶ口は、件数だけを返す `attention/count` に限る**（#541 で、患者の識別情報を返さない専用の口として作った。セキュリティの M1、18節の3）。左の列の件数も同じ値を使う。**8.3 そのものには `DoesNotExtendSessionMetadata` を付けない**（8.3 は医療機関全体の患者ID・氏名などを返す口で、この属性は口ごとにかかる。付けると人が開く読みも無操作の時刻を進めず、一覧の単位の記録も積まなくなる）。識別情報を返す口にはこの属性を付けない、を決まりにする。人が「処方箋の対応待ち」の一覧を開いたときの 8.3 の読みは人の口（無操作の時刻を進め、閲覧の記録を積む）のままにする。押すと「処方箋の対応待ち」の一覧に移る。左の列の業務の組にも「処方箋の対応待ち（N件）」を置く（`prescription.print.view` を持つ職員だけ）。
- R1 の行の状態の列の2段目に受付ごとの印（列は足さない。`experience-design.md` 5.3）：`prescriptionSlipSettlementRequired` が真なら「処方箋：古い紙の始末が要る」、それが偽で `prescriptionSlipReissueRequired` が真なら「処方箋：刷り待ち」。どちらも注意の形。一覧の行の短い言葉は足さない（どちらも13字以内。UW-6-1〜6-4）。
- 「処方箋の対応待ち」（一覧の型。業務の組）：列は 受付の日｜患者ID｜氏名｜カナ｜生年月日｜対応｜紙｜古くなった時刻。「対応」は「古い紙の始末」「刷り待ち（医師に確かめる）」（両方なら2段）、「紙」は始末の要る紙ごとに「第1回 交付：記録あり／記録がありません」。並びは古くなった時刻の古い順（8.3）。同姓同名・同じ読みは患者IDと生年月日で見分ける（臨床安全の R8。8.3 の項目に患者番号・生年月日が入ることは M3-12c の受入条件）。
  - 選んだ行の帯：識別（患者ID・氏名・カナ・生年月日。年齢は 8.3 が返さないので出さない）、「受付の日 12/16（水）」と［処方箋の画面を開く］（Enter）。性別・受付の時刻・診療科は 8.3 が返さないので出さない（API に足さない：この帯でできるのは画面を開くことだけで、開くと帯2と PS の見出しに出る。記録・印刷の前に必ずそこを通る）。押すと患者を開き（その患者に今日の受付がなく、理由を選ばせる設定なら今の理由の窓）、その受付の PS を開く。PS の見出しの行に［処方箋の対応待ちに戻る］を出す（この一覧から開いたときだけ）。
  - 空：「処方箋の対応待ちはありません。」。失敗：「処方箋の対応待ちを読み込めませんでした。［一覧を読み直す］を押してください。」

### 17.9a この患者の処方箋（前の日の受付を開く入口。#996。見本 `ps-patient.html`）

- 置き場：「開いている患者」の組の項目「この患者の処方箋」（`experience-design.md` 3.2・3.3）。一覧の型。件数は出さない（仕事の残りの数ではない）。
- 見出しの行：「この患者の処方箋」、患者の氏名と患者ID（UI-3-7）、「10:25 時点の内容」［読み直す］。
- 列（処方ごとに1行。受付の新しい順）：受付（日付と曜日・時刻。今日なら「本日」を添える）｜診療科｜担当医｜処方（「第1版（院外）」「第2版（院内）」「第1版（取消）」）｜最後の紙（「第1回　発行 12/16 11:20　3F9A21C0-1」。なければ「まだ発行していません」）｜紙の状態（17.5 の言葉）｜交付（「記録あり」「記録がありません」。紙がなければ「―」）｜対応（17.9 の「古い紙の始末」「刷り待ち（医師に確かめる）」。なければ「―」）。薬名は出さない（8.4。開けば見える）。
- 選んだ行の帯：「選んだ行：12/16（水）10:10 受付　糖尿病内科　担当 架空 一郎　処方 第1版（院外）」と［処方箋の画面を開く］（Enter）。その受付の PS を開き、選んだ処方を選択中にする。PS の見出しに［この患者の処方箋に戻る］（ここから開いたときだけ）。患者は既に開いているので、開く理由は聞き直さない（開いたときの理由を渡す。今日の受付がある患者は理由なしで開いていて、そのまま前の日の受付も読める。サーバーが患者で決めるため。9.2）。
- 開いたときの選び：先頭の行。並びと列で前の日の受付と今日の受付を見分け、PS の見出しの行の「（本日の受付ではありません）」（17.2）でもう一度分かる。
- 再発行で、新しい受付を作らせない案内は置かない（受付の画面に処方箋の事情を持ち込まない）。患者が紙をなくした場面では、この一覧の行から［再発行する］へ進む。
- 空：「この患者に、処方箋を刷る処方はありません。」。失敗：「この患者の処方箋を読み込めませんでした。［読み直す］を押してください。」。`truncated`：一覧の下に「新しい受付から50件を出しています。それより前は出していません。」。
- 患者を切り替えたら閉じる（ほかの患者の画面と同じ。`experience-design.md` 3.4）。遅れて届いた応答は、応答の `patientId` と開いた回で捨てる。

### 17.10 医療機関の情報（問い7。見本 `ps-facility.html`）

- 置き場：設定の画面（読み物の型。管理者）に札「医療機関の届け出た情報（処方箋・文書に刷る）」を足す。項目：名称（100文字まで）、所在地（200文字まで）、電話番号（任意。例 03-1234-5678）、都道府県番号（2桁。例 13）、医療機関コード（7桁）。条件は入れる前から欄の下に書く（UI-6-4）。点数表番号は「1（医科）」と文字で出し、欄にしない（3.10）。
- 札の上に「第N版　記録 12/01 10:00 架空 管理子」。まだないときは注意「まだ登録されていません。登録するまで処方箋を印刷できません。」。
- 保存：［医療機関の情報を保存する］。確かめの窓は置かない（新しい版を足すだけで、誤りは次の版で直せる。UI-5-8）。変えた欄に「変更あり」の文字。完了「医療機関の情報を保存しました（第N版、10:12）。これから刷る処方箋に使います。刷った処方箋は変わりません。」。409 `facility-profile-version-conflict` は UI-6-7 の文。
- 権限：`settings.read` で見るだけ（欄は読むだけの形）、`settings.update` で書ける。

### 17.11 投与総量を確定前の確認に並べる（問い9。`prescriptions-ui.md` の画面P3）

- 画面P3 の量の列に「投与総量」を足し、1日量の列の右・日数（回数）の列の左に置く（1日量×日数と投与総量が隣り合い、「1日18単位×28日分に1キット」の食い違いに医師が気づける。3.4・7.6）。値は `review` の `total` のまま「3キット（製剤量）」。要らない行（内服）は「―」。要るのにない行は「未入力」と文字で出す（確定できない理由にも出る）。
- 入力（処方の行のカード。M3-12b）：投与総量の欄（数と単位の選び。単位は薬ごとのマスタの単位だけ）を、投与経路が注射・外用の行にだけ出す。欄の名前は「投与総量（製剤量）」。比べ・計算はしない（3.4）。
- #911 の臨床安全の R4・R5（PR #945）の直し：
  - 薬を選び直したら、投与総量の数と単位を空に戻す（今の作りのまま。前の薬の「3」が別の薬に残らないことの試験がないので足す。17.16 の PS-V14）。確定前の確認の「未入力」の表示にも試験を足す。
  - 保存の応答の `normalized` の `total` を、1回量の欄と同じく欄に入れ、「全角の数字を半角に直しました（３ → 3）」を投与総量の欄の下に出す（`prescriptions-ui.md` の全角の決まり。応答が届くまでに欄が書き換わっていたら入れない）。

### 17.12 文言の決まりに足す語（問い8）

`ui-writing.md` 6.4 にこのPRで足した：投与総量／1日分量・1回分量／【原薬量】／発行・再発行・発行の番号／渡したと記録する（交付）／始末（回収した・薬局に連絡した）／今の紙・再発行で置き換わった紙・古い版の紙・始末した紙／刷り待ち／出さない（訂正の後の版の処方箋）／控え（印刷用ではありません）／印刷の前の見本。

### 17.13 状態ごとの表示（PS）

| 状態 | 表示 |
| --- | --- |
| 読み込み中 | 左の面「処方箋の一覧を読み込んでいます…」。右の面は空。前の患者の内容を残さない（UI-6-1） |
| 読み込みの失敗 | エラー「処方箋の一覧を読み込めませんでした。［読み直す］を押してください。」（空の文と別。UI-6-10） |
| 空 | 「この受付に、院外処方の確定したものはありません。」 |
| 権限なし（画面ごと） | 「この画面を使う権限がありません。必要なら管理者に頼んでください。」。R1 の［処方箋を印刷する］は `Can` で出さない |
| 403 | UI-6-6（まずセッションを問い直す） |
| 403 `access-reason-required`（開いている間に、今日の受付が取消された・日付が変わった） | 「この患者を開く理由を選んでください」の窓を出し、選んだ理由で読み直す。選んだ理由は、開いた患者の理由として持ち、続く読みと発行に付ける。窓を閉じたら患者の画面と同じく中身を出さない |
| 同時に別の人が変えた | 版が変わった：`version-not-latest`（17.6）。別の端末で刷られた：`slip-already-issued`（17.4）。窓で見た中身が変わった：`slip-preview-changed`（17.3）。交付・始末：`slip-already-handed-over`「この紙は別の職員（氏名）が先に渡したと記録しました（時刻）。」、`slip-already-settled`「この紙は別の職員（氏名）が先に始末を記録しました（時刻）。」。自分の二重送信なら「あなたが先に記録しています（時刻）。」（UI-6-7）。どれも PS を読み直す |
| 自動の読み直し | PS 自体は作らない（手の空いたときに開く画面で、刷る前に必ず窓を開いて 8.1 を読み直す。17.3）。見出しの行の「何時時点の内容」と［読み直す］。R1 の「処方箋の対応：N件」は、受付一覧の自動の読み直しのたびに読み直す（17.9） |

### 17.14 主な流れと手数（キーボード）

| ID（`experience-design.md` 6節に足した） | 場面 | 始まり | 終わり | 目標（入力を除く操作／画面の移り変わり） |
| --- | --- | --- | --- | --- |
| K-10 | 処方箋を刷って渡す（F-医事-6。CASE-01 の10） | 受付一覧を開いた状態 | 交付の記録が残った | 6 ／ 1（行を選ぶ →［処方箋を印刷する］→［内容を確かめて印刷する］→［印刷する］→ 印刷の画面の［印刷］→［渡したと記録する］） |

- キーボード：R1 で行を選び、Tab で［処方箋を印刷する］に移って Enter（既定の操作は変えない）。PS を開いたときのフォーカスは操作の帯の［内容を確かめて印刷する］（刷れないとき・刷るものがないときは「刷れない理由」の最初の行）。窓は UI-7-6（Esc でやめる。閉じたら開いた元へ戻す）。
- 押したボタンが画面から消える操作の後のフォーカス（UI-7-6。PR #1082 の画面の確認の M1。body に落とさない）：

  | 押したもの | 移す先 |
  | --- | --- |
  | 控えの［印刷の前の見本に戻る］・［控えを閉じる］ | その紙の行の［控えを見る］ |
  | 遅れて届いた発行の知らせの［この知らせを閉じる］ | 今出ている画面の見出し |
  | 受付一覧の見出しの［処方箋の対応：N件］、PS の［処方箋の対応待ちに戻る］ | 「処方箋の対応待ち」の見出し（先頭の行は選ばない。別の患者の行を選んだ状態で始めないため） |
  | PS の［この患者の処方箋に戻る］ | 選んである先頭の行（読み込みの間と、行がないときは見出し。待つ間に職員がほかへ移っていれば動かさない） |

  左の列から開いたときは、押した項目が残るので動かさない。
- 近道のキーは足さない（UI-5-5）。

### 17.15 安全の約束に関わる部分（まとめ）

- どの患者の紙か：PS は帯2の患者・受付だけ（17.1 の A）。窓の先頭に患者（UI-5-1）。発行の応答は「開いた回」で照らしてから印刷用の要素に置く（17.3 の2）。窓で見た中身と刷る中身が同じことは、サーバーが `previewDigest` で照らす（7.1 の手順6）。紙の欄外に患者番号と発行の番号を刷り、PS の紙の一覧と控えに同じ発行の番号を出す（紙と画面を照らす）。
- どの日の処方か：PS の見出しと窓に受付の日と「（本日の受付ではありません）」を出し、前の日の処方を初めて刷るときは注意とチェックを足す（17.3）。
- 状態の見せ方：紙の状態の言葉（17.5 の表）と、印刷の前の見本・控え・発行した紙の見分け（見出しの文字と地）。文字で出す（UI-4-1）。
- 重い操作：印刷・再発行（窓1つ。中身は 8.1 の `preview` だけ）、始末（窓1つ、既定で選ばない。紙の状態を文字で出し、今の紙のときは有効な処方箋がなくなることを記録の前に書く）、出さないの記録（窓1つ、医師だけ）。交付の記録と医療機関の情報の保存は窓を置かない（17.5・17.10 に理由）。
- 外れるところ：紙の欄の名前は `ui-writing.md` に当てない（17.7。様式の言葉）。紙の文字の大きさ（9pt など）は `ui-guidelines.md` 8節（画面の文字）の外。

### 17.16 実装の後に何を見て確かめるか

| ID | 主張 | 確かめる状態（画面の大きさ・職種・データ・操作） | 確かめ方 | 担当 |
| --- | --- | --- | --- | --- |
| PS-V1 | 印刷の確かめの窓に、対象の患者（氏名・患者ID・生年月日と年齢の文）と［印刷する］［やめる］がスクロールせずに見え、内容の区画だけがスクロールする（V-07 の形） | 1366×660 と 1366×768。医事職員。同じ読みの患者がいて、氏名とカナが長い患者。処方は8行（そのうち1行は薬名200文字・補足200文字）。時点は、開いた直後、内容を最後までスクロールした後、「発行しています…」の間、「発行できたかどうか確かめられませんでした」の間 | 通し試験。患者の3項目を準備した値で探して `toBeInViewport({ ratio: 1 })`、2つのボタンを項目ごと。ページがスクロールしないこと | M3-12d の受入テスト（qa）か実装者 |
| PS-V2 | 遅れて届いた発行の応答で、別の患者の紙を刷らない | 同じ読みの P1・P1'。(a) P1 の発行の応答（201）を遅らせ、その間に P1' を開いてから届ける。(b) 503 の後の［発行されたか確かめる］の送り直しの応答（200）を遅らせ、同じく P1' を開いてから届ける。(c) 「発行しています…」の間に窓を Esc で閉じ、閉じた後に応答を届ける | 通し試験（PS-42）。(a)(b)(c) のどれも、印刷用の要素に P1 の氏名が置かれないこと。(a)(b) は 17.3 の2の注意が出ること、(c) は PS の紙の一覧で確かめる案内が出ること。項目ごとに確かめる | 同上 |
| PS-V3 | 印字の型が A5 の枠からはみ出さない | 次を最も長い値で同時に当てる：薬名200文字・補足の長さ・分量の文字の最も長い形（時点ごとに異なる、桁の上限に【原薬量】、桁の多い投与総量）・氏名と所在地と名称の上限・再発行の文・`remarks` の上限。(1) ちょうど13段（2枚目以降に入る上限）の行が2枚目に送られる処方、(2) ふつうの内服7行（1枚目14段）、(3) 15段を超えて2ページに分かれる処方、(4) 分量の文字が長い行が混じる処方、(5) 段の境目：薬名が行の番号「N) 」を含めてちょうど1段（1行目なら全角20字、10行目以降も20字）の行を容量いっぱいまで詰めたページと、その1字上の行（番号1桁・2桁の両方）。13段を超える行は `line-too-long-for-slip` で止まること、(6) **普通の再発行**（短い値・7行）、(7) 長い記号・番号・公費2つ・長い医師名（押印の枠の左で折り返す）・所在地と名称が5段の再発行。`page.pdf({ format: 'A5' })` | 通し試験（PS-44・PS-47）。処方の欄の各行（分量の文字の右の端を含む）・続きの印・「以下余白」・欄外の発行の番号・「N枚中M枚目」・備考の文が、ページごとに枠の中にあること（要素ごとに大きさを測る）。1枚目と2枚目以降を別々に | 同上 |
| PS-V4 | 紙の状態の言葉が4つとも文字で出て、白黒でも見分けられる | 今の紙・再発行で置き換わった紙・古い版の紙・始末した紙が1つの PS に並ぶ受付（再発行1回の後に訂正、古い紙の1つを始末） | 通し試験で4つの言葉の文字。白黒にした撮影の見比べ | 同上と画面の確認 |
| PS-V5 | PS の見出しの行（患者の氏名・患者ID・受付）・刷れない理由の最初の行・操作の帯がスクロールせずに見える | 1366×660。刷れない理由が3つ（投与総量がない行が2つ・選んだ保険が後で直された `insurance-selection-stale`）、紙が3枚ある受付（刷った受付には必ず保険の選択があるので、「保険を選んでいない」は作れない。PR #1046 のコードの R2） | 通し試験（項目ごと） | 同上 |
| PS-V6 | R1 の見出しの「処方箋の対応：N件」が、件数と「読み込めません」を見分ける。自動の読み直しが、無操作の時刻を進めず、監査を積まない | 前の日の受付の処方を訂正した後（件数1）と、件数の API を失敗させたとき。受付一覧を開いたまま、別の端末で前の日の処方を訂正し、次の自動の読み直しを待つ（件数が増える）。加えて、人の操作をせず自動の読み直しだけを数回回し（時計を進める）、無操作の時刻が進まないこと、自動ロックの時間で画面がロックされること、自動の呼び出しで閲覧の監査の行が増えないこと。加えて、**8.3 は人の口のままであること**：「処方箋の対応待ち」の一覧を人が開くと、無操作の時刻が進み、一覧の単位の閲覧の記録が1行積まれる（8.3 に `DoesNotExtendSessionMetadata` が付いていない） | 通し試験（項目ごと。件数・失敗の表示・無操作の時刻・ロック・監査の行・8.3 の無操作の時刻と記録を別々に） | 同上 |
| PS-V7 | アプリの画面を印刷すると「この画面は、渡すための紙ではありません」だけになり、控え・見本は刷られない | 控えを開いた PS で `page.pdf()` | 通し試験 | 同上 |
| PS-V8 | 始末の窓が、紙の状態を文字で出し、今の紙のときだけ「有効な処方箋がなくなります」を記録の前に出す | 古い版の紙・今の紙・再発行で置き換わった紙が並ぶ PS（再発行1回の後に訂正）。それぞれの［始末を記録する］の窓を開いた状態。1366×768 | 通し試験（PS-48。窓ごとに項目を確かめる）。注意が［始末を記録する］の前にあること | 同上 |
| PS-V9 | 窓で確かめた内容と、刷る紙の内容が同じ（#541 から回した受入条件「印刷の中身を画面と PDF で比べる」） | 医事職員。行ごとに形の違う処方（内服の成分量・時点ごと・頓用・投与総量・補足あり）で、主保険と公費2つ、2枚に分かれるもの。第1回と、同じ版の再発行 | 通し試験。窓の値（患者の氏名・生年月日、行ごとの薬名・分量・用法及び用量・留意事項、保険の番号、医療機関、医師、交付年月日、再発行の備考、枚数）と、印刷の表示（`emulateMedia({ media: 'print' })`）で見えている `#slip-print` の文字を項目ごとに比べる。`page.pdf()` のページ数が窓の枚数と同じ。PDF の見え方は画面の確認が目で見る | M3-12d の受入テスト（qa）か実装者と、画面の確認 |
| PS-V10 | 院内へ訂正した処方が院外と表示されず、刷る操作と見本がなく、始末の入口が残る | 1366×768、医事職員。第1回を刷って渡したと記録し、紛失で第2回を再発行した（交付の記録なし）後、医師が院内へ訂正（古い版の紙が2枚）。刷った後に、選んだ保険が直されている（`insurance-selection-stale`。刷った受付には必ず選択があるので、「保険を選んでいない」は作れない。PR #1046 のコードの R2）。左の列の「処方箋」・受付一覧・対応待ちの3つの入口から | 通し試験（項目ごと）：3つの入口から PS が開く。見出しに「（院内）」があり、PS のどこにも「（院外）」がない。刷れない理由が1行だけ（保険の理由も保険の知らせも出ない）。知らせに第1回・第2回が1枚ずつ並び、文が交付の記録で分かれる。1枚を始末すると残りの1枚だけになる。印刷・再発行のボタンと見本がない。［始末を記録する］で記録できる。取消した処方でも同じ形 | 同上 |
| PS-V11 | 発行の前に、使用期間を過ぎることと、窓を開いた後に中身が変わったことが分かる（7.1 の手順6・8.1） | (a) 前の日に刷って渡し、訂正も取消もない処方を、**患者を探して開き「この患者の処方箋」（入口5）から** PS を開き、交付年月日から5日目に同じ版を再発行（4日目では注意が出ず、最後の日が出る）。(b) 窓を開いた後、別の端末で別の使える保険に選び直して［印刷する］。(c) 交付年月日には有効で、今日は期限の切れた保険での再発行。(d) 2つのタブで同じ処方の再発行の窓（第2回）を開き、両方で［再発行する］ | 通し試験。(a) 注意が［再発行する］を押す前に見える。(b) 発行の行が増えず、窓が閉じて 17.3 の文が出て、フォーカスがその文にある。(c)「保険の有効期間の外です」が出ない。(d) 発行は第2回の1つだけ。遅い方の `#slip-print` が空で、「第2回が …に発行されています」が出る | 同上 |
| PS-V12 | 刷れない理由は、直せる原因が先に出る | 氏名92字の患者、1錠・補足なしの1行の処方 | 画面の試験。`slip-frame-too-long` の文が先頭で、`line-too-long-for-slip` の「医師に、補足を短くする訂正を頼んでください」が出ない。行の番号は補助の1行に出る | 実装者 |
| PS-V13 | 送り直しで訂正中と分かったとき、発行が済んでいることと、刷れないことが分かる | 発行の応答を 503 にし、その間に医師が訂正の下書きを作り、［発行されたか確かめる］を押す。続けて (a) 破棄、(b) 確定の後に［印刷できるか確かめる］。別に、発行が残らなかった 503 の後 | 通し試験。文に回・時刻・職員・医師の氏名があり、`#slip-print` が空で、［印刷する］がない。フォーカスが注意の文にある。(a) 同じ発行の番号の紙が置かれる。(b) 17.6 の `slip-not-current` の文。発行が残らなかったときは「発行していません。」 | 同上（qa か実装者） |
| PS-V14 | 投与総量が、薬の選び直しと全角の数字で食い違わない（17.11） | 投与総量「3」を入れたインスリンの行で、別の注射の薬を選び直す。「３」を入れて保存する。投与総量のない注射の行の確定前の確認 | 画面の試験（`web/src/prescriptions/`）。欄が空になり、保存の本文に前の数が入らない。「3」に変わり知らせが出る。「未入力」が出る | 実装者 |
| PS-V15 | 患者の情報が、印刷用の要素に残らない | 発行の応答を受けて `#slip-print` に中身がある状態で、`afterprint` を起こさずに、(a) 自動ロック、(b) ログアウト、(c) 別の患者を開く、(d) 手でのロック、(e) セッションの失効（どれかの読みが 401）、(f) PS を離れて同じ患者の別の画面へ移る（(d)〜(f) は PR #1046 のセキュリティの R2。17.8 の場面とそろえた） | 画面の試験。場面ごとに `#slip-print` が空 | 実装者 |
| PS-V16 | 前の日の受付の処方箋を、医事職員が患者から辿って開ける | 1366×768、医事職員。同じ読みの患者がいて氏名とカナが長い患者。前の日の受付が3つ（今の紙・始末の要る紙・まだ刷っていない処方）、理由を選ばせる設定。(a) 今日の受付なし、(b) 今日の受付もある（理由なしで開いている） | 通し試験（項目ごと）。左の列に「この患者の処方箋」が出る。3行の状態の言葉と［処方箋の画面を開く］がスクロールせずに見える（`toBeInViewport({ ratio: 1 })`）。開いた PS に選んだ受付の日と「（本日の受付ではありません）」が出る。(a)(b) とも、PS を開いて再発行するまで理由を聞き直さず、止まらない | 同上（qa か実装者） |
| PS-V19 | 前の日の受付でも、保険の理由を PS から直して再発行できる（17.6） | 前の日に刷った後、その保険の番号が直された受付。**今日の受付なし、理由を選ばせる設定**。医事職員。入口5から開く。別に、保険を一度も選んでいない前の日の受付 | 通し試験。「選んだ保険が、後で直されたか…」の行の［保険と資格確認］で窓が開き、その受付の日が出て「本日」と出ない。候補の保険が読める（403 で止まらない）。「資格確認を記録する」の段がなく、記録の一覧に日付が出る。選び直して閉じると、理由が消えて［再発行する］が押せ、窓の保険が新しい番号。一度も選んでいない受付では［保険なしで受け付ける］で理由が消える | 同上（qa か実装者） |
| PS-V17 | 窓の中身を差し替えたら、照らしの値も一緒に替わる（17.3） | 窓を開いた後に別の端末で第1回が刷られ、［印刷する］で `slip-already-issued`。同時に保険も選び直されている | 画面の試験。切り替わった窓の保険・回が読み直した値で、「刷る内容も読み直しました。もう一度確かめてください。」が出て、次に送る本文の `previewDigest` が同じ応答の値、`requestId` が前と違う。503 の後の送り直しでは、`previewDigest` も `requestId` も前と同じ | 実装者 |
| PS-V18 | 今の紙を始末した後、ボタンが［再発行する］になる（17.4 の表） | 第1回を刷り、「回収した」で始末した処方 | 画面の試験。［内容を確かめて印刷する］がなく、［再発行する］の窓に理由の段がある | 実装者 |
| PS-V20 | 前の日の受付の処方を初めて刷るとき、押す前に、古い処方であることと医師に確かめることが分かる（17.3。HZ-561） | 1366×768 と 1366×660、医事職員。(a) 前の日の受付の、一度も刷っていない処方（8行）を、入口5から開く。(b) 今日の受付の、一度も刷っていない処方。(c) 前の日の受付で刷った処方の再発行。(d) 前の日の受付の、刷った後に訂正した版 | 通し試験（項目ごと）。(a) PS と窓の両方に、受付の日の入った注意が出る。窓では注意の文とチェックが、開いた直後にスクロールせずに見え（`toBeInViewport({ ratio: 1 })`）、チェックするまで［印刷する］が押せず、理由の文が出る。チェックすると第1回が刷れ、PS の注意が消える。(b)(c)(d) では注意もチェックも出ない | 同上（qa か実装者） |
| ― | 揃い・行の間の線・押印の枠の位置・欄の名前の読みやすさ | 実際の Chromium の印刷の画面（12.3） | 画面の確認（目で見るしかないので試験にしない） | 画面の確認 |
| ― | 実際のプリンターでの位置のずれ | ― | 確かめない（12.3 の「確かめていないこと」） | ― |

### 17.17 未決事項と、決まりの文書に足すこと

- `ui-guidelines.md` 4節：紙の状態（今の紙・再発行で置き換わった紙・古い版の紙・始末した紙）の表を足す（17.5 の表。M3-12d の前に、決まりの文書の直しで）。→ #920 で足した。始末した紙は、括弧の中に「回収した」か「薬局に連絡した」のどちらか一方を出す形と読んで書いた。
- `visual-design.md`：紙（印刷）の値（pt・mm）の名前がない。17.7 の値を、M3-20 の文書と共通の「印字の値」として 7節に足す。
- `experience-design.md`：3.2 に PS と「処方箋の対応待ち」、3.4 の線、6節の K-10 を、このPRで直した。7節の V に PS-V1 を足すかは、M3-12d で試験を足すときに決める（今は 17.16 の表）。
- 段で割ること（17.7）は 6.7 に書いた（設計の M1）。architect が直した後を再確認する。
- 8.1 の `preview` の全体化と `finalized`・`outdatedBy`・`correctionInProgress` の書き手（臨床安全の S2・設計の R1）、8.3 の受付の時刻・診療科・性別（設計の R1）は、M3-12c の API の頼み（architect の確かめ）。17.2 の「確定した医師・時刻」、17.3 の窓、17.5 の始末の窓の文はこれらの値で書く。
- 推奨で残したもの（M3-12c の受入条件に足す。コードのレビュー）：6.7 の `slip-frame-too-long` の条件を式で書く。「続きの印・以下余白の段を引いた後の容量（`SlipRowsPerPage − 2 − 超過`）が、ふつうの行1つ（2段）を割る」で、17.7 の「2段＋2段」の書き方とそろえる。
- 推奨で残していたもの（セキュリティの R1・R2、臨床安全の R2〜R4、設計の R2〜R4）は、#996 の実装の前にこの節へ入れた：印刷用の要素を捨てる場面（17.8）、件数を出す職員（17.9）、使用期間（17.4）、保険の選び直し（17.3）、確かめを待つ間の理由の欄と `requestId`（17.3）、入口3（17.1）、`reissue-cause-mismatch`（17.4）、7.7 の 409 の文（17.5）。

### 17.18 API の追加で決めたこと（#996 で実装する）

画面の設計から頼んだ4つに、PR #1046 の architect のレビューが答え、正本の節に入れた。新しい ADR は要らない（ADR-0056 の決定1・2の範囲の中）。表も移行も増えない。

| 頼み | 決めたこと | 正本 |
| --- | --- | --- |
| 1. 使用期間を過ぎることを、発行の前に知る | 8.1 の処方ごとに `usePeriodElapsed`。最後の日 `usePeriodLastDate` も返す（臨床安全の R5） | 3.7・8.1、PS-13 |
| 2. 窓で見たものと刷るものが同じことを、発行のときに確かめる | 照らすのは**窓に出した中身の全体**。8.1 の `previewDigest` を発行の本文で返し、違えば 409 `slip-preview-changed`。再発行どうしの競合もこれで止まる | 7.1 の手順6・8.1・9.2・10節、PS-50・PS-51 |
| 3. 保険の有効期間の外を、交付年月日で決める | 8.1 の処方ごとに `insuranceOutOfPeriod`。受付に1つの `insurance.outOfPeriod` はなくす | 3.9・8.1、PS-26 |
| 4. 備考の文を変える | `SlipReissueInput` に前の発行の番号を渡し、8.1 と発行の両方で同じ文にする。発行済みの写しの文は変えない（控えには前の文が出る） | 6.6、PS-10・PS-11 |

このほかに足したもの：

- 8.4（患者の処方箋の一覧）。前の日の受付を開く入口のため（臨床安全の S1。architect が再確認で、この形でよいとした）。
- 8.1 の処方ごとの `firstSlipAfterServiceDate` と、先頭の `serviceDate`・`serviceDateIsToday`（臨床安全の S3。その再確認の後に足したので、architect の確かめが要る）。`usePeriodElapsed` と同じ型（処方ごとの真偽、`preview` の外、今日は `TodayAsync`）にした。
- 閲覧の理由の「今日の受付があるか」を、患者で決める（architect の再確認の必須1。9.2）。

実装の PR ですること：

- `previewDigest` が必須になるので、#541 の試験の共通の補助（`Issue541SlipTestBase`、`Issue541PrescriptionSlipExportTests`、分離の目録 `OrdersCases`）は、発行の前に 8.1 を読む形に変わる。期待値を緩める変更ではないことを PR に書く。`Issue541SlipInsuranceAndFacilityTests.cs` の `insurance.outOfPeriod` の確かめは、処方ごとの値に置き換える。分離の目録に 8.4 を足す。
- **危険事象の一覧（`hazards.md`）に足すこと**（11節の表も直した。PR 本文の対応の表に、1つずつ行を置く。試験の名前が決まってから書くので、この設計の PR では足さない。最後の1行（S3）だけは、この PR で HZ-561 の「起こりうること」・対策（予定）・「まだ確かめていないこと」に書いた。実装の PR は、試験の名前を「確かめている試験」に足す）：

| 行 | 足す・直す中身 | 確かめる試験 |
| --- | --- | --- |
| HZ-560 | 起こりうること：院内へ訂正した版を画面が院外と表示し、古い紙を今も有効と読む | PS-V10 |
| HZ-561 | 起こりうること：院外から院内へ訂正した後、古い紙と院内の薬で二重に渡る（対策：PS と訂正した医師への文、始末の知らせ） | PS-V10、PS-31 |
| HZ-561 | 起こりうること：2つの端末の再発行が重なり、紙が1枚余分に出る（対策：`previewDigest`） | PS-51、PS-V11 (d) |
| HZ-561 | 起こりうること：前の日の紙を再発行する入口がなく、新しい処方で出し直した「第1回」と前の紙が両方有効に見える（対策：8.4 と 17.9a） | PS-49、PS-V11 (a)、PS-V16 |
| HZ-561 | 対策の「前の紙の番号は刷らない」と、残りの「備考の日付が新しい紙自身を指すように読める」を、新しい文（番号と「同じ処方の」）に直す。起こりうること：備考で、同じ日の別の処方の紙まで使えないと読まれ、薬が欠ける | PS-10・PS-11 |
| HZ-564 | 起こりうること：窓で見た後に保険が選び直され、違う保険で刷られる。有効期間の外を今日で判定して示す | PS-50 (a)、PS-26、PS-V11 (b)(c) |
| HZ-561 | 起こりうること：前の日の受付の、一度も刷っていない古い処方を、今日の日付の処方箋として知らせなしに刷る（対策：`firstSlipAfterServiceDate`、PS と窓の注意、窓のチェック） | PS-52、PS-V20 |

レビュー（PR #1046）の推奨の行き先：どれもこの設計に入れ、回したのは上の `hazards.md` への書き足し（臨床安全の R6。S3 の行を除く）だけ。

| 推奨 | 入れた場所 |
| --- | --- |
| 臨床安全 R1（今の紙の始末の窓の文）、R4（訂正した医師への文） | 17.5 |
| 臨床安全 R2（`version-not-latest` の文） | 17.6 |
| 臨床安全 R3（古い版の紙が2枚以上） | 17.2、PS-V10 |
| 臨床安全 R5（使用期間の最後の日） | 8.1・17.4、PS-13 |
| 設計 R1（ボタンを `preview.reissue` で決める） | 17.4 の表、PS-V18 |
| 設計 R2（「同じ処方の」） | 6.6（臨床安全の S2 と同じ） |
| 設計 R3（院内・取消で保険の知らせを出さない） | 17.2 の表、PS-V10 |
| 再確認の臨床安全 R7（前の日の受付の資格確認の記録）、R8（「保険なし」を選べない） | 17.6、PS-V19 |
| 再確認の臨床安全 R9（窓の切り替えで、中身も読み直したと知らせる） | 17.3・17.4、PS-V17 |
| 再確認の設計 R1（8.4 の上限の切り方）、R2（取消した受付） | 8.4、PS-49 |

今の API で足りると確かめたもの：院内かどうか（`blockers` の `not-outside-dispensing`）、409 に出す職員の氏名（8.1 の読み直し。17.3）、対応待ちの一覧の帯（17.9）、訂正した今の版と確定の時刻（`versionNumber`・`finalized`。17.5）、PS の見出しと、PS から開く保険の窓に出す受付の項目（下）。

**受付の項目をどこから読むか**（PR #1046 のコードの R4。受入テストを書く前に決めた。API は足さない）：

- 受付の時刻 `acceptedAt`・診療科 `department`・担当医 `attendingPhysician` は、今ある `GET /api/encounters/{encounterId}`（権限 `appointment.manage.view`）から読む。診療日と今日かどうかは 8.1 の `serviceDate`・`serviceDateIsToday` だけを使い、この口の値や端末の時計で決めない。
- 患者の項目（氏名・カナ・患者ID・生年月日・性別）は、開いている患者（帯2）から窓に渡す。受付の応答から集めない。
- この口と 8.1 の応答の `patientId`・`encounterId` が、開いている患者・受付と同じときだけ出す。どちらかが違えば、PS の中身も受付の項目も出さず、「処方箋の一覧を読み込めませんでした。［読み直す］を押してください。」にする（別の患者の受付の時刻や担当医が、開いている患者の見出しに並ばない。HZ-006）。
- この口だけが読めなかったとき（403・失敗）は、PS の中身を止めず、見出しと窓の受付を診療日だけで出し、「受付の時刻・診療科・担当医を読み込めませんでした。」を添える（刷る中身は 8.1 の `preview` だけで決まる）。

## 18. 実装で決めたこと（#541。M3-12c）

受入テストの PR #1001 が「決まっていない・食い違う」と挙げた点と、実装で足した細部。

1. **監査の「補足」**：監査の行には補足の欄がない（`audit-integrity-chain.md` 12.2）。版の ID・第N回・区分・始末の結果・出さない理由は、対象の行から辿る（9.2 を直した。#910 のコードの R2・臨床安全の R3）。
2. **409 の項目名**：`version-not-latest` は `latestVersionNumber` だけ、`slip-not-current` は紙の状態 `slipStatus`（4.3 の符号）、`slip-waived` は `reason`・`recordedAt`・`recordedBy`、`slip-not-printable` は `blockers`（配列。1件は `code` と `lineNo`。処方ごとの理由は `lineNo` が null）、`correction-in-progress` は訂正の書き手 `author`。発行の送り直しで返す `correction-in-progress` にだけ、`issueNumber`・`issuedAt`・`issuedBy`（`slip-already-issued` と同じ名前）が加わり、発行は済んでいると分かる（7.1 の手順3）。どれも写し・薬名・補足を含まない。
3. **日をまたぐ一覧（8.3）**：応答は `items`、古くなった時刻は `outdatedAt`。一覧の単位の記録 `prescription.slip_attention_viewed` を残す（医療機関全体の患者が出るので、`open-corrections` の「残さない」理由が当たらない。セキュリティの P1）。件数だけの口 `attention/count` を分けた：見出しの件数のために一覧を定期に読むと、そのたびに閲覧の記録が積もり、無操作のロックもかからなくなるため。
4. **`outdatedBy`（8.1）**：`at`・`by`（`staffId`・`displayName`）・`kind`（`correction`・`cancellation`）。取消した処方は取消、そうでなければ、始末の済んでいない最も古い紙を古くした訂正の確定を返す。
5. **止める理由を2つ足した**（7.1 の5）：
   - `too-many-pages-for-slip`：長い行が多く、20枚（DB の `page_count` の上限）を超える処方。止めないと DB の CHECK に当たって 500 になる。
   - `text-not-printable`：補足・薬名・氏名などに、制御文字・書式の文字（文字の向きを変えるものを含む）がある処方。処方の保存は補足で NUL しか拒まないので入りうる。刷ると、紙の見え方が画面と違い、書き出しの取り込み（13節）も拒む写しになる。補足の改行・タブだけは、全角の空白1つに直して刷る。
6. **写しの長さの上限**（13節の「長さ」）：番号・符号の短い欄は100字、氏名・薬名・所在地・補足は200字、分量・用法及び用量は1000字、備考は3件まで・1件64字、全体は 256 KiB。発行の前の確かめと取り込みが同じ関数を使う。
7. **`remarks`** は、今は空の配列（備考に刷るのは再発行の文だけで、それは `reissue` に入る）。
8. **`waiverAcknowledged`** は、本文の真偽だけを見る。職員が医師に確かめたことは、サーバーでは確かめられない（画面で確かめさせる。#996）。出さないの記録がないときに真を送っても、何も変わらない。
9. **保険の状態 `patient-mismatch`**（8.1 の `insurance`）：選んだ版が受付の患者のものでないとき。`blockers` の `insurance-patient-mismatch` と組になる。
10. **`IPrescriptionSlipState`**（4.2）は2つの読みを持つ：`ReadAsync`（処方ごとの `PrescriptionSlipFlags`）と `AffectedAsync`（その訂正・取消で新しく古くなった紙があるか。応答の `printedSlipAffected`。4.3）。
11. **交付のトリガー**（5.6）の SQLSTATE は `ZR008`、書き出しの形の版は27（`tenant-export.md` 27節。はじめ版26で作ったが、#949 が先に版26を使ったので、その次）。

## 19. 実装で決めたこと（#996。M3-12d）

17節・17.18 に書いていなかった細部。画面の試験は `web/src/prescriptions/` の `prescriptionSlips.issue996.test.tsx`（受入テスト）と `slips.impl.test.tsx`。

1. **見本の null**：保険なしの受付では `preview.insurance` が、医療機関の情報が未登録の間は `preview.facility` が null で返る（6.8・8.1）。画面は欄を空にして見本を出す（17.2 の「作れた範囲で出す」）。発行の応答と控えに `facility` がないものは、紙にせず失敗にする。
2. **要約値に入れるもの**：見本の全体と、窓に出す2つの知らせ（`usePeriodElapsed`・`insuranceOutOfPeriod`）。再発行の区分は窓で選ぶまで決まらないので入れない。
3. **処方の選び方**：左の面の処方のまとまりの見出しを押す。選んだものは「選択中」の文字でも示す。
4. **受付1件だけが読めないとき**（17.18）：診療日だけで PS を出し、「受付の時刻・診療科・担当医を読み込めませんでした。」を添える。返った受付の患者・受付の ID が違うときは、処方箋の中身も出さない。
5. **開く理由を選ばずに閉じたとき**：PS に中身を出さず、理由を選んで読み直すよう案内する。選んだ理由は、開いた患者の理由としても持ち、二度聞かない。
6. **先に記録した職員が自分か**：画面のセッションに職員の ID がないので、読み直した一覧の表示名で見分ける。同じ表示名の職員が2人いると「あなたが先に記録しています」と出ることがある（記録そのものは正しい）。
7. **画面を離れた後に届いた発行の応答**：枠（`Workspace.tsx`）に「（別の患者を開いたため・処方箋の画面を離れたため）、発行の結果を画面に出しませんでした。…」を出し、職員が閉じるまで残す。結果が分からない（503）ときは、発行できたか確かめられなかったことを出す。どの患者の発行かは、開いている患者の画面に別の患者の識別情報を出さないために書かない。
8. **医療機関の情報**（17.10）は、左の列の設定の1画面にした。保存の前の確かめの窓は置かない（版として残り、直せば次の紙から変わる）。
9. **件数の届く前の置き場・紙の高さの配分**：PR #1082 のレビューで、17.7 の配分と 17.9 の置き場を決め直した（それぞれの節に理由を書いた）。
10. **開く理由**（9.2・17.6）：403 `access-reason-required` の扱いは、PS（8.1）・患者の処方箋の一覧（8.4）・PS から開く保険の選び直しの窓の3か所で同じにした。どれも理由の窓を出し、選んだ理由で読み直す。同時に求めたときは、窓を1つだけ出して同じ答えを使う。
