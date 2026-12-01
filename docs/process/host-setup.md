# Windows 端末（WSL2）の準備

自律開発（Claude Code の PMと担当）と、GitHub Actions のセルフホストランナーを、オーナーの Windows 端末の WSL2 で動かすための手順。方針と理由は ADR-0010 にある。

この手順は、Windows の実機ではまだ試していない。うまくいかないときは、手順3の後にこの端末で Claude Code（`claude`）を起動し、この文書を読ませて一緒に進めると早い。

## 出来上がる構成

```
Windows 端末
 ├ タスクスケジューラ
 │   ├ ZERO WSL keep-alive（ログオン時に WSL を起動し続ける）
 │   └ ZERO PM cycle（毎日 9時・15時・21時に PMの定例サイクルを起動）
 └ WSL2：Ubuntu 24.04（Windows のドライブは見えない・Windows のプログラムは起動できない）
     ├ ユーザー zero    ：Claude Code（PMと担当）、リポジトリ ~/ZERO、開発用DB（Docker）
     ├ ユーザー ghrunner：GitHub Actions のランナー3台（systemd のサービス）
     └ Docker Engine
```

## 手順

### 1. WSL2 と Ubuntu 24.04 を入れる

Windows の PowerShell を管理者として開き、次を実行して、言われたら再起動する。

```powershell
wsl --install -d Ubuntu-24.04
```

再起動後に Ubuntu が開いたら、Linux のユーザー名を `zero` にして、パスワードを決める（sudo のときに使う）。

### 2. リポジトリを取ってくる

Ubuntu の中で実行する。`gh auth login` では、GitHub.com・HTTPS・ブラウザでのログインを選び、表示されたコードを Windows のブラウザで入力する。このときはオーナー本人（taiki510）のアカウントでログインする（手順5でランナーを登録するのに管理権限が要るため）。

```bash
sudo apt-get update && sudo apt-get install -y gh git
gh auth login
gh repo clone taiki510/ZERO ~/ZERO
```

### 3. 道具を入れる

```bash
~/ZERO/scripts/host/setup-dev.sh
```

Docker Engine、GitHub CLI（新しい版）、.NET 10 SDK、Node.js 26、Claude Code を入れ、`/etc/wsl.conf` を設定する。数分かかる。

### 4. WSL を開き直す

Windows の PowerShell で次を実行し、Ubuntu を開き直す。`/etc/wsl.conf` の設定（systemd、Windows との切り離し）が反映される。

```powershell
wsl --shutdown
```

Ubuntu の中で、次が `systemd` と表示されれば反映されている。

```bash
ps -p 1 -o comm=
```

### 5. ランナーを登録する

```bash
~/ZERO/scripts/host/setup-runner.sh 3
```

ランナー3台を登録し、サービスとして起動する。最後に「CIの実行先をこの端末に切り替えますか」と聞かれたら `y` と答える。GitHub の Actions の設定でランナーが Idle（待機中）になっていれば成功。

### 6. エージェント用の GitHub のトークンに切り替える

エージェントには、オーナー本人のログインではなく、このリポジトリだけに権限を絞ったトークンを使わせる。

1. GitHub の Settings → Developer settings → Personal access tokens → Fine-grained tokens で、新しいトークンを作る。
   - Repository access：Only select repositories で `taiki510/ZERO` だけ
   - Permissions（Repository）：Contents・Pull requests・Issues・Workflows は Read and write、Actions・Dependabot alerts は Read-only
   - 有効期限：1年など。期限の前に作り直す
2. トークンを 1Password の保管庫 Claude に保存する。
3. Ubuntu の中で、ログインを切り替える。

```bash
gh auth logout
gh auth login --with-token     # トークンを貼り付けて Enter、続けて Ctrl-D
gh auth setup-git
gh auth status
```

### 7. Claude Code にログインする

無人で長く動かすため、長期間使えるトークンを作る。Team プランのログインを使い、APIキー（従量課金）は使わない。

```bash
claude setup-token
```

表示されたトークンを 1Password の保管庫 Claude に保存し、次のコマンドで端末に置く（画面にも履歴にも残らない）。

```bash
read -rsp "トークン: " t && (umask 077 && printf 'CLAUDE_CODE_OAUTH_TOKEN=%s\n' "$t" > ~/.config/zero/claude.env) && unset t && echo
```

無人の Linux にはキーチェーンがないため、読み取り権限を本人だけにしたファイルに置く。正本は 1Password にある。

### 8. 動作を確かめる

```bash
cd ~/ZERO && scripts/verify.sh --full
```

すべて通れば、開発に要る道具とDBは動いている。CIがこの端末で動くことは、次にPRが出たときに、GitHub の Actions の画面でランナーの名前（`<端末名>-1` など）が出ることで確かめる。

### 9. タスクスケジューラに登録する

Windows の PowerShell（管理者でなくてよい）で実行する。

```powershell
powershell -ExecutionPolicy Bypass -File \\wsl.localhost\Ubuntu-24.04\home\zero\ZERO\scripts\host\windows-tasks.ps1
Start-ScheduledTask -TaskName "ZERO WSL keep-alive"
```

PMの起動時刻を変えるときは、末尾に `-Times "08:00","20:00"` のように付けて実行し直す。

### 10. Windows の電源とログオン

- 電源につないでいるときにスリープしない設定にする（設定 → システム → 電源）。
- WSL はログオン時に起動するので、Windows の更新で再起動した後は、ログオンするまでランナーとPMが止まる。画面のロックはしてよい。

### 11. 初回のPMサイクルを手で起動する

```bash
~/ZERO/scripts/pm-cycle.sh
```

結果は画面と `~/.local/state/zero/pm-cycles/` に出て、使用量と所要時間は `docs/status/run-costs.md` に記録される。定時の起動の記録は `~/.local/state/zero/pm-cycle.log` にたまる。

## 止め方・戻し方

- PMを止める：`docs/status/STATUS.md` の運転設定を「停止」にする。またはタスクを止める：`Disable-ScheduledTask -TaskName "ZERO PM cycle"`
- CIを GitHub のホストランナーに戻す（Windows 端末が使えないとき）：オーナー本人のアカウントで `gh variable delete CI_RUNS_ON --repo taiki510/ZERO`。ただし、ホストランナーは無料枠（月2,000分）を消費する

## 保守サイクルで確かめること

- ランナーが Online になっているか（`gh api repos/taiki510/ZERO/actions/runners`）
- ディスクの使用量（`docker system df`。溜まっていたら `docker system prune`）
- GitHub のトークンと Claude のトークンの有効期限
