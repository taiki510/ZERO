# 職員の管理：登録・利用の停止と無効化・権限の申請と承認・棚卸し・安全設定の差

- 状態：提案（#84。実装前の設計メモ）
- 要求：NFR-007・009・010・013（`docs/requirements/non-functional.md`）、REQ-701・703・704、NFR-015 の1
- 判断の記録：ADR-0065（権限の変更の承認と、「別の管理者」の数え方）
- 前提：`authorization.md`（以下「認可メモ」）、`authentication.md`（「認証メモ」）、`tenant-settings.md`（「設定メモ」）、`tenant-export.md`（「書き出しメモ」）、ADR-0012・0013・0015・0016・0018・0028
- モジュール：Access（中心）。Audit（操作の符号、照合の口）、Kernel（設定の一覧の口）、BillingLink（設定の一覧、医師コードの対応づけの条件）、Orders・CareSupport（試験だけ）、`src/Zero.Api`（運用者のコマンド、書き出しの形の版）

## 1. 目的と利用場面

職員が入る・辞める・役割が変わるときに、ZERO を使える人とできることを、記録を残して変えられるようにする。1人の管理者（または乗っ取られた管理者のアカウント）だけでは、医師になりすますことも、ほかの管理者を外して歯止めを消すこともできないようにする。

| 場面 | 使う人・頻度 | 状況 |
| --- | --- | --- |
| 新しい職員を登録し、職種を付け、最初のログインまで進める | 管理者。年に数回 | 本人がそばにいる。急がないが、当日の朝に気づくことがある |
| 職種の変更・管理者の交代を申請し、別の管理者が承認する | 管理者2人 | 別々の時刻・端末で行う |
| 退職した職員を止め、無効にする | 管理者 | 当日中（止めるのが先。無効にするのは後でもよい） |
| 乗っ取り・端末の紛失に気づき、すぐ止める | 管理者1人 | 急ぐ。別の管理者がいないことがある |
| 診療の開始前に、医師がロックで入れない | 管理者、いなければ運用者 | 急ぐ。患者が待っている |
| 使える人の一覧と、前回から変わった設定を見直す | 管理者。半年〜年に1回程度【推測】 | 急がない。一覧を印刷・保存することがある |

「運用者」は、ZERO を動かす側で、サーバーと所有者のDBの接続を持つ人をいう。

## 2. 受入条件との対応

### 2.1 要求

| 受入条件 | この設計 |
| --- | --- |
| NFR-007 の1：利用者IDは職員に結びつかないと作れない | 6.2 の登録は利用者と職員を同じトランザクションで作る。DB でも、職員のない利用者のコミットを拒む（5.7） |
| NFR-007 の2：退職扱いでログインできず、有効なセッションも失効する | 利用状態 `disabled`（4.1）。急ぐときは `suspended`。どちらも同じトランザクションでセッションを終える（7.3） |
| NFR-007 の3：一覧（所属・職種・権限・最終ログイン・有効無効）を出力できる | 10.1・10.2 |
| NFR-007 の4：無効にした利用者IDは削除せず残る | 行を消さない。アプリの権限に DELETE がない。同じ利用者IDは作り直せない |
| NFR-009 の1：申請者・承認者・日時・変更前後を記録する | 5.3〜5.5 |
| NFR-009 の2：承認者を記録しないまま変更できない。兼務は医療機関が設定する | 職種と権限の設定を変える道は申請の承認だけ（4.3、11.3）。DB の CHECK と、決定への外部キー（5.4、5.9）。兼務は 4.4 |
| NFR-010 の1：共通の管理者アカウントが残らない | 既定のアカウントを作らない（今もない）。共有を思わせる利用者IDを登録で拒み（6.2）、すでにあるものは一覧に印を出す（10.1） |
| NFR-010 の2：管理者権限の種類ごとに、持つ利用者の一覧 | 10.3 |
| NFR-010 の3：操作した個人が監査ログでわかる | 13節。申請・承認・適用のそれぞれに個人を残す |
| NFR-013 の1：変更者・日時・前後の値が残る | 監査ログと、中身を持つ追記だけの表の組（REQ-704 の2、認可メモの今の形）。記録のない `auth.*` の設定にも足す（11.1） |
| NFR-013 の2：今の安全設定と、前回確かめた時点との差 | 11.2 |

### 2.2 チケットの追記とコメント

| 出どころ | 内容 | 扱い |
| --- | --- | --- |
| 本文【PM追記】1 | 管理者の職種の付け外しと、自分への医師・管理者の付与は、別の管理者の承認を要する | 入れる（4.4 の「守る変更」） |
| 本文【PM追記】2 | 限界の試験 `NFR006_1_limit_an_admin_who_removes_the_other_admins_role_…` を「止まる」側に書き換える | 実装B（21節）の受入条件 |
| 本文【PM追記】3、#121 | 管理者による再設定の、本人への知らせ | 入れる（9節、実装E） |
| PR #125 のレビュー | ほかの管理者を外す変更を単純に禁止しない | 1人で「利用停止」にでき、歯止めの数は減らない（4.2） |
| PR #125 のレビュー | 医師の職種を付けたことを、ほかの管理者か本人に知らせる | 入れる（9節） |
| コメント1 | 唯一の有効な管理者を無効化・降格できない。復旧の道 | 4.2 の不変条件1、12節 |
| コメント2 | 再設定なしのロックの解除、接続元ごとの回数制限 | **#146 で実装済み**。残る画面は実装G |
| 全体スキャン #150 F2 の1 | ほかの管理者全員を外すと歯止めが外れる | 4.2 の不変条件2 |
| 同 F2 の2 | 自分を対象にした再設定・2つ目の要素の登録に本人確認がない | 自分を対象にできなくする（8.1）。**今のまま悪用できる欠陥なので、最初の実装Aに入れる** |
| #162 の申し送り | 攻撃が続いて誰も入れないとき、運用者のコマンドで解除する | 入れる（12節、実装D）。非常時用アカウント（#63、OQ-08）は M4 まで決めないので、ここでは作らない |
| 認証メモ 9節・7.5 | 唯一の管理者の復旧、2つ目の要素の再登録の本人確認の記録 | 12節、8.2 |
| 設定メモ 5.2・5.3・11節の5 | 兼務の値、差の一覧、権限の設定を広げる変更の承認 | 4.4、11節 |
| 検査結果の確認メモ（LV-10） | 使っていない医師を `reviewerActive=false` にする | 実装A（15節） |
| 継続管理メモ・`care.md` | 担当が無効の判定 | 口は実装Aで用意する。CareSupport の表示は別のチケット（22節の2） |

## 3. 比べた案

### 3.1 権限の変更の通し方

| 案 | 評価 |
| --- | --- |
| a. 今の即時の変更に、承認者の欄を足す | 別の人が承認した証拠にならない。1人で他人の名前を書ける |
| b. 危ない変更だけを申請にする | NFR-009 の2（すべてに承認者）を満たさない。道が2つでき、片方の確かめが抜けやすい |
| **c. すべての変更を申請と決定の組で表し、同じ人が承認してよいかだけを規則で決める** | 採る。適用の処理が1か所になる。兼務なら1回の操作で両方の行を作るので、手間は増えない |

### 3.2 管理者を急いで止める方法

| 案 | 評価 |
| --- | --- |
| a. 管理者の無効化も1人で即時 | 乗っ取った側が先にほかの管理者を消し、歯止めが外れる（F2 の1） |
| b. 管理者を止めるときは必ず承認を待つ | 管理者が2人の診療所では、乗っ取られた管理者を止められない |
| **c. 「利用停止」は1人で即時。ただし「別の管理者」には数え続ける。数から外れる無効化・降格は別の管理者の承認** | 採る。止める側が先なら乗っ取りが止まる。乗っ取った側が先でも、締め出しまでで、なりすましはできない。締め出しは運用者が戻す（12節） |

### 3.3 利用状態の置き場所

| 案 | 評価 |
| --- | --- |
| a. 履歴だけを持ち、今の状態は最後の行から読む | ログインの照会（3つの失敗で同じ文の並びを保つ、認証メモ 12.7節）に結合が増える |
| b. 既にある `credential_status` に値を足す | 「資格情報がそろっているか」と「使ってよい人か」は別のこと。混ぜると、無効の人への再設定で有効に戻る道ができる |
| **c. `user_account` に別の列を足し、履歴を追記だけの表に持つ** | 採る。ログインと停止が同じ行のロックで順番になる（7.3）。`staff.roles` と `staff_role_change` の組と同じ形 |

## 4. 状態と規則

### 4.1 利用状態

| 状態 | 意味 | ログイン | 新しい担当・確認者の候補 | 「別の管理者」に数える |
| --- | --- | --- | --- | --- |
| `active` 有効 | 使ってよい | できる（資格情報がそろっていれば） | 出す | 数える |
| `suspended` 利用停止 | 一時的に止めた（紛失・乗っ取りの疑い、長い休み） | できない | 出さない | **数える** |
| `disabled` 無効 | 退職など。もう使わない | できない | 出さない | 数えない |

移り変わりと要る承認。表にない移り変わり（`disabled`→`suspended`、同じ状態）は作らない。

| 移り変わり | 管理者の職種がない職員 | 管理者の職種がある職員 |
| --- | --- | --- |
| `active`→`suspended` | 管理者1人、即時 | 管理者1人、即時 |
| `suspended`→`active` | 管理者1人、即時 | 管理者1人、即時 |
| `suspended`→`disabled` | 管理者1人、即時 | 申請と承認（守る変更） |
| `active`→`disabled` | できない（409 `suspend-first`。先に停止する） | 申請と承認（守る変更） |
| `disabled`→`active` | 申請と承認 | 申請と承認（守る変更） |

- 止める・無効にすることは、職種を変えないので「権限の変更」に数えない。承認を待たせると、退職者や乗っ取られた人が使い続ける害の方が大きい。理由と操作した人は必ず残す。
- 停止の解除を1人でできるようにするのは、診療中の医師を誤って止めたときにすぐ戻すため。職種は前に承認されたもののままで、増えない。
- **1人で無効にするには、必ず停止を経る。** 無効は1人では戻せない。行の取り違えや「停止」との押し違いを、1人で戻せる停止の段階で気づけるようにする（止められた本人がすぐ気づく）。退職の当日は停止だけで足り（ログインもセッションも止まる）、無効にするのは後でもよい。比べた案の「無効にした後の数分だけ1人で戻せる」は、時刻で変わる規則が増え、気づくのが遅れると戻せないので採らない。
- それでも誤って無効まで進め、承認できる管理者がいないときは、運用者が `--reactivate-user`・`--recover-admin` で戻す（12節）。運用者のコマンドは、上の表の承認の代わりになり、監査と履歴に `operator` と残る。
- **戻すのは、本人がまた働くときだけにする。** 残った仕事を片付けるために、ほかの人が退職した人のアカウントを使うことは、誰がいつ確定したかを偽ることになる（15節）。
- 自分を停止することはできない（409 `self-target`）。自分の無効化は申請できる（辞める管理者が自分で出し、残る管理者が承認する）。
- 職種と資格情報は、停止・無効化で消さない。過去の記録に「その時点の職種」を表示し続ける。

### 4.2 不変条件

「使える管理者」＝管理者の職種があり、`active` で、`credential_status = 'active'`、パスワードと2つ目の要素の鍵の両方があり、**仮のパスワードのままなら、その期限が切れていない**（HZ-804。2026-12-26 の決定）。
「数える管理者」＝管理者の職種があり、`disabled` でなく、`credential_status <> 'not_issued'`。

1. **使える管理者がいつも1人以上いる。** 停止・無効化・降格は、適用した後に0人になるなら 409 `last-admin`。
   - 鍵の有無まで見るのは、2つ目の要素を外された管理者しか残らないと、誰も入れず、誰も戻せないため。
2. **1人の管理者の操作だけでは、その人以外の「数える管理者」を減らせない。** 減らす道は降格と無効化だけで、どちらも守る変更にする。
3. **職種は、申請の承認を経ないと変わらない。**
4. **停止・無効の利用者に、有効なセッションがない。**
5. **今の状態と、履歴の最後の行の「後」の値が一致する。**
6. **一度承認できなくなった申請は、二度と承認できる状態に戻らない。** 期限切れと、増える一方の版番号の比べだけで決めるので、停止を解いても戻らない（4.3）。
   - ここでいう「承認できなくなった」は、4.3 の状態（決定済み・`expired`・`stale`・`requester_changed`）をいう。承認待ちのまま、今の値で承認を断る理由（6.5 の `last_admin`・`staff_disabled`・`own_request`）は含まない。例：職種の申請が残ったまま対象を無効にし、7日の期限のうちに戻すと、その申請はまた承認できる。承認には、そのときも 4.4 の決まりがかかる（残る危険は HZ-806）。

`AnotherAdminExistsAsync`（再設定と2つ目の要素の登録を同じ管理者が行うのを止める歯止め）は、「自分以外の数える管理者がいるか」に変える。

- 未発行（`not_issued`）を数えないのは、唯一の管理者が2人目を作るとき、2人目自身を「別の管理者」に数えると、その人に資格情報を渡せず行き詰まるため。未発行に戻る道は作らないので、数を減らす道にはならない。
- 取り込み後の再発行待ち（`awaiting_reissue`）は今と同じく数える。
- 仮のパスワードの期限が切れた管理者は、ログインできないので「使える管理者」に数えない（数えると、その人だけを残す降格・停止が通り、誰も入れなくなる）。「数える管理者」には数え続ける（外すと、再設定して24時間待つだけで、1人の管理者が「別の管理者」をいないことにできる）。期限は、判定するときの時刻で見る。

### 4.3 申請の種類と状態

| 種類 `kind` | 対象 | 申請のときに写す「前」 | 承認で行うこと |
| --- | --- | --- | --- |
| `roles` | 職員 | 職種と職種の版番号 | 職種を差し替える |
| `disable` | 管理者の職種がある職員 | 職種と版番号、利用状態の版番号 | `disabled` にし、セッションを終える |
| `reactivate` | 無効の職員 | 同上 | `active` に戻す。資格情報はそのまま（要れば再設定） |
| `self_approval` | 医療機関 | 兼務の値の版番号 | 兼務を `true` にする |
| `permission_setting` | 権限の設定（`permission_setting` の1つ） | 設定の `revision` と値 | 設定の値を変える（11.3） |

申請の状態は列に持たず、読むときに上から順に決める。

| 順 | 条件 | 状態 | できること |
| --- | --- | --- | --- |
| 1 | 決定の行がある | `approved`・`rejected`・`withdrawn` | なし |
| 2 | 申請から7日たった | `expired` | なし（出し直す） |
| 3 | 「前」の版番号が今と違う（利用状態の比べ方は下） | `stale` 前提が変わった | 取り下げ・却下だけ |
| 4 | 申請の後に、申請者の利用状態・職種・資格情報のどれかが一度でも変わった（申請に写した3つの版番号が今と違う） | `requester_changed` | 取り下げ・却下だけ |
| 5 | それ以外 | `pending` 承認待ち | 承認・却下・取り下げ |

- 4を置くのは、乗っ取られた管理者が出した申請を、その人を止めた後に承認してしまわないため。**「今、使える管理者か」では決めない。** それだと、停止して資格情報を替え、停止を解いた（正しい復旧の）後に、乗っ取った側の申請が復旧した本人の申請として承認待ちに戻る。版番号は増えるだけなので、一度 `requester_changed` になった申請は戻らない。
- 停止せずに資格情報だけを替えた場合（ほかの管理者・運用者による再設定、2つ目の要素の登録・再登録・解除、本人のパスワードの変更）も同じ扱いにする。どれも、乗っ取りに気づいた人が最初に行う操作であり、機種変更などの普通の理由だったときの害は、申請の出し直しだけで済む。
- 申請したときに使える管理者で、3つの版番号が同じなら、今も使える管理者である。
- 利用状態は、申請の版番号より後に「無効にした・無効から戻した」行があるときだけ「違う」とする。停止と解除だけなら変わったことにしない。無効化を申請した後に、その人を急いで停止しても、申請を出し直さずに済ませるため。これは対象の話で、対象が申請者本人（自分の無効化）なら、停止した時点で4に当たる。
- 期限の7日は定数にする。忘れられた申請が、事情が変わった後に承認されるのを防ぐ。
- 承認できるのは、申請者以外の使える管理者。**対象の本人が承認してもよい**（申請者が別にいるので、2人が関わる。管理者が2人の診療所で、一方の無効化や降格ができなくなるのを防ぐ）。
- 却下はどの管理者でも、取り下げは申請者だけ。

### 4.4 兼務（申請と承認を同じ人が行うこと）

医療機関ごとの値で、既定は `false`。「守る変更」は次の5つとする。

1. 管理者の職種を付ける・外す（相手が誰でも）
2. 自分に医師・管理者の職種を付ける
3. 管理者の職種がある職員を無効にする
4. 管理者の職種がある職員を、無効から戻す
5. 兼務を `true` にする

| 兼務 | 自分以外の「数える管理者」 | 守る変更 1〜4 | 守る変更 5 | そのほかの申請 |
| --- | --- | --- | --- | --- |
| `false` | いる | 別の管理者 | 別の管理者 | 別の管理者 |
| `false` | いない | 承認できる人がいない（運用者が12節で兼務を許す） | 同左 | 同左 |
| `true` | いる | **別の管理者** | （すでに `true`） | 自分で承認できる |
| `true` | いない | 自分で承認できる | （すでに `true`） | 自分で承認できる |

- 自分で承認できるときは、申請と承認を1回の操作で行い、申請・決定・履歴の3つの行を同じトランザクションで作る。承認の種類は `self`。
- `true`→`false` は管理者1人でできる。
- 兼務を1人の管理者が画面や API から `true` にする道は作らない。管理者が1人の医療機関では、運用者がコマンドで `true` にする。設定メモ 5.2 は「医療機関を作るときだけ」としていたが、**「数える管理者が1人だけで、その人が使えるとき」に広げる**。後から管理者が1人になった診療所（もう1人の死亡・急な退職）が、職員を1人も増やせなくなるため。
- 条件を「使える管理者が1人」にしない。使える管理者は、停止や2つ目の要素の解除で、1人の管理者が即時に減らせる。それを条件にすると、乗っ取った側がもう1人を止めてから運用者に頼み、二人の承認を外せる。停止した人も数え続ける決まり（不変条件2）を、ここにも当てる。もう1人が本当に戻らないなら、先に `--disable-user` で無効を確定してから許す。
- 管理者が2人以上に戻っても、兼務は自動では `false` に戻さない（守る変更は別の管理者の承認を要するまま）。差の一覧と画面の常時の表示で気づけるようにする。
- 兼務が `true` の間は、職員の管理・申請・差の一覧の応答に `selfApproval: true` を入れ、画面は常に出す。

## 5. データモデル（スキーマ `access`）

どの表も `tenant_id` を持ち、`EnableTenantIsolation`（FORCE つきの行単位のセキュリティ）と共通の絞り込みを付ける。参照は `(tenant_id, id)` の複合の外部キーで、RESTRICT にする。追記だけの表は、アプリの利用者に SELECT・INSERT だけを与える。

### 5.1 `user_account` に足す列

| 列 | 型 | 制約 |
| --- | --- | --- |
| `usage_status` | text NOT NULL DEFAULT `'active'` | `active`・`suspended`・`disabled` |
| `usage_revision` | integer NOT NULL DEFAULT 0 | ≥ 0。変えるたびに1つ増やす |
| `credential_revision` | integer NOT NULL DEFAULT 0 | ≥ 0。再設定、2つ目の要素の登録・再登録・解除、本人のパスワードの変更、運用者のコマンドによる再発行のたびに1つ増やす（4.3 の順4）。取り込みでは、資格情報を消すので、書き出しの値に1を足して入れる（14節）。ログインのときのハッシュ値の作り直しとロックでは増やさない |
| `last_login_at` | timestamptz NULL | ログインの成功で書く。移行では `auth_event` の最後の成功から埋める |

`credential_status` に `not_issued`（登録したが、パスワードと鍵がまだそろっていない）を足す。`awaiting_reissue` を使い回さない。使い回すと、`--reissue-imported-admin`（取り込みでしか成功しない約束）が普通の医療機関で使える。`password_hash` が NULL でよいのは `awaiting_reissue` と `not_issued` のときだけにする。

### 5.2 `staff` に足す列

| 列 | 型 | 制約 |
| --- | --- | --- |
| `roles_revision` | integer NOT NULL DEFAULT 0 | 職種の変更のたびに1つ増やす。移行では、今ある変更の行数で埋める |
| `registered_by` | uuid NULL → 利用者 | API で登録した人。取り込みでは書き出しの値を入れる。運用者が作った人と、この列より前の人は NULL |
| `register_request_id` | uuid NULL | `(tenant_id, register_request_id)` で一意。CHECK：`register_request_id` があれば `registered_by` もある（片向き。書き出さないので、取り込んだ人は `registered_by` だけを持つ。14節） |

### 5.3 `staff_change_request`（申請。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | uuid | 主キーは `(tenant_id, id)` |
| `kind` | text | 4.3 の5つ |
| `staff_id` | uuid NULL → 職員 | |
| `base_roles`・`base_roles_revision` | text[]・integer NULL | |
| `base_usage_revision` | integer NULL | |
| `requested_roles` | text[] NULL | |
| `setting_key`・`base_setting_revision`・`base_setting_value`・`requested_setting_value` | text・integer・jsonb・jsonb NULL | |
| `base_policy_revision` | integer NULL | |
| `reason` | text NOT NULL | 前後の空白を除いて1〜500文字 |
| `requester_usage_revision`・`requester_roles_revision`・`requester_credential_revision` | integer NOT NULL | ≥ 0。申請したときの、申請者の3つの版番号（4.3 の順4） |
| `requested_by`・`requested_at`・`expires_at` | uuid・timestamptz・timestamptz NOT NULL | `expires_at > requested_at` |

種類ごとの CHECK を、列の有無を `IS NULL`・`IS NOT NULL` で全部書く（NULL で素通りさせない）。

| `kind` | 必ずある列 | そのほかの条件 |
| --- | --- | --- |
| `roles` | `staff_id`・`base_roles`・`base_roles_revision`・`requested_roles` | `cardinality(requested_roles) >= 1`、並べ替えた前後が違う |
| `disable`・`reactivate` | `staff_id`・`base_roles`・`base_roles_revision`・`base_usage_revision` | |
| `self_approval` | `base_policy_revision` | |
| `permission_setting` | `setting_key`・`base_setting_revision`・`requested_setting_value` | `base_setting_value` は NULL でよい（既定値のとき） |

表に書いていない列は、その種類では必ず NULL とする。

### 5.4 `staff_change_decision`（決定。追記だけ）と `staff_role_change` に足す列

`staff_change_decision`：主キー `(tenant_id, change_request_id)`。**1つの申請に決定は1つだけ**を、この主キーで守る。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `outcome` | text | `approved`・`rejected`・`withdrawn` |
| `requested_by` | uuid NOT NULL | 申請の写し。`(tenant_id, change_request_id, requested_by)` の外部キーで申請と一致させる（申請の側に同じ3列の一意の索引を置く） |
| `decided_by`・`decided_at` | uuid・timestamptz NOT NULL | |
| `approval_kind` | text NULL | `other_admin`・`self` |
| `reason` | text NULL | 却下は必須（1〜500文字）、ほかは NULL |

CHECK：`approved` なら `approval_kind` が NOT NULL で、ほかは NULL。`other_admin` なら `decided_by <> requested_by`、`self` なら `decided_by = requested_by`。`withdrawn` なら `decided_by = requested_by`。

`staff_role_change` に `change_request_id` uuid NULL・`approved_by` uuid NULL・`approval_kind` text NOT NULL を足す。

| `approval_kind` | `change_request_id` | `approved_by` |
| --- | --- | --- |
| `other_admin` | NOT NULL | NOT NULL、`changed_by` と違う |
| `self` | NOT NULL | NOT NULL、`changed_by` と同じ |
| `before_approval`（この仕組みより前の行） | NULL | NULL |

- **履歴の承認を、実際の決定に外部キーで結ぶ。** `(tenant_id, change_request_id, approved_by, approval_kind)` → `staff_change_decision (tenant_id, change_request_id, decided_by, approval_kind)`（参照先に同じ4列の一意の索引を置く）。決定の `approval_kind` は承認のときだけ値を持つので、却下・取り下げ・決定のない申請や、決めた人と違う `approved_by` を指す行は入らない。あわせて `(tenant_id, change_request_id, changed_by)` → `staff_change_request (tenant_id, id, requested_by)` で、申請者も結ぶ。
- この2つの外部キーは、承認を持つ4つの履歴の表（`staff_role_change`・`user_usage_change`・`approval_policy_change`・`permission_setting_change`）のすべてに置く。`change_request_id` が NULL の行には効かないので、NULL でよい場合は、それぞれの表の CHECK で限る。
- 決定の `approval_kind` は NULL になれるので、EF Core の代替キー（NULL を許さない）では参照先を表せない。4列の一意の制約と、そこへの外部キーは移行の SQL で作り、エンティティに一文残す。
- 申請の種類・対象・求めた値が履歴と同じことは、DB では縛らず、適用の関数を1つにして守り、試験で確かめる（SA-11）。
- `changed_by` は**申請者**、`approved_by` は承認者、`changed_at` は適用した時刻とする。今の履歴の `changedBy` の意味（変えようと決めた人）が変わらない。
- 移行で今ある行を `before_approval` にした後、既定値を外す。追記だけを守るトリガーを止めて直す場合は、移行の前の版に行を入れて当てる試験と、移行の後もトリガーで拒まれる試験を置く。
- `before_approval` の新しい行は、表の所有者以外からの INSERT をトリガーで拒む。ただし、まだ有効にしていない医療機関（`tenancy.tenant.status = 'inactive'`）には入れられる：取り込みは所有者でなく実行用の利用者で書くため（21.2）。
- `(tenant_id, change_request_id)` を部分の一意の索引にする（1つの申請で1回だけ適用する）。

### 5.5 `user_usage_change`（利用状態の履歴。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | uuid | 監査の対象にする（11.2 の照合）。並びは `revision` で決める |
| `user_id` | uuid NOT NULL → 利用者 | |
| `revision` | integer NOT NULL | 適用後の `usage_revision`。`(tenant_id, user_id, revision)` で一意 |
| `status_before`・`status_after` | text NOT NULL | 4.1 の移り変わりの5組だけを許す CHECK |
| `actor_kind`・`changed_by` | text・uuid NULL | `user` なら `changed_by` は NOT NULL、`operator` なら NULL |
| `approval_kind` | text NOT NULL | `not_required`・`other_admin`・`self`・`operator` |
| `change_request_id`・`approved_by` | uuid NULL | `other_admin`・`self` のときだけ両方 NOT NULL。同じ人かどうかの条件は 5.4 と同じ |
| `reason`・`changed_at` | text・timestamptz NOT NULL | 理由は1〜500文字 |

`actor_kind = 'operator'` と `approval_kind = 'operator'` は必ず組にする。`not_required` を許すのは `active`→`suspended`・`suspended`→`active`・`suspended`→`disabled` の3組だけで、`active`→`disabled` と `disabled`→`active` には許さない（CHECK。4.1）。管理者の職種がある人の `suspended`→`disabled` に承認が要ることは、職種が別の表にあるので DB では縛らず、アプリが守る（SA-12）。決定への外部キーは 5.4 と同じ。

### 5.6 `approval_policy` と `approval_policy_change`

- `approval_policy`：主キー `tenant_id`、`self_approval` boolean、`revision` integer。行がなければ `false`・版0と読む。SELECT・INSERT・UPDATE。
- `approval_policy_change`：追記だけ。`id`（uuid）、前後の値、適用後の版番号、`actor_kind`、`changed_by`、`change_request_id`、`approved_by`、`approval_kind`、理由、時刻。決定への外部キーは 5.4 と同じ。CHECK：後が `true` なら、`other_admin` の承認か `operator` のどちらか（`self`・`not_required` は許さない）。

### 5.7 利用者だけの行を作らせない

`user_account` に、コミットのときに確かめる制約トリガー（DEFERRABLE INITIALLY DEFERRED）を置き、同じ医療機関に対応する `staff` の行がなければ拒む。登録・運用者のコマンド・取り込みは、どれも同じトランザクションで職員も作る。今あるデータについての扱いは 21.4節。

### 5.8 そのほかの表

| 表 | 中身 | 権限 |
| --- | --- | --- |
| `second_factor_change` | 2つ目の要素の登録・再登録・解除：対象、種類、行った人（運用者は NULL）、本人確認の方法（管理者による登録・再登録で必須、1〜200文字）、時刻。鍵は入れない。運用者のコマンドの行は、方法の代わりに 5.10 の行を指す | 追記だけ |
| `user_notice_ack` | 本人が知らせを確かめた記録。主キー `(tenant_id, user_id, item_kind, item_id)` | 追記だけ |
| `auth_setting_change` | 11.1 | 追記だけ |
| `security_review` | 11.2 | 追記だけ |

表を足す実装の PR は、`DatabasePrivilegeManifest`・`DatabasePrivilegeRules`（性格。関門のファイルなので `gate-change-approved` が要る）・`TenantExportTableCatalog`・`AccessModule.AppendOnlyTables`・`docs/operations/information-assets.md` を同じ PR で直す。

### 5.9 `permission_setting_change` に足す列（実装F）

権限の設定（11.3）の変更にも「承認者のない変更は DB で拒む」を当てるため、今ある追記だけの表に、`staff_role_change` と同じ3列を足す。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `change_request_id` | uuid NULL | 部分の一意の索引（1つの申請で1回だけ適用） |
| `approved_by` | uuid NULL → 利用者 | |
| `approval_kind` | text NOT NULL | `other_admin`・`self`・`before_approval`。3列の組の CHECK と、決定・申請への2つの外部キーは 5.4 と同じ |

- 今ある行（実装Fの前に、管理者1人で変えた行も含む）は `before_approval` にし、移行の後は既定値を外す。`before_approval` の新しい行をトリガーで拒むこと、追記だけを守るトリガーを止める移行の試験も、5.4 と同じにする。
- `changed_by` は申請者、`changed_at` は適用した時刻とする。

### 5.10 `operator_account_action`（運用者がアカウントに行ったこと。追記だけ。実装D）

`--unlock-user` と `--recover-admin` の理由を残す表。利用状態が変わらないとき（ロックの解除、有効なままの管理者の復旧）は `user_usage_change` に行を足せず、監査ログには理由を入れない（13節）ので、別の表が要る。1回のコマンドで1行。

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | uuid | 監査の対象にする。空の値を CHECK で拒む |
| `tenant_id`・`user_id` | uuid NOT NULL → 利用者 | 対象の人。`(tenant_id, id, user_id, kind)` で一意（下の外部キーの参照先） |
| `kind` | text NOT NULL | `unlocked`（`--unlock-user`）・`recovered`（`--recover-admin`） |
| `trusted_source` | cidr NULL | `--trust-source` で認めた接続元。形は `login_source_state.source` と同じ（IPv4 は /32、IPv6 は今の `SourceKey` のとおり。CHECK も同じ条件）。`unlocked` のときだけ値を持てる |
| `reason` | text NOT NULL | 前後の空白を除いて1〜500文字 |
| `performed_at` | timestamptz NOT NULL | 7.1 の1のロックを取った後に読む |

- **アプリの利用者（`zero_app`）には SELECT だけを与える。** 書くのは所有者の接続で動くコマンドだけなので、アプリの接続を奪っても、運用者が行ったように見せる行を足せない。読むのは知らせ（9節）と差の一覧（11.2）。
- 行った人の列は置かない。どの行も運用者のもので、個人は運用の記録に書く（12節）。
- `second_factor_change` に `operator_action_id` uuid NULL と、生成列 `operator_action_kind`（`operator_action_id` があれば、いつも `recovered`。書く側は決められない）を足し、`(tenant_id, operator_action_id, user_id, operator_action_kind)` → この表の `(tenant_id, id, user_id, kind)` の外部キーと、`operator_action_id` の部分の一意の索引（1回のコマンドで鍵は1つ）を置く。**鍵の行が指せるのは、同じ医療機関・同じ人の `recovered` の行だけ**で、`unlocked` の行は指せない（理由は 21.5節の「実装で決めたこと」）。`ck_second_factor_change_method` は次の3つのどれかに替える。

  | 行 | `kind` | `changed_by` | `identity_verification_method` | `operator_action_id` |
  | --- | --- | --- | --- | --- |
  | 解除 | `removed` | （今のまま、問わない） | NULL | NULL |
  | 管理者による登録・再登録 | ほか | NOT NULL | NOT NULL、1〜200文字 | NULL |
  | 運用者による登録・再登録 | ほか | NULL | NULL | NOT NULL |

  理由（500文字まで）を200文字の列に写さず、行を指すだけにする。理由のない運用者の鍵の行は DB が拒む。
- `password_reset` は変えない。`reset_by` を必須のままにし、運用者の行は入れない。仮のパスワードを出し直したことは `recovered` の行が表す。`reset_by` を NULL でよくすると、「管理者が、どの方法で本人を確かめたか」が必ずあるという表の約束が弱まり、同じ出来事と理由が2か所に残る。
- `auth_event` にも書かない（出来事の一覧の CHECK を変えない）。復旧で終える対象の人のセッションの `end_reason` は、今ある `password_reset` を使う。
- 比べた案：(a) `second_factor_change`・`password_reset` に理由の列を足す。解除には当てる行がなく、3つ目の置き場が要る。(b) `user_usage_change` に「変わらない」行を許す。版番号・履歴のつながり・取り込みの規則（14節）が崩れる。(c) 監査ログに理由を入れる。中身を入れない決まり（REQ-704 の2）に反する。

## 6. API

### 6.1 操作（認可）

`Operation` に管理者だけの行を足し、REQ-701 の表と `PermissionTable` を同じ PR で直す。

| 操作 | 使うところ |
| --- | --- |
| `staff.read` | 職員・申請・権限の一覧を読む、出力する |
| `staff.manage` | 登録、停止・解除・無効化、申請と取り下げ、兼務をやめる |
| `staff.approve` | 承認・却下 |
| `security_review.confirm` | 安全設定の差を確かめたと記録する |

`GET /api/settings/security-review/diff` は、`settings.read` と `staff.read` の**両方**を求める。職員の氏名・利用者ID・変更の理由を返すので（6.5）、後で `settings.read` を広げたときに、職員の情報まで一緒に広がらないようにする。`POST` は `security_review.confirm`。

今ある `staff.roles.update`・`staff.roles.read`・`user.credentials.update` は変えない。取り込みの照らし（その時点で `staff.roles.update` を持つか）がこれを使うため。

### 6.2 一覧

応答の細かい項目のうち、画面のために足したものは 6.5 にまとめた。

| 口 | 本文 | 応答 |
| --- | --- | --- |
| `GET /api/admin/staff` | — | 200。10.1 |
| `GET /api/admin/staff/export` | — | 200、CSV。10.2 |
| `POST /api/admin/staff` | `userId`・`displayName`・`roles`（1つ以上）・`reason`・`requestId` | 201 `{ staffId, change }`。職種は空で作り、同じトランザクションで `roles` の申請を作る。自分で承認できるなら職種まで付く |
| `PUT /api/admin/staff/{staffId}/roles` | `roles`・`reason`・`rolesRevision` | 適用したら 200 `{ roles, rolesRevision }`、承認待ちなら **202** `{ change }`、同じ組なら 200 で何も作らない |
| `GET /api/admin/staff/{staffId}/roles/history` | — | 今の項目に `approvedBy`・`approvalKind` を足す |
| `POST /api/admin/staff/{staffId}/usage` | `status`・`reason`・`usageRevision` | 200 `{ usageStatus, usageRevision }` か 202 `{ change }`。管理者の職種がない有効な人を `disabled` にする要求は 409 `suspend-first`（4.1） |
| `GET /api/admin/staff/{staffId}/usage/history` | — | 200 |
| `GET /api/admin/staff-changes`・`GET …/{id}` | `status` で絞る | 申請の中身、導いた状態、**対象の職員と申請者のそれぞれの氏名・利用者ID・今の職種・利用状態**（同じ氏名の職員を取り違えて承認しないため）、`canApprove`・`canReject`・`canWithdraw`・`targetIsMe` |
| `POST /api/admin/staff-changes/{id}/approve` | なし | 200 |
| `POST …/{id}/reject`、`…/withdraw` | 却下は `reason` | 200 |
| `GET /api/admin/approval-policy`、`PUT` | `selfApproval`・`reason`・`revision` | `false` は 200、`true` は 202 |
| `GET /api/admin/privileges`・`…/export` | — | 200。10.3 |
| `GET /api/auth/notices`、`POST /api/auth/notices/ack` | `items: [{ kind, id }]` | 9節 |
| `GET /api/settings/security-review/diff`、`POST /api/settings/security-review` | `snapshotHash` | 11.2 |

- `rolesRevision`・`usageRevision` は必須にする。古い一覧を見た管理者が、ほかの人の変更を気づかず戻すのを防ぐ。今ある試験は、呼ぶ前に版番号を読むよう補助関数を直す（期待値は変えない）。
- 利用者ID：`LoginId` の今の形に加え、共有を思わせるもの（`admin`・`administrator`・`root`・`guest`・`user`・`system`・`operator`・`support`・`staff`・`doctor`・`nurse`・`reception` と、その後ろに数字だけを付けたもの）を、大文字・小文字を区別せず 400 で拒む。全体が一致したときだけで、`yamada-admin` は通す。`--create-initial-admin` にも当てる。**ログインと取り込みでは拒まない**（既にある人が入れなくなり、正しい書き出しが戻せなくなるため）。
- 氏名（登録の口）：前後の空白を除いて1〜40文字【推測：外国の人の氏名も入る長さ】。制御文字・見えない文字・文字の向きを変える文字（Unicode の Cc・Cf・Zl・Zp）を 400 で拒む。見えない違いで「同じ氏名の職員がいます」の印（20.5）を避けたり、承認の窓の文字の並びを変えたりするのを防ぐ。異体字の指定は通す。**ログインと取り込みでは拒まない**（利用者ID と同じ理由。取り込みは今の100文字のまま）。
- 氏名の変更は作らない（22節の1）。

### 6.3 二重送信・同時の操作

`requestId` を使うのは登録だけで、ほかは版番号と、申請の中身で決める。

| 場面 | 応答 |
| --- | --- |
| 登録：同じ `requestId`、同じ人、同じ中身 | 200。前と同じ `staffId` |
| 登録：同じ `requestId`、違う中身か違う人 | 409 `request-id-reused` |
| 登録：利用者IDがすでにある（無効の人も含む） | 409 `login-id-taken`。`requestId` の確かめを先に行う |
| 職種・利用状態：版番号が古いが、今の状態が求めた状態と同じで、最後の変更が自分 | 200。記録は足さない（送り直し） |
| 職種・利用状態：版番号が古い（上の行のほか） | 409 `revision-mismatch`。今の値と版番号を返す |
| 同じ申請者・同じ種類・同じ対象・同じ中身の `pending` がある | 202。前の申請を返す |
| 同じ種類・同じ対象の `pending` が、違う申請者か違う中身である | 409 `change-pending`。その申請のIDを返す |
| 承認・却下・取り下げの送り直し：同じ人が同じ決定をした後 | 200。適用は1回だけ |
| 別の決定がある | 409 `already-decided`。決定と決めた人を返す |

### 6.4 失敗のときの応答

判定は上から行い、最初に当たったものを返す。

| 条件 | 応答 | 拒否の記録 |
| --- | --- | --- |
| 操作の権限がない | 403 | 口の認可が残す（今の形） |
| 形の誤り（知らない職種・知らない項目・長さ） | 400 | なし |
| 別の医療機関・存在しない職員や申請 | 404。区別しない | なし |
| ロックの後に見ると、操作した本人がもう使える管理者でないか、その要求のセッションが終わっている | 403 | `IAuthorizationDenialLog` に残してから返す |
| 自分を停止する | 409 `self-target` | なし |
| 停止を経ずに、管理者でない人を無効にする | 409 `suspend-first` | なし |
| 無効の人への再設定・2つ目の要素の登録・ロックの解除（7.3） | 409 `user-disabled` | なし |
| 申請者でない人が取り下げる | 403 `not-requester` | `IAuthorizationDenialLog` に残してから返す |
| 使える管理者がいなくなる | 409 `last-admin` | なし |
| 自分の申請で、別の管理者の承認が要る | 409 `needs-another-admin` | 残す |
| `expired`・`stale`・`requester_changed` | 409（状態の名前を符号にする） | なし |
| 無効の職員の職種を変える | 409 `staff-disabled`（先に戻す） | なし |

承認待ちの 202 には `approversAvailable`（自分以外の使える管理者の数）を入れる。0人なら、画面は「承認できる人がいない」ことと運用者への頼み方を出す。申請そのものは作る。

### 6.5 画面のために足す項目

20節の画面を書いて、6.2・9節・10.1・11.2 だけでは足りないと分かった項目。予告（すぐ変わるか、誰の番か）を画面が推し量ると、4.4 と 8.2 の規則が2か所になり食い違うので、サーバーが同じ関数で決めて返す。どれも予告で、許すかどうかは操作のときに決め直す。

| 口 | 足す項目 | 何に使うか | 段 |
| --- | --- | --- | --- |
| `GET …/usage/history` | 新しい順の項目：版番号・前後の利用状態・時刻・理由・行為者の種類・操作した人（氏名・利用者ID。運用者は NULL）・承認者（同じ形。なければ NULL）・承認の種類 | 停止した人と理由、「別の職員が先に変更しました」の氏名 | A |
| `GET …/roles/history` | 項目ごとに、変えた人と承認者の利用者ID、理由 | 同じ氏名の管理者を見分ける | B |
| `GET /api/admin/staff-changes`・`…/{id}` | 理由、期限、前後（職種・利用状態・兼務・設定の値）、決定（結果・決めた人・時刻・却下の理由）、対象の最後の利用状態の変更（時刻・人・理由）、`approveBlockedBy`（`decided`・`expired`・`stale`・`requester_changed`・`own_request`・`last_admin`（適用すると使える管理者が0人になる）・`staff_disabled`（職種の申請の対象が、申請の後に無効になった）・`not_supported`（権限の設定。実装Fまで適用できない）、承認できるなら NULL。4.3 の順、次に 4.4、最後に適用できるか） | 一覧・帯・承認の窓。承認できない理由 | B |
| `GET /api/admin/approval-policy` | `selfApproval`・`revision`・最後の変更（時刻・人） | ［この決まりを変える］の窓 | B |
| `GET /api/admin/staff` の全体 | `asOf`、`approversAvailable`、`approval: { guarded, normal }`（この人が今申請したとき、守る変更と、そのほかの申請が、`self` 自分で承認できるか `other_admin` か。4.4 の表） | 押す前に、すぐ変わるか申請になるかを言う。どちらを読むかの分類は下の注 | E |
| 同じ口の職員ごと | `isMe`、`usableAdmin`・`countedAdmin`（4.2）、`credentials`（状態、仮のパスワードの期限、2つ目の要素の有無、ロックの終わりの時刻、仮のパスワードを出した人と時刻、2つ目の要素を登録した人と時刻）、`credentialActions: { resetPassword, enrolSecondFactor }`（`ok`・`needs_another_admin`・`self_target`・`user_disabled`）、承認待ちの申請の ID・種類・前後・申請した人と時刻・期限、`registeredBy`（登録した人の氏名・利用者ID。運用者が作った人と、記録のない人は NULL）、`lastRolesRequest`（この人を対象にした最後の `roles` の申請：ID・導いた状態（4.3）・前後・申請した人と時刻・期限・決めた人と時刻・却下の理由。なければ NULL）、`ownPendingRequests`（この人が出した承認待ちの申請の数） | 「最初のログインまで」の誰の番か、職種の申請の却下の理由と期限切れ、履歴の「登録した」の行、承認できる人がいないときの頼み先、押せない理由、資格情報を替える前の注意（20.8） | E |
| `GET /api/auth/notices` | 項目ごとに、`audience`（`self` 本人あて・`admins` ほかの管理者あて）、行為者の種類、行った人・申請者・承認者・対象の氏名と利用者ID、前後（職種・利用状態・設定の値）、理由 | 知らせの文。誰の何が変わったか | E |
| `GET /api/auth/notices/count` | `{ unacknowledged, pendingApprovals }`。`pendingApprovals` は `staff.approve` を持つ人にだけ返し、`status = pending` の申請の数（自分が出したものを含む。一覧の「承認待ち」と同じ数） | 帯1と左の列の件数を、セッションを延ばさず1つの口で読む | E |
| `GET /api/settings/security-review/diff` | 前回（時刻・確かめた人。なければ NULL）、`snapshotHash`、`asOf`、差の並び：種類（`invalid`・`unrecorded`・`self_approval`・`physician`・`changed`・`added`・`removed`）、項目のキーか職員（氏名・利用者ID）、前後の値、`unrecorded` の理由（11.2 の1〜3）、その間の変更（申請した人・承認者・時刻・理由）、変わっていない項目と今の値 | SM6 の全部 | F |

- **画面が決めるのは、その変更が守る変更かどうかの分類だけ**（4.4 の1〜5）。`guarded`・`normal` のどちらを読むかに使う。分類は画面の1つの関数に置き、5つの条件を1つずつ試験する（SM-V4）。分類を誤っても、許すかどうかはサーバーが決め、画面は応答に従う（20.6）。
- 実装Aに当たる項目は `…/usage/history` だけである。ほかはどれもB以後の段で足す。
- 氏名と利用者ID は、読むときに引いて返すだけで、写し（`security_review`）・監査ログ・知らせの表には入れない（11.2・13節のまま）。
- 本人あての知らせは、全職種に管理者の氏名と利用者ID を返す。だれが自分のアカウントに触れたかを、同じ氏名の人と取り違えずに伝えるため。ほかの管理者あての項目は、`staff.read` を持つ人にだけ返す。
- `approval` と `credentialActions` は、操作のときに使う判定の関数を、書き込まずに呼んで作る。別に書かない（SA-53）。

## 7. 手順とロック

### 7.1 ロックの順

1. 勧告ロック `access.staff.roles:<医療機関>`（今あるもの。職種・利用状態・兼務・申請・決定・Access の設定、**管理者による資格情報の操作（再設定、2つ目の要素の登録・解除、ロックの解除）**、運用者のコマンド、差の一覧と「確かめた」（11.2）のすべてで使う）
2. 利用者を作る・再発行するときだけ、勧告ロック `access.user_account:<医療機関>`（`--create-initial-admin`・`--reissue-imported-admin` も、1を先に取る形に直す）
3. `user_account` の行（対象・操作した人・申請者。利用者のIDの順。FOR NO KEY UPDATE）
4. セッション
5. 監査の連鎖（コミットの直前。今の形）

- 2人以上の利用者の行に触るのは、1を取った処理だけにする。履歴の `changed_by`・`reset_by` などの外部キーも、挿入のときに指す利用者の行へ FOR KEY SHARE のロックを取るので、「触る」に数える。1を取らずに3から入るのは、ログインと本人のパスワードの変更だけで、触る利用者の行は本人の1行に限られる。これで互いに待つ形はできない。
- 資格情報の操作が3から入る今の形では、AがBを停止するのとBがAを再設定するの、AとBが互いを再設定するのが重なると、対象の行を持ったまま相手の行を待ってデッドロックになる（後の組は今のコードでも起こる）。**実装Aで、資格情報の操作も1から入る形に直す。**
- ロックを取った後に、操作した人が今も使える管理者か、**その要求のセッションが終わっていないか**を読み直す。違えば 403 で、拒否の記録を残す（6.4）。停止・再設定・2つ目の要素の操作はどれも相手のセッションを終えるので、2人が同時に相手を操作すると、後の要求は必ずここで止まる。AとBが互いの2つ目の要素を外しても、使える管理者が0人にならない（不変条件1）。自分は対象にできない（8.1）ので、操作した人が必ず1人残る。
- 行のロックは FOR NO KEY UPDATE にする。キーの列は変えないので足り、外部キーの照らし（FOR KEY SHARE）とぶつからない。セッションの確かめ・画面のロック・ログアウトは4から入るが、本人の行には外部キーの照らしでしか触らないので、これともぶつからない。今の `AuthService` の FOR UPDATE も実装Aで替える。ログインと停止が1つずつになること（7.3）は変わらない。3つの失敗で同じ文の並びにすること（認証メモ 12.7節）も守る。
- 申請の行は変わらないのでロックしない。`changed_at`・`decided_at` は1のロックを取った後に読む（履歴の順と時刻の順をそろえる）。

### 7.2 承認

1. ロックを取り、承認する人が今も使える管理者で、セッションが終わっていないかを読み直す（7.1）。
2. 申請と決定を読む。同じ人の同じ決定があれば 200、別の決定なら 409。
3. 4.3 の順で状態を決める。申請者の行もロックしてから、3つの版番号を比べる。`pending` でなければ 409。
4. 4.4 の表で、この人が承認してよいかを決める。兼務と「数える管理者」は**今の値**で決める（申請した時の値ではない）。
5. 使える管理者が残るかを、適用した後の状態で確かめる。
6. 決定の行を足し、対象を変え、履歴の行を足し、監査に積み、コミットする。

自分で承認できる操作は、申請の行を足した後に、**同じ関数**を2から通す。適用の処理を2つ作らない。

### 7.3 停止・無効化

`user_account` の行をロックしてから、状態を変え、終わっていないセッションをすべて `end_reason = 'usage_stopped'` で終える。ログインは同じ行をロックしてからセッションを作る（#148 と同じ形）ので、進行中のログインは、先に確定してここで終えられるか、後から読んで失敗する。

- ログインの照会は、候補の条件に `usage_status = 'active'` を足す。無効の人は「利用者がいない」と同じ 401・同じダミーの照合・同じ文の並びにする（認証メモ 12.7節）。失敗の回数とロックは数えない。
- 停止・無効の人あての試みは、記録では「利用者がいない」と同じになり、誰あてかが残らない。応答と文の並びを同じに保ったまま、記録にだけ対象を残せないかは、本番の前に見る（22節の8）。
- 要求ごとのセッションの確かめ（`ValidateAsync`）でも `usage_status` を見る。セッションを終え損ねても使えないようにする二重の守り。
- 停止の前に始まっていた要求は最後まで動く。
- 無効の人への再設定・2つ目の要素の登録・ロックの解除は 409 `user-disabled`。停止中の人にはできる（資格情報を替えてから停止を解くため）。

## 8. 資格情報

### 8.1 自分を対象にした操作（F2 の2）

`POST /api/admin/users/{userId}/password-reset`、`PUT`・`DELETE /api/auth/second-factor/{userId}` は、対象が自分なら 409 `self-target` にし、拒否の記録を残す。自分のパスワードは、今のパスワードを求める `/api/auth/password` で変える。自分の2つ目の要素の付け替えは別の管理者が行い、管理者が1人なら運用者のコマンド（12節）を使う。

比べた案：今のパスワードとワンタイムコードを求めて自分での付け替えを許す案は、試みの回数の守り・新しい鍵の確かめ・取り消しの扱いが要り、入口が1つ増える。機種変更はまれなので、まず禁止する。

### 8.2 登録から最初のログインまで

1. 管理者Aが登録する（`not_issued`）。
2. 管理者Aがパスワードを再設定して仮のパスワードを渡し、管理者Bが2つ目の要素を登録する（または逆）。同じ人が両方を行うのは、今の歯止めで 409 になる。ほかに数える管理者がいなければ、1人で両方できる。
3. 両方がそろった操作と同じトランザクションで `active` にする（取り込みの再発行と同じ `CredentialStatuses.CompleteIfReady` を `not_issued` にも当てる）。
4. 本人がログインし、パスワードを変える（今の `must_change_password`）。

職種の承認と2は、どちらが先でもよい。承認の前にログインしても、できることはない。

2つ目の要素の登録・再登録の本文に `identityVerificationMethod`（1〜200文字）を必須で足し、`second_factor_change` に残す。再設定と同じ決まりにする。今ある試験は、送る本文に1項目を足す。

## 9. 本人と、ほかの管理者への知らせ

外へ送る手段（メールなど）は使わず、ログインした後の画面に出す。

| 相手 | 知らせること | 元の表 |
| --- | --- | --- |
| 本人 | ほかの人が自分に行ったこと：パスワードの再設定、2つ目の要素の登録・再登録・解除、職種の変更、停止・解除・無効化・戻し、運用者によるロックの解除・接続元の承認・管理者の復旧 | `password_reset`・`second_factor_change`・`staff_role_change`・`user_usage_change`・`operator_account_action` |
| ほかの使える管理者（行った人以外） | 自分で承認された職種の変更と権限の設定の変更、管理者の停止と解除、運用者のコマンドによる変更。実装Fからは、`auth.*` の設定の変更と、安全設定を確かめたという記録も | 上に加えて `permission_setting_change`・`approval_policy_change`・（実装F）`auth_setting_change`・`security_review` |

- `GET /api/auth/notices` は、元の表を読んで組み立てる。知らせの表は作らない（書き漏れが起きないように）。項目は `kind`・`id`・`occurredAt`・行った人の氏名・申請者と承認者・`acknowledged`（あて先・対象・前後など、文を組み立てる項目は 6.5）。直近90日の分を返す。
- 運用者による復旧の知らせは、`operator_account_action` の1行から1つの項目として作る（「運用者が、仮のパスワードと新しい2つ目の要素の鍵を出し直した」）。同じ復旧の `second_factor_change` の行（`operator_action_id` がある行）は出さない。`trusted_source` がある行は、認めた接続元も出す。
- `auth.*` の変更と確かめた記録を知らせるのは、差の一覧（11.2）の基準が最後の確かめだけだから。変えた人が自分で「確かめた」にすると、次の一覧にはその変更が出ず、ほかの管理者が気づく場所がない。
- 確かめたことは項目ごとに残す。「ここまで読んだ」という時刻では残さない（遅れて確定した行を読んだことにしてしまう）。同じ項目の送り直しは 200。自分あてでない項目は 404。
- 確かめた後も90日は「自分のアカウントの記録」として見られる。
- 自動の呼び出しで無操作の時刻を進めないよう、件数だけの口 `GET /api/auth/notices/count` を分け、`DoesNotExtendSessionMetadata` はそちらにだけ付ける。
- 限界：なりすました人が先に「確かめた」を押せる。ただし、90日の記録には残り、パスワードを変えられた本人は入れなくなって気づく。

## 10. 一覧と出力

### 10.1 職員の一覧

項目：`staffId`・利用者ID・氏名・医療機関（コードと名前）・職種と `rolesRevision`・できる操作（REQ-701 の表と今の設定から決めた一覧）・最終ログイン日時・利用状態と `usageRevision`・資格情報（未発行・再発行待ち・仮のパスワード・2つ目の要素の有無・ロック中か）・**今ログイン中か（`session`：`none`・`active`・`locked` と、最後の操作の時刻）**・承認待ちの申請・共有を思わせる利用者IDの印・登録日時。応答の全体に `selfApproval`。誰の番か・押す前の予告のための項目は 6.5。無効の人も必ず含める（画面で絞る）。1つの医療機関で数十人なので、ページ分けはしない。

最終ログインを `login_source_state` から読まない。片付けで消えるため（ADR-0021）。

今ログイン中かは、終わっていない業務用のセッションのうち、最後の操作から無操作の時間（`auth.idle_lock_after`）と、作ってからの上限を過ぎていないものがあるかで決める。セッションの終わりは次の要求のときに書かれるので、「終わりの時刻がない」だけで決めると、昨日の人までログイン中に見える。一覧を開いた時点の値で、止める相手を取り違えていないかを見る手がかりに使う（18節の (b)）。CSV には出さない。

### 10.2 CSV

UTF-8（BOM つき）、見出しは日本語、値はすべて引用符で囲む。`=`・`+`・`-`・`@`・タブ・改行で始まる値の前に `'` を付ける（表計算ソフトが式として動かすのを防ぐ）。先頭に、医療機関・出力した日時・出力した人を入れる。患者の情報は含まない。サーバーにファイルを残さない。

### 10.3 管理者権限の一覧

`PermissionTable` から「管理者だけに許す操作」を取り出し、種類ごとに、持つ利用者（氏名・利用者ID・利用状態）を返す。種類の一覧を手で書かない。表に行を足したら、一覧にも必ず出ることを試験で確かめる。運用者のコマンドは利用者が持つ権限ではないので、応答に「サーバーを扱う運用者は、この一覧の外」と添える文の印を入れる。

## 11. 安全設定の変更と差（NFR-013）

設定モジュール（ADR-0014）はまだない。値を預かる場所は今までの仮の形（各モジュールの表と `/api/settings`）に合わせ、Access に置く。設定モジュールを作るときに移す。

### 11.1 `auth.*` の設定

ロックの回数・時間、無操作の時間は、運用者が DB で直接変えるしかなく、変更の記録がない。`PUT /api/settings/{key}`（`ITenantSettingWriter`）で変えられるようにし、同じトランザクションで `auth_setting_change` に前後・変更者・理由・版番号を残す。範囲は今の CHECK のまま。操作は `settings.update`。アプリの利用者に INSERT・UPDATE を足すのは、この PR に限る。

### 11.2 差の一覧と「確かめた」

- 今の値は、`ITenantSettingListing` を実装したすべてのモジュールから集める。今は Audit と BillingLink にないので足す。`ITenantSettingWriter` を持つモジュールが必ず `ITenantSettingListing` も持つことを試験で確かめる。
- 集めるもの：設定の有効な値と版番号、兼務の値、職員ごとの職種・利用状態と版番号、設定メモ 5.4 の `ISecurityReviewContributor` の項目（予診の測定の範囲など）。
- 並びを決めた JSON にして SHA-256 を取り、`snapshotHash` とする。`GET …/diff` は、最後の `security_review` の写しとの差と、今の `snapshotHash` を返す（項目は 6.5）。
- `POST` は、サーバーで写しを作り直して比べ、違えば 409 `snapshot-changed`。見ていない変更を「確かめた」にしない。
- `security_review`：写し（jsonb。職員はIDだけで、氏名は入れない）、ハッシュ値、アプリの版、確かめた人、時刻。追記だけ。
- 差の並びは設定メモ 5.3 のとおり：保存値が不正 → 変更の記録がない差 → 兼務 → 変わった・増えた・使われなくなった。「医師の職種を付けた・外した」は、ほかの職種と分けて必ず出す。一度も確かめていなければ「前回なし」とし、全部を今の値として出す。
- 「変更の記録がない差」：次のどれかに当たるもの。設定メモ 5.3 と同じく、**件数でなく行ごとに、操作した人も含めて**突き合わせる。件数だけだと、「履歴ではBが承認、監査ではAが操作」という偽の履歴を見つけられない。
  1. 履歴の最後の「後」・版番号と、今の値・版番号が違う。
  2. 履歴の行に、下の表の監査の記録がない、または監査の記録の操作した人が違う。
  3. 監査に記録があるのに、それが指す行がない（行の削除）。`staff.change_approved` は、申請・承認の決定・履歴の行の3つがそろっていることを見る。対象を持たない古い `settings.changed` は照らさない。

| 履歴の行 | 照らす監査の記録（どれも成功） | 監査の行為者と比べる列 |
| --- | --- | --- |
| 申請を経た変更（`staff_role_change`・`user_usage_change`・`approval_policy_change`・`permission_setting_change` の `change_request_id` がある行） | 対象がその申請の `staff.change_approved` | `approved_by`。**`changed_by`（申請者）とは比べない**（別の人が承認すれば、違うのが正しい） |
| 申請（`staff_change_request`） | 対象がその申請の `staff.change_requested` | `requested_by` |
| 申請を経ない利用状態の変更・兼務をやめる変更・`auth.*` の変更 | 対象がその行の `staff.suspended` など・`approval_policy.changed`・`settings.changed` | `changed_by`。運用者のコマンドは行為者の種類 `system` |
| `security_review` | 対象がその行の `settings.security_reviewed` | 確かめた人 |
| `operator_account_action` | 対象がその行の `user.unlocked_by_operator`（`unlocked`）か `admin.recovered`（`recovered`）。`trusted_source` がある行は `user.source_trusted_by_operator` も。ない行に `user.source_trusted_by_operator` があれば差に出す | 行為者の種類 `system` |

- 監査は Audit の公開の口（`IAuditTrailLookup`。対象の種類を受け、操作の符号・対象のID・行為者の種類・行為者・成否を返す。Access の対象の種類に限り、患者の項目は返さない）で読む。
- **前回からの期間で切らず、全部の行を照らす**（職員の変更は年に数十件）。履歴の時刻はロックの後、監査の時刻はコミットの直前なので、時刻で切ると、確かめた時刻をまたぐ変更で誤った差が出続ける。
- `GET …/diff` と `POST` は、7.1 の1のロックを取ってから読む。変更は履歴と監査を同じトランザクションで書くので、途中の片方だけが見えることがない。
- `before_approval` の行は照らさない。取り込んだ医療機関では、連鎖の番号1（`tenant_import`）の時刻より前の行も照らさない（元の監査は記録庫にあり、今の連鎖にはない。書き出しメモ 2.3節）。その分、実行用の利用者の資格情報を奪った者が、時刻を取り込みより前と偽った行を足すと、2では見つからない（1と、前回の写しとの差には出る）。
- 照合を当てるのは Access の表まで。ほかのモジュールの設定は、前回の写しとの値・版番号の差だけを出す。設定メモ 5.3 はすべての設定に照合を求めるので、残りは設定モジュール（ADR-0014）を作るときに当てる（22節の10）。
- 所有者の権限で履歴と監査の両方を書き換えた場合は見つからない（監査の連鎖の検証の範囲。ADR-0012）。

### 11.3 権限の設定を変えるとき

REQ-701 の△（職種に許す範囲を広げる・狭める設定）は、変えると職種の権限が変わる。NFR-009 の2 の「権限の変更」に当たるので、`permission_setting` の申請を通す。兼務が `true` なら1人で済む。区分が `permission` の設定は今は Access にしかないので、ほかのモジュールの設定は変わらない。ほかの区分の設定は、管理者1人で変えられるままにし、範囲（上限・下限）と 11.2 の差の一覧で見つける。

`PUT /api/settings/{key}` の応答は、適用なら今と同じ 200、承認待ちなら 202。

## 12. 運用者のコマンド

`src/Zero.Api/OperatorCommands.cs` に足し、`IsOperatorCommand` にも入れる。所有者の接続で動き、監査の行為者は `system`。HTTP の口は作らない。どのコマンドも、理由（`--reason`、1〜500文字）を必須にし、頼んだ人と本人確認の方法を理由に書くよう案内を出す。

| コマンド | すること | 断る条件 |
| --- | --- | --- |
| `--unlock-user <医療機関> <利用者ID> --reason …` | ロックを解く。`--trust-source <アドレス>` を付けると、その接続元を「なじみの接続元」にする | 利用者が有効でない |
| `--recover-admin <医療機関> <利用者ID> [--suspend <利用者ID>]… --reason …` | 管理者を `active` に戻し、仮のパスワード（標準入力）と新しい2つ目の要素の鍵を発行し、セッションを終える。`--suspend` を付けると、**同じトランザクションで**その人を停止し、セッションを終える（何人でも指定できる） | 管理者の職種がない。再発行待ち（`--reissue-imported-admin` を使う）。未発行（8.2 の手順で渡す）。戻す人自身を `--suspend` に指定した。`--suspend` の人が見つからない（**すでに停止・無効の人は断らない**。下） |
| `--reactivate-user <医療機関> <利用者ID> --reason …` | 誤って無効にした、管理者でない職員を `active` に戻す。資格情報は変えない（診療にすぐ戻れる） | 無効でない。管理者の職種がある（`--recover-admin` を使う） |
| `--disable-user <医療機関> <利用者ID> --reason …` | 無効にする。管理者が2人だけの診療所で、停止した管理者の無効化を確定できないときに使う（画面は 20.12 の「承認できる人がいないとき」でここへ案内する）。管理者でない人にも、停止を経ずに使える。すでに無効なら、何も変えずに 0 で終わる | 使える管理者が0人になる |
| `--allow-self-approval <医療機関> --reason …` | 兼務を `true` にする（4.4） | **数える管理者**が1人だけでない、またはその人が使えない。断るときは、残っている数える管理者の利用者IDと、それぞれの最後の停止・2つ目の要素の解除（誰が・いつ。`user_usage_change` と `auth_event` から）を出す |

- どのコマンドも、7.1 の1のロックを取ってから条件を読む。停止・無効にするコマンドは、変えた後に使える管理者が1人以上いることを確かめる（戻す・解くコマンドは、0人のときにこそ使うので確かめない）。
- **動いている乗っ取りからの復旧は、`--recover-admin B --suspend A` の1回で行う。** 2回に分けると、間にAがBをまた停止し、使える管理者がAだけになって、Aを止めるコマンドが断られ続ける（Aの側は自動で繰り返せる）。1つのトランザクションなら、ロックを待っていたAの要求は、後で「使える管理者でない」として 403 になる。アプリを止めなくてよい。Aの無効化は、落ち着いてから申請か `--disable-user` で行う。
- **`--suspend` の約束は「終わりに、名指しした全員が止まっている」。** 有効な人は停止し、すでに停止・無効の人は、状態・履歴・監査に何も足さずに通す。同じ人を2回書いても1回と同じ。断ると、乗っ取った側が、名指しされそうな仲間を先に停止・解除し続けるだけで、復旧のコマンド全体を断らせ続けられる。初めから止まっていた人は、いつ・だれが止めたかを出力に出す（乗っ取った側が止めた人を、運用者が止めたと取り違えないため）。
- **終了コード**：求めた状態になっていれば 0、断ったら 1。断ったときは何も変えず、記録も残さない。
- `--disable-user`・`--reactivate-user`・`--allow-self-approval` は、変える前に、対象の氏名・職種・今の利用状態と、最後の利用状態の変更（誰が・いつ・理由）を出し、対象の利用者ID（`--allow-self-approval` は医療機関コード）を標準入力で打ち直させてから変える。頼んできた管理者自身が相手を止めた直後だと分かるようにするため。
- どのコマンドも、最後に、残した監査の記録の連鎖の番号と日時を出し、「実行した人・端末と一緒に運用の記録に書く」よう案内する（行為者が `system` だけになるため。`--reissue-imported-admin` と同じ。書き出しメモ 6.3.2節）。
- 秘密（仮のパスワード・鍵）の扱いは `--create-initial-admin` と同じ（標準入力で受け、鍵は一度だけ出し、ログに出さない）。
- **`--unlock-user` は、動いているアプリのメモリには届かない。** なじみの接続元の記憶（認証メモ 12.4）は、起動のときと画面からの解除でしか DB から作り直されない。攻撃者がログインIDごとの枠（L2）を埋め続けているときは、コマンドの後にアプリを起動し直す。コマンドは最後にこの案内を出す。
- `--trust-source` は、公開アドレスが変わった直後（認証メモ 12.12）のためのもの。解除だけでは、攻撃が続くとまたロックされる。`login_source_state` の `last_success_at` を今の時刻にするので、この列の意味は「成功した、または運用者が認めた時刻」に広がる。認めたことは、解除とは別の符号 `user.source_trusted_by_operator` で監査に残し、アドレスは 5.10 の行に残す。使えるのは1つのアドレスで、範囲は受けない（IPv6 は今の `SourceKey` と同じ上位64ビット）。
- 使う順番（誰がどの場面でどれを使うか、本人確認の仕方）は、手順書 `docs/operations/staff-accounts.md` にある。

## 13. 監査

Audit に足す符号。`audit-integrity-chain.md` 12節の一覧と、監査の検索の表示名も直す。

| 符号 | いつ | 行為者 / 対象 |
| --- | --- | --- |
| `staff.registered` | 登録 | 管理者 / 職員 |
| `staff.suspended`・`staff.resumed`・`staff.disabled`・`staff.reactivated` | 利用状態の変更 | 適用した人（運用者は `system`） / `user_usage_change` の行 |
| `staff.change_requested`・`staff.change_approved`・`staff.change_rejected`・`staff.change_withdrawn` | 申請と決定 | その人 / 申請 |
| `staff.roles_changed`（今ある） | 職種の適用 | 承認者 / 職員 |
| `approval_policy.changed`・`settings.changed`（今ある） | 兼務・設定 | 適用した人 / `approval_policy_change`・`auth_setting_change` の行（権限の設定は、申請） |
| `staff.listed`・`staff.exported` | 一覧と出力（権限の一覧も） | 管理者 / 医療機関 |
| `settings.security_reviewed`（設定メモ 5.1・5.3 の符号） | 差を確かめた | 管理者 / `security_review` の行 |
| `user.unlocked_by_operator`・`admin.recovered` | 運用者のコマンド `--unlock-user`・`--recover-admin` | `system` / `operator_account_action` の行 |
| `user.source_trusted_by_operator` | `--unlock-user` に `--trust-source` を付けたとき。`user.unlocked_by_operator` に**加えて**1件 | `system` / 同じ行 |

- 理由・前後の値は監査ログに入れず、5節の表に置く。対象のIDから、その行と職員をたどれる。対象を職員でなく変更の行にするのは、11.2 で行ごとに照らすため。対象の種類（申請、利用状態の変更、兼務の変更、`auth.*` の変更、確かめ、運用者がアカウントに行ったこと）を Audit に足す。
- `staff.roles_changed` の行為者は、これまで変更した管理者だった。兼務では同じ人になる。別の人が承認したときは承認者で、申請者は `staff.change_requested` に残る。
- 固定の抽出 `reset_and_enrol` は変えない。歯止めを抜けた場合（管理者が1人の医療機関）に気づく手段として残す。

## 14. 書き出しと取り込み

足す種類：`access.staff_change_request`・`access.staff_change_decision`・`access.user_usage_change`。`access.user` に `usageStatus`・`usageRevision`・`credentialRevision`・`lastLoginAt`、`access.staff` に `rolesRevision`・`registeredBy`、`access.staff_role_change` に承認の項目を足す。表を足す PR ごとに形の版を上げる（番号はその時の次の番号）。取り込みは、利用者 → 職員 → 申請 → 決定 → 履歴の順に入れる（5.4 の外部キーのため）。

`registeredBy`（誰が登録したか。NFR-010 の3）は、取り込み先にも残す。送り直しの照らしにだけ使う `register_request_id` は書き出さないので、5.2 の CHECK は片向きにしてある。指す利用者が書き出しの中にいることだけを確かめ（`reference.missing`）、登録した時点の職種は確かめない。

書き出さないもの：`approval_policy`・`approval_policy_change`・`auth_setting_change`（Access の設定は今の書き出しの範囲外。書き出しメモ 5節の表。取り込んだ先は兼務 `false` から始まり、管理者が1人なら `--allow-self-approval` を使う。設定を範囲に足すときに一緒に足す）、`second_factor_change`（認証の出来事の履歴。鍵は持たない。`auth_event` と同じく書き出しの範囲外で、目録の `scope.excluded` の `auth_history` に載る。`tenant-export.md` 35節）、`operator_account_action`（同じ区分。接続元と、運用者の理由を含む。`tenant-export.md` 5節の表に行を足す）、`user_notice_ack`（認証のデータ。ADR-0028 で外している）、`security_review`（取り込んだ先で「前回なし」から始める。環境が変わったので、確かめ直すのが安全）、`register_request_id`。

`permission_setting_change` に足す3列（5.9）も、この表がもともと範囲の外なので書き出さない。

| 規則 | 正しい書き出しを拒まないか |
| --- | --- |
| 職種の変更の `changed_by`・`approved_by` が、その変更の直前の時点で `staff.roles.update` を持つ | 承認の時に、ロックの下で両方を確かめている（7.2）。時刻でなく、変更の並び順で見る。自分の降格も「直前」なので通る。`before_approval` の行は今の規則のまま |
| 今の状態が、履歴の最後の「後」と同じ。履歴がつながっている | 不変条件5。版番号は1つずつ増える |
| 決定が1つの申請に1つ | 主キーで守っている |
| 承認された申請と履歴の行の1対1：種類 `roles` は職種の変更の履歴と、`disable`・`reactivate` は利用状態の履歴と、それぞれ照らす。**`self_approval`・`permission_setting` は、対になる履歴を照らさない** | 後の2つの行き先（`approval_policy_change`・`permission_setting_change`）は書き出さないので、承認済みでも書き出しの中に対がない。前の2つは一意の索引と決定への外部キーで守っている |
| 申請に写した「前」の版番号と、適用した履歴の行の番号が合う。無効化・戻しでは、間に停止・解除があってもよく、無効にした・無効から戻した行があれば拒む | 承認の側の `stale` の決まり（4.3）と同じ条件にする。「ちょうど次の番号」を求めると、無効化の申請 → 急いで停止 → 承認、という正しい操作の書き出しを拒む。4.3 を変えるときは、この規則も一緒に変える |
| 申請に写した申請者の3つの版番号が、その人の今の版番号以下 | 版番号は増えるだけで、申請はその時の値を写す。書き出しは1つの時点を読む |
| 使える管理者にできる人（管理者の職種があり、`active`）が1人以上（`access.no_admin` を狭める） | 不変条件1。古い形の版は全員を `active` と読むので、今と同じ |

- 兼務・権限の設定の申請は、行をそのまま入れる。指す設定がなくても拒まない。承認待ちのまま入った申請は、取り込みの後に承認できない。取り込みは全員の資格情報を消すので、`credential_revision` を書き出しの値に1を足して入れ、申請は初めから `requester_changed` になる（再発行を待たずに決まる）。環境が変わった後に出し直すのが安全なので、これでよい。書き出し → 取り込み → 書き出しを比べる試験では、この項目だけが1つ違うのが正しい。
- `credentialRevision` は 1,000,000,000 まで受け付ける。操作（1つずつ進む）では届かず、受け付けた後に進め続けても int の上限に届かない値にした（#1257 の申し送り）。`rolesRevision` と `usageRevision` は、履歴の行数と同じことを確かめるので、別の上限は置かない。規則の符号は `tenant-export.md` 34節。
- 申請の時刻と決定の時刻の前後、期限、共有を思わせる利用者ID、申請者が今も管理者かは、取り込みで確かめない（正しい書き出しを拒むため）。
- `not_issued` の人も、取り込むと `awaiting_reissue` になる。停止・無効はそのまま残る。`--reissue-imported-admin` は `active` の管理者だけに使えるようにする。
- 行を鍵でまとめる前に、重なりを規則の符号つきで拒む。
- 往復の試験には、**API で登録した職員**・降格した申請者・停止中の人・無効の人・運用者が戻した人・却下と期限切れと `requester_changed` の申請・**承認済みの兼務と権限の設定の申請**（承認待ちだけにしない）を含める。

## 15. ほかのモジュールへの影響

`IStaffDirectory`（公開の口）の意味を次のように決める。使う側のコードは、BillingLink の1か所のほかは変えない。

| 口 | 停止・無効の職員 |
| --- | --- |
| `ListActivePhysiciansAsync`・`ListStaffWithOperationAsync` | 含めない |
| `IsActivePhysicianAsync`・`CanStaffPerformAsync` | `false` |
| `GetStaffOperationStatesAsync` | 「できない」 |
| `GetDisplayNamesAsync`・`GetRolesAtAsync` | 今までどおり返す（過去の記録の表示） |
| `HasPhysicianRoleAsync`（足す。医師の職種があるか。利用状態は見ない） | `true`（職種は残る）。BillingLink の対応づけだけが使う |

- 検査結果の未確認の一覧（LV-10）は、Orders を変えずに `reviewerActive = false` になる。実装Aで、停止・無効の医師の場合を試験に足し、HZ-527 の「確かめている試験」に名前を足す。あわせて、HZ-527 の「まだ確かめていないこと」の「#84 までは見分けられない」「休みは #84 の後も表せない」と、確認メモの同じ文（3.3、6.6、15節など）を直す。
- **BillingLink（レセコンの医師コードの対応づけ）**：対応づけは今 `IsActivePhysicianAsync` を求める（`MappingOperations.cs`）。このままだと、対応づけの前に停止・無効にした医師の受付をレセコンへ送れず（`physician-link-missing`）、無効の医師の対応も直せない。実装Aで、確かめを `HasPhysicianRoleAsync` に替え、停止・無効の医師にも対応づけ・付け替えをできるようにする。診療を行った医師の符号を送るためのもので、その人が今ログインできるかとは関係がない。
- **登録の誤りで登録し直した医師の医師コード**：1つの医師コードは1人だけで、対応を外す口がない。登録し直した人に同じコードを付けるには、古い職員の受付の送信がすべて終わったのを確かめ、古い職員をレセコンで使っていない符号に付け替えてから、新しい職員に対応づける。古い受付の中途データを後から送り直すと、その使っていない符号で送られる。模擬の相手は知らない符号を拒むが、実際のレセコンの振る舞いは【要確認】。対応を職員から職員へ移す口は別のチケットにする（22節の9）。
- **CareSupport（継続管理）**：主担当を停止している間に抽出された作業は、担当なしで作られ（`ExtractionService.cs`）、停止を解いても主担当には戻らない。「担当なし」の一覧に出るので見えなくはならないが、解除した後に割り当て直しが要る。停止の窓の文と手順書に書く。
- 確認メモ 3.3 は「休みは表せない」としていた。長い休みは利用停止で表せるようになる（その間はログインできない）。数日の休みは今までどおり表せない。
- 資格情報が未発行の医師は `active` なので、候補に出る（着任の前に予約の担当にできる）。
- **残っている仕事**：次のことは、書いた本人しかできない（`record-corrections.md` 15節の3、`prescriptions.md` 15.12・15.14、`preinterview.md` の未決事項1）。無効にする窓（20.6）の項目は、この表から作る。

  | 本人だけに限る操作（ほかの人には 403） | 符号 | 残ると起きること | 当たる職種 |
  | --- | --- | --- | --- |
  | 記録・処方・検査の指示・栄養指導の依頼の下書き（訂正の下書きを含む）の確定・破棄 | `not-draft-author` | その受付を閉じられない。処方と指示の下書きは、同じ受付でほかの医師の記録の確定も止める（409 `open-prescription-drafts`・`open-order-drafts`） | 医師 |
  | 栄養指導の記録の下書きの確定・破棄 | `not-draft-author` | その受付の会計を送れない（409 `open-nutrition-record-drafts`） | 管理栄養士 |
  | 確定した記録の訂正・取消 | `not-record-author` | 別の患者に書いた記録が有効なまま残る | 医師、管理栄養士（栄養指導の記録） |
  | 確定した処方の訂正・取消 | `not-prescription-author` | 別の患者に確定した処方が「今の処方」として残り、次回に写されうる | 医師 |
  | 確定した検査の指示・栄養指導の依頼の取消 | `not-order-author` | 次の受付で不要な採血をしうる | 医師 |
  | 予診の訂正・取消（予診に下書きはない） | `not-preinterview-author` | 別の患者に書いた測定値が残る | 看護師・医師・管理栄養士（身長・体重） |

  文書の下書きも保存と確定は書き手だけ（`not-draft-author`）だが、破棄・訂正・取消はほかの医師ができるので（`documents.md` 6.6）、窓には出さない。

  医師を無効にすると、本人が戻らない限り、下書きの残った受付を閉じられず、別の患者に誤って出した処方・指示も取消せない（HZ-124・HZ-506・HZ-531・HZ-533）。**無効から戻せることは、この対策にならない。** 本人が戻って自分で片付けるときにだけ役に立つ。退職・死亡した本人の代わりに、ほかの人が使うために戻してはならない（その人の名前で確定・取消することになり、誰がいつ確定したかが偽りになる）。**停止を解除して使うのも同じ**で、解除は1人でできる分、起きやすい。8.2 の手順では2人の管理者がそろえばできてしまうので、機械では止まらない。停止を解除する窓・無効にする窓の文（20節の P4）、戻す申請と承認の窓の文（P5）、手順書で止める。

  この設計では、無効にする窓で上の表の項目を職種ごとに文で知らせ、退職の前に本人に片付けてもらうよう促す。無効にする管理者は記録を読めないので、文だけでは残っているかを確かめられない。件数を出す口は、本番の前に作る（22節の3）。

## 16. 途中で失敗したとき

- 変更・履歴・決定・監査は1つのトランザクションなので、途中で止まれば何も変わらない。画面は一覧を読み直して確かめる。
- 監査が書けなければ、変更も取り消す（ADR-0012）。停止も同じ。監査の故障で停止できないときは、運用者がコンテナを止める。
- 二重送信と同時の操作は 6.3。2人の管理者が互いを停止したときは、後の人が 403 になる（ロックの後に、自分が使える管理者かを読み直す）。

## 17. 残る限界

1. 管理者が1人の医療機関では、その人が医師になりすませる（認可メモ 7.1 と同じ）。兼務が `true` なら、架空の2人目を作ることもできる。監査・`reset_and_enrol` の抽出・画面の常時の表示で気づけるようにするだけである。
2. 管理者2人が示し合わせれば、何でもできる。
3. 1人の管理者が、ほかの全員を利用停止にして診療を止められる。できることは妨害までで、なりすましはできない。運用者が `--recover-admin … --suspend …` で戻す（12節）。
4. 兼務が `true` で管理者が2人以上いるとき、1人の管理者が、ほかの職員に医師の職種を付けられる。資格情報の歯止めと、ほかの管理者への知らせ（9節）で補う。
5. 運用者は、所有者の接続で何でもできる。記録は残るが、記録そのものも書き換えられる（ADR-0012・0013 の範囲）。
6. 停止しても、動いている要求と、すでに画面に出ている患者の情報は消えない。
7. 運用者をだまして `--disable-user` を打たせれば、ほかの管理者を数から外せる。変える前に最後の停止（誰が・いつ）を出し（12節）、手順書で本人確認を求めるが、機械では止まらない。
8. 退職した職員の書きかけの記録と、取消せない処方・指示・予診・栄養指導の記録が残る（15節）。停止や無効の人を戻してほかの人が使うことも、2人の管理者がそろえば機械では止まらない。監査と、本人・ほかの管理者への知らせ（9節）に残る。
9. 共用の端末で、承認する管理者がログインしたまま離れると、申請した人が自分で承認を押せる。自動ロックで減らすだけである（22節の7）。
10. 運用者をだまして `--trust-source` に攻撃する側の接続元を認めさせると、その接続元は30日間、なじみのない接続元の合計のロックを受けない。その接続元からの続けての失敗のロックは残り、パスワードと2つ目の要素も要る。認めたことは、監査・本人とほかの管理者への知らせに残る。取り消すコマンドは作らない。
11. 管理者が全員、本人として戻れない診療所（1人だけの管理者の死亡など）は、どのコマンドでも管理者を持てない。`--recover-admin` は本人に渡すもので、ほかの人が使うために使ってはならない（22節の13）。

## 18. 危険事象の候補

番号は実装の PR で決める（新しい領域「職員の管理と権限」として HZ-801〜 を提案する）。実装の PR は、受け持つ行を `hazards.md` に書くか、回す先を PR 本文に書く。

| 候補 | 起こりうること | 対策 | 確かめ | 受け持つ PR |
| --- | --- | --- | --- | --- |
| (a) | 退職した職員・乗っ取られた人が入り続ける | 停止・無効化で、ログインとセッションの両方を止める | SA-1〜4 | A |
| (b) | 診療中の医師を誤って停止・無効にし、カルテもアレルギーも見られず、記録と処方を確定できない | 停止の解除は1人で即時。1人で無効にするには停止を経る（4.1）。無効まで進めた誤りは、別の管理者の承認か、運用者の `--reactivate-user` で戻す。窓に氏名・利用者ID・職種・今ログイン中か（10.1）を出す | SA-5・SA-18・SA-44、画面 | A・D・E・G |
| (c) | 医師を無効にし、下書きの残った受付が閉じられず、別の患者に誤って出した処方・指示も取消せない（処方が次回に写される。次の受付で不要な採血をしうる）。看護師・管理栄養士を無効にし、別の患者に書いた予診・栄養指導の記録を取消せない。または、片付けるために、ほかの人が停止・無効の職員を戻してその名前で確定・取消する | 無効にする前に本人に片付けてもらう窓の文（15節の表の項目を職種ごとに）、停止を解除する窓・戻す窓の文と手順書（ほかの人に使わせるために戻さない）。**残る危険：本人が戻らなければ片付かない**（HZ-124・HZ-506・HZ-531・HZ-533 と同じ。取消を広げるかは本番の前に決める）。HZ-124 の本文には処方と予診がないので、受け持つ PR で足す | 画面 | G、22節の3 |
| (d) | 1人の管理者が医師になりすまして記録を確定する | 不変条件2・3、守る変更、自分を対象にできない | SA-10〜16・SA-30 | A・B |
| (e) | 誰もログインできず、診療の記録を読めない | 不変条件1、運用者のコマンド | SA-6・SA-31・SA-40〜44 | A・B・D |
| (f) | 使っていない医師に検査結果の確認が残り、誰も見ない（HZ-527） | LV-10 | SA-7 | A |
| (g) | 職種を取り違えて付け、医師でない人が処方・確定できる | 承認する人に、前後の職種と、対象の氏名・利用者ID を見せる（同じ氏名の職員を取り違えない）。ほかの管理者への知らせ | SA-11・SA-19、画面 | B・E・G |
| (h) | 承認が進まず、着任した医師が働けない | 承認できる人の数を返す。却下の理由。期限 | SA-17、画面 | B・G |
| (i) | 停止・無効にした医師や登録し直した医師の受付を、レセコンへ送れない（会計が遅れる） | 停止・無効の医師にも医師コードを対応づけられる（15節） | SA-71 | A |

## 19. どう確かめるか

リスクAなので、受入テストは実装ごとに `qa` が先に書く。

| 番号 | 確かめること | PR |
| --- | --- | --- |
| SA-1 | 停止・無効の人は、正しい資格情報でも、利用者がいないときと同じ 401 | A |
| SA-2 | 停止・無効化の後、その人の今のセッションの次の要求が 401。`end_reason` が残る | A |
| SA-3 | ログインと停止を同時に行い、どちらの順でも有効なセッションが残らない | A |
| SA-4 | 停止・無効の人の行・職種・過去の記録の表示名が残る。アプリの接続では消せない | A |
| SA-5 | 停止と解除を1人の管理者でできる。古い版番号は 409。停止の送り直しが、解除の後に効かない | A |
| SA-6 | 使える管理者を0人にする停止・無効化・降格は 409。2つ目の要素を外した管理者は数えない | A・B |
| SA-7 | 停止・無効の医師が候補に出ず、`reviewerActive` が `false`（LV-10） | A |
| SA-8 | 自分を対象にした再設定・2つ目の要素の登録・解除は 409 で、拒否の記録が増える。無効の人への再設定・登録・ロックの解除は 409 `user-disabled`、停止中の人にはできる | A |
| SA-9 | 別の医療機関の職員・申請は、すべての口で 404。中身が変わらない（`AuthorizationCases` に足す） | 各 |
| SA-10 | 兼務 `false`：どの職種の変更も、別の管理者の承認まで効かない | B |
| SA-11 | 履歴に申請者・承認者・日時・前後が残り、承認者のない行は DB が拒む（CHECK を1つずつ、NULL を含む行で当てる）。却下された申請を指す行、決めた人と違う `approved_by`、申請した人と違う `changed_by` の行も、外部キーが拒む。履歴の種類・対象・値が申請と同じ | B・F |
| SA-12 | 4.4 の表の全部の組（兼務 × ほかの管理者 × 守る変更）を1つずつ | B |
| SA-13 | 停止した管理者は「別の管理者」に数える。限界の試験を「止まる」側に書き換える | A・B |
| SA-14 | `stale`・`expired`・`requester_changed` の申請は承認できない。無効化の申請の後の停止では `stale` にならず、無効化と戻しを挟むと `stale` になる。**申請 → 申請者を停止 → 資格情報を替える → 解除 → 承認は 409**。停止せずに、再設定・2つ目の要素の付け替えや解除・本人のパスワードの変更・職種の付け外しだけを挟んだ場合も、1つずつ 409。`requester_changed` の間に同じ対象の別の申請を作り、停止を解いても、承認待ちは1つのまま | B |
| SA-15 | 同じ申請を2人が同時に承認・却下しても、決定は1つ、適用は1回 | B |
| SA-16 | 兼務を1人で `true` にできない（T-S11） | B |
| SA-17 | 承認できる人がいないときに、それが応答で分かる | B |
| SA-18 | 診療中の医師（管理者でない）を、有効のまま無効にする要求は 409 `suspend-first` で、セッションも状態も変わらない。停止で止まった医師は、兼務 `false` で別の管理者がいなくても、1人の管理者が解除してすぐ戻れる。DB も、`active`→`disabled` の `not_required` の行を拒む | A |
| SA-19 | 決まった応答：409 `change-pending`、同じ申請の送り直しの 202、承認・却下・取り下げの送り直しの 200（適用は1回）、409 `already-decided`・`staff-disabled`、申請者でない人の取り下げの 403 と拒否の記録。申請の応答に、対象と申請者の氏名・利用者ID、理由・前後・決定がある。`approveBlockedBy` が、4.3 の状態と自分の申請（4.4）の1つずつで正しく、NULL のときだけ承認が通る | B |
| SA-20 | 職員のない利用者を作れない（API と DB） | C |
| SA-21 | 登録 → 職種の承認 → 2人で資格情報 → 本人のログイン、まで通る。`not_issued` では入れない | C |
| SA-22 | 登録の二重送信、違う中身、使われている利用者ID、共有を思わせる利用者ID、氏名の長さ（40文字は通り、41文字は 400）と見えない文字・向きを変える文字の 400。そのような氏名の入った書き出しは取り込める | C |
| SA-23 | `--reissue-imported-admin` が `not_issued` の管理者に使えない | C |
| SA-24 | 唯一の管理者が、兼務を許された後に2人目を最後まで作れる | C |
| SA-25 | 2つ目の要素の登録・再登録は、`identityVerificationMethod` がない・空・200文字を超えると 400 で、鍵が変わらない。通れば `second_factor_change` に残る | C |
| SA-30 | 順番を変える試験（下） | B |
| SA-31 | 同時の操作：AとBが互いの2つ目の要素を外す、AがBを停止するのとBがAの再設定・2つ目の要素の解除をする、AとBが互いを再設定する。どれも、どちらの順でもデッドロックにならず、後の人は 403 で拒否の記録が残り、使える管理者が1人以上いる。ロックを待つ間にセッションを終えられた要求も 403 | A |
| SA-40 | 唯一の管理者を `--recover-admin` で戻せる。前のパスワード・鍵・セッションは使えない。**止めた側の管理者Aが、Bの停止を繰り返し送り続けている間でも**、`--recover-admin B --suspend A` の1回でBが戻り、Aの後の要求はすべて通らない | D |
| SA-41 | `--unlock-user` の後に入れる。`--trust-source` の接続元は、攻撃が続いても止められない。認めたことを、監査だけでただの解除と見分けられる | D |
| SA-42 | コマンドが監査に `system` で残り、連鎖の番号と日時が出る。どのコマンドの理由も、監査の対象の行に残る。変える前に最後の利用状態の変更が出て、打ち直しが違えば何も変わらない。出力とログに秘密が1回を超えて出ない | B・D |
| SA-43 | `--allow-self-approval` は数える管理者が2人以上なら断る。**もう1人が停止中のとき、もう1人の2つ目の要素が外されているとき**も断り、誰がいつ止めた・外したかを出す。もう1人を `--disable-user` で無効にした後は通る（この場合だけ D） | B・D |
| SA-44 | 兼務 `false` で別の管理者が承認できない間に、誤って停止から無効まで進めた医師を、`--reactivate-user` で戻すと、前のパスワードと鍵でログインし、書きかけの記録を確定できる。管理者の職種がある人・無効でない人には断る | D |
| SA-50 | 一覧の項目（6.5 を含む）、無効の人が含まれること、登録した人（運用者が作った人は NULL）、`lastRolesRequest` が承認待ち・承認済み・却下（理由）・取り下げ・期限切れ・前提が変わったの1つずつで正しいこと、`ownPendingRequests`、CSV の式の無害化。今ログイン中かが、無操作の時間を過ぎたセッションでは `none` になる | E |
| SA-51 | 管理者だけの操作がすべて権限の一覧に出る | E |
| SA-52 | 9節の表の全部の種類が本人・ほかの管理者に出て、自分が行ったことは出ない。確かめても90日は見える。件数の口を呼び続けてもセッションは延びず、中身の口では延びる。`audience` と対象・前後が正しく、管理者でない人にほかの管理者あての項目と `pendingApprovals` が返らない。`pendingApprovals` が一覧の承認待ちの数と同じ | E |
| SA-53 | **予告と実際が合う**：`approval` の `guarded`・`normal` と `approversAvailable` が、兼務 × ほかの管理者（いない・使える・停止中・2つ目の要素なし）の全部の組で、実際に申請したときの 200／202 と合う。`credentialActions` の4つの値が、実際に操作したときの結果（200、409 `needs-another-admin`・`self-target`・`user-disabled`）と合う | E |
| SA-60 | `auth.*` の変更の前後が残る。範囲の外は拒む | F |
| SA-61 | 差の一覧（T-S4）：変更なし、変更あり、履歴のない変更（DB を直接変える）、監査にない変更、**履歴の承認者と監査の行為者が違う変更**、監査が指す行の削除。別の人が承認した正しい変更では差が出ない。確かめるのと職種の変更が重なっても、次の一覧に誤った差が出ない。取り込んだ直後の医療機関で、取り込んだ履歴が差に出ない。見た後に変わったら確かめられない。差の種類（6.5）ごとに1つずつ、前後・申請した人・承認者・理由が返り、写しと監査に氏名が入らない。`settings.read` と `staff.read` のどちらかがなければ 403。`auth.*` を変えた人が続けて「確かめた」にしても、ほかの管理者の知らせに、変更と確かめた記録の両方が出る | F |
| SA-62 | 権限の設定の変更が承認を通る | F |
| SA-70 | 書き出しと取り込みの往復（14節の状態をすべて含む）。古い形の版も読める。取り込みの後、前の承認待ちの申請は承認できない | A・B・C・F |
| SA-71 | 停止・無効の医師にレセコンの医師コードを対応づけ・付け替えでき、その医師の受付を送れる。医師の職種がない人・別の医療機関の職員は今と同じ 400。15節の手順で、登録し直した医師に同じコードを付けられる。その書き出しを取り込める | A |

**順番を変える試験（SA-30）**：管理者3人と医師1人の医療機関で、乱数の種を固定し、次の2つを流す。(1) 管理者1人だけに、登録・停止・解除・無効化・降格・付与・承認・再設定・2つ目の要素の登録と**解除**、**時計を進める（仮のパスワードの期限切れ、申請の期限切れ）**を無作為の順で行わせ、どの時点でも、ほかの「数える管理者」が減らず、その人に医師の職種が付かず、医師のパスワードと鍵の両方がその人の手に渡らない。(2) 3人全員に行わせ、不変条件1・4・5・6がいつも成り立つ。どちらも、兼務 `true` と `false` の両方で流す。

**わざと壊す確かめ**（PR 本文に、壊した箇所と落ちた試験を書く）：停止した管理者を数から外す、承認の時の申請者の版番号の比べを「今、使える管理者か」に替える、`--allow-self-approval` の条件を「使える管理者」に替える、資格情報の操作の勧告ロックを外す、ログインの `usage_status` の条件と `ValidateAsync` の条件を片方ずつ消す、`before_approval` を拒むトリガーを消す、絞り込みを医療機関なしにする。

**今ある試験への影響**：管理者1人で `PUT …/roles` を呼び、すぐ効くことを前提にする試験がある。試験の医療機関を作る補助関数で兼務を `true` にし、版番号を読んでから呼ぶ。管理者の職種を付け外しする試験だけは、2人で承認する補助関数に替える。期待値は緩めない。限界の試験の書き換えは、関門の検知にかかるので `gate-change-approved` を受ける。

**動かして確かめること**：架空の医療機関で、登録から本人の最初のログインまでと、停止・復旧（止めた側が動いたままの場合を含む）を、アプリと運用者のコマンドで通す。

## 20. 画面

体験の設計の F-管理-2（職員の管理）・F-管理-6（安全設定の確かめ）と、全職種の「自分のアカウント」。見本は `design/mocks/sm-*.html`（一覧は 20.1）。18枚を 1366×768 で、一覧と職員は 1920×1080 でも、撮影して目で見た。値・氏名はすべて架空。

この画面は患者に結び付かない。患者の情報を読まない・出さない。取り違えを防ぐ相手は**職員**で、帯2の代わりに、画面の見出し・選んだ行の帯・窓の枠に、いつも**氏名と利用者ID の両方**を出す。

### 20.1 画面と、要る実装の段

P1〜P9 は、この文書のほかの節と実装のチケットが指す番号。画面の記号は SM1〜SM7。

| 面 | 画面 | 見本 | 使う口 | 口がそろう段 |
| --- | --- | --- | --- | --- |
| P1 職員の一覧 | SM1「職員の管理」 | `sm-list` | `GET /api/admin/staff`、出力 | E |
| P2 登録 | SM3「職員を登録する」と窓、SM2 の「最初のログインまで」 | `sm-register`・`sm-register-confirm`・`sm-detail` | `POST /api/admin/staff` | C（SM2 の表示は E） |
| P3 職種の変更 | SM2 の札「職種」と窓 | `sm-roles` | `PUT …/roles`、`…/roles/history` | B |
| P4 停止・解除・無効化・戻す | SM1 の帯と SM2 の札「利用」、窓 | `sm-suspend`・`sm-resume`・`sm-disable` | `POST …/usage`、`…/usage/history` | 停止・解除と、停止中の人の無効化は A。管理者の無効化と、無効から戻す申請は B |
| P5 承認待ちの一覧と承認 | SM4「申請」と窓 | `sm-changes`・`sm-approve`・`sm-approve-reactivate`・`sm-approve-policy` | `GET /api/admin/staff-changes`、承認・却下・取り下げ、`approval-policy` | B |
| P6 資格情報 | SM2 の札「ログインに使うもの」と窓。ロックを解くのは SM1 の帯にも | `sm-password`・`sm-authenticator` | 再設定・2つ目の要素・ロックの解除 | 自分を対象にできないのは A、認証アプリの本人確認は C、誰の番かは E |
| P7 知らせ | SM7「自分のアカウント」（帯1から開く対話） | `sm-notices` | `/api/auth/notices`・`count`・`ack`、`/api/auth/password` | E |
| P8 権限の一覧 | SM5「管理者権限の一覧」 | `sm-privileges` | `GET /api/admin/privileges`、出力 | E |
| P9 安全設定の差 | SM6「安全設定の確かめ」 | `sm-review` | `…/security-review/diff`・`POST` | F |

そのほか、状態ごとの表示の見本 `sm-states`。

**画面の PR（実装G）の分け方**：どの画面も一覧（E）から始まるので、G は E の後に始める。

1. G1：SM1〜SM4（P1〜P6）と SM5（P8）。A〜E が要る。停止・無効化は、間違えたときの戻し方（B の承認と D のコマンド）がそろってから出す（21節）。
2. G2：SM7（P7）。E が要る。
3. G3：SM6（P9）。F が要る。

画面に要る API の項目は 6.5 に足した。足す段も 6.5 に書いた。SM2 が読むのは次の3つで、これにない項目は出さない。

| SM2 の場所 | 読む口と項目 |
| --- | --- |
| 見出し、札「職種」「利用」「ログインに使うもの」 | `GET /api/admin/staff` のその人の行（`rolesRevision`・`usageRevision`・`credentials`・`credentialActions`・承認待ちの申請）。利用の「最後の変更」は `…/usage/history` の先頭 |
| 札「最初のログインまで」の1 | 同じ行の `lastRolesRequest` と承認待ちの申請。承認できる人は、全員の行の `usableAdmin` |
| 同 2〜4 | 同じ行の `credentials`・`credentialActions` と最終ログイン |
| 「履歴」 | `…/roles/history`・`…/usage/history`、登録の行は同じ行の登録日時と `registeredBy` |

### 20.2 置き場と移り方

- 左の行き先の列の「業務」の組に、設定の画面の後ろへ、この順で足す：「職員の管理」、その下に字下げして「申請（承認待ち N件）」「管理者権限の一覧」、最後に「安全設定の確かめ」。前からある設定の項目の位置はずらさない。診療の職種を兼ねる管理者にだけ出る「記録のテンプレート」は、今と同じく組の最後に置き（`record-templates.md` 14.6）、「安全設定の確かめ」はその前に入れる。N が 0 でも件数を出し、読めないときは「（件数を読み込めません）」（体験の設計 3.3）。
- 出し分けは表示の補助（`Can`）で、「職員の管理」「申請」「管理者権限の一覧」は `staff.read`、「安全設定の確かめ」は `settings.read` と `staff.read` の両方。許可はサーバーが決める。
- 帯1の［ロック］の左に［自分のアカウント］を、**全職種に**置く。並びは［システムの状態］［自分のアカウント］［ロック］［ログアウト］。ふつうの長さの氏名なら、1366 で1段に入る。氏名が20字で職種が3つあり、件数も出ると1段に入らないので（見本で確かめた）、氏名と職種の文字だけを2行に折り返し、帯1の高さを伸ばす。ボタンと「試作・架空データ専用」は折り返さず、縮めない。確かめていない知らせがあれば「自分のアカウント（知らせ N件）」とし、注意の形（2px の破線）にする。帯1は「利用者」の区画なので、本人のアカウントの知らせだけを置く。業務の知らせ（申請の件数など）は置かない。
- 移り方：

```
職員の管理 SM1 ─┬─［職員を登録する］──▶ SM3 ──▶ 確かめの窓 ──▶ SM2（登録した人）
                └─ 行を選ぶ ─┬─［職員を開く］（Enter でも同じ）──▶ SM2 ──［職員の管理に戻る］──▶ SM1（同じ行を選んだまま読み直す）
                             ├─［ロックを解く］
                             └─［利用を停止する］／［停止を解除する］──▶ 窓 ──▶ SM1
申請 SM4 ── 行を選ぶ ─┬─［内容を確かめて承認する］──▶ 窓 ──▶ SM4
                      ├─［却下する］［取り下げる］──▶ 窓 ──▶ SM4
                      └─［職員を開く］──▶ SM2
帯1［自分のアカウント］──▶ SM7（対話。今の画面と書きかけの入力は残る）
```

- 件数（申請・知らせ）は `GET /api/auth/notices/count` の1つの口で、ログインの直後と、60秒ごとの自動の読み直し（ADR-0032 の決定4）で読む。この口はセッションを延ばさない。一覧の口（`GET /api/admin/staff`・`staff-changes`）は監査に残り、セッションを延ばすので、画面を開いたとき・［読み直す］・操作の後だけに読む。

### 20.3 言葉と状態

設計メモと API の言葉のうち、職員に通じないものは画面に出さない（UW-1-2）。足した言葉は `ui-writing.md` 6.4、状態の表は `ui-guidelines.md` 4節に、この PR で足した。

| 設計メモの言葉 | 画面の言葉 |
| --- | --- |
| 利用状態 `active`・`suspended`・`disabled` | 有効／利用停止中／無効。操作は「利用を停止する」「停止を解除する」「無効にする」「無効から戻す」 |
| 2つ目の要素、鍵 | 認証アプリ、鍵（QR コードを読み込めないときに入れる文字） |
| 再設定 | 仮のパスワードを出す |
| 未発行・再発行待ち | 最初のログインの準備中／ログインの準備のやり直しが要る（取り込みの後） |
| 兼務 | 申請と承認：別の人が行う／同じ人が行える |
| `pending`・`approved`・`rejected`・`withdrawn`・`expired`・`stale`・`requester_changed` | 承認待ち／承認済み／却下／取り下げ／期限切れ／対象の状態が変わった／申請者の状態が変わった |
| 共有を思わせる利用者ID | 共用に見える利用者ID |
| 適用した人が運用者 | ZERO を動かしている運用者 |

知らない状態は「不明な状態（値）」、知らない権限の種類は「不明な種類（値）」と出す。隠さない。

### 20.4 職員の一覧（SM1）

一覧の型。見出し「職員の管理」、右に［職員を登録する］。

- **絞り込み**：「無効を除く（N）」（既定）・「準備中・承認待ち（N）」・「利用停止中（N）」・「無効（N）」・「すべて（N）」。どれも件数つきなので、既定で無効の人が出ないことが分かる。「準備中・承認待ち」は、無効から戻す申請が出ている無効の人も数える（ほかの絞り込みでは、既定で見えないため）。棚卸しでは「すべて」を選ぶ。右に「HH:MM 時点の内容」［一覧を読み直す］［CSVで保存する］。CSV は絞り込みによらず全員を入れるので、保存した後の知らせに「無効の人を含む全員（10人）を保存しました（08:55）。」と書く。
- **並び**：職種の順（医師・看護師・管理栄養士・医事職員・管理者・職種なし。複数ならその中の最初の職種）、同じなら利用者ID の順。絞り込みの中で状態が変わっても行が動かないように、状態では並べない。
- **列**：選択中 ／ 利用（状態のラベル）／ 氏名と、その下に利用者ID（自分の行は「（あなた）」）／ 職種 ／ ログイン（「ログイン中（最後の操作 08:50）」「画面ロック中（最後の操作 08:31）」「ログインしていない」。2段目に「最後のログイン：…」。一度もなければ「まだない」）／ 印・申請。1366 で横にはみ出さない。氏名と利用者ID は省略せず、長いものは列の中で折り返す（VD-6-2）。
- **印**：「ロック中（09:07 まで）」（失敗の回数によるロック。注意の形）、「最初のログインの準備中」、「ログインの準備のやり直しが要る」、「仮のパスワードの期限切れ」（注意の形）、「共用に見える利用者ID」、「申請：（中身）：承認待ち」。「画面ロック中」と「ロック中」は別のことなので、前者には必ず「画面」を付ける。
- **選んだ行の帯**：氏名・利用者ID・職種・利用・ログイン。左に［職員を開く］［ロックを解く］、右に［利用を停止する］か［停止を解除する］（重い操作の形）。［ロックを解く］はロックされていなければ、自分の行では［利用を停止する］も、押せない形で同じ場所に残し、理由を帯に書く（「自分の利用は停止できません。」）。無効の行の右は［無効から戻す］（申請になるか、すぐ戻るかは窓で言う。20.6）。
- **ロックを解く**：窓を出さずに解く（失うものがなく、もう一度押しても害がない）。完了「架空 花子（ns-hanako）さんのロックを解きました（08:53）。パスワードは変わっていません。」。パスワードを忘れた人には、続けて［職員を開く］から仮のパスワードを出す。

### 20.5 登録（SM3）と、最初のログインまで（SM2）

**SM3「職員を登録する」**：氏名・利用者ID・職種（1つ以上）・理由。条件は入れる前から欄の下に書く。氏名と利用者ID の下には「**登録した後は変えられません。**」を必ず出す（氏名の変更はない。22節の1）。下の帯は［やめる］と［内容を確かめて登録する］。

- 確かめの窓：氏名（20px）・利用者ID・職種・理由の全部と、「この職員を登録し、職種の申請を出します。氏名と利用者ID は、後から変えられません。」。自分で承認できるときは「登録と同時に、職種が付きます。」に替える（6.5 の `approval`。守る変更かどうかで `guarded`・`normal` を選ぶ）。
- 氏名は40文字まで。長い・見えない文字がある：「氏名は 40文字までで入れてください（今 43文字）。」「氏名に、画面に見えない文字が入っています。消して、手で入れ直してください。」。
- 理由の欄の下に「承認する管理者と、本人が読みます。患者の名前などは書かないでください。」。
- 同じ氏名の職員がすでにいれば（無効の人も。空白を除き、全角と半角をそろえて比べる）、窓に注意の印「同じ氏名の職員がほかに1人います」と、その人の利用者ID・職種・利用を出す。同じ人を二重に登録しないため。無効の人なら「また働く人なら、登録せずに、無効から戻す申請を出してください。」を添える。
- 利用者ID の誤り：形が違う「利用者ID は半角の英小文字・数字と . _ - で、3〜64文字で入れてください（例：dr-ichiro）。」、共用に見える「「reception1」は、何人かで使う名前に見えるので登録できません。1人ずつ別の利用者ID を入れてください（例：yamada-h）。」、使われている（409 `login-id-taken`）「この利用者ID は、すでに使われています（無効の人を含む）。別の利用者ID を入れてください。」。大文字を入れたら、欄を離れたときに小文字に直して見せる。

登録が済んだら SM2 に移り、完了「架空 新太（dr-arata）さんを登録しました（08:40）。下の「最初のログインまで」を進めてください。」を出す。

**SM2「職員：（氏名）」**：見出しに氏名・利用者ID・利用の状態・「HH:MM 時点の内容」。札は「最初のログインまで」（準備中の間だけ、幅いっぱいで先頭）、左に「職種」「利用」、右に「ログインに使うもの」「履歴」。

「最初のログインまで」は4行。列は、手順・今の状態・**誰の番か**・操作。

| 手順 | 今の状態 | 誰の番か |
| --- | --- | --- |
| 1. 職種の承認 | 承認待ち（中身・申請した人・時刻）／承認済み（承認した人・時刻）／却下（却下した人・理由の全文。［職種を変える］で出し直す）／取り下げ／期限切れ／承認できない（20.7 の理由の文） | 承認できる管理者の氏名。自分が承認できるなら「あなた」と［申請を見る］ |
| 2. 仮のパスワード | まだ／出した（時刻・出した人・期限）／期限切れ | 「あなた」と［仮のパスワードを出す］、または別の管理者の氏名と理由「（3をあなたが行ったため）」 |
| 3. 認証アプリの登録 | まだ／登録した（時刻・登録した人） | 同じ形（「（2をあなたが行ったため）」） |
| 4. 本人のログイン | まだ | 本人（2と3の後） |

- 誰の番かは、`credentialActions` と `usableAdmin`（6.5）から出す。画面で推し量らない。名前を出すのは、その操作ができる管理者全員（3人以上なら「架空 守・架空 助」と並べる）。
- 札は、4 が済み、職種が付いたら消す。消した後も履歴に残る。
- 「履歴」は、登録・職種の変更・利用の変更を1つの表に新しい順に並べる：日時、したこと（「登録した」、「利用：有効 → 利用停止中」「職種：看護師 → 看護師・医事職員」）、申請した人・承認した人・理由。運用者のコマンドは「ZERO を動かしている運用者」。この仕組みより前の行（`before_approval`）は「承認の記録なし（この仕組みより前）」。登録した人が NULL なら「登録した人の記録なし」。

### 20.6 職種・利用を変える窓（P3・P4）

どの窓も、確かめのダイアログの型（VD-5-7）で、患者の枠の代わりに**対象の職員の枠**（氏名 20px・利用者ID・職種・利用・ログイン中か）を置く。窓を開くときに `GET /api/admin/staff` を読み直し、「ログイン中（最後の操作 08:50。08:52 時点）」の形で時刻を添える。同じ氏名の職員がほかにいれば、枠のすぐ下に注意の印と、その人の利用者ID・職種を出す（取り違えの手がかり。無効の人も数える）。最初のフォーカスは見出し。中身だけがスクロールし、枠・起きることの文・押せない理由・下の列は留める。「結果が分からない」などの知らせは、押せない理由の場所に出す（理由は入力済みなので、2つは同時に出ない）。1366×660 に最も長い氏名（40字）と利用者ID（64文字）を当てて撮り、枠とボタンが収まることを確かめた（中身はスクロールする）。

| 窓 | 何が起きるかの文 | そのほか |
| --- | --- | --- |
| 利用を停止する | 「すぐにログインできなくなり、開いている画面も使えなくなります。停止は、管理者1人で解除できます。」 | ログイン中なら注意「今ログイン中です。保存していない入力は失われます。診察中でないかを確かめてください。」。**画面ロック中でも出し**、「今ログイン中です（画面ロック中）。…」とする（診察の途中でロックがかかった医師を、診察中でないと読まないため）。理由の欄の下に、下の「停止で残ること」 |
| 停止を解除する | 「すぐにログインできるようになります。職種は、今のまま（医師）です。」 | 最後の停止（日時・した人・理由）。注意「**本人が使うときだけ**解除してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。」と「端末をなくした、だれかに使われたおそれで止めたときは、先に仮のパスワードと認証アプリを替えてください。」（［職員を開く］で替えられる。停止中もできる）。チェックは置かない（誤って止めた医師を、すぐ戻すため） |
| 無効にする（管理者でない人。停止中だけ） | 「もう使わない職員にします。**管理者1人では戻せません**（戻すには、別の管理者の承認が要ります）。急がなければ、停止のままでかまいません。」 | 下の「本人にしかできないこと」とチェック |
| 無効にする（管理者の職種がある人） | 「申請を出します。別の管理者（（氏名））が承認するまで、無効になりません。」。有効なら「急ぐときは、先に利用を停止してください。」、停止中なら「停止のままなので、承認されるまでもログインはできません。」、自分なら「承認されると、あなたはログインできなくなります。」を続ける | 同上（文は、停止中・有効・自分で分ける） |
| 無効から戻す | 承認が要る：「申請を出します。別の管理者（（氏名））が承認するまで、戻りません。」、自分で承認できる：「すぐに有効に戻り、ログインできるようになります。職種は、前のまま（医師）です。」 | 注意「**本人がまた働くときだけ**戻してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。」とチェック「本人がまた働くことを確かめた」 |
| 職種を変える | 承認が要る：「申請を出します。別の管理者（（氏名））が承認するまで、職種は変わりません。」、自分で承認できる：「すぐに職種が変わります。」 | 今の職種を入れた状態のチェックの欄と、前後の表（今の職種・変えた後・変わるところ）。変わるところは 2px の実線の枠で「付く：医師」「外れる：看護師」 |

- **停止で残ること**（停止の窓）。全員に「その人の端末にもう出ている内容は、次の操作か自動のロックまで残ります。」「停止中に拾った継続管理の作業は「担当なし」で作られ、停止を解除しても担当は戻りません。」。医師の職種があれば、その前に次の2つを出す。
  - 「書きかけの処方・指示が残っていると、ほかの医師も、その受付の記録を確定できません。停止を解除すると、本人が続けられます。」
  - 「この人が確認する検査結果は、ほかの医師が「全部の未確認」から確認できます。医師に伝えてください。」（無効にする窓にも出す）
- **本人にしかできないこと**（無効にする窓。15節の表と同じ中身）。職種によって出す行を変え、職種が複数なら合わせて出す。医事職員・管理者だけの人には、この注意とチェックを出さない。

| 職種 | 項目 |
| --- | --- |
| 医師 | 「書きかけの記録・処方・検査の指示・栄養指導の依頼の、確定と破棄（残ると、その受付を閉じられません。処方と指示は、ほかの医師の記録の確定も止めます）」「確定した記録と処方の、訂正と取消（別の患者に出した処方も、取消せないまま残ります）」「確定した検査の指示・栄養指導の依頼の取消（残ると、次の受付で検査をすることがあります）」「この人が記録した予診の、訂正と取消」 |
| 看護師 | 「この人が記録した予診の、訂正と取消（残ると、誤った測定値がそのまま読まれます）」 |
| 管理栄養士 | 「書きかけの栄養指導の記録の、確定と破棄（残ると、その受付の会計を送れません）」「確定した栄養指導の記録の、訂正と取消」「この人が記録した予診（身長・体重）の、訂正と取消」 |

- 項目の前後の文は、対象の状態で分ける。どれも「次のことは、本人にしかできません。」（自分なら「次のことは、あなたにしかできません。」）で始める。

| 対象 | 項目の後の文 | チェック |
| --- | --- | --- |
| 停止中の人 | 「残っていれば、停止を解除して、**本人に**片付けてもらってください。本人が来られなくても、ほかの人がこの人の名前で片付けてはいけません（だれが確定したかが、事実と違ってしまいます）。来られないときは、停止のままにするか、残っていることを理由に書いて進んでください。」 | 「本人に、残っていないことを確かめた（確かめられないときは、そのことを理由に書いた）」 |
| 有効な人（管理者の職種がある人の申請） | 「残っていれば、申請を出す前に、本人に片付けてもらってください。ほかの人がこの人の名前で片付けてはいけません（だれが確定したかが、事実と違ってしまいます）。」 | 同じ |
| 自分 | 「残っていれば、申請を出す前に片付けてください。承認された後は、だれも片付けられません。」 | 「残っていないことを確かめた（残るときは、そのことを理由に書いた）」 |

  チェックを入れるまで押せない。
- **理由の欄**：停止・解除・無効・戻す・職種のどの窓でも、欄の下に「本人も、後で［自分のアカウント］で読みます。患者の名前などは書かないでください。」と書く（申請になるなら「承認する管理者と、本人が読みます。…」）。停止の窓では「疑いを調べている途中なら、理由は「確認のため」などにしてください。」を足す。知らせ（9節）に理由が出るので、書いたことが相手に伝わるのを、書く前に分かるようにする。
- **実行のボタンの名前**は、起きることに合わせる。すぐ変わるなら［職種を変える］［無効にする］、申請になるなら［申請を出す］。どちらになるかは 6.5 の `approval` で決め、**応答が予告と違ったら応答に従う**（200 なら「変えました」、202 なら「まだ変わっていません」）。
- 医師か管理者の職種が付く・外れるとき、窓に注意を出す。医師が付く：「処方・検査の指示・記録を、医師として確定できるようになります。」、管理者が付く：「職員の登録・停止と、ほかの人の仮のパスワードを出せるようになります。」、医師が外れる：「この人が書いた記録・処方・指示は、書きかけの確定と破棄も、確定したものの訂正と取消も、だれにもできなくなります。先に本人に片付けてもらってください。」、看護師・管理栄養士が外れる：「この人が記録した予診は、訂正も取消もできなくなります。」「この人が書いた栄養指導の記録は、確定・破棄・訂正・取消ができなくなります。」（変えた後の職種でもできるなら出さない）。
- 承認待ちの申請がある職員の［職種を変える］は押せない形にし、「承認待ちの申請があるので、職種を変えられません。」と［申請を見る］を出す。無効の職員では「無効の職員です。先に、無効から戻してください。」。有効な（管理者でない）職員の［無効にする］は押せない形で「先に利用を停止すると、無効にできます。」。

**結果の知らせ**（一覧・札の上に出し、フォーカスを移す。次の操作まで消さない）：

- 200：完了「架空 一郎（dr-ichiro）さんの利用を停止しました（08:53）。」「架空 栄（nt-sakae）さんの職種を変えました（09:01）：管理栄養士 → 管理栄養士・医事職員」。
- 202：**完了の形にしない。** お知らせ「架空 栄（nt-sakae）さんの職種を変える申請を出しました（09:01）。**まだ変わっていません。**別の管理者（架空 守）に承認を頼んでください。期限は 2027/01/02 09:01 です。」。札の「申請」にも「承認待ち」が残る。

### 20.7 申請の一覧と承認（SM4。P5）

一覧の型。見出し「申請」、その横に「申請と承認：別の人が行う」か「申請と承認：同じ人が行える」と［この決まりを変える］、右に［職員の管理に戻る］。

- **絞り込み**：「承認待ち（N）」（既定。左の列の件数と同じ数）・「承認できない（N）」（期限切れ・対象の状態が変わった・申請者の状態が変わった）・「済んだもの」（承認済み・却下・取り下げ）・「すべて」。
- **列**：状態 ／ 申請の中身（「付く：医師」と「職種なし → 医師」、「無効にする」、「無効から戻す」、「申請と承認を同じ人が行えるようにする」、「権限の設定：（設定の名前）」と前後の値）／ 対象の職員（氏名・利用者ID。対象のない種類は「医療機関」）／ 申請した人（氏名・利用者ID）／ 申請した日時と期限。古い順（期限の近い順）。
- **選んだ行の帯**：対象の氏名・利用者ID（対象のない種類は「医療機関の決まり」で、［職員を開く］を出さない）、中身、申請した人、理由の全文。左に［職員を開く］、右に［却下する］［内容を確かめて承認する］。自分の申請なら、右は［取り下げる］。自分の申請で、自分で承認もできる（同じ人が行える）ときは［取り下げる］［内容を確かめて承認する］。
- ［却下する］［取り下げる］は、`canReject`・`canWithdraw` が偽なら押せない形にする（期限切れは、却下も取り下げもできない。4.3）。**済んだ申請**を選んだ帯は、結果・決めた人・日時・却下の理由を出し、右のボタンを出さない。
- **承認できない理由**（帯に文で出し、［内容を確かめて承認する］を押せない形で残す。`approveBlockedBy`）：

| `approveBlockedBy` | 帯の文 |
| --- | --- |
| `own_request` | 「自分が出した申請です。別の管理者（（氏名））が承認します。」（いなければ 20.12 の「承認できる人がいない」） |
| `expired` | 「承認できません：期限（2026/12/29 19:02）を過ぎました。必要なら、もう一度申請を出してください。」 |
| `stale` | 「承認できません：申請した後に、対象の職員の職種か利用が変わりました。今の内容を確かめて、必要なら、もう一度申請を出してください。」（兼務・権限の設定なら「対象の設定が変わりました」） |
| `requester_changed` | 「承認できません：申請した後に、申請した人（（氏名））の職種・利用・パスワードなどが変わりました。必要なら、もう一度申請を出してください。」。**だれが出し直すかは書かない**（申請した人が乗っ取られていたかもしれず、同じ中身を出し直すよう促さない） |

- **承認の窓**：対象の枠、**承認すると何が起きるか**（下の表。5つの種類すべてに置く）、今と後の表、申請した人（氏名・利用者ID・職種）、日時・期限、理由。対象が自分なら、枠の下に「対象はあなたです。」。対象の職員がいない2つの種類では、枠に「医療機関の決まり」と、その名前を職員の氏名と同じ大きさで出す。

| 種類 | 何が起きるかの文 | 注意とチェック |
| --- | --- | --- |
| 職種 | 「承認すると、すぐに職種が変わります。戻すには、もう一度申請と承認が要ります。」 | 職種が付く・外れるときの注意（20.6）。医師が付くなら「この人が医師であることを確かめてください。」を足す |
| 無効にする | 「承認すると、すぐに無効になり、ログインできなくなります。戻すには、もう一度申請と承認が要ります。」 | 「本人にしかできないこと」（20.6。停止中・有効・自分で文を分ける） |
| 無効から戻す | 「承認すると、すぐに有効に戻ります。前の職種（医師）のまま使えます。」 | 20.6 の注意と、チェック「本人がまた働くことを確かめた」 |
| 申請と承認を同じ人が行えるようにする | 「承認すると、すぐに、申請と承認を同じ人が行えるようになります。「別の人が行う」に戻すのは、管理者1人でできます。」 | 注意「**管理者1人だけで、次のことができるようになります**：ほかの職員に医師などの職種を付ける・外す／管理者でない無効の職員を戻す／職種に許す操作を変える。管理者の職種の付け外し、自分に医師を付けること、管理者を無効にする・戻すことは、ほかに管理者がいる間は、別の管理者の承認が要るままです。**管理者が2人以上いるなら、ふつうは要りません。**」 |
| 権限の設定 | 「承認すると、すぐに、「（操作の名前）」をできる職種が変わります。」 | 今と後の表に、できる職種を全部書き、変わるところに「できるようになる：看護師」「できなくなる：医事職員」。代行入力なら「医師が確定するまでは、正式な記録・指示になりません。」を足す |

- 権限の設定の操作の名前は、画面の対応表で持つ：`staff.patient_registration_roles` 患者の登録・基本情報の訂正（医師・医事職員はもともとできる）、`staff.delegated_entry.record`・`.prescription`・`.lab_order`・`.procedure` 代行入力（記録・処方・検査・処置）、`staff.prescription_print_roles` 処方箋の印刷（同左）。**対応表にない設定・知らない職種が入った申請は、［承認する］を押せない形にし**、「不明な設定（キー）です。何ができるようになるかを出せないので、この画面では承認できません。ZERO を動かしている運用者に伝えてください。」と出す。却下はできる。
- 承認する人の判断だけが守りになる申請なので、上の2つの種類も、理由だけでなく起きることを必ず文で出す。
- **却下の窓**：同じ枠と中身、理由の欄（必須。「申請した人が読みます。」）、［却下する］。**取り下げの窓**：同じ枠と中身、「申請を取り下げます。職種・利用は変わりません。」、［取り下げる］。
- **［この決まりを変える］**：今の決まり、変えた後、理由の窓。「別の人が行う」→「同じ人が行える」は「申請を出します。別の管理者（（氏名））が承認するまで変わりません。」と、承認の窓と同じ「管理者1人だけで、次のことができるようになります」の注意、［申請を出す］。逆は「すぐに変わります。」［別の人が行うに変える］。ほかに管理者がいないときは、申請も出せる（6.4）が、承認できる人がいないので、窓に運用者への頼み方（20.12）を先に出す。

### 20.8 ログインに使うもの（P6）

札「ログインに使うもの」に、パスワード（本人が決めたもの／仮のパスワード（期限）／仮のパスワードの期限切れ／まだない）、認証アプリ（登録済み／まだ登録していない）、ロック（されていない／ロック中（時刻まで））と、［仮のパスワードを出す］［認証アプリを登録する］（登録済みなら［認証アプリを登録し直す］）［ロックを解く］。

- 自分の画面では3つとも押せない形にし、「自分のものは、ここでは変えられません。パスワードは帯の［自分のアカウント］で変えます。認証アプリは別の管理者に頼んでください。」。ほかに管理者がいなければ、後の文を「認証アプリは、ZERO を動かしている運用者に頼んでください。」に替える。
- `needs_another_admin` のときは、もう片方を押せない形にし、「仮のパスワードをあなたが出したので、認証アプリは別の管理者（架空 守）が登録します。」（逆も同じ形）。押した後に 409 `needs-another-admin` が返ったときも同じ文を窓に出す。無効の職員では「無効の職員です。」。停止中はできる。
- **外す操作（［認証アプリを外す］）は置かない。** 端末をなくしたときは、停止と登録し直しで足りる。外すだけでは、その人が入れなくなるだけになる。口は残る。

**出す前の窓**：対象の職員の枠、何が起きるか、**本人確認の方法***（1〜200文字。例「本人が目の前にいて、顔を知っている」。`identityVerificationMethod`。欄の下に「身分証の番号は書かないでください。」）、［仮のパスワードを出す］／［認証アプリを登録する］。

- 仮のパスワード：「今のパスワードはすぐに使えなくなり、開いている画面も使えなくなります。仮のパスワードは24時間使えます。」
- 認証アプリ（登録し直し）：「今の認証アプリはすぐに使えなくなり、開いている画面も使えなくなります。本人のスマートフォンが、ここにあるときに押してください。」
- ログイン中なら、停止の窓と同じ注意。管理者で、承認待ちの申請を出している人（`ownPendingRequests` が1以上）なら「この人が出した承認待ちの申請（1件）は、承認できなくなります。」

**値を出す窓**（一度だけ。閉じたら画面にもメモリにも残さない）：対象の職員の枠、「**この画面を閉じると、もう表示できません。**」、値。

- 仮のパスワードは等幅の 20px・太字で、4文字ずつ間を空けて出す。間は見た目だけで、選んで写したときに空白が入らない。期限を日時で書く。チェック「本人に伝えた」。
- 認証アプリは QR コード（176px 四方以上、白い地に黒。どの案の色でも変えない）と、読み込めないときの鍵（4文字ずつ）。チェック「本人の認証アプリに、6桁の数字が出た」。QR コードは外に送らず、画面の中で `otpauthUri` から SVG の要素で描く（`data:` の画像を使わない。UI-8-8）。部品を足すか自分で書くかは実装で決め、理由を PR に書く。
- 閉じるボタンは［閉じる］。チェックがないまま閉じようとしたら（Esc も同じ）、中くらいの確かめ「閉じると、もう表示できません。本人に伝えていなければ、出し直しになります。」［閉じずに戻る］［閉じる］。チェックがあれば、すぐ閉じる。
- 自動のロックがかかると値は消える。戻ったら「仮のパスワードの表示は終わりました。伝えていなければ、もう一度出してください。」。
- 応答がないときは、出せたかを言い切らない：「仮のパスワードを出せたか、確かめられませんでした。前のパスワードは、もう使えないかもしれません。もう一度［仮のパスワードを出す］を押すと、新しいものが出ます。」（認証アプリも同じ形）。

### 20.9 自分のアカウント（SM7。P7。全職種）

帯1から開く作業の対話（VD-5-11）。画面を移らないので、書きかけの記録は残る。**ログインの直後に自動では開かない**（患者が待っている。件数と形で気づかせる）。

- 枠に自分の氏名・利用者ID・職種。文「ほかの人が、あなたのアカウントに行ったことです。**覚えのないものがあれば、［確かめたと記録する］を押さずに、行った人でない管理者にすぐ伝えてください。**」。続けて、管理者がほかにいないかもしれないので「伝える管理者がいなければ、ZERO を動かしている運用者に伝えてください。」。
- 「確かめていない知らせ（N件）」と「確かめた知らせ（90日以内）」。日ごとにまとめ、［この日の2件を確かめたと記録する］は**日ごと**に置く。1回の操作の対象は、その枠に全部見えているものだけにする。全部の日をまとめて押すボタンは置かない。
- 管理者には、本人の知らせの下に、別の見出し「**ほかの管理者・運用者が行ったこと**（N件）」を出す。文は「自分で承認した変更と、管理者の停止・解除、運用者の変更、ログインとロックの設定の変更です。心当たりのないものがあれば、押さずに、本人に確かめてください。」。
- 1件の文は、時刻・行った人（氏名と利用者ID）・したこと・対象（自分なら「あなたの」、ほかなら氏名と利用者ID）・前後・理由。

| 種類 | 文（本人あて） |
| --- | --- |
| パスワードの再設定 | 「架空 守（mamoru）が、あなたの仮のパスワードを出しました。」 |
| 認証アプリの登録・登録し直し・解除 | 「架空 守（mamoru）が、あなたの認証アプリを登録しました。」「…登録し直しました。」「…外しました。」 |
| 職種の変更 | 「あなたの職種が変わりました：医師 → 医師・管理者（申請：…、承認：…）」 |
| 利用の停止・解除・無効・戻し | 「架空 守（mamoru）が、あなたの利用を停止しました：端末をなくした」など |

ほかの管理者あては、対象を氏名と利用者ID で書く：「架空 管理子（kanriko）が、架空 花子（ns-hanako）さんの職種を変え、自分で承認しました：看護師 → 看護師・医師」「…の利用を停止しました：…」「ZERO を動かしている運用者が、…を無効にしました：…」。実装Fからは「架空 管理子（kanriko）が、ロックまでの失敗の回数を変えました：5回 → 10回」「架空 管理子（kanriko）が、安全設定を確かめたと記録しました。」も出す。

- 下の列は［閉じる］と［パスワードを変える］。パスワードを変える欄は対話の中の節として開き、今のパスワード・新しいパスワード（条件を先に書く）・［変える］。今の `ChangePasswordScreen` の欄と文を使う。変えた後は「パスワードを変えました（10:12）。ほかの端末のログインは終わりました。」。今は、仮のパスワードの後でないと変える画面がなく、8.1 の「自分のパスワードは自分で変える」ができないので、ここに置く。**管理者が変えるときだけ**「あなたが出した承認待ちの申請は、承認できなくなります。」を先に出す（4.3 の順4）。

### 20.10 管理者権限の一覧（SM5。P8）

読み物の型。文「管理者だけができることと、できる人です。ZERO を動かしている運用者（サーバーを扱う人）は、この一覧の外です。」。表は「できること」「できる人（氏名・利用者ID）」「利用」。利用停止中・無効の人も、状態を付けて出す（職種は残っているため）。［CSVで保存する］。できることの名前は画面の対応表で持つ。

| 操作 | 画面の言葉 |
| --- | --- |
| `staff.read` | 職員を見る・CSVで保存する |
| `staff.manage` | 職員の登録・利用の停止・無効化・申請 |
| `staff.approve` | 申請の承認と却下 |
| `staff.roles.update`（`…read`） | 職種を変える申請（職種の履歴を見る） |
| `user.credentials.update` | パスワード・認証アプリ・ロックの操作 |
| `settings.update`（`…read`） | 設定を見る・変える |
| `security_review.confirm` | 安全設定を確かめたと記録する |
| `audit.verify`・`audit.read` | 監査の記録を見る・検証する |
| `billing.mapping.manage` | 会計連携の医師・診療科の対応表 |

### 20.11 安全設定の確かめ（SM6。P9）

読み物の型に、下に留めた操作の帯。見出しの横に「前回：（日時）（確かめた人）」と「今の内容：（日時）時点」。一度も確かめていなければ「前回：まだありません」とし、全部を「今の値」として出す。

まとまりを、上からこの順に出す。0件のまとまりは出さない（記録がない差だけは「変更の記録がない差はありません。」と出す）。

1. **読めない設定**：「保存された値を読めないため、決まった値を使っています。」
2. **変更の記録がない差**：注意「ZERO の画面を通らずに変わった跡です。ZERO を動かしている運用者に、すぐ伝えてください。確かめたと記録しても、この差は消えません。」。「分かっていること」に、変えた記録がない／記録した人が合わない／記録が指す変更がない、のどれかを文で出す。
3. **申請と承認**：同じ人が行える間は、確かめた後も出す。
4. **医師の職種を付けた・外した**：医師を無効にした・戻したも、ここに入れる。
5. **そのほかの変更**：変わった・増えた・使われなくなった設定、ほかの職種と利用。
6. **変わっていない設定（N件）**：閉じておき、［一覧を開く］で今の値を出す。

- 列は、項目（職員なら氏名と利用者ID）・前回・今・変えた人と日時と理由。変えた人は申請と承認を分けて書く。値には単位を添える。設定の名前は設定の画面と同じ言葉にし、知らない設定は「不明な設定（キー）」。
- 1〜5の**まとまりごとの最後に「この N件を見た」のチェック**を置き、全部に入れるまで［確かめたと記録する］を押せない（「上の3つのまとまりにチェックを入れると、押せます。」）。別の窓は出さない。確かめる内容の全体がこの画面そのもので、窓で繰り返すと確かめが2回になる（UI-5-8）。差が1つもなければ、チェックは「前回から変わっていないことを見た」の1つ。
- 409 `snapshot-changed`：差を読み直し、**チェックを全部外し**、注意「読んだ後に、設定か職員が変わりました。まだ記録していません。変わったところを見て、もう一度チェックを入れてください。」。完了「安全設定を確かめたと記録しました（09:32）。」。
- 値の良し悪しは書かない。どちらの値が安全かの文・色も付けない。

### 20.12 状態ごとの表示

| 状態 | 表示 |
| --- | --- |
| 読み込み中 | 「職員の一覧を読み込んでいます…」「申請を読み込んでいます…」など |
| 読み込めない | エラー「職員の一覧を読み込めませんでした。［一覧を読み直す］を押してください。」。前に読めた内容があれば「下は 08:52 に読んだ内容です。」を添えて残し、変える操作を押せなくする |
| 404（別の画面で変わった、など） | 「この職員（申請）が見つかりません。［一覧を読み直す］を押してください。」 |
| 空 | 「承認待ちの申請はありません。」「利用停止中の職員はいません。」。「準備中・承認待ち」が空なら「準備中・承認待ちの職員はいません。」 |
| 画面の権限がない・操作の権限がない（403） | まずセッションを問い直し（UI-6-6）、ロックでもなければ決まった文。停止・資格情報の替えで自分のセッションが終わっていればログイン画面へ移り、「セッションが終了しました」 |
| 申請と承認を同じ人が行える間 | SM1・SM2・SM4・SM6 の上に、常に注意「今は、申請と承認を同じ人が行えます。管理者が2人以上になったら、［申請］の［この決まりを変える］で「別の人が行う」に戻してください。」 |
| 承認できる人がいない（`approversAvailable: 0`） | 申請の前の窓と、202 の後に、注意「承認できる管理者がいません。」と、下の「承認できる人がいないとき」の文 |
| 別の職員が先に変えた（409 `revision-mismatch`） | 履歴を読み直し、「別の職員（架空 守）が先に変更しました（09:00）：有効 → 利用停止中。あなたの操作は行っていません。理由の入力は残っています。今の内容を確かめてください。」。窓は残し、対象の枠と前後の表を今の値に替える。最後の変更が運用者なら「ZERO を動かしている運用者が先に変更しました（09:00）：…」。**最後の変更が自分でも、同じ形にする**：「あなたが別の画面で先に変更しました（09:00）：利用停止中 → 有効。今の操作は行っていません。理由の入力は残っています。今の内容を確かめてください。」。「先に行っています」とは書かない。自分の変更で、今の状態が求めた状態と同じなら 200 が返るので（6.3）、409 になるのは、求めた状態に**なっていない**ときだけである |
| 409 `change-pending` | 「この職員には、承認待ちの申請があります（架空 守、09:00）。あなたの申請は出していません。」と［申請を見る］ |
| 409 `already-decided` | 一覧を読み直し、「この申請は、架空 守が先に承認しました（09:00）。」（却下・取り下げも同じ形） |
| 承認を押した後の 409 `expired`・`stale`・`requester_changed`・`needs-another-admin`（窓を開いている間に、申請した人が停止された、決まりが戻された、など） | 窓を閉じて申請を読み直し、注意「承認していません。」に続けて、20.7 の理由の文（`needs-another-admin` は `own_request` の文）。フォーカスはこの文。もう一度押すようには書かない |
| 409 `last-admin` | エラー「利用を停止できませんでした。ログインできる管理者が1人もいなくなるためです。先に、別の管理者がログインできるようにしてください。」（操作の名前は合わせる） |
| 409 `self-target`・`suspend-first`・`staff-disabled`・`user-disabled` | ボタンを押せなくしているので、ふつうは出ない。別のタブで変わったときに、押せない理由と同じ文を出し、読み直す |
| 停止・無効・職種の結果が分からない（応答がない・5xx） | 読み直し、今の内容だけで伝える。求めた状態になっている：「架空 一郎（dr-ichiro）さんは、利用停止中です（08:53 架空 管理子）。」。前のまま：「停止できたか、確かめられませんでした。一覧を読み直したところ、まだ有効です。もう一度［利用を停止する］を押してください。」。読み直しもできない：「停止できたか、確かめられませんでした。入力は残っています。［読み直す］を押して確かめてください。」。どれも「停止していません」と言い切らない |
| 登録の結果が分からない | 同じ `requestId` で、同じ内容だけを送り直す［登録できたか確かめる］を出す。**欄を直したら新しい `requestId` にし**、先に一覧を読み直して、その利用者ID の人がいれば「架空 新太（dr-arata）さんは、登録されています。」と［職員を開く］ |
| 承認・却下・取り下げの結果が分からない | 申請を読み直し、決定があればその中身と決めた人を出す。なければ「まだ決まっていません。」と、もう一度押すよう書く |
| 入力の誤り | 理由が空：ボタンを押せなくし「理由を入れると［利用を停止する］を押せます。」、長い：「理由は 500文字までで入れてください（今 512文字）。」、職種が空：「職種を1つ以上選んでください。」、変わっていない：「今の職種と同じです。」 |
| 入れかけの登録・窓のまま離れる | 理由か欄に入力があれば、今の「保存していない入力」の確かめ（UI-3-8 と同じ仕組み）。ロック・失効では失う |
| CSV を保存できない | 「CSVを保存できませんでした。もう一度［CSVで保存する］を押してください。」 |

**承認できる人がいないとき**。だれが承認できるようになりうるかを、`GET /api/admin/staff` の全員の行から出す。候補は「自分でも、**この申請の対象でもない**、無効でない管理者の職種の人」（準備中の人も入れる）。対象の本人は候補にしない。止めた相手の停止を解いて、本人の無効化を承認させることになるため。

| 場合（上から当てる） | 文 |
| --- | --- |
| 候補がいる | 候補を1人ずつ、氏名と利用者ID つきで、下の表の文 |
| 候補がなく、対象が、停止中か、ログインできない管理者 | 「（対象の氏名・利用者ID）さんは停止のままなので、ログインはできません。**停止を解除しないでください。**無効にするには、ZERO を動かしている運用者に「（氏名・利用者ID）を無効にしてほしい」と伝えてください。無効になったら、この申請は要りません。」（12節の `--disable-user`。認証アプリがなくてログインできない有効な人なら、最初の文を「先に利用を停止してください。」に替える）。無効にする申請でない（職種を変えるなど）ときは、後の2つの文を「本人がまた働くなら、使えるようになってから申請してください。戻らないなら、ZERO を動かしている運用者に「（氏名・利用者ID）を無効にしてほしい」と伝えてください。」に替える |
| 候補がなく、ほかにもいない | 「ZERO を動かしている運用者に「管理者が1人なので、申請と承認を同じ人が行えるようにしてほしい」と伝えてください。その後、この申請を自分で承認できます。」。申請が「同じ人が行えるようにする」そのものなら、後の文を「運用者が変えれば、この申請は要りません。」に替える（版番号が進んで、承認できなくなるため） |

| 候補の状態（上から当てる） | 文 |
| --- | --- |
| 利用停止中 | 「架空 守（mamoru）さんは管理者ですが、利用停止中です（2026/12/25 18:10 架空 管理子「端末をなくした」）。**承認のためだけに、停止を解除しないでください。**本人がまた使うときは、停止を解除すると承認できます。端末をなくした・だれかに使われたおそれで止めたときは、先に仮のパスワードと認証アプリを替えてください。戻らないときは、運用者に伝えてください。」（日時・した人・理由は、その人の `…/usage/history` の先頭） |
| 準備中・やり直しが要る（`not_issued`・`awaiting_reissue`） | 「架空 守（mamoru）さんは管理者ですが、最初のログインの準備中です。準備が済むと承認できます。」と［職員を開く］ |
| 有効だが、認証アプリかパスワードがない（外された、など） | 「架空 守（mamoru）さんは管理者ですが、認証アプリが登録されていないので、ログインできません。登録すると承認できます。」と［職員を開く］ |

候補がいるときは、運用者に「同じ人が行えるようにする」ことを頼むよう書かない（12節の条件で断られる）。

### 20.13 手数とキーボード

| 場面 | 手 | 手数／画面の移り |
| --- | --- | --- |
| SM-K1 乗っ取り・紛失で、すぐ止める（SM1 を開いた状態 →「停止しました」） | 行を選ぶ →［利用を停止する］→（理由）→［利用を停止する］ | 3 ／ 0 |
| SM-K2 ロックで入れない医師を、すぐ入れるようにする（同上 →「ロックを解きました」） | 行を選ぶ →［ロックを解く］ | 2 ／ 0 |
| SM-K3 申請を承認する（SM4 を開いた状態 →「承認しました」） | 行を選ぶ →［内容を確かめて承認する］→［承認する］ | 3 ／ 0（無効から戻すときはチェックで ＋1） |
| SM-K4 職員を登録する（SM1 を開いた状態 → SM2 に「登録しました」） | ［職員を登録する］→（氏名・利用者ID・理由）→ 職種 →［内容を確かめて登録する］→［登録する］ | 4 ／ 2 |

手数は入力を除く。体験の設計 6節の K の番号は、実装G の PR で、通し試験の写し（`kTargets.ts`）と一緒に付ける。

- 一覧は ↑↓ で行を移り、Enter で SM1 は［職員を開く］、SM4 は［内容を確かめて承認する］の窓を開く。窓の中の Enter では実行しない（UI-5-4・5-5）。近道のキーは足さない。
- 操作の後のフォーカスは、完了・お知らせの文。窓をやめたら、開いたボタン。知らせを記録して枠が消えたら、次の日の枠のボタン、なければ「確かめていない知らせはありません。」の文（UI-7-6）。
- 待つ間に窓を開いた・別の欄へ移ったら、フォーカスを奪わない。遅れて届いた一覧で、開いている窓の対象を替えない（窓は `staffId` と版番号を開いたときのまま持ち、送る直前に比べる）。

### 20.14 実装の後に何を見て確かめるか

「長い職員」は、氏名が全角40字（登録の上限。6.2）・利用者ID が64文字・職種が3つの架空の職員をいう。

| ID | 主張 | 確かめる状態 | 確かめ方 |
| --- | --- | --- | --- |
| SM-V1 | どの窓でも、対象の氏名・利用者ID・職種・利用と、実行のボタン・押せない理由が、スクロールせずに見える | 1366×660、長い職員、同じ氏名の人が1人いる。停止・無効・職種・承認・却下の各窓。開いた直後と、「結果が分からない」の知らせが出た後 | 通し試験（項目ごと。氏名と利用者ID は準備した値で、`ratio: 1`） |
| SM-V2 | 202 の後に「まだ変わっていません」が出て、完了の知らせがなく、職種の札は前のまま | 兼務 `false`、管理者2人で、職種を変える。予告と違う応答（予告は `self`、応答は 202）も | 画面の試験・通し試験 |
| SM-V3 | 選んだ人にだけ操作が届く | 同じ氏名の2人のうち下の人を選び、窓を開いたまま、一覧の読み直しで行の順が変わる | 画面の試験（送った `staffId`）と通し試験 |
| SM-V4 | 予告（自分で承認できるか、どちらの資格情報の操作ができるか）が、実際の応答と合う | 兼務 × ほかの管理者（いる・いない・停止中）× 守る変更か × もう片方を自分が行ったか。画面の分類は、4.4 の守る変更1〜5と、どれにも当たらない変更（ほかの人に医師を付ける、自分に医事職員を付ける）の1つずつ | API の試験（SA-53）。画面の分類は画面の試験で7つとも、通し試験は代表の4つ |
| SM-V5 | 承認できない理由が、4つの状態で正しい文になり、ボタンが押せない | `own_request`・`expired`・`stale`・`requester_changed` | 画面の試験（4つとも） |
| SM-V6 | 仮のパスワード・鍵が、閉じた後・ロックの後・戻るボタンの後に画面のどこにもなく、ブラウザの保存領域に入らない。写したときに空白が入らない | 仮のパスワードと認証アプリの両方 | 画面の試験・通し試験 |
| SM-V7 | QR コードが実際に読み込め、鍵と同じ秘密を指す | 1366×768 で撮った画像 | 通し試験で画像を読み取るか、描いた升目を別の読み取り手段で照らす。できなければ PR に書く |
| SM-V8 | 無効にする窓・戻す窓・停止を解除する窓の注意が、職種と状態ごとに出る。チェックがないと押せない（解除の窓にチェックはない）。項目が、書いた本人だけに限る口の一覧と合う | 医師・看護師・管理栄養士・医事職員・医師と管理者の兼務。停止中・有効・自分。停止の窓は、医師がログイン中・画面ロック中 | 画面の試験。一覧との照らしは、`src/` の 403 の符号 `not-…-author` を集め、15節の表の符号と同じかを見る試験（口が増えたら落ちる） |
| SM-V9 | 知らせの件数が、ログインの直後に帯1に見える。診察画面で開いて閉じても、書きかけの記録が残る | 1366×660、医師、確かめていない知らせ2件、SOAP を書きかけ。帯1は、［システムの状態］つきで、ふつうの氏名なら1段に入り、20字・40字の氏名と3つの職種では折り返して、文字もボタンも切れない | 通し試験 |
| SM-V10 | 件数の読み直しだけでは、無操作のロックが延びない | 帯1に件数が出た状態で放置 | 通し試験（ページの時計を進める） |
| SM-V11 | 安全設定の確かめは、全部のまとまりにチェックを入れるまで押せず、409 の後にチェックが外れる | 記録のない差1件・医師の職種2件・そのほか1件。読んだ後に別の管理者が職種を変える | 画面の試験・通し試験 |
| SM-V12 | 一覧が 1366 で横にはみ出さず、氏名と利用者ID が省略されない。660 で6行以上見える | 長い職員、印が2つの行、選んだ行がある | 通し試験 |
| SM-V13 | 管理者でない職種では、左の列にこの組が出ず、口を直接呼ぶと 403 | 医師・看護師・管理栄養士・医事職員 | 通し試験と API の試験（SA-9 と並べて） |
| SM-V14 | 操作の後のフォーカスが body でない。2度押し（100〜200ms）で別の操作に当たらない | 停止 → 解除、知らせの記録、承認（一覧から行が消える） | 画面の試験・通し試験 |
| SM-V15 | 登録から本人の最初のログインまで、SM2 の「誰の番か」に従うだけで進める | 管理者2人と新しい医師1人。資格情報の順を入れ替えた2通り | 通し試験 |
| SM-V16 | 停止の後に解除した人を、古い画面から停止すると、「今の操作は行っていません」と今の状態が出て、停止したとは読めない | 同じ管理者のタブ2つ：タブ1で一覧を開く → タブ2で停止 → 解除 → タブ1で［利用を停止する］。職種の変更でも1つ | 画面の試験（文の全体）と通し試験 |
| SM-V17 | 承認の窓に、5つの種類のどれでも「承認すると何が起きるか」が出る。知らない設定では承認できない | 職種・無効・戻し・同じ人が行える・権限の設定（代行入力（処方）を看護師に広げる）と、不明なキー | 画面の試験（文の全体） |
| SM-V18 | 承認できる人がいないとき、対象の停止を解くよう勧めない。候補の状態ごとに正しい文が出る | 管理者2人で、一方が停止中：その人の無効化／別の人の職種の変更。ほかに管理者がいない。候補が準備中・認証アプリなし。申請が「同じ人が行える」。3人のうち2人が停止中 | 画面の試験（1つずつ、文の全体） |
| SM-V19 | 承認を押した後の 409 で、「承認していません」と理由が出る | 窓を開いた後に、申請した人を停止する（`requester_changed`）。`expired`・`stale`・`needs-another-admin` も | 画面の試験（4つとも）、通し試験は `requester_changed` |
| SM-V20 | SM2 の「最初のログインまで」と「履歴」が、応答にある値だけで出る。却下の理由の全文が読める | 職種の申請が却下・期限切れ・承認待ち。登録した人が NULL | 画面の試験 |
| 目で見る | 有効・利用停止中・無効、承認待ち・承認できないが、白黒でも見分けられる。202 の知らせが完了に見えない | 撮影した SM1・SM2・SM4 | 画面の確認 |

### 20.15 決めたことと根拠

| 決めたこと | 理由と根拠の種類 |
| --- | --- |
| 停止とロックの解除は一覧の帯から、ほかの変更は職員の画面から行う | 急ぐ場面（1節）はこの2つだけ。帯に全部を並べると、急ぐときに押し間違える（UI-2-6）。`一般の原則`（使う頻度と急ぎで操作の深さを分ける） |
| 申請になるか、すぐ変わるかを、押す前に言う。ボタンの名前も変える | 後から 202 で知ると、変わったつもりで離れる（P3 の求め）。`一般の原則`（結果を操作の前に見せる） |
| 202 を「お知らせ」の形にし、完了（緑）にしない | 完了の形は「変わった」と読まれる。UI-4-7・UI-6-9 |
| 知らせはログインの直後に開かず、帯1の件数と注意の形で気づかせる | 患者が待っている場面で窓を挟むと、読まずに押す癖になる（UI-5-8 の考え方）。すぐに読まれないことは残る危険で、本人が入れなくなること（9節）と、ほかの管理者への知らせで補う。`推測`：1日に何度もログインするので、件数の印に当日中に気づくと考えた |
| 知らせは日ごとに記録し、全部をまとめて押させない | 登録のときは同じ日に3件ほど続くので、1件ずつでは手数がかさむ。全部まとめると、見えていない日の分まで確かめたことになる（UI-5-9 と同じ考え方） |
| 同じ氏名の職員がいることを、窓に出す | 氏名だけで選ぶと別の人を止める（18節 (b)・(g)）。画面が持つ一覧だけで分かる。`一般の原則`（似た対象は選ぶ場で見分けさせる） |
| 安全設定の確かめは、窓でなく、まとまりごとのチェックにする | P9 の「全部を見た後」。スクロールしたかで決めると、キーボードや大きな画面で働きが変わる。`推測`：まとまりは多くて5つで、年に数回なので、チェックが読まずに押す癖になりにくい |
| ［認証アプリを外す］を置かない | 20.8。使う場面が、停止か登録し直しで足りる。`一般の原則`（害だけが残る操作を置かない） |

### 20.16 この節の範囲の外

- **`auth.*` の設定（ロックの回数・時間、無操作の時間）と権限の設定を変える画面**は、P1〜P9 になく、ここでは設計しない。F の後は API だけで変えられ、変わったことは SM6 に出る。画面は別のチケットにする（22節の12）。権限の設定の申請が API から出されたときは、SM4 に出て承認できる。
- 棚卸しを促す表示（「半年たちました」など）は出さない。前回の日時だけを出す。
- 運用者のコマンドの画面は作らない（12節）。手順書（実装D）は、この節の画面の言葉（「利用停止中」「認証アプリ」など）を使う。

## 21. 実装の分け方

同じ Access モジュールなので、順に1つずつ進める（ADR-0016）。画面の設計（20節）は、この設計メモの取り込みの後、A〜F と並行できる。どれもリスクAで、DB の移行がある（Gを除く）。PM は、A〜G をチケットに分けるか、#84 のまま PR を分けるかを選ぶ。

| 順 | 中身 | 受入条件 | 影響するモジュール | 前提 |
| --- | --- | --- | --- | --- |
| **A** 利用状態と、今ある穴 | `usage_status`・`credential_revision` と履歴、停止・解除、管理者でない人の無効化（停止を経る）、`IStaffDirectory`、数える管理者の変更、自分を対象にした資格情報の操作の禁止、資格情報の操作のロックと操作した人の読み直し（7.1）、医師コードの対応づけの条件 | NFR-007 の2・4、F2 の2。SA-1〜9・13 の前半・18・31・70・71 | Access・Audit・BillingLink・Orders と CareSupport（試験）・Zero.Api | — |
| **B** 申請と承認 | 申請・決定・兼務、職種の変更、管理者の無効化、戻す、`--allow-self-approval`、限界の試験の書き換え | NFR-009 の1・2、【PM追記】1・2、F2 の1。SA-6・9〜17・19・30・42・43・70 | Access・Audit・Zero.Api | A |
| **C** 登録 | 登録の口、`not_issued`、職員のない利用者を拒むトリガー、共有の利用者ID、2つ目の要素の本人確認 | NFR-007 の1、NFR-010 の1。SA-9・20〜25・70 | Access・Audit・Zero.Api | B |
| **D** 運用者のコマンド | `--unlock-user`・`--recover-admin`・`--disable-user`・`--reactivate-user`、手順書 | コメント1の復旧、#162。SA-40〜44 | Access・Audit・Zero.Api・`docs/operations/` | B |
| **E** 一覧と知らせ | 職員・権限の一覧と CSV、本人とほかの管理者への知らせ | NFR-007 の3、NFR-010 の1（印）・2・3、#121。SA-9・50〜53 | Access・Audit | C・D |
| **F** 安全設定 | `auth.*` の変更の口、差の一覧と確かめ、権限の設定の承認（5.9） | NFR-013 の1・2、NFR-009 の2（設定の側）。SA-9・11・60〜62・70 | Access・Audit・BillingLink・Kernel・Records | B |
| **G** 画面 | P1〜P9。3つの PR に分ける：G1 職員・申請・権限の一覧（SM1〜SM5）、G2 自分のアカウント（SM7）、G3 安全設定の確かめ（SM6） | 20.14 の SM-V1〜SM-V20 | `web/` | G1 は A〜E、G2 は E、G3 は F（面ごとの口は 20.1） |

- Aだけが取り込まれた間：管理者の無効化は 409 `needs-another-admin` で断り、無効からの戻しは作らない（Bの承認とDの `--reactivate-user` で戻せるようになる）。画面がまだないので、実際に困る人はいない。画面（G）の停止・無効化は、BとDの後に出す。Aの限界の試験は「降格は今は通る」まま残り、Bで「止まる」に変わる。
- Bが取り込まれると、管理者1人の開発用の医療機関では、職種を変えられなくなる。開発用の種（`DevelopmentSeed`）で兼務を `true` にする変更をBに入れる。
- 急ぐならAの「自分を対象にした操作の禁止」だけを先に出してもよい。
- #84 を閉じるのは G の最後の PR。それまでの PR は `Refs #84`。

### 21.1 実装Aで決めたこと

設計に書いていなかった細部と、実装した振る舞い。右の列は確かめている試験。

| 決めたこと | 試験 |
| --- | --- |
| 今の版番号で今と同じ状態を求めたら 200 で何も作らない（職種の「同じ組」と同じ） | `Issue84DecidedInImplementationTests.The_same_status_at_the_current_revision_…` |
| 無効の人を有効・利用停止にする要求は 409 `user-disabled`。`disabled`→`active` の口は実装Bで作る | 同上 |
| 無効の人の2つ目の要素の**解除**も 409 `user-disabled`（7.3 の登録・再設定・ロックの解除と同じ） | `….Removing_the_second_factor_of_a_disabled_member_…` |
| 自分の無効化：使える管理者が自分だけなら 409 `last-admin`、ほかにいれば 409 `needs-another-admin`（拒否を記録）。申請は実装Bで作る | `….An_admin_disabling_themselves_…` |
| ロックを待った後に、操作した人が使える管理者でないかセッションが終わっていれば、403 の符号は `not-allowed`。利用状態・職種・資格情報の操作で同じ | `….A_request_refused_after_waiting_for_the_lock_…` |
| 自分の失敗のロックの解除は、資格情報を変えないので断らない（8.1 の3つの操作に入れない） | `….An_admin_may_clear_their_own_login_failures_…` |
| 利用状態の履歴の応答は `{ changes: [...] }`。項目は `usageRevision`・`statusBefore`・`statusAfter`・`changedAt`・`reason`・`actorKind`・`changedBy`・`approvalKind`・`approvedBy`、人は `{ userId, displayName }`（6.5） | `….The_history_is_newest_first_…` |
| 最後のログインは、ログインに成功したときだけ書く。移行では `auth_event` の最後の成功から埋める（FORCE つきの行単位のセキュリティを、移行の中だけ外して戻す） | `….The_last_login_is_recorded_…`、`Issue84UsageMigrationTests` |
| 医師コードの対応の一覧に `userId`・`usageStatus` を足す（18節の (i)）。名簿の公開の口 `IStaffDirectory.GetAccountsAsync` を足した。使うのはこの一覧だけ。読めるのは今までどおり `billing.operate.view` の職種（医事・医師・看護師）で、対応づける管理者は、管理者の職種だけでは読めない（#427 からの決まり。#84 では変えない） | `Issue84PhysicianLinkListTests` |
| 無効の職員の職種を変える要求は 409 `staff-disabled`（SA-19）。先に「有効に戻す」申請が要る。承認の前に対象が無効になった職種の申請も、承認で同じ 409（実装Bで作った） | `Issue84ApprovalRequestTests.SA19_the_roles_of_a_disabled_person_…`、`Issue84ApprovalInvalidationTests` |
| 理由・本人確認の方法に、NUL と対にならないサロゲートがあれば 400（DB が保存できず 500 になっていた。#1257 の動作確認。実装Bで直した） | `Issue84ApprovalRequestTests.A_reason_that_the_database_cannot_store_…` |
| パスワードの変更は、利用者の行をロックした後に、セッションと利用状態を読み直す。待つ間に終わっていれば 401 で何も変えない（#1257 の申し送り。実装Bで直した） | `Issue84ApprovalDecidedInImplementationTests.A_password_change_that_waited_…` |
| 取り込みで拒む規則の符号と、操作した人のその時点の職種を確かめないこと | `Issue84UsageImportRulesTests`、`tenant-export.md` 32節 |

- 承認つきの行が指す申請・決定への外部キー（5.4・5.5）は、その表を作る実装Bで足す。それまで、API は承認つきの行を作らず、取り込みは拒む（`access.usage_approval_unknown`）。
- `not_issued`（5.1）、`roles_revision`・`registered_by`（5.2）、`PUT …/roles` の `rolesRevision` は、使う実装（B・C）で足す。

### 21.2 実装Bで決めたこと

| 決めたこと | 試験 |
| --- | --- |
| **`before_approval` の行は、有効にする前の医療機関にだけ、実行用の利用者からも入れられる。** 5.4 は「取り込みは所有者」と書いていたが、実際の取り込みは実行用の利用者で、1つのトランザクションで書く（`tenant-export.md` 6.2節の5）。医療機関の状態は `zero_app` に SELECT しかなく、作るのも有効にするのも所有者の接続なので、アプリの接続を奪っても、使われている医療機関にこの行は足せない。有効にしていない医療機関には、だれもログインできない | `Issue84ApprovalDecidedInImplementationTests.A_row_older_than_approvals_…`、`Issue84ApprovalDatabaseTests.SA11_the_application_cannot_write_…` |
| 送り直しの「同じ中身」は、対象・求める値・版番号だけで比べ、理由は比べない。202 の応答に、先に記録した理由が入るので、違えば画面で分かる | `Issue84ApprovalRequestTests.SA19_sending_the_same_change_twice_…` |
| `approveBlockedBy` に、`last_admin` のほか `staff_disabled`・`not_supported` を足した（6.5）。承認を断る 409 の符号は `staff-disabled`・`not-supported`。却下・取り下げはできる | `….The_preview_says_staff_disabled_…`、`….A_request_for_a_permission_setting_cannot_be_approved_…` |
| 申請の一覧は新しい順で、上限を置かない（1つの医療機関の職員の数は限られ、承認待ちは対象ごとに1つ）。知らない状態の絞り込みと、形の違う申請の ID は 400 | `….An_unknown_status_or_a_broken_request_id_is_400` |
| `--allow-self-approval` は、すでに認めていれば何も変えず 0 で終わる。医療機関コードの打ち直しを待つ間はロックを持たず、書く直前に、ロックの下でもう一度確かめる | `Issue84AllowSelfApprovalCommandTests` |
| 開発用の医療機関は、兼務の履歴がないときに1度だけ、運用者の操作として兼務を認める（21節） | 試験なし。`scripts/dev-app.sh` で動かす確かめもまだ（PR の「確かめていないこと」） |
| 書き出し・取り込みの職種の履歴のつながりと「直前の職種」は、時刻でなく番号の順で見る。サーバーの時計が戻った正しい書き出しを拒まないため | `Issue84ApprovalImportRulesTests.A_history_whose_clock_went_back_…` |
| 取り込みで、無効化・戻しの申請の版番号を、4.3 の `stale` と同じ条件で照らす（14節） | `Issue84ApprovalImportRulesTests.SA14_SA70_*` |
| 取り込みの規則の符号 | `Issue84ApprovalImportRulesTests`、`tenant-export.md` 34節 |

### 21.3 実装Cの受入テストで決めたこと

設計に書いていなかった細部を、受入テスト（実装より先に書いた試験）で次のとおりに決めた。実装で合わないと分かったら、試験とこの表を一緒に直す（試験の中身はテスト担当が直す）。

| 決めたこと | 理由 | 試験 |
| --- | --- | --- |
| 登録の 201・200 の `change` は、申請の1件（`GET /api/admin/staff-changes/{id}`）と同じ形。承認待ちなら `approversAvailable` も入れる | 登録も申請を作るので、承認できる人がいないこと（SA-17）が、202 の口と同じように分かる必要がある | `Issue84RegistrationTests.SA21_a_registered_person_…`・`SA12_the_first_role_…` |
| 送り直しの「同じ中身」は、利用者ID・氏名・職種（並びは問わない）・**理由**を、整えた後の値で比べる。200 には、その時点の申請の状態を入れる | `requestId` は1回の送信の印。職種の申請の送り直し（21.2。理由は比べない）と違い、画面が中身を変えて送るなら新しい `requestId` を作る | `….SA22_sending_the_same_registration_again_…`・`….SA22_the_same_request_id_with_other_contents_…` |
| 氏名の40文字は、Unicode の符号位置で数える（補助面の漢字も1文字） | DB の `char_length`・取り込みの数え方と同じにする。符号単位（UTF-16）で数えると、同じ見た目の長さの氏名で、通る人と通らない人が出る | `….SA22_a_name_of_exactly_forty_characters_…` |
| `second_factor_change` の列は `id`・`user_id`・`kind`・`changed_by`・`identity_verification_method`・`changed_at`。`kind` は `enrolled`（鍵のない人への登録。解除の後も含む）・`re_enrolled`（鍵のある人への登録）・`removed` | 5.8 は中身だけを決めていた | `Issue84SecondFactorVerificationTests`・`Issue84RegistrationDatabaseTests.SA25_…` |
| 外す鍵がないときの解除は、記録を残さない | 今の監査と同じ（何も変わらない） | `….SA25_enrolling_replacing_and_removing_…` |
| 職員のない利用者を拒むトリガー（5.7）は、SQLSTATE `23514`（check_violation）で、コミットのときに拒む | ほかの CHECK と同じ扱いにし、試験が理由まで照らせるようにする | `….SA20_a_user_without_a_member_of_staff_…` |
| `not_issued` で、パスワードと鍵の両方がある行も CHECK で拒む | `awaiting_reissue` と同じ。`active` にする処理が抜けたら、そこで止まる | `….SA21_the_credential_status_…` |

- **`credentialRevision` の上限の往復の限界**：取り込みは版を1つ進めるので、上限（1,000,000,000）ちょうどの書き出しは1回だけ入り、入れた先からの次の書き出しは `value.out_of_range` で拒まれる。上限をどこに置いても、ちょうどの値では同じになる。操作では届かない値なので限界として認め、`Issue84RegistrationExportTests.SA70_the_largest_accepted_credential_revision_…` で固定した。
- 運用者のコマンドが鍵を出すとき（`--create-initial-admin`・`--reissue-imported-admin`、実装Dの `--recover-admin`）に `second_factor_change` に行を足すかは、決めていない（運用者の行には、理由を持つ 5.10 の行が要る。`--create-initial-admin`・`--reissue-imported-admin` は理由を受け取らない）。実装Cでは、API の操作だけを試す。`--recover-admin` は 21.5節で決めた（残す）。

### 21.4 実装Cで決めたこと

| 決めたこと | 試験 |
| --- | --- |
| `staff` の `user_id`・`registered_by`・`register_request_id`・`created_at` は、作った後に、どの接続からも書き換えられない（トリガー `trg_staff_origin_immutable`、SQLSTATE `42501`）。アプリの利用者は、職種を変えるために `staff` の UPDATE を持つので、権限だけでは止まらない。`user_id` を付け替えて職員のない利用者を残す道（5.7 のトリガーは `user_account` の側だけを見る）もふさぐ | `Issue84RegistrationDecidedInImplementationTests.Who_registered_a_person_cannot_be_rewritten_…` |
| 送り直しで返す申請は、登録と同じ時刻・同じ人の、版0からの申請（同じ時刻に出し直したものがあれば、先に作ったほう）で見つける。申請を指す列は足さない | `….Sending_a_registration_again_returns_its_own_request_…`、`Issue84ApprovalOrderIndependenceTests.SA30_any_order_with_registrations_…` |
| 職員のない利用者のいる書き出しは、取り込みで `access.user_without_staff`（利用者の行の `id`）として断る。DB のトリガーもコミットで断るが、行を指せない | `Issue84RegistrationImportRulesTests` |
| 登録の口の 201・200 には、いつも `approversAvailable` と `selfApproval` を入れる。承認待ちでなければ `approversAvailable` は `null` | `Issue84RegistrationTests.SA12_the_first_role_…` |
| 今ある「職員のない利用者」は、移行で探さず、止めない。制約トリガーは、置いた後に書いた行だけを見る。利用者を作る道は、`--create-initial-admin`・取り込み・開発用の種で、どれも前から職員と一緒に作っているので、残っていない見込み。残っていれば、その人は職種がなく何もできず、次の書き出しの取り込みで止まる | 試験なし（推測） |

- 取り込んだ先で、登録した人のいる行は `registered_by` だけを持つ。同じ `requestId` をもう一度送ると、送り直しでなく新しい登録になり、利用者IDの重なりで 409 `login-id-taken` になる（2人にはならない）。

### 21.5 実装Dの受入テストで決めたこと

12節に書いていなかった細部を、受入テスト（実装より先に書いた試験）で次のとおりに決めた。実装で合わないと分かったら、試験とこの表を一緒に直す（試験の中身はテスト担当が直す）。

| 決めたこと | 理由 | 試験 |
| --- | --- | --- |
| `--recover-admin` は、失敗によるロックも解く。有効な管理者にも、同じ人にもう一度でも使え、前の仮のパスワードと鍵は使えなくなる。すでに有効なら、利用状態の履歴の行は足さない（監査の `admin.recovered` は残す） | 電話の紛失では、利用状態は有効のままである。鍵を写し損ねたときに、出し直せる必要がある | `Issue84RecoverAdminCommandTests.SA40_the_only_admin_comes_back_…`・`….SA40_running_the_command_twice_…` |
| `--recover-admin` が受けるパスワードは仮のもの。ログインすると、新しいパスワードへの変更を求める | 12節が「仮のパスワード」と書いている。運用者が知っているパスワードを使い続けさせない | `….SA40_the_only_admin_comes_back_…` |
| `--recover-admin` の鍵の発行は、`second_factor_change` に `changed_by` なし（運用者）で残す。本人確認の方法は空にし、理由を持つ 5.10 の行を指す。理由が500文字でも断らない | 9節・5.8 のとおり、本人が「いつ、だれが鍵を替えたか」を後から分かるようにする | `….SA40_the_new_key_is_kept_in_the_second_factor_history_…` |
| `--suspend` に書いた人のうち1人でも見つからない・別の医療機関の人なら、全体を断って何も変えない | 止めたつもりの人が動き続けるのを防ぐ | `….SA40_a_recovery_that_cannot_be_done_exactly_as_asked_…` |
| 知らないオプション、値のないオプション、空の理由・501文字の理由は断り、何も変えない | `--suspend` の書き誤りを黙って読み飛ばすと、乗っ取った人が残る | `….SA40_a_recovery_that_…`・`Issue84OperatorCommandCommonTests.SA42_without_a_usable_reason_…` |
| 利用者IDの打ち直しを待つ間は、勧告ロックを持たない。打ち直しの後にロックを取り、断る条件と、画面に出した利用状態が変わっていないことを確かめ直す。変わっていたら、何も変えずに断る | 待つ間ロックを持つと、診療所の職員の管理が運用者の入力まで止まる。確かめ直さないと、見せたものと違う状態を変える（最後の管理者を無効にする、別の管理者が改めて無効にした人を戻す） | `Issue84DisableAndReactivateCommandTests.SA43_the_last_usable_admin_is_checked_again_…`・`….SA44_if_somebody_acts_while_the_operator_is_typing_…` |
| 変える前に出す氏名と理由は、制御文字（ESC・改行など）をそのまま出さない。今ある `--allow-self-approval` にも当てる | 氏名と理由は、乗っ取った管理者が書ける。端末の表示を消す・偽の行を足すと、「頼んできた人が直前に止めた」ことが隠れる | `….SA42_a_name_or_a_reason_with_control_characters_…` |
| `--trust-source` は、1つの完全なアドレスだけを受ける。範囲（`/24`・`/64`）、`192.0.2` のような省略した書き方、空は断る | `IPAddress.Parse` は省略した書き方を別のアドレスとして読む。違う接続元を認めてしまう | `Issue84UnlockUserCommandTests.SA41_a_person_who_is_not_active_or_an_address_…` |
| `--disable-user`・`--reactivate-user` を2回目に使っても、履歴と監査は増えない（終了コードは下の 4c） | 打ち直しで、変えた時刻と理由が動かないようにする | `Issue84DisableAndReactivateCommandTests.SA42_running_the_command_a_second_time_…` |

#### 実装の前に決めたこと

PR #1325 の実装前の確かめ（セキュリティ）で、実装を書き始める前に決めるとされた4点（2026-12-27、設計担当）。DB の形は 5.10、振る舞いは 12節、監査は 13節が正本。

| 問い | 決めたこと | 理由 |
| --- | --- | --- |
| 1. `--trust-source` を監査で見分ける形 | 解除の `user.unlocked_by_operator` に加えて、`user.source_trusted_by_operator` を1件残す。アドレスは監査に入れず、5.10 の `trusted_source` に残す。出力には両方の番号と日時を出す | 符号だけで探せる。`login_source_state` の値は、本人の次のログインや片付けで上書き・削除されるので、認めた事実の置き場にならない |
| 2. 理由の残し場所 | 表 `operator_account_action` を足す（5.10）。`--unlock-user`・`--recover-admin` が通ったら、利用状態やロックが変わったかによらず毎回1行を残し、監査の対象をその行にする。`password_reset` には運用者の行を入れない | 13節の「対象の ID から理由の行をたどれる」を、4つのコマンドのすべてで成り立たせる。後から行ごとに監査と照らせる（11.2） |
| 3. すでに停止・無効の人の `--suspend` | 通す（0）。その人の状態・履歴・監査に何も足さない。見つからない人・別の医療機関の人は、これまでどおり全体を断る | 12節の「`--suspend` の約束」 |
| 4a. 未発行の管理者への `--recover-admin` | 断る（1）。パスワードか鍵の片方だけがある人も同じ。文で 8.2 の手順を案内する | 最初の資格情報は、2人の管理者が分けて渡す決まり（8.2）がある。運用者が1回で両方を渡すと、これを飛ばす。未発行の人は「数える管理者」でもなく、戻す相手ではない。ほかの管理者が入れないなら、その人を先に戻す |
| 4b. 管理者でない有効な人への `--disable-user` | 通す（0）。停止を先に求めない。履歴は `active`→`disabled` の1行（承認の種類 `operator`。5.5 の CHECK は今のままで通る） | 停止を経る決まり（4.1）は、1人では戻せない押し違いを防ぐもの。コマンドには、氏名などの表示と打ち直し、`--reactivate-user` がある。管理者への使い方とも揃う |
| 4c. すでに無効の人への `--disable-user` | 0 で終わる。打ち直しを求めず、何も変えず、記録も残さない。氏名・職種と、最後の変更（だれが・いつ・理由）と、何も変えていないことを出す。打ち直しを待つ間に無効になった場合は、上の表のとおり断る（1） | 求めた状態になっている。`--allow-self-approval` の2回目（21.2節）と同じ。**`--reactivate-user` を無効でない人に使うのは、12節のとおり断る（1）** |

- `--unlock-user` は、ロックが掛かっていない人にも通し（0）、行と監査を毎回残す。画面からの解除（解けたときだけ記録する）とは違う。`--trust-source` は、ロックの有無によらず接続元を認めるため。
- 理由の行・監査・資格情報・利用状態は、これまでどおり1つのトランザクションで書く。
- **DB の形が増える**：移行が1つ（5.10 の表、`second_factor_change` の列・外部キー・索引・CHECK の差し替え）。`AccessDbContext` とそのスナップショット、`DatabasePrivilegeManifest`（`SELECT` だけ）、`DatabasePrivilegeRules`（`second_factor_change` と同じ性格。関門のファイルなので `gate-change-approved` が要る）、`AccessModule.AppendOnlyTables`、`TenantExportTableCatalog`、`information-assets.md`、`tenant-export.md` 5節、`audit-integrity-chain.md` 12節を同じ PR で直す。
- **#1287 との重なり**：#1287 は DB を変えない（`session-user-match.md`）ので、移行とスナップショットはぶつからない。重なるのは `AuthService` のコードだけ。実装Dは新しいファイルに置き、`AuthService` からはロックを解く処理を取り出すだけにする。#1287 が先に main に入れば、取り込んでから取り出す。
- ADR は要らない。ADR-0065 と、監査に中身を入れない決まり（ADR-0012、13節）の中の形である。

#### 上の決めに合わせて、試験で直すこと・足すこと

実装前の受入テストの PR（#1325）に、テスト担当が入れた。どれも `Pending` の試験か新しい試験で、今 main で通っている試験の期待値は変えていない。断る場合の終了コードは、12節に合わせて 1 を確かめる（監査が書けないときは、0 でないことだけを見る）。

| 番号 | 試験 | 確かめること |
| --- | --- | --- |
| D-1（直す） | `StaffOperator.AssertActionAuditedAsync`。使う試験は `Issue84OperatorCommandCommonTests.SA42_the_command_is_audited_…`、`Issue84RecoverAdminCommandTests.SA40_the_only_admin_comes_back_…`、`Issue84UnlockUserCommandTests.SA41_the_locked_person_can_log_in_…`・`….SA41_trusting_a_source_is_audited_apart_…` | 監査の対象を、利用者の ID から、その回の `operator_account_action` の行の ID に替える。その行の `user_id`・`kind`・`reason` が、名指しした人・コマンド・渡した理由と同じ |
| D-2（直す） | `StaffOperator.SnapshotAsync` | 新しい表の行数と、監査の `user.source_trusted_by_operator` も数える（断った・壊れたときに何も残らないことが、この2つにも当たる） |
| D-3（直す） | `Issue84RecoverAdminCommandTests.SA42_the_password_is_never_shown_…` | 秘密を探す表に `access.operator_account_action` を足す |
| D-4（直す） | `Issue84RecoverAdminCommandTests.SA40_the_new_key_is_kept_…` | 鍵の行の本人確認の方法が NULL で、`operator_action_id` が、500文字の理由を全部持つ行を指す。`password_reset` の行は増えない |
| D-5（直す） | `Issue84OperatorCommandOrderTests` | 管理者でない有効な人への `--disable-user` を飛ばす条件を消し、通る（0）とする。すでに無効の人は 0 で何も変わらない。`--recover-admin` に、すでに停止・無効の人も `--suspend` で付ける |
| D-6（足す） | `Issue84UnlockUserCommandTests.SA41_trusting_a_source_is_audited_apart_…` | `--trust-source` を付けたときだけ `user.source_trusted_by_operator` が1件あり、付けないときは0件。どちらも `user.unlocked_by_operator` は1件。2件の対象は同じ行で、番号と日時が両方とも出力に出る。`trusted_source` が認めた鍵（`192.0.2.10/32`、`2001:db8:1:2::/64`、IPv4 射影は IPv4 の形）で、付けないときは NULL。監査の行にアドレスが出ない |
| D-7（足す） | `Issue84OperatorCommandCommonTests.SA42_the_reason_is_kept_every_time_…` | ロックのない人への `--unlock-user` と、有効なままの管理者への `--recover-admin` でも理由の行が残る。違う理由で2回使うと、2行と監査2件が、それぞれの理由で残る |
| D-8（足す） | `Issue84RecoverAdminCommandTests.SA40_a_person_to_suspend_who_is_already_stopped_…`・`….SA40_naming_the_same_person_twice_…` | `--recover-admin B --suspend A --suspend C` で、C が (a) 停止中 (b) 無効 (c) **AによるCの停止が、コマンドより先に勧告ロックで待っている**、の3つとも 0。B が戻り、A と C は止まったまま、C の状態・版番号・履歴・監査は、コマンドの前（(c) は A の停止が済んだ時点）から増えない。(a)(b) は C を止めた人が出力に出る。`--suspend A --suspend A` でも A の履歴は1行 |
| D-9（足す） | `Issue84RecoverAdminCommandTests.SA40_a_recovery_that_cannot_be_done_…` の `not-issued*` | 未発行の管理者（両方ない・パスワードだけ・鍵だけ）は 1 で、何も変わらず、鍵も出ない |
| D-10（足す） | `Issue84DisableAndReactivateCommandTests.SA43_an_active_person_who_is_not_an_admin_…` | 管理者でない有効な医師を1回で無効にできる（0）。セッションが終わり、履歴は `active`→`disabled` の1行。`--reactivate-user` で、前の資格情報のまま戻る |
| D-11（直す） | `Issue84DisableAndReactivateCommandTests.SA42_running_the_command_a_second_time_…`・`….SA42_disabling_a_person_who_is_already_disabled_…` | 2回目の終了コードを決める。`--disable-user` は 0 で、入力が空でも打ち直しを求めずに終わり、最後の変更（だれが・いつ・理由）を出す。`--reactivate-user` は 1 |
| D-12（足す） | `Issue84DisableAndReactivateCommandTests.SA42_if_the_person_was_changed_while_…` | `--disable-user` の打ち直しの間に、(a) 対象の停止が解かれた (b) 別の管理者が対象を無効にした、のどちらも 1 で、コマンドは何も変えない |
| D-13（足す） | `Issue84OperatorActionDatabaseTests.SA42_*` の3つ | 5.10 の CHECK を NULL を含めて1つずつ。アプリの接続では、表への INSERT・UPDATE・DELETE が 42501、理由の行を指さない運用者の鍵の行が 23514、別の人・別の医療機関の理由の行を指す鍵の行が 23503。別の医療機関からは見えない |
| D-14（足す） | `Issue84OperatorActionDatabaseTests.The_migration_keeps_…` | 移行の前の版に、管理者による登録・再登録・解除の行を入れて当てると、行が変わらずに通る |
| D-15（推奨） | `Issue84OperatorCommandConsoleTests.SA42_the_password_given_to_the_recovery_…` | 断ったときの標準エラーに、渡したパスワードが出ない |

わざと壊して落ちるかを見る箇所（12節の守りごと）：`user.source_trusted_by_operator` を書かない → D-6。すでに止まっている `--suspend` を断る → D-8。未発行を通す → D-9。確かめ直しで、画面に出した状態との比べを外す → D-12。

#### 実装で決めたこと

| 決めたこと | 理由 | 試験 |
| --- | --- | --- |
| 鍵の行（`second_factor_change`）が指せる理由の行を、種類まで DB で縛る（5.10）。`unlocked` の行を指すと外部キーが拒む | `zero_app` は鍵の行を足せる。`--unlock-user` の理由の行は、鍵の行に使われないまま残るので、種類を縛らないと、アプリの接続を奪った人が、自分の入れ替えた鍵を「運用者が作った」ように見せられる。`recovered` の行は、復旧と同じトランザクションで鍵の行に使われ、一意の索引があるので、もう指せない。つまり、アプリの接続では偽の行を1つも足せない | `Issue84OperatorCommandImplementationTests.SA42_a_key_cannot_be_recorded_as_issued_…` |
| 打ち直しの後の確かめ直しでは、利用状態の版に加えて、職種の版も比べる | 看護師として見せた人に、待つ間に管理者の職種が付くことがある。利用状態の版は動かない | `….SA42_if_the_roles_were_changed_while_…` |
| 断るときの文に、渡された値（パスワード・利用者ID・理由・アドレス・知らない引数）を入れない。DB の失敗は SQLSTATE だけを出す | 打つ場所を間違えたパスワードが、標準エラーから端末や記録に残る。見つからない人は「`--suspend` の2番目」のように、引数の順番で言う | `….SA42_what_was_typed_never_appears_…`・`….SA42_when_the_database_refuses_…` |
| 端末に出す氏名と理由は、制御・書式の文字、行と段落の区切り、対にならないサロゲート、割り当てのない文字を `\u{1B}` の形で書く（`OperatorText.Safe`） | 上の表の「制御文字をそのまま出さない」。向きを変える文字や見えない文字でも、同じように隠せる | `….SA42_names_and_reasons_chosen_by_the_staff_…`・`….SA42_only_visible_characters_…` |
| 引数は、コマンド・医療機関コード・利用者ID の後に、決まった `--名前 値` の組だけを受ける。`--reason` と `--trust-source` は1回まで、`--suspend` は何回でも。値が `--` で始まるものは断る | 値を書き忘れると、次の引数の名前が値になる | `Issue84OperatorCommandCommonTests.SA42_without_a_usable_reason_…` |
| `--recover-admin` は、パスワードを求める前に、戻す人と `--suspend` で止める人の全員の氏名・職種・利用状態・最後の変更を出す。打ち直しは求めない | 利用者IDを1文字違えて別の人を止める誤りに、変える前に気づけるようにする。パスワードを入れることが、打ち直しの代わりになる | `….SA40_the_names_of_the_people_to_be_stopped_…` |
| ロックを待つ上限は60秒（画面の操作は5秒） | 乗っ取った側が要求を送り続けて列を伸ばすだけで、復旧のコマンドが時間切れになりうる | 時間そのものの試験は置いていない。待つことは `….SA42_the_command_waits_for_the_lock_…` |
| 監査の番号と日時は、コミットの後に読む。読めなくても 0 で終わり、監査の検索で確かめるよう案内する | 復旧で、もう有効になった鍵を出さずに終わるのを防ぐ | 読めない場合の試験は置いていない |

#### 残した未決

- `--create-initial-admin`・`--reissue-imported-admin` が出す鍵も `second_factor_change` に残すか（21.3節の最後の項目）。残すなら、この2つにも理由を受け取らせて 5.10 の種類を足す。実装Dでは残さない。
- 運用者によるロックの解除・接続元の承認・復旧を、本人に知らせる文（20.9 の表に行がない）。画面設計担当が、G2 の前に足す。

### 21.6 実装Eの受入テストで決めたこと

9・10節と 6.5 に書いていなかった細部を、受入テスト（実装より先に書いた試験）で次のとおりに決めた。実装で合わないと分かったら、試験とこの節を一緒に直す（試験の中身はテスト担当が直す）。

**応答の形**（人はどれも `{ userId, displayName }`、前後は申請の応答と同じ `{ roles, usageStatus, selfApproval, settingValue }` のうち関わる項目）

| 口 | 形 |
| --- | --- |
| `GET /api/admin/staff` | `{ asOf, tenantCode, tenantName, selfApproval, approversAvailable, approval: { guarded, normal }, staff: [...] }` |
| 同じ口の職員ごと | `staffId`・`userId`・`displayName`・`isMe`・`roles`・`rolesRevision`・`permissions`（できる操作。セッションの応答の `permissions` と同じ符号に、医療機関の設定で許した操作を足す）・`usageStatus`・`usageRevision`・`lastLoginAt`・`registeredAt`・`registeredBy`・`sharedUserIdSuspected`・`usableAdmin`・`countedAdmin`・`session: { state, lastActivityAt }`・`credentials: { status, temporaryUntil, hasSecondFactor, lockedUntil, passwordIssued, secondFactorIssued }`（後の2つは `{ at, by }`。まだなら `null`、運用者が出したものは `by` が `null`）・`credentialActions: { resetPassword, enrolSecondFactor }`・`pendingChanges: [{ id, kind, before, after, requester, requestedAt, expiresAt }]`・`lastRolesRequest: { id, status, before, after, requester, requestedAt, expiresAt, decision }`・`ownPendingRequests` |
| `GET /api/admin/privileges` | `{ asOf, operatorsNotIncluded: true, privileges: [{ operation, holders: [{ staffId, userId, displayName, usageStatus }] }] }` |
| `GET /api/auth/notices` | `{ items: [...] }`。項目は `kind`・`id`（文字）・`action`・`occurredAt`・`audience`・`actorKind`（`user`・`operator`）・`performedBy`・`requestedBy`・`approvedBy`・`target`・`before`・`after`・`settingKey`・`reason`・`trustedSource`・`acknowledged` |

**決めたこと**

| 決めたこと | 理由 | 試験 |
| --- | --- | --- |
| 知らせの `kind` は元の表の名前（`password_reset`・`second_factor_change`・`staff_role_change`・`user_usage_change`・`operator_account_action`・`permission_setting_change`・`approval_policy_change`）、`id` はその行の番号。`action` は `second_factor_change` の `enrolled`・`re_enrolled`・`removed` と、`operator_account_action` の `unlocked`・`recovered` だけに入れる | 元の行と1対1にし、確かめた記録（`user_notice_ack`）が別の表の同じ番号と混ざらない | `Issue84NoticeTests` の全部 |
| 自分で承認された「無効からの戻し」も、ほかの管理者に知らせる | #1241 の臨床安全の再確認の R1。兼務 `true` では、退職した医師を1人の管理者が戻せる。本人はログインしないので、ほかの管理者に出なければ、だれも気づかない | `….SA52_what_one_admin_did_alone_…` の `reactivated-a-doctor` |
| 実装Eの間、権限の設定の変更は、変えた人以外の管理者の全員に知らせる | 承認（11.3）ができる実装Fまで、どれも1人で変えたものである。出さないと、一番知らせたい変更がFまで漏れる | 同 `changed-a-permission-setting` |
| 別の管理者が承認した職種の変更は、ほかの管理者に知らせない。管理者でない人の停止と解除も同じ | 9節の表のとおり。2人が関わった変更まで出すと、1人で行われた変更が埋もれる | `….SA52_changes_seen_by_two_admins_…` |
| 「管理者の停止と解除」かどうかは、その操作の時点の職種で決める | 今の職種で決めると、止めた後に管理者を外すだけで、1人で管理者を止めたという知らせが消える | `….SA52_whether_an_admin_was_suspended_…` |
| `--recover-admin` で本人・ほかの管理者に出る `operator_account_action` は1件で、同じ復旧の `second_factor_change` は出さない | 9節 | `….SA52_a_recovery_by_the_operator_…` |
| 管理者の職種が外れた人には、その時からほかの管理者あての項目も `pendingApprovals` も返さない。確かめる口も 404 | 宛先は、読むときの `staff.read` で決める | `….SA52_a_person_who_is_no_longer_an_admin_…` |
| 確かめる口は、全部を記録するか、1つも記録しないか。1つでも自分あてでない項目があれば 404 で、何も残さない | 一部だけ残ると、画面が「記録した」と出した項目と食い違う | `….SA52_an_item_that_is_not_addressed_to_me_…` |
| 件数の `unacknowledged` は、`GET /api/auth/notices` で `acknowledged` が偽の項目の数（管理者は、ほかの管理者あても含む） | 帯1の件数と、開いた後の件数を食い違わせない | `….SA52_the_count_is_the_number_of_…`・`Issue84DirectoryOrderTests` |
| 運用者が出し直した資格情報は、一覧の「出した人」を `null` にする。前に出した管理者の名前を残さない | 出していない人の名前で「仮のパスワードを出した」と出ると、誰が行ったかを取り違える | `Issue84StaffListTests.SA50_credentials_issued_by_the_operator_…` |
| 一覧・CSV・権限の一覧を読むと、監査に `staff.listed`（出力は `staff.exported`）が1件残る。対象は医療機関。監査に書けなければ、中身も返さない | 13節。ADR-0012 | `Issue84StaffExportTests.SA50_every_reading_…` |
| CSV の見出しの行には、少なくとも `医療機関`・`利用者ID`・`氏名`・`職種`・`できる操作`・`利用`・`最終ログイン` を置く。職種と利用の値は画面の言葉（20.3節。複数の職種は `・` でつなぐ）、時刻は日本時間の `yyyy/MM/dd HH:mm`、なければ空。引用符は2つ重ねる。先頭の医療機関・出力した日時・出力した人の行も、同じ決まりで囲み、無害にする | 棚卸しで人が読む紙になる。先頭の行にも、職員が付けた氏名が入る | `Issue84StaffExportTests.SA50_the_csv_*` |
| 権限の一覧の CSV の見出しは `できること`・`利用者ID`・`氏名`・`利用`。1人1行 | 20.10節 | `….SA51_the_exported_privileges_…` |
| 見えない文字だけの氏名（U+3164・U+2800 など、`preinterview.md` の「比べる形」で除くと空になるもの）は、登録で 400 | #1312 のレビューの申し送り。一覧と CSV で、だれの行か分からない | `Issue84RegistrationNameTests` |

**決めていないこと**（試験は、どちらでも通るか、確かめていない。実装の前に決める）

1. **未発行の医師を、検査結果の確認する医師に選べること**（#1312 の臨床安全 S1）。15節は「未発行の医師は候補に出る（着任の前に予約の担当にできる）」と決めている。検査結果の確認だけは別にするか（選べなくする、`reviewerActive` を偽にする）を決める。
2. **自分が対象で、自分も関わった職種の変更を、本人に知らせるか**：自分で申請して別の管理者が承認した場合と、別の管理者の申請を自分で承認した場合。9節の「ほかの人が自分に行ったこと」と「自分が行ったことは出さない」のどちらにも読める。
3. **CSV の「できる操作」「できること」の値**：API の符号（`staff.manage`）か、画面の言葉（20.10節）か。言葉の対応表は画面が持つ決まりなので、サーバーにも置くかを決める。
4. **兼務をやめる変更・別の管理者が承認した兼務の変更と、兼務で1人が承認した管理者の無効化を、ほかの管理者に知らせるか**：9節の表の「権限の設定の変更」「管理者の停止と解除」に入るかが読み取れない。運用者が許した兼務と、運用者による無効化は、出すと決めて試している。
5. `--create-initial-admin`・`--reissue-imported-admin` が出した鍵の知らせ（21.3・21.5節の未決のまま）。知らせには出ない。

**実装のPRで一緒に要ること**：分離の目録（`TenantIsolation/AuthorizationCases.cs`）に、この段の7つの口の事例を足す（口がないうちに足すと、今ある目録の試験が落ちるので、受入テストには入れていない）。`user_notice_ack` を足すときの一覧の直しは 5.8節。

## 22. 未決事項・別のチケットの候補

1. **氏名の変更**（結婚・入力の誤り）。変えると過去の記録の書き手の表示も変わり、別人に見せかけられる。氏名の版を持つ設計が要る。それまでは、登録の誤りは無効化して登録し直す（利用者IDは別のものになる。医師コードは 15節の手順で移す）。
2. CareSupport の「担当が無効」の表示（`care-followup.md`、`care.md`）。実装Aの後に着手できる。
3. **本番前（`before-production` のチケットにする）**：無効にする前に、残っている仕事（書きかけの記録、処方・指示の下書き、**書いた本人しか直せない・取消せない処方・検査の指示・栄養指導の依頼・栄養指導の記録・予診**（15節の表）、これからの予約、未確認の検査結果、継続管理の担当）の件数を出す口。無効にする管理者は記録を読めず、窓の文だけでは確かめられないため。Records・Orders・Reception・CareSupport が数だけを返す。試作では医師の退職が起きないので、今は作らない。あわせて、不在の医師の下書きを別の医師が破棄できるようにするか（`record-corrections.md` 15節の3。本番の前に決める）。
4. 自分の2つ目の要素の付け替え（8.1）。機種変更の頻度が分かってから見直す。
5. 申請の期限（7日）と知らせの期間（90日）は仮の値【推測】。医療機関ごとに変えたい声があれば設定にする。
6. 長くログインのない人の自動の停止は作らない。一覧の最終ログイン日時で棚卸しのときに見つける。
7. **本番前**：承認のときに、承認する人のパスワードかワンタイムコードを求める。共用の端末で、承認する人がログインしたまま離れた間に、申請した人が承認を押せるため（17節の9）。承認の口に項目を足すだけなので、後から足せる。
8. **本番前**：停止・無効の人へのログインの試みを、誰あてか分かるように記録する（7.3）。応答・文の並び・かかる時間を「利用者がいない」と同じに保てることを確かめてから足す。
9. レセコンの医師コードの対応を、無効の職員から別の職員へ1回で移す口（15節）。医師の登録し直しが実際に起きるか、氏名の変更（1）を作るかで要否が変わる。
10. ほかのモジュールの設定への、履歴・監査との照合（11.2、設定メモ 5.3）。設定モジュール（ADR-0014）を作るチケットの受入条件に入れる。
11. 非常時用アカウント（#63、OQ-08）は扱わない。
12. **`auth.*` の設定と権限の設定を変える画面**（20.16）。実装F で口ができるが、P1〜P9 に画面がない。F の後のチケットにする。それまでは API だけで変える。
13. **本番前**：管理者の全員が本人として戻れなくなった診療所（17節の11）に、新しい管理者を立てる手順。だれの依頼を、どの確かめで受けるかの決まりが先に要る。今は、管理者を2人以上置くことを手順書で勧める。
