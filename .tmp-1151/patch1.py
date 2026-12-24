from pathlib import Path

P = Path("docs/specs/documents.md")
t = P.read_text(encoding="utf-8")


def r(old, new):
    global t
    n = t.count(old)
    if n != 1:
        raise SystemExit(f"count={n}: {old[:80]}")
    t = t.replace(old, new)


r("- 版：v0.1（2026-12-24）\n", "- 版：v0.2（2026-12-24。PR #1151 の臨床安全・コード・セキュリティのレビューの直し。変えた所は19節）\n")
r("- 代行入力の下書き（REQ-307 がまだない。記録・処方と同じく、作るときに足す。14節の1）。", "- 代行入力の下書き（REQ-307 のチケットで足す。14節の1）。")
r("| REQ-331 の12（出所の変化の印、結び付けの取消の知らせ） | 6.7 |", "| REQ-331 の12（出所の変化の印、結び付けの取消の知らせ） | 6.7。渡す直前の確かめは 6.8 |")
r("| REQ-332 の1〜7 | 5.6、6.9、6.10、9節 |", "| REQ-332 の1〜7 | 5.6、6.9、6.10、9節（7 の「文書の識別子」は、監査の対象を文書にして満たす） |")

r("""ただし次の2つは、値そのものが無効になったとは限らないので、**確かめの印**で通す（6.5 の手順6）：前回から写した文の写した元が訂正・取消された、差し込んだ検査結果の報告に取り込めていない訂正がある（`blockedCorrection`。確認メモ 6.10）。
""", """ただし次の2つは、値そのものが無効になったとは限らないので、**医師の確かめの印**で通す（6.5 の手順6、5.7）：前回から写した文の写した元が訂正・取消された、差し込んだ検査結果の報告に取り込めていない訂正がある（`blockedCorrection`。確認メモ 6.10）。この2つを「知らせ」と呼ぶ。
""")

r("""## 4. モジュールと責任
""", """### 3.5 確定した後に出所が変わった文書を渡すとき

| 案 | 採否 |
| --- | --- |
| A. 出所が訂正・取消・結び付けの取消なら、渡すための印刷と交付を 409 で止め、医師の訂正か取消に回す。知らせ（3.1）は、医師が確かめた印があれば通す | **採る**。確定で通さない値を、渡す直前に通す理由がない。窓口の職員は値の良し悪しを判断できない |
| B. 結び付けの取消だけを止め、訂正・取消は窓口の確かめで通す | 採らない。予診・病名の取消にも、別の患者の値だった場合がある |
| C. 印を出すだけで止めない | 採らない。別の患者の値だと分かっている紙が渡る |

代償：病名の転帰・主病の更新（誤りの直しではない）でも `superseded` になり、確定した紹介状を後から刷り直すには訂正の版が要る。前に渡した中身の控えが要るだけなら、医師が写し（`copy`）を刷る。【推測】

### 3.6 訂正の下書きのやり直し

記録（ADR-0037 の決定2）と同じく、破棄を追記だけの別の表に置き、次の試みが前の試みの**破棄の行**を外部キーで指す。処方のように下書きの行に破棄の列を持って部分の一意の索引で守る案は、破棄の理由と職員が UPDATE のある表に残るので採らない。

## 4. モジュールと責任
""")

r("| Records | 予診の値の公開の読み `IQuotablePreinterviewValues` を足す。記録の版の印刷（7.4） |",
  "| Records | 予診の値の公開の読み `IQuotablePreinterviewValues` と、測定の項目の公開の読み `IMeasurementItemCatalog` を足す。記録の版の印刷（7.4） |")
r("| Orders | `QuotableLabValue` に検査会社の参照 `SourceId`（`LabSourceRef`）を足す。",
  "| Orders | `QuotableLabValue` に検査会社の参照 `SourceId`（`LabSourceRef`）を、値の状態に取り込めていない訂正の ID を足す。")
r("| 宿主 | モジュールの登録、", "| Kernel | 字の幅の数え方と、行をページに詰めて頭と足を付ける部品（3.3。文書と記録の版の印刷の両方が使う。業務の型を持たない） |\n| 宿主 | モジュールの登録、")
r("測定値の ID・予診の版の ID・項目の ID・標準の種類・値の文字・単位・測った日時・記録した職員・受付。規則は書き写さず、同じ読みを通す |",
  "測定値の ID・予診の版の ID・項目の ID・名前・標準の種類・値の文字・単位・測った日時・記録した職員・受付。一覧は、上限で切ったか（`Truncated`）を返す。規則は書き写さず、同じ読みを通す |\n| `IMeasurementItemCatalog` | Records → Records | その医療機関の測定の項目（ID・名前・標準の種類・単位・桁・使っているか）。様式の欄の対応を照らす（6.1）。患者の情報を持たない |")
r("| 一覧と状態。`SourceId` だけ足す |", "| 一覧（`Truncated` は既にある）と状態。`SourceId` と、取り込めていない訂正のうち最も新しいものの ID（`BlockedRejectionId`。確かめた後に届いた別の訂正を見分けるため）を足す |")
r("""文にした写し（病名と転帰・日付、処方の行ごとの薬・量・用法・日数）は Orders が作る。量の書き方の規則を Documents に写さない |""",
  """一覧は `Truncated` を返す。文にした写しは Orders が作る（下の「病名・処方の文」）。量の書き方の規則を Documents に写さない |""")
r("| 結び付けの ID の集まりから、その値を差し込んでいる文書（文書の ID・種類・確定した医師・確定したか・交付したか）。値は返さない |",
  "| 結び付けの ID の集まりから、その値を差し込んでいる**文書の版**と書きかけの下書き（6.7）。値は返さない |")
r("""- `AllowedReferences` に `Zero.Modules.Documents` を足す（Kernel・Audit・Tenancy・Access・Patients・Reception・Records・Orders）。循環はできない。
""", """- `AllowedReferences` に `Zero.Modules.Documents` を足す（Kernel・Audit・Tenancy・Access・Patients・Reception・Records・Orders）。循環はできない。

**病名・処方の文**（`IQuotableOrders` が作る。落とすと紹介先が誤って読むので、必ず入れるものを決める）：

| 種類 | 必ず入れるもの |
| --- | --- |
| 病名 | 表示名（修飾語つき）、**疑いなら「の疑い」**、開始日、転帰があれば転帰と転帰日 |
| 処方（1つの処方） | 処方の日（受付の診療日）、行ごとに 薬の名前、**量の名前（1日分量・1回分量・投与総量）と基準（製剤量・成分量）をつけた量**、1回量と用法、日数か回数、行の補足 |

- 処方の行は、処方箋の量の書き方（処方箋メモ 6.1・6.2）と同じ1つの関数を通す（`PrescriptionSlipComposer` の行の組み立てを Orders の中で共有する）。
- 処方箋なら刷るのを止める行（1回量が求まらない、投与総量がないなど）も、文から**落とさない**。医師が入れた形の量を、その名前と基準をつけて出し、求まらない量は「1回量：計算できない」「投与総量：記載なし」と出す。値は作らない。
- 文の材料は、確定した版の行と、その版が指すマスタの版だけにする（後から変えられる値を材料にしない）。文の作り方の版 `text_schema` を返す（5.4）。
""")

r("| `document_draft`・`draft_field`・`draft_choice`・`draft_source` | 保存期間あり | SELECT、INSERT、UPDATE（中身の列。トリガーで守る） |",
  "| `document_draft`・`draft_field`・`draft_choice`・`draft_source` | 保存期間あり | SELECT、INSERT、UPDATE（中身の列と確定の印。トリガーで守る） |")
r("| `draft_discard`・`document_cancellation` | 確定版・保存期間あり | SELECT、INSERT |",
  "| `draft_discard`・`document_cancellation`・`document_notice_ack` | 確定版・保存期間あり | SELECT、INSERT |")

r("- 目標値・範囲・計算式・既定の答え・既定の選択の列を持たない。\n",
  "- 目標値・範囲・計算式・既定の答え・既定の選択の列を持たない。\n- 数の上限（API で止める。取り込みでは見ない）：1つの欄の選択肢は30、`lab` の欄の対応は20。\n")

a = t.index("`document_draft`：`document_id`、`version_number`")
b = t.index("`draft_field`：様式の版の欄ごとに1行を")
t = t[:a] + """`document_draft`：主キー `(tenant_id, document_id, version_number, attempt_number)`。ほかに `previous_attempt_number`、`patient_id`（`document` への複合の外部キー）、`template_version_id`、`author`、`base_version_id`・`base_version_number`（訂正の元。版1は NULL）、`correction_reason`、`correction_request_id`（訂正の開始の要求。版1は NULL）、`revision`、`entry_date`、`plan_round_kind`（`initial`・`continuation`）・`plan_round_number`、`created_at`、`last_saved_at`、`finalized_version_id`。

- **生きている下書き（確定も破棄もしていない下書き）は文書に1つ**（3.6。部分の一意の索引は使わない）。次の組で守る。
  - 試み2以降は、`(tenant_id, document_id, version_number, previous_attempt_number)` で前の試みの `draft_discard` の行を指す。`CHECK ((attempt_number = 1) = (previous_attempt_number IS NULL))`、`CHECK (previous_attempt_number IS NULL OR previous_attempt_number = attempt_number - 1)`。破棄していない下書きの次の試みは作れない。
  - 訂正の下書きは、`(tenant_id, base_version_id, document_id, base_version_number)` で一つ前の版を指す。`CHECK ((version_number = 1) = (base_version_id IS NULL))`、`CHECK ((base_version_id IS NULL) = (base_version_number IS NULL))`、`CHECK (base_version_number IS NULL OR base_version_number = version_number - 1)`。前の版が確定していなければ次の版の下書きを作れない。
  - 同時に始めた訂正は、同じ試みの番号になるので主キーで片方が落ちる（409）。
- 版1の下書きを破棄した文書は作り直さない（`CHECK (version_number > 1 OR attempt_number = 1)`）。要るなら新しい文書を作る（記録と同じ）。訂正の下書きは、破棄した後に何度でも始め直せる。
- 訂正の理由は確定までに要る（`document_version` の CHECK でも守る）。
- 回：`initial` なら番号は NULL、`continuation` なら2以上。NULL を明示した CHECK にする。

""" + t[b:]

r("列：`field_no`、`kind`（様式の欄への複合の外部キー `(template_version_id, field_no, kind)`）、`text`（文。1000字まで）、`value_text`、`value2_text`（血圧の下）、`checked`、`copied_from_version_id`・`copied_from_field_no`。",
  "列：下書きのキー、`patient_id`、`field_no`、`kind`（様式の欄への複合の外部キー `(template_version_id, field_no, kind)`）、`text`（文。1000字まで）、`value_text`、`value2_text`（血圧の下）、`value_date`（医師が入れた値の日付）、`checked`、`copied_from_version_id`・`copied_from_field_no`。")
r("""文・値・印は、その種類の列だけに入る。

`draft_choice`：選択肢ごとに1行。`selected`。`single_choice` で選んだものは1つまで（種類を行に持ち、部分の一意の索引）。
""", """文・値・印は、その種類の列だけに入る。`value_date` を持てるのは、値のある値の欄だけ（血圧は組で1つ）。
- **値の日付**（REQ-331 の2の (d)）：差し込みのままの値の日付は出所の日付で、`value_date` は NULL。手で入れた値と手で直した値の日付は `value_date` だけで、出所の日付を引き継がない。医師が入れなければ NULL で、画面にも紙にも「日付なし」と出す（6.8）。
- 写した元の外部キーは `(tenant_id, copied_from_version_id, copied_from_field_no, patient_id)` → `version_field`。**別の患者の版から写した行を DB が作らせない。** 写しは文書をまたぎ、互いに写し合えるので、照らしはコミットまで遅らせる（`DEFERRABLE INITIALLY DEFERRED`。11節）。

`draft_choice`：選択肢ごとに1行。`selected`。`single_choice` で選んだものは1つまで（種類を行に持ち、部分の一意の索引）。

保存の順：部分の一意の索引は行ごとにすぐ照らされるので、選択は「外す → 選ぶ」、差し込み（5.4）は「外す → 入れる」の順に書く。
""")

r("| 項目の名前、値（血圧は2つ）、単位、測った日時、記録した職員 |", "| 項目の名前、値（血圧は2つ）、単位、測った日時、記録した職員 |")
r("| 検査会社の ID・名前、項目の符号・名前、値（届いた文字のまま）、単位、採取日 |", "| 検査会社の ID、項目の符号・名前、値（届いた文字のまま）、単位、採取日 |")
r("| 版の番号、確定した日時、文（Orders が作る。病名1つ・処方1つで1行） |", "| 版の番号、確定した日時、文（Orders が作る。4節。病名1つ・処方1つで1行）、文の作り方の版 `text_schema` |")
r("- 値の欄の外していない行は欄に1つ（部分の一意の索引）。一覧の欄は50まで、同じ出所は1つ。\n",
  "- 検査会社の名前は写しに持たない。管理者が後から変えられ、前の名前がどこにも残らないため。画面には読むときに引いて出し、紙には刷らない（引用メモと同じ）。\n- 値の欄の外していない行は欄に1つ（部分の一意の索引）。一覧の欄は50まで、同じ出所は1つ。1つの下書きの行は、外したものを含めて300まで（超えたら 409 `too-many-sources`。破棄して作り直す。取り込みでは見ない）。\n- `patient_id` を持ち、下書き・版への複合の外部キーに入れる。\n")
r("違えば「手で直した」、行がなければ「手で入れた」。手で直した値には、出所の値を必ず並べて返す。",
  "違えば「手で直した」、行がなければ「手で入れた」。手で直した値には、出所の値と日付を必ず並べて、医師に返す（医師でない職員には返さない。8.1）。")

r("""`document_version`：`id`、`document_id`・`patient_id`、`version_number`、`template_version_id`、`draft_attempt_number`、`finalized_by`、`finalized_at`、`correction_reason`、`entry_date`・回、`patient_demographics_version`、`facility_profile_version_id`、`physician_name`（確定の時点の表示名の写し）、`content_sha256`。
""", """`document_version`：`id`、`document_id`・`patient_id`、`version_number`、`template_version_id`、`draft_attempt_number`、`finalized_by`、`finalized_at`、`finalized_from_revision`、`finalize_request_id`、`correction_reason`、`entry_date`・回、`patient_demographics_version`、`facility_profile_version_id`、`physician_name`（確定の時点の表示名の写し）、`content_schema`、`content_sha256`。`UNIQUE (tenant_id, document_id, version_number)`。
""")
r("- `content_sha256` は、版の中身を1つの決まった順で直列化した UTF-8 の SHA-256（REQ-320 の4）。\n",
  "- `content_sha256` は、版の中身を1つの決まった順で直列化した UTF-8 の SHA-256（REQ-320 の4）。直列化の形の版を `content_schema` に持ち、欄の種類を足して形が変わっても、前の版は前の形で照らせるようにする。\n")
r("`document_cancellation`：文書に1行。`cancelled_version_number`（今の版）、`reason`（1〜200字）、`request_id`。`draft_discard`：試みに1行。`reason`、`request_id`。",
  "`document_cancellation`：文書に1行。`cancelled_version_id`・`cancelled_version_number`（今の版）、`reason`（1〜200字）、`cancelled_by`・`cancelled_at`、`request_id`。`draft_discard`：試みに1行（主キーは下書きと同じ4列で、下書きを指す）。`reason`、`discarded_by`・`discarded_at`、`request_id`。")
r("確定・破棄した下書きの中身の変更、取消した文書への版・下書きの追加、確定していない文書の取消を拒む。",
  "確定・破棄した下書きの中身の変更、確定した下書きの破棄、確定の印の書き換え、取消した文書への版・下書きの追加、確定していない文書の取消、生きている下書きのある文書の取消を拒む。")

r("""設定：`documents.care_plan.review_highlight_after_months`（区分は診療ルール。1〜24の整数。既定は値なし＝使わない）。
""", """設定：`documents.care_plan.review_highlight_after_months`（区分は診療ルール。1〜24の整数。既定は値なし＝使わない）。

### 5.7 知らせを医師が確かめた記録

`document_notice_ack`（追記だけ）：`id`、`version_id`・`document_id`・`patient_id`（版への複合の外部キー）、`field_no`、`kind`、`observed_id`、`acknowledged_by`・`acknowledged_at`、`request_id`。知らせ1つに1行で、`(tenant_id, version_id, field_no, kind, observed_id)` を一意にする。

| `kind` | 何が起きたか | `observed_id` |
| --- | --- | --- |
| `copied_superseded` | 写した元の文書が訂正された | 確かめた時点の、その文書の今の版 |
| `copied_cancelled` | 写した元の文書が取消された | 取消された版 |
| `lab_blocked_correction` | 差し込んだ検査結果の報告に、取り込めていない訂正がある | 最も新しい、取り込めなかった訂正の ID |

確かめた後に別の訂正が起きると `observed_id` が変わるので、確かめていない知らせに戻る。確定のとき（6.5 の手順7）と、確定の後（6.7）に書く。
""")

r("""書き込みは1つの作業の単位のトランザクション。""", """書き込みは1つの作業の単位のトランザクション。3節・5節で「生きている文書」は、生きている下書きがあるか、取消していない確定した版がある文書をいう。

**患者・受付の照合**：文書を指すすべての口（読みも書き込みも）は、`patientId`（画面が開いている患者）と `encounterId`（文書の受付。文書を開いた応答が返した値）を**必ず**受ける。書き込みは本文、読みはクエリで受け、ないと 400。どちらかが文書の行と違えば 409 `document-context-mismatch` で、何も書かず、何も返さず、拒否の記録を残す。受けた値は照合にだけ使い、出所や写す元を探す患者は文書の行から取る。""")
r("""冪等キー：同じ職員の同じ `requestId` で、対象と中身が同じなら 200 で同じ結果、違えば 409 `request-id-reused`。状態の確かめより先に見る（取消・破棄の後の送り直しを拒まないため）。
""", """冪等キー：同じ職員の同じ `requestId` で、対象と中身が同じなら 200 で同じ結果、違えば 409 `request-id-reused`。状態の確かめより先に見る（取消・破棄の後の送り直しを拒まないため。印刷だけは 6.8 の確かめも通す）。

| 操作 | `requestId` を残す列 | 「中身が同じ」の比べ |
| --- | --- | --- |
| 文書の作成 | `document.request_id` | 受付・患者・様式 |
| 確定 | `document_version.finalize_request_id` | 文書、`expectedRevision` ＝ `finalized_from_revision` |
| 訂正の開始 | `document_draft.correction_request_id` | 文書、`baseVersionId` |
| 破棄・取消 | それぞれの `request_id` | 試み・版と理由 |
| 確定の後の確かめ | `document_notice_ack.request_id` | 版、知らせの一覧 |
| 印刷 | `document_print.request_id` | 版・種類・目的 |
| 交付 | `document_handover.request_id` | 版・渡し方・受付 |
| 様式の作成・版の追加 | `template_version.request_id` | 様式・欄の中身 |

保存と前回の写しは `requestId` を受けず、`expectedRevision` だけで守る。同じ保存・写しを2回送っても中身は増えず、2回目は 409 `draft-revision-conflict` になる。画面は下書きを読み直し、保存した中身や写した元が入っているかを見せる。
""")
P.write_text(t, encoding="utf-8")
