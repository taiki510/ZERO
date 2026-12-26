# アプリの流れ：flow（web/e2e/flow.e2e.ts）

[撮影集の入口へ戻る](README.md)

## M2.5 一本の流れ：患者を探して選び→受付→診察→SOAPの下書き→確定→送信→受理（医事職員と医師）

### 1. login

1366×768

![login 1366×768](flows/flow/01-01-login-1366x768.png)

1920×1080

![login 1920×1080](flows/flow/01-01-login-1920x1080.png)

### 2. patient\-search

1366×768

![patient\-search 1366×768](flows/flow/01-02-patient-search-1366x768.png)

1920×1080

![patient\-search 1920×1080](flows/flow/01-02-patient-search-1920x1080.png)

### 3. reception\-create

1366×768

![reception\-create 1366×768](flows/flow/01-03-reception-create-1366x768.png)

1920×1080

![reception\-create 1920×1080](flows/flow/01-03-reception-create-1920x1080.png)

### 4. reception\-done

1366×768

![reception\-done 1366×768](flows/flow/01-04-reception-done-1366x768.png)

1920×1080

![reception\-done 1920×1080](flows/flow/01-04-reception-done-1920x1080.png)

### 5. reception\-list

1366×768

![reception\-list 1366×768](flows/flow/01-05-reception-list-1366x768.png)

1920×1080

![reception\-list 1920×1080](flows/flow/01-05-reception-list-1920x1080.png)

### 6. exam\-started

1366×768

![exam\-started 1366×768](flows/flow/01-06-exam-started-1366x768.png)

1920×1080

![exam\-started 1920×1080](flows/flow/01-06-exam-started-1920x1080.png)

### 7. soap\-draft\-saved

1366×768

![soap\-draft\-saved 1366×768](flows/flow/01-07-soap-draft-saved-1366x768.png)

1920×1080

![soap\-draft\-saved 1920×1080](flows/flow/01-07-soap-draft-saved-1920x1080.png)

### 8. record\-confirm\-dialog

1366×768

![record\-confirm\-dialog 1366×768](flows/flow/01-08-record-confirm-dialog-1366x768.png)

1920×1080

![record\-confirm\-dialog 1920×1080](flows/flow/01-08-record-confirm-dialog-1920x1080.png)

### 9. record\-confirmed

1366×768

![record\-confirmed 1366×768](flows/flow/01-09-record-confirmed-1366x768.png)

1920×1080

![record\-confirmed 1920×1080](flows/flow/01-09-record-confirmed-1920x1080.png)

### 10. billing\-link\-dialog

1366×768

![billing\-link\-dialog 1366×768](flows/flow/01-10-billing-link-dialog-1366x768.png)

1920×1080

![billing\-link\-dialog 1920×1080](flows/flow/01-10-billing-link-dialog-1920x1080.png)

### 11. billing\-send\-dialog

1366×768

![billing\-send\-dialog 1366×768](flows/flow/01-11-billing-send-dialog-1366x768.png)

1920×1080

![billing\-send\-dialog 1920×1080](flows/flow/01-11-billing-send-dialog-1920x1080.png)

### 12. billing\-accepted

1366×768

![billing\-accepted 1366×768](flows/flow/01-12-billing-accepted-1366x768.png)

1920×1080

![billing\-accepted 1920×1080](flows/flow/01-12-billing-accepted-1920x1080.png)

### 13. reception\-list\-after\-billing

1366×768

![reception\-list\-after\-billing 1366×768](flows/flow/01-13-reception-list-after-billing-1366x768.png)

1920×1080

![reception\-list\-after\-billing 1920×1080](flows/flow/01-13-reception-list-after-billing-1920x1080.png)

## REQ\-503：相手が「不明」を返す流れ：送信が不明→照会も不明→もう一度の照会で受理。二重に登録しない

### 1. 最後の画面

1366×768

![last 1366×768](flows/flow/02-01-last-1366x768.png)

1920×1080

![last 1920×1080](flows/flow/02-01-last-1920x1080.png)

