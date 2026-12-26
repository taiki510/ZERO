# アプリの流れ：prescription-slips（web/e2e/prescription-slips.e2e.ts）

[撮影集の入口へ戻る](README.md)

## PS\-42・HZ\-006・HZ\-562：2つのタブで同じ読みの P1・P1' の処方箋の画面を開き、P1' のタブで刷っても P1 の発行は増えず、P1 の印刷用の要素に P1' が出ない。逆も同じ

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/01-01-last-1920x1080.png)

## PS\-42・PS\-V2 \(a\) 発行の応答（201）・HZ\-007：P1 の応答を、P1' を開いた後に届けても、P1 の写しを印刷用の要素に置かず、印刷の画面を開かず、発行は記録されていると知らせる。発行は1枚だけ残る

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/02-01-last-1920x1080.png)

## PS\-42・PS\-V2 \(b\) 503 の後の［発行されたか確かめる］の応答（200）・HZ\-007：P1 の応答を、P1' を開いた後に届けても、P1 の写しを印刷用の要素に置かず、印刷の画面を開かず、発行は記録されていると知らせる。発行は1枚だけ残る

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/03-01-last-1920x1080.png)

## PS\-42・PS\-V2 \(c\)：窓を Esc で閉じた後に届いた写しも置かず、印刷の画面を開かない。紙の一覧には発行が出る

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/04-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/04-01-last-1920x1080.png)

## PS\-48・PS\-V8・HZ\-561：古い版の紙・再発行で置き換わった紙・今の紙の始末の窓が、対象の患者・発行の番号・紙の状態を文字で出し、今の紙のときだけ有効な処方箋がなくなる注意を記録の前に出す。窓を開くだけでは記録されない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/05-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/05-01-last-1920x1080.png)

## PS\-V1（8行の処方。開いた直後・最後までスクロールした後・発行の応答を待つ間だけ）・PS\-V9（患者・薬・枚数だけ）・PS\-44（ページ数だけ）・PS\-V7（見本だけ。控えは見ていない）

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/06-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/06-01-last-1920x1080.png)

## PS\-44・PS\-V3・HZ\-561・HZ\-562・HZ\-563：どの場面の紙も、処方の各行・続きの印・以下余白・備考・第2公費・患者番号・発行の番号・枚数が、ページごとに A5 の枠の中にある（要素ごとに測る。中身は発行の応答を差し替えた最も長い値）

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/07-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/07-01-last-1920x1080.png)

## PS\-V1：同じ読みの患者がいて氏名とカナが長い患者の、8行（1行は薬名200字と長い補足）の窓で、開いた直後・発行の結果が分からない間・確かめ直している間も、対象の患者と操作のボタンが 1366×660 と 1366×768 でスクロールせずに見える

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips/08-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips/08-01-last-1920x1080.png)

