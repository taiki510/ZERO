# アプリの流れ：documents-copy（web/e2e/documents-copy.e2e.ts）

[撮影集の入口へ戻る](README.md)

## HZ\-588・DOC\-V20・V15（写しの分。この流れだけ）：写しの窓を開いた後に予診の体重が訂正されると、本物のサーバーが返した「※」の付いた紙は刷らずに、変わった印を知らせて確かめ直させる。確かめ直すと、「写し」と「※」の載った紙が A4 で出て、画面は紙に写らず、刷った記録が医師に見える。前の版は、右の面のその版のボタンから刷る

### 1. document\-copy\-window

1366×768

![document\-copy\-window 1366×768](flows/documents-copy/01-01-document-copy-window-1366x768.png)

1920×1080

![document\-copy\-window 1920×1080](flows/documents-copy/01-01-document-copy-window-1920x1080.png)

### 2. document\-copy\-marks\-changed

1366×768

![document\-copy\-marks\-changed 1366×768](flows/documents-copy/01-02-document-copy-marks-changed-1366x768.png)

1920×1080

![document\-copy\-marks\-changed 1920×1080](flows/documents-copy/01-02-document-copy-marks-changed-1920x1080.png)

### 3. document\-copy\-old\-version

1366×768

![document\-copy\-old\-version 1366×768](flows/documents-copy/01-03-document-copy-old-version-1366x768.png)

1920×1080

![document\-copy\-old\-version 1920×1080](flows/documents-copy/01-03-document-copy-old-version-1920x1080.png)

## DOC\-V6・V\-47（写しの窓の分）：最も長い氏名・10枚の紙・別の患者の値2件で、開いた直後・最後まで送った後・送っている間・結果が分からない間・印が3件以上変わった後に、患者・版の状態・知らせ・2つのボタンが送らずに見える。前の版が3つでも右の面からはみ出さず、帯のボタンは1段に収まる。文書を開いた直後の右の面では、今の版の「出所が訂正された」と紙の中身の始まりが、送らずに見える

### 1. documents\-old\-versions

1366×768

![documents\-old\-versions 1366×768](flows/documents-copy/02-01-documents-old-versions-1366x768.png)

1920×1080

![documents\-old\-versions 1920×1080](flows/documents-copy/02-01-documents-old-versions-1920x1080.png)

### 2. document\-copy\-unlinked

1366×768

![document\-copy\-unlinked 1366×768](flows/documents-copy/02-02-document-copy-unlinked-1366x768.png)

1920×1080

![document\-copy\-unlinked 1920×1080](flows/documents-copy/02-02-document-copy-unlinked-1920x1080.png)

### 3. document\-copy\-unknown

1366×768

![document\-copy\-unknown 1366×768](flows/documents-copy/02-03-document-copy-unknown-1366x768.png)

1920×1080

![document\-copy\-unknown 1920×1080](flows/documents-copy/02-03-document-copy-unknown-1920x1080.png)

### 4. document\-copy\-many\-marks

1366×768

![document\-copy\-many\-marks 1366×768](flows/documents-copy/02-04-document-copy-many-marks-1366x768.png)

1920×1080

![document\-copy\-many\-marks 1920×1080](flows/documents-copy/02-04-document-copy-many-marks-1920x1080.png)

### 5. documents\-old\-versions\-and\-mark\-660

1366×768

![documents\-old\-versions\-and\-mark\-660 1366×768](flows/documents-copy/02-05-documents-old-versions-and-mark-660-1366x768.png)

1920×1080

![documents\-old\-versions\-and\-mark\-660 1920×1080](flows/documents-copy/02-05-documents-old-versions-and-mark-660-1920x1080.png)

### 6. documents\-old\-versions\-and\-mark\-768

1366×768

![documents\-old\-versions\-and\-mark\-768 1366×768](flows/documents-copy/02-06-documents-old-versions-and-mark-768-1366x768.png)

1920×1080

![documents\-old\-versions\-and\-mark\-768 1920×1080](flows/documents-copy/02-06-documents-old-versions-and-mark-768-1920x1080.png)

## DOC\-V15（写しの紙の分）：写し・訂正版・氏名と生年月日の登録の変化の文が全部出て、氏名が2行になる紙でも、本文は38段で、頭・本文・足のどの字も切れず、紙の外に出ない

### 1. 最後の画面

1366×768

![last 1366×768](flows/documents-copy/03-01-last-1366x768.png)

## HZ\-588・DOC\-V20（写した元の分。訂正と取消の組だけ）：A から B、B から C へ写した計画で、B が訂正され A が取消されると、C の写しの窓の「確定の後に変わったこと」に、本物のサーバーの知らせが2つとも、1回ずつ出る

### 1. document\-copy\-chained

1366×768

![document\-copy\-chained 1366×768](flows/documents-copy/04-01-document-copy-chained-1366x768.png)

1920×1080

![document\-copy\-chained 1920×1080](flows/documents-copy/04-01-document-copy-chained-1920x1080.png)

