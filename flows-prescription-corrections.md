# アプリの流れ：prescription-corrections（web/e2e/prescription-corrections.e2e.ts）

[撮影集の入口へ戻る](README.md)

## PC\-V4・HZ\-136（受入条件9）：2つのタブで同じ読みの P1・P1' を開き、P1' のタブで訂正の確定と取消をしても P1 の処方は変わらず、P1 のタブの取消も P1' を変えない。患者を取り違えた取消はサーバーが断り、画面は「取消にしていません」と出す

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/01-01-last-1920x1080.png)

## PC\-V16 \(1\)（\(2\)〜\(4\) は画面の試験）・HZ\-007：P1 の［取消にする］の後の処方の一覧が、P1' を開いた後に届いても、P1' の画面に取消の窓も P1 の薬の名前・患者ID も出ず、取消の要求も出ない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/02-01-last-1920x1080.png)

## PC\-V3c（「受付済み」・訂正の下書きなしだけ）・HZ\-158：状態を戻した受付に残る処方を、診察を始めずに取消でき、受付の状態は「受付済み」のまま。［訂正する］は押せない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/03-01-last-1920x1080.png)

## PC\-V14：「診察終了」の受付で、キーボードだけで訂正の確定と取消が通り、窓を開いた直後の Enter の連打・理由の欄の Enter では確定も取消もされず、Esc は［やめる］と同じ

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/04-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/04-01-last-1920x1080.png)

## PC\-V1：1366×660 で、処方8行・会計待ち・長い氏名の取消の窓の、氏名・患者ID・生年月日と年齢・［やめる］・実行のボタンが、開いた直後・最後までスクロールした後・送信中・結果が分からない間に見え続ける

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/05-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/05-01-last-1920x1080.png)

## PC\-V2：1366×660 で、8行のうち1行を変え・1行を足し・1行を消し、院外から院内に変え、理由500文字の訂正の窓の、氏名・患者ID・生年月日と年齢・ボタンが4つの時点で見え続け、スクロールすると理由・変更の表・第2版の全体が読める

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/06-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/06-01-last-1920x1080.png)

## PC\-V1：1366×768 で、処方8行・会計待ち・長い氏名の取消の窓の、氏名・患者ID・生年月日と年齢・［やめる］・実行のボタンが、開いた直後・最後までスクロールした後・送信中・結果が分からない間に見え続ける

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/07-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/07-01-last-1920x1080.png)

## PC\-V2：1366×768 で、8行のうち1行を変え・1行を足し・1行を消し、院外から院内に変え、理由500文字の訂正の窓の、氏名・患者ID・生年月日と年齢・ボタンが4つの時点で見え続け、スクロールすると理由・変更の表・第2版の全体が読める

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/08-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/08-01-last-1920x1080.png)

## PC\-V8（前の日の1件を破棄する流れだけ）・HZ\-141：ブラウザの時計を翌日にして、前の日の受付に残った訂正の下書きを行き先の列の一覧から開くと、その患者・受付のカードに着き、破棄すると一覧から消え、処方は第1版のまま

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-corrections/09-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-corrections/09-01-last-1920x1080.png)

