# アプリの流れ：document-settings（web/e2e/document-settings.e2e.ts）

[撮影集の入口へ戻る](README.md)

## DOC\-V22・REQ\-330・HZ\-586・HZ\-590：画面で様式を作る（応答が届かず送り直しても1つ）→ 2つの検査会社の項目が会社つきで並ぶ → 直して第2版 → 使わない様式にする

### 1. template\-field\-lab

1366×768

![template\-field\-lab 1366×768](flows/document-settings/01-01-template-field-lab-1366x768.png)

1920×1080

![template\-field\-lab 1920×1080](flows/document-settings/01-01-template-field-lab-1920x1080.png)

## DOC\-V22・HZ\-586（1366×660・1366×768・1920×1080。名前が60文字）：一覧・直す画面・検査の項目の窓・先に変えられた 409 で、名前と検査会社と操作のボタンが切れずに見える

### 1. template\-changed\-elsewhere

1366×768

![template\-changed\-elsewhere 1366×768](flows/document-settings/02-01-template-changed-elsewhere-1366x768.png)

1920×1080

![template\-changed\-elsewhere 1920×1080](flows/document-settings/02-01-template-changed-elsewhere-1920x1080.png)

## UI\-6\-9・UI\-7\-3（1366×660。PR \#1420 の U1〜U4）：面を下まで送って操作しても、保存の誤り・渡し方と様式の結果の知らせが見える。Shift\+Tab で戻ったボタンが見出しに隠れない。誤りの文は誤りの色

### 1. template\-fields\-wrong

1366×768

![template\-fields\-wrong 1366×768](flows/document-settings/03-01-template-fields-wrong-1366x768.png)

1920×1080

![template\-fields\-wrong 1920×1080](flows/document-settings/03-01-template-fields-wrong-1920x1080.png)

## HZ\-584・REQ\-331・DOC\-V22（1366×660）：画面で欄の名前だけ・役割だけを直した後、医師の「前回の計画」では、その2つの欄は理由つきで写せず、変えていない欄だけが写る。サーバーも写さない

### 1. document\-copy\-refused

1366×768

![document\-copy\-refused 1366×768](flows/document-settings/04-01-document-copy-refused-1366x768.png)

1920×1080

![document\-copy\-refused 1920×1080](flows/document-settings/04-01-document-copy-refused-1920x1080.png)

