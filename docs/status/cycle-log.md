# サイクルの記録

PMの定例サイクルごとに1行追記する。「実行」の欄は、起動時に伝えられた実行方法（なければ「対話」）を書く。費用と所要時間はPMには分からないので、起動スクリプトが記録する `docs/status/run-costs.md` を見る。

| 日時 | 実行 | 取り込んだPR | 起動した担当 | 新しい判断待ち | 費用 | 止まった理由・メモ |
| --- | --- | --- | --- | --- | --- | --- |
| 2026-12-01 | ヘッドレス（初回。記録時は誤って「対話」と書いた） | #1（Dependabot）、#15（#12 サポート期限） | devops、developer（#13）、researcher×4（#5・#6・#7・#9） | #16 | run-costs.md（約18ドル） | 起動数の上限6に達したため、PR #14・#18・#20・#21・#22 のレビューは次のサイクルへ |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #14（#13）、#21（#5）、#22（#7） | code-reviewer、clinical-safety-reviewer×2、architect×3、researcher×2（#18・#20 の修正） | なし（#21 の確認事項は次周で積む） | run-costs.md | #18・#20 は要修正、修正をプッシュ済みで再レビューは次の周（起動数の上限のため） |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #18（#9）、#20（#6） | clinical-safety-reviewer×2、developer（#31、実装できず）、devops×2（#17・#19）、researcher（#11） | なし | run-costs.md | 起動数の上限6に達した。#32・#33・#34 のレビューは次の周。#31 は devops へ回す |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #34（#11）、#33（#17） | code-reviewer×2、security-reviewer×2、architect、devops（#31） | なし（#11 の確認事項は M1 の一覧へ） | run-costs.md | #32 は承認済みだが #33 との衝突で取り込めず、次の周で devops が解消。#35・#36 を作成。lessons に関門の検査の抜けを追記 |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #32（#19）、#37（#31） | devops（#32 の衝突解消）、code-reviewer、security-reviewer（#37） | なし | run-costs.md | 進行中のPRなし。#37 の推奨指摘は新チケットに起こした。次は #36・#35 |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | devops×2（#36、#42 の修正）、analyst×2（#8・#10）、code-reviewer、security-reviewer（#42） | なし（#8 の確認事項7件、#10 の Q-09・10・12 は M1 の一覧へ） | run-costs.md | 起動数の上限6に達した。#42 は修正済みで再レビュー待ち。#43・#44 は臨床安全と設計のレビュー待ち。#40 はオーナー作成のため触らない |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | code-reviewer、security-reviewer（#42）、clinical-safety-reviewer×2、architect×2（#43・#44） | なし（#44 の確認事項6件は M1 の一覧へ） | run-costs.md | #42 は code が要修正（PR本文のみ）、#43・#44 は要修正。起動数の上限6に達したため修正の担当は次の周 |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #42（#36） | devops（#42）、analyst×2（#43・#44）、code-reviewer・security-reviewer（#42）、clinical-safety-reviewer・architect（#43） | なし | run-costs.md | #43 は臨床安全が要修正（1点）、#44 は修正中。起動数の上限に達した。#46・#47 を起票。作業コピー2つに未コミットの変更が残り消せていない |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #43（#8）、#44（#10） | analyst（M1 確認事項の一覧）、devops×2（#35・#46） | なし（一覧のPRで起票案が出る） | run-costs.md | #43・#44 の再レビューは承認。#44 は古い比較元で gate-guard が落ちたためブランチを更新して通した。作業コピー4つが staged の変更で消せていない |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #48（#46）、#49（#35） | code-reviewer×2、security-reviewer×2、clinical-safety-reviewer、architect（#51） | なし | run-costs.md | #51 は設計が要修正（設定の持ち方のチケット不足、T-10 の先行に T-02）。起動数の上限6に達したため修正は次の周。推奨指摘は #53 に起票。作業コピーの一部は消せず残っている |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | analyst（#51 の修正）、devops×2（#53・#38） | なし | run-costs.md | 3人とも約1.5時間たってもコミット・PRが出ず、待ち切れずに終えた。次の周で確認して起動し直す |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | #51、#54（#53）、#55（#38） | devops×3（#54 修正2回・#55）、analyst（起票）、code-reviewer・security-reviewer（#54×3回・#55×2回）、architect（#51） | 判断待ち22件（#56〜#77）、M2チケット16件（#78〜#93）、#94、#95 | run-costs.md | #54 は4往復で取り込んだ（最後は本文と限界の記述のみ）。作業コピーの一部は消せず残っている |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | architect×4（#78〜#81）、devops（#94） | なし | run-costs.md | PR #96〜#100 が出た。起動数の上限6に近く、リスクAの3者レビュー（12件）は次の周。ADR 0012 の番号が4件で重なる（取り込む順に振り直す）。作業コピーの一部は残っている |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | code-reviewer×2、security-reviewer×2、clinical-safety-reviewer×2（#96・#97） | 判断待ち1件（#96 の閲覧 fail-closed と NFR-045） | run-costs.md | #96・#97 は3者とも要修正。次の周で architect に直させる。CIの結果はトークン権限不足で読めなかった |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | architect×2（#96・#97 修正）、code-reviewer×2・security-reviewer・clinical-safety-reviewer（#98、#100） | なし | run-costs.md | #96・#97 は修正済みで再レビュー待ち。#98・#100 は要修正。#99 は次の周。CIの結果は権限不足で読めない |
| 2026-12-01 | ヘッドレス（scripts/pm-cycle.sh） | なし | architect×2（#98・#96 修正）、devops（#100 修正）、code・security・clinical-safety（#96 再レビュー） | なし | run-costs.md | #96 は code・security 承認、clinical-safety 要修正→修正済み。#98・#100 も修正済みで再レビュー待ち。起動数の上限6に達した。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #100 | code・security・clinical-safety（#96・#98・#100 再レビュー）、architect×2（#96・#98 修正） | なし | run-costs.md | #100 取り込み。#96・#98 は要修正→修正済み。#97・#99 は次の周。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #96 | clinical-safety（#96）、security（#98）、code・security・clinical-safety（#97）、code（#99） | なし | run-costs.md | #96 取り込み。#98 は3者承認（ADR番号の振り直し待ち）。#97・#99 は code が要修正。起動数の上限6に達した。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #98 | architect×3（#97・#98・#99）、code・security・clinical-safety（#97 再レビュー） | なし | run-costs.md | #98 取り込み。#97 は臨床・セキュリティ承認、コード要修正→修正済み。#99 修正済み。起動数の上限6に達した。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #97、#99 | code×2・security・clinical-safety（#97・#99 再レビュー） | なし | run-costs.md | #97・#99 は承認。#99 は main との衝突を解消して取り込んだ。設計PR4件が完了、次は M2 の実装。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | なし | qa（#82）、devops（#95）、code・security（#103）、code（#102 ×2） | なし | run-costs.md | #102・#103 は要修正→修正中。使用量の5時間枠で区切った。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | なし | code（#102）、code・security（#103）の再レビュー、qa（#102 修正）、devops（#103 修正） | なし | run-costs.md | #102 は3回目の要修正→修正済み（往復4回目、次は再レビュー、直らなければ引き取る）。#103 は3回目の要修正（行継続・`$(` の入れ子）→修正済み。どちらも再レビュー待ち。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #82 → PR #104、#95 → #103 修正 | code（#102）、code・security（#103）、developer（#82、opus）、devops（#103 修正） | なし | run-costs.md | #102 はコード承認（#104 に含めて取り込む）。#103 は4回目の要修正→修正済み、再レビュー待ち。#104 は Gate guard 検知（#102 の pragma 3か所）でレビュー待ち。起動数の上限で区切った。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #103（#95）、#104（#82）を取り込み | code・security（#103 ×2回）、code・security・clinical-safety（#104）と差分の再レビュー、devops（#103 修正）、developer（#82 修正、opus） | #107・#108 | run-costs.md | #102 は #104 に含まれ閉じた。#104 は臨床安全の必須（ChangeTracker）を直して承認。T-02a・T-02b は #105・#106 に起票済み。CIの結果は権限不足で読めない（gh run で確認） |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #106（PR #110）を取り込み | devops（#106）、developer（#105 opus、#93 opus）、qa（#93）、code・security（#110） | なし | run-costs.md | #109 は #111 に含めて閉じた。#111・#112 は起動数の上限でレビュー未起動（次の周）。#113 を起票。CIの結果は gh run で確認 |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | なし | code・security・clinical-safety（#111、#112 各1回） | なし | run-costs.md | #111・#112 とも要修正（#112 の clinical は承認）。起動数の上限で修正は次の周。CIの結果は権限不足で読めない |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #111（#93） | developer（#111・#112 修正、opus）、qa（#105 の独立の受入試験）、code・security・clinical-safety（#111 再レビュー） | なし | run-costs.md | #111 は全員承認で取り込み。#112 は修正済み・再レビュー待ち（起動数の上限）。#112 の Gate guard は qa の #pragma で失敗中。#83・#88 に申し送りをコメント |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #112（#105） | code・security・clinical-safety（#112 再再レビュー）、qa（#112 の修正、#83 の受入テスト先行） | なし | run-costs.md | #112 の Gate guard は古い失敗をラベルで再実行し通過。#83 は PR #115（ドラフト）に受入テストがそろい、developer は次の周（起動数の上限） |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #118（#116 main のCI修復） | devops（#116）、developer（#83、opus）、code・security（#118） | なし | run-costs.md | #83 は PR #115 に実装がそろいレビュー待ち。使用量（5時間枠）で区切りレビューは次の周。残った作業コピーは未コミットの変更があれば `--force` なしで残す |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | #115（#83）、#40 | devops（#115 に main 取り込み）、code・security（#40）、code・security・clinical-safety（#115） | なし | run-costs.md | #115・#40 とも全レビューが要修正。修正は次の周（起動数の上限）。#115 は main 取り込み後CI成功 |
| 2026-12-02 | ヘッドレス（scripts/pm-cycle.sh） | なし | developer（#115 修正、opus）、devops（#40 修正） | #121 | run-costs.md | #85・#86・#84 に受入条件追記、#120 起票。修正の結果は次の周で確認 |
