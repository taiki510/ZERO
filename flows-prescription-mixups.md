# アプリの流れ：prescription-mixups（web/e2e/prescription-mixups.e2e.ts）

[撮影集の入口へ戻る](README.md)

## H2・HZ\-101・REQ\-404 の5・HZ\-401：2つのタブで同じ読みの P1・P1' の診察画面を開き、P1' のタブで確定した処方は P1 にできず、逆も同じ。確定の確かめに量・基準・1日量・用法・日数と自分の患者のアレルギーが出る。名指しを取り違えた確定はどちらにも書かれない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-mixups/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-mixups/01-01-last-1920x1080.png)

## REQ\-402 の8・HZ\-401：処方を入れている間、帯2のアレルギーの表示に「あり」「なし（確認済み）」「未確認」がその患者の状態どおりに出て、「未確認」が「なし」に見えない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-mixups/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-mixups/02-01-last-1920x1080.png)

## HZ\-006・HZ\-007・UI\-3\-7：同じタブで P1 の処方の面（下書き・写す元の候補・アレルギー「あり」）から P1' に切り替えると、P1' の画面に P1 の処方・候補・アレルギーが出ない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-mixups/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-mixups/03-01-last-1920x1080.png)

## HZ\-007・PU\-3：P1 の処方の一覧・写す元の候補・アレルギーの読みの応答を遅らせ、P1' を開いた後に届かせても、P1' の画面に P1 の内容が出ない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-mixups/04-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-mixups/04-01-last-1920x1080.png)

