# ローカル Claude Code の実行環境

作業 VM は Git の作業コピー、PM の連続運転、担当の状態と連絡、独立監視役、セルフホスト CI を受け持つ。軽量 VM は開発用の Claude Code を起動し、Claude のサービスと通信する。実行環境には、それを利用する開発用アカウントの認証情報を置く。作業 VM は実行環境を1つから登録できる。

作業 VM と CI の同居を維持する。Docker のイメージと依存キャッシュを共有でき、`heavy-slot.sh` の負荷調整もそのまま効く。目安は作業 VM が20 vCPU・40 GiB、実行 VM が2 vCPU・4 GiB・30 GB。電源断が必要な割り当ての変更は、作業 VM の CI が空いているときに行う。

## 作業 VM

1. `zero-pm-loop.service` と旧クラウド起動サービスを無効にし、クラウドの定期実行を無効にする。既に始まった担当は最終報告・プッシュを確認する。運転設定は「停止」のまま準備する。
2. Linux の NFSv4 を用意し、PM と担当の作業コピーが入る `~/ZERO`、監視役を移す場合の `~/ZERO-audit`、Claude 内部用の一時ファイルとシェルのスナップショットだけを公開する。エクスポート先は実行 VM の固定プライベート IP ごとに指定し、`rw,sync,all_squash,anonuid=<作業ユーザーのUID>,anongid=<作業ユーザーのGID>,no_subtree_check` を使う。TCP 2049 もこの IP だけから許す。作業ユーザーのホーム全体、認証の設定、担当の状態ディレクトリはエクスポートしない。作業コピーの外から読む機密の設定は、作業 VM 上の Bash とフックだけに渡す。
3. レビュー済みの `scripts/host/claude-transport.py` を、管理者が `/usr/local/libexec/zero/` にインストールする。実行環境からの専用公開鍵は、作業ユーザーの `authorized_keys` に以下の形式で入れる。IP、公開鍵、設定パスは VM 内で補う。

   ```text
   from="<実行VMのIP>",restrict,command="/usr/bin/python3 /usr/local/libexec/zero/claude-transport.py receive-shell /etc/zero/claude-workspace.json" ssh-ed25519 <公開鍵>
   ```

   `/etc/zero/claude-workspace.json` には許す作業ディレクトリを実際の絶対パスで置く。例は `{"roots":["/home/zero/ZERO","/home/zero/ZERO-audit"]}`。監視役を移さない間はその作業コピーを省く。ここで動く Bash とフックは作業ユーザーの権限を使う。
4. `~/.config/zero/claude-runtime.ssh` に実行環境ごとの SSH 設定を置く。各 `Host` に `HostName`、`User`、`IdentityFile`、`IdentitiesOnly yes`、`UserKnownHostsFile` を指定する。ホスト鍵は VM コンソールの記録と照合する。起動専用の鍵は後述の強制コマンドにだけ登録する。実行環境の別名を優先順に1行ずつ `~/.config/zero/claude-runtimes` に書く。設定ファイルと鍵は作業ユーザーのホームに置く。
5. PM は Sonnet・`high` で起動する（`scripts/pm-cycle.sh` で決めている。2026-12-16 オーナー判断。`pm.env` に `ZERO_PM_MODEL` が残っていても使わない）。担当は役割定義・チケットのリスク・差分による既存の選び方を使う。監視役を移す場合は `ZERO_AUDIT_CLAUDE_RUNTIME` にその実行先の別名を指定し、`ZERO_AUDIT_EXTERNAL_WAKE` を外す。

## 実行 VM

1. Claude 専用の一般ユーザーを作る。管理者権限、Docker グループ、CI ランナー、GitHub の認証は持たせない。Linux の `python3`、`openssh-client`、`openssh-server`、`nfs-common`、`curl`、`git` と、検証対象の Claude Code 固定版を入れる。固定版の実行ファイルと `claude-transport.py`・`claude-shell.sh` を管理者所有で `/usr/local/libexec/zero/` に置く。
2. WARP を必要とする環境では Linux 版の接続を確認し、管理ユーザーで `bash scripts/host/install-wake-egress.sh <専用ユーザー> <作業VMのIPv4>` を実行する。作業 VM 宛ての SSH と NFSv4 だけをプライベート側に通す。専用ユーザーで Cloudflare の `cdn-cgi/trace` が `warp=on` を返すこと、WARP を切断した状態で外部 IPv4・IPv6 へ疎通しないことを確認し、WARP を再接続する。
3. NFS は `vers=4.2,proto=tcp,nosuid,nodev` を指定し、作業 VM と同じ絶対パスにマウントする。実行ユーザーには、マウント先の親にディレクトリを通過する権限を付ける。作業コピーの所有者と実行ユーザーの UID は分ける。Claude Code が内部で起動する Git は、管理者所有のプロファイルに置く `git` の転送スクリプトから作業 VM で実行する。実行 VM の Git に `safe.directory` の例外は置かない。
   - Claude の一時ファイルのディレクトリに作業 VM 側から `.zero-shared` を置く。Claude Code は一時ディレクトリ `claude-<UID>` の所有者が実行ユーザーか確かめる。NFS で見える所有者と実行ユーザーの UID が異なる場合は、一時ファイル用の NFS だけを別パスにマウントし、`bindfs` の `force-user`・`force-group`・`mirror-only` で実行ユーザーに対応付けて、作業 VM と同じ絶対パスに見せる。両方のマウントを永続化し、`stat -c %u` が実行ユーザーの UID を返すことを確かめる。
   - 実行ユーザーの Claude 設定ディレクトリはローカルに保つ。共有する `shell-snapshots` と `session-env` は、両 VM で同じ絶対パスから参照できるようにする。
   - レビュー済みの版から `CLAUDE.md`・`.claude/settings.json`・`.claude/agents/`・`.claude/skills/` を管理者の作業用ディレクトリに用意し、実行 VM で `sudo bash scripts/host/install-claude-profile.sh <レビュー済み作業コピー> <専用ユーザー> <共有一時ディレクトリ>` を実行する。管理者所有の設定を専用ユーザーの `~/.claude` に bind マウントする。権限、フック、役割、手順書はこのプロファイルから読む。作業コピーの設定は読み込まず、Claude Code のファイルツールも作業ディレクトリ内に制限する。中継プログラムは、PM の周の起動のときだけ、作業コピーの `docs/process/authority.md`・`workflow.md`・`lessons.md`（「全員」「PM」の節）を1つにまとめ、Claude Code の `--append-system-prompt-file` で渡す。中身が同じ間は、前の周（1時間以内）のキャッシュから読まれ、毎周読み直すより安い。どれかを読めなければ渡さず、PM が自分で読む。プロファイルの設定・役割・手順書を変えるときは、レビュー後に各実行 VM のプロファイルを更新して疎通を確かめる。
4. 実行ユーザーの `~/.config/zero/claude-workspace.ssh` に、作業 VM を `Host workspace` として登録する。それ専用に鍵を作り、作業 VM の受け側に登録する。作業 VM からの起動専用公開鍵は実行ユーザーの `authorized_keys` に次の形式で登録する。

   ```text
   from="<作業VMのIP>",restrict,command="/usr/bin/python3 /usr/local/libexec/zero/claude-transport.py receive-launch /etc/zero/claude-runtime.json" ssh-ed25519 <公開鍵>
   ```

   `/etc/zero/claude-runtime.json` は管理者が書き、実行ユーザーに読み取りだけを許す。対象ディレクトリやファイルは実際の絶対パスで指定する。

   ```json
   {
     "roots": ["/home/zero/ZERO", "/home/zero/ZERO-audit"],
     "audit_root": "/home/zero/ZERO-audit",
     "shared": "/srv/zero-claude/tmp",
     "profile": "/etc/zero/claude-profile",
     "claude": "/usr/local/libexec/zero/claude",
     "shell_prefix": "/usr/local/libexec/zero/claude-shell.sh",
     "token": "/var/lib/zero-claude/.config/zero/oauth-token",
     "require_warp": true
   }
   ```

   `audit_root` は監視役を担当する実行環境にだけ指定する。`require_warp` は WARP を必須にする環境で有効にする。受け側の sshd にも `ClientAliveInterval 10` と `ClientAliveCountMax 2` を設定し、回線が途切れたときにセッションを終えられるようにする。
5. 認証の持ち主が用意したトークンを、実行ユーザーのみに読める権限 `0600` のファイルに値だけ保存する。起動プログラムは Claude Code にファイル記述子で渡す。

## 確認と切り替え

- 作業 VM から `ZERO_CLAUDE_RUNTIME=<別名> scripts/usage-check.sh --kv` を実行し、使用量が読めることを確かめる。PM は5時間枠・週間枠とも95%未満と確認できる最優先の実行先を選ぶ。担当が継続中なら、割り当てた実行先の使用量だけで95%の区切りと98%の停止を判断する。PM の周の中では、`scripts/pm-cycle.sh` が選んだ実行先を `~/.local/state/zero/claude-runtime-current` に書き、`scripts/usage-check.sh`（引数なし）と `scripts/agents.sh start` はそこから実行先を読む（`ZERO_CLAUDE_RUNTIME` は PM のシェルに渡らないため。#798）。連続運転の見張りが PM を起こした理由（`~/.local/state/zero/pm-wake.txt`）も作業フォルダの外にあるので、PM は `scripts/agents.sh wake` で読む。
- 運転を停止したまま、小さな作業コピーで固定版の Claude Code を試す。Read と Edit は NFS 越しに同じファイルを読み書きできること。Bash とフックは作業 VM で動き、シェルや一時ファイルのパスも通ること。禁止された操作は関門のフックで止まり、`scripts/agents.sh tell` が届くこと。バックグラウンドのコマンド、タイムアウト、切断の後にプロセスが残らず、作業 VM で `scripts/verify.sh --full` が通ることを確認する。固定版を変えるときもこの確認を行う。
- 作業 VM で `scripts/host/install-pm-loop.sh --prepare` を実行する。試験結果と停止済みの旧起動経路を確認した後、運転設定と `zero-pm-loop.service` を有効にする。初回は `journalctl -u zero-pm-loop.service` と担当の最終報告を確認する。作業 VM にあった旧認証は、移行した監視役までの疎通を確かめてから撤去する。
- 戻すときは `zero-pm-loop.service` を停止・無効にし、担当の停止を確認する。実行先設定と NFS は PM、担当、監視役が利用しなくなった後で取り外せる。クラウド方式へ戻す場合は [旧方式の切り替え手順](host-setup.md#クラウドへの切り替えと戻し方) を参照する。

## 起動時に渡す固定の文書

PM と担当が毎回読む文書は、実行 VM の `claude-transport.py` が起動時にまとめて渡す（`PM_DOCUMENTS`・`ROLE_DOCUMENTS`）。同じ役割の起動が1時間以内に続くと、この部分はキャッシュから読まれ、読むたびに払う費用が小さくなる。

- 渡すのは、その役割がいつも読む文書と節だけにする。仕事によって要る・要らないが分かれるものは、担当の定義（`.claude/agents/`）に「どんなときに読むか」を書く。再確認（差分だけ）の担当と、起動の少ない役割（`analyst`・`researcher`・`product-reviewer`・`dev-lead`）には渡さない。
- 節の見出しを変えるときは、表の見出しも同じPRで変える。表にある見出しが文書にないと、その役割には何も渡らず、担当が自分で読む（動きはするが、費用が戻る）。食い違いは `scripts/host/test-claude-transport.py` が見つける。文書だけのPRではこの試験は流れず、取り込んだ後の main のCIで落ちるので、見出しを変えるときは手元で流す。
- 表を変えたら、実行 VM の `claude-transport.py` を管理者が入れ直す。担当の定義を変えたときは、プロファイルも入れ直す。

## 担当の Bash で止まる形（#799）

プロファイルは `blockReadsOutsideWorkingDirectories` と `blockWritesOutsideWorkingDirectories` を有効にする（`install-claude-profile.sh`）。読み取りの範囲は、Bash のコマンドの字面から読む先を確かめる。確かめられない形は「人に尋ねる」になり、PM・担当は `--permission-prompts none` で動くので、尋ねずに断られる（承認する人はいない）。2026-12-15 に担当の実行環境で確かめた、止まる形と代わりの形：

| 止まる形 | 理由（断りの文） | 代わりの形 |
| --- | --- | --- |
| `cd web && npm ci`、`cd web && ls`（相対パスへの `cd` の後に続けるコマンド） | cd names a path that is computed at run time | `scripts/dev-app.sh deps`。画面の検査は `npm --prefix web run check`。ほかは作業コピーの根から相対パスで打つ（`ls web/package.json`）。`cd` するなら絶対パス |
| `"$jar"`・`$(…)`・`$?` などの変数・置き換えを含むコマンド | A variable in this command can't be checked before it runs | `scripts/dev-app.sh api`・`login`・`code`。値を使う処理はスクリプトの中に置く |
| `cd <絶対パス> && grep … *.md` のような、`cd` の後のワイルドカード | grep names a path that is computed at run time | 作業コピーの根からフォルダを指定して `grep -rn … <フォルダ>` |
| `{` と引用符を含むヒアドキュメント・`python3 -c` などのその場のコード | brace with quote character / runs inline code | Write でファイルに書く。Write のない担当は `scripts/dev-app.sh shot` |
| 作業フォルダの外（`/tmp` など）への Read・Write | 読み書きの範囲の外 | 作業コピーの中の作業場 `.dev-app/`（git の外。撮影・手順のファイル・API のログインの記録） |

`npm ci`・`scripts/…` の実行そのものは止まらない（auto モードは `Bash(npm *)` のような広い許可を外すが、判定（分類器）が依存部品の取り込みを通す）。広げる許可はなく、読み取りの範囲・拒否の一覧はそのまま保つ。止まる形を見つけたら、許可を広げる前に、スクリプトに口を足せないかを先に考える。

Claude Code の `CLAUDE_CODE_SHELL_PREFIX` は Bash とシェル形式のフックを包む。作業 VM に戻る専用 SSH 鍵は作業ユーザーの権限でコマンドを実行できる。許可パスは起動時の作業ディレクトリに適用されるので、実行 VM と戻りの鍵は作業 VM に対して信頼できる状態に保つ。CLI 更新時は、フックと作業ディレクトリ外の読み取り拒否を実機で確かめる。[環境変数](https://code.claude.com/docs/en/env-vars)・[権限](https://code.claude.com/docs/en/permissions)
