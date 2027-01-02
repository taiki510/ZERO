---
name: maintenance-cycle
description: ZEROプロジェクトの保守サイクル（依存部品の更新提案と脆弱性の処理、サポート期限の確認、月1回の復元演習）を行う手順。PMが devops を起動して保守を任せるときに読ませる。
---

# 保守サイクル

将来の「24時間稼働の保守AI」（Notion 10 の6節）の予行演習として、週1回まわす。

## 毎週

1. 依存部品の更新提案：`gh pr list --author app/dependabot --state open`。PRごとに、更新される部品の変更履歴（破壊的変更、セキュリティ修正）を読み、CIの結果を確かめる。問題がなければPRに `【レビュー結果】保守：承認` とコメントし（本文に、読んだ先端のコミットのハッシュを `対象：<ハッシュ>` のように書く）、取り込みはPMに任せる。.NET は 10 LTS 系に、PostgreSQL は 17 系にとどめる。
   - `deploy/compose.yaml` のイメージを更新するPR（docker-compose）は、CIの「イメージの固定」の検査で落ちる。Dependabot はワークフローの中のイメージを見ないため。`infra/<Issue番号>-<短い名前>` のブランチで、同じイメージを使うワークフロー（PostgreSQL は `.github/workflows/ci.yml` の services 欄、gitleaks は `.github/workflows/secrets.yml` の `docker run` の引数）を compose.yaml と同じ参照（タグとダイジェスト）にそろえたPRを出し直し、元のPRはその旨をコメントして閉じる（関門のファイルの変更なので、独立レビューと `gate-change-approved` ラベルが要る）。
   - 出し直しのPRでは、検査が確かめるのは「ワークフローと compose.yaml が同じ」ことだけで、両方を書くのは作り手になる。そこで、出し直しのPRの本文に元の Dependabot のPRの番号を書き、レビューでは、compose.yaml とワークフローの参照（タグとダイジェスト）が、元のPRの差分（`gh pr diff <元のPR番号>`）が提案したものと1文字も違わないことを確かめる。違えば、取り違えか悪意を疑って取り込まない。
   - ダイジェストで固定しているので、タグが同じでもイメージが作り直されるたびに更新が提案される（月に数回になりうる。cooldown と週1回の提案で、届くのはイメージごとに多くて週1件）。この負担は ADR-0009 で受け入れている。gitleaks のようなツールのイメージは、変更履歴（リリースノート）で検出規則の変更も確かめる。
2. 脆弱性：`dotnet list package --vulnerable --include-transitive`、`cd web && npm audit`。GitHubの Dependabot alerts も確かめる（`gh api repos/{owner}/{repo}/dependabot/alerts --jq '.[] | select(.state=="open")'`）。実際に使う版に影響し、外から届きうるものは、直す・止める・対象機能を外すのどれかを、その日のうちにチケットにする。
   - イメージの中の部品（Debian などの OS の部品と .NET の実行環境）は、上の2つでは見えない。今の main を対象に、`docs/operations/release.md` の3節のとおり `scripts/release.sh build weekly-<年月日> --since <記録の最後の、main にあるコミット> --no-image`（記録に「main にない試しの版」の行しかなければ `--since none`） と `scripts/release.sh check weekly-<年月日>` を流す。配ったリリースがあれば、それにも `check` を流す。
   - 出た1行を、見つからなかったときも `docs/status/vulnerability-checks.md` に足し、最後の欄に対応（チケットの番号か、要らない理由）を書く。上の2つと Dependabot alerts で見つかったものも、同じ欄に書く。途中で止まったときは「見つからなかった」ではなく「確かめられなかった」と理由を書く。
3. サポート期限：`docs/status/support-calendar.md` の各部品（.NET、ASP.NET Core、EF Core、Npgsql、PostgreSQL、Debian、Node.js、React、Vite、TypeScript）の期限を確かめる。期限の半年前を切ったものは、移行のチケットを作る。

## 毎月

4. 復元演習：開発用DBのバックアップを取り、新しいコンテナに復元して、DBインスタンスID（`/api/system/status`）と表ごとの件数が一致するかを確かめる。手順の自動化は M4 で行う。それまでは手作業の手順と結果を `docs/status/restore-drills.md` に記録する。

## 返すもの

```
処理した更新提案：<PR番号と結論>
見つけた脆弱性と対応：
期限の近い部品：
復元演習の結果（月1回の回のみ）：
```
