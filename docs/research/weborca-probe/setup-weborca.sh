#!/bin/bash
# WebORCA オンプレ版を、開発の仮想マシンの Docker の中（Ubuntu 22.04）に入れて起動する（#275 の調査用）。
# 製品・CI では使わない。公式の手順（https://www.orca.med.or.jp/receipt/download/jammy/jammy_install_52.html）を、
# systemd のないコンテナに合わせて手で起動する形に置き換えたもの。商用版の契約・医療機関IDの申請はしない。
#
# 使い方: docs/research/weborca-probe/setup-weborca.sh [コンテナ名] [手元のポート]
#   既定はコンテナ名 w275-weborca、ポート 18000（127.0.0.1 だけで待ち受ける）。
#   ormaster のパスワードは、この使い捨てのコンテナだけで使う値（WEBORCA_PASS。既定 ormaster123）。
set -euo pipefail
name="${1:-w275-weborca}"
port="${2:-18000}"
pass="${WEBORCA_PASS:-ormaster123}"
# 2026-12-05 に使った ubuntu:22.04 のダイジェスト
image="ubuntu@sha256:b000e69a50ff940390233025e7a337fb8469b509e2334fa4d018ac30f3e18cdb"

docker run -d --name "$name" -p "127.0.0.1:${port}:8000" "$image" sleep infinity >/dev/null

docker exec -i "$name" bash -s <<'IN'
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive
ln -fs /usr/share/zoneinfo/Asia/Tokyo /etc/localtime
apt-get update -qq
apt-get install -y -qq wget ca-certificates gnupg tzdata curl >/dev/null
mkdir -p /etc/apt/keyrings
wget -q https://ftp.orca.med.or.jp/pub/ubuntu/archive.key -O /etc/apt/keyrings/jma.asc
wget -q -P /etc/apt/sources.list.d/ https://ftp.orca.med.or.jp/pub/ubuntu/jma-receipt-weborca-jammy10.list
apt-get update -qq
apt-get install -y -qq jma-receipt-weborca >/dev/null
service postgresql start
cd /tmp && weborca-install >/dev/null 2>&1
weborca-install -l
/opt/jma/weborca/app/bin/jma-setup
mkdir -p /tmp/weborca && chown orca:orca /tmp/weborca
# systemd の jma-receipt-weborca.service と同じ環境で起動する
su orca -s /bin/bash -c 'set -a; . /opt/jma/weborca/app/etc/online.env; . /opt/jma/weborca/conf/jma-receipt.conf; set +a;
  cd /opt/jma/weborca/mw/bin; nohup /opt/jma/weborca/mw/bin/weborca >> /opt/jma/weborca/log/jma-receipt-weborca.log 2>&1 &'
IN

# 起動時のスキーマ更新（点数マスタの更新を含み、数十秒かかる）が終わるのを待つ
for _ in $(seq 1 120); do
  if docker exec "$name" bash -c 'curl -s -o /dev/null localhost:8000/ && ! pgrep -f patch/scripts/SCHEMA >/dev/null'; then break; fi
  sleep 5
done

printf '%s\n%s\n' "$pass" "$pass" | docker exec -i "$name" su orca -s /bin/bash -c /opt/jma/weborca/app/bin/passwd_store.sh
echo "WebORCA: http://127.0.0.1:${port}/  （API は /api/...、BASIC 認証 ormaster）"
