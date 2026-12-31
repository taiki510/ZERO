# 継続管理の通し：受診中断の抽出→割当→連絡→引継ぎ（診療支援層の基本形。構造・データ・API）

- チケット：#273（この設計メモは実装のための設計。チケットは閉じない）
- 状態：v0.6（2026-12-28。#825 で K1・K2 を器に載せ替え、12.4〜12.7 の置き場と欄の形をそろえた）。v0.5（2026-12-11。#556 の実装で、12.11 で足した API を 5.1・5.2・8節の本文に揃えた）。v0.4（2026-12-10。#556 で 12節「画面と操作の流れ」を足した）。v0.3（2026-12-05）は PR #322 のコード・臨床安全・セキュリティのレビューの指摘を反映
- リスク区分：A（PM が #273 を `risk:A` に直した。13節）
- 関連するADR：ADR-0002（モジュールの境界）、ADR-0003（業務データモデルが正本）、ADR-0004（医療機関の分離）、ADR-0007（診療支援層の二段の接続、医療機器に当たりうる機能の分離）、ADR-0012（監査のトランザクション）、ADR-0013（DBの利用者と表の権限）、ADR-0014（医療機関ごとの設定）、ADR-0015（行単位のセキュリティ）、ADR-0016（モジュールの一覧と共通部品）。この設計で **ADR-0027**（診療支援層の置き場所と、本体の情報を FHIR の口からだけ読む決まり）を足す
- 材料：実験 E2 の報告（`docs/research/e2-population-management-fhir.md`、とくに 2.5・2.6・2.8・5節）、代表症例 CASE-02（`docs/requirements/representative-cases.md`。PR #316 の版）、比べ方（`docs/requirements/case-comparison.md`。PR #316）、危険事象 HZ-201〜204（`docs/requirements/hazards.md`）、医療機器プログラムの仕分け F-22・F-23・F-25（`docs/research/samd-feature-classification.md`）、`docs/status/decisions.md` の 2026-12-05（#271）の E2-1〜E2-7、#256 のオーナー判断（ADR-0007 の「FHIR / JP Core」に JP Core の外の FHIR R4 本体のリソースを含める）

## 1. 目的と利用場面

構想の中核（Notion 03「患者の継続管理と診療の型」）のうち、「受診の間も管理中の患者を把握し、受診中断の対応候補を見つけ、多職種に割り当て、対応結果を記録する」を、ZERO 本体の予約・検査・処方の機能を待たずに、本体の外から標準の形（FHIR R4）で読む診療支援層として、時間をまたいで一本通す。本体を自作しない道（既存の電子カルテ＋自作の診療支援基盤。Notion 03「将来の利用形態」）でも同じ部品が使えることを、作って確かめる。

| 誰が | いつ・どんな状況で | 何をする |
| --- | --- | --- |
| 医師・看護師（継続管理の担当） | 患者を継続管理の対象にするとき（診察の後など） | 連携元の患者を、管理対象の台帳に登録する。主担当（職員）を決めてもよい |
| 看護師・医事職員（受診の間。外来の合間か終業前に、事務の端末で。急ぎではないが、数日おきに確実に見る） | 対応候補の一覧を開く | 抽出を動かし、どの条件で拾われたか（条件の値を含む）と、最終受診日・予約の経過・担当・連絡の経過を見る。担当のいない候補を自分か他の職員に割り当てる |
| 看護師（担当） | 電話をかけた後 | 連絡の試み（日時・方法・結果・メモ）を追記する。つながらなければ作業は開いたまま残る |
| 看護師（担当） | 休みに入る前 | 自分の開いた作業を別の職員に引き継ぐ（担当を替え、引継ぎのメモを残す） |
| 看護師（引き継いだ担当） | 連絡がつき、患者が予約を取った | 作業を「対応済み（予約あり）」で閉じ、取った予約に結び付ける |
| 医師・看護師 | 患者が他院へ移った・管理をやめる | 作業を閉じ、台帳の登録を終える |
| 集団管理の責任者（医師） | 定期的に | 開いた作業の数、担当のない作業、閉じた後も残っている患者を見る |

使う端末は本体と同じ（ノートPC 1366×768 か 1920×1080、キーボード中心。`docs/specs/ui-guidelines.md` の前提）。画面と操作の流れは、この設計メモの 12節に画面設計担当（`ux-designer`）が足す。

## 2. 関連する要求と、この設計で満たす場所

継続管理の要求（M5 の REQ）はまだない。#273 の受入条件と CASE-02 から、この設計が満たす場所を示す。M5 の要求は、作って分かったことから analyst が書き起こす（11節の申し送り）。

| 出どころ | 内容（要約） | 満たす場所 |
| --- | --- | --- |
| #273 範囲1、CASE-02 | 予定→未受診→抽出→割当→連絡と結果→引継ぎを架空のデータで一本通す | 6節の流れ、9.2 の時間を進める通し試験 |
| #273 範囲2 | 入力は FHIR の形の架空データ。本体の機能を待たない | 4.2 連携元の口（`IClinicalSource`）と、架空の連携元（4.3） |
| #273 範囲3、E2 5節の1 | 割当・連絡の結果・引継ぎは診療支援層自身の保存先に持つ。本体への書き戻しは作らない | 5節の `care` スキーマ。書き戻しは作らない（3節の案の比べ） |
| #273 範囲4、F-23、ADR-0014 | 抽出は事務的な条件に限る。日数は設定の値で既定は「使わない」。どの条件で拾ったかを見せる | 6.2・6.3、7.1 の設定、8.1 `GET /api/care/conditions`、`care.task_trigger` |
| #273 範囲5、HZ-203、E2 S26・S27 | 閉じた作業の後の扱いを決める。割当済みは開いた作業があるときだけ。取り消した作業の後も新しい作業を作れる | 6.4、5.2 の部分一意制約「患者ごと・種類ごとに開いた作業は1つ」 |
| #273 範囲6、E2 2.6節 | 「受診あり」を診療科で絞るか決め、見せる | 6.2 の決定（絞らない。理由と漏れる危険を見せる） |
| #273 範囲7、E2 5節の5 | 作業の種類のコードを受け取り側で確かめる。コードと識別子の名前空間は #307 の正規URLの設定の下に置き、それまでは仮の値 | 7.3 |
| CASE-02-R3 | 拾われた時・条件・条件の値の記録 | `care.task_trigger`、`care.extraction_run` |
| CASE-02-R4・R6 | 割当・引継ぎの記録（誰が・誰に・いつ・メモ）。引継ぎの後に開いた作業は1つ | `care.task_assignment`、5.2 の部分一意制約 |
| CASE-02-R5、REQ-605 の3・4 | 連絡の試みを追記で残す。不通なら開いたまま、何回試したか分かる | `care.contact_attempt`（追記だけ） |
| CASE-02-R7 | 連絡の結果と取った予約が結び付く | `care.task.outcome_appointment_ref`（連携元で同じ患者の予約かを確かめる。6.5） |
| CASE-02-R8・R9、S3 | 閉じた職員・日時、受診の後に候補に出ない、担当のない候補が残らない | 6.4・6.6、8.1 の一覧の絞り込み「担当なし・担当が無効」 |
| CASE-02-S2、HZ-001 | 連絡・予約・作業が同じ読みの別の患者に結び付かない | 5.1 の連携元の患者の鍵、8節のすべての書き込みが `patientKey` を本文に持ちサーバーが照らす（6.5） |
| CASE-02-S4・S5 | 条件が見え、検査値・治療の内容を使わない。条件を設定していなければ何も拾わず、そのことが分かる | 6.2（入力に病名・検査値・処方を入れない）、8.1 の `conditions` の「使っていない」と、設定が読めないときの「読めないため使っていない」の区別（6.1 の1、7.1） |
| 臨床安全レビュー 必須1 | 台帳に載った患者が、連携元で読めない・使われていない・死亡になっても、黙って継続管理から外れない | 5.2 の `care.enrollment.last_source_state`、6.7、8.1 の一覧の「台帳の要確認」の欄 |
| 臨床安全レビュー 必須2、HZ-001・002 | 台帳の登録で、入力した鍵の別の患者を登録しない | 6.5 の登録の前の確かめ（`POST /source-patients/lookup` と、`POST /enrollments` の `confirmedBirthDate` の照らし） |
| セキュリティレビュー 必須1、REQ-203 の5 と同じ決まり | 患者番号（連携元の患者の鍵）を URL・要求のログに出さない | 8.1 の注（患者の鍵で引く読みの口も POST にし、条件を本文に入れる） |
| REQ-701〜704、NFR-016 | 操作ごとの認可、医療機関の分離、操作の記録 | 8.3・8.4、5節（`tenant_id` と行単位のセキュリティ） |

入れないもの（このチケットでは作らない）：本体への書き戻し（Task の作成。ADR-0007 の拡張）、本物の FHIR サーバー・既存の電子カルテへの接続（HTTP の連携元。#308 以降）、自動の定期実行（夜間の抽出）、検査漏れ・治療目標の未達の抽出、優先度の点数、患者への連絡の文面の作成と送信、指標の集計、「次回の目安」による抽出（6.2 の注）、診療科での絞り込み、台帳の登録の画面の患者の検索（9.4）、連携元の EpisodeOfCare の取り込み。

## 3. 比べた案と選んだ理由

### 3.1 診療支援層をどこに置くか（ADR-0027）

| 案 | 中身 | 良い点 | 悪い点 |
| --- | --- | --- | --- |
| A：本体の普通のモジュール | `Zero.Modules.CareSupport` が Patients・Reception などの公開メソッドから患者・受付を読む（ADR-0002 の道） | 一番安い | 本体の内部の型に依存し、既存の電子カルテの上では動かない。#273 の範囲2（FHIR の入力）と ADR-0007 の基本形に合わない |
| B：別のプロセス・別の画面 | 診療支援層を独立したアプリ（自分の認証・医療機関の分離・監査・設定・画面）にし、本体とは HTTP の FHIR だけでつなぐ | 本体からの独立が物理的に示せる | 認証・分離・監査・設定・画面の土台を二重に作る。#273 の入力は架空のファイルで、外との通信も信頼できない入力もまだなく、分ける理由（ADR-0002 の見直す条件）がまだない |
| **C：本体と同じプロセスに載るが、本体の診療のモジュールを参照せず、FHIR の口からだけ読む部品（選ぶ）** | 業務の規則（宿主に依存しない）、FHIR の読みの変換、宿主のモジュール（保存・API・認可・監査）に分ける。共有するのは基盤（Kernel・Audit・Tenancy・Access）だけ | 基盤を作り直さずに済み、本体の画面の土台と通し試験の道具（`web/e2e`、`case-comparison.md`）がそのまま使える。本体の情報は FHIR の口からだけ読むので、連携元を既存の電子カルテに替えても業務の規則は変わらない | 「同じプロセス」なので、権限の分離は宿主の作り（参照の向きの試験とレビュー）に頼る。実在の外部の連携元につなぐときは、読みの部分を別のプロセスに分ける必要がある（3.1 の最後） |
| D：実験のフォルダ（E2 と同じ） | 製品のソリューションの外 | 速い | CI で流れず、医療機関の分離・監査・認可を通らない。製品の形の確かめにならない |

C を選ぶ。決め手は、(1) #273 の確かめたいこと（標準の形だけで、時間をまたいで一本通るか）は読みの口の形で決まり、プロセスの数では決まらないこと、(2) 構成の単純さ（Notion 10 の優先順位）、(3) ADR-0002 の「外部連携・信頼できないファイルの処理は、必要になった時点で独立したプロセスと権限で隔離する」に照らして、#273 の入力（リポジトリの中の架空のファイル）はまだその時点ではないこと。

別のプロセスに分ける時点（ADR-0027 の見直す条件）：実在の外部の連携元（既存の電子カルテ、または本体の FHIR の口を HTTP で読む形）につなぐとき。そのときは、連携元を読む部分（4.2 の口の HTTP の実装）を、外への通信だけを許した別のプロセスと権限に出す。業務の規則と保存先の形は変えない。

### 3.2 ADR-0002 との関係（モジュール境界・DB分離との整合）

申し送りにより、ADR-0002 のどの決まりにどう従い、どこを足したかをここに書く。

| ADR-0002 の決まり | この設計 |
| --- | --- |
| 1つのアプリにモジュールを組み込み、モジュールは独立したプロジェクト | 宿主は `src/Modules/Zero.Modules.CareSupport/`。`Zero.Api` に組み込む。業務の規則と FHIR の変換は、宿主から分けた別のプロジェクト（`src/CareSupport/Zero.CareSupport.Core`、`src/CareSupport/Zero.CareSupport.Fhir`）にする（4.1） |
| 入口は `Add<名前>Module`・`Map<名前>Endpoints`・`MigrateAsync`、それ以外は `internal` | 宿主は `AddCareSupportModule`・`MapCareSupportEndpoints`・`MigrateAsync` だけを公開する。Core と Fhir は宿主からだけ使う型を `public` にする（別のプロジェクトなので）が、宿主以外から参照させない（参照の向きの試験。9.1） |
| DBは1つ、スキーマはモジュールごと、DbContext と移行ファイルと移行の履歴表をモジュールに | スキーマ `care`。`CareSupportDbContext` と移行ファイル、移行の履歴表は `care` に置く。`src/Zero.Api/DatabaseMigrator.cs` に移行を足す |
| 他のモジュールのテーブルを直接読み書きしない | 本体のどのスキーマ（`patients`・`reception`・`records`・`billing_link`）も読まない。スキーマをまたぐ外部キーも張らない（ADR-0016） |
| 他のモジュールの情報は公開した型とメソッドで使う | **足した決まり**：基盤（Kernel・Audit・Tenancy・Access）の公開の口は使うが、**本体の診療のモジュール（Patients・Reception・Records・BillingLink と、今後の処方・検査・予約のモジュール）の公開の口は使わない**。診療の情報は FHIR R4 の読みの口（連携元）からだけ読む（ADR-0007 の基本形。ADR-0027）。患者を指すのも本体の `PatientId` ではなく、連携元の患者の業務上の識別子（5.1） |
| 複数モジュールにまたがるトランザクションは ADR を書く | またがない。診療支援層の書き込みは `care` の表と監査（ADR-0012 の作業の単位の中の監査の書き込み）だけ。連携元の読みは DB のトランザクションの外で先に済ませる（6.1） |
| 外部連携・AI・信頼できないファイルは、必要になった時点で独立したプロセスと権限で隔離する | #273 では外への通信がなく、入力はリポジトリの中の架空のファイル。HTTP の連携元を作るときに分ける（3.1 の最後、ADR-0027） |

医療機関の分離（ADR-0004・0015）：`care` のすべての表に `tenant_id` と行単位のセキュリティをかけ、目録の試験と分離の試験の対象にする。連携元も医療機関ごとに分ける（4.3）。

### 3.3 管理対象の台帳を誰が持つか

| 案 | 良い点 | 悪い点 |
| --- | --- | --- |
| 連携元の EpisodeOfCare を読む（E2 の形） | 台帳の登録の操作が要らない | JP Core に EpisodeOfCare のプロファイルもサーバーの宣言もなく（E2 2.2節）、既存の電子カルテが出す見込みが薄い。本体にも台帳がなく、#308 で本体に台帳を新しく作ることになる。主担当（`careManager`）は連携元の Practitioner で、ZERO の職員に対応づける表が別に要る。`type` の束縛が example で、施設ごとにコードが違いうる |
| **診療支援層が台帳を持つ（選ぶ）** | 連携元の機能に依存しない。台帳は Notion 11 の「患者集団管理：管理対象の患者、担当」で、診療支援層の業務そのもの。主担当を ZERO の職員（`StaffId`）で直接持てる。F-22 の非該当側の条件（医師・施設が登録する台帳）にそのまま合う | 登録の操作（API）を作る。登録で患者を取り違える危険が新しくできる（6.5 の鍵の照らしで守る） |

診療支援層が持つ。#273 の範囲2は入力に EpisodeOfCare を例に挙げているが、範囲2の主旨（FHIR の形の入力で、本体の機能を待たない）は変わらない。連携元が EpisodeOfCare を出す場合に台帳へ取り込む道は、ADR-0007 の基本形の中の追加の入力として後で足せる（10節の未決）。**#308 への影響**：本体は EpisodeOfCare を持たなくてよい（11.2 の一覧で #308 の範囲から外す）。

### 3.4 抽出をいつ動かすか

| 案 | 判断 |
| --- | --- |
| 一覧を開くたびに読むだけで計算し、保存しない | 「いつ・どの条件で拾われたか」（CASE-02-R3）が残らない。採らない |
| 夜間の自動の実行 | 医療機関ごとの実行の主体（システムの利用者）、失敗の知らせ方、監査の主体を決める必要がある。#273 では作らない（10節） |
| **職員の操作で動かす（選ぶ）** | 画面は一覧を開くときに抽出の API を先に呼ぶ（12節で決める）。一覧には最後に抽出した日時と、今日まだ抽出していないことを出す |

### 3.5 作業の重複を防ぐ鍵

| 案 | 判断 |
| --- | --- |
| 予定ごとに作業は1つ（E2） | 取り消した作業に一致して新しい作業が作られない（S26、HZ-203）。採らない |
| 予定ごとに開いた作業は1つ（HZ-203 の対策の文） | 最終受診からの期間の条件には予定がない。同じ患者に別の予定・別の条件で2つの作業が開き、2人が同じ患者に電話しうる |
| **患者ごと・作業の種類ごとに、開いた作業は1つ（選ぶ）** | HZ-203 の不変条件（割当済みは開いた作業があるときだけ、取り消した作業の後も作れる）を満たし、さらに同じ患者への重複の連絡を防ぐ。どの予定・どの条件で拾ったかは作業の「拾った理由」（`care.task_trigger`）に複数持てる |

## 4. 部品と責任

### 4.1 プロジェクトと参照の向き

| プロジェクト | 持つもの | 参照してよいもの |
| --- | --- | --- |
| `src/CareSupport/Zero.CareSupport.Core` | 業務の規則：抽出の判定（6.2・6.3）、閉じた作業の後の扱い（6.4）、事実の指紋（6.4）、型（`SourcePatientKey`・`CareTaskKind` など）。DB・HTTP・FHIR の部品・時刻の取得に依存しない（今日の日付は引数で受け取る） | なし（.NET の標準だけ） |
| `src/CareSupport/Zero.CareSupport.Fhir` | 連携元の口の FHIR R4 の実装：FHIR のリソースを Core の入力（事務的な事実だけ。4.2）に変える。架空の連携元（4.3）。作業を FHIR の Task の形にする変換と、コードの確かめ（7.3） | Core、`Hl7.Fhir.R4`（E1・E2 と同じ版。ADR-0001 の第一候補） |
| `src/Modules/Zero.Modules.CareSupport` | 宿主：`care` スキーマの表と DbContext、API、認可、監査、設定の定義、作業の単位の中の書き込み | Kernel、Audit、Tenancy、Access、Core、Fhir。**Patients・Reception・Records・BillingLink は参照しない** |

- `tests/Zero.Api.Tests/ModuleStructureTests.cs` の許す参照の一覧に上の向きを足し、試験が集めるアセンブリに `Zero.CareSupport.*` を加える（今は `Zero.Kernel` と `Zero.Modules.*` だけを集めている）。本体の診療のモジュールへの参照は、一覧にないので試験が落ちる。
- `Zero.Kernel.Identifiers.PatientId`（本体の患者の内部ID）を、Core・Fhir・宿主のどこでも使わない。宿主のエンティティと API の型に `PatientId` の型の項目がないことを、反射で確かめる試験を足す。
- 依存部品：`Hl7.Fhir.R4` を `Directory.Packages.props` に足す（E1・E2 と同じ 6.9.0。#307 と先に入れた方が足し、もう一方は同じ版を使う）。検証器（`Firely.Fhir.Validation.R4`）と FHIR のパッケージの取得は #273 では入れない（9.5）。

### 4.2 連携元の口（`IClinicalSource`）

診療支援層が本体（または既存の電子カルテ）から読むものは、この口だけを通す。口は Fhir のプロジェクトに置き、FHIR R4 の検索に対応する読み方だけを持つ。

| 読み方 | FHIR の検索（連携元が FHIR サーバーなら） | Core に渡す事実 |
| --- | --- | --- |
| 患者を鍵で引く | `GET Patient?identifier=<system>\|<value>` | 鍵、表示（氏名・カナ・生年月日・性別・患者番号）、電話番号、`active`、`deceased`。一致が0件・2件以上なら「読めない」 |
| 患者の予定 | `GET Appointment?patient=<id>&date=ge<基準日−遡る期間>` | 予定ごとに：業務上の識別子（`Appointment.identifier`。ないときは `id:` を頭に付けた論理ID）、状態、開始日時、取り消しの理由の表示 |
| 患者の受診 | `GET Encounter?patient=<id>&date=ge<基準日−遡る期間>` | 受診ごとに：識別子、状態、区分（`class`）、開始日時、`appointment` の参照 |

- 病名・検査値・処方・観察（Condition・Observation・MedicationRequest など）は口に持たない。読めなければ使えないので、抽出の条件に紛れ込まない（F-23。CASE-02-S4）。→ #562 で、検査の指示の日付・状態と結果の有無だけを読む口（`ReadLabHistoriesAsync`）を足した。検査の値と名前は今後も持たない（`missed-lab-follow-up.md` 4.4、ADR-0060）。
- 遡る期間はコードの定数（400日）にする。最終受診からの期間の条件の値の上限（7.1）より長くし、条件の判定に要る受診が期間の外に落ちないようにする。
- 日時は日本時間の日付に直してから Core に渡す（E2 の S20）。
- 連携元の読みは、作業の単位（DB のトランザクション）の外で、書き込みの前に済ませる。読みの時間の上限は2段にする（どちらも設定ではなく宿主の構成。`docs/specs/fhir-read-batch.md` 8.3）：
  - 1回の口の呼び出し：10 秒（本体の読みの口の側。束なら束の1回）。
  - 抽出の読み全体：30 秒（`ExtractionService.SourceReadDeadline`）。超えたら連携元が読めないとして `source_failed`（途中まで読めた結果を使わない。6.1 の4）。一覧を開いた職員が待つ時間なので、これ以上は延ばさない。
- 抽出は、台帳の患者を束の読み（患者を鍵でまとめて引く・予定と受診をまとめて読む）で読む。1人の患者を読む操作（作業の詳細、登録の前の確かめ、閉じるときの予定の確かめ）は上の表の1件の読みのまま（`fhir-read-batch.md` 5.2・8節）。

- #557 で、似た患者を数える `CountSimilarPatientsAsync`（読みが同じ・生年月日が同じ・両方が同じ人数。本人は除き、数えられなければ `null`）を口に足した（`care-enrollment.md` 4・5節）。

### 4.3 連携元の構成と、架空の連携元

- 連携元は医療機関ごとに1つ。構成（種類、患者番号の識別子の system）は医療機関ごとの配置の構成（`appsettings` の `CareSupport:Sources:<医療機関コード>`）に置き、ADR-0014 の設定の保存先には入れない（URI は自由入力の文字列で、設定の保存先に入れない値のため）。構成のない医療機関では、診療支援層の API は「連携元がない」（8.5 の `care-source-not-configured`）を返し、抽出しない。
- 種類は #273 では `fixture`（架空の連携元）だけ。`fixture` は環境が Development か Testing のときだけ選べ、それ以外では起動時に止める（起動時の確かめと試験。9.1）。
- 架空の連携元は、FHIR の Bundle（JSON）を**厳しい読み方で読み直してから**手元に持ち（E2 の 2.1 の (2)・(3) と同じ）、4.2 の検索を手元でまねる。試験から、リソースの追加・差し替え（予約の取り消し、受診の追加）ができる。
- 架空のデータは `tests/fixtures/care-support/` に置く。氏名は「架空　患者S01」の形、医療機関コードは E1・E2 と同じ実在しない値。

## 5. データモデル（スキーマ `care`）

すべての表に `tenant_id uuid NOT NULL`、行単位のセキュリティ（ADR-0015）、`tenant_id` を先頭にした一意制約・複合の外部キーを持つ。文字列の列には長さの CHECK を付ける。

### 5.1 取り違えると危ない値の型

| 型（Core） | 中身 | DB での表し方 | 守り |
| --- | --- | --- | --- |
| `SourcePatientKey` | 連携元の患者の業務上の識別子（system＋value）。本体の `PatientId` とは別の型 | `patient_key_system text`、`patient_key_value text`（どちらも NOT NULL、長さの CHECK） | 連携元の構成の system と一致しない鍵は受け付けない。書き込みの API は本文の `patientKey` と作業・台帳の鍵を照らす（6.5） |
| `CareTaskKind` | 作業の種類。#273 では `missed_visit_follow_up` だけ | `kind text` ＋ CHECK | FHIR の Coding との変換は 7.3 の1か所 |
| `CareTaskStatus` | `open`・`done`・`cancelled` | CHECK | 状態ごとの列の組を CHECK で守る（5.2） |
| `TaskOutcome` | `appointment_booked`・`transferred`・`unreachable`・`other` | CHECK | `appointment_booked` のときは予定の参照が必須 |
| `ConditionKind` | `appointment_overdue`・`since_last_visit` | CHECK | ― |
| `CareProgram` | 管理の種類。#273 では `diabetes` だけ | CHECK | ― |
| `SourceRef` | 連携元の予定・受診の参照（業務上の識別子か `id:` 付きの論理ID） | `text` ＋ 長さの CHECK | 抽出の根拠と、閉じたときの予定の結び付けにだけ使う |

### 5.2 表

**`care.enrollment`（管理対象の台帳）**

| 列 | 型・制約 |
| --- | --- |
| `id` | `uuid`。主キー `(tenant_id, id)` |
| `patient_key_system`、`patient_key_value` | 5.1 |
| `program` | `CareProgram` |
| `status` | `active`・`ended` |
| `primary_staff_id` | `uuid NULL`（主担当。Access の職員。存在と有効は書き込みのときに Access の公開の口で確かめる。6.8、ADR-0016） |
| `started_at`、`started_by` | NOT NULL |
| `ended_at`、`ended_by`、`end_reason`（`transferred`・`deceased`・`other`）、`end_note` | `status='ended'` のときだけ NOT NULL（CHECK） |
| `identity_birth_date` | `date NULL`。登録のときに職員が確かめ、サーバーが連携元と照らした生年月日（6.5 の `confirmedBirthDate`）。本人を見分けるための照らしの値で、表示には使わない（5.3）。新しい登録では必ず入れる（アプリ。`POST /enrollments` は `confirmedBirthDate` が必須）。NULL はこの列を足す移行より前の登録だけで、`identity_unconfirmed` として扱う（6.7）。#560 の設計（`tenant-export.md` 17.2 の (3)）で足した |
| `last_run_id`、`last_source_state` | `uuid NULL`（外部キー → `care.extraction_run`）、`text NULL`（`readable`・`not_found`・`ambiguous`・`inactive`・`deceased`・`key_system_mismatch`・`malformed`・`identity_mismatch`・`identity_unconfirmed`）。抽出のたびに、作業の有無に関係なく `active` のすべての登録について更新する（6.7）。一度も抽出していない登録は NULL |
| `source_state_since_run_id` | `uuid NULL`（外部キー → `care.extraction_run`）。`last_source_state` が前の値から**変わったとき**（NULL からを含む）だけ、その実行の ID にする。同じ状態が続く間は変えない。「その状態になってから最初の抽出の日」（6.7）は、この実行の `as_of_date` で出す。`last_source_state` が NULL なら NULL（CHECK `(last_source_state IS NULL) = (source_state_since_run_id IS NULL)`） |
| `still_matching_closed_task_id` | `uuid NULL`。最後の抽出で「閉じた後も条件に当たり続けている」と判定したときの、その閉じた作業（6.4）。それ以外は NULL。複合の外部キー `(tenant_id, id, still_matching_closed_task_id)` → `care.task (tenant_id, enrollment_id, id)`（遅らせて照らす）で、**この登録の作業しか指せない**ことを DB が守る（#1019。対応済みであることはアプリだけが守る） |
| `version` | `int`（楽観的な排他。抽出による `last_run_id`・`last_source_state` の更新では上げない。6.6） |

- 部分一意：`(tenant_id, patient_key_system, patient_key_value, program) WHERE status='active'`。
- 一意：`(tenant_id, id, patient_key_system, patient_key_value)`（作業から患者の鍵ごと複合の外部キーで指すため。下の `care.task`）。
- `zero_app` には SELECT・INSERT・UPDATE。履歴は監査に残す（列の値の変化は監査の決まった列には載らないので、登録・主担当の変更・終了は操作の種類で区別する）。

- #557 で足した列：`confirmed_lookup_id`（登録に使った確かめの行。別の患者・別の職員・別の医療機関の行を指せず、1つの確かめは1回だけ使える。書き換えられない）。主担当の変更は `care.enrollment_primary_staff_change`（追記だけ。登録のときの行から残す）に、前・後・変えた職員・日時・登録の版を書く。中身は `care-enrollment.md` 8節。

**`care.extraction_run`（抽出の実行）**

| 列 | 型・制約 |
| --- | --- |
| `id` | `uuid` |
| `run_at`（サーバーの時刻）、`as_of_date`（日本時間の今日）、`run_by`（職員） | NOT NULL |
| `overdue_days`、`since_last_visit_days`、`early_window_days`、`repick_after_close_days` | `int NULL`（そのときの有効な設定の写し。NULL は「使わない」） |
| `failsafe_setting_keys` | `text[] NOT NULL DEFAULT '{}'`（出どころが `SettingSource.FailSafe` だった設定のキー。設定が読めず「使わない」に倒れていたことを残す。7.1） |
| `visit_classes` | `text[]` |
| `outcome` | `completed`・`source_failed` |
| `enrolled_count`、`created_count`、`already_open_count`、`suppressed_count`、`unreadable_count`、`out_of_scope_count`、`not_matching_count` | `int NOT NULL DEFAULT 0` |

- `zero_app` には SELECT・INSERT だけ（追記だけ）。件数の列も、あとから UPDATE しない。
- **この表を指す外部キー**（`care.task.created_by_run_id`・`care.task.last_run_id`・`care.enrollment.last_run_id`・`care.enrollment.source_state_since_run_id`）は **`DEFERRABLE INITIALLY DEFERRED`** にする（v0.3。コードレビュー 推奨1）。抽出の書き込み（6.1 の6）は、作業を `ON CONFLICT DO NOTHING` で入れた結果を見てから件数が決まるので、実行の行はトランザクションの最後に、決まった件数で1度だけ INSERT する。外部キーをすぐ照らすと、実行の行より先に入れた作業で違反になる。遅らせても照らすのはコミットのときで、実行の行のない作業・登録はコミットできない（守りは弱まらない）。比べたもう一つの案「実行の行を先に件数0で入れ、件数の列だけ UPDATE を許す」は、追記だけの表に例外を作り、`zero_app` に列単位の UPDATE を与えることになる（ADR-0013 の表の権限で「追記だけ」と言い切れなくなる）ので選ばなかった。EF Core は遅らせる外部キーを作れないので、移行ファイルに SQL で書き、目録の試験で `condeferrable`・`condeferred` を確かめる（9.1）。

**`care.task`（作業）**

| 列 | 型・制約 |
| --- | --- |
| `id` | `uuid` |
| `kind` | `CareTaskKind` |
| `enrollment_id` | ― |
| `patient_key_system`、`patient_key_value` | 台帳と同じ値。複合の外部キー `(tenant_id, enrollment_id, patient_key_system, patient_key_value)` → `care.enrollment (tenant_id, id, patient_key_system, patient_key_value)` で、DB が台帳と同じ鍵であることを守る |
| `status` | `CareTaskStatus` |
| `assignee_staff_id` | `uuid NULL`（今の担当。`status='open'` で NULL は「担当なし」） |
| `created_at`、`created_by_run_id` | NOT NULL（外部キー → `care.extraction_run`。遅らせて照らす。`care.extraction_run` の注） |
| `fact_fingerprint` | `text NOT NULL`（**作ったとき**の事実の指紋。閉じたときには取り直さない。6.4） |
| `outcome`、`outcome_appointment_ref` | `status='done'` のときだけ `outcome` が NOT NULL。`outcome='appointment_booked'` のときだけ `outcome_appointment_ref` が NOT NULL |
| `cancel_reason`（`created_in_error`・`duplicate`・`other`） | `status='cancelled'` のときだけ NOT NULL |
| `closed_at`、`closed_by`、`close_note` | `status='open'` なら NULL、それ以外なら `closed_at`・`closed_by` が NOT NULL。`outcome='declined'` なら `close_note` が NOT NULL（CHECK `ck_task_note_required`）。「その他」の閉じ方・取消のメモ必須は DB の CHECK にせず、サーバーで確かめる（12.11 の7） |
| `last_run_id`、`last_match_state`（`matching`・`no_longer_matching`・`out_of_scope`・`unreadable`） | 抽出のたびに開いた作業について更新する（6.6）。この更新では `version` を上げない |
| `version` | `int` |

- **部分一意：`(tenant_id, patient_key_system, patient_key_value, kind) WHERE status='open'`**（3.5。HZ-203）。
- 一意：`(tenant_id, id)` に加え、拾った理由・割当・連絡から作業を指すための `(tenant_id, id)` の複合の外部キーを受ける。台帳の `still_matching_closed_task_id` が同じ登録の作業だけを指すための一意 `(tenant_id, enrollment_id, id)` も置く（#1019）。
- 閉じた作業（`done`・`cancelled`）は開いた状態に戻さない。宿主の更新の文は `WHERE status='open'` を必ず付け、DB でも、閉じた行の更新を拒むトリガーを置く（`zero_app` に UPDATE を与えるので、表の権限だけでは守れない）。
- `zero_app` には SELECT・INSERT・UPDATE。DELETE は与えない。

**`care.task_trigger`（拾った理由。作るときに書き、変えない）**

| 列 | 型・制約 |
| --- | --- |
| `task_id`、`seq` | 主キー `(tenant_id, task_id, seq)` |
| `condition_kind` | `ConditionKind` |
| `reference_basis` | `appointment`（C1 の基準の予定）・`last_visit`（C2 の最後の受診）・`no_visit_in_lookback`（C2 で、遡る期間の中に数える受診がない。6.3） |
| `reference_ref` | `SourceRef NULL`。`reference_basis` が `appointment`・`last_visit` のときだけ NOT NULL（CHECK） |
| `reference_date` | `date NOT NULL`（予定の日・最後の受診の日。`no_visit_in_lookback` のときは遡る期間の始まりの日。日本時間） |
| `threshold_days` | `int NOT NULL CHECK (threshold_days > 0)` |
| `elapsed_days` | `int NOT NULL CHECK (elapsed_days >= threshold_days)`（`no_visit_in_lookback` のときは遡る期間の日数。画面では「400日以上」と出す） |
| CHECK | `(condition_kind='appointment_overdue') = (reference_basis='appointment')` |
| `as_of_date` | `date NOT NULL` |

- `zero_app` には SELECT・INSERT だけ。

**`care.task_assignment`（割当と引継ぎの履歴。追記だけ）**

| 列 | 型・制約 |
| --- | --- |
| `id`、`task_id` | ― |
| `from_staff_id` | `uuid NULL` |
| `to_staff_id` | `uuid NOT NULL` |
| `kind` | `assign`（担当なしから）・`handoff`（担当から担当へ）・`auto`（抽出のときに主担当へ） |
| `memo` | `text NULL`（引継ぎのメモ。長さの CHECK） |
| `changed_at`、`changed_by` | NOT NULL |

- `CHECK ((kind='handoff') = (from_staff_id IS NOT NULL))`。
- `care.task.assignee_staff_id` は、同じトランザクションでこの表の最後の行の `to_staff_id` に合わせる（食い違わないことを試験で確かめる）。
- `zero_app` には SELECT・INSERT だけ。

**`care.contact_attempt`（連絡の試みと、その誤記の印。追記だけ）**

| 列 | 型・制約 |
| --- | --- |
| `id`、`task_id` | 複合の外部キー `(tenant_id, task_id)` → `care.task`。一意 `(tenant_id, task_id, id)`（誤記の印が同じ作業の行だけを指すため） |
| `entry_kind` | `attempt`（連絡の試み）・`retraction`（前の試みが誤記だという印） |
| `client_request_id` | `uuid NOT NULL`、一意 `(tenant_id, client_request_id)`（二重送信の防止。再送の照らしは 8.2） |
| `attempted_at` | `timestamptz NULL`（職員が入れる、試みた日時。記録した日時より後は拒む） |
| `method` | `phone`・`letter`・`in_person`・`other`、NULL 可 |
| `result` | `reached`・`not_reached`・`message_left`・`wrong_number`・`other`、NULL 可 |
| `note` | `text NULL`（長さの CHECK）。`retraction` のときは誤記の理由で NOT NULL（空白だけも拒む） |
| `entered_in_error_of` | `uuid NULL`。複合の外部キー `(tenant_id, task_id, entered_in_error_of)` → `care.contact_attempt (tenant_id, task_id, id)`。**同じ作業の行しか指せない** |
| `recorded_at`、`recorded_by` | NOT NULL |

- 種類ごとの列の組（CHECK）：`attempt` は `attempted_at`・`method`・`result` が NOT NULL で `entered_in_error_of` が NULL。`retraction` は `entered_in_error_of`・`note` が NOT NULL で `attempted_at`・`method`・`result` が NULL。
- `CHECK (entered_in_error_of <> id)`。部分一意 `(tenant_id, entered_in_error_of) WHERE entered_in_error_of IS NOT NULL`（同じ試みに2度印を付けない）。
- 印の先が `retraction` の行であること（誤記の印の誤記）は、INSERT のトリガーで拒む（外部キーでは種類を照らせないため）。印を誤って付けたときは、同じ試みをもう一度 `attempt` として記録し直す。
- `zero_app` には SELECT・INSERT だけ。閉じた作業には `attempt` を追記できない（宿主で確かめ、トリガーでも拒む）。**`retraction`（誤記の印）は閉じた作業にも追記できる**（v0.3。臨床安全レビュー 推奨1）。別の患者の作業に「つながった」と書いて閉じた後に気づいても、理由・操作者・時刻つきで訂正できないと、誤りが正しい記録のまま残る（電子保存の訂正の扱い）。印は作業の行を変えない（状態・結果・`version` はそのまま。閉じた作業を開き直さない決まりは保たれる）。トリガーは「作業が閉じていて、入れる行が `attempt`」のときだけ拒む。閉じた後に付いた印が次の抽出に与える影響は 6.4。
- 一覧と詳細の「連絡の回数と最後の結果」は、印の付いた試みと印の行を数えない（印の付いた試みは、詳細に、誤記の印の帯（理由・印を付けた職員と日時）つきで出す。打ち消し線は使わない。12.7）。

### 5.3 持たないもの

- 連携元の患者の氏名・カナ・生年月日・電話番号は保存しない（毎回連携元から読む。ADR-0003 の「二重の正本を持たない」）。保存するのは鍵と、判断の根拠にした日付（`care.task_trigger`）と、登録のときに確かめた生年月日（`care.enrollment.identity_birth_date`）だけ。この生年月日は「登録のときにこの鍵が指していた人」の照らしの値で、画面にも応答にも患者の生年月日として出さず、連携元の値が変わっても書き換えない（正本は連携元のまま。二重の正本にならない）。足した理由は、鍵（患者番号）が後から別の人を指すようになったこと（取り込み先の連携元の構成が元と別の実体を指す、連携元での番号の付け直し・使い回し）に、鍵だけでは気づけないため（`tenant-export.md` 17.2 の (3)、HZ-313）。
- 連携元が読めないときの一覧は、鍵（患者番号）だけを出し、氏名を出さない（8.1）。

## 6. 振る舞い

### 6.1 抽出の流れ（`POST /api/care/extraction-runs`）

1. 有効な設定を、値と出どころ（`SettingSource`。`docs/specs/tenant-settings.md` 4.4）の組で読む（7.1）。出どころが `FailSafe` の設定のキーは `failsafe_setting_keys` に残し、応答と `GET /conditions` で「設定が読めないため、いまは〜で拾っていない」と、「設定していない」とは別の文で出す。条件が2つとも「使わない」なら、読みをせずに `outcome=completed`・件数0の実行を記録し、応答に、設定していないなら「条件が設定されていないので拾っていない」、読めないなら「設定が読めないため、何も拾っていない」を返す（CASE-02-S5。読めないことを「設定していない」と見せない）。この実行では、台帳の登録の `last_source_state`・`source_state_since_run_id` も作業の `last_match_state` も更新しない（連携元を読んでいないので、状態を決められない。前の状態が残り、「台帳の要確認」の欄から消える側には倒れない）。
2. 台帳の `active` の登録を読む（DB）。
3. 登録ごとに、連携元から患者・予定・受診を読む（DB のトランザクションの外。4.2）。患者が「読めない」（0件・2件以上・形が不正、鍵の system が今の構成と違う）なら、その登録は `unreadable` として数え、作業を作らず、閉じもしない。その患者の予定・受診の記録の形が不正（参照の値が 5.1 の形に合わない、状態が読めない）なときも同じで、その登録の `last_source_state` を `malformed` にし、ほかの登録の判定は続ける（1件の記録の崩れで抽出全体を止めない。4 の「連携元そのものが読めない」とは分ける。#335 のコードレビュー必須1）。読めない・使われていない・死亡の登録は、作業の有無に関係なく、登録ごとに状態を残して一覧に出す（6.7）。
4. 連携元そのものが読めない（接続できない、時間切れ、応答の形が不正）なら、**途中まで読めた結果も使わず**、`outcome=source_failed` を記録して 503 を返す。読めなかった患者を「受診あり」や「対象外」に数えない。登録の状態・作業の印も更新しない（1 と同じ理由）。
5. Core が登録ごとに判定する（6.2・6.3・6.4）。
6. 1つの作業の単位（ADR-0012）で：まず 7 のロックを取る。新しい作業を `INSERT … ON CONFLICT DO NOTHING`（部分一意に当たる）で入れ、入らなかったら拾った理由も入れず `already_open` に数える（一意制約の違反を例外で受けると PostgreSQL ではトランザクション全体が止まり、1件当たっただけで抽出全体が失敗するため）。入った作業に拾った理由を INSERT、主担当がいて有効なら `auto` の割当を INSERT、開いた作業の `last_run_id`・`last_match_state` を `WHERE status='open'` つきで更新（`version` は上げない。6.6）、`active` の登録の `last_run_id`・`last_source_state` を更新し、状態が変わった登録だけ `source_state_since_run_id` も更新（6.7）、最後に件数の決まった実行の行を INSERT（実行の行を指す外部キーは遅らせて照らすので、この順で入る。5.2）、監査を書く。
7. 同じ医療機関の抽出は同時に1つだけ。6 の書き込みのトランザクションの最初に `pg_try_advisory_xact_lock`（医療機関のIDから作る鍵）を取り、待たずに取れなければ何も書かずに 409 `extraction-in-progress` を返す。ロックを書き込みのトランザクションの中だけで取るのは、連携元の読み（時間がかかりうる）の間に DB の接続とロックを持ち続けないため。同時に2つの抽出が読みまで進んでも、書くのは先にロックを取った方だけで、読みは書き込みをしないので無駄になるだけで害はない。

### 6.2 判定に使う事実と「受診あり」

- 患者の除外：`active=false`、`deceased` がある、台帳が `ended`。
- **数える予定**：状態が `proposed` 以外で、`cancelled`・`entered-in-error` でないもの（`pending`・`booked`・`arrived`・`checked-in`・`fulfilled`・`noshow`）。来院せず（`noshow`）は数える（HZ-201、E2 の (a)）。
- **数える受診**：状態が `arrived`・`triaged`・`in-progress`・`onleave`・`finished` で、区分が設定 `care.visit_classes`（既定は外来 `AMB` だけ）に入る Encounter。誤登録（`entered-in-error`）・取り消し（`cancelled`）は数えない（E2 の S13）。
- **予定を果たした受診**：その予定を `Encounter.appointment` で参照する数える受診があるか、予定の日から「前倒しの許容」（設定。既定は使わない＝0日）を引いた日以後に始まった数える受診がある。予定が `fulfilled` でも、果たした受診がなければ果たしていないとする（E2 の S21。食い違いとして一覧に印を出す）。
- **診療科（`Encounter.serviceType`）では絞らない（決定）**。理由：(1) JP Core 1.2.0 の Encounter で `serviceType` が日本の診療科のコードに束縛されているか、連携元が必ず送るかを確かめていない【要確認】ので、絞ると送らない連携元で受診がすべて数えられなくなる、(2) 本体の診療科のマスタ（M3）がまだなく、設定の選択肢（列挙）を決められない。**このため、予定の日の後に別の用件・別の診療科で受診した患者は「受診あり」になり、継続受診が途切れていても拾えない。同じく、別の用件・別の診療科の先の予約があると「先の予定あり」になり、C1・C2 のどちらにも当たらない**（予定の側も診療科で絞らないため）。これは抽出から漏れる危険として、条件の表示（8.1 の `conditions` の `limitations`）に常に出し、`hazards.md` への追加を analyst に申し送る（11.1）。絞り込みは、本体の診療科のマスタと #308 の `serviceType` の変換が決まった後に、別のチケットで足す（10節）。
- 抽出の判定は、上の事実（日付・状態・区分・参照）だけで行う。病名・検査値・処方・年齢・性別は判定に使わない。

### 6.3 抽出の条件（どれも事務的な条件。F-23）

| 条件 | 拾うとき | 設定 |
| --- | --- | --- |
| C1 予定の超過（`appointment_overdue`） | 今日より後に数える予定がなく、最後の数える予定が果たされておらず、その予定の日から今日まで `care.extraction.overdue_days` 日**以上**たった | 日数。既定は使わない |
| C2 最終受診からの期間（`since_last_visit`） | 今日より後に数える予定がなく、**今日来るはずの予定**（下）もなく、最後の数える受診から今日まで `care.extraction.since_last_visit_days` 日**以上**たった。遡る期間（4.2 の400日）の中に数える受診がなければ、少なくとも400日たったとみなし、すぐに拾う（設定の上限は365日なので必ず当たる。理由は「400日以内に受診なし」） | 日数。既定は使わない |

- **3つ目の条件**（次回の目安の後に予約がない）は、`next-visit-follow-up.md` 5.1・5.2 で決めた（C4 `next_visit_unbooked`。設定は `care.extraction.next_visit_overdue_days`。#561 で実装した）。検査の結果なし（C3。#562）は別の種類の作業で、`missed-lab-follow-up.md`。
- **今日来るはずの予定**（C2 だけに使う。#1177）：開始の日（日本時間）が今日の「数える予定」（6.2）のうち、来院せず（`noshow`）でないもの。1つでもあれば、C2 では拾わない。
  - 理由：前は今日の予約を先の予定に数えず、朝に一覧を開くと、その日に来る患者の作業ができていた。架空の100人で C2 を42日にすると、8週・12週ごとの66人が当たった（報告 `care-followup-through-report.md` 2.3節）。
  - 時刻を過ぎても、その日のうちは拾わない。抽出は日付で判定していて、時刻で切ると、遅れて来る患者や待っている患者の作業ができるため。見つけるのが遅れるのは最大1日。
  - 来院・受付済み・受診済みの印だけで、受診の記録がまだない予定も含める。受診の記録ができなければ、翌日に拾う。
  - 来院せず・取り消し・誤登録・仮の予定（`proposed`）・空き待ち（`waitlist`）は含めない。その日のうちに拾う。その予約で来ることはなく、取り直していない患者を拾えるのは C2 だけのため（HZ-202）。
  - 来なかった患者は、予約の状態が何のままでも、翌日に拾う。当日に誰も一覧を開かなくても同じ。
  - C1 と C4 の規則は変えない。C1 は、今日の予定が「最後の数える予定」になって日数が数え直しになるので、もともと拾わない。C4 は `next-visit-follow-up.md` 5.1 の3のまま。
  - 開いた作業の印と「閉じた後も」の欄での扱いは、`next-visit-follow-up.md` 5.4〜5.7。
- 経過日数は日本時間の日付の差で数える。「以上」とする（E2 の実験は「超える」だった。画面に「N日以上」と出すので、文言と判定を一致させる）。
- C1 は、予定を取り消して取り直していない患者（E2 の S10）と次の予定を立てていない患者（S25）を拾えない。C2 がそれを拾う（HZ-202、E2 の (b)）。C2 を使わない設定のままなら拾えないので、そのことを条件の表示に出す（8.1）。
- 1人の患者が C1 と C2 の両方に当たれば、1つの作業に理由を2行持つ。
- 遡る期間の中に受診がない患者の基準日を台帳に登録した日にしない（v0.1 から変えた）：2年前が最後の受診の患者を今日登録すると、拾うのが設定の日数だけ遅れ、理由も「受診なし」と読めて、長く途切れていたことが伝わらないため（臨床安全・コードのレビューの推奨5）。初めての受診の前に登録した患者も、登録の直後に拾われる。これは拾いすぎの側で、職員が確かめて閉じる。
- **CASE-02 の固定する条件との違い**：CASE-02 は「次回の目安の日を過ぎて14日」の条件を使うが、次回の目安（REQ-512）は FHIR の入力（4.2）にない。この設計では「次回の目安」の条件を作らず、CASE-02 は **C2 を42日**（D0 の最終受診から、目安の28日＋14日）にして当てる。目安の日が患者ごとに違う（4週ごと・8週ごと）場合、1つの日数の C2 は、間隔の長い患者を早く拾い、短い患者を遅く拾う。この限界は報告に書き、目安を FHIR でどう表すか（CarePlan の activity か、`proposed` の Appointment か）は別のチケットの調べにする（10節）。CASE-02 の版を上げて条件を書き換えるよう analyst に申し送る（11.1）。

### 6.4 閉じた作業の後の扱い（S26・S27。HZ-203）

**事実の指紋**：患者ごとに「最後の数える受診の参照」と「最後の予定（状態を問わない）の参照と状態」をつないだ文字列。「最後」は開始日時（日本時間）の遅い順で決め、同じ開始日時なら参照（`SourceRef`）の文字列の順の大きい方とする。受診・予定がなければその部分は空の印にする。作業を**作るとき**に `fact_fingerprint` に残し、閉じたときには取り直さない。

次の抽出の指紋は、**同じ台帳の登録（`enrollment_id`）・同じ種類の一番新しい閉じた作業の、作ったときの指紋**と比べる（#1019 で「同じ患者」から「同じ登録」に絞った。下の「登録し直した患者」）（v0.1 の5.2と6.4の食い違いを、作ったときの指紋に揃えた）。作ってから閉じるまでの間に事実が変わっていれば（予約を取ったが、取り消した、など）、閉じた直後の抽出で「違う」になり新しい作業ができる。これは拾い直す側（安全な側）に倒れる。閉じる操作のたびに連携元を読む必要がなく、連携元が読めないときに `other` で閉じる道（6.5）でも指紋が決まる。

| 前の作業（同じ登録のもの）の閉じ方 | 次の抽出で同じ患者が条件に当たったとき |
| --- | --- |
| 取消（`cancelled`。誤って作った、重複など） | **すぐに新しい作業を作る**。取消は「その患者に対応が要らない」という意味を持たない（HZ-203、S26） |
| 対応済み（`done`）で、事実の指紋が前の作業を作ったときと**違う**（新しい予定ができた、予定の状態が変わった、新しい受診があった） | 新しい作業を作る。CASE-02-v4（取った予約にまた来なかった）はこれに当たる |
| 対応済みで、事実の指紋が前の作業を作ったときと**同じ**（電話がつながらないまま閉じた、など） | `care.extraction.repick_after_close_days`（既定は使わない）を使っていて、閉じてからその日数以上たっていれば、新しい作業を作る。使っていないか日数に満たなければ作らず、**「閉じた後も残っている患者」として数え、一覧に別の欄で出す**（S27 を黙って落とさない） |

- **閉じた後に誤記の印が付いた対応済みの作業**（印の `recorded_at` が作業の `closed_at` より後。5.2）は、取消と同じ扱いにする：次の抽出で条件に当たれば、指紋が同じでも、`repick_after_close_days` を待たずに新しい作業を作る（v0.3）。閉じた判断が、誤記だった連絡（例：別の患者に「つながった」）に基づいていたかもしれないため、拾い直す側に倒す。閉じた作業の行と結果は変えない。
- **登録し直した患者**（台帳の登録を終えて、もう一度登録した。#1019）：前の登録の閉じた作業は、いまの登録の抑え・「閉じた後も」に使わない。前の登録で対応済みにしていて事実の指紋が同じでも、条件に当たれば一度は新しい作業を作る。登録し直すのは管理を始め直すことで、前の登録で「他院へ移った」などで閉じた判断を引き継ぐと、戻ってきた患者を漏らすため。新しい登録の作業を閉じた後は、上の表のとおり抑える。前の登録の**開いた**作業が残っている間は、部分一意（患者・種類ごとに1つ）で新しい作業を作らず、それを閉じた後の抽出で作る。受け入れること：前の登録で対応したばかりの患者を、登録し直した直後にもう一度拾うことがある（漏らすより、もう一度見るほうに倒す）。検査漏れの側（`missed-lab-follow-up.md` 5.3）と同じ決め方。
- **管理の種類（`program`）を2つ目に増やすとき**：閉じた作業は登録ごと、開いた作業は患者・種類ごとに数えるので、1人が2つの有効な登録を持つと、一方の登録の作業を閉じた次の抽出で、もう一方の登録に閉じた作業がないため、対応した直後にもう一度拾う。いまは `diabetes` だけで起きない。増やすチケットで決める（PR #1050 のコードの推奨 R2）。
  - 直す前は、最後の閉じた作業を患者の鍵だけで選んでいたので、登録し直した登録の「閉じた後も」が前の登録の作業を指し、取り込みの規則 `care.still_matching_task_mismatch` で書き出し全体を戻せなかった。直す前のデータの扱いは `tenant-export.md` 17.12。
- **次回の目安の条件**では、指紋の代わりに目安の組で決める。「閉じた後も」の欄の決め方も、受診中断の全部の作業で変わる（`next-visit-follow-up.md` 5.3・5.6。#561 で実装した。C1・C2 の拾い直しはこの節のままだが、比べる「一番新しい閉じた作業」は、C1・C2 の理由を1つでも持つものに限る。次回の目安だけで拾って閉じた作業は、受診の途切れを抑えない。HZ-251）。
- 割当済みと判定するのは、開いた作業があるときだけ（部分一意。3.5）。
- 開いた作業がある患者は、条件に当たり続けても新しい作業を作らない（`already_open`）。

### 6.5 患者の鍵の照らし（取り違えの防止。CASE-02-S2、HZ-001）

- 作業・台帳に書き込むすべての API は、本文に `patientKey`（system・value）を持つ。サーバーは、対象の作業・台帳の鍵と一致しなければ 409 `patient-mismatch` で拒み、拒んだことを監査に残す（本体の記録の画面と同じ守り方。`docs/specs/visit-flow.md` 7.2）。二重送信の再送の道（8.2 の `POST /tasks/{id}/contacts` など）も、この照らしを省かない。
- 連絡の誤記の印は、同じ作業の試みしか指せない（5.2 の複合の外部キー）。URL の作業と本文の鍵が合っていても、別の作業（別の患者）の試みは 404 で拒む。
- **台帳の登録の前の確かめ（v0.2 で足した）**：連携元の患者番号には、本体の検査用の数字（ADR-0022）のような打ち間違いの守りがあるとは限らない。そこで登録は2段にする。(1) `POST /source-patients/lookup`（8.1。鍵は本文に入れ、URL に出さない）で、連携元の鍵の患者を引き、表示（氏名・カナ・生年月日・性別・患者番号）と、すでに台帳にあるかだけを返す。何も書かず、引いたことを監査に残す。(2) `POST /enrollments` は本文に、(1) で見た生年月日を `confirmedBirthDate` として持つ。サーバーは連携元を引き直し、鍵の患者がちょうど1人いて、`active` で死亡でなく、生年月日が `confirmedBirthDate` と一致するときだけ登録を作る。一致しなければ 409 `patient-confirmation-mismatch` で何も書かない。この照らしで止まるのは、(1) と (2) の間に連携元の患者が入れ替わった・使われなくなった場合である。鍵を打ち間違えて別の患者を引いた場合は、(2) で送るのもその別の患者の生年月日（(1) で見た値）なので、ここでは止まらない。打ち間違いへの守りは、画面に出た氏名・生年月日・患者番号を職員が読んで気づく確かめの画面の操作だけで、生年月日が同じ別の患者ではそれも働きにくい（REQ-801 の1〜3、HZ-214・HZ-215。PR #565 の臨床安全レビュー必須1で直した。11.1 の申し送り）。登録の応答にも連携元の表示を返す。
- 確かめの画面の手順（(1) の表示を職員が見て確かめてから登録の操作をする流れ）は 12節と、台帳の登録の画面のチケット（10節）で決める。それまでは `POST /enrollments` を、画面からは呼ばず、試験と e2e の準備（数えない）からだけ使う（9.4）。→ #557 で画面を作り、登録は確かめの行（`lookupId`）と、職員が見た5項目を求める形に変えた（`care-enrollment.md` 6節。上の (1)(2) の「生年月日だけを照らす」は前の形で、今は5項目すべてを、確かめた職員と患者の鍵と一緒に照らす）。画面からも呼ぶ。
- 「対応済み（予約あり）」で閉じるときの予定の参照は、連携元でその予定を読み、(1) 予定の患者が作業の患者と同じ鍵の患者である、(2) 状態が `pending`・`booked`、(3) 開始が今日以後、をすべて満たすときだけ受け付ける。満たさなければ 409 `appointment-not-for-patient` か 422 `appointment-not-bookable`。連携元が読めなければ 503（`other` で閉じる道は残る）。
- 担当（割当・引継ぎの先）は、同じ医療機関の有効な職員で、作業を扱う操作（8.3）を持つ職員だけ（Access の公開の口 `CanStaffPerformAsync` で確かめる。6.8）。

### 6.6 開いた作業の見え方

抽出のたびに、開いた作業ごとに `last_match_state` を更新する。作業は自動では閉じない（閉じた理由と職員が残らない閉じ方を作らない）。

| 状態 | 意味 | 一覧の印 |
| --- | --- | --- |
| `matching` | まだ条件に当たる。または、いまの条件には当たらないが、拾った理由が残っている（#561） | なし。拾った理由だけが残っているとき・受診だけがあったときは、そのことを文で出す（`next-visit-follow-up.md` 7.3） |
| `no_longer_matching` | いまの条件に当たらず、拾った理由も残っていない（先の予定ができた・受診があった・目安が変わったか取り除かれた・予定が直された） | 「条件に当たらなくなった」。文は、先の予定か作業の後の受診を抽出が確かめたかで分ける（`next-visit-follow-up.md` 7.3）。職員が確かめて閉じる |
| `out_of_scope` | 台帳が終わった・患者が死亡・記録が使われていない | 「管理対象から外れた」 |
| `unreadable` | 連携元で患者を読めない | 「連携元で患者を読めない」 |

- **#561 で変えた**：`matching` に「拾った理由がまだ残っている」を足し、条件を使わなくした・日数を延ばしただけでは `no_longer_matching` にしない。「受診を確かめた」で閉じられるかは、印とは別の値（`visit_or_booking_found`）も見て、`visitConfirmable` で返す（`next-visit-follow-up.md` 5.4・5.5）。
- 抽出による `last_run_id`・`last_match_state` の更新では、作業の `version` を上げない。一覧を開くたびに抽出を動かす（3.4）ので、上げると、引継ぎ・閉じる操作が他の職員の抽出で頻繁に `version-conflict` になるため。`version` は職員の書き込み（割当・引継ぎ・閉じる・取消）でだけ上げ、抽出の更新は `WHERE status='open'` だけを条件にする（閉じる操作と同時に走っても、閉じた行は書き換えない）。

担当が退職・無効になった開いた作業は、一覧の「担当なし・担当が無効」の絞り込みに出す（CASE-02-R9・S3）。「無効」の判定は Access の公開の口（6.8）で行う。利用者の無効化（#84）がまだないので、#273 の時点の「無効」は「いまの医療機関の職員でない」か「作業を扱う操作（`care.task.handle`）を持たない」だけで、退職・無効化した職員の絞り込み（CASE-02-R9・S3 の本来の場面）は #84 に依存する。

### 6.7 台帳の登録の、連携元での状態（臨床安全レビュー 必須1）

台帳に載っている患者が、連携元で読めない（患者番号の患者が0件・2件以上。既存の電子カルテでの患者の統合や番号の付け直し）、使われていない（`active=false`。統合で消える側の記録に多い）、死亡、鍵の system が今の構成と違う、のどれかになると、条件の判定ができないか、対象外になる。開いた作業がなければ作業の印（6.6）にも出ないので、v0.1 では件数（`unreadable_count`）にしか出ず、誰なのかが見えないまま継続管理から外れた。台帳に載せたことが、かえって「管理中」という安心材料になる。

- 抽出のたびに、`active` のすべての登録について `care.enrollment.last_source_state` を更新する（5.2）。作業の有無に関係ない。
- `readable` 以外の登録は、`GET /tasks` の別の欄「台帳の要確認」に、登録ごとに出す：患者番号（読めないときは氏名を出さない。5.3）、状態（「連携元で患者が見つからない」「連携元で同じ番号の患者が複数いる」「連携元で使われていない記録」「連携元で死亡」「連携元の構成と番号の種類が違う」）、その状態になってから最初の抽出の日（`source_state_since_run_id` の実行の `as_of_date`。5.2。何か月も放っておかれた登録を見分けるため）、主担当、開いた作業があればその作業。
- 職員がする対処：連携元で確かめ、正しい鍵で登録し直して古い登録を終える（`end`。理由 `other`、メモ必須）、死亡なら理由 `deceased` で終える。この欄から登録が消えるのは、登録を終えるか、次の抽出で `readable` に戻ったときだけで、黙って消えない。
- **本人の照らし（#560 の設計で足した）**：連携元から患者を読めたとき（ちょうど1人）、その生年月日を登録の `identity_birth_date` と比べる。違えば `identity_mismatch`（「連携元の患者の生年月日が、登録のときに確かめた日と違う（別の人を指している可能性）」）、登録に値がなければ `identity_unconfirmed`（「登録のときの本人の確かめの記録がない」）とし、`readable` にしない。抽出ではその登録を `unreadable` と数え、作業を作らず、閉じもしない。抽出のときだけでなく、`GET /tasks`・`GET /tasks/{id}`・`POST /enrollments/search` で連携元を読むたびに同じ照らしをし、合わなければ `patient.readable=false`・`unreadableReason=identity-mismatch`（または `identity-unconfirmed`）として、氏名・カナ・電話番号・予定・受診を返さない（12.11 の8。取り込みの直後、最初の抽出より前に作業を開いても、別の人の氏名・電話番号が出ない）。`POST /enrollments/search` は患者の表示をもともと返さないので、照らした結果の状態だけを `currentSourceState` で返す形にする（#557 で決めた。`care-enrollment.md` 6.3。実装は M5-03）。職員がする対処は上と同じ（連携元で確かめ、正しい鍵で登録し直して古い登録を終える。生年月日の訂正が連携元であったときも登録し直す）。止まらないのは、別の人の生年月日がたまたま同じときだけ（`tenant-export.md` 17.10 の4）。
- 責任者（医師）向けの数（8.1 の `GET /conditions` の最後の抽出の件数）にも、この欄の件数を出す。
- 死亡も出すのは、台帳を終える操作（理由 `deceased`）が要り、連携元の死亡の記録の誤りに気づく機会にもなるため。

### 6.8 Access に足す公開の口（ADR-0016 の基盤の公開の口）

今の `IStaffDirectory` は医師を確かめる口しか持たない。診療支援層が要る次の口を、Access に足す（Access の変更として、実装の PR に含める）。

| メソッド | 使う場所 |
| --- | --- |
| `Task<bool> CanStaffPerformAsync(StaffId staff, Operation operation, CancellationToken ct)`：いまの医療機関の職員で、その操作を持つか（#84 の後は、無効の職員は false） | 割当・引継ぎの先（6.5）、主担当の設定、抽出のときの `auto` の割当 |
| `Task<IReadOnlyList<StaffSummary>> ListStaffWithOperationAsync(Operation operation, CancellationToken ct)` | 担当の候補の一覧（12節の画面） |
| `Task<IReadOnlyDictionary<StaffId, bool>> GetStaffOperationStatesAsync(IReadOnlyCollection<StaffId> staff, Operation operation, CancellationToken ct)` | 一覧の「担当が無効」の印（まとめて引き、行ごとに問い合わせない） |

- 操作の種類（`Operation`）に `care.*` の4つ（8.3）を足すのも Access の変更になる。

## 7. 設定と、コード・識別子の名前空間

### 7.1 設定（ADR-0014。定義は宿主の `internal`、値は Tenancy の保存先）

| キー | 区分 | 型 | 既定 | 候補・範囲 |
| --- | --- | --- | --- | --- |
| `care.extraction.overdue_days` | ClinicalRule | 日数（単位つきの量） | 使わない | 1〜365 |
| `care.extraction.since_last_visit_days` | ClinicalRule | 日数 | 使わない | 1〜365（4.2 の遡る期間より短い） |
| `care.extraction.early_window_days` | ClinicalRule | 日数 | 使わない（0日として扱う） | 1〜30 |
| `care.extraction.repick_after_close_days` | ClinicalRule | 日数 | 使わない（同じ事実のままなら拾い直さない） | 1〜365 |
| `care.visit_classes` | Operation | 列挙の集合（`AMB`・`VR`・`HH`） | `{AMB}` | 空にはできない |

- 日数の値そのもの（何日にするか）は医学的な判断を含むので決めない（F-23、ADR-0014）。試験と開発用の架空の値は `tests/` の側に置く。実在の患者に使う値はオーナーが決める。
- 設定を変えられる職種は、ClinicalRule の扱い（`docs/specs/tenant-settings.md`）に従う。変更は差の一覧に出る。
- 使っている条件と使っていない条件は、8.1 の `conditions` にいつも出す（HZ-202 の「使っていない条件を利用者に見せるか」の答え：見せる）。
- 設定は値と出どころ（`SettingSource`：`Stored`・`Default`・`FailSafe`）の組で読む。`ClinicalRule` の設定が読めない（保存値がいまの定義に合わない、設定の表を読めない）と、`tenant-settings.md` 4.3 の4・4.4 により「使わない」に倒れる。このとき「設定していない」と見せると、設定したつもりの医療機関で、受診が途切れた患者が黙って拾われなくなる（HZ-202 の漏れの経路）。そこで、出どころが `FailSafe` の条件は、`GET /conditions` と抽出の応答で「設定が読めないため、いまは使っていない」と出し、`limitations` にも別の文で出し、`care.extraction_run.failsafe_setting_keys` に残す（6.1 の1。`tenant-settings.md` 4.4 の「使う画面にも出す」に従う）。

### 7.2 「受診に数える区分」を Operation にした理由

区分（外来・電話・訪問）は、医療機関の受診の形の事実で、診療の判断の値ではない。既定 `{AMB}` は E2 と同じで、電話の受診（`VR`）は既定では数えない（E2 の S12。電話だけの患者を拾う側に倒す）。

### 7.3 作業の種類のコードと識別子の名前空間（#273 範囲7）

- 作業の種類は DB では `kind` の列挙（5.1）。FHIR の Coding との対応は、Fhir のプロジェクトの1か所（`CareSupportCodeSystems`）にだけ書く。
- 仮の値：コード体系 `https://zero-emr.invalid/fhir/CodeSystem/care-task-kind`、コード `missed-visit-follow-up`。作業の識別子の名前空間 `https://zero-emr.invalid/fhir/NamingSystem/care-task`（値は作業の `uuid`）。**#307 で決める正規URLの設定ができたら、この1か所を、その設定から読む形に置き換える**（置き換える箇所はここだけ。定義のファイルの先頭のコメントにも #307 を書く）。
- **受け取り側の確かめ**：Coding から作業の種類に変える関数は、既知の (system, code) の組だけを受け付け、それ以外は失敗にする（束縛が example で検証器が守らないため。E2 の 2.3 の対照）。#273 で FHIR の Task を受け取る口はない（基本形では連携元から Task を読まない）が、作業を FHIR の Task の形で返す読みの口（8.1 の `GET /api/care/tasks/{id}/fhir`）の往復の試験と、知らないコードを拒む試験で、この関数を確かめる。書き戻し（拡張）や取り込みを作るチケットは、この関数を必ず通す。

## 8. API（すべて `/api/care`。同じオリジンで、本体の書き込みの API と同じセッションの認証と要求の守りに従う。`docs/specs/authentication.md`）

### 8.1 読み

| メソッド・パス | 応答の中身 | 操作（8.3） |
| --- | --- | --- |
| `GET /conditions` | 条件ごとに：使っているか、値、設定の出どころ（`stored`・`default`・`failsafe`）、利用者向けの文（例「最後の受診から42日以上たち、先の予定がない（400日以内に受診がなければすぐ拾う。今日来る患者は除く）」。読めないときは「設定が読めないため、いまは使っていない」）。`limitations`（いつも出す文の一覧）：「診療科で絞っていないので、予定の日の後に別の用件で受診した患者は拾えない」、「診療科で絞っていないので、別の用件・別の診療科の先の予約がある患者は拾えない」、C2 を使っていないときは「予定を取り消して取り直していない患者・次の予定がない患者は拾えない」、条件が2つとも使っていないときは「条件が設定されていないので、何も拾わない」、出どころが `failsafe` の条件があるときは「設定が読めないため、<条件> で拾っていない。設定を確かめてください」。連携元の構成の有無。最後の抽出の日時・結果・件数（台帳の要確認の件数を含む。6.7） | `care.task.read` |
| `GET /tasks?state=open\|closed&assignee=me\|none\|<staffId>&from=&to=` | 行ごとに：作業のID・`version`、患者（連携元の表示。読めなければ患者番号だけと印）、拾った理由（条件・基準日・条件の値・経過日数。`no_visit_in_lookback` は「400日以内に受診なし」）、最終受診日、最後の予定（日・状態）、担当（無効なら印）、連絡の回数と最後の結果（誤記の印の付いた試みは数えない）、`last_match_state` の印。別の欄に「閉じた後も残っている患者」（6.4）と「台帳の要確認」（6.7） | `care.task.read` |
| `GET /metrics?from=&to=` | 期間の数と、いまの数（施設全体。患者・作業のIDと氏名は返さない）。期間を省くと前の月。形と数え方は `care-metrics.md` 6節（#558） | `care.task.read` |
| `GET /tasks?metric=&kind=&from=&to=&breakdown=` | 集計の数に入る作業の一覧。`state`・`assignee` とは一緒に使えない。応答に当てた絞り込み `metric` を足す（`care-metrics.md` 6.2。#558） | `care.task.read` |
| `GET /tasks/{id}` | 上に加えて：電話番号（連携元）、予定の経過（取り消しの理由を含む）、割当・引継ぎの履歴、連絡の試みの全件、閉じた理由 | `care.task.read` |
| `GET /tasks/{id}/fhir` | 作業を FHIR R4 の Task（`status`・`intent=order`・`code`・`for`＝患者の識別子・`owner`＝職員の表示・`identifier`）で返す（7.3） | `care.task.read` |
| `POST /enrollments/search`（本文に `patientKey`） | 台帳の登録（`last_source_state`・`source_state_since` を含む）。今の連携元と照らした状態 `currentSourceState`、職員・主担当・終えた理由・主担当の履歴（#557。`care-enrollment.md` 6.3・11.8）。何も書かない | `care.task.read` |
| `POST /source-patients/lookup`（本文に `patientKey`） | 台帳の登録の前の確かめ（6.5）：連携元の鍵の患者の表示（氏名・カナ・生年月日・性別・患者番号）、`active`・死亡、ちょうど1人か、すでに台帳に有効な登録があるか。#557 で、確かめの行 `lookupId` と期限（30分）、年齢、似た患者の数（`similar`。数えられなければ `null`）を足した。書くのは確かめの行（`care.source_patient_lookup`）だけ | `care.enrollment.manage` |
| `GET /extraction-runs/latest` | 最後の実行 | `care.task.read` |
| `GET /staff-candidates` | 担当の候補：`care.task.handle` を持つ有効な職員の、職員のID・表示名・職種・自分か（`isCurrentUser`）。**ログインの利用者IDは返さない**（12.11 の4） | `care.task.handle` |

- #556 で読みの応答に足したもの（12.11 の1〜5・8）：`GET /conditions` の `sourceKind`、`GET /tasks` の `counts`（開いた作業の すべて・担当なし・自分。`state=closed` の読みでも、開いた作業について返す。期間は当てない）・行の `assignee.isCurrentUser`・`stillMatchingAfterClose[].patient`・`enrollmentsToCheck[].startedAt`、`GET /tasks/{id}` の `enrollment`（`enrollmentId`・`version`・`status`・`primaryStaff`・`startedAt`）・`serverToday`・予定の `start`、患者の `age` と、読めなかったときの `unreadableReason`（決まった値だけ。12.11 の8）。
- #562 で足したもの・替えたもの：作業の種類 `missed_lab_follow_up`、条件 `lab_order_without_result`、閉じ方 `lab_resolved`、`enrollmentsToCheck[]` の `openTaskId` → `openTasks[]`、行の `otherOpenTasks[]`・`uncoveredOrderCount`・`labReasonsResolved`・`matchStateAsOf`、詳細の `labReadable`・`labUnreadableReason`・`labOrders[]`・`resultsWithoutOrderCount`、`GET /conditions` の `repickAfterCloseDays`。決まりは `missed-lab-follow-up.md` 7節。
- **患者番号（連携元の患者の鍵）を URL に入れない**（v0.3。セキュリティレビュー 必須1）。URL は ASP.NET Core の要求のログ、中継の装置のアクセスのログ、ブラウザの履歴に残り、監査のような保護を受けない。そこで、患者の鍵で引く読みの口（`POST /enrollments/search`・`POST /source-patients/lookup`）は、読むだけでも POST にして条件を本文に入れる。本体の患者の検索（`docs/specs/patients.md` 5.3 の `POST /api/patients/search`）と同じ決まりで、POST にしたことで `/api` のまとまりの偽造リクエスト対策（`RequireAntiforgeryForWrites`）の対象にも入る（エンドポイントごとに外さない）。URL の経路に入るのは、作業・台帳・試みの ID（`uuid`）だけにする。

### 8.2 書き込み（本文はすべて `patientKey` を持つ。作業への書き込みは `expectedVersion` を持つ）

| メソッド・パス | 本文 | 成功 | 操作 |
| --- | --- | --- | --- |
| `POST /enrollments` | `lookupId`、`patientKey`、`confirmedName`・`confirmedKana`・`confirmedBirthDate`・`confirmedGender`（`POST /source-patients/lookup` で見た値）、`similarAcknowledged`、`program`、`primaryStaffId?`（#557） | 201。同じ `lookupId`・同じ中身の送り直しは 200。どちらも患者の情報を返さない。見た値が連携元と合わなければ 409 `patient-confirmation-mismatch`（`care-enrollment.md` 6.2） | `care.enrollment.manage` |
| `POST /enrollments/{id}/primary-staff` | `patientKey`、`expectedVersion`、`staffId?` | 200 | `care.enrollment.manage` |
| `POST /enrollments/{id}/end` | `patientKey`、`expectedVersion`、`reason`、`note?` | 200 | `care.enrollment.manage` |
| `POST /extraction-runs` | なし | 200（件数と条件の写し） | `care.extraction.run` |
| `POST /tasks/{id}/assignment` | `patientKey`、`expectedVersion`、`toStaffId`、`memo?` | 200。担当なしからなら `assign`、担当からなら `handoff` | `care.task.handle` |
| `POST /tasks/{id}/contacts` | `patientKey`、`clientRequestId`、`attemptedAt`、`method`、`result`、`note?`（`method`・`result` が `other` なら必須） | 201。同じ `clientRequestId` の再送は、前の記録の作業・`patientKey`・種類・中身（`attemptedAt`・`method`・`result`・`note`）がすべて同じときだけ前の結果を 200 で返す。どれかが違えば何も書かず 409 `client-request-id-reused`（別の患者の記録を返さない） | `care.task.handle` |
| `POST /tasks/{id}/contacts/{attemptId}/retraction` | `patientKey`、`clientRequestId`、`reason`（誤記の理由。必須） | 201。`attemptId` が同じ作業の行でなければ（別の作業・別の医療機関・存在しない）404、同じ作業の印の行（`retraction`）なら 422 `not-an-attempt`、すでに印があれば 409 `already-retracted`。閉じた作業にも付けられる（5.2。`expectedVersion` は持たない。作業の行を変えないため）。再送の扱いは上と同じ | `care.task.handle` |
| `POST /tasks/{id}/close` | `patientKey`、`expectedVersion`、`outcome`（`booked`・`visit_confirmed`・`unreachable`・`transferred`・`declined`・`other` など。5.1）、`appointmentRef?`、`note?`（`declined`・`other` なら必須）、`endEnrollment?: { expectedVersion }`（`transferred` のときだけ。台帳も同じトランザクションで終える。12.11 の6） | 200。台帳も終えたら `enrollmentEnded: true` | `care.task.handle`（`endEnrollment` があれば `care.enrollment.manage` も） |
| `POST /tasks/{id}/cancel` | `patientKey`、`expectedVersion`、`reason`、`note?`（`reason` が `other` なら必須） | 200 | `care.task.handle` |

### 8.3 認可（Access の操作の表に足す）

| 操作 | 許す職種（仮。M5 の要求で analyst が確かめる） |
| --- | --- |
| `care.task.read` | 医師・看護師・管理栄養士・医事職員 |
| `care.extraction.run` | 医師・看護師・管理栄養士・医事職員 |
| `care.task.handle` | 医師・看護師・管理栄養士・医事職員 |
| `care.enrollment.manage` | 医師・看護師 |

- 職種の範囲は【推測】：連絡と予約の案内は看護師・医事職員が担い（CASE-02）、栄養指導の未受診は管理栄養士が追う（Notion 11 の多職種）。台帳への登録は「管理対象を決める」ことなので医師と看護師に限った。管理者の職種は持たない（本体と同じく、管理者は患者情報を扱わない）。
- 患者単位の認可：診療支援層の患者は台帳に登録した患者だけで、医療機関の分離（行単位のセキュリティ）と台帳・作業のIDで範囲が決まる。本体の「担当外の患者を開いた記録」（REQ-702）に当たるものは、#273 では作らない（10節）。

### 8.4 監査（ADR-0012。操作の種類を `AuditAction` に足し、`docs/specs/audit-integrity-chain.md` 12節の一覧も直す）

| 操作の種類 | 対象 | いつ |
| --- | --- | --- |
| `care.tasks_listed` | なし（件数） | 一覧を読んだ |
| `care.metrics_viewed` | なし | 指標の集計を開いた（#558。期間は残さない。`care-metrics.md` 3.4） |
| `care.task_viewed` | 作業のID | 詳細・FHIR の形を読んだ |
| `care.enrollments_searched` | 返した登録ごとに台帳のID。0件のときだけなし（#557。`care-enrollment.md` 6.3） | 患者の鍵で台帳を引いた |
| `care.enrollment_created`・`care.enrollment_primary_staff_changed`・`care.enrollment_ended` | 台帳のID | 書き込み |
| `care.extraction_run` | 実行のID | 抽出（失敗も別の短いトランザクションで残す） |
| `care.source_patient_looked_up` | なし（患者の鍵は監査の決まった列に載らないので、要求の識別と件数だけ。#308 で鍵の扱いを決める。10節）。→ #308 で、対象を `care.source_patient_lookup` の行（鍵・職員・結果）にすると決めた（`docs/specs/fhir-read-api.md` 3.6・8.2・9節） | 登録の前の確かめで連携元の患者を引いた |
| `care.task_assigned`・`care.task_handed_off`・`care.contact_recorded`・`care.contact_retracted`・`care.task_closed`・`care.task_cancelled` | 作業のID | 書き込み |

- **患者の欄**：監査の `patient_id` は本体の `PatientId` なので、診療支援層の患者（連携元の鍵）は入れられない。#273 では `RequiresPatient` を持たない種類にし、対象（作業・台帳のID）から患者の鍵をたどれるようにする。「この患者を誰が見たか」を患者の鍵で直接検索する口は、連携元が本体になる #308 のときに決める（10節）。
- 監査の記録に、氏名・電話番号・メモの本文を入れない（決まった列だけ。ログにも出さない）。

### 8.5 失敗の応答（本体と同じ problem+json の形）

| 状況 | 応答 |
| --- | --- |
| 操作の権限がない | 403（拒否を監査に残す） |
| 別の医療機関の作業・台帳のID | 404（本当にないときと同じ。ADR-0015） |
| `patientKey` が対象と違う | 409 `patient-mismatch` |
| 台帳の登録で、見た氏名・カナ・生年月日・性別のどれかが連携元の今の値と違う（#557） | 409 `patient-confirmation-mismatch`（登録を書かない。拒んだことは監査に残る） |
| 台帳の登録で、確かめ（`lookupId`）がない・別の職員のもの・期限切れ・使用済み（#557） | 409 `confirmation-required`・`confirmation-expired`・`confirmation-already-used`（別の患者の確かめは `patient-mismatch`） |
| 台帳の登録で、似た患者がいるか数えられないのに「確かめた」がない（#557） | 422 `similar-not-acknowledged` |
| 台帳の登録で、保存できたか分からない（コミットの応答を失った。#557） | 503 `commit-outcome-unknown`。同じ本文で送り直す |
| 同じ `clientRequestId` で、作業・`patientKey`・中身のどれかが前の記録と違う | 409 `client-request-id-reused`（何も書かない） |
| 誤記の印の先が、同じ作業の行でない（別の作業・別の医療機関・存在しない） | 404 |
| 誤記の印の先が、同じ作業の印の行（`retraction`）である | 422 `not-an-attempt` |
| 誤記の印の先に、すでに印がある | 409 `already-retracted` |
| `expectedVersion` が古い（同時に別の職員が引き継いだ・閉じた） | 409 `version-conflict`。最新の作業を読み直すよう促す。本文の `lastChange`（表示名・日時・自分か・割当か閉じたか）で、最後に変えた人を示す（12.11 の3） |
| 閉じた作業への書き込み（誤記の印を除く。5.2） | 409 `task-closed` |
| 担当の先が無効な職員・権限のない職員 | 422 `invalid-assignee` |
| 予定が同じ患者のものでない・予約として有効でない | 409 `appointment-not-for-patient`・422 `appointment-not-bookable` |
| 試みた日時が未来 | 422 `attempted-at-in-future` |
| 台帳にすでに有効な登録がある | 409 `already-enrolled` |
| 連携元が構成されていない | 409 `care-source-not-configured` |
| 連携元が読めない・時間切れ | 503 `care-source-unavailable`（抽出は何も書かない。6.1 の4） |
| 抽出が同時に走っている | 409 `extraction-in-progress` |
| 知らない作業の種類のコード | 400（7.3） |
| 必須のメモがない（閉じる `declined`・`other`、取消の `other`、連絡の `method`・`result` の `other`。空白だけも） | 400（DB の CHECK でも拒むのは `declined` だけ。12.11 の7） |
| `endEnrollment` を `transferred` 以外の閉じ方で送った | 400（何も書かない） |
| `endEnrollment` を送ったが `care.enrollment.manage` を持たない | 403（拒否を監査に残す。版の食い違いより先に確かめ、作業も台帳も変えない） |
| 閉じ方の条件に合わない（`visit_confirmed` で作業が条件に当たり続けている、`unreachable` で誤記の印のない連絡の試みがない） | 422 `outcome-not-allowed` |
| `endEnrollment` の台帳の版が古い・台帳がすでに終わっている | 409 `enrollment-version-conflict`・409 `enrollment-not-active`（作業も閉じない） |

## 9. どう確かめるか

### 9.1 単体・結合の試験（CI）

- **Core の判定**：E2 の筋書き S01〜S27 のうち、Appointment の形（E2 の A）に当たるものを、Core の入力（事実）として移し、期待を書く。とくに S09（来院せず→拾う）、S10・S25（C1 だけでは拾わない、C2 で拾う）、S13（誤登録の受診は数えない）、S20（日本時間 0:30 の予定）、S21（`fulfilled` だが受診なし）、S03・S04（境界。「以上」に合わせて期待を書き直す）、S26（取消の後に新しい作業）、S27（同じ事実の指紋なら拾い直さず「当たり続けている」に数える。拾い直しの日数を使えば拾う）。
- **Core の判定（v0.2 で足した場合）**：遡る期間の中に受診がない患者は、C2 で登録の日に関係なくすぐ拾われ、理由が `no_visit_in_lookback`。事実の指紋を、前の作業を作ったときの指紋と比べる（作ってから閉じるまでに予約を取って取り消した患者は、閉じた直後の抽出で新しい作業になる）。「最後の予定」が開始日時の順で決まり、同じ開始日時なら参照の順で決まる。
- **DB の制約**：部分一意（開いた作業は患者・種類ごとに1つ）、状態ごとの列の組の CHECK、閉じた作業の更新を拒むトリガー、追記だけの表に UPDATE・DELETE ができないこと（`zero_app` で）、目録の試験と分離の試験に `care` の表が載ること。作業の患者の鍵が台帳と違う行を入れられないこと（複合の外部キー）。連絡の誤記の印が、別の作業の試みを指せないこと（複合の外部キー）、自分を指せないこと、同じ試みに2度付けられないこと、印の行を指せないこと（トリガー）、理由のない印を入れられないこと。拾った理由の `reference_basis` と `reference_ref` の組の CHECK。`care.extraction_run` を指す外部キーが遅らせて照らす（`condeferrable`・`condeferred`）こと、実行の行のない作業をコミットできないこと。閉じた作業に `attempt` は入らず `retraction` は入ること（トリガー）。`last_source_state` と `source_state_since_run_id` の NULL の組の CHECK。
- **API**：8.5 の各応答、別の医療機関のIDで 404、二重送信（`clientRequestId`）、同時の引継ぎで片方が `version-conflict`、患者の鍵の食い違いで 409、`fixture` の連携元が Production で起動を止めること。Production では e2e 用の口 `POST /api/dev/care-source/bundles` がエンドポイントの一覧に載らないこと。その口はログインしていない要求を 401、`care.enrollment.manage` を持たない職員を 403 にし、セッションの医療機関の連携元にだけ入れる（本文に医療機関の欄があれば、黙って無視せず 400 にする）こと。加えて：患者Aの作業で使った `clientRequestId` を患者Bの作業への送信に使うと 409 `client-request-id-reused` で、Bの作業にも Aの作業にも何も増えない。別の作業の試みに誤記の印を付けようとすると 404、同じ作業の印の行に付けようとすると 422 `not-an-attempt`。閉じた作業に `attempt` を送ると 409 `task-closed` で、誤記の印は 201 で付き、作業の状態・結果・`version` が変わらない。閉じた後に印の付いた対応済みの作業の患者は、次の抽出で（指紋が同じでも）新しい作業になる（6.4）。患者番号を URL に入れる口がないこと：8節の口の経路と検索の条件に患者の鍵の欄がないことを、エンドポイントの一覧（`EndpointDataSource`）から確かめ、`POST /source-patients/lookup`・`POST /enrollments/search` は偽造リクエスト対策の札なしで 400 になる（`patients.md` 9.2 と同じ確かめ）。台帳の登録で、`confirmedBirthDate` が違うと 409 で台帳に何も増えない。抽出が `last_match_state` を書き換えても、職員が前に読んだ `version` で引継ぎ・閉じる操作が通る。2つの抽出を同時に流すと、片方が 409 `extraction-in-progress` で、作業が重複しない（`ON CONFLICT DO NOTHING` の道を通り、抽出全体が失敗しない）。
- **設定が読めないとき**：`care.extraction.since_last_visit_days` の保存値を DB で範囲外に書き換えると、抽出が C2 で拾わず、`GET /conditions` の C2 の出どころが `failsafe`、文が「設定が読めないため、いまは使っていない」、`limitations` に読めないことの文が出て、「条件が設定されていない」の文にならず、`care.extraction_run.failsafe_setting_keys` にキーが残る（`tenant-settings.md` の T-S7 の (c) に当たる、この設定の場合）。
- **構造**：参照の向き（4.1）、`PatientId` を使っていないこと、`IClinicalSource` の読み方に病名・検査・処方がないこと（口の型の一覧を試験で固定する）。
- **コード**：作業を FHIR の Task にして厳しい読み方で読み直し、作業の種類が戻ること。知らない (system, code) を拒むこと。

### 9.2 時間を進める通し試験（#273 確かめ1。CI）

`tests/Zero.Api.Tests/CareSupport/` に、`WebApplicationFactory` で本体を起動し、`TimeProvider` を試験用の時計（試験の中で日付を進める自前の小さな実装。依存部品は足さない）に差し替え、架空の連携元を使う試験を置く。CASE-02 を次の順に流す（C2＝42日、他の条件は使わない、主担当なし）。時計は DI の `TimeProvider`（Access も使う）ごと差し替えるので、日を進めるとセッションの期限も進む。日を進めたら職員はログインし直す（期限を延ばす抜け道を試験のために作らない）。

| 日 | 試験がすること | 確かめること |
| --- | --- | --- |
| D0 | 連携元に P2・P2'（同じ読み）の患者、P2 の D0 の受診（`finished`）、D+28 の予約（`booked`）を入れる。看護師で P2 を台帳に登録 | 登録の応答の表示が P2 |
| D+21 | 連携元の D+28 の予約を `cancelled`（理由つき）にする | ― |
| D+28〜D+41 | 毎日抽出 | 作業ができない |
| D+42 | 抽出 | P2 に作業が1つでき、拾った理由が「C2・基準日 D0・42日・経過42日」（R3・S1）。P2' には作業がない（S2） |
| D+42 | 看護師Aが自分に割り当て、連絡（不通・用件を言わず折り返しを頼む）を記録 | 割当の記録（R4）、連絡の記録（R5）。作業は開いたまま |
| D+43 | 抽出 | 新しい作業ができない（`already_open`） |
| D+44 | 看護師Aが看護師Bに引き継ぐ（メモつき） | 引継ぎの記録（R6）。看護師Aの「自分の作業」に出ない。P2 の開いた作業は1つ |
| D+45 | 連携元に D+49 の予約（`booked`）を入れる。看護師Bが連絡（つながった）を記録し、その予約で「対応済み（予約あり）」で閉じる | 閉じた職員・日時（R8）、予約の結び付き（R7）。P2' の予約を指定すると 409（S2） |
| D+45〜D+48 | 毎日抽出 | 作業ができない（先の予定がある） |
| D+49 | 連携元に D+49 の受診（予約を参照、`finished`）を入れ、予約を `fulfilled` にする。抽出 | 作業ができない（R8） |
| D+42〜D+49 の毎日 | 一覧の「担当なし」を読む | D+42 の割当の後は、P2 は「担当なし」に一度も出ない（R9・S3） |

続けて、変種と危険の筋書きを同じ試験の別の場合として流す：

- CASE-02-v4：D+49 に来なかった（受診を入れず、予約を `noshow` にする）。C1 も7日で使う設定にして D+56 に抽出すると、新しい作業ができる（事実の指紋が違う。6.4）。
- E2 の (a)：予約を `noshow` にした患者が C1 で拾われる。
- E2 の (b)：C2 を使わない設定では CASE-02 の P2 が拾われず、`GET /conditions` の `limitations` に「取り消して取り直していない患者は拾えない」が出る（CASE-02-S5 と HZ-202 の対策の限界）。
- E2 の (c)：D+42 の作業を `cancelled` にすると、D+43 の抽出で新しい作業ができる（HZ-203）。
- 連携元が読めない日：抽出が 503 で、作業が増えも閉じもしない。
- 台帳の要確認（6.7。臨床安全レビュー 必須1）：開いた作業のない登録患者 P3 を、連携元で (i) 患者番号の患者を消す、(ii) 同じ番号の患者を2人にする、(iii) `active=false` にする、(iv) 死亡にする。それぞれの次の抽出で、P3 が `GET /tasks` の「台帳の要確認」の欄に患者番号と状態つきで出る（件数だけにならない）。欄の「その状態になってから最初の抽出の日」は、同じ状態が続く次の日の抽出でも最初の日のまま変わらない。条件を2つとも使わない設定にした日の抽出と、連携元が読めない日の抽出では、欄の状態も日付も変わらない。連携元を元に戻すと次の抽出で欄から消える。登録を終えても消える。
- E2 の (a) に当たる noshow の場合は、HZ-201 の「確かめている試験」に書く（11.1）。

試験の名前に、確かめる受入条件・CASE の ID・HZ を入れる（`CLAUDE.md` のコードの決まり）。

### 9.3 実装の後に動かして確かめること（実装者）

- `scripts/dev-app.sh` で起動し、架空の連携元に CASE-02 のデータを入れて、`curl` で 8節の API を一通り呼ぶ（権限のない職員、別の医療機関の職員、患者の鍵の食い違い、二重送信を含む）。応答とログに氏名・電話番号が出ないことを見る。要求のログ（ASP.NET Core の要求の記録）に患者番号（連携元の鍵の値）が出ないことを、登録までの流れ（`POST /source-patients/lookup` → `POST /enrollments`）と台帳の検索を呼んだ後のログを患者番号で検索して見る。
- `scripts/dev-app.sh psql` で `care` の表と監査の行を見て、R3〜R8 の記録がそろうことを見る。
- 架空の連携元の Bundle を、E1 の検証器の構成（`experiments/e1-fhir-roundtrip`）で FHIR 本体と JP Core に照らし、誤りがないことを一度確かめる（CI には入れない。9.5）。

### 9.4 画面と CASE-02 を数えること（#273 確かめ4）

画面は 12節（`ux-designer`）の後に作る。数え方は `case-comparison.md` に従い、`web/e2e/case02.e2e.ts` を足して `case-measurements.md` に記録する。時間をまたぐ症例の扱い：e2e は時計を動かさず、架空の連携元のデータの日付を今日に合わせてずらす（D0＝今日−42日）。場面3〜6は同じ日に続けて操作し、日付の経過で変わる判定（D+43 の再抽出、D+45〜49）は 9.2 の試験で確かめる。本番の時計を外から動かす口は作らない（誤って本番に残ると判定がずれるため）。e2e が架空の連携元にデータを入れる口（`POST /api/dev/care-source/bundles`）は、`fixture` の連携元と同じく Development・Testing のときだけ登録する。この口もセッションの認証と偽造リクエスト対策を通し、操作 `care.enrollment.manage` を求め、入れる先はログインした職員のセッションの医療機関の連携元だけにする（本文で医療機関を指定できない。v0.3。セキュリティレビュー 推奨3）。比べ方の 6節の未決（時間をまたぐ症例）への答えとして、この扱いを `case-comparison.md` の2節に足すよう申し送る（11.1）。

台帳の登録の画面の患者の検索は、連携元に患者の検索（氏名・カナ・生年月日）を求めることになるので #273 では作らず、e2e の準備（数えない）で API から登録する（`POST /source-patients/lookup` で生年月日を読み、`POST /enrollments` に渡す）。**登録の確かめの画面ができるまで、`POST /enrollments` は画面から呼ばない**（6.5）。CASE-02 の場面に台帳の登録の操作は入っていないので、数えることへの影響はない。

### 9.5 確かめないこと（理由）

- 本物の FHIR サーバー・既存の電子カルテでの動き：HTTP の連携元を作らないため（#308、#275 の結果を待つ）。
- 架空のデータの JP Core への適合を CI で検証すること：検証器と FHIR のパッケージの取得を CI に入れるのは #307 の範囲（E1-5）。9.3 で一度だけ手で確かめる。
- 数千人・数年分の量での読みの回数と時間：連携元の読みは患者ごとの検索（N 回）で、量の要求（`non-functional.md`）がまだない。報告に書く。

## 10. 未決事項

| 項目 | いつ・誰が決めるか |
| --- | --- |
| 「次回の目安」による抽出と、その FHIR での表し方（CarePlan の activity、`proposed` の Appointment など） | #561（M5-07）。→ `next-visit-follow-up.md` で決めた：`ServiceRequest`（`intent = plan`）で表し、受診中断の作業の3つ目の理由にする（ADR-0064） |
| 検査漏れの抽出（F-24） | #562（M5-08）。→ `missed-lab-follow-up.md` で決めた。作業の種類・条件・閉じ方・設定・`extraction_run` の列を足す。4.2・6.4・8.1 に行き先を書いた |
| 診療科（`serviceType`）での「受診あり」の絞り込み | 本体の診療科のマスタ（M3）と #308 の変換の後に、別のチケット |
| 夜間の自動の抽出（実行の主体、失敗の知らせ） | M5 の別のチケット |
| 監査で連携元の患者の鍵を患者の欄として扱うか（「この患者を誰が見たか」） | #308（連携元が本体になるとき、鍵と本体の `PatientId` の対応が決まる）。→ 決めた：連携元が本体のときは本体の口が患者IDつきで監査に残す（`fhir-read-api.md` 8.1）。診療支援層の監査は患者の欄を持たないまま |
| 担当外の患者を開いた記録（REQ-702）に当たるものを診療支援層に置くか | M5 の要求（analyst）。→ 決めた：置かない。一覧・詳細の閲覧の監査から患者をたどれる形で足りる（`docs/requirements/care.md` REQ-810。#555） |
| 連携元が EpisodeOfCare を出す場合に、台帳へ取り込むか | 既存の電子カルテと組み合わせる見極めのとき |
| HTTP の連携元を別のプロセスに出す形（ADR-0027 の見直す条件） | #308 の設計。→ #308 では HTTP の口を作らず、同じプロセスの読みの口（Kernel の `IFhirReadPort`）で本体を読む。HTTP に替える形は `fhir-read-api.md` 7.3・ADR-0033 |
| 職種の範囲（8.3）、連絡の方法・結果の一覧、閉じ方の一覧 | M5 の要求（analyst）。#273 は仮の値で作る。→ 決めた（`docs/requirements/care.md` の「職種の範囲」、REQ-807・809。#555）。職種の範囲と連絡の方法・結果は 8.3・5.2 の仮の値のまま。閉じ方に2つ足し、「その他」のメモを必須にする差は、`care.md` の「作ったものとの差」で M5-02 に回す |
| 台帳の登録の画面と、連携元の患者の検索。登録の前に職員が患者を確かめる手順（6.5 の (1) の表示の見せ方、同じ生年月日の別の患者を防ぐ方法） | M5 の別のチケット（#308 に患者の検索を足すかと一緒に）。それまで `POST /enrollments` は画面から呼ばない。→ #557 で作った（`care-enrollment.md`、ADR-0062） |
| 連携元の患者の鍵（またはその要約）を、登録の前の確かめの監査（`care.source_patient_looked_up`）に載せる形。「この患者を誰が引いたか」をたどれるようにする | #308（監査の患者の欄と一緒に）。**実在の連携元につなぐ前に決める**（本番前の条件。いまの連携元は架空のデータだけ。臨床安全レビュー 推奨3・セキュリティレビュー 推奨1）。→ #308 で決めた（`fhir-read-api.md` 3.6・8.2。表 `care.source_patient_lookup` を監査の対象にする） |
| HTTP の連携元で、患者番号・予定の参照を FHIR の検索に入れる前の確かめ（文字の種類と長さ）と逃がし（FHIR の検索の値で意味を持つ、カンマ・縦棒・ドル記号・逆斜線） | HTTP の連携元を作るとき（#308）。境界の型 `SourcePatientKey`・`SourceRef` の検証で文字の種類と長さを限るのは #273 の実装で入れる（セキュリティレビュー 推奨2）。→ #308 で、検索の値を組み立てる1つの関数で逃がし、本体の口が解いてから形を確かめると決めた（`fhir-read-api.md` 6.6・10.2） |
| HTTP の連携元の資格情報（接続のトークンなど）の置き場所。`appsettings` には URI と system だけを置き、秘密は環境変数か秘密の保存先から読む | #308 の設計。本番前（セキュリティレビュー 推奨4） |

## 11. 申し送りと、本体に要る入力の一覧

### 11.1 申し送り（実装のチケットの受入条件にそのまま写せる形）

- analyst へ：(1) `hazards.md` に、「受診に数える受診・予定を診療科で絞らないので、予定の日の後に別の用件で受診した患者や、別の用件の先の予約がある患者が拾えない」（6.2）と「C2 の日数が1つなので、受診の間隔が患者ごとに違うと拾う時期がずれる」（6.3）を足す。HZ-202・203 の「確かめている試験」に 9.2 の試験を書き入れる。
  - **新しい危険事象（臨床安全レビュー 必須1）**：「台帳に載った患者が、連携元で読めない（統合・番号の付け直しで0件・複数件）・使われていない・死亡・鍵の種類が合わない状態になり、開いた作業もないため、誰にも気づかれずに継続管理から外れる」。対策は 6.7（登録ごとの状態と「台帳の要確認」の欄）、確かめている試験は 9.2 の台帳の要確認の場合。
  - **新しい危険事象（臨床安全レビュー 必須2）**：「台帳の登録で、患者番号を打ち間違えて別の患者を登録する（本来の患者は拾われず、関係のない患者に連絡が行く）」。HZ-001・002 と同じ取り違えの新しい入口。対策は 6.5 の登録の前の確かめ（`POST /source-patients/lookup` の表示を職員が読むこと。`confirmedBirthDate` の照らしは (1) と (2) の間の入れ替わりへの守りで、打ち間違いは止めない）と、確かめの画面ができるまで `POST /enrollments` を画面から呼ばないこと。残る危険（同じ生年月日の別の患者）は、登録の画面のチケットの受入条件で守る。**`POST /enrollments` の前に職員が患者を確かめる手順を、M5 の要求（台帳の登録）に入れる**（確かめる項目、表示の仕方、確かめずに登録できないこと）。
  - 既存の危険事象の直し（臨床安全レビュー 推奨6）：(a) HZ-201 の「確かめている試験」に、9.2 の noshow の場合（E2 の (a)）を書く。(b) HZ-203 の対策の文を「予定ごとに開いた作業は1つ」から、この設計の鍵「患者ごと・作業の種類ごとに開いた作業は1つ」（3.5）に書き換える。(c) HZ-204 で #306 と一緒に決めることになっていた「受診あり」の判定は、この設計で「数える Encounter」（6.2）に決めた。#306 へ、受付から Encounter（`appointment` の参照つき）を出すことと、受付を取り消したら Encounter も数えない状態（`cancelled` か `entered-in-error`）にすることを申し送る。(2) M5 の要求（REQ）を、この設計の台帳・抽出の条件・作業・連絡・引継ぎ・閉じ方から書き起こす（HZ-201〜299 の行が指す要求）。(3) CASE-02 の版を上げ、固定する条件の抽出の条件を「最後の受診から42日以上、先の予定がない」に書き換え、R2（本体の REQ-512）と R1（予約の取り消しの記録。#306）を「入力の側」と注記する。
- ux-designer へ：12節に画面の節を足す。`case-comparison.md` の2節に時間をまたぐ症例の扱い（9.4）を足す。
- PM へ：11.2 による #308 の範囲の直し。#273 は `risk:A` に直った（13節）ので、実装の PR には臨床安全とセキュリティのレビューをかける。

- 書き出し・取り込み（#560）：`care` の保存先は、医療機関の書き出しの部分 `care` として宿主が書き出し・取り込む（`docs/specs/tenant-export.md` 17節、ADR-0044）。`care` の表に列を足すときは、17.4 の割り当てを直す（目録の網羅の試験が落ちる）。取り込みのために DB のトリガー・権限は変えない（17.7）。

### 11.2 ZERO 本体に要る入力（#308 と照らす）

| 入力 | この設計で要るか | #308 の今の範囲との違い |
| --- | --- | --- |
| Patient の読みと、識別子（患者番号）での検索。表示（氏名・カナ・生年月日・性別）・電話番号・`active`・`deceased` | 要る（基本形） | 同じ（JP Core の範囲） |
| Appointment の患者・日付での検索。`identifier`・`status`（`noshow` と `cancelled` を分ける）・`start`・取り消しの理由 | 要る（基本形） | 同じ。`identifier` を必ず出すことを足す（予定の参照に業務上の識別子を使うため。E2 2.5節） |
| Encounter の患者・日付での検索。`identifier`・`status`・`class`・`period`・`appointment` の参照 | 要る（基本形） | `appointment` の検索の口は要らない（患者の受診を読んで手元で照らす）。`appointment` の参照を項目として出すことは要る |
| EpisodeOfCare | **要らない**（台帳は診療支援層が持つ。3.3） | #308 の範囲から外す |
| Practitioner | 要らない（担当は ZERO の職員。予定の担当医は `Appointment.participant.actor.display` で足りる） | #308 は JP Core の範囲として持つので、外すかは #308 で決める |
| Task の読みと条件付きの作成 | 要らない（基本形は自分の保存先。書き戻しは作らない） | 同じ（拡張のまま） |
| Patient の氏名・カナ・生年月日での検索 | 台帳の登録の画面を作るときに要る（#273 では作らない） | 足すかを #308 で決める。→ #557 で、一覧を返す検索は足さず、件数だけの検索（読み・生年月日）を足すと決めた（`care-enrollment.md` 5節、ADR-0062） |

## 12. 画面と操作の流れ

- チケット：#556（M5-02。リスク A）。書いた担当：画面設計担当（`ux-designer`）。8節の API とデータの形との整合は設計担当が確かめる。
- 当てる決まり：`docs/specs/ui-guidelines.md`（以下 UI-x-y）。要求：`docs/requirements/care.md` の REQ-802・803・805〜810。症例：CASE-02。
- 台帳の登録の画面（`POST /source-patients/lookup` → `POST /enrollments`）は M5-03 で作る。この節では作らない（6.5・9.4）。指標の集計（REQ-811）は M5-04。

### 12.1 利用場面と画面の大きさ

| 誰が | いつ・どこで | すること | 1日の回数 |
| --- | --- | --- | --- |
| 看護師・医事職員（担当） | 外来の合間か終業前。事務の端末（据え置きの PC、キーボードとマウス）。患者の前ではない。急ぎではないが、数日おきに確実に見る | 一覧を開き、担当のない作業を自分に割り当て、電話し、結果を記録する | 一覧を開くのは1〜数回。作業ごとの操作は数件〜十数件【推測】 |
| 看護師（担当） | 休みに入る前 | 自分の開いた作業を別の職員に引き継ぐ | 週に数回【推測】 |
| 看護師・医事職員（担当） | 電話がつながり、予約を取った後 | 作業を「対応済み（予約あり）」で閉じ、取った予約に結び付ける | 数件 |
| 医師・看護師 | 一覧の上の件数が0でないとき | 「台帳の要確認」「閉じた後も残っている患者」を見て、台帳の登録を終える・作業を開き直して確かめる | 月に数回【推測】 |

- 画面の大きさは 1366×768（主に事務のノートPC。P-03 の最小）を基準に作り、1920×1080 でも崩れないことを確かめる。
- 電話をしながら入力することがある（受話器を持って片手）【推測】。連絡の記録の欄は少なく、既定値で埋まるものは埋める（12.6）。
- 留守番電話・家族が出る場面では、画面を患者に見せることはない。画面に用件の文面を出す機能は持たない（REQ-807 の9、F-26）。

### 12.2 比べた案と選んだもの：作業の画面の患者を、帯2とどう関係させるか

継続管理の画面が扱う患者は、連携元の患者の鍵（`SourcePatientKey`。連携元が本体なら本体の患者ID）で指す患者で、本体の「開いている患者」（帯2。`PatientId` で読み、アレルギーなどの印を出す）とは別の物である。連携元が本体でない構成（架空の連携元、将来の既存の電子カルテ）では、本体に同じ患者がいない。

| 案 | 中身 | 判断 |
| --- | --- | --- |
| A：作業の詳細を開くと、本体の患者を帯2に開く | 帯2がいつも作業の患者を示す | 採らない。連携元が本体でないと開く相手がない。本体の患者を開くと、受付のない患者を開く理由の段（REQ-702）がかかり、REQ-810 の4（継続管理では理由を選ばせない）と食い違う。一覧から作業を開くたびに本体のカルテの閲覧の記録が増え、REQ-810 の考え方（継続管理の閲覧は作業の閲覧として残す）が崩れる |
| B：帯2に「継続管理の作業の患者」という別の形を足す | 帯2の位置で作業の患者を示す | 採らない。帯2の中身（アレルギー・同一人物の疑いの印）は本体の患者の読みに結び付いており、作業の患者ではそれが出ない。出ないことを「アレルギーなし」と読む危険（UI-3-5）を新しく作る。帯2の共通の仕組み（#88・#224）を変えることになり、変更の範囲が広がる |
| **C：作業の詳細に入るときに本体の患者を閉じ（帯2は「患者を開いていません」）、詳細の本体の上端に「この作業の患者」の見出しを、帯2と同じ項目・同じ順で上に留めて出す（選ぶ）** | 帯2と画面の患者が食い違う状態を作らない（UI-3-7）。本体のカルテは、別の操作で、本体の患者を開く共通の口を通して開く | 選ぶ。照合の先例：会計連携の照らし合わせの画面で、本体の患者に対応しない行を開くときに患者を閉じる形（`billing-link-m3-ui.md` 4.4）と同じ |

- 一覧（12.4）は、患者に結び付かない画面なので、本体の患者が開いていても閉じない（予約一覧・受付一覧と同じ）。一覧の行には患者ごとの書き込みの操作を置かない（12.5）。
- 本体の患者の画面に保存していない入力があるときは、左の列で一覧（K1）へ移る時点で、殻の共通の確かめ（UI-3-8。ほかの画面へ移るときと同じ）を出す。保存していない入力は患者の画面の中にしかなく、K1 へ移ると消えるため。入力を捨てて移っても、K1 では本体の患者を閉じない（帯2は前の患者のまま。12.3）。作業の詳細（K2）に入るときに本体の患者を閉じる。このときは入力が残っていないので、確かめを出さずに閉じる。入力があるまま K2 に入る経路ができたときに備えて、K2 に入るときの確かめ（「保存していない入力があります。○○さんの画面を閉じて、継続管理の作業（××さん）を開きますか」と両方の氏名を書くもの）も残す。
- 本体のカルテを開く導線（12.5 の［本体で患者を開く］）は、患者を探す画面を、患者IDの欄に作業の患者IDを入れて検索した状態で開く。職員は検索の結果（氏名・カナ・生年月日・性別・患者ID）を見て行を選び、本体の患者を開く共通の口（`openPatient`。開く理由の段・切り替えの知らせ・遅れた応答の扱いを含む）を通る（REQ-805 の9、REQ-810 の3、UI-3-11）。患者IDから `PatientId` を画面が直に引いて開く近道は作らない（検索の結果を見て選ぶ一手が、作業の患者と本体の患者を職員が照らす機会になるため）。患者IDは画面の中の状態（メモリ）で患者を探す画面に渡し、URL の問い合わせ（`?patientId=` など）に載せない（12.3。ブラウザの履歴や中継のログに患者IDを残さない）。

### 12.3 画面の一覧と移り方

| 画面 | 中身 | 権限 |
| --- | --- | --- |
| K1 対応候補の一覧 | 抽出の条件と限界、件数、作業の一覧（開いている作業／閉じた作業）、別の欄2つ | `care.task.read`（開くと抽出を動かすので `care.extraction.run` も。どちらも同じ職種） |
| K2 作業の詳細 | この作業の患者、拾った理由、予定の経過、担当と履歴、連絡の記録、操作 | `care.task.read`。操作は `care.task.handle` |
| K3 担当を決める・引き継ぐ（ダイアログ） | 担当の候補、メモ | `care.task.handle` |
| K4 連絡を記録する（K2 の中の書式） | 日時・方法・結果・メモ | `care.task.handle` |
| K5 誤記の印を付ける（ダイアログ） | 試みの中身、理由 | `care.task.handle` |
| K6 作業を閉じる（ダイアログ） | 閉じ方、予約、メモ、台帳の登録も終えるか | `care.task.handle`（台帳を終えるのは `care.enrollment.manage`） |
| K7 作業を取り消す（ダイアログ） | 理由、メモ | `care.task.handle` |
| K8 台帳の登録を終える（ダイアログ） | 患者ID、連携元での状態、理由、メモ | `care.enrollment.manage` |

```
左の列：継続管理（対応候補）──▶ K1（開くと抽出→一覧の読み）
  K1 ─行を選んで Enter─▶ K2（本体の患者は閉じる。12.2）
  K1「台帳の要確認」の行 ─［登録を終える］─▶ K8 ──▶ K1
  K1「台帳の要確認」「閉じた後も…」の行 ─［作業を開く］─▶ K2
  K2 ─［自分に割り当てる］──────────▶ K2（その場で）
  K2 ─［担当を決める］／［引き継ぐ］─▶ K3 ──▶ K2
  K2 ─［連絡を記録する］───────────▶ K4（K2 の中）──記録する──▶ K2
  K2 連絡の行 ─［誤記の印を付ける］──▶ K5 ──▶ K2
  K2 ─［作業を閉じる］─────────────▶ K6 ──▶ K2（閉じた状態）
  K2 ─［作業を取り消す］───────────▶ K7 ──▶ K2（取消の状態）
  K2 ─［本体で患者を開く］──────────▶ 患者を探す画面（患者IDで検索済み）──選ぶ──▶ 本体の患者（共通の口）
  K2 ─［一覧に戻る］──────────────▶ K1（一覧の読み直しだけ。抽出しない。前に開いた行にフォーカス）
  本体の画面・K2 ─左の列 ───────────▶ K1（開くと抽出→一覧の読み。12.4）
```

- 左の列の項目名は「継続管理（対応候補）」。権限のない職種（管理者）には出さない（`Can`）。画面ごと権限がないときは UI-6-6 の文。
- 本体の画面から左の列で K1 に戻ったとき、前に開いた作業の行にフォーカスを置く（K2 を自動では開かない。自動で開くと、本体の患者が知らせなしに閉じることになるため）。
- URL に患者ID・氏名を入れない（8.1 の注、`patients-ui.md` 2.2）。作業の ID だけは入れてよいが、再読み込みで K2 を開いたときも K2 は毎回サーバーから読み直してから描く。

### 12.4 画面 K1：対応候補の一覧

#### 開いたときの動き

1. 「抽出しています…（台帳の患者の予定と受診を連携元から読んでいます）」と出す（UI-6-1）。`POST /extraction-runs` を呼ぶ。抽出を動かすのは、左の列で K1 を開いたときと［抽出し直す］を押したときだけ。K2 の［一覧に戻る］、絞り込みの切り替え、K8 の後は、抽出せずに一覧（`GET /tasks`）だけを読み直す（戻るたびに連携元の読みを待たせない。ほかの職員が `extraction-in-progress` に当たりにくくする）。
2. 結果にかかわらず、続けて `GET /conditions` と `GET /tasks?state=open` を読む。抽出に失敗しても、前回の抽出の結果の一覧は見せる（下の失敗の表）。
3. 一覧を読み直す［抽出し直す］ボタンを見出しの行に置く（押すと 1 から）。自動の読み直しはしない。
4. 一覧の読み（抽出の後の `GET /tasks`、絞り込みの切り替え、［一覧に戻る］の後の読み直し）も、K2 と同じく「読んだ回」の印を持ち、最後に頼んだ読みの応答だけを当てる（遅れて届いた前の絞り込みの一覧を、今の絞り込みの一覧として出さない。`lessons.md`「画面」の「止める要求の種類ごと」）。抽出の間に押した絞り込みと閉じた日は、選んだ形だけを先に変え、一覧は抽出の後に1回だけ、そのときの選び方で読む（待つ間は「ありません」と書かない。当てる前に、応答の絞り込みと日付が今の選び方と同じかも照らす。#825）。

#### 配置（1366×768。上から）

```
| 見出し：継続管理 対応候補                    最後の抽出：2026/12/10 09:12（今日）［抽出し直す］ |
| 抽出の知らせ（失敗・設定なし・設定が読めない。あるときだけ。注意の形）                              |
| 抽出の条件：                                                                         |
|   ・最終受診からの期間：最後の受診から42日以上たち、先の予定がない（使っている）                         |
|   ・予定の超過：使っていない                                                            |
|   拾えない患者：・診療科で絞っていないので…  ・…（いつも出す。畳まない）                          |
| 別の欄：台帳の要確認 2件［見る］   閉じた後も残っている患者 0件［見る］                     |
| 絞り込み：(担当なし・担当が無効 3) (自分の作業 2) (すべて 7)    (閉じた作業)                       |
| 表：患者 | 拾った理由 | 最終受診日 | 最後の予定 | 担当 | 連絡 | 抽出の後の印                     |
```

- **条件と限界は畳まない**（REQ-803 の8、HZ-202。CASE-02-S4・S5）。検査の結果なし（#562）を足した後の置き場は `missed-lab-follow-up.md` 12.3（条件は表の上、限界は表の上に要点の1行、全文は表のすぐ下に畳まずに出す）。`GET /conditions` の `conditions[].text` と `limitations` をそのまま文で出す。使っていない条件も「使っていない」と出す。出どころが `failsafe` の条件は「設定が読めないため、いまは使っていない」を注意の形（UI-6-9）で出し、「使っていない」と同じ見た目にしない。
- 条件が2つとも使っていないときは、表の代わりに「抽出の条件が設定されていないので、何も拾っていません。条件は医療機関の設定で決めます」と出す（CASE-02-S5）。設定が読めないためのときは「設定が読めないため、何も拾っていません。設定を確かめてください」と別の文にする（6.1 の1）。どちらも「該当する患者はいません」と同じ見た目にしない（UI-6-10）。
- **別の欄の件数は、絞り込みに関係なく、0件でも「0件」と出す**（REQ-805 の4）。0件でないときは件数の横に文字の印「確かめが要ります」を付ける（色だけにしない。UI-8-3）。［見る］で、同じ画面の下の節（下の「別の欄」）へ移る。
- 最後の抽出の日時と、今日の抽出が済んでいるか（`ranToday`）を見出しの行に出す（REQ-803 の11）。済んでいないときは「今日はまだ抽出していません」を文で出す。
- 1366×768 で、帯1・帯2・見出し・条件・件数・絞り込みの下に、表が少なくとも3行見えること（UI-2-7）。見えないときは、限界の文を2列に並べるなどで高さを詰める（文を消さない）。

#### 絞り込みと並び

- 絞り込みは「担当なし・担当が無効」「自分の作業」「すべて」と「閉じた作業」。各絞り込みの件数を、選んでいないものも含めていつも出す。既定は「すべて」（並びは下のとおりで、担当のない作業は担当の列で分かる）【推測】：既定を「自分の作業」にすると、担当のない作業を見ない日ができる（CASE-02-S3）。
- 「担当なし・担当が無効」の判定はサーバーの `assignee=none` と同じ（担当がない、または `assignee.valid=false`）。画面で別の判定を作らない。
- 「閉じた作業」は `state=closed` で読み、期間（既定は直近30日【推測】）を選べる。閉じた日は文字の欄（`2026/12/15` の形。VD-5-9）で、欄を離れるか Enter を押したときに読む。一覧を読む日は、いつも最後に正しく入った日にする。形の誤り（空を含む）は欄の下に「閉じた日は 2026/12/15 の形で入れてください。一覧に使う日は 2026/11/27 のままです。」と出し、ほかの操作は止めない。別の絞り込みへ替えると、誤った文字は捨てる（#825）。閉じた作業は状態の列に「対応済み（予約あり）」などを出す（CASE-02-R8 の「後から見られる」）。
- 並びの既定は拾った日の古い順（`createdAt`。REQ-805 の6）。列の見出しで並べ替えられる（最終受診日・最後の予定・担当）。**経過日数の大きさで行に色を付けたり、強調したり、点数・順位を出したりしない**（REQ-805 の6、F-25、ADR-0007。日数の区切りは医療機関の設定でなく ZERO の閾値になるため）。

#### 表の列（行ごと。左から）

| 列 | 中身 | 決まり |
| --- | --- | --- |
| 患者 | 1行目：氏名（太字、本文の1.25倍）。2行目：カナ・生年月日（`YYYY/MM/DD`、満○歳）・性別・患者ID | UI-3-1・3-2・3-10。氏名だけで見分けない。連携元で読めない行は「連携元で患者を読めない（氏名を出せません）」と患者IDだけを出す（5.3）。連携元での状態（`sourceState`）が「読める」以外（死亡・使われていない記録など）のときは、患者の欄に状態の文（`SourceStateText` と同じ言葉。例「連携元で死亡」）を注意の形で添える |
| 拾った理由 | `triggers[].text` を1つずつ行で（例「最後の受診（2026/10/29）から42日（42日以上の条件）」）。条件の名前を先に出す | REQ-805 の1、CASE-02-S4。日付は `YYYY/MM/DD` に直す（UI-8-7） |
| 最終受診日 | `YYYY/MM/DD`。読めて受診がないときは「受診なし（400日以内）」。**行の患者を連携元から読めなかったとき（`patient.readable=false`）は「分かりません（連携元を読めません）」と出し、「受診なし」と同じ文・見た目にしない** | UI-6-10。読めないことと受診がないことを API が分けて返す形は 12.11 の8 |
| 最後の予定 | 日付（曜日）と状態の文字（「取り消し」「来院せず」「予約済み」など）。`fulfilledWithoutVisit` なら「受診済みの予定だが、受診の記録がない」を添える。読めなかった行は「分かりません（連携元を読めません）」で、「予定なし」と分ける | 状態は英語のコードを出さない（12.9 の用語）。UI-6-10 |
| 担当 | 職員の氏名。担当がないときは「担当なし」。無効なら「○○（無効：作業を扱えない職員）」 | 文字で出す（UI-4-3） |
| 連絡 | 「2回・最後：つながらない」。0回は「なし」 | 誤記の印の付いた試みは数えない（サーバーの数） |
| 抽出の後の印 | `matchStateText` をそのまま。ないときは空 | REQ-805 の7。「条件に当たらなくなった」は閉じるきっかけになるので文字で出す |

- 同じ読み（カナが同じ）の別の患者が、読んだ一覧の中にいるときは、両方の行の患者の欄に「同じ読みの患者がいます」と文字で出す（UI-3-10 の考え方。CASE-02 の P2・P2'）。判定は画面が読んだ一覧の中だけ（台帳の外・閉じた作業の患者は見ない）。この限界は 12.12 に書く。
- 行は表の行として選べ、↑↓で移り、Enter か氏名の押下で K2 を開く（UI-7-1）。↑ で上へ戻ったとき、選んだ行の氏名を、上に留まる列の見出しの下に隠さない（K10 も同じ。#825）。行の中に書き込みの操作（割り当てる・閉じる）を置かない（12.5）。

#### 別の欄（同じ画面の下の節。見出しつき）

| 欄 | 行ごとの中身 | 行の操作 |
| --- | --- | --- |
| 台帳の要確認（REQ-802 の4、6.7） | 患者ID、連携元での状態の文（`stateText`）、その状態になってから最初の抽出の日、主担当、開いた作業の有無。**氏名は出さない**（連携元で読めないため。5.3） | ［作業を開く］（開いた作業があるとき）、［登録を終える］（K8。`care.enrollment.manage` を持つ職員だけ。持たない職員には「台帳の登録を終えるのは医師・看護師です」と文で出す） |
| 閉じた後も残っている患者（6.4） | 患者ID、閉じた作業の閉じ方と閉じた日、文（`text`） | ［閉じた作業を開く］（K2 で経過を見る） |

- 「閉じた後も…」の行は今の API では患者IDしか持たない。行で患者を見分けにくいので、行に氏名・生年月日を足すことを API に求める（12.11 の5）。それまでは患者IDだけを出し、氏名を推し量って出さない。
- この2つの欄の行は、新しい作業を作る操作を持たない（作業は抽出だけが作る。6.4）。

#### 状態ごとの表示（K1）

| 状態 | 表示 |
| --- | --- |
| 抽出と読み込みの間 | 「抽出しています…」→「一覧を読み込んでいます…」。前に描いた一覧は消してから読む（前の行に操作できないように） |
| 抽出が 503 `care-source-unavailable` | 注意の形で「連携元（○○）を読めなかったため、今回は抽出していません。下の一覧は前回の抽出（2026/12/09 16:40）の結果です。時間をおいて［抽出し直す］を押してください」。一覧は出す |
| 抽出が 409 `extraction-in-progress` | 「ほかの職員の抽出が動いています。終わってから［抽出し直す］を押してください」。一覧は出す |
| 409 `care-source-not-configured` | 「連携元が設定されていないため、抽出できません。管理者に連携元の設定を頼んでください」。一覧は出す（前に作った作業は扱える） |
| 一覧の読み込みの失敗 | 「一覧を読み込めませんでした。通信を確かめて［抽出し直す］を押してください」。空の一覧と同じ見た目にしない（UI-6-10） |
| 一覧が空 | 「開いている作業はありません（絞り込み：担当なし・担当が無効）」のように、空であることと絞り込みを書く（UI-6-10） |
| 権限なし（403） | UI-6-6（まずセッションを問い直す） |

### 12.5 画面 K2：作業の詳細

#### 開いたときの動き（患者の取り違えの守り。HZ-006・HZ-007 の形）

1. 本体の患者が開いていれば、12.2 のとおり閉じる。保存していない入力は K1 へ移る時点で確かめ済みで残っていないので、ここでは確かめずに閉じる（入力があるまま K2 に入る経路ができたときだけ、UI-3-8 の知らせを出す）。
2. K2 の内容を消し、「作業を読み込んでいます…」と出す（前の作業の患者を残さない。UI-6-1）。
3. `GET /tasks/{taskId}` を読む。要求ごとに「開いた回」の印（K2 を開いた回の通し番号と作業の ID）を持ち、**応答を当てるのは、頼んだときの回と今の回が同じときだけ**にする。古い回の応答は、成功も失敗も捨てる（`lessons.md`「画面」、PR #224 の形）。
4. 応答の `taskId` が頼んだ作業の ID と違う、または K1 の行から開いたときに、応答の `patient.patientKey` が行の `patientKey` と違う（作業の患者が変わることは設計上ないので、起きれば読み違い）ときは、中身を出さずに「作業の患者を確かめられませんでした。一覧に戻って開き直してください」と出し、書き込みの操作を押せなくする。
5. 応答を当てたら、作業の患者を「この作業の患者」の見出しに出し、UI-3-6 と同じく、前に別の作業を開いていたときは「作業の患者が替わりました：架空 夏男」を `role="status"` で知らせ、見出しの枠を短い間だけ帯2と同じ `focus` の色の3px にする。
6. 書き込みの本文の `patientKey` と `expectedVersion` は、**いま K2 に描いている応答**から取る（K1 の行の値を使わない）。K6 で台帳も終えるときの `endEnrollment.expectedVersion` も、いま描いている応答の `enrollment.version` から取る（K1 の「台帳の要確認」の行や古い読みの版を使わない）。書き込みの後と 409 の後の読み直しも 3 と同じ回の印で当てる。

#### 配置（1366×768。上から。#825 で器に載せ替えた形）

```
| この作業の患者（動かない。2px の枠）                                                       |
|   患者ID 0001234  架空 夏男（大きく太く）  カクウ ナツオ  1974/05/12（満52歳）  男性         |
|   ほかに開いている作業（あるとき）  同じ読みの患者がいます（あるとき）  連携元：本体  ［本体で患者を開く］   |
| 見出し：受診中断の対応　状態：開いている（担当：看護師A）            ［一覧に戻る］（動かない）         |
| 知らせ（あるときだけ：操作の結果、作業・患者が替わったこと。動かない）                                |
|==== ここから下だけがスクロールする ====================================================|
| 節1 拾った理由と抽出の後の印                                                               |
| 節2 連絡先（電話番号）と予定の経過（日付・曜日・時刻・状態・取り消しの理由）、最終受診日                     |
| 節3 連絡の記録（新しい順。誤記の印のある行を含む）＋ K4 の書式（開いたとき）                           |
| 節4 担当と引継ぎの履歴（メモを含む）                                                         |
| 節5 閉じた理由（閉じた作業だけ。閉じた職員・日時・閉じ方・予約・メモ）                                  |
|==== ここまでがスクロールする ========================================================|
| 操作の帯：［自分に割り当てる］［担当を決める／引き継ぐ］［連絡を記録する］   （右の端に）［作業を閉じる］［作業を取り消す］（動かない） |
```

- 面は1つで、節の並びだけがスクロールする。操作は本体の下に留める帯に置く（`experience-design.md` 3.1・4節。連絡の記録や次回の目安を読んでいる所からも押せる）。主な操作（塗り）は1つだけにする：［自分に割り当てる］があればそれ、なければ［連絡を記録する］。K4 を開いている間は K4 の［記録する］。
- 閉じた作業、操作の権限がない職員、読み込み中・失敗のときは、操作の帯を出さない。
- 知らせは区画の外に出すので、下の方で押した操作の結果も見える（UI-6-9）。

- 「この作業の患者」の見出しは、帯2と同じ項目・同じ順（患者ID・氏名・カナ・生年月日と年齢・性別。UI-3-1）で、帯2の直下の、スクロールする区画の外に固定する（UI-2-1 の考え方。スクロールして連絡の記録を入れているときも見える）。帯2・この見出し・画面の見出しの高さは、1366×768 で合わせて画面の高さの3分の1以下にする（UI-2-7 の考え方を広げた。12.10）。
- 「この作業の患者」の見出しの患者IDは、選択してコピーできる（UI-3-9。電話をかける前に本体で確かめるとき）。
- 連絡先：連携元が電話番号を返すときは電話番号を出す（数字の見分けやすい字体。UI-8-5）。返さないとき（連携元が本体）は「電話番号は本体の患者の画面で確かめてください」と出し、［本体で患者を開く］を隣に置く（`fhir-read-api.md` 10.3）。
- 予定の経過は、日付（曜日）・時刻・状態・取り消しの理由を古い順の表で出す（CASE-02 の場面3「予約の履歴（D+21 に取り消し）」）。時刻は API に足す（12.11 の2）。
- 閉じた作業（`done`・`cancelled`）は、見出しの状態を「対応済み（予約あり：2026/12/14（月）10:00）」「取消（誤って作った）」のように文字で出し、書き込みの操作は［誤記の印を付ける］だけを残す（5.2。閉じた作業にも印は付けられる）。ほかの操作のボタンは出さない（押せないボタンを並べて迷わせない）。
- 主担当（台帳の）は、作業の詳細に読むだけで出す（「主担当：看護師A」）。主担当を変える画面はこのチケットでは作らない（12.12）。
- ［自分に割り当てる］は、担当なし・担当が無効のときだけ出す。担当（有効）がいるときは出さず、［引き継ぐ］（K3。先の職員とメモを確かめる）だけにする（サーバーは担当がいれば `handoff` として受けるので、確かめなしに他人の作業を引き取る道を画面に作らない）。
- 「同じ読みの患者がいます」は K1 で読んだ一覧から判定する（12.4）。K1 を通らずに K2 を開いたとき（URL・再読み込み）は判定していないので、見出しに「同じ読みの患者の確かめ：この開き方ではしていません」と出し、印がないことを「いない」と読ませない（UI-6-10。12.12）。

#### 状態ごとの表示（K2）

| 状態 | 表示 | 操作 |
| --- | --- | --- |
| 読み込み中 | 「作業を読み込んでいます…」。前の作業の中身は消してある（開いたときの動きの2） | 押せない |
| 作業が見つからない（404） | 「この作業は見つかりません（ほかの医療機関の作業か、ない作業です）。一覧に戻ってください」 | ［一覧に戻る］だけ |
| 読み込みの失敗（通信・500） | 「作業を読み込めませんでした。［読み直す］を押してください」。空の作業と同じ見た目にしない（UI-6-10） | ［読み直す］［一覧に戻る］だけ |
| 権限なし（403） | UI-6-6 | ― |
| **連携元を読めない（`patient.readable=false`）** | 「この作業の患者」の見出しに、患者IDと「連携元からこの患者を読めませんでした（氏名・予定・受診・連絡先は分かりません）」を注意の形（UI-6-9）で出す。読めなかった理由（連携元が止まっている／連携元で見つからない など。12.11 の8）を文で添える。節2の最終受診日・予定の経過・電話番号は「分かりません（連携元を読めません）」と出し、「受診なし」「予定なし」「電話番号なし」と同じ文・見た目にしない | 連絡の記録・担当・取消はできる（作業は患者の鍵で結び付いている）。K6 の「予約あり」は「連携元を読めないため、予約の候補を出せません」と理由を分けて出す（「予約がない」と書かない。12.7）。［予約を読み直す］で K2 を読み直す |
| **連携元での状態が「読める」以外（`sourceState`：死亡・使われていない記録 など）** | 「この作業の患者」の見出しの氏名の隣に、状態の文（`SourceStateText` と同じ言葉。例「連携元で死亡」）を注意の形で出す。電話番号を出す構成では、電話番号の隣にも同じ文を出す（電話をかける前に必ず目に入る位置）。判断や勧めの文（「連絡しないでください」など）は足さない（ADR-0007。事実だけを出す） | 操作は変えない（閉じ方・台帳の扱いは職員が決める） |


#### 操作ごとの重さ（ui-guidelines 5節の当てはめ）

| 操作 | 段 | 確かめ方 | 理由 |
| --- | --- | --- | --- |
| 自分に割り当てる | 軽い | 確かめの画面を出さない。結果を K2 に「自分に割り当てました」と残す（UI-4-7）。誤りは引継ぎで直せる | 担当なしの作業に毎日行う操作（CASE-02 の場面3）。押す場所が K2 だけなので、患者は見出しで見えている |
| 担当を決める（他の職員）・引き継ぐ | 中くらい | K3 のダイアログで、先の職員とメモを入れる。ダイアログに作業の患者（氏名・患者ID・生年月日）を出す | 追記で残るが、引継ぎの先を誤ると作業が他人の一覧に移り、気づかれにくい |
| 連絡を記録する | 記録（書き換えられない。誤記の印で訂正） | K4 の書式。確かめの画面は重ねない（UI-5-8）。書式の見出しに「架空 夏男さん（患者ID …）への連絡を記録する」と患者を書く | 1日に何度も行う。確かめを足すと読まずに押す癖がつく（P-07）。消せない代わりに誤記の印がある |
| 誤記の印を付ける | 重い | K5。患者と、印を付ける試みの中身の全体を出し、理由を必須にする | 取り消せない。閉じた作業では次の抽出の拾い直しに効く（6.4） |
| 作業を閉じる | 重い | K6。患者・閉じ方・予約（日時）・メモの全体を出す | 閉じた作業は開き直せない。誤って閉じると、拾い直しの日数を使わない既定では二度と拾わないことがある（HZ-219） |
| 作業を取り消す | 重い | K7。患者・理由・メモ | 取り消せない |
| 台帳の登録を終える | 重い | K8。患者ID・連携元での状態・理由・メモ | 以後その患者を拾わない |

- 重い操作のボタン（［作業を閉じる］［作業を取り消す］）は、よく使う操作（割り当てる・連絡を記録する）の並びから間を空け、右寄せの別のまとまりにする（UI-2-6）。［作業を取り消す］は［作業を閉じる］より目立たない形（枠だけのボタン）にする。
- 重い操作に近道のキーを付けない（UI-5-5）。このチケットでは近道のキーを足さない。

### 12.6 K3・K4：担当を決める・引き継ぐ、連絡を記録する

**K3（ダイアログ）**

```
| 担当を決める（担当なし）／引き継ぐ（今の担当：看護師A）                     |
| 作業の患者：架空 夏男  カクウ ナツオ  1974/05/12（満52歳）  男性  患者ID 0001234 |
| 次の担当：( ) 自分（看護師A） ( ) 看護師B …（1人1行。作業を扱える職員だけ。氏名と職種） |
| 引継ぎのメモ（任意）：［                                   ］（○字まで）        |
| 割り当てられない理由：次の担当を選んでください。（選ぶまで）                         |
|                       ［やめる］          ［引き継ぐ］／［割り当てる］           |
```

- 候補は、作業を扱える（`care.task.handle` を持つ）有効な職員だけ（6.5・6.8。API は 12.11 の4）。今の担当は候補から外す。自分も候補に入れる（「自分（看護師A）」と書く）。候補の行は「氏名・職種」を出し、同じ氏名の職員が候補にいるときだけ職員のIDの末尾4文字を添える（同じ氏名の職員を見分けるため。引継ぎの先を誤ると気づかれにくい）。ログインの利用者IDは、なりすましの手がかりを広く配らないため API で返さない（#556 の PM の推奨。12.11 の4。受付の担当医の候補だけは、理由があって返す。`staff-administration.md` 21.8）。K1・K2 の担当の表示に見分けの印を添えるのは、まだしていない（12.12）。
- 実行のボタンの文字は、担当がないとき「割り当てる」、あるとき「引き継ぐ」（サーバーが `assign`・`handoff` を決めるのと同じ条件。UI-5-3）。
- 最初のフォーカスは「次の担当」。次の担当を選ぶまで実行のボタンは押せず、操作の列のすぐ上に「割り当てられない理由：次の担当を選んでください。」（引き継ぐときは「引き継げない理由：…」）と出す（UI-5-7）。スクロールするのは次の担当とメモだけで、患者・押せない理由・ボタンはいつも見える（VD-5-7。K5 も同じ）。
- メモは任意（REQ-808 の4）。メモは複数行の欄にし、Enter は改行にして送信に使わない（UI-7-5・7-8）。

**K4（K2 の中の書式。［連絡を記録する］で開き、最初の欄にフォーカス）**

```
| 架空 夏男さん（患者ID 0001234）への連絡を記録する                                 |
| 試みた日：［2026/12/10］  時刻：［14:05］（今の日時が入っている。未来の日時は入れられません）  |
|   例：2026/12/22           24時間制。例：09:55                                        |
| 方法：(●電話) ( 郵送) ( 対面) ( その他)                                          |
| 結果：( つながった) ( つながらない) ( 伝言を残した) ( 番号が違う) ( その他)   ← 既定なし      |
| メモ（方法か結果が「その他」のときは必須）：［                                 ］            |
|                                   ［やめる］  ［記録する］                            |
```

- 既定値：試みた日時は今（開いた時刻。日本時間）、方法は「電話」（最も多い【推測】）。**結果は既定を置かない**（選び忘れで「つながった」などが入る誤りを防ぐ）。
- 結果を選ぶまで、また「その他」でメモが空のうちは［記録する］を押せず、理由を欄の近くに文字で出す（UI-5-7、REQ-807 の4）。試みた日と時刻は文字の欄（VD-5-9。`-` 区切りと数字だけも受ける）で、読めないときは欄の下に「試みた日は 2026/12/22 の形で入れてください。」「時刻は 24時間制の 09:55 の形で入れてください。」と出す。この誤りの文の1行の高さと幅は、いつも空けておき、欄を離れて文が出たときに、押そうとした結果や次の欄を動かさない（動くと、押し直しが方法の行に当たり「電話」が「対面」に変わる。#825）。未来の日時は欄の近くで知らせる（UI-6-4。サーバーも 422 `attempted-at-in-future`）。
- `clientRequestId` は K4 を開いたときに作り、送信に失敗して押し直すときは同じ値を使う（二重に記録しない。8.2）。記録できたら書式を閉じ、次に開いたときは新しい値を作る。送信の間は「記録しています…」と出してボタンを押せなくする（UI-5-6）。
- **書いている間にもう一度［連絡を記録する］を押したとき**は、書式を作り直さず、書式の見出しを区画の上の端に寄せて「試みた日」に戻るだけにする。入力・欄の誤り・失敗の知らせ・`clientRequestId` は変えない（作り直すと同じ連絡が2件残りうる）。送信の間は何もしない。新しい書式になるのは、記録できた後、［やめる］の後、`patient-mismatch` で閉じた後だけ（#825）。
- 記録できたら K2 を読み直し（12.5 の回の印で当てる）、「連絡を記録しました（14:05 電話・つながらない）」と K2 に残す（UI-4-7）。
- 留守番電話に用件を残さない配慮（CASE-02 の場面4）は、職員の運用で、画面は文面を出さない（F-26）。

### 12.7 K5〜K8：重い操作のダイアログ

共通：ダイアログの最初に、作業の患者（氏名・カナ・生年月日と年齢・性別・患者ID）を出す（UI-5-1）。最初のフォーカスは、選ぶ欄か理由の欄で、実行のボタンにしない（UI-5-4）。Enter だけで実行しない。Esc で閉じ、開く前のボタンにフォーカスを戻す（UI-7-6）。送信中は押せなくし、フォーカスはダイアログの中に残す。

**K5 誤記の印を付ける**：印を付ける試み（試みた日時・方法・結果・メモ・記録した職員と日時）を全部出す。理由は必須（空白だけも不可。空のうちは「誤記の印を付けられない理由：理由を入れてください。」と出す）。メモは書いたとおりの改行で出す（UI-8-10）。ボタンは「誤記の印を付ける」。印の付いた試みは K2 の連絡の記録に残し、行の上に「誤記の印あり（理由：…、印：看護師B 2026/12/10 15:02）」の帯を付け、灰系の背景にする。**打ち消し線は使わない**（UI 4節の表の「取消」と同じ。読めなくなるため）。5.2 の「取り消し線と理由つきで出す」は、この形で満たす（取り消し線の代わりに帯の文字で示す。12.12）。

**K6 作業を閉じる**

```
| 作業を閉じる（閉じた作業は開き直せません）                                          |
| 作業の患者：架空 夏男  カクウ ナツオ  1974/05/12（満52歳）  男性  患者ID 0001234        |
| 閉じ方：                                                                     |
|  ( ) 予約あり　→ 予約を選ぶ：( ) 2026/12/14（月）10:00 予約済み                          |
|  ( ) 受診を確かめた（「条件に当たらなくなった」の印があるときだけ）                          |
|  ( ) 他院へ移った　→ 台帳の登録も終えますか：( ) 終える ( ) 終えない（既定なし）            |
|  ( ) 本人が受診を望まない（メモ必須）                                                |
|  ( ) 連絡がつかない（連絡の記録が1件以上あるときだけ）                                   |
|  ( ) その他（メモ必須）                                                          |
| メモ：［                                                         ］               |
| 閉じる内容：対応済み（予約あり：2026/12/14（月）10:00）                                  |
|                         ［やめる］           ［作業を閉じる］                           |
```

- 閉じ方は既定を置かない。選べない閉じ方は、押せない形で出し、横に理由を文字で出す（「連絡の記録がないため選べません」「条件に当たらなくなった印がないため選べません。受診を確かめたなら、次の抽出で印が付いてから閉じるか、その他とメモで閉じてください」。REQ-809 の1、HZ-219）。隠さない（なぜないのか迷わせない）。
- **予約あり**：K2 の予定の経過のうち、状態が予約済み・仮の予約で、開始が今日以後のものだけを候補に出す（6.5。判定はサーバーが最後に行う）。候補が1つでも既定で選ばない（選ぶ一手で日時を読ませる）。候補がないときは「この患者の今日以後の予約が連携元にありません。予約を取ってから、［予約を読み直す］を押してください」と出し、［予約を読み直す］（K2 の読み直し。回の印で当てる）を置く。候補の行には日付・曜日・時刻・状態を出す（UI-8-7）。
- **他院へ移った**：台帳の登録も終えるかを「終える」「終えない」から選ばせる（既定なし。自動では終えない。REQ-809 の1）。`care.enrollment.manage` を持たない職員（管理栄養士・医事職員）には選択を出さず、「台帳の登録を終えるのは医師・看護師です。終えるかは医師・看護師に頼んでください」と文で出す。「終える」を選んだら、終える理由は「他院へ移った」に決まり、ダイアログの「閉じる内容」に「台帳の登録も終える」と書く。作業を閉じることと台帳を終えることは、`POST /tasks/{id}/close` の1つの要求（本文の `endEnrollment: { expectedVersion }`）で行う（12.11 の6。片方だけ済んだ状態を作らない）。画面から台帳の終了を2回目の要求（`POST /enrollments/{id}/end`）として送る道は作らない。台帳の版が古い（409 `enrollment-version-conflict`）・台帳がすでに終わっている（409 `enrollment-not-active`）ときは、作業も閉じていないので、12.8 のとおり読み直して選び直させる。
- 「閉じる内容」の行に、送る内容（閉じ方・予約の日時・台帳も終えるか・メモの先頭）を1行でまとめて出す（UI-5-1 の「内容の全体」）。
- 予約ありの候補がないとき、患者を連携元から読めなかった（12.5 の状態の表）なら、「この患者の予約がありません」と書かず、「連携元を読めないため、予約の候補を出せません」と分けて出す。
- 送った結果が 409 `appointment-not-for-patient`・422 `appointment-not-bookable` なら、「選んだ予約は、この患者の今日以後の予約として確かめられませんでした。作業は閉じていません」と出し、予定を読み直す。503 なら「連携元を読めないため、予約を確かめられません。作業は閉じていません。予約ありで閉じるのは連携元が読めるときです。急ぐときは、その他とメモで閉じることもできます」（REQ-809 の4）。

**K7 作業を取り消す**：理由（誤って作った・重複・その他）は既定なし、その他はメモ必須（REQ-809 の2）。ダイアログに「取り消しは『この患者に対応が要らない』という意味ではありません。」と書き（6.4。取消を「対応済み」の代わりに使う誤りを防ぐ）、続けて、この後に新しい作業ができるかを場面ごとに書き分ける。場面分けと文は、受診中断が `next-visit-follow-up.md` 12.3、検査の結果なしが `missed-lab-follow-up.md` 12.6（いつも新しい作業ができるわけではない。#1058）。ボタンは「作業を取り消す」。

**K8 台帳の登録を終える**（K1 の「台帳の要確認」から）：患者ID・連携元での状態・その状態になってからの日・主担当・開いた作業の有無を出すと登録の開始日を出す（`enrollmentsToCheck[].startedAt`。氏名のない行での取り違えに気づく手がかりを増やす）。理由（他院へ移った・死亡・その他）は既定なし、その他はメモ必須（REQ-802 の1）。ボタンは「登録を終える」。この行には氏名がない（5.3）ので、ダイアログに「氏名を出せない患者です。本体か連携元で患者IDを確かめてから終えてください」と書く。

### 12.8 書き込みの失敗と、同時に別の人が変えたとき

| 応答 | 表示 | 入力 |
| --- | --- | --- |
| 409 `patient-mismatch` | 「画面の患者と作業の患者が一致しないため、記録しませんでした。入れた内容は、送ったときに画面に出ていた患者（架空 夏男・患者ID 0001234）についてのものなので、この作業には使いません。作業を開き直します」と誤りの形で出し、K2 を読み直す。捨てた入力は、知らせの中に読むだけの文で「前の画面の患者（架空 夏男）について入れた内容」として示してよい（書式には戻さない。押し直しの道を作らない） | **捨てる**。K4 の書式・K3・K5〜K7 のダイアログを閉じ、入力を消す。`clientRequestId` も捨てる。入力が描いていた患者は作業の本当の患者と違っていたので、読み直した患者へ同じ入力を送れないようにする（REQ-204 の3、HZ-006） |
| 409 `version-conflict`（患者は同じ） | 「この作業は、開いた後に変わりました（引継ぎ・閉じる など）。最新の内容を読み直しました。確かめてからもう一度押してください」。誰がいつ変えたかを API が返せば「看護師B が 14:10 に引き継ぎました」と書く（UI-6-7。12.11 の3）。変えたのが自分（別のタブ）なら「別の職員」と書かない | 残す |
| 409 `task-closed` | 「この作業はすでに閉じています（閉じた職員・日時）。連絡を記録するには、開いている作業が要ります」。K2 を読み直す | 残す（書式は出せないので、書いていた日時・方法・結果・メモを「連絡の記録」に読むだけの文で出し、職員が閉じるまで残す。ほかの操作の後の読み直しで閉じたと分かったときも同じ。#1492） |
| 409 `already-assignee` | 「この職員はすでにこの作業の担当です（ほかの職員がほぼ同時に割り当てたかもしれません）。最新の内容を読み直しました」。K2 を読み直す | ダイアログを閉じる（同じ結果になっているため） |
| 409 `concurrent-write` | 「ほかの記録と同時に送られたため、記録しませんでした。読み直しました。もう一度押してください」。K2 を読み直す | 残す |
| 409 `already-retracted`（K5） | 「この記録には、すでに誤記の印が付いています（印を付けた職員・日時）」。K2 を読み直す | ダイアログを閉じる |
| 422 `not-an-attempt`（K5） | 「誤記の印は、連絡の記録にだけ付けられます」。K2 を読み直す | ダイアログを閉じる |
| 422 `outcome-not-allowed`（K6） | 「この閉じ方は、いまの作業の状態では選べません（条件に当たらなくなった印がない／連絡の記録がない）。読み直しました」。K2 を読み直し、選べない閉じ方の理由を出し直す | 残す（閉じ方の選択だけ外す） |
| 409 `enrollment-version-conflict`（K6 で台帳も終える） | 「台帳の登録が、開いた後に変わりました（主担当の変更など）。作業も台帳も変えていません。読み直したので、確かめてからもう一度押してください」 | 残す |
| 409 `enrollment-not-active`（K6）・409 `enrollment-ended`（K8） | 「台帳の登録は、すでに終わっています。作業は閉じていません（K6）／何も変えていません（K8）。読み直しました」。K2 か K1 の一覧を読み直す | 残す（K6）／閉じる（K8） |
| 409 `client-request-id-reused` | 「前に送った内容と違うため、記録しませんでした。前に送った分は記録されていることがあります。読み直した連絡の記録と内容を確かめて、もう一度［記録する］を押してください」。K2 を読み直し、次に押すときは新しい `clientRequestId` で送る。K5 も同じ（1回目で印が付いていれば、次に押すと `already-retracted` で窓が閉じ、直した理由は記録していないと知らせる。#1492） | 残す |
| 422 `invalid-assignee` | 「選んだ職員は、いまは作業を扱えません。別の職員を選んでください」。候補を読み直す | 残す |
| 422 `attempted-at-in-future` | 試みた日時の欄の近くに「未来の日時は入れられません」 | 残す |
| 通信の失敗・500 | 「記録できませんでした。入力は残っています。通信を確かめて、もう一度［記録する］を押してください」（UI-6-2）。押し直しは同じ `clientRequestId` | 残す |
| 403 | UI-6-6（まずセッションを問い直す。ロック中ならロック画面へ） | ― |
| 上の表にないそのほかの 4xx | 「記録しませんでした（理由：応答の `title`）。読み直しました」。一般の失敗の文に黙って落とさず、記録していないことを必ず書く。K2 を読み直す | 残す |

- 入力を残すのは、作業の患者が送ったときに描いていた患者と同じだと分かっている応答（`version-conflict`・`task-closed`・通信の失敗など）だけ。`patient-mismatch` では残さない。
- 応答を待つ間は、K4 の書式と K3・K5〜K7 のダイアログの入力を書き換えられない（UI-5-10 の(3)、HZ-110。#1492）。`already-assignee`・`already-retracted` などでダイアログを閉じるときは、入れていたメモ・理由を「いま送ったメモ（理由）は記録していません」と知らせに足す。
- 書き込みの結果が分からない（応答が来ない）まま K2 を離れようとしたら、「記録できたか分かりません。一覧に戻る前に作業を読み直してください」と知らせる。
- サーバーの答えを出し続けるときは、どの入力への答えかを一緒に持ち、入力が変わったら消す（`lessons.md`「画面」、#259）。

### 12.9 用語（画面に出す言葉）

| 画面に出す言葉 | 意味・API の値 | 使わない言葉 |
| --- | --- | --- |
| 継続管理 | この機能のまとまり（左の列の名前） | ケア、フォローアップ |
| 対応候補／作業 | 抽出で拾った患者ごとの作業（`care.task`） | タスク、チケット |
| 開いている（作業） | `open` | 未完了、オープン |
| 対応済み（閉じ方） | `done`（閉じ方を括弧で添える） | 完了、クローズ |
| 取消（作業） | `cancelled` | 削除 |
| 担当／担当なし／担当が無効 | `assignee`。無効は作業を扱えない職員 | アサイン |
| 割り当てる／引き継ぐ | `assign`／`handoff`。自動は「自動で割り当て（主担当）」 | ― |
| 連絡の記録 | 連絡の試み（`contact_attempt` の `attempt`） | コンタクト |
| 誤記の印 | `retraction` | 取り消し（作業の取消と紛れる）、削除 |
| 電話・郵送・対面・その他 | 方法 `phone`・`letter`・`in_person`・`other` | ― |
| つながった・つながらない・伝言を残した・番号が違う・その他 | 結果 `reached`・`not_reached`・`message_left`・`wrong_number`・`other` | 不通 |
| 予約済み・仮の予約・来院せず・取り消し・受診済み | 予定の状態 `booked`・`pending`・`noshow`・`cancelled`・`fulfilled` | noshow、キャンセル |
| 台帳／台帳の要確認 | `care.enrollment`／`last_source_state` が読める以外 | エンロール |
| 抽出 | `extraction-runs` | バッチ、スキャン |
| 患者ID | 連携元の患者の鍵の値（連携元が本体なら本体の患者ID） | 患者番号（本体の画面と言葉をそろえる。UI 9節） |

連携元が本体でない構成のときに、患者IDを「連携元の患者番号」と書き分けるかは、外の連携元につなぐときに決める（12.12）。

### 12.10 共通の決まりの当てはめと、外れるところ

| 決まり | 当てはめ |
| --- | --- |
| UI-2-1・2-7 | 帯1・帯2に加えて、K2 では「この作業の患者」を上に留める。1366×768 で、帯1・帯2・この見出しで高さの3分の1以下（UI-2-7 の「帯1・帯2で4分の1以下」に、この見出しの分を足した。外れる理由：患者を見分ける表示を、スクロールで隠さないことを優先する） |
| UI-3-1・3-2・3-7 | K2 の見出しと K3〜K7 のダイアログに、患者ID・氏名・カナ・生年月日と年齢・性別。帯2は「患者を開いていません」で、画面の患者と食い違わない（12.2） |
| UI-3-6・3-8 | 作業を替えたときの知らせ（12.5 の5）。保存していない入力の知らせは K1 へ移る時点で殻の共通の確かめとして出し、K1 では本体の患者を閉じず、K2 に入るときに閉じる（12.2） |
| UI-3-10 | K1 の行の患者の欄。同じ読みの印は一覧の中だけで判定（12.4。限界は 12.12） |
| UI-4-1・4-3 | 作業の状態・担当・抽出の後の印・連絡の結果をすべて文字で出す。行の色で状態を表さない |
| UI-4-5 | 誤記の印のある試みは、帯の文字で示し、打ち消し線を使わない（K5） |
| UI-5-1〜5-7 | 12.5 の重さの表と 12.7 |
| UI-6-1〜6-10 | 12.4 の状態の表と 12.8 |
| UI-7-1〜7-8 | 12.13 |
| UI-8-4 | 赤系は誤りの知らせだけ。経過日数・担当なし・台帳の要確認に赤を使わない（注意の形と文字で出す） |
| 0.2（ADR-0007） | 優先度・点数・順位・経過日数による色分け・「連絡を勧める」文を出さない。条件の文はサーバーの事務的な条件の文だけ |

### 12.11 画面のために API に足すもの（CareSupport の足りない分。#556 の実装で足す）

1. `GET /conditions` に、連携元の種類（`sourceKind`：`zero`・`fixture` など）を足す。［本体で患者を開く］を連携元が本体のときだけ出すため。
2. `GET /tasks/{id}` の `appointments[]` に開始の日時（`start`）を足す。`lastAppointment` も同じ。予約ありで閉じるときに、日付だけでは同じ日の別の予約と見分けられないため。
3. `409 version-conflict` の本文に、最後に変えた職員の表示名・日時・変えたのが自分か、を足す（UI-6-7。`ui-guidelines.md` 12節の未決と同じ形）。足せないときは画面は 12.8 の「誰が」なしの文にする。
4. 担当の候補の読み：`GET /api/care/staff-candidates`（`care.task.handle`）。`ListStaffWithOperationAsync`（6.8）の結果（職員のID・表示名・職種）と、自分か（`isCurrentUser`）を返す。ログインの利用者IDは返さない（#556 の PM の推奨。同じ氏名の見分けは職員のIDの末尾で行う。12.6）。Access の公開の口は職種も返すように変えた。職種は `ui-writing.md` 6節の言葉で出す。
5. `GET /tasks` の `stillMatchingAfterClose[]` に、連携元の患者の表示（`patient`。一覧の行と同じ形。読めなければ患者IDだけ）を足す。また、行ごとの担当に「自分か」（`assignee.isCurrentUser`）を足す（セッションの応答に職員のIDがないため。「自分の作業」の件数を、1回の読みで出す）。
6. 作業を閉じるときに台帳も終える（他院へ移った）。形は PR #581 の設計担当のレビューで決めた（この節と 5.1・5.2・8.2〜8.5 の本文は、#556 の実装の PR で揃える）。
   - `GET /tasks/{id}` に `enrollment`（`enrollmentId`・`version`・`status`・`primaryStaff`）を足す。
   - `POST /tasks/{id}/close` の本文に、任意の `endEnrollment: { expectedVersion }` を足す。`expectedVersion` は K2 に描いている応答の `enrollment.version`（12.5 の6）。受け付けるのは `outcome='transferred'` のときだけで、それ以外で送れば 400。
   - 認可：`care.task.handle` に加えて `care.enrollment.manage` を持つときだけ。持たなければ 403 で何も書かない（片方だけ済んだ状態を作らない）。
   - 台帳の `end_reason='transferred'`、`end_note` は閉じるときの `note`。台帳の版が古ければ 409 `enrollment-version-conflict`、台帳がすでに終わっていれば 409 `enrollment-not-active`（どちらも作業も閉じない。表示は 12.8）。患者の鍵の照らしは作業に対する1回（作業と台帳は複合の外部キーで同じ患者。5.2）。
   - 監査は `care.task_closed` と `care.enrollment_ended` の2件を同じトランザクションで残す。
   - 画面から2回目の要求で台帳を終える道は作らない（12.7）。
7. 閉じ方と記録の条件をサーバーでも確かめる（画面で押せなくするのは補助。ADR-0005。`care.md` の「作ったものとの差」の REQ-807 の4・REQ-809 の1・2）。形は設計担当のレビューで決めた。
   - `TaskOutcome` に `visit_confirmed`（受診を確かめた）・`declined`（本人が受診を望まない）を足す（CHECK と移行ファイル）。
   - `visit_confirmed` は作業の `last_match_state='no_longer_matching'` のときだけ、`unreachable` は誤記の印の付いていない `attempt` が1件以上のときだけ。違えば 422 `outcome-not-allowed`（8.5 に足す）。
   - `declined`・`other`（閉じる）と `cancel` の `other` は `note` 必須（空白だけも不可）。`POST /tasks/{id}/contacts` の `method`・`result` が `other` なら `note` 必須。
   - **前からある行と前の書き出し**（PR #615 の臨床安全レビュー必須1）：この PR より前の API は、`other` の閉じ方・取消・連絡をメモなしで受け付けていた。そうした行は確定した記録で、後からメモを作って書き足さない（記録の書き換えになる）。また、書き出しの版11（#560）と main の版12は、そうした行を正しいものとして含みうる。そのため、メモ必須を次のように分ける。
     - `declined`：この PR で足した値で、前からある行にも前の書き出しにもない。DB の CHECK `ck_task_note_required`（`close_note IS NOT NULL OR outcome IS DISTINCT FROM 'declined'`）でも守る。取り込みでは、DB の前にアプリで確かめ、メモのない `declined` の作業を規則 `care.close_note_required` で拒む（`tenant-export.md` 17.11）。
     - `other`（閉じ方・取消の理由・連絡の方法と結果）：新しく書く行だけをサーバー（`CareTaskEndpoints`）で確かめ、DB の CHECK にしない。CHECK を `NOT VALID` で足す案は、取り込み（新しい INSERT）で効いてしまい前の書き出しを止めるので採らない。新しい行と前の行を見分ける列（規則の版の印など）を足す案は、書き出しの形を変える（版を上げ、前の版の行の印を決める）割に、守るものがメモの有無（記録の詳しさ）で患者の取り違えにはつながらないので採らない。
     - 画面は、メモのない「その他」の前からある行を、そのまま（メモの欄を空で）出す。
     - 試験：`Issue556LegacyOtherWithoutNoteTests`（メモのない「その他」の行がある DB で移行が通る、そうした行を含む書き出しを取り込める、メモのない `declined` の書き出しは符号で拒む）。
8. 読めなかったことと、なかったことを分けて返す（臨床安全レビュー 必須1。12.4・12.5 の状態の表）。`GET /tasks` の行と `GET /tasks/{id}` の `patient` に、`readable=false` のときの理由（`unreadableReason`：`source-unavailable`（連携元が止まっている・時間切れ）・`not-found`・`key-system-mismatch`・`source-not-configured`・`identity-mismatch`・`identity-unconfirmed`・`ambiguous`・`malformed` の8つだけ。後の`identity-*` の2つは 6.7 の本人の照らし。これ以外の値は返さず、画面は知らない値を「読めなかった理由は分かりません」と出す（#556 の PM の推奨。状態のコードをそのまま流さない）。`inactive` は連携元が読めたとき（`readable=true`）の `sourceState` で返し、読めなかった理由にはしない）を足す。画面は `readable=false` のとき、`lastVisitDate`・`lastAppointment`・`appointments`・`phone` の値（`null`・空）を「ない」と読まず、すべて「分かりません」と出す（値でなく `readable` で出し分ける）。`readable=true` のときは `sourceState` を今のとおり返す。今の実装（`ReadPatientAsync` の `fallback`）は読めなかったときに `lastVisitDate=null`・`appointments=[]` を返し、受診も予定もないときと区別できない（main に前からある形。#273）。

### 12.12 未決事項と限界

| 項目 | 扱い |
| --- | --- |
| 同じ読みの印を一覧の中だけで判定する限界（台帳にない同じ読みの患者、閉じた作業の患者は見ない） | 推奨。連携元に氏名・カナの検索を足すとき（M5-03、REQ-801 の3）に、サーバーで「同じ読みの患者が連携元にいる」を返す形を決める。→ K2 で返す形を `care-enrollment.md` 12節に書いた。K1 の一覧は今のまま |
| 自分の開いた作業をまとめて引き継ぐ操作（休みの前に数件） | このチケットでは作らない（1件ずつ K3）。まとめて引き継ぐと、1つの操作で複数の患者に書くことになり、患者ごとの照合の形を設計し直す要るため。件数が多くて手間になることが CASE-02 の計測や観察で分かったら、別のチケットで考える |
| 主担当を変える画面と、その履歴（REQ-802 の6） | K2 では主担当を読むだけ。変える画面は台帳の登録の画面（M5-03）と一緒に作る（台帳の操作を1か所にまとめるため）。`care.md` の「作ったものとの差」は M5-02 としているので、PM が M5-02 か M5-03 のどちらで直すかを決める。→ 履歴の表を `care-enrollment.md` 8.3 で設計した（M5-03 の実装で、画面と一緒に作る） |
| 連携元が本体でない構成で「患者ID」と書くか（12.9） | 外の連携元につなぐとき |
| 5.2 の「取り消し線と理由つき」との違い | 閉じた。12.7 の K5 の形（帯の文字・灰系の背景、打ち消し線なし。UI-4-5）を正とする（設計担当の決定）。5.2 の最後の箇条の文は、#556 の実装の PR で直した |
| K1・K2 の担当の表示で、同じ氏名の職員を見分ける印 | まだしていない（K3 の候補だけ）。同じ氏名の職員がいる医療機関で引継ぎの誤りが問題になったら足す |
| 12.8 の「記録できたか分かりません」（応答が届かなかった）の後に K2 を離れるときの確かめ | 閉じた（#1386）。連絡の書式に入力があれば、K2 を離れる前（左の列・［一覧に戻る］・［本体で患者を開く］・［照合できなかった結果を開く］・F2・ログアウト）と、再読み込み・閉じる・戻るの前に確かめる。送っている間と、記録できたか分からない間は「記録できたか分かっていません」と書き、先に［記録する］をもう一度押すよう案内する（`web-shell.md` 2.2） |
| K1 を通らずに K2 を開いたときの同じ読みの印 | URL・再読み込みで K2 を直に開いたときは判定していない。印が出ないことを「いない」と読ませないよう、12.5 のとおり「この開き方では確かめていません」と出す。サーバーで判定する形は上の行と一緒に決める |
| 閉じた作業の期間の既定（30日） | 【推測】。観察で直す |
| 夜間の自動の抽出（10節）ができたときの K1 の開いたときの動き | 自動の抽出ができたら、開くたびの抽出をやめるかを決め直す |

### 12.13 主な操作の流れと手数（CASE-02。キーボードで。慣れた職員の最短の道）

前提：場面の始まりは、ログインした直後の業務画面（`case-comparison.md` 2節）。

| 場面 | 操作 | 手数の見込み |
| --- | --- | --- |
| 3（D+42 看護師A） | 左の列「継続管理（対応候補）」→（抽出と読み込み）→ 表の P2 の行へ移り Enter → K2 →［自分に割り当てる］ | 3〜4（行の移動を除く） |
| 4（D+42 看護師A） | K2 の［連絡を記録する］→ 結果「つながらない」を選ぶ → メモ（任意）→［記録する］（日時・方法は既定のまま） | 3（メモを除く） |
| 5（D+44 看護師A） | 左の列 → 絞り込み「自分の作業」→ P2 の行で Enter →［引き継ぐ］→ 次の担当「看護師B」→ メモを入れる →［引き継ぐ］ | 6（メモの入力を除く） |
| 6（D+45 看護師B） | 左の列 →「自分の作業」→ P2 の行で Enter →（節3で1回目の記録と引継ぎのメモを読む）→［連絡を記録する］→「つながった」→［記録する］→（予約を取る：［本体で患者を開く］→ 検索の結果の P2 を選ぶ → 本体の予約の操作。e2e では架空の連携元に予約を入れる準備で代える。9.4）→ 左の列で K1 に戻り、P2 の行で Enter →［作業を閉じる］→「予約あり」→ 予約（D+49 10:00）を選ぶ →［作業を閉じる］ | 継続管理の画面の中で 11〜12（本体の予約の操作を除く） |

- 場面6で、予約を取るために本体へ移り、戻ってから同じ作業を開き直す手数（2〜3）がかかる。予約の画面を K2 の中に置くと、本体の患者を開かずに本体の予約に書くことになり、患者の照合の形が別に要るので、このチケットでは作らない。計測で手数が目立てば、別のチケットで考える（12.12 に足す見込み）。
- Tab の順は、この作業の患者の見出し →［一覧に戻る］→ 節1〜5 → 操作の帯（よく使う操作 → 重い操作）の順（UI-7-2。見た目の順。#825 で操作を下の帯に移した）。K1 の表の行は ↑↓ で移り、Enter で開く。ダイアログは UI-7-6。
- 近道のキーは足さない（UI-7-7。足すなら一覧に先に足す）。

### 12.14 実装の後に何を見て確かめるか

実装者（PR の「確かめたこと」）と画面の確認（`ux-designer`）の両方で、架空の連携元に CASE-02 のデータを入れ、1366×768 と 1920×1080 で見る。

1. K1：条件・限界の文が畳まれずに出る。条件を2つとも使っていない設定で「何も拾っていない」と、設定が読めないときの文が別に出る（CASE-02-S5）。別の欄の件数が 0件でも出る。1366×768 で表が3行以上見える。
2. K1 → K2：本体の患者を開いた状態で、保存していない入力があれば K1 へ移る時点で知らせが出る。入力を捨てて K1 に移っても帯2は前の患者のままで、K2 に入ると帯2が「患者を開いていません」になる。K2 の見出しがスクロールしても見える。
3. **遅れた応答（HZ-007）**：作業 A（P2）の `GET /tasks/{id}` を止め、一覧に戻って作業 B（P2'。同じ読み）を開いた後に A の応答を届かせても、K2 に A の患者・連絡の記録が出ない。書き込み（連絡の記録・閉じる）の後の読み直しでも同じ（GET と POST の両方。`lessons.md`「画面」）。K1 の一覧の読みでも、絞り込みを「すべて」から「自分の作業」に替えた後に前の読みの応答を届かせても、前の絞り込みの行が出ない。
4. **患者の照合**：K2 で作業 A を描いた後、別のタブで同じ作業を閉じ、元のタブで連絡を記録すると `task-closed` の知らせが出て、入力が残る。本文の `patientKey` を書き換えて送ると 409 `patient-mismatch` の知らせが出て、何も書かれない（API の試験と、画面の試験の両方）。`patient-mismatch` の後は、書式・ダイアログが閉じて入力が残らず、押し直しで書けない（画面の試験）。
5. 重い操作（K5〜K8）：ダイアログに患者と内容の全体が出る。担当（有効）のいる作業に［自分に割り当てる］が出ない。K3 の候補で、同じ氏名の職員に見分けの印（職員のIDの末尾）が出る。Enter を続けて押しても実行されない。選べない閉じ方に理由の文が出る。予約の候補が今日以後の予約済みだけで、時刻が出る。
6. 二重送信：［記録する］を2回すばやく押しても、連絡の記録が1件。送信の失敗の後の押し直しで2件にならない。
7. キーボードだけで、場面3〜6を最後まで操作できる。フォーカスの印が見える。
8. 白黒にして（撮った画像で）作業の状態・担当なし・誤記の印・台帳の要確認が見分けられる。
9. 経過日数・担当なしの行に、色・点数・順位が付いていない（ADR-0007）。
10. `web/e2e/case02.e2e.ts` で場面3〜6を通し、12.13 の手数と待ち時間を `case-measurements.md` に記録する（`case-comparison.md` 2節の「時間をまたぐ症例」）。
11. **連携元を読めないとき**：架空の連携元を止めた（読みが失敗する）状態で K1 を開き直し（一覧だけ）、K2 を開くと、最終受診日・予定の経過・電話番号が「分かりません（連携元を読めません）」と出て、「受診なし」「予定なし」と同じ見た目にならない。K6 の「予約あり」の候補がないことの理由が「連携元を読めないため」と出る。連携元で死亡の患者の作業を K2 で開くと、見出しと電話番号の隣に「連携元で死亡」が出る。
12. **認可（API の試験）**：(a) `care.enrollment.manage` を持たない職員（医事職員）が `endEnrollment` を付けて閉じると 403 になり、作業も台帳も変わらず、閉じた・終えたの監査も残らない。(b) `staff-candidates` が別の医療機関の職員を返さない。(c) 409 `version-conflict` に足す変更者の情報は、作業を読める職員の応答にだけ載り、403 や「ない」の応答に載らない。

## 13. 実装の進め方とリスク区分（PM への提案）

チケットの「区分」は、割当・引継ぎの中で患者の同一性について新しい約束を作るなら A に上げる、としている。**この設計は新しい約束を作る**：連携元の患者の鍵（`SourcePatientKey`）で台帳・作業・連絡を患者に結び付け、書き込みのたびに鍵を照らす約束（6.5）と、閉じた作業の後に誰の作業にもならない患者を作らない約束（6.4、HZ-203）。ほかに、状態の意味（作業の状態と作り直しの規則）、認可（新しい操作4つ）、医療機関の分離（`care` の表）、監査（新しい操作の種類）の約束も作る。この提案とコードのレビューの必須1を受けて、**PM が #273 を `risk:A` に直した**。実装の PR には、`docs/process/design-and-verification.md` 2.2 の表のとおり、臨床安全とセキュリティのレビューをかける。

| 順 | 中身 | 担当 | 区分の案 | 依存 |
| --- | --- | --- | --- | --- |
| 1 | Core・Fhir・宿主のモジュール、`care` スキーマ、API、認可、監査、設定、架空の連携元、9.1・9.2 の試験、ADR-0027 の参照の向きの試験 | developer（受入テストを先に qa） | A | この設計メモと ADR-0027 の取り込み |
| 2 | 12節の画面の設計 → 画面の実装、`case02.e2e.ts`、`case-measurements.md` への記録 | ux-designer → developer | B | 1、PR #316 の取り込み |
| 3 | 報告（`docs/research/`）：確かめた範囲と確かめられない範囲（E2 の (a)〜(c)）、11.2 の一覧と #308 の照合、「その結果で何を変えるか」（M5 の残り、既存の電子カルテと組み合わせる場合の前提：相手に患者の識別子での検索・Appointment（`noshow` と `cancelled` の区別、`identifier`）・Encounter（`appointment` の参照）があること。EpisodeOfCare と Task の作成は要らない） | developer | B | 1・2 |

1〜3 を #273 の中の別々のPRにするか、子のチケットに分けるかは PM が決める。

## 改訂の記録

- 2026-12-05：v0.1。構造・データ・API を書いた（#273）。
- 2026-12-05：v0.2。PR #322 のレビューを反映した。必須：台帳の登録の連携元での状態と「台帳の要確認」の欄（6.7）、台帳の登録の前の確かめ（6.5、`GET /source-patients`、`confirmedBirthDate`）、誤記の印を同じ作業の試みに限る（5.2、印を別の API に分けた）、`clientRequestId` の再送の照らし（8.2）、設定が読めないとき（`FailSafe`）を「設定していない」と分けて見せる（6.1・7.1・8.1）、リスク区分 A（13節）。推奨：事実の指紋を作ったときのものに揃え「最後の予定」の順を決めた（6.4）、誤記の理由を必須に（5.2）、作業と台帳の鍵を複合の外部キーで守る（5.2）、`limitations` に先の予約の漏れを足した（6.2・8.1）、遡る期間に受診がないときの C2（6.3）、危険事象の申し送りの追加（11.1）、`ON CONFLICT DO NOTHING` と `pg_try_advisory_xact_lock` の取り方（6.1）、抽出の更新で `version` を上げない（6.6）、Access に足す公開の口と #84 への依存（6.8）。
- 2026-12-05：v0.3。PR #322 のセキュリティのレビューを反映した。必須：患者番号を URL に入れない（`GET /source-patients`・`GET /enrollments` を `POST /source-patients/lookup`・`POST /enrollments/search` にし、条件を本文に入れる。8.1・9.1・9.3）。推奨のうち設計で決めたもの：`care.extraction_run` を指す外部キーを遅らせて照らし、実行の行は追記だけのまま（5.2・6.1）、状態になってから最初の抽出を `source_state_since_run_id` で持ち、読みをしない実行では状態を更新しない（5.2・6.1・6.7）、誤記の印の先が印の行のときは 422 に揃えた（8.2・8.5）、閉じた作業にも誤記の印を付けられ、閉じた後の印は次の抽出で拾い直す（5.2・6.4）、e2e 用の口の認可と医療機関の決め方（9.1・9.4）。実装・#308 に回したもの：監査に患者の鍵を載せる形、FHIR の検索の値の確かめと逃がし、連携元の資格情報の置き場所（10節）。
- 2026-12-08：#308 の設計（`docs/specs/fhir-read-api.md`）で決めた未決の行に、行き先を書き足した（10節・8.4）。本文の決定は変えていない。
- 2026-12-08：#417 の実装（順2）で、4.2 の読みの時間の上限（既定 10 秒）を、`fhir-read-batch.md` 8.3 の2段（1回の口の呼び出し 10 秒・抽出の読み全体 30 秒）に直し、抽出が束の読みを使うことを書き足した。
- 2026-12-10：#555（M5-01）で継続管理の要求（`docs/requirements/care.md`）を書いたので、10節の未決の行に行き先を書き足した。本文の決定は変えていない。
- 2026-12-10：PR #565 の臨床安全レビュー必須1を受けて、6.5 と 11.1 の「打ち間違いもサーバーの照らしで止まる」と読める文を直した。`confirmedBirthDate` の照らしは (1) と (2) の間の入れ替わりへの守りで、打ち間違いへの守りは確かめの画面だけ。API の形は変えていない。
- 2026-12-10：v0.4。#556（M5-02）で 12節「画面と操作の流れ」を足した（画面設計担当）。作業の画面の患者と帯2の関係（12.2）、一覧・詳細・ダイアログの要素と重さ、患者の取り違えの守り（開いた回の印、応答の患者の照らし）、画面のために API に足すもの（12.11）。12.11 の6・7 は 5.1・5.2・8.2〜8.5 を変える。本文は #556 の実装の PR で揃える（PR #581 の設計担当の決定）。
- 2026-12-10：v0.4 の PR #581 のレビューを反映した。必須：12.11 の6・7・12.7・12.12 を設計担当の決定の形に揃えた（`endEnrollment: { expectedVersion }`、400・403・409、`outcome-not-allowed`。2つの要求に分ける表示を消した）、連携元を読めないとき・連携元での状態が「読める」以外のときの K1・K2 の表示（12.4・12.5 の状態の表、12.11 の8）、409 `patient-mismatch` の後に入力を捨てる（12.8）。推奨：患者IDを URL に載せない渡し方（12.2）、抽出を動かす範囲（12.3・12.4）、一覧の読みの回の印（12.4）、［自分に割り当てる］を出す条件と K2 を直に開いたときの同じ読みの印（12.5）、K3 の候補の利用者ID（12.6）、K8 の手がかり（12.7）、12.8 の応答の追加と既定の表示、12.14 の確かめの追加。
- 2026-12-10：#560（M5-06）で、11.1 に書き出し・取り込みの申し送りを足した（`tenant-export.md` 17節、ADR-0044）。PR #585 の臨床安全レビュー必須1を受けて、登録のときに確かめた生年月日を台帳に残し（5.2 の `identity_birth_date`、5.3）、連携元を読むたびに比べる本人の照らしを足した（6.7、12.11 の8）。実装は別のチケットで、#560 の実装より先に入れる（`tenant-export.md` 17.10 の4）。
- 2026-12-11：v0.5。#556 の実装で、12.11 で足した API（`endEnrollment`、閉じ方の追加と `outcome-not-allowed`、必須のメモ、`lastChange`、`GET /staff-candidates`、一覧の `counts` など）を 5.2・8.1・8.2・8.5 に揃えた。PM の推奨を反映した：担当の候補にログインの利用者IDを返さない（12.6・12.11 の4）、`unreadableReason` を決まった値にする（12.11 の8）、`endEnrollment` の 403 を 409 より先に返す（8.5）、K8 に登録の開始日を出す（12.7）、409 `client-request-id-reused` の文と入力の扱いを揃えた（12.8）。5.2 の誤記の印の表示を 12.7 に揃えた。
- 2026-12-11：#556 の実装で、保存していない入力の知らせを出す時点を、K2 に入るときから K1 へ移るときに直した（12.2・12.5 の1・12.10・12.14 の2）。入力は患者の画面にしかなく、K1 へ移ると消えるため。PR #615 の画面設計担当の回答。
- 2026-12-11：PR #615 の臨床安全レビュー必須1を受けて、12.11 の7 のメモ必須の DB の CHECK を `declined` だけにし、「その他」はサーバーだけで確かめるとした（前からある行と書き出しの版11を、移行・取り込みで止めない）。5.2・8.5 を揃えた。書き出しの形の版は上げない（`tenant-export.md` 17.11）。
- 2026-12-11：PR #615 の画面の確認（画面設計担当）の必須5件を直した。K1 の表は短い値だけを折り返さず、患者の列に最小の幅を持たせる（12.4）。K5〜K7 の実行で開いたボタンが消えたら、K2 の見出しにフォーカスを置く（UI-7-6）。K3 の候補は自分を先頭に職種ごとの1人1行の並び（12.6）。連携元が本体の患者IDは帯2と同じ形（0000045）で出す（12.5）。`GET /tasks?state=closed` も開いた作業の `counts` を返す（12.4）。
- 2026-12-22：#562（M5-08）の設計（`missed-lab-follow-up.md`、ADR-0060）で、4.2 と10節に行き先を書き足した。受診中断の決定は変えていない。
- 2026-12-24：#557（M5-03）の設計（`care-enrollment.md`、ADR-0062）で、6.5・6.7・8.4・10節・11.2・12.12 に行き先を書き足した。登録の API の形はその文書を正とし、本文は実装の PR で揃える。
- 2026-12-24：#557 の実装の PR で、4.2・5.2・6.5・8.1・8.2・8.4・8.5・10節を、作った形（確かめの行と5項目の照らし、似た患者の数、主担当の履歴、検索の監査の対象）にそろえた。
- 2026-12-25：#561（M5-07）の実装の PR で、6.3・6.4・6.6 を、次回の目安の条件（C4）と、拾った理由が残っているかで決める印に合わせた。
- 2026-12-26：#1177 で、6.3 の C2 に「今日来るはずの予定があれば拾わない」を足した。8.1 の条件の文の例もそろえた。C1 と C4 の規則は変えていない。
- 2026-12-28：v0.6。#825（段2-7）で K1・K2 を器に載せ替えた。K2 の操作を下に留める帯へ移し（12.5）、K1 の閉じた日と K4 の日・時刻を文字の欄にし（12.4・12.6）、抽出の間に押した絞り込みの読み方（12.4）、K4 を開いたままの押し直し（12.6）、K3・K5 の押せない理由（12.6・12.7）を足した。K7 の「次の抽出で条件に当たれば、新しい作業ができます」と場面によらず読める文を、場面分けを指す文に直した（12.7。PR #1323 のコードの推奨）。画面の確認を受けて、↑ で戻ったときの氏名の見え方（12.4）と、K4 の日・時刻の誤りの文の場所を空けておくこと（12.6）を足した。API と状態の判定は変えていない。
