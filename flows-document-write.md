# アプリの流れ：document-write（web/e2e/document-write.e2e.ts）

[撮影集の入口へ戻る](README.md)

## DOC\-V2・V4・V13・V23・K\-32（HZ\-583・HZ\-584・HZ\-006・HZ\-104 のうち、この流れだけ）：診察画面から療養計画書を作り、前回の計画を写し、この患者の体重だけを差し込んで確定すると、窓に出た内容がそのまま確定し、文書の一覧に移る。診察画面を開いただけでは、文書の一覧を読まない

### 1. document\-write

1366×768

![document\-write 1366×768](flows/document-write/01-01-document-write-1366x768.png)

1920×1080

![document\-write 1920×1080](flows/document-write/01-01-document-write-1920x1080.png)

### 2. document\-value\-error

1366×768

![document\-value\-error 1366×768](flows/document-write/01-02-document-value-error-1366x768.png)

1920×1080

![document\-value\-error 1920×1080](flows/document-write/01-02-document-value-error-1920x1080.png)

### 3. document\-finalize

1366×768

![document\-finalize 1366×768](flows/document-write/01-03-document-finalize-1366x768.png)

1920×1080

![document\-finalize 1920×1080](flows/document-write/01-03-document-finalize-1920x1080.png)

### 4. documents\-after\-finalize

1366×768

![documents\-after\-finalize 1366×768](flows/document-write/01-04-documents-after-finalize-1366x768.png)

1920×1080

![documents\-after\-finalize 1920×1080](flows/document-write/01-04-documents-after-finalize-1920x1080.png)

## DOC\-V1・V6・V7・V17（HZ\-104・HZ\-110・HZ\-408 のうち、画面の大きさで決まることだけ）：書く画面と確定の窓で、患者・理由・ボタンが送らずに見え、窓を開いた後に写した元が取消されると、確かめ直すまで確定できない。文書のタブを足しても、記録の4欄が見える

### 1. document\-notices\-finalize

1366×768

![document\-notices\-finalize 1366×768](flows/document-write/02-01-document-notices-finalize-1366x768.png)

1920×1080

![document\-notices\-finalize 1920×1080](flows/document-write/02-01-document-notices-finalize-1920x1080.png)

### 2. exam\-documents

1366×768

![exam\-documents 1366×768](flows/document-write/02-02-exam-documents-1366x768.png)

1920×1080

![exam\-documents 1920×1080](flows/document-write/02-02-exam-documents-1920x1080.png)

## DOC\-V4・HZ\-593・UI\-6\-6：本物のサーバーで、写した選択の欄が「前回から写したまま」と出て確定の窓にも並び、直すと外れる。別のタブで画面をロックした後に文書を保存しようとすると、ロック画面に移り、患者の情報が消える

### 1. document\-copied\-finalize

1366×768

![document\-copied\-finalize 1366×768](flows/document-write/03-01-document-copied-finalize-1366x768.png)

1920×1080

![document\-copied\-finalize 1920×1080](flows/document-write/03-01-document-copied-finalize-1920x1080.png)

## UI\-7\-6・UI\-4\-1・20.3（PR \#1318 の画面の確認 U3・U4 と動作確認 Q1）：様式を選ぶ欄とボタンの間でフォーカスが移る。確定の窓を閉じた後に確定できたと分かると文書の一覧に移って知らせる。破棄した文書は行に残らない

### 1. 最後の画面

大きさの上限に収めるため省きました。

