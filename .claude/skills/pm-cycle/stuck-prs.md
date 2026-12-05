# 止まっているPRと、取り込みの検査が止めたとき（PMの定例サイクルの手順2・6）

何周も動かないPRがあるとき、`NEXT_CYCLE=idle` にする前、`check-merge-ready.sh` が「取り込んでよい」以外を返したときに読む（#231 で `SKILL.md` の手順2の「止まっているPRを自分で解く」と手順6の1の一部をここへ移した。中身は変えていない）。検査そのものの振る舞いは `docs/process/gate-details.md` にある。

## 止まっているPRを自分で解く

「CIの結果待ち」「ラベル待ち」「承認待ち」に見えて何周も動かないPRは、止まっている理由を確かめて、PMが自分で解く（#174）。CIの再実行、main の取り込み、ラベルの付け直し、レビュー担当の起動し直しはPMの仕事で、オーナーに頼まない。

下書き（draft）のPRは除く（下書きのPRには触らない。`SKILL.md` の手順2の最後の段落）。それ以外のPRごとに、まず次を見る。

```
gh pr view <番号> --json mergeable,mergeStateStatus,headRefOid,headRefName,isDraft,labels
gh run list --branch <headRefName> --limit 10 --json databaseId,headSha,workflowName,status,conclusion,createdAt
```

- `mergeable` が `UNKNOWN` のときは、GitHub がまだ計算していないだけのことが多い。数秒おいてもう一度問い合わせる。
- エージェントのトークンでは検査（check run）を読めないので、CIの状態はワークフローの実行（`gh run list`）で見る。PRの先端（`headRefOid`）と同じ `headSha` の実行だけを数える。
- `Gate guard` と `Secrets` はすべてのPRで、`CI` は `docs/` と `.md` 以外に触るPRで動く。文書だけのPRに `CI` がないのは止まっているのではない。

| 止まっている様子 | 確かめること | すること |
| --- | --- | --- |
| 先端のコミットにCIが付かない（実行がない） | `mergeable` | `CONFLICTING`（`mergeStateStatus` が `DIRTY`）なら、main と衝突している。衝突したPRでは GitHub が `pull_request` のワークフローを動かさない。PRの中身に合う担当（関門のファイルなら `devops`）を起動して衝突を解かせる。衝突の解消は中身のあるコミットなので、解いた後は承認とラベルを下の行のとおりやり直す |
| 同上で、衝突がない | `mergeStateStatus` | `gh pr update-branch <番号>` で main を取り込み直して送る（衝突のない main の取り込みは、承認と `gate-change-approved` を無効にしない）。main に新しいコミットがなく取り込めないときや、送っても動かないときは、`gh pr close <番号>` の後に `gh pr reopen <番号>` で開き直す（開き直しでワークフローが動く。`SKILL.md` の手順6の5の作業コピーの片付けはしない） |
| 実行が `queued` のまま動かない | ほかのブランチの実行も `queued` のままか | 1件だけなら `gh run cancel <ID>` の後に `gh run rerun <ID>`。どのブランチでも長く `queued` なら、仮想マシンのランナーが止まっている。ランナーの起動し直しは仮想マシンの管理者の権限が要り、エージェントにはできないので、`SKILL.md` の手順2の「判断待ちに積むもの」の例外に当たる |
| 実行が `cancelled`、またはコードと関係のない理由（ネットワーク、ランナーの不調）で失敗 | `gh run view <ID> --log-failed` | `gh run rerun <ID>`（失敗したものだけなら `--failed`）。同じ先端のコミットでの再実行は1回まで。再実行で通ったら、落ちたワークフロー・ジョブ・テストの名前をサイクルの記録に書く（不安定なテストを後で見つけるため）。もう一度落ちたら、コードの失敗として扱う。`Gate guard` と `Secrets` の失敗は再実行の対象にしない（関門と秘密情報の検査の結果なので、内容を読んで、`SKILL.md` の手順2の表の「CIが落ちている」か、ラベルの行で扱う）。コードの失敗なら、`SKILL.md` の手順2の表の「CIが落ちている」 |
| 「承認に、最後の中身のあるコミットのハッシュが書かれていない」（承認の対象のハッシュが古い） | `check-merge-ready.sh` の出力 | 同じ役割のレビュー担当を起動し直す（`SKILL.md` の手順5。PR番号とチケット番号だけを渡す） |
| `gate-change-approved` が外れた、または「付けた後にPRの中身が変わった」 | 足したコミットへのコード・セキュリティの承認（ハッシュつき） | 承認がそろっていれば、PMが `gh pr edit <番号> --remove-label gate-change-approved` の後に `--add-label gate-change-approved` で付け直す。そろっていなければ、先に足りない役割のレビュー担当を起動する |
| `owner-approved` がない、または「付けた後に方針の文書が変わった」 | PRが方針の文書（`.claude/hooks/policy-paths.regex`）に触っているか | 触っていれば、オーナーが決めること（方針の文書の変更）なので、判断待ち・週次報告・STATUS でオーナーに知らせる。触っていないのに出るなら検査の不具合なので、`devops` のチケットにする |
| 要修正のまま担当が動いていない、レビューが付いていない | 最後の【レビュー結果】と、その後のコミット | `SKILL.md` の手順2の表のとおり、担当かレビュー担当を起動し直す |

同じPRで、この確かめと手当てを2周続けても動かないときは、試したことと結果をサイクルの記録に書き、`devops` に原因を調べるチケットを作る。オーナーに頼むのは、`SKILL.md` の手順2の「判断待ちに積むもの」に当たるときだけ。

## 取り込みの検査が止めたとき

`.claude/hooks/check-merge-ready.sh <番号>`（`gh pr merge` のフックも同じ）の出力ごとに、次のようにする。

- 「承認に、最後の中身のあるコミットのハッシュが書かれていない」と出たら、同じ役割のレビュー担当をもう一度起動し、そのコミットを見てハッシュを書いた承認をもらう（承認の後に、衝突の解消などのコミットが足されたか、承認にハッシュを書き忘れたため）。
- 「owner-approved がない」と出たら、方針の文書（`docs/process/authority.md`、`.claude/hooks/policy-paths.regex`）の変更なので、取り込まずに判断待ちにする。`owner-approved` ラベルはPMが付けない（オーナーが付ける）。「owner-approved をオーナー（taiki510）が付けていない」と出たら、ラベルを付けたのがオーナーのアカウントでないので、同じく取り込まずに、オーナーに `taiki510` で付け直してもらうよう判断待ちで知らせる（ラベルを外したり付け直したりしない）。
- 「PR に owner-approved ラベルがない（PRが閉じるIssueに付いたラベルは…）」と出たら、Issue に付いた承認は数えないので、オーナーにPRそのものへ付けてもらうよう判断待ちで知らせる。`gate-change-approved` も、PRに付ける。
- 「gate-change-approved（…）の後にPRの中身が変わった」と出たら、ラベルの後にコミットが足された（強制プッシュ、衝突の解消を含む）。足したコミットへのコード・セキュリティの承認（ハッシュつき）を確かめてから、`gh pr edit <番号> --remove-label gate-change-approved` の後に `--add-label gate-change-approved` で付け直す。`owner-approved` は、付けた後に方針の文書以外のコミット（衝突の解消、レビューの指摘の直し）を足しても有効のままなので、足したコミットへのレビューの承認（ハッシュつき）だけをもらえばよい（#173）。「owner-approved（…）の後に方針の文書が変わった」と出たら、PMは外したり付けたりせず、オーナーに確かめて付け直してもらうよう判断待ちで知らせる（`docs/process/workflow.md` の承認のラベルの項）。
- 完了の定義（`docs/process/definition-of-done.md`）の変更は、方針の文書ではなく関門のファイルの変更として扱う。`owner-approved` は要らず、コード・セキュリティの承認を確かめて `gate-change-approved` を付ければ取り込める（#173）。
- 「確かめられない」と出たら、取り込まずにサイクルの記録に書き、次の周に回す。ただし「プッシュの記録の形が想定と違うか、空です」が何周も続くとき、または「付けた時点より前のプッシュの記録がない」と出たときは、GitHub がプッシュの記録を残していない（長く開いているPR）ことがある。そのときは main を取り込むプッシュ（`gh pr update-branch <番号>`）をしてから、承認のラベルを付け直す（`gate-change-approved` はコード・セキュリティの承認を確かめ直して付け直す。`owner-approved` はオーナーに付け直してもらうよう判断待ちで知らせる）。
