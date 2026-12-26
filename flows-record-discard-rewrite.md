# アプリの流れ：record-discard-rewrite（web/e2e/record-discard-rewrite.e2e.ts）

[撮影集の入口へ戻る](README.md)

## \#1173 受入条件1・2（S の欄だけ。HZ\-110）：下書きを破棄した後、画面を開き直さずに書くと、新しい下書きとして自動で保存され、書いた文が残る。破棄した記録は破棄のまま

### 1. 最後の画面

1366×768

![last 1366×768](flows/record-discard-rewrite/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/record-discard-rewrite/01-01-last-1920x1080.png)

## \#1173 受入条件3（サーバーでは破棄が終わり、応答だけ届かない場合。HZ\-110）：その後に書いた文が、破棄した記録でなく新しい下書きに残る

### 1. 最後の画面

1366×768

![last 1366×768](flows/record-discard-rewrite/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/record-discard-rewrite/02-01-last-1920x1080.png)

