# 医療機関単位の書き出しと、空の DB への取り込みの小さな実演

- チケット：#274（リスクA、データの移行・復元）
- 関連する要求：Notion 01 の成功の判断基準（全量移行・復元と別環境での運用の実演）、Notion 03 の受入条件（新規開業と承継の移行を別々に検証する）、REQ-703・NFR-015（医療機関ごとの分離）、NFR-016（監査）、NFR-017（改ざんの検出）
- 関連する ADR：ADR-0002、ADR-0003（業務データモデルが正本。標準で表せないものも独自の公開形式で全量を書き出す）、ADR-0004、ADR-0012（監査とハッシュ値の連鎖）、ADR-0013（DB の利用者）、ADR-0015（行単位のセキュリティ）、ADR-0016（モジュールをまたぐ実在の確認）、ADR-0022（患者の識別子と版）、ADR-0023（受付・記録のモジュール）、ADR-0024（記録の確定した版）、ADR-0027（この設計メモの判断。新規）
- 関連する調査：`docs/research/e1-fhir-jpcore-roundtrip.md` 6節の1・2
- 関わるチケット：#307（FHIR の変換。境界をそろえる）、#273（継続管理の通し。11節）、#272（代表症例）

用語：

- **書き出し（エクスポート）**：1つの医療機関のデータを、ZERO の外へ持ち出せるファイルの集まりにすること。
- **取り込み（インポート）**：書き出したファイルの集まりを、別の DB に入れること。
- **形（フォーマット）**：書き出したファイルの中身の決まり。版の番号を付ける。
- **項目の種類**：形の中のデータの種類（例：`patients.demographics_version`）。1つの種類が1つのファイルになる。
- **作り直す**：書き出さず、取り込み先で、書き出した他のデータから決まった規則で計算して作ること。

## 1. 目的と利用場面

### 1.1 目的

M2.5 で作った患者・受付・記録のデータを、欠けなく持ち出し、空の DB に戻せることを、今のうちに一度確かめる。作るほど、持ち出せない形が後から見つかったときの直しが大きくなるため（#274 の目的）。

この実演で約束するのは次の3つで、どれも M4 の全量書き出しにそのまま引き継ぐ。

1. 書き出しの形（版の番号つき）。独自の公開形式を正本にし、FHIR への変換は別に境界で行う（ADR-0003、E1 6節の1・2）。
2. データの種類ごとに、書き出す・書き出さない・作り直すの区別（4節）。
3. 元と取り込み先を比べる項目と、医療機関の分離の確かめ方（7節・8節）。

### 1.2 利用場面（この実演の範囲）

| 場面 | 誰が | この実演で |
| --- | --- | --- |
| 復元の演習：同じ版の ZERO を新しい環境に立て、書き出したものを戻す | 運用する人（開発の段階では担当と CI） | 作る（主な場面） |
| 別の環境への引っ越し（同じ版の ZERO） | 運用する人 | 同じ仕組みで足りる。手順書は M4 |
| 承継の移行（他の製品から来たデータ） | 運用する人 | 作らない。M4 で別の検証にする（ROADMAP の M4） |
| 新規開業の初期設定（空から始める） | 運用する人 | 作らない。M4 で別の検証にする（ROADMAP の M4） |
| 患者に渡す・他の医療機関に送る | 職員 | 作らない（FHIR の変換。#307） |

書き出しと取り込みは、運用者の手順（起動の引数）として作り、HTTP の API と画面は作らない（`src/Zero.Api/OperatorCommands.cs` の `--create-tenant` などと同じ形）。全患者の情報を一度に持ち出す操作を、職員の権限の一覧（REQ-701）に足すかどうかは、画面を作る M4 で決める。

## 2. 比べた案と選んだもの

### 2.1 書き出しの形

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 独自の公開形式：目録（`manifest.json`）と、項目の種類ごとに1ファイルの NDJSON（1行に1つの JSON） | 項目の種類ごとに読める・数えられる・検証できる。行の順を決めれば同じデータから同じバイト列が出るので、書き出し直しての比較に使える。件数が増えても1行ずつ読める（M4 で量が増えたとき） |
| B | 1つの大きな JSON | 全部を一度に読まないと検証できない。量が増えると扱えない |
| C | DB のダンプ（`pg_dump`） | 表と列の内部の形がそのまま約束になり、モジュールの中身を変えるたびに形が変わる。行単位のセキュリティの下で1つの医療機関だけを切り出す仕組みがない。公開形式にならない（ADR-0004 の「データ形式の公開」） |
| D | FHIR（Bulk Data の NDJSON）を正本にする | E1 で、ZERO の中だけの項目（登録の要求ID、重複の確かめの結果など）と SOAP の欄の区別・確定日時に、標準の載せ先がないことが分かった。独自の拡張だらけになり、受け手の役にも立たない（E1 6節の2）。FHIR は #307 で境界の変換として別に作る |

### 2.2 識別子と医療機関ID

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 内部のID（`PatientId` など）と医療機関IDを、書き出しでも取り込みでもそのまま保つ | 参照（受付→患者、記録→受付）を付け替えずに済み、付け替えの誤りで別の患者に結び付く危険がない。外で ZERO のIDを持っている相手（#273 の診療支援層など）の参照も、移った後に有効なまま。UUID なので別の医療機関とぶつかることは実際上なく、ぶつかったら取り込みを拒む |
| B | 取り込みで新しいIDを振り、対応表で付け替える | 承継の移行（他の製品から来る）では要るが、それは M4 の別の検証。付け替えは患者の取り違えの経路を新しく作る |

医療機関の項目は、各行に持たせない。目録に1つだけ書き、どの項目もその医療機関のものとして取り込む（形の上で、2つの医療機関のデータを1つの書き出しに入れられない。8節）。

### 2.3 監査ログの扱い

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 書き出す（ハッシュ値ごとそのまま、記録庫として）。取り込み先の稼働中の連鎖には入れない。取り込み先は新しい連鎖を始め、最初の記録に取り込みを残す | 書き出した記録庫は、連鎖の検証の部品でそのまま検証できる。稼働中の連鎖に「計算済みのハッシュ値を持つ記録を書く口」を作らずに済む（作ると、資格情報を奪った者が過去の記録を偽る経路になる。ADR-0012 の決定4） |
| B | 取り込み先の監査の表に、番号とハッシュ値ごとそのまま入れ、続きから連鎖を伸ばす | 取り込み先で過去の記録も検索できるが、上の「偽る口」が要る。医療機関IDが変わる移行（M4 の承継）では連鎖が壊れる |
| C | 書き出さない | ADR-0003 の「全量を書き出せる」に反する。監査ログの保存の義務を果たせない |

取り込み先で過去の監査ログを検索できるようにするか（別の表に読み取りだけで入れるか）は M4 で決める（12節の1）。

### 2.4 認証のデータ

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 利用者の識別（利用者ID・氏名・職種と、その変更の履歴）だけを書き出す。パスワードのハッシュ値と二要素認証の秘密は書き出さず、取り込み先で作り直す（再発行） | 書き出したファイルは持ち運ぶものなので、秘密を入れると、ファイル1つで全職員の二要素認証が破られ、パスワードのハッシュ値も手元で総当たりされうる。作り直しの手間は、移行が稀であることと見合う |
| B | 秘密も書き出す（ファイルを暗号化する） | 鍵の受け渡しの仕組みが新しく要る。暗号化しても、取り込み先が鍵を持つ限り露出は同じ |

### 2.5 書き出しと取り込みの置き場所

| 案 | 内容 | 評価 |
| --- | --- | --- |
| A（採用） | 各モジュールが自分の項目の種類の書き出しと取り込みを受け持つ（公開の口）。順番に呼ぶまとめ役は `Zero.Api` の運用者の手順に置く | ADR-0002（他のモジュールの表を読み書きしない）を崩さない。取り込みの検証は、通常の書き込みと同じ型と DB の制約を使える |
| B | 新しいモジュール（例：Portability）が全部の表を読む | 他のモジュールの表を直接読むことになる（ADR-0002 違反） |
| C | SQL で全スキーマを読む外の道具 | 同上。行単位のセキュリティを越える利用者が要る |

## 3. モジュールと責任

| 部品 | 受け持つこと |
| --- | --- |
| `Zero.Kernel` | 書き出し・取り込みの口の型（`ITenantPortableSection` など。表を持たない）、NDJSON の読み書きの共通部品（3.2節の決まり）、読み取りだけの一貫した時点で読む作業の単位（6.1節） |
| `Zero.Modules.Tenancy` | 目録の医療機関の情報。取り込み先での医療機関の作成（運用者の操作。`docs/specs/m2-modules.md` 4節の例外の1つ目「医療機関の作成」の中に入る） |
| `Zero.Modules.Access` | 項目の種類 `access.*`（利用者の識別、職員、職種の変更の履歴）。認証の情報の作り直し（再発行を待つ状態で作る） |
| `Zero.Modules.Patients` | `patients.*` |
| `Zero.Modules.Reception` | `reception.*`。受付のいまの状態と、同じ患者・同じ日のロックの行を作り直す |
| `Zero.Modules.Records` | `records.*` |
| `Zero.Modules.Audit` | `audit.*`（記録庫）。書き出しと取り込みの操作そのものの監査の記録 |
| `Zero.Api`（運用者の手順） | `--export-tenant`・`--import-tenant` の受け付け、目録とファイルの検証、モジュールを依存の順に呼ぶこと、一時フォルダからの入れ替え |

口（名前と引数は実装で決めてよい）：

```csharp
// Kernel。医療機関は ITenantContext から決まり、引数に取らない（m2-modules.md 4節）。
public interface ITenantPortableSection
{
    string Section { get; }                      // 例："patients"
    IReadOnlyList<PortableItemType> ItemTypes { get; } // 項目の種類と、行の並べ方の鍵
    Task ExportAsync(IPortableWriter writer, CancellationToken ct);
    Task ImportAsync(IPortableReader reader, CancellationToken ct);
}
```

- 呼ぶ順は ADR-0023 の依存の向きに従う：Tenancy → Access → Patients → Reception → Records。Audit の記録庫は最後に検証だけ行う（6.2節）。
- モジュールをまたぐ参照（受付の `patientId`、記録の `encounterId`、各行の作成者の `StaffId`）は、取り込むモジュールが、持ち主のモジュールの公開メソッドで実在を確かめる（ADR-0016）。取り込みは1つのトランザクションで依存の順に入れるので、先に入れた項目はその中で見える。行単位のセキュリティにより、見えるのは取り込み中の医療機関の行だけになる（8節の5）。件数が多いと1件ずつの確かめは遅いので、まとめて確かめる公開メソッド（例：`IPatientDirectory.ExistAllAsync`）を足してよい。
- BillingLink は v1 の範囲外（4節）。

### 3.1 運用者の手順

```
Zero.Api --export-tenant <医療機関コード> <書き出し先のフォルダ>
Zero.Api --import-tenant <書き出したフォルダ>
```

- 接続：読み書きは実行用の利用者（`zero_app`）で、作業の単位を通して行う。追記だけの表には INSERT しかできないので、取り込みが誤って既存の行を書き換えることがない（ADR-0013・0024）。医療機関の作成と有効化だけは、今の `--create-tenant` と同じく移行用の利用者で行う。
- 医療機関の決め方：書き出しは、医療機関コードから有効な医療機関を引き、`ITenantContext` に1回だけ設定する（ログインの入口と同じ「未設定から設定済みへ1回だけ」。`docs/specs/tenant-isolation.md` 3.1節）。取り込みは、目録の医療機関IDで設定する。
- 書き出し先のフォルダは、空か存在しないものに限る。フォルダは所有者だけが読み書きできる権限（0700、ファイルは 0600）で作る。書き出したものは全患者の情報を含む（暗号化は M4。12節の4）。
- 出力するのは、項目の種類ごとの件数と、書き出しID・ファイルのハッシュ値だけ。患者の情報を標準出力・ログに出さない。取り込みの失敗の理由は「どのファイルの何行目の、どの項目が、どの規則に反したか」までにし、値を出さない。

### 3.2 決まった書き方（共通部品）

- 文字コードは UTF-8（BOM なし）、改行は LF、1行に1つの JSON オブジェクト。
- 項目名は小文字で始まる camelCase。どの項目も必ず書き、値がないときは `null` と書く（省略を「書き忘れ」と区別するため）。
- 日本語などは `\uXXXX` に置き換えずにそのまま書く（制御文字と `"` `\` は JSON の決まりどおりに逃がす）。目で見て確かめられ、生の本文での漏れの検査が正しく効く（`docs/process/lessons.md` の #218 の(1)）。
- 日時は UTC の RFC 3339 で、秒の小数は6桁（PostgreSQL の精度。例：`2026-12-05T01:02:03.456789Z`）。日付は `YYYY-MM-DD`。UUID は小文字のハイフンつき。ハッシュ値は小文字の16進。
- 文字列は保存されている値のまま書き、形をそろえない（氏名の全角空白、7桁の郵便番号のまま。形をそろえるのは FHIR の境界だけ。E1 6節の6、#307）。
- 行の順は、項目の種類ごとに決めた鍵（5節の表の「並べ方」）の昇順。同じデータからは同じバイト列が出る。

## 4. データの種類ごとの扱い

#274 の受入条件の5つの種類ごとの決定と、今ある表ごとの割り当て。v1 の範囲は「患者・受付・記録と、それが参照する職員・診療科」とする。

### 4.1 種類ごとの決定

| 種類 | 扱い | 理由 |
| --- | --- | --- |
| 診療のデータ（患者・受付・記録） | 書き出す。確定前の下書きも書き出す | 欠ければ記録の欠けになる。下書きは確定前でも医師が書いた内容で、移行で消えれば書き直しになる |
| 業務の履歴（基本情報の版、受付の状態の移り変わり、記録の確定した版、職種の変更、同一人物の疑いの印と外した記録） | 書き出す。履歴から計算できる「いまの状態」の行は作り直す | 履歴が正本で、いまの状態は履歴から決まる。いまの状態を両方書き出すと、食い違ったときにどちらが正しいか決められない |
| 監査ログ | 書き出す（記録庫として、ハッシュ値ごとそのまま）。取り込み先の稼働中の連鎖には入れず、記録庫として検証する。取り込み先は新しい連鎖を始め、最初の記録に取り込みを残す | 2.3節。ハッシュ値の計算には医療機関IDと番号が入っているので、そのまま残せば元の連鎖として検証できる |
| 認証のデータ（パスワードのハッシュ値、二要素認証の秘密、一時パスワード、失敗の数とロックの状態） | 書き出さない。取り込み先で作り直す（取り込んだ利用者は、再発行を待つ状態で作る。ログインはできない） | 2.4節 |
| 一時的な状態（セッション、パスワードの再設定の記録、ログインの接続元の状態、同じ患者・同じ日のロックの行） | 書き出さない。ロックの行は作り直す | 移った先で意味がない（セッションは移った時点で切れるべき）。ロックの行は受付の作成の正しさに要るので、受付から数え直す |

### 4.2 表ごとの割り当て（v1）

「書き出す」の表は、すべての列を書き出す。ただし「書き出さない列」に挙げた列を除く。医療機関ID（`tenant_id`）は各行に書かず目録に1つだけ書く（2.2節）。

| スキーマ.表 | 扱い | 項目の種類・作り直しの規則・書き出さない理由 |
| --- | --- | --- |
| `tenancy.tenant` | 書き出す（目録） | 目録の `tenant`（ID、コード、表示名、作った日時）。状態は書かない（取り込み先では、取り込みが終わってから有効にする） |
| `access.user_account` | 一部を書き出す | `access.user`：ID、利用者ID（ログインに使う名前）、氏名、作った日時。書き出さない列：`password_hash`、`must_change_password`、`temporary_until`、`temporary_issued_by`、`second_factor_secret`・`second_factor_enrolled_by`・`second_factor_last_step`、`unfamiliar_failure_count`・`unfamiliar_window_started_at`・`unfamiliar_locked_until`（認証のデータ）。取り込みでは、再発行を待つ状態（6.2節）の値で作り直す |
| `access.staff` | 書き出す | `access.staff` |
| `access.staff_role_change` | 書き出す | `access.staff_role_change` |
| `access.session`、`access.password_reset`、`access.login_source_state`、`access.login_source_cleanup` | 書き出さない | 一時的な状態・認証のデータ |
| `access.auth_event`、`access.authorization_denial` | v1 の範囲外 | 認証と認可の出来事の履歴。監査の記録庫と同じ扱いにするかを M4 で決める（12節の1） |
| `access.auth_setting`、`access.permission_setting`、`access.permission_setting_change`、`audit.setting_change` | v1 の範囲外 | 医療機関の設定。設定の書き出しは、設定の画面を含めて M4 で範囲に足す。v1 の取り込み先は既定の設定で動く |
| `patients.patient` | 書き出す | `patients.patient` |
| `patients.patient_number_counter` | 書き出す | `patients.patient_number_counter`（1行）。患者番号の最大値から計算できるが、将来、破棄の手順（ADR-0013）で患者が消えると最大値が下がり、同じ患者番号を別の患者に振り直す危険があるので、作り直さず書き出す。取り込みでは「書き出した値」と「取り込んだ患者番号の最大の本体」の大きいほうにする |
| `patients.demographics_version` | 書き出す。`name_kana_key` だけ作り直す | `name_kana_key` は `name_kana` から決まる検索用の鍵。取り込み先の規則で作り直す |
| `patients.registration_dismissed_candidate` | 書き出す | E1 の「別人として登録のときに見せた候補」 |
| `patients.correction_review_acknowledgement` | 書き出す。`change_kind` は書かない | `change_kind` は常に `identity_correction`（CHECK）で、取り込みで入れる |
| `patients.identity_link` | 書き出す | |
| `patients.identity_link_removal` | 書き出す。`patient_low`・`patient_high` は書かない | 外した印（`link_id`）から決まる。取り込みで印から入れ、複合の外部キーで一致を DB が確かめる |
| `reception.department` | 書き出す | 受付が参照する |
| `reception.encounter` | 書き出す | |
| `reception.encounter_status_change` | 書き出す | `source_id` のうち会計連携（`cause = 'billing_submitted'`）を指すものは、範囲外の参照として値のまま保つ（目録の `externalReferences`） |
| `reception.encounter_state` | 作り直す | 受付ごとに、遷移の番号が最大の行から：`status` ＝ その `to_status`、`last_sequence` ＝ その `sequence`、`updated_at` ＝ その `changed_at` |
| `reception.patient_day` | 作り直す | `encounter_count` ＝ 同じ患者・同じ受診日の受付の件数（取り消した受付も含む。今の書き込みが作成のたびに1足すのと同じ数え方） |
| `records.clinical_record` | 書き出す | |
| `records.record_draft` | 書き出す | 確定した後の下書きの行も書き出す（`finalized_version_id` で確定した版を指す） |
| `records.record_version` | 書き出す | |
| `audit.audit_entry`、`audit.chain_checkpoint` | 書き出す（記録庫） | `audit.audit_entry`・`audit.chain_checkpoint`。取り込み先の表には入れない（4.1節） |
| `billing_link.*` | v1 の範囲外 | 会計連携の台帳。#274 の範囲（患者・受付・記録）の外。M3 の区切りで最初に足す（9節） |
| `platform.instance` | 書き出さない | システム全体の情報で、医療機関のデータではない |

「作り直す」と決めた列・表も、7節の比較で元の値と一致することを確かめる。一致しないなら規則の誤りである。

## 5. 書き出しの形 v1

この節を形の版1の定義とする。形を変えるときは版を上げ、この節に版2の節を足す（5.4節）。リポジトリを公開するとき（#77）に、この節を独立した文書へ移す。

### 5.1 フォルダの中身

```
<書き出し先>/
  manifest.json
  access/user.ndjson
  access/staff.ndjson
  access/staff_role_change.ndjson
  patients/patient.ndjson
  patients/patient_number_counter.ndjson
  patients/demographics_version.ndjson
  patients/registration_dismissed_candidate.ndjson
  patients/correction_review_acknowledgement.ndjson
  patients/identity_link.ndjson
  patients/identity_link_removal.ndjson
  reception/department.ndjson
  reception/encounter.ndjson
  reception/encounter_status_change.ndjson
  records/clinical_record.ndjson
  records/record_draft.ndjson
  records/record_version.ndjson
  audit/audit_entry.ndjson
  audit/chain_checkpoint.ndjson
```

件数が0の種類も、空のファイルを置く（ない＝書き忘れ、と区別する）。

### 5.2 目録（`manifest.json`）

```json
{
  "format": "zero.tenant-export",
  "formatVersion": 1,
  "exportId": "0b6f…",
  "createdAt": "2026-12-05T01:02:03.456789Z",
  "producer": {
    "application": "ZERO",
    "version": "<アプリの版>",
    "migrations": { "patients": "<最後の移行の名前>", "reception": "…", "records": "…", "access": "…", "audit": "…", "tenancy": "…" }
  },
  "tenant": { "id": "…", "code": "…", "displayName": "…", "createdAt": "…" },
  "scope": {
    "included": ["access", "patients", "reception", "records", "audit"],
    "excluded": [
      { "area": "billing_link", "reason": "v1 の範囲外" },
      { "area": "settings", "reason": "v1 の範囲外" },
      { "area": "auth_history", "reason": "v1 の範囲外" }
    ],
    "notExported": ["credentials", "sessions", "transient_state"]
  },
  "externalReferences": [
    { "itemType": "reception.encounter_status_change", "field": "sourceId", "when": "cause = billing_submitted", "target": "billing_link.submission" }
  ],
  "auditArchive": {
    "chains": [ { "chainKind": "audit", "lastSeq": 123, "lastHash": "…" }, { "chainKind": "auth", "lastSeq": 45, "lastHash": "…" } ]
  },
  "files": [
    { "path": "patients/patient.ndjson", "itemType": "patients.patient", "count": 12, "sha256": "…" }
  ]
}
```

- `format` と `formatVersion` で形を決める。`producer` は記録のためで、取り込みの可否の判断には使わない（判断は `formatVersion` だけ）。
- `files` の `sha256` は、ファイルのバイト列の SHA-256。取り込みは、書き込む前に全ファイルの件数とハッシュ値を確かめる。これは運ぶ途中の壊れを見つけるためで、改ざんを防ぐ署名ではない（12節の4）。
- `tenant` は1つだけ。2つ以上の医療機関を書く場所がない。

### 5.3 項目の種類

列の値の意味と制約は、各モジュールの設計メモと DB の制約のとおり（`docs/specs/patients.md` 4節、`docs/specs/visit-flow.md` 5節）。符号（`changeKind`、`status`、`cause` など）は DB の CHECK の値そのものを書く。

| 項目の種類 | 項目（JSON の名前） | 並べ方 |
| --- | --- | --- |
| `access.user` | `id`, `loginId`, `displayName`, `createdAt` | `id` |
| `access.staff` | `id`, `userId`, `roles`（文字列の配列。保存の順のまま）, `createdAt` | `id` |
| `access.staff_role_change` | `id`, `staffId`, `changedBy`（利用者ID）, `changedAt`, `rolesBefore`, `rolesAfter`, `reason` | `id` |
| `patients.patient` | `id`, `patientNumber`（検査用の数字を含む整数。保存の値のまま）, `registrationRequestId`, `duplicateCheck`, `registeredAt`, `registeredBy` | `id` |
| `patients.patient_number_counter` | `lastBody` | （1行） |
| `patients.demographics_version` | `id`, `patientId`, `version`, `changeKind`, `name`, `nameKana`, `birthDate`, `sex`, `postalCode`, `address`, `phone`, `reason`, `recordedAt`, `recordedBy` | `patientId`, `version` |
| `patients.registration_dismissed_candidate` | `patientId`, `candidatePatientId` | `patientId`, `candidatePatientId` |
| `patients.correction_review_acknowledgement` | `id`, `patientId`, `version`, `acknowledgedAt`, `acknowledgedBy` | `patientId`, `version` |
| `patients.identity_link` | `id`, `patientLow`, `patientHigh`, `generation`, `reason`, `createdAt`, `createdBy` | `id` |
| `patients.identity_link_removal` | `linkId`, `reason`, `removedAt`, `removedBy` | `linkId` |
| `reception.department` | `id`, `code`, `name`, `displayOrder`, `active` | `id` |
| `reception.encounter` | `id`, `patientId`, `serviceDate`, `acceptedAt`, `acceptedBy`, `departmentId`, `attendingPhysician`, `visitKind`, `sameDayReason`, `identityLinkAcknowledged`, `createRequestId` | `id` |
| `reception.encounter_status_change` | `id`, `encounterId`, `sequence`, `fromStatus`, `toStatus`, `cause`, `reason`, `sourceId`, `changedAt`, `changedBy` | `encounterId`, `sequence` |
| `records.clinical_record` | `id`, `patientId`, `recordContext`, `encounterId`, `recordType`, `author`, `createdAt`, `createRequestId` | `id` |
| `records.record_draft` | `recordId`, `versionNumber`, `patientId`, `author`, `subjective`, `objective`, `assessment`, `plan`, `clinicalAt`, `revision`, `lastDraftedAt`, `finalizedVersionId` | `recordId`, `versionNumber` |
| `records.record_version` | `id`, `recordId`, `patientId`, `versionNumber`, `supersedesVersionId`, `correctionReason`, `subjective`, `objective`, `assessment`, `plan`, `clinicalAt`, `lastDraftedAt`, `author`, `finalizedAt`, `finalizedBy`, `patientDemographicsVersion`, `finalizedFromRevision`, `finalizeRequestId` | `recordId`, `versionNumber` |
| `audit.audit_entry` | `chainKind`, `chainSeq`, `entryId`, `occurredAt`, `actorKind`, `actorUserId`, `action`, `outcome`, `patientId`, `targetType`, `targetId`, `purpose`, `accessReason`, `clientAddress`, `correlationId`, `formatVersion`, `prevHash`, `entryHash` | `chainKind`, `chainSeq` |
| `audit.chain_checkpoint` | `chainKind`, `chainSeq`, `entryHash`, `createdAt`, `formatVersion` | `chainKind`, `chainSeq` |

E1 が全量書き出しで受け持つとした項目（E1 6節の2）の置き場所：

| E1 の項目 | 置き場所 |
| --- | --- |
| 登録の要求ID | `patients.patient.registrationRequestId` |
| 重複の確かめの結果 | `patients.patient.duplicateCheck` |
| 「別人として登録」のときに見せた候補 | `patients.registration_dismissed_candidate` |
| 訂正の後の確かめ終わり | `patients.correction_review_acknowledgement` |
| 記録の SOAP の欄の区別 | `records.record_version`・`records.record_draft` の `subjective`・`objective`・`assessment`・`plan`（欄ごとに別の項目） |
| 確定日時 | `records.record_version.finalizedAt` |

M2.5 の後に列が足された表（`encounter.identityLinkAcknowledged` など）も含め、上の表は 2026-12-05 の main の表の列から作った。実装の前に列が増えていたら、版1の定義として足す（実装までは版1は確定しない）。

### 5.4 版の決まり

- `formatVersion` は整数。項目の種類・項目・意味・決まった書き方のどれかを変えたら1つ上げる。足すだけの変更も上げる（古い取り込みが新しい項目を黙って捨てないように）。
- 書き出しは、今の版だけで書く。
- 取り込みは、読める版を明示した一覧で持ち（v1 の時点では `[1]`）、一覧にない版は、何も書かずに拒む。古い版を読むときは、取り込みの中で今の版の形に直してから入れる。古い版の読みは、リリースした版について残し続ける（試作の間は全部）。
- 次のどれかがあれば、何も書かずに拒む：知らない項目、足りない項目、知らない項目の種類のファイル、目録にないファイル、目録にあってないファイル、件数かハッシュ値の不一致。
- マイルストーンの区切りで範囲を足すとき（9節）は、版を上げ、`scope` と5.3節の表を直す。

## 6. 書き出しと取り込みの流れ

### 6.1 書き出し

1. 医療機関コードから有効な医療機関を引き、`ITenantContext` に設定する。
2. 読み取りだけのトランザクションを `REPEATABLE READ` で1つ始め（全部の項目の種類を同じ時点で読むため）、医療機関を設定し、Tenancy → Access → Patients → Reception → Records → Audit の順に書き出しの口を呼ぶ。各モジュールは自分の DbContext で、この作業の単位の接続とトランザクションを使って読む。監査の連鎖のロックは取らない（読むだけ。ADR-0012 の決定3の READ COMMITTED の決まりは書き込みのためのもので、この読みのトランザクションでは書かない）。Kernel の作業の単位に、この「読み取りだけ・一貫した時点」の形を足す。
3. ファイルは、書き出し先と同じ親フォルダの一時フォルダに書き、最後に目録を書く。
4. 別のトランザクションで、監査に「書き出した」（行為 `tenant_export`、行為者の種類 `system`、対象は書き出しID）を残す。監査に残せなかったら、一時フォルダを消して失敗にする（記録のない持ち出しを作らない。ADR-0012 の決定1・2）。
5. 一時フォルダを書き出し先の名前に変える。

書き出した後の監査の記録（4）は、書き出しの中の記録庫には入らない（書き出しの時点より後なので）。

### 6.2 取り込み

1. 目録を読み、`format` と `formatVersion` を確かめる。全ファイルの件数とハッシュ値を確かめる。どれかが合わなければ何も書かずに拒む。
2. 記録庫（`audit.*`）を、連鎖の共通部品の検証で確かめる（番号の連続、前のハッシュ値、各記録のハッシュ値、要約値、目録の `auditArchive` の末尾と一致すること）。異常があれば拒む。記録庫を取り込み先の表には入れない。
3. 取り込み先に、目録の医療機関IDと医療機関コードのどちらかが既にあれば拒む。
4. 移行用の利用者で、医療機関を無効の状態で作る（ID とコードは目録のまま）。
5. `ITenantContext` に目録の医療機関を設定し、作業の単位のトランザクション（READ COMMITTED）を1つ始め、Tenancy の後の順（Access → Patients → Reception → Records）に取り込みの口を呼ぶ。各モジュールは：
   - 各行を、通常の書き込みと同じ専用の型（`PatientId`、`StaffId`、`PatientNumber`（検査用の数字を確かめる）、状態の符号の列挙など）に読んでから入れる。素の文字列のまま DB に渡さない。
   - 書き出した日時・作成者・要求ID を、そのまま入れる（DB の既定値 `now()` に任せない）。
   - モジュールをまたぐ参照を、持ち主のモジュールの公開メソッドで確かめる（3節）。同じモジュールの中の参照は DB の複合の外部キーが確かめる。
   - 作り直す行（4.2節）を作る。
6. 同じトランザクションの最後に、監査に「取り込んだ」（行為 `tenant_import`、行為者の種類 `system`、対象は書き出しID）を書く。取り込み先のこの医療機関の連鎖は、この記録が番号1になる。
7. コミットする。コミットできたら、移行用の利用者で医療機関を有効にする。
8. 標準出力に、項目の種類ごとの件数と、取り込んだ利用者は再発行を待つ状態であること（7節の手順で再発行する）を出す。

取り込んだ利用者の認証の作り直し：取り込んだ利用者は、パスワードと二要素認証がない「再発行を待つ」状態で作り、ログインはできない。どう表すか（列を足すか、照合が必ず失敗する値を入れるか）は実装で決め、ログインが失敗することを試験で確かめる。運用者は `--create-initial-admin` で新しい管理者を作り、管理者が今のパスワードの再設定の流れ（`docs/specs/authentication.md`）で各職員に再発行する。再設定の流れが二要素認証の未登録の利用者を扱えないなら、それは 12節の3として M4 の手順書の前に直す。

## 7. 元と比べる項目

実演の試験は、元の DB で架空のデータを作り、書き出し、空の DB に取り込み、次のすべてで比べる。

### 7.1 比べ方

| 比べ方 | 内容 | 見つけるもの |
| --- | --- | --- |
| (1) 行の比較 | v1 の範囲の表ごとに、元と取り込み先の、その医療機関の全行を主キーの順に読み、全部の列を比べる（試験の補助で、医療機関を設定した接続から読む）。作り直した表・列も元の値と比べる。一部だけを書き出す表（`access.user_account`）は書き出した列だけを比べ、書き出さない列は再発行を待つ状態の値になっていることを確かめる。記録庫として扱う監査の表は (5) で見る | 値・日時・作成者・参照・状態の欠けと変化、作り直しの規則の誤り |
| (2) 目録の網羅 | v1 の範囲の表について、DB のカタログ（`information_schema.columns`）の全部の列が、4.2節の「書き出す（項目の種類のどれか）」「書き出さない列」「作り直す」「目録に書く（`tenant_id`）」のどれかに割り当てられていることを確かめる | 表に列が足されたのに書き出しに入れ忘れたこと（(1) と (3) は、書き出しに入っていない列には気づけないため） |
| (3) 書き出し直し | 取り込み先から同じ医療機関を書き出し、元の書き出しと、目録の `exportId`・`createdAt`・`producer` と記録庫（`audit/*`）を除いてバイト単位で一致することを確かめる | 書き出しと取り込みの往復で変わる値（日時の丸め、文字の正規化、並べ方） |
| (4) 使う形での確かめ | 取り込み先で、取り込んだ医師の利用者を試験の補助で使える状態にしてログインし、患者の基本情報・版の一覧・受付一覧・記録の確定した版を API で読み、元の DB で同じ API を読んだ本文と（トレースIDを除いて）一致することを確かめる | 行は戻っても、アプリから読めない・違って見えること |
| (5) 記録庫 | 書き出した記録庫を連鎖の検証の部品で確かめて異常がないこと。取り込み先の連鎖の番号1が `tenant_import` で、検証で異常がないこと | 記録庫が壊れずに運べること |

### 7.2 比べる項目と、それを確かめる比べ方

#274 の受入条件の「比べる項目」と対応させる。

| 比べる項目 | 確かめる列・行 | 比べ方 |
| --- | --- | --- |
| 値 | 基本情報の全項目、SOAP の4欄、診療科、来院の種類、同じ日の理由、同一人物の疑いの理由、取り消しの理由、訂正の理由 | (1)(3)(4) |
| 版（訂正の履歴） | 基本情報の版（`version`・`changeKind`・`reason`）、記録の版（`versionNumber`・`supersedesVersionId`・`correctionReason`）、下書きの `revision` と `finalizedFromRevision`、受付の状態の遷移の全部の行、職種の変更の履歴、同一人物の疑いの `generation` と外した記録 | (1)(3)。(4) で版の一覧 |
| 作成者・確定者 | `registeredBy`、`recordedBy`、`acceptedBy`、`attendingPhysician`、`changedBy`、`author`、`finalizedBy`、`createdBy`、`removedBy`、`acknowledgedBy` と、それらが指す職員が取り込み先にいること | (1)。参照先の実在は取り込みの時点（6.2節の5）でも確かめる |
| 日時 | `registeredAt`、`recordedAt`、`acceptedAt`、`changedAt`、`createdAt`、`clinicalAt`、`lastDraftedAt`、`finalizedAt` などを、マイクロ秒まで | (1)(3) |
| データどうしの参照 | 受付→患者、受付→診療科、記録→受付・患者、版→記録・前の版、下書き→確定した版、状態の遷移→受付、印→2人の患者、確かめ終わり→基本情報の版、記録の版→確定時点の患者の基本情報の版（`patientDemographicsVersion`）。書き出しの中で参照がすべて閉じていること（範囲外の参照として目録に挙げたものを除く） | (1)。閉じていることは書き出しのファイルを読んで確かめる |
| 確定した状態 | 記録の確定した版の行と、その中身（取り込み先でも `zero_app` に UPDATE・DELETE がないこと、ADR-0024）、受付のいまの状態（作り直した値）、取り消した受付 | (1)(4) |
| 医療機関ごとの分離 | 8節 | 8節 |

### 7.3 元のデータの作り方

- **決まった場面**：v1 の範囲のすべての項目の種類が1件以上あり、DB の CHECK の符号の一覧の値がすべて1回以上出るデータを、通常の API で作る。例：識別情報の訂正と連絡先の訂正と訂正後の確かめ終わり、別人として登録（候補つき）、同一人物の疑いの印と外した記録、受付の5つの状態すべて（取り消しは理由つき）、同じ患者・同じ日の2件目の受付、確定前の下書き、確定した記録、会計連携へ送った受付（`billing_submitted` の遷移）。氏名に全角空白、SOAP の欄に改行と全角文字、20000 字に近い欄を入れる。試験は、符号の一覧の値がすべて出たことを最初に確かめる（出ていなければ場面の作り方の誤りとして落とす）。#272 の代表症例 CASE-01 の場面で足りるものは、その場面を使ってよい。
- **乱数の列**（`docs/process/design-and-verification.md` 3.5節）：医療機関 A と B の職員の操作（登録、連絡先の訂正、識別情報の訂正、受付、取り消し、下書きの保存、確定）を、種を固定した `System.Random` で選んで並べ、A を書き出して取り込み、7.1節の (1)(2)(3) と 8節の 1〜3 が成り立つことを確かめる。種と操作の列（種類と順番。氏名などの値は出さない）を失敗の文に出す。数本で足りる。

## 8. 医療機関の分離の確かめ方

元の DB に医療機関 A と B を作り、どちらにも 7.3節のデータを作る。B のデータは、A と同じ患者番号（医療機関ごとの連番なので同じになる）、似た氏名を持つようにし、B だけに出る目印の文字列（架空のもの）を氏名・住所・SOAP の欄に入れる。

| 確かめること | 方法 |
| --- | --- |
| 1. 書き出しに他の医療機関が混ざらない | A の書き出しの全ファイルの生のバイト列に、B の行の UUID（患者・受付・記録・版・職員・監査の記録）と B の目印の文字列が1つも出ないこと。日本語を `\uXXXX` に置き換えない書き方（3.2節）なので、生のバイト列で確かめる |
| 2. 書き出しの中の参照が閉じている | A の書き出しのすべての参照が、A の書き出しの中の行を指すこと（範囲外の参照を除く） |
| 3. 取り込み先に他の医療機関が出ない | 空の DB に A を取り込んだ後、医療機関は A の1つだけで、v1 の範囲の各表の行数が元の A の行数と同じこと。B の UUID がどの表にもないこと（所有者の接続で、医療機関を B に設定して0行、A に設定して A の行数） |
| 4. 既にある医療機関に漏れない・混ざらない | 医療機関 C のデータが入った DB に A を取り込み、C の全行が取り込みの前後で変わらないこと（7.1節の (1) と同じ比較）。C の職員で A の患者IDを API で開くと、存在しないIDと同じ応答（ADR-0015）。A の職員で C の患者を検索して0件 |
| 5. 細工した書き出しを拒む | 次の書き出しは、何も書かずに拒み、取り込み先の各表の行が増えず、医療機関は無効のまま（または作られない）こと：(a) 受付の `patientId` を C の患者の UUID に書き換えた（参照の実在を、行単位のセキュリティの内側の公開メソッドで確かめるので見つからない）、(b) 行に `tenantId` の項目を足した（知らない項目）、(c) 目録に2つ目の医療機関を足した、(d) ファイルのハッシュ値が合わない、(e) `formatVersion` が 2、(f) 目録の医療機関IDかコードが取り込み先に既にある。(a)(b)(c) は件数とハッシュ値を書き直して、目録の確かめを通した上で試す |
| 6. 書き出しが他の医療機関を指定できない | 書き出し・取り込みの口は医療機関を引数に取らず、`ITenantContext` からだけ決まる。`ITenantPortableSection` の実装のメソッドの引数に `TenantId` がないことを、モジュールの構造の試験（`tests/Zero.Api.Tests/ModuleStructureTests.cs`）に足して確かめる（今は、医療機関IDを引数に取る公開メソッドを見つける検査はない）。A の職員の権限・セッションでは呼べない（HTTP の口がない） |

3.5節の乱数の列の試験は、1〜3 を操作の列の後で確かめる。

主な防御（医療機関の分離）を新しい経路で作るので、実装のPRでは、わざと壊して試験が落ちることを確かめる（3.5節の後半）。壊す例：書き出しの読みの共通フィルタを外し、行単位のセキュリティも外した接続で読む → 1 が落ちる。取り込みの参照の確かめを外す → 5(a) が落ちる。目録の網羅の割り当てから1列を消す → (2) が落ちる。

## 9. 範囲の広げ方

- 新しい関門（完了の定義、CI の必須の検査の追加）にはしない。実演の試験は、今ある試験のプロジェクト（`tests/Zero.Api.Tests`）の中に置き、今の CI の試験として流れる。
- 7.1節の (2) 目録の網羅は、v1 の範囲の表（4.2節で「書き出す」「作り直す」とした表）の列だけを見る。新しい表は、範囲に足すまで見ない。範囲の中の表に列を足したときに落ちるのは、実演の「範囲の中は欠けなく」という主張が崩れたことを示すためで、範囲を広げることを迫るものではない（列を4.2節に割り当てれば通る）。
- マイルストーンの区切りで、そのマイルストーンで増えたデータの種類を範囲に足す（版を上げ、4.2節・5節を直す）。ROADMAP の M3 の行と M4 の行には #271 で書いてある。実装のチケットで、M5 の行（診療支援層の保存先を含めるか。11節）にも同じ書き方があるかを確かめ、なければ足す。
- 次に足す候補：M3 の区切りで会計連携の台帳（`billing_link.*`）と M3 で増える種類（予約、病名、処方、検査など）。M4 で医療機関の設定、認証と認可の出来事の履歴、監査の記録庫の取り込み先での扱い。
- 新規開業の初期設定と承継の移行は、この実演とは別の検証として ROADMAP の M4 に残す（#271 で書いてある。実装のチケットで、実演の結果と合っているかを確かめる）。

## 10. 失敗したときの扱い

| 場面 | 扱い |
| --- | --- |
| 書き出し先のフォルダが空でない | 何もせずに失敗 |
| 書き出しの途中で止まった | 一時フォルダが残るだけで、書き出し先の名前にはならない（6.1節の5）。一時フォルダは次の書き出しの前に消す。監査には残らない（書き出しは終わっていない） |
| 書き出しの監査の記録に失敗 | 一時フォルダを消して失敗（6.1節の4） |
| 取り込みの検証（6.2節の1〜3）で失敗 | 何も書かずに失敗 |
| 取り込みのトランザクションの中で失敗（型の検証、参照の実在、DB の制約） | トランザクションを取り消す。医療機関の行は無効のまま残る（データは0行）。v1 は「空の DB への取り込み」を前提にし、運用者は取り込み先の DB を作り直してやり直す。同じ DB でやり直せるようにするかは M4（12節の2） |
| コミットの結果が分からない（接続が切れた） | 失敗と扱わず「結果が分からない」と出す。運用者は取り込み先の医療機関の件数を確かめる。医療機関は無効のまま残るので、確かめるまで職員は使えない |
| 取り込みの後、有効にする処理に失敗 | データは入り、医療機関は無効のまま。運用者が有効にし直す（既存の手順を足す。実装で決める） |
| 書き出しと取り込みで ZERO の版が違い、DB の形が違う | 判断は `formatVersion` だけで行う。取り込みは今の DB の形に入れる（取り込み先は先に `--migrate` を済ませる）。v1 では同じ版どうしだけを試す |
| ログ・出力 | 患者の情報を出さない（3.1節） |

## 11. #273（継続管理の通し）との関わり

#273 は、診療支援層を本体の外に置き、自分の保存先に割当・連絡の結果・引継ぎを持つ（ADR-0007 の基本形）。この設計メモとの関わりは次のとおり。

- 診療支援層の保存先のデータは、この v1 の範囲に入れない。診療支援層の保存先が決まったら、それを「医療機関の書き出し」の別の部分として書き出すか、診療支援層が自分で書き出すかを、M5 の区切りで決める（9節）。
- 本体の内部のID（`PatientId` など）は、書き出しと取り込みでそのまま保つ（2.2節）。診療支援層が本体の患者を内部のID（FHIR の `Patient.id` に当たるもの）で指すなら、移行の後もその参照は有効なまま。#273 の設計がこれと違う前提（移行でIDが変わる、患者番号で指す、など）を置くなら、そろえる。
- 正規URL・識別子の名前空間（#307）は、この形では使わない（形の名前は `zero.tenant-export` で、URL にしない）。

## 12. 未決事項

1. **取り込み先での過去の監査ログの扱い**（M4）：記録庫を、取り込み先の別の表に読み取りだけで入れて検索できるようにするか。入れるなら、稼働中の連鎖とは別の表にし、計算済みのハッシュ値を持つ行を書くのは取り込みの手順だけにする（2.3節）。`access.auth_event`・`access.authorization_denial` も同じときに決める。T-25 で記録の版のハッシュ値の連鎖（ADR-0024）ができたら、その連鎖も同じ問いを持つ（取り込み先で連鎖を続けるか、記録庫にするか）ので、T-25 の設計で決める。監査ログの保存期間の要求（NFR-017・NFR-029・NFR-040）と合わせる。
2. **同じ DB での取り込みのやり直し**（M4）：失敗の後に無効のまま残った医療機関を、同じ DB で片付けてやり直せるようにするか。
3. **認証の再発行の手順**（M4 の手順書の前）：取り込んだ職員の再発行が、今の再設定の流れで二要素認証の登録まで通るか。実装のチケットで確かめ、通らなければチケットにする。
4. **書き出したファイルの守り**（M4）：暗号化、署名（改ざんの検出）、置き場所と消し方。v1 はフォルダの権限だけで、ハッシュ値は運ぶ途中の壊れを見つけるだけ。
5. **全患者の書き出しを職員の操作にするか**（M4 の画面）：権限の一覧（REQ-701）に足すか、運用者の手順のままにするか。
6. **量**：v1 は1つのトランザクションで全部を取り込む。実際の診療所の量（数万人・数十万の記録）で長いトランザクションにならないかは、M4 で規模を決めた架空のデータで測る。
7. **#307 との境界**：FHIR の変換が、DB を直接読む代わりにこの書き出しの項目の種類（または同じ公開の型）を入力にするか。入力をそろえれば、「書き出しに入っていて FHIR に落ちる項目」を項目の種類ごとに一覧にしやすい。#307 の設計メモで決める。

## 13. テストの方針と、実装の後に動かして確かめること

### 13.1 受入テスト（qa が先に書く。リスクA）

- 7節の (1)〜(5) と 8節の 1〜6 を、受入条件ごとに名前で分かる試験にする（例：`Export_ContainsNoRowOfOtherTenant`、`Import_RejectsReferenceToPatientOfExistingTenant`）。
- 4節の区別（書き出す・書き出さない・作り直す）のうち、書き出さないものが書き出しに入っていないことを確かめる：書き出しの生のバイト列に、元の DB の `password_hash` の値・二要素の秘密（Base32 と16進）・セッションIDが出ないこと。
- 7.3節の乱数の列の試験を数本。
- 試験は空の DB を試験ごとに作る（`tests/Zero.Api.Tests/TestDatabase.cs` の仕組み）。

### 13.2 実装の後に動かして確かめること（実装者・qa）

- 開発用の DB で `--seed-dev-data` の後に CASE-01 の場面を画面で通し、`--export-tenant` で書き出し、新しい空の DB を `--bootstrap-db`・`--migrate` して `--import-tenant` し、`--create-initial-admin` で管理者を作って再発行し、医師でログインして同じ患者の記録が同じに見えることを画面で確かめる（手順書の下書きになる）。
- 書き出したフォルダを目で開き、日本語がそのまま読めること、患者の情報が標準出力に出ていないこと、フォルダの権限が 0700 であることを見る。
- 8節の壊して確かめる3例を行い、PR 本文に壊した箇所と落ちた試験を書く。
