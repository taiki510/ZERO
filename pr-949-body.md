## 関連チケット

Refs #949

## 変更内容

**実装前の受入テスト**です。#949（検査結果への対応の7表を、医療機関ごとの書き出し・取り込みに入れる。リスクA）の受入条件を、実装より先に試験にしました。`src/` は変えていません。単独では取り込まず、実装のPRをこのブランチの上に作ります。

- `tests/Zero.Api.Tests/TenantExport/Issue949FollowUpExportTests.cs`：試験の本体（`Status=Pending`。試験の関数11、乱数の種3つを数えて13件）
- `tests/Zero.Api.Tests/TenantExport/Issue949FollowUpExportTestBase.cs`：場面づくり（7表のどれにも行があり、対応の5つの状態がそろう場面を API で作る）と、細工の共通の照らし
- `tests/Zero.Api.Tests/TenantExport/Issue345FormatVersionTests.cs`：書き出しを版25の形に戻す `MakeVersion25` を足し、`MakeVersion24` から先に呼ぶ。今の main（版25）に当てても中身は変わりません。期待値は変えていません

## 受入条件とテストの対応

クラス名は省きます（どれも `Issue949FollowUpExportTests`）。

### 重要な受入条件と試験の対応

| 重要な受入条件 | 確かめる試験 |
| --- | --- |
| 患者の識別：指示・記録・取り下げ・3つの確かめの患者が、指示・結び付けの患者と同じでなければ拒む。別の報告・別の結び付け・別の指示への付け替えも拒む | `FollowUps_Import_RefusesInstructionsRecordsAndAcksThatPointToAnotherPatientReportLinkOrInstruction`（24の細工） |
| 患者の識別：取り込み先でも、別の患者を指定した操作が 409（API）・外部キー（DB）で拒まれる | `FollowUps_RoundTrip_ListsNoticesCountsAndDetailsLookTheSameAndTheApiKeepsRefusingInTheTarget`、`FollowUps_Database_AfterImportTheAppendOnlyAndStateTriggersStillRefuseInTheTarget` |
| 状態の移り変わり：生きている完了が2つ、取り下げと完了の両立、誤記の印の誤記・重なり、取消の後の印の食い違い、取り消した結び付けへの確かめ、取り下げの重なりを拒む | `FollowUps_Import_RefusesRowsThatBreakTheStateTransitionsOfAnInstruction`（8つの細工） |
| 状態の移り変わり：取り込み先で、対応済み・取り下げ済み・中止の指示に記録を足せない。開いた指示には続けて記録できる | 上の `…TheApiKeepsRefusingInTheTarget`、`…StateTriggersStillRefuseInTheTarget` |
| 状態の移り変わり：API が受けた正しい操作の並びを、取り込みが拒まない | `FollowUps_RoundTrip_TwoOpenInstructionsOfTheSameKindReachedByRetractingACompletionAreImported`、`FollowUps_RoundTrip_AnyOperationOrderAcceptedByTheApiIsImportedWithTheSamePatientsAndStates`（種 9491・9492・9493） |
| 追記だけの表の守り：取り込んだ後も、6つの追記だけの表の UPDATE・DELETE・TRUNCATE が所有者の接続でもトリガーで拒まれ、7表のトリガーが有効なまま | `FollowUps_Database_AfterImportTheAppendOnlyAndStateTriggersStillRefuseInTheTarget` |
| 失敗：権限がない（その時点で職種を持たない職員が書いた行） | `FollowUps_Import_RefusesRowsWrittenByStaffWithoutTheRoleAtThatTimeIncludingACorrectionAckByAClerk`（20の細工） |
| 失敗：入力が不正 | `FollowUps_Import_RefusesValuesTheApiWouldRefuseInKindsInstructionsRecordsAndReasons`（33の細工） |
| 失敗：別の医療機関 | `FollowUps_Export_ContainsNoRowOfAnotherTenantAndImportNeitherTouchesNorAcceptsIdsOfAnotherTenant` |
| 失敗：途中で止まった | 上の細工の試験の全部で、拒んだ後に7表・結び付け・確認・患者が0行で、医療機関が使える状態にならないことを見ます |
| 失敗：二重に送った | 該当なし（取り込みの2回目を拒むことは、書き出し全体の既存の試験が見ています。行の重なりは上の「状態の移り変わり」の `s4`・`s8` と、種類の符号の `k8`） |

### チケットの受入条件

| 受入条件 | 試験 |
| --- | --- |
| 1. 7表を書き出しの範囲に入れる | `FollowUps_RoundTrip_AllSevenTablesSurviveExportAndImportWithEveryColumn`（目録、全部の列、件数、`TenantExportTableCatalog`、書き出し直しのバイト一致） |
| 2. 往復で欠けず、取り込みでも API と同じ確かめが働く | 上の表の全部 |
| 3. 形の版を上げ、前の版の取り込みが壊れない | `FollowUps_Import_AVersion25ExportIsReadWithNoFollowUpsAndAVersion25ExportCarryingTheNewFilesIsRefused`（版25は7表0件で入り、ほかの検査の行は元と同じ。版25を名乗って7ファイルを持つものは拒む）。版24以前は、既存の試験が `MakeVersion25` を通って確かめ続けます |
| 4. 設計メモ・危険事象の一覧の記述を直す | 試験はありません。実装のPRで直し、レビューで見ます（下の「実装のPRで直すもの」） |

## 設計

設計メモ：`docs/specs/lab-result-followups.md` 5節・6節・12節、`docs/specs/tenant-export.md` 20節。

### 設計メモの直しが要る点

1. **12節の「入れる順」のままでは、正しい書き出しが戻せません。** 「電話の指示1 → 完了 → 電話の指示2 → 指示1の完了に誤記の印」は API が受け付け、同じ種類の開いた指示が2つになります。12節のように指示ごとに入れ終えてから次へ進むと、指示1が開いた状態で指示2を足すことになり、`lab_followup_guard`（同じ種類の開いた指示がある。`ZR007`）が拒みます。復元の道で医療機関の全部が戻せなくなるので、試験にしました。通る順の例：指示ごとに［指示 → 試み → 閉じる行（完了の1つか取り下げ）］まで先に入れ、閉じる行のない指示を同じ種類の最後にし、その後で誤記の印と残りの完了を入れる。API の側で拒む設計に変えるときは、試験も直します。
2. **訂正の確かめ（`lab_followup_correction_ack`）の職種が食い違っています。** 12節は `lab_result.respond` とだけ書いていますが、6.6 は値を読めない医事職員に「訂正後の値を見た」と記録させません。12節のままだと取り込みがこの守りを迂回するので、医事職員の行は拒む試験にしました（細工 `r9`）。
3. **版25の書き出しは、対応の記録を黙って落としています**（`KnownGap`）。取り込みのときに知らせを出すかは設計メモにありません。試験にはしていません。栄養指導の依頼と同じ形の知らせを出すことを勧めます。

### 設計メモに名前がなく、仮に決めたもの

- 規則の符号：定数にまとめました（`Issue949FollowUpExportTestBase` の先頭）。12節が「実装のPRで決める」としているので、実装者は名前だけを合わせてください。
- 2行の組で決まる規則（生きている完了が2つ、取り下げと完了の両立、重なり）は、どちらの行に出すかが決まっていないので、行番号を照らしません。

### 実装のPRで直すもの

今変えると、`Pending` でない試験が落ちるか、書いたことが事実でなくなるため、このPRでは直していません。

- `TenantExportTableCatalog` の7表を `KnownGap` から書き出しの対象へ。`OrdersExportCatalog` の `Keys`・`SortKeys` に7ファイル
- 今の版が25であることを照らす既存の試験：`Issue434ExportTests`、`Issue556LegacyOtherWithoutNoteTests`、`Issue534LabReviewExportTests`、`Issue531PreinterviewExportTests`、`Issue345FormatVersionTests`、`TenantExportRoundTripTests`、`Issue538NutritionRecordExportTests`
- 設計メモ12節、`docs/specs/tenant-export.md`、`docs/operations/information-assets.md` の「まだ書き出さない」
- **危険事象の一覧の HZ-574 の行を合わせる要あり**（`analyst`）。試験が名乗る HZ-302・HZ-308・HZ-310・HZ-570・HZ-571・HZ-572・HZ-573 の行にも、試験の名前を足すかを見てください

### 見比べたこと（画面に触るとき）

対象外

## 確かめたこと

@@CHECKED@@

## 確かめていないこと

@@UNCHECKED@@

## 区分

- リスク：A
- 影響するモジュール：Orders、書き出し・取り込み（試験だけ）
- DBスキーマの移行：なし
- 依存部品の追加：なし
- 関門のファイルの変更：なし

## 確認したこと

- [ ] `scripts/verify.sh` が通った
- [x] 架空データだけを使っている。秘密情報を含まない
- [x] 必要な記録（ADR、決定記録、要求）を更新した（このPRでは該当なし。実装のPRで直すものは上に書いた）

## レビューで特に見てほしい点

- 実装前の確かめは臨床安全が合うと思います（患者の識別と、対応の状態の移り変わりが中心）。
- 設計メモの直しが要る点の1と2。

🤖 Generated with [Claude Code](https://claude.com/claude-code)
