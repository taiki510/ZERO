# M2 のモジュールの一覧と責任

- チケット：#78（T-01 の後半）
- 関連する要求：REQ-701〜704、REQ-201〜209、NFR-001〜019、NFR-060
- 関連するADR：ADR-0002（モジュールの境界）、ADR-0004（医療機関単位の分離）、ADR-0005（認証）、ADR-0012（監査のトランザクション、作業の単位、ハッシュ値の連鎖）、ADR-0013（DBの利用者の分け方）、ADR-0015（分離の方式）、ADR-0016（この一覧と共通部品）
- 対になる設計メモ：`docs/specs/tenant-isolation.md`（医療機関ごとの分離の方式）

## 1. 目的

M2（共通中核）で作るもの（医療機関・認証・利用者・職員と権限・監査・患者）を、どのモジュールに置くかを決める。ADR-0002 はモジュールの例を「患者・診療録・処方・受付・権限・監査など」としか書いておらず、M2 の実装チケット（#82〜#91）がこの一覧に頼る。

## 2. 一覧

| モジュール（プロジェクト） | スキーマ | 責任 | 持つテーブル（M2 時点の見込み） | 医療機関で分けるか | 担当チケット |
| --- | --- | --- | --- | --- | --- |
| `Zero.Modules.Platform`（既存） | `platform` | システムの稼働状態、DBインスタンスの識別 | `instance` | 分けない（システム全体で1行） | 既存 |
| `Zero.Modules.Tenancy` | `tenancy` | 医療機関の台帳（作成・有効・無効）、医療機関ごとの設定の保存と変更の記録（設定の型・キー・既定値は #81） | `tenant`、設定のテーブル（#81 で決める） | `tenant` は分けない（台帳そのもの）。設定は分ける | #82、#81 |
| `Zero.Modules.Access` | `access` | 利用者（ログインの単位）、認証（パスワード・二要素・ロック・セッション・自動ロック）、職員、職種、操作ごとの権限、権限付与の申請と承認、管理者権限の一覧、医療機関の届け出た情報（運用の台帳。処方箋・文書に刷る名称・所在地・医療機関コードなど。医療機関そのものは Tenancy） | 利用者、二要素の登録、職員、職員の職種、権限の組み合わせ、権限変更の申請と承認、医療機関の届け出た情報の版（`facility_profile_version`） | 分ける | #83、#84、#85、#910（ADR-0056 の決定4） |
| `Zero.Modules.Audit` | `audit` | 業務の操作の記録と監査ログ（追記だけ）、改ざんの検出、検索（設計は ADR-0012 と `docs/specs/audit-integrity-chain.md`） | 監査ログ（`audit_entry`）、要約値（`chain_checkpoint`）、医療機関に結びつかない事象の記録（6節） | 分ける（医療機関に結びつかない事象の表を除く） | #86 |
| `Zero.Modules.Patients` | `patients` | 患者の登録・検索・重複の疑い・基本情報の訂正・同一人物の疑いの印、アレルギー・既往・服薬歴、保険 | 患者、患者の基本情報の版、同一人物の疑いの印、アレルギー、既往、服薬歴、保険 | 分ける | #87、#88、#89、#90 |

モジュールではない共通部品として、`src/Zero.Kernel`（プロジェクト `Zero.Kernel`）を置く（ADR-0016）。DBのテーブル、APIのエンドポイント、業務の判断を持たない。持つのは次だけである。

- モジュールをまたいで受け渡す識別子の型：`TenantId`、`UserId`、`StaffId`、`PatientId`
- いまの医療機関を表す `ITenantContext` と、その実装（要求ごとに、未設定から設定済みへ一度だけ決められる）
- いまの利用者を読む口 `ICurrentUser`（読み取りだけ。実装は Access が登録する。4節）
- 作業の単位 `IUnitOfWork`（ADR-0012。リクエストごとに1つの接続とトランザクション、トランザクション限りの医療機関の設定、コミット直前の処理の登録）
- ハッシュ値の連鎖の共通部品（ADR-0012 の決定3。並べ方、ハッシュ値の計算、ロックと末尾の読み取り、検証、要約値の形と書き出しの口。`docs/specs/audit-integrity-chain.md` 5・6節）。連鎖の表は使うモジュールが自分のスキーマに持つ
- 分離の仕組みの共通部分：DbContext を作業の単位の接続とトランザクションにつなぐ処理と、トランザクションの外の照会を例外にする割り込み、照会の共通フィルタを全エンティティに付ける処理、行単位のセキュリティを有効にする移行の補助、FORCE を外して戻す移行の補助（`docs/specs/tenant-isolation.md` 3.2・3.4・4.2節）
- 「存在しない」の応答を作る共通の処理（`docs/specs/tenant-isolation.md` 6節）

Kernel の中は名前空間で分ける（例：`Zero.Kernel.Identifiers`、`Zero.Kernel.Tenancy`、`Zero.Kernel.Data`、`Zero.Kernel.Integrity`）。名前は #82 で決めてよい。

### 2.1 それぞれを分けた理由と、まとめた理由

- **認証・利用者・職員と権限を1つ（Access）にまとめた**：NFR-007 の1（利用者は職員に結びつかないと作れない）、NFR-007 の2（退職でログインとセッションを止める）、NFR-009（権限の変更と承認の記録）は、利用者と職員と権限を同じトランザクションで変える。別のモジュールにすると、ADR-0002 の「複数モジュールにまたがるトランザクション」を M2 の最初から作ることになる。コード上の分割はセキュリティの境界ではない（ADR-0002、Notion 10）ので、分けても守りは強くならない。将来、認証を別のプロセスに出す必要が出たら分ける（ADR-0016 の見直す条件）。
- **名前を Identity にしなかった**：ASP.NET Core Identity（認証の部品。ADR-0005 の第一候補）の名前空間 `Microsoft.AspNetCore.Identity` と紛れるため。
- **医療機関の台帳（Tenancy）を Platform に入れなかった**：Platform は医療機関に属さないシステム全体の情報だけを持つ。医療機関ごとの設定（#81）は医療機関で分ける表なので、性質が違う。
- **アレルギー・既往・服薬歴・保険を Patients に置いた**：どれも患者に属し（NFR-014 の1）、同じモジュールの中なら外部キーで患者の実在を確かめられる。保険は M3 の受付・会計連携が読むが、それは Patients の公開メソッドで行う。M3 以降に会計連携のモジュールが保険の版の扱いを強く持つ必要が出たら、そのときに見直す。
- **監査（Audit）を独立させた**：他のすべてのモジュールが書き込み、Audit は Kernel 以外のモジュールに依存しない。改ざんの検出（NFR-017）と追記だけの権限（ADR-0013）を1つのスキーマにまとめると、DBの権限で守りやすい。操作した利用者は Kernel の `ICurrentUser` から読むので、Access を参照しない（4節）。
- **作業の単位と連鎖の共通部品を Kernel に置いた**：作業の単位はすべてのモジュールが、連鎖の共通部品は Audit と M3 の記録のモジュールが使う。どのモジュールに置いても、依存の向き（3節）の左のモジュールが右を参照するか、同じものを2か所に書くことになる。どちらも表を持たず業務の判断を持たない技術の部品なので、Kernel の決まりに収まる（ADR-0016）。

## 3. 依存の向き

プロジェクトの参照は次の向きだけを許す。循環を作らない。

```
Zero.Kernel  ←  すべてのモジュール
Audit        →  Kernel
Tenancy      →  Kernel, Audit
Access       →  Kernel, Audit, Tenancy
Patients     →  Kernel, Audit, Access
Platform     →  （参照なし。既存のまま）
Zero.Api     →  すべて（組み立てるだけ）
```

- `PatientId` を Patients ではなく Kernel に置くのは、Audit が患者IDを記録し（REQ-704 の1）、Patients が Audit に書き込むため。Patients に置くと Audit → Patients → Audit の循環になる。
- 同じ理由で、Audit が読む「いまの利用者」の口（`ICurrentUser`）も Kernel に置く。Access に置くと Audit → Access → Audit の循環になる。Access は実装を DI に登録するだけで、Audit は Access を参照しない。
- 新しいモジュール（M3 の診療録・受付・処方など）は、Kernel・Audit・Access・Patients を参照してよい。M3 の設計メモで向きを足す。
  - M2.5 で Reception・Records・BillingLink と模擬の相手 `Zero.ReceiptSystem.Mock` を足した（`Patients ← Reception ← Records ← BillingLink`。`docs/specs/visit-flow.md` 4.1節、ADR-0023）。
  - M3-04（#533）で、検査結果のファイルの読みの部品 `Zero.LabResultFiles` を足した（`Orders → Zero.LabResultFiles`。部品は何も参照しない。`docs/specs/lab-results-import.md` 3.2節、ADR-0045）。
  - #550 で `Zero.Modules.Documents`（スキーマ `documents`。文書と様式）を足した（`Documents → Kernel, Audit, Access, Patients, Reception, Records, Orders`。どのモジュールも Documents を参照しない。Reception・Orders からの問い合わせ（受付に残るもの、結び付けの取消の知らせに添える文書の版）は、それぞれが定めた口 `IEncounterOpenWork`・`ILabResultDocumentUses` を Documents が実装する。`docs/specs/documents.md` 3節、ADR-0063）。C（印刷・交付）で、紙の字の幅の部品 `Zero.Kernel.Printing.PaperTextWidth` を Kernel に足し、処方箋（Orders）と文書（Documents）が共用する。Documents の設定は `documents.setting` に置く。
  - #91 で、架空患者データの生成器 `Zero.SyntheticData` を足した（`Zero.SyntheticData → Kernel, Audit, Patients`。モジュールではなく、表・スキーマ・エンドポイントを持たない。Access・Tenancy は参照せず、参照されてよいのは Zero.Api だけ。中身は `internal` で、`InternalsVisibleTo` で Zero.Api と試験にだけ見せる。`docs/specs/synthetic-patients.md` 3.1節）。患者の登録の公開の口 `IPatientRegistrar` を参照してよい製品のアセンブリは Patients と `Zero.SyntheticData` だけ（構造の試験が確かめる）。
- この向きは、各プロジェクトの参照を読む自動テスト（#82 で置く。`tests/Zero.Api.Tests` で、アセンブリの参照の一覧を上の表と比べる）で確かめる。

## 4. 公開する型とメソッドの概略

ADR-0002 のとおり、各モジュールは `Add<名前>Module`、`Map<名前>Endpoints`、`MigrateAsync` を持ち、それ以外は `internal` にする。下は他のモジュールから使うために公開するものの概略で、名前と引数は実装のチケットで決めてよい。ただし、**医療機関IDを引数に取る公開メソッドを作らない**（医療機関は `ITenantContext` から決まる。`docs/specs/tenant-isolation.md` 3節）。例外は次だけである。

- Tenancy の運用者向けの操作（医療機関の作成・無効化。HTTPのAPIにしない）
- ログインの入口（医療機関コードから医療機関を引く `ITenantDirectory.FindActiveByCodeAsync`）
- 破棄の手順（ADR-0013。本番前に作る）。各モジュールの破棄の関数（DBの `SECURITY DEFINER` の関数）は医療機関を引数で受け取り、関数の中で設定してから表に触る（`docs/specs/tenant-isolation.md` 3.4節）。C# の側でこれを呼ぶ処理は、アプリの実行用の経路に置かず、破棄の手順（別の起動引数、`zero_purge_login`）からだけ使う
- 試験用の補助（試験のプロジェクトの中だけ）
- 会計連携の差し替えられる部品の口 `IReceiptSystemAdapter` の入力（部品を将来別のプロセスに出すため、`ITenantContext` を持たせず値で渡す。接続先と資格情報を医療機関ごとに選ぶのに使う。`docs/specs/visit-flow.md` 7.4節、ADR-0023）

連鎖の共通部品（Kernel）の `LockAndReadHeadAsync` などは医療機関を引数に取るが、モジュールの公開メソッドではなく、Audit などが `ITenantContext` から得た値を渡す内部の部品である。

### Kernel

- `readonly record struct TenantId(Guid Value)`、`UserId`、`StaffId`、`PatientId`：構築子で空の GUID を拒む。DBとの変換（EF Core の値の変換）を用意する。素の `Guid`・`string` で受け渡さない（NFR-014 の2、NFR-015 の3）。
  - 構造体なので、`default(TenantId)` と引数なしの構築子では空の GUID の値ができ、型だけでは防げない。次の箇所で空の GUID を拒み、DBに届く前に止める：
    1. EF Core の値の変換（型から `uuid` へ）：空の GUID なら例外。読み込み（`uuid` から型へ）でも空なら例外。
    2. `ITenantContext` の設定：空の GUID なら例外。`ICurrentUser` の実装（Access）が Cookie の情報から作るときも同じ。
    3. 外からの入力（パスの値、本文の JSON）を型に変える処理（`TryParse` と JSON の変換）：空の GUID は形の不正として `400`。
    4. 監査の出来事（`AuditEvent`）と連鎖の共通部品が受け取るとき：空なら例外。
  - 型ごとに、上の各箇所で `default` を渡すと拒まれることを確かめる単体試験を置く（#82）。
  - DB の側にも、医療機関で分ける表の `tenant_id` に `CHECK (tenant_id <> '00000000-0000-0000-0000-000000000000')` を置くかは #82 で決めてよい（置くなら Kernel の `EnableTenantIsolation` で一緒に作り、7.2節の目録の試験で確かめる）。→ #82 では置かなかった。空の GUID はポリシーの条件（いまの医療機関と一致する行だけを書ける）と、`ITenantContext` の設定・値の変換で拒まれるため。台帳の `tenancy.tenant.id` には置いた。
- `ITenantContext`：`TenantId? Current`、`TenantId Required`（未設定なら例外）。要求の範囲（scope）ごとに、未設定から設定済みへ一度だけ設定でき、二度目は例外にする。設定されると、作業の単位が開いているトランザクションにも医療機関を設定し直す（`docs/specs/tenant-isolation.md` 3.2・3.3節）。
- `ICurrentUser`（読み取りだけ）：`bool IsAuthenticated`、`UserId? UserId`、`StaffId? StaffId`。認証した要求でだけ値がある。医療機関は持たず、`ITenantContext` から読む（同じ値を2か所に持たない）。実装は Access が認証の情報から作り、DI に登録する。Kernel は実装を持たず、Access が登録していなければ起動時に失敗する。
- `IUnitOfWork`：`docs/specs/audit-integrity-chain.md` 5節の形（接続、トランザクション、コミット直前の処理の登録、コミット）。失敗・拒否を記録する新しいトランザクションを始める口も持つ（ADR-0012 の決定1）。
- 連鎖の共通部品：`docs/specs/audit-integrity-chain.md` 5・6節の `HashChain`、`IChainCheckpointSink` と、その型（`ChainKind`、`ChainHash` など）。

### Tenancy

- `ITenantDirectory.FindActiveByCodeAsync(TenantCode code)` → `TenantId?`：ログインの入口だけが使う。存在しない・無効の区別を返さない。
- `ITenantDirectory.IsActiveAsync(TenantId id)`：セッションの確かめ直しで使う。
- 医療機関の作成・無効化は、APIではなく運用者のコマンド（`Zero.Api --create-tenant <医療機関コード> <表示名>`、`--deactivate-tenant <医療機関コード>`。#82）だけで行う。M2 では、医療機関を作る・またぐHTTPのAPIを作らない。
- 医療機関ごとの設定を読む公開メソッド（#81 で決める）。

### Access

- 認証：Cookie 認証と ASP.NET Core Identity の組み立て（ADR-0005）。ログインは「医療機関コード・利用者ID・パスワード」と二要素の2段（`docs/specs/tenant-isolation.md` 3.3節）。
- `ICurrentUser`（Kernel）の実装：認証の情報（Cookie）から利用者IDと職員IDを読み、DI に登録する。
- 操作の一覧 `Operation`（REQ-701 の表の行）と、エンドポイントに操作の権限を求める拡張メソッド（例：`.RequireOperation(Operation.PatientRegister)`）。M3 以降のモジュールは、この一覧に行を足す（#85 の受入条件）。
- `IStaffDirectory`：職員の表示名・職種を返す（記録の作成者の表示などに使う）。記録した時点の職種は `GetRolesAtAsync`（表示だけに使う。#950）。
- 利用者を作るのは、職員を登録する Access の中の処理だけ（NFR-007 の1）。

### Audit

- `IAuditRecorder`（形は `docs/specs/audit-integrity-chain.md` 5節）：`Record(AuditEvent e)` はコミットの直前に書く記録を積む。`RecordFailureAsync(AuditEvent e)` は取り消した後に失敗・拒否を別のトランザクションで書く。業務の書き込みとの間のトランザクションの扱いは ADR-0012 に従う。
- 医療機関は常に `ITenantContext` から取り、引数で受け取らない。認証後の操作（`audit` の連鎖）では、操作した利用者も `ICurrentUser`（Kernel）から取り、`AuditEvent` に入れない。認証前の出来事（`auth` の連鎖。ログインの成功・失敗、アカウントの停止）だけは、まだ認証済みの利用者がいないので、Access が対象の利用者ID（存在する利用者のときだけ）を `AuditEvent` に入れて渡す。どの出来事がどちらに当たるかは操作の種類ごとに固定し、Audit が確かめる（細部は #86）。
- 本文や検査値を入れる欄を作らない（REQ-704 の2）。
- 管理者向けの検索のエンドポイント（#86）。

### Patients

- `IPatientDirectory.ExistsAsync(PatientId id)`：他のモジュールが患者の実在を確かめる（NFR-014 の1。スキーマをまたぐ外部キーは使わない。ADR-0016）。別の医療機関の患者は「ない」と返る（行単位のセキュリティによる）。
- `IPatientDirectory.GetBannerAsync(PatientId id)`：開いている患者の表示（REQ-204）に要る識別情報。
- 細部（版で引くメソッド、登録の口 `IPatientRegistrar`、受付が実装する `IPatientVisitInfo`、職員が使う患者番号 `PatientNumber`）は `docs/specs/patients.md` 7節と ADR-0022（#87）。
- 患者単位の書き出し（NFR-014 の3）の公開メソッドは M4 で足す。他のモジュールも、患者単位で自分の持つ情報を返す公開メソッドを M4 で足す。

## 5. 各モジュールの医療機関の扱い

- `tenancy.tenant` と `platform.instance` と移行の履歴表（各スキーマの `__ef_migrations_history`）を除き、M2 のすべてのテーブルは医療機関IDの列を持ち、行単位のセキュリティをかける（`docs/specs/tenant-isolation.md`）。
- 医療機関に属さない表を足すときは、分離の試験の対象外の一覧（`docs/specs/tenant-isolation.md` 7.2節）に理由と一緒に足し、セキュリティのレビューで確かめる。

## 6. 医療機関に結びつかない監査の事象

ログインの成功・失敗（NFR-016 の1）は、医療機関コードが有効な医療機関に当たれば、その医療機関の `auth` の連鎖（ADR-0012 の決定3）に書く（`docs/specs/tenant-isolation.md` 3.3節の5）。医療機関コードが存在しない・無効のときは、どの医療機関の監査ログにも入れられない。医療機関IDを NULL にできる列を作らない（NFR-015 の3）ため、Audit に医療機関で分けない別の表（例：`audit.system_event`）を置き、医療機関の利用者からは読めないようにする（実行用のDB利用者は追記だけ。閲覧は運用者の手順）。中身は医療機関コードや利用者名の文字列を含めず、接続元と時刻と種類と件数だけにする（`docs/specs/audit-integrity-chain.md` 4節の「打ち込まれた文字列を残さない」と同じ）。どの医療機関の `audit`・`auth` の連鎖のロックも取らない。表の形と、ハッシュ値の連鎖に入れるか、回数制限を超えた試行のまとめ方は #86・T-11（#83）で決める。

## 7. 後続のチケットへの指示

- #82：Kernel と Tenancy を作り、分離の共通部分と試験の土台（`docs/specs/tenant-isolation.md` 7節）を置く。Kernel には作業の単位（`IUnitOfWork`）と `ICurrentUser` の口も置く。依存の向きの自動テストも置く。
- #83・#84・#85：Access に作る。3つとも同じモジュールに触るので、同時に進めない（`docs/process/workflow.md`「並行作業の決まり」）。依存の順（#83 → #84・#85）でそうなる。
- #86：Audit に作る。連鎖の共通部品は Kernel に置く（ADR-0016）。
- #87〜#90：Patients に作る。#89・#90 は #87 の後で、同じモジュールなので同時に進めない。
- #91（架空患者データ）：Patients の公開メソッドだけで登録する。開発用の道具はモジュールにせず、`tools/` か `scripts/` に置く（#91 で決める）。→ #91 で決めた（`synthetic-patients.md` 3.1節）：作業コピーの開発用アプリが製品の容器の像で動くので、`tools/` ではなく `src/Zero.SyntheticData/`（モジュールではないクラスライブラリ。Kernel・Audit・Patients だけを参照し、Zero.Api の運用者の手順からだけ呼ぶ）に置く。
- #81：設定の保存先は Tenancy に置く（この一覧）。#81 の設計メモが別の置き場所を選んだ場合は、先に取り込まれた側に合わせて他方を直す（#81 の本文のとおり）。

## 8. テストの方針

- 依存の向き：3節の自動テスト。
- 境界：他のモジュールの `internal` の型を使えないことはコンパイラが確かめる。他のスキーマのテーブルを読み書きしないことは、各 DbContext の既定スキーマが自分のスキーマだけであることと、エンティティの表がすべて自分のスキーマにあることを、モデルを読む自動テストで確かめる（#82）。
- 分離：`docs/specs/tenant-isolation.md` 7節。

## 9. 未決事項

- 同じ法人の複数施設で働く職員：この設計では、医療機関ごとに別の利用者になる。施設をまたぐ利用者や引継ぎ（REQ-703 の5、Notion 11「複数施設」）は、この版では作らない。作るときは ADR-0015 の見直しに当たる。
- 保険を M3 の会計連携のモジュールに移すかどうか（2.1節）→ 保険の内容は Patients に置き、レセコンの組合せ番号の対応だけを会計連携に置くと決めた（`insurance.md` 3.1・3.4節、#90）。
- M3 のモジュール（診療録・受付・処方・検査・会計連携・文書）の一覧と依存の向きは、M3 の設計メモ（T-04 など）で足す。
