# アプリの流れ：medical-data（web/e2e/medical-data.e2e.ts）

[撮影集の入口へ戻る](README.md)

## MD\-V7・MD\-V12・K\-16・HZ\-111・HZ\-171：来院の受理の後に中途データを確かめて送る。窓を開いている間に病名が取消されたら送られず、見直した内容をもう一度確かめて送ると受理になる

### 1. 最後の画面

1366×768

![last 1366×768](flows/medical-data/01-01-last-1366x768.png)

## MD\-V1・MD\-V2・MD\-V5：1366×660 と 1366×768 で、送る操作・依頼の知らせ・送らない検査、止まる理由と手で入れる案内、送る窓の患者と操作が、スクロールせずに見える

### 1. 最後の画面

1366×768

![last 1366×768](flows/medical-data/02-01-last-1366x768.png)

## \#1327・V\-07（［レセコンで直した］の窓の開いた直後・記録中と、結果が分からない間の節）：1366×660 と 1366×768 で、患者・3つの段落・［やめる］・記録の操作がスクロールせずに見え、同じ場所の2度押しで2件送らず窓も開き直さない

### 1. 最後の画面

1366×768

![last 1366×768](flows/medical-data/03-01-last-1366x768.png)

## \#1327・HZ\-111：［レセコンで直した］の窓を開いている間に、足した栄養指導の記録が取消されて印が消えると、記録せず、レセコンから消すよう知らせる。病名が取消されて内容が変わると、記録せず知らせ、見直すと記録できる

### 1. fixed\-at\-receipt\-dialog

1366×768

![fixed\-at\-receipt\-dialog 1366×768](flows/medical-data/04-01-fixed-at-receipt-dialog-1366x768.png)

1920×1080

![fixed\-at\-receipt\-dialog 1920×1080](flows/medical-data/04-01-fixed-at-receipt-dialog-1920x1080.png)

### 2. fixed\-at\-receipt\-taken\-back

1366×768

![fixed\-at\-receipt\-taken\-back 1366×768](flows/medical-data/04-02-fixed-at-receipt-taken-back-1366x768.png)

1920×1080

![fixed\-at\-receipt\-taken\-back 1920×1080](flows/medical-data/04-02-fixed-at-receipt-taken-back-1920x1080.png)

### 3. fixed\-at\-receipt\-contents\-changed

1366×768

![fixed\-at\-receipt\-contents\-changed 1366×768](flows/medical-data/04-03-fixed-at-receipt-contents-changed-1366x768.png)

1920×1080

![fixed\-at\-receipt\-contents\-changed 1920×1080](flows/medical-data/04-03-fixed-at-receipt-contents-changed-1920x1080.png)

## \#1330・HZ\-107・UI\-6\-2・UI\-7\-6：1366×660 と 1366×768 で、断られた後に台帳を読めなくても、いちばん長い注意の全体と［状態を読み直す］がスクロールせずに見え、フォーカスは注意に置く。注意のない受付では［状態を読み直す］に置き、窓を開いている間の照会は窓の後ろへ奪わない

### 1. refused\-ledger\-unread

1366×768

![refused\-ledger\-unread 1366×768](flows/medical-data/05-01-refused-ledger-unread-1366x768.png)

1920×1080

![refused\-ledger\-unread 1920×1080](flows/medical-data/05-01-refused-ledger-unread-1920x1080.png)

