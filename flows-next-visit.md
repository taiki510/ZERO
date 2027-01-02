# アプリの流れ：next-visit（web/e2e/next-visit.e2e.ts）

[撮影集の入口へ戻る](README.md)

## CASE\-01 の場面6・11・REQ\-512・REQ\-513・K\-09：医師が目安を保存すると、医事職員が受付一覧から、目安の日・診療科・担当医を入れ直さずにその患者の予約を取れる。手数は目標（5 ／ 1）以内（欄を移る Tab は入力の側に数える）

### 1. guide\-editing

1366×768

![guide\-editing 1366×768](flows/next-visit/01-01-guide-editing-1366x768.png)

1920×1080

![guide\-editing 1920×1080](flows/next-visit/01-01-guide-editing-1920x1080.png)

### 2. guide\-saved

1366×768

![guide\-saved 1366×768](flows/next-visit/01-02-guide-saved-1366x768.png)

1920×1080

![guide\-saved 1920×1080](flows/next-visit/01-02-guide-saved-1920x1080.png)

### 3. reception\-guide

1366×768

![reception\-guide 1366×768](flows/next-visit/01-03-reception-guide-1366x768.png)

1920×1080

![reception\-guide 1920×1080](flows/next-visit/01-03-reception-guide-1920x1080.png)

### 4. booking\-from\-guide

1366×768

![booking\-from\-guide 1366×768](flows/next-visit/01-04-booking-from-guide-1366x768.png)

1920×1080

![booking\-from\-guide 1920×1080](flows/next-visit/01-04-booking-from-guide-1920x1080.png)

### 5. booked

1366×768

![booked 1366×768](flows/next-visit/01-05-booked-1366x768.png)

1920×1080

![booked 1920×1080](flows/next-visit/01-05-booked-1920x1080.png)

## 14.9・HZ\-553：見出しの行が折れ、前の目安（2行）もある 1366×660 の診察画面で、決め方を選ぶと、決め方・数・メモ・［目安を保存する］が、面の区画を手で送らずに一緒に見える。決め方を選ぶ前は、前の目安とその効き方の文が、保存した後は、知らせと目安・次の予約の2行が見える

### 1. 最後の画面

1366×768

![last 1366×768](flows/next-visit/02-01-last-1366x768.png)

## UI\-6\-2・UI\-7\-6・HZ\-580：1366×768 で、目安の保存の結果が分からないとき・ほかの職員が先に変えていたとき・値が範囲の外のときに、知らせの全体と次に押すボタンが、面の区画を手で送らずに一緒に見え、フォーカスが失われない。取り除いた後は、効き方の文と［目安を記録する］が見える

### 1. guide\-unknown\-768

1366×768

![guide\-unknown\-768 1366×768](flows/next-visit/03-01-guide-unknown-768-1366x768.png)

1920×1080

![guide\-unknown\-768 1920×1080](flows/next-visit/03-01-guide-unknown-768-1920x1080.png)

### 2. guide\-changed\-768

1366×768

![guide\-changed\-768 1366×768](flows/next-visit/03-02-guide-changed-768-1366x768.png)

1920×1080

![guide\-changed\-768 1920×1080](flows/next-visit/03-02-guide-changed-768-1920x1080.png)

## UI\-6\-2・UI\-7\-6・HZ\-580：1366×660 で、目安の保存の結果が分からないとき・ほかの職員が先に変えていたとき・値が範囲の外のときに、知らせの全体と次に押すボタンが、面の区画を手で送らずに一緒に見え、フォーカスが失われない。取り除いた後は、効き方の文と［目安を記録する］が見える

### 1. guide\-unknown\-660

1366×768

![guide\-unknown\-660 1366×768](flows/next-visit/04-01-guide-unknown-660-1366x768.png)

1920×1080

![guide\-unknown\-660 1920×1080](flows/next-visit/04-01-guide-unknown-660-1920x1080.png)

### 2. guide\-changed\-660

1366×768

![guide\-changed\-660 1366×768](flows/next-visit/04-02-guide-changed-660-1366x768.png)

1920×1080

![guide\-changed\-660 1920×1080](flows/next-visit/04-02-guide-changed-660-1920x1080.png)

## V\-07・UI\-7\-1：4欄に長い下書きがあり、次回の目安が未記録の記録の確定の窓で、1366×768 でも 1366×660 でも、開いた直後・中身をキーボードで最後まで送った後・確定中・結果が分からないときに、対象の患者（患者ID・氏名・生年月日と年齢）・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見え、中身の区画だけがスクロールする

### 1. finalize\-none

1366×768

![finalize\-none 1366×768](flows/next-visit/05-01-finalize-none-1366x768.png)

1920×1080

![finalize\-none 1920×1080](flows/next-visit/05-01-finalize-none-1920x1080.png)

### 2. finalize\-none\-unknown

1366×768

![finalize\-none\-unknown 1366×768](flows/next-visit/05-02-finalize-none-unknown-1366x768.png)

1920×1080

![finalize\-none\-unknown 1920×1080](flows/next-visit/05-02-finalize-none-unknown-1920x1080.png)

## V\-07・UI\-7\-1：4欄に長い下書きがあり、次回の目安が入力中の記録の確定の窓で、1366×768 でも 1366×660 でも、開いた直後・中身をキーボードで最後まで送った後・確定中・結果が分からないときに、対象の患者（患者ID・氏名・生年月日と年齢）・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見え、中身の区画だけがスクロールする

### 1. finalize\-editing

1366×768

![finalize\-editing 1366×768](flows/next-visit/06-01-finalize-editing-1366x768.png)

1920×1080

![finalize\-editing 1920×1080](flows/next-visit/06-01-finalize-editing-1920x1080.png)

### 2. finalize\-editing\-unknown

1366×768

![finalize\-editing\-unknown 1366×768](flows/next-visit/06-02-finalize-editing-unknown-1366x768.png)

1920×1080

![finalize\-editing\-unknown 1920×1080](flows/next-visit/06-02-finalize-editing-unknown-1920x1080.png)

## V\-07・UI\-7\-1：4欄に長い下書きがあり、次回の目安が保存済みの記録の確定の窓で、1366×768 でも 1366×660 でも、開いた直後・中身をキーボードで最後まで送った後・確定中・結果が分からないときに、対象の患者（患者ID・氏名・生年月日と年齢）・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見え、中身の区画だけがスクロールする

### 1. finalize\-saved

1366×768

![finalize\-saved 1366×768](flows/next-visit/07-01-finalize-saved-1366x768.png)

1920×1080

![finalize\-saved 1920×1080](flows/next-visit/07-01-finalize-saved-1920x1080.png)

### 2. finalize\-saved\-unknown

1366×768

![finalize\-saved\-unknown 1366×768](flows/next-visit/07-02-finalize-saved-unknown-1366x768.png)

1920×1080

![finalize\-saved\-unknown 1920×1080](flows/next-visit/07-02-finalize-saved-unknown-1920x1080.png)

## V\-07・UI\-7\-1：4欄に長い下書きがあり、訂正の理由が1行で、次回の目安が入力中の訂正の確定の窓でも、1366×768 と 1366×660 で、同じ4つの時点に、対象の患者・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見える。訂正の理由は中身の区画で全文を読める

### 1. correction\-short

1366×768

![correction\-short 1366×768](flows/next-visit/08-01-correction-short-1366x768.png)

1920×1080

![correction\-short 1920×1080](flows/next-visit/08-01-correction-short-1920x1080.png)

### 2. correction\-short\-unknown

1366×768

![correction\-short\-unknown 1366×768](flows/next-visit/08-02-correction-short-unknown-1366x768.png)

1920×1080

![correction\-short\-unknown 1920×1080](flows/next-visit/08-02-correction-short-unknown-1920x1080.png)

## V\-07・UI\-7\-1：4欄に長い下書きがあり、訂正の理由が上限の500文字で、患者の行が2行に折れる長い氏名で、次回の目安が入力中の訂正の確定の窓でも、1366×768 と 1366×660 で、同じ4つの時点に、対象の患者・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見える。訂正の理由は中身の区画で全文を読める

### 1. correction\-long

1366×768

![correction\-long 1366×768](flows/next-visit/09-01-correction-long-1366x768.png)

1920×1080

![correction\-long 1920×1080](flows/next-visit/09-01-correction-long-1920x1080.png)

### 2. correction\-long\-unknown

1366×768

![correction\-long\-unknown 1366×768](flows/next-visit/09-02-correction-long-unknown-1366x768.png)

1920×1080

![correction\-long\-unknown 1920×1080](flows/next-visit/09-02-correction-long-unknown-1920x1080.png)

## REQ\-605 の5・HZ\-010・HZ\-551・HZ\-554：予約を取り消すと、その患者が「次回の目安・予約なし」の一覧に「予約を取り消した」で載り、一覧から取り直すと消える。同じ読みの別の患者は「予約を取らなかった」のまま残る

### 1. unbooked\-list

1366×768

![unbooked\-list 1366×768](flows/next-visit/10-01-unbooked-list-1366x768.png)

1920×1080

![unbooked\-list 1920×1080](flows/next-visit/10-01-unbooked-list-1920x1080.png)

## \#1600・K\-09：1366×768・短い氏名 で、受付一覧の［次の予約を取る］から開いた直後に、［予約する］と［やめる］が、面を送らずに全部見える（聞いた生年月日・同一人物の疑いの印・長いメモのある患者）。欄へ移った先と欄の下の文は、下に留めた操作の行に隠れない（生年月日が合わないとき、同じ日の予約の知らせが出ているときの Tab・Shift\+Tab を含む）

### 1. booking\-open\-768

1366×768

![booking\-open\-768 1366×768](flows/next-visit/11-01-booking-open-768-1366x768.png)

1920×1080

![booking\-open\-768 1920×1080](flows/next-visit/11-01-booking-open-768-1920x1080.png)

## \#1600・K\-09：1366×660・短い氏名 で、受付一覧の［次の予約を取る］から開いた直後に、［予約する］と［やめる］が、面を送らずに全部見える（聞いた生年月日・同一人物の疑いの印・長いメモのある患者）。欄へ移った先と欄の下の文は、下に留めた操作の行に隠れない（生年月日が合わないとき、同じ日の予約の知らせが出ているときの Tab・Shift\+Tab を含む）

### 1. booking\-open\-660

1366×768

![booking\-open\-660 1366×768](flows/next-visit/12-01-booking-open-660-1366x768.png)

1920×1080

![booking\-open\-660 1920×1080](flows/next-visit/12-01-booking-open-660-1920x1080.png)

## \#1600・K\-09：1366×768・22字の氏名 で、受付一覧の［次の予約を取る］から開いた直後に、［予約する］と［やめる］が、面を送らずに全部見える（聞いた生年月日・同一人物の疑いの印・長いメモのある患者）。欄へ移った先と欄の下の文は、下に留めた操作の行に隠れない（生年月日が合わないとき、同じ日の予約の知らせが出ているときの Tab・Shift\+Tab を含む）

### 1. 最後の画面

大きさの上限に収めるため省きました。

## \#1600・K\-09：1366×660・22字の氏名 で、受付一覧の［次の予約を取る］から開いた直後に、［予約する］と［やめる］が、面を送らずに全部見える（聞いた生年月日・同一人物の疑いの印・長いメモのある患者）。欄へ移った先と欄の下の文は、下に留めた操作の行に隠れない（生年月日が合わないとき、同じ日の予約の知らせが出ているときの Tab・Shift\+Tab を含む）

### 1. 最後の画面

大きさの上限に収めるため省きました。

## HZ\-550：目安の受付の患者と予約の患者が違うと、サーバーが断ってどちらの患者にも予約を作らず、画面は予約していないことを出して入力も送信も止める

### 1. 最後の画面

大きさの上限に収めるため省きました。

