# FHIR / JP Core の往復変換（患者・確定した記録）と製品の検証の試験（構造・データ・変換）

- チケット：#307（この設計メモは実装のための設計。チケットは閉じない）
- 状態：v0.4（2026-12-10。#307 の実装の2つ目の PR で、実装で分かったことを書き入れた）
- リスク区分：A（書き出しと取り込みの変換で、落ちる項目が患者の取り違えや記録の欠けにつながりうるため）
- 関連するADR：ADR-0001（技術構成。Firely SDK）、ADR-0002（モジュールの境界）、ADR-0003（業務データモデルが正本、FHIR は境界で変換）、ADR-0004（単一のコード）、ADR-0012（監査）、ADR-0016（共通部品）、ADR-0022（患者の識別子と基本情報の版）、ADR-0024（確定した版）、ADR-0028（独自の公開形式の全量書き出し）、ADR-0029（氏名の分け目）、ADR-0033・0034（`Zero.Modules.FhirApi` と、FhirApi だけが使う公開の読みの口）、ADR-0037（記録の取消）。この設計で **ADR-0040**（往復変換の置き場所、検証器を試験だけの依存にすること、正規URLの1か所の定数、独自の拡張・コード体系を2つに限ること、記録の版と取消の FHIR での表し方）を足す
- 材料：実験 E1 の報告（`docs/research/e1-fhir-jpcore-roundtrip.md`。とくに 2.2・2.3・2.5・3・6節）、`docs/research/jp-core-and-firely-sdk.md`（4.1・4.2・4.5節）、`docs/research/e2-population-management-fhir.md`（5節の5）、`docs/specs/fhir-read-api.md`（6.1・6.4・13・14節）、`docs/specs/patients.md`（4.3〜4.7節）、`docs/specs/patient-name-parts.md`、`docs/specs/record-corrections.md`、`docs/specs/tenant-export.md`（3.1・6.1節）、`docs/status/decisions.md` の 2026-12-05（#271）の行 E1-1・E1-4・E1-5・E1-6・E2-5

## 1. 目的と利用場面

ZERO 本体の患者（基本情報の版と同一人物の疑いの印を含む）と確定した記録（`records.record_version`。訂正の版と取消を含む）を、FHIR R4 / JP Core 1.2.0 の形に書き出し、書き出したものを読み直して ZERO の形に戻し、元と項目ごとに比べられるようにする。実験 E1 で仮の型でやったことを、製品の型・製品のコード・製品の試験でやり直す（E1 の報告 6節の1・4）。

| 誰・何が | いつ | 何をする |
| --- | --- | --- |
| 運用者（医療機関の書き出しと同じ人） | 他のシステムへ移る・他のシステムで読ませる準備のとき。M4 の可搬性の演習 | 起動の引数 `--export-fhir` で、1つの医療機関の全患者を、患者ごとの FHIR の Bundle に書き出す（6節） |
| 製品の試験（CI） | 毎回 | 架空の患者・記録を製品の API で作り、書き出し → 検証器で検証 → 読み直し → 元と比べる。落ちる項目が 5.4 の表どおりであることを確かめる |
| 後のチケット（#73 の JP-CLINS） | JP-CLINS の Bundle を作るとき | この設計の患者の変換を JP-CLINS の形（氏名の空白を半角、姓・名が必須）で呼ぶ（5.5） |

**この設計でしないこと**

- FHIR から ZERO の DB への取り込み（他のシステムからの移行）。読み直しは「ZERO の形（メモリの上の値）に戻して比べる」までで、DB に書かない。DB への取り込みは独自の公開形式（ADR-0028）が受け持ち、FHIR からの移行は承継の移行の検証（M4 の別の項目）で決める（11節）。
- HTTP で FHIR を書き出す口。本体の FHIR の HTTP の口は M6 まで開けない（ADR-0033）。
- 受付（Encounter）・職員（Practitioner）の中身の書き出し。記録からは ID の参照だけを出す（5.3）。
- JP-CLINS の文書（Bundle・Composition）の形と、保険の識別子（JP-CLINS の R1012）。#73 と保険の記録（#90）が受け持つ。

## 2. 関連する要求と、この設計で満たす場所

| 出どころ（#307 の受入条件） | 内容（要約） | 満たす場所 | 確かめ方（9節） |
| --- | --- | --- | --- |
| 範囲と形の1、E1 6節の1 | 患者は JP_Patient＋版ごとの Patient＋Provenance | 5.1・5.2 | T-P1〜T-P4 |
| 範囲と形の2、ADR-0003 | 独自の拡張とコード体系は2つ（版の種類、同一人物の疑いの印）に限り、定義をリポジトリに置いて公開できる形にする。ZERO の中だけの項目は拡張にせず全量書き出しで受け持つ | 4.3・5.4 | T-D1〜T-D3、T-C1 |
| 範囲と形の3、E2 5節の5 | 正規URL（拡張・コード体系・識別子の名前空間。作業の種類のコードと名前空間を含む）を1か所にまとめる。`.invalid` のまま公開しない | 4.2 | T-U1〜T-U3 |
| 範囲と形の4、E1 6節の4 | `records.record_version` を JP_DocumentReference に書き出し、取り込み直して元と比べる | 5.3 | T-R1〜T-R5 |
| 範囲と形の5、E1 6節の6、ADR-0029 | 郵便番号を「3桁-4桁」、JP-CLINS 向けは氏名の空白を半角 | 5.1・5.5 | T-P5・T-P6、T-L1・T-L2 |
| 範囲と形の6、E1 6節の5の(2) | `contentType` は変換で決めた `text/plain;charset=UTF-8` だけにする | 5.3 | T-R3、T-V3 |
| 検証の試験の1、E1 2.5節 | 製品の検証の試験に対照を入れる：(1) 拡張の定義の読み込み、(2) 値セットの展開の上限、(3) 用語集の読み込み | 7節 | T-V1〜T-V4 |
| 検証の試験の2 | 往復の試験を架空の患者で、一致する項目・落ちる項目を項目ごとに確かめる | 5.4・9.1 | T-C1・T-C2、T-S1 |

## 3. 比べた案と選んだ理由

### 3.1 変換をどこに置くか

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A | Patients・Records がそれぞれ自分の FHIR を作る | FHIR の版・正規URL・JP Core の約束が業務のモジュールに散る。ADR-0033 が読みの口で採らなかった理由と同じ |
| **B（選ぶ）** | `Zero.Modules.FhirApi` に往復変換を足す。Patients・Records は「FhirApi だけが使う公開の読みの口」でデータを渡す | ADR-0033 が「#307 の往復変換もこの部品に足す」と決めている。ADR-0034 と同じ形で、まとめて読む口を FhirApi に限れる |
| C | 新しいモジュール（`Zero.Modules.FhirInterchange`）を作る | 正規URL・Patient の組み立て・検証の試験の土台を FhirApi と二重に持つ。分ける利点（権限の隔離）は、どちらも同じプロセス・同じ DB の利用者で動くので得られない |

B を採る。ただし、読みの口（`IFhirReadPort` の実装。今の版の識別情報だけを出す）と往復変換（全部の版・住所・電話・印を出す）は、FhirApi の中で名前空間とクラスを分け、互いの変換を呼ばない（`fhir-read-api.md` 14節の申し送りのとおり）。読みの口が誤って住所や版の一覧を出す道を作らないため。

この分離は、モジュールの分け方では守れない（同じアセンブリ・同じ DI の容器にあるので、`IFhirReadPort` の実装のコンストラクタに `IFhirInterchangePatientReads` を足せばそのまま動く。ADR-0002）。往復変換の読みの口は「操作の権限と閲覧の記録を確かめない口」（4.4）で、医療機関の全患者の住所・電話・全部の版・印を順に読めるので、診療支援層（`IFhirReadPort` を使う側。AI に近い）から届くと vision の終了条件「AIから全患者情報…ができない」を崩す。そこで、二重に守る（4.1）。(1) 往復変換の読みの口を、サーバー（診療支援層が動くプロセス）の DI の容器に**登録しない**。`--export-fhir` の手順が自分だけの容器を組み立てて登録する（医療機関の書き出し `TenantPortabilityCommands` と同じ形）。サーバーの中では、どのコードが容器に求めても取り出せない。(2) FhirApi の中で、名前空間を単位に、**メソッドの本体の中の参照まで**見る構造の試験で、この口と往復変換の型に届く道を固定する（T-U3 の (c)・(d)）。今の `FhirReadService` は、コンストラクタで `IServiceScopeFactory` を受け取り、本体で `GetRequiredService<…>()` で口を取り出す作りなので（`FhirReadService.cs` 28行・246行・266行など）、型の外形（コンストラクタ・フィールド・引数）だけを見る試験ではこの道を塞げない。

### 3.2 Firely .NET SDK を製品の依存に入れるか

`Hl7.Fhir.R4`（FHIR のモデルと JSON の読み書き）は、#273・#308 で製品の依存に入っている（6.9.0、BSD 3条項）。決めるのは検証器（`Firely.Fhir.Validation.R4`）と FHIR パッケージの読み込み（`Firely.Fhir.Packages`）である。

| 案 | 内容 | 評価 |
| --- | --- | --- |
| a | 検証器を製品に入れ、書き出しのたびに検証する | 検証には FHIR 本体・JP Core・JP の用語集のパッケージ（tgz）が要る。JP Core の実装ガイドにはライセンスの表記がなく（`jp-core-and-firely-sdk.md` 2.1）、用語集には第三者の著作権表示がある（E1 の `fetch-packages.sh` の注記）ので、コンテナに同梱して配ってよいかを確かめていない。値セットの展開の上限を上げると初回の検証に数秒かかる。しかも E1 の対照のとおり、検証器の「誤り0件」は正しさを意味しない（`contentType` の `json` が通る）ので、実行時の検証を守りにはできない |
| **b（選ぶ）** | 検証器とパッケージの読み込みは**試験の部品（`tests/`）だけ**の依存にする。製品は `Hl7.Fhir.R4` だけを使い、正しさは変換の側の決まった値と、厳しい読み直し（8節）で守る | 配る物に JP のパッケージを入れない。検証器のライセンス（BSD 3条項）は試験の部品なので配布物の条件にも関わらない。検証で見つかる誤りは CI で止まる |
| c | 検証は外の公式検証器（`validator_cli.jar`、Java）で、実装の後に人が回す | Java の実行環境が要り、CI の関門にならない。対照（7節）を試験として残せない |

b を採る。製品の部品が検証器を参照しないことを構造の試験で固定する（T-U3）。パッケージはリポジトリにもコンテナにも入れず、試験の前に SHA-256 を照合して取得する（7.1）。

### 3.3 正規URLを「1か所の設定」にどう持つか

| 案 | 内容 | 評価 |
| --- | --- | --- |
| **ア（選ぶ）** | Kernel の1つの定数 `ZeroFhirCanonical.Base` を正本にし、名前空間・コード体系・拡張の URL はすべてそこから組み立てる。拡張・コード体系の定義ファイル（JSON）は `{canonicalBase}` の置き場所の印で書き、読み込むときに置き換える | 製品の名前が決まったら1行を直すだけで、定義ファイルも書き出しも追従する。正規URLは製品の版ごとに1つで、医療機関や環境で変わってはならない（変わると、同じ ZERO の書き出しが別のコード体系に見える。ADR-0004 の単一のコード） |
| イ | 医療機関の設定・appsettings で持つ | 環境ごとに違う値にできてしまい、上の理由で害のほうが大きい。公開する定義の URL とも食い違いうる |
| ウ | 今の `ZeroFhirNamespaces`・`CareSupportCodeSystems` の定数をそれぞれ直す | 置き換えが3か所以上になり、受入条件に合わない |

ア を採る。今の `ZeroFhirNamespaces` と `CareSupportCodeSystems` の定数は、値（パスの形）を変えずに `ZeroFhirCanonical.Base` から組み立てる形に直す（4.2）。

### 3.4 患者番号の識別子の system

`fhir-read-api.md` 6.4 は、JP Core が勧める OID の形（`urn:oid:1.2.392.100495.20.3.51.1` に保険医療機関コード10桁を続けたもの。E1 で使った）にする案を #307 に回した。ZERO には今、保険医療機関コードを持つ所がない（医療機関コードはログインの入口の符号で、保険医療機関コードではない）。

- 今は `ZeroFhirNamespaces.PatientNumber`（ZERO の名前空間）だけを出す。読みの口（#308）・診療支援層と同じ値で、患者を指す system が書き出しの種類で変わらない。
- 保険医療機関コードを医療機関の設定に持つとき（保険の記録 #90 か、レセコンの実接続）に、OID の形の identifier を**2つ目として足す**（ZERO の名前空間の identifier は残す）。読み直しは ZERO の名前空間の値を正とし、2つ目があれば同じ番号かを確かめる。これは 11節の未決に置く。

### 3.5 記録の版と取消をどう表すか

| 案 | 内容 | 評価 |
| --- | --- | --- |
| **甲（選ぶ）** | 確定した版ごとに DocumentReference を1件（`id`＝記録ID、`meta.versionId`＝版の番号）。訂正の版は `relatesTo`（`replaces`）で一つ前の版を指す。版ごとに Provenance（作成は CREATE、訂正は UPDATE と理由）。取消は、その記録のすべての版の `status` を `entered-in-error` にし、取消の Provenance（NULLIFY、理由、取消した職員と日時）を足す | 患者の版と同じ形（同じ fullUrl で版が違う）で、E1 の B段で検証器が通した形。訂正・取消の理由と誰がいつは Provenance の標準の項目に載り、独自のコードが要らない |
| 乙 | 最新の版だけを書き出す | 訂正の前の中身と理由が FHIR から消える。訂正の履歴（REQ-321）を他のシステムで辿れない |
| 丙 | 取消した記録は書き出さない | 他のシステムに先に渡った版を取り消したことが伝わらない。取消した事実は渡すべき情報 |

取消した記録の**本文**を出すかは、甲の中で次の2つを比べた。

| 案 | 内容 | 評価 |
| --- | --- | --- |
| 甲1 | 取消した記録も、全版の S/O/A/P の本文を `entered-in-error` 付きで出す | 取消のよくある理由は「別の患者・受付に書いた」こと（ADR-0037、REQ-323）。患者Bの所見を誤って患者Aに書いて確定し取り消すと、Aの Bundle にBの本文が入って院外に出る。受け手が `status` を見なければBの所見をAの記録として読み（HZ-121 と同じ形が院外で起きる）、見たとしてもBの診療情報がAの書き出しで外に出る |
| **甲2（選ぶ）** | 取消した記録は、全版の DocumentReference（`entered-in-error`）・版ごとの Provenance・取消の Provenance を出すが、**添付に `data` を付けない**（`content` は 1..1 なので、title・contentType だけの添付を4つ残す） | 取り消した事実・取り消した版・理由・誰がいつは伝わる（丙の欠点がない）。別の患者の本文は出ない。取り消した記録の本文が要る場面（移行・復元）は、独自の公開形式の全量書き出し（ADR-0028）が受け持つ。受け手が先に受け取った本文は、受け手の側で `entered-in-error` によって無効になる |

甲2を採る。訂正の理由・取消の理由は職員が書く短い文で、出す（取消の理由は受け手が取消を理解するのに要る）。これらの自由な文に別の患者の情報が書かれうることは残る危険として10節に書く。

甲（本文は甲2）を採る。下書き（`record_draft`）は確定した記録でないので書き出さない。書き直し（ADR-0037 の4。別の患者の記録への写し）の結び付きは、別の患者の記録を指すことになるので FHIR には出さず、全量書き出しが受け持つ（5.4）。

### 3.6 書き出しの単位と入口

| 案 | 評価 |
| --- | --- |
| **患者ごとの Bundle（collection）を、運用者の手順 `--export-fhir` で医療機関の全患者について書く（選ぶ）** | E1 と同じ単位で、受け手が患者ごとに読める。運用者の手順は医療機関の書き出し（`--export-tenant`）と同じ守り（作業の単位、フォルダの権限、監査）を使える。HTTP の口を開けない（ADR-0033） |
| 医療機関の全部を1つの Bundle | 大きくなり、受け手が患者ごとに分けて読めない |
| 入口を作らず、変換を試験だけで呼ぶ | 受入条件は満たすが、実装の後に本物の DB で動かして確かめる道がなく、M4 の可搬性の演習にも使えない |

## 4. モジュールと責任

### 4.1 プロジェクトと参照の向き

| プロジェクト | 持つもの（この設計で足す・変える） | 参照してよいもの |
| --- | --- | --- |
| `src/Zero.Kernel` | `Fhir/ZeroFhirCanonical.cs`（正規URLの正本の定数 `Base` と、URL を組み立てる関数。4.2）。`ZeroFhirNamespaces` の各定数を `Base` から組み立てる形に直す（値は変えない） | なし（今のまま） |
| `src/Modules/Zero.Modules.Patients` | 公開の読みの口 `IFhirInterchangePatientReads`（4.4）と、それを登録する `AddPatientsFhirInterchange()`（`AddPatientsModule()` には入れない。4.4）。FhirApi の `Interchange` だけが使う | 今のまま |
| `src/Modules/Zero.Modules.Records` | 公開の読みの口 `IFhirInterchangeRecordReads`（4.4）と、それを登録する `AddRecordsFhirInterchange()`（`AddRecordsModule()` には入れない）。FhirApi の `Interchange` だけが使う | 今のまま |
| `src/Modules/Zero.Modules.FhirApi` | 名前空間 `Zero.Modules.FhirApi.Interchange`：書き出しの変換（5節）、厳しい読み直し（8節）、比べる処理（5.4）、独自の定義の読み込み（4.3）、運用者の手順の本体 `FhirExport`（6節。自分だけの DI の容器を組み立てる）。**表を持たない**（今のまま）。`AddFhirApiModule()` は往復変換の型を登録しない | 今のもの（Kernel・Audit・Tenancy・Access・Patients・Reception・Contracts.FhirRead、`Hl7.Fhir.R4`）に **Records を足す** |
| `src/CareSupport/Zero.CareSupport.Fhir` | `CareSupportCodeSystems` の3つの定数を `ZeroFhirCanonical` から組み立てる形に直す（値は変えない） | 今のまま（Kernel は ADR-0033 で参照済み） |
| `src/Zero.Api` | `OperatorCommands` に `--export-fhir` を足し、FhirApi の `FhirExport` を呼ぶ。`FhirExport` を呼んでよいのは `OperatorCommands` だけ（HTTP の口から書き出しを起動させない。ADR-0033。T-U3 の (f)）。`Program.cs`（サーバーの容器）は `Add*FhirInterchange()` を呼ばない | 今のまま（FhirApi は既に参照している。`Contracts.FhirRead` は参照しない：ADR-0033） |
| `tests/Zero.Api.Tests` | 検証器（`Firely.Fhir.Validation.R4`・`Firely.Fhir.Packages`）を使う製品の検証の試験（7節）と往復の試験（9節）。**検証器を参照してよいのは試験の部品だけ** | |

`ModuleStructureTests` に、FhirApi → Records の参照を足す。あわせて次を足す（T-U3）：

- 試験の部品を除くすべての `Zero.*` のアセンブリが `Firely.Fhir.Validation*`・`Firely.Fhir.Packages` を参照しない。
- `IFhirInterchangePatientReads`・`IFhirInterchangeRecordReads` を参照する部品が、定めたモジュール（Patients・Records）と FhirApi だけである（ADR-0034 の `IStandardApi*Reads` と同じ形）。
- FhirApi の中で、名前空間を単位に次を確かめる（3.1 の分離を試験で固定する。アセンブリの単位の参照だけでは、同じ FhirApi の `IFhirReadPort` の実装がこの口を使っても落ちないため）。型の一覧はリフレクションで FhirApi のアセンブリのすべての型（入れ子の型・コンパイラが作る型を含む。非同期のメソッドの状態機械とラムダの型は、元の型の入れ子なので元の型と同じ名前空間に数える）から取る。見るのは、**型の外形**（コンストラクタの引数・フィールド・プロパティ・メソッドの引数と戻り値・基底の型と実装する口）と、**メソッドの本体**（すべてのメソッド・コンストラクタ・静的コンストラクタの IL）の両方。本体は、標準の `MethodBody.GetILAsByteArray()` で命令を読み、型・メソッド・フィールドを指す命令（`call`・`callvirt`・`newobj`・`ldfld`・`stfld`・`ldsfld`・`ldtoken`・`ldftn`・`castclass`・`isinst`・`box` など。命令の表は `System.Reflection.Emit.OpCodes` から作る）の指す先を `Module.ResolveMember` で引き、その宣言の型・戻りと引数の型・フィールドの型・**総称メソッドの型引数**（`GetRequiredService<T>` の `T`、`typeof(T)`）を、総称型の引数の中まで辿る。依存部品は足さない。
  - (c) `IFhirInterchangePatientReads`・`IFhirInterchangeRecordReads`（と、その戻りの型）を外形か本体で参照する FhirApi の型は、名前空間 `Zero.Modules.FhirApi.Interchange`（とその下）の型だけである。
  - (d) `Interchange` の外の FhirApi の型（とくに `IFhirReadPort` の実装 `ZeroCareSupportReadPort` と `FhirReadService`）は、外形でも本体でも `Interchange` の型を参照しない。逆に、`Interchange` の型は `Interchange` の外の FhirApi の型（読みの口の変換）を参照しない（共通に使ってよいのは Kernel の `ZeroFhirCanonical`・`ZeroFhirNamespaces` だけ）。
  - (e) 対照：同じ走査で、`FhirReadService`（の非同期の状態機械）の本体に `GetRequiredService<IStandardApiPatientReads>()` が見つかること（今の main のコードにある参照。走査が本体を読めていない・総称メソッドの型引数を辿れていないと、(c)・(d) が何も見ずに通るため。E1 2.5 の「誤り0件は何も検査していないことがある」と同じ考え方）。
- `Zero.*` の製品の部品のすべて（試験の部品を除く）で、同じ本体の走査により次を確かめる。
  - (f) `AddPatientsFhirInterchange`・`AddRecordsFhirInterchange` を呼ぶ型は FhirApi の `Interchange` の型だけ（`Program.cs` などサーバーの組み立てで呼ばない）。`FhirExport` を参照する型は、FhirApi の `Interchange` の型と `Zero.Api` の `OperatorCommands`（とその入れ子の型）だけ（HTTP の口を足して全患者の書き出しを利用者の範囲の確かめなしに起動できる形にしない。ADR-0033）。
- サーバーの容器（試験の `WebApplicationFactory` が組み立てる、本番と同じ `Program.cs` の容器）で、`IServiceProviderIsService.IsService(typeof(IFhirInterchangePatientReads))`・`IsService(typeof(IFhirInterchangeRecordReads))` が false で、要求のスコープからの `GetService` が null である（T-U4）。
- 二重にする理由：容器に登録しない形（3.1）は、誰かが FhirApi の外（診療支援層の側の別のモジュールなど）から容器に求めても取り出せないことを、コードの書き方に関わらず守る。本体の走査は、誰かがサーバーの容器に登録を足す変更（(f) で落ちる）と、`Interchange` の外の型が往復変換の型を `new` したり呼んだりする道（(c)・(d) で落ちる）を守る。片方だけでは、前者は登録を足す1行で、後者は文字列で型を引くリフレクションで、すり抜けられる。両方をすり抜ける道（文字列のリフレクションで `internal` の実装を組み立てるなど）は、試験では守れず、レビューだけが守る（10節）。

### 4.2 正規URL（`ZeroFhirCanonical`。Kernel の1か所）

```csharp
public static class ZeroFhirCanonical
{
    // 製品の名前とリポジトリの公開（区分3。#77）が決まるまでの仮の値。.invalid のまま公開しない。
    public const string Base = "https://zero-emr.invalid/fhir";
    public static string Sid(string name) => Base + "/sid/" + name;                       // 識別子の名前空間。実装では const の連結で書いてよい
    public static string NamingSystem(string name) => Base + "/NamingSystem/" + name;     // 作業の識別子（今の値の形を保つため。4.2 の表）
    public static string CodeSystem(string name) => Base + "/CodeSystem/" + name;
    public static string StructureDefinition(string name) => Base + "/StructureDefinition/" + name;
}
```

| 使う所 | URL（`Base` からの残り） | 今の置き場所 |
| --- | --- | --- |
| 患者番号（Patient.identifier.system） | `/sid/patient-number`（`Sid("patient-number")`） | `ZeroFhirNamespaces.PatientNumber`（値は変えない） |
| 予約ID・受付ID | `/sid/appointment`・`/sid/encounter` | 同上 |
| 予約の種類・診療科 | `/CodeSystem/appointment-kind`・`/CodeSystem/department` | 同上 |
| 作業の種類のコード（M5） | `/CodeSystem/care-task-kind` | `CareSupportCodeSystems.TaskKindSystem`（値は変えない） |
| 作業の識別子の名前空間（M5） | `/NamingSystem/care-task`（`NamingSystem("care-task")`） | `CareSupportCodeSystems.TaskIdentifierSystem`（値は変えない。`/sid/` にそろえるのは、値が変わり読みの口の利用者に影響するので、正規URLを決め直すとき（#77 の後）に一緒に行う） |
| **版の種類のコード体系（新）** | `/CodeSystem/demographics-change-kind` | `ZeroFhirNamespaces.DemographicsChangeKind` |
| **同一人物の疑いの印の拡張（新）** | `/StructureDefinition/identity-link-suspicion` | `ZeroFhirNamespaces.IdentityLinkSuspicion` |
| Bundle の各項目の `fullUrl` の土台 | `/Patient/{id}` など | 変換の中で `Base` から組み立てる |

- 製品のコード（`src/`）の中で `Base` の値の文字列を書いてよいのは `ZeroFhirCanonical.cs` だけにする（T-U1。`src/` を走査する試験）。定義ファイル（4.3）は `{canonicalBase}` で書く。
- 試験は、期待値を `ZeroFhirCanonical` から組み立てる。例外として、**`Base` のホスト名が `.invalid` で終わることを確かめる試験を1本だけ置く**（T-U2。`Base` の文字列そのものは `/fhir` で終わる）。この試験は、#77 で公開と名前が決まるまで仮の値のまま公開しないという受入条件を守るもので、`Base` を変えるときはこの試験を同時に直すことになる（変更がレビューで必ず目に付くようにするため。関門を弱める変更には当たらない：期待値を新しい決定に合わせる変更で、オーナーの判断（#77）を根拠に書く）。今の試験の中の URL の文字列（`FhirApiTestBase` など）は、この PR の実装で定数から組み立てる形に直す。

### 4.3 独自の定義（拡張とコード体系の2つだけ）

定義は `src/Modules/Zero.Modules.FhirApi/Interchange/Definitions/` に JSON で置き、埋め込みの資源（EmbeddedResource）にする。URL の部分は `{canonicalBase}` と書き、`OwnDefinitions.Load()` が `ZeroFhirCanonical.Base` に置き換えて返す。運用者の手順は置き換えた後の定義を書き出しの `definitions/` に書く（6節）。これが「公開できる形」で、公開そのもの（正規URLの場所に置くこと）は #77 の後にする。

| 定義 | 中身（E1 の C段の形を引き継ぐ） |
| --- | --- |
| CodeSystem `demographics-change-kind` | `registration`（登録）・`contact_update`（連絡先の訂正）・`identity_correction`（識別情報の訂正）。`content: complete`、`caseSensitive: true`、`status: draft` |
| StructureDefinition `identity-link-suspicion`（拡張。文脈は Patient） | 部分の拡張：`linkId`（印の行のID）、`other`（Reference(Patient)）、`generation`（positiveInt）、`reason`（string）、`created`（dateTime）、`createdBy`（Reference(Practitioner)）、外した記録があれば `removed`（dateTime）・`removalReason`（string）・`removedBy`（Reference(Practitioner)）。必須は linkId・other・generation・reason・created・createdBy。外した記録の3つは「全部あるか全部ないか」を不変条件（constraint）で書く。スライスは閉じる |

- この2つのほかに独自の拡張・コード体系を足さない。T-D1 は、書き出したすべてのリソースに現れる拡張の URL とコード体系の URL のうち `Base` で始まるものが、この2つと既存の名前空間（4.2 の表）だけであることを確かめる。新しい独自の定義が要るときは、この設計メモと ADR-0040 を改めてから足す。
- ZERO の中だけの項目（登録の要求ID、重複の確かめの結果、「別人として登録」のときに見せた候補、訂正の後の確かめ終わり、記録の書き直しの元、確定の冪等キーと下書きの試みの番号）は拡張にしない（5.4）。

### 4.4 Patients・Records に足す公開の読みの口（FhirApi だけが使う）

どちらも「操作の権限と閲覧の記録を確かめない口」で、呼ぶ側（FhirApi の運用者の手順）が監査を受け持つ（`fhir-read-api.md` 4.1 の Patients・Reception の口と同じ扱い）。医療機関は作業の単位の `ITenantContext` からだけ決まり、引数に取らない。

```csharp
// Patients
public interface IFhirInterchangePatientReads
{
    // 医療機関の患者IDを患者IDの順に、after より後から最大 limit 件（運用者の手順がページごとに読む）。
    Task<IReadOnlyList<PatientId>> ListPatientIdsAsync(PatientId? after, int limit, CancellationToken ct);
    // 患者の全部の版と、その患者が片方に入る印（外した記録を含む）。なければ null。
    Task<PatientInterchangeSnapshot?> GetAsync(PatientId patient, CancellationToken ct);
}

public sealed record PatientInterchangeSnapshot(
    PatientId PatientId, PatientNumber PatientNumber,
    IReadOnlyList<DemographicsVersionSnapshot> Versions,   // 版の番号の順。1から欠けなく続く
    IReadOnlyList<IdentityLinkSnapshot> Links);           // 印の行の順（相手・世代）

public sealed record DemographicsVersionSnapshot(
    Guid VersionRowId, int Version, DemographicsChangeKind ChangeKind,
    string Name, string NameKana, PatientNameParts? NameParts, PatientNameParts? NameKanaParts, // ADR-0029。両方あるか両方ないかは Patients の型の決まりに従う
    DateOnly BirthDate, Sex Sex, string? PostalCode7, string? Address, string? Phone,
    string? Reason, DateTimeOffset RecordedAt, StaffId RecordedBy);

public sealed record IdentityLinkSnapshot(
    Guid LinkId, PatientId Other, int Generation, string Reason, DateTimeOffset CreatedAt, StaffId CreatedBy,
    IdentityLinkRemovalSnapshot? Removal);
public sealed record IdentityLinkRemovalSnapshot(string Reason, DateTimeOffset RemovedAt, StaffId RemovedBy);

// Records
public interface IFhirInterchangeRecordReads
{
    // 患者の確定した版を持つ記録（取消を含む）を、記録の作成の順に。確定した版のない記録（下書きだけ）は返さない。
    Task<IReadOnlyList<RecordInterchangeSnapshot>> ListForPatientAsync(PatientId patient, CancellationToken ct);
}

public sealed record RecordInterchangeSnapshot(
    RecordId RecordId, PatientId PatientId, EncounterId EncounterId, ClinicalRecordType RecordType,
    StaffId Author, DateTimeOffset CreatedAt,
    IReadOnlyList<RecordVersionSnapshot> Versions,    // 版の番号の順。1から欠けなく続く
    RecordVoidingSnapshot? Voiding);

public sealed record RecordVersionSnapshot(
    int VersionNumber, string? CorrectionReason,   // 実装で版の行のID（RecordVersionId）を外した：5.4 で書き出さず、読み直しで作れず比べもしないため
    string Subjective, string Objective, string Assessment, string Plan,
    DateTimeOffset ClinicalAt, DateTimeOffset FinalizedAt, StaffId FinalizedBy, int PatientDemographicsVersion);

public sealed record RecordVoidingSnapshot(int VoidedVersionNumber, string Reason, DateTimeOffset VoidedAt, StaffId VoidedBy);
```

- 型の名前・持ち方は実装で調整してよいが、**素の string・Guid で患者ID・職員・版の種類・性別・記録の種類を渡さない**（CLAUDE.md の決まり）。性別は Patients の既存の `Sex` を使う。`DemographicsChangeKind`・`ClinicalRecordType` と、氏名の分け目の型（`PatientNameParts`。ADR-0029 の実装 #305 の後続で足す型。まだなければこの実装で足す）は、今の型がなければ足す（列の CHECK の値と同じ符号の enum・値の型）。氏名の分け目の列がまだ DB にない間は、分け目は常に null として扱い、列ができたときに T-C2 がこの口への追加を求める。
- 受付なしの記録（M3。`record_context = 'no_encounter'`）を足すときは、`EncounterId` を null 可にし、5.3 の `context.encounter` を出さない形にする（その時のチケットで）。
- 読みは呼ぶ側のトランザクション（6節の読み取りだけ・一貫した時点）の中で行う。
- 登録：Patients は `public static IServiceCollection AddPatientsFhirInterchange(this IServiceCollection services)`、Records は `AddRecordsFhirInterchange` で、この口（実装は `internal`）と、読みに要る自分の DbContext を登録する。`AddPatientsModule()`・`AddRecordsModule()`・`Add*Portability()` からは呼ばない。呼ぶのは 6節の `FhirExport` が組み立てる容器だけ（4.1 の (f)・T-U4）。サーバーの容器には、この口は最初から存在しない。

## 5. 変換（ZERO → FHIR。読み直しは 8節）

### 5.1 患者 → JP_Patient（版ごと）

患者ごとに、版の数だけ Patient を出す。どれも `id`＝`PatientId`、`fullUrl`＝`{Base}/Patient/{PatientId}`、`meta.versionId`＝版の番号、`meta.profile`＝JP_Patient（`http://jpfhir.jp/fhir/core/StructureDefinition/JP_Patient`）。

| ZERO（版の行） | Patient | 注 |
| --- | --- | --- |
| `PatientId` | `id` | |
| 患者番号 | `identifier`：`system`＝`ZeroFhirNamespaces.PatientNumber`、`value`＝番号（検査用の数字つき）、`use=usual` | 3.4 |
| 氏名 | `name[0]`：`use=official`、`text`、拡張 `iso21090-EN-representation`＝`IDE`。分け目があれば `family`・`given`（1つ） | 語の間は全角空白のまま（JP Core の形。JP-CLINS は 5.5） |
| カナ | `name[1]`：`use=official`、`text`、拡張 `iso21090-EN-representation`＝`SYL`。分け目があれば `family`・`given` | 読みの鍵は書き出さない（取り込みでカナから作る。E1 と同じ） |
| 生年月日 | `birthDate` | |
| 性別 | `gender`（同じ符号） | |
| 郵便番号（7桁） | `address[0].postalCode`＝「3桁-4桁」 | JP Core の説明文の形。検証では見つからない（E1 2.5）ので変換で固定する |
| 住所 | `address[0].text` | 郵便番号と住所のどちらかがあれば `address` を1つ出す |
| 電話 | `telecom[0]`：`system=phone`、`value` | `use` は付けない（ZERO は用途を持たない） |
| 版の記録日時 | `meta.lastUpdated` | Provenance の `recorded` と同じ値 |

**今の版の Patient にだけ**、印（その患者が片方に入る印の行。外した記録を含む）ごとに拡張 `identity-link-suspicion` を1つ付ける（4.3）。印は版に属さない（基本情報を訂正しても印は変わらない）ので、過去の版には付けない。

**Bundle の entry の並び**（同じ `id` の Patient が版の数だけ並ぶので、並びを決める）：

1. 患者の版ごとに「Patient（版 k）→ その版の Provenance」の組を、版の番号の**昇順**に並べる。最後の Patient が今の版。
2. 続けて記録ごと（記録の作成の順。同じ時刻なら記録IDの順）に、「DocumentReference（版 k）→ その版の Provenance」の組を版の昇順に並べ、取消した記録はその後に取消の Provenance を置く。

昇順を選んだ理由：entry を先頭から順に「更新」として取り込む受け手は、最後に今の版が残る（FHIR の履歴の順とも同じ）。逆に「最初の Patient を患者とする」受け手は最も古い版を取るので、並びだけでは守れない。そこで `summary.json` と公開する定義の説明（4.3・6節）に「Patient は `meta.versionId` が最大の版が今の版。それより前の版を照合・登録に使わない」と書く。受け手がそれに従うかは ZERO の側では確かめられない（10節）。読み直し（8節）はこの並びを確かめ、違えば拒む。

### 5.2 版ごとの Provenance（来歴）

版ごとに Provenance を1件（`id`＝版の行のID、`fullUrl`＝`{Base}/Provenance/{id}`）。JP Core 1.2.0 に Provenance のプロファイルはないので FHIR 本体の定義に従う（E1 と同じ）。

| ZERO | Provenance |
| --- | --- |
| 版を指す | `target`＝`Patient/{PatientId}/_history/{版}` |
| 記録日時 | `recorded` |
| 記録者 | `agent[0].who`＝`Practitioner/{StaffId}`、`agent[0].type`＝`author` |
| 版の種類 | `activity.coding`：(1) v3-DataOperation の `CREATE`（登録）か `UPDATE`（訂正）、(2) `demographics-change-kind` の符号。2つを併記する |
| 訂正の理由 | `reason[0].text` |

### 5.3 確定した記録 → JP_DocumentReference（版ごと）と Provenance

確定した版ごとに DocumentReference を1件（`id`＝`RecordId`、`fullUrl`＝`{Base}/DocumentReference/{RecordId}`、`meta.versionId`＝版の番号、`meta.profile`＝JP_DocumentReference）。

| ZERO | DocumentReference | 標準の意味か、ZERO の約束か |
| --- | --- | --- |
| 記録ID | `id` | 標準 |
| 版の番号 | `meta.versionId` | 標準 |
| 記録の種類 `physician_soap` | `type`＝LOINC `11506-3`（Progress note。E1 で検証が通った符号） | 標準。種類を足すとき（看護・栄養の記録）に符号を決める（11節） |
| 患者と、確定した時点の患者の版 | `subject`＝`Patient/{PatientId}/_history/{PatientDemographicsVersion}` | 標準の書き方（E1）。受け手が版つきの参照を解決できるとは限らない |
| 受付 | `context.encounter`＝`Encounter/{EncounterId}` | 標準。Encounter の中身は出さない（Bundle の中で解決しない参照） |
| 診療日時 `clinical_at` | `context.period.start` | 標準（記録が扱う診療の時点） |
| 状態 | `docStatus`：版1は `final`、版2以降は `amended`。`status`：取消した記録はすべての版が `entered-in-error`、そうでなければ最新の版が `current`、それより前の版が `superseded` | 標準 |
| 訂正の版が置き換えた版 | `relatesTo[0]`：`code=replaces`、`target`＝`DocumentReference/{RecordId}/_history/{一つ前の版}` | 標準 |
| 作成者・作成日時（記録の行） | `author[0]`＝`Practitioner/{Author}`、各添付の `attachment.creation`＝記録の作成日時 | 標準 |
| 確定者 | `authenticator`＝`Practitioner/{FinalizedBy}` | 標準に近い |
| 確定日時 | `date` | **ZERO の約束**（R4 の `date` は「参照が作られた日時」。版ごとの参照は確定で作られるので、この意味で使う）。同じ値を Provenance の `recorded` にも出す |
| S・O・A・P | `content` を4つ、この順に。`attachment.title`＝`S`・`O`・`A`・`P`、`contentType`＝`text/plain;charset=UTF-8`（**この値だけ**）、`data`＝UTF-8 の本文。空の欄は `data` を付けない | **ZERO の約束**（欄を title で見分ける） |
| O欄に引用した値（#535。`record-quotations.md` 6.5） | O の `data` の、医師の文の後に1件1行の文で足す（例「引用：血圧（上） 138 mm[Hg]（測定 2026-12-16 10:03、記録 Practitioner/<職員の ID>）」）。職員の名前・検査会社の名前は入れない。引用のない版は今のまま | **ZERO の約束**。文で出すので、引用の行としては戻らない（全量書き出しが受け持つ）。出所の今の状態（訂正・取消）は出さない（本番前に決める。HZ-183）。Observation への参照は、予診・検査結果の Observation への変換を作るチケットで足す |

版ごとの Provenance（`id` は下の決め方、`target`＝`DocumentReference/{RecordId}/_history/{版}`、`recorded`＝確定日時、`agent`＝確定者、`activity`＝版1は `CREATE`・版2以降は `UPDATE`、`reason[0].text`＝訂正の理由）。取消した記録には、取消の Provenance を1件足す（`id` は下の決め方、`target`＝取消した版、`recorded`＝取消の日時、`agent`＝取消した職員、`activity`＝v3-DataOperation の `NULLIFY`（実装の検証で、製品の検証器が誤り0件・警告0件で通すことを確かめた。T-P4）、`reason[0].text`＝取消の理由）。

- **記録の Provenance の `id`**：書き出すたびに同じ値になるよう、名前から作る UUID（RFC 9562 の版5。SHA-1）にする。名前空間の UUID は変換の中の定数1つ（`FhirInterchangeConstants.ProvenanceIdNamespace`。実装で乱数で1回作って固定する）、名前は版ごとの Provenance が `record-version/{RecordId}/{版の番号}`、取消の Provenance が `record-voiding/{RecordId}`。`record_version.id` は使わない（5.4 で「書き出さない」とした内部の行のIDを外に出さないため）。乱数で作ると、書き出すたびに ID が変わり、受け手が同じ来歴を2件と数える。`fullUrl`＝`{Base}/Provenance/{id}`。患者の版の Provenance は 5.2 のとおり版の行のID（5.4 で「一致」とした値）。SHA-1 は ID を決まった値にするためだけに使い、暗号の用途ではない。SHA-1・MD5 を OneTimeCode.cs の外で使うと止める試験（`AuthDesignTests.ADR0005_sha1_and_md5_appear_only_in_the_one_time_code`）に、`FhirInterchangeConstants.cs` の1ファイルだけを許す例外として足した（v0.4）。
- **取消した記録の本文（3.5 の甲2）**：取消した記録は、すべての版の4つの添付に `data` を付けない（`title`・`contentType` だけ。`content` の 1..1 を満たすため添付は残す）。`creation` は付ける。版ごとの Provenance・取消の Provenance・`docStatus`・`relatesTo`・`context`・`author`・`authenticator`・`date` は取消していない記録と同じに出す。
- **院内の版の状態と FHIR の `status` の違い**：院内では、取消した記録の版は「取消した版だけが `voided`、それより前は `superseded`」だが（ADR-0037、`record-corrections.md`）、FHIR では取消した記録の**すべての版**を `entered-in-error` にする。FHIR の `entered-in-error` は「作られたこと自体が誤り」の意味で、別の患者に書いた記録の前の版も同じく誤りだから、受け手には院内の状態より安全な側に寄せた表し方になる。後で「院内の状態にそろえる」と前の版が `superseded` のまま出て、受け手がそれを有効な記録と読むので、そろえない（T-R4 が落ちる）。読み直しでは、取消した版を取消の Provenance の `target` から戻し、前の版の院内の状態は「取消した版より前」から決める。
- `contentType` は変換の中の定数1つ（`FhirInterchangeConstants.SoapContentType`）だけから書く。検証器に頼らない（E1 6節の5の(2)）。読み直しは、この文字列と完全に一致しない添付を拒む（8節）。

### 5.4 項目ごとの扱い（一致・落ちる）

往復の試験（T-C1）は、この表を期待値の一覧として持つ。「一致」は読み直した値が元と同じこと、「書き出さない」は FHIR に出さず、独自の公開形式の全量書き出し（ADR-0028）が受け持つことを示す。

患者（`patients` の表）：

| 項目 | 扱い |
| --- | --- |
| 患者ID・患者番号・氏名・カナ・氏名とカナの分け目・生年月日・性別・郵便番号・住所・電話 | 一致（全部の版） |
| 読みの鍵 | 書き出さない。読み直しでカナから作り直し、一致を確かめる |
| 版の番号・版の行のID・版の種類・訂正の理由・記録日時・記録者 | 一致 |
| 同一人物の疑いの印（印の行のID・相手・世代・理由・付けた人と日時）と外した記録（理由・外した人と日時） | 一致（独自の拡張） |
| 登録の要求ID（`patients.patient`） | 書き出さない（ZERO の中だけ） |
| 登録の日時・登録した職員（`patients.patient` の `registered_at`・`registered_by`） | 書き出さない（版1の記録日時・記録者と同じ値で、版1の Provenance の `recorded`・`agent` で伝わる。実装の PR で T-C2 の一覧から足した） |
| 重複の確かめの結果、「別人として登録」のときに見せた候補（`registration_dismissed_candidate`） | 書き出さない（同上） |
| 訂正の後の確かめ終わり（`correction_review_acknowledgement`） | 書き出さない（同上） |
| 患者番号の連番（`patient_number_counter`） | 書き出さない（同上） |
| 患者番号を確かめた記録（`patient_number_recovery` の全部の列：回 `environment_event_id`、`tenant_id`、確かめる前の連番 `previous_body`、3つの答え `card_body`・`paper_body`・`previous_environment_body`、新しい連番 `new_body`、`confirmed_by`・`confirmed_at`。#1643） | 書き出さない。写しから戻した・取り込んだ環境で、運用者が連番を進めた記録で、その環境にだけ意味がある（移した先では、もう一度確かめる。`db-backup-restore.md` 6.3）。患者を指す列はない。独自の公開形式の全量書き出しにも入れない |
| 背景の台帳（アレルギーなど。`patients` スキーマの Background） | この設計の範囲外（書き出さない）。JP Core の AllergyIntolerance などへの変換は別のチケット（11節） |
| 保険の記録（`insurance`・`insurance_version`・`insurance_verification`・`insurance_review_acknowledgement`。#90） | この設計の範囲外（書き出さない）。JP-CLINS の R1012「被保険者の識別子」と Coverage への変換は、FHIR の書き出しを作るチケットで足す（`insurance.md` 12節の5） |

記録（`records` の表）：

| 項目 | 扱い |
| --- | --- |
| 記録ID・患者・受付・記録の種類・作成者・作成日時（`clinical_record` の `id`・`patient_id`・`encounter_id`・`record_type`・`author`・`created_at`） | 一致 |
| 記録の文脈（`clinical_record.record_context`。今は `encounter` だけ） | 一致（`context.encounter` があることから戻す。受付なしの記録を足すとき（4.4）に表し方を決める） |
| 医療機関（各表の `tenant_id`） | 書き出さない（書き出しは1つの医療機関の中だけ。`summary.json` にも出さない） |
| 確定した版の、版の番号・S/O/A/P・診療日時・確定日時・確定者・確定時点の患者の版・訂正の理由・置き換えた版の番号（`supersedes_version_number`） | 一致。ただし**取消した記録の S/O/A/P は書き出さない**（3.5 の甲2。全量書き出しが受け持つ） |
| 版の行の `record_id`・`patient_id`・`author` | 一致（記録の行と同じ値の写し。複合の外部キーのため。読み直しでは記録の行の値から作り、記録の行と食い違わないことを確かめる） |
| 置き換えた版の行のID（`supersedes_version_id`） | 書き出さない（版の行のIDと同じ理由。置き換えた版は番号で指す） |
| 確定した版の行のID（`record_version.id`） | 書き出さない（FHIR では記録ID＋版の番号で版を指す。読み直しでは比べない） |
| 取消（取消した版の番号 `voided_version_number`・理由・日時・取消した職員） | 一致 |
| 取消の行の `record_id`・`patient_id`・`author` | 一致（記録の行の値の写し。上と同じ） |
| 取消した版の行のID（`voided_version_id`）、取消の冪等キー（`void_request_id`） | 書き出さない（内部の行のIDと、ZERO の中だけの冪等キー） |
| 最後の下書きの保存日時（`record_version.last_drafted_at`）、確定の元の下書きの改訂の番号（`finalized_from_revision`）、確定の冪等キー（`finalize_request_id`）、作成の冪等キー（`clinical_record.create_request_id`） | 書き出さない（ZERO の中だけ） |
| 書き直しの元（`rewrite_of_record_id`・`rewrite_of_patient_id`） | 書き出さない（別の患者の記録を指すため。3.5） |
| 下書き（`record_draft`）と下書きの破棄（`record_draft_discard`） | 書き出さない（確定した記録でない） |
| 下書きの引用（`record_draft_quotation`。#535） | 書き出さない（確定した記録でない） |
| 確定した版の引用（`record_version_quotation` の全部の列。#535） | 書き出さない（引用の行としては出さず、読み直しでも戻らない。独自の公開形式の全量書き出しが受け持つ。`tenant-export.md` の版29）。項目の名前・値・単位・測った日時（分まで）か採取日・記録した職員の ID は、O の文の後に文で写して出す（5.3）。取消した記録は O の文ごと出さない |
| 追記（記録の種類 `physician_addendum` と、その版・取消。追記の元を指す列 `addendum_of_record_id`・`addendum_of_version_id`・`addendum_of_version_number`。#548） | この設計の範囲外（書き出さない。`IFhirInterchangeRecordReads` は種類 `physician_soap` の記録だけを読む）。DocumentReference の `relatesTo`（`code = appends`）で元を指す形は、往復変換のチケットで決める（`record-addenda.md` 12節の3）。独自の公開形式の全量書き出しには入る（`tenant-export.md` の版14） |
| 予診（`preinterview`・`preinterview_version`・`preinterview_measurement`・`preinterview_voiding`）と測定の項目の台帳（`measurement_item`・`measurement_item_change`） | この設計の範囲外（書き出さない。独自の公開形式の全量書き出しに入れるのは `preinterview.md` 14節。#531 の最初の PR の時点では未実装）。JP Core のバイタルサインの Observation への変換は別のチケット（11節、`preinterview.md` 14節。#531 の実装の PR で T-C2 の一覧に足した） |

- T-C2 は、移行済みの DB の `patients`・`records` スキーマから表の列をすべて列挙し（EF のモデルにない表も数える）、どの列もこの表（試験の中の一覧）に「一致」か「書き出さない」で載っていることを確かめる。列を足して一覧に載せ忘れると落ちる（黙って落ちる項目を作らない）。

### 5.5 JP-CLINS 向けの患者（#73 が呼ぶ）

`ToJpClinsPatient(snapshot)` を足す。往復変換の患者（5.1）とは別の関数にし、次だけを変える。

- `meta.profile`＝JP_Patient_eCS。今の版の Patient だけを出し、過去の版・Provenance・独自の拡張は出さない（JP-CLINS の受け手に ZERO の拡張を渡さない。拡張は相手の患者IDを含むため）。
- 氏名・カナの `text`・`family`・`given` の、語の間の全角空白（U+3000）を半角空白（U+0020）に直す（ADR-0029 の決定4）。
- 分け目のない患者は書き出さず、結果に「分け目がない」（`name-parts-missing`）を返す。推し量って分けない（ADR-0029 の決定3）。
- 保険の識別子（R1012）はこの設計では出さない。JP_Patient_eCS の検証は #73 で行う（この設計の試験は、空白と分け目の扱いだけを確かめる。T-L1・T-L2）。

## 6. 運用者の手順 `--export-fhir`

```
Zero.Api --export-fhir <医療機関コード> <書き出し先のフォルダ>
```

医療機関の書き出し（`tenant-export.md` 3.1・6.1）と同じ守りにする。

0. `OperatorCommands` が `FhirExport`（FhirApi の `Interchange`）を呼ぶ。`FhirExport` は、医療機関の書き出しの `TenantPortabilityCommands.BuildServices` と同じ形で、自分だけの DI の容器を組み立てる（`AddZeroKernel`・`AddLogging`・`AddAuditModule`・`AddPatientsFhirInterchange`・`AddRecordsFhirInterchange` など、書き出しに要るものだけ）。サーバーの容器は使わない（3.1・4.1）。
1. 医療機関コードから有効な医療機関を引き、`ITenantContext` に1回だけ設定する。
2. 読み取りだけ・一貫した時点の作業の単位（`BeginReadOnlySnapshotAsync`）を1つ始め、`IFhirInterchangePatientReads.ListPatientIdsAsync` でページごとに患者を読み、患者ごとに `GetAsync` と `IFhirInterchangeRecordReads.ListForPatientAsync` を呼んで Bundle を作る。
3. 書き出し先と同じ親フォルダの一時フォルダ（0700。ファイルは 0600）に、`bundles/<PatientId>.json`（患者ごとの Bundle。`type=collection`、`timestamp`＝書き出しの時点）、`definitions/`（4.3 の2つ。URL を置き換えたもの）、`summary.json`（書き出しID、`ZeroFhirCanonical.Base`、JP Core と FHIR の版、患者・Patient・Provenance・DocumentReference の件数、受け手への注意の文）を書く。注意の文には少なくとも次を書く：(1) Patient は `meta.versionId` が最大の版が今の版で、それより前の版を照合・登録に使わない（5.1）、(2) `status` が `current` でない DocumentReference を診療に使わない、(3) `entered-in-error` の記録は本文を含まず、取り消した事実だけを伝える（5.3）。同じ文を `definitions/` の2つの定義の `description` にも書く。
4. 書き出した Bundle を、その場で8節の読み直しにかけ、元と比べる（5.4 の「一致」の項目）。1件でも食い違えば、一時フォルダを消して失敗にする（食い違う書き出しを渡さない）。
5. 別のトランザクションで監査に「FHIR で書き出した」（行為 `fhir_export`、行為者の種類 `system`、対象の種類と ID は書き出しID、件数）を残す。残せなければ一時フォルダを消して失敗にする（ADR-0012、`tenant-export.md` 6.1 の4と同じ）。
6. 一時フォルダを書き出し先の名前に変える。

- 書き出し先は空か存在しないフォルダに限る。
- 標準出力に出すのは、件数・書き出しID・失敗した規則の符号と患者ID（内部のID）だけ。氏名などの値を出さない。
- `AuditAction` に `fhir_export`（連鎖 `audit`）を、`AuditTargetType` に書き出しIDの種類（`fhir_export`。`tenant_export` と同じ形）を足し、`audit-integrity-chain.md` 12.3 の一覧も直す。

## 7. 製品の検証の試験（試験の部品だけ）

### 7.1 パッケージの取得

- E1 の `fetch-packages.sh` を製品の試験用に `scripts/fetch-fhir-packages.sh` として置く。取得するのは `hl7.fhir.r4.core` 4.0.1、`jp-core.r4` 1.2.0（スナップショット）、`jpfhir-terminology.r4` 2.2611.0 の3つで、SHA-256 は E1 の値を使う（JP Core と用語集は、提供元が 2026-12-19〜20 に同じ版番号のまま作り直したので、2026-12-23 に取得したものの値に改めた。#1052）。置き場所はリポジトリの外（環境変数 `ZERO_FHIR_PACKAGES`、既定 `~/.cache/zero-fhir/packages`）。取得済みで SHA-256 が合えば取りに行かない。
- `scripts/verify.sh` が `dotnet test` の前にこの手順を呼ぶ。CI の変更なので `gate-change-approved` と独立レビューが要る（CLAUDE.md の「必ず守ること」の3）。
- パッケージがない・SHA-256 が合わないとき、検証の試験は**飛ばさずに失敗する**（失敗の文に取得の手順を書く）。飛ばすと関門が黙って弱くなるため。例外は、クラウドの担当のセッション（`CLAUDE_CODE_REMOTE=true`）で、取得が通信の理由で失敗したとき（`scripts/fetch-fhir-packages.sh` の終了コード3）だけで、理由を書いて飛ばす（#747。クラウドの環境の網の設定や提供元の都合で届かないことがあり、担当の手元の確かめが毎回落ちるため）。関門である CI と仮想マシンには印がないので、そこでは今までどおり失敗し、SHA-256 が合わないときはクラウドでも失敗する。
- 版（試験の部品の `Directory.Packages.props` の行）：`Firely.Fhir.Validation.R4` 3.7.0、`Firely.Fhir.Packages` 6.3.0（E1 と同じ。公開から7日以上たっている）。

### 7.2 製品の検証器の作り方（`ProductFhirValidator`。試験の部品の1か所）

- `FhirPackageSource` に上の3つのパッケージと、`OwnDefinitions.Load()`（4.3。製品の埋め込みの定義を、置き換えた後の形で）を渡す。
- `LocalTerminologyService` の `ValueSetExpanderSettings.MaxExpansionSize` を 200,000 にする（E1・`jp-core-and-firely-sdk.md` 4.5）。
- 検証の結果は「誤り」と「警告」を分けて返す。往復の試験は誤り0件・警告0件を求める（E1 では誤りも警告も0件だった）。警告が避けられないものが出たら、警告の文言と理由を試験の中の一覧に名指しで書いて許す（一覧にない警告は落とす）。
- 実装で許した警告は1つ：訂正の版の DocumentReference の `relatesTo`（`replaces`）が同じ fullUrl の一つ前の版を版つきの参照で指すのを、検証器が版を見ずに解いて「自分を指している（Detected a loop … refers back to itself）」と警告する（版2以降の DocumentReference にだけ出る。誤りは0件）。E1 には訂正の版がなく出なかった。検証器の側の限界で、書き出しの形を変えずには避けられないので、`ProductFhirValidator` の一覧に理由とともに書いた。

### 7.3 対照（E1 2.5 の対照を製品の試験に入れる。受入条件の (1)〜(3)）

| 番号 | 何を確かめるか | 方法 |
| --- | --- | --- |
| T-V1 | (1) 拡張の定義を読み込んでいる | 製品の検証器で、印の拡張から必須の部分（`reason`）を除いた Patient と、定義にない部分を足した Patient が、どちらも誤りになる。あわせて、製品の検証器の解決器で `ZeroFhirNamespaces.IdentityLinkSuspicion` と `DemographicsChangeKind` が引けることを確かめる。対照として、定義を読み込まない検証器では同じ Patient が誤りにならない（警告だけ）ことも確かめ、この試験が「定義を読み込んだから見つかった」ことを示す |
| T-V2 | (2) 値セットの展開の上限 | 製品の検証器の上限が 200,000 以上であることと、国内の大きな値セットに束縛された符号（例：JP Core の病名の値セットの Condition.code）に存在しない値を入れた対照のリソースが誤りになること。対照として、上限を既定（500）にした検証器では誤りにならないことも確かめる |
| T-V3 | (3) 用語集を読み込めている | 製品の検証器の解決器で `urn:ietf:bcp:13` の CodeSystem が引けること。`contentType` を `text/plain;charset=utf-8`（一覧にない形）にした DocumentReference が誤りになること。対照として、用語集なしの検証器では警告だけになること |
| T-V4 | 検証器の「誤り0件」に頼っていない | `contentType` を `json`（一覧にあるが MIME 型でない）にした DocumentReference が、製品の検証器では通る（E1 のとおり）一方で、8節の読み直しでは拒まれること |

## 8. 厳しい読み直し（FHIR → ZERO の形。DB に書かない）

`FhirInterchangeReader.Read(bundleJson)` は、`Hl7.Fhir.R4` の厳しい読み方（`ForFhir` の既定。#273・#308 と同じ）で JSON を読み、次を確かめて `PatientInterchangeSnapshot` と `RecordInterchangeSnapshot` の一覧に戻す。1つでも反すれば、何も返さずに問題の一覧（Bundle の中の項目の番号・FHIR の場所・規則の符号。値は入れない）を返す。

- Bundle は `collection`。中のリソースは Patient・Provenance・DocumentReference だけ。患者は1人（`id` が1つ）。entry の並びが 5.1 の決まりどおり（患者の版の組が昇順で先、記録の組が後、取消の Provenance は記録の最後）で、違えば拒む。
- 患者番号：system が `ZeroFhirNamespaces.PatientNumber` のものがちょうど1つで、検査用の数字が合う。
- 版：Patient の `meta.versionId` が1から欠けなく続き、版ごとに Provenance がちょうど1つ `target` で指す。版の種類の符号は既知の3つだけで、v3-DataOperation の符号と組が合う（版1 ⇔ 登録 ⇔ CREATE）。識別情報の訂正には理由がある。DB の CHECK（`patients.md` 4.3）と同じ決まりを読み直しでも確かめる。
- 氏名・カナ・郵便番号（`^\d{3}-\d{4}$` だけを受け、ハイフンを除く）・電話・住所の値の決まりは、Patients の公開の値の型・検査の関数（登録の入力と同じもの）を通す。分け目があれば文字列と食い違わない（ADR-0029）。往復の読み直し（6節の4と T-C1。この関数の既定）は空白をそろえず、保存の形（全角）と完全に一致する文字列だけを受ける。そろえると、書き出しが誤って半角で出しても読み直しで全角に戻って一致に見え、5.1 の約束を確かめられないため。半角空白の氏名（JP-CLINS の形）を全角1つにそろえて読むのは、他のシステムからの取り込みを作るとき（11節）の別の入口にする。
- 拡張：`Base` で始まる拡張は `identity-link-suspicion` だけを受け付け、今の版の Patient にだけあり、部分の拡張の必須と「外した記録の3つは全部か無しか」を確かめる。知らない `Base` の拡張・知らない `Base` のコード体系は拒む（黙って捨てない）。`Base` で始まらない拡張は、JP Core の氏名の表記（`iso21090-EN-representation`）だけを受け、ほかは拒む。
- 記録：DocumentReference の `meta.versionId` が1から欠けなく続き、版ごとに Provenance がある。添付はちょうど4つで、title が `S`・`O`・`A`・`P` の順、`contentType` が `text/plain;charset=UTF-8` と完全一致、`data` は UTF-8 として正しい。`docStatus`・`status`・`relatesTo` が 5.3 の決まりと合う（取消の Provenance があるときだけ `entered-in-error`）。`entered-in-error` の記録の添付には `data` がない（あれば拒む）。Provenance の `id` が 5.3 の決め方で作った値と同じ。`subject` の患者が Bundle の患者と同じ（別の患者の記録を受け付けない）。
- 読み直しの中で起きた例外（Firely の厳しい読み方の例外、Patients の値の型・検査の例外）は外に投げず、規則の符号に直して問題の一覧に入れる。例外の文言には元の値（氏名・住所）が入りうるので、標準出力・標準エラー・ログに出さない（`OperatorCommands` は今 `ex.Message` をそのまま標準エラーに書くため）。
- 読み直しの関数は、運用者の手順（6節の4）と試験が使う。他のシステムからの取り込みの口には、まだ使わない（11節）。

## 9. どう確かめるか

### 9.1 自動の試験（`tests/Zero.Api.Tests/FhirApi/Interchange/`。実DB。受入テストは qa が先に書く）

架空の患者・記録は、#91（架空患者データの生成）がまだないので、試験の中の作り手で、製品の API（登録・訂正・印を付ける・外す・記録の確定・訂正・取消）を通して作る。E1 で落ちやすかった形を入れる：語の間の全角空白、中黒と長音、英字の氏名、空白のない氏名、3語以上の氏名、姓・名の分け目のある・ない患者、2月29日・1870-01-01 生まれ、性別の other・unknown、住所・電話のない患者、マイクロ秒つきの時刻、連絡先の訂正と識別情報の訂正、有効な印と外した印と付け直した印（世代2）、改行を含む記録、空の欄、訂正した記録（版2・3）、取消した記録、訂正の後に取消した記録。#91 ができたら、作り手をそれに替える（試験の期待値は変えない）。

| 番号 | 確かめること（受入条件） |
| --- | --- |
| T-P1 | 患者の Bundle に、版の数だけ JP_Patient と Provenance があり、`meta.versionId`・`target` が版と合う。entry の並びが 5.1 の決まりどおり（最後の Patient が今の版）で、Patient の並びを入れ替えた Bundle・Patient と Provenance の組をずらした Bundle は読み直しで拒まれる（範囲と形の1） |
| T-P2 | 登録だけ・連絡先の訂正・識別情報の訂正の版の種類が、Provenance の2つの符号で区別されて戻る（範囲と形の1・2） |
| T-P3 | 印（有効・外した・付け直した）が今の版の Patient にだけ付き、外した記録を含めて戻る（範囲と形の2） |
| T-P4 | 書き出した Bundle が、製品の検証器（7.2）で誤り0件・警告0件（範囲と形の1、検証の試験） |
| T-P5 | 郵便番号が「3桁-4桁」で書かれ、ハイフンなし・桁違いの郵便番号は読み直しで拒まれる（範囲と形の5） |
| T-P6 | 氏名・カナの分け目がある患者は `family`・`given` に載り、ない患者は `text` だけで、どちらも戻る。**書き出した JSON の `name[0].family`・`name[0].given[0]`・`name[1].family`・`name[1].given[0]` を、架空の患者を作ったときの分け目（姓・名）の文字列と直接比べる**（変換を通した値どうしでなく、試験の中で書いた期待値と比べる。姓と名の入れ替わり HZ-012 の (b) は往復では打ち消し合って見えないため）。3語の氏名（架空の `架空　太郎　次郎` を姓 `架空　太郎`・名 `次郎`）で境が正しい位置にあり、英字の氏名でも姓・名が入れ替わらないことを見る。`name[0].text`・`name[1].text` は保存された文字列と完全に同じ（全角空白のまま。半角に直っていない） |
| T-R1 | 確定した版ごとに JP_DocumentReference があり、版の番号・S/O/A/P・診療日時・確定日時・確定者・作成者・作成日時・確定時点の患者の版・受付が戻る（範囲と形の4） |
| T-R2 | 訂正の版は `docStatus=amended`・`relatesTo replaces` で一つ前の版を指し、理由が Provenance で戻る。前の版は `status=superseded` |
| T-R3 | どの添付の `contentType` も `text/plain;charset=UTF-8` と完全一致する。読み直しは、それ以外（`text/plain;charset=utf-8`・`json` を含む）を拒む（範囲と形の6） |
| T-R4 | 取消した記録は、すべての版が `entered-in-error` で、取消の Provenance（理由・日時・職員）が戻る。取消した記録のどの版の添付にも `data` がなく、その記録の S/O/A/P の本文（架空の患者 P1 の所見として試験で書いた文字列）が Bundle の JSON のどこにも現れない（3.5 の甲2）。取消していない記録に `entered-in-error` がある Bundle、`entered-in-error` の記録の添付に `data` がある Bundle は読み直しで拒まれる |
| T-R5 | 下書きだけの記録は書き出されない。別の患者の記録を `subject` に持つ DocumentReference を混ぜた Bundle は読み直しで拒まれる |
| T-C1 | 往復：書き出し → 読み直しで、5.4 の「一致」の項目がすべて一致し、「書き出さない」の項目は Bundle のどこにも出ない（登録の要求ID・冪等キー・取消した記録の S/O/A/P の値が JSON の文字列に現れないことも確かめる）。同じ DB から2回書き出すと、Provenance を含むすべての `id` と entry の並びが同じ（検証の試験の2）。往復の比べは、書き出しと読み直しが同じように誤る不具合（姓・名の入れ替えなど）を見つけられないので、変換の正しさの根拠には T-P*・T-R*・T-L1 の期待値の比べを使う |
| T-C2 | `patients`・`records` の表のすべての列が、5.4 の一覧に「一致」か「書き出さない」で載っている（検証の試験の2。黙って落ちる項目を作らない） |
| T-S1 | 順番を変えても成り立つか（`design-and-verification.md` 3.5）：固定した種（試験の名前に書く）で、患者の訂正・印・外す・記録の確定・訂正・取消を乱数で並べた列を流し、操作のたびに往復（T-C1 の比べ）が成り立ち、検証が誤り0件であること。落ちたら種と操作の列を出す（値は出さない） |
| T-D1 | 書き出したすべてのリソースで、`Base` で始まる拡張・コード体系の URL が 4.2 の表のものだけ（独自のものは2つ）（範囲と形の2） |
| T-D2 | `definitions/` の2つが、置き換えた後に `{canonicalBase}` を含まず、`url` が `ZeroFhirCanonical` から組み立てた値と一致し、製品の検証器で StructureDefinition・CodeSystem として誤り0件（範囲と形の2） |
| T-D3 | 知らない `Base` の拡張・知らないコード体系の符号を足した Bundle は読み直しで拒まれる |
| T-U1 | `src/` の中で `Base` の値の文字列が `ZeroFhirCanonical.cs` 以外に現れない。読みの口（#308）・診療支援層の名前空間の値が、直す前と同じ（範囲と形の3） |
| T-U2 | `ZeroFhirCanonical.Base` のホスト名が `.invalid` で終わる（範囲と形の3。#77 まで） |
| T-U3 | 試験の部品を除く `Zero.*` が検証器・パッケージの部品を参照しない。`IFhirInterchange*Reads` を使う部品が Patients・Records・FhirApi だけ。FhirApi の中で、外形とメソッドの本体（IL）の両方を見る名前空間の単位の (c)・(d)（4.1）：この口を参照する型が `Interchange` の名前空間だけ、`Interchange` の外（`IFhirReadPort` の実装と `FhirReadService`）と中が互いに参照しない。対照の (e)：同じ走査で `FhirReadService` の本体の `GetRequiredService<IStandardApiPatientReads>()` が見つかる。製品の全部品の (f)：`Add*FhirInterchange` を呼ぶのは `Interchange` だけ、`FhirExport` を参照するのは `Interchange` と `OperatorCommands` だけ（3.1・3.2・4.1） |
| T-U4 | サーバーの容器（`WebApplicationFactory`）で `IFhirInterchangePatientReads`・`IFhirInterchangeRecordReads` が登録されていない（`IServiceProviderIsService` が false、要求のスコープからの `GetService` が null）。`--export-fhir` の容器では取り出せる（T-X1 が通ること自体で確かめる）（3.1・4.1・4.4） |
| T-L1 | JP-CLINS 向けの患者は、氏名・カナの全角空白が半角になり、`family`・`given` がある。**`text`・`family`・`given` を、試験の中で書いた期待値の文字列と直接比べる**：架空の `架空　太郎　次郎`（姓 `架空　太郎`・名 `次郎`）が `text`＝`架空 太郎 次郎`・`family`＝`架空 太郎`・`given`＝`次郎` になり、部品の中の空白が半角1つ（消えない・2つにならない・全角が残らない）。英字の氏名で姓・名が入れ替わらない（範囲と形の5、HZ-012 の (b)(c)） |
| T-L2 | 分け目のない患者は JP-CLINS 向けに書き出されず `name-parts-missing` が返る。推し量った分け目が出ない |
| T-X1 | 運用者の手順 `--export-fhir`：別の医療機関の患者が出ない（医療機関の分離）。書き出し先が空でなければ失敗し、何も書かない。監査に `fhir_export` が1件残る。監査に残せないと一時フォルダが残らない。標準出力に氏名などの値が出ない。読み直しをわざと失敗させても、標準出力と標準エラーに架空の氏名・住所の文字列が現れない（8節の例外の扱い）。別の医療機関の `PatientId` を読みの口に直接渡すと、`GetAsync` は null、`ListForPatientAsync` は空になる（行単位のセキュリティが口ごとに効く） |
| T-V1〜T-V4 | 7.3 の対照（検証の試験の1） |

主な防御（患者の取り違え・記録の欠け）を作る試験なので、実装の PR で、わざとコードを壊して落ちるかを確かめる（`design-and-verification.md` 3.5）：(a) 版の種類の2つ目の符号を出さない → T-P2・T-C1 が落ちる、(b) 印の外した記録を出さない → T-P3・T-C1、(c) 取消を `current` のまま出す → T-R4、(d) 検証器の展開の上限を既定に戻す → T-V2、(e) 製品の検証器から独自の定義を外す → T-V1、(f) 変換で `family` と `given` を入れ替える（往復変換と JP-CLINS 向けの両方）→ T-P6・T-L1 が落ちる（読み直しも同じ対応表を使うので T-C1 は落ちないことも確かめて書く）、(g) `ZeroCareSupportReadPort` のコンストラクタに `IFhirInterchangePatientReads` を足す → T-U3 が落ちる（サーバーの容器に登録がないので、動かすと DI の解決で失敗することも書く）、(g2) `FhirReadService` の本体（`ReadCoreAsync`）で `services.GetRequiredService<IFhirInterchangePatientReads>()` を呼ぶ → T-U3 の (c) が落ちる（型の外形は変わらないので、外形だけの走査では落ちないことも、走査を外形だけに絞って確かめて書く）、(g3) `Program.cs` に `AddPatientsFhirInterchange()` を足す → T-U3 の (f) と T-U4 が落ちる、(g4) `Zero.Api` の `OperatorCommands` でない型（試しの HTTP の口）から `FhirExport` を呼ぶ → T-U3 の (f) が落ちる、(g5) 走査の命令の表から `call` を抜く → 対照の (e) が落ちる、(h) 取消した記録の添付に `data` を付ける → T-R4・T-C1 が落ちる、(i) entry の Patient の並びを降順にする → T-P1 が落ちる。壊した箇所と落ちた試験を PR 本文の「確かめたこと」に書く。

### 9.2 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- 開発用DBに架空の医療機関・患者・記録（`--seed-dev-data` と画面の操作で作ったもの）を入れ、`--export-fhir` を実行し、`summary.json` の件数が画面で数えた患者・版・記録の数と合うこと、フォルダとファイルの権限が 0700・0600 であることを見る。
- 書き出した Bundle を1件開き、E1 の報告 2.2・2.3 の表と見比べて、載せ方が 5.1〜5.3 のとおりであること（とくに取消・訂正の記録の `status`・`docStatus`・`relatesTo`）を目で確かめる。
- 書き出しにかかった時間と、検証の試験の初回（展開の上限を上げた用語集の読み込み）の時間を測り、PR に書く。

### 9.3 確かめないこと（理由）

- 他の FHIR サーバーに入れて読み戻すこと：E1 と同じく範囲外。受け手が版つきの参照や `entered-in-error` をどう扱うかは、受け手ごとに違う（11節）。
- HL7 の公式検証器（`validator_cli.jar`）での検証：Java が要り、関門にできない。#73 で JP-CLINS の公式の手順として扱う。

## 10. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 書き出しの途中で DB の読みが失敗・中断 | 一時フォルダを消して失敗。書き出し先は作らない（6節の3・6） |
| 書き出した Bundle の読み直し・比べで食い違い | 一時フォルダを消して失敗。患者ID（内部のID）と規則の符号を出す。変換の誤りなので開発者の調査に回す |
| 監査に残せない | 一時フォルダを消して失敗（記録のない持ち出しを作らない） |
| 医療機関コードが無効・存在しない | 何も読まずに失敗 |
| 書き出し先が空でない | 何も書かずに失敗 |
| 別の医療機関の患者が混ざる | 作業の単位の医療機関と行単位のセキュリティで読めない（ADR-0015）。T-X1 で確かめる |
| 書き出したフォルダの持ち出し | 全患者の情報を含む。権限 0700・0600 と監査で追えるようにする。暗号化は医療機関の書き出しと同じく M4 の残り（`tenant-export.md` 12節） |
| 受け手が `status`（取消・置き換え）を見ずに読む | ZERO では防げない。書き出しの `summary.json` と、公開する定義の説明に「`status` が `current` でない版を診療に使わない」と書く（6節の3）。危険事象の一覧 HZ-311 に書いた |
| 取消した記録が、本当は別の患者の記録（別の患者に書いて取り消したもの）で、その本文が受け手でこの患者の記録として読まれる | 取消した記録の本文を書き出さない（3.5 の甲2、5.3）。受け手に渡るのは取り消した事実・版・理由・誰がいつだけ。T-R4・T-C1 で本文が JSON に現れないことを確かめる。受け手が以前に受け取った本文を `entered-in-error` で無効にするかは受け手の側の限界。HZ-311 |
| 受け手が、同じ `id` の Patient の過去の版を今の版として取り込む（最初の entry を取る、任意の1件を取る） | entry を版の昇順に並べ（5.1。順に更新すると今の版が残る）、`summary.json` と定義の説明に「`meta.versionId` が最大の版が今の版。それより前の版を照合・登録に使わない」と書く。読み直しで並びを確かめる（T-P1）。最初の entry を取る受け手は ZERO の側では防げない（受け手の側の限界）。HZ-312 |
| 職員が書いた自由な文（訂正・取消の理由、印の理由）に別の患者の情報が書かれ、患者ごとの Bundle に入る | 理由は受け手が訂正・取消・印を理解するのに要るので出す。今の用途は医療機関の全患者の移行（両方の患者が同じ書き出しに入る）なので害は小さい。**Bundle を患者ごとに切り出して他所に渡さない**（運用者の手順書に書く）。患者を1人ずつ他の医療機関に渡す用途は JP-CLINS 向け（5.5。拡張も記録も出さない）で作り、往復変換の Bundle を使わない |
| 往復の比べ（6節の4）が一致したことを、変換の正しさの根拠にする | 往復の比べは、書き出しと読み直しが同じように誤る不具合（姓・名の入れ替え、空白をそろえる処理の誤り）を見つけられない。変換の正しさは T-P*・T-R*・T-L1 の、試験の中で書いた期待値との比べで確かめる（9.1）。危険事象の一覧でも、往復の比べを変換の不具合の対策に数えない |
| 診療支援層の側（`IFhirReadPort` の実装・`FhirReadService`）から、往復変換の読みの口（権限と閲覧の記録を確かめず全患者を読める口）に届くよう誤って変える | 二重に守る（3.1・4.1）。サーバーの容器にこの口を登録しないので、どのコードが容器に求めても取り出せない（T-U4）。登録を足す変更・`Interchange` の外から口や往復変換の型を参照する変更は、メソッドの本体まで見る構造の試験で落ちる（T-U3。壊して確かめる (g)〜(g5)）。**試験で守れない残り**：文字列で型を引くリフレクション（`Type.GetType("…")`・`Activator`）で `internal` の実装を組み立てる、`dynamic` で呼ぶ、`Interchange` の型を別のアセンブリに写して呼ぶ、といった道は、本体の走査にも容器にも現れない。製品のコードでこれらを使う理由は今なく、レビューで止める（code-reviewer・security-reviewer の見る点。走査が見るのは FhirApi・Zero.Api を含む製品の部品の IL まで） |
| 受け手が ZERO の拡張を知らない | 受け手が JP Core だけで検証しても、拡張は警告にとどまり拒まれない（E1 2.5）。印の情報は受け手に伝わらない（受け手の側の限界） |
| 正規URLが `.invalid` のまま他のシステムに渡る | 研究開発の段階の仮の値として受け入れる。`summary.json` に `Base` を書き、後で置き換えた値と照らせるようにする。製品の名前と公開が決まったら（#77）、`Base` を変え、変えた後の書き出しで受け手の対応を作り直す |

## 11. 未決事項

| 項目 | いつ・誰が決めるか |
| --- | --- |
| 製品の正規URL（`ZeroFhirCanonical.Base` の値）と、作業の識別子の名前空間を `/sid/` にそろえるか | #77（製品の名前と公開。区分3）の後に、PM がチケットにする |
| 患者番号の JP Core の OID の形の identifier を足す | 保険医療機関コードを医療機関の設定に持つとき（#90 かレセコンの実接続）。3.4 |
| 記録の種類を足すとき（看護・栄養指導の記録、受付なしの記録）の `type` の符号と `context` | その記録の種類を足すチケット |
| FHIR からの取り込み（DB への書き込み）を作るか | 承継の移行の検証（M4）。作るなら、8節の読み直しを入口に使い、独自の公開形式の取り込み（ADR-0028）と同じ確かめを通す |
| 背景の台帳（アレルギーなど）・病名・処方・予診の測定値（JP Core のバイタルサインの Observation）を FHIR の往復に入れる | M4 の残りか #73 で、それぞれの型の JP Core のプロファイルと合わせて |
| 用語集が `urn:ietf:bcp:13` を閉じた一覧にしている意図、大文字の扱い | E1 5節のまま【要確認】。製品は決まった値だけを書くので、困らない限り調べない |

## 12. 申し送り

- PM へ：(1) `scripts/verify.sh` にパッケージの取得を足すのは関門の変更なので、実装の PR に `gate-change-approved` と独立レビューが要ることを、実装のチケットに書く。CI の仮想マシンから `jpfhir.jp`・`packages.fhir.org` に届くことを、実装の最初に確かめる（届かなければ、取得したパッケージを仮想マシンの置き場所に先に入れる手順を `docs/process/host-setup.md` に足す）。(2) #91 ができたら、この試験の作り手を替えるよう #91 の受入条件に入れる。
- analyst へ：この PR で `hazards.md` に HZ-311（受け手が取消・置き換えの `status` を見ずに使う。重い場合として、取消した記録が別の患者の記録であること）と HZ-312（受け手が過去の版の Patient を今の版として取り込む）を足し、HZ-012 の「まだ確かめていないこと」を T-P6・T-L1 に結び付けた。試験の名前は実装の PR（2つ目）で書き入れる。対策は ZERO の側で防げる範囲（entry の並び・説明の文・`entered-in-error`・本文を出さないこと）までで、受け手の振る舞いは「まだ確かめていないこと」（対策の限界）に置いた。内容を見直すときは analyst が直してよい。
- 実装の PR への申し送り（レビューの推奨のうち、実装で決めるもの）：(1) T-C2 で列の一覧を作るときに、5.4 にない列（`patients` スキーマの列を含む）が出たら設計メモに戻して分け方を書く。(2) `Firely.Fhir.Validation.R4`・`Firely.Fhir.Packages` を足すときに、ライセンスを nuspec か LICENSE で確かめて PR に書く（3.2 の BSD 3条項の出典）。(3) 監査の行為者が `system` だけなので、`--reissue-imported-admin` と同じく監査の連鎖の番号と日時を標準出力に出し、運用の記録に書かせる（`tenant-export.md` 6.3.2 と同じ形。本番前までに）。(4) 書き出したフォルダの暗号化は `tenant-export.md` 12節の残りと一緒に M4 で扱う。(5) NULLIFY が検証で通らないときの `DELETE` への切り替え（5.3）は、`status=entered-in-error` が主な信号なので、検証の結果に従ってよい。(6) 印の拡張の `other` は別の患者の内部IDを含む。患者を1人ずつ渡す用途を作るときに見直す（10節）。
- #73 の担当へ：JP-CLINS の患者は 5.5 の `ToJpClinsPatient` を使い、分け目のない患者の扱い（書き出さずに知らせる）を引き継ぐ。
- `fhir-read-api.md` の 6.4 と 13節の「製品の正規URL、患者番号の system」の行は、この設計を指す形に実装の PR で直す。

## 13. 実装の進め方とリスク区分（PM への提案）

1つのチケット（#307）のまま、PR を2つに分けることを勧める。どちらもリスクA で、qa の受入テストを先に置く。

| 順 | PR | 中身 | 受入テスト |
| --- | --- | --- | --- |
| 1 | 正規URLと検証の土台 | `ZeroFhirCanonical`、既存の定数の書き換え、独自の定義2つ、パッケージの取得と `verify.sh`（関門の変更）、試験の部品の検証器、対照 T-V1〜T-V4、T-U1〜T-U3、T-D2 | T-V*・T-U*・T-D2 |
| 2 | 往復変換と運用者の手順 | Patients・Records の読みの口、変換、読み直し、`--export-fhir`、監査の行為 | T-P*・T-R*・T-C*・T-S1・T-D1・T-D3・T-L*・T-X1 |

## 改訂の記録

- v0.1（2026-12-10）：最初の版（#307）。
- v0.2（2026-12-10）：PR #523 のレビューを受けて直した。取消した記録の本文を書き出さない（3.5 の甲2・5.3・5.4・T-R4・T-C1）、Bundle の entry の並びを決めて読み直しで確かめる（5.1・8節・T-P1）、姓・名を期待値の文字列と直接比べる（T-P6・T-L1）、FhirApi の中の読みの口と往復変換の分離を名前空間の単位の構造の試験で固定する（3.1・4.1・T-U3）、壊して確かめる (f)〜(i) を足す、記録の Provenance の `id` の決め方、往復の読み直しで空白をそろえない、5.4 の列の抜け、4.2 の食い違い（`Sid`・`NamingSystem`・`.invalid` の言い方・`AuditTargetType`）、10節・12節の追記。
- v0.4（2026-12-10）：#307 の実装の2つ目の PR で、実装で分かったことを書き入れた。取消の Provenance の `NULLIFY` が検証で通ったこと（5.3 の【要確認】を外した）、`registered_at`・`registered_by` の分け方（5.4。T-C2）、`RecordVersionSnapshot` から版の行のIDを外したこと（4.4）、検証器の警告を1つ許したこと（7.2）、版5の UUID の SHA-1 を ADR-0005 の試験の例外にしたこと（5.3）、#308 の構造の試験の FhirApi の参照の一覧に Records を足したこと（4.1）。
- v0.5（2026-12-10）：#531（予診）の実装の PR で、予診と測定の項目の台帳の表を 5.4 に「範囲外（書き出さない）」として足し、11節の未決事項に予診の測定値を足した（T-C2）。
- v0.6（2026-12-11）：#90（保険の記録）の実装の PR で、保険の4つの表を 5.4 に「範囲外（書き出さない）」として足した（T-C2）。
- v0.7（2026-12-11）：#548（記録の追記）の実装の PR で、追記を 5.4 に「範囲外（書き出さない）」として足した。
- v0.8（2026-12-22）：#535（O欄への引用）の実装の PR で、引用の文を 5.3 に、引用の2つの表を 5.4 に「書き出さない（値と出所は O の文に写す）」として足した（T-C2）。
- v0.3（2026-12-10）：PR #523 の再レビュー（S1-2）を受けて直した。今の `FhirReadService` が本体で容器から口を取り出す作りなので、型の外形だけの試験（旧 (c)〜(e)）では道を塞げない。往復変換の読みの口をサーバーの容器に登録せず `FhirExport` の容器だけに置く形（3.1・4.1・4.4・6節・T-U4）と、メソッドの本体（IL）まで見る走査（4.1 の (c)・(d)、対照の (e)）を併用し、`Add*FhirInterchange` と `FhirExport` を呼べる型を固定した（(f)。レビューの推奨 R7 を取り込んだ）。旧 (e)（容器を受け取らない）は今の `FhirReadService` と両立しないので外した。壊して確かめる (g2)〜(g5) と、試験で守れない残りを 10節に足した。
