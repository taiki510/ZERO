# 継続管理の通し：受診中断の抽出→割当→連絡→引継ぎ（診療支援層の基本形。構造・データ・API）

- チケット：#273（この設計メモは実装のための設計。チケットは閉じない）
- 状態：v0.3（2026-12-05。PR #322 のコード・臨床安全・セキュリティのレビューの指摘を反映）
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
| 集団管理の責任者（医師） | 定期的に | 開いた作業の数、担当のない作業、閉じた後も条件に当たり続けている患者を見る |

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

- 病名・検査値・処方・観察（Condition・Observation・MedicationRequest など）は口に持たない。読めなければ使えないので、抽出の条件に紛れ込まない（F-23。CASE-02-S4）。
- 遡る期間はコードの定数（400日）にする。最終受診からの期間の条件の値の上限（7.1）より長くし、条件の判定に要る受診が期間の外に落ちないようにする。
- 日時は日本時間の日付に直してから Core に渡す（E2 の S20）。
- 連携元の読みは、作業の単位（DB のトランザクション）の外で、書き込みの前に済ませる。読みの時間の上限は2段にする（どちらも設定ではなく宿主の構成。`docs/specs/fhir-read-batch.md` 8.3）：
  - 1回の口の呼び出し：10 秒（本体の読みの口の側。束なら束の1回）。
  - 抽出の読み全体：30 秒（`ExtractionService.SourceReadDeadline`）。超えたら連携元が読めないとして `source_failed`（途中まで読めた結果を使わない。6.1 の4）。一覧を開いた職員が待つ時間なので、これ以上は延ばさない。
- 抽出は、台帳の患者を束の読み（患者を鍵でまとめて引く・予定と受診をまとめて読む）で読む。1人の患者を読む操作（作業の詳細、登録の前の確かめ、閉じるときの予定の確かめ）は上の表の1件の読みのまま（`fhir-read-batch.md` 5.2・8節）。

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
| `last_run_id`、`last_source_state` | `uuid NULL`（外部キー → `care.extraction_run`）、`text NULL`（`readable`・`not_found`・`ambiguous`・`inactive`・`deceased`・`key_system_mismatch`・`malformed`）。抽出のたびに、作業の有無に関係なく `active` のすべての登録について更新する（6.7）。一度も抽出していない登録は NULL |
| `source_state_since_run_id` | `uuid NULL`（外部キー → `care.extraction_run`）。`last_source_state` が前の値から**変わったとき**（NULL からを含む）だけ、その実行の ID にする。同じ状態が続く間は変えない。「その状態になってから最初の抽出の日」（6.7）は、この実行の `as_of_date` で出す。`last_source_state` が NULL なら NULL（CHECK `(last_source_state IS NULL) = (source_state_since_run_id IS NULL)`） |
| `version` | `int`（楽観的な排他。抽出による `last_run_id`・`last_source_state` の更新では上げない。6.6） |

- 部分一意：`(tenant_id, patient_key_system, patient_key_value, program) WHERE status='active'`。
- 一意：`(tenant_id, id, patient_key_system, patient_key_value)`（作業から患者の鍵ごと複合の外部キーで指すため。下の `care.task`）。
- `zero_app` には SELECT・INSERT・UPDATE。履歴は監査に残す（列の値の変化は監査の決まった列には載らないので、登録・主担当の変更・終了は操作の種類で区別する）。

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
| `closed_at`、`closed_by`、`close_note` | `status='open'` なら NULL、それ以外なら `closed_at`・`closed_by` が NOT NULL |
| `last_run_id`、`last_match_state`（`matching`・`no_longer_matching`・`out_of_scope`・`unreadable`） | 抽出のたびに開いた作業について更新する（6.6）。この更新では `version` を上げない |
| `version` | `int` |

- **部分一意：`(tenant_id, patient_key_system, patient_key_value, kind) WHERE status='open'`**（3.5。HZ-203）。
- 一意：`(tenant_id, id)` に加え、拾った理由・割当・連絡から作業を指すための `(tenant_id, id)` の複合の外部キーを受ける。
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
- 一覧と詳細の「連絡の回数と最後の結果」は、印の付いた試みと印の行を数えない（印の付いた試みは詳細に取り消し線と理由つきで出す）。

### 5.3 持たないもの

- 連携元の患者の氏名・カナ・生年月日・電話番号は保存しない（毎回連携元から読む。ADR-0003 の「二重の正本を持たない」）。保存するのは鍵と、判断の根拠にした日付（`care.task_trigger`）だけ。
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

### 6.3 抽出の条件（2つ。どちらも事務的な条件。F-23）

| 条件 | 拾うとき | 設定 |
| --- | --- | --- |
| C1 予定の超過（`appointment_overdue`） | 今日より後に数える予定がなく、最後の数える予定が果たされておらず、その予定の日から今日まで `care.extraction.overdue_days` 日**以上**たった | 日数。既定は使わない |
| C2 最終受診からの期間（`since_last_visit`） | 今日より後に数える予定がなく、最後の数える受診から今日まで `care.extraction.since_last_visit_days` 日**以上**たった。遡る期間（4.2 の400日）の中に数える受診がなければ、少なくとも400日たったとみなし、すぐに拾う（設定の上限は365日なので必ず当たる。理由は「400日以内に受診なし」） | 日数。既定は使わない |

- 経過日数は日本時間の日付の差で数える。「以上」とする（E2 の実験は「超える」だった。画面に「N日以上」と出すので、文言と判定を一致させる）。
- C1 は、予定を取り消して取り直していない患者（E2 の S10）と次の予定を立てていない患者（S25）を拾えない。C2 がそれを拾う（HZ-202、E2 の (b)）。C2 を使わない設定のままなら拾えないので、そのことを条件の表示に出す（8.1）。
- 1人の患者が C1 と C2 の両方に当たれば、1つの作業に理由を2行持つ。
- 遡る期間の中に受診がない患者の基準日を台帳に登録した日にしない（v0.1 から変えた）：2年前が最後の受診の患者を今日登録すると、拾うのが設定の日数だけ遅れ、理由も「受診なし」と読めて、長く途切れていたことが伝わらないため（臨床安全・コードのレビューの推奨5）。初めての受診の前に登録した患者も、登録の直後に拾われる。これは拾いすぎの側で、職員が確かめて閉じる。
- **CASE-02 の固定する条件との違い**：CASE-02 は「次回の目安の日を過ぎて14日」の条件を使うが、次回の目安（REQ-512）は FHIR の入力（4.2）にない。この設計では「次回の目安」の条件を作らず、CASE-02 は **C2 を42日**（D0 の最終受診から、目安の28日＋14日）にして当てる。目安の日が患者ごとに違う（4週ごと・8週ごと）場合、1つの日数の C2 は、間隔の長い患者を早く拾い、短い患者を遅く拾う。この限界は報告に書き、目安を FHIR でどう表すか（CarePlan の activity か、`proposed` の Appointment か）は別のチケットの調べにする（10節）。CASE-02 の版を上げて条件を書き換えるよう analyst に申し送る（11.1）。

### 6.4 閉じた作業の後の扱い（S26・S27。HZ-203）

**事実の指紋**：患者ごとに「最後の数える受診の参照」と「最後の予定（状態を問わない）の参照と状態」をつないだ文字列。「最後」は開始日時（日本時間）の遅い順で決め、同じ開始日時なら参照（`SourceRef`）の文字列の順の大きい方とする。受診・予定がなければその部分は空の印にする。作業を**作るとき**に `fact_fingerprint` に残し、閉じたときには取り直さない。

次の抽出の指紋は、**同じ患者・同じ種類の一番新しい閉じた作業の、作ったときの指紋**と比べる（v0.1 の5.2と6.4の食い違いを、作ったときの指紋に揃えた）。作ってから閉じるまでの間に事実が変わっていれば（予約を取ったが、取り消した、など）、閉じた直後の抽出で「違う」になり新しい作業ができる。これは拾い直す側（安全な側）に倒れる。閉じる操作のたびに連携元を読む必要がなく、連携元が読めないときに `other` で閉じる道（6.5）でも指紋が決まる。

| 前の作業の閉じ方 | 次の抽出で同じ患者が条件に当たったとき |
| --- | --- |
| 取消（`cancelled`。誤って作った、重複など） | **すぐに新しい作業を作る**。取消は「その患者に対応が要らない」という意味を持たない（HZ-203、S26） |
| 対応済み（`done`）で、事実の指紋が前の作業を作ったときと**違う**（新しい予定ができた、予定の状態が変わった、新しい受診があった） | 新しい作業を作る。CASE-02-v4（取った予約にまた来なかった）はこれに当たる |
| 対応済みで、事実の指紋が前の作業を作ったときと**同じ**（電話がつながらないまま閉じた、など） | `care.extraction.repick_after_close_days`（既定は使わない）を使っていて、閉じてからその日数以上たっていれば、新しい作業を作る。使っていないか日数に満たなければ作らず、**「閉じた後も条件に当たり続けている患者」として数え、一覧に別の欄で出す**（S27 を黙って落とさない） |

- **閉じた後に誤記の印が付いた対応済みの作業**（印の `recorded_at` が作業の `closed_at` より後。5.2）は、取消と同じ扱いにする：次の抽出で条件に当たれば、指紋が同じでも、`repick_after_close_days` を待たずに新しい作業を作る（v0.3）。閉じた判断が、誤記だった連絡（例：別の患者に「つながった」）に基づいていたかもしれないため、拾い直す側に倒す。閉じた作業の行と結果は変えない。
- 割当済みと判定するのは、開いた作業があるときだけ（部分一意。3.5）。
- 開いた作業がある患者は、条件に当たり続けても新しい作業を作らない（`already_open`）。

### 6.5 患者の鍵の照らし（取り違えの防止。CASE-02-S2、HZ-001）

- 作業・台帳に書き込むすべての API は、本文に `patientKey`（system・value）を持つ。サーバーは、対象の作業・台帳の鍵と一致しなければ 409 `patient-mismatch` で拒み、拒んだことを監査に残す（本体の記録の画面と同じ守り方。`docs/specs/visit-flow.md` 7.2）。二重送信の再送の道（8.2 の `POST /tasks/{id}/contacts` など）も、この照らしを省かない。
- 連絡の誤記の印は、同じ作業の試みしか指せない（5.2 の複合の外部キー）。URL の作業と本文の鍵が合っていても、別の作業（別の患者）の試みは 404 で拒む。
- **台帳の登録の前の確かめ（v0.2 で足した）**：連携元の患者番号には、本体の検査用の数字（ADR-0022）のような打ち間違いの守りがあるとは限らない。そこで登録は2段にする。(1) `POST /source-patients/lookup`（8.1。鍵は本文に入れ、URL に出さない）で、連携元の鍵の患者を引き、表示（氏名・カナ・生年月日・性別・患者番号）と、すでに台帳にあるかだけを返す。何も書かず、引いたことを監査に残す。(2) `POST /enrollments` は本文に、(1) で見た生年月日を `confirmedBirthDate` として持つ。サーバーは連携元を引き直し、鍵の患者がちょうど1人いて、`active` で死亡でなく、生年月日が `confirmedBirthDate` と一致するときだけ登録を作る。一致しなければ 409 `patient-confirmation-mismatch` で何も書かない。この照らしで止まるのは、(1) と (2) の間に連携元の患者が入れ替わった・使われなくなった場合である。鍵を打ち間違えて別の患者を引いた場合は、(2) で送るのもその別の患者の生年月日（(1) で見た値）なので、ここでは止まらない。打ち間違いへの守りは、画面に出た氏名・生年月日・患者番号を職員が読んで気づく確かめの画面の操作だけで、生年月日が同じ別の患者ではそれも働きにくい（REQ-801 の1〜3、HZ-214・HZ-215。PR #565 の臨床安全レビュー必須1で直した。11.1 の申し送り）。登録の応答にも連携元の表示を返す。
- 確かめの画面の手順（(1) の表示を職員が見て確かめてから登録の操作をする流れ）は 12節と、台帳の登録の画面のチケット（10節）で決める。それまでは `POST /enrollments` を、画面からは呼ばず、試験と e2e の準備（数えない）からだけ使う（9.4）。
- 「対応済み（予約あり）」で閉じるときの予定の参照は、連携元でその予定を読み、(1) 予定の患者が作業の患者と同じ鍵の患者である、(2) 状態が `pending`・`booked`、(3) 開始が今日以後、をすべて満たすときだけ受け付ける。満たさなければ 409 `appointment-not-for-patient` か 422 `appointment-not-bookable`。連携元が読めなければ 503（`other` で閉じる道は残る）。
- 担当（割当・引継ぎの先）は、同じ医療機関の有効な職員で、作業を扱う操作（8.3）を持つ職員だけ（Access の公開の口 `CanStaffPerformAsync` で確かめる。6.8）。

### 6.6 開いた作業の見え方

抽出のたびに、開いた作業ごとに `last_match_state` を更新する。作業は自動では閉じない（閉じた理由と職員が残らない閉じ方を作らない）。

| 状態 | 意味 | 一覧の印 |
| --- | --- | --- |
| `matching` | まだ条件に当たる | なし |
| `no_longer_matching` | 先の予定ができた・受診があった | 「条件に当たらなくなった（予約あり：日付）」。職員が確かめて閉じる |
| `out_of_scope` | 台帳が終わった・患者が死亡・記録が使われていない | 「管理対象から外れた」 |
| `unreadable` | 連携元で患者を読めない | 「連携元で患者を読めない」 |

- 抽出による `last_run_id`・`last_match_state` の更新では、作業の `version` を上げない。一覧を開くたびに抽出を動かす（3.4）ので、上げると、引継ぎ・閉じる操作が他の職員の抽出で頻繁に `version-conflict` になるため。`version` は職員の書き込み（割当・引継ぎ・閉じる・取消）でだけ上げ、抽出の更新は `WHERE status='open'` だけを条件にする（閉じる操作と同時に走っても、閉じた行は書き換えない）。

担当が退職・無効になった開いた作業は、一覧の「担当なし・担当が無効」の絞り込みに出す（CASE-02-R9・S3）。「無効」の判定は Access の公開の口（6.8）で行う。利用者の無効化（#84）がまだないので、#273 の時点の「無効」は「いまの医療機関の職員でない」か「作業を扱う操作（`care.task.handle`）を持たない」だけで、退職・無効化した職員の絞り込み（CASE-02-R9・S3 の本来の場面）は #84 に依存する。

### 6.7 台帳の登録の、連携元での状態（臨床安全レビュー 必須1）

台帳に載っている患者が、連携元で読めない（患者番号の患者が0件・2件以上。既存の電子カルテでの患者の統合や番号の付け直し）、使われていない（`active=false`。統合で消える側の記録に多い）、死亡、鍵の system が今の構成と違う、のどれかになると、条件の判定ができないか、対象外になる。開いた作業がなければ作業の印（6.6）にも出ないので、v0.1 では件数（`unreadable_count`）にしか出ず、誰なのかが見えないまま継続管理から外れた。台帳に載せたことが、かえって「管理中」という安心材料になる。

- 抽出のたびに、`active` のすべての登録について `care.enrollment.last_source_state` を更新する（5.2）。作業の有無に関係ない。
- `readable` 以外の登録は、`GET /tasks` の別の欄「台帳の要確認」に、登録ごとに出す：患者番号（読めないときは氏名を出さない。5.3）、状態（「連携元で患者が見つからない」「連携元で同じ番号の患者が複数いる」「連携元で使われていない記録」「連携元で死亡」「連携元の構成と番号の種類が違う」）、その状態になってから最初の抽出の日（`source_state_since_run_id` の実行の `as_of_date`。5.2。何か月も放っておかれた登録を見分けるため）、主担当、開いた作業があればその作業。
- 職員がする対処：連携元で確かめ、正しい鍵で登録し直して古い登録を終える（`end`。理由 `other`、メモ必須）、死亡なら理由 `deceased` で終える。この欄から登録が消えるのは、登録を終えるか、次の抽出で `readable` に戻ったときだけで、黙って消えない。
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
| `GET /conditions` | 条件ごとに：使っているか、値、設定の出どころ（`stored`・`default`・`failsafe`）、利用者向けの文（例「最後の受診から42日以上たち、先の予定がない」。読めないときは「設定が読めないため、いまは使っていない」）。`limitations`（いつも出す文の一覧）：「診療科で絞っていないので、予定の日の後に別の用件で受診した患者は拾えない」、「診療科で絞っていないので、別の用件・別の診療科の先の予約がある患者は拾えない」、C2 を使っていないときは「予定を取り消して取り直していない患者・次の予定がない患者は拾えない」、条件が2つとも使っていないときは「条件が設定されていないので、何も拾わない」、出どころが `failsafe` の条件があるときは「設定が読めないため、<条件> で拾っていない。設定を確かめてください」。連携元の構成の有無。最後の抽出の日時・結果・件数（台帳の要確認の件数を含む。6.7） | `care.task.read` |
| `GET /tasks?state=open\|closed&assignee=me\|none\|<staffId>&from=&to=` | 行ごとに：作業のID・`version`、患者（連携元の表示。読めなければ患者番号だけと印）、拾った理由（条件・基準日・条件の値・経過日数。`no_visit_in_lookback` は「400日以内に受診なし」）、最終受診日、最後の予定（日・状態）、担当（無効なら印）、連絡の回数と最後の結果（誤記の印の付いた試みは数えない）、`last_match_state` の印。別の欄に「閉じた後も条件に当たり続けている患者」（6.4）と「台帳の要確認」（6.7） | `care.task.read` |
| `GET /tasks/{id}` | 上に加えて：電話番号（連携元）、予定の経過（取り消しの理由を含む）、割当・引継ぎの履歴、連絡の試みの全件、閉じた理由 | `care.task.read` |
| `GET /tasks/{id}/fhir` | 作業を FHIR R4 の Task（`status`・`intent=order`・`code`・`for`＝患者の識別子・`owner`＝職員の表示・`identifier`）で返す（7.3） | `care.task.read` |
| `POST /enrollments/search`（本文に `patientKey`） | 台帳の登録（`last_source_state`・`source_state_since` を含む）。何も書かない | `care.task.read` |
| `POST /source-patients/lookup`（本文に `patientKey`） | 台帳の登録の前の確かめ（6.5）：連携元の鍵の患者の表示（氏名・カナ・生年月日・性別・患者番号）、`active`・死亡、ちょうど1人か、すでに台帳に有効な登録があるか。何も書かない | `care.enrollment.manage` |
| `GET /extraction-runs/latest` | 最後の実行 | `care.task.read` |

- **患者番号（連携元の患者の鍵）を URL に入れない**（v0.3。セキュリティレビュー 必須1）。URL は ASP.NET Core の要求のログ、中継の装置のアクセスのログ、ブラウザの履歴に残り、監査のような保護を受けない。そこで、患者の鍵で引く読みの口（`POST /enrollments/search`・`POST /source-patients/lookup`）は、読むだけでも POST にして条件を本文に入れる。本体の患者の検索（`docs/specs/patients.md` 5.3 の `POST /api/patients/search`）と同じ決まりで、POST にしたことで `/api` のまとまりの偽造リクエスト対策（`RequireAntiforgeryForWrites`）の対象にも入る（エンドポイントごとに外さない）。URL の経路に入るのは、作業・台帳・試みの ID（`uuid`）だけにする。

### 8.2 書き込み（本文はすべて `patientKey` を持つ。作業への書き込みは `expectedVersion` を持つ）

| メソッド・パス | 本文 | 成功 | 操作 |
| --- | --- | --- | --- |
| `POST /enrollments` | `patientKey`、`confirmedBirthDate`（`POST /source-patients/lookup` で見た生年月日）、`program`、`primaryStaffId?` | 201。連携元の表示を返す。生年月日が連携元と合わなければ 409 `patient-confirmation-mismatch`（6.5） | `care.enrollment.manage` |
| `POST /enrollments/{id}/primary-staff` | `patientKey`、`expectedVersion`、`staffId?` | 200 | `care.enrollment.manage` |
| `POST /enrollments/{id}/end` | `patientKey`、`expectedVersion`、`reason`、`note?` | 200 | `care.enrollment.manage` |
| `POST /extraction-runs` | なし | 200（件数と条件の写し） | `care.extraction.run` |
| `POST /tasks/{id}/assignment` | `patientKey`、`expectedVersion`、`toStaffId`、`memo?` | 200。担当なしからなら `assign`、担当からなら `handoff` | `care.task.handle` |
| `POST /tasks/{id}/contacts` | `patientKey`、`clientRequestId`、`attemptedAt`、`method`、`result`、`note?` | 201。同じ `clientRequestId` の再送は、前の記録の作業・`patientKey`・種類・中身（`attemptedAt`・`method`・`result`・`note`）がすべて同じときだけ前の結果を 200 で返す。どれかが違えば何も書かず 409 `client-request-id-reused`（別の患者の記録を返さない） | `care.task.handle` |
| `POST /tasks/{id}/contacts/{attemptId}/retraction` | `patientKey`、`clientRequestId`、`reason`（誤記の理由。必須） | 201。`attemptId` が同じ作業の行でなければ（別の作業・別の医療機関・存在しない）404、同じ作業の印の行（`retraction`）なら 422 `not-an-attempt`、すでに印があれば 409 `already-retracted`。閉じた作業にも付けられる（5.2。`expectedVersion` は持たない。作業の行を変えないため）。再送の扱いは上と同じ | `care.task.handle` |
| `POST /tasks/{id}/close` | `patientKey`、`expectedVersion`、`outcome`、`appointmentRef?`、`note?` | 200 | `care.task.handle` |
| `POST /tasks/{id}/cancel` | `patientKey`、`expectedVersion`、`reason`、`note?` | 200 | `care.task.handle` |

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
| `care.task_viewed` | 作業のID | 詳細・FHIR の形を読んだ |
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
| 台帳の登録で、`confirmedBirthDate` が連携元の生年月日と違う | 409 `patient-confirmation-mismatch`（何も書かない） |
| 同じ `clientRequestId` で、作業・`patientKey`・中身のどれかが前の記録と違う | 409 `client-request-id-reused`（何も書かない） |
| 誤記の印の先が、同じ作業の行でない（別の作業・別の医療機関・存在しない） | 404 |
| 誤記の印の先が、同じ作業の印の行（`retraction`）である | 422 `not-an-attempt` |
| 誤記の印の先に、すでに印がある | 409 `already-retracted` |
| `expectedVersion` が古い（同時に別の職員が引き継いだ・閉じた） | 409 `version-conflict`。最新の作業を読み直すよう促す |
| 閉じた作業への書き込み（誤記の印を除く。5.2） | 409 `task-closed` |
| 担当の先が無効な職員・権限のない職員 | 422 `invalid-assignee` |
| 予定が同じ患者のものでない・予約として有効でない | 409 `appointment-not-for-patient`・422 `appointment-not-bookable` |
| 試みた日時が未来 | 422 `attempted-at-in-future` |
| 台帳にすでに有効な登録がある | 409 `already-enrolled` |
| 連携元が構成されていない | 409 `care-source-not-configured` |
| 連携元が読めない・時間切れ | 503 `care-source-unavailable`（抽出は何も書かない。6.1 の4） |
| 抽出が同時に走っている | 409 `extraction-in-progress` |
| 知らない作業の種類のコード | 400（7.3） |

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
| 「次回の目安」による抽出と、その FHIR での表し方（CarePlan の activity、`proposed` の Appointment など） | 別のチケット（調べてから。M5） |
| 診療科（`serviceType`）での「受診あり」の絞り込み | 本体の診療科のマスタ（M3）と #308 の変換の後に、別のチケット |
| 夜間の自動の抽出（実行の主体、失敗の知らせ） | M5 の別のチケット |
| 監査で連携元の患者の鍵を患者の欄として扱うか（「この患者を誰が見たか」） | #308（連携元が本体になるとき、鍵と本体の `PatientId` の対応が決まる）。→ 決めた：連携元が本体のときは本体の口が患者IDつきで監査に残す（`fhir-read-api.md` 8.1）。診療支援層の監査は患者の欄を持たないまま |
| 担当外の患者を開いた記録（REQ-702）に当たるものを診療支援層に置くか | M5 の要求（analyst）。→ 決めた：置かない。一覧・詳細の閲覧の監査から患者をたどれる形で足りる（`docs/requirements/care.md` REQ-810。#555） |
| 連携元が EpisodeOfCare を出す場合に、台帳へ取り込むか | 既存の電子カルテと組み合わせる見極めのとき |
| HTTP の連携元を別のプロセスに出す形（ADR-0027 の見直す条件） | #308 の設計。→ #308 では HTTP の口を作らず、同じプロセスの読みの口（Kernel の `IFhirReadPort`）で本体を読む。HTTP に替える形は `fhir-read-api.md` 7.3・ADR-0033 |
| 職種の範囲（8.3）、連絡の方法・結果の一覧、閉じ方の一覧 | M5 の要求（analyst）。#273 は仮の値で作る。→ 決めた（`docs/requirements/care.md` の「職種の範囲」、REQ-807・809。#555）。職種の範囲と連絡の方法・結果は 8.3・5.2 の仮の値のまま。閉じ方に2つ足し、「その他」のメモを必須にする差は、`care.md` の「作ったものとの差」で M5-02 に回す |
| 台帳の登録の画面と、連携元の患者の検索。登録の前に職員が患者を確かめる手順（6.5 の (1) の表示の見せ方、同じ生年月日の別の患者を防ぐ方法） | M5 の別のチケット（#308 に患者の検索を足すかと一緒に）。それまで `POST /enrollments` は画面から呼ばない |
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

### 11.2 ZERO 本体に要る入力（#308 と照らす）

| 入力 | この設計で要るか | #308 の今の範囲との違い |
| --- | --- | --- |
| Patient の読みと、識別子（患者番号）での検索。表示（氏名・カナ・生年月日・性別）・電話番号・`active`・`deceased` | 要る（基本形） | 同じ（JP Core の範囲） |
| Appointment の患者・日付での検索。`identifier`・`status`（`noshow` と `cancelled` を分ける）・`start`・取り消しの理由 | 要る（基本形） | 同じ。`identifier` を必ず出すことを足す（予定の参照に業務上の識別子を使うため。E2 2.5節） |
| Encounter の患者・日付での検索。`identifier`・`status`・`class`・`period`・`appointment` の参照 | 要る（基本形） | `appointment` の検索の口は要らない（患者の受診を読んで手元で照らす）。`appointment` の参照を項目として出すことは要る |
| EpisodeOfCare | **要らない**（台帳は診療支援層が持つ。3.3） | #308 の範囲から外す |
| Practitioner | 要らない（担当は ZERO の職員。予定の担当医は `Appointment.participant.actor.display` で足りる） | #308 は JP Core の範囲として持つので、外すかは #308 で決める |
| Task の読みと条件付きの作成 | 要らない（基本形は自分の保存先。書き戻しは作らない） | 同じ（拡張のまま） |
| Patient の氏名・カナ・生年月日での検索 | 台帳の登録の画面を作るときに要る（#273 では作らない） | 足すかを #308 で決める |

## 12. 画面と操作の流れ

（画面設計担当 `ux-designer` が足す。8節の API とデータの形に合わせ、設計担当が整合を確かめる）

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
