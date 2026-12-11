# 見た目の決まりの見本（#662）

`docs/specs/visual-design.md`（見た目の決まり）と `docs/specs/ui-writing.md`（文言の決まり）を、中核の画面に当てた静的な HTML の見本。値・氏名はすべて架空。外部から何も読み込まない。

| ファイル | 中身 |
| --- | --- |
| `tokens.css` | 見本が読む見た目の値の入口（このファイル1つ）。中は `@import` の1行で、今はおすすめ案B |
| `tokens-a.css`・`tokens-b.css`・`tokens-c.css` | 見た目の方向性の3案の値の組（名前は同じ、値だけが違う。`visual-design.md` 7節・8節） |
| `components.css` | 部品と画面の見た目。値はすべて `var(--zero-…)` で読み、色や文字の大きさの直接の値を書かない |
| `exam.html`・`reception.html`・`patient.html` | 診察画面・受付一覧・患者の基本情報。配置と中身は T1（#661）の器の見本（作業中の版を 2026-12-12 に写した）のまま |
| `parts.html` | 部品の形と状態（ボタン・入力欄・状態のラベル・印・知らせ・一覧の行・タブ）と、確かめのダイアログ |

## 案を差し替えて見る

`tokens.css` の `@import url("tokens-b.css");` を `tokens-a.css` か `tokens-c.css` に変えて、HTML をブラウザで開く。

## 撮影

`scripts/dev-app.sh browse` のブラウザは、このアプリのほかのオリジン（`file://` を含む）を開かない。撮影するときは、手順のファイル（リポジトリの外）に HTML と CSS（`tokens-*.css` と `components.css` から `@import` の行を除いたもの）を文字列として埋め込み、`page.setContent()` で開いて `shot()` で撮る。撮影集の置き場は T5（#665）。

## T1 の器との関係

T1 の器の見本（`design/mocks/` の `exam.html` など。T1 の PR で入る）が取り込まれた後に器が変わったら、このフォルダの3つの HTML の配置を T1 の版に合わせ直す。見た目の値は T4（#664）で `web/src/` の CSS の変数になり、そちらが正本になる。
