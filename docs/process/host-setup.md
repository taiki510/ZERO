# Windows 端末（Linux 仮想マシン）の準備

自律開発（Claude Code の PMと担当）と、GitHub Actions のセルフホストランナーを、オーナーの Windows 11 Home 端末の上の Linux 仮想マシンで動かすための手順。方針と理由は ADR-0010 にある。

この手順は、実機ではまだ試していない。うまくいかないときは、手順7の後に仮想マシンの中で Claude Code（`claude`）を起動し、この文書を読ませて一緒に進めると早い。

## 出来上がる構成

```
Windows 11 Home 端末
 └ VMware Workstation Pro
     └ 仮想マシン：Ubuntu Server 24.04 LTS（Windows とはファイルもクリップボードも共有しない）
         ├ ユーザー zero    ：Claude Code（PMと担当）、リポジトリ ~/ZERO、開発用DB（Docker）
         │                    PMの定例サイクルは systemd のタイマーで毎日 9時・15時・21時
         ├ ユーザー ghrunner：GitHub Actions のランナー3台（systemd のサービス）
         └ Docker Engine
```

仮想マシンには、オーナー本人の GitHub のログインを置かない。エージェントが使うのは、このリポジトリだけに権限を絞ったトークンだけ。

## 手順

### 1. VMware Workstation Pro を入れる

Broadcom のサイトでアカウントを作り、VMware Workstation Pro（無料）をダウンロードして入れる。

### 2. Ubuntu Server 24.04 LTS の ISO を取ってくる

Ubuntu の公式サイト（ubuntu.com の Download → Ubuntu Server）から、24.04 LTS の ISO ファイルをダウンロードする。

### 3. 仮想マシンを作る

VMware Workstation Pro で新しい仮想マシンを作り、手順2の ISO から起動する。

- CPU：8コア、メモリ：24GB、ディスク：200GB（必要に応じて増やす）
- ネットワーク：NAT
- 作った後の設定（仮想マシンの設定 → オプション）：共有フォルダを使わない。ゲストの分離で、ドラッグ＆ドロップとコピー＆ペーストを切る
- 仮想マシンの `.vmx` ファイルに `rtc.diffFromUTC = "0"` の1行を足す（仮想マシンを止めてから）。VMware は既定で日本時間を仮想マシンの時計に渡すが、Ubuntu はそれを世界標準時として読むため、起動直後の時刻が9時間進む。そのままだと、PMの定時起動が「時刻を過ぎた」と見なして、起動のたびに余計に1回動きうる

### 4. Ubuntu Server を入れる

インストーラーの質問には、基本的に既定のまま答える。次の2点だけ指定する。

- ユーザー名：`zero`（パスワードは sudo のときに使う）
- OpenSSH server を入れる（Windows のターミナルから `ssh zero@<仮想マシンのIPアドレス>` で入れるようになり、コマンドの貼り付けが楽になる。IPアドレスは仮想マシンの中で `ip -4 addr` で分かる）

### 5. エージェント用の GitHub のトークンを作る

GitHub（オーナーのアカウント）の Settings → Developer settings → Personal access tokens → Fine-grained tokens で、新しいトークンを作る。

- Repository access：Only select repositories で `taiki510/ZERO` だけ
- Permissions（Repository）：
  - Read and write：Contents、Pull requests、Issues、Workflows
  - Read-only：Actions、Administration（ランナーの状態を見るため）、Dependabot alerts
- 有効期限：1年など。期限の前に作り直す

作ったトークンは、1Password の保管庫 Claude に保存する。

### 6. リポジトリを取ってくる

仮想マシンの中で実行する。`gh auth login --with-token` では、手順5のトークンを貼り付けて Enter、続けて Ctrl-D を押す。

```bash
sudo apt-get update && sudo apt-get install -y gh git
gh auth login --with-token
gh repo clone taiki510/ZERO ~/ZERO
```

### 7. 道具を入れる

```bash
~/ZERO/scripts/host/setup-dev.sh
```

Docker Engine、GitHub CLI（新しい版）、.NET 10 SDK、Node.js 26、Claude Code を入れ、時刻帯を日本時間にする。数分かかる。終わったら、docker の権限を有効にするため、一度ログアウトしてログインし直す（`exit` してから入り直す）。

### 8. Claude Code にログインする

無人で長く動かすため、長期間使えるトークンを作る。Team プランのログインを使い、APIキー（従量課金）は使わない。

```bash
claude setup-token
```

表示されたトークンを 1Password の保管庫 Claude に保存し、次のコマンドで仮想マシンに置く（画面にも履歴にも残らない）。

```bash
read -rsp "トークン: " t && (umask 077 && printf 'CLAUDE_CODE_OAUTH_TOKEN=%s\n' "$t" > ~/.config/zero/claude.env) && unset t && echo
```

無人の Linux にはキーチェーンがないため、読み取り権限を本人だけにしたファイルに置く。正本は 1Password にある。

続けて、一度だけ `cd ~/ZERO && claude` で対話の画面を開き、このフォルダを信頼するかの確認に「はい」と答えて終える（`/exit`）。答えないままだと、無人の実行で `.claude/settings.json` の許可の一覧が無視され、PMが余計に止まる。

### 9. 動作を確かめる

```bash
cd ~/ZERO && scripts/verify.sh --full
```

すべて通れば、開発に要る道具とDBは動いている。

### 10. スナップショットを取る

VMware Workstation Pro で、仮想マシンのスナップショットを取る（名前は「ランナー登録前」など）。乗っ取りを疑うときや、壊れたときに、ここへ戻す（下の「作り直し方」）。

スナップショットは、外から来るコード（CIのジョブ）を動かす前のこの時点で取る。ランナーを登録した後に取ると、悪意あるコードが動いた後の状態を保存してしまうおそれがあり、戻したときにランナーの登録の記録が残って `setup-runner.sh` が何もしなくなる。

### 11. ランナーを登録する

GitHub のリポジトリの Settings → Actions → Runners → New self-hosted runner を開き、Linux・x64 を選ぶ。Configure の欄に出る `./config.sh --url ... --token XXXX` の `XXXX`（登録用トークン。1時間だけ有効）を控えておき、次を実行して、聞かれたら貼り付ける。

```bash
~/ZERO/scripts/host/setup-runner.sh 3
```

Settings → Actions → Runners で、3台が Idle（待機中）になっていれば成功。

### 12. CIの実行先をこの仮想マシンに切り替える

オーナーのアカウントで、リポジトリ変数 `CI_RUNS_ON` を作る。仮想マシンでは行わない。

- GitHub の画面で行う場合：Settings → Secrets and variables → Actions → Variables → New repository variable。名前は `CI_RUNS_ON`、値は `["self-hosted","linux","x64","zero"]`
- Windows 側の Claude Code（オーナーの GitHub のログインがあるもの）に頼む場合：「ランナーが動いたので CI_RUNS_ON を設定して」と伝える

次にPRが出たとき、GitHub の Actions の画面でランナーの名前（`<仮想マシン名>-1` など）が出れば、切り替わっている。

### 13. PMの定時起動を登録する

```bash
~/ZERO/scripts/host/install-pm-timer.sh
```

毎日 9時・15時・21時に、PMの定例サイクルが起動する。時刻を変えるときは `~/ZERO/scripts/host/install-pm-timer.sh "*-*-* 08,20:00:00"` のように実行し直す。最初の1回は、手で `~/ZERO/scripts/pm-cycle.sh` を実行して確かめるとよい。

### 14. Windows の再起動の後に、仮想マシンを自動で起動する（任意）

Windows の更新などで再起動すると、仮想マシンは止まったままになる。自動で起動したい場合は、Windows の「タスク スケジューラ」で次のタスクを作る。

- 基本タスクの作成 → トリガー：コンピューターの起動時
- 操作：プログラムの開始。プログラムは `C:\Program Files\VMware\VMware Workstation\vmrun.exe`（26H1 の場合。古い版では `C:\Program Files (x86)\...`）、引数は `-T ws start "<仮想マシンの .vmx ファイルの場所>" nogui`
- 作った後のプロパティで「ユーザーがログオンしているかどうかにかかわらず実行する」を選び、「パスワードを保存しない」にチェックを入れる。トリガーに「ログオン時」も足しておくと、起動時に失敗したときの保険になる（動いている仮想マシンへの start は何もせずに終わる）

2026-12-01 の構築では、この内容のタスク（名前「ZERO VM 自動起動」）を PowerShell の `Register-ScheduledTask` で登録し、ログオン中に手でタスクを動かして仮想マシンが起動することを確かめた。Windows を実際に再起動しての確認はまだ。電源につないでいるときにスリープしない設定（設定 → システム → 電源）にもしておく。

## 止め方・戻し方

- PMを止める：`docs/status/STATUS.md` の運転設定を「停止」にする。または `sudo systemctl disable --now zero-pm-cycle.timer`
- CIを GitHub のホストランナーに戻す（仮想マシンが使えないとき）：リポジトリ変数 `CI_RUNS_ON` を消す（GitHub の画面か、オーナーのアカウントで `gh variable delete CI_RUNS_ON --repo taiki510/ZERO`）。ホストランナーは無料枠（月2,000分）を消費する

## 作り直し方（乗っ取りを疑うとき）

ランナーは使い回されるので、悪意あるコードが一度でも動くと、以後のCIの結果を偽られうる（ADR-0010）。疑わしいときは次を行う。

1. リポジトリ変数 `CI_RUNS_ON` を消して、CIをホストランナーに戻す
2. GitHub で、エージェント用のトークンを削除する。Claude のトークンも無効にする（`claude setup-token` で作ったトークンを無効にする方法は【要確認】。新しいトークンを作るだけでは、古いものが有効なまま残るおそれがある）
3. Settings → Actions → Runners で、登録済みのランナーをすべて削除する
4. 仮想マシンを手順10のスナップショット（ランナー登録前）に戻す
5. 手順5（新しいトークンを作る）、`gh auth login --with-token` での再ログイン、手順8（Claude のトークン）、手順11（ランナー）、手順12（CIの切り替え）、手順13（PMの定時起動）をやり直す

## 保守サイクルで確かめること

- ランナーが Online か（`gh api repos/taiki510/ZERO/actions/runners --jq '.runners[] | "\(.name) \(.status)"'`）
- PMの定時起動の記録（`journalctl -u zero-pm-cycle.service --since today`）
- ディスクの使用量（`docker system df`。溜まっていたら `docker system prune`）
- GitHub のトークンと Claude のトークンの有効期限
- VMware Workstation Pro が最新か（Windows 側の作業なのでオーナーが確かめる。PMは月に1回、週次報告で確認を促す）。仮想マシンを境界にしている以上、仮想化ソフトの更新も守りの一部になる
