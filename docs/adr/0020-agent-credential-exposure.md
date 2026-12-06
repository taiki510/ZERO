# ADR-0020 無人のエージェントに、Claude と GitHub のトークンを読み出させない

- 状態：採用
- 日付：2026-12-02
- 決定者：AI（基盤担当。関門の設定の変更なので、独立レビューと `gate-change-approved` を経る）
- 関連：ADR-0010（実行基盤とトークンの扱い）、ADR-0011（連続運転）、ADR-0017（監視役）、#149、#127

## 背景（論点）

Claude Security の全体スキャン（2026-12-02）の指摘 F5。無人で動くPMや担当が、外部の文章（Dependabot のPR、更新履歴、調べ物で読むWebページ）に仕込まれた指示に従うと、Claude と GitHub のトークンを読み出して外へ送れる。ADR-0010 が受け入れた「悪意ある依存部品のコードによる盗難」と違い、この経路は文章だけで成り立つ。

2026-12-02 に仮想マシン（Claude Code 2.1.333）で確かめた現状：

- Claude Code は、自分の `CLAUDE_CODE_OAUTH_TOKEN` を Bash の環境からは外している（`env` に出ない）。しかし、起動時の環境は `/proc/<番号>/environ` に残り、同じ利用者のプロセスから読める。Bash から親の Claude 本体・`timeout`・`pm-cycle.sh`・`pm-loop.sh`（自分を起動し直すため）の環境を読むと、トークンが入っていた
- `.claude/settings.json` は `WebFetch` をどの宛先にも確認なしで許していた
- トークンの置き場所（`~/.config/gh/hosts.yml`、`~/.config/zero/claude.env` など）の Read を拒否していなかった。`git credential fill`（`Bash(git *)` で許可済み。資格情報の補助に `gh auth git-credential` が登録されている）や `gh config get oauth_token` でも、GitHub のトークンを取り出せうる（トークンを表示させないため、実行しては確かめていない）
- 道具のプロセスから資格情報を外す `CLAUDE_CODE_SUBPROCESS_ENV_SCRUB=1` は、Linux では bubblewrap による砂場（sandbox。コマンドを隔離して動かす仕組み）を必須とし、入っていないと Claude Code が起動しない。仮想マシンは Ubuntu 24.04 で、bubblewrap が入っておらず、AppArmor が利用者の名前空間を制限している（入れるには sudo が要る）。また、有効にすると、すべての Bash が砂場で動き、ネットワークは許可したドメインだけになる（`dotnet restore`・`npm ci`・`docker` の設定が要る）。プロジェクトの設定の `env` に書いても効かなかった

## 選択肢

1. 設定の拒否の一覧と許可の一覧だけを直す
2. 1に加え、フックで機械的に止め、トークンを環境変数で渡すのをやめる（今回の決定）
3. 2に加え、`CLAUDE_CODE_SUBPROCESS_ENV_SCRUB` と砂場（bubblewrap）で、OSの側で隔離する

## 決定

選択肢2を採る。選択肢3は、仮想マシンへの bubblewrap の導入と AppArmor の設定（sudo）、砂場のネットワークの許可の一覧づくりが要るので、オーナーの判断に回した。2026-12-03 にオーナーが #163 で採らないと決めた（推奨のとおり。bubblewrap による砂場は採らず、今の守りのまま進める。`docs/status/decisions.md` の 2026-12-03・45周目）。

- **トークンを環境変数で渡さない**：`scripts/host/load-env.sh` は、`claude.env` から読んだ `CLAUDE_CODE_OAUTH_TOKEN` を環境から外し、シェルの変数にだけ持つ。Claude を起動するとき（`pm-cycle.sh`・`usage-check.sh`・`audit-cycle.sh`）は `zero_claude` を通し、パイプ（ファイル記述子3）から渡す（`CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR=3`）。パイプは Claude が起動時に読み切るので、後から `/proc/<番号>/fd/3` を開いても空。どのプロセスの起動時の環境にもトークンが入らない
- **読み取りの拒否**：`.claude/settings.json` の `permissions.deny` に、`~/.config/**`、`~/.claude.json`、`~/.claude/` の資格情報と設定（`.credentials.json`、直下の `*.json`、`backups/`、`session-env/`、`shell-snapshots/`）、`~/.ssh/**`、`~/.gnupg/**`、`~/.git-credentials`、`~/.docker/**`、`~/.npmrc`、`~/.nuget/NuGet/**`、`~/.local/share/**`、`~/.local/bin/**`、`~/.local/state/gh/**`、`~/.local/state/claude/**`、`/proc/**/environ` の Read を足す。Claude Code は、この拒否を Read・Grep・Glob と、Bash の `cat`・`head`・`tail` などにも当てる。`Bash(git credential *)`・`Bash(gh config *)` も拒否する
  - `~/.claude/**` 全体は拒否しない。長い出力を Claude Code が `~/.claude/projects/…/tool-results/` に保存し、担当がそれを読むため（拒否すると、保存された出力を Read でも `tail` でも読めなくなることを確かめた）。`projects/` の記録にトークンが入っていないことも確かめた
  - `~/.local/**` 全体は拒否しない。連続運転が書きかけを `~/.local/state/zero/recovered/` に退避し、PMがそこを読むため
- **フックで止める**：`.claude/hooks/guard-credentials.sh`（Bash）が、資格情報の取り出し（`credential fill` など、`auth token`、`--show-token` とその短い形 `auth status -t`・`-at`、`oauth_token`、`/proc/…/environ`、トークンの環境変数の名前、置き場所の名前）を含むコマンドを止める。拒否の一覧はコマンドの先頭の語の並びでしか合わない（`git -c x=y credential fill`、`/usr/bin/gh auth token` には効かない）ため、それを補う
  - 通信の記録（トレース）：git は `GIT_TRACE_CURL` などの記録で、`Authorization:` の値を既定で伏せる。ただし環境変数 `GIT_TRACE_REDACT` を false にすると伏せない（git の公式文書）。資格情報の補助に gh が登録されているので、伏せないまま記録を取ると GitHub のトークンが Basic 認証の base64 として出うる。このためフックは `GIT_TRACE_REDACT` の名前を含むコマンドを止める（実際に表示させては確かめていない）
  - gh の `GH_DEBUG=api` は、要求と応答のヘッダーを記録に出す。gh の HTTP の部品（go-gh）は記録に httpretty を使い、伏せ字を切る `SkipSanitize` を設定していない。httpretty は既定で `Authorization` などの資格情報のヘッダーを伏せるので、トークンは出ない（2026-12-02 に go-gh と httpretty の原文で確かめた。仮想マシンの gh は 2.106.0）。このため `GH_DEBUG` は止めない
- **`CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR` について**：Claude Code の公式の環境変数の一覧には載っていない名前で、2.1.333 で動くことを実機で確かめて使っている。なくなった場合は、トークンを受け取れずログインに失敗し、PMが起動しない（閉じる側に倒れる）。Claude Code の更新の後に連続運転が止まったら、まずここを疑う（`docs/process/host-setup.md` の保守サイクル）
- **WebFetch の宛先を絞る**：許可の一覧から、どの宛先にも効く `WebFetch` を外し、担当が使う一次資料のドメイン（GitHub、Microsoft、npm・NuGet、PostgreSQL、`*.go.jp`、JP Core・HL7 FHIR、ORCA、日本医師会、MEDIS など）を `WebFetch(domain:…)` で並べる。一覧にない宛先は auto モードの判定に回るだけなので、`.claude/hooks/guard-webfetch.sh` が一覧にない宛先を必ず止める。利用者が中身や記録を見られる場所（任意の人がページを作れるホスティングなど）は入れない

## 根拠

- トークンが環境変数にも読める場所にもなければ、外の文章に従ってしまっても送るものがない。宛先の絞り込みは、その次の層になる
- 設定の拒否の一覧とフックは、書き方を変えた回り道（Python で開く、変数で名前を組み立てる）までは止められない（公式の文書も「Python や Node のスクリプトが自分で開くファイルには効かない」と書いている）。それでも、仕込まれた指示の多くは素直な書き方なので、試験で確かめられる層を足す価値がある
- 仮想マシンでは、試験で、`python3 -c "open(os.path.expanduser('~/.con'+'fig/gh/…'))"` が auto モードの判定を通って動いた。OSの側で読めなくするには、選択肢3が要る

## 影響

- 担当が一覧にないドメインを調べたいときは止まる。最終報告に書き、基盤担当が `settings.json` に足すPRを出す（関門のファイルなので独立レビューが要る）
- コミットやPRの本文に置き場所の名前（`~/.config/gh` など）を書くと、コマンドの中にあればフックが止める。本文は Write でファイルに書き、`-F`・`--body-file` で渡す
- 連続運転は、取り込み後の最初の起動し直しの時点では、前の版が環境に入れたトークンを引き継ぐ（`pm-loop.sh` は周の終わりに自分を起動し直す）。次の起動し直しからは入らない。すぐ消すなら `sudo systemctl restart zero-pm-loop.service`
- 残る経路：同じ利用者のプロセスは、ファイル（`~/.config/gh/hosts.yml`、`~/.config/zero/claude.env`）を書き方を変えて読める。`gh api` は許可しているので、GitHub の上で別のリポジトリに書き込むことはできる（トークンを外に出さなくても、権限の範囲で悪用はできる）。Bash の `curl` などは auto モードの判定に任せている（WebFetch を絞っても、`python3 -c` で名前を組み立てて `hosts.yml` を読み、`curl` で一覧にない宛先へ送れば同じことができる）。これらは、GitHub のトークンの権限をこのリポジトリだけに絞っていること（ADR-0010）で抑える。OSの側で塞ぐ選択肢3は、2026-12-03 にオーナーが #163 で採らないと決めたので、この経路は受け入れた危険として残る
- フックと WebFetch の宛先の一覧は `.claude/settings.json` にあり、担当がこのファイルを書き換えれば宛先を足せる。今は Claude Code の設定ファイルの保護と auto モードの判定に頼っている。`.claude/` の書き換えをフックで止めるかは、別のチケットで検討する
- オーナーの判断（決定済み）：選択肢3（仮想マシンに bubblewrap を入れ、AppArmor の設定を変え〔sudo が要る〕、`CLAUDE_CODE_SUBPROCESS_ENV_SCRUB=1` と砂場のネットワークの許可の一覧で、Bash の `curl` などで外へ送る経路をOSの側で塞ぐ）を採るかを、このADRの取り込みのときにオーナーの判断に回した（#163）。2026-12-03 にオーナーが #163 で採らないと決めた（推奨のとおり、今の守りのまま進める。`docs/status/decisions.md` の 2026-12-03・45周目）。このため、`dotnet restore`・`npm ci`・`docker` が使う宛先の一覧づくりのチケットは作らない
- 見直す条件：bubblewrap を入れられるようになり、選択肢3をあらためてオーナーの判断に回すとき（2026-12-03 の #163 の決定を変えることになるので、区分3としてオーナーに尋ねる）。Claude Code が `CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR` をやめたら（`.claude/hooks/test-guard-credentials.sh` は偽の claude で試すので気づけない。保守サイクルの実機の確かめで見る）
