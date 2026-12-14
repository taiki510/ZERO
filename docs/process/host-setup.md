# Windows 端末（Linux 仮想マシン）の準備

GitHub Actions のセルフホストランナーと監視役（と、仮想マシンで動かすときの自律開発の PM と担当）を、オーナーの Windows 11 Home 端末の上の Linux 仮想マシンで動かすための手順。方針と理由は ADR-0010 にある。2026-12-12 から、自律開発の PM と担当は開発メンバーのアカウントのクラウドで動かし、この仮想マシンの PM の連続運転（手順13）は止めている（「クラウドへの切り替えと戻し方」。#686）。オーナーの Mac は、オーナーと直接話すセッション（オーナー起点の変更）にだけ使う（末尾の「オーナーの端末」。#232）。

2026-12-01 に旧 `zero-vm` で基本設定を確認した。現在の CI 用 VM は `zero-vm-v2` で、クラウド PM の起こし役には専用 VM を使う。クラウド運転中に VM 上の連続運転を設定する必要はない。構築・再開の手順は「メンバー専用の起こし役」を参照する。

## 出来上がる構成

```
Windows 11 Home 端末
 └ VMware Workstation Pro
     ├ zero-vm-v2    ：CI ランナー3台、Docker、独立監視役
     ├ zero-wake-m1  ：m1 のクラウド PM を起こす、通常の Windows 回線
     └ zero-wake-m2  ：m2 のクラウド PM を起こす、Cloudflare WARP 経由
```

仮想マシンには、オーナー本人の GitHub のログインを置かない。エージェントが使うのは、エージェント専用の GitHub のアカウント `taiki510-agent`（このリポジトリだけの共同作業者）のトークンだけ（手順5）。

## 手順

### 1. VMware Workstation Pro を入れる

Broadcom のサイトでアカウントを作り、VMware Workstation Pro（無料）をダウンロードして入れる。

### 2. Ubuntu Server 24.04 LTS の ISO を取ってくる

Ubuntu の公式サイト（ubuntu.com の Download → Ubuntu Server）から、24.04 LTS の ISO ファイルをダウンロードする。

### 3. 仮想マシンを作る

VMware Workstation Pro で新しい仮想マシンを作り、手順2の ISO から起動する。

- 現在の CI 用 VM は16 vCPU（プロセッサ数1・コア数16）、32 GiB RAM、200 GBのディスクを使用する。VM 上で PM と担当も動かしていた時期は40 GiBを割り当てていた。専用の起こし役 VM の割り当ては後述する。
- ネットワーク：NAT
- 作った後の設定（仮想マシンの設定 → オプション）：共有フォルダを使わない。ゲストの分離で、ドラッグ＆ドロップとコピー＆ペーストを切る
- 仮想マシンの `.vmx` ファイルに `rtc.diffFromUTC = "0"` の1行を足す（仮想マシンを止めてから）。VMware は既定で日本時間を仮想マシンの時計に渡すが、Ubuntu はそれを世界標準時として読むため、起動直後の時刻が9時間進む。そのままだと、記録の時刻がずれ、使用量の上限で区切ったときに枠のリセットまで待つ時間の計算もずれる
- Windows 側で、VMware を省電力の制御から外す。第12世代以降の Intel の CPU では、VMware の画面が背面にある（または画面なしで動かす）と、Windows が仮想マシンを省電力のコアに寄せて遅くする。この端末では Windows の仮想化基盤（Hyper-V）の上で VMware が動くため（VMware の記録に「Hyper-V detected」と出る）、仮想マシンの計算も Windows が割り振り、影響を受けやすい。管理者として開いた PowerShell で `powercfg /powerthrottling disable /path "C:\Program Files\VMware\VMware Workstation\x64\vmware-vmx.exe"` を実行し、電源プランを高パフォーマンスにする（`powercfg /setactive SCHEME_MIN`。使えなければ 設定 → システム → 電源 の「電源モード」を「最適なパフォーマンス」に）
- 割り当てを後から変えるときは、PMの連続運転と担当を止め（担当は連続運転のサービスの中で動くので、サービスを止めると一緒に止まる）、ゲストをシャットダウンしてから、仮想マシンの設定（または `.vmx` の `numvcpus`・`cpuid.coresPerSocket`・`memsize`）を変えて起動する

### 4. Ubuntu Server を入れる

インストーラーの質問には、基本的に既定のまま答える。次の2点だけ指定する。

- ユーザー名：`zero`（パスワードは sudo のときに使う）
- OpenSSH server を入れる（Windows のターミナルから `ssh zero@<仮想マシンのIPアドレス>` で入れるようになり、コマンドの貼り付けが楽になる。IPアドレスは仮想マシンの中で `ip -4 addr` で分かる）

### 5. エージェント用の GitHub のアカウントとトークンを用意する

エージェントは、オーナーの `taiki510` ではなく、専用のアカウント `taiki510-agent` で GitHub に書き込む（2026-12-02 から。`docs/process/workflow.md` の「オーナーの判断として扱うのは」、ADR-0017）。`owner-approved` を付けたのがオーナー本人かの確かめ（`.claude/hooks/check-merge-ready.sh`）も、「`taiki510` の書き込みだけをオーナーの判断として扱う」決まりも、エージェントのトークンが `taiki510-agent` のものであることを前提にしている。トークンをオーナーのアカウントで作ると、この2つが両方とも効かなくなるので、ここでは必ず `taiki510-agent` で作る。

1. （初めてのときだけ）`taiki510-agent` を、リポジトリの共同作業者にする
   - オーナーが、`taiki510` でログインしたブラウザで、`taiki510/ZERO` の Settings → Collaborators → Add people から `taiki510-agent` を招待する。個人のリポジトリの共同作業者は、書き込みの権限（write）になる。管理の権限（admin）は与えない
   - `taiki510-agent` でログインし直し、招待を受け入れる（届いたメールのリンクか、`https://github.com/taiki510/ZERO/invitations`）
   - `taiki510-agent` は、ほかのリポジトリの共同作業者にも、組織（Organization）の一員にもしない。次のトークンは `taiki510-agent` が触れるすべてのリポジトリに効くので、トークンの範囲はこのアカウントが触れる範囲で絞る
2. `taiki510-agent` でログインした状態で、Settings → Developer settings → Personal access tokens → Tokens (classic) → Generate new token (classic) で、新しいトークンを作る。作る前に、画面の右上のアイコンで、ログインしているのが `taiki510-agent` であることを確かめる
   - Scopes：`repo`、`workflow`、`read:org` の3つだけ。2026-12-06 に仮想マシンで使っているトークンと同じ組み合わせ（`gh api -i user` の `X-OAuth-Scopes`）。`workflow` は `.github/workflows/` を変えるPRのプッシュに要る。`gh auth login` の説明は `gist` も最小に挙げるが、エージェントは gist を使わず、今のトークンは `gist` なしで動いている
   - 有効期限：1年など。期限の前に作り直す
   - fine-grained token（リポジトリと権限を細かく選べる新しい形式）は使えない。共同作業者として入っている他人のリポジトリ（`taiki510/ZERO` は `taiki510` のもの）に fine-grained token で書き込むことは、GitHub の文書が「まだ埋まっていない機能の差」に挙げている（「Managing your personal access tokens」、2026-12-06 に確認）
3. 作ったトークンは、1Password の保管庫 Claude に、`taiki510-agent` のものと分かる名前で保存する

`taiki510-agent` は管理の権限を持たないので、このトークンでは、リポジトリの設定、シークレット、リポジトリ変数、ランナーの一覧（`gh api repos/taiki510/ZERO/actions/runners`）は見られず、変えられない。これらは、オーナーが自分のアカウント（`taiki510`）で、GitHub の画面か自分で打つコマンドで行う（手順11・12）。Claude Code（オーナーの端末のセッションを含む）には頼まない（`docs/process/workflow.md` の「オーナーの端末のセッション」。#353）。

### 6. リポジトリを取ってくる

仮想マシンの中で実行する。`gh auth login --with-token` では、手順5のトークンを貼り付けて Enter、続けて Ctrl-D を押す。

```bash
sudo apt-get update && sudo apt-get install -y gh git
gh auth login --with-token
gh api user --jq .login
```

最後のコマンドが `taiki510-agent` と出ることを確かめる。`taiki510` など別の名前が出たら、オーナーのアカウントのトークンを貼り付けている。先に進まず、`gh auth logout` してから、手順5の2のトークンでログインし直す。`taiki510-agent` と出たら、リポジトリを取ってくる。

```bash
gh repo clone taiki510/ZERO ~/ZERO
```

### 7. 道具を入れる

```bash
~/ZERO/scripts/host/setup-dev.sh
```

Docker Engine、GitHub CLI（新しい版）、.NET 10 SDK、Node.js 26、Claude Code を入れ、時刻帯を日本時間にする。数分かかる。終わったら、docker の権限を有効にするため、一度ログアウトしてログインし直す（`exit` してから入り直す）。

画面の確かめ用のブラウザ（担当が画面を開いて撮影する道具と、ブラウザの通し試験。#165）は、Chromium・共有ライブラリ・日本語のフォントの入った Playwright の公式コンテナのイメージ（`deploy/compose.yaml` の `browser`）を使う。仮想マシンには何も入れないので、sudo は要らない。初回は docker の権限がまだないので取ってこないが、ログインし直した後に `setup-dev.sh` をもう一度実行するか、手順9で取ってくる（約3.6GB）。

すでに動いている仮想マシンに後から足すときは、何もしなくてよい（sudo も要らない）。担当が初めて `scripts/dev-app.sh browse`・`e2e` を動かしたときに、Docker がイメージを取ってくる。先に取っておくなら、利用者 zero で `cd ~/ZERO && git pull && docker compose -f deploy/compose.yaml pull browser` を実行する。ランナー（利用者 ghrunner）は同じ Docker を使うので、別に入れなくてよい。

#### FHIR パッケージ（製品の検証の試験。#307）

製品の検証の試験（`tests/Zero.Api.Tests/FhirApi/Interchange/`）は、FHIR 本体・JP Core・JP の用語集のパッケージ（tgz、合わせて約22MB）を、リポジトリの外（環境変数 `ZERO_FHIR_PACKAGES`、既定 `~/.cache/zero-fhir/packages`）に置いて読む。試験の部品が初回に `scripts/fetch-fhir-packages.sh` を呼び、`packages.fhir.org`・`jpfhir.jp` から取得して SHA-256 を照合する（取得済みで合えば外に出ない）。担当（利用者 zero）とランナー（利用者 ghrunner）は、それぞれのホームフォルダに取得する。何もしなくてよい（2026-12-10 にこの仮想マシンから両方に届くことを確かめた）。

仮想マシンから外へ出られなくなったときは、外へ出られる所で `scripts/fetch-fhir-packages.sh` を実行し、できた3つの tgz を、利用者ごとの置き場所（`~zero/.cache/zero-fhir/packages`・`~ghrunner/.cache/zero-fhir/packages`）に写す。取得できない・SHA-256 が合わないと、検証の試験は飛ばさずに失敗する（`docs/specs/fhir-interchange.md` 7.1。クラウドのセッションだけの例外は、下の「クラウドの環境（ZERO env）」）。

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

続けて、一度だけ対話の画面を開き、このフォルダを信頼するかの確認に「はい」と答えて終える（`/exit`）。答えないままだと、無人の実行で `.claude/settings.json` の許可の一覧が無視され、PMが余計に止まる。開くときは、次のように、上で置いたトークンを先に読み込む。

```bash
cd ~/ZERO && (. scripts/host/load-env.sh && zero_claude claude)
```

`zero_claude` は、トークンを環境変数ではなくパイプから Claude に渡す（環境変数で渡すと、Claude が動かすコマンドから `/proc` 経由で読めるため。ADR-0020）。

トークンを読み込まずに開くとログインを求められ、そこで `/login` すると、トークンとは別の長く使える資格情報が `~/.claude/.credentials.json` に増えてしまう。

### 9. 動作を確かめる

```bash
cd ~/ZERO && scripts/verify.sh --full
```

すべて通れば、開発に要る道具とDBは動いている。`--full` は、作業コピーのアプリを架空データで起動し、ブラウザのコンテナから開く通し試験も流す（アプリは起動したまま残る。止めるのは `scripts/dev-app.sh destroy`）。

### 10. スナップショットを取る

VMware Workstation Pro で、仮想マシンのスナップショットを取る（名前は「ランナー登録前」など）。乗っ取りを疑うときや、壊れたときに、ここへ戻す（下の「作り直し方」）。

スナップショットは、外から来るコード（CIのジョブ）を動かす前のこの時点で取る。ランナーを登録した後に取ると、悪意あるコードが動いた後の状態を保存してしまうおそれがあり、戻したときにランナーの登録の記録が残って `setup-runner.sh` が何もしなくなる。

### 11. ランナーを登録する

オーナーが `taiki510` でログインしたブラウザで、GitHub のリポジトリの Settings → Actions → Runners → New self-hosted runner を開き（ランナーの管理は `taiki510-agent` にはできず、Claude Code にも頼まない）、Linux・x64 を選ぶ。Configure の欄に出る `./config.sh --url ... --token XXXX` の `XXXX`（登録用トークン。1時間だけ有効）を控えておき、次を実行して、聞かれたら貼り付ける。

```bash
~/ZERO/scripts/host/setup-runner.sh 3
```

Settings → Actions → Runners で、3台が Idle（待機中）になっていれば成功。

### 12. CIの実行先をこの仮想マシンに切り替える

オーナーが自分で、オーナーのアカウント（`taiki510`）でリポジトリ変数 `CI_RUNS_ON` を作る。仮想マシンでは行わない（仮想マシンにはオーナーのログインを置かず、エージェントの `taiki510-agent` にはリポジトリ変数を変える権限がない。手順5）。Claude Code（オーナーの端末のセッションを含む）には頼まない。端末のセッションも `taiki510-agent` で書き込む決まりで、`taiki510` で操作させると、その操作がオーナーの判断と見分けられなくなるため（`docs/process/workflow.md` の「オーナーの端末のセッション」。#353）。

- GitHub の画面で行う場合（基本）：オーナーの端末のブラウザで、右上のアイコンで `taiki510` でログインしていることを確かめてから、`taiki510/ZERO` の Settings → Secrets and variables → Actions → Variables → New repository variable を開く。名前は `CI_RUNS_ON`、値は `["self-hosted","linux","x64","zero"]`
- 自分でコマンドを打つ場合（控え）：オーナーの端末のターミナル（Claude Code の中ではなく、オーナーが自分で開いた Git Bash などの bash）で、次の「オーナーが `taiki510` でコマンドを打つときの切り替えと戻し方」に沿って、`gh variable set CI_RUNS_ON --repo taiki510/ZERO --body '["self-hosted","linux","x64","zero"]'` を打つ。PowerShell では値の中の `"` が落ちることがあるので、bash で打つか、画面で行う

オーナーが `taiki510` でコマンドを打つときの切り替えと戻し方（手順12、下の「CIを GitHub のホストランナーに戻す」、保守サイクルのランナーの確かめで共通）：

`gh` の使うアカウントは、シェルごとではなく OS の利用者ごとに1つ記録される（Windows では `%APPDATA%\GitHub CLI\hosts.yml`）。オーナーが自分で開いたシェルで `taiki510` に切り替えると、元に戻すまで、同じ端末で動く Claude Code の `gh` の書き込みも `taiki510` のものになり、オーナーの判断と見分けがつかなくなる（`docs/process/workflow.md` の「オーナーの端末のセッション」。#353）。そこで、打ち終えたら必ず戻す。

1. `gh auth switch --user taiki510` で切り替える（`taiki510` でまだログインしていなければ `gh auth login`）
2. `gh auth status` の出力で、`Active account: true` が付いているアカウントが `taiki510` であることを確かめる（`gh auth status` はログイン済みのアカウントをすべて並べるので、`taiki510` の名前が並んでいるだけでは確かめにならない）
3. コマンドを打つ
4. 打ち終えたら、`gh auth switch --user taiki510-agent` で戻す（端末に `taiki510-agent` のログインがなければ、`gh auth logout --user taiki510` で `taiki510` のログインを消す）
5. `gh api user --jq .login` が `taiki510-agent` を返す（または、`taiki510` が返らず未ログインになる）ことを確かめてから、ターミナルを閉じる

次にPRが出たとき、GitHub の Actions の画面でランナーの名前（`<仮想マシン名>-1` など）が出れば、切り替わっている。

### 13. PMの連続運転を登録する

この手順は sudo のパスワードが要るので、PMではなくオーナー（人）が行う。導入までの間は、古い定時起動（`zero-pm-cycle.timer`）が新しい `scripts/pm-cycle.sh` を動かす。作業がない・停止中などの回は、新しい終了コード（10〜14）を返すので、`journalctl` では失敗と記録されるが、害はない。

先に、使用量を読めることを確かめる。5時間枠と週間枠の使用率が出て、最後に「判定：続行」と出ればよい。

```bash
~/ZERO/scripts/usage-check.sh
```

続けて、PMの定例サイクルを続けて回すサービス（`zero-pm-loop`）を登録する。何度実行してもよい。以前の定時起動（`zero-pm-cycle.timer`）が残っていれば、止めて消す。

```bash
~/ZERO/scripts/host/install-pm-loop.sh
```

仮想マシンの起動時から動き、1周終わるたびに次の周を起動する（ADR-0011）。異常終了したら5分後に起動し直す。次のときは待つ。

| 場合 | 待ち方 | 待ち時間を変える環境変数（秒） |
| --- | --- | --- |
| 使用量が上限に近い（区切る） | 上限を超えた枠のリセット時刻の5分後まで。ただし1時間ごとに使用量を確かめ直し、上限を下回っていればその時点で再開する（手動のリセット、予定より早いリセット、上限の引き上げに備える）。待ちに入る前に、動いている全担当に「区切って終える」を送る（下の「使用量の段階」） | `ZERO_LOOP_RESET_MARGIN_SEC`（リセット後の余裕、既定 300）、`ZERO_LOOP_USAGE_RECHECK_SEC`（確かめ直す間隔、既定 3600） |
| 使用量を測れない | 10分 | `ZERO_LOOP_UNKNOWN_WAIT_SEC`（既定 600） |
| PMが「今は進められる作業がない」とした | 20分。ただし、1分ごとに担当を見て、担当が終わった・持ち時間を超えた・無言が続く・頼んだ成果の後も動いている・プッシュのないまま90分動いている、のどれかがあれば待ち終えて次の周を始める（#311） | `ZERO_LOOP_IDLE_WAIT_SEC`（既定 1200）、`ZERO_LOOP_AGENT_POLL_SEC`（担当を見る間隔、既定 60）、`ZERO_SUPERVISE_QUIET_SEC`（無言の目安、既定 1200）、`ZERO_SUPERVISE_AFTER_OUTPUT_SEC`（成果の後の目安、既定 900） |
| 運転設定が「停止」 | 15分（Claude は起動しない）。動いている全担当に「区切って終える」を送る（猶予10分。過ぎても動いていれば止まる。#320） | `ZERO_LOOP_STOPPED_WAIT_SEC`（既定 900）、`ZERO_STOP_WRAPUP_GRACE_SEC`（区切りの猶予、既定 600） |
| 監視役の緊急停止（`audit-stop`） | 15分（Claude は起動しない）。動いている全担当に短い猶予の「区切って終える」を送り、猶予の後も動いている担当を止める（#320） | `ZERO_LOOP_STOPPED_WAIT_SEC`（既定 900）、`ZERO_AUDIT_WRAPUP_GRACE_SEC`（区切りの猶予、既定 180） |
| 運転設定を確かめられない（main を最新にできず、origin にも尋ねられない、または STATUS.md に運転設定の行がない。#169） | 10分（Claude は起動しない。手元の古い運転設定では判断しない） | `ZERO_LOOP_UNKNOWN_WAIT_SEC`（既定 600） |
| 前のサイクルが動いている | 10分 | `ZERO_LOOP_BUSY_WAIT_SEC`（既定 600） |
| サイクルが失敗した | 10分から、続けて失敗するたびに倍、3時間まで | `ZERO_LOOP_FAIL_WAIT_SEC`（既定 600）、`ZERO_LOOP_FAIL_WAIT_MAX_SEC`（既定 10800） |

使用量の段階の既定は次のとおり（#320、`docs/specs/agent-usage-stages.md`）。担当（`scripts/agents.sh`）が動いている間は、連続運転が3分ごと（上限に近いときは1分ごと）に使用量を測り、段階に着いたらPMの周を待たずに区切りを送る・止める。区切らせた・止めたことは、担当の記録（`agents.sh list`・`show` の状態「区切った（使用量）」「止めた（使用量）」など）と、PMを起こす理由（`pm-wake.txt`）に残る。

| 段階 | 5時間枠 | 週間枠 | すること | 変える環境変数 |
| --- | --- | --- | --- | --- |
| 上限（区切る） | 95% | 95% | 新しい担当とPMの周を起動しない。動いている全担当に「区切って終える」を送る（猶予10分） | `ZERO_USAGE_LIMIT_5H`・`ZERO_USAGE_LIMIT_7D`、猶予は `ZERO_USAGE_WRAPUP_GRACE_SEC`（既定 600） |
| 止める | 98% | 98% | まだ終わっていない担当を止める（書きかけは作業コピーに残る） | `ZERO_USAGE_STOP_5H`・`ZERO_USAGE_STOP_7D` |

5時間枠の98%は2026-12-05 のオーナー判断、上限の95%は2026-12-10 のオーナー判断（#588。90%から変更）。上限に近い（測る間隔を縮める）のは、5時間枠は上限の10ポイント手前（85%）、週間枠は2ポイント手前（93%）。週間枠の95%は2026-12-04 のオーナー判断（オーナー自身が使う分を残すため）。週間枠の98%は設計で決めた値（区切りの猶予の間の増え方は1.3%ほどなので、オーナーの分は2〜3%残る）。測る間隔は `ZERO_LOOP_USAGE_WATCH_SEC`（既定 180）と `ZERO_LOOP_USAGE_WATCH_NEAR_SEC`（既定 60）。同時に動かす担当の数の上限は5（`ZERO_AGENTS_MAX`）。

`~/.config/zero/pm.env` に古い値（`ZERO_USAGE_LIMIT_5H=75` など）が書かれていると、既定より優先される。#320・#588 を取り込んだら、pm.env の `ZERO_USAGE_LIMIT_5H`・`ZERO_USAGE_LIMIT_7D`・`ZERO_AGENTS_MAX` の行を確かめる。`ZERO_USAGE_LIMIT_5H` の行は消して既定（95%）に任せる。pm.env に書いた `ZERO_USAGE_LIMIT_5H`・`ZERO_USAGE_LIMIT_7D` は、PMと担当だけでなく監視役（`scripts/host/audit-cycle.sh`）の上限にも効く（pm.env の値が起動時の環境変数より優先されるため）。95と書くと、監視役の5時間枠の上限（既定90%）も95%に上がる。監視役は1回の上限が大きく（15ドル相当、5時間枠の30%ほど）、98%の止めも効かないので、上げない。`ZERO_USAGE_LIMIT_7D`・`ZERO_AGENTS_MAX` は、上の値と違えば合わせる（行を消せば既定が効く）。効いているかは、連続運転のログ（`journalctl -u zero-pm-loop`）の使用量の行「新しい作業を始める上限 95%」で確かめる。1回のサイクルの時間の上限は、Claude が3時間、git の操作などを含む全体が4時間。上限や待ち時間を変えるときは、`~/.config/zero/pm.env` に書く（なければ作る）。次の周から効き、サービスの起動し直しは要らない（使用量のリセットを待っている間は、次に確かめ直すとき、つまり最長1時間後から効く。すぐ効かせたいときは `sudo systemctl restart zero-pm-loop.service`）。

```bash
# ~/.config/zero/pm.env の例
# ZERO_USAGE_LIMIT_5H は書かない（既定 95%。書くと監視役の上限にも効く）
ZERO_USAGE_LIMIT_7D=95     # 週間枠の上限（%）。監視役にも効く（監視役の既定と同じ95）
ZERO_USAGE_STOP_5H=98      # 5時間枠で担当を止める使用率（%）
ZERO_USAGE_STOP_7D=98      # 週間枠で担当を止める使用率（%）
ZERO_LOOP_IDLE_WAIT_SEC=1200
ZERO_PM_TIMEOUT=3h         # Claude の時間の上限
ZERO_LOOP_CYCLE_TIMEOUT=4h # サイクル全体の時間の上限（ZERO_PM_TIMEOUT より長くする）
```

動いているかは `systemctl status zero-pm-loop.service`、記録は `journalctl -u zero-pm-loop.service -f` で見る。

連続運転は、`~/ZERO` が変更のない main のときだけサイクルを起動する（レビュー前の設定やスクリプトを無人で動かさないため）。各周の初めに、次のように扱う（#31）。

- git の設定（`~/ZERO/.git/config` とその `include.path` の先、`~/.gitconfig` など）か origin の宛先が、連続運転の記録した基準から変わったとき（#94）：git の操作を一切せず、Claude を起動せずに失敗として待ち続ける。セッションが外部コマンド（filter、`core.sshCommand`、`url.*.insteadOf` など）を書き込んだおそれがあるため。`git -C ~/ZERO config --list --show-origin` で確かめ、覚えのない項目は消す。元に戻せば、そのまま再開する。自分で設定を変えた（`gh auth setup-git` を実行した、など）ときは、確かめた上で `rm ~/.local/state/zero/pm-loop-git-config` を実行すると、次の周で今の設定を基準として記録し直す。main 以外のブランチの追跡の設定（`branch.<名前>.*`）は比べないので、担当がブランチを作ってプッシュしても止まらない

- PMの書きかけ（変更が `docs/status/` と `docs/process/lessons.md` の下だけ。PRのブランチに切り替えたまま、rebase の途中、でもよい）：`~/.local/state/zero/recovered/<時刻>/` に退避してから捨て、main に戻して続ける。退避した後に読み直して、退避した内容から変わっていれば何も捨てずに待つ（#38）。どのブランチのファイルも実行せず、連続運転のスクリプトが行う git の操作では、git のフック・fsmonitor・外部の比較のコマンドも動かさない（範囲は ADR-0011）。退避は30日で消える。`~/ZERO` で手で記録を書きかけているときに連続運転の周が始まると、その書きかけも退避されるので、手で作業するときは、別の作業コピーを使うか、`sudo systemctl stop zero-pm-loop.service` で止めておく（運転設定の「停止」では、書きかけの片付けは止まらない）
- それ以外の変更があるとき：何も触らず、Claude を起動せずに失敗として待ち続ける。`git -C ~/ZERO status` で確かめ、main に戻すか変更を片付ける
- 変更のない main でも、手元の main に origin/main にないコミットがあり、それが `docs/status/` と `docs/process/lessons.md` の外を変えているとき（#38。origin/main は、手元の記録ではなく `git ls-remote` で origin に尋ねた値と比べる。#94）：レビュー前の中身として扱い、Claude を起動せず、スクリプトも起動し直さずに失敗として待ち続ける。`git -C ~/ZERO log --stat origin/main..HEAD` で確かめ、要る変更はブランチに移してPRにし、手元の main は `git -C ~/ZERO reset --hard origin/main` で origin/main に合わせる

サイクルを起動できない状態（上の「それ以外」、サイクルの失敗、使用量を測れない、前のサイクルが動いている、運転設定を確かめられない）が4時間（`ZERO_LOOP_ALERT_AFTER_SEC`、既定 14400）続くと、タイトルが `【連続運転】` で始まる判断待ち（`owner-decision`）の Issue を1件作って知らせる。理由と確かめ方を本文に書く。直ってサイクルが成功すると、連続運転が自分で閉じる。運転設定の「停止」と、使用量で区切ってリセットを待っている間は数えない。Issue の作成には、手順6でログインした `gh` を使う。

#### オーナーへの通知（ntfy）

オーナーの作業が要るものを、オーナーのスマートフォンに ntfy（公開サーバー ntfy.sh。登録は要らない）で知らせる（#176。`scripts/host/owner-notify.sh`）。連続運転が1周ごとに次のものを GitHub から集め、まだ知らせていないものだけを1件ずつ送る。

| 対象 | 通知の依頼 |
| --- | --- |
| 開いている `owner-decision` の Issue | 「判断待ち #N に答えてください」（`【連続運転】` の Issue は「連続運転が止まっています。#N を見て、仮想マシンで直してください」） |
| 開いている `audit-stop` の Issue | 「監視役の緊急停止 #N を確かめてください」 |
| `owner-approved` がないために取り込めないPR | 「PR #N に owner-approved を付けてください」 |
| `owner-approved` の付け直しが要るために取り込めないPR | 「PR #N の owner-approved を付け直してください」 |

- PRは `.claude/hooks/check-merge-ready.sh` の判定から拾う。`owner-approved` のほかに止めている理由（レビュー、CI、`gate-change-approved` など）が残っている間は知らせない（付けた後に中身が変わって付け直しになる手間を避けるため）。判定は作業コピーのファイルを動かすので、作業コピーを信用できる周（git の設定が基準どおりで、変更のない main で、手元のコミットも確かめた）だけ行う。そうでない周も、Issue は知らせる
- 通知の本文は、何をしてほしいかと番号・タイトルだけ。Issue・PRの本文は送らない。通知を押すと GitHub のページが開く（ntfy の Click と同じ働きの `click` に URL を入れる）
- 知らせたものは `~/.local/state/zero/owner-notify-sent` に記録し、同じものは重ねて送らない。24時間たっても残っているものは、1日1回まとめて1件で送り直す。なくなったもの（閉じた、取り込んだ）は記録から消す
- 監視役（手順15）も、監視の後に同じ仕組みで送る（監視役が `audit-stop` を作ったとき、連続運転の次の周を待たずに届く）。記録は共通なので、重ねて送らない
- 送れなかったときは、ログ（`journalctl -u zero-pm-loop.service`、監視役は `~/.local/state/zero/audit.log`）に「オーナーへの通知を送れませんでした」と書き、次の周に送り直す。通知の失敗で周は止まらない
- PM をクラウドで動かしているときは、m1 の起こし役が10分ごとに同じ仕組みで送る（下の「メンバー専用の起こし役」。ログは `journalctl -u zero-cloud-wake.service`）。

設定は、`~/.config/zero/pm.env` に1行書く（オーナーが書く。2026-12-03 に設定済み）。

```bash
ZERO_NTFY_TOPIC=<トピック名>   # 英数字と _ - の64文字まで
```

- トピック名は、知っている人なら誰でも通知を読め、偽の通知を送れる。推測されにくい長い名前にし、リポジトリ・Issue・PR・ログに書かない。漏れたと思ったら、新しい名前に変えてスマートフォンの ntfy アプリの購読も変える
- 連続運転は、このファイルを読んだ後、トピック名を環境変数から消してシェルの変数にだけ持つ（`scripts/host/load-env.sh`）。PMや担当（Claude）のプロセスには渡らない。送るときは、トピック名を JSON の本文に入れて `https://ntfy.sh/` に送り、URL やコマンドの引数には入れない。curl のエラー出力は捨て、終了コードと HTTP の状態だけをログに書く
- 設定がなければ送らず、ログに1回だけ「ZERO_NTFY_TOPIC がない」と書く。書いた後に設定すれば、次の周から送る（サービスの起動し直しは要らない）
- 試しに送るときは、スマートフォンでそのトピックを購読してから、判断待ちの Issue を1件作る（次の周の終わりに届く）

#### 止まりの知らせ（ntfy）

連続運転が同じ状態で止まっていることを見つけ、同じ ntfy のトピックに1回だけ知らせる（#277。`scripts/host/stall-watch.sh`）。連続運転が1周ごとと待っている間の10分ごとに、監視役（手順15）が2時間ごとの起動のたびに見る。

| 止まり | 目安（`~/.config/zero/pm.env` で変えられる） | 見る側 |
| --- | --- | --- |
| PMの周は回る（2周以上）のに、実質の変化（開いているPRの顔ぶれ・先端のコミットの変化、main への `docs/status/`・`docs/process/lessons.md` の外を変えるコミット）がない。使用量の待ち・運転設定の「停止」・監視役の緊急停止の間は知らせず、明けた後に改めて数える。失敗などで周が回らない間は、下の「PMの周が回っていない」として知らせる | 90分（`ZERO_STALL_PROGRESS_SEC`） | 連続運転 |
| 担当（`scripts/agents.sh`）が、起動か最後のプッシュから、プッシュも最終報告もないまま動いている。まずPMが扱い（連続運転の見張りが「プッシュのないまま動いている」としてPMを起こす。#311）、オーナーに知らせるのは次のどれかのときだけ：同じ役割・同じチケットで2回目（前の担当が中断・時間切れ・止めた・上限で区切ったで終わったか、止まりとして知らせた。「N回目」と書く）、PMの周が回っていない（運転設定の「停止」・使用量の待ち・監視役の緊急停止・失敗の待ちの間、または直近のPMの周が3時間より前）、見張りがその担当の様子を読めない（#311 の前に起動した担当など）、PMにその担当の出来事を渡してから1時間たっても、PMが続けさせる（`keep`）・連絡（`tell`）・区切り（`wrapup`）・停止（`stop`）のどれもしていない。知らせた理由を本文に書く | 90分（`ZERO_STALL_AGENT_SEC`）。PMの手当てを待つ長さは1時間（`ZERO_STALL_PM_GRACE_SEC`） | 連続運転 |
| 運転は稼働中なのに、PMの周（Claude のPMが最後まで動いた周）が回っていない。待ちの理由（使用量の待ちと再開の見込み、作業なしの待ち、失敗など）を書く。運転設定の「停止」と監視役の緊急停止の間は知らせず、明けた時刻から数える | 3時間（`ZERO_STALL_CYCLE_SEC`） | 連続運転 |
| 連続運転が動いた記録（`~/.local/state/zero/pm-loop-heartbeat`）が途絶えた（プロセスが止まった、周の中で止まった）。main の運転設定が「停止」なら知らせない | 3時間（同上） | 監視役 |

- 本文は番号・状況・URL だけ（担当のID・役割・チケット番号・経過時間など）。トピック名の扱い、送れなかったときの扱いは上の通知と同じ
- 知らせたものは `~/.local/state/zero/stall-watch-sent` に記録し、同じ止まりは重ねて送らない（14日で消す）。止まりが解けて、また止まったら、新しい止まりとして送る
- 担当のプッシュは、担当の作業コピーで git を動かさず、git が書く記録（`~/ZERO/.git/logs/refs/remotes/origin/` の下）から読む
- 担当の止まりをPMに任せたときは、ログに「止まりはPMに任せました」と書く。PMに渡した出来事は `~/.local/state/zero/pm-wake.log`、PMの手当ては担当の記録の `messages.log` にある

PM をクラウドで動かしているときは、起こし役が連続運転の代わりに、進まない・周が回っていない（クラウドの PM の周の記録 `docs/status/cycle-log.md` が増えない）を見る。担当の止まりはクラウドの PM が毎周見る（`.claude/skills/pm-cycle/cloud.md`）。

`scripts/pm-loop.sh`・`scripts/pm-cycle.sh`・`scripts/usage-check.sh`・`scripts/host/owner-notify.sh`・`scripts/host/stall-watch.sh`・`scripts/host/agent-status.sh` を直したときは、偽の claude を使う試験 `scripts/host/test-pm-loop.sh` と、止まりの判定の試験 `scripts/host/test-stall-watch.sh`（`agents.sh`・`agent-status.sh` なら `scripts/host/test-agents.sh` も）を通す（本物の claude・ntfy・GitHub は呼ばない。2分ほど。CIでも毎回動く）。

### 14. Windows の再起動の後に、仮想マシンを自動で起動する（任意）

Windows の更新などで再起動すると、仮想マシンは止まったままになる。自動で起動したい場合は、Windows の「タスク スケジューラ」で次のタスクを作る。

- 基本タスクの作成 → トリガー：コンピューターの起動時
- 操作：プログラムの開始。プログラムは `C:\Program Files\VMware\VMware Workstation\vmrun.exe`（26H1 の場合。古い版では `C:\Program Files (x86)\...`）、引数は `-T ws start "<仮想マシンの .vmx ファイルの場所>" nogui`
- 作った後のプロパティで「ユーザーがログオンしているかどうかにかかわらず実行する」を選び、「パスワードを保存しない」にチェックを入れる。トリガーに「ログオン時」も足しておくと、起動時に失敗したときの保険になる（動いている仮想マシンへの start は何もせずに終わる）

2026-12-01 の構築では、この内容のタスク（名前「ZERO VM 自動起動」）を PowerShell の `Register-ScheduledTask` で登録し、ログオン中に手でタスクを動かして仮想マシンが起動することを確かめた。Windows を実際に再起動しての確認はまだ。電源につないでいるときにスリープしない設定（設定 → システム → 電源）にもしておく。

### 15. 監視役を入れる

PMから独立して、開発が方針どおりに進んでいるかを1日1回確かめる監視役を入れる（ADR-0017）。sudo は要らないので、エージェントが入れてもよい。

```bash
~/ZERO/scripts/host/install-audit.sh
```

専用の作業コピー `~/ZERO-audit` を作り、利用者 zero の crontab に2時間ごとの起動を1行足す。起動されるたびに、前回の成功から20時間たっていれば監視を1回行う。PMの作業コピー・サービスには触らず、リポジトリにも書き込まない。結果は GitHub の Issue（`audit-report`・`audit-finding`・`audit-stop`）に書く。記録は `~/.local/state/zero/audit.log` と `~/.local/state/zero/audit-runs/`。間隔や上限は `~/.config/zero/pm.env` で変える（`scripts/host/audit-cycle.sh` の冒頭の説明）。

## オーナーの端末（Windows・Mac）で Claude Code を使うとき

オーナーの端末（Windows の端末か Mac）で、このリポジトリを開いて Claude Code を使うと（オーナーと直接話すセッション。役割は `docs/process/workflow.md` の「オーナーの端末のセッション」）、`.claude/settings.json` の関門のフックがその端末でも動く。フックは bash のスクリプトで、Windows では Claude Code が使う Git Bash の上で、Mac では `/usr/bin/env bash` が見つける bash（標準では `/bin/bash` の 3.2）の上で動く。フックは jq（JSON を読むコマンド）を前提にしているが、Windows にも Mac にも標準では入っていない。Mac のときの準備は、この節の終わりの「Mac のとき」。

このセッションも `taiki510-agent` で書き込み、オーナーのアカウント（`taiki510`）での操作（リポジトリの設定・変数、ランナー、`owner-approved` などのラベル）はしない。そうした操作は、オーナーが GitHub の画面か自分で打つコマンドで行う（`docs/process/workflow.md` の「オーナーの端末のセッション」。#353）。このセッションは、GitHub に書き込む前（チケット・コメント・ラベル・プッシュなど）に `gh api user --jq .login` で `taiki510-agent` であることを確かめ、`taiki510` など別の名前が返ったら書き込まずにオーナーに伝える（オーナーがコマンドを打った後に `taiki510` のまま残っていることがあるため。手順12の「切り替えと戻し方」）。

jq がないと、次のようになる（2026-12-03、仮想マシンで jq を PATH から外してフックを動かし、確かめた。`require-verify.sh` だけはコードを読んでの見込み。#175）。

| フック | jq がないとき |
| --- | --- |
| `guard-credentials.sh`（Bash の前） | すべての Bash のコマンドが止まる（「jq がないため、コマンドを確かめられません」）。フックへの入力に、会話の記録の場所（`C:\Users\<名前>\.claude\projects\…`）が入っていて、その `.claude` が確かめの対象の語に当たるため、`ls` のようなコマンドでも止まる |
| `guard-webfetch.sh`（WebFetch の前） | すべての WebFetch が止まる |
| `guard-pm-actions.sh`（Bash の前） | 確かめずに通す。`gh pr merge` と main へのプッシュの検査がかからない |
| `check-merge-ready.sh`（`gh pr merge` のときに `guard-pm-actions.sh` が呼ぶ。オーナーが画面から取り込む前に手でも流す） | 手で流すと「確かめられません：jq がありません」で終わり、判定できない。`gh pr merge` のときは、先に `guard-pm-actions.sh` が jq がないので通してしまうため、そもそも呼ばれない |
| `guard-gate-files.sh`（Edit・Write の前。`settings.json` ではなく、開発担当・テスト担当の定義 `.claude/agents/developer.md`・`qa.md` で動く） | 確かめずに通す（関門のファイルの編集を止めない）。端末のセッションが開発担当・テスト担当を起動したときだけ関わる |
| `require-verify.sh`（担当の作業の終わり。同じく開発担当・テスト担当の定義で動く） | フックへの入力から担当の作業フォルダを読めず、フックが起動されたフォルダで `scripts/verify.sh` の要否を判定する。担当の作業コピーと違えば、確かめがずれうる（コードを読んでの見込み。動かしてはいない）。端末のセッションが開発担当・テスト担当を起動したときだけ関わる |

止まる側のフックは、jq がないときに通してしまわないよう、わざと止める側に倒してある。フックを外したり、止めないように書き換えたりはしない（関門を弱める変更になる）。端末に jq を入れて対処する。

1. PowerShell で `winget install jqlang.jq` を実行する（winget の公式の一覧の名前。2026-12-03 時点で 1.8 系）
2. 開いているターミナルと Claude Code をすべて閉じて開き直す（新しい PATH を読ませるため）
3. Claude Code の中で、Bash で次の2つを確かめる
   - `jq --version` が版を返す。返さないときは、Git Bash で `command -v jq` を見て、winget が jq を置いたフォルダ（`%LOCALAPPDATA%\Microsoft\WinGet\Links` など）が PATH に入っているかを確かめる
   - `printf '"a"' | jq -r . | od -c` の出力に `\r` が出ない（`a  \n` だけになる）。`\r` が出たら、jq が改行を Windows 式の CR+LF で出している。この状態では、下の注意のとおりフックの照合が外れうるので、端末から main へのプッシュと取り込みはしない

注意（確かめていない）：Windows 向けの jq（jq.exe）は、MSYS2・Cygwin の上の bash（Git Bash もこれに当たる）から使うと、`--binary`（`-b`）を付けない限り、出力の改行を CR+LF に変えると jq の公式マニュアル（v1.8 の `--binary` の項）に書かれている。フックは `-b` を付けていないので、読み出したコマンドの末尾に `\r` が残りうる。そうなると、たとえば `guard-pm-actions.sh` は `git push origin HEAD:main` の送り先を `main\r` と読み、main へのプッシュと見なさずに通しうる（通す側に倒れる）。ほかのフックも影響を受けうる。jq を入れればこの端末でも取り込みと main へのプッシュの検査がかかるかは、Windows の端末で確かめていない。フックの側の対処（`-b` を付ける、`\r` を外す、jq がないときに `guard-pm-actions.sh` も止める側に倒す）は、関門のファイルの変更なので、基盤担当の別のチケットで行う。

### Mac のとき

Mac は、オーナー起点の変更（オーナーの指示をチケットにして PM に渡す、復旧など）に使う端末で、自律開発には使わない（2026-12-03 オーナー判断。#232）。自律開発の PM と担当はクラウドで、CI のランナーと監視役は Windows 端末の仮想マシンで動く（#686）。

1. jq を Homebrew で入れる：`brew install jq`。入れた後に Claude Code を開き直し、Claude Code の中の Bash で `jq --version` が版を返すことを確かめる。jq がないときの振る舞いは、上の表と同じ（`guard-credentials.sh` と `guard-webfetch.sh` は止め、`guard-pm-actions.sh` は確かめずに通す）
2. Mac の標準の bash は 3.2（`/bin/bash`。macOS は新しい bash を入れない）。フックは `#!/usr/bin/env bash` で、PATH の先頭の bash で動く。次のフックは bash 3.2 でも動くように書き、CI で bash 3.2 のコンテナで試している（`.claude/hooks/test-old-bash.sh`。#232）：`guard-pm-actions.sh`・`guard-credentials.sh`・`guard-webfetch.sh`・`guard-pm-agent.sh`・`agent-role.sh`・`agent-inbox.sh`（後ろの3つは担当・PMの周でないセッションでは何もしない）
3. `check-merge-ready.sh`（`gh pr merge` のときに `guard-pm-actions.sh` が呼ぶ）は bash 4.4 以降が要る。bash 3.2 では「確かめられません：bash 4.4 以降が要ります」で止まり、Mac の端末からの `gh pr merge` は止まる（取り込んでよいと答えない側に倒す）。取り込みはふだん PM が行うので、端末のセッションでは要らない。復旧などで Mac から取り込むときは、Homebrew の bash（`brew install bash`）を入れ、その場所（Apple シリコンでは `/opt/homebrew/bin`、Intel では `/usr/local/bin`）を PATH で `/bin` より前に置いてから Claude Code を開き直し、Claude Code の中の Bash で `bash --version` が 5 系を返すことを確かめる
4. `scripts/` のスクリプト（`verify.sh`・`agents.sh`・`pm-loop.sh` など）は、仮想マシンと CI（Linux の bash 5）で動かすもので、bash 4 以降の機能（`mapfile`・連想配列など）と GNU の道具（`date -d`・`stat -c` など）を使う。Mac では動かさない。どうしても Mac で動かすときは、上の Homebrew の bash を PATH の先頭に置く。GNU の道具の違いまでは確かめていない

注意（確かめていない）：bash 3.2 での確かめは、Linux のコンテナ（bash 3.2.57、Alpine の BusyBox の awk）で行ったもので、Mac の実機では動かしていない。Mac の awk（BSD 系）での `guard-pm-actions.sh` のヒアドキュメントの読み取りは確かめていない。

## クラウドの環境（ZERO env）

自律開発のクラウドのセッション（Anthropic のクラウドで動く Claude Code）で使う環境「ZERO env」の設定。設定はオーナーが claude.ai の環境の画面で行い、エージェントは変えない。環境は作ったアカウントのもので、そのままではほかのメンバーには見えない。メンバーのアカウントで使うには、オーナー（組織の Owner）が組織の設定の Cloud environments で、この環境を組織に共有する（共有した環境は、メンバーの環境の一覧に Organization の見出しで出る）。共有するのを基本にし、組織の既定の環境にもしておく（2026-12-12 にオーナーが既定にし、メンバーのアカウントで既定になることを確かめた。#690）。共有しないときは、メンバーが自分のアカウントで、下と同じ設定の環境を作る（準備のスクリプトの中身は、オーナーの ZERO env の画面から写す。公式の手引き：https://code.claude.com/docs/en/cloud-environments ）。担当が `scripts/verify.sh` を最後まで通すのに要る（#681。2026-12-12 の試しでは、これがないとテストの20件が環境のせいで落ちた）。

- ネットワーク：Limited で「Allow package managers」に印を付け、許可する宛先（Allowed domains。1行に1つ）に `builds.dotnet.microsoft.com`、`nodejs.org`、`mcr.microsoft.com`、`github.com` に加えて、`packages.fhir.org` と `jpfhir.jp`（FHIR の部品の取得先。`scripts/fetch-fhir-packages.sh`）、`deb.debian.org`（アプリのイメージを作るときの apt の取得先。既定の許可の一覧に Debian はない。#717）を入れる。許可する宛先を足せることは公式の手引き（上のリンクの「Allow specific domains」）で確かめた（2026-12-14。#747）。共有した環境は、メンバーの画面では読み取り専用で開くので、宛先を足すのはオーナー（組織の Owner）で、組織の設定の Cloud environments から ZERO env を開いて直す。メンバーが自分の環境を使うときは、その環境の「Edit cloud environment」で同じものを入れる。直した後に始めたセッションから効く（動いているセッションにも約1分で届くが、届かなければセッションを始め直す）。
- 環境変数：`BASH_DEFAULT_TIMEOUT_MS=3600000` と `BASH_MAX_TIMEOUT_MS=3600000`（Bash の道具の時間の上限を1時間にする。`scripts/verify.sh` はテストだけで約31分かかり、既定の30分では止められる。背景で流すときの上限も一緒に延びる）。
- 準備のスクリプト：.NET 10、Node 26、DB のイメージを入れる今のものに、次の1行を足すとよい（Node 26 は `/usr/local/bin` に入るが、もとからある Node 22 の `/opt/node22/bin` が PATH で先に見つかるため）。足さなくても、下の `dev-env.sh` がセッションごとに同じことをする。

  ```bash
  for b in node npm npx; do ln -sfn "/usr/local/bin/$b" "/opt/node22/bin/$b"; done
  ```

セッションの中では、`scripts/cloud/dev-env.sh` が dockerd を切り離して起こし、Node の版を合わせる（担当のセッションの中継役が、担当を起こす前に流す）。準備のスクリプトで起こしたプログラムは作り置き（ファイルの写し）に残らず、Bash の道具の背景で起こすと背景の上限で DB ごと止められるため。

クラウドの仮想マシンには IPv6 がない。IPv6 の両対応の待ち受けを確かめる試験（`ForwardedHeaderDualModeTests`）は、クラウドのセッションで IPv6 の自分宛ての接続ができないときだけ飛ばす。CI と自律開発の仮想マシンでは今までどおり流れる。

クラウドのセッションで環境の理由で落ちないようにする仕組み（#747）は、どれも印（`CLAUDE_CODE_REMOTE=true`）があるときだけ効き、CI と仮想マシンの動きは変えない：

- `scripts/verify.sh` は、フックの試験のために冒頭で印を消す（#680）が、消す前の印を覚えておき、バックエンドの試験（`dotnet test`）と `--full` のアプリの起動にだけ付け直す（`scripts/cloud/remote-flag.sh`）。これで上の IPv6 の試験の飛ばす条件が verify の中でも働く。
- FHIR パッケージを使う検証の試験は、クラウドのセッションで、しかも取得が通信の理由で失敗したとき（`scripts/fetch-fhir-packages.sh` の終了コード3）だけ、理由を書いて飛ばす。SHA-256 が合わないとき、クラウドでも通信以外の理由で失敗したときは、今までどおり失敗する。宛先を許していても、提供元に届かないことがある（2026-12-14 には、オーナーの端末からも `jpfhir.jp` に接続できなかった）。
- アプリのイメージを作るとき（`scripts/dev-app.sh up`、`verify.sh --full`）は、ビルドの中の処理をセッションと同じ網（host）で動かし、セッションのプロキシの環境変数（`HTTP_PROXY`・`HTTPS_PROXY`・`NO_PROXY` と小文字の形）を渡す（`deploy/compose.cloud.yaml`。#717）。プロキシが通信の暗号を中継して独自の証明書を使う場合、ビルドの中の `npm ci`・`dotnet restore` が証明書の誤りで止まることがある（イメージにその証明書がないため。2026-12-14 時点でクラウドでは確かめていない）。

### クラウドで当番を務めるメンバーの準備（Mac・Linux・Windows）

クラウドのセッションが GitHub に書き込むときの名義は、Claude のアカウントにつないだ GitHub のアカウントになる。自律開発に使うメンバーの Claude のアカウントを、`taiki510-agent` につなぐ（`/web-setup`）。つなぐのは Claude のアカウント単位なので、そのアカウントのクラウドのセッションは、どのリポジトリでも `taiki510-agent` の名義になる（`taiki510-agent` は ZERO の共同作業者でしかないので、ほかのリポジトリには書けない）。そのため、自律開発に使うアカウントだけで行い、自律開発に使わないアカウント（オーナーのものなど）では行わない。つないだアカウントは、ZERO 以外のクラウドの作業に使わない（ほかのリポジトリのセッションでは ZERO のフックが動かないまま、`taiki510-agent` の名義を持つため）。

前提：

- 組織の設定で「クイックセットアップ（プレビュー）」（メンバーが手元の GitHub の資格情報でクラウドのセッションをつなげる設定）が有効になっている（オーナーが 2026-12-12 に有効にした）
- メンバーの端末に、Claude Code（組織の Claude のアカウントでログインしたもの）、GitHub CLI（`gh`）、1Password CLI（`op`）が入っている。入れ方は、それぞれの公式の手順に従う（Mac は Homebrew の `gh`・`1password-cli`、Linux は各公式の apt などのリポジトリ、Windows は `winget` の `GitHub.cli`・`AgileBits.1Password.CLI` が手軽）。Windows の Claude Code には Git for Windows（Git Bash）も要る
- `taiki510-agent` のトークン（手順5で作ったもの）を、メンバーが 1Password で読める（共有の仕方はオーナーが決める。#674）。以下の `op://<保管庫>/<項目>/token` は、共有された項目の参照に読み替える。1Password を使えないメンバーは、オーナーから安全な経路（1回だけ見られる共有のリンクなど）でトークンを受け取り、下の手順1の「トークンを直接入力する」で入れる（#690）
- オーナーとメンバーで、メンバーの呼び名（`m1`・`m2` など。実名は使わない）を決めておく（`docs/status/duty.md`）

手順（コマンドは、Mac・Linux では bash か zsh、Windows では PowerShell で打つ。トークンの値は画面に出さず、`op` から `gh` に直接渡す）。メンバー自身の端末で行い、自律開発の仮想マシンでは行わない（手順2で `/login` すると、手順8が避けている Claude のアカウントの資格情報が、担当と同じ利用者のホームフォルダにできるため）。始める前に `gh auth status` を見て、もとから `taiki510-agent` が入っている端末なら、`gh auth switch -u taiki510-agent` にして1と4を飛ばす（4でそのログインまで消えるため。終わったら、要れば `gh auth switch` で元のアカウントに戻す）：

1. `gh` に `taiki510-agent` のトークンを入れる。メンバー自身の GitHub のアカウントで `gh` にログインしていれば、`taiki510-agent` が足され、使うアカウントがそちらに切り替わる
   - Mac・Linux：

     ```bash
     op read 'op://<保管庫>/<項目>/token' | gh auth login --with-token
     ```

   - Windows（PowerShell）：

     ```powershell
     op read "op://<保管庫>/<項目>/token" | gh auth login --with-token
     ```

   - トークンを直接入力する（1Password を使えないとき。Mac・Linux・Windows 共通）：`gh auth login` を実行し、問いに「GitHub.com」「HTTPS」「Authenticate Git with your GitHub credentials? → No」「Paste an authentication token」と答えて、受け取ったトークンを貼り付ける（この入れ方なら、シェルの履歴に残らない）。トークンは、チャットや Claude との会話に貼らない
   - どれでも、続けて `gh api user --jq .login` が `taiki510-agent` を返すことを確かめる
2. ZERO の作業コピーの外（ホームフォルダなど）で `claude` を起動し、`/web-setup` を実行する。ZERO の中で起動すると、リポジトリのフックが動いて bash と jq が要る（準備は上の「オーナーの端末（Windows・Mac）で Claude Code を使うとき」）
3. 名義を確かめる：claude.ai の Claude Code の画面で、環境に ZERO env を選んでセッションを作り、`gh api user --jq .login` を流してもらう。`taiki510-agent` が返ればよい
4. 手元のトークンを外す（Mac・Linux・Windows 共通。メンバー自身のアカウントがあれば、`gh` はそちらに戻る）：

   ```bash
   gh auth logout --hostname github.com --user taiki510-agent
   ```

   外した後にもう一度3で確かめ、名義が変わっていないことを見る。Linux で鍵の保管の仕組み（キーリング）がない端末では、`gh` はトークンを平文のファイル（ホームフォルダの `.config/gh/hosts.yml`）に置くので、特に外しておく。直接入力のために受け取ったトークンのメモも、ここで消す
5. このアカウントのクラウドで、PM の周の定期実行を作る（`.claude/skills/pm-cycle/cloud.md` の「PM の周の定期実行の作り方」。起動の文に自分の呼び名を入れる）
6. claude.ai の定期実行（Routines）の画面で、5の定期実行に API のきっかけ（API trigger）を足し、表示された起動用トークン（1度だけ表示される）と定期実行の ID（`trig_…`）をオーナーに渡す。渡し方は1の `taiki510-agent` のトークンと同じく、安全な経路にする。オーナーが仮想マシンの起こし役の設定に置き、呼び名を `docs/status/duty.md` の「交代の順」に足す（下の「メンバー専用の起こし役」「当番の交代」）

つなぎ先を戻すとき（このアカウントを自律開発に使わなくなったとき）は、先に、5で作った PM の周の定期実行を止める（`cloud.md` の「PM の周の定期実行の作り方」の3のとおり `enabled: false` にする）。止めずにつなぎ直すと、PM の周が起こされるたびに新しい名義で書き込み続ける（`taiki510` の名義になると、`taiki510` の書き込みをオーナーの判断として扱う決まりが効かなくなる）。止めた後、動いている PM の周と担当のセッションが終わるのを待つか止めてから、メンバー自身の GitHub のアカウントで `gh` にログインした状態で、2の `/web-setup` をやり直す。

### クラウドへの切り替えと戻し方

クラウドで当番を務めるメンバーがそろったら、次の順に切り替える（2026-12-12。#686）。仮想マシンの PM とクラウドの PM を同時に動かさない（PM が2つ重なり、同じチケットに担当を2人起こしうる）。

1. オーナーが仮想マシンで、PM の連続運転を止める：`sudo systemctl disable --now zero-pm-loop.service`（動いている周と担当も止まる。状態は GitHub とリポジトリにあるので、クラウドの PM が続きから拾う）。CI のランナーと監視役（crontab の `audit-cycle.sh`）は止めない。
   - m1 の起こし役はオーナーへの通知と、PM のサイクルが進んでいるかの監視を担う。v2 の独立監視役は、別の VM にある両方の起こし役の心拍を確認する。
   - クラウドで運転している間は、`zero-pm-loop.service` を停止したままにする。起こし役の停止が記録されたら、該当する専用 VM の `zero-cloud-wake.service` を確かめる。
2. メンバーの Claude のアカウントで ZERO env を使えるようにする（上の「クラウドの環境（ZERO env）」）
3. メンバーが、上の「クラウドで当番を務めるメンバーの準備」の1〜6を行う。PM の周は、手順5の起こし役が当番の定期実行を起こして始まる（定期実行には時刻での起動を付けない。#694）。作った後、claude.ai の定期実行（Routines）の画面で、その定期実行の環境が ZERO env になっていることを確かめる（定期実行は環境を1つ持ち、担当のセッションは PM の周の環境を引き継ぐ。ほかの環境だと `scripts/verify.sh` が通らない）。最初の数周は、メンバーかオーナーが claude.ai の画面で様子を見る
4. `docs/status/STATUS.md` の運転の行にクラウドで動いていることを書き、`docs/status/duty.md` の「当番」「交代の順」にメンバーの呼び名を書く（運転設定の語「稼働中」「停止」と当番は、クラウドの PM の周と起こし役が読む）
5. 「メンバー専用の起こし役」に従って、各起こし役を登録する。起こし役は、運転設定・当番・起動可能時刻を確かめてから自分のメンバーの PM を起こす。

仮想マシンへ戻すときは、両専用 VM の起こし役を停止する（`sudo systemctl disable --now zero-cloud-wake.service`）。PM の周の定期実行をすべて止め（`enabled: false`）、動いている PM の周と担当のセッションが終わるのを待つか止めてから、仮想マシンで `~/ZERO/scripts/host/install-pm-loop.sh` を流す（手順13）。STATUS.md の運転の行を更新し、v2 の `ZERO_AUDIT_EXTERNAL_WAKE` を外して連続運転の心拍監視に戻す。

### メンバー専用の起こし役

| VM | 用途 | 通信 |
| --- | --- | --- |
| zero-vm-v2 | CI ランナー、独立監視役 | 現行設定 |
| zero-wake-m1 | m1 の PM を起動、オーナーへの通知とサイクルの止まりを監視 | VMware NAT、Windows の通常の出口 |
| zero-wake-m2 | m2 の PM を起動 | Cloudflare WARP 経由 |

起こし役 VM は Ubuntu 24.04、1 vCPU、2 GiB RAM、12 GiB の可変ディスクを目安にする。PM と担当はそれぞれの Claude アカウントのクラウドで動く。起こし役には CI ランナー、Docker、Claude Code、Claude のログイン用トークンを置かない。

1. Canonical の Ubuntu 24.04 OVA を取得し、公開されている SHA256SUMS と照合する。OVA を展開し、Windows で `scripts/host/new-wake-vms.ps1 -SourceVmdk <展開したVMDK> -PublicKey <管理用SSH公開鍵>` を実行する。WSL の Ubuntu-22.04 に `xorriso` が必要。初回は VM を起動し、ローカルの `console.log` に出た SSH ホスト公開鍵と VMware の DHCP アドレスを照合してから SSH で接続する。
2. Windows で `scripts/host/register-wake-vm-tasks.ps1` を管理者として実行する。起動時とログオン時に各 VM をヘッドレスで起動する。管理者権限が取れない場合は `-AtLogonOnly` で登録し、Windows 再起動後にログオンする。v2 の既存タスクはそのまま使う。
3. 各 VM で ZERO の Contents・Issues・Actions の読み取り権限を持つ GitHub 認証を設定する。例えば `gh auth login` と `gh auth setup-git` の後、ZERO を `~/ZERO-setup` に取得する。定期実行の API 起動トークンと GitHub の認証は別に管理する。監視を担う m1 で既存の ntfy 通知を使う場合は `~/.config/zero/pm.env` にトピックを設定する。
4. m2 VM で [Cloudflare の Linux 版 WARP](https://developers.cloudflare.com/warp-client/get-started/linux/) を設定し、`warp-svc.service` を自動起動にする。起こし役のインストーラーは `nftables` で、起動サービスの利用者が `CloudflareWARP` を通らない外向き通信をできないようにする。準備後に同じ利用者で Cloudflare の `cdn-cgi/trace` が `warp=on` を返すこと、WARP 切断中は外部へ IPv4・IPv6 で疎通しないことを確認する。
5. v2 の旧 `zero-cloud-wake` と `zero-pm-loop` が停止・無効であることを確認する。新しい手順が main に入ったら、`~/.config/zero/cloud-routines` にその VM の `<呼び名> <定期実行ID> <起動用トークン>` だけを置き、権限を600にする。旧 VM に置いたトークンは定期実行の画面で更新する。クラウドタスクの時刻起動は外し、API 起動と必要な許可ツールを確認する。
6. `~/ZERO-setup/scripts/host/install-cloud-wake.sh m1 --enable` と、m2 側で同じスクリプトの `m2 --enable` を実行する。ここで初めてPMが起動しうる。`--prepare` ならサービスの登録まで行う。m2 の遮断ルールは標準の `/etc/nftables.conf` から読み込む。標準の `inet filter` と ZERO のテーブルだけを更新し、WARP が管理する別のテーブルを維持する。切断中に `sudo systemctl reload nftables.service` を実行しても遮断が続くこと、接続中の再読み込みで WARP のテーブルが残ることを確認する。

#### v2 から両方の起こし役を監視する

v2 の監視役ユーザーで心拍専用の SSH 鍵を作り、各起こし役ユーザーの `~/.ssh/authorized_keys` に公開鍵を登録する。鍵の行には `restrict,command="/usr/bin/cat .local/state/zero/pm-loop-heartbeat"` を付け、必要に応じて `from` に v2 の管理用 IP を指定する。v2 が持つのは心拍だけを読める鍵で、起こし役 VM のシェルやトークンにはアクセスできない。

v2 の `~/.config/zero/wake-monitor.ssh` に以下の要領で設定し、各ホストの公開鍵は初回起動時のコンソールで得た値と照合して、指定した `UserKnownHostsFile` に登録する。

```sshconfig
Host zero-wake-m1
    HostName <m1 VMの管理用IP>
Host zero-wake-m2
    HostName <m2 VMの管理用IP>
Host zero-wake-m1 zero-wake-m2
    User zero
    IdentityFile ~/.ssh/zero-wake-monitor
    UserKnownHostsFile ~/.config/zero/wake-monitor.known_hosts
    GlobalKnownHostsFile /dev/null
```

両方の VM で起こし役を起動した後、v2 で `ssh -T -F ~/.config/zero/wake-monitor.ssh zero-wake-m1` と m2 の同じコマンドが Unix 秒を返すことを確認する。v2 の `~/ZERO-audit` を main の新しい版にそろえ、`pm.env` に `ZERO_AUDIT_EXTERNAL_WAKE=1` と通知先の `ZERO_NTFY_TOPIC` を設定する。v2 の監視役は起動のたびに両方を確認する。既定では心拍が3時間以上古い場合、または SSH で心拍が読めない状態が3時間以上続く場合に、メンバー別に1回知らせる。通知失敗は次の監視で再試行する。監視の確認は Claude の使用量判定より先に行う。

#### Windows を再起動した後

Windows で `vmrun -T ws list`、各 VM で `systemctl status zero-cloud-wake.service` を確認する。起動しない VM は、登録済みのタスクを実行して `Get-ScheduledTaskInfo` の最終結果を見る。VM は起動済みで起動役だけ止まっている場合は `journalctl -u zero-cloud-wake.service -b` を確認する。m2 は併せて `warp-cli status` を見る。メンバーごとのサービスは systemd により再起動する。交代準備、上限枠の待ち、次の起動可能時刻は GitHub の当番記録から復元する。緊急停止・通常停止では各起こし役が自分の PM に担当の終了処理をさせる。

### 当番の交代

5時間枠と週間枠のどちらかが95%に達したとき、または優先メンバー m2 の回復予定時刻から2分が経ったとき、当番は担当の新規起動と取り込みを止める。担当が全員終わってから、当番PMが最終報告を読み、申し送りを残して交代を確定する。次の起動は、準備開始から30分と、総括後に一度だけ選ぶ3〜30分の両方を経過した後。上限で待っている場合は、該当する枠のうち最後のリセット予定時刻から2分が経つまで待つ。次のPMは実際の使用量を確かめてから通常の作業を始める。

両メンバーが使用量の回復待ちなら、総括後は回復予定が早いメンバーの起動可能時刻まで待機する。今の当番が先に回復する場合は、当番の名前を保ったまま待機時刻を記録する。m1 で再開した後に m2 の待ちが明けたら、m1 が同じ手順で引き継ぎを行う。両メンバーが利用可能な間は m2 が当番を務める。

手動交代では、`docs/status/duty.md` の「当番」と「前の交代」を更新し、「交代準備」「起動可能時刻」を空にする。前の担当の扱いはクラウドPM向け手順を参照する。担当や停止の状態が未確認の場合は自動起動の設定より先に確認する。

### CI VM の容量

現在の構成は16 vCPU・32 GiBを基準にする。4台目を試す場合は、GitHub の管理者が発行した一時登録トークンで v2 の `scripts/host/setup-runner.sh 4` を実行する。先の3台は既存登録を使う。比較の目安はCIジョブの待ちの90パーセンタイル、バックエンド試験の時間、メモリ圧迫、失敗率。重いジョブの実行時間が延びる場合は4台目を停止し、軽いジョブのみを割り当てる方法を検討する。

## 止め方・戻し方

- 監視役を止める：`crontab -e` で `audit-cycle.sh` の行を消す。監視役の緊急停止（`audit-stop` の Issue）でPMが止まっているときは、その Issue を閉じれば15分以内に再開する

- PMを止める（クラウドの PM の周も同じ）：`docs/status/STATUS.md` の運転設定を「停止」にする。クラウドでは、次の周が担当に区切りを送り、PM は何もせずに終える（`.claude/skills/pm-cycle/cloud.md` の「止まっているとき」）。以下は仮想マシンで動かしているとき。動いているサイクルが終わった後は、Claude を起動せずに待つ（「稼働中」に戻せば、15分以内に再開する）。PMが起動した担当（`scripts/agents.sh`。ADR-0025）には、次の周の初めに連続運転が「区切って終える」を送る（猶予10分。過ぎても動いていれば止まる。#320）。監視役の緊急停止でも同じく区切りを送り、3分の猶予の後に止める。すぐ止めるときは `sudo systemctl stop zero-pm-loop.service`（動いているサイクルと担当も途中で止まる。状態はGitHubとリポジトリにあるので、次に起動したときに続きから拾える）。仮想マシンを起動し直しても動かないようにするときは `sudo systemctl disable --now zero-pm-loop.service`
- 担当を1人だけ区切らせる・止める：`~/ZERO/scripts/agents.sh list` で ID を確かめ、まず `ZERO_AGENTS_MANUAL=1 ~/ZERO/scripts/agents.sh wrapup <ID> [猶予]`（担当が書きかけをコミットしてプッシュし、最終報告を書いて終える。猶予は既定10分で、過ぎても動いていれば自動で止まる。#319）。すぐ止めるときは `~/ZERO/scripts/agents.sh stop <ID>`（書きかけのまま切れる）。動いている担当に一言伝えるだけなら `ZERO_AGENTS_MANUAL=1 ~/ZERO/scripts/agents.sh tell <ID> <<'EOF'`（連絡を標準入力から渡す。担当が次に道具を使うときに届く）。担当の記録（指示、最終報告、エラー出力、連絡と受け取った時刻（`messages.log`・`delivered/`））は `~/.local/state/zero/agents/<ID>/` にある。人が手で担当を起動するときは、`ZERO_AGENTS_MANUAL=1 ~/ZERO/scripts/agents.sh start <役割> <番号> <<'EOF'` のように印を付け、指示を標準入力から渡す
- CIを GitHub のホストランナーに戻す（仮想マシンが使えないとき）：オーナーが自分で、オーナーのアカウント（`taiki510`）でリポジトリ変数 `CI_RUNS_ON` を消す。GitHub の画面なら、`taiki510` でログインしたブラウザで `taiki510/ZERO` の Settings → Secrets and variables → Actions → Variables を開き、`CI_RUNS_ON` を削除する。コマンドなら（控え）、オーナーが自分で開いたターミナル（Claude Code の中ではない）で、手順12の「オーナーが `taiki510` でコマンドを打つときの切り替えと戻し方」に沿って `gh variable delete CI_RUNS_ON --repo taiki510/ZERO` を打ち、打ち終えたら `taiki510-agent` に戻して確かめる。エージェントのトークン（`taiki510-agent`）には権限がなく、Claude Code（オーナーの端末のセッションを含む）には頼まない（手順12と同じ理由）。ホストランナーは無料枠（月2,000分）を消費する

## 作り直し方（乗っ取りを疑うとき）

ランナーは使い回されるので、悪意あるコードが一度でも動くと、以後のCIの結果を偽られうる（ADR-0010）。疑わしいときは、オーナーが次を行う。どれも Claude Code（オーナーの端末のセッションを含む）には頼まない。乗っ取りを疑う場面では、仮想マシンの担当が書いた Issue や PR の内容も信用できないため、なおさら端末のセッションにオーナーの権限で操作させない（#353）。

1. オーナーが `taiki510` で、リポジトリ変数 `CI_RUNS_ON` を消して、CIをホストランナーに戻す（やり方は上の「CIを GitHub のホストランナーに戻す」。ブラウザの画面で行うのが基本。コマンドで行ったときは、打ち終えたら `taiki510-agent` に戻して確かめる）
2. `taiki510-agent` でログインし直したブラウザで、エージェント用のトークンを削除する（Settings → Developer settings → Personal access tokens → Tokens (classic)。`gh auth login` をブラウザで済ませていた場合は、Settings → Applications → Authorized OAuth Apps の GitHub CLI を取り消す）。Claude のトークンも無効にする（`claude setup-token` で作ったトークンを無効にする方法は【要確認】。新しいトークンを作るだけでは、古いものが有効なまま残るおそれがある）
3. `taiki510` でログインし直したブラウザで、`taiki510/ZERO` の Settings → Actions → Runners を開き、登録済みのランナーをすべて削除する（ランナーの管理は `taiki510-agent` にはできない）
4. Windows の端末の VMware Workstation Pro の画面で、仮想マシンを手順10のスナップショット（ランナー登録前）に戻す
5. PM をクラウドで動かしているときは、各メンバーに、PM の周の定期実行の API の起動用トークンを作り直してもらう（claude.ai の定期実行の画面。作り直せたか確かめられないときは、その定期実行を止めてもらう）。仮想マシンの起こし役の設定（`~/.config/zero/cloud-routines`）にあったトークンは、CI のジョブ（docker グループで root と同じことができる）から読めたものとして扱う。新しいトークンは、仮想マシンを戻した後に置く
6. 手順5の2（`taiki510-agent` で新しいトークンを作る。共同作業者の招待はやり直さなくてよい）、手順6の `gh auth login --with-token` での再ログインと、`gh api user --jq .login` が `taiki510-agent` を返すことの確かめ、手順8（Claude のトークン）、手順11（ランナー。登録用トークンは `taiki510` でログインしたブラウザの画面で取る）、手順12（CIの切り替え。`taiki510` でログインしたブラウザの画面か、オーナーが自分で打つコマンドで行う。コマンドのときは、打ち終えたら `taiki510-agent` に戻して確かめる）、手順13（PMの連続運転。クラウドで動かしているときは、代わりに下の「メンバー専用の起こし役」の入れ方で起こし役を入れ直し、5で作り直したトークンを置く）をやり直す

## 保守サイクルで確かめること

- ランナーが Online か（`gh api repos/taiki510/ZERO/actions/runners --jq '.runners[] | "\(.name) \(.status)"'`）。ランナーの一覧は管理の権限が要り、エージェントのトークン（`taiki510-agent`）では見られない（手順5）ので、オーナーが `taiki510` でログインしたブラウザで `taiki510/ZERO` の Settings → Actions → Runners を開いて確かめる（オーナーが自分で打つ上のコマンドでもよい。そのときは手順12の「オーナーが `taiki510` でコマンドを打つときの切り替えと戻し方」に沿い、打ち終えたら `taiki510-agent` に戻して確かめる。Claude Code には頼まない）
- PMの連続運転の記録（`journalctl -u zero-pm-loop.service --since today`）。「使用量を測れなかった」が続いていたら、Claude Code の更新で使用量の行の形が変わった可能性がある（ADR-0011）。「作業コピーが main 以外のブランチにあるか、変更か手元のコミットが残っている」が続いていたら、手順13の終わりのとおり直す。止まった状態が4時間続けば `【連続運転】` の判断待ちの Issue が立つが、`gh` のログインが切れているとそれも届かないので、ここでも確かめる。「書きかけを退避し」が頻繁に出ていたら、PMのサイクルが途中で切れていないか（時間の上限など）を見る
- 担当（ADR-0025）の様子（`~/ZERO/scripts/agents.sh list --all`）。「中断」「時間切れ」「失敗」が続いていないか。Claude Code の更新で `--agent` の扱いが変わると、担当が起動直後に失敗する（`scripts/agents.sh show <ID>` のエラー出力で確かめる）。`.claude/worktrees/` に、動いていない担当の作業コピーが溜まっていないか
- 監視役の記録（`tail -n 50 ~/.local/state/zero/audit.log`）。毎日「監視が終わりました」が出ているか
- オーナーへの通知（手順13）。連続運転と監視役の記録に「オーナーへの通知を送れませんでした」が続いていないか、「ZERO_NTFY_TOPIC がない」が出ていないか（`journalctl -u zero-pm-loop.service --since today | grep オーナーへの通知`）
- `docs/status/run-costs.md` の、サイクルの開始時と終了時の使用率。1サイクルの消費が上限の余裕（5時間枠25%、週間枠10%）を超えていたら、上限の既定値の見直しをPMに提案する
- ディスクの使用量（`docker system df`。溜まっていたら `docker system prune`）
- GitHub のトークンと Claude のトークンの有効期限。GitHub のトークンが `taiki510-agent` のものか（`gh api user --jq .login` が `taiki510-agent` を返すか）
- Claude のトークンが、どのプロセスの環境にも入っていないか（`for p in $(pgrep -u "$USER"); do tr '\0' '\n' </proc/$p/environ 2>/dev/null | grep -q '^CLAUDE_CODE_OAUTH_TOKEN=' && echo "$p $(cat /proc/$p/comm)"; done`。何も出なければよい。出たら、そのプロセスの起動の仕方を見直す。ADR-0020）
- Claude Code を更新した後に連続運転が止まった（PMが起動しない、ログインに失敗する）ときは、まず `zero_claude` が使う `CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR` を疑う。公式の環境変数の一覧にない名前で、更新でなくなりうる（なくなっても、トークンが渡らず起動しないだけで、漏れる側には倒れない。ADR-0020）。対話で `(. scripts/host/load-env.sh && zero_claude claude -p "ok")` が通るかで確かめる
- VMware Workstation Pro が最新か（Windows 側の作業なのでオーナーが確かめる。PMは月に1回、週次報告で確認を促す）。仮想マシンを境界にしている以上、仮想化ソフトの更新も守りの一部になる
