# アプリの流れ：record-mixups（web/e2e/record-mixups.e2e.ts）

[撮影集の入口へ戻る](README.md)

## NFR\-027 の4・HZ\-101：2つのタブで別の患者の受付を開き、片方で保存・確定しても、もう片方の患者の記録に書かれず、開いていない受付は確定されない

### 1. 最後の画面

1366×768

![last 1366×768](flows/record-mixups/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/record-mixups/01-01-last-1920x1080.png)

## NFR\-012 の3・HZ\-102：医師Aが下書きを書いたままロックし、医師Bが認証した後は、Aの下書きを保存・確定できず（403 not\-draft\-author）、読むだけになる

### 1. 最後の画面

1366×768

![last 1366×768](flows/record-mixups/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/record-mixups/02-01-last-1920x1080.png)

## REQ\-320 の5・HZ\-104：確定の要求がサーバーに届いて応答だけ落ちたとき、同じ requestId・同じ revision での送り直しだけが出て、送り直しても版は1つのまま

### 1. 最後の画面

1366×768

![last 1366×768](flows/record-mixups/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/record-mixups/03-01-last-1920x1080.png)

