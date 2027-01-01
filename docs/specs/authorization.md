# 職員・職種と、操作ごとの認可

- チケット：#85（`docs/requirements/open-questions.md` 8節の案 T-13）
- リスク：A（認可、医療機関ごとの分離、監査）
- 書いた人：開発担当（developer）。#85 用の先行の設計メモがなかったので、実装と同時に書いた。受入テスト（PR #125、qa）の仮定をそのまま採った点は 8節に並べる
- 関係する設計：ADR-0005（患者単位・操作単位で認可する）、`docs/specs/tenant-settings.md`（#81。6節の判断の順と T-F1〜T-F6）、`docs/specs/m2-modules.md`（Access に置く）、`docs/specs/authentication.md`（#83）

## 1. 目的と関連する要求

| ID | この設計で扱うこと |
| --- | --- |
| REQ-701 の1 | 表の「×」の操作を、APIを直接呼んでも拒む（2・3節） |
| REQ-701 の2 | 医師だけの操作を、どの設定でも医師以外に許さない（3節の2段目、4節） |
| REQ-701 の3 | 職種の変更が次の要求から効き、変更者・日時・前後が残る（2.2・5節） |
| REQ-701 の4 | 一人が複数の職種を持つ（2.1節） |
| REQ-701 の5 | 拒んだ操作を、誰が・いつ・何をで残す。患者情報は入れない（6節） |
| NFR-008 の1〜3 | 操作は「操作の種類」と「情報の区分」の組。△ だけを医療機関が変えられる。新しい利用者は何もできない |
| NFR-011 の1 | 端末にはブラウザだけ（ADR-0001 の構成。ファイルを読む試験で確かめる） |
| REQ-703、NFR-015 の1 | 追加した表は医療機関で分け、別の医療機関の職員を指しても「存在しない」と同じ応答 |

## 2. データモデル（access スキーマ。すべて医療機関で分け、行単位のセキュリティをかける）

### 2.1 `access.staff`（職員）

利用者1人に職員1人（`UNIQUE (tenant_id, user_id)`）。職種は名前の配列 `roles text[]` で持つ。

- CHECK：`roles <@ ARRAY['physician','nurse','dietitian','clerk','admin']` かつ重ならない（関数 `access.text_array_is_distinct`。表を読まない不変の関数で、実行権限は `zero_app` にだけ与える）。
- 空の配列は「職種なし」で、どの操作も行えない（NFR-008 の3）。利用者を作るときに職員も作る（NFR-007 の1。登録のAPIは #84）。
- 職種ごとの行にしなかった理由：差し替えを1行の UPDATE にでき、`zero_app` に DELETE を与えずに済む（ほかの表と同じく削除させない）。
- `#83` の仮の印 `access.user_account.is_admin` は、移行で職種「管理者」に移して消した（既存の利用者には職員を1人ずつ作る）。

### 2.2 `access.staff_role_change`（職種の変更の記録。追記だけ）

申請した管理者（`changed_by`）、適用した日時、変更前後の職種、理由（1〜500文字）と、承認の種類・申請・承認した管理者（#84。`staff-administration.md` 5.4）。職種は、申請の承認を経ないと変わらない。`zero_app` は INSERT・SELECT だけ。同じ組み合わせへの変更は変更ではないので記録しない（二重送信で増えない）。理由は自由入力なので、ログには出さない。

### 2.3 `access.authorization_denial`（拒否の記録。追記だけ）

操作の識別子・利用者・日時・接続元だけ。要求の本文やパスの値（患者IDなど）は入れない。`zero_app` は INSERT・SELECT だけ。

### 2.4 `access.permission_setting`・`access.permission_setting_change`（権限の設定。仮の置き場所）

`tenant-settings.md` 4.1 の `setting_values`・`setting_changes` と同じ形で、区分 Permission の設定だけを置く。設定のモジュール（ADR-0014）ができたら移す（認証の設定 `access.auth_setting` と同じ扱い）。値は jsonb で、DB は型だけを確かめ、意味はアプリが読むときと書くときに確かめる。

### 2.5 `access.user_account` に足した列

`second_factor_enrolled_by`（いまの2つ目の要素の鍵を登録した管理者）、`temporary_issued_by`（いま有効な仮のパスワードを発行した管理者）。7節のなりすましの防止に使う。

## 3. 判断の順（`OperationPolicy`、tenant-settings.md 6.1）

1. 業務画面に進めるセッションで、職種が1つ以上ある（ロック中は職種を足さないので、どの操作も行えない）。
2. 医師だけの操作で、医師の職種がなければ拒んで終える。この段は設定を読まない。通っても許可の理由にはならない。
3. 表（`PermissionTable`。REQ-701 の表をコードの定数にしたもの）で決める。どれかの職種が「○」なら許す。見る操作は「閲」でも許す。「○」がなく「△」の職種を持つときだけ設定を読み、設定がその職種を含めば許す。設定を読めない・保存値が不正なら広げない。
4. 操作ごとの条件と患者単位の認可（口頭指示を出した医師本人だけが追認できる、など。T-F6）は、その操作を作る M3 のチケットで足す。

表にない操作は誰にも許さない。職種は要求ごとに DB から読む（AccessMiddleware がセッションの確認と同じ範囲で読み、認証情報に足す）ので、変更は次の要求から効く。設定は「△」のときだけ、要求とは別の範囲（作業の単位）で読む（読めないときに要求のトランザクションを巻き込まない）。

### 3.1 操作の定義（`Operation`）

`Operation` は「識別子・情報の区分・操作の種類（参照・作成・更新・確定）」の組（NFR-008 の1）。REQ-701 の表の行ごとに書く操作と見る操作（識別子の末尾 `.view`）を定義した。限定つきの欄（「食物アレルギーのみ○」など）は、限定の中身を別の操作（`allergy.record.food` など）に分けた。管理の操作（`staff.roles.update`・`staff.roles.read`・`settings.update`・`settings.read`・`user.credentials.update`、#84 で足した `staff.manage`・`staff.read`・`staff.approve`・`security_review.confirm`、#1599 で足した `record.unfinalized.read_all`）は管理者だけ。M3 以降のモジュールは、`Operation` に操作を、`PermissionTable` に行を足してから `.RequireOperation(Operation.X)` で使う（#85 の受入条件6）。

見る操作（`.view`）は「その行の書く操作の対象を見る」ことだけを表す。許すのはその行で「○」か「閲」の職種で、「×」「―」の欄は拒み、「△」の欄は設定で書く操作を広げたときだけ許す。たとえば看護師は既定では `patient.register.view` を通らない。患者の基本情報を見るといった、行の書く操作と切り離した参照は、`patient.register.view` を流用せず、参照だけの操作と表の行を別に足す。患者の検索・基本情報の閲覧は `patient.basic.read`（医師・看護師・管理栄養士・医事職員が「○」、管理者は「×」。`Operation.cs`・`PermissionTable.cs`、#87、`patients.md` 5節）として定義済み。ほかの参照が要るときも同じ形で足す（臨床安全レビューの申し送り2「見えない項目を『なし』と表示しない」と合わせて扱う）。

エンドポイントは1つの操作を `RequireOperation` で求めるのがふつうで、職種で見える範囲が分かれる口（アレルギーの薬・その他と食物。#89、`docs/specs/patient-background.md` 5.4節）は、挙げた操作のどれか1つを求める `RequireAnyOperation` で受け、範囲の中の確かめ（どの分類を読める・書けるか）を口の中で行う。拒んだときの記録は `RequireOperation` と同じ（記録の操作は最初に挙げたもの）。表の行は足さない。

### 3.2 管理者

管理者は REQ-701 の表の列にない職種で、診療の操作は持たない（確認事項 Q-17 に合わせた推測）。医師で管理者のように複数の職種を持てば、それぞれの範囲の和になる。全職員の確定していない記録の一覧（`record.unfinalized.read_all`。#1599）は、患者に関わる行を返す唯一の管理の操作だが、管理者の職種だけの職員には患者番号だけを返し、氏名・カナ・生年月日・性別は `patient.basic.read` も持つ職員にだけ返す。記録の中身はどの管理者にも返さない（`unfinalized-records.md` 3.4）。

## 4. 医師だけの操作（REQ-701 の2）

`PhysicianOnlyOperations`（コードの定数）：`order.confirm`（処方・検査・処置・病名の確定）、`order.nutrition_request.confirm`、`record.physician.write`、`verbal_order.confirm`、`document.write`（文書の作成・確定・訂正・取消・破棄。#550、`documents.md` 8節）、`record.version.print`（確定した記録の版の印刷。#550、`documents.md` 7.4・8節）。一覧の正本は、要求は REQ-701 の2、実装はコードの定数（`PermissionTable.cs`）で、この節はその写し。検査結果の確認（REQ-604）は REQ-701 の2の一覧にないので入れない（表のとおり医師以外は「×」。tenant-settings.md 11節の6）。

区分 Permission の設定の定義は、起動時に `PermissionSettings.EnsureSafe` が確かめ、違えば起動しない（T-F3）：操作が医師だけの操作でない、表の書く操作にある、候補の職種がその行の「△」の職種に限られる、キーが `staff.` で始まり重ならない、1つの操作を2つの定義が変えない。

設定のAPIが受け付ける値は、重ならない職種の名前の配列で、どの職種もその行の「△」（候補）か「○」（もともとできるので広げない）のもの。受入テストが看護師・医事職員の組をすべての設定に保存できることを求めるため（`staff.patient_registration_roles` では医事職員は「○」）、「○」の職種を含む値も受け付け、広げるのは候補の職種だけにした。

## 5. API

| メソッドとパス | 操作（既定で許す職種） | 入力 | 出力・失敗 |
| --- | --- | --- | --- |
| `PUT /api/admin/staff/{staffId}/roles` | `staff.roles.update`（管理者） | `{ roles: [...], reason, rolesRevision }`。職種は1つ以上・重ならない既知の名前。理由1〜500文字。知らない項目は 400 | #84 から、申請を作って 202（別の管理者の承認で変わる。`staff-administration.md` 6.2）。自分で承認できる医療機関と今と同じ職種は 200 `{ roles, rolesRevision, selfApproval }`。見ている版番号が古ければ 409。見えない職員は 404（別の医療機関も同じ本文）。外した後に使える管理者（`staff-administration.md` 4.2）がいなくなるなら 409 `last-admin`（#84 から、利用停止・無効の管理者と、パスワードか2つ目の要素のない管理者は数えない）。ロックの後に、操作した人が使える管理者でないかセッションが終わっていれば 403 `not-allowed` で拒否を記録する |
| `GET /api/admin/staff/{staffId}/roles/history` | `staff.roles.read`（管理者） | なし | 変更の記録（変更者の利用者ID、日時、前後、理由）。見えなければ 404 |
| `GET /api/admin/staff-changes`・`…/{id}`・`POST …/{id}/approve`・`…/reject`・`…/withdraw`・`GET`・`PUT /api/admin/approval-policy` | `staff.read`・`staff.approve`・`staff.manage`（管理者） | 権限の変更の申請・承認・却下・取り下げと、兼務（#84 の実装B） | `staff-administration.md` 4.3・4.4・6節・21.2 |
| `POST /api/admin/staff` | `staff.manage`（管理者） | `{ userId, displayName, roles, reason, requestId }`。職員の登録（#84 の実装C）。職種は、別の管理者の承認で付く | `staff-administration.md` 6.2〜6.4・21.3・21.4 |
| `POST /api/admin/staff/{staffId}/usage`・`GET …/usage/history` | `staff.manage`・`staff.read`（管理者） | 利用停止・解除・無効化と履歴（#84） | `staff-administration.md` 6.2〜6.4・21.1 |
| `GET /api/admin/unfinalized-records` | `record.unfinalized.read_all`（管理者） | なし | 全職員の確定していない記録の一覧（#1599）。自分の分 `GET /api/unfinalized-records` と件数 `…/count` は、書く権限のどちらか（`record.physician.write`・`record.nutrition.write`）で通す。`unfinalized-records.md` 6節 |
| `GET /api/settings` | `settings.read`（管理者） | なし | 権限の設定ごとに、キー・操作・候補・既定値・有効な値・出どころ・revision。ほかのモジュールの設定と `auth.*`（範囲の `min`・`max` つき）も並べる |
| `PUT /api/settings/{key}` | `settings.update`（管理者） | `{ value, useDefault, expectedRevision, reason }`（tenant-settings.md 8節） | 定義にないキーは 404（医師だけの操作を広げるキーはない）。値・理由の不正は 400。revision の食い違い（二重送信を含む）は 409 といまの値。権限の設定は申請になり、別の管理者が承認するまで変わらない（202 と申請の ID。兼務を許した医療機関だけは、すぐ適用して 200。#84 の実装F、`staff-administration.md` 5.9・11.3）。同時の変更は職員の操作の勧告ロックで1つずつにし、後の要求は 409。`auth.*` は1人で変えられ（200）、前後と理由が `access.auth_setting_change` に残る |
| `GET /api/settings/security-review/diff` | `settings.read` と `staff.read`（管理者） | なし | 安全設定と職種の、前回確かめた時点との差（#84 の実装F）。`staff-administration.md` 11.2・21.7 |
| `POST /api/settings/security-review` | `security_review.confirm`（管理者） | `{ snapshotHash }` | 差の一覧で見た写しを確かめたと残す。今の写しと違えば 409 `snapshot-changed` |

職種を空にして無権限にする操作は、このAPIでは受け付けない（利用停止と無効化は `POST …/usage`。#84）。職種の変更は、どれも申請と決定の組で行う（NFR-009、ADR-0065。#84 の実装B）。別の管理者が承認するまで職種は変わらず、変わったときは 2.2 の記録に残る。申請した管理者が自分で承認できるのは、兼務を許した医療機関だけで、その範囲は `staff-administration.md` 4.4 の表で決まる（ほかに数える管理者がいる間は、管理者の職種の付け外しと、自分に医師・管理者の職種を付けることは、兼務を許していても別の管理者の承認が要る）。

`NotFoundResults.NotFound()`（Kernel）は、要求ごとの追跡ID（traceId）を含まない固定の本文にした。別の医療機関の職員を指したときと存在しない職員を指したときで、本文が1バイトも変わらないようにするため（受入テストが本文の完全一致を求める）。

## 6. 拒否の記録（REQ-701 の5）

`IAuthorizationMiddlewareResultHandler`（`OperationDenialRecorder`）が、操作の要件で 403 になった要求を 2.3 に記録してから既定の応答を返す。記録の書き込みには、要求の取り消しの合図（`RequestAborted`）を渡さず、10秒の上限だけを付ける（送ってすぐ接続を切って、記録を残さずに権限を探らせない。PR #125 のコードレビュー 推奨1）。記録の医療機関は認証済みの利用者の所属（Cookie とサーバーのセッション）から決め、要求の値から決めない。記録に失敗しても拒むことは変えず、ログには操作の識別子と利用者の内部IDだけを出す。認証していない要求（401）とロック中（業務画面に進めるセッションでない）は記録しない。

## 7. 管理者1人でのなりすまし（authentication.md 9節、#85・#121 の申し送り）

管理者は、パスワードの再設定で仮の値を、2つ目の要素の登録で新しい鍵を受け取る。同じ管理者が同じ利用者の両方を持つ状態を作らせない。

- 再設定：いまの2つ目の要素の鍵をこの管理者が登録していれば 409（別の管理者が行う）。
- 2つ目の要素の登録：いま有効な仮のパスワードをこの管理者が発行していれば 409。
- 「別の管理者」は、管理者の職種があって無効でない人を数える（利用停止の人も数える。1人の管理者が、もう1人を止めて歯止めを外せないようにするため。#84）。
- 管理者が自分自身に行うことは、#84 から 409 `self-target` で断る。
- **管理者が1人しかいない医療機関では止めない**（別の管理者がいないため）。#121 の仮の方針（監査を条件に受け入れる）に従い、どちらの操作も操作した管理者つきで `access.auth_event` に残る（#86 で監査ログの連鎖に移す）。利用者への通知は作っていない（通知の仕組みがない）。#121 の答え次第で見直す。
  - #274（医療機関の書き出しの取り込み）でも、この判定と「別の管理者」の数え方は変えない（`docs/specs/tenant-export.md` 6.3.3）。取り込んだ管理者は、全員を運用者のコマンド `--reissue-imported-admin` で本人と一緒に戻し、管理者のアカウントと人が1対1のまま始める。取り込んだ医療機関でも、まだ戻っていない管理者は今までどおり「別の管理者」に数えられる。
- 再設定と2つ目の要素の登録は、どちらも対象の利用者の行をロック（`SELECT … FOR UPDATE`）してから行を読み直し、判定する。同じ管理者が2つを同時に送っても、後の要求は先の要求が確定した値を見るので、片方だけが通る（PR #125 のレビュー S-1。試験 `NFR006_1_the_same_admin_sending_the_reset_and_the_enrolment_at_once_gets_only_one_of_them`）。

### 7.1 ほかの管理者を外して1人になる道は、承認で塞いだ（#84 の実装B）

防止は「いま、ほかに管理者の職種を持つ職員がいるか」で入り切りする。#84 の実装Bより前は、管理者Aが1人で管理者Bから管理者の職種を外し、その後に同じ利用者の2つ目の要素の登録とパスワードの再設定の両方を行えた（PR #125 のセキュリティレビュー S-2・コードレビュー 推奨2）。

実装Bから、管理者の職種を付ける・外す変更、管理者の無効化・戻し、自分への医師の職種の付与は申請になり、別の管理者が承認するまで効かない（`staff-administration.md` 4.2・4.4節）。上の手順の1で止まることを、試験 `NFR006_1_NFR009_1_an_admin_cannot_remove_the_other_admins_role_alone_and_so_cannot_do_both_the_enrolment_and_the_reset`（`AuthorizationImplementationTests`）が確かめている。

残る限界は `staff-administration.md` 17節（管理者が1人の医療機関、兼務を許した医療機関、管理者2人が示し合わせた場合）と、`docs/requirements/hazards.md` の HZ-803。見つけ方として、監査ログの条件による抽出 `reset_and_enrol`（同じ管理者が、同じ利用者の再設定と2つ目の要素の登録・再登録の両方を行った記録を拾う。値を持たない固定の条件。`docs/specs/audit-integrity-chain.md` 12節）は、そのまま使う。

## 8. 受入テスト（PR #125）の仮定のうち、採ったもの

- APIのパスと本文の形（5節）は、仮定のとおり。
- 操作の識別子は受入テストの表の写しの識別子と同じ。見る操作は末尾 `.view`。
- 職種の識別子は `physician`・`nurse`・`dietitian`・`clerk`・`admin`。
- 職種の変更で空の一覧は 400（仮定：職種は1つ以上）。同じ内容の2回目は変更として記録しない。
- 拒否の記録・職種の変更の記録の置き場所は 2.2・2.3（#86 の監査の形ができたら移す）。
- 職員の作成は、職員を登録するAPI（#84）ができるまで、運用者のコマンドと同じ所有者の経路を使う。

## 9. 試験

- 受入テスト（qa）：`tests/Zero.Api.Tests/Authorization/` の `OperationTableTests`・`PhysicianOnlyTests`・`RoleChangeAndDenialTests`・`LeastPrivilegeAndIsolationTests`・`ClientRequirementsTests`。
- 実装担当が足したもの：`AuthorizationImplementationTests`（T-F2 の判断の部品の単体試験、T-F3 の起動時の検査、なりすましの防止とその同時送信・7.1 の限界、最後の管理者、DB の CHECK と `zero_app` の権限（表と列の両方）、「×」の欄の見る操作、設定の二重送信・既定値に戻す・理由なし、セッションの権限とロック中）、`DenialRecordOnAbortedRequestTests`（要求が取り消されても拒否が記録に残る）、`StaffMigrationTests`（is_admin を職種に移す移行）、`TenantIsolation/AuthorizationCases.cs`（追加したエンドポイントの分離の事例）。

## 10. 未決・後続

- T-F6（医師でもほかの条件で拒む：口頭指示の追認は指示した医師だけ、患者単位の認可）：M3 の指示・記録のチケットで、3節の4段目に足す。
- 画面：#84 の残り（実装G）。設計は `staff-administration.md` 21節（ADR-0065）。
- 拒否の記録・職種の変更・権限の設定の変更を監査ログ（連鎖）に積む：#86。
- 設定のモジュール（ADR-0014）ができたら、2.4 と `/api/settings` を移す。
- `PhysicianOnlyOperations`・`PermissionTable`（`PermissionTable.cs`）と `Operation.cs` のファイルを関門のファイルの一覧に入れるか（tenant-settings.md 11節の8、PR #125 のセキュリティレビュー R-2）：基盤担当と PM への提案のまま（関門の変更なので、このPRでは触れない）。
- 拒否の記録 `access.authorization_denial` は、ログインした利用者なら 403 になる要求を繰り返すだけで行を増やせる。#86 で監査ログに移すときに、保存の期間か回数の上限を決める（PR #125 のセキュリティレビュー R-3）。
- 画面の出し分けに渡す `permissions` は、設定を読まずに決まる操作の名前と `access.admin` だけ（「△」で広げた操作は入らない）。画面がこれを使い始めるときに見直す。
