# 認証（利用者の識別、パスワード、二要素、失敗の繰り返しでのロック、再設定、離席時のロック、初期管理者）

- チケット：#83（T-11、リスクA）
- 関連する要求：NFR-001〜006、NFR-012、NFR-060、NFR-015 の1・2、REQ-703
- 関連するADR・設計メモ：ADR-0005（Cookie 認証と偽造リクエスト対策）、ADR-0012（作業の単位）、ADR-0013（DB利用者）、ADR-0015（分離）、`tenant-isolation.md`、`m2-modules.md`、`web-shell.md`、`tenant-settings.md`
- 受入テスト：qa が実装より先に書いた `tests/Zero.Api.Tests/Auth/*`・`web/src/App.serverlock.test.tsx`（PR #115）。実装担当の補足は `Auth/AuthDesignTests.cs`・`Auth/DevelopmentCredentialGuardTests.cs`・`web/src/App.auth.test.tsx`

実装担当が #83 の実装と同時に書いた（先行する設計メモがなかったため）。受入テストの仮定（PR #115 本文の11点）をどう決めたかは 11節。

## 1. 目的

医療情報を扱う画面とAPIを、識別・認証した個人の利用者にだけ使わせる。パスワードと認証アプリのワンタイムコードの二要素でログインし、離席時のロックと失効をサーバーが強制する。

## 2. モジュールと部品

- `Zero.Modules.Access`（スキーマ `access`。m2-modules.md 2節）。依存は Kernel と Tenancy（Audit はまだない。6節）。
- ASP.NET Core の部品を使う（ADR-0005「自作しない」）：Cookie 認証、認可の方針（policy）、偽造リクエスト対策（Antiforgery）、パスワードの保存（ASP.NET Core Identity の `PasswordHasher`。PBKDF2、利用者ごとの塩）。新しい NuGet 部品は足していない（すべて共有フレームワークにある）。
- Identity の `UserManager`・EF の保存先は使わない。利用者IDを医療機関の中だけで一意にする（tenant-isolation.md 3.3節の4）ことと、行単位のセキュリティの下で作業の単位の接続を使うことが、Identity の既定の表・索引と合わないため。
- ワンタイムコード（RFC 6238 の TOTP：HMAC-SHA1・30秒・6桁）は Identity にもあるが公開されていないので、`OneTimeCode` に持つ。SHA-1 は認証アプリとの互換のため（HMAC としての SHA-1 は衝突の弱さの影響を受けない。RFC 6151 4節）。解析器 CA5350 は `HMACSHA1` の型を検知するが、警告は抑制せず `CryptographicOperations.HmacData(HashAlgorithmName.SHA1, …)` で指定している【レビューで確かめる点】。

## 3. セッション

### 3.1 利用者ID

- 利用者ID（`LoginId`）は半角の英小文字・数字・点・下線・ハイフンで3〜64文字。入力は小文字にそろえて保存・比較する。一意は `UNIQUE (tenant_id, login_id)`（DB）。大文字小文字の違いで別の利用者を作れない（NFR-001 の2）。
- 内部の識別子は `UserId`（Kernel、GUID）。応答の `userId` は利用者ID（打つ文字列）。

### 3.2 Cookie

- 名前 `zero-session`、HttpOnly、SameSite=Strict、ブラウザを閉じると消える（永続にしない。ADR-0005）。中身は ASP.NET Core のデータ保護で暗号化・改ざん検知される。
- 入れるのは医療機関ID・セッションID・利用者の内部ID・医療機関コードだけ。状態（ロック中など）と権限は入れず、要求のたびにサーバーのセッションから決める（Cookie を持ち出しても、ロック・失効はサーバーが決める）。
- Cookie 自体の期限は12時間（絶対。延ばさない）。

### 3.3 サーバーのセッション（`access.session`）と、要求ごとの確かめ

認証の後・認可の前のミドルウェア（`UseAccess`）が、要求ごとに次を行う。

1. Cookie が指すセッションを、要求の範囲とは別の範囲（作業の単位）で確かめる。終了済み・利用者の不一致・医療機関の無効・無操作の期限切れ・絶対の期限切れなら、認証していない要求として扱い Cookie を消す（失効を記録する）。別の範囲で確かめ終えてから要求の処理に進むので、1つの要求が接続を2本同時に持たない（#104 の推奨1）。
2. 状態（`active`・`locked`・`password_change`）と管理者かどうかを認証情報に足す。認可はこれで決める（4節）。
3. 無操作の時刻（`last_activity_at`）は、業務のAPIの要求でだけ進める。セッションの確認・ロック・ログアウト・ログインと存在しないAPIへの要求（目印 `DoesNotExtendSessionMetadata`）では進めない（web-shell.md 3節の必須事項3）。ロック中のセッションでも進めない。
4. ログインの入口（目印 `LoginEntranceMetadata`）以外では、いまの医療機関（`ITenantContext`）を Cookie の医療機関に設定する（tenant-isolation.md 3.1節の2）。

期限：無操作 `auth.idle_lock_after`（既定10分）を過ぎたら失効。画面の自動ロックの時間（`idleTimeoutSeconds`）はこれと同じ値で、画面の時計がなくてもサーバーが失効させる（NFR-012 の2）。絶対の上限は12時間。

### 3.4 ロック（web-shell.md 3節の必須事項1）

- `POST /api/auth/lock` でセッションを「ロック中」にする（何度呼んでも同じ）。ロック中は、`GET /api/auth/session` が `{ locked: true, userId, tenantCode }`（氏名・権限を含まない）を返し、業務のAPIはすべて 403。再読み込み・別のタブ・Cookie の持ち出しでも同じ。
- 解くのはログインの入口だけ（7.2節）。同じ利用者の資格情報（パスワードとワンタイムコード）で新しいセッションが出る。別の利用者の資格情報なら、その利用者の新しいセッションになり、前の利用者の業務画面は出ない（NFR-012 の3）。
- 画面は、自動ロックの時間が過ぎたらロック画面を出し、サーバーにロックを1回だけ知らせる。知らせられなくても画面はロックのまま。

### 3.5 ログアウト（必須事項2）

`POST /api/auth/logout` でサーバーのセッションを終え、Cookie を消す。画面の「別の利用者でログインする」はこれを呼び、成功してからログイン画面に移る。失敗したらロック画面のまま知らせる。

## 4. 認可の方針

| 方針 | 条件 | 使うエンドポイント |
| --- | --- | --- |
| 既定（fallback） | 状態が `active` | 目印のないすべてのエンドポイント |
| `zero.session` | 認証済み（状態を問わない） | ロック |
| `zero.password_change` | `active` か `password_change` | パスワードの変更 |
| `zero.admin` | `active` かつ管理者 | 2つ目の要素の登録・解除、管理者の再設定 |
| 認証なし（AllowAnonymous） | なし | `AccessModule.AnonymousEndpoints` の一覧だけ（NFR-001 の3） |

- 認証していない要求は 401、認証済みで方針に合わない（ロック中・管理者でない）は 403。判定は対象を見る前（tenant-isolation.md 6節の順序）。
- 管理者かどうかは `access.user_account.is_admin` の仮の印。操作ごとの権限（#85）で置き換える。セッションの応答の `permissions` は管理者なら `["access.admin"]`。

## 5. 医療機関ごとの設定（仮の置き場所）

`auth.lockout_failure_count`（3〜10回、既定5）、`auth.lockout_duration`（5〜1440分、既定30）、`auth.idle_lock_after`（1〜60分、既定10）。範囲は tenant-settings.md 7.2 のとおり。

設定のモジュール（tenant-settings.md、ADR-0014）がまだないので、`access.auth_setting`（医療機関ごとに1行、NULL は既定値、範囲は CHECK 制約）に置く。実行用の利用者は読むだけで、変えるのは運用者（所有者の接続）。設定のモジュールができたら、定義を移し、変更の記録（NFR-013）をそちらで取る。範囲外の値が入っていた場合は既定値を使う（tenant-settings.md 4.3 の4の Security で最後の有効値がないときと同じ）。

## 6. 認証の出来事の記録（仮の置き場所）

監査のモジュール（#86）がまだないので、`access.auth_event`（医療機関で分ける、追記だけ：実行用の利用者は INSERT と SELECT）に置く。出来事の種類は `login.succeeded`・`login.failed`・`logout`・`session.locked`・`session.expired`・`account.lockout`・`account.unlock`・`second_factor.enrol`・`second_factor.replace`・`second_factor.remove`・`password.changed`・`password.change_failed`・`password.reset`・`initial_admin.created`（CHECK 制約）。列は時刻・対象の利用者・操作した利用者・セッション・再設定の記録・接続元だけで、入力されたパスワード・コード・秘密の鍵・打たれた利用者IDを入れない。

- 医療機関コードが当たらないログインは、どの医療機関の記録にも書かない（m2-modules.md 6節。医療機関に結びつかない記録の表は #86）。
- #86 で、これらを `auth` の連鎖（ADR-0012 の決定3）に移す。

## 7. API

### 7.1 `GET /api/auth/session`（認証なし）

| 状態 | 応答 |
| --- | --- |
| 業務画面に進める | 200 `{ userId, displayName, tenantCode, permissions, idleTimeoutSeconds }` |
| ロック中 | 200 `{ locked: true, userId, tenantCode }` |
| 新しいパスワードが要る | 403 `{ passwordChangeRequired: true, userId, tenantCode }` |
| 未ログイン・失効 | 401 |

どの場合も、偽造リクエスト対策のトークンを Cookie `XSRF-TOKEN`（画面が読む）で渡す。無操作の時刻は進めない。

### 7.2 `POST /api/auth/login`（認証なし、ログインの入口）

- 本文 `{ tenantCode, userId, password, secondFactorCode }`。ヘッダー `X-XSRF-TOKEN` が要る（ないか別のブラウザのものなら 400。ログインの偽造の対策）。
- 手順：(1) ログイン済みの Cookie があれば、そのセッションを別の範囲で終える（前の医療機関を引き継がない。tenant-isolation.md 3.3節の2）。(2) 作業の単位を始め、医療機関コードから医療機関を引き（同じ接続）、`ITenantContext` に設定する。(3) 利用者を引き、パスワードを照合する（重い照合は行のロックの外）。(4) 利用者の行を `FOR UPDATE` でロックし、ロック中か・ワンタイムコードが合い未使用か・仮の値の期限を確かめ、失敗の回数・使ったコードの刻みを記録する。
- 失敗は理由によらず同じ 401（医療機関コード・利用者ID・パスワード・コードのどれが違っても、ロック中でも）。利用者がいないときも同じ手間の照合をする。
- 成功：業務画面に進めるなら 200 とセッションの応答。管理者の再設定の後なら 403 `{ passwordChangeRequired: true, … }` で、新しいパスワードを決めるためだけのセッションの Cookie を出す。
- ワンタイムコードは前後30秒の刻みまで受け、一度使った刻み以前のコードは使えない（同じコードの同時送信でも成功は1つ。行のロックで順にする）。

### 7.3 失敗の繰り返しでのロック（NFR-005）

- ログインの失敗（パスワードかコードが違う）と、パスワードの変更でいまのパスワードが違うことを数える。設定の回数に達したら、設定の時間だけログインを止め、`account.lockout` を記録する。
- ロック中の試行は、正しくても通さず、回数も期限も動かさない（攻撃者が期限を延ばし続けて本人を締め出せない）。期限の後の最初の試行で `account.unlock` を記録し、回数を0に戻す。
- 回数は医療機関の中の利用者ごと。別の医療機関の同じ利用者IDには及ばない。

### 7.4 管理者の再設定（NFR-006）`POST /api/admin/users/{userId}/password-reset`

- 本文 `{ identityVerificationMethod }`（1〜200文字）。なければ 400 で何も変えない。管理者でなければ（自分自身でも）403。対象が見えない（存在しない・別の医療機関）なら 404（同じ本文）。
- 仮の値（読み違えにくい英数字12文字）を作ってハッシュにして保存し、24時間の期限と「新しいパスワードが要る」の印を付ける。前のパスワードは使えなくなり、その利用者のセッションはすべて終わる。本人確認の方法は `access.password_reset` に、出来事は `password.reset` に残す。
- 応答は `{ resetCode, expiresAt }`。仮の値は、本人の2つ目の要素（管理者は持たない）と合わせたときだけ、新しいパスワードを決めるためだけのセッションになる。業務画面には進めない。新しいパスワードは本人が決めるので、管理者は知らない（NFR-006 の3）。
- 限界：管理者が2つ目の要素の登録（7.5）もできるので、管理者が両方を行えば本人になりすませる。権限の分け方（#85）と監査（#86）で扱う【レビューで確かめる点】。

### 7.5 2つ目の要素の登録・再登録・解除（NFR-002 の2）

- `PUT /api/auth/second-factor/{userId}`（管理者）：新しい秘密の鍵を作り、`{ secret, otpauthUri }` を返す（本人がその場で認証アプリに読み込ませる）。既にあれば再登録。`second_factor.enrol`・`second_factor.replace` を記録。
- `DELETE /api/auth/second-factor/{userId}`（管理者）：解除し、その利用者のセッションを終える。`second_factor.remove` を記録。
- 2つ目の要素がない利用者はログインできない（NFR-003 の2。「登録の手続きに必要な範囲の画面」は、管理者の登録で代える。本人がパスワードだけで自分の端末を登録できる経路を作らないため）。
- 秘密の鍵は照合のため元の値で持つ（ハッシュにできない）。DB の権限で守る【限界。9節】。

### 7.6 初期の管理者（NFR-060 の1）

- 医療機関の作成と同じく運用者のコマンド：`Zero.Api --create-initial-admin <医療機関コード> <利用者ID> <氏名>`。パスワードは標準入力から1行で読む（起動の引数・環境変数で受け取らない）。所有者の接続で動く。HTTP のAPIにしない（医療機関を作った直後に外から管理者を取られないため。tenant-isolation.md 3.4節）。
- その医療機関に利用者が1人でもいれば失敗する（一度だけ）。同時に呼ばれても、トランザクション限りの勧告ロックで1人だけになる。パスワードの条件（NFR-003）を満たさなければ失敗する。
- 2つ目の要素の鍵を作り、`otpauth://` の URI を一度だけ表示する（運用者が管理者本人の認証アプリに登録する）。パスワードは表示にもログにも出さない。
- 既定のパスワードを持つ利用者は同梱しない（移行は利用者を作らない）。

### 7.7 本人のパスワードの変更 `POST /api/auth/password`

本文 `{ currentPassword, newPassword }`。いまのパスワード（再設定の後は仮の値）を先に確かめ、合わなければ 403（失敗として数える）。合えば新しいパスワードの条件を確かめ、合わなければ 400。変えたら、その利用者のほかのセッションを終え、このセッションを業務画面に進めるセッションにする。

## 8. パスワードの条件と保存（NFR-003・NFR-004）

- 8〜128文字、英字と数字を両方含む、利用者IDを含まない、氏名（空白を除いた全体と2文字以上の各部分）を含まない、よく使われるパスワードの一覧（`PasswordPolicy`。【推測を含む】）にない。大文字小文字は区別せずに比べる。有効期限は持たない。
- 保存は Identity の `PasswordHasher`（PBKDF2-HMAC-SHA512、反復10万回、塩16バイト。.NET 10 の既定）。古い形式で照合が通ったら保存し直す。
- ログ・記録・応答にパスワード・仮の値・ワンタイムコードを出さない。ログに出すのは出来事の種類と医療機関ID・利用者の内部IDだけ。
- 配布物の構成ファイル（`deploy/`）に利用者のパスワードの欄はない（NFR-004 の3。`DeploymentConfigTests`）。

## 9. 限界と未決

- 2つ目の要素の秘密の鍵は DB に元の値で持つ。DB を読める者（スーパーユーザー・所有者の資格情報を持つ者）は鍵を得られる。鍵を DB の外の鍵で暗号化する方式は、鍵の保管の設計（本番前）で決める。
- データ保護の鍵（Cookie の暗号化）は ASP.NET Core の既定の保存先にある。コンテナを作り直すとセッションが切れる。複数台で動かすときは保存先を決める（本番前の配置の設計）。
- 医療機関コードが当たらないログインの失敗は、どこにも記録しない（#86 の医療機関に結びつかない記録の表を待つ）。
- 利用者を作る・無効にするAPI（NFR-007）は #84。それまでは初期の管理者のコマンドだけが利用者を作る。
- 非常時用アカウント（OQ-08、#63）は作らない。後から足すときは、利用者の行に種類を足し、ログインの入口（7.2）に別の手順（たとえば二人の承認）を足す。セッション・ロック・記録の仕組みはそのまま使える。
- 業務のAPIの応答での利用者の照合（別のタブで利用者が入れ替わったとき、web-shell.md 3節）は、セッションの応答が Cookie の持ち主を返すことと、ロックの時点の照合までにした。業務のAPIごとの照合は #85 で決める。
- 同じ利用者の再認証で下書きを残すこと（NFR-012 の4）は、記録の画面のチケットで、ロックの前にサーバーへ下書きを保存する形で行う（web-shell.md 3節）。再認証は新しいセッションを出すので、下書きはセッションではなく利用者に結びつける。

## 10. NFR-060 の2（本番の構成で開発用のDB資格情報を使えない）

`DevelopmentCredentialGuard`：環境が Development・Testing 以外のとき、接続文字列（`Zero`・`ZeroMigration`・`ZeroAdmin`）と初期化のパスワード（`ZERO_DB_OWNER_PASSWORD`・`ZERO_DB_APP_PASSWORD`）に `deploy/compose.yaml` の開発用の値があれば、起動と運用者の手順を止める。値は記録に出さない。一覧が compose.yaml と同じであることを試験で確かめる。

**影響**：`deploy/compose.yaml` の `--profile app` のサービスは環境を指定していない（既定の Production）ので、この確かめで止まる。compose.yaml は関門のファイルなので、この PR では直さない。`app-bootstrap`・`app-migrate`・`app` に `ASPNETCORE_ENVIRONMENT: Development` を足す変更を基盤担当に頼む（PR 本文・最終報告に書いた）。

## 11. 受入テストの仮定（PR #115 の11点）の扱い

| 仮定 | 決めたこと |
| --- | --- |
| 1. ログアウト `POST /api/auth/logout`、ロック `POST /api/auth/lock` | そのとおり |
| 2. ログインの本文 `{ tenantCode, userId, password, secondFactorCode }` | そのとおり。画面のログイン画面・ロック画面も合わせた |
| 3. ロック中の `GET /api/auth/session` | 200 `{ locked: true, userId, tenantCode }`（再読み込みした画面がロック画面を出せるように。氏名・権限は出さない） |
| 4. 偽造リクエスト対策の受け渡し | Cookie `XSRF-TOKEN` とヘッダー `X-XSRF-TOKEN`（ASP.NET Core の Antiforgery。トークンはセッションに結びつく。ログイン・ログアウトで渡し直す） |
| 5. 時計は DI の `TimeProvider` | そのとおり。セッション・ロック・ワンタイムコード・失敗の回数のすべて |
| 6. 設定のキーと `idleTimeoutSeconds` | 5節。`idleTimeoutSeconds` はサーバーが失効させる時間と同じ |
| 7. 2要素・各API | 7.2・7.5・7.7・7.4 のとおり。初期の管理者だけは HTTP にせず運用者のコマンド（7.6）。`/api/setup/*` は作らない |
| 8. 再設定後の値の渡し方、監査の操作名、管理者の権限 | 7.4・6節・4節 |
| 9. 未決（業務のAPIでの利用者の照合など） | 9節 |
| 10・11. 接ぎ目の実装 | `AuthTestSupport.cs` の接ぎ目を所有者の経路（`AccessOperator`）と SQL で埋めた。試験の本体は、初期の管理者の入口を運用者のコマンドに替えた `InitialAdminTests` と、偽造の Cookie の試験でセッションの Cookie を名前で選ぶようにした1か所だけを変えた（期待値は緩めていない） |
