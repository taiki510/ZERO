# アプリの流れ：care-enrollment（web/e2e/care-enrollment.e2e.ts）

[撮影集の入口へ戻る](README.md)

## K\-20・REQ\-801：診察画面から、患者を探し直さず番号も打たずに、開いている患者を台帳に登録できる。手数は目標（3 ／ 1）以内

### 1. care\-enroll

1366×768

![care\-enroll 1366×768](flows/care-enrollment/01-01-care-enroll-1366x768.png)

1920×1080

![care\-enroll 1920×1080](flows/care-enrollment/01-01-care-enroll-1920x1080.png)

### 2. care\-enrolled

1366×768

![care\-enrolled 1366×768](flows/care-enrollment/01-02-care-enrolled-1366x768.png)

1920×1080

![care\-enrolled 1920×1080](flows/care-enrollment/01-02-care-enrolled-1920x1080.png)

## V\-38・UI\-5\-1・HZ\-215：氏名とカナが長く、読みが同じ別の患者がいる患者の登録の窓で、1366×768 でも 1366×660 でも、開いた直後・「登録しています…」の間・「登録できたか分かりません」の間に、氏名・患者ID・生年月日と年齢、似た患者の注意、［やめる］と実行のボタンが見える

### 1. care\-enroll\-similar

1366×768

![care\-enroll\-similar 1366×768](flows/care-enrollment/02-01-care-enroll-similar-1366x768.png)

1920×1080

![care\-enroll\-similar 1920×1080](flows/care-enrollment/02-01-care-enroll-similar-1920x1080.png)

### 2. care\-enroll\-unknown

1366×768

![care\-enroll\-unknown 1366×768](flows/care-enrollment/02-02-care-enroll-unknown-1366x768.png)

1920×1080

![care\-enroll\-unknown 1920×1080](flows/care-enrollment/02-02-care-enroll-unknown-1920x1080.png)

## V\-39・UI\-5\-1：氏名とカナが長い患者で、開いた作業が2種類ある登録を終える窓と、主担当を変える窓で、1366×768 でも 1366×660 でも、開いた直後と「分かりません」の間に、氏名・患者ID・生年月日と年齢、［やめる］と実行のボタンが見える

### 1. care\-end

1366×768

![care\-end 1366×768](flows/care-enrollment/03-01-care-end-1366x768.png)

1920×1080

![care\-end 1920×1080](flows/care-enrollment/03-01-care-end-1920x1080.png)

### 2. care\-primary

1366×768

![care\-primary 1366×768](flows/care-enrollment/03-02-care-primary-1366x768.png)

1920×1080

![care\-primary 1920×1080](flows/care-enrollment/03-02-care-primary-1920x1080.png)

## CE\-5・UI\-5\-4：似た患者がいない患者で［確かめて台帳に登録する］を二度押ししても（100・200ms の間隔、ボタンの中央と両端、1366×768・1920×1080）、登録まで進まず、窓が開いたままになる

### 1. 最後の画面

1366×768

![last 1366×768](flows/care-enrollment/04-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/care-enrollment/04-01-last-1920x1080.png)

## CE\-7・HZ\-213：登録した後に生年月日を訂正すると、抽出をしなくても、次に基本情報を開いたときに「台帳の要確認」と登録し直しの案内が出る。終えると「対象ではありません」と案内が残り、登録し直すと消える

### 1. care\-needs\-check

1366×768

![care\-needs\-check 1366×768](flows/care-enrollment/05-01-care-needs-check-1366x768.png)

1920×1080

![care\-needs\-check 1920×1080](flows/care-enrollment/05-01-care-needs-check-1920x1080.png)

