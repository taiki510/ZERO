# アプリの流れ：preinterview-corrections（web/e2e/preinterview-corrections.e2e.ts）

[撮影集の入口へ戻る](README.md)

## V\-PI\-1・PI\-H1：訂正の窓で、患者・版の番号・取り違えのときの案内・理由の欄・押せない理由か変更の一覧か知らせ・ボタンが、1366×660 と 1366×768 で時点ごとに見え、内容の区画を最後まで送れる

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/01-01-last-1920x1080.png)

## V\-PI\-2・PI\-H6：前の日の受付の取消の窓で、患者・版の番号・取り違えのときの案内・理由の欄・押せない理由か知らせ・ボタンが、1366×660 と 1366×768 で開いた直後・取消している間・結果が分からない間に見え、内容の区画を最後まで送れる

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/02-01-last-1920x1080.png)

## V\-PI\-2・PI\-H6：本日の受付の取消の窓で、患者・版の番号・取り違えのときの案内・理由の欄・押せない理由か知らせ・ボタンが、1366×660 と 1366×768 で開いた直後・取消している間・結果が分からない間に見え、内容の区画を最後まで送れる

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/03-01-last-1920x1080.png)

## V\-PI\-3（訂正あり（第2版）の自分の予診1件だけ。取消・ほかの職員の予診が混ざる並びは画面の確認）・DC\-V6：札の［訂正する］と［取消にする］が同じ行で間が空き、病名6件でも予診の入力の最初の欄が、送らずに見える

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/04-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/04-01-last-1920x1080.png)

## V\-PI\-4・REQ\-106：画面P から体重を 584.0 → 58.4 に訂正すると、画面P・過去の記録・診察画面に新しい値だけが出て、前の値と理由は版の窓だけに出る

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/05-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/05-01-last-1920x1080.png)

## V\-PI\-5（前の日の受付の取消だけ。訂正・本日の受付・日付の境目は画面の試験）・PI\-H6・HZ\-131：過去の記録から取消すと、選んだ行の患者・受付・予診・版を送り、同じ受付の別の予診と同じ読みの別の患者の予診は変わらず、窓と完了の知らせに前の日の文だけが出る

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/06-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/06-01-last-1920x1080.png)

## V\-PI\-6（画面P と診察画面。過去の記録と管理栄養士は画面の試験）・PI\-H2・HZ\-133：取消した予診の値は開くまで出ず、開くと帯が付く。有効な予診がない受付にだけ注意が出る

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/07-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/07-01-last-1920x1080.png)

## V\-PI\-11（二重にならないことだけ。知らせの文と送り直しが断られたときは画面の試験）・PI\-H7・HZ\-104：サーバーに届いた後で応答が失われ、送り直すと、同じ本文・同じ requestId が送られ、訂正の版も取消も1つだけ残る

### 1. 最後の画面

1366×768

![last 1366×768](flows/preinterview-corrections/08-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/preinterview-corrections/08-01-last-1920x1080.png)

