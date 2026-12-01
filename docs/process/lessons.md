# 気づきの記録

レビューや作業の中で繰り返し見つかった問題と、その避け方を残す。全担当が作業の前に読む。PMが追記する。古くなったものは消す。

## 環境

- .NET 10 SDK では、`dotnet test` は Microsoft Testing Platform で動かす（`global.json` の `test.runner`）。テストプロジェクトに `Microsoft.NET.Test.Sdk` や `xunit.runner.visualstudio` を足すと、旧方式とみなされて失敗する。
- .NET 10 の公式コンテナイメージに Debian 版はない。実行用イメージの作り方は ADR-0001 を参照。
- テストはテストごとに使い捨てのDBを作る（`tests/Zero.Api.Tests/TestDatabase.cs`）。共有のDBにデータを残すテストを書かない。
- xUnit v3 の非同期呼び出しには `TestContext.Current.CancellationToken` を渡す（渡さないと解析器の警告がエラーになる）。

## 関門

- EF Core が生成する移行の `*.Designer.cs` は先頭に `#pragma warning disable 612, 618` を含み、`gate-guard` が警告抑制として検知する。#19 で直るまでは、生成ファイルからこの1行を消して通す（PR #14 の方法）。

## 作業コピーの片付け

- 担当の作業コピーを作ると、Claude Code は `worktree-agent-<ID>` というブランチも作る。担当がPR用のブランチに切り替えても、このブランチは残る。片付けるときは、PR用のブランチと合わせてこのブランチも消す。
- 作業コピーがブランチを使っている間は、git はそのブランチを消せない。作業コピーを先に消す。
- 消す操作が失敗したとき、git は `--force` を勧めるが、無人のエージェントはそれで押し切らない。消せなかったものは記録に残して人に任せる。手順書で何かを消させるときは、失敗したときの扱いも一緒に書く。
- PRにあとから修正のコミットを足して新しい振る舞いを加えたら、PR本文（変更内容、関門のファイルの変更）も直す。レビュー担当は本文と差分の両方を見ている（PR #25）。

## ヘッドレス実行と自動プッシュ

- Claude Code のヘッドレス実行の結果（JSON）は、ログイン切れなどで失敗した回でも `subtype` が `success` になることがある。成功か失敗かは `is_error` で判定する（PR #25）。
- main に自動でコミット・プッシュする処理（スクリプトでもエージェントでも）は、手元の main が origin/main より進んでいないことを確かめてから、自分のコミットだけを送る。`git push origin main` は未プッシュのコミットを全部送り、main へのプッシュでは gate-guard が動かないため（PR #25 のセキュリティ確認）。

## 実行基盤とセキュリティ（PR #27）

- docker グループに入れたユーザーは root と同じ。分離をうたう設計では、まず root になれる経路（docker グループ、sudo の設定）がないかを確かめる。WSL2 の root は、自動マウントを止めていても Windows のドライブを手でマウントできるので、WSL2 は Windows からの隔離には使えない（ADR-0010 で仮想マシンにした理由）。
- `gh auth logout` は端末からトークンを消すだけで、GitHub 側では無効にならない。一時的に要る資格情報は、範囲を絞った期限付きのトークンで用意し、使い終わったら削除する。
- セルフホストランナーは使い回されるので、悪意あるコードが一度でも動くと、以後のCIと関門の結果を偽れる。
- 権限を絞った GitHub のトークン（fine-grained PAT）で使う gh のコマンドは、要る権限を GitHub の文書「Permissions required for fine-grained personal access tokens」で確かめる（例：ランナーの一覧には Administration の読み取りが要る）。
- Windows PowerShell 5.1 で動かす .ps1 に日本語を入れるときは、BOM 付きの UTF-8 にするか、文字列を英数字だけにする（BOM なしだと日本語版 Windows では CP932 として読まれ、構文エラーになる）。
- 起動スクリプトを偽の claude で試すときは、本物の claude が呼ばれないことを先に確かめる。
