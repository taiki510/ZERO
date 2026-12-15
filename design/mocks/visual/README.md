# 見た目の決まりの見本（#662）

`docs/specs/visual-design.md`（見た目の決まり）と `docs/specs/ui-writing.md`（文言の決まり）を、中核の画面に当てた静的な HTML の見本。値・氏名はすべて架空。外部から何も読み込まない。

| ファイル | 中身 |
| --- | --- |
| `tokens.css` | 見本が読む見た目の値の入口（このファイル1つ）。中は `@import` の1行で、今はおすすめ案B |
| `tokens-a.css`・`tokens-b.css`・`tokens-c.css` | 見た目の方向性の3案の値の組（名前は同じ、値だけが違う。`visual-design.md` 7節・8節） |
| `components.css` | 部品と画面の見た目。値はすべて `var(--zero-…)` で読み、色や文字の大きさの直接の値を書かない |
| `exam.html`・`reception.html`・`patient.html` | 診察画面・受付一覧・患者の基本情報。配置・見出し・中身は T1（#661）の器の見本（`design/mocks/` の同じ名前のファイル。#670 で取り込まれた版）に合わせてある |
| `parts.html` | 部品の形と状態（ボタン・入力欄・状態のラベル・印・知らせ・一覧の行・タブ）と、確かめのダイアログ |

## 案を差し替えて見る

`tokens.css` の `@import url("tokens-b.css");` を `tokens-a.css` か `tokens-c.css` に変えて、HTML をブラウザで開く。

## 撮影

`scripts/dev-app.sh browse` のブラウザは、このアプリのほかのオリジン（`file://` を含む）を開かない。撮影するときは、手順のファイル（作業コピーの中の作業場 `.dev-app/tasks/`。git の外。作業コピーの外のファイルは `browse` が断る）に HTML と CSS（`tokens-*.css` と `components.css` から `@import` の行を除いたもの）を文字列として埋め込み、`page.setContent()` で開いて `shot()` で撮る。撮影集の置き場は T5（#665）。

## T1 の器との関係

配置の正本は `docs/specs/experience-design.md`（T1、#661）で、このフォルダの3つの HTML は、T1 の器の見本（`design/mocks/` の `exam.html`・`reception.html`・`patient.html`。#670 で取り込まれた版）の配置・見出し・中身に、見た目の決まりと文言の決まりを当てたもの。足しているのは見た目（`visual-design.md`）と文言（`ui-writing.md`）だけ。T1 の最終の版への合わせ直しは #662 で済ませた（診察画面の参照の面のタブの名前「本日と前回」、「本日（12/12）」「前回から（本日でない）」の組の見出し、各まとまりの見出しの日付・本日／前回・状態、検査結果の届いた日、前回の記録の「訂正あり（第2版）」と［古い版を見る］、左の列の「開いている患者」の組の見出しの患者ID、器の寸法（帯2 72px、列 176px、記録の面と指示の面の高さの比）。

- 帯2の印の順は「同姓同名（同じ読みの患者あり）→ アレルギー → 同一人物の疑い」（`experience-design.md` 8節、`visual-design.md` の VD-5-5、`patients-ui.md` 3節、今の画面 `web/src/shell/PatientBanner.tsx`）。T1 の見本（`design/mocks/exam.html`・`patient.html`）は「アレルギー → 同じ読みの患者あり」の順だったので、#664 で今の画面の順に直した。
- 見た目の値で器の決まりが崩れないように、`experience-design.md` 7節の「スクロールせずに見えるべきもの」（V-02：SOAP の各欄が 1366×660 で3行以上・1366×768 で4行以上、V-03、V-04、V-05：受付一覧が 1366×660 で8行以上）を、3案とも満たすように余白を詰めてある（`components.css` のコメント）。
- 器がこの後に変わったら、`experience-design.md` を正本にして、3つの HTML の配置を合わせ直す。見た目の値は T4（#664）で `web/src/` の CSS の変数になり、そちらが正本になる。
