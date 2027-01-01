# ローカル Claude Code の実行環境

作業 VM は Git の作業コピー、PM の連続運転、担当の状態と連絡、独立監視役を受け持つ。軽量 VM は開発用の Claude Code を起動し、Claude のサービスと通信する。実行環境には、それを利用する開発用アカウントの認証情報を置く。作業 VM は実行環境を1つから登録できる。

CI は GitHub のホストランナーで動き、作業 VM では動かない（ADR-0061）。作業 VM の負荷は、PM・担当・監視役と、担当の手元の試験で決まる。手元の重い試験の同時実行は `heavy-slot.sh` で抑える。割り当ての目安は作業 VM が20 vCPU・40 GiB、実行 VM が2 vCPU・4 GiB・ディスク30 GB以上（下の「実行 VM のディスク」）。電源断が必要な割り当ての変更は、連続運転を止め、動いている担当がいないときに行う。

## 作業 VM

1. `zero-pm-loop.service` と旧クラウド起動サービスを無効にし、クラウドの定期実行を無効にする。既に始まった担当は最終報告・プッシュを確認する。運転設定は「停止」のまま準備する。
2. Linux の NFSv4 を用意し、PM と担当の作業コピーが入る `~/ZERO`、監視役を移す場合の `~/ZERO-audit`、Claude 内部用の一時ファイルとシェルのスナップショットだけを公開する。エクスポート先は実行 VM の固定プライベート IP ごとに指定し、`rw,sync,all_squash,anonuid=<作業ユーザーのUID>,anongid=<作業ユーザーのGID>,no_subtree_check` を使う。TCP 2049 もこの IP だけから許す。作業ユーザーのホーム全体、認証の設定、担当の状態ディレクトリはエクスポートしない。作業コピーの外から読む機密の設定は、作業 VM 上の Bash とフックだけに渡す。
3. レビュー済みの `scripts/host/claude-transport.py` を、管理者が `/usr/local/libexec/zero/` にインストールする。実行環境からの専用公開鍵は、作業ユーザーの `authorized_keys` に以下の形式で入れる。IP、公開鍵、設定パスは VM 内で補う。

   ```text
   from="<実行VMのIP>",restrict,command="/usr/bin/python3 /usr/local/libexec/zero/claude-transport.py receive-shell /etc/zero/claude-workspace.json" ssh-ed25519 <公開鍵>
   ```

   `/etc/zero/claude-workspace.json` には許す作業ディレクトリを実際の絶対パスで置く。例は `{"roots":["/home/zero/ZERO","/home/zero/ZERO-audit"]}`。監視役を移さない間はその作業コピーを省く。ここで動く Bash とフックは作業ユーザーの権限を使う。
4. `~/.config/zero/claude-runtime.ssh` に実行環境ごとの SSH 設定を置く。各 `Host` に `HostName`、`User`、`IdentityFile`、`IdentitiesOnly yes`、`UserKnownHostsFile` を指定する。ホスト鍵は VM コンソールの記録と照合する。起動専用の鍵は後述の強制コマンドにだけ登録する。実行環境の別名を優先順に1行ずつ `~/.config/zero/claude-runtimes` に書く。設定ファイルと鍵は作業ユーザーのホームに置く。
5. PM は Sonnet・`high` で起動する（`scripts/pm-cycle.sh` で決めている。2026-12-16 オーナー判断。`pm.env` に `ZERO_PM_MODEL` が残っていても使わない）。担当は役割定義・チケットのリスク・差分による既存の選び方を使う。監視役を移す場合は `ZERO_AUDIT_CLAUDE_RUNTIME` にその実行先の別名を指定し、`ZERO_AUDIT_EXTERNAL_WAKE` を外す。監視役は opus で起動する（`scripts/host/audit-cycle.sh` で決めている。#138）。実行 VM の `claude-transport.py` がこの指定を断る古い版だと、監視役はモデルの指定なしで動き、`~/.local/state/zero/audit.log` と日々の報告にそう書く。管理者が入れ直すと直る（入れ直し方と版の比べ方は「SSH の接続が断られるとき」の節の終わり）。

## 実行 VM

1. Claude 専用の一般ユーザーを作る。管理者権限、Docker グループ、CI ランナー、GitHub の認証は持たせない。Linux の `python3`、`openssh-client`、`openssh-server`、`nfs-common`、`curl`、`git` と、検証対象の Claude Code 固定版を入れる。固定版の実行ファイルと `claude-transport.py`・`claude-shell.sh` を管理者所有で `/usr/local/libexec/zero/` に置く。
2. WARP を必要とする環境では Linux 版の接続を確認し、管理ユーザーで `bash scripts/host/install-wake-egress.sh <専用ユーザー> <作業VMのIPv4>` を実行する。作業 VM 宛ての SSH と NFSv4 だけをプライベート側に通す。専用ユーザーで Cloudflare の `cdn-cgi/trace` が `warp=on` を返すこと、WARP を切断した状態で外部 IPv4・IPv6 へ疎通しないことを確認し、WARP を再接続する。
3. NFS は `vers=4.2,proto=tcp,nosuid,nodev` を指定し、作業 VM と同じ絶対パスにマウントする。実行ユーザーには、マウント先の親にディレクトリを通過する権限を付ける。作業コピーの所有者と実行ユーザーの UID は分ける。Claude Code が内部で起動する Git は、管理者所有のプロファイルに置く `git` の転送スクリプトから作業 VM で実行する。実行 VM の Git に `safe.directory` の例外は置かない。
   - Claude の一時ファイルのディレクトリに作業 VM 側から `.zero-shared` を置く。Claude Code は一時ディレクトリ `claude-<UID>` の所有者が実行ユーザーか確かめる。NFS で見える所有者と実行ユーザーの UID が異なる場合は、一時ファイル用の NFS だけを別パスにマウントし、`bindfs` の `force-user`・`force-group`・`mirror-only` で実行ユーザーに対応付けて、作業 VM と同じ絶対パスに見せる。両方のマウントを永続化し、`stat -c %u` が実行ユーザーの UID を返すことを確かめる。
   - 実行ユーザーの Claude 設定ディレクトリはローカルに保つ。共有する `shell-snapshots` と `session-env` は、両 VM で同じ絶対パスから参照できるようにする。
   - レビュー済みの版から `CLAUDE.md`・`.claude/settings.json`・`.claude/agents/`・`.claude/skills/` を管理者の作業用ディレクトリに用意し、実行 VM で `sudo bash scripts/host/install-claude-profile.sh <レビュー済み作業コピー> <専用ユーザー> <共有一時ディレクトリ>` を実行する。管理者所有の設定を専用ユーザーの `~/.claude` に bind マウントする。権限、フック、役割、手順書はこのプロファイルから読む。作業コピーの設定は読み込まず、Claude Code のファイルツールも作業ディレクトリ内に制限する。中継プログラムは、PM と担当の起動のときに、作業コピーにある決まった文書（下の「起動時に渡す固定の文書」）を1つにまとめ、Claude Code の `--append-system-prompt-file` で渡す。どれかを読めなければ渡さず、PM・担当が自分で読む。プロファイルの設定・役割・手順書を変えるときは、レビュー後に各実行 VM のプロファイルを更新して疎通を確かめる。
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
6. 会話記録の保存期間とログの上限を入れる。管理者が、レビュー済みの作業コピーで `sudo bash scripts/host/install-storage-limits.sh <専用ユーザー>` を実行する。WARP を後から入れたときは、もう一度流す。中身と確かめ方は次の節にある。

## 実行 VM のディスク

2026-12-30 に、ディスク（12 GB）が満杯になって PM の連続運転が止まった。埋めていたのは、Claude Code の会話記録（よく動く日は1日1.2〜1.6 GB）と、WARP の記録がほとんどを占めるシステムのログだった（#1446）。

| 項目 | 値 | 決めている場所 |
| --- | --- | --- |
| ディスクの大きさ | 30 GB以上。よく使う実行先は60 GB（2026-12-30 の実機は m2 が60 GB、m1 が30 GB） | `scripts/host/new-wake-vms.ps1` の `-DiskGB`（既定は30。それより小さくはできない） |
| 会話記録（`~/.local/state/zero/claude-profile/projects`） | 7日。毎日の `systemd-tmpfiles-clean.timer` が消す | `/etc/tmpfiles.d/zero-claude-projects.conf` |
| journal（システムのログ） | 合計200 MBまで | `/etc/systemd/journald.conf.d/10-zero-size.conf` |
| WARP の記録（WARP を使う VM だけ） | syslog に重ねて書かない。journal には残る | `/etc/rsyslog.d/10-zero-warp.conf` |

下の3つは `scripts/host/install-storage-limits.sh` が入れる。何度流しても同じ結果になり、設定が入っている VM にも、専用ユーザーのセッションが動いている間にも流せる。流したときに、7日を過ぎた会話記録はその場で消える。値を変えるときは、スクリプトとこの表を一緒に変えて流し直す。

入れた後に、実行 VM で確かめる。

```bash
df -h /
systemctl list-timers systemd-tmpfiles-clean.timer
systemd-analyze cat-config systemd/journald.conf | grep SystemMaxUse
journalctl --disk-usage
sudo tail -n 1000 /var/log/syslog | grep -c warp-svc
```

最後の数は、設定の後に書かれた行だけになれば0になる。`/var/log/syslog` にそれまで書かれた分は、ログの入れ替え（logrotate）で消えるまで残る。

### ディスクを広げる

Windows の端末で、VM の管理者が行う。

1. `~/.config/zero/claude-runtimes` でその実行先を `off` にし（「アカウントの休止・使用率の変更」）、動いている PM・担当・監視役が終わるのを待つ。
2. 空きがほとんどないときは、先に実行 VM で `sudo journalctl --vacuum-size=200M` を流して少し空ける。空きが0のままだと、起動のときに領域を広げる処理も失敗しうる。
3. 実行 VM で `sudo shutdown -h now` を流し、VMware の画面で電源が切れたことを確かめる。スナップショットがある VM のディスクは広げられないので、先に消す。
4. 控えとして、VM のフォルダを丸ごと別の場所に写す。控えには Claude の認証も入っているので、ほかの人に渡さない。
5. PowerShell で広げる（例は60 GB。小さくはできない）。

   ```powershell
   & 'C:\Program Files\VMware\VMware Workstation\vmware-vdiskmanager.exe' -x 60GB 'C:\VMs\<VM名>\disk.vmdk'
   ```

6. VM を起動し、`df -h /` で領域が広がったことを確かめる。Ubuntu のクラウド用イメージは、起動のときに cloud-init が領域を広げる。広がっていなければ、`findmnt -no SOURCE /` で装置の名前を確かめて手で広げる（`/dev/sda1`・ext4 の例）。

   ```bash
   sudo growpart /dev/sda 1
   sudo resize2fs /dev/sda1
   ```

7. 作業 VM で `ZERO_CLAUDE_RUNTIME=<別名> scripts/usage-check.sh` が通ることを確かめ、実行先を `on` に戻す。問題がなければ控えを消す。

## アカウントの休止・使用率の変更

作業 VM の運転ユーザーで `nano ~/.config/zero/claude-runtimes` を開き、登録済みの別名の行を編集する。上から順に、稼働中で使用率に余裕のある実行先が選ばれる。

```text
<登録済みの別名> <on または off> 5h=<区切り>/<停止> weekly=<区切り>/<停止>
```

- `off` にすると、その実行先での PM・担当・監視役の新規起動と使用量の問い合わせを止める。実行中の担当には連続運転の次の見張りで区切りを送り、猶予（既定10分）を過ぎた担当を止める。起動済みの PM と監視役はその回を終える。`on` に戻せば次の選定から使える。SSH 設定・認証・登録順と、行に書いた数字はそのまま保てる。
- 各組は使用率のパーセントを `区切り/停止` の順に書く。各値は1〜100の整数で、停止は区切り以上とする。どちらかの枠が区切りに達すると、その実行先での新規起動を止め、担当に終了を依頼する。停止に達した担当は直ちに止める。監視役の新規起動には、従来の監視役用上限とその実行先の区切りのうち低い方が効く。
- 別名だけの既存行は `on` として扱う。`5h`・`weekly` はそれぞれ省略でき、省略した枠は `pm.env` の `ZERO_USAGE_LIMIT_*`・`ZERO_USAGE_STOP_*`（未設定なら95/98）を使う。
- 保存後、作業 VM のリポジトリで `scripts/usage-check.sh --accounts` を実行すると、Claude の使用枠を消費せずに、登録順と PM・担当に効く値を確認できる。設定の誤りはファイル名と行番号で表示され、修正まで新規起動を保留する。
- 設定は次の起動判定と見張りで読み直す。連続運転が待機中なら、原則として担当の確認間隔（既定60秒）で変更を拾う。全行を `off` にすると、連続運転は実行先が再び有効になるまで待つ。リポジトリ全体の運転設定は従来どおり優先される。
- 実際の登録名、稼働状態、しきい値は作業 VM のホームに置く。Git の管理対象には含めない。

## 確認と切り替え

- 作業 VM から `ZERO_CLAUDE_RUNTIME=<別名> scripts/usage-check.sh --kv` を実行し、稼働中の実行先の使用量が読めることを確かめる。PM は両方の枠が設定した区切りを下回る最優先の実行先を選ぶ。動いている担当には、割り当て時の実行先の使用量と現在の設定で区切り・停止を判断する。
- PM の周の中では、`scripts/pm-cycle.sh` が選んだ実行先を `~/.local/state/zero/claude-runtime-current` に書き、`scripts/usage-check.sh`（引数なし）と `scripts/agents.sh start` はそこから実行先を読む（`ZERO_CLAUDE_RUNTIME` は PM のシェルに渡らないため。#798）。連続運転の見張りが PM を起こした理由（`~/.local/state/zero/pm-wake.txt`）も作業フォルダの外にあるので、PM は `scripts/agents.sh wake` で読む。
- 運転を停止したまま、小さな作業コピーで固定版の Claude Code を試す。Read と Edit は NFS 越しに同じファイルを読み書きできること。Bash とフックは作業 VM で動き、シェルや一時ファイルのパスも通ること。禁止された操作は関門のフックで止まり、`scripts/agents.sh tell` が届くこと。バックグラウンドのコマンド、タイムアウト、切断の後にプロセスが残らず、作業 VM で `scripts/verify.sh --full` が通ることを確認する。固定版を変えるときもこの確認を行う。
- 作業 VM で `scripts/host/install-pm-loop.sh --prepare` を実行する。試験結果と停止済みの旧起動経路を確認した後、運転設定と `zero-pm-loop.service` を有効にする。初回は `journalctl -u zero-pm-loop.service` と担当の最終報告を確認する。作業 VM にあった旧認証は、移行した監視役までの疎通を確かめてから撤去する。
- 戻すときは `zero-pm-loop.service` を停止・無効にし、担当の停止を確認する。実行先設定と NFS は PM、担当、監視役が利用しなくなった後で取り外せる。クラウド方式へ戻す場合は [旧方式の切り替え手順](host-setup.md#クラウドへの切り替えと戻し方) を参照する。

## 起動時に渡す固定の文書

PM と担当が毎回読む文書は、実行 VM の `claude-transport.py` が起動時にまとめて渡す（`PM_DOCUMENTS`・`ROLE_DOCUMENTS`）。同じ役割の起動が1時間以内に続くと、この部分はキャッシュから読まれ、読むたびに払う費用が小さくなる。

- 渡すのは、その役割がいつも読む文書と節だけにする。仕事によって要る・要らないが分かれるものは、担当の定義（`.claude/agents/`）に「どんなときに読むか」を書く。再確認（差分だけ）の担当と、起動の少ない役割（`analyst`・`researcher`・`product-reviewer`・`dev-lead`）には渡さない。
- 節の見出しの名前を変えるときは、表の見出しも同じPRで変える（後ろの「（…）」の注記は照らさないので、日付や出どころは変えてよい）。表にある見出しが文書にないと、その役割には何も渡らず、担当が自分で読む（動きはするが、費用が戻る）。食い違いは `scripts/host/test-claude-transport.py` が見つける。文書だけのPRではこの試験は流れず、取り込んだ後の main のCIで落ちるので、見出しを変えるときは手元で流す。
- 表を変えたら、実行 VM の `claude-transport.py` を管理者が入れ直す。担当の定義を変えたときは、プロファイルも入れ直す。

## SSH の接続が断られるとき（#990）

担当の Bash とフックは、1つごとに新しい SSH 接続で作業 VM に戻る。Bash 1回で、直前のフック4本が同時に接続する（Edit・Write は3本、ほかの道具は2本。ほかにコマンド自体と直後のフックの接続がある）。sshd は、認証が終わっていない接続が既定で10を超え始めると、新しい接続を確率で断る（`MaxStartups` の既定値 `10:30:100`）。担当が数人いて Bash を並べて打つと届き、`Connection closed by … port 22` と出る。`onFailure: block` の付いたフック（`guard-…`・`agent-role.sh`）は「止める」側に倒れ、コマンドは動かない。連絡と使用量のフック（`agent-inbox.sh`・`cloud-agent-budget.sh`）には付いていないので、失敗してもコマンドは動く。

担当には、起動の指示（`scripts/agents.sh`）で、Bash・Edit・Write を並べて呼ばないことと、実行前のフックの接続の失敗は打ち直すことを伝えている。これは減らすための避け方で、直しではない。

- 中継プログラムは、要求を ssh が1バイトも読まずに失敗したときだけ、間を空けて打ち直す（初めの接続から約4秒まで）。受け側は要求を読み終えるまで何も動かさないので、同じコマンドが2回動くことはない。打ち直しても通らなければ、今までどおり失敗で終え、フックはコマンドを止める。途中まで渡った可能性があるときは打ち直さない。
- 打ち直すと、標準エラーに `SSH failed before the command was sent; retrying.` と出る。その後の出力が普通なら、コマンドは1回だけ動いている。
- 上限は作業 VM の sshd で上げる。管理者が次を行う（既存の接続は切れない）。

  ```bash
  printf 'MaxStartups 60:30:200\n' | sudo tee /etc/ssh/sshd_config.d/10-zero-startups.conf
  sudo sshd -t
  sudo systemctl reload ssh
  sudo sshd -T | grep -i maxstartups
  ```

- 断られた記録は、作業 VM で `journalctl -u ssh --since today --grep MaxStartups` を実行すると読める。
- `claude-transport.py` を変えたら、管理者が各実行 VM の `/usr/local/libexec/zero/` に入れ直す。取り込んだだけでは効かない。
- `claude-git.sh`（Claude Code が内部で動かす Git の中継。プロファイルの `bin/git`）を変えたら、管理者が各実行 VM で `install-claude-profile.sh` を流し直す（「実行 VM」の3）。取り込んだだけでは効かない（#1534）。
- 入っている版が新しいかは、管理者が実行 VM で、レビュー済みの作業コピーと比べる（何も出なければ同じ）。

  ```bash
  cmp /usr/local/libexec/zero/claude-transport.py scripts/host/claude-transport.py
  ```

## `Claude transport failed` と出るとき（#1224）

「使用量を測れない」が続くときは、まず実行 VM の空き容量を `df -h /` で確かめる。満杯だと一時フォルダを作れず、`FileNotFoundError` で失敗する（#1438）。空きがなければ「実行 VM のディスク」の節の設定が入っているかを見て、足りなければ広げる。

中継プログラムが失敗すると、標準エラーに1行出して終了コード125で終わる。`scripts/usage-check.sh` は、同じ行を「測れない」の理由（`--kv` の `reason=`）にも入れる。

```text
Claude transport failed (FileNotFoundError) in receive-launch at run_child:330, file: claude.
```

- `in`：失敗した側。`launch` は作業 VM、`receive-launch` は実行 VM。`shell` は実行 VM、`receive-shell` は作業 VM（担当の Bash とフック）。
- `at`：失敗した関数と行。行番号は、その VM に入っている版のもの。
- `file`：パスの代わりの決まった名前。パスとエラーの文は秘密を含みうるので出さない。

| `file` | 確かめるもの |
| --- | --- |
| `receiver config` | 受け側の設定（`/etc/zero/claude-runtime.json`・`claude-workspace.json`） |
| `claude`・`token`・`shared`・`profile`・`audit_root` | 受け側の設定の同じ名前の項目が指すファイル・フォルダ（その中のファイルも含む） |
| `WARP egress guard` | `/etc/zero/wake-egress.nft` |
| `ssh`・`bash`・`curl`・`systemctl`・`mountpoint` | その名前のコマンド |
| `not named` | エラーにファイル名がない。一時フォルダを作れないとき（空き容量がない場合を含む）はこれになる |
| `other` | 上のどれでもない。`at` の関数から探す（`workspace` なら作業ディレクトリか `roots`） |

- `shared`・`profile`・`audit_root` は、指す先の途中のフォルダがないときや、リンクの先で失敗したときは `other` と出る。`at` が `receive`・`trusted_profile` なら、この3項目も確かめる。`claude`・`token` は、そのときも項目の名前で出る。
- `in receive-launch` のような場所が付かず `(FileNotFoundError).` で終わるときは、その側の中継プログラムが古い。管理者が入れ直す。
- PM の周は、測れない実行先を飛ばして次の実行先を選ぶ。次の周で「続行」に戻っても、失敗した実行先が直ったとは限らない。`ZERO_CLAUDE_RUNTIME=<別名> scripts/usage-check.sh` で実行先ごとに確かめる。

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
