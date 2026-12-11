# 病名の確定と、受付ごとの公開の読み（構造・データ・API）

- チケット：#466（リスクA）。この設計メモは実装の前の設計で、#466 を閉じない
- 土台：`docs/specs/billing-medical-data.md` 11節の1（BL-4b の前提。以下「BL-4 メモ」）、`docs/specs/prescriptions.md`（Orders のモジュール・マスタの版の表・照合の形・勧告ロック。以下「処方メモ」）、`docs/specs/visit-flow.md`（受付のロックの順、記録の照合の形）
- 関連するADR：ADR-0036（Orders のモジュールとマスタの持ち方。決定1は「病名をどこに置くかは病名のチケットで決める」とした）、ADR-0024（下書きと確定した版）、ADR-0023（モジュールをまたぐ口）、ADR-0015（医療機関の分離）、ADR-0022（患者の基本情報の版）
- 要求：REQ-401（病名の登録）、REQ-307（代行入力）、REQ-320・321（確定・訂正）、REQ-501 の1（確定したものだけを送る）
- 画面と操作の流れは範囲の外（14節）。ここでは画面が使う API とデータの形、状態の意味だけを決める

## 1. 目的と利用場面

医師が、診察の中で患者の病名を付け、転帰（治ゆ・中止など）を付け、誤りを直す（REQ-401）。付けた・変えた病名は医師の確定で正式になり、会計連携（BL-4b）は、その受付で確定した病名の版だけをレセコンへ送る（REQ-501 の1）。

| 誰が | いつ | 何をする | この設計で特に守ること |
| --- | --- | --- | --- |
| 医師 | 診察画面で受付を開いている間（患者の前、急いでいることが多い。キーボード中心） | マスタから病名を選び、修飾語・開始日・疑い・主病を付けて確定する。マスタにない病名は自由記述で付ける | 別の患者・別の受付に付けない（H2 と同じ形の照合）。確定した版は誰も書き換えられない |
| 医師 | 同じ患者の後の受付で | 前に付けた病名に転帰と転帰日を付ける、主病・疑いの印を変える | 他の医師が同時に同じ病名を変えても、どちらかが黙って消えない |
| 医師 | 誤りに気づいたとき | 病名・開始日などを直す（訂正。理由が要る） | 訂正の前の版が残り、何が・誰が・なぜ直したかが分かる |
| 医事職員（BillingLink を通して） | 診察終了の後、中途データを送るとき | その受付で確定した病名を送る（BL-4b） | 下書き・代行入力の未確定を送らない。前の受付で送った病名を毎回送らない |

## 2. 受入条件との対応（#466）

| #466 の受入条件 | 満たす所 |
| --- | --- |
| 1. 病名は患者に属し、医師の確定で版ができる。下書き・代行入力の未確定（REQ-307）と区別できる | 4.1（状態の意味）、5.3 の `disease`・`disease_version`、6.2・6.3、12節（代行入力の下書きは別の表に足す） |
| 2. 版は、どの受付で確定したか（`encounter_id`）を持つ | 5.3 の `disease_version.encounter_id`（非NULL） |
| 3. `IEncounterDiseasesForBilling.ListAsync(EncounterId)` が、その受付で確定した版（付けた・転帰を付けた・直した）だけを返す | 4.3 |
| 4. 各版が、傷病名コード（7桁。未コード化は決まった符号と名前）、修飾語コード、開始日、疑い、主病、転帰と転帰日を型つきで持つ | 4.2 の型、5.2 のマスタの列、5.3 の `disease_content`・`disease_content_modifier` |
| 5. 版は書き換えず、訂正は新しい版。マスタは処方の版の表に `kind = 'disease'` を足す | 5.1 の権限、5.3 の版の連なりの制約と封のトリガー、5.2 |
| 6. 患者単位・操作単位の認可と、医療機関の分離の試験 | 6.1・7節・9節、11.1 の DZ-20〜DZ-23・DZ-25 |

## 3. 比べた案と選んだもの

### 3.1 病名を置くモジュール（処方メモ 13節の1）

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. Orders（スキーマ `orders`）に入れる | マスタの版の表（`orders.master_release`）・変えない版の守り（`ZR002`）・中身の封（`ZR003` の形）・照合・勧告ロックをそのまま使える。病名の版から同じスキーマのマスタの行へ外部キーを張れる。BillingLink は既に Orders を参照してよい（ADR-0036）ので、依存の向きが増えない | 採る |
| B. 新しいモジュール `Zero.Modules.Diagnoses`（スキーマ `diagnoses`） | 「病名は指示ではなく患者の問題の一覧」という意味には合う。しかしマスタの版の表を別に持つか、スキーマをまたいで Orders のマスタを読む（外部キーを張れない）ことになる。依存の向き・モジュールの構造の試験・起動の登録の確かめが増える | 採らない |
| C. Records に入れる | 記録の確定の守りは使えるが、Records がマスタまで持つ。Orders が持つマスタの仕組みを二重に持つ | 採らない |

A の意味：Orders の責任を「医師が確定する指示と病名」に広げる（処方メモ 4.1 に足す）。病名は受付の状態を進めない・指示の進み具合（REQ-410 の4）を持たない点で処方と違うので、処方の表とは別の表にし、共通の表は作らない。病名の数が増えて Orders が重くなったら、スキーマごと別のモジュールへ分けられるよう、病名の表は処方の表を参照しない（参照するのはマスタの表だけ）。

ADR-0036 の決定1 に「病名も Orders に置く」を書き足すかは、このPRの設計担当の確かめで決めてもらう（12節の未決4）。

### 3.2 版の持ち方

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 病名（`disease`。患者に属し変えない）と、確定した版（`disease_version`。追記だけ）。版ごとに病名の状態の全部（中身 `disease_content`）を指す。版は前の版を指して1本の列になる | 受付ごとに「その受付で確定した版」を版の行だけで選べる。転帰を付けた版も、開始日・コードを含む全体を持つので、送る側が前の版と合わせて組み立てない | 採る |
| B. 版に変えた項目だけを持つ（差分） | 送る側・画面が版を辿って今の状態を組み立てる。辿りの誤りが送る内容の誤りになる | 採らない |
| C. 病名の1行を UPDATE で書き換え、履歴は別の表に写す | 確定した内容を書き換えることになる（REQ-320 の3）。写しの漏れがありうる | 採らない |

中身（`disease_content`）を版と別の表にするのは、修飾語を子の表（`disease_content_modifier`）に持ってマスタへ外部キーを張るため（配列の列ではマスタの行を外部キーで指せない）と、代行入力の下書き（12節）が同じ中身を指せるようにするため。処方の `prescription_content` と同じ形で、版が指した中身には修飾語を足させない（封のトリガー。5.3）。

### 3.3 下書きを持つか

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. このチケットでは下書きを持たない。医師が中身を送ると、その操作で版ができる（送ることが確定）。代行入力（REQ-307）の未確定は、後のチケットで別の表 `disease_draft` に置き、医師の確定で版になる | 病名の入力は1件ずつの短い入力で、処方のような自動の保存・確定前の確認の一覧が要らない。下書きがなければ、記録の確定を止める確かめ（処方メモ 6.5 の `IEncounterOpenOrderDrafts`）も要らない。状態は「版がある＝確定」だけになり、取り違えようがない | 採る |
| B. 処方と同じ下書き・確定の2段 | 医師には操作が1つ増える。記録の確定で病名の下書きも数える必要が出る | 採らない（代行入力のチケットで、代行入力の分だけ下書きを足す） |

「医師が確定するまで正式にならない」（REQ-401 の5）は、A では「版を作る操作は医師（`order.confirm`）だけが行える」で満たす。画面は、確定の操作の前に、送る内容（病名・修飾語・開始日・疑い・主病・転帰）を一度示す（14節）。

### 3.4 受付なしの確定

| 案 | 内容 | 採否 |
| --- | --- | --- |
| A. 版は必ず受付で確定する（`encounter_id` 非NULL）。受付が `accepted`・`in_examination` のときだけ確定できる | 「その受付で確定した版」が漏れなく決まる。「診察終了」の後に版が増えないので、送った後に送る内容が変わらない（4.4 の不変条件） | 採る |
| B. 受付なしの確定を許し、送らない（`encounter_id` NULL） | 受付の外で付けた転帰がレセコンに黙って届かない | 採らない（受付の外の整理（月末の転帰の付け直しなど）が要ると分かったら、12節の未決1で決める） |

## 4. 状態の意味と公開の型

### 4.1 状態の意味

| 状態 | 意味 | どう決まるか |
| --- | --- | --- |
| 確定 | 医師が確定した版。正式の病名 | `disease_version` の行があること。版の行は確定でしか作られない |
| 今の版 | 病名の、いちばん新しい確定版 | 後の版（`supersedes_version_id` でこの版を指す版）がない版。Orders の中の1つの照会 `CurrentDiseaseVersions` にまとめ、一覧・重複の知らせ・時系列・書き出しのすべてが使う |
| 置き換え済み | 後の版がある版。読める（REQ-321 の2） | 後の版の `change_kind` で「訂正済み」（`corrected`）か「経過で変わった」（それ以外）かが分かる |
| 転帰済み | 今の版の `outcome` が `none` でない | 今の版の列 |
| （このチケットにない）代行入力・未確定 | 代行入力した、医師の確定を待つ中身 | 12節。`disease_draft`（版の表と別の表）。公開の読み・一覧の確定の欄には出ない |
| （このチケットにない）取消 | 別の患者に付けた病名の取消 | 12節。追記だけの表 `disease_cancellation`。「今の版」の照会に「取消がない」を足す |

版の変わり方（`change_kind`）：

| 値 | 意味 | 前の版 | 理由 |
| --- | --- | --- | --- |
| `added` | 新しく付けた | なし（版1だけ） | なし |
| `outcome` | 転帰と転帰日を付けた・変えた（転帰を `none` に戻すことを含む） | 要 | なし |
| `updated` | 主病・疑いの印を変えた（経過による変更。誤りではない） | 要 | なし |
| `corrected` | 誤りを直した（訂正。どの項目を変えてもよい） | 要 | 要（1〜500文字。REQ-321 の3） |

- `outcome`・`updated` で変えてよい項目は決めておく（アプリで確かめ、違えば 400 `disease-change-kind-mismatch`）：`outcome` は転帰と転帰日だけ、`updated` は疑い・主病だけ。病名・修飾語・開始日を変えるのは `corrected` だけ（誤りでない病名の変化（疑いから確定した別の病名など）は、前の病名に転帰（`discontinued` など）を付け、新しい病名を付ける。レセコンの病名の扱いと同じ形にする）。
- 中身が前の版と同じ版は作らない（400 `disease-no-change`）。

### 4.2 公開の型（Orders。ほかは `internal`）

```
readonly record struct DiseaseId                 // IGuidIdentifier
readonly record struct DiseaseVersionId          // IGuidIdentifier
readonly record struct DiseaseCode               // ZERO のマスタの病名の符号（MasterCodeFormat。DrugCode と同じ形）
readonly record struct DiseaseModifierCode       // 同上（修飾語）
readonly record struct DiseaseClaimCode          // 傷病名コード（7桁 ^[0-9]{7}\z）。Uncoded は未コード化の符号（4.2 の下）
readonly record struct DiseaseModifierClaimCode  // 修飾語コード（4桁 ^[0-9]{4}\z）
enum DiseaseOutcome { None, Cured, Died, Discontinued, Transferred }   // DB 'none'・'cured'・'died'・'discontinued'・'transferred'
enum DiseaseChangeKind { Added, Outcome, Updated, Corrected }          // DB 'added'・'outcome'・'updated'・'corrected'

abstract record DiseaseName
  sealed record CodedDiseaseName(MasterReleaseId Release, DiseaseCode Code, string Name, DiseaseClaimCode ClaimCode) : DiseaseName
  sealed record UncodedDiseaseName(string Name) : DiseaseName   // ClaimCode は常に DiseaseClaimCode.Uncoded

readonly record struct DiseaseOutcomeOn          // (DiseaseOutcome Outcome, DateOnly? On)。生成の関数で「None ⇔ On が null」を守る
sealed record DiseaseModifier(MasterReleaseId Release, DiseaseModifierCode Code, string Name, DiseaseModifierClaimCode ClaimCode, ModifierPosition Position)
enum ModifierPosition { Prefix, Suffix }        // 接頭語・接尾語。表示の並べ方に使う
```

- 傷病名コード・修飾語コードは素の `string` で受け渡さない（CLAUDE.md）。`ToString()` は値をそのまま出してよい（患者の情報でない。`DrugClaimCode` と同じ）。
- 未コード化の病名の符号は `DiseaseClaimCode.Uncoded`（値 `0000999`）の1か所に置く。値はレセプト電算処理の「未コード化傷病名」の符号として公開資料で知られているものだが、この設計メモでは一次資料で確かめていない【要確認】。M4 の ORCA の部品（BL-4 メモ 11節）で確かめ、違えばこの定数だけを直す。DB には未コード化の病名の符号を写さない（5.3。`disease_code` が NULL なら未コード化）。
- `DiseaseOutcomeOn` の転帰日は開始日より前にできない（REQ-401 の3）。病名の状態の全体を表す `DiseaseState(DiseaseName Name, IReadOnlyList<DiseaseModifier> Modifiers, DateOnly StartedOn, bool Suspected, bool Primary, DiseaseOutcomeOn Outcome)` を生成の関数で作り、「転帰日 ≧ 開始日」「修飾語の並びの番号が1から連続」をそこで確かめる。

### 4.3 公開の読みの口 `IEncounterDiseasesForBilling`

Orders が定めて実装する。BillingLink が BL-4b で使う（BL-4 メモ 11節の1、6.1 の手順8）。

```
public interface IEncounterDiseasesForBilling
{
    Task<IReadOnlyList<FinalizedDiseaseForBilling>> ListAsync(EncounterId encounter, CancellationToken cancellationToken);
}

public sealed record FinalizedDiseaseForBilling(
    DiseaseId DiseaseId,
    DiseaseVersionId VersionId,
    int VersionNumber,
    PatientId PatientId,
    DiseaseChangeKind ChangeKind,
    DiseaseName Name,                       // ClaimCode は版が指すマスタの行の値（今の版で引き直さない。BL-4 メモ 4.5 と同じ理由）
    IReadOnlyList<DiseaseModifier> Modifiers,   // 並びの番号の順
    DateOnly StartedOn,
    bool Suspected,
    bool Primary,
    DiseaseOutcomeOn Outcome,
    bool IsCurrent,                         // この版が今の版か（読んだ時点の値。後の版で変えられていれば false。4.4 のとおり、後の受付の操作で変わりうる）
    DateTimeOffset FinalizedAt);
```

返すもの：

1. その受付で確定した版（`disease_version.encounter_id = 受付`）を、病名ごとにまとめる。
2. 病名ごとに、**その受付で確定した版のうち版の番号がいちばん大きいもの1つ**を返す（同じ受付で付けて直したときに、古い版を送らない。付けた・転帰・変えた・直したのどれでも1つ）。
3. その受付で版のない病名は返さない（前の受付で送った病名を毎回送らない）。
4. 並びは病名の版1の確定の時刻、病名の ID の順（送る明細の番号を毎回同じにするため）。
5. 下書き・代行入力の未確定は返さない（そもそも版の表にない。12節で `disease_draft` を足しても、この口は版の表だけを読む）。取消（12節）を足したら、取消した病名は返さない。

- 作業の単位のトランザクションの中で呼ぶ（BL-4 メモ 6.1 の手順1 の受付のロックの後）。行単位のセキュリティで、今の医療機関の行だけを読む。
- 患者の確かめ：返す版の `PatientId` は、版を書くときに受付の患者と照らしたもの（6.1）。BillingLink は受け取った各版の `PatientId` を受付の患者と照らし、違えば送らずに 500 にする（起きないはずの食い違い。止める側に倒す。BL-4b の試験に入れる）。
- `IsCurrent = false` の版（この受付で確定した後、後の受付で転帰・訂正された）を送るかは BL-4b で決める（12節の未決3）。この口は版を返し、判断の材料として `IsCurrent` を渡す。`IsCurrent` は読んだ時点の値で、受付が `examination_finished` になった後でも、同じ患者の別の受付の操作で true から false に変わる（4.4）。
- 中身の名前（`Name.Name`、修飾語の `Name`）は送る明細の写しと下見のためで、ログに出さない（8節）。

### 4.4 受付の状態との関係（不変条件）

| 起きたこと | 結果 |
| --- | --- |
| 病名を付けた・変えた（受付が `accepted`・`in_examination`） | 版ができる。受付の状態は変えない（病名は受付を進めない。処方メモ 3.3 と同じ） |
| 受付が `examination_finished`・`awaiting_billing` のときに版を作ろうとした | 409 `encounter-examination-finished`。何も書かない |
| 取消の受付で版を作ろうとした | 409 `encounter-cancelled` |
| 病名の版がある受付を取り消そうとした | 409 `encounter-has-records`（Orders の `IEncounterRecordPresence` が病名の版も数える） |

成り立つこと（11.1 の順番を変える試験の不変条件）：**受付が `examination_finished` 以降になった後、`ListAsync(その受付)` が返す版の集合（版の ID）と、各版の中身（`IsCurrent` を除く項目。版の指紋）は変わらない。`IsCurrent` は読んだ時点の値で、同じ患者の別の受付（後の版）でその病名が変えられると true から false に変わる（4.3。DZ-15 で確かめる）。** 送る内容を `IsCurrent` で決めると、この不変条件の外に出る（12節の未決3）。理由：版を作る操作（6.2・6.3）は受付の行をロックして状態を確かめ、`accepted`・`in_examination` のときだけ版を足す。状態は後ろへ戻らない（visit-flow.md 6.1）。受付の状態の手での戻し（visit-flow.md 10.1。`in_examination` へ戻す）を足すときは、戻した後に増えた版を「送った後に変わった」（BL-5）で扱う（12節の未決2）。

## 5. データモデル

共通は visit-flow.md 5節・処方メモ 5節のとおり（`tenant_id` と行単位のセキュリティ、一意制約・外部キーは `tenant_id` を先頭に、外部キーは `NO ACTION`・`RESTRICT`、スキーマをまたぐ外部キーを張らない、時刻は DB の `now()`、職員の列は `ICurrentUser.StaffId` から、**複合の外部キーの列は非NULL**（処方メモ 5.3 の冒頭。MATCH SIMPLE の穴）。

### 5.1 表の一覧と権限

| 表 | 性格 | `zero_app` の権限 |
| --- | --- | --- |
| `orders.disease_master` | その他（マスタ） | SELECT |
| `orders.disease_modifier_master` | その他（マスタ） | SELECT |
| `orders.disease` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.disease_content` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.disease_content_modifier` | 確定版・保存期間あり | SELECT、INSERT |
| `orders.disease_version` | 確定版・保存期間あり | SELECT、INSERT |

- 確定版の表を足すので、`DatabasePrivilegeRules`（関門のファイル）の変更と `gate-change-approved` が要る。`OrdersModule.AppendOnlyTables` に4つの表を足す（起動時の確かめ `DatabaseRoleGuard` の7）。
- **UPDATE を与えない**（処方メモ 6.4 の2 と同じ。ロックのために与えると、アプリの接続から病名の `patient_id` や版の中身を書き換えられる形になる）。同時の変更は勧告ロック（6.0）で並べる。
- マスタの2つの表は `orders.master_row_immutable()`（`ZR002`）と TRUNCATE を拒むトリガー（処方メモ 13節の18 を当てたもの）を置く。

### 5.2 マスタ（`kind = 'disease'`）

- `orders.master_release.kind` と `orders.master_current.kind` の CHECK を `kind IN ('drug','usage','disease')` に広げる（移行で CHECK を落として張り直す。既存の行は `drug`・`usage` だけなので違反しない）。1つの版（`kind = 'disease'`）が病名と修飾語の両方を持つ。
- 架空のマスタ：`src/Modules/Zero.Modules.Orders/Masters/zero-fictional-disease-master-2026.12.1.json`（出典 `ZERO架空マスタ`、版 `2026.12.1`）。病名の名前は一般の病名（例：2型糖尿病、本態性高血圧症、脂質異常症、急性上気道炎）でよいが、**ZERO の符号（`ZD0001` など）と傷病名コード・修飾語コードは架空の値**にし、実在の MEDIS の病名交換用コード・レセプト電算処理の傷病名コードを写さない（OQ-09。本物のマスタは M4 の前）。架空の7桁は `9` で始め（例 `9000001`）、未コード化の符号 `0000999` と重ならないことを読み込みで確かめる。
- 読み込みは処方のマスタと同じ流れ（`OrdersModule.SeedDevelopmentMastersAsync`、要約値 `content_sha256` の照合、`master-version-content-changed`）。

`orders.disease_master`（病名。版ごと）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`release_id` | `uuid` | 主キーの一部。`release_kind text NOT NULL CHECK (release_kind = 'disease')`、`FOREIGN KEY (tenant_id, release_id, release_kind) REFERENCES orders.master_release (tenant_id, id, kind)` |
| `code` | `text` | 主キーの一部（`DiseaseCode`。値の型と同じ書式の CHECK） |
| `name` | `text` | 非NULL、1〜200文字 |
| `name_kana` | `text` | 非NULL（検索用） |
| `claim_code` | `text` | 非NULL、`CHECK (claim_code ~ '^[0-9]{7}$' AND claim_code <> '0000999')` |
| `available` | `boolean` | 非NULL |

`orders.disease_modifier_master`（修飾語。版ごと）：`tenant_id`・`release_id`・`release_kind`（同上）、`code`（主キーの一部、`DiseaseModifierCode`）、`name`（1〜50文字）、`name_kana`、`position`（`CHECK (position IN ('prefix','suffix'))`）、`claim_code`（非NULL、`^[0-9]{4}$`）、`available`。

### 5.3 病名と版

`orders.disease`（病名。1件1行、変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`DiseaseId`） |
| `tenant_id`・`patient_id` | `uuid` | 非NULL（`PatientId`。**病名は患者に属す**） |
| `created_encounter_id` | `uuid` | 非NULL（付けた受付。スキーマをまたぐ外部キーは張らない） |
| `created_by` | `uuid` | 非NULL（`StaffId`） |
| `created_at` | `timestamptz` | 非NULL、既定 `now()` |
| `create_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, created_by, create_request_id)` |

- `UNIQUE (tenant_id, id, patient_id)`（中身・版の外部キーの参照先）。

`orders.disease_content`（病名の状態の全部。版を作るたびに1行足す。変えない）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー |
| `tenant_id`・`disease_id`・`patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, disease_id, patient_id) REFERENCES orders.disease (tenant_id, id, patient_id)` |
| `disease_release_id`・`disease_release_kind`・`disease_code` | `uuid`・`text`・`text` | `disease_release_kind` は非NULL、`CHECK (disease_release_kind = 'disease')`。コード化した病名なら `release_id`・`code` が非NULL で `FOREIGN KEY (tenant_id, disease_release_id, disease_code) REFERENCES orders.disease_master (tenant_id, release_id, code)`。未コード化なら両方 NULL。`CHECK ((disease_release_id IS NULL) = (disease_code IS NULL))`（片方だけの NULL で外部キーの確かめが飛ぶ穴を塞ぐ） |
| `disease_name` | `text` | 非NULL、1〜200文字（コード化なら選んだときのマスタの名前の写し、未コード化なら医師が書いた名前）。使えない文字（制御文字・U+202E など）はアプリで 400（patient-background.md の入力の検査と同じ一覧） |
| `started_on` | `date` | 非NULL |
| `suspected`・`is_primary` | `boolean` | 非NULL |
| `outcome` | `text` | 非NULL、`CHECK (outcome IN ('none','cured','died','discontinued','transferred'))` |
| `outcome_on` | `date` | `CHECK ((outcome = 'none') = (outcome_on IS NULL))`、`CHECK (outcome_on IS NULL OR outcome_on >= started_on)`（REQ-401 の3） |
| `modifier_count` | `smallint` | 非NULL、`CHECK (modifier_count BETWEEN 0 AND 20)`（版が指す前に、修飾語の行の数とアプリで照らす。封の後は行が増えない） |
| `created_at`・`created_by` | | 非NULL |

- `UNIQUE (tenant_id, id, disease_id, patient_id)`（版から）、`UNIQUE (tenant_id, id)`（修飾語から）。
- 修飾語の上限 20 は、レセコンが受ける数を確かめていない仮の値【要確認】（M4 の部品で確かめ、広げるなら CHECK を緩める移行。狭めるときは既存の行を確かめる）。

`orders.disease_content_modifier`（修飾語。中身ごと）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `tenant_id`・`content_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, content_id) REFERENCES orders.disease_content (tenant_id, id)` |
| `seq` | `smallint` | 主キー `(tenant_id, content_id, seq)`、`CHECK (seq BETWEEN 1 AND 20)` |
| `modifier_release_id`・`modifier_release_kind`・`modifier_code` | | すべて非NULL、`modifier_release_kind = 'disease'`、`FOREIGN KEY (tenant_id, modifier_release_id, modifier_code) REFERENCES orders.disease_modifier_master (tenant_id, release_id, code)`（**マスタにない修飾語は入らない**） |

- **封のトリガー**（処方の `ZR003` と同じ形。関数 `orders.disease_content_sealed()`、AFTER INSERT の行のトリガー、SQLSTATE `ZR003`）：`disease_content_modifier` の INSERT は、同じ医療機関の `disease_version.content_id` が既にその中身を指していれば拒む。確定した版に、新しい版も監査もないまま修飾語が増えるのを防ぐ。正しい流れは「中身 → 修飾語 → 版」の順に書くので当たらない。`disease_version` に `(tenant_id, content_id)` の索引を置く。
- 修飾語の `seq` が1から連続していること、行の数が `modifier_count` と同じことは、版を足す直前にアプリが確かめ、試験で見る（DB の CHECK は他の行を数えられない）。

`orders.disease_version`（確定した版。追記だけ）

| 列 | 型 | 制約 |
| --- | --- | --- |
| `id` | `uuid` | 主キー（`DiseaseVersionId`） |
| `tenant_id`・`disease_id`・`patient_id` | `uuid` | 非NULL。`FOREIGN KEY (tenant_id, disease_id, patient_id) REFERENCES orders.disease (tenant_id, id, patient_id)` |
| `version_number` | `integer` | 非NULL、`CHECK (version_number >= 1)`、`UNIQUE (tenant_id, disease_id, version_number)` |
| `supersedes_version_id`・`supersedes_version_number` | `uuid`・`integer` | 版1は両方 NULL、版2以降は両方非NULL：`CHECK ((version_number = 1) = (supersedes_version_id IS NULL))`、`CHECK ((supersedes_version_id IS NULL) = (supersedes_version_number IS NULL))`、`CHECK (supersedes_version_number IS NULL OR version_number = supersedes_version_number + 1)`。`FOREIGN KEY (tenant_id, supersedes_version_id, disease_id, supersedes_version_number) REFERENCES orders.disease_version (tenant_id, id, disease_id, version_number)`（**同じ病名の、1つ前の番号の版だけ**を指せる） |
| | | `UNIQUE (tenant_id, supersedes_version_id)`（**版の列は枝分かれしない**。同じ版を2つの版が置き換えることを DB が拒む。NULL は重ならないので版1は通る） |
| `change_kind` | `text` | 非NULL、`CHECK (change_kind IN ('added','outcome','updated','corrected'))`、`CHECK ((version_number = 1) = (change_kind = 'added'))` |
| `correction_reason` | `text` | `CHECK ((change_kind = 'corrected') = (correction_reason IS NOT NULL))`、`CHECK (correction_reason IS NULL OR length(btrim(correction_reason)) BETWEEN 1 AND 500)` |
| `content_id` | `uuid` | 非NULL、`FOREIGN KEY (tenant_id, content_id, disease_id, patient_id) REFERENCES orders.disease_content (tenant_id, id, disease_id, patient_id)`（**同じ病名・同じ患者の中身だけ**）。`UNIQUE (tenant_id, content_id)`（1つの中身を2つの版が指さない） |
| `encounter_id` | `uuid` | 非NULL（**確定した受付**。書くときに `LockAsync` で読んだ受付の患者と `patient_id` を照らす） |
| `finalized_by` | `uuid` | 非NULL（`StaffId`。確定した医師）。代行入力（12節）で `entered_by` を足すまでは、入力した人＝確定した人 |
| `finalized_at` | `timestamptz` | 非NULL、既定 `now()` |
| `finalize_request_id` | `uuid` | 非NULL、`UNIQUE (tenant_id, finalized_by, finalize_request_id)` |
| `patient_demographics_version` | `integer` | 非NULL（ADR-0022） |

- `UNIQUE (tenant_id, id, disease_id, version_number)`（前の版の外部キーの参照先）。索引 `(tenant_id, encounter_id)`（4.3 の読み）、`(tenant_id, patient_id)`。
- 版1の `encounter_id` は病名の `created_encounter_id` と同じ（アプリで書く。試験で見る）。
- 「今の版」は `NOT EXISTS (SELECT 1 FROM orders.disease_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)`。枝分かれしないので、病名ごとにちょうど1つ。

## 6. 手順

すべて1つの作業の単位のトランザクション。

### 6.0 ロックの順と同時の変更

ロックの順は「受付の行（`IEncounterProgress.LockAsync`）→ 患者の病名の勧告ロック → 監査」（visit-flow.md 6.0 の「自分の行」を勧告ロックで置き換える。処方メモ 6.4 の2 と同じ理由で行のロックは使わない）。

- 勧告ロックの鍵：`pg_advisory_xact_lock(hashtextextended('orders.patient-diseases:' || tenant_id || ':' || patient_id, 0))`。病名ごとでなく**患者ごと**にするのは、付ける操作の重複の確かめ（6.2 の手順4。同じ患者に同じ病名が二つ）も同じ鍵で並べるため。1人の患者の病名の操作は少なく、待ちは問題にならない。
- 同じ病名を2人が同時に変えたとき、後の人は `expectedVersionId` が今の版でなくなっているので 409 `disease-version-conflict`（REQ-326 と同じ。上書きしない）。ロックを外した書き方の誤りが残っても、`UNIQUE (tenant_id, supersedes_version_id)` と版の番号の一意で DB が拒む（二重の守り。11.1 の DZ-07 で確かめる）。

### 6.1 照合（どの操作にも共通）

- 受付をパスに持つ操作（付ける・一覧）：`LockAsync` か `IEncounterDirectory.GetAsync` で読んだ受付の患者を正とする。本文の `patientId` がそれと違えば 409 `disease-context-mismatch`。
- 病名をパスに持つ操作（変える）：本文の `patientId`・`encounterId` を受け取り、病名の行の `patient_id` と受付の患者がどちらも本文の `patientId` と同じでなければ 409 `disease-context-mismatch`（別の患者の受付で、前の患者の病名を変えることを止める）。何も書かない（拒否の記録は残す）。
- 版を比べる操作は、`expectedVersionId` の版の `disease_id`・`patient_id` も照らす（lessons.md の「比べる版でも結ぶ」）。違えば 409 `disease-context-mismatch`。
- 画面は、本文の `patientId`・`encounterId` を開いている受付（画面の URL の受付）から入れる（処方・記録と同じ）。

### 6.2 付ける（`added`）

`POST /api/encounters/{encounterId}/diseases`

1. `LockAsync(受付)`。見えなければ 404。本文の `patientId` と照らす（6.1）。
2. 同じ職員の同じ `requestId` の病名があれば、同じ受付・同じ患者で中身が同じなら 200 で同じものを返す。違えば 409 `request-id-reused`。
3. 取消の受付なら 409 `encounter-cancelled`。`examination_finished`・`awaiting_billing` なら 409 `encounter-examination-finished`（4.4）。
4. 勧告ロック（6.0）。同じ患者の今の版のうち、転帰が `none` で同じ病名（コード化なら同じ `disease_code`、未コード化なら名前の前後の空白を除いて同じ）のものがあり、その病名の ID が本文の `acknowledgedDuplicateOf` に入っていなければ 409 `disease-duplicate`（重なる病名の ID・開始日だけを返す。REQ-401 の4。知らせるだけで、確かめたうえで付けることは止めない）。
5. 本文の中身を読む（7.2 の入力の検査）。コード化の病名・修飾語は、本文の版（`releaseId`）が今の版（`master_current`）で、マスタの行が `available = true` でなければ 409 `master-entry-unavailable`（どの項目か）。開始日・転帰日が受付の診療日（`EncounterSummary.ServiceDate`）より後なら 400 `date-after-service-date`。
6. 患者の基本情報の版の番号を読む。
7. 病名・中身・修飾語・版1（`change_kind = 'added'`、`encounter_id = 受付`、`finalize_request_id = create_request_id` と同じ値）を足す。6.3 の手順3 で同じ `requestId` を探すときは版1の行も対象に含む（付けたときと同じ `requestId` で変えると 409 `request-id-reused` になり、一意の違反の 500 にしない）。
8. 監査 `disease.added`。

### 6.3 変える（`outcome`・`updated`・`corrected`）

`POST /api/diseases/{diseaseId}/versions`

1. 病名の行を読む（見えなければ 404）。6.1 の照合（本文の `patientId` と病名の患者）。
2. `LockAsync(本文の encounterId)`。見えなければ 404。受付の患者が本文の `patientId` と違えば 409 `disease-context-mismatch`。
3. 同じ `requestId` の版があれば、同じ病名・同じ `expectedVersionId`・同じ中身なら 200 でその版を返す。違えば 409 `request-id-reused`。
4. 取消の受付は 409 `encounter-cancelled`、`examination_finished`・`awaiting_billing` は 409 `encounter-examination-finished`。
5. 勧告ロック（6.0）。今の版を読み、`expectedVersionId` でなければ 409 `disease-version-conflict`（今の版の ID と番号だけを返す）。`expectedVersionId` の版が別の病名・別の患者なら 409 `disease-context-mismatch`。
6. 本文の中身を読み（7.2）、4.1 の `change_kind` ごとの変えてよい項目を確かめる（400 `disease-change-kind-mismatch`、400 `disease-no-change`）。`corrected` は理由が要る（400 `correction-reason-required`）。`corrected` で病名を別の病名に直すとき、および `outcome`・`corrected` で転帰を `none` 以外から `none`（継続）に戻すときは、6.2 の手順4 の重複の確かめも行う（変える病名自身は除く。転帰を継続に戻す場合は #544 で足した。`diseases-ui.md` 11.1 の4）。コード化の項目は、**前の版から変えていない項目は前の版のマスタの行のまま**受ける（古い版の行でもよい。病名・修飾語を選び直したときだけ今の版を求める。手順は 6.2 の5）。
7. 患者の基本情報の版の番号を読む。
8. 新しい中身・修飾語・版（`version_number = 前 + 1`、`supersedes_version_id = expectedVersionId`、`encounter_id = 本文の受付`）を足す。前の版・中身は変えない。
9. 監査 `disease.version_finalized`（`change_kind` を補足に）。

操作の権限はどちらも `order.confirm`（医師だけ。設定で変えられない。REQ-701 の2、`PhysicianOnlyOperations`）。看護師・管理栄養士・医事職員は 403（何も書かない。拒否の記録は残す）。「結果が分からない」（503 `commit-outcome-unknown`）のときは同じ `requestId` で送り直す（手順3で同じ版が返る）。

前の受付で付けた病名を後の受付で変えると、版の `encounter_id` は後の受付になる（4.3 で後の受付の送信に入る）。

### 6.4 一覧

`GET /api/encounters/{encounterId}/diseases`（権限 `order.confirm.view`。12節の未決5）

- `IEncounterDirectory.GetAsync` で受付を読み、`IPatientAccessAudit.OpenAsync`（閲覧の記録）を通してから返す。パスに患者IDを取らない（受付から患者を決める。処方メモ 6.4 と同じ理由）。
- 応答の先頭に `encounterId`・`patientId`（受付から決めた値）を置く（画面が遅れた応答を開いた受付と照らすため。処方メモ 7.3）。
- `current`：患者の今の版すべて（転帰済みを含む。`outcome` で画面が分ける）。1件：`diseaseId`、`versionId`、`versionNumber`、`changeKind`、名前（`coded`・`code`・`claimCode`・`name`・`source`・`version`、未コード化は `coded: false` と `name` だけ）、`modifiers`（`code`・`name`・`position`・`claimCode`・`releaseId`・`source`・`version`。版の3つは #544 で足した。変えない修飾語を行の値のまま送るため。`diseases-ui.md` 11.1 の1）、`displayName`（接頭語＋病名＋接尾語。サーバーで1か所で作る）、`startedOn`、`suspected`、`primary`、`outcome`、`outcomeOn`、`finalizedBy`（`staffId`・`displayName`）、`finalizedAt`、`encounterId`（この版を確定した受付）、`changedInThisEncounter`（この受付で確定した版があるか）、`lastCorrectedVersionNumber`（版の連なりで `corrected` の版のうち最大の番号。なければ `null`。一覧だけ。#544）、`availability`（`ok`・`disease-unavailable`・`modifier-unavailable`・`release-outdated`。訂正で選び直しが要るかの印）。
- `availability` は、今のマスタの版（`master_current`）で同じ符号の行を引いて決める（#544 で直した。`diseases-ui.md` 11.1 の3）。病名を先に、修飾語を後に見る：コード化の病名の符号が今の版にない・`available = false` なら `disease-unavailable`、修飾語のどれかがそうなら `modifier-unavailable`、それ以外で病名か修飾語の版が今の版でなければ `release-outdated`（今のマスタがない医療機関のコード化の行・修飾語もこれ）、すべて今の版なら `ok`（未コード化の病名は修飾語だけで決める）。版の履歴の各版も同じ判定。
- 版の履歴（置き換え済みの版を辿る閲覧。REQ-324）は、`GET /api/diseases/{diseaseId}/versions?encounterId=`。一覧と同じく権限は `order.confirm.view`（医師以外は 403。拒否の記録は残す）。**`encounterId` は必須。省いた・空・GUID の形でない（空の GUID を含む）ときは 400 で、病名の中身・患者の ID を返さず、閲覧の記録を残さない**（病名の患者で読み直す形にしない。#475 のセキュリティのレビューの推奨で足した）。手順：
  1. 問い合わせの `encounterId` で `IEncounterDirectory.GetAsync` を呼び、受付から患者を決める（本文やパスの患者IDを使わない）。見えなければ（別の医療機関を含む）404。
  2. 病名の行を読む。見えなければ（別の医療機関を含む）404。
  3. 病名の `patient_id` が受付の患者と違えば 409 `disease-context-mismatch`。応答に病名の中身を含めず、閲覧の記録（`patient.viewed`）を残さない。取り違えの未遂として拒否の記録に残す（8節）。
  4. 照らし合った後にだけ `IPatientAccessAudit.OpenAsync`（受付の患者で閲覧の記録）を通し、版の履歴を返す。応答の先頭に `encounterId`・`patientId` を置く（一覧と同じ）。
  - 照らす順は「受付から患者を決める → 病名の患者と照らす → 閲覧の記録 → 返す」で、閲覧の記録が別の患者に付くことと、照らす前に中身を読んで返すことを防ぐ（lessons の「患者の照らし合わせは閲覧にも当てる」）。

### 6.5 受付の取消との関係

Orders の `IEncounterRecordPresence.HasAnyRecordAsync` に「その受付で確定した病名の版がある」を足す（`orders.disease_version.encounter_id`）。版のある受付の取消は 409 `encounter-has-records`。取り消したいときは、先に病名の取消（12節）が要る。

## 7. API

本文の知らない項目は 400。書き込みの応答・409 は病名の中身（名前・修飾語・日付）を返さない（処方・記録と同じ。409 `disease-duplicate` は重なる病名の ID と開始日だけ）。マスタの検索は患者の情報を含まないので閲覧の記録をしない。

### 7.1 マスタ

| API | 内容 |
| --- | --- |
| `GET /api/order-masters/diseases?q=&limit=` | 今の版の、使える病名の検索（名前・かな・符号の前方一致と部分一致、上限50）。項目：`releaseId`、`source`、`version`、`code`、`name`、`claimCode` |
| `GET /api/order-masters/disease-modifiers?q=&limit=` | 同じ形で修飾語。`position` を足す |

権限は `order.confirm.view`。`q` は100文字以下（処方メモ 13節の20）。症状・検査値から候補を出す機能は持たない（REQ-401 の7。検索は文字の一致だけ）。

### 7.2 付ける・変える

| API | 本文 | 応答 |
| --- | --- | --- |
| `POST /api/encounters/{encounterId}/diseases` | `requestId`、`patientId`、`disease`（下）、`acknowledgedDuplicateOf`（任意。病名の ID の配列） | 201：`diseaseId`、`versionId`、`versionNumber`、`finalizedAt` |
| `POST /api/diseases/{diseaseId}/versions` | `requestId`、`patientId`、`encounterId`、`expectedVersionId`、`changeKind`（`outcome`・`updated`・`corrected`）、`disease`（下。変えない項目も含めた全体）、`correctionReason`（`corrected` のとき）、`acknowledgedDuplicateOf`（任意） | 201：同上 |

`disease`：

```json
{
  "name": { "coded": true, "releaseId": "…", "code": "ZD0001" },
  "modifiers": [ { "releaseId": "…", "code": "ZM0001" } ],
  "startedOn": "2026-12-09",
  "suspected": false,
  "primary": true,
  "outcome": { "kind": "none" }
}
```

- 未コード化：`"name": { "coded": false, "text": "…" }`（1〜200文字、前後の空白を除く、使えない文字は 400）。応答・一覧で「マスタにない病名」と分かる（`coded: false`。REQ-401 の1。BL-4b の下見でも知らせる）。
- 転帰：`{ "kind": "cured", "on": "2026-12-20" }`。`none` のとき `on` を送ると 400。
- 日付は `YYYY-MM-DD` の文字列だけ（時刻・時差つきは 400）。開始日・転帰日は受付の診療日以前（6.2 の5）。転帰日 < 開始日は 400 `outcome-before-start`（REQ-401 の3。DB の CHECK も拒む）。
- 修飾語の並びは本文の配列の順（`seq` は1から振る）。同じ修飾語の重複は 400。21個以上は 400。

## 8. 監査

| 符号 | 患者ID | 対象 | いつ |
| --- | --- | --- | --- |
| `disease.added` | 必須 | `disease_version` | 6.2 |
| `disease.version_finalized` | 必須 | `disease_version` | 6.3（`change_kind`、前の版の ID を補足に） |
| 既存の `patient.viewed` | 必須 | `patient` | 6.4（`OpenAsync`） |

- 病名の名前・修飾語・日付・訂正の理由は、監査ログとアプリのログに出さない（ID から辿れる）。トリガーの例外の文言には表と列の名前だけを入れる（処方メモ 13節の23）。
- 409 `disease-context-mismatch` は取り違えの未遂として拒否の記録に残す（処方・記録と同じ扱い。書く操作と版の履歴の口のどちらでも）。
- 実装（#466）では、拒否の記録の操作の符号を `order.disease_context_mismatch` とし、監査には成功の `disease.added`・`disease.version_finalized` と分けた符号 `disease.context_mismatch`（denied、患者は受付・病名の行の値）で残す（成功の記録の数に未遂が混ざらないように）。

## 9. 失敗したとき・誤って使われたときの扱い

| 場面 | 扱い |
| --- | --- |
| 別のタブ・別の患者の受付から付ける・変える | 409 `disease-context-mismatch`、何も書かない（6.1） |
| 別の患者の病名の ID・版の ID を送る | 409 `disease-context-mismatch`。DB の複合の外部キー（中身・版 → 病名の患者）も拒む |
| 別の医療機関の病名・受付・版の ID | 404（行単位のセキュリティで見えない）。マスタも医療機関ごとで、別の医療機関の版の ID は 409 `master-entry-unavailable` |
| 医師以外が付ける・変える | 403、何も書かない |
| 二度押し・送り直し | `requestId` で同じ結果（版は1つ、確定日時も同じ） |
| 2人が同時に同じ病名を変える | 後の人は 409 `disease-version-conflict`。DB の一意（枝分かれしない）も拒む |
| 転帰していない同じ病名を付ける | 409 `disease-duplicate`。確かめた ID を付けて送り直せば付けられる |
| 転帰日が開始日より前、未来の日付 | 400（DB の CHECK も転帰日 < 開始日を拒む） |
| 訂正の理由が空 | 400。DB の CHECK も拒む |
| 確定した版・中身・修飾語を書き換える | アプリの接続は UPDATE・DELETE の権限がなく拒まれる。版が指した中身に修飾語を足すと `ZR003` |
| 記録の確定の後（`examination_finished`・`awaiting_billing`）の受付で付ける・変える | 409 `encounter-examination-finished`（4.4。送った後に送る内容が変わらない） |
| 取消の受付で付ける・変える | 409 `encounter-cancelled` |
| 病名の版がある受付を取り消す | 409 `encounter-has-records` |
| 使えなくなった（販売中止に当たる「廃止」）マスタの病名を選ぶ | 409 `master-entry-unavailable` |
| 病名のマスタが読み込まれていない医療機関 | マスタの検索は空。コード化の病名は 409 `master-not-loaded`、未コード化の病名は付けられる |

危険事象の一覧（`docs/requirements/hazards.md`）には、実装のPR（#466）で HZ-125〜128 として足した。元の申し送り：「別の患者・別の受付に病名を付ける・変える」→ 6.1・11.1 の DZ-20〜23、「確定した病名の黙った書き換え（版の枝分かれ・同時の変更の上書き）」→ 5.3・6.0・DZ-05〜08、「受付の外で付けた転帰がレセコンに届かない」→ 3.4・12節の未決1、「マスタにない病名を気づかずに送る」→ 7.2・BL-4b の下見。

## 10. 医療機器プログラムの見通し

病名はマスタからの選択と医師の自由記述だけで、症状・検査値から病名の候補を出さない（REQ-401 の7、`docs/research/samd-feature-classification.md` の F-10）。重複の知らせ（REQ-401 の4）は同じ符号・同じ名前の一致を見るだけで、医学的な判断をしない。

## 11. どう確かめるか

### 11.1 自動の試験（名前に `DZ-xx` と受入条件・要求の番号を入れる）

受入テストはテスト担当が先に書く（リスクA）。この表はその元で、`[Trait("Req", "REQ-401")]` などを付ける。

| 番号 | 層 | 確かめること | 受入条件 |
| --- | --- | --- | --- |
| DZ-01 | 単体 | `DiseaseClaimCode`・`DiseaseModifierClaimCode` の書式（7桁・4桁、`\z`、全角・改行つきを拒む）。`DiseaseState` の生成が「転帰日 < 開始日」「`None` で日付あり」「転帰ありで日付なし」を拒む | 4 |
| DZ-02 | DB | 実行用の接続で、転帰と転帰日の組・転帰日 < 開始日・コードと版の片方だけの NULL・7桁でない `claim_code`（所有者でマスタに）・マスタにない病名と修飾語・`release_kind` が `drug` のマスタを指す行が拒まれる | 4 |
| DZ-03 | DB | 複合の外部キーの列の非NULL：`disease_content` の `disease_id`・`patient_id`、`disease_version` の `disease_id`・`patient_id`・`content_id`、修飾語の `content_id`・`modifier_release_id`・`modifier_code` を1列ずつ NULL にした INSERT が拒まれる（NULL 以外なら外部キーで拒まれる値の組で。処方メモ 11.1 と同じ作り） | 1・5 |
| DZ-04 | DB | 別の患者の病名を指す中身・版、別の病名の中身を指す版、別の病名の版を前の版に指す版が拒まれる | 1・5 |
| DZ-05 | DB | 版の連なり：前の版のない版2、版1で前の版あり、番号が飛ぶ版（版1を指す版3）、同じ版を指す2つ目の版（枝分かれ）、`corrected` で理由なし・空白だけ、`outcome` で理由あり、版1が `added` でない、が拒まれる。正しい版2は通る | 5 |
| DZ-06 | DB | 実行用の接続で4つの表への UPDATE・DELETE・TRUNCATE が拒まれる（権限の一覧の試験と `DatabaseRoleGuard` の7）。版が指した中身への修飾語の INSERT が `ZR003` で拒まれ、版の内容が変わらない。誰も指していない中身には足せる | 5 |
| DZ-07 | API | 同じ版を `expectedVersionId` にした2つの変更を並行に送ると、1つだけ通り、もう一方が 409 `disease-version-conflict` | 5 |
| DZ-08 | DB | マスタの不変：所有者の接続でも病名・修飾語のマスタの UPDATE・DELETE・TRUNCATE が拒まれる。同じ版の中身を変えたファイルの読み込みが止まる | 5 |
| DZ-10 | API | 付ける：版1ができ、`encounter_id` が受付、`finalized_by` が医師。二度送っても版は1つで確定日時が同じ | 1・2 |
| DZ-11 | API | 変える：`outcome`・`updated`・`corrected` で版2・3ができ、前の版の中身が変わらない（版の指紋を比べる）。`outcome` で病名を変えると 400、変化なしは 400 | 1・5 |
| DZ-12 | API | 重複：転帰していない同じ病名は 409 `disease-duplicate`、確かめた ID を付ければ付けられる。転帰済みの同じ病名は知らせない。訂正で病名を変えるとき、転帰・訂正で転帰を継続に戻すときも同じ（変える病名自身は挙げない。#544） | REQ-401 の4 |
| DZ-13 | API | 受付の状態：`examination_finished`・`awaiting_billing`・取消の受付で付ける・変えると 409 で何も増えない。版のある受付の取消が 409 | 2・4.4 |
| DZ-15 | 口 | `ListAsync`：受付 E1 で付けた A・B、E2 で A に転帰、E2 で C を付けて同じ E2 で C を訂正、のとき、E1 は A(版1)・B(版1)、E2 は A(版2)・C(版2) だけを返す。E1 を診察終了にした後で E2 の転帰を付けると、`ListAsync(E1)` の A(版1) の `IsCurrent` は true から false に変わり、版の ID と中身は変わらない（4.4）。別の患者の受付の版は混ざらない。各版の傷病名コードは版が指すマスタの行の値（新しいマスタの版を入れても変わらない）。未コード化は `0000999` と名前 | 3・4 |
| DZ-20 | API | 患者単位の照合：本文の `patientId` が受付と違う付ける、病名の患者と違う変える、別の患者の受付で前の患者の病名を変える、別の病名の版を `expectedVersionId` にする、がすべて 409 で何も書かれない（`NFR027_…` と同じ形）。閲覧の口：患者 P1 の受付の `encounterId` で患者 P2 の病名の版の履歴（`GET /api/diseases/{P2の病名}/versions?encounterId={P1の受付}`）を読むと 409 `disease-context-mismatch` で、応答に病名の中身がなく、`patient.viewed` が増えず、拒否の記録が1件残る。一覧（6.4）と版の履歴を正しく読むと、`patient.viewed` が受付の患者で1件ずつ残る（病名の患者が別でも受付の患者に付く形を許さない） | 6 |
| DZ-21 | API | 操作単位の認可：看護師・管理栄養士・医事職員の付ける・変えるが 403 で何も書かれない。マスタ・一覧・版の履歴の読みも医師以外は 403（今の `order.confirm.view`）で、閲覧の記録が増えない | 6 |
| DZ-22 | API | 医療機関の分離：別の医療機関の病名・版・受付の ID は 404（書く操作に加え、一覧に別の医療機関の受付の ID、版の履歴に別の医療機関の病名の ID・受付の ID を渡したときも 404 で、閲覧の記録が増えない）、別の医療機関のマスタの版の ID は 409。別の医療機関の作業の単位で `ListAsync` を呼ぶと空 | 6 |
| DZ-23 | DB | 医療機関の分離の共通の試験（全表の行単位のセキュリティ）に6つの表を足す | 6 |
| DZ-25 | 順番 | 順番を変えても成り立つか（design-and-verification.md 3.5）。患者 P1・P1'（同じ読み）の受付を開き、操作（付ける、転帰、変える、訂正、相手の受付の ID で送る、別の病名の版で送る、記録の確定、同時の変更）を `System.Random(466)` の列で流し、毎回「P1' の病名・版が増えていない（P1' を開いた操作を除く）」「確定した版の中身（指紋）が変わらない」「病名ごとに今の版がちょうど1つ」「`examination_finished` の受付の `ListAsync` が返す版の ID の集合と各版の中身（`IsCurrent` を除く指紋）が前と同じ」を確かめる（`IsCurrent` は比べない。4.4。`IsCurrent` が変わることは DZ-15 で確かめる）。列には「記録の確定 → 付ける」と「診察終了した受付で付けた病名を、同じ患者の別の開いた受付で変える」を必ず1回ずつ入れる。落ちたら種と操作の列（種類と順だけ）を出す | 1・3・5・6 |
| DZ-26 | ログ | 付ける・変える・一覧・409 の後、アプリのログと監査の補足に架空の病名・訂正の理由の文字が現れない | 6 |

わざと壊す確かめ（design-and-verification.md 3.5。実装のPRに壊した箇所と落ちた試験を書く）：6.1 の照合を外す、`UNIQUE (tenant_id, supersedes_version_id)` を外す、6.3 の手順5 の今の版の確かめを外す、6.2 の手順3 の `examination_finished` の拒否を外す、4.3 の「病名ごとに最新の1つ」を外す、6.4 の版の履歴の口の照合（病名の患者と受付の患者）を外す、の6つ。

### 11.2 実装の後に動かして確かめること（PR の「確かめたこと」）

- 架空のマスタを種まきしたアプリで、CASE-01 の P1 に、受付1で2型糖尿病（主病）と本態性高血圧症（疑い）を付け、受付2で疑いを外す代わりに転帰 `discontinued` を付けて本態性高血圧症を付け直し、受付3で訂正する流れを curl で通し、各受付の `ListAsync`（試験用の口か BL-4b の下見の前の読み）と DB の行を見る。
- curl で、別の患者の受付から変える、医師以外で付ける、転帰日 < 開始日、未来の日付、理由のない訂正、同時の変更を送り、応答と DB の行を見る。ログに病名が出ていないことを見る。
- 空の DB と、架空の処方の入った DB の両方に移行を当てる（`master_release.kind` の CHECK の張り直しが既存の行で落ちないこと）。

## 12. 作り直しなしに足せること・未決事項

| 後のもの | 受け方 |
| --- | --- |
| 代行入力（REQ-307） | `orders.disease_draft`（入力者 `entered_by`・指示した医師 `instructing_physician`・中身 `content_id`・確定した版 `finalized_version_id`。下書きの性格）を足す。版に `entered_by` を足し、指示した医師が確定したときだけ版ができる。下書きは版の表に入らないので、4.3 の口・一覧の `current` は変わらない（「代行入力・未確定」は別の欄で出す）。下書きができたら、記録の確定で数えるか（`IEncounterOpenOrderDrafts` の種類 `disease`）をそのチケットで決める |
| 病名の取消（REQ-323 に当たる、別の患者に付けた病名） | 追記だけの表 `orders.disease_cancellation`（理由必須）を足し、`CurrentDiseaseVersions` と 4.3 に「取消がない」を足す。受付の取消（6.5）を止めている病名を外す道になる。BL-4b の後なら BL-5 の「送った後に変わった」で知らせる |
| BL-4b | `submission_disease_item`（BL-4 メモ 4.3）に 4.3 の値を写す。`disease_claim_code` は `DiseaseName` の `ClaimCode`、`disease_name` は未コード化のときだけ |
| 時系列（`IPatientTimelineSource`） | 病名の付けた・転帰・訂正を時系列に足す |
| 書き出し（#274） | 病名・中身・修飾語・版を書き出し、マスタは出典と版の文字で書く（処方メモ 12節の P-5 と同じ形）。#554 で決めた：`tenant-export.md` 16節（取り込みの確かめと、会計連携の取り込みが使う口 `IPortableDiseaseCheck`） |
| FHIR（ADR-0003） | 境界で Condition に変換する（今の版を `clinicalStatus`、`suspected` を `verificationStatus` に） |
| 本物のマスタ（MEDIS 標準病名マスタなど。OQ-09） | 同じ表に別の出典・版として読み込む。架空のコードの病名を指す版はそのまま残る |

未決事項：

| 番号 | 事項 | 今の扱い |
| --- | --- | --- |
| 1 | 受付の外で病名を整理する（月末の転帰の付け直しなど） | 今は受付で確定するだけ（3.4）。要ると分かったら、受付なしの版を許して「次の受付の送信に含める」か「送らずに知らせる」かを決める（`encounter_id` を NULL 可にする移行と、4.3 の口の意味の変更になるので、そのときも設計メモが要る） |
| 2 | 受付の状態の手での戻し（visit-flow.md 10.1）の後に増えた版 | 4.4 の不変条件が崩れる。戻しのチケットで、BL-5 の「送った後に変わった」と一緒に扱う |
| 3 | `IsCurrent = false` の版を送るか | **BL-4b（#467）で決めた：送る**。その受付で確定した版（`ListAsync` が返す版）を、`IsCurrent` に関わらず送る（送る内容がその受付の記録と合う）。送った値は `submission_disease_item` に写し、送り直しは写しをそのまま送る（病名を読み直さない）ので、後の受付で転帰・訂正しても送り直しの中身は変わらない。後の受付の変更は、その受付の中途データで送る（billing-link-m3.md 12.8。前の受付の「送った後に変わった」の印にしない）。以下は決める前の検討：この受付で確定した時点の版を送る（送る内容がその受付の記録と合う）か、送らずに知らせるか。決めるときの条件：`IsCurrent` は読んだ時点の値で、診察終了の後も別の受付の操作で変わる（4.4）。`IsCurrent` で送る・送らないを決めると、送信が失敗した後の送り直しで送る中身が1回目と変わりうる（4.4 の「送った後に送る内容が変わらない」が成り立たない）。そうするなら、1回目に決めた中身を送信の記録に写して送り直しはそれを使うなど、送り直しで中身が変わらない形を BL-4b で決める |
| 4 | ADR-0036 の決定1 の書き足し（病名を Orders に置く） | 設計担当の確かめ（このPRのレビュー）で、ADR の書き足しが要るか、この設計メモで足りるかを決めてもらう |
| 5 | 病名の読みの権限 | 今の `order.confirm.view` は医師だけ。看護師・医事職員が病名を見る場面（受付一覧、BL-4b の下見は `billing.operate.view` で BillingLink が返す）に合わせて、処方メモ 13節の15 と一緒に見直す |
| 6 | 修飾語の数の上限（20）・未コード化の符号（`0000999`）・転帰の値の対応 | 【要確認】。M4 の ORCA の部品で確かめる。値の型と CHECK の1か所ずつを直す |
| 7 | 病名・開始日の訂正を送ったとき、レセコンに前の病名が残る | レセコンは病名を符号と開始日で見分けると考えられる【要確認】ので、訂正の版を送っても前の病名が消えない。**BL-4b（#467）では、下見の病名の各行に版の変わり方（`changeKind`。`corrected` が訂正）と版の番号を返すところまでにした**。画面で「前に送った病名の訂正。レセコンで前の病名を確かめて直す」を示す文言と出し方は画面設計担当が `billing-link-m3-ui.md` に足す（画面のチケットで）。「前に送ったか」を台帳から引いて絞る形は、画面の要否が決まってから足す |

## 13. 他の設計メモから変えるところ

| 箇所 | 変えること |
| --- | --- |
| `prescriptions.md` 3.1 の最後・4.1・13節の1 | 病名は Orders に置く（この設計メモ 3.1）。Orders の責任に病名を足す |
| `prescriptions.md` 5.2 | `master_release.kind` に `disease`（5.2） |
| `billing-medical-data.md` 11節の1 | この設計メモで満たす（2節の表） |

この PR では、上の3か所に「`docs/specs/diseases.md` を見よ」の1行を足すことはせず、実装の PR で直す（設計のレビューで形が変わりうるため）。

## 14. 画面と操作の流れ

画面は `docs/specs/diseases-ui.md`（#544）。以下は #466 のときの記述。画面設計担当（`ux-designer`）が、診察画面の病名の欄（付ける・転帰・訂正の操作、未コード化の病名・転帰済み・置き換え済みの見せ方、重複の知らせ）を、試作を先に作って決める（design-and-verification.md 2.1）。約束に当たる次の点だけをここで決めておく：

- 確定の操作は1つの病名ごと。押す前に、送る内容（表示名・開始日・疑い・主病・転帰）を確認として示す（REQ-401 の5 を、下書きなしで満たすため。3.3）。
- 本文の `patientId`・`encounterId` は開いている受付から入れ、応答の先頭の `encounterId`・`patientId` を開いている受付と照らす（6.1・6.4）。
- 「マスタにない病名」は確定の前と一覧で、コード化した病名と見分けられるように出す（REQ-401 の1）。
