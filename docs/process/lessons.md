# 気づきの記録

レビューや作業の中で繰り返し見つかった問題と、その避け方を残す。全担当が作業の前に読む。PMが追記する。古くなったものは消す。

## 環境

- .NET 10 SDK では、`dotnet test` は Microsoft Testing Platform で動かす（`global.json` の `test.runner`）。テストプロジェクトに `Microsoft.NET.Test.Sdk` や `xunit.runner.visualstudio` を足すと、旧方式とみなされて失敗する。
- .NET 10 の公式コンテナイメージに Debian 版はない。実行用イメージの作り方は ADR-0001 を参照。
- テストはテストごとに使い捨てのDBを作る（`tests/Zero.Api.Tests/TestDatabase.cs`）。共有のDBにデータを残すテストを書かない。
- xUnit v3 の非同期呼び出しには `TestContext.Current.CancellationToken` を渡す（渡さないと解析器の警告がエラーになる）。

## 関門

- EF Core が生成する移行の `*.Designer.cs` は先頭に `#pragma warning disable 612, 618` を含み、`gate-guard` が警告抑制として検知する。#19 で直るまでは、生成ファイルからこの1行を消して通す（PR #14 の方法）。
