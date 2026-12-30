# ZERO

一般内科・糖尿病内科を重点とする医科無床診療所に向けて、OSSの電子カルテと診療支援基盤を試作するプロジェクト。構想と方針の正本はオーナーのNotionにあり、要点を `docs/vision/README.md` に写してある。

このリポジトリは、AIエージェントの組織（PMと役割ごとの担当）が、オーナーの承認を待たずに開発する。オーナー（GitHub: taiki510）は方針を決め、週次報告を読み、判断待ちに答える。

## この開発の位置づけ

この開発は研究開発で、仮説としてまず作ってみる段階にある。実際の診療の現場で検証することはできない。将来、実際の診療所で使えるものにすることを目標に、今の時点で妥当と考えられるものを粛々と作る。要求は、公開資料と一般的な業務の知識から妥当と考える形で決めて進める。確かめるのは、架空のデータで作ってみて分かることと、公開資料で裏付けられることである。

- 現場での観察や確認を待って作業を止めない。【推測】の要求も、今の時点で妥当と考える理由を添えて決めて進める（`docs/requirements/README.md`）。
- オーナーの観察メモ（`observation`）は、知見が得られたときに反映する任意の入力で、前提にしない。
- オーナーに尋ねるのは、方針や優先順位の判断が要るもの（`docs/process/authority.md` の区分3など）に限る。業務の実態を確かめてもらうための確認事項は積まない。

（2026-12-03 オーナー判断。#225）

## 最初に読むもの

- 開発の進め方と役割：`docs/process/workflow.md`
- 決裁権限（自分で決めてよいこと、オーナーが決めること）：`docs/process/authority.md`
- 完了の定義：`docs/process/definition-of-done.md`
- 設計と確かめの目安（作る前にどこまで考え、作った後に何で確かめるか）：`docs/process/design-and-verification.md`
- 現在の状況：`docs/status/STATUS.md`、ロードマップ：`docs/status/ROADMAP.md`
- 設計判断の記録：`docs/adr/`

## 必ず守ること

1. 架空のデータだけを使う。実在の患者・医療機関・職員の情報を、コード・テスト・文書・ログ・チケットに入れない。
2. 秘密情報（パスワード、APIキー、トークン）をリポジトリに入れない。`deploy/compose.yaml` などにある開発用DBの資格情報は、手元の開発DB専用の値なので例外。
3. 関門を弱めない。テストの削除・スキップ・期待値の緩和、警告や型検査の抑制、CIや関門の設定の変更は、理由を記録して独立レビューを受ける。CIでは `scripts/gate-guard.sh` が検知し、`gate-change-approved` ラベルがないと通らない。
4. このリポジトリの外に手を出さない。他のリポジトリ、GitHubのリポジトリ設定（公開範囲を含む）、外部サービスへの登録・問い合わせ・支払いは行わない。従量課金のAPIキー（`ANTHROPIC_API_KEY` など。手元の 1Password にあっても）は使わない。オーナーに残すこと（区分3）・しないこと（区分4）は `docs/process/authority.md` の一覧で決まる。区分3に当たるものだけを、どの項目に当たるかを書いて判断待ちに積む（`docs/process/workflow.md` の「判断待ちの出し方」）。
5. Notionの方針と食い違う変更はしない。細部の食い違いは区分2として解釈して進め、方針そのものを変えるべきだと考えたら判断待ちに積む（`docs/process/authority.md` の区分3）。`docs/vision/` はNotionの写しで、方針の文書ではない（直し方は `docs/process/workflow.md` の「構想の写し（`docs/vision/`）を変えるとき」）。

## オーナーの端末で動くセッション

オーナーの端末（Windows、または Mac）で動く Claude Code（オーナーと直接話すセッション。PM・担当ではないもの）は、オーナーの指示を、受入条件と `【オーナー判断】` の記録つきのチケットにして PM に渡すのを基本にする。自分でブランチを切ってPRを出したり、main に書いたりするのは、連続運転が止まっている・壊れているときの復旧と、オーナーがそうするよう明示したときだけにする。そのときも、main に直接プッシュしてよいのは `docs/status/` と `docs/process/lessons.md` だけで、ほかの変更はPRにして通常のレビューを受ける。急ぐときは、`docs/status/STATUS.md` に書かず、オーナーの指示でチケットに `priority:high` ラベルを付ける（#281）。チケットの書き方と理由は `docs/process/workflow.md` の「オーナーの端末のセッション」。この端末で関門のフックを動かすには jq が要る（Mac では Homebrew で入れる。`docs/process/host-setup.md` の「オーナーの端末」）。Mac は、オーナー起点の変更（オーナーの指示をチケットにして PM に渡す、など）に使う端末で、自律開発には加わらない（#232）。自律開発の PM と担当は、専用の実行 VM で動く Claude Code が担う（GitHub の名義は `taiki510-agent`。ADR-0049）。作業 VM（Windows 端末の仮想マシン）が連続運転・担当管理・独立監視役を持つ（CI は GitHub のホストランナーで動く。ADR-0061）。

起こし方、実行先の確認と切り替えは `docs/process/claude-runtime.md` の「確認と切り替え」を見る。旧クラウド方式（ADR-0046、`docs/status/duty.md` の当番）は停止している（#955）。

## 言葉

- 文書、チケット、PR、報告、コミットメッセージの本文は日本語で書く。専門用語は初出で短く説明し、普通の言葉で書く。
- コード上の識別子、ブランチ名、ファイル名は英語。
- コミットメッセージの末尾には `Co-Authored-By: Claude <noreply@anthropic.com>` を付ける（`Claude Opus 5.5` のようにモデル名を入れてもよい）。

## 技術構成（詳細は `docs/adr/`）

- バックエンド：C# / ASP.NET Core（.NET 10 LTS）、EF Core + Npgsql、PostgreSQL 17
- 画面：React + TypeScript。Viteで静的にビルドし、ASP.NET Core が同じオリジンで配信する
- 配布：Debian 13 を土台にしたコンテナ（`deploy/Dockerfile`）
- 構成：モジュール分割型モノリス。モジュールは `src/Modules/Zero.Modules.<名前>/` に置き、DBのスキーマもモジュールごとに分ける

## よく使うコマンド

- Issue・PR を1件読む：`scripts/read-thread.sh <番号>`（持ち主と共同作業者が書いた本文とコメントだけを出し、外の人の書き込みは件数だけを出す。`gh issue view --comments` では読まない。#1060）
- まとめて確認（変更に関係する検査。全件はPRのCIが流す）：`scripts/verify.sh`（全部を流すなら `--all`、コンテナと通し試験も含めるなら `--full`）
- 開発用DBの起動：`docker compose -f deploy/compose.yaml up -d --wait db`
- バックエンド：`dotnet build` / `dotnet test`（テストはDBが要る。接続先は環境変数 `ZERO_TEST_DB`、未設定なら開発用DB）
- 画面：`cd web && npm ci && npm run check`
- DBスキーマの移行ファイルを作る：`dotnet ef migrations add <名前> --project src/Modules/Zero.Modules.<名前> --startup-project src/Modules/Zero.Modules.<名前> --output-dir Migrations`
- 担当のセッションで `dotnet` を使うときは、`scripts/dotnet.sh <引数>`（例：`scripts/dotnet.sh build -c Release`）。パスが通っていなければ `~/.dotnet` を足して `dotnet` を動かす1つのコマンドで、`export PATH=… && dotnet …` のように `&&` でつなぐと権限の判定で止まるため（#881）。バックエンド全体のビルド・試験は重い試験の枠を通す：`bash scripts/heavy-slot.sh run "<何の試験か>" -- scripts/dotnet.sh test --no-build -c Release`（出力を `| tail` などにつながず、1つのコマンドのまま流す）。それでも止まるときは、`scripts/verify.sh` を直接流す（中で dotnet のパスを足す）。オーナーの端末などで手で使うときは、`export PATH="$HOME/.dotnet:$PATH"` でもよい（仮想マシンでは `scripts/host/setup-dev.sh` が .NET SDK をホームフォルダに入れ、`~/.profile` でパスを通す）

## コードの決まり

- nullable参照型を有効にし、警告はエラーとして扱う（`Directory.Build.props`）。
- 患者ID、用量、単位、記録の状態のように取り違えると危ない値は、専用の型とDBの制約で表す。素の string や decimal で受け渡さない。
- 外部からの入力は境界で検証する。認可はすべてのリクエストで、患者単位・操作単位に確かめる。
- ログに患者情報を出さない。
- モジュールの中身は `internal` にし、他のモジュールからは公開した型とメソッドだけを使う。他のモジュールのテーブルを直接読み書きしない。
- 依存部品を増やす前に、標準機能で足りないかを確かめる。追加するときは理由をPRに書く。版は `Directory.Packages.props` と `web/package.json` で固定する。
- テストは、受入条件のどれを確かめるものかが名前から分かるように書く。
