# アプリの流れ：prescription-corrections-notices（web/e2e/prescription-corrections-notices.e2e.ts）

[撮影集の入口へ戻る](README.md)

## PC\-V10（保存の失敗の見え方だけ）・14.10：1366×768 で、4行の訂正の下書きの［下書きを保存する］が失敗したら知らせが見えてフォーカスが移り、自動の保存の失敗は、書いている欄を隠さずフォーカスも奪わずに見える。保存できたら消える

### 1. save\-refused

1366×768

![save\-refused 1366×768](flows/prescription-corrections-notices/01-01-save-refused-1366x768.png)

1920×1080

![save\-refused 1920×1080](flows/prescription-corrections-notices/01-01-save-refused-1920x1080.png)

### 2. autosave\-refused

1366×768

![autosave\-refused 1366×768](flows/prescription-corrections-notices/01-02-autosave-refused-1366x768.png)

1920×1080

![autosave\-refused 1920×1080](flows/prescription-corrections-notices/01-02-autosave-refused-1920x1080.png)

## HZ\-140・14.13：1366×768 で、処方の残る「診察終了」の受付の記録を取消すと、残る処方を取消すよう頼む文と［処方の面を開く］の全体が見え、フォーカスがボタンに移り、Enter で処方の面が開く

### 1. record\-voided\-with\-prescription

1366×768

![record\-voided\-with\-prescription 1366×768](flows/prescription-corrections-notices/02-01-record-voided-with-prescription-1366x768.png)

1920×1080

![record\-voided\-with\-prescription 1920×1080](flows/prescription-corrections-notices/02-01-record-voided-with-prescription-1920x1080.png)

