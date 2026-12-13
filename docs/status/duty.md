# クラウドの PM の当番

自律開発の PM の周を、どのメンバーの Claude のアカウントのクラウドで動かすかの記録（ADR-0046）。周の始め（`scripts/cloud/pm-cycle-start.sh`）と、仮想マシンの起こし役（`scripts/host/cloud-wake.sh`）が、origin の main のこのファイルを読む。

- 呼び名は、メンバーを表す短い英小文字（`m1`・`m2` など）。実名は書かない。呼び名とアカウントの対応は、各メンバーの PM の周の定期実行の文と、仮想マシンの起こし役の設定（`~/.config/zero/cloud-routines`）にある。
- 人の手で交代するときは、「当番」の行を書き換えて main にプッシュする。メンバーを足す・外すときは「交代の順」の行を書き換える（`docs/process/host-setup.md` の「当番の交代」）。
- 「上限の待ち」と「前の交代」は、当番の PM が使用量の上限で交代するときに、`scripts/cloud/duty-handover.sh` が書く。

- 当番：m1
- 交代の順：m1 m2
- 上限の待ち：m2=2026-12-15T19:00Z
- 前の交代：
