## 関連チケット

Refs #550

## 変更内容

療養計画書・紹介状などの文書を、**刷って渡し、渡したことを記録できる**ようにした（#550 の C。`docs/specs/documents.md` 17節）。API・DB・書き出しまでで、画面（E）と記録の版の印刷（D）は入っていない。

- **印刷** `POST /api/documents/{id}/prints`：渡すための印刷（`handout`）と写し（`copy`。医師だけ・目的が要る）。中身はサーバーがページごとの行に組み立てて返す
- **交付** `POST /api/documents/{id}/handovers`：刷った記録・今日の受付・渡し方を照らして記録する
- **渡せる状態の判定**を1つの関数（`DocumentState.Blocks`）にし、当たった条件を全部返す。一覧の `handoutBlock`、文書の `paper`、印刷とその送り直し、交付、「対応が要る」が、同じ関数を使う。結び付け直した検査結果を医師が確認するまで渡せない条件（6.8 の表の7）を足した
- **件数** `GET /api/patients/{id}/document-counts` と一覧の `counts`、文書ごとの `needsAttention`、療養計画書の**見直しの時期** `carePlanReview`
- **渡し方** `/api/document-handover-methods` と、設定 `documents.care_plan.review_highlight_after_months`
- 結び付けの取消の知らせに、紙が外に出たか（刷った・渡した・写し）を足した
- 測定の一覧の血圧を上と下の組だけにし（K5）、候補が件数で切れても続きへ進めるようにした（K6）
- 表5つ（`document_print`・`document_handover`・`handover_method`・`setting`・`setting_change`）と、書き出しの形の版35
- 紙の字の幅の部品を Kernel に置き、処方箋と共用する（処方箋の数え方は変えていない）

## ⚠ このPRのままでは CI が通らない（ほかの担当の作業が2つ要る）

1. **関門のファイル**（基盤担当）：`tests/Zero.Api.Tests/TenantIsolation/DatabasePrivilegeRules.cs` に次の3行が要る。印刷と交付は書き換えられない記録で保存期間があり、設定の変更の記録は追記だけのため。`handover_method`・`setting` は UPDATE のある表なので載せない

   ```csharp
   ["documents.document_print"] = ["finalized", "retention"],
   ["documents.document_handover"] = ["finalized", "retention"],
   ["documents.setting_change"] = ["finalized"],
   ```

2. **受入テストの場面の直し**（テスト担当）：受入テスト9件が、実装ではなく**場面の作り方**で落ちる。中身の変更になるので、私は直していない。直しの案（差分）と理由は、このPRのコメントに書いた。手元で案のとおり直して流すと、文書の受入テストは全部通った（手元の直しは元に戻してある）

   | 落ちる試験 | 理由 |
   | --- | --- |
   | `Issue550RelinkedPrintTests.J8_…`、`Issue550PrintOrderTests.DOC29_K2_…`（種 55010・550100・5501000） | 補助 `LinkAgainAsync` が、同じ採取日の別の報告の取消を知らせずに結び付けるので、#1133 の決まりで 409 になる |
   | `Issue550PrintOrderTests.DOC29_K2_…`（種 5501） | 結び付けを取り消した文書で、知らせを確かめる操作を選ぶ。取り消した値には取り込めていない訂正の知らせが出ない（6.7）ので、確かめるものがない |
   | `Issue550PrintDatabaseTests.DOC26_HZ103_…` | 所有者の TRUNCATE が、同じ試験の開いたままの接続のロックを待ち、2分で時間切れになる |
   | `Issue550PrintExportTests.DOC27_HZ308_K1_K3_K7_…`・`DOC27_K5_…` | 断られた取り込み先を使い回す。1回断ると無効の医療機関が残るので、**2つ目からの細工は「既にある」で断られ、名乗っている規則を確かめていない** |
   | `Issue550PrintExportTests.DOC27_HZ308_K1_K3_…` | 職種の変更の時刻が試験の固定の時計で入り、印刷より前になる。受付の診療日だけをずらした行も、受付の取り込みの規則に当たる |

## 受入条件とテストの対応

試験は `tests/Zero.Api.Tests/Documents/Issue550<名前>Tests.cs`。

| 受入条件（`documents.md` 13.1・22節） | 確かめたテスト・方法 |
| --- | --- |
| DOC-18 渡すための印刷、全ページの患者・版・日時、送り直し、値の日付 | Print の全部、PaperUnit |
| DOC-19 写し（医師だけ・目的・状態の段・別の患者の値の確かめ） | CopyPrint の全部、RelinkedPrint `J6`・`J7`、OutputRule `DOC21_HZ592_HZ596_…` |
| DOC-20・21・23 交付、交付の状態、二重送信 | Handover の全部 |
| 22.2 の J1〜J8 結び付け直した後の未確認 | RelinkedPrint。J8 は場面の直し待ちなので、同じ条件を OutputRule `DOC18_HZ585_…` でも確かめた |
| DOC-22 見直しの時期、月末 | CountsAndReview `DOC22_…`、PaperUnit `DOC22_HZ595_…`（10-31 → 2月の末日を含む） |
| DOC-36 件数・`needsAttention`・`handoutBlock` の一致 | CountsAndReview `DOC36_…`、Print `DOC18_DOC20_DOC36_…` |
| DOC-17・K8 取消の知らせ | NoticeAndCandidate `DOC17_K8_…`・`DOC16_DOC17_…` |
| DOC-06・K5 測定の一覧の血圧の組 | NoticeAndCandidate `DOC06_K5_…`、PrintDatabase `DOC06_K5_…` |
| DOC-35・K6 候補の続き | NoticeAndCandidate `DOC35_K6_…`、Implementation `K6_HZ598_…`（1日だけの切れ方） |
| DOC-12・22.4 10枚の上限 | PaperUnit `DOC12_…`（ちょうど10枚と1段超え）、Print `DOC18_a_finalized_document_that_became_longer_than_ten_pages_…` |
| DOC-26 医療機関の分離、DB の守り | PrintRoleAudit `DOC26_…`、PrintDatabase、`TenantIsolation/DocumentCases.cs`（口ごとに正しい形の本文にし、400 で止まらないようにした。#1187 のセキュリティ R2） |
| DOC-27・K3・K7 書き出しと取り込み | PrintExport、OutputRule `DOC27_…`（細工24通りを、**1つごとに新しい取り込み先で、当たった規則の符号まで**照らす） |
| DOC-29・K2 操作の順番 | PrintOrder（種 5501・55010・550100・5501000） |
| DOC-30〜34 記録・理由・職種ごとの項目・途中で止まる | PrintRoleAudit |
| DOC-24・25 代表症例 | Case |
| 失敗の場合（権限なし・不正な入力・別の患者・二重・途中で止まる） | DOC-32・DOC-19・DOC-31・DOC-23・DOC-34 の各試験 |

### 受入テストの変更

確かめたコミット：`faf9b5a3`（PR #1203 の先端。臨床安全が「足りる」としたもの）。そこから、受入テストのファイル（PrintBase と11のクラス）に加えた変更は次だけ。

- 11のクラスの `[Trait("Status", "Pending")]` を外した
- `Issue550PrintRoleAuditTests` の SQL の列の名前 `seq` を、監査の表の実際の列 `chain_seq` に合わせた（1行。名前の合わせ込みとして扱ったが、テスト担当に見てほしい）

ほかに、`Issue550RoleAuditTests` の口の一覧で、C の口を「後で」から「試験あり」へ移した。

## 設計

`docs/specs/documents.md`（5.6・6.7〜6.10・7.1・7.3・8.1・9・11・13・20.11・22節）のとおり。設計メモになくて実装で決めたことは、21節の「C で決めたこと」に書いた。画面には触っていない。

### 見比べたこと（画面に触るとき）

対象外

## 確かめたこと

- **文書の試験**：コミットしたままの状態で落ちるのは、上の表の9件だけ。場面の直しを手元で入れ、落ちたクラスを流し直すと、9件とも通った（直しを入れたままで文書の全部を1回に流した記録はない）
- **使う形**：開発用のアプリを空の DB から起動し、医師が療養計画書を書いて確定、医事職員が操作した。刷る前の交付は 409 `version-not-printed`、印刷で1枚の紙（氏名・生年月日・版・「出力 2026/12/26 07:02」・「1枚中1枚目」、血圧「138/82 mmHg（2026/12/26）」、体重「58.0 kg（日付なし）」）が返り、交付の後は未交付の件数が0になった。医事職員の写しは 403。操作の記録は `document.printed`・`document.handed_over` が1件ずつで、件数の閲覧は `patient_document_counts` に分かれた
- **わざと壊す確かめ**（18か所。どれも試験が落ちた）

  | 壊した所 | 落ちた試験（代表） |
  | --- | --- |
  | 今の版の確かめ | Print `DOC18_DOC20_DOC36_…（古い版）` |
  | 出所の変化の確かめ | Print `DOC18_DOC19_DOC20_HZ589_…` |
  | 訂正中の確かめ | Handover `DOC20_HZ591_…` |
  | 生年月日の確かめ | Print `DOC18_HZ590_a_corrected_birth_date_…` |
  | 氏名の確かめ | Handover `DOC20_HZ590_…` |
  | 確かめで受けた版の生年月日の照らし | Print `DOC18_DOC20_HZ590_the_registration_in_between_…` |
  | 結び付け直した後の未確認を、報告の状態で見る | RelinkedPrint `J4b_…` |
  | 同、差し込みのどれか1つに確認があれば通す | RelinkedPrint `J8_…`、OutputRule `DOC18_HZ585_…` |
  | 写しで未確認を見ない | RelinkedPrint `J6_…`・`J7_…` |
  | 写しで、訂正された値を値の版で見る | RelinkedPrint `J7_…（差し込んだ項目の訂正）` |
  | 写しの、別の患者の値の確かめ | CopyPrint `DOC19_HZ589_…` |
  | 取消の知らせで、写しと渡すための印刷を分ける所 | NoticeAndCandidate `DOC17_K8_…` |
  | 交付の受付の患者（API）／同（取り込み） | Handover `DOC20_HZ006_…`／OutputRule `DOC27_HZ308_…` |
  | `needsAttention` の null | CountsAndReview `DOC36_HZ589_while_…` |
  | 同、最初の1つの符号だけで決める | CountsAndReview `DOC36_HZ589_which_…（生年月日＋結び直しの未確認）` |
  | 書き込みの患者の照合／医師でない職員に写しを返す | PrintRoleAudit `DOC31_HZ583_…`／`DOC32_HZ600_…` |

- 移行：空の DB に当てた。既にある行は書き換えず、測定の一覧の差し込みの条件を緩めるだけなので、既存の行が違反することはない（コードから判断。下の「確かめていないこと」）

### 危険事象の一覧（`docs/requirements/hazards.md`）

| 設計メモの候補 | 足したか |
| --- | --- |
| 22.2：HZ-589（起こりうること・対策・確かめている試験・まだ確かめていないこと） | 足した |
| 22.2：HZ-585／HZ-596／HZ-528 の対策 | 足した／足した／足した |
| 22.3：K1 HZ-590／K2 HZ-585・589・591／K4 HZ-540 | 足した／足した／足した |
| 22.3：K3 | 一覧に足すものなし（設計のとおり） |
| 22.3：K5 HZ-586／K6 HZ-598／K7 HZ-592／K8 HZ-589 | 足した／足した／足した／足した |
| 14節の11（PR #1198 の R2）：記録の版の印刷の穴 | `documents.md` 14節の11 と HZ-528 の「まだ確かめていないこと」に足した |

情報資産の一覧（`docs/operations/information-assets.md`）に5つの表を足した。

## 確かめていないこと

- **#1199（PR #1216）の残り**：まだ main にない。次の3つは、取り込みの後に確かめる必要がある（#550 のコメントの受入条件）
  - 誰も確認しないうちの2回目の取消で、渡した版が、交付した印と日つきで前の医師の知らせに出る
  - 同じ順で、写しだけを刷った版も、目的と日つきで出る
  - J3 で、医師B だけでなく医師A にも同じ版が出る
- 移行を、文書の行が入った DB に当てること（上の理由で、試験を足していない）
- 登録の変化の文が入った写しの段の数（39段・38段）、氏名を27字で割ること、半角カナの幅、実際のプリンターでの見え方：計算だけで、撮って測っていない（画面の E。DOC-V15）
- 渡し方を使わないにする操作と交付が同時に来る場面（行のロックで守っているが、試験はない）
- 形の版34を名乗って C のファイルを持つ書き出しを拒むこと（全部の表に共通の仕組みで、C の表では流していない）
- 画面からの操作（E で作る）
- CI の結果（待っていない）

## 区分

- リスク：A
- 影響するモジュール：Documents、Orders（確認の有無の答え、取消の知らせの項目、字の幅の移動）、Records（`QuotedLabValueState.ReviewedOnLiveLink`）、Audit（操作3つと対象4つ）、Kernel（紙の字の幅、書き出しの形の版）
- DBスキーマの移行：あり（`20261226010000_DocumentPrints`）
- 依存部品の追加：なし
- 関門のファイルの変更：なし（上の3行が要る。基盤担当に頼みたい）

## 確認したこと

- [ ] `scripts/verify.sh` が通った（**通っていない**。上の「CI が通らない」の2つが理由。詳しくはコメント）
- [x] 架空データだけを使っている。秘密情報を含まない
- [x] 必要な記録（ADR、決定記録、要求）を更新した（設計メモの21節・14節、危険事象、情報資産、関係する仕様）

## レビューで特に見てほしい点

- **渡した後に訂正され、さらに取消された古い版の状態**を `cancelled-after-handover` にした（6.10 の表の2行に当たり、設計が順を決めていない）。「この文書は使わない」のほうが強いと考えた。写しの頭には、取消と、置き換えられたことの両方を書く
- **写しへの余分な項目**：写しに氏名を確かめた印を付けると 400 にした（黙って捨てない）
- **ほかの所から写した値の見えない文字**は、紙では空白にするか落とす。印刷を止めない代わりに、元の文字と違う見え方になることがある
- **欄の名前が2段以上の欄**は、名前の途中でページを分けない。ページの下に空きができ、枚数が増えることがある（確定の上限も同じ数え方）
- `Issue550NoticeAndCandidateTests.DOC06_K5_…` は、400 の応答に「138」が出ないことを部分一致で見る。応答には出所の ID が入るので、**ID にたまたま 138 が含まれる日に落ちうる**（1回の実行で数%の見込み。テスト担当に直してほしい）

🤖 Generated with [Claude Code](https://claude.com/claude-code)
