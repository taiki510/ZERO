# 実験E1：FHIR / JP Core 1.2.0 の狭い往復変換の結果

確認日：2026-12-04（#248。ロードマップの M2.5「実験 E1」）

改訂：2026-12-04、PR #252 の architect のレビューを受けて直した。`contentType` の誤りの原因（Firely の規則でなく、JP の用語集の一覧との完全一致だった）と、ZERO の中だけの4項目の書き方（「運べない」でなく「書き出していない」）。

## 1. 問いと結論

問い：#87 の患者の型と短い記録（仮の型）を JP Core 1.2.0 の形で書き出し、Firely .NET SDK で検証し、取り込み直したとき、どの項目が一致し、どれが失われ、どれに独自の拡張が要るか。

結論：

1. **患者の識別に使う項目は JP_Patient にそのまま載り、往復で一致した**。対象は内部のID、患者番号、氏名、カナ、生年月日、性別（other・unknown も）、郵便番号、住所、電話で、拡張は要らない（A段）。検証の誤りも警告も0件だった。
2. **版の来歴は、FHIR 本体の Provenance（来歴）を版ごとに付ければ、ほぼ標準の形で戻る**（B段）。ただし「連絡先の訂正」と「識別情報の訂正」は、どちらも標準のコードでは UPDATE になるので区別が失われる。区別を残すには独自のコード体系が要る（C段で一致）。
3. **同一人物の疑いの印とその来歴には、独自の拡張が要る**。FHIR の Patient.link は「同じ実在の患者」を指すための項目なので、疑いを表すのには使えない。独自の拡張を付けると、外した記録も含めて一致した。
4. **ZERO の中だけで使う4項目は、この実験では FHIR に書き出していない（往復を試していない）**：登録の要求ID、重複の確かめの結果、「別人として登録」のときに見せた候補、訂正の後の確かめ終わり。FHIR の標準の項目には載せる先がないが、同一人物の疑いの印と同じく独自の拡張でなら運べるはずで、「運べない」ことを確かめたわけではない。独自の拡張で運ぶか、M4 の「独自の公開形式での全量書き出し」で受け持つかは設計の選択で、この実験では全量書き出しの側に置いた。
5. **短い記録は JP_DocumentReference（JP Core では暫定プロファイル）で全項目が往復し、検証の誤りも0件だった**。ただし SOAP の欄の見分けや確定日時の置き場所は、ZERO が独自に決めた約束に頼っている。また添付の `contentType`（MIME 型）の検査は、**JP の用語集（`jpfhir-terminology.r4`）が MIME 型のコード体系 `urn:ietf:bcp:13` を805件の閉じた一覧として定義しており、検証器がその一覧と文字列の完全一致で照らす**ことで決まっていた。一覧にある `text/plain;charset=UTF-8` は通り、一覧にない `text/plain;charset=utf-8` は誤りになり、MIME 型でない `json` は一覧にあるので通る。用語集を読み込まないと、この検査は警告だけで行われない（2.5節）。
6. 参考として JP-CLINS 1.13.0（電子カルテ情報共有サービスの仕様）の JP_Patient_eCS で同じ患者を検証すると、5人とも誤りになった。主な理由は、**ZERO が氏名の語の間に入れる全角空白が規則 R1113 で禁じられていること**と、**名（given）が必須なのに ZERO は姓と名を分けて持たないこと**の2つ。

## 2. 調べたこと

### 2.1 方法

- 実験のコードは `experiments/e1-fhir-roundtrip/` に置いた。製品のソリューション（`Zero.slnx`）には入れておらず、CI でもビルドしない。部品の版はこのフォルダの `Directory.Packages.props` で固定した。`Hl7.Fhir.R4` 6.9.0、`Firely.Fhir.Validation.R4` 3.7.0、`Firely.Fhir.Packages` 6.3.0 を使い、警告・解析・null 許容の設定は直下の `Directory.Build.props` をそのまま受け継ぐ。.NET SDK は 10.0.404。
- FHIR パッケージは `fetch-packages.sh` で取得する。置き場所はリポジトリの外（既定は `~/.cache/zero-e1/packages`）で、SHA-256 を照合する。使ったのは `hl7.fhir.r4.core` 4.0.1、`jp-core.r4` 1.2.0（スナップショット版）、`jpfhir-terminology.r4` 2.2611.0。参考の検証では、`--clins` を付けて `jp-core.r4` 1.1.2-clins と `jp-eCSCLINS.r4` 1.13.0 も取得した。このうち CLINS の2つは 2026-12-04 に取り直し、前の担当が置いた値と SHA-256 が一致することを確かめた。どのパッケージもリポジトリには入れていない。
- 患者の型（`ZeroModel.cs`）は、製品の型が `internal` で参照できないため、`docs/specs/patients.md` の4.1〜4.7節の列を写して作った。医療機関の分け（`tenant_id`）は写していない。医療機関は、患者IDの名前空間（医療機関コード10桁）で表した。
- 短い記録は製品にまだないので、`docs/status/ROADMAP.md` の M2.5 の段階3（SOAP の4欄、下書き→確定、確定した時点の患者の版、受付）から【仮の型】を作った。
- 架空のデータは、患者5人と記録2件。往復で落ちやすい形を選んで混ぜた：語の間の全角空白、中黒と長音、英字の氏名、空白のない氏名、2月29日生まれ、下限の生年月日（1870-01-01）、性別の other・unknown、住所・電話のない患者、マイクロ秒つきの時刻、連絡先の訂正と識別情報の訂正の版、同一人物の疑いの印（有効なものと外したもの）、改行を含む記録、空の欄。郵便番号 000-0000、都道府県番号 00 の医療機関コードなど、実在しない値を使った。
- 書き出しは3段で比べた。A段：JP_Patient を今の版の1件だけ（拡張なし）。B段：A段に、過去の版の JP_Patient と、版ごとの FHIR 本体の Provenance を加える（独自の拡張・コードなし）。C段：B段に、ZERO 独自の拡張（同一人物の疑いの印）とコード体系（版の種類）を加える。拡張の定義は `definitions/` に置き、正規URLには予約された `.invalid` のドメインを使った。
- 各段で、Bundle（collection）を JSON にして厳しい読み方で読み直し、Bundle と中の各リソースを検証し、ZERO の形に組み立て直して項目ごとに比べた。値そのものは出力せず、一致・失われる・変わる・元も戻りも空の件数だけを出す。
- 検証器が実際に検査していることを確かめるため、わざと崩したデータ（対照）も検証した（2.5節）。
- 値セットの展開の上限は 200,000 件に上げた。既定の 500 件のままだと、国内マスタのコードが検査されずに通ってしまう（`jp-core-and-firely-sdk.md` 4.5節）。

動かし方：`cd experiments/e1-fhir-roundtrip && ./fetch-packages.sh [--clins] && dotnet run [-- --out <書き出したJSONを置くフォルダ>]`。手元では5秒ほどで終わった。

### 2.2 患者：項目ごとの結果

表の各欄は「結果（架空の5人のうち、一致・失われる・変わる・元も戻りも空の人数）」。「空」は、その架空データでは値がなく確かめていない人数。「書き出していない」は、書き出さないと決めて往復を試していない項目で、往復の結果の「失われる」とは別のもの（値あり・空の人数だけを示す）。

| 項目 | A：JP_Patient だけ | B：＋過去の版と Provenance | C：＋独自の拡張・コード | 載せ方 |
| --- | --- | --- | --- | --- |
| 内部のID | 一致（5） | 一致（5） | 一致（5） | `Patient.id` |
| 患者番号（検査用の数字つき） | 一致（5） | 一致（5） | 一致（5） | `identifier`（system は `urn:oid:1.2.392.100495.20.3.51.1`＋医療機関コード10桁）。取り込み時に検査用の数字を確かめる |
| 氏名（語の間の全角空白を含む） | 一致（5） | 一致（5） | 一致（5） | `name.text`＋表記の種別 IDE（漢字）。ZERO は姓と名を分けないので family/given は使わない |
| カナ | 一致（5） | 一致（5） | 一致（5） | `name.text`＋表記の種別 SYL（カナ） |
| 読みの鍵（カナから作り直す） | 一致（5） | 一致（5） | 一致（5） | 書き出さずに、取り込み時にカナから作る |
| 生年月日（2月29日、1870-01-01） | 一致（5） | 一致（5） | 一致（5） | `birthDate` |
| 性別（other・unknown を含む） | 一致（5） | 一致（5） | 一致（5） | `gender`（符号が同じ） |
| 郵便番号 | 一致（2、空3） | 一致（2、空3） | 一致（2、空3） | `address.postalCode`。ZERO の7桁を「3桁-4桁」に直して書き、取り込みでハイフンを除く |
| 住所 | 一致（2、空3） | 一致（2、空3） | 一致（2、空3） | `address.text` |
| 電話 | 一致（3、空2） | 一致（3、空2） | 一致（3、空2） | `telecom`（phone）。ZERO は用途（自宅・携帯）を持たないので `use` は付けない |
| 今の版の番号 | 一致（5） | 一致（5） | 一致（5） | `meta.versionId` |
| 今の版の記録日時（マイクロ秒つきを含む） | 一致（5） | 一致（5） | 一致（5） | `meta.lastUpdated`／`Provenance.recorded` |
| 今の版の記録者 | **失われる（5）** | 一致（5） | 一致（5） | `Provenance.agent.who` |
| 今の版の種類（登録・連絡先の訂正・識別情報の訂正） | **失われる（5）** | **失われる（1）**・一致（4） | 一致（5） | B段：`Provenance.activity` が CREATE なら登録と分かるが、UPDATE からは2種類の訂正を区別できない。C段：独自のコード体系を併記する |
| 今の版の訂正の理由 | **失われる（1、空4）** | 一致（1、空4） | 一致（1、空4） | `Provenance.reason.text` |
| 版の行のID | **失われる（5）** | 一致（5） | 一致（5） | `Provenance.id` |
| 過去の版の中身（氏名〜電話） | **失われる（1、空4）** | 一致（1、空4） | 一致（1、空4） | 版ごとの JP_Patient（同じ fullUrl で、`meta.versionId` が違う） |
| 過去の版の種類・理由・記録日時・記録者 | **失われる（1、空4）** | **失われる（1、空4）** | 一致（1、空4） | B段では連絡先の訂正の版の種類が空になる |
| 登録日時・登録者 | **失われる（5）** | 一致（5） | 一致（5） | 版1の Provenance から組み立て直す |
| 登録の要求ID（二重送信の防止） | 書き出していない（値あり5） | 書き出していない（値あり5） | 書き出していない（値あり5） | 往復を試していない。標準の項目には載せる先がない（独自の拡張でなら運べるはず。試していない） |
| 重複の確かめの結果 | 書き出していない（値あり5） | 書き出していない（値あり5） | 書き出していない（値あり5） | 同上 |
| 「別人として登録」のときに見せた候補 | 書き出していない（値あり1、空4） | 書き出していない（値あり1、空4） | 書き出していない（値あり1、空4） | 同上 |
| 訂正の後の確かめ終わり（誰がいつ） | 書き出していない（値あり1、空4） | 書き出していない（値あり1、空4） | 書き出していない（値あり1、空4） | 同上 |
| 同一人物の疑いの印（有効な相手） | **失われる（2、空3）** | **失われる（2、空3）** | 一致（2、空3） | C段：独自の拡張 `identity-link-suspicion` |
| 印の来歴（世代・理由・付けた人と日時・外した記録） | **失われる（3、空2）** | **失われる（3、空2）** | 一致（3、空2） | 同上（外した記録も同じ拡張の部分として持つ） |

補足：

- JP_Patient の検証は、A・B・C段のすべてで誤りも警告も0件だった（Patient を A段で5件、B・C段で各7件。B・C段の Provenance 各7件と Bundle 各5件も同じ）。C段は、独自の拡張の定義を読み込んだ検証器で検証した。
- B段の Bundle では、同じ患者の版ごとの Patient が同じ fullUrl を持つ。FHIR R4 の Bundle の規則は「FullUrl must be unique in a bundle, or else entries with the same fullUrl must have different meta.versionId (except in history bundles)」としており（[Bundle][fhir-bundle]）、検証器もこの形を誤りとしなかった。
- 同一人物の疑いを Patient.link で表さなかった理由：FHIR R4 の Patient.link の定義は「Link to another patient resource that concerns the same actual patient」（同じ実在の患者についての別の Patient への参照）である（[Patient の定義][fhir-patient-def]）。ZERO の印は「同一人物かもしれない」という疑いで、外すこともあるので、意味が合わない。ほかの標準の手段も見た。Linkage（R4 では成熟度0・試用）は「同じ現実の『出来事・もの』を指す2つ以上の記録」を示すもので（[Linkage][fhir-linkage]）、Patient.link と同じく「同じであること」を表す。拡張 `match-grade`（certain・probable・possible・certainly-not）は疑いの度合いを表せるが、使える場所は検索結果の `Bundle.entry.search` に限られ（[match-grade][fhir-match-grade]、[MatchGrade][fhir-match-grade-vs]）、患者に付けて保存する印には使えない。このため独自の拡張にした。
- Provenance.target は版を指す参照（`Patient/{id}/_history/{版}`）にした。FHIR R4 は target を「usually version specific」とし、版を区別する必要があるなら参照に版の情報を含めるよう書いている（[Provenance][fhir-provenance]）。JP Core 1.2.0 には Provenance のプロファイルがないので、FHIR 本体の定義で検証した（`jp-core-and-firely-sdk.md` 5節）。
- 郵便番号の形：JP_Patient の `address.postalCode` の説明には「3桁数字とハイフン1文字と4桁数字からなる半角８文字、または最初の3桁だけの3文字」とある（JP Core 1.2.0 パッケージの `StructureDefinition-jp-patient.json`）。ただし、これは説明文だけで制約にはなっていない。ハイフンなしの7桁でも検証は通った（2.5節）。変換の側で形をそろえる必要がある。

### 2.3 短い記録（仮の型）：項目ごとの結果

JP Core 1.2.0 には経過記録や Composition（文書の構成）のプロファイルがない。そこで JP_DocumentReference（暫定プロファイル）に、SOAP の4欄を4つの添付として載せた。種類は LOINC 11506-3（Progress note）。

| 項目 | 結果（2件：確定1・下書き1） | 載せ方 | 標準の意味か、ZERO の約束か |
| --- | --- | --- | --- |
| 記録のID | 一致（2） | `id` | 標準 |
| 記録の版の番号 | 一致（2） | `meta.versionId` | 標準 |
| 患者 | 一致（2） | `subject` | 標準 |
| 確定した時点の患者の版 | 一致（2） | `subject` を版を指す参照（`Patient/{id}/_history/{版}`）にする | 標準の書き方。ただし受け手が版つきの参照を解決できるとは限らない（推定） |
| 受付 | 一致（2） | `context.encounter`（受付を Encounter として参照） | 標準。受付の中身は書き出していない |
| 状態（下書き・確定） | 一致（2） | `docStatus`（preliminary／final） | 標準 |
| S（改行を含む）・O・A・P | 一致（S は2、O・A・P は1、空1） | 添付4つ。欄は `attachment.title` の S/O/A/P で見分ける。本文は UTF-8 で `data` に入れる。空の欄は `data` を付けない | **ZERO の約束**。title で欄を見分ける決まりは標準にはない |
| 作成者 | 一致（2） | `author` | 標準 |
| 作成日時 | 一致（2） | `attachment.creation` | 標準 |
| 確定日時 | 一致（1、空1） | `date` | **ZERO の約束**。R4 の `DocumentReference.date` は「参照が作られた日時」で、確定日時という意味ではない |
| 確定者 | 一致（1、空1） | `authenticator` | 標準に近い（「文書が有効であると認めた人」） |

- 検証は、記録2件とも誤りも警告も0件だった。添付の `contentType` は `text/plain;charset=UTF-8` にした。
- `contentType` の検査の仕組み：FHIR R4 の `Attachment.contentType` は値セット MimeType に required で束縛され、定義には「Includes mime type parameters such as charset where appropriate」とある（[データ型の定義][fhir-datatypes-def]）。値セット MimeType は「BCP-13 のすべてのコード」を含むと定め、中身は `urn:ietf:bcp:13` のコード体系を丸ごと含む形だけである（[MimeType][fhir-mimetypes]。FHIR 本体のパッケージの `ValueSet-mimetypes.json` の compose も `include: [{system: urn:ietf:bcp:13}]` だけ）。FHIR 本体のパッケージには、このコード体系の定義（CodeSystem）は入っていない。一方、用語集 `jpfhir-terminology.r4` 2.2611.0 の `CodeSystem-jp-codesystem-mimetype.json` は、正規URL `urn:ietf:bcp:13`、`content: complete`、`count: 805` で、このコード体系を閉じた一覧として定義している（タイトルは「JP Core MimeType」）。Firely の検証器（実験では LocalTerminologyService を使った）は、用語集を読み込んだときだけ `contentType` を誤りにし、読み込まないときはコード体系が見つからないという警告だけを出した（2.5節）。このことと下の対照の結果から、**検証器はこの一覧と照らしており、一覧にある文字列と完全に一致するものだけが通る**と判断した（Firely のソースは読んでおらず、振る舞いからの判断）。一覧には `text/plain;charset=UTF-8`・`text/plain;charset=Shift_JIS` があり、`text/plain;charset=utf-8` はない。また MIME 型でない `json`・`xml` も一覧にある。一覧は `caseSensitive: false` と宣言しているが、検証器は大文字の `TEXT/PLAIN` を誤りにした（2.5節）。
- 最初の版の報告では、`text/plain;charset=utf-8` が誤りになったことを「Firely の検証器が文字コードの指定を付けた形を受け付けない」と書いたが、誤りだった。誤りの文言は FHIR 本体の値セットの名前（MimeType）を出すが、照らしている一覧は JP の用語集のものだった。
- 署名（電子署名）、訂正の版、取消は、記録の型にまだないので試していない。

### 2.4 `jp-core-and-firely-sdk.md` の5節の候補がどうなったか

| 区分（5節） | この実験での結果 |
| --- | --- |
| 訂正・版の履歴 | 患者の基本情報では、版ごとの Patient と FHIR 本体の Provenance で、版の中身・記録者・日時・理由・行のIDが戻った（B段）。訂正の種類（連絡先か識別情報か）だけは、独自のコード体系がないと失われる。JP Core に Provenance のプロファイルがないこと（5節の記述）はそのとおりで、FHIR 本体の定義で検証した。記録の版の履歴は、型がまだないので試していない |
| 確定・承認・署名 | 確定・下書きは `docStatus`、確定者は `authenticator` で戻った。確定日時は `date` に置いたが、意味が合わないので ZERO の約束になる。署名は試していない |
| 経過記録・SOAP の自由記載 | 5節のとおり専用のプロファイルはない。DocumentReference の添付4つで本文（改行を含む）は戻ったが、欄の見分けは独自の約束（title）に頼る。受け手が SOAP の欄として読める保証はない（推定） |
| テンプレート入力 | 試していない（型がない） |
| 病名の業務属性 | 試していない（M3 の範囲） |
| 処方の状態 | 試していない（M3 の範囲） |
| 院内独自のコード | 試していない |
| マスタの版 | 試していない |
| 業務・事務の情報 | 受付は Encounter への参照だけを書き出した。受付の中身（受付時刻・診療科・状態）は試していない（M2.5 の段階2の型ができてから） |
| 監査・アクセス記録 | 試していない |
| 送る側の制約で落ちるもの | JP-CLINS の Patient だけを参考に試した（2.6節）。Bundle の形の制約は試していない |
| （新たに見つかったもの）同一人物の疑いの印 | 標準の項目では表せず、独自の拡張が要る（2.2節） |
| （新たに見つかったもの）ZERO の中だけの項目 | 登録の要求ID・重複の確かめ・見せた候補・確かめ終わりは、FHIR の標準の項目には載せる先がない。この実験では書き出しておらず、往復は試していない。独自の拡張で運ぶか全量書き出しで受け持つかは設計の選択で、ここでは全量書き出しの側に置いた |

### 2.5 対照（わざと崩したデータ）

「誤り0件」が、検証器が何も検査せずに通しただけではないことを確かめた。

| 崩し方 | 結果 | 分かること |
| --- | --- | --- |
| JP_Patient の identifier を除く | 誤り1（Missing required member: 'identifier'） | JP Core の必須（1..*）を検査している |
| identifier.value を除く | 誤り1 | FHIR 本体では任意で JP Core が必須にした要素も検査している |
| 郵便番号をハイフンなし7桁にする | 誤りも警告も0 | JP Core の「3桁-4桁」は説明文だけで、検査されない |
| 氏名の表記の種別を一覧にない値にする | 誤り2 | 拡張の値の required の束縛を検査している |
| 独自の拡張つきの Patient を、拡張の定義を読み込まずに検証 | 誤り0・**警告1**（拡張の定義を解決できない） | 受け手が JP Core だけで検証すれば、ZERO の拡張で受け取りを拒まれることはない（警告にとどまる）。逆に、拡張の中身の誤りは、定義を読み込まないと見つからない |
| 独自の拡張に、定義にない部分を足す | 誤り1（閉じたスライスに合わない） | 定義を読み込めば、拡張の形を検査できる |
| 独自の拡張から必須の部分（理由）を除く | 誤り1 | 同上 |

contentType は、同じ値を「用語集あり」（ふだんの構成：FHIR 本体・JP Core 1.2.0・用語集）と「用語集なし」（FHIR 本体と JP Core 1.2.0 だけ）の2つの検証器で試した。記録2件の4つの添付すべてを同じ値にしたので、誤り・警告は4件ずつ出る。

| contentType | 用語集の一覧に | 用語集あり | 用語集なし |
| --- | --- | --- | --- |
| `text/plain` | ある | 誤りも警告も0 | 警告4 |
| `text/plain;charset=UTF-8`（記録の書き出しで使う形） | ある | 誤りも警告も0 | 警告4 |
| `text/plain;charset=utf-8`（小文字） | ない | 誤り4 | 警告4 |
| `text/plain; charset=UTF-8`（空白つき） | ない | 誤り4 | 警告4 |
| `text/plain;charset=Shift_JIS` | ある | 誤りも警告も0 | 警告4 |
| `TEXT/PLAIN`（大文字） | ない | 誤り4 | 警告4 |
| `json`（MIME 型ではない） | ある | **誤りも警告も0** | 警告4 |
| `application/x-zero-nonexistent`（登録のない MIME 型） | ない | 誤り4 | 警告4 |

分かること：

- 用語集ありでは、MimeType の検査は**用語集の一覧との文字列の完全一致**になる。MIME 型として同じ意味の書き方（大文字・小文字、空白）でも、一覧にない形は誤りになる。逆に、一覧にあれば MIME 型でない値（`json`）も通る。
- 用語集なしでは、`urn:ietf:bcp:13` のコード体系が見つからず（警告の文言は「The ValueSet expander cannot find codesystem 'urn:ietf:bcp:13'」）、どの値も警告だけで検査されない。required の束縛でも、受け手が JP の用語集を読み込んでいなければ `contentType` は実質検査されない。

### 2.6 参考：JP-CLINS 1.13.0 の JP_Patient_eCS で検証した結果

A段の患者を、`meta.profile` だけ JP_Patient_eCS に差し替えて検証した。JP-CLINS は JP Core 1.1.2-clins に依存し、JP Core 1.2.0 とプロファイルの正規URLが同じなので、検証器は別に作った（`jp-core-and-firely-sdk.md` 3.4節）。5人とも誤りがあった。

| 誤り（検証器の文言の要約） | 人数 | ZERO の型との関係 |
| --- | --- | --- |
| R1113：漢字・カナの氏名は、姓と名を区切らないか、半角空白で区切る。全角空白を含んではならない | 4 | **ZERO は語の間の空白を全角1つにそろえて保存する**（`docs/specs/patients.md` 4.3節）。書き出しで半角に直す必要がある。空白のない氏名（1人）は通った |
| 名（given）がない（漢字・カナの両方の name） | 10件（5人×2） | **ZERO は姓と名を分けて持たない**。JP_Patient では text だけで足りたが、JP_Patient_eCS では given が要る |
| R1012：被保険者の識別子（保険者の被保険者番号か公費の受給者番号）がちょうど1つ必要 | 5 | 保険の記録（#90）がまだない。保険の型ができたら、そこから書く |
| 住所がない | 2 | ZERO の住所は任意（NULL 可） |
| 住所の text がない（郵便番号だけの住所） | 1 | 同上 |

## 3. 本プロジェクトへの影響

1. **M4 の往復変換は、患者については、この形（JP_Patient＋版ごとの Patient＋FHIR 本体の Provenance）のまま広げられる**。識別に使う項目は拡張なしで載る。
2. **独自の拡張・コードが要るのは2つ**：版の種類（連絡先の訂正と識別情報の訂正の区別）と、同一人物の疑いの印。どちらも、取り違えの防止（訂正の後の確かめ、REQ-208・REQ-209）に関わる情報なので、落とすと危ない（推定）。
3. **ZERO の中だけの項目（4つ）は、FHIR の標準の項目には載せる先がない**。独自の拡張で運ぶか、全量書き出しで受け持つかは設計の選択で、この実験では全量書き出しの側に置き、FHIR には書き出していない（往復は試していない）。ADR-0003 は初めから「標準で表せない記録・履歴…は、独自の公開形式も含めて全量を書き出せるようにする」としており、FHIR だけで欠けなく運ぶことを前提にしていない。この4項目は、その「標準で表せないもの」に当たる。
4. **短い記録は DocumentReference で運べるが、欄の見分けと確定日時は ZERO の約束になる**。他のシステムとやり取りするには、JP Core にない約束を文書にして公開するか、JP-CLINS の文書の形（Composition）に合わせるかを、M4 で決めることになる（推定）。
5. **JP-CLINS に出すなら、氏名の持ち方が効く**。全角空白は書き出しで半角に直せば済む。一方、名（given）は、ZERO が姓と名を分けて持たない限り、空白の位置から推し量るしかない。英字の氏名や3語以上の氏名（架空データの1人）では推し量りが外れうる（推定）。
6. **`contentType` は、JP の用語集の一覧にある書き方（`text/plain;charset=UTF-8`）に合わせれば通る**。この実験の書き出しはそう直した。一方で、用語集を読み込んだ検証は一覧との完全一致なので MIME 型でない `json` も通し、用語集を読み込まない検証は `contentType` を検査しない（警告だけ）。どちらの構成でも、検証器の「誤り0件」は「正しい MIME 型である」ことを意味しない。
7. 独自の拡張を使うときは、ZERO 自身の検証で拡張の定義を必ず読み込む。読み込まないと、拡張の中身の誤りは警告1件に埋もれる（2.5節）。

## 4. オーナーへの確認事項

なし。

最初の版では「Firely に報告するか」を確認事項にしていたが、原因が Firely でないと分かったので取り下げた。報告の先があるとすれば、`urn:ietf:bcp:13` を閉じた一覧として定義している用語集（`jpfhir-terminology.r4`）の側である。ただし、一覧にある書き方に合わせれば製品の作りは進められ（3節の6）、一覧が閉じていることを JP の用語集が意図して決めたのかどうかも確かめていない（5節）。このため、いまオーナーの判断を要する事項にはしない。製品で FHIR の書き出しを作る段（M4）で困ることが出たら、そのとき改めて判断待ちに積む。

## 5. 未確認のまま残したこと

- 用語集 `jpfhir-terminology.r4` が `urn:ietf:bcp:13` を `content: complete` の閉じた一覧として定義しているのが、意図したもの（JP で使う MIME 型を絞る）なのかどうか【要確認】。用語集の説明は「mime type」の1語だけで、意図は書かれていない。
- 一覧が `caseSensitive: false` と宣言しているのに、Firely の検証器が大文字の `TEXT/PLAIN` を誤りにした理由【要確認】。検証器が caseSensitive を見ていないのか、別の理由かは調べていない。
- HL7 の公式検証器（`validator_cli.jar`）で同じ値を試すとどうなるか（BCP-13 を外部の用語として扱うか、JP の一覧を使うか）は試していない。
- 記録の型は【仮の型】で試した。製品の段階3の型ができたら、同じ実験をやり直す必要がある。訂正・追記・取消の版、署名は試していない。
- 受付の中身（Encounter に何を載せるか）、保険、病名、処方、検査は、型がまだないので試していない。
- 書き出したものを他のシステム（FHIR サーバーなど）に入れて読み戻すことはしていない。往復は、JSON にして Firely で読み直すところまで。
- JP-CLINS は Patient を1種類のプロファイルで検証しただけで、Bundle や文書の形は試していない。
- 架空の患者は5人だけ。氏名の文字の種類（外字・異体字、サロゲートペア）や、長い住所は試していない。
- 製品の患者の型を写したのは 2026-12-04 時点の `docs/specs/patients.md` 4節。製品のコードとの一致は、写した仕様を通してしか確かめていない。

## 6. その結果で何を変えるか

ロードマップの E1 の「その結果で変えること」に当てはめると、**患者は「素直に載る」側、記録と内部の項目は「落ちる」側**だった。次のように変えることを提案する（PM が `docs/status/decisions.md` に記録し、チケットにする）。

1. **M4 の FHIR 往復変換は、患者の部分をこの実験の形のまま広げる**。JP_Patient＋版ごとの Patient＋Provenance を基本にする。独自の拡張とコード体系は2つ（版の種類、同一人物の疑いの印）に限り、定義を公開する。正規URLは製品用に決め直す（今は `.invalid`）。
2. **M4 の「独自の公開形式での全量書き出し」の範囲に、少なくとも次を入れることを先に決める**（提案）：登録の要求ID、重複の確かめの結果、「別人として登録」のときに見せた候補、訂正の後の確かめ終わり、記録の SOAP の欄の区別、確定日時。どれも FHIR の標準の項目には載せる先がない。独自の拡張で FHIR に載せる道もあるが、他のシステムが読まない ZERO の中だけの情報を拡張にしても受け手の役に立たないので、ADR-0003 の決めどおり独自の公開形式の全量書き出しで受け持つほうが素直と考える（推定）。
3. **患者の型に姓・名の区別を足すかを、M3 の前に決める**（担当：architect。`docs/specs/patients.md` 4.3節の `name`・`name_kana` の持ち方の見直し。必要なら新しい ADR）。JP-CLINS の given は、空白からの推し量りでは英字・3語以上の氏名で外れうる。足すなら、入力の時点で姓と名を分けて持つ項目を任意で加え、今の1つの文字列はそのまま残す形が、作り直しが少ない（推定）。JP-CLINS への接続を目標にするかはオーナーの判断待ち（`jp-core-and-firely-sdk.md` 7節の1）なので、決めるのは「足せる形にしておくか」までにする。
   - 答え（#305）：足す。1つの文字列を正本のまま残し、姓・名の分け目を任意で足して、文字列と食い違わないよう DB で縛る。`docs/specs/patient-name-parts.md`、ADR-0029。
4. **短い記録（M2.5 の段階3）の型は、今の仮の型の項目（版の番号、確定した時点の患者の版、受付、確定者・確定日時、作成者・作成日時）を持つ形にする**。どれも DocumentReference の標準の項目か約束に載ることを確かめた。段階3の型ができたら、この実験の記録の部分をやり直す。
5. **製品の FHIR 検証の試験に、2.5節の対照を入れる**。とくに「拡張の定義を読み込んでいるか」「値セットの展開の上限」「`contentType` の扱い」の3つ。`contentType` については、(1) 用語集を読み込まないと検査されない（警告だけ）ので、製品の検証では用語集を必ず読み込み、読み込めていることを試験で確かめる、(2) 用語集を読み込んでも一覧との完全一致なので、MIME 型でない値（`json` など）が通る。製品の書き出しは `contentType` を決まった値（`text/plain;charset=UTF-8`）だけにして、検証器に頼らず変換の側で固定する、の2点を入れる。
6. **書き出しの変換に、形をそろえる処理を入れる**：郵便番号の「3桁-4桁」（検証では見つからないため）、JP-CLINS 向けには氏名の空白を半角に直すこと。

## 7. 出典の一覧（確認日はすべて 2026-12-04）

- 実験のコード：`experiments/e1-fhir-roundtrip/`、結果の出力：`experiments/e1-fhir-roundtrip/result-2026-12-04.md`（このPR）
- ZERO の患者の型：`docs/specs/patients.md` 4節、`docs/status/ROADMAP.md`「M2.5 の中身」
- JP Core 1.2.0 スナップショットパッケージ（`StructureDefinition-jp-patient.json` の `Patient.address.postalCode`・`Patient.name`・`Patient.identifier.system` の説明）：https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz
- 用語集 2.2611.0：https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz
- JP Core 1.1.2-clins：https://jpfhir.jp/fhir/core/1.1.2-clins/jp-core.r4-1.1.2-clins-snap.tgz
- JP-CLINS 1.13.0（JP_Patient_eCS の制約 R1113・R1012 は、検証器が出した制約の文言で確認）：https://jpfhir.jp/fhir/clins/pkghistory/jp-eCSCLINS.r4-1.13.0-snap.tgz
- FHIR R4 本体のパッケージ：https://packages.fhir.org/hl7.fhir.r4.core/4.0.1
- [fhir-patient-def]：https://hl7.org/fhir/R4/patient-definitions.html — Patient.link の定義
- https://hl7.org/fhir/R4/codesystem-link-type.html — Patient.link.type のコード
- [fhir-bundle]：https://hl7.org/fhir/R4/bundle.html — fullUrl の一意の規則
- [fhir-provenance]：https://hl7.org/fhir/R4/provenance.html — Provenance.target と版つきの参照
- [fhir-datatypes-def]：https://hl7.org/fhir/R4/datatypes-definitions.html — Attachment.contentType の定義
- [fhir-mimetypes]：https://hl7.org/fhir/R4/valueset-mimetypes.html — 値セット MimeType
- 用語集 2.2611.0 の `package/CodeSystem-jp-codesystem-mimetype.json`（url `urn:ietf:bcp:13`、content `complete`、count 805、caseSensitive false）と、FHIR 本体 4.0.1 の `package/ValueSet-mimetypes.json`（compose は `urn:ietf:bcp:13` を丸ごと含むだけ）：上の各パッケージ
- [fhir-linkage]：https://hl7.org/fhir/R4/linkage.html — Linkage の目的（同じ現実の出来事・ものを指す記録の結びつけ）
- [fhir-match-grade]：https://hl7.org/fhir/R4/extension-match-grade.html — 拡張 match-grade（使える場所は Bundle.entry.search）
- [fhir-match-grade-vs]：https://hl7.org/fhir/R4/valueset-match-grade.html — MatchGrade のコード
- ADR-0003：`docs/adr/0003-business-model-as-source-of-truth.md`「決定」の4つ目
- 設計メモ：`docs/research/jp-core-and-firely-sdk.md`（4.5節・5節・7節）

[fhir-patient-def]: https://hl7.org/fhir/R4/patient-definitions.html
[fhir-bundle]: https://hl7.org/fhir/R4/bundle.html
[fhir-provenance]: https://hl7.org/fhir/R4/provenance.html
[fhir-datatypes-def]: https://hl7.org/fhir/R4/datatypes-definitions.html
[fhir-mimetypes]: https://hl7.org/fhir/R4/valueset-mimetypes.html
[fhir-linkage]: https://hl7.org/fhir/R4/linkage.html
[fhir-match-grade]: https://hl7.org/fhir/R4/extension-match-grade.html
[fhir-match-grade-vs]: https://hl7.org/fhir/R4/valueset-match-grade.html
