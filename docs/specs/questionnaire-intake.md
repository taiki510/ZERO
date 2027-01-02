# 問診の取り込みと確認：問診票の画像・項目の入力・確かめ・結び付けの取消（構造・データ・API）

- チケット：#546（M3-17、リスクA）。この設計メモは実装の前の設計で、チケットを閉じない
- ADR：ADR-0054（この設計メモで決めた、置き場所・画像の保存先・画像の確かめと隔離の時点・結び付けと確かめの持ち方）。従うもの：ADR-0002（境界と隔離）、ADR-0016（スキーマをまたぐ外部キーを張らない）、ADR-0023（同じトランザクション、ロックの順）、ADR-0028（医療機関の書き出し）、ADR-0045（外から来るファイルの読み方、隔離の時点の条件）、ADR-0012（監査は業務と同じトランザクション）、ADR-0014（行を持つ設定の一覧は使うモジュールの表に）
- 形の元：`docs/specs/lab-results-import.md`（以下「取り込みメモ」。外から来るファイルの受け方、結び付けと取消の持ち方）、`docs/specs/preinterview.md`（以下「予診メモ」。受付の前段の記録、設定の項目の表、照合）、`docs/specs/appointments.md`（Reception の中で患者の同一性を複合の外部キーで守る形）。書いていない共通の決まり（`tenant_id` と行単位のセキュリティ、`tenant_id` を先頭にした一意制約と外部キー、時刻は DB の `now()`、職員は `ICurrentUser.StaffId`、拒否の記録、409 は中身を返さない、CHECK は NULL の行を当てて確かめる）は `visit-flow.md` 5節・予診メモ 5節のとおり
- 要求：`docs/requirements/m3-m5-remaining-scope.md` の M3-17 と3節の共通の受入条件、REQ-102 の1〜6、NFR-036、CASE-04 の場面3・4（`representative-cases.md`。CASE-04-R3）
- この設計メモは約束（データの形、状態、取り違えの防ぎ方、外から来るファイルの扱い、失敗したときの扱い）に絞る。実装の細部（クラスの分け方、照会の書き方）は実装者が決める
- 画面と操作の流れは、画面設計担当（`ux-designer`）が17節に書いた（14節は、その前提になる事実）

## 1. 目的と利用場面

患者が待合で書いた紙の問診票を、医事職員が院内のスキャナ（か院内の端末のカメラ）で画像にし、その日の受付に添付する。医事職員か看護師が、決まった項目（主訴、症状が始まった時期、服用中の薬、アレルギーなど）と自由記述に書き写す。看護師（か医事職員）が、画像と書き写した内容を見比べて「確かめた」を残す。医師は診察の画面で、問診を「患者の申告」として、確定した記録と分けて読む。

- 誰が：医事職員（添付・書き写しの主な担い手）、看護師（確かめの主な担い手。書き写しもできる）、医師（読む。同じ操作もできる）、管理栄養士（読むだけ）、管理者（項目を設定する）。REQ-701 の表（`common.md` 29行、`PermissionTable` の `questionnaire.import`）のとおり。
- いつ：受付のとき（CASE-04 の場面3）から診察の前（場面4）まで。初診の患者で多い。急ぐ場面で、受付の窓口で患者の前で操作する。
- 危ないこと：
  - 問診（画像・入力）が別の患者の受付に結び付く（受付一覧で隣の行を選ぶ、2人分の問診票を取り違えてスキャンする）。害：別人のアレルギー・服薬の申告で処方を判断する、本人の申告を見落とす
  - 結び付けを取り消した後、前の患者の画面に別人の申告が残る。結び付け直した後に、前の確かめが引き継がれる
  - 束に混ざった別の患者の問診票を1枚だけ取り除いた後、その画像が前の患者の画面（履歴）に残り、本来の患者の受付へ移せない
  - 書き写していない（未入力の）アレルギー・服用中の薬を「なし」と読む
  - 診察を始めた後・記録を確定した後に添付・入力された問診を、医師が読まないまま処方・確定する
  - 確かめた後に入力・画像が変わったのに「確かめ済み」と読む
  - 「アレルギーなし」の申告を、アレルギーの記録（REQ-205）と取り違える。申告で記録が黙って変わる
  - 壊れた・細工したファイルで ZERO が止まる・記録が変わる。患者の情報が入った一時ファイルがサーバーに残る。配信した画像がブラウザで別の物（HTML など）として動く
  - 1つの受付に問診が2つあり、どちらが本人のものか分からない

範囲の外（作り直しなしに足せる形にする。16節）：Web 問診（患者の端末から送る。ADR-0054 の条件5に当たるので隔離を設計する）、問診を記録に引用する構造（ADR-0052 の出所の種類を足す後続のチケット）、画像の縮小した見本・文字の読み取り（条件4）、FHIR の QuestionnaireResponse・DocumentReference への変換、持参の結果票の値の取り込み（`representative-cases.md` 408行）。問診の項目の設定の画面は、初めは範囲の外としたが、17.19（画面QS）で作った。

## 2. 関連する要求と、満たす場所

| 要求 | 満たす場所 |
| --- | --- |
| REQ-102 の1（紙の問診票を画像として受付に添付） | 5.5 の画像の表、6.3 の添付、3.2・3.3 の保存先と確かめ |
| REQ-102 の2（決まった項目と自由記述。項目は医療機関ごとに設定） | 5.1 の項目の表、5.4 の入力の版と答え、7.1 |
| REQ-102 の3（「患者の申告」として確定した記録と別に表示。写した職員が分かる） | 7.2 の読みの応答（`provenance: "patient-reported"`）、14節。写した職員は 3.6 |
| REQ-102 の4（確かめた職員と日時） | 5.6 の確かめの表、6.5 |
| REQ-102 の5（アレルギー・服薬の記録は自動で変わらない） | 4.1（Patients を呼ばない）、6.4、QI-12 |
| REQ-102 の6（別の患者の受付への結び付けを取り消せる。事実と理由が残る） | 5.3 の結び付けと取消、6.7。画像の一部だけが別の患者のものだったときは、6.6 の「別の患者のもの」の取り除きと 6.10 の移し |
| 共通の【患者の照合】（添付・入力・付け替え） | 6.1、QI-01〜03 |
| NFR-036 の1〜4（取り込むファイルの安全確認） | 3.3、6.3、7.3、ADR-0054 の決定3 |
| 共通：医療機関の分離・認可・監査・書き出し・危険事象 | 8節、11節、13節 |
| CASE-04-R3（画像が受付に結び付き、確かめた看護師・日時が残る） | QI-20 |

## 3. 比べた案と選んだもの

### 3.1 問診を置くモジュール（ADR-0054 の決定1）

| 案 | 内容 | 良い点 | 悪い点 |
| --- | --- | --- | --- |
| A（採用） | Reception（スキーマ `reception`） | 結び付けの行から受付へ `(tenant_id, encounter_id, patient_id)` の複合の外部キーを張れ、**結び付けの患者と受付の患者が違う行を DB が拒む**。受付の取消（6.8）と「1つの受付に問診は1つ」（6.2）を、受付の行のロックの下でモジュールの中で確かめられる。権限の表が既に資源 `reception.questionnaire` を持つ。将来の Web 問診は予約に結び付くので、予約を持つ Reception と合う | Reception が大きくなり、画像のバイト列を持つ |
| B | Records（予診と同じ） | 記録の時系列・引用と近い | REQ-102 の3は問診を確定した記録と分けることを求める。職員が書く記録と患者の申告が同じモジュールに混ざる。受付との患者の一致はアプリの確かめだけになる |
| C | 新しいモジュール（Intake） | 責任が分かれる | 受付のロック・患者の照らし・受付の取消の口がモジュールをまたぎ、DB の守りがアプリの確かめに下がる（ADR-0016）。いま問診だけのためには見合わない（ADR-0002 の「必要になった時点で」） |

### 3.2 画像の保存先（ADR-0054 の決定2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| S1（採用） | 持ち主のモジュール（Reception）の追記だけの表に `bytea` で持つ | 採る。医療機関の分離（行単位のセキュリティ）・業務と同じトランザクション・バックアップと復元が今の仕組みのまま効く |
| S2 | 共通のファイルの保存のモジュール（スキーマ `files`）に持ち、持ち主は ID で指す | 採らない。患者の同一性を持つ表とスキーマが分かれ、DB で守れない。使い手が問診だけのうちは見合わない |
| S3 | ファイルシステム・オブジェクトの保存先に置き、DB には参照だけ | 採らない。分離・暗号化・バックアップと DB の一致・書き込みの途中で止まったときの孤立したファイル・取り消しのときの片付けを、新しく作ることになる |

決めた値（【推測】。今の時点で妥当と考える理由）：

| 項目 | 値 | 理由 |
| --- | --- | --- |
| 形式 | JPEG（ベースライン・順次表示のハフマン符号化。8ビット、色の成分1か3）、PNG（動画でないもの） | 院内のスキャナ・複合機・端末のカメラが出す形式で、どのブラウザも表示できる。PDF・HEIC・TIFF・GIF・WebP・BMP は受けない（PDF は中身の解析が重く、ADR-0054 の条件4に当たる。HEIC は端末のブラウザが JPEG にして渡すことが多い） |
| 1枚の大きさ | 5 MiB（5,242,880 バイト）まで | A4 を 200〜300 dpi で読んだ JPEG は 0.5〜3 MB、端末のカメラの写真は 2〜5 MB。カラーの PNG で 300 dpi は超えうるが、スキャナを JPEG かグレーにすれば収まる（画面の設計で、超えたときの文言で案内する） |
| 画素 | 1辺 10,000 画素まで、1枚 3,000 万画素まで | A4 を 400 dpi で読んで約 1,550 万画素、端末のカメラの多くは 1,200〜2,400 万画素。職員の端末のブラウザが復号するときの記憶（画素×4バイト）を 120 MB 程度に抑える |
| 1つの問診の画像 | 生きている画像（取り除いていないもの）10 枚まで | 問診票は1〜2枚、持参の結果票（CASE-04）を足しても数枚 |
| 上限の置き場 | コードの定数（`QuestionnaireImageLimits`）。診療ルールの値ではないので設定にしない | 設定にすると、医療機関ごとに受け取りの守りの強さが変わる。上げる必要が出たらコードの変更として扱う |

量の見込み：1日 10 件の新しい問診票 × 2 枚 × 1 MiB で、年に約 5 GiB。医療機関ごとの総量の上限は置かない（本番前に決める。16節の4）。

### 3.3 画像の確かめと隔離の時点（ADR-0054 の決定3。ADR-0002 の最後の項、ADR-0045 の決定2）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| V1 | 別のプロセス（DB の資格情報も外への出口も持たないコンテナ）で復号して描き直し、描き直した画像だけを本体に返す | 採らない（今は）。守りは最も強いが、画像の部品（ネイティブのコードか、商用の利用に許諾の要る部品）・別のコンテナ・受け渡しの形・監視が増える。V2 の部品の性質（下の「外の者が選んだバイト列に耐える性質」）で、隔離が守るものの大半を本体の中で守れる |
| V2（採用） | 本体で、依存のない部品 `src/Zero.ImageFiles/` で区画の構造だけを辿って確かめ、付帯の情報の区画を落とす。**復号も展開もしない** | 採る。資源は読む前に決まり、管理されたコードで区画の長さを辿るだけ（ADR-0045 の条件3に当たらない）。部品の口はバイト列 → 確かめた画像か拒否の理由で、後で V1 に移すとき口を変えない |
| V3 | 外の画像の部品（ImageSharp・SkiaSharp など）で本体の中で復号する | 採らない。ネイティブのコードの復号を隔離せずに本体に入れることになり、ADR-0002・ADR-0045 の条件1に反する |
| V4 | 先頭の数バイト（形式の印）だけを見る | 採らない。「画像として読めないファイルを拒む」を満たさず、画像の後ろに別のファイルをつないだもの（多重の形式のファイル）を通す |

**前提：バイト列は外の者が選べる。** 画像の種類に持参の書類（`brought_document`）があり、職員は患者のスマートフォン・USB メモリ・メールで受け取ったファイルをそのまま添付しうる。ADR-0005 は職員の端末の乗っ取りを脅威に挙げている。サーバーは、ファイルが院内のスキャナで作られたかを見分けられない。そのため、隔離しない根拠を「院内の機器が作るので、外の者がバイト列を選べない」に置かず、部品の性質（管理されたコードで、資源が入力の長さで読む前に決まり、どの入力でも決めた時間と記憶の中で答えを返す）に置く（ADR-0054 の根拠3。PR #900 のセキュリティのレビュー S2）。部品は本体のプロセスの中で動くので、部品が止まれば、そのプロセスで動くすべての医療機関の診療が止まる（ADR-0004）。

部品 `Zero.ImageFiles` の約束：

- 口：`ImageFileInspector.Inspect(ReadOnlySpan<byte> file, ImageLimits limits) → InspectedImage(format, width, height, orientation, sanitizedBytes) | ImageRejection(code)`。DB・医療機関・患者の情報を受け取らない。時計を読まない。
- 拒否の符号：`format-unsupported`（JPEG・PNG の印でない。PDF など）、`unreadable`（印は JPEG・PNG だが構造が壊れている・許さない形）、`dimensions-too-large`。大きさの上限は本体が読む前に確かめる（部品も入力の長さを確かめ直す）。
- JPEG で確かめること：先頭が SOI、区画（マーカーと長さ）を終わりまで辿れる、区画の長さが残りを超えない、SOF はちょうど1つで SOF0・SOF1・SOF2 のどれか（算術符号・可逆・階層は `unreadable`）、精度 8、成分 1 か 3、各辺 1 以上（高さ 0 と DNL は `unreadable`）、量子化表・ハフマン表が使う前に定義されている、SOS が1つ以上、符号化された部分を辿って EOI に着く、**EOI の後にバイトがない**、知らないマーカーがない。
- PNG で確かめること：先頭の8バイトの印、最初のチャンクが長さ 13 の IHDR、ビットの深さと色の種類の組が仕様の組、圧縮 0・フィルタ 0・インターレース 0 か 1、すべてのチャンクの CRC（部品が自分で表を持って計算する）、チャンクの種類が英字4つ、知らない必須のチャンク（先頭が大文字）がない、PLTE の有無が色の種類と合う、IDAT が連続して1つ以上、最後が長さ 0 の IEND で**その後にバイトがない**、`acTL`・`fcTL`・`fdAT`（動画）がない（`unreadable`。動く画像は、別のこまに別の内容を見せうる）。
- **展開しない**：PNG の IDAT（zlib）、iCCP・zTXt・iTXt を展開しない（.NET の `System.IO.Compression` は中でネイティブの zlib を使うので、使えば ADR-0045 の条件1に当たる）。JPEG の画素を復号しない。そのため、区画の構造は正しいが圧縮された画素が壊れている画像は通る。これは 6.3 の「添付の直後に職員が画像を見て確かめる」で見つけ、取り除く（6.6）。残る危険として 13節に書く。
- 付帯の情報を落とす（NFR-036 の2の無害化。復号なし）：JPEG は APP0（JFIF。部品が組み直した見本の画像のないもの）・APP14（Adobe。色の変換に効く）・DQT・DHT・DRI・SOF・SOS と符号化された部分・EOI だけを残し、APP1（EXIF・XMP）・APP2（ICC）・JFXX の APP0・ほかの APP・COM を落とす。EXIF の画像の向き（1〜8）だけは読み取り（EXIF の最初の IFD の 0x0112 だけを、下の性質の上限つきで辿る）、1 以外なら部品が自分で組んだ最小の APP1（向きの1項目だけ）を下の置き場に入れる（向きを落とすと、端末のカメラの縦の写真が横に出るため）。PNG は IHDR・PLTE・`tRNS`・IDAT・IEND と、長さが仕様で決まった付帯のチャンク（`pHYs`・`gAMA`・`cHRM`・`sRGB`）だけを残す。
- **外の者が選んだバイト列に耐える性質**（細工した入力でも本体を止めないため。.NET では、再帰の深さによるスタックの溢れは捕まえられず、記憶の枯渇と終わらない繰り返しは 9節の「想定外の例外を 422 にする」で受け止められない）：
  - 再帰を使わない（区画・チャンク・IFD の辿りはどれも1つの繰り返しで書く）。
  - 記憶の確保は入力の長さに比例する範囲まで（出力の写しは入力の長さ以下で、組み立てる APP0・APP1 の数十バイトを足すだけ）。ヘッダーで宣言された値（区画・チャンクの長さ、IFD の項目の数、画素の数）で配列を確保しない。宣言された長さは、残りのバイト数と比べてから使う。
  - どの繰り返しも、1回ごとに読む位置が必ず前へ進む（長さ 0・1 の区画でも、マーカー・長さの欄の分は進む）。そのため、入力の長さに比例した時間で終わる。
  - EXIF は最初の IFD（IFD0）だけを辿り、次の IFD への位置・ほかの IFD への位置（Exif・GPS の IFD）は辿らない（循環しない）。IFD の位置と、項目の数 × 12 バイトの範囲が APP1 の中にあること、項目の数が 256 以下であることを確かめる。EXIF がこれに反する（壊れている・細工されている）ときは、画像を拒まず、向きを 1 として APP1 ごと落とす（落とすので害がない。向きが失われるだけ）【推測：端末のカメラの EXIF が壊れていることは少なく、拒むより使い勝手がよい】。
  - 数の上限（`ImageLimits` の定数。【推測】）：JPEG の区画（符号化された部分を除くマーカーの数）1,000 まで、うち SOS（走査）64 まで（順次表示の JPEG の走査は普通 10 前後。走査を数万にした画像は職員の端末のブラウザも重くする）、DQT・DHT はそれぞれ 32 まで。PNG のチャンク 10,000 まで（5 MiB の画像を 8 KiB ずつの IDAT に分けても 640 個）。上限を超えたら `unreadable`。
- JPEG の APP0 と APP14 の扱い（小さな見本の画像を残さないため）：
  - APP0 は、元の APP0 をそのまま写さず、部品が最小の JFIF の APP0（版・密度の単位と値だけを元から写し、見本の画像の幅と高さを 0 にしたもの。長さ 16）を組み直して置く。元の JFIF の見本の画像（Xthumbnail・Ythumbnail が 0 でないもの）と、JFXX の拡張の APP0（JPEG・パレットの見本）は落とす。元に JFIF の APP0 がなければ APP0 を足さない。
  - APP14（Adobe）は長さが 14（"Adobe"・版・2つの印・色の変換の1バイト）のものだけを残す。ほかの長さの APP14 は `unreadable`。
  - 向きの APP1 の置き場：APP0 があればその直後、なければ SOI の直後（端末のカメラの JPEG は APP0 を持たず APP1（EXIF）だけのことが多い）。QI-06 はこの置き場で期待値を書く。
- PNG の `tRNS`：長さが色の種類で決まる（グレー 2、カラー 6、パレット 1〜PLTE の色の数）ので、長さを確かめて残す（落とすと、透明だった所が下の色で塗られ、文字が隠れうる）。長さが合わなければ `unreadable`。アルファを持つ色の種類（4・6）に `tRNS` があれば `unreadable`。
- 落とした後の出力にもう一度 `Inspect` を当てると、同じバイト列が返る（冪等）。書き出しの取り込み（11節）はこれで「既に確かめた画像か」を見る。
- 部品が使ってよい型は、取り込みメモ 3.2 の一覧（LR-13 の形）に `System.Buffers.Binary`（`BinaryPrimitives`）を名指しで足したものに限る。ネイティブのコードの呼び出しがないこと、`AllowUnsafeBlocks` が真でないことも同じ試験で確かめる（QI-14）。SHA-256 は部品でなく本体が計算する（`System.Security.Cryptography` を部品に許さない）。

本体の受け取り（7.3）の守り：

- 本文は `multipart` にせず、ファイルのバイト列そのもの（`Content-Type: image/jpeg`・`image/png`・`application/octet-stream`）で受け、識別子と符号はクエリで受ける（自由な文字は受けない。ログにクエリが出ても患者の情報が出ない）。`IFormFile`・`ReadFormAsync`・`EnableBuffering` を使わない（取り込みメモ 3.2 と同じ理由：既定で一時フォルダのファイルに書く）。
- `Content-Length` が上限を超えていれば本文を読む前に 413。`Content-Length` のない要求は、読む間に上限を1バイトでも超えたところで止めて 413。エンドポイントの上限は、読む側の上限（5 MiB）より 64 KiB 大きくする（同じ値にすると、分割の転送で枠組みの上限に先に当たり、理由の符号のない応答で切れる。PR #933 の動作確認 R1）。5 MiB の判定は読む側だけで行い、理由の符号つきの 413 を返す。位置の情報などを落として作り直した後の大きさが 5 MiB を超えたときも 413 にする（DB の CHECK に当たって 500 になるのを防ぐ。同セキュリティ R1）。
- 本文を読み終え、部品で確かめ、SHA-256 を計算するまでを、**DB のトランザクションとロックの前**に行う（遅い送信の間に受付の行をロックし続けない）。
- 宣言された `Content-Type` は形式の判定に使わない（判定は部品の中身の判定だけ）。許した3つ以外なら 415。

なぜ隔離の時点に当たらないか、当たる条件は何か：ADR-0054 の決定3と根拠のとおり。画像は職員の端末のブラウザが復号する。配信の見出し（7.3）で、ブラウザが画像を画像としてだけ扱うようにする。

### 3.4 結び付けと変更の持ち方（ADR-0054 の決定4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 問診は患者を持たない。結び付けを番号つきの追記だけの表に持ち、取消も追記だけの表。問診の変更（結び付け・取消・入力の版・画像の追加・取り除き）に通しの「変更の番号」を振る | 採る。誤った結び付けを取り消し、画像も入力もそのまま正しい受付に結び付け直せる（取り込みメモ 3.4 と同じ形）。確かめは変更の番号を指すので、確かめの後の変更と結び付け直しが形から分かる |
| B | 問診を受付（患者）に固定し、取消で問診ごと無効にし、正しい受付で新しく作り直す | 採らない。画像の撮り直しと入力のやり直しで写し間違いが増える。画像の中身は正しい患者のものなので、直すべきは結び付けだけ |
| C | 受付の行の列で問診を指し、UPDATE で付け替える | 採らない。前の結び付けが消えうる。受付の表は追記だけ |

### 3.5 確かめの持ち方（REQ-102 の4）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A（採用） | 確かめの行に、確かめたときの結び付けと「ここまでの変更」の番号を持つ。今の変更の番号と同じなら「確かめ済み」、小さければ「確かめた後に変わった」 | 採る。何を確かめたかが行だけで決まる。要求に `expectedChangeNumber` を持たせ、画面が見た状態と違えば 409 にするので、職員が見ていない変更を確かめたことにならない |
| B | 確かめの行に入力の版の番号だけを持つ | 採らない。確かめの後に画像を足した・取り除いた・結び付け直したことが分からない |
| C | 確かめを状態の列（確かめ済みの印）で持つ | 採らない。誰がいつ、どの内容を確かめたかが残らない |

### 3.6 「患者の申告」と確定した記録の分け方（REQ-102 の3・5）

- 問診は Reception の表にだけあり、Records の記録・Patients のアレルギー・服薬の台帳（ADR-0032）と別の表・別の API で返す。読みの応答に `provenance: "patient-reported"` を持たせ、画面が「患者の申告」と出す根拠にする（14節）。
- 問診のどの操作も Patients の書き込みの口を呼ばない（QI-12 が、問診の操作の前後でアレルギー・服薬の台帳が変わらないことと、Reception の問診の手順から Patients の書き込みの口への参照がないことを確かめる）。
- 標準の項目のうち「服用中の薬」「アレルギー」は、あり・なし・分からないで答える項目にする（5.1）。読みの応答は項目の標準の種類を返し、画面は「申告：あり」と「記録」を分けて出す（14節）。申告と記録を突き合わせた判定（「記録と違う」の印）は作らない。
- 写した職員（REQ-102 の3の後半）：このチケットでは、医師が問診を読んで記録に書けば、記録の書き手と版（ADR-0024）がその職員を示す。問診の項目を記録に構造として引用する（出所の参照つき）のは、ADR-0052 の出所の種類に「問診の答え」を足す後続のチケットで行う（16節の1）。

## 4. モジュールと責任

### 4.1 Reception に足すもの

- 問診の項目の一覧（医療機関ごと）と、その変更の履歴。
- 問診・変更の番号・結び付けと取消・入力の版と答え・画像と取り除き・確かめ。照合（6.1）。
- 画像の受け取りと配信（7.3）。確かめは `Zero.ImageFiles` を呼ぶ。
- 受付の取消（`EncounterCancellation`）で、生きている問診の有無を確かめる（6.8）。
- 書き出し・取り込み（11節）。
- 受付の状態は変えない（問診の添付・入力・確かめは受付の遷移を起こさない。予診済みの遷移は予診だけ）。

Patients・Records は変えない。Reception は Patients の書き込みの口を問診の手順から呼ばない。

### 4.2 新しいプロジェクト `src/Zero.ImageFiles/`

3.3 の部品。Reception だけが参照する。ADR-0045 の `Zero.LabResultFiles` と同じ守り（参照なし、許す型の一覧）。

### 4.3 型（Reception の中。公開の口は足さない）

| 型 | 中身 | 守ること |
| --- | --- | --- |
| `QuestionnaireId`・`QuestionnaireImageId`・`QuestionnaireItemId`・`QuestionnaireLinkId` | `IGuidIdentifier`。空の GUID を拒む | 素の `Guid` で受け渡さない |
| `QuestionnaireChangeNumber` | 1 以上の整数 | 入力の版の番号・結び付けの番号と取り違えない（別の型） |
| `QuestionnaireImageFormat` | 列挙：`Jpeg`（`image/jpeg`）、`Png`（`image/png`） | DB の文字との変換は1か所。知らない値は読めない |
| `QuestionnaireImageKind` | 列挙：`Questionnaire`（`questionnaire`。問診票）、`BroughtDocument`（`brought_document`。持参の書類。CASE-04 の結果票） | 自由な文字の見出しを持たない（ログ・クエリに患者の情報を入れない） |
| `QuestionnaireItemKind` | 列挙：`Text`（`text`）、`Presence`（`presence`。あり・なし・分からない＋詳細） | 作った後に変えない |
| `QuestionnaireStandardItem` | 列挙：`ChiefComplaint`・`Onset`・`CurrentMedications`・`Allergies` | 種類ごとに `QuestionnaireItemKind` が1つに決まる（5.1） |
| `ReportedPresence` | 列挙：`Yes`・`No`・`Unknown` | 「未入力」（答えの行がない）と「分からない」を分ける |
| `QuestionnaireImageRemovalReason` | 列挙：`WrongPatient`（`wrong_patient`。別の患者のもの）、`Unreadable`（`unreadable`。読めない）、`Duplicate`（`duplicate`。同じものを2回添付した）、`Other`（`other`） | `WrongPatient` だけが、中身を返さない・移せる（6.6・6.10）。知らない値は読めない |
| `MisfiledImageDisposition` | 列挙：`AwaitingTransfer`（`awaiting_transfer`。移す先を待つ）、`SetAside`（`set_aside`。置いておく） | `WrongPatient` の取り除きにだけ持つ |
| `QuestionnaireChangeTiming` | 列挙：`None`（`none`）、`AfterExaminationStarted`（`after-examination-started`）、`AfterExaminationFinished`（`after-examination-finished`） | 読みの応答で、診察を始めた後・診察終了の後に問診が変わったかを示す（6.9） |

他のモジュールが問診を読む必要が出たとき（引用、FHIR、時系列）に、そのチケットで患者IDとの組でしか引けない公開の読みを足す。

## 5. データモデル

すべての表は `tenant_id` を持ち、行単位のセキュリティと照会の共通フィルタで医療機関を分ける（ADR-0015）。CHECK は NULL の行を当てて拒まれることを試験で確かめる。

### 5.0 表の一覧と権限

| 表 | 性格（`db-roles.md` 2節） | `zero_app` の権限 |
| --- | --- | --- |
| `reception.questionnaire_item` | その他（医療機関の設定の一覧） | SELECT、INSERT、UPDATE |
| `reception.questionnaire_item_change` | 確定版・保存期間あり（予診メモ 5.1 の実装の注のとおり） | SELECT、INSERT |
| `reception.questionnaire` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_change` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_state` | その他（今の変更の番号。ロックの対象） | SELECT、INSERT、UPDATE |
| `reception.questionnaire_link` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_unlink` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_entry_version` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_answer` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_image` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_image_content` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_image_removal` | 確定版・保存期間あり | SELECT、INSERT |
| `reception.questionnaire_confirmation` | 確定版・保存期間あり | SELECT、INSERT |

性格 `finalized` の表を足すので、関門のファイル（`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`）の変更と `gate-change-approved` が要る。追記だけの表を起動時の確かめ（`DatabaseRoleGuard.AppendOnlyTables`。今は Audit・Records・Orders・BillingLink の一覧だけを読む）に載せるため、`ReceptionModule.AppendOnlyTables` を新しく作り、`DatabaseRoleGuard` の一覧に足す。既にある受付の2つの表（`encounter`・`encounter_status_change`）も起動時の一覧に入っていない（移行の中の private な配列だけ。main に前からある抜け）ので、同じ実装の PR で載せるかを決める（PR #900 のコードのレビュー R3）。DELETE はどの表にも与えない。

移行ファイルは Reception の1つ（`<日時>_QuestionnaireIntake`）。2026-12-17 の時点で開いている PR のうち、#534（PR #874）・#539（PR #887）が足す移行は Orders だけで、Reception の移行を足す開いた PR はない。ただし #539 は Reception のコード（`ReceptionModule.cs`・`ReceptionTypes.cs`・`ReceptionEndpoints.cs`）、両方が `PortableFiles.cs`・`DatabasePrivilegeRules.cs`・`AuditTypes.cs`・`tenant-export.md` と書き出しの形の版に触るので、後から入る方が main を取り込んで合わせる（版の番号は実装の時点の main の次）。

### 5.1 問診の項目 `reception.questionnaire_item`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`QuestionnaireItemId`） |
| `tenant_id` | `uuid` | 非NULL |
| `code` | `text` | 非NULL、`CHECK (code ~ '^[a-z0-9_]{1,40}$')`、`UNIQUE (tenant_id, code)` |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('text','presence'))` |
| `standard_kind` | `text` | NULL か、`CHECK (standard_kind IN ('chief_complaint','onset','current_medications','allergies'))` |
| `name` | `text` | 非NULL、1〜40文字、制御文字なし |
| `display_order` | `integer` | 非NULL |
| `active` | `boolean` | 非NULL、既定 true |
| `revision` | `integer` | 非NULL、既定 1 |

- 標準の種類と答えの形の組：`CHECK (standard_kind IS NULL OR (standard_kind IN ('chief_complaint','onset') AND kind = 'text') OR (standard_kind IN ('current_medications','allergies') AND kind = 'presence'))`。既定の名前は「主訴」「症状が始まった時期」「服用中の薬」「アレルギー」。
- 使っている同じ標準の種類は1つ：`CREATE UNIQUE INDEX … (tenant_id, standard_kind) WHERE active AND standard_kind IS NOT NULL`。
- `UNIQUE (tenant_id, id, kind)`（答えの行の複合の外部キーの参照先）。
- 書き換えさせない列：`tenant_id`・`id`・`code`・`kind`・`standard_kind`（所有者の `BEFORE UPDATE` のトリガー）。答えの形を変えるときは新しい項目を作り、古い項目を `active = false` にする（予診メモ 5.2 と同じ）。
- 架空の医療機関には `--seed-dev-data` が4つの標準の項目を入れる。本物の医療機関では管理者が 7.1 の「標準の項目を足す」で入れる。項目がない医療機関でも、画像と自由記述だけで問診を残せる。項目の一覧は診療ルールの値ではない（判定に使わない）。

`reception.questionnaire_item_change`：予診メモ 5.2 の `measurement_item_change` と同じ形（`kind`、変えた後の `name`・`display_order`・`active`・`revision` の写し、`changed_at`、`changed_by`）。

### 5.2 問診 `reception.questionnaire`・状態 `questionnaire_state`・変更 `questionnaire_change`

`reception.questionnaire`（問診1件の同一性。患者を持たない）：`id`（主キー）、`tenant_id`、`created_by`、`created_at`（`now()`）、`create_request_id`（`UNIQUE (tenant_id, created_by, create_request_id)`）。

`reception.questionnaire_change`（変更の番号。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`questionnaire_id` | `uuid` | 非NULL、`FOREIGN KEY → questionnaire` |
| `change_number` | `integer` | 非NULL、`CHECK (change_number >= 1)`。主キー `(tenant_id, questionnaire_id, change_number)` |
| `previous_change_number` | `integer` | `FOREIGN KEY (tenant_id, questionnaire_id, previous_change_number) REFERENCES questionnaire_change (tenant_id, questionnaire_id, change_number)`。`CHECK ((change_number = 1 AND previous_change_number IS NULL) OR (change_number > 1 AND previous_change_number IS NOT NULL AND previous_change_number = change_number - 1))`（番号の飛びと枝分かれを DB で拒む） |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('linked','unlinked','entry_saved','image_attached','image_removed'))`、`CHECK (change_number <> 1 OR kind = 'linked')`（最初の変更は結び付け） |
| `changed_by` | `uuid` | 非NULL |
| `changed_at` | `timestamptz` | 非NULL。アプリが、受付の行と問診の状態の行をロックした**後**の `clock_timestamp()` を入れる（`now()`＝トランザクションを始めた時刻ではない。16節の12 の (a)。実装の PR #933 で決めた） |

- `changed_at` を、ロックの後の時刻にする理由：診察の開始・記録の確定（受付の状態の遷移）も受付の行をロックしてから書くので、ロックを取った後の時刻は、先にコミットした遷移の `changed_at` より必ず後になる。`now()` だと、ロックを待つ前に始まった問診の書き込みの時刻が、待つ間にコミットした遷移より前になり、診察の後の変更が `none` と判定される（危ない側の誤り。5.7 の「診察との前後」。lessons の #926 と同じ形）。
- `UNIQUE (tenant_id, questionnaire_id, change_number, kind)`：変更の中身の行（結び付け・取消・入力の版・画像・取り除き）が、自分の種類の変更の番号だけを指すための参照先。中身の行は `change_kind` の列を種類の定数の CHECK で固定し、`(tenant_id, questionnaire_id, change_number, change_kind)` の外部キーでこの行を指す。1つの変更の番号を2つの中身の行が指さないことは、中身の表ごとの `UNIQUE (tenant_id, questionnaire_id, change_number)` と、種類が1つに決まることで守る。

`reception.questionnaire_state`（1問診1行）：`tenant_id`・`questionnaire_id`（主キー、`FOREIGN KEY → questionnaire`）、`last_change_number`（`FOREIGN KEY (tenant_id, questionnaire_id, last_change_number) → questionnaire_change`）。所有者のトリガーで、`last_change_number` を `OLD + 1` にする UPDATE だけを許す。書き込みの手順はこの行を `FOR UPDATE` でロックする（`questionnaire` の表は INSERT だけなので、ロックの対象はこの行）。今の変更の番号はこの行で決まる。

### 5.3 結び付けと取消 `reception.questionnaire_link`・`questionnaire_unlink`

`reception.questionnaire_link`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`QuestionnaireLinkId`） |
| `tenant_id`・`questionnaire_id` | `uuid` | 非NULL |
| `link_number` | `integer` | 非NULL、`CHECK (link_number >= 1)`、`UNIQUE (tenant_id, questionnaire_id, link_number)` |
| `change_number`・`change_kind` | | `change_kind = 'linked'` の CHECK、`FOREIGN KEY (tenant_id, questionnaire_id, change_number, change_kind) → questionnaire_change`、`UNIQUE (tenant_id, questionnaire_id, change_number)` |
| `encounter_id`・`patient_id` | `uuid` | 非NULL、**`FOREIGN KEY (tenant_id, encounter_id, patient_id) REFERENCES reception.encounter (tenant_id, id, patient_id)`**（結び付けの患者が受付の患者と違う行を DB が拒む。参照先の一意制約は予約の結び付け（ADR-0031）で既にある） |
| `linked_by` | `uuid` | 非NULL |
| `linked_at` | `timestamptz` | 非NULL、`now()` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, linked_by, request_id)` |

- `UNIQUE (tenant_id, id, questionnaire_id, encounter_id, patient_id)`（取消・確かめの行から組で指すため）。
- 番号の続き方（所有者のトリガー。取り込みメモ 5.4 と同じ形）：`link_number = 1` は、その問診に結び付けの行がないときだけ。`link_number = N > 1` は、`N - 1` の結び付けがあり、その取消の行があるときだけ。今の結び付け＝取消のない結び付け（あれば1つ）。
- 生きている問診（取消のない結び付けがある問診）が1つの受付に2つにならないことは、受付の行のロックの下でアプリが確かめる（6.2・6.7。表をまたぐので DB の一意制約にできない。QI-09 で同時の2件を確かめる）。

`reception.questionnaire_unlink`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`link_id`・`questionnaire_id`・`encounter_id`・`patient_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, link_id, questionnaire_id, encounter_id, patient_id) → questionnaire_link`、`UNIQUE (tenant_id, link_id)`（取消は1回） |
| `change_number`・`change_kind` | | `change_kind = 'unlinked'`、変更の行への外部キー（5.2）。所有者のトリガーで、`change_number` が結び付けの `change_number` より大きいことを確かめる |
| `reason` | `text` | 非NULL、1〜200文字、空白だけでない、制御文字なし（改行も許さない。API の境界と取り込みで確かめる） |
| `disposition` | `text` | 非NULL、`CHECK (disposition IN ('awaiting_relink','set_aside'))`（結び付け直しを待つ／置いておく。置いておくものは「結び付いていない問診」の一覧の既定の表示から外れる。後から結び付け直せる） |
| `unlinked_by` | `uuid` | 非NULL |
| `unlinked_at` | `timestamptz` | 非NULL、`now()` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, unlinked_by, request_id)` |

### 5.4 入力の版 `reception.questionnaire_entry_version`・答え `questionnaire_answer`

`reception.questionnaire_entry_version`（書き写した内容。問診ごとに追記だけ。版の列は枝分かれしない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`questionnaire_id` | `uuid` | 非NULL |
| `version_number`・`previous_version_number` | `integer` | 予診メモ 5.3 の版と同じ CHECK と外部キー（ただし確かめの前の直しには理由を求めない。6.4・16節の9の1） |
| `change_number`・`change_kind` | | `change_kind = 'entry_saved'`、変更の行への外部キー |
| `free_text` | `text` | NULL か 1〜4000文字（改行は可、ほかの制御文字なし） |
| `correction_reason` | `text` | NULL か 1〜200文字（改行・制御文字なし）。直した理由。**今の結び付けに確かめの行がある問診への入力では必須**（なければ 400 `correction-reason-required`）。「確かめがあるときは非NULL」は表をまたぐので CHECK で書けず、アプリが受付と問診の状態の行をロックした下で確かめる（6.4 の5）。確かめの前の直しでも、送られれば残す（任意）。実装の PR #933 で足した（16節の9の1） |
| `entered_by` | `uuid` | 非NULL |
| `entered_at` | `timestamptz` | 非NULL、`now()` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, entered_by, request_id)` |

- 版は患者を持たない（患者は今の結び付けで決まる）。今の入力＝最大の `version_number`。版ごとに全部の答えを持つ（前の版から差分で読まない）。
- 自由記述も答えもない版は、アプリが 400 `questionnaire-entry-empty` で拒む（表をまたぐ）。

`reception.questionnaire_answer`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`entry_version_id` | `uuid` | 非NULL、`FOREIGN KEY → questionnaire_entry_version`、`UNIQUE (tenant_id, entry_version_id, item_id)` |
| `item_id`・`item_kind` | | 非NULL、`FOREIGN KEY (tenant_id, item_id, item_kind) REFERENCES questionnaire_item (tenant_id, id, kind)`（項目の答えの形でない答えを DB が拒む） |
| `item_name` | `text` | 非NULL、1〜40文字（書き写したときの項目の名前の写し。後で名前を変えても過去の問診の意味が変わらない） |
| `presence` | `text` | NULL か `CHECK (presence IN ('yes','no','unknown'))` |
| `text` | `text` | NULL か 1〜1000文字（改行は可、ほかの制御文字なし） |

- 形の CHECK：`(item_kind = 'text' AND presence IS NULL AND text IS NOT NULL) OR (item_kind = 'presence' AND presence IS NOT NULL)`（`presence` の項目の `text` は詳細で任意）。`item_kind` は非NULL なので、どちらの項も NULL で素通りしない（`presence` を NULL にした `presence` の行・`text` を NULL にした `text` の行を当てて拒まれることを QI-05 で確かめる）。
- 答えの行がない項目は「未入力」（書き写していない、か、患者が書いていない）。`unknown` は患者が「分からない」と書いたもの。

### 5.5 画像 `reception.questionnaire_image`・`questionnaire_image_content`・`questionnaire_image_removal`

`reception.questionnaire_image`（画像の付帯の項目。バイト列は別の表）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`QuestionnaireImageId`） |
| `tenant_id`・`questionnaire_id` | `uuid` | 非NULL |
| `change_number`・`change_kind` | | `change_kind = 'image_attached'`、変更の行への外部キー、`UNIQUE (tenant_id, questionnaire_id, change_number)`（並びは変更の番号の順） |
| `kind` | `text` | 非NULL、`CHECK (kind IN ('questionnaire','brought_document'))` |
| `media_type` | `text` | 非NULL、`CHECK (media_type IN ('image/jpeg','image/png'))` |
| `byte_size` | `integer` | 非NULL、`CHECK (byte_size BETWEEN 1 AND 5242880)` |
| `width`・`height` | `integer` | 非NULL、`CHECK (width BETWEEN 1 AND 10000 AND height BETWEEN 1 AND 10000 AND width::bigint * height <= 30000000)` |
| `orientation` | `smallint` | 非NULL、`CHECK (orientation BETWEEN 1 AND 8)`（JPEG の向き。PNG は 1） |
| `sha256` | `bytea` | 非NULL、`CHECK (octet_length(sha256) = 32)`（保存したバイト列の SHA-256） |
| `original_sha256` | `bytea` | 非NULL、`CHECK (octet_length(original_sha256) = 32)`（受け取ったバイト列の SHA-256。二重送信の照らしに使う。移した画像（6.10）では移した元の画像の値の写し） |
| `transferred_from_image_id`・`transferred_from_reason` | `uuid`・`text` | どちらも NULL（ファイルから添付した画像）か、どちらも非NULL（6.10 で移した画像）。`CHECK (transferred_from_reason IS NULL OR transferred_from_reason = 'wrong_patient')`、`CHECK ((transferred_from_image_id IS NULL) = (transferred_from_reason IS NULL))`。`FOREIGN KEY (tenant_id, transferred_from_image_id, transferred_from_reason, sha256) REFERENCES questionnaire_image_removal (tenant_id, image_id, reason_kind, image_sha256)`（「別の患者のもの」として取り除いた画像からだけ、同じバイト列のまま移せる。NULL の行は外部キーの照らしを受けないので、上の2つの CHECK で組を縛る）。`CREATE UNIQUE INDEX … (tenant_id, transferred_from_image_id) WHERE transferred_from_image_id IS NOT NULL`（1枚の取り除いた画像を移すのは1回） |
| `attached_by` | `uuid` | 非NULL |
| `attached_at` | `timestamptz` | 非NULL、`now()` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, attached_by, request_id)` |

- `UNIQUE (tenant_id, id, questionnaire_id, sha256)`（取り除きの行の参照先）、`UNIQUE (tenant_id, id, byte_size, sha256)`（中身の行の参照先）。
- 中身の行が必ずあること：`FOREIGN KEY (tenant_id, id) REFERENCES questionnaire_image_content (tenant_id, image_id) DEFERRABLE INITIALLY DEFERRED`（同じトランザクションの終わりに確かめる）。

`reception.questionnaire_image_content`：`tenant_id`・`image_id`（主キー `(tenant_id, image_id)`）、`byte_size`、`sha256`、`content`（`bytea`、非NULL）。

- `FOREIGN KEY (tenant_id, image_id, byte_size, sha256) REFERENCES questionnaire_image (tenant_id, id, byte_size, sha256)`。
- `CHECK (octet_length(content) = byte_size)`、`CHECK (sha256(content) = sha256)`（PostgreSQL 11 以降の `sha256(bytea)`。バイト列と付帯の項目の食い違いを DB が拒む）。
- `ALTER TABLE … ALTER COLUMN content SET STORAGE EXTERNAL`（JPEG・PNG は既に圧縮されているので、TOAST の圧縮を試みない）。
- 付帯の項目の一覧・問診の読みでは、この表を読まない（画像の配信 7.3 だけが読む）。

`reception.questionnaire_image_removal`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`image_id`・`questionnaire_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, image_id)`（取り除きは1回） |
| `image_sha256` | `bytea` | 非NULL。`FOREIGN KEY (tenant_id, image_id, questionnaire_id, image_sha256) REFERENCES questionnaire_image (tenant_id, id, questionnaire_id, sha256)`（画像の行の写し。移した画像（6.10）が同じバイト列であることを外部キーで縛るため） |
| `change_number`・`change_kind` | | `change_kind = 'image_removed'`、変更の行への外部キー（5.2） |
| `reason_kind` | `text` | 非NULL、`CHECK (reason_kind IN ('wrong_patient','unreadable','duplicate','other'))` |
| `reason` | `text` | NULL か 1〜200文字・空白だけでない・制御文字なし（改行も許さない。API の境界と取り込みで確かめる）。`CHECK (reason_kind <> 'other' OR reason IS NOT NULL)`（「その他」だけ文が要る。ほかは種類が理由で、文は補足） |
| `disposition` | `text` | `CHECK ((reason_kind = 'wrong_patient' AND disposition IN ('awaiting_transfer','set_aside')) OR (reason_kind <> 'wrong_patient' AND disposition IS NULL))`（「別の患者のもの」だけが、移す先を待つ／置いておくを持つ。置いておくものは 7.6 の一覧の既定の表示から外れる。後からでも移せる） |
| `removed_by` | `uuid` | 非NULL |
| `removed_at` | `timestamptz` | 非NULL、`now()` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, removed_by, request_id)` |

- 取り除きの表に `UNIQUE (tenant_id, image_id, reason_kind, image_sha256)` を置く（移した画像の外部キーの参照先）。
- `reason_kind` が NULL・`disposition` が NULL の `wrong_patient`・`disposition` のある `unreadable`・文のない `other` の行を当てて、拒まれることを QI-05 で確かめる（OR の片方が NULL で素通りしないか。lessons の CHECK と NULL）。
- 取り除いても画像の行と中身の行は残る。取り除きを戻す操作は作らない（`unreadable`・`duplicate`・`other` で誤って取り除いたときは、同じファイルをもう一度添付する。`wrong_patient` で誤って取り除いたときは、6.10 で同じ受付の問診へ移し直せる）。
- **`wrong_patient` で取り除いた画像の中身は、その画像を持つ問診の側（7.3 の配信、履歴）から返さない**（6.9）。結び付けの取消（6.7 の4）で前の患者に中身を残さないのと同じ考えを、画像1枚の単位に当てる。中身は、患者を持たない 7.6 の口からだけ読み、正しい受付の問診へ移す（6.10）。

### 5.6 確かめ `reception.questionnaire_confirmation`

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`questionnaire_id`・`link_id`・`encounter_id`・`patient_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, link_id, questionnaire_id, encounter_id, patient_id) → questionnaire_link` |
| `confirmed_through_change_number` | `integer` | 非NULL、`FOREIGN KEY (tenant_id, questionnaire_id, confirmed_through_change_number) → questionnaire_change` |
| `confirmed_profession` | `text` | 非NULL、`CHECK (confirmed_profession IN ('nurse','clerk','physician'))` |
| `confirmed_by` | `uuid` | 非NULL |
| `confirmed_at` | `timestamptz` | 非NULL、`now()` |
| `request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, confirmed_by, request_id)` |

- 所有者のトリガー：結び付けに取消の行がないこと、`confirmed_through_change_number` が結び付けの `change_number` 以上であること。
- 確かめ自体は変更の番号を進めない（確かめで確かめが古くならない）。同じ番号を何人が確かめてもよい（行が増えるだけ）。
- `confirmed_profession` は、操作を許した職種で決める：看護師の職種を持てば `nurse`、なければ医事職員なら `clerk`、なければ `physician`（REQ-102 の4が看護師を先に書いているため。予診メモ 5.3 の兼務の決め方と同じ考え）。

### 5.7 今の状態の読み方（DB に持たず、照会で決める）

| 読み | 決め方 |
| --- | --- |
| 今の結び付け | 取消の行のない結び付け（0か1） |
| 今の入力 | 最大の `version_number` の版と、その答え |
| 今の画像 | 取り除きの行のない画像。変更の番号の順 |
| 中身を返さない画像 | 取り除きの行の `reason_kind = 'wrong_patient'` の画像（今の結び付けがどの患者でも、結び付け直した後でも） |
| 移す先を待つ画像（7.6） | `wrong_patient` で取り除き、その画像を `transferred_from_image_id` に持つ画像の行がないもの |
| 未入力の標準の項目 | `allergies`・`current_medications`・`chief_complaint`・`onset` のうち、今の入力の版に、その標準の種類の項目への答えの行がないもの（入力の版がなければ4つとも）。医療機関に有効な項目がない種類も含める |
| 診察との前後 | 今の結び付けの受付の状態の遷移の表 `encounter_status_change`（`visit-flow.md` 5節。同じ Reception の表）で、最初に `to_status = 'in_examination'` になった行と、最初に `to_status = 'examination_finished'` になった行（記録の確定。診察を始めずに確定した受付では開始の行がない）の `changed_at` を読み、今の結び付けの後の変更（`linked`・`entry_saved`・`image_attached`・`image_removed`）のうち最後の `changed_at` と比べる。終了の後なら `after-examination-finished`、開始の後なら `after-examination-started`、ほかは `none`。問診の変更の `changed_at` は、受付の行をロックした後の `clock_timestamp()`（5.2）なので、同じ受付の遷移より先にコミットした遷移は必ずその前になる（同時に書いても「診察の後」を `none` と誤らない。逆の順の誤り（診察の前の変更を「後」と出す）は安全な側。16節の12） |
| 確かめの状態 | 今の結び付けの確かめのうち、`confirmed_through_change_number` が最大の行（**今の確かめ**。同じ番号の行が2つ以上あれば `confirmed_at` が最後の行、同じ時刻なら `id` の大きい行。PR #904 で足した）。それが `questionnaire_state.last_change_number` と同じなら `confirmed`、小さければ `changed-after-confirmation`、行がなければ `unconfirmed` |
| 前の確かめ | 今の結び付けの確かめのうち、`confirmed_through_change_number` が今の確かめの番号**より小さい**ものの最大の行（同じ番号の行は前の確かめにしない。同じ番号を後から別の職員が確かめても、比べる範囲が空にならないため）。なければ「前の確かめなし」 |
| 確かめた時点の入力の版（`confirmedEntryVersionNumber`） | 今の確かめの `confirmed_through_change_number` 以下の `entry_saved` の変更を指す入力の版のうち、最大の `version_number`（結び付け直しで入力は引き継がれる（6.7）ので、前の結び付けの間の版も含める。「今の入力」と同じ数え方を、確かめた番号で切ったもの）。なければ null（画像だけを確かめた） |
| 確かめた範囲の変更 | 変更の番号が「前の確かめの `confirmed_through_change_number`（前の確かめがなければ今の結び付けの `change_number`）」より大きく、今の確かめの `confirmed_through_change_number` 以下の変更 |
| 表示用の変更の種類（履歴・`lastChangeKind`） | DB の `questionnaire_change.kind`（5.2 の5つ）から導く。DB の種類は足さない。`image_attached` の変更のうち、その変更の番号の画像の行に `transferred_from_image_id` があるものを `image_transferred`（画像を移した。6.10 の6）、ないものを `image_attached` とする。ほかは DB の種類のまま。確かめ（5.6）は変更の番号を持たないので、変更の種類にせず、履歴では変更と別の並び（`confirmations`）で返す（7.2） |

## 6. 手順

すべて1つの作業の単位のトランザクション。ロックの順は「受付の行（Reception の中の受付のロック）→ 問診の状態の行 → 監査の連鎖（コミットの直前）」（ADR-0023 の決定5）。冪等キーの確かめは受付のロックの後（`visit-flow.md` 6.0）。

受付をパスに持つ操作（作成・結び付け直し）は、パスの受付の行から取る。

### 6.0 問診をパスに持つ書き込みの共通の手順

添付・入力・確かめ・取り除き・取消・画像の移しは、次の順で進める（以下「6.0 の手順」。`visit-flow.md` 6.0 とは別）。

1. 権限と本文（クエリ）の書式を確かめる。
2. **本文（クエリ）の `encounterId` の受付の行をロックする**（ロックの前に読んだ結び付けの受付ではない。ロックを待つ間に取消と別の受付への結び付け直しがコミットされても、ロックした受付と照らす受付が食い違わないため）。その受付が見えない（ない・別の医療機関）ときは、照合の食い違いと同じ 409 `questionnaire-context-mismatch`。
3. 問診の状態の行をロックする。問診が見えなければ 404。
4. ロックの下で、冪等キーと結び付けを読む。照合（6.1）・冪等キー・状態の確かめの順は操作ごとに決める（取消だけは冪等キーを照合より先にする。6.7）。
5. 照合が通れば、ロックした受付は今の結び付けの受付と同じ。そのため、書き込みが通るときは必ず今の結び付けの受付の行をロックしており、同じ受付の問診の書き込み・受付の取消は1件ずつ進む。

### 6.1 照合（共通の【患者の照合】、REQ-204 の4）

- 受付をパスに持つ操作（作成・受付ごとの読み・結び付け）は、受付の患者を正とし、本文（読みはクエリ）の `patientId` と違えば 409 `questionnaire-context-mismatch`。
- 問診をパスに持つ操作（添付・入力・確かめ・取り除き・取消・画像の移し・画像の読み・履歴の読み）は、本文（クエリ）の `patientId`・`encounterId` を、**今の結び付け**の患者・受付と照らし、違えば同じ 409。今の結び付けがなければ 409 `questionnaire-unlinked`（結び付いていない問診は 7.5 の口だけで読み、結び付け直しだけができる）。ただし取消の送り直し（同じ職員・同じ `requestId` の取消の行が既にある）は、照合より先に冪等キーで答える（6.7。今の結び付けがなくても 200）。
- 拒んだときは何も書かず、拒否の記録を残す（取り違えの未遂。読みの照合も同じ）。書き込みの照合は、6.0 の手順で受付と状態の行をロックした後に読んだ結び付けで行う（ロックを待つ間に取り消されたものを照らさない）。読みはロックを取らず、1つの照会の中で読んだ結び付けで照らす。
- 画像をパスに持つ読み（7.3・7.5 の中身の口）は、照合に加えて、画像がパスの問診のものかを `(tenant_id, questionnaire_id, image_id)` の組で照らす（6.9。画像の ID だけで引かない）。
- 画像の中に手書きされた氏名と、受付の患者の照らしはサーバーではできない。画面が画像と受付の患者の帯を並べて見せ、職員が見比べる（14節）。

### 6.2 作成 `POST /api/encounters/{encounterId}/questionnaires`

1. 権限 `questionnaire.import`。受付のロック。見えなければ 404。照合（6.1）。
2. 冪等キー（`create_request_id`）：同じ職員・同じ `requestId` の問診があり、同じ受付・同じ患者なら 200 で同じ問診、違えば 409 `request-id-reused`。別々の受付への同時の送信は一意制約の違反になり、500 にせず 409 `request-id-reused` に変える（予診メモ 6.2 の2と同じ）。
3. 取消の受付は 409 `encounter-cancelled`。生きている問診が既にあれば 409 `encounter-has-questionnaire`（本文に既にある問診の ID。画面はそれを開く）。受付の状態はほかに問わない（診察の後・会計済みの後に添付することもある）。
4. 問診・変更1（`linked`）・結び付け1・状態の行を足す。監査 `questionnaire.created`。201 `{questionnaireId, changeNumber: 1}`。

書き写しは、作った後に 6.4 で足す。問診のない受付への最初の画像の添付は、この口を使わず 6.2a で行う（先に問診を作ると、画像が断られたときに中身のない問診が残るため。PR #1125 の動作確認 M1）。画像も書き写しもない問診は、［書き写しだけで始める］を押した後と、画像の移し（6.10）で問診を作った後に移しが断られたときに残りうる。確認していないあいだは「問診票（中身なし）」として出す（17.6・17.8・17.9）。

### 6.2a 問診の作成と最初の画像の添付 `POST /api/encounters/{encounterId}/questionnaires/images`

問診のない受付に最初の画像を添付する口。作成と添付を1つのトランザクションで行い、どこで断っても問診・変更・結び付け・画像を残さない。

1. 6.3 の1〜3と同じ確かめ（権限、クエリの書式、`Content-Type`、上限つきの読み、`Zero.ImageFiles`、ハッシュ）を、同じ関数で行う。`expectedChangeNumber` は受けない。断ったときは業務の表に何も書かず、監査に拒否 `questionnaire.image_rejected` を残す（対象はパスの受付の ID。まだ実在も医療機関も確かめていないので、患者IDを入れない。書き方は 6.3 の3と同じ）。
2. トランザクションを始め、受付の行をロックする。見えなければ 404。受付の患者と `patientId` が違えば 409 `questionnaire-context-mismatch`（6.1）。
3. 冪等キー：同じ職員・同じ `requestId` の問診か画像があるとき、その両方がこの口で作った組（画像がその問診の変更2で、移した画像でない）で、最初の結び付けの受付・患者、`original_sha256`、`kind` が同じなら 200 で同じ問診・同じ画像を返す。1つでも違えば 409 `request-id-reused`。一意制約の違反も 409 に変える（6.2 の2と同じ）。
4. 取消の受付は 409 `encounter-cancelled`。生きている問診が既にあれば 409 `encounter-has-questionnaire`（本文に既にある問診の ID）。画面は、その問診へ自動では添付しない。
5. 問診・変更1（`linked`）・結び付け1・状態の行と、変更2（`image_attached`）・画像・中身の行を足し、状態の番号を2にする。`create_request_id`・結び付け・画像の `request_id` は、どれも同じ `requestId`。監査は `questionnaire.created` と `questionnaire.image_attached`。201 `{questionnaireId, imageId, changeNumber: 2, width, height, mediaType}`。

添付の後の見比べは 6.3 の8と同じ。

### 6.3 画像の添付 `POST /api/questionnaires/{questionnaireId}/images`

1. 権限 `questionnaire.import`（入口。本文を読む前）。クエリの書式（識別子・整数・`kind` の符号）が誤りなら 400。`Content-Type` が許した3つでなければ 415 `questionnaire-image-format-unsupported`。
2. 本文を上限つきで記憶に読む（3.3）。超えたら 413 `questionnaire-image-too-large`。空なら 400 `questionnaire-image-empty`。
3. `Zero.ImageFiles` で確かめる。`format-unsupported` は 415 `questionnaire-image-format-unsupported`、`unreadable` は 422 `questionnaire-image-unreadable`、`dimensions-too-large` は 422 `questionnaire-image-dimensions-too-large`。受け取ったバイト列と落とした後のバイト列の SHA-256 を計算する。
   - 2・3で拒んだときは DB の業務の表に何も書かず、監査に拒否 `questionnaire.image_rejected`（対象はパスの問診の ID。この時点では実在も医療機関も確かめていないので、患者IDを入れず、応答も問診の有無で変えない。拒否の符号は応答で返し、監査の行には入れない（REQ-704 の2の形）。どの形式で拒んだかを後で数える要求はないので、拒否の表は置かない）。この拒否の監査はトランザクションの外で書く。書き込みに `RequestAborted` を渡さない（接続を切ると記録を避けられるため。lessons の「バックエンドとDB」）。
4. トランザクションを始める。6.0 の手順の2・3で、クエリの `encounterId` の受付と状態の行をロックし、結び付けを読む。照合（6.1）。
5. 冪等キー：同じ職員・同じ `requestId` の画像があり、同じ問診・同じ `original_sha256`・同じ `kind` なら 200 で同じ画像、違えば 409 `request-id-reused`（6.2 の2と同じく一意制約の違反も 409）。
6. `expectedChangeNumber` が今の番号と違えば 409 `questionnaire-changed`（今の番号だけを返す）。取消の受付は 409 `encounter-cancelled`。生きている画像が10枚なら 409 `questionnaire-image-limit`。
7. 変更（`image_attached`）・画像・中身の行を足し、状態の番号を進める。監査 `questionnaire.image_attached`（患者IDは今の結び付けの患者、対象は画像）。201 `{imageId, changeNumber, width, height, mediaType}`。
8. 画面は、添付の直後に保存した画像を 7.3 の配信で読み直して見せ、職員が「読める画像か・この患者の問診票か」を見る（14節）。読めないなら 6.6 で「読めない」として取り除く。別の患者のものなら、1枚だけなら 6.6 で「別の患者のもの」として取り除いて 6.10 で正しい受付へ移し、全部なら問診ごと取り消して結び付け直す（6.7）。

### 6.4 入力 `POST /api/questionnaires/{questionnaireId}/entries`

1. 権限。6.0 の手順で本文の `encounterId` の受付と状態の行をロックし、照合（6.1）。
2. 冪等キー（版の `request_id`）：同じ職員・同じ `requestId` の版があり、同じ問診・同じ中身（自由記述と答えの組）なら 200、違えば 409 `request-id-reused`。
3. `expectedChangeNumber` の食い違いは 409 `questionnaire-changed`。取消の受付は 409 `encounter-cancelled`。
4. 入力の確かめ：答えの項目が医療機関の項目で `active`（今の版にある項目は `active = false` の後も持ち越せる。予診メモ 6.3 の4と同じ）、同じ項目が2回ない、**同じ標準の種類の答えが2つない**（前の様式の項目を持ち越したときに起きる。HZ-624）、空白だけの答えがない、答えの形が項目の形と合う（`text` の項目に `presence` → 400 `questionnaire-answer-invalid`）、長さ・制御文字。自由記述も答えもなければ 400 `questionnaire-entry-empty`。
5. 直した理由：**今の結び付けに確かめの行がある問診への入力は、直した理由（`correctionReason`。1〜200文字、空白だけでない、改行・制御文字なし）を求め、なければ 400 `correction-reason-required`（何も書かない）**。受付と問診の状態の行をロックした下で、今の結び付けの確かめの行を数えて決める（確かめと入力が同時に来ても、確かめの後の入力が理由なしで通らない）。確かめの前の直しには理由を求めない（書き写しの途中の直しで、確かめの状態が「確かめた後に変わった」になることで足りる。送られれば残す）。結び付け直した後は、今の結び付けに確かめがないので求めない（確かめは引き継がれない。6.7）。理由の書式の誤りも同じ 400。確かめた内容を直したのが書き写しの誤りか、患者の申告の取り下げかを記録に残すため（PR #933 の臨床安全 M1。16節の9の1）。冪等キーの照らし（2）は理由も中身に含める。
6. 変更（`entry_saved`）・版 `version_number + 1`（初めてなら1）・答え・理由を足し、状態を進める。前の版は書き換えない。書いた職員に限らない（患者の申告の書き写しで、医事職員が写し、看護師が直すのが普通の流れ）。
6. Patients の口は呼ばない（REQ-102 の5）。監査 `questionnaire.entry_saved`（対象は版）。201 `{versionNumber, changeNumber}`。

### 6.5 確かめ `POST /api/questionnaires/{questionnaireId}/confirmations`

1〜2 は入力と同じ（照合、冪等キー：同じ職員・同じ `requestId` で同じ問診・同じ番号なら 200）。
3. `expectedChangeNumber` が今の番号と違えば 409 `questionnaire-changed`（画面に出ていない変更を確かめたことにしない）。生きている画像も入力の版もなければ 409 `questionnaire-empty`。
4. 確かめの行（今の結び付け、`confirmed_through_change_number = 今の番号`）を足す。状態は進めない。監査 `questionnaire.confirmed`。201。

### 6.6 画像の取り除き `POST /api/questionnaires/{questionnaireId}/images/{imageId}/removal`

ロック・照合・冪等キー・`expectedChangeNumber` は入力と同じ。画像がこの問診のものでなければ 404。既に取り除いてあれば、同じ職員・同じ `requestId` で、取り除きの行の `reason_kind`・`reason`・`disposition` と `change_number` が本文の `reasonKind`・`reason`・`disposition` と `expectedChangeNumber + 1` と全部同じなら 200 `{changeNumber: 取り除きの番号}`（何も足さない）、1つでも違えば 409 `request-id-reused`（何も書かない。6.7 の3 の取消の送り直しと同じ形）。ほかの職員・`requestId` なら 409 `questionnaire-image-removed`。理由の種類を選び直した送り直し（「読めない」で送った後に「別の患者のもの」に変えた、など）を 200 にすると、職員は選び直した理由で取り除けたと受け取るが DB には前の理由が残り、`wrong_patient` の画像が前の患者の照合で配信され続ける（PR #933 の臨床安全 M2。13節の行）。理由の種類（`reasonKind`）がない・知らない値、「その他」で文が空・空白だけ、文が 200 文字を超える・制御文字を含む、`wrong_patient` で `disposition` がない、ほかの種類で `disposition` があれば 400 `removal-reason-required`。変更（`image_removed`）・取り除きの行を足し、状態を進める。監査 `questionnaire.image_removed`。取消の受付でも取り除ける（別の患者の書類を残さないため）。

- 「別の患者のもの」（`wrong_patient`）で取り除いた画像は、この時点から、この問診の側（7.3 の配信・履歴）で中身を返さず、取り除いた職員・日時・理由の種類・文だけを出す（6.9）。問診がこの後に取り消され、別の受付に結び付け直されても同じ。
- 画像はそのまま 7.6 の「移す先を待つ画像」の一覧に出る（`disposition = 'set_aside'` は既定の表示から外れる）。正しい患者の受付の問診へは 6.10 で移す。紙を返した・捨てた・元のファイルを端末に残していなくても、DB の中身から移せる。
- 問診票の全部（画像も入力も）が別の患者のものなら、画像を1枚ずつ取り除かず、問診ごと取り消して結び付け直す（6.7）。画面は、生きている画像のすべてを「別の患者のもの」で取り除こうとしたら、問診の取消を勧める（14節）。

### 6.7 結び付けの取消と結び付け直し（REQ-102 の6）

取消 `POST /api/questionnaires/{questionnaireId}/unlink`：

1. 権限。本文の書式：理由（1〜200文字、空白だけでない、制御文字なし）と `disposition` が要る（なければ 400 `unlink-reason-required`。状態によらない書式の確かめなので最初に行う）。
2. ロック（6.0 の手順の2・3）：本文の `encounterId` の受付の行をロックし、状態の行をロックする。送り直しでも同じ（今の結び付けがない・別の受付に結び付け直してあっても、ロックするのは本文の受付。取消の行は追記だけで変わらないが、ほかの書き込みと同じ順でロックしてから読む）。
3. **冪等キーを、照合と状態の確かめより先に確かめる**：同じ職員・同じ `requestId` の取消の行（`UNIQUE (tenant_id, unlinked_by, request_id)`）をロックの下で読む。あれば、その行の `questionnaire_id`・`encounter_id`・`patient_id`・`reason`・`disposition` と `change_number` が、パスの問診・本文の `encounterId`・`patientId`・`reason`・`disposition` と `expectedChangeNumber + 1` と全部同じなら 200 `{changeNumber: 取消の行の change_number}`（何も足さない。監査も足さない。応答は取消の番号だけで、今の結び付け・中身を返さない）。1つでも違えば 409 `request-id-reused`（何も書かない）。今の結び付けがあるか・どの受付か・その後に結び付け直したかは見ない。そのため、取消の後に別の受付へ結び付け直した後に、前の結び付けの `patientId`・`encounterId` のまま送り直しても、200 で取消の番号だけを返す（1回目と同じ要求なので、結果を返すのが正しい。中身も今の患者も返さないので、前の患者の画面に別人の申告は出ない）。同じ取消を同時に2つ送ったときは、受付の行のロックで1件ずつ進み、後の方はこの手順で 200 になる。
4. 照合（6.1）：今の結び付けがなければ 409 `questionnaire-unlinked`、今の結び付けの患者・受付が本文と違えば 409 `questionnaire-context-mismatch`（どちらも何も書かず、拒否の記録）。
5. `expectedChangeNumber` が今の番号と違えば 409 `questionnaire-changed`。
6. 変更（`unlinked`）・取消の行を足し、状態を進める。監査 `questionnaire.unlinked`（患者IDは取り消した結び付けの患者）。201 `{changeNumber}`。取消の受付からも取り消せる。
7. 取消の後、前の受付・患者の画面では、問診の中身（入力・画像・確かめ）は読めず、「この受付から取り消した問診」（取り消した職員・日時・理由）だけが出る（7.2 の `unlinkedFromThisEncounter`）。

取消だけ冪等キーを照合より先にするのは、送り直しの時点では1回目の取消で今の結び付けがなくなっており、照合を先にすると必ず 409 `questionnaire-unlinked` になって、結果が分からない職員が取消の成否を知れないため（6.3 の5・6.10 の3と同じく、冪等キーを状態の確かめより先にする）。取消の行は患者・受付・理由を持つので、行と本文を比べることが照合を兼ねる。ほかの書き込み（添付・入力・確かめ・取り除き・画像の移し）の行は患者を持たない（患者は今の結び付けで決まる）ので、照合を冪等キーより先にする。その結果、送り直しの前に問診の結び付けが取り消されていれば、それらの送り直しは 409 `questionnaire-unlinked` になる（1回目は通っている。画面は読み直す。9節）。

結び付け直し `POST /api/encounters/{encounterId}/questionnaire-links`（本文 `{requestId, patientId, questionnaireId, expectedChangeNumber}`）：

1. 結び付ける先の受付のロック。照合（受付の患者と本文の `patientId`）。状態の行のロック。問診が見えなければ 404。
2. 冪等キー（結び付けの `request_id`）。今の結び付けがあれば 409 `questionnaire-already-linked`（先に取り消す）。`expectedChangeNumber` の食い違いは 409。取消の受付は 409 `encounter-cancelled`。先の受付に生きている問診があれば 409 `encounter-has-questionnaire`。
3. 変更（`linked`）・結び付け `link_number + 1`（`encounter_id`・`patient_id` は先の受付から。DB の外部キーが患者の一致を守る）を足し、状態を進める。前の確かめは今の結び付けのものでないので引き継がれない（5.7）。監査 `questionnaire.linked`。
4. 結び付け直しの照らし：取り消した結び付けと同じ受付に結び付け直すことは止めない（誤って取り消したときの戻し方）。

取消と結び付け直しは別のトランザクション（1回に受付の行を1つだけロックする）。画面は取消の後に続けて結び付け直しを出してよい。間で止まっても、問診は「結び付いていない問診」の一覧（7.5）に残り、消えない。

### 6.8 受付の取消との関係

- 生きている問診（今の結び付けがその受付のもの）がある受付の取消は、409 `encounter-has-records`（`remainingRecordKinds` に `questionnaire`）。問診を取り消して（6.7）から受付を取り消す。受付の取消は受付の行をロックしてから確かめ、問診の結び付けも同じ行をロックするので、確かめの後に結び付けが増えない。
- 取り消した受付に、問診を作る・結び付ける・添付する・入力するのは 409 `encounter-cancelled`。取り除き・取消はできる（6.6・6.7）。

### 6.9 読み

- 受付ごとの読み（7.2）は、照合の後、今の結び付けの問診（なければ null）と、この受付から取り消した問診の一覧（中身なし）を返す。問診には、未入力の標準の項目（`unansweredStandardKinds`）と診察との前後（`changeTiming`・`lastChangedAt`・`lastChangeKind`）を添える（5.7）。画面がこれを自分で組み立てないのは、「未入力」を「なし」と見せる誤りと、診察の後の変更の見落としを、サーバーの試験で縛るため（13節）。
- 画像の中身を返す口（7.3・7.5）は、画像を `(tenant_id, questionnaire_id, image_id)` の組で引く（パスの問診の画像の中から探す。画像の ID だけで引いてから問診を比べる形にしない）。パスの問診のものでない画像（別の問診の画像・別の患者の画像・別の医療機関の画像・存在しない ID）は、どれも同じ本文の 404 にし、バイト列を返さず、閲覧の記録（`questionnaire.image_viewed`・`questionnaire.unlinked_viewed`）を残さない。7.3 は照合（6.1）を先に行い、通った後にこの照らしを当てる。7.5 は、パスの問診に今の結び付けがあれば 404（結び付いた問診の画像は 7.3 で、照合を通して読む）にし、その後にこの照らしを当てる。どちらも、照らしが通った後に、`wrong_patient` の取り除きを見る（次の項目）。これは、自分が開いている P1 の問診のパスに P2 の画像の ID を入れて、P1 の照合のまま P2 の画像を読む・P2 の閲覧を P1 の患者IDで残すこと、結び付いていない問診のパスに結び付いている患者の画像の ID を入れて、照合なしに読むことを止めるため（PR #900 のセキュリティのレビュー S1）。
- 画像の配信（7.3）は、照合の後、`unreadable`・`duplicate`・`other` で取り除いた画像も返す（履歴で見るため）。**`wrong_patient` で取り除いた画像は返さず 409 `questionnaire-image-misfiled`（中身なし）**。その画像を持つ問診が今どの受付に結び付いていても同じ。照合の拒否と同じく何も書かず、閲覧の記録も残さない（中身を返していないため）。
- 履歴の読み（7.2）は、今の結び付けの問診の、すべての変更（入力の各版、画像と取り除き・理由。種類は 5.7 の「表示用の変更の種類」）と、確かめの一覧（変更と別の並び。変更の番号を持たない）と、前の結び付け（番号・結び付けた日時と職員・取り消した日時と職員・理由・同じ患者だったか）を返す。前の結び付けの患者・受付の識別子は返さない（別の患者の受付にあったことは分かるが、誰かは出さない）。
- 履歴の画像の取り除きは、理由の種類・文・職員・日時を返す。`wrong_patient` の取り除きは「移した」かどうか（`transferred`）も返すが、移した先の問診・受付・患者は返さない。移した画像（6.10）の履歴は「別の問診から移した画像」とだけ示し、元の問診・受付・患者を返さない（どちらの患者の側にも相手の患者を出さない）。
- 閲覧の記録は、受付ごとの記録の読みと同じ扱い。受付ごとの読み・自動の読み直し・履歴の読み・患者ごとの問診の一覧（`GET /patients/{patientId}/questionnaires`。どの受付に問診があり、確かめがどうなっているかを返す患者ごとの読み）・画像の配信（7.3）は、照合の後、患者の情報を読む前に、**共通の確かめ `IPatientAccessAudit.OpenAsync(患者, 受付が今日か, accessReason, 対象)` を通す**（閲覧の記録を自分で積まない。`visit-flow.md` 7節の受付ごとの記録の読みと同じ）。「受付が今日か」は、受付ごとの読み・自動の読み直し・履歴・画像の配信では今の結び付けの受付が今日（DB の時刻の Asia/Tokyo の日付）で取消でないか、患者ごとの一覧ではその患者に今日の取消でない受付があるか（`IPatientVisitInfo` と同じ決め方）。今日なら `patient.viewed`、今日でなければ `patient.viewed_without_appointment`（理由つき）で残る。医療機関が「受付のない患者は理由なしでは開けない」にしているときに理由がなければ 403 `access-reason-required`（患者の情報を返さず、拒否を記録する）、理由の符号が誤りなら 400（REQ-702 の1〜3）。理由はクエリの `accessReason` で送る。対象の種類は 8節の表。画像の配信は、これに加えて1枚ごとに `questionnaire.image_viewed`（患者ID・画像）を残す（どの画像を読んだかを辿るため。1回の配信で閲覧の記録が2行になる）。画面は、60秒ごとの読み直しで、見ていた画像が取り除かれた・問診が別のものに替わったと分かると、残りの1枚目を人の操作なしに取りに行くので、そのときの `questionnaire.image_viewed` も人が開いたときと同じ形で残る（別の職員が変えたときだけ起きる）。PR #933 のセキュリティ M1 で決めた（最初の版は `patient.viewed` を自分で積み、理由の設定と受付のない閲覧の記録が効かなかった）。
- 開いたままの画面の読み直し（HZ-408 の型）：受付ごとの読みは、ADR-0032 の決定4の契機（開いたとき、面の切り替え、自分の書き込みの応答の後、見えている間の60秒ごと、タブが見えるようになったとき）で読み直す。自動の読み直しは、同じ応答を返す別の口（7.2 の `…/questionnaire/refresh`）にし、ADR-0032 の決定5の印（`openToken`。人の口の応答に添える。中身は医療機関・セッション・職員・患者・受付・口の種類 `questionnaire`・発行の時刻で、Data Protection の目的の文字列は `Zero.Reception.QuestionnaireOpenToken.v1`。`patient-background.md` 7.1節と同じ形で、印は Reception の中に持ち、Patients の印を使わない）を求める。印がない・合わないときは 403 `refresh-not-opened` で、閲覧として残さず拒否を記録する。読み直しの口はセッションの無操作の時刻を進めず、応答に `openToken` を入れない。口と印はこの設計で決め、どの面で60秒ごとの読み直しを使うかは画面の節で決める（医師の診察画面と、予診の面で問診を出すならその面は、置く前提。診察中に医事職員が足した問診を、医師が開き直さずに見るため。`diseases.md` が周期の読み直しを置かなかったのと違い、問診は医師が自分で書き込まないので「自分の書き込みの後」の契機が来ない）。履歴の読み（7.2）には自動の読み直しの口を置かず、人の操作（画面を開く、［問診の履歴を開く］、［問診票を見る］、［読み直す］、確認済みにする窓を開く、409 の後の読み直し）でだけ読む。60秒ごとに読み直す面が要る「確認済みの時点の値」と「同じ職員」の印は、受付ごとの読みの `confirmation` に入れる（7.2 の `confirmedStandardAnswers`・`confirmedEntryEnteredBy`・`confirmedByAlsoChanged`。PR #904 のコードのレビュー M2。ADR-0032 の決定4：自動の読み直しで無操作の時刻を進めない・人の閲覧を積まない）。

### 6.10 別の患者のものとして取り除いた画像を、正しい受付の問診へ移す `POST /api/questionnaires/{questionnaireId}/image-transfers`

場面：P1 の受付に添付した2枚のうち1枚が P2 の問診票だった。6.6 で「別の患者のもの」として取り除いた。P2 の受付の問診（なければ 6.2 で作る）を開き、7.6 の一覧からその画像を選んで移す。パスの `questionnaireId` は**移す先**（P2 の問診）。

1. 権限 `questionnaire.import`。本文 `{requestId, patientId, encounterId, expectedChangeNumber, sourceImageId}`。
2. 6.0 の手順で、本文の `encounterId` の受付（移す先の受付）をロックし、移す先の問診の状態の行をロックし、結び付けを読んで照合（6.1。本文の `patientId`・`encounterId` が移す先の今の結び付けと同じ）。移す元の問診の行はロックしない（移す元の取り除きの行は追記だけで変わらず、移す元の問診の変更の番号も進めない）。
3. 冪等キー：同じ職員・同じ `requestId` の画像があり、同じ問診・同じ `sourceImageId` なら 200 で同じ画像、違えば 409 `request-id-reused`。
4. `sourceImageId` が見えない（別の医療機関・ない）か、`wrong_patient` で取り除いた画像でなければ 404 `questionnaire-misfiled-image-not-found`（どちらも同じ本文。中身の有無を漏らさない）。既に移してあれば 409 `questionnaire-image-already-transferred`（同時に2つ送ったときは、部分の一意の索引の違反を 500 にせず同じ 409 に変える）。
5. `expectedChangeNumber` の食い違いは 409 `questionnaire-changed`。取消の受付は 409 `encounter-cancelled`。生きている画像が10枚なら 409 `questionnaire-image-limit`。
6. 移す先の問診に、変更（`image_attached`）・画像の行（`kind`・`media_type`・大きさ・画素・向き・`sha256`・`original_sha256` は移す元の画像の写し、`transferred_from_image_id`・`transferred_from_reason = 'wrong_patient'`）・中身の行（移す元の中身のバイト列の写し）を足し、移す先の状態を進める。バイト列は既に 3.3 で確かめたものなので `Zero.ImageFiles` を当て直さない（DB の外部キーが、移す元と同じ `sha256` であること、中身の行の CHECK がバイト列とハッシュの一致を縛る）。監査 `questionnaire.image_transferred`（患者IDは移す先の結び付けの患者、対象は新しい画像）。201 `{imageId, changeNumber, width, height, mediaType}`。
7. 移す元の問診（P1）は変わらない（変更の番号を進めない。確かめの状態も変わらない）。P1 の側には、取り除いた事実と「移した」だけが残り、中身は出ない（6.9）。
8. 移した後、移す先の問診の確かめは `changed-after-confirmation`（か `unconfirmed`）になり、看護師が P2 の帯と画像を見比べて確かめ直す。
9. 誤って `wrong_patient` で取り除いた画像は、同じ受付の問診（取り除いた元の問診）へ移し直してよい（誤って取り除いたときの戻し方。6.7 の4と同じ考え）。

**サーバーが照らせないこと**：移す元の画像が本当に移す先の患者のものかは、画像の中の手書きの氏名でしか分からず、サーバーは照らせない（6.1 の最後）。移す先を選び誤ると、P2 の問診票が P3 の受付に入る。画面は、移す先の受付の患者の帯と移す画像を同時に見せ、職員が見比べてから押す流れにする（14節）。移した後に確かめが外れることが、次の見比べの機会になる。13節の残る危険。

## 7. API

すべて `/api` の下。識別子は GUID の文字、時刻は ISO 8601 のオフセットつき。

### 7.1 問診の項目

| 口 | 権限 | 中身 |
| --- | --- | --- |
| `GET /questionnaire-items?includeInactive=` | `questionnaire.import.view` か `settings.read` | 項目の一覧（ID・符号・答えの形・標準の種類・名前・順・有効・`revision`） |
| `POST /admin/questionnaire-items` | `settings.update` | `{requestId, code, name, kind, standardKind?, displayOrder}`。標準の種類と答えの形の組が 5.1 と違えば 400 |
| `POST /admin/questionnaire-items/standard` | `settings.update` | 有効な標準の項目がない種類だけを足す（何度呼んでも同じ） |
| `PUT /admin/questionnaire-items/{id}` | `settings.update` | `{name, displayOrder, active, expectedRevision}`。答えの形・符号・種類は受けない（送られたら 400 `questionnaire-item-immutable-field`）。`revision` が違えば 409 |

作成・変更は `questionnaire_item_change` の行と監査 `questionnaire_item.changed` を同じトランザクションに積む。管理者の画面と、項目を変えた後の書き写しの見え方は 17.19。

### 7.2 問診

| 口 | 権限 | 本文・応答 |
| --- | --- | --- |
| `POST /encounters/{encounterId}/questionnaires` | `questionnaire.import` | `{requestId, patientId}` → 201 `{questionnaireId, changeNumber}`（6.2） |
| `GET /encounters/{encounterId}/questionnaire?patientId=&accessReason=` | `questionnaire.import.view` | 照合の後、`OpenAsync` を通す（6.9。理由が要るのにないときは 403 `access-reason-required`、符号の誤りは 400。この表の読みの口はどれも同じ）。先頭に `patientId`・`encounterId`。`questionnaire`：null か `{questionnaireId, provenance: "patient-reported", changeNumber, linkNumber, linkedAt, linkedBy, entry: {versionNumber, enteredAt, enteredBy, freeText, answers: [{itemId, itemName, itemKind, standardKind, presence, text}]} or null, images: [{imageId, kind, mediaType, byteSize, width, height, orientation, attachedAt, attachedBy, transferredFromAnotherQuestionnaire}], removedImageCount, misfiledImageCount, unansweredStandardKinds: ["allergies"|"current_medications"|"chief_complaint"|"onset"], changeTiming: "none"|"after-examination-started"|"after-examination-finished", lastChangedAt, lastChangeKind, confirmation: {state: "unconfirmed"|"confirmed"|"changed-after-confirmation", confirmedAt, confirmedBy, confirmedProfession, confirmedThroughChangeNumber, confirmedEntryVersionNumber, confirmedEntryEnteredBy, confirmedByAlsoChanged, confirmedStandardAnswers: [{standardKind: "allergies"|"current_medications", answered, presence, text}]}}`。確かめの項目は、どれも 5.7 の「今の確かめ」の行から決め、`unconfirmed` のときは `state` のほかは null。`confirmedEntryVersionNumber`：5.7 の「確かめた時点の入力の版」。なければ null。`confirmedEntryEnteredBy`：その版の `entered_by`（`{staffId, displayName}`）。版がなければ null。`confirmedByAlsoChanged`：5.7 の「確かめた範囲の変更」のうち、DB の `kind` が `entry_saved`、`image_removed`、または `image_attached` でその変更の番号の画像の行に `transferred_from_image_id` があるもの（移した画像）の `changed_by` に、今の確かめの `confirmed_by` があれば true、なければ false（ファイルから添付しただけの `image_attached`・`linked` は数えない）。`confirmedStandardAnswers`：確かめた時点の入力の版の、`allergies`・`current_medications` の答え。いつも2つ（この順）。その版にその標準の種類の答えの行がない、か、版がないときは `answered: false`・`presence`・`text` は null（「未入力」。「なし」と読ませない。HZ-401）。60秒ごとに読み直す面（17.8 の X、17.9 の処方）が、確かめた時点の値を履歴なしに出すため（6.9。PR #904 のコードのレビュー M2）。`lastChangeKind` は 5.7 の「表示用の変更の種類」（`linked`・`entry_saved`・`image_attached`・`image_transferred`・`image_removed`）。この段落の項目は 17.14 で足した（PR #904）。`linkedBy`・`enteredBy`・`attachedBy`・`confirmedBy` は `{staffId, displayName}`。17.14）。`unlinkedFromThisEncounter`：`[{questionnaireId, unlinkedAt, unlinkedBy, reason}]`（中身なし）。`openToken`（6.9。人の口だけ）。`misfiledImageCount` は `wrong_patient` で取り除いた画像の数（中身は出さない） |
| `GET /encounters/{encounterId}/questionnaire/refresh?patientId=&accessReason=` | `questionnaire.import.view` | 自動の読み直し（6.9）。見出しに `openToken` を求める。応答は上と同じで `openToken` は null。閲覧の記録は `questionnaire_refresh` の対象の種類で人の閲覧と見分ける（監査の検索では人の閲覧と同じに数える。ADR-0032 の決定5） |
| `GET /patients/{patientId}/questionnaires?accessReason=` | `questionnaire.import.view` | その患者に今結び付いている問診の一覧（受付の ID・診療日・確かめの状態・画像の枚数・入力の有無）。過去の受付の問診を探すため。照合は、パスの患者で絞るだけ（ほかの患者の行が出ないことを QI-03 で確かめる）。`OpenAsync` の「受付が今日か」は、その患者に今日の取消でない受付があるか（6.9） |
| `GET /questionnaires/{questionnaireId}/history?patientId=&encounterId=&accessReason=` | `questionnaire.import.view` | 6.9 の履歴。人の口だけ（自動の読み直しの口は置かない。6.9）。`changes`：変更ごとに `changeNumber`・`kind`・`at`・`by`（`{staffId, displayName}`）。`kind` は表示用の種類で、5.7 の「表示用の変更の種類」で DB の種類から導く（`linked`・`unlinked`・`entry_saved`・`image_removed` は DB のまま、`image_attached` は移した画像なら `image_transferred`、ほかは `image_attached`。DB の CHECK に種類は足さない）。`confirmations`：確かめごとに `confirmedThroughChangeNumber`・`confirmedAt`・`confirmedBy`（`{staffId, displayName}`）・`confirmedProfession`（変更の番号を持たないので `changes` に混ぜない。同じ番号の変更の行と2つ並ばない）。入力の版は、答えの全体（`itemId`・`itemName`・`standardKind`・`presence`・`text`）・`freeText`・その版の `unansweredStandardKinds`（サーバーが決める。画面は答えの行がないことから推し量らない）・直した理由（`correctionReason`。5.4 の `correction_reason`。なければ null。16節の9の1）を返す。17.6・17.14 で足した |
| `POST /questionnaires/{questionnaireId}/entries` | `questionnaire.import` | `{requestId, patientId, encounterId, expectedChangeNumber, freeText?, answers: [{itemId, presence?, text?}], correctionReason?}` → 201 `{versionNumber, changeNumber}`。今の結び付けに確かめがあれば `correctionReason` が要る（なければ 400 `correction-reason-required`。6.4 の5） |
| `POST /questionnaires/{questionnaireId}/confirmations` | `questionnaire.import` | `{requestId, patientId, encounterId, expectedChangeNumber}` → 201 |
| `POST /questionnaires/{questionnaireId}/images/{imageId}/removal` | `questionnaire.import` | `{requestId, patientId, encounterId, expectedChangeNumber, reasonKind, reason?, disposition?}` → 201 `{changeNumber}`（6.6） |
| `POST /questionnaires/{questionnaireId}/image-transfers` | `questionnaire.import` | パスは移す先の問診。`{requestId, patientId, encounterId, expectedChangeNumber, sourceImageId}` → 201 `{imageId, changeNumber, width, height, mediaType}`（6.10） |
| `POST /questionnaires/{questionnaireId}/unlink` | `questionnaire.import` | `{requestId, patientId, encounterId, expectedChangeNumber, reason, disposition}` → 201 `{changeNumber}` |
| `POST /encounters/{encounterId}/questionnaire-links` | `questionnaire.import` | `{requestId, patientId, questionnaireId, expectedChangeNumber}` → 201 `{linkNumber, changeNumber}` |

書き込みの 409 `questionnaire-changed` は、今の変更の番号だけを返す（中身を返さない。画面は読み直す）。

読みと履歴は、応答の `changeNumber` までに終わった行だけで組み立てる（`QuestionnaireViews.AsOf`。HZ-623）。履歴の `images` の行は、添付した変更の番号 `changeNumber` を持つ（17.18）。

### 7.3 画像の受け取りと配信

| 口 | 権限 | 中身 |
| --- | --- | --- |
| `POST /questionnaires/{questionnaireId}/images?patientId=&encounterId=&expectedChangeNumber=&kind=&requestId=` | `questionnaire.import` | 本文はファイルのバイト列（3.3）。201 `{imageId, changeNumber, width, height, mediaType}`。413・415・422 は 6.3 |
| `POST /encounters/{encounterId}/questionnaires/images?patientId=&kind=&requestId=` | `questionnaire.import` | 問診のない受付への最初の添付（6.2a）。本文はファイルのバイト列（3.3）。201 `{questionnaireId, imageId, changeNumber, width, height, mediaType}`。413・415・422 は 6.3、404・409 は 6.2a |
| `GET /questionnaires/{questionnaireId}/images/{imageId}/content?patientId=&encounterId=&accessReason=` | `questionnaire.import.view` | 保存したバイト列。照合（6.1）の後、画像を `(tenant_id, questionnaire_id, image_id)` の組で引き、パスの問診の画像でなければ、存在しない ID と同じ本文の 404（バイト列を返さず、閲覧の記録を残さない。6.9）。`wrong_patient` で取り除いた画像は 409 `questionnaire-image-misfiled`（中身なし。6.9）。どちらでもなければ、バイト列を返す前に `OpenAsync`（今の結び付けの受付が今日か）を通し、`questionnaire.image_viewed` も残す（6.9） |

配信の見出し（どれも固定。試験 QI-15 で確かめる）：

- `Content-Type`：行の `media_type` だけ（要求や中身から推し量らない）
- `X-Content-Type-Options: nosniff`
- `Content-Security-Policy: default-src 'none'; sandbox; frame-ancestors 'none'`（全体の CSP（`SecurityHeaders.cs`）を差し替えるので、全体が持つ `frame-ancestors 'none'` を画像の応答にも入れる。`X-Frame-Options: DENY` も全体のまま残す）
- `Cache-Control: no-store`
- `Content-Disposition: inline; filename="questionnaire-image.jpg"`（または `.png`。氏名・ID・日付を入れない）
- `Cross-Origin-Resource-Policy: same-origin`

画面は `<img>` に直接この URL を書かず、開いている患者の切り替えの共通の仕組みで取り（`fetch`）、届いた応答が今の患者・受付のものかを確かめてから表示する（HZ-007。14節）。

### 7.4 権限の入口と中身

入口は `OperationAuthorization` の既存の形で、書き込みは `questionnaire.import`、読みは `questionnaire.import.view`。管理栄養士（見るだけ）は書き込みで 403、拒否の記録。管理者は項目の管理だけで、問診は読めない（`PermissionTable` の管理者の列が「×」）。

### 7.5 結び付いていない問診

| 口 | 権限 | 中身 |
| --- | --- | --- |
| `GET /unlinked-questionnaires?includeSetAside=` | `questionnaire.import`（書き込みの権限。結び付け直す職員だけが読む） | 取り消した日時・職員・理由・`disposition`・画像の枚数・入力の有無。既定は `awaiting_relink` だけ。前の患者を返さない |
| `GET /unlinked-questionnaires/{questionnaireId}` | `questionnaire.import` | 中身（入力・画像の付帯の項目）。今の結び付けがあれば 404（結び付いた問診は 7.2 で、照合を通して読む） |
| `GET /unlinked-questionnaires/{questionnaireId}/images/{imageId}/content` | `questionnaire.import` | 7.3 と同じ見出し。パスの問診に今の結び付けがあれば 404。画像を `(tenant_id, questionnaire_id, image_id)` の組で引き、パスの問診の画像でなければ 404（どちらも存在しない ID と同じ本文。バイト列を返さず、閲覧の記録を残さない。6.9） |

結び付いていない問診の読みは患者がないので照合がない。代わりに、閲覧の記録 `questionnaire.unlinked_viewed`（患者IDなし、対象は問診）を残す（誰が持ち主のない申告を読んだかを辿れるように）。

結び付いていない問診の中の `wrong_patient` で取り除いた画像も、この口では中身を返さない（7.6 の口で読む）。この照らしは画像の行の側だけでなく、パスの問診とその画像の組で行う（パスを書き換えて、結び付いている問診の `wrong_patient` の画像をこの口で読めない）。

### 7.6 別の患者のものとして取り除いた画像（移す先を待つ画像）

| 口 | 権限 | 中身 |
| --- | --- | --- |
| `GET /misfiled-questionnaire-images?includeSetAside=` | `questionnaire.import`（書き込みの権限。移す職員だけが読む） | まだ移していない `wrong_patient` の画像の一覧：画像の ID・種類・形式・画素・取り除いた日時・職員・理由の文・`disposition`。既定は `awaiting_transfer` だけ、新しい順。**取り除いた元の問診・受付・患者・診療日を返さない**（元の患者を出さない。7.5 と同じ） |
| `GET /misfiled-questionnaire-images/{imageId}/content` | `questionnaire.import` | 7.3 と同じ見出し。移した後・`wrong_patient` でない画像は 404 |

- 照合はない（患者を持たない読み）。閲覧の記録 `questionnaire.misfiled_image_viewed`（患者IDなし、対象は画像）を残す。
- 移すのは 6.10 の口（パスは移す先の問診で、そちらで照合する）。移した画像は一覧から消える。
- 一覧の既定の表示には、移すまで残る（`set_aside` は `includeSetAside=true` で出る）。置いておくにした画像も、後から移せる。`awaiting_transfer` を後から `set_aside` にする操作は今は作らない（16節の8）。

7.6 の一覧は、並べた画像ごとに、閲覧の記録（`questionnaire.misfiled_image_viewed`。患者IDなし、対象は画像。8節の表のとおりで、取り除いた元の患者で監査を検索しても出ない。16節の13）を残す（一覧だけで、別の患者の画像の種類・大きさ・取り除いた日時が見えるため。PR #933 のセキュリティ R2）。

## 8. 権限と監査

- 操作は `PermissionTable` の既存の行 `questionnaire.import`（医師○・看護師○・管理栄養士 閲・医事職員○・管理者×）をそのまま使う。新しい行は足さない。項目の管理は `settings.update`・`settings.read`（管理者）。
- 監査（`AuditAction` に足す。入力・理由・画像の中身・拒否の符号は入れない（REQ-704 の2）。対象の ID から辿れる）：

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `questionnaire.created` | 受付の患者 | 問診 | 6.2 |
| `questionnaire.image_attached` | 今の結び付けの患者 | 画像 | 6.3 |
| `questionnaire.image_rejected`（拒否） | なし | 問診（6.2a では受付） | 6.3 の2・3、6.2a の1 |
| `questionnaire.entry_saved` | 同 | 入力の版 | 6.4 |
| `questionnaire.confirmed` | 同 | 確かめの行 | 6.5 |
| `questionnaire.image_removed` | 同 | 取り除きの行 | 6.6 |
| `questionnaire.unlinked` | 取り消した結び付けの患者 | 取消の行 | 6.7 |
| `questionnaire.linked` | 先の受付の患者 | 結び付けの行 | 6.7 |
| `questionnaire.image_viewed` | 今の結び付けの患者 | 画像 | 7.3 |
| `questionnaire.unlinked_viewed` | なし | 問診 | 7.5 |
| `questionnaire.image_transferred` | 移す先の結び付けの患者 | 新しい画像（元の画像は `transferred_from_image_id` から辿る） | 6.10 |
| `questionnaire.misfiled_image_viewed` | なし | 画像 | 7.6 |
| 既存の `patient.viewed` の対象の種類 `questionnaire_refresh` | 受付の患者 | 受付・問診 | 7.2 の自動の読み直し |
| `questionnaire_item.changed` | なし | 項目の変更の行 | 7.1 |
| 既存の `patient.viewed` | 受付の患者 | 受付・問診 | 7.2 の受付ごとの読み |
| 既存の `patient.viewed` の対象の種類 `questionnaire_history` | 今の結び付けの患者 | 問診 | 7.2 の履歴の読み |
| 既存の `patient.viewed` の対象の種類 `questionnaire_list` | パスの患者 | 患者 | 7.2 の患者ごとの問診の一覧（`GET /patients/{patientId}/questionnaires`。応答が空でも残す。どの受付に問診があるかを読んだことになるため） |
| 既存の `patient.viewed` の対象の種類 `questionnaire_image` | 今の結び付けの患者 | 画像 | 7.3 の画像の配信（`questionnaire.image_viewed` と別に、`OpenAsync` が積む） |
| 既存の `patient.viewed_without_appointment`（成功・拒否） | 上の5行と同じ | 上の5行と同じ | 上の `patient.viewed` の5行の読みのうち、受付が今日でないもの（患者ごとの一覧は、患者に今日の受付がないもの）。理由を選ばせる設定で理由がなければ拒否（403 `access-reason-required`）。どれも `IPatientAccessAudit.OpenAsync` が積む（6.9。REQ-702 の2・3） |
| 照合・権限の拒否（既存の拒否の記録の形） | 本文の患者 | 問診か受付 | 6.1・7.4 |

- ログに患者の情報・入力・理由・画像のバイト列・元のファイルの名前を出さない（`ReceptionLog` の形のまま、識別子と符号だけ）。画像の大きさ・画素の数はログに出してよい。
- 一覧の口（`GET /patients/{patientId}/questionnaires`・7.5）は患者の識別の欄（氏名・カナ・生年月日・性別）を返さない（`patients.md` 5節の表に足さない。画面は患者の帯から出す）。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別の患者・受付の画面のまま添付・入力・確かめ・取り除き・取消・読み | 409 `questionnaire-context-mismatch`。何も書かない。拒否の記録 |
| 2人分の問診票を取り違えてスキャンし、P2 の問診票を P1 の受付に添付した | 照合はサーバーでは通る（画像の中身は照らせない）。添付の直後の表示で職員が気づき、問診の全部が P2 のものなら問診ごと取り消して P2 の受付に結び付け直す（6.7）。束に1枚だけ混ざっていたなら「別の患者のもの」で取り除き（6.6。P1 の側では中身が出なくなる）、P2 の受付の問診へ移す（6.10）。気づかないまま医師が読む危険は 13節の残る危険 |
| 「別の患者のもの」で取り除いた画像を、P1 の画面（履歴）から開こうとした | 409 `questionnaire-image-misfiled`。中身を返さない。履歴には取り除いた事実・理由だけ |
| 移す先を選び誤った（P2 の問診票を P3 の受付へ移した） | サーバーは照らせない（6.10）。P3 の確かめが外れ、見比べで気づいたら、P3 の問診で「別の患者のもの」で取り除き、P2 へ移し直す（移した画像も同じ手順で移せる） |
| 同じ取り除いた画像を2つの受付へ同時に移す | 部分の一意の索引で片方だけが入り、もう片方は 409 `questionnaire-image-already-transferred` |
| 「読めない」「重複」で取り除いた画像を移そうとした | 404 `questionnaire-misfiled-image-not-found` |
| 結び付いていない問診（7.5）を別の患者の受付へ結び付け直した | サーバーが照らせるのは本文の `patientId` と先の受付の患者が同じことだけで、先の受付を選び誤っても通る。画面が先の受付の患者の帯と画像を並べて見せる（14節）。確かめは `unconfirmed` から始まり、看護師の見比べが次の機会。13節の残る危険 |
| 医師が診察画面を開いた後に、医事職員が問診を添付・入力した | 医師の画面は ADR-0032 の契機（60秒ごとなど）で読み直して出す。読みの応答の `changeTiming` が `after-examination-started`・`after-examination-finished` なら、画面がそれを示す（14節） |
| PDF・HEIC・GIF などを送った | 415 `questionnaire-image-format-unsupported`。何も書かない |
| JPEG・PNG の印だが壊れている・途中で切れている・後ろに別のファイルがつながっている・動く PNG | 422 `questionnaire-image-unreadable`。何も書かない |
| 5 MiB を超える | 413 `questionnaire-image-too-large`（`Content-Length` で読む前に、なければ読む間に）。何も書かない。一時ファイルを作らない |
| 画素が多すぎる | 422 `questionnaire-image-dimensions-too-large`。何も書かない |
| 構造は正しいが画素が壊れている | 受け入れる（3.3。復号しない）。添付の直後の表示で職員が気づいて取り除く |
| 画像が10枚ある問診にもう1枚 | 409 `questionnaire-image-limit` |
| 二度押し・結果が分からない送り直し | 同じ `requestId` で 200（同じ画像・版・確かめ・取り除き・取消）。中身が違えば 409 `request-id-reused`（取り除きは理由の種類・文・扱い・番号を比べる。6.6）。同じ `requestId` を別の問診に送れば 409 |
| 確認済みの問診を、直した理由なしに直そうとした | 400 `correction-reason-required`。何も書かない（6.4 の5） |
| 受付のない（今日でない受付の）患者の問診を、理由を選ばせる設定で理由なしに読む | 403 `access-reason-required`。中身・画像を返さず、`patient.viewed_without_appointment` の拒否を記録する（6.9） |
| 結び付けの取消を、結果が分からないまま同じ `requestId` で送り直した（1回目は通っていて、今の結び付けがない） | 200 `{changeNumber}`（1回目の取消の番号。何も足さない）。冪等キーを照合より先に確かめるため（6.7 の3）。その間に別の受付へ結び付け直してあっても、前の結び付けの `patientId`・`encounterId` のままの送り直しは同じ 200 で、今の結び付けも中身も返さない。理由・`disposition`・受付・患者・`expectedChangeNumber` のどれかが1回目と違えば 409 `request-id-reused` |
| 取消の後に、取消でない操作（添付・入力・確かめ・取り除き・画像の移し）を、結果が分からないまま同じ `requestId` で送り直した | 409 `questionnaire-unlinked`（これらの行は患者を持たず、照合を冪等キーより先にするため。6.7 の最後）。1回目が通っていれば、その結果は結び付け直した先の受付で読める。画面は読み直す |
| 画像の中身の口（7.3・7.5）のパスの問診に、別の問診・別の患者の画像の ID を入れた | 存在しない ID と同じ本文の 404。バイト列を返さず、閲覧の記録を残さない（6.9） |
| 2つのタブ・2人の職員が同じ問診を同時に直す | 後の方は 409 `questionnaire-changed`（読み直して確かめ直す） |
| 確かめの後に入力を直した・画像を足した・取り除いた | 確かめの状態が `changed-after-confirmation` になる。前の確かめの行は残る |
| 結び付けを取り消した後、前の患者の画面を開いたまま | 次の書き込み（新しい `requestId`。取消の送り直しでないもの）・読みは 409 `questionnaire-unlinked`。前の患者の読みに中身は出ない |
| 結び付け直した後 | 確かめは `unconfirmed` から始まる |
| 取消と結び付け直しの間で止まった（通信の途絶） | 問診は結び付いていない問診の一覧に残る。消えない |
| 生きている問診のある受付を取り消す | 409 `encounter-has-records`（`remainingRecordKinds` に `questionnaire`） |
| 1つの受付に2つ目の問診を作る・結び付ける | 409 `encounter-has-questionnaire`。同時の2件は受付の行のロックで1件ずつ進み、片方は 409 |
| 「アレルギー：なし」と書き写した | アレルギーの台帳は変わらない。台帳が「未確認」のまま（HZ-401 系）。画面は申告と記録を分けて出す |
| アレルギー・服用中の薬を書き写していない（答えの行がない） | 読みの応答の `unansweredStandardKinds` に入る。画面は「未入力」と出し、「なし」と見せない（14節） |
| 管理栄養士が書き込む | 403。拒否の記録 |
| 管理者が問診を読む | 403 |
| 別の医療機関の受付・問診・画像・項目 | 404（存在しないと同じ本文）。行単位のセキュリティで読めない |
| 項目の答えの形を変えようとした | 400 `questionnaire-item-immutable-field`。DB のトリガーも拒む |
| 部品が想定外の例外を出した（不具合） | 500 にせず 422 `questionnaire-image-unreadable` とし、ログに例外の型だけを出す（バイト列を出さない）。部品の不具合は試験で見つけて直す（ADR-0054 の見直す条件）。ただし、再帰の深さによるスタックの溢れ（.NET では捕まえられない）・宣言値どおりの確保による記憶の枯渇・位置の進まない繰り返しは、この扱いで受け止められず、本体のプロセス（すべての医療機関の診療）を止める。これらは捕まえるのでなく、3.3 の部品の性質で起きない形にし、QI-27 の変異の試験で確かめる |
| 細工した画像（循環する EXIF の IFD、長さ 0 の区画の連続、宣言した長さが巨大なチャンク、SOS の大量の繰り返し）を、乗っ取られた端末から、または患者が渡したファイルとして添付した | 3.3 の部品の性質（再帰なし、宣言値で確保しない、位置が必ず進む、数の上限）で、入力の長さに比例した時間と記憶で 422 `questionnaire-image-unreadable` か、落とした後の画像になる。本体は止まらない（QI-27） |

## 10. 医療機器プログラムの見通し

問診は患者の申告の記録と表示で、判定・計算・推奨をしない。申告と記録の突き合わせ（「記録と違う」の印）も作らない（3.6）。画像の文字の読み取り・AI による要約は作らない（作るときは ADR-0054 の条件4に当たり、ADR-0007 の分離も検討する）。以上により、医療機器プログラムに当たる部品を含まない（ADR-0007）。

## 11. 書き出し・取り込み・復元

- 復元：画像は DB にあるので、DB のバックアップと復元にそのまま入る（別の保存先の一致を確かめる手順は要らない）。バックアップが画像の分だけ大きくなる（3.2 の見込み）。
- 書き出し（`tenant-export.md` に実装の PR で節を足す。版は実装の時点の main の次）：
  - 項目の種類（`reception/*.ndjson`）：`questionnaire_item`・`questionnaire_item_change`・`questionnaire`・`questionnaire_change`・`questionnaire_link`・`questionnaire_unlink`・`questionnaire_entry_version`・`questionnaire_answer`・`questionnaire_image`（付帯の項目。`sha256`・`originalSha256` は16進の文字）・`questionnaire_image_removal`・`questionnaire_confirmation`。`questionnaire_state` は書き出さず、変更の最大の番号から作り直す（予約の状態 `appointment_state` と同じ）。
  - 取り除きの行は `reasonKind`・`reason`・`disposition`・`imageSha256` を、画像の行は `transferredFromImageId`・`transferredFromReason` を持つ。
  - 画像のバイト列は `reception/questionnaire_image_content/<imageId>` に1枚1ファイルで置く（名前は画像の ID だけ）。目録の `files` に、項目の種類 `reception.questionnaire_image_content`・大きさ・SHA-256 の行を1枚ごとに足す（NDJSON の件数の行と別の種類の行。目録の形の変更は `tenant-export.md` 5.2 に書く）。書き出しは1枚ずつ流し、全部を記憶に読まない。
- 取り込みで確かめること（どれかに反したら全体を取り消す。lessons の「元の入口の検査を取り込みにも当てる」（PR #734）のとおり、画像の受け取りの確かめを取り込みにも当てる）：

| 確かめること | 拒む符号（案） |
| --- | --- |
| 画像の行ごとにちょうど1つのファイルがあり、目録にないファイル・行のないファイルがない | 既存の目録の符号 |
| ファイルの大きさが 1〜5 MiB で、行の `byteSize`・`sha256` と同じ | `reception.questionnaire_image_mismatch` |
| ファイルに `Zero.ImageFiles` を当てて拒否にならず、出力が入力と同じ（落とす区画がない）で、形式・幅・高さ・向きが行と同じ | `reception.questionnaire_image_not_sanitized` |
| 変更の番号が問診ごとに1から飛びなく続き、中身の行の種類と合う（DB の外部キーも拒む） | `reception.questionnaire_change_chain_broken` |
| 結び付けの患者が受付の患者と同じ。アプリが、何かを書く前に書き出しの受付の行と照らして拒む（同じスキーマの複合の外部キーも拒むが、それに任せない。`tenant-export.md` 20節の「取り違えの経路は DB が守るものでもアプリで先に確かめて規則の符号を出す」。PR #933 のコードレビュー M1）。結び付けの受付が書き出しにない | `reference.patient_mismatch`（既存）・`reference.missing` |
| 取消・確かめの `linkId` が同じ問診の結び付けを指し、その `encounterId`・`patientId` が指す結び付けと同じ | `reference.missing`・`reference.patient_mismatch` |
| 1つの受付に生きている問診が2つない。取り消した受付に生きている問診がない | `reception.questionnaire_duplicate_live`・`reception.questionnaire_on_cancelled_encounter` |
| 書いた職員（`createdBy`・`changedBy`・`linkedBy`・`unlinkedBy`・`enteredBy`・`attachedBy`・`removedBy`・`confirmedBy`）が実在し、その時点で `questionnaire.import` を持ち、`confirmedProfession` が時点の職種から 5.6 の規則で決まる値と同じ（時計のずれの幅の間に持っていた職種の組を1つずつ見て、要る操作を許し、その値になる組があればよい。#1634、`tenant-import-retry.md` 7.2節） | 既存の職員の実在の符号、`role.not_held_at_time`、`reception.questionnaire_profession_mismatch` |
| 確かめが取り消した結び付けを指していない・結び付けより前の番号を指していない・問診の最後の変更の番号を超えない | `reception.questionnaire_confirmation_invalid` |
| 取り除きの `reasonKind`・`reason`・`disposition` の組が 5.5 の CHECK に合う。移した画像（`transferredFromImageId` あり）は、`wrong_patient` で取り除いた画像を指し、`sha256`・`originalSha256`・形式・画素・向き・バイト列が元の画像と同じで、1枚の元の画像から移した画像が1つまで（DB の外部キー・部分の一意の索引も拒む） | `reception.questionnaire_image_transfer_invalid` |
| 答えの文字・自由記述、直した理由（`questionnaire_entry_version.correction_reason`）、取消の理由（`questionnaire_unlink.reason`）、取り除きの理由（`questionnaire_image_removal.reason`）、項目の名前（`questionnaire_item.name`・答えの `itemName`）の長さと制御文字（API の境界と同じ検査。DB の CHECK が長さしか見ない列も、取り込みで同じ確かめを当てる） | 既存の書式の符号 |

- 標準の形（NFR-037）：FHIR の QuestionnaireResponse（入力）と DocumentReference（画像）への変換は、後続のチケット（`fhir-interchange.md` に足す）。今は医療機関の書き出しの独自の形だけ。

## 12. どう確かめるか

### 12.1 受入テストの観点（`qa` が実装より先に書く。名前に `QI-xx` と受入条件を入れる。実DB）

取り違え・外から来るファイル・失敗したときの扱いを先に置いた。

| 番号 | 確かめること |
| --- | --- |
| QI-01 | 【患者の照合】作成・結び付け直し：P1 の受付に P1' の `patientId` で作る・結び付けると 409 で何も書かず（問診・変更・結び付けの件数が変わらない）、拒否の記録が残る（REQ-204 の4、HZ-113 の形）。DB に直接、受付と違う患者の結び付けの行を入れると外部キーが拒む |
| QI-02 | 【患者の照合】添付・入力・確かめ・取り除き・取消・画像の読み・履歴の読み：本文（クエリ）の `patientId` か `encounterId` が今の結び付けと違うと、それぞれ 409 で何も書かず、画像のバイト列を返さず、拒否の記録が残る |
| QI-03 | 結び付けの取消（REQ-102 の6）：P1 の受付から理由つきで取り消すと、取消の行（職員・日時・理由）が残り、P1 の受付の読みに中身が出ず `unlinkedFromThisEncounter` だけが出る。P1 の患者の問診の一覧に出ない。P1 の `patientId`・`encounterId` で画像を読むと 409。理由なしは 400。P2 の受付に結び付け直すと、P2 の読みに同じ画像・入力が出て、確かめは `unconfirmed`。履歴の前の結び付けに P1 の識別子が出ない |
| QI-04 | 外から来るファイル：PDF・GIF・HEIC の見本、JPEG の印だけの途中で切れたファイル、EOI の後に ZIP をつないだ JPEG、IEND の後にバイトのある PNG、CRC の誤った PNG、`acTL` のある PNG、SOF3（可逆）の JPEG、高さ 0 の JPEG、1辺 10,001 画素の PNG、5 MiB＋1 バイト（`Content-Length` あり・なしの両方）、空の本文を送ると、それぞれ決めた符号（415・422・413・400）で拒まれ、**問診の変更の番号・画像の件数・受付の状態が変わらない**（REQ の「受付と問診は変わらない」）。拒否の監査が残る。問診のない受付へ 6.2a の口で送ったときも同じ符号で拒まれ、問診・変更・結び付け・状態・画像の件数が変わらず、読みは `questionnaire: null` のままで、その受付を取り消せる。 |
| QI-05 | DB の守り：`zero_app` で、大きさ・ハッシュの違う中身の行、中身の行のない画像（コミットで拒む）、変更の番号の飛び・重なり、種類の違う変更を指す中身の行、取り消した結び付けへの確かめ、前の結び付けの取消のない2つ目の結び付け、`presence` を NULL にした `presence` の答え・`text` を NULL にした `text` の答え、答えの形の違う項目を指す答え、取り除きの `reason_kind` が NULL・`wrong_patient` で `disposition` が NULL・`unreadable` で `disposition` あり・`other` で `reason` が NULL の行、`transferred_from_image_id` だけあって `transferred_from_reason` が NULL の画像、`unreadable` で取り除いた画像・`sha256` の違う画像を元にした移した画像、同じ元の画像からの2つ目の移した画像、の INSERT が拒まれる。どの表の UPDATE・DELETE も拒まれる（状態の行は `+1` だけ、項目は名前・順・有効・`revision` だけ） |
| QI-06 | 付帯の情報を落とす：EXIF（位置・小さな見本の画像・向き 6）・XMP・ICC・COM つきの JPEG を添付すると、保存したバイト列にそれらがなく、向き 6 だけを持つ最小の APP1 があり、保存したバイト列に `Inspect` を当てると同じバイト列が返る。見本の画像つきの JFIF の APP0 は見本のない長さ 16 の APP0 に組み直され、JFXX の APP0 は落ちる。APP0 のない（APP1 の EXIF だけの）向き 6 の JPEG では、向きの APP1 が SOI の直後に入る。長さ 14 でない APP14 は 422。`tEXt`・`iCCP`・`eXIf` つきの PNG も落ちる。パレットの PNG の `tRNS` は残り、長さの合わない `tRNS`・色の種類 6 の `tRNS` は 422。`sha256` は保存したバイト列の、`originalSha256` は受け取ったバイト列の値 |
| QI-07 | 一時ファイル：上限に近い画像と上限を超える画像を送る間・後に、一時フォルダにファイルが増えない。受け取りの口のコードに `IFormFile`・`ReadFormAsync`・`EnableBuffering` がない（構造の試験） |
| QI-08 | 確かめ（REQ-102 の4）：看護師が確かめると職員・日時・職種 `nurse` が残り、状態が `confirmed`。その後に入力を直す・画像を足す・取り除くと `changed-after-confirmation`。古い `expectedChangeNumber` で確かめると 409 で確かめが残らない。中身のない問診の確かめは 409 |
| QI-09 | 1つの受付に問診は1つ：2つ目の作成・結び付けは 409 `encounter-has-questionnaire`。同じ受付への同時の2件の作成で、片方だけが入る。生きている問診のある受付の取消は 409（`remainingRecordKinds` に `questionnaire`）、取り消した後は受付を取り消せる |
| QI-10 | 冪等：作成・添付・入力・確かめ・取り除き・取消・結び付け・画像の移しのそれぞれで、同じ `requestId` の送り直しは 200 で1件だけ、中身違いは 409、同じ `requestId` を別の問診（別の受付）に送ると 409（同時に送っても 500 にならない）。取消の送り直し（6.7 の3）：1回目の取消の後（今の結び付けがない）に同じ `requestId`・同じ本文で送ると 200 で1回目の取消の番号を返し、取消の行・変更の番号・監査の行が増えない。取消の後に P2 の受付へ結び付け直した後に、P1 の `patientId`・`encounterId` のまま送り直しても 200 で取消の番号だけを返し、応答に P2 の受付・患者・問診の中身がない。理由・`disposition`・`encounterId`・`patientId`・`expectedChangeNumber` のどれかを変えた送り直しは 409 `request-id-reused`。同じ取消を同時に2つ送ると、取消の行は1つで両方が 201・200。取消の後に、添付・入力の送り直しは 409 `questionnaire-unlinked`（6.7 の最後） |
| QI-11 | 同時の変更：同じ `expectedChangeNumber` の入力を2つ同時に送ると片方だけが入り、もう片方は 409 `questionnaire-changed`。取消と入力を同時に送ると、取消の後の入力は 409 `questionnaire-unlinked` |
| QI-12 | 申告と記録の分離（REQ-102 の3・5）：「アレルギー：あり」「服用中の薬：あり」を入力・確かめても、Patients のアレルギー・服薬の台帳の件数と版が変わらない。読みの応答に `provenance: "patient-reported"` がある。Reception の問診の手順のコードから Patients の書き込みの口への参照がない（構造の試験） |
| QI-13 | 入力（REQ-102 の2）：項目ごとの答えと自由記述が版で残り、前の版が変わらない。項目の名前を後で変えても過去の版の `itemName` は変わらない。使わなくした項目は新しい問診で 400、今の版にある項目は持ち越せる。答えの形の違い・長さ・制御文字は 400 |
| QI-14 | 部品の構造（ADR-0054 の決定3）：`Zero.ImageFiles` のアセンブリの型・メンバーの参照が許す一覧の中だけ、P/Invoke がない、`AllowUnsafeBlocks` が真でない、プロジェクトの参照・パッケージの参照が空（LR-13 と同じ形）。一覧の外の参照を1つ足すと落ちることを、壊して確かめる |
| QI-15 | 配信：7.3・7.5・7.6 の中身の口の見出しがそろう（CSP に `frame-ancestors 'none'` を含み、`X-Frame-Options: DENY` も残る）。`Content-Type` は行の値だけで、要求の `Accept` に左右されない。応答の `Content-Disposition` に患者の情報がない |
| QI-16 | 権限：REQ-701 の表のとおり（医師・看護師・医事職員は書き込み、管理栄養士は読むだけ（書き込みは 403 と拒否の記録）、管理者は項目の管理だけ（問診の読みは 403））。結び付いていない問診の一覧・移す先を待つ画像の一覧（7.6）とその中身・画像の移しは書き込みの権限の職員だけ（管理栄養士は 403） |
| QI-17 | 医療機関の分離：別の医療機関の受付・問診・画像・項目は 404、行単位のセキュリティで読めない（REQ-703、NFR-015 の1）。画像の中身の表も同じ |
| QI-18 | 監査とログ：8節の符号が対象・患者IDつきで残り（患者ごとの問診の一覧と履歴の読みの `patient.viewed` も、対象の種類つきで残る）、6.3 の拒否の監査は、要求の途中で接続を切っても残り、監査の行に入力・理由・拒否の符号がない。上の試験の操作のログに、氏名・入力・理由・画像のバイト列・元のファイルの名前がない |
| QI-19 | 書き出し・取り込み（11節）：問診（結び付け直したもの、画像を取り除いたもの、確かめた後に変えたものを含む）が往復し、画像のバイト列が同じ SHA-256 で戻る。細工した書き出しを、何も書かずに拒む（件数とハッシュ値を書き直して目録の確かめを通した上で）：(q-a) 画像のファイルを EXIF つきに差し替えた、(q-b) 画像のファイルを PDF に差し替えた、(q-c) 結び付けの `patientId` を同じ医療機関の別の患者にした、(q-d) 変更の番号を1つ飛ばした、(q-e) 確かめを取り消した結び付けに向けた、(q-f) 確かめた職員を、その時点で看護師・医事職員・医師のどれでもない職員にした、(q-g) 1つの受付に生きている問診を2つにした、(q-h) 移した画像の `transferredFromImageId` を `unreadable` で取り除いた画像に向けた、(q-i) 移した画像のバイト列を元の画像と違う（確かめは通る）画像に差し替えた |
| QI-20 | 通し（`web/e2e/` の CASE-04 の場面3・4）：医事職員が P4 の受付に問診票と結果票の画像を添付し、項目を書き写す。看護師が確かめる。医師の診察画面に「患者の申告」として出て、確かめた看護師・日時が分かる（CASE-04-R3）。P1 の画面には出ない |
| QI-21 | 順番を変えても成り立つか（`design-and-verification.md` 3.5。種を固定）：作成・添付・入力・確かめ・取り除き（理由の種類も乱数）・取消・結び付け直し・取り除いた画像の移し・別の患者の受付を開く、を乱数で並べた列を流し、操作ごとに「今の結び付けの患者の読みにだけ中身が出る」「取り消した結び付けの患者の読みに中身が出ない」「`wrong_patient` で取り除いた画像の中身が、どの患者の照合の口からも返らない」「移した画像は移す先の患者の読みにだけ出る」「確かめの状態が 5.7 の規則と一致する」「変更の番号が飛ばない」を確かめる |
| QI-22 | 別の患者のものとして取り除いた画像（必須の危険。13節）：P1 の問診に2枚添付し、1枚を `wrong_patient` で取り除くと、P1 の照合で配信すると 409 `questionnaire-image-misfiled` で中身を返さず閲覧の記録が増えない。P1 の読みの `images` に出ず `misfiledImageCount` が1、履歴に取り除いた職員・日時・理由の種類だけ。P1 の問診を取り消して P3 の受付に結び付け直しても、P3 の照合でも 409。`unreadable` で取り除いた画像は P1 の照合で返る（履歴で見る）。7.6 の一覧に出て、元の問診・受付・患者・診療日が応答にない。P2 の受付の問診へ移すと、P2 の読みに出て、配信したバイト列の SHA-256 が元と同じ。P1 の読み・履歴・配信には出ず、P1 の履歴は `transferred: true` だけ、P2 の履歴に P1 の識別子が出ない。P1 の変更の番号・確かめの状態は移しで変わらない。P2 の確かめは外れる。移した後は 7.6 の一覧から消え、もう一度移すと 409、同時に2つの受付へ移すと片方だけ。`unreadable` の画像・別の医療機関の画像を移すと 404（同じ本文）。移す先の照合の食い違いは 409 で何も書かない。同じ問診へ移し直せる。DB で `unreadable` の取り除きを指す移した画像の INSERT が拒まれる（QI-05） |
| QI-23 | 未入力を「なし」と読まない（HZ-401 の型。13節）：入力の版がない問診で `unansweredStandardKinds` が4つ。`chief_complaint` だけ答えた版で `allergies`・`current_medications` が入り、`answers` にそれらの行がなく、`presence: "no"` の答えもない。`allergies` を `no` と答えた版では入らない。項目を使わなくした医療機関でも、答えがなければ入る。画面の試験（画面の節を足すときに足す。16節の9）：答えの行がない標準の項目を「未入力」と出し、「なし」の文字を出さない |
| QI-24 | 診察の後の変更（HZ-408 の型。13節）：受付済みで添付した問診は `changeTiming: "none"`。診察を始めた後に入力すると `after-examination-started`、記録を確定した後（受付が診察終了）に添付すると `after-examination-finished`。`lastChangedAt`・`lastChangeKind` が最後の変更と同じ。確かめは `changeTiming` を変えない。自動の読み直しの口：人の口の応答の `openToken` で 200 で同じ応答（`openToken` は null）、印なし・別のセッション・別の職員・別の患者・別の受付・改ざん・寿命切れの印で 403 `refresh-not-opened`、閲覧として残らず拒否が残る。画面の試験（画面の節を足すときに足す。16節の9）：医師が診察画面を開いた後に医事職員が問診を入力すると、医師の画面が開き直さずに問診と「診察を始めた後に変わった」を出す |
| QI-25 | 結び付いていない問診の結び付け直しの照らし（13節の残る危険）：先の受付の患者と本文の `patientId` が違えば 409（QI-01）。同じ医療機関の別の患者の受付に、その患者の `patientId` で結び付け直すとサーバーは通す（照らせないことを試験で示す）こと、そのとき確かめが `unconfirmed` から始まること。画面の試験（画面の節を足すときに足す）：結び付け直しの確かめの面に、先の受付の患者の帯と問診の画像が同時に出る |
| QI-26 | 【患者の照合】画像の中身の口でのパスの問診と画像の結び付き（6.9。PR #900 のセキュリティのレビュー S1）：(a) P1 の問診・P1 の照合のまま、7.3 の `imageId` に P2 の問診の画像の ID を入れると 404。バイト列を返さず、`questionnaire.image_viewed` が増えない。本文は存在しない画像の ID のときと、追跡の ID を除いて同じ（`BodiesEqualIgnoringTraceId`）。(b) 結び付いていない問診のパスで、7.5 の中身の口に結び付いている問診の画像の ID（`wrong_patient` で取り除いたものも含む）を入れると 404 で、`questionnaire.unlinked_viewed` が増えない。(c) 結び付いている問診のパスで 7.5 の中身の口を呼ぶと 404。(d) 別の医療機関の画像の ID でも同じ本文の 404。(e) 変異：画像を ID だけで引く（パスの問診との照らしを外す）形に壊すと、(a)〜(c) が落ちることを実装の PR で確かめる |
| QI-27 | 部品の細工した入力への耐性（3.3 の「外の者が選んだバイト列に耐える性質」。PR #900 のセキュリティのレビュー S2。`design-and-verification.md` 3.5 の種を固定した乱数の形）：正しい見本の JPEG（ベースライン・順次表示・EXIF つき）と PNG（パレット・カラー）に、固定した種（試験の名前に書く）の `System.Random` で、ビットの反転・途中での切り詰め・長さの欄の書き換え（0、1、最大値、残りより1多い値）を当てた入力を数千件流し、どの入力でも `InspectedImage` か `ImageRejection` が返り、ほかの例外が出ず、1件ごとに決めた時間（例：1秒）の中で終わる。落ちたときは種と入力の番号を出す。名指しの細工：EXIF の IFD の次の位置を自分に向けた（循環する）もの、IFD の項目の数を 65,535 にしたもの、長さ 2（中身 0）の APP 区画を数十万並べたもの、宣言した長さが 2^31−1 のチャンク、SOS を数万並べたもの、PNG のチャンクを 10,001 個並べたもの。どれも 422 か落とした後の画像で、確保した記憶が入力の長さに比例する範囲に収まる。部品の繰り返しで位置を進めない形に壊すと、この試験が時間切れで落ちることを実装の PR で一度確かめる |
| QI-28 | 結び付いていない問診の口（7.5。PR #900 のコードのレビュー R4）：一覧と中身が、前の患者・受付・診療日を返さない。既定で `set_aside` を出さず、`includeSetAside=true` で出る。中の `wrong_patient` の画像の中身を返さない。一覧・中身・画像の読みで `questionnaire.unlinked_viewed` が患者IDなしで残る。取消と結び付け直しの間で止まった問診（9節）が一覧に残り、結び付け直すと一覧から消える。管理栄養士は 403 |
| QI-29 | 確かめの項目と履歴の版（17.14。PR #904 のコードのレビュー M3。13節の「確かめた後に変わった内容」「同じ職員」「未入力」「処方の申告のなし」の行）：(a) `confirmedEntryVersionNumber`：版1を保存 → 画像を添付 → 確かめ → 版2を保存、の問診で 1。版のない（画像だけ）問診の確かめで null。前の結び付けの間に保存した版を持ったまま結び付け直し（6.7。入力は引き継がれる）、版を足さずに確かめた問診で、その版の番号（結び付け直しで入力は消えないので、前の結び付けの版も数える）。`confirmedEntryEnteredBy` がその版の入力の職員。(b) `confirmedByAlsoChanged`：看護師 A が確かめた後、A が書き写しを直して確かめ直す／A が画像を取り除いて確かめ直す／A が `wrong_patient` の画像を移して（6.10）確かめ直す、の3つで true。別の職員 B がそれらをして A が確かめ直すと false。A が画像を添付しただけ（ファイルから）で確かめ直すと false。A の変更が前の確かめより前だけのとき false。前の確かめがなく、結び付けた後に A が書き写して A が確かめると true、結び付け直した問診で前の結び付けの間に A が書き写していても数えない。B が画像を取り除いた後、同じ番号を A が先、B が後に確かめたとき、今の確かめは B の行（`confirmed_at` が最後）で、前の確かめは A の行でなくそれより小さい番号の行なので、B の取り除きが範囲に入り true（同じ番号の確かめで範囲が空にならない。5.7） (c) `confirmedStandardAnswers`：いつも `allergies`・`current_medications` の2つ。確かめた版にアレルギー「あり」、今の版が「なし」のとき、`allergies` が `answered: true`・`presence: "yes"`（今の版の値 `"no"` でない）。確かめた版でアレルギーの答えの行がないとき `answered: false`・`presence: null`（「なし」でない）。画像だけの確かめで2つとも `answered: false`。`unconfirmed` で null。自動の読み直しの口（`…/refresh`）の応答も同じ値 (d) 履歴：`changes` の `kind` が、ファイルから添付した画像は `image_attached`、移した画像は `image_transferred`、ほかは DB の種類のまま。`confirmed` の種類の変更の行がなく、確かめは `confirmations` に番号つきで出る（同じ `changeNumber` の行が `changes` に2つない）。各版の `unansweredStandardKinds` がその版の答えから決まる（版1で `allergies` を答え版2で外すと、版1は含まず版2は含む。今の版の値を返さない） (e) 読みの `lastChangeKind` が、移した直後に `image_transferred` (f) 職員の項目（`linkedBy`・`enteredBy`・`attachedBy`・`confirmedBy`・`confirmedEntryEnteredBy`・履歴の `by`・`confirmedBy`）が `{staffId, displayName}` で、`staffId` が操作した職員 (g) `kind` を `image_transferred`・`confirmed` にした `questionnaire_change` の行の INSERT が CHECK で拒まれる（表示用の種類を DB に足していないこと。QI-05 と同じ形） |

画面の側の確かめ（「画面の節を足すときに足す」としたもの）は 17節に足した：QI-20 が使う要素は 17.13、QI-23 の画面の試験は V-QI-02、QI-24 は V-QI-04、QI-25 と、移す先・結び付け先の患者の帯と画像の並びは V-QI-08、遅れて届いた応答を捨てる試験（HZ-006・HZ-007）は V-QI-05 と 17.10。

### 12.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空データでアプリを起動し、CASE-04 の場面3・4をブラウザでなぞる（1366×768 と 1920×1080）。手元で作った架空の問診票の JPEG（端末のカメラの縦の写真の形：向き 6）・PNG を添付し、向きが正しく出ること、確かめの状態が変わることを見る。
- `curl` で 12.1 の QI-04 の見本を送り、応答の符号と、DB の件数が変わらないことを見る。5 MiB を超える本文を `Content-Length` なし（分割の転送）で送り、413 で止まることを見る。
- psql で `zero_app` として、ハッシュの違う中身の行・受付と違う患者の結び付けの INSERT が拒まれることを見る。
- 保存した画像を `exiftool` などの道具がある環境なら当て、位置の情報が残っていないことを見る（道具がなければ、試験 QI-06 の結果で代え、「確かめていないこと」に書く）。
- 上の操作のログに氏名・入力・ファイルの名前が出ていないことを見る。

## 13. 危険事象（`hazards.md` に実装の PR で書く）

番号は **HZ-601〜699 の新しい領域「問診の取り込みと患者の申告」** の、HZ-601 から振る（PR #904 で決め直した）。最初の版は「HZ-501〜599 の次の空き」としていたが、`hazards.md` の領域の表は HZ-501〜599 を「検査の指示・栄養指導の依頼・検査結果の取り込みと照合」に割り当てていて（HZ-501〜507・510〜514・520〜524 を使用）、`hazards.md` の「書き方」は百の位を1つの領域に割り当てる。問診は受付（HZ-101〜199）とも検査とも違う領域で、HZ-1xx は同時に進むチケット（#545 の HZ-157〜166、会計連携の HZ-129・130）が番号を取り合っている。2026-12-17 の時点で HZ-601〜699 は `docs/` のどこにも使われていない（`git grep "HZ-6[0-9][0-9]"` が何も返さない）ので、ここを問診に割り当てる。ほかの設計メモが「HZ-5xx に足す」と書いているのは、M3 の危険事象を仮にまとめた呼び名で、問診はそれに従わない。

`hazards.md` への書き方の案（実装の PR で書く。この案のとおり、実装の PR #933 で HZ-601〜619 を下の表の上から振り、レビューで見つかった危険事象を HZ-620〜624 として足した。臨床安全の必須 M3）：

- 領域の表に行を足す：「| HZ-601〜699 | 問診の取り込みと患者の申告（問診票の画像の添付、書き写し、確かめ、結び付けの取消・結び付け直し、別の患者の画像を移す、申告の表示） | REQ-102、REQ-204 の4、REQ-205（申告と台帳の分け）、NFR-036 の4、`questionnaire-intake.md`（#546）、ADR-0054 |」
- 節「## 問診の取り込みと患者の申告（HZ-601〜699）」を、HZ-501〜599 の節の後に置き、下の表の行を上から HZ-601・602…と振る。
- 下の表で既にある番号に結び付ける行（未入力 → HZ-401、診察の後の変更 → HZ-408、遅れて届いた応答 → HZ-006・HZ-007）は、HZ-6xx の行を足したうえで、結び付け先の行の「関わる危険事象」にも書く（片方だけにしない）。
- 実装の PR の時点で HZ-601〜699 が別の領域に使われていたら、`hazards.md` の「書き方」のとおり、次の使っていない百の位を割り当て、この節の番号の文を同じ PR で直す。

| 危険事象 | 対策 | 確かめる試験 |
| --- | --- | --- |
| 問診（画像・入力）を別の患者の受付に結び付ける・別の患者の画面から書く | 6.1 の照合、5.3 の複合の外部キー、14節の帯と画像の並び、遅れて届いた問診・画像の応答を捨てる（7.3。HZ-006・HZ-007） | QI-01・QI-02・QI-20・V-QI-05（遅れて届いた問診・画像・書き込みの応答を捨てる。17.10）・V-QI-01（見比べる患者と画像の枠が同時に見える） |
| 画像の中身の口のパスに、開いている問診と別の問診（別の患者）の画像の ID を入れ、照合を通したまま別の患者の画像を読む・閲覧の記録が別の患者に付く。結び付いていない問診の口から、照合なしに結び付いている患者の画像を読む | 6.9・7.3・7.5 の、`(tenant_id, questionnaire_id, image_id)` の組で引く照らしと、存在しない ID と同じ 404 | QI-26 |
| 2人分の問診票を取り違えてスキャンし、画像の中身が受付の患者と違う | 添付の直後の表示で見比べる（14節）、確かめ（6.5）、取り除き・移し・取消（6.6・6.10・6.7）。**残る危険**：サーバーは画像の中の氏名を照らせない。看護師が確かめるまでの間に医師が読みうる。確かめの状態を読みの先頭に出す（14節） | QI-03・QI-08・QI-20・V-QI-01・V-QI-03 |
| 確認済みにする窓で、見ていない画像（画像の枠に一度も出ていない2枚目以降、窓を開いた後に添付・移された画像）まで確認済みにする。別の患者の画像に「確認済み」が付き、医師が別人のアレルギー・服薬の申告で処方を判断する（上の行の残る危険の守りが、見ていない画像には効かない）。PR #904 の臨床安全のレビュー S1 から | 画面は、開いた回の中で画像の枠に出した画像の ID を覚え、生きている画像のうちまだ出していないものがあれば、確認済みにする窓のチェックを押せなくし、「確認済みにできない理由：まだ見ていない画像があります（2枚目）。」を出す。409 の後に生きている画像の集まりが変わっていれば（添付・取り除き・移した）、チェックを外し、新しい画像を画像の枠で見るまで押せなくする（17.7）。**残る危険**：画面に出たことは、職員が画像の氏名を読んだことを保証しない。どの画像を出したかは画面だけが知り、サーバーは確かめの要求に「見た画像」を照らさない（`expectedChangeNumber` で、窓を開いた後の変更だけを止める） | V-QI-06（画像2枚で1枚目だけ見たとき押せない、409（画像の添付）の後にチェックが外れ新しい画像を見るまで押せない） |
| 結び付けの取消の後、前の患者に申告・確かめが残る。結び付け直しで確かめが引き継がれる | 5.7・6.7 の4・6.9 | QI-03・QI-21 |
| 束に1枚だけ混ざった別の患者の問診票を取り除いた後、その画像が前の患者の画面（履歴・配信）に残り、医師が前の患者の過去の申告として読む。本来の患者の受付へ移せず、本来の患者の申告（アレルギーなど）がカルテから漏れる（HZ-528 と同じ型を画像1枚の単位で） | 取り除きの理由の種類 `wrong_patient` の画像は、その問診の側（どの結び付けでも）で中身を返さない（5.5・6.9）。患者を持たない一覧（7.6）から、DB の中身のまま正しい受付の問診へ移す（6.10）。移すと移す先の確かめが外れる。**残る危険**：取り除くときに理由の種類を誤る（`other` を選ぶ）と、中身は前の患者の履歴に残る。画面は、取り除きの理由の最初の選択肢を「別の患者のもの」にし、種類ごとの結果（「この患者の画面から開けなくなります」）を示す（14節） | QI-05・QI-19・QI-21・QI-22 |
| 7.6 の一覧から、取り除いた画像を別の患者の受付へ移す（移す先を選び誤る） | 移す先の照合（6.10 の2）、移す先の帯と画像の並び（14節）、移した後に確かめが外れる。**残る危険**：サーバーは画像の中の氏名を照らせない | QI-22（照合と確かめが外れること）・V-QI-08（移す先の患者の枠と画像が窓の中で同時に見える、一覧に前の患者が出ない） |
| 結び付いていない問診（7.5）を、別の患者の受付へ結び付け直す | 先の受付の照合（6.7。本文の `patientId` と先の受付の患者が同じことだけ）、先の受付の患者の帯と画像の並び（14節）、結び付け直すと確かめが `unconfirmed` から始まる。**残る危険**：取り消した問診は患者を持たないので、先の受付を選び誤ってもサーバーは照らせない | QI-01・QI-25（照らせないことを示す）・QI-28（一覧と中身が前の患者を出さない）・V-QI-08（結び付け先の患者の枠と画像が窓の中で同時に見える、結び付けた後は「未確認」） |
| 結び付いていない問診・移す先を待つ画像を誰が読んだかが、患者ごとの監査の検索に出ない | 閲覧の記録 `questionnaire.unlinked_viewed`・`questionnaire.misfiled_image_viewed`（患者IDなし、対象は問診・画像）を残し、対象から取消の行・取り除きの行を辿れる。**残る危険**：患者IDで検索するだけでは出ない。検索で辿る扱いは本番前に決める（16節の13） | QI-18・QI-28 |
| 書き写していない（未入力の）アレルギー・服用中の薬を、医師が「申告なし」と読み、アレルギーのある薬を処方する（HZ-401 の「未確認」が「なし」に見えるのと同じ型。HZ-401 に結び付ける） | 答えの行がない標準の項目を、読みの応答の `unansweredStandardKinds` でサーバーが示す（5.7・6.9）。画面は「未入力」と出し、「なし」と見せない（14節） | QI-23・QI-29（履歴の版ごとの `unansweredStandardKinds`、確かめた時点の `confirmedStandardAnswers` の `answered: false`）・V-QI-02（書き写しの面・確認済みにする窓・X のまとまり・処方の申告の行で「未入力」と出し「なし」を出さない） |
| 診察を始めた後・記録を確定した後に添付・入力・確かめ直しされた問診を、開いたままの診察画面に出ないまま、医師が申告「アレルギー：あり」を読まずに処方・確定する（HZ-408 の型。HZ-408 に結び付ける） | 6.2 は受付の状態を問わず添付を許す（診察の後の添付も要る）。代わりに、読みの応答に `changeTiming`（診察を始めた後・診察終了の後に変わったか）と `lastChangedAt` を持たせ（5.7）、開いたままの画面を ADR-0032 の契機（60秒ごとなど）で、`openToken` つきの自動の読み直しの口で読み直す（6.9）。画面は、診察を始めた後に問診が変わったことを示す（14節）。**残る危険**：記録を確定した後に足された問診は、確定した記録の判断に入っていない。確定の後の変更を医師に知らせる仕組み（未読の印など）は作らない（16節の10） | QI-24・V-QI-04（開き直さずに X のまとまりと処方の申告の行に出る）・V-QI-11（まとまりが最も高い状態でも予診の値が押し出されない） |
| 確かめた後に変わった内容を「確かめ済み」と読む | 3.5・5.7・`expectedChangeNumber`。変更ありは「未確認（変更あり）」と出し、確認済みの時点と今を並べた表（変わった項目だけ、アレルギー・服用中の薬が先頭）を出す（17.6）。確かめた時点の版・値はサーバーが決める（`confirmedEntryVersionNumber`・`confirmedStandardAnswers`。7.2） | QI-08・QI-11・QI-29（確かめた時点の版と値）・V-QI-03 |
| 書き写した職員・確認済みのあとに書き写しを直した・画像を取り除いた・画像を移した職員が自分で確かめ、確かめの独立性が低いことを医師が読めない（PR #904 の臨床安全のレビュー R1） | 止めずに「書き写しと同じ職員」の印で見せる（17.6）。確かめた後の印はサーバーが決める `confirmedEntryEnteredBy`・`confirmedByAlsoChanged`（移した画像は DB の `image_attached` のうち `transferred_from_image_id` のある画像で数える。5.7・7.2） | QI-29（取り除き・直し・移しの3つで true、別の職員・添付だけ・範囲の外で false）・V-QI-09 |
| 「アレルギーなし」の申告を記録と取り違える・申告で記録が変わる。処方の面で申告の「なし」を読み、台帳の「未確認」を問い直さずに処方する（HZ-401 の型） | 3.6・14節。処方の面の申告の行は、台帳の文と別の形で、「なし」を確認の状態にかかわらず出さない（17.9） | QI-12・QI-29（確かめた時点の「あり」を今の「なし」と別に返し、自動の読み直しの応答にもある）・V-QI-04（処方の申告の行に「なし」が出ない。「あり」から「なし」に変わったときは前の値つきで出る） |
| 壊れた・細工したファイルで ZERO が止まる・記録が変わる・一時ファイルが残る・ブラウザで別の物として動く | 3.3（バイト列は外の者が選べる前提で、部品の「外の者が選んだバイト列に耐える性質」）・6.3・7.3 | QI-04・QI-06・QI-07・QI-14・QI-15・QI-27（細工した入力で本体が止まらない） |
| 構造は正しいが画素の壊れた画像が受け入れられ、医師が読めない | 添付の直後の表示で職員が見る。**残る危険**（復号しないため） | 12.2 |
| 1つの受付に問診が2つあり、どれが本人か分からない | 6.2・6.7 の受付のロックの下の確かめ | QI-09 |
| 生きている問診のある受付を取り消し、問診が宙に浮く | 6.8 | QI-09 |
| 取り込みで、問診・画像が別の患者・細工した画像で入る | 11節 | QI-19 |

## 14. 画面の設計に要る事実（`ux-designer` が画面の節を足すときの前提）

画面の設計は別に書く（新しい面を足すので、この設計メモの「画面」の節に見本つきで書く。`design-and-verification.md` 2.1）。API とデータの形から決まっていることを並べる。

- 置き場の候補：受付の画面（医事職員。CASE-04 の場面3）、看護師の画面（場面4。予診の面と同じ患者を開く流れ）、医師の診察画面（「患者の申告」の面）。どれも開いている患者の切り替えの共通の仕組みを通す（#224、HZ-007）。画像の取得も同じ仕組みで行う（7.3）。`fetch` で取った画像を `blob:` の URL で `<img>` に出すなら、全体の CSP（`SecurityHeaders.cs`。`default-src 'self'` で `img-src` の指定がない）が `blob:` を許さないので、`img-src 'self' blob:` を足すなどのセキュリティの見出しの変更が要る（`data:` は許さない）。方式を画面の節で決めるときに、この見出しの変更を明記し、セキュリティのレビューにかける（16節の11）。
- 画像を見るときは、受付の患者の帯（氏名・カナ・生年月日・患者ID）と画像を同時に見えるようにする。サーバーは画像の中の氏名を照らせないので、見比べは画面だけが頼り（6.1・13節）。添付の直後に、保存した画像（落とした後のもの）を読み直して見せる（6.3 の8）。
- 「患者の申告」と確定した記録・アレルギーの台帳を、見出しと置き場で分ける（`provenance`）。標準の種類 `allergies`・`current_medications` の答えは、台帳の内容と並べるなら「申告」と「記録」を言葉で分け、申告で台帳が変わらないことが分かるようにする（REQ-102 の5）。「記録と違う」の判定の印は付けない（10節）。
- 確かめの状態は3つ（`unconfirmed`・`confirmed`・`changed-after-confirmation`）。医師の面では、確かめていない・確かめた後に変わった問診であることが見えるようにする（13節の残る危険）。
- 書き込みはすべて `expectedChangeNumber` を送る。409 `questionnaire-changed` のときは読み直し、職員が見直してから押し直す流れにする（自動で送り直さない）。
- 答えの形は2つ（`text`、`presence`＝あり・なし・分からない＋詳細）。答えの行がない項目は「未入力」で、「なし」と見せない。標準の項目の未入力は、応答の `unansweredStandardKinds` をそのまま使い、画面で答えの一覧から推し量らない（とくに `allergies`・`current_medications` は、医療機関に項目がないときも「未入力」と出す。HZ-401。QI-23）。
- 開いたままの面（医師の診察画面、問診を出す予診の面）は ADR-0032 の契機で読み直し、自動の読み直しには `…/questionnaire/refresh` と `openToken` を使う（6.9）。`changeTiming` が `after-examination-started`・`after-examination-finished` のときは、診察を始めた後（記録を確定した後）に問診が変わったことを、最後に変わった時刻（`lastChangedAt`）とともに示す。どの面で周期の読み直しを使うか・示し方は画面の節で決める（HZ-408。QI-24）。
- 画像の取り除きは理由の種類（別の患者のもの・読めない・重複・その他）を選ばせる。「別の患者のもの」を最初の選択肢にし、選んだときは「この患者の画面からは開けなくなり、移す先を待つ画像の一覧に移ります」と結果を示す。生きている画像のすべてを「別の患者のもの」にしようとしたら、問診ごとの取消（6.7）を勧める。`disposition`（移す先を待つ／置いておく）を選ばせる。
- 移す先を待つ画像の一覧（7.6）は前の患者を出さない。移す（6.10）ときは、移す先の受付の患者の帯と移す画像を同時に見せ、職員が見比べてから押す。結び付いていない問診（7.5）から結び付け直すときも同じ。
- `wrong_patient` で取り除いた画像は、前の患者の履歴に「別の患者のものとして取り除いた」（職員・日時）だけを出し、画像を開く操作を出さない（配信は 409 を返す）。
- 上限（5 MiB・10枚・画素）を超えたときの文言は、職員ができること（スキャナの設定を JPEG・グレーにする、枚数を分ける）に結び付ける。受ける形式は JPEG と PNG だけ。
- 取り除きは理由の種類（「その他」は文も）、取消は理由の文が要る。取消には `disposition`（結び付け直しを待つ／置いておく）がある。取消の後に続けて正しい受付に結び付け直す流れと、結び付いていない問診の一覧（7.5）から結び付け直す流れがある。結び付いていない問診の一覧は前の患者を出さない。
- 前の受付の画面には「この受付から取り消した問診」（職員・日時・理由）だけが出る。
- 画像の種類は2つ（問診票・持参の書類）。自由な見出しはない。
- 取り除いた画像は既定で出さず、履歴（6.9）で理由とともに見られる（`wrong_patient` のものは中身を見られない）。
- 取り除き・取消の理由の文に、ほかの患者の氏名を書かないよう案内する（理由の文は前の患者の履歴に出る）。
- 項目の設定の画面は 17.19（画面QS）。項目のない医療機関では、画像と自由記述だけで残せる。

## 15. ほかの文書との関係（この PR で直すもの・実装の PR で直すもの）

1. この PR：ADR-0054 を足し、`docs/adr/README.md` の一覧に載せる。NFR-036 の4の文を ADR-0045・ADR-0054 の条件に合わせる（`non-functional.md`）。
2. 実装の PR：`tenant-export.md` に問診の節と版の行（11節）、目録のバイナリのファイルの行の形。`docs/requirements/hazards.md` に 13節の行（HZ-601〜。領域の表に HZ-601〜699 の行を足す。書き方は 13節の冒頭の案。未入力の行は HZ-401 に、診察の後の変更の行は HZ-408 に、遅れて届いた応答は HZ-006・HZ-007 に結び付ける）。`docs/operations/information-assets.md` に、画像のバイト列（DB の Reception の表）と、書き出しの画像のファイルを載せる（lessons の「保存先・出し先を網羅する」）。`visit-flow.md` の受付の取消に 6.8 の `questionnaire` を足す。`docs/requirements/case-measurements.md` の CASE-04-R3 を「作った」にする。
3. ADR-0045 の「影響」にある「M3-17（問診票の画像）は、決定2の条件1に当たりうるので、そのチケットで隔離を設計する」は、ADR-0054 で「当たらない形にした」と決めた。ADR-0045 は置き換えない。

## 16. 後続のチケット案と未決事項

1. 後続のチケット案「問診を記録に引用する」：目的：医師が問診の答えを S 欄に引用し、出所（問診・入力の版・結び付け）と写した職員が構造で残る（REQ-102 の3の後半を構造で満たす）。受入条件：ADR-0052 の出所の種類に問診の答えを足し、候補は記録の患者に今結び付いている問診だけ、結び付けの取消・入力の直しを読むときの状態で示す。依存：#546、#535。リスク区分：A（記録の中身）。触るモジュール：Records・Reception。PM がチケットにするかを決める（今は、医師が問診を読んで自分で記録に書けば、記録の書き手が写した職員になる。3.6）。
2. 後続のチケット案「Web 問診」：ADR-0054 の条件5に当たるので、別のプロセスと権限による隔離（V1）を設計する。範囲の外の構想（Notion 03 の「予約・問診取込」）で、時期は PM と構想に従う。
3. 項目の管理の画面（管理者）：初めは API だけを作る案だったが、#546 の中で 17.19（画面QS）として作った。項目の名前は書き写した申告の「問い」で、変え方しだいで前の答えの意味が変わる（QS-a・QS-b）ので、リスク区分は A。サーバーの側の守り（17.19 の7の (a)・(b)）は #1222。
4. 【本番前】画像の保存期間と消去（取り除いた画像・結び付いていない問診をいつまで持つか）、医療機関ごとの総量の上限、バックアップの大きさの見込みを、実在の患者に使う前に決める。あわせて、受け取りの記憶の使い方の上限（本文を最大 5 MiB まで記憶に読み、落とした後の写しも持つので、同時の送信の数だけ記憶を使う。職員ごと・全体の同時の受け取りの数の上限と、遅い送信を止める `MinRequestBodyDataRate`）を決める（PR #900 のセキュリティのレビュー R6。本番の負荷で意味を持つ対策）。`before-production` の Issue にする（PM）。
5. 構造は正しいが画素の壊れた画像を本体で見つけるには復号が要り、ADR-0054 の条件4に当たる。添付の直後の表示で足りるかを、架空の流れで見て、困るなら隔離した復号を設計する。
6. JPEG の「EOI の後のバイト」を拒む決まりで、よく使う機器の画像が拒まれ続けるなら、後ろのバイトを落として受ける形に変えるかを決める（変えても復号はしないので条件には当たらない）。
7. 問診を受付の時系列（REQ-302）に出すかは、時系列に触る次のチケットで決める。
8. `wrong_patient` の画像を `awaiting_transfer` から後で `set_aside` にする操作（一覧が溜まったときの片付け）は、今は作らない。架空の流れで一覧が溜まって困るなら、追記だけの行を足す形で足す（取り除きの行は書き換えない）。時期：困ったと分かった時点のチケット。
9. 実装・画面の PR で決めること（臨床安全のレビューの推奨。時期つき）：
   1. 【実装の PR】確かめた後の入力の直しに理由を求める（推奨1）。確かめの行がある問診（今の結び付けに確かめがある）への入力では、理由（1〜200文字）を求め、入力の版に NULL を許す `correction_reason` の列で持つ（`CHECK` は「確かめがあるときは非NULL」を表をまたいで書けないので、アプリが受付のロックの下で確かめ、QI に「確かめの後の入力で理由なしは 400」を足す）。列は後から足せるので、実装の PR で足し、6.4 の5・5.4・7.2 を同じ PR で直す。→ 実装の PR #933 で決めた：今の結び付けに確かめの行があれば理由を必須にし、なければ 400 `correction-reason-required`（何も書かない）。結び付け直した後は確かめがないので求めない。確かめの前でも送られれば残す。5.4・6.4 の5・7.2 を直した。試験は QI-08（`QI08_a_correction_reason_is_required_only_while_the_current_link_has_a_confirmation_and_not_after_relinking` と、確かめの後の直しの試験の理由なしの 400）・QI-21（確かめの後の入力は理由なしで 400 を確かめてから理由つきで送る）。最初の実装は受入テストと食い違うので任意にしていたが、臨床安全のレビュー M1 で必須にし、受入テスト（QI-08・QI-12・QI-21・QI-29・QI-19 の場面）を理由つきに直した。
   2. 【画面の節】確かめた後に変わった内容の見せ方（推奨2）。`changed-after-confirmation` のとき、確かめた時点の入力の版と今の版の差（とくに `allergies`・`current_medications` が「あり」から「なし」・未入力に変わった、画像を取り除いた・移した）を、確かめ直す職員と医師が見られるようにする。今の読み（7.2）は確かめた時点の入力の版の番号を返さないので、画面の節で差を出すと決めたら、`confirmation` に `confirmedEntryVersionNumber` を足す（確かめの `confirmed_through_change_number` 以下の最大の `entry_saved` の版から照会で決まり、表は変えない）か、履歴の口で読む。どちらにするかを画面の節で決め、API の表を同じ PR で直す（lessons の「後ろの節で API の項目を足すときは正本の節も直す」）。→ 17.6 と 17.14 で決めた（両方使う。7.2 の表を同じ PR で直した）。
   3. 【画面の節】書き写した職員と確かめた職員が同じときの見せ方（推奨3）。応答に入力の版の `enteredBy` と確かめの `confirmedBy` があるので、医師の面で「書き写した職員が確かめた」ことを見分けられるようにするかを画面の節で決める。同じ職員の確かめを拒むことはしない（REQ-102 の4は職員と日時を残すことを求め、小さな医療機関では1人で両方を行う）。→ 17.6 で決めた（止めずに「書き写しと同じ職員」の印で見せる。確認済みのあとの変更をした職員との比べも足した）。
   4. 【画面の節】処方を入れる面から申告が見えるか（推奨4。HZ-401 の「問診を読まずに処方すると見落とす」）。申告「アレルギー：あり」を、処方の面・帯2の近くで、記録と言葉で分けて**表示するだけ**にするか（判定の印は作らない。10節の範囲で医療機器プログラムの見通しは非該当側のまま）を画面の節で決め、HZ-401 に結び付ける。処方の面から読むなら、処方の面が開いている患者・受付の 7.2 の口を、開いている患者の切り替えの共通の仕組みで呼ぶ（Orders から Reception の表を読まない）。→ 17.9 で決めた（台帳の文と別の形で表示するだけ。「なし」は出さない）。
   5. 【画面の節】遅れて届いた問診・画像の応答を捨てる試験（推奨5）。画面の節を足すときに、12.1 に「P1 の問診・画像の読みが遅れて届き、その間に P2 を開いていたら、P1 の中身を出さない」（HZ-006・HZ-007 の形の画面の試験）を足し、13節の1行目の試験に結び付ける。→ 17.10 と V-QI-05 で決めた（13節の1行目に結び付けた）。
   6. 【画面の節】QI-23・QI-24・QI-25 と 13節の、画面で確かめる部分（「未入力」と出す、診察の後の変更を示す、移す先・結び付け直す先の帯と画像の並び）の画面の試験を 12.1 に足す。→ V-QI-02（未入力）・V-QI-04（診察の後の変更）・V-QI-08（移す先・結び付け直す先）で決めた（13節の該当の行に結び付けた）。
10. 記録を確定した後（診察終了の後）に問診が変わったことを、医師が画面を閉じた後に知らせる仕組み（受付一覧・医師の一覧の印、未読の印など）は今は作らない。画面の節で、受付一覧に `changeTiming` を出すかを決め、出すなら一覧の口に項目を足す（API の項目の追加で、表は変えない）。時期：画面の節。→ 17.8 と 17.16 で決めた（未読の印は作らない。受付一覧に問診の状態・`changeTiming` は出さず、一覧の口に項目を足さない。17.16 の後続の提案 (a)）。
11. 【画面の節】画像の表示の方式と CSP（PR #900 のセキュリティのレビュー R2）：`fetch` で取った画像を `blob:` の URL で出すなら、全体の CSP に `img-src 'self' blob:` を足す（`data:` は許さない）などのセキュリティの見出しの変更が要る（14節）。画面の節で方式を決め、見出しの変更を明記してセキュリティのレビューにかける。→ 17.10 と 17.14 の4で決めた（`blob:` で出し、`img-src 'self' blob:` を足す）。
12. 【実装の PR。移行を書く前に決める】`changeTiming` の比べ方（PR #900 のコードのレビュー R1）：`questionnaire_change.changed_at` と `encounter_status_change.changed_at` がどちらもトランザクションを始めた時刻（`now()`）だと、問診の書き込みが先に始まり、受付のロックを待つ間に診察の開始・記録の確定が先にコミットしたとき、診察の後の変更が `none` と判定される（印が出ない、危ない側の誤り。60秒ごとの読み直しで中身は出る）。案は2つ：(a) 問診の変更の行に、受付のロックを取った後の `clock_timestamp()` を持つ（ロックを取った後の時刻は、先にコミットした遷移の時刻より必ず後になる。逆の順では、診察の前の変更が「診察の後」と出うるが、安全な側の誤り）。(b) ロックを取った後に読んだ受付の遷移の順番（遷移の行の番号か状態）を変更の行に写し、時刻でなく順番で比べる。設計担当の勧めは (a)（列を足さず、比べ方が 5.7 のまま）。どちらにするかと、QI-24 に「同時に書いたとき」の試験を足せるかを、受入テストの担当と実装の PR で決め、5.2・5.7 を同じ PR で直す。→ 実装の PR #933 で (a) を選んだ（`questionnaire_change.changed_at` に、受付と問診の状態の行をロックした後の `clock_timestamp()` を入れる。5.2・5.7 を直した）。**同時に書いたときの試験は、このPRでは置いていない**（`clock_timestamp()` を `now()` に戻しても落ちる試験がない）。置くなら、管理用の接続で受付の行をロックした間に入力を送り（`pg_stat_activity` で待ちを確かめる）、診察の開始の遷移を入れてコミットした後に `changeTiming` が `after-examination-started` になることを確かめる形（PR #933 のコードレビュー R5）。関連する次の変更（同じチケットの画面の PR で、60秒ごとの読み直しを使い始める前）で足す。→ #546 の試験の PR で、この形の試験を置いた（`Issue546QuestionnaireConcurrencyTests`）。それまでの残る危険は `hazards.md` の HZ-611 の「まだ確かめていないこと」に書いた。
13. 【本番前】結び付いていない問診（7.5）・移す先を待つ画像（7.6）の閲覧の記録は患者IDを持たないので、「患者 X の情報を誰が見たか」の監査の検索に出ない（PR #900 のセキュリティのレビュー R8）。7.5 は取消の行から元の患者を辿れるが、7.6 の画像は、取り除きの行から元の問診・結び付けを辿る形でしか誰のものかが分からない（移した後は移す先の患者）。監査の検索で取消の行・取り除きの行から辿る扱いを、本番の監査の運用を決めるときに決める。`before-production` の Issue にする（PM）。残る危険として 13節にも書いた。
14. 画像の移し（6.10）は、問診のない受付では、作成と移しの2つの要求のまま。別の職員が同じ画像を先に移したときや、途中で通信が切れたときに、中身のない問診が残りうる。診察画面では「問診票（中身なし）」と出るので問診票があるとは読まれず、残った問診は結び付けの取消（6.7）で外せる。作成と移しも1つの要求にするかは、移しの口を次に触るときに決める（改善候補）。

## 17. 画面（`ux-designer`。#546 の画面の設計。実装は #539・#545 の後）

見本：`design/mocks/qi-intake.html`（医事職員、添付して書き写している途中）・`qi-changed.html`（看護師、確認済みのあとに変わった問診）・`qi-confirm.html`（確認済みにする窓）・`qi-exam.html`（医師の診察画面）・`qi-dialogs.html`（取り除く・結び付けの取消・結び付け直し・画像を移す）・`qi-states.html`（状態ごとの表示）・`qi.css`。1366×768 と 1920×1080 で撮影して見た（撮影集 `scripts/dev-app.sh album --mocks-only`）。氏名・番号・画像（SVG の絵）はすべて架空。

決まりに拠らない設計の判断には、判断の後に「根拠：」を付けた（種類は 公開資料・一般の原則・推測。`ux-design-quality.md` 6.2）。

### 17.1 体験の設計のどこに当たるか

| 足すもの | 体験の設計（`experience-design.md`） | 重さ |
| --- | --- | --- |
| 画面Q「問診」（画像を見比べて書き写す・確かめる・取り違えを直す） | 作業の型（4節）。3.2 の「開いている患者」の組に足す画面（開き方：左の行き先の列の「本日の受付」の下、R1 の選んだ行の帯、C の「本日」の段） | 新しい画面。体験の設計に行を足す（17.16 の「体験の設計に足す行」） |
| X.参照「本日と前回」の問診のまとまりと、窓［問診票を見る］ | 5.2 の置き場「問診の要約【M3-17】」（「本日」の組） | 器の置き場のとおり。窓は新しい窓 |
| X.指示「処方」の先頭の申告の行 | 5.2 の P-14（先頭のアレルギーの文）に並べる。行は足さない（17.9） | 器の中の置き場を足す |
| R1 の選んだ行の帯の［問診を開く］ | 5.3 の並び：［会計連携を開く］の次（既定の操作の先頭を変えない） | 器の置き場のとおり |
| C の「本日」の段の問診の状態 | 5.4 の「問診票の取り込み【M3-17】（「本日」の段）」 | 器の置き場のとおり |

画面Qに対象の受付を開く流れは、体験の設計 3.4 の「患者を開く」（帯2の切り替え、UI-3-6 の知らせ、UI-3-8 の確かめ、前の患者の状態を捨てる）を通す。

### 17.2 配置（画面Q。作業の型）

```
1366×768（本体は帯1・帯2・行き先の列の右、高さ 約 550px）
+--------------------------------------------------------------------------------------------+
| 見出しの行：問診 対象：患者ID 0000101 架空 春子｜本日 09:55 受付 糖尿病内科｜[確認の状態]  [受付一覧に戻る] |
+-------------------------------------+------------------------------------------------------+
| Q.画像（約50%）                      | Q.書き写し（患者の申告。約50%）                        |
| [完了/誤りの知らせ]                   |  09:58 時点の内容 [読み直す]（[問診の履歴を開く]）       |
| 見比べる患者：架空 春子 カクウ ハルコ   |  [確認の状態の行]（前の確認・書き写しと同じ職員）         |
|   患者ID 0000101 1958/03/14（満68歳） 女|  [診察を始めた後に変わった印]                          |
| [問診票 1枚目…] [幅に合わせる|等倍] [画像を添付する] |  [確認済みのあとの変更の表]（変わったときだけ）          |
| ┌ 画像（残りの高さ。最小 160px）┐    |  アレルギー  ( )あり ( )なし ( )分からない 詳細 [   ]    |
| └─────────────────────────┘    |  服用中の薬  …（未入力は枠つきの文字）                  |
| 別の患者の問診票なら：[この画像を取り除く] [結び付けを取り消す]| 主訴・症状が始まった時期・ほかの項目・自由記述         |
+-------------------------------------+------------------------------------------------------+
| 操作の帯：[書き写しを保存する] 保存の状態・書き写した職員        ／          [確認済みにする] |
+--------------------------------------------------------------------------------------------+
1920×1080：同じ2列（画像 48%・書き写し 52%）。画像の枠が高くなる。
```

- 型は作業の型。見出しの行・2つの面・操作の帯（下に留める）。面ごとにスクロール。帯1・帯2・行き先の列・見出しの行・操作の帯は動かさない（3.1）。根拠：一般の原則（見比べる2つのものを同時に見せる。画像と書き写しを別の画面に分けると、見比べるたびに戻る手数と、片方を忘れる誤りが出る）。
- 見出しの行は1行にする（`.screen-head`。対象の患者・受付・確認の状態・［受付一覧に戻る］）。担当医・来院の種類・「何時時点」は置かない（1366 で2行に折り返し、本体が1行分減るのを見本で確かめた。時点と［読み直す］は書き写しの面の見出しに置く）。
- 左の面の画像の枠は、帯と操作の残りの高さを使う（最小 160px）。1366×768 で約 340px、1366×660 で約 230px（見本の実測。添付直後の知らせがあるときは約 50px 減る）。字を読むのは［等倍］に切り替えて枠の中でスクロールする。画像を別の窓で大きく見る操作は足さない：見比べる患者の帯と書き写しが見えなくなるため（根拠：推測。院内のスキャナの画像は 200〜300 dpi で、等倍で枠の中をスクロールして読める。観察で足りなければ、画像の窓を足す）。
- 取り違えを直す操作は、画像のすぐ下の1行（「別の患者の問診票なら：」）に置く。［この画像を取り除く］は控えめなボタン（`quiet`）、［結び付けを取り消す］は重い操作の形（`heavy`）で、［書き写しを保存する］（操作の帯の左）から離す（UI-2-6）。

### 17.3 要素の優先順位（画面Q。上が先）

1. 見出しの行の対象（患者ID・氏名）と受付、確認の状態のラベル。
2. 見比べる患者の帯（画像の真上。17.4）と画像。
3. 書き写しの面の先頭：確認の状態の行、診察を始めた後の変更の印、確認済みのあとの変更の表（17.6。あるときだけ）。
4. 標準の項目（アレルギー、服用中の薬、主訴、症状が始まった時期）と自由記述。アレルギーと服用中の薬を先に置く（見落とすと処方の判断に響く申告。HZ-401）。
5. 操作の帯（保存・確認済みにする）。取り違えを直す操作（画像の下の1行）。

### 17.4 画像と患者の見比べ（HZ。サーバーが照らせないことを、画面で目に見える形にする）

- 画像の真上に「見比べる患者」の帯を置く（`who-strip`。氏名 20px 太字、カナ、患者ID、生年月日と年齢、性別）。帯2は上に留まっているが、画像の氏名を読む目線の位置（画像の上）に同じ識別を置く。ダイアログの「対象の患者」の枠と同じ形（UI-5-1、visual-design.md 5.9）。帯2の読みと同じ値から作る（別に読まない）。根拠：一般の原則（見比べるものを隣に置く。近接）と UI-3-7。
- 添付した直後は、完了の知らせに「画像の氏名・生年月日を、下の「見比べる患者」と見比べてください。」を含める（次にすることが画面の形から分からないので置く。UW-5-1）。ふだんは文を置かない。
- 画像は、添付の直後に保存した画像を読み直して出す（6.3 の8。落とした後のバイト列。向きは端末のカメラの EXIF の向きのまま、ブラウザが回す）。読めない画像は「画像を読み込めませんでした」と画像の枠に出す（17.11）。
- 結び付け直し・画像を移す（17.7）の窓にも、結び付け先・移す先の患者の枠を画像の上に置く（窓の中だけで患者が分かる。VD-5-11 の考え方）。
- 画像の読み込みは、前の患者の画像を残さない（17.10）。

### 17.5 書き写し（標準の項目と未入力）

- 項目の並び：アレルギー、服用中の薬（どちらもあり・なし・分からないの3択と詳細の欄）、主訴、症状が始まった時期（文の欄）、医療機関が足した項目、自由記述。項目の名前は項目の設定の名前をそのまま出す。「標準の項目」などの補足は出さない（使う人に要らない）。
- **何も選んでいない状態を、既定にする。** あり・なし・分からないの選びは、初めは何も選ばない。「なし」を既定にしない。選んでいない項目には、枠つきの太字「未入力（まだ書き写していません）」を出す。選びを外す［未入力に戻す］を置く（選び間違いを直せる）。根拠：一般の原則（既定値が答えに見えるのを避ける。UI-3-5 の「未確認と「なし」を分ける」と同じ考え）。
- 面の先頭の1文：「書き写した申告です。アレルギー・服薬の記録は変わりません。紙に書かれていない項目は、選ばずに未入力のままにします。」（置く理由：REQ-102 の5の分離と、紙が空欄のときの扱いは、画面の形から分からない。UW-5-1。80字を少し超えるので実装で縮めてよい）。「申告」と「記録」を言葉で分ける。「記録と違う」の印は付けない（10節）。
- 未入力かどうかは、読みの応答の `unansweredStandardKinds` で決める。画面が答えの一覧から推し量らない（14節。QI-23）。医療機関に標準の項目がない種類も、読み・窓・医師の面で「未入力」と出す。
- 保存：［書き写しを保存する］（操作の帯の左。主な操作）。入力欄で Enter を押すと働く（UI-7-5）が、日本語の変換の確定の Enter では働かず（UI-7-8）、複数行の欄では改行する。保存する前の入力は「保存していない入力があります。」と操作の帯に出し続ける（UI-4-7）。完了の知らせは次の操作まで残す。
- 確認済みの問診を直すときは、直す理由の欄が現れ（必須、200字まで）、空のあいだ［書き写しを保存する］は押せず、理由を操作の帯に「保存していない入力があります。［直す理由を入れる］と保存できます。」と出す（UI-5-7。`qi-states.html` の6）。［直す理由を入れる］は、押すと欄を面の中央まで送ってフォーカスを移すボタン（欄は面の下の端にあり、帯の文だけでは見つけにくい）。200字を超えているときはボタンにせず、字数の文を出す。この欄の Enter でも保存する（ほかの1行の欄と同じ）。`correction_reason` は実装の PR #933 で足し、確認済みの問診への理由なしの入力は 400 `correction-reason-required` になる（16節の9の1・6.4 の5）ので、画面はこの欄を作る。
- 保存していない書き写しがあるあいだは、［確認済みにする］を押せなくする（保存した内容と画面の内容が違うまま確かめると、確かめていない内容を確かめた記録になる）。理由は操作の帯に「書き写しを保存すると押せます。」と出す。
- 保存していない入力は、ロック・セッションの失効で画面を作り直すと失われる（問診の書き写しは、サーバーに下書きを持たない。予診と同じ。`preinterview.md` 3.5）。UI-6-3 の例外として扱い、ロックで消えたときは、解いた後に知らせる（17.16 の Q3）。

### 17.6 確認の状態と、確認済みのあとの変更（論点1）／書き写した職員と確かめた職員（論点2）

**確認の状態のラベル**（`ui-guidelines.md` 4節の表に足す。17.16）：

| 状態 | ラベル | 形 | 補足 |
| --- | --- | --- | --- |
| `unconfirmed` | 「未確認」 | `state unconfirmed`（2px の枠・太字） | 問診がないときは出さない。中身のない問診は「問診票（中身なし）」 |
| `confirmed` | 「確認済み」 | 細い実線の枠 | 補足の行：「確認済み：架空 看子（看護師）2026/12/17 10:04」 |
| `changed-after-confirmation` | 「未確認（変更あり）」 | `state unconfirmed`（「未確認」と同じ形） | 補足の行：「前の確認：架空 看子（看護師）10:04」と変更の表（下） |

- 「確認済み」と読み違えないよう、変更ありは**未確認として出す**（検査結果の「未確認（訂正あり）」と同じ構成。4節）。根拠：公開資料ではなく、一般の原則（今の内容を確かめていないものを、過去の確認で済んだ印のまま出さない）と、検査結果の4節の表との一貫。
- 言葉：操作は［確認済みにする］（検査結果と同じ言葉。`ui-writing.md` 6.4）。確かめたのが看護師でも医事職員でも医師でも同じ。
- 出す場所：見出しの行（常に）、書き写しの面の先頭、X.参照の問診のまとまりの見出し、処方の申告の行（17.9）、左の行き先の列の「問診（…）」、C の「本日」の段。どこでも同じ言葉・同じ形。

**確認済みのあとに何が変わったかを見せる（論点1の答え。16節の9の2）：**

- `changed-after-confirmation` のとき、書き写しの面の先頭（標準の項目の上）に、「確認済みのあとの変更（N件）」の囲み（注意の形：2px の破線、`caution-subtle`）を置く。中身：
  1. 「確認済みの時点（第○版）」と「今（第○版）」を並べた表。**変わった項目だけ**を出し、右の列に「変わった」の文字。アレルギー・服用中の薬を先頭にする。生きている画像の集まり（画像の ID の組）が変わったとき（添付・取り除き・移した。1枚を取り除いて別の1枚を添付した差し替えで枚数が同じときも）は「画像」の行（確認済みの時点「2枚」、今「2枚（1枚を差し替え）」のように、枚数と何が起きたかを文字で）。差し替えは取り違えを直す場面で起き、別の患者の画像が入る形そのものなので、枚数だけで比べない（PR #904 の臨床安全のレビュー R2）。
  2. 変更の1行ずつ：時刻・何をしたか（書き写しを直した／画像を取り除いた／画像を添付した／画像を移した）・職員・直した理由（あれば）。
  3. 「ほか N項目は変わっていません。」
- 差は画面が答えの一覧から推し量らない。**確かめた時点の版**は、読みの `confirmation.confirmedEntryVersionNumber`（サーバーが決める。7.2 に足した）。**版の中身と変更の一覧**は履歴の口で読む（変更ごとの `changeNumber`・`kind`・`at`・`by`、確かめの一覧、入力の版の答えの全体と `unansweredStandardKinds`）。変更の行の「何をしたか」は表示用の `kind` から出す（`entry_saved`→書き写しを直した（その結び付けで最初の版は書き写した）、`image_attached`→画像を添付した、`image_transferred`→画像を移した、`image_removed`→画像を取り除いた。5.7）。履歴を読むのは人の操作のときだけ：状態が `changed-after-confirmation` の問診を画面Q で開いた・［読み直す］を押したとき、［問診の履歴を開く］・［問診票を見る］・［確認済みにする］を押したとき、409 の後に読み直すとき（読むたびに `patient.viewed` の記録が残り、無操作の時刻も進むため。60秒ごとの読み直しでは読まない。6.9・17.10）。「変わった」の判定は、同じ項目の2つの版の答え（あり・なし・分からない・文）を文字で比べるだけ（診療上の判断ではない）。項目の名前（`itemName`）の違いも、変わった項目に数える（17.19 の6の7）。標準の項目の「未入力」は、各版の `unansweredStandardKinds` から出す。
- 根拠：一般の原則（変更の確認は、変更前と変更後を並べて見せる。確認の疲れを避けるため変わった所だけを出す）。確かめ直す職員と医師の両方に同じ表を出す（医師の面は 17.8）。
- 確認済みにする窓（17.7）の表にも、「前の確認（10:04）からの変更」の列を出し、変わった項目を先頭に並べる（変わった所を見ずに押さない）。
- API の頼み：17.14。履歴の応答が足りない間は、この表の2つの版の列を出せないので、実装の順番は API が先。

**書き写した職員と確かめた職員が同じとき（論点2の答え）：**

- 止めない。見せる。確認の状態の行と X の問診のまとまり、確認済みにする窓に、枠つきの印「書き写しと同じ職員」を出す（太い枠・色なし。`mark same`）。押している職員が、確かめる問診を自分で書き写したときは、確認済みにする窓の患者の枠の下の行に「この書き写しは、あなた（架空 看子）が入力しました。」を出す。
- 止めない理由：看護師が1人の日・医事職員が1人の日があり、止めると確かめが残らず、「未確認」のまま医師が読む（かえって危ない）。画像と見比べる確かめは、同じ職員でも意味がある。同じ職員の確認でも、医師は「書き写しと同じ職員」の印で、確かめの独立性が低いことを読める。根拠：推測（今の時点で妥当と考える理由は上のとおり）。確かめる担当（臨床安全）に Q1 として問う（17.16）。
- 比べるのは `staffId` の一致だけ（職員の項目を `{staffId, displayName}` にする。17.14）。書き写した職員 = 確かめた時点の入力の版の `enteredBy`（読みの `confirmation.confirmedEntryEnteredBy`。変更ありでも今の版でなく確かめた時点の版の職員）。入力の版がない（画像だけ）とき、この比べはしない。加えて、確認済みにした職員が、前の確認のあと（前の確認がなければ、結び付けた後）に**書き写しを直した・画像を取り除いた・画像を移した**職員と同じときも、同じ印を出す（確認済みのあとに自分で画像を取り除いた・移した職員が自分で確認し直すと、`enteredBy` だけの比べでは印が出ないため。PR #904 の臨床安全のレビュー R1）。
  - 確認済みにした後の印（確認の状態の行・X のまとまり。60秒ごとに読み直す面）は、読みだけで決める：`confirmedEntryEnteredBy.staffId = confirmedBy.staffId` か、`confirmedByAlsoChanged`（サーバーが照会で決める真偽。DB の言葉での決め方は 7.2。移した画像は `image_attached` の変更のうち `transferred_from_image_id` のある画像のもので数える）が true なら出す。履歴は読まない。
  - 確認済みにする窓（押す前。押す職員が「確かめた職員」になる）では、比べる相手を、窓を開くときに読む履歴の `changes` のうち、今の確かめ（読みの `confirmedThroughChangeNumber`。なければ結び付けの番号）より後の、表示用の `kind` が `entry_saved`・`image_removed`・`image_transferred` の行の `by` から画面が決める（表示用の `kind` はサーバーが DB の種類から導いたもの。5.7）。今の入力の版の `enteredBy` も比べる。窓の文は「この問診の、前の確認のあとの変更（画像を取り除いた 10:06）は、あなた（架空 看子）が行いました。」とする。画像を添付した職員との比べは出さない（確かめが見比べる対象は書き写しと画像の両方だが、同じ職員が添付と書き写しをするのが普通で、印が常に出て意味が薄れる）。

### 17.7 操作と窓

| 操作 | どこから | 重さ | 窓・確かめ |
| --- | --- | --- | --- |
| 画像を添付する | 画像の面のボタン（ファイルを選ぶ） | 軽い | 窓なし。添付中は「画像を添付しています…」でボタンを押せなくする。済んだら、その画像を読み直して出し、完了の知らせ（17.4） |
| 書き写しを保存する | 操作の帯 | 軽い | 17.5 |
| 確認済みにする | 操作の帯（右。重い操作の形） | 重い | 窓（下）。看護師・医事職員・医師。管理栄養士は出さない |
| 画像を取り除く | 画像の下の［この画像を取り除く］ | 重い（取り消せない・記録に残る） | 窓（`qi-dialogs.html` の1） |
| 結び付けを取り消す | 画像の下の［結び付けを取り消す］ | 重い | 窓（同2） |
| 結び付けを待つ問診から選んで結び付ける | 空の状態の［結び付けを待つ問診から選ぶ］ | 重い | 窓（同3。幅 960px） |
| 取り除いた画像から移す | 空の状態と、問診のある画面の画像の面の［取り除いた画像から移す］ | 重い | 窓（同4。幅 960px） |

- 確かめの窓の並びは `visual-design.md` 5.9（VD-5-7）：見出し → 対象の患者の枠 → 患者の枠のすぐ下の行 → 何が起きるか（1文）→ 内容の全体（スクロール）→ 確かめの欄 → 「〜できない理由」→ 操作の列（左［やめる］、右 実行のボタン）。最初のフォーカスは［やめる］。実行のボタンの名前は操作の名前（UW-2-2）。送信中は「〜しています…」（UW-2-6）。Esc でやめる。
- **確認済みにする窓**（`qi-confirm.html`）：見出し「問診を確認済みにする」。患者の枠のすぐ下の行：受付の行、書き写しの職員・日時・版。何が起きるか：「次の内容を確認済みにします。確認済みにした記録（あなたの名前と日時）は消せません。この後に問診が変わったときは、もう一度確認済みにします。」。内容の表：項目・申告（今の内容）・前の確認からの変更（変わった項目を先頭）。標準の項目の「未入力」を文字で出す（なし と読ませない）。画像は枚数・種類・添付の職員。確かめの欄：画像が1枚以上あるときだけ、チェック「画像の氏名・生年月日が、上の患者と合っていることを確かめた」（1つだけ。UI-5-8）。押せない理由：「確認済みにできない理由：画像の氏名・生年月日を確かめていません。」。根拠：推測（サーバーは画像の中の氏名を照らせない（6.1）ので、人の見比べを、押す前に1つの文で言い切らせる）。Q2 への臨床安全の答え（PR #904）：チェックは1つのままでよい。形だけの確認になる恐れは、文の数ではなく、チェックが見ていない画像を覆ってしまうことから来るので、チェックの対象を実際に画面に出た画像に限る（次の項）。
  - **見ていない画像があれば押せない**（PR #904 の臨床安全のレビュー S1。13節の「見ていない画像まで確認済みにする」）：画面Q は、開いた回の中で、画像の枠に読み込み終えて出した画像の ID を覚える（画像の選び（1枚目・2枚目…）で切り替えて出したものを含む。読み込みに失敗した画像、読み込み中の画像は数えない）。患者を切り替える・画面を離れる・問診が結び付け直されたら、覚えた ID を捨てる（17.10 と同じ契機）。生きている画像のうち、まだ出していないものがあれば、窓のチェックを押せなくし、チェックの下に「確認済みにできない理由：まだ見ていない画像があります（2枚目）。窓を閉じて、画像の枠で見てください。」を出す（何枚目かを文字で。2枚以上なら「2枚目・3枚目」）。窓の内容の表の画像の行にも、画像ごとに「見た」「まだ見ていない」を文字で出す。窓の中に画像を全部並べる案は採らない（10枚まで並べると、窓の中で患者の枠と画像が同時に見えなくなる。見比べは画像の枠と見比べる患者の帯（17.4）で行う）。画面Q で画像の選びの「2枚目」にも「まだ見ていない」の文字を添え、窓を開く前に気づけるようにする。根拠：一般の原則（確かめの文が覆う範囲を、職員が実際に見た範囲に一致させる。見ていないものを1つの文で言い切らせない）。
  - 画面が覚えるのは表示の補助で、サーバーは「どの画像を見たか」を照らさない（`expectedChangeNumber` で、窓を開いた後の変更だけを止める）。画面に出たことは、職員が氏名を読んだことまでは保証しない（13節の残る危険）。
  - 409 `questionnaire-changed`：窓の中に注意を出し、読み直した内容に表を差し替える。実行のボタンは押し直しになる（UI-5-2）。文：「問診が、あなたが画面を開いた後に変わりました（10:06、画像を添付した）。内容を読み直しました。見直してから、もう一度［確認済みにする］を押してください。」。生きている画像の集まり（画像の ID の組）が窓を開いたときと変わっていれば（添付・取り除き・移した）、**チェックを外す**。新しく加わった画像は「まだ見ていない」なので、上の決まりでチェックを押せず、窓を閉じて画像の枠で見るまで確認済みにできない。注意の文に「新しい画像（3枚目）を、まだ見ていません。窓を閉じて画像の枠で見てから、もう一度確認済みにしてください。」を足す。画像の集まりが変わっていない 409（書き写しの直しだけ）でも、変わった項目を表の先頭に出す（チェックは外さない。画像の見比べは変わっていないため）。
  - 台帳のアレルギーの行は、この窓に置かない（この操作はアレルギーの記録に触れない。並べると、確かめが台帳にも及ぶと読める）。
- **画像を取り除く窓**：対象の患者の枠。取り除く画像の小さな図と種類・添付の職員・日時。理由の種類（最初が「別の患者のもの」、読めない、同じ画像の重複、その他）は**初めは選ばず**、選ぶまで実行は押せない（理由を欄の近くに文字で出す。UI-5-7）。種類ごとの結果の文：別の患者のもの →「この患者の画面からは開けなくなり、移す先を待つ画像の一覧に移ります。正しい患者の受付の問診から移せます。」／ほか →「この問診の履歴に、取り除いた理由つきで残ります。」。別の患者のものを選ぶと、取り除いた後（移す先を待つ・置いておく）を選ばせる（初めは「移す先を待つ」）。理由の文（その他は必須。200字まで）の下に「ほかの患者の氏名は書かないでください。この患者の画面に残ります。」。**生きている画像のすべてを「別の患者のもの」にするときは**、窓の先頭に注意「この問診の画像はすべて取り除くことになります。問診票ごと別の患者のものなら、［結び付けを取り消す］で正しい受付に付け替えられます。」と、［結び付けの取消に進む］を出す。根拠：「最初は選ばない」は一般の原則（結果が重い選択を既定にしない。「別の患者のもの」を既定にすると、読めない画像・重複を前の患者の履歴から隠す。逆に「その他」を選び誤ると、別の患者の画像が前の患者の履歴に残る（13節の残る危険）ので、最初の選択肢にして目に入りやすくする）。
- **結び付けを取り消す窓**：患者の枠は取り消す受付の患者。取り消す問診のまとめ（画像の枚数、書き写しの有無、確認の状態）。何が起きるか：「この受付から問診を外します。画像と書き写しは消えず、正しい患者の受付で結び付け直せます。この患者の画面には、取り消した事実と理由だけが残ります。」。理由（必須）、取り消した後（結び付け直しを待つ・置いておく。初めは「結び付け直しを待つ」）。実行のボタン「結び付けを取り消す」。「取消」（記録の取消）と紛れないよう、ボタンも窓も「結び付けを取り消す」と書く。取り消した後は、この受付の画面に「この受付から取り消した問診」（職員・日時・理由）だけが残り、続けて結び付け直す操作は出さない（結び付け直しは、正しい患者の受付の画面で行う。17.4）。
- **結び付けを待つ問診から選んで結び付ける窓**（結び付け直し）：患者の枠の見出しを「対象の患者（結び付け先）」にし、開いている受付の患者を出す。左に結び付けを待つ問診の一覧（取り消した日時・職員・理由・画像の枚数・書き写しの有無。前の患者は出さない。7.5）、右に選んだ問診の画像（大きく）と書き写しの内容。確かめの欄は確認済みにする窓と同じチェックで、同じく、選んだ問診の生きている画像を窓の右で全部出し終えるまで押せない（「確認済みにできない理由」と同じ形で「結び付けられない理由：まだ見ていない画像があります（2枚目）。」。S1 と同じ考え方）。何が起きるか：「選んだ問診を、この受付に結び付けます。確認は引き継がれず、「未確認」から始まります。」。済んだら完了の知らせ「問診を結び付けました（10:20）。確認は引き継がれていません。画像と書き写しを見比べて、確認済みにしてください。」。サーバーは先の受付の患者を照らせない（13節）ので、窓の中で結び付け先の患者の枠と画像の氏名を並べる。幅は 960px（見比べるため。`visual-design.md` 5.9 の幅の決まり（720px まで）の例外。17.16）。
- **取り除いた画像を移す窓**：同じ形。見出し「取り除いた画像を、この問診に移す」、患者の枠は移す先。左に移す先を待つ画像の一覧（種類・画素・取り除いた日時・職員・理由の文。元の患者・受付・診療日は出さない）。何が起きるか：「選んだ画像を、この患者の問診に移します。移すと、この問診の確認は「未確認（変更あり）」になります。」。実行のボタン「この問診へ移す」。移す先の問診がなければ、移す操作の中で問診を作る（6.2。画面は1つの操作に見せる）。
- 重い操作の確かめは、同じ流れの中で重ねない（UI-5-8）。取り除いた後に続けて結び付けの取消を勧める文は、窓の中の注意で足りる（確かめを増やさない）。

### 17.8 医師の面（X。参照の面の問診のまとまりと、窓［問診票を見る］）

- 置き場：X.参照の既定のタブ「本日と前回」の「本日」の組の先頭（予診の上）。体験の設計 5.2 は「問診の要約【M3-17】」を「本日」の組に置くと決めていて、予診の上か下かは決めていない。置く順は、見落とすと処方の判断に響く申告を最初に目に入る位置に置くため（根拠：推測。1366×660 でも、予診の値の最初の1つが見える範囲に収まることを V-QI-11 で確かめる）。
- まとまりの見出し（日付・本日か前回・状態を省かない。5.2 の参照の面の決まり）：「問診（患者の申告）　本日 09:58　［確認の状態］」。本日の受付の問診だけを出す（過去の受付の問診は出さない。17.16）。
- 中身（診察中の目線で最小）：診察を始めた後の変更の印（あるとき）、アレルギー（申告）、服用中の薬（申告）、主訴（申告）、前の確認と「書き写しと同じ職員」の印、画像の枚数と［問診票を見る］。`changed-after-confirmation` のときは、アレルギー・服用中の薬の行に「変わった」と、確認済みの時点の値（「確認済みの時点（10:04）は あり：ペニシリン（発疹）」）を添える。確認済みの時点の値は読みの `confirmation.confirmedStandardAnswers` から出し（`answered: false` は「未入力」）、時刻は `confirmedAt`。「変わった」は、その値と今の答え（今の `unansweredStandardKinds` を含む）を文字で比べて決める。X のまとまりは履歴を読まない（60秒ごとに読み直す面のため。6.9）。ほかの変更は［問診票を見る］の窓の表で見る（窓を開くときに履歴を読む）。
- 中身のない問診（未確認で、画像も書き写しもない）：見出しの確認の状態と申告の行の代わりに「問診票（中身なし）。画像も書き写しもありません。」を出す。「未確認」「未入力」は出さない（紙の問診票があると読ませないため）。診察を始めた後の変更の印は、あれば残す（診察中に画像が取り除かれたことを隠さない）。一度でも確認済みにした問診には当てはめない。
- まとまりを低くする詰め方（V-QI-11。1366×660 で予診の血圧まで見せるため。#546 の実装の PR の画面の確認）：確認の職員・画像の枚数・［問診票を見る］は1つの行に並べる（「書き写しと同じ職員」の印があるときは、2行になってよい）。［O欄に引用］の使い方の案内は、予診の**下**に置く。予診の「測った日時・記録した日時・職員」の行は、診察画面の参照の面でだけ、値の下に置く（先に血圧の値を見せる）。中身のない問診では、［問診票を見る］の代わりに［問診の画面を開く］だけを置く。項目の名前の幅は「アレルギー（申告）」の9文字分だけを取り、残りを値に渡す。高さ 800px までの画面では、長い主訴だけを1行で切る（「…」。全文は［問診票を見る］）。アレルギーと服用中の薬は切らない。高さ 700px までの画面では、予診の1件の枠の上の余白も詰める（#546 の残りの PR）。
- 診察を始めた後の変更の印（HZ-408。`changeTiming`）：注意の形（2px の破線）。「診察を始めた後に問診が変わりました：書き写しを直した（10:11）」「記録を確定した後に問診が変わりました：画像を添付した（11:02）」。`lastChangeKind` の言葉：`linked`→結び付けた、`entry_saved`→書き写しを直した（初めての保存は書き写した）、`image_attached`→画像を添付した、`image_transferred`→画像を移した（取り除いた画像を別の問診から移した。6.10）、`image_removed`→画像を取り除いた（`lastChangeKind` は 5.7 の表示用の種類で、サーバーが DB の `image_attached` から導く）。印は `lastChangedAt` を出し、確かめても（`changeTiming` は確かめで変わらない。QI-24）消えない。**未読の印は作らない**（16節の10。印は「変わった」という事実の表示で、読んだかどうかではない）。
- 60秒ごとの読み直し（6.9）：X が開いているあいだ、問診の読みを `…/questionnaire/refresh`（`openToken` つき）で読み直す。変わったとき、まとまりと処方の申告の行（17.9）を、読み直しの応答だけから更新し（確認済みの時点の値・「書き写しと同じ職員」の印も応答の `confirmation` にある。履歴の口は呼ばない。ADR-0032 の決定4）、診察を始めた後の変更の印に `role="status"` を付けて読み上げに届ける。書きかけの SOAP・処方の入力には触れない。
- 問診がない：「この受付に問診はありません。」。読み込めなかった：「問診を読み込めませんでした。問診がないのではありません。［読み直す］を押してください。」（エラーの知らせ。空と別の文・別の形。UI-6-10）。
- 窓［問診票を見る］：作業の対話の型（VD-5-11）。見出し「問診票を見る」、対象の患者の枠、受付の行、節（画像と書き写しの全文、確認済みのあとの変更の表）、下の列（左に［閉じる］、右に［問診の画面を開く］）。読むだけで、書き込む操作は置かない。確認済みにするなどは［問診の画面を開く］で画面Qへ移る（保存していない SOAP・処方の入力があれば、移る前に UI-3-8 と同じ形で知らせる）。根拠：推測（医師が確認済みにするのは、看護師が不在のときなど稀で、画像・書き写し・確かめを診察画面に常に載せると参照の面が狭くなる。観察で多いと分かれば、窓に［確認済みにする］を足す）。
- 患者を切り替えたら、窓と画像の取得を閉じ、前の患者の画像を残さない（17.10）。

### 17.9 処方の面の申告の行（論点3の答え）

**出す。ただし、台帳の文（アレルギーの印）と別の行・別の形にする。** 台帳の文は帯2と同じ読み（P-14）のまま変えず、申告は混ぜない。

- 形：台帳のアレルギーの文（赤系。2px の枠）と同じ行の右に、枠が1px の実線・色なしの小さな囲みを並べる。先頭に「患者の申告：」。例：「患者の申告：アレルギー あり　ペニシリン（発疹）」の下の段に［確認済み］、「患者の申告：アレルギー なし」の下の段に［未確認（変更あり）］と「確認済みの時点は あり」。2段にして、狭い面でも3行以上にならないようにする（見本で確かめた）。問診票を開く操作は、この行には置かず、左の参照の面のまとまりの［問診票を見る］を使う（行を高くしない）。赤系は使わない（UI-8-4）。台帳の文と違う文字・形なので、申告を台帳の記録と読み違えない（REQ-102 の5）。
- 出す条件（問診があるときに、今のアレルギーの申告で決める。確認の状態は出す・出さないに使わず、出すときに2段目に添えるだけ）は、次の表のとおり。

| 今の申告 | 出すか | 出すときの形 |
| --- | --- | --- |
| あり | 出す | 「患者の申告：アレルギー あり　（中身）」と確認の状態 |
| 分からない | 出す | 「患者の申告：アレルギー 分からない」と確認の状態 |
| 未入力 | 出す | 「患者の申告：アレルギー 未入力」と確認の状態。確認済みの時点が「あり」「分からない」なら「確認済みの時点は あり」を添える |
| 中身のない問診（17.8） | **出さない** | ― |
| あり・分からない（確認済みの時点と選びは同じで、薬の名前などの中身だけが変わった） | 出す | 「患者の申告：アレルギー あり　（中身）」と［未確認（変更あり）］と「中身が変わった」（確認の後のことは、隣の印で分かる。「確認の後に」を付けると、1366 の幅で1段増える）。「確認済みの時点は あり」とだけ書くと、変わっていないと読む（PR #1125 の臨床安全 R5） |
| なし。ただし詳細（薬の名前など）が付いている | 出す | 「患者の申告：アレルギー なし　（中身）」と確認の状態。画面は「なし」に詳細を付けた保存を止めるが（17.18）、画面を通さずに入った答えでは残りうる。隠すと、書かれた薬の名前ごと見落とす |
| なし | **出さない**（確認済み・未確認・変更ありのどれでも） | ― |
| なし（確認済みの時点は「あり」「分からない」から変わった。状態は「未確認（変更あり）」） | 出す（この場合だけ） | 「患者の申告：アレルギー なし」と［未確認（変更あり）］と「確認済みの時点は あり」（見本 `qi-exam.html` の2段目） |

- 理由：処方の目線に「なし」を出すと、台帳が「未確認」のときに「申告ではなし」と読まれ、台帳の未確認を問い直さずに処方に進む誤り（HZ-401 の型）になる。この理由は、確認していない「なし」にこそ強く当てはまる（中身が確かめられておらず、別の患者の問診票である可能性も残る）ので、確認の状態を問わず「なし」は出さない（PR #904 の臨床安全のレビュー S2。Q4 への答え）。出さなくても、参照の面のまとまりで読める。逆に、申告が「あり」「分からない」で台帳に載っていないとき、処方の目線に出ないと見落とす。「あり」から「なし」への変更だけは、前の「あり」を医師が読んで処方を考えた後に消えると、変わったことに気づかないので、前の値を添えて出す（「なし」だけを単独で出す形にはしない）。確認済みの時点の値は、読み（と60秒ごとの読み直し）の `confirmation.confirmedStandardAnswers` の `allergies` から出す（履歴は読まない。6.9・17.8）。「なし」への変更の見分け：今の答えが「なし」で、`confirmedStandardAnswers` の `allergies` が `answered: true` かつ「あり」「分からない」なら表の5行め（出す）、`answered: false`（確認済みの時点は未入力）・「なし」・状態が `changed-after-confirmation` でないなら4行め（出さない）。根拠：推測（医療の判断ではなく、見落とし・過信を避ける表示の選び方）。
- 高さを足さない：台帳の文と同じ行に並べる（V-03：処方の最初の2行が 1366×660 で見える。見本 `qi-exam.html` を 1366×768 で撮って、2行目まで見えることを確かめた。1366×660 は見本では撮っていないので、V-QI-04 で実装の後に確かめる）。囲みは2段まで。実装で V-03 が満たせないときは、2段目の確認の状態を外して1段にする（行を足して V-03 を崩さない）。ただし「確認済みの時点は あり」は外さず、1段の中に「患者の申告：アレルギー なし（確認済みの時点は あり）」と続けて書く（「なし」だけを出す形にしない。上の表）。
- 服用中の薬の申告は、処方の面には出さない（参照の面のまとまりで読む。アレルギーのように「帯2に常に出る台帳の文」と並べる理由がない）。
- 台帳に登録する操作（申告から記録へ）は作らない（REQ-102 の5。医師が C の画面で記録する）。申告を台帳へ移す操作が要るかは 17.16 の未決。

### 17.10 遅れて届いた応答を捨てる（論点4の答え。HZ-006・HZ-007）

- 問診の読み・画像の取得・書き込みの応答のどれも、**頼んだときの「開いた回」の印**と、頼んだときの患者ID・受付ID・問診ID・変更の番号を覚える。応答が届いたとき、今の開いた回・患者・受付・問診と全部合うときだけ画面に出す。合わなければ何も出さず（誤りの知らせも完了の知らせも出さない）、作った `blob:` の URL を解放する。根拠：公開資料ではなく、この製品の決まり（lessons の画面の節：非同期の応答は頼んだ「開いた回」の印で決める。#224・HZ-007）。
- 画像は、`fetch` で取って `blob:` の URL にして `<img>` に出す（7.3。`<img>` に API の URL を直に書かない）。患者を切り替える・画面を離れる・［読み直す］を押す・問診が結び付け直されたときは、取得を中止し（`AbortController`）、`blob:` の URL をすべて解放し、`<img>` を外す。これを**新しい患者の内容を描く前に**行う（前の患者の画像を、読み込み中の間に残さない。UI-6-1）。
- 画像の枠の応答は、（開いた回・受付ID・問診ID・画像ID）の組と合うときだけ出す。サーバーの照合（409）は最後の守りで、画面でも照らす。
- 書き込み（添付・保存・確認済みにする・取り除き・取消）の応答が、患者を切り替えた後に届いたとき：捨てる。切り替えた先の画面に「保存しました」を出さない。元の患者の画面は閉じているので、次に開いたときの読みで状態が出る。
- 60秒ごとの読み直し（X・Q）の応答も同じ。Q では、保存していない入力があるあいだは、読み直した内容で入力を上書きせず、問診の変更の番号が変わっていたら注意（17.11 の「同時に別の人が変えた」）を出す。60秒ごとの読み直しは、Q でも履歴の口を呼ばない（6.9。ADR-0032 の決定4）。確認済みのあとの変更の表（17.6）は、履歴を読んだときの変更の番号を覚え、読み直しの応答の `changeNumber` がそれと違えば、表の上に「問診が変わりました（10:06、画像を添付した）。［読み直す］を押すと、変更の表を読み直します。」（注意の形。時刻と何をしたかは応答の `lastChangedAt`・`lastChangeKind`）を出し、表の中身を古いまま「変わった」と見せ続けない（表を畳み、注意だけを出す）。［読み直す］（人の操作）で履歴を読み直す。
- 試験：画面の試験（`web/src`）で、応答を遅らせて返す口を作り、(a) P1 の画像の応答を止めて P2 を開き、P1 の応答を届かせると、P2 の画面のどの `<img>` も P1 の画像を指さない。(b) 逆順（P2 の応答が先）。(c) 書き込みの応答の後の患者切り替え。(d) 読み直しの応答。通し試験も V-QI-05 で足す。

### 17.11 状態ごとの表示（`qi-states.html`）

| 状態 | 表示 |
| --- | --- |
| 問診がない（空） | 「この受付に問診はありません。」と［問診票の画像を添付する］［書き写しだけで始める］、画像の下の1行に［結び付けを待つ問診から選ぶ］［取り除いた画像から移す］。読み込みの失敗と別の文・別の形 |
| 読み込み中 | 「問診を読み込んでいます…」（前の患者の内容を残さない。UI-6-1）。画像の枠は「画像を読み込んでいます…」 |
| 読み込めなかった | エラー「問診を読み込めませんでした。問診がないのではありません。［読み直す］を押してください。」 |
| 画像を読み込めなかった | 画像の枠にエラー「この画像を読み込めませんでした。［画像を読み直す］を押してください。」 |
| 別の患者のものとして取り除いた画像（履歴） | お知らせ「別の患者のものとして取り除いた画像です（職員、時刻）。この患者の画面では開けません。」画像を開く操作を出さない |
| 添付できなかった | エラー（415「この形式の画像は添付できません。JPEG か PNG で添付してください（スキャナの保存形式を JPEG にしてください）。」、413「画像が 5 MB を超えています。スキャナの設定を JPEG・グレーにするか、解像度を下げて、もう一度添付してください。」、422「画像を読み取れませんでした。壊れているか、途中で切れています。もう一度スキャンして添付してください。」と「画像が大きすぎます（1辺 10,000 画素、1枚 3,000 万画素まで）。解像度を下げて、もう一度添付してください。」、409「この問診の画像は 10枚までです。不要な画像を取り除いてから、もう一度添付してください。」）。どれも問診・画像の枚数・書き写しは変わらない。問診のない受付では、問診も作られず「この受付に問診はありません。」のまま（QI-04。6.2a）。添付中は「画像を添付しています…」で［画像を添付する］を押せなくする |
| 保存中・完了・失敗 | 「保存しています…」（ボタンを押せなくする）／完了「書き写しを保存しました（10:05）。」（次の操作まで残す）／結果が分からない（応答がない・5xx）ときはエラー「書き写しを保存できたか確かめられませんでした。入力は残っています。通信を確かめて、もう一度［書き写しを保存する］を押してください（二重には保存しません）。」。その後の扱いは 17.17 の 3-C／断られたときは「保存できませんでした。入力は残っています。」に理由を続ける |
| 入力の誤り | その欄の近くに文字（「直す理由を入れてください。」など。ui-writing.md 3.2）。送信して誤りがあれば最初の誤りの欄にフォーカス |
| 同時に別の人が変えた（409 `questionnaire-changed`） | 注意「別の職員（架空 事務子）が先に変更しました（10:06、画像を添付した）。最新の内容に読み直しました。あなたの入力は残っています。最新の内容と見比べてから、もう一度［書き写しを保存する］を押してください。」職員の名前は履歴の最後の変更から（読めないときは「別の職員が」）。最後の変更が自分なら「この問診は、あなたが先に保存しています（10:06）。内容を読み直しました。」（UI-6-7）。409 は自動で送り直さない |
| この問診が取り消された（409 `questionnaire-unlinked`・`questionnaire-context-mismatch`） | 注意「この問診は、この受付から取り消されました（職員、時刻）。入力は画面に残していますが、保存できません。［読み直す］を押すと、入力を捨てて今の状態を出します。」［書き写しを保存する］を押せなくする。前の患者の画面に別人の申告を出さない。知らせはこの1つだけにし、保存の知らせ・変更の知らせと重ねない（別の問診に替わったとき、60秒ごとの読み直しで分かったときも同じ）。知らせが出たとき、フォーカスが失われていれば（書いていた欄が押せなくなる）、知らせに移す。［読み直す］には移さない（続けて押した Enter で入力を捨ててしまう）。ほかのボタンなどにあれば動かさない |
| この受付から取り消した問診 | 「この受付から取り消した問診」の行（取り消した時刻・職員・理由）だけ。中身は開けない |
| 受付一覧で、問診が残る受付を取り消そうとした（409 `encounter-has-records`。6.8） | 問診だけなら「この受付に問診が残っているため、取り消せません。［問診を開く］で結び付けを取り消してから、もう一度取り消してください。」。ほかの記録もあれば「この受付に問診とほかの記録が残っているため、取り消せません。…」と、残っているものの名前と頼む相手を続ける。医事職員が自分で外せる問診を「医師に頼む」と書かない |
| 取消の受付 | 注意「この受付は取消です。画像の取り除きと、結び付けの取消だけできます。」。書き写し・添付・確認済みにするのボタンを押せなくする |
| 読むだけの職種（管理栄養士） | 書き込みのボタンを出さない。画像と書き写しは読むだけの欄の形。権限のない操作を試みた 403 は「この操作の権限がありません。必要なら管理者に頼んでください。」。ロック中の 403 は UI-6-6 のとおり、まずセッションを問い直す |
| 管理者 | 問診は読めない（403）。行き先の列に出さない。直接開いたときは「この画面を使う権限がありません。必要なら管理者に頼んでください。」 |
| 問診票（中身なし） | 「問診票（中身なし）。画像も書き写しもありません。」［確認済みにする］は押せない（画像か書き写しを足すと押せます） |

### 17.12 主な流れと手数（キーボードを含む）

| ID | 場面 | 始まり | 終わり | 目標（入力を除く操作／画面の移り変わり） | 数え方 |
| --- | --- | --- | --- | --- | --- |
| K-Q1 | 医事職員が問診票を添付して書き写す（CASE-04 の場面3） | 受付一覧を開いた状態 | 「書き写しを保存しました」が出た | 4 ／ 1（行を選ぶ →［問診を開く］→［画像を添付する］（ファイルを選ぶ操作を含めて1）→［書き写しを保存する］） | 添付の後、最初の未入力の欄にフォーカスが移る（UI-7-4）。欄の間の Tab は入力の側に数える |
| K-Q2 | 看護師が確認済みにする（場面4） | 受付一覧を開いた状態 | 「確認済み」が出た | 5 ／ 1（行を選ぶ →［問診を開く］→［確認済みにする］→ チェック → 窓の［確認済みにする］） | 画像のない問診ではチェックがなく 4。画像が2枚以上なら、画像の選びで2枚目以降を出す操作（枚数−1）を足す（見ていない画像があると押せない。17.7） |
| K-Q3 | 医師が申告を読む（場面5） | 診察画面で診察を始めた状態 | アレルギー（申告）・服用中の薬（申告）を読んだ | 0 ／ 0（まとまりが見える）。画像を見るのは［問診票を見る］→［閉じる］で 2 ／ 0 | 5.2 の参照の既定のタブ |

- 取り違えを直す流れ（取り除く・取消・結び付け直し・移す）は稀なので、手数の目標を置かない。観察で多いと分かったら足す。
- 画像の添付・［書き写しだけで始める］の応答を待つ間に、使う人が画面を押した・打ったときは、終わった後に欄（あり・なし・分からないの選択肢を含む）へフォーカスを移さない。フォーカスがページの外なら、完了の知らせに置く。待つ間は欄が押せず、フォーカスの場所では打っている人を見分けられないため（打った空白で「あり」が選ばれる。#1248）。画面を開いた直後の読み込み中に押した・打ったときも同じで、読み終えた後は見出しに置く（「未確認（変更あり）」の問診は「確認済みのあとの変更」の見出し）。
- キーボード（UI-7）：Tab の順は 見出しの行 → 画像の面（画像の選び → 大きさ → 画像を添付する → 画像 → 取り除く → 結び付けを取り消す）→ 書き写しの面（読み直す → 履歴 → 変更の表 → 項目の上から下）→ 操作の帯（保存 → 確認済みにする）。画像の選びは ←→ で動かす。あり・なし・分からないは矢印で選ぶ。画面を開いたとき、問診がなければ［問診票の画像を添付する］、あれば最初の未入力の標準の項目にフォーカスを置く（UI-7-4）。「未確認（変更あり）」の問診だけは、未入力の欄があっても「確認済みのあとの変更」の見出しから始める（何が変わったかを先に読むため。17.3）。窓は UI-7-6（Esc でやめる、開く前の場所に戻す、開いたボタンが消えていれば残っている知らせに移す、送信中もフォーカスを窓の中に残す）。近道のキー（ショートカット）は作らない（UI-7-7）。

### 17.13 QI-20（通し試験）が使う画面の要素

QI-20 は「医事職員が P4 の受付に問診票と結果票の画像を添付し、項目を書き写す。看護師が確かめる。医師の診察画面に「患者の申告」として出て、確かめた看護師・日時が分かる。P1 の画面には出ない」（CASE-04-R3）。要素は役割と名前で探せるように、次の名前で作る（`getByRole`）。

| 確かめること | 要素（名前は画面に出す文字のまま） |
| --- | --- |
| 対象の患者が分かる | 見出し「問診」の行に「対象：患者ID 0000401 架空 …」（準備した患者の値で探す）。領域「見比べる患者」の中に、氏名・カナ・患者ID・生年月日と年齢（V-07 の「患者の識別の項目」と同じ確かめ方。項目ごとに全体が入っていること） |
| 画像を添付できる・画像が出る | ボタン「画像を添付する」→ 完了の知らせ「画像を添付しました（HH:MM）。…」。画像は `img`（名前「問診票の画像 1枚目（添付 HH:MM 架空 事務子）」）。持参の書類（結果票）は種類の選びで「持参の書類」 |
| 書き写せる | グループ「アレルギー」「服用中の薬」のラジオ（あり・なし・分からない）、文の欄「主訴」「症状が始まった時期」「自由記述」。ボタン「書き写しを保存する」→ 完了の知らせ「書き写しを保存しました（HH:MM）。」 |
| 未入力を「なし」と出さない | 選んでいない標準の項目に、文字「未入力（まだ書き写していません）」が出る。その項目のグループに「なし」のラジオが選ばれていない（`not.toBeChecked`）。確認済みにする窓の表・X の問診のまとまりの同じ項目も、文字「未入力」で、「なし」の文字がその項目の行にない |
| 確かめる | 領域「確認の状態」に「未確認」→ ボタン「確認済みにする」→ ダイアログ「問診を確認済みにする」（患者の枠・内容の表・チェック「画像の氏名・生年月日が、上の患者と合っていることを確かめた」。最初のフォーカスは「やめる」。Enter を続けて押しても確認済みにならない。チェックなしでは「確認済みにする」が押せない。QI-20 は画像が2枚（問診票と結果票）なので、2枚目を画像の選びで出す前は、チェックが押せず「確認済みにできない理由：まだ見ていない画像があります（2枚目）。」が出る。2枚目を出してから窓を開き直す）→ 領域「確認の状態」に「確認済み」と「確認済み：架空 看子（看護師）…」 |
| 医師の面に出る | 診察画面の領域「問診（患者の申告）」に、「確認済み」・確かめた看護師の名前・日時・申告の項目。ボタン「問診票を見る」で画像が出る |
| P1 の画面に出ない | P1 の診察画面の同じ領域に「この受付に問診はありません。」。P1 の画面のどの `img` も P4 の問診票を指さない |
| 取消 | ボタン「結び付けを取り消す」→ ダイアログ「問診の結び付けを取り消す」（理由なしでは「結び付けを取り消す」が押せない）→ 取消の後、この画面に「この受付から取り消した問診」だけが出て、画像・書き写しの要素がない |

試験の名前に V・HZ の ID を入れるときは、17.15 の「確かめる状態」の全項目を確かめるか、確かめていない項目を名前に書く（`ux-design-quality.md` 4.2。V-03 は項目ごと）。

### 17.14 API・セキュリティの見出しへの頼み（この PR で 7.2 の表を直した）

1. 読み（7.2）の `confirmation` に `confirmedEntryVersionNumber`（確かめた時点の入力の版。なければ null）・`confirmedEntryEnteredBy`（その版の入力の職員）・`confirmedByAlsoChanged`（17.6 の R1）・`confirmedStandardAnswers`（確かめた時点のアレルギー・服用中の薬の答え。未入力は `answered: false`）を足す。決め方は DB の言葉で 5.7（今の確かめ・前の確かめ・確かめた範囲の変更・表示用の変更の種類）と 7.2 に書いた。`confirmedByAlsoChanged` が数える「移した」は、DB の `image_attached` の変更のうち画像の行に `transferred_from_image_id` があるもの（DB に `image_transferred` の種類はない。PR #904 のコードのレビュー M1）。表も CHECK も変えない（照会で決まる）。`confirmedEntryEnteredBy`・`confirmedStandardAnswers` は、60秒ごとに読み直す X と処方の面が履歴を読まずに済むように足した（M2。案2の「履歴にも自動の読み直しの口と `openToken` を置く」は採らない：履歴は入力の全版と画像の取り除きの理由まで返す重い読みで、60秒ごとに読むと監査の行と応答が大きくなるうえ、面が要るのは確かめた時点の2項目と職員1人だけのため）。
2. 履歴（7.2）の応答に、`changes`（変更ごとの `changeNumber`・表示用の `kind`・`at`・`by`）、`confirmations`（確かめごとの `confirmedThroughChangeNumber`・`confirmedAt`・`confirmedBy`・`confirmedProfession`。変更の番号を持たないので変更と別の並び）、入力の版の答えの全体・`freeText`・その版の `unansweredStandardKinds` を足す（確かめた時点と今を並べるため。「未入力」を画面が推し量らない。HZ-401）。表示用の `kind` の `image_transferred` は DB の種類でなく、サーバーが導く（5.7）。履歴は人の操作でだけ読む（6.9）。
3. 職員の項目（`linkedBy`・`enteredBy`・`attachedBy`・`confirmedBy`・`confirmedEntryEnteredBy`、履歴の `by`・`confirmations` の `confirmedBy`）は `{staffId, displayName}`。画面が比べるのは `staffId` の一致だけ（17.6）。
4. 画像を `fetch` → `Blob` → `blob:` の URL で `<img>` に出す（17.10）ので、全体の CSP に `img-src 'self' blob:` を足す（`data:` は許さない。14節）。セキュリティのレビューにかける（16節の11）。
5. 確認済みの問診を直すときの理由（`correction_reason`。16節の9の1）は実装の PR #933 で足し、今の結び付けに確かめがある問診への理由なしの入力は 400 `correction-reason-required` にした（6.4 の5）。画面は理由の欄を作る（17.5）。
6. 一覧の口（受付一覧の応答）に問診の状態は足さない（17.16 の未決）。
7. 試験の行：上の1〜3の項目のサーバー側の受入テストは 12.1 の QI-29（受入テストの PR #902 へ申し送る。PR #904 のコードのレビュー M3）。

### 17.15 実装の後に何を見て確かめるか

「確かめる状態」には、画面の大きさ・職種・開く患者と受付のデータ・どこまで操作した状態かを書く。通し試験は、領域でなく項目ごとに確かめる（`experience-design.md` 7節）。

| ID | 主張 | 確かめる状態 | 確かめ方 | 担当 |
| --- | --- | --- | --- | --- |
| V-QI-01 | 画面Qで、見比べる患者（患者ID・氏名・生年月日と年齢）と画像の枠が同時に見える。帯1・帯2・見出しの行・操作の帯が動かない（V-01）。画像の枠の高さが 160px 以上 | 1366×660 と 1366×768。医事職員。氏名・カナが最も長い患者（カナ 12〜13字）、画像2枚（縦長の A4・端末の写真で向き 6）、アレルギーあり。添付直後（完了の知らせあり） | 通し試験。「見比べる患者」の患者ID・氏名・生年月日と年齢の文を、準備した患者の値で探して全体が入っていること（`toBeInViewport({ ratio: 1 })`）、画像の枠の高さ（`boundingBox()`）、帯1・帯2の項目。1920×1080 は撮影の見比べ | `qa`（QI-20 の通し試験と同じファイルに足す） |
| V-QI-02 | 未入力を「なし」と出さない（書き写しの面・確認済みにする窓・X のまとまり・処方の申告の行）。画面が答えの一覧から推し量らない | 1366×768。アレルギー・服用中の薬の答えの行がない問診（主訴だけ答えた版）。医療機関に標準の項目がない種類。読みの応答の `unansweredStandardKinds` を差し替えた画面の試験 | 通し試験と画面の試験。項目ごとに（アレルギー、服用中の薬）、各面で文字「未入力」があり、その項目の行に「なし」がなく、ラジオが選ばれていない。応答の `unansweredStandardKinds` を差し替えると表示が変わる（推し量っていないこと） | `qa` |
| V-QI-03 | 確認の状態3つが、文字と形で見分けられ、変更ありが「確認済み」と読めない。確認済みのあとの変更の表が、アレルギーの変更を先頭に出す | 1366×768。看護師が確認済みにした後、医事職員がアレルギーを「あり」から「なし」に直し、画像を1枚取り除いて別の1枚を添付した（差し替え。枚数は同じ）問診を、看護師が開き直した状態 | 通し試験。見出しの行・書き写しの面・左の行き先の列の状態の文字（「未確認（変更あり）」）、表の最初の行が「アレルギー」で「変わった」、確認済みの時点の値と今の値。表に「画像」の行があり「差し替え」の文字が出る（枚数が同じでも出る。R2）。白黒の撮影で3状態の見分け（撮影の見比べ） | `qa` |
| V-QI-04 | 診察の後の変更が、開き直さずに医師の面へ出る。処方の面で V-03 が崩れない | 1366×660 と 1366×768。医師。処方の下書き2行以上・アレルギーあり（台帳）。診察を始めた後に、医事職員が問診を入力（API）。60秒の時計を進める | 通し試験。まとまりの「診察を始めた後に問診が変わりました」と、処方の申告の行（「患者の申告：」）が更新され、台帳のアレルギーの文・申告の行・処方の1行目と2行目の薬の名前と量・SOAP の4欄の見出しが項目ごとに見える（V-03）。処方の申告の行の出す条件（17.9 の表）を行ごとに確かめる：今の申告が「なし」の問診を、未確認・確認済み・確認済みの時点も「なし」の変更ありの3つで開き、どれでも処方の面に「患者の申告：」の囲みがなく、「なし」の文字が処方の面にない。確認済みの時点が「あり」で今が「なし」の問診では、囲みに「なし」と「確認済みの時点は あり」が両方ある（片方だけを確かめて通る書き方にしない）。「あり」「分からない」「未入力」の問診では囲みが出る。60秒の時計を進めて読み直したとき、「あり」から「なし」への変更が読み直しだけで前の値つきに変わり、その間に履歴の口（`…/history`）への要求が1つもない（要求を数える。M2。ADR-0032 の決定4） | `qa` |
| V-QI-05 | 遅れて届いた画像・問診・書き込みの応答を捨てる（HZ-006・HZ-007） | 1366×768。P1・P2 の2人。P1 の画像の応答を止め、P2 を開き、P1 の応答を届かせる。逆の順。P1 への添付の応答を止めて P2 を開く。60秒の読み直しの応答も | 通し試験（応答を遅らせる）と画面の試験。P2 の画面の `img` が P1 の画像を指さない（`src` の `blob:` を作った問診で確かめる）、完了の知らせが出ない、帯2と本体が同時に P2 になる | `qa` |
| V-QI-06 | 確認済みにする窓：患者・内容・チェック・Enter・409。窓の中で患者と実行が留まる。見ていない画像があるとチェックを押せず、409 で画像の集まりが変わるとチェックが外れる（13節の「見ていない画像まで確認済みにする」） | 1366×660 と 1366×768。看護師。自由記述が長く（5行）、項目が10ある問診で、画像2枚。(a) 1枚目だけ画像の枠に出して窓を開いた直後、(b) 2枚目も出してから開き直した直後、(c) 内容の区画を最後までスクロールした後、(d)「確認済みにしています…」の間、(e) チェックを入れた後に別の職員が画像を1枚添付し（API）、押して 409 になった後、(f) 別の職員が書き写しだけを直し 409 になった後 | 通し試験（V-07 の窓の表の外。窓ごとに足す）。患者の識別を項目ごとに（V-07 の「患者の識別の項目」）、内容の表の行ごとの文字（変わった項目が先頭）、チェックがないと押せない、Enter を続けても確認済みにならない。(a) でチェックが押せず（`toBeDisabled`）、文「まだ見ていない画像があります（2枚目）」と、表の画像の行の「まだ見ていない」がある。(b) でチェックが押せる。(e) で表が読み直した内容（画像3枚）になり、チェックが外れ（`not.toBeChecked`）、押せず、「新しい画像（3枚目）を、まだ見ていません」がある。窓を閉じて3枚目を出すと押せる。(f) でチェックが外れない（画像の集まりが同じ）。画面の試験でも、画像の ID の組だけを変えた 409（枚数が同じ差し替え）でチェックが外れることを確かめる | `qa` |
| V-QI-07 | 取り除く窓・結び付けの取消の窓：種類・結果の文・押せない理由・最後の1枚の注意。取り除いた後、前の患者の履歴で画像が開けない | 1366×768。「別の患者のもの」で取り除く：画像2枚の問診で1枚、画像1枚の問診で1枚（最後の1枚）。理由を入れる前 | 通し試験（QI-22 の画面側）。種類の4つが文字で出る・初めは選ばれていない・選ぶまで押せない（理由の文字）、選んだ後の結果の文、最後の1枚の注意と［結び付けの取消に進む］、取り除いた画像に「画像を開く」の操作がない | `qa` |
| V-QI-08 | 結び付け直し・画像を移す窓：結び付け先の患者の枠と画像が、窓の中でスクロールせずに同時に見える。結び付けた後は「未確認」 | 1366×768。画像2枚の問診を P1 から取り消し、P4 の受付で窓を開く。移す窓は P2 の画像を P4 へ | 通し試験。窓の患者の識別を項目ごとに、画像の枠が窓の中に入っていること、チェックがないと押せない、2枚目を出す前はチェックが押せず「まだ見ていない画像があります（2枚目）」が出る、結び付けた後の確認の状態が「未確認」、一覧に前の患者の氏名が出ない | `qa` |
| V-QI-09 | 書き写した職員と確かめた職員が同じとき「書き写しと同じ職員」の印が、確認の状態の行・X のまとまり・確認済みにする窓（あなたが入力した文）に出る。別の職員なら出ない | 1366×768。同じ看護師が書き写して確認済みにした問診と、医事職員が書き写し看護師が確認済みにした問診。加えて、医事職員が書き写し看護師が確認済みにした後、同じ看護師が画像を1枚取り除いて確認し直した問診（R1） | 通し試験（2人の職員）。印と文の有無。R1 の問診では、確認し直す窓に「前の確認のあとの変更（画像を取り除いた …）は、あなた（…）が行いました。」が出て、確認済みにした後の確認の状態の行と X のまとまりに「書き写しと同じ職員」の印が出る（`confirmedByAlsoChanged`）。書き写しを直した・画像を移した場合と、false になる場合は、通し試験にせずサーバーの QI-29 で確かめる（画面は真偽をそのまま出すだけのため） | `qa` |
| V-QI-10 | 手数 K-Q1〜K-Q3（体験の設計 6節の K-29〜K-31） | 17.12 の始まりと終わり | 通し試験（`caseMeter`） | `qa` |
| V-QI-11 | X.参照の既定のタブで、問診のまとまりの見出し（日付・本日・状態）・アレルギー（申告）・服用中の薬（申告）が、スクロールせずに見え、予診の値の最初の1つ（V-04）が押し出されない | 1366×660 と 1366×768。医師。本日の予診（血圧・脈拍・体重）を記録した受付。問診が `changed-after-confirmation` かつ診察を始めた後の変更あり（まとまりが最も高い状態。アレルギーだけ・アレルギーと服用中の薬の両方が変わった）。**約束する申告の字の長さ**（#821。服用中の薬の1つの値。長い氏名で測った）：1366×660 は、アレルギーだけが変わったとき30字まで、両方が変わったとき11字まで。1366×768 は、アレルギーだけなら80字まで、両方なら60字まで。これより長い申告は切らずに出し、血圧は面を送って読む。**この受付より後の受付があるという注意が一緒に出ているときは、1366×660 でも 1366×768 でも約束しない**（768 で約40px、660 で約120px 足りない） | 通し試験（11字だけ。ほかの字数は #821 の実装で、画面の文字を差し替えて測った）。まとまりの見出し・アレルギーの行・服用中の薬の行・予診の見出しと血圧の値を項目ごとに | `qa` |
| V-QI-12 | 見た目：画像の枠・見比べる患者の帯・印・注意の形・確認の状態・窓の幅・揃い | 1366×768 と 1920×1080。見本と同じ場面 | 撮影の見比べ（見本 `qi-*.html`）と画面の確認（目で見る）。試験にしない：見た目の揃いは機械で数えにくい | 実装者・`ux-designer` |

- 試験にしないと決めた主張：窓の幅・印の形・白黒での見分け（V-QI-12 の撮影の見比べ）。表示の補助（ボタンの出し分け）は画面の単体の試験で表の行ごとに確かめ、通し試験にしない（守りはサーバーの 403・409）。
- ロックで消えた書き写しの知らせ（17.16 の Q3）は、画面の試験（`questionnaireLockNotice.acceptance.test.tsx`、`questionnaireSaveOutcome.test.tsx`）で確かめる。

### 17.16 外れること・決まりの不足・未決

**決まりから外れること（理由つき）**

- 窓の幅を 960px にする（結び付け直し・画像を移す）：`visual-design.md` 5.9 は「幅は 720px まで」。画像の氏名を読んで見比べるので、画像の枠を 720px より広く取る必要がある。直しのチケット：5.9 に「見比べる窓の幅（960px）」を足す。
- 確かめの窓の患者の枠の見出しを「対象の患者（結び付け先）」「対象の患者（移す先）」にする：`ui-writing.md` 3.4 の型は「対象の患者：」。結び付け直しでは、窓を開いた画面の患者が結び付け先であることを言葉で分けるため（取り消す元の患者の名前は出さない）。

**体験の設計に足す行**（#545 の PR が `experience-design.md` を直しているので、その取り込みの後に、別のPRで足す。重ならないよう、この PR では `experience-design.md` を直していない）

- 3.2：開いている患者の組に「問診【M3-17】 Q 医師・看護師・医事職員（書き込みと読み）・管理栄養士（読むだけ）」。3.3：「本日の受付」の下の字下げ項目に「問診（状態）」。
- 5.3：選んだ行の帯の並びを［診察画面を開く］→［予診を開く］→［会計連携を開く］→［問診を開く］→［患者を開く］…とする（先頭の既定の操作は変わらない）。5.4：C の「本日」の段に「問診：…」の状態の文字と［問診を開く］。
- 6：K-Q1〜K-Q3（17.12）。番号は、`lab-results-review.md` の末尾が K-10 として足す案を持つので、ぶつからないよう仮に「K-Q」とした。体験の設計に足すときに通し番号にする（K-Q1〜K-Q3 は K-29〜K-31 として足した。#546）。7：V-04 に問診のまとまりを足すか V-QI-11 を別の V として足すかを決める。

**決まりに足すこと（直しのチケットの案。PR 本文にも書いた）**

1. `ui-guidelines.md` 4節：問診の確認の状態（未確認／確認済み／未確認（変更あり））、「未入力」の印、「書き写しと同じ職員」の印、診察を始めた後の変更の印を、状態の表に足す（UI-4-2：新しい状態を足すときは表に足してから画面に使う）。
2. `ui-writing.md` 6.4：未入力／患者の申告／書き写し／結び付けを取り消す／結び付けを待つ問診／移す先を待つ画像／見比べる患者／確認済みのあとの変更／まだ見ていない（画像）を、用語集に足す。
3. `visual-design.md` 5.9：見比べる窓の幅（960px）、見比べる患者の帯の形を足す。

**未決（確かめる担当・PM への問い）**

- Q1（臨床安全）：書き写した職員と同じ職員の確認を、止めずに印で見せる（17.6）でよいか。止める場合は、確認が残らず医師が「未確認」を読む運用になる。→ PR #904 の臨床安全のレビューで同意を得た（R1 の、確認済みのあとの変更をした職員との比べを 17.6 に足した）。
- Q2（臨床安全）：確認済みにする窓のチェック1つ（画像の氏名・生年月日を確かめた）は、形だけの確認になる恐れと、見比べを言い切らせる効果のどちらが大きいか。→ チェックは1つのままでよい、ただし対象を画面に出た画像に限る（S1。17.7 に決めた）。
- Q3（臨床安全・設計）：問診の書き写しは下書きを持たず、ロック・セッションの失効で保存していない入力が失われる（UI-6-3 の例外）。許すか、項目ごとの途中保存を足すか。予診と同じ扱い。→ PR #904 の臨床安全のレビューで、失うことは許してよいとされた（「未入力」を「なし」と出さないので、失っても多くは安全な側（未入力のまま）に倒れる）。**残る問い（R3）**：保存済みの「なし」を「あり」に直している途中に失うと、「なし」のまま残る（危ない側）。ロックを解いた後に、患者の情報を含まない印だけで「問診の画面に保存していない入力がありました。消えています。」を出すかを、実装の PR で決める（画面を作り直す共通の仕組み（`web-shell.md` 3節）に関わるため。出すなら、ロックの前に「問診の画面に保存していない入力がある」という真偽だけを記憶に残し、氏名・患者ID・入力の中身は残さない。どの患者の問診かを書かないので、職員は受付一覧から開き直して確かめる）。→ **出すと決めた**（https://github.com/taiki510/ZERO/issues/546#issuecomment-8103596616 の 4-c）。ロックを解いた後、業務の枠の本体の先頭に、注意「問診の画面に、保存していない入力がありました。画面のロックで消えています。問診を開き直して、直した内容が入っているか確かめてください。」（`role="status"`。フォーカスは移さない）を出す。
  - 覚えるのは、ロックしたときに保存していない入力があったかの真偽だけ（画面の状態の中だけ。ブラウザの保存領域に書かない）。ロック画面には何も出さない。
  - 出すのは、同じ医療機関の同じ利用者が解いたときだけ。別の利用者が入った・別のタブで別の利用者がロックした・ログアウトした・セッションが失効した後は、出さずに捨てる（前の人の作業のことを知らせない。REQ-204）。
  - 消すのは、問診の画面を開いた・別の患者を開いた・患者を閉じた・もう一度ロックしたとき。時間では消さない（UI-4-7）。
- Q4（臨床安全）：処方の申告の行を「確認済みの「なし」以外」に出す（17.9）でよいか。→ 直した：「なし」は確認の状態を問わず出さず、確認済みの時点の「あり」「分からない」から変わったときだけ前の値を添えて出す（S2。17.9 の表）。
- 後続の提案（作らない）：(a) 受付一覧の行に問診の状態の印を足す。状態の列は 1366 で余りがない（V-05 の注。#872）ので、足すなら状態の列の再設計と一緒。看護師が確認待ちの問診を探す手段は、いまは患者を開いて行き先の列の「問診（状態）」を見る。確認待ちの一覧（業務の組）の要否は観察で決める。(b) 過去の受付の問診を見る面（`GET /patients/{patientId}/questionnaires`）。時系列（16節の7）と一緒に決める。(c) 申告から台帳へ（医師が確認して記録する操作）。REQ-102 の5の範囲の外。(d) X.参照のタブ名に問診の変更の件数を足す案は、タブの列が2行になって V-02 の高さを使うので採らなかった。(e) 画像を別の窓で大きく見る操作は観察で足す（17.2）。(f) 画像のない問診の「確認済み」に、医師の面で「画像なし」を添える案（PR #904 の臨床安全のレビュー R4）は見送った（X のまとまりに画像の枚数が出るので、読めば分かる）。

### 17.17 後から決めたこと（チケットの【画面の設計】のコメントの写し）

受入テスト（PR #1118）で「設計にない・決まっていない」とされた点への、`ux-designer` の答え（#546 のコメント 8021817271）。17.1〜17.16 と食い違うところは、この節を優先する。番号（2・3・5）はコメントのまま。1（`staffId`）と 7〜10 は 17.18。

#### 2. 画像の種類（問診票／持参の書類）

**部品**：ラジオ2つ。選択欄にはしない（2つしかなく、今どちらかが常に見えるため。根拠：一般の原則）。

- `radiogroup`、名前「添付する画像の種類」（読み上げだけ。画面には出さない）
- `radio`「問診票」（`kind=questionnaire`）、`radio`「持参の書類」（`kind=brought_document`）

**置き場**：画像の面の見出しの行の右端。［画像を添付する］も `viewer-bar` からここへ移し、隣に並べる。

```
| 画像（2枚）          (●)問診票 ( )持参の書類 [画像を添付する] |
| 完了 画像を添付しました（09:58）。…                          |
| 見比べる患者：…                                             |
| [問診票 1枚目][持参の書類 2枚目 まだ見ていない] [幅に合わせる|等倍] |
```

- 画像の面の中に行を足すと画像の枠が低くなる（V-QI-01 の 160px）ので、見出しの行に置く。見本を一時的に直して 1366×768 で撮り、1行に収まることを見た。
- 見出しの文字は「問診票の画像」でなく「画像（2枚）」。持参の書類も数えるため。領域の名前（`aria-label`「問診票の画像」）は変えない。
- Tab の順（17.12 の画像の面）：種類 → 画像を添付する → 画像の選び → 大きさ → 画像 → 取り除く → 結び付けを取り消す。

**ふるまい**

| 場面 | 決まり |
| --- | --- |
| 初めの値 | 「問診票」。種類を誤っても患者の取り違えにはならず、画像を見れば分かるので、既定を置く（根拠：推測。ほとんどが問診票のため） |
| 添付が済んだ・患者や受付を切り替えた | 「問診票」に戻す（前の選びを次の画像・次の患者に引き継がない） |
| 添付に失敗した・結果が分からない | 選びを残す |
| 添付中・結果が分からない間・取消の受付 | ラジオもボタンも押せなくする |
| 送る種類 | ファイルを選び終えた時点の選び |
| 問診がない（空の状態） | 同じラジオを空の状態のボタンの上に置き、見出しの行には出さない（添付のボタンを2つ出さない）。ボタンは「問診票」なら［問診票の画像を添付する］、「持参の書類」なら［持参の書類の画像を添付する］ |
| 読むだけの職種 | ラジオもボタンも出さない |

**添付した後の見せ方**

- 画像の選び：「問診票　1枚目」「持参の書類　2枚目」。枚数の番号は種類によらず通しで数える（窓の「まだ見ていない画像があります（2枚目）」と合わせる）。
- `img` の名前：「問診票の画像 1枚目（添付 …）」「持参の書類の画像 2枚目（添付 …）」。
- 種類を誤ったとき：直す操作は足さない。［この画像を取り除く］の「その他」（理由の例：種類の誤り）で取り除き、添付し直す。

#### 3. 決まっていない文

知らせは共通の `Notice`。`HH:MM` は Asia/Tokyo。

##### 3-A. 読みが 403 `access-reason-required` になったとき

最初の読み・［読み直す］・60秒ごとの読み直し・画像・履歴のどれで返っても同じ扱いにする。

| 面 | 出すもの |
| --- | --- |
| 画面Q | エラー「問診を表示できません。この患者を開く理由が要ります。患者を開き直し、開く理由を選んでください。」 |
| 画面Q（保存していない入力があったとき） | 上の文に「保存していない入力は、保存されていません。」を足す |
| 診察画面の問診のまとまり、窓［問診票を見る］ | 画面Q と同じエラー（1行目の文だけ） |
| 処方の面の申告の行 | 行ごと消す。知らせは問診のまとまりだけに出す |

- 申告・画像・確認の状態・変更の表を消し、`blob:` を解放する。書き写しの欄も出さない。開いている確かめの窓は閉じる。
- 「この受付に問診はありません。」は出さない。確認の状態のラベルも出さない（左の列は「問診」だけ）。
- 60秒ごとの読み直しは止める。SOAP・処方の入力には触れない。
- 保存していない入力が消えるのは UI-6-3 の例外とする。理由なしでは申告を見せられず、書き写しの欄には保存済みの申告も混ざるため（日付をまたいだ・受付が取り消されたときに限られる。根拠：推測）。
- 403 でも `access-reason-required` 以外は、先にセッションを問い直す（UI-6-6）。

##### 3-A'. 60秒ごとの読み直しが、通信などで失敗したとき（同じ穴なので一緒に決める）

- 中身は消さず、問診の面・まとまりの先頭に、印「古い表示」と、注意「問診を読み直せませんでした（10:15）。表示は 10:12 の内容です。［読み直す］を押してください。」を出す（病名の面と同じ形。HZ-408）。診察画面のまとまりにも、この間だけ［読み直す］を出す。
- 次に読めたら、印と注意を消す。403 `refresh-not-opened` もこの扱い（［読み直す］は人の口で読み、`openToken` を取り直す）。

##### 3-B. 60秒ごとの読み直しで変更が届いたとき

判定は応答の `changeNumber`。このタブで自分が行った操作の番号までなら、何も出さない。応答からは変えた職員が分からないので、「別の職員が」と書かない。`（10:06、画像を添付した）` は `lastChangedAt`・`lastChangeKind` から出す（言葉は 17.8）。

| 場面 | 出すもの | 中身 |
| --- | --- | --- |
| 画面Q、保存していない入力がない | 注意「問診が変わりました（10:06、画像を添付した）。最新の内容を表示しています。」 | 最新に替える。見ていた画像が残っていれば、そのまま出し続ける。取り除かれていれば枠から外し、残りの1枚目を出す |
| 画面Q、保存していない入力がある | 注意「問診が変わりました（10:06、書き写しを直した）。あなたの入力は残っています。［読み直す］を押して、最新の内容と見比べてください。」 | 画像と確認の状態だけ最新に替える。書き写しの欄と、送る `expectedChangeNumber` は、［読み直す］まで変えない |
| 確認済みにする窓など、窓を開いている | 窓の中には何も出さない | 窓の内容と `expectedChangeNumber` は開いたときのまま。押したときの 409 で知らせる（17.7） |
| 診察画面 | 足さない | 17.8 の「診察を始めた後に問診が変わりました…」のまま |

「確認済みのあとの変更」の表が出ているときは、17.10 の文（「…［読み直す］を押すと、変更の表を読み直します。」）を代わりに出し、2つ重ねない。

**［読み直す］を押した後・保存の 409 `questionnaire-changed` で読み直した後の、書き写しの欄**（HZ の候補。17.11 の「最新の内容と見比べてから」の中身）：

1. 職員が触っていない欄は、最新の内容に替える。
2. 触った欄は入力を残す。保存されている内容と違えば、欄の下に「今保存されている内容：あり　ペニシリン（発疹）」と出す（答えがなければ「今保存されている内容：未入力」）。
3. `expectedChangeNumber` は、1・2 を画面に出したのと同じ更新で進める。番号だけを先に進めない。
4. 自動で送り直さない。職員が［書き写しを保存する］を押す。

試験の案：主訴だけを書きかけた間に、別の職員がアレルギーを「なし」から「あり」に直す。409 の後に保存したとき、送る本文のアレルギーが「あり」になっている。

##### 3-C. 結果が分からないとき（応答がない・5xx）

どれもエラー。「できませんでした」と言い切らない。ボタンの文字を「確かめる」に替え、**同じ `requestId`・同じ中身**で送り直す。

| 操作 | 文 | ボタン |
| --- | --- | --- |
| 画像を添付する | 「画像を添付できたか確かめられませんでした。［添付されたか確かめる］を押してください（同じ画像をもう一度送ります。二重には添付しません）。」 | ［添付されたか確かめる］ |
| 確認済みにする | 「確認済みにできたか確かめられませんでした。［確認済みになったか確かめる］を押してください（同じ内容でもう一度送ります。二重には記録しません）。」 | ［確認済みになったか確かめる］ |
| 結び付けを取り消す | 「結び付けを取り消せたか確かめられませんでした。［取り消されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取り消しません）。」 | ［取り消されたか確かめる］ |
| 画像を取り除く | 「画像を取り除けたか確かめられませんでした。［取り除かれたか確かめる］を押してください（同じ内容でもう一度送ります。二重には記録しません）。」 | ［取り除かれたか確かめる］ |
| 問診を結び付ける | 「問診を結び付けられたか確かめられませんでした。［結び付いたか確かめる］を押してください（同じ内容でもう一度送ります。二重には結び付けません）。」 | ［結び付いたか確かめる］ |
| この問診へ移す | 「画像を移せたか確かめられませんでした。［移されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には移しません）。」 | ［移されたか確かめる］ |
| 書き写しだけで始める | 「問診を始められたか確かめられませんでした。［始められたか確かめる］を押してください（同じ内容でもう一度送ります。二重には作りません）。」 | ［始められたか確かめる］ |

- 書き写しの保存は、ボタンの名前を替えず、欄も書けるままにする（入力が画面に残るので）。文と続きの扱いは、下の「書き写しの保存の結果が分からないとき」。
- 置き場：添付・書き写しだけで始めるは、画像の面の先頭（「画像を添付しました」と同じ場所）に文とボタンを並べる。窓の操作は窓の中で、ボタンは実行のボタンと置き換える。
- 窓では、理由・チェック・選びを変えられなくし（中身が変わると同じ送信にならない）、［やめる］を［閉じる］に替える。文が出たら、フォーカスを文に移す。
- 分からない間は、画面Q のほかの書き込みのボタンも押せなくする。完了の知らせ・「確認済み」・「この受付から取り消した問診」は出さない。結び付け・移す操作では、選んだ問診・画像の中身を、結び付け先の患者の画面に出さない。
- ［閉じる］を押したら、画面Q の先頭に同じ文の前半と「［読み直す］を押して、今の状態を見てください。」を残す（例「結び付けを取り消せたか確かめられませんでした。［読み直す］を押して、今の状態を見てください。」）。読み直せたら消し、書き込みのボタンを戻す。
- 問診のない受付で画像を移すとき（問診を作ってから続ける）は、作る要求と続きの要求のそれぞれの `requestId`、患者・受付を持っておき、作るところから順に送り直す。続きの要求は、作った応答の問診IDと、最初の患者・受付で送る。画像の添付は1つの要求（6.2a）なので、最初と同じ `requestId`・患者・受付・種類・ファイルで、その要求を送り直す。どちらも**「今開いている患者」を読み直して使わない。** 患者を切り替えたら、続きも送り直しも送らずに捨てる。

**確かめ直しの答え**

| 答え | 出すもの |
| --- | --- |
| 200・201 | ふつうの完了の知らせ |
| また応答がない・5xx | 同じ文のまま |
| 409 `questionnaire-changed` | 1回目は通っていない。注意「画像は添付されていませんでした。問診が変わっています（10:06、書き写しを直した）。最新の内容を見てから、もう一度操作してください。」（始めの1文は操作ごとに：「確認済みになっていませんでした。」「結び付けは取り消されていませんでした。」「画像は取り除かれていませんでした。」「問診は結び付いていませんでした。」「画像は移されていませんでした。」）。読み直して出し、次は新しい `requestId` にする。確認済みにする窓は 17.7 の 409 と同じく、窓の中で差し替える |
| 409 `questionnaire-unlinked`・`questionnaire-context-mismatch` | 通ったかは分からない。17.11 の「この問診は、この受付から取り消されました…」を出し、できた・できなかったとは書かない |
| 403 | セッションを問い直し、ロック中でなければ「この操作の権限がありません。必要なら管理者に頼んでください。前の操作ができたかは、［読み直す］で確かめてください。」 |
| ほかの 4xx | その操作のふつうの誤りの文 |

**書き写しの保存の結果が分からないとき**（後から決めた。https://github.com/taiki510/ZERO/issues/546#issuecomment-8103596616）

エラー「書き写しを保存できたか確かめられませんでした。入力は残っています。通信を確かめて、もう一度［書き写しを保存する］を押してください（二重には保存しません）。」を、操作の帯の上に出す。［書き写しを保存する］は、中身が同じなら同じ `requestId` で送る。欄に打つと知らせは消えるが、**前の保存の結果が分からないことは、保存が 200・201 で返るか、［読み直す］で読めるまで覚えておく**（60秒ごとの読み直しでは忘れない。別の患者・別の受付には持ち込まない）。

| 次に起きたこと | 出すもの |
| --- | --- |
| 200・201 | 完了「書き写しを保存しました（10:05）。」 |
| 200・201 だが、今の版を後から別の職員が書いている | 注意「あなたの書き写しは保存されましたが、その後に別の職員（架空 看子）が書き写しを直しています（10:31）。今の内容を見てください。」（送り直しには前の保存の答えが返るため） |
| また応答がない・5xx | 同じ文のまま |
| 403 | エラー「この操作の権限がありません。必要なら管理者に頼んでください。前の保存ができたかは、［読み直す］で確かめてください。」（結果が分からないときだけ、後の文を付ける） |
| 400・404・409 で断られ、読み直した今の内容が入力の全部と同じ | お知らせ「今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。」。受付が取り消されていたら「この受付は、画面を開いた後に取り消されました。」を続ける。409 `questionnaire-changed` では、結果が分からない後でなくても同じ |
| 同じく断られ、今の内容が入力と違う | ふつうの断りの文（17.11） |
| 同じく断られ、読み直しもできない | エラー「書き写しを保存できたか確かめられませんでした。入力は残っています。［読み直す］を押して、今の状態を見てください。」 |
| 保存せずに［読み直す］を押した | 今の内容が入力と同じなら完了「書き写しは保存されています。」。違えば知らせを消す（入力は残る）。読めなければ、知らせを残す |

この問診が取り消されていたら、どの場合も 17.11 の知らせだけを出す。

#### 5. 管理栄養士が画面Q を開く入口

**入口**：左の行き先の列の「開いている患者」の組。基本情報の次に「本日の受付」の見出しを置き、その下に字下げして「問診」を出す（体験の設計 3.3 の形）。一覧の帯にボタンは足さない。

**流れ**：栄養指導の一覧（NW1）で行を選ぶ →［患者を開いて依頼を見る］か［患者を開く］→ 左の列の「問診」。開いた最初の画面（依頼・基本情報）は変えない。

- **受付ID は、NW1 の行の `encounter.encounterId`** を、患者を開く操作に渡す（`nutritionOpen` と同じ形）。患者ID と開いた回の `token` を一緒に持ち、どちらかが今と違えば使わない。患者を開き直す・閉じると捨てる。防ぐ誤り：前に選んだ行の受付で、別の患者の問診を開く（HZ-006）。
- 出す条件：権限 `questionnaire.import.view` があり、上の受付ID があるとき。`encounter` が `null`（本日の受付なし）なら、見出しも「問診」も出さない（3.3 の「今日の受付がなければ出さない」）。患者を探す・予約一覧から開いたときも出ない。
- 名前は、開くまで「問診」だけ。状態を出すために先に読まない（読むだけで閲覧の記録が残る）。開いた後は「問診（未確認）」のように状態を付ける。
- **受付の読み `GET /encounters/{id}` を呼ばない。** 管理栄養士は `appointment.manage.view` を持たず 403 になる。左の列は「本日の受付」、画面Q の見出しの行は「問診　対象：患者ID … 氏名　本日の受付」とし、受付時刻・診療科は出さない。
- 医師・看護師・医事職員の入口（受付一覧の［問診を開く］など）は 17.1 のまま。

**管理栄養士が見る画面Q**（17.11 の「読むだけの職種」に足す）

| 場所 | 中身 |
| --- | --- |
| 見出しの行の右 | ［栄養指導の一覧に戻る］（受付一覧の権限がある職員は［受付一覧に戻る］のまま） |
| 書き写しの面の先頭の文 | 「患者の申告です。アレルギー・服薬の記録とは別のものです。」（書き写す人向けの文は出さない。申告を記録と読ませない。REQ-102 の5） |
| 答え | 欄でなく文字。未入力は「未入力（まだ書き写していません）」 |
| 操作の帯、画像の下の行 | 出さない |
| 残す操作 | 画像の選び、大きさ、読み直す、問診の履歴を開く |
| 確認の状態・変更の表・各種の印 | ほかの職種と同じ |
| 問診がない | 「この受付に問診はありません。同じ日の別の受付の問診は、ここには出ません。」（NW1 の行が持つ受付は1つだけのため）。始める操作は出さない |
| 開いた直後のフォーカス | 画面の見出し |

根拠：推測。管理栄養士は依頼か予約から患者を開き、指導の準備として申告（服用中の薬・アレルギー・主訴）を読むと考えた。過去の受付の問診は、今は開けない（17.8 と同じ範囲）。

### 17.18 実装で決めたこと（#546 の画面の実装の PR）

| 決めたこと | 理由 | 確かめる試験 |
| --- | --- | --- |
| `GET /api/auth/session` の応答に `staffId` を足し、「あなたが入力しました」を出すかは `staffId` で比べる。応答にないときは、本人かどうかを書かない | 表示名では同姓同名の職員を本人と読み違える | `Issue546QuestionnaireScreenImplementationTests`、`session.test.ts`、画面の受入テスト V-QI-09 |
| 履歴（`…/history`）の `images` に、添付した変更の番号 `changeNumber` を足す | 「確認済みのあとの変更」の表が、確認の後に付いた画像を時刻でなく番号で決めるため（同じ時刻の添付を見落とさない） | 同上 |
| 読みと履歴は、応答の `changeNumber` までに終わった行だけで組み立てる（`QuestionnaireViews.AsOf`）。その後に入った版・画像・取り除き・確認は、次の読みで出る | READ COMMITTED では問い合わせごとに時点が違い、確かめの状態と版が食い違う（HZ-623） | 同上（行の選び方）。同時の読み書きは `Issue546QuestionnaireConcurrencyTests` |
| 1つの版に、同じ標準の種類の答えを2つ入れられない（400 `questionnaire-answer-invalid`）。画面は「「○○」の答えが2つあります。片方を消すと保存できます。」と書き、保存を押せなくする | 確かめた時点の値の片方だけが出る（HZ-624） | 同上、`questionnaireScreen.test.tsx` |
| 空白だけの答え・自由記述は 400。画面は、空白だけの欄を「未入力」として送らない | 中身のない答えが「入力あり」と読まれる | 同上 |
| 結び付け・移すが 409・403 で断られたら窓を閉じ、画面Q に注意を出す。409 `encounter-has-questionnaire` の後は、移すを自動で続けない | 窓の中の一覧と患者が古い。別の職員が作った問診へ、見比べないまま移さない（HZ-607） | 画面の受入テスト（`questionnaireSwitch`） |
| 確認済みで変更のない問診では、［確認済みにする］を押せない | 同じ内容に確認が重なり、確かめた職員が入れ替わる | ― |
| ［なし］に詳細（薬の名前など）が書かれているあいだは、欄に理由を出して保存を止める。詳細は消さない。［分からない］は詳細を残して送る。詳細つきの「なし」が画面を通さずに入っていたら、処方の面でも隠さず中身ごと出す（17.9） | 「なし」に薬の名前が付いた答えを作らない。黙って消すと、書いた申告がなくなる（PR #1125 のコード M1・臨床安全 M1） | `questionnaireReview.test.tsx`「HZ-614…」 |
| 自分の書き込みが返した変更の番号は、問診の ID と組で持つ。別の問診に替わったら、番号が小さくても知らせる | 番号は問診ごとに1から始まる。番号だけを比べると、取り消された問診の申告が、新しい問診の「確認済み」の下に知らせなしで残る（PR #1125 のセキュリティ M1） | `questionnaireReview.test.tsx`「HZ-006・HZ-605…」 |
| 読み直した内容が書きかけと同じになった欄は、「触っていない」に戻す | 「保存は届いたが応答がない」の後、保存し終えた答えが書きかけとして残り、別の職員の直しを次の保存で前に戻す（HZ-625。PR #1125 のコード M2） | `questionnaireReview.test.tsx`「HZ-625…」 |
| 問診のない受付への最初の添付は、6.2a の1つの要求で送る。409 `encounter-has-questionnaire` では、その問診へ自動で添付しない | 断られた画像の後に中身のない問診を残さない。見比べないまま別の職員の問診へ足さない | `questionnaireReview.test.tsx`「REQ-102 の1・HZ-610…」、`Issue546QuestionnaireScreenImplementationTests`（`QI04_a_refused_first_image_…` ほか） |
| 中身のない問診は、画面Q では画像の面の文だけで示し、見出しの行に確認の状態を出さない。左の列は「問診（中身なし）」。一度でも確認済みにした問診には当てはめない | 「未確認」と出すと、紙の問診票が確認を待っていると読む。同じ文を1つの画面に2回出さない | `questionnaireReview.test.tsx`「HZ-610（画面7…」 |
| 書き込みは通ったが読み直せないときは、［読み直す］で読めるまで次の書き込みを止める | 古い番号・古い欄のまま続けて書かない | 画面の受入テスト（`questionnaireStale`） |
| 取り消した受付の行にも、受付一覧に［問診を開く］だけを出す | 取消の後に付け間違いに気づいたときの入口がない（17.11 は取消の受付での取り除き・取消を許している） | `questionnaireScreen.test.tsx`、画面の受入テスト |
| 左の列の「問診」は、医師・看護師・医事職員では、問診か診察画面から開いた後に出る（予診と同じ形） | 読むだけで閲覧の記録が残るので、状態を出すために先に読まない | ― |
| 読み込み中の見出しと文は、150ミリ秒を超えて待つときだけ出す | 速く読めたときに見出しが2回入れ替わらない | ― |
| 処方の面の申告の行は、1366 の幅で2段に収まるよう、囲みの左右の余白と間を 4px にした。17.9 の「V-03 が満たせないときは確認の状態を外す」は当てはめていない | 処方の一覧の最初の2行は、この行がなくても 1366×660・1366×768 で見えない（#821 の受入条件）。状態を外しても V-03 は満たせず、確かめていない「あり」を確かめたものと読ませる | `web/e2e/questionnaire-exam.e2e.ts` |
| 患者の基本情報（C）の「本日」の段の入口は作っていない | C に「本日」の受付の段がまだない（入口は受付一覧・左の列・診察画面のまとまり） | ― |
| 体験の設計の K-Q1〜K-Q3 は K-29〜K-31 として足し、通し試験で手数を数える。V-QI-11 も通し試験を置いた（1366×660・1366×768。アレルギーと服用中の薬の両方が確認の後に変わった状態を含む） | 後から #546 の試験の PR で足し、残りの PR で 1366×660 の不具合を直した | `web/e2e/questionnaire.e2e.ts`「V-QI-10…」、`web/e2e/questionnaire-exam.e2e.ts`「V-QI-11・V-04・HZ-408…」 |
| 結び付けと変更の番号は、同じ1つの文で読む（受付ごとの読み・自動の読み直し・履歴・結び付いていない問診） | 別の文で読むと、間に別の患者へ結び付け直されて書かれた申告が、前の患者の読みに出る（HZ-605。PR #1213 のセキュリティ P1） | `Issue546QuestionnaireConcurrencyTests`（`HZ605_…`） |
| 書き込みが通っても、読み直した今の状態が答えと合わない（取り消された・別の問診に替わった・画像が取り除かれた）ときは、完了と書かず、何が変わったかを注意で書く | 送り直しには前と同じ答えが返る。「添付しました」と「問診はありません」が並ぶ（PR #1125） | `questionnaireFollowups.test.tsx`「書き込みは通ったが…」 |
| 書き写しの保存・確認済みにする操作の知らせは下の帯に出すが、問診がなくなって帯ごと消えたら、画像の面に出し、フォーカスを移す | 書いていた欄が理由なく消え、フォーカスがページの外に落ちる。同じ紙を、この患者にもう一度書き写しうる（UI-4-7・UI-7-6。PR #1265 の画面 U2） | `questionnaireFollowups.test.tsx`「UI-4-7・UI-7-6（PR #1265 の画面 U2）…」 |
| 結果が分からない後の確かめ直しが 400・404・409（`questionnaire-unlinked`・`questionnaire-context-mismatch`）で断られ、問診がまだあるときは、「確かめられませんでした。内容を読み直しました。今の状態を見てください。」と書く | 送り直しの照らしより前に断られることがあり、前の操作が済んでいないとは言えない（PR #1125 の臨床安全 R4） | `questionnaireFollowups.test.tsx`「結果が分からない後の確かめ直しが…」 |
| 409 `encounter-cancelled` の後は、取消の受付の表示（17.11）に替える | 受付の状態は開いたときに1回だけ読むので、押せないボタンが押せるままになる | `questionnaireFollowups.test.tsx`「17.11：画面を開いた後に、受付が取り消された…」 |
| 409 `questionnaire-changed`・取消の知らせは「注意」の形にする | 17.11 のとおり（実装はエラーの形だった） | ― |
| 別の患者の画像を取り除く窓と完了の知らせに、書き写した申告が残ることを書く | 画像だけを取り除き、別の患者の申告を残す（HZ-606。PR #1125 の臨床安全 R1） | `questionnaireFollowups.test.tsx`「HZ-606…」 |
| 画像を移す窓の文を、移す先の問診の状態（なし・未確認・確認あり）で分ける | 問診がない・未確認の受付でも「未確認（変更あり）になります」と出ていた | `questionnaireFollowups.test.tsx`「取り除いた画像を移す窓…」 |
| 診察画面で開く理由が選ばれたら、問診の欄も読み直す | 理由を選んだ後も「開く理由が要ります」が残る（PR #1214） | `questionnaireFollowups.test.tsx`「HZ-005…」 |
| 送り直しが 200 のとき、今の版を別の職員が後から書いたかは、応答の `versionNumber` より今の版の番号が大きく、`enteredBy.staffId` が自分と違うことで決める。画像の添付など、書き写しの版が進まない変更では「書き写しを直しています」と書かない | 変更の番号は画像の添付でも進むので、番号だけで決めると誤った文になる | `questionnaireSaveOutcome.acceptance.test.tsx`「送り直しが 200 でも…」 |
| 保存の結果が分からないまま欄を元の値に戻し、［読み直す］を押したら届いていた：「問診が変わりました（…）。最新の内容を表示しています。」を出す | 書きかけがないので、欄が届いていた内容に黙って替わる | `questionnaireSaveOutcome.test.tsx`「分からない保存の後に元の値へ戻してから…」 |
| 別のタブで別の利用者がログインしてロックしたときも、ロックで消えた書き写しの知らせを出さない（利用者と医療機関を、ロックが分かった時点で比べる） | 解いた人どうしの比べだけでは、その人に前の人の作業を知らせる | `questionnaireSaveOutcome.test.tsx`「別のタブで別の利用者が…」 |

### 17.19 問診の項目の設定（画面QS。管理者）

REQ-102 の2 の「項目は設定」の画面。API は 7.1 のものだけを使い、変えない（2026-12-25 の main のコードを読んで確かめた。動かしてはいない）。見本：`design/mocks/qs-list.html`（開いた直後）・`qs-rename.html`（名前を変える）・`qs-off.html`（使わないにする）・`qs-states.html`（状態ごとの表示）・`qs-q-states.html`（画面Q・変更の表・確認済みにする窓に足すもの。6）。

#### 1. 誰が、どこで使うか

- 管理者が、開業の準備のときと、紙の問診票の様式を変えたときに使う。【推測】年に数回で、急がない。患者の前では使わない。手数より、変えた後に何が起きるかが分かることを優先する。
- 体験の設計の F-管理-4。左の行き先の列の「業務」の組に「問診の項目の設定」を足す。場所は、設定の画面の最後（「医療機関のテンプレート」の次。前からある項目の位置をずらさない）。`settings.read` のある職員に出し、変える操作は `settings.update` のある職員にだけ出す（許可はサーバー）。
- 患者に結び付かない画面で、患者の情報を読まない・出さない。帯2は「患者を開いていません」のまま（ほかの職種も持つ職員では、開いている患者が出る）。

#### 2. 項目を変えたとき、書き写した申告はどう見えるか（今の動き）

答えの行は、書き写したときの項目の名前の写し（`itemName`）と、項目の ID を持つ（5.4）。画面Q の書き写しの欄だけは、今の項目の一覧の名前で欄を作る（`fieldsOf`）。ほかの面は `itemName` か、決まった文字を出す。このため、**名前を変えると、同じ答えが面によって違う名前で出る。**

| 見る場所 | 名前を変えた後 | 使わないにした後 |
| --- | --- | --- |
| 画面Q の書き写しの欄（医師・看護師・医事職員） | 前からの答えが、**保存し直す前から新しい名前**で出る | 今の版に答えのある問診：欄が残る（医療機関の項目の後ろ）。直せて、保存で持ち越される。答えのない問診・新しい問診：欄が出ない |
| 確認済みにする窓、［問診票を見る］、管理栄養士の読むだけの面 | 書き写したときの名前。その問診を次に保存すると、新しい名前になる | 答えはそのまま出る |
| 問診の履歴（前の版） | その版を書き写したときの名前（QI-13） | そのまま出る |
| 「確認済みのあとの変更」の表 | 値が同じなら**変わったと出ない**（項目の ID と値だけで比べる） | 出ない |
| 確認の状態（確認済み など） | 変わらない（問診の変更の番号が進まない） | 変わらない |
| 診察画面のまとまり・処方の申告の行 | **項目の名前によらず**「アレルギー（申告）」「服用中の薬（申告）」「主訴（申告）」「患者の申告：アレルギー」と出る（標準の種類で決まる） | 書き写していない標準の項目は「未入力」のまま。使わなくしたので、新しい問診ではずっと「未入力」になる |
| 開いたままの画面Q | 前の名前のまま。**保存すると、サーバーは新しい名前で残し、断らない** | 欄が出たまま。新しい答えを入れて保存すると 400 `questionnaire-answer-invalid` で、問診の全部が保存されない。今の［読み直す］は項目の一覧を読み直さないので、画面を開き直すまで直らない |

そのほか、使わないにした項目について：

- 書き写した答えを「未入力に戻す」にして保存すると、次からはその項目に答えられない（持ち越せるのは今の版に答えのある項目だけ。6.4 の4）。
- 「使う」に戻せば、元どおり書き写せる。並び順を変えると、履歴の中の並びも変わる（値と名前は変わらない）。
- 標準の項目を使わないにした後に `POST …/standard` を呼ぶと、使わない項目を戻すのでなく、同じ種類の**別の項目**を作る。前の項目の答えがある問診では、同じ種類の欄が2つ並ぶ（両方に答えると保存できない。HZ-624）。

#### 3. 決めたこと

| 決めたこと | 理由と根拠の種類 |
| --- | --- |
| 標準の4つの項目の**名前は変えられない**ようにする（画面に欄を出さない） | 診察画面と処方の面は名前を見ずに「アレルギー」と出すので、名前を「花粉症」に変えると、花粉症への「なし」が診察画面に「アレルギー（申告） なし」と出て、処方の面では申告の行が消える（「なし」は出さない。17.9）。根拠：一般の原則（同じものを1つの言葉で呼ぶ。UW-1-3）と HZ-610 |
| 「アレルギー」「服用中の薬」は、画面から**使わないにできない**（「いつも使います」と出す）。「主訴」「症状が始まった時期」は使わないにできる | 使わないにすると、どの患者でも「未入力」が出続け、紙に書かれた申告も書き写せず、「未入力」の印が読まれなくなる（HZ-610）。紙の問診票にこの2つの欄がない医療機関でも、書き写さなければ「未入力」と正しく出るので困らない。根拠：推測（この2つを聞かない内科の問診票は少ないと考えた） |
| 名前を変えられるのは医療機関の項目だけ。変えるときは、同じ場所に何が起きるかを出し、「聞くことは同じで、言い方だけを直す」のチェックを入れるまで保存を押せなくする | 前の答えが新しい名前の問いへの答えに見える（2 の表）。サーバーは意味の違いを見分けられない。まれな操作なので、チェックが読まずに押す癖になりにくい。根拠：一般の原則（結果を、操作の前に、その場所で見せる） |
| 使う／使わないは、確かめの窓を出さず、選んだときに同じ場所へ何が起きるかを出す | 戻せる軽い操作（UI-5-8）。検査会社の設定（LA1）と同じ形（`lab-results-import.md` 13.10） |
| ［標準の4つの項目を足す］（`POST …/standard`）は、**項目が1つもないときだけ**出す。使わない標準の項目は［使うに戻す］（`PUT`）で戻す。行のない種類だけがあるときは、その行の［足す］（`POST /admin/questionnaire-items` に `standardKind` を付ける） | 同じ種類の項目を2つ作らない（HZ-624）。根拠：2 の最後の項 |
| 同じ名前の項目を足す・同じ名前に変えることを、画面で断る（使わない項目・標準の4つの名前とも比べる。前後の空白を落とし、全角と半角の違いをそろえて比べる） | サーバーは同じ名前を断らない。同じ名前の欄が2つ並ぶと、片方だけに書き写し、もう片方を未入力と読む。根拠：推測 |
| 項目の符号（`code`）は画面に出さず、画面が作る（`item_` と、ハイフンを除いた GUID。37文字）。標準の行の［足す］は標準の種類の文字を使い、使われていれば `_2` から番号を付ける | 職員に意味のない値で、後から変えられない（UW-1-2）。サーバーは作成の `requestId` を見ていないので、同じ符号を送り直すことが二重に足すのを防ぐ（4 の「結果が分からない」） |
| 最後に変えた人・日時は出さない | 一覧の応答にない（変更の行には残っている）。体験の設計の F-管理-1 の「変えた人・日時」から外れる。API を足す案は 7 |

#### 4. 配置と文言

型は LA1 と同じ（札を縦に並べる。`Panel`・`Table`・`TextField`・`SelectField`・`StateLabel`・`Notice`・`Button`）。見出しは「問診の項目の設定」。上から次の順。

1. **標準の項目**：画面Q の欄と同じ順（アレルギー → 服用中の薬 → 主訴 → 症状が始まった時期。`standardOrder`）。列は名前・答えの形・状態・操作。並び順は出さない（変えても画面Q の順は変わらないため）。表の下に「書き写しの画面で、いつもこの順で先に出ます。名前は変えられません。」。
2. **医療機関の項目**：列は名前・答えの形・並び順・状態・操作。並び順の小さい順（同じなら符号の順。応答の順のまま）で、使わない項目も同じ表に出す。表の下に「「使わない」にした項目で書き写した答えは、消えません。」。1つもなければ「医療機関の項目はありません。」。
3. **項目を足す**：名前、答えの形（始めは「選んでください」。「あり・なし・分からない」「文」）、並び順（始めは、使わないものも含めた医療機関の項目の最大＋10。なければ 10）、［項目を足す］。欄の下に、入れる前から条件を書く（UI-6-4）：「40文字まで。例：家族の病気」「足した後は変えられません」「0〜9999。小さい数が上」。その下に「**アレルギーと服用中の薬は、標準の項目に書き写します。**足した項目の答えは、処方の画面に出ません。医師は、診察画面の［問診票を見る］で読めます。」（安全の文なので短くしない。UW-5-5）。

**［変える］**：行の下に、横いっぱいで開く（1度に1つ。ほかの行の［変える］と［使うに戻す］［標準の名前に戻す］［足す］は押せなくする）。［保存する］［やめる］。変えていなければ［保存する］を押せない。

- 医療機関の項目：名前・並び順・状態。標準の「主訴」「症状が始まった時期」：状態だけ。標準の項目では、「使う」・標準の名前の行にだけ出す（5 の「標準の項目の行の操作」）。
- 名前を変えたとき（注意）：「名前を「（前）」から「（後）」に変えます。」「今までに書き写した答えも、書き写しの欄では新しい名前で出ます。その問診を次に保存すると、新しい名前で残ります。」「違うことを聞くときは、名前を変えずに、この項目を「使わない」にして、新しい項目を足してください。」、チェック「聞くことは同じで、言い方だけを直す」。チェックがない間は、ボタンの横に「上の欄にチェックを入れると［保存する］を押せます。」。**名前をもう一度書き換えたら、チェックを外す。**
- 「使わない」を選んだとき（注意）：「これから書き写す問診に、「（名前）」の欄が出なくなります。」「書き写した答えは消えません。「使う」に戻せます。」。主訴のときは、間に「診察画面の「主訴（申告）」は、書き写していない問診では「未入力」と出続けます。」。
- 足す・変える名前に「アレルギー」か「薬」が含まれるとき（医療機関の項目だけ）、名前の欄のすぐ下に「アレルギーと服用中の薬は、標準の項目に書き写します。」を出す。止めない（「薬の飲み忘れ」のように正しい項目もある）。
- 注意が出て下が隠れるときは、［保存する］までが見えるように送る。
- 足す欄に入れたとき・キーボードで足す欄へ移ったときは、欄の下の文と札の文までが見えるように送る（この2つの文が HZ-628 の対策のすべて。V-QS-14）。マウスで押している間は送らない。

**完了の知らせ**（一覧の上。フォーカスを移す。UI-7-6）：「「（名前）」を足しました（10:12）。」「「（名前）」を保存しました（10:12）。」「標準の項目を足しました（10:12）。」。［使うに戻す］［標準の名前に戻す］も「「（標準の名前）」を保存しました（10:12）。」。

#### 5. 状態ごとの表示

| 状態 | 表示 |
| --- | --- |
| 読み込み中 | 「問診の項目を読み込んでいます…」 |
| 読み込めない | エラー「問診の項目を読み込めませんでした（項目がないのではありません）。」と［もう一度読み込む］。前に読めた一覧があれば「下は、前に読んだ内容です。」を添えて残し、変える・足すを押せなくする |
| 項目が1つもない | 「問診の項目がありません。足すまで、問診の画像と自由記述だけを残せます。診察画面のアレルギー・服用中の薬・主訴（申告）は「未入力」と出ます。」と［標準の4つの項目を足す］。標準・医療機関の表は出さない。［項目を足す］の札は、標準の項目を足した後に出す |
| 標準の種類の行がない | 状態「まだ足していない」と［足す］。送る名前・形・並び順は、下の「［足す］が送る値」 |
| 「アレルギー」「服用中の薬」が使わない（この画面では作れない。API か取り込みで起きる） | 状態「使わない」と「書き写せません。診察画面と処方の画面は「未入力」と出ます。」（服用中の薬は「診察画面は「未入力」と出ます。」）、［使うに戻す］ |
| 「主訴」「症状が始まった時期」が使わない（標準の名前） | 状態「使わない」と「これから書き写す問診に、欄が出ません。」（主訴は続けて「診察画面の「主訴（申告）」は、書き写していない問診では「未入力」と出ます。」）、［使うに戻す］だけ（［変える］は出さない） |
| 標準の項目の名前が、決まった名前と違う（API か取り込みで起きる。4つとも同じ） | 決まった名前の下に「書き写しの画面での名前：（名前）」、「この名前の間に書き写した答えは、戻した後も「（決まった名前）」の答えとして残ります。」、［標準の名前に戻す］だけ（`PUT`。状態と並び順は変えない。［変える］は出さない）。「違う」は1文字でも違うこと（そろえて比べない）。**使わない状態と重なったときは、名前を先に戻させる**：［使うに戻す］を出さず、「標準の名前に戻すと、使うに戻せます。」を添える（先に使うに戻すと、違う名前のまま書き写しの欄に出る） |
| 同じ標準の種類の項目が2つ以上ある | 使うものを上に出し、使わないものは下に「使わない」と出して操作を置かない（戻すと 409 になる）。使うものがなければ、どちらにも［使うに戻す］ |
| 入力の誤り（送らない） | 名前が空：「名前を入れてください。」、長い：「名前は 40文字までで入れてください（今 41文字）。」、同じ名前：「同じ名前の項目があります。別の名前を入れてください。」（使わない項目なら「同じ名前の項目があります（使わない）。その項目を「使う」に戻すか、別の名前を入れてください。」）、並び順：「並び順は 0〜9999 の数字で入れてください（例：20）。」、答えの形を選んでいない：「答えの形を選んでください。」。名前に見えない文字がある：下の「見えない文字」 |
| 409 `questionnaire-item-changed` | 一覧を読み直し、直している欄を残す。注意「この項目は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。」。触っていない欄は今の内容に替え、触った欄には「今保存されている内容：…」を添える（UI-6-7）。名前のチェックは外す。同じになった欄は「触っていない」に戻し、「今保存されている内容」を添えず、名前なら注意とチェックも消す。次は新しい `revision` で送る。誰が変えたかは API が返さないので書かない |
| 409 `questionnaire-item-changed` の後、触った欄がすべて今の内容と同じ | 直す欄を閉じる。お知らせ（フォーカスを移す）「「（今の名前）」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。」「今の内容：名前「たばこを吸うか」、並び順 10、「使う」。」。2行目はいつも出す（触っていない欄も変わっていることがある）。標準の項目では「今の内容：「使わない」。」。「保存しました」「まだ保存していません」は書かない。名前は前後の空白を落とし、並び順は数で比べる（全角と半角の違いは同じにしない） |
| 409 `questionnaire-item-conflict` | 一覧を読み直す。標準の項目：「同じ種類の項目が、先に足されたか、使うに戻されています。何も変えていません。」。足す操作の送り直しは次の行 |
| 結果が分からない（応答がない・5xx） | 一覧を読み直し、**今の内容だけで**伝える。直しのとき、今の内容が送った内容と同じ：完了「「（名前）」は、入力した内容になっています。」。`revision` が送る前と同じ：注意「保存できたか、確かめられませんでした。項目を読み直したところ、まだ変わっていません。入力は残っています。もう一度［保存する］を押してください。」（遅れて届いても、次の保存は 409 になり二重に変わらない）。どちらでもない：409 の行と同じ（触った欄がすべて同じなら、その行の文）。409 の後の読み直しもできないときも、この行の「読み直しもできない」の文を出し、読めたら同じ見分けをする。足すとき、同じ符号の項目がある：「足しました」、ない：「まだ足されていません。入力は残っています。もう一度［項目を足す］を押してください。」（同じ符号で送り直す。409 `questionnaire-item-conflict` なら読み直して、同じ符号の項目があれば完了）。読み直しもできない：「保存できたか、確かめられませんでした。入力は残っています。［もう一度読み込む］を押して確かめてください。」 |
| 400・404 | 「保存していません。入力は残っています。」と、404 なら「この項目が見つかりません。［もう一度読み込む］を押してください。」、400 なら「入力を確かめて、もう一度［保存する］を押してください。」。足す操作のときは「保存」を「足す」に替える（「足していません。…［項目を足す］…」）。結果が分からない後の送り直しで断られたときは「していません」と書かず、読み直した今の内容で伝える |
| 画面の権限がない／操作の権限がない（403） | UI-6-6 の決まった文。`settings.read` だけの職員には［変える］と「項目を足す」の札を出さず、「変えられるのは、設定を変える権限のある管理者です。」 |
| 保存していない入力のまま、別の画面へ移る | 今の「保存していない入力」の確かめ（UI-3-8 と同じ仕組み）。ロック・失効では失う（短い入力で、診療の記録でない） |

**標準の項目の行の操作**（チケットのコメント 8079148432 の写し）。1つの行に、次に進む操作を1つだけ置く。名前が違う間は［標準の名前に戻す］だけなので、違う名前のまま使うに戻す道がない。

| 行の状態 | 主訴・症状が始まった時期 | アレルギー・服用中の薬 |
| --- | --- | --- |
| 使う・標準の名前 | ［変える］（状態だけ） | 「いつも使います」 |
| 使わない・標準の名前 | ［使うに戻す］ | ［使うに戻す］ |
| 使う・別の名前／使わない・別の名前 | ［標準の名前に戻す］ | ［標準の名前に戻す］ |
| 行がない | ［足す］ | ［足す］ |
| 同じ種類が2つ以上 | 使う行は上のとおり。使わない行には置かない。使う行がなければ、それぞれの行に上を当てる | 同じ |

行の操作には入力欄がないので、先に変更されていたときは次の文にする（一覧を読み直した後、一覧の上。フォーカスを移す）。

| 場面 | 表示 |
| --- | --- |
| ［変える］で状態を直していて、読み直すと別の名前になっていた | 直す欄を閉じる（残すと、違う名前のまま保存できる）。注意「「主訴」は、開いた後に名前が変更されていました。今の状態は「使う」です。先に［標準の名前に戻す］を押してください。」 |
| ［使うに戻す］［標準の名前に戻す］が 409 `questionnaire-item-changed`・結果不明で、読み直すと押した結果になっていた | お知らせ「「主訴」は、今「使う」です。もう一度押さなくてかまいません。」／「「主訴」は、今、標準の名前です。もう一度押さなくてかまいません。」 |
| 同じく、なっていなかった | 注意「「主訴」を変えられたか、確かめられませんでした。今の行を見て、操作を選び直してください。」（409 では1文目を「「主訴」は、開いた後に変更されていました。」に替える） |

**［足す］が送る値**：サーバーの `StandardItems` と同じ。主訴 `text` 1、症状が始まった時期 `text` 2、服用中の薬 `presence` 3、アレルギー `presence` 4。職員には並び順を出さない。医療機関の項目の並び順の始めの値には、標準の項目を数えない。

**見えない文字**：前後の空白を落とした後の名前に、制御文字（Cc）・書式の文字（Cf）・行と段落の区切り（Zl・Zp）があれば断る（漢字の字形を選ぶ印は断らない）。名前の欄の下に「名前に、目に見えない文字が入っています。名前を消して、手で入れ直してください。」。空・長さ・同じ名前より先に確かめ、誤りは1つだけ出す。見て分からない誤りなので、押す前でも出す。押したら送らずに名前の欄へフォーカスを移す。直すときは、出ている間は名前の注意とチェックを出さない。名前に触っていなければ確かめない（前からある項目の並び順の変更と「使わない」を止めない）。同じ名前の比べでは、一覧の側の名前からも除いて比べる。

#### 6. 画面Q に足すこと（書き写す側で取り違えないため）

項目の設定の画面ができると、名前の変更と使わない項目が実際に起きる。同じ実装の PR で、画面Q を次のとおり直す。どれも今の API の応答だけでできる。

1. 答えの `itemName` と今の項目の名前が違う欄の下に「書き写したときの名前：（`itemName`）」。
2. 今の項目の一覧にない、答えのある欄の下に「今は使わない項目です。未入力に戻して保存すると、入れ直せません。」。
3. ［読み直す］、保存が 400 `questionnaire-answer-invalid`・409 `questionnaire-changed` で断られたとき、保存の後の読み直しでは、項目の一覧も読み直し、問診と一緒に当てる（片方だけ新しいと、欄の名前と 1 の注記が食い違う）。60秒ごとの読み直しでは読まない。400 の後は、注意「書き写しを保存できませんでした。入力は残っています。問診の項目を読み直しました。」に、使わない項目になったものがあれば「「（名前）」は使わない項目になったので、書き写せません。」、名前が変わった書きかけがあれば 6 の文、どちらもなければ「内容を確かめて、もう一度［書き写しを保存する］を押してください。」を続ける。項目の一覧だけ読み直せなければ、前の欄と入力を残し、「問診の項目を読み直せませんでした。欄の名前は、前に読んだものです。［読み直す］を押してください。」を出す（400 の後は「問診の項目を読み直しました。」の代わりに続ける）。
4. 書きかけの項目が一覧から消えたときは、**欄と入力を黙って消さない**。入力を読める形で残し（欄の名前は 6 の「入力したときの名前」）、「この入力は保存できません。残すときは、自由記述に書いてください。」と［この入力を捨てる］を置く。捨てるまで保存を止め、理由を「使わない項目の入力を捨てると保存できます。」と出す（今の作りでは、一覧から消えた欄の書きかけは、送る本文から黙って落ちる）。
5. **保存の後に、答えごとに名前を比べる。** 比べるのは、書きかけの欄なら「入力したときの名前」（6）、触っていない欄なら保存する前の版の `itemName` と、読み直した今の版の同じ項目の `itemName`。違えば、完了の知らせに続けて注意「「（前の名前）」の答えは、「（今の名前）」という名前で保存されています。紙と見比べてください。」（項目ごとに1行）。**保存を押したときに出ていた名前とは比べない**（一覧を読み直した後は新しい名前どうしになり、違いが見えない）。次のときも比べる：保存は通ったが読み直せず、後で読み直せたとき。応答が届かず、読み直したら書きかけと同じ内容が保存されていて、書きかけを外すとき（17.18 の HZ-625 の扱い）。先に書きかけを外して、比べずに終わらせない。
6. **書きかけの欄ごとに「入力したときの名前」を持つ（S2）。** 触っていない欄に初めて入れたときに、画面に出ていた名前を覚える。入力を直しても替えず、未入力や保存されている内容に戻して書きかけでなくなったら捨てる。項目の一覧を読み直して今の名前と違えば、その欄の下に「入力したときの名前：（覚えた名前）」を、違う間ずっと出す。加えて、読み直しの知らせの場所（［読み直す］は面の先頭、400・409 の後は保存の断りの知らせの続き）に、注意「「（入力したときの名前）」は「（今の名前）」に名前が変わりました。紙と見比べてください。」を出す。保存は止めない（言い方だけの変更が普通で、紙を見れば決まる）。名前が元に戻れば消す。1 の注記とは別のことを言うので、両方に当たる欄には両方を出す。
7. **「変わった」は、値だけでなく名前も比べる（S1）。** 確かめた時点の版と今の版の両方に答えのある項目は、値が同じでも `itemName` が違えば変わった項目に数える。「変わっていません」「同じ」に数えない。前後の名前は履歴の応答にある（`difference` が今は値だけを比べる）。前と今のどちらも、名前と値を並べて「（名前）：（値）」と書く。値だけが変わった項目の形は、今のまま。

   | 出す場所 | 名前だけが変わった項目 | 名前と値が変わった項目 |
   | --- | --- | --- |
   | 「確認済みのあとの変更」の表（画面Q と［問診票を見る］） | 項目「お酒」、確認済みの時点「たばこ：なし」、今「お酒：なし」、変わったか「名前が変わった」 | 同じ形で「名前と答えが変わった」 |
   | 確認済みにする窓の表（前の確認からの変更の列。変わった行として先頭の組に入れる） | 「名前が変わった　前：たばこ：なし」 | 「名前と答えが変わった　前：たばこ：なし」 |

   言い方だけを直した項目も出る。違う意味に変えたかを画面は見分けられないので、確かめる職員が紙と見比べて決める。出るのは、確認済みのあとに保存し直した問診だけで、確認済みにすれば消える。根拠：一般の原則（確かめた内容と今の内容の違いは、違いの種類を画面が判断して省かない）と HZ-612。

#### 7. 読む API と、足りないもの

| 画面 | 使う口と項目 |
| --- | --- |
| 一覧 | `GET /api/questionnaire-items?includeInactive=true` の `items[]`：`itemId`・`code`（送り直しの照らしだけ。出さない）・`kind`・`standardKind`・`name`・`displayOrder`・`active`・`revision` |
| 足す | `POST /api/admin/questionnaire-items`（`code`・`name`・`kind`・`standardKind`・`displayOrder`）、`POST …/standard` |
| 変える | `PUT /api/admin/questionnaire-items/{itemId}`（`name`・`displayOrder`・`active` の全部と `expectedRevision`。`kind`・`code`・`standardKind` は送らない） |

API を変える案（この設計では前提にしない。後続のチケットの案）：

- (a) サーバーでも、標準の項目の名前の変更と、「アレルギー」「服用中の薬」を使わないにすることを断る。画面だけでは、画面を通さない変更を止められない。**作成（`standardKind` を付けた `POST`）でも、決まった名前だけを受ける**（「花粉症」という名前のアレルギーの項目を足せる穴を残さない）。［標準の名前に戻す］と［使うに戻す］の `PUT` は通す。遅くとも本番前（臨床安全の R1）。
- (b) サーバーでも、同じ名前の項目と、名前の中の書式の文字（ゼロ幅の空白など。今は制御文字だけを断る）を断る。(a)・(b) は #1222。
- (c) 書き写しの保存で、画面に出ていた項目の `revision` か名前を一緒に送り、変わっていたら断る（6 の5は、保存した後に知らせるだけで、読み直す前に画面を離れると出ない）。送るのは、書きかけの欄では「入力したときの名前」にする（読み直した後の `revision` を送ると、S2 の入れ替わりを断れない）。関連する次の変更で（臨床安全の R2）。
- (d) 一覧に、最後に変えた人・日時を足す。
- (e) 7.1 の表は作成の本文に `requestId` を書いているが、今のサーバーは見ていない（二重に足すのは符号の一意で止まる）。表を実際に合わせるか、サーバーを合わせる。

#### 8. 危険事象の候補（`hazards.md` の番号は、QS-a〜e の順に HZ-626〜630）

| 候補 | 対策（この節） | 残る危険 |
| --- | --- | --- |
| QS-a（HZ-626） 項目の名前を違う意味に変え、前の問いへの「あり」「なし」を、新しい名前の問いへの答えと読む。次の経路がある。(1) 確認済みの後に別の欄だけを直して保存すると、答えが新しい名前で残り、「変わっていません」に数えられる（S1。HZ-612 の型）。(2) 書きかけの間に項目の一覧を読み直すと、選んだ答えの問いの名前だけが入れ替わり、そのまま保存される（S2。HZ-625 の対策と同じ、書きかけと読み直しの道）。(3) 開いたままの画面で、前の名前を見て入れた答えが、新しい名前で保存される | 3 の名前のチェック、6 の1。(1) 6 の7・5。(2) 6 の6・5。(3) 6 の5 | 管理者がチェックの文を読まずに入れる。職員が注意を読まずに保存・確認する。(3) は保存した後にしか気づけず、読み直す前に画面を離れると知らせが出ない（7 の (c)）。まだ一度も確認済みにしていない問診では、保存した後に前の名前は履歴にしか残らない（保存した職員には 6 の5 で知らせる） |
| QS-b（HZ-627） 標準の「アレルギー」「服用中の薬」の名前を変える・使わないにする。別の問いへの「なし」が、診察画面に「アレルギー（申告） なし」と出て、処方の面では申告の行が消える。または、どの患者も「未入力」になり、印が読まれなくなる（HZ-610） | 3（画面に操作を置かない）、5 の「使わない」「名前が違う」の行 | API は受け付ける（7 の (a)） |
| QS-c（HZ-628） 「食べ物のアレルギー」「飲んでいる薬」のような項目を足し、申告をそこへ書き写す。標準の項目は「未入力」のままで、処方の面に中身が出ない | 4 の「項目を足す」の札の文と、名前に「アレルギー」「薬」があるときの欄の下の文 | ほかの言い方（「かぶれるもの」など）は機械で見分けない。止めないので、文を読まずに足す |
| QS-d（HZ-629） 同じ名前の項目が2つ並び、片方だけに書き写す。もう片方を見て「未入力」と読む | 3（画面で断る） | API は受け付ける（7 の (b)）。似た名前は止めない |
| QS-e（HZ-630） 書いている間に使わない項目になり、書いた申告が黙って落ちる。または、残っている答えを未入力に戻して戻せなくなる | 6 の2〜4 | 自由記述に書き直さずに捨てる |

#### 9. 主な流れと手数（キーボード。入力を除く）

| 場面 | 手 | 数 |
| --- | --- | --- |
| 項目を足す | 名前 → 答えの形を選ぶ →［項目を足す］ | 2 |
| 使わないにする | ［変える］→ 状態を選ぶ →［保存する］ | 3 |
| 名前を直す | ［変える］→ 名前 → チェック →［保存する］ | 3 |

- 年に数回の操作なので、体験の設計 6節の K には足さない。
- フォーカス：左の列から開いたら左の列に残す。［変える］で開いたら最初の欄（標準の項目は状態）。［やめる］で、その行の［変える］。保存・足した後は完了の知らせ。断られたら知らせ、入力の誤りは最初の誤りの欄。Enter は、足す欄では［項目を足す］、直す欄では［保存する］（押せるときだけ。変換を決める Enter では送らない。UI-7-8）。［やめる］は確かめを出さない（入力が短いため）。

#### 10. 実装の後に何を見て確かめるか

| 番号 | 主張 | 確かめる状態 | 確かめ方・担当 |
| --- | --- | --- | --- |
| V-QS-1 | 標準の4行と医療機関の項目の最初の3行の、名前・答えの形・状態・操作が、開いた直後にスクロールせずに見える | 1366×768 と 1366×660。管理者。標準4つと医療機関の項目4つ（1つは使わない。1つは名前が40文字） | 通し試験（`qa`）。行ごと・項目ごと。40文字の折り返しは画面の確認 |
| V-QS-2 | 名前を変えると、何が起きるかの3文・チェック・［保存する］が見え、チェックなしでは保存できない。名前を書き換え直すとチェックが外れる | 1366×660。医療機関の項目の最後の行（表の下の端）を直している状態。名前は40文字から40文字へ | 通し試験（見えること。項目ごと）と画面の試験（押せない・外れる） |
| V-QS-3 | 名前を変えた後、画面Q の欄に「書き写したときの名前」が出て、［問診票を見る］は前の名前、保存し直すと両方が新しい名前になる（変更の表には前の名前も出る。V-QS-11）。履歴の前の版は前の名前のまま | 1366×768。医事職員が「たばこ：あり」を書き写し、看護師が確認済みにした問診。管理者が名前を変えた後と、別の欄を直して保存した後の2つ | 通し試験（本物のサーバー）。面ごと |
| V-QS-4 | 使わないにした項目の答えが画面Q・［問診票を見る］に残り、注記が出る。別の患者の新しい問診には欄が出ない。「使う」に戻すと出る | 同上。項目「お酒：なし」の問診と、別の患者の問診 | 通し試験 |
| V-QS-5 | 書いている間に使わない項目になっても、入力が消えず、送られもしない。捨てると、ほかの欄の入力を保存できる | 画面Q で「お酒」と「主訴」を書きかけ、管理者が「お酒」を使わないにした後に保存 | 画面の試験（送る本文を見る）と、本物のサーバーで1本 |
| V-QS-6 | 開いたままの画面Q で書いている間に名前が変わると、保存の後に前の名前と今の名前の注意が出る。書きかけの欄も、触っていない欄も | (a)「たばこ：あり」を書きかけ、名前が「お酒」に変わり、読み直さずに保存。(b) 保存済みの「たばこ：あり」に触らず、主訴だけを直して保存。(c) 保存は通ったが読み直しに失敗し、［読み直す］で読めた。(d) 保存の応答が届かず、［読み直す］で同じ内容が保存されていた。(e) 名前が変わらない場合は出ない | 画面の試験。場合ごと |
| V-QS-7 | 「アレルギー」「服用中の薬」に変える操作がなく、標準の4つに名前の欄がない。API で使わない・別の名前にした状態では、その行の文と戻す操作が出て、戻せる | 標準の項目が、ふつう・使わない・別の名前・行がない・同じ種類が2つ、の5つ。主訴・症状が始まった時期の3つの状態（使わない・別の名前・その両方） | 画面の試験（応答の形は本物の応答から写す） |
| V-QS-8 | 項目が1つもないときだけ［標準の4つの項目を足す］が出る。標準の1つが使わないときは出ない | 0件、標準の「主訴」だけが使わない | 画面の試験 |
| V-QS-9 | 結果が分からない・409 の後に入力が残り、文が読み直した今の内容と合う。足す操作を送り直しても項目は1つ | 直し：届いていた・届いていない・別の人が変えた・409 の後、今の内容が入力と同じ。足す：届いていた・届いていない（同じ符号で送る）。どちらも、読み直しもできない間に入力を直した場合（11） | 画面の試験。送り直しは本物のサーバーで1本 |
| V-QS-10 | 管理者でない職員の左の列に出ない。操作の後のフォーカスが body でない | 4職種。足す・保存・やめる・409 の後 | 画面の試験 |
| V-QS-11（S1） | 名前だけが変わった答えが、変わった項目として前後の名前つきで出て、「ほか N項目は変わっていません。」と「同じ」に数えられない | 「たばこ：なし」と主訴を書き写し、看護師が確認済み → 管理者が「お酒」に変更 → 別の医事職員が画面Q を開き、主訴だけを直して保存 → 看護師が開く。(a) 名前だけ、(b) 名前と値の両方、(c) 値だけ（今の形のまま）、(d) 名前を変えて元に戻してから保存（出ない）。N は (a) で主訴とお酒を除いた数。3つの場所：画面Q の変更の表、確認済みにする窓、医師の［問診票を見る］ | 受入テストを先に書く。画面の試験（場合ごと・場所ごと）と、(a) を本物のサーバーの通し試験で1本 |
| V-QS-12（S2） | 読み直しで名前が変わった書きかけに、欄の下の「入力したときの名前：たばこ」と注意が出る。そのまま保存すると、保存の後の注意が前の名前「たばこ」で出る | 答えのない問診で「たばこ」の「なし」を選び、保存していない → 管理者が「お酒」に変更 → (a)［読み直す］→ 保存、(b) 別の項目も書きかけで、それが使わないになり、保存が 400 → 読み直し → 使わない項目の入力を捨てて保存、(c) 別の職員の保存で 409 → 読み直し → 保存、(d) 読み直した後に「あり」に選び直して保存（覚えた名前は替わらない）、(e) 項目の一覧だけ読み直せない（欄と入力が残る）、(f) 名前が元に戻った（注記も注意も消える） | 受入テストを先に書く。画面の試験（場合ごと）と、(a) を本物のサーバーの通し試験で1本 |
| V-QS-13 | V-QS-12 の (b) の注意が画面の中に見える | 1366×660。名前は40文字から40文字へ。面を下まで送って［書き写しを保存する］を押した状態 | 通し試験（注意の文の全体と、保存のボタン） |
| V-QS-14 | 名前に「アレルギー」「薬」を入れると、欄の下に標準の項目の文が出る。足す・保存は止まらない。足す欄では、欄の下の文・札の文・［項目を足す］が、名前を打った時点で、職員が面を送らなくても全部見える | 出る・止まらない：足す欄と直す欄。「食べ物のアレルギー」「飲んでいる薬」「家族の病気」（出ない）。見える：1366×768 と 1366×660。標準4つと医療機関の項目4つ（短い名前）。足す欄に「食べ物のアレルギー」と打った状態 | 出る・止まらないは画面の試験。見えることは通し試験（項目ごと） |

1920×1080 は撮影の見比べ（試験にしない）。`hazards.md` には、8 の候補を HZ-626〜630 として実装の PR で足し、HZ-610・HZ-624 と、HZ-612（6 の7。確かめた後に名前だけが変わる）、HZ-625（6 の3〜6 が書きかけと読み直しの扱いを変える）の行にも書いた。

#### 11. 実装で決めたこと（画面QS の実装の PR）

| 決めたこと | 理由 | 確かめる試験 |
| --- | --- | --- |
| 送った結果が分からないまま送り直して 400・404・409 で断られたときも、「していません」と書かず、読み直した今の内容で伝える | 前の要求が遅れて届き、済んでいることがある | `questionnaireItemsScreen.test.tsx`「前の要求が届いていて、送り直しが…」 |
| 足す結果が分からない間に入力を直して足し直し、前に押した内容で足されていたときは、「「（前の名前）」は、前に押したときの内容で足されています。今の入力は足していません。直すときは、その行の［変える］を押してください。別の項目として足すときだけ、もう一度［項目を足す］を押してください。」と注意し、入力を残す。次は別の符号で送る | 同じ符号なので 409 になり、「足しました」と書くと、今の入力が足されたと読む | 同「前の内容で足されていたら…」 |
| 結果が分からず、読み直しもできないときは、［もう一度読み込む］で読めるまで［保存する］も押せなくする。欄は書けるままにする | 前の内容のまま送ると、今の内容と見比べずに上書きする。欄まで止めると、書きかけを続けられない | 同「読み直しもできないときは…」 |
| 読み直せない間・読み直しを待つ間に入力を直し、前に押した内容で保存されていたときは、完了にせず、直す欄と入力を残す。「「（今の名前）」は、前に押したときの内容で保存されています。今の入力は保存していません。今の内容と見比べて、保存するときは、もう一度［保存する］を押してください。」。違う欄に「今保存されている内容」を添える。直し始めの内容に戻した欄も、直した入力として残す。足す欄は、2行目と同じ文にする | 前に押した内容だけを見て完了にすると、直した入力が黙って消え、管理者は直したつもりの問いと違う名前のまま使う（HZ-626） | 同「V-QS-9（コードと動作確認の M1）…」の「直す：前の内容は保存されていて…」と「足す：…」 |
| 同じ道で、前の要求が届いておらず、入力を直し始めの内容に戻していたときは、「もう一度［保存する］を押してください。」を書かない | 変えていないので押せない | 同「直す：届いていなくて…」 |
| ［もう一度読み込む］を待つ間に、職員が欄へ移っていたら、知らせへフォーカスを移さない | 打っている文字を失わせない | 同「直す：［もう一度読み込む］の応答を待つ間に…」 |
| 画面Q で、問診を始めた・画像を付けた後に最初の未入力の欄へ移すのは、1回だけ。フォーカスが body か添付のボタンにあり、待つ間に職員が押した・打っていないときだけ移す（17.12。#1248） | 項目の一覧を読み直すたびに移すと、主訴を書いている間に「アレルギー」の「あり」へ移り、打った空白で選ばれて、紙にない申告が残る | `questionnaireScreen.test.tsx`「UI-7-6・UI-6-7（画面の U1）…」 |
| 保存・足すは通ったが読み直せないときは、完了の知らせと「下は、前に読んだ内容です。」を両方出す | 通ったことと、一覧が古いことの両方が要る | 同「保存は通ったが、読み直せない…」 |
| 応答を待つ間に、職員が画面の外（左の列・帯1）へフォーカスを移していたら、知らせへ移さない | 打っている場所を奪わない | 同「応答を待つ間に画面の外へ…」 |
| 直している間は［項目を足す］も押せない。足す欄に入力があれば「直している項目を保存するか、やめると押せます。」を出す | 足した後の読み直しで、直している欄の元の内容が替わる | 同「直している間は…」 |
| 同じ行き先をもう一度押しても、画面を作り直さない | 書きかけの入力を黙って失わせない（テンプレートの画面と同じ） | 同「同じ行き先を…」 |
| 使わない重複の行（使う行がほかにある）には、「この名前の間に書き写した答えは、…」と「書き写せません。…」を出さない | 使う行があるので、その文は事実と違う（書き写せる） | 受入テスト「同じ標準の種類の項目が2つ…」（操作を置かないこと） |
| 画面を開いた後に足された項目の答えが60秒ごとの読み直しで届いたときは、欄の下に「この画面を開いた後に書き写された項目です。使う項目かどうかは、［読み直す］を押すと分かります。」と出す（6の2の「今は使わない項目です」は出さない） | 60秒ごとの読み直しでは項目の一覧を読まない（6の3）ので、使う項目かが分からない。使わないと書くと、未入力に戻させる（HZ-630） | `questionnaireFollowups.test.tsx`「HZ-630・HZ-625…」 |
| 問診ごと替わった（なし→あり、別の問診）ことが60秒ごとの読み直しで届いたとき、または結び付けた後に項目の一覧だけ読めなかったときは、上の文でなく「使う項目かどうかは、［読み直す］を押すと分かります。使わない項目だったときは、未入力に戻して保存すると、入れ直せません。」と出す | 前から書かれていた答えを「開いた後に書き写された」と言うと、いつの申告かを誤らせ、入れ直せないおそれも伝わらない（HZ-630。PR #1265 のコード M1） | `questionnaireFollowups.test.tsx`「HZ-630（PR #1265 …）」 |
| 6の3 に加えて、問診を結び付けた後、書き込みが断られた後、確認済みにする窓を開く・409 になったときの読み直しでも、書きかけがなければ項目の一覧を読む。書きかけがあれば読まない | 別の職員の書き写しが届くので、一覧が古いと、使う項目を「今は使わない」、使わない項目を「開いた後に書き写された」と書く。書きかけがある間に一覧だけ替えると、欄の名前が知らせなしに替わる | 同上 |
| 問診の読みが 401・403 などで断られたら、項目の一覧の応答を待たない | 待つ間、読めない患者の中身が残る（PR #1238 のセキュリティ R3） | 同上 |
| 「自由記述」と同じ名前は断る | 書き写しの画面に、いつも同じ名前の欄がある（HZ-629） | `questionnaireFollowups.test.tsx`「HZ-629…」 |
| 知らせが出たときは、直す欄の［保存する］・［項目を足す］が見えるように送る。画面Q の面の先頭の知らせは、面の高さの6割まで広げる | 知らせの分だけ面が低くなり、知らせが頼むボタンや、知らせの最後の行が隠れる（PR #1238 の画面 R1・R2。UI-6-2） | `web/e2e/questionnaire-items.e2e.ts`「V-QS-9（直し…」（1366×660 で［保存する］）・「V-QS-13（1366×660）…」（画面Q の注意の全文） |
| ［もう一度読み込む］がまた失敗したら、フォーカスを知らせに置き直す | 押したボタンが待つ間に押せなくなり、フォーカスが body に落ちる（UI-7-6） | `questionnaireFollowups.test.tsx`「画面QS…」 |
