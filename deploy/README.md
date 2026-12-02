# 配置の手順（本番の構成で確かめること）

この文書は、本番の構成で満たす条件のうち、コンテナの外（サーバーの設定）で行うものを書く。コンテナの作り方は `Dockerfile`、開発用の構成は `compose.yaml` にある。

## 時刻を標準時刻に合わせる（NFR-018 の3）

監査ログと記録の時刻は、アプリや利用者の端末の時計ではなく、DB（PostgreSQL）の時計で付ける（NFR-018 の1。`docs/specs/audit-integrity-chain.md` 3.1節）。DBのサーバーの時計がずれると、記録の時刻もずれる。そのため、DBを動かすサーバー（コンテナのホスト）の時計を、NTP（時刻を合わせるための通信の仕組み）で標準時刻に合わせる。アプリのサーバーも同じように合わせる（ログの突き合わせのため）。

設定（Debian 13 のホストの例）：

1. NTP の同期の仕組みを1つだけ動かす。`systemd-timesyncd` か `chrony` のどちらかにする（両方を同時に動かさない）。
2. 同期の相手は、医療機関のネットワークから届く NTP サーバーにする（例：院内のNTPサーバー、またはインターネットの公開NTPサーバー）。どれを使うかは医療機関ごとに決め、構成の記録に残す。
3. `timedatectl set-ntp true` で同期を有効にする。
4. コンテナはホストの時計を使う（コンテナの中で時計を合わせない）。

ずれの確認方法：

- ホストで `timedatectl` を実行し、`System clock synchronized: yes` と `NTP service: active` であることを確かめる。
- `chrony` のときは `chronyc tracking` の `System time`（標準時刻とのずれ）と `Leap status: Normal` を見る。`systemd-timesyncd` のときは `timedatectl timesync-status` の `Offset` を見る。
- DBの時計とホストの時計を比べる：`docker compose exec db psql -U <管理用の利用者> -c "SELECT clock_timestamp()"` の値と、ホストの `date -u` の値の差を見る。
- ずれの許容の範囲と、確かめる間隔（例：毎日の点検）は、本番前に運用の手順で決める（M4）。ずれが大きいときは、記録の時刻を直さず、ずれていた期間と大きさを運用の記録に残す（記録は書き換えない）。
