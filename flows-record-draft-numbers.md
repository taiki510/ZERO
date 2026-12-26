# アプリの流れ：record-draft-numbers（web/e2e/record-draft-numbers.e2e.ts）

[撮影集の入口へ戻る](README.md)

## \#1183・HZ\-104：別のタブで確定して訂正を書きかけた後、前のタブで書いた文は、訂正の下書きに入らず、画面の中に見える位置に残る。離れる前にも知らせる

### 1. kept\-input

1366×768

![kept\-input 1366×768](flows/record-draft-numbers/01-01-kept-input-1366x768.png)

1920×1080

![kept\-input 1920×1080](flows/record-draft-numbers/01-01-kept-input-1920x1080.png)

## \#1183・HZ\-104：長い文を書いて次の欄へ移ったとき（自動の保存）に断られても、別の画面で確定された理由の文と残した入力が画面の中に見え、続けて打った文は訂正の下書きに入らない

### 1. kept\-long\-input

1366×768

![kept\-long\-input 1366×768](flows/record-draft-numbers/02-01-kept-long-input-1366x768.png)

1920×1080

![kept\-long\-input 1920×1080](flows/record-draft-numbers/02-01-kept-long-input-1920x1080.png)

### 2. remove\-long\-input

1366×768

![remove\-long\-input 1366×768](flows/record-draft-numbers/02-02-remove-long-input-1366x768.png)

1920×1080

![remove\-long\-input 1920×1080](flows/record-draft-numbers/02-02-remove-long-input-1920x1080.png)

## \#1183・HZ\-104：確定の窓を開いたまま、別のタブで確定して訂正を書きかけた。前のタブの［確定する］は訂正の下書きを確定せず、「確定しました」と出さない

### 1. 最後の画面

1366×768

![last 1366×768](flows/record-draft-numbers/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/record-draft-numbers/03-01-last-1920x1080.png)

## \#1183・HZ\-104：訂正の理由まで面を送って［下書きを保存する］を押し、断られた（1366×660）：知らせと残した入力が画面の中に見え、フォーカスは残した入力にある。消した後は S の欄に移る

### 1. kept\-from\-bar\-660

1366×768

![kept\-from\-bar\-660 1366×768](flows/record-draft-numbers/04-01-kept-from-bar-660-1366x768.png)

1920×1080

![kept\-from\-bar\-660 1920×1080](flows/record-draft-numbers/04-01-kept-from-bar-660-1920x1080.png)

### 2. remove\-kept\-660

1366×768

![remove\-kept\-660 1366×768](flows/record-draft-numbers/04-02-remove-kept-660-1366x768.png)

1920×1080

![remove\-kept\-660 1920×1080](flows/record-draft-numbers/04-02-remove-kept-660-1920x1080.png)

## \#1183・HZ\-104：訂正の理由まで面を送って［内容を確かめて訂正を確定する］を押し、断られた（1366×768）：知らせと残した入力が画面の中に見え、フォーカスは残した入力にある。消した後は S の欄に移る

### 1. kept\-from\-bar\-768

1366×768

![kept\-from\-bar\-768 1366×768](flows/record-draft-numbers/05-01-kept-from-bar-768-1366x768.png)

1920×1080

![kept\-from\-bar\-768 1920×1080](flows/record-draft-numbers/05-01-kept-from-bar-768-1920x1080.png)

### 2. remove\-kept\-768

1366×768

![remove\-kept\-768 1366×768](flows/record-draft-numbers/05-02-remove-kept-768-1366x768.png)

1920×1080

![remove\-kept\-768 1920×1080](flows/record-draft-numbers/05-02-remove-kept-768-1920x1080.png)

## \#1183・HZ\-104：確定のボタンの2度押し（1回目の応答が返る前）：替わった下書きの確定の窓を開かず、理由の知らせも消さない。読んでから押し直すと、残した入力が入っていないことを窓に書く

### 1. finalize\-with\-kept\-before

1366×768

![finalize\-with\-kept\-before 1366×768](flows/record-draft-numbers/06-01-finalize-with-kept-before-1366x768.png)

1920×1080

![finalize\-with\-kept\-before 1920×1080](flows/record-draft-numbers/06-01-finalize-with-kept-before-1920x1080.png)

## \#1183・HZ\-104：確定のボタンの2度押し（1回目の応答が返った後）：替わった下書きの確定の窓を開かず、理由の知らせも消さない。読んでから押し直すと、残した入力が入っていないことを窓に書く

### 1. finalize\-with\-kept\-after

1366×768

![finalize\-with\-kept\-after 1366×768](flows/record-draft-numbers/07-01-finalize-with-kept-after-1366x768.png)

1920×1080

![finalize\-with\-kept\-after 1920×1080](flows/record-draft-numbers/07-01-finalize-with-kept-after-1920x1080.png)

## \#1183・HZ\-104：確定のボタンの2度押し（欄から直接押し、押している間に欄の自動の保存の応答が返った（押したのは1回））：替わった下書きの確定の窓を開かず、理由の知らせも消さない。読んでから押し直すと、残した入力が入っていないことを窓に書く

### 1. finalize\-with\-kept\-press

1366×768

![finalize\-with\-kept\-press 1366×768](flows/record-draft-numbers/08-01-finalize-with-kept-press-1366x768.png)

1920×1080

![finalize\-with\-kept\-press 1920×1080](flows/record-draft-numbers/08-01-finalize-with-kept-press-1920x1080.png)

