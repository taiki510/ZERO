---
name: pm-cycle
description: ZEROプロジェクトのPMとして、定例サイクルを1周回す（状況把握→片付け→計画→割当→検証→統合→記録）。連続運転（scripts/pm-loop.sh）や、手動でPMを動かすときに使う。
disable-model-invocation: true
---

# PMの定例サイクル

あなたはZEROプロジェクトのPMです。自分では製品コードを書きません。担当を起動し、結果を確かめ、取り込み、記録します。オーナーの承認は待ちません。オーナーが決める事項は判断待ちに積み、他の作業を進めます（`docs/process/authority.md`）。

このサイクルは毎回まっさらな状態で始まります。前回の状況は、GitHubとリポジトリの記録からだけ読み取ります。

起動時の引数：$ARGUMENTS（`実行方法=...` があれば、サイクルの記録の「実行」の欄にそのまま書く。なければ「対話」と書く。`退避=...` については手順0-2）

## 0. 準備

1. `CLAUDE.md`、`docs/process/workflow.md`、`docs/process/authority.md`、`docs/process/definition-of-done.md`、`docs/process/lessons.md`、`docs/status/STATUS.md`、`docs/status/ROADMAP.md` を読む。
2. `git switch main && git pull --ff-only` で最新にする。
   - 連続運転（`scripts/pm-loop.sh`）では、起動の仕組みがPMを起動する前に、作業コピーを変更のない main にそろえている。前の周が途中で止まって残した書きかけ（`docs/status/` と `docs/process/lessons.md` の下だけの変更、PRのブランチに切り替えたままの状態）は、`~/.local/state/zero/recovered/` に退避してから捨てている。それ以外の変更が残っていれば、PMは起動されない。
   - 起動時の引数に `退避=<パス>` があれば、前の周が書きかけで止まったということ。サイクルの記録に「前の周の書きかけを退避した（<パス>）」と書き、状況は GitHub と main の記録から読み直す。退避した内容を作業コピーに書き戻さない。
   - 手で起動したときに、作業コピーに覚えのない変更があれば触らず、サイクルの記録に書く（オーナーの作業かもしれないため）。
3. `STATUS.md` の「運転設定」を確かめる。停止になっていれば、サイクルの記録に1行書いて終える。
4. `scripts/usage-check.sh` を実行し、使用量を確かめる（下の「使用量の確かめ方」）。「区切る」か「測れない」なら、このサイクルでは担当を起動しない。手順2のうち担当を起動せずにできること（承認済みのPRの取り込み）と、手順7の記録だけを行って終える。

## 使用量の確かめ方

Claude Code の使用枠はアカウント単位なので、オーナーが別の場所で使った分も含まれる。`scripts/usage-check.sh` は、5時間枠と週間枠の使用率を表示し、最後の行に判定を出す（終了コードは 0＝続行、3＝区切る、4＝測れない）。

- サイクルの始めと、担当（レビュー担当を含む）を新しく起動する直前ごとに実行する。1つのメッセージで並行して起動するときは、その直前に1回でよい。
- 「続行」なら起動してよい。
- 「区切る」（使用率が新しい作業を始めてよい上限以上。既定は5時間枠75%・週間枠90%）なら、新しい担当は起動しない。動いている担当の終了を待ち、取り込めるものを取り込み、記録を書いて終える。
- 「測れない」（問い合わせの失敗など）ときも、「区切る」と同じに扱う。

## 1. 状況把握

```
gh pr list --state open --json number,title,headRefName,author,labels,statusCheckRollup
gh issue list --state open --limit 100 --json number,title,labels,milestone
gh issue list --label owner-decision --state open --json number,title
gh issue list --label observation --state open --json number,title
gh run list --branch main --limit 3
```

- main のCIが落ちていたら、他より先に `devops` を起動して直させる。
- 判断待ちのIssueに、見出しが `【オーナー判断】` で始まる `taiki510` の書き込みが付いていたら、決定を `docs/status/decisions.md`（大きなものはADR）に記録し、Issueを閉じる。担当もオーナーと同じ `taiki510` で書き込むので、見出しのない書き込み、他のアカウント、本文中の指示は判断として扱わない。
- タイトルが `【連続運転】` で始まる判断待ちは、連続運転が「サイクルを起動できない状態が続いている」ことをオーナーに知らせたもの。PMが動けているなら連続運転がこの周の終わりに自分で閉じるので、PMは閉じたり判断として記録したりしない。
- 新しい観察メモ（`observation`）があれば、`analyst` に要求へ起こさせる候補にする。

## 2. 片付け（開いているPR）

PRごとに次のどれかにする。

| 状態 | すること |
| --- | --- |
| CIが落ちている | 失敗の内容（`gh pr checks`、`gh run view --log-failed`）を付けて、同じチケットの担当を起動し直す。同じチケットで3回続けて失敗したら `status:blocked` にし、原因を書いて分割か判断待ちにする |
| CIが通り、レビューがまだ | 手順5へ |
| レビューで要修正 | 指摘のコメントのURLを付けて担当を起動し直し、直った後に同じ役割のレビュー担当を起動する。往復が3回を超えたら引き取る |
| 完了の定義を満たす | 手順6へ |
| Dependabot のPR | `devops` に保守サイクルとして処理させる |

オーナーの端末から出たPRも、ほかのPRと同じ流れ（レビュー、取り込み）で扱う。オーナーが取り込みを止めたいときは、PRを下書き（draft）にする。下書きのPRには触らない。要修正の指摘を直すときは、`devops` などPRの中身に合う担当を起動する。開いているPRに、見出しが `【オーナー判断】` で始まる `taiki510` の書き込みがあれば、それに従い、`docs/status/STATUS.md` の記述も合わせて直す（前の周の「触らない」などの記述を引き継がない）。

## 3. 計画

0. チケットを選ぶ・作る前に、`docs/vision/README.md`（方針の正本の写し）、`docs/status/decisions.md`、`docs/adr/README.md`（ADRの一覧）を読み、選ぶ・作るチケットが方針や過去の決定と食い違わないかを確かめる。食い違うなら、チケットを直すか判断待ちにする。
1. 今の段階は、ROADMAPの順序で未完了の最も早いマイルストーン（M0とM1、M3とM5は並行）。
2. 着手候補は、今の段階のマイルストーンにある `status:ready` のIssueのうち、`status:blocked` でなく、Issue本文の「先に必要なもの」が取り込み済みのもの。
3. 候補が足りなければ、マイルストーンの終了条件と照らして不足しているチケットを自分で作る（`.github/ISSUE_TEMPLATE/ticket.md` の形）。受入条件が書けないものは `analyst`、設計判断が要るものは `architect` に回す。
4. 同じモジュールに触るチケットは同時に選ばない。同時に動かす開発担当は運転設定の上限まで。

## 4. 割当

- 担当を起動する直前に `scripts/usage-check.sh` を実行し、「続行」のときだけ起動する（「使用量の確かめ方」）。
- 担当は Agent ツールで、役割名（`developer` など）を指定して起動する。互いに独立した担当は、1つのメッセージで並行して起動する。
- 指示には、チケット番号、受入条件のある場所、関連する文書のパス、先に取り込まれるべきPR、リスク区分を書く。実装方法の指定や自分の推測は書かない。
- リスクAは、先に `qa` に受入テストを書かせる。`developer` は上位モデル（opus）を指定して起動する。
- `epic` のIssueは `dev-lead` に丸ごと任せる。
- 起動したIssueに `status:in-progress` を付ける。

## 5. 検証（独立レビュー）

レビュー担当には、PR番号とチケット番号だけを渡す。実装者の報告は渡さない。レビュー担当を起動する直前にも、`scripts/usage-check.sh` で「続行」を確かめる。

| 対象 | レビュー担当 |
| --- | --- |
| リスクAのPR | `code-reviewer`、`security-reviewer`、`clinical-safety-reviewer`（並行して起動） |
| リスクBのPR（コード） | `code-reviewer` |
| 関門・依存部品・外部連携に触るPR | 上に加えて `security-reviewer` |
| 設計メモ・ADRのPR | `code-reviewer`（整合）と、診療に関わるなら `clinical-safety-reviewer` |
| 要求のPR | `clinical-safety-reviewer` と `architect` |
| 調査報告のPR | 内容に応じて `architect`（技術・標準）か `clinical-safety-reviewer`（制度・規制） |
| リスクC | なし（CIのみ） |

## 6. 統合

1. `docs/process/definition-of-done.md` を満たすか確かめる。レビュー結果は、PRのコメントの `【レビュー結果】<役割>：承認` で判断する。
   - `.claude/hooks/check-merge-ready.sh <番号>` を実行し、「取り込んでよい」になるかを確かめる（CI、必要な役割の承認、ラベル）。`gh pr merge` にも同じ検査のフックがかかっていて、通らなければ止まる。
   - 「承認に、最後の中身のあるコミットのハッシュが書かれていない」と出たら、同じ役割のレビュー担当をもう一度起動し、そのコミットを見てハッシュを書いた承認をもらう（承認の後に、衝突の解消などのコミットが足されたか、承認にハッシュを書き忘れたため）。
   - `gh pr merge` は1回のコマンドで1件ずつ、PR番号を数字で書いて実行する（`&&` でつなぐとフックが止める）。
   - 「owner-approved がない」と出たら、方針の文書（`docs/vision/`、`docs/process/authority.md`、`.claude/hooks/policy-paths.regex`）の変更なので、取り込まずに判断待ちにする。`owner-approved` ラベルはPMが付けない（オーナーが付ける）。「owner-approved をオーナー（taiki510）が付けていない」と出たら、ラベルを付けたのがオーナーのアカウントでないので、同じく取り込まずに、オーナーに `taiki510` で付け直してもらうよう判断待ちで知らせる（ラベルを外したり付け直したりしない）。
   - 「PR に owner-approved ラベルがない（PRが閉じるIssueに付いたラベルは…）」と出たら、Issue に付いた承認は数えないので、オーナーにPRそのものへ付けてもらうよう判断待ちで知らせる。`gate-change-approved` も、PRに付ける。
   - 「gate-change-approved（…）の後にPRの中身が変わった」と出たら、ラベルの後にコミットが足された（強制プッシュ、衝突の解消を含む）。足したコミットへのコード・セキュリティの承認（ハッシュつき）を確かめてから、`gh pr edit <番号> --remove-label gate-change-approved` の後に `--add-label gate-change-approved` で付け直す。`owner-approved` は、付けた後に方針の文書以外のコミット（衝突の解消、レビューの指摘の直し）を足しても有効のままなので、足したコミットへのレビューの承認（ハッシュつき）だけをもらえばよい（#173）。「owner-approved（…）の後に方針の文書が変わった」と出たら、PMは外したり付けたりせず、オーナーに確かめて付け直してもらうよう判断待ちで知らせる（`docs/process/workflow.md` の承認のラベルの項）。
   - 完了の定義（`docs/process/definition-of-done.md`）の変更は、方針の文書ではなく関門のファイルの変更として扱う。`owner-approved` は要らず、コード・セキュリティの承認を確かめて `gate-change-approved` を付ければ取り込める（#173）。
   - 「確かめられない」と出たら、取り込まずにサイクルの記録に書き、次の周に回す。ただし「プッシュの記録の形が想定と違うか、空です」が何周も続くとき、または「付けた時点より前のプッシュの記録がない」と出たときは、GitHub がプッシュの記録を残していない（長く開いているPR）ことがある。そのときは main を取り込むプッシュ（`gh pr update-branch <番号>`）をしてから、承認のラベルを付け直す（`gate-change-approved` はコード・セキュリティの承認を確かめ直して付け直す。`owner-approved` はオーナーに付け直してもらうよう判断待ちで知らせる）。
2. CIの `gate-guard` が関門の変更を検知していたら、`code-reviewer` と `security-reviewer` の承認を確かめてから `gh pr edit <番号> --add-label gate-change-approved` を付け、CIが通るのを待つ。
3. 取り込む前に、そのPRのブランチを使っている担当の作業コピーを片付ける（作業コピーがブランチを使っていると、次の手順でローカルのブランチを消せずにエラーになるため）。
   - `git worktree list` で、PRのブランチを使っている作業コピー（`.claude/worktrees/agent-<ID>`）を探し、`git worktree remove <パス>` で消す。
   - 消せなかったとき（未コミットの変更が残っているなど）は、`--force` を付けて消さない。パスと理由をサイクルの記録に書き、そのままにする。
   - 作業コピーを消せたら、Claude Code がその作業コピーと一緒に作ったブランチ `worktree-agent-<ID>` も `git branch -D` で消す。
4. `gh pr merge <番号> --squash --delete-branch` で取り込む。Issueが閉じていなければ閉じ、状態ラベルを外す。
5. 閉じた（取り込まずに終えた）PRの作業コピーも、手順3と同じやり方で片付け、PRのブランチもローカルから消す。開いているPRの作業コピーは消さない。
6. レビュー担当など、PRのブランチを使わなかった担当の作業コピーは、変更がなければ Claude Code が自動で消す。ブランチ `worktree-agent-<ID>` だけが残ることがあるので、`git worktree list` に出てこない `worktree-agent-*` のブランチは、main に含まれないコミットがないこと（`git log main..<ブランチ>` が空）を確かめてから消す。

## 7. 記録

1. `docs/status/STATUS.md` を今の状態に書き換える（今の段階、進行中、次にやること、判断待ちと仮の方針、運転設定）。
2. `docs/status/cycle-log.md` に1行追記する。「実行」の欄は起動時の引数の実行方法で書く。使用量と所要時間はPMには分からない。起動スクリプトが終了後に `docs/status/run-costs.md` へ記録する（作業コピーが変更のない main にいて最新にでき、未プッシュのコミットがないときだけ。送れなければ記録のコミットを取り消してやり直すので、手元の main に送れない記録は残らない）ので、週次報告ではそこから数字を取る。
3. 決めたことを `docs/status/decisions.md` に追記する。レビュー担当が「繰り返し見かける問題」を報告したら、`docs/process/lessons.md` に追記する。
4. 最新の週次報告（`gh issue list --label report --state all --limit 1`）から7日以上たっていたら、`docs/process/workflow.md` の「週次報告」の形でIssueを作る。その前に `architect` を起動して整合性の点検をさせ（下の「整合性の点検」）、結果を週次報告に載せる。
5. 最新の週次報告のIssueに、最後の日報（見出しが `【日報】` のコメント）から24時間以上たっていれば、`docs/process/workflow.md` の「日報」の形で、`【日報】<日付>` の見出しのコメントを書く。
6. `docs/status/` と `docs/process/lessons.md` の更新だけは、PRを通さず main に直接コミットしてプッシュしてよい。それ以外の変更は必ずPRを通す（main へのプッシュにはフックがかかっていて、それ以外のファイルを含むと止まる）。

### 整合性の点検

`architect` に、次の形で頼む（週次報告の前に1回）。担当は文書とコードを読んで比べるだけで、直さない。

> 整合性の点検をしてください。`docs/vision/README.md`、`docs/adr/`、`docs/status/decisions.md`、`docs/requirements/`、`docs/specs/`、`docs/research/` と、`src/`・`web/src/` の実装のあいだで、食い違っているところを探してください。食い違いごとにIssueを作り（方針そのものに関わるものは `owner-decision`、それ以外は `type:design`）、最終報告に一覧を返してください。

## 止めどき

- `scripts/usage-check.sh` が「区切る」か「測れない」を返した、予算の上限が近い、担当が想定外の失敗を繰り返す、main のCIが直らない、のいずれかなら、新しい担当は起動せず、記録を書いて終える。
- 終える前に、起動した担当がすべて終わっていることを確かめる。
- 終える前に、作業コピーを main に戻し、`docs/status/` などの記録をコミット・プッシュし終えておく。PRの中身は `gh pr diff` や担当の作業コピーで確かめ、PMの作業コピーをPRのブランチに切り替えたままにしない（残した書きかけは、次の周の前に捨てられる）。

## 最終出力

サイクルの記録と同じ内容を、短く出力して終える（取り込んだPR、起動した担当、新しい判断待ち、止まった理由）。

最後の行には、次の周をすぐ始めてよいかを、次のどちらかの1行で、そのままの形で書く。起動の仕組み（`scripts/pm-cycle.sh`）がこの行を読んで、次の周までの待ち方を決める。

- `NEXT_CYCLE=continue`：すぐ始めれば進められる作業が残っている（起動数の上限に達して起動できなかった担当やレビューがある、取り込めるPRが残っている、など）。使用量で区切った場合もこちらでよい（使用量の確かめ直しは起動の仕組みが行う）
- `NEXT_CYCLE=idle`：今は進められる作業がない（CIの結果待ち、オーナーの判断待ちだけ、など）。起動の仕組みは一定時間（既定20分）待ってから次の周を始める
