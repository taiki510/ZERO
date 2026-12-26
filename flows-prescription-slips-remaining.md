# アプリの流れ：prescription-slips-remaining（web/e2e/prescription-slips-remaining.e2e.ts）

[撮影集の入口へ戻る](README.md)

## PS\-V9・PS\-V3 \(4\)・HZ\-563：成分量・時点ごと・頓用・投与総量・補足の行（主保険と公費2つ、2枚）で、確かめの窓の文字と刷る紙の文字が項目ごとに同じで（第1回と再発行）、分量が2段以上の行も紙の枠の中にある

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/01-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/01-01-last-1920x1080.png)

## PS\-V5：1366×660 で、刷れない理由3つ・紙3枚の受付の、見出しの行（氏名・患者ID・受付）・最初の理由・操作の帯がスクロールせずに見える

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/02-01-last-1920x1080.png)

## PS\-V19（今日の受付だけ）・HZ\-564：刷った後に保険が直されたら、理由の行の［保険と資格確認］で選び直して閉じると理由が消え、再発行の窓と紙が新しい番号になる

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/03-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/03-01-last-1920x1080.png)

## PS\-V10・HZ\-560・HZ\-561：院内へ訂正した処方は、左の列・受付一覧・対応待ちのどの入口から開いても院外と出ず、理由は1行、古い紙は1枚ずつ交付で文が分かれ、印刷のボタンと見本がなく、始末を記録できる。取消した処方も同じ形

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/04-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/04-01-last-1920x1080.png)

## PS\-V13・HZ\-561 \(a\) 訂正を破棄：発行の結果が分からない間に医師が訂正を始めたら、確かめ直しで、発行が済んでいるかと刷れないことを分けて知らせ、紙を置かない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/05-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/05-01-last-1920x1080.png)

## PS\-V13・HZ\-561 \(b\) 訂正を確定：発行の結果が分からない間に医師が訂正を始めたら、確かめ直しで、発行が済んでいるかと刷れないことを分けて知らせ、紙を置かない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/06-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/06-01-last-1920x1080.png)

## PS\-V13・HZ\-561 発行が残らなかった：発行の結果が分からない間に医師が訂正を始めたら、確かめ直しで、発行が済んでいるかと刷れないことを分けて知らせ、紙を置かない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/07-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/07-01-last-1920x1080.png)

## PS\-V11 \(b\)・HZ\-564：確かめの窓を開いた後に別の端末で保険が選び直されたら、発行せず、窓を閉じて変わったことを知らせ、知らせにフォーカスを置く

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/08-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/08-01-last-1920x1080.png)

## PS\-V11 \(d\)・HZ\-561：2つのタブで同じ処方の再発行の窓を開いて両方で押すと、増える発行は1つだけで、遅い方は紙を置かず、先に発行されたことを知らせる

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/09-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/09-01-last-1920x1080.png)

## PS\-V7・HZ\-562・HZ\-565：1つの受付の2つの処方は、選んだ方だけが刷られ、もう一方の発行は増えない。控えを開いた画面を印刷すると「この画面は処方箋ではありません」だけになる

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/10-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/10-01-last-1920x1080.png)

## HZ\-562・HZ\-006：処方箋の画面の2つの読み（控えと一覧の読み直し）が重なって開く理由を求められても（403 は差し替え）、理由の窓は1つで、選ぶと両方が出る

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/11-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/11-01-last-1920x1080.png)

## PS\-V6・HZ\-560：受付一覧の「処方箋の対応：N件」は自動の読み直しで増え、読めなければそう出る。自動では件数の口だけを呼んで一覧の閲覧の記録（prescription.slip\_attention\_viewed）を積まず、画面の無操作のロックもかかる。対応待ちを人が開くとその記録が1行積まれる（サーバーの無操作の時刻と、ほかの操作の監査の行は見ていない）

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/12-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/12-01-last-1920x1080.png)

## PS\-V20・HZ\-561（前の日の受付は通し試験で作れないので、8.1 の応答の印と日付だけを差し替える）：1366×660 と 1366×768 で、初めて刷る注意とチェックが窓を開いた直後にスクロールせずに見え、チェックするまで刷れない

### 1. 最後の画面

1366×768

![last 1366×768](flows/prescription-slips-remaining/13-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/prescription-slips-remaining/13-01-last-1920x1080.png)

