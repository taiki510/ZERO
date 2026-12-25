【テスト担当への頼み】受入テストの場面の直しの案（開発担当。中身の変更になるので、私はコミットしていません）

このPRのコミットのままでは、受入テスト9件が場面の作り方で落ちます。下の案を手元だけで入れて流すと9件とも通り、確かめた後に元へ戻しました。期待する結果（何を確かめるか）は変えていません。採るかどうかと書き方は、テスト担当が決めてください。

**1. `Issue550PrintBase.LinkAgainAsync`**（J8、DOC-29 の種 55010・550100・5501000）
同じ患者の、同じ採取日の別の報告に取消があると、それを知らせずに結び付けた依頼は 409 `same-specimen-unlinks-changed` になります（#1133）。知らせてから結び付ける、既にある補助に替えます。

```diff
-        AssertSuccess(await LinkNoOrderAsync(w.Q.C, report, patientId ?? w.P1, expectedLinkNo: linkNo, reason: "結び直し（試験の理由）"));
+        AssertSuccess(await LinkSeeingUnlinksAsync(w.Q.C.S.Clerk, report, patientId ?? w.P1, await DemographicsVersionOfAsync(w.Q.C.S.Clerk, patientId ?? w.P1), linkNo, null, w.Q.C.S.PhysicianStaff.StaffId, "結び直し（試験の理由）"));
```

**2. `Issue550PrintOrderTests` の `Op.Acknowledge`**（DOC-29 の種 5501）
結び付けを取り消した値には、取り込めていない訂正の知らせが出ません（6.7）。確かめるものがない文書を選ばないようにします。

```diff
-            case Op.Acknowledge when versions.Where(v => … && v.Lab?.Blocked is { } b && !v.Acknowledged.Contains(b)).ToList() …
+            case Op.Acknowledge when versions.Where(v => … && v.Lab is { Linked: true, Blocked: { } b } && !v.Acknowledged.Contains(b)).ToList() …
```

**3. `Issue550PrintDatabaseTests.DOC26_HZ103_…`**
所有者の TRUNCATE が、同じ試験の `app`・`foreign` の開いたままのトランザクションのロックを待ち、2分で時間切れになります。所有者の DELETE・TRUNCATE の前に2つを閉じます。

```diff
+        await app.DisposeAsync();
+        await foreign.DisposeAsync();
         foreach (var table in OutputTables)
```

**4. `Issue550PrintExportTests` の細工の2つの試験**（`DOC27_HZ308_K1_K3_K7_…`・`DOC27_K5_…`）
断られた取り込みは、取り込み先に無効の医療機関を残します。同じ取り込み先に2つ目からの細工を入れると、どれも `tenant.already_exists` で断られるので、**1つ目のほかは、名乗っている規則を確かめていません**（別の医療機関の ID と見つからない ID の理由が同じ、という照らしも同じ）。落ちているのは最後の「直していない書き出しが入る」だけですが、直すべきなのは途中の全部です。

```diff
-            return await RefusedAsync(target, w, copy, what, secrets);
+            return await RefusedAsync(await NewTargetAsync(), w, copy, what, secrets);
```

（`DOC27_K5_…` の `RefusedAsync(target, w, wrong, …)` も同じ）

**5. `Issue550PrintExportTests.DOC27_HZ308_K1_K3_…`（往復）**
- 職種の変更の時刻は試験の固定の時計（2026-12-02）で、印刷・患者の登録は DB の `now()` で入るので、変更が先になります。#609 の `PB8_…` と同じように、変更の時刻を DB の今にそろえます
- `ShiftServiceDateAsync(w.E2, -1)` で診療日だけをずらした受付が、受付の取り込みの規則 `reception.service_date_mismatch` に当たります。書き出す前に元へ戻します（交付が受付なしで記録された事実は残ります）

```diff
+            await ExecAdminAsync("UPDATE access.staff_role_change SET changed_at = now() WHERE id = (SELECT max(id) FROM access.staff_role_change WHERE staff_id = @n)", ("n", staff));
 …
+        await ShiftServiceDateAsync(w.E2, 1);
         var folder = await ExportOkAsync(w);
```

**ほかに見てほしい点**
- `Issue550PrintRoleAuditTests` の SQL の列 `seq` を、監査の表の実際の列 `chain_seq` に合わせました（コミット済み。名前の合わせ込みとして扱いました）
- `DOC06_K5_…` の「400 の応答に 138 が出ない」は部分一致なので、応答に入る出所の ID にたまたま 138 が含まれると落ちます
