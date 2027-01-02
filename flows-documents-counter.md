# アプリの流れ：documents-counter（web/e2e/documents-counter.e2e.ts）

[撮影集の入口へ戻る](README.md)

## DOC\-V8・V11・V14・K\-33（HZ\-588・HZ\-590・HZ\-592 のうち、この流れだけ）：医事職員が左の列の件数から文書を開き、内容を確かめて A4 で刷り、渡し方を選んで交付を記録すると、未交付の件数が消える。画面は紙に写らず、刷った中身は残らない

### 1. documents\-counter

1366×768

![documents\-counter 1366×768](flows/documents-counter/01-01-documents-counter-1366x768.png)

1920×1080

![documents\-counter 1920×1080](flows/documents-counter/01-01-documents-counter-1920x1080.png)

### 2. document\-print\-window

1366×768

![document\-print\-window 1366×768](flows/documents-counter/01-02-document-print-window-1366x768.png)

1920×1080

![document\-print\-window 1920×1080](flows/documents-counter/01-02-document-print-window-1920x1080.png)

### 3. document\-handover\-window

1366×768

![document\-handover\-window 1366×768](flows/documents-counter/01-03-document-handover-window-1366x768.png)

1920×1080

![document\-handover\-window 1920×1080](flows/documents-counter/01-03-document-handover-window-1920x1080.png)

## DOC\-V6・V10・V11（HZ\-104・HZ\-588・HZ\-590 のうち、この流れだけ）：氏名とカナが長い患者で刷った後に氏名が訂正されると、交付の窓に2つの氏名が出て、確かめるまで記録できない。窓の患者と2つのボタンは送らずに見える。医師が訂正を始めると、交付は断られ「渡さないでください」が出る

### 1. document\-handover\-after\-print

1366×768

![document\-handover\-after\-print 1366×768](flows/documents-counter/02-01-document-handover-after-print-1366x768.png)

1920×1080

![document\-handover\-after\-print 1920×1080](flows/documents-counter/02-01-document-handover-after-print-1920x1080.png)

### 2. document\-print\-renamed

1366×768

![document\-print\-renamed 1366×768](flows/documents-counter/02-02-document-print-renamed-1366x768.png)

1920×1080

![document\-print\-renamed 1920×1080](flows/documents-counter/02-02-document-print-renamed-1920x1080.png)

### 3. document\-handover\-renamed

1366×768

![document\-handover\-renamed 1366×768](flows/documents-counter/02-03-document-handover-renamed-1366x768.png)

1920×1080

![document\-handover\-renamed 1920×1080](flows/documents-counter/02-03-document-handover-renamed-1920x1080.png)

### 4. document\-handover\-stopped

1366×768

![document\-handover\-stopped 1366×768](flows/documents-counter/02-04-document-handover-stopped-1366x768.png)

1920×1080

![document\-handover\-stopped 1920×1080](flows/documents-counter/02-04-document-handover-stopped-1920x1080.png)

## DOC\-V6・V13\(a\)（HZ\-006・HZ\-105 のうち、この流れだけ）：医師の訂正・取消の窓で患者と2つのボタンが見え、訂正を確定すると第2版に替わる。印刷の応答が遅れている間に別の患者を開くと、前の患者の紙は出ない

### 1. documents\-physician

1366×768

![documents\-physician 1366×768](flows/documents-counter/03-01-documents-physician-1366x768.png)

1920×1080

![documents\-physician 1920×1080](flows/documents-counter/03-01-documents-physician-1920x1080.png)

### 2. document\-cancel\-window

1366×768

![document\-cancel\-window 1366×768](flows/documents-counter/03-02-document-cancel-window-1366x768.png)

1920×1080

![document\-cancel\-window 1920×1080](flows/documents-counter/03-02-document-cancel-window-1920x1080.png)

### 3. document\-correction\-finalize

1366×768

![document\-correction\-finalize 1366×768](flows/documents-counter/03-03-document-correction-finalize-1366x768.png)

1920×1080

![document\-correction\-finalize 1920×1080](flows/documents-counter/03-03-document-correction-finalize-1920x1080.png)

## DOC\-V12・V13（HZ\-589・HZ\-590・HZ\-592 のうち、この流れだけ）：交付の応答が失われている間に、医師が訂正の第2版を確定した。確かめ直すと「記録済み」でも、手元の第1版の紙を渡さないよう書き、一覧から選び直させる。確かめを待つ間も「渡さないで」が見えたまま

### 1. documents\-verify\-waiting

1366×768

![documents\-verify\-waiting 1366×768](flows/documents-counter/04-01-documents-verify-waiting-1366x768.png)

1920×1080

![documents\-verify\-waiting 1920×1080](flows/documents-counter/04-01-documents-verify-waiting-1920x1080.png)

### 2. documents\-verify\-replaced

1366×768

![documents\-verify\-replaced 1366×768](flows/documents-counter/04-02-documents-verify-replaced-1366x768.png)

1920×1080

![documents\-verify\-replaced 1920×1080](flows/documents-counter/04-02-documents-verify-replaced-1920x1080.png)

## DOC\-V6・V\-47（HZ\-589 のうち、この窓だけ）：渡した第2版の取消の窓で、知らせがどの組で重なっても、開いた直後・取消にしている間・結果が分からない間に、患者（氏名・患者ID・生年月日と年齢）・渡した日・理由の欄・2つのボタンが送らずに見え、取り消す内容を最後まで読める

### 1. document\-cancel\-unknown

1366×768

![document\-cancel\-unknown 1366×768](flows/documents-counter/05-01-document-cancel-unknown-1366x768.png)

1920×1080

![document\-cancel\-unknown 1920×1080](flows/documents-counter/05-01-document-cancel-unknown-1920x1080.png)

