# JP Core の対象リソースと Firely .NET SDK の利用条件

- 確認日：2026-12-01（出典はすべてこの日に確認）
- チケット：#7
- 関連：ADR-0001（技術構成）、ADR-0003（業務データモデルを正本とし、FHIR / JP Core は境界で変換する）

## 1. 問いと結論

| 問い | 結論 |
| --- | --- |
| JP Core の最新版と、対象9リソースのプロファイル・必須要素・コード体系 | 最新版は **JP Core 1.2.0（2025-07-30）**。9リソースのプロファイルと必須要素は2節の表のとおり。JP Core 自体の必須要素は少なく、Must Support（対応必須）の指定もほとんどない。国内コード体系（MEDIS病名、JLAC10、YJ・HOT・一般名処方コード、JAMI用法など）は、別の用語集パッケージ（jpfhir-terminology）に入っている |
| 電子カルテ情報共有サービスの仕様と JP Core の関係 | 仕様は **JP-CLINS 1.13.0**（2文書5情報＋患者サマリー）と **健診結果報告書 FHIR 記述仕様 1.7.0**。JP-CLINS は JP Core 1.2.0 ではなく、**専用の JP Core 1.1.2-clins** から派生しており、必須要素がずっと多い。国の技術解説書 v2.1.0 は「モデル事業の検証用で、確定版の公開までは実装・導入は控えて」と書いている |
| Firely .NET SDK のライセンス・.NET 10 対応・検証に要るパッケージと保守状況 | SDK本体・検証器・パッケージ読込部品は、いずれも **BSD 3条項ライセンス**。OSS公開・自院利用・他法人への提供のどれでも使える（著作権表示の同梱が条件）。**v6.6.0（2026-10-02）から net10.0 に正式対応**。2026年はほぼ毎月リリースがあり、活発に保守されている |
| 実際に JP Core で検証できるか（手元で試した結果） | JP Core 1.2.0 の例示データ47件は全件エラーなし。わざと違反させたデータも正しく検出した。ただし、(1) 値セット展開の上限（既定500件）を上げないと国内マスタのコード検査が素通りになる、(2) **JP-CLINS 1.13.0 の検査結果プロファイルは Firely の検証器で読み込めず**、紹介状の Bundle では検証器が例外で止まった。JP-CLINS への適合確認は、当面は公式手順の HL7 公式検証器（Java）を併用する必要がある |
| 変換で情報が欠けうる箇所 | 訂正・版の履歴、確定・署名、経過記録の自由記載、テンプレート入力、病名・処方の業務上の属性、院内独自コード、監査ログなど。5節に候補を挙げた |

## 2. JP Core（最新版）の対象リソース

### 2.1 版と配布

- 公開されている版は 1.0.5、1.1.0、1.1.1、1.1.2、1.1.2-clins、1.2.0。1.2.0 が「current」とされている。開発中の 1.3.0-dev もある（[JP Core 版一覧][jpcore-top]）。
- 1.2.0 は FHIR 4.0.1 に基づく。配布パッケージは `jp-core.r4-1.2.0.tgz`（差分版）と `jp-core.r4-1.2.0-snap.tgz`（スナップショット版）（[同][jpcore-top]）。
- パッケージ名は `jp-core.r4`、正規URL（canonical）は `http://jpfhir.jp/fhir/core`。パッケージの依存欄は `hl7.fhir.r4.core 4.0.1` だけだが、実装ガイドの定義では `jpfhir-terminology.r4` に依存している（[1.2.0 パッケージ][jpcore-pkg] 内の `package.json` と `ImplementationGuide-jpfhir.jp.core.json` で確認）。
- FHIR の公式パッケージ登録所（packages.fhir.org）と Simplifier の登録所では、`jp-core.r4` の最新は 1.1.0 で、1.2.0 は登録されていない（[packages.fhir.org][reg-fhir]、[packages.simplifier.net][reg-simplifier]）。1.2.0 を使うには jpfhir.jp から tgz を取得する必要がある。
- 実装ガイドには「現時点において日本 HL7 協会が承認するものではないため、実装や利用は全て自己責任で行なうこと」とある。実装ガイドそのもののライセンス表記はない（著作権表示は日本医療情報学会の研究会）（[JP Core 1.2.0 概説][jpcore-general]）。

### 2.2 プロファイルと必須要素

[1.2.0 スナップショットパッケージ][jpcore-pkg] の StructureDefinition を機械的に読み取った結果。「必須」は最小出現数が1以上の要素（親要素が必須のものに限る）。FHIR本体から引き継いだ必須要素（status など）も含めて書いた。

| リソース | プロファイル（正規URLの末尾） | 必須要素 | 主なコード体系・識別子 |
| --- | --- | --- | --- |
| Patient | `JP_Patient` | identifier（1..*）とその value | 氏名は漢字・カナを `iso21090-EN-representation` 拡張（IDE / SYL）で区別。患者IDの system は例示で `urn:oid:1.2.392.100495.20.3.51.1` ＋医療機関コード10桁 |
| Practitioner | `JP_Practitioner` | なし | 医籍登録番号 `http://jpfhir.jp/fhir/core/mhlw/IdSystem/medicalRegistrationNumber`、麻薬施用者免許番号（qualification のスライス） |
| Encounter | `JP_Encounter` | status、class | class は HL7 v3 ActEncounterCode（extensible） |
| Condition | `JP_Condition` | subject | severity は `JP_ConditionSeverity_VS`。code はFHIRの例示値セットのみ |
| 〃 | `JP_Condition_Diagnosis`（診断用） | subject | code に4つのスライス：MEDIS病名交換用コード（`http://medis.or.jp/CodeSystem/master-disease-exCode`）、病名管理番号（`.../master-disease-keyNumber`）、レセプト電算処理用傷病名コード（`http://jpfhir.jp/fhir/core/mhlw/CodeSystem/masterB-disease`）、ICD-10 2013（`.../ICD10-2013-full`）。前置・後置の修飾語拡張、転帰拡張あり |
| Observation | `JP_Observation_Common` ほか14種（検体検査、バイタル、身体計測、身体所見、生活背景、心電図、内視鏡、放射線、微生物、歯科） | status、category（独自カテゴリ1つ以上）、code | 検体検査 `JP_Observation_LabResult` は追加で subject、effective[x]、specimen、code.coding が必須。code の推奨値セットは JLAC10 17桁（`http://medis.or.jp/CodeSystem/master-JLAC10-17digits`）。バイタルは MEDIS 看護観察項目コード |
| MedicationRequest | `JP_MedicationRequest`（内服・外用）、`JP_MedicationRequest_Injection`（注射） | identifier にRP番号（`.../mhlw/IdSystem/Medication-RPGroupNumber`）とRP内の順番（`.../MedicationAdministrationIndex`）、status、intent、medication[x]、subject、authoredOn | 医薬品は一般名処方マスタ、HOT7/9/13、YJコードの値セット（preferred）。用法は JAMI 用法コード、単位は MERIT-9。日数は UCUM の `d` で固定 |
| ServiceRequest | `JP_ServiceRequest_Common` | status、intent、subject | 独自の束縛なし |
| DiagnosticReport | `JP_DiagnosticReport_Common` ほか5種（検体検査、放射線、内視鏡、微生物、歯科） | status、code | code は `JP_DocumentCodes_DiagnosticReport_VS`。検体検査の報告は category を LOINC `LP29693-6` で固定 |
| DocumentReference | `JP_DocumentReference`（**「暫定プロファイル」**） | status、content、content.attachment | 独自の束縛なし |

補足：

- Must Support（受け手が扱えなければならない要素）の指定は、上の11プロファイル中、`JP_Condition_Diagnosis` の code など3か所しかない（同パッケージで確認）。JP Core は「土台」で、実際に何を必須にするかは JP-CLINS のような用途別の仕様が決める作りになっている。
- 値セットの中身は用語集パッケージ側にある。例えば `JP_MedicationCode_VS` は一般名処方マスタ・HOT7・HOT9・HOT13・YJコードの全体を含む（[用語集 2.2611.0][term-2611] の tgz で確認）。

### 2.3 用語集パッケージ（jpfhir-terminology）

- 最新は 2.2611.0（2026-11-23 提供開始）。2.2608.0〜2.2611.0 は「CLINS 1.13.0 以降用」。版番号は「2.年月.連番」で、毎月のマスタ更新に合わせて上がる（[用語集の版一覧][term-index]）。
- 2.2611.0 の表題は「for CLINS and JP-Core1.2.x」。パッケージ名は `jpfhir-terminology`、配布ファイルは `jpfhir-terminology.r4-2.2611.0.tgz`（[同][term-2611]）。
- 主なコード体系と件数（tgz の中身で確認）：

| コード体系 | 件数 | 版 | 著作権表示 |
| --- | --- | --- | --- |
| MEDIS 病名交換用コード | 27,209 | 5.18.0 | MEDIS-DC、厚生労働省、日本医療情報学会 |
| レセプト電算処理用傷病名 | 27,684 | 5.18.0 | 記載なし |
| ICD-10 2013 | 14,877 | 1.1.1 | WHO、厚生労働省 |
| JLAC10 17桁 | 8,108 | 2023.6.0 | MEDIS-DC、日本臨床検査医学会ほか |
| YJコード | 25,642 | 2026.11.15 | 株式会社医薬情報研究所（All Rights Reserved） |
| HOT13 / HOT9 / HOT7 | 62,210 / 33,533 / 10,069 | ― | ― |
| JAMI 用法コード | 178,214 | ― | ― |
| 電子処方箋用法コード | 3,174 | 2025.7.1 | 厚生労働省・日本医療情報学会 |
| 一般名処方マスタ | 1,230 | 2026.6.12 | 厚生労働省 |

- 利用条件として、サイトには「必ず公式コード表を利用することとし、本サイトからダウンロードしたコード表データは使用しないこと」「原典のコード表のCopyrightが記載されている場合には、そのコード表の利用は原典管理者のCopyrightに従うこと」とある（[同][term-2611]）。つまり、このパッケージは検証用で、業務で使うマスタは各提供元から入手する前提である。

## 3. 電子カルテ情報共有サービスの仕様と JP Core の関係

### 3.1 サービスの範囲と時期

- 厚生労働省の概要では、共有対象は「3文書6情報」。3文書は診療情報提供書・退院時サマリー・健康診断結果報告書、6情報は傷病名・感染症・薬剤アレルギー等・その他アレルギー等・検査・処方（[厚労省の資料検索結果][mhlw-gaiyou]）。
- 2026年6月30日に「システムベンダ向け技術解説書 v2.1.0」が公開された（[厚労省 電子カルテ情報共有サービス][mhlw-top]、[システムベンダ向けページ][mhlw-vendor]）。
- 技術解説書 v2.1.0 は「令和8年9月末に予定されている本サービスのリリースに基づいて」書かれ、「モデル事業における検証用の実装内容であり、全国での運用開始にあたっての内容が確定した技術解説書は別途公開予定です。検証結果を基に作成された技術解説書が公開されるまでは、実装・導入は控えてください」とある（[技術解説書 v2.1.0][mhlw-tech] 1.2節）。
- 全国での運用開始は「令和8年度冬頃」を目指すとする資料がある。確定した開始日は見つからなかった【要確認】（検索結果で見た厚労省資料。一次資料での日付確認はできていない）。

### 3.2 どの仕様で定められているか

技術解説書 v2.1.0 が対象とする仕様の版（同 1.2〜1.3節）：

| 対象 | 仕様 | 版 |
| --- | --- | --- |
| 診療情報提供書、退院時サマリー、5情報、患者サマリー | JP-CLINS（電子カルテ情報共有サービス 2文書・5情報＋患者サマリー FHIR 実装ガイド） | 1.13.0（2026-08-31） |
| 健康診断結果報告書 | 健診結果報告 FHIR 記述仕様・実装ガイド（HS037） | 1.7.0（2026-02-16） |

- 診療情報提供書（HS038）と退院時サマリー（HS039）の実装ガイドは JP-CLINS に統合された（[FHIR IG ポータル][ig-portal]）。
- JP-CLINS は「3文書6情報のうち健診結果報告書を除く2文書5情報」を対象とする。6情報が5情報になっているのは、感染症を検査と同じ Observation で送り、検査項目コードで区別するため（[JP-CLINS 概要][clins-ig]、[5情報送信仕様][clins-core6]）。
- 処方は単独では送らず、2文書の中にだけ入る。注射・点滴は対象外（[5情報送信仕様][clins-core6]）。

### 3.3 情報と FHIR リソースの対応

[5情報送信仕様][clins-core6] と [JP-CLINS 1.13.0 パッケージ][clins-pkg] による。

| 情報 | リソース・プロファイル | 主な追加の必須要素（JP Core に比べて） |
| --- | --- | --- |
| 傷病名 | Condition（`JP_Condition_eCS`） | 病名管理番号（MEDIS）の coding が必須（system・code・display すべて）。識別子、verificationStatus、category も必須 |
| 薬剤アレルギー等／その他アレルギー等 | AllergyIntolerance（`JP_AllergyIntolerance_eCS`）。category で区別 | code は J-FAGY アレルゲンコード等の値セット（required） |
| 検査・感染症 | Observation（`JP_Observation_LabResult_eCS`） | 主要検査54枠のJLAC10 / JLAC11コード（HbA1c、空腹時血糖、LDL-C、eGFR関連のクレアチニンなどを含む）、院内コード・未標準化コードの枠。specimen、effective[x] 必須 |
| 処方（文書内のみ） | MedicationRequest（`JP_MedicationRequest_eCS`） | 識別子3つ以上、dosageInstruction 必須。**status は completed、intent は order に固定**。医薬品は YJ・一般名処方・未コード化の枠 |
| 患者 | Patient（`JP_Patient_eCS`） | 氏名（名を含む）、生年月日、住所が必須。被保険者個人識別子の規則あり |

送り方の決まり：

- 5情報は Bundle（type = collection、`JP_Bundle_CLINS`）で送る。entry は患者1件と、アレルギー・病名・処方・検査に限られる（スライスが closed）。受診・医療者・依頼・検体は contained で埋め込み、Patient 以外への相互参照は許されない。1つの Bundle に複数種類の臨床情報を混ぜられない（[技術解説書][mhlw-tech] 5章冒頭の「基本的な考え方」、パッケージで確認）。
- 文書（紹介状・退院時サマリー）と健診結果は Bundle（type = document）で、Composition を起点にする（同）。
- 長期保存（LTS）、未告知病名（UNINFORMED）、提供しない（UNDELIVERED）のフラグを meta.tag で付ける（[5情報送信仕様][clins-core6]）。

標準マスタ（技術解説書 4.2節 表6）：傷病名は標準病名履歴マスタ（病名管理番号）と修飾語マスタ、薬剤アレルギーは YCM＋YJ コード、その他アレルギーは J-FAGY、感染症・検査は共有項目JLACコードマスタ（JLAC10／JLAC11）、健診は健診項目マスタ、文書内の処方は YJ コードと電子処方箋用法コード、宛先は医療機関等マスタ。

### 3.4 JP Core との関係（設計上の要点）

- JP-CLINS 1.13.0 は **JP Core 1.1.2-clins** と用語集 2.x に依存する（CLINS パッケージ内の ImplementationGuide の dependsOn）。FHIR IG ポータルも「CLINSのValidationにはCLINS IGに記載の専用バージョンVer.1.1.2-clinsを使ってください」としている（[FHIR IG ポータル][ig-portal]）。
- JP Core 1.1.2-clins と 1.2.0 は、プロファイルの正規URLが同じ（例：`http://jpfhir.jp/fhir/core/StructureDefinition/JP_Patient`）で、version 欄も空（両パッケージで確認）。**1つの検証環境に両方を読み込むと区別できない**。用途ごとに検証環境を分ける必要がある。
- 国の仕様の改訂対象は JP-CLINS と健診の仕様に限られ、FHIR R4 本体と JP Core は「原則として本サービスの改訂対象とはしません」（[技術解説書][mhlw-tech] 9章）。全国運用の開始以降は、後方互換性を原則として保つ方針（同 9.3節）。
- JP-CLINS 実装ガイドの著作権表示は「（一社）日本医療情報学会. CC BY-ND 4.0（表示-改変禁止）」（CLINS パッケージの ImplementationGuide）。

## 4. Firely .NET SDK

### 4.1 使うパッケージ

| 役割 | NuGet パッケージ | 最新版（2026-12-01） | 対象 | ライセンス |
| --- | --- | --- | --- | --- |
| FHIR R4 のモデル・JSON/XML変換・クライアント | `Hl7.Fhir.R4`（依存：`Hl7.Fhir.Conformance`、`Hl7.Fhir.Base`） | 6.9.0（2026-11-18） | net10.0 / net8.0 / netstandard2.1 | BSD-3-Clause |
| プロファイル検証 | `Firely.Fhir.Validation.R4`（依存：`Firely.Fhir.Validation`、`.Compilation`） | 3.7.0（2026-11-23） | 同上 | BSD 3条項（パッケージ同梱の LICENSE） |
| FHIR パッケージ（tgz）の読み込み | `Firely.Fhir.Packages` | 6.3.0（2026-11-25） | 同上 | BSD 3条項（同梱の LICENSE） |
| R4 本体の定義（任意。パッケージで代替可） | `Hl7.Fhir.Specification.Data.R4` | 6.9.0 | 同上 | BSD-3-Clause |

出典：各 nuspec と nupkg 内の LICENSE（[Hl7.Fhir.R4][nuget-r4]、[Firely.Fhir.Validation.R4][nuget-val]、[Firely.Fhir.Packages][nuget-pkg]、[Hl7.Fhir.Specification.Data.R4][nuget-specdata]）、GitHub のリリース（[SDK][gh-sdk-rel]、[検証器][gh-val-rel]、[Packages][gh-pkg-rel]）。

連鎖して入る部品のライセンス：Fhir.Metrics（BSD-3-Clause）、Newtonsoft.Json・SharpZipLib・MessagePack.Annotations・SemanticVersioning（MIT）。いずれも nuspec または同梱 LICENSE で確認。

### 4.2 ライセンス（利用形態ごと）

SDK・検証器のリポジトリの LICENSE は同じ文面の BSD 3条項ライセンスで、条件は「ソースの再配布では著作権表示・条件・免責を残す」「バイナリの再配布では文書等に同じ表示を載せる」「Firely や貢献者の名前を、許可なく派生製品の推奨・宣伝に使わない」の3つ（[SDK の LICENSE][gh-sdk-license]、[検証器の LICENSE][gh-val-license]）。GitHub の自動判定は「NOASSERTION」になっているが、本文は BSD 3条項である。

| 利用形態 | 判断 | 必要なこと |
| --- | --- | --- |
| 本プロジェクトの OSS 公開 | 問題なし（BSD 3条項は寛容型で、どの OSS ライセンスとも組み合わせられる） | NuGet で参照するだけならソースは同梱しない。第三者ライセンスの一覧を置く |
| 自院での利用 | 問題なし | なし |
| 他の法人への提供（コンテナ配布、運用受託を含む） | 問題なし（有償でも可） | コンテナ等のバイナリを配る場合、著作権表示とライセンス文を同梱する。Firely の名前を推奨の意味で使わない |

この判断は条文を読んだうえでの推定で、法的な確認は受けていない。SBOM（依存一覧）の生成とライセンス表示の同梱は、構想の「依存一覧、SBOM…を再現できる」と合わせて仕組みにするのがよい（推定）。

### 4.3 .NET 10 への対応

- v6.6.0（2026-10-02）のリリースノートに「This release adds `net10.0` to the frameworks the SDK targets, next to `net8.0` and `netstandard2.1`」とある（[v6.6.0][gh-sdk-660]）。v6.9.0、検証器 3.7.0、Packages 6.3.0 の nuspec にも net10.0 がある。
- 手元（.NET SDK 10.0.404）で、上の3パッケージを参照する net10.0 のコンソールアプリが、警告なしでビルド・実行できた（4.5節）。
- 6.0 で netstandard2.0 は対象外になった（Firely のドキュメントの記述。検索結果で確認し、一次資料の本文は未確認【要確認】）。

### 4.4 保守状況

- SDK は 6.0.0（2025-10-14）以降、6.9.0（2026-11-18）まで2026年に11回リリースされた。2026-09-01 以降のコミットは100件を超える（GitHub API で確認）。検証器・Packages も毎月前後でリリースされている（[SDK][gh-sdk-rel]、[検証器][gh-val-rel]、[Packages][gh-pkg-rel]）。
- 3つのリポジトリとも公開・未アーカイブ。最終更新は2026年11月下旬。
- 版ごとのサポート期間を定めた方針は見つからなかった【要確認】。メジャー版の更新では互換性のない変更が入る（同上の検索結果。一次資料未確認）。
- 検証器の README には「`Validator` とその解決器（キャッシュを含む）はスレッドセーフではない」とある（[検証器 README][gh-val]）。サーバーで並行に使う場合はインスタンスを分ける必要がある。

### 4.5 JP Core / JP-CLINS での検証を手元で試した結果

方法：作業用フォルダ（リポジトリの外）に net10.0 のコンソールアプリを作り、`Hl7.Fhir.R4` 6.9.0、`Firely.Fhir.Validation.R4` 3.7.0、`Firely.Fhir.Packages` 6.3.0 を使った。`FhirPackageSource` にローカルの tgz（`hl7.fhir.r4.core` 4.0.1、JP Core、用語集 2.2611.0、必要なら JP-CLINS 1.13.0）を渡し、`LocalTerminologyService` と `Validator` で、各データの meta.profile に対して検証した。`FhirPackageSource` はローカルのファイルを直接受け取れる（[FhirPackageSource.cs][gh-pkgsource]）。架空の例示データだけを使った。

| 試したこと | 結果 |
| --- | --- |
| JP Core 1.2.0 の例示データ47件（Patient、Practitioner、Encounter、Condition、Observation、MedicationRequest、DiagnosticReport、AllergyIntolerance） | 全件エラー0件 |
| 例示データをわざと壊したもの（患者IDなし、RP番号なし、検体なし） | すべてエラーとして検出（「Missing required member: 'identifier'」など） |
| 病名コードを存在しない値に変えたもの（展開上限が既定の500件） | **エラーにならず警告だけ**。理由は「全コード体系の取り込みが展開上限を超える」 |
| 同じデータで展開上限を200,000件に上げた場合 | 「値セットに存在しない」というエラーとして検出。正しい例示データは警告もなし |
| JP-CLINS 1.13.0 ＋ JP Core 1.1.2-clins で、公式サイトの例示データ8件 | アレルギー1件は通過。**検査結果プロファイル `JP_Observation_LabResult_eCS` は検証器がプロファイルを組み立てられずエラー**。紹介状の Bundle では検証器内部で `InvalidOperationException` が起きて止まった。ほかに、ナラティブ（表示用HTML）の blockquote 内の a 要素がエラー、THO の新しいコード（condition-clinical の unknown）がR4本体の値セットにないとしてエラー |

補足：

- 値セット展開の上限は既定で500件（`ValueSetExpanderSettings.DefaultMaxExpansionSize = 500`、[ValueSetExpanderSettings.cs][gh-expander]）。国内マスタは数千〜十数万件あるので、上限を上げるか外部の用語サーバーを使う必要がある。上限を上げると最初の検証に数秒かかった（例：病名で約3.5秒、以後はキャッシュで数ミリ秒〜1秒程度）。
- 検査結果プロファイルが読めなかった理由は、`Observation.code.coding` のスライスの判別条件が system と display の値なのに、`jlac10LaboCode` スライスの display に固定値も束縛もないこと（検証器のメッセージと CLINS パッケージの定義で確認）。FHIR の決まりに照らしてプロファイル側の不備か、検証器が厳しすぎるのかは判断していない【要確認】。
- JP-CLINS の公式の検証手順は、HL7 公式検証器 `validator_cli.jar` v6.1.8（Java 17 以上）に `jp-core.r4-1.1.2-clins.tgz`、最新の用語集、`jp-eCSCLINS.r4-1.13.0.tgz` を読み込ませる方法である（[JP-CLINS 検証ガイド][clins-validation]）。国は別に「記録条件仕様バリデータ」も提供している（[技術解説書][mhlw-tech] 1.3節 表1）が、中身は確認していない【要確認】。

## 5. 変換で情報が欠けうる箇所（候補）

ADR-0003 は「変換で情報が欠けることを許さない」としている。JP Core / JP-CLINS への変換で落ちる、または形を変えないと載らない候補を挙げる。いずれも「独自の公開形式での全量書き出し」で補う対象になる（推定）。

| 区分 | 業務データ側にあるもの | JP Core / JP-CLINS 側の状況 | 根拠 |
| --- | --- | --- | --- |
| 訂正・版の履歴 | 記録の各版、訂正理由、訂正者・日時 | JP Core 1.2.0 に Provenance（来歴）のプロファイルはない。JP-CLINS の Bundle は現時点の内容だけを送り、entry の種類も閉じている | 両パッケージの一覧、`JP_Bundle_CLINS` の定義 |
| 確定・承認・署名 | 確定状態、確定者、電子署名 | 状態は status だけ。署名・確定の記録はプロファイル化されていない | 同上 |
| 経過記録・SOAP の自由記載 | 診療録の本文 | 経過記録専用のプロファイルはない。DocumentReference は「暫定」で、必須は添付だけ | JP Core 1.2.0 |
| テンプレート入力（糖尿病の療養指導、フットチェック、問診など） | 項目ごとの構造化データ | 対応する国内プロファイルが見当たらない。Observation の共通プロファイルに載せるには項目コードの割り当てが要る | 推定 |
| 病名の業務属性 | 主病名、疑い、レセプト病名と臨床病名の区別、開始・転帰、未告知 | 疑いは verificationStatus、転帰は拡張、未告知は CLINS の meta.tag で表せる。レセプト用と臨床用の区別に当たる項目は見当たらない | `JP_Condition_Diagnosis`、[5情報送信仕様][clins-core6] |
| 処方の状態 | 中止・変更・保留とその理由 | **CLINS では status が completed、intent が order に固定**されており、中止等を送る形がない | `JP_MedicationRequest_eCS` |
| 院内独自のコード | 院内の薬剤・検査コード、未収載の用法 | CLINS には「院内コード」「未コード化」の枠があるが、標準コードとの対応表は送れない | `JP_Observation_LabResult_eCS`、`JP_MedicationRequest_eCS` |
| マスタの版 | 記録した時点のマスタの版 | coding.version は任意で、マスタは毎月更新される | 用語集の版の付け方 |
| 業務・事務の情報 | 受付、待ち、会計、レセコン連携の状態 | Encounter は status と class だけが必須。会計は FHIR 変換の対象外（ORCA 側） | JP Core 1.2.0 |
| 監査・アクセス記録 | 閲覧・操作の記録 | AuditEvent のプロファイルはない | JP Core 1.2.0 |
| 送る側の制約で落ちるもの | 1つの Bundle に複数種類の臨床情報、Patient 以外への参照 | CLINS では許されず、contained に埋め込む必要がある | [技術解説書][mhlw-tech] 5章 |

## 6. 本プロジェクトへの影響

1. **変換の目標を2本立てにする**（推定）。外部連携（電子カルテ情報共有サービス）は JP-CLINS 1.13.0＋JP Core 1.1.2-clins、一般的な出力（標準APIや外部AI向け）は JP Core 1.2.0。正規URLが同じなので、検証環境はプロファイルの系統ごとに分ける。
2. **Firely SDK は ADR-0001 の第一候補のまま採用してよい**（推定）。ライセンス、.NET 10 対応、保守状況に問題はない。ADR-0001 の「ライセンスと JP Core の検証範囲はM1で確認」は、この報告で確認済みにできる。
3. **検証は「Firely での日常検証」＋「公式検証器での適合確認」の二段にする**（推定）。JP Core の構造検査は Firely で足りるが、JP-CLINS は Firely で読めないプロファイルがある。CLINS 適合の試験には `validator_cli.jar`（Java）を CI の別ジョブで使うことになり、Java の実行環境が開発・CI に増える。本番の実行環境には入れない形にできる。
4. **値セット展開の上限を設定で上げる**。既定のままでは国内マスタのコード検査が素通りになり、誤ったコードを見逃す。これは試験で必ず確かめる項目にする。
5. **用語集パッケージ・CLINS パッケージはリポジトリに入れず、版を固定して取得する**（推定）。YJコードなどに第三者の著作権表示があり、CLINS は改変禁止の CC BY-ND 4.0 である。また用語集は「検証用」で、業務のマスタは提供元から入手する前提。
6. **電子カルテ情報共有サービスへの実装は、確定版の技術解説書が出るまで設計の参考にとどめる**。国が「実装・導入は控えて」と書いている。業務データモデルの側では、5節の項目（病名管理番号、JLAC、YJ／一般名処方コード、RP番号、長期保存・未告知フラグなど）を最初から持てるようにしておくと、後で変換しやすい（推定）。
7. 糖尿病内科で重要な HbA1c、血糖、脂質、クレアチニン、尿蛋白・尿糖は、CLINS の主要検査項目に含まれている（CLINS パッケージで確認）。院内の検査コードを JLAC10／JLAC11 に対応づける表が必要になる。

## 7. オーナーへの確認事項

1. **電子カルテ情報共有サービスへの接続を、試作の段階で目標に入れるか**。国の仕様はまだ検証用で、確定版の公開前の実装は控えるよう求められている。入れる場合も「仕様に沿ったデータを作って検証器を通す」までにとどめるのが妥当と考える。
2. **CI に Java（HL7 公式検証器）を追加してよいか**。JP-CLINS の適合確認に必要。本番の実行環境には入れない。
3. **国内マスタ（MEDIS 標準マスタ、YJコード、HOT、JLAC など）の入手と利用条件の確認**。業務で使う正式なマスタは提供元からの入手が前提で、YJコードの提供元（株式会社医薬情報研究所）は「All Rights Reserved」と表示している。利用登録や契約が要るかの確認は外部への問い合わせになる。
4. **JP-CLINS の検査結果プロファイルが Firely で読めない件、紹介状 Bundle で検証器が例外を出す件を、提供元（Firely、日本医療情報学会の作業班）に報告するか**。報告は外部への連絡に当たるため、判断をお願いしたい。

## 8. 未確認のまま残したこと

- 全国運用の開始日と、確定版の技術解説書の公開時期【要確認】。
- 国の「記録条件仕様バリデータ」の中身と入手方法【要確認】。
- 健診結果報告書（HS037）FHIR 記述仕様 1.7.0 の各プロファイルの必須要素。本報告では版と位置づけだけを確認した【要確認】。
- 患者サマリー（療養計画書）の扱い。JP-CLINS に含まれるが、技術解説書の別冊（患者サマリー編 v1.0.1）は読んでいない【要確認】。
- JP-CLINS の検査結果プロファイルが Firely で読めないのが、プロファイルの不備か検証器の厳しさか【要確認】。HL7 公式検証器で同じ例示データを通す試験はしていない。
- Firely SDK のサポート期間の方針【要確認】。
- MEDIS 標準マスタ、JLAC、HOT の利用条件の原文【要確認】。
- 構想の「国の外部インターフェース仕様」（オンライン資格確認等連携ソフトとの通信）の詳細は、この調査の範囲外。

## 9. 出典（確認日はすべて 2026-12-01）

JP Core・用語集・JP-CLINS（日本医療情報学会の研究会、jpfhir.jp）

- https://jpfhir.jp/fhir/core/ — JP Core 版一覧
- https://jpfhir.jp/fhir/core/1.2.0/guide-general.html — JP Core 1.2.0 概説
- https://jpfhir.jp/fhir/core/1.2.0/artifacts.html — JP Core 1.2.0 成果物一覧
- https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz — JP Core 1.2.0 スナップショットパッケージ
- https://jpfhir.jp/fhir/core/1.1.2-clins/jp-core.r4-1.1.2-clins-snap.tgz — JP Core 1.1.2-clins パッケージ
- https://jpfhir.jp/fhir/core/terminology/igv2/ — 用語集の版一覧
- https://jpfhir.jp/fhir/core/terminology/igv-2.2611.0/ — 用語集 2.2611.0（パッケージ https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz ）
- https://jpfhir.jp/fhir/clins/ — JP-CLINS トップ
- https://jpfhir.jp/fhir/clins/igv1/ — JP-CLINS 1.13.0
- https://jpfhir.jp/fhir/clins/igv1/core6spec.html — 5情報送信仕様
- https://jpfhir.jp/fhir/clins/igv1/validationGuide.html — 検証ガイド
- https://jpfhir.jp/fhir/clins/igv1/artifacts.html — JP-CLINS 成果物・例示データ一覧（例示データは同じ場所の `.json`）
- https://jpfhir.jp/fhir/clins/pkghistory/jp-eCSCLINS.r4-1.13.0-snap.tgz — JP-CLINS 1.13.0 パッケージ
- https://std.jpfhir.jp/ — FHIR IG ポータル

厚生労働省

- https://www.mhlw.go.jp/stf/seisakunitsuite/bunya/kenkou_iryou/iryou/johoka/denkarukyouyuu.html — 電子カルテ情報共有サービス
- https://www.mhlw.go.jp/stf/seisakunitsuite/bunya/kenkou_iryou/iryou/johoka/denkaru_systemvendor.html — システムベンダ向けページ
- https://www.mhlw.go.jp/content/10800000/001716906.pdf — システムベンダ向け技術解説書 v2.1.0（令和8年6月）
- https://www.mhlw.go.jp/content/10800000/001457777.pdf — 電子カルテ情報共有サービス 概要案内（3文書6情報の内訳は検索結果の抜粋で確認）

パッケージ登録所

- https://packages.fhir.org/jp-core.r4
- https://packages.simplifier.net/jp-core.r4

Firely .NET SDK

- https://github.com/FirelyTeam/firely-net-sdk/blob/develop/LICENSE
- https://github.com/FirelyTeam/firely-net-sdk/releases
- https://github.com/FirelyTeam/firely-net-sdk/releases/tag/v6.6.0
- https://github.com/FirelyTeam/firely-validator-api
- https://github.com/FirelyTeam/firely-validator-api/blob/develop/LICENSE
- https://github.com/FirelyTeam/firely-validator-api/releases
- https://github.com/FirelyTeam/Firely.Fhir.Packages/releases
- https://github.com/FirelyTeam/Firely.Fhir.Packages/blob/develop/Firely.Fhir.Packages/Source/FhirPackageSource.cs
- https://github.com/FirelyTeam/firely-net-sdk/blob/develop/src/Hl7.Fhir.Base/Specification/Terminology/ValueSetExpanderSettings.cs
- https://www.nuget.org/packages/Hl7.Fhir.R4/6.9.0
- https://www.nuget.org/packages/Firely.Fhir.Validation.R4/3.7.0
- https://www.nuget.org/packages/Firely.Fhir.Packages/6.3.0
- https://www.nuget.org/packages/Hl7.Fhir.Specification.Data.R4/6.9.0
- https://docs.fire.ly/projects/Firely-NET-SDK/en/latest/validation/profile-validation.html — Firely の検証の説明

二次資料（手がかりとしてだけ使ったもの）

- 全国運用の時期（令和8年度冬頃）と Firely SDK 6.0 の netstandard2.0 廃止は、ウェブ検索結果の要約で見たもので、一次資料の本文では確かめていない。

[jpcore-top]: https://jpfhir.jp/fhir/core/
[jpcore-general]: https://jpfhir.jp/fhir/core/1.2.0/guide-general.html
[jpcore-pkg]: https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz
[term-index]: https://jpfhir.jp/fhir/core/terminology/igv2/
[term-2611]: https://jpfhir.jp/fhir/core/terminology/igv-2.2611.0/
[clins-ig]: https://jpfhir.jp/fhir/clins/igv1/
[clins-core6]: https://jpfhir.jp/fhir/clins/igv1/core6spec.html
[clins-validation]: https://jpfhir.jp/fhir/clins/igv1/validationGuide.html
[clins-pkg]: https://jpfhir.jp/fhir/clins/pkghistory/jp-eCSCLINS.r4-1.13.0-snap.tgz
[ig-portal]: https://std.jpfhir.jp/
[mhlw-top]: https://www.mhlw.go.jp/stf/seisakunitsuite/bunya/kenkou_iryou/iryou/johoka/denkarukyouyuu.html
[mhlw-vendor]: https://www.mhlw.go.jp/stf/seisakunitsuite/bunya/kenkou_iryou/iryou/johoka/denkaru_systemvendor.html
[mhlw-tech]: https://www.mhlw.go.jp/content/10800000/001716906.pdf
[mhlw-gaiyou]: https://www.mhlw.go.jp/content/10800000/001457777.pdf
[reg-fhir]: https://packages.fhir.org/jp-core.r4
[reg-simplifier]: https://packages.simplifier.net/jp-core.r4
[gh-sdk-license]: https://github.com/FirelyTeam/firely-net-sdk/blob/develop/LICENSE
[gh-sdk-rel]: https://github.com/FirelyTeam/firely-net-sdk/releases
[gh-sdk-660]: https://github.com/FirelyTeam/firely-net-sdk/releases/tag/v6.6.0
[gh-val]: https://github.com/FirelyTeam/firely-validator-api
[gh-val-license]: https://github.com/FirelyTeam/firely-validator-api/blob/develop/LICENSE
[gh-val-rel]: https://github.com/FirelyTeam/firely-validator-api/releases
[gh-pkg-rel]: https://github.com/FirelyTeam/Firely.Fhir.Packages/releases
[gh-pkgsource]: https://github.com/FirelyTeam/Firely.Fhir.Packages/blob/develop/Firely.Fhir.Packages/Source/FhirPackageSource.cs
[gh-expander]: https://github.com/FirelyTeam/firely-net-sdk/blob/develop/src/Hl7.Fhir.Base/Specification/Terminology/ValueSetExpanderSettings.cs
[nuget-r4]: https://www.nuget.org/packages/Hl7.Fhir.R4/6.9.0
[nuget-val]: https://www.nuget.org/packages/Firely.Fhir.Validation.R4/3.7.0
[nuget-pkg]: https://www.nuget.org/packages/Firely.Fhir.Packages/6.3.0
[nuget-specdata]: https://www.nuget.org/packages/Hl7.Fhir.Specification.Data.R4/6.9.0
