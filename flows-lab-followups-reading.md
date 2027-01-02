# アプリの流れ：lab-followups-reading（web/e2e/lab-followups-reading.e2e.ts）

[撮影集の入口へ戻る](README.md)

## HZ\-573・HZ\-579（PR \#1090 の臨床安全 S1・画面 U1・U3・コード M1）：医師・1366×768 と 1366×660・8項目の報告で、メモ500字の指示3件と取り込めていない訂正があっても全項目の値と囲みがスクロールで読める（診察画面と検査結果の画面）。確認し直す窓を開いた直後に、対応の件数と患者に伝えた件数が見える。端末の時計が90秒進んでいても「いま説明した」を記録できる

### 1. reconfirm\-768

1366×768

![reconfirm\-768 1366×768](flows/lab-followups-reading/01-01-reconfirm-768-1366x768.png)

1920×1080

![reconfirm\-768 1920×1080](flows/lab-followups-reading/01-01-reconfirm-768-1920x1080.png)

### 2. reconfirm\-660

1366×768

![reconfirm\-660 1366×768](flows/lab-followups-reading/01-02-reconfirm-660-1366x768.png)

1920×1080

![reconfirm\-660 1920×1080](flows/lab-followups-reading/01-02-reconfirm-660-1920x1080.png)

### 3. explained

1366×768

![explained 1366×768](flows/lab-followups-reading/01-03-explained-1366x768.png)

1920×1080

![explained 1920×1080](flows/lab-followups-reading/01-03-explained-1920x1080.png)

## FS\-7・UI\-7\-6（PR \#1090 の画面 U2・U5）：看護師・キーボード。連絡の試みと［見たと記録する］が通信で切れても、日時で断られても、前の記録の後の読み直しが［見たと記録する］の送信中に終わっても、フォーカスは押したボタンに残り、続けて Enter で送り直せる

### 1. 最後の画面

1366×768

![last 1366×768](flows/lab-followups-reading/02-01-last-1366x768.png)

## \#777・VD\-5\-16（PR \#1525 の画面 U1）：看護師・1366×660・768・1920×1080。連絡の試みの日付と時刻に誤りの文が出ても出なくても、「方法」「結果」「メモ」と［連絡の試みを記録する］［対応済みにする］が動かず、「方法」の右端は「メモ」にそろう

### 1. 最後の画面

1366×768

![last 1366×768](flows/lab-followups-reading/03-01-last-1366x768.png)

## V\-12・K\-13（診察中・氏名が短い・緊急の印のある報告1件だけ）：医師・1366×768 と 1366×660・下書きなしと下書きあり。検査結果のタブを開いた直後に、件数の行と［受診時に説明したと記録する］の全体が見える

### 1. consult

1366×768

![consult 1366×768](flows/lab-followups-reading/04-01-consult-1366x768.png)

1920×1080

![consult 1920×1080](flows/lab-followups-reading/04-01-consult-1920x1080.png)

## V\-12・K\-13（診察中・氏名が長い・報告5件（未確認4件）・メモ500字の指示3件・取り込めていない訂正の囲みだけ）：医師・1366×768 と 1366×660・下書きなしと下書きあり。件数の行が見え、［採取 …］を1回押すと、別の報告が開いていても、もう開いていて下へ送られていても、［受診時に説明したと記録する］の全体と、その種類・状態が見え、フォーカスが対応の欄に移る

### 1. consult\-jump

1366×768

![consult\-jump 1366×768](flows/lab-followups-reading/05-01-consult-jump-1366x768.png)

1920×1080

![consult\-jump 1920×1080](flows/lab-followups-reading/05-01-consult-jump-1920x1080.png)

## V\-12（診察中・同じ検体の取消を医師がまだ確かめていない。\#1169・HZ\-572）：医師・1366×768 と 1366×660・下書きなしと下書きあり。氏名が短い報告1件と、氏名が長い・報告5件・メモ500字の指示3件・取り込めていない訂正ありの両方で、［採取 …］を1回押すと、押せない［受診時に説明したと記録する］の全体と、理由の文の全部と、状態の印が見える

### 1. consult\-doubt

1366×768

![consult\-doubt 1366×768](flows/lab-followups-reading/06-01-consult-doubt-1366x768.png)

1920×1080

![consult\-doubt 1920×1080](flows/lab-followups-reading/06-01-consult-doubt-1920x1080.png)

### 2. consult\-doubt\-long

1366×768

![consult\-doubt\-long 1366×768](flows/lab-followups-reading/06-02-consult-doubt-long-1366x768.png)

1920×1080

![consult\-doubt\-long 1920×1080](flows/lab-followups-reading/06-02-consult-doubt-long-1920x1080.png)

