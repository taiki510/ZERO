# 患者の登録・検索・重複の疑い・基本情報の訂正・同一人物の疑いの印（構造・データ・API）

- チケット：#87（T-15）。リスクA
- 書いた人：設計担当（architect）。画面と操作の流れは画面設計担当（ux-designer）が 12節に足す
- 関連する要求：REQ-201、REQ-202、REQ-203、REQ-208、REQ-209、NFR-014。関わるもの：REQ-204（#88）、REQ-205 の7（#89）、REQ-207（#90）、REQ-701〜704、NFR-015、NFR-016、NFR-027
- 関連するADR：ADR-0002、ADR-0003、ADR-0004、ADR-0012、ADR-0013、ADR-0015、ADR-0016、ADR-0022（この設計で足す。患者の識別子と基本情報の版）
- 関連する設計メモ：`docs/specs/m2-modules.md`（Patients の境界）、`docs/specs/tenant-isolation.md`、`docs/specs/authorization.md`、`docs/specs/audit-integrity-chain.md`、`docs/specs/db-roles.md`、`docs/specs/ui-guidelines.md`（UI-3-10・UI-3-11 の細部をここで決める）

用語：

- **患者ID（内部）**：`PatientId`（Kernel の型、`uuid`）。サーバーが作り、モジュールの間・APIの間で患者を指す。職員が読み書きするものではない。
- **患者番号**：職員が画面で見て、口頭で伝え、入力する番号。要求の文書と画面の言葉の「患者ID」（`ui-writing.md` 6節）はこれを指す。この設計メモでは、取り違えないよう「患者番号」と書く。型は `PatientNumber`。
- **基本情報**：氏名、カナ、生年月日、性別、郵便番号、住所、電話番号。
- **版**：基本情報を変えるたびに足す行。前の版は消さず、書き換えない。
- **同一人物の疑いの印**：二つの患者IDが同じ人かもしれないことを示す、相互の印（REQ-209）。統合（名寄せ）ではない。

## 1. 目的と利用場面

| 誰が | いつ | 何をする | 要求 |
| --- | --- | --- | --- |
| 医事職員（受付の窓口。患者が目の前にいて、後ろに人が並んでいることが多い） | 初めての患者が来た、予約の電話で初めての患者と分かった | 基本情報を入れて登録する。同じカナと生年月日の患者がいれば知らされ、既存の患者を選ぶか、別人として登録するかを選ぶ | REQ-201、REQ-202 |
| 医事職員、医師、看護師、管理栄養士 | 受付、予約、電話の問い合わせ、記録を見るとき | 患者番号・カナの先頭・生年月日・電話番号で探し、結果から患者を開く | REQ-203 |
| 医事職員（看護師は医療機関の設定で） | 住所・電話の変更を聞いた、登録の誤りに気づいた | 基本情報を直す。氏名・カナ・生年月日・性別は理由を入れる | REQ-208 |
| 医事職員 | 氏名などの訂正の後 | レセコンや検査会社に渡した情報との食い違いを確かめ、確かめ終えたことを記録する | REQ-208 の5 |
| 医事職員、医師、看護師 | 同じ人が二つの番号で登録されているらしいと気づいた | 二つの患者に同一人物の疑いの印を付ける。調べて別人と分かったら外す | REQ-209 |
| 他のモジュール（#88 の常時表示、M3 の記録・受付・処方） | 患者を表示する、患者の実在を確かめる | 公開メソッドで識別情報と印を読む | NFR-014 の1、REQ-204 |

## 2. 受入条件と、この設計で満たす場所

| 受入条件 | この設計での扱い | 節 |
| --- | --- | --- |
| REQ-201 の1 | 患者番号は医療機関ごとの連番から作り、`UNIQUE (tenant_id, patient_number)` で守る。内部の `id` も主キー | 4.1・4.2 |
| REQ-201 の2 | 患者番号と内部IDは `patients.patient` にあり、実行用のDB利用者に UPDATE を与えない。訂正は版の表に行を足すだけ | 4.1・4.3 |
| REQ-201 の3 | 氏名・カナ・生年月日・性別を必須にし、カナはカタカナだけを受け付ける。理由は項目ごとの誤りとして返す | 5.2・6 |
| REQ-201 の4 | 生年月日は、医療機関の地域の今日より後と、暦にない日付（JSON の日付として読めない）を拒む | 5.2 |
| REQ-201 の5 | 「氏名」の欄は漢字に限らず、アルファベットの氏名も受け付ける（欄を分けない） | 4.3・5.2 |
| REQ-201 の6 | 登録した職員と日時を `patients.patient` と版1に残し、監査ログに `patient.registered` を残す | 4.1・8 |
| REQ-202 の1 | 登録の要求で、同じカナ（読みの鍵）と生年月日の患者がいれば、何も登録せずに 409 と候補の一覧を返す | 5.1 |
| REQ-202 の2 | 「別人として登録する」を明示した要求だけが登録される。見せた候補を `patients.registration_dismissed_candidate` に、選んだ職員と日時を `patients.patient` に残す | 4.4・5.1 |
| REQ-202 の3 | カナの全角・半角と空白の違いを消した「読みの鍵」で比べる | 4.3 |
| REQ-202 の4 | 候補を返す 409 では何も書かない（監査の記録だけ）。画面を閉じれば次の要求は来ない | 5.1 |
| REQ-203 の1〜3 | `POST /api/patients/search`。結果の行は患者番号・氏名・カナ・生年月日・年齢・性別・同じ読みの印を必ず持つ | 5.3 |
| REQ-203 の4 | 行単位のセキュリティと照会の共通フィルタ（ADR-0015）。分離の試験に事例を足す | 9.4 |
| REQ-203 の5 | 検索の条件を本文で受け取り（URL とアクセスのログに残らない）、監査ログには `patient.searched` だけを残す | 5.3・8 |
| REQ-208 の1・2 | 訂正の要求で、変わった項目から版の種類（連絡先だけ／識別情報）を決め、識別情報の訂正は理由を必須にする。DB の CHECK でも守る | 4.3・5.5 |
| REQ-208 の3 | 前の版を書き換えない（DB の権限）。確定した記録が「確定時点の版」で読めるよう、版の番号で引く公開メソッドを用意する。記録側の保存は M3 | 4.3・7 |
| REQ-208 の4 | 版の一覧（患者の詳細の `include=versions`） | 5.6 |
| REQ-208 の5 | 識別情報の訂正の版は、確かめ終えた記録（`patients.correction_review_acknowledgement`）ができるまで「確かめ待ち」の一覧に出る。保険の訂正は #90 で同じ一覧に足す | 4.5・5.7 |
| REQ-209 の1・6・7・8 | 印と、外した記録を別の表に追記する。理由は必須。相手は同じ医療機関の患者だけ（外部キーと行単位のセキュリティで、別の医療機関の患者は「存在しない」と同じ 400）。付ける・外すを監査ログに患者ごとに残す | 4.6・5.8 |
| REQ-209 の2 | 患者の詳細と公開メソッド `GetBannerAsync` が、有効な印と相手の患者番号・氏名を返す | 5.4・7 |
| REQ-209 の3 | 印の表は患者の表と版の表を変えない。他のモジュールの記録には触れない | 4.6 |
| NFR-014 の1 | 患者に関する表はすべて、患者を指す非NULLの列を持ち、その列を含む同じモジュールの中の複合の外部キーをたどると `patients.patient` に届く（印を外した記録も二人の患者の列を持つ）。他のモジュールは `IPatientDirectory.ExistsAsync` で確かめる | 4・7・9.3 |
| NFR-027 の3 | 版・印をパスの患者と別に指す要求（訂正、確かめ終わり、印を外す）は、指した行の ID で受け、その行がパスの患者のものでなければ 404 | 5.5・5.7・5.8 |
| NFR-014 の2 | API・公開メソッドで患者を指すのは `PatientId` と `PatientNumber` だけ。素の `string`・`Guid` を受け渡さない | 3・7・9.1 |
| NFR-014 の3 | 患者単位の書き出しは M4（`m2-modules.md` 4節）。この設計の表はすべて患者IDから引ける形にしてある | 4 |

### 2.1 #87 だけでは満たせない受入条件（PMへの申し送り）

Issue #87 は「REQ-201〜203・208・209 の受入条件をすべて満たす」としているが、次の条件は、まだない機能に頼る。#87 では下の範囲までを作り、残りは右の欄のチケットの受入条件に移すことを PM に求める（チケットの本文を直すのは PM）。

| 条件 | #87 で作る範囲 | 残り | 移す先 |
| --- | --- | --- | --- |
| REQ-202 の1「最終来院日」 | 候補の各行に `lastVisitDate` の欄を置く。来院の情報を持つモジュール（受付、M3）が `IPatientVisitInfo`（7.2節）を実装するまで、欄は `null` で、応答の `visitInfoAvailable` が `false`（「来院なし」と区別する） | 受付のモジュールが `IPatientVisitInfo` を実装し、欄が埋まる | #244 で実装した（M2.5 の受付。取消の受付は数えない。`visit-flow.md` 4.1節） |
| REQ-208 の3 | 版を書き換えないこと、版の番号で引けること | 確定した記録・処方箋が、確定時点の版の番号を持ち、その版で読めること | M3 の記録のチケット（T-24）・処方（T-29） |
| REQ-208 の5「保険」 | 確かめ待ちの一覧の形 | 保険の訂正を一覧に足す | #90 |
| REQ-209 の3 | 印が患者と版の表を変えないこと | 記録・指示・受付・アレルギー・会計連携が移らないこと | #89、M3 の各チケット（各モジュールの表は患者IDだけで患者を指し、印を読まない） |
| REQ-209 の4 | `GetBannerAsync` が有効な印の相手の `PatientId` を返す | 相手のアレルギー「あり」の印 | #89（REQ-205 の7） |
| REQ-209 の5 | `GetBannerAsync` と詳細が印を返す | 受付で示し、どちらのIDで受け付けるかを選ばせる | M3 の受付のチケット |
| REQ-702 の1「受付がある患者」 | `IPatientVisitInfo` がなければ「受付なし」として監査に渡す | 受付の有無を正しく渡す | #244 で実装した（今日の取り消されていない受付があれば「受付あり」） |

## 3. 比べた案と選んだもの

### 3.1 職員が使う患者の番号（ADR-0022）

| 案 | 内容 | 判断 |
| --- | --- | --- |
| A. 内部の `uuid` を見せる | `PatientId` をそのまま表示・入力に使う | 採らない。36文字で、口頭で伝えられず、手で入れられない |
| B. 医療機関ごとの連番だけ | 1, 2, 3 … | 採らない。1桁の打ち間違いが、そのまま別の実在する患者の番号になる（NFR-027 の6、UI-3-11） |
| **C. 医療機関ごとの連番＋検査用の数字（Damm 方式）1桁** | 連番の後ろに1桁を足す。1桁の誤りと、隣り合う2桁の入れ替えをすべて見つける | **採る**。入力の誤りを、患者を引く前に「番号の誤り」として止められる |
| D. 医療機関が番号の形（桁数・始まり）を決める | ORCA の患者番号の構成のように設定で変える | 今は作らない。既存のカルテからの移行（承継の開業）で、前の番号を引き継ぐ必要が出たら足す（ADR-0022 の見直す条件） |
| E. レセコン（ORCA）の患者番号を使う | ORCA が番号を作り、ZERO はそれを使う | 採らない。ZERO はレセコンなしでも動き、レセコンは境界の外の連携先（ADR-0006）。対応表は会計連携が持つ |

検査用の数字の方式は、Luhn（クレジットカードの方式）でなく Damm を選んだ。Luhn は隣り合う「09」と「90」の入れ替えを見つけられないが、Damm は隣り合う入れ替えをすべて見つける。どちらも数字だけで、計算は表を引くだけ。Damm の性質として、先頭に 0 を足しても検査用の数字は変わらないので、画面が桁をそろえるために 0 を足して見せても、入力された 0 の有無で別の患者にならない。

**Damm で見つけられない誤り**：1桁の抜けと、余分な1桁の入れすぎは、すべては見つけない。本体1〜20000 の連番で計算すると、1桁を抜いた入力 108,894 通りのうち 8,888 通り（約8%）が、検査を通る別の番号になる（臨床安全・セキュリティのレビューで再計算した値）。この穴は、番号で検索したら結果の行（氏名・生年月日）を見せてから開く手順（UI-3-11、5.3節の最後）で埋める。**番号の検査だけで患者を開いてよいことにはならない**。結果の行を見せずに番号から直接開く画面・API を足す変更は、この前提を崩すので ADR-0022 の見直しになる。

### 3.2 基本情報の持ち方（ADR-0022）

| 案 | 内容 | 判断 |
| --- | --- | --- |
| A. 1行を UPDATE し、履歴を別の表に写す | 患者の行を書き換え、前の値をアプリ（またはトリガー）が履歴の表に書く | 採らない。履歴の書き忘れが起きうる。実行用の利用者に UPDATE が要り、前の値を消せる |
| **B. 版の表に追記だけ** | 登録で版1、訂正のたびに版を足す。今の値は番号の最も大きい版 | **採る**。前の値と、誰がいつなぜ変えたかが、書き方の誤りがあっても消えない。版の番号の一意制約が、同時の訂正の衝突を止める |
| C. 出来事の積み上げ（イベントソーシング） | 「氏名を変えた」などの出来事から今の値を組み立てる | 採らない。基本情報の量と変わる頻度に対して重い |

今の値を探すのに「最も大きい版」を毎回求める費用は、診療所の規模（患者数万人、1人あたり版は数個）では小さい（9.5節で測る）。

### 3.3 重複の疑いの確かめ方

| 案 | 判断 |
| --- | --- |
| A. 登録とは別の「候補を調べる」API を画面が先に呼ぶ | 採らない。画面が呼び忘れると確かめが抜ける。調べてから登録までの間に別の職員が登録した場合も抜ける |
| **B. 登録の要求そのものでサーバーが確かめ、候補があれば 409 で返す** | **採る**。確かめをサーバーの側に固定する。登録はロックの下でもう一度確かめる（5.1節） |

入力の途中で候補を早めに見せたいときは、画面が検索の API（5.3節）を `nameKanaExact` と `birthDate` で呼んでよい（登録の候補と同じ比べ方。前方一致の `nameKanaPrefix` では、登録の候補より多く当たる）。それは補助で、登録の確かめの代わりにならない。呼ぶたびに監査ログに `patient.searched` が残る。

### 3.4 同一人物の疑いの印の持ち方

| 案 | 判断 |
| --- | --- |
| A. 印の行に「外した」の列を持ち、外すときに UPDATE する | 採らない。UPDATE の権限で、外した記録を戻したり書き換えたりできる |
| **B. 印の表と、外した記録の表に、それぞれ追記だけ。同じ二人に付け直すときは「回」の番号を上げた新しい行** | **採る**。二人の組を小さい方・大きい方の順に並べて持ち、`UNIQUE (tenant_id, 小, 大, 回)` で同時の付け直しを止める |

### 3.5 検索の条件の受け取り方

`GET /api/patients?kana=…` の形にすると、カナ・生年月日・電話番号が URL に入り、ASP.NET Core の要求のログ、中継の装置のアクセスのログ、ブラウザの履歴に残る（REQ-203 の5、CLAUDE.md の「ログに患者情報を出さない」）。そこで、検索は `POST /api/patients/search` で本文に条件を入れる。読むだけの操作だが、条件を URL に出さないことを優先する。

## 4. データモデル（`patients` スキーマ）

すべての表は医療機関で分け（`tenant_id uuid NOT NULL`、行単位のセキュリティ、`tenant-isolation.md` 4.2節）、一意制約と外部キーは `tenant_id` を先頭に含める（同 4.3節）。外部キーの削除・更新の動作は RESTRICT か NO ACTION（ADR-0013）。時刻は DB の `now()`（トランザクションの開始時刻）で入れ、アプリの時計で入れない（監査ログと同じ時計にそろえる）。職員の列（`*_by`）は `StaffId`（Kernel）で、`access` スキーマへの外部キーは張らない（ADR-0016）。値は `ICurrentUser.StaffId` から取り、要求の本文から取らない。

表の性格（`docs/specs/db-roles.md` 2節、ADR-0013）と `zero_app` の権限：

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `patients.patient` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.patient_number_counter` | その他（患者の情報でない） | SELECT、INSERT、UPDATE |
| `patients.demographics_version` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.registration_dismissed_candidate` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.correction_review_acknowledgement` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.identity_link` | 確定版・保存期間あり | SELECT、INSERT |
| `patients.identity_link_removal` | 確定版・保存期間あり | SELECT、INSERT |

「確定版」の性格は、診療録の確定版の意味ではなく、「行を書き換え・削除させない」規則（UPDATE・DELETE を与えない）を関門で守るために付ける。REQ-205 の4（アレルギーの履歴をDBでも守る）と同じ考えを、基本情報の履歴（REQ-208 の1・4）と印の履歴（REQ-209 の6）に当てる。性格を持つ表を足すので、`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs`（関門のファイル）の変更と `gate-change-approved` が要る（`db-roles.md` 6.2節）。

### 4.1 `patients.patient`（患者。1人1行、変えない）

| 列 | 型 | 制約 | アプリの型 |
| --- | --- | --- | --- |
| `id` | `uuid` | 主キー | `PatientId` |
| `tenant_id` | `uuid` | 非NULL | `TenantId` |
| `patient_number` | `bigint` | 非NULL、`CHECK (patient_number > 0 AND patients.damm_is_valid(patient_number))` | `PatientNumber` |
| `registration_request_id` | `uuid` | 非NULL | `RegistrationRequestId`（モジュールの中の型） |
| `duplicate_check` | `text` | 非NULL、`CHECK (duplicate_check IN ('no_candidates','registered_as_distinct'))` | 列挙型 |
| `registered_at` | `timestamptz` | 非NULL、既定 `now()` | |
| `registered_by` | `uuid` | 非NULL | `StaffId` |

- 一意：`UNIQUE (tenant_id, id)`（子の複合外部キーのため）、`UNIQUE (tenant_id, patient_number)`（REQ-201 の1）、`UNIQUE (tenant_id, registration_request_id)`（二重送信、5.1節）。
- `patients.damm_is_valid(bigint)` は、表を読まない不変（IMMUTABLE）の関数で、移行で作り、実行権限は `zero_app` にだけ与える（`access.text_array_is_distinct` と同じ扱い。`SECURITY DEFINER` にしない）。
- 基本情報はこの表に持たない（4.3節）。

### 4.2 `patients.patient_number_counter`（患者番号の連番）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 主キー |
| `last_body` | `bigint` | 非NULL、`CHECK (last_body >= 1)` |

- 番号の作り方：`INSERT … VALUES (いまの医療機関, 1) ON CONFLICT (tenant_id) DO UPDATE SET last_body = patient_number_counter.last_body + 1 RETURNING last_body` で連番の本体を得て、`患者番号 = 本体 × 10 + Damm(本体)` とする。最初の患者の本体は 1。
- この文は行をロックするので、同じ医療機関の登録は1件ずつ進む（5.1節の重複の確かめをロックの下で行うために使う）。登録を取り消すと連番も戻る（同じトランザクション）。
- PostgreSQL の順序（sequence）を使わないのは、順序に行単位のセキュリティが効かず、医療機関ごとに分けるには医療機関ごとに順序を作る必要があるため。
- 行が消えたり戻ったりしても、`patients.patient` の一意制約が同じ番号の二度目の発行を止める（登録が失敗するだけで、二人に同じ番号は付かない）。`zero_app` に DELETE は与えない。**ただし、DB を写しから戻したときは成り立たない**：患者の行も失われるので、渡した番号が別の患者に付きうる。戻した環境と、取り込んだ医療機関では、運用者が `--confirm-patient-number` で確かめるまで、この連番を進めない（患者番号の門。`db-backup-restore.md` 6.3・6.6、HZ-319。#1643）。
- 確かめると、連番は渡した最大の番号から 1000 進む。だから**欠番が出る**。番号が続いていることに頼る処理を作らない。

### 4.3 `patients.demographics_version`（基本情報の版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, patient_id) REFERENCES patients.patient (tenant_id, id)` |
| `version` | `integer` | 非NULL、`CHECK (version >= 1)` |
| `change_kind` | `text` | 非NULL、`CHECK (change_kind IN ('registration','contact_update','identity_correction'))`、`CHECK ((version = 1) = (change_kind = 'registration'))` |
| `name` | `text` | 非NULL、1〜100文字 |
| `name_kana` | `text` | 非NULL、1〜100文字 |
| `name_kana_key` | `text` | 非NULL、`CHECK (name_kana_key ~ '^[ァ-ヺー・]+$')` |
| `birth_date` | `date` | 非NULL、`CHECK (birth_date >= DATE '1870-01-01')` |
| `sex` | `text` | 非NULL、`CHECK (sex IN ('male','female','other','unknown'))` |
| `postal_code` | `text` | NULL可、`CHECK (postal_code ~ '^[0-9]{7}$')` |
| `address` | `text` | NULL可、1〜200文字 |
| `phone` | `text` | NULL可、`CHECK (phone ~ '^\+?[0-9]{6,15}$')` |
| `reason` | `text` | NULL可、1〜500文字。下の CHECK |
| `recorded_at` | `timestamptz` | 非NULL、既定 `now()` |
| `recorded_by` | `uuid` | 非NULL（`StaffId`） |

- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, patient_id, version)`（同時の訂正を止める。5.5節）、`UNIQUE (tenant_id, patient_id, version, change_kind)`（4.5節の外部キーの先）。
- 理由の CHECK：`(change_kind <> 'identity_correction' OR reason IS NOT NULL)`、`(change_kind <> 'registration' OR reason IS NULL)`、`(reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500)`。連絡先だけの訂正では理由は任意（REQ-208 の1）。
- 索引：`(tenant_id, name_kana_key text_pattern_ops)`（前方一致）、`(tenant_id, birth_date)`、`(tenant_id, phone)`。
- 今の版：患者ごとに `version` の最も大きい行。表示・検索・重複の確かめはすべて今の版だけを見る（古い氏名では見つからない。10節の未決）。
- 版1が必ずあること（登録と同じトランザクションで書く）は、アプリと試験で守る。DB の遅延の制約にはしない。
- 姓・名の分け目（`name_family`・`name_given`・`name_kana_family`・`name_kana_given`。任意）を足すことにした（#305、ADR-0029）。列・制約・API は `docs/specs/patient-name-parts.md` にあり、`name`・`name_kana` の意味と上の値の決まりは変えない。

**値の決まり（アプリが境界で確かめ、DB の CHECK は最後の守り）**：

| 項目 | 受け付けるもの | 保存の形 |
| --- | --- | --- |
| 氏名 `name` | 前後の空白を除いて1〜100文字。漢字・かな・アルファベットなど文字の種類は限らない（REQ-201 の5）。制御文字（改行・タブを含む）は拒む | 前後の空白（半角 U+0020・全角 U+3000）を除き、語の間の空白は、半角・全角の別や数によらず（半角1つだけでも）全角の空白（U+3000）1つにする（例：`架空 太郎`・`架空  太郎` は `架空　太郎`。アルファベットの氏名も同じで、`Kakuu Taro` は `Kakuu　Taro`）。NFKC の正規化はしない（異体字・記号を変えないため） |
| カナ `name_kana` | NFKC で正規化した後（半角カナは全角になる）、カタカナ（U+30A1〜U+30FA）・長音（ー）・中黒（・）・空白だけで、カタカナを1字以上含む。ひらがな・漢字・英字・数字は拒み、「カタカナで入れてください」と返す（REQ-201 の3） | NFKC の後、氏名と同じく、前後の空白を除き、語の間の空白（半角1つだけでも）を全角の空白（U+3000）1つにする（例：`カクウ タロウ` は `カクウ　タロウ`） |
| 読みの鍵 `name_kana_key` | 保存の形のカナから、空白（U+0020・U+3000）をすべて除いたもの（REQ-202 の3）。アプリが作り、API では受け取らない | |
| 生年月日 | `YYYY-MM-DD`。暦にない日付（2月30日など）は JSON の読み取りで拒む。医療機関の地域の今日（10節：M2 では `Asia/Tokyo` に固定）より後は拒む。1870-01-01 より前も拒む（REQ-201 の4） | `date` |
| 性別 | `male`・`female`・`other`・`unknown` のどれか。空は拒む（REQ-201 の3）。FHIR の AdministrativeGender と同じ符号（ADR-0003 の境界の変換をそのままにできる）。`unknown` は職員が明示して選ぶ値で、空の代わりではない | |
| 郵便番号 | 全角数字・ハイフン・空白を除いて7桁。空なら NULL | 7桁の数字 |
| 住所 | 前後の空白を除いて1〜200文字。制御文字は拒む。空なら NULL | |
| 電話番号 | 全角を半角にし、ハイフン・括弧・空白を除いて、先頭の `+` を任意として数字6〜15桁。空なら NULL | 数字（と先頭の `+`） |
| 理由 | 前後の空白を除いて1〜500文字。制御文字のうち改行は許す | そのまま |

**すべての文字の項目に共通の拒否**（氏名・カナ・住所・理由など。セキュリティのレビューの推奨3）：制御文字（一般カテゴリ Cc。理由の改行だけは許す）に加えて、書式の文字（Cf。右から左への切り替え U+202E、幅のない空白 U+200B、U+FEFF など）と、対になっていないサロゲートを拒む（「使えない文字が含まれています」）。表示の上で別の患者の氏名に見せること（取り違え）と、DB への書き込みでの 500 を防ぐ。カナは NFKC の前にこの確かめをする。

### 4.4 `patients.registration_dismissed_candidate`（「別人として登録」のときに見せた候補）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL。新しく登録した患者。`(tenant_id, patient_id)` → `patients.patient` |
| `candidate_patient_id` | `uuid` | 非NULL。候補として見せた既存の患者。`(tenant_id, candidate_patient_id)` → `patients.patient` |

- 主キー：`(tenant_id, patient_id, candidate_patient_id)`。`CHECK (patient_id <> candidate_patient_id)`。
- 後で二重登録を調べるとき（REQ-209 の印を付けるか、将来の統合 OQ-06）に、「誰が、どの候補を見たうえで別人とした」かを辿れるようにする。

### 4.5 `patients.correction_review_acknowledgement`（訂正の後の確かめ終わり。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `patient_id` | `uuid` | 非NULL |
| `version` | `integer` | 非NULL |
| `change_kind` | `text` | 非NULL、`CHECK (change_kind = 'identity_correction')` |
| `acknowledged_at` | `timestamptz` | 非NULL、既定 `now()` |
| `acknowledged_by` | `uuid` | 非NULL（`StaffId`） |

- 外部キー：`(tenant_id, patient_id, version, change_kind)` → `patients.demographics_version (tenant_id, patient_id, version, change_kind)`。識別情報の訂正の版にだけ付けられることを DB で守る。
- 一意：`UNIQUE (tenant_id, patient_id, version)`（二重の確かめ終わりを止める）。
- 「確かめ待ち」：`change_kind = 'identity_correction'` の版のうち、この表に行のないもの。
- 保険の訂正（REQ-208 の5、#90）は、#90 が保険の版の表に同じ形の確かめ終わりの表を足し、5.7節の一覧の `kind` に `insurance` を足す。

### 4.6 `patients.identity_link`（同一人物の疑いの印。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id` | `uuid` | 非NULL |
| `patient_low` | `uuid` | 非NULL。`(tenant_id, patient_low)` → `patients.patient` |
| `patient_high` | `uuid` | 非NULL。`(tenant_id, patient_high)` → `patients.patient` |
| `generation` | `integer` | 非NULL、`CHECK (generation >= 1)` |
| `reason` | `text` | 非NULL、1〜500文字 |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` |
| `created_by` | `uuid` | 非NULL（`StaffId`） |

- `CHECK (patient_low < patient_high)`：二人の組を1通りの並びで持つ（自分自身への印もこれで拒む）。
- 一意：`UNIQUE (tenant_id, id)`、`UNIQUE (tenant_id, patient_low, patient_high, generation)`、`UNIQUE (tenant_id, id, patient_low, patient_high)`（4.7節の外部キーの先）。
- 索引：`(tenant_id, patient_high)`（大きい側から引くため。小さい側は一意制約の索引で引ける）。
- **並びの決め方**：PostgreSQL の `uuid` の大小は16バイトの先頭からの比較（memcmp）。.NET（Core 以降）の `Guid.CompareTo` も文字列の表し方の順に比べるので、この順と一致する（コードレビューで .NET 10 の30万組を比べ、食い違いは0件。順が違うのは SQL Server の `uniqueidentifier` と `Guid.ToByteArray()` のバイトの並び）。アプリは、並べ方の決まりを1か所に置くため、小文字の `xxxxxxxx-xxxx-…` の文字列の順序比較（`StringComparer.Ordinal`）で並べる関数を1つだけ持つ（`Guid.CompareTo` を使っても同じ順になる）。`ToByteArray()` のバイトで比べない。試験は 9.3節。
- 「有効な印」：組ごとに `generation` の最も大きい行で、4.7節の外した記録がないもの。外した後に付け直すと `generation` が1つ上がった新しい行になる。

### 4.7 `patients.identity_link_removal`（印を外した記録。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id` | `uuid` | 非NULL |
| `link_id` | `uuid` | 非NULL |
| `patient_low` | `uuid` | 非NULL。印の行と同じ値 |
| `patient_high` | `uuid` | 非NULL。印の行と同じ値 |
| `reason` | `text` | 非NULL、1〜500文字 |
| `removed_at` | `timestamptz` | 非NULL、既定 `now()` |
| `removed_by` | `uuid` | 非NULL（`StaffId`） |

- 外部キー：`(tenant_id, link_id, patient_low, patient_high)` → `patients.identity_link (tenant_id, id, patient_low, patient_high)`。外した記録の二人が、印の二人と食い違わないことを DB で守る。印の行は `patients.patient` を指すので、外した記録からも患者に届く（NFR-014 の1）。
- 主キー：`(tenant_id, link_id)`（一つの印は一度だけ外せる）。
- 索引：`(tenant_id, patient_low)`、`(tenant_id, patient_high)`（患者単位の抽出、NFR-014 の3）。
- 二人の患者の列を持たせたのは、外した記録も二人の患者に関する記録で、患者から直接引けるようにするため（NFR-014 の1・3。コードレビューの必須3）。

### 4.8 照会の形（実装の目安）

今の版での検索は、版の表を索引で絞り、より新しい版がないものだけを残す。

```sql
SELECT v.*
FROM patients.demographics_version v
WHERE v.name_kana_key LIKE @kanaPrefix || '%' ESCAPE '\'   -- 条件ごとに足す
  AND NOT EXISTS (
    SELECT 1 FROM patients.demographics_version n
    WHERE n.tenant_id = v.tenant_id AND n.patient_id = v.patient_id AND n.version > v.version)
ORDER BY v.name_kana_key, v.birth_date, v.patient_id
LIMIT 51;  -- 50件を返し、51件目があれば truncated
```

- `@kanaPrefix` は、入力を保存の形と同じ手順で読みの鍵にしてから、`%`・`_`・`\` をエスケープしたもの（読みの鍵の CHECK によりもともと含まないが、受け取った入力の段階で拒む）。
- `tenant_id` の条件は共通フィルタと行単位のセキュリティが足す。EF Core の LINQ で書けるなら LINQ で書き、生の SQL にするときもパラメータで渡す（CA2100 が `src/` でエラー扱い。`.editorconfig`）。
- ビューを作るなら `security_invoker = true`（`tenant-isolation.md` 4.4節）。マテリアライズドビューは作らない。

## 5. API

共通の決まり：

- すべて認証が要る（未認証は 401）。判定の順は、認証 → 操作の権限（403、対象の有無に関係なく）→ 対象の取得（404）→ 入力の検査（400）→ 業務の判断（409 など）。ただし、IDの形が不正なパスは対象を見る前に 400（`tenant-isolation.md` 6節）。
- 患者を指すパスの値と本文の項目は `PatientId`（`uuid` の文字列）。空の GUID・GUID でない値は 400。
- 見えない患者（存在しない、別の医療機関）を指したとき：パスなら 404 で、本文は Kernel の `NotFoundResults.NotFound()` の固定の本文。本文の中の患者（印の相手など）なら 400 の ValidationProblem で、その項目に「存在しません」。どちらも、本当に存在しないIDのときと1バイトも違わない（REQ-703 の2）。
- 失敗の本文は ProblemDetails（RFC 9457）。入力の誤りは ValidationProblem で、`errors` のキーは下の本文の項目名（`name`、`nameKana`、`birthDate`、`sex`、`postalCode`、`address`、`phone`、`reason`、`patientNumber` など）、値は職員に見せる日本語の文。知らない項目のある本文は 400。
- 業務の 409 は `type` で見分ける（下の表）。画面は `type` で出し分け、`title` の文言に頼らない。
- 患者情報を返す応答は、監査ログのコミットが成功した後にだけ返す（ADR-0012、`audit-integrity-chain.md` 4節の手順4）。監査に書けなければ 503 か 500 で、患者情報を返さない。
- 応答・失敗の本文・ログに、要求の値（氏名、カナ、生年月日、電話番号、住所、理由、患者番号）を写さない。ValidationProblem の文は決まった文だけで、入力の値を含めない。
- 書き込みの POST（検索の `POST /api/patients/search` を含む）は、`/api` のまとまりの偽造リクエスト対策（`RequireAntiforgeryForWrites`、`Program.cs`）の対象に入る。エンドポイントごとに外さない。検索を POST にしたことで、検索もその対象になる（9.2節に試験）。
- 版・印を指す要求は、パスの患者と別に、指す行の ID（`uuid`）で受ける。版の番号（患者ごとに 1, 2, 3 … と振るので患者をまたいで重なる）では受けない。指した行がパスの患者のものでなければ、行がないときと同じ 404（NFR-027 の3。臨床安全のレビューの必須1）。

**患者情報を返す応答と閲覧の記録**（セキュリティ・コードのレビューの必須1）：基本情報の項目（氏名・カナ・生年月日・性別・郵便番号・住所・電話番号）か、印・訂正の理由を応答に含める API は、読む前に `IPatientAccessAudit.OpenAsync` を呼ぶ（REQ-702 の2、`audit-integrity-chain.md` 12.4節）。呼ばずに識別情報を返してよいのは下の表のものだけで、表にない API が患者情報を返すことはない。この決まりは試験で守る（9.2節）。

| API | 返すもの | `OpenAsync` を呼ばない理由 | 監査の記録 |
| --- | --- | --- | --- |
| 検索（5.3）、登録の候補（5.1 の 409）、確かめ待ちの一覧（5.7）、有効な印の一覧（5.8） | 識別情報の行（番号・氏名・カナ・生年月日・年齢・性別。住所・電話番号・理由は返さない） | 患者を選ぶための一覧で、患者を開く前の段。住所・電話番号を見るには、その患者を開く（5.4） | `patient.searched`（10節に残りの危険） |
| 未確認の結果の一覧の行（Orders。`docs/specs/lab-results-review.md` 7.3節の `items[]`、#534） | 行ごとの識別情報（受付一覧の行と同じ項目：番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無。`IPatientDirectory.GetBannersAsync`）。住所・電話番号・理由は返さない。`scope=mine` は自分が確認する報告、`scope=all` は医療機関の未確認の報告すべてと、確認済みでも取り込めていない訂正の印のある報告で、どちらも受付一覧と違って日を限らない（未確認や印が残る限り、何日前の報告でも出る） | 医師が届いた結果から確かめる報告を選ぶための一覧で、患者を開く前の段（検索と同じ扱い）。行を開くと患者を開く口（`patients-ui.md` 2.2）を通り、そこで `OpenAsync` が呼ばれる。見られるのは `lab_result.confirm` を持つ医師だけ。医師は検索（5.3。`patient.basic.read`）で同じ項目を日を限らず読めるので、日を限らないことで読める項目・患者の範囲は広がらない | `lab_reviews.pending_viewed`（件数と scope）。行ごとの患者は記録しない（残りの危険：一覧に出ただけで開かなかった患者は、監査で患者ごとにたどれない。検索の `patient.searched` と同じ程度で、検索と違い一覧の中身は医師が入れた条件でなく未確認の報告で決まるので、狙った患者を引き出す道にはならない）。同じ応答の `unlinkNotices[]`・`blockedCorrectionNotices[]` はこの表の例外にせず、出た患者ごとに `patient.viewed` を残す（`lab-results-review.md` 7節の注） |
| 登録の 201 と、同じ `requestId` の送り直しの 200（5.1） | 患者ID・患者番号・版の ID だけ。基本情報の項目は返さない | 登録した職員が自分で入れた患者で、番号を知らせるため | 201 は `patient.registered`。送り直しの 200 は足さない（同じ職員・同じ中身に限る） |
| 登録の 409 `request-id-reused`（5.1） | 先に登録された患者の患者ID・患者番号だけ（登録した職員と同じ職員のときだけ。違えば返さない）。基本情報の項目・版は返さない | 同じ職員が同じ識別子で先に登録した患者を開かせ、新しい識別子での二重登録を防ぐため。中身は画面が 5.4節で開いて読む | 足さない（患者情報を返さないため） |
| 訂正（5.5）、確かめ終わり（5.7）、印を付ける・外す（5.8）の成功・409 | 行の ID・版の番号・時刻・職員だけ。基本情報の項目・理由・相手の識別情報は返さない | 書き込みの結果を知らせるだけ。今の値は画面が 5.4 で開き直して読む | 成功は各操作の種類。409 は足さない（患者情報を返さないため） |
| 結果への対応の一覧（Orders。`docs/specs/lab-result-followups.md` 7.3節の `items[]`・`unlinkNotices[]`、#536） | 行ごとの識別情報（未確認の結果の一覧の行と同じ項目。`IPatientDirectory.GetBannersAsync`）。住所・電話番号・理由は返さない。`scope=role` は自分の職種が担当の指示、`scope=instructed` は自分が指示したもの（医師だけ）、`scope=all` は医療機関のすべて。日を限らない（開いている指示と確かめが要る印が残る限り出る）。知らせ（`unlinkNotices[]`）には、結び付けを取り消された前の患者の組が出る | 看護師・医事職員・医師が、対応する指示を選ぶための一覧で、患者を開く前の段（検索と同じ扱い）。行を開くと患者を開く口（`patients-ui.md` 2.2）を通り、そこで `OpenAsync` が呼ばれ、詳細（7.4）を開いた時点で閲覧が残る。見られるのは `lab_result.respond` を持つ職種だけで、どの職種も検索（5.3）で同じ項目を日を限らず読める | `lab_followups.viewed`（scope・include）。行ごとの患者は記録しない（未確認の結果の一覧と同じ残りの危険）。`unlinkNotices[]` に出た前の患者ごとに `patient.viewed` を残す |
| 受付一覧（Reception。`docs/specs/visit-flow.md` 7.1節、#244） | その日の受付の行ごとの識別情報（番号・氏名・カナ・生年月日・年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無。`IPatientDirectory.GetBannersAsync`）。住所・電話番号・理由は返さない | 受付の窓口と診察室が、その日の患者を選ぶための一覧で、患者を開く前の段（検索と同じ扱い）。見られるのは `appointment.manage.view` を持つ職種だけ | `reception.list_viewed` |
| 予約の一覧（Reception。`docs/specs/appointments.md` 7.1・8.1節、#306） | 受付一覧と同じ項目。住所・電話番号・メモ・理由は返さない。予約日を過ぎて未処理の一覧（`view=overdue`。#376）は、予約の日が今日より前で予約済みの予約を日をまたいで（下限なし）同じ項目で返す | 受付一覧と同じ（その日の患者を選ぶための一覧。overdue は片付けるべき予約を選ぶための一覧）。見られるのは `appointment.manage.view` か `appointment.manage.nutrition.view` を持つ職種だけ | `reception.appointment_list_viewed` |
| 予約の作成の 201 と、同じ職員・同じ `requestId` の送り直しの 200（Reception。`appointments.md` 7.1・8.1節、#306） | 作った予約の患者1人の識別情報（受付一覧の行と同じ項目）。住所・電話番号は返さない。作成の 409 は識別情報を返さない | 電話の予約で患者を選んだ直後に本人を確かめるため（HZ-205）。受付のない患者が多く、`OpenAsync` では閲覧の理由が要って予約が取れない。返す項目は `patient.basic.read` の検索で読める範囲を超えない | 201 は `reception.appointment_created`（患者ID必須）が閲覧を兼ねる。送り直しの 200 は足さない（同じ職員・同じ中身に限る） |
| 「目安はあるが予約がない」の一覧（Orders。`docs/specs/next-visit-guide.md` 6.8・8.2節、#539） | 予約の一覧と同じ識別情報の項目。基にする目安を持ち後の予約のない患者を、日をまたいで（下限なし）返す。住所・電話番号・目安のメモ・取り消しの理由の文は返さない | 予約の overdue の一覧と同じ（予約を取るべき患者を選ぶための一覧。患者を開く前の段）。電話番号を見るには患者を開く。見られるのは `appointment.manage.view` を持つ職種だけ | `next_visit_guide.unbooked_list_viewed`（患者IDなし。next-visit-guide.md 8.2 の残りの危険） |
| 栄養指導の記録の未読の一覧（Records。`GET /api/nutrition-records/unread`、`docs/specs/nutrition-records.md` 6.7節、#538） | 行ごとの患者の識別情報（患者ID・番号・氏名・カナ・生年月日・性別。記録の行の患者の今の基本情報の版。#1126 の実装から、今日の時点の年齢と、同じ読みの患者の有無も）と記録の要約（状態・版・書いた管理栄養士・確定の時刻・指導の日時・時間・形・取消の時刻）。住所・電話番号・記録の4欄・取消の理由・依頼の中身は返さない。範囲は、今の職員が依頼した医師である記録だけで、日を限らない（上限100件） | 医師が、自分の依頼に結び付いた栄養指導の記録のうち読んでいないものを選ぶための一覧で、患者を開く前の段。記録の中身は版の読み（`GET /api/records/{recordId}/versions/{versionId}`）で見て、そこで `OpenAsync` が呼ばれる。入口は `record.nutrition.write.view`（医師・看護師・管理栄養士）だが、依頼した医師でない職員には空。医師は検索（5.3。`patient.basic.read`）で同じ項目を日を限らず読めるので、読める項目・患者の範囲は広がらない | `record.nutrition_unread_viewed`（患者IDなし。PR #926 で足した）。行ごとの患者は記録しない（残りの危険：一覧に出ただけで開かなかった患者は、監査で患者ごとにたどれない。`lab_reviews.pending_viewed` と同じ程度で、一覧の中身は医師が入れた条件でなく自分の依頼に結び付いた未読の記録で決まるので、狙った患者を引き出す道にはならない）。件数だけの口 `…/unread/count`（#1126 の実装から）は患者の情報を返さないので、記録しない |
| 管理栄養士の一覧（Orders。`GET /api/nutrition-worklist?date=`、`docs/specs/lab-orders-and-nutrition-requests.md` 6.8・7.6節、`nutrition-records.md` 6.8節、#537・#538。この行は #956 で足した） | 予約の行と依頼の行ごとの患者の識別情報（患者ID・患者番号・氏名・カナ・生年月日・`?date=` の日の時点の年齢・性別・同じ読みの患者の有無・同一人物の疑いの印の有無。`IPatientDirectory.GetBannersAsync` から作る。カナ・生年月日・性別と2つの印は、行の見分け（UI-3-10、HZ-001）のために #752 で足した）。住所・電話番号・理由（印の理由と、依頼の取消の理由）は返さない。範囲は、`?date=` の日（既定は今日。前後の日も指せる）の栄養指導の予約と、`nutrition-records.md` 6.8 の (a)〜(e) の依頼で、受け付けていない依頼・記録の結び付いていない受け付けた依頼・取消を確かめていない取消した依頼は日を限らず出る。依頼の中身（目的・指導してほしいこと・注意）は、今日の受付がある患者の、取消していない依頼の行にだけ入れ、今日の受付がない患者の行は `contentWithheld` で中身を返さず、取消した依頼の行も中身を返さない（取消の日時・医師・区分だけ） | 管理栄養士が、その日に指導する患者と受けた依頼を選ぶための一覧で、患者を開く前の段（予約の一覧と同じ扱い）。中身を除いた行と予約だけの行は識別の行だけで、依頼の中身は依頼を開く読み（7.6 の `GET /api/nutrition-requests/{id}`）で見て、そこで `OpenAsync`（今日の受付の有無・理由）が呼ばれる。一覧の全体で理由を求めると、理由を選ばせる設定の医療機関で受け箱が止まる（6.8 の6）。見られるのは `record.nutrition.write.view` を持つ職種（医師・看護師・管理栄養士）だけで、どの職種も検索（5.3。`patient.basic.read`）で同じ項目を日を限らず読めるので、日を限らないことで読める項目・患者の範囲は広がらない | 中身を入れた行（今日の受付がある患者）はこの表の例外にせず、患者ごとに1件 `OpenAsync` を呼ぶ（`patient.viewed`、対象 `nutrition_worklist`、ID は患者ID）。中身を除いた行と予約だけの行の患者には記録を積まない。加えて、一覧を読むたびに、患者IDを持たない一覧の単位の記録 `nutrition_request.worklist_viewed` を1件残す（空の一覧でも。#956 で決め、#960 の分を #752 で実装した。予約の一覧の `reception.appointment_list_viewed` と同じ形で、`?date=` の値は入れない）。残りの危険は予約の一覧と同じ（一覧に出ただけで開かなかった患者は、監査で患者ごとにたどれない。一覧の中身は予約と依頼で決まり、職員が入れる条件は日付だけなので、狙った患者を引き出す道にはならない） |
| 始末の要る処方箋の一覧（Orders。`GET /api/prescription-slips/attention`、`docs/specs/prescription-slips.md` 8.3節、#541） | 処方ごとの患者の識別情報（患者ID・患者番号・氏名・カナ・生年月日。`IPatientDirectory.GetBannersAsync`）と、処方ID・受付ID・受付の診療日・始末が要るか・新しい版をまだ刷っていないか・古い紙の番号と発行の時刻と交付の記録の有無・古くなった時刻。薬・量・保険・住所・電話番号・訂正の理由は返さない。範囲は医療機関の全部の処方で、受付の日を限らない | 印刷の後に訂正・取消された処方について、薬局への連絡や紙の回収をする患者を選ぶための一覧で、患者を開く前の段。紙の中身は控え（`GET /api/prescription-slips/{slipId}`）か受付の処方箋の一覧で見て、そこで `OpenAsync` が呼ばれる。見られるのは `prescription.print.view` を持つ職種（医師・医事職員と、設定で許した看護師）だけで、どの職種も検索（5.3）で同じ項目を日を限らず読める | `prescription.slip_attention_viewed`（患者IDなし）。行ごとの患者は記録しない（残りの危険は `lab_reviews.pending_viewed` と同じ程度。一覧は引数を取らず、中身は処方と発行で決まるので、狙った患者を引き出す道にはならない）。件数だけの口 `…/attention/count` は患者の情報を返さないので、記録しない |
| 書き手の閉じていない処方の訂正の下書きの一覧（Orders。`GET /api/prescriptions/open-corrections`、`docs/specs/prescriptions.md` 15.7節、#540。この行は #836 で足した） | 件ごとの患者の識別情報（患者ID・患者番号・氏名・カナ・生年月日・年齢・「同じ読みの患者あり」の印。`IPatientDirectory.GetBannersAsync`。生年月日・年齢・印は、一覧から別の患者を開かないために #1071 で足した。`prescriptions-ui.md` 14.9）と、処方ID・受付ID・受付の診療日・版の番号・試みの番号・作った時刻。性別・住所・電話番号・患者の訂正や印の理由と、処方の中身・訂正の理由は返さない。範囲は、今の職員が書き手の、確定も破棄もしていない訂正の下書き（版2以降）だけで、受付・日を限らない | 置き去りの訂正の下書きを書き手に見せ、確定か破棄で閉じてもらうための一覧で、患者を開く前の段。処方の中身は受付の処方の一覧で見て、そこで `OpenAsync` が呼ばれる。見られるのは `order.confirm.view` を持つ医師だけで、医師は検索（5.3）で同じ項目を日を限らず読める。訂正の下書きを作れるのは処方を確定した医師だけ（15.6.1 の4）なので、出る患者は自分が処方し、自分で訂正を始めた患者に限られる | 足さない（患者ごとの記録も、一覧の単位の記録も積まない。#836 で決めた）。理由：一覧に出る患者は、どれも同じ職員が訂正の下書きを作ったときの `prescription.correction_started`（患者ID必須、対象は処方。15.6.1 の10）で監査に残っているので、誰がどの患者を一覧で見うるかは既存の記録でたどれる。一覧は引数を取らず、中身は職員が入れる条件で変わらないので、狙った患者を引き出す道にもならない。医療機関の書き出しから取り込んだ先では、訂正の始まりの記録は取り込んだ監査ログの記録庫にある（ADR-0028 の決定4） |
| 確定していない記録の一覧（Records。自分の分 `GET /api/unfinalized-records` と、全職員の分 `GET /api/admin/unfinalized-records`。`docs/specs/unfinalized-records.md` 6節、#1599。設計で足した行で、実装は同じチケット） | 記録ごとの患者の識別情報（受付一覧の行と同じ項目。`IPatientDirectory.GetBannersAsync`）と、記録の種類・版の番号・診療の日時・最後に保存した日時・受付の診療日。全職員の分は、書き手と、書き手が今確定できるかも返す。住所・電話番号・理由・記録の4欄・訂正の理由は返さない。自分の分の範囲は、今の職員が書き手の、確定も破棄もしていない下書きだけ。どちらも日を限らない（上限200件）。**全職員の分では、`patient.basic.read` を持たない職員（診療の職種を兼ねない管理者）に、患者番号だけを返し、ほかの識別情報を返さない** | 書きかけを片付けるために、開く記録を選ぶ・書き手に頼む一覧で、患者を開く前の段。記録の中身は受付ごとの記録の読みで見て、そこで `OpenAsync` が呼ばれる。自分の分の入口は `record.physician.write` か `record.nutrition.write`、全職員の分は `record.unfinalized.read_all`（管理者だけ）。識別情報を返す相手は、どちらの口でも検索（5.3）で同じ項目を日を限らず読める職員に限られる | `record.unfinalized_viewed`（自分の分）・`record.unfinalized_all_viewed`（全職員の分）。どちらも患者IDなしで、空の一覧でも1件。行ごとの患者は記録しない（残りの危険は `lab_reviews.pending_viewed` と同じ程度。一覧は引数を取らず、中身は書きかけの有無で決まる）。件数だけの口 `…/count` は患者の情報を返さないので、記録しない |
| レセコンの患者番号の重なりの一覧（BillingLink。`GET /api/billing/patient-link-reviews`、`docs/specs/orca-adapter.md` 4.4節、#1636。設計で足した行で、実装は同じチケット） | 重なった対応の患者ごとの識別情報（患者ID・患者番号・氏名・カナ・生年月日・年齢・性別。`IPatientDirectory.GetBannersAsync`）と、対応のID・理由の符号・組の通し番号。住所・電話番号・レセコンの患者番号は返さない。範囲は、医療機関の今の対応のうち、別の患者と番号が重なるものだけ（上限100組） | 番号の対応づけを見直す患者を選ぶための一覧で、患者を開く前の段。住所などは患者を開いて見て、そこで `OpenAsync` が呼ばれる。見られるのは `billing.operate.view` を持つ職種（医師・看護師・医事職員）。`billing-link-m3.md` 6.4 は、レセコンの受付の一覧をこの操作に広げないとしているが、この一覧は次の3つの理由で広げてよい：(1) この操作を持つ職種は、どれも検索（5.3。`patient.basic.read`）で同じ項目を日を限らず読める、(2) レセコンの側の患者の情報を返さない、(3) 引数がなく、狙った患者を引き出せない | `billing_link.patient_link_reviews_viewed`（患者IDなし。0組でも1件）。行ごとの患者は記録しない（残りの危険：一覧に出ただけで開かなかった患者は、監査で患者ごとにたどれない。`lab_reviews.pending_viewed` と同じ程度） |
| 本体の標準 API の読み（FhirApi。`docs/specs/fhir-read-api.md` 6.1・8.1節、#308） | Patient の識別情報（患者番号・氏名・カナ・生年月日・性別。分け目があれば姓・名）。住所・電話番号・死亡・印・理由は返さない | 診療支援層（継続管理）が台帳の患者を指し、表示するための読みで、検索の結果の行と同じ範囲。電話番号を見るには本体の画面で患者を開く（fhir-read-api.md 10.3） | `fhir.patient_read`（患者ID必須）。0件の検索は `fhir.patient_searched`。#557 で足す件数だけの検索は、識別情報を返さず `fhir.patient_counted`（患者IDなし。`care-enrollment.md` 5節） |

監査に書けないと閲覧も止まる（ADR-0012 の既存の決定。6節）。

操作の権限（`Operation`、`authorization.md` 3.1節）：

| 操作 | 識別子 | 医師 | 看護師 | 管理栄養士 | 医事職員 | 管理者 | 使う API |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 登録・基本情報の訂正（既存） | `patient.register` | ○ | △ | × | ○ | × | 登録、訂正、確かめ終わり |
| 上の見る操作（既存） | `patient.register.view` | ○ | △ | × | ○ | × | 確かめ待ちの一覧・件数 |
| 同一人物の疑いの印（既存） | `patient.duplicate_flag` | ○ | ○ | × | ○ | × | 印を付ける・外す |
| 上の見る操作（既存） | `patient.duplicate_flag.view` | ○ | ○ | × | ○ | × | 有効な印の一覧 |
| **患者の検索・基本情報の閲覧（足す）** | `patient.basic.read` | ○ | ○ | ○ | ○ | × | 検索、詳細（版の一覧・印の履歴を含む） |

- `patient.basic.read` は、REQ-701 の表に行がない（`authorization.md` 3.1節の最後の段落が、この設計で決めるとしていた）。REQ-203 の「誰が」（医事職員、医師、看護師、管理栄養士）に合わせ、4職種を「○」、管理者を「×」とする（管理者は診療の操作を持たない。`authorization.md` 3.2節）。書く操作のない、参照だけの行として `PermissionTable` に足す。`patient.register.view` を流用しない（看護師が既定で探せなくなるため）。
- #87 の実装では、REQ-701 の表（`docs/requirements/common.md`）にこの行を足し、試験の写し `Req701Table` にも足す。要求の文書の変更なので、要求分析の担当（analyst）のレビューを受ける。

### 5.1 登録 `POST /api/patients`（`patient.register`）

登録できるかを先に読む口：`GET /api/patients/registration-status`（`patient.register`。#1643）は `{ "accepting": true }` を返す。`false` は患者番号の門が閉じていること（4.2）。画面は登録の画面を開いたときに1回読む。患者の情報を返さないので、監査に残さない。

要求：

```json
{
  "requestId": "6f1c…（画面が登録の画面を開くたびに作る uuid）",
  "name": "架空 太郎",
  "nameKana": "カクウ タロウ",
  "birthDate": "1980-04-01",
  "sex": "male",
  "postalCode": "1000001",
  "address": "架空県架空市1-2-3",
  "phone": "000-0000-0000",
  "duplicateDecision": null
}
```

- `duplicateDecision` は、候補を見たうえで別人として登録するときだけ `{ "kind": "register_as_distinct", "candidatePatientIds": ["…", "…"] }` を入れる。`kind` はこの1つだけ（既存の患者を選ぶときは登録の要求を送らず、その患者を開く）。
- `postalCode`・`address`・`phone` は省略か `null` でよい。
- 要求の例の氏名・カナの間は半角の空白だが、保存と応答では全角の空白1つになる（4.3節）。5.4節などの応答の例は保存の形で書く。

処理（1つの作業の単位）：

1. 入力を検査する（4.3節）。誤りは 400。
2. 同じ `requestId` の患者がいれば（二重送信）：中身（版1の基本情報と登録した職員）が同じなら、その患者を 200 で返す（新しく作らない、監査も足さない。返すのは下の「登録の応答」の形で、基本情報の項目を含めない）。違えば 409 `request-id-reused`（本文は下の「識別子の再使用」。先に登録された患者の ID だけを返す）。
3. **ロックの前の確かめ**：今の版で、読みの鍵と生年月日が一致する患者を探す（候補）。候補があり、`duplicateDecision` がない、または `candidatePatientIds` が候補のすべてを含まないときは、監査ログに `patient.searched` を積んでコミットし、409 `duplicate-candidates` と候補の一覧を返す。**何も登録しない**（REQ-202 の1・4）。ただし候補を返す前に、同じ `requestId` の患者をもう一度探し、あれば手順2と同じ扱いにする（同じ `requestId` の同時の要求が手順2と手順3の照会のあいだにコミットすると、その患者が候補に見えるため。READ COMMITTED は照会ごとに見え方が新しくなる。#380 で見つけた）。
4. 連番の行をロックして本体を得る（4.2節）。ここから同じ医療機関の登録は1件ずつになる。
5. **ロックの下でもう一度確かめる**：まず同じ `requestId` の患者をもう一度探す（同じ `requestId` の要求が同時に2つ来て、どちらも手順2を通った場合。先の要求がロックを放した後なら、ここで見える）。あれば、トランザクションを取り消して手順2と同じ扱い（200 か 409 `request-id-reused`）にする。なければ手順3と同じ照会をする（READ COMMITTED なので、ロックを待つ間に別の職員が登録した患者も見える）。手順3にはなかった候補が増えていれば、トランザクションを取り消し、新しいトランザクションで `patient.searched` を記録して（`IAuditRecorder.RecordFailureAsync`）、409 `duplicate-candidates` と新しい一覧を返す。
6. `patients.patient`（`duplicate_check` は候補がなければ `no_candidates`、あれば `registered_as_distinct`）、版1、候補があれば `patients.registration_dismissed_candidate` を書く。監査ログに `patient.registered` を積む（対象の患者は書いた行の `id` から取る）。
7. コミットし、201 と下の「登録の応答」を返す。`Location: /api/patients/{patientId}`。
8. コミットで `UNIQUE (tenant_id, registration_request_id)` の違反になったとき（手順5でも見えない時機の同時送信）は、500 `internal-error` にせず、新しいトランザクションで手順2と同じ扱いに読み替える（セキュリティの推奨6・コードの推奨1）。

登録の応答（201、送り直しの 200）：

```json
{ "patientId": "…", "patientNumber": "12344", "demographicsVersionId": "…", "demographicsVersion": 1 }
```

- 基本情報の項目は返さない（5節の共通の決まり）。画面は、続けて患者を開くなら 5.4節を呼ぶ（閲覧の記録が残る）。

識別子の再使用（409 `request-id-reused` の本文）：

```json
{
  "type": "urn:zero:problem:request-id-reused",
  "title": "この登録は既に別の内容で受け付けています",
  "status": 409,
  "registeredPatient": { "patientId": "…", "patientNumber": "12344" }
}
```

- `registeredPatient` は、その `requestId` で先に登録された患者の患者ID・患者番号だけ。基本情報の項目・版・登録した内容の違いは返さない（5節の共通の決まり）。画面はこの患者を 5.4節で開いて、登録された内容を確かめさせる（閲覧の記録はそこで残る。5.9節）。
- 先の患者を登録した職員と要求した職員が違うときは `registeredPatient` を `null` にする（画面が作った識別子を他の職員が使うことは通常ないが、識別子を知っているだけで別の職員の登録した患者の番号を得る経路にしない）。監査は足さない（患者情報を返さないため。送り直しの 200 と同じ）。

候補の一覧（409 の本文）：

```json
{
  "type": "urn:zero:problem:duplicate-candidates",
  "title": "同じ読みと生年月日の患者がいます",
  "status": 409,
  "visitInfoAvailable": false,
  "candidates": [
    {
      "patientId": "…",
      "patientNumber": "12340",
      "name": "架空　太郎",
      "nameKana": "カクウ　タロウ",
      "birthDate": "1980-04-01",
      "age": 46,
      "sex": "male",
      "hasActiveIdentityLink": false,
      "lastVisitDate": null
    }
  ],
  "truncated": false
}
```

- 候補の行は、検索の結果の行（5.3節）と同じ識別情報に `lastVisitDate` を足したもの。住所・電話番号は返さない（患者を開く前の一覧なので。5節の共通の決まり）。候補を見分けるのに住所・電話番号が要るときは、その候補を開く（5.4節。閲覧の記録が残る）。画面設計 #214 の整合確認8 への答え。
- 候補は最大50件（それ以上は実際には起きないと見込むが、上限を置き、超えたら `truncated: true`）。`candidatePatientIds` は最大50件。
- 「別人として登録」を送るときに候補の一部しか含めなかった場合も、手順3で 409 になる（見ていない候補があるまま登録させない）。候補に含まれないIDを `candidatePatientIds` に入れても誤りにしない（手順3と5の間に候補が変わることがあるため）。記録に残すのは、実際の候補と送られたIDの共通部分。

### 5.2 入力の誤りの文（例）

画面がそのまま出せる文にする。値は含めない。

| 項目 | 条件 | 文 |
| --- | --- | --- |
| `name` | 空 | 氏名を入れてください |
| `nameKana` | 空 | カナを入れてください |
| `nameKana` | カタカナ以外 | カタカナで入れてください |
| `birthDate` | 空・形が違う・暦にない | 生年月日を正しい日付で入れてください |
| `birthDate` | 今日より後 | 生年月日に今日より後の日付は入れられません |
| `sex` | 空・一覧にない | 性別を選んでください |
| `phone` | 形が違う | 電話番号は数字で入れてください |
| `postalCode` | 形が違う | 郵便番号は7桁の数字で入れてください |
| `reason` | 識別情報の訂正で空 | 氏名・カナ・生年月日・性別を直すときは理由を入れてください |
| `patientNumber` | 検査用の数字が合わない | 患者IDに誤りがあります。もう一度確かめてください |
| 文字の項目すべて | 書式の文字・対になっていないサロゲート・許さない制御文字（4.3節） | 使えない文字が含まれています |

文言の最終の形は画面設計担当が 12節で決めてよい（`errors` のキーと、誤りの種類の分け方は変えない）。

### 5.3 検索 `POST /api/patients/search`（`patient.basic.read`）

要求（どれか1つ以上。複数は AND）：

```json
{ "patientNumber": "12344", "nameKanaPrefix": "カクウ", "birthDate": "1980-04-01", "phone": "00000000000" }
```

- `patientNumber`：数字だけ（全角は半角に、空白・ハイフンは除く。先頭の 0 は無視）。半角に直せない文字（U+FFFE、対になっていないサロゲート）を含むものは、直す前に番号の誤りとして 400（#1629）。Damm の検査に通らなければ 400（`errors.patientNumber`）。通れば完全一致。
- `nameKanaPrefix`：4.3節の手順で読みの鍵にしてから前方一致。1文字以上。カタカナ以外は 400。
- `nameKanaExact`：4.3節の手順で読みの鍵にしてから完全一致（登録の重複の候補と同じ比べ方。3.3節の早めの知らせに使う）。`nameKanaPrefix` と同時に送ると 400。
- カナの欄は、サーバーではひらがなをカタカナに直さない（登録のカナの規則、REQ-201 の3 と同じ規則にそろえる）。ひらがなで入れられるようにするなら、画面が送る前にカタカナに直し、直した値を欄に見せる（画面設計 #214 の整合確認1。12節で画面設計担当が書く）。
- `birthDate`：完全一致。
- `phone`：4.3節の手順で正規化してから完全一致。
- 条件が一つもないときは 400。

応答 200：

```json
{
  "results": [
    {
      "patientId": "…",
      "patientNumber": "12340",
      "name": "架空　太郎",
      "nameKana": "カクウ　タロウ",
      "birthDate": "1980-04-01",
      "age": 46,
      "sex": "male",
      "hasSameKana": true,
      "hasActiveIdentityLink": false
    }
  ],
  "truncated": false
}
```

- 並びは読みの鍵、生年月日、内部IDの順。最大50件で、それを超えたら `truncated: true`（画面は「条件を足してください」と出す）。
- `hasSameKana`：同じ医療機関に、読みの鍵が同じ別の患者がいる（自分を数えない。生年月日は問わない。REQ-204 の2、NFR-027 の5、UI-3-10）。人数は返さない（画面は「同じ読みの患者あり」と出す。#214 の整合確認7）。
- `hasActiveIdentityLink`：有効な同一人物の疑いの印がある。
- `age`：医療機関の地域の今日の日付での満年齢（10節）。画面は表示する年齢を自分の時計で計算しない（入力の途中に、入れた日付の確かめのために出す目安は画面の計算でよい）。2月29日生まれの患者は、うるう年でない年は3月1日に1つ上がる（年齢計算ニ関スル法律と民法143条2項で、2月28日の終わりに1年が満ちるため。日付で数えると3月1日から）。
- 監査ログに `patient.searched`（患者IDなし、条件なし）を積んでから返す。結果が0件でも残す（REQ-203 の5）。結果の各患者を「開いた」とは記録しない（開くのは 5.4節）。
- `patientNumber` の検索で1件に当たった場合も、患者を開くのは画面が 5.4節を呼んだとき。画面は、番号を入れたら結果の行（氏名・生年月日）を見せてから開く（UI-3-11）。これは Damm で見つけられない桁の抜け・入れすぎ（3.1節）を補う手順でもあるので、省かない。
- 患者番号から内部の `patientId` を得る口は、この検索だけ（印の相手を指すとき（5.8節）も、画面はこの検索を `patientNumber` で呼んで `patientId` を得る）。

### 5.4 患者の詳細（患者を開く）`GET /api/patients/{patientId}?accessReason=<符号>&include=<追加>`（`patient.basic.read`）

- `include`（任意、カンマ区切り）：`versions`（版の一覧、5.6節）、`identityLinkHistory`（外した印を含む印の履歴、5.8節）。知らない値は 400。画面が詳細・版の一覧・印の履歴を1回の要求で読めるようにし、1回開くと閲覧の記録が1件、理由を選ばせるのも1回にする（画面設計 #214 の整合確認3）。版の一覧・印の履歴を別の口にしないのは、口ごとに `OpenAsync` を呼ぶと、1回開くたびに閲覧が3件残り、理由を3回選ばせることになるため。後から履歴を開いたときに `include` をつけて呼び直すと、閲覧の記録がもう1件残る（実際に読み直したので、それが正しい記録）。
- 患者がいなければ 404。
- いれば `IPatientAccessAudit.OpenAsync(patientId, 受付があるか, accessReason)` を、患者情報を読む前に呼ぶ（`audit-integrity-chain.md` 12.4節）。受付があるかは `IPatientVisitInfo`（7.2節）から。実装がない M2 では「受付なし」として渡す。
  - `ReasonRequired`（医療機関が理由を選ばせる設定で、理由がない）：403、`type` は `urn:zero:problem:access-reason-required`。患者情報を返さない。画面は理由の一覧（`emergency_contact`・`result_followup`・`document_preparation`・`visit_preparation`・`other`）から選ばせて送り直す。M2 では受付がないので、その設定の医療機関では毎回これになる。
  - `InvalidReason`：400（`errors.accessReason`）。
- 応答 200：

```json
{
  "patientId": "…",
  "patientNumber": "12340",
  "demographicsVersion": {
    "versionId": "…",
    "version": 3,
    "changeKind": "contact_update",
    "recordedAt": "2026-12-03T02:00:00Z",
    "recordedBy": { "staffId": "…", "displayName": "架空 事務二" }
  },
  "name": "架空　太郎",
  "nameKana": "カクウ　タロウ",
  "birthDate": "1980-04-01",
  "age": 46,
  "sex": "male",
  "postalCode": "1000001",
  "address": "架空県架空市1-2-3",
  "phone": "00000000000",
  "hasSameKana": true,
  "registeredAt": "2026-12-03T01:23:45Z",
  "registeredBy": { "staffId": "…", "displayName": "架空 事務一" },
  "identityLinks": [
    {
      "linkId": "…",
      "otherPatient": { "patientId": "…", "patientNumber": "5671", "name": "架空　太郎", "nameKana": "カクウ　タロウ", "birthDate": "1980-04-01", "sex": "male" },
      "reason": "…",
      "createdAt": "…",
      "createdBy": { "staffId": "…", "displayName": "…" }
    }
  ],
  "pendingCorrectionReview": false,
  "visitInfoAvailable": false,
  "lastVisitDate": null,
  "versions": null,
  "identityLinkHistory": null
}
```

- `demographicsVersion` は今の版。`versionId` は訂正（5.5節）の `expectedVersionId` に使う。`recordedAt`・`recordedBy` は、最後に変えた日時と職員（登録のままなら登録の日時と職員）。
- `identityLinks` は有効な印だけ。外した印は `include=identityLinkHistory` の `identityLinkHistory` で見る。
- `versions`・`identityLinkHistory` は、`include` で求めたときだけ配列で、求めないときは `null`。
- 職員の表示名は Access の `IStaffDirectory`（`m2-modules.md` 4節）から読む。まだないので、#87 で Access に足す（職員IDの集まりから表示名を返す読み取りだけの公開メソッド。医療機関は `ITenantContext` から決まる）。表示名が引けない職員（退職などで行がない場合は今はない）は `displayName: null`。
- 時刻は UTC の ISO 8601。画面が医療機関の地域の時刻で見せる。

### 5.5 基本情報の訂正 `POST /api/patients/{patientId}/demographics-versions`（`patient.register`）

要求（訂正の後のすべての項目を送る。送らない項目を「消す」と読み違えないよう、部分の更新にしない）：

```json
{
  "expectedVersionId": "…（画面が開いたときに読んだ今の版の versionId）",
  "name": "架空 太郎",
  "nameKana": "カクウ タロウ",
  "birthDate": "1980-04-02",
  "sex": "male",
  "postalCode": "1000001",
  "address": "架空県架空市1-2-3",
  "phone": "00000000000",
  "reason": "登録時の生年月日の誤り（本人の保険証で確認）"
}
```

- 画面は、変えない項目も開いたときの値のまま送る（送らない・空の項目は「消す」と読む）。識別情報だけを直す画面でも郵便番号・住所・電話番号を、連絡先だけを直す画面でも氏名・カナ・生年月日・性別を、開いたときの値で入れる（#214 の整合確認4・6）。
- 患者を版の番号（整数）でなく版の行の ID で指すのは、版の番号が患者をまたいで重なる（多くの患者が版1）ため。画面の誤りでパスが別の患者を指したとき、版の番号では「期待の版と今の版が同じ」として通り、別の患者の基本情報が全部置き換わる（臨床安全のレビューの必須1）。版の行の ID は患者ごとに違うので、その食い違いを 404 で止められる。

処理：

1. 患者がいなければ 404。`expectedVersionId` の版の行がない、またはその行の `patient_id` がパスの患者でなければ 404（行がないときと同じ本文。NFR-027 の3）。入力を検査する（4.3節）。
2. 今の版を読み、正規化した値で項目ごとに比べる。
   - 何も変わらない：`expectedVersionId` が今の版なら 200 と下の「訂正の応答」（今の版）を返し、版を足さない。
   - 氏名・カナ・生年月日・性別のどれかが変わる：`identity_correction`。`reason` が空なら 400。
   - 郵便番号・住所・電話番号だけが変わる：`contact_update`。`reason` は任意。
3. `expectedVersionId` が今の版でない：送られた中身が今の版と同じなら（二重送信）200 と「訂正の応答」（今の版）を返す。違えば 409 `version-conflict`。409 の本文は今の版の `versionId`・`version`・`changeKind`・`recordedAt`・`recordedBy`（職員IDと表示名）だけで、基本情報の項目を含めない（5節の共通の決まり）。画面は `recordedBy.staffId` を自分の職員IDと比べて、「ほかの職員が先に直しました」と「別の画面で先に直しています」を出し分け、5.4節で開き直して今の値を見せ、入れ直させる（#214 の整合確認10、UI-6-7）。
4. 今の版の番号 + 1 の行を足す。一意制約の違反（同時の訂正）は 409 `version-conflict`（本文は手順3と同じ形で、読み直した今の版）。
5. 監査ログに `patient.demographics_corrected`（対象は足した版の行、患者は書いた行の患者）を積み、コミットし、201 と「訂正の応答」（足した版）を返す。
- 識別情報の訂正では、確かめ待ち（4.5節）に自動で載る（別の行は作らない）。

訂正の応答（200・201）：

```json
{
  "patientId": "…",
  "demographicsVersion": { "versionId": "…", "version": 4, "changeKind": "identity_correction", "recordedAt": "…", "recordedBy": { "staffId": "…", "displayName": "…" } },
  "sameKanaAndBirthDatePatientCount": 0
}
```

- 基本情報の項目は返さない。画面は 5.4節で開き直す（閲覧の記録が残る）。
- `sameKanaAndBirthDatePatientCount`：識別情報の訂正（201）のとき、訂正後の読みの鍵と生年月日が一致する**別の**患者の数。登録と違って訂正では止めず、知らせるだけ（訂正は誤りを正すもので、止めると正しい値を入れられなくなる）。1以上なら画面は「同じ読みと生年月日の患者が N 人います。同じ人なら同一人物の疑いの印を付けてください」と出し、検索（5.3節、`nameKanaExact` と `birthDate`）で見せる。数だけを返すのは、患者を開く前の段で識別情報を返さないため（臨床安全の推奨3）。連絡先の訂正と 200 では `null`。

### 5.6 版の一覧（5.4節の `include=versions`）

- 別の口は作らない（5.4節の `include` の説明）。詳細と同じ1回の `OpenAsync` で読む。
- `versions`：新しい順の版の配列。各版は `versionId`、`version`、`changeKind`、全項目、`changedFields`（前の版と違う項目名の配列。版1は空）、`reason`、`recordedAt`、`recordedBy`（職員IDと表示名）、`reviewAcknowledgement`（識別情報の訂正なら `{ acknowledgedAt, acknowledgedBy }` か `null`。それ以外は欄を出さない）。
- 版1には `duplicateCheck` を足す：`{ "result": "no_candidates" | "registered_as_distinct", "dismissedCandidates": [{ "patientId": "…", "patientNumber": "…" }] }`。`dismissedCandidates` は「別人として登録」のときに見せた候補（4.4節）の、患者IDと患者番号だけ（氏名などは返さない。見るときはその患者を開く）。`no_candidates` なら空の配列（#214 の整合確認11）。それ以外の版には欄を出さない。
- 画面の「変更・訂正の履歴」は、`versions`（訂正と確かめ終わり、版1の `duplicateCheck`）と `identityLinkHistory`（印を付けた・外した）を、時刻で並べて組み立てる。
- 件数は患者1人あたり多くないので、ページに分けない（100版を超えたら見直す）。

### 5.7 訂正の確かめ待ち

- 一覧 `GET /api/patients/correction-reviews`（`patient.register.view`）：確かめ待ちの版を古い順に返す。各行は `kind`（M2 では `demographics` だけ。#90 で `insurance` を足す）、患者の識別情報（5.3節の結果の行と同じ形）、`version`、`changedFields`、`recordedAt`、`recordedBy`。最大200件で `truncated`。監査ログに `patient.searched` を積む。
- 件数 `GET /api/patients/correction-reviews/count`（`patient.register.view`）：`{ "count": 12 }`。確かめ待ちの版の数だけで、患者を特定する情報を返さないので、監査ログに積まない（画面の行き先の列に「確かめ待ち（N件）」を出すため。一覧を毎回読むと `patient.searched` が画面の切り替えのたびに増え、200件を超えると数えられない。#214 の整合確認14）。上限なしで数える（索引で数えられる規模）。
- 確かめ終わり `POST /api/patients/{patientId}/demographics-versions/{versionId}/review-acknowledgement`（`patient.register`）：本文なし（`{}`）。版はパスの `versionId`（版の行の ID）で指す。版の番号で指さないのは 5節の共通の決まり（版の番号は患者をまたいで重なり、パスの患者を誤ると別の患者の確かめ待ちが消える。臨床安全のレビューの必須1）。
  - 患者がいない、その版の行がない、その版の行がパスの患者のものでない：404（同じ本文。NFR-027 の3）。その版が識別情報の訂正でない：409 `review-not-required`。
  - すでに確かめ終わっている（二重送信、別の職員が先に済ませた）：200 で既存の記録を返し、足さない。
  - 足したら監査ログに `patient.correction_review_acknowledged`（患者は版の行の患者）を積み、201。
  - 応答（200・201）：`{ "versionId": "…", "acknowledgedAt": "…", "acknowledgedBy": { "staffId": "…", "displayName": "…" } }`。基本情報の項目は返さない。画面は `acknowledgedBy.staffId` を自分の職員IDと比べ、「○○さんが先に確かめ終えています」と「確かめ終えました」を出し分ける（UI-6-7、#214 の整合確認21）。

### 5.8 同一人物の疑いの印

付ける `POST /api/patients/{patientId}/identity-links`（`patient.duplicate_flag`）：

```json
{ "otherPatientId": "…", "reason": "同じ保険証の番号で別の番号に受付がある" }
```

- 画面は相手を患者番号で受け取り、検索（5.3節、`patientNumber`）で `otherPatientId` を得る。番号の検査用の数字の誤りは、検索の 400 `errors.patientNumber` で分かる。

1. パスの患者がいなければ 404。`otherPatientId` が見えない（存在しない、別の医療機関）なら 400（`errors.otherPatientId`「存在しません」。REQ-209 の7）。同じ患者なら 400（`errors.otherPatientId`「同じ患者には付けられません」）。理由が空なら 400。
2. 二人を 4.6節の順に並べ、組の最新の回を読む。有効なら 409 `already-linked` と既存の印の要約（二重送信も同じ。画面は「既に付いています」と出す）。
3. `generation = 最新 + 1`（なければ1）で行を足す。一意制約の違反（同時に付けた）は 409 `already-linked`。
4. 監査ログに `patient.identity_link_added` を**患者ごとに2件**積む（対象は印の行、患者は印の行の `patient_low`・`patient_high` から取る）。REQ-209 の8を、どちらの患者で絞っても見つかるようにするため。
5. 201 と印の要約。

印の要約（付ける 201・409 `already-linked`）：`{ "linkId": "…", "patientId": "…", "otherPatientId": "…", "createdAt": "…", "createdBy": { "staffId": "…", "displayName": "…" } }`。相手の氏名・カナ・生年月日と理由は返さない（5節の共通の決まり。相手の識別情報は、画面が検索で既に見せている）。印の全体は 5.4節で開き直して読む。

外す `POST /api/patients/{patientId}/identity-links/{linkId}/removal`（`patient.duplicate_flag`）：

```json
{ "reason": "別人と確認（生年月日の聞き取り）" }
```

1. パスの患者がいない、印がない、印がパスの患者に関わらない（どちらの側でもない）：404（NFR-027 の3。患者と対象の食い違いを「ない」として扱う）。理由が空なら 400。
2. すでに外されている（二重送信を含む）：409 `already-removed` と既存の外した記録の要約。
3. 外した記録を足す（`patient_low`・`patient_high` は印の行から写す）。主キーの違反（同時に外した）は 409 `already-removed`。
4. 監査ログに `patient.identity_link_removed` を患者ごとに2件（患者は外した記録の行の二人から取る）。
5. 200 と外した記録の要約。

外した記録の要約（200・409 `already-removed`）：`{ "linkId": "…", "removedAt": "…", "removedBy": { "staffId": "…", "displayName": "…" } }`。理由は返さない（409 のとき、別の職員が書いた理由を開かずに読めないように）。画面は `removedBy.staffId` で「○○さんが先に外しています」を出し分ける。

一覧：

- 患者の印の履歴（5.4節の `include=identityLinkHistory`）：外したものを含む、その患者に関わる印のすべて（新しい順）。各要素は 5.4節の `identityLinks` の要素の形に `removal: { reason, removedAt, removedBy } | null` を足したもの。別の口は作らない（5.4節の `include` の説明）。
- 医療機関の有効な印の一覧 `GET /api/patients/identity-links?offset=0&limit=100`（`patient.duplicate_flag.view`）：有効な印の組を新しい順に（`limit` は既定100・上限500。応答に `total` を入れ、画面は区切りごとに読む）。各要素は `linkId`・`createdAt`・`createdBy`（職員IDと表示名）と、二人の識別情報の行（5.3節の結果の行の形）。理由は返さない（印の理由は患者を開いて見る。5節の共通の決まり）。外した印はこの一覧に出さない（各患者の詳細の `identityLinkHistory` で見る。#214 の整合確認13）。NFR-027 の8（統合がない間も二重登録を一覧にできる）に使う。監査ログに `patient.searched` を積む。

### 5.9 問題の種類（`type`）

| `type` | 状態 | 場面 |
| --- | --- | --- |
| `urn:zero:problem:duplicate-candidates` | 409 | 5.1 の手順3・5 |
| `urn:zero:problem:request-id-reused` | 409 | 5.1 の手順2 |
| `urn:zero:problem:patient-number-not-confirmed` | 409 | 5.1。患者番号の門が閉じている（4.2。#1643）。登録済みの `requestId` の送り直し（200）より後、重複の候補より前に返すので、候補の患者は返さない。何も登録せず、連番も進めない |
| `urn:zero:problem:version-conflict` | 409 | 5.5 |
| `urn:zero:problem:review-not-required` | 409 | 5.7 |
| `urn:zero:problem:already-linked` | 409 | 5.8 |
| `urn:zero:problem:already-removed` | 409 | 5.8 |
| `urn:zero:problem:access-reason-required` | 403 | 5.4 の `OpenAsync`（`include` の有無によらない） |
| 既存（`temporarily-unavailable`・`commit-outcome-unknown`・`internal-error`） | 503・500 | `audit-integrity-chain.md` 12.5節 |

- 403 は、操作の権限がない（Access の拒否）と、理由が要る（`access-reason-required`）の2種類がある。画面は `type` で見分け、`access-reason-required` なら理由を選ばせて送り直す。それ以外の 403 をセッションの問い直し（UI-6-6）で扱う（#214 の整合確認2）。
- `commit-outcome-unknown`（結果が分からない）を受けた画面は、同じ要求をそのまま送り直してよい。登録は同じ `requestId` で（5.1 の手順2で、登録済みならその患者が返る）、訂正は同じ `expectedVersionId` と本文で（5.5 の手順3で、済んでいれば 200）、確かめ終わり・印を外すは同じ要求で（200 か 409 `already-removed`）、印を付けるは同じ要求で（409 `already-linked`）結果が分かる。
- `request-id-reused`（409）は、同じ `requestId` で中身の違う登録を送ったとき。画面は登録の画面を開くたびに `requestId` を作り直し、送り直しのときだけ同じ値を使う。この 409 は、その `requestId` で既に患者が登録されたことを意味する。新しい `requestId` で送り直させると、先に登録された患者と合わせて同じ人が2人になる（生年月日を直していれば重複の候補にも当たらない）ので、**送り直させない**。画面は入力を変えられないまま残し、本文の `registeredPatient` の患者を開いて登録された内容を確かめ、違っていれば訂正（5.5節）させる。`registeredPatient` が `null` のときは、患者を探して確かめさせる。文言と流れは `patients-ui.md` 4.4節。

## 6. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 権限がない（管理栄養士が登録する、管理者が検索する） | 403。Access が拒否を記録する（REQ-701 の5）。対象の有無に関係なく同じ |
| 入力の誤り | 400 の ValidationProblem。何も書かない。監査に残さない（入力の誤り） |
| 登録の二度押し・通信の切れた後の送り直し | 同じ `requestId` なら、最初の患者が返る（5.1 の手順2）。新しい番号は付かない |
| 二人の職員が同じ人を同時に登録 | 連番のロックで1件ずつになり、後の要求はロックの下の確かめで先の患者を候補として受け取る（5.1 の手順5） |
| 二人の職員が同じ患者を同時に訂正 | 版の一意制約で後の要求が 409 `version-conflict`。前の訂正は消えない |
| 印を同時に付ける・外す | 一意制約・主キーで後の要求が 409 |
| 別の医療機関の患者を指す | パスは 404、本文は 400。存在しない場合と同じ本文（REQ-703 の2） |
| パスの患者と、印・版が食い違う | 404（NFR-027 の3） |
| 同じ `requestId` の登録が同時に2つ届く | 後の要求は、ロックの下の確かめ（5.1 の手順5）か一意制約の違反の読み替え（手順8）で、先の要求と同じ患者を 200 で受け取る。自分が今登録した患者が「重複の候補」として出ることはない |
| 画面の誤りで、パスが別の患者を指した訂正・確かめ終わり・印を外す | 版・印の行の ID がパスの患者のものでないので 404。別の患者の版は増えず、確かめ待ちも消えない（5節の共通の決まり） |
| 監査ログに書けない | 業務の書き込みも残らない。503・500。患者情報を返さない（ADR-0012）。閲覧も止まるので、監査の障害は患者の基本情報を開けない障害になる。その間の業務の続け方（停止時の写し、NFR-045 など）は業務継続の設計で扱う前提で、この設計では決めない（臨床安全の推奨4） |
| 結果が分からない（コミットの応答が届かない） | 503 `commit-outcome-unknown`。登録は同じ `requestId` で送り直せる |
| 連番の行がロックされたまま待たされる | `lock_timeout`（5秒、作業の単位）で 503 `temporarily-unavailable`。画面は送り直させる（`requestId` で二重にならない） |
| 医療機関の地域の時刻の情報（tzdata）がない | 起動時に `Asia/Tokyo` を引けなければ起動しない（今日の判定を誤るより止める） |

ログ：例外とアプリのログには、操作の種類・相関ID・問題の種類だけを出す。患者ID（内部・番号とも）、氏名、カナ、生年月日、電話、住所、理由、検索の条件を出さない。EF Core の「機微なデータのログ」（`EnableSensitiveDataLogging`）を有効にしない。

## 7. モジュールの公開する型とメソッド

`Zero.Modules.Patients`（スキーマ `patients`、依存は Kernel・Audit・Access。`m2-modules.md` 3節）。モジュールの中は `internal` にし、他のモジュールに見せるのは下だけ。医療機関IDを引数に取る公開メソッドを作らない。

### 7.1 Patients が公開するもの

- `readonly record struct PatientNumber`：`long` を持ち、構築子と `TryParse(string?, out PatientNumber)` で Damm の検査を通らない値・0以下を拒む。Damm の計算と、打った文字をそろえる部品は `Zero.Kernel.Identifiers`（`Damm`・`TypedNumberText`）にあり、検査の依頼番号と共有する（#1629）。`ToString()` は先頭の 0 のない数字。JSON は文字列で読み書きする（`"12340"`）。数としての大小や足し算を見せない。
- `IPatientDirectory`（読み取りだけ。行単位のセキュリティにより別の医療機関の患者は「いない」）：
  - `Task<bool> ExistsAsync(PatientId id, CancellationToken ct)`（NFR-014 の1）
  - `Task<PatientBanner?> GetBannerAsync(PatientId id, CancellationToken ct)`：患者番号、氏名、カナ、生年月日、年齢、性別、同じ読みの印、有効な同一人物の疑いの印の相手（`PatientId` と患者番号）。#88 が表示に使い、#89 が相手のアレルギーの印を足す。
  - `Task<PatientDemographics?> GetDemographicsAsync(PatientId id, int version, CancellationToken ct)`：版の番号で引く（REQ-208 の3。M3 の記録が確定時点の版を読む）。
  - `Task<int?> GetCurrentDemographicsVersionAsync(PatientId id, CancellationToken ct)`：M3 の記録が確定時に版の番号を持つため。
  - 公開メソッドは監査の記録を積まない。患者情報を画面に出すモジュールが、自分の操作として `IPatientAccessAudit` を呼ぶ。
- `IPatientRegistrar.RegisterAsync(NewPatient input, DuplicateDecision? decision, CancellationToken ct)`：5.1節と同じ処理（同じ確かめ、同じ監査）。HTTP の登録もこれを使う。#91（架空の患者データの道具）はこれだけで患者を作る。登録した職員は `ICurrentUser.StaffId` から取るので、道具は架空の職員の範囲を作って呼ぶ（その形は #91 で決める）。→ #91 で決めた（`synthetic-patients.md` 3.2・4節）：二重送信の扱いのために引数に識別子 `PatientRegistrationRequestId` を足し（`RegisterAsync(requestId, input, decision, ct)`）、結果は種類で分けた `PatientRegistrationResult`（候補の識別情報を含めない）にする。口が自分でトランザクションを始めて終える。道具は生成専用の架空の職員「架空 データ生成」として呼ぶ。
  - **認可**：このメソッドは操作の権限（`patient.register`）を確かめない。呼ぶ側が確かめる（Access は操作の権限を確かめる公開の口を持たず、HTTP のエンドポイントの方針として当てる形のため。`authorization.md`）。HTTP の登録はエンドポイントに `patient.register` の方針を付ける。HTTP 以外から呼んでよいのは #91 の道具（開発・試験の環境だけで動くもの）だけとし、それ以外のモジュールが呼ぶ場合は、その設計メモで認可の当て方を決めてから足す。アーキテクチャの試験で、`IPatientRegistrar` を参照するアセンブリを Patients 自身と #91 の道具に限る（セキュリティの推奨2）。
- `PatientBanner`・`PatientDemographics`・`NewPatient`・`DuplicateDecision`・`Sex`（列挙）などの公開の型。項目は 4.3節と同じ型で、患者を指す項目は `PatientId`。

### 7.2 Patients が定め、ほかのモジュールが実装するもの

- `IPatientVisitInfo`（受付のモジュールが実装し、DI に登録する。#244 で実装した）：
  - `Task<IReadOnlyDictionary<PatientId, DateOnly?>> GetLastVisitDatesAsync(IReadOnlyCollection<PatientId> patients, CancellationToken ct)`
  - `Task<bool> HasVisitTodayAsync(PatientId patient, CancellationToken ct)`
- 登録がなければ、Patients は `visitInfoAvailable: false`、最終来院日 `null`、「受付なし」として扱う（起動は止めない）。依存の向きは受付 → Patients のままで、Patients は受付を参照しない（`ICurrentUser` を Kernel に置いて Access が実装するのと同じ形）。

### 7.3 他のモジュールに足すもの

- Access：`Operation.PatientBasicRead`（`patient.basic.read`）と `PermissionTable` の行（5節の表）。`IStaffDirectory`（5.4節）。
- Audit：操作の種類と対象の種類（8節）。`audit-integrity-chain.md` 12.3節の一覧も直す。

## 8. 監査ログ（REQ-704、NFR-016）

足す操作の種類（`AuditAction`、すべて `audit` の連鎖）：

| 符号 | 患者IDが必須 | 対象 | いつ |
| --- | --- | --- | --- |
| `patient.registered` | はい | `patient` | 5.1 |
| `patient.demographics_corrected` | はい | `patient_demographics_version`（足す） | 5.5 |
| `patient.correction_review_acknowledged` | はい | `patient_demographics_version` | 5.7 |
| `patient.identity_link_added` | はい | `identity_link`（足す） | 5.8（患者ごとに1件、計2件） |
| `patient.identity_link_removed` | はい | `identity_link` | 5.8（同上） |
| `patient.searched` | いいえ | なし | 検索、重複の候補を返したとき、確かめ待ちの一覧、有効な印の一覧（確かめ待ちの件数では積まない） |
| 既存の `patient.viewed`・`patient.viewed_without_appointment` | はい | `patient` | 5.4（`include` の有無によらず1回の要求で1件。`IPatientAccessAudit`） |

- 監査ログに入れるのは種類・患者ID・対象のIDだけ。氏名・カナ・理由・検索の条件は入れない（REQ-704 の2）。理由は Patients の表にあり、対象のIDから辿れる。
- 患者IDは、書いた行・読んだ行が属する患者の値から取る（`audit-integrity-chain.md` 12.4節の申し送り）。要求のパスの値をそのまま入れない。試験で、パスと違う患者の行に触れる経路がないことを確かめる（9.2節）。
- 失敗（400）は記録しない。拒否（403）は Access が記録する。

## 9. どう確かめるか

試験の名前と `[Trait("Req", …)]` で、要求のどの条件かが分かるようにする（例：`REQ202_3_half_width_kana_and_spaces_still_match_as_candidate`）。架空の医療機関と架空の患者（「架空 太郎」「カクウ タロウ」など、架空と分かる名前）だけを使う。

### 9.1 単体の試験（DBなし）

- `PatientNumber`：Damm の既知の値（本体 `572` の検査用の数字は `4`。Damm の原典の表による）。本体1〜10万のすべてについて、1桁を別の数字にした値と、隣り合う2桁を入れ替えた値（同じ数字どうしを除く）が `TryParse` で拒まれる。先頭の 0 の有無で同じ値になる。0・負・桁あふれを拒む。
- カナの正規化：半角カナ、全角・半角の空白、空白の数の違いが同じ読みの鍵になる（REQ-202 の3）。ひらがな・漢字・英字・数字・カタカナを含まない空白だけの入力を拒む（REQ-201 の3）。
- 生年月日：医療機関の地域の日付の境目（UTC で前日の 15:00 以降は日本の翌日）を `TimeProvider` で作り、今日は通り、明日は拒む（REQ-201 の4）。2月30日は JSON の読み取りで 400。
- 訂正の種類の判定：項目ごとの変化と、正規化だけの違い（半角カナを全角にしただけ）が変化にならないこと。
- 使えない文字：氏名・カナ・住所・理由に、U+202E・U+200B・U+FEFF、対になっていないサロゲート（`"\uD800"`）、タブを入れると 400（理由の改行は通る）。
- 年齢：2000-02-29 生まれが、2027-02-28 に26歳、2027-03-01 に27歳、2028-02-29 に28歳。誕生日の前日と当日の境目。
- 二つの患者IDを並べる関数：`StringComparer.Ordinal` の順と `Guid.CompareTo` の順が、先頭の桁の上位ビットが立つ組（`8…`〜`f…`）を含む乱数の組で一致する（並べ方の決まりを1か所に置いた前提を守る）。
- NFR-014 の2：Patients の公開の型・メソッドと、エンドポイントの引数・本文の型を反射で読み、患者を指す項目（名前に `patient` を含むもの）が `string`・`Guid`・`long` でないこと。集まり（`IEnumerable<T>`・配列・辞書のキーと値）の要素の型と、null 許容（`Guid?`）の中の型も確かめる（`candidatePatientIds` のような項目を見逃さないため。コードの推奨3）。

### 9.2 API の試験（実DB、`tests/Zero.Api.Tests/Patients/`）

受入条件ごとに置く。主なもの：

- REQ-201：登録で番号が付く／同じ医療機関で番号が重ならない（同時に20件の登録を流して、番号がすべて違い、連番に穴がない）／訂正の後も患者IDと番号が変わらない／必須項目ごとの 400／カナ以外の 400／未来と暦にない日付の 400／アルファベットの氏名で登録できる／登録した職員と日時が残る。
- REQ-202：候補があると 409 で何も書かれない（表の行数が変わらない）／`register_as_distinct` を送ったときだけ登録され、見せた候補と職員・日時が残る／候補の一部だけを含めた「別人として登録」は 409／半角カナ・空白違いでも候補に出る／409 の後に何も送らなければ何も残らない／**同じ人を2人の職員が同時に登録すると、後の要求が候補を受け取る**（連番のロックの下の確かめ。ロックの下の確かめを外す変異で落ちることを確かめる）／**同じ `requestId` の登録を同時に2つ送ると、両方が同じ患者を 200・201 で受け取り、`duplicate-candidates` にも 500 にもならない**（5.1 の手順5・8）／登録の 201 と送り直しの 200 に基本情報の項目がない／**同じ `requestId` で中身を変えた登録は 409 `request-id-reused` で、患者が増えず、本文の `registeredPatient` が先の患者の ID と番号だけで基本情報の項目を含まない。別の職員が同じ `requestId` を送ると `registeredPatient` が `null`**。
- REQ-203：番号で1件だけ／番号の検査用の数字の誤りは 400／カナの先頭と生年月日で探せる／`nameKanaExact` は読みの鍵の完全一致だけを返す（「カクウタロウ」で「カクウタロウスケ」が出ない）／`nameKanaPrefix` と同時は 400／ひらがなは 400／結果のすべての行に番号・氏名・カナ・生年月日・年齢・性別がある／同じ読みの印／50件を超えると `truncated`／検索が `patient.searched` を残し、監査ログとアプリのログに条件が入らない（ログを取り込んで、架空の氏名・カナ・電話番号の文字列が現れないこと）。
- REQ-208：連絡先だけは理由なしで直せる／識別情報は理由が空なら 400（DB の CHECK も、アプリを通さない INSERT で確かめる）／前の版が残り、書き換わらない／`include=versions` で変わった項目が分かり、版1に `duplicateCheck` と見せた候補の番号がある／同時の訂正で後の要求が 409 で、本文に今の版の `recordedBy` があり基本情報の項目がない／同じ本文の送り直しは 200 で版が増えない／識別情報の訂正が確かめ待ちに出て、確かめ終わると消える／件数の口が一覧と同じ数を返し、監査ログを増やさない／連絡先だけの訂正は確かめ待ちに出ない／二重の確かめ終わりで行が増えない／訂正後に同じ読みと生年月日の別の患者がいると `sameKanaAndBirthDatePatientCount` が1以上。
- **NFR-027 の3（別の患者を指した訂正）**：版の番号が同じ（どちらも版1）二人の患者A・Bを用意し、Aの今の版の `versionId` を `expectedVersionId` に入れた訂正をBのパスに送ると 404 で、Bの版が増えず、Aの版も増えない（臨床安全のレビューの必須1）。Aの識別情報の訂正の版の `versionId` を指す確かめ終わりをBのパスに送ると 404 で、Aの確かめ待ちが残る。Aの印をBのパスで外すと 404（既存の事例）。
- **閲覧の記録を通らない読み出しがない**（セキュリティ・コードのレビューの必須1）：理由を選ばせる設定の医療機関で、受付のない患者に対して、5節のすべてのエンドポイント（成功・400・404・409 の各応答）を `accessReason` なしで呼び、応答の本文に、その患者の架空の氏名・カナ・住所・電話番号・理由の文字列が一つも現れないこと（5.4 は 403 `access-reason-required`）。5節の共通の決まりの表に挙げた一覧の口（検索など）は、住所・電話番号・理由が現れないことを確かめる。訂正に存在しない `expectedVersionId` を送っても 404 で、何も返らない。
- **偽造リクエスト対策**：対策のトークンなしの `POST /api/patients/search` と `POST /api/patients` が拒まれる（セキュリティの推奨5）。
- 閲覧の記録の数：`include=versions,identityLinkHistory` つきの詳細を1回呼ぶと、`patient.viewed_without_appointment` が1件だけ増える。
- REQ-209：印が相互に見える（どちらの詳細にも出る）／理由が空なら付けられない／付けても両方の患者と版の行が変わらない／外すには理由が要り、外した後も `identityLinkHistory` に出る／外した記録の二人が印の二人と同じ（違う二人の INSERT は外部キーで失敗する）／別の医療機関の患者を相手にすると、存在しないIDと同じ 400／自分自身には付けられない／付ける・外すが患者ごとに監査ログに残る／二度付けは 409 で相手の氏名・理由を返さない／外した後に付け直せる／パスの患者に関わらない印を外そうとすると 404。
- 監査の患者IDの取り違え：各書き込みの監査の患者IDが、書いた行の患者と一致する。印では二人それぞれに1件ずつ。

### 9.3 DB の試験

- 目録の試験（`tenant-isolation.md` 7.2節）が新しい表で通る。`patients.damm_is_valid` が `SECURITY DEFINER` でない。
- 権限の一覧（`DatabasePrivilegeManifest`）に 4節の表を足し、完全一致の試験が通る。性格の表（`DatabasePrivilegeRules`）に「確定版・保存期間あり」の6表を足す（関門のファイル）。
- `zero_app` で、追記だけの表の UPDATE・DELETE が権限の誤りになる。
- NFR-014 の1：`patients` のすべての表（連番の表を除く）が、患者を指す非NULLの列を持ち、その列を含む同じスキーマの中の複合の外部キーをたどると `patients.patient (tenant_id, id)` に届く（カタログを読む試験。`patient`・`demographics_version`・`registration_dismissed_candidate`・`identity_link` は直接、`correction_review_acknowledgement` は `demographics_version` を経て、`identity_link_removal` は `identity_link` を経て届く）。連番の表を除く理由を試験のコードに書く。
- `uuid` の並び：アプリの並べる関数で小さい方を `patient_low` にした組が CHECK を通り、逆に並べた組は CHECK に当たる。組には、先頭のバイトの上位ビットが立つもの（`8…`〜`f…` と `0…`〜`7…` の組）と、先頭の8桁が同じで後ろの桁だけが違うものを含める。
- 識別情報の訂正の版以外に確かめ終わりを INSERT すると外部キーで失敗する。

### 9.4 分離の試験（`tenant-isolation.md` 7.4節）

`tests/Zero.Api.Tests/TenantIsolation/PatientsCases.cs` に、5節のすべてのエンドポイントの事例を置く。医療機関Bの架空の患者（目印のカナ「カクウビーイチロウ」）と、Bの患者どうしの印・訂正を作る。検索は、Bの患者のカナ・生年月日・番号・電話番号で探しても0件で、目印が本文に出ない。登録の候補にBの患者が出ない（AとBに同じカナと生年月日の患者を置いて確かめる）。印の相手にBの患者を指すと、存在しないIDと同じ 400。

### 9.5 実装の後に動かして確かめること（PR の「確かめたこと」に書く）

- `scripts/dev-app.sh` で起動したアプリに、架空の医事職員・医師・管理栄養士・管理者でログインし、`curl` で次をなぞる：登録 → 同じ読みと生年月日でもう一度登録して 409 → 別人として登録 → 番号で検索 → 番号の1桁を変えて 400 → カナの先頭で検索 → 詳細 → 連絡先の訂正 → 識別情報の訂正（理由なしで 400、ありで 201）→ 確かめ待ちの件数と一覧 → 確かめ終わり → 印を付ける → 両方の詳細に印 → 外す → `include=identityLinkHistory` で履歴。管理栄養士の登録が 403、管理者の検索が 403。患者Aの `versionId` を患者Bのパスに送った訂正が 404。理由を選ばせる設定にして、詳細が 403 `access-reason-required`、訂正の 409 に住所・電話番号が出ないこと。
- 同じ要求を2回送る（登録の `requestId`、訂正、印）と、二重にならない。
- 架空の患者を2万人（#91 の道具ができていなければ試験の補助で）入れたDBで、カナ2文字の検索と生年月日の検索が、手元で 200ms 以内に返る（目安。超えたら索引と照会の形を見直す）。
- アプリのログ（起動から上の手順の終わりまで）に、使った架空の氏名・カナ・電話番号・番号の文字列が現れない。
- コンテナ（`scripts/verify.sh --full`）で `Asia/Tokyo` が引けて起動する。

## 10. 未決事項

- **医療機関の地域の時刻**：「今日」（未来の生年月日、年齢）は M2 では `Asia/Tokyo` に固定する。医療機関の設定（ADR-0014）で持つかは、日本の外の医療機関を考えるときに決める。
- **古い氏名・カナでの検索**：今の版だけを探す。旧姓で探したい場面があるかは観察（Q-05）で確かめ、要れば検索に「前の版も含める」を足す。重複の候補も今の版だけで比べる。
- **重複の候補の条件**：読みの鍵と生年月日の完全一致だけ（REQ-202 の【推測】、Q-05）。生年月日の1日違いや、カナの小さい字（ァとア）の違いを近いとみなすかは、観察の後で決める。臨床安全のレビューが、この順序でよいかをオーナーに確かめたいとしている（PM が判断待ちに積むかを決める）。
- **性別の `other`・`unknown`**：レセコンへの送り方は会計連携（M3）で決める。検査の基準値の男女の別と、性別を使う計算（腎機能の推算など）での扱いは医学的な判断が要るので、M3 の検査結果・計算の設計の前に方針を決める（臨床安全のレビューの「オーナーへの確認事項」。登録でこの値を選べることは変えない）。
- **一覧の口の監査に、どの患者が出たかが残らない（残りの危険）**：検索・登録の候補・確かめ待ちの一覧・有効な印の一覧は `patient.searched` だけを残し、患者IDも件数も残さない。患者番号は連番なので、番号を1つずつ変えた検索で全員の識別情報（氏名・カナ・生年月日・性別。住所・電話番号は除く）を読めても、記録は「検索した」が並ぶだけで、`bulk_view` の抽出にかからない（セキュリティの推奨1）。REQ-704 の2が禁じるのは条件の中身で、件数は禁じていない。直すには監査の記録に件数の欄を足す（Audit の変更）か、`patient.searched` の回数を抽出の条件にする必要があり、どちらも Audit モジュールと `audit-integrity-chain.md` 12.6節の変更になる。#87 では扱わず、**M2 の終わりまでに別のチケット**（監査の抽出に「短い時間の検索の回数」を足し、`patient.searched` に結果の件数を残す）として PM に起こしてもらう。それまでは、操作の権限（`patient.basic.read`）を持つ職員に限られることと、一覧の口が住所・電話番号を返さないことで抑える。
- **登録と、別の患者の識別情報の訂正が同時に起きたとき**：訂正は連番のロックを取らないので、訂正でカナ・生年月日が登録中の患者と同じになっても、登録のロックの下の確かめをすり抜けうる（コードの推奨2）。起きても二人が同じ読みと生年月日で残るだけで（記録は消えない、`hasSameKana` が出る）、訂正の応答の `sameKanaAndBirthDatePatientCount` も、その時点で登録がコミット前なら 0 になる。窓口で同じ人の登録と訂正が秒の単位で重なる場面は少ないので、#87 では扱わない。観察（Q-05）で二重登録が見つかる頻度を見て、要れば訂正も連番の行のロックを取る形にする。
- **既存のカルテからの移行**：前の番号を引き継ぐ必要が出たら、ADR-0022 の見直す条件に当たる（番号の形を医療機関の設定にするか、別に「旧番号」を持つか）。
- **電話番号の数**：1つだけ。自宅と携帯の両方が要るかは観察で決める。
- **REQ-701 の表に足す行**（5節の `patient.basic.read`）：要求の文書の変更として、#87 の実装の PR で analyst のレビューを受ける。
- **患者の書き出し**（NFR-014 の3）：M4。

## 11. 実装の進め方（#87 の担当へ）

- 依存：#82（Kernel・分離）、#85（認可）、#86（監査）は取り込み済み。
- 1つのPRが大きくなるなら、次の順に分けてよい（同じモジュールなので並行しない）：(1) 表・番号・登録・検索・詳細（REQ-201〜203）、(2) 訂正・確かめ待ち（REQ-208）、(3) 印（REQ-209）。分けるときも、各PRで分離の事例と権限の一覧を足す。
- 関門のファイル（`DatabasePrivilegeRules`）を変えるので、`gate-change-approved` と独立レビューが要る。その変更は実装のPRに含める（`docs/process/lessons.md` の #140・#151）。
- 受入テスト（qa）を先に書く場合は、9.2節の名前と 5節の API の形を使う。

## 12. 画面と操作の流れ

画面と操作の流れは `docs/specs/patients-ui.md`（画面設計担当が書く。PR #214）にある。（API の形は 5節、誤りの文は 5.2節、問題の種類は 5.9節を使う。#214 と食い違うときは、API とデータの形はこの設計メモを正とする。）

画面設計（PR #214）の整合確認で、この設計メモの側で受けたもの（ux-designer への申し送り）：

| 整合確認 | この設計メモでの扱い | 節 |
| --- | --- | --- |
| 1 ひらがな | サーバーは直さない。画面が送る前にカタカナに直す | 5.3 |
| 2 403 の見分け | `type` で見分ける | 5.9 |
| 3 閲覧が3回 | 詳細の `include` で1回に。版の一覧・印の履歴の別の口はなくした | 5.4・5.6・5.8 |
| 4 郵便番号・5 性別「不明」 | API はそのまま（列を外さない、`unknown` を残す）。画面が足す | 4.3 |
| 6 送る中身 | 開いたときの値で全項目を送る。版は `expectedVersionId`（版の行の ID）で送る | 5.5 |
| 7 同じ読みの人数 | 人数は返さない（`hasSameKana` のまま） | 5.3 |
| 8 候補の行 | `hasActiveIdentityLink` を足した。住所・電話番号は足さない（候補を開いて見る）。50件の上限と `truncated` | 5.1 |
| 9 早めの知らせ | 検索に `nameKanaExact` を足した | 3.3・5.3 |
| 10 同時の変更 | 409 と詳細に、今の版の `recordedAt`・`recordedBy` を足した。409 は基本情報を返さない | 5.4・5.5 |
| 11 別人として登録の履歴 | 版1に `duplicateCheck` と見せた候補の番号を足した | 5.6 |
| 12 印の相手 | 検索（`patientNumber`）で `patientId` を得る | 5.3・5.8 |
| 13 印の一覧 | 有効な印だけ。理由は返さない。`total` を足した | 5.8 |
| 14 確かめ待ちの件数 | 件数の口を足した（監査を積まない） | 5.7 |
| 17 入力の誤り | 識別子は足さない。サーバーの `errors` の文をそのまま出す | 5.2 |
| 18 送り直し | 結果が分からないときは同じ要求を送り直してよい。`request-id-reused` は新しい識別子で送り直させず、本文の `registeredPatient` の患者を開かせる（#215 の依頼。`patients-ui.md` 4.4節） | 5.1・5.9 |
| 21 確かめ終わりの先着 | 応答の `acknowledgedBy` で出し分ける | 5.7 |

あわせて、レビューを受けて画面に関わる形が変わった：登録・訂正・印の成功と 409 は基本情報の項目を返さない（画面は 5.4 で開き直す）。訂正の結果に `sameKanaAndBirthDatePatientCount` がある（#214 の整合確認20 の「訂正後の同じ人の知らせ」は、訂正の後にこの数で出せる）。
