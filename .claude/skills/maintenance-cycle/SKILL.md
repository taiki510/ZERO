---
name: maintenance-cycle
description: ZEROプロジェクトの保守サイクル（依存部品の更新提案と脆弱性の処理、サポート期限の確認、月1回の復元演習）を行う手順。PMが devops を起動して保守を任せるときに読ませる。
---

# 保守サイクル

将来の「24時間稼働の保守AI」（Notion 10 の6節）の予行演習として、週1回まわす。

## 毎週

1. 依存部品の更新提案：`gh pr list --author app/dependabot --state open`。PRごとに、更新される部品の変更履歴（破壊的変更、セキュリティ修正）を読み、CIの結果を確かめる。問題がなければPRに `【レビュー結果】保守：承認` とコメントし、取り込みはPMに任せる。.NET は 10 LTS 系に、PostgreSQL は 17 系にとどめる。
   - `deploy/compose.yaml` のイメージを更新するPR（docker-compose）は、CIの「イメージの固定」の検査で落ちる。Dependabot はワークフローの services 欄を見ないため。`infra/<Issue番号>-<短い名前>` のブランチで、`.github/workflows/ci.yml` の同じイメージを compose.yaml と同じ参照（タグとダイジェスト）にそろえたPRを出し直し、元のPRはその旨をコメントして閉じる（関門のファイルの変更なので、独立レビューと `gate-change-approved` ラベルが要る）。
2. 脆弱性：`dotnet list package --vulnerable --include-transitive`、`cd web && npm audit`。GitHubの Dependabot alerts も確かめる（`gh api repos/{owner}/{repo}/dependabot/alerts --jq '.[] | select(.state=="open")'`）。実際に使う版に影響し、外から届きうるものは、直す・止める・対象機能を外すのどれかを、その日のうちにチケットにする。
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
